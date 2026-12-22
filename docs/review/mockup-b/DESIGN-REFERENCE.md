# Mockup B («دفتر طلا» — Gold Ledger) — Authoritative Design Reference

- **Applies to:** GoldSettle web panel (`web/`) redesign, plan `docs/review/2026-12-22-mockup-b-redesign-e2e-sonnet-plan.md`
- **Status:** approved by the owner 2026-12-22 (palette changed to Royal navy & gold, font changed to Vazirmatn, menu changed to the grouped side rail)
- **This folder is reference material only. Do not edit anything here during implementation.**

---

## 1. What the owner approved

1. **Version B «دفتر طلا»** is the chosen design (version A «میز عملیات» is not used).
2. **Font:** Vazirmatn (open-licensed, variable woff2), bundled into the app and usable offline — not Tahoma/system fallback, not a CDN.
3. **Menu:** the original mockup-B horizontal top navigation was **rejected** and replaced by the **grouped right-side navy rail** (icons, count badges, gold active marker, desktop collapse, mobile drawer).
4. **Palette:** **Royal navy & gold** (replaces the earlier emerald green):
   - navy rail/ribbon `#16233a → #0e1728`, navy buttons/accents `#1e3155`, brass gold `#b9903f`, ivory paper `#f4f1ea`, ink `#1e2430`
   - dark variants: rail `#121c2e → #0a101b`, accent `#8fb0e0`, gold `#d8b16a`, surfaces `#0f131a / #171c26`
5. **Visual redesign only** for the real app: no server/API/logic changes and no new npm dependencies. Persian copy rewriting is **not** part of this work.
6. **Existing tests are a contract:** the 19 `tests/ui-*.cjs` files must pass **unmodified**.

---

## 2. Reference artifacts (exact paths)

| Artifact | Path | Use |
|---|---|---|
| Live approved mockup (single-file HTML) | `docs/review/goldsettle-mockup-B-gold-ledger.html` | Open in Chrome to inspect the design and interactions |
| Mockup chooser (A/B cards) | `docs/review/goldsettle-mockup-index.html` | Not needed for implementation |
| Token sheet (copy-paste) | `docs/review/mockup-b/tokens.css` | Exact `:root` + dark token blocks for `web/src/style.css` |
| Token & shell CSS source | `docs/review/mockup/src/b.css` | Lines 1–62 tokens; 64–108 rail; 110–121 topbar; 123–131 ribbon; 133–137 page; 139–182 B surfaces; 184–215 responsive/media |
| Component CSS source | `docs/review/mockup/src/base.css` | buttons 26–41, forms 42–66, cards/layout 67–84, metrics 85–93, tags 94–103, tables 104–117, notes/folders 118–151, inbox/reviews 152–166, requests/orders 167–185, tabs 186–191, login 192–208, role chip 209–211, approval modal 212–235, toast 268–273, responsive 274–303 |
| Rail markup, icons, shell code | `docs/review/mockup/src/views-core.js` → `ICON`, `NAV_GROUPS`, `shell()` | Icon SVG paths, group labels, rail markup |
| Font file (SIL OFL) | `docs/review/mockup/src/fonts/vazirmatn-var.woff2` | Copy to `web/src/assets/fonts/vazirmatn-var.woff2` in UX-B1 |
| Mockup browser check | `docs/review/mockup/check.cjs` | Reference patterns for Playwright checks (not to be copied verbatim) |
| Build of the mockup | `docs/review/mockup/build.mjs` | Shows how the font is embedded in the mockup; real app uses Vite instead |
| Screenshots (1440×900 unless noted) | `docs/review/mockup-b/reference/*.png` | Visual target per screen — see §3 |

### Reference screenshot index

