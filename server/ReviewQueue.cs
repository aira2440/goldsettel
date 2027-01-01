using System.Globalization;

sealed record ReviewPolicy(bool Enabled = false, int LeaseSeconds = 0, Dictionary<long, int>? Capacity = null);
sealed record ReviewField(string Value, string Source, string? Label = null);
sealed record ReviewAudit(string Action, string? Field, string? Before, string? After, string Source, string Reason,
    string Actor, DateTimeOffset At, long Version);
sealed record ReviewApproval(string Value, string Source, string Reason, string Actor, DateTimeOffset At, long Version);
sealed record SubstituteApproval(string Label, ReviewApproval Evidence, string? Field = null, string? RawLabel = null);
sealed record ReviewCase(string SlipId, int SourceRevision, int ReadingVersion, long Version,
    IReadOnlyDictionary<string, ReviewField> Fields, ReviewAudit[] History, string Status = "open",
    long? Owner = null, DateTimeOffset? Expires = null, ReviewApproval? Depositor = null,
    SubstituteApproval? Substitute = null, int? OrderId = null, DateTimeOffset? FollowUpAt = null, Guid? PaymentId = null);
sealed record ReviewFilter(string? Group, string? Bank, long? AmountIrr, DateOnly? Day, string? Cause, string? Owner);
sealed record ReviewCommand(string? SlipId, long ExpectedVersion, string? Action, string? Field = null,
    string? Value = null, string? Source = null, string? Reason = null, string? Target = null,
    string? Label = null, bool CompleteUnmappedReference = false, int? OrderId = null, DateTimeOffset? FollowUpAt = null);
sealed record ReviewItem(int MessageId, string Group, string Customer, string SlipId, int SourceRevision,
    int ReadingVersion, long Version, string? Owner, DateTimeOffset? ClaimExpires, bool Mine, bool CanClaim,
    bool CanEdit, string Status, string Readability, string Timing, string Booking, string Collection, DateTimeOffset? Deadline,
    string? Bank, string? AmountIrr, DateOnly? Day, string? OriginalDepositor, string? Depositor, string? Tracking,
    bool CanSubmit, IReadOnlyDictionary<string, ReviewField> Fields, ReviewApproval? DepositorApproval,
    SubstituteApproval? Substitute, ReviewAudit[] History, string[] TransferTargets, int? OrderId, DateTimeOffset? FollowUpAt,
    TimingAssessment? TimingEvidence = null, MatchResult? Match = null, int[]? MatchInstructions = null, SplitView[]? Splits = null, string? SplitRemainingIrr = null, PostingView[]? Postings = null,
    ObligationShareView[]? Shares = null, string? SharesTotalIrr = null, bool? SharesSumMatchesGross = null,
    QueueWarningView? QueueWarning = null);
sealed record QueueInactivityWarningSettings(int? WarningMinutes, long Version, string UpdatedBy, DateTimeOffset UpdatedAt);
sealed record QueueInactivityWarningDraft(int? WarningMinutes, long ExpectedVersion);
sealed record QueueInactivityWarningPreview(Guid Preview, int? WarningMinutes, long BaseVersion, DateTimeOffset ConfirmBefore,
    QueueInactivityWarningSettings Current);
sealed record QueueInactivityWarningConfirmation(Guid Preview);
sealed record QueueInactivityWarningEvent(string Key, int MessageId, string SlipId, int SourceRevision, int ReadingVersion,
    long CaseVersion, string Customer, long Owner, long? EscalatedTo, DateTimeOffset ClaimedAt, DateTimeOffset LastActivityAt,
    DateTimeOffset WarnedAt, int ThresholdMinutes, long SettingsVersion);
sealed record QueueWarningView(int ThresholdMinutes, bool Warned, string? EscalatedTo, DateTimeOffset ClaimedAt,
    int AgeMinutes, DateTimeOffset LastActivityAt);
sealed record QueueInactivityWarningAudit(string Key, int MessageId, string SlipId, string Customer, string Owner,
    string? EscalatedTo, DateTimeOffset ClaimedAt, DateTimeOffset LastActivityAt, int AgeMinutes, int ThresholdMinutes,
    DateTimeOffset WarnedAt, long SettingsVersion, string Status = "warned");
sealed class ReviewConflict : Exception;

