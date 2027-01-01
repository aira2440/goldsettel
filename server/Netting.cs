using System.Globalization;

// D08B1 — manual free-portion netting backend (Q-12 approved 2026-12-25; B-10/OI-16 approved 2026-12-23;
// card D08B1, revision 4.18/4.20 scope). Manual only: every proposal is created, independently
// approved/rejected and applied by explicit authorized requests. There is no automatic netting, no
// surplus/creditor-balance offset (overpayments stay on the existing D06B1 creditor-balance path), no
// credit-ceiling/authority change and no Kimia/Telegram/external financial call.
//
// Free portion (approved ui-specs S-04 formula over existing records only — no new policy invented):
//   free(obligation) = max(0, OpenIrr - introduced - active)
//   * introduced: the whole introduced-account amount is excluded from netting (AMB-02: even when only
//     part of it is reserved) = the current totals of the customer's live (non-cancelled) ReceiveRequests;
//   * active: active instruction/reservation amounts of the customer = non-released allocation reservation
//     shares of those live requests, plus the obligation's pending obligation shares (D05A2) and
//     scheduled next-day carry-over executions (D03A1).
//   Conservative single-customer pools: the customer-level introduced and allocation-reservation totals are
//   subtracted from every obligation of that customer, so the computed free portion can never exceed the
//   actual free portion. Card example: obligation 800,000,000 - introduced 400,000,000 - active instruction
//   250,000,000 = 150,000,000 free; any larger amount is rejected (400 at proposal, 409 when drifted).
//
// Agreement evidence (Q-12): a reference to an EXISTING valid payment slip of the same customer is
// sufficient evidence of the agreement; no separate document type, upload field or placeholder format
// exists. Accepted references: an existing valid payment claim identifier (not invalidated, no
// non-payment report), a receipt-slip tracking/reference/transaction value of a message of the same
// customer, or an existing instruction id GS-{orderId} of the customer. Missing/unknown/foreign -> 400.
//
// States: proposed -> approved -> applied | proposed -> rejected. Approve/reject require the existing
// split-approval authority (CanApproveSplit configured SplitApprovers) and an independent actor: the
// creator cannot decide its own proposal (403 otherwise). Stale version or drifted eligibility -> 409
// (NettingConflict); unauthorized -> 403 (ScopeDenied). Apply is idempotent under the operation key
// netting:{id}:apply and reduces only OpenIrr/Version of the involved obligation rows: rows are
// preserved (same Id/SourceTradeId/OriginalIrr/Due/Status/CreatedAt) and the applied proposal id is the
// netting reference of those rows (exposed by the read views and audit; no obligation-shaped field added).
sealed record NettingItem(Guid ObligationId, long FreeIrr, Guid? CounterObligationId = null);
sealed record NettingProposal(Guid Id, string Customer, NettingItem[] Items, string AgreementEvidence,
    string Status, long Version, long CreatedBy, DateTimeOffset CreatedAt, long? ApprovedBy,
    DateTimeOffset? ApprovedAt, string? Reason, long? AppliedBy = null, DateTimeOffset? AppliedAt = null);
sealed record NettingDraft(string? Customer, NettingItem[]? Items, string? AgreementEvidence, string? Reason = null);
sealed record NettingDecision(string? Action, long ExpectedVersion, string? Reason = null);
sealed record NettingApply(long ExpectedVersion);
sealed record NettingObligationView(Guid ObligationId, string Customer, string Side, string OriginalIrr,
    string OpenIrr, string NettedIrr, string? NettingRef, string Status, long Version);
sealed record NettingView(Guid Id, string Customer, string? CustomerName, NettingItem[] Items, string AgreementEvidence,
    string Status, long Version, long CreatedBy, DateTimeOffset CreatedAt, long? ApprovedBy, DateTimeOffset? ApprovedAt,
    string? Reason, long? AppliedBy, DateTimeOffset? AppliedAt, string OperationKey, string? Counterpart,
    string? CounterpartName, NettingObligationView[] Obligations);
