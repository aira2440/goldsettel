# Settlement Discovery v0.9 (FA) — Gap Analysis against GoldSettle

- **Date:** 2026-12-22
- **Input documents reviewed:** `C:\Users\Zamaneh\Downloads\Settlement_Discovery_v0.9_FA.docx` (authoritative text, 20 chapters, 24 business rules BR-01…BR-24, 27 open items OI-01…OI-27) and `Settlement_Discovery_v0.9_FA.pdf` (same document, 35 pages, created 2026-12-22 15:54 +03:30).
- **Implementation baseline:** `main` at `b9fe3c1ec666d2d6c2ed29d18d02b3b7279fc9ca` (server schema v13, React panel + customer app, mock Kimia, Telegram worker).
- **Plan baseline:** `progress.json` 31/32 MVP cards done, S26 todo; P01 blocked post-MVP; UX-B redesign tracker at UX-B4 next (UX-B3 assets staged, uncommitted); fix Batches B/C open in backlog.
- **Status of the discovery document itself:** draft **v0.9 — “پیش‌نویس برای بررسی و اعلام نظر کارفرما”**. Its own legend distinguishes:
  - **مبنای شناخت** — decision agreed in discovery sessions (implementable direction),
  - **پیشنهاد** — proposal, still needs owner approval,
  - **استعلام / OI-xx** — open question answered in chapter 20.
  Nothing in this draft overrides an owner-approved decision recorded in `tasks/00-START.md`, `AGENTS.md` or task cards. Where they collide, this analysis records a conflict (C-xx) instead of changing behavior.

---

## 1. Executive summary

1. **The implemented mock-MVP is solid for the payments workflow it was built for.** Telegram intake, group/identity binding, account-introduction requests with bank-account versions, bilateral allocation/reservation with race-safe capacities, instruction dispatch/cancellation, the Tehran 18:00 boundary and cross-day cases, receipt OCR/matching/duplicate control, split overpayment approval, non-payment reporting, opaque two-document Kimia mock, allowlisted creditor summary, customer dossier/export, dashboard, customer app and recovery are implemented and were functionally accepted in S25 (25/25 AC, 291 tests, UI scripts).
2. **Discovery v0.9 describes a wider operating model than the 32-card MVP.** The largest uncovered areas are:
   - **Trade & obligation domain** (external trade registration, direction from the company’s side, inside/outside classification, moznea-based weight calculation, Ganjineh trade-ID dedupe, registrant ≠ approver, auto-posting approved trades to Kimia, post-approval edit/cancel). The server currently has `ReceiveRequest` (creditor account introduction) and `Order` (payment instruction) but **no Trade or Obligation entity**; no `مظنه`, `وزن`, `گرم`, `750` or coefficient `4.331802` code exists.
   - **Allocation policy sophistication:** manager-selected criteria + ordering, versioned settings, editable preview, bipartite multi-account coverage (the A/B example), re-run on free balances (currently: per-request greedy largest-capacity first with `priority`/`fewest_instructions` reasons).
   - **End-of-day carry-over and reallocation:** selecting rows/partial obligations to move to the next working day, next-day allocation run, deficit/surplus from company accounts, configurable deadline (18/19/20), reallocation of unpaid remainder with in-flight-payment checks (currently: close + reminders + timing cases + full cancellation only; fixed 18:00).
   - **Receipt-to-multiple-obligations settlement** (BR-14): currently one receipt maps to exactly one `Order`; overage becomes an approved ordinary + surplus split, not multiple obligation shares.
   - **Collection, general reversal and surplus disposition:** current collection status is only `unknown` / `reported_unpaid` / `corrected`; non-payment works only for PAYA/SATNA via an operator report and is implemented as a Kimia corrective pair that nets the original posting to zero (re-opening the same order’s outstanding), which conflicts with BR-18’s “new current debt with reference to the prior operation”.
   - **Credit, netting, creditworthiness:** no credit ceiling/consumption, no netting (تهاتر), no creditworthiness score. The code deliberately returns unknown/unavailable for credit (`Allocations.cs:107`, dashboard `creditIrr = null`) per the owner’s “no invented credit formula or score” decision.
   - **Authority matrix, roles ceilings and queue long-stop:** roles are `Owner/Operator/Accountant/Manager/Support` plus independent Telegram sensitive approval; there are no amount ceilings per operation/role, no supervisor tier, and long-stop warning thresholds are open (OI-09/OI-10/OI-12).
   - **Ganjineh integration** (employees as Ganjineh users, Ganjineh working calendar, customer membership/identity merge): current staff identity is local `settings.staff`, the calendar is Asia/Tehran with fixed 18:00 and `holidayRules = "operator_review"`; S04 marks app-identity/Ganjineh integration unverified.
   - **Manager daily private Telegram report** and the full five-section dashboard (credit & behavior, collection): the panel dashboard and drill-down exist, but there is no scheduled end-of-day private report to the manager and no credit/collection sections.
3. **12 direct conflicts with owner-approved decisions must be resolved by the owner before coding** (section 6). The most consequential: summary message content (allowlist vs cumulative/remaining), reversal semantics (Kimia corrective pair vs new debt), fixed 18:00 vs configurable deadline, credit score, manager text/voice commands, Ganjineh users/calendar vs local config, WhatsApp removal, and load targets.
4. **Recommended disposition:** keep the 32-card MVP tracker untouched (`progress.json`, S26 remains next). Track discovery work in a separate decision-gated workstream **D01…D12** under `docs/review/2026-12-22-discovery-v0.9-sonnet-replan.md` and `docs/review/discovery-v0.9/progress.json`. Start with **D00 — Owner decision sheet** (`docs/review/discovery-v0.9/OWNER-DECISIONS.md`). Only **D11** (manager daily report + dashboard metrics from existing data) is immediately implementable without new policy; the rest are `blocked-owner`, `blocked-prereq` or `blocked-external` until the relevant OI/conflict is answered.

---

## 2. Sources and method

