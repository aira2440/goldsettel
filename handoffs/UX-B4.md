# UX-B4 — E2E infrastructure (harness, fixtures, controls crawler, manifest, runner)

- Date: 2026-12-22
- Starting SHA: 348f6cf28dfd8dfd86dd456c2774e14bd9c30e7f
- Commit: `fae187a760173173776873ef67210846ff7d7e3d` — `UX-B4: add fixture-driven E2E harness and control manifest checker`
- Status: done

## Completed work
- Resumed the previous session's untracked WIP under `tests/e2e/` (harness, fixtures, controls, manifest bootstrap) and completed the card.
- `tests/e2e/lib/harness.cjs`: static loopback server for `web/dist` (`127.0.0.1`, port 0, MIME for html/js/css/woff2/woff/svg/png/jpg/json/ico, SPA fallback for extensionless paths, path-traversal refusal), Playwright `launch()` (`CHROMIUM_PATH`, headless, `--no-sandbox`), `panelPage()` with `/api/**` route interception driven by the fixture, pre-login unauthenticated `GET /api/state` 401 probe allowed once and every later request required to carry `Authorization: Bearer <token>`, `failures` buckets (pageErrors, consoleErrors, networkConsole, unhandled, auth, **external** non-loopback requests), `login()`, `withDialog()` (native prompt approval helper), `assertClean()`, `overflow()`, `shot()` (only with `GOLDSETTLE_E2E_SHOTS`), `createResult()` per-scenario recorder (tests/screens/matched/scenarios written to `GOLDSETTLE_E2E_RESULTS`).
- `tests/e2e/lib/fixtures.cjs`: synthetic `createApi()` router with `baseState()`, `message()`, `order()`, `receiveRequest()`, `emptyDashboard()`, `defaultSettlementDay()`, `defaultBalances()`, default handlers for `/api/state`, `/api/settlement-day`, `/api/review/queue`, `/api/dashboard`, `/api/customers*`, `/api/file/*`, `/api/review/queue/:id/crop`, and `/api/customer-app/*`; every call is recorded (`calls`, `callsFor`, `lastCall`, `resetCalls`) with `{method, path, query, body, headers, approval, auth}`. Route helpers now await `route.fulfill` and return a `HANDLED` sentinel (fixes Playwright "Route is already handled!").
- `tests/e2e/lib/controls.cjs`: `collect(page)` crawls visible interactive controls (`button, a[href], summary, input, select, textarea, [role=button], [role=tab]`), accessible name = `aria-label` || associated label text || value/name/placeholder/title || textContent (aria-hidden removed), excludes hidden/zero-size (closed `<details>`)/`aria-hidden`/`.rail-scrim`; `checkManifest()` is bidirectional (unmatched rendered controls, stale entries, rendered `kind:'absent'` contracts, entries missing `test`), screen-aware `matchesIgnore()`, `openAllDetails()`, `crawlScreen()` (opens details, checks manifest, records matched entries), `tap()`.
- `tests/e2e/manifest.cjs`: bootstrap manifest (50 active entries + 3 `kind:'absent'` mockup-only contracts) for login, `shell:owner|operator|accountant` (tabs, collapse, theme, ribbon, offline button, absent mockup affordances) and `panel:owner:inbox`; every active entry carries a `test` reference; `IGNORES = []`. Full manifest completion is UX-B5.
- `tests/e2e/01-login-roles.cjs`: UX-B4 skeleton — `login-correct-key` (pre-login crawl of `login` screen, login -> inbox heading `صف پیام‌ها` + `aria-current="page"`, crawl `shell:owner` + `panel:owner:inbox` against the manifest, `assertClean`) and `controls-selfcheck` (`collect()` > 0 named controls; `checkManifest` throws on empty manifest and on an unmatched control; login screen matches manifest).
- `tests/e2e/run-all.cjs`: spawns every `NN-*.cjs` (`14-*` only when `GOLDSETTLE_E2E_REAL=1` and `GOLDSETTLE_TEST_PANEL` are set), prints `PASS/FAIL <file> (<ms>)`, aggregates per-file results, prints the two independent coverage lines (`ui-control coverage: C/T (%) · screens: S` and `business-scenario coverage: P/42 (%)`), writes `%TEMP%/gs-e2e-report-<ts>.json` with both coverage objects, exits 1 on any failure.
- `tests/README.md`: new «E2E (Mockup B)» section (commands, env vars, coverage lines, manifest, real-panel hook, no-real-data note).

