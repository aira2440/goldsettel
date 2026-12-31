# OCR-04 — Complete bank × form × version inventory and per-family TrackingRule proposal (prep)

- **Task / revision / owner gate:** `OCR-04` — preparatory card, `dependsOn: OCR-01` (done), `parallelClass: SEQUENTIAL`, `resources: ocr-prep-rules`, `wave: W0`, `preparatory: true`. Revision 4.8 APPROVED WITH CONDITIONS 2026-12-30 (`OWNER-DECISIONS.md` §AA; tracker `revisionApproval` approved; `OCR-04` in `requiredFor`). Model/effort: `claude-sonnet-5-6` with owner latest instruction **HIGH** effort (supersedes card `medium`). Mock-only safety; 18:00 Tehran cutoff unchanged; P01 real Kimia blocked; no product code, tracker or application DB edit.
- **Continuation authorization (2026-12-31):** owner approved continuing the **same branch/card** for local evidence/labeling refinement at 05:02 Tehran (selection «ادامه تکمیل OCR-04», answer `Sentinel_dec9abcf37cc8191a2a480182c9b2871`). This is **only** local OCR evidence/labeling and OCR-04 refinement — **NOT G0 approval** of the registry or any rule, **NOT** auto-pass authorization, **NOT** OCR-service or payment implementation.
- **Owner gate status — G0 PENDING (NOT GRANTED):** owner approval of the filled bank/template registry and `TrackingRule` records is **REQUIRED before any auto-pass rule is enabled and before final closure**. It is **not granted**; the card delivers proposals for owner review only. Nothing was enabled; no `PaymentMatchingSettings`/config/flag change; no new bank/financial behavior.
- **Checkout / starting point:** worktree `D:/Project/goldsettel-wt/OCR-04`, branch `plan/rev4.8/OCR-04`. First-pass starting SHA `7b37fb200813bc9e0813c440e30bfb35b0492203` (= `origin/main` at first start); first-pass implementation `b7bab8a620f23df400bd3db5fd0c8baa3077324b`, handoff `4d45c885bbc27dbf964748ea24cce0a6488fc4cc`, SHA record `1308429` (HEAD at continuation start). Continuation implementation commit `d9381b348b15b3a895f3e2c4031a877ede7ebcb4` (parent `1308429`; modifies the two owned files). Handoff commit follows; a docs-only SHA-record commit follows. Unrelated untracked `.claude/` (local memory) preserved, never staged. No tracker edit, no merge, no push in this lane (steward role not assigned; branch left local for steward integration).

## concurrencyPreflight

Run first, read-only, before any edit/build/test (bootstrap-only rule).

**First pass (2026-12-31 ~03:20 local):** orchestrator acquired genuine lease via V10 for PID 3036 (previous session `167049b9`); `node scripts/concurrency-check.mjs --task OCR-04 --lane C --branch plan/rev4.8/OCR-04 --json` → ALLOW; own lease active; C11I (`core-schema`,`telegram-owners`) and OCR-03 (`ocr-prep-toolchain`) disjoint.

**Continuation (2026-12-31 05:02+ Tehran):** previous session PID 3036 closed/dead; its `ocr-prep-rules` lease was stale (expired/pid dead). Audit before any work: `node scripts/concurrency-check.mjs status --json` showed lease file task OCR-04 lane C branch `plan/rev4.8/OCR-04`; Win32_Process confirmed PID 3036 not running; `recoveries.jsonl` contains steward recovery entry `recoveredAt 2026-12-31T01:34:11.802Z`, `resource ocr-prep-rules`, `actor integration-steward`, reason documenting owner continuation 05:02 Tehran, old session 167049b9 closed / PID3036 dead, preserve local WIP 1308429, new session 2cfd2fd4 PID12156, no G0/merge. Lease re-acquired `2026-12-31T01:34:11.866Z` by the orchestrator for PID **12156**.

