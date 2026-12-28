# GoldSettle — Verification Workflow Optimization Plan (Revision 4.5, 2026-12-28)

**Status:** APPROVED by the owner on 2026-12-28 with conditions (`docs/review/discovery-v0.9/OWNER-DECISIONS.md` §S). This is a **planning-only** update: no application or test code was changed, and the optimization tasks `V02`/`V03`/`V04`/`V01` were **not** started. `V05` (documentation rollout) is the only docs deliverable of this revision.

**Owner approval (verbatim, 2026-12-28):**

> I approve the verification optimization proposal, with the following conditions:
> - Prioritize V05 → V02 → V03 → V04 → V01.
> - Use a dedicated test database per task (and per parallel lane), restoring a clean baseline before each isolated test. Never reset or modify the application database or another project's database.
> - Preserve all existing acceptance scenarios, G0–G7 gates, financial invariants, security checks, and real browser/API/PostgreSQL E2E coverage.
> - Measure actual time savings and test stability before accepting each optimization. Treat the estimated 10–15 hours of savings as a hypothesis, not a verified result.
> - Do not interfere with C11M or modify files it is currently using. After C11M is committed and pushed, reconcile the authoritative tracker and remaining task cards.
> - Produce the revised Sonnet-ready plan, including dependencies, verification commands, acceptance criteria, rollback procedures, and updated progress counts.
> Planning only in this session. Do not start implementation.

C11M was committed and pushed before this revision was written (`4598419`, SHA record/G7 `fe1bbafcc017ef0f9a32b5d20471d3a272737b9b`, verified on `origin/main`), so the tracker/task-card reconciliation in this revision does not touch any file C11M was using.

---

## 1. Problem statement and measured baseline

The cost driver is **repeated full-suite / full-E2E verification rounds during debugging**, not database DDL.

| Item | Measured value | How measured |
|---|---|---|
| Full backend suite | 379 pass / 2 skip in 11m11s (E08); 379 pass in 10m37s (C11U2); 387 pass / 2 skip in 17m33s (C11M); outlier 26m19s (D05A2) | Handoffs `E08`, `C11U2`, `C11M`, `D05A2` |
| Serial backend suite | `[assembly: CollectionBehavior(DisableTestParallelization = true)]` — everything runs one test at a time | `tests/GoldSettle.Tests/BaselineTests.cs:14` |
| Intentional 120 s test | `DelayedModelDoesNotBlockPollingOrOwnerStatus` holds the fake model response for 120 s (`FakeModel`, `Task.Delay(TimeSpan.FromSeconds(120))`); uses in-memory JSON sandbox, no PG, no fixed port | `BaselineTests.cs:32`, `:54`, `:645` |
| Disposable PostgreSQL DDL | `CREATE DATABASE` 2–6 ms; `DROP DATABASE ... WITH (FORCE)` 4–23 ms (8 runs) | Measured 2026-12-28 on `gs-local-pg` (postgres:18-alpine) |
| Disposable PG flake | Docker Desktop on Windows intermittently stalls `DROP DATABASE ... WITH (FORCE)` (Npgsql `Timeout during reading attempt`) — recorded in C11B, C11M; forced full-suite reruns | `handoffs/C11B.md`, `handoffs/C11M.md` |
| Orphan disposable DBs | 13 leftover `goldsettle_stage_<hex>` DBs (~8 MB each) on `gs-local-pg` from timed-out `StageSandbox.Dispose` drops | `pg_database` query 2026-12-28; `handoffs/C11M.md` |
| PG test footprint | 82 `[StageFact]`, 90 `new StageTests.StageSandbox()` across 29 files; 167 `[Fact]`, 30 `[Theory]` | Grep 2026-12-28 |
| L3-real fixture generation | 26.3 s per script (`dotnet test --filter RealE2E`; test itself 10 s) + publish 8.3 s (up-to-date Release publish) | Measured 2026-12-27/28 |
| L3-real regression round | 13 scripts ≈ 10m43s (report timestamps 10:52:04Z → 11:02:47Z on 2026-12-27) | `%TEMP%/gs-e2e-real-reports/*.json` |
| L3-real harness reuse support | `GOLDSETTLE_REAL_E2E_FIXTURE` and `GOLDSETTLE_REAL_E2E_PANEL_DIR` already exist but are not used in regression rounds | `tests/e2e-real/lib/harness.cjs:15`, `:223-225` |
| Host resources | 8 logical CPUs | `nproc` |
| Stale readiness found | `D06A1` and `D06B1` were `blocked-prereq` although their dependencies `D01C` and `D05A2` are done | `node scripts/next-review.mjs` / tracker check 2026-12-28 |

