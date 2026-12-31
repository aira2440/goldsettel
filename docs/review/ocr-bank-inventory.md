# OCR-04 — Bank × form × version inventory and per-family TrackingRule proposal (prep)

- **Task / revision / owner gate:** `OCR-04` — preparatory card (owner 2026-12-30; revision 4.8 APPROVED WITH CONDITIONS, `OWNER-DECISIONS.md` §AA; tracker `revisionApproval` rev 4.8 `approved: true`). `dependsOn: OCR-01` (done, verified publication `9f368ae4…`); `parallelClass: SEQUENTIAL`; `resources: ocr-prep-rules`; `wave: W0`; `preparatory: true`. Model/effort: `claude-sonnet-5-6`, owner latest instruction **HIGH** effort (supersedes card `medium`). Branch `plan/rev4.8/OCR-04`, worktree `D:/Project/goldsettel-wt/OCR-04`, starting SHA `7b37fb200813bc9e0813c440e30bfb35b0492203` (= `origin/main`).
- **Owner gate status — G0 PENDING (NOT GRANTED):** owner approval of the filled bank/template registry and `TrackingRule` records is **REQUIRED before any auto-pass rule is enabled and before final closure**. This card delivers **proposals for owner review only**. No bank/template row and no `TrackingRule` record is approved or enabled; `PaymentMatchingSettings`, application configuration, feature flags and product behavior are untouched.
- **Status banner:** **PROPOSAL ONLY — NOT APPROVED — NO AUTO-PASS ENABLED.** Scope is local/private analysis and proposals; no product code, no tracker edit, no application DB edit, no new bank/financial behavior, no external model/provider call, no GPU/Ollama, no paid service, no tool install affecting lane B (`ocr-prep-toolchain` held by OCR-03).
- **Owned files (committed):** `docs/review/ocr-bank-inventory.md` (this document; aggregate counts only) and `scripts/ocr-corpus/rules-proposal.json` (schema-valid proposal, zero corpus-derived rules, synthetic schema fixtures only). Handoff: `handoffs/OCR-04.md`.

## Privacy and local-processing statement

- Only **redacted aggregate counts** and **synthetic fixtures** enter the repository. No raw images, chat text, filenames, paths, timestamps, amounts, tracking numbers, senders or other private values are present here or in `scripts/ocr-corpus/rules-proposal.json`.
- The private corpus (`sample/`, locally excluded; `git ls-files sample` = 0) was processed **only** by local privacy-preserving tools on this machine: Python 3.14.6, Pillow 12.1.1, numpy 2.4.6 and the already-installed CPU binary Tesseract 5.4.0 (`eng` + `osd`; `--psm 11`, `OMP_THREAD_LIMIT=1`). No image, chat text or receipt content was viewed by or sent to any external model/provider; raw OCR text was never written to disk or emitted — only numeric image features and allowlisted keyword flags were kept in a private, git-ignored derived file.
- No GPU, no Ollama/local LLM, no network, no paid service, no package/tool installation. Existing toolchain installed state was not modified (lane B owns `ocr-prep-toolchain`).
- All sample identifiers remain opaque OCR-01 manifest ids (`f-…`) and live only in private derived artifacts under ignored `sample/derived/` (never committed). The public proposal refers only to structural family IDs `F01`–`F16` and aggregate counts.

## Inputs and integrity verification

Inputs read locally from the canonical OCR-01 derived artifacts (git-ignored `sample/derived/`). File SHA-256 digests of these private derived files were computed locally and are recorded only in the local evidence dir (`derived-input-digests.txt`), not in the repository:

| Input (private derived; not committed) | Bytes | Role |
|---|---|---|
| `ocr-corpus-manifest.json` | 470,039 | Opaque per-file manifest (401 entries; hashes, dimensions, dHash, exact groups, chat link provenance) |
| `ocr-corpus-summary.json` | 2,206 | OCR-01 aggregate summary |
| `ocr-inventory-template.json` | 681 | Empty `goldsettle-ocr-inventory-v1` template (0 rows) |
| `ocr-label-tasks.jsonl` | 107,431 | 401 opaque unlabeled task rows (0 labels) |

Verification performed locally against the private corpus (read-only; no raw paths/hashes of individual files emitted):

