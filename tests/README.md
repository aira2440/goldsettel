# S01 baseline tests

Use only disposable synthetic data. In the repository root run

```sh
dotnet build server/GoldSettle.csproj
dotnet test tests/GoldSettle.Tests/GoldSettle.Tests.csproj --logger "console;verbosity=detailed"
(cd web && npm ci && npm run build)
```

The integration suite uses the actual API host but replaces both HTTP transports. The first test intentionally takes at least 120 seconds. No Telegram, Ollama or Kimia endpoint is contacted. It records synthetic state/response snapshots in test output. The original pilot expects toman in its order/review DTOs; this is a baseline fixture, with no change to the later integer-IRR contract.

## Browser check

With .NET 10, Node.js, Playwright and a Chromium executable available, run the web build above and publish the server to a disposable directory. Use a separate config file with an empty Telegram token, no Ollama model, a free loopback panel port, and its own temporary dataPath. Copy web/dist into the published app's wwwroot. Seed store.json in that temporary dataPath with the following synthetic snapshot:

```json
{"owner":101,"groups":[{"customer":"12","chatId":-1201,"title":"Synthetic","members":[]}],"messages":[{"id":1,"chatId":-1201,"messageId":51,"sender":101,"customer":"12","kind":"text","text":"حساب آزمایشی بدون مبلغ","sentAt":"2026-01-15T14:25:00Z","mode":"live","status":"review","intent":"account","hint":"مبلغ مشخص نیست"}]}
```

In this disposable config set `staff` to an array with owner `telegramId: 101`, `role: 0`, and `tokenSha256` computed as the hex SHA-256 of `"a".repeat(64)` (fixture only). Start the published app using GOLDSETTLE_CONFIG set to the temporary config. Run `GOLDSETTLE_TEST_PANEL=http://127.0.0.1:5182 CHROMIUM_PATH=/path/to/chromium node tests/ui-baseline.cjs` (adjust the port and executable; Playwright must be resolvable by Node). The browser opens the inbox row, checks the missing-amount hint and required empty amount input, and asserts zero orders and entries. It performs no POST requests. Alternatively inspect these same fields manually. Stop the temporary app and delete its data/config after the check. Never use a real panel.

## S02 receive regression

The .NET suite additionally uses fake Telegram/network responses, a controlled OCR gate and a manually advanced clock. It verifies startup failure, no webhook changes, idle vs stalled polling, safe error/recovery, owner-only private status, invalid model output and the save-before-ack boundary. No live service is contacted. The synthetic two-group supervised procedure is in `tests/S02-supervised.md`.

To test the compiled panel with old/missing API keys and stale status, serve `web/dist` on a disposable loopback HTTP server, then run `GOLDSETTLE_TEST_PANEL=http://127.0.0.1:51994 CHROMIUM_PATH=/path/to/chromium node tests/ui-receive.cjs` with Playwright available. All `/api/state` requests are intercepted with synthetic data; the check exercises recovery after a failed refresh. Existing `ui-baseline.cjs` remains applicable.

## S05 transactional pilot: staging, cutover and recovery

Install PostgreSQL in an isolated environment. Set `GOLDSETTLE_TEST_PG` to a disposable server connection string with CREATE DATABASE access, then run `dotnet test tests/GoldSettle.Tests/GoldSettle.Tests.csproj --filter FullyQualifiedName~StageTests`. Without the variable the PostgreSQL tests are explicitly skipped, not passed. No Telegram, Ollama or Kimia client is used in the migration tests.

