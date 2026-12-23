# GoldSettle — Consolidated Development Replan — Revision 3.2 (Sonnet-ready; rev 3.1 owner clarification pass B-01…B-19 + Q01 findings planning correction, 2026-12-23)

- **Date:** 2026-12-23
- **Status:** Revision 3.1 applies the owner clarification pass B-01…B-19 to the 2026-12-23 review plan. **Planning only; nothing in this plan is implementation-ready until the owner approves it (Q-00).**
- **Planning correction 2026-12-23 (Q01 findings):** added `C10A`, `C10B`, `C10U` for the approved 2026-12-21 C-10/OI-11 member-discovery baseline; `E01` is ordered before `U01`–`U03` and is a `dependsOn` prerequisite of every UI card (`*U`) and `E02`–`E06`. No approved decision changed; no implementation started.
- **Primary requirements source:** `Settlement_Discovery_v0.9_FA.docx` (draft v0.9, 899 non-empty paragraphs, Ch 1–20, BR-01…BR-24, OI-01…OI-27). Owner decisions override it.
- **Binding companion files:**
  - `docs/review/2026-12-23-task-breakdown.md` — one card per Sonnet session, with exact files, interfaces, state transitions, steps, E2E scenarios, acceptance commands, rollback and stop conditions.
  - `docs/review/2026-12-23-decision-list.md` — documented rules, approved owner decisions, proposals, genuinely unresolved owner decisions (narrowed), and deferred decisions kept out of the critical path.
  - `docs/review/2026-12-23-task-tracker.json` — authoritative machine-readable tracker; **per-task gate evidence** lives in each task entry.
  - `docs/review/2026-12-23-kickoff-prompt.md` — copy-ready fresh-session prompt.
  - `docs/review/2026-12-23-independent-review-requirements-validation.md` — evidence-backed review report.
- **Historical files preserved (not edited, not used for new selection):** MVP `progress.json` (32/32 done), `tasks/Acceptance.csv`, `tasks/S01…S26.md`, `handoffs/S*.md`, `docs/review/mockup-b/progress.json`, `docs/review/discovery-v0.9/progress.json`, `docs/review/2026-12-22-discovery-v0.9-sonnet-replan.md`.
- **Code baseline:** `main` at `6a1b1a5`, schema v14, `RuntimeStore.CurrentSchemaVersion = 14`; 32/32 MVP done, S26 done, UX-B1…B6 done, UI-DATE-FA done, D11 done.

## 0. Authoritative rules and AGENTS reconciliation

1. **Authoritative execution order** = §2 of this file and the `order` array in `docs/review/2026-12-23-task-tracker.json`. Where any other document disagrees, this revision wins. The old discovery `progress.json` is historical only.
2. **AGENTS.md** now contains the section “Review-informed post-MVP workstream (2026-12-23)” pointing to these files and freezing MVP history. A fresh session reads `AGENTS.md` and this plan; it does not use the old kickoff prompt or the old D-card tracker for selection.
3. **One task = one session = one handoff = one commit + push.** Select exactly one `ready` task from the tracker. A task is `ready` only if every `dependsOn` is `done`, its owner/UI gate is recorded, and the plan is approved. Blocked/deferred tasks are never started.
4. **Per-task gates** are stored inside each tracker task, never in a shared gate object:
   - `G0` owner/UI gate (quote + date, or `n/a`)
   - `G1` server build clean (and web build if `web/` changed)
   - `G2` L2 automated E2E through real application host/API + disposable PostgreSQL + mock Kimia/fake Telegram/fake clock
   - `G3` real browser→API→PostgreSQL automated E2E (Playwright/Chromium against real compiled panel and real API host backed by disposable PostgreSQL; no `/api/**` interception) for every changed screen and critical journey
   - `G4` regression: full backend suite + affected existing UI scripts
   - `G5` graphify regenerated + `--check` OK (source/test change)
   - `G6` synthetic/mock safety: no secrets/customer data/production writes/non-loopback network
   - `G7` Persian handoff with real output + tracker update + commit + push + verified remote SHA
   Evidence for one task must never be reused as another task’s gate evidence.
5. **Do not invent policy.** Only owner decisions in `OWNER-DECISIONS.md` / decision-list answers apply. Anything marked «پیشنهاد» in the discovery draft is not approved.
6. **Preserved verified behaviour:** integer IRR internally; explicit toman display; string IDs retaining leading zeros; Asia/Tehran dates; **fixed 18:00 Tehran cutoff (C-03 keep current)**; 6-field creditor summary allowlist (C-01 keep current); Kimia correction-pair non-payment (C-02 keep current); strict structured text templates + policy preview/approval, voice as evidence only (C-04 keep current); independent Telegram private approval for sensitive actions (fail-closed); append-only financial/audit history; capacity rule (reserved + posted ≤ free capacity both sides, never double-count, never release under uncertainty); lookup-before-retry; opaque two-reference Kimia contract.
7. **Real Kimia integration remains P01, blocked.** Mock-only applies to all tasks. Synthetic data and disposable infrastructure only.
8. **Schema changes:** append trailing optional parameters to `SecurityProjection` (`server/Authorization.cs`), thread through `RuntimeStore`/`TransactionalStore` (`Restore`/`Save`/`LegacyStage.Import`), bump `CurrentSchemaVersion`, add forward-migration/restart test. Never reorder existing fields.
9. **Commit/push:** AGENTS step 6 is mandatory. Verify remote SHA and handoff visibility; if push fails, task remains open with exact state.

## 1. Final roadmap