sealed partial class Pilot
{
    private readonly ReviewPolicy reviewPolicy;
    private readonly Dictionary<long, QueueInactivityWarningPreview> queueWarningPreviews = [];
    private readonly Dictionary<(long Actor, Guid Preview), QueueInactivityWarningSettings> queueWarningConfirmations = [];
    private static readonly HashSet<string> ReviewFields =
        ["bank", "method", "amount", "destination", "date", "time", "tracking", "depositor"];

    private bool Reviewable(Incoming row) =>
        !row.Edited && !row.Quarantined && (row.Status is "review" or "late" or "extra" || matching.Enabled && row.Status == "duplicate")
        && row.Kind != "voice" && (row.Intent == "receipt" ||
            row.Intent is null or "unclear" && (row.Kind is "photo" or "document" || row.ReceiptReadings?.Length > 0));

    private IEnumerable<(Incoming Row, Slip? Slip, ReviewCase Case)> ReviewCases(Incoming row)
    {
        if (!Reviewable(row) || state.Entries.Any(entry => entry.MessageId == row.Id)) yield break;
        var reading = row.ReceiptReadings?.LastOrDefault(r => r.SourceRevision == row.Revision && r.OriginalDigest == row.Digest);
        var slips = reading?.Pages.SelectMany(page => page.Slips).ToArray() ?? [];
        // Virtual item retains the original when no region was readable or available.
        var regions = slips.Length == 0 ? new Slip?[] { null } : slips;
        foreach (var slip in regions)
        {
            var id = slip?.Id ?? "original";
            var readingVersion = reading?.Version ?? 0;
            var saved = row.Reviews?.LastOrDefault(x => x.SlipId == id && x.SourceRevision == row.Revision && x.ReadingVersion == readingVersion);
            // Use monotonically increasing versions across reading generations to reject an old request for a stable region ID.
            var version = (long)readingVersion << 32;
            yield return (row, slip, saved ?? new(id, row.Revision, readingVersion, version,
                new Dictionary<string, ReviewField>(), []));
        }
    }

    // APR-02B rev4.21: the existing authorized Owner-role panel session is a review-queue actor for
    // the Owner-role routes (it is not a legacy reviewStaff entry); other panel roles stay legacy-only.
    private bool ReviewScope(StaffAccount actor, Incoming row) =>
        (reviewStaff.Contains(actor) || IsOwnerPanelSession(actor)) && CanRead(actor, row) && (actor.Role == StaffRole.Operator || IsOwner(actor.TelegramId));

    private bool ActiveClaim(ReviewCase item, DateTimeOffset now) =>
        item.Owner is long && item.Expires > now && item.Status != "rejected";

    private bool HasReviewCapacity(StaffAccount actor, DateTimeOffset now) =>
        reviewPolicy.Capacity?.TryGetValue(actor.TelegramId, out var capacity) == true &&
        state.Messages.Where(row => ReviewScope(actor, row)).SelectMany(ReviewCases).Count(x =>
            x.Case.Owner == actor.TelegramId && ActiveClaim(x.Case, now)) < capacity;

