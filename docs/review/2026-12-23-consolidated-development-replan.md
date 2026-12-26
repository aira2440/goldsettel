# GoldSettle — Consolidated Development Replan — Revision 4.3 (2026-12-26; authentication workstream PENDING/DEFERRED; Phase 1B re-scoped to existing login/approval; Product Analytics workstream added PENDING/DEFERRED; base revision 4.2 and 3.9 content preserved below)

- **Revision 4.3 (2026-12-26, planning and documentation only — no application or test code changed; unrelated work in the working tree preserved):** owner decision recorded verbatim in `docs/review/discovery-v0.9/OWNER-DECISIONS.md` §O and `docs/review/2026-12-23-decision-list.md` rev 4.3 (base decisions preserved). **(1) Authentication deferred:** the new authentication model, username/password login, Owner recovery redesign and WebAuthn/Passkey implementation are **PENDING/DEFERRED** for a future authentication workstream — not done, not cancelled. Cards `C11A`, `C11S`, `C11U1`, `C11U5` are `deferred`; screens `S-16`, `S-17`, `S-18` are PENDING/DEFERRED (their visual approval of 2026-12-26 remains design history). Existing login (64-char static access key), existing authorization and the existing Telegram-based independent approval are preserved unchanged. Recorded decisions Q-27, Q-28 (Q-34), Q-33 and Q-35 Option B remain approved decisions for that future workstream; nothing is revoked and nothing is implemented now. **(2) Phase 1B re-scoped:** panel-based Telegram group/member/staff management requirements stay active. Active cards **`C11M`, `C11C`, `C11U3`, `C11D`, `C11E`, `C11U4`, `E07`** use the existing login/authorization, the existing config staff (`settings.Staff`) and the existing Telegram-based independent approval channel; dependencies on deferred authentication cards are removed (no replacement authentication mechanism, no security weakening, no automatic access grants). Staff account management (`C11B`, `C11U2`/S-16) remains an active requirement but is flagged **AUTH-DEP-1** for owner review (unavoidable dependency on the deferred authentication workstream); active sensitive actions keep the existing Telegram approval channel — flagged **AUTH-DEP-2**. **(3) Product Analytics added:** future workstream `PA1` Funnel Analysis, `PA2` Path Analysis, `PA3` Session Replay — all `deferred` (PENDING/DEFERRED); intended scope, privacy requirements and the separate design + implementation proposal requirement are recorded in tracker/plan; no development before explicit owner approval. **Tracker rev 4.3: 84 tasks — done 26, ready 6 (`D05A2`, `D08A1`, `D02A`, `D03A1`, `D07A`, `D09B`), blocked-owner 4 (`C11M`, `C11D` — revision 4.3 approval; `C11B`, `C11U2` — AUTH-DEP-1 owner review), blocked-prereq 26, blocked-external 1 (`D10`), deferred 21 (14 pre-existing + 4 authentication + 3 Product Analytics); open owner gates Q-15 and Q-26 only; next eligible `D05A2`; first active Phase 1B card once revision 4.3 is approved: `C11M`.** Plan approval of revision 4.3 is pending (plan approval is separate from visual approval); the Development Plan Review section of `docs/review/ui-design-2026-12-24/index.html` presents it for owner approval. No implementation started.


- **Date:** 2026-12-25 (revision 3.9)
- **Revision 3.9 (2026-12-25, planning and design artifacts only — no application or test code changed):** owner decisions recorded verbatim in `docs/review/discovery-v0.9/OWNER-DECISIONS.md` §J and `docs/review/2026-12-23-decision-list.md` rev 3.9:
  - **Q-03:** Kimia is the authoritative balance source; reconciliation is the Accountant's responsibility, or an authorized Manager if no Accountant is available; use the latest verified Kimia balance at the time of the operation; unknown balances are never treated as zero or unlimited. `EDGE-Q03-1` (meaning of "no Accountant available") flagged; do not widen Manager bypass.
  - **Q-07:** no new business limits on minimum payment amount, number of payers or rerun frequency for now; preserve positive-amount validation, free-balance capacity checks, duplicate prevention and existing financial safeguards.
  - **Q-08:** reallocation of an existing unpaid balance to another debtor is out of scope; `D04A`/`D04B`/`D04U` and screen `S-08` retired/deferred; E04 re-scoped to allocation→carry-over only; ordinary allocation and approved same-debtor carry-over preserved.
  - **Q-09:** receipt of a valid payment slip in the Telegram group constitutes payment after existing validation controls; if funds are not collected the Operator must report non-collection as soon as possible, by 18:00 Tehran on the same day; reconciliation/correction uses the existing approved accounting correction mechanism; no second financial effect and no assumed confirmed bank collection merely from the slip; audit history preserved; late-report edge `EDGE-Q09-1` and anchor-day edge `EDGE-Q09-2` flagged.
  - **Q-10:** overpayment creates a customer creditor balance approved by the Accountant (example 500M debt, 550M payment → 50M credited surplus); no automatic netting, invented refunds or changes to the credit ceiling.
  - **Q-11:** creditor-facing copy contains only the existing six approved fields (instruction ID, amount, bank date/time, status, bank name, tracking number); hide all personal/internal information including payer identity, source account/card, phone and Telegram group information; preserve original receipt securely; never send original media to the creditor.
  - **Q-12:** a valid payment slip is sufficient evidence of the agreement for manual netting; no additional separate agreement document required; preserve authorized approval, eligible free-portion checks, traceability and audit controls.
  - **Q-14:** no monetary authority ceilings or additional approvals solely because of transaction value; existing role permissions, independent approvals and security controls remain intact; a valid group payment slip is sufficient as payment evidence; Manager can configure the queue inactivity warning duration.
  - **Q-22:** allocate a receipt to the customer's closest outstanding obligation by amount; recalculate using the remaining receipt amount at each step; apply only up to the obligation's outstanding balance; equal amount distance → older obligation (debts 300/500/200 + receipt 600 → settle 500 first, then 100 to the 200 debt); preserve same-customer scope, duplicate prevention and human review of genuinely ambiguous receipt identity.
  - **Q-24:** approved allocation criteria are earlier due date, urgency and minimum number of payments, priority order configurable by the Manager; equivalent results → oldest request; preserve maximum coverage, preview/manual adjustment and existing capacity safeguards; explicit definitions and deterministic technical tie-breaks; no creditworthiness score.
  - **Q-25:** carry-over to the next working day does not reset or erase the original overdue status; preserve original due date/history and track next-day execution separately.
  - **Q-23 (approved 2026-12-25, rev 3.8):** initial obligation due on the same day as trade approval at 18:00 Asia/Tehran; preserve existing approved cutoff, holiday and after-cutoff rules; do not invent missing edge-case policy.
- **Status:** revision 3.1 applied the owner clarification pass B-01…B-19; revision 3.2 applied Q01 findings; Q-00 plan approval granted 2026-12-23 (`planApproved: true`). Revisions 3.3–3.8 recorded Q-03 partial, Q-02, Q-17 UI approval, Q-04 Half-up (withdrawn by Q-21), Q-21 Definition B, Q-05 approved-trade immutability and Q-23. Revision 3.9 reconciles all new decisions across roadmap, tracker, task cards, UI specs/plan/design pack, traceability, decision list, AGENTS.md and kickoff prompt. No implementation started.
- **Primary requirements source:** `Settlement_Discovery_v0.9_FA.docx` (draft v0.9, BR-01…BR-24, OI-01…OI-27). Owner decisions override it.
- **Binding companion files:** `docs/review/2026-12-23-task-breakdown.md` (rev 3.9), `docs/review/2026-12-23-decision-list.md` (rev 3.9), `docs/review/2026-12-23-task-tracker.json` (rev 3.9, 68 tasks, authoritative), `docs/review/2026-12-23-kickoff-prompt.md` (rev 3.9), `docs/review/2026-12-23-ui-specs.md` (rev 1.0 + amendments through 2026-12-25b), `docs/review/2026-12-24-q17-ui-implementation-plan.md`, `docs/review/ui-design-2026-12-24/`, `docs/review/2026-12-23-requirements-traceability.md` (rev 3.9).
- **Historical files preserved (not edited, not used for new selection):** MVP `progress.json` (32/32 done), `tasks/Acceptance.csv`, `tasks/S01…S26.md`, `handoffs/S*.md`, `docs/review/mockup-b/progress.json`, `docs/review/discovery-v0.9/progress.json`, `docs/review/2026-12-22-discovery-v0.9-sonnet-replan.md`.
- **Code baseline:** `main` at `cbe95f8f6f2e75ae8d08298d19934e389dba1210` (rev 3.8 planning commit; remote verified; implementation code unchanged since D01B `3c9d0407803888460853e0f350123de2bcb17ea1`); schema v16 (`RuntimeStore.CurrentSchemaVersion = 16`; D01C will bump 16→17); MVP 32/32 done, S26 done, UX-B1…B6 done, UI-DATE-FA done, D11 done; **T00, T01, Q01, E01, F01–F05, U01–U03, C10A, C10B, C10U, UXC1–UXC5, D01A, D01B done**; real E2E harness `tests/e2e-real/` present. **Ready: D01C, D07A, D09B; next eligible D01C.**

- **Revision 4.2 (2026-12-26, planning and design only — no application or test code changed; D05A1 worktree preserved):** owner reconciliation of revision 4.1 recorded in `OWNER-DECISIONS.md` §M and `docs/review/2026-12-26-group-staff-access-replan.md` §7: **Q-34 APPROVED** (Owner recovery codes + fail-closed legacy-key policy, §7.2); **Q-35 APPROVED as Option B WebAuthn/Passkey** (§7.3; all required different-actor approvals preserved; existing Telegram `/approve` optional compatibility; no password re-entry — Q-29 rejected); **Q-36 APPROVED as revised** (§7.4; each customer may have only **one active connected Telegram group**; PostgreSQL `IX_Channels_CustomerId` **UNIQUE preserved**; application + UI enforcement; conflict detection + explicit resolution with `ArchivedGroups` archive and audit; no silent delete/discard; **`C11M` re-scoped** to enforcement/conflict/archive — no index migration; the rev 4.1 multi-group migration proposal is retired). **`D05A1` was completed and pushed before Phase 1B started** (D05A1 DONE 2026-12-26 (commit `9e4561a33dadca2aae951eaa0821e0cae4cc7b2b`; SHA record `e6419853f83782ba29d05d9b0592255eed83809e`, verified on origin/main)), satisfying the `C11A`/`C11M` dependency; **`D05A2` is ready and next eligible**; Phase 1B is ordered immediately after `D05A1` and before `D05A2`/`D05U`, starting with `C11A` once revision 4.2 is approved. Screens **S-14…S-18 were APPROVED by the owner 2026-12-26** («new prototypes are approved»; OWNER-DECISIONS.md §N; ui-specs.md §18 — design-only visual approval); UI cards `C11U1`/`C11U5`/`C11U2`/`C11U3`/`C11U4` are now `blocked-prereq` on backend dependencies; revision 4.2 approval itself remains pending. Tracker rev 4.2: **81 tasks** — done 26 (25 + `D05A1`), ready 6 (`D05A2`, `D08A1`, `D02A`, `D03A1`, `D07A`, `D09B`), blocked-owner 2 (`C11A`, `C11M` — revision 4.2 approval pending), blocked-prereq 32, blocked-external 1 (`D10`), deferred 14; open owner gates **Q-15 remainder and Q-26 only**; next eligible **`D05A2`**. No implementation started by this planning session (`D05A1` was completed by its own session and pushed).