| Phase | Theme | Tasks (authoritative order) | Entry gate |
|---|---|---|---|
| 0 | Truth & governance | `T00`, `T01` | Owner approves revision 3 |
| 1 | Safe remediation + evidence infrastructure | `Q01`, `E01`, `F01`…`F05`, `U01`…`U03`, `C10A`, `C10B`, `C10U` | Plan approval; `F01`…`F05` also need Q-02 approval; `C10U` also needs Q-17; every `*U` card and `E02`–`E06` needs `E01` done |
| 2 | Trade / obligation foundation | `D01A`, `D01B`*, `D01C`, `D01D`* | `D01A` plan approval; * owner answers |
| 3 | Credit & netting | `D08A1`, `D08A2`, `D08AU`, `D08B1`, `D08BU` | `D01C`, OI-14, credit classification decision |
| 4 | Receipt multi-obligation | `D05A1`, `D05A2`, `D05U` | `D01C` |
| 5 | Allocation v2 | `D02A`, `D02B1`, `D02B2`, `D02BU` | `D01C`, OI-26 |
| 6 | End-of-day operations | `D03A1`, `D03A2`, `D03U`, `D04A`, `D04B`, `D04U` | `D01C`, `D02B1`, OI-04 |
| 7 | Collection & surplus | `D06A1`, `D06AU`, `D06B1`, `D06BU` | `D01C`, `D05A2`, OI-05/OI-06 |
| 8 | Masking & authority | `D07A`, `D07U`, `D09A`, `D09B`, `D09U` | OI-08 / OI-09/OI-10/OI-12/C-09 |
| 9 | Cross-workstream real E2E acceptance | `E02`, `E03`, `E04`, `E05`, `E06` | Feature cards done; harness `E01` done |
| 10 | Ganjineh / external | `D10` | External contract + C-06/C-12/OI-23 |
| Deferred | Kept-current conflicts, waivers, backlog | `D03A3`, `D03B`, `D06C`, `D07C`, `D08C`, `D12`, `D13`, `D14`, `S26B` | see §7 |

`*` blocked-owner. All UI cards (`*U`) additionally require owner UI/UX approval (Q-17) and `E01` done for L3-real browser E2E. `C10A`/`C10B`/`C10U` implement the approved 2026-12-21 C-10/OI-11 member-discovery baseline (observation model + `chat_member` intake + `/member` fallback; owner/operator APIs, leave flag + operator notification/ack, Operator/Accountant-only role assignment; member picker + notification UI). Q-15 permissions/member-management detail remains open for `D10`/external and is not decided by these cards.

## 2. Authoritative execution order and readiness

Order is exactly the tracker `order` array. Status values: `ready-after-plan-approval`, `blocked-owner`, `blocked-prereq`, `deferred`, `done-history`.

| # | ID | Title | dependsOn | Owner/UI gate | Status before approval |
|---|---|---|---|---|---|
| 1 | T00 | Record existing + new decisions; activate tracker | — | Q-00 plan approval; records already-approved decisions | blocked-owner (plan) |
| 2 | T01 | Doc/README/stale-prompt reconciliation | T00 | — | blocked-prereq |
| 3 | Q01 | BR/OI/decision/finding → task/evidence register | T00 | — | blocked-prereq |
| 4 | E01 | Real browser→API→PG E2E harness + baseline journey | T00 | plan approval | ready-after-plan-approval |
| 5 | F01 | F-03: read-only GET / RecoveryHeld | T00 | Q-02 approve batch B | blocked-owner |
| 6 | F02 | F-04: contiguous ID validation | T00 | Q-02 | blocked-owner |
| 7 | F03 | F-05: Telegram unauthorized-write throttle | T00 | Q-02 approve batch C | blocked-owner |
| 8 | F04 | F-06: constant-time owner code | T00 | Q-02 | blocked-owner |
| 9 | F05 | F-07: injected clock in AddOfflineSample | T00 | Q-02 | blocked-owner |
| 10 | U01 | CustomerApp labels `successful`/`corrected` | T00, E01 | plan approval | blocked-prereq |
| 11 | U02 | CustomerApp min/max Persian digits | T00, E01 | plan approval | blocked-prereq |
| 12 | U03 | Persistent manager-policy confirmation | T00, E01 | plan approval | blocked-prereq |
| 13 | C10A | Member observation model + chat_member intake + /member enrollment fallback | T00 | plan approval | ready-after-plan-approval |
| 14 | C10B | Owner/operator member APIs + leave flag/notification + restricted role assignment | C10A | plan approval (approved C-10/OI-11 baseline; Q-15 permissions detail not decided) | blocked-prereq |
| 15 | C10U | Member picker + operator leave notification UI | C10B, E01 | UI approval (Q-17; approved member-discovery UX baseline 2026-12-21) | blocked-owner |
| 16 | D01A | Trade registration/approval (no obligation/posting) | T00 | plan approval | ready-after-plan-approval |
| 17 | D01B | Moznea valuation | D01A | **Q-04 remainder: exact half-centigram rounding rule only** | blocked-owner |
| 18 | D01C | Obligation creation + mock-Kimia trade posting | D01A, D01B | plan approval; Q-04 rounding rule recorded (via D01B) | blocked-prereq |
| 19 | D01D | Post-approval trade edit/cancel | D01C | **Q-05 remainder: post-approval/posting edit-cancel authority only** | blocked-owner |
| 20 | D05A1 | Multi-obligation receipt share model/matching | D01C | plan approval | blocked-prereq |
| 21 | D05A2 | Multi-obligation posting/recheck/duplicate guards | D05A1 | plan approval | blocked-prereq |
| 22 | D05U | Multi-obligation shares UI | D05A2, E01 | UI approval (Q-17) | blocked-owner |
| 23 | D08A1 | Credit ceiling config + consumption ledger API | D01C | **Q-03 remainder / OI-14: final reconciliation authority when systems disagree** | blocked-owner |
| 24 | D08A2 | Credit enforcement (increase vs reduce) | D08A1 | classification approved by owner B-02 (2026-12-23); no open owner gate | blocked-prereq |
| 25 | D08AU | Credit dossier UI | D08A2, E01 | UI approval (Q-17) | blocked-owner |
| 26 | D08B1 | Manual free-portion netting backend | D01C, D08A1 | **Q-12 remainder: agreement-evidence format only** | blocked-owner |
| 27 | D08BU | Netting UI | D08B1, E01 | UI approval (Q-17) | blocked-owner |
| 28 | D02A | Allocation criteria settings + preview reasons | D01C | **Q-07 remainder: numerical limits and thresholds only** | blocked-owner |
| 29 | D02B1 | Bipartite planner backend | D02A | Q-07 remainder | blocked-owner |
| 30 | D02B2 | Manual preview edit + stale versions + free-balance re-run | D02B1 | Q-07 remainder | blocked-owner |
| 31 | D02BU | Allocation preview/edit UI | D02B2, E01 | UI approval (Q-17) | blocked-owner |
| 32 | D03A1 | Carry-over selection backend (no deadline change) | D01C | plan approval | blocked-prereq |
| 33 | D03A2 | Next-day allocation run | D03A1, D02B1 | plan approval | blocked-prereq |
| 34 | D03U | Carry-over UI | D03A2, E01 | UI approval (Q-17) | blocked-owner |
| 35 | D04A | Reallocation proposal/auth/in-flight check | D03A2 | **Q-08 remainder: authority + acceptable in-flight evidence** | blocked-owner |
| 36 | D04B | Reallocation execution/link/over-collection/concurrency | D04A | Q-08 remainder | blocked-owner |
| 37 | D04U | Reallocation UI | D04B, E01 | UI approval (Q-17) | blocked-owner |
| 38 | D06A1 | Positive collection confirmation backend | D01C, D05A2 | **Q-09 remainder: evidence, responsible role, objection period** | blocked-owner |
| 39 | D06AU | Collection UI | D06A1, E01 | UI approval (Q-17) | blocked-owner |
| 40 | D06B1 | Surplus disposition backend | D01C, D05A2 | **Q-10 remainder: approved disposition options and decision authority** | blocked-owner |
| 41 | D06BU | Surplus disposition UI | D06B1, E01 | UI approval (Q-17) | blocked-owner |
| 42 | D07A | Receipt masking copy backend | — | **Q-11 remainder: precise redaction policy only (existing controls continue)** | blocked-owner |
| 43 | D07U | Masking policy UI | D07A, E01 | UI approval (Q-17) | blocked-owner |
| 44 | D09A | Authority ceilings + second approval backend | — | **Q-14 remainder: actual staff roles + numerical authority ceilings (sample table NOT approved)** | blocked-owner |
| 45 | D09B | Queue long-stop backend | — | **Q-14 remainder: warning duration** | blocked-owner |
| 46 | D09U | Authority/queue UI | D09A, D09B, E01 | UI approval (Q-17) | blocked-owner |
| 47 | D10 | Ganjineh adapters/identity/migration | D01C | external + Q-15 remainder (permissions/member management); migration deferred B-14 | blocked-external |
| 48 | E02 | XE2E: trade→obligation→credit→settlement | D01C, D08A2, D05A2, E01 | plan approval | blocked-prereq |
| 49 | E03 | XE2E: over-ceiling customer can still repay | D08A2, E01 | plan approval | blocked-prereq |
| 50 | E04 | XE2E: allocation v2→carry-over→reallocation | D02B2, D03A2, D04B, E01 | Q-07/Q-08 remainders | blocked-prereq |
| 51 | E05 | XE2E: receipt→multi-obligation→collection→surplus/masking | D05A2, D06A1, D06B1, D07A, E01 | Q-09/Q-10/Q-11 remainders | blocked-prereq |
| 52 | E06 | XE2E: authority/second approval/queue + S26 release regression | D09A, D09B, D09U, E01 | Q-14 remainder | blocked-prereq |