| Check | Evidence |
|---|---|
| Lease identity (own) | `%TEMP%/gs-lane-locks/ocr-prep-rules.json`: task OCR-04, lane C, branch `plan/rev4.8/OCR-04`, pid **12156**, acquired `2026-12-31T01:34:11.866Z`. PID 12156 verified as this session's actual Claude process (`Win32_Process` CommandLine: `claude.exe --session-id 2cfd2fd4-a92f-4759-b6cf-adc2416c1168 --name "GoldSettle OCR-04 evidence continuation" --model claude-sonnet-5-6 --effort high ...`; matches job dir `2cfd2fd4`). No lease invented/bypassed; no automatic stale steal. |
| Runtime check (start) | `node scripts/concurrency-check.mjs --task OCR-04 --lane C --branch plan/rev4.8/OCR-04 --json` at `2026-12-31T01:35:40.372Z` → **ALLOW**, exit 0: taskStatus `ready`, wave `W0`, class `SEQUENTIAL`, resources `["ocr-prep-rules"]`, requiredLocks `["ocr-prep-rules"]`, ownedPaths `["docs/review/ocr-bank-inventory.md","scripts/ocr-corpus/rules-proposal.json"]`, checkpoints `V10-MERGED reached true`, `blockers: []`, warning `own lease active (... pid 12156)`; `branchCheck.checked: true`. Evidence `%TEMP%/gs-evidence/c/OCR-04/ocr04-rules-20261231/preflight-check.json`. |
| Heartbeats (own lease, explicit) | `heartbeat --task OCR-04 --lane C --branch plan/rev4.8/OCR-04 --pid 12156 --ttl-seconds 3600 --json` → exit 0: `heartbeat-1.json` (`heartbeatAt 2026-12-31T01:41:23.962Z`, expiry `02:41:23.962Z`), `heartbeat-2.json` (`heartbeatAt 2026-12-31T02:20:12.780Z`, expiry `03:20:12.780Z`), `heartbeat-3.json` (`heartbeatAt 2026-12-31T02:36:38.622Z`, expiry `2026-12-31T03:36:38.622Z`). |
| Other active leases | `core-schema` + `telegram-owners` held by task `C11I` lane A branch `plan/rev4.8/C11I` pid 7584 (heartbeat active) — disjoint resource/files from OCR-04. No overlapping E2E/fixture/DB/UI/browser/Telegram/Kimia resource; no PostgreSQL connection; no server/port/Docker; no GPU. |
| Final preflight on frozen revision | `node scripts/concurrency-check.mjs --task OCR-04 --lane C --branch plan/rev4.8/OCR-04 --json` at `2026-12-31T02:36:38.247Z` → **ALLOW**, exit 0, `blockers: []`, own lease active pid 12156. Evidence `preflight-final.json`. |
| Dependencies / approval | planApproved true; rev 4.8 approved; `dependsOn OCR-01` done with evidence; card `status: ready`; V10 checkpoint reached. |
| Workload/safety constraints | strictly low/light single-thread OCR (`OMP_THREAD_LIMIT=1`, `--oem 1`), no GPU, no network/provider/paid call, no installation/download, no DB, no UI/browser, no live Telegram/Kimia, isolated OCR-03 toolchain read-only. |
| Decision | **ALLOW — work performed only after genuine audited lease acquisition and preflight ALLOW were confirmed.** |

Lease retained at end for steward/owner decision; not released by this lane (`status --json` at end shows `ocr-prep-rules` active pid 12156; C11I leases active).

## Scope and changed files

| File | Change |
|---|---|
| `docs/review/ocr-bank-inventory.md` (modified) | Refined redacted inventory: continuation authorization/privacy; local Persian OCR method and limits; structural family table; per-family Persian OCR evidence table (16 families, aggregate counts + token candidates + rule status); updated visual-anchor corroboration; updated contract + 1 proposed candidate rule (F16) + 2 schema-shaped pending candidates (F12, F02); updated gaps, verification, gates, continuation record. Aggregate counts only; allowlisted vocabulary; no private values/ids/paths/raw OCR text. |
| `scripts/ocr-corpus/rules-proposal.json` (modified; v2) | Schema `goldsettle-ocr-tracking-rules-proposal-v1`, version 2, `status: PROPOSED_NOT_APPROVED`, `ownerApproval {required:true, granted:false, gate:"G0"}`. `rules`: 1 candidate `TrackingRule` for F16 (`field tracking`, label `شماره پیگیری` as JSON `\u` escapes, pattern `[0-9]{9}`, identity fields explicit `UNVERIFIED` placeholders) + `rulesEvidence` counts/provenance/required-before-enablement. `candidateRulesPendingHumanEvidence`: 2 schema-shaped candidates (F12, F02 — not in `rules`). `persianOcrEvidence` (toolchain, method, totals, top tokens, provenance/uncertainty). `familyInventory` (16 exhaustive families; counts; bank/form/version unverified; trackingRule status). Updated anchors/exclusions/gaps; 3 synthetic schema fixtures + cases retained. File bytes ASCII-only (JSON escapes). No private values/sample ids/digests/paths. |
| `handoffs/OCR-04.md` (this file; docs-only commit) | Redacted handoff updated for continuation. |
| Private derived outputs (ignored, NOT committed) | New `sample/derived/ocr-bank-inventory/persian-ocr-evidence.json` (`goldsettle-ocr-persian-evidence-v1`: 342 opaque-id records, allowlisted token codes, digit-cluster length histograms, label-link evidence, counts; NO raw OCR text/paths/values). Updated canonical private `sample/derived/ocr-bank-inventory-proposed.json` (16 rows, 401 ids; note lines + candidate rule ids; `label.py inventory-validate` PASS 16/1/16/1). Prior `features.json` reused. All under ignored `sample/` (`.git/info/exclude:9:/sample/`); `git ls-files sample` = 0 in worktree and main checkout. Local evidence `%TEMP%/gs-evidence/c/OCR-04/ocr04-rules-20261231/` (first pass evidence remains `ocr04-prep-20261231/`). |

No `server/`, `web/`, `tests/`, existing script, tracker, `progress.json`, `tasks/` or docs edited. No new repo validator/test file added (validation/consistency scripts live in the local evidence dir; SHAs in `derived-input-digests.txt`).

## Inputs and integrity verification (local, read-only)

- Canonical private derived inputs: `ocr-corpus-manifest.json`, `ocr-corpus-summary.json`, `ocr-inventory-template.json`, `ocr-label-tasks.jsonl`, `ocr-bank-inventory-proposed.json`, worktree private `ocr-bank-inventory/features.json` + new `persian-ocr-evidence.json`. File SHA-256 digests recorded only in local evidence (`derived-input-digests.txt`), not in repo.
- Continuation `consistency_check.py` (`python -I`, exit 0; `consistency-check-final.json`): corpus re-hash **401 files / 342 unique SHA**, **401/401** recomputed ids matched, SHA set equal; registry **16 rows / 401 unique ids**; private evidence **342 records** mapped 1:1 to unique SHA/families; proposal family counts equal aggregates recomputed from private evidence; no long digit values except opaque ids; no paths in private evidence. PASS **1391 checks / 0 failed**.
- First pass `verify_derived.py` + `manifest.py summary` (prior evidence dir): 401/401 ids, 342 unique SHA, summary identical, 0 non-ASCII.

