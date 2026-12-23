# GoldSettle — Mockup B UI/UX Corrective Plan (2026-12-24)

- **Purpose:** Sonnet-ready corrective cards for the implementation gaps found by `docs/review/2026-12-24-mockup-b-implementation-audit.md` (gaps `G-01`…`G-12`).
- **Design baseline:** approved Mockup B «دفتر طلا» + navy & gold palette + Vazirmatn + grouped navy rail + dark/mobile (`docs/review/mockup-b/DESIGN-REFERENCE.md`, `docs/review/goldsettle-mockup-B-gold-ledger.html`, `docs/review/mockup-b/reference/*.png`; owner approved 2026-12-22, UX-B6 G10 visual approval 2026-12-23).
- **Scope of corrective cards:** visual/UX/state-presentation fixes in `web/` only. No server/API/DTO/authz/business-logic changes, no new npm dependencies, no label/name/selector renames, no new screens or policy. Real Kimia remains P01 blocked; 18:00 Tehran cutoff unchanged (C-03).
- **Evidence rule:** each card is one Sonnet session and must follow the common conventions of `docs/review/2026-12-23-task-breakdown.md`: E2E-first, real browser→API→PostgreSQL `G3` via `tests/e2e-real/` (no `/api/**` interception), existing `tests/ui-*.cjs` + `tests/e2e/01..13` as supplementary L1, unit tests supporting only, graphify before/after + `--check`, handoff + tracker + commit + push + verified remote SHA.
- **Tracker integration:** cards `UXC1`–`UXC5` are inserted in `docs/review/2026-12-23-task-tracker.json` `order` right after `C10U` (Phase 1 corrective block) with `dependsOn: ["T00","E01"]` (both done) and `status: "ready"`. They do not change any earlier task's order or historical evidence.

## Common card rules (apply to every UXC card)

- **Read first:** `AGENTS.md`; the audit report and this plan; `docs/review/mockup-b/DESIGN-REFERENCE.md`; `docs/review/2026-12-23-decision-list.md` §2; the selected card in `docs/review/2026-12-23-task-breakdown.md`; `web/src/style.css` + affected JSX.
- **Preserve:** all accessible names/labels/headings/`aria-label`/`role="dialog"` texts/`name=` attributes/class hooks in plan Appendix B; all fetch/post calls; all auth/authz behavior; Persian dates (`PersianDateInput`/`persianDate.js`); RTL; dark mode; mobile drawer.
- **No new controls:** adding copy/classes/styles must not add interactive controls that fail `tests/e2e/manifest.cjs` coverage; if any control is added, update the manifest + a supporting L1 test in the same card.
- **Commands:** `python scripts/code_graph.py` before editing; `cd web && npm run build`; `dotnet build server/GoldSettle.csproj --nologo` (no server change expected; confirm clean); `dotnet test tests/GoldSettle.Tests/GoldSettle.Tests.csproj` with disposable `GOLDSETTLE_TEST_PG`; Playwright L3-real script under `tests/e2e-real/` (`NODE_PATH`, `CHROMIUM_PATH`, `GOLDSETTLE_TEST_PG`); optional `tests/ui-*.cjs` / `tests/e2e/run-all.cjs` L1 check; `python scripts/code_graph.py` + `python scripts/code_graph.py --check` after staging intended files.
- **Fixtures:** synthetic only; extend `tests/GoldSettle.Tests/RealE2EFixture.cs` only for synthetic staff/data needed by the new L3-real script (test-only, never a production backdoor); never commit fixtures/screenshots; no real customer data.
- **Done:** all card gates have executed evidence in the tracker task entry; handoff `handoffs/<ID>.md`; commit `<ID>: <summary>` + push `origin/main` + verify remote SHA and handoff visibility.

---

## UXC1 — Login and access-state UX fixes (G-01, G-02, G-06)

