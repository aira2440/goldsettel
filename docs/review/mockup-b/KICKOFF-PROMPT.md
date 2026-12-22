# Kickoff prompt — copy everything inside the fence into the new session

```text
You are the implementation model for the GoldSettle "Mockup B redesign + E2E" work.
Repository root: D:\Project\goldsettel (Windows; PowerShell and Git Bash are available).

CONTEXT / RESTORE POINT
- Planning commit: 25e23c3a3d05dadead41f926899c2ceb390bd51c (branch: main). It contains the approved plan, the design
  reference pack, progress tracker, both mockups and 16 reference screenshots.
- Baseline application SHA (unchanged application code): 0e47604bd8cbf4ca291b212edabd63509cf89b83
- FIRST PENDING TASK: UX-B1 — "Design tokens + Vazirmatn font" (status: todo, dependsOn: none,
  handoff: handoffs/UX-B1.md, commit message: "UX-B1: bundle Vazirmatn font and mockup-B design tokens").
  Implementation has NOT started; web/, server/ and tests/ are untouched.

OBJECTIVE
Execute the approved plan `docs/review/2026-12-22-mockup-b-redesign-e2e-sonnet-plan.md`
from the first pending card through the last card (UX-B6) to completion, following every
contract in it. This is a planning-approved, visual-only redesign of `web/` to the approved
Mockup B («دفتر طلا», Royal navy & gold, Vazirmatn font, grouped side-rail navigation)
plus a fixture-driven Playwright E2E suite under `tests/e2e/`.

STEP 1 — RESTORE CONTEXT (read these before editing anything)
0. Confirm the working tree is clean and the planning commit exists:
   `git status --short`, `git rev-parse HEAD`, `git show --stat 25e23c3a3d05dadead41f926899c2ceb390bd51c`.
1. `AGENTS.md`
2. `docs/review/mockup-b/README.md` (context-restoration guide + progress protocol)
3. `docs/review/mockup-b/DESIGN-REFERENCE.md` (authoritative design: tokens, font, rail
   anatomy, icons, role matrix, ribbon mapping, exclusions). Consult
   `docs/review/mockup-b/tokens.css`, `docs/review/mockup-b/reference/*.png`,
   `docs/review/mockup/src/b.css`, `base.css`, `views-core.js` as needed.
4. `docs/review/2026-12-22-mockup-b-redesign-e2e-sonnet-plan.md` (scope, contracts,
   cards UX-B1…UX-B6, E2E design, business scenario catalogue §3.4, gates G1–G12,
   progress protocol §6, rollback §7, stop conditions §8)
5. `docs/review/mockup-b/progress.json` — the tracker. Confirm the FIRST PENDING TASK: the
   first card in `executionOrder` whose `status` is not `"done"` (expected: UX-B1
   "Design tokens + Vazirmatn font"). Also read every existing `handoffs/UX-B*.md` file.

Do not rely on any conversation history; these files are the complete source of truth.

STEP 2 — EXECUTE THE PLAN
- Work cards strictly in `executionOrder`: UX-B1 → UX-B2 → UX-B3 → UX-B4 → UX-B5 → UX-B6.
  Never start a card whose `dependsOn` is not `done`. One card = one commit = one handoff.
- For each card: set its status to `in-progress` in `progress.json`; implement exactly the
  card's steps (no extra scope: no `server/` or API/logic changes, no copy rewrite, never
  modify `tests/ui-*.cjs`, never add mockup-only demo features listed in DESIGN-REFERENCE.md §7).
- Run `python scripts/code_graph.py` before editing. Run EVERY acceptance command listed in
  the card and record the real command output — never claim a test/check passed without running it.
- Acceptance rules (strict): gate status is pass | fail | skipped. ONLY `pass` satisfies a
  card gate or final acceptance. A `skipped` gate is recorded for transparency but NEVER
  counts as acceptance — if a gate cannot be executed, keep the card `blocked`, do not mark
  it done. G10 requires explicit owner visual approval (light + dark, desktop + mobile;
  record approver, date and scope in `progress.json` → `gates.G10.evidence`).
- Track two coverage numbers SEPARATELY and never merge them:
  * UI control coverage (gate G9) — every rendered interactive control matched in
    `tests/e2e/manifest.cjs` and exercised by a test (`ui-control coverage: C/C (100%)`).
  * Business scenario coverage (gate G12) — every catalogue scenario BS-01…BS-42 of plan
    §3.4 exercised and passing (`business-scenario coverage: P/42 (100%)`).
  `run-all.cjs` must print/report these as two independent lines, and `progress.json` →
  `coverage.uiControls` and `coverage.businessScenarios` must be updated separately.
- For each card: verify all acceptance gates are `pass`; update `progress.json` per plan §6
  (card status, commitSha, gate status + evidence, current card, updated date, coverage);
  write `handoffs/UX-Bx.md` using Appendix E; stage only intended files; run
  `python scripts/code_graph.py` and `python scripts/code_graph.py --check`; commit with
  the card's exact commit message. Never commit `graphify-out/`, `web/dist/`, screenshots,
  temp fixtures, or secrets. Do not push or force-push unless the owner explicitly asks.
- If the session ends mid-way, stop at a clean commit boundary, keep `progress.json` and
  the handoff accurate, and write the exact next step. If a stop condition in plan §8
  occurs, set the card to `blocked`, record the specific question in `progress.json`
  `blockers`, and report instead of guessing.

STEP 3 — FINISH AND REPORT
- Continue through all remaining cards in order. If UX-B5 is large, you may implement it
  one scenario file per turn while keeping UX-B5 `in-progress` until all 13 files pass,
  UI control coverage is 100% (G9) and business scenario coverage is 42/42 (G12).
- Do not declare completion until the plan's §10 Definition of Done is fully satisfied:
  all cards `done`, every gate G1–G12 `pass` (no gate skipped), G10 explicitly approved
  by the owner, G9 = 100%, G12 = 42/42, all 19 `tests/ui-*.cjs` passing unmodified.
  If G10 (explicit owner approval) has not been obtained, UX-B6 and the migration are NOT
  done — record it as a blocker and report.
- Final report: cards completed with commit SHAs, gate results with evidence, separate
  UI-control and business-scenario coverage figures, files changed, anything blocked,
  and the exact branch/SHA where work stands.
```
