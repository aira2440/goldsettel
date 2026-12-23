# GoldSettle — Mockup B UI/UX Corrective Plan (2026-12-24; addendum 2026-12-24: UXC1 revised for the owner's login-composition visual-quality concern, G-13)

- **Purpose:** Sonnet-ready corrective cards for the implementation gaps found by `docs/review/2026-12-24-mockup-b-implementation-audit.md` (gaps `G-01`…`G-13`).
- **Addendum (2026-12-24, UXC1 only):** the owner raised the login screen's visual quality as an explicit concern. UXC1 is revised to compare and implement the **full login composition** against the approved Mockup B reference (heading, hierarchy, spacing, branding, form and action layout), adapt demo-only content to meaningful production-safe content without fake role selection or authentication changes, and require **side-by-side desktop/mobile light/dark screenshots + explicit owner visual acceptance** before UXC1 may be marked done. This adds audit gap `G-13`; all other cards, decisions and task statuses are unchanged.
- **Design baseline:** approved Mockup B «دفتر طلا» + navy & gold palette + Vazirmatn + grouped navy rail + dark/mobile (`docs/review/mockup-b/DESIGN-REFERENCE.md`, `docs/review/goldsettle-mockup-B-gold-ledger.html`, `docs/review/mockup-b/reference/*.png`; owner approved 2026-12-22, UX-B6 G10 visual approval 2026-12-23).
- **Scope of corrective cards:** visual/UX/state-presentation fixes in `web/` only. No server/API/DTO/authz/business-logic changes, no new npm dependencies, no label/name/selector renames, no new screens or policy. Real Kimia remains P01 blocked; 18:00 Tehran cutoff unchanged (C-03).
- **Evidence rule:** each card is one Sonnet session and must follow the common conventions of `docs/review/2026-12-23-task-breakdown.md`: E2E-first, real browser→API→PostgreSQL `G3` via `tests/e2e-real/` (no `/api/**` interception), existing `tests/ui-*.cjs` + `tests/e2e/01..13` as supplementary L1, unit tests supporting only, graphify before/after + `--check`, handoff + tracker + commit + push + verified remote SHA.
- **Tracker integration:** cards `UXC1`–`UXC5` are inserted in `docs/review/2026-12-23-task-tracker.json` `order` right after `C10U` (Phase 1 corrective block) with `dependsOn: ["T00","E01"]` (both done) and `status: "ready"`. They do not change any earlier task's order or historical evidence. UXC1 status stays `ready`; its done criterion additionally requires the explicit owner visual acceptance of the side-by-side login gallery (see UXC1 GVIS).

## Common card rules (apply to every UXC card)

- **Read first:** `AGENTS.md`; the audit report and this plan; `docs/review/mockup-b/DESIGN-REFERENCE.md`; `docs/review/2026-12-23-decision-list.md` §2; the selected card in `docs/review/2026-12-23-task-breakdown.md`; `web/src/style.css` + affected JSX.
- **Preserve:** all accessible names/labels/headings/`aria-label`/`role="dialog"` texts/`name=` attributes/class hooks in plan Appendix B; all fetch/post calls; all auth/authz behavior; Persian dates (`PersianDateInput`/`persianDate.js`); RTL; dark mode; mobile drawer.
- **No new controls:** adding copy/classes/styles must not add interactive controls that fail `tests/e2e/manifest.cjs` coverage; if any control is added, update the manifest + a supporting L1 test in the same card.
- **Commands:** `python scripts/code_graph.py` before editing; `cd web && npm run build`; `dotnet build server/GoldSettle.csproj --nologo` (no server change expected; confirm clean); `dotnet test tests/GoldSettle.Tests/GoldSettle.Tests.csproj` with disposable `GOLDSETTLE_TEST_PG`; Playwright L3-real script under `tests/e2e-real/` (`NODE_PATH`, `CHROMIUM_PATH`, `GOLDSETTLE_TEST_PG`); optional `tests/ui-*.cjs` / `tests/e2e/run-all.cjs` L1 check; `python scripts/code_graph.py` + `python scripts/code_graph.py --check` after staging intended files.
- **Fixtures:** synthetic only; extend `tests/GoldSettle.Tests/RealE2EFixture.cs` only for synthetic staff/data needed by the new L3-real script (test-only, never a production backdoor); never commit fixtures/screenshots; no real customer data.
- **Done:** all card gates have executed evidence in the tracker task entry; handoff `handoffs/<ID>.md`; commit `<ID>: <summary>` + push `origin/main` + verify remote SHA and handoff visibility.

