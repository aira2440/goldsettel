# OCR-04 — Complete bank × form × version inventory and per-family TrackingRule proposal (prep)

- **Task / revision / owner gate:** `OCR-04` — preparatory card, `dependsOn: OCR-01` (done), `parallelClass: SEQUENTIAL`, `resources: ocr-prep-rules`, `wave: W0`, `preparatory: true`. Revision 4.8 APPROVED WITH CONDITIONS 2026-12-30 (`OWNER-DECISIONS.md` §AA; tracker `revisionApproval` approved; `OCR-04` in `requiredFor`). Model/effort: `claude-sonnet-5-6` with owner latest instruction **HIGH** effort (supersedes card `medium`). Mock-only safety; 18:00 Tehran cutoff unchanged; P01 real Kimia blocked; no product code, tracker or application DB edit.
- **Owner gate status — G0 PENDING (NOT GRANTED):** owner approval of the filled bank/template registry and `TrackingRule` records is **REQUIRED before any auto-pass rule is enabled and before final closure**. It is **not granted**; the card delivered **proposals for owner review only**. Nothing was enabled; no `PaymentMatchingSettings`/config/flag change; no new bank/financial behavior.
- **Checkout / starting point:** worktree `D:/Project/goldsettel-wt/OCR-04`, branch `plan/rev4.8/OCR-04`, starting SHA `7b37fb200813bc9e0813c440e30bfb35b0492203` (= `origin/main`). Implementation commit `b7bab8a620f23df400bd3db5fd0c8baa3077324b` (parent `7b37fb2`, 2 new files: `docs/review/ocr-bank-inventory.md`, `scripts/ocr-corpus/rules-proposal.json`). Handoff commit: `handoffs/OCR-04.md` (docs-only commit following implementation). Unrelated untracked `.claude/` (local memory) preserved, never staged. No tracker edit, no merge, no push in this lane (steward role not assigned; branch left local for steward integration).

## concurrencyPreflight

Run first, read-only, before any edit/build/test (bootstrap-only rule). Orchestrator acquired the genuine lease via V10; own lease verified active for this process and decision ALLOW before work began.

| Check | Evidence |
|---|---|
| Runtime check | `node scripts/concurrency-check.mjs --task OCR-04 --lane C --branch plan/rev4.8/OCR-04 --json` → **ALLOW**, exit 0: task OCR-04, status `ready`, wave `W0`, class `SEQUENTIAL`, resources `["ocr-prep-rules"]`, requiredLocks `["ocr-prep-rules"]`, ownedPaths `["docs/review/ocr-bank-inventory.md","scripts/ocr-corpus/rules-proposal.json"]`, checkpoints `V10-MERGED reached true`, `blockers: []`, warning `own lease active (resource ocr-prep-rules held by task OCR-04 lane C branch plan/rev4.8/OCR-04 pid 3036)`; `branchCheck.checked: true`. Evidence `%TEMP%/gs-evidence/c/OCR-04/ocr04-prep-20261231/preflight.json`. |
| Lease identity | `%TEMP%/gs-lane-locks/ocr-prep-rules.json`: task OCR-04, lane C, branch `plan/rev4.8/OCR-04`, pid **3036**, acquired `2026-12-30T23:40:21.970Z`. PID 3036 confirmed in-session as this Claude process (`claude.exe --session-id 167049b9-1efc-4a0d-8004-d5574e60f135 --name "GoldSettle OCR-04" --model claude-sonnet-5-6 --effort high`; matches job dir `167049b9`). Heartbeat refreshed by own lease: `node scripts/concurrency-check.mjs heartbeat --task OCR-04 --lane C --branch plan/rev4.8/OCR-04 --pid 3036 --ttl-seconds 3600 --json` → exit 0, expiry `2026-12-31T00:50:22.470Z` (`heartbeat-1.json`). Lease **retained** for steward handover; not released by this lane. |
| Other active leases | `core-schema` + `telegram-owners` held by task `C11I` lane A branch `plan/rev4.8/C11I` pid 7584; `ocr-prep-toolchain` held by task `OCR-03` lane B branch `plan/rev4.8/OCR-03` pid 21864 — disjoint from OCR-04 (OCR-04 owns only new `docs/review/ocr-bank-inventory.md` + `scripts/ocr-corpus/rules-proposal.json` + private ignored derived outputs; no shared lock/resource/file). No conflict. |
| Dependencies / approval | planApproved true; rev 4.8 approved; `dependsOn: ["OCR-01"]` done with evidence; card `status: ready`; V10 checkpoint reached. |
| DB / services / tools | No PostgreSQL connection, no DB created/reset (`goldsettle_stage_local` untouched), no server/ports/UI/browser, no Docker container, no GPU/Ollama, no network/provider/paid call, no tool/package install (used already-installed Tesseract 5.4.0 `eng+osd` CPU only; lane B toolchain untouched). |
| Decision | **ALLOW — work performed only after own active lease + preflight ALLOW were confirmed.** |

