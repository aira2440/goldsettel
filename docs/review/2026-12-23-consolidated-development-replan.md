# GoldSettle — Consolidated Development Replan — Revision 3.6 (Sonnet-ready; rev 3.2 Q01 correction + rev 3.3 Q-03/Q-04 + Mockup-B UI audit + rev 3.4 Q-02 remediation approval + rev 3.5 Q-17 UI/UX design pack & Sonnet implementation plan + rev 3.6 customer-favorable rounding Q-21 and clarification gates)

- **Date:** 2026-12-24 (revision 3.6)
- **Revision 3.6 FINAL (2026-12-24, planning only — no application/test code changed):** owner **Q-21/OI-25 APPROVED — Definition B** (`OWNER-DECISIONS.md` §F; decision-list §5): round gold weight consistently in the customer's favor for every transaction (not only midpoint ties) — `CompanySale` (customer buys gold) round **up (ceiling)** to 2 decimals; `CompanyPurchase` (customer sells gold) round **down (floor)** to 2 decimals; exact two-decimal values unchanged; agreed monetary amount unchanged (weight-only scope); full decimal precision until the single final rounding step; rule label `moznea-v2`. Examples: 10.124 g → 10.13 g customer purchase / 10.12 g customer sale; 10.129 g → 10.13 buy / 10.12 sell; 20e9 IRR @ 100e6 IRR = 866.3604 g → 866.37 g buy / 866.36 g sell; 12e9 @ 100e6 = 519.81624 g → 519.82 g buy / 519.81 g sell. This **supersedes the withdrawn Q-04/OI-25 Half-up** for gold-weight valuation only. **Q-17 UI/UX approval 2026-12-24:** owner approved all 13 designs S-01–S-13 («I have already approved all 13 Q-17 UI/UX designs (S-01–S-13).», `OWNER-DECISIONS.md` §G; `ui-specs.md` §18 all approved) — Q-17 closed; design-only approval resolves no business gate. `D01B` card rewritten for Definition B and returns to `ready` (dependency `D01A` done); `D01C` remains `blocked-owner` (Q-21 resolved; **Q-23/AMB-05 initial obligation due date open**); UI cards no longer blocked by Q-17 but remain blocked by dependencies/other gates (`C10U`, `D01U`, `D05U`, `D08AU`, `D02BU`, `D03U`, `D06AU`, `D06BU`, `D07U` → blocked-prereq; `D01DU` Q-05, `D08BU` Q-12, `D04U` Q-08, `D09U` Q-14 → blocked-owner). New owner gates from the 2026-12-24 clarification review: Q-22/AMB-04 (`D05A1`), Q-23/AMB-05 (`D01C`), Q-24/AMB-07 (`D02A`), Q-25/AMB-13 (`D03A1`), Q-26/AMB-14 (`D10`). **Verified current code:** no gold-weight valuation or rounding implementation exists in `server/`, `web/src/` or `tests/` (grep `4.331802|MidpointRounding|AwayFromZero|moznea-v` zero hits; only unused `Trade.WeightGramsX100` field and null assertion in `TradeTests.cs:84-85`); Half-up existed only in planning/UI-design text, corrected to Definition B — no corrective application-code card is required. Clarification rulings from `settlement-known-fa.md` recorded in decision list §1.1; owner decisions prevail on conflicts (C-01, C-02, C-03, C-06). Readiness: 68 tasks — done 9 (`T00`, `T01`, `Q01`, `E01`, `C10A`, `D01A`, `U01`, `U02`, `F01`), ready 12 (`F02`–`F05`, `U03`, `C10B`, `UXC1`–`UXC5`, `D01B`), blocked-owner 23, blocked-prereq 14, blocked-external 1, deferred 9. Next eligible: **F02**. Every non-done task card has implementation details, acceptance criteria and real E2E scenarios.
- **Revision 3.5 (2026-12-24, UI/UX design & implementation planning only — no implementation, no application/test code changed):** Q-17 design pack `docs/review/ui-design-2026-12-24/` (clickable synthetic-data prototype, 4-up desktop/mobile light/dark boards, design system, screen→task→spec index), per-screen specification book `docs/review/2026-12-23-ui-specs.md` (rev 1.0; screens S-01…S-13, all approvals **pending**) and Sonnet-ready plan `docs/review/2026-12-24-q17-ui-implementation-plan.md` delivered for owner review. Missing cards added: **`D01U`** (trade registry/approval/valuation/obligation/mock posting UI, S-02) and **`D01DU`** (post-approval trade amendment/cancel UI, S-13; blocked on Q-05 + Q-17). All existing `*U` cards (incl. `C10U`) stay `blocked-owner` until the owner approves each screen code in `ui-specs.md` §18; no business rule, number, role, option or deadline was invented; open gates appear only as labelled design placeholders. `E02` `dependsOn` now includes `D08AU` and `D01U`. Tracker rev 3.5: **68 tasks** — done 9 (`T00`, `T01`, `Q01`, `E01`, `C10A`, `D01A`, `U01`, `U02`, `F01`), ready 12 (`F02`–`F05`, `U03`, `C10B`, `UXC1`–`UXC5`, `D01B`), blocked-owner 29, blocked-prereq 8, blocked-external 1, deferred 9. Next eligible: **F02**.
- **Status:** Revision 3.1 applied the owner clarification pass B-01…B-19; revision 3.2 applied the Q01 findings planning correction. Plan approval Q-00 was granted 2026-12-23 (`planApproved: true` in the tracker). **Revision 3.3 (2026-12-24) is planning/docs only:** records owner decisions Q-03/OI-14 and Q-04/OI-25, adds the Mockup-B UI/UX audit + corrective cards `UXC1`–`UXC5`, and reconciles task readiness from actual dependencies and recorded owner gates. **Addendum 2026-12-24:** `UXC1` revised for the owner's login-screen visual-quality concern (full login composition vs approved Mockup B, production-safe adaptation of demo-only content without fake role selection or auth change, side-by-side desktop/mobile light/dark screenshots and explicit owner visual acceptance before done; new audit gap `G-13`). **Revision 3.4 (2026-12-24, docs only):** owner **Q-02 approved** verbatim in `OWNER-DECISIONS.md` §E — remediation batches B and C (`F01`–`F05`: F-03 GET/RecoveryHeld, F-04 contiguous IDs, F-05 Telegram throttle, F-06 constant-time owner code, F-07 injected clock), preserving all business rules and security controls; F-08 stays deferred/backlog and real Kimia integration remains P01 pending. `F01`–`F05` set `ready` (dependency `T00` done). `U01` and `U02` are done (2026-12-24). No other card/decision changed; no application code or test changed by this revision.
- **Revision 3.5 changes (2026-12-24, design & planning only):**
  - **Q-17 deliverables (APPROVED 2026-12-24 — S-01–S-13; historical note):** `docs/review/ui-design-2026-12-24/index.html` (cover + screen→task→spec map + owner review checklist), `prototype.html` (clickable high-fidelity prototype, synthetic data, role/theme/variant selector), `boards.html` (desktop 1440×900 + mobile 390×844, light/dark four-up per screen), `design-system.html`; `docs/review/2026-12-23-ui-specs.md` rev 1.0 (global contract + S-01…S-13 exact copy/selectors/validation/data contracts/states + journeys J-01…J-05 + pending approval register §18); `docs/review/2026-12-24-q17-ui-implementation-plan.md` (per-card files, contracts, steps, L3-real E2E scenarios, visual acceptance, commands, rollback, DoD, kickoff prompts); session record `docs/review/2026-12-24-q17-ui-design-session-handoff.md`.
  - **Tracker integration (no duplication):** new cards `D01U` (after `D01C`; depends `D01C`, `E01`; S-02) and `D01DU` (after `D01D`; depends `D01D`, `E01`; S-13; Q-05 + Q-17). Existing `C10U`, `D08AU`, `D08BU`, `D05U`, `D02BU`, `D03U`, `D04U`, `D06AU`, `D06BU`, `D07U`, `D09U` receive `designRef`/pending-Q-17 notes and stay `blocked-owner`; none was duplicated or unblocked. `E02` dependsOn adds `D08AU`, `D01U`.
  - **No business rule invented:** open owner gates Q-03 remainder, Q-05, Q-07…Q-12, Q-14 remain as labelled placeholders (`در انتظار تصمیم مالک`) with no default numbers/roles/options. The documented valuation sample 20e9 IRR @ 100e6 IRR = 866.3604 g (B-03) is display-only design content; under approved Q-21 Definition B it displays 866.37 g customer buys / 866.36 g customer sells.
  - **No implementation:** application source, tests, migrations and existing selectors untouched; Q-17 is APPROVED 2026-12-24 (S-01–S-13; decision list §5); next eligible task in tracker order is **F02**.
