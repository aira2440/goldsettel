using System.Globalization;

// D06B1 — customer creditor balance backend (Q-10 APPROVED 2026-12-25, OWNER-DECISIONS §J).
// An overpayment remainder (gross - settled obligations of an approved split) becomes a customer
// creditor balance only after Accountant approval: the existing split approval creates the pending
// record; the Accountant previews and confirms — approving the exact surplus, or rejecting with a
// reason and AmountIrr=0 so no creditor balance is created. The original SurplusCase stays
// record-only: no automatic netting, no refund/disposition options or execution routes, no
// credit-ceiling / MinimumCreditIrr change, no auto-settle and no second financial effect;
// obligation rows and audit/history stay untouched/append-only. Idempotency key:
// surplus:{paymentId:D}:creditor.
sealed record CustomerCreditorBalance(Guid Id, string Customer, Guid PaymentId, long AmountIrr, string Status,
    long Version, long CreatedBy, DateTimeOffset CreatedAt, long? ApprovedBy, DateTimeOffset? ApprovedAt, string? Reason);
sealed record CreditorBalanceInput(long AmountIrr, long ExpectedVersion, string? Reason = null);
sealed record CreditorBalancePreview(Guid PaymentId, Guid BalanceId, string Customer, string AmountIrr,
    string CurrentStatus, string Decision, string NextStatus, string? Reason, long Version, string OperationKey);
sealed record CreditorBalanceEvent(DateTimeOffset At, string Action, string Status, string Actor, string AmountIrr);
// Read model (GET /api/customers/{id}/creditor-balance and the split view on the review item).
sealed record CreditorBalanceView(Guid Id, string Customer, Guid PaymentId, string AmountIrr, string Status,
    long Version, string CreatedBy, DateTimeOffset CreatedAt, string? ApprovedBy, DateTimeOffset? ApprovedAt,
    string? Reason, string OperationKey, CreditorBalanceEvent[] History);
sealed record CustomerCreditorBalanceView(Guid CustomerId, string Customer, string ApprovedTotalIrr,
    CreditorBalanceView[] Balances);

sealed partial class Pilot
{
    internal const string CreditorBalancePending = "pending";
    internal const string CreditorBalanceApproved = "approved";
    internal const string CreditorBalanceRejected = "rejected";

    internal static string CreditorBalanceOperationKey(Guid paymentId) => $"surplus:{paymentId:D}:creditor";

    private CustomerCreditorBalance? CreditorBalanceFor(Guid paymentId) =>
        state.CreditorBalances.LastOrDefault(item => item.PaymentId == paymentId);

    private static void RequireCreditorBalanceAccountant(StaffAccount actor)
    {
        if (actor.Role != StaffRole.Accountant) throw new ScopeDenied();
    }

    private static string? CreditorBalanceReason(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var text = value.Trim();
        if (text.Length > 512 || text.Any(char.IsControl))
            throw new PilotException("دلیل یا توضیح مانده بستانکار معتبر نیست.");
        return text;
    }

    // AmountIrr is the creditor amount the Accountant confirms for this payment: the exact pending
    // surplus approves it, zero rejects it (reason required, no creditor balance is created). Any
    // other amount is not a valid decision and never changes the pending amount.
    private static (string Decision, string NextStatus, string? Reason) CreditorBalanceDecision(
        CustomerCreditorBalance record, CreditorBalanceInput input)
    {
        var reason = CreditorBalanceReason(input.Reason);
        if (input.AmountIrr == record.AmountIrr) return ("approve", CreditorBalanceApproved, reason);
        if (input.AmountIrr == 0)
        {
            if (reason is null) throw new PilotException("دلیل رد مانده بستانکار الزامی است.");
            return ("reject", CreditorBalanceRejected, reason);
        }
        throw new PilotException("مبلغ مانده بستانکار با مازاد تأییدشدهٔ تقسیم سازگار نیست.");
    }

    private static bool CreditorBalanceReplay(CustomerCreditorBalance record, long actor, CreditorBalanceInput input)
    {
        if (record.ApprovedBy != actor || input.ExpectedVersion != record.Version && input.ExpectedVersion != record.Version - 1)
            return false;
        var reason = CreditorBalanceReason(input.Reason);
        return record.Status switch
        {
            CreditorBalanceApproved => input.AmountIrr == record.AmountIrr && reason == record.Reason,
            CreditorBalanceRejected => input.AmountIrr == 0 && reason is not null && reason == record.Reason,
            _ => false
        };
    }

    private CreditorBalanceView CreditorBalanceViewOf(CustomerCreditorBalance record) =>
        new(record.Id, record.Customer, record.PaymentId, IrrText(record.AmountIrr), record.Status, record.Version,
            StoreUnits.Id(record.CreatedBy), record.CreatedAt,
            record.ApprovedBy is long approvedBy ? StoreUnits.Id(approvedBy) : null, record.ApprovedAt, record.Reason,
            CreditorBalanceOperationKey(record.PaymentId), CreditorBalanceHistory(record.PaymentId));

    private CreditorBalanceView? CreditorBalanceViewForPayment(Guid paymentId) =>
        CreditorBalanceFor(paymentId) is { } record ? CreditorBalanceViewOf(record) : null;