| Source | Used for |
|---|---|
| `Settlement_Discovery_v0.9_FA.docx` (extracted, 781 paragraphs/tables, ~52k chars) | Requirements, BR-01…BR-24, OI-01…OI-27, proposals vs agreed bases |
| `server/*.cs` (all source files, schema v13) | Actual implemented behavior and invariants |
| `web/src/*.jsx`, `web/src/style.css` | Panel/customer-app surfaces and existing UI contracts |
| `tests/GoldSettle.Tests/*.cs`, `tests/ui-*.cjs` | Evidence of what is actually verified |
| `progress.json`, `tasks/S01…S26.md`, `tasks/P01-Kimia-Sandbox.md`, `tasks/00-START.md`, `tasks/Acceptance.csv`, `tasks/Backlog.csv` | Current MVP plan, owner-approved decisions, acceptance matrix |
| `handoffs/S25.md`, `handoffs/S25-functional.json`, `handoffs/S17-CM.md`, `docs/telegram-settlement-mvp.md`, `docs/capabilities.md`, `docs/corrective-review.md`, `docs/customer-onboarding.md` | Verified completed work and external blockers |
| `docs/review/2026-12-22-mockup-b-redesign-e2e-sonnet-plan.md`, `docs/review/mockup-b/progress.json`, `handoffs/UX-B1/B2/B3.md` | Current parallel plan (redesign) and its real state |
| `docs/review/2026-12-21-code-review-fix-plan.md`, `docs/review/2026-12-21-sonnet-implementation-spec.md` | Open review findings / fix batches |

**Not done in this review:** no application code changed, no build/test re-run (this is a planning review). No policy was invented for any OI.

---

## 3. Implementation snapshot (what actually exists)

| Area | Implemented behavior | Primary evidence |
|---|---|---|
| Telegram intake / identity | Receive-update worker, group binding, sender allow-list, manual intake, durable originals, message analysis proposals | `Telegram.cs`, `Pilot.cs`, `MessageProposal.cs`, S02/S07/S08 tests |
| Customer registry | Kimia-code keyed profiles, groups/bindings, representatives (membership-based), history, dossier export, sensitive views with audit | `Customers.cs`, `CustomerGroups.cs`, `CustomerRepresentatives.cs`, `CustomerHistory.cs`, `PartnerDossier.cs`, `DossierExport.cs`, S17-CM tests |
| Account introduction (ReceiveRequest) | Versioned `BankAccountVersion` (IBAN mod-97, card Luhn, legacy), actual owner + sources, bank-evidence approval by a different actor, increase/destination change/freeze, per-field source, explicit unit | `ReceiveRequests.cs`, S12 tests |
| Allocation & reservation | Bilateral holds, request capacity (approved total − used), payer capacity (Kimia cash snapshot − open non-reflected holds), stale-snapshot/version checks, idempotent replay, PostgreSQL race test, split/count/floor/method limits, manager priority/exclusive policies | `Allocations.cs`, `ManagerPolicies.cs`, S14/S13 tests |
| Instruction dispatch | One logical outbox per instruction, sending/confirmed/failed/unknown states, destination-change freeze, cancellation with no-payment-in-flight confirmation, cutoff/policy recheck | `InstructionDispatch.cs`, S15 tests |
| Settlement day & timing | Tehran clock, **fixed 18:00 cutoff**, BoundaryPending/AfterCutoff/LateSubmission/UnknownTime/PostCloseExtra classification, separate extra ledger, reminder & explicit automatic close days, idempotent close, timing-case queue with claim/decide/finalize | `SettlementDay.cs`, `TimingCases.cs`, S16/S16A tests |
| Receipts | Original attachment + digests, raster/crop/OCR fields (amount, fee, unit, bank, date, time, method, status, tracking/reference/transaction/request, depositor, account owner, destination, instruction, form/template), uncertainty flags, per-field manual correction history, multi-page/multi-slip regions, per-slip substitute reference approval | `ReceiptReader.cs`, `ReceiptRaster.cs`, `ReceiptTools.cs`, `ReviewQueue.cs`, S09/S10/S11 tests |
| Matching & posting | Explicit bank/method/form/version tracking rules, missing depositor confirmation, duplicate/possible-duplicate (tracking + bank transaction + image similarity), ambiguous instruction stop, over-share → split, PAYA/SATNA pending accepted, stale/recheck invalidation, two-reference opaque Kimia pair, lookup-before-retry, partial-pair recovery, non-payment report + correction job | `PaymentMatching.cs`, `PaymentPosting.cs`, `PaymentSplits.cs`, `FakeKimia.cs`, `Kimia.cs`, S17/S17-FIX/S17A/S18/S18B/S23 tests |
| Creditor summary | Six-field allowlist only: instruction ID, amount+unit, bank time, status, bank, full validated tracking; recipient/binding recheck; no original media | `SettlementSummary.cs`, S19 tests |
| Customer app | Simulated app channel/identities, requests, uploads/actions, balance/assistant, sharing claims/summaries with Telegram routes | `CustomerApp.cs`, S20 tests |
| Dashboard & manager commands | Role/period scoped dashboard (turnover net of corrections, completion, outstanding, exposure, exceptions, incomplete pairs, delivery, operator quality, delays), drill-down metrics; versioned policies (stop allocation/posting, exclusive payer, priority, restrictions, extension, emergency stop/resume) with preview + independent approval; strict text command preview + voice transcript evidence | `ManagerDashboard.cs`, `ManagerPolicies.cs`, `ManagerCommands.cs`, S13/S22 tests |
| Recovery/deployment | PostgreSQL lease/store v13, staging import, backup/restore, recovery hold, emergency stop, deployment docs | `RuntimeStore.cs`, `TransactionalStore.cs`, `Recovery.cs`, S24 tests |

**Plan state at baseline:**

- `progress.json`: 32 MVP cards — 31 `done`, **S26 `todo`** (selector prints `31/32 completed; todo tasks/S26.md`). P01 is separate and blocked.
- UX-B redesign: UX-B1 (`d40b9dc`) and UX-B2 (`429ef2c`) committed; **UX-B3 changes are staged but uncommitted** (`web/src/style.css`, `handoffs/UX-B3.md`, `docs/review/mockup-b/progress.json` with `commitSha: null`). The tracker rule requires a commit before `done`; this must be committed (or reset) before UX-B4. Preserved untouched by this review.
- Code-review fix batches: Batch A (F-01, F-02) done (`S25-FIX`); **Batch B (F-03, F-04)** and **Batch C (F-05, F-06, F-07, F-09)** remain open in `docs/review/2026-12-21-code-review-fix-plan.md`; F-08 backlog.