- **Revision 3.4 changes (2026-12-24):**
  - **Q-02 (approved):** owner approved remediation batches B and C (`F01`–`F05`), preserving all business rules and security controls; F-08 remains deferred/backlog; real Kimia remains P01 pending/blocked. `F01`–`F05` → `ready` (dependency `T00` done). Q-02 removed from open gates; recorded in `OWNER-DECISIONS.md` §E, decision list §2/§5.
  - **Readiness after U01/U02 done:** `U01` (CustomerApp labels) and `U02` (CustomerApp min/max Persian digits) done 2026-12-24 with L3-real scripts `tests/e2e-real/20-customer-app-labels.cjs` (6/6) and `tests/e2e-real/21-customer-app-digits.cjs` (7/7). Task count **66**: done 8 (`T00`, `T01`, `Q01`, `E01`, `C10A`, `D01A`, `U01`, `U02`), ready 13 (`F01`–`F05`, `U03`, `C10B`, `UXC1`–`UXC5`, `D01B`), blocked-owner 27, blocked-prereq 8, blocked-external 1, deferred 9. Next eligible in tracker order: **F01**.
- **Revision 3.3 changes (2026-12-24):**
  - **Q-04/OI-25 (approved):** decimal **Half-up** rounding to two decimal places for all gold-weight calculations, regardless of buy/sell direction (`10.124 → 10.12 g`; `10.125 → 10.13 g`; `10.126 → 10.13 g`), preserving full calculation precision until the final rounding step; supersedes the earlier customer-favoring wording. `D01B` acceptance criteria updated; `D01B` → `ready` (dependency `D01A` done). — **WITHDRAWN by revision 3.6 (Q-21 customer-favorable direction); the Half-up rule was never implemented in tracked code and must not be implemented; see revision 3.6 above.**
  - **Q-03/OI-14 (partial):** **Kimia is the authoritative source of customer balances** when Kimia, Ganjineh and the settlement system disagree. The reconciliation owner and exact as-of rule are **not yet approved** and remain explicitly open — no policy invented. `D08A1` stays `blocked-owner` on that remainder; `D08B1` stays blocked on Q-12.
  - **Mockup-B implementation audit + corrective plan:** `docs/review/2026-12-24-mockup-b-implementation-audit.md` (screens/components/roles/themes/viewports, side-by-side captures, 13 genuine gaps G-01…G-13 after the UXC1 addendum, approved deviations/demo-only/fixture-only distinguished) and `docs/review/2026-12-24-mockup-b-ui-corrective-plan.md` (Sonnet-ready cards `UXC1`–`UXC5`, files, E2E IDs, acceptance/stop conditions). Cards are added to the tracker order after `C10U` (`dependsOn: ["T00","E01"]`, approved design baseline only — no new policy/screen). **UXC1 addendum:** full login composition per approved Mockup B, production-safe copy, and explicit owner visual acceptance of side-by-side desktop/mobile light/dark screenshots before done.
  - **Readiness reconciliation after E01, C10A, D01A done:** `U01`, `U02`, `U03`, `C10B`, `D01B`, `UXC1`–`UXC5` → `ready`; `E04`, `E05`, `E06` → `blocked-owner` (open owner gates Q-07/Q-08, Q-09/Q-10/Q-11, Q-14); all other statuses re-verified against `dependsOn` and recorded owner gates. Task count: **66** (done 6, ready 10, blocked-owner 32, blocked-prereq 8, blocked-external 1, deferred 9). Next eligible in tracker order: **U01**.
- **Planning correction 2026-12-23 (Q01 findings):** added `C10A`, `C10B`, `C10U` for the approved 2026-12-21 C-10/OI-11 member-discovery baseline; `E01` is ordered before `U01`–`U03` and is a `dependsOn` prerequisite of every UI card (`*U`) and `E02`–`E06`. No approved decision changed; no implementation started.
- **Primary requirements source:** `Settlement_Discovery_v0.9_FA.docx` (draft v0.9, 899 non-empty paragraphs, Ch 1–20, BR-01…BR-24, OI-01…OI-27). Owner decisions override it.
- **Binding companion files:**
  - `docs/review/2026-12-23-task-breakdown.md` — one card per Sonnet session, with exact files, interfaces, state transitions, steps, E2E scenarios, acceptance commands, rollback and stop conditions.
  - `docs/review/2026-12-23-decision-list.md` — documented rules, approved owner decisions, proposals, genuinely unresolved owner decisions (narrowed), and deferred decisions kept out of the critical path (revision 3.4).
  - `docs/review/2026-12-23-task-breakdown.md` — one card per Sonnet session (revision 3.4).
  - `docs/review/2026-12-23-task-tracker.json` — authoritative machine-readable tracker; **per-task gate evidence** lives in each task entry (revision 3.4, 66 tasks).
  - `docs/review/2026-12-23-kickoff-prompt.md` — copy-ready fresh-session prompt (revision 3.4).
  - `docs/review/2026-12-23-independent-review-requirements-validation.md` — evidence-backed review report.
  - `docs/review/2026-12-24-mockup-b-implementation-audit.md` — Mockup-B implementation audit report (gaps G-01…G-13 incl. login-composition G-13 from the owner addendum; approved deviations distinguished).
  - `docs/review/2026-12-24-mockup-b-ui-corrective-plan.md` — Sonnet-ready corrective cards `UXC1`–`UXC5` (triaged to the audit gaps).