- **Revision 4.1 (2026-12-26, planning and design only — no application or test code changed; D05A1 worktree preserved):** owner reconciliation of revision 4.0 recorded in `OWNER-DECISIONS.md` §L and `docs/review/2026-12-26-group-staff-access-replan.md` §7: **Q-27, Q-31, Q-32, Q-33 APPROVED**; **Q-28, Q-30 APPROVED CONDITIONALLY** with conditions defined in replan §7.2 (secure Owner recovery codes + fail-closed legacy access key migration/revocation policy; confirmation gate **Q-34**) and §7.4 (lossless PostgreSQL multi-group migration; confirmation gate **Q-36**, new card `C11M`); **Q-29 NOT APPROVED** (re-entering the same password is not independent approval; existing Telegram approval retained unchanged until a replacement is explicitly approved; alternatives with practical examples in replan §7.3; selection gate **Q-35**). Screens S-14…S-18 remain pending visual approval. Tracker rev 4.1: **81 tasks** (+`C11M`) — done 25, ready 6 unchanged (`D05A1`, `D08A1`, `D02A`, `D03A1`, `D07A`, `D09B`), blocked-owner 11, blocked-prereq 24, blocked-external 1 (`D10`), deferred 14; open gates Q-15, Q-26, Q-34, Q-35, Q-36. No implementation started.

- **Revision 4.0 (2026-12-26, planning and design only — no application or test code changed; D05A1 worktree preserved):** owner requirement for Telegram group & user management from the web panel (username/password panel login; staff/user management highest priority; panel-only operation with no Telegram needed; Sonnet-ready cards) delivered in `docs/review/2026-12-26-group-staff-access-replan.md`. New **Phase 1B** cards `C11A`, `C11S`, `C11B`, `C11U1`, `C11U5`, `C11U2`, `C11C`, `C11U3`, `C11D`, `C11E`, `C11U4`, `E07` inserted in order after `D01D` and before `D01DU`/`D05A1`; new tasks are **blocked-owner** pending owner approval of the revision, screens `S-14`…`S-18` and open gates `Q-27`…`Q-33`. Tracker rev 4.0: 80 tasks — done 25, ready 6 (unchanged: `D05A1`, `D08A1`, `D02A`, `D03A1`, `D07A`, `D09B`), blocked-owner 12 (new), blocked-prereq 22, blocked-external 1 (`D10`), deferred 14. Once approved, `C11A` is first eligible (before `D05A1`). Existing decisions/scope unchanged; `D10`/Q-15/Q-26 remain open/external; real Kimia P01 blocked.

## 0. Authoritative rules and AGENTS reconciliation

1. **Authoritative execution order** = §2 of this file and the `order` array in `docs/review/2026-12-23-task-tracker.json`. Where any other document disagrees, this revision wins. The old discovery `progress.json` is historical only; a fresh session given “Do next task” reads this plan/tracker and selects the first `ready` card in tracker order — currently **D01C**, not the legacy MVP tracker.
2. **AGENTS.md** contains the section “Review-informed post-MVP workstream” pointing to these files and freezing MVP history. A fresh session reads `AGENTS.md` and this plan; it does not use the old kickoff prompt or old D-card tracker for selection.
3. **One task = one session = one handoff = one commit + push.** Select exactly one `ready` task from the tracker. A task is `ready` only if every `dependsOn` is `done`, its owner/UI gate is recorded, and the plan is approved. Blocked/deferred tasks are never started. Retired tasks (`D04A`, `D04B`, `D04U`, `D09A`, `D01DU`) are `deferred` with `dependsOn: []` and are not counted as required development.
4. **Per-task gates** are stored inside each tracker task, never in a shared gate object: `G0` owner/UI gate (quote + date, or `n/a`), `G1` server build clean (web build when web changed), `G2` L2 real host/API + disposable PostgreSQL + mock Kimia/fake Telegram/fake clock, `G3` real browser→API→PostgreSQL E2E (Playwright/Chromium against real compiled panel and real API host backed by disposable PostgreSQL; no `/api/**` interception) for every changed screen and critical journey, `G4` regression full backend suite + affected UI scripts, `G5` graphify regenerated + `--check` OK, `G6` synthetic/mock safety (no secrets/customer data/production writes/non-loopback network), `G7` Persian handoff with real output + tracker update + commit + push + verified remote SHA. Shared gate evidence must never be reused.
5. **Do not invent policy.** Only owner decisions in `OWNER-DECISIONS.md`/decision-list apply. Anything marked «پیشنهاد» in the discovery draft is not approved. Flagged edges `EDGE-Q03-1`, `EDGE-Q09-1`, `EDGE-Q09-2` must stop/report when encountered.
6. **Preserved verified behaviour:** integer IRR internally; explicit toman display; string IDs retaining leading zeros; Asia/Tehran dates; **fixed 18:00 Tehran cutoff (C-03 keep current)**; six-field creditor summary allowlist (C-01 keep current); Kimia correction-pair non-payment (C-02 keep current); strict structured text templates + policy preview/approval, voice as evidence only (C-04 keep current); independent Telegram private approval for sensitive actions (fail-closed); append-only financial/audit history; capacity rule (reserved + posted ≤ free capacity both sides, never double-count, never release under uncertainty); lookup-before-retry; opaque two-reference Kimia contract; **debt-increasing operations must never bypass approved shared credit-ceiling controls**.
7. **Real Kimia integration remains P01, blocked.** Mock-only applies to all tasks. Synthetic data and disposable infrastructure only. Real Ganjineh integration remains blocked; Q-15 and Q-26 remain open.
8. **Schema changes:** append trailing optional parameters to `SecurityProjection` (`server/Authorization.cs`), thread through `RuntimeStore`/`TransactionalStore` (`Restore`/`Save`/`LegacyStage.Import`), bump `CurrentSchemaVersion`, add forward-migration/restart test. Never reorder existing fields.
9. **Commit/push:** AGENTS step 6 is mandatory. Verify remote SHA and handoff visibility; if push fails, task remains open with exact state.
10. **Graphify:** every coding session runs `python scripts/code_graph.py` before editing, again after final source edit/tests, then `--check`. Documentation-only tasks do not require regeneration.

## 1. Final roadmap

| Phase | Theme | Tasks (authoritative order) | Entry gate |
|---|---|---|---|
| 0 | Truth & governance | `T00`, `T01` | Owner approves revision 3 — done |
| 1 | Safe remediation + evidence infrastructure | `Q01`, `E01`, `F01`…`F05`, `U01`…`U03`, `C10A`, `C10B`, `C10U`, `UXC1`…`UXC5` | **done 2026-12-24/25**; F-08 deferred, real Kimia pending |
| **1B** | **Panel Telegram group/member/staff management (owner 2026-12-26; re-scoped revision 4.3 — authentication deferred)** | **Active:** `C11M`, `C11C`, `C11U3`, `C11D`, `C11E`, `C11U4`, `E07` (existing login/authorization, existing config staff, existing Telegram-based independent approval). **Pending authentication dependency (AUTH-DEP-1):** `C11B`, `C11U2`. **PENDING/DEFERRED authentication workstream (not done, not cancelled):** `C11A`, `C11S`, `C11U1`, `C11U5`; screens `S-16`, `S-17`, `S-18` | `D05A1` done 2026-12-26 (`9e4561a`; SHA record `e641985`); Q-30/Q-36 revised and Q-31/Q-32 approved; S-14/S-15 visually approved 2026-12-26 (layout unchanged; rev 4.3 wording uses the existing Telegram-based independent approval and existing config staff); **owner approval of revision 4.3 pending** (`C11M`, `C11D` blocked-owner on it); Q-27/Q-28 (Q-34)/Q-35 Option B remain recorded for the deferred authentication workstream |
| 2 | Trade / obligation foundation | `D01A`, `D01B`, `D01C`, `D01U`, `D01D` | `D01A` done; `D01B` done 2026-12-25 (Q-21 Definition B); **`D01C` ready** (Q-23 approved 2026-12-25; deps D01A+D01B done); `D01U`/`D01D` blocked-prereq on `D01C` (Q-05/Q-17/Q-23/Q-21 approved); `D01DU`/S-13 retired by Q-05 |
| 3 | Credit & netting | `D08A1`, `D08A2`, `D08AU`, `D08B1`, `D08BU` | `D01C`; Q-03, Q-12 approved 2026-12-25; B-02 classification |
| 4 | Receipt multi-obligation | `D05A1`, `D05A2`, `D05U` | `D01C`; Q-22 approved 2026-12-25 |
| 5 | Allocation v2 | `D02A`, `D02B1`, `D02B2`, `D02BU` | `D01C`; Q-07, Q-24 approved 2026-12-25 |
| 6 | End-of-day operations | `D03A1`, `D03A2`, `D03U` | `D01C`, `D02B1`; Q-25 approved 2026-12-25; `D04A`/`D04B`/`D04U` retired by Q-08 |
| 7 | Collection & surplus | `D06A1`, `D06AU`, `D06B1`, `D06BU` | `D01C`, `D05A2`; Q-09, Q-10 approved 2026-12-25 |
| 8 | Masking & queue warning | `D07A`, `D07U`, `D09B`, `D09U` | Q-11, Q-14 approved 2026-12-25; `D07A`/`D09B` ready; `D09A` retired by Q-14 |
| 9 | Cross-workstream real E2E acceptance | `E02`, `E03`, `E04`, `E05`, `E06` | Feature cards done; harness `E01` done; E04/E06 re-scoped by Q-08/Q-14 |
| 10 | Ganjineh / external | `D10` | External contract + Q-15/Q-26; real Ganjineh and real Kimia P01 blocked |
| Deferred / retired | Kept-current conflicts, waivers, backlog, retired cards/screens | `D03A3`, `D03B`, `D06C`, `D07C`, `D08C`, `D12`, `D13`, `D14`, `S26B`, `D01DU` (Q-05), `D04A`, `D04B`, `D04U`, `D09A` (Q-08/Q-14) | see §8 |
| Future — Authentication (PENDING/DEFERRED) | Deferred authentication workstream (not done, not cancelled) | `C11A`, `C11S`, `C11U1`, `C11U5`; screens `S-16`, `S-17`, `S-18` | **PENDING/DEFERRED 2026-12-26** — existing login (static access key), authorization and Telegram-based independent approval preserved; future workstream requires a separate design + implementation proposal and explicit owner approval |
| Future — Product Analytics (PENDING/DEFERRED) | Future Product Analytics workstream | `PA1` Funnel Analysis, `PA2` Path Analysis, `PA3` Session Replay | **PENDING/DEFERRED 2026-12-26** — intended scope, privacy requirements and a separate design + implementation proposal are required before development; no implementation |

