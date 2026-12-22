# GoldSettle — Redesign to Mockup B («دفتر طلا») + Full E2E Plan (Sonnet-ready)

- **Version:** FINAL (reviewed and consolidated) — 2026-12-22
- **Execution state:** planning complete; **implementation has NOT started**; all cards `todo` in `docs/review/mockup-b/progress.json`
- **Baseline SHA:** `0e47604bd8cbf4ca291b212edabd63509cf89b83` (`main`)
- **Planning commit:** `25e23c3a3d05dadead41f926899c2ceb390bd51c` (this planning pack; recorded in `progress.json` → `planningCommit`)
- **Audience:** any capable coding model (designed for Sonnet-class) working in a **fresh session** with no access to any earlier conversation. Follow this file literally; do not widen scope.
- **Repository root:** `D:\Project\goldsettel` (paths below are relative to it)

### Canonical document set (everything a new session needs)

| File | Role |
|---|---|
| `docs/review/2026-12-22-mockup-b-redesign-e2e-sonnet-plan.md` | **This plan** — scope, contracts, cards UX-B1…UX-B6, E2E design, gates, rollback |
| `docs/review/mockup-b/README.md` | Context-restoration guide + progress protocol (read first in a fresh session) |
| `docs/review/mockup-b/DESIGN-REFERENCE.md` | Authoritative design spec: palette, font, rail anatomy, icons, role matrix, ribbon mapping, exclusions |
| `docs/review/mockup-b/tokens.css` | Copy-paste token blocks (extracted verbatim from the approved mockup) |
| `docs/review/mockup-b/reference/*.png` | 16 screenshots of the approved navy/gold mockup (light, dark, collapsed rail, mobile, drawer) |
| `docs/review/mockup-b/progress.json` | Card + gate progress tracker (machine-readable; updated by the implementing model) |
| `docs/review/mockup-b/KICKOFF-PROMPT.md` | Copy-ready prompt for the new implementation session |
| `docs/review/goldsettle-mockup-B-gold-ledger.html` | The live approved mockup (open in Chrome) — reference only, do not edit |
| `docs/review/mockup/src/b.css`, `base.css`, `views-core.js` | Mockup CSS/JS sources (line map in DESIGN-REFERENCE.md §2) — reference only |
| `docs/review/mockup/src/fonts/vazirmatn-var.woff2` | Vazirmatn variable font (SIL OFL, 111,152 bytes) to copy into `web/src/assets/fonts/` |
| `AGENTS.md` | Repository rules (graphify, handoffs, secrets, no force-push) |

---

## 0. Scope — owner-approved decisions and contracts

| # | Item | Decision |
|---|---|---|
| 1 | What changes | **Visual / layout only** in `web/`. No `server/` changes, no API/route/DTO changes, no business-logic changes, no new npm dependencies in `web/package.json`. |
| 2 | Design | Approved Mockup B «دفتر طلا» with the **Royal navy & gold** palette: navy rail/ribbon `#16233a → #0e1728`, navy buttons `#1e3155`, brass gold `#b9903f`, ivory paper `#f4f1ea`, ink `#1e2430`; dark variants in `tokens.css`. Version A «میز عملیات» is not used. |
| 3 | Font | **Vazirmatn variable** bundled with the app (copied to `web/src/assets/fonts/`, referenced from CSS, Vite emits it). Must render offline; no CDN/Google font link. |
| 4 | Navigation | Replace the current `<aside>` menu with the mockup-B **grouped navy rail**: inline SVG icons, gold active marker, badges, desktop collapse, mobile off-canvas drawer. Real tab set stays exactly the 9 existing tabs; **no new `home` tab**. |
| 5 | Settlement-chain ribbon | Included; wired to existing `data.state` counts only (`DESIGN-REFERENCE.md` §5). No new API calls. |
| 6 | Dark mode | Included: tokens + topbar theme toggle. Default follows `prefers-color-scheme`; explicit choice stored in `localStorage` key `gs-theme`; `web/index.html` gets a tiny pre-render bootstrap to avoid flash. |
| 7 | Existing tests | The 19 `tests/ui-*.cjs` are a **contract** and must pass **unmodified**: accessible names, labels, headings, `aria-*`, `name=` attributes, `role="dialog"` names and the class hooks listed in Appendix B must not change. |
| 8 | Independent approval | `panelRequest()` in `web/src/main.jsx` keeps `window.prompt` exactly as-is (`tests/ui-panel-approval.cjs` hooks `page.on('dialog')` and asserts the default command). Only the in-page `.cm-approval` dialog in `Customers.jsx` is restyled. |
| 9 | Mockup-only demo affordances — **do NOT add** | Guided tour, Telegram simulator drawer, role-picker login, demo customer-app landing, «شروع تازه» reset, «خروج» logout, «شبیه‌سازی پیام جدید مشتری», mockup tabs/cards not in the real app. Full list: `DESIGN-REFERENCE.md` §7. |
| 10 | New E2E suite | Two layers: (L1) fixture-driven Playwright E2E without .NET/PostgreSQL that drives every screen/role/state/control; (L2) real compiled panel + disposable PostgreSQL + mock Kimia for smoke. Existing `tests/ui-*.cjs` remain the L3 regression gate. |
| 11 | Out of scope | Persian copy rewriting, server features, S26, P01, review Batches B/C, performance work, committing the untracked mockups unless the owner asks. |
| 12 | Progress & handoff | Every card updates `docs/review/mockup-b/progress.json`, writes `handoffs/<card-id>.md` (template in Appendix E), and commits implementation + handoff + progress together with the card's commit message. |
| 13 | Acceptance semantics | Gate status is one of `pass`, `fail`, `skipped`. **Only `pass` satisfies a card's acceptance gate or final acceptance. A `skipped` gate is recorded but never counts.** If a gate cannot be executed (environment, missing fixture, unavailable approver), the card stays open/`blocked` — it is not `done`. **G10 requires explicit owner visual approval** (owner confirms the redesigned app in light + dark, desktop + mobile; record approver, date and scope in `gates.G10.evidence`). |
| 14 | Coverage tracking | **UI control coverage** (gate **G9**: every rendered interactive control matched in the manifest and exercised by a test) and **business scenario coverage** (gate **G12**: every catalogue scenario BS-01…BS-42 in §3.4 exercised and passing) are tracked and reported **separately** — never merged into one percentage. |

If an instruction conflicts with `AGENTS.md` or the current code, **stop and report** (§8) instead of guessing.

---

## 0.1 Task dependencies and execution order

```
UX-B1 (font + tokens)
  └─▶ UX-B2 (shell: rail / topbar / ribbon / theme)
        └─▶ UX-B3 (component re-skin)
              └─▶ UX-B4 (E2E infrastructure)
                    └─▶ UX-B5 (E2E scenarios 01..13 + 100% manifest)
                          └─▶ UX-B6 (real-panel smoke + full regression gate)
```

| Card | Depends on | Commit message | Handoff | Acceptance gates (`progress.json`) |
|---|---|---|---|---|
| UX-B1 | — | `UX-B1: bundle Vazirmatn font and mockup-B design tokens` | `handoffs/UX-B1.md` | G1, G2 |
| UX-B2 | UX-B1 | `UX-B2: grouped navy rail navigation, topbar and settlement-chain ribbon` | `handoffs/UX-B2.md` | G1, G2, G3-smoke |
| UX-B3 | UX-B2 | `UX-B3: re-skin panels, tables, forms and customer screens with mockup-B tokens` | `handoffs/UX-B3.md` | G1, G11 |
| UX-B4 | UX-B3 | `UX-B4: add fixture-driven E2E harness and control manifest checker` | `handoffs/UX-B4.md` | G4-harness |
| UX-B5 | UX-B4 | `UX-B5: E2E scenario suites for every screen and role` | `handoffs/UX-B5.md` | G4, G9, G12 |
| UX-B6 | UX-B5 | `UX-B6: verify redesign against real panel and full regression gate` | `handoffs/UX-B6.md` | G1, G2, G3, G4, G5, G6, G7, G8, G10, G12 |

Rules: one card = one commit = one handoff. Never start a card whose `dependsOn` is not `done` in `progress.json`. Do not batch two cards into one commit. UX-B4/B5 touch only `tests/e2e/` + `tests/README.md` + handoffs/progress — they must not change `web/`. **A card gate counts only with status `pass`; a `skipped` gate never satisfies acceptance and never allows final acceptance. G10 (explicit owner visual approval) is mandatory for UX-B6 completion.**