- **Historical files preserved (not edited, not used for new selection):** MVP `progress.json` (32/32 done), `tasks/Acceptance.csv`, `tasks/S01…S26.md`, `handoffs/S*.md`, `docs/review/mockup-b/progress.json`, `docs/review/discovery-v0.9/progress.json`, `docs/review/2026-12-22-discovery-v0.9-sonnet-replan.md`.
- **Code baseline:** `main` at `9179c28f1cdbac562dce780e511458a094b07c8a` (Q-17 UI/UX design pack + tracker rev 3.5; remote verified), preceded by `188c93647c36841d962773ccadeb7c0a9bb33f99` / `83152066002545bd531e11e7233a813dbf5bbaf3` (F01 done), schema v16 (`RuntimeStore.CurrentSchemaVersion = 16`, D01A); 32/32 MVP done, S26 done, UX-B1…B6 done, UI-DATE-FA done, D11 done, **E01, C10A, D01A, U01, U02, F01 done** (real E2E harness `tests/e2e-real/` with `20`/`21` L3-real scripts).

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
| 1 | Safe remediation + evidence infrastructure | `Q01`, `E01`, `F01`…`F05`, `U01`…`U03`, `C10A`, `C10B`, `C10U`, `UXC1`…`UXC5` | Plan approval; `F01`…`F05` Q-02 approved 2026-12-24 (ready; F-08 deferred, real Kimia pending); `C10B` ready; `C10U` Q-17 approved 2026-12-24 (S-01/S-01b) but blocked-prereq on `C10B`; `UXC1` done additionally requires explicit owner visual acceptance |
| 2 | Trade / obligation foundation | `D01A`, `D01B`, `D01C`, `D01D`* | `D01A` done; `D01B` Q-21 Definition B approved 2026-12-24 (**ready**); `D01C` blocked-owner Q-23 due date (Q-21 resolved via D01B); `D01U` Q-17 approved 2026-12-24 (S-02) but blocked-prereq on D01C/Q-23; * `D01D` owner answer Q-05 |
| 3 | Credit & netting | `D08A1`, `D08A2`, `D08AU`, `D08B1`, `D08BU` | `D01C`, OI-14, credit classification decision |
| 4 | Receipt multi-obligation | `D05A1`, `D05A2`, `D05U` | `D01C` |
| 5 | Allocation v2 | `D02A`, `D02B1`, `D02B2`, `D02BU` | `D01C`, OI-26 |
| 6 | End-of-day operations | `D03A1`, `D03A2`, `D03U`, `D04A`, `D04B`, `D04U` | `D01C`, `D02B1`, OI-04 |
| 7 | Collection & surplus | `D06A1`, `D06AU`, `D06B1`, `D06BU` | `D01C`, `D05A2`, OI-05/OI-06 |
| 8 | Masking & authority | `D07A`, `D07U`, `D09A`, `D09B`, `D09U` | OI-08 / OI-09/OI-10/OI-12/C-09 |
| 9 | Cross-workstream real E2E acceptance | `E02`, `E03`, `E04`, `E05`, `E06` | Feature cards done; harness `E01` done |
| 10 | Ganjineh / external | `D10` | External contract + C-06/C-12/OI-23 |
| Deferred | Kept-current conflicts, waivers, backlog | `D03A3`, `D03B`, `D06C`, `D07C`, `D08C`, `D12`, `D13`, `D14`, `S26B` | see §7 |

`*` blocked-owner. All UI cards (`*U`) additionally require owner UI/UX approval (Q-17) for new screens and `E01` done for L3-real browser E2E (`E01` is done). `C10A`/`C10B`/`C10U` implement the approved 2026-12-21 C-10/OI-11 member-discovery baseline (observation model + `chat_member` intake + `/member` fallback; owner/operator APIs, leave flag + operator notification/ack, Operator/Accountant-only role assignment; member picker + notification UI). Q-15 permissions/member-management detail remains open for `D10`/external and is not decided by these cards. `UXC1`–`UXC5` are corrective fixes for existing screens only (audit G-01…G-13) against the already-approved mockup-B baseline: no new screen, no new control, no policy, no server/API/authz change; each requires a new L3-real script in `tests/e2e-real/`. **UXC1** additionally implements the full approved login composition with production-safe content and requires explicit owner visual acceptance of the side-by-side desktop/mobile light/dark gallery before done (`GVIS`; no new Q-17, no fake role selection, authentication unchanged).

**Mockup-B implementation audit (2026-12-24):** `docs/review/2026-12-24-mockup-b-implementation-audit.md` inspected the implemented application in isolated loopback panels across login, all roles, desktop/mobile, light/dark, compared every designed screen/component against `docs/review/goldsettle-mockup-B-gold-ledger.html` and `docs/review/mockup-b/reference/`, captured side-by-side screenshots (temp only) and recorded **13 genuine gaps** (5 Medium: G-01 wrong-token feedback, G-02 support non-access state, G-03 dashboard detail nav active state, G-07 customer/dossier filter grid alignment, **G-13 login full composition vs approved Mockup B (owner login visual-quality addendum 2026-12-24: missing heading/hierarchy/intro/helper/footer slot; demo-only content must be adapted to production-safe content without fake role selection or auth change; side-by-side screenshots + explicit owner visual acceptance)**; 8 Low: G-04 7-tile metrics balance, G-05 period action layout, G-06 login card radius, G-08 h1/h2 weight 800, G-09 page container width/padding, G-10 empty/list/reduced-motion normalization, G-11 `.danger`/`.sm` button variants, G-12 activity label coverage + review placeholder). Approved deviations (e.g. real settlement-chain data, Persian dates, conservative approval fail-closed), demo-only mockup features (tour, demo charts/avatars, role picker/demo links/simulator/prefilled key on login), and fixture-only noise (e.g. synthetic `verified` notice status from S22 fixture data) are explicitly excluded and are **not** gaps. The corrective plan maps each gap to `UXC1`–`UXC5` with files, E2E IDs, acceptance and stop conditions. No app/test code was modified by the audit.

## 2. Authoritative execution order and readiness

Order is exactly the tracker `order` array (reconciled 2026-12-24, revision 3.6 final). Status values: `done`, `ready`, `blocked-owner` (open owner/UI gate), `blocked-prereq` (unmet dependency), `blocked-external`, `deferred`. Current counts: 68 tasks — done 9 (`T00`, `T01`, `Q01`, `E01`, `C10A`, `D01A`, `U01`, `U02`, `F01`), ready 12 (`F02`–`F05`, `U03`, `C10B`, `UXC1`–`UXC5`, `D01B`), blocked-owner 23, blocked-prereq 14, blocked-external 1 (`D10`), deferred 9. **Next eligible in order: `F02`.** Deferred tasks are not listed in the active table below; they remain in the tracker `order`/`tasks`. UI cards (`C10U`, `D01U`, `D08AU`, `D08BU`, `D05U`, `D02BU`, `D03U`, `D04U`, `D06AU`, `D06BU`, `D07U`, `D09U`, `D01DU`) have **Q-17 approved 2026-12-24 (S-01–S-13)**; they remain blocked by their dependencies/other owner gates only (see table).