sealed class NettingConflict : Exception;

sealed partial class Pilot
{
    internal const string NettingProposed = "proposed";
    internal const string NettingApproved = "approved";
    internal const string NettingApplied = "applied";
    internal const string NettingRejected = "rejected";

    internal static string NettingOperationKey(Guid id) => $"netting:{id:D}:apply";

    // Writer roles per card: Owner/Operator/Accountant (same panel writer pattern as trades/credits).
    private static void NettingWriter(StaffAccount actor)
    {
        if (actor.Role is not (StaffRole.Owner or StaffRole.Operator or StaffRole.Accountant)) throw new ScopeDenied();
    }

    private static void NettingReader(StaffAccount actor)
    {
        if (actor.Role is not (StaffRole.Owner or StaffRole.Manager or StaffRole.Operator or StaffRole.Accountant)) throw new ScopeDenied();
    }

    private static string? NettingReason(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var text = value.Trim();
        if (text.Length > 512 || text.Any(char.IsControl)) throw new PilotException("دلیل پیشنهاد تهاتر معتبر نیست.");
        return text;
    }

    private static string NettingRequiredReason(string? value, string error) =>
        NettingReason(value) ?? throw new PilotException(error);

    private static string NettingEvidenceText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new PilotException("ارجاع فیش پرداخت معتبر به‌عنوان شاهد توافق الزامی است؛ سند جداگانه لازم نیست.");
        var text = value.Trim();
        if (text.Length > 512 || text.Any(char.IsControl)) throw new PilotException("ارجاع فیش پرداخت معتبر نیست.");
        return text;
    }

    private CustomerProfile NettingCustomer(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text)) throw new PilotException("مشتری پیشنهاد تهاتر الزامی است.");
        var profile = Guid.TryParse(text, out var id) ? state.CustomerProfiles.SingleOrDefault(item => item.Id == id)
            : CustomerByCode(text);
        if (profile is null) throw new ScopeDenied();
        RequireActive(profile.KimiaCode);
        return profile;
    }

    private static long NettingAdd(long left, long right) => right > long.MaxValue - left ? long.MaxValue : left + right;

    private static long NettingSum(IEnumerable<long> values)
    {
        var total = 0L;
        foreach (var value in values) total = NettingAdd(total, Math.Max(0, value));
        return total;
    }

    private static long NettingProposalTotal(IEnumerable<NettingItem> items)
    {
        var total = 0L;
        foreach (var item in items) total = NettingAdd(total, Math.Max(0, item.FreeIrr));
        return total;
    }

    private long NettingIntroduced(string customer) =>
        NettingSum(state.ReceiveRequests.Where(item => item.IntroducingCustomer == customer && item.Status != "cancelled")
            .Select(item => item.Revisions[^1].TotalIrr));

    private long NettingActive(string customer, Obligation obligation)
    {
        var requests = state.ReceiveRequests.Where(item => item.IntroducingCustomer == customer && item.Status != "cancelled")
            .Select(item => item.Id).ToHashSet();
        var reserved = state.Allocations.Where(item => requests.Contains(item.RequestId)).SelectMany(item => item.Shares)
            .Where(share => share.AmountIrr != share.ReleasedIrr).Select(share => share.AmountIrr - share.ReleasedIrr);
        var pending = state.PaymentShares.Where(share => share.ObligationId == obligation.Id && share.Status == "pending")
            .Select(share => share.AmountIrr);
        var scheduled = state.NextDayExecutions.Where(item => item.ObligationId == obligation.Id && item.Status == "scheduled")
            .Select(item => item.AmountIrr);
        return NettingSum(reserved.Concat(pending).Concat(scheduled));
    }

    private (long Introduced, long Active, long Free) NettingPortion(Obligation obligation)
    {
        var introduced = NettingIntroduced(obligation.Customer);
        var active = NettingActive(obligation.Customer, obligation);
        var used = NettingAdd(introduced, active);
        var free = obligation.OpenIrr > used ? obligation.OpenIrr - used : 0;
        return (introduced, active, free);
    }

    // Q-12: the evidence must resolve to an existing valid payment slip of the same customer (claim
    // identifier, receipt-slip tracking/reference/transaction value, or instruction id GS-{orderId}).
    private string? NettingEvidenceReference(string customer, string evidence)
    {
        var normalized = AccountFormat.Digits(evidence);
        foreach (var claim in state.PaymentClaims)
        {
            if (claim.Invalidation is not null || state.NonPaymentReports.Any(report => report.PaymentId == claim.Id)) continue;
            var claimCustomer = claim.ObligationCustomer ?? state.Messages.FirstOrDefault(row => row.Id == claim.Evidence.MessageId)?.Customer;
            if (claimCustomer != customer) continue;
            if (string.Equals(claim.Identity.Identifier, evidence, StringComparison.Ordinal) ||
                string.Equals(AccountFormat.Digits(claim.Identity.Identifier), normalized, StringComparison.Ordinal))
                return "claim:" + claim.Id.ToString("D");
        }
        foreach (var row in state.Messages.Where(item => item.Customer == customer))
        {
            var reading = row.ReceiptReadings?.LastOrDefault(item => item.SourceRevision == row.Revision && item.OriginalDigest == row.Digest);
            if (reading is null) continue;
            foreach (var slip in reading.Pages.SelectMany(page => page.Slips))
                foreach (var key in new[] { "tracking", "reference", "transaction" })
                {
                    var candidate = slip.Fields.GetValueOrDefault(key)?.Trim();
                    if (string.IsNullOrEmpty(candidate)) continue;
                    if (string.Equals(candidate, evidence, StringComparison.Ordinal) ||
                        string.Equals(AccountFormat.Digits(candidate), normalized, StringComparison.Ordinal))
                        return $"slip:{row.Id}:{slip.Id}";
                }
        }
        if (evidence.StartsWith("GS-", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(evidence.AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture, out var orderId) &&
            state.Orders.FirstOrDefault(item => item.Id == orderId) is { Quarantined: false } order &&
            (order.Receiver == customer || order.Payer == customer))
            return "instruction:" + order.Id.ToString(CultureInfo.InvariantCulture);
        return null;
    }

    private static string NettingProblemMessage(string problem) => problem switch
    {
        "primary_missing" => "تعهد انتخاب‌شده برای این مشتری یافت نشد.",
        "primary_not_open" => "تعهد انتخاب‌شده ماندهٔ باز ندارد.",
        "amount_not_positive" => "مبلغ هر قلم تهاتر باید عدد صحیح ریالی مثبت باشد.",
        "counter_self" => "تعهد مقابل نمی‌تواند همان تعهد باشد.",
        "counter_missing" => "تعهد مقابل یافت نشد.",
        "counter_not_open" => "تعهد مقابل ماندهٔ باز ندارد.",
        "counter_same_side" => "تعهد مقابل باید از سمت مقابل تعهد اصلی باشد.",
        "exceeds_free" => "سهم پیشنهادی از بخش آزاد تعهد بیشتر است؛ مبلغ معرفی‌شده و دستور یا رزرو فعال خارج از تهاتر است.",
        _ => "قلم تعهد تهاتر معتبر نیست."
    };

    // Recomputes the free-portion eligibility from current state and the per-obligation claimed amount
    // (primary items plus counter obligations). Returns null when every obligation stays within its free
    // portion; otherwise the first problem token.
    private (string? Problem, Dictionary<Guid, long> Claims) NettingCheck(string customer, NettingItem[] items)
    {
        var claims = new Dictionary<Guid, long>();
        var obligations = state.Obligations.ToDictionary(item => item.Id);
        foreach (var item in items)
        {
            if (item is null || item.ObligationId == Guid.Empty) return ("item_invalid", claims);
            if (!obligations.TryGetValue(item.ObligationId, out var primary) || primary.Customer != customer) return ("primary_missing", claims);
            if (primary.OpenIrr <= 0 || primary.Status != "open") return ("primary_not_open", claims);
            if (item.FreeIrr <= 0) return ("amount_not_positive", claims);
            if (item.CounterObligationId is Guid counterId)
            {
                if (counterId == item.ObligationId) return ("counter_self", claims);
                if (!obligations.TryGetValue(counterId, out var counter)) return ("counter_missing", claims);
                if (counter.OpenIrr <= 0 || counter.Status != "open") return ("counter_not_open", claims);
                if (counter.Side == primary.Side) return ("counter_same_side", claims);
            }
            claims[item.ObligationId] = NettingAdd(claims.GetValueOrDefault(item.ObligationId), item.FreeIrr);
            if (item.CounterObligationId is Guid add) claims[add] = NettingAdd(claims.GetValueOrDefault(add), item.FreeIrr);
        }
        foreach (var pair in claims)
        {
            var (_, _, free) = NettingPortion(obligations[pair.Key]);
            if (pair.Value > free) return ("exceeds_free", claims);
        }
        return (null, claims);
    }

    // POST /api/netting-proposals — manual proposal over free portions only (writer roles, existing panel
    // approval/independence via WithPanelApproval at the route). Persists the proposal as "proposed".
    internal NettingView CreateNettingProposal(StaffAccount actor, NettingDraft input)
    {
        lock (gate)
        {
            NettingWriter(actor);
            if (!IsCurrentActorForApproval(actor)) throw new ScopeDenied();
            var profile = NettingCustomer(input.Customer);
            if (input.Items is not { Length: > 0 } requested)
                throw new PilotException("حداقل یک قلم تعهد برای تهاتر انتخاب کنید.");
            var seen = new HashSet<Guid>();
            var items = new List<NettingItem>();
            foreach (var item in requested)
            {
                if (item is null || item.ObligationId == Guid.Empty || !seen.Add(item.ObligationId))
                    throw new PilotException("شناسهٔ تعهد انتخاب‌شده معتبر یا یکتا نیست.");
                if (item.FreeIrr <= 0) throw new PilotException(NettingProblemMessage("amount_not_positive"));
                items.Add(new(item.ObligationId, item.FreeIrr,
                    item.CounterObligationId is Guid counter && counter != Guid.Empty ? counter : null));
            }
            var evidence = NettingEvidenceText(input.AgreementEvidence);
            var reference = NettingEvidenceReference(profile.KimiaCode, evidence)
                ?? throw new PilotException("ارجاع فیش پرداخت معتبر متعلق به همین مشتری یافت نشد؛ شاهد توافق باید فیش پرداخت معتبر موجود باشد.");
            var reason = NettingReason(input.Reason);
            var proposalItems = items.ToArray();
            var (problem, _) = NettingCheck(profile.KimiaCode, proposalItems);
            if (problem is not null) throw new PilotException(NettingProblemMessage(problem));
            var proposal = new NettingProposal(Guid.NewGuid(), profile.KimiaCode, proposalItems, evidence, NettingProposed, 1,
                actor.TelegramId, clock.GetUtcNow(), null, null, reason);
            SaveSecurity(() =>
            {
                state.NettingProposals.Add(proposal);
                Log("netting", null, null, FormattableString.Invariant(
                    $"action=proposed;status={proposal.Status};proposal={proposal.Id:D};customer={proposal.Customer};items={proposal.Items.Length};totalIrr={NettingProposalTotal(proposal.Items)};version={proposal.Version};actor={actor.TelegramId};evidence={reference};reason={(reason is null ? "none" : "provided")}"));
            });
            return NettingViewOf(proposal);
        }
    }

    // POST /api/netting-proposals/{id}/approve — independent decision by an existing configured split
    // approver (CanApproveSplit); the creator can never decide its own proposal (403). approve ->
    // "approved"; reject (with required reason) -> "rejected". Stale version or drifted eligibility -> 409.
    internal NettingView DecideNettingProposal(StaffAccount actor, Guid id, NettingDecision input)
    {
        lock (gate)
        {
            NettingWriter(actor);
            if (!IsCurrentActorForApproval(actor)) throw new ScopeDenied();
            var index = state.NettingProposals.FindIndex(item => item.Id == id);
            if (index < 0) throw new ScopeDenied();
            var proposal = state.NettingProposals[index];
            if (!CanApproveSplit(actor) || proposal.CreatedBy == actor.TelegramId) throw new ScopeDenied();
            var action = string.IsNullOrWhiteSpace(input.Action) ? "approve" : input.Action.Trim().ToLowerInvariant();
            if (action is not ("approve" or "reject"))
                throw new PilotException("اقدام تصمیم پیشنهاد تهاتر باید تأیید یا رد باشد.");
            if (input.ExpectedVersion <= 0) throw new NettingConflict();
            if (proposal.Status != NettingProposed)
            {
                // Idempotent replay by the recorded independent decider only; no second decision or effect.
                var recorded = proposal.Status == NettingRejected ? "reject" : "approve";
                if (proposal.ApprovedBy == actor.TelegramId && action == recorded && input.ExpectedVersion <= proposal.Version)
                    return NettingViewOf(proposal);
                throw new NettingConflict();
            }
            if (input.ExpectedVersion != proposal.Version) throw new NettingConflict();
            var (problem, _) = NettingCheck(proposal.Customer, proposal.Items);
            if (problem is not null) throw new NettingConflict();
            var reference = NettingEvidenceReference(proposal.Customer, proposal.AgreementEvidence) ?? throw new NettingConflict();
            var now = clock.GetUtcNow();
            NettingProposal saved;
            if (action == "reject")
            {
                var rejectReason = NettingRequiredReason(input.Reason, "دلیل رد پیشنهاد تهاتر الزامی است.");
                saved = proposal with
                {
                    Status = NettingRejected, Version = checked(proposal.Version + 1), ApprovedBy = actor.TelegramId,
                    ApprovedAt = now, Reason = rejectReason
                };
            }
            else
            {
                var reason = NettingReason(input.Reason) ?? proposal.Reason;
                saved = proposal with
                {
                    Status = NettingApproved, Version = checked(proposal.Version + 1), ApprovedBy = actor.TelegramId,
                    ApprovedAt = now, Reason = reason
                };
            }
            SaveSecurity(() =>
            {
                state.NettingProposals[index] = saved;
                Log("netting", null, null, FormattableString.Invariant(
                    $"action={(action == "reject" ? "rejected" : "approved")};status={saved.Status};proposal={saved.Id:D};customer={saved.Customer};items={saved.Items.Length};totalIrr={NettingProposalTotal(saved.Items)};version={saved.Version};actor={actor.TelegramId};evidence={reference};reason={(saved.Reason is null ? "none" : "provided")}"));
            });
            return NettingViewOf(saved);
        }
    }

    // POST /api/netting-proposals/{id}/apply — approved -> applied, idempotent netting:{id}:apply. Only
    // OpenIrr/Version of the involved obligation rows change; the rows (Id/SourceTradeId/OriginalIrr/Due/
    // Status/CreatedAt) stay and the applied proposal id is their netting reference. Re-validates the
    // free portion and the evidence from current state; drift -> 409. No money movement or external call.
    internal NettingView ApplyNettingProposal(StaffAccount actor, Guid id, NettingApply input)
    {
        lock (gate)
        {
            NettingWriter(actor);
            if (!IsCurrentActorForApproval(actor)) throw new ScopeDenied();
            var index = state.NettingProposals.FindIndex(item => item.Id == id);
            if (index < 0) throw new ScopeDenied();
            var proposal = state.NettingProposals[index];
            if (proposal.Status == NettingApplied)
            {
                if (input.ExpectedVersion == proposal.Version || input.ExpectedVersion == proposal.Version - 1)
                    return NettingViewOf(proposal);
                throw new NettingConflict();
            }
            if (proposal.Status != NettingApproved || input.ExpectedVersion != proposal.Version) throw new NettingConflict();
            var (problem, claims) = NettingCheck(proposal.Customer, proposal.Items);
            if (problem is not null) throw new NettingConflict();
            var reference = NettingEvidenceReference(proposal.Customer, proposal.AgreementEvidence) ?? throw new NettingConflict();
            var now = clock.GetUtcNow();
            var saved = proposal with
            {
                Status = NettingApplied, Version = checked(proposal.Version + 1), AppliedBy = actor.TelegramId, AppliedAt = now
            };
            SaveSecurity(() =>
            {
                state.NettingProposals[index] = saved;
                foreach (var pair in claims)
                {
                    var position = state.Obligations.FindIndex(item => item.Id == pair.Key);
                    var obligation = state.Obligations[position];
                    if (obligation.OpenIrr < pair.Value) throw new NettingConflict();
                    state.Obligations[position] = obligation with
                    {
                        OpenIrr = obligation.OpenIrr - pair.Value, Version = checked(obligation.Version + 1)
                    };
                }
                Log("netting", null, null, FormattableString.Invariant(
                    $"action=applied;status={saved.Status};proposal={saved.Id:D};customer={saved.Customer};items={saved.Items.Length};totalIrr={NettingProposalTotal(saved.Items)};version={saved.Version};actor={actor.TelegramId};operationKey={NettingOperationKey(saved.Id)};evidence={reference};reason={(saved.Reason is null ? "none" : "provided")}"));
            });
            return NettingViewOf(saved);
        }
    }

    // GET /api/netting-proposals/{id} — reader roles Owner/Manager/Operator/Accountant; unknown id 403.
    internal NettingView ReadNettingProposal(StaffAccount actor, Guid id)
    {
        lock (gate)
        {
            NettingReader(actor);
            var proposal = state.NettingProposals.SingleOrDefault(item => item.Id == id) ?? throw new ScopeDenied();
            return NettingViewOf(proposal);
        }
    }

    // GET /api/netting-proposals?customer=&status= — approved S-04 read model (Q-17 S-04 data contract):
    // proposal summaries plus the current free-portion eligible obligations (same formula as validation).
    internal object ListNettingProposals(StaffAccount actor, string? customer, string? status)
    {
        lock (gate)
        {
            NettingReader(actor);
            var filterStatus = string.IsNullOrWhiteSpace(status) ? null : status.Trim().ToLowerInvariant();
            if (filterStatus is not null && filterStatus is not (NettingProposed or NettingApproved or NettingApplied or NettingRejected))
                throw new PilotException("وضعیت پیشنهاد تهاتر معتبر نیست.");
            string? code = null;
            if (!string.IsNullOrWhiteSpace(customer))
            {
                var text = customer.Trim();
                var profile = Guid.TryParse(text, out var id) ? state.CustomerProfiles.SingleOrDefault(item => item.Id == id) : CustomerByCode(text);
                if (profile is null) throw new ScopeDenied();
                code = profile.KimiaCode;
            }
            var items = state.NettingProposals
                .Where(item => (code is null || item.Customer == code) && (filterStatus is null || item.Status == filterStatus))
                .OrderByDescending(item => item.CreatedAt).ThenBy(item => item.Id)
                .Select(proposal =>
                {
                    var view = NettingViewOf(proposal);
                    return new
                    {
                        id = proposal.Id, customer = proposal.Customer, customerName = view.CustomerName,
                        counterpart = view.Counterpart, counterpartName = view.CounterpartName,
                        freeIrr = IrrText(NettingProposalTotal(proposal.Items)), status = proposal.Status,
                        version = proposal.Version, at = proposal.CreatedAt, agreementEvidence = proposal.AgreementEvidence
                    };
                }).ToArray();
            var eligible = state.Obligations
                .Where(item => item.OpenIrr > 0 && item.Status == "open" && (code is null || item.Customer == code))
                .OrderBy(item => item.Customer, StringComparer.Ordinal).ThenBy(item => item.Due).ThenBy(item => item.Id)
                .Select(item => (Obligation: item, Portion: NettingPortion(item))).Where(row => row.Portion.Free > 0)
                .Select(row => new
                {
                    obligationId = row.Obligation.Id, customer = row.Obligation.Customer, side = row.Obligation.Side,
                    originalIrr = IrrText(row.Obligation.OriginalIrr), openIrr = IrrText(row.Obligation.OpenIrr),
                    freeIrr = IrrText(row.Portion.Free), introducedIrr = IrrText(row.Portion.Introduced),
                    activeIrr = IrrText(row.Portion.Active), due = row.Obligation.Due
                }).ToArray();
            return new { items, eligible };
        }
    }

    private NettingObligationView[] NettingObligationViews(NettingProposal proposal)
    {
        var ids = proposal.Items.Select(item => item.ObligationId)
            .Concat(proposal.Items.Where(item => item.CounterObligationId is not null).Select(item => item.CounterObligationId!.Value))
            .Distinct().ToArray();
        var applied = state.NettingProposals.Where(item => item.Status == NettingApplied).ToArray();
        var views = new List<NettingObligationView>();
        foreach (var obligationId in ids)
        {
            var obligation = state.Obligations.FirstOrDefault(item => item.Id == obligationId);
            if (obligation is null) continue;
            var netted = 0L;
            var references = new List<string>();
            foreach (var done in applied)
            {
                var amount = 0L;
                foreach (var item in done.Items)
                {
                    if (item.ObligationId == obligation.Id) amount = NettingAdd(amount, item.FreeIrr);
                    if (item.CounterObligationId == obligation.Id) amount = NettingAdd(amount, item.FreeIrr);
                }
                if (amount <= 0) continue;
                netted = NettingAdd(netted, amount);
                references.Add(done.Id.ToString("D"));
            }
            views.Add(new NettingObligationView(obligation.Id, obligation.Customer, obligation.Side, IrrText(obligation.OriginalIrr),
                IrrText(obligation.OpenIrr), IrrText(netted), references.Count == 0 ? null : string.Join(",", references),
                obligation.Status, obligation.Version));
        }
        return [.. views];
    }

    private NettingView NettingViewOf(NettingProposal proposal)
    {
        var profile = state.CustomerProfiles.FirstOrDefault(item => item.KimiaCode == proposal.Customer);
        var counterId = proposal.Items.Select(item => item.CounterObligationId).FirstOrDefault(item => item is not null);
        var counterObligation = counterId is Guid id ? state.Obligations.FirstOrDefault(item => item.Id == id) : null;
        var counterpart = counterObligation?.Customer;
        var counterpartProfile = counterpart is null ? null : state.CustomerProfiles.FirstOrDefault(item => item.KimiaCode == counterpart);
        return new NettingView(proposal.Id, proposal.Customer, profile is null ? null : TradeCustomerName(profile), proposal.Items,
            proposal.AgreementEvidence, proposal.Status, proposal.Version, proposal.CreatedBy, proposal.CreatedAt,
            proposal.ApprovedBy, proposal.ApprovedAt, proposal.Reason, proposal.AppliedBy, proposal.AppliedAt,
            NettingOperationKey(proposal.Id), counterpart, counterpartProfile is null ? null : TradeCustomerName(counterpartProfile),
            NettingObligationViews(proposal));
    }
}