All UI cards (`*U`) have **Q-17 approved 2026-12-24 (S-01–S-13, design-only)** and `E01` done; they remain blocked only by backend dependencies/other gates. `S-13`/`D01DU` retired by Q-05; `S-08`/`D04U` retired by Q-08; `S-09`, `S-10`, `S-11`, `S-12` re-scoped by Q-09/Q-10/Q-11/Q-14; `S-03`…`S-07` updated by Q-03/Q-12/Q-22/Q-24/Q-07/Q-25. No retired scope is counted as required development.

## 2. Authoritative execution order and readiness

Order is exactly the tracker `order` array (reconciled 2026-12-25, revision 3.9). Status values: `done`, `ready`, `blocked-owner` (open owner/UI gate), `blocked-prereq` (unmet dependency), `blocked-external`, `deferred`. **Current counts: 68 tasks — done 22 (`T00`, `T01`, `Q01`, `E01`, `F01`–`F05`, `U01`–`U03`, `C10A`, `C10B`, `C10U`, `UXC1`–`UXC5`, `D01A`, `D01B`), ready 3 (`D01C`, `D07A`, `D09B`), blocked-owner 0, blocked-prereq 28, blocked-external 1 (`D10`), deferred 14 (`D01DU`, `D04A`, `D04B`, `D04U`, `D09A`, `D03A3`, `D03B`, `D06C`, `D07C`, `D08C`, `D12`, `D13`, `D14`, `S26B`). Next eligible in order: `D01C`.** No owner gate remains open on any active task; Q-15 and Q-26 remain open only for external `D10`. Deferred tasks are not listed in the active table below; they remain in tracker `order`/`tasks`.

| # | ID | Title | dependsOn | Owner/UI gate / notes | Status (rev 3.9) |
|---|---|---|---|---|---|
| 1 | T00 | Record existing + new decisions; activate tracker | — | Q-00 plan approval | done |
| 2 | T01 | Doc/README/stale-prompt reconciliation | T00 | — | done |
| 3 | Q01 | BR/OI/decision/finding → task/evidence register | T00 | — | done |
| 4 | E01 | Real browser→API→PG E2E harness + baseline journey | T00 | plan approval | done |
| 5 | F01 | F-03: read-only GET / RecoveryHeld | T00 | Q-02 approved 2026-12-24 | done |
| 6 | F02 | F-04: contiguous ID validation | T00 | Q-02 approved 2026-12-24 | done |
| 7 | F03 | F-05: Telegram unauthorized-write throttle | T00 | Q-02 approved 2026-12-24 | done |
| 8 | F04 | F-06: constant-time owner code | T00 | Q-02 approved 2026-12-24 | done |
| 9 | F05 | F-07: injected clock in AddOfflineSample | T00 | Q-02 approved 2026-12-24 | done |
| 10 | U01 | CustomerApp labels `successful`/`corrected` | T00, E01 | plan approval | done |
| 11 | U02 | CustomerApp min/max Persian digits | T00, E01 | plan approval | done |
| 12 | U03 | Persistent manager-policy confirmation | T00, E01 | plan approval | done |
| 13 | C10A | Member observation model + chat_member intake + /member enrollment fallback | T00 | plan approval | done |
| 14 | C10B | Owner/operator member APIs + leave flag/notification + restricted role | C10A | C-10/OI-11 baseline; Q-15 detail not decided | done |
| 15 | C10U | Member picker + operator leave notification UI | C10B, E01 | Q-17 approved (S-01/S-01b) | done |
| 16 | UXC1 | Login full composition, access-state UX and owner visual acceptance | T00, E01 | mockup-B baseline + owner visual acceptance | done |
| 17 | UXC2 | Dashboard nav active state, metric balance and period action layout | T00, E01 | mockup-B baseline | done |
| 18 | UXC3 | Customer and dossier filter grid alignment | T00, E01 | mockup-B baseline | done |
| 19 | UXC4 | Typography, page container, base elements and reduced motion | T00, E01 | mockup-B baseline | done |
| 20 | UXC5 | Action button variants and Persian label coverage | T00, E01 | mockup-B baseline | done |
| 21 | D01A | Trade registration/approval (no obligation/posting) | T00 | plan approval | done |
| 22 | D01B | Moznea valuation | D01A | Q-21 Definition B (customer-favorable; moznea-v2) | done 2026-12-25 |
| 23 | D01C | Obligation creation + mock-Kimia trade posting | D01A, D01B | **Q-23 approved 2026-12-25** (due same Tehran day 18:00; preserve cutoff/holiday/after-cutoff; no invented edge policy); Q-21 resolved via D01B | **ready (first eligible)** |
| 24 | D01U | Trade registry, approval, valuation, obligation and mock posting UI (S-02) | D01C, E01 | Q-17 S-02; Q-21; Q-05/Q-23 approved | blocked-prereq |
| 25 | D01D | Approved-trade immutability enforcement (API) | D01C | Q-05 approved | blocked-prereq |
| 26 | D01DU | Post-approval trade amendment/cancel UI (S-13) — **RETIRED by Q-05** | — | retired/deferred; history only | deferred |
| 27 | D05A1 | Multi-obligation share model and Q-22 closest-amount matching | D01C | **Q-22 approved 2026-12-25** (closest amount, remaining recalculation, cap at outstanding, tie older; 300/500/200+600 → 500 then 100) | blocked-prereq |
| 28 | D05A2 | Multi-obligation posting, recheck and duplicate guards | D05A1 | Q-22 via D05A1 | blocked-prereq |
| 29 | D05U | Multi-obligation shares UI (S-05) | D05A2, E01 | Q-17 S-05; Q-22 | blocked-prereq |
| 30 | D08A1 | Credit ceiling config + Kimia-authoritative balance API | D01C | **Q-03 approved 2026-12-25** (Kimia authoritative; reconciliation Accountant or Manager if no Accountant; latest verified balance at operation; unknown never 0/unlimited; `EDGE-Q03-1`) | blocked-prereq |
| 31 | D08A2 | Credit enforcement (debt-increasing vs debt-reducing) | D08A1 | B-02 approved; Q-03 | blocked-prereq |
| 32 | D08AU | Credit dossier UI (S-03) | D08A2, E01 | Q-17 S-03; Q-03 | blocked-prereq |
| 33 | D08B1 | Manual free-portion netting backend | D01C, D08A1 | **Q-12 approved 2026-12-25** (valid payment slip sufficient agreement evidence; no separate document) | blocked-prereq |
| 34 | D08BU | Netting UI (S-04) | D08B1, E01 | Q-17 S-04; Q-12 | blocked-prereq |
| 35 | D02A | Allocation criteria settings + preview reasons | D01C | **Q-07/Q-24 approved 2026-12-25** (three criteria, manager order, oldest request tie-break, no score, no new limits) | blocked-prereq |
| 36 | D02B1 | Bipartite planner backend | D02A | Q-03/Q-07/Q-24 | blocked-prereq |
| 37 | D02B2 | Preview manual edit, stale versions, free-balance re-run | D02B1 | Q-07/Q-24 | blocked-prereq |
| 38 | D02BU | Allocation preview/edit UI (S-06) | D02B2, E01 | Q-17 S-06; Q-03/Q-07/Q-24 | blocked-prereq |
| 39 | D03A1 | Carry-over selection backend | D01C | **Q-25 approved 2026-12-25** (original overdue/due/history preserved; next-day execution separate) | blocked-prereq |
| 40 | D03A2 | Next-day allocation run | D03A1, D02B1 | Q-25 + Q-24/Q-03 | blocked-prereq |
| 41 | D03U | Carry-over UI (S-07) | D03A2, E01 | Q-17 S-07; Q-25 | blocked-prereq |
| 42 | D04A | Reallocation proposal/auth/in-flight check — **RETIRED by Q-08** | — | out of scope; deferred | deferred |
| 43 | D04B | Reallocation execution/link/over-collection/concurrency — **RETIRED by Q-08** | — | out of scope; deferred | deferred |
| 44 | D04U | Reallocation UI (S-08) — **RETIRED by Q-08** | — | S-08 retired; deferred | deferred |
| 45 | D06A1 | Non-collection report, reconciliation and correction backend | D01C, D05A2 | **Q-09 approved 2026-12-25** (valid slip = payment; Operator reports non-collection by 18:00 Tehran same day; existing correction; no second effect; `EDGE-Q09-1`/`EDGE-Q09-2`) | blocked-prereq |
| 46 | D06AU | Non-collection report/reconciliation UI (S-09) | D06A1, E01 | Q-17 S-09; Q-09 | blocked-prereq |
| 47 | D06B1 | Customer creditor balance backend | D01C, D05A2 | **Q-10 approved 2026-12-25** (Accountant-approved creditor balance; 500+550→50; no auto-net/refund/ceiling change) | blocked-prereq |
| 48 | D06BU | Creditor balance UI (S-10) | D06B1, E01 | Q-17 S-10; Q-10 | blocked-prereq |
| 49 | D07A | Six-field creditor copy guard/verification backend | — | **Q-11 approved 2026-12-25** (six fields only; hide personal/internal; preserve original; never send original media) | **ready** |
| 50 | D07U | Six-field creditor copy preview UI (S-11) | D07A, E01 | Q-17 S-11; Q-11 | blocked-prereq |
| 51 | D09A | Value-based authority ceilings & value-based second approval — **RETIRED by Q-14** | — | no monetary ceilings/value-based approvals; deferred | deferred |
| 52 | D09B | Queue inactivity warning duration backend | — | **Q-14 approved 2026-12-25** (Manager configures warning duration) | **ready** |
| 53 | D09U | Queue warning settings/audit UI (S-12) | D09B, E01 | Q-17 S-12; Q-14 | blocked-prereq |
| 54 | D10 | Ganjineh adapters/identity/migration | D01C | external + Q-15 remainder + Q-26; real Ganjineh blocked; mock Kimia only | blocked-external |
| 55 | E02 | XE2E: trade→obligation→credit→settlement | D01C, D08A2, D05A2, D08AU, D01U, E01 | Q-03/Q-22/Q-23/Q-24 | blocked-prereq |
| 56 | E03 | XE2E: over-ceiling customer can still repay | D08A2, E01 | B-02/Q-03 | blocked-prereq |
| 57 | E04 | XE2E: allocation v2→same-debtor carry-over (re-scoped Q-08) | D02B2, D03A2, D02BU, D03U, E01 | Q-07/Q-24/Q-25; no reallocation | blocked-prereq |
| 58 | E05 | XE2E: receipt→multi-obligation→non-collection correction→creditor balance/masking | D05A2, D06A1, D06B1, D07A, D05U, D06AU, D06BU, D07U, E01 | Q-09/Q-10/Q-11/Q-22 | blocked-prereq |
| 59 | E06 | XE2E: queue warning/existing approvals + S26 release regression (re-scoped Q-14) | D09B, D09U, E01 | Q-14; no value-based second approval | blocked-prereq |