**No test, assertion, gate, scenario, financial invariant, authorization check, isolation rule or owner approval requirement is removed, weakened or skipped by this revision.** Only *when* and *how* the same tests are run changes.

---

## 2. Three-phase verification protocol (mandatory for every remaining task)

### Phase A — implementation and debugging (focused)

Run only what covers the changed behaviour and its direct dependencies:

1. Before editing: `python scripts/code_graph.py`; use the graph to list affected callers/tests.
2. Focused backend command (card filter + directly affected classes), always with a disposable `GOLDSETTLE_TEST_PG` when the test uses PostgreSQL:
   ```sh
   GOLDSETTLE_TEST_PG="<disposable admin connection>" \
   dotnet test tests/GoldSettle.Tests/GoldSettle.Tests.csproj --nologo \
     --filter "FullyQualifiedName~<CARD>_|FullyQualifiedName~<AffectedClass>"
   ```
   The per-card filters are in §4 below and in each tracker card's `implementation.commands`.
3. L3-real during debugging: only the card's own new/changed script and, if the screen changed, the matching screen script (`tests/e2e-real/<NN>-*.cjs`).
4. Do **not** run the full backend suite, the full L3-real round, or the full L1 `run-all.cjs` during debugging. Focused results are supporting only — they never satisfy `G2`/`G3`/`G4`.

### Phase B — final verification on frozen code

After the implementation is stable (no further source edits planned), run one final round against the **same final commit**:

1. `G1`: `dotnet build server/GoldSettle.csproj --nologo`; `cd web && npm run build` when `web/` changed.
2. `G2`: card's L2 focused tests (same filter as Phase A) against real host/API + disposable PostgreSQL + mocks.
3. `G3`: card's L3-real script plus every required L3-real regression (existing 13 scripts; V03 runner once implemented, otherwise individually), real Chromium → real compiled panel → real API → disposable PG, zero `/api/**` interception.
4. `G4`: full backend suite (`dotnet test tests/GoldSettle.Tests/GoldSettle.Tests.csproj --nologo`) + affected L1 `tests/ui-*.cjs` + L1 `tests/e2e/run-all.cjs` as required by the card.
5. `G5`: `python scripts/code_graph.py` then `python scripts/code_graph.py --check` after staging intended files; record nodes/edges/communities/source SHA256.
6. Record every command, exit code, pass/fail/skip counts, duration, commit SHA and dirty-state in the handoff (V02 records this automatically once implemented).

### Phase C — invalidation rule

Any source or test change after a Phase B run invalidates the evidence that depends on it, even a one-line fix:

1. Rerun the affected Phase A focused checks.
2. Rerun the mandatory Phase B final gates (`G1`/`G2`/`G3`/`G4`/`G5` as applicable) on the new final code.
3. Record the reason for invalidation and what was rerun in the handoff. Evidence from a stale code state (or another task) must never be recorded as gate evidence.

### Gate definitions (unchanged)

`G0` owner/UI gate · `G1` build · `G2` L2 real host/API + disposable PG E2E · `G3` real browser→API→PostgreSQL E2E · `G4` regression full backend + affected UI · `G5` graphify fresh + `--check` · `G6` synthetic/mock safety · `G7` handoff + tracker + commit + push + verified remote SHA. Evidence is per task inside `docs/review/2026-12-23-task-tracker.json`; shared evidence is never reused.

### Safety and isolation invariants

- Disposable PostgreSQL server (`GOLDSETTLE_TEST_PG`) only. Never connect tests to, reset or modify `goldsettle_stage_local` (the application/live local database) or another project's databases (`productops-postgres`, `ptc-postgres`, etc.).
- Synthetic/mock data only; no secrets, raw access keys, customer data, real Telegram/Kimia/Ganjineh traffic or production writes.
- No test may be removed, skipped, weakened, or replaced by a mocked/unit test. Fixture-intercepted L1 tests remain supplementary.
- The 18:00 Tehran cutoff, financial invariants, authorization, approval and audit rules are untouched.

