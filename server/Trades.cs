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

    internal static object TradeView(Trade trade) => new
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
                items = state.Trades.Select(TradeView).ToArray(),
                reviews = state.TradeReviews.Select(TradeReviewView).ToArray()
            };
        }
    }

    internal object GetTrade(StaffAccount actor, Guid id)
    {
        lock (gate)
        {
            TradeReader(actor);
            return TradeView(state.Trades.SingleOrDefault(x => x.Id == id) ?? throw new ScopeDenied());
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
                    return TradeView(existing);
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
            return TradeView(trade);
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
            return TradeView(updated);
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
            if (input.ExpectedVersion != current.Version) throw new TradeConflict();
            if (current.Status != "draft") throw new TradeConflict();
            var updated = current with { Status = "pending_approval", Version = checked(current.Version + 1) };
            SaveTradeChange(index, "submit", actor, current, updated, null);
            return TradeView(updated);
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
                    return TradeView(current);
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
            return TradeView(updated);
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
            if (input.ExpectedVersion != current.Version) throw new TradeConflict();
            if (current.Status != "pending_approval") throw new TradeConflict();
            var updated = current with
            {
                Status = "approved", Version = checked(current.Version + 1),
                ApprovedBy = actor.TelegramId, ApprovedAt = clock.GetUtcNow()
            };
            SaveTradeChange(index, "approve", actor, current, updated, null);
            return TradeView(updated);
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
            if (input.ExpectedVersion != current.Version) throw new TradeConflict();
            if (current.Status is not ("draft" or "pending_approval")) throw new TradeConflict();
            var reason = Required(input.Reason, "دلیل رد معامله لازم است.");
            var updated = current with
            {
                Status = "rejected", Version = checked(current.Version + 1), RejectReason = reason
            };
            SaveTradeChange(index, "reject", actor, current, updated, reason);
            return TradeView(updated);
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
}
