# UX-B5 — E2E scenario suites 01..13, complete control manifest and real-panel smoke (BS-42)

- Date: 2026-12-22
- Starting SHA: 5058bbd207158c5e6b5a70eb2360ed2630260beb (checkpoint pushed mid-card: a6d24d76db46a044d5812c7edd925e4e549da563)
- Commit: `pending (recorded in the follow-up SHA commit)` — `UX-B5: E2E scenario suites for every screen and role`
- Status: done (gates G4, G5, G8, G9, G12 evidence below; UX-B6 remains for full L3 regression + G10 owner approval)
- Scope: `tests/e2e/*` only; no `web/`, `server/`, `deploy/` or `tests/ui-*.cjs` change.

## Completed work
- Filled every scenario suite in `tests/e2e/` (each file runnable alone, uses the fixture harness, synthetic data, no non-loopback request):
  - `01-login-roles.cjs` (7 tests, BS-01..BS-05): login correct/invalid key (empty/short/wrong 64-char), owner/operator/accountant tab sets + manager branch, session loss → login, poll failure banner + recovery, independent approval prompt (cancel → `/cancel` + message; accept → retry with `X-GoldSettle-Approval`; pending 403 re-prompts; 200 applies), controls self-check.
  - `02-shell-navigation.cjs` (5 tests, BS-06..BS-09): every visible tab for every role (single `aria-current`, topbar crumb), ribbon labels/mapping, desktop collapse toggle, theme toggle + `localStorage['gs-theme']` persist, mobile drawer (burger, nav click, scrim, Escape).
  - `03-inbox.cjs` (9 tests, BS-10..BS-13): show-all filter, manual intake (Persian datetime + file), detail open/close, re-analysis + proposal filling (questions/values), question form, order draft with Persian due date → ISO payload, receipt re-read/queue jump, attachment download + failed-media retry, already-requested link.
  - `04-requests-allocation.cjs` (3 tests, BS-14..BS-16): statuses + notifications + source link, increase/destination/approve/freeze payloads, allocation proposal + reserve with failure/retry keeping plan/versions/key.
  - `05-orders.cjs` (3 tests, BS-17..BS-19): dispatch guards (blocked, evidenceChanged, quarantined, offline, cancellation notice, non-owner), cancellation request + verified release confirmation (unchecked blocked), instruction copy → clipboard.
  - `06-reviews.cjs` (5 tests, BS-20..BS-23): queue filters + match detail + crop comparison + attachment download + recheck with order, empty state, claim → field edits (incl. Persian date → ISO) → explicit depositor confirmation → workflow transfer with Persian datetime, verified posting + delivery + non-payment retry (same key), split propose/approve (approval prompt cancel + accept) + report non-payment.
  - `07-settlement-timing.cjs` (2 tests, BS-24..BS-25): close-day validation (invalid/after-today) + Persian date → ISO submit + closed-day snapshot/notices/extra ledger, timing-case workflow assign → request_evidence → return_to_evidence → decide → close across owner and manager branches.
  - `08-groups.cjs` (2 tests, BS-26..BS-27): link code creation + binding revoke, allow-list membership (Persian digits, numeric role, clear role), customer-sender revoke/grant, no-owner disabled link state.
  - `09-customers.cjs` (7 tests, BS-28..BS-34): list filters/pagination edges/row actions, create wizard steps/validation/org switch/save with & without Telegram, edit + status change approval dialog (copy, pending, applied, cancel) + review-items shortcut, groups tab (link code + copy, discovery observed/confirm/expired, revoke), representatives (register, grant, revoke), history filters/Persian date range/source modal/audit tab, dossier tabs (filters, drill-down, evidence download, XLSX/CSV/JSON exports, empty state).
  - `10-manager-dashboard.cjs` (3 tests, BS-35..BS-36): period filter (Persian → ISO query), metric cards, drill-down table pagination, empty state, policy text preview error/success + confirm via approval prompt, audio attach + transcript fallback, manager branch shell (no rail/ribbon, theme toggle, dashboard + settlement).
  - `11-customer-app.cjs` (3 tests, BS-37..BS-39): invalid/valid key, home/obligations/detail/payments/summary/exceptions, copy instruction → clipboard + textarea, receipt upload (2 synthetic PNGs, per-file key), exception submit (payer vs receiver options), balance query + Persian due date, request form validation + full payload (split/min/max/count/method/due ISO).
  - `12-states-and-errors.cjs` (2 tests, BS-40): all empty-state texts, long bdi no overflow, role-hidden sections, API 400/403/500 errors in `.error`, delayed response disables control (no duplicate submit), poll picks up new state, refreshError banner + recovery.
  - `13-responsive-a11y.cjs` (3 tests, BS-41): every role × visible tab at 1440/1024/768/390 (no page-level overflow, every collected control has a non-empty accessible name), mobile drawer open/close (nav, scrim, Escape), desktop collapse at 1280, keyboard-only Tab reaches a rail link with `:focus-visible` outline and Enter activates it, `html[dir=rtl][lang=fa]`.
  - `14-real-panel.cjs` (1 test, BS-42): no route interception; loopback compiled fixture panel; login with fixture token; rail + ribbon + `document.fonts.check('14px Vazirmatn')`; every role tab; open one inbox row; 0 page/console errors; no non-loopback request. Runs only with `GOLDSETTLE_E2E_REAL=1` and `GOLDSETTLE_TEST_PANEL`; `run-all.cjs` skips it otherwise.