---

## 3. Proposed optimization tasks (priority order V05 → V02 → V03 → V04 → V01)

### V05 — Verification workflow rollout and card overlay *(docs only; implemented by this revision, marked `done`)*

- **Depends on:** none. **G0:** owner approval 2026-12-28 (`OWNER-DECISIONS.md` §S).
- **Scope:** add the three-phase protocol to `AGENTS.md`, this plan, the consolidated plan §5.4, task-breakdown common conventions and every remaining card's verification block, the kickoff prompt, `tests/README.md`, decision list and `OWNER-DECISIONS.md` §S; update tracker `implementation.commands` for every remaining active card; reconcile stale readiness (`D06A1`, `D06B1` → `ready`); record updated progress counts.
- **Files:** `AGENTS.md`, `docs/review/2026-12-28-verification-workflow-replan.md`, `docs/review/2026-12-23-consolidated-development-replan.md`, `docs/review/2026-12-23-task-breakdown.md`, `docs/review/2026-12-23-task-tracker.json`, `docs/review/2026-12-23-decision-list.md`, `docs/review/2026-12-23-kickoff-prompt.md`, `tests/README.md`, `docs/review/discovery-v0.9/OWNER-DECISIONS.md`, `handoffs/V05.md`.
- **Acceptance:** every remaining active card carries focused-command + final-gate + invalidation text; `node scripts/next-review.mjs` validates the tracker; JSON valid; no source/test code changed.
- **Rollback:** `git revert <V05 commit>`.
- **Measured saving:** none directly; enables consistent execution and later tooling.

### V02 — Verification evidence recorder *(code; priority 2)*

- **Depends on:** `V05`. **G0:** owner approval 2026-12-28 §S. **Files:** new `scripts/verify.mjs`, `handoffs/V02.md` (no test behavior change; graphify regeneration required because `scripts/` is indexed).
- **Purpose:** prevent stale/invalidated evidence by recording each verification command with its source fingerprint and letting a later check detect staleness.
- **Contract:**
  - `node scripts/verify.mjs record --id <name> [--card <ID>] [--phase A|B] -- <command> [args...]` runs the command from the repo root, captures exit code, duration ms, stdout/stderr log paths, UTC timestamps, `git rev-parse HEAD`, tracked dirty state (`git status --porcelain --untracked-files=no` summary), and graphify source SHA256 from `graphify-out/manifest.json` when present; writes JSON into `GOLDSETTLE_VERIFY_DIR` (default OS temp `gs-verify/`, never the repo); prints the record path; exits with the wrapped command's exit code.
  - `node scripts/verify.mjs check --record <path>` compares the record fingerprint (HEAD + tracked-diff hash + graphify source SHA) to the current repo; exit 0 current, exit 1 stale (prints which field differs), exit 2 invalid record.
  - `node scripts/verify.mjs list [--dir <dir>]` lists records newest first.
  - `node scripts/verify.mjs --selftest` runs record/check/stale/redaction scenarios in a temp directory with a synthetic `node -e` command (no PG/network).
  - **Redaction:** never record environment-variable values. Redact any `Password=<...>`, `token`, `key`-like values in command text and log capture notice; the log files are for local inspection only and stay in the temp dir. Never print `GOLDSETTLE_TEST_PG`.
  - Does not modify tests, harness, server or web code; only wraps commands.
- **Acceptance checks:** `E2E-V02-1` selftest passes; `E2E-V02-2` record of a passing and of a failing command keeps exit codes and writes valid JSON; `E2E-V02-3` a source edit after record makes `check` report stale (exit 1); `E2E-V02-4` record contains no password/token/PG connection string; `E2E-V02-5` records never written inside the repo; `E2E-V02-6` existing commands/tests unchanged (full backend suite regression).
- **Measurement:** baseline = count of stale/invalidated evidence incidents (E08 had one full rerun; record rerun time). After = `check` flags stale evidence mechanically before handoff. Record before/after in handoff; accept only if no test behavior change and selftest passes.
- **Stop:** if recording cannot avoid secrets in command/env, stop/report and keep the manual handoff method.
- **Rollback:** delete `scripts/verify.mjs`; no other file depends on it.