**Readiness contradictions resolved (updated after B-01…B-19):**
- `D01C` does **not** run before `D01B`; coefficient/precision/identity are approved (B-03) and only the exact rounding rule (Q-04 remainder) remains before valuation.
- `D01A` creates no obligation and no financial effect (drafts/approval only); draft edit/reject before approval is approved (B-04).
- `D08A1` consumes obligations produced by `D01C`, not trades; Kimia is the documented financial reference (B-01) and final reconciliation authority remains open (Q-03 remainder).
- `D08A2` classification is approved by B-02 (debt-increasing new debt; debt-reducing repayment; neutral reservations/introductions; collection confirmation does not re-apply effect); it is `blocked-prereq` only because it depends on `D08A1`.
- `D09B` does **not** depend on `D09A`; only the warning duration (Q-14 remainder) is open; shared queue/exclusive handling/return/release/audit are defined (B-11).
- `D03A1` does **not** depend on OI-02; B-12 preserves mandatory amount and carry-over is obligation-level only.
- `D07A` has no dependency on D01C; existing confidentiality controls continue until the precise redaction policy (Q-11 remainder) is approved.
- `D08B1` remains blocked only on the agreement-evidence format (Q-12 remainder); all other netting rules are approved (B-10/OI-16).
- Deferred decisions (score formula, retention/export, migration details, outage extras, real Kimia access) are kept out of the critical path; see decision list §6.
- All UI cards are separate and blocked on Q-17; no screen is built inside a backend card.
- **`E01` is ordered before `U01`–`U03` and is a `dependsOn` prerequisite of `U01`–`U03`, every `*U` card and `E02`–`E06`.** `G3` requires real browser→API→PostgreSQL evidence; fixture-intercepted `tests/e2e/01…13-*.cjs` are supplementary L1 only. A UI card cannot start before `E01` is done.
- **`C10A` → `C10B` → `C10U`** implement the approved 2026-12-21 C-10/OI-11 baseline; `C10U` additionally depends on `E01` and Q-17. Q-15 permissions/member-management details remain open for `D10`/external and are not decided by these cards; no auto-revoke on leave; bot admin is not required.

## 3. Dependency resolutions (binding)