| File | Shows |
|---|---|
| `01-login-light.png` | Login card, ivory/dark navy backdrop |
| `02-home-light.png` | Owner shell: rail, topbar, ribbon, hero, metrics, cards |
| `03-inbox-light.png` … `11-activity-light.png` | One per mockup tab (inbox, requests, reviews, orders, settlement, groups, customers, dashboard, activity) |
| `12-home-dark.png`, `13-customers-dark.png` | Dark tokens |
| `14-rail-collapsed.png` | 1280px, desktop rail collapsed to 80px icon-only |
| `15-mobile-home.png` (390×844) | Mobile layout, hamburger top bar |
| `16-mobile-drawer.png` (390×844) | Off-canvas rail drawer open with scrim |

> Screenshots include mockup-only content (tour card closed in these shots except none, simulator button, role chip, logout/reset) — use them for **style/layout**, not as a list of features to add. See §7 for what must NOT be added.

---

## 3. Visual specification

### 3.1 Typography
- `@font-face{font-family:"Vazirmatn";src:url("./assets/fonts/vazirmatn-var.woff2") format("woff2");font-weight:100 900;font-style:normal;font-display:swap}`
- Body: `font:14px/1.7 var(--font-body)` where `--font-body: "Vazirmatn","IRANSansX","IRANSans","Segoe UI",Tahoma,sans-serif`.
- Numbers/amounts use the same Vazirmatn; `tabular-nums` for metrics/badges; Latin identifiers use `--font-mono` (`ui-monospace, "Cascadia Mono", Consolas, monospace`) via `<bdi>` where already used.
- Headings: `h1 { font-size: clamp(22px,2.6vw,30px); line-height:1.3; font-weight:800 }`, `h2 17px/1.45 800`, `h3 15px/1.5`, `h4 13.5px`.

### 3.2 Tokens
- Use **verbatim** the blocks in `docs/review/mockup-b/tokens.css`:
  1. `:root { … }` (light)
  2. `@media (prefers-color-scheme: dark) { :root:not([data-theme="light"]) { … } }`
  3. `:root[data-theme="dark"] { … }`
- During UX-B1 only, keep compatibility aliases so old CSS rules do not break: `--line:#e2dccf; --muted:#6b7383; --nav:#0e1728; --green:#1e3155;` (removed/absorbed in UX-B3).
- Key values: radii `--r-card:16px`, `--r-input:11px`, `--r-btn:999px` (pill); `--gap-stack:18px`; shadow `--card-shadow`, `--modal-shadow`; focus ring `--focus` (gold).

### 3.3 Shell anatomy
- **Rail** (`.rail`, right side in RTL, sticky, full viewport height, width `256px`, collapsed `80px`):
  - background `radial-gradient(120% 50% at 100% 0%, #24395c 0%, transparent 58%), linear-gradient(180deg, var(--band-2), var(--band) 62%)`; ink `--band-ink`; muted `--band-muted`.
  - `.rail-head`: brand (circular gold-gradient logo «GS», `strong>GoldSettle`, `small>دفتر تسویهٔ طلا`) + `.rail-toggle` collapse button (chevron, `aria-label` «جمع کردن منو» / «باز کردن منو»).
  - `.rail-nav` → `.rail-group` with `.rail-group-t` section label (gold, 10px, `.08em` letter spacing) then `.rail-link` buttons:
    `position:relative; min-height:40px; border-radius:12px;` icon tile `.rail-ico` 30×30 radius 10, `.rail-label`, optional `.rail-badge` (gold pill, dark text).
    Active `.rail-link.on`: gradient `rgba(185,144,63,.28) → rgba(255,255,255,.08)`, text `#fbf6e9`, bold, inset gold hairline, plus `::before` 3px gold bar on the inline-start edge; active icon tile `rgba(185,144,63,.34)` with `#f3dba9` icon.
    `aria-current="page"` on the active button; `title` = full tab title.
  - `.rail-foot`: status dot (light blue `#8fb0e0`) + «محیط محلی · کیمیای ماک», muted sub-line optional.
  - Collapsed (`.rail-shell.rail-collapsed`): 80px column; brand text, group labels, labels, foot hidden; links centered; badges become 9px dots at the icon corner.
  - ≤960px: rail becomes off-canvas drawer `position:fixed; inset-inline-start:0; width:min(292px,86vw)`; hidden by default (`visibility:hidden; transform:translateX(105%)`); `.rail-shell.rail-open .rail { transform:none; visibility:visible }`, `.rail-scrim` visible overlay (`--backdrop`), `.rail-toggle` hidden, `.nav-burger` shown in the topbar. The drawer always shows full labels even if desktop was collapsed.
  - ≤560px: hide the topbar breadcrumb `small` and `.role-chip`, tighten tool buttons.