| Check | Result |
|---|---|
| Corpus image files re-hashed locally | 401 files; 342 unique SHA-256; 0 unmatched vs manifest; SHA set equal = true |
| Manifest file ids recomputed (`f-<sha256("file:"+relative)[:16]>`) | 401/401 matched; 0 mismatches |
| Exact-duplicate groups recomputed | 50 groups / 109 files / 59 extra occurrences — equals summary |
| dHash cluster totals recomputed from manifest | 43 clusters / 121 unique SHA — equals summary |
| `manifest.py summary --manifest …` vs stored summary | byte-equal after canonical key sort |
| Manifest/summary non-ASCII characters | 0 (manifest and summary are opaque ASCII) |
| `label.py inventory-validate` on template | valid, 0 rows |

Approved non-private inputs: OCR plan §1 observed facts (single-reviewer visual triage, thumbnails ±), `server/PaymentMatching.cs` `TrackingRule` contract, OQ-2/OQ-8 (`OWNER-DECISIONS.md` §X), `docs/review/2026-12-30-ocr-receipt-reading-service-plan.md`. No per-family quantitative counts or per-image visual labels exist in any approved input — only the qualitative plan §1 list (see anchors below).

## Method and limitations

1. **Structural description (deterministic, reproducible).** For each of the 342 unique SHA-256 images the local script computed pixel statistics on a ≤512 px downscale with Pillow/numpy: near-white background share (`white ≥ 235` on all RGB channels), saturated-color share and dominant hue bin (`sat ≥ 0.30`, `max RGB ≥ 60`), quantized color count, luma entropy, edge mean, border standard deviation, dark-row text-band count, dimensions/aspect, plus manifest dHash cluster / exact group membership and a local CPU `tesseract -l eng --psm 11` pass recording only counts and allowlisted keyword flags (no raw text).
2. **Structural family definition.** `background` = `white-bg` (near-white share ≥ 0.5), `mid-bg` (0.1–0.5), `dark-bg` (< 0.1). `accent` = dominant hue bin of saturated pixels when colored share ≥ 0.01, else `no-accent`; bins: `orange-red` 0–60°, `green` 60–150°, `cyan` 150–210°, `blue-violet` 210–300°, `magenta-red` 300–360°. The 3 × 6 grid gives 16 non-empty families (F01–F16) that **exhaustively partition** all 342 unique images and 401 files (no image omitted, each in exactly one family).
3. **What this is NOT.** Structural families are measurable proxy features, **not ground truth** `bank`/`form`/`version`. No local tool can name the issuing bank from the image without approved evidence, and bank inference from a logo alone is prohibited (`OCR-NO-11`).
4. **Tool limitations encountered (data gaps):** Tesseract has only `eng` + `osd` (no `fas`), and Windows built-in OCR exposes only `en-US`; Persian printed labels, Persian-digit runs and SMS/chat text are not readable locally in this card. Latin-token OCR over Persian text is noisy; `tracking`/`transaction` tokens appeared in at most 2 unique images each, `reference` in 0, and **0** images had a tracking/reference/transaction token together with an ≥ 8-digit ASCII run. 54 unique images had some ASCII digit run ≥ 6 characters, but without the printed label or ground truth these cannot define a tracking pattern. OCR-01 label tasks are unlabeled (0 labels; double-label + adjudication pending). A single reviewer's visual triage exists only as the plan §1 aggregate/qualitative summary; it was not re-run or re-verified here.

## Corpus baseline (verified from OCR-01 manifest)

| Aggregate | Value |
|---|---|
| Files | 401 (root 76, nested export 325; jpeg 57, jpg 344; 32,491,676 bytes) |
| Unique SHA-256 | 342 (59 duplicate extra occurrences) |
| Exact-duplicate groups / files | 50 / 109 (48 cross-bucket groups) |
| dHash clusters (threshold 6) / unique SHA / files | 43 / 121 / 132 (largest cluster 9 unique SHA) |
| Orientation (unique) | portrait 282, landscape 52, square 8 |
| Dimensions | 194 unique; 401 readable; 0 image errors |
| Chat linkage | 325 files chat-attached (327 link entries; 2 repeated refs), 76 root-unlinked, 0 nested-unlinked |
| Unlabeled annotation tasks (OCR-01) | 401 rows, 0 labeled |

## Structural family inventory (exhaustive; covers 100 % of the corpus)