- **Depends:** T00 (done), E01 (done). **Owner gate:** approved mockup-B baseline (2026-12-22; UX-B6 G10 2026-12-23); fixes G-01/G-02/G-06, no new policy/screen.
- **Files:** `web/src/main.jsx`, `web/src/style.css`, `tests/e2e-real/30-login-access-states.cjs` (new L3-real), `tests/GoldSettle.Tests/RealE2EFixture.cs` (only if a synthetic support token is needed for the L3 test), `handoffs/UXC1.md`.
- **Steps:**
  1. **Wrong-token feedback:** keep a distinct auth-error state for a rejected submitted token (401/403 from `/api/state`), and render `<p className="error" role="alert">کلید دسترسی پنل معتبر نیست.</p>` inside the login card (`.login-card`). Do not show it on the initial unauthenticated probe before any submit; clear it on the next submit/success. Keep label «کلید دسترسی پنل», `name="token"`, `type="password"`, `minLength/maxLength={64}`, button «ورود».
  2. **Non-access role state:** in the `!state` branch, keep the `manager` branch unchanged; for other roles with `state === null` (currently `support`, StaffRole 4) render an explicit card using `.login-wrap`/`.login-card` (brand + message e.g. «نقش پشتیبان به صفحه‌های پنل دسترسی ندارد.» with role label «پشتیبان»; add `support:'پشتیبان'` to `roleNames`). Never render data or relax server authz.
  3. **Card radius:** `.login-card { border-radius: 20px; }` per `DESIGN-REFERENCE.md` §3.3 (padding stays `30px 28px`).
- **E2E (L3-real, mandatory G3):** `tests/e2e-real/30-login-access-states.cjs`:
  - `E2E-UXC1-1`: wrong 64-char token → `.error[role=alert]` visible in login card, stays login, no rail/tab/data; then correct owner token → rail shell.
  - `E2E-UXC1-2`: synthetic support token → explicit non-access message, no rail/tab/financial data in DOM; `/api/state` state is null; owner/manager unaffected.
  - `E2E-UXC1-3`: computed `.login-card` radius `20px` in light + dark at 1440 and 390; no overflow; zero console/page errors; loopback only.
- **Regression:** `tests/ui-baseline.cjs`, `tests/ui-panel-approval.cjs`, `tests/e2e/01-login-roles.cjs`, `tests/e2e/13-responsive-a11y.cjs`, full backend suite.
- **Acceptance:** G1 web build + server build clean; G2 n/a or targeted API evidence; G3 above passes; G4 regression; G5 graphify/check; G6 synthetic/loopback only; G7 handoff/tracker/push.
- **Stop:** any change would alter label/button/input contract or auth behavior → stop and report.

## UXC2 — Dashboard navigation active state, metric balance and period action layout (G-03, G-04, G-05)

- **Depends:** T00, E01. **Owner gate:** approved mockup-B baseline; fixes G-03/G-04/G-05, no new policy/screen.
- **Files:** `web/src/ManagerDashboard.jsx`, `web/src/style.css`, `tests/e2e-real/31-dashboard-controls.cjs` (new L3-real), `handoffs/UXC2.md`.
- **Steps:**
  1. **Detail nav active state:** on `<nav aria-label="جزئیات داشبورد">` metric buttons, add `aria-pressed={data.metric===metric}` (or a consistent `aria-current`) and an active class; style the active state per `DESIGN-REFERENCE.md` §3.3 tabs pattern (accent text, `--accent-soft` background, gold underline/border) in light/dark. Keep button names and onClick.
  2. **Seven-tile metrics balance:** add a modifier class on the dashboard `.metrics` grid (7 tiles) with deterministic layout so the second row has no empty trailing cell at desktop (e.g. last tile spans two columns); keep all values/labels; 2-col mobile unchanged.
  3. **Period form action:** move «اعمال بازه» out of the orphan grid cell into an aligned action row/full-row cell (`.form-actions` / span helper) keeping name/id/behavior.
- **E2E (L3-real, mandatory G3):** `tests/e2e-real/31-dashboard-controls.cjs`:
  - `E2E-UXC2-1`: owner + manager real session → dashboard → click multiple detail buttons → only clicked button has active state/computed active style; detail region heading/table updates; no API changes.
  - `E2E-UXC2-2`: 7 metric tiles present at 1440 with no empty trailing cell (bounding box/grid check) and 2-col at 390; no overflow.
  - `E2E-UXC2-3`: period form submit aligned (not stranded in a single grid cell) at 1440/1024/768/390; filter behavior unchanged.