---

## UXC1 — Login full composition (owner visual-quality concern), access-state UX and explicit owner visual acceptance (G-01, G-02, G-06, G-13)

- **Depends:** T00 (done), E01 (done). **Owner gate:** approved Mockup B design baseline (2026-12-22; UX-B6 G10 2026-12-23) **plus owner login visual-quality instruction 2026-12-24** (full login composition compared with the approved Mockup B reference: heading, hierarchy, spacing, branding, form and action layout; demo-only content adapted to meaningful production-safe content; no fake role selection; no authentication change; side-by-side desktop/mobile light/dark screenshots; **explicit owner visual acceptance required before done**). No new policy/screen/API/server/auth change.
- **Files:** `web/src/main.jsx`, `web/src/style.css`, `tests/e2e-real/30-login-access-states.cjs` (new L3-real), `tests/GoldSettle.Tests/RealE2EFixture.cs` (only if a synthetic support token is needed for the L3 test), `handoffs/UXC1.md`; temp-only screenshot gallery `%TEMP%/gs-uxc1/side-by-side/` (never committed).
- **Composition reference (approved Mockup B):** `docs/review/mockup-b/reference/01-login-light.png`, `docs/review/goldsettle-mockup-B-gold-ledger.html`, `docs/review/mockup/src/views-core.js` lines 19–32, `docs/review/mockup/src/base.css` lines 192–205, `docs/review/mockup/src/b.css` lines 165–167, `docs/review/mockup-b/DESIGN-REFERENCE.md` §3.3/§7.
- **Full-composition comparison (reference → current → required production-safe adaptation):**

| Element | Approved Mockup B reference | Current implementation (audit) | Required UXC1 state |
|---|---|---|---|
| Backdrop / card | `.login-wrap`: full-viewport centered on `--login-bg` radial navy, padding 24px 16px; `.login-card` width min(100%,480px), `--surface`, border, `--login-shadow`, radius 20px (`b.css` 165), padding 30px 28px, grid gap 14px (`base.css` 193–194) | backdrop/width/padding match; radius uses `var(--r-card)` = 16px (**G-06**) | keep backdrop/width/padding/shadow; `.login-card { border-radius: 20px; }`; grid gap 14px |
| Branding lockup | `.brand-lg`: gold GS logo 42px (radius 11px) + `GoldSettle` 19px + small demo subtitle «پایلوت عملیات تسویه · محیط محلی · کیمیای ماک» (`views-core.js` 24) | GS logo + `GoldSettle` 19px + small «دفتر تسویهٔ طلا» | keep GS logo + `GoldSettle` 19px; production-safe subtitle **«دفتر تسویهٔ طلا · پنل کارکنان»** (no demo/mock/pilot-shim wording) |
| Heading / hierarchy | `<h1>ورود به پنل</h1>` (`views-core.js` 25; `base.css` 195: 22px) as the card's primary heading | **missing** | add `<h1>ورود به پنل</h1>` inside `.login-card`; `.login-card h1 { font-size: 22px; font-weight: 800; line-height: 1.3; margin: 0; }` |
| Intro / lede | `<p class="lede">` demo disclaimer «این یک نمونهٔ کامل و تعاملی از اپلیکیشن است؛ داده‌ها ساختگی‌اند و در همین صفحه می‌مانند.» (`views-core.js` 25; `build.mjs` `.lede { color: var(--muted); margin: 0; max-width: 70ch; }`) | **missing** | add production-safe intro **«این پنل ویژهٔ کارکنان مجاز است. برای ورود، کلید دسترسی اختصاصی خود را وارد کنید.»** with `.lede { color: var(--muted); margin: 0; max-width: 70ch; }` |
| Role selection | `.role-grid` with 4 `.role-card` demo role buttons (owner/operator/accountant/manager) (`views-core.js` 22, 26) | absent (real auth is key-only) | **do NOT add** role cards/picker or any fake role selection; authentication remains key-only |
| Label / helper | label «کلید دسترسی پنل» + small demo hint «در نسخهٔ نمایشی ازپیش پر شده است» (`views-core.js` 27) | label «کلید دسترسی پنل» only | keep label text exactly «کلید دسترسی پنل»; add production-safe hint **«کلید ۶۴ نویسه‌ای اختصاصی شما»** as a separate `<p className="login-hint" id="panel-token-hint">` outside `<label>` with `aria-describedby="panel-token-hint"` on the input (accessible name stays «کلید دسترسی پنل»); no demo wording |
| Input | label-wrapped input with pre-filled demo key `demo-key-000…` (`views-core.js` 27) | empty `type="password"`, `name="token"`, `minLength/maxLength={64}`, `required` | keep `name="token"`, `type="password"`, `autoComplete="off"`, `minLength={64}`, `maxLength={64}`, `required`, `dir="ltr"`, **empty by default (no prefill, no demo key, no demo placeholder)** |
| Action layout | full-width `.btn.primary.wide` «ورود به پنل», min-height 42px, 14px (`base.css` 38) | full-width primary button, visible text «ورود» | keep **visible/accessible name «ورود»** — `tests/e2e/manifest.cjs:50`, `tests/e2e/lib/harness.cjs:165`, `tests/e2e-real/lib/harness.cjs:279`, `tests/ui-baseline.cjs:14`, `tests/e2e/01-login-roles.cjs:58` assert exact `ورود`; renaming is out of scope. Ensure full-width/min-height 42px in light+dark: `.login-card form > button { width: 100%; min-height: 42px; }` (existing primary styling preserved) |
| Footer / secondary actions | `.login-foot` demo links: «ورود به اپ مشتری آزمایشی» + «یا» + «باز کردن شبیه‌ساز تلگرام» (`views-core.js` 29; `base.css` 205) | absent | **do NOT add** demo links, customer-app demo entry or Telegram simulator; add a single non-interactive production-safe note in `.login-foot` (centered muted 12.5px, margin-top 2px): **«دسترسی فقط با کلید اختصاصی پنل امکان‌پذیر است.»** (plain text, no control) |
| Error / non-access states | not in mockup | **G-01** wrong token silent; **G-02** support role bare status line | inline `.error[role="alert"]` «کلید دسترسی پنل معتبر نیست.» inside `.login-card` only after a failed submitted token; support non-access card uses the same `.login-wrap/.login-card` composition (brand lockup + message «نقش پشتیبان به صفحه‌های پنل دسترسی ندارد.» + role label «پشتیبان», no form/data) |

