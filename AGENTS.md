# GoldSettle — one task per session

A request such as «برو از آخرین نقطه توسعه را ادامه بده» means execute this protocol. Do not rely on conversation memory. The user opens one session per task and keeps that session until the task is complete.

1. Inspect the latest remote main, current branch, dirty files, recent handoffs and any unmerged task work. Preserve unrelated work. If a task branch or PR is already in progress, resume it before selecting a fresh card. Never duplicate a task or force-push. If a completed PR awaits merge, report that state instead of starting another card.
2. Read progress.json, run `node scripts/next.mjs` and select exactly one card. With GitHub-only access read the JSON directly. Prefer the single active or blocked task, otherwise the first todo whose requires are done. If all are done, stop. The CSV backlog is a planning snapshot only. Read tasks/00-START.md, the selected tasks/Sxx.md, relevant acceptance rows and prerequisite handoffs. The original confidential PDF is intentionally excluded. The v2 cards contain the owner decisions. Do not invent missing policy.
3. Reconcile card assumptions with current code. State task ID, scope and checks in Persian. Mark only that task active and initialize handoffs/Sxx.md from tasks/HANDOFF.md. Record the starting Git SHA. Keep the same task through all follow-ups in this session. A later request to continue in this same session must not silently open the next task.
4. Implement and verify the card, including previous feature regressions. Use synthetic data, mock Kimia and isolated tests. Never publish secrets, private config, receipts or customer data. No production writes or real customer messages. Document discoveries instead of rewriting working code. No test run means no claimed test success.
5. Keep a recoverable checkpoint. Record completed work, exact outstanding step, tests and results, blockers, changes, rollback and paths in the handoff. If blocked mark blocked, ask a specific question and resume the same task when resolved. Do not skip ahead. On success mark done only with evidence for all required criteria. For linked scenarios requiring later cards, document the tested local contract and explicitly defer integrated proof to S25. Update applicable rows in tasks/Acceptance.csv only with evidence. Run the selector again to validate state. Its output is for the next session only.
6. Commit implementation, handoff and progress together with the task ID. Push is mandatory at the end of every task: commit and push the task's work (including handoff/tracker) to the authorized project branch, respecting branch protections and existing review workflow. Never leave completed task work only local. If push or merge is unavailable, state precisely where changes remain and how to resume; resume the push before closing the task. Verify the remote SHA and ensure the handoff is visible. If push or merge is unavailable, state precisely where changes remain and how to resume. Never claim the next session can see local-only changes. Report the task ID, evidence, current branch and SHA, unresolved items and next eligible ID in Persian. Stop. Only a fresh session starts the next task.

## Owner-approved MVP scope (2026-12-21)
The selector and `progress.json` cover the mock-only MVP. Real Kimia integration and external acceptance remain blocked under `tasks/P01-Kimia-Sandbox.md` and require separate authorization after MVP. Complete S24–S26 against the mock scope without passing unexecuted external scenarios or enabling real financial operations. When the 32 MVP cards are done, stop and report remaining external gates. Other blocked MVP work must still be resolved before proceeding.

## Owner-approved S25 acceptance scope

The owner requested final acceptance without load testing. S25 retains AC01–AC25, functional concurrency, the Tehran cutoff boundary, outage and replay, security and financial safety, and applicable regressions. Load, stress, throughput, peak-volume and performance benchmarks are deferred and unverified. P01 and S26 remain separate gates.

## Review-informed post-MVP workstream (updated 2026-12-28 — tracker revision 4.6, APPROVED 2026-12-28 §U: order V01 → V04 → V03; next eligible V01)

The MVP `progress.json` is complete (32/32) and remains **frozen as historical evidence**; `node scripts/next.mjs` is the frozen MVP selector only (prints MVP completion). It is **not** the post-MVP selector. Do not add MVP cards or modify completed handoffs, `tasks/Acceptance.csv` history, `docs/review/mockup-b/progress.json`, or `docs/review/discovery-v0.9/progress.json` history.

The authoritative plan, task breakdown, decision list, tracker and kickoff prompt for the next implementation sessions are:

