# UX-B3 — Component re-skin (panels, tables, forms, customers, dossier, dashboard, customer app)

- Date: 2026-12-22
- Starting SHA: b9fe3c1ec666d2d6c2ed29d18d02b3b7279fc9ca
- Commit: `2630f54b0c9ee953630ff1dc5d1f1dfdeefab5b8` — `UX-B3: re-skin panels, tables, forms and customer screens with mockup-B tokens`
- Status: done

## Completed work
- `web/src/style.css` only (no JSX, no server, no tests changed):
  - Replaced the legacy component rules (base element styles, `.hero`, `.panel`, `.metrics`, `.tag`, `.note`/`.error`, `.entryform`, `.form-grid`, inputs/selects/textarea, `.two`/`.cards`, tables, `.loading`) with the token-based Mockup-B component layer adapted from `docs/review/mockup/src/base.css` and `b.css` (card surfaces, 16px card radius, pill buttons `.primary` = `--accent`/`--on-accent`, gold focus ring `--focus`, table `--th-bg`/`--row-hover`, `.note` accent-soft + 3px inline-start accent bar, `.error` danger-soft/danger, `.tag` neutral/ok/warn tokens, fields `--field`/`--line-strong`/`--r-input`).
  - Re-skinned the customer workspace (`.cm*` for `Customers.jsx` / `PartnerDossier.jsx`): `.cm-tabs` with gold underline + `--accent-soft`/`--accent` active state for `[aria-selected=true]` and `[role=tab][aria-selected=true]`, token-based `.cm-filters`, `.cm-profile`, `.cm-profile-summary`, `.cm code`, `.cm-record`; responsive rule kept at 700px.
  - Re-skinned the independent-approval dialog: `.cm-approval-backdrop` → `var(--backdrop)`, `.cm-approval` → `var(--surface)` + `--ink`, radius 18px, padding 24px, `var(--modal-shadow)`, `code` → `var(--code-bg)` LTR isolated; `role="dialog" aria-modal="true" aria-label` untouched.
  - Re-skinned `.customer-app` (background `--bg`, sections/articles `--surface` + `--line` + `--r-card` + `--card-shadow`, form controls tokenised).
  - Removed the temporary UX-B1 compatibility aliases (`--line`, `--muted`, `--nav`, `--green`): `grep -n 'var(--green)\|var(--nav)' web/src/style.css` → none. All component colours now come from the token blocks so light/dark both work.
  - UX-B2 shell CSS (rail, topbar, ribbon, login card) left intact below the component layer.

## Files changed
- `web/src/style.css`

## Verification (real output)
- G11: `grep -nE "#[0-9a-fA-F]{3,8}\b" web/src/style.css` → 47 lines, all inside the three token blocks (lines 9–21 light, 29–41 prefers-dark, 48–60 `data-theme="dark"`) except documented decorative values copied verbatim from the approved mockup `b.css` shell CSS:
  - line 193 `#24395c` (rail radial gradient highlight)
  - lines 201–202 `#d9b56e`, `#231a08` (gold logo gradient and ink)
  - lines 214, 218 `#fbf6e9`, `#f3dba9` (active rail link text/icon on navy)
  - line 221 `#231a08` (rail badge ink on gold)
  - line 224 `#8fb0e0` (rail env status dot)
  - line 251 `#1d1608` (ribbon active step count ink on gold)
- G1: `cd web && npm run build` → exit 0; `dist/assets/index-DruJsu-X.css` 21.46 kB, `dist/assets/index-D4_OKuxr.js` 366.56 kB, `dist/assets/vazirmatn-var-BeciDpKm.woff2` 111.15 kB.
- Visual/token Playwright check (temporary script `C:/Users/Zamaneh/AppData/Local/Temp/gs-e2e-deps/b3-check.cjs`, static server of `web/dist` on 127.0.0.1:51990, synthetic fixtures only, screenshots in `%TEMP%/gs-e2e-deps/shots`, not committed):
  - Light tokens: `.panel` bg `rgb(255, 253, 249)` radius `16px`; `.note` bg `rgb(232, 237, 245)` bar `3px`; body bg `rgb(244, 241, 234)`, font starts `Vazirmatn`.
  - Dark toggle: `.panel` `rgb(23, 28, 38)`, `.note` `rgb(26, 39, 64)`, body `rgb(15, 19, 26)` / ink `rgb(236, 232, 221)`.
  - Customers profile tab active: bg `rgb(232, 237, 245)`, color `rgb(30, 49, 85)`, underline `rgb(185, 144, 63)`.
  - Approval dialog: bg `rgb(255, 253, 249)`, radius `18px`, padding `24px`; dark bg `rgb(23, 28, 38)`; `role=dialog` name `تأیید مستقل عملیات` found.
  - Customer app dark: section bg `rgb(23, 28, 38)` radius `16px`, page bg `rgb(15, 19, 26)`.
  - Output: `UX-B3 visual/style verification: ALL PASS; screenshots in temp only: C:\Users\Zamaneh\AppData\Local\Temp\gs-e2e-deps\shots`; zero pageerrors/console errors (expected mocked 401 excluded).
- Existing UI smoke tests unmodified (`git diff -- tests/ui-*.cjs` empty), against static `web/dist`:
  - `node tests/ui-receive.cjs` → `S02 UI: old/missing fields, idle, stalled, stale refresh and recovery: 6/6 passed`
  - `node tests/ui-timing-cases.cjs` → `{"nextDay":true,"assigned":true,"evidenceRequested":true,"managerDecision":true,"finalReference":"000013","pageErrors":0}`
- Full 19-test UI run remains the UX-B6 gate (G3).
- Graphify: rebuilt after edits → 2006 nodes / 8959 edges; `python scripts/code_graph.py --check` OK (source SHA256 recorded in this session's final output; CSS-only change, symbol graph unchanged from UX-B2).

## Gates
- G1: pass — `cd web && npm run build` exit 0; dist assets emitted incl. Vazirmatn woff2.
- G11: pass — `grep -nE "#[0-9a-fA-F]{3,8}\b" web/src/style.css` only token blocks + 8 documented decorative shell hex values (listed above); no old palette hex left.

## Blockers / open questions
- none
- Note for later cards: the 8 decorative hex values in the rail/ribbon/logo rules are intentionally verbatim from `docs/review/mockup/src/b.css`; convert to tokens only if a future card changes that design.

## Exact next step (for the next session)
- UX-B4: create `tests/e2e/` harness (`lib/harness.cjs`, `lib/fixtures.cjs`, `lib/controls.cjs`, `manifest.cjs`, at least one skeleton scenario, `run-all.cjs`) per plan §UX-B4; gate G4-harness.

## Rollback
- `git revert <UX-B3 commit sha>` — restores the previous legacy component CSS (UX-B1 tokens and UX-B2 shell remain in place; old rules referenced the removed aliases so reverting past UX-B1 would require reverting UX-B2 → UX-B1 as the plan §7 notes).

## Paths
- Plan: `docs/review/2026-12-22-mockup-b-redesign-e2e-sonnet-plan.md`
- Design reference: `docs/review/mockup-b/DESIGN-REFERENCE.md`
- Tracker: `docs/review/mockup-b/progress.json`
