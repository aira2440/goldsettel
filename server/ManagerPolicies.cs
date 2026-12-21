using System.Globalization;
using System.Text.Json;

sealed record ManagerPolicySettings(int? PreviewSeconds = null, int? SnapshotMaxAgeSeconds = null, int? SnapshotTimeoutSeconds = null,
    Dictionary<long, ManagerScope>? Scopes = null);
sealed record ManagerScope(string[] Customers, bool GlobalEmergency = false);
enum PolicyAction { StopAllocation = 1, StopPosting, ExclusivePayer, Priority, Restrictions, Extension, EmergencyStop, EmergencyResume }
sealed record PolicyScope(string Customer, DateOnly Due, int? RequestId = null);
sealed record PolicyDraft(PolicyScope? Scope, PolicyAction Action, DateTimeOffset EffectiveFrom,
    DateTimeOffset? ExpiresAt, string? Payer = null, string? MaximumIrr = null,
    string? MinimumCreditIrr = null, DateOnly? ExtendedDue = null);
sealed record ManagerPolicy(PolicyDraft Rule, long Version, string Actor, DateTimeOffset RecordedAt);
sealed record PolicyConfirmation(Guid Preview);
sealed record PolicyImpact(string[] Groups, string[] Requests, string[] PendingOrders, string[] BindingVersions);
sealed record PolicyPreview(Guid Preview, PolicyDraft Rule, DateTimeOffset ConfirmBefore, long BaseVersion,
    int RequestCount, int PendingOrderCount, string[] Groups);
sealed class PolicyConflict : Exception;

enum PolicyStage { Allocation, Posting }
enum PolicyDisposition { Eligible, Stopped, Review }
enum PolicyCheck { Unknown, Passed, Failed }
sealed record PolicyCandidate(PolicyStage Stage, int RequestId, int RequestVersion, string Payer,
    long PayerChat, int PayerBinding, long AmountIrr);
sealed record PolicyExecutionChecks(long? CreditIrr, long? RemainingIrr, PolicyCheck TimeCheck,
    PolicyCheck DuplicateCheck, PolicyCheck RequestLimitsCheck);
sealed record PolicyDecision(PolicyDisposition Disposition, string Reason, long PolicyVersion,
    long? SnapshotVersion = null, DateTimeOffset? SnapshotAsOf = null, DateOnly? Due = null,
    long? CreditIrr = null, bool Priority = false);

sealed partial class Pilot
{
    private readonly ManagerPolicySettings managerSettings;
    private readonly IKimiaBalances? balances;
    private readonly Dictionary<long, (PolicyPreview Preview, PolicyImpact Impact)> previews = [];
    private long PolicyVersion => state.Policies.LastOrDefault()?.Version ?? 0;