- **Steps:**
  1. **Login full composition (G-13):** implement the Required UXC1 state column in the login render (`web/src/main.jsx` ~lines 220–228) and scoped CSS (`web/src/style.css`): brand lockup → `h1` «ورود به پنل» → intro lede → form (label «کلید دسترسی پنل», hint «کلید ۶۴ نویسه‌ای اختصاصی شما», empty LTR password input, full-width primary button «ورود») → non-interactive `.login-foot` note. Copy is production-safe only: no role picker, no demo links/simulator, no prefilled key, and no login-screen strings «نمایشی»، «ساختگی»، «دمو»، «شبیه‌ساز»، «ماک/کیمیای ماک», `demo`, `mock`. No new interactive controls (manifest control coverage unchanged).
  2. **Wrong-token feedback (G-01):** keep a distinct auth-error state for a rejected submitted token (401/403 from `/api/state`), render `<p className="error" role="alert">کلید دسترسی پنل معتبر نیست.</p>` inside `.login-card`; do not show it on the initial unauthenticated probe before any submit; clear it on the next submit/success. Keep label/name/type/length/button unchanged.
  3. **Non-access role state (G-02):** in the `!state` branch keep the `manager` branch unchanged; for other roles with `state === null` (currently `support`, StaffRole 4) render the same login card composition (brand lockup + heading/lede layout) with message «نقش پشتیبان به صفحه‌های پنل دسترسی ندارد.» and role label «پشتیبان» (`roleNames.support='پشتیبان'`), **no token form**, no data/rail/tabs; never relax server authz.
  4. **Radius (G-06):** `.login-card { border-radius: 20px; }` per `DESIGN-REFERENCE.md` §3.3 (padding stays `30px 28px`); light/dark tokens unchanged.
  5. **Side-by-side screenshots + explicit owner visual acceptance (GVIS):** from the real compiled panel (E01 harness: real Chromium → real compiled panel → real API host → disposable PostgreSQL; no `/api/**` interception) capture the login at **1440×900 and 390×844 in light and dark**, plus wrong-token and support non-access states. Build side-by-side composites reference-vs-implemented for **all four** (desktop light vs `docs/review/mockup-b/reference/01-login-light.png`; desktop dark, mobile light and mobile dark vs the approved Mockup B HTML `docs/review/goldsettle-mockup-B-gold-ledger.html` rendered at 1440/390 with the matching theme — read-only, never modify mockup files) with a local gallery `index.html` in `%TEMP%/gs-uxc1/side-by-side/` (never committed). Submit the gallery to the owner and obtain **explicit owner visual acceptance**; record the verbatim approval quote + date in `handoffs/UXC1.md` and tracker UXC1 `gates.G0.evidence`. **UXC1 is not done without this approval**; if the owner rejects any composition detail, keep UXC1 `in-progress`, adjust, re-capture and re-submit.