## Scope and changed files

| File | Change |
|---|---|
| `docs/review/ocr-bank-inventory.md` (new) | Redacted inventory document: aggregate counts only; inputs verified; method and limitations; verified corpus baseline; exhaustive 16-family structural partition (342 unique / 401 files); documented visual-inventory anchors (plan §1, single reviewer, unverified); local evidence candidates; excluded/out-of-scope strata (foreign remittance excluded per OQ-8; SMS included); TrackingRule contract and **zero** corpus-derived rules with reasons; unsupported families and data gaps; **G0 pending**; verification evidence; gates; rollback/downstream. |
| `scripts/ocr-corpus/rules-proposal.json` (new) | Schema `goldsettle-ocr-tracking-rules-proposal-v1`: `status: PROPOSED_NOT_APPROVED`, `ownerApproval {required:true, granted:false, gate:"G0"}`, `rules: []` (no corpus-derived rule proposed), 3 **synthetic-only** `syntheticSchemaFixtures` + `syntheticValidationCases`, 16 `unsupportedFamilies` (counts only), 8 `documentedVisualInventoryAnchors`, 4 `excludedOrOutOfScope` entries incl. foreign remittance excluded by OQ-8, `gaps`, privacy flags. No private values/sample ids/paths; ASCII only. |
| `handoffs/OCR-04.md` (this file; docs-only commit) | Redacted handoff. |
| Private derived outputs (ignored, NOT committed) | Worktree `sample/derived/ocr-bank-inventory/features.json` (local numeric features + allowlisted keyword flags; no raw OCR text/paths); canonical `sample/derived/ocr-bank-inventory-proposed.json` (`goldsettle-ocr-inventory-v1`, 16 rows / 401 opaque sample ids, validated; proposal for owner review); local evidence `%TEMP%/gs-evidence/c/OCR-04/ocr04-prep-20261231/`. Confirmed ignored (`git check-ignore` → `.git/info/exclude:9:/sample/`); `git ls-files sample` = 0 in worktree and main checkout. |

No `server/`, `web/`, `tests/`, existing script, tracker, `progress.json`, `tasks/` or docs edited. No new repo validator/test file added (owned files restricted to the two deliverables); the validation script lives in the local evidence dir (SHA-256 `9795d2e173b7e0e349f20c9404c65ad1133d696eda961fa4a30885a5404f3be2`).

## Inputs and verification (local, read-only)

- OCR-01 canonical private derived artifacts (`ocr-corpus-manifest.json`, `ocr-corpus-summary.json`, `ocr-inventory-template.json`, `ocr-label-tasks.jsonl`) read from the git-ignored derived dir; their file SHA-256 digests were computed locally and kept only in local evidence (`derived-input-digests.txt`), not in the repository.
- Verification (`verify_derived.py`, `python -I`, exit 0; `derived-verification.json`): corpus images re-hashed **401 files / 342 unique SHA**, 0 unmatched vs manifest, SHA sets equal; manifest file ids recomputed and **401/401 matched**, 0 mismatches; exact groups **50 / 109 / 59** extra; dHash **43 clusters / 121 unique**; manifest & summary **0 non-ASCII**; provenance chat-attached 325 / root-unlinked 76; chat link entries 327; 0 image errors.
- `manifest.py summary --manifest …` recomputed vs stored summary → identical. `label.py inventory-validate` on template → `{"rows": 0, …}`.

## Local analysis performed (summarised from `docs/review/ocr-bank-inventory.md`)