### 3.1 Trade / obligation chain `D01A → D01B → D01C → D01D`
- **D01A** (`server/Trades.cs`): `Trade` records + explicit registration + staff review + approval by a staff member other than the registrant + Ganjineh trade-ID idempotency/conflict/review. States: `draft → pending_approval → approved | rejected`; draft trades may be edited or rejected before approval (owner clarification B-04, 2026-12-23, p.9), preserving history. No `Obligation`, no Kimia call, no financial effect. `ApprovedBy != CreatedBy` fail-closed; only explicit announcement counts; missing ID + similar payload lands in human review (no obligation).
- **D01B** (blocked Q-04 remainder: exact half-centigram rounding rule): computes and stores moznea valuation (`MozneaIrr`, `AmountIrr`, `Unit`, `WeightGramsX100`, `WeightState`, formula version). Documented coefficient **4.331802**, gold weight **750**, full calculation precision and two decimal places (owner clarification B-03, p.9; example 20e9 toman @ 100e6 toman → 866.36 g). Preserve the original Ganjineh trade ID; similar announcements without proof of identity go to human review. `approved → valued`. Missing/zero moznea or unknown unit rejected, never guessed. No posting.
- **D01C** (depends D01A + D01B): creates `Obligation` only from `valued` trades; one obligation per trade, side per approved direction; then mock-Kimia posting with stable key, lookup-before-retry, opaque two refs, partial/unknown recovery. `valued → obligation_created → posting_pending → posted | unknown | failed`. No posting while draft/pending/rejected/not-valued; no real Kimia; no funds transfer. Ganjineh trade ID is preserved as an opaque dedupe string until D10 verifies identity mapping; never treated as verified customer identity.
- **D01D** (blocked Q-05 remainder: post-approval/posting amendment and cancellation authority): draft edit/reject before approval is approved (B-04); post-approval edit/cancel only per owner answer; active allocation/posting guards; append-only history; no silent deletion; preserve financial history. Cannot run before D01C.

### 3.2 Credit chain `D08A1 → D08A2 → D08AU`; netting `D08B1 → D08BU`
- **D08A1** (blocked Q-03 remainder / OI-14: final reconciliation authority when systems disagree; as-of rule/owner): Kimia is the documented financial reference for documents and balances (owner clarification B-01, p.22); do not assume a new internal ledger is authoritative. Once the reconciliation authority is recorded: ceiling per verified customer identity set only by manager/owner approved action; consumption derived from valid outstanding obligations/receipts across channels without double-counting; reservations and account introductions never counted as debt; unknown = `null` (never 0/unlimited); history/audit; contract API `GET /api/customers/{id:guid}/credit`, `POST /api/customers/{id:guid}/credit-ceiling` (+ preview/confirm). No score; no enforcement yet. `MinimumCreditIrr` remains a separate minimum-credit restriction and is never repurposed as a maximum-debt ceiling.
- **D08A2** (classification approved by owner B-02, 2026-12-23; blocked-prereq on D08A1): enforcement classification.
  - **Debt-increasing** operations (new obligations/trades/allocations that create new debt): checked against ceiling/consumption; over ceiling → blocked or routed to review per approved policy; unknown ceiling/consumption → never auto-approved (review/block), never treated as zero/unlimited.
  - **Debt-reducing** operations (receipt posting/payment application, collection confirmation, netting, corrections that reduce outstanding debt, repayment): **never blocked by credit ceiling**, regardless of current consumption; reduce consumption; remain fully available for over-ceiling customers. An already-applied payment must not reduce the balance again when collection is confirmed (B-02, pp.9,10,16,19).
  - **Neutral** operations (draft/pending trades, reservations per C-05, account introductions, document viewing): do not change consumption and are not credit-blocked.
  - The operation→kind mapping table in `server/Credit.cs` cites owner clarification B-02; no inferred policy and no remaining Q-06.
- **D08B1** (blocked Q-12 remainder: agreement-evidence format only): manual netting of free portion only; both parties’ agreement evidence format per Q-12 + authorized independent approval recorded; individual obligation rows preserved with netting reference; never auto-net overpayments against shortfalls; introduced-account amount excluded (BR-06); Ganjineh rules independent. No automatic netting.

### 3.3 Authority chain `D09A` and `D09B`
- **D09A** (blocked Q-14 remainder: actual staff roles and numerical authority ceilings; the discovery sample table is NOT approved): role/operation ceilings and second-approval triggers only from the owner-approved table; existing roles + independent Telegram approval remain until then; `GetAuthorityRules`/`SetAuthorityRules`; no invented numbers. Shared queue, exclusive case handling, return, authorized release and audit are defined (B-11, pp.6–7,20).
- **D09B** (blocked Q-14 remainder: warning duration): configurable queue long-stop warning/escalation on claimed cases; uses existing role model for escalation target; does not wait for D09A. `D09U` depends on both.

### 3.4 Other dependency resolutions
- `D05A1/D05A2` depend on `D01C` (real obligations), not on D01A alone.
- `D03A1` depends on `D01C` only; mandatory amount for account introduction is preserved (B-12, p.10 fallback has unresolved obligations/due dates); `D03A2` depends on `D03A1 + D02B1`; deficit/surplus company-account handling (`D03A3`) is deferred (OI-17/company-account contract).
- `D04A` depends on `D03A2`; `D04B` on `D04A`. Deadline expiry never automatically cancels an instruction or releases reservations; reallocation requires an authorized decision and an in-flight payment check; original and replacement instructions are linked; late receipts and excess collection go to review (B-06, p.14). Open remainder Q-08: authority + acceptable evidence.
- `D06A1/D06B1` depend on `D01C + D05A2` (multi-obligation receipt path); existing single-order correction-pair semantics remain unchanged.
- `D02A` depends on `D01C` for obligation-aware planning; `D02B1/B2` on `D02A`.
- `E02…E06` are real browser E2E acceptance cards; they run only after their feature prerequisites and may reveal bugs — they must not silently fix product code; if a defect is found, stop and record a follow-up task.
- **`E01` prerequisite:** `E01` builds `tests/e2e-real/` and the baseline journey; `U01`–`U03`, every `*U` card and `E02`–`E06` depend on `E01` done. No fixture-intercepted test may satisfy `G3`.
- **C-10/OI-11 member-discovery chain `C10A → C10B → C10U`:** `C10A` adds the additive `GroupMemberObservation`/`GroupMemberEvent` projection lists (schema bump 14 → next), `chat_member`/`my_chat_member` intake, sender observation, `/member` enrollment fallback and legacy bootstrap; `C10B` adds owner/operator member endpoints, Operator/Accountant-only role assignment through existing `Allow` + independent approval, leave flag + operator notification/ack and `memberAlerts`; `C10U` adds the approved panel member picker/notification UI. Leave never auto-revokes access; bot admin is not required; Q-15 permissions/member-management detail stays open and is not invented here.