- **Regression:** `tests/ui-manager-dashboard.cjs`, `tests/ui-manager-reports.cjs`, `tests/e2e/10-manager-dashboard.cjs`, full backend suite.
- **Acceptance:** as common; G3 above; existing selectors unchanged.
- **Stop:** any change would alter report/dashboard data or API → stop.

## UXC3 — Customer and dossier filter grid alignment (G-07)

- **Depends:** T00, E01. **Owner gate:** approved mockup-B baseline; fixes G-07, no new policy/screen.
- **Files:** `web/src/style.css`, optional class-only hooks in `web/src/Customers.jsx` / `web/src/PartnerDossier.jsx`, `tests/e2e-real/32-customer-filters.cjs` (new L3-real), `tests/GoldSettle.Tests/RealE2EFixture.cs` (only if synthetic customers/dossier rows are needed), `handoffs/UXC3.md`.
- **Steps:**
  1. Replace the fixed 3-column `.cm-filters` grid with a responsive layout that fills 4- and 5-field filter forms evenly (e.g. `repeat(auto-fit, minmax(190px, 1fr))` or count modifiers), equal widths/heights on desktop; 2 columns ≤700; 1 column on narrow phones; keep first-field span behavior only where it improves balance.
  2. Verify Customers list (5 filters), PartnerDossier tabs (4 filters), history/audit filters (4–5 filters) at 1440/1024/768/390 in light/dark; no horizontal overflow.
  3. No label/name/behavior changes.
- **E2E (L3-real, mandatory G3):** `tests/e2e-real/32-customer-filters.cjs`:
  - `E2E-UXC3-1`: real session → customers list → filter controls occupy balanced rows without orphan cells/unequal widths at 1440; dossier tab 4-filter row balanced; 390 no overflow; a real filter query still applies.
- **Regression:** `tests/ui-customers.cjs`, `tests/ui-partner-dossier.cjs`, `tests/e2e/09-customers.cjs`, full backend suite.
- **Acceptance:** as common; G3 above.
- **Stop:** grid change would require changing control names/manifest → stop and report.

## UXC4 — Typography, page container, base elements and reduced motion (G-08, G-09, G-10)

- **Depends:** T00, E01. **Owner gate:** approved mockup-B baseline; fixes G-08/G-09/G-10, no new policy/screen.
- **Files:** `web/src/style.css`, `tests/e2e-real/33-visual-tokens.cjs` (new L3-real), `handoffs/UXC4.md`.
- **Steps:**
  1. `h1 { font-weight: 800 }` and `h2 { font-weight: 800 }` (size/line-height unchanged) per `DESIGN-REFERENCE.md` §3.1.
  2. Align the content container to `DESIGN-REFERENCE.md` §3.3: max-width `1320px`, padding `26px 24px 84px`, mobile `16px 14px 96px` (adapt `main` or add wrapper while keeping `.main-col > main { min-width:0; width:100% }` and all responsive rules).
  3. `.empty { text-align:center; padding:14px 2px; font-size:13px }` per base.css; normalize list defaults per base.css while preserving readability/list semantics in customer app, inbox/review details and dossier (verify visually light+dark, desktop+mobile); add `@media (prefers-reduced-motion: reduce)` disabling transitions/animations/scroll-behavior.
- **E2E (L3-real, mandatory G3):** `tests/e2e-real/33-visual-tokens.cjs`:
  - `E2E-UXC4-1`: computed h1/h2 weight `800` (hero + ManagerDashboard); token colors unchanged.
  - `E2E-UXC4-2`: computed container max-width `1320px` + padding at 1440 and `16px 14px` mobile; overflow sweep across all visible tabs/roles at 1440/1024/768/390 = no overflow.
  - `E2E-UXC4-3`: `.empty` centered; list styles verified on a real list screen; `emulateMedia({reducedMotion:'reduce'})` → rail/drawer transition duration none.