| # | ID | Title | dependsOn | Owner/UI gate | Status (reconciled 2026-12-24) |
|---|---|---|---|---|---|
| 1 | T00 | Record existing + new decisions; activate tracker | — | Q-00 plan approval; records already-approved decisions | done |
| 2 | T01 | Doc/README/stale-prompt reconciliation | T00 | — | done |
| 3 | Q01 | BR/OI/decision/finding → task/evidence register | T00 | — | done |
| 4 | E01 | Real browser→API→PG E2E harness + baseline journey | T00 | plan approval | done |
| 5 | F01 | F-03: read-only GET / RecoveryHeld | T00 | Q-02 approved 2026-12-24 (batch B) | done |
| 6 | F02 | F-04: contiguous ID validation | T00 | Q-02 approved 2026-12-24 | ready |
| 7 | F03 | F-05: Telegram unauthorized-write throttle | T00 | Q-02 approved 2026-12-24 (batch C) | ready |
| 8 | F04 | F-06: constant-time owner code | T00 | Q-02 approved 2026-12-24 | ready |
| 9 | F05 | F-07: injected clock in AddOfflineSample | T00 | Q-02 approved 2026-12-24 | ready |
| 10 | U01 | CustomerApp labels `successful`/`corrected` | T00, E01 | plan approval | done |
| 11 | U02 | CustomerApp min/max Persian digits | T00, E01 | plan approval | done |
| 12 | U03 | Persistent manager-policy confirmation | T00, E01 | plan approval | ready |
| 13 | C10A | Member observation model + chat_member intake + /member enrollment fallback | T00 | plan approval | done |
| 14 | C10B | Owner/operator member APIs + leave flag/notification + restricted role assignment | C10A | plan approval (approved C-10/OI-11 baseline; Q-15 permissions detail not decided) | ready |
| 15 | C10U | Member picker + operator leave notification UI | C10B, E01 | Q-17 approved 2026-12-24 (S-01/S-01b); depends C10B (ready) | blocked-prereq |
| 16 | UXC1 | Login full composition (owner visual-quality concern), access-state UX and explicit owner visual acceptance (G-01, G-02, G-06, G-13) | T00, E01 | approved mockup-B design baseline (2026-12-22; UX-B6 G10 2026-12-23) + owner login visual-quality instruction 2026-12-24; explicit owner visual acceptance required before done | ready |
| 17 | UXC2 | Dashboard nav active state, metric balance and period action layout (G-03…G-05) | T00, E01 | approved mockup-B design baseline (2026-12-22; UX-B6 G10 2026-12-23) | ready |
| 18 | UXC3 | Customer and dossier filter grid alignment (G-07) | T00, E01 | approved mockup-B design baseline (2026-12-22; UX-B6 G10 2026-12-23) | ready |
| 19 | UXC4 | Typography, page container, base elements and reduced motion (G-08…G-10) | T00, E01 | approved mockup-B design baseline (2026-12-22; UX-B6 G10 2026-12-23) | ready |
| 20 | UXC5 | Action button variants and Persian label coverage (G-11, G-12) | T00, E01 | approved mockup-B design baseline (2026-12-22; UX-B6 G10 2026-12-23) | ready |
| 21 | D01A | Trade registration/approval (no obligation/posting) | T00 | plan approval | done |
| 22 | D01B | Moznea valuation | D01A | **Q-21/OI-25 APPROVED 2026-12-24 — Definition B: customer-favorable rounding (CompanySale customer buys → ceiling; CompanyPurchase customer sells → floor; exact 2dp unchanged; weight-only; full precision until final rounding; label moznea-v2); Half-up withdrawn** | ready |
| 23 | D01C | Obligation creation + mock-Kimia trade posting | D01A, D01B | **Q-23/AMB-05 pending: initial obligation due date rule** (Q-21 resolved via D01B) | blocked-owner |
| 24 | D01U | Trade registry, approval, valuation, obligation and mock posting UI (S-02; new 2026-12-24) | D01C, E01 | Q-17 approved 2026-12-24 (S-02); Q-21 Definition B approved; Q-23 via D01C pending | blocked-prereq |
| 25 | D01D | Post-approval trade edit/cancel | D01C | **Q-05 remainder: post-approval/posting edit-cancel authority only** | blocked-owner |
| 26 | D01DU | Post-approval trade amendment/cancel UI (S-13; new 2026-12-24) | D01D, E01 | Q-17 approved 2026-12-24 (S-13); **Q-05 remainder open** | blocked-owner |
| 27 | D05A1 | Multi-obligation receipt share model/matching | D01C | **Q-22/AMB-04 pending: obligation selection/order when receipt < total** (one direct customer; separate shares; ambiguous → human review documented) | blocked-owner |
| 28 | D05A2 | Multi-obligation posting/recheck/duplicate guards | D05A1 | plan approval (via D05A1/Q-22) | blocked-prereq |
| 29 | D05U | Multi-obligation shares UI | D05A2, E01 | Q-17 approved 2026-12-24 (S-05); Q-22 via D05A2 | blocked-prereq |
| 30 | D08A1 | Credit ceiling config + consumption ledger API | D01C | **Q-03 remainder / OI-14: reconciliation owner + exact as-of rule (Kimia authoritative balance source approved 2026-12-24)** | blocked-owner |
| 31 | D08A2 | Credit enforcement (increase vs reduce) | D08A1 | classification approved by owner B-02 (2026-12-23); no open owner gate | blocked-prereq |
| 32 | D08AU | Credit dossier UI | D08A2, E01 | Q-17 approved 2026-12-24 (S-03); Q-03 remainder via D08A1/D08A2 | blocked-prereq |
| 33 | D08B1 | Manual free-portion netting backend | D01C, D08A1 | **Q-12 remainder: agreement-evidence format only** | blocked-owner |
| 34 | D08BU | Netting UI | D08B1, E01 | Q-17 approved 2026-12-24 (S-04); **Q-12 remainder open** | blocked-owner |
| 35 | D02A | Allocation criteria settings + preview reasons | D01C | **Q-07 numerical limits/thresholds + Q-24/AMB-07 pending: criteria catalogue/definitions/tie-break only** | blocked-owner |
| 36 | D02B1 | Bipartite planner backend | D02A | Q-07 remainder + Q-24/AMB-07 (criteria catalogue/tie-break) | blocked-owner |
| 37 | D02B2 | Manual preview edit + stale versions + free-balance re-run | D02B1 | Q-07 remainder + Q-24/AMB-07 | blocked-owner |
| 38 | D02BU | Allocation preview/edit UI | D02B2, E01 | Q-17 approved 2026-12-24 (S-06); Q-07/Q-24 via D02B2 | blocked-prereq |
| 39 | D03A1 | Carry-over selection backend (no deadline change) | D01C | **Q-25/AMB-13 pending: carry-over effective due date and overdue effect** | blocked-owner |
| 40 | D03A2 | Next-day allocation run | D03A1, D02B1 | plan approval (via D03A1/Q-25 + D02B1/Q-24) | blocked-prereq |
| 41 | D03U | Carry-over UI | D03A2, E01 | Q-17 approved 2026-12-24 (S-07); Q-25 via D03A2 | blocked-prereq |
| 42 | D04A | Reallocation proposal/auth/in-flight check | D03A2 | **Q-08 remainder: authority + acceptable in-flight evidence** | blocked-owner |
| 43 | D04B | Reallocation execution/link/over-collection/concurrency | D04A | Q-08 remainder | blocked-owner |
| 44 | D04U | Reallocation UI | D04B, E01 | Q-17 approved 2026-12-24 (S-08); **Q-08 remainder open** | blocked-owner |
| 45 | D06A1 | Positive collection confirmation backend | D01C, D05A2 | **Q-09 remainder: evidence, responsible role, objection period** | blocked-owner |
| 46 | D06AU | Collection UI | D06A1, E01 | Q-17 approved 2026-12-24 (S-09); Q-09 via D06A1 | blocked-prereq |
| 47 | D06B1 | Surplus disposition backend | D01C, D05A2 | **Q-10 remainder: approved disposition options and decision authority** | blocked-owner |
| 48 | D06BU | Surplus disposition UI | D06B1, E01 | Q-17 approved 2026-12-24 (S-10); Q-10 via D06B1 | blocked-prereq |
| 49 | D07A | Receipt masking copy backend | — | **Q-11 remainder: precise redaction policy only (existing controls continue)** | blocked-owner |
| 50 | D07U | Masking policy UI | D07A, E01 | Q-17 approved 2026-12-24 (S-11); Q-11 via D07A | blocked-prereq |
| 51 | D09A | Authority ceilings + second approval backend | — | **Q-14 remainder: actual staff roles + numerical authority ceilings (sample table NOT approved)** | blocked-owner |
| 52 | D09B | Queue long-stop backend | — | **Q-14 remainder: warning duration** | blocked-owner |
| 53 | D09U | Authority/queue UI | D09A, D09B, E01 | Q-17 approved 2026-12-24 (S-12); **Q-14 remainder open** | blocked-owner |
| 54 | D10 | Ganjineh adapters/identity/migration | D01C | external + Q-15 remainder (permissions/member management) + Q-26/AMB-14 (similarity/identity-proof threshold); migration deferred B-14 | blocked-external |
| 55 | E02 | XE2E: trade→obligation→credit→settlement | D01C, D08A2, D05A2, D08AU, D01U, E01 | plan approval | blocked-prereq |
| 56 | E03 | XE2E: over-ceiling customer can still repay | D08A2, E01 | plan approval | blocked-prereq |
| 57 | E04 | XE2E: allocation v2→carry-over→reallocation | D02B2, D03A2, D04B, E01 | Q-07/Q-08 remainders | blocked-owner |
| 58 | E05 | XE2E: receipt→multi-obligation→collection→surplus/masking | D05A2, D06A1, D06B1, D07A, E01 | Q-09/Q-10/Q-11 remainders | blocked-owner |
| 59 | E06 | XE2E: authority/second approval/queue + S26 release regression | D09A, D09B, E01 | Q-14 remainder | blocked-owner |

