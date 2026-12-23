# GoldSettle — Settlement Discovery v0.9 Re-plan (Sonnet-ready)

- **Version:** 1.0 — 2026-12-22 (planning only; **implementation has NOT started**)
- **Audience:** Sonnet-class implementer working in a **fresh session** with no access to earlier conversation. Follow this file literally; do not widen scope. If a card is blocked, stop and ask the one question named in the card.
- **Repository root:** `D:\Project\goldsettel` (all paths below are relative to it)
- **Planning baseline:** `main` at `b9fe3c1ec666d2d6c2ed29d18d02b3b7279fc9ca`
- **Companion documents (read first, in this order):**

| File | Role |
|---|---|
| `AGENTS.md` | Repository rules: one card per session, graphify before/after edits, handoff, commit, no secrets, no production writes |
| `docs/review/2026-12-22-discovery-v0.9-gap-analysis.md` | Evidence-backed gap/conflict analysis of Settlement Discovery v0.9 vs code/plan |
| `docs/review/discovery-v0.9/OWNER-DECISIONS.md` | **Gate D00** — owner answers to C-01…C-12 and OI-01…OI-27. Do not start a blocked card until its rows are filled. |
| `docs/review/discovery-v0.9/progress.json` | Machine-readable card/gate tracker for this workstream (separate from MVP `progress.json`) |
| `docs/review/discovery-v0.9/README.md` | Context-restoration + progress protocol |
| `docs/review/discovery-v0.9/KICKOFF-PROMPT.md` | Copy-ready prompt for the next implementation session |
| `Settlement_Discovery_v0.9_FA.docx` (owner-provided; text summary in gap analysis) | Source requirements. It is **draft v0.9**, not final policy. |

---

## 0. Non-negotiable rules (read before any card)

1. **Source precedence:** `AGENTS.md` → owner-approved decisions in `tasks/00-START.md`/task cards and `OWNER-DECISIONS.md` → this plan → discovery draft v0.9. Where discovery clashes with an owner-approved decision, the conflict table (C-01…C-12 below) wins **until the owner records a new decision in `OWNER-DECISIONS.md`**.
2. **Do not invent policy.** Discovery v0.9 marks many items «پیشنهاد» (proposal) or «استعلام/OI-xx» (open). A card whose row says `blocked-owner` must not be implemented; if you believe work is possible, stop and ask the one focused question listed on the card.
3. **Preserve verified work.** Do not change the 32-card MVP selector (`progress.json`), `tasks/Acceptance.csv` history, done handoffs, or the mock-B redesign tracker. **UX-B3 changes are currently staged and uncommitted** (`web/src/style.css`, `handoffs/UX-B3.md`, `docs/review/mockup-b/progress.json`); do not revert, amend or commit them from this workstream. If `git status` shows unexpected local changes, stop and report instead of resetting.
4. **Mock-only MVP scope.** Synthetic data, isolated tests, mock Kimia (`FakeKimia`, `PolicyFakeBalances`), fake Telegram/clock transports. No production writes, no real customer messages, no secrets/keys/receipts in Git or logs. Real Kimia is P01 (separate, blocked).
5. **Existing invariants that every card must preserve:**
   - integer IRR internally, explicit toman display, string IDs retaining leading zeros;
   - Asia/Tehran dates, fixed 18:00 cutoff **until OI-01 is answered** (then configurable as decided);
   - fixed contract: receiving ≠ interpreting ≠ validating ≠ posting; no AI authorization/fabricated digits/recipient selection/financial side effects;
   - sensitive panel actions keep independent Telegram private approval (`TelegramSensitiveApproval`, fail-closed);
   - append-only financial/audit history; corrections only with authorization and original reference;
   - capacity rule: reserved + posted ≤ free capacity on both debtor and destination-account sides; never subtract a posted amount twice; never release a hold while delivery/outcome is uncertain;
   - one logical outbox per instruction/recipient/version; lookup before retry; Kimia treated as a black box with opaque two references;
   - creditor summary stays on the current 6-field allowlist **until C-01 is decided**; no original image/file/identity/account details to the other group.
6. **Graphify is mandatory** for any source/test edit: after staging intended files run `python scripts/code_graph.py` then `python scripts/code_graph.py --check`; record nodes/edges/source SHA256 in the handoff; never commit `graphify-out/`. Documentation-only edits do not require it.
7. **One card = one session = one commit = one handoff.** Full command list and handoff template are in §5.
8. **E2E-first verification (owner priority, 2026-12-22).** Automated **end-to-end** tests are the primary acceptance evidence for every card. Each card must exercise the complete path through the real application host/API (and Playwright UI when the change is user-visible) with disposable PostgreSQL, mock Kimia (`FakeKimia`), fake Telegram transport and fake clock, asserting both the observable result and the prohibited side effects. Unit tests are supporting/defense-in-depth only and never substitute for an E2E scenario. Prefer the shared `tests/e2e/` harness once UX-B4/B5 lands; until then use the existing integration-through-actual-host pattern (`BaselineTests`, `SettlementMvpTests`, `StageTests`) and `tests/ui-*.cjs` Playwright scripts, keeping fixtures synthetic and outside Git. A card cannot be `done` with only unit tests.

---

## 0.1 Owner decision gate (D00) — must be answered first

Owner fills `docs/review/discovery-v0.9/OWNER-DECISIONS.md`. A card is unblocked only when every OI/conflict listed in its **Owner dependencies** row has a written decision. The defaults below stand until then:

