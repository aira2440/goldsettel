# UX-B2 — Shell: rail navigation, topbar, ribbon, theme toggle

- Date: 2026-12-22
- Starting SHA: cfd48db (UX-B1 recorded)
- Commit: 429ef2c5e65f4eea5cd36fae27f7e2f51fc97445 — `UX-B2: grouped navy rail navigation, topbar and settlement-chain ribbon`
- Status: done

## Completed work
- `web/src/main.jsx`:
  - Added top-level `roleNames`, `NAV_GROUPS` (`گردش کار روزانه`: inbox/requests/reviews/orders; `مدیریت و پایش`: settlement/groups/customers/dashboard/activity) and `NAV_ICONS` (the 9 exact inline SVG paths from DESIGN-REFERENCE.md §4) plus `navIcon`.
  - `App` state: `navCollapsed`, `navOpen`, `theme` (initial from `localStorage['gs-theme']`, try/catch), effects to apply/remove `html[data-theme]`, persist theme on toggle, and close the drawer on `Escape`; `toggleLabel` «جمع کردن منو»/«باز کردن منو».
  - Replaced the `<div className="layout"><aside>…` shell with `.app.rail-shell` (+ `rail-collapsed` / `rail-open`), `<aside className="rail" id="rail">`, `.rail-head` (gold logo, «GoldSettle» / «دفتر تسویهٔ طلا», `.rail-toggle`), `<nav className="rail-nav" aria-label="ناوبری پنل">` with groups rendered only when they have visible items, `.rail-link` buttons keeping the exact tab titles, `aria-current="page"`, `title`, icon, label and the `inbox` `.rail-badge` = `queue.length` (aria-hidden), `.rail-foot` «محیط محلی · کیمیای ماک», `.rail-scrim`.
  - Topbar `.bar.topbar`: `.nav-burger` (`aria-label="باز کردن منو"`, `aria-controls="rail"`, `aria-expanded`), `.topbar-crumb` (`GoldSettle · نقش` + current tab title), `.topbar-tools` (`.role-chip`, unchanged telegram status text, `.icon-btn` theme toggle `aria-label="تغییر روشنایی"`).
  - Settlement-chain ribbon `.flow-ribbon`/`.ribbon-inner`/`.ribbon-step`: «پیام‌های دریافتی» (`inbox`, count of received/review/late/extra), «درخواست‌های تازه» (`requests`, receiveRequests length), «دستورها» (`orders`, orders length), «اسناد ماک» (`reviews`, entries length), «تسویهٔ ماک» (`dashboard`, `displayIrrInToman(paid)`); hidden when target tab is not in `actions`; clicking sets tab, clears `selected`, closes drawer. No new fetches.
  - `actions` object and its two `delete` filters unchanged; role visibility unchanged.
  - Login and `!data` loading screens wrapped in `.login-wrap` / `.login-card` with `.brand-lg`; form label/name/type/minLength/maxLength/button unchanged.
  - Manager branch (`role==='manager'`, no `state`) wrapped in `.app.shell-plain` + `.main-col` + `.topbar` (crumb «داشبورد تسویه», role chip «مدیر», theme toggle) without a tab rail; `<ManagerDashboard>` and `<SettlementDay>` props unchanged; `error`/`notice` preserved.
  - No mockup-only affordances added (no tour, simulator, role picker, reset, logout).
- `web/src/style.css`: removed the old `.layout`/`aside`/`.brand`/`.logo`/`.aside-note`/`.bar` skeleton rules and old responsive overrides; appended the mockup-B shell CSS adapted from `docs/review/mockup/src/b.css` lines 64–215 (rail, collapsed rail, topbar, ribbon, icon-btn, nav-burger, role-chip, login-wrap/login-card, brand-lg) plus `.shell-plain`, `.main-col > main { min-width: 0; width: 100% }` and `.app.rail-shell`-qualified `@media (max-width: 960px)` grid override. `.content` class kept alongside `.main-col`; `.bar` kept alongside `.topbar`.

## Files changed
- `web/src/main.jsx`
- `web/src/style.css`

## Verification (real output)
- `cd web && npm run build` → exit 0 (`dist/assets/index-*.js`, `dist/assets/index-*.css`, `vazirmatn-var-*.woff2`); `grep -n 'className="layout"\|<aside' web/src/*.jsx` → only `<aside className="rail" id="rail">` remains.
- Playwright shell check (temporary script outside repo, synthetic fixture state copied from the disposable S22 host, static server of `web/dist` on 127.0.0.1:51990):
  - `owner shell: 9 links / 2 groups / badge / navigation / ribbon / theme / collapse PASS`
  - `operator shell: 6 links PASS`
  - `accountant shell: 3 links, 3 ribbon steps PASS`
  - `manager branch: dashboard + no tab rail PASS`
  - `mobile drawer: open/nav/scrim/Escape PASS`
  - `no horizontal overflow at 1440/1024/768/390 on all 9 tabs; no console errors PASS`
  - `UX-B2 shell verification: ALL PASS`