### 2.1 Readiness rules and key resolutions
- **D01C ready — Q-23 approved 2026-12-25:** `Obligation.Due = TehranClock.Day(Trade.ApprovedAt)`; due instant `TehranClock.At(Due, TehranClock.Cutoff)` = 18:00 Asia/Tehran; no due input/override/creation-date fallback/next-day rollover; existing C-03 cutoff, explicit close-days/operator-review handling and after-cutoff/boundary/late/post-close/allocation/dispatch rules unchanged; missing edge cases stop and report.
- **D07A ready (no dependency) — Q-11:** existing `SettlementSummary(InstructionId, Amount, BankTime, Status, Bank, Tracking)` already matches the six-field policy; D07A verifies/guards the allowlist and original-receipt preservation; no policy selector; no cumulative/remaining (C-01).
- **D09B ready (no dependency) — Q-14:** Manager configures queue inactivity warning duration (`WarningMinutes`); advisory warning/escalation audit only; no monetary ceiling or value-based approval; no default duration invented (null disables until Manager configures).
- **D08A1** (`blocked-prereq` on `D01C`): Kimia authoritative balance via `ManagerPolicies.ReadBalance`; reconciliation Accountant or authorized Manager only if no Accountant available (`EDGE-Q03-1`); unknown/stale/unavailable never 0/unlimited.
- **D08B1** (`blocked-prereq` on `D01C`, `D08A1`): Q-12 closed — payment-slip reference is sufficient agreement evidence (no separate document); free-portion checks, approval, traceability/audit preserved.
- **D02A** (`blocked-prereq` on `D01C`): Q-07 closed (existing `ReceiveLimits` and safeguards preserved; no new limits) and Q-24 closed — only EarlierDueDate, Urgency, MinimumNumberOfPayments; Manager order; equivalent → oldest request; deterministic tie-breaks; no score.
- **D03A1** (`blocked-prereq` on `D01C`): Q-25 closed — original due/overdue/history preserved; `NextDayExecution` tracked separately; no reallocation (Q-08).
- **D06A1** (`blocked-prereq` on `D01C`, `D05A2`): Q-09 closed — valid group slip = payment; Operator non-collection report by 18:00 Tehran same day; use existing `QueueCorrection`/`Correct`; no second financial effect; late-report `EDGE-Q09-1` flagged/review; anchor `EDGE-Q09-2` flagged; no positive collection confirmation/objection period invented.
- **D06B1** (`blocked-prereq` on `D01C`, `D05A2`): Q-10 closed — Accountant-approved customer creditor balance; 500M debt + 550M payment → 50M credited; no automatic netting/refund/disposition/credit-ceiling change.
- **D04A/D04B/D04U deferred; D09A deferred:** retired by Q-08/Q-14; `dependsOn: []`; no E2E/cards to build; not counted required development.
- **E04/E06 re-scoped:** E04 tests allocation→same-debtor carry-over only (no reallocation/over-collection); E06 tests queue inactivity warning + existing role permissions/independent approvals + S26 release regression (no above-ceiling second approval).
- **D10 blocked-external:** Q-15 and Q-26 remain open; real Ganjineh blocked; real Kimia P01 pending; mock Kimia only.
- **`E01` done** and prerequisite of every `*U` card and E02–E06. No fixture-intercepted test may satisfy `G3`; L3-real browser→API→PostgreSQL is mandatory for changed screens/critical journeys.
- **C10A→C10B→C10U** implement approved C-10/OI-11 baseline; Q-15 detail remains for D10; no auto-revoke; bot admin not required.

### 2.2 Revision 4.2 Phase 1B order (2026-12-26)

Authoritative order for the new workstream — **inserted immediately after `D05A1` and before `D05A2`/`D05U`**; `D05A1` was completed and pushed before Phase 1B started (`9e4561a`; SHA record `e641985`), so `D05A2` is now the next eligible implementation task: `D01D` → `D01DU` → `D05A1` → `C11A` → `C11S` → `C11B` → `C11U1` → `C11U5` → `C11U2` → `C11M` → `C11C` → `C11U3` → `C11D` → `C11E` → `C11U4` → `E07` → `D05A2` → `D05U` (13 Phase 1B cards). Gate status after revision 4.2 reconciliation: **Q-27, Q-28, Q-30, Q-31, Q-32, Q-33, Q-34 approved**; **Q-35 approved as Option B WebAuthn/Passkey** (all required different-actor approvals preserved; existing Telegram `/approve` optional compatibility; no password re-entry — Q-29 rejected); **Q-36 approved as revised** (one active connected Telegram group per customer; PostgreSQL `IX_Channels_CustomerId` UNIQUE preserved; application + UI enforcement; conflict detection + explicit resolution with archive, no silent delete/discard; `C11M` re-scoped, rev 4.1 multi-group migration retired); screens **S-14…S-18 APPROVED by the owner 2026-12-26** («new prototypes are approved»; OWNER-DECISIONS.md §N; ui-specs.md §18). Statuses: done 26 (25 + `D05A1`); `ready` 6 (`D05A2`, `D08A1`, `D02A`, `D03A1`, `D07A`, `D09B`); `blocked-owner` 2 (`C11A`, `C11M` — revision 4.2 approval pending only); `blocked-prereq` 32 (existing 21 + `C11S`, `C11B`, `C11C`, `C11D`, `C11E`, `E07` + the five UI cards `C11U1`, `C11U5`, `C11U2`, `C11U3`, `C11U4` — screens approved 2026-12-26); `blocked-external` 1 (`D10`); `deferred` 14. Next eligible in order: `D05A2`; first Phase 1B card once revision 4.2 is approved: `C11A`. Full contracts, records/routes, conflict/archive tests, boundaries, E2E and rollback are in `docs/review/2026-12-26-group-staff-access-replan.md` §7–§9 and `docs/review/2026-12-23-task-breakdown.md` Phase 1B.

### 2.3 Revision 4.3 active Phase 1B order, deferred authentication and Product Analytics (2026-12-26)

**Active Phase 1B execution order (authoritative tracker `order` after `D05A1`):** `C11M` → `C11C` → `C11U3` → `C11D` → `C11E` → `C11U4` → `E07` → (`C11B`, `C11U2` pending owner review AUTH-DEP-1) → `D05A2` → `D05U` → … . `C11M` and `C11D` have their dependencies satisfied and are `blocked-owner` on owner approval of revision 4.3 only; `C11C` depends on `C11M`; `C11U3` depends on `C11C`, `E01`; `C11E` depends on `C11D`; `C11U4` depends on `C11E`, `E01`; `E07` depends on `C11U3`, `C11U4`, `E01`.

| Task | Active scope (revision 4.3) | dependsOn | Gate / status |
|---|---|---|---|
| `C11M` | Single active Telegram group per customer enforcement + read-only conflict detection + explicit archive resolution (PostgreSQL `IX_Channels_CustomerId` UNIQUE preserved; existing Telegram-based independent approval) | `D05A1` (done) | Q-30/Q-36 approved; **blocked-owner — revision 4.3 approval** |
| `C11C` | Passive chat discovery + panel group binding/inventory using existing Telegram-based independent approval; single-active rule | `C11M` | Q-30/Q-36 approved; blocked-prereq |
| `C11U3` | S-14 groups & customer association UI — existing Telegram approval prompt, one active group, conflict panel, archive note | `C11C`, `E01` | Q-36 approved; S-14 approved 2026-12-26 (rev 4.3 wording = existing Telegram approval); blocked-prereq |
| `C11D` | Member identity classification + three-plane access read model from existing config staff (`settings.Staff`), representatives, customers and read-only app status; no StaffDirectory | `C10B` (done) | Q-31/Q-32/Q-33 approved; **blocked-owner — revision 4.3 approval** |
| `C11E` | Member access actions backend (member-scoped representative grant/revoke via existing `WithCustomerApproval` Telegram approval; permission catalog; conflict guard); panel-account creation deferred (AUTH-DEP-1) | `C11D` | Q-31 approved; blocked-prereq |
| `C11U4` | S-15 member identity & three-plane access UI — existing Telegram approval flow; web-panel plane shows existing config staff link/role only; no create-panel-account action | `C11E`, `E01` | Q-31/Q-32 approved; S-15 approved 2026-12-26 (rev 4.3 wording = existing Telegram approval/config staff); blocked-prereq |
| `E07` | XE2E-06 group/member three-plane access journey + regressions (re-scoped: existing static-key login, existing Telegram approval, existing config staff; no username/password, recovery, WebAuthn/Passkey, staff account creation) | `C11U3`, `C11U4`, `E01` | revision 4.3 approval; blocked-prereq |
| `C11B` | Staff management API (accounts, credentials, Manager scope, legacy-key migration/revocation) — **active requirement, flagged AUTH-DEP-1** | `C11A`, `C11S` (both deferred) | **blocked-owner — AUTH-DEP-1 owner review** (unavoidable dependency on deferred authentication) |
| `C11U2` | S-16 staff/user management + legacy keys + recovery codes/passkey UI — **active requirement, flagged AUTH-DEP-1** | `C11B`, `C11U5`, `E01` | **blocked-owner — AUTH-DEP-1 owner review**; S-16 visual approval kept as design history |

**Deferred authentication workstream (PENDING/DEFERRED — not done, not cancelled):** `C11A` (staff directory, username/password sessions, Owner recovery, legacy-key policy), `C11S` (WebAuthn/Passkey in-panel approval), `C11U1` (S-17 login UI), `C11U5` (S-18 approval modal) — all `deferred`, no implementation. Existing login (64-char static access key), authorization and Telegram-based independent approval remain in force. Q-27/Q-28 (Q-34)/Q-33/Q-35 Option B stay recorded approved decisions for the future workstream. A separate authentication workstream design and implementation proposal and explicit owner approval are required before any of this work starts.

**Future Product Analytics workstream (PENDING/DEFERRED):** `PA1` Funnel Analysis, `PA2` Path Analysis, `PA3` Session Replay — all `deferred` (not approved; do not start). **Intended scope:** funnel conversion/drop-off across approved operational workflows (aggregate counts/rates), path analysis of panel navigation/action sequences (aggregated/anonymised), and Session Replay of web-panel sessions for usability/incident review (highest privacy risk; masked field-level capture). **Privacy requirements:** preserve B-15/OI-24 controls (originals preserved, append-only audit, restricted access, no external AI/training); data minimisation/purpose limitation; never capture passwords, access keys/tokens, session tokens, recovery codes, passkey material/assertions or payment card/account numbers; customer/financial data minimised, pseudonymised/aggregated where possible and redacted/masked (Session Replay masks all text inputs/sensitive fields by default); role-based least-privilege audited access; retention/deletion schedule explicitly approved by the owner (B-15/OI-24-retention); synthetic/mock data only until the owner approves otherwise; no external network/third-party analytics without separate approval; Session Replay disabled by default with a kill switch; separate Q-17 UI spec and visual approval. **Proposal required before development:** a separate Product Analytics design and implementation proposal (purpose/scope, event/data model and sources, instrumentation boundaries, pseudonymisation/redaction, privacy impact, retention/deletion, access roles/audit, configuration/kill switch, UI/UX Q-17 spec, L2 and L3-real E2E plan, rollout/rollback) and explicit owner approval.

**Owner review flags (revision 4.3):** `AUTH-DEP-1` — `C11B`/`C11U2` staff account management unavoidably depends on the deferred authentication workstream (un-defer the workstream or keep the cards pending; no replacement authentication mechanism invented). `AUTH-DEP-2` — independent approval for active Phase 1B sensitive actions keeps using the existing Telegram-based channel until the deferred in-panel approval channel is approved and implemented (the panel-only-without-Telegram goal is deferred with the authentication workstream).