---

## 4. Chapter coverage matrix (discovery → implementation → gap)

Legend: **Implemented** = present and tested; **Partial** = subset exists; **Missing** = absent; **Conflict** = contradicts an owner-approved decision/behavior; **Open** = draft proposal/OI, policy not approved.

| Ch | Topic | Status | What exists / what is missing | Proposed D-card |
|---|---|---|---|---|
| 1–2 | Goals, current business, chain, core rule (“no financial effect from sending account info/receipt image”) | Implemented | Intake/interpretation/posting separation; no effect from message alone; explicit approval and evidence gates | — |
| 3 | Product scope & out-of-scope (no auto trade detection/voice/text smart commands, no auto money transfer, WhatsApp removed) | Partial / Conflict | No auto trade detection or money transfer; but voice transcript endpoint and strict text command preview exist (C-04), and `docs/capabilities.md` still evaluates WhatsApp (C-07); settlement/OCR are coupled to gold/TEHRAN constants | D12, D11 |
| 4 | Actors/roles; employees are Ganjineh users; no separate identity; authority matrix (expert/supervisor/manager ceilings) proposed; two-person control; shared queue | Partial / Open | Roles `Owner/Operator/Accountant/Manager/Support` + independent Telegram approval for sensitive panel actions; no amount ceilings/supervisor tier (OI-10); staff identity is local `settings.staff`, not Ganjineh (C-06); representatives model exists with owner decisions | D09, D10 |
| 5 | Core entities: customer, membership, trade, obligation, destination account, instruction, reserve, receipt/payment, collection, discrepancy/overpayment, financial document | Partial | Customer, destination account/version, instruction (`Order`), reserve (`AllocationShare`), receipt/payment claim, posting pair, discrepancy/split exist; **Trade and Obligation entities do not**; collection is not a full state | D01, D05, D06 |
| 6 | Trade registration & approval: explicit registration, direction, inside/outside, moznea example & weight formula, Ganjineh ID dedupe, re-announcement handling, staff approval by non-registrant, auto-post to Kimia, edit/reject pre-approval, cancel post-approval (OI-15) | **Missing** | No trade domain, no direction/type, no moznea/weight/gram math, no Ganjineh trade-ID dedupe, no trade approval flow or auto-posting. Analyses only produce message proposals for account/receipt intents | D01 (blocked OI-25/OI-15) |
| 7 | Account introduction: multiple/third-party accounts, independent request per introduction, reuse of same IBAN doesn’t reopen, explicit unit/text/owner, format check ≠ ownership, no unilateral cancel, netting exclusion & controls (OI-02/OI-16) | Partial | Versioned request + account owner/source + bank-evidence approval; same IBAN next day = new request (tested); freeze/change only by staff; no default-amount rule (amount required); **netting (تهاتر) absent**; no explicit “introduced amount excluded from netting” because no netting model | D08 (netting), D01 |
| 8 | Shared allocation engine: four channel routes, two capacities, atomic reserve+instruction, delivery uncertainty keeps hold, manager criteria selection/order, proposal/preview/edit/confirm, versioned settings & rationale, bipartite coverage example (A/B), re-run on free balances | Partial | Shared engine works per approved request; capacities, atomicity, idempotency, uncertainty hold, existing priority/exclusive policies and policy versioning exist. Missing: criteria catalogue/order, editable preview, multi-request bipartite coverage, versioned allocation settings, free-balance re-run across requests | D02 |
| 9 | End-of-day: manager selects obligation rows/partial amounts to transfer to next day, active allocations protected, next-day algorithm run, deficit/surplus via company accounts, configurable deadline (18/19/20), Ganjineh calendar, separate deposit/send/receive/review/close timestamps, late/in-flight handling, reallocation risk & BR-12 | Partial / Missing | Day close, explicit automatic close days, reminder, timing classifications and cross-day queue exist; **no partial transfer of obligations to next day, no next-day scheduled plan, no deficit/surplus company-account actions, no reallocation of remaining instruction to a second debtor, no configurable cutoff (fixed 18:00), no Ganjineh calendar** (holiday = operator review); timestamps exist for bank/sent/received/closed but not deposit-vs-send separation policy | D03, D04 (blocked OI-01/OI-04) |
| 10 | Receipt OCR & matching: original & evidence, fields incl. explicit unit, fee separate, source/destination accounts, bank ids labeled, field location/readability/ambiguity/correction history, multi-page linked, no guessing, auto-accept policy (start manual), matching to compatible instruction + one direct customer, duplicate control, three independent states, one receipt → multiple obligations of same customer, no split across customers | Partial | Strong coverage: original digests, per-field evidence/bounds/uncertainty, correction history, multi-page/slips, fee/unit, tracking/reference/transaction rules, duplicate + visual similarity, ambiguous instruction stop, manual confirmation for missing depositor, PAYA/SATNA pending acceptance, collection reported-unpaid/corrected. **Missing: one receipt applied to multiple obligations (BR-14); positive collection confirmation; auto-accept policy (manual only, which matches the proposed start)** | D05, D06, D14 (deferred auto-accept) |
| 11 | Discrepancies & exceptions: partial payment, overpayment stops whole case until decision (excess not auto-deducted), wrong destination, unreferenced deposit, suspicious receipt, late/post-reallocation receipt; non-collection reversal as new current debt; independent creditor messages with amount/cumulative/remaining; no debtor identity; masking policy (OI-08) | Partial / Conflict | Partial payments across receipts work; overage split with approval and `SurplusCase` record exists; wrong destination/unmatched stays in review; late/post-close held. **Missing: surplus disposition workflow (assign to other obligation, transfer, return, final doc); general reversal for any accepted receipt; collection confirmation**; non-payment correction nets the original to zero rather than creating BR-18 new debt (C-02); summary has no cumulative/remaining (C-01) | D06, D07 (blocked OI-05/OI-06/OI-08) |
| 12 | Customer dossier & credit: Kimia code + unified identity, bazaar customer without app, merge on Ganjineh membership, credit = max debt, separate/shared model, consumption/history/score (OI-13/OI-22) | Partial / Open | Customer registry, dossier sections, groups, representatives, history, export exist; customer can be bazaar without app account. **Missing: Ganjineh membership identity & merge, credit ceiling/consumption/behavior section, creditworthiness score** (currently explicit unknown, no invented score) | D08, D10 |
| 13 | Shared staff queue: claim/lock one reviewer, “under review by”, return/release with permission, filters, actions, before/after audit, long-stop warning & escalation (OI-09) | Implemented / Open | Claim lease with expiry, transfer, return to queue, evidence request, escalation, follow-up, full audit history, filters by group/bank/amount/day/cause/owner; no configurable long-stop warning threshold (OI-09) | D09 |
| 14 | Manager dashboard & reports: 5 sections, panel-only structured commands in v1, daily report auto to manager private Telegram + panel, drill-down to detail, period metrics (turnover, delays, on-time, partial, overdue, duplicate, discrepancy, overpayment, credit usage, non-collection), creditworthiness model | Partial / Open | Dashboard covers turnover net of corrections, completion, outstanding, exposure, delays, partial, exceptions, incomplete pairs, delivery, operator quality, policies/limits with drill-down; manager policies/commands with preview + independent approval. **Missing: daily private manager Telegram report; credit & behavior section; explicit metrics for duplicate receipts, overpayment/surplus, overdue debt, collection, credit usage**; score not implemented (OI-22) | D11 (ready), D06/D08 |
| 15 | Kimia/Ganjineh/Telegram integration: Kimia document/balance reference (OI-14), auto-post approved external trade, two-document effect, error/partial/manual-change handling, direct company-account docs (OI-17), outage behavior (OI-19), users/calendar from Ganjineh, productization separation | Partial / Conflict | Mock Kimia opaque pair, lookup-before-retry, partial-pair recovery, correction, readback verification, conflict/review; outage/recovery/emergency stop handled in S24/S13; Telegram outage queues. Missing: trade auto-posting, change detection for manual Kimia operations (partial via S23 contract/mock), Ganjineh users/calendar, productization boundaries; outage table only partially mapped | D01, D10, D12, P01 |
| 16 | Business rules BR-01…BR-24 | See §5 | — | — |
| 17 | Non-functional, security, audit: capacity targets (1000 groups, 5000 receipts/day, 20 parallel, <10s/<60s, 80% auto, zero critical errors), confidentiality/audit, retention & external AI permission (OI-24) | Open / Deferred | Security controls, audit, append-only history, access scoping, AI-as-evidence-only implemented. Targets are explicitly “پیشنهاد نیازمند اعتبارسنجی” and owner waived S25 load/stress/performance; **deferred & unverified**. Retention and external model upload permission undefined (OI-24) | Deferred / D00 |
| 18 | v1 scope vs future: full v1 list; future independent user/calendar/customer/credit modules, other finance systems/Bale, later smart commands, WhatsApp removed, auto transfer/call listening/auto trade detection out | Partial / Conflict | Out-of-scope behaviors absent; productization separation not present; WhatsApp still in external capability matrix (C-07); voice/text command scope mismatch (C-04) | D12, D00 |
| 19 | Assumptions/dependencies & implementation strategy: Kimia docs/test env, Ganjineh access, Telegram test, OCRBot validation, onboarding migration of base data/groups/credits/balances/open obligations (OI-23), staff structure, outage/emergency plan | Open / Blocked | Kimia real sandbox = P01 blocked; Ganjineh/app identity = S04 BLOCKED; OCR field data unavailable (S25 note); legacy migration (S05) is JSON/Postgres legacy only, no Ganjineh/Kimia master-data migration | D10, D00, P01 |
| 20 | 27 open items OI-01…OI-27 | See §7 | Decision sheet created | D00 |