| Ref | Conflict / question | Default (current behavior) |
|---|---|---|
| C-01 | Creditor summary: 6-field allowlist vs cumulative+remaining | Keep 6-field allowlist (BR-20 change is blocked D07) |
| C-02 | Non-collection: Kimia corrective pair reopens same order vs new-debt-with-reference | Keep current correction pair; **D06 blocked** |
| C-03 / OI-01 | Fixed 18:00 vs configurable 18/19/20 deadline, introduction deadline, reminders, extender | Keep fixed 18:00; **D03 blocked** |
| C-04 | Manager commands: panel structured only vs strict text preview + voice transcript | Keep current endpoints behind existing flags; clarify in D00 |
| C-05 / OI-22 | Credit ceiling, netting and score | **Answered 2026-12-23** — C-05/OI-13: max-outstanding-debt model, manager-approved ceiling per customer shared across Ganjineh and market under the same verified identity; consumption = valid outstanding debt across both channels without double-counting; reservations/account introductions do not reduce debt by themselves; unknown credit null, never zero/unlimited. OI-16: manual netting of free portion only, both parties' agreement + authorized approval, individual obligation rows preserved, never auto-net overpayments against shortfalls. OI-22: governance approved (optional, transparent, never auto-changes ceiling); formula/weights/minimum sample pending. **D08 blocked** (D01 prereq + OI-22 formula; data-source/reconciliation OI-14 open; `MinimumCreditIrr` is NOT an implemented max-debt ceiling) |
| C-06 / OI-12 | Ganjineh users/roles/calendar vs local `settings.staff` + Tehran clock | Keep local config/clock; **D10 blocked external** |
| C-07 | WhatsApp: removed vs capabilities matrix | No code path; doc change only after owner confirms (D12) |
| C-08 / OI-05 | Pending PAYA/SATNA effect timing | Owner already decided: counts as paid if controls pass; collection remains independent |
| C-09 / OI-10 | Role tiers & amount ceilings (expert/supervisor/manager) | Keep existing roles + independent Telegram approval; **D09 blocked** |
| C-10 / OI-11 | Customer group members: owner-only control vs current leave-flag/representatives model | Keep owner 2026-12-21 decision; discovery proposal open |
| C-11 | Capacity/performance targets | Deferred & unverified (S25 waiver) |
| C-12 / OI-23 | Migration of base data/groups/credits/balances/open obligations | Legacy migration only; **D10 blocked** |

Also still open and blocking their cards: OI-02, OI-04, OI-06, OI-08, OI-09, OI-15, OI-24, OI-25, OI-26, OI-27 (see decision sheet). Owner answers recorded 2026-12-23: C-01…C-04 keep current; C-05/OI-13, OI-16 and OI-22 (governance; formula pending) recorded in `OWNER-DECISIONS.md`. OI-14 final balance data-source/reconciliation and OI-17/18/19 remain explicitly open.

---

## 0.2 Card list, status and execution order

Tracker: `docs/review/discovery-v0.9/progress.json`. Card status values: `blocked-owner`, `blocked-prereq`, `blocked-external`, `ready`, `deferred`, `in-progress`, `done`.

| Card | Title | Status at planning | Depends on | Key owner/external blockers | Commit message |
|---|---|---|---|---|---|
| **D00** | Owner decision sheet | `awaiting-owner` | — | Owner fills C-01…C-12 + OIs | (no commit — owner document) |
| **D11** | Manager daily private report & dashboard gap metrics | **`ready`** | — | None (existing data only; no credit/score) | `D11: add manager daily private report and dashboard gap metrics` |
| **D01** | Trade & obligation core + moznea conversion | `blocked-owner` | D00 | OI-25 (rounding/duplicate), OI-15 (post-approval edit/cancel) | `D01: add trade and obligation domain with moznea conversion` |
| **D05** | Receipt multi-obligation application | `blocked-prereq` | D01 | — (BR-14 basis; D00 must approve plan) | `D05: apply one receipt to multiple obligations of one customer` |
| **D02** | Allocation engine v2 (criteria, preview edit, bipartite coverage, re-run) | `blocked-prereq` | D01 | OI-26 (limits/criteria/re-run) | `D02: manager-configurable allocation criteria and multi-account planning` |
| **D03** | End-of-day carry-over & configurable deadlines | `blocked-prereq` | D01, D02 | OI-01 (deadline/calendar), OI-02; Ganjineh calendar external | `D03: carry-over selection and configurable settlement deadline` |
| **D04** | Reallocation of unpaid remainder | `blocked-prereq` | D03 | OI-04 (authority/in-flight) | `D04: reallocate unpaid remainder with in-flight payment check` |
| **D06** | Collection, reversal & surplus disposition | `blocked-owner` | D01, D05 | OI-05, OI-06, C-02 | `D06: independent collection, reversal-as-new-debt and surplus disposition` |
| **D07** | Creditor summary content & masking | `blocked-owner` | — | C-01, OI-08 | `D07: extend creditor summary content and masking policy` |
| **D08** | Credit ceiling, consumption & netting | `blocked-owner` | D01 | OI-22 formula/weights/minimum sample pending owner approval; D01 prereq; OI-14 data-source/reconciliation open (C-05/OI-13/OI-16 answered 2026-12-23) | `D08: add credit ceiling, consumption and netting` |
| **D09** | Authority matrix & queue long-stop | `blocked-owner` | — | OI-09, OI-10, OI-12, C-09 | `D09: role authority ceilings, second approval and queue long-stop` |
| **D10** | Ganjineh adapters, identity merge & onboarding migration | `blocked-external` | D01 | OI-11, OI-12, OI-23; Ganjineh API/sandbox (S04 BLOCKED) | `D10: integrate Ganjineh users, calendar and customer identity adapters` |
| **D12** | Productization separation & out-of-scope register | `deferred` | D10 | C-07; post-pilot architecture | `D12: separate settlement/OCR core from gold-specific adapters` |
| **D13** | Auto-accept receipt policy | `deferred` | D05, D02 | OI-26 | `D13: configurable receipt auto-accept policy` |
| **D14** | NFR capacity validation | `deferred` | — | C-11 (owner waived load testing) | `D14: capacity validation benchmarks` |

