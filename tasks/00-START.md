# GoldSettle • Sol 6 • v2
Use this pack instead of v1. Hand the actual repo plus ONE numbered Markdown file to a fresh session. Attach the original specification only if permitted. No private local config or customer data. Every card repeats its governing rules. If the code differs, report the delta. Never implement an unapproved proposal as production policy.

Start S01 and S02 as baseline and regression checks. Telegram intake is owner-confirmed. For early message understanding, merge S05, S06 and S07 prerequisites then S08. Review S08 before broadening scope. S03 is independent after S01. S04, S11 and S23 do not block the mock pilot. For the two-group demo run all dependencies through S19 including S16A, S17A and S18B. Independent execution means no hidden conversational context, not independence from earlier code. Isolate worktrees and serialize shared migrations. Require regression evidence and review before merge.

## Owner-approved scope update (2026-12-21)

`progress.json` tracks the 32 mock-only MVP cards. S23 local contract verification is complete on recorded evidence. [P01-Kimia-Sandbox.md](P01-Kimia-Sandbox.md) is a separate post-MVP card, blocked pending authorized vendor contract and isolated sandbox access. Do not select P01 automatically or declare real Kimia ready. S24–S26 retain their MVP criteria and use mock Kimia. S25/S26 preserve external gaps and production gates. The owner waived S25 load, stress, throughput, peak-volume and performance benchmarks. Keep those checks deferred and unverified. Functional final acceptance, including concurrency correctness, cutoff, outage and replay, remains required.

- Telegram intake works per owner. Receiving, interpreting, validating and posting are distinct. No prefix for ordinary messages. One stable chat maps to one Kimia customer. That customer can pay or receive per obligation. Never merge payer, introducer, actual depositor and account owner by name. Restrict changes to authorized actors.
- Use integer IRR, explicit toman display, string IDs retaining zeros and original evidence. Use Asia/Tehran dates. Ollama configuration example qwen3.5:4b on 12434 is local and configurable. AI supplies evidence only. No AI authorization, fabricated digits, recipient selection or financial side effects.
- At exactly 18:00 Tehran bank time hold the payment in a durable cross-day case until authorized disposition. No ordinary effects meanwhile. Bank time is distinct from message and processing times. After actual closure use a separate extra ledger. Earlier payment submitted late goes to review. Never guess missing times or holiday rules.
- Missing depositor name requires manual completion with evidence AND explicit human confirmation before acceptance. Keep the original missing value. Use explicit tracking as a string. Use approved bank, method, form and version rules. For an unmapped form a complete bank reference or transaction ID may substitute only after explicit human approval for this specific slip. Store source, label, approver, time and version. Never generalize the exception. No raw form number, guessed digit or generic length rule.
- Pending PAYA and SATNA count as paid if all other controls pass. Independent bank collection is distinct. An operator can report non-payment later. Keep original history, protect against duplicate corrections and distinguish a report from a verified reversal.
- Splitting overpayments is allowed with authorized approval and recorded basis. Ordinary + extra = gross. Only the approved ordinary amount can post normally. Time restrictions take precedence. No general automatic posting amount cap. Preserve available balance, per-request limits, authorization and duplicate checks. No invented credit formula or score.
- Kimia is a black box. Use a fake by default. Only rely on documented external outcomes, operation keys, normalized amount/parties and two opaque references. No internal journal construction. Verify both before success, query before retry and lock on uncertainty. Never transfer funds.
- The other group receives a summary only. Never forward the original image, file, chat, identity, raw text or account details. Delivery retry cannot trigger accounting.
- Owner-approved summary allowlist ONLY: instruction ID, amount with explicit unit, bank transaction time, accurate status, bank and full validated tracking code (keep leading zeros). A one-slip substitute retains its real label. Recheck authorized recipient before delivery. No original media. Pending settlement must not be described as independently bank-confirmed.
- Owner decision: an authorized operator recording non-payment triggers automatic financial correction of a verified PAYA/SATNA posting, without a second approval. Persist an immutable event and correction job atomically. Use a stable key, query uncertain outcomes before retry, verify the external outcome before updating net amounts once. Preserve all history. Unavailable or unverifiable correction stays visibly unresolved. No blind local reversal.


## Verification and handoff
- Turn each acceptance statement into an executable test with deterministic setup, action and expected state or a reproducible checklist for external/manual checks. Capture both side effects and prohibited effects. Follow existing test conventions. Use a disposable store and fake clock/transport. No live sends, production writes, private data, secret logging or external model uploads.
- From the actual project root run dotnet build server/GoldSettle.csproj, dotnet test on the relevant test projects and the applicable React build (npm ci then npm run build inside web when a lockfile exists). Discover equivalent paths if needed. No test project or zero tests is not a pass. Add regression tests for changed behavior. Verify current and prior consumers of changed DTOs.
- For schema changes include forward migration, dry run on a copy, row/count reconciliation, compatibility and safe recovery. Gate dispatch during cutover. For non-schema work explicitly state no migration. Stop writes and reconcile if previous code would bypass a new guard.
- Deliver a Persian handoff with changed paths, migration steps, actual commands, pass/fail/skipped counts, expected versus observed results, remaining risks, rollback rehearsal and downstream contract changes. Separate fake, sandbox, owner-reported and directly observed evidence. Never start another task.


## Settlement Discovery v0.9 reconciliation (2026-12-22, post-MVP planning)

`Settlement_Discovery_v0.9_FA.docx` (draft for owner review) was compared with the implementation and this plan. The **32 MVP cards in `progress.json` are unchanged** — S26 remains the next MVP card and P01 remains blocked. Discovery gaps and conflicts are tracked separately in:

- `docs/review/2026-12-22-discovery-v0.9-gap-analysis.md` — chapter/BR-01…BR-24/OI-01…OI-27 matrix and conflicts C-01…C-12;
- `docs/review/2026-12-22-discovery-v0.9-sonnet-replan.md` — Sonnet-ready decision-gated cards D00…D14;
- `docs/review/discovery-v0.9/progress.json` — separate tracker; only D11 is `ready`, the rest are blocked/deferred;
- `docs/review/discovery-v0.9/OWNER-DECISIONS.md` — Gate D00; a blocked card cannot start until its OI/conflict is answered.

Verification priority for this workstream: **automated end-to-end testing over unit testing** — real host/API + disposable PostgreSQL + mock Kimia + fake Telegram/clock + Playwright UI for changed screens; unit tests are supporting evidence only. Do not start a blocked card and do not reuse the MVP selector for this workstream.