---

## 5. Business rules matrix (BR-01…BR-24)

Legend: ✅ Implemented · ◐ Partial · ✗ Missing · ⚠ Conflict with owner-approved decision · ⏳ Open item / proposal only · 🚫 Blocked external.

| BR | Requirement (summary) | Status | Evidence / gap |
|---|---|---|---|
| BR-01 | Unique customer identity; Ganjineh membership, trade type and channel are independent | ◐ | `CustomerProfile` keyed by Kimia code; groups/bindings separate; no Ganjineh membership identity/merge (D10); no trade type yet (D01) |
| BR-02 | Only explicit trade announcement is valid; authorized staff validates type/direction; registrant cannot approve own trade | ✗ | No Trade entity/flow; message analysis is for account/receipt intents; D01 |
| BR-03 | External trade posted to Kimia after approval; Ganjineh trade ID kept; duplicate registration forbidden | ✗ | No trade posting/dedupe; D01 |
| BR-04 | Moznea trade stored with explicit amount/unit; 750-gold weight to 2 decimals; gram price | ✗ | No moznea/weight code; D01 (OI-25 rounding) |
| BR-05 | Third-party and multiple accounts allowed; introducer ≠ owner; no unilateral customer cancel | ✅ | `ReceiveRequests.cs` Account(ActualOwner, sources), bank-evidence approval, freeze/destination change; S12 tests (`Reusing an IBAN next day creates a new request`) |
| BR-06 | Introduced amount leaves netting; introduction does not reduce debt | ◐ | Request total is held out of further allocation, but no netting model exists (D08) |
| BR-07 | Netting of free portion by agreement and authorized decision; Ganjineh credit rules independent | ✗/⏳ | No netting; OI-16 |
| BR-08 | Shared allocation engine across group/app routes; channel creates no second obligation/balance | ✅/◐ | Shared orders; `S20RoutesShareClaimsPaymentAndSummary` (4 routes); channel is not a balance source; obligation model still needed for D01 |
| BR-09 | Reserve + posted never exceed free capacity on both sides; no double subtraction | ✅ | `Allocations.cs` `RequestCapacity`/`PayerCapacity`/`Quote`; S14 page-7 test, PG race, S17-FIX tests |
| BR-10 | Manager selects criteria and order; preview/edit/confirm; versioned run rationale | ◐ | Manager policies (priority/exclusive/stop/limit/extension) versioned + independent approval; allocation proposal is greedy `OrderByDescending(Capacity)` with reason `manager_priority`/`fewest_instructions`; no criteria selection/order, no preview edit, no per-run settings snapshot beyond policy version (D02) |
| BR-11 | Next-day transfer at obligation/partial level; active allocation not moved without disposition | ✗ | Close day only; no carry-over selection; D03 |
| BR-12 | Deadline expiry does not auto-cancel/release; reallocation with in-flight review | ◐ | Deadline does not release holds (`CanDispatchInstruction`, timing guards, `S15DoesNotSendIfTheDurableAttemptCrossesTheCutoff`); reallocation of unpaid remainder absent; only full cancellation with explicit no-payment confirmation; D04 |
| BR-13 | Original receipt preserved; unknown field not guessed; unreadable → queue | ✅ | Evidence digests, field observations/uncertainty, no-zero-fill; AC14/S17 tests |
| BR-14 | Receipt belongs to one direct customer but may settle multiple obligations of that customer with independent shares | ✗/⚠ | One `PaymentClaim` ↔ one `OrderId`; amount over order remaining → `OverShare` split (ordinary+extra), not multi-obligation application; no cross-customer split (good); D05 |
| BR-15 | Tracking is primary duplicate criterion; probable duplicate reviewed; no duplicate financial effect | ✅ | `PaymentMatching.cs` composite/exact/bank-transaction/visual-similarity; `duplicate_payment` / `possible_duplicate`; S17 tests |
| BR-16 | Readability, acceptance/posting, collection independent; PAYA/SATNA accepted; posting-time policy | ◐/⚠ | Bank status + `CollectionStatus` unknown/reported_unpaid/corrected; no positive collection confirmation; pending PAYA/SATNA counted as paid per owner decision while discovery says OI-05 (C-08); D06 |
| BR-17 | Partial payment applies actual accepted amount; overpayment/wrong destination not auto-settled | ◐ | Partial receipts across instructions work (`S17FixPartialPayments...`); overage split approval records `SurplusCase` but no disposition workflow; wrong destination held in review; D06 |
| BR-18 | Proof of non-collection + reversal document creates new current debt referencing previous operation; historical obligation not reopened/deleted | ⚠ | `NonPaymentReport` → `QueueCorrection` → Kimia `Correct` pair; dashboard sets corrected net to 0, so the same order becomes outstanding again; works only for PAYA/SATNA operator report; no generic reversal; C-02/D06 |
| BR-19 | Customer-to-customer payment needs two linked documents; verify both before success | ✅ | `Submit`/`Lookup`/`LookupReference`, both opaque refs verified; S18/S23 tests |
| BR-20 | Receipts sent separately with amount, cumulative, remaining; authorized recipient only; no debtor identity leaked | ⚠/◐ | Recipient/binding recheck and no original/identity; but message is the 6-field allowlist without cumulative/remaining (C-01); each payment produces its own summary; masking policy OI-08 open |
| BR-21 | Shared queue; one reviewer at a time; return/release; long-stop warning | ✅/⏳ | `ReviewQueue.cs` lease/claim/transfer/return/escalate/follow-up + audit; warning threshold/role open (OI-09) |
| BR-22 | Manager sets credit; consumption model pending; score never auto-changes credit | ⏳ | Credit absent (`creditIrr = null`, `Allocations.cs:107`); owner decision “no invented credit formula or score”; OI-13/OI-22 (D08) |
| BR-23 | Users/calendar from Ganjineh; v1 management commands panel-only; reports in panel and private Telegram | ⚠/◐ | Local `settings.staff`, fixed Tehran clock, no Ganjineh calendar (C-06); dashboard exists, **no manager private daily report**; strict text preview + voice transcript exist (C-04); D10/D11 |
| BR-24 | Financial/audit records never deleted/rewritten; corrections authorized with prior reference | ✅ | Append-only `Activity`, `ReviewAudit`, `History`, immutable reports/journals, correction pair with original key; recovery tests |