---

## 1. What “mockup B” means in the real app (design map)

Full specification: `docs/review/mockup-b/DESIGN-REFERENCE.md`. Summary of how mockup classes map onto the real app (`web/src/style.css` global classes, `web/src/main.jsx` shell):

| Mockup-B concept (`b.css` / `base.css`) | Real app today | Action |
|---|---|---|
| `.rail-shell` / `.rail` / `.rail-head` / `.rail-toggle` / `.rail-nav` / `.rail-group` / `.rail-group-t` / `.rail-link` / `.rail-ico` / `.rail-label` / `.rail-badge` / `.rail-foot` / `.rail-env` / `.rail-scrim` / `.main-col` / `.nav-burger` | `<div className="layout"><aside>…<nav aria-label="ناوبری پنل">…` (`main.jsx` ~line 220, `style.css` line 2) | Add rail CSS (copy from `docs/review/mockup/src/b.css` lines 64–108 + media queries 184–215, adapt). Update the `App` shell JSX. Keep `<nav aria-label="ناوبری پنل">`, each tab button's visible title, and `aria-current={tab===key?'page':undefined}`. |
| `.topbar` / `.topbar-crumb` / `.topbar-tools` / `.role-chip` / `.icon-btn` | `<header className="bar"><strong>{actions[tab]}</strong><span>{telegram status}</span></header>` (`main.jsx` ~line 227) | Restyle `.bar`; add breadcrumb `small` («GoldSettle · نقش») + title; keep the telegram status text visible and unchanged. Add theme toggle `aria-label="تغییر روشنایی"`. |
| `.flow-ribbon` / `.ribbon-inner` / `.ribbon-step` | — (new) | New ribbon under the header; steps are `<button>`s switching `tab`. Names must not collide with nav names asserted with `exact:true`: use «پیام‌های دریافتی»، «درخواست‌های تازه»، «دستورها»، «اسناد ماک»، «تسویهٔ ماک». Mapping in DESIGN-REFERENCE.md §5. |
| `.hero` | `<section className="hero"><h1>مرکز عملیات GoldSettle</h1>…` (`main.jsx` ~line 229) | Keep the existing `.hero`, `<h1>` text, subtitle and the «بارگذاری نمونه آفلاین» button; restyle with B tokens (gold inline-start rule, pill primary button). |
| `.card` / `.card-h` / `.card-b` | `.panel` / `.panel-head` / `.padded` | Restyle; keep class names. |
| `.metric` | `.metrics article` | Restyle; keep selector `.metrics article strong`. |
| `.btn`, `.btn.primary`, `.icon-btn` | element selectors `button`, `.primary` | Token-based element styles; keep `Button` component output `className="primary"`. |
| `.tag`, `.tag.green`, `.tag.amber` | same class names | Restyle with tokens. |
| `.note`, `.hint-error` | `.note`, `.error` | Restyle; keep `role="alert"` / `role="status"` and texts. |
| `.entryform`, `.form-grid`, inputs, `select`, `textarea`, `.check` | same | Restyle; keep `name=` attributes and labels. |
| tables `th`, `td`, `.table` | same | Restyle; keep `.table{overflow:auto}`. |
| `.cm*`, `.cm-approval` dialog | `Customers.jsx` + `style.css` lines 7–9 | Re-skin with tokens; keep `role="tablist"`, `role="tab"`, `aria-selected`, dialog `role="dialog" aria-modal="true" aria-label="تأیید مستقل عملیات"` and button names. |
| `.customer-app` | `CustomerApp.jsx` (`/?customer-app`) | Re-skin with tokens; keep labels and `dir="rtl"`. |
| `.login-wrap` / `.login-card` | `<main className="loading"><form>…` (`main.jsx` ~line 179) | Wrap/restyle as a centered card; keep label «کلید دسترسی پنل», `name="token"`, `type="password"`, `minLength/maxLength={64}`, button «ورود». |
| `.tabs` | `.cm-tabs`, dashboard `<nav aria-label="جزئیات داشبورد">`, dossier tabs | Token-based active state. |

Global rules for every card:

1. **Never rename** an existing visible button label, label text, heading text, `aria-label`, `role="dialog"` name, `name=` form field, or the class hooks in Appendix B. If a mockup style needs different structure, add wrapper elements/classes rather than deleting semantics.
2. Do not change any `fetch`, `post`, `panelRequest` call or URL.
3. Do not touch `server/`, `deploy/`, `tests/GoldSettle.Tests/`, `tests/ui-*.cjs`, or `docs/review/mockup/*` (reference only).
4. Keep `web/index.html` `lang="fa" dir="rtl"`.
5. Before editing: `python scripts/code_graph.py`. After final edit + tests: stage intended files, `python scripts/code_graph.py`, then `python scripts/code_graph.py --check`. Never commit `graphify-out/`, `web/dist/`, temp fixtures or screenshots.
6. Line numbers in this plan are approximate anchors; locate code by the quoted anchors (`if (login) return`, `const actions = {`, `<div className="layout">`, `<header className="bar">`, `<section className="hero">`, `if (!state) {`).

---

## 2. Work breakdown — 6 cards

Each card section is self-contained: goal, dependencies, files, steps, acceptance, commit, handoff.

### Card UX-B1 — Design tokens + Vazirmatn font

- **Depends on:** nothing
- **Goal:** the app renders with Vazirmatn and the B palette (light + dark) with no visible regressions.
- **Files:** `web/src/assets/fonts/vazirmatn-var.woff2` (new, copied), `web/src/style.css`, `web/index.html` (meta + bootstrap script only).

**Steps:**
1. `mkdir -p web/src/assets/fonts` and copy `docs/review/mockup/src/fonts/vazirmatn-var.woff2` → `web/src/assets/fonts/vazirmatn-var.woff2` (must be 111,152 bytes; do not re-download or re-subset).
2. At the **top** of `web/src/style.css` add the `@font-face` line from `docs/review/mockup-b/tokens.css` header, then paste the token blocks from `docs/review/mockup-b/tokens.css` **verbatim** (`:root` light, `@media (prefers-color-scheme: dark) :root:not([data-theme="light"])`, `:root[data-theme="dark"]`). Do not rename tokens.
3. Replace the old `:root` base declaration (palette variables) with `color:var(--ink);background:var(--bg);font:14px/1.7 var(--font-body)` and add temporary **compatibility aliases** so old rules keep working this commit:
   ```css
   :root{ --line:#e2dccf; --muted:#6b7383; --nav:#0e1728; --green:#1e3155; }
   ```
   (old hard-coded hex colours in the existing rules stay until UX-B3).
4. In `web/index.html` add `<meta name="color-scheme" content="light dark">` and, before the module script:
   ```html
   <script>try{var t=localStorage.getItem('gs-theme');if(t)document.documentElement.setAttribute('data-theme',t)}catch(e){}</script>
   ```

**Acceptance (gates G1, G2):**
- `cd web && npm ci && npm run build` → exit 0; `dist/assets/vazirmatn-var-*.woff2` exists and `dist/assets/*.css` references it.
- Serve `web/dist` on loopback (e.g. `npx vite preview --host 127.0.0.1 --port 51990`, or a temporary static server script in `%TEMP%`): in Chrome, `document.fonts.check('14px Vazirmatn') === true`; computed `body` `font-family` starts with `Vazirmatn`.
- With `prefers-color-scheme: dark` the page uses dark tokens; setting `<html data-theme="light">` forces light and `data-theme="dark"` forces dark.
- No console errors; existing screens still readable.

**Commit:** `UX-B1: bundle Vazirmatn font and mockup-B design tokens`
**Handoff:** `handoffs/UX-B1.md` (template Appendix E).

---

### Card UX-B2 — Shell: rail navigation, topbar, ribbon, theme toggle

- **Depends on:** UX-B1
- **Goal:** the panel shell matches mockup B: grouped navy rail with icons/badges, collapse toggle, mobile drawer, sticky topbar with breadcrumb + theme toggle, settlement-chain ribbon; role-based tab visibility unchanged.
- **Files:** `web/src/main.jsx` (`App` shell + small local components), `web/src/style.css` (rail/topbar/ribbon CSS).

