# UX-B1 — Design tokens + Vazirmatn font

- Date: 2026-12-22
- Starting SHA: 425357dac37ab29160dea8dda2b37f12633966c8
- Commit: 425357d+ (see follow-up tracker update for exact SHA) — `UX-B1: bundle Vazirmatn font and mockup-B design tokens`
- Status: done

## Completed work
- Copied the approved Vazirmatn variable font (SIL OFL, 111,152 bytes) from `docs/review/mockup/src/fonts/vazirmatn-var.woff2` to `web/src/assets/fonts/vazirmatn-var.woff2`.
- `web/src/style.css`: prepended the `@font-face` rule (`font-family:"Vazirmatn"`, `url("./assets/fonts/vazirmatn-var.woff2")`, `font-weight:100 900`, `font-display:swap`) and pasted the token blocks from `docs/review/mockup-b/tokens.css` verbatim (`:root` light, `@media (prefers-color-scheme: dark) :root:not([data-theme="light"])`, `:root[data-theme="dark"]`). Replaced the old `:root` base declaration with `color:var(--ink);background:var(--bg);font:14px/1.7 var(--font-body)` plus the temporary compatibility aliases `--line:#e2dccf;--muted:#6b7383;--nav:#0e1728;--green:#1e3155`. Old hard-coded rule colours remain until UX-B3. No JSX changed.
- `web/index.html`: added `<meta name="color-scheme" content="light dark">` and the pre-render `gs-theme` bootstrap script before the module script; kept `lang="fa" dir="rtl"`.

## Files changed
- `web/src/assets/fonts/vazirmatn-var.woff2` (new, 111,152 bytes)
- `web/src/style.css`
- `web/index.html`

## Verification (real output)
- `cd web && npm ci && npm run build` → exit 0; Vite emitted `dist/assets/vazirmatn-var-BeciDpKm.woff2` (111.15 kB), `dist/assets/index-DGCbzAlu.css` (11.75 kB, references `vazirmatn-var-BeciDpKm.woff2`), `dist/assets/index-BiNNsjXI.js`, `dist/index.html`.
- Playwright/Chrome on loopback static server of `web/dist` (temporary script outside repo, `/api/**` answered 401):
  - `LIGHT {"fontCheck":true,"bodyFont":"Vazirmatn, IRANSansX, IRANSans, \"Segoe UI\", Tahoma, sans-serif","bg":"rgb(244, 241, 234)","loaded":["Vazirmatn:loaded"]}`
  - `DARK(prefers) {"bg":"rgb(15, 19, 26)","color":"rgb(236, 232, 221)"}`
  - `FORCED dark {"bg":"rgb(15, 19, 26)","color":"rgb(236, 232, 221)"}`
  - `FORCED light in dark prefers {"bg":"rgb(244, 241, 234)","color":"rgb(30, 36, 48)"}`
  - No pageerror; only console message was the mocked 401 for `/api/state` on the unauthenticated login screen (expected fixture response).
- Graphify: rebuilt after edits → 2002 nodes / 8954 edges; `python scripts/code_graph.py --check` OK (source SHA256 `a81a569a74d8180ceee5aa923e38deb5511ed80d9e45d717600135f0823faf21`, 100 files).

## Gates
- G1: pass — `cd web && npm ci && npm run build` exit 0; `dist/assets/vazirmatn-var-BeciDpKm.woff2` exists and `dist/assets/index-DGCbzAlu.css` references it.
- G2: pass — Playwright on `web/dist`: `document.fonts.check('14px Vazirmatn') === true`, body font-family starts with `Vazirmatn`, dark tokens apply via `prefers-color-scheme` and forced `data-theme="dark"/"light"`, no pageerrors.

## Blockers / open questions
- none

## Exact next step (for the next session)
- UX-B2: implement the grouped navy rail shell, topbar, settlement-chain ribbon and theme toggle in `web/src/main.jsx` + rail/topbar/ribbon CSS in `web/src/style.css` (plan §UX-B2).

## Rollback
- `git revert <UX-B1 commit sha>` — removes the font, tokens, aliases and `index.html` bootstrap; app returns to the previous stylesheet (no JSX changed).

## Paths
- Plan: `docs/review/2026-12-22-mockup-b-redesign-e2e-sonnet-plan.md`
- Design reference: `docs/review/mockup-b/DESIGN-REFERENCE.md`
- Tracker: `docs/review/mockup-b/progress.json`