**Tracker rev 4.3 counts:** 84 tasks — done 26, ready 6 (`D05A2`, `D08A1`, `D02A`, `D03A1`, `D07A`, `D09B`), blocked-owner 4 (`C11M`, `C11D`, `C11B`, `C11U2`), blocked-prereq 26, blocked-external 1 (`D10`), deferred 21; open owner gates `Q-15` and `Q-26` only; next eligible `D05A2`.

## 3. Dependency resolutions (binding)

### 3.1 Trade / obligation chain `D01A → D01B → D01C → D01D`
- **D01A done:** `Trade` records, explicit registration/review, independent approval (`ApprovedBy != CreatedBy`), draft edit/reject before approval (B-04), `draft → pending_approval → approved | rejected`; no obligation/Kimia/financial effect.
- **D01B done 2026-12-25 — Q-21 Definition B:** `CompanySale` (customer buys) ceiling / `CompanyPurchase` (customer sells) floor to 2dp, exact 2dp unchanged, weight-only, full precision until final rounding, `moznea-v2`. Vectors: 10.1240 → 10.13 buy / 10.12 sell; 20e9 @ 100e6 = 866.3604 → 866.37 / 866.36; 12e9 @ 100e6 = 519.81624 → 519.82 / 519.81. Half-up withdrawn and never implemented.
- **D01C ready:** exactly one `Obligation` from a `valued` trade; `OriginalIrr = Trade.AmountIrr`, `OpenIrr = OriginalIrr`, `Status = "open"`; **Q-23 due rule** (as above); mock-Kimia posting with stable key `trade:{id}:post:{postingKeyVersion}`, lookup-before-retry, opaque two refs, partial/unknown recovery; `valued → obligation_created → posting_pending → posted | unknown | failed`; no posting while draft/pending/rejected/not-valued; schema 16→17 with trailing optional `Obligations`/`TradePostings`; routes `POST /api/trades/{id}/obligation`, `POST /api/trades/{id}/post`, `GET /api/obligations?customer=`, additive fields on `GET /api/trades/{id}`; no real Kimia/financial rows; no Q-25 carry-over in D01C.
- **D01D** (`blocked-prereq` on D01C; Q-05 approved): approved trades final/immutable in every later state; draft edit/reject and pending approve/reject preserved; reject any post-approval edit/cancel/delete; no amendment/cancel/delete endpoint; API E2E `E2E-D01D-1…6`. D01A already rejects non-draft edit/reject with `TradeConflict` 409 and has no DELETE/cancel route; D01D verifies/enforces/tests.
- **D01DU/S-13 retired/deferred by Q-05:** no post-approval amendment/cancel UI; UI immutability E2E folded into `D01U` `E2E-D01U-7`.
- **D01U** (`blocked-prereq` on D01C): Q-17 S-02 approved; shows final/immutable notice, no edit/amend/cancel/delete controls; shows Q-23 server-returned due (approval Tehran date at 18:00), Q-21 Definition B valuation; mandatory `E2E-D01U-1…7` including `E2E-D01U-7` immutability.

### 3.2 Credit & netting chain `D08A1 → D08A2 → D08AU`; netting `D08B1 → D08BU`
- **D08A1 — Q-03 approved 2026-12-25:** Kimia is the authoritative balance source; read latest verified snapshot via `ManagerPolicies.ReadBalance(customer, due, ct)` at operation time; `Source="Kimia"`, `AsOf`, state; unknown/unavailable/missing/invalid → null (never 0/unlimited); no internal ledger as authoritative; never sum conflicting snapshots. Reconciliation recorded by Accountant, or authorized Manager only if no Accountant available (`EDGE-Q03-1`: if availability cannot be determined from existing staff state, stop/report; never widen bypass). Ceiling config via approved Owner/Manager action; reservations/introductions never reduce balance; no score; `MinimumCreditIrr` untouched; no enforcement yet; contract `GET /api/customers/{id}/credit`, `POST .../credit-ceiling/preview|confirm`, `POST .../credit/reconcile`; E2E-D08A1-1…7.
- **D08A2 — B-02 + Q-03:** debt-increasing checks `consumed + amount ≤ ceiling` against latest verified Kimia balance, unknown never auto-approves; debt-reducing operations (receipt/payment, collection/correction confirmation, netting, debt-reducing corrections) always allowed regardless of ceiling and reduce consumption once; neutral (draft, reservation C-05, introduction, read) no check/change; never block repayment for over-ceiling customer; debt-increasing operations must never bypass approved shared credit-ceiling controls; `minimum-credit` restriction stays separate; E2E-D08A2-1…4.
- **D08AU — Q-17 S-03 + Q-03:** credit dossier shows ceiling, Kimia-authoritative balance/state/as-of, unknown badge («نامشخص»), history, Accountant reconciliation action role-aware, manager set-ceiling preview/approval; no score; L3-real `E2E-D08AU-1…4`.
- **D08B1 — Q-12 approved 2026-12-25:** manual free-portion netting only; introduced-account amount excluded; individual obligation rows preserved with netting reference; valid payment-slip reference is sufficient agreement evidence (no separate document/upload field); authorized independent approval cannot be self-approved; idempotent; audit/traceability; overpayment stays creditor-balance path, never auto-net; `proposed → approved → applied` or `proposed → rejected`; E2E-D08B1-1…5.
- **D08BU — Q-17 S-04 + Q-12:** proposal builder showing free portions, payment-slip reference as agreement evidence (no document upload), approval state, preserved rows read-only, role-aware; L3-real `E2E-D08BU-1…4`.

### 3.3 Allocation v2, multi-obligation, end-of-day, collection/surplus
- **D05A1/D05A2/D05U — Q-22 approved:** deterministic closest-amount allocation per §3.5; same-customer scope, duplicate prevention, ambiguous identity human review; shares sum gross; over-total goes existing split/surplus path; posting recheck fail-closed; one Kimia pair per receipt; E2E-D05A1-1…7, E2E-D05A2-1…5, E2E-D05U-1…4.
- **D02A/D02B1/D02B2/D02BU — Q-07/Q-24 approved:** criteria catalogue/definitions in §3.5; Manager configures order; objective maximum coverage/minimum payments; preview/manual adjustment/stale-version 409/rerun on free balances preserving prior instructions; no new limits (existing `ReceiveLimits` and safeguards preserved); capacities from latest verified Kimia balance at operation (Q-03, unknown never 0/unlimited); no creditworthiness score; E2E per cards.
- **D03A1/D03A2/D03U — Q-25 approved:** carry-over never resets/erases original overdue status/due/history; original `Obligation.Due`/overdue remain; `NextDayExecution` separate record (`scheduled → executed|failed`); partial/full selection, remainder stays today; active allocation locked; next-day run planner/idempotent; C-03 fixed 18:00 + explicit close days unchanged; no reallocation to another debtor (Q-08).
- **D04A/D04B/D04U retired by Q-08:** no reallocation implementation/UI/E2E; ordinary allocation and same-debtor carry-over preserved; E04 re-scoped.
- **D06A1/D06AU — Q-09 approved:** valid group payment slip constitutes payment after existing validation (`Reportable` pending_credited/successful + PAYA/SATNA); no positive bank-collection confirmation assumed; Operator reports non-collection ASAP and by 18:00 Tehran same day; on-time report queues existing approved correction (`QueueCorrection` key `original.Key + ":non-payment"` with `OriginalKey`; existing `Correct` mechanism) with no second financial effect; late report (`EDGE-Q09-1`) recorded with late flag + audit → reconciliation review, no auto-correction/rejection; anchor ambiguity `EDGE-Q09-2` flagged; preserve audit/history; S-09 UI shows deadline/late flag/reconciliation/audit and no positive-confirmation/objection controls; E2E-D06A1-1…6, E2E-D06AU-1…5.
- **D06B1/D06BU — Q-10 approved:** overpayment creates `CustomerCreditorBalance` approved by Accountant (500M debt + 550M payment → 500M applied, 50M creditor balance); Accountant may reject with reason; no automatic netting, no refund/disposition options, no `SurplusCase` disposition execution, no credit-ceiling/`MinimumCreditIrr` change; existing `SurplusCase` remains record-only; idempotent `surplus:{paymentId}:creditor`; S-10 UI shows creditor balance/approval/audit with no disposition/refund/netting/ceiling controls; E2E-D06B1-1…5, E2E-D06BU-1…4.

### 3.4 Masking & queue warning; members; external
- **D07A ready — Q-11 approved:** recipient-facing payload exactly six fields `InstructionId`, `Amount`, `BankTime`, `Status`, `Bank`, `Tracking`; forbidden: payer identity, source account/card, phone, Telegram group info, internal IDs/operation keys, original receipt bytes/media/URLs, cumulative/remaining (C-01); original receipt bytes/hash unchanged; render/dispatch never sends original media; existing `SettlementSummary` baseline already matches — verify/harden minimally, do not rewrite working code; no policy selector; L2 E2E-D07A-1…4.
- **D07U** (`blocked-prereq` on D07A): S-11 fixed-policy read-only six-field preview, original-untouched indicator, role-aware, no selector/cumulative/remaining; L3-real E2E-D07U-1…4.
- **D09B ready — Q-14 approved:** `QueueInactivityWarningSettings(int? WarningMinutes, long Version, ...)` positive minutes, null disables; Manager/Owner configures via existing manager-settings approval pattern; advisory warning/escalation audit + notification on claimed cases idle past duration using existing timestamps/clock/injected clock; activity resets clock; one warning per crossing; no auto-release/auto-transfer/auto-approve change; no monetary ceiling/value-based approval; no real customer notifications; E2E-D09B-1…4.
- **D09U** (`blocked-prereq` on D09B): S-12 queue warning duration settings/audit only; no authority table/ceilings/value-based second approval; L3-real E2E-D09U-1…4.
- **D09A retired/deferred by Q-14:** no authority ceilings/value-based second approval; existing roles/independent approvals/security remain; E06 re-scoped.
- **D10 blocked-external:** Ganjineh adapters/identity/migration; Q-15 and Q-26 remain open; target architecture only, local kept until authorized integration; real Ganjineh and real Kimia P01 blocked.
- **`E01` prerequisite:** done; every `*U` card and E02–E06 depend on it. Fixture-intercepted tests are L1 supplementary only; no L3-real gate via interception.

### 3.5 Q-24 allocation criteria definitions and deterministic tie-breaks (binding for D02A/D02B1/D02B2/D02BU)
- **`EarlierDueDate`:** compare `Obligation.Due` (DateOnly) ascending; earlier due date first.
- **`Urgency`:** compare approved due instant `TehranClock.At(Obligation.Due, TehranClock.Cutoff)` (18:00 Asia/Tehran, C-03) ascending from operation time; overdue obligations first, then nearer upcoming due instant. No new holiday calculator/grace/after-cutoff policy.
- **`MinimumNumberOfPayments`:** prefer plan/allocation covering the request/obligation with fewer payer shares/payments (smaller integer share count).
- **`CriteriaOrder`:** permutation of exactly these three names chosen/ordered by Manager; no other criteria; **no creditworthiness score**.
- **Equivalent results → oldest request:** earlier request creation timestamp, then request ID ascending. Within a request after criteria: earlier due instant, then obligation creation timestamp, then obligation ID ascending; payers by stable payer/account ID ascending; deterministic independent of dictionary order/parallel execution.
- **Objective:** maximum coverage with minimum number of payments within the approved criteria order; preview/manual adjustment/capacity safeguards preserved; no new numerical limits (Q-07).