## 4. Credit enforcement clarification (binding design; classification approved by owner B-02, 2026-12-23)

| Operation class | Examples | Credit check | Effect on consumption | Allowed for over-ceiling customer? |
|---|---|---|---|---|
| Debt-increasing | new obligation / debt-raising trade / allocation explicitly classified as increasing outstanding debt | yes: `consumed + increase ≤ ceiling`; unknown → review/block, never approve | increases consumed (derived from valid outstanding) | no (blocked/review) |
| Debt-reducing | receipt/payment application, repayment, collection confirmation (no second financial effect), netting of free portion, correction that reduces outstanding | **no credit block** | decreases consumed | **yes — always allowed** |
| Neutral | draft/pending trade, reservation (per C-05: reservations do not reduce debt), account introduction, viewing/export | no | no change | yes |

Implementation rules (owner B-02, 2026-12-23): new debt increases consumption; repayment reduces it; reservations and account introductions do not reduce debt; an already-applied payment must not reduce the balance again when collection is confirmed (pp.9,10,16,19); unknown credit is not zero or unlimited and never auto-approves a debt increase. Single service `CreditAssessment` used by every enforcement point; classification table lives in `server/Credit.cs` and cites B-02; tests must prove over-ceiling customer can still pay/settle and that unknown never auto-approves a debt increase. `MinimumCreditIrr` stays a minimum-credit restriction only.

## 5. Automated E2E strategy

### 5.1 Evidence levels
- **L2 (backend acceptance):** actual application host/API + disposable PostgreSQL + `FakeKimia`/fake Telegram/`TestClock` (StageFact/actual-host pattern). Required for every task (`G2`).
- **L3-real (browser acceptance):** real Chromium/Playwright → real compiled panel over loopback → **real API host** → disposable PostgreSQL; **no `page.route('**/api/**', …)` interception**; asserts DB/API state after UI actions. Required for every changed screen and every cross-workstream critical journey (`G3`). Fixture-intercepted tests (`tests/e2e/01…13-*.cjs`) and `tests/ui-*.cjs` with route mocking are **L1 supplementary UI-contract evidence only**. Real-panel tests that call the real API but use fixture-captured responses (`ui-store.cjs`) are not L3-real either; label them accordingly.
- **Unit:** supporting only.

### 5.2 Harness task `E01` (before any UI discovery card)
New `tests/e2e-real/` harness, modeled on the existing fixture generation and real-panel smoke:
- files: `tests/e2e-real/lib/harness.cjs` (starts/stops disposable server + PG DB, generates config with synthetic tokens, asserts no non-loopback requests, asserts zero intercepted `/api/**` requests), `tests/e2e-real/lib/seed.cjs` (seeds via public APIs or a test-only fixture generator gated by env, never a production backdoor), `tests/e2e-real/01-baseline-login-dashboard-report.cjs`, `tests/GoldSettle.Tests/RealE2EFixture.cs` (xunit fixture generator gated by `GOLDSETTLE_REAL_E2E_FIXTURE`, mirroring `CustomerAppTests` fixture generation).
- baseline journey: login with synthetic staff key → dashboard renders from real API/PG → D11 manager report section shows seeded report → logout/role switch. Assertions hit real DB state via API reads.
- commands/env documented in `tests/README.md`; Playwright/Chromium external as today; `GOLDSETTLE_TEST_PG` disposable only.
- **`E01` is a prerequisite of `U01`–`U03`, every UI card (`*U`), and `E02`–`E06`.** No UI-card `G3` may use a fixture-intercepted test (`tests/e2e/01…13-*.cjs`) as acceptance; those remain supplementary L1. `E01` is next eligible in the tracker order.

### 5.3 Cross-workstream real browser→API→PG scenarios (cards `E02`…`E06`)
| ID | Journey | Required interactions/assertions | Prerequisite |
|---|---|---|---|
| E02 | `XE2E-01` trade → obligation → credit → receipt → settlement | register trade as operator (UI) → second staff approves via real private-approval flow → obligation visible in dossier → credit ceiling/consumption shown → upload/match/post receipt → balance reduces; assert registrant cannot approve, draft has no obligation, restoration across page reload | D01C, D08A2, D05A2, D08AU |
| E03 | `XE2E-02` over-ceiling repayment | manager sets low ceiling; consume above it via seeded valid outstanding; customer/operator posts repayment through real panel/API; assert receipt posting succeeds and reduces debt; assert new debt-increasing allocation is blocked/review per B-02 | D08A2 |
| E04 | `XE2E-03` allocation v2 → carry-over → reallocation | two-account A/B coverage preview/edit/confirm via real UI → select partial obligation to carry over → next-day run → reallocate unpaid remainder with in-flight check → both pay, over-collection flagged; assert history links and no auto-release | D02B2, D03A2, D04B, UIs |
| E05 | `XE2E-04` receipt → multi-obligation → collection → surplus/masking | one receipt settles 3 obligations → collection confirmation → overage split/disposition → recipient message uses approved summary/masking policy; assert one Kimia pair, shares sum gross, original preserved, no cumulative/remaining unless C-01 reversed | D05A2, D06A1, D06B1, D07A, UIs |
| E06 | `XE2E-05` authority/second approval/queue + release | second-approval flow blocks above-ceiling action; queue claim past long-stop warns/escalates; S26 release stop/resume/rollback still works through real panel/API | D09A, D09B, D09U |