**Steps:**
1. In `main.jsx` (top level, before `App`) add:
   - `NAV_GROUPS = [{label:'گردش کار روزانه', items:['inbox','requests','reviews','orders']},{label:'مدیریت و پایش', items:['settlement','groups','customers','dashboard','activity']}]`
   - Icon map with the 9 inline SVG strings from `DESIGN-REFERENCE.md` §4 (keys: inbox, requests, reviews, orders, settlement, groups, customers, dashboard, activity).
   - State in `App`: `[navCollapsed,setNavCollapsed]`, `[navOpen,setNavOpen]`, `[theme,setTheme]` (initialise from `localStorage.getItem('gs-theme')` in a `try/catch`; if unset, leave `data-theme` absent so `prefers-color-scheme` applies).
   - `useEffect`: apply `theme` to `document.documentElement.setAttribute('data-theme', theme)` and persist to `localStorage['gs-theme']` when toggled; `useEffect` keydown: `Escape` → `setNavOpen(false)`.
2. Replace the shell block starting `<div className="layout">` / `<aside>` (~line 220) with the rail structure from `DESIGN-REFERENCE.md` §3.3:
   - `.app.rail-shell` + `rail-collapsed` / `rail-open` classes, `<aside className="rail" id="rail">`, `.rail-head` (brand «GoldSettle» / «دفتر تسویهٔ طلا» + `.rail-toggle` chevron button with `aria-label` «جمع کردن منو»/«باز کردن منو»), `<nav className="rail-nav" aria-label="ناوبری پنل">` with groups (render a group only if it has visible items), each item:
     ```jsx
     <button key={key} type="button" className={'rail-link'+(tab===key?' on':'')} aria-current={tab===key?'page':undefined} title={actions[key]}
       onClick={()=>{setTab(key);setSelected(null);setNavOpen(false);}}>
       <span className="rail-ico">{NAV_ICONS[key]}</span><span className="rail-label">{actions[key]}</span>
       {key==='inbox' ? <i className="rail-badge">{fa.format(queue.length)}</i> : null}
     </button>
     ```
   - `.rail-foot` with «محیط محلی · کیمیای ماک» (moves the old `.aside-note` text), `.rail-scrim` (click → `setNavOpen(false)`).
   - `actions` object and its two `delete` lines stay **unchanged**.
   - `inbox` badge = `queue.length` (existing). No other badge unless it maps to an existing field; otherwise omit.
3. Header (replaces `<header className="bar">…</header>` ~line 227): `.bar.topbar` with `.nav-burger` (`aria-label="باز کردن منو"`, `aria-controls="rail"`, `aria-expanded={navOpen}`), `.topbar-crumb` (`<small>GoldSettle{data.role?' · '+roleNames[data.role]:''}</small><strong>{actions[tab]}</strong>`), `.topbar-tools` with `.role-chip`, the telegram status text (unchanged text: `data.telegram==='offline'?'تلگرام آفلاین':data.telegram`), and the `.icon-btn` theme toggle (`aria-label="تغییر روشنایی"`). `roleNames = {owner:'مالک', operator:'اپراتور', accountant:'حسابدار', manager:'مدیر'}`.
4. Ribbon directly after the header, inside `.main-col`, before `<main>`: `.flow-ribbon` + `.ribbon-inner` + `.ribbon-step` buttons per `DESIGN-REFERENCE.md` §5; hide a step when its target tab is not in `actions`; clicking sets `tab`, clears `selected`, closes drawer.
5. Manager branch (`if (!state) { if (data.role==='manager') return <main dir="rtl">…` ~line 192): wrap in the same rail/topbar shell; keep `<ManagerDashboard>` and `<SettlementDay>` and their props unchanged.
6. Login (`if (login) return <main className="loading">…` ~line 179) and the `!data` loading `<main>`: wrap/restyle with `.login-wrap` / `.login-card`; **do not change** form structure, `name="token"`, label «کلید دسترسی پنل», `type="password"`, `minLength/maxLength={64}`, submit button «ورود».
7. Add rail/topbar/ribbon CSS to `web/src/style.css` from `docs/review/mockup/src/b.css` lines 64–215, including the `@media (max-width: 960px)` (drawer, lines 184–209) and `@media (max-width: 560px)` blocks (lines 210–215). Replace the old `.layout`/`aside`/`.bar` skeleton rules only after `grep -n 'className="layout"\|<aside' web/src/*.jsx` shows nothing left. Keep `.bar span` styling so the telegram status stays visible.

**Acceptance (gates G1, G2, G3-smoke):**
- Owner fixture: rail shows 9 items in 2 groups; clicking each moves `aria-current="page"` and updates the topbar title; only `inbox` has a badge.
- Role fixtures per `DESIGN-REFERENCE.md` §4 (owner 9, operator 6, accountant 3, manager branch) render the expected nav; ribbon hides steps for hidden tabs.
- `.rail-toggle` adds `.rail-collapsed`; `.nav-burger` visible only ≤960px; drawer opens, closes via nav click, scrim click and Escape.
- 1440/1024/768/390 widths: `document.documentElement.scrollWidth <= innerWidth` on inbox/requests/orders/groups/customers/dashboard.
- Theme toggle sets `html[data-theme]`, persists after reload, dark tokens apply.
- Smoke existing UI tests (per `tests/README.md` setup): `ui-receive.cjs`, `ui-panel-approval.cjs`, `ui-manager-dashboard.cjs`, `ui-timing-cases.cjs`, `ui-customers.cjs` pass.
- `web` build passes; no console errors on any tab.

**Commit:** `UX-B2: grouped navy rail navigation, topbar and settlement-chain ribbon`
**Handoff:** `handoffs/UX-B2.md`.

---

### Card UX-B3 — Component re-skin

- **Depends on:** UX-B2
- **Goal:** every screen uses the new tokens; no old palette hex colours remain outside token blocks.
- **Files:** `web/src/style.css` (normal re-skin); JSX edits only to add wrapper classes (no semantic changes).

**Steps:**
1. Replace the old rules in `style.css` (base + `.cm*` + `.cm-approval*` + `.customer-app*`, currently lines 2–9) with token-based rules. Reference values: `docs/review/mockup/src/base.css` (buttons 26–41, forms 42–66, cards 67–84, metrics 85–93, tags 94–103, tables 104–117, notes 118–151, tabs 186–191, login 192–208, role chip 209–211, approval modal 212–235) and `docs/review/mockup/src/b.css` 139–182. Specification summary in `DESIGN-REFERENCE.md` §3.
2. Required specifics:
   - `.cm-approval-backdrop` → `var(--backdrop)`; `.cm-approval` → `var(--surface)`, radius 18px, `var(--modal-shadow)`, padding 24px; keep `role="dialog"`, `aria-modal`, `aria-label`.
   - `.cm-tabs button[aria-selected=true]` / `[role=tab][aria-selected=true]` → accent text, `--accent-soft` bg, gold underline.
   - `.tag`, `.tag.green`, `.tag.amber` → tokens.
   - `.error` → `var(--danger-soft)` bg + `var(--danger)` text; `.note` → `var(--accent-soft)` + inline-start accent bar; keep margins/padding so layout does not jump.
   - Tables: `th` `var(--th-bg)` + `var(--muted)`; `td` border `var(--line)`; hover `var(--row-hover)`; keep `.table{overflow:auto}`.
   - Buttons: pill radius (`var(--r-btn)`), `.primary` → `var(--accent)`/`var(--on-accent)`; `:focus-visible` → `2px solid var(--focus)`.
   - Inputs/selects/textarea: `var(--field)`, `var(--line-strong)` border, `var(--r-input)` radius, focus `var(--focus)`.
   - `.customer-app`: bg `var(--bg)`, `section/article` → `var(--surface)` + `var(--line)` + `var(--r-card)`; keep class hooks.
   - `.hero` → B hero; `.metrics article` → `var(--surface)` + radius 16px (keep `.metrics article strong`).
   - `.panel` / `.panel-head` / `.padded` → card look; keep classes.
   - Login: `.login-wrap` centered + `.login-card` card style.
   - Replace literal colours inside `.cm*` / `.customer-app` / approval rules with tokens so dark mode works.
3. Remove the temporary compatibility aliases from UX-B1 only when nothing references them (`grep -n 'var(--green)\|var(--nav)' web/src/style.css` — if still referenced, replace the references first).

**Acceptance (gates G1, G11):**
- `grep -nE "#[0-9a-fA-F]{3,8}\b" web/src/style.css` → only token blocks and documented decorative values (list them in the handoff).
- `cd web && npm run build` passes; no console errors.
- Visual: screenshots of each tab before/after saved only in `%TEMP%` (not committed); dark mode spot-check on inbox, customers, customer app, approval dialog.
- Existing UI tests still pass (full set run in UX-B6).

