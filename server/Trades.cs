using System.Globalization;

enum TradeDirection { CompanySale = 1, CompanyPurchase = 2 }
enum TradeKind { InsideGanjineh = 1, OutsideGanjineh = 2 }

// D01A — trade registration and approval. D01B — moznea valuation only; no obligation, Kimia call or financial effect.
sealed record Trade(Guid Id, string Customer, TradeDirection Direction, TradeKind Kind, long AmountIrr, string Unit,
    long? MozneaIrr, string? WeightGramsX100, string? WeightState, string? GanjinehTradeId, string Source, string Status,
    long Version, long CreatedBy, long? ApprovedBy, DateTimeOffset CreatedAt, DateTimeOffset? ApprovedAt, string? RejectReason = null,
    string? FormulaVersion = null);

// Append-only history: create, edit (draft only), submit, approve, reject, valuation. Before/after rows are never rewritten.
sealed record TradeChange(Guid TradeId, string Action, DateTimeOffset At, long Actor, Trade? Before, Trade After, string? Reason = null);

// Human review record when an announcement without a Ganjineh identifier is similar to an existing trade.
sealed record TradeReview(Guid Id, string Customer, TradeDirection Direction, TradeKind Kind, long AmountIrr, string Unit,
    long? MozneaIrr, string? GanjinehTradeId, string Source, string Reason, string Status, long Version, long CreatedBy,
    DateTimeOffset CreatedAt, Guid? SimilarTradeId);

// D01C — obligation created from a valued trade. Due per Q-23 (owner-approved 2026-12-25):
// TehranClock.Day(Trade.ApprovedAt); the due instant is TehranClock.At(Due, TehranClock.Cutoff) = 18:00 Asia/Tehran.
// Side: CompanySale (customer buys, debtor) -> receivable; CompanyPurchase (customer sells, creditor) -> payable.
sealed record Obligation(Guid Id, Guid SourceTradeId, string Customer, string Side, long OriginalIrr, long OpenIrr,
    DateOnly Due, string Status, long Version, DateTimeOffset? CreatedAt = null);

// D01C — mock-Kimia posting record for one trade obligation. OperationKey is fixed at first post
// initiation and reused for every lookup/retry/restart; refs are opaque mock references only.
sealed record TradePosting(Guid TradeId, Guid ObligationId, string OperationKey, string Status, string? RefA = null,
    string? RefB = null, DateTimeOffset? At = null, long Version = 1);

sealed record TradeDraft(string? Customer, string? Direction, string? Kind, string? Amount, string? Unit,
    string? Moznea = null, string? GanjinehTradeId = null, string? Source = null, long? ExpectedVersion = null);
sealed record TradeAction(long ExpectedVersion);
sealed record TradeRejection(long ExpectedVersion, string? Reason);
sealed record TradeValuationInput(string? Moznea = null, string? Unit = null, long? ExpectedVersion = null);
sealed class TradeConflict : Exception;

// D01B — Q-21 Definition B (owner-approved 2026-12-24): customer-favorable gold-weight valuation.
// weightGrams = (AmountIrr / MozneaIrr) × 4.331802 for 750 gold; full decimal precision with a single
// final rounding step to 0.01 g: CompanySale (customer buys) rounds up (ceiling), CompanyPurchase
// (customer sells) rounds down (floor); exact two-decimal values stay unchanged. Weight only — AmountIrr is exact.
internal static class TradeValuation
{
    internal const string FormulaVersion = "moznea-v2";
    internal const string WeightState = "محاسبه‌شده";
    internal const decimal Coefficient = 4.331802m;

    internal static decimal ExactWeightGrams(long amountIrr, long mozneaIrr)
    {
        if (amountIrr <= 0 || mozneaIrr <= 0) throw new PilotException("مبلغ و مظنهٔ معامله باید مثبت باشد.");
        // Multiply in decimal first so the ratio is never rounded before the single final rounding step.
        return (decimal)amountIrr * Coefficient / mozneaIrr;
    }

    internal static string WeightGramsX100(TradeDirection direction, long amountIrr, long mozneaIrr)
    {
        var scaled = ExactWeightGrams(amountIrr, mozneaIrr) * 100m;
        var rounded = direction switch
        {
            TradeDirection.CompanySale => Math.Ceiling(scaled),
            TradeDirection.CompanyPurchase => Math.Floor(scaled),
            _ => throw new PilotException("جهت معامله را انتخاب کنید.")
        };
        return decimal.Truncate(rounded).ToString("0", CultureInfo.InvariantCulture);
    }
}

