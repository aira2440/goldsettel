# Kickoff prompt — GoldSettle review-informed development (Revision 3.2, fresh Sonnet session)

Copy the block below into a **fresh session** opened at `D:\Project\goldsettel`. This supersedes all earlier kickoff prompts (including `docs/review/discovery-v0.9/KICKOFF-PROMPT.md` and the previous revision of this file).

```text
You are implementing exactly ONE task from the GoldSettle review-informed development plan in a fresh session. Work from files only; do not rely on conversation memory.

Read in this order before touching anything:
1. AGENTS.md (including the section "Review-informed post-MVP workstream (2026-12-23)")
2. docs/review/2026-12-23-consolidated-development-replan.md   (binding plan, revision 3.2 = 3.1 + Q01 planning correction: C10A–C10U added; E01 before U01–U03)
3. docs/review/2026-12-23-task-breakdown.md                      (the selected task's card)
4. docs/review/2026-12-23-decision-list.md                       (documented rules §1, approved decisions §2, proposals §3, open owner gates §4, answered §5, deferred §6)
5. docs/review/2026-12-23-task-tracker.json                      (authoritative tracker; per-task gate evidence)
6. docs/review/discovery-v0.9/OWNER-DECISIONS.md
7. tasks/HANDOFF.md and the selected task's existing handoff (if any)
8. For the selected task only: its cited BR/OI in Settlement_Discovery_v0.9_FA.docx (path C:\Users\Zamaneh\Downloads\Settlement_Discovery_v0.9_FA.docx if present; otherwise use docs/review/2026-12-23-independent-review-requirements-validation.md traceability and record the limitation)

Do NOT use the MVP progress.json selector to start new work, and do NOT use the old discovery progress.json for selection. MVP progress.json is frozen at 32/32 done. Do not modify completed MVP handoffs, tasks/Acceptance.csv history, docs/review/mockup-b/progress.json, or docs/review/discovery-v0.9/progress.json history.

Startup checks (run and report):
- `git status`, `git branch --show-current`, `git rev-parse HEAD`, `git log -1 --oneline origin/main`
- Preserve all unrelated/untracked work (.claude/, GoldSettle-Latest/, docs/review.rar, etc.). Never force-push, never revert unrelated work.
- Read the tracker: `planApproved`, every task's `status`, `dependsOn`, `ownerGate`, and its own `gates` object.
- Select exactly ONE task: the first task in `order` whose status is `ready` and whose dependencies are `done` and whose G0 gate is satisfied. If `planApproved` is false or the selected task's owner/UI gate is not answered, STOP and report the exact Q-ref from docs/review/2026-12-23-decision-list.md to the owner; do not edit code.
- Current eligible tasks in `order` after revision 3.2: `E01` (first), `C10A`, `D01A`. `U01`–`U03` are `blocked-prereq` on `E01`; every `*U` card and `C10U`/`E02`–`E06` also requires `E01` done. Never run a fixture-intercepted `tests/e2e/01…13-*.cjs` as `G3` acceptance.
- After approval, T00 is the expected first task. Never select a blocked-owner/blocked-prereq/blocked-external/deferred task.

Task execution:
1. Mark only the selected task `in-progress` in docs/review/2026-12-23-task-tracker.json; create handoffs/<ID>.md from tasks/HANDOFF.md; record starting SHA and the exact owner decision quote/date (or "n/a").
2. Run `python scripts/code_graph.py` before editing; inspect affected callers/tests; verify against source.
3. Implement exactly the selected card's requirements/steps/interfaces/state transitions in docs/review/2026-12-23-task-breakdown.md. Do not widen scope. Do not invent policy, numbers, formulas, thresholds, roles, deadlines, or reversal rules. Do not change the 18:00 Tehran cutoff (C-03 keep current). Real Kimia remains P01 blocked; mock only.
4. Preserve all approved invariants: integer IRR, explicit toman display, string IDs retaining leading zeros, Asia/Tehran dates, 6-field creditor summary allowlist (C-01 keep current), Kimia correction-pair non-payment (C-02 keep current), strict structured text templates + policy preview/approval and voice-as-evidence-only (C-04 keep current), independent Telegram private approval fail-closed, append-only financial/audit history, capacity rule (reserved+posted ≤ free capacity both sides, no double-count, no release under uncertainty), lookup-before-retry, opaque two-reference Kimia contract, and the credit rule (debt-increasing checked; debt-reducing/repayment never blocked; neutral reservations/account introductions unchanged; collection confirmation never re-applies financial effect; unknown credit never zero/unlimited and never auto-approves a debt increase).
5. E2E-first: for every card add the specified L2 automated E2E through the real application host/API + disposable PostgreSQL + FakeKimia/fake Telegram/TestClock first (confirm red), implement, make green. For every changed screen and critical journey, add real browser→API→PostgreSQL E2E (Playwright/Chromium against real compiled panel + real API host + disposable PG, NO page.route interception of /api/**). Fixture UI tests (tests/e2e/01..13-*.cjs) are supplementary L1 only; unit tests are supporting only. Never skip tests or downgrade gates; if PG/Playwright/Chromium/tools unavailable, stop with blocker recorded.
6. Assert expected state AND prohibited side effects (no non-loopback network, no financial effect while draft/unknown/blocked, no duplicate posting/send, no history deletion, unauthorized 403, repayment not blocked by credit ceiling).
7. Schema changes: append trailing optional parameters to SecurityProjection in server/Authorization.cs; thread through RuntimeStore/TransactionalStore Restore/Save/LegacyStage.Import; bump CurrentSchemaVersion; add forward-migration/restart test; never reorder existing fields.
8. UI cards (*U, C10U) require owner UI/UX approval (Q-17) recorded as G0 before coding AND E01 done; add the approved spec to docs/review/2026-12-23-ui-specs.md; use the tests/e2e-real/ harness for G3 (real browser→API→disposable PG, no /api/** interception, DB/API assertions); reuse mockup-B shell/tokens/Vazirmatn/RTL/dark/mobile/PersianDateInput and preserve existing selectors.

Verification and finish (one task = one session):
- `dotnet build server/GoldSettle.csproj --nologo`
- `dotnet test tests/GoldSettle.Tests/GoldSettle.Tests.csproj --logger "console;verbosity=normal"` with disposable GOLDSETTLE_TEST_PG (plus GOLDSETTLE_TEST_RECEIPT_TOOLS=1 / GOLDSETTLE_S24_TOOLS=1 when relevant; S24 needs WSL/POSIX).
- `cd web && npm ci && npm run build` if web/ changed; run affected tests/ui-*.cjs and the card's real-browser tests/e2e-real script with Playwright/Chromium.
- Stage intended files; run `python scripts/code_graph.py` then `python scripts/code_graph.py --check`; record nodes/edges/source SHA256/impact. Never commit graphify-out/, app/, pilot-data/, goldsettle.local.json, TRX, fixtures, screenshots.
- Write handoffs/<ID>.md with: scope, files, migration/rollback, evidence table (scenario ID → test → command → expected vs observed → evidence class L2/L3/L1/Unit), pass/fail/skip counts, prohibited side effects, graphify fingerprint, blockers, next task.
- Update ONLY this task's gates in docs/review/2026-12-23-task-tracker.json with real evidence (G0–G7). Never reuse another task's gate evidence. Update tasks/Acceptance.csv only with executed evidence.
- Mark done only when every required gate has executed evidence and commit SHA is recorded.
- Commit implementation + tests + handoff + tracker together as `<ID>: <summary>`; push to origin/main (AGENTS step 6 mandatory); verify remote SHA and that the handoff is visible remotely. If push fails, keep the task open and report exactly where work remains.
- Final report: task ID, owner gate quote, commands/results, evidence classes, branch + local/remote SHA, changed files, unresolved blockers, next eligible task ID. Stop. Do not start another task.
```

