# OCR-02 — S11 evaluator v2 extension (prep) (revision 4.8, owner approval 2026-12-30 §AA)

- **Task / revision / owner gate:** `OCR-02` — preparatory card, status `ready`, `preparatory: true`, wave W0, `parallelClass: PARALLEL-SAFE`, resource `ocr-prep-eval`. Revision 4.8 APPROVED WITH CONDITIONS 2026-12-30 (`OWNER-DECISIONS.md` §AA; tracker rev 4.8 `revisionApproval` approved, `requiredFor` includes `OCR-02`). Owner gate: local/private tooling only; no product code, no tracker or application DB edit, no private data committed; parallel start only with runtime concurrency preflight ALLOW after V10 merged (V10-MERGED checkpoint reached). Model/effort: `claude-sonnet-5-6` / medium. Mock-only; P01 real Kimia blocked; 18:00 Tehran cutoff unchanged; no real receipts, no external/paid calls, no network.
- **Checkout / starting point:** isolated worktree `D:/Project/goldsettel-wt/OCR-02`, branch `plan/rev4.8/OCR-02`, starting SHA `6ed238cb18af63f6cd4f6da4637c00b64b5ef1c3`. Implementation commit `5db3b0a991ce68a1dad5f8a145f1ef9dc15511eb` (parent `6ed238c`; only `scripts/receipt_eval.py` and `tests/test_receipt_eval.py`). Handoff commit `bcdab8dd9cf6caf2bdbd2fb4623c3b54120d9618` (parent `5db3b0a`; only `handoffs/OCR-02.md`); a docs-only SHA-record commit follows this line. Unrelated untracked `.claude/` (local memory) preserved, never staged. No tracker edit, no merge, no push in this lane (steward role not assigned; branch left local for steward integration).

## concurrencyPreflight

Run first, read-only, before any edit/build/test (bootstrap-only rule). Orchestrator acquired genuine PID lease via V10; own lease verified active and decision ALLOW before work began.

- `node scripts/concurrency-check.mjs --task OCR-02 --lane B --branch plan/rev4.8/OCR-02 --json` → **ALLOW**, exit 0: `task OCR-02`, `status ready`, `wave W0`, `parallelClass PARALLEL-SAFE`, `resources ["ocr-prep-eval"]`, `requiredLocks ["ocr-prep-eval"]`, `ownedPaths ["scripts/receipt_eval.py","tests/test_receipt_eval.py"]`, checkpoints `V10-MERGED reached true`, `blockers []`, warning `own lease active (resource ocr-prep-eval held by task OCR-02 lane B branch plan/rev4.8/OCR-02 pid 22940)`. Evidence: `%TEMP%/gs-evidence/B/OCR-02/ocr02-prep-20261231/preflight.json`.
- `node scripts/concurrency-check.mjs status` → active leases: own `ocr-prep-eval` task=OCR-02 lane=B branch=plan/rev4.8/OCR-02 pid=22940 ttl=3600; other lanes disjoint: `task:OCR-01` (OCR-01 lane C, no shared resource/file), `telegram-owners` (C11H lane A, no shared resource/file).
- Own lease PID 22940 confirmed alive in this session; heartbeat refreshed with `node scripts/concurrency-check.mjs heartbeat --task OCR-02 --lane B --branch plan/rev4.8/OCR-02 --pid 22940 --ttl-seconds 3600 --json` (last recorded heartbeat expiry `2026-12-30T22:31:25.425Z`, ttl 3600). Evidence: `.../heartbeat.json`. Lease is retained for the steward handover; not released by this lane.
- File ownership: only declared owned files `scripts/receipt_eval.py` (additive) and `tests/test_receipt_eval.py` modified; no overlap with OCR-01/C11H resources (`ocr-prep-eval` exclusive to this lane).
- DB / schema / ports: no DB connection, no schema change, no application DB (`goldsettle_stage_local` untouched), no server/app/UI/backend suite/L3-real round started; no ports bound; `server/`, `web/`, `tests/GoldSettle.Tests/`, tracker untouched (`git diff 6ed238c..5db3b0a -- server web progress.json docs` empty).
- Decision: **ALLOW — work performed only after active own lease and ALLOW were observed**.