All rows: `bank = unknown`, `form = unknown`, `version = unknown`, `trackingRule = unsupported-unknown-no-rule`; **no rule proposed**; **G0 owner approval pending**. Counts are unique images / manifest file entries (duplicates counted); orientation = P/L/S; clusters/groups = count of OCR-01 near-duplicate clusters / exact-duplicate groups touching the family.

| Family | Background | Accent hue | Unique | Files | Orient P/L/S | Median text bands | Near-dup clusters | Exact groups | Refah-Kargaran Latin-token images |
|---|---|---|---|---|---|---|---|---|---|
| F01 | dark-bg | blue-violet | 22 | 26 | 19/2/1 | 1 | 2 | 3 | 0 |
| F02 | dark-bg | cyan | 17 | 18 | 16/1/0 | 1 | 2 | 1 | 0 |
| F03 | dark-bg | green | 14 | 20 | 6/7/1 | 2 | 1 | 6 | 0 |
| F04 | dark-bg | magenta-red | 5 | 5 | 5/0/0 | 13 | 0 | 0 | 2 |
| F05 | dark-bg | no-accent | 65 | 81 | 44/20/1 | 7 | 12 | 14 | 3 |
| F06 | dark-bg | orange-red | 58 | 67 | 54/4/0 | 4 | 5 | 9 | 0 |
| F07 | mid-bg | blue-violet | 1 | 1 | 0/1/0 | 1 | 0 | 0 | 0 |
| F08 | mid-bg | cyan | 1 | 1 | 0/1/0 | 2 | 0 | 0 | 0 |
| F09 | mid-bg | no-accent | 7 | 8 | 7/0/0 | 17 | 1 | 1 | 0 |
| F10 | mid-bg | orange-red | 1 | 1 | 1/0/0 | 11 | 0 | 0 | 0 |
| F11 | white-bg | blue-violet | 10 | 13 | 9/1/0 | 8 | 1 | 2 | 3 |
| F12 | white-bg | cyan | 37 | 45 | 35/1/1 | 4 | 6 | 5 | 0 |
| F13 | white-bg | green | 8 | 8 | 8/0/0 | 9 | 3 | 0 | 0 |
| F14 | white-bg | magenta-red | 30 | 38 | 29/1/0 | 4 | 5 | 7 | 0 |
| F15 | white-bg | no-accent | 49 | 51 | 33/12/4 | 10 | 8 | 1 | 2 |
| F16 | white-bg | orange-red | 17 | 18 | 16/1/0 | 11 | 3 | 1 | 0 |
| **Total** | | | **342** | **401** | **282/52/8** | — | **43 distinct** (49 row memberships; clusters may span families) | **50** | **10** |

Aggregated background groups: dark-bg 181 unique / 217 files; mid-bg 10 / 11; white-bg 151 / 173. The private (ignored) `goldsettle-ocr-inventory-v1` companion registry maps each `F01`–`F16` row to its opaque OCR-01 sample ids (401 ids total, 0 duplicates; `label.py inventory-validate` → `{"rows": 16, "banks": 1, "forms": 16, "versions": 1}`); it is **not** committed and is a proposal for owner review only.

## Documented visual-inventory anchors (plan §1; single reviewer, not re-verified locally)

The approved OCR plan §1 records a single-reviewer thumbnail triage: ≈202 digital receipts (162 native screenshot/web print, 31 photo-of-screen, 9 SMS), ≈105 paper slips, ≈2 foreign-currency remittances, ≈5 non-receipt bank documents, ≈24 unrelated, ≈4 unclear (sums to 342 unique). Brands listed qualitatively: Bank Mellat mobile app (largest), Saman family (`b` / `btransfer` / SMS), `bam.ir` orange, Refah Kargaran, Bank Maskan, "H"-logo bank, several paper-slip banks. No per-family counts or per-image membership exist in approved inputs, and **none** of these anchors is verified here:

| Anchor | Included? | Local corroboration in this card | Bank / form / version | Tracking rule |
|---|---|---|---|---|
| Mellat mobile app (largest) | yes | none specific; candidates F11/F12 (white-bg blue/cyan accents, 47 unique / 58 files) and other colored white-bg families; identity unverified | unverified-candidate / digital-receipt-candidate / unknown | none (unsupported-unknown) |
| Saman family (`b`, `btransfer`, SMS) | yes | none; subforms not separable locally | unverified-candidate / subforms unresolved / unknown | none |
| `bam.ir` orange | yes | F16 (white-bg orange-red, 17 unique / 18 files) is a consistent structural candidate; 0 local OCR tokens `bam`/`bam.ir`; identity unverified | unverified-candidate / digital-receipt-candidate / unknown | none |
| Refah Kargaran | yes | 10 unique / 13 files where local `eng` OCR tokens `refah` + `kargaran` co-occur 10/10 (also `bank` 9/10); portrait 10/10; spread across F04 (2), F05 (3), F11 (3), F15 (2); identity candidate only | unverified-candidate / mixed candidate / unknown | none |
| Bank Maskan | yes | none specific | unverified-candidate / unknown / unknown | none |
| "H"-logo bank | yes | none specific; logo-only identity prohibited (`OCR-NO-11`) | unknown / unknown / unknown | none |
| Paper slips (several banks) | yes | dark/photo-like strata F01–F06 (181 unique / 217 files) plausibly contain paper slips; not separable from photos/unrelated locally | unknown / paper-slip-candidate / unknown | none |
| SMS family | yes (OQ-8) | not isolable locally; text-like low-color white-bg candidate F15 has 49 unique / 51 files vs ≈9 SMS in the visual triage; no Persian OCR (`fas` missing) | unknown / sms / unknown | none |

Cross-cutting local signals: the only brand-name token evidence is the `refah` + `kargaran` candidate above (10 unique / 13 files); all other allowlisted bank tokens were ≤ 3 images or ambiguous noise (e.g., `bank` 24, `transfer` 12, `saderat` 3, `mellat` 2 — insufficient for identity). Digit evidence: ASCII run length counts (Tesseract `eng`, corpus-wide) are dominated by short runs (length 3: 805, 4: 306, 5: 69, 6: 33, 7: 23, 8: 20, ≥ 9: 71); 94 unique images have a run ≥ 5 digits and 54 a run ≥ 6, but no run can be attributed to a printed tracking label.

## Excluded and out-of-scope strata

| Stratum | Policy | Local status |
|---|---|---|
| Foreign-currency remittance | **Excluded (OQ-8 / OCR-MUST-35):** never supported, never gets a rule, never auto-passes. Plan visual triage ≈2 (±). | Cannot be isolated locally; remains excluded and unsupported; no rule proposed. |
| Non-receipt bank documents (≈5 ±) | Not receipts / out of supported scope | Cannot be isolated locally; no rule. |
| Unrelated images (≈24 ±) | Out of scope | Cannot be isolated locally; no rule. |
| Unclear images (≈4 ±) | Unsupported pending human classification | Cannot be isolated locally; no rule; manual review only. |

These strata are structurally inside F01–F16 (the partition is exhaustive over all images) but carry no bank/form/version or rule support. Local aggregate counts alone must not be read as receipt counts.

## TrackingRule contract and proposals

`TrackingRule` contract (`server/PaymentMatching.cs:7`, `CompileTrackingRules`, `EffectiveIdentifier`, `AccountFormat.Digits`): 7 fields `Bank, Method, Form, Version, Field, Label, Pattern` (JSON config via `JsonSerializerDefaults.Web` → camelCase keys; `PilotSettings` uses `UnmappedMemberHandling.Disallow`, so exactly these 7 keys). Constraints: all strings non-empty, trimmed, ≤ 512 chars; `Field ∈ {tracking, reference, transaction}`; unique key `(RuleKey(Bank), RuleKey(Method), RuleKey(Form), RuleKey(Version))` with `RuleKey = Trim().ToUpperInvariant()`; `Pattern` compiled as `\A(?:Pattern)\z` with `CultureInvariant | NonBacktracking` and 100 ms timeout; identifier must pass `IdentifierComplete`; pattern is tested against `AccountFormat.Digits(raw)` (Persian/Arabic-Indic digits mapped to ASCII, other characters kept); `Label` is compared by `RuleKey` with the raw printed label observed for the field.