**Commit:** `UX-B3: re-skin panels, tables, forms and customer screens with mockup-B tokens`
**Handoff:** `handoffs/UX-B3.md`.

---

### Card UX-B4 — E2E infrastructure (no design changes)

- **Depends on:** UX-B3
- **Goal:** a deterministic Playwright harness under `tests/e2e/` that renders the real built web app against synthetic fixtures and can drive every control; plus a control-crawl/manifest checker that proves coverage.
- **Files (new):**
  ```
  tests/e2e/lib/harness.cjs        static server + Playwright + helpers
  tests/e2e/lib/fixtures.cjs       synthetic API fixtures (lifted from existing ui-*.cjs)
  tests/e2e/lib/controls.cjs       control crawler + manifest matcher
  tests/e2e/manifest.cjs           the control manifest (see §4)
  tests/e2e/01-…13-*.cjs           scenario files (filled in UX-B5; at least one skeleton now)
  tests/e2e/run-all.cjs            runner + summary JSON in %TEMP%
  ```
  Plus a new section «E2E (Mockup B)» in `tests/README.md` (documentation only).

**Steps:**
1. `lib/harness.cjs`:
   - `startStatic(rootDir)` — tiny `node:http` server for `web/dist` (MIME for html/js/css/woff2/svg/png; SPA fallback to `index.html` for non-file paths; refuse paths outside root; bind `127.0.0.1` port 0) → `{url, close}`.
   - `launch()` — `chromium.launch({executablePath: process.env.CHROMIUM_PATH || undefined, headless:true, args:['--no-sandbox']})` (same pattern as `tests/ui-*.cjs`; Playwright resolved via `NODE_PATH`).
   - `panelPage(browser, {role, fixture, width=1440, height=900, locale='fa-IR'})` — context + page; records `pageerror` and console errors; `page.route('**/api/**', router)` driven by the fixture; **any unhandled API request** is fulfilled with `500 'unhandled <method> <url>'` and recorded as a failure (nothing reaches the network). Every panel call must carry `Authorization: Bearer <token>`; the router records `{method, path, body}` for assertions and asserts the header.
   - `login(page, token='a'.repeat(64))` — fill `getByLabel('کلید دسترسی پنل')`, click `getByRole('button',{name:'ورود',exact:true})`.
   - Approval challenge helper: fixtures can answer any POST with `403 {approvalRequired:true, approval:{id:'apr-1', action:'…', command:'/approve synthetic'}}`; the test drives `page.on('dialog')` (as `ui-panel-approval.cjs` does) and the retry header `X-GoldSettle-Approval`.
   - `assertClean(page)` — no pageerrors, no console errors, no unhandled API calls since the last reset.
   - `overflow(page)` — `{sw: document.documentElement.scrollWidth, iw: innerWidth}` (pattern from `docs/review/mockup/check.cjs`).
   - `shot(page, name)` — only when `GOLDSETTLE_E2E_SHOTS` is set (private temp dir).
2. `lib/fixtures.cjs`:
   - `baseState(overrides)` — synthetic `state` object with the fields `main.jsx` reads (`owner`, `groups`, `messages`, `receiveRequests`, `orders`, `entries`, `activity`, `bindings`) using synthetic data (customer codes `'12'`/`'21'`, chat ids `-1201`, synthetic names).
   - Screen fixtures lifted **from the existing tests** (centralize shapes; do not invent DTOs):
     | Fixture | Shape source |
     |---|---|
     | state / inbox baseline | `tests/ui-baseline.cjs`, `tests/ui-receive.cjs` |
     | inbox detail, manual intake, question, account draft, order send/cancel/release | `tests/ui-requests.cjs`, `tests/ui-instructions.cjs`, `tests/ui-panel-approval.cjs` |
     | receive requests, approval, allocation proposal/reserve, splits | `tests/ui-proposals.cjs`, `tests/ui-allocations.cjs`, `tests/ui-payment-split.cjs` |
     | review queue, match, posting, receipt judgments, delivery | `tests/ui-review.cjs`, `tests/ui-payment-match.cjs`, `tests/ui-payment-posting.cjs`, `tests/ui-receipts.cjs` |
     | settlement day + timing cases | `tests/ui-settlement-day.cjs`, `tests/ui-timing-cases.cjs` |
     | customers registry, approval dialog, groups, reps, history, partner dossier | `tests/ui-customers.cjs`, `tests/ui-partner-dossier.cjs` |
     | manager dashboard + policy | `tests/ui-manager-dashboard.cjs` |
     | customer app | `tests/ui-customer-app.cjs` |
     | store / historical amounts | `tests/ui-store.cjs` |
3. `lib/controls.cjs`:
   - `collect(page)` — visible interactive elements (`button, a[href], summary, input, select, textarea, [role=button], [role=tab]`) as `{tag, role, name, id, cls, disabled, box}`; accessible name = `aria-label` || `textContent` trimmed/collapsed || associated label text || `name` attr. Exclude hidden/aria-hidden decorative elements and `.rail-scrim`.
   - `checkManifest(controls, entriesForScreen)` — bidirectional: every collected control must match an entry (exact name or RegExp) or a documented `IGNORES` entry; every entry must match ≥1 collected control; every entry must have a `test` (except `kind:'absent'`). Throws with a diff of unmatched controls / stale entries.
   - `tap(page, control, expect)` — uniform action runner: click/fill/select/submit then wait for the expected effect.
4. `manifest.cjs` — §4 format. Bootstrap by crawling every screen fixture; annotate every entry with `test`; **no entry without `test` may ship**.
5. `run-all.cjs` — spawns each `tests/e2e/NN-*.cjs`; prints `PASS/FAIL <file> (<ms>)`; writes `%TEMP%/gs-e2e-report-<ts>.json` (counts, manifest coverage); exit 1 on any failure. Real-panel file `14-real-panel.cjs` runs only when `GOLDSETTLE_E2E_REAL=1` and `GOLDSETTLE_TEST_PANEL` are set.
6. `tests/README.md` — add the run commands (§5 below).

**Acceptance (gate G4-harness):**
- `node tests/e2e/run-all.cjs` starts the static server on `127.0.0.1`, runs the skeleton scenario (login → inbox renders), prints PASS and the report.
- `controls.cjs` self-check: `collect()` returns > 0 named controls; `checkManifest` throws on an empty manifest and on an unmatched control.
- No non-loopback host is contacted.

**Commit:** `UX-B4: add fixture-driven E2E harness and control manifest checker`
**Handoff:** `handoffs/UX-B4.md`.

---

### Card UX-B5 — E2E scenario suites (every screen, role, state, control)

- **Depends on:** UX-B4
- **Goal:** the 13 scenario files pass and every rendered control is in the manifest with a `test` that performs its action.
- **Files:** `tests/e2e/01-…13-*.cjs`, `tests/e2e/lib/fixtures.cjs` (additions), `tests/e2e/manifest.cjs`.

**Per-file requirement:** standalone (`node tests/e2e/NN-….cjs`), uses only `lib/*`, prints `NAME: n/n passed`, exits non-zero on failure, calls `assertClean(page)` at the end, synthetic data only, tokens only `'a'.repeat(64)` / `'1'.repeat(64)`.