sealed partial class Pilot
{
    private static void TradeWriter(StaffAccount actor)
    {
        if (actor.Role is not (StaffRole.Owner or StaffRole.Operator or StaffRole.Accountant)) throw new ScopeDenied();
    }

    private static void TradeReader(StaffAccount actor)
    {
        if (actor.Role is not (StaffRole.Owner or StaffRole.Manager or StaffRole.Operator or StaffRole.Accountant))
            throw new ScopeDenied();
    }

    // D01D — Q-05 (owner-approved 2026-12-24): once a trade reaches «approved» it is final and immutable in
    // every later lifecycle state: no post-approval amendment, edit, cancellation or deletion. Pre-approval
    // behavior stays as approved: draft edit/reject (B-04) and pending_approval approve/reject. Valuation,
    // obligation creation and mock-Kimia posting are the only allowed post-approval lifecycle transitions
    // (D01B/D01C); they never edit the trade terms (customer, direction, kind, amount, moznea, identifier).
    internal static readonly string[] PostApprovalImmutableStatuses =
        ["approved", "valued", "obligation_created", "posting_pending", "posted", "unknown", "failed"];

    internal static bool IsPostApprovalImmutable(Trade trade) => PostApprovalImmutableStatuses.Contains(trade.Status);

    // Central fail-closed guard shared by every amendment-style mutation path (edit, submit, reject, approve):
    // a trade in any post-approval state can never enter them. No post-approval edit/cancel/delete authority
    // exists or may be added.
    private static void EnsureMutableTrade(Trade trade)
    {
        if (IsPostApprovalImmutable(trade)) throw new TradeConflict();
    }

    private static TradeDirection TradeDirectionOf(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "companysale" or "1" => TradeDirection.CompanySale,
        "companypurchase" or "2" => TradeDirection.CompanyPurchase,
        _ => throw new PilotException("جهت معامله را انتخاب کنید.")
    };

    private static TradeKind TradeKindOf(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "insideganjineh" or "1" => TradeKind.InsideGanjineh,
        "outsideganjineh" or "2" => TradeKind.OutsideGanjineh,
        _ => throw new PilotException("نوع معامله را انتخاب کنید.")
    };