**Tally:** ✅ 7 (BR-05, 09, 13, 15, 19, 24 + shared part of BR-08) · ◐ 6 · ✗ 4 · ⚠ 4 · ⏳ 3.

---

## 6. Conflicts requiring owner resolution (C-01…C-12)

| # | Conflict | Owner-approved / implemented now | Discovery v0.9 says | Recommendation / default until answered |
|---|---|---|---|---|
| **C-01** | Creditor summary content | `tasks/00-START.md` + S19 owner decision: **allowlist ONLY** (instruction ID, amount+unit, bank transaction time, accurate status, bank, full validated tracking) | Ch 11 (BR-20): independent message with **amount, cumulative received, remaining** | Keep current allowlist; if the owner approves cumulative/remaining, it is a new explicit policy change (D07). Do not change silently. |
| **C-02** | Non-collection reversal semantics | S18B owner decision + S22 AC18: operator non-payment triggers automatic Kimia **correction pair**; S22 dashboard nets original to 0 (same order outstanding again); PAYA/SATNA only | Ch 11 (BR-18): after proof of non-collection + reversal document, amount applies as **new current debt** referencing prior operation; historical obligation is not reopened/deleted; applies to any accepted receipt (“even months later”) | Current behavior preserved. Owner must decide whether to migrate to new-debt semantics and generalize beyond PAYA/SATNA (D06). |
| **C-03** | Payment deadline | Fixed **18:00 Tehran** cutoff (AGENTS/00-START, S16 acceptance) | Ch 9 (OI-01): 18/19/20 are examples; deadline, account-introduction deadline and reminders are configurable | Keep fixed 18:00 until OI-01 is answered (D03). |
| **C-04** | Manager text/voice commands | S22 implements strict structured text command preview → existing policy preview/approval, plus voice transcription as **evidence only** (no policy creation) | Ch 3/14/18: v1 financial commands are **only structured settings in the panel**; intelligent text/voice commands are later; voice command out of v1 | Clarify whether the strict text template + transcript-evidence endpoint counts as compliant or should be disabled in v1 (D00/D11). No autonomous AI command exists today. |
| **C-05** | Credit score | Owner decision (AGENTS / S22 AC21): **no invented credit formula or score**; undefined credit stays unknown | Ch 14/18/20: “creditworthiness/risk score model selected, formula and weights approved and usable as optional allocation criterion” (OI-22 formula still open) | Keep unknown/not implemented until the owner approves an explicit formula (D08). |
| **C-06** | Ganjineh users, roles, calendar | Staff = local `settings.staff` (telegramId/role/tokenSha); calendar = Asia/Tehran clock + explicit `AutomaticCloseDays`; `holidayRules = "operator_review"`; S04 app-identity/Ganjineh access **BLOCKED** | Ch 4/15 (BR-23): six staff are existing Ganjineh users; no separate identity; settlement permissions attach to Ganjineh users; working calendar comes from Ganjineh; independent calendar only for future standalone product | Preserve local config; plan Ganjineh adapter behind interface once an authorized API/sandbox exists (D10, blocked external). |
| **C-07** | WhatsApp | `docs/capabilities.md` and S04 evaluate WhatsApp as an external connection (BLOCKED); MVP doc says WhatsApp outside delivery | Ch 18: WhatsApp is **removed** — do not list even as planned future capability | Owner to confirm removal; then update `docs/capabilities.md`/scope register (D00/D12). No code depends on WhatsApp today. |
| **C-08** | Financial effect of pending PAYA/SATNA | Owner decision: pending PAYA/SATNA count as paid if all other controls pass; bank collection is independent | Ch 10/20 (OI-05/BR-16): accepted as business document, but “exact time of financial effect for PAYA/SATNA needs owner confirmation” | Discovery draft lags the recorded owner decision. Keep current behavior; record in OWNER-DECISIONS as already answered. |
| **C-09** | Role tiers & ceilings | Roles `Owner/Operator/Accountant/Manager/Support` + independent Telegram approval; assignable roles **Operator/Accountant only** (owner 2026-12-21) | Ch 4 proposes **کارشناس/سرپرست/مدیر** with amount ceilings (e.g. trade 5/20B, receipt 2/10B) and two-person control; table explicitly “sample for negotiation, not approved” (OI-10) | Keep current roles until owner answers OI-10/OI-12 (D09). |
| **C-10** | Customer group/member control | Owner 2026-12-21: member leave = flag + operator notification only, no auto-revoke; bot admin not required; assignable roles Operator/Accountant | Ch 4/OI-11 proposal: only the owner controls adding authorized members; added members can register/comment with permissions set by owner | Current behavior retained; discovery proposal remains open OI-11 (D10). |
| **C-11** | Capacity/performance targets | Owner waived S25 load/stress/throughput/peak/performance benchmarks — deferred and unverified | Ch 17: proposed targets 1,000 groups, 5,000 receipts/day, ≥20 parallel, <10s/<60s initial decision, ≥80% auto-post, zero critical errors; document itself labels them “needs validation” | Keep deferred/unverified; do not convert to acceptance without a new owner decision (D00). |
| **C-12** | Data migration scope | S05 migrates legacy JSON/Postgres pilot data; no Ganjineh/Kimia master-data migration | Ch 19/OI-23: migrate base data, groups, credit, current balances and open obligations before go-live; owner decision open | Plan adapter/migration only after OI-23 and Ganjineh/Kimia access (D10/D00). |