| File | Minimum coverage |
|---|---|
| `01-login-roles.cjs` | Login: empty submit blocked (`required`); wrong-length blocked by `minLength/maxLength`; wrong 64-char key → 401 → login stays; correct key → inbox. Role fixtures: `owner` 9 tabs, `operator` 6, `accountant` 3 (assert the exact set from `main.jsx` `actions` filtering); manager branch (`{role:'manager'}` with no `state`) shows dashboard + settlement only. 401/403 on refresh → back to login. Poll failure → `refreshError` text `وضعیت پنل به‌روز نیست؛ آخرین داده نمایش داده می‌شود.` and recovery. Approval prompt (via `page.on('dialog')`, pattern from `ui-panel-approval.cjs`): dismiss → `POST /api/approvals/{id}/cancel` + error «عملیات لغو شد.», accept with pending 403 → prompt again, final 200 → notice; retry carries `X-GoldSettle-Approval`. |
| `02-shell-navigation.cjs` | For each role fixture and each visible tab: rail click → single `aria-current="page"` moves; topbar title `<strong>` equals tab title; ribbon steps navigate and are hidden for hidden tabs; `.rail-toggle` toggles `.rail-collapsed`; theme toggle light↔dark sets/removes `html[data-theme]`, persists in `localStorage['gs-theme']` across reload. |
| `03-inbox.cjs` | Show-all checkbox; manual intake `<details>` (all fields + submit → `POST /api/intake/manual` body); row `بررسی` opens detail, `بستن` closes; question form; account draft fields/submit; order form fields + save; any other message actions present in fixtures (re-analyze, allow sender, ignore, …) enumerated via `collect`; attachment download (`GET /api/file/{id}` → download event). |
| `04-requests-allocation.cjs` | Receive requests: all statuses (draft/approved/frozen/cancelled) render; approval-gate button flows; approve/reject/freeze/change-account forms with exact POST JSON, notices and errors; allocation proposal details, compute, reserve success and failure reason texts; notification review; source link jumps to inbox detail. |
| `05-orders.cjs` | Orders table rows + every `InstructionActions` control: send, cancel request, confirm release, cancellation evidence form (`مستند عدم واریز`, verified checkbox), instruction copy (clipboard permission or stub), disabled states (`blocked`, `evidenceChanged`, non-owner); entries table. |
| `06-reviews.cjs` | Review queue load (`/api/review/queue?…`), filter/search controls, row open, receipt reading panels, `select[name=orderId]` + «تطبیق فیش با دستور», posting two mock docs (refs A/B, submit), split review (approve / report non-payment incl. prompt cancel path), «تحویل خلاصه به گروه دریافت‌کننده», attachment download, crop images, empty states. |
| `07-settlement-timing.cjs` | Close-day form (day input, amounts, submit, validation error); load `/api/settlement-day`; timing cases for each role/state combination from `ui-timing-cases.cjs` (`pending/claimed/awaitingEvidence/decided` × owner/manager): claim, request evidence, decide, finalize; expected POST bodies. |
| `08-groups.cjs` | Groups tab: per customer card — `POST /api/link`, `POST /api/binding/revoke`, sender forms (`allow`, `customer-sender`), bindings list, owner-registered tag text; every button. |
| `09-customers.cjs` | Customers (`Customers.jsx`) + partner dossier (`PartnerDossier.jsx`): list load, pagination edges, «ثبت مشتری جدید» wizard steps/fields/validation, «مرحله قبل/بعد»، «ذخیره پروفایل بدون تلگرام»، «ذخیره پروفایل»، «بازگشت به فهرست»; row actions «مشاهده جزئیات»، «ویرایش»، «اتصال گروه تلگرام»، «تغییر وضعیت»; all dossier tabs via `getByRole('tab')`; profile edit + status change (approval prompt); group tab: manual link, link code/copy/countdown, discovery start/copy/confirm/expired, revoke group; reps: register form, approve/revoke; history: date filters, type select, status search, pagination, `<details>` «مشاهده سابقه», «خواندن مجدد سابقه منبع» modal + «بستن»; balance tab; approval dialog: `role="dialog" aria-modal="true" aria-label="تأیید مستقل عملیات"`, «کپی فرمان تأیید», «تأیید کردم؛ ادامه عملیات» (resumes with `X-GoldSettle-Approval`), «انصراف»; source-record modal; partner dossier tabs (`تراکنش‌ها`, `مغایرت‌ها`, `بایگانی رسید`, …), drill-down buttons, linked history. |
| `10-manager-dashboard.cjs` | Dashboard load `/api/dashboard?…`, period form «اعمال بازه», metric cards, «جزئیات داشبورد» nav buttons + drill-down table, empty text «موردی در بازه پیدا نشد.», policy text/voice area, «پیش‌نمایش فرمان» (`policies/text-preview`), confirm/send (`policies/confirm` incl. approval), voice transcript (`policies/voice-transcript`), audio replay if transcript present. |
| `11-customer-app.cjs` | `/?customer-app`: «کلید اپ آزمایشی» login invalid → error, valid → home; «خروج»; «تعهدات من»; order detail; «کپی دستور»; `textarea[aria-label="متن دستور"]`; receipt upload `<input type=file>` with synthetic PNG buffer + «ثبت فیش‌ها»; exceptions list + action select + note + «ثبت برای بررسی»; balance date + «مشاهده مانده»; request form every field (incl. `split`, min/max/count), validation errors, submit, success. |
| `12-states-and-errors.cjs` | Every empty-state text; API 400/403/500 → `.error` shown, no crash; `busy` disabled states (delayed fulfill); duplicate-submit protection; refresh poll updates; `refreshError` then recovery; long RTL/LTR `bdi` values no overflow; sections rendered only for allowed roles stay hidden. |
| `13-responsive-a11y.cjs` | Every role fixture × visible tab at 1440/1024/768/390: no page-level horizontal overflow (`.table` may scroll); ≤960 `.nav-burger` visible, rail hidden until opened, drawer closes on nav click/scrim/Escape; desktop collapse at 1280 no overflow; keyboard-only Tab reaches rail buttons and Enter activates; `:focus-visible` outline present; every `collect()` control has a non-empty accessible name (except documented ignored); `html[dir="rtl"]`. |

**Fixture rule:** route handlers record every request `{method, path, body}`; assertions compare recorded calls, not only DOM. Every manifest `test` reference must point to an assertion that performs the action.

**Acceptance (gates G4, G9, G12):**
- `node tests/e2e/run-all.cjs` → all 13 files PASS; report shows **two separate lines**: `ui-control coverage: C/C (100%)` (G9, with any `IGNORES` listed) and `business-scenario coverage: S/42 (100%)` (G12, every catalogue scenario BS-01…BS-42 from §3.4 exercised and passing).
- Each file runnable alone.
- `tests/ui-*.cjs` still unmodified and passing (UX-B6).
- Update `progress.json` → `coverage.uiControls` and `coverage.businessScenarios` separately (never merged).

**Commit:** `UX-B5: E2E scenario suites for every screen and role`
**Handoff:** `handoffs/UX-B5.md`.

---

### Card UX-B6 — Real-panel smoke + full regression gate + final verification

- **Depends on:** UX-B5
- **Goal:** prove the redesigned UI against the real compiled server path and the untouched suites.
- **Files:** `tests/e2e/14-real-panel.cjs` (new; only when `GOLDSETTLE_E2E_REAL=1` and `GOLDSETTLE_TEST_PANEL` set), `tests/e2e/run-all.cjs` (hook), `tests/README.md`, handoffs.

**Steps:**
1. `14-real-panel.cjs`: no route interception; goto `GOLDSETTLE_TEST_PANEL` (disposable compiled server per `tests/README.md` with its synthetic fixture); login with fixture token; no console/page errors; visit every tab visible to the fixture role; open one inbox row; assert rail + ribbon rendered and `document.fonts.check('14px Vazirmatn')`; final `assertClean`.
2. Run and record real outputs (§5): web build; `run-all.cjs`; all 19 existing `tests/ui-*.cjs` against their documented fixtures (list any that need compiled panel / PostgreSQL; nothing skipped silently — record reason); `dotnet build server/GoldSettle.csproj --nologo`; `dotnet test tests/GoldSettle.Tests/GoldSettle.Tests.csproj` (no new failures vs baseline). Note: with no `GOLDSETTLE_TEST_PG` some PostgreSQL tests are skipped; record counts honestly.
3. **Owner visual demo and explicit approval** (gate G10): show the redesigned app to the owner in light + dark, desktop + mobile; obtain the owner's explicit approval. Record in `progress.json` → `gates.G10` = `pass` with evidence (approver, date, scope reviewed). If the owner has not explicitly approved, G10 is not `pass` (and cannot be `skipped` into acceptance) — UX-B6 stays open/`blocked`.
4. Handoff `handoffs/UX-B6.md`: files, commands, outputs, screenshot paths (temp only), rollback notes, limitations (copy not rewritten; mockup-only features excluded).
5. Graphify: stage only intended files, `python scripts/code_graph.py`, `python scripts/code_graph.py --check`; record fingerprint.

**Acceptance (gates G1, G2, G3, G4, G5, G6, G7, G8, G10, G12):** all gates `pass` with real output recorded; G10 = explicit owner visual approval; no gate `skipped`; no committed fixtures/screenshots/dist.

**Commit:** `UX-B6: verify redesign against real panel and full regression gate`
**Handoff:** `handoffs/UX-B6.md`.

---

## 3. Part B — E2E test plan in detail

