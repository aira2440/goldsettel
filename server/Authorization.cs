using System.Security.Cryptography;
using System.Text;

enum StaffRole { Owner, Operator, Accountant, Manager, Support }

sealed record StaffAccount(long TelegramId, StaffRole Role, string TokenSha256);
sealed record BindingVersion(long ChatId, string Customer, int Version, long Actor, DateTimeOffset? ValidFrom, DateTimeOffset? RevokedAt = null)
{
    public string ChatIdText => StoreUnits.Id(ChatId);
}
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
    List<ObligationShare>? PaymentShares = null);

sealed class ScopeDenied : Exception;

sealed class PanelIdentity(PilotSettings settings)
{
    internal StaffAccount? Authenticate(string? header)
    {
        if (header is null || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) || header.Length != 71)
            return null;
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(header[7..]));
        return settings.Staff.SingleOrDefault(account =>
            CryptographicOperations.FixedTimeEquals(digest, Convert.FromHexString(account.TokenSha256)));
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