## Local analysis performed (summarised from `docs/review/ocr-bank-inventory.md`)

- **First pass:** local CPU-only structural feature pass over 342 unique images (`eng` OCR only then); exhaustive structural partition F01–F16 (342 unique / 401 files); 0 corpus-derived rules; 3 synthetic schema fixtures.
- **Continuation — local Persian OCR pass (isolated OCR-03 toolchain, CPU 1 thread):** 342/342 unique images; grayscale autocontrast max side 1600 px in memory → Tesseract 5.4.0 `fas` (`tessdata_best`) TSV psm11; words grouped into visual rows by y-center; allowlisted phrases matched in both left-to-right and right-to-left word order (fixes Tesseract TSV RTL reversal); digits merged into spatial clusters; tracking-label rows linked to digit clusters via same row / label-row crop re-OCR (`fas+eng` psm7) / adjacent row above/below (≤2.5 row heights, horizontal overlap); prior English keyword features reused for Latin tokens. Raw OCR text analyzed in memory only, never emitted/stored; only aggregate counts and private per-image allowlisted tokens/lengths kept. **260.6 s total, avg 762.1 ms/image.**
- **Persian OCR aggregates:** 335/342 readable (≥20 chars); 224 images any tracking-label token; **170** specific-label images; 125 images label+digit link; **107** with linked digit cluster ≥6; 247 images any ≥6-digit cluster (205 ≥8); version-word token 3 images (all F05; no version string); loose SMS-like token heuristic 78 (stricter variants 26/18/6 vs ≈9 visual SMS — not isolable). 433 label rows examined; 188 with primary digit link (same-row 80, above 53, below 25, crop 8, short 24); 17 rows had multiple same-row big clusters.
- **Candidate rule evidence:** **F16** (white-bg orange-red, 17): label token `T_PEYGIRI_NUM` (`شماره پیگیری`) in 13 images; linked in 12: digit length **9 ×10**, 8 ×1, 6 ×1 (above-row 11, same-row 1); bank token candidates `B_KESHAVARZI` 9 (includes bam/bam.ir), `B_MELLI` 7. → 1 proposed candidate `TrackingRule` (unapproved, identity placeholders, G0 pending). **F12** (37): label 12, linked 6: 9 ×4, 8 ×1, 25 ×1 → pending-evidence candidate. **F02** (17): label 7, linked 5: 9 ×2, 8 ×1, 15 ×1, 24 ×1 → pending-evidence candidate. Other families: labels read but digit linkage inconsistent/weak → no rule (F01, F03, F04, F05, F06, F07, F08, F09, F10, F11, F13, F14, F15). **F14** strong bank token candidate `B_MELLAT` 27/30 (account/withdraw/deposit/balance profile) but tracking digit linkage only 3 images → no rule. SMS included (OQ-8) not isolable; foreign remittance excluded (OQ-8) not isolable; version unknown for all families.
- **Uncertainty:** all Persian OCR label/token/pattern observations are **OCR inferences, not adjudicated ground truth**; token substring false positives possible; adjacency can link neighbouring field numbers; no human labels exist (OCR-01 tasks 0 labeled); OCR inference never presented as adjudicated label.

## Commands and observed outputs (final, frozen files)

- `node scripts/concurrency-check.mjs --task OCR-04 --lane C --branch plan/rev4.8/OCR-04 --json` → exit 0, **ALLOW** (start `01:35:40Z`; final `02:36:38Z`; blockers `[]`; own lease active pid 12156; V10-MERGED reached true).
- `node scripts/concurrency-check.mjs heartbeat --task OCR-04 --lane C --branch plan/rev4.8/OCR-04 --pid 12156 --ttl-seconds 3600 --json` → exit 0 ×3; final expiry `2026-12-31T03:36:38.622Z`.
- `OMP_THREAD_LIMIT=1 python -I <evidence>/full_scan.py` → exit 0; 342/342 unique images; 260.6 s; avg 762.1 ms; aggregates only (`full-scan2.stdout.jsonl`, `aggregate-fas.json`); private per-image evidence `sample/derived/ocr-bank-inventory/persian-ocr-evidence.json` (ignored).
- `python -I <evidence>/geo_check.py` → aggregate geometry validation for F02/F03/F05/F12/F15/F16 (label→digit dy/dx/lengths; no private text printed).
- `python -I <evidence>/build_proposal.py` → generated proposal v2 (63,303 bytes, ASCII-only) + updated private canonical registry notes/candidate rule ids.
- `python -I <evidence>/validate_rules_v2.py scripts/ocr-corpus/rules-proposal.json` → **exit 0, PASS, 406 checks, 0 failed** (`rules-validation-v2-final.json`): schema/version 2/status/G0-pending; 1 valid candidate rule (exact 7 keys, trimmed ≤512, `UNVERIFIED` placeholders, unique RuleKey, anchored NonBacktracking-compatible `[0-9]{9}` with digit match/reject probes, decoded label `شماره پیگیری`); rulesEvidence F16 counts; 2 pending candidates F12/F02 valid shape; 16 families sum 342 / 401; aggregate sums 335/170/224/125/107/247/205/3/78; totals 433/188 and source counts; SMS anchor included; foreign remittance excluded OQ-8; privacy scan (no opaque ids, no 64-hex, no path literals, ASCII-only bytes, only allowlisted/synthetic labels decoded).
- `python -I <evidence>/consistency_check.py` → **exit 0, PASS, 1391 checks, 0 failed** (`consistency-check-final.json`).
- `python -I scripts/ocr-corpus/label.py inventory-validate --file <canonical private registry>` → exit 0, `{"rows": 16, "banks": 1, "forms": 16, "versions": 1}` (private ignored updated registry).
- `python -I scripts/ocr-corpus/label.py inventory-validate --file <ocr-inventory-template.json>` → exit 0, `{"rows": 0, "banks": 0, "forms": 0, "versions": 0}`.
- `python -B -m unittest tests.test_ocr_manifest tests.test_receipt_eval tests.test_sandbox` → **48 tests, 48 passed, 0 failed, 0 skipped** (5.5 s).
- `git ls-files -- sample` (worktree & main) → empty; `git check-ignore -v sample/derived/ocr-bank-inventory/persian-ocr-evidence.json` → ignored (`.git/info/exclude:9:/sample/`).
- `git status --short` before commits → only `M docs/review/ocr-bank-inventory.md`, `M scripts/ocr-corpus/rules-proposal.json`, `?? .claude/` (never staged); `git diff --check` → clean.
- Graphify: **N/A (recorded)** — only Markdown + JSON changed; no code/test source changed; "Documentation-only edits do not require regeneration"; `graphify-out` never committed.