    // Append-only audit timeline for one payment's creditor balance (structured creditor_balance
    // Activity rows only; the free-text reason is never copied into the audit outcome).
    private CreditorBalanceEvent[] CreditorBalanceHistory(Guid paymentId)
    {
        var marker = $"payment={paymentId:D};";
        var events = new List<CreditorBalanceEvent>();
        foreach (var item in state.Activity)
        {
            if (item.Kind != "creditor_balance" || !item.Outcome.Contains(marker, StringComparison.Ordinal)) continue;
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var part in item.Outcome.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var separator = part.IndexOf('=');
                if (separator > 0) fields[part[..separator]] = part[(separator + 1)..];
            }
            events.Add(new(item.At, fields.GetValueOrDefault("action", ""), fields.GetValueOrDefault("status", ""),
                fields.GetValueOrDefault("actor", ""), fields.GetValueOrDefault("amountIrr", "")));
        }
        return [.. events];
    }

    // Called inside ChangeSplit's SaveSecurity mutation when a split with a positive surplus is
    // approved: exactly one pending creditor balance per payment (idempotent
    // surplus:{paymentId}:creditor key). No financial effect; the Accountant still decides.
    private CustomerCreditorBalance? AddPendingCreditorBalance(PaymentClaim claim, string customer, long amountIrr,
        StaffAccount actor, DateTimeOffset at)
    {
        if (amountIrr <= 0 || state.CreditorBalances.Any(item => item.PaymentId == claim.Id)) return null;
        var record = new CustomerCreditorBalance(Guid.NewGuid(), customer, claim.Id, amountIrr, CreditorBalancePending,
            1, actor.TelegramId, at, null, null, null);
        state.CreditorBalances.Add(record);
        Log("creditor_balance", null, null, string.Create(CultureInfo.InvariantCulture,
            $"action=pending;status={CreditorBalancePending};payment={claim.Id:D};customer={customer};amountIrr={amountIrr};version=1;actor={actor.TelegramId};operationKey={CreditorBalanceOperationKey(claim.Id)}"));
        return record;
    }

    // GET /api/customers/{id}/creditor-balance — reader roles Owner/Manager/Operator/Accountant.
    // Approved creditor balance is the sum of approved records only; pending/rejected records are
    // kept as audit history and never counted or auto-offset.
    internal CustomerCreditorBalanceView ReadCustomerCreditorBalance(StaffAccount actor, Guid customerId)
    {
        lock (gate)
        {
            if (actor.Role is not (StaffRole.Owner or StaffRole.Manager or StaffRole.Operator or StaffRole.Accountant))
                throw new ScopeDenied();
            var profile = Customer(customerId);
            var records = state.CreditorBalances.Where(item => item.Customer == profile.KimiaCode)
                .OrderBy(item => item.CreatedAt).ThenBy(item => item.Id).ToArray();
            var approved = 0L;
            foreach (var record in records.Where(item => item.Status == CreditorBalanceApproved))
                approved = checked(approved + record.AmountIrr);
            return new(profile.Id, profile.KimiaCode, IrrText(approved),
                records.Select(CreditorBalanceViewOf).ToArray());
        }
    }

    // POST /api/payment-splits/{paymentId}/creditor-balance/preview — Accountant only, read-only:
    // validates the pending record/version and the requested decision, changes nothing.
    internal CreditorBalancePreview PreviewCreditorBalance(StaffAccount actor, Guid paymentId, CreditorBalanceInput input)
    {
        lock (gate)
        {
            if (!IsCurrentActor(actor)) throw new ScopeDenied();
            RequireCreditorBalanceAccountant(actor);
            var record = CreditorBalanceFor(paymentId) ?? throw new ReviewConflict();
            if (record.Status != CreditorBalancePending || input.ExpectedVersion != record.Version) throw new ReviewConflict();
            var (decision, nextStatus, reason) = CreditorBalanceDecision(record, input);
            return new(record.PaymentId, record.Id, record.Customer, IrrText(record.AmountIrr), record.Status,
                decision, nextStatus, reason, record.Version, CreditorBalanceOperationKey(record.PaymentId));
        }
    }

    // POST /api/payment-splits/{paymentId}/creditor-balance/confirm — Accountant only with the
    // existing sensitive panel approval/independence (WithPanelApproval + Telegram PanelOperation).
    // pending -> approved (exact surplus, AmountIrr == pending amount) or pending -> rejected
    // (AmountIrr == 0 with reason, no creditor balance created). Stale ExpectedVersion, a different
    // decision or a foreign decision actor is 409; replaying the exact applied decision is
    // idempotent (same record, no second effect, no version bump, no new audit row).
    internal CreditorBalanceView ConfirmCreditorBalance(StaffAccount actor, Guid paymentId, CreditorBalanceInput input)
    {
        lock (gate)
        {
            if (!IsCurrentActor(actor)) throw new ScopeDenied();
            RequireCreditorBalanceAccountant(actor);
            var record = CreditorBalanceFor(paymentId) ?? throw new ReviewConflict();
            if (record.Status != CreditorBalancePending)
            {
                if (CreditorBalanceReplay(record, actor.TelegramId, input)) return CreditorBalanceViewOf(record);
                throw new ReviewConflict();
            }
            if (input.ExpectedVersion != record.Version) throw new ReviewConflict();
            var (decision, nextStatus, reason) = CreditorBalanceDecision(record, input);
            var saved = record with
            {
                Status = nextStatus, Version = checked(record.Version + 1),
                ApprovedBy = actor.TelegramId, ApprovedAt = clock.GetUtcNow(), Reason = reason
            };
            SaveSecurity(() =>
            {
                state.CreditorBalances[state.CreditorBalances.IndexOf(record)] = saved;
                Log("creditor_balance", null, null, string.Create(CultureInfo.InvariantCulture,
                    $"action={decision};status={nextStatus};payment={paymentId:D};customer={record.Customer};amountIrr={record.AmountIrr};version={saved.Version};actor={actor.TelegramId};operationKey={CreditorBalanceOperationKey(paymentId)};reason={(reason is null ? "none" : "provided")}"));
            });
            return CreditorBalanceViewOf(saved);
        }
    }
}
