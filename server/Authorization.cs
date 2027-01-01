using System.Security.Cryptography;
using System.Text;

enum StaffRole { Owner, Operator, Accountant, Manager, Support }

// AUTH-02: panel-session actors carry their panel account/session ids (no Telegram numeric id is
// stored or required for panel accounts). Legacy access-key actors keep the original three fields.
sealed record StaffAccount(long TelegramId, StaffRole Role, string TokenSha256,
    Guid? PanelAccountId = null, Guid? PanelSessionId = null);
// C11B: persisted panel-directory entry. Only the SHA-256 hash of an access key is stored; the raw key is
// returned once by the issue route and never persisted, logged or listed.
sealed record StaffDirectoryEntry(Guid Id, long TelegramUserId, string DisplayName, StaffRole Role, bool Active, string? TokenSha256,
    int KeyVersion, DateTimeOffset? KeyIssuedAt, long? KeyIssuedBy, DateTimeOffset? KeyRevokedAt, long? KeyRevokedBy,
    string[]? ManagerCustomers = null, bool ManagerGlobalEmergency = false, long Version = 1, DateTimeOffset CreatedAt = default,
    long? CreatedBy = null, DateTimeOffset UpdatedAt = default, long? UpdatedBy = null);
sealed record BindingVersion(long ChatId, string Customer, int Version, long Actor, DateTimeOffset? ValidFrom, DateTimeOffset? RevokedAt = null)
{
    public string ChatIdText => StoreUnits.Id(ChatId);
}
// C11M: append-only archive snapshot of a group record removed from the current channel set by an explicit,
// approved Owner action (disconnect or conflict resolution). History is never deleted.
sealed record ArchivedGroup(Guid Id, Group Group, DateTimeOffset ArchivedAt, long ArchivedBy, string Reason);
// C11C: passive chat observation for panel discovery/inventory. Only chat identity/title/type/membership
// is stored; unconnected groups never store message content, sender data or receipts.
// Source is one of: my_chat_member | group_message | chat_member | legacy.
sealed record ObservedChat(long ChatId, string? Title, string Type, string Source, DateTimeOffset FirstSeen,
    DateTimeOffset LastSeen, bool CurrentlyMember);
sealed record LinkChallenge(string Customer, long ChatId, long Actor, DateTimeOffset Expires);
sealed record SecurityProjection(List<BindingVersion> Bindings, List<Group> Groups, List<ReceiveRequest>? ReceiveRequests = null, List<ManagerPolicy>? Policies = null, List<AllocationReservation>? Allocations = null,
    List<DayClosure>? DayClosures = null, List<DayNotice>? DayNotices = null, List<DateOnly>? ReminderDays = null,
    List<TimingCase>? TimingCases = null, List<ExtraLedgerItem>? ExtraLedger = null, List<PaymentClaim>? PaymentClaims = null,
    List<PostingOperation>? Postings = null, List<NonPaymentReport>? NonPaymentReports = null,
    List<CustomerProfile>? CustomerProfiles = null, List<CustomerChange>? CustomerChanges = null,
    List<CustomerRepresentative>? Representatives = null, List<GroupDiscovery>? Discoveries = null,
    List<RepresentativeChange>? RepresentativeChanges = null,
    List<ReleaseFlag>? ReleaseFlags = null, List<ReleaseEvent>? ReleaseEvents = null, List<ShadowDecision>? ShadowDecisions = null,
    List<ManagerReport>? ManagerReports = null, List<GroupMemberObservation>? GroupMembers = null, List<GroupMemberEvent>? GroupMemberEvents = null,
    List<Trade>? Trades = null, List<TradeChange>? TradeChanges = null, List<TradeReview>? TradeReviews = null,
    List<Obligation>? Obligations = null, List<TradePosting>? TradePostings = null,
    List<ObligationShare>? PaymentShares = null, List<StaffDirectoryEntry>? StaffDirectory = null,
    List<ArchivedGroup>? ArchivedGroups = null, List<ObservedChat>? ObservedChats = null,
    List<QueueInactivityWarningSettings>? QueueWarningSettings = null,
    List<QueueInactivityWarningEvent>? QueueWarnings = null,
    List<CreditCeiling>? CreditCeilings = null, List<CreditReconciliation>? CreditReconciliations = null,
    List<AllocationCriteriaSettings>? AllocationCriteriaSettings = null,
    List<CarryOver>? CarryOvers = null, List<NextDayExecution>? NextDayExecutions = null,
    List<CustomerCreditorBalance>? CreditorBalances = null,
    // AUTH-01: additive trailing optional panel account/credential lists; older v23 projections load
    // them as empty. Only salted hash material is persisted; no route/auth path reads these yet.
    List<PanelAccount>? PanelAccounts = null, List<PanelCredential>? PanelCredentials = null,
    // D08B1: additive trailing optional manual-netting proposals; older projections load it empty.
    List<NettingProposal>? NettingProposals = null);

sealed class ScopeDenied : Exception;
// C11M: a conflicting group state is readable for explicit inspection/resolution but blocks unsafe binding
// and write paths with the conflict payload (HTTP 409).
sealed class GroupConflictException(string message, object? conflict = null, int statusCode = 409) : Exception(message)
{
    internal object? Conflict { get; } = conflict;
    internal int StatusCode { get; } = statusCode;
}

sealed class PanelIdentity(Pilot pilot)
{
    internal StaffAccount? Authenticate(string? header)
    {
        if (header is null || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) || header.Length != 71)
            return null;
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(header[7..]));
        // C11B: directory-first authentication against the live Pilot state; config staff remain valid
        // only while no directory entry supersedes their Telegram user id.
        return pilot.AuthenticatePanel(digest);
    }
}

// An adapter must verify independent, fresh evidence for the authenticated actor and request.
// Until an adapter is registered, sensitive panel actions are disabled.
interface ISensitiveApproval
{
    bool IsApproved(HttpContext context, StaffAccount account);
    Task<bool> AuthorizeAsync(HttpContext context, StaffAccount account) => Task.FromResult(IsApproved(context, account));
}
sealed class NoSensitiveApproval : ISensitiveApproval
{
    public bool IsApproved(HttpContext context, StaffAccount account) => false;
}

sealed record PanelAccess(bool Sensitive, params StaffRole[] Roles);