## Scope and changed files

| File | Change |
|---|---|
| `scripts/receipt_eval.py` | Additive v2 metrics + optional per-row `confidence` validation + `bank_form_quality` rollup. Existing `evaluate`/`summarize`/`synthetic` contract, existing JSON keys/values, tune/test split by payment, duplicate-key rejection, row validation and BLOCKED rule (unsupported auto in tune/test, false accept) unchanged. |
| `tests/test_receipt_eval.py` | All 9 existing tests untouched; appended `ReceiptEvaluationV2` with 11 new synthetic-fixture tests (total 20). |
| `handoffs/OCR-02.md` (this file) | Redacted handoff (docs only). |

No other file touched; no product code, no tracker, no application DB, no images/labels/private data. No new dependency; Node/Python stdlib only; Python 3.14.6.

## Additive contract implemented (v2)

Definitions are deterministic and denominator-explicit (null when denominator is 0); every new metric is also computed per stratum (`strata` and `bank_form_quality`).

- **Per-field exact accuracy:** `field_exact {field: count}`, `field_exact_rate {field: exact/n}` for `tracking`/`amount`/`unit` (exact string equality `truth == prediction.get(field)`; missing/empty prediction is non-exact).
- **Non-abstained precision:** `field_non_abstained {field: count}` (prediction value not `None`/`''`), `field_precision {field: exact/non_abstained}` (denominator = non-abstained predictions; `null` if none).
- **Coverage:** `field_coverage {field: non_abstained/n}`; `receipt_coverage` / `receipt_coverage_rate` (all three fields present / n).
- **Receipt-level correctness:** `receipt_fields_exact` / `receipt_fields_exact_rate` (all three fields exactly correct); `receipt_correct` / `receipt_correct_rate` (existing `correct()`: supported, eligible, not duplicate, all fields exact).
- **Confidence bins/ECE:** optional row field `confidence: {tracking, amount, unit}` — each a finite number in `[0, 1]` (bool/string/NaN/out-of-range/missing/extra keys rejected as row error). `confidence_n` = rows carrying confidence; `field_ece {field: value|null}`, `field_confidence_bins {field: [{bin, lower, upper, n, mean_confidence, accuracy, gap}]}`; receipt confidence = **min** over the three field confidences (weakest-link, OCR plan §7.4), calibrated against all-fields-exact: `receipt_ece`, `receipt_confidence_bins`. 10 equal-width bins `[0,0.1) … [0.9,1.0]` (index = `min(int(conf*10), 9)`); ECE = `sum_bin n_bin*|accuracy-mean_confidence| / confidence_n`. Rows without confidence are excluded and recorded via denominators; missing confidence does not weaken existing fields.
- **Manual-review rate:** `manual_review` (non-`auto` decisions: review/duplicate/reject) and `manual_review_rate` = manual_review/n; existing `referrals`/`referral_rate` (review-only) unchanged.
- **p50/p95 with denominators:** new `p50_ms`, `p50_n` (nearest-rank on `queue_ms+read_ms`, test rows); existing `p95_ms`, `p95_n` unchanged (`p50_n == p95_n == n`).
- **Strata:** existing `strata` (bank × form × quality × channel, unchanged keys) now also carries all new metrics; new additive top-level `bank_form_quality` list (bank × form × quality rollup across channels) with the same summary keys.
- **Duplication-group leakage:** payment remains the duplicate-group key; existing split-by-payment leakage rejection (`split` mismatch for same payment raises row error) and duplicate sample-id rejection unchanged and covered by tests, including with confidence present.
- **Existing JSON contract / BLOCKED rule:** top-level keys remain `source,status,input,overall,strata` plus additive `bank_form_quality`; `input` unchanged (`{tune,test,unsupported_auto}` exact equality); status `BLOCKED` on any unsupported auto (both splits) or any false accept; CLI exits 2 on BLOCKED, 1 on malformed input with no stdout; duplicate JSON key rejection unchanged. Old-vs-new comparison on synthetic CLI output: all 20 pre-existing `overall` keys and all 3 pre-existing strata rows identical.