### 3.6 Q-22 closest-amount allocation algorithm (binding for D05A1/D05A2/D05U)
- Let `R` = remaining receipt amount; `O` = outstanding obligations of the same direct customer with `OpenIrr > 0` not already settled by this receipt. While `R > 0` and `O` non-empty: choose `o` minimizing `|o.OpenIrr − R|`; tie → older obligation (earlier creation timestamp, then obligation ID ascending); allocate `a = min(R, o.OpenIrr)` (never above outstanding); append share `(o, a)`; `R -= a`; `o.OpenIrr -= a`; remove `o` if zero. If `R == 0` stop. If `O` empty and `R > 0` → existing split/surplus path. Example 300/500/200 + 600 → 500 then 100 (on 200). Preserve same-customer scope, duplicate prevention, human review of genuinely ambiguous receipt identity. No other order, no creditworthiness score.

### 3.7 Q-03 balance rules (binding for D08A1/D08A2/D02B1/D08AU)
- Kimia is authoritative; use latest verified snapshot via `ReadBalance` at operation time; `Source="Kimia"`, `AsOf`, state.
- Fresh → snapshot balance; unavailable/missing/invalid → null + explicit state; never 0 or unlimited; stale → existing `ReadBalance` freshness contract, never presented as fresh; stop/report if a new stale rule is required.
- Reconciliation by Accountant, or authorized Manager only if no Accountant available (`EDGE-Q03-1`: stop/report if availability undeterminable; never widen bypass).
- Reservations/account introductions never count as repayment; never an internal ledger as authority; never sum conflicting snapshots; `MinimumCreditIrr` separate; no score.

### 3.8 Panel user/group/member access workstream (binding for C11A/C11S/C11B/C11U1/C11U5/C11U2/C11M/C11C/C11U3/C11D/C11E/C11U4/E07; revision 4.2)

- **Identity (Q-27/Q-33 approved):** directory actor id = positive linked Telegram user id when present, else unique negative local staff id; effective staff = legacy config staff ∪ active directory entries (directory entry supersedes config entry for same actor id); Owner is a single bootstrap directory account; Manager scope persisted (`ManagerCustomers` + existing `GlobalEmergency`), config scopes remain valid fallback; local `StaffDirectory` behind the future `IStaffDirectory`-shaped Ganjineh adapter surface; no real Ganjineh adapter/API/IDs/import/merge; `D10` blocked-external.
- **Auth (Q-28 approved — condition satisfied by Q-34 approved):** username/password (PBKDF2-HMAC-SHA256 310k, salt, min 12), 5 failures → 15 min lock, 12h in-memory session, logout/restart invalidates, forced change on new/reset accounts; legacy config Bearer tokens accepted only while no directory entry exists for that actor (and not revoked); **secure Owner recovery (Q-34 approved §7.2)** = 10 one-time hashed recovery codes returned once at bootstrap/regeneration, anonymous `POST /api/auth/recover-owner {username, recoveryCode, newPassword}` (single-use, generic 401, 5/15-min rate limit, revokes Owner sessions + legacy keys), current-password regeneration; **fail-closed legacy key policy** = any directory entry for an ActorId permanently rejects that actor's legacy config token; bootstrap/migration/deactivation/password changes revoke legacy keys (`LegacyKeyState`) with no bypass of deactivation or password change.
- **Independent approval without Telegram (Q-29 rejected → Q-35 APPROVED Option B WebAuthn/Passkey):** re-entering the password is NOT independent approval and is permanently withdrawn (no `/api/approvals/{id}/confirm {password}` route or password field). **Approved method: WebAuthn/Passkey** — authenticated enrollment stores only credential public key, credential id, sign counter, metadata (`WebAuthnCredential`, schema 19→20 in `C11S`); sensitive actions confirm with an assertion bound to the existing 3-minute single-use actor/body/version/stamp-bound challenge (nonce `SHA-256(challengeId ‖ intentDigest ‖ actorId ‖ expiresAt)`, monotonic sign counter, RP ID/origin); routes `POST /api/auth/webauthn/register/options|verify`, `GET/DELETE /api/auth/webauthn/credentials[/{id}]`, `POST /api/approvals/{id}/webauthn/options|verify`, `GET /api/approvals/inbox`, `POST /api/approvals/{id}/reject`; `WithPanelApproval`/`WithCustomerApproval` unchanged. **All required different-actor approvals preserved** (split approvers; netting creator ≠ approver): the requester's own passkey never substitutes for the second actor; the challenge appears only to eligible different active approvers in the inbox and they confirm with their own passkey (or reject); the requester retries the identical request with `X-GoldSettle-Approval`. Existing Telegram `/approve` remains an **optional compatibility channel** when enabled; no Telegram dependency; no secrets/assertions logged.
- **Group connect without Telegram commands (Q-30 approved — condition satisfied by Q-36 revised approved):** passive `ObservedChat` from `my_chat_member`/group updates (chat id/title/type/membership only; no unconnected message content); panel bind to active customer + existing revoke via the approved WebAuthn/Passkey approval channel; Telegram Bot API cannot list chats or add the bot (documented in UI); legacy `/link`/`/bind`/`/discover` kept subject to the single-active rule; **single active group per customer with PostgreSQL UNIQUE preserved (`C11M` re-scoped, §7.4)** — each customer may have at most **one active connected Telegram group** and at most one current `Group`/`Channels` row; `StoreDb.OnModelCreating` keeps `.IsUnique()` and **`IX_Channels_CustomerId` is never dropped/recreated**; `EnsureFreeGroup`/`AddBinding` reject a second active group on every path (panel bind, legacy `LinkCode`/`BindPrivate`, `ConfirmDiscovery`); `RuntimeStore.Save` pre-validates (`>1` group row or active binding per customer throws listing codes/chat ids, writes nothing) and permits removing a `Channels` row **only** when a matching `ArchivedGroups` snapshot is saved in the same state; `Revoke` sets binding `RevokedAt` and in the same transaction appends the full `Group` snapshot to `ArchivedGroups` (`ArchivedGroup(Guid Id, Group Group, DateTimeOffset ArchivedAt, long ArchivedBy, string Reason)`, schema 20→21, no DDL) before removing it from `state.Groups`; audit `group_revoke` + `group_archived`; **conflict detection read-only** — `DetectGroupConflicts()` reports `multi_active_bindings`, `multiple_group_rows`, `stale_channel_row`; `GET /api/groups/conflicts` (Owner) returns them with deterministic `conflictVersion`; any binding for an unresolved customer → 409 `{error, conflict}`; startup/load never deletes/repairs/merges/picks a winner; **explicit resolution** — `POST /api/groups/conflicts/{customerCode}/resolve {conflictVersion, keepChatId?, revokeChatIds[], archiveChatIds[], acknowledge:true}` (Owner + independent approval + exact-set validation, one transaction) revokes extra bindings (history kept), appends `ArchivedGroups` snapshots, removes archived groups, audits `group_conflict_resolved` + `group_archived`; `LegacyStage.Import` rejects multi-group snapshots with explicit `InvalidDataException` listing customer/chat ids and inserts zero rows (no reduction/silent drop); staging exercised only in a new dedicated `goldsettle_stage_*` DB; local PG backup + policy verification; rollback requires pre-migration backup (old binary refuses newer checkpoint); **never silently drop or discard records**.
- **Member identity (Q-31 approved):** manage member identity, roles and permissions explicitly from the panel, without automatic grants or cross-plane inheritance; read-only derived `memberType` staff>representative>customer>unclassified + indicators + conflict flag; group role/sender access separate; conflict blocks new grants; permission catalog read-only (no new permission flags).
- **Customer app (Q-32 approved):** read-only status display only in this workstream; no credentials management; no cross-plane grant.
- **Prohibited:** no access from membership/observation/leave; no auto-revoke; no financial/ledger effects from access changes; no secrets/passwords/recovery codes/factors/assertions in logs/API/audit; no Telegram requirement for login/recovery/approval; no password re-entry as approval (Q-29 rejected); no legacy key bypass; no second active group per customer; no dropped groups/bindings/archive-less deletion; no dropping/altering `IX_Channels_CustomerId`.

## 4. Credit enforcement clarification (binding design; B-02 approved 2026-12-23; balance source Q-03 approved 2026-12-25)

| Operation class | Examples | Credit check | Effect on consumption | Allowed for over-ceiling customer? |
|---|---|---|---|---|
| Debt-increasing | new obligation / debt-raising trade / allocation explicitly classified as increasing outstanding debt | yes: `consumed + increase ≤ ceiling` using latest verified Kimia balance; unknown → review/block, never approve | increases consumed | no (blocked/review) |
| Debt-reducing | receipt/payment application, repayment, collection/correction confirmation (no second financial effect), netting of free portion, correction that reduces outstanding | **no credit block** | decreases consumed once | **yes — always allowed** |
| Neutral | draft/pending trade, reservation (C-05: reservations do not reduce debt), account introduction, viewing/export | no | no change | yes |

Implementation rules: new debt increases consumption; repayment reduces it; reservations and account introductions do not reduce debt; an already-applied payment must not reduce the balance again when collection or correction is confirmed; unknown credit is not zero or unlimited and never auto-approves a debt increase; debt-increasing operations must never bypass approved shared credit-ceiling controls; single `CreditAssessment` used by every enforcement point; classification table in `server/Credit.cs` cites B-02; tests prove over-ceiling customer can still pay/settle and unknown never auto-approves increase; `MinimumCreditIrr` stays a minimum-credit restriction only.

## 5. Automated E2E strategy

### 5.1 Evidence levels
- **L2 (backend acceptance):** actual application host/API + disposable PostgreSQL + `FakeKimia`/fake Telegram/`TestClock`; required for every task (`G2`).
- **L3-real (browser acceptance):** real Chromium/Playwright → real compiled panel over loopback → **real API host** → disposable PostgreSQL; **no `page.route('**/api/**', …)` interception**; asserts DB/API state after UI actions; required for every changed screen and every cross-workstream critical journey (`G3`). Fixture-intercepted `tests/e2e/01…13-*.cjs` and `tests/ui-*.cjs` with route mocking are **L1 supplementary only**; real-panel tests using fixture-captured responses (`ui-store.cjs`) are not L3-real.
- **Unit:** supporting only.

### 5.2 Harness task `E01` (done 2026-12-23; prerequisite for every UI card)
`tests/e2e-real/lib/{harness,seed}.cjs`, baseline `01-baseline-login-dashboard-report.cjs`; synthetic data, disposable PG only, no non-loopback requests, zero intercepted `/api/**`; `E01` done and prerequisite of every `*U` card and E02–E06. No UI-card `G3` may use a fixture-intercepted test as acceptance.

