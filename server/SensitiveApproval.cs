using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

internal enum CustomerApprovalAction { Status, GroupRevoke, RepresentativeEdit, RepresentativeGrant, RepresentativeRevoke, NonPayment, SplitReport, SplitApprove, Panel }
internal sealed record PanelOperation(string Label);
internal sealed record CustomerApprovalScope(CustomerApprovalAction Action);
internal sealed record CustomerApprovalIntent(Guid CustomerId, Guid? RepresentativeId, CustomerApprovalAction Action,
    string Method, string Path, string ContentType, byte[] BodyDigest, long ExpectedVersion, long? ChatId);
// APR-01: in-panel challenge requester identity (panel session account only; legacy access-key actors
// keep the unchanged Telegram-only approval path). No secret, token or Telegram id is recorded here.
internal sealed record CustomerApprovalRequester(Guid AccountId, Guid SessionId, string DisplayName, string Username, StaffRole Role);
internal sealed record CustomerApprovalChallenge(Guid Id, long Actor, CustomerApprovalIntent Intent, string Stamp,
    byte[] CodeDigest, DateTimeOffset Expires, bool Confirmed = false, DateTimeOffset CreatedAt = default,
    string Operation = "", CustomerApprovalRequester? InPanelRequester = null, Guid? ConfirmedByAccountId = null,
    StaffRole? ConfirmedByRole = null);
// Command is the legacy Telegram /approve command and is present only while that adapter is active;
// in-panel challenges (second-actor panel session approval, no Passkey) carry no Telegram command.
internal sealed record CustomerApprovalPrompt(Guid Id, string? Command, DateTimeOffset Expires, string Action);
internal sealed record CustomerApprovalReceipt(Guid CustomerId, string Stamp, CustomerApprovalAction Action = CustomerApprovalAction.Panel);

// APR-02B — Owner/admin approval gate migration (backend). An Owner/admin gate is an existing
// sensitive endpoint whose panel authority includes the Owner role, or an Owner-only endpoint that
// invokes the approval adapter directly (for example the dossier evidence download). Panel-session
// requesters on these gates are approved only through the published APR-01 independent Manager
// in-panel channel: the in-panel challenge carries no Telegram command or secret, there is no
// implicit Telegram fallback for the migrated panel action and no legacy 64-character key fallback
// into that channel, and the recorded requester session is revalidated live when the challenge is
// issued and when the exact-intent approval is consumed. Legacy access-key requesters keep the
// unchanged Telegram-only gate (no in-panel fallback). No approver matrix, expiry, factor or role
// policy is changed by this classification.
internal static class OwnerAdminApprovalGate
{
    internal static bool Applies(HttpContext context)
    {
        var endpoint = context.GetEndpoint();
        var access = endpoint?.Metadata.GetMetadata<PanelAccess>();
        if (access is null || !access.Roles.Contains(StaffRole.Owner)) return false;
        return access.Sensitive || endpoint?.Metadata.GetMetadata<PanelOperation>() is not null;
    }
}

// Only explicitly scoped panel, CM and non-payment routes are enabled. All other sensitive routes retain their
// existing default-deny behavior until their own version/intent contracts are reviewed.
sealed class TelegramSensitiveApproval(Pilot pilot, Telegram telegram) : ISensitiveApproval
{
    internal const string Header = "X-GoldSettle-Approval";
    private const int BodyLimit = 16 * 1024;
    public bool IsApproved(HttpContext context, StaffAccount account) => false;