### V03 — L3-real round runner *(code; priority 3)*

- **Depends on:** `V02`. **G0:** owner approval 2026-12-28 §S. **Recommended model: `claude-opus-5-6` (Opus 5.6) — not Sonnet-ready as written; see §9.** **Files:** new `tests/e2e-real/run-round.cjs` (or `scripts/e2e-real-round.mjs`; record exact name), additive updates only to `tests/e2e-real/lib/harness.cjs` if needed (reuse `publishPanel`/`seed`), `handoffs/V03.md`.
- **Purpose:** run the full existing L3-real regression set (all `tests/e2e-real/[0-9]*.cjs` scripts) without repeating panel publish and fixture generation for every script.
- **Contract:**
  - CLI: `node tests/e2e-real/run-round.cjs [--scripts 01,15,...] [--all] [--lanes 1|2] [--report-dir <dir>] [--stop-on-fail]`.
  - Publishes the panel **once** per round into a private temp dir (`GOLDSETTLE_REAL_E2E_PANEL_DIR`), generates a **template fixture once per lane** using the existing `RealE2EFixture`/`seed.generateFixture`, and for each script creates a fresh per-script database from the lane template (`CREATE DATABASE goldsettle_stage_<unique> TEMPLATE <lane template>`) plus a per-script temp fixture dir (config copy with that DB name, `fixture.json` copy with `database`), then runs the unchanged script with `GOLDSETTLE_REAL_E2E_FIXTURE=<per-script dir>` and `GOLDSETTLE_REAL_E2E_PANEL_DIR=<panel>`.
  - Every script still runs in full, real Chromium → real compiled panel → real API → disposable PG, zero `/api/**` interception, same assertions and reports; no script is skipped or modified.
  - Each lane has its own fixture root, port and template DB; `--lanes 2` runs two scripts concurrently on two lanes (each lane owns its DB names/ports); default 1 lane.
  - Drops each per-script DB at the end (best-effort; failures listed in summary as leftovers, never silently ignored); drops template DBs and temp dirs on exit.
  - Writes one summary JSON (`%TEMP%/gs-e2e-real-reports/round-*.json`) with per-script pass/fail/steps/duration, DB names used, lane assignment, publish count, fixture count, total duration; exit non-zero on any script failure.
  - `--selftest` or dry-run check for argument parsing optional; real run is the acceptance.
- **Acceptance checks:** `E2E-V03-1` small round (`01,20,21`) yields same pass results as individual runs; `E2E-V03-2` summary proves panel published once and one fixture per lane; `E2E-V03-3` each script receives its own database name and clean baseline; `E2E-V03-4` one failing script does not skip the rest (unless `--stop-on-fail`), exit non-zero; `E2E-V03-5` `--lanes 2` works with no port/DB collision on two scripts; `E2E-V03-6` full 13-script round matches current results; `E2E-V03-7` leftover DBs reported and cleanable.
- **Measurement:** baseline 13-script round ≈ 10m43s (report timestamps). Measure same 13-script set after V03 (1 lane and 2 lanes) and record before/after + stability (repeat at least twice). Accept only if every script result is identical and the round is faster.
- **Stop:** any script result differs from individual run; any interception/console/network assertion weakened; template clone unsupported by the disposable PG server → stop/report.
- **Rollback:** delete `run-round.cjs` / revert additive harness change; individual script commands remain the fallback (current behavior unchanged).

### V04 — Full backend suite parallel lanes *(code; priority 4)*

- **Depends on:** `V02`. **G0:** owner approval 2026-12-28 §S. **Recommended model: `claude-sonnet-5-6` (Sonnet 5.6) — compatible.** **Files:** new `scripts/run-backend-suite.mjs`, `handoffs/V04.md`. **No test code change** (test body and `DisableTestParallelization` stay untouched).
- **Purpose:** move the intentional 120 s test `DelayedModelDoesNotBlockPollingOrOwnerStatus` off the critical path by running it in a separate `dotnet test` process concurrently with the rest of the suite.
- **Contract:**
  - `node scripts/run-backend-suite.mjs [--no-build] [--with-env-tools] [--report-dir <dir>]`:
    1. `dotnet build tests/GoldSettle.Tests/GoldSettle.Tests.csproj --nologo` (unless `--no-build`).
    2. Lane 1: `dotnet test tests/GoldSettle.Tests/GoldSettle.Tests.csproj --nologo --no-build --filter "FullyQualifiedName~DelayedModelDoesNotBlockPollingOrOwnerStatus"`.
    3. Lane 2: same project `--no-build --filter "FullyQualifiedName!~DelayedModelDoesNotBlockPollingOrOwnerStatus"`.
    4. Both run concurrently with separate TRX result dirs and separate `GOLDSETTLE_TEST_DB_LANE` values (`l1`, `l2`) for V01; merge pass/fail/skip totals; exit non-zero if either fails.
  - Every test runs exactly once across the two lanes (total = full suite total); no test is excluded.
  - Optional use of V02 record for the aggregate (until V02 implemented earlier, this card depends on it).
