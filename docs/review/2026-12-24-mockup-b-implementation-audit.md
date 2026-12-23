# GoldSettle — Mockup B UI/UX Implementation Audit (2026-12-24; addendum 2026-12-24: owner login visual-quality concern → G-13)

- **Session type:** planning and validation only. No application code, test, fixture, or running user process was modified or stopped. All audit panels/fixtures/screenshots are disposable temp artifacts outside the repository.
- **Addendum (2026-12-24):** the owner raised the **login screen's visual quality** as an explicit concern and directed UXC1 to compare the full login composition with the approved Mockup B reference (heading, hierarchy, spacing, branding, form and action layout), adapt demo-only content to meaningful production-safe content without fake role selection or authentication changes, include side-by-side desktop/mobile light/dark screenshots, and require explicit owner visual acceptance. This audit addendum records that missing full composition as gap **G-13** (Medium → UXC1); the rest of the audit, all other cards and all decisions are unchanged.
- **Repository baseline:** branch `main`, SHA `fb115f72e20277bef82f49e2acc70465b9b1fe98` (`origin/main` verified at session start), schema 16 (D01A).
- **Approved design baseline:** `docs/review/goldsettle-mockup-B-gold-ledger.html`, `docs/review/mockup-b/DESIGN-REFERENCE.md`, `docs/review/mockup-b/tokens.css`, `docs/review/mockup-b/reference/*.png` (16 reference shots), `docs/review/2026-12-22-mockup-b-redesign-e2e-sonnet-plan.md`, `docs/review/goldsettle-mockup-B-gold-ledger.html`.
- **Companion corrective plan:** `docs/review/2026-12-24-mockup-b-ui-corrective-plan.md` (cards `UXC1`–`UXC5`, integrated into the authoritative tracker).
- **Authoritative planning companions updated:** replan rev 3.3, task breakdown rev 3.3, decision-list rev 3.3, tracker, kickoff prompt rev 3.3, traceability register, `OWNER-DECISIONS.md` §E.

## 1. Method and evidence

1. **Fresh built application of current `main`** — `cd web && npm run build` (Vite 7.3.8; `dist/index.html`, `assets/index-DZweUSRo…` bundle, `vazirmatn-var-BeciDpKm.woff2` 111.15 kB) and `dotnet publish server/GoldSettle.csproj -c Release -o %TEMP%/gs-audit/panel-app`; published `web/dist` copied into `wwwroot`.
2. **Isolated real panels (loopback, disposable, synthetic data only):**
   - `S22` rich state (`tests/GoldSettle.Tests/ManagerDashboardTests.cs` fixture writer, refreshed from current code) — port `51959`, staff owner `101`, operator `102`, manager `104`, limited manager `106`, support `107` (synthetic `a/b/d/e/f` ×64 tokens).
   - `S22-acct` config copy adding synthetic accountant `103` (role 2) — port `51962`.
   - `S21` partner/customer dossier fixture — port `51958`.
   - `S20` customer app fixture — port `51957`, synthetic app tokens for Kimia codes `12` / `21`.
   - `S01` message fixture (README store) — port `51963`.
   - **No `/api/**` interception**; real Bearer authentication and authorization used; panels run with Telegram offline (real Kimia remains mock; no network outside loopback).
3. **Browser/viewport/theme matrix (Playwright + system Chrome):**
   - Roles: owner (9 tabs), operator (6 tabs), accountant (3 tabs), manager (plain manager shell: ManagerDashboard + SettlementDay), support role, customer app (`/?customer-app`).
   - Themes: light and dark (`prefers-color-scheme` and `localStorage['gs-theme']`/`data-theme` toggle).
   - Layouts: desktop `1440×900`; collapsed rail `1280×900`; `1024×768`; `768×900`; mobile `390×844` including the off-canvas drawer.
   - Screens covered: login, all tabs, inbox detail, manual-intake fold, all 10 customer detail tabs (including the partner dossier tabs), manager dashboard/metric detail, customer app login/home/detail, empty states (S22 requests/reviews/inbox), wrong-token login state, drawer, collapsed rail, dark variants.
   - **106 screenshots** in `%TEMP%/gs-audit/shots/` and **16 side-by-side composites** (approved reference vs implemented) in `%TEMP%/gs-audit/side-by-side/` with local gallery `index.html`. Temp only — never committed.
4. **Automated computed-style/label/overflow checks** (same real panels): font load/`font-family`, `h1`/`h2` weights, main container width/padding, token-driven shell dimensions, rail collapse, theme toggle, customer-app tokens/RTL, horizontal overflow across every visible tab at `1440/1024/768/390`, and a Latin-enum scan of visible text.
5. **Source verification** against `web/src/main.jsx`, `Customers.jsx`, `PartnerDossier.jsx`, `ManagerDashboard.jsx`, `CustomerApp.jsx`, `style.css`, and the design reference/plan.

**Evidence labels:** this audit is visual/UI-contract evidence (real browser against real compiled panel/API with synthetic JSON fixtures; L3-real classification applies to the final automated acceptance for the corrective cards via the E01 `tests/e2e-real/` harness + disposable PostgreSQL). Unit tests are not acceptance evidence.

## 2. Overall result