- Local CPU-only feature pass over all 342 unique images (Pillow/numpy pixel statistics + `tesseract -l eng --psm 11`, `OMP_THREAD_LIMIT=1`): background whiteness bands, dominant saturated accent hue, orientation, text-band count, near/exact duplicate membership, allowlisted token flags, ASCII digit-run length histograms (no raw text stored/printed).
- **Exhaustive structural partition** F01–F16 (background {dark, mid, white} × accent {none, orange-red, green, cyan, blue-violet, magenta-red}) covers **342 unique / 401 files**: dark-bg 181/217, mid-bg 10/11, white-bg 151/173. All families: `bank/form/version = unknown`, `trackingRule = unsupported-unknown-no-rule`.
- **Documented plan §1 visual anchors** (single reviewer, not re-verified): Mellat app, Saman family (`b`/`btransfer`/SMS), `bam.ir` orange, Refah Kargaran, Bank Maskan, "H"-logo, paper slips, SMS — all unverified locally; none gets a rule.
- **Local evidence candidates (identity unverified):** Refah Kargaran Latin-token co-occurrence 10 unique / 13 files (`refah`+`kargaran` 10/10, `bank` 9/10; crosses F04/F05/F11/F15); white-bg orange-accent F16 17/18 (consistent with `bam.ir orange`, no `bam` token); largest colored white-bg blue/cyan block F11+F12 47/58; white-bg low-color F15 49/51 (SMS not isolable vs ≈9 visual-triage); dark/photo strata F01–F06 181/217 (paper slips/others not separable).
- **Excluded/out of scope:** foreign-currency remittance excluded per OQ-8 (not isolable locally; never gets a rule/auto-pass); non-receipt bank docs/unrelated/unclear not isolable locally; SMS included per OQ-8 but not isolable locally (no Persian OCR).
- **TrackingRule:** contract documented from `server/PaymentMatching.cs` (7 camelCase keys, trimmed ≤512, `Field ∈ {tracking, reference, transaction}`, unique `RuleKey` key, anchored `\A(?:…)\z` `CultureInvariant | NonBacktracking` 100 ms regex, `Digits` normalization, `RuleKey(Label)` match). **0 corpus-derived rules proposed**; label-token OCR found `tracking` 2, `transaction` 2, `reference` 0 images and **0** images with such token + ≥ 8-digit ASCII run; no Persian OCR / no labels; patterns/labels would be invented. 3 synthetic fixtures included only for schema validation.

## Commands and observed outputs (final, frozen files)

- `node scripts/concurrency-check.mjs --task OCR-04 --lane C --branch plan/rev4.8/OCR-04 --json` → exit 0, **ALLOW** (see preflight).
- `node scripts/concurrency-check.mjs heartbeat --task OCR-04 --lane C --branch plan/rev4.8/OCR-04 --pid 3036 --ttl-seconds 3600 --json` → exit 0, `decision: ALLOW`, expiry `2026-12-31T00:50:22.470Z`.
- `python -I <evidence>/verify_derived.py <manifest> <summary> <corpus>` → exit 0; 401/401 ids, 342 unique SHA, summary identical, 0 non-ASCII (`derived-verification.json`).
- `python -I scripts/ocr-corpus/manifest.py summary --manifest <manifest>` → exit 0; equals stored summary.
- `python -I <evidence>/validate_rules.py scripts/ocr-corpus/rules-proposal.json` → **exit 0, PASS, 192 checks, 0 failed** (schema/status/G0-pending/`rules=[]`/3 synthetic fixtures valid incl. pattern match+reject cases/families sum 342 & 401/SMS included anchor/FX excluded OQ-8/privacy scan ASCII no opaque ids no digests no paths) (`rules-validation.json`).
- `python -I scripts/ocr-corpus/label.py inventory-validate --file <canonical private proposed registry>` → exit 0, `{"rows": 16, "banks": 1, "forms": 16, "versions": 1}` (401 unique opaque sample ids, 0 duplicates); file stays ignored/private.
- `python -B -m unittest tests.test_ocr_manifest tests.test_receipt_eval tests.test_sandbox` → **48 tests, 48 passed, 0 failed, 0 skipped** (7.1 s) — existing Python tooling/evaluator unchanged.
- `git ls-files -- sample` (worktree and main checkout) → empty; `git check-ignore` on the private outputs → ignored under `.git/info/exclude:9:/sample/`.
- Graphify: **N/A (recorded)** — only a Markdown document and a JSON proposal changed; no code/test source changed ("Documentation-only edits do not require regeneration"); `graphify-out` never committed.

## Gates

| Gate | Status | Evidence |
|---|---|---|
| G0 owner/UI gate | **pending — owner approval REQUIRED, NOT granted** | Preparatory card authorized under rev 4.8 §AA with preflight ALLOW + own lease; **G0 owner approval of the filled bank/template registry and `TrackingRule` records is not granted**; proposal only; zero rules proposed; no auto-pass enabled; final closure waits on owner approval. |
| G1 build | n/a (recorded) | Docs + JSON proposal only; no product/web/test build; `python -I` validation executes. |
| G2 L2 focused | pass (local validation) | `validate_rules.py` PASS 192/0; `verify_derived.py` PASS; `inventory-validate` PASS 16 rows; no host API/PostgreSQL involved (local prep analysis — DB/server mode n/a). |
| G3 real browser→API→PostgreSQL E2E | n/a (recorded) | No screen, API, app or DB changed. |
| G4 regression | pass (card scope) | Existing Python tests 48/48 pass; only the 2 new owned files changed; full backend suite/L3-real round not applicable/not run (no product/existing surface changed; prep docs/JSON card). No test/assertion/gate removed or weakened. |
| G5 graphify | n/a (recorded) | No source/test code changed; documentation-only edits do not require regeneration; nothing staged for graphify. |
| G6 synthetic/mock safety | pass | Aggregate counts + synthetic fixtures only in repo; no private values/sample ids/paths/timestamps in repo; no raw image/chat passed to external model/provider; local-only CPU tools; no GPU/Ollama/network/paid/installs; `git ls-files sample` = 0; no secrets; `.claude/` untracked, never staged; no DB/server/UI touched. |
| G7 handoff + commit + push | **partial — branch-only local commits (per instruction)** | Implementation commit (2 files) + handoff commit on `plan/rev4.8/OCR-04`; **not pushed, not merged, tracker NOT edited** (lane-only instruction; single integration steward handles merge/tracker/publication/remote SHA). Lease `ocr-prep-rules` retained for steward. |