- `tests/e2e/manifest.cjs`: completed to **385 active entries** (+ 3 `kind:'absent'` mockup-only contracts, `IGNORES = []`) covering login, shell per role, manager shell/dashboard, inbox list/detail states, receive requests, orders, review queue/detail states, settlement, groups, every customers screen state (list, wizard steps, edit, details tabs, dialogs, dossier), owner dashboard + policy preview, customer app login/home/detail. Every active entry references an existing passing test (`<file>#<testName>`); the `بارگذاری نمونه آفلاین` ref was corrected to `01-login-roles#approval-prompt`. Absent regex anchored (`^(...)$`) so export buttons named «خروجی …» are not mistaken for the forbidden mockup «خروج» affordance.
- `tests/e2e/lib/harness.cjs`: token-less `GET /api/state` probe always routed to the fixture (so wrong-key and reload probes are recorded correctly); `panelPage` `login` option renamed internally to `autoLogin` (no shadowing of `login()`).
- `tests/e2e/lib/fixtures.cjs`: `state: null` accepted (manager branch fixture); route helpers await `fulfill` and return a `HANDLED` sentinel.
- `tests/README.md`: documented real-panel run command, token env and 41/42 vs 42/42 behaviour without/with `GOLDSETTLE_E2E_REAL=1`.

## Files changed
- `tests/e2e/01-login-roles.cjs`, `tests/e2e/02-shell-navigation.cjs`, `tests/e2e/03-inbox.cjs`, `tests/e2e/04-requests-allocation.cjs`, `tests/e2e/05-orders.cjs`, `tests/e2e/06-reviews.cjs`, `tests/e2e/07-settlement-timing.cjs`, `tests/e2e/08-groups.cjs`, `tests/e2e/09-customers.cjs`, `tests/e2e/10-manager-dashboard.cjs`, `tests/e2e/11-customer-app.cjs`, `tests/e2e/12-states-and-errors.cjs`, `tests/e2e/13-responsive-a11y.cjs`, `tests/e2e/14-real-panel.cjs`
- `tests/e2e/manifest.cjs`
- `tests/e2e/lib/harness.cjs`, `tests/e2e/lib/fixtures.cjs`
- `tests/README.md`
- `handoffs/UX-B5.md`
- `docs/review/mockup-b/progress.json`

No `web/`, `server/`, `deploy/` or `tests/ui-*.cjs` changes.

## Verification (real output)
- Full run with a disposable compiled fixture panel serving the current `web/dist` (`http://127.0.0.1:51957`, owner fixture, synthetic staff/messages, loopback only):
  ```
  GOLDSETTLE_E2E_REAL=1 GOLDSETTLE_TEST_PANEL=http://127.0.0.1:51957 \
  NODE_PATH="C:/Users/Zamaneh/AppData/Local/Temp/gs-e2e-deps/node_modules" \
  CHROMIUM_PATH="C:/Program Files/Google/Chrome/Application/chrome.exe" node tests/e2e/run-all.cjs
  ```
  → exit 0; `PASS 01-login-roles.cjs` … `PASS 14-real-panel.cjs`; 41 tests passed across 14 files:
  ```
  ui-control coverage: 385/385 (100%) · screens: 52
  business-scenario coverage: 42/42 (100%)
  report: C:\Users\Zamaneh\AppData\Local\Temp\gs-e2e-report-1797967943789.json
  ```