## Files changed
- `tests/e2e/lib/harness.cjs`
- `tests/e2e/lib/fixtures.cjs`
- `tests/e2e/lib/controls.cjs`
- `tests/e2e/manifest.cjs`
- `tests/e2e/01-login-roles.cjs`
- `tests/e2e/run-all.cjs`
- `tests/README.md`
- `handoffs/UX-B4.md`
- `docs/review/mockup-b/progress.json`

No `web/`, `server/`, `deploy/` or `tests/ui-*.cjs` changes (`git status --short -- tests/ui-*.cjs web/ server/` empty).

## Verification (real output)
- `NODE_PATH="C:/Users/Zamaneh/AppData/Local/Temp/gs-e2e-deps/node_modules" CHROMIUM_PATH="C:/Program Files/Google/Chrome/Application/chrome.exe" node tests/e2e/run-all.cjs` →
  ```
    [01-login-roles.cjs] 01-login-roles: 2/2 passed
  PASS 01-login-roles.cjs (1225ms)
  ui-control coverage: 2/50 (4%) · screens: 3
  business-scenario coverage: 0/42 (0%)
  report: C:\Users\Zamaneh\AppData\Local\Temp\gs-e2e-report-1797961468663.json
  ```
  exit 0. Report JSON: `uiControls {manifestTotal: 50, matched: 29, exercised: 2, percent: 4, screens: 3, ignores: 0, absentContracts: 3}`, `businessScenarios {planned: 42, passed: 0, percent: 0}`.
- Standalone `node tests/e2e/01-login-roles.cjs` → `01-login-roles: 2/2 passed`.
- Failure path: temporary failing scenario (`exit 1`) → `run-all.cjs` printed FAIL line and exited 1; temp file removed.
- `controls.cjs` self-check inside `controls-selfcheck` test passed: `collect()` returned > 0 named controls; `checkManifest` threw on an empty manifest and on an unmatched control.
- No non-loopback host contacted: every Playwright request host checked in `harness.cjs` (`failures.external`); static server serves `127.0.0.1` only; `assertClean` passed.
- `git status --short -- tests/ui-*.cjs web/ server/` → empty.
- Graphify: staged intended files, `python scripts/code_graph.py` → 2158 nodes / 9446 edges / 84 communities; `python scripts/code_graph.py --check` → `Graphify current: 108 files, source SHA256 79909a526004844199e11e3e52c956db119c1e5a075c2ca0aa6e9ad130c51636` (OK). Impact: new `tests/e2e/*` modules only (harness/fixtures/controls/runner/manifest/scenario); no `web/` or `server/` symbols changed.

## Gates
- G4-harness: pass — `node tests/e2e/run-all.cjs` exit 0, skeleton `PASS 01-login-roles.cjs (1225ms)`, `01-login-roles: 2/2 passed`, self-check rejects empty manifest/unmatched control, no non-loopback request.

## Blockers / open questions
- none for UX-B4.
- Owner request received 2026-12-22 during this session: "all inputs or all objects in ui that shows date must be persian" — not part of UX-B4 (no UI change allowed in this card); recorded in progress notes and `.claude/.memory` for a dedicated task.

## Exact next step (for the next session)
- UX-B5: fill `tests/e2e/02-shell-navigation.cjs` … `13-responsive-a11y.cjs` following the per-file table in plan §3.4/UX-B5, expanding `tests/e2e/lib/fixtures.cjs` from the existing `tests/ui-*.cjs` shapes and completing `tests/e2e/manifest.cjs` so `run-all.cjs` reports `ui-control coverage: C/C (100%)` (G9) and `business-scenario coverage: 42/42 (100%)` (G12) as two separate lines.

## Rollback
- `git revert <UX-B4 commit sha>` — removes only `tests/e2e/*`, the `tests/README.md` E2E section, the handoff and tracker edits; `web/` and `server/` untouched.

## Paths
- Plan: `docs/review/2026-12-22-mockup-b-redesign-e2e-sonnet-plan.md`
- Design reference: `docs/review/mockup-b/DESIGN-REFERENCE.md`
- Tracker: `docs/review/mockup-b/progress.json`
- Suite: `tests/e2e/`