---

## 7. Open items OI-01…OI-27 — disposition

| OI | Topic | Current implementation | Related card / status |
|---|---|---|---|
| OI-01 | Day-end time, next-day deadline, introduction deadline, reminders, who extends | Fixed 18:00; reminder/close-days from settings; extension = manager `Extension` policy per request | D03 — blocked-owner |
| OI-02 | Account introduction without declared amount | Amount is mandatory (`Irr` required); no default calculation | D01/D03 — blocked-owner |
| OI-03 | Third-party receipt attribution evidence | Reply/instruction ID/app order/account/amount/date tracking; multiple/ambiguous → review; destination & owner checks | Implemented (review if no match); no change until owner adds evidence rules |
| OI-04 | Reallocation authority & in-flight payments | Only full cancellation after explicit no-payment-in-flight confirmation + notice sent; no partial remainder reallocation | D04 — blocked-owner |
| OI-05 | Collection confirmation & PAYA/SATNA effect time | Pending PAYA/SATNA counted as paid per owner decision; collection unknown/reported_unpaid/corrected; no positive collection | D06 — blocked-owner (C-08) |
| OI-06 | Overpayment disposition & separate approval | Split proposal + approval required; `SurplusCase` recorded; no disposition outcome workflow | D06 — blocked-owner |
| OI-07 | Missing key receipt fields & substitute references | Incomplete → review; unmapped form substitute requires explicit per-slip human approval with source/label/approver/version; no guessed values | Implemented for current rules; owner answer may expand |
| OI-08 | Receipt confidentiality / masking | Summary allowlist, no original media/identity; no redacted-copy policy; original preserved | D07 — blocked-owner |
| OI-09 | Real staff structure, queue ownership, stale warning duration | Claim lease/transfer/return/escalation/follow-up; lease seconds from settings; no long-stop warning threshold/escalation role | D09 — blocked-owner |
| OI-10 | Financial authority ceilings / second approval | Sensitive panel actions require independent Telegram private approval; no amount/role ceilings | D09 — blocked-owner |
| OI-11 | Customer group member management | Representatives with group memberships, grant/revoke; leave flags only; owner decision recorded | Implemented per owner decision; discovery proposal open |
| OI-12 | Staff user management / permissions | Local `settings.staff`; Ganjineh not integrated | D10 — blocked-external + D09 |
| OI-13 | Credit definition (max debt? shared?) | No credit; explicit unknown; allocation treats active credit constraint as `explicit_restriction` review | D08 — blocked-owner |
| OI-14 | Final balance authority (Kimia vs Ganjineh vs settlement) | Allocation uses fresh Kimia cash snapshot; disagreement/reconciliation handled at snapshot policy; final authority not declared | D10/P01 — blocked-external |
| OI-15 | Trade edit/cancel after approval & Kimia posting | No trade domain; instruction cancel exists; no trade cancel | D01 — blocked-owner |
| OI-16 | Netting of obligations | Absent; no automatic netting | D08 — blocked-owner |
| OI-17 | Two-document Kimia posting details (types, accounts, directions, unit, company-account docs) | Mock adapter accepts opaque normalized submit(operation key, amount, payer, receiver) → two refs; no vendor journal modeling; direct company-account docs absent | P01 for real Kimia; D01/D06 for mock contract extensions |
| OI-18 | Direct Kimia operations & conflict | Snapshot version/AsOf freshness; stale/conflict → review; S23 contract includes `GetChanges` | Partial; reviewed under P01 for real Kimia |
| OI-19 | Outage behavior (Kimia/Telegram/Ganjineh) | Recovery hold, emergency stop, queue/unknown states, lookup-before-retry; Telegram queue; no Ganjineh | Partial; outage table needs explicit mapping (D00/D12) |
| OI-20 | Emergency stop granularity | `EmergencyStop/Resume` global, per-customer `StopAllocation`/`StopPosting`; no separate stop-send-account / stop-receipt-send toggles beyond policy effects | Partial; fold into D09/D03 design if owner asks for finer switches |
| OI-21 | Additional reports/formats/periods | Period filters, metrics, drill-down; no scheduled reports | D11 — partially ready |
| OI-22 | Creditworthiness score formula/weights/effect | None (by owner decision); unknown stays unknown | D08 — blocked-owner |
| OI-23 | Onboarding data migration scope | Legacy JSON/Postgres migration only; no Ganjineh/Kimia base data | D10 — blocked-owner/external |
| OI-24 | Retention, export authorization, external AI use for training | Audit/append-only, scoped export, local configurable Ollama; no retention schedule or external-use permission record | D00 — policy gate |
| OI-25 | Moznea rounding rule & duplicate identity | Absent | D01 — blocked-owner |
| OI-26 | Min amount, max payers, auto-accept ceiling/confidence, old-balance priority, re-run limits | Per-request limits (split/min/max/count/method) from request; no global auto-post ceiling; no auto-accept; priority via manager policy | D02/D14 — blocked-owner/deferred |
| OI-27 | Access to samples, test environments, docs, volume data, acceptance criteria | P01 blocked; Ganjineh/S04 blocked; OCR field samples unavailable; load targets deferred | D00/P01 — external gate |