- G2 re-check on current `web/dist`: `LIGHT {"fontCheck":true,"bodyFont":"Vazirmatn, IRANSansX, IRANSans, \"Segoe UI\", Tahoma, sans-serif","bg":"rgb(244, 241, 234)","loaded":["Vazirmatn:loaded"]}`; dark/forced tokens unchanged; only expected mocked 401 console message on the unauthenticated login screen.
- Smoke existing UI tests (unmodified; `git diff -- tests/ui-*.cjs` empty), run with Playwright from a temp folder outside the repo and system Chrome:
  - `GOLDSETTLE_TEST_PANEL=http://127.0.0.1:51990 node tests/ui-receive.cjs` → `S02 UI: old/missing fields, idle, stalled, stale refresh and recovery: 6/6 passed` (static `web/dist`).
  - `GOLDSETTLE_TEST_PANEL=http://127.0.0.1:51990 node tests/ui-timing-cases.cjs` → `{"nextDay":true,"assigned":true,"evidenceRequested":true,"managerDecision":true,"finalReference":"000013","pageErrors":0}` (static `web/dist` + intercepted API).
  - `GOLDSETTLE_TEST_PANEL=http://127.0.0.1:51961 node tests/ui-panel-approval.cjs` → `Panel approval cancel and exact retry passed` (fresh disposable host, README S01 synthetic store + staff owner fixture).
  - `GOLDSETTLE_TEST_PANEL=http://127.0.0.1:51961 node tests/ui-customers.cjs` → `CM desktop/mobile real API: PASS, exact string transport; mocked approval retry/cancel exact bytes: PASS; synthetic evidence only` (fresh disposable host; note the test mutates the store, so each run needs a fresh store).
  - `GOLDSETTLE_TEST_PANEL=http://127.0.0.1:51959 node tests/ui-manager-dashboard.cjs` → `S22 browser: RTL, period filter, completion and drill-down, voice fallback, preview, offline private approval denial, owner read-only.` (disposable host seeded from the `S22DashboardCountsCashOnceSeparatesDelaysAndScopesDrillDown` fixture).
- Disposable fixtures were created outside the repo (temp dir) by running the existing `S22DashboardCountsCashOnceSeparatesDelaysAndScopesDrillDown` with `GOLDSETTLE_S22_UI_FIXTURE` and by writing the tests/README S01 synthetic store. No fixture is committed.
- Graphify: rebuilt after edits → 2006 nodes / 8959 edges; `python scripts/code_graph.py --check` OK (100 files, source SHA256 `2951fcd6ef2b4c56811c05b53bbdf82a8387ba0fb67f957e45390d2178de3475`).

## Gates
- G1: pass — `cd web && npm run build` exit 0; dist assets emitted with font.
- G2: pass — Playwright on `web/dist`: `document.fonts.check('14px Vazirmatn') === true`, body font starts with Vazirmatn, light/dark tokens apply.
- G3-smoke: pass — ui-receive, ui-timing-cases, ui-panel-approval, ui-customers, ui-manager-dashboard all pass unmodified against disposable static/host fixtures.

## Blockers / open questions
- none
- Implementation notes for later cards: the mobile grid override must stay `.app.rail-shell`-qualified (`.app.rail-shell` has higher specificity than `.rail-shell`); `.main-col > main` needs `min-width: 0; width: 100%` to prevent page-level overflow at 390px; reload clears the in-memory token (app returns to login) so theme persistence checks re-login after reload.

## Exact next step (for the next session)
- UX-B3: re-skin the remaining component rules in `web/src/style.css` (base, `.cm*`, `.cm-approval*`, `.customer-app*`) with the mockup-B tokens, remove the temporary compatibility aliases, and satisfy G11 (`grep -nE "#[0-9a-fA-F]{3,8}\b" web/src/style.css` only token blocks + documented decorative values).

## Rollback
- `git revert <UX-B2 commit sha>` — restores the previous `<aside>`/`.bar` shell JSX and CSS (UX-B1 font/tokens stay in place).

## Paths
- Plan: `docs/review/2026-12-22-mockup-b-redesign-e2e-sonnet-plan.md`
- Design reference: `docs/review/mockup-b/DESIGN-REFERENCE.md`
- Tracker: `docs/review/mockup-b/progress.json`
