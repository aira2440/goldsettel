# UI-DATE-FA — Persian (Jalali) dates in all UI inputs and date objects

- Date: 2026-12-22
- Starting SHA: e14723fd9404cced655c5aad78fbbda52a435bc5
- Commit: `adea1015a3e3b180b57b0c47b1da22608e85280e` — `UI-DATE-FA: show all UI dates in Persian with Gregorian ISO API values`
- Status: done

## Completed work
- Owner requirement: all inputs/objects in the UI that show a date are Persian (Jalali calendar, Persian digits); API formats unchanged (Gregorian ISO date/datetime/query values).
- Added `web/src/persianDate.js`: Jalali↔Gregorian conversion (verified day-by-day against `Intl` for 2020–2032), `formatPersianDate`, `formatPersianDateTime` (zoned values via `Asia/Tehran`), `toPersianDigits`/`toLatinDigits`, `parseDateInput` (accepts Gregorian ISO or Jalali, Latin/Persian/Arabic digits), `parseDateTimeInput` (`datetime-local` replacement), `parseDateTimeWithOffset` (manual intake time with offset), `formatDetailValue` (audit detail JSON date strings to Persian, display only).
- Added `web/src/PersianDateInput.jsx`: `PersianDateInput` and `PersianDateTimeInput` — visible Persian text input + hidden input carrying the Gregorian ISO value under the original `name` (so forms/API payloads and `input[name=day]` machine-value assertions stay unchanged); accepts Gregorian ISO input and reformats to Persian on blur.
- `web/src/main.jsx`: orders due date, proposal due date, request draft due input (label `سررسید درخواست`), receive-request due/version history, allocation proposal due, settlement-day close input (label `روز تسویهٔ تهران`, Persian validation + not-after-today guard), closed-day summary, timing-case original/bank/current day + bank time (Persian digits), review queue bank-date filter, comparison/fields/history date values, manual intake `sentAt` placeholder and Persian/ISO parsing to ISO-with-offset, follow-up datetime input, `reviewFields.date` label `تاریخ بانک`, `save_field` date normalization to ISO.
- `web/src/Customers.jsx`: balance due date input, history from/to inputs, audit/source-record detail date rendering via `formatDetailValue`.
- `web/src/CustomerApp.jsx`: balance due + request due inputs (`سررسید درخواست`), validation error if empty/invalid, summary bank time Persian digits.
- `web/src/ManagerDashboard.jsx`: dashboard from/to date inputs, policy preview scope/extended due and limit due dates.
- `web/src/PartnerDossier.jsx`: dossier from/to date inputs, `bankTime` formatted as Persian date/time.
- `tests/ui-*.cjs` minimal date-display updates (no behavioral checks weakened): `ui-requests.cjs` and `ui-customer-app.cjs` use the renamed label `سررسید درخواست`; `ui-settlement-day.cjs` uses label `روز تسویهٔ تهران` and asserts `۱۴۰۴/۱۰/۲۵ ۱۸:۰۰:۰۰`; `ui-timing-cases.cjs` asserts `۱۴۰۴/۱۰/۲۵ ۱۸:۰۰:۰۰` and `۱۴۰۴/۱۰/۲۶`. `ui-proposals.cjs` passes unmodified (hidden `input[name=day]` still carries `2026-01-15`).
- `tests/e2e/lib/harness.cjs`: fixed `panelPage` option `login` shadowing the `login()` helper (rename `autoLogin`).
- Added `tests/persian-date.cjs` (no-browser regression: 4749 days Intl match + parse/format/offset/detail) and `tests/persian-dates-ui.cjs` (Playwright fixture check: Persian display/input, ISO API/query values across orders, settlement day, request draft, dashboard, customers history, partner dossier, customer app balance/request).
- `tests/README.md`: «Persian dates» section with rule, files and commands.

## Files changed
- `web/src/persianDate.js` (new)
- `web/src/PersianDateInput.jsx` (new)
- `web/src/main.jsx`, `web/src/Customers.jsx`, `web/src/CustomerApp.jsx`, `web/src/ManagerDashboard.jsx`, `web/src/PartnerDossier.jsx`
- `tests/persian-date.cjs` (new), `tests/persian-dates-ui.cjs` (new)
- `tests/ui-requests.cjs`, `tests/ui-customer-app.cjs`, `tests/ui-settlement-day.cjs`, `tests/ui-timing-cases.cjs`
- `tests/e2e/lib/harness.cjs`
- `tests/README.md`, `handoffs/UI-DATE-FA.md`

