# Kickoff prompt — GoldSettle Settlement Discovery v0.9 re-plan (Sonnet)

Copy the block below into a **fresh session** at `D:\Project\goldsettel` after the owner has filled `docs/review/discovery-v0.9/OWNER-DECISIONS.md` (or to start only D11 if the owner approved it).

```text
You are implementing the GoldSettle Settlement Discovery v0.9 re-plan in a fresh session.
Work from files only; do not rely on conversation memory.

Read in this order before touching anything:
1. AGENTS.md
2. docs/review/2026-12-22-discovery-v0.9-gap-analysis.md
3. docs/review/2026-12-22-discovery-v0.9-sonnet-replan.md (binding plan)
4. docs/review/discovery-v0.9/README.md
5. docs/review/discovery-v0.9/progress.json
6. docs/review/discovery-v0.9/OWNER-DECISIONS.md

Then:
- Run `git status` and `git rev-parse HEAD`. Preserve all unrelated work. UX-B3 files are staged and uncommitted (web/src/style.css, handoffs/UX-B3.md, docs/review/mockup-b/progress.json) — do NOT revert, amend, or commit them. Do not change MVP progress.json (S26 is next for MVP and is NOT this workstream).
- Pick exactly ONE card: the first card in progress.json order with status "ready", dependencies done, and every owner dependency answered in OWNER-DECISIONS.md. At planning time only D11 may be ready. If no card is ready, report that and stop.
- Mark the card in-progress, create handoffs/<card>.md from tasks/HANDOFF.md, record starting SHA. Run `python scripts/code_graph.py` before editing.

Testing priority (mandatory): automated END-TO-END testing is the primary acceptance evidence, more important than unit tests. For each card write the E2E scenario(s) FIRST through the real application host/API with disposable PostgreSQL (GOLDSETTLE_TEST_PG), mock Kimia (FakeKimia), fake Telegram transport and fake clock, asserting both expected results and prohibited side effects; add Playwright/Chromium UI checks for every screen the card changes (existing tests/ui-*.cjs pattern, or tests/e2e once UX-B4/B5 exists). Unit tests are supporting evidence only and never satisfy the gate. Do not downgrade the gate if PostgreSQL/Playwright is unavailable — record the blocker and keep the card open.

Other rules:
- Mock-only MVP: synthetic data, isolated tests, no production writes, no real customer messages, no secrets. Never touch the P01 real-Kimia gate, Ganjineh live integration, or unapproved policy.
- Do not implement any card whose status is blocked-* or deferred, and never invent values for an open OI/conflict (C-01..C-12, OI-01..OI-27). If blocked, ask the single question on the card and stop.
- Preserve existing invariants: integer IRR, explicit toman display, string IDs retaining zeros, Asia/Tehran dates, fixed 18:00 cutoff until OI-01 is answered, independent Telegram approval for sensitive actions, append-only audit, capacity/duplicate/uncertainty guards, current 6-field summary allowlist until C-01 is answered.
- Add tests/UI/scenarios; run `dotnet build server/GoldSettle.csproj --nologo`, the full `dotnet test tests/GoldSettle.Tests/GoldSettle.Tests.csproj` (with disposable PG and OCR env when relevant), `cd web && npm ci && npm run build` if web changed, and affected UI scripts. Then stage intended files and run `python scripts/code_graph.py` followed by `python scripts/code_graph.py --check`; record source SHA256, nodes/edges and impact. Never commit graphify-out or fixtures.
- Finish the ONE card: write the Persian handoff (tasks/HANDOFF.md format, real command output, expected vs observed, rollback path), update docs/review/discovery-v0.9/progress.json (card status, gate statuses, evidence, commitSha), commit implementation + E2E tests + handoff + tracker together as `Dxx: <message>`. Do not push unless authorized. Do not start a second card. Report the card ID, gates, branch/SHA, blockers, and stop.
```

## Notes for the owner

- If you only want to start something before answering the full decision sheet: fill section C of `OWNER-DECISIONS.md` and approve **D11** (it uses only existing data and changes no policy).
- Every other card stays blocked until its listed OI/conflict rows in `OWNER-DECISIONS.md` are filled.
- The plan explicitly forbids changing the 32-card MVP tracker (`progress.json`) or the staged UX-B3 work.