    public async Task<bool> AuthorizeAsync(HttpContext context, StaffAccount account)
    {
        var scope = context.GetEndpoint()?.Metadata.GetMetadata<CustomerApprovalScope>();
        var panel = context.GetEndpoint()?.Metadata.GetMetadata<PanelOperation>();
        // APR-01: a panel-session actor may use the approved in-panel independent Manager channel
        // without Telegram; legacy access-key actors keep the unchanged Telegram-only behaviour.
        var inPanel = context.Items[typeof(PanelSessionContext)] is PanelSessionContext;
        if (panel is not null && !telegram.Enabled && !inPanel)
        {
            context.Response.StatusCode = 403;
            await context.Response.WriteAsJsonAsync(new { error = "برای تأیید این عملیات، ربات تلگرام باید فعال باشد." });
            return false;
        }
        var report = scope?.Action is CustomerApprovalAction.NonPayment or CustomerApprovalAction.SplitReport;
        var split = scope?.Action is CustomerApprovalAction.SplitReport;
        // C11E — member-scoped representative access reuses the customer-scoped approval scope:
        // the action comes from the body (like the split route) and the customer id from the chat's
        // active binding instead of an {id} route value.
        var memberRepresentative = panel is null &&
            scope?.Action is CustomerApprovalAction.RepresentativeGrant or CustomerApprovalAction.RepresentativeRevoke &&
            context.Request.RouteValues.ContainsKey("chatId");
        long memberChat = 0, memberUser = 0;
        Guid id = Guid.Empty;
        if (panel is null && (scope is null || account.Role != (report ? StaffRole.Operator : StaffRole.Owner) || (!telegram.Enabled && !inPanel) ||
            context.Request.QueryString.HasValue ||
            (memberRepresentative
                ? !long.TryParse(context.Request.RouteValues["chatId"]?.ToString(), out memberChat) || memberChat >= 0 ||
                  !long.TryParse(context.Request.RouteValues["userId"]?.ToString(), out memberUser) || memberUser <= 0
                : !Guid.TryParse(context.Request.RouteValues[report ? "paymentId" : "id"]?.ToString(), out id)))) return false;
        if (memberRepresentative)
        {
            if (pilot.MemberRouteCustomerId(memberChat) is not Guid bound) return false;
            id = bound;
        }
        var request = context.Request;
        if (panel is not null && HttpMethods.IsGet(request.Method))
        {
            var read = new CustomerApprovalIntent(Guid.Empty, null, CustomerApprovalAction.Panel,
                request.Method, request.Path.Value!, "", SHA256.HashData(Encoding.UTF8.GetBytes(request.QueryString.Value ?? "")), 0, null);
            return await Challenge(context, account, read, panel);
        }
        // Panel operations are bound to method, path and exact body digest; C11B adds PUT for staff updates.
        if (panel is not null && ((!HttpMethods.IsPost(request.Method) && !HttpMethods.IsPut(request.Method)) || request.QueryString.HasValue)) return false;
        var limit = request.Path == "/api/intake/manual" ? 12 * 1024 * 1024 : BodyLimit;
        // Exact bytes are hashed and then replayed to ASP.NET model binding. No transformed payload.
        if (request.ContentLength > limit || request.ContentType is not { } contentType ||
            !contentType.Split(';')[0].Trim().Equals("application/json", StringComparison.OrdinalIgnoreCase)) return false;
        request.EnableBuffering(bufferThreshold: BodyLimit, bufferLimit: limit + 1);
        byte[] raw;
        try
        {
            using var output = new MemoryStream();
            var buffer = new byte[4096];
            int count;
            while ((count = await request.Body.ReadAsync(buffer, context.RequestAborted)) != 0)
            {
                if (output.Length + count > limit) return false;
                output.Write(buffer, 0, count);
            }
            raw = output.ToArray();
        }
        catch (IOException) { return false; }
        finally { request.Body.Position = 0; }

        Guid? repId = Guid.TryParse(request.RouteValues["repId"]?.ToString(), out var rep) ? rep : null;
        long expectedVersion;
        long? chatId = null;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var body = doc.RootElement;
            if (body.ValueKind != JsonValueKind.Object ||
                body.EnumerateObject().Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != body.EnumerateObject().Count()) return false;
            if (panel is not null && !report)
            {
                scope = new CustomerApprovalScope(CustomerApprovalAction.Panel);
                expectedVersion = 0;
            }
            else
            {
                if (split)
                {
                    // The split route serves both the approve and the report action; each
                    // keeps its own scope and bound-state stamp instead of falling back to Panel.
                    var operation = body.GetProperty("action").GetString();
                    if (operation == "approve") scope = new CustomerApprovalScope(CustomerApprovalAction.SplitApprove);
                    else if (operation != "report_non_payment") return false;
                    if (!Guid.TryParse(request.RouteValues["paymentId"]?.ToString(), out id)) return false;
                }
                if (memberRepresentative)
                {
                    var operation = body.GetProperty("action").GetString();
                    if (operation == "grant") scope = new CustomerApprovalScope(CustomerApprovalAction.RepresentativeGrant);
                    else if (operation == "revoke") scope = new CustomerApprovalScope(CustomerApprovalAction.RepresentativeRevoke);
                    else return false;
                    if (!body.TryGetProperty("representativeId", out var memberRep) || memberRep.ValueKind != JsonValueKind.String ||
                        !Guid.TryParse(memberRep.GetString(), out var memberRepId)) return false;
                    repId = memberRepId;
                    chatId = memberChat;
                }
                if (!body.TryGetProperty("expectedVersion", out var version) || !version.TryGetInt64(out expectedVersion) || expectedVersion <= 0)
                    throw new PilotException("نسخه معتبر رکورد برای تأیید مستقل لازم است.");
                if (scope!.Action == CustomerApprovalAction.SplitReport &&
                    (account.Role != StaffRole.Operator || !Guid.TryParse(request.RouteValues["paymentId"]?.ToString(), out id))) return false;
                if (scope.Action == CustomerApprovalAction.GroupRevoke)
                    chatId = CustomerIdentifiers.GroupId(body.GetProperty("chatId"));
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException)
        { throw new PilotException("درخواست تأیید مستقل معتبر نیست."); }
        var intent = new CustomerApprovalIntent(id, repId, scope.Action, request.Method, request.Path.Value!, contentType,
            SHA256.HashData(raw), expectedVersion, chatId);
        return await Challenge(context, account, intent, panel);
    }