- Per-file test counts: 01 7/7, 02 5/5, 03 9/9, 04 3/3, 05 3/3, 06 5/5, 07 2/2, 08 2/2, 09 7/7, 10 3/3, 11 3/3, 12 2/2, 13 3/3, 14 1/1.
- Without `GOLDSETTLE_E2E_REAL=1`: 01..13 PASS (exit 0), `ui-control coverage: 384/385 (99.7%)` was before the offline-ref fix; after it the fixture-only run reports `385/385 (100%) · screens: 51`, `business-scenario coverage: 41/42 (97.6%)` because `run-all.cjs` SKIPs `14-real-panel.cjs` (BS-42). Documented in `tests/README.md`.
- `businessScenarios.perFile` maps every BS-01..BS-42 to its file (stored in `progress.json` → `coverage.businessScenarios`).
- No `tests/ui-*.cjs` or `web/`/`server/` file changed (`git status --short -- tests/ui-*.cjs web/ server/` empty).

## Discoveries / notes (not changed — tests-only card)
- Manager dashboard policy confirm: after a successful `policies/confirm` the component sets a success notice and calls `refresh()`, which unmounts `PolicyCommands` while `data` reloads, so the success text is transient and the panel re-renders after reload. Test asserts preview closes, two confirm calls (null then approval header, identical body) and the dashboard reload. Pre-existing UI behaviour; candidate for a small UX fix card if the owner wants a persistent confirmation.
- Customer app request form sends `minimum`/`maximum` exactly as typed (no Persian-digit normalization), while `count` is numeric; test asserts the exact payload. Pre-existing behaviour.
- `GetByLabel` cannot be used on `<select>` elements wrapped in a label that also contains `<option>` text; tests use `select[name=...]` locators for those. Manifest crawler strips option text so names stay clean.
- `CustomerApp` payment labels lack entries for `successful`/`corrected`; fixture uses labelled enum values. Pre-existing copy gap.
- After choosing an order tab in the mobile drawer the rail must be re-opened via `.nav-burger`; drawer transitions need `waitFor` visible/hidden instead of immediate `isVisible()`.

## Gates
- G4 fixture E2E suite: **pass** — all 14 files PASS; fixture-only run 13 files PASS; per-file counts above.
- G5 real-panel smoke: **pass** — `14-real-panel.cjs: 1/1 passed` and `PASS 14-real-panel.cjs` in the full run against the loopback compiled fixture panel (`web/dist` bundle `index-DZweUSSo.js`); no console/page errors, no non-loopback request. UX-B6 must re-run against its own documented fixture and record the full L3 regression + G10.
- G9 UI control coverage: **pass** — `ui-control coverage: 385/385 (100%) · screens: 52`, `IGNORES` empty, 3 absent mockup-only contracts.
- G12 business scenario coverage: **pass** — `business-scenario coverage: 42/42 (100%)` with `GOLDSETTLE_E2E_REAL=1` (BS-01..BS-41 fixture suites, BS-42 real-panel smoke).
- G8 graphify: **pass** — `python scripts/code_graph.py` → 2273 nodes / 9865 edges / 82 communities; `python scripts/code_graph.py --check` → `Graphify current: 125 files, source SHA256 2536cbb3a6b5588d6b9f7f44cdc4e782166d95662693d2083a8c760413744ab7` (OK). Impact: new `tests/e2e/*` modules/manifest only (test code); no `web/` or `server/` symbols changed.
- UX-B6 gates not part of this card: G1/G2/G3/G6/G7/G10 (G3 full 19 `tests/ui-*.cjs` gate; note `ui-partner-dossier` 390px pre-existing issue and `ui-store` needing `GOLDSETTLE_TEST_PG` were documented in `handoffs/UI-DATE-FA.md`).

## Blocker / open items
- None for UX-B5.
- UX-B6 remains: re-run all 19 `tests/ui-*.cjs`, `dotnet build`, `dotnet test` (record PG skips), 14-real-panel against its documented fixture, and obtain explicit owner visual approval (G10). Pre-existing `ui-partner-dossier` 390px failure needs an owner decision or a focused fix before G3 can pass.
- Discovery v0.9 (`docs/review/discovery-v0.9/`): D00 awaits owner answers (C-01..C-12, OI-01..OI-27); only D11 ready — defer to a separate session/task.

## Exact next step (for the next session)
- Resume AX per AGENTS.md one-card rule: UX-B6. Run all 19 `tests/ui-*.cjs` with their fixtures (record PG skips), `dotnet build server/GoldSettle.csproj --nologo`, `dotnet test tests/GoldSettle.Tests/GoldSettle.Tests.csproj`, `node tests/e2e/run-all.cjs` with `GOLDSETTLE_E2E_REAL=1` against the disposable compiled panel, then request owner G10 approval (light+dark, desktop+mobile) before marking gates pass.

## Rollback
- `git revert <UX-B5 commit sha>` — removes/restores only `tests/e2e/*`, the `tests/README.md` E2E section, the handoff and tracker edits; `web/`, `server/` untouched.