## Gates

| Gate | Status | Evidence |
|---|---|---|
| G0 owner/UI gate | **pending — owner approval REQUIRED, NOT granted** | Preparatory card authorized under rev 4.8 §AA with preflight ALLOW + genuine own lease; owner approved only same-branch local evidence/labeling continuation (2026-12-31 05:02 Tehran); **G0 owner approval of the filled bank/template registry and `TrackingRule` records is not granted**; 1 candidate rule + 2 pending candidates for owner review; no auto-pass enabled; final closure waits on owner approval. |
| G1 build | n/a (recorded) | Docs + JSON proposal only; no product/web/test build; `python -I` validation executes. |
| G2 L2 focused | pass (local validation) | `validate_rules_v2.py` PASS 406/0; `consistency_check.py` PASS 1391/0; `inventory-validate` PASS 16 rows; local OCR pass 342/342; no host API/PostgreSQL involved (local prep analysis — DB/server mode n/a). |
| G3 real browser→API→PostgreSQL E2E | n/a (recorded) | No screen, API, app or DB changed. |
| G4 regression | pass (card scope) | Existing Python tests 48/48 pass; only the 2 owned files changed; full backend suite/L3-real round not applicable/not run (prep docs/JSON card; no product/existing surface changed). No test/assertion/gate removed or weakened. |
| G5 graphify | n/a (recorded) | No source/test code changed; documentation-only edits do not require regeneration; nothing staged for graphify. |
| G6 synthetic/mock safety | pass | Aggregate counts + allowlisted vocabulary + synthetic fixtures only in repo; no private values/sample ids/paths/raw OCR text in repo; raw OCR analyzed in memory only; no raw image/chat passed to external model/provider; local-only CPU single thread; no GPU/Ollama/network/paid/install; `git ls-files sample` = 0; no secrets; `.claude/` untracked, never staged; no DB/server/UI/browser/Telegram/Kimia touched. |
| G7 handoff + commit + push | **partial — branch-only local commits (per instruction)** | First pass: `b7bab8a` (impl), `4d45c88` (handoff), `1308429` (SHA record). Continuation: `d9381b3` (impl: 2 owned files); handoff commit follows; SHA-record commit follows. **Not pushed, not merged, tracker NOT edited** (lane-only instruction; single integration steward handles merge/tracker/publication/remote SHA). Lease `ocr-prep-rules` retained for steward/owner decision. |

## Failures and skipped checks

- **Full scan v1 discarded:** the first 342-image aggregate run grouped words by Tesseract TSV `line_num` and matched phrases only in left-to-right order, which reverses RTL Persian phrases (specific labels e.g. `شماره پیگیری` under-matched: 2 vs 170 images); outputs were overwritten after fixing visual-row grouping + both-order matching (`full_scan.py`; rerun `full-scan2.stdout.jsonl`). No deliverable used the v1 aggregates.
- Ad-hoc `python -I -c` print of Persian text hit Windows console cp1252 encoding error during a check only (used `ascii()`/escaped output afterwards); no deliverable impact.
- First-pass `verify_derived.py` file was no longer present in `ocr04-prep-20261231/` at continuation start; integrity was re-verified by the new `consistency_check.py` (401 files / 342 unique / 401 ids).
- `python -I -m unittest …` cannot import repo modules under `-I` (isolated mode drops cwd from `sys.path`); existing tests ran normally (`python -B -m unittest`) → 48/48 pass. Validation/consistency scripts ran with `python -I`.
- SMS/foreign-remittance/membership strata not isolable locally: documented as explicit gaps (heuristics tested 78/26/18/6 vs ≈9 SMS; foreign remittance not isolated); no rule and human classification required.
- Skipped (explicitly N/A): G3; full backend suite/L3-real round/dotnet/web builds (docs+JSON prep card, no product/existing surface changed); graphify (docs+JSON only); DB upgrade n/a (`CurrentSchemaVersion` untouched, `goldsettle_stage_local` untouched); external D10/P01 untouched; GPU/Ollama/network/installs not used.