- **Acceptance checks:** `E2E-V04-1` sum of both lanes equals full suite total and every test name appears exactly once; `E2E-V04-2` a failing test makes exit non-zero (simulated? or observe existing run); `E2E-V04-3` no fixed port/env collision; `E2E-V04-4` three consecutive runs show same pass/skip counts; `E2E-V04-5` plain `dotnet test` still works and test code unchanged; `E2E-V04-6` duration comparison recorded.
- **Measurement:** baseline full backend suite 11m11s / 17m33s. Measure after with V04 and record; accept only if counts identical, no new flakes across repeated runs, and duration lower (expected ~2 minutes saved from the 120 s long pole).
- **Stop:** any count mismatch or new flake; revert to sequential full suite and report.
- **Rollback:** delete `scripts/run-backend-suite.mjs`; no other file depends on it.

### V01 — Dedicated per-task PostgreSQL database with in-place baseline restore *(code; priority 5)*

- **Depends on:** `V02`. **G0:** owner approval 2026-12-28 §S (owner idea 2026-12-27). **Recommended model: `claude-opus-5-6` (Opus 5.6) — not Sonnet-ready as written; see §9.** **Files:** new `tests/GoldSettle.Tests/TaskTestDatabase.cs` (or equivalent helper), `tests/GoldSettle.Tests/StageTests.cs` (`StageSandbox`), `scripts/run-backend-suite.mjs` (lane env), `handoffs/V01.md`; update test project only; no server/web change.
- **Purpose:** stop creating and dropping a PostgreSQL database per test (90 `StageSandbox` instances). Use one dedicated disposable test database per task (and per parallel lane), created once, restored to a clean baseline in place before each isolated test.
- **Contract:**
  - Database name: `goldsettle_stage_task_<task>_<lane>` (lowercase ASCII, ≤63 chars), from env `GOLDSETTLE_TEST_DB_TASK` (default `default`) and `GOLDSETTLE_TEST_DB_LANE` (default `l1`). Refuse any name that is not `goldsettle_stage_task_*`, and explicitly refuse `goldsettle_stage_local` and `goldsettle_stage_<hex>` names; never connect to or modify the application database or another project's database.
  - `StageSandbox` constructor resolves/creates the task DB once (if missing) via admin connection from `GOLDSETTLE_TEST_PG`; before each test resets the baseline in place: drop the `goldsettle` schema (`DROP SCHEMA IF EXISTS goldsettle CASCADE`) and recreate the EF schema (`using var db = new StoreDb(connection); db.Database.EnsureCreated();` or equivalent verified recreate) so each test starts exactly as a fresh database; `Dispose` does not drop the database (best-effort temp dir cleanup only).
  - Task/lane cleanup: `GOLDSETTLE_TEST_DB_CLEANUP=1` (or an explicit `node`/helper command) drops the task DB at task end; record cleanup in handoff. Without the env the DB persists for the task.
  - V04 runner sets distinct `GOLDSETTLE_TEST_DB_LANE` (`l1`/`l2`) for its two child processes; no shared-name collision.
  - Tests that require a separate fresh database name remain compatible; no assertion or test case is removed. Existing `StageTests.StageSandbox` public surface (`Connection`, `Root`, `Snapshot()`) stays.