Each E card runs the fixed commands in task breakdown §E, captures API/DB assertions and a report JSON, and fails on any console/page error or non-loopback request.

## 6. UI/UX approval rule for new screens

- No new screen, tab, form, modal, or label group may be implemented without owner approval of its UI/UX spec **before coding**. The UI card must first add a spec section to `docs/review/2026-12-23-ui-specs.md` (or the decision list) and obtain owner approval recorded as its `G0` gate; otherwise the card stays `blocked-owner`.
- Style baseline: reuse approved mockup-B shell/tokens (`web/src/style.css`, Vazirmatn, RTL, light/dark, Persian dates via `PersianDateInput`/`persianDate.js`), existing nav rail grouping, mobile drawer, Persian copy reviewed for natural phrasing.
- Proposed new screens requiring approval:
  1. **Trade registry:** list/filter + registration form (direction, kind, customer, amount/unit, due, Ganjineh ID optional, source) + approval/rejection dialog with independent-approval status + valuation panel; roles Owner/Operator/Accountant/Manager read; sensitive actions use existing private-approval flow.
  2. **Credit dossier section:** ceiling/consumed/remaining/unknown badge + history; manager set-ceiling dialog with preview/approval; no score.
  3. **Netting workspace:** proposal builder (free portions only), both-party agreement evidence fields, approval status, preserved obligation rows.
  4. **Allocation preview v2:** criteria-order panel, plan table with reasons/remaining capacity, manual edit with conflict errors, re-run button, version stamp.
  5. **Carry-over panel:** day selector, obligation rows with partial amount input, totals, active-hold lock indicator, next-day run preview/confirm.
  6. **Reallocation panel:** original/replacement link, in-flight confirmation checkbox/evidence, over-collection alert.
  7. **Collection & surplus screens:** collection evidence/status form and surplus disposition options/preview/audit.
  8. **Masking settings + summary preview:** owner-selected masking policy, preview of masked copy, original untouched indicator.
  9. **Authority & queue long-stop settings:** role/operation ceiling table (approved values only), second-approval triggers, queue warning threshold/escalation target.
- Each UI card's task spec in the breakdown includes the exact fields/controls and requires Playwright real-browser E2E (`G3`) plus preserving existing selectors.

## 7. Requirement mapping (BR / OI / owner decisions / review findings)

### 7.1 Business rules BR-01…BR-24
| BR | Outcome | Task / verified evidence |
|---|---|---|
| BR-01 | Verified partial (customer registry) + external extension | `D10` deferred external; `CustomerProfile` verified; `D01A` adds trade type independent of channel |
| BR-02 | Implement | `D01A` |
| BR-03 | Implement (mock) | `D01C`; real Kimia P01 blocked |
| BR-04 | Implement approved parts; rounding remainder open | `D01B` (coefficient 4.331802/precision/identity B-03; Q-04 rounding remainder), `D01C` obligation |
| BR-05 | Verified — preserve | S12 (`ReceiveRequests`), no change |
| BR-06 | Verified partial + netting extension | `D08B1` introduced-amount exclusion; agreement-evidence format Q-12 remainder; existing request reserve verified |
| BR-07 | Implement approved model (agreement evidence format open) | `D08B1`; Q-12 remainder |
| BR-08 | Verified + obligation extension | S20 four routes; `D01C`/`D05A` |
| BR-09 | Verified — preserve | `Allocations.cs` S14/S17 |
| BR-10 | Implement approved criteria model; numerical limits open | `D02A`, `D02B1`, `D02B2`, `D02BU`; Q-07 remainder |
| BR-11 | Partial implement (mandatory amount kept B-12) | `D03A1`, `D03A2`, `D03U`; `D03A3` deferred (OI-17); configurable deadline `D03B` deferred (C-03) |
| BR-12 | Verified hold guards + implement remainder (expiry no auto-cancel/release B-06) | existing expiry/cancel guards; `D04A`, `D04B`, `D04U`; Q-08 remainder |
| BR-13 | Verified — preserve | S09/S10 receipt evidence |
| BR-14 | Implement | `D05A1`, `D05A2`, `D05U` |
| BR-15 | Verified — preserve | `PaymentMatching.cs` S17 |
| BR-16 | Partial verified + implement collection (independence/no double effect B-07) | C-08 approved; `D06A1`, `D06AU`; Q-09 remainder; `D06C` deferred |
| BR-17 | Partial verified + implement surplus (partial/overpayment rules B-08) | existing split path; `D06B1`, `D06BU`; Q-10 remainder |
| BR-18 | Kept current (C-02) | correction pair verified; `D06C` deferred |
| BR-19 | Verified mock | S18/S23; real Kimia P01 blocked |
| BR-20 | Kept current (C-01) + masking (existing controls until policy B-09) | 6-field allowlist verified; `D07A`, `D07U`; Q-11 remainder; `D07C` deferred |
| BR-21 | Verified queue + implement long-stop (queue rules B-11) | `ReviewQueue.cs`; `D09B`, `D09U`; Q-14 remainder (warning duration) |
| BR-22 | Implement approved parts; score deferred | `D08A1` (Q-03 remainder), `D08A2` (classification B-02), `D08AU`, `D08B1`, `D08BU`; `D08C` deferred (B-16) |
| BR-23 | Verified local + D11 report; Ganjineh external (target architecture B-13) | `D11` done; `D10` external + Q-15 member-management remainder; C-03 fixed cutoff |
| BR-24 | Verified — preserve | append-only audit/history; recovery tests |