## Unresolved, data gaps and owner review

- **G0 owner approval PENDING:** owner must review the 16 structural families, Persian OCR evidence, the F16 candidate rule (`label = شماره پیگیری`, `pattern = [0-9]{9}`, identity fields `UNVERIFIED`) and F12/F02 pending candidates; approve or redirect registry vocabulary (`bank`/`method`/`form`/`version`) and concrete rules. Until then no family is supported and no rule may be enabled; final closure blocked on G0.
- **Human labels required:** no double-labeled/adjudicated ground truth exists (OCR-01 tasks 401 rows, 0 labels); OCR token/label/pattern observations are OCR inference only; printed label punctuation/colon and exact digit width require human confirmation on labeled samples; identity from bank tokens is unverified.
- **Explicit data gaps:** 13/16 families have no proposed rule (inconsistent or absent label+digit linkage); F12/F02 pending; version unknown for all families (version-word token in only 3 images); SMS family not isolable; foreign remittance/non-receipt/unrelated/unclear strata not isolable; OCR digit recall limits (188/433 label rows linked; crop re-OCR helped 8 rows; 17 rows multiple same-row clusters).
- **Steward handover:** branch `plan/rev4.8/OCR-04` left local (not pushed); tracker untouched; update tracker `OCR-04` gates/evidence/commitSha only if steward assigns; G0 remains pending (do not mark done without owner approval per instruction "G0 … REQUIRED before … final closure"). Lease `ocr-prep-rules` (task OCR-04 lane C pid 12156) retained; steward/owner to release after decision. No next card started.

## Database / config / rollback

- **DB affected:** No. No schema version change (`CurrentSchemaVersion` untouched), no application DB connection/write, no migration, no config/credential change, app not started/stopped.
- **Config/credential:** none changed; `rules-proposal.json` is not loaded by the app and must never be applied without owner G0 approval.
- **Rollback:** revert continuation commit `d9381b3` (two owned files only; no existing file outside them touched); first-pass commits `b7bab8a`/`4d45c88`/`1308429` remain revertible separately. Optional: delete private ignored derived outputs (`sample/derived/ocr-bank-inventory/persian-ocr-evidence.json`; canonical `sample/derived/ocr-bank-inventory-proposed.json` backup `registry.v1.private.bak.json` in evidence dir).

## Commit and publication

- First pass: implementation `b7bab8a620f23df400bd3db5fd0c8baa3077324b`; handoff `4d45c885bbc27dbf964748ea24cce0a6488fc4cc`; SHA record `1308429` (continuation start HEAD).
- Continuation implementation: `d9381b348b15b3a895f3e2c4031a877ede7ebcb4` (parent `1308429`; `docs/review/ocr-bank-inventory.md` + `scripts/ocr-corpus/rules-proposal.json`; +1330/−213). Local only; **not pushed, not merged**.
- Continuation handoff commit: `556c759501104372a6ec8358d318336afa00f912` (parent `d9381b3`; `handoffs/OCR-04.md` only, docs-only). A final docs-only SHA-record commit recording this handoff SHA and the branch-ready record follows (same pattern as OCR-01/OCR-02/first pass); that SHA-record commit is the final branch HEAD reported in the session result.
- Integration steward: review/merge branch `plan/rev4.8/OCR-04` per lane protocol; keep **G0 pending** until owner approval is recorded in `OWNER-DECISIONS.md` and this handoff; do not enable any rule; release lease after integration. This session stops after OCR-04 and does not start another card.

## Branch-ready record

- Branch `plan/rev4.8/OCR-04` in worktree `D:/Project/goldsettel-wt/OCR-04`; base/first-pass start `7b37fb200813bc9e0813c440e30bfb35b0492203`.
- Commits: `b7bab8a` (first-pass impl), `4d45c88` (first-pass handoff), `1308429` (first-pass SHA record), `d9381b348b15b3a895f3e2c4031a877ede7ebcb4` (continuation impl: `docs/review/ocr-bank-inventory.md` + `scripts/ocr-corpus/rules-proposal.json`), `556c759501104372a6ec8358d318336afa00f912` (continuation handoff, docs-only), then this docs-only SHA-record commit.
- Frozen-file checks after `d9381b3` (no source/test edits after): validator PASS 406/0, consistency PASS 1391/0, existing Python tests 48/48, preflight ALLOW (`preflight-final.json`), lease active pid 12156, `git status` tracked-clean except owned files; no tracker/main edit, no push, no merge.
- **G0 remains PENDING — NOT GRANTED**; 1 candidate rule (F16) + 2 pending-evidence candidates (F12, F02) for owner review; nothing enabled; lease `ocr-prep-rules` retained for steward/owner decision; stop; no next card started.
## Annotation workflow continuation (2026-12-31, same branch — local private packet only)

- **Owner instruction (2026-12-31):** owner approved local OCR-04 labeling/rules completion acceleration within the same preparatory scope: local-only human-assisted double-labeling and adjudication workflow, CPU-light only, no product/tracker/main/push, **NOT G0 approval**, no auto rule and no financial activation. Starting HEAD `b23d89fed01441e3b87ff0d91341e0fbd61a3a6d`.

### concurrencyPreflight (annotation continuation)