    // Opaque identifier: leading zeros are preserved; edge whitespace/bidi is tolerated, interior is rejected.
    private static string? TradeIdentifier(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var text = CustomerIdentifiers.Normalize(raw);
        if (text.Length > 128 || text.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) ||
            char.GetUnicodeCategory(c) == UnicodeCategory.Format))
            throw new PilotException("شناسهٔ معاملهٔ گنجینه نامعتبر است.");
        return text;
    }

    private Trade BuildTrade(StaffAccount actor, TradeDraft input)
    {
        var customer = CustomerByCode(CustomerIdentifiers.Normalize(input.Customer))
            ?? throw new PilotException("مشتری موردنظر یافت نشد.");
        var direction = TradeDirectionOf(input.Direction);
        var kind = TradeKindOf(input.Kind);
        var unit = input.Unit?.Trim().ToLowerInvariant();
        if (unit is not ("irr" or "toman")) throw new PilotException("واحد مبلغ معامله را انتخاب کنید.");
        var amount = Irr(input.Amount, unit);
        long? moznea = string.IsNullOrWhiteSpace(input.Moznea) ? null : Irr(input.Moznea, unit);
        var source = Required(input.Source, "منشأ ثبت معامله لازم است.");
        return new Trade(Guid.Empty, customer.KimiaCode, direction, kind, amount, unit, moznea, null, null,
            TradeIdentifier(input.GanjinehTradeId), source, "draft", 0, actor.TelegramId, null, clock.GetUtcNow(), null);
    }

    private static bool SameTradePayload(Trade existing, Trade incoming) =>
        existing.Customer == incoming.Customer && existing.Direction == incoming.Direction &&
        existing.Kind == incoming.Kind && existing.AmountIrr == incoming.AmountIrr &&
        existing.Unit == incoming.Unit && existing.MozneaIrr == incoming.MozneaIrr;

    // D01U additive read shape: the public trade fields (never obligation/posting/changes recursion).
    internal static object TradeSnapshot(Trade trade) => new
    {
        trade.Id, trade.Customer, direction = trade.Direction.ToString(), kind = trade.Kind.ToString(),
        amountIrr = trade.AmountIrr.ToString(CultureInfo.InvariantCulture),
        amountToman = (trade.AmountIrr / 10m).ToString(CultureInfo.InvariantCulture),
        trade.Unit, mozneaIrr = trade.MozneaIrr?.ToString(CultureInfo.InvariantCulture),
        trade.WeightGramsX100, trade.WeightState, trade.FormulaVersion, trade.GanjinehTradeId, trade.Source, trade.Status, trade.Version,
        createdBy = trade.CreatedBy.ToString(CultureInfo.InvariantCulture),
        approvedBy = trade.ApprovedBy?.ToString(CultureInfo.InvariantCulture),
        trade.CreatedAt, trade.ApprovedAt, trade.RejectReason
    };

    // D01U additive append-only history row (before/after snapshots are immutable records).
    internal static object TradeChangeView(TradeChange change) => new
    {
        change.Action, change.At, actor = change.Actor.ToString(CultureInfo.InvariantCulture),
        before = change.Before is null ? null : TradeSnapshot(change.Before),
        after = TradeSnapshot(change.After), change.Reason
    };

    internal static object TradeView(Trade trade, Obligation? obligation = null, TradePosting? posting = null,
        IEnumerable<TradeChange>? changes = null, long? viewer = null) => new
    {
        trade.Id, trade.Customer, direction = trade.Direction.ToString(), kind = trade.Kind.ToString(),
        amountIrr = trade.AmountIrr.ToString(CultureInfo.InvariantCulture),
        amountToman = (trade.AmountIrr / 10m).ToString(CultureInfo.InvariantCulture),
        trade.Unit, mozneaIrr = trade.MozneaIrr?.ToString(CultureInfo.InvariantCulture),
        trade.WeightGramsX100, trade.WeightState, trade.FormulaVersion, trade.GanjinehTradeId, trade.Source, trade.Status, trade.Version,
        createdBy = trade.CreatedBy.ToString(CultureInfo.InvariantCulture),
        approvedBy = trade.ApprovedBy?.ToString(CultureInfo.InvariantCulture),
        trade.CreatedAt, trade.ApprovedAt, trade.RejectReason,
        createdByMe = viewer is long actorId ? trade.CreatedBy == actorId : (bool?)null,
        obligation = obligation is null ? null : ObligationView(obligation),
        posting = posting is null ? null : TradePostingView(posting),
        changes = changes is null ? null : changes.Select(TradeChangeView).ToArray()
    };

    internal static object ObligationView(Obligation obligation) => new
    {
        obligation.Id, obligation.SourceTradeId, obligation.Customer, obligation.Side,
        originalIrr = obligation.OriginalIrr.ToString(CultureInfo.InvariantCulture),
        openIrr = obligation.OpenIrr.ToString(CultureInfo.InvariantCulture),
        obligation.Due, obligation.Status, obligation.Version
    };

    internal static object TradePostingView(TradePosting posting) => new
    {
        posting.TradeId, posting.ObligationId, posting.OperationKey, posting.Status,
        posting.RefA, posting.RefB, posting.At, posting.Version
    };

    private object TradeDetailView(Trade trade, StaffAccount? viewer = null) => TradeView(trade,
        state.Obligations.FirstOrDefault(x => x.SourceTradeId == trade.Id),
        state.TradePostings.FirstOrDefault(x => x.TradeId == trade.Id),
        state.TradeChanges.Where(x => x.TradeId == trade.Id),
        viewer?.TelegramId);

    internal static object TradeReviewView(TradeReview review) => new
    {
        review.Id, review.Customer, direction = review.Direction.ToString(), kind = review.Kind.ToString(),
        amountIrr = review.AmountIrr.ToString(CultureInfo.InvariantCulture),
        amountToman = (review.AmountIrr / 10m).ToString(CultureInfo.InvariantCulture),
        review.Unit, mozneaIrr = review.MozneaIrr?.ToString(CultureInfo.InvariantCulture),
        review.GanjinehTradeId, review.Source, review.Reason, review.Status, review.Version,
        createdBy = review.CreatedBy.ToString(CultureInfo.InvariantCulture),
        review.CreatedAt, similarTradeId = review.SimilarTradeId
    };

    internal object ListTrades(StaffAccount actor)
    {
        lock (gate)
        {
            TradeReader(actor);
            return new
            {
                total = state.Trades.Count,
                items = state.Trades.Select(trade => TradeDetailView(trade, actor)).ToArray(),
                reviews = state.TradeReviews.Select(TradeReviewView).ToArray()
            };
        }
    }

    internal object GetTrade(StaffAccount actor, Guid id)
    {
        lock (gate)
        {
            TradeReader(actor);
            return TradeDetailView(state.Trades.SingleOrDefault(x => x.Id == id) ?? throw new ScopeDenied(), actor);
        }
    }

    // D01U additive permitted customer selector read: active profiles, code + display name only.
    // Trade writers (Owner/Operator/Accountant); never the owner-only Customers endpoints, no PII.
    internal object ListTradeCustomers(StaffAccount actor)
    {
        lock (gate)
        {
            TradeWriter(actor);
            var items = state.CustomerProfiles.Where(x => x.Status == "ACTIVE")
                .OrderBy(x => x.KimiaCode, StringComparer.Ordinal)
                .Select(x => new { code = x.KimiaCode, name = TradeCustomerName(x) })
                .ToArray();
            return new { total = items.Length, items };
        }
    }

    private static string? TradeCustomerName(CustomerProfile profile)
    {
        if (!string.IsNullOrWhiteSpace(profile.DisplayName)) return profile.DisplayName;
        if (profile.Type == "Organization") return string.IsNullOrWhiteSpace(profile.OrganizationName) ? null : profile.OrganizationName;
        var name = string.Join(' ', new[] { profile.FirstName, profile.LastName }
            .Where(value => !string.IsNullOrWhiteSpace(value))).Trim();
        return name.Length == 0 ? null : name;
    }

    internal object ListObligations(StaffAccount actor, string? customer)
    {
        lock (gate)
        {
            TradeReader(actor);
            var code = CustomerIdentifiers.Normalize(customer);
            var items = state.Obligations.Where(x => code.Length == 0 || x.Customer == code)
                .Select(ObligationView).ToArray();
            return new { total = items.Length, items };
        }
    }

    internal object CreateTrade(StaffAccount actor, TradeDraft input)
    {
        lock (gate)
        {
            TradeWriter(actor);
            var draft = BuildTrade(actor, input);
            if (draft.GanjinehTradeId is string identifier)
            {
                var existing = state.Trades.FirstOrDefault(x => x.GanjinehTradeId == identifier);
                if (existing is not null)
                {
                    // Same Ganjineh identifier: identical payload is idempotent; changed payload is a conflict.
                    if (!SameTradePayload(existing, draft)) throw new TradeConflict();
                    return TradeView(existing, viewer: actor.TelegramId);
                }
            }
            else if (state.Trades.FirstOrDefault(x => SameTradePayload(x, draft)) is { } similar)
            {
                // Two similar announcements without proof of identity: human review only, never a second trade.
                var now = clock.GetUtcNow();
                var review = new TradeReview(Guid.NewGuid(), draft.Customer, draft.Direction, draft.Kind, draft.AmountIrr,
                    draft.Unit, draft.MozneaIrr, null, draft.Source, "similar_without_identifier", "review", 1,
                    actor.TelegramId, now, similar.Id);
                SaveSecurity(() =>
                {
                    state.TradeReviews.Add(review);
                    Log("trade_review", null, null,
                        $"id={review.Id};action=review;actor={actor.TelegramId};reason={review.Reason};similar={similar.Id}");
                });
                return TradeReviewView(review);
            }
            var trade = draft with { Id = Guid.NewGuid(), Status = "draft", Version = 1 };
            SaveSecurity(() =>
            {
                state.Trades.Add(trade);
                state.TradeChanges.Add(new(trade.Id, "create", trade.CreatedAt, actor.TelegramId, null, trade));
                Log("trade", null, null, $"id={trade.Id};action=create;actor={actor.TelegramId};status={trade.Status}");
            });
            return TradeView(trade, viewer: actor.TelegramId);
        }
    }

    internal object EditTradeDraft(StaffAccount actor, Guid id, TradeDraft input)
    {
        lock (gate)
        {
            TradeWriter(actor);
            var index = state.Trades.FindIndex(x => x.Id == id);
            if (index < 0) throw new ScopeDenied();
            var current = state.Trades[index];
            EnsureMutableTrade(current);
            if (input.ExpectedVersion is not long expected || expected != current.Version) throw new TradeConflict();
            if (current.Status != "draft") throw new TradeConflict();
            var parsed = BuildTrade(actor, input);
            if (parsed.GanjinehTradeId is string identifier &&
                state.Trades.Any(x => x.Id != id && x.GanjinehTradeId == identifier)) throw new TradeConflict();
            var updated = parsed with
            {
                Id = current.Id, Status = current.Status, Version = checked(current.Version + 1),
                CreatedBy = current.CreatedBy, CreatedAt = current.CreatedAt
            };
            SaveTradeChange(index, "edit", actor, current, updated, null);
            return TradeView(updated, viewer: actor.TelegramId);
        }
    }

    internal object SubmitTrade(StaffAccount actor, Guid id, TradeAction input)
    {
        lock (gate)
        {
            TradeWriter(actor);
            var index = state.Trades.FindIndex(x => x.Id == id);
            if (index < 0) throw new ScopeDenied();
            var current = state.Trades[index];
            EnsureMutableTrade(current);
            if (input.ExpectedVersion != current.Version) throw new TradeConflict();
            if (current.Status != "draft") throw new TradeConflict();
            var updated = current with { Status = "pending_approval", Version = checked(current.Version + 1) };
            SaveTradeChange(index, "submit", actor, current, updated, null);
            return TradeView(updated, viewer: actor.TelegramId);
        }
    }

    // D01B — approved → valued only. Uses the recorded moznea or the explicitly supplied one (with explicit unit);
    // missing/zero/unknown inputs are rejected and never guessed. An identical retry is idempotent.
    internal object ValueTrade(StaffAccount actor, Guid id, TradeValuationInput input)
    {
        lock (gate)
        {
            TradeWriter(actor);
            var index = state.Trades.FindIndex(x => x.Id == id);
            if (index < 0) throw new ScopeDenied();
            var current = state.Trades[index];
            if (current.Status is not ("approved" or "valued")) throw new TradeConflict();
            var moznea = TradeMoznea(current, input);
            var weight = TradeValuation.WeightGramsX100(current.Direction, current.AmountIrr, moznea);
            if (current.Status == "valued")
            {
                // Same valuation payload returns the stored record without a new change row; anything else conflicts.
                if (current.MozneaIrr == moznea && current.WeightGramsX100 == weight &&
                    current.WeightState == TradeValuation.WeightState && current.FormulaVersion == TradeValuation.FormulaVersion)
                    return TradeView(current, viewer: actor.TelegramId);
                throw new TradeConflict();
            }
            if (input.ExpectedVersion != current.Version) throw new TradeConflict();
            var updated = current with
            {
                Status = "valued", Version = checked(current.Version + 1), MozneaIrr = moznea,
                WeightGramsX100 = weight, WeightState = TradeValuation.WeightState,
                FormulaVersion = TradeValuation.FormulaVersion
            };
            SaveTradeChange(index, "valuation", actor, current, updated, null);
            return TradeView(updated, viewer: actor.TelegramId);
        }
    }

    private static long TradeMoznea(Trade trade, TradeValuationInput input)
    {
        var unit = string.IsNullOrWhiteSpace(input.Unit) ? trade.Unit : input.Unit.Trim().ToLowerInvariant();
        if (unit is not ("irr" or "toman")) throw new PilotException("واحد مظنه را انتخاب کنید.");
        if (string.IsNullOrWhiteSpace(input.Moznea))
            return trade.MozneaIrr ?? throw new PilotException("مظنهٔ معامله ثبت نشده است؛ مظنه را وارد کنید.");
        var moznea = Irr(input.Moznea, unit);
        if (trade.MozneaIrr is long recorded && recorded != moznea) throw new TradeConflict();
        return moznea;
    }

    internal object ApproveTrade(StaffAccount actor, Guid id, TradeAction input)
    {
        lock (gate)
        {
            TradeWriter(actor);
            var index = state.Trades.FindIndex(x => x.Id == id);
            if (index < 0) throw new ScopeDenied();
            var current = state.Trades[index];
            // Fail-closed: the registrant can never approve the same trade, regardless of approval state.
            if (actor.TelegramId == current.CreatedBy) throw new ScopeDenied();
            EnsureMutableTrade(current);
            if (input.ExpectedVersion != current.Version) throw new TradeConflict();
            if (current.Status != "pending_approval") throw new TradeConflict();
            var updated = current with
            {
                Status = "approved", Version = checked(current.Version + 1),
                ApprovedBy = actor.TelegramId, ApprovedAt = clock.GetUtcNow()
            };
            SaveTradeChange(index, "approve", actor, current, updated, null);
            return TradeView(updated, viewer: actor.TelegramId);
        }
    }

    internal object RejectTrade(StaffAccount actor, Guid id, TradeRejection input)
    {
        lock (gate)
        {
            TradeWriter(actor);
            var index = state.Trades.FindIndex(x => x.Id == id);
            if (index < 0) throw new ScopeDenied();
            var current = state.Trades[index];
            EnsureMutableTrade(current);
            if (input.ExpectedVersion != current.Version) throw new TradeConflict();
            if (current.Status is not ("draft" or "pending_approval")) throw new TradeConflict();
            var reason = Required(input.Reason, "دلیل رد معامله لازم است.");
            var updated = current with
            {
                Status = "rejected", Version = checked(current.Version + 1), RejectReason = reason
            };
            SaveTradeChange(index, "reject", actor, current, updated, reason);
            return TradeView(updated, viewer: actor.TelegramId);
        }
    }

    private void SaveTradeChange(int index, string action, StaffAccount actor, Trade before, Trade after, string? reason)
    {
        SaveSecurity(() =>
        {
            state.Trades[index] = after;
            state.TradeChanges.Add(new(after.Id, action, clock.GetUtcNow(), actor.TelegramId, before, after, reason));
            Log("trade", null, null, $"id={after.Id};action={action};actor={actor.TelegramId};status={after.Status}");
        });
    }

    // D01C — obligation creation. Only from valued with the current version; exactly one obligation
    // per trade. A repeated call for a trade that already has an obligation returns the existing
    // trade/obligation idempotently with no new obligation/change. Q-23 (owner-approved 2026-12-25):
    // Due = TehranClock.Day(Trade.ApprovedAt) — the Asia/Tehran calendar date of the stored approval
    // timestamp, never creation/valuation time, client input or the UTC date; no due input/override.
    internal object CreateObligation(StaffAccount actor, Guid id, TradeAction input)
    {
        lock (gate)
        {
            TradeWriter(actor);
            var index = state.Trades.FindIndex(x => x.Id == id);
            if (index < 0) throw new ScopeDenied();
            var current = state.Trades[index];
            if (state.Obligations.Any(x => x.SourceTradeId == id)) return TradeDetailView(current, actor);
            if (current.Status != "valued") throw new TradeConflict();
            if (input.ExpectedVersion != current.Version) throw new TradeConflict();
            if (current.ApprovedAt is not DateTimeOffset approvedAt) throw new TradeConflict();
            var due = TehranClock.Day(approvedAt);
            var side = current.Direction == TradeDirection.CompanySale ? "receivable" : "payable";
            var obligation = new Obligation(Guid.NewGuid(), current.Id, current.Customer, side,
                current.AmountIrr, current.AmountIrr, due, "open", 1, clock.GetUtcNow());
            var updated = current with { Status = "obligation_created", Version = checked(current.Version + 1) };
            SaveSecurity(() =>
            {
                state.Trades[index] = updated;
                state.Obligations.Add(obligation);
                state.TradeChanges.Add(new(updated.Id, "obligation", clock.GetUtcNow(), actor.TelegramId, current, updated));
                Log("trade", null, null,
                    $"id={updated.Id};action=obligation;actor={actor.TelegramId};status={updated.Status};obligation={obligation.Id}");
            });
            return TradeDetailView(updated, actor);
        }
    }

    // D01C — mock-Kimia trade posting (opaque mock only; no real financial rows/outbox/Kimia traffic).
    // States: obligation_created -> posting_pending -> posted | unknown | failed. posted is terminal and
    // idempotent; posting_pending/unknown/failed retry through the same endpoint and stored key.
    internal object PostTrade(StaffAccount actor, Guid id, TradeAction input)
    {
        lock (gate)
        {
            TradeWriter(actor);
            var index = state.Trades.FindIndex(x => x.Id == id);
            if (index < 0) throw new ScopeDenied();
            var current = state.Trades[index];
            var obligation = state.Obligations.FirstOrDefault(x => x.SourceTradeId == id);
            if (current.Status == "posted" && obligation is not null) return TradeDetailView(current, actor);
            if (current.Status is not ("obligation_created" or "posting_pending" or "unknown" or "failed") || obligation is null)
                throw new TradeConflict();
            if (input.ExpectedVersion != current.Version) throw new TradeConflict();
            var record = state.TradePostings.FirstOrDefault(x => x.TradeId == id);
            if (record is null)
            {
                if (current.Status != "obligation_created") throw new TradeConflict();
                // Stable operation key: postingKeyVersion is captured ONCE from the obligation_created
                // trade version and stored; every lookup/retry/restart reuses it, never recomputed.
                var key = FormattableString.Invariant($"trade:{current.Id:N}:post:{current.Version}");
                record = new TradePosting(current.Id, obligation.Id, key, "posting_pending", null, null, clock.GetUtcNow(), 1);
                // Persist intent before calling the adapter.
                PersistTradePosting(index, actor, record, "posting_pending");
            }
            AdvanceTradePosting(index, actor, obligation);
            return TradeDetailView(state.Trades[index], actor);
        }
    }

    private const string MockTradeCompany = "company";

    // Opaque mock parties: receivable (customer buys) = customer -> company;
    // payable (customer sells) = company -> customer. No vendor document semantics.
    private static (string Payer, string Receiver) TradePostingParties(Trade trade) =>
        trade.Direction == TradeDirection.CompanySale
            ? (trade.Customer, MockTradeCompany)
            : (MockTradeCompany, trade.Customer);

    private static bool MatchesTradePosting(Trade trade, TradePosting record, Obligation obligation,
        KimiaDocumentPair pair, bool partial)
    {
        var (payer, receiver) = TradePostingParties(trade);
        return pair.OperationKey == record.OperationKey && pair.OriginalKey is null &&
            pair.AmountIrr == obligation.OriginalIrr && pair.Payer == payer && pair.Receiver == receiver &&
            pair.Version > 0 && !string.IsNullOrWhiteSpace(pair.RefA) &&
            (record.RefA is null || pair.RefA == record.RefA) &&
            (partial ? pair.RefB == "" : !string.IsNullOrWhiteSpace(pair.RefB) && pair.RefA != pair.RefB);
    }

    // A pair is financial evidence only after an authoritative readback by key AND both references.
    private bool VerifiedTradePair(Trade trade, TradePosting record, Obligation obligation, KimiaResult result)
    {
        if (result.Outcome != KimiaOutcome.VerifiedPair || result.Pair is not { } pair ||
            !MatchesTradePosting(trade, record, obligation, pair, partial: false)) return false;
        var byRefA = LookupTradeReference(pair.RefA);
        var byRefB = LookupTradeReference(pair.RefB);
        return byRefA == result && byRefB == result;
    }

    private bool VerifiedTradePartial(Trade trade, TradePosting record, Obligation obligation, KimiaResult result)
    {
        if (result.Outcome != KimiaOutcome.Partial || result.Pair is not { } partial ||
            !MatchesTradePosting(trade, record, obligation, partial, partial: true)) return false;
        return LookupTradeReference(partial.RefA) == result;
    }

    private KimiaResult LookupTradeReference(string reference) =>
        CallPosting(() => posting is null ? new(KimiaOutcome.Unknown) : posting.LookupReference(reference));

    // Lifecycle of one /post attempt. Every call looks up the stored key before any Submit; a submit
    // acknowledgement is never financial evidence. Partial retains RefA and completes only the missing
    // reference, then re-reads key + both refs before «posted». Unresolved stays unknown/failed and
    // never switches to a new key.
    private void AdvanceTradePosting(int index, StaffAccount actor, Obligation obligation)
    {
        var trade = state.Trades[index];
        var record = state.TradePostings.Single(x => x.TradeId == trade.Id);
        var (payer, receiver) = TradePostingParties(trade);
        KimiaResult Lookup(string key) =>
            CallPosting(() => posting is null ? new(KimiaOutcome.Unknown) : posting.Lookup(key));
        KimiaResult Submit(string key) =>
            CallPosting(() => posting is null ? new(KimiaOutcome.Unknown) : posting.Submit(key, obligation.OriginalIrr, payer, receiver));

        var result = Lookup(record.OperationKey);
        if (result.Outcome == KimiaOutcome.NotFound && record.RefA is not null)
        {
            // A first reference was previously proven for this key but can no longer be read: never resubmit.
            FinishTradePosting(index, actor, record, "failed");
            return;
        }
        if (result.Outcome == KimiaOutcome.NotFound)
        {
            var submitted = Submit(record.OperationKey);
            if (submitted.Outcome == KimiaOutcome.Conflict)
            {
                FinishTradePosting(index, actor, record, "failed");
                return;
            }
            // Lookup-before-submit already happened; trust only the authoritative readback after Submit.
            result = Lookup(record.OperationKey);
        }
        if (result.Outcome == KimiaOutcome.Partial)
        {
            if (!VerifiedTradePartial(trade, record, obligation, result))
            {
                FinishTradePosting(index, actor, record, "failed");
                return;
            }
            if (record.RefA != result.Pair!.RefA)
            {
                record = record with { RefA = result.Pair.RefA };
                // Partial retains RefA and status unknown; the trade never keeps "posting_pending" over a partial.
                PersistTradePosting(index, actor, record, "unknown");
            }
            var completed = CallPosting(() => posting is null
                ? new KimiaResult(KimiaOutcome.Unknown)
                : posting.Complete(result.Pair!));
            if (completed.Outcome == KimiaOutcome.Conflict)
            {
                FinishTradePosting(index, actor, record, "failed");
                return;
            }
            result = Lookup(record.OperationKey);
        }
        if (result.Outcome == KimiaOutcome.VerifiedPair)
        {
            var verified = VerifiedTradePair(trade, record, obligation, result);
            FinishTradePosting(index, actor, record, verified ? "posted" : "failed",
                result.Pair?.RefA, result.Pair?.RefB);
            return;
        }
        FinishTradePosting(index, actor, record, result.Outcome == KimiaOutcome.Conflict ? "failed" : "unknown");
    }

    private void FinishTradePosting(int index, StaffAccount actor, TradePosting record, string status,
        string? refA = null, string? refB = null)
    {
        var stored = state.TradePostings.Single(x => x.TradeId == record.TradeId);
        var desired = status == "posted"
            ? record with { Status = status, RefA = refA ?? record.RefA, RefB = refB ?? record.RefB }
            : record with { Status = status };
        var postingChanged = (desired with { Version = stored.Version }) != stored;
        var tradeChanged = state.Trades[index].Status != status;
        if (!postingChanged && !tradeChanged) return;
        if (postingChanged) desired = desired with { Version = stored.Version + 1 };
        PersistTradePosting(index, actor, desired, status);
    }

    // Persists the posting record (optional) and the trade posting transition in one unit of work.
    // The trade version increments and one append-only TradeChange/audit row is written only when the
    // trade status actually changes, so repeated identical outcomes record nothing new.
    private void PersistTradePosting(int index, StaffAccount actor, TradePosting posting, string? tradeStatus)
    {
        SaveSecurity(() =>
        {
            var before = state.Trades[index];
            var after = before;
            if (tradeStatus is not null && tradeStatus != before.Status)
                after = before with { Status = tradeStatus, Version = checked(before.Version + 1) };
            var postingIndex = state.TradePostings.FindIndex(x => x.TradeId == posting.TradeId);
            if (postingIndex < 0) state.TradePostings.Add(posting);
            else state.TradePostings[postingIndex] = posting;
            if (!ReferenceEquals(after, before))
            {
                state.Trades[index] = after;
                state.TradeChanges.Add(new(after.Id, "posting", clock.GetUtcNow(), actor.TelegramId, before, after));
                Log("trade", null, null, $"id={after.Id};action=posting;actor={actor.TelegramId};status={after.Status}");
            }
        });
    }
}