- **Topbar** (`.topbar`, light sticky, min-height 58px, padding 8px 24px, `background: var(--topbar-bg)` + `backdrop-filter: blur(12px)`, bottom border `--line`): `.nav-burger` (mobile), `.topbar-crumb` (`small` «GoldSettle · نقش», `strong` current tab title), `.topbar-tools` (role chip, telegram status text, theme toggle `.icon-btn` `aria-label="تغییر روشنایی"`).
- **Settlement-chain ribbon** (`.flow-ribbon`, background `--band-2`, ink `--band-ink`): `.ribbon-inner` max-width 1320, padding 8px 24px, scrolls horizontally; `.ribbon-step` pills with count circle `<i>` and label; existing data only (§5).
- **Page** (`.page`, max-width `1320px`, padding `26px 24px 84px`, mobile `16px 14px 96px`): `.page-head` with `.eyebrow`, `h1`, `.lede`.
- **Cards**: `.panel` = `.card` look — `--surface`, 1px `--line`, radius 16px, `--card-shadow`; `.panel-head` padding 15px 20px 13px with bottom border; `.padded` padding 16px 20px. Hero: `--hero-bg`, gold inline-start 4px rule, radius 16px, pill buttons.
- **Buttons**: pill (`.btn`/`button` radius 999px for standard actions; `.sm` 3px 12px; `.primary` navy `--accent`/`--on-accent`; hover `--accent-hover`; `.danger` danger-soft/danger; `.icon-btn` 32px circle). Existing `Button` component keeps `className="primary"`.
- **Forms**: fields `--field` bg, border `--line-strong`, radius `--r-input`, min-height 36px; focus outline 2px `--focus`; labels 12.5px muted; `.entryform` surface-2, 1px `--line`, radius 16px, padding 14px.
- **Tags/chips**: `.tag` 11.5px, radius 6px; green `--ok-soft/--ok`; amber `--warn-soft/--warn`; neutral default.
- **Notes/errors**: `.note` accent-soft bg, 1px accent-line, 3px inline-start accent bar; `.error` danger-soft bg, danger text (keep `role="alert"` / `role="status"` attributes).
- **Tables**: `th` bg `--th-bg`, muted 11.5–13px bold; `td` border-bottom `--line`; row hover `--row-hover`; wrapper `.table { overflow:auto; max-width:100% }`.
- **Tabs** (`.cm-tabs`, dashboard `<nav aria-label="جزئیات داشبورد">`, dossier tabs): `[role=tab][aria-selected=true]` accent text, accent-soft bg, gold underline.
- **Approval dialog** (Customers `.cm-approval`): backdrop `--backdrop`; card `--surface`, radius 18px, padding 24px, `--modal-shadow`; code block `--code-bg`, LTR; buttons pill. Keep `role="dialog" aria-modal="true" aria-label="تأیید مستقل عملیات"`.
- **Customer app** (`/?customer-app` `.customer-app`): page bg `--bg`; sections `--surface`, 1px `--line`, radius 16px, padding 1rem; keep `dir="rtl"` and existing labels.
- **Login**: centered card (`.login-wrap` → `.login-card`, `--surface`, radius 20px, padding 30px 28px, `--login-shadow`, backdrop `--login-bg` radial navy). Form fields unchanged.
- **Status text**: the `<p className="note">` telegram-health lines keep their exact text (`دریافت تلگرام سالم · …`, `وضعیت دریافت نامشخص · …`) — tests assert them.