| Check | Evidence |
|---|---|
| Lease identity (own) | Coordinator-acquired `%TEMP%/gs-lane-locks/ocr-prep-rules.json`: task OCR-04, lane C, branch `plan/rev4.8/OCR-04`, pid **6172**, acquired `2026-12-31T09:32:18.132Z`, ttl 3600. Win32_Process verified PID 6172 is this session's Claude process: `claude.exe --session-id bff15eff-bce6-45a9-afb2-8b39efca8271 --name "GoldSettle OCR-04 local annotation prep" --model claude-sonnet-5-6 --effort high` (matches job dir `bff15eff`). No lease invented or bypassed. |
| Runtime check (start, saved) | `node scripts/concurrency-check.mjs --task OCR-04 --lane C --branch plan/rev4.8/OCR-04 --json` → **ALLOW**, exit 0, `now 2026-12-31T09:33:15.893Z`: taskStatus `ready`, wave `W0`, class `SEQUENTIAL`, resources `["ocr-prep-rules"]`, requiredLocks `["ocr-prep-rules"]`, ownedPaths `["docs/review/ocr-bank-inventory.md","scripts/ocr-corpus/rules-proposal.json"]`, checkpoints `V10-MERGED reached true`, `blockers: []`, warning `own lease active (... pid 6172)`, `branchCheck.checked: true`. Saved `preflight-check.json`; final preflight re-run at `2026-12-31T10:00:27.827Z` → **ALLOW**, blockers `[]` (`preflight-final.json`). |
| Heartbeats (own lease, explicit) | `heartbeat --task OCR-04 --lane C --branch plan/rev4.8/OCR-04 --pid 6172 --ttl-seconds 3600 --json` → exit 0: `heartbeat-1.json` (`heartbeatAt 2026-12-31T09:40:57.716Z`, expiry `10:40:57.716Z`), `heartbeat-2.json` (`heartbeatAt 2026-12-31T10:00:28.386Z`, expiry `11:00:28.386Z`), `heartbeat-final.json` recorded at end before expiry. |
| Other active leases | `fixture.json` — task `V09`, lane A, branch `plan/rev4.8/V09`, pid 11980, heartbeat `2026-12-31T09:27:49.749Z`, expires `10:27:49.749Z` — disjoint resource/files; NOT touched (no fixture, DB, API, runtime, GPU, model or other worktree interaction). |
| Dependencies / approval | planApproved true; rev 4.8 approved; OCR-01 done; card `status: ready`; V10 checkpoint reached; preparatory owner gate permits local/private prep parallel with C11G..E07 when guard ALLOW. |
| Workload/safety constraints | CPU-light only; existing private `persian-ocr-evidence.json` reused read-only (no new OCR/model pass over images); no GPU/Ollama/network/hosted model/paid call/install; no DB/server/UI/browser/Telegram/Kimia; no raw image/private receipt value printed or committed; no destructive cleanup. |
| Decision | **ALLOW — work performed only after own-PID lease and guard ALLOW were confirmed.** Lease retained at end for steward/owner decision; not released by this lane. |

### Scope and changed files (annotation continuation)

| File | Change |
|---|---|
| `docs/review/ocr-bank-inventory.md` (modified) | New section "Human-assisted double-labeling and adjudication workflow (staged locally; 2026-12-31; 0 labels)" (queue composition table, per-sample fields, adjudication protocol, evidence gaps, 11 owner questions, verification table, private packet list) + "Annotation continuation record (2026-12-31, same branch)". Aggregate counts only; no private ids/values/paths of corpus files. |
| `scripts/ocr-corpus/rules-proposal.json` (modified; additive) | New top-level `annotationWorkflow` section (`goldsettle-ocr-annotation-workflow-v1`): status `PENDING_HUMAN_LABELS`, `labelsPresent 0`, `labelsFabricated false`, `ocrCandidateIsTruth false`, `ocrCandidateIsRule false`, queue counts, required annotation fields, review protocol, review status (pending 35), evidence gaps, 11 owner questions. Existing v2 content unchanged (`version 2`, `status PROPOSED_NOT_APPROVED`, `ownerApproval.granted false`); file ASCII-only; no ids/digests/paths. |
| `handoffs/OCR-04.md` (this section; docs-only commit) | Redacted handoff for the annotation continuation. |
| Private derived packet (ignored, NOT committed) | `sample/derived/ocr-annotation-queue/`: `ocr04-annotation-queue.jsonl` (35 rows; compatible with `label.py --tasks`), `ocr04-annotation-worksheet.jsonl` (35 blank rows), `ocr04-labels.jsonl` (empty, 0 records), `ocr04-annotation-queue-summary.json`, `ocr04-annotation-status.json` (all pending), `ocr04-annotation-instructions.md`, `ocr04-open-sample.py` (opaque-id resolver; stores no paths), `ocr04-queue-status.py` (status reporter; no bytecode writes). All ignored under `.git/info/exclude:9:/sample/`; `git ls-files sample` = 0. Local evidence scripts: `%TEMP%/gs-evidence/c/OCR-04/ocr04-annotation-20261231/` (`build_queue.py`, `patch_proposal.py`, `validate_rules_v3.py`, `validate_queue.py`, `preflight-check.json`, `heartbeat-*.json`, `rules-validation-v3.json`, `queue-validation.json`, `rules-proposal.v2.bak.json`). |

No `server/`, `web/`, `tests/`, existing script, tracker, `progress.json`, `tasks/` or other docs edited. `.claude/` untracked, never staged.