**V01 task test database (revision 4.6, `OWNER-DECISIONS.md` §S + §U):** `StageSandbox` uses one reusable task database per task and lane instead of creating and dropping a database per test. Environment: `GOLDSETTLE_TEST_DB_TASK` (default `default`), `GOLDSETTLE_TEST_DB_LANE` (default `l1`, V04 lanes use `l1`/`l2`), `GOLDSETTLE_TEST_DB_RUN` (run identifier recorded on the exclusive lease; generated when unset). Names: `goldsettle_stage_task_<task>_<lane>` (slot 1) and `_s<n>` for a simultaneous sandbox in the same test. Before each test the helper acquires an exclusive session advisory lock (run id in `application_name = gs-v01-lease:<run>`), verifies the exact name, owner, no other connected session and no non-system object outside schema `goldsettle`, then runs `DROP SCHEMA IF EXISTS goldsettle CASCADE` and asserts the baseline is empty; schema creation is left to the code under test (no `EnsureCreated` in the reset). Any name-guard, lease, ownership/isolation or reset failure is logged to stderr and `%TEMP%/gs-v01/taskdb-<pid>.log`, counted, and falls back to a fresh disposable `goldsettle_stage_<guid>` database dropped `WITH (FORCE)` on `Dispose`; test bodies are never wrapped, so a failed assertion stays a failed test. Cleanup is an explicit helper command after the suite (drops only that task/lane's task database and slots, never `goldsettle_stage_local` or the `goldsettle_stage_<hex>` leftovers): `GOLDSETTLE_TEST_PG=<disposable> GOLDSETTLE_TEST_DB_TASK=<task> GOLDSETTLE_TEST_DB_LANE=<lane> GOLDSETTLE_TEST_DB_CLEANUP=1 dotnet test tests/GoldSettle.Tests/GoldSettle.Tests.csproj --filter "FullyQualifiedName~V01_CleanupCommand"`.

For staging, stop all pilot writers and make a **copy** of `store.json` and referenced attachments in a private directory. Use a dedicated empty PostgreSQL database named `goldsettle_stage_*` and set `GOLDSETTLE_STAGE_DB` privately (never in Git or logs). Run `dotnet run --project server/GoldSettle.csproj -- --stage-legacy /private/copy/store.json`. It does not start the panel or worker; it records counts, legacy source hash, attachment-link checksum, original bytes and cursor, with all legacy mock orders and outgoing jobs held. A repeat with identical input verifies counts and totals; a changed input requires a new staging database. Invalid balances, orphan rows, missing or mismatched attachments abort rather than guessing. The staging command never activates the runtime. Rollback before activation is dropping only the dedicated staging database; the source copy is unchanged and restorable from its recorded bytes.

**Cutover rehearsal (disposable pilot only):** stop all writers/workers, including older executables that do not honor the new writer lock. Keep the staging source and its attachments in the same private data directory. Verify the staging hash and totals. Set `storeConnection` in the private local configuration to the dedicated staged database and `activateStagedStore` to `true`. Keep Telegram token empty unless using the isolated fake transport tests. The first launch checks the snapshot bytes and attachment hashes, upgrades the v1 schema to v2 in a transaction, holds all imported inbox/orders/entries and outbox, and writes a directory/DB binding marker before activation. Subsequent launch set `activateStagedStore` to `false`. A `store.postgres` marker prevents automatic JSON fallback; the DB session advisory lock and directory writer lease reject another current-version writer. Never delete marker files to bypass a hold. `store.json` remains an untouched backup; working data and analysis queue are projected from relational rows. The legacy API displays explicit toman; the DB stores checked integer IRR. Historical held amounts remain visible for reconciliation, never count against new mock reservations or authorize sends. If a database commit fails, writes remain held until a restart and reconciliation.

**Rollback after writes:** stop the host and workers, preserve DB backup, reconcile current counts, integer IRR, attachment digests, cursor and pending/unknown delivery states. With the same private config run `dotnet run --project server/GoldSettle.csproj -- --rollback-relational /private/new-empty-directory`. It creates a new snapshot and copies verified attachment bytes without overwriting old data, retires the database, and removes the recovery hold only after retirement commits. The old directory still refuses JSON startup and the retired database refuses activation. Verify the new snapshot and cursor before pointing configuration at the recovery directory with `storeConnection` omitted and `activateStagedStore` false. A leftover `store.rollback.pending` requires operator reconciliation; never delete it blindly. Retain the retired database (including update keys) as audit evidence. No real cutover is performed by tests.

For the full S05 API/browser rehearsal, set `GOLDSETTLE_TEST_PG` to a disposable server as above, and optionally `GOLDSETTLE_TEST_UI_FIXTURE` to a private temporary directory for synthetic response snapshots. Run the entire test suite. The `S05ApiAndWorkerPreserveAmountsAndRecoverImportedQueue` test captures old/new actual API responses from fake transport hosts. Serve `web/dist` on loopback and run `node tests/ui-store.cjs` with `GOLDSETTLE_TEST_UI_FIXTURE`, `GOLDSETTLE_TEST_PANEL` and Chromium/Playwright as described above. It compares old/new UI amounts and verifies historical send controls are disabled.

## S09 خوانش فیش

در کپی آزمایشی، ImageMagick 7 (`magick`)، Poppler (`pdfinfo` و `pdftoppm`) و Tesseract با داده‌های `fas` و `eng` را در مسیر ابزارهای محلی قرار دهید. `zbarimg` برای خواندن QR استفاده می‌شود. نصب این ابزار در ویندوز باید جداگانه بررسی شود. با نمونه‌های کاملاً مصنوعی از ریشهٔ پروژه اجرا کنید.

```bash
GOLDSETTLE_TEST_RECEIPT_TOOLS=1 dotnet test tests/GoldSettle.Tests/GoldSettle.Tests.csproj --filter FullyQualifiedName~S09 --logger 'console;verbosity=detailed'
```

آزمون ابزار محلی، PDF دوصفحه‌ای انگلیسی را خودش می‌سازد. `GOLDSETTLE_TEST_RECEIPT_PERSIAN` مسیر PNG مصنوعی با عنوان «رسید آزمایشی»، «مبلغ: ۸۰۰۰۰۰ ریال»، «کارمزد: ۲۰۰ ریال» و «شماره پیگیری: ۰۰۱۲۳۴۵۶» است. کنترل رگرسیون برای تصویر اختیاری فارسی با خوانش مشاهده‌شده در Tesseract 5.5.0 تنظیم شده است و برای نسخه یا فونت دیگر باید با خروجی همان نمونه تطبیق داده شود. `GOLDSETTLE_TEST_RECEIPT_QR` مسیر PNG مصنوعی QR با متن `Tracking: 00123456` است. در صورت تنظیم متغیر QR باید `zbarimg` واقعاً در دسترس باشد.

هر نسخهٔ خوانش به شناسهٔ ردیف پیوست، هش اصل و نسخهٔ منبع وصل است. `originalCorners` مختصات پیکسلی چهار گوشه روی تصویر صفحه، به ترتیب بالا-چپ، بالا-راست، پایین-راست، پایین-چپ است. `rotation` چرخش ساعت‌گرد پس از تصحیح پرسپکتیو است. `bounds` فیلد در تصویر تصحیح‌شده و چرخیده ثبت می‌شود. رندر تصویر حداکثر ۲۴۰۰ پیکسل در ضلع بلند و رندر PDF حداکثر ۲۰۰۰ پیکسل است. نتیجهٔ خوانش ماشینی برای بررسی دستی است. مبالغ نرمال‌شده به ریال و شناسه‌ها رشته‌ای هستند.

برای بازگشت، در پیکربندی خصوصی `ocr.receiptReaderEnabled` را `false` کنید. اصل‌ها و نسخه‌های قبلی در دسترس می‌مانند و اصل تازه به صف بررسی می‌رود. بازگشت به برنامه‌ای که محافظ ثبت تک‌فیش را ندارد، نیازمند توقف نویسنده‌ها و تطبیق داده است.

## S17-CM customer registry and onboarding

Run the full backend suite with isolated PostgreSQL and the browser setup above. For just the new contracts use `dotnet test tests/GoldSettle.Tests/GoldSettle.Tests.csproj --filter FullyQualifiedName~CM_` (PostgreSQL environment required for recovery). `CM_OnboardingActualHostDiscoveryRepresentativeAndQuarantine` uses real host routes/poller/registry with fake network and the real approval provider. Non-CM sensitive routes remain fail-closed. Test data contains no actual customers or Telegram sends. With the disposable compiled panel, run `node tests/ui-customers.cjs`; set `GOLDSETTLE_CM_SCREENSHOTS` to a private fixture directory for desktop/mobile screenshots. An ephemeral private binding code screenshot is not suitable for publication. See [operator guide](../docs/customer-onboarding.md).

### S17-CM — تأیید مستقل مصوب

`CM_ApprovalActualProviderRejectsWrongActorGroupEditBodyVersionReplayAndConcurrency`, `CM_ApprovalRestartInvalidatesConfirmedChallenge`, `CM_OnboardingActualHostDiscoveryRepresentativeAndQuarantine` و `CM_HistoryProjectsAuthoritativeFinancialSourcesAndScopedDrillDown`: ثبت واقعی DI، تأیید از fake Telegram private owner، replay/expiry/stale/wrong identity/body، restart، cancellation، drill-down و retry قرارداد. `ui-customers.cjs` پروتکل challenge/retry/cancel را با response ساختگی و remainder UI را با پنل ایزوله واقعی می‌آزماید. هیچ credential واقعی یا token خام challenge ذخیره نشود.

Local OCR repeatability: Tesseract 5.5.0 with official `tessdata_best` English model (SHA256 `8280aed0782fe27257a68ea10fe7ef324ca0f8d85bd2fd145d1c2b560bcb66ba`) and original Persian model (SHA256 `db1c0a91208aff00d3cf1ed2c1d23f76419afd5f024688b4f71adc3f2ce4a505`) via private TESSDATA_PREFIX resolved existing colored-ink OCR smoke failure; no OCR code/fixture/assertions changed. Keep models outside Git.

## S20 customer app

Run the S20 server tests with a separate PostgreSQL server as described above. The app acquires its identity from a pre-established synthetic customer profile, and the test runner uses fake Kimia and synthetic Telegram transport.

```bash
export GOLDSETTLE_S20_UI_FIXTURE="$(mktemp -d)"
dotnet test tests/GoldSettle.Tests/GoldSettle.Tests.csproj --filter FullyQualifiedName~S20
(cd web && npm ci && npm run build)
```

The S20 test creates a private synthetic browser fixture at that directory. Publish the .NET server to a disposable directory and copy `web/dist` into its `wwwroot`. Start that executable from the publish directory with `GOLDSETTLE_CONFIG` pointing to the fixture's `app-fixture.json`. Run `node tests/ui-customer-app.cjs` with the same fixture variable, Chromium and Playwright. The fixture uses loopback port 51957, an empty Telegram token, and mock Kimia. Use a fresh fixture for each run. Keep fixture files out of the repository.

## S25 functional final acceptance

Run the functional regression against a disposable PostgreSQL instance with synthetic fixtures and the mock Kimia adapter. Enable the S24 backup tool test and the S09 local OCR fixtures using the instructions above. The owner deferred the scale and performance benchmarks. The single excluded history-volume benchmark is separate from the functional writer, reservation and duplicate-receipt races.

```bash
export GOLDSETTLE_S24_TOOLS=1
s25_results="$(mktemp -d)"
dotnet test tests/GoldSettle.Tests/GoldSettle.Tests.csproj \
  --filter 'FullyQualifiedName!~CM_HistoryVolumeIsScopedAndStableUnderConcurrentReads' \
  --results-directory "$s25_results" --logger 'trx;LogFileName=s25.trx'
python scripts/s25_acceptance.py "$s25_results/s25.trx" "$s25_results/acceptance.json" \
  --environment 'disposable PostgreSQL, local OCR and mock transport'
```

Generate the report even after an unsuccessful test run when the TRX is available. The reporter requires all listed theory rows, returns nonzero for failed or missing coverage and excludes raw transport diagnostics. Test durations are trace context. Run the separate synthetic Chromium checks documented above and in the S25 handoff. Keep the TRX, browser fixtures and raw logs outside Git.

## Evidence taxonomy (review plan revision 3.1, 2026-12-23)

- **L1 — supplementary UI contract:** fixture-intercepted browser tests such as `tests/e2e/01..13-*.cjs` (and fixture-driven `tests/ui-*.cjs` that intercept `/api/**`) serve `web/dist` and answer API calls from synthetic fixtures. They prove UI contracts only and are **not** backend E2E acceptance.
- **L2 — primary backend E2E:** real application host/API + disposable PostgreSQL (`GOLDSETTLE_TEST_PG`) + mock Kimia (`FakeKimia`) + fake Telegram/TestClock, for example the integration tests in `tests/GoldSettle.Tests`. Assert both observed results and prohibited side effects.
- **L3 — real browser → API → PostgreSQL:** Playwright/Chromium against the real compiled panel and real API host backed by disposable PostgreSQL with no `/api/**` interception (the `tests/e2e-real/` harness below; the `GOLDSETTLE_E2E_REAL=1` real-panel smoke is only a fixture-data smoke without PostgreSQL).
- **Unit:** supporting evidence only; never the sole acceptance for a card.
- **External:** real Kimia remains P01 blocked; nothing here counts as external acceptance.

Authoritative plan/tracker/kickoff after 2026-12-23: `docs/review/2026-12-23-consolidated-development-replan.md`, `docs/review/2026-12-23-task-tracker.json`, `docs/review/2026-12-23-kickoff-prompt.md`. `tests/e2e/01..13-*.cjs` remain L1 supplementary only. Requirement/evidence traceability (per requirement, existing test name and evidence class): `docs/review/2026-12-23-requirements-traceability.md` (Q01, 2026-12-23).

## Real browser → API → PostgreSQL harness (E01, `tests/e2e-real/`)

**L3-real acceptance harness.** It publishes the real compiled panel (`dotnet publish server/GoldSettle.csproj -c Release`) with the current `web/dist` copied into its `wwwroot`, starts it on a loopback port backed by a **disposable PostgreSQL database**, and drives real Chromium against it. `/api/**` interception is forbidden: the harness records any `page.route` call and fails, and a static scan rejects `.route(...)`/`.routeFromHAR(...)` entries mentioning `/api` inside `tests/e2e-real/`. Every `/api/**` response must come from the loopback panel; console errors, page errors, non-loopback requests and any failed response other than the expected token-less `GET /api/state` 401 login probe fail the run. This suite is mandatory for every changed screen and critical journey (`G3`); `tests/e2e/01..13-*.cjs`, `14-real-panel.cjs` and fixture-mocked `tests/ui-*.cjs` stay L1 supplementary.

Files:

- `tests/GoldSettle.Tests/RealE2EFixture.cs` — test-only fixture generator, gated by `GOLDSETTLE_REAL_E2E_FIXTURE` (a private temp directory). Without the variable it is a no-op. It creates a disposable `goldsettle_stage_*` database on `GOLDSETTLE_TEST_PG`, writes a synthetic snapshot (no real customer data; one synthetic group/customer, messages, order/entry, two seeded D11 manager daily reports for owner and manager) and stages it through the existing `LegacyStage.Import` path, then writes `config.json` (synthetic fixture-only staff tokens: owner `'a'.repeat(64)` id 101, manager `'c'.repeat(64)` id 103, manager scope customer `12`, empty Telegram token, mock only) and `fixture.json`. `GOLDSETTLE_REAL_E2E_CLEANUP=1` drops only the `goldsettle_stage_*` database recorded in `fixture.json`.
- `tests/e2e-real/lib/seed.cjs` — fixture generation/cleanup invocation (shared by harness/scripts) and `apiRequest()` for real public panel API calls with synthetic tokens.
- `tests/e2e-real/lib/harness.cjs` — environment creation (temp fixture + disposable DB + published panel), loopback server start/stop and `/health/live` wait, Chromium page with runtime interception/console/page/loopback tracking, `assertClean()`, static interception scan and temp report JSON.
- `tests/e2e-real/01-baseline-login-dashboard-report.cjs` — `E2E-E01-1` baseline journey: owner login → dashboard from the real API/PG → D11 manager report section shows the seeded reports (Persian date `۱۴۰۴/۱۰/۲۵`, amount, recipients) → reload/role switch to manager shows only the manager report → server restart with `data/store.json` hidden reloads the seeded state/reports from PostgreSQL → negative control: a config whose `storeConnection` names a missing database refuses to start (proves the green run is database-backed, not fixture/mocked).

Commands (fixture, database and report stay in the OS temp directory; never commit them):

```sh
dotnet build server/GoldSettle.csproj --nologo
(cd web && npm ci && npm run build)
export GOLDSETTLE_TEST_PG="Host=127.0.0.1;Port=<port>;Username=postgres;Password=<temp>;Database=postgres"
dotnet test tests/GoldSettle.Tests/GoldSettle.Tests.csproj --filter "FullyQualifiedName~RealE2E"   # no-op without GOLDSETTLE_REAL_E2E_FIXTURE
NODE_PATH="<folder containing playwright>" CHROMIUM_PATH="<path to chrome/chromium>" node tests/e2e-real/01-baseline-login-dashboard-report.cjs
```

`GOLDSETTLE_TEST_PG` must name a disposable PostgreSQL server with CREATE DATABASE access. When the node script runs without `GOLDSETTLE_REAL_E2E_FIXTURE`, it generates its own fixture (spawning the filtered RealE2E fixture test), publishes the panel in the temp directory and cleans up the database and temp directory on exit. To reuse a fixture generated upfront, set `GOLDSETTLE_REAL_E2E_FIXTURE=<private temp dir>` for both the fixture test and the node script (the caller then owns cleanup with `GOLDSETTLE_REAL_E2E_CLEANUP=1` and removing the directory). Optional: `GOLDSETTLE_REAL_E2E_PANEL_DIR` reuses a published panel directory; `GOLDSETTLE_E2E_REAL_REPORT_DIR` sets the report JSON directory (default `%TEMP%/gs-e2e-real-reports`). The report includes the scenario, steps, fixture port/database/stage source SHA-256, observed API paths, restart evidence and negative-control exit code. No secrets, fixtures, screenshots or reports are committed.

## E2E (Mockup B)

Fixture-driven Playwright suite for the redesigned web panel (`tests/e2e/`). This suite is **L1 supplementary UI-contract evidence only** (see Evidence taxonomy above); it is not backend E2E acceptance. Layer L1 needs only Node, Playwright (resolvable via `NODE_PATH`), a Chromium executable (`CHROMIUM_PATH`) and the built bundle (`cd web && npm ci && npm run build`). It contacts no Telegram, Kimia or PostgreSQL endpoint: `tests/e2e/lib/harness.cjs` serves `web/dist` on `127.0.0.1` and answers every `/api/**` call from synthetic fixtures (`tests/e2e/lib/fixtures.cjs`). Only `'a'.repeat(64)` / `'1'.repeat(64)` fixture tokens are used; never commit fixtures, screenshots or real data.

```sh
cd web && npm ci && npm run build && cd ..
NODE_PATH="<folder containing playwright>" CHROMIUM_PATH="<path to chrome/chromium>" node tests/e2e/run-all.cjs
```

- Run one scenario alone: `node tests/e2e/01-login-roles.cjs` (same `NODE_PATH`/`CHROMIUM_PATH`).
- Optional screenshots into a private temp dir: set `GOLDSETTLE_E2E_SHOTS`.
- `run-all.cjs` spawns every `tests/e2e/NN-*.cjs`, prints `PASS/FAIL <file> (<ms>)`, prints two **separate** coverage lines — `ui-control coverage: C/C (100%) · screens: S` (gate G9) and `business-scenario coverage: P/42 (100%)` (gate G12) — writes the summary JSON to `%TEMP%/gs-e2e-report-<ts>.json`, and exits non-zero on any failure.
- Real-panel smoke (gate G5 / scenario BS-42): start a disposable compiled panel with synthetic fixture data (see tests/README fixture setup) and run `GOLDSETTLE_E2E_REAL=1 GOLDSETTLE_TEST_PANEL=http://127.0.0.1:<port> [GOLDSETTLE_TEST_PANEL_TOKEN=<synthetic token>] node tests/e2e/run-all.cjs` (token defaults to `'a'.repeat(64)`). Without `GOLDSETTLE_E2E_REAL=1` the runner SKIPs `14-real-panel.cjs` and reports 41/42 scenarios; with it, all 14 files run and coverage reaches 42/42. `14-real-panel.cjs` contacts only loopback, uses no real customer data and records BS-42.
- `tests/e2e/manifest.cjs` is the control manifest (`{screen, name, kind, test}`; `kind:'absent'` = must-not-exist negative contract; `IGNORES` = documented exceptions). `tests/e2e/lib/controls.cjs` crawls rendered controls and checks the manifest bidirectionally.

The existing `tests/ui-*.cjs` checks remain the L3 regression gate and are not modified by this suite. Cards, gates and progress: `docs/review/mockup-b/README.md` and `docs/review/2026-12-22-mockup-b-redesign-e2e-sonnet-plan.md`.

## Persian dates (owner rule, 2026-12-22)

All date inputs and date objects in the web panel display and accept the Persian (Jalali) calendar with Persian digits (for example `۱۴۰۴/۱۰/۲۵`). `web/src/persianDate.js` performs/validates the conversion and `web/src/PersianDateInput.jsx` renders text inputs whose hidden `name` field carries the Gregorian ISO value; typing a Gregorian ISO date (for example `2026-01-15`) is still accepted. API payloads, query parameters and stored values stay unchanged (`YYYY-MM-DD`, ISO datetimes, `YYYY-MM-DDTHH:mm`). Timestamps rendered through `toLocaleString('fa-IR', {timeZone:'Asia/Tehran'})` are already Persian.

```sh
node tests/persian-date.cjs
NODE_PATH=… CHROMIUM_PATH=… node tests/persian-dates-ui.cjs
```

The first check compares the conversion day-by-day with `Intl` and covers parse/format/offset/detail values without a browser; the second drives the built web panel with synthetic fixtures and asserts Persian display/input while API values remain Gregorian ISO. Existing UI tests whose selectors/assertions named the old Gregorian labels or text were updated minimally (`ui-requests`, `ui-customer-app`, `ui-settlement-day`, `ui-timing-cases`). The manager policy command text in `ManagerDashboard` keeps the server command syntax (Gregorian dates inside the command text); parsed preview/limit dates are shown in Persian.


## Verification workflow (revision 4.5 approved 2026-12-28 §S; revision 4.6 APPROVED 2026-12-28 §U: order V01 → V04 → V03; next eligible V01)

Full detail: `docs/review/2026-12-28-verification-workflow-replan.md`. Use three phases for every task:

- **Phase A — during implementation/debugging:** run only the focused tests for the changed behaviour and its direct dependencies (the card's focused filter from its tracker `implementation.commands` + graphify-affected classes, with disposable `GOLDSETTLE_TEST_PG`; only the card's own L3-real script). Do not run the full backend suite or the full L3-real round while iterating.
- **Phase B — final verification on frozen code:** build; focused L2; the card's real browser→API→PostgreSQL E2E and the existing L3-real regression set; full backend suite (or `scripts/run-backend-suite.mjs` once V04 is done); affected L1 `tests/ui-*.cjs` + `tests/e2e/run-all.cjs` when web changed; graphify fresh + `--check`. Record commands, exit codes, counts, durations and commit SHA in the handoff.
- **Phase C — invalidation:** any source or test edit after a final run invalidates the dependent evidence; rerun the affected focused checks and the mandatory final gates before marking the task done. Focused results never satisfy `G2`/`G3`/`G4`.

No test, assertion, gate, scenario or real browser E2E is removed, skipped, weakened or replaced to save time. Use disposable test databases only: never reset or modify `goldsettle_stage_local` (the application database) or another project's database. Optimization cards in tracker order after `C11M`: `V05` (done — docs), `V02` (done — `scripts/verify.mjs` evidence recorder; G4 pending: the final full-suite run had one teardown-only Docker `DROP DATABASE` flake, isolated rerun passed; the clean exit-0 confirmation is deferred to V01's mandatory regression runs), then revision 4.6 (APPROVED 2026-12-28 §U) **`V01` (next eligible)** — dedicated task-specific PostgreSQL databases `goldsettle_stage_task_<task>_<lane>` with isolated slots `_s2` for simultaneous sandboxes, exclusive test-database ownership (run-specific identifier + exclusive lease/concurrency-safe mechanism before resetting any database; never reset a database belonging to another session), verified clean baseline before each test with schema creation left to the code under test, ownership/isolation verification before reset, per-test disposable-DB fallback preserved and recorded for infrastructure/reset failures only (never hiding a failed test assertion) — → `V04` (backend suite parallel lanes, `dependsOn` V01) → `V03` (L3-real round runner). V02 G4 stays pending until V01 produces genuine passing full-suite regression evidence attributed to the actual verified revision. Each is accepted only after its own before/after measurement and stability check.