**Selection rule for a fresh session:** read `progress.json`; if no card is `in-progress`/`active`, choose the first card in ID order with `status == "ready"` whose dependencies are `done` and whose gate `GD0` is satisfied. At planning time only **D11** is ready after the owner approves this plan. Never start a blocked card; report and stop.

---

## 1. Architecture map for the implementer

Current pilot state (schema **v13**, `server/RuntimeStore.cs:11`) lives in `PilotState` + `SecurityProjection` (checkpoint lists persisted through `RuntimeStore`/`TransactionalStore`). Adding a persisted list requires: append a trailing optional parameter to `SecurityProjection` (or `PilotState`), pass it through `Restore`/`Save`/`LegacyStage.Import` null-safely, bump `CurrentSchemaVersion`, and add an upgrade/restart test.

Existing entities (do **not** rename or repurpose them):

| Concept in code | File | Meaning |
|---|---|---|
| `Incoming` / `Slip` / `ReviewCase` | `Pilot.cs`, `ReceiptReader.cs`, `ReviewQueue.cs` | Raw message, OCR slip, staff review case |
| `ReceiveRequest` / `ReceiveRevision` / `BankAccountVersion` | `ReceiveRequests.cs` | Creditor account introduction with versioned account, amount, due, limits |
| `AllocationReservation` / `AllocationShare` | `Allocations.cs` | Bilateral hold per payer/request; `OrderId` link; capacity accounting |
| `Order` | `Pilot.cs` | Payment instruction for one payer within one receive request (due date, amount, destination mask, channel, binding) |
| `PaymentClaim` / `PaymentIdentity` / `PaymentEvidence` | `PaymentMatching.cs` | Matched receipt claim for one order: bank identity, evidence, split |
| `PaymentSplit` / `SurplusCase` | `PaymentSplits.cs` | Ordinary + extra split approval; surplus record only |
| `PostingOperation` / `PostingSummary` | `PaymentPosting.cs` | Mock Kimia operation (original or correction), opaque RefA/RefB |
| `TimingCase` / `ExtraLedgerItem` | `SettlementDay.cs` | Cross-day timing/boundary queue and post-close extra ledger |
| `ManagerPolicy` | `ManagerPolicies.cs` | Versioned stop/priority/exclusive/restriction/extension/emergency policy |
| `CustomerProfile` | `Customers.cs` | Kimia-code keyed customer; groups and representatives in separate lists |

**Not present (discovery gaps):** `Trade`, `Obligation`, netting, credit, collection confirmation, positive reversal-as-new-debt, multi-obligation receipt application, carry-over, reallocation, Ganjineh identity/calendar, manager daily report.

New domain contracts (design guidance — final field names may adapt to repo style, but semantics and invariants are binding; all money is integer IRR, all IDs that may carry leading zeros are strings):

```csharp
// D01
enum TradeDirection { CompanySale = 1, CompanyPurchase = 2 } // customer buy from company => customer debtor; customer sell to company => customer creditor
enum TradeKind { InsideGanjineh = 1, OutsideGanjineh = 2 }    // independent of membership/channel
sealed record Trade(Guid Id, string Customer, TradeDirection Direction, TradeKind Kind,
    long AmountIrr, string Unit, long? MozneaIrr, string? WeightGramsX100, string? WeightState,
    string? GanjinehTradeId, string Source, string Status, /* draft|pending_approval|approved|rejected|cancelled */
    long Version, long CreatedBy, long? ApprovedBy, DateTimeOffset CreatedAt, DateTimeOffset? ApprovedAt,
    string? OperationKey, string? KimiaRefA, string? KimiaRefB);

sealed record Obligation(Guid Id, Guid SourceTradeId, string Customer, string Side /* receivable|payable */,
    long OriginalIrr, long OpenIrr, DateOnly Due, string Status, long Version);
// Invariant: only an approved Trade or a verified posting/correction changes OpenIrr.
// Invariant: ApprovedBy != CreatedBy for trade approval. No financial effect while draft/pending.
// Invariant: same GanjinehTradeId is idempotent; different payload with same ID is a conflict, never a second obligation.
// Moznea conversion (after OI-25 answers the rounding rule): weight(750-gold grams) = (AmountIrr / MozneaIrr) * 4.331802,
// rounded to 2 decimals per owner rule — the discovery example 20e9 toman @ 100e6 toman => 866.36 g is a test vector only
// after the owner confirms the rounding mode. Store unit and both raw inputs; never infer/guess missing values.
```

D02/D03/D04 add allocation settings/plans, carry-over selections, replacement links. D05 adds a per-obligation share record linked to one `PaymentClaim`; never reuse `SurplusCase` for obligations. D06 adds collection/reversal/surplus-outcome records. D08 adds credit ledger + netting records. Follow existing append-only/versioned patterns and fail-closed authorization.

---

## 2. Card specifications