- **Design baseline implemented:** Vazirmatn is bundled and loaded (`document.fonts.check('14px Vazirmatn') === true`); tokens are verbatim from `tokens.css`; light/dark tokens apply; the grouped navy rail, collapse, mobile drawer + scrim, topbar crumb/role chip/theme toggle, five-step settlement ribbon with real data only, login card, hero, panels/metrics/tables/forms/tags/notes/approval dialog/customer app are implemented with the approved navy & gold palette and RTL layout.
- **Real auth/authorization preserved:** no bypass found; role tab sets match `DESIGN-REFERENCE.md` §4 (owner 9, operator 6, accountant 3, manager shell); support token receives `state: null` and no data.
- **No horizontal page overflow** at `1440/1024/768/390` on any visible tab for owner/operator/accountant; customer app has no overflow at `1440` or `390`; drawer opens/closes with scrim/Escape/nav click.
- **Zero console/page errors** in the capture runs.
- **Genuine gaps found: 13** (0 critical, 0 high, 5 medium, 8 low; G-13 added by the 2026-12-24 owner login-composition addendum). They are implementation/UX consistency gaps against the approved design baseline, grouped into five Sonnet-ready cards `UXC1`–`UXC5` (see corrective plan). No new policy, screen, API, or server change is required. UXC1 additionally requires explicit owner visual acceptance of the side-by-side login gallery before done.

## 3. Screen-by-screen audit

Status: **pass** = implemented per approved design; **pass-with-gap** = implemented with listed gap; **approved-deviation** = intentionally different per approved plan/design reference; **demo-only** = mockup affordance excluded by `DESIGN-REFERENCE.md` §7.