### 3.4 Dark mode behaviour
- Default: follows `prefers-color-scheme` (tokens 2 and 3 above).
- Toggle in the topbar switches `light`/`dark`, writes `localStorage['gs-theme']`, sets/removes `document.documentElement.dataset.theme`.
- `web/index.html` has a tiny pre-render bootstrap script applying `localStorage['gs-theme']` to `<html data-theme>` to prevent a flash.
- `localStorage` access must be wrapped in `try/catch` (private mode / disabled storage).

---

## 4. Rail navigation mapping (real app)

Group order and labels (identical to `NAV_GROUPS` in `docs/review/mockup/src/views-core.js`):

- **گردش کار روزانه**: `inbox`, `requests`, `reviews`, `orders`
- **مدیریت و پایش**: `settlement`, `groups`, `customers`, `dashboard`, `activity`

A group renders only when it has ≥1 visible item for the current role. Tabs come only from the existing `actions` object in `web/src/main.jsx` (do not change its filtering):

| Role (`data.role`) | Visible tabs |
|---|---|
| `owner` (or no role) | all 9: dashboard, inbox, requests, reviews, settlement, orders, groups, customers, activity |
| `operator` | dashboard, inbox, requests, reviews, settlement, orders (groups/customers/activity removed) |
| `accountant` | dashboard, inbox, orders |
| `manager` with `state: null` | manager branch: `<ManagerDashboard>` + `<SettlementDay>` rendered without the tab rail (`main.jsx` `if (!state) { if (data.role==='manager') …`) |

Icons (24×24 viewBox, `fill:none; stroke:currentColor; stroke-width:1.8; stroke-linecap:round; stroke-linejoin:round`) — exact SVG paths from `views-core.js` `ICON`:

| Key | Paths |
|---|---|
| `inbox` | `<path d="M3 13h5l1.5 3h5L16 13h5"/><path d="M5 5h14l2 8v6H3v-6z"/>` |
| `requests` | `<path d="M6 3h9l4 4v14H6z"/><path d="M15 3v4h4"/><path d="M9 12h7M9 16h5"/>` |
| `reviews` | `<circle cx="11" cy="11" r="6.5"/><path d="m16 16 4.5 4.5"/><path d="M8.5 11l1.8 1.8 3.2-3.6"/>` |
| `orders` | `<rect x="3" y="6" width="18" height="12" rx="2"/><circle cx="12" cy="12" r="2.5"/><path d="M6 9v6M18 9v6"/>` |
| `settlement` | `<circle cx="12" cy="12" r="8.5"/><path d="M12 7v5l3.5 2"/>` |
| `groups` | `<circle cx="9" cy="8" r="3.2"/><path d="M3 20c0-3.3 2.7-5.5 6-5.5s6 2.2 6 5.5"/><circle cx="17" cy="9" r="2.4"/><path d="M17 14.5c2 .4 4 1.9 4 4.5"/>` |
| `customers` | `<rect x="3" y="5" width="18" height="15" rx="2"/><circle cx="9" cy="11.5" r="2.2"/><path d="M5.5 17c.6-1.8 2-2.7 3.5-2.7s2.9.9 3.5 2.7"/><path d="M15 10h3.5M15 13.5h3"/>` |
| `dashboard` | `<path d="M4 20V10M10 20V4M16 20v-7M21 20H3"/>` |
| `activity` | `<path d="M3 12h4l2.5-6 5 12 2.5-6h4"/>` |

Badges: only `inbox` — `queue.length` (already the only badge in the current app). Optional `orders` badge only if it maps to an existing field/status list; otherwise omit. Never add API calls for a badge.

---

## 5. Settlement-chain ribbon mapping (real data only)