Each card below is **one Sonnet session**. Do not combine cards. Before editing: run `git status`, read the card, confirm blockers in `OWNER-DECISIONS.md`, run `python scripts/code_graph.py`, record baseline SHA and callers. After editing: run the card’s **E2E scenarios through the real host/API (and Playwright UI where the card changes a panel/customer screen)**, then the full regression suite, web build if web changed, graphify regenerate + `--check`, write Persian handoff `handoffs/Dxx.md` from `tasks/HANDOFF.md`, update `docs/review/discovery-v0.9/progress.json` (card status, gates, evidence), commit card + handoff + tracker together. Add unit tests only where they protect a pure calculation/invariant that E2E already covers; they are supporting evidence, not the gate.

### D11 — Manager daily private report & dashboard gap metrics — **READY**

- **Goal:** implement the owner-confirmed parts of discovery Ch 14 / BR-23 that need no new policy and no credit/collection data:
  1. **Automatic end-of-day summary to the manager’s private Telegram and the panel.** After settlement day close (and optionally a configured report time), queue exactly one durable report per day per authorized manager/owner recipient; include only figures derived from authoritative existing records (due/paid/settled/outstanding counts and IRR amounts, partial, non-payment reported, timing cases open, incomplete pairs, delivery failures, cancellations), each number linking to existing drill-down identities (order/payment/timing-case IDs already present in `Dashboard`/`DossierRows`). No credit, no score, no collection-confirmed claim, no new financial effect, no message to groups/customers. Respect `RecoveryHeld`, `EmergencyStopped`, recipient binding/authorization, idempotency (one key per day/recipient), definite/unknown send states like `DayNotice`/`SettlementSummary`, and manager scope (`managerSettings.Scopes`).
  2. **Dashboard gap metrics using existing data:** duplicate-suspected/reviewed receipts (`possible_duplicate`/`duplicate_payment` cases already stored), overpayment/surplus cases (`PaymentSplit` approvals), overdue debt by due date (existing `outstanding`), plus drill-down rows for each; treat missing/unknown values as unknown, never zero.
- **Files (expected):** new `server/ManagerReports.cs` (or extend `ManagerDashboard.cs` + `SettlementDay.cs`), `server/Program.cs` routes (manager/owner scoped, existing `PanelAccess` + sensitive approval if actioned), `server/RuntimeStore.cs`/`TransactionalStore.cs` (projection + schema bump 13→14 if new list), `web/src/ManagerDashboard.jsx` (show the report section/metrics, existing class hooks/labels preserved), new tests `tests/GoldSettle.Tests/ManagerReportTests.cs` (or `ManagerDashboardTests.cs`), optional `tests/ui-manager-dashboard.cjs` extension **only if** the existing contract stays intact.
- **E2E acceptance scenarios (primary — real host/API + disposable PG + fake Telegram/Kimia/clock; Playwright on the dashboard screen):**
  1. **HTTP E2E scenario:** seed a disposable PostgreSQL store, drive the actual API from login through day close (`POST /api/settlement-day/close`), capture the generated report via the manager report route and the fake Telegram capture, and assert one report per authorized recipient with exact counts and IRR; repeat close/restart → no duplicate send; response/DB side effects checked.
  2. **HTTP E2E negative:** recovery hold / emergency stop / no configured manager recipient → no report queued; unknown values shown as unknown, not zero; group/customer chats receive nothing.
  3. **HTTP E2E safety:** definite Telegram failure retries under existing bounded policy, unknown outcome is never blindly resent, and financial rows/balances are byte-for-byte unchanged by the report run.
  4. **HTTP E2E dashboard:** period/role-scoped `GET /api/dashboard` returns duplicate-suspected, overpayment/surplus and overdue metrics with matching drill-down rows; unauthorized roles get 403.
  5. **Playwright UI E2E:** manager opens the dashboard, sees the daily report section and the new metric tiles with drill-down toggles; existing headings/controls and `tests/ui-manager-dashboard.cjs` stay intact.
- **Supporting unit tests (not the gate):** report-number formatting and day-key idempotency helper.
- **Out of scope:** credit/behavior section, collection confirmation, score, changing summary allowlist, Ganjineh recipients, auto report to anyone other than configured internal manager/owner.
- **Rollback:** disable the report scheduler/flag; keep existing dashboard; remove new tables via forward migration only if needed (prefer additive/lists); reconcile queued reports without financial writes.

### D01 — Trade & obligation core + moznea conversion (`blocked-owner`: OI-25, OI-15)

- **Goal:** add explicit trade registration and obligation ledger for external/internal trades per Ch 6 / BR-01…BR-04: staff/customer explicit announcement creates draft; staff sets inside/outside and direction; approval by an authorized staff member **other than the registrant**; Ganjineh trade-ID idempotency and duplicate-similar review; moznea amount/unit + weight calculation once OI-25 is answered; mock-Kimia trade posting after approval (operation key, lookup/recovery, opaque result) with no real financial transfer; edit/reject before approval; post-approval edit/cancel workflow per OI-15.
- **Do not start until:** owner records OI-25 (rounding rule & duplicate identity) and OI-15 (post-approval edit/cancel) in `OWNER-DECISIONS.md`; if only one is answered, ask the card’s one question and do not partially implement an unapproved policy.
- **E2E acceptance scenarios (primary — actual API host + disposable PostgreSQL + mock Kimia + Playwright UI for registration/approval screens):** full flow: register trade (all direction/type cases) → second staff approves via real sensitive-approval route → obligation visible in dossier/API → mock-Kimia posting with lookup-before-retry/partial/unknown recovery; assert registrant self-approval is rejected, same GanjinehTradeId replay is idempotent (changed payload conflicts), two similar announcements without ID create no obligation and land in human review, draft/pending shows zero obligation/financial side effect, moznea example vector and boundary rounding follow the owner’s OI-25 answer, and no real Kimia/Telegram call happens. UI: external trade registration/approval screen works end-to-end for operator/accountant/owner roles.
- **Supporting unit tests (not the gate):** rounding boundary and direction mapping helpers.
- **Evidence:** extend `tasks/Acceptance.csv` with new AC rows only after passing E2E tests.

