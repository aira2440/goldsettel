# Mockup B redesign — context restoration guide (read this first)

This folder plus the main plan are the complete source of truth for the redesign of the GoldSettle web panel to the approved **Mockup B «دفتر طلا»** design and for its E2E test suite. A new session needs **only these files**; nothing depends on a previous conversation.

- **Baseline SHA:** `0e47604bd8cbf4ca291b212edabd63509cf89b83` (`main`)
- **Planning commit:** `25e23c3a3d05dadead41f926899c2ceb390bd51c` — the commit that contains this guide, the plan, the design reference pack, the mockups and the 16 reference screenshots
- **First pending task:** `UX-B1 — Design tokens + Vazirmatn font` (`progress.json` → `current`)
- **Implementation state:** not started; `web/`, `server/`, `tests/` untouched

## Reading order (fresh session)

1. `AGENTS.md` (repository root) — repo rules: graphify before/after edits, one task per commit, handoffs, no secrets/real data, no force-push.
2. **`docs/review/mockup-b/DESIGN-REFERENCE.md`** — what the owner approved: font, palette, rail anatomy, icons, role matrix, ribbon mapping, exclusions.
3. **`docs/review/2026-12-22-mockup-b-redesign-e2e-sonnet-plan.md`** — the plan: contracts, cards UX-B1…UX-B6, steps, files, acceptance, E2E design, manifest, rollback, stop conditions.
4. **`docs/review/mockup-b/progress.json`** — current state. `current` names the next card; `cards[].status` and `gates` show what is done. Start from the first card whose `status != "done"` in `executionOrder`.
5. If resuming: read every existing `handoffs/UX-B*.md` that exists (they record completed work, exact next step, evidence).
6. Before editing any file: open the specific card section in the plan and the files it lists.

## Design reference files

| Path | Contents |
|---|---|
| `DESIGN-REFERENCE.md` | Authoritative design spec (tokens, typography, anatomy, icons, roles, ribbon, exclusions) |
| `tokens.css` | Copy-paste `:root` + dark token blocks (extracted verbatim from the approved mockup) |
| `reference/*.png` | 16 screenshots of the approved mockup (light, dark, collapsed rail, mobile, drawer) |
| `KICKOFF-PROMPT.md` | The copy-ready prompt for a new implementation session |
| `progress.json` | Card + gate tracker (machine-readable) |

Also referenced (outside this folder, do not edit):

- `docs/review/goldsettle-mockup-B-gold-ledger.html` — live approved mockup
- `docs/review/mockup/src/b.css`, `base.css`, `views-core.js` — mockup CSS/JS sources
- `docs/review/mockup/src/fonts/vazirmatn-var.woff2` — Vazirmatn variable font to copy into `web/src/assets/fonts/`

## Progress protocol (for the implementing model)

- Work cards strictly in `executionOrder`: UX-B1 → UX-B2 → UX-B3 → UX-B4 → UX-B5 → UX-B6. Do not start a card whose `dependsOn` is not `done`.
- At the start of a card: set `cards[i].status = "in-progress"`, `overallStatus = "in-progress"`, `current = <id>`, `updated = <YYYY-MM-DD>` in `progress.json`.
- Gate status values: `pass` / `fail` / `skipped` (`not-run` before any run). After each verification command update the matching gate in `gates` with a one-line `evidence` string (command + key output). Never mark `pass` without having run it.
- **Only `pass` satisfies a gate.** A `skipped` gate is recorded for transparency only and **never counts** as acceptance. If a gate cannot be executed (environment, missing fixture, unavailable approver), leave the card `blocked` — do not mark it done.
- **G10 requires explicit owner visual approval** (owner reviews light + dark, desktop + mobile and explicitly approves). Record approver, date and scope in `gates.G10.evidence`. A skipped/failed G10 never counts as final acceptance.
- When **every** gate in the card's `acceptanceGates` is `pass`, **and** the handoff file exists, **and** the commit exists: set `status = "done"`, `commitSha` to the new commit, `current` to the next todo card. If all cards are `done` with every gate `pass`: set `overallStatus = "done"`, `current = null`.
- **Two separate coverage tracks:** update `coverage.uiControls` (gate **G9**, UI control coverage from `tests/e2e/manifest.cjs`) and `coverage.businessScenarios` (gate **G12**, business scenario coverage of catalogue BS-01…BS-42 in plan §3.4) independently. Never merge them into one percentage. `run-all.cjs` must print separate lines `ui-control coverage: C/C (100%)` and `business-scenario coverage: P/42 (100%)`.
- If blocked: set `status = "blocked"`, add `{"card":"UX-Bx","question":"…","since":"YYYY-MM-DD"}` to `blockers`, write the exact next step in the handoff, and stop. Resume the same card when answered.
- All cards `done` → `overallStatus = "done"`, `current = null`. Do not start anything outside this plan.

## Hard rules (repeat of the plan §0 and §7)

- Only `web/` (UX-B1–B3) and `tests/e2e/` + `tests/README.md` + `handoffs/` + this folder's progress are in scope. **Never** touch `server/`, `deploy/`, `tests/GoldSettle.Tests/`, or the 19 `tests/ui-*.cjs`.
- Never commit `web/dist/`, `graphify-out/`, screenshots, fixtures that contain anything non-synthetic, or real tokens.
- All test data is synthetic; tokens only `'a'.repeat(64)` / `'1'.repeat(64)`; no Telegram/Kimia/PostgreSQL contact in L1 E2E.
- Existing accessible names, labels, headings, `name=` fields, `aria-*` attributes, dialog names and class hooks listed in the plan are a contract (the 19 existing UI tests must pass unmodified).
- No implementation has started as of 2026-12-22; baseline SHA `0e47604bd8cbf4ca291b212edabd63509cf89b83`.