### 3.1 Layers

| Layer | Needs | Proves | Files |
|---|---|---|---|
| **L1 fixture E2E** | Node + Playwright + Chromium + built `web/dist` | Every tab, role, state, button, input, dialog, drawer, theme, width; exact API calls; error paths | `tests/e2e/01…13-*.cjs`, `run-all.cjs` |
| **L2 real-panel E2E** | .NET 10 + disposable PostgreSQL + mock Kimia + compiled server + `web/dist` in wwwroot | Redesigned UI works against the real API; no console errors | `tests/e2e/14-real-panel.cjs` + existing `tests/ui-*.cjs` |
| **L3 regression** | existing fixtures | Nothing broke | 19 `tests/ui-*.cjs` (unchanged) |

L1 never contacts Telegram/Kimia/PostgreSQL. L2 only disposable loopback. All tokens synthetic.

### 3.2 “Every button, every scenario, everything that can touch” — guarantee

1. **Static inventory (baseline):** ~92 `<button`/`<Button` occurrences across `web/src` (main.jsx 52, Customers 14, CustomerApp 9, ManagerDashboard 9, PartnerDossier 8) plus inputs/selects/textareas, `<details>` summaries and tabs.
2. **Dynamic crawl:** `lib/controls.cjs collect(page)` enumerates rendered controls per screen fixture (role × tab × sub-state). Controls hidden in `<details>` are reached by fixtures that open each `<details>`.
3. **Bidirectional manifest:** `manifest.cjs` lists every expected control per screen with `{screen, name, kind, test}`. `checkManifest` fails when the DOM has an unlisted control, when a listed entry is not rendered, or when an entry lacks a `test`.
4. **Action, not presence:** every `test` performs the control's action and asserts an observable outcome: recorded API `{method, path, body}`, visible DOM change (text/state/disabled/aria), navigation, or an intentionally disabled/blocked state.
5. **Two separate coverage tracks (never merged into one number):**
   - **UI control coverage (gate G9)** — every rendered interactive control (button, input, select, textarea, summary, tab, link) on every screen fixture is listed in `manifest.cjs` with a `test` that exercises it. No control is “covered” merely because a scenario passed.
   - **Business scenario coverage (gate G12)** — every catalogue scenario BS-01…BS-42 in §3.4 has a named assertion that executes the flow (happy path and its documented rejections: 403, missing approval, cancel, replay where the UI exposes it) and passes.
6. **Report:** `run-all.cjs` prints two independent lines — `ui-control coverage: C/C (100%) · screens: S` and `business-scenario coverage: P/42 (100%)` — and writes both numbers separately into `%TEMP%/gs-e2e-report-<ts>.json` and `progress.json` → `coverage.uiControls` / `coverage.businessScenarios`.

### 3.4 Business scenario catalogue (G12 — 42 scenarios)

Every scenario must be exercised by a named test in the listed file; the test name is referenced in the handoff. `run-all.cjs` reports `business-scenario coverage: passed/42`.

| ID | Scenario (expected outcome) | File |
|---|---|---|
| BS-01 | Login rejects short/wrong key; valid fixture token enters the inbox | `01-login-roles.cjs` |
| BS-02 | Role visibility: owner 9 tabs, operator 6, accountant 3, manager branch dashboard+settlement only | `01-login-roles.cjs` |
| BS-03 | Session loss: 401/403 on refresh returns to login | `01-login-roles.cjs` |
| BS-04 | Poll failure shows `refreshError` banner, recovery clears it | `01-login-roles.cjs` |
| BS-05 | Independent approval prompt: cancel → `/cancel` + cancel message; accept → retry with `X-GoldSettle-Approval`; pending 403 re-prompts; final 200 applies + notice | `01-login-roles.cjs` |
| BS-06 | Navigation: every visible tab reachable, single `aria-current="page"`, topbar title updates | `02-shell-navigation.cjs` |
| BS-07 | Ribbon shows real state values, navigates, hides steps for role-hidden tabs | `02-shell-navigation.cjs` |
| BS-08 | Theme toggle light↔dark, persists via `localStorage['gs-theme']` across reload | `02-shell-navigation.cjs` |
| BS-09 | Rail desktop collapse and mobile drawer open/close (nav click, scrim, Escape) | `02-shell-navigation.cjs` |
| BS-10 | Manual intake: details form submits `intake/manual` and the message appears | `03-inbox.cjs` |
| BS-11 | Message review: open detail, close, show-all filter toggles queue | `03-inbox.cjs` |
| BS-12 | Inbox actions: question to sender submitted; account draft fields submit; attachment download works | `03-inbox.cjs` |
| BS-13 | Inbox order draft: form fields save/submit as coded with expected payload | `03-inbox.cjs` |
| BS-14 | Receive-request lifecycle: approve / reject / freeze / change-account submit expected payloads and update UI | `04-requests-allocation.cjs` |
| BS-15 | Allocation proposal + reserve creates queued orders; failure reason shown | `04-requests-allocation.cjs` |
| BS-16 | Request notifications list renders; source message link opens inbox detail | `04-requests-allocation.cjs` |
| BS-17 | Order dispatch: send queued order; blocked/disabled rules honored | `05-orders.cjs` |
| BS-18 | Order cancellation: cancel request, cancellation evidence + verified checkbox, release path | `05-orders.cjs` |
| BS-19 | Instruction copy places the payment instruction on the clipboard | `05-orders.cjs` |
| BS-20 | Receipt matching: match receipt with selected order | `06-reviews.cjs` |
| BS-21 | Two mock documents posted: both refs verified → posting state verified | `06-reviews.cjs` |
| BS-22 | Summary delivery to receiver group succeeds | `06-reviews.cjs` |
| BS-23 | Split review: approve and report-non-payment flows incl. approval cancel | `06-reviews.cjs` |
| BS-24 | Close day: submit day/amounts; validation error path | `07-settlement-timing.cjs` |
| BS-25 | Timing case workflow: claim → evidence → decide → finalize per role/state | `07-settlement-timing.cjs` |
| BS-26 | Group link created and binding revoked (`link`, `binding/revoke`) | `08-groups.cjs` |
| BS-27 | Sender allow / customer-sender forms and bindings list render | `08-groups.cjs` |
| BS-28 | Customer registry list loads; pagination edges disabled correctly | `09-customers.cjs` |
| BS-29 | Customer create wizard: step validation; save with and without Telegram | `09-customers.cjs` |
| BS-30 | Customer edit and status change (sensitive action via approval prompt) | `09-customers.cjs` |
| BS-31 | Customer group tab: manual link, code countdown/copy, discovery start/confirm/expired, revoke | `09-customers.cjs` |
| BS-32 | Representatives: register, approve access, revoke access | `09-customers.cjs` |
| BS-33 | Customer history: filters, pagination, details, «خواندن مجدد سابقه منبع» modal | `09-customers.cjs` |
| BS-34 | Partner dossier: tabs, drill-down, linked history | `09-customers.cjs` |
| BS-35 | Manager dashboard: period apply, metric drill-down, empty state | `10-manager-dashboard.cjs` |
| BS-36 | Manager policy: preview → confirm → applied (with approval path) | `10-manager-dashboard.cjs` |
| BS-37 | Customer app: login, obligations, order detail, copy instruction | `11-customer-app.cjs` |
| BS-38 | Customer app: receipt upload and exception report submitted | `11-customer-app.cjs` |
| BS-39 | Customer app: balance query and receive request with validation + submit | `11-customer-app.cjs` |
| BS-40 | Error/empty/busy states: API 400/403/500 → `.error`, delayed fulfill disables submit, empty states, poll update | `12-states-and-errors.cjs` |
| BS-41 | Responsive + accessibility: no page overflow at 1440/1024/768/390, keyboard nav/focus, accessible names, RTL | `13-responsive-a11y.cjs` |
| BS-42 | Real-panel smoke: redesigned panel works against the compiled server fixture with no console errors | `14-real-panel.cjs` |

### 3.3 Commands

