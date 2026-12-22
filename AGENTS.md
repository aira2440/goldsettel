# GoldSettle — one task per session

A request such as «برو از آخرین نقطه توسعه را ادامه بده» means execute this protocol. Do not rely on conversation memory. The user opens one session per task and keeps that session until the task is complete.

1. Inspect the latest remote main, current branch, dirty files, recent handoffs and any unmerged task work. Preserve unrelated work. If a task branch or PR is already in progress, resume it before selecting a fresh card. Never duplicate a task or force-push. If a completed PR awaits merge, report that state instead of starting another card.
2. Read progress.json, run `node scripts/next.mjs` and select exactly one card. With GitHub-only access read the JSON directly. Prefer the single active or blocked task, otherwise the first todo whose requires are done. If all are done, stop. The CSV backlog is a planning snapshot only. Read tasks/00-START.md, the selected tasks/Sxx.md, relevant acceptance rows and prerequisite handoffs. The original confidential PDF is intentionally excluded. The v2 cards contain the owner decisions. Do not invent missing policy.
3. Reconcile card assumptions with current code. State task ID, scope and checks in Persian. Mark only that task active and initialize handoffs/Sxx.md from tasks/HANDOFF.md. Record the starting Git SHA. Keep the same task through all follow-ups in this session. A later request to continue in this same session must not silently open the next task.
4. Implement and verify the card, including previous feature regressions. Use synthetic data, mock Kimia and isolated tests. Never publish secrets, private config, receipts or customer data. No production writes or real customer messages. Document discoveries instead of rewriting working code. No test run means no claimed test success.
5. Keep a recoverable checkpoint. Record completed work, exact outstanding step, tests and results, blockers, changes, rollback and paths in the handoff. If blocked mark blocked, ask a specific question and resume the same task when resolved. Do not skip ahead. On success mark done only with evidence for all required criteria. For linked scenarios requiring later cards, document the tested local contract and explicitly defer integrated proof to S25. Update applicable rows in tasks/Acceptance.csv only with evidence. Run the selector again to validate state. Its output is for the next session only.
6. Commit implementation, handoff and progress together with the task ID. Push is mandatory at the end of every task: commit and push the task's work (including handoff/tracker) to the authorized project branch, respecting branch protections and existing review workflow. Never leave completed task work only local. If push or merge is unavailable, state precisely where changes remain and how to resume; resume the push before closing the task. Verify the remote SHA and ensure the handoff is visible. If push or merge is unavailable, state precisely where changes remain and how to resume. Never claim the next session can see local-only changes. Report the task ID, evidence, current branch and SHA, unresolved items and next eligible ID in Persian. Stop. Only a fresh session starts the next task.

## Owner-approved MVP scope (2026-12-21)
The selector and `progress.json` cover the mock-only MVP. Real Kimia integration and external acceptance remain blocked under `tasks/P01-Kimia-Sandbox.md` and require separate authorization after MVP. Complete S24–S26 against the mock scope without passing unexecuted external scenarios or enabling real financial operations. When the 32 MVP cards are done, stop and report remaining external gates. Other blocked MVP work must still be resolved before proceeding.

## Owner-approved S25 acceptance scope

The owner requested final acceptance without load testing. S25 retains AC01–AC25, functional concurrency, the Tehran cutoff boundary, outage and replay, security and financial safety, and applicable regressions. Load, stress, throughput, peak-volume and performance benchmarks are deferred and unverified. P01 and S26 remain separate gates.

## Graphify for every coding session
Before editing code, run `python scripts/code_graph.py` from the repository root.
Use the report and symbol queries in [.codex/skills/graphify/SKILL.md](.codex/skills/graphify/SKILL.md)
to identify affected callers and regression tests. Verify findings against actual source.
After the final source edit and tests, stage all intended new and modified code,
including tests. Run `python scripts/code_graph.py` again, then
`python scripts/code_graph.py --check` before marking the task done. Repeat after any
later source edit, merge or rebase. Verify the commit matches the indexed sources.
Record the final source fingerprint, node/edge counts and impact in the handoff.
If regeneration or verification fails, keep the coding task open, record the
blocker and retry on the same task. Manual inspection cannot certify freshness.
Never commit graphify-out or private data. Documentation-only edits do not
require regeneration. Never skip tests or change task order.