**Readiness contradictions resolved (updated 2026-12-24 rev 3.6 after Q-21 Definition B approval, Q-22…Q-26 clarification gates, Q-03/Q-04 history, and E01/C10A/D01A/U01/U02/F01 done):**
- **Readiness reconciliation 2026-12-24 (rev 3.6):** with `E01`, `C10A`, `D01A`, `U01`, `U02`, `F01` done and the plan approved, `F02`–`F05` (deps `T00`), `U03` (deps `T00`+`E01`), `C10B` (dep `C10A`), `UXC1`–`UXC5` (deps `T00`+`E01`, approved baseline; UXC1 done additionally requires explicit owner visual acceptance) and `D01B` (dep `D01A` + Q-21 Definition B approved 2026-12-24) are `ready`. `D01C` is `blocked-owner` (Q-23 initial obligation due date; Q-21 resolved); `D03A1` and `D05A1` are `blocked-owner` (Q-25/AMB-13; Q-22/AMB-04); `D02A`–`D02BU` are `blocked-owner` (Q-07 + Q-24/AMB-07); `D05A2` and `D03A2` remain `blocked-prereq` on their blocked backends; `D10` remains `blocked-external`. All other statuses re-verified; no completed work or historical evidence altered.
- **`D01B` ready — Q-21/OI-25 Definition B approved 2026-12-24:** owner approved «round gold weight consistently in the customer's favor for every transaction, not only midpoint ties. For CompanySale (customer buys gold), round up to two decimals. For CompanyPurchase (customer sells gold), round down to two decimals. Keep the agreed monetary amount unchanged and preserve full calculation precision until the final rounding step. For example, 10.124 g becomes 10.13 g for a customer purchase and 10.12 g for a customer sale. An exact two-decimal value remains unchanged.» `CompanySale = 1` (customer buys) → ceiling; `CompanyPurchase = 2` (customer sells) → floor; exact 2dp unchanged; weight only (`AmountIrr`/`Obligation.OriginalIrr` exact); full precision until the single final rounding step; label `moznea-v2`; coefficient 4.331802/750 gold (B-03). Vectors: 10.1210/10.1240/10.1249/10.1250/10.1251/10.1260/10.1290 → 10.13 buy / 10.12 sell; 10.1200→10.12 both; 10.1300→10.13 both; 20e9 @ 100e6 = 866.3604 → 866.37 buy / 866.36 sell; 12e9 @ 100e6 = 519.81624 → 519.82 buy / 519.81 sell. Half-up withdrawn and never implemented. `D01C` has not run and depends on `D01B` done + Q-23.
- **`D01A` is done** (creates no obligation and no financial effect; drafts/approval only; draft edit/reject before approval approved B-04).
- **`D08A1` (blocked-owner Q-03 remainder):** Kimia is the **authoritative source of customer balances** when Kimia, Ganjineh and the settlement system disagree (owner 2026-12-24); the **reconciliation owner** and **exact as-of rule** are not approved and remain explicitly open — no policy invented. `D08A1` consumes obligations produced by `D01C`, not trades.
- `D08A2` classification is approved by B-02 (debt-increasing new debt; debt-reducing repayment; neutral reservations/introductions; collection confirmation does not re-apply effect); it is `blocked-prereq` only because it depends on `D08A1`.
- `D09B` does **not** depend on `D09A`; only the warning duration (Q-14 remainder) is open; shared queue/exclusive handling/return/release/audit are defined (B-11).
- `D03A1` does **not** depend on OI-02; B-12 preserves mandatory amount and carry-over is obligation-level only.
- `D07A` has no dependency on D01C; existing confidentiality controls continue until the precise redaction policy (Q-11 remainder) is approved.
- `D08B1` remains blocked only on the agreement-evidence format (Q-12 remainder); all other netting rules are approved (B-10/OI-16).
- Deferred decisions (score formula, retention/export, migration details, outage extras, real Kimia access) are kept out of the critical path; see decision list §6.
- All UI cards are separate; **Q-17 approved 2026-12-24 (S-01–S-13)** so UI approval is no longer a blocker, but each UI card still requires its backend dependencies done and its remaining owner gates (see table).
- **`E01` is ordered before `U01`–`U03` and is a `dependsOn` prerequisite of `U01`–`U03`, every `*U` card and `E02`–`E06`.** `G3` requires real browser→API→PostgreSQL evidence; fixture-intercepted `tests/e2e/01…13-*.cjs` are supplementary L1 only. A UI card cannot start before `E01` is done.
- **`C10A` → `C10B` → `C10U`** implement the approved 2026-12-21 C-10/OI-11 baseline; `C10U` additionally depends on `E01` and Q-17. Q-15 permissions/member-management details remain open for `D10`/external and are not decided by these cards; no auto-revoke on leave; bot admin is not required.