### 7.2 OI-01…OI-27 disposition
| OI | Disposition | Task / decision |
|---|---|---|
| OI-01 | C-03 keep current fixed 18:00; configurable deadline/calendar deferred (B-13) | `D03B` deferred; not blocking carry-over |
| OI-02 | Keep current mandatory amount (B-12); alternative basis deferred | Q-13 closed; not blocking `D03A1` |
| OI-03 | Verified current review behaviour; no change (B-18) | existing tests |
| OI-04 | Partially approved B-06 (expiry no auto-cancel/release, in-flight check, link, late/excess review); authority/evidence remainder open | Q-08 remainder → `D04A/B/U` |
| OI-05 | C-08 + B-07 approved (independence, no double effect, PAYA/SATNA); evidence/role/objection remainder open | Q-09 remainder → `D06A1/AU`; C-02 kept current |
| OI-06 | Partially approved B-08 (partial accepted, no auto-offset); options/authority remainder open | Q-10 remainder → `D06B1/BU` |
| OI-07 | Verified current substitute-reference approval; no change (B-18) | existing tests |
| OI-08 | Partially approved B-09 (original/no identity/6-field/existing controls); precise redaction policy open | Q-11 remainder → `D07A/U` |
| OI-09 | Partially approved B-11 (shared queue/exclusive/return/release/audit); actual roles + warning duration open | Q-14 remainder → `D09B/U`, `D09A` |
| OI-10 | Partially approved B-11 (existing roles/approval; sample table NOT approved); numerical ceilings open | Q-14 remainder → `D09A` |
| OI-11 | Recorded baseline (leave flag + operator notification, bot admin not required, Operator/Accountant roles); member-management details open (B-13) | `C10A`, `C10B`, `C10U` (Q-17 for UI); Q-15 remainder → `D10`; keep representatives |
| OI-12 | Ganjineh users/calendar target architecture, keep local until authorized integration (B-13); member-management details open | Q-15 remainder → `D10` external |
| OI-13 | Approved C-05 + B-02 consumption rules | T00 records; `D08A1/A2/AU` |
| OI-14 | Kimia documented reference for documents/balances (B-01); final reconciliation authority when systems disagree open | Q-03 remainder → `D08A1`, `D08B1` |
| OI-15 | Draft edit/reject approved B-04; post-approval/posting authority open | Q-05 remainder → `D01D` |
| OI-16 | Approved OI-16 + B-10 (free portion, agreement+approval, introduced excluded, rows preserved); agreement-evidence format open | Q-12 remainder → `D08B1` |
| OI-17 | External/P01 real Kimia contract; mock preserved; no immediate access ask (B-19) | P01 blocked; `D03A3` deferred |
| OI-18 | External/P01 Kimia change contract; mock preserved (B-19) | P01 blocked; S23 mock verified |
| OI-19 | Preserve existing recovery/stop rules and D11 reports; outage table deferred (B-18) | verified S24/S26; `D12` deferred |
| OI-20 | Preserve current stops; finer switches later only if required (B-18) | verified |
| OI-21 | D11 preserved; no further reports requested (B-18) | `D11` verified |
| OI-22 | Governance approved + B-16; formula/weights/min sample deferred | D08C deferred; not on critical path |
| OI-23 | Migration scope deferred until integration/reconciliation confirmed (B-14) | `D10` external |
| OI-24 | Preserve originals/append-only/restrict/no external AI/training (B-15); retention/export deferred | no active card |
| OI-25 | Coefficient 4.331802/precision/2 decimals/ID preservation/human review approved (B-03); exact rounding rule open | Q-04 remainder → `D01B`/`D01C` |
| OI-26 | Criteria selection/order/objective/preview/manual/rerun free/preserve prior approved (B-05); numerical limits/thresholds open | Q-07 remainder → `D02A/B1/B2/BU`, `D13` deferred |
| OI-27 | External access/samples/volume/acceptance; no immediate access ask (B-19) | P01/D10 blocked |

### 7.3 Owner decisions C-01…C-12 and prior decisions
| Ref | Status | Task / note |
|---|---|---|
| C-01 | Keep current (verified) | 6-field allowlist preserved; `D07C` deferred |
| C-02 | Keep current (verified) | correction pair preserved; `D06C` deferred |
| C-03 | Keep current (verified) | fixed 18:00 cutoff preserved; `D03B` deferred |
| C-04 | Keep current (verified) | strict template + voice evidence preserved |
| C-05/OI-13 | Approved, unimplemented (consumption clarified B-02) | `D08A1` (Q-03 remainder), `D08A2` (classification approved B-02), `D08AU`; `D08C` deferred |
| C-06 | Answered B-13 (target architecture; keep current local until authorized integration); member-management detail open | Q-15 remainder; `D10` external |
| C-07 | Answered B-17: WhatsApp removed from scope including future plans | T01 docs-only removal; no code |
| C-08/OI-05 | Approved 2026-12-21 + B-07 (independence/no double effect) | T00 records; `D06A1` Q-09 remainder only |
| C-09 | Partially answered B-11 (sample table NOT approved; keep existing roles) | Q-14 remainder (actual roles/ceilings) |
| C-10/OI-11 | Approved 2026-12-21 + B-11 queue rules | T00 records; `C10A`, `C10B`, `C10U` (Q-17 for UI); Q-15 remainder |
| C-11 | Waived/deferred | verified S25; `D14` deferred |
| C-12 | Deferred B-14 | `D10` external until integration/reconciliation confirmed |
| Plan/E2E priority 2026-12-22 | Recorded | T00; E2E policy in §5 |

### 7.4 Review findings RV-01…RV-13
| Finding | Resolution |
|---|---|
| RV-01 approved credit/netting blocked by score | `D08A1/A2/AU`, `D08B1/BU` split from `D08C`; classification Q-06 closed by B-02 |
| RV-02 decision ledger gaps | `T00` |
| RV-03 old D03/D06/D07 contradict C-01..C-03 | rescope in §2/§7; deferred cards D03B/D06C/D07C |
| RV-04 E2E mislabel | §5 evidence taxonomy; `Q01`, `E01` (prerequisite of every `*U` and `E02`–`E06`), `E02`…`E06` |
| RV-05 missing discovery features | tasks D01…D10 mapped |
| RV-06 F-03…F-07 open | `F01`…`F05` |
| RV-07 UX-B5 defects | `U01`…`U03` (depend on `E01`) |
| RV-08 tracker/prompt stale | `T01`, new tracker/plan/kickoff |
| RV-09 doc drift | `T01` |
| RV-10 S26 follow-ups | `S26B` deferred/backlog |
| RV-11 acceptance matrix gaps | `Q01`, `T01`, E-card acceptance updates |
| RV-12 verification note | review report; preserve honest evidence labels |
| RV-13 D11 verified | preserved; `E01` baseline journey covers it real-browser |