## Verification (real output)
- `cd web && npm run build` → exit 0 (`dist/assets/index-DZweUSSo.js` 372.36 kB, `index-DruJsu-X.css` 21.46 kB, Vazirmatn woff2 111.15 kB); dist copied to disposable `panel-app/wwwroot` (temp only).
- `node tests/persian-date.cjs` → `persian-date: 4749 days matched Intl; format/parse/offset/detail checks passed`.
- `NODE_PATH=<temp playwright> CHROMIUM_PATH=<chrome> node tests/persian-dates-ui.cjs` → `persian-dates-ui: 7/7 passed (Persian display/input; API payloads remain Gregorian ISO)`.
- Existing 19 UI tests (disposable static server 51990 + disposable compiled panel ports 51957/51958/51961/51962/51963; synthetic fixtures only):
  - Pass (16): `ui-allocations`, `ui-baseline`, `ui-customer-app` (S20 fixture), `ui-customers` (fresh s01 fixture), `ui-instructions`, `ui-manager-dashboard`, `ui-panel-approval`, `ui-payment-match`, `ui-payment-posting`, `ui-payment-split`, `ui-proposals`, `ui-receipts`, `ui-receive`, `ui-requests`, `ui-review`, `ui-settlement-day`, `ui-timing-cases` → each exit 0 with its original success line.
  - `ui-partner-dossier`: fails at line 15 at 390px viewport waiting for the rail button `مدیریت مشتریان`. Pre-existing mockup-B shell behavior (`web/src/style.css` `@media (max-width: 960px)` hides `.rail` with `visibility: hidden` until `.nav-burger` opens the drawer); not caused by the date change (shell CSS untouched). Leave for the mockup-B G3 gate (UX-B6) or a separate fix; do not mask in the date task.
  - `ui-store`: not run — requires `GOLDSETTLE_TEST_UI_FIXTURE` old/new snapshots generated by the PostgreSQL-backed `S05ApiAndWorkerPreserveAmountsAndRecoverImportedQueue` test (`GOLDSETTLE_TEST_PG` unset, backend test skipped as documented).
- E2E harness smoke after harness fix: `node tests/e2e/run-all.cjs` → `PASS 01-login-roles.cjs`, `2/2 passed`, `ui-control coverage: 2/50 (4%) · screens: 3`.
- Backend fixture tests used only to create temp UI fixtures: `S21DossierActualHostScopesAndFormats` (1/1 pass), `S20RoutesShareClaimsPaymentAndSummary` theory (4/4 pass).
- Graphify: staged intended files, `python scripts/code_graph.py` → 2186 nodes / 9569 edges; `python scripts/code_graph.py --check` → `Graphify current: 112 files, source SHA256 609d782c9c527b5f4e00c81a41752e1f31c5671f3292f1d62f559eddcbf70e1e` (OK). Impact: new `web/src/persianDate.js` + `web/src/PersianDateInput.jsx` (imported by `main.jsx`, `Customers.jsx`, `CustomerApp.jsx`, `ManagerDashboard.jsx`, `PartnerDossier.jsx`), new date UI/node checks, harness `panelPage` option fix; no `server/` changes.

## Gates
- Date requirement: verified above.
- Existing regression tests: 16 passed; `ui-partner-dossier` pre-existing mobile-drawer shell failure; `ui-store` skipped (PostgreSQL fixture env unset).

## Blockers / open questions
- `ui-partner-dossier.cjs` fails at 390px because the mockup-B shell hides the rail until the mobile drawer is opened (`nav-burger`); this test was not part of the earlier G3-smoke subset. Needs a decision: open the drawer in the test (touches one of the 19 tests) or keep it as a UX-B6 G3 blocker.
- Manager policy command syntax text in `ManagerDashboard` remains Gregorian inside the API command text; parsed preview and limit dates are Persian.

## Exact next step (for the next session)
- UX-B5 on the updated UI: fill `tests/e2e/02-shell-navigation.cjs` … `13-responsive-a11y.cjs`; manifest must include the Persian date inputs (hidden ISO + visible Persian text) and the renamed labels; aim for `ui-control coverage: C/C (100%)` (G9) and `business-scenario coverage: 42/42 (100%)` (G12).

## Rollback
- `git revert <UI-DATE-FA commit sha>` — restores Gregorian `<input type="date">` inputs, old labels/assertions and removes `persianDate.js` / `PersianDateInput.jsx` and the date checks; `server/` untouched.

## Paths
- `web/src/persianDate.js`, `web/src/PersianDateInput.jsx`
- `tests/persian-date.cjs`, `tests/persian-dates-ui.cjs`
- `tests/README.md`, `docs/review/mockup-b/progress.json`
