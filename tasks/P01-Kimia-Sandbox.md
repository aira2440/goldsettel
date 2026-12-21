# P01 • اتصال واقعی کیمیا در فاز پس از MVP
GoldSettle v2 | Original pages 12,13,19,22 | Owner یکپارچه‌سازی + حسابدار | Estimate 4-9 person-days

Work as the implementation engineer on the existing GoldSettle .NET 10 and React pilot. This card is standalone with the actual repository and its prerequisites. No prior chat or sibling prompt is required. Cite PDF pages if supplied. Later owner decisions below override conflicting original examples. Never infer additional business policy. If a necessary input is missing, ask one focused question and complete unblocked work using isolated fixtures. Do not fabricate endpoints, data or test success.

Inspect the actual checkout and test projects first. Baseline paths are relative to the project root (or source/ in the distributed package). If functionality already exists, test it before changing it. Preserve unrelated work, local config precedence, existing Persian RTL UX and public contracts unless a stricter guard is required. Propose the smallest diff and implement this card only. Do not perform a full rewrite, framework migration or adjacent tasks. Before editing record commit, relevant callers and observable baseline. For a missing prerequisite use a test double only in tests, mark integration blocked and do not ship a bypass.

## Phase and authorization
Status: blocked (external prerequisites missing). This is a separate post-MVP task outside progress.json and its automatic selector. Requires completed MVP S26, separately authorized isolated vendor access, the versioned contract and evidence specified in handoffs/S23.md. Owner decision 2026-12-21: real Kimia integration deferred. Retain all original sandbox criteria below. Do not enable production posting or replay mock transactions into Kimia. Run separate fake and sandbox reports and revisit deployment/restore, integrated acceptance and release gates with real sandbox evidence before requesting explicit production authorization. No automatic activation.

## 1. Goal and entry points
Implement a sandbox adapter only if the external black-box contract and test access are supplied. Validate normalized units, due dates, opaque references, readback, changes and correction outcomes. Do not model accounting internals. Otherwise deliver the adapter contract tests and a precise blocked report.

Inspect adapter boundary + external contract tests. Adapt names to the actual repository. Proposed interfaces are internal design guidance.

## 2. Prerequisite contracts to verify
- S04 • بررسی اتصال‌های بیرونی — Use the S03 surface to specify request/response examples and outcome matrix per connector. Record evidence date, environment, unsupported vs unknown, ownership and migration options for existing groups.
- S18B • ثبت عدم واریز پایا و ساتنا — ReportNonPayment(paymentId,expectedVersion,evidence,reason,key). Before posting block new submission. In-flight or partial → lookup and reconcile. Verified → automatic correction with no second approval using stable key. Verify outcome then recompute net balance and remaining obligation once. No new reservation or reopening by default.

## 3. Implementation and data contract
Translate only documented external outcomes to S03 types. Require a queryable reference, verified pair status, supported correction and freshness semantics. No chart of accounts, vendor journal schema or direct database access in GoldSettle.

## 4. Impact on existing features and migration
S18 and S18B use unchanged ports. Never relabel fake entries real. Report missing capabilities and use isolated samples until authorized sandbox access.

Consumers to protect — S25. Check all callers for bypass paths and stale data. If a consumer is not yet built, provide a contract fixture for it.

## 5. Acceptance tests
1. Show redacted proof for any real sandbox checks.
1. Test incomplete result, recovery and change reconciliation.
1. Never claim real verification from mock output.
1. Same behavioral suite runs for fake and sandbox with separate reports.
1. Ambiguous success prevents retry.
1. Unsupported correction remains a locked reconciliation case.
1. No vendor interface means blocked, not simulated success.

## 6. Linked product scenarios
- AC09 | قطع پس از ثبت اول پیش از پاسخ → استعلام با کلید قبلی، تکمیل فقط سند دوم، بدون سند سوم
- AC23 | قطع پاسخ سرویس با دو مرجع خارجی → بازیابی با کلید پایدار بدون شناخت ساختار داخلی اسناد

## 7. Rollback
Disable adapter, freeze financial commands, reconcile outstanding vendor keys. Never replay external work through fake.

## 8. Shared business constraints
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