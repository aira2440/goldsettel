using System.Globalization;
using System.Text.Json;

sealed record InstructionCancellationInput(string? Action, string? Reason = null, string? Evidence = null,
    bool NoPaymentInFlight = false);
sealed record InstructionCancellation(long RequestedBy, DateTimeOffset RequestedAt, string Reason,
    string NoticeStatus, long? NoticeMessage = null, long? VerifiedBy = null, DateTimeOffset? VerifiedAt = null,
    string? Evidence = null);

sealed partial class Pilot
{
    private readonly bool instructionDispatchEnabled;

    private (int Index, Order Order) InstructionForOwner(StaffAccount actor, int id)
    {
        if (actor.Role != StaffRole.Owner || !IsOwner(actor.TelegramId)) throw new ScopeDenied();
        var index = state.Orders.FindIndex(order => order.Id == id);
        if (index < 0) throw new ScopeDenied();
        var order = state.Orders[index];
        if (order.Quarantined || order.AllocationPlanId is null || order.ReceiveRequestId is null ||
            order.AccountVersion is null || order.PayerChat is null)
            throw new PilotException("این دستور رزرو نسخه‌دار ندارد یا در قرنطینه است.");
        return (index, order);
    }

    private static object InstructionView(Order order) => new
    {
        order.Id, status = order.InstructionStatus, order.AccountVersion, order.TelegramMessage,
        cancellationNoticeStatus = order.Cancellation?.NoticeStatus
    };

    internal object QueueInstruction(StaffAccount actor, int id)
    {
        lock (gate)
        {
            var (index, order) = InstructionForOwner(actor, id);
            var app = AppAccount.IsChannel(order.PayerChat!.Value);
            if (order.InstructionStatus != "pending" && !(app && order.InstructionStatus == "queued"))
                return InstructionView(order);
            if (!instructionDispatchEnabled || !CanDispatchInstruction(order, actor.TelegramId) ||
                app && !appSimulationEnabled)
                throw new PilotException("ارسال دستور با وضعیت فعلی مجاز نیست.");
            // App publication is the durable instruction itself. There is no external send or Telegram message ID.
            var queued = order with { SendStatus = app ? "confirmed" : "queued",
                QueuedBy = actor.TelegramId };
            SaveSecurity(() => state.Orders[index] = queued);
            return InstructionView(queued);
        }
    }

    private bool CanDispatchInstruction(Order order, long? actor)
    {
        // APR-02B rev4.21: dispatch authority is the existing Owner authority (IsOwner: the legacy
        // configured Owner while it still owns the state, or the live authorized Owner-role panel
        // session); no other identity or role is accepted.
        if (actor is not long owner || !IsOwner(owner) || order.Quarantined ||
            order.AllocationPlanId is null || order.ReceiveRequestId is null || order.PayerChat is not long payer || order.ReceiverChat is not long receiver ||
            !Bound(payer, order.Payer, order.PayerBinding) || !Bound(receiver, order.Receiver, order.ReceiverBinding) ||
            order.EvidenceChanged || order.Cancellation is not null || OrderPolicyStopped(order) || !ReceiveAllowsDispatch(order))
            return false;

        var request = state.ReceiveRequests.First(row => row.Id == order.ReceiveRequestId);
        var reservation = state.Allocations.FirstOrDefault(item => item.PlanId == order.AllocationPlanId &&
            item.RequestId == request.Id && item.AccountVersion == order.AccountVersion);
        if (reservation is null || !reservation.Shares.Any(share => share.OrderId == order.Id &&
            share.ChatId == payer && share.Binding == order.PayerBinding && share.Payer == order.Payer &&
            share.AmountIrr == order.StoredAmountIrr && share.ReleasedIrr == 0))
            return false;

        var now = clock.GetUtcNow();
        var (_, due) = EffectiveRequestPolicies(new(order.Receiver, request.Revisions[^1].Due, request.Id), now);
        return due == reservation.Due && !Closed(due) && now < TehranClock.At(due, TehranClock.Cutoff) &&
            request.Accounts[^1] is { Complete: true, Bank: not null, ActualOwner: not null };
    }