- **E2E (L3-real, mandatory G3):** `tests/e2e-real/30-login-access-states.cjs`:
  - `E2E-UXC1-1`: wrong 64-char token → `.error[role=alert]` visible in login card, stays login, no rail/tab/data; then correct owner token → rail shell.
  - `E2E-UXC1-2`: synthetic support token → explicit non-access message card in the same brand composition, no token form, no rail/tab/financial data in DOM; `/api/state` state null; owner/manager unaffected.
  - `E2E-UXC1-3` (composition, light+dark at 1440 and 390): computed `.login-card` radius `20px`, padding `30px 28px`; `h1` «ورود به پنل» visible with 22px/800; brand subtitle «دفتر تسویهٔ طلا · پنل کارکنان»; intro visible; label «کلید دسترسی پنل» + hint «کلید ۶۴ نویسه‌ای اختصاصی شما»; input accessible name «کلید دسترسی پنل», `type=password`, empty value, `dir=ltr`; button accessible name «ورود», full width (>= input width − 1px); footer note visible and non-interactive; **zero** role-picker buttons / demo links / simulator text / prefilled value; visible login text contains no «نمایشی»، «ساختگی»، «دمو»، «شبیه‌ساز»، «کیمیای ماک»، `demo`, `mock`; no horizontal overflow; zero console/page errors; loopback only.
  - `E2E-UXC1-4` (control contract): login exposes exactly the existing two interactive controls (token input + submit «ورود»); manifest/control coverage line unchanged; `tests/e2e/01-login-roles.cjs` and the `tests/e2e-real` harness `getByRole('button',{name:'ورود',exact:true})`/`getByLabel('کلید دسترسی پنل')` still pass.
- **Regression:** `tests/ui-baseline.cjs`, `tests/ui-panel-approval.cjs`, `tests/e2e/01-login-roles.cjs`, `tests/e2e/13-responsive-a11y.cjs`, full backend suite; manifest coverage unchanged; existing login selectors untouched.
- **Acceptance:** G1 web build + server build clean; G2 n/a or targeted API evidence; G3 above passes; **GVIS: side-by-side desktop/mobile light/dark screenshots and explicit owner visual acceptance recorded**; G4 regression; G5 graphify/check; G6 synthetic/loopback only, screenshots temp-only; G7 handoff/tracker/push.
- **Stop:** any change would alter label/button/input/auth behavior (other than the production-safe login copy explicitly listed above) → stop and report; owner visual acceptance not received → keep UXC1 `in-progress` and do not mark done.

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
| G-13 login composition vs approved Mockup B (heading/hierarchy/spacing/branding/form/action; production-safe copy; owner visual acceptance) | Medium | UXC1 (addendum 2026-12-24) |
| G-03 dashboard detail nav active state | Medium | UXC2 |
| G-04 seven metric tiles orphan cell | Low | UXC2 |
| G-05 period form action layout | Low | UXC2 |
| G-07 customer/dossier filter grid alignment | Medium | UXC3 |
| G-08 h1/h2 weight 800 | Low | UXC4 |
| G-09 page container width/padding | Low | UXC4 |
| G-10 empty/list/reduced-motion normalization | Low | UXC4 |
| G-11 danger/compact button variants | Low | UXC5 |
| G-12 activity labels + review placeholder | Low | UXC5 |