## G0–G7 gate evidence

| Gate | Status | Evidence (commands, observed results) |
|---|---|---|
| G0 owner/UI gate | pass (recorded) | Preparatory card authorized by revision 4.8 APPROVED WITH CONDITIONS 2026-12-30 §AA (owner Alireza quote; `OWNER-DECISIONS.md` §AA; tracker `OCR-02.ownerGate`); no separate UI/owner gate; runtime preflight ALLOW + `ocr-prep-eval` lease active before work. |
| G1 build | n/a (recorded) | Interpreted Python tool, no compile/publish step. Syntax verified: `python -B -c "ast.parse(...)"` on both files → `ast syntax OK`; tests import module successfully. |
| G2 L2 focused | pass | `python -B -m unittest tests.test_receipt_eval -v` → **Ran 20 tests, 20 passed, 0 failed, 0 skipped, exit 0** (9 existing `ReceiptEvaluation` tests unchanged + 11 new `ReceiptEvaluationV2`). Local offline evaluator: no host API/PostgreSQL required by this card (n/a for DB/server mode). Evidence `.../unittest.log`. |
| G3 real browser→API→PostgreSQL E2E | n/a (recorded) | No screen, journey, API or DB changed; local prep tool only. |
| G4 regression | pass | Existing 9 tests byte-unchanged in `tests/test_receipt_eval.py` diff (only appended lines) and all pass; full file 20/20. Backward compatibility: old (`git show 6ed238c:scripts/receipt_eval.py`) vs new synthetic CLI JSON — `status/source/input` and all 20 existing `overall` keys + 3 strata rows identical (`.../cli-synthetic-old.json` vs `.../cli-synthetic.json`). Scope check: `git diff --stat 6ed238c..5db3b0a` = only `scripts/receipt_eval.py` (+98/-8, additive behavior) and `tests/test_receipt_eval.py` (+183); no other paths. |
| G5 graphify | pass | Pre-edit `python scripts/code_graph.py`: 3598 nodes, 15878 edges, 111 communities (172 files). After final source edit, staged and rebuilt: `python scripts/code_graph.py` → **3614 nodes, 15915 edges, 111 communities** (`.../graphify.log`); `python scripts/code_graph.py --check` → exit 0, **Graphify current: 172 files, source SHA256 `1f43cb8082f6e83b6e5ddbffe5e63602a53220fdd1ec0e214a6a7da6cf4b0db0`** (`.../graphify-check.log`; manifest matches outputs `GRAPH_REPORT.md`, `graph.html`, `graph.json`; graphify-out gitignored, never committed). Impact: only `tests/test_receipt_eval.py` imports `scripts.receipt_eval` (`evaluate`, `synthetic`) and CLI subprocess; `git grep receipt_eval` shows no runtime caller (S11 handoff notes contract file only); graph nodes: `confidence_summary()`, `evaluate()`, `summarize()`, `ReceiptEvaluation`/`ReceiptEvaluationV2`. |
| G6 synthetic/mock safety | pass | Synthetic fixtures only (`synthetic()` + synthetic rows built in tests from synthetic base); no private receipts/labels/chat paths or values; aggregate-only JSON output; no network, no paid calls, no external transfer, no tool installs, no GPU, no DB, no server/UI/backend/L3 round. No secrets/paths committed; `git show --stat 5db3b0a` contains only the two declared code/test files. Evidence run id `ocr02-prep-20261231` (`%TEMP%/gs-evidence/B/OCR-02/ocr02-prep-20261231/`). |
| G7 handoff + commit + push | partial (local commit done; push deferred by role) | Implementation committed locally `5db3b0a` on `plan/rev4.8/OCR-02`; handoff commit follows (docs only). Tracker NOT edited, NOT pushed, NOT merged on this instruction (steward role not yet assigned). Remaining for steward: rebase/merge branch, update tracker `OCR-02` status/gates/commitSha, push to `origin/main`, verify remote SHA; if push/merge requires steward, this handoff and branch remain local until then. |