    private string InstructionText(Order order)
    {
        var request = state.ReceiveRequests.First(row => row.Id == order.ReceiveRequestId);
        var account = request.Accounts[^1];
        var destination = JsonSerializer.Deserialize<AccountIdentifierEvidence>(
            Originals.Open(Convert.FromBase64String(account.IdentifierEvidence))) ?? throw new JsonException();
        var unit = account.Kind == "iban" ? "شبا" : "شماره کارت";
        var amount = (order.StoredAmountIrr / 10m).ToString("0.#", CultureInfo.InvariantCulture);
        return $"دستور آزمایشی GS-{order.Id}\nمبلغ: {amount} تومان\n" +
            $"{unit}: {destination.Normalized}\nبانک: {account.Bank}\nصاحب حساب: {account.ActualOwner}\n" +
            $"نسخه مقصد: {account.Version}\nسررسید: {order.Day} ساعت ۱۸ تهران\n" +
            "فیش ساختگی را در پاسخ به همین پیام بفرستید. پرداخت واقعی انجام ندهید.";
    }

    internal object ChangeInstructionCancellation(StaffAccount actor, int id, InstructionCancellationInput input)
    {
        lock (gate)
        {
            var (index, order) = InstructionForOwner(actor, id);
            if (input.Action == "request")
            {
                if (order.Cancellation is not null) return InstructionView(order);
                var reason = Required(input.Reason, "دلیل لغو را ثبت کنید.");
                var notice = order.SendStatus is "pending" or "queued" or "failed" ? "unneeded" : "queued";
                var pending = order with { Cancellation = new(actor.TelegramId, clock.GetUtcNow(), reason, notice) };
                SaveSecurity(() =>
                {
                    state.Orders[index] = pending;
                    Log("instruction_cancellation", order.PayerChat, order.TelegramMessage, "cancellationPending");
                });
                return InstructionView(pending);
            }

            if (input.Action != "confirm" || order.Cancellation is not { } cancellation)
                throw new PilotException("درخواست لغو را ابتدا ثبت کنید.");
            if (cancellation.VerifiedAt is not null) return InstructionView(order);
            if (!input.NoPaymentInFlight)
                throw new PilotException("نبود پرداخت انجام‌شده یا در جریان را صریحاً تأیید کنید.");
            var evidence = Required(input.Evidence, "ارجاع به مدرک بررسی نبود پرداخت لازم است.");
            if (cancellation.NoticeStatus is not ("unneeded" or "confirmed") || order.SendStatus == "sending")
                throw new PilotException("وضعیت ارسال دستور یا اعلان لغو هنوز نیاز به تطبیق دارد.");

            var reservationIndex = state.Allocations.FindIndex(item => item.PlanId == order.AllocationPlanId);
            var reservation = reservationIndex < 0 ? null : state.Allocations[reservationIndex];
            var share = reservation?.Shares.SingleOrDefault(item => item.OrderId == order.Id);
            if (reservation is null || share is null || share.AmountIrr != order.StoredAmountIrr ||
                share.ChatId != order.PayerChat || share.Binding != order.PayerBinding || share.Payer != order.Payer ||
                order.StoredPaidIrr != 0 || share.ReleasedIrr != 0 || share.Verified is { Length: > 0 } ||
                state.Entries.Any(entry => entry.OrderId == id) ||
                state.PaymentClaims.Any(claim => claim.OrderId == id && claim.Invalidation?.CapacityReleased != true) ||
                state.Messages.Any(row => row.OrderId == id || row.Reviews?.Any(review => review.OrderId == id) == true))
                throw new PilotException("رزرو یا شواهد پرداخت نیاز به تطبیق دارد. ظرفیت همچنان نگه داشته شد.");

            var cancelled = order with { Cancellation = cancellation with
                { VerifiedBy = actor.TelegramId, VerifiedAt = clock.GetUtcNow(), Evidence = evidence } };
            SaveSecurity(() =>
            {
                state.Orders[index] = cancelled;
                state.Allocations[reservationIndex] = reservation with
                {
                    Shares = reservation.Shares.Select(item => item.OrderId == id
                        ? item with { ReleasedIrr = item.AmountIrr } : item).ToArray()
                };
                Log("instruction_cancellation", order.PayerChat, order.TelegramMessage, "cancelled");
            });
            return InstructionView(cancelled);
        }
    }