- **Acceptance checks:** `E2E-V01-1` all existing `[StageFact]` tests pass using the shared task DB (full suite); `E2E-V01-2` only one `CREATE DATABASE` per task/lane and zero `DROP DATABASE` during the run (verified from helper counter/log); `E2E-V01-3` clean baseline before each test (state written by test N is absent in test N+1); `E2E-V01-4` refuses `goldsettle_stage_local` and non-`goldsettle_stage_task_*` names; `E2E-V01-5` cleanup command drops only the task DB; `E2E-V01-6` V04 lanes use different DB names; `E2E-V01-7` full backend suite counts/match and three consecutive runs show no Docker `DROP DATABASE` fsync flake; no leftover task DB after cleanup.
- **Measurement:** baseline = full-suite duration (11m11s–17m33s), flake count (C11B 1, C11M multiple reruns), leftover DBs (13). After = same run with V01; record duration, flake count, DB creation/drop counts and leftovers. Accept only if tests pass identically, no flake, and leftovers are zero.
- **Stop:** if in-place reset leaves state between tests or EF `EnsureCreated` cannot recreate schema after drop, stop/report and keep `StageSandbox` create/drop as fallback.
- **Rollback:** revert `TaskTestDatabase.cs`/`StageTests.cs` diff; per-test create/drop behavior returns; no data impact (disposable DBs only).

---

## 4. Per-card verification overlay (remaining active cards)

Every remaining active card uses this overlay in addition to its own E2E scenarios and acceptance criteria. `Focused` = Phase A during debugging; `Final` = Phase B on frozen code (full backend suite + all existing 13 L3-real scripts via V03 once done + card script + affected L1 + graphify `--check`). `CARD_` means the card's test-name prefix (tests will be named `<ID>_...` as in existing cards) and affected classes are confirmed with graphify before editing.