    internal ReviewItem[] Queue(StaffAccount actor, ReviewFilter filter)
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            EvaluateQueueWarningsLocked(now);
            var hasCapacity = HasReviewCapacity(actor, now);
            return state.Messages.Where(row => ReviewScope(actor, row)).SelectMany(ReviewCases)
                .Select(x => ReviewView(actor, x.Row, x.Slip, x.Case, now, hasCapacity))
                .Where(x => (filter.Group is null || x.Group == filter.Group) &&
                    (filter.Bank is null || string.Equals(x.Bank, filter.Bank, StringComparison.OrdinalIgnoreCase)) &&
                    (filter.AmountIrr is null || x.AmountIrr == filter.AmountIrr.Value.ToString(CultureInfo.InvariantCulture)) &&
                    (filter.Day is null || x.Day == filter.Day) &&
                    (filter.Cause is null || x.Readability == filter.Cause || x.Timing == filter.Cause || x.Status == filter.Cause) &&
                    (filter.Owner is null || (x.Owner ?? "unassigned") == filter.Owner))
                .OrderBy(x => x.Status == "rejected")
                .ThenBy(x => x.FollowUpAt ?? x.Deadline ?? DateTimeOffset.MaxValue)
                .ThenBy(x => x.MessageId).ThenBy(x => x.SlipId, StringComparer.Ordinal).ToArray();
        }
    }

    internal (Slip Slip, byte[]? Original) ReviewCrop(StaffAccount actor, int id, string slipId, long version, bool readOriginal)
    {
        lock (gate)
        {
            var row = state.Messages.FirstOrDefault(x => x.Id == id);
            if (row is null || !ReviewScope(actor, row) || !MediaAccessible(row)) throw new ScopeDenied();
            var (_, slip, item) = ReviewCases(row).SingleOrDefault(x => x.Case.SlipId == slipId);
            if (slip is null || item.Version != version) throw new ReviewConflict();
            if (!readOriginal) return (slip, null);
            try
            {
                return (slip, Originals.Read(row) ?? throw new PilotException("فایل اصلی در دسترس نیست."));
            }
            catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
            { throw new PilotException("اصل فایل قابل بازیابی نیست."); }
        }
    }

    private static string? Field(ReviewCase item, Slip? slip, string field)
    {
        if (item.Fields.TryGetValue(field, out var manual)) return manual.Value;
        if (field == "bank") return slip?.Bank;
        if (field == "template") return slip?.TemplateVersion;
        if (field == "status") return slip?.Status;
        if (field == "depositor") return slip?.Depositor;
        return slip?.Fields.GetValueOrDefault(field);
    }

    private static string? Tracking(ReviewCase item, Slip? slip)
    {
        var tracking = Field(item, slip, "tracking");
        if (!string.IsNullOrWhiteSpace(tracking)) return tracking;
        return item.Substitute?.Evidence.Value is { } alternative && !string.IsNullOrWhiteSpace(alternative)
            ? alternative : null;
    }

    private static bool SubmittedFieldsPresent(ReviewCase item, Slip? slip) =>
        ReviewFields.Where(x => x is not ("tracking" or "depositor"))
            .All(field => !string.IsNullOrWhiteSpace(Field(item, slip, field)));

    private static bool DepositorConfirmed(ReviewCase item, Slip? slip) =>
        Field(item, slip, "depositor") is { } name && !string.IsNullOrWhiteSpace(name) &&
        (item.Depositor?.Value == name || !item.Fields.ContainsKey("depositor") && slip?.Depositor == name);

    private static DateOnly? BankDay(ReviewCase item, Slip? slip) =>
        DateOnly.TryParseExact(Field(item, slip, "date"), "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var day) ? day : null;

    private static TimeOnly? BankTime(ReviewCase item, Slip? slip) =>
        TimeOnly.TryParseExact(Field(item, slip, "time"), ["HH:mm", "HH:mm:ss"], CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var time) ? time : null;

    private static string TimingLabel(string reason) => reason switch
    {
        "OrdinaryEligible" => "before_cutoff",
        "BoundaryPending" or "BoundaryPrecision" => "cross_day_hold",
        "LateSubmission" => "late",
        "AfterCutoffReview" => "after_cutoff_review",
        "PostCloseExtra" => "post_close_extra",
        "OverShare" => "over_share",
        "BankDateConflict" => "bank_date_conflict",
        "LegacyExtra" => "legacy_extra",
        _ => "unknown"
    };

    private ReviewItem ReviewView(StaffAccount actor, Incoming row, Slip? slip, ReviewCase item, DateTimeOffset now, bool capacity)
    {
        var day = BankDay(item, slip);
        var timing = ReviewTiming(row, item, slip);
        DateTimeOffset? deadline = timing.Due is { } due ? TehranClock.At(due, TehranClock.Cutoff) : null;
        var active = ActiveClaim(item, now);
        var mine = active && item.Owner == actor.TelegramId;
        var canEdit = reviewPolicy.Enabled && mine;
        var check = matching.Enabled ? CheckPaymentMatch(actor, row, item, slip).Result : null;
        var splits = ReviewSplits(actor, row, item, slip);
        var postings = ReviewPostings(actor, row, item);
        var splitRemaining = canEdit ? SplitSource(row, item, slip).Check?.Result.RemainingIrr : null;
        var tracking = matching.Enabled ? check?.Identifier : Tracking(item, slip);
        // D05A1 — additive read-only view of the persisted obligation shares for this slip's claim.
        var shareClaim = state.PaymentClaims.LastOrDefault(claim => claim.Evidence.MessageId == row.Id &&
            claim.Evidence.SlipId == item.SlipId && claim.ObligationCustomer is not null && claim.Invalidation is null);
        var shareRecords = shareClaim is null ? [] : state.PaymentShares.Where(share => share.PaymentClaimId == shareClaim.Id).ToArray();
        var shares = shareClaim is null ? null : ShareViews(shareRecords, shareClaim);
        var sharesTotal = shareRecords.Sum(share => share.AmountIrr);
        var targets = canEdit ? reviewStaff.Where(target => target.TelegramId != actor.TelegramId &&
            ReviewScope(target, row) && HasReviewCapacity(target, now)).Select(target => StoreUnits.Id(target.TelegramId)).ToArray() : [];
        return new(row.Id, StoreUnits.Id(row.ChatId), row.Customer, item.SlipId, item.SourceRevision, item.ReadingVersion,
            item.Version, active ? StoreUnits.Id(item.Owner!.Value) : null, item.Expires, mine,
            reviewPolicy.Enabled && !active && capacity && item.Status != "rejected", canEdit, item.Status,
            slip is null || slip.Uncertain.Length > 0 || string.IsNullOrWhiteSpace(slip.Fields.GetValueOrDefault("tracking")) ?
                "unreadable" : "readable",
            TimingLabel(timing.Reason), postings.Any(item => item.State == "verified" && item.CorrectionState != "verified") ? "booked" : "not_booked",
            postings.FirstOrDefault(p => p.CollectionStatus != CollectionUnknown)?.CollectionStatus ?? CollectionUnknown, deadline, Field(item, slip, "bank"), Field(item, slip, "amount"),
            day, slip?.Depositor, Field(item, slip, "depositor"), tracking,
            canEdit && (matching.Enabled ? item.Status is not ("matched" or "duplicate_payment") && splits.Length == 0 :
                item.Status != "reviewed_pending_validation" && tracking is { Length: > 0 } &&
                DepositorConfirmed(item, slip) && SubmittedFieldsPresent(item, slip) && day is not null && BankTime(item, slip) is not null),
            item.Fields, item.Depositor,
            item.Substitute, item.History, targets, item.OrderId ?? row.OrderId, item.FollowUpAt, timing, check,
            matching.Enabled && slip is not null && InstructionReplies(row).Length == 0 && Field(item, slip, "instruction") is null ?
                state.Orders.Where(order => CanRead(actor, order) && EligibleAllocation(row, item, slip, order) is not null)
                    .Select(order => order.Id).ToArray() : null, splits, splitRemaining, postings,
            shares, shareClaim is null ? null : IrrText(sharesTotal),
            shareClaim is null ? null : sharesTotal == shareClaim.Identity.AmountIrr, QueueWarningFor(row, item, now));
    }

    private QueueInactivityWarningSettings CurrentQueueWarningSettings() =>
        state.QueueWarningSettings.LastOrDefault() ?? new(null, 0, "", default);

    private bool CanManageQueueWarnings(StaffAccount actor) =>
        actor.Role == StaffRole.Owner && IsOwner(actor.TelegramId) ||
        actor.Role == StaffRole.Manager && ManagerScopeFor(actor.TelegramId) is { } scope &&
        (scope.Customers.Length != 0 || scope.GlobalEmergency);

    private void RequireQueueWarningManager(StaffAccount actor)
    {
        if (!CanManageQueueWarnings(actor)) throw new ScopeDenied();
    }

    private bool CanReadQueueWarning(StaffAccount actor, string customer) =>
        IsOwner(actor.TelegramId) || actor.Role == StaffRole.Manager && CanReadPolicy(actor, customer);

    private long? QueueEscalationTarget() =>
        state.Owner is long owner && configuredOwner == owner ? owner : null;

    private static DateTimeOffset QueueLastActivity(ReviewCase item, Incoming row) =>
        item.History is { Length: > 0 } ? item.History[^1].At : row.ReceivedAt ?? row.SentAt;

    private static DateTimeOffset QueueClaimedAt(ReviewCase item, DateTimeOffset last) =>
        item.History.LastOrDefault(x => x.Action is "claim" or "transfer")?.At ?? last;

    private static int QueueAgeMinutes(DateTimeOffset now, DateTimeOffset last) =>
        now <= last ? 0 : (int)Math.Min(int.MaxValue, Math.Floor((now - last).TotalMinutes));

    private static string QueueWarningKey(int messageId, ReviewCase item, int threshold) =>
        FormattableString.Invariant($"{messageId}:{item.SlipId}:{item.SourceRevision}:{item.ReadingVersion}:{item.Version}:{threshold}");

    private QueueWarningView? QueueWarningFor(Incoming row, ReviewCase item, DateTimeOffset now)
    {
        var settings = CurrentQueueWarningSettings();
        if (settings.WarningMinutes is not int threshold || threshold <= 0 || !ActiveClaim(item, now)) return null;
        var last = QueueLastActivity(item, row);
        var key = QueueWarningKey(row.Id, item, threshold);
        var warning = state.QueueWarnings.LastOrDefault(itemWarning => itemWarning.Key == key);
        return new(threshold, warning is not null,
            warning?.EscalatedTo is long escalated ? StoreUnits.Id(escalated) : null,
            QueueClaimedAt(item, last), QueueAgeMinutes(now, last), last);
    }

    private QueueInactivityWarningAudit QueueWarningAuditView(QueueInactivityWarningEvent warning, DateTimeOffset now) =>
        new(warning.Key, warning.MessageId, warning.SlipId, warning.Customer, StoreUnits.Id(warning.Owner),
            warning.EscalatedTo is long escalated ? StoreUnits.Id(escalated) : null, warning.ClaimedAt, warning.LastActivityAt,
            QueueAgeMinutes(now, warning.LastActivityAt), warning.ThresholdMinutes, warning.WarnedAt, warning.SettingsVersion);

    private void EvaluateQueueWarningsLocked(DateTimeOffset now)
    {
        var settings = CurrentQueueWarningSettings();
        if (settings.WarningMinutes is not int threshold || threshold <= 0) return;
        var crossed = new List<(Incoming Row, QueueInactivityWarningEvent Warning)>();
        foreach (var (row, _, item) in state.Messages.SelectMany(ReviewCases).ToArray())
        {
            if (!ActiveClaim(item, now)) continue;
            var last = QueueLastActivity(item, row);
            if (now - last <= TimeSpan.FromMinutes(threshold)) continue;
            var key = QueueWarningKey(row.Id, item, threshold);
            if (state.QueueWarnings.Any(warning => warning.Key == key) ||
                crossed.Any(entry => entry.Warning.Key == key)) continue;
            crossed.Add((row, new QueueInactivityWarningEvent(key, row.Id, item.SlipId, item.SourceRevision,
                item.ReadingVersion, item.Version, row.Customer, item.Owner!.Value, QueueEscalationTarget(),
                QueueClaimedAt(item, last), last, now, threshold, settings.Version)));
        }
        if (crossed.Count == 0) return;
        SaveSecurity(() =>
        {
            foreach (var (row, warning) in crossed)
            {
                state.QueueWarnings.Add(warning);
                Log("queue_warning", row.ChatId, row.MessageId,
                    FormattableString.Invariant($"message={warning.MessageId};slip={warning.SlipId};customer={warning.Customer};owner={StoreUnits.Id(warning.Owner)};threshold={warning.ThresholdMinutes};ageMinutes={QueueAgeMinutes(now, warning.LastActivityAt)};escalatedTo={(warning.EscalatedTo is long escalated ? StoreUnits.Id(escalated) : "none")};settingsVersion={warning.SettingsVersion}"),
                    row.Id);
            }
        });
    }

    internal object QueueWarningSettingsView(StaffAccount actor)
    {
        lock (gate)
        {
            RequireQueueWarningManager(actor);
            var now = clock.GetUtcNow();
            EvaluateQueueWarningsLocked(now);
            var current = CurrentQueueWarningSettings();
            var warnings = state.QueueWarnings
                .Where(warning => IsOwner(actor.TelegramId) || CanReadQueueWarning(actor, warning.Customer))
                .Select(warning => QueueWarningAuditView(warning, now)).ToArray();
            return new
            {
                warningMinutes = current.WarningMinutes,
                version = current.Version,
                updatedBy = current.UpdatedBy,
                updatedAt = current.UpdatedAt,
                history = state.QueueWarningSettings.ToArray(),
                warnings
            };
        }
    }

    internal QueueInactivityWarningPreview PreviewQueueWarningSettings(StaffAccount actor, QueueInactivityWarningDraft input)
    {
        RequireQueueWarningManager(actor);
        lock (gate)
        {
            if (input.WarningMinutes is <= 0)
                throw new PilotException("مدت هشدار باید عدد صحیح مثبت باشد.");
            var now = clock.GetUtcNow();
            var current = CurrentQueueWarningSettings();
            if (input.ExpectedVersion != current.Version) throw new ReviewConflict();
            var lifetime = managerSettings.PreviewSeconds ?? 300;
            var preview = new QueueInactivityWarningPreview(Guid.NewGuid(), input.WarningMinutes, current.Version,
                now.AddSeconds(lifetime), current);
            queueWarningPreviews[actor.TelegramId] = preview;
            return preview;
        }
    }

    internal QueueInactivityWarningSettings ConfirmQueueWarningSettings(StaffAccount actor, Guid id)
    {
        RequireQueueWarningManager(actor);
        lock (gate)
        {
            var now = clock.GetUtcNow();
            if (queueWarningPreviews.TryGetValue(actor.TelegramId, out var pending) && pending.Preview == id)
            {
                if (pending.ConfirmBefore <= now || pending.BaseVersion != CurrentQueueWarningSettings().Version)
                {
                    queueWarningPreviews.Remove(actor.TelegramId);
                    throw new ReviewConflict();
                }
                if (pending.WarningMinutes is <= 0)
                    throw new PilotException("مدت هشدار باید عدد صحیح مثبت باشد.");
                var current = CurrentQueueWarningSettings();
                var saved = new QueueInactivityWarningSettings(pending.WarningMinutes, checked(current.Version + 1),
                    StoreUnits.Id(actor.TelegramId), now);
                SaveSecurity(() =>
                {
                    state.QueueWarningSettings.Add(saved);
                    Log("queue_warning_settings", null, null,
                        FormattableString.Invariant($"actor={actor.TelegramId};version={saved.Version};warningMinutes={saved.WarningMinutes?.ToString(CultureInfo.InvariantCulture) ?? "disabled"}"));
                });
                queueWarningPreviews.Remove(actor.TelegramId);
                queueWarningConfirmations[(actor.TelegramId, id)] = saved;
                return saved;
            }
            if (queueWarningConfirmations.TryGetValue((actor.TelegramId, id), out var completed) &&
                completed.Version == CurrentQueueWarningSettings().Version)
                return completed;
            throw new ReviewConflict();
        }
    }

    private static string Required(string? text, string label, int limit = 500) =>
        !string.IsNullOrWhiteSpace(text) && text.Trim().Length <= limit
            ? text.Trim() : throw new PilotException($"{label} الزامی است.");

    private static void CheckReference(string value)
    {
        if (value.IndexOfAny(['?', '؟', '�']) >= 0)
            throw new PilotException("مرجع باید خوانا و کامل باشد.");
    }

    internal ReviewItem ChangeReview(StaffAccount actor, int id, ReviewCommand command)
    {
        lock (gate)
        {
            var row = state.Messages.FirstOrDefault(x => x.Id == id);
            if (row is null || !ReviewScope(actor, row) || !reviewPolicy.Enabled) throw new ScopeDenied();
            var selected = ReviewCases(row).SingleOrDefault(x => x.Case.SlipId == command.SlipId);
            if (selected.Case is not { } item || item.Version != command.ExpectedVersion || item.Status == "rejected")
                throw new ReviewConflict();
            var now = clock.GetUtcNow();
            var active = ActiveClaim(item, now);
            var version = checked(item.Version + 1);
            var action = Required(command.Action, "عملیات", 32);
            var reason = action == "claim" ? "برداشت از صف" : Required(command.Reason, "دلیل");
            var source = "operator";
            string? before = item.Status, after = null, field = null;
            PaymentMatchCheck? match = null;
            (string Output, string Reason)? shadowMatch = null;
            if (action == "claim")
            {
                if (active || !HasReviewCapacity(actor, now)) throw new ReviewConflict();
                before = item.Owner is long former ? StoreUnits.Id(former) : null;
                after = StoreUnits.Id(actor.TelegramId);
                item = item with { Owner = actor.TelegramId, Expires = now.AddSeconds(reviewPolicy.LeaseSeconds) };
            }
            else
            {
                if (!active || item.Owner != actor.TelegramId) throw new ReviewConflict();
                switch (action)
                {
                    case "transfer":
                        var target = reviewStaff.SingleOrDefault(x => StoreUnits.Id(x.TelegramId) == command.Target);
                        if (target is null || target == actor || !ReviewScope(target, row)) throw new ScopeDenied();
                        if (!HasReviewCapacity(target, now)) throw new ReviewConflict();
                        before = StoreUnits.Id(actor.TelegramId);
                        after = command.Target;
                        item = item with { Owner = target.TelegramId, Expires = now.AddSeconds(reviewPolicy.LeaseSeconds) };
                        break;
                    case "save_field":
                        field = Required(command.Field, "فیلد", 32);
                        if (!ReviewFields.Contains(field) && !(matching.Enabled && field is
                            "reference" or "transaction" or "formKind" or "template" or "status" or "instruction" or "accountOwner")) throw new PilotException("فیلد قابل ویرایش نیست.");
                        source = Required(command.Source, "منبع مدرک");
                        before = Field(item, selected.Slip, field);
                        after = Required(command.Value, "مقدار");
                        var label = matching.Enabled && field is ("tracking" or "reference" or "transaction") ?
                            Required(command.Label, "برچسب اصل", 100) : null;
                        if (field is "tracking" or "reference" or "transaction") CheckReference(after);
                        if (field == "amount" && (!long.TryParse(after, NumberStyles.None, CultureInfo.InvariantCulture, out var amount) || amount <= 0))
                            throw new PilotException("مبلغ باید عدد صحیح مثبت به ریال باشد.");
                        if (field == "date" && !DateOnly.TryParseExact(after, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ||
                            field == "time" && !TimeOnly.TryParseExact(after, ["HH:mm", "HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                            throw new PilotException("تاریخ یا ساعت تهران معتبر نیست.");
                        item = item with {
                            Fields = new Dictionary<string, ReviewField>(item.Fields) { [field] = new(after, source, label) },
                            Status = "open", Depositor = field == "depositor" ? null : item.Depositor,
                            Substitute = null
                        };
                        break;
                    case "confirm_depositor":
                        if (!item.Fields.TryGetValue("depositor", out var manual) || command.Value != manual.Value)
                            throw new PilotException("ابتدا نام واریزکننده را با منبع وارد کنید.");
                        source = Required(command.Source, "مدرک تأیید");
                        field = "depositor";
                        before = item.Depositor?.Value;
                        after = manual.Value;
                        item = item with { Depositor = new(after, source, reason, StoreUnits.Id(actor.TelegramId), now, version), Status = "open" };
                        break;
                    case "approve_substitute":
                        if (!command.CompleteUnmappedReference || command.Label is not ("bank_reference" or "transaction_id") ||
                            !matching.Enabled && !string.IsNullOrWhiteSpace(Field(item, selected.Slip, "tracking")))
                            throw new PilotException("جایگزین فقط برای مرجع کامل بانک یا شناسهٔ تراکنش در فرم بدون نگاشت قابل بررسی است.");
                        source = Required(command.Source, "مدرک مرجع کامل");
                        after = Required(command.Value, "مرجع کامل");
                        CheckReference(after);
                        field = command.Label;
                        before = item.Substitute?.Evidence.Value;
                        string? evidenceField = null, rawLabel = null;
                        if (matching.Enabled) ValidateSubstitute(item, selected.Slip, command, after, out evidenceField, out rawLabel);
                        item = item with { Substitute = new(field, new(after, source, reason, StoreUnits.Id(actor.TelegramId), now, version),
                            evidenceField, rawLabel), Status = "open" };
                        break;
                    case "recheck":
                        if (matching.Enabled)
                        {
                            if (command.OrderId is int candidate) WithOrder(actor, candidate, _ => true);
                            item = item with { OrderId = command.OrderId ?? item.OrderId ?? row.OrderId, FollowUpAt = null };
                            if (state.PaymentClaims.Any(claim => claim.Split is not null &&
                                claim.Evidence.MessageId == row.Id && claim.Evidence.SlipId == item.SlipId))
                                throw new ReviewConflict();
                            match = CheckPaymentMatch(actor, row, item, selected.Slip, revalidating: true);
                            if (ReleaseStageState(row.ChatId, "matching") == "shadow")
                            {
                                shadowMatch = (match.Result.Reasons.Length == 0 ? "would_match" : "hold",
                                    match.Result.Reasons.FirstOrDefault() ?? "eligible");
                                match = match with { Result = match.Result with { Reasons = ["release_shadow_recorded"], PaymentId = null } };
                            }
                            item = item with { Status = match.Result.Reasons.FirstOrDefault() switch
                            {
                                null => "matched",
                                "duplicate_payment" => "duplicate_payment",
                                _ => "reviewed_pending_validation"
                            }, OrderId = match.Result.AllocationId ?? item.OrderId, PaymentId = match.Result.PaymentId };
                            break;
                        }
                        if (Tracking(item, selected.Slip) is null)
                            throw new PilotException("شمارهٔ پیگیری یا مرجع جایگزین تأییدشده الزامی است.");
                        if (!DepositorConfirmed(item, selected.Slip))
                            throw new PilotException("نام واریزکننده را با مدرک و تأیید صریح ثبت کنید.");
                        if (!SubmittedFieldsPresent(item, selected.Slip) || BankDay(item, selected.Slip) is null || BankTime(item, selected.Slip) is null)
                            throw new PilotException("فیلدهای پرداخت و زمان بانک را تکمیل کنید.");
                        var orderId = command.OrderId ?? item.OrderId ?? row.OrderId;
                        if (orderId is int linked)
                            WithOrder(actor, linked, order => !order.Quarantined && !order.EvidenceChanged && order.Payer == row.Customer &&
                                (row.Mode == "sample" ? order.PayerChat is null : PayerEvidenceChannel(row, order))
                                && (row.OrderId is null || row.OrderId == order.Id) ? true : throw new ScopeDenied());
                        item = item with { Status = "reviewed_pending_validation", OrderId = orderId, FollowUpAt = null };
                        break;
                    case "request_evidence":
                        item = item with { Status = "evidence_requested", FollowUpAt = null };
                        break;
                    case "escalate":
                        item = item with { Status = "escalated", FollowUpAt = null };
                        break;
                    case "follow_up":
                        if (command.FollowUpAt is not { } followUp || followUp <= now)
                            throw new PilotException("زمان پیگیری باید در آینده باشد.");
                        item = item with { Status = "follow_up", FollowUpAt = followUp };
                        break;
                    case "reject":
                        item = item with { Status = "rejected", Owner = null, Expires = null, FollowUpAt = null };
                        break;
                    default:
                        throw new PilotException("عملیات بررسی شناخته نشد.");
                }
            }

            var audit = new ReviewAudit(action, field, before, after ?? item.Status, source, reason,
                StoreUnits.Id(actor.TelegramId), now, version);
            var saved = item with { Version = version, History = [..item.History, audit] };
            var prior = row.Reviews ?? [];
            SaveSecurity(() =>
            {
                if (shadowMatch is { } shadow)
                    RecordShadowDecision("matching", $"message:{row.Id}", row.ChatId, row.Customer, shadow.Output, shadow.Reason);
                if (action is "save_field" or "confirm_depositor" or "approve_substitute" or "reject")
                    InvalidatePaymentClaims(row.Id, saved.SlipId, action + (field is null ? "" : ":" + field),
                        audit.Actor, now, version);
                if (match is not null && ClaimMatch(saved, match, now) is { } claim)
                    saved = saved with { PaymentId = claim.Id };
                state.Messages[row.Id - 1] = row with { Reviews =
                    [..prior.Where(x => x.SlipId != saved.SlipId || x.SourceRevision != saved.SourceRevision ||
                        x.ReadingVersion != saved.ReadingVersion), saved] };
                if (action is "save_field" or "recheck") RecordTiming(row, saved, selected.Slip);
            });
            return ReviewView(actor, row, selected.Slip, saved, now, HasReviewCapacity(actor, now));
        }
    }
}