- `docs/review/2026-12-23-consolidated-development-replan.md` (revision 4.4 — binding scope/order/mapping; staff/user management ACTIVE now under the existing 64-char access-key model via `C11B`/`C11U2`/`E08`; S-16 re-scoped, revised visual approval APPROVED 2026-12-26 (`OWNER-DECISIONS.md` §R; flag `STAFF-UI-APPROVAL` closed; C11U2 blocked-prereq on C11B only); authentication redesign and Product Analytics PENDING/DEFERRED; AUTH-DEP-1 closed; open owner gates Q-15/Q-26 only; flagged edges EDGE-Q03-1/EDGE-Q09-1/EDGE-Q09-2; retired scope D04A/D04B/D04U/S-08/D09A/D01DU/S-13)
- `docs/review/2026-12-23-task-breakdown.md` (one card per Sonnet session; revision 4.4 self-contained contracts; retired/deferred cards marked)
- `docs/review/2026-12-23-decision-list.md` (revision 4.4: documented rules, approved decisions incl. OWNER-DECISIONS §P rev 4.4, proposals, genuinely open owner gates Q-15/Q-26 only, flagged edges, deferred/retired items)
- `docs/review/2026-12-23-task-tracker.json` (authoritative tracker revision 4.4, **85 tasks**, with per-task `gates` evidence, `dependsOn`, `ownerGate`, `implementation`, `e2eScenarios`; top-level `order`, `revisionApproval`, `ownerReviewFlags`, `deferredWorkstreams`)
- `docs/review/2026-12-23-kickoff-prompt.md` (copy-ready fresh-session prompt, revision 4.6 — APPROVED 2026-12-28 §U: order `V01` → `V04` → `V03`; next eligible task `V01`)
- `docs/review/2026-12-28-verification-workflow-replan.md` (revision 4.6 — APPROVED 2026-12-28 §U: order `V05` → `V02` → `V01` → `V04` → `V03`; V01 dedicated task-specific DBs with isolated slots, exclusive ownership lease (run-specific identifier before any reset; never reset another session's database), verified clean baseline with schema creation left to the code under test, ownership/isolation verification, per-test disposable-DB fallback for infrastructure/reset failures only (never hiding a failed test assertion) and recorded; V02 G4 pending until V01 genuine passing full-suite evidence attributed to the verified revision; base revision 4.5 APPROVED 2026-12-28 §S — three-phase protocol, measured baseline, per-card overlay)
- `docs/review/2026-12-26-group-staff-access-replan.md` (revision 4.4 — binding staff/group/member design incl. S-16 rev 4.4 access-key design §8.3 and `C11B`/`C11U2`/`E08` contracts §9)
- `docs/review/2026-12-23-ui-specs.md` (per-screen UI/UX specification book; rev 4.4 re-scopes S-16 to the existing access-key model — revised visual approval APPROVED 2026-12-26 (`OWNER-DECISIONS.md` §R; `STAFF-UI-APPROVAL` closed) — and keeps S-17/S-18 PENDING/DEFERRED with the authentication redesign)
- `docs/review/2026-12-24-q17-ui-implementation-plan.md` (Sonnet-ready per-card plan for the Q-17 UI cards)
- `docs/review/ui-design-2026-12-24/index.html` (review-only clickable design pack/prototype incl. `#development-plan-review` at rev 4.4, synthetic data; never product code)
- `docs/review/discovery-v0.9/OWNER-DECISIONS.md` (§P revision 4.4 owner decision; §O rev 4.3; §L–§N 2026-12-26 decisions)

Rules for this workstream:
1. **Select exactly one task from the tracker** `docs/review/2026-12-23-task-tracker.json` in the tracker's `order` array and the plan's authoritative execution order. Run `node scripts/next-review.mjs` (reads the tracker, validates order/dependencies and prints counts + the first eligible task). A task is `ready` only when its tracker `status` is `ready`, every `dependsOn` is `done`, its owner/UI gate is recorded in the decision list/`OWNER-DECISIONS.md`, and the plan is approved (`planApproved: true`; revision-specific `revisionApproval` must be approved for tasks listed in its `requiredFor`). `blocked-owner`, `blocked-prereq`, `blocked-external` and `deferred` tasks are never started. **Do not use `scripts/next.mjs` / `progress.json` for post-MVP selection — that is the frozen MVP selector only.** Revision 4.5 approved 2026-12-28 (`OWNER-DECISIONS.md` §S) remains in force for the three-phase protocol and the non-V cards. **Revision 4.6 (2026-12-28, APPROVED §U — `OWNER-DECISIONS.md` §T instruction + §U approval with two additional safeguards):** order `V05` (done) → `V02` (done) → **`V01` (next eligible, first in tracker order)** → `V04` (`dependsOn` `V02` + `V01`) → `V03` (`dependsOn` `V02`; third, after V01 and V04). `V01`, `V04`, `V03` are `ready`; `revisionApproval` rev 4.6 `approved: true`. The selector's next eligible task is **`V01`** (also ready: `V04`, `V03`, `C11C`, `C11D`, `D05U`, `D08A1`, `D02A`, `D03A1`, `D06A1`, `D06B1`, `D07A`, `D09B`; do not start `V04` before `V01` is done). `C11B`, `C11U2`, `E08`, `C11M`, `V05`, `V02` are done. **V02 G4 is `pending`** (approved safeguard 2): the final full-suite run had one teardown-only Docker `DROP DATABASE` flake (386 pass / 1 fail / 2 skip of 389; isolated rerun 1/1 passed; not fully green); it stays pending until V01 produces genuine passing full-suite regression evidence clearly attributed to the actual verified revision (verified commit SHA).
2. Per-task gates are recorded inside that task's tracker entry (`G0` owner/UI gate, `G1` build, `G2` L2 real host/API+PostgreSQL E2E, `G3` real browser→API→PostgreSQL E2E where the journey/screen is changed, `G4` regression, `G5` graphify fresh+`--check`, `G6` synthetic/mock safety, `G7` handoff + commit + push with verified remote SHA). Shared gate evidence from another task must never be reused.
3. Real browser→API→PostgreSQL automated E2E is required for critical user journeys and every changed screen. Fixture-intercepted UI tests (`tests/e2e/01…13-*.cjs`) are supplementary UI-contract evidence only, never backend E2E acceptance. Unit tests are supporting only.
4. The 18:00 Tehran cutoff remains unchanged (C-03 keep current). Real Kimia integration remains P01 and blocked. All mock-only safety rules above continue to apply. Preserve verified MVP/S26/UX-B1..B6/UI-DATE-FA/D11 work. Debt-increasing operations must never bypass the approved shared credit-ceiling controls. Retired scope (`D04A`, `D04B`, `D04U`, `S-08`, `D09A`, `D01DU`, `S-13`) is not required development. Remaining owner gates are Q-15 and Q-26 (external `D10` only); edge cases `EDGE-Q03-1`, `EDGE-Q09-1`, `EDGE-Q09-2` are flagged in decision-list §4.1 and must stop/report if encountered.
5. **Active staff-management security rules (revision 4.4, OWNER-DECISIONS §P):** keep the existing 64-character access-key authentication (`Bearer` 64-hex key, SHA-256 fixed-time compare) and the existing Telegram-based independent approval; persist **only** key hashes (raw key returned once on issue, never logged/audited/listed); revoked/deactivated directory entries and their legacy config tokens must fail closed (401 immediately); preserve existing permission checks and audit history; no username/password, sessions, Owner recovery codes or WebAuthn/Passkey scope in active cards (deferred authentication redesign — `C11A`/`C11S`/`C11U1`/`C11U5`); Product Analytics (`PA1`–`PA3`) remains PENDING/DEFERRED.
6. Commit and push each completed task to `origin/main` and verify the remote SHA (same rule as step 6 above). Documentation-only tasks do not require graphify regeneration.
7. **Verification workflow (revision 4.5, owner-approved 2026-12-28 §S; full detail and per-card filters in `docs/review/2026-12-28-verification-workflow-replan.md`):** use three phases for every task. **Phase A — during implementation and debugging:** run only the focused tests covering the changed behaviour and its direct dependencies (the card's focused filter in its tracker `implementation.commands` + graphify-affected classes, with disposable `GOLDSETTLE_TEST_PG`; only the card's own L3-real script). Do not run the full backend suite or the full L3-real round while iterating. **Phase B — after the implementation is stable/frozen:** run the final gates once on the final code — build (`G1`), focused L2 (`G2`), the card's real browser→API→PostgreSQL E2E and the existing L3-real regression set (`G3`), the full backend suite + affected UI scripts (`G4`), graphify fresh + `--check` (`G5`), safety review (`G6`), handoff + commit + push + remote SHA (`G7`). **Phase C — invalidation:** any source or test edit after a final run invalidates the evidence that depends on it; rerun the affected focused checks and then the mandatory Phase B final gates before marking done. Focused results never satisfy `G2`/`G3`/`G4`. No test, assertion, scenario, gate, financial invariant, authorization check or real browser E2E may be removed, skipped, weakened or replaced by mocked/unit tests to save time. Use only disposable test databases; never reset or modify `goldsettle_stage_local` (the application database) or another project's database. `V02`–`V01` (evidence recorder, L3-real round runner, backend parallel lanes, per-task test database) are optimization cards accepted only after their own before/after measurements; until each is `done`, the manual commands in the card apply. Revision 4.6 (APPROVED 2026-12-28 §U) sets the order `V01` → `V04` → `V03`: V01 uses dedicated task-specific databases with isolated slots (`_s2`, …) for simultaneous sandboxes; **exclusive test-database ownership** (run-specific identifier + exclusive lease/concurrency-safe mechanism before resetting any database; never reset a database belonging to another session); a verified clean baseline before each test via `DROP SCHEMA goldsettle CASCADE` with schema creation left to the code under test (no `EnsureCreated` in the reset); ownership/isolation verification before any reset; the per-test disposable-DB fallback preserved and explicitly recorded, handling **infrastructure/reset failures only and never hiding a failed test assertion**; every existing test, assertion, E2E scenario and acceptance gate is unchanged (V01 adds additive E2E-V01-8…12). Model assignment (2026-12-28): `V02` and `V04` are Sonnet 5.6 compatible (`claude-sonnet-5-6`); `V03` and `V01` are not Sonnet-ready as written and run on Opus 5.6 (`claude-opus-5-6`) — see `docs/review/2026-12-28-verification-workflow-replan.md` §9.

## Graphify for every coding session
Before editing code, run `python scripts/code_graph.py` from the repository root.
Use the report and symbol queries in [.codex/skills/graphify/SKILL.md](.codex/skills/graphify/SKILL.md)
to identify affected callers and regression tests. Verify findings against actual source.
After the final source edit and tests, stage all intended new and modified code,
including tests. Run `python scripts/code_graph.py` again, then
`python scripts/code_graph.py --check` before marking the task done. Repeat after any
later source edit, merge or rebase. Verify the commit matches the indexed sources.
Record the final source fingerprint, node/edge counts and impact in the handoff.
If regeneration or verification fails, keep the coding task open, record the
blocker and retry on the same task. Manual inspection cannot certify freshness.
Never commit graphify-out or private data. Documentation-only edits do not
require regeneration. Never skip tests or change task order.

## Local PostgreSQL update policy (every coding session)

The local development instance runs in PostgreSQL mode: Docker container `gs-local-pg`
(postgres:18-alpine, `127.0.0.1:55441`), database `goldsettle_stage_local`, schema `goldsettle`,
data directory `app/pilot-data-pg` (with `store.postgres` marker). Connection settings live in
the gitignored `goldsettle.local.json` (`storeConnection`, app role `goldsettle_app`; admin role
`goldsettle`). Never touch unrelated containers (`productops-postgres` on 5432, `ptc-postgres` on
5433). Never commit `goldsettle.local.json`, passwords, login keys or `pilot-data*`.

1. Before editing, decide whether the change affects the database schema or persisted state:
   `server/RuntimeStore.cs` (`CurrentSchemaVersion`, `UpgradeSchema`, entity model, projection
   decoding), `server/TransactionalStore.cs` (`LegacyStage`, `StoreDb`/model), `server/Authorization.cs`
   (`SecurityProjection`), or any new persisted field, table or column.
2. Any schema-affecting change MUST include an idempotent forward upgrade in
   `RuntimeStore.UpgradeSchema` (`ALTER TABLE ... ADD COLUMN IF NOT EXISTS`, `CREATE TABLE IF NOT
   EXISTS`, `CREATE INDEX IF NOT EXISTS`), bump `CurrentSchemaVersion` when required, and update the
   schema assertions/tests. Never require a manual out-of-band SQL step for a normal upgrade.
3. Apply the change to the local database as part of the task — tests alone are not enough:
   a. Stop the running app (only one writer allowed): the process listening on `127.0.0.1:5182`
      (`dotnet GoldSettle.dll`).
   b. Rebuild/publish server code if changed; copy `web/dist` to `app/wwwroot` if web changed.
   c. Start the app from `app/` with `GOLDSETTLE_CONFIG` pointing at
      `D:\Project\goldsettel\goldsettle.local.json` (same as `START-WINDOWS.cmd`); startup runs
      `UpgradeSchema` transactionally.
   d. Verify: `GET http://127.0.0.1:5182/health/ready` returns 204; `GET /api/state` with a staff
      Bearer key from the private config returns 200; `SELECT "Stage","SchemaVersion" FROM
      goldsettle."Checkpoints"` shows `active` and the expected version; existing row counts are
      preserved.
   e. Never edit the live database by hand outside `UpgradeSchema` (or a documented one-off
      migration script recorded in the handoff).
4. Changes to the legacy staging/import path (`LegacyStage`, `StoreDb`) must be exercised only
   against a new dedicated empty database named `goldsettle_stage_*`; never run `--stage-legacy`
   against the live `goldsettle_stage_local` database. Note the staging schema allows only
   one `Channels` row per customer (unique `CustomerId`); since `C11M` (schema 20),
   `LegacyStage.Import` rejects a multi-group-per-customer snapshot explicitly with zero
   rows inserted — never reduce or silently drop groups to import it.
5. Config/credential changes (`PilotSettings`, `staff`, `appAccounts`) must be recorded in the
   handoff (field names and meaning only — never values of keys/passwords).
6. Record in the task handoff: whether the DB was affected, the applied upgrade, verification
   commands/results, schema version before/after, and whether the app was left running.
7. If applying the upgrade to the local database fails, keep the task open, report the blocker and
   do not silently fall back to JSON mode (`store.postgres` marker exists; JSON fallback is
   intentionally refused).