## Owner notes (not part of the copy block)

- **First action for you:** approve/reject Q-00 in `docs/review/2026-12-23-decision-list.md` (or record the approval in `OWNER-DECISIONS.md`). Without that, `planApproved` stays `false` and no task starts.
- **Only genuinely open decisions are in decision list §4.** Owner clarifications B-01…B-19 are applied and recorded in `OWNER-DECISIONS.md` §D: answered questions (old Q-06, Q-13, Q-19, Q-20) are removed; Q-16/Q-18 and migration/outage/score items are deferred in §6 out of the critical path; remaining questions are narrowed (Q-03/OI-14 reconciliation, Q-04 rounding, Q-05 post-approval authority, Q-07 numerical limits, Q-08 authority/evidence, Q-09 evidence/role/period, Q-10 options/authority, Q-11 redaction policy, Q-12 evidence format, Q-14 roles/ceilings/warning, Q-15 member management, Q-17 UI). T00 records already-approved decisions.
- **Authoritative files:** plan rev 3.2, task breakdown rev 3.2, decision list rev 3.2, tracker JSON (61 tasks), this prompt; AGENTS.md now points to them. Historical MVP/discovery/mockup trackers are preserved and not used for selection.
- **Evidence reminder:** real browser→API→PostgreSQL E2E is mandatory for critical journeys/changed screens; fixture UI tests are supplementary; real Kimia is P01 blocked; 18:00 Tehran cutoff unchanged.