| Screen / state | Roles & views verified | Result | Notes / gaps |
|---|---|---|---|
| Login | all entry; light+dark, 1440+390 | pass-with-gap | Token-only form (role picker, demo links, simulator link are demo-only); brand, label, button, backdrop match. **G-01** wrong token is silent; **G-06** card radius 16px vs 20px; **G-13** full composition incomplete vs approved Mockup B (no `h1` «ورود به پنل», no intro/lede, no helper/footer slot; demo-only content not yet adapted to production-safe copy) — owner login visual-quality concern. |
| Shell: rail / groups / badges / active marker / foot | owner, operator, accountant; desktop/collapsed/mobile/drawer; light+dark | pass | 2 groups, 9/6/3 items, icons match §4 paths; single `aria-current="page"`; inbox-only badge (approved); collapse 80px hides labels; drawer 292px/show labels/scrim; foot text «محیط محلی · کیمیای ماک»; optional sub-line omitted (approved). |
| Topbar: crumb, role chip, telegram status, theme toggle | all roles incl. manager shell; mobile hides crumb small/role-chip ≤560 | pass | Crumb text matches; telegram status text preserved; toggle sets `data-theme` and `gs-theme`; dark tokens apply. |
| Settlement chain ribbon | owner/operator/accountant/manager views | pass | 5 steps from existing `state` only: پیام‌های دریافتی، درخواست‌های تازه، دستورها، اسناد ماک، تسویهٔ ماک; hidden steps for hidden tabs; no fetch added; click navigates. |
| Hero + top metrics | all tabs; owner/operator/accountant | pass-with-gap | Existing hero kept with gold inline-start rule, pill primary button; 4 hero metrics match. **G-08** h1 weight 700 (spec 800); **G-09** main container 1400px/padding vs `.page` 1320px/26-24-84. |
| Inbox (`صف پیام‌ها`) | owner/operator; empty (S22) and populated (S01); detail + manual-intake fold | pass-with-gap | Table, status tags, detail two-column panel, message close button, empty state, manual intake form match the baseline; no overflow. **G-10** `.empty` alignment/base list defaults; fold styling not in approved mapping (approved deviation). |
| Requests (`درخواست‌های حساب`) | owner/operator; empty state; S20-style forms in source | pass-with-gap | Empty state and request form structure preserved; panel/card tokens match. **G-09** container padding. |
| Reviews (`صف بررسی فیش`) | owner/operator; empty state/filter form | pass-with-gap | Filter panel, table empty text, labels present. **G-12** raw English placeholder `unassigned` on «شناسهٔ مسئول یا بدون مسئول»; **G-11** compact/danger button variants missing. |
| Orders (`دستورهای پرداخت`) | owner/operator; populated S22 table; statuses/actions | pass-with-gap | Table, status tags, cancellation folds and labels render; production values are mapped (the sampled Latin `verified` comes only from the synthetic S22 fixture's cancellation `NoticeStatus` seed, not a production value — see §5). **G-11** destructive buttons neutral/no compact actions. |
| Settlement (`بستن روز و موارد زمانی`) | owner/operator; S22 populated timing case | pass-with-gap | Close-day form, Persian date inputs, timing table (wide table scrolls inside `.table`), case fold and extra ledger match. **G-09** container padding; **G-11** action density. |
| Groups (`اتصال گروه‌ها`) | owner; S22 two group cards + forms | pass-with-gap | Connection cards, role/sender forms, revoke and link code structure preserved; tokens/radius match. **G-11** «لغو اتصال» not danger-styled; form layout is existing functional structure (approved deviation). |
| Customers (`مدیریت مشتریان`) | owner; S21 list + create/detail; light+dark | pass-with-gap | List table, row actions, filters, create/edit steps, profile grid, status form and approval-dialog markup match. **G-07** 5 filters in fixed 3-column grid leave an orphan cell and uneven widths; **G-04/G-05** dashboard tiles/action (below); **G-11** row action density/danger. |
| Customer detail tabs (10) incl. partner dossier | owner; S21 tenant 12; light+dark | pass-with-gap | Tabs active state (`aria-selected`, accent-soft/gold underline) works; profile, groups, reps, balances, history, audit, trades, receipts, discrepancies, delivery tabs render; Persian dates; exports buttons. **G-07** `.cm-filters` 4-field dossier/history filters wrap 3+1; **G-10** empty/list defaults. |
| Manager dashboard + manager shell | manager (and owner/accountant dashboard tab); light+dark+390 | pass-with-gap | Plain manager shell (no rail) matches DESIGN-REFERENCE §4 role matrix (approved deviation vs plan wording); 7 metric tiles, period form, detail table, manager daily report match. **G-03** detail nav buttons have no selected/active state; **G-04** 7 tiles in a 4-column grid leave one empty cell; **G-05** «اعمال بازه» sits alone in one grid column; **G-08** h2 weight 700. |
| Activity (`سابقه ارسال و دریافت`) | owner; S22 populated, S22 empty | pass-with-gap | Table, Tehran timestamps, RTL columns, empty state match. **G-12** unmapped server activity kinds render raw Latin (`customer_sender`, `owner_bootstrap`, …). |
| Approval dialog (`.cm-approval`) | source/CSS verified; existing L1 `ui-customers` contract | pass (limitation) | Markup/CSS match DESIGN-REFERENCE §3.3 (backdrop, radius 18, padding 24, modal shadow, LTR code, pill buttons, `role=dialog` label). Live challenge could not be opened in the JSON panel because sensitive customer approval requires Telegram configured (offline by design) — no product gap; verify with L3-real during future UI cards where the journey is exercised. |
| Customer app (`/?customer-app`) | customer app; desktop/mobile, light+dark | pass-with-gap | `dir="rtl"`, `--bg`/`--surface` sections radius 16/padding 1rem, 6-field summary, Persian dates, forms and labels preserved; no overflow; dark tokens apply. **G-10** list bullets/default indentation and empty alignment; **G-12** labels of payment statuses are U01's existing scope (not a new gap here). |
| Empty/loading/error states | S22/S01 empty; wrong-token; manager loading | pass-with-gap | `.note`/`.error` roles preserved; empty texts present; loading texts present. **G-01** wrong-token has no error feedback; **G-02** support role shows a misleading bare reader-status line. |
| Rail collapsed (1280) | owner | pass | 80px icon column, brand/marks hidden, badge becomes dot, toggle label «باز کردن منو», active tile gold. |
| Mobile (390) + drawer | owner/operator/accountant/manager/customer app | pass | Burger appears ≤960; drawer full labels/scrim; metrics 2-col; ribbon scrolls; topbar hides small/role chip ≤560; no horizontal overflow. |

## 4. Component audit

| Component (DESIGN-REFERENCE §3/§6) | Result | Evidence / gap |
|---|---|---|
| Typography: Vazirmatn, body 14/1.7, h1 clamp, h2 17/1.45, h3/h4 | pass-with-gap | Font loaded and body family starts with `Vazirmatn`; **G-08** h1 computed 700 (expected 800) and h2 outside `.panel-head` 700 (expected 800). |
| Tokens light/dark (verbatim) | pass | `style.css` lines 1–64 match `tokens.css` verbatim; dark via media + `data-theme`; theme toggle persists; no-flash bootstrap in `web/index.html` (verified in code). |
| Rail / topbar / ribbon / login shell classes | pass | All classes exist per §8 anchors; `aria-current` one; drawer/scrim/Escape; ribbon steps/names; no overflow. |
| Cards `.panel/.panel-head/.padded` | pass | Padding/border/radius/shadow match; `panel-head` headings 800. |
| Hero `.hero` | pass | Gold 4px inline-start rule, `--hero-bg`, pill primary; static existing hero per plan (approved deviation). |
| Metrics `.metrics article` | pass-with-gap | `strong` tabular numerals, 2-col ≤850; **G-04** 7 dashboard tiles leave an empty 4th cell on desktop. |
| Buttons: pill, primary, `.sm`, `.danger`, `.icon-btn` | pass-with-gap | Pill radius 999, navy primary, 32px icon-button; **G-11** no `.sm`/`.danger` variants implemented/applied. |
| Forms/inputs/select/textarea/focus | pass | Field bg/border/radius/min-height 36, focus ring gold, labels 12.5 muted, `.entryform`/`.form-grid`; **G-05** period submit button placement; **G-07** filter grid columns. |
| Tags/chips | pass | `.tag`, `.tag.green`, `.tag.amber` use tokens, radius 6px, 11.5px. |
| Notes/errors | pass | `.note` accent-soft + 3px inline-start accent bar; `.error` danger-soft/danger; `role=alert/status` preserved; exact telegram-health texts preserved. |
| Tables | pass | `th` `--th-bg`/muted, `td` `--line`, hover `--row-hover`, `.table` overflow auto; **G-11** row action button size. |
| Tabs (`.cm-tabs`, dossier tabs) | pass | `role=tablist/tab`, `aria-selected`, accent-soft + gold underline; active state visible in light/dark. |
| Dashboard detail nav (`nav[aria-label="جزئیات داشبورد"]`) | gap | **G-03** buttons have no active/selected state (`aria-pressed`/class absent; computed style identical before/after click). |
| Approval dialog | pass (code/CSS; live challenge needs Telegram) | Radius 18, padding 24, backdrop, code-bg LTR code, pill buttons; `role=dialog`/aria preserved. |
| Customer app | pass-with-gap | Tokens/RTL/sections/labels preserved; **G-10** base list/empty styling. |
| Empty/loading states | pass-with-gap | Texts present; **G-10** `.empty` not centered per base.css; **G-02** support state message. |
| RTL/LTR (`bdi`, numeric IDs, codes) | pass | `bdi` used for IDs/commands; `dir=ltr` on command codes and inputs; no bidi leakage observed. |
| Mobile/reduced-motion | pass-with-gap | Responsive/drawer verified; **G-10** `prefers-reduced-motion` rule missing (mockup base.css line 274). |
| Icons (rail SVG paths) | pass | `NAV_ICONS` paths match `DESIGN-REFERENCE.md` §4 exactly. |

## 5. Approved deviations, exclusions and non-gaps

These are **not** implementation gaps:

1. **Mockup-only demo affordances excluded** per `DESIGN-REFERENCE.md` §7 and plan scope #9: guided tour, Telegram simulator drawer, demo role picker/links on login, demo customer-app landing, «شروع تازه»/«خروج» buttons, «شبیه‌سازی پیام جدید مشتری», `home` tab, «مرکز عملیات» beyond the existing hero, «مسیر کامل یک پرداخت», «اقدام‌های امروز». None appear in the real app; the real login is token-only and the customer app is `/?customer-app`. **Owner addendum 2026-12-24:** excluding the demo controls does not mean leaving the composition sparse: the mockup's branded login composition (brand lockup, heading, hierarchy, intro, form/action layout, footer slot) must be preserved and its demo-only content replaced with meaningful production-safe content (gap G-13 → UXC1); the role picker, demo links, simulator, prefilled demo key and demo wording themselves remain excluded.
2. **Existing hero kept on all tabs** (`مرکز عملیات GoldSettle` + subtitle + «بارگذاری نمونه آفلاین» for owner) instead of mockup `.page-head` eyebrow/lede — explicitly required by the approved plan (“Keep the existing `.hero`, `<h1>` text, subtitle and button”); `.page-head`/eyebrow/lede are therefore not required.
3. **Only `inbox` has a rail badge**; mockup shows badges on multiple tabs. `DESIGN-REFERENCE.md` §4 explicitly restricts to the existing inbox count (no new API calls). Ribbon uses the five approved real-data labels, not the mockup's demo labels.
4. **Ribbon step labels differ from mockup** (e.g. «دستورها» vs «دستور پرداخت») — approved mapping in §5 including the no-collision rule with exact-name tests.
5. **Manager branch renders without the side rail** (`shell-plain` + topbar) — per `DESIGN-REFERENCE.md` §4 role matrix (authoritative; plan wording “same rail/topbar shell” is superseded by the approved design reference).
6. **No toast component / no `.fold` styling / no `.btn.ghost`/`.link`/`.wide`/`.warn` classes**: the real app keeps its existing inline `.note`/`.error` notices and native `<details>` folds, and these classes are not in the approved plan's required specifics/mapping. Not gaps; optional future polish only.
7. **Existing function-rich forms/layouts preserved**: customer filters (5), customer detail tabs (10), group connection cards with inline forms, review queue table + detail panel, settlement 11-column table, manager dashboard 7 metrics and report table — these are existing application functionality, not mockup-demo content. Only their alignment/styling gaps are recorded (G-04/G-05/G-07/G-11).
8. **S22 fixture-only `verified` text**: the orders screenshot shows «اعلان لغو · verified» because the synthetic S22 test seed constructs `Cancellation(..., NoticeStatus: "verified")`; the server's production notice statuses are `unneeded|queued|sending|confirmed|failed|unknown`. Not a product defect; optional defensive fallback still desirable, but no card is raised for fixture data.
9. **Persian copy rewriting is out of scope** of the original redesign (plan scope #11). The audit still records two raw-Latin UI leaks (G-12) because they display internal identifiers, not because copy style changed.
10. **Real Kimia integration remains P01 and blocked**; all audit panels run mock/offline; no financial operation or production write was performed. The 18:00 Tehran cutoff is unchanged (C-03 keep current) and preserved in code/UI.

## 6. Gap register (detailed)

Severity: Medium = noticeable UX defect/misleading state; Low = visual/polish/consistency deviation from approved tokens/spec. No Critical/High gaps were found. Each gap maps to one corrective card in `docs/review/2026-12-24-mockup-b-ui-corrective-plan.md`.

### G-01 — Wrong access token gives no error feedback — Medium — `UXC1`
- **Screen / element:** Login card (`ورود`) — token field + submit.
- **Design reference:** `DESIGN-REFERENCE.md` §3.3 (`.error` danger-soft/danger; keep `role="alert"`), §3.4 dark/mobile; approved baseline login (`01-login-light.png`).
- **Actual behavior:** entering a 64-char wrong token and pressing «ورود» clears the form and returns to the empty login form with **zero alerts/errors** (`[role=alert], .error` count = 0; card text unchanged). No hint that the key is invalid.
- **Expected behavior:** an inline `.error` with `role="alert"` inside the login card stating the key is invalid (e.g. «کلید دسترسی پنل معتبر نیست.»), staying on the login screen with no data rendered; error cleared on next successful login.
- **Affected source files:** `web/src/main.jsx` (`refresh()` 401/403 branch, login render at ~line 220-228), `web/src/style.css` (`.error` already exists).
- **Recommended correction:** track `authError` on failed authenticated probe after submit (not on first unauthenticated visit), render `<p className="error" role="alert">` inside `.login-card`; keep label/name/type/length/button unchanged.
- **Visual acceptance:** error visible above/below field inside login card in light+dark at 1440 and 390; card height adjusts without overflow; existing login visuals unchanged on success.
- **Real E2E acceptance:** `E2E-UXC1-1` (L3-real, Playwright against compiled panel + real API + disposable PostgreSQL): wrong token → alert visible + remains login + no rail/tab/data; correct token → rail shell; no console/page errors; loopback only.

### G-02 — Support role lands on a misleading bare status line — Medium — `UXC1`
- **Screen / element:** Post-login state for `role=support` (StaffRole 4) when `/api/state` returns `{role:"support", state:null}`.
- **Design reference:** `DESIGN-REFERENCE.md` §3.3/§4 (login card & role states; role matrix omits support) and existing `.login-card` state pattern; preserve authorization (support must not see data).
- **Actual behavior:** the app renders `<main class="loading"><p role="status">` with the telegram reader label (observed «دریافت تلگرام آفلاین») — full-page centered plain text, no topbar/theme, nothing explains that the support role has no panel access and the text is misleading.
- **Expected behavior:** an explicit non-access state (inside `.login-wrap`/`.login-card` or equivalent approved card) such as «نقش پشتیبان به صفحه‌های پنل دسترسی ندارد.» with role name «پشتیبان»; no data/rail/tabs; navigation/authorization unchanged; manager branch stays unchanged.
- **Affected source files:** `web/src/main.jsx` (`roleNames`, `if (!state)` branch ~line 235-255), `web/src/style.css` (reuse `.login-wrap/.login-card`).
- **Recommended correction:** handle `!state && data.role !== 'manager'` explicitly (support/unknown role) with an access-state card and safe role label; never relax server authorization.
- **Visual acceptance:** clear Persian message card in light/dark, desktop+mobile; no topbar/rail/data table; consistent with login card tokens.
- **Real E2E acceptance:** `E2E-UXC1-2`: synthetic support token (test-only fixture addition in `RealE2EFixture`, never production) → non-access message visible, no financial/customer data in DOM, `/api/state` returns state null; owner/manager sessions unaffected.

### G-03 — Dashboard metric detail buttons have no selected/active state — Medium — `UXC2`
- **Screen / element:** Manager dashboard (`داشبورد تسویه`) — `<nav aria-label="جزئیات داشبورد">` period/detail filter buttons (e.g. «تکمیل جزئی · ۱»).
- **Design reference:** `DESIGN-REFERENCE.md` §3.3 “Tabs (`.cm-tabs`, dashboard `<nav aria-label="جزئیات داشبورد">`, dossier tabs): `[role=tab][aria-selected=true]` accent text, accent-soft bg, gold underline”; plan §1 component map (`dashboard <nav ...> token-based active state`).
- **Actual behavior:** after clicking a detail button, the button has `class=""`, no `aria-selected`/`aria-pressed`/`aria-current`; computed style remains `rgb(255,253,249)` background / `rgb(30,36,48)` text / neutral border — identical to inactive; only the detail section changes (`تکمیل جزئی · ۱`).
- **Expected behavior:** the active metric button is visibly selected (accent text, `--accent-soft` background, gold underline/border) and exposes a machine-readable selected state (`aria-pressed="true"` or `aria-current`), single active at a time; detail heading/table update as today.
- **Affected source files:** `web/src/ManagerDashboard.jsx` (`nav` render ~line 196-199), `web/src/style.css` (add active rule matching tabs pattern).
- **Recommended correction:** add `aria-pressed={data.metric===metric}` + active class/style on the buttons; preserve button names/test selectors.
- **Visual acceptance:** clicked button clearly distinct in light/dark; no layout jump; wrapping on mobile still without overflow.
- **Real E2E acceptance:** `E2E-UXC2-1` (L3-real): owner + manager load dashboard → click metric buttons → only clicked button has `aria-pressed=true` and computed active style differs from inactive → detail region heading/table updates; no API route changes.

### G-04 — Seven dashboard metric tiles leave an orphan empty grid cell — Low — `UXC2`
- **Screen / element:** Manager dashboard metric grid (7 `<article>` tiles: completion count/value, turnover, outstanding, duplicates, surplus, overdue).
- **Design reference:** `DESIGN-REFERENCE.md` §3.3 metrics 4-column grid (`--surface`, radius 16px); balanced layout; reference `10-dashboard-light.png` (4 tiles + cards).
- **Actual behavior:** `.metrics` is `repeat(4, minmax(0,1fr))`; 7 tiles render 4 + 3 on desktop with an empty 4th cell in the second row (visible in `manager-light-desktop-dashboard.png`).
- **Expected behavior:** no empty trailing cell — the 7 tiles fill both rows evenly (e.g. last tile spans the remaining columns) while keeping all seven tiles, values and labels; 2 columns on mobile as today.
- **Affected source files:** `web/src/ManagerDashboard.jsx`, `web/src/style.css`.
- **Recommended correction:** add a modifier class (e.g. `.metrics.metrics-7`) with deterministic last-tile span or balanced columns; verify 1440/1024/768/390.
- **Visual acceptance:** desktop second row has no empty cell; tile widths/heights remain consistent; mobile unchanged.
- **Real E2E acceptance:** `E2E-UXC2-2`: real browser layout check of metric bounding boxes/grid spans at 1440 and 390; all 7 labels/values present; no overflow.

### G-05 — Dashboard period form submit button stranded in one grid column — Low — `UXC2`
- **Screen / element:** Manager dashboard period filter form — «اعمال بازه» submit button.
- **Design reference:** `DESIGN-REFERENCE.md` §3.3 forms; `.form-grid`/`.form-actions` pattern in `base.css` lines 42–66 (actions aligned).
- **Actual behavior:** the form has 3 fields in `.form-grid` (3 columns); the submit button is a 4th grid child so it wraps into row 2, column 1 at ~430px wide under the customer select, leaving two empty cells beside it.
- **Expected behavior:** actions row/button sits cleanly with the filter fields (aligned, natural width or full action row), without an orphaned grid cell; labels/ids/names unchanged.
- **Affected source files:** `web/src/ManagerDashboard.jsx` (~line 161-175), `web/src/style.css` (`.form-actions` or `.form-grid .span-3` helper).
- **Recommended correction:** wrap the submit in a full-row `.form-actions`/span cell or move it beside the date fields per design helper; keep button name «اعمال بازه».
- **Visual acceptance:** button aligned with fields at 1440/1024/768/390; no empty grid cell; no overflow.
- **Real E2E acceptance:** `E2E-UXC2-3`: browser measurement of the form layout and submit button; existing period filter behavior unchanged.

### G-06 — Login card radius differs from approved design — Low — `UXC1`
- **Screen / element:** Login card (`.login-card`).
- **Design reference:** `DESIGN-REFERENCE.md` §3.3 “Login: … radius 20px, padding 30px 28px”; `b.css` line `.login-card { border-radius: 20px; padding: 30px 28px; }`.
- **Actual behavior:** computed `border-radius: 16px` (uses `var(--r-card)`), padding `30px 28px` correct; width 480px correct.
- **Expected behavior:** `border-radius: 20px`.
- **Affected source files:** `web/src/style.css` (`.login-card`).
- **Recommended correction:** set `border-radius: 20px` on `.login-card`.
- **Visual acceptance:** login card corners match reference `01-login-light.png` in light/dark and mobile.
- **Real E2E acceptance:** `E2E-UXC1-3`: computed border-radius 20px on real panel (light/dark, 1440/390); existing login tests pass.

### G-07 — Customer/dossier filter grids misalign for 4–5 fields — Medium — `UXC3`
- **Screen / element:** Customers list filters (5 fields: جستجو، گروه، کد پیگیری، وضعیت، نوع مشتری); PartnerDossier filters (`شناسهٔ کانال`, `وضعیت سابقه`, `از تاریخ`, `تا تاریخ`); history/audit filters (4–5 fields).
- **Design reference:** `DESIGN-REFERENCE.md` §3.3 forms/filters layout & RTL alignment; base.css responsive form grid rules; existing `.cm-filters` is the real-app filter hook (Appendix B).
- **Actual behavior:** `.cm-filters` is a fixed 3-column grid (`minmax(180px,2fr) minmax(110px,1fr) minmax(110px,1fr)`), so 5 fields wrap 3+2 with the second row having mismatched widths (2fr + 1fr) and an orphan empty cell; 4-field dossier filters wrap 3+1 with a lone field on row 2. Visible at 1440 (S21 customers list & dossier tabs).
- **Expected behavior:** filters fill rows evenly without orphan cells (e.g. auto-fit/minmax grid or per-count modifiers); equal field widths and aligned labels; 2 columns at ≤700, 1 column on narrow phones; no overflow at 390.
- **Affected source files:** `web/src/style.css` (`.cm-filters`), class-only hooks in `web/src/Customers.jsx` / `web/src/PartnerDossier.jsx` if a modifier is used.
- **Recommended correction:** replace the fixed 3-column rule with a responsive grid that handles 4–5 fields (e.g. `repeat(auto-fit, minmax(190px, 1fr))` with mobile breakpoints) and verify all customer/dossier/history filter forms.
- **Visual acceptance:** S21 customers list 5 filters balanced on desktop; dossier 4 filters balanced; light/dark; mobile 390 no overflow.
- **Real E2E acceptance:** `E2E-UXC3-1` (L3-real): seeded synthetic customers + dossier records → measure filter grid boxes at 1440 (no orphan cell/unequal widths) and 390 (no overflow); all filter inputs still functional.

### G-08 — Heading weights below spec — Low — `UXC4`
- **Screen / element:** All screens — `h1` (hero title) and `h2` outside `.panel-head` (e.g. ManagerDashboard «داشبورد تسویه»).
- **Design reference:** `DESIGN-REFERENCE.md` §3.1 “Headings: `h1 { font-size: clamp(22px,2.6vw,30px); line-height:1.3; font-weight:800 }`, `h2 17px/1.45 800`”.
- **Actual behavior:** computed `h1` font-weight **700**; manager dashboard `h2` **700** (only `.panel-head h2` is 800).
- **Expected behavior:** `h1` and `h2` font-weight 800 in light/dark.
- **Affected source files:** `web/src/style.css` (lines 70–73).
- **Recommended correction:** add `font-weight:800` to `h1` and `h2` base rules (keeping size/line-height).
- **Visual acceptance:** headings visibly match mockup weight; no reflow/overflow at all viewports; existing text selectors unchanged.
- **Real E2E acceptance:** `E2E-UXC4-1`: computed font-weight 800 on hero `h1` and ManagerDashboard `h2`; existing tests pass.

### G-09 — Page container width/padding differs from approved page spec — Low — `UXC4`
- **Screen / element:** Main content container (`main`) for all role tabs and manager shell.
- **Design reference:** `DESIGN-REFERENCE.md` §3.3 “Page (`.page`, max-width 1320px, padding 26px 24px 84px, mobile 16px 14px 96px)”; `b.css` `.page`.
- **Actual behavior:** computed `main` `max-width: 1400px`, padding `21px 35px 40px` (desktop; `clamp(14px,3vw,35px)` sides); 1320/26-24-84 and mobile 16-14-96 not applied.
- **Expected behavior:** content container max-width 1320px with the approved desktop/mobile padding (or an equivalent wrapper class `.page` applied to the main column), while preserving `min-width:0`, no overflow and existing tests.
- **Affected source files:** `web/src/style.css` (`main`, media queries).
- **Recommended correction:** align container rules to the spec; verify every tab at 1440/1024/768/390 and 19 UI tests.
- **Visual acceptance:** side-by-side at 1440 matches mockup content margins; no horizontal overflow; mobile spacing matches reference `15-mobile-home.png`.
- **Real E2E acceptance:** `E2E-UXC4-2`: computed max-width/padding at 1440 & 390 + overflow sweep across all visible tabs/roles.

### G-10 — Base element normalization gaps (empty alignment, lists, reduced motion) — Low — `UXC4`
- **Screen / element:** Empty-state paragraphs (`.empty`) across tabs; unordered/ordered lists in detail panels and customer app; transitions/animations.
- **Design reference:** `base.css` lines 24–29 (`ul {list-style:none}` reset), `.empty {text-align:center; padding:14px 2px; font-size:13px}` line 125; `@media (prefers-reduced-motion: reduce)` line 274.
- **Actual behavior:** `.empty` is right-aligned with padding 16px 20px; lists keep browser default bullets/indent (visible in customer app obligations, inbox detail, review detail); no reduced-motion rule (rail drawer `transition: transform .22s` still runs under reduced motion).
- **Expected behavior:** centered muted empty text per base.css; intentional list spacing without default bullet sprawl where mockup shows clean lists; `prefers-reduced-motion: reduce` disables transitions/animations; readability and a11y of genuinely list-like content preserved (do not remove bullets where they convey list semantics; use explicit styling).
- **Affected source files:** `web/src/style.css`.
- **Recommended correction:** add `.empty` rule per spec; add a scoped/list style matching base.css and verify list-heavy screens (customer app, inbox detail, review detail, partner dossier); add reduced-motion media query.
- **Visual acceptance:** empty states centered in light/dark; lists readable and properly padded; no overlap/overflow; drawer opens without animation under reduced motion.
- **Real E2E acceptance:** `E2E-UXC4-3`: empty state alignment, list computed styles, and `emulateMedia({reducedMotion:'reduce'})` → rail transition-duration none; existing responsive/a11y suites pass.

### G-11 — Destructive and compact action button variants missing — Low — `UXC5`
- **Screen / element:** Buttons across screens: destructive actions (Groups «لغو اتصال», request «لغو درخواست», order «ثبت درخواست لغو» / «تأیید لغو و آزادسازی», etc.) and dense table/row actions («بررسی», «مشاهده جزئیات», «ویرایش», «فیش ۵۰», pagination, etc.).
- **Design reference:** `DESIGN-REFERENCE.md` §3.3 Buttons: “pill … `.sm` 3px 12px; `.primary` … `.danger` danger-soft/danger”; `base.css` `.btn.sm` (29px/12px) and `.btn.danger`; `b.css` `.btn.sm { padding:3px 12px }`; mockup `08-groups-light.png` uses danger for «لغو اتصال».
- **Actual behavior:** `style.css` defines no `.danger` or `.sm` button rules; all buttons are 36px/14px neutral unless primary; destructive actions look identical to neutral actions; tables are taller/denser than the mockup's compact controls.
- **Expected behavior:** `.danger` variant (danger-soft background, danger text/border, danger hover) applied to destructive actions; `.sm` compact modifier (min-height 29px, 2–3px 10–12px padding, 12px font) applied to in-table/row actions; labels, names, types and behaviors unchanged.
- **Affected source files:** `web/src/style.css`, `web/src/main.jsx` (button `className` prop/plain buttons), `web/src/Customers.jsx`, `web/src/PartnerDossier.jsx` (class-only).
- **Recommended correction:** add CSS variants per base.css/b.css and apply classes only. Do not change accessible names/labels (`tests/ui-*.cjs` and `tests/e2e/manifest.cjs` depend on them).
- **Visual acceptance:** destructive buttons visibly danger-styled light/dark; table rows more compact without clipped text/overlap; focus ring preserved; no overflow.
- **Real E2E acceptance:** `E2E-UXC5-1`: real browser checks computed colors (danger text/bg), compact heights, and unchanged accessible names on Groups/Orders/Customers; existing UI/e2e suites pass.

### G-12 — Unmapped activity kinds and raw English placeholder — Low — `UXC5`
- **Screen / element:** Activity table (`سابقه ارسال و دریافت`) operation/result cells; Review queue filter field «شناسهٔ مسئول یا بدون مسئول».
- **Design reference:** mockup activity screen (`11-activity-light.png`) shows Persian operation/result labels; approved `.tags/tables` copy preserved; DESIGN-REFERENCE §7 excludes only demo chrome, not real data labels.
- **Actual behavior:** server logs kinds not present in the web `labels` map render raw Latin: observed `customer_sender`, `owner_bootstrap` in the S22 activity table; server emits many more (`allocation_reserved`, `authorization_denied`, `group_discovery`, `group_member`, `group_migrate`, `group_revoke`, `intake_quarantine`, `manual_import`, `media_failure`, `media_retry`, `membership_change`, `receipt_analysis`, `recovery_started`, `recovery_resumed`, `release_*`, `sensitive_approval`, `settlement_close`, `summary_follow_up`, `trade`, `trade_review`, `app_*`). Review queue empty input shows English placeholder `unassigned`.
- **Expected behavior:** known activity kinds/outcomes mapped to concise Persian labels consistent with existing vocabulary (e.g. `group_link`↔«اتصال گروه»), safe fallback for unknown values preserved; review placeholder «بدون مسئول»; no server/API change; raw technical outcome strings may remain as historical detail (not translated/invented).
- **Affected source files:** `web/src/main.jsx` (`labels` map ~lines 44–58, ReviewQueue input ~line 1077).
- **Recommended correction:** extend `labels` with the exact `Log("…")` kinds enumerated from `server/*.cs` (verify at implementation time), translate the placeholder; keep `name="owner"` and existing labels.
- **Visual acceptance:** Activity tab shows Persian labels in light/dark/mobile; no raw Latin keys; review filter placeholder Persian; existing tests pass.
- **Real E2E acceptance:** `E2E-UXC5-2` (L3-real): seeded activity rows covering representative unmapped kinds (including `customer_sender`/`owner_bootstrap`) → table shows Persian labels; review filter placeholder is «بدون مسئول»; no console/page errors.

### G-13 — Login composition incomplete vs approved Mockup B (owner login visual-quality concern) — Medium — `UXC1` (addendum 2026-12-24)
- **Owner concern:** explicitly raised on 2026-12-24 — the login screen's visual quality/composition must be compared with the approved Mockup B reference as a whole (heading, hierarchy, spacing, branding, form and action layout); demo-only content must be adapted to meaningful production-safe content without adding fake role selection or changing authentication; side-by-side desktop/mobile light/dark screenshots and explicit owner visual acceptance are required.
- **Screen / element:** Login screen `.login-wrap` / `.login-card` — full composition (brand lockup, heading, intro, form, action, footer).
- **Design reference:** approved Mockup B `docs/review/mockup-b/reference/01-login-light.png`, `docs/review/mockup/src/views-core.js` lines 19–32, `base.css` lines 192–205, `b.css` lines 165–167, `DESIGN-REFERENCE.md` §3.3/§7.
- **Actual behavior (from the audit captures):** token-only card containing only the brand lockup (`GS` + `GoldSettle` + «دفتر تسویهٔ طلا»), label «کلید دسترسی پنل», empty password input and full-width «ورود» button. **Missing:** `h1` «ورود به پنل», intro/lede paragraph, label helper text, footer slot; hierarchy is sparse vs the reference, the small subtitle differs from the reference's descriptive line, and the demo-only role picker/demo links/prefilled key were simply omitted rather than replaced by production-safe content. Radius is 16px (**G-06**); wrong-token feedback is silent (**G-01**).
- **Expected behavior (production-safe adaptation):** brand lockup with GS logo + `GoldSettle` + subtitle «دفتر تسویهٔ طلا · پنل کارکنان»; `h1` «ورود به پنل» (22px/800); intro «این پنل ویژهٔ کارکنان مجاز است. برای ورود، کلید دسترسی اختصاصی خود را وارد کنید.»; label «کلید دسترسی پنل» + separate hint «کلید ۶۴ نویسه‌ای اختصاصی شما» (`aria-describedby`, accessible name unchanged); empty LTR password input (no prefill/demo key); full-width primary button «ورود» (visible/accessible name kept for manifest/harness contract); non-interactive `.login-foot` note «دسترسی فقط با کلید اختصاصی پنل امکان‌پذیر است.»; card radius 20px/padding 30px 28px; **no role picker/role cards, no demo links, no simulator link, no prefilled demo key, no «نمایشی/ساختگی/دمو/شبیه‌ساز/کیمیای ماک/demo/mock» wording on login, no authentication change**. Full element-by-element table is in corrective plan UXC1.
- **Affected source files:** `web/src/main.jsx` (login render ~lines 220–228), `web/src/style.css` (`.login-card`, `.brand-lg`, login heading/lede/form/foot rules), `tests/e2e-real/30-login-access-states.cjs`.
- **Recommended correction:** corrective plan UXC1 steps 1–5 (composition → G-01/G-02 → radius → side-by-side screenshots + explicit owner visual acceptance).
- **Visual acceptance:** side-by-side reference-vs-implemented captures at **desktop 1440×900 and mobile 390×844 in light and dark**, plus wrong-token and support non-access states; gallery in temp (`%TEMP%/gs-uxc1/side-by-side/`, never committed); **explicit owner visual acceptance of the gallery is required before UXC1 is marked done** (verbatim quote + date in `handoffs/UXC1.md` and tracker `G0`). If rejected, keep in-progress, adjust, re-capture, re-submit.
- **Real E2E acceptance:** `E2E-UXC1-3` (L3-real): computed radius/padding/heading/lede/hint/footer/branding copy, input/button accessible names, empty LTR input, full-width button, no role picker/demo links/prefill/demo wording, no overflow, zero console/page errors, loopback only; `E2E-UXC1-4`: exactly the existing two login controls (token input + submit «ورود»), manifest/control coverage unchanged; `E2E-UXC1-1/2` cover wrong-token and support states.

## 7. Audit limitations

- The real-panel JSON fixtures use synthetic data; UI states that require live Telegram approval challenges (in-page `.cm-approval` dialog) could not be opened without a bot token, so the dialog was verified by source/CSS and the existing supplementary `ui-customers.cjs` contract rather than a live L3 capture in this session.
- Screenshots/composites are disposable temp artifacts (`%TEMP%/gs-audit/`), not committed; to reproduce, rebuild `web/dist`, publish the server to a temp folder, generate fresh S22/S21/S20 fixtures with the existing test fixture writers, start isolated loopback panels and run Playwright with `CHROMIUM_PATH`/`NODE_PATH` as documented in `tests/README.md`.
- No load/performance checks were made (C-11 waiver). Real Kimia/Ganjineh integrations are P01/external and not exercised.
- The addendum G-13 was raised by the owner's 2026-12-24 login visual-quality instruction after the audit's original 12-gap pass; the login captures (`%TEMP%/gs-audit/shots/login-{desktop,mobile}-{light,dark}.png`, `login-wrong-token.png`) were reviewed against `01-login-light.png` and `views-core.js` line 19–32. No new screenshot capture or application edit was made in this planning correction; the implementation session (`UXC1`) must capture the required side-by-side gallery from the changed real panel and obtain explicit owner visual acceptance.
