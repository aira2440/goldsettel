# Discovery v0.9 workstream — context restoration & progress protocol

This folder is the **separate, post-MVP** tracker for aligning GoldSettle with `Settlement_Discovery_v0.9_FA.docx` (draft for owner review). It does **not** replace the 32-card MVP tracker in `progress.json`, the mock-B redesign tracker `docs/review/mockup-b/progress.json`, or P01.

## Read order in a fresh session

1. `AGENTS.md` (repo rules: one card per session, graphify, handoff, commit, no secrets, no production writes).
2. `docs/review/2026-12-22-discovery-v0.9-gap-analysis.md` — what exists, what is missing, conflicts C-01…C-12, BR-01…BR-24 matrix, OI-01…OI-27 disposition.
3. `docs/review/2026-12-22-discovery-v0.9-sonnet-replan.md` — binding plan, card specs, E2E-first gates, stop conditions.
4. `docs/review/discovery-v0.9/OWNER-DECISIONS.md` — **Gate D00**. Do not start any card whose rows are unanswered.
5. `docs/review/discovery-v0.9/progress.json` — card/gate status tracker (read it before choosing a card).
6. `docs/review/discovery-v0.9/KICKOFF-PROMPT.md` — copy-ready prompt for a new session.

## Current state at planning (2026-12-22)

- Baseline `main` SHA: `b9fe3c1ec666d2d6c2ed29d18d02b3b7279fc9ca`.
- MVP tracker `progress.json`: 31/32 done; **S26 todo** (next MVP card; do not start it from this workstream).
- Mock-B redesign: UX-B1 `d40b9dc`, UX-B2 `429ef2c` done; **UX-B3 changes are staged and uncommitted** (`web/src/style.css`, `handoffs/UX-B3.md`, `docs/review/mockup-b/progress.json`, `commitSha: null`); UX-B4 is next after UX-B3 is committed. **Do not revert, amend or commit those staged files from this workstream.**
- Review fix batches: A done; B (F-03, F-04) and C (F-05, F-06, F-07, F-09) open in `docs/review/2026-12-21-code-review-fix-plan.md`; F-08 backlog.
- Discovery workstream: only **D11** is `ready`; D00 (`awaiting-owner`) must be answered first; everything else is `blocked-owner`, `blocked-prereq`, `blocked-external` or `deferred`.

## Card status values

`awaiting-owner` · `blocked-owner` · `blocked-prereq` · `blocked-external` · `ready` · `in-progress` · `deferred` · `done`

A card may be marked `done` only when **every gate marked for it is `pass`**, the E2E scenarios exist and passed through the real host/API (and Playwright UI where a screen changed), `commitSha` is set, and `handoffs/Dxx.md` contains real command output. `skipped` never counts. Unit tests alone never satisfy GD2.

## Progress update procedure

1. Run `git status`; stop if unexpected local changes exist (especially staged UX-B3 files).
2. Open `OWNER-DECISIONS.md`; confirm the card's owner dependencies are answered.
3. Pick the first `ready` card in `progress.json` order whose `dependsOn` are `done`.
4. Set card `in-progress`, write `handoffs/Dxx.md` from `tasks/HANDOFF.md`, record starting SHA.
5. Before editing code/tests run `python scripts/code_graph.py`.
6. Add E2E scenario(s) first (must fail before the change), implement, run gates:
   - `dotnet build server/GoldSettle.csproj --nologo`
   - `dotnet test tests/GoldSettle.Tests/GoldSettle.Tests.csproj --logger "console;verbosity=normal"` with disposable `GOLDSETTLE_TEST_PG` (and `GOLDSETTLE_TEST_RECEIPT_TOOLS=1` for receipt fixtures)
   - `cd web && npm ci && npm run build` if `web/` changed
   - Playwright UI check (`tests/ui-*.cjs` or `tests/e2e/` once UX-B4/B5 exists) for changed screens
   - stage intended files → `python scripts/code_graph.py` → `python scripts/code_graph.py --check`
7. Update `progress.json` (card status, gate statuses, evidence, `commitSha`), write/refresh `handoffs/Dxx.md`.
8. Commit implementation + tests + handoff + tracker together: message starts with `Dxx: ...`. Never force-push. Stop after one card.

## Blocked card behavior

If a card is blocked or an owner answer is missing: set its tracker status, record the exact one-line question in `blockers`, write it in the handoff, do not commit source edits, and stop. Do not implement an unapproved policy, do not guess business numbers, do not start another card in the same session.

## Quick facts / gotchas

- `SettlementDay.cs` hard-codes 18:00 Tehran (`TehranClock.Cutoff`); configurable deadline is blocked by OI-01 — keep 18:00 until answered.
- Creditor summary is the 6-field allowlist in `SettlementSummary.cs`; adding cumulative/remaining is blocked by C-01.
- Non-payment is currently a Kimia corrective pair that nets the original to zero (`PaymentPosting.QueueCorrection`, dashboard `corrected`); new-debt reversal semantics are blocked by C-02.
- `Allocations.cs` intentionally treats credit as unavailable (`explicit_restriction`) and the dashboard returns `creditIrr = null`. The explicit manager `MinimumCreditIrr` policy is a minimum-credit restriction check, **not** an implemented maximum-debt ceiling. Owner decisions 2026-12-23 (C-05/OI-13/OI-16/OI-22) define the target model: manager-approved max-outstanding-debt ceiling per customer shared across Ganjineh and market under the same verified identity, consumption = valid outstanding debt across both channels without double-counting, reservations/account introductions do not reduce debt by themselves, unknown = null; manual free-portion netting only with agreement + authorized approval; score governance approved but formula/weights/minimum sample pending; no credit formula/score may be invented.
- Adding persisted state: append trailing optional parameters to `SecurityProjection` in `server/Authorization.cs`, thread through `RuntimeStore`/`TransactionalStore` (`Restore`/`Save`/`LegacyStage.Import`), bump `RuntimeStore.CurrentSchemaVersion` (currently 13), add upgrade/restart test.
- Never commit `graphify-out/`, `app/`, `pilot-data/`, `goldsettle.local.json`, TRX, fixtures, screenshots, or secrets.
- `GoldSettle-Latest/` is an untracked duplicate copy; ignore it.
