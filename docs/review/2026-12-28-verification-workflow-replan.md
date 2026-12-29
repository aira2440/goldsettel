# GoldSettle — Verification Workflow Optimization Plan (Revision 4.6, 2026-12-28 — APPROVED: order V01 → V04 → V03 with exclusive ownership and fallback-scope safeguards; revision 4.5 approved content preserved below)

**Revision 4.6 status: APPROVED by the owner on 2026-12-28 with two additional safeguards** (`docs/review/discovery-v0.9/OWNER-DECISIONS.md` §U). Planning-only approval session: no application/test code was changed, nothing was implemented, and no database was touched or cleaned up. `V05` (docs) and `V02` (`scripts/verify.mjs`) are **done**; `V01`, `V04` and `V03` are **ready**; tracker `revisionApproval` revision 4.6 `approved: true` (`requiredFor: ["V01","V04","V03"]`). **Next eligible task: `V01`** (first in tracker order; the next fresh session selects `V01` and does not start `V04`/`V03` first). Revision 4.5 approval (§S) remains in force for the three-phase protocol and the non-V cards.

**Owner approval (verbatim, 2026-12-28, §U):**

> Revision 4.6 is approved, with two additional safeguards:
>
> 1. V01 must enforce exclusive test-database ownership using a run-specific identifier and an exclusive lease or equivalent concurrency-safe mechanism before resetting any database. Never reset a database belonging to another session.
> 2. Fallback must handle infrastructure/reset failures only; never hide a failed test assertion. Keep V02 G4 pending until V01 produces genuine passing full-suite regression evidence, clearly attributed to the actual verified revision.
>
> Record the approval, reconcile the tracker and documentation, commit, push, and verify the remote SHA. Preserve the existing application database and all acceptance gates. Do not start implementation in this planning session. The next fresh session must select V01.

**Owner instruction (verbatim, 2026-12-28):**

> Revise the verification plan to prioritize V01 → V04 → V03, subject to the following conditions:
>
> - V01 must reuse dedicated task-specific PostgreSQL databases, with isolated slots for simultaneous sandboxes and a verified clean baseline before each test. Leave schema creation to the code under test to preserve migration and empty-schema coverage.
> - Protect the application database goldsettle_stage_local and all unrelated databases. Verify ownership and isolation before resetting any test database. Preserve the existing disposable-database fallback and explicitly record any fallback.
> - Keep every existing test, assertion, E2E scenario, and acceptance gate unchanged.
> - Record V02's teardown-only failure and isolated successful rerun accurately. Defer the clean full-suite confirmation until V01's mandatory regression runs. Do not represent the previous full-suite run as fully green.
> - Measure actual stability and time savings before accepting each optimization. Reconcile dependencies, task cards, tracker, and kickoff instructions.
>
> Planning only. Do not implement anything or execute database cleanup in this session. Present the revised plan for approval.