## 8. Deferred items register
| ID | Item | Reason | Unblock |
|---|---|---|---|
| D03A3 | Company-account deficit/surplus | OI-17/company-account contract | owner + P01 |
| D03B | Configurable deadline/reminders/Ganjineh calendar | C-03 keep current | owner reverses C-03 + OI-01 |
| D06C | Reversal-as-new-debt | C-02 keep current | owner reverses C-02 + P01/OI-17 |
| D07C | Creditor summary cumulative/remaining | C-01 keep current | owner reverses C-01 |
| D08C | Creditworthiness score | B-16 governance approved; formula/weights/min sample deferred | owner approves formula |
| D12 | Productization separation | post-pilot | D10/external contract |
| D13 | Auto-accept receipt policy | start manual; B-05 | Q-07 remainder + D05A2/D02B2 |
| D14 | NFR capacity validation | C-11 waiver | owner reopens |
| S26B | Release flags table, scoped activation, release UI | known S26 follow-up | backlog; not required for discovery |
| OI-02-alt | Alternative base for account introduction without declared amount | B-12 keep mandatory amount | owner approves a different rule |
| OI-22-formula | Score formula, weights, minimum sample, period | B-16 governance approved; formula deferred | owner approves D08C inputs |
| OI-24-retention | Retention schedule and additional export permissions | B-15 keep current controls | owner sets durations/permissions |
| OI-23-scope | Migration start date/data owner/reconciliation details | B-14 defer | integration/reconciliation confirmed |
| OI-19/20/21-add | Additional stop switches, recovery responsibilities, extra reports | B-18 later only if required | owner requests |
| P01 | Real Kimia contract, direct manual posting conflict, samples/access | B-19 pending external | P01 authorized |
| C-06-integration | Ganjineh users/calendar integration implementation | B-13 target architecture; local kept | authorized Ganjineh integration |

## 9. Owner approval and decision list
See `docs/review/2026-12-23-decision-list.md` (Revision 3.2). It separates documented rules (§1), approved owner decisions (§2), proposals (§3), genuinely unresolved decisions narrowed by B-01…B-19 (§4), answered questions removed from the list (§5), and deferred decisions kept out of the critical path (§6). **Plan approval (Q-00) is required before the next implementation session starts T00.** Until then all tracker tasks remain not started and the MVP history untouched.

## 10. Owner clarification pass B-01…B-19 — disposition summary

All 19 items were re-evaluated against `Settlement_Discovery_v0.9_FA.docx` (pages verified from the document) and recorded in `OWNER-DECISIONS.md` §D. No implementation was started.

| B | Documented/approved outcome | Remaining open | Task effect |
|---|---|---|---|
| B-01 | Kimia documented reference for documents/balances (p.22); no new internal ledger assumed authoritative | Q-03 remainder (final reconciliation authority/as-of) | `D08A1`/`D08B1` still blocked-owner, narrower |
| B-02 | Credit consumption rules (new debt ↑, repayment ↓, reservations/intros neutral, collection no re-apply, unknown not 0/unlimited) | none | `D08A2` classification gate satisfied; now blocked-prereq on `D08A1` |
| B-03 | Coefficient 4.331802, full precision, 2 decimals, 750 gold weight, preserve Ganjineh ID, similar no-proof → human review | Q-04 rounding rule only | `D01B` narrower; `D01C` depends on `D01B` |
| B-04 | Draft edit/reject before approval; preserve financial history | Q-05 post-approval/posting authority | `D01A` scope updated; `D01D` narrower |
| B-05 | Criteria by manager/order, max coverage min count, preview/manual/free-balance reruns, preserve prior | Q-07 numerical limits/thresholds only | `D02A/B1/B2/BU` narrower |
| B-06 | Expiry never auto-cancels/releases; authorized decision + in-flight check; link; late/excess review | Q-08 authority/evidence only | `D04A/B/U` narrower |
| B-07 | Readability/acceptance/posting/collection independent; no double effect; PAYA/SATNA preserved | Q-09 evidence/role/objection period | `D06A1/AU` narrower |
| B-08 | Partial by accepted amount; overpayment independent authorized; no auto offset | Q-10 options/decision authority | `D06B1/BU` narrower |
| B-09 | Preserve original; no debtor identity/internal info; six-field summary; existing controls until policy | Q-11 precise redaction policy | `D07A/U` narrower |
| B-10 | Free-portion manual netting, agreement+approval, introduced excluded, rows preserved | Q-12 agreement-evidence format only | `D08B1/BU` narrower |
| B-11 | Shared queue/exclusive/return/release/audit defined; sample table NOT approved | Q-14 roles/ceilings/warning duration | `D09A/B/U` narrower |
| B-12 | Preserve mandatory amount (p.10 fallback leaves obligations/due dates unresolved) | deferred alternative | `D03A1` unchanged, not blocked |
| B-13 | Ganjineh users/calendar target architecture; keep local until authorized integration; 18:00 fixed | Q-15 member-management details | `D10` external; no critical-path change |
| B-14 | Proposed migration scope; defer until integration/reconciliation confirmed | deferred | `D10` external |
| B-15 | Preserve originals/append-only; restrict access; no external AI/training without permission | retention/export deferred | no active card |
| B-16 | Score optional/transparent/no auto ceiling/no negative with insufficient history | formula deferred | `D08C` deferred |
| B-17 | WhatsApp removed including future capabilities; do not ask again | none | `T01` docs-only removal |
| B-18 | Preserve emergency-stop/recovery rules and D11; outage p.23; extras later only if required | deferred | no active card |
| B-19 | Real Kimia pending P01; mock preserved; no immediate access ask | external | P01 blocked |