---

## 8. Missing requirements → proposed discovery cards

Ordered workstream (full contracts, acceptance tests and gates in `docs/review/2026-12-22-discovery-v0.9-sonnet-replan.md`):

| Card | Title | Covers | Readiness |
|---|---|---|---|
| **D00** | Owner decision sheet (no code) | OI-01…OI-27, conflicts C-01…C-12 | Owner action — required first |
| **D01** | Trade & obligation core (registration, direction, inside/outside, approval ≠ registrant, Ganjineh trade-ID dedupe, moznea→750-gold weight, mock-Kimia trade posting, pre-approval edit/reject, post-approval cancel) | Ch 5–6, BR-01…BR-04, OI-15, OI-25 | blocked-owner (OI-25, OI-15) |
| **D02** | Allocation engine v2 (criteria catalogue/order, versioned settings, preview + manual edit, bipartite multi-request coverage, free-balance re-run, rationale) | Ch 8, BR-08/BR-10, OI-26 | blocked-prereq D01 + owner (criteria, OI-26) |
| **D03** | End-of-day carry-over & configurable deadlines (partial row selection, next-day run, deficit/surplus company accounts, configurable deadline/reminders, separate timestamps, Ganjineh calendar adapter/explicit days) | Ch 9, BR-11, OI-01, OI-02 | blocked-prereq D01/D02 + owner OI-01 |
| **D04** | Reallocation of unpaid remainder (extend/follow/reallocate after in-flight check, original↔replacement link, over-collection handling) | Ch 9, BR-12, OI-04 | blocked-prereq D03 + owner OI-04 |
| **D05** | Receipt multi-obligation application (one receipt → several obligations of same direct customer, share per obligation, no cross-customer split; keep existing split-overpayment path) | Ch 10, BR-14 | blocked-prereq D01 (policy basis clear) |
| **D06** | Collection, reversal & surplus disposition (positive collection state, non-collection proof, reversal as new debt with reference, general reversal beyond PAYA/SATNA, surplus outcome workflow, wrong-destination/unreferenced case) | Ch 10–11, BR-16…BR-18, OI-05/OI-06, C-02 | blocked-owner (OI-05/OI-06 + C-02) |
| **D07** | Creditor summary content & masking (cumulative/remaining decision, masking policy) | Ch 11, BR-20, OI-08, C-01 | blocked-owner (C-01/OI-08) |
| **D08** | Credit & netting (credit ceiling/consumption/shared model, netting of free portions, creditworthiness only after approved formula) | Ch 7/12, BR-06/BR-07/BR-22, OI-13/OI-16/OI-22, C-05 | blocked-owner |
| **D09** | Authority matrix & queue long-stop (amount ceilings per operation/role, second-approval triggers, configurable queue warning/escalation, role catalog) | Ch 4/13, BR-21, OI-09/OI-10/OI-12, C-09 | blocked-owner |
| **D10** | Ganjineh adapters & identity/migration (users/roles source, calendar source, membership merge, base-data/group/credit/balance/open-obligation onboarding) | Ch 4/12/15/19, BR-01/BR-23, OI-11/OI-12/OI-23, C-06/C-10/C-12 | blocked-external (Ganjineh API/sandbox; S04 BLOCKED) |
| **D11** | Manager daily private report & dashboard gap metrics (scheduled end-of-day report to manager private Telegram + panel; duplicate/overpayment/overdue metrics; drill-down) | Ch 14, BR-23, OI-21 | **ready** (existing projections only; no credit/score) |
| **D12** | Productization separation & out-of-scope register (settlement/OCR independent of gold rules; user/calendar/customer-credit/finance/channel adapters; WhatsApp removal; outage mapping) | Ch 3/15/18, C-07 | deferred/backlog (architecture, after pilot) |
| **D13** | Auto-accept receipt policy (ceiling + confidence thresholds, configurable; start manual) | Ch 10, OI-26 | deferred/blocked-owner (only after owner wants auto) |
| **D14** | NFR capacity validation (1,000 groups / 5,000 receipts / 20 parallel / <10 s / <60 s / ≥80% auto / zero critical errors) | Ch 17, C-11 | deferred & unverified (owner waived load testing) |