**What revision 4.6 changes (APPROVED 2026-12-28, §U):**
1. **Order** `V05 → V02 → V01 → V04 → V03` (tracker `order`: `V05, V02, V01, V04, V03` before `C11C`): V01 first (removes the recurring Docker `DROP DATABASE` teardown stall — C11B, C11M, V02), V04 second (small, uses V01's lane-aware task databases; `dependsOn: ["V02","V01"]`), V03 third (largest independent card; keeps its full saving).
2. **V01 contract revised (§3 V01):** dedicated task-specific databases with isolated slots for simultaneous sandboxes (`_s2`, …), a verified clean baseline before each test reached by dropping the `goldsettle` schema and **leaving schema creation to the code under test** (no `EnsureCreated` in the reset — preserves empty-schema and migration coverage), ownership/isolation verification before any reset, the existing per-test disposable-database path preserved as fallback and **explicitly recorded**, cleanup of task databases only; `scripts/run-backend-suite.mjs` is V04's deliverable, not V01's.
3. **V02 evidence recorded accurately (§3 V02, §10):** final full-suite run on frozen V02 code ended with a teardown-only failure (386 pass / 1 fail / 2 skip of 389) and that test passed an isolated rerun (1/1); the prior run is **not** represented as fully green; the clean exit-0 full-suite confirmation is deferred to V01's mandatory regression runs (E2E-V01-7).
4. **Reconciled dependencies, cards, tracker and kickoff prompt:** V04 dependsOn `["V02","V01"]`; V01/V04/V03 are **ready** after approval; the selector's next eligible task is **`V01`** (then `V04`, then `V03`, then `C11C`).
5. **Nothing weakened:** every existing test, assertion, E2E scenario (E2E-V01-1…7, E2E-V02-1…6, E2E-V03-1…7, E2E-V04-1…6) and G0–G7 gate is unchanged; V01 gains additive checks E2E-V01-8…10 for the new conditions and E2E-V01-11…12 for the two approved safeguards.
6. **Approval safeguards (§U):** (a) V01 enforces **exclusive test-database ownership** with a run-specific identifier and an exclusive lease/concurrency-safe mechanism before resetting any database — never resets a database belonging to another session; (b) the fallback handles **infrastructure/reset failures only** and never hides a failed test assertion; (c) **V02 G4 stays pending** until V01 produces genuine passing full-suite regression evidence clearly attributed to the actual verified revision (verified commit SHA).

---

## Revision 4.5 (APPROVED 2026-12-28, `OWNER-DECISIONS.md` §S) — approved baseline preserved

**Status:** APPROVED by the owner on 2026-12-28 with conditions (`docs/review/discovery-v0.9/OWNER-DECISIONS.md` §S). This is a **planning-only** update: no application or test code was changed, and the optimization tasks `V02`/`V03`/`V04`/`V01` were **not** started. `V05` (documentation rollout) is the only docs deliverable of this revision. (Revision 4.6 above revises the order and the V01/V04/V03 cards; §1, §2 and §4 are unchanged.)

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
| V02 measured full backend suite | 386 pass / 1 teardown-only fail / 2 skip / 389 in 21m28s (exit 1; Docker `DROP DATABASE` stall in `StageSandbox.Dispose` on `C11B_Schema19UpgradeRestartAndStagingPreserveDirectory`; isolated rerun 1/1 in 10.7 s); earlier run 385 / 2 (C11B + C11M staging) / 2 in 22m8s | records `v02-g4-full-backend-final`, `v02-g4-flake-isolated-final`, `v02-g4-full-backend` (V02 handoff; §10) |
| V02 measured L3-real round | 13 scripts, 13/13 passed in 564 s | record `v02-g3-l3real-regressions` (V02 handoff) |
| Leftover disposable DBs after V02 | 17 `goldsettle_stage_<hex>` DBs (`pg_database` 2026-12-28; 13 at plan baseline, +4 after V02 runs) | `pg_database` query |
| `StageSandbox` footprint (2026-12-28 re-count) | 84 `[StageFact]`, 94 `new StageTests.StageSandbox()` textual occurrences across 29 files (93 constructions) | grep 2026-12-28 |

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

## 3. Proposed optimization tasks (priority order revision 4.6: V05 → V02 → V01 → V04 → V03)

### V05 — Verification workflow rollout and card overlay *(docs only; implemented by this revision, marked `done`)*

- **Depends on:** none. **G0:** owner approval 2026-12-28 (`OWNER-DECISIONS.md` §S).
- **Scope:** add the three-phase protocol to `AGENTS.md`, this plan, the consolidated plan §5.4, task-breakdown common conventions and every remaining card's verification block, the kickoff prompt, `tests/README.md`, decision list and `OWNER-DECISIONS.md` §S; update tracker `implementation.commands` for every remaining active card; reconcile stale readiness (`D06A1`, `D06B1` → `ready`); record updated progress counts.
- **Files:** `AGENTS.md`, `docs/review/2026-12-28-verification-workflow-replan.md`, `docs/review/2026-12-23-consolidated-development-replan.md`, `docs/review/2026-12-23-task-breakdown.md`, `docs/review/2026-12-23-task-tracker.json`, `docs/review/2026-12-23-decision-list.md`, `docs/review/2026-12-23-kickoff-prompt.md`, `tests/README.md`, `docs/review/discovery-v0.9/OWNER-DECISIONS.md`, `handoffs/V05.md`.
- **Acceptance:** every remaining active card carries focused-command + final-gate + invalidation text; `node scripts/next-review.mjs` validates the tracker; JSON valid; no source/test code changed.
- **Rollback:** `git revert <V05 commit>`.
- **Measured saving:** none directly; enables consistent execution and later tooling.

### V02 — Verification evidence recorder *(code; priority 2)*

**Status (2026-12-28):** **done** — implementation commit `8c5a0fee72247b5aa10ddb3106f7b892335ec5bf` (`scripts/verify.mjs`), done commit `04c939b274adcf65dabcd2ddd40e34af2aa81f06`, SHA record `83480ceb246fc4f09be35d3e83114dc96ed9962d` on `origin/main`; selftest 29/29; L3-real 13/13; **the full backend suite ended with a teardown-only failure whose isolated rerun passed — not a fully green run; G4 status is `pending`, clean exit-0 confirmation deferred to V01's mandatory regression runs (see §10)**.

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

### V03 — L3-real round runner *(code; third after V01 and V04; revision 4.6 APPROVED 2026-12-28 §U; status ready — selected only after V01 and V04)*

- **Depends on:** `V02` (unchanged). Execution order third (tracker `order`); once V01/V04 are done its Phase B regression runs use the V04 runner and V01 lane databases. **G0:** owner approval 2026-12-28 §S + revision 4.6 approval (§U) + owner approval 2026-12-29 §V (Option C and E2E-V03-2 amendment). **Recommended model: `claude-opus-5-6` (Opus 5.6) — not Sonnet-ready as written; see §9.** **Files:** new `tests/e2e-real/run-round.cjs` (exact name recorded in handoff), additive updates to `tests/e2e-real/lib/seed.cjs`, `tests/e2e-real/lib/harness.cjs` and `tests/GoldSettle.Tests/RealE2EFixture.cs` (template DB name + env-gated Npgsql clone/drop helper), `tests/README.md`, `handoffs/V03.md`.
- **Purpose:** run the full existing L3-real regression set (all `tests/e2e-real/[0-9]*.cjs` scripts) without repeating panel publish and fixture generation for every script.
- **Contract:**
  - CLI: `node tests/e2e-real/run-round.cjs [--scripts 01,15,...] [--all] [--lanes 1|2] [--report-dir <dir>] [--stop-on-fail]`; additive `--cleanup-round <round-summary.json>` retries cleanup for reported leftovers.
  - Publishes the panel **once** per round into a private temp dir (`GOLDSETTLE_REAL_E2E_PANEL_DIR`), generates a **template fixture lazily, once per distinct `(lane, fixture variant)` actually required by the scripts assigned to that lane** (six variants: default, support, accountant, uxc5, d01u+accountant, support+accountant; owner-approved Option C / E2E-V03-2 amendment 2026-12-29 §V) using the existing `RealE2EFixture`/`seed.generateFixture`, and for each script creates a fresh per-script database from the matching template (`CREATE DATABASE goldsettle_stage_<unique> TEMPLATE <template>`) plus a per-script temp fixture dir (config copy with that DB name, `fixture.json` copy with `database`), then runs the unchanged script with `GOLDSETTLE_REAL_E2E_FIXTURE=<per-script dir>` and `GOLDSETTLE_REAL_E2E_PANEL_DIR=<panel>`. Unused variants are never generated in either lane.
  - Every script still runs in full, real Chromium → real compiled panel → real API → disposable PG, zero `/api/**` interception, same assertions and reports; no script is skipped or modified.
  - Each lane has its own fixture root, port and template DB per required variant; `--lanes 2` runs two scripts concurrently on two lanes (each lane owns its DB names/ports); default 1 lane.
  - Drops each per-script DB at the end (best-effort; failures listed in summary as leftovers, never silently ignored); drops template DBs and temp dirs on exit.
  - Writes one summary JSON (`%TEMP%/gs-e2e-real-reports/round-*.json`) with per-script pass/fail/steps/duration, DB names used, lane assignment, publish count, fixture count, total duration; exit non-zero on any script failure.
  - `--selftest` or dry-run check for argument parsing optional; real run is the acceptance.
- **Acceptance checks:** `E2E-V03-1` small round (`01,20,21`) yields same pass results as individual runs; `E2E-V03-2` (amended 2026-12-29 §V) summary proves panel published once (`publishCount=1`) and the fixture generator ran once per distinct `(lane, fixture variant)` actually required by the scripts assigned to that lane (small default-only round one template per lane; full 13-script round six templates in one lane, eight in two lanes; never unused variants); `E2E-V03-3` each script receives its own database name and clean baseline; `E2E-V03-4` one failing script does not skip the rest (unless `--stop-on-fail`), exit non-zero; `E2E-V03-5` `--lanes 2` works with no port/DB collision on two scripts; `E2E-V03-6` full 13-script round matches current results; `E2E-V03-7` leftover DBs reported and cleanable.
- **Measurement:** baseline 13-script round ≈ 10m43s (report timestamps; V04 baseline 541.5 s on 2026-12-29 and V02 round 564 s). Measure same 13-script set after V03 (1 lane and 2 lanes, repeated ≥2×) and record all measured rounds including failures and Docker stalls + stability. Accept only if every script result/count is identical and the round is faster.
- **Stop:** any script result differs from individual run; any interception/console/network assertion weakened; template clone unsupported by the disposable PG server → stop/report.
- **Rollback:** delete `run-round.cjs` / revert additive harness change; individual script commands remain the fallback (current behavior unchanged).

### V04 — Full backend suite parallel lanes *(code; second after V01; revision 4.6 APPROVED 2026-12-28 §U; status ready — dependsOn V02, V01)*

- **Depends on:** `V02`, `V01` (revision 4.6: the two lanes use V01's lane-aware task databases via `GOLDSETTLE_TEST_DB_LANE=l1/l2`). **G0:** owner approval 2026-12-28 §S + revision 4.6 approval (pending). **Recommended model: `claude-sonnet-5-6` (Sonnet 5.6) — compatible.** **Files:** new `scripts/run-backend-suite.mjs`, `handoffs/V04.md`. **No test code change** (test body and `DisableTestParallelization` stay untouched).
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
- **Measurement:** baseline = V01's sequential full-suite runs (three consecutive runs at V01 completion; pre-V01 baselines 11m11s–21m28s with Docker DROP teardown flakes, V02 final 21m28s). Measure after with V04 and record; accept only if counts identical, no new flakes across repeated runs, and duration lower (expected ~2 minutes saved from the 120 s long pole).
- **Stop:** any count mismatch or new flake; revert to sequential full suite and report.
- **Rollback:** delete `scripts/run-backend-suite.mjs`; no other file depends on it.

### V01 — Dedicated per-task PostgreSQL database with isolated slots, exclusive ownership lease, verified clean-baseline restore and recorded fallback *(code; executed FIRST after V02 — next eligible task; revision 4.6 APPROVED 2026-12-28 §U)*

- **Depends on:** `V02` (done). **G0:** owner approval 2026-12-28 §S + revision 4.6 approval §U with two additional safeguards (exclusive ownership; fallback scope). **Status: ready — next eligible task.** **Recommended model: `claude-opus-5-6` (Opus 5.6) — not Sonnet-ready as written; see §9.** **Files:** new `tests/GoldSettle.Tests/TaskTestDatabase.cs` (or equivalent helper), `tests/GoldSettle.Tests/StageTests.cs` (`StageSandbox`), `handoffs/V01.md`; update test project only; no server/web change. `scripts/run-backend-suite.mjs` is V04's deliverable and is **not** created or edited by V01 (`V01` only reads `GOLDSETTLE_TEST_DB_TASK` / `GOLDSETTLE_TEST_DB_LANE`).
- **Purpose:** stop creating and dropping a PostgreSQL database per test (93 `new StageTests.StageSandbox()` constructions across 29 files; 84 `[StageFact]` tests). Use one dedicated disposable task database per task (and per parallel lane), slot-isolated for simultaneous sandboxes, verified to a clean empty baseline before each isolated test — removing the recurring Docker `DROP DATABASE ... WITH (FORCE)` teardown stall (C11B, C11M, V02) and the leftover `goldsettle_stage_<hex>` databases (13 → 17).
- **Contract:**
  - **Naming:** canonical `goldsettle_stage_task_<task>_<lane>` (lowercase ASCII `[a-z0-9_]`, ≤63 chars) from env `GOLDSETTLE_TEST_DB_TASK` (default `default`) and `GOLDSETTLE_TEST_DB_LANE` (default `l1`); simultaneous-sandbox slot `n > 1` = `goldsettle_stage_task_<task>_<lane>_s<n>` (e.g. `_s2`). Refuse any name not starting `goldsettle_stage_task_`; explicitly refuse `goldsettle_stage_local` and `^goldsettle_stage_[0-9a-f]{32}$` (the per-test disposable pattern); never connect to or modify the application database or another project's database.
  - **Isolated slots for simultaneous sandboxes:** a per-(task, lane) in-process lease table; the first live `StageSandbox` of a test takes slot 1 (canonical name), a second live instance in the same test takes slot 2 (`_s2`), etc.; the slot is released on `Dispose`; sequential tests reuse slot 1. Known simultaneous pairs: `C11M_StagingRejectsConflictsAndSchemaUpgradePreservesRows` (`GroupSingleActiveTests.cs:717`, `:796`), `C11B_Schema19UpgradeRestartAndStagingPreserveDirectory` (`StaffManagementTests.cs:568`, `:638`), `S24EncryptedColdBackupRestoresPendingBoundaryPartialPairAndUnknownSend` (`RecoveryTests.cs:26-27`; tool-gated). `ManagerReportTests.cs:169`/`:297` construct sandboxes sequentially in separate using blocks (slot 1 reused; no simultaneous instance).
  - **Ownership and isolation verification before any reset** (using the admin connection from `GOLDSETTLE_TEST_PG`, never a different server): (1) `current_database()` equals the exact computed task DB name and passes the name guards above; (2) the task database exists and is owned by the current role (or the current `goldsettle` admin role); (3) no other session is connected to the task database (`pg_stat_activity` excluding the current backend); (4) no non-system objects exist outside schema `goldsettle` (if any exist, never drop them). If any check fails, the in-place reset is refused and the sandbox falls back (below).
  - **Exclusive test-database ownership (approved safeguard 1, §U):** every test run carries a **run-specific identifier** (e.g. `GOLDSETTLE_TEST_DB_RUN` from the V04 runner or a generated `<run-id>`, recorded in the lease). Before resetting **any** database the helper acquires an **exclusive, concurrency-safe lease keyed by that run identifier** — a PostgreSQL session-level advisory lock held on the task database (`pg_try_advisory_lock` with a fixed lock key, on a dedicated connection held for the run) and/or a lease row carrying the run identifier with heartbeat — and only then resets. If the lease is held by another run or session (the advisory lock returns false, or the lease row belongs to a different live run identifier), the helper **refuses to reset that database with an explicit error**: it never resets a database belonging to another session, does not fall back into that same database, and does not reset any other task DB name. The owning run releases the lease at run end and cleans up only its own task DBs.
  - **Fallback scope — infrastructure/reset failures only (approved safeguard 2, §U):** the per-test disposable `goldsettle_stage_<guid>` fallback handles **infrastructure/reset failures only** (name guard, ownership/isolation verification, lease held by another run, `DROP SCHEMA` error, leftover objects, a schema the code cannot recreate). It must **never hide a failed test assertion**: test code is not wrapped in catch-and-fallback, a failed assertion stays a failed test and is reported as failed, and a `Dispose`-time infrastructure failure cannot convert a failed test into a pass.
  - **Verified clean baseline — schema creation left to the code under test:** before each test `DROP SCHEMA IF EXISTS goldsettle CASCADE`, then verify `information_schema.schemata` has no `goldsettle` schema and `information_schema.tables` for `goldsettle` is 0. **Do not call `EnsureCreated` in the reset** — the schema is created lazily by the code under test (`LegacyStage.Import` validates identifiers at `TransactionalStore.cs:148` *before* `EnsureCreated` at `:179`; `RuntimeStore` opens only an existing schema), preserving empty-schema coverage (`ReviewFixTests.F02_LegacyImportRejectsNonContiguousIdentifiersBeforeWrites` asserts zero tables after a rejected import) and migration coverage (the historical-schema tests drop columns / rewrite `SchemaVersion` on a fresh schema created by their own import). The task DB is created once if missing via admin connection; `Dispose` does not drop the DB (unique temp `Root` cleanup only); public surface `Connection`/`Root`/`Snapshot()` unchanged.
  - **Existing disposable-database fallback preserved and explicitly recorded:** any reset/verification failure (name guard, ownership/isolation check, `DROP SCHEMA` error, leftover tables/objects, a schema the code cannot recreate) leaves the task DB untouched and falls back to the existing per-test path: a fresh disposable `goldsettle_stage_<guid>` database created and dropped with `DROP DATABASE ... WITH (FORCE)` in `Dispose`. Every fallback is recorded explicitly — a reason line in the helper log (stderr) and fallback counts in the handoff — never silent; the fallback path never drops or resets anything outside that fresh disposable name. **Fallback scope (approved safeguard 2):** infrastructure/reset failures only — never a failed test assertion (see the safeguard bullet above).
  - **Task/lane cleanup:** `GOLDSETTLE_TEST_DB_CLEANUP=1` (or an explicit helper command) drops only `goldsettle_stage_task_<task>_<lane>` and its `_s<n>` slots after the same name guards; recorded in handoff. Without the env the task DB persists for the task. Never drops `goldsettle_stage_local`, `goldsettle_stage_<hex>` leftovers, or any other database.
  - **V04 interop:** the V04 runner (implemented later, `dependsOn: ["V02","V01"]`) sets distinct `GOLDSETTLE_TEST_DB_LANE` (`l1`/`l2`) for its two child processes; V01 reads the env vars only. Tests needing a separate fresh database name remain compatible; no assertion or test case is removed.
- **Acceptance checks (E2E-V01-1…7 unchanged; E2E-V01-8…10 additive for revision 4.6 conditions):** `E2E-V01-1` all existing `[StageFact]` tests pass using the shared task DB (full suite); `E2E-V01-2` only one `CREATE DATABASE` per task/lane and zero `DROP DATABASE` during the run (verified from helper counter/log); `E2E-V01-3` clean baseline before each test (state written by test N is absent in test N+1); `E2E-V01-4` refuses `goldsettle_stage_local` and non-`goldsettle_stage_task_*` names; `E2E-V01-5` cleanup command drops only the task DB; `E2E-V01-6` V04 lanes use different DB names; `E2E-V01-7` full backend suite counts match (387 pass / 2 skip / 0 fail of 389 when clean) and three consecutive runs show no Docker `DROP DATABASE` fsync flake; no leftover task DB after cleanup. `E2E-V01-8` simultaneous sandboxes get isolated slots (the two-instance tests pass; second instance uses `_s2`; no reset under a live instance; slot released on `Dispose`). `E2E-V01-9` baseline verified empty without pre-creation: after reset no `goldsettle` schema and zero tables; schema created lazily by the code under test (F02 zero-tables test and the C11M staging test pass unchanged). `E2E-V01-10` ownership/isolation verification before reset: foreign owner, extra session on the task DB, or an unexpected non-`goldsettle` object makes the reset refuse and fall back to a fresh disposable `goldsettle_stage_<guid>` DB, with the fallback explicitly recorded (helper log + handoff); `goldsettle_stage_local` is never connected to. **Additive (approved safeguard 1):** `E2E-V01-11` exclusive test-database ownership — the run-specific identifier is recorded and an exclusive lease (advisory lock / lease row) is held before every reset; a second run/session holding the lease makes the reset refuse with an explicit error (no reset, no fallback into that database); lease released at run end; a database belonging to another session is never reset. **Additive (approved safeguard 2):** `E2E-V01-12` fallback scope — an infrastructure/reset failure (e.g. ownership check failed) falls back to a fresh per-test disposable DB and is explicitly recorded; a failed test assertion is reported as a failed test and never triggers, is hidden by, or is converted by the fallback (no failed assertion becomes pass).
- **Measurement:** baseline = full-suite duration (11m11s–21m28s; V02 final 21m28s, 386 pass / 1 teardown-only fail / 2 skip), flake count (C11B 1, C11M multiple, V02 2 runs with 1–2 teardown failures), leftover DBs (13 → 17). After = same run with V01: record duration, flake count, DB creation/drop counts, fallback count, leftovers. Accept only if tests pass identically (same counts, no assertion change), no flake, zero leftover task DBs after cleanup, and the three consecutive full-suite runs are genuinely green (exit 0; 387 pass / 2 skip / 0 fail of 389 each) — **the first genuine passing full-suite record, clearly attributed to the actual verified revision (the verified commit SHA of the tree executed), closes V02's pending G4 (§10)**; no other run is cited as clean evidence.
- **Stop:** if in-place reset leaves state between tests, the baseline verification finds leftover objects, ownership/isolation checks fail repeatedly, or the code under test cannot create the schema after the schema drop → stop/report and keep the existing per-test create/drop `StageSandbox` as fallback; any refusal check fails → stop.
- **Rollback:** revert the `TaskTestDatabase.cs`/`StageTests.cs` diff; per-test create/drop behavior returns; no data impact (disposable DBs only); the 17 existing leftover `goldsettle_stage_<hex>` DBs are not touched by V01 (separate explicit cleanup decision; never `goldsettle_stage_local`).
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
| V06 | env-gated `RealE2ERoundDatabases` tests (`GOLDSETTLE_TEST_PG`); `run-round.cjs --scripts 01,20 --lanes 2` | full suite; full L3-real round `run-round.cjs --all --lanes 1`; graphify |
| V07 | L3-real `42-staff-users.cjs` standalone (repeat ≥3) | full suite; full L3-real round; graphify |
| V08 | `RealE2EFixture` cleanup test; `dotnet build tests/GoldSettle.Tests` | full suite; one L3-real script standalone + full round; graphify |
| C11F | `FullyQualifiedName~C11M_` + `FullyQualifiedName~GroupSingleActive` | full suite; full L3-real round; graphify |
| C11G | `FullyQualifiedName~C11M_` + `FullyQualifiedName~GroupSingleActive` | full suite; full L3-real round; graphify |
| C11H | `FullyQualifiedName~TMEM` + `FullyQualifiedName~GroupMember` | full suite; full L3-real round (`23`); graphify |
| C11I | `FullyQualifiedName~C11D_` + `C11E_` + `TMEM_` + `C11B_` + `CustomerManagement` + `CustomerApproval` | full suite; full L3-real round (`23`,`41`,`42`,`46`); graphify |
| C11J | `FullyQualifiedName~C11B_` + `C11D_` + `C11E_` + `ManagerPolicy` | full suite; full L3-real round (`42`,`46`); graphify |
| V09 | harness `preflight()` valid/invalid env; round CLI guard checks | full suite; full L3-real round; affected L1; graphify |

The same overlay is embedded in each tracker task's `implementation.commands` and in the task-breakdown verification section (`docs/review/2026-12-23-task-breakdown.md`).

---

## 5. Dependencies and execution order (revision 4.6 APPROVED 2026-12-28 §U)

```
C11M (done 2026-12-28)
 └─ V05 (done) ── V02 (done) ─┬─ V01 (ready — NEXT ELIGIBLE, first in tracker order; dependsOn V02)
                              │     └─ V04 (ready; dependsOn V02, V01 — selected after V01 is done)
                              │           └─ V03 (ready; dependsOn V02 — third, after V01 and V04)
                              └─ C11C (ready) → C11U3 → …
```

Tracker `order` places the V cards immediately after `C11M` in the execution order `V05, V02, V01, V04, V03`, before `C11C`. Hard dependencies: `V01` → `V02`; `V04` → `V02`, `V01` (lane-aware task databases); `V03` → `V02` only — its third position is the execution order, and it also benefits from V01/V04 being done. `V03` produces its own per-script disposable databases (TEMPLATE clone) independent of V01's task DBs.

Revision 4.6 rationale for the order: the recurring Docker `DROP DATABASE ... WITH (FORCE)` teardown stall inside the full backend suite (C11B, C11M, V02) is the dominant unplanned cost and is removed only by V01; running V04 (two concurrent lanes doubling DB churn) or V03 (13 template clones) before V01 multiplies that exposure while each card needs repeated stable runs for its measurement. `V01` first removes the flake class for every later run; `V04` then banks its small ~2 min saving against V01's stable lanes; `V03` keeps its largest per-round saving (~4–6 min) as it is independent and loses nothing by running third.

Status after owner approval 2026-12-28 (§U): `V01`, `V04`, `V03` are `ready`; the selector's next eligible task is **`V01`**; after `V01` is `done`, `V04`; after `V04` is `done`, `V03`; then `C11C` etc.
---

## 6. Updated progress counts (tracker revision 4.6 APPROVED 2026-12-28 §U)

| State | Count |
|---|---|
| Total tasks | 90 (85 + 5: V05, V02, V01, V04, V03) |
| done | 33 (31 earlier + V05 + V02) |
| ready | 13 (V01, V04, V03, C11C, C11D, D05U, D08A1, D02A, D03A1, D06A1, D06B1, D07A, D09B) |
| blocked-owner | 0 |
| blocked-prereq | 22 |
| blocked-external | 1 (D10) |
| deferred | 21 |

Next eligible task in tracker order: **`V01`** (`node scripts/next-review.mjs`). After V01: `V04`, then `V03`, then `C11C` etc.
Progress: 33/90 = 36.7% of all tasks; 33/68 = 48.5% of required (non-deferred, non-external) tasks.
---

## 7. Rollback and measurement rules

- Each V card records its own `git revert` rollback; V02–V04 are standalone scripts with no existing test behavior changed; V01 is a test-project-only change with per-test create/drop behavior as the fallback.
- Every optimization is accepted only after its own before/after measurement is recorded in `handoffs/<ID>.md` (duration, counts, flake count, leftover DBs). The estimated 10–15 hours saving across remaining tasks is a hypothesis; do not report it as verified.
- If a measurement shows no gain, a regression, or new flakiness, stop on that card, record the evidence and do not force the change.
- Revision 4.6 (APPROVED 2026-12-28 §U): V01 keeps the existing per-test create/drop disposable-database path (`goldsettle_stage_<guid>`) as the fallback for **infrastructure/reset failures only**, explicitly recorded whenever used, and never hides a failed test assertion; V01 enforces exclusive test-database ownership (run-specific identifier + exclusive lease, never resets another session's database); no database cleanup is performed in the planning session; V02's pending G4 is closed only by V01's genuine passing full-suite regression evidence attributed to the actual verified revision (§10).

---

## 8. Files changed by revision 4.5 (V05)

`docs/review/2026-12-28-verification-workflow-replan.md` (new), `AGENTS.md`, `docs/review/2026-12-23-consolidated-development-replan.md`, `docs/review/2026-12-23-task-breakdown.md`, `docs/review/2026-12-23-task-tracker.json`, `docs/review/2026-12-23-decision-list.md`, `docs/review/2026-12-23-kickoff-prompt.md`, `tests/README.md`, `docs/review/discovery-v0.9/OWNER-DECISIONS.md` (§S), `handoffs/V05.md`. No server/web/test source changed.

---

## 9. Model assignment for the optimization cards (2026-12-28)

The workstream convention is one card per Sonnet session. Assessed against the repository on 2026-12-28:

| Card | Recommended model | Verdict |
|---|---|---|
| V02 | `claude-sonnet-5-6` (Sonnet 5.6) | Compatible — standalone Node script (`record`/`check`/`list`/`--selftest`), no PG/network, same class as `scripts/next-review.mjs`. |
| V04 | `claude-sonnet-5-6` (Sonnet 5.6) | Compatible — wrapper spawning two `dotnet test` lanes with separate `--results-directory` and merged TRX counts; no test code change. |
| V03 | `claude-opus-5-6` (Opus 5.6) | **Not Sonnet-ready as written.** (1) Node has no PostgreSQL client (`pg` module absent, `psql` not on PATH) — template/clone needs a new C# `RealE2EFixture` mode via Npgsql. (2) The env-gated fixture variants (`GOLDSETTLE_REAL_E2E_SUPPORT`, `ACCOUNTANT`, `UXC5`, `D01U`) change seeded database content (extra accounts, orders, journal), not only `config.json`, and scripts set them before `createEnvironment()` (15, 30, 33, 34, 42, 46) — one template per lane is insufficient; templates per variant combination are needed. (3) Per-script `fixture.json` `panelPort`, `config.json` `storeConnection`/`panel.port` and the policy-host config/fixture paths must be rewritten consistently; scripts with external fixture do not drop their DB (runner owns cleanup). |
| V01 | `claude-opus-5-6` (Opus 5.6) | **Not Sonnet-ready as written** (revision 4.6 settles the design: slot lease + lazy schema creation + ownership/isolation verification + recorded fallback). (1) Three tests hold two `StageSandbox` instances at the same time — `C11M_StagingRejectsConflictsAndSchemaUpgradePreservesRows` (staging + database), `C11B_Schema19UpgradeRestartAndStagingPreserveDirectory` (database + staged), `RecoveryTests.S24EncryptedColdBackupRestoresPendingBoundaryPartialPairAndUnknownSend` (source + destination) — a single shared task DB would be reset while another instance is alive; a slot/lease design (e.g. `goldsettle_stage_task_<task>_<lane>_<slot>`) or explicit per-test distinct names is required. (2) EF `EnsureCreated` after `DROP SCHEMA IF EXISTS goldsettle CASCADE` and its interaction with `LegacyStage.Import`/`RuntimeStore.UpgradeSchema`/advisory lock 505005 must be verified before relying on it; 29 test files and 90 `StageSandbox` instantiations are affected. |

The owner condition on a dedicated test database per task and lane and a clean baseline before each isolated test is carried into the V01 and V03 contracts (`goldsettle_stage_task_<task>_<lane>`; never `goldsettle_stage_local` or another project's database). If an all-Sonnet run is required, split V03 (C# template/clone fixture mode first, runner second) and V01 (slot-aware `StageSandbox` first, run on Sonnet with a rewritten contract) — otherwise run V03 and V01 on Opus 5.6 as assigned. The tracker cards carry the same value in `implementation.recommendedModel` and `verificationProtocol.modelAssignment`.

**Revision 4.7 (2026-12-30, APPROVED §W):** the nine new cards are all `claude-sonnet-5-6` (Sonnet 5.6), Medium effort — small, disjoint, exact-file contracts (V06/V08/V09 test helpers, V07 one test wait, C11F/C11G one server method each, C11H status mapping, C11I shared conflict helper validating the proposed final identity state, C11J `Active` check + `IsCurrentActor`). If a card proves oversized during execution, stop and split it — never weaken verification or raise the model requirement.

---

## 8.1 Files changed by revision 4.6 (planning only — approved 2026-12-28 §U)

`docs/review/2026-12-28-verification-workflow-replan.md` (this file), `docs/review/2026-12-23-task-tracker.json` (revision 4.6: `order`, `revisionApproval` pending, V01/V04/V03 cards, V02 G4 pending, `verificationProtocol`, corrections), `docs/review/2026-12-23-task-breakdown.md`, `docs/review/2026-12-23-consolidated-development-replan.md`, `docs/review/2026-12-23-decision-list.md`, `docs/review/2026-12-23-kickoff-prompt.md`, `AGENTS.md` (rule references), `tests/README.md`, `docs/review/discovery-v0.9/OWNER-DECISIONS.md` (§T instruction), `handoffs/V02.md` (evidence-accuracy note). No server/web/test source changed; no database touched or cleaned up.

---

## 10. V02 full-suite evidence — accurate record and deferred clean confirmation (revision 4.6)

- **Implementation:** `scripts/verify.mjs` only (`8c5a0fee72247b5aa10ddb3106f7b892335ec5bf`, parent `2832aac`); no `server/`, `web/` or `tests/` file changed by V02 (`git diff fe1bbaf..8c5a0fe -- server tests web` = `tests/README.md` docs only). Selftest 29/29 (`v02-g2-selftest-final`), build clean (`v02-g1-build-final`), L3-real 13/13 scripts (`v02-g3-l3real-regressions`, 564 s).
- **Final full backend suite on the frozen V02 code** (record `v02-g4-full-backend-final`, clean HEAD `8c5a0fe`, `trackedDirty=false`): `Failed! - Failed: 1, Passed: 386, Skipped: 2, Total: 389, Duration 21 m 28 s` (exit 1). The single failure is **teardown-only**: `NpgsqlException: Exception while reading from stream / Timeout during reading attempt` in `StageSandbox.Dispose` (`StageTests.cs:212`) for `C11B_Schema19UpgradeRestartAndStagingPreserveDirectory` (`StaffManagementTests.cs:664`) — the known Docker Desktop `DROP DATABASE ... WITH (FORCE)` fsync stall (same class as C11B/C11M handoffs); no assertion failed. **Isolated rerun of that test on the same code passed 1/1 in 10.7 s** (record `v02-g4-flake-isolated-final`). The 2 skips are the pre-existing tool-gated S24 cold-backup and S09 OCR tests. The earlier full-suite run on the pre-hardening tree (record `v02-g4-full-backend`) was 385 pass / 2 teardown flake failures (C11B + C11M staging) / 2 skip; both flaked tests passed isolated.
- **This is not represented as a fully green full-suite run.** V02's G4 status is `pending` (approved safeguard 2, §U): the clean exit-0 full-suite confirmation is deferred to **V01's mandatory regression runs** (E2E-V01-7: three consecutive genuinely passing full-suite runs, exit 0, 387 pass / 2 skip / 0 fail of 389, on the verified revision). The first genuine passing full-suite record is appended to V02 G4 together with the **verified commit SHA of the tree on which it was produced** (the actual verified revision), and V02 G4 then becomes `pass`. V01's fallback scope does not affect this: a failed assertion is never hidden or converted, so only genuine passes count. No extra pre-V01 full-suite run is scheduled.