    private static long? PolicyAmount(string? value, bool allowZero)
    {
        if (value is null) return null;
        if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var result) ||
            (!allowZero && result == 0))
            throw new PilotException("حد سیاست را به‌صورت عدد صحیح ریالی وارد کنید.");
        return result;
    }

    private bool IsManagedCustomer(string customer) =>
        state.Bindings.Any(binding => binding.Customer == customer && binding.RevokedAt is null) ||
        appAccounts.Any(a => a.KimiaCode == customer && AppAccountCurrent(a));

    private bool CanReadPolicy(StaffAccount actor, string customer) =>
        actor.Role == StaffRole.Manager ? CanManage(actor, new(customer, default)) :
        IsOwner(actor.TelegramId) || state.Bindings.Any(binding =>
            binding.Customer == customer && binding.RevokedAt is null && HasRole(actor, binding.ChatId, actor.Role));

    private bool CanManage(StaffAccount actor, PolicyScope? scope) =>
        actor.Role == StaffRole.Manager && managerSettings.Scopes?.GetValueOrDefault(actor.TelegramId) is { } granted &&
        (scope is null ? granted.GlobalEmergency : granted.Customers.Contains(scope.Customer, StringComparer.Ordinal));

    private bool CanEditPolicy(StaffAccount actor, PolicyDraft rule) =>
        CanManage(actor, rule.Scope) && (rule.Payer is null || CanManage(actor, new(rule.Payer, default)));

    private void ValidatePolicy(PolicyDraft rule, DateTimeOffset now)
    {
        var scope = rule.Scope;
        var emergency = rule.Action is PolicyAction.EmergencyStop or PolicyAction.EmergencyResume;
        if (!Enum.IsDefined(rule.Action) || rule.EffectiveFrom == default || emergency != (scope is null) ||
            (emergency && (rule.ExpiresAt is not null || rule.EffectiveFrom > now)) ||
            (!emergency && (rule.ExpiresAt is null || rule.ExpiresAt <= now || rule.ExpiresAt <= rule.EffectiveFrom)) ||
            (scope is not null && (!IsManagedCustomer(scope.Customer) || scope.Due == default)))
            throw new PilotException("دامنه یا بازهٔ سیاست معتبر نیست.");
        if (rule.Action is PolicyAction.ExclusivePayer or PolicyAction.Priority)
        {
            if (rule.Payer is null || !IsManagedCustomer(rule.Payer)) throw new ScopeDenied();
        }
        else if (rule.Payer is not null) throw new PilotException("این سیاست پرداخت‌کننده نمی‌پذیرد.");
        if (rule.Action == PolicyAction.Restrictions)
        {
            var maximum = PolicyAmount(rule.MaximumIrr, false);
            var minimumCredit = PolicyAmount(rule.MinimumCreditIrr, true);
            if (maximum is null && minimumCredit is null)
                throw new PilotException("حد صریح ریالی لازم است.");
        }
        else if (rule.MaximumIrr is not null || rule.MinimumCreditIrr is not null)
            throw new PilotException("این سیاست حد ریالی نمی‌پذیرد.");

        if (rule.Action == PolicyAction.Extension)
        {
            if (scope!.RequestId is not int requestId || rule.ExtendedDue is not DateOnly due || due <= scope.Due)
                throw new PilotException("درخواست و سررسید جدید لازم‌اند.");
            if (!state.ReceiveRequests.Any(request => request.Id == requestId && request.Status == "approved" &&
                request.IntroducingCustomer == scope.Customer && request.Revisions[^1].Due == scope.Due &&
                state.Messages.Any(row => row.Id == request.MessageId && !row.Quarantined &&
                    row.Revision == request.Revisions[^1].SourceRevision && Bound(row.ChatId, row.Customer, row.Binding))))
                throw new PolicyConflict();
        }
        else if (scope?.RequestId is not null || rule.ExtendedDue is not null)
            throw new PilotException("تمدید باید برای یک درخواست مشخص باشد.");

        var previous = state.Policies.LastOrDefault(policy => policy.Rule.Scope == scope &&
            (emergency || policy.Rule.Action == rule.Action));
        if (previous is not null && previous.Rule.EffectiveFrom > rule.EffectiveFrom)
            throw new PolicyConflict();
        if (rule.Action == PolicyAction.EmergencyResume && !EmergencyStopped())
            throw new PolicyConflict();
        if (rule.Action is PolicyAction.ExclusivePayer or PolicyAction.Priority)
        {
            var opposite = rule.Action == PolicyAction.Priority ? PolicyAction.ExclusivePayer : PolicyAction.Priority;
            var matching = state.Policies.Where(policy => policy.Rule.Scope == scope && policy.Rule.Action == opposite).ToArray();
            for (int i = 0; i < matching.Length; i++)
            {
                var old = matching[i].Rule;
                var end = i + 1 < matching.Length && matching[i + 1].Rule.EffectiveFrom < old.ExpiresAt
                    ? matching[i + 1].Rule.EffectiveFrom : old.ExpiresAt;
                if (old.Payer != rule.Payer && end > old.EffectiveFrom && end > now &&
                    end > rule.EffectiveFrom && old.EffectiveFrom < rule.ExpiresAt)
                    throw new PolicyConflict();
            }
        }
    }

    private bool EmergencyStopped() => state.Policies.LastOrDefault(policy => policy.Rule.Scope is null)?.Rule.Action
        == PolicyAction.EmergencyStop;

    private PolicyImpact AffectedBy(PolicyDraft rule)
    {
        var scope = rule.Scope;
        var requests = state.ReceiveRequests.Where(request => request.Status is not ("cancelled" or "closed") &&
            (scope is null || request.IntroducingCustomer == scope.Customer && request.Revisions[^1].Due == scope.Due &&
                (scope.RequestId is null || request.Id == scope.RequestId))).ToArray();
        var orders = state.Orders.Where(order => !order.Quarantined && order.InstructionStatus is "pending" or "queued" &&
            (scope is null || order.Receiver == scope.Customer && order.Day == scope.Due.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) &&
                (scope.RequestId is null || scope.RequestId == order.ReceiveRequestId))).ToArray();
        var groups = state.Bindings.Concat(appAccounts.Where(AppAccountCurrent).Select(AppBinding)).Where(binding => binding.RevokedAt is null &&
            (scope is null || binding.Customer == scope.Customer || binding.Customer == rule.Payer))
            .OrderBy(binding => binding.ChatId).ToArray();
        return new(groups.Select(binding => StoreUnits.Id(binding.ChatId)).ToArray(),
            requests.Select(request => $"{request.Id}:{request.Revisions[^1].Version}").ToArray(),
            orders.Select(order => $"{order.Id}:{order.EvidenceChanged}:{order.PayerBinding}:{order.ReceiverBinding}").ToArray(),
            groups.Select(binding => $"{binding.ChatId}:{binding.Version}").ToArray());
    }

    internal PolicyPreview PreviewPolicy(StaffAccount actor, PolicyDraft rule)
    {
        RequireManagerCommands(actor);
        if (!CanEditPolicy(actor, rule)) throw new ScopeDenied();
        lock (gate)
        {
            var now = clock.GetUtcNow();
            var lifetime = managerSettings.PreviewSeconds ??
                throw new PilotException("مدت اعتبار پیش‌نمایش در تنظیمات خصوصی تعیین نشده است.");
            ValidatePolicy(rule, now);
            var impact = AffectedBy(rule);
            var visibleGroups = impact.Groups.Where(group => long.TryParse(group, CultureInfo.InvariantCulture, out var chat) &&
                ActiveBinding(chat) is { } binding && CanManage(actor, new(binding.Customer, default))).ToArray();
            var preview = new PolicyPreview(Guid.NewGuid(), rule, now.AddSeconds(lifetime), PolicyVersion,
                impact.Requests.Length, impact.PendingOrders.Length, visibleGroups);
            previews[actor.TelegramId] = (preview, impact);
            return preview;
        }
    }

    internal ManagerPolicy ConfirmPolicy(StaffAccount actor, Guid id)
    {
        RequireManagerCommands(actor);
        lock (gate)
        {
            var now = clock.GetUtcNow();
            if (!previews.TryGetValue(actor.TelegramId, out var pending) || pending.Preview.Preview != id ||
                pending.Preview.ConfirmBefore <= now || pending.Preview.BaseVersion != PolicyVersion)
                throw new PolicyConflict();
            var preview = pending.Preview;
            if (!CanEditPolicy(actor, preview.Rule)) throw new ScopeDenied();
            ValidatePolicy(preview.Rule, now);
            var current = AffectedBy(preview.Rule);
            if (!current.Requests.SequenceEqual(pending.Impact.Requests) ||
                !current.PendingOrders.SequenceEqual(pending.Impact.PendingOrders) ||
                !current.BindingVersions.SequenceEqual(pending.Impact.BindingVersions))
                throw new PolicyConflict();
            var rule = preview.Rule.Scope is null ? preview.Rule with { EffectiveFrom = now } : preview.Rule;
            var policy = new ManagerPolicy(rule, checked(PolicyVersion + 1), StoreUnits.Id(actor.TelegramId), now);
            SaveSecurity(() => state.Policies.Add(policy));
            previews.Remove(actor.TelegramId);
            return policy;
        }
    }

    private ManagerPolicy[] EffectivePolicies(PolicyScope scope, DateTimeOffset now) =>
        state.Policies.Where(policy => policy.Rule.Scope is { } own &&
            own.Customer == scope.Customer && own.Due == scope.Due &&
            (own.RequestId is null || own.RequestId == scope.RequestId) &&
            // Expiry is filtered before choosing the latest policy: a newer short-lived
            // policy must never hide an older policy that is still active.
            policy.Rule.EffectiveFrom <= now && policy.Rule.ExpiresAt > now)
            .GroupBy(policy => (policy.Rule.Scope, policy.Rule.Action))
            .Select(group => group.MaxBy(policy => policy.Version)!).ToArray();

    private (ManagerPolicy[] Policies, DateOnly Due) EffectiveRequestPolicies(PolicyScope scope, DateTimeOffset now)
    {
        var original = EffectivePolicies(scope, now);
        var due = original.SingleOrDefault(policy => policy.Rule.Action == PolicyAction.Extension)?.Rule.ExtendedDue ?? scope.Due;
        return due == scope.Due ? (original, due) : ([.. original, .. EffectivePolicies(scope with { Due = due }, now)], due);
    }

    internal object PolicyStatus(StaffAccount actor, string customer, DateOnly due)
    {
        lock (gate)
        {
            if (!CanReadPolicy(actor, customer)) throw new ScopeDenied();
            var now = clock.GetUtcNow();
            var policies = state.Policies.Where(policy => policy.Rule.Scope is null ||
                policy.Rule.Scope.Customer == customer && policy.Rule.Scope.Due == due).ToArray();
            var scopes = policies.Select(policy => policy.Rule.Scope).Where(scope => scope is not null).Distinct();
            var activeVersions = scopes.SelectMany(scope => EffectivePolicies(scope!, now)).Select(policy => policy.Version)
                .Distinct().Order().ToArray();
            var visible = policies.Select(policy => policy.Rule.Payer is { } payer && !CanReadPolicy(actor, payer)
                ? policy with { Rule = policy.Rule with { Payer = null } } : policy);
            return new { emergencyStopped = EmergencyStopped(), version = policies.LastOrDefault()?.Version ?? 0,
                at = now, activeVersions, policies = visible.ToArray() };
        }
    }

    private async Task<(KimiaSnapshot? Snapshot, string State)> ReadBalance(string customer, KimiaDue due, CancellationToken ct)
    {
        if (balances is null || managerSettings.SnapshotTimeoutSeconds is not int timeout)
            return (null, "unavailable");
        try
        {
            var snapshot = await Task.Run(() => balances.GetSnapshot(customer, due), ct)
                .WaitAsync(TimeSpan.FromSeconds(timeout), clock, ct);
            if (snapshot is null) return (null, "missing");
            if (snapshot.Customer != customer || snapshot.Due != due || snapshot.Version <= 0 ||
                snapshot.AsOf > clock.GetUtcNow()) return (null, "invalid");
            return (snapshot, SnapshotFresh(snapshot, clock.GetUtcNow()) ? "fresh" : "stale");
        }
        catch (Exception error) when (error is TimeoutException or IOException or InvalidDataException or HttpRequestException or UnauthorizedAccessException or JsonException)
        {
            return (null, "unavailable");
        }
    }

    private bool SnapshotFresh(KimiaSnapshot snapshot, DateTimeOffset now) =>
        managerSettings.SnapshotMaxAgeSeconds is int maxAge && snapshot.AsOf <= now &&
        now - snapshot.AsOf <= TimeSpan.FromSeconds(maxAge);

    internal async Task<object> BalanceStatus(StaffAccount actor, string customer, KimiaDue due, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(customer) || due.TehranDate == default)
            throw new PilotException("شناسهٔ مشتری و تاریخ سررسید لازم‌اند.");
        lock (gate)
            if (!CanReadPolicy(actor, customer)) throw new ScopeDenied();
        var (snapshot, status) = await ReadBalance(customer, due, ct);
        lock (gate)
        {
            if (!CanReadPolicy(actor, customer)) throw new ScopeDenied();
            return new
            {
                customer, due, status, snapshot?.Version, snapshot?.AsOf,
                cashIrr = snapshot?.CashIrr?.ToString(CultureInfo.InvariantCulture),
                cashToman = (snapshot?.CashIrr / 10m)?.ToString(CultureInfo.InvariantCulture),
                goldQuantity = snapshot?.GoldQuantity?.ToString(CultureInfo.InvariantCulture), snapshot?.GoldUnit
            };
        }
    }

    private bool OrderPolicyStopped(Order order)
    {
        if (EmergencyStopped() || !CustomerActive(order.Payer) || !CustomerActive(order.Receiver)) return true;
        return DateOnly.TryParseExact(order.Day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var due) &&
            AllocationStoppedFor(order, due);
    }

    private bool AllocationStoppedFor(Order order, DateOnly due)
    {
        var now = clock.GetUtcNow();
        var request = state.ReceiveRequests.FirstOrDefault(row => row.Id == order.ReceiveRequestId);
        var originalDue = request?.Revisions[^1].Due ?? due;
        var scope = new PolicyScope(order.Receiver, originalDue, order.ReceiveRequestId);
        var (policies, effectiveDue) = EffectiveRequestPolicies(scope, now);
        return policies.Any(policy => policy.Rule.Action == PolicyAction.StopAllocation) ||
            due != originalDue && due != effectiveDue &&
            EffectivePolicies(scope with { Due = due }, now).Any(policy => policy.Rule.Action == PolicyAction.StopAllocation);
    }

    // S14/S18 must provide the current time, duplicate, request-limit and remaining-amount checks.
    // The consumer checks the current queue item under the writer gate. If supplied, begin must
    // persist the operation and its watermark synchronously under that gate or throw without effect.
    // Preview callers omit begin. There is no reservation or posting adapter in S13.
    internal async Task<PolicyDecision> EvaluatePolicy(PolicyCandidate candidate,
        Func<DateTimeOffset, DateOnly, PolicyExecutionChecks> checkExecution, CancellationToken ct,
        Action<PolicyDecision>? begin = null)
    {
        DateOnly effectiveDue;
        long checkedVersion;
        lock (gate)
        {
            var (hold, due, _, _) = CheckCandidate(candidate, clock.GetUtcNow());
            if (hold is not null) return hold;
            effectiveDue = due;
            checkedVersion = PolicyVersion;
        }
        var (snapshot, status) = await ReadBalance(candidate.Payer, new(effectiveDue, KimiaAsset.Cash), ct);
        lock (gate)
        {
            var now = clock.GetUtcNow();
            var (hold, due, priority, policies) = CheckCandidate(candidate, now);
            if (hold is not null) return hold;
            PolicyDecision Review(string reason, long? credit = null) => new(PolicyDisposition.Review, reason, PolicyVersion,
                snapshot?.Version, snapshot?.AsOf, due, credit);
            if (due != effectiveDue || checkedVersion != PolicyVersion) return Review("policy_changed");
            ct.ThrowIfCancellationRequested();
            var checks = checkExecution(now, due);
            if (checks.TimeCheck != PolicyCheck.Passed || checks.DuplicateCheck != PolicyCheck.Passed ||
                checks.RequestLimitsCheck != PolicyCheck.Passed) return Review("execution_checks", checks.CreditIrr);
            if (checks.RemainingIrr is not long remaining || candidate.AmountIrr > remaining)
                return Review("request_limits", checks.CreditIrr);
            if (checkedVersion != PolicyVersion) return Review("policy_changed", checks.CreditIrr);
            if (policies.Any(policy => policy.Rule.Action == PolicyAction.Restrictions &&
                (candidate.AmountIrr > PolicyAmount(policy.Rule.MaximumIrr, false) ||
                    PolicyAmount(policy.Rule.MinimumCreditIrr, true) is long minimum && !(checks.CreditIrr >= minimum))))
                return Review("explicit_restriction", checks.CreditIrr);
            if (snapshot is null) return Review("snapshot_" + status, checks.CreditIrr);
            if (!SnapshotFresh(snapshot, now)) return Review("snapshot_stale", checks.CreditIrr);
            if (snapshot.CashIrr is not long available) return Review("balance_unknown", checks.CreditIrr);
            if (available < candidate.AmountIrr) return Review("balance_insufficient", checks.CreditIrr);
            var decision = new PolicyDecision(PolicyDisposition.Eligible, "eligible", PolicyVersion,
                snapshot.Version, snapshot.AsOf, due, checks.CreditIrr, priority);
            begin?.Invoke(decision);
            return decision;
        }
    }

    private (PolicyDecision? Hold, DateOnly Due, bool Priority, ManagerPolicy[] Policies) CheckCandidate(PolicyCandidate candidate, DateTimeOffset now, bool validateAmount = true)
    {
        (PolicyDecision, DateOnly, bool, ManagerPolicy[]) Hold(string reason, PolicyDisposition status = PolicyDisposition.Review) =>
            (new(status, reason, PolicyVersion), default, false, []);
        if (EmergencyStopped()) return Hold("emergency_stop", PolicyDisposition.Stopped);
        var request = state.ReceiveRequests.FirstOrDefault(row => row.Id == candidate.RequestId);
        if (request is null || request.Status != "approved") return Hold("request_unavailable");
        if (!CustomerActive(request.IntroducingCustomer) || !CustomerActive(candidate.Payer)) return Hold("customer_status", PolicyDisposition.Stopped);
        var revision = request.Revisions[^1];
        var (policies, due) = EffectiveRequestPolicies(new(request.IntroducingCustomer, revision.Due, request.Id), now);
        var stop = candidate.Stage == PolicyStage.Posting ? PolicyAction.StopPosting : PolicyAction.StopAllocation;
        if (policies.Any(policy => policy.Rule.Action == stop)) return Hold("policy_stop", PolicyDisposition.Stopped);
        if (revision.Version != candidate.RequestVersion || !Bound(candidate.PayerChat, candidate.Payer, candidate.PayerBinding) ||
            !state.Messages.Any(row => row.Id == request.MessageId && !row.Quarantined &&
                row.Revision == revision.SourceRevision && Bound(row.ChatId, row.Customer, row.Binding)))
            return Hold("scope_or_version_changed");
        if (!Enum.IsDefined(candidate.Stage) || validateAmount && (candidate.AmountIrr <= 0 || candidate.AmountIrr > revision.TotalIrr ||
            candidate.AmountIrr < revision.Limits.MinimumIrr || candidate.AmountIrr > revision.Limits.MaximumIrr))
            return Hold("request_limits");
        if (policies.Any(policy => policy.Rule.Action == PolicyAction.ExclusivePayer && policy.Rule.Payer != candidate.Payer))
            return Hold("exclusive_payer");
        var priorities = policies.Where(policy => policy.Rule.Action == PolicyAction.Priority).Select(policy => policy.Rule.Payer).Distinct().ToArray();
        if (priorities.Length > 1 || priorities.Length == 1 &&
            policies.Any(policy => policy.Rule.Action == PolicyAction.ExclusivePayer && policy.Rule.Payer != priorities[0]))
            return Hold("policy_conflict");
        return (null, due, priorities.Contains(candidate.Payer, StringComparer.Ordinal), policies);
    }
}