| Step label (new `<button>` text) | Target tab | Value shown | Source |
|---|---|---|---|
| «پیام‌های دریافتی» | `inbox` | count | `state.messages.filter(x => ['received','review','late','extra'].includes(x.status)).length` (same as the existing metric) |
| «درخواست‌های تازه» | `requests` | count | `(state.receiveRequests ?? []).length` |
| «دستورها» | `orders` | count | `state.orders.length` |
| «اسناد ماک» | `reviews` | count | `state.entries.length` |
| «تسویهٔ ماک» | `dashboard` | text | `displayIrrInToman(paid)` (same as existing metric) |

- Steps are hidden when their target tab is not in `actions` (role filter).
- Step names must **not** equal any existing nav button text asserted with `exact: true` (`صف بررسی فیش`, `دستورهای پرداخت`, `بستن روز و موارد زمانی`, `مدیریت مشتریان`).
- Clicking a step: `setTab(target); setSelected(null); setNavOpen(false)`.
- No new fetches; ribbon derives only from `data.state` already loaded by `GET /api/state`.

---

## 6. Component mapping (mockup → real app)

Full class preservation map is Appendix B of the plan. Summary:

| Mockup-B class | Real app class (keep name) |
|---|---|
| `.card` / `.card-h` / `.card-b` | `.panel` / `.panel-head` / `.padded` |
| `.metric` | `.metrics article` (keep `.metrics article strong`) |
| `.hero` | `.hero` |
| `.btn` / `.primary` / `.icon-btn` | `button` / `.primary` / `.icon-btn` |
| `.tag`, `.tag.green`, `.tag.amber` | same names |
| `.note`, `.hint-error` | `.note`, `.error` |
| `.entryform`, `.form-grid` | same |
| `.tabs` | `.cm-tabs`, dashboard detail `<nav>` buttons, dossier tabs |
| `.modal` | `.cm-approval` (inside `.cm-approval-backdrop`) |
| `.login-wrap` / `.login-card` | new wrappers around the existing login `<form>` in `main.jsx` |
| `.rail*`, `.topbar*`, `.flow-ribbon`, `.ribbon-*`, `.nav-burger`, `.main-col`, `.login-wrap`, `.login-card`, `.brand-t`, `.icon-btn`, `.role-chip` | new helper classes added by UX-B2 |

---

## 7. Explicitly excluded (mockup-only demo affordances — must NOT appear in the real app)

1. Guided-tour card (`دموی گام‌به‌گام`) and its `tour-*` actions.
2. Telegram simulator drawer (`شبیه‌ساز تلگرام`, `sim-*`).
3. Demo role picker on the login page (`role-card` grid) — the real login is token-only.
4. Demo customer-app landing/role switch — the real customer app is opened with `/?customer-app`.
5. «شروع تازه» reset button and «خروج» button — no server logout; session ends by clearing the token.
6. «شبیه‌سازی پیام جدید مشتری» button and any other synthetic-data generator.
7. Mockup-only tabs/components: `home` tab, «مرکز عملیات» headline beyond the existing hero, the «مسیر کامل یک پرداخت» demo panel, the "اقدام‌های امروز" demo card.
8. Changing `window.prompt` in `panelRequest()` — the native approval prompt stays exactly as-is.
9. Any change to server, API, fixtures, DTOs, copy/texts, or existing tests.

---

## 8. Verification anchors for the design (used by E2E)

- `document.fonts.check('14px Vazirmatn') === true`; body computed `font-family` starts with `Vazirmatn`.
- `.rail-shell`, `.rail`, `.rail-link`, `.rail-toggle`, `.nav-burger`, `.rail-scrim`, `.flow-ribbon`, `.ribbon-step`, `.rail-badge`, `.topbar` exist per role/width rules.
- `aria-current="page"` on exactly one rail button and it matches the visible tab.
- `html[data-theme]` equals `localStorage['gs-theme']` after toggle; absent when never toggled.
- No page horizontal overflow (`document.documentElement.scrollWidth <= innerWidth`) at 1440/1024/768/390 for every visible tab.
- Drawer: opens via `.nav-burger`, closes on nav click, scrim click, and `Escape`.
- Existing accessible names/labels/`name=`/`role="dialog"` texts unchanged (Appendix B of the plan).