### Queue and workflow facts (exact counts)

- **Queue: 35 unique samples** — `F16-core` 17 (umbrella; F16 unique images = 17; manifest file entries = 18; 1 exact-duplicate alias pair shares one SHA-256), F16 subgroups `F16-labeled-9digit` 10, `F16-labeled-width8` 1, `F16-labeled-width6` 1, `F16-label-no-digit-link` 3, `F16-missing-tracking-label` 2 (10+1+1+3+2 = 17); lookalikes `lookalike-9digit` 8 (F12 4, F02 2, F15 1, F10 1), `lookalike-width8` 2 (F12 1, F02 1), `lookalike-label-no-link` 8 (F12 6, F02 2). By family: F16 17, F12 11, F02 5, F15 1, F10 1.
- **Labels: 0** — private label store 0 records; OCR-01 label tasks 401 rows / 0 labeled; all 35 samples `r1 pending`, `r2 pending`, `final pending`; `truth = null`; OCR candidate context marked `unverifiedOcrCandidateNotTruth: true`, `ocrCandidateIsRule: false`.
- **Worksheet fields (blank):** `identity.bank`, `identity.form`, `identity.version`; `value.printed_label_raw`, `value.printed_label_colon`, `value.tracking_value_exact`, `value.tracking_digit_width`, `value.value_location` (free-text row/position or normalized bbox `x0,y0,x1,y1` in [0,1]), `value.amount_exact`, `value.unit`; `classification.quality`/`channel`/`supported`/`duplicate`/`eligible`; per-sample `review.{r1,r2,adjudication,final}`.
- **Adjudication path:** `label.py label` (two independent distinct reviewers) → `label.py adjudicate` (agree auto-resolves; disagreement pending) → third distinct adjudicator `label.py resolve --reason` → `adjudicate` again; `ocr04-queue-status.py` reports aggregate/per-group/per-sample status without printing label values; `label.py` unchanged and requires non-empty trimmed text fields (owner asked to confirm `NONE`/`UNKNOWN` sentinel convention).
- **Evidence gaps:** F16 T_PEYGIRI_NUM label 13, linked 12 (9 ×10, 8 ×1, 6 ×1; above-row 11, same-row 1), label-no-link 3, no-label 2; row/value association spatial-only unverified; F12 label 12 / linked 6 (9×4, 8×1, 25×1); F02 label 7 / linked 5 (9×2, 8×1, 15×1, 24×1); 13/16 families no rule; bank/form/version unverified all families; version unknown all (version token 3 images F05); SMS not isolable (loose 78 vs visual ≈9); foreign remittance excluded OQ-8; printed label punctuation/width unconfirmed.
- **Owner questions: 11** (registry vocabulary; printed label punctuation; width policy 9 vs 8/6; consolidation across F16/F12/F02/F15/F10 vs per bank/form/version; queue scope; reviewer/adjudicator identities; `value_location` format; duplicate alias handling; SMS/remittance policy unchanged; absent/unknown sentinel convention; G0 approval format). Stored in the private summary and `annotationWorkflow.ownerQuestions`. **G0 remains PENDING (not granted).**

### Commands and observed outputs (final, frozen files)

- `python -I <evidence>/build_queue.py` → exit 0; `queueSamples 35`, groups `F16-core 17, F16-labeled-9digit 10, F16-labeled-width8 1, F16-labeled-width6 1, F16-label-no-digit-link 3, F16-missing-tracking-label 2, lookalike-9digit 8, lookalike-width8 2, lookalike-label-no-link 8`; `f16Unique 17`, `f16FileEntries 18`, `f16AliasPairs 1`.
- `python -I sample/derived/ocr-annotation-queue/ocr04-queue-status.py` → exit 0; `queueSamples 35`, `labelRecords 0`, `adjudicationRecords 0`, `samplesPendingFinal 35`; wrote `ocr04-annotation-status.json` (all pending).
- `python -I <evidence>/validate_rules_v3.py scripts/ocr-corpus/rules-proposal.json` → exit 0, **PASS 420 checks / 0 failed** (prior 406 checks preserved + 14 `annotationWorkflow` checks; privacy scan: no opaque ids, no 64-hex, no path literals, ASCII-only) — `rules-validation-v3.json`.
- `python -I <evidence>/validate_queue.py` → exit 0, **PASS 1759 checks / 0 failed** (`queue-validation.json`): queue 35 = recomputed union; group counts exact; F16 17/18/1; truth null; statuses pending; worksheet blank; labels store empty; `label.py load_tasks` accepts queue (35) and `load_jsonl` reads 0 records; context equals private evidence; proposal `annotationWorkflow` mirrors summary; packet ASCII/no-path/privacy checks.
- Prior validators unchanged: `validate_rules_v2.py` → PASS 406/0; `consistency_check.py` → PASS 1391/0 (corpus 401/342, evidence 342, registry 16/401).
- `python -B -m unittest tests.test_ocr_manifest tests.test_receipt_eval tests.test_sandbox` → **48 tests, 48 passed, 0 failed, 0 skipped** (5.055 s).
- `node scripts/concurrency-check.mjs --task OCR-04 --lane C --branch plan/rev4.8/OCR-04 --json` → ALLOW exit 0 (`preflight-check.json`, `preflight-final.json`); heartbeat → exit 0 (`heartbeat-1/2/final.json`).
- `git ls-files -- sample` → 0; `git diff --check` → clean; `git status --short` before commits → only the 2 owned files modified (`?? .claude/` never staged; an accidental `scripts/ocr-corpus/__pycache__/` bytecode artifact from a helper import was removed and the helper now sets `sys.dont_write_bytecode`).
- Graphify: **N/A (recorded)** — only Markdown + JSON changed; no code/test source changed; documentation-only edits do not require regeneration; `graphify-out` never committed.