// Read the isolated fake on demand so a damaged or unavailable journal cannot stop inbox startup.
sealed class PolicyFakeBalances(PilotSettings settings, TimeProvider clock) : IKimiaBalances, IKimiaPosting
{
    private const string JournalNamespace = "S13";
    private readonly object reads = new();

    public KimiaSnapshot? GetSnapshot(string customer, KimiaDue due)
    {
        lock (reads)
        {
            using var fake = new FakeKimia(settings.DataPath, JournalNamespace, clock);
            return fake.GetSnapshot(customer, due);
        }
    }

    public KimiaResult Lookup(string operationKey) => ReadLookup(fake => fake.Lookup(operationKey));
    public KimiaResult LookupReference(string reference) => ReadLookup(fake => fake.LookupReference(reference));

    public KimiaResult Submit(string paymentKey, long amountIrr, string payer, string receiver) =>
        ReadLookup(fake => fake.Submit(paymentKey, amountIrr, payer, receiver));
    public KimiaResult Correct(string correctionKey, string originalKey) =>
        ReadLookup(fake => fake.Correct(correctionKey, originalKey));
    public KimiaResult Complete(KimiaDocumentPair partial) => ReadLookup(fake => fake.Complete(partial));

    private KimiaResult ReadLookup(Func<FakeKimia, KimiaResult> query)
    {
        lock (reads)
        {
            try
            {
                using var fake = new FakeKimia(settings.DataPath, JournalNamespace, clock, requireExistingJournal: true);
                return query(fake);
            }
            catch (Exception problem) when (problem is IOException or InvalidDataException or UnauthorizedAccessException or
                JsonException or TimeoutException)
            {
                // Conflict is non-authoritative; only a successfully loaded journal
                // can prove NotFound. A busy writer is never bypassed or retried here.
                return new(KimiaOutcome.Conflict);
            }
        }
    }
}