    private async Task<bool> Challenge(HttpContext context, StaffAccount account,
        CustomerApprovalIntent intent, PanelOperation? panel)
    {
        if (context.Request.Headers.TryGetValue(Header, out var supplied))
        {
            if (supplied.Count != 1 || !Guid.TryParseExact(supplied[0], "D", out var approvalId)) return false;
            var receipt = pilot.ConsumeCustomerApproval(account, approvalId, intent);
            if (receipt is null)
            {
                if (pilot.AwaitingConfirmation(account, approvalId, intent))
                {
                    context.Response.StatusCode = 403;
                    await context.Response.WriteAsJsonAsync(new { approvalPending = true }, context.RequestAborted);
                }
                return false;
            }
            context.Items[typeof(CustomerApprovalReceipt)] = receipt;
            return true;
        }
        var session = context.Items[typeof(PanelSessionContext)] as PanelSessionContext;
        // APR-02B — Owner/admin approval gate migration: an Owner/admin gate requested by a panel
        // session is approved only inside the panel by an independent Manager (no `command`, no
        // Telegram round-trip and no implicit Telegram fallback); StartCustomerApproval revalidates
        // the recorded panel requester session live before the challenge is issued. A legacy
        // 64-character key requester has no panel session and keeps the unchanged Telegram-only
        // gate (no in-panel fallback).
        var ownerAdmin = OwnerAdminApprovalGate.Applies(context);
        var requester = session is null ? null : new CustomerApprovalRequester(session.AccountId, session.SessionId,
            session.DisplayName, session.Username, session.Role);
        var prompt = pilot.StartCustomerApproval(account, intent, panel?.Label, requester);
        if (ownerAdmin && session is not null && prompt.Command is not null)
        {
            // Defensive fail-closed invariant: a panel-session Owner/admin gate never downgrades to
            // a Telegram command; retire the challenge instead of returning a secret.
            pilot.CancelPanelApproval(account, prompt.Id);
            return false;
        }
        if (ownerAdmin && session is null && prompt.Command is null)
        {
            // Defensive fail-closed invariant: a legacy access-key Owner/admin gate never downgrades
            // into the in-panel channel.
            pilot.CancelPanelApproval(account, prompt.Id);
            return false;
        }
        context.Response.StatusCode = 403;
        if (prompt.Command is null)
        {
            // In-panel independent approval: no Telegram command or secret is returned; an authorized
            // independent Manager session approves or rejects the exact-intent challenge in the panel.
            await context.Response.WriteAsJsonAsync(new
            {
                error = "تأیید مستقل توسط مدیر دیگر در پنل لازم است.",
                approvalRequired = true,
                approval = new { id = prompt.Id, action = prompt.Action, expires = prompt.Expires }
            }, context.RequestAborted);
        }
        else
        {
            await context.Response.WriteAsJsonAsync(new
            {
                error = "تأیید مستقل در گفت‌وگوی خصوصی حساب مجاز با ربات لازم است.",
                approvalRequired = true,
                approval = panel is null ? prompt : prompt with { Action = panel.Label }
            }, context.RequestAborted);
        }
        return false;
    }