- **Corpus-derived rules proposed: 0** (`rules: []`). Rationale: for every family and every visual anchor, at least one required rule field lacks verified evidence — the approved bank/method/form/version identifiers, the printed raw label that `Label` must match (`RuleKey`), the field (`tracking`/`reference`/`transaction`), and the digit pattern. No family has an observed tracking label plus digit-run evidence; reading Persian labels is impossible locally (`fas` missing; no labels in OCR-01 tasks). Proposing any pattern or label now would invent ground truth and rules, which is prohibited (owner instruction; `OCR-NO-11`, `OCR-NO-13`). All 16 structural families and all 8 anchors are marked `unsupported-unknown-no-rule` with the missing-evidence list.
- **Schema-valid synthetic fixtures (3 records)** are included in `scripts/ocr-corpus/rules-proposal.json` under `syntheticSchemaFixtures` with `syntheticValidationCases` solely to exercise the `TrackingRule` shape, uniqueness and pattern contract in the validator (`SYNTHETIC BANK A/B/C`, `PAYA/SATNA`, `[0-9]{6}`, `[0-9]{8}`, `[0-9]{10,16}`). They are **synthetic, not derived from the corpus, not proposed rules, and must never be loaded into configuration**.
- **Evidence required before a family can get a proposed rule (all must be recorded):** approved registry vocabulary for `bank`/`method`/`form`/`version`; per-family double-labeled + adjudicated samples (OCR-01 label tooling, existing S11 double-review + tie-break rule) with the printed raw tracking label; field choice; digit-only pattern confirmed across labeled samples (leading zeros preserved; Persian digits normalized by `AccountFormat.Digits`); human visual confirmation of family membership; then owner **G0 approval** of the filled registry and of each `TrackingRule` record. Enablement in runtime belongs to later cards (`OCR-09`, `D13`/`OCR-12` with flag OFF), never to this card.
- **G0 owner approval: PENDING — NOT GRANTED.** Nothing in this proposal is approved or enabled; final closure waits on owner review.

## Unsupported families and data gaps

1. All 16 structural families (F01–F16): bank unknown, form unknown, version unknown, no rule.
2. All 8 documented visual anchors (Mellat app, Saman family subforms, bam.ir orange, Refah Kargaran, Bank Maskan, H-logo bank, paper slips, SMS): unverified locally, no rule.
3. SMS family included per OQ-8 but not isolable locally (≈9 visual-triage vs 49-image text-like F15 candidate).
4. Foreign-currency remittance excluded per OQ-8 but not isolable locally (must stay unsupported/excluded).
5. Non-receipt bank documents, unrelated, unclear strata not isolable locally.
6. No Persian OCR locally (`Tesseract 5.4.0 eng+osd` only; Windows OCR `en-US` only); Latin-token OCR noisy (0 images with tracking/reference/transaction token + ≥ 8-digit run).
7. No ground-truth labels (OCR-01 tasks unlabeled: 401 rows, 0 labels); no per-family counts in approved inputs.
8. Owner G0 approval of the filled bank/template registry and `TrackingRule` records not granted.

## Verification commands and recorded evidence

| Check | Result |
|---|---|
| `python -I <evidence>/validate_rules.py scripts/ocr-corpus/rules-proposal.json` | exit 0 — **PASS**, 192 checks, 0 failed: schema/status, `ownerApproval.granted=false` (G0 pending), `rules=[]`, 3 synthetic fixtures valid (7 exact keys, trimmed, ≤512, allowed `Field`, unique `RuleKey`, pattern compiles anchored, NonBacktracking-compatible, synthetic match/reject cases), 16 families sum 342 unique / 401 files, SMS anchor included, foreign remittance excluded by OQ-8, privacy scan (no `f-/r-/d-/x-` opaque ids, no 64-hex digests, no path literals, ASCII-only) (`rules-validation.json`). |
| `python -I <evidence>/verify_derived.py <manifest> <summary> <corpus>` | exit 0 — 401 files / 342 unique SHA; 401/401 ids recomputed and matched; summary identical; 0 non-ASCII (`derived-verification.json`). |
| `python -I scripts/ocr-corpus/label.py inventory-validate --file <private proposed registry>` | exit 0 — `{"rows": 16, "banks": 1, "forms": 16, "versions": 1}`; registry stays in ignored `sample/derived/` (not committed). |
| `python -I scripts/ocr-corpus/label.py inventory-validate --file <ocr-inventory-template.json>` | exit 0 — `{"rows": 0, "banks": 0, "forms": 0, "versions": 0}`. |
| `python -B -m unittest tests.test_ocr_manifest tests.test_receipt_eval tests.test_sandbox` | 48 tests, 48 passed, 0 failed, 0 skipped (7.1 s) — existing Python tooling/evaluator unchanged and green. |
| `git ls-files -- sample` (worktree and main checkout) | empty — 0 tracked private files. |
| Graphify | **N/A (recorded):** only a Markdown document and a JSON proposal changed; no code or test source changed, so graphify regeneration/`--check` is not applicable per AGENTS.md ("Documentation-only edits do not require regeneration"). No `graphify-out` committed. |
| Validator script | `validate_rules.py` kept in local evidence dir (`%TEMP%/gs-evidence/c/OCR-04/ocr04-prep-20261231/`), SHA-256 `9795d2e173b7e0e349f20c9404c65ad1133d696eda961fa4a30885a5404f3be2`; no extra file added to the repository (owned files unchanged). |