### 5.3 Cross-workstream real browser→API→PG scenarios (cards `E02`…`E06`)
| ID | Journey | Required interactions/assertions | Prerequisite |
|---|---|---|---|
| E02 | `XE2E-01` trade→obligation→credit→receipt→settlement | register trade as operator (UI) → second staff approves via real private-approval → valuation (Q-21 Definition B) → obligation with Q-23 due (approval Tehran date 18:00) + mock posting → credit dossier Kimia-authoritative balance/ceiling/consumption (Q-03; unknown never 0/unlimited) → receipt closest-amount matched (Q-22) and posted → balance reduces; assert draft zero obligations, self-approval rejected, one Kimia pair, shared ceiling enforced/not bypassed, Persian dates/RTL/no console errors | D01C, D08A2, D05A2, D08AU, D01U |
| E03 | `XE2E-02` over-ceiling repayment | manager sets low ceiling; consume above it via seeded valid outstanding; customer/operator posts repayment through real UI/API; assert receipt posting succeeds and reduces debt; assert new debt-increasing allocation blocked/review per B-02 and Kimia balance (Q-03); no false block of repayment | D08A2 |
| E04 | `XE2E-03` allocation v2→same-debtor carry-over (re-scoped Q-08) | A/B coverage via Manager criteria order preview/edit/confirm (max coverage/min payments, oldest-request tie-break) → partial same-debtor carry-over → next-day run executes separately while original due/overdue/history unchanged → rerun free balances only (no new frequency limit); assert no reallocation-to-another-debtor step, no auto-release, no duplicate orders, capacity safeguards; script `tests/e2e-real/12-cross-allocation-carry.cjs` | D02B2, D03A2, D02BU, D03U, E01 |
| E05 | `XE2E-04` receipt→multi-obligation→non-collection correction→creditor balance/masking | 3-obligation closest-amount shares (300/500/200 + 600) → valid Group slip posting (one pair) → Operator on-time non-collection report queues existing correction once with no second financial effect (late-report branch shows late flag/reconciliation review, no auto-correction) → overpayment creates Accountant-approved creditor balance with no auto-net/refund/ceiling change → recipient message/preview exactly six approved fields, original unchanged/never sent; assert shares sum gross, no forbidden fields, no cumulative/remaining (C-01), no real Kimia/bank | D05A2, D06A1, D06B1, D07A, D05U, D06AU, D06BU, D07U, E01 |
| E06 | `XE2E-05` queue warning/existing approvals + S26 release regression (re-scoped Q-14) | Manager configures queue inactivity warning duration → idle claimed case triggers warning/escalation audit; existing role permissions and independent approval flows remain intact (no value-based ceilings/second approvals); S26 release stop/resume/rollback still works through real UI/API; assert no production/real Kimia; script `tests/e2e-real/14-cross-queue-release.cjs` | D09B, D09U, E01 |

Each E card runs the fixed commands in task breakdown §E, captures API/DB assertions and a report JSON, and fails on any console/page error or non-loopback request.

## 6. UI/UX approval rule and screen changes

- No new screen, tab, form, modal or label group may be implemented without owner approval of its UI/UX spec before coding. **Q-17 approved all S-01–S-13 on 2026-12-24** (design-only; quote in `OWNER-DECISIONS.md` §G; ui-specs §18), so no pending Q-17 approvals remain. Q-08/Q-14 retire/re-scope screens as below; `docs/review/2026-12-23-ui-specs.md` amendment **2026-12-25b** records the reconciliation.
- **Retired screens:** `S-13` (post-approval amendment/cancel, retired by Q-05 2026-12-24; `D01DU` deferred; Q-05 S-13 approval retained as history); `S-08` (reallocation, retired by Q-08 2026-12-25; `D04U` deferred; E04 re-scoped). Do not build or test these screens.
- **Re-scoped screens (Q-09/Q-10/Q-11/Q-14):** `S-09` non-collection report/reconciliation (no positive collection confirmation/objection period); `S-10` customer creditor balance approved by Accountant (no disposition/refund/netting/ceiling controls); `S-11` fixed six-field creditor copy preview (no policy selector/cumulative/remaining); `S-12` queue inactivity warning settings/audit (no authority ceilings/value-based second approval).
- **Updated screens:** `S-03` Kimia-authoritative balance/unknown badge/reconciliation roles (Q-03); `S-04` payment-slip reference as netting agreement evidence, no separate document (Q-12); `S-05` closest-amount share order (Q-22); `S-06` three approved criteria + no score + no new limits (Q-24/Q-07); `S-07` original overdue/due/history preserved and next-day execution separate (Q-25).
- **Delivered design pack (2026-12-24; approved 2026-12-24):** `docs/review/ui-design-2026-12-24/` (prototype, boards, design system, index), `docs/review/2026-12-23-ui-specs.md` rev 1.0 + amendments through 2026-12-25b, `docs/review/2026-12-24-q17-ui-implementation-plan.md`. Retired screens marked retired in index/prototype; re-scoped screens updated; each remaining UI card's task card and tracker entry carry exact files, contracts, L3-real E2E, commands, rollback and stop conditions.
- Style baseline: reuse approved mockup-B shell/tokens (`web/src/style.css`, Vazirmatn, RTL, light/dark, Persian dates via `PersianDateInput`/`persianDate.js`), existing nav rail grouping, mobile drawer, natural Persian copy.

## 7. Requirement mapping (BR / OI / owner decisions / review findings)

### 7.1 Business rules BR-01…BR-24
| BR | Outcome | Task / verified evidence |
|---|---|---|
| BR-01 | Verified partial + external extension | `D10` external; `D01A` trade type independent of channel |
| BR-02 | Implement | `D01A` |
| BR-03 | Implement (mock) | `D01C`; real Kimia P01 blocked |
| BR-04 | Implement; Q-21 Definition B + Q-23 due rule approved | `D01B` done; `D01C` ready (Q-23 same day 18:00 Tehran) |
| BR-05 | Verified — preserve | S12 `ReceiveRequests`; no change |
| BR-06 | Verified partial + netting extension; Q-12 approved | `D08B1`/`D08BU` free portion, payment-slip evidence, introduced excluded |
| BR-07 | Implement approved model; Q-12 valid slip evidence | `D08B1`/`D08BU` |
| BR-08 | Verified + obligation extension | `D01C`, `D05A1` |
| BR-09 | Verified — preserve | `Allocations.cs` S14/S17 |
| BR-10 | Implement approved criteria model; Q-07/Q-24 approved | `D02A`, `D02B1`, `D02B2`, `D02BU` |
| BR-11 | Partial implement (mandatory amount kept B-12); Q-25 approved | `D03A1`, `D03A2`, `D03U`; original overdue/history preserved; `D03A3` deferred |
| BR-12 | Expiry never auto-cancels/releases (B-06); Q-08 retired reallocation | `D04A`/`D04B`/`D04U` deferred/retired; ordinary allocation/carry-over preserved |
| BR-13 | Verified — preserve | S09/S10 receipt evidence |
| BR-14 | Implement; Q-22 approved | `D05A1`, `D05A2`, `D05U` closest-amount |
| BR-15 | Verified — preserve | `PaymentMatching.cs` S17 |
| BR-16 | Implement non-collection/reconciliation/correction; Q-09 approved | `D06A1`, `D06AU`; no second effect; existing correction; `D06C` deferred |
| BR-17 | Implement creditor balance; Q-10 approved | `D06B1`, `D06BU`; Accountant approval; `D06C` deferred |
| BR-18 | Kept current (C-02) | correction pair verified; `D06C` deferred |
| BR-19 | Verified mock | S18/S23; real Kimia P01 blocked |
| BR-20 | Kept current (C-01) + Q-11 six-field guard | `D07A`, `D07U`; `D07C` deferred |
| BR-21 | Verified queue + configurable warning; Q-14 approved | `D09B`, `D09U`; `D09A` retired |
| BR-22 | Implement approved parts; Q-03 approved; no score | `D08A1`/`D08A2`/`D08AU`/`D08B1`/`D08BU`; `D08C` deferred |
| BR-23 | Verified local + D11; Ganjineh external; Q-15/Q-26 open | `D11` done; `D10` blocked-external; C-03 fixed cutoff |
| BR-24 | Verified — preserve | append-only audit/history; recovery tests |

### 7.2 OI-01…OI-27 disposition
| OI | Disposition | Task / decision |
|---|---|---|
| OI-01 | C-03 fixed 18:00 keep current; configurable deadline/calendar deferred | `D03B` deferred |
| OI-02 | Mandatory amount kept (B-12) | not blocking `D03A1` |
| OI-03 | Verified current review behaviour (B-18) | existing tests |
| OI-04 | B-06 expiry/link/late rules; **Q-08 approved — reallocation to another debtor retired** | `D04A`/`D04B`/`D04U` deferred |
| OI-05 | C-08/B-07 independence/no double effect; **Q-09 approved — valid slip payment, non-collection report by 18:00 same day, existing correction, no second effect, late/anchor edges flagged** | `D06A1`/`D06AU`; C-02 kept current |
| OI-06 | B-08 partial/no auto-offset; **Q-10 approved — Accountant-approved creditor balance, no auto-net/refund/ceiling change** | `D06B1`/`D06BU` |
| OI-07 | Verified current substitute-reference approval (B-18) | existing tests |
| OI-08 | B-09 confidentiality; **Q-11 approved — six-field allowlist, hide personal/internal, original preserved, never original media** | `D07A`/`D07U` |
| OI-09 | B-11 queue rules; **Q-14 approved — no value-based ceilings, Manager configures queue inactivity warning duration** | `D09B`/`D09U`; `D09A` deferred |
| OI-10 | B-11 existing roles; **Q-14 approved — no monetary authority ceilings/second approval by value** | `D09A` deferred; existing approvals remain |
| OI-11 | C-10/OI-11 baseline implemented | `C10A`, `C10B`, `C10U`; Q-15 remainder → `D10` |
| OI-12 | Ganjineh target architecture (B-13); **Q-14 approved — no value-based ceilings; existing roles/approvals/security remain** | `D09B`/`D09U`; Q-15 remainder → `D10` external |
| OI-13 | C-05 + B-02 consumption rules | `D08A1`/`D08A2`/`D08AU` |
| OI-14 | **Q-03 approved — Kimia authoritative; reconciliation Accountant or authorized Manager if no Accountant; latest verified balance at operation; unknown never 0/unlimited** | `D08A1`, `D08A2`, `D08AU`, `D08B1`; `EDGE-Q03-1` flagged |
| OI-15 | B-04 draft edit/reject; **Q-05 approved — approved trades final/immutable** | `D01D`; `D01U` `E2E-D01U-7`; `D01DU`/S-13 retired |
| OI-16 | B-10 free portion/approval; **Q-12 approved — valid payment slip sufficient agreement evidence, no separate document** | `D08B1`/`D08BU` |
| OI-17 | Real Kimia contract P01 blocked; mock preserved | P01 blocked; `D03A3` deferred |
| OI-18 | Kimia change contract P01 blocked; mock verified | P01 blocked; S23 mock verified |
| OI-19 | Preserve recovery/stop/D11; outage table deferred (B-18) | verified S24/S26; `D12` deferred |
| OI-20 | Preserve current stops (B-18) | verified |
| OI-21 | D11 preserved (B-18) | `D11` verified |
| OI-22 | Score governance B-16; formula deferred; **Q-24 approves no creditworthiness score in allocation** | `D08C` deferred; not on critical path |
| OI-23 | Migration deferred until integration/reconciliation confirmed (B-14) | `D10` external |
| OI-24 | Preserve originals/append-only/restrict/no external AI/training (B-15) | no active card |
| OI-25 | B-03 coefficient/precision/ID/human review; **Q-21 Definition B approved**; **Q-23 approved — initial obligation due same day as trade approval at 18:00 Tehran, preserve cutoff/holiday/after-cutoff, no invented edge policy** | `D01B` done; `D01C` ready |
| OI-26 | B-05 criteria/objective/preview/rerun; **Q-07 approved — no new limits; Q-24 approved — three criteria, manager order, oldest request tie-break, no score** | `D02A`/`D02B1`/`D02B2`/`D02BU`; `D13` deferred |
| OI-27 | External access/samples/volume/acceptance (B-19) | P01/D10 blocked |