| Card | Phase A focused filter (backend) / L3-real during debugging | Phase B final specifics (beyond the standard full backend + all L3-real + L1 affected) |
|---|---|---|
| C11C | `FullyQualifiedName~C11C_` + `GroupSingleActive`, `GroupMember`, `Stage`; L3-real `01`, `30` | full suite; all L3-real; graphify |
| C11U3 | L3-real `40-group-access` (new) + `08-groups`; L1 `08-groups.cjs`, `ui-group-members.cjs`; smoke `GroupMember` | full suite; L1 `run-all.cjs`; all L3-real incl. `40` |
| C11D | `FullyQualifiedName~C11D_` + `TMEM_`, `C11B_` | full suite; all L3-real |
| C11E | `FullyQualifiedName~C11E_` + `C11D_`, `TMEM_`, `C11B_` | full suite; all L3-real |
| C11U4 | L3-real `41-member-access` (new) + `23-group-members`; L1 `ui-group-members.cjs`, `15-staff-users.cjs`; smoke `C11D_`, `C11E_` | full suite; L1 `run-all.cjs`; all L3-real incl. `41` |
| E07 | L3-real `45-cross-access-planes` (new) during debugging | full suite; L1 `run-all.cjs`; all L3-real incl. `45` |
| D05U | L3-real `04-multi-obligation` (new); affected L1 payment/review scripts; smoke `D05A1_`, `D05A2_` | full suite; L1 `run-all.cjs`; all L3-real incl. `04` |
| D08A1 | `FullyQualifiedName~D08A1_` + `ManagerPolicy` (`S13`) | full suite; all L3-real |
| D08A2 | `FullyQualifiedName~D08A2_` + `PaymentPosting` (`S18`), `Allocation` (`S14`), `TRD_` | full suite; all L3-real |
| D08AU | L3-real `02-credit-dossier` (new); L1 `ui-partner-dossier.cjs` | full suite; L1 `run-all.cjs`; all L3-real incl. `02` |
| D08B1 | `FullyQualifiedName~D08B1_` + `PaymentPosting` (`S18`), `Allocation` (`S14`), `D05A2_` | full suite; all L3-real |
| D08BU | L3-real `03-netting` (new); affected L1 | full suite; L1 `run-all.cjs`; all L3-real incl. `03` |
| D02A | `FullyQualifiedName~D02A_` + `Allocation` (`S14`) | full suite; all L3-real |
| D02B1 | `FullyQualifiedName~D02B1_` + `Allocation` (`S14`), `D02A_` | full suite; all L3-real |
| D02B2 | `FullyQualifiedName~D02B2_` + `D02B1_`, `Allocation` (`S14`) | full suite; all L3-real |
| D02BU | L3-real `05-allocation-preview` (new); L1 `ui-allocations.cjs` | full suite; L1 `run-all.cjs`; all L3-real incl. `05` |
| D03A1 | `FullyQualifiedName~D03A1_` + `SettlementDay` (`S16`), `Allocation` (`S14`) | full suite; all L3-real |
| D03A2 | `FullyQualifiedName~D03A2_` + `D03A1_`, `D02B1_`, `Allocation` (`S14`), `SettlementDay` (`S16`) | full suite; all L3-real |
| D03U | L3-real `06-carry-over` (new); L1 `ui-settlement-day.cjs` | full suite; L1 `run-all.cjs`; all L3-real incl. `06` |
| D06A1 | `FullyQualifiedName~D06A1_` + `PaymentPosting` (`S18`), `SettlementMvp` (`S18B`/`S19`), `S17` | full suite; all L3-real |
| D06AU | L3-real `08-non-collection` (new); L1 payment UI scripts | full suite; L1 `run-all.cjs`; all L3-real incl. `08` |
| D06B1 | `FullyQualifiedName~D06B1_` + `Split` (`PaymentSplitTests`), `PaymentPosting` (`S18`), `D05A2_` | full suite; all L3-real |
| D06BU | L3-real `09-creditor-balance` (new); L1 `ui-payment-split.cjs` | full suite; L1 `run-all.cjs`; all L3-real incl. `09` |
| D07A | `FullyQualifiedName~D07A_` + `SettlementMvp` (`S19`), `PaymentPosting` (`S18`) | full suite; all L3-real |
| D07U | L3-real `15-creditor-copy-preview` (card name; if it collides with existing `15-trade-registry` choose the next free `NN` and record it in handoff); affected L1 | full suite; L1 `run-all.cjs`; all L3-real incl. the new script |
| D09B | `FullyQualifiedName~D09B_` + `ReviewTests` (`S10`), `ReviewFixTests` (`F0x`) | full suite; all L3-real |
| D09U | new real-browser script (record exact file name in handoff); affected L1 | full suite; L1 `run-all.cjs`; all L3-real incl. new script |
| D10 | blocked-external — not started | — |
| E02 | new L3-real `10-cross-trade-credit-settlement.cjs` | full suite; all L3-real incl. `10`; graphify |
| E03 | new L3-real `11-cross-over-ceiling-repayment.cjs` | full suite; all L3-real incl. `11` |
| E04 | new L3-real `12-cross-allocation-carry.cjs` | full suite; all L3-real incl. `12` |
| E05 | new L3-real `13-cross-receipt-collection-surplus-masking.cjs` | full suite; all L3-real incl. `13` |
| E06 | new L3-real `14-cross-queue-release.cjs` | full suite; all L3-real incl. `14` |

The same overlay is embedded in each tracker task's `implementation.commands` and in the task-breakdown verification section (`docs/review/2026-12-23-task-breakdown.md`).

---

## 5. Dependencies and execution order

```
C11M (done 2026-12-28) ─┬─ V05 (done by this planning update, docs only)
                        │     └─ V02 ─┬─ V03
                        │            ├─ V04
                        │            └─ V01
                        └─ C11C (ready) → C11U3 → …
```

Tracker `order` inserts `V05, V02, V03, V04, V01` immediately after `C11M` and before `C11C`, so the selector picks them in the owner's priority order. `V03`, `V04`, `V01` depend only on `V02`, so each becomes eligible after V02 and is selected in the listed order. `V01` also updates the V04 runner to pass lane-specific database names.

---

## 6. Updated progress counts (tracker revision 4.5)

| State | Count |
|---|---|
| Total tasks | 90 (85 + 5 new: V05, V02, V03, V04, V01) |
| done | 32 (31 + V05) |
| ready | 11 (V02, C11C, C11D, D05U, D08A1, D02A, D03A1, D07A, D09B, D06A1, D06B1) |
| blocked-prereq | 25 (includes V03, V04, V01; D06A1/D06B1 reconciled from blocked-prereq to ready) |
| blocked-external | 1 (D10) |
| deferred | 21 |

Next eligible task in tracker order: **`V02`**. After V02: `V03` → `V04` → `V01`, then `C11C` etc.
Progress: 32/90 = 35.6% of all tasks; 32/68 = 47.1% of required (non-deferred, non-external) tasks.