Local run id: `ocr04-prep-20261231` (`%TEMP%/gs-evidence/c/OCR-04/ocr04-prep-20261231/`): `preflight.json`, `lease-status-before.txt`, `heartbeat-1.json`, `derived-verification.json`, `derived-summary-recomputed.json`, `derived-input-digests.txt`, `families-aggregate.json`, `rules-validation.json`, `validate_rules.py`, `verify_derived.py`.

## Gates

| Gate | Status | Evidence |
|---|---|---|
| G0 owner/UI gate | **pending (owner approval required, not granted)** | Preparatory card authorized by rev 4.8 APPROVED WITH CONDITIONS §AA (V10 merged; preflight ALLOW; lease active); **G0 owner approval of the filled bank/template registry and `TrackingRule` records is explicitly NOT granted** — proposal delivered for owner review; no auto-pass enabled; final closure waits on owner approval. |
| G1 build | n/a (recorded) | Documentation/JSON proposal only; no product/web/test build applicable; validator script runs under `python -I`. |
| G2 L2 focused | pass (local validation) | `validate_rules.py` → PASS 192/0; derived verification PASS; `inventory-validate` PASS 16 rows; existing Python regressions 48/48. No host API/PostgreSQL involved (preparatory local analysis only — DB/server mode n/a). |
| G3 browser→API→PostgreSQL E2E | n/a (recorded) | No screen, API, app or DB changed. |
| G4 regression | pass (card scope) | Existing Python tests 48/48 pass; no existing source/test changed (`git diff` limited to the two new owned files); full backend suite/L3-real round not applicable to a local docs/JSON prep card and not run (no product surface changed). |
| G5 graphify | n/a (recorded) | Documentation-only + JSON proposal; no source/test change; nothing staged for graphify; `graphify-out` never committed. |
| G6 synthetic/mock safety | pass | Aggregate counts + synthetic fixtures only; no private values/sample ids/paths in repo; `git ls-files sample` empty; no external model/provider/upload; no GPU/Ollama; no paid service; no tool install; no DB/server/UI; no secrets; `.claude/` untracked and never staged. |
| G7 handoff + commit + push | **partial — branch-only local commit (per instruction)** | Implementation commit (2 owned files) + handoff commit on branch `plan/rev4.8/OCR-04`; **not pushed, not merged, tracker NOT edited** (branch-only instruction; single integration steward handles merge/tracker/publication). Lease `ocr-prep-rules` retained for steward; not released by this lane. |

## Rollback and downstream

- **Rollback:** revert the branch commits (two new files only; no existing file touched). Optional: delete the private ignored derived outputs under `sample/derived/` (worktree `sample/derived/ocr-bank-inventory/` and canonical `ocr-bank-inventory-proposed.json`).
- **Downstream:** `OCR-05`, `OCR-09A/B`, `OCR-13A/B`, `OCR-16A`/`OCR-17` consume the approved registry/rules. Until the owner grants G0 approval of the filled registry and any `TrackingRule` records, no family is supported and no rule may be enabled; this card neither activates nor blocks any existing runtime behavior.
- **Next step for owner:** review the 16 structural families, the 8 visual anchors and the gap list; approve (or redirect) the registry vocabulary (`bank`/`method`/`form`/`version`) and, after Persian OCR/human double-label evidence exists, review concrete `TrackingRule` records; record G0 decision in `OWNER-DECISIONS.md` and the handoff.