## Failures and skipped checks

- Phase A fixes before freeze: (1) feature-extraction script sort-key bug (`min(x["id"] …)` over dict) fixed before the single extraction run (342 unique processed, 0 feature errors); (2) first `validate_rules.py` run failed 2 checks because the digit-probe list was hard-coded (`0000000000`/`1234567890123456`) and did not cover 6-/8-digit fixture patterns — probe generalized to lengths 1..40 + wrap probe; rerun **PASS 192/0**. No change to the committed proposal or doc semantics.
- `python -I -m unittest …` cannot import repo modules under `-I` (isolated mode drops cwd from `sys.path`); reran the existing tests normally with `python -B -m unittest` → 48/48 pass. Validation scripts themselves ran with `python -I`.
- Skipped (explicitly N/A): G3; full backend suite/L3-real round/dotnet/web builds (docs+JSON prep card, no product/existing surface changed); graphify (docs only); DB upgrade n/a (`CurrentSchemaVersion` untouched, `goldsettle_stage_local` untouched); external D10/P01 untouched; GPU/Ollama and tool installs not used.

## Unresolved, data gaps and owner review

- **G0 owner approval PENDING:** owner must review the 16 structural families, 8 visual anchors and gap list, and approve (or redirect) the registry vocabulary and later concrete `TrackingRule` records. Until then no family is supported and no rule may be enabled; final closure remains blocked on G0.
- **Data gaps (explicit):** no Persian OCR locally (`Tesseract 5.4.0 eng+osd` only; Windows OCR `en-US` only); Latin-token OCR weak (0 images with tracking/reference/transaction token + ≥ 8-digit run); OCR-01 labels empty (401 tasks, 0 labels); no per-family counts in approved inputs; SMS family, foreign remittance, non-receipt/unrelated/unclear strata not isolable locally; all 16 structural families and 8 visual anchors have unknown/unverified bank/form/version and no rule.
- **To produce rule proposals later:** OCR-03 `fas` toolchain and/or human double-label + adjudication (OCR-01 label tooling, existing S11 double-review/tie-break), human visual confirmation of family membership, owner-approved `bank/method/form/version` vocabulary, then `TrackingRule` records with printed-label + digit-pattern evidence → owner G0 approval → later implementation cards (OCR-09/D13, flag OFF), never this card.
- **Steward handover:** branch `plan/rev4.8/OCR-04` left local (not pushed); tracker untouched; update tracker `OCR-04` gates/evidence/commitSha only if steward assigns; G0 remains pending (do not mark done without owner approval per instruction "G0 ... REQUIRED before ... final closure"). Lease `ocr-prep-rules` (task OCR-04 lane C pid 3036) retained; steward to release after integration. No next card started.

## Database / config / rollback

- **DB affected:** No. No schema version change (`CurrentSchemaVersion` untouched), no application DB connection/write, no migration, no config/credential change, app not started/stopped.
- **Config/credential:** none changed; `rules-proposal.json` is not loaded by the app and must never be applied without owner G0 approval.
- **Rollback:** revert the branch commits (two new files only; no existing file touched). Optional: delete private ignored derived outputs (`sample/derived/ocr-bank-inventory/` in worktree; canonical `sample/derived/ocr-bank-inventory-proposed.json`).

## Commit and publication

- Implementation commit: `b7bab8a620f23df400bd3db5fd0c8baa3077324b` (branch `plan/rev4.8/OCR-04`, parent `7b37fb200813bc9e0813c440e30bfb35b0492203`, exactly `docs/review/ocr-bank-inventory.md` + `scripts/ocr-corpus/rules-proposal.json`, +991 lines). Local only; **not pushed, not merged**.
- Handoff commit: `4d45c885bbc27dbf964748ea24cce0a6488fc4cc` (docs-only commit on `plan/rev4.8/OCR-04`; `handoffs/OCR-04.md` only); a final docs-only SHA-record commit follows to record this handoff commit SHA (same pattern as OCR-01/OCR-02).
- Integration steward: review/merge branch `plan/rev4.8/OCR-04` per lane protocol; keep **G0 pending** until owner approval is recorded in `OWNER-DECISIONS.md` and this handoff; do not enable any rule; release lease after integration. This session stops after OCR-04 and does not start another card.