### D05 — Receipt multi-obligation application (`blocked-prereq`: D01 done)

- **Goal (BR-14):** one receipt belonging to one direct customer may be applied to several of that customer’s obligations with an independently stored share per obligation; never apply one receipt to two customers; preserve existing overage/surplus split path (ordinary+extra) and duplicate/incomplete/name/timing controls; authoritative obligation state updated only after posting/recheck; provider contract remains opaque two-reference Kimia posting.
- **Blocked by:** D01 (obligation model). No owner policy blocker once D00 approves the plan.
- **E2E acceptance scenarios (primary — actual host/API + disposable PG + mock Kimia + Playwright on matching/post panel):** upload one 1,000,000,000 rial receipt for a customer with 300M/500M/200M obligations through the full intake → OCR fixture → review claim → posting flow; assert three independent obligation shares sum to gross, one pair of Kimia refs, balances changed once; over-total receipt goes to the approved split path and never over-settles; two-customer allocation rejected; duplicate upload consumes no obligation twice; edit/timing/stop recheck fails closed; existing single-obligation receipt flow and all S17/S17A/S18 E2E/acceptance scenarios stay green; UI shows the per-obligation shares on the review/posting screen.

### D02 — Allocation engine v2 (`blocked-prereq`: D01, D03? no; owner OI-26)

- **Goal (Ch 8, BR-10):** manager selects enabled criteria and their order (e.g., older due, urgency, fewest receipts, manager priority; creditworthiness only if enabled by D08) with a persisted settings version; proposal preview shows shares, reasons, remaining capacity and can be regenerated or manually edited (validated against both capacities, limits, policy version); planner solves multi-request/multi-debtor coverage — must cover the A/B example (two 500M accounts: debtor A eligible for both, debtor B only first → plan covers 1,000M by assigning B→first, A→second); re-run only uses free balances and leaves prior instructions untouched; approval reserves atomically as today.
- **Owner dependencies:** OI-26 answers minimum amount, max payers, priority of old balances, re-run limits; criteria list/weights. Do not invent numeric defaults.
- **E2E acceptance scenarios (primary — actual API host + disposable PG + mock Kimia + Playwright on allocation preview):** set up two 500M destination accounts; debtor A eligible for both, debtor B only first; run the preview/approve/reserve/send flow through the HTTP API and assert the stored plan covers 1,000M (B→first, A→second) where a greedy largest-first plan would fail; preview manual edit respects both capacities and returns conflict on stale versions; settings version is stored with the run; re-run after a new account uses only free balance and preserves prior orders; concurrent reservation race through the real host yields one winner (reuse S14 PG race pattern); existing priority/exclusive/stop policies still block; UI preview shows reasons, editable shares and remaining capacity.

### D03 — End-of-day carry-over & configurable deadlines (`blocked-prereq`: D01, D02; owner OI-01/OI-02)

- **Goal (Ch 9, BR-11):** manager views receivables/payables by customer and selects a row, several rows or part of an obligation to carry to the next working day; active allocations are not moved; system totals selections and runs the next-day allocation algorithm on remaining allocatable obligations; preview → deficit/surplus handling (partial payment from company accounts, surplus receipt to company accounts, or transfer obligation) → approve → reserve/send; configurable day-end/next-day deadline, introduction deadline and reminders per owner decision; separate timestamps for deposit, send, receive, review, close; working-calendar source adapter (Ganjineh calendar when available, otherwise an explicit day list — do not guess holidays).
- **Owner dependencies:** OI-01 (deadline/reminder times, extender), OI-02 (account introduction without declared amount), company-account document handling OI-17.
- **E2E acceptance scenarios (primary — actual host/API + disposable PG + mock Kimia + Playwright on settlement-day screen):** manager selects a full row and a partial obligation for next-day carry-over via the UI/API; assert totals, that active holds are untouched, the next-day run is idempotent, and the remaining allocatable excludes the transferred part; deficit/surplus company-account decisions are audited and reversible only by a new authorized action; configurable deadline boundary scenarios mirror S16 17:55/18:00/18:05/late/unknown-time cases through the real host; calendar adapter uses supplied days and never guesses holidays; no financial effect before authorization; repeat close/restart creates no duplicate notices or orders.

### D04 — Reallocation of unpaid remainder (`blocked-prereq`: D03; owner OI-04)

- **Goal (Ch 9, BR-12):** at deadline the unpaid remaining of an instruction can be extended, followed up, or reallocated to a second debtor **only by the authorized role after checking in-flight payments**; original and replacement remain linked; deadline expiry alone never cancels or releases the reserve; if both paths pay, the over-collection (800 original, 300 paid, 500 reallocated, both 500 paid = 1,300) is detected and handled as an independent exception; late/post-reallocation receipts do not post ordinary automatically.
- **Owner dependencies:** OI-04 (who may reallocate, in-flight evidence required).
- **E2E acceptance scenarios (primary — actual host/API + disposable PG + mock Kimia + fake Telegram + Playwright on the reallocation screen):** after deadline, authorized staff reallocates the unpaid 500M of an 800M instruction (300M already paid) to a second debtor; both debtors pay 500M; assert original+replacement are linked, the extra 500M is flagged as an independent exception, deadline expiry alone released nothing, the in-flight confirmation is enforced, a late receipt after replacement is held, concurrent reallocation has one winner, and existing full-cancellation flows stay green.