```sh
# Build the web bundle
cd web && npm ci && npm run build && cd ..

# L1 — fixture E2E (no .NET, no PostgreSQL)
NODE_PATH="<folder containing playwright>" \
CHROMIUM_PATH="<path to chrome/chromium>" \
node tests/e2e/run-all.cjs

# optional screenshots into a private temp dir
GOLDSETTLE_E2E_SHOTS="%TEMP%/gs-e2e-shots" node tests/e2e/run-all.cjs

# L2 — real panel smoke (see tests/README.md for the disposable fixture setup)
GOLDSETTLE_E2E_REAL=1 GOLDSETTLE_TEST_PANEL=http://127.0.0.1:<port> \
NODE_PATH=… CHROMIUM_PATH=… node tests/e2e/run-all.cjs

# L3 — existing regression (each per tests/README.md)
GOLDSETTLE_TEST_PANEL=http://127.0.0.1:<port> NODE_PATH=… CHROMIUM_PATH=… node tests/ui-baseline.cjs
```

---

## 4. Control manifest format (`tests/e2e/manifest.cjs`)

```js
// One entry per rendered interactive control. `test` = "<file>#<testName>" that performs the action.
module.exports = [
  // screen ids: 'panel:<role>:<tab>' | 'panel:customer-form' | 'login' | 'manager-shell'
  //           | 'customer-app:<section>' | 'dialog:<name>'
  { screen:'login', name:'ورود', kind:'submit', test:'01-login-roles#login-correct-key' },
  { screen:'panel:owner:inbox', name:'بررسی', kind:'button', test:'03-inbox#open-detail' },
  { screen:'panel:owner:inbox', name:/^خروج$|^شروع تازه$/, kind:'absent', note:'mockup-only; must NOT exist' },
];
module.exports.IGNORES = [
  // documented non-interactive exceptions with reason, e.g. { screen:'…', selector:'.rail-scrim', why:'overlay, covered by drawer close test' }
];
```

Rules:
- `name` is the accessible name exactly as `collect()` reports it (whitespace normalized), or a `RegExp`. Names must be unique per screen after filtering; if two controls share a name, document the `.first()` rule in the `test`.
- Screens are enumerated per role fixture: `owner`, `accountant`, `operator`, `manager`.
- `kind:'absent'` entries are the negative contract (mockup-only controls that must not appear; tabs hidden for a role).
- Adding a UI control later fails `checkManifest` until the manifest and a test are updated — intended.

---

## 5. Verification commands and expected results

| Gate | Command | Expected |
|---|---|---|
| G1 | `cd web && npm ci && npm run build` | exit 0; `dist/index.html`, `dist/assets/*.js`, `*.css`, `vazirmatn-var-*.woff2` |
| G2 | Playwright on `web/dist` | `document.fonts.check('14px Vazirmatn') === true`; body font starts with `Vazirmatn`; no console errors |
| G3 | `NODE_PATH=… CHROMIUM_PATH=… GOLDSETTLE_TEST_PANEL=… node tests/ui-<name>.cjs` (all 19, per `tests/README.md`) | PASS, files unmodified (`git diff -- tests/ui-*.cjs` empty) |
| G3-smoke | the 5 shell-relevant ui tests listed in UX-B2 | PASS |
| G4 | `NODE_PATH=… CHROMIUM_PATH=… node tests/e2e/run-all.cjs` | every file PASS; exit 0 |
| G5 | `GOLDSETTLE_E2E_REAL=1 GOLDSETTLE_TEST_PANEL=… node tests/e2e/run-all.cjs` | `14-real-panel.cjs` PASS |
| G6 | `dotnet build server/GoldSettle.csproj --nologo` | 0 warnings, 0 errors (no server change) |
| G7 | `dotnet test tests/GoldSettle.Tests/GoldSettle.Tests.csproj` | no new failures vs baseline |
| G8 | `git add <intended>` → `python scripts/code_graph.py` → `python scripts/code_graph.py --check` | check OK; fingerprint recorded in handoff |
| G9 | `run-all.cjs` report | **UI control coverage** line `ui-control coverage: C/C (100%)` |
| G12 | `run-all.cjs` report | **Business scenario coverage** line `business-scenario coverage: 42/42 (100%)` |
| G10 | Owner visual demo | **explicit owner approval** recorded in `progress.json` → `gates.G10.evidence` (approver, date, light+dark, desktop+mobile) |
| G11 | `grep -nE "#[0-9a-fA-F]{3,8}\b" web/src/style.css` | only token blocks + documented decorative values |

**Gate status rule:** `pass` / `fail` / `skipped`. Only `pass` satisfies a card gate or final acceptance. A `skipped` gate is recorded (with reason) for transparency but **never counts** as acceptance and can never complete a card or the migration. G10 is satisfied only by explicit owner visual approval.

---

## 6. Progress tracking and resume protocol

Canonical tracker: `docs/review/mockup-b/progress.json`. Detailed guide: `docs/review/mockup-b/README.md`.

- **Fresh session start:** read `progress.json`; `current` names the next card; start from the first card in `executionOrder` whose `status != "done"`. Read every existing `handoffs/<card>.md`.
- **Before starting a card:** set `cards[i].status = "in-progress"`, `overallStatus = "in-progress"`, `current = <id>`, `updated = <YYYY-MM-DD>`.
- **While working:** after running a verification command, update the matching gate (`G1…G12`) with `status` (`pass`/`fail`/`skipped`) and one-line `evidence` (command + key output). Never mark `pass` without running it. A `skipped` gate is recorded for transparency only and **never counts** as acceptance.
- **Finishing a card:** `status = "done"`, `commitSha = <sha>`, **every** gate in its `acceptanceGates` is `pass` (a `skipped` gate does **not** count; keep the card `blocked` instead), handoff file exists. Advance `current`. If all cards are done with every gate `pass` (including G10 explicit owner approval): `overallStatus = "done"`, `current = null`.
- **Coverage (separate, updated during UX-B5/UX-B6):** `coverage.uiControls` (G9) records `manifestTotal`, `matched`, `exercised`, `percent`; `coverage.businessScenarios` (G12) records `planned` (42), `passed`, `percent`, and a per-file pass list. Update them independently; never combine them into one number.
- **Blocked:** `status = "blocked"`, add `{"card":"UX-Bx","question":"…","since":"YYYY-MM-DD"}` to `blockers`, write the exact next step in the handoff, stop. Resume the same card when answered.
- The tracker lives in the same commit as the card's implementation, handoff and docs.
- Never reorder cards; never start UX-B4/B5 before UX-B3 is `done`; never edit a `done` card's code without reopening it in the tracker.

---

## 7. Commit / rollback plan

- One commit per card (`UX-B1` … `UX-B6`), containing implementation, `handoffs/<id>.md`, `docs/review/mockup-b/progress.json`, and any doc update. Card commit messages in §0.1.
- Do not push/merge unless the owner asks (respect branch protections and review workflow). Never force-push. If push is unavailable, state where changes remain.
- **Rollback of a card:** `git revert <commit-sha>` (each card is one self-contained commit). No database, server or schema changes exist to roll back.
- **Rollback specifics:**
  - UX-B1: revert removes the font, tokens, aliases and `index.html` bootstrap — the app returns to the old stylesheet exactly (UX-B1 does not change JSX).
  - UX-B2: revert restores the old `<aside>`/`.bar` shell (UX-B2 is the only card changing the shell JSX).
  - UX-B3: revert restores the old component CSS (depends on UX-B1 tokens remaining; if reverting past UX-B1, revert UX-B3 → UX-B2 → UX-B1 in reverse order).
  - UX-B4/B5/B6: revert removes only `tests/e2e/*`, `tests/README.md` section and handoffs — `web/` untouched.
- Partial rollback of the visual changes only: `git revert UX-B3 UX-B2` leaves the font/tokens from UX-B1 in place (recommended if only the shell causes a problem).
- Before starting UX-B1 the owner may create a safety branch/tag at baseline `0e47604` (e.g. `git tag ux-baseline-0e47604`), purely local. The plan does not require it.
- Manual rollback of uncommitted work: `git checkout -- web/` (never run while uncommitted changes are still needed — they are lost).

---

## 8. Stop-and-report conditions

1. An existing `tests/ui-*.cjs` fails because a preserved accessible name/label/text is missing → fix the markup; if the fix would require changing a test or weakening a check, **stop** and report.
2. A fixture DTO shape differs from what the existing ui tests expect → stop and quote the mismatch.
3. A mockup-B element has no real data field (badge/ribbon count) → omit it and list it in the handoff; do not add API calls.
4. Vazirmatn does not load in the built bundle (`document.fonts.check` false) → stop and report build output.
5. Playwright/Chromium not resolvable → report exact env commands tried; do not stub the browser.
6. `code_graph.py --check` fails → keep the card open, record the blocker, retry.
7. Any request to touch `server/`, `deploy/`, existing tests, or to commit fixtures/screenshots → refuse and stop.
8. A card's acceptance cannot be met within the session → stop at a clean commit boundary (or leave a documented WIP handoff with `status:"blocked"`), never leave uncommitted partial edits without a blocker note.