    // Register the attempt durably and start Telegram inside the same writer gate used by binding,
    // policy and destination changes. Its asynchronous response is reconciled outside the gate.
    internal async Task<bool> DispatchNextInstruction(Func<long, string, CancellationToken, Task<long>> send, CancellationToken ct)
    {
        (int Id, bool Cancellation, Task<long> Response)? work = null;
        lock (gate)
        {
            ct.ThrowIfCancellationRequested();
            if (RecoveryHeld || !instructionDispatchEnabled) return false;
            for (var index = 0; index < state.Orders.Count; index++)
            {
                var order = state.Orders[index];
                var notice = order.Cancellation;
                if (order.PayerChat is not long chat || AppAccount.IsChannel(chat)) continue;
                if (notice is { NoticeStatus: "queued", VerifiedAt: null } && order.SendStatus != "sending" &&
                    !order.Quarantined && !EmergencyStopped() &&
                    IsOwner(notice.RequestedBy) && Bound(chat, order.Payer, order.PayerBinding))
                {
                    var sending = order with { Cancellation = notice with { NoticeStatus = "sending" } };
                    SaveSecurity(() => state.Orders[index] = sending);
                    work = (order.Id, true, Attempt(chat,
                        $"اعلان لغو دستور GS-{order.Id} · نسخه مقصد {order.AccountVersion}\n" +
                        "این دستور را پرداخت نکنید. اگر پرداخت را انجام داده‌اید یا پرداخت در جریان است، مدرک را برای بررسی در پاسخ به همین پیام بفرستید."));
                    break;
                }
                if (order.SendStatus != "queued" || !CanDispatchInstruction(order, order.QueuedBy)) continue;

                var text = InstructionText(order);
                var starting = order with { SendStatus = "sending" };
                SaveSecurity(() => state.Orders[index] = starting);
                // The checkpoint may cross the bank-time cutoff or a policy's effective time.
                if (!CanDispatchInstruction(order, order.QueuedBy))
                {
                    SaveSecurity(() => state.Orders[index] = order);
                    continue;
                }
                work = (order.Id, false, Attempt(chat, text));
                break;
            }
        }
        if (work is not { } delivery) return false;

        long? message = null;
        var status = "unknown";
        try
        {
            var id = await delivery.Response;
            if (id > 0) { message = id; status = "confirmed"; }
        }
        catch (TelegramFailure failure) { if (failure.Definite) status = "failed"; }
        catch (OperationCanceledException) { }
        catch (Exception failure) when (failure is JsonException or KeyNotFoundException or FormatException or InvalidOperationException or
            TimeoutException or HttpRequestException or IOException) { }

        lock (gate)
        {
            if (delivery.Cancellation)
            {
                var index = state.Orders.FindIndex(order => order.Id == delivery.Id);
                var order = state.Orders[index];
                SaveSecurity(() =>
                {
                    state.Orders[index] = order with { Cancellation = order.Cancellation! with { NoticeStatus = status, NoticeMessage = message } };
                    Log("instruction_cancellation_notice", order.PayerChat, message, status);
                });
            }
            else OrderSent(delivery.Id, message, status);
        }
        return true;

        async Task<long> Attempt(long chat, string text) => await send(chat, text, ct);
    }
}
