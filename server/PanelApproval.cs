using System.Text.Json;
using Microsoft.AspNetCore.Http;

// APR-01 (revision 4.17, 2027-01-01) — in-panel independent approval channel backend.
//
// Owner answer §AG / Q-AUTH-11 + Q-AUTH-13: an authorized independent Manager approves inside the
// panel (second actor panel session, no Passkey this phase); no self-approval; existing scope/authority,
// role gates, exact-intent challenge, stamp/version revalidation and financial controls are retained.
// No new authority matrix, approval factor or expiry policy is invented: pending challenges keep the
// existing exact-intent contract (method/path/content type/body digest/expected version) and the existing
// single-use challenge lifetime; approve/reject only confirm or invalidate the requester's own challenge,
// and the requester must retry the original sensitive request with X-GoldSettle-Approval so the existing
// ConsumeCustomerApproval path re-checks the actor, role, credential version, version and exact intent
// and consumes the approval once. Existing Telegram business and Telegram approval remain unchanged
// until APR-04; legacy 64-character keys are never accepted by this channel (session only, no fallback).
// Challenges live only in the existing in-memory registry: a restart invalidates them. Audit entries
// never contain a code, token, password or other secret.

internal sealed record PanelApprovalRequesterView(Guid AccountId, string DisplayName, string Role);

internal sealed record PanelApprovalInboxItem(Guid Id, string Operation, PanelApprovalRequesterView RequestedBy,
    DateTimeOffset RequestedAt, DateTimeOffset ExpiresAt, string Status);

// 404 for an unknown / expired-out-of-window approval id; 409 when the known challenge is no longer pending.
sealed class PanelApprovalNotFound : Exception;
sealed class PanelApprovalConflict(string message) : Exception(message);

static class PanelApprovalRequests
{
    private const int MaxReasonLength = 500;

    // Approve carries exactly {} (or an empty body) — no password, Passkey or WebAuthn field.
    internal static Task ValidateApproveAsync(HttpContext context) => PanelAuthRequests.ValidateEmptyObjectAsync(context);

    // Reject carries { "reason": "<optional string>" } only; malformed/unknown/duplicate/control text => 400.
    internal static async Task<string?> ParseRejectAsync(HttpContext context)
    {
        var body = await PanelAuthRequests.ReadObjectAsync(context, allowEmpty: true);
        if (body.ValueKind == JsonValueKind.Undefined) return null;
        string? reason = null;
        var seen = false;
        foreach (var property in body.EnumerateObject())
        {
            if (property.Name != "reason" || seen || property.Value.ValueKind != JsonValueKind.String)
                throw new PilotException(PanelAuth.InvalidRequestMessage);
            seen = true;
            reason = property.Value.GetString() ?? throw new PilotException(PanelAuth.InvalidRequestMessage);
        }
        if (reason is null) return null;
        if (reason.Length > MaxReasonLength || reason.Any(ch => ch < 0x20 || ch == 0x7F))
            throw new PilotException(PanelAuth.InvalidRequestMessage);
        return reason;
    }

    // Audit fields are ';'-separated, so the optional rejection reason is escaped and stays data only.
    internal static string AuditReason(string reason) => reason
        .Replace("%", "%25", StringComparison.Ordinal)
        .Replace(";", "%3B", StringComparison.Ordinal)
        .Replace("=", "%3D", StringComparison.Ordinal);
}

sealed partial class Pilot
{
    // Retired challenge tombstones (id -> original expiry) distinguish "no longer pending" (409) from
    // "unknown id" (404) for the in-panel channel; metadata only, never a secret, pruned at expiry.
    private readonly Dictionary<Guid, DateTimeOffset> customerApprovalRetired = [];

    private void RetireApproval(CustomerApprovalChallenge challenge)
    {
        var now = clock.GetUtcNow();
        foreach (var stale in customerApprovalRetired.Where(item => item.Value <= now).Select(item => item.Key).ToArray())
            customerApprovalRetired.Remove(stale);
        customerApprovalRetired[challenge.Id] = challenge.Expires;
    }

    private void PruneRetiredApprovals()
    {
        var now = clock.GetUtcNow();
        foreach (var stale in customerApprovalRetired.Where(item => item.Value <= now).Select(item => item.Key).ToArray())
            customerApprovalRetired.Remove(stale);
    }

    // A live panel session actor is revalidated against the live account/credential (the same checks the
    // request middleware and AUTH-02 session resolution apply); legacy directory/config actors keep the
    // unchanged IsCurrentActor check. Used only by WithPanelApproval / WithCustomerApproval.
    internal bool IsCurrentPanelSessionActor(StaffAccount actor)
    {
        if (actor.PanelAccountId is not Guid accountId || actor.PanelSessionId is not Guid sessionId) return false;
        if (!panelSessionIdsByActorKey.TryGetValue(actor.TelegramId, out var mapped) || mapped != sessionId) return false;
        if (!panelSessionsById.TryGetValue(sessionId, out var session)) return false;
        if (session.AccountId != accountId || session.Role != actor.Role || clock.GetUtcNow() >= session.ExpiresAt) return false;
        var (account, credential) = PanelCredentialFor(accountId);
        return account is { Active: true } && account.Version == session.AccountVersion &&
            credential is not null && credential.Version == session.CredentialVersion &&
            !credential.MustChangePassword && PanelRoleAuthorized(account, session.Role);
    }

    private bool IsCurrentActorForApproval(StaffAccount actor) =>
        IsCurrentActor(actor) || IsCurrentPanelSessionActor(actor);