**V04 backend suite parallel lanes (revision 4.6, `OWNER-DECISIONS.md` §S + §U):** `node scripts/run-backend-suite.mjs [--no-build] [--with-env-tools] [--report-dir <dir>]` runs the full backend suite as two concurrent `dotnet test` processes: lane `l1` runs only `DelayedModelDoesNotBlockPollingOrOwnerStatus` (the intentional 120 s test) and lane `l2` runs every other test with the complementary filter. Each lane has its own TRX results directory, log file and V01 task-database lane (`GOLDSETTLE_TEST_DB_LANE=l1`/`l2`, `GOLDSETTLE_TEST_DB_RUN=<run>-l1`/`-l2`, so `goldsettle_stage_task_<task>_l1` / `_l2`; `GOLDSETTLE_TEST_DB_TASK` is passed through unchanged). The runner compares both lane TRX files against `dotnet test --list-tests` and exits non-zero on any failed test, lane failure, missing/unexpected/duplicate test, count mismatch or build failure. `--with-env-tools` sets `GOLDSETTLE_S24_TOOLS=1` and `GOLDSETTLE_TEST_RECEIPT_TOOLS=1` for both lanes so the tool-gated S24/S09 tests run instead of being skipped (requires the local tools above). Reports, TRX files and logs stay in the OS temp report directory, never inside the repository; a V02 evidence record can wrap the runner (`node scripts/verify.mjs record --id <name> --card <ID> --phase B -- node scripts/run-backend-suite.mjs --no-build`). After the run, drop the lane task databases with the V01 cleanup helper command above for `GOLDSETTLE_TEST_DB_LANE=l1` and `l2`.