## 3. Dependency resolutions (binding)

### 3.1 Trade / obligation chain `D01A → D01B → D01C → D01D`
- **D01A** (`server/Trades.cs`): `Trade` records + explicit registration + staff review + approval by a staff member other than the registrant + Ganjineh trade-ID idempotency/conflict/review. States: `draft → pending_approval → approved | rejected`; draft trades may be edited or rejected before approval (owner clarification B-04, 2026-12-23, p.9), preserving history. No `Obligation`, no Kimia call, no financial effect. `ApprovedBy != CreatedBy` fail-closed; only explicit announcement counts; missing ID + similar payload lands in human review (no obligation).
- **D01B** (Q-21/OI-25 **Definition B APPROVED 2026-12-24**: customer-favorable rounding — `CompanySale = 1` customer buys → round up/ceiling; `CompanyPurchase = 2` customer sells → round down/floor; exact 2dp unchanged; weight only (`AmountIrr`/`Obligation.OriginalIrr` exact); full precision until the single final rounding step; Half-up withdrawn; label `moznea-v2`): computes and stores moznea valuation (`MozneaIrr`, `AmountIrr`, `Unit`, `WeightGramsX100`, `WeightState`, formula version). Documented coefficient **4.331802**, gold weight **750**, full calculation precision and two decimal places (owner clarification B-03, p.9). Vectors (exact → CompanySale buy / CompanyPurchase sell): 10.1210 → 10.13 / 10.12; 10.1240 → 10.13 / 10.12 (owner example); 10.1249 → 10.13 / 10.12; 10.1250 → 10.13 / 10.12; 10.1251 → 10.13 / 10.12; 10.1260 → 10.13 / 10.12; 10.1290 → 10.13 / 10.12; 10.1200 → 10.12 / 10.12; 10.1300 → 10.13 / 10.13; 20e9 IRR @ 100e6 IRR = 866.3604 → 866.37 / 866.36; 12e9 @ 100e6 = 519.81624 → 519.82 / 519.81. Preserve the original Ganjineh trade ID; similar announcements without proof of identity go to human review. `approved → valued`. Missing/zero moznea or unknown unit rejected, never guessed. No posting.
- **D01C** (depends D01A + D01B (ready; Q-21 Definition B approved); **Q-23/OI-25 initial obligation due date open**): creates `Obligation` only from `valued` trades; one obligation per trade, side per approved direction; `Obligation.Due` is populated only from the owner-approved Q-23 rule (stop if unanswered; no guessed default); then mock-Kimia posting with stable key, lookup-before-retry, opaque two refs, partial/unknown recovery. `valued → obligation_created → posting_pending → posted | unknown | failed`. No posting while draft/pending/rejected/not-valued; no real Kimia; no funds transfer. Ganjineh trade ID is preserved as an opaque dedupe string until D10 verifies identity mapping; never treated as verified customer identity.

### 3.1.1 Customer-favorable rounding (Q-21) — affected calculations, files and tests

- **Affected calculation (only one):** the 750-gold moznea weight in D01B — `weightGrams = (AmountIrr / MozneaIrr) × 4.331802`, stored as `WeightGramsX100` (string hundredths) with `WeightState`, `FormulaVersion` and rule id. All IRR amounts remain exact integer IRR (`AmountIrr`, `Obligation.OriginalIrr`); no IRR amount is rounded or re-derived from the rounded weight. Full decimal precision until the single final rounding step; no `double`, no intermediate rounding.
- **Decision state:** **Q-21/OI-25 Definition B APPROVED 2026-12-24** — customer-favorable rounding for every transaction (not only midpoint ties): `CompanySale` (customer buys) → round up/ceiling to 2 decimals; `CompanyPurchase` (customer sells) → round down/floor to 2 decimals; exact 2dp unchanged; weight only (`AmountIrr`/`Obligation.OriginalIrr` exact); full decimal precision until the single final rounding step; label `moznea-v2`. Half-up (former Q-04) is withdrawn. Boundary vectors in `OWNER-DECISIONS.md` §F.1 (10.1240 → 10.13 buy / 10.12 sell; 10.1290 → 10.13 buy / 10.12 sell; 20e9 @ 100e6 = 866.3604 → 866.37 buy / 866.36 sell).
- **Source files in scope when D01B is implemented:** `server/Trades.cs` (valuation computation/rounding helper, persistence, audit); `tests/GoldSettle.Tests/TradeTests.cs` (L2 boundary vectors, validation, persistence, no financial side effect). Existing `server/Trades.cs` today only carries the null `WeightGramsX100`/`WeightState` fields; `tests/GoldSettle.Tests/TradeTests.cs:84-85` asserts null — **no valuation/rounding code exists, so no corrective application-code card is required**.
- **UI/Downstream files in scope (Q-21 approved; after Q-23 approval; Q-17 approved 2026-12-24):** `web/src/main.jsx` (D01U valuation preview/subpanel, computed by server; no duplicated rounding logic; Definition B wording/values: 866.37 g customer buys / 866.36 g customer sells for 20e9 @ 100e6), `tests/e2e-real/15-trade-registry.cjs` (`E2E-D01U-3` asserted against Definition B vectors; never Half-up), `docs/review/2026-12-23-ui-specs.md` §4 (amendment 2026-12-24b), `docs/review/2026-12-24-q17-ui-implementation-plan.md` §3, `docs/review/ui-design-2026-12-24/prototype.js` (all updated to Definition B in rev 3.6).
- **Tests / scenarios affected:** `E2E-D01B-1`…`E2E-D01B-5` (D01B; Definition B vectors listed in the card); `E2E-D01U-3` (D01U; Definition B vectors; never Half-up). Existing tests contain no gold-weight rounding assertions.
- **Verified no-Half-up search:** `git grep -n -iE "4.331802|MidpointRounding|AwayFromZero|WeightGramsX100|moznea-v" -- server web/src tests` → only `server/Trades.cs:8,89` and `tests/GoldSettle.Tests/TradeTests.cs:84-85` (null field/assertion); no `4.331802`/`MidpointRounding`/`AwayFromZero` in source.
- **Unrelated rounding code — do NOT change:** `server/ReceiptRaster.cs:250` (pixel coordinates), `web/src/persianDate.js` (calendar floors), `tests/e2e/lib/controls.cjs:70` and `tests/e2e/run-all.cjs:17` (test geometry/percent).
- **D01D** (blocked Q-05 remainder: post-approval/posting amendment and cancellation authority): draft edit/reject before approval is approved (B-04); post-approval edit/cancel only per owner answer; active allocation/posting guards; append-only history; no silent deletion; preserve financial history. Cannot run before D01C.