    private bool PanelSessionLive(PanelSessionContext session)
    {
        if (!panelSessionsById.TryGetValue(session.SessionId, out var live) ||
            live.AccountId != session.AccountId || live.Role != session.Role || clock.GetUtcNow() >= live.ExpiresAt) return false;
        var (account, credential) = PanelCredentialFor(live.AccountId);
        return account is { Active: true } && account.Version == live.AccountVersion &&
            credential is not null && credential.Version == live.CredentialVersion &&
            !credential.MustChangePassword && PanelRoleAuthorized(account, live.Role);
    }

    // The requester's session/challenge must still be actionable: the challenge is bound to the exact
    // requesting session actor key, so an expired/logged-out/revoked/changed requester session makes the
    // challenge no longer pending (409) and it disappears from the inbox; the retry would fail closed anyway.
    private bool RequesterSessionLive(CustomerApprovalChallenge challenge)
    {
        if (challenge.InPanelRequester is not { } requester) return false;
        if (!panelSessionIdsByActorKey.TryGetValue(challenge.Actor, out var sessionId) || sessionId != requester.SessionId) return false;
        if (!panelSessionsById.TryGetValue(sessionId, out var session)) return false;
        if (session.AccountId != requester.AccountId || session.Role != requester.Role || clock.GetUtcNow() >= session.ExpiresAt) return false;
        var (account, credential) = PanelCredentialFor(session.AccountId);
        return account is { Active: true } && account.Version == session.AccountVersion &&
            credential is not null && credential.Version == session.CredentialVersion &&
            !credential.MustChangePassword && PanelRoleAuthorized(account, session.Role);
    }

    // Eligibility from the exact owner answer: an active second-actor panel session whose selected role is
    // Manager (independent Manager approval inside the panel). Legacy access-key actors and other roles are
    // never eligible (403); no per-operation approver matrix is invented here.
    private static void RequireManagerApprover(PanelSessionContext session)
    {
        if (session.Role != StaffRole.Manager) throw new ScopeDenied();
    }

    internal PanelApprovalInboxItem[] PanelApprovalInbox(PanelSessionContext session)
    {
        lock (gate)
        {
            RequireManagerApprover(session);
            if (!PanelSessionLive(session)) throw new ScopeDenied();
            var now = clock.GetUtcNow();
            return customerApprovals.Values
                .Where(challenge => challenge.InPanelRequester is { } requester &&
                    requester.AccountId != session.AccountId &&
                    !challenge.Confirmed &&
                    challenge.Expires > now &&
                    RequesterSessionLive(challenge))
                .OrderBy(challenge => challenge.CreatedAt).ThenBy(challenge => challenge.Id)
                .Select(challenge => new PanelApprovalInboxItem(challenge.Id, challenge.Operation,
                    new PanelApprovalRequesterView(challenge.InPanelRequester!.AccountId, challenge.InPanelRequester.DisplayName,
                        StaffRoleKey(challenge.InPanelRequester.Role)),
                    challenge.CreatedAt, challenge.Expires, "pending"))
                .ToArray();
        }
    }

    // Marks the exact-intent challenge approved for the requesting session's own operation. It never
    // executes the protected mutation and never widens scope: the requester's retry is re-authorized and
    // consumed once by the existing ConsumeCustomerApproval path. Self-approval (same account, any
    // session) and non-Manager/legacy callers are rejected with 403.
    internal void ApprovePanelApproval(PanelSessionContext session, Guid id)
    {
        lock (gate)
        {
            RequireManagerApprover(session);
            if (!PanelSessionLive(session)) throw new ScopeDenied();
            PruneRetiredApprovals();
            var now = clock.GetUtcNow();
            if (!customerApprovals.TryGetValue(id, out var challenge))
            {
                if (customerApprovalRetired.ContainsKey(id))
                    throw new PanelApprovalConflict("درخواست تأیید دیگر در انتظار تأیید نیست.");
                throw new PanelApprovalNotFound();
            }
            if (challenge.InPanelRequester is not { } requester) throw new ScopeDenied();
            if (requester.AccountId == session.AccountId) throw new ScopeDenied();
            if (challenge.Confirmed || challenge.Expires <= now || !RequesterSessionLive(challenge))
                throw new PanelApprovalConflict("درخواست تأیید دیگر در انتظار تأیید نیست.");
            SaveSecurity(() => ApprovalAudit(challenge, "approved", session.AccountId, session.Role));
            customerApprovals[id] = challenge with { Confirmed = true, ConfirmedByAccountId = session.AccountId, ConfirmedByRole = session.Role };
        }
    }

    // Rejecting invalidates the pending challenge (the requester's later retry fails closed with 403 and
    // requires a new operation/approval); the optional reason is stored only in the sanitized audit row.
    internal void RejectPanelApproval(PanelSessionContext session, Guid id, string? reason)
    {
        lock (gate)
        {
            RequireManagerApprover(session);
            if (!PanelSessionLive(session)) throw new ScopeDenied();
            PruneRetiredApprovals();
            var now = clock.GetUtcNow();
            if (!customerApprovals.TryGetValue(id, out var challenge))
            {
                if (customerApprovalRetired.ContainsKey(id))
                    throw new PanelApprovalConflict("درخواست تأیید دیگر در انتظار تأیید نیست.");
                throw new PanelApprovalNotFound();
            }
            if (challenge.InPanelRequester is not { } requester) throw new ScopeDenied();
            if (requester.AccountId == session.AccountId) throw new ScopeDenied();
            if (challenge.Confirmed || challenge.Expires <= now || !RequesterSessionLive(challenge))
                throw new PanelApprovalConflict("درخواست تأیید دیگر در انتظار تأیید نیست.");
            var safeReason = reason is null ? null : PanelApprovalRequests.AuditReason(reason);
            SaveSecurity(() => ApprovalAudit(challenge, "rejected", session.AccountId, session.Role, safeReason));
            customerApprovals.Remove(id);
            RetireApproval(challenge);
        }
    }
}