### D06 — Collection, reversal & surplus disposition (`blocked-owner`: OI-05, OI-06, C-02)

- **Goal (Ch 10–11, BR-16…BR-18):** positive collection state independent of acceptance/posting; collection confirmation workflow/evidence per owner; non-collection proof and reversal document as **new current debt referencing the prior operation** (if owner confirms BR-18 over current correction-pair semantics), general reversal for any accepted receipt, duplicate-correction protection; surplus disposition workflow (assign to another obligation of same customer, transfer, return, final corrective/final document reference) with roles/approvals; wrong-destination and unreferenced-deposit cases with explicit decision.
- **Owner dependencies:** OI-05 (collection evidence/who/timing), OI-06 (surplus options/authority), C-02 (reversal semantics vs current S18B/S22 behavior).
- **Do not start until** all three are answered; changing C-02 requires a migration/compatibility plan for existing correction pairs and re-running AC18/AC25.
- **E2E acceptance scenarios (primary — actual host/API + disposable PG + mock Kimia + fake Telegram + Playwright on the exception/split screens):** report non-collection through the operator route with real independent approval → reversal creates the owner-approved representation with a reference to the prior operation and duplicate-correction protection; positive collection confirmation flow end-to-end; surplus disposition through the UI/API for assign-to-other-obligation/transfer/return with audit and final document ref; wrong-destination and unreferenced-deposit cases reach authorized decision; assert original history is never deleted and financial effects apply once; AC18/AC25 E2E scenarios stay green or are intentionally updated with evidence.

### D07 — Creditor summary content & masking (`blocked-owner`: C-01, OI-08)

- **Goal:** only if the owner approves cumulative received + remaining in creditor messages, extend the allowlisted summary with deterministic totals/remaining for the instruction; implement redaction/masking policy for original receipts (original stays unchanged; sendable copy per policy) with explicit owner-selected option. Current 6-field allowlist remains the default and must not be weakened without C-01 answer.
- **E2E acceptance scenarios (primary — actual host/API + mock Kimia + fake Telegram capture + Playwright on the recipient screen):** after two partial receipts on one 800M instruction, the captured creditor messages contain exact amount/“total 300, remaining 500”/“total 800, remaining 0” (if C-01 approves), addressed only to the authorized recipient; no debtor identity/group/phone/internal chat/account details; no original media; pending settlement wording stays accurate; masking policy scenario (if owner chooses redaction) produces a sendable copy while the original stays unchanged; existing S19/AC22 E2E scenarios pass updated to the approved contract.

### D08 — Credit ceiling, consumption & netting (`blocked-owner`: D01 prereq; OI-22 formula pending; C-05/OI-13/OI-16 answered 2026-12-23)

- **Owner decisions recorded 2026-12-23 (source of truth: `OWNER-DECISIONS.md`):**
  - **C-05 / OI-13 (max outstanding debt):** each customer has a manager-approved credit ceiling, shared across Ganjineh and market transactions under the same verified customer identity. Consumption = valid outstanding debt across both channels without double-counting. Reservations and account introductions must not reduce debt by themselves. Unknown credit stays `null` — never zero or unlimited.
  - **OI-16 (netting):** manual netting only for the free portion, with both parties' agreement and authorized approval; preserve individual obligation records; never automatically net overpayments against shortfalls; introduced-account amounts stay out of netting (BR-06); Ganjineh credit rules independent.
  - **OI-22 (creditworthiness):** governance rules approved — score is optional, transparent (reason, sample size, formula version), never automatically changes the credit ceiling, and insufficient history must not yield a negative score. Formula, weights and minimum sample size remain **pending owner approval**. This residual item keeps D08 `blocked-owner`.