## Commands and observed outputs (final Phase B)

- `node scripts/concurrency-check.mjs --task OCR-02 --lane B --branch plan/rev4.8/OCR-02 --json` → exit 0, `decision: ALLOW` (see concurrencyPreflight).
- `node scripts/concurrency-check.mjs status` → 3 active leases (own `ocr-prep-eval` + disjoint OCR-01/C11H).
- `python --version` → Python 3.14.6.
- `python -B -m unittest tests.test_receipt_eval -v` → 20 tests, 20 pass, 0 fail, 0 skip, exit 0.
- `python -B scripts/receipt_eval.py` → exit 0, `source=synthetic`, `status=MEASURED`, `input={tune:1,test:3,unsupported_auto:0}`, 40 `overall` keys (20 existing + 20 new), 3 `strata`, 3 `bank_form_quality`; CLI synthetic smoke verified v2 metrics (`p50_ms=180`, `receipt_correct=1`, `manual_review=2`, `confidence_n=3`, `field_ece.tracking=0.2`, `receipt_ece=0.2`).
- Local blocked fixture (`supported=false`, synthetic, temp file outside repo): `python -B scripts/receipt_eval.py <temp>/ocr02-blocked-input.json` → exit 2, `source=local`, `status=BLOCKED`, `false_accept=1`, `input={tune:0,test:1,unsupported_auto:1}` (BLOCKED rule unchanged).
- Old-vs-new contract comparison → `existing keys identical: overall 20 keys; strata 3`; new keys listed additive only; top-level adds `bank_form_quality`.
- `python scripts/code_graph.py --check` → exit 0, 172 files, source SHA256 `1f43cb8082f6e83b6e5ddbffe5e63602a53220fdd1ec0e214a6a7da6cf4b0db0`.

## Test IDs (20 total; 9 existing unchanged + 11 new)

| ID | Setup | Expected | Observed | Status |
|---|---|---|---|---|
| Existing 9 (`test_denominators`, `test_strata_keep_bank_form_channel_and_quality_separate`, `test_no_held_out_data`, `test_leakage_and_duplicate_sample_ids`, `test_critical`, `test_unsupported_automatic_decision_blocks_in_both_splits`, `test_missing_fields_and_confusion_counts`, `test_input_integrity`, `test_cli_contract_for_s25`) | unchanged | pass unchanged | pass | pass |
| V2 field accuracy/precision/coverage | 3 synthetic rows with missing/wrong fields | exact/non-abstained/precision/coverage + receipt correctness/coverage | as asserted | pass |
| V2 abstention denominators | all fields abstained except one | `field_precision=None` when denominator 0, coverage 0.0 | as asserted | pass |
| V2 empty/tune-only denominators | `[]`, tune-only row | null rates, `p50_n=confidence_n=0`, empty bins/rollup | as asserted | pass |
| V2 manual-review + p50/p95 | synthetic test rows | `manual_review=2`, rate 2/3 vs referral 1/3; p50 180/n=3, p95 390/n=3 | as asserted | pass |
| V2 confidence bins/ECE | synthetic with confidences 0.9/0.4 | field ECE tracking 0.2, amount/unit 0.1; receipt ECE 0.2; bin counts 1@bin4, 2@bin9 | as asserted | pass |
| V2 confidence boundaries + missing denominator | confidence 1.0/0.0 and one row without confidence | bin 9/0 bounds; `confidence_n=1`; absent row excluded from ECE | as asserted | pass |
| V2 confidence validation | 9 malformed confidence variants | row error `row 1` for each | as asserted | pass |
| V2 BLOCKED unchanged with confidence | supported=false auto + review row | BLOCKED, `unsupported_auto=1`, input keys unchanged; review-only MEASURED | as asserted | pass |
| V2 duplicate-group leakage | same payment across tune/test with confidence | `row 2` leakage error | as asserted | pass |
| V2 bank×form×quality rollup | 2 channels same bank/form/quality + 1 poor | strata 3, rollup 2; per-stratum exact/precision/p50/manual_review; poor amount 0 | as asserted | pass |
| V2 CLI synthetic smoke | subprocess `-B scripts/receipt_eval.py` | exit 0, MEASURED, additive keys, 3 bfq rows, ECE 0.2 | as asserted | pass |