**V03 L3-real round runner (revision 4.6, owner-approved amendment 2026-12-29):** `node tests/e2e-real/run-round.cjs --scripts 01,15,... | --all [--lanes 1|2] [--report-dir <dir>] [--stop-on-fail]` runs the unchanged `tests/e2e-real/NN-*.cjs` scripts against one published panel per round. It publishes the real panel once into the round's private temp root, builds the test project once, then lazily generates one template fixture per distinct `(lane, fixture variant)` actually required by the scripts assigned to that lane (six variants exist: default, support, accountant, uxc5, d01u+accountant, support+accountant; a small default-only round generates one template per lane, and the full 13-script one-lane round generates six). Each script receives its own clone `goldsettle_stage_v03_<round>_<script>_l<lane>` created with `CREATE DATABASE ... TEMPLATE` through the test-only Npgsql helper in `RealE2EFixture.cs`, plus a copied fixture directory whose `config.json` only has `storeConnection` database, `dataPath` and `panel.port` rewritten (raw JSON preserved for large integer channel IDs) and whose `fixture.json` paths/port/database are updated. Scripts run unchanged with `GOLDSETTLE_REAL_E2E_FIXTURE` + `GOLDSETTLE_REAL_E2E_PANEL_DIR` and `--no-build` for child policy hosts; every run stays real Chromium → real compiled panel → real API → disposable PostgreSQL with zero `/api/**` interception. `--lanes 2` assigns scripts round-robin to two lanes with distinct loopback ports and sequential scripts per lane. The round summary JSON (`<reportDir>/round-<roundId>.json`, schema `goldsettle-e2e-real-round-v1`) records publish count, required templates, generated templates, lane ports, per-script DB/template/clone/duration/status/counts, cleanup dropped/failed/leftovers and exit code. Cleanup drops every round clone/template DB and removes the private temp root; failures are listed as leftovers with a `node tests/e2e-real/run-round.cjs --cleanup-round <summary.json>` retry command. The runner refuses `GOLDSETTLE_TEST_PG` pointing at `goldsettle_stage_local`, refuses a report directory inside the repository, never prints the PG connection value, and never drops or modifies non-round databases. Standalone script commands above are unchanged.