---

## 9. Plan & task-list changes made by this review

1. **Added** `docs/review/2026-12-22-discovery-v0.9-gap-analysis.md` (this file).
2. **Added** the Sonnet-ready re-plan pack:
   - `docs/review/2026-12-22-discovery-v0.9-sonnet-replan.md` — full plan, contracts, card specs, gates, protocol.
   - `docs/review/discovery-v0.9/progress.json` — machine-readable tracker for D00…D14 (separate from the MVP `progress.json`).
   - `docs/review/discovery-v0.9/README.md` — context-restoration and progress protocol.
   - `docs/review/discovery-v0.9/KICKOFF-PROMPT.md` — copy-ready prompt for a fresh Sonnet session.
   - `docs/review/discovery-v0.9/OWNER-DECISIONS.md` — decision sheet (OI-01…OI-27 + C-01…C-12) with the discovery team’s proposed answer and blank owner answer fields.
3. **Updated** the local HTML artifact `docs/review/goldsettle-review-report.html` (it is a local file, not a hosted Artifact): added section **10. Settlement Discovery v0.9 reconciliation (2026-12-22)**, updated header/footer metadata and TOC.
4. **Updated** `tasks/00-START.md` with a post-MVP discovery note: the 32-card MVP tracker and `node scripts/next.mjs` are unchanged (S26 remains next); discovery cards live in the separate tracker to avoid changing the MVP selector or reopening verified work.
5. **Updated** `tasks/Backlog.csv` (planning snapshot) with the D00…D14 rows; **did not touch** `tasks/Acceptance.csv` (no new evidence, per AGENTS rule), `progress.json`, any done card/handoff, or any source/test file.
6. **Preserved** the staged UX-B3 work untouched (`web/src/style.css`, `handoffs/UX-B3.md`, `docs/review/mockup-b/progress.json`) and recorded its uncommitted state as an open tracker note (commit required before UX-B4).

---

## 10. Recommended next order

1. Owner reviews this report and fills `docs/review/discovery-v0.9/OWNER-DECISIONS.md` (at minimum C-01…C-12 and OI-01, OI-04, OI-05, OI-06, OI-08, OI-09, OI-10, OI-13, OI-15, OI-16, OI-22, OI-25).
2. Owner decides priority between: (a) finishing MVP gate S26, (b) the uncommitted UX-B3 + UX-B4…UX-B6 redesign track, (c) discovery workstream D11 (only ready card), (d) review Batches B/C.
3. In a fresh session, hand `docs/review/2026-12-22-discovery-v0.9-sonnet-replan.md` (or `KICKOFF-PROMPT.md`) to Sonnet with the recorded owner decisions. Sonnet must start only from `ready` cards in `docs/review/discovery-v0.9/progress.json` and must stop at any blocked card until its OI is answered.
4. Keep real Kimia (P01), Ganjineh access, external Telegram test and load validation as external gates; never pass them on mock/synthetic evidence.

---

## Appendix A — Evidence index

- Account introduction & capacity: `server/ReceiveRequests.cs`, `server/Allocations.cs`; tests `tests/GoldSettle.Tests/AllocationTests.cs`, `BaselineTests.cs` (S12/S14 names).
- Timing & settlement day: `server/SettlementDay.cs`, `server/TimingCases.cs`; `SettlementDayTests.cs`, `TimingCaseTests.cs`.
- Receipts & matching: `server/ReceiptReader.cs`, `ReceiptRaster.cs`, `ReceiptTools.cs`, `ReviewQueue.cs`, `PaymentMatching.cs`; `ReceiptTests.cs`, `ReviewTests.cs`, `PaymentMatchTests.cs`, `PaymentMatchFixTests.cs`.
- Posting, splits, non-payment: `server/PaymentPosting.cs`, `PaymentSplits.cs`, `SettlementSummary.cs`, `FakeKimia.cs`, `Kimia.cs`; `PaymentPostingTests.cs`, `PaymentSplitTests.cs`, `S23KimiaContractTests.cs`, `KimiaTests.cs`.
- Manager policies/commands/dashboard: `server/ManagerPolicies.cs`, `ManagerCommands.cs`, `ManagerDashboard.cs`; `ManagerPolicyTests.cs`, `ManagerDashboardTests.cs`.
- Customers/dossiers/representatives/customer app: `server/Customers.cs`, `CustomerGroups.cs`, `CustomerRepresentatives.cs`, `CustomerHistory.cs`, `PartnerDossier.cs`, `DossierExport.cs`, `CustomerApp.cs`; `CustomerManagementTests.cs`, `CustomerApprovalTests.cs`, `PartnerDossierTests.cs`, `CustomerAppTests.cs`.
- Recovery/store: `server/RuntimeStore.cs` (schema v13), `TransactionalStore.cs`, `Recovery.cs`; `RecoveryTests.cs`, `StageTests.cs`.
- Acceptance evidence: `handoffs/S25.md`, `handoffs/S25-functional.json` (25/25 AC, 291 tests), `handoffs/S17-CM.md`, `docs/telegram-settlement-mvp.md`.
- Plan/state: `progress.json`, `docs/review/mockup-b/progress.json`, `handoffs/UX-B1.md`, `UX-B2.md`, `UX-B3.md`, `docs/review/2026-12-22-mockup-b-redesign-e2e-sonnet-plan.md`.
- Discovered in code but not re-tested in this review: all statements above are code-reading results; no test was re-run and no source was modified.