### 7.3 Owner decisions C-01…C-12 and prior decisions
| Ref | Status | Task / note |
|---|---|---|
| C-01 | Keep current (verified) | six-field allowlist; `D07C` deferred |
| C-02 | Keep current (verified) | correction pair; `D06C` deferred |
| C-03 | Keep current (verified) | fixed 18:00 Tehran cutoff; `D03B` deferred |
| C-04 | Keep current (verified) | strict template + voice evidence preserved |
| C-05/OI-13 | Approved; B-02 consumption rules | `D08A1`/`D08A2`/`D08AU` |
| C-06 | B-13 target architecture; Q-15 member-management detail open | `D10` external |
| C-07 | WhatsApp removed from scope (B-17) | docs-only removal |
| C-08/OI-05 | C-08 + B-07 + Q-09 approved | `D06A1`/`D06AU` non-collection/correction |
| C-09 | B-11 + Q-14 approved — no value-based authority ceilings | `D09A` deferred; `D09B`/`D09U` queue warning |
| C-10/OI-11 | Approved baseline + queue rules | `C10A`/`C10B`/`C10U`; Q-15 remainder |
| C-11 | Waived/deferred | `D14` deferred |
| C-12 | Deferred B-14 | `D10` external |
| Plan/E2E priority 2026-12-22 | Recorded | E2E policy §5 |

### 7.4 Review findings RV-01…RV-13
| Finding | Resolution |
|---|---|
| RV-01 approved credit/netting blocked by score | `D08A1/A2/AU`, `D08B1/BU`; B-02 and Q-03 approved |
| RV-02 decision ledger gaps | `T00`, decision-list rev 3.9 |
| RV-03 old D03/D06/D07 contradict C-01..C-03 | rescope §2/§7; deferred D03B/D06C/D07C |
| RV-04 E2E mislabel | §5 evidence taxonomy; `E01` done; `E02`–`E06` real browser |
| RV-05 missing discovery features | tasks D01…D10 mapped; retired Q-08/Q-14 scope excluded |
| RV-06 F-03…F-07 open | `F01`–`F05` done |
| RV-07 UX-B5 defects | `U01`–`U03` done |
| RV-08 tracker/prompt stale | `T01`, rev 3.9 tracker/plan/kickoff |
| RV-09 doc drift | `T01`, rev 3.9 reconciliation |
| RV-10 S26 follow-ups | `S26B` deferred |
| RV-11 acceptance matrix gaps | `Q01`, `T01`, E-card acceptance |
| RV-12 verification note | review report; honest evidence labels |
| RV-13 D11 verified | preserved; `E01` baseline covers it real-browser |

## 8. Deferred items register
| ID | Item | Reason | Unblock |
|---|---|---|---|
| D04A/D04B/D04U | Reallocation of existing unpaid balance to another debtor | **Q-08 approved 2026-12-25 — out of scope; S-08 retired; E04 re-scoped** | written owner reversal of Q-08 |
| D09A | Value-based authority ceilings & value-based second approval | **Q-14 approved 2026-12-25 — no monetary authority ceilings/value-based approvals; existing roles/approvals remain** | written owner reversal of Q-14 |
| D01DU | Post-approval trade amendment/cancel UI (S-13) | **Q-05 approved 2026-12-24 — approved trades final/immutable; screen retired** | written owner reversal of Q-05 |
| D03A3 | Company-account deficit/surplus | OI-17/company-account contract | owner + P01 |
| D03B | Configurable deadline/reminders/Ganjineh calendar | C-03 keep current | owner reverses C-03 + OI-01 |
| D06C | Reversal-as-new-debt | C-02 keep current | owner reverses C-02 + P01/OI-17 |
| D07C | Creditor summary cumulative/remaining | C-01 keep current | owner reverses C-01 |
| D08C | Creditworthiness score | B-16 governance approved; formula/weights/min sample deferred; no score in allocation (Q-24) | owner approves formula |
| D12 | Productization separation | post-pilot | D10/external contract |
| D13 | Auto-accept receipt policy | start manual; B-05; Q-07 no new limits | D05A2/D02B2 done + owner decision |
| D14 | NFR capacity validation | C-11 waiver | owner reopens |
| S26B | Release flags table, scoped activation, release UI | known S26 follow-up | backlog; not required for discovery |
| OI-02-alt | Alternative base for account introduction without declared amount | B-12 keep mandatory amount | owner approves a different rule |
| OI-24-retention | Retention schedule and additional export permissions | B-15 keep current controls | owner sets durations/permissions |
| OI-23-scope | Migration start date/data owner/reconciliation details | B-14 defer | integration/reconciliation confirmed |
| OI-19/20/21-add | Additional stop switches, recovery responsibilities, extra reports | B-18 later only if required | owner requests |
| P01 | Real Kimia contract, direct manual posting conflict, samples/access | B-19 pending external | P01 authorized |
| C-06-integration | Ganjineh users/calendar integration implementation | B-13 target architecture; local kept | authorized Ganjineh integration |

## 9. Owner approval and decision list
See `docs/review/2026-12-23-decision-list.md` (Revision 3.9). It separates documented rules and clarification rulings (§1/§1.1), approved owner decisions (§2 — Q-23/AMB-05; Q-03, Q-07, Q-08, Q-09, Q-10, Q-11, Q-12, Q-14, Q-22, Q-24, Q-25 approved 2026-12-25; Q-21 Definition B; Q-05 approved-trade immutability; Q-04 Half-up superseded), proposals (§3), genuinely unresolved owner decisions (§4 — only **Q-15 remainder** and **Q-26/AMB-14**), flagged unresolved edges (§4.1 — `EDGE-Q03-1`, `EDGE-Q09-1`, `EDGE-Q09-2`), answered/superseded questions (§5), and deferred/retired decisions (§6). **Q-00 plan approval was granted 2026-12-23**; tracker `planApproved` is `true`. No `blocked-owner` cards remain. The next eligible task in tracker order is **`D01C`** (ready; deps D01A/D01B done; Q-23 approved); `D07A` and `D09B` are also ready with no dependencies and become eligible later in order if the prior cards complete; all other non-done cards are `blocked-prereq` except `D10` `blocked-external`. Q-17 UI specs (S-01…S-13) are approved 2026-12-24 (S-08/S-13 retired; S-09…S-12 re-scoped; amendment 2026-12-25b recorded in ui-specs). Real Kimia P01 blocked; mock Kimia only.

## 10. Owner clarification pass B-01…B-19 — disposition summary (updated rev 3.9)
All 19 items were re-evaluated and recorded in `OWNER-DECISIONS.md` §D; the 2026-12-25 decisions close the remaining policy gates.

| B | Outcome | Remaining open | Task effect |
|---|---|---|---|
| B-01 | Kimia documented reference; **Q-03 approved 2026-12-25 — Kimia authoritative; reconciliation Accountant or Manager if no Accountant; latest verified balance; unknown never 0/unlimited** | `EDGE-Q03-1` only | `D08A1`/`D08B1` blocked-prereq only |
| B-02 | Credit consumption rules (new debt ↑, repayment ↓, reservations/intros neutral, collection no re-apply, unknown not 0/unlimited) | none | `D08A2` blocked-prereq on `D08A1` |
| B-03 | Coefficient 4.331802/precision/2 decimals/750 gold/ID preservation/human review; **Q-21 Definition B approved**; **Q-23 due rule approved 2026-12-25** | none | `D01B` done; `D01C` ready |
| B-04 | Draft edit/reject; **Q-05 approved — approved trades final/immutable** | none | `D01D`; `D01DU`/S-13 retired |
| B-05 | Criteria by manager/order, max coverage min count, preview/manual/free-balance reruns, preserve prior; **Q-24 approved**; **Q-07 no new limits** | none | `D02A`/`D02B1`/`D02B2`/`D02BU` blocked-prereq |
| B-06 | Expiry never auto-cancels/releases; link; late/excess review; **Q-08 retired reallocation** | none | `D04A`/`D04B`/`D04U` deferred |
| B-07 | Independence/no double effect/PAYA-SATNA; **Q-09 approved — valid slip payment; Operator non-collection report by 18:00 same day; existing correction; no second effect; late/anchor edges flagged** | `EDGE-Q09-1`, `EDGE-Q09-2` | `D06A1`/`D06AU` blocked-prereq |
| B-08 | Partial by accepted amount; **Q-10 approved — Accountant-approved creditor balance; no auto-net/invented refunds/ceiling change** | none | `D06B1`/`D06BU` blocked-prereq |
| B-09 | Preserve original/no debtor identity/six-field summary; **Q-11 approved — six-field allowlist, hide personal/internal, preserve original, never original media** | none | `D07A` ready; `D07U` blocked-prereq |
| B-10 | Free-portion manual netting, approval, introduced excluded, rows preserved; **Q-12 approved — valid payment slip sufficient agreement evidence, no separate document** | none | `D08B1`/`D08BU` blocked-prereq |
| B-11 | Shared queue/exclusive/return/release/audit defined; sample table NOT approved; **Q-14 approved — Manager configures queue inactivity warning duration; no value-based ceilings/approvals** | none | `D09B` ready; `D09U` blocked-prereq; `D09A` deferred |
| B-12 | Preserve mandatory amount (p.10 fallback unresolved); **Q-25 approved — carry-over preserves original overdue/due/history; next-day execution separate** | none | `D03A1`/`D03A2`/`D03U` blocked-prereq |
| B-13 | Ganjineh users/calendar target architecture; keep local until authorized; 18:00 fixed | Q-15/Q-26 | `D10` external; no critical-path change |
| B-14 | Migration scope deferred until integration/reconciliation confirmed | deferred | `D10` external |
| B-15 | Preserve originals/append-only; restrict access; no external AI/training | retention/export deferred | no active card |
| B-16 | Score optional/transparent/no auto ceiling/no negative with insufficient history; no score in allocation (Q-24) | formula deferred | `D08C` deferred |
| B-17 | WhatsApp removed including future capabilities | none | docs-only removal |
| B-18 | Preserve emergency-stop/recovery rules and D11 | deferred extras | no active card |
| B-19 | Real Kimia pending P01; mock preserved; no immediate access ask | external | P01 blocked |