## Database / config / rollback

- **DB affected:** No. No schema version change (`CurrentSchemaVersion` untouched, stays 21), no application DB connection/write (`goldsettle_stage_local` untouched), no migration required, no config/credential change. App not started/stopped by this card (no server reason to touch it).
- **Rollback:** revert commit `5db3b0a` (or drop branch before merge). The v2 keys are additive; prior S11 consumers reading only pre-existing keys are unaffected (verified above). Ordering: keep local evidence run `%TEMP%/gs-evidence/B/OCR-02/ocr02-prep-20261231/` outside git; never commit `graphify-out` or evidence.

## Unresolved / steward handover

- Tracker `docs/review/2026-12-23-task-tracker.json` NOT modified by this lane (steward only): expected update `OCR-02` gates G0–G7 with this evidence, `commitSha` = implementation SHA `5db3b0a` (handoff commit remains local), status `ready` → `done` only when tracked/verified by steward.
- Branch `plan/rev4.8/OCR-02` is committed locally only (not pushed, not merged); remote push / main integration deferred to the single integration steward as instructed. Lease `ocr-prep-eval` retained for steward handover; steward to release after integration.
- No next card started; selector/next-card decision is for a fresh orchestrator/steward.

## Steward integration (2026-12-31)

- **Role / branch:** sole integration steward for OCR-02 only; isolated worktree `D:/Project/goldsettel-wt/OCR-02`, branch `plan/rev4.8/OCR-02`. No new implementation performed. Rebased safely onto latest `origin/main` `a19759b18116d90740d3974659b9ab0f3acca447` (C11H published) with no conflicts; the three branch file blobs are byte-identical to the pre-rebase commits (`git rev-parse 0c1e5c5:<path>` == `HEAD:<path>`) and the branch diffstat is unchanged.
- **Rebased commits:** implementation `c79a727c012ed95434b139f0bdfcdfc9cffba176` (was local `5db3b0a991ce68a1dad5f8a145f1ef9dc15511eb`); handoff `e415129cd970e3bb002151ea7994b534ff50b371` (was local `bcdab8dd9cf6caf2bdbd2fb4623c3b54120d9618`); pre-integration SHA-record `0f8742444a4ea145c6702c26e92d7418cb34c8a9` (was local `0c1e5c5`; docs only). Base `a19759b` (`origin/main`).
- **Bootstrap lease (V10, audited):** verified original lane PID 22940 NOT RUNNING (dead), no active old OCR-02 process, lease expired `2026-12-30T22:38:18.805Z`, branch preserved at `0c1e5c5`; `node scripts/concurrency-check.mjs recover-stale --resource ocr-prep-eval --actor integration-steward --reason "<verified facts>" --json` → `ALLOW`, recoveredAt `2026-12-30T23:20:35.557Z`, recorded in `%TEMP%/gs-lane-locks/recoveries.jsonl`; `node scripts/concurrency-check.mjs acquire --task OCR-02 --lane B --branch plan/rev4.8/OCR-02 --pid 19916 --ttl-seconds 3600 --json` → `ALLOW`, own lease active (real long-lived session PID 19916, expires `2026-12-31T00:20:59.318Z`); `check --task OCR-02 --lane B --branch plan/rev4.8/OCR-02 --json` → `ALLOW` exit 0 (`V10-MERGED` reached true, `requiredLocks ["ocr-prep-eval"]`, blockers `[]`); `status` shows only own lease. Evidence `%TEMP%/gs-evidence/B/OCR-02/ocr02-steward-20261231/preflight-after-acquire.json`, `lease-status-after-acquire.json`.
- **Checks rerun on rebased tree (implementation content `c79a727`, pre-integration):**
  - `python -B -m unittest tests.test_receipt_eval -v` → Ran 20 tests, 20 passed, 0 failed, 0 skipped, exit 0 (`steward-unittest-rebased.log`).
  - `python -B scripts/receipt_eval.py` → exit 0, `source=synthetic`, `status=MEASURED`, `input={tune:1,test:3,unsupported_auto:0}`, 40 overall keys (20 existing + 20 additive), 3 strata, 3 `bank_form_quality` rows; `p50_ms=180`, `receipt_correct=1`, `manual_review=2`, `confidence_n=3`, `field_ece.tracking=0.2`, `receipt_ece=0.2` (`steward-cli-synthetic-rebased.json`).
  - Old-vs-new additive contract: old `a19759b:scripts/receipt_eval.py` vs new synthetic CLI — `source`/`status`/`input` equal; all 20 pre-existing `overall` keys identical; all 3 pre-existing `strata` rows identical; only 20 additive overall keys + `bank_form_quality` added (`steward-cli-synthetic-old.json`).
  - Blocked synthetic fixture (temp file outside repo): exit 2, `source=local`, `status=BLOCKED`, `false_accept=1`, `input={tune:0,test:1,unsupported_auto:1}` (`steward-cli-blocked.json`).
  - Regressions: `python -B -m unittest tests.test_receipt_eval tests.test_sandbox` → 27 tests OK; `python -B -m unittest discover -s tests -p "test_ocr_*.py"` → 21 tests OK.
  - Graphify: `python scripts/code_graph.py` → 3728 nodes, 16207 edges, 122 communities (175 files); `--check` → exit 0, source SHA256 `4bd7727b5731b49eedb2f2ea57cf885301e7be573ef60f2e05c39a21d4f3bc8c`. `graphify-out/` ignored, not committed.
  - Not run (approved N/A): backend build/suite, L3-real round, browser E2E — standalone synthetic Python prep, no product/API/DB/UI surface changed.
- **Tracker update (steward):** `OCR-02` `ready` → `done`, `commitSha` = `c79a727c012ed95434b139f0bdfcdfc9cffba176`, G0–G7 genuine evidence. Dependents `OCR-11` (also `dependsOn OCR-10B`, blocked-prereq) and `OCR-16A` (also `dependsOn OCR-03`, `E07`) remain `blocked-prereq` — no status change granted. Selector after update: rev 4.8, 125 tasks — done 50, ready 13 (includes `OCR-03`, `OCR-04`), blocked-prereq 41, next eligible `C11I` (for the next session only; not started).
- **Shared main / publication:** shared checkout `D:/Project/goldsettel` not modified (read-only planner PID 18420 acknowledged; tracked-clean; behind `origin/main`; no overlap between its untracked files and upstream additions). Publication performed from the isolated worktree by fast-forward push to `origin/main`; integration commit (this commit, tracker + handoff) is a strict fast-forward descendant of `a19759b`; verified remote SHA and the immediately following docs-only SHA-record commit are reported in the session result and recorded in the tracker G7 evidence via that docs-only commit. Lease `ocr-prep-eval` (task OCR-02 lane B) released only after publication verification; other leases untouched.