### Gates (annotation continuation)

| Gate | Status | Evidence |
|---|---|---|
| G0 owner/UI gate | **pending — NOT granted** | Local prep only under owner 2026-12-31 instruction and rev 4.8 §AA; owner approval of the filled registry and `TrackingRule` records remains required; 0 labels; queue/worksheet staged for human review only; nothing enabled. |
| G1 build | n/a (recorded) | Docs + JSON proposal only; no product/web/test build. |
| G2 L2 focused | pass (local validation) | `validate_rules_v3.py` PASS 420/0; `validate_queue.py` PASS 1759/0; `queue-status` 35 pending / 0 labels; prior `consistency_check.py` PASS 1391/0; no host API/PostgreSQL (local prep). |
| G3 real browser→API→PostgreSQL E2E | n/a (recorded) | No screen, API, app or DB changed. |
| G4 regression | pass (card scope) | Existing Python tests 48/48; full backend suite/L3-real round not applicable to a docs/JSON prep card and not run. No test/assertion/gate removed or weakened. |
| G5 graphify | n/a (recorded) | No source/test change; docs + JSON only. |
| G6 synthetic/mock safety | pass | Aggregate-only repo content; private packet under ignored `sample/derived/` (opaque ids/codes/lengths only; no raw OCR text, paths or receipt values); no new OCR/model/network/GPU; `git ls-files sample` = 0; `.claude/` untracked; no DB/server/UI/browser/Telegram/Kimia; no other worktree touched. |
| G7 handoff + commit + push | **partial — branch-only local commits (per instruction)** | Implementation commit `9b6dcd8d07ef329df762bc19095df41f200655e0` (doc + proposal); handoff commit follows; docs-only SHA-record commit follows. **Not pushed, not merged, tracker NOT edited**; lease `ocr-prep-rules` retained. |

### Unresolved, data gaps and owner review (annotation continuation)

- **0 human labels exist**; the packet is staged and pending. Independent human double-labeling (2 distinct reviewers) + third-distinct-adjudicator tie-break have not been performed; no label was fabricated and no OCR candidate was promoted to truth or rule.
- **G0 owner approval PENDING (not granted):** owner must answer the 11 questions and approve the filled bank/template registry and concrete `TrackingRule` records before any rule may be enabled; feature flag stays OFF until a separate activation decision.
- **Next step for humans:** follow `sample/derived/ocr-annotation-queue/ocr04-annotation-instructions.md` (open images with `ocr04-open-sample.py`; fill worksheet; submit via `label.py label`; adjudicate; report status via `ocr04-queue-status.py`).
- **Steward handover:** branch `plan/rev4.8/OCR-04` left local (not pushed); tracker untouched; lease retained for steward/owner decision; no next card started.

### Database / config / rollback (annotation continuation)

- **DB affected:** No. No schema change, no application DB connection, no migration, no config/credential change; app not started/stopped.
- **Rollback:** revert implementation commit `9b6dcd8d07ef329df762bc19095df41f200655e0` (two owned files only); optional: delete the private ignored packet `sample/derived/ocr-annotation-queue/` (no other artifact depends on it); backup `rules-proposal.v2.bak.json` in the evidence dir.

### Commit and publication (annotation continuation)

- Implementation: `9b6dcd8d07ef329df762bc19095df41f200655e0` (parent `b23d89f`; `docs/review/ocr-bank-inventory.md` + `scripts/ocr-corpus/rules-proposal.json`; +168/−2). Local only; **not pushed, not merged**.
- Handoff commit (docs-only) recorded in the final branch-ready record below; a docs-only SHA-record commit follows; the SHA-record commit is the final branch HEAD reported in the session result. Integration steward to review/merge; keep G0 pending; do not enable any rule; release lease after integration.

## Branch-ready record (annotation continuation)

- Branch `plan/rev4.8/OCR-04`, worktree `D:/Project/goldsettel-wt/OCR-04`; starting HEAD `b23d89fed01441e3b87ff0d91341e0fbd61a3a6d`.
- Commits: `9b6dcd8d07ef329df762bc19095df41f200655e0` (implementation: `docs/review/ocr-bank-inventory.md` + `scripts/ocr-corpus/rules-proposal.json`), `f1978c84bb07b1c4446493a2e6c64c5acd47bd08` (annotation handoff, docs-only), then this docs-only SHA-record commit.
- Frozen-file checks after `9b6dcd8` (no source/test edits after): `validate_rules_v3.py` PASS 420/0; `validate_queue.py` PASS 1759/0; prior `consistency_check.py` PASS 1391/0; existing Python tests 48/48; guard ALLOW (`preflight-final.json`); lease `ocr-prep-rules` active pid 6172; `git status` tracked-clean except untracked `.claude/` (never staged); `git ls-files sample` = 0; no tracker/main edit, no push, no merge.
- **G0 remains PENDING — NOT GRANTED**; **0 human labels**; 35-sample private annotation queue + blank worksheet staged for human double-labeling/adjudication; nothing enabled; lease `ocr-prep-rules` retained for steward/owner decision; stop; no next card started.