### 3.2 Credit chain `D08A1 → D08A2 → D08AU`; netting `D08B1 → D08BU`
- **D08A1** (blocked-owner Q-03 remainder / OI-14: reconciliation owner + exact as-of rule): **Kimia is the authoritative source of customer balances when Kimia, Ganjineh and the settlement system disagree (owner 2026-12-24, `OWNER-DECISIONS.md` §E); the reconciliation owner and exact as-of rule remain explicitly open** — do not assume a new internal ledger is authoritative or sum conflicting snapshots; record the open remainder as a blocker until the owner answers. Then: ceiling per verified customer identity set only by manager/owner approved action; consumption derived from valid outstanding obligations/receipts across channels without double-counting; reservations and account introductions never counted as debt; unknown = `null` (never 0/unlimited); history/audit; contract API `GET /api/customers/{id:guid}/credit`, `POST /api/customers/{id:guid}/credit-ceiling` (+ preview/confirm). No score; no enforcement yet. `MinimumCreditIrr` remains a separate minimum-credit restriction and is never repurposed as a maximum-debt ceiling.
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

### 5.2 Harness task `E01` (done 2026-12-23; prerequisite for every UI card)
New `tests/e2e-real/` harness, modeled on the existing fixture generation and real-panel smoke:
- files: `tests/e2e-real/lib/harness.cjs` (starts/stops disposable server + PG DB, generates config with synthetic tokens, asserts no non-loopback requests, asserts zero intercepted `/api/**` requests), `tests/e2e-real/lib/seed.cjs` (seeds via public APIs or a test-only fixture generator gated by env, never a production backdoor), `tests/e2e-real/01-baseline-login-dashboard-report.cjs`, `tests/GoldSettle.Tests/RealE2EFixture.cs` (xunit fixture generator gated by `GOLDSETTLE_REAL_E2E_FIXTURE`, mirroring `CustomerAppTests` fixture generation).
- baseline journey: login with synthetic staff key → dashboard renders from real API/PG → D11 manager report section shows seeded report → logout/role switch. Assertions hit real DB state via API reads.
- commands/env documented in `tests/README.md`; Playwright/Chromium external as today; `GOLDSETTLE_TEST_PG` disposable only.
- **`E01` is a prerequisite of `U01`–`U03`, every UI card (`*U`, including `UXC1`–`UXC5`), and `E02`–`E06`; `E01` is done** (harness `tests/e2e-real/lib/{harness,seed}.cjs`, baseline `01-baseline-login-dashboard-report.cjs`, `E2E-E01-1` 8/8 real browser→API→PostgreSQL). No UI-card `G3` may use a fixture-intercepted test (`tests/e2e/01…13-*.cjs`) as acceptance; those remain supplementary L1. New UI/UX work (`U01`–`U03`, `UXC1`–`UXC5`) adds its own `tests/e2e-real/*.cjs` script on this harness.

### 5.3 Cross-workstream real browser→API→PG scenarios (cards `E02`…`E06`)
| ID | Journey | Required interactions/assertions | Prerequisite |
|---|---|---|---|
| E02 | `XE2E-01` trade → obligation → credit → receipt → settlement | register trade as operator (UI) → second staff approves via real private-approval flow → obligation visible in dossier → credit ceiling/consumption shown → upload/match/post receipt → balance reduces; assert registrant cannot approve, draft has no obligation, restoration across page reload | D01C, D08A2, D05A2, D08AU, D01U |
| E03 | `XE2E-02` over-ceiling repayment | manager sets low ceiling; consume above it via seeded valid outstanding; customer/operator posts repayment through real panel/API; assert receipt posting succeeds and reduces debt; assert new debt-increasing allocation is blocked/review per B-02 | D08A2 |
| E04 | `XE2E-03` allocation v2 → carry-over → reallocation | two-account A/B coverage preview/edit/confirm via real UI → select partial obligation to carry over → next-day run → reallocate unpaid remainder with in-flight check → both pay, over-collection flagged; assert history links and no auto-release | D02B2, D03A2, D04B, UIs |
| E05 | `XE2E-04` receipt → multi-obligation → collection → surplus/masking | one receipt settles 3 obligations → collection confirmation → overage split/disposition → recipient message uses approved summary/masking policy; assert one Kimia pair, shares sum gross, original preserved, no cumulative/remaining unless C-01 reversed | D05A2, D06A1, D06B1, D07A, UIs |
| E06 | `XE2E-05` authority/second approval/queue + release | second-approval flow blocks above-ceiling action; queue claim past long-stop warns/escalates; S26 release stop/resume/rollback still works through real panel/API | D09A, D09B, D09U |

Each E card runs the fixed commands in task breakdown §E, captures API/DB assertions and a report JSON, and fails on any console/page error or non-loopback request.

## 6. UI/UX approval rule for new screens

- No new screen, tab, form, modal, or label group may be implemented without owner approval of its UI/UX spec **before coding**. The UI card must first add a spec section to `docs/review/2026-12-23-ui-specs.md` (or the decision list) and obtain owner approval recorded as its `G0` gate; otherwise the card stays `blocked-owner`.
- **Exception — corrective cards `UXC1`–`UXC5` (2026-12-24):** these fix existing implemented screens/components to match the **already-approved** Mockup-B baseline (owner 2026-12-22; UX-B6 G10 visual approval 2026-12-23) and the audit `docs/review/2026-12-24-mockup-b-implementation-audit.md`. They add no new screen/tab/form/control and change no label/name/selector or authz behavior, so no new Q-17 approval is required; `G0` records the approved design baseline and the exact audit gap IDs. **UXC1 addendum (owner login visual-quality instruction 2026-12-24):** it implements the full login composition with production-safe copy, no fake role selection and no auth change, and additionally requires **explicit owner visual acceptance** of the side-by-side desktop/mobile light/dark screenshot gallery before it may be marked done (`GVIS`; reject → stay in-progress, adjust, re-capture, re-submit). Behavior/new-screen cards (`C10U`, `D01U`, `D05U`, `D08AU`, `D08BU`, `D02BU`, `D03U`, `D04U`, `D06AU`, `D06BU`, `D07U`, `D09U`, `D01DU`) still require Q-17 (now **approved 2026-12-24, S-01–S-13**). **Q-17 design pack delivered 2026-12-24; approved 2026-12-24:** specs `docs/review/2026-12-23-ui-specs.md` rev 1.0 (S-01…S-13), plan `docs/review/2026-12-24-q17-ui-implementation-plan.md`, prototype/boards `docs/review/ui-design-2026-12-24/`. Each UI card's `G0` must quote the owner's approval of its screen code from `ui-specs.md` §18 (recorded 2026-12-24: «I have already approved all 13 Q-17 UI/UX designs (S-01–S-13).»); each card still checks its dependencies and remaining business gates.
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
  10. **Post-approval trade amendment/cancel (card `D01DU`, screen S-13):** links to obligation/order/posting, active allocation/payment lock notice, approved amendment/cancel fields and independent approval chain, append-only history; also blocked on Q-05.
