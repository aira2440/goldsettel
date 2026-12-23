# Discovery v0.9 workstream — context restoration & progress protocol

> **HISTORICAL / SUPERSEDED (2026-12-23).** This discovery README and its `progress.json` are retained as historical evidence only and are **not used for task selection**. The authoritative plan, task cards, tracker and kickoff prompt are now `docs/review/2026-12-23-consolidated-development-replan.md` (revision 3.1), `docs/review/2026-12-23-task-breakdown.md`, `docs/review/2026-12-23-task-tracker.json` and `docs/review/2026-12-23-kickoff-prompt.md` (owner approval Q-00, 2026-12-23). Do not reuse the shared gates object in `progress.json` as evidence for new tasks.

This folder was the **separate, post-MVP** tracker for aligning GoldSettle with `Settlement_Discovery_v0.9_FA.docx` (draft for owner review). It does **not** replace the 32-card MVP tracker in `progress.json`, the mock-B redesign tracker `docs/review/mockup-b/progress.json`, or P01.

## Read order in a fresh session

For current work read the 2026-12-23 pack in `docs/review/2026-12-23-kickoff-prompt.md`. The historical discovery documents below are kept for context and evidence only:

1. `AGENTS.md` (repo rules: one card per session, graphify, handoff, commit, no secrets, no production writes).
2. `docs/review/2026-12-22-discovery-v0.9-gap-analysis.md` — what exists, what is missing, conflicts C-01…C-12, BR-01…BR-24 matrix, OI-01…OI-27 disposition (historical).
3. `docs/review/2026-12-22-discovery-v0.9-sonnet-replan.md` — superseded discovery plan (historical; replaced by the 2026-12-23 replan revision 3.1).
4. `docs/review/discovery-v0.9/OWNER-DECISIONS.md` — owner decision ledger (still the verbatim record of C-01…C-12, OI-01…OI-27, §C plan approval/Q-00, §D B-01…B-19).
5. `docs/review/discovery-v0.9/progress.json` — historical discovery tracker (superseded; do not use for selection).
6. `docs/review/discovery-v0.9/KICKOFF-PROMPT.md` — superseded pointer to `docs/review/2026-12-23-kickoff-prompt.md`.

## State at planning (2026-12-22) — historical

- Baseline `main` SHA at planning: `b9fe3c1ec666d2d6c2ed29d18d02b3b7279fc9ca`.
- MVP tracker `progress.json`: 32/32 done (S26 completed; frozen historical evidence).
- Mock-B redesign: UX-B1…UX-B6 done (`docs/review/mockup-b/progress.json` overallStatus done; UX-B6 closed 2026-12-23).
- Review fix batches: A done; B (F-03, F-04) and C (F-05, F-06, F-07) open pending Q-02 in the 2026-12-23 plan; F-08 backlog; F-09 fixed in S26.
- Discovery workstream: D11 done (commit `e46e2f3`, `handoffs/D11.md`); remaining historical D-cards are blocked-owner, blocked-prereq, blocked-external or deferred. Current tasks are tracked only in `docs/review/2026-12-23-task-tracker.json`.

## Card status values

`awaiting-owner` · `blocked-owner` · `blocked-prereq` · `blocked-external` · `ready` · `in-progress` · `deferred` · `done`

A card may be marked `done` only when **every gate marked for it is `pass`**, the E2E scenarios exist and passed through the real host/API (and Playwright UI where a screen changed), `commitSha` is set, and `handoffs/Dxx.md` contains real command output. `skipped` never counts. Unit tests alone never satisfy GD2.

## Progress update procedure (historical — see `docs/review/2026-12-23-kickoff-prompt.md` for current work)

1. Run `git status`; stop if unexpected local changes exist.
2. Open `OWNER-DECISIONS.md`; confirm the card's owner dependencies are answered.
3. Pick the first `ready` card in `progress.json` order whose `dependsOn` are `done` (historical tracker only; current selection uses `docs/review/2026-12-23-task-tracker.json`).
4. Set card `in-progress`, write `handoffs/Dxx.md` from `tasks/HANDOFF.md`, record starting SHA.
5. Before editing code/tests run `python scripts/code_graph.py`.
6. Add E2E scenario(s) first (must fail before the change), implement, run gates:
   - `dotnet build server/GoldSettle.csproj --nologo`
   - `dotnet test tests/GoldSettle.Tests/GoldSettle.Tests.csproj --logger "console;verbosity=normal"` with disposable `GOLDSETTLE_TEST_PG` (and `GOLDSETTLE_TEST_RECEIPT_TOOLS=1` for receipt fixtures)
   - `cd web && npm ci && npm run build` if `web/` changed
   - Playwright UI check (`tests/ui-*.cjs`; `tests/e2e/` fixture suite is L1 supplementary only; real browser→API→PostgreSQL E2E is L3 per the 2026-12-23 plan) for changed screens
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
- Adding persisted state: append trailing optional parameters to `SecurityProjection` in `server/Authorization.cs`, thread through `RuntimeStore`/`TransactionalStore` (`Restore`/`Save`/`LegacyStage.Import`), bump `RuntimeStore.CurrentSchemaVersion` (currently 14), add upgrade/restart test.
- Never commit `graphify-out/`, `app/`, `pilot-data/`, `goldsettle.local.json`, TRX, fixtures, screenshots, or secrets.
- `GoldSettle-Latest/` is an untracked duplicate copy; ignore it.