- **Regression:** all `tests/ui-*.cjs` (especially `ui-customers`, `ui-customer-app`, `ui-partner-dossier`), `tests/e2e/12-states-and-errors.cjs`, `tests/e2e/13-responsive-a11y.cjs`, full backend suite.
- **Acceptance:** as common; G3 above; screenshots in temp only.
- **Stop:** container change breaks an existing UI test → do not weaken assertions; stop and report with failing test output.

## UXC5 — Action button variants and Persian label coverage (G-11, G-12)

- **Depends:** T00, E01. **Owner gate:** approved mockup-B baseline; fixes G-11/G-12, no new policy/screen.
- **Files:** `web/src/style.css`, `web/src/main.jsx`, `web/src/Customers.jsx`, `web/src/PartnerDossier.jsx` (class-only), `tests/e2e-real/34-labels-and-actions.cjs` (new L3-real), `handoffs/UXC5.md`.
- **Steps:**
  1. **Button variants:** add `.danger` (danger-soft bg, danger text/border, danger hover) and `.sm` (compact height/padding/font) button rules per base.css/b.css. Apply `className="danger"` to destructive actions (e.g. Groups «لغو اتصال», request «لغو درخواست», order cancellation request/confirm) and `className="sm"` to dense in-table/row action buttons; add optional `className` prop to the `Button` helper. Labels/names/types/onClick unchanged.
  2. **Activity labels:** extend `labels` in `main.jsx` with every server activity kind currently unmapped (enumerate `grep -rhoE 'Log\("[a-z_]+"' server/*.cs` at implementation time — includes `allocation_reserved`, `authorization_denied`, `customer_sender`, `group_discovery`, `group_member`, `group_migrate`, `group_revoke`, `intake_quarantine`, `manual_import`, `media_failure`, `media_retry`, `membership_change`, `owner_bootstrap`, `receipt_analysis`, `recovery_resumed`, `recovery_started`, `release_*`, `sensitive_approval`, `settlement_close`, `summary_follow_up`, `trade`, `trade_review`, `app_*`) with concise Persian labels consistent with existing vocabulary; keep the existing unknown-key fallback. Do not translate/alter server data or invent business meaning.
  3. **Review placeholder:** change ReviewQueue `placeholder="unassigned"` to «بدون مسئول» (keep `name="owner"`).
- **E2E (L3-real, mandatory G3):** `tests/e2e-real/34-labels-and-actions.cjs`:
  - `E2E-UXC5-1`: Groups/Orders/Customers destructive buttons have danger computed colors and row actions compact height; accessible names unchanged.
  - `E2E-UXC5-2`: seeded activity rows with representative previously-unmapped kinds (`customer_sender`, `owner_bootstrap`, `group_link` etc.) render Persian labels (no raw Latin key); review filter placeholder is «بدون مسئول»; light/dark; no console/page errors.
- **Regression:** all `tests/ui-*.cjs`, `tests/e2e/03-inbox.cjs`, `05-orders.cjs`, `06-reviews.cjs`, `08-groups.cjs`, `09-customers.cjs`, `manifest.cjs` control coverage unchanged, full backend suite.
- **Acceptance:** as common; G3 above.
- **Stop:** a required label change would rename an accessible control/assertion → keep the old label and stop/report.

## Traceability

| Gap | Severity | Card |
|---|---|---|
| G-01 wrong-token silent | Medium | UXC1 |
| G-02 support role misleading state | Medium | UXC1 |
| G-06 login card radius | Low | UXC1 |
| G-03 dashboard detail nav active state | Medium | UXC2 |
| G-04 seven metric tiles orphan cell | Low | UXC2 |
| G-05 period form action layout | Low | UXC2 |
| G-07 customer/dossier filter grid alignment | Medium | UXC3 |
| G-08 h1/h2 weight 800 | Low | UXC4 |
| G-09 page container width/padding | Low | UXC4 |
| G-10 empty/list/reduced-motion normalization | Low | UXC4 |
| G-11 danger/compact button variants | Low | UXC5 |
| G-12 activity labels + review placeholder | Low | UXC5 |