- **Delivered design pack (2026-12-24; APPROVED 2026-12-24 — owner: «I have already approved all 13 Q-17 UI/UX designs (S-01–S-13).»):** `docs/review/ui-design-2026-12-24/` (prototype, boards, design system, index), `docs/review/2026-12-23-ui-specs.md` rev 1.0 (global contract §1, screens S-01…S-13 §3–§15, journeys J-01…J-05 §16, missing screens §17, pending approval register §18) and `docs/review/2026-12-24-q17-ui-implementation-plan.md` (per-card Sonnet instructions, L3-real E2E scenarios, commands, rollback, DoD, kickoff prompts). Approvals remain pending until the owner explicitly approves each screen code.
- Each UI card's task spec in the breakdown includes the exact fields/controls and requires Playwright real-browser E2E (`G3`) plus preserving existing selectors; the per-card exact implementation steps are in `docs/review/2026-12-24-q17-ui-implementation-plan.md`.

## 7. Requirement mapping (BR / OI / owner decisions / review findings)

### 7.1 Business rules BR-01…BR-24
| BR | Outcome | Task / verified evidence |
|---|---|---|
| BR-01 | Verified partial (customer registry) + external extension | `D10` deferred external; `CustomerProfile` verified; `D01A` adds trade type independent of channel |
| BR-02 | Implement | `D01A` |
| BR-03 | Implement (mock) | `D01C`; real Kimia P01 blocked |
| BR-04 | Implement approved parts; **Q-21/OI-25 Definition B approved 2026-12-24: customer-favorable gold-weight rounding** (CompanySale customer buys → ceiling; CompanyPurchase customer sells → floor; exact 2dp unchanged; weight-only; full precision until final rounding; label `moznea-v2`); Half-up withdrawn | `D01B` (coefficient 4.331802/precision/identity B-03; Q-21 Definition B approved — ready), `D01C` obligation (Q-23 due date) |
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
| OI-11 | Recorded baseline (leave flag + operator notification, bot admin not required, Operator/Accountant roles); member-management details open (B-13) | `C10A`, `C10B`, `C10U` (Q-17 approved 2026-12-24); Q-15 remainder → `D10`; keep representatives |
| OI-12 | Ganjineh users/calendar target architecture, keep local until authorized integration (B-13); member-management details open | Q-15 remainder → `D10` external |
| OI-13 | Approved C-05 + B-02 consumption rules | T00 records; `D08A1/A2/AU` |
| OI-14 | **Kimia is the authoritative source of customer balances when Kimia, Ganjineh and the settlement system disagree (owner 2026-12-24)**; reconciliation owner + exact as-of rule remain explicitly open (B-01 documented reference) | Q-03 remainder → `D08A1`, `D08B1` (blocked-owner) |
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
| OI-25 | Coefficient 4.331802/precision/2 decimals/ID preservation/human review approved (B-03); **Q-21/OI-25 Definition B APPROVED 2026-12-24: customer-favorable gold-weight rounding — `CompanySale` (customer buys) round up/ceiling, `CompanyPurchase` (customer sells) round down/floor, exact 2dp unchanged, weight-only, full precision until final rounding, label `moznea-v2`; 10.124 g → 10.13 buy / 10.12 sell; 20e9@100e6 → 866.37 buy / 866.36 sell; Q-04 Half-up withdrawn** | `D01B` ready; `D01C` blocked-owner Q-23 |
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
| C-10/OI-11 | Approved 2026-12-21 + B-11 queue rules | T00 records; `C10A`, `C10B`, `C10U` (Q-17 approved 2026-12-24); Q-15 remainder |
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
| RV-06 F-03…F-07 open | `F01`…`F05` ready (Q-02 approved 2026-12-24; not implemented yet); F-08 deferred/backlog |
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
See `docs/review/2026-12-23-decision-list.md` (Revision 3.6). It separates documented rules and 2026-12-24 clarification rulings (§1/§1.1), approved owner decisions (§2 — incl. Q-03/OI-14 Kimia authoritative balance source and Q-21/OI-25 Definition B customer-favorable rounding; Q-04 Half-up superseded), proposals (§3), genuinely unresolved decisions (§4 — Q-22/AMB-04, Q-23/AMB-05, Q-24/AMB-07, Q-25/AMB-13, Q-26/AMB-14, Q-03 remainder reconciliation owner/as-of rule, Q-05, Q-07…Q-12, Q-14, Q-15, Q-17), answered/superseded questions (§5), and deferred decisions out of the critical path (§6). **Q-00 plan approval was granted 2026-12-23**; the tracker `planApproved` is `true`. Unresolved owner gates are listed in decision list §4; the next eligible task in tracker order is `F02`; Q-17 UI/UX specs (S-01…S-13) in `docs/review/2026-12-23-ui-specs.md` (rev 1.0 + amendment 2026-12-24b) are APPROVED 2026-12-24 (Q-17 closed); Q-21 Definition B is approved and `D01B` is ready; all open business gates preserved.

## 10. Owner clarification pass B-01…B-19 — disposition summary

All 19 items were re-evaluated against `Settlement_Discovery_v0.9_FA.docx` (pages verified from the document) and recorded in `OWNER-DECISIONS.md` §D. No implementation was started.

| B | Documented/approved outcome | Remaining open | Task effect |
|---|---|---|---|
| B-01 | Kimia documented reference for documents/balances (p.22); **updated 2026-12-24: Kimia is the authoritative source of customer balances when Kimia, Ganjineh and the settlement system disagree** | Q-03 remainder (reconciliation owner + exact as-of rule) | `D08A1`/`D08B1` still blocked-owner, narrower |
| B-02 | Credit consumption rules (new debt ↑, repayment ↓, reservations/intros neutral, collection no re-apply, unknown not 0/unlimited) | none | `D08A2` classification gate satisfied; now blocked-prereq on `D08A1` |
| B-03 | Coefficient 4.331802, full precision, 2 decimals, 750 gold weight, preserve Ganjineh ID, similar no-proof → human review; **Q-21/OI-25 Definition B approved 2026-12-24: customer-favorable rounding (CompanySale customer buys → ceiling; CompanyPurchase customer sells → floor; exact 2dp unchanged; weight-only; full precision until final rounding; label `moznea-v2`); Q-04 Half-up withdrawn** | none — Q-21 resolved (Definition B) | `D01B` ready; `D01C` depends on `D01B` done + Q-23 due date |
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