- **Explicit cautions (do not misread the current code):** the existing explicit manager `MinimumCreditIrr` restriction (`server/ManagerPolicies.cs`, `explicit_restriction` review in `Allocations.cs`) is a **minimum-credit restriction check only — NOT an implemented maximum-debt ceiling**. There is no credit ledger/consumption engine today. Final balance data-source and reconciliation authority (OI-14) remains explicitly open and must not be assumed.
- **Goal (Ch 7/12, BR-06/BR-07/BR-22 as answered):** manager-approved maximum-debt credit ceiling per verified customer identity (shared across channels), consumption from valid outstanding debt across both channels without double-counting, remaining capacity and history/audit, unknown ≠ 0/unlimited; manual netting of free portions only with agreement/authorized approval and obligation rows preserved; introduced-account amount excluded from netting; optional creditworthiness score only after the owner approves formula/weights/minimum sample — never auto-changing credit.
- **E2E acceptance scenarios (primary — actual host/API + disposable PG + mock Kimia + Playwright on the dossier/credit screen):** set a manager-approved maximum-debt ceiling for a customer, consume it from valid outstanding debt across both channel routes with no double-counting, assert remaining capacity/allocation blocking, that reservations and account introductions do not reduce debt by themselves, unknown credit stays null (not zero/unlimited), and history in dossier/API; manual netting scenario (introduced 400M + active instruction 250M → only 150M free; introduced amount stays out of netting; both parties' agreement + authorized approval recorded; obligation rows preserved; overpayment never auto-netted against a shortfall); creditworthiness governance (if/when formula approved) never auto-changes the ceiling; unauthorized roles get 403 and audit rows are visible only to authorized scopes. Do not start until OI-22 formula decision and D01 are resolved.

### D09 — Authority matrix & queue long-stop (`blocked-owner`: OI-09, OI-10, OI-12, C-09)

- **Goal (Ch 4/13, BR-21):** add per-operation/per-role amount ceilings and second-approval triggers per approved table; configurable queue long-stop warning/escalation with responsible role; keep existing independent Telegram approval and role model otherwise. Do not replace current roles until owner approves C-09.
- **E2E acceptance scenarios (primary — actual host/API + fake Telegram private approval + Playwright on the queue/authority screens):** a receipt/trade/split above a role’s ceiling is blocked or escalated and requires the approved second approver via the real private-approval flow; a case left claimed past the configured long-stop threshold raises the configured warning/escalation and audits it; returning/releasing a case lets another operator claim it; all existing queue/authority scenarios stay green.

### D10 — Ganjineh adapters, identity merge & onboarding migration (`blocked-external`)

- **Goal (Ch 4/12/15/19):** adapter interfaces for Ganjineh users/roles, calendar, membership identity merge (bazaar customer → Ganjineh member without duplicate balance/credit), and onboarding import of base data/groups/credits/balances/open obligations per OI-23. Blocked by S04 external app-identity/Ganjineh access; implement only against a documented authorized contract or synthetic adapter boundary after OI-11/OI-12/OI-23 are answered.
- **E2E acceptance scenarios (primary — actual host with a synthetic Ganjineh adapter/fake + disposable PG + Playwright role/calendar screens; real Ganjineh integration remains blocked external):** a synthetic Ganjineh user signs in with the mapped role and cannot exceed permissions; the working calendar controls day-close/holiday behavior without guessing; a bazaar customer later linked to Ganjineh membership keeps one dossier with no duplicate balance/credit; onboarding import is dry-run, reconciled by counts/hashes, and refuses partial or mismatched data.

### D12 — Productization separation & out-of-scope register (`deferred`)

- **Goal (Ch 3/15/18):** decouple settlement/OCR core from gold/TEHRAN-specific assumptions (calendar/deadline adapter, channel/finance/user/calendar/customer-credit boundaries) for future standalone productization; update capability/scope docs to remove WhatsApp per owner decision (C-07) and map the outage table (OI-19). Not required for current deployment; schedule after D00/D10 or pilot.
- **E2E acceptance scenarios (primary):** run the full S25 functional E2E flow and existing 19 UI scripts after decoupling to prove behavior is unchanged when gold-specific adapters are replaced by test adapters.

### D13 — Auto-accept receipt policy (`deferred`)

- **Goal (Ch 10, OI-26):** configurable auto-accept with amount ceiling, confidence threshold and rules; proposed rollout starts with human approval (current behavior). Implement only after owner sets thresholds; never bypass duplicate/incomplete/name/timing checks.
- **E2E acceptance scenarios (primary — actual host/API + OCR fixture + mock Kimia):** a clear receipt within the approved ceiling follows the auto-accept path with the same duplicate/name/timing controls; any uncertain/duplicate/missing field still lands in the review queue; randomized boundary fixtures never bypass controls.

### D14 — NFR capacity validation (`deferred`, owner waived)

- **Goal (Ch 17):** validate 1,000 groups, 5,000 receipts/day, ≥20 parallel, <10 s/<60 s decision times, ≥80% auto-post, zero critical errors. Explicitly deferred and unverified per owner S25 waiver (C-11); do not run or claim without a new owner decision.
- **E2E acceptance scenarios (primary, only when owner reopens):** automated load/scenario run through the real host on disposable infrastructure with synthetic fixtures, recording throughput/latency and zero-critical-error assertion.

---

## 3. Verification gates (every card)

| Gate | Requirement | Command / evidence |
|---|---|---|
| **GD0** | Owner decisions for the card are written in `OWNER-DECISIONS.md` (card lists which) | file diff/quote in handoff |
| **GD1** | Server build clean | `dotnet build server/GoldSettle.csproj --nologo` |
| **GD2 (primary)** | **Automated E2E scenarios pass** through the real application host/API — disposable PostgreSQL (`GOLDSETTLE_TEST_PG`), mock Kimia, fake Telegram transport/clock, synthetic attachments/OCR fixtures where needed — plus Playwright UI checks for every user-visible screen changed by the card. Assert both expected state and prohibited side effects; run the new tests first (must fail before the fix), then the full suite. | New `tests/e2e/` scenarios if the UX-B4/B5 harness exists; otherwise follow `BaselineTests`/`SettlementMvpTests`/`StageTests` actual-host patterns and `tests/ui-*.cjs` with Playwright/Chromium; command: `dotnet test tests/GoldSettle.Tests/GoldSettle.Tests.csproj --logger "console;verbosity=normal"` with `GOLDSETTLE_TEST_PG` (and `GOLDSETTLE_TEST_RECEIPT_TOOLS=1` for receipt fixtures) |
| **GD2u (supporting)** | Unit-level tests only where a pure helper/invariant warrants it; never the sole acceptance evidence | same test project, filtered |
| **GD3** | Web build (only if `web/` changed) | `cd web && npm ci && npm run build` |
| **GD4** | Graphify fresh + check OK (any source/test change) | `git add <intended files>` → `python scripts/code_graph.py` → `python scripts/code_graph.py --check`; record nodes/edges/source SHA256 |
| **GD5** | No regression of existing E2E/acceptance contracts | Full backend suite; existing `tests/ui-*.cjs` (at least affected ones; G3 full 19-script run remains UX-B6 gate) unmodified; S25 AC evidence unchanged or intentionally extended with evidence |
| **GD6** | Synthetic/mock only, no secrets/private data, no production writes | handoff statement + test fixtures outside repo |
| **GD7** | Acceptance rows updated only with evidence | new/updated `tasks/Acceptance.csv` rows only when executed |
| **GD8** | Handoff + tracker + commit | `handoffs/Dxx.md`, `docs/review/discovery-v0.9/progress.json`, single commit named `Dxx: ...` |

A card may be marked `done` only when every gate marked for it in `progress.json` is `pass` and `commitSha` is set (same rule as mockup-B tracker). `skipped` never counts.

---

## 4. Progress protocol (same pattern as mockup-B)

1. Fresh session reads `AGENTS.md`, this plan, `docs/review/discovery-v0.9/README.md`, `progress.json`, and `OWNER-DECISIONS.md`.
2. Run `node scripts/next.mjs` only to confirm MVP state — **do not execute the MVP card**; this workstream is separate.
3. Pick the first `ready` card (dependencies done, GD0 satisfied). Mark it `in-progress`, write `handoffs/Dxx.md` from `tasks/HANDOFF.md`, record starting SHA.
4. Implement the smallest diff, add the new **E2E scenarios first** (real host/API + disposable PG + fake transports, plus Playwright where a screen changes), run them red→green, then run the gates, then commit implementation + tests + handoff + tracker together with the card’s commit message.
5. If blocked: mark `blocked-owner`/`blocked-prereq`/`blocked-external` in tracker with the exact question, record in handoff, do not commit source changes, stop. Ask one focused question.
6. Never start a second card in the same session.

---

## 5. Stop conditions (report instead of guessing)

- A needed value is open in `OWNER-DECISIONS.md` (deadline, ceilings, credit formula, criteria weights, reversal semantics, summary fields, priorities).
- A change would alter an existing owner-approved behavior (C-01…C-12) without a recorded new decision.
- An E2E scenario cannot run because PostgreSQL/Playwright/Chromium/OCR tools are unavailable; do not downgrade the gate to unit tests — record the blocker and keep the card open.
- A test would need real Kimia, real Telegram, real customer data, real OCR samples without authorization, or production writes.
- Existing local changes (especially staged UX-B3 files) conflict with the card’s edits.
- Graphify regeneration/check fails or source/tests are not staged as intended.
- A schema change cannot be made forward-compatible or reconciled.

---

## 6. Owner decision checklist (copy into session only after `OWNER-DECISIONS.md` is filled)

Minimum answers needed to unblock the largest share of work (as of planning): **C-01, C-02, C-03/OI-01, C-05/OI-22, C-06/OI-12, C-07, C-09/OI-10, OI-04, OI-05, OI-06, OI-08, OI-09, OI-13, OI-15, OI-16, OI-25, OI-26**. Answered 2026-12-23: C-01…C-04, C-05/OI-13, OI-16, OI-22 (governance; formula/weights/minimum sample pending). Still open: C-06/OI-12, C-07, C-09/OI-10, OI-02, OI-04, OI-05, OI-06, OI-08, OI-09, OI-15, OI-23, OI-24, OI-25, OI-26, OI-27; OI-14 balance data-source/reconciliation explicitly open.

---

## Appendix A — Traceability (discovery → card)

| Discovery | Card |
|---|---|
| Ch 6, BR-02/03/04/01, OI-15, OI-25 | D01 (+ D10 for Ganjineh trade ID source) |
| Ch 7, BR-05/06/07, OI-02/OI-16 | D08 (netting), account-intro parts already implemented |
| Ch 8, BR-08/09/10, OI-26 | D02 (invariants of BR-09 already implemented) |
| Ch 9, BR-11/12, OI-01/OI-04 | D03, D04 |
| Ch 10, BR-13/14/15/16, OI-26 | D05 (BR-14 gap), D06 (collection), D13 (auto-accept deferred); BR-13/15 implemented |
| Ch 11, BR-17/18/19/20, OI-05/OI-06/OI-08 | D06, D07; BR-19 implemented |
| Ch 12, BR-22, OI-13/OI-22 | D08 (+ D10 merge) |
| Ch 13, Ch 4, BR-21, OI-09/OI-10/OI-12 | D09 (+ D10 users) |
| Ch 14, BR-23, OI-21 | D11 (ready), D08 for credit section |
| Ch 15, OI-14/OI-17/OI-18/OI-19 | D01/D06/D10, P01 real Kimia; outage mapping D12 |
| Ch 16 BR-01…BR-24 | See gap-analysis §5 matrix |
| Ch 17, C-11 | D14 deferred |
| Ch 18, C-07 | D12 + D00 |
| Ch 19, OI-23 | D10 |
| Ch 20 OI-01…OI-27 | D00 + card rows in §2 |

## Appendix B — Files this plan expects to see (current baseline)

`server/Allocations.cs`, `ReceiveRequests.cs`, `ReviewQueue.cs`, `PaymentMatching.cs`, `PaymentPosting.cs`, `PaymentSplits.cs`, `SettlementDay.cs`, `TimingCases.cs`, `ManagerPolicies.cs`, `ManagerCommands.cs`, `ManagerDashboard.cs`, `CustomerApp.cs`, `Customers.cs`, `CustomerGroups.cs`, `CustomerRepresentatives.cs`, `PartnerDossier.cs`, `DossierExport.cs`, `SettlementSummary.cs`, `InstructionDispatch.cs`, `FakeKimia.cs`, `Kimia.cs`, `RuntimeStore.cs`, `TransactionalStore.cs`, `Recovery.cs`, `Pilot.cs`, `Program.cs`; `web/src/main.jsx`, `Customers.jsx`, `CustomerApp.jsx`, `ManagerDashboard.jsx`, `PartnerDossier.jsx`, `style.css`; tests under `tests/GoldSettle.Tests/` and `tests/ui-*.cjs`.