---

## 9. Running the plan with a new model session

- Kickoff prompt (copy-ready): `docs/review/mockup-b/KICKOFF-PROMPT.md`.
- Give the new session: this plan, `docs/review/mockup-b/*`, `AGENTS.md`, and the files of the first card. Point to the mockup sources as paths; do not paste the 300 KB mockup HTML.
- Optional: split UX-B5 into one scenario file per session/turn (e.g. `03-inbox.cjs`, then `04-…`), each ending with that file's output and an updated manifest count; the tracker stays on UX-B5 `in-progress` until all 13 files pass.
- The new session may run all cards in order or be resumed several times; the tracker and handoffs carry state between sessions.

---

## 10. Definition of done (whole migration)

- [ ] `web/` renders mockup B: Vazirmatn (bundled), navy/gold palette light + dark, grouped rail with icons/badges/collapse, mobile drawer, topbar breadcrumb + theme toggle, settlement-chain ribbon.
- [ ] All 19 `tests/ui-*.cjs` pass **unmodified** (`git diff -- tests/ui-*.cjs` empty).
- [ ] `tests/e2e/run-all.cjs` passes, with **separate** reports: **UI control coverage (G9) = 100 %** (every button/input/select/textarea/summary/tab in every screen fixture matched and exercised by a `test`) and **business scenario coverage (G12) = 42/42 (100 %)** (every catalogue scenario BS-01…BS-42).
- [ ] `14-real-panel.cjs` passes (G5; if the real-panel fixture is unavailable the card stays `blocked` — a skip is not acceptance).
- [ ] `web` build passes; server build/tests unchanged.
- [ ] `handoffs/UX-B1.md` … `handoffs/UX-B6.md` present with commands + real output; graphify fingerprint recorded; `code_graph.py --check` OK.
- [ ] No mockup-only demo affordances added; no copy rewrite; no server/API change.
- [ ] **G10 explicit owner visual approval** obtained (light + dark, desktop + mobile) and recorded in `progress.json` → `gates.G10.evidence`; no gate in UX-B6 is `skipped` (skipped gates never count toward final acceptance).
- [ ] `docs/review/mockup-b/progress.json` shows all cards `done`, every gate `pass`, `coverage.uiControls.percent: 100`, `coverage.businessScenarios.percent: 100`, `overallStatus: "done"`, `current: null`.

---

## Appendix A — Rail / role / ribbon mapping for the real app

Group set and icon paths: `DESIGN-REFERENCE.md` §4. Role visibility (from `main.jsx` `actions` filtering, do not change):

| Role | Visible tabs |
|---|---|
| `owner` / no role | dashboard, inbox, requests, reviews, settlement, orders, groups, customers, activity |
| `operator` | dashboard, inbox, requests, reviews, settlement, orders |
| `accountant` | dashboard, inbox, orders |
| `manager` (no `state`) | manager branch: `<ManagerDashboard>` + `<SettlementDay>`, no tab rail |

| Tab key | Title (must stay) | Group | Icon | Badge | Ribbon step |
|---|---|---|---|---|---|
| `inbox` | صف پیام‌ها | گردش کار روزانه | inbox | `queue.length` | «پیام‌های دریافتی» → `state.messages.filter(x=>['received','review','late','extra'].includes(x.status)).length` |
| `requests` | درخواست‌های حساب | گردش کار روزانه | requests | — | «درخواست‌های تازه» → `(state.receiveRequests??[]).length` |
| `reviews` | صف بررسی فیش | گردش کار روزانه | reviews | — | «اسناد ماک» → `state.entries.length` |
| `orders` | دستورهای پرداخت | گردش کار روزانه | orders | — (optional only from existing fields) | «دستورها» → `state.orders.length` |
| `settlement` | بستن روز و موارد زمانی | مدیریت و پایش | settlement | — | — |
| `groups` | اتصال گروه‌ها | مدیریت و پایش | groups | — | — |
| `customers` | مدیریت مشتریان | مدیریت و پایش | customers | — | — |
| `dashboard` | داشبورد تسویه | مدیریت و پایش | dashboard | — | — |
| `activity` | سابقه ارسال و دریافت | مدیریت و پایش | activity | — | «تسویهٔ ماک» → text `displayIrrInToman(paid)` (tab: dashboard) |

A ribbon step is hidden when its target tab is not in `actions`. Step button names must not equal any nav title asserted with `exact: true`.

## Appendix B — Class preservation map

| Keep (tests/contract) | New mockup-B helpers (additive) |
|---|---|
| `.layout` (may be replaced by `.rail-shell`), `aside nav`, `aria-current="page"`, `.bar`, `.content`, `main`, `.hero`, `.metrics article strong`, `.panel`, `.panel-head`, `.padded`, `.tag`, `.tag.green`, `.tag.amber`, `.note`, `.error`, `.entryform`, `.form-grid`, `.table`, `.two`, `.cards`, `.detail`, `.check`, `.cm`, `.cm-tabs`, `.cm-actions`, `.cm-approval-backdrop`, `.cm-approval`, `.customer-app`, `.loading`, all `name=` attributes and labels | `.app`, `.rail-shell`, `.rail-collapsed`, `.rail-open`, `.rail`, `.rail-head`, `.rail-toggle`, `.rail-nav`, `.rail-group`, `.rail-group-t`, `.rail-link`, `.rail-ico`, `.rail-label`, `.rail-badge`, `.rail-foot`, `.rail-env`, `.rail-scrim`, `.main-col`, `.topbar`, `.topbar-crumb`, `.topbar-tools`, `.role-chip`, `.nav-burger`, `.flow-ribbon`, `.ribbon-inner`, `.ribbon-step`, `.icon-btn`, `.login-wrap`, `.login-card`, `.brand-t` |

## Appendix C — Existing UI tests (must pass unmodified)

`tests/ui-allocations.cjs`, `ui-baseline.cjs`, `ui-customer-app.cjs`, `ui-customers.cjs`, `ui-instructions.cjs`, `ui-manager-dashboard.cjs`, `ui-panel-approval.cjs`, `ui-partner-dossier.cjs`, `ui-payment-match.cjs`, `ui-payment-posting.cjs`, `ui-payment-split.cjs`, `ui-proposals.cjs`, `ui-receipts.cjs`, `ui-receive.cjs`, `ui-requests.cjs`, `ui-review.cjs`, `ui-settlement-day.cjs`, `ui-store.cjs`, `ui-timing-cases.cjs` (19 files).

Fixture/setup requirements per file are in `tests/README.md` (some need a compiled panel, some a PostgreSQL fixture, some only a static `web/dist` server with route interception). Selector contract facts used by them: `getByLabel('کلید دسترسی پنل')`, `getByRole('button',{name:'ورود',exact:true})`, exact nav names (`صف بررسی فیش`, `دستورهای پرداخت`, `بستن روز و موارد زمانی`, `مدیریت مشتریان`), `role="dialog"` name `تأیید مستقل عملیات`, `.metrics article strong`, `.cm-tabs`, `select[name=status]`, `input[name=amountToman]`, `getByRole('tab', …)`.

## Appendix D — Design reference pack

`docs/review/mockup-b/DESIGN-REFERENCE.md`, `tokens.css`, `README.md`, `progress.json`, `KICKOFF-PROMPT.md`, and `reference/01…16-*.png`. All are reference/state files; only `progress.json` is edited during implementation (plus new `handoffs/UX-B*.md`).

## Appendix E — Handoff template (`handoffs/UX-Bn.md`)

```markdown
# UX-Bn — <card title>

- Date: YYYY-MM-DD
- Starting SHA: <sha>
- Commit: <sha> — `<commit message>`
- Status: done | blocked

## Completed work
- <bullets: what changed, file by file>

## Files changed
- web/src/... / tests/e2e/...

## Verification (real output)
- `<command>` → <result line(s)>

## Gates
- Gx: pass|fail|skipped — <evidence one-liner>   (only pass satisfies acceptance; skipped never counts)

## Blockers / open questions
- none | <specific question>

## Exact next step (for the next session)
- <next card id and first action>

## Rollback
- `git revert <sha>` — <what it restores>

## Paths
- <plan / design reference / progress paths>
```