---

## 7. Rollback and measurement rules

- Each V card records its own `git revert` rollback; V02–V04 are standalone scripts with no existing test behavior changed; V01 is a test-project-only change with per-test create/drop behavior as the fallback.
- Every optimization is accepted only after its own before/after measurement is recorded in `handoffs/<ID>.md` (duration, counts, flake count, leftover DBs). The estimated 10–15 hours saving across remaining tasks is a hypothesis; do not report it as verified.
- If a measurement shows no gain, a regression, or new flakiness, stop on that card, record the evidence and do not force the change.

---

## 8. Files changed by this revision (V05)

`docs/review/2026-12-28-verification-workflow-replan.md` (new), `AGENTS.md`, `docs/review/2026-12-23-consolidated-development-replan.md`, `docs/review/2026-12-23-task-breakdown.md`, `docs/review/2026-12-23-task-tracker.json`, `docs/review/2026-12-23-decision-list.md`, `docs/review/2026-12-23-kickoff-prompt.md`, `tests/README.md`, `docs/review/discovery-v0.9/OWNER-DECISIONS.md` (§S), `handoffs/V05.md`. No server/web/test source changed.

---

## 9. Model assignment for the optimization cards (2026-12-28)

The workstream convention is one card per Sonnet session. Assessed against the repository on 2026-12-28:

| Card | Recommended model | Verdict |
|---|---|---|
| V02 | `claude-sonnet-5-6` (Sonnet 5.6) | Compatible — standalone Node script (`record`/`check`/`list`/`--selftest`), no PG/network, same class as `scripts/next-review.mjs`. |
| V04 | `claude-sonnet-5-6` (Sonnet 5.6) | Compatible — wrapper spawning two `dotnet test` lanes with separate `--results-directory` and merged TRX counts; no test code change. |
| V03 | `claude-opus-5-6` (Opus 5.6) | **Not Sonnet-ready as written.** (1) Node has no PostgreSQL client (`pg` module absent, `psql` not on PATH) — template/clone needs a new C# `RealE2EFixture` mode via Npgsql. (2) The env-gated fixture variants (`GOLDSETTLE_REAL_E2E_SUPPORT`, `ACCOUNTANT`, `UXC5`, `D01U`) change seeded database content (extra accounts, orders, journal), not only `config.json`, and scripts set them before `createEnvironment()` (15, 30, 33, 34, 42, 46) — one template per lane is insufficient; templates per variant combination are needed. (3) Per-script `fixture.json` `panelPort`, `config.json` `storeConnection`/`panel.port` and the policy-host config/fixture paths must be rewritten consistently; scripts with external fixture do not drop their DB (runner owns cleanup). |
| V01 | `claude-opus-5-6` (Opus 5.6) | **Not Sonnet-ready as written.** (1) Three tests hold two `StageSandbox` instances at the same time — `C11M_StagingRejectsConflictsAndSchemaUpgradePreservesRows` (staging + database), `C11B_Schema19UpgradeRestartAndStagingPreserveDirectory` (database + staged), `RecoveryTests.S24EncryptedColdBackupRestoresPendingBoundaryPartialPairAndUnknownSend` (source + destination) — a single shared task DB would be reset while another instance is alive; a slot/lease design (e.g. `goldsettle_stage_task_<task>_<lane>_<slot>`) or explicit per-test distinct names is required. (2) EF `EnsureCreated` after `DROP SCHEMA IF EXISTS goldsettle CASCADE` and its interaction with `LegacyStage.Import`/`RuntimeStore.UpgradeSchema`/advisory lock 505005 must be verified before relying on it; 29 test files and 90 `StageSandbox` instantiations are affected. |

The owner condition on a dedicated test database per task and lane and a clean baseline before each isolated test is carried into the V01 and V03 contracts (`goldsettle_stage_task_<task>_<lane>`; never `goldsettle_stage_local` or another project's database). If an all-Sonnet run is required, split V03 (C# template/clone fixture mode first, runner second) and V01 (slot-aware `StageSandbox` first, run on Sonnet with a rewritten contract) — otherwise run V03 and V01 on Opus 5.6 as assigned. The tracker cards carry the same value in `implementation.recommendedModel` and `verificationProtocol.modelAssignment`.