    // Private approval text is a credential, even when sent to the wrong chat or edited.
    // Preserve the durable envelope/cursor but never persist its raw value.
    internal static bool IsApprovalMessage(JsonElement update)
    {
        foreach (var name in new[] { "message", "edited_message" })
            if (update.TryGetProperty(name, out var message))
                foreach (var field in new[] { "text", "caption" })
                    if (message.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String &&
                        value.GetString()!.TrimStart().StartsWith("/approve", StringComparison.OrdinalIgnoreCase))
                        return true;
        return false;
    }
}

sealed partial class Pilot
{
    // One in-flight challenge per actor. Restart intentionally invalidates all grants.
    private readonly Dictionary<Guid, CustomerApprovalChallenge> customerApprovals = [];
    private void RestoreCustomerApprovals(KeyValuePair<Guid, CustomerApprovalChallenge>[] before)
    {
        customerApprovals.Clear();
        foreach (var item in before) customerApprovals.Add(item.Key, item.Value);
    }

    private string ApprovalStamp(Guid id, CustomerApprovalAction? action = null)
    {
        if (action == CustomerApprovalAction.Panel)
            return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new {
                state.Bindings, state.Groups, state.Representatives,
                profiles = state.CustomerProfiles.Select(x => new { x.Id, x.Version, x.Status })
            })));
        if (action is CustomerApprovalAction.NonPayment or CustomerApprovalAction.SplitReport or CustomerApprovalAction.SplitApprove)
            return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new {
                claim = state.PaymentClaims.SingleOrDefault(x => x.Id == id),
                postings = state.Postings.Where(x => x.PaymentId == id),
                reports = state.NonPaymentReports.Where(x => x.PaymentId == id)
            })));
        var profile = Customer(id);
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            profile.Id, profile.Version,
            bindings = state.Bindings.Where(x => x.Customer == profile.KimiaCode)
                .Select(x => new { x.ChatId, x.Version, x.RevokedAt }),
            reps = state.Representatives.Where(x => x.CustomerId == id)
                .Select(x => new { x.Id, x.Version })
        })));
    }

    private void CheckIntent(StaffAccount actor, CustomerApprovalIntent intent)
    {
        // Role is checked by PanelAccess before the challenge, and again on replay.
        if (intent.Action == CustomerApprovalAction.Panel) return;
        if (intent.Action is CustomerApprovalAction.NonPayment or CustomerApprovalAction.SplitReport or CustomerApprovalAction.SplitApprove)
        {
            var claim = state.PaymentClaims.SingleOrDefault(x => x.Id == intent.CustomerId);
            if (claim is null || state.Messages.SingleOrDefault(x => x.Id == claim.Evidence.MessageId) is not { } row ||
                !CanReadSplit(actor, row, claim)) throw new ScopeDenied();
            if (intent.Action == CustomerApprovalAction.SplitApprove)
            {
                if (claim.Split is null || !CanApproveSplit(actor) ||
                    claim.Split.Proposals[^1].Version != intent.ExpectedVersion) throw new ReviewConflict();
                return;
            }
            if (!CanReportNonPayment(actor, row, claim)) throw new ScopeDenied();
            if ((intent.Action == CustomerApprovalAction.SplitReport) != (claim.Split is not null) ||
                (claim.Split?.Proposals[^1].Version ?? claim.ReviewVersion) != intent.ExpectedVersion) throw new ReviewConflict();
            return;
        }
        CustomerOwner(actor);
        var profile = Customer(intent.CustomerId);
        switch (intent.Action)
        {
            case CustomerApprovalAction.Status:
                if (profile.Version != intent.ExpectedVersion) throw new CustomerConflict();
                break;
            case CustomerApprovalAction.GroupRevoke:
                if (intent.ChatId is not long chat || ActiveBinding(chat) is not { } binding ||
                    binding.Customer != profile.KimiaCode) throw new ScopeDenied();
                if (binding.Version != intent.ExpectedVersion) throw new CustomerConflict();
                break;
            default:
                if (intent.RepresentativeId is not Guid rep) throw new ScopeDenied();
                if (Representative(intent.CustomerId, rep).Version != intent.ExpectedVersion) throw new CustomerConflict();
                break;
        }
    }

    private static string ApprovalActionLabel(CustomerApprovalAction action) => action switch
    {
        CustomerApprovalAction.Status => "تغییر وضعیت مشتری",
        CustomerApprovalAction.GroupRevoke => "لغو اتصال گروه",
        CustomerApprovalAction.RepresentativeEdit => "ویرایش نماینده",
        CustomerApprovalAction.RepresentativeGrant => "اعطای دسترسی نماینده",
        CustomerApprovalAction.NonPayment or CustomerApprovalAction.SplitReport => "گزارش عدم واریز و اصلاح خودکار",
        CustomerApprovalAction.SplitApprove => "تأیید تقسیم پرداخت",
        _ => "لغو دسترسی نماینده"
    };
    // APR-01: in-panel fields/approver decision are appended before the final outcome field so existing
    // audit readers keep the unchanged format; no code, token, password or other secret is ever logged.
    private void ApprovalAudit(CustomerApprovalChallenge challenge, string outcome, Guid? approverAccountId = null,
        StaffRole? approverRole = null, string? reason = null) =>
        Log("sensitive_approval", null, null,
            $"actor={challenge.Actor};id={challenge.Id};customer={challenge.Intent.CustomerId};action={challenge.Intent.Action};representative={challenge.Intent.RepresentativeId};group={challenge.Intent.ChatId};method={challenge.Intent.Method};path={challenge.Intent.Path};version={challenge.Intent.ExpectedVersion};requestSha256={Convert.ToHexString(challenge.Intent.BodyDigest)}"
            + (challenge.InPanelRequester is { } requester ? $";requesterAccount={requester.AccountId:D};requesterRole={StaffRoleKey(requester.Role)};operation={challenge.Operation}" : "")
            + (approverAccountId is { } approver ? $";approverAccount={approver:D};approverRole={StaffRoleKey(approverRole!.Value)}" : "")
            + (reason is null ? "" : $";reason={reason}")
            + $";outcome={outcome}");

    internal CustomerApprovalPrompt StartCustomerApproval(StaffAccount actor, CustomerApprovalIntent intent,
        string? operation = null, CustomerApprovalRequester? inPanelRequester = null)
    {
        lock (gate)
        {
            CheckIntent(actor, intent);
            // APR-02B: an in-panel (Owner/admin gate) challenge binds the exact requesting panel
            // session; the requester must still be a live, authorized session at issuance.
            if (inPanelRequester is { } requester && !PanelApprovalRequesterLive(requester)) throw new ScopeDenied();
            var code = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            var now = clock.GetUtcNow();
            var label = operation ?? ApprovalActionLabel(intent.Action);
            var challenge = new CustomerApprovalChallenge(Guid.NewGuid(), actor.TelegramId, intent, ApprovalStamp(intent.CustomerId, intent.Action),
                SHA256.HashData(Encoding.UTF8.GetBytes(code)), now.AddMinutes(3), false, now, label, inPanelRequester);
            SaveSecurity(() =>
            {
                foreach (var old in customerApprovals.Values.Where(x => x.Actor == actor.TelegramId))
                    ApprovalAudit(old, "superseded");
                ApprovalAudit(challenge, "issued");
            });
            foreach (var old in customerApprovals.Values.Where(x => x.Actor == actor.TelegramId).ToArray())
            {
                customerApprovals.Remove(old.Id);
                RetireApproval(old);
            }
            customerApprovals.Add(challenge.Id, challenge);
            // Only the unchanged Telegram adapter returns a /approve command; the in-panel channel
            // returns no command and no secret at all.
            return new(challenge.Id, inPanelRequester is null ? "/approve " + code : null, challenge.Expires, label);
        }
    }

    // Called only inside the private, unedited account update capture boundary. Save() is deferred
    // by CaptureTelegram so the audit, redacted envelope and offset commit together.
    internal bool ConfirmCustomerApproval(long actor, string code)
    {
        lock (gate)
        {
            if (!capturing || code.Length != 32 || !code.All(Uri.IsHexDigit)) return false;
            var digest = SHA256.HashData(Encoding.UTF8.GetBytes(code.ToUpperInvariant()));
            var challenge = customerApprovals.Values.SingleOrDefault(x => x.Actor == actor &&
                CryptographicOperations.FixedTimeEquals(x.CodeDigest, digest));
            if (challenge is null || (!IsOwner(actor) && challenge.Intent.Action is not (CustomerApprovalAction.Panel or CustomerApprovalAction.NonPayment or CustomerApprovalAction.SplitReport or CustomerApprovalAction.SplitApprove)) || challenge.Confirmed || challenge.Expires <= clock.GetUtcNow() ||
                challenge.Stamp != ApprovalStamp(challenge.Intent.CustomerId, challenge.Intent.Action)) return false;
            SaveSecurity(() => ApprovalAudit(challenge, "confirmed"));
            customerApprovals[challenge.Id] = challenge with { Confirmed = true };
            return true;
        }
    }

    internal CustomerApprovalReceipt? ConsumeCustomerApproval(StaffAccount actor, Guid id, CustomerApprovalIntent intent)
    {
        lock (gate)
        {
            if (!customerApprovals.TryGetValue(id, out var challenge) || challenge.Actor != actor.TelegramId ||
                !challenge.Confirmed || challenge.Expires <= clock.GetUtcNow()) return null;
            // APR-02B: an in-panel Owner/admin gate approval is consumed once only while the recorded
            // requesting panel session is still live and authorized; otherwise it fails closed.
            if (challenge.InPanelRequester is { } panelRequester && !PanelApprovalRequesterLive(panelRequester)) return null;
            var original = challenge.Intent;
            if (original.CustomerId != intent.CustomerId || original.RepresentativeId != intent.RepresentativeId ||
                original.Action != intent.Action || original.Method != intent.Method || original.Path != intent.Path ||
                original.ContentType != intent.ContentType || original.ExpectedVersion != intent.ExpectedVersion ||
                original.ChatId != intent.ChatId || !CryptographicOperations.FixedTimeEquals(original.BodyDigest, intent.BodyDigest) ||
                challenge.Stamp != ApprovalStamp(intent.CustomerId, intent.Action)) return null;
            CheckIntent(actor, intent);
            // Persist the consumed audit before permitting any mutation. A failed operation
            // never returns an approval to the caller; a new approval is mandatory.
            SaveSecurity(() => ApprovalAudit(challenge, "consumed", challenge.ConfirmedByAccountId, challenge.ConfirmedByRole));
            customerApprovals.Remove(id);
            RetireApproval(challenge);
            return new(intent.CustomerId, challenge.Stamp, intent.Action);
        }
    }

    internal bool AwaitingConfirmation(StaffAccount actor, Guid id, CustomerApprovalIntent intent)
    {
        lock (gate)
        {
            return customerApprovals.TryGetValue(id, out var challenge) && !challenge.Confirmed &&
                challenge.Actor == actor.TelegramId && challenge.Expires > clock.GetUtcNow() &&
                challenge.Intent == (intent with { BodyDigest = challenge.Intent.BodyDigest }) &&
                CryptographicOperations.FixedTimeEquals(challenge.Intent.BodyDigest, intent.BodyDigest);
        }
    }

    internal void CancelPanelApproval(StaffAccount actor, Guid id)
    {
        lock (gate)
        {
            if (!customerApprovals.TryGetValue(id, out var challenge) || challenge.Actor != actor.TelegramId ||
                challenge.Intent.Action is not (CustomerApprovalAction.Panel or CustomerApprovalAction.NonPayment or CustomerApprovalAction.SplitReport or CustomerApprovalAction.SplitApprove)) return;
            SaveSecurity(() => ApprovalAudit(challenge, "cancelled"));
            customerApprovals.Remove(id);
            RetireApproval(challenge);
        }
    }

    internal void CancelCustomerApproval(StaffAccount actor, Guid customerId, Guid approvalId)
    {
        lock (gate)
        {
            CustomerOwner(actor);
            if (!customerApprovals.TryGetValue(approvalId, out var challenge) ||
                challenge.Actor != actor.TelegramId || challenge.Intent.CustomerId != customerId) return;
            SaveSecurity(() => ApprovalAudit(challenge, "cancelled"));
            customerApprovals.Remove(approvalId);
            RetireApproval(challenge);
        }
    }

    internal void WithPanelApproval(HttpContext context, Action mutate) =>
        WithPanelApproval(context, () => { mutate(); return true; });

    internal T WithPanelApproval<T>(HttpContext context, Func<T> mutate)
    {
        lock (gate)
        {
            // C11J: the actor authenticated for this request must still be current (active directory
            // entry or unsuperseded legacy config account) before any sensitive mutation. APR-01: a
            // live in-memory panel session actor is revalidated against the live account/credential.
            if (context.Items[typeof(StaffAccount)] is not StaffAccount actor || !IsCurrentActorForApproval(actor))
                throw new ScopeDenied();
            if (context.Items.TryGetValue(typeof(CustomerApprovalReceipt), out var value) &&
                (value is not CustomerApprovalReceipt receipt ||
                 receipt.Stamp != ApprovalStamp(Guid.Empty, CustomerApprovalAction.Panel))) throw new CustomerConflict();
            return mutate();
        }
    }

    internal T WithCustomerApproval<T>(HttpContext context, Guid id, Func<T> mutate)
    {
        lock (gate)
        {
            // C11J: the actor authenticated for this request must still be current (active directory
            // entry or unsuperseded legacy config account) before any sensitive mutation. APR-01: a
            // live in-memory panel session actor is revalidated against the live account/credential.
            if (context.Items[typeof(StaffAccount)] is not StaffAccount actor || !IsCurrentActorForApproval(actor))
                throw new ScopeDenied();
            // The production adapter consumptively authorizes the exact body in middleware;
            // this second check closes the race between middleware and resource mutation.
            if (context.Items.TryGetValue(typeof(CustomerApprovalReceipt), out var value) &&
                (value is not CustomerApprovalReceipt receipt || (receipt.CustomerId == Guid.Empty
                    ? receipt.Stamp != ApprovalStamp(Guid.Empty, CustomerApprovalAction.Panel)
                    : receipt.CustomerId != id || !ReceiptMatchesScope(receipt, context) || receipt.Stamp != ApprovalStamp(id, receipt.Action))))
                throw new CustomerConflict();
            return mutate();
        }
    }

    private static bool ReceiptMatchesScope(CustomerApprovalReceipt receipt, HttpContext context)
    {
        var expected = context.GetEndpoint()?.Metadata.GetMetadata<CustomerApprovalScope>()?.Action ?? CustomerApprovalAction.Panel;
        return receipt.Action == expected ||
            expected == CustomerApprovalAction.SplitReport && receipt.Action == CustomerApprovalAction.SplitApprove ||
            expected == CustomerApprovalAction.RepresentativeGrant && receipt.Action == CustomerApprovalAction.RepresentativeRevoke;
    }
}
