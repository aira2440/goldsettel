# OCR-04 — Bank × form × version inventory and per-family TrackingRule proposal (prep)

- **Task / revision / owner gate:** `OCR-04` — preparatory card (owner 2026-12-30; revision 4.8 APPROVED WITH CONDITIONS, `OWNER-DECISIONS.md` §AA; tracker `revisionApproval` rev 4.8 `approved: true`). `dependsOn: OCR-01` (done, verified publication `9f368ae4…`); `parallelClass: SEQUENTIAL`; `resources: ocr-prep-rules`; `wave: W0`; `preparatory: true`. Model/effort: `claude-sonnet-5-6`, owner latest instruction **HIGH** effort (supersedes card `medium`). Branch `plan/rev4.8/OCR-04`, worktree `D:/Project/goldsettel-wt/OCR-04`, starting SHA `7b37fb200813bc9e0813c440e30bfb35b0492203` (= `origin/main` at first start).
- **Continuation authorization (2026-12-31):** owner approved continuing the **same branch/card** for local evidence/labeling refinement at 05:02 Tehran (selection «ادامه تکمیل OCR-04»). This approval is **only** for local OCR evidence/labeling and refining OCR-04; it is **not G0 approval** of the registry or any `TrackingRule`, not authorization for auto-pass, and not implementation of the OCR service or any payment. Continuation session: new worktree session PID `12156` (previous session `167049b9` PID `3036` closed; stale lease `ocr-prep-rules` recovered by the integration steward and re-acquired for PID `12156`; runtime preflight ALLOW).
- **Owner gate status — G0 PENDING (NOT GRANTED):** owner approval of the filled bank/template registry and `TrackingRule` records is **REQUIRED before any auto-pass rule is enabled and before final closure**. This card delivers **proposals for owner review only**: one candidate `TrackingRule` for F16 derived from local Persian OCR evidence, plus two schema-shaped candidates held back pending human evidence. No bank/template row and no `TrackingRule` record is approved or enabled; `PaymentMatchingSettings`, application configuration, feature flags and product behavior are untouched.
- **Status banner:** **PROPOSAL ONLY — NOT APPROVED — NO AUTO-PASS ENABLED.** Local/private analysis and proposals; no product code, no tracker edit, no application DB edit, no new bank/financial behavior, no external model/provider call, no GPU/Ollama, no paid service, no installation/download/network call.
- **Owned files (committed):** `docs/review/ocr-bank-inventory.md` (this document; aggregate counts only) and `scripts/ocr-corpus/rules-proposal.json` (schema-valid proposal v2: 1 candidate rule, 2 pending-evidence candidates, 3 synthetic schema fixtures). Handoff: `handoffs/OCR-04.md`.

## Privacy and local-processing statement

- Only **redacted aggregate counts** and **synthetic fixtures** enter the repository. No raw images, chat text, filenames, paths, timestamps, amounts, tracking numbers, account/card numbers, senders or other private values are present here or in `scripts/ocr-corpus/rules-proposal.json`. The only non-ASCII content in the proposal is the allowlisted printed label candidate `شماره پیگیری`, stored as JSON `\u` escapes (file bytes remain ASCII).
- The private corpus (`sample/`, locally excluded; `git ls-files sample` = 0) was processed **only** by local privacy-preserving tools on this machine: Python 3.14, Pillow, and the local Tesseract 5.4.0 binary with the **isolated OCR-03 toolchain** (`%LOCALAPPDATA%/GoldSettle/ocr-toolchain` `tessdata_best` `fas` + `eng`; CPU only; `OMP_THREAD_LIMIT=1` single thread). No image, chat text, raw OCR text or receipt content was sent to any external model/provider, network or paid service; raw OCR text was analyzed **in memory and discarded** — only allowlisted token codes, digit-cluster lengths and counts were kept in a private, git-ignored derived file.
- Continuation pass was strictly low-light single-thread (no GPU, no Ollama/local LLM, no network, no paid service, no package/tool installation; isolated toolchain read-only, no change to lane B toolchain). Lane A/B heavy work (C11I/PM) was not overlapped for E2E/fixture/DB resources; no DB, server, port, UI, browser, Telegram or Kimia interaction.
- All sample identifiers remain opaque OCR-01 manifest ids (`f-…`) and live only in private derived artifacts under ignored `sample/derived/` (never committed). The public proposal refers only to structural family IDs `F01`–`F16`, allowlisted vocabulary codes and aggregate counts.

## Inputs and integrity verification

Inputs read locally from the canonical OCR-01 derived artifacts and the private OCR-04 structural registry (git-ignored `sample/derived/`):

| Input (private derived; not committed) | Role |
|---|---|
| `ocr-corpus-manifest.json` | Opaque per-file manifest (401 entries; ids, hashes, dimensions, dHash, exact groups, chat link provenance) |
| `ocr-corpus-summary.json` | OCR-01 aggregate summary |
| `ocr-inventory-template.json` | Empty `goldsettle-ocr-inventory-v1` template (0 rows) |
| `ocr-label-tasks.jsonl` | 401 opaque unlabeled task rows (0 labels) |
| `ocr-bank-inventory-proposed.json` (canonical private registry) | 16 structural rows × 401 opaque sample ids; updated privately with Persian-OCR note lines and candidate rule ids (not committed) |
| `ocr-bank-inventory/features.json` (worktree, private ignored) | Prior OCR-04 local features and English keyword hits reused for Latin token evidence |

Verification performed locally against the private corpus (read-only; counts only, no raw paths of individual files emitted):

| Check | Result |
|---|---|
| Corpus image files re-hashed locally (continuation re-verification) | 401 files; 342 unique SHA-256; 0 unmatched vs manifest; SHA set equal = true |
| Manifest file ids recomputed (`f-<sha256("file:"+relative)[:16]>`) | 401/401 matched; 0 mismatches |
| Exact-duplicate groups recomputed | 50 groups / 109 files / 59 extra occurrences — equals summary |
| dHash cluster totals recomputed from manifest | 43 clusters / 121 unique SHA — equals summary |
| Manifest/summary non-ASCII characters | 0 (manifest and summary are opaque ASCII) |
| Structural registry coverage | 16 rows / 401 unique sample ids; unique F01–F16 mapping over 342 SHA (0 cross-family SHA) |
| `label.py inventory-validate` on updated private registry | PASS — `{"rows": 16, "banks": 1, "forms": 16, "versions": 1}` |
| `label.py inventory-validate` on template | valid, 0 rows |

Approved non-private inputs: OCR plan §1 observed facts (single-reviewer visual triage, thumbnails ±), `server/PaymentMatching.cs` `TrackingRule` contract, OQ-2/OQ-8 (`OWNER-DECISIONS.md` §X), `docs/review/2026-12-30-ocr-receipt-reading-service-plan.md`. No per-image ground-truth labels exist in any approved input.

## Method and limitations

1. **Structural description (deterministic, reproducible; first pass).** For each of the 342 unique SHA-256 images: pixel statistics on a ≤512 px downscale with Pillow/numpy (near-white background share, saturated-color share and dominant hue bin, quantized color count, luma entropy, edge mean, border standard deviation, dark-row text-band count, dimensions/aspect), manifest dHash cluster / exact group membership, and a local CPU `tesseract -l eng --psm 11` pass recording only counts and allowlisted keyword flags.
2. **Structural family definition.** `background` = `white-bg` (near-white share ≥ 0.5), `mid-bg` (0.1–0.5), `dark-bg` (< 0.1). `accent` = dominant hue bin of saturated pixels when colored share ≥ 0.01, else `no-accent`; bins: `orange-red` 0–60°, `green` 60–150°, `cyan` 150–210°, `blue-violet` 210–300°, `magenta-red` 300–360°. The 3 × 6 grid gives 16 non-empty families (F01–F16) that **exhaustively partition** all 342 unique images and 401 files (no image omitted, each in exactly one family).
3. **Persian OCR evidence pass (continuation; local, CPU 1 thread).** Each of the 342 unique images was converted in memory to grayscale autocontrast (max side 1600 px; tiny images upscaled to 700 px) and passed to the isolated Tesseract 5.4.0 `fas` model (`--psm 11 --oem 1`, TSV output). Words were grouped into **visual rows by y-center** and allowlisted phrases were matched in **both left-to-right and right-to-left word orders** (Tesseract TSV word order reverses RTL phrases; the plain-text order is logical). Digit-only words were merged spatially into clusters; cluster length histograms were kept. Tracking-label rows were linked to candidate digit clusters by (a) same visual row, (b) label-row **crop re-OCR** (`fas+eng --psm 7`, crop upscaled to ~220 px height), (c) adjacent row above/below within 2.5 row heights with horizontal overlap. Prior OCR-04 English keyword features were reused for Latin tokens (tracking/reference/transaction, bank words). Vocabulary: allowlisted Persian tracking labels (`شماره پیگیری`, `کد پیگیری`, `کد رهگیری`, `شناسه واریز`, `شناسه پرداخت`, `شماره سند`, etc.; ASCII codes `T_*`), form/category tokens (`رسید`, `فیش`, `انتقال`, `واریز`, `برداشت`, `پرداخت`, `خرید`, `حواله`, `پایا`, `ساتنا`, `شبا`, `پیامک`, `بانک`, `مانده`, `موجودی`, `مبلغ`, `ریال`, `تومان`, `تاریخ`, `ساعت`, `موفق`, `ناموفق`, `رمز پویا`, `پایانه`, `خودپرداز`, `شعبه`, `حساب`, `اپلیکیشن`, `نسخه`, …; ASCII codes in the JSON) and Persian/Latin bank-name token candidates (Bank Mellat, Melli, Saman, Refah, Maskan, Saderat, Tejarat, Pasargad, Sepah, Keshavarzi/bam, Parsian, Shahr, Ayandeh, Mehr Iran, Resalat, Post Bank, Econovin, Karafarin, Sina, Iran Zamin, Toosee, Khavarmianeh, Gardeshgari, Blubank, Jiring, Shaparak, Asan Pardakht, Sadad, Caspian, Vaja, Markazi, Dey, Qarz ol-Hasaneh, …; ASCII codes `B_*`).
4. **What this is NOT.** Persian OCR label/token/pattern observations are **OCR inferences, not ground truth** and not adjudicated labels. Structural families are measurable proxy features, not bank/form/version. Bank inference from a logo alone is prohibited (`OCR-NO-11`). Substring/token matching can produce false positives; spatial adjacency can link a neighboring field's number; OCR digit recognition is noisy and sometimes splits or drops digits (17 of 188 linked label rows had multiple same-row big clusters; many rows had no linked digit at all).
5. **Coverage of the evidence pass.** 342/342 unique images processed, `335` readable (≥ 20 normalized OCR chars); `224` images had any tracking-label token, `170` a specific tracking-label token; `125` had a tracking-label row with a primary digit link (`107` with a linked cluster length ≥ 6); `247` images contained any digit cluster ≥ 6 (205 with ≥ 8). Average 762 ms/image single-thread including label-row crop re-OCR (260.6 s total). `433` label rows were examined; `188` had a primary digit link (source: same-row 80, above-row 53, below-row 25, crop re-OCR 8, short same-row/crop 24).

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

All rows: `bank = unverified`, `form = unverified`, `version = unknown`; **G0 owner approval pending**. Counts are unique images / manifest file entries (duplicates counted); orientation = P/L/S; clusters/groups = count of OCR-01 near-duplicate clusters / exact-duplicate groups touching the family.

| Family | Background | Accent hue | Unique | Files | Orient P/L/S | Median text bands | Near-dup clusters | Exact groups |
|---|---|---|---|---|---|---|---|---|
| F01 | dark-bg | blue-violet | 22 | 26 | 19/2/1 | 1 | 2 | 3 |
| F02 | dark-bg | cyan | 17 | 18 | 16/1/0 | 1 | 2 | 1 |
| F03 | dark-bg | green | 14 | 20 | 6/7/1 | 2 | 1 | 6 |
| F04 | dark-bg | magenta-red | 5 | 5 | 5/0/0 | 13 | 0 | 0 |
| F05 | dark-bg | no-accent | 65 | 81 | 44/20/1 | 7 | 12 | 14 |
| F06 | dark-bg | orange-red | 58 | 67 | 54/4/0 | 4 | 5 | 9 |
| F07 | mid-bg | blue-violet | 1 | 1 | 0/1/0 | 1 | 0 | 0 |
| F08 | mid-bg | cyan | 1 | 1 | 0/1/0 | 2 | 0 | 0 |
| F09 | mid-bg | no-accent | 7 | 8 | 7/0/0 | 17 | 1 | 1 |
| F10 | mid-bg | orange-red | 1 | 1 | 1/0/0 | 11 | 0 | 0 |
| F11 | white-bg | blue-violet | 10 | 13 | 9/1/0 | 8 | 1 | 2 |
| F12 | white-bg | cyan | 37 | 45 | 35/1/1 | 4 | 6 | 5 |
| F13 | white-bg | green | 8 | 8 | 8/0/0 | 9 | 3 | 0 |
| F14 | white-bg | magenta-red | 30 | 38 | 29/1/0 | 4 | 5 | 7 |
| F15 | white-bg | no-accent | 49 | 51 | 33/12/4 | 10 | 8 | 1 |
| F16 | white-bg | orange-red | 17 | 18 | 16/1/0 | 11 | 3 | 1 |
| **Total** | | | **342** | **401** | **282/52/8** | — | **43 distinct** (49 row memberships; clusters may span families) | **50** |

Aggregated background groups: dark-bg 181 unique / 217 files; mid-bg 10 / 11; white-bg 151 / 173. The private (ignored) `goldsettle-ocr-inventory-v1` companion registry maps each `F01`–`F16` row to its opaque OCR-01 sample ids (401 ids total, 0 duplicates; `label.py inventory-validate` PASS 16 rows); it is a proposal for owner review only, not committed.

## Persian OCR evidence per family (continuation; aggregate counts only)

Columns: `spec` = images with a **specific** tracking-label token (e.g., `T_PEYGIRI_NUM` = `شماره پیگیری`; excludes generic `پیگیری`/`تراکنش`/`شناسه`); `link6` = images with a tracking-label row linked to a digit cluster of length ≥ 6; `cl6` = images with any digit cluster ≥ 6; `ver` = images with a version-word token; `sms` = **loose** SMS-like token heuristic (not classification). Bank/category columns are OCR token-candidate image counts, not verified identity; top entries only (counts sorted). Full code counts are in `scripts/ocr-corpus/rules-proposal.json`.

| Family | Images | Readable | spec | link6 | cl6 | ver | sms | Top bank token candidates | Top form/category tokens | Top specific tracking-label tokens | Rule status |
|---|---|---|---|---|---|---|---|---|---|---|---|
| F01 | 22 | 21 | 12 | 8 | 14 | 0 | 5 | B_DEY=1, B_MELLAT=1, B_SADERAT=1 | CAT_TRANSFER=15, FORM_RECEIPT=10, CUR_RIAL=9, ACCOUNT=7 | T_PEYGIRI_NUM=7, T_REF_NUM=3, T_PEYGIRI_CODE=2 | unsupported (inconsistent lengths) |
| F02 | 17 | 17 | 10 | 8 | 15 | 0 | 3 | BANK_GENERIC=3, B_SADERAT=3, B_MELLI=2 | CAT_TRANSFER=13, FORM_RECEIPT=10, BANK_GENERIC=9, NET_PAYA=9 | T_PEYGIRI_NUM=7, T_DEPOSIT_ID=4, T_RAHGIRI_CODE=2 | candidate pending human evidence |
| F03 | 14 | 14 | 11 | 7 | 13 | 0 | 2 | B_MEHRIRAN=2, B_QARZ=2, BANK_GENERIC=1 | FORM_RECEIPT=10, CAT_TRANSFER=9, CAT_DEPOSIT=8, CAT_PURCHASE=8 | T_PEYGIRI_NUM=7, T_DEPOSIT_ID=3, T_PAYMENT_ID=2 | unsupported (inconsistent lengths) |
| F04 | 5 | 5 | 0 | 1 | 2 | 0 | 2 | B_REFAH=2, BANK_GENERIC=1, B_MELLAT=1 | BANK_GENERIC=5, ACCOUNT=2, CAT_DEPOSIT=2, CAT_HAVALEH=2 | — | unsupported |
| F05 | 65 | 61 | 21 | 21 | 49 | 3 | 18 | BANK_GENERIC=4, B_DEY=3, B_MELLAT=3 | BANK_GENERIC=30, CAT_PAYMENT=27, ACCOUNT=25, FIELD_DATE=25 | T_PEYGIRI_NUM=13, T_PAYMENT_ID=7, T_DEPOSIT_ID=2 | unsupported (heterogeneous; 3 version-word images) |
| F06 | 58 | 56 | 17 | 8 | 38 | 0 | 5 | B_MELLAT=9, BANK_GENERIC=5, B_MARKAZI=5 | ACCOUNT=29, CAT_PAYMENT=26, BANK_GENERIC=25, FORM_RECEIPT=22 | T_PEYGIRI_NUM=13, T_RAHGIRI_NUM=5, T_PAYMENT_ID=4 | unsupported (inconsistent lengths) |
| F07 | 1 | 1 | 0 | 0 | 1 | 0 | 0 | — | FIELD_TIME=1 | — | unsupported (n=1) |
| F08 | 1 | 1 | 0 | 0 | 1 | 0 | 0 | — | — | — | unsupported (n=1) |
| F09 | 7 | 7 | 4 | 1 | 3 | 0 | 1 | B_MELLAT=3, B_MELLI=1, B_SADERAT=1 | CAT_TRANSFER=6, ACCOUNT=5, BANK_GENERIC=4, CAT_DEPOSIT=4 | T_PEYGIRI_NUM=4 | unsupported |
| F10 | 1 | 1 | 1 | 1 | 1 | 0 | 0 | B_MELLI=1 | ACCOUNT=1, BANK_GENERIC=1, CAT_PURCHASE=1, CAT_TRANSFER=1 | T_PEYGIRI_NUM=1 | unsupported (n=1) |
| F11 | 10 | 10 | 7 | 4 | 10 | 0 | 0 | B_MARKAZI=4, BANK_GENERIC=3, B_REFAH=3 | ACCOUNT=8, BANK_GENERIC=8, CAT_PAYMENT=8, FORM_RECEIPT=8 | T_PEYGIRI_NUM=6, T_RAHGIRI_NUM=4, T_DEPOSIT_ID=1 | unsupported (linked lengths 4-digit only) |
| F12 | 37 | 37 | 16 | 12 | 29 | 0 | 14 | B_MELLI=6, B_MEHRIRAN=5, B_QARZ=5 | CAT_TRANSFER=29, ACCOUNT=23, CUR_RIAL=18, BANK_GENERIC=16 | T_PEYGIRI_NUM=12, T_PEYGIRI_CODE=2, T_PAYMENT_ID=1 | candidate pending human evidence |
| F13 | 8 | 8 | 5 | 4 | 7 | 0 | 2 | B_POSTBANK=2, BANK_GENERIC=1, B_MASKAN=1 | CAT_TRANSFER=6, ACCOUNT=5, FIELD_AMOUNT=5, CAT_PAYMENT=4 | T_PEYGIRI_NUM=3, T_PEYGIRI_CODE=1, T_RAHGIRI_CODE=1 | unsupported |
| F14 | 30 | 30 | 17 | 3 | 8 | 0 | 9 | B_MELLAT=27, B_QARZ=8, B_SADERAT=3 | ACCOUNT=29, CAT_WITHDRAW=27, CUR_RIAL=27, BANK_GENERIC=26 (CAT_DEPOSIT=26, FIELD_BALANCE=12, CHANNEL_APP=16) | T_PEYGIRI_NUM=15, T_DEPOSIT_ID=1, T_PEYGIRI_CODE=1 | unsupported (weak digit linkage; strong bank token candidate only) |
| F15 | 49 | 49 | 34 | 16 | 39 | 0 | 15 | B_MELLAT=8, B_SADERAT=7, B_QARZ=5 | CUR_RIAL=33, CAT_TRANSFER=31, FIELD_DATE=28, ACCOUNT=27 | T_PEYGIRI_NUM=26, T_PEYGIRI_CODE=5, T_SANAD_NUM=3 | unsupported (heterogeneous: multi-bank + SMS-like) |
| F16 | 17 | 17 | 15 | 13 | 17 | 0 | 2 | B_KESHAVARZI=9, B_MELLI=7, B_MARKAZI=2 | ACCOUNT=15, CUR_RIAL=13, BANK_GENERIC=11, CAT_TRANSFER=11 (FORM_RECEIPT=8, CAT_PAYMENT=9, CAT_PURCHASE=7) | T_PEYGIRI_NUM=13, T_PEYGIRI_CODE=2, T_RAHGIRI_CODE=2 | **proposed candidate rule (unapproved)** |
| **Total** | **342** | **335** | **170** | **107** | **247** | **3** | **78** | | | | |

Corpus-wide top token candidates (image counts): bank `B_MELLAT`=56, `B_MELLI`=26, `B_QARZ`=25, `BANK_GENERIC`=24, `B_SADERAT`=23, `B_KESHAVARZI`=18, `B_MARKAZI`=11, `B_DEY`=10, `B_MEHRIRAN`=10, `B_REFAH`=10, `B_SAMAN`=6; form/category `ACCOUNT`=187, `BANK_GENERIC`=169, `CAT_TRANSFER`=161, `CUR_RIAL`=146, `FORM_RECEIPT`=136, `CAT_PAYMENT`=121, `CAT_DEPOSIT`=117, `FIELD_DATE`=116, `FIELD_AMOUNT`=114, `CAT_PURCHASE`=95, `NET_PAYA`=90, `SHA_IBAN`=81, `CAT_WITHDRAW`=71, `FROM_ACCOUNT`=68, `STATUS_SUCCESS`=68, `TO_ACCOUNT`=53, `CAT_HAVALEH`=47; tracking label tokens `T_PEYGIRI`=157, `T_PEYGIRI_NUM`=127, `T_TRANS`=95, `T_ID`=57, `T_PEYGIRI_CODE`=16, `T_DEPOSIT_ID`=15, `T_PAYMENT_ID`=14, `T_RAHGIRI_NUM`=11, `T_RAHGIRI_CODE`=7, `T_SANAD_NUM`=4; Latin labels from prior English pass `T_TRACKING_EN`=2, `T_TRANSACTION_EN`=2.

Evidence provenance / uncertainty summary:

- **Per-family label-digit evidence** (specific labels; linked lengths from primary link; source counts in parentheses):
  - **F16**: `T_PEYGIRI_NUM` label rows 13 images → 12 linked: length 9 ×10, 8 ×1, 6 ×1 (above-row 11, same-row 1). 7 of 12 linked images had no other ≥6-digit cluster; geo validation on the family: 11 above-row links within 2.5 row heights with horizontal overlap. Strongest candidate; still OCR-only.
  - **F12**: `T_PEYGIRI_NUM` 12 images → 6 linked: 9 ×4, 8 ×1, 25 ×1 (crop/above-row; 25 is IBAN-like, not tracking evidence). Moderate/low.
  - **F02**: `T_PEYGIRI_NUM` 7 images → 5 linked: 9 ×2, 8 ×1, 15 ×1, 24 ×1 (above-row). Low.
  - **F15**: `T_PEYGIRI_NUM` 26 images → 6 links, inconsistent (above-row 6 ×1, 9 ×1, 14 ×1; same-row 18/20/24; crop 20). No rule.
  - **F14**: `T_PEYGIRI_NUM` 15 images → only 1–2 linked (length 6). No rule.
  - **F06**: `T_PEYGIRI_NUM` 13 images → 4 linked (16, 21, 16, 5). No rule.
  - **F03**: 7 label images → lengths 6, 11, 12, 16, 21, 4 (same-row). No rule.
  - **F05**: 13 label images → lengths 8, 10, 12×2, 24, 4, 10 (mixed). No rule.
  - **F01**: 7 label images → lengths 11, 24 (above), 22 (same row), 4 (short). No rule.
  - **F09** (n=7): 4 label images, linked 8 (crop) and 5. No rule.
  - **F10** (n=1): 9-digit link; single sample, not a defensible rule.
  - **F11**: 6 label images, linked lengths only 4–5 digits. No rule.
  - **F13** (n=8): 3 label images, lengths 7, 6. No rule.
  - **F04**, **F07**, **F08**: no specific tracking-label evidence.
- **SMS (included per OQ-8):** loose token heuristic flagged 78 images; stricter variants yielded 26 / 18 / 6 candidates (the 6 are all F14) versus ≈9 SMS in the single-reviewer visual triage. Local tokens cannot isolate SMS; **no SMS membership or rule**; human classification required.
- **Version:** version-word token (`نسخه`/`ورژن`) detected in only **3** images (all F05); no version string was captured. **Version remains unknown for every family.**
- **Form:** form/category evidence is token-level only (e.g., F14 account/withdraw/deposit/balance profile without `رسید`; F16 `رسید` + transfer/payment/purchase tokens); **no form is verified**.

## Documented visual-inventory anchors (plan §1; single reviewer, plus local Persian OCR token corroboration)

The approved OCR plan §1 records a single-reviewer thumbnail triage: ≈202 digital receipts (162 native screenshot/web print, 31 photo-of-screen, 9 SMS), ≈105 paper slips, ≈2 foreign-currency remittances, ≈5 non-receipt bank documents, ≈24 unrelated, ≈4 unclear (sums to 342 unique). Brands listed qualitatively: Bank Mellat mobile app (largest), Saman family (`b` / `btransfer` / SMS), `bam.ir` orange, Refah Kargaran, Bank Maskan, "H"-logo bank, several paper-slip banks. No anchor is verified as ground truth; local token corroboration is OCR inference only:

| Anchor | Included? | Local Persian-OCR corroboration (unverified) | Bank / form / version | Tracking rule |
|---|---|---|---|---|
| Mellat mobile app (largest) | yes | Token candidate `B_MELLAT` in 56 unique images overall; largest concentration **F14 27/30** (also F06 9/58, F15 8/49); F14 profile account=29, withdraw=27, deposit=26, rial=27, balance=12, channel-app=16, no `رسید` token | unverified / statement-or-app-activity candidate / unknown | none (F14 digit linkage weak) |
| Saman family (`b`, `btransfer`, SMS) | yes | `B_SAMAN` token in 6 images across families; subforms not separated | unverified / subforms unresolved / unknown | none |
| `bam.ir` orange | yes | **F16** (white-bg orange-red, 17/18): `B_KESHAVARZI` token (includes `bam`/`bam.ir`) 9/17, `B_MELLI` 7/17; printed label `شماره پیگیری` 13/17 with adjacent 9-digit cluster 10 images | unverified / digital-receipt candidate / unknown | **candidate rule proposed (G0 pending)** |
| Refah Kargaran | yes | `B_REFAH` token in 10 images (F04 2/5, F11 3/10, F05 3/65, F15 2/49) | unverified / mixed candidate / unknown | none |
| Bank Maskan | yes | `B_MASKAN` token in 3 images | unverified / unknown / unknown | none |
| "H"-logo bank | yes | no token evidence; logo-only identity prohibited (`OCR-NO-11`) | unknown / unknown / unknown | none |
| Paper slips (several banks) | yes | dark/photo strata F01–F06 (181 unique): Persian tracking labels read, but linked digit lengths inconsistent; not separable by slip vs photo | unknown / paper-slip candidate / unknown | none |
| SMS family | yes (OQ-8) | included but not isolable: loose candidates 78, stricter 26/18/6 vs ≈9 visual; no SMS membership | unknown / sms / unknown | none |

## Excluded and out-of-scope strata

| Stratum | Policy | Local status |
|---|---|---|
| Foreign-currency remittance | **Excluded (OQ-8 / OCR-MUST-35):** never supported, never gets a rule, never auto-passes. Plan visual triage ≈2 (±). | Local Persian-OCR vocabulary did not isolate remittances; remains excluded and unsupported; **no rule**; human classification required. |
| Non-receipt bank documents (≈5 ±) | Not receipts / out of supported scope | Not isolable locally; no rule. |
| Unrelated images (≈24 ±) | Out of scope | Not isolable locally; no rule. |
| Unclear images (≈4 ±) | Unsupported pending human classification | Not isolable locally; no rule; manual review only. |

These strata are structurally inside F01–F16 (the partition is exhaustive over all images) but carry no bank/form/version or rule support. Local aggregate counts alone must not be read as receipt counts.

## TrackingRule contract and proposals

`TrackingRule` contract (`server/PaymentMatching.cs` `TrackingRule`, `CompileTrackingRules`, `EffectiveIdentifier`, `AccountFormat.Digits`): exactly 7 fields `Bank, Method, Form, Version, Field, Label, Pattern` (JSON `JsonSerializerDefaults.Web` → camelCase keys; `PilotSettings` uses `UnmappedMemberHandling.Disallow`, so exactly these 7 keys). Constraints: all strings non-empty, trimmed, ≤ 512 chars; `Field ∈ {tracking, reference, transaction}`; unique key `(RuleKey(Bank), RuleKey(Method), RuleKey(Form), RuleKey(Version))` with `RuleKey = Trim().ToUpperInvariant()`; `Pattern` compiled as `\A(?:Pattern)\z` with `CultureInvariant | NonBacktracking` and 100 ms timeout; identifier must pass `IdentifierComplete`; pattern is tested against `AccountFormat.Digits(raw)` (Persian/Arabic-Indic digits mapped to ASCII, other characters kept); `Label` is compared by `RuleKey` with the raw printed label observed for the field.

**Proposed candidate rule (1; NOT approved; identity fields are explicit UNVERIFIED placeholders; G0 pending):**

| Rule id | Family | Field | Label (printed candidate) | Pattern | Evidence (OCR-only) | Confidence |
|---|---|---|---|---|---|---|
| `PROPOSED-CANDIDATE-F16-TRACKING-9D` | F16 | `tracking` | `شماره پیگیری` | `[0-9]{9}` | F16 (17 images): label token in 13 images; adjacent digit cluster linked in 12: length 9 ×10, 8 ×1, 6 ×1 (above-row 11, same-row 1); 7/12 had no other big cluster | moderate — human confirmation required |

Record (as in `scripts/ocr-corpus/rules-proposal.json`): `bank = OCR-CANDIDATE-F16-BANK-UNVERIFIED`, `method = OCR-UNVERIFIED-METHOD`, `form = OCR-CANDIDATE-F16-FORM-UNVERIFIED`, `version = OCR-UNVERIFIED-VERSION`, `field = tracking`, `label = شماره پیگیری` (JSON `\u` escaped), `pattern = [0-9]{9}`.

**Schema-shaped candidates pending human evidence (2; NOT in `rules`, not proposed for enablement):**

| Candidate id | Family | Observed label-linked lengths | Label images / linked images | Why not proposed yet |
|---|---|---|---|---|
| `CANDIDATE-PENDING-EVIDENCE-F12-TRACKING-9D` | F12 | 9 ×4, 8 ×1, 25 ×1 (IBAN-like) | 12 / 6 | 4 of 6 linked observations fit 9 digits; outliers and unverified identity; needs human confirmation |
| `CANDIDATE-PENDING-EVIDENCE-F02-TRACKING-9D` | F02 | 9 ×2, 8 ×1, 15 ×1, 24 ×1 | 7 / 5 | only 2 of 5 linked observations fit 9 digits; inconsistent; needs human confirmation |

**Other families with labels but inconsistent/noisy digit linkage → no rule:** F01, F03, F04, F05, F06, F07, F08, F09, F10 (n=1), F11, F13, F14, F15 (lengths documented above). The 9-digit `شماره پیگیری` motif appears across F16 (10), F12 (4), F02 (2), F15 (1), F10 (1) = 18 linked observations corpus-wide; owner may consolidate it into a real bank/form/version rule after human labels confirm a shared form.

**Synthetic schema fixtures (3 records)** remain in `syntheticSchemaFixtures` + `syntheticValidationCases` solely to exercise the `TrackingRule` shape, uniqueness and pattern contract in the validator (`SYNTHETIC BANK A/B/C`, `PAYA/SATNA`, `[0-9]{6}`, `[0-9]{8}`, `[0-9]{10,16}`). They are **synthetic, not derived from the corpus, not proposed rules, and must never be loaded into configuration**.

- **Evidence required before any candidate becomes an enabled rule (all must be recorded):** owner-approved registry vocabulary for `bank`/`method`/`form`/`version` (replace UNVERIFIED placeholders); per-family double-labeled + adjudicated samples (OCR-01 label tooling, existing S11 double-review + tie-break rule) with the **raw printed** tracking label (including punctuation/colon — OCR normalization strips it); field choice; digit-only pattern confirmed across labeled samples (leading zeros preserved; Persian digits normalized by `AccountFormat.Digits`); human visual confirmation of family membership; then owner **G0 approval** of the filled registry and of each `TrackingRule` record. Enablement in runtime belongs to later cards (`OCR-09`, `D13`/`OCR-12` with flag OFF), never to this card.
- **G0 owner approval: PENDING — NOT GRANTED.** Nothing in this proposal is approved or enabled; final closure waits on owner review.

## Human-assisted double-labeling and adjudication workflow (staged locally; 2026-12-31; 0 labels)

- **Status:** a local-only annotation queue and blank worksheet are staged; **0 human labels exist**; all 35 queue samples are pending for both independent reviewers and for final adjudication. OCR candidate context attached to the queue is **unverified OCR inference only — never truth, never a rule**. **G0 remains PENDING (NOT GRANTED)**; nothing is enabled and no auto-pass rule exists.
- **Local private packet (git-ignored, NOT committed):** `sample/derived/ocr-annotation-queue/` (ignored via `.git/info/exclude:9:/sample/`; `git ls-files sample` = 0): `ocr04-annotation-queue.jsonl` (35 rows; compatible with `scripts/ocr-corpus/label.py --tasks`; opaque ids, structural context, allowlisted OCR candidate codes/lengths only), `ocr04-annotation-worksheet.jsonl` (blank human worksheet), empty `ocr04-labels.jsonl` (0 records), `ocr04-annotation-queue-summary.json` (aggregate counts, protocol, gaps, owner questions), `ocr04-annotation-status.json` (all pending), plus two local helpers (`ocr04-open-sample.py` resolves an opaque id to the local image and verifies SHA-256 without storing paths; `ocr04-queue-status.py` reports per-reviewer/agreement/adjudication status counts without printing label values). No raw OCR text, receipt values, filenames or paths are stored.
- **Queue composition (35 unique samples; exact):**

| Packet group | Samples | Meaning |
|---|---|---|
| `F16-core` | 17 | All unique F16 images (18 manifest file entries; 1 exact-duplicate alias pair shares one SHA-256). Umbrella over the five F16 subgroups. |
| `F16-labeled-9digit` | 10 | `T_PEYGIRI_NUM` label row with primary linked digit cluster length 9 (OCR link only, unverified). |
| `F16-labeled-width8` | 1 | `T_PEYGIRI_NUM` primary linked length 8. |
| `F16-labeled-width6` | 1 | `T_PEYGIRI_NUM` primary linked length 6. |
| `F16-label-no-digit-link` | 3 | Specific tracking token read, no linked digit cluster. |
| `F16-missing-tracking-label` | 2 | No tracking label token read. |
| `lookalike-9digit` | 8 | Other families with `T_PEYGIRI_NUM` primary linked length 9: F12 4, F02 2, F15 1, F10 1. |
| `lookalike-width8` | 2 | Other families with `T_PEYGIRI_NUM` primary linked length 8: F12 1, F02 1. |
| `lookalike-label-no-link` | 8 | F12 (6) and F02 (2) images with `T_PEYGIRI_NUM` label read but no linked digit cluster. |
| **Total unique samples** | **35** | By family: F16 17, F12 11, F02 5, F15 1, F10 1. The five F16 subgroups partition the 17 F16 images (10+1+1+3+2); all other groups are disjoint. No sample is in two lookalike groups. |

- **Per-sample annotation fields (worksheet; blank, `truth = null`; no prefill):**
  - **identity:** `identity.bank`, `identity.form`, `identity.version` (visibly printed values; canonical vocabulary is an owner decision; logo-only bank inference is prohibited — `OCR-NO-11`).
  - **value:** `value.printed_label_raw`, `value.printed_label_colon`, `value.tracking_value_exact` (exact printed value, leading zeros preserved), `value.tracking_digit_width`, `value.value_location` (precise location: free-text row/position description or normalized image bbox `x0,y0,x1,y1` in [0,1]), `value.amount_exact`, `value.unit`.
  - **classification:** `quality`, `channel`, `supported`, `duplicate`, `eligible` (mirrored into the existing `label.py` fields; `label.py notes` is a single line that may mirror location and printed-label punctuation because the OCR-01 schema has no dedicated location field).
  - **independent review statuses (per sample):** `r1`, `r2` in `{pending, labeled}`; `adjudication` in `{not-required-until-r1-r2-submitted, requires-adjudication, resolved}`; `final` in `{pending, agree, adjudicated}`. All 35 are `pending` now.
- **Adjudication protocol (existing OCR-01 tooling, unchanged):**
  1. Two **independent** reviewers (opaque ids, e.g. `r1-<id>`, `r2-<id>`) annotate all 35 samples; each fills only the blank worksheet fields; neither sees the other's labels before both submit.
  2. Each submits via `python -I scripts/ocr-corpus/label.py label --jsonl <packet>/ocr04-labels.jsonl --tasks <packet>/ocr04-annotation-queue.jsonl --sample <id> --reviewer <rid> --tracking ... --amount ... --unit ... --bank ... --form ... --version ... --quality ... --channel ... [--no-supported] [--duplicate] [--no-eligible] --notes "loc=<valueLocation>;label_raw=<printed label>;width=<digits>"` (queue is a valid task template; duplicate sample+reviewer rejected).
  3. `python -I scripts/ocr-corpus/label.py adjudicate --jsonl <packet>/ocr04-labels.jsonl --out <packet>/ocr04-annotation-final.jsonl --allow-incomplete`: identical content from two distinct reviewers resolves as `agree`; disagreement stays pending (`disagreement-needs-adjudication`) and requires a **third distinct adjudicator** via `label.py resolve ... --reason "<reason>"` (S11 double review + tie-break); re-run `adjudicate`. Pending samples are listed, never guessed or fabricated.
  4. `python -I <packet>/ocr04-queue-status.py` updates `ocr04-annotation-status.json` with aggregate/per-group counts (labels, distinct reviewers, agreed, adjudicated, pending) and per-sample status only (no label values printed).
  - `label.py` requires every text field to be non-empty and trimmed; if a field is absent or not determinable the reviewer must enter an explicit reviewer marker (e.g. `NONE` / `UNKNOWN`) consistently — the owner is asked to confirm this sentinel convention (question 10 below); blank fields are not accepted and no value is prefilled.
- **Evidence gaps (exact counts):** 0 human labels (OCR-01 label tasks 401 rows / 0 labeled; private label store 0 records; 35/35 pending). **F16** 17 unique / 18 file entries / 1 exact-duplicate alias pair: 13 images carry the `T_PEYGIRI_NUM` token; 12 have a machine-linked digit cluster (9 ×10, 8 ×1, 6 ×1; above-row 11, same-row 1); 3 have a specific tracking token with no linked digit; 2 have no tracking token. Row/value association is spatial OCR adjacency only and unverified; 7 of 12 linked images had no other cluster of 6+ digits. **F12** 37 unique / 45 files: label 12, linked 6 (9 ×4, 8 ×1, 25 ×1). **F02** 17 unique / 18 files: label 7, linked 5 (9 ×2, 8 ×1, 15 ×1, 24 ×1). F12/F02 remain pending human evidence with no proposed rule; 13 of 16 families have no proposed rule; bank/form/version identity unverified for all families; version unknown for all (version-word token only 3 images, all F05); SMS not isolable locally (loose heuristic 78 vs visual ≈9); foreign remittance excluded (OQ-8) and not isolable; printed label punctuation and exact digit width unconfirmed.
- **Owner decisions/questions (11; also stored in the private summary and `annotationWorkflow.ownerQuestions` of the proposal):**
  1. Approve canonical registry vocabulary for `bank`/`method`/`form`/`version` (currently `UNVERIFIED` placeholders), or confirm reviewer-recorded observed printed names become the vocabulary source.
  2. Confirm the exact raw printed tracking label (colon/spacing); `Rule.Label` must match the raw printed label under `RuleKey`.
  3. Confirm digit-width policy for F16: 9-digit linked candidates (10) plus width-8 (1) and width-6 (1) outliers — `[0-9]{9}` only, or reject/split outliers?
  4. Confirm whether the 9-digit motif seen across F16/F12/F02/F15/F10 may be consolidated per bank/form/version after human labels confirm shared identity, or each bank/form/version needs its own rule (`OCR-MUST-13`).
  5. Confirm queue scope (35 samples: 17 F16 + 8 nine-digit lookalikes + 2 width-8 lookalikes + 8 label-no-link lookalikes) or request more families/samples.
  6. Name the two independent reviewers and the third distinct adjudicator; confirm independence (no cross-visibility before submission).
  7. Confirm `value_location` format (free-text row/position vs normalized bbox); location is kept in the private worksheet and may be mirrored in single-line label `notes`.
  8. Confirm exact-duplicate alias handling: one label for the representative sample id, alias recorded as a manifest alias.
  9. Confirm SMS inclusion / foreign-remittance exclusion (OQ-8) unchanged for human classification; the loose SMS heuristic flag is context only.
  10. Confirm the sentinel convention for required non-empty `label.py` fields when a value/identity is absent or unknown (e.g. literal `NONE` / `UNKNOWN`).
  11. Confirm the G0 approval format after human double-labeling + adjudication: owner approves the filled registry and each concrete `TrackingRule` record before any enablement; feature flag stays OFF until a separate activation decision.
- **Annotation workflow verification (2026-12-31, frozen files; local evidence `%TEMP%/gs-evidence/c/OCR-04/ocr04-annotation-20261231/`):**

| Check | Result |
|---|---|
| `python -I validate_rules_v3.py scripts/ocr-corpus/rules-proposal.json` | **PASS**, 420 checks, 0 failed (prior 406 checks preserved + 14 additive `annotationWorkflow` checks; privacy scan: no ids/digests/paths, ASCII-only) — `rules-validation-v3.json` |
| `python -I validate_queue.py` | **PASS**, 1759 checks, 0 failed: 35 queue rows = recomputed union; group counts 17/10/1/1/3/2/8/2/8; F16 17 unique / 18 entries / 1 alias; all `truth = null`; statuses pending; worksheet 35 rows all blank; labels store 0 records; `label.py load_tasks` accepts the queue (35); context matches private evidence; proposal `annotationWorkflow` mirrors summary; packet privacy/ASCII/no-path checks — `queue-validation.json` |
| `python -I ocr04-queue-status.py` | exit 0: `queueSamples 35`, `labelRecords 0`, `adjudicationRecords 0`, `samplesPendingFinal 35` — `ocr04-annotation-status.json` |
| `python -I consistency_check.py` (prior, unchanged) | **PASS**, 1391 checks, 0 failed (corpus 401 files / 342 unique SHA; evidence 342; registry 16 rows / 401 ids; proposal counts unchanged) |
| `python -B -m unittest tests.test_ocr_manifest tests.test_receipt_eval tests.test_sandbox` | 48 tests, 48 passed, 0 failed, 0 skipped |
| No new OCR/model pass | Existing private `persian-ocr-evidence.json` (342 records) reused read-only; no image sent to any model/provider; no GPU/Ollama/network/paid call/install; no DB/server/UI/browser |

- **Private packet files (ignored, not committed):** `sample/derived/ocr-annotation-queue/ocr04-annotation-queue.jsonl`, `ocr04-annotation-worksheet.jsonl`, `ocr04-labels.jsonl` (empty), `ocr04-annotation-queue-summary.json`, `ocr04-annotation-status.json`, `ocr04-annotation-instructions.md`, `ocr04-open-sample.py`, `ocr04-queue-status.py`. `git ls-files sample` remains 0; `.claude/` untracked and never staged.

### Machine-candidate review aid (local draft pre-labeling; 2026-12-31; NOT human labels, NOT truth, NOT a rule)

- **Authorization/status:** owner authorized local CPU-light draft pre-labeling of the 35 prepared queue samples on 2026-12-31 (14:27 Tehran) as an optional adjudication aid only — **not independent human labels, not ground truth, not proven accuracy, not G0 approval**. The blind-reviewer worksheet remains blank; `ocr04-labels.jsonl` remains empty (0 human labels); no rule is enabled.
- **Method:** a local script processed the 35 queue images only (Python + Pillow + isolated Tesseract 5.4.0 `fas` psm11 TSV + `fas+eng` label-row crop psm7; CPU single thread `OMP_THREAD_LIMIT=1`, max side 1600 gray autocontrast): 26.7 s total (≈0.76 s/image), no 342-image rescan, no GPU, no network/hosted model/provider, no raw image or receipt value sent to any model/tool context or printed. Private candidate values/geometry were written only to the git-ignored packet; aggregate counts only in this document. Candidate digits are normalized to ASCII (leading zeros preserved).
- **Private outputs (ignored, NOT committed):** `sample/derived/ocr-annotation-queue/ocr04-machine-candidates.jsonl` (35 rows, separate from human labels) and `ocr04-machine-candidates-summary.json`; original queue, blank worksheet, empty labels file, status, queue summary and instructions hashes unchanged before/after (preserved).
- **Aggregate results (exact; 35/35 processed, 0 errors):**
  - Candidate status: `candidate-unverified` **17**, `ambiguous-multiple-candidates` **5**, `label-no-linked-value` **11**, `no-tracked-label` **2**.
  - Candidate value present: **17**; digit-width histogram **9 ×15, 8 ×1, 6 ×1**; location source above-row **16**, same-row **1**; primary label code `T_PEYGIRI_NUM` **17**; colon detected in label row **6** images; width equals family OCR modal width **14**, width outlier **3**.
  - By queue group: `F16-core` (17) → candidate-unverified 10, ambiguous 2, label-no-linked-value 3, no-tracked-label 2; `F16-labeled-9digit` (10) → unverified 9, ambiguous 1; `F16-labeled-width8` (1) → ambiguous 1; `F16-labeled-width6` (1) → unverified 1; `F16-label-no-digit-link` (3) → label-no-linked-value 3; `F16-missing-tracking-label` (2) → no-tracked-label 2; `lookalike-9digit` (8) → unverified 6, ambiguous 2; `lookalike-width8` (2) → unverified 1, ambiguous 1; `lookalike-label-no-link` (8) → label-no-linked-value 8.
  - Candidate bank token candidates: 25/35 images had at least one allowlisted `B_*` token code (10 images none); multiple-bank-token candidates 12; `candidateBank` remains unverified token context; `candidateForm` and `candidateVersion` are explicitly `UNKNOWN` for all 35 (form tokens are token-level only; version token absent). No identity is verified.
  - Ambiguity flags: `ocr-only-not-human-verified` 35; `machine-candidate-aid-not-ground-truth` 35; `bank-form-version-unverified` 35; `version-unknown` 35; `spatial-adjacent-link-unverified` 16; `multiple-bank-token-candidates` 12; `bank-identity-unknown` 10; `multiple-distinct-candidate-values` 5; `multiple-link-rows-same-value` 1; `specific-label-without-linked-digit-cluster` 11; `no-specific-tracking-label-read` 2; `width-outlier-vs-family-ocr-mode` 3; `width-matches-family-ocr-mode` 14; `width-matches-existing-evidence-primary` 17.
- **How to use (bias control):** machine candidates are an optional adjudication aid, not truth and not proven accuracy; unknown and multiple/conflicting candidates remain pending human review. Two real independent reviewers must first complete the blank blind worksheet and submit via `label.py label` without consulting the candidate sheet; the candidate sheet may be consulted only by the third distinct adjudicator (or after both independent labels are submitted) to help resolve disagreements. Do not copy machine candidates into labels as-is.
- **Validation (frozen files; evidence `%TEMP%/gs-evidence/c/OCR-04/ocr04-candidates-20261231/`):** `validate_candidates.py` → **PASS 1149/0** (`candidates-validation.json`): 35 rows = queue set; exact schema/keys; aid-only flags (`reviewAidOnly true`, `isHumanLabel/isGroundTruth/isRule false`, `truth null`); candidate values digits-only with matching width; identity never verified; form/version `UNKNOWN`; statuses/widths/location counts equal summary; preserved-input hashes unchanged (queue/worksheet/labels/status/summary/instructions); labels file 0 bytes / 0 records; worksheet still blank/blind and all pending; candidate sheet/summary ASCII-only, no drive path; candidate outputs git-ignored; `git ls-files sample` 0; proposal still `PROPOSED_NOT_APPROVED`, `ownerApproval.granted false`, 1 unapproved candidate rule, `annotationWorkflow.labelsPresent 0`. Prior `validate_queue.py` still PASS 1759/0.
- **Discovery (local helper note):** prior `ocr_tokens.normalize_text` builds its `str.translate` table with character keys (not code points), so Persian/Arabic-Indic digits are not converted by that helper; the candidate script normalizes digits to ASCII explicitly (`U+06F0–U+06F9`, `U+0660–U+0669`). Prior evidence stores only cluster lengths, so this does not change prior aggregates.

### Owner-reviewed Astra-assisted r1 candidates (2027-01-01; machine-assisted reference — NOT blind ground truth, NOT G0)

- **Authorization / status:** owner-reviewed Astra-assisted 35-row r1 candidate file (private local file outside the repository; not copied; no values in this document). The 35 rows cover the **same 35 queue samples** (opaque-id overlap 35/35; family/queue-group membership read from the queue only). Owner review recorded: **33** rows confirmed as proposed, **1** row (**#22**) confirmed non-receipt (`NON_RECEIPT_EXCLUDE_POSITIVE_BENCHMARK`; tracking/bank/label/unit absent; `supported=false`, `eligible=false`), **1** row (**#14**) owner-corrected sign normalization candidate (`OWNER_CORRECTED_NORMALIZATION_CANDIDATE`, classification as proposed), all others as proposed. **NOT independent blind truth:** all 35 rows carry `humanIndependentLabel=false` and offline status `CANDIDATE_PENDING_HUMAN_REVIEW`; independent blind human labels = **0**; official human label store still 0 records; `benchmark_acceptance=false`. This is preparatory reference only — **NOT G0 rule approval**, nothing enabled, feature flag OFF.
- **Owner-approved negative-transfer normalization rule (recorded for future validation/approval documentation; not immediate code change):** only for an identified successful outgoing transfer, use the absolute amount for settlement matching; preserve the original sign and literal; refunds, reversals, failed transactions, unknown type or ambiguous cases route to human review; **no blanket absolute conversion**; no automatic bank confirmation or production activation. Sign kinds observed in the 35 reviewed rows: source literal unsigned 32 / leading-minus 2 / NONE 1; normalized candidate unsigned 33 / leading-minus 1 / NONE 1; exactly 1 row (#14) differs between literal and normalized candidate; 34 rows have normalized = literal.
- **Aggregate candidate identity (35 rows; candidate codes only; all identity UNVERIFIED/unapproved):**
  - **Bank candidate codes:** `B_BAM_DOMAIN` 9, `UNKNOWN` 6, `B_KESHAVARZI` 4, `B_BAM_BMI_DOMAIN` 3, `B_BAM` 2, `B_MELLI` 2, `B_SADERAT` 2, `B_TEJARAT` 2, `B_BLUBANK` 1, `B_MEHRIRAN` 1, `B_PASARGAD` 1, `B_REFAH_KARGARAN` 1, `NONE` 1. Bank vocabulary is an owner decision; raw bank strings/domains are not stored in the proposal or here.
  - **Form:** 16 distinct candidate form strings (unapproved vocabulary; raw form text not stored — ordinal codes `FORM_01`–`FORM_16` with length/charset shape only). Per family distinct candidate forms: F02 2, F10 1, F12 7, F15 1, F16 7. `Method`: no method column in r1 (0 candidates; remains UNVERIFIED). `Version`: `NONE` 34 / `UNKNOWN` 1 → **no version confirmed**; no version-specific rule.
  - **Printed label candidates:** `شماره پیگیری` 22; colon variant `شماره پیگیری:` 5; `کد پیگیری` 2; `شماره پیگیری بام` 2; `شماره پیگیری بانک مرکزی` 2; `شماره پیگیری انتقال وجه پایا` 1; `NONE` 1. These generic printed field labels are now the allowlisted printed-label vocabulary in validator v4 (ASCII `\u` escapes in the proposal).
  - **Classification fields:** unit ریال 33 / `NONE` 2; confidence HIGH 17 / MEDIUM 17 / LOW 1; `supported` UNKNOWN 34 / false 1; `duplicate` UNKNOWN 35; `eligible` UNKNOWN 34 / false 1.
- **Tracking candidates (34 present; 1 NONE):** digit-width histogram **18 ×12, 17 ×9, 20 ×6, 10 ×2, 5 ×2, 12 ×1, 14 ×1, 6 ×1, NONE ×1**. Literal class: Persian digits only **22**, 3-letter Latin token + digits **11** (not digits-only), ASCII digits only **1**, NONE 1. Location buckets: same row as label **27**, below/other position **7**, NONE 1.
- **Per-family deltas (owner-reviewed r1; all families remain UNSUPPORTED / uncertain — no approved rule):**

| Family | Rows (receipt / non-receipt) | Label candidates | Widths (digits) | Bank candidate codes | Literal classes | Groups ≥2 rows (candidate / blocked) | Singletons |
|---|---|---|---|---|---|---|---|
| F16 | 17 (16 / 1) | plain 10, code 2, bam 2, markazi 2, NONE 1 | 17×6, 18×5, 10×2, 5×2, 20×1, NONE×1 | B_BAM_DOMAIN 8, B_BAM 2, B_MELLI 2, B_TEJARAT 2, B_BAM_BMI_DOMAIN 1, B_PASARGAD 1, NONE 1 | Persian digits 7, Latin token 8, ASCII digits 1, NONE 1 | candidate 3, blocked 2 | 2 |
| F12 | 11 (11 / 0) | plain 10, Paya 1 | 18×6, 17×2, 12×1, 14×1, 20×1 | B_KESHAVARZI 4, B_BAM_BMI_DOMAIN 2, UNKNOWN 2, B_BLUBANK 1, B_MEHRIRAN 1, B_SADERAT 1 | Persian digits 9, Latin token 2 | candidate 2, blocked 1 | 3 |
| F02 | 5 (5 / 0) | colon 5 | 20×4, 18×1 | UNKNOWN 4, B_SADERAT 1 | Persian digits 5 | candidate 1, blocked 0 | 1 |
| F15 | 1 (1 / 0) | plain 1 | 6×1 | B_REFAH_KARGARAN 1 | Persian digits 1 | 0 | 1 |
| F10 | 1 (1 / 0) | plain 1 | 17×1 | B_BAM_DOMAIN 1 | Latin token 1 | 0 | 1 |
| Other 11 families (F01, F03–F09, F11, F13, F14) | 0 | — | — | — | — | 0 | 0 |

The other 11 structural families are not in the 35-sample queue and have no owner-reviewed r1 evidence; they remain unsupported/unknown. SMS, foreign-remittance, unrelated/unclear strata remain not isolable.
- **Conflict with earlier Persian OCR evidence (important):** every queue row with an earlier Tesseract linked width (9/8/6; 22 rows) **disagrees** with the owner-reviewed r1 width — agreeing rows **0/22**. Earlier→r1 map: 9→17 (9), 9→18 (5), 9→20 (2), 9→5 (1), 9→6 (1), 8→5 (1), 8→12 (1), 8→20 (1), 6→10 (1). Queue-group cross-tab (group → r1 width): `F16-labeled-9digit` (10) → 17×6, 18×3, 5×1; `F16-labeled-width8` (1) → 5; `F16-labeled-width6` (1) → 10; `lookalike-9digit` (8) → 17×3, 18×2, 20×2, 6×1; `lookalike-width8` (2) → 12, 20; `F16-label-no-digit-link` (3) → 18×2, 10; `F16-missing-tracking-label` (2) → 20×1 and NONE×1 (non-receipt #22); `lookalike-label-no-link` (8) → 18×5, 20×2, 14. Consequently the earlier candidate `PROPOSED-CANDIDATE-F16-TRACKING-9D` (`[0-9]{9}`) and the F12/F02 9-digit pending candidates are marked **CONTESTED-BY-OWNER-REVIEWED-R1** in the proposal (`priorCandidateStatusDeltas` + additive `ownerReviewedR1Assessment` fields): retained as historical unapproved OCR-inference candidates only; not enabled; re-evaluate after independent human adjudication.
- **Candidate rule deltas added to the proposal (6; all `PROPOSED-CANDIDATE-OWNER-REVIEWED-UNVERIFIED-DISABLED`, `enabled=false`, uncertain, G0 not granted; identity fields are UNVERIFIED placeholders; NOT in `rules`):**

| Candidate id (group key) | Family | Label candidate | Pattern | Rows | Bank code | Note |
|---|---|---|---|---|---|---|
| `OWNER-R1-CANDIDATE-F02-UNKNOWN-L_PEYGIRI_NUM_COLON-20D` | F02 | `شماره پیگیری:` | `[0-9]{20}` | 4 | UNKNOWN | bank unknown |
| `OWNER-R1-CANDIDATE-F12-B_KESHAVARZI-L_PEYGIRI_NUM-18D` | F12 | `شماره پیگیری` | `[0-9]{18}` | 4 | B_KESHAVARZI | 2 form codes |
| `OWNER-R1-CANDIDATE-F16-B_BAM_DOMAIN-L_PEYGIRI_NUM-18D` | F16 | `شماره پیگیری` | `[0-9]{18}` | 3 | B_BAM_DOMAIN | 1 form code |
| `OWNER-R1-CANDIDATE-F12-UNKNOWN-L_PEYGIRI_NUM-18D` | F12 | `شماره پیگیری` | `[0-9]{18}` | 2 | UNKNOWN | bank unknown |
| `OWNER-R1-CANDIDATE-F16-B_MELLI-L_PEYGIRI_CODE-18D` | F16 | `کد پیگیری` | `[0-9]{18}` | 2 | B_MELLI | — |
| `OWNER-R1-CANDIDATE-F16-B_TEJARAT-L_PEYGIRI_NUM_MARKAZI-10D` | F16 | `شماره پیگیری بانک مرکزی` | `[0-9]{10}` | 2 | B_TEJARAT | — |

Record shape (per candidate): `bank = OCR-CANDIDATE-<groupKey>-BANK-UNVERIFIED` (e.g. `OCR-CANDIDATE-OWNER-R1-F16-B_BAM_DOMAIN-L_PEYGIRI_NUM-18D-BANK-UNVERIFIED`), `method = OCR-UNVERIFIED-METHOD`, `form = OCR-CANDIDATE-<groupKey>-FORM-UNVERIFIED`, `version = OCR-UNVERIFIED-VERSION`, `field = tracking`, `label` = printed label candidate above, `pattern` as above; unique RuleKey per group; all digits-only literals (multiple Persian digits; pattern applied after `AccountFormat.Digits` mapping).
- **Blocked pattern groups (3; ≥2 rows, but literal includes a 3-letter Latin token alongside digits → `pattern: null`, NO rule draft invented):** `OWNER-R1-F16-B_BAM_DOMAIN-L_PEYGIRI_NUM-17D` (5 rows), `OWNER-R1-F12-B_BAM_BMI_DOMAIN-L_PEYGIRI_NUM-17D` (2 rows), `OWNER-R1-F16-B_BAM-L_PEYGIRI_NUM_BAM-5D` (2 rows). Reason: `TrackingRule.Pattern` is tested on `AccountFormat.Digits(raw)`, which maps Persian/Arabic digits to ASCII and keeps non-digit characters, so `[0-9]{n}` would not match the whole literal; the raw-literal convention (is the Latin token part of the value or an adjacent prefix?) is an owner/human decision.
- **Singleton observations (8; 1 row each; no candidate rule):** F02 `B_SADERAT` colon 18; F10 `B_BAM_DOMAIN` 17; F12 `B_BLUBANK` 14; F12 `B_MEHRIRAN` Paya label 20; F12 `B_SADERAT` 12; F15 `B_REFAH_KARGARAN` 6; F16 `B_BAM_BMI_DOMAIN` 17; F16 `B_PASARGAD` 20 (ASCII digits). Group counts: 17 groups total = 6 candidate drafts (17 rows) + 3 blocked (9 rows) + 8 singletons (8 rows) = 34 tracking-present rows; + 1 non-receipt row = 35.
- **Owner decisions still needed (9; stored in `ownerReviewedR1.ownerDecisionsStillNeeded`):**
  1. Width/value conflict: which candidate value/width is the real printed tracking number per family/bank (owner-reviewed r1 17/18/20 vs earlier OCR 9/8/6; 0/22 previously linked rows agree) — may the F16 `[0-9]{9}` candidate and F12/F02 9-digit pending candidates be held or withdrawn?
  2. Raw-literal convention for the 11 rows whose tracking candidate includes a 3-letter Latin token alongside digits (3 blocked groups): is the token part of the printed value (pattern must include it) or an adjacent label/prefix to exclude?
  3. Approve canonical `Bank` vocabulary for the 12 owner-reviewed bank candidate codes (including whether `B_BAM_DOMAIN`, `B_BAM_BMI_DOMAIN` and `B_BAM` are one bank identity or separate, and how UNKNOWN-bank rows are keyed).
  4. Approve canonical `Form` vocabulary for the 16 candidate form strings (or the mapping to canonical form IDs), since RuleKey includes `Form`.
  5. Approve `Method` vocabulary (no method candidates in r1) and confirm `Version` is absent/unknown (34 NONE, 1 UNKNOWN; no version-specific rules for now).
  6. Confirm exact raw printed `Label` variants are distinct `Rule.Label` keys rather than normalized: colon variant (5 rows), BAM (2), central-bank (2), tracking-code (2), Paya (1) vs plain label (22).
  7. Approve pattern-width policy per bank/label group (exact fixed width vs range vs split by form/version), and whether unknown-bank groups may carry candidate rules; define the evidence threshold for enablement.
  8. Confirm that the owner-reviewed machine-assisted reference enters the pipeline only as a preparatory reference (not blind r1/r2/adjudication), and record the approved negative-transfer absolute-amount rule for future OCR validation/approval documentation only (no code change now; no blanket abs).
  9. Confirm G0 approval format after independent human double-label + adjudication: owner approves the filled registry and each concrete `TrackingRule` record; feature flag stays OFF until a separate activation decision.
- **Missing for independent human annotations (9; stored in `ownerReviewedR1.missingForIndependentHumanAnnotations`):** 0 independent blind human labels (`humanIndependentLabel=false` on 35/35; official label store 0 records; `benchmark_acceptance=false`; owner-reviewed/Astra row is machine-assisted reference, not blind truth); two independent blind reviewers not yet named/executed (blank blind worksheet still empty; must not consult the owner-reviewed/Astra or machine-candidate sheets); third distinct adjudicator not yet named and `label.py resolve --reason` not exercised; human confirmation of identity (bank candidate UNKNOWN on 6 rows + 1 non-receipt NONE; 16 unapproved candidate forms; version absent/unknown 34 NONE + 1 UNKNOWN; method absent); human confirmation of exact raw tracking literal/width (11 rows include a 3-letter Latin token; width conflict unresolved 0/22); human confirmation of raw printed label punctuation/spacing (colon variant 5 rows; 5 other variant labels); classification gaps (`duplicate` UNKNOWN 35/35; `supported` UNKNOWN 34/35; `eligible` UNKNOWN 34/35; unit NONE 2 rows; notes free text not validated); independent human adjudication of non-receipt row 22 exclusion and negative-transfer normalization row 14 under the owner-approved rule; coverage only of the 35-sample queue (F16 17, F12 11, F02 5, F15 1, F10 1) — 11 other families and SMS/foreign-remittance/unrelated/unclear strata remain without human labels.
- **Validation and evidence (frozen files; local evidence `%TEMP%/gs-evidence/c/OCR-04/ocr04-owner-review-20270101/`):**
  - `build_owner_review_aggregate.py` reads the private reviewed CSV locally and emits only aggregate counts/codes (`owner-review-aggregate.json`; privacy self-check: raw values leaked 0, ASCII-only, no opaque ids/paths, rows sum 35); no raw image/value/text printed or sent to any model/provider.
  - `validate_rules_v4.py scripts/ocr-corpus/rules-proposal.json` → **PASS 731 checks / 0 failed** (`rules-validation-v4.json`): all 420 prior v3 checks preserved (with the printed-label allowlist widened to the 6 owner-reviewed printed labels + base/3 synthetic field labels) + ownerReviewedR1 checks (status/G0-pending/disabled, counts 33/1/1 + 34/1, rows 22/14, normalization rule text, identity aggregates, width/literal/location histograms, conflict 22/0/22, 6 candidate drafts with 7-key UNVERIFIED-placeholder TrackingRule shape + unique RuleKeys + width probes, 3 blocked groups pattern null, 8 singletons, prior-contested deltas, 9 owner decisions + 9 missing-for-independent items, privacy: no long digit runs/raw bank domains/opaque ids/digests, ASCII-only). Prior `validate_rules_v3.py` now fails only its superseded label-allowlist clause (`got 9 distinct`); all other 419 prior checks pass in v4.
  - `validate_queue.py` (prior, unchanged queue): **PASS 1759/0**; `consistency_check.py` (prior): **PASS 1391/0**; `label.py inventory-validate` private canonical registry: `{"rows": 16, "banks": 1, "forms": 16, "versions": 1}`; template: 0 rows; `label.py validate` on `ocr04-labels.jsonl`: `{"records": 0, "labels": 0, "adjudications": 0, "samples": 0, "reviewers": 0}` (0 human labels; no official label mutation). Shared packet inputs unchanged (queue/worksheet/labels/status/summary/instructions hashes identical before/after; no shared file modified; other worker files in the packet untouched). No unit tests run (per instruction); no product code, no tracker, no push, no final DONE.

## Unsupported families and data gaps

1. **13 of 16** structural families have no proposed rule: F01, F03, F04, F05, F06, F07, F08, F09, F10, F11, F13, F14, F15 (identity unknown; label/digit evidence absent or inconsistent). F12 and F02 remain pending human evidence; only F16 has a proposed candidate rule.
2. All 16 families: `bank/form/version` unverified/unknown. Bank token counts are OCR candidates (e.g., F14 `B_MELLAT` 27/30; F16 `B_KESHAVARZI` 9/17 and `B_MELLI` 7/17) — not identity proof; substring/token false positives possible.
3. Printed label punctuation and exact raw printed tracking label are not confirmed (OCR normalization removes spaces/punctuation; rule `Label` must match the raw printed label under `RuleKey`).
4. Pattern width variation is OCR-noisy: F16 9×10 but 8×1 and 6×1; F12 9×4, 8×1, 25×1; F02 9×2, 8/15/24. Exact digit width needs human confirmation.
5. OCR digit recall/linkage limits: 188/433 label rows had a primary digit link; crop re-OCR recovered values in only 8 rows; 17 rows had multiple same-row big clusters; many label rows had no adjacent digit cluster.
6. Version remains unknown for every family: version-word token in 3/342 images (F05), no version string captured; no version-specific rule.
7. SMS family included per OQ-8 but not isolable locally (78 loose candidates vs ≈9 visual; stricter variants 26/18/6); no SMS rule; human classification required.
8. Foreign-currency remittance excluded per OQ-8 but not isolable locally (must stay unsupported/excluded); non-receipt bank documents, unrelated, unclear strata not isolable locally.
9. No ground-truth labels (OCR-01 tasks unlabeled: 401 rows, 0 labels); OCR inference never substitutes for adjudicated labels.
10. Owner G0 approval of the filled bank/template registry and `TrackingRule` records not granted.
11. Owner-reviewed Astra-assisted r1 candidates (35 rows; machine-assisted reference, NOT blind ground truth, 0 independent blind labels) disagree with the earlier Persian-OCR linked widths on all 22 previously linked queue rows (earlier 9/8/6 vs r1 5–20; 0 agree): the earlier F16 `[0-9]{9}` candidate and F12/F02 9-digit pending candidates are CONTESTED pending independent human adjudication; no rule is approved or enabled.
12. 11/34 owner-reviewed r1 tracking candidates include a 3-letter Latin token alongside the digits (3 blocked groups with ≥2 rows): `TrackingRule` patterns are tested on `AccountFormat.Digits(raw)`, which keeps non-digit characters, so a digits-only pattern cannot be proposed for those groups until the raw-literal convention is owner-confirmed.

## Verification commands and recorded evidence

| Check | Result |
|---|---|
| Local Persian OCR pass (`full_scan.py`, single thread, isolated toolchain) | exit 0 — 342/342 unique images; 260.6 s; avg 762.1 ms; intermediates only aggregate counts; private per-image evidence holds opaque ids + allowlisted codes + cluster lengths only (no raw OCR text/paths) |
| `python -I validate_rules_v2.py scripts/ocr-corpus/rules-proposal.json` | exit 0 — **PASS**, 406 checks, 0 failed: schema/version 2/status/G0-pending (`ownerApproval.granted=false`), 1 valid candidate rule (exact 7 keys, trimmed ≤512, `UNVERIFIED` identity placeholders, anchored NonBacktracking-compatible `[0-9]{9}`, digit probes match/reject, unique RuleKey, decoded label `شماره پیگیری`), `rulesEvidence` matches F16 counts, 2 schema-shaped pending candidates (F12, F02), 16 families sum 342 unique / 401 files, aggregate sums (readable 335, specific 170, linked 107, cluster≥6 247, version 3, loose SMS 78), label rows 433/188 and source counts, SMS anchor included, foreign remittance excluded OQ-8, privacy scan (no opaque ids, no 64-hex digests, no path literals, ASCII-only file bytes, only allowlisted/synthetic labels decoded) (`rules-validation-v2.json`) |
| `python -I consistency_check.py` | exit 0 — **PASS**, 1391 checks, 0 failed: corpus re-hash 401 files / 342 unique SHA; 401/401 ids recomputed and matched; registry 16 rows / 401 unique ids; private evidence 342 records mapped 1:1 to unique SHA/families; proposal family counts equal aggregates recomputed from private evidence; no long digit values except opaque ids; no paths in private evidence (`consistency-check.json`) |
| `python -I scripts/ocr-corpus/label.py inventory-validate --file <private canonical registry>` | exit 0 — `{"rows": 16, "banks": 1, "forms": 16, "versions": 1}`; registry stays ignored/private (updated notes + candidate rule ids) |
| `python -I scripts/ocr-corpus/label.py inventory-validate --file <ocr-inventory-template.json>` | exit 0 — `{"rows": 0, "banks": 0, "forms": 0, "versions": 0}` |
| `python -B -m unittest tests.test_ocr_manifest tests.test_receipt_eval tests.test_sandbox` | 48 tests, 48 passed, 0 failed, 0 skipped — existing Python tooling/evaluator unchanged and green |
| `git ls-files -- sample` (worktree and main checkout) / `git check-ignore` private outputs | empty / ignored under `.git/info/exclude:9:/sample/` |
| Graphify | **N/A (recorded):** only a Markdown document and a JSON proposal changed; no code or test source changed, so graphify regeneration/`--check` is not applicable per AGENTS.md ("Documentation-only edits do not require regeneration"); no `graphify-out` committed |

Continuation evidence run id: `%TEMP%/gs-evidence/c/OCR-04/ocr04-rules-20261231/` — `preflight-check.json`, `heartbeat-1.json`, `heartbeat-2.json`, `full-scan2.stdout.jsonl`, `aggregate-fas.json`, `full_scan.py`, `ocr_tokens.py`, `pilot_*.py`, `geo_check.py`, `build_proposal.py`, `validate_rules_v2.py`, `rules-validation-v2.json`, `consistency_check.py`, `consistency-check.json`, `rules-proposal.v1.bak.json`, `registry.v1.private.bak.json`; private evidence: ignored `sample/derived/ocr-bank-inventory/persian-ocr-evidence.json` and updated canonical private registry. First-pass evidence remains at `%TEMP%/gs-evidence/c/OCR-04/ocr04-prep-20261231/`.

## Gates

| Gate | Status | Evidence |
|---|---|---|
| G0 owner/UI gate | **pending (owner approval required, not granted)** | Preparatory card authorized by rev 4.8 APPROVED WITH CONDITIONS §AA (V10 merged; preflight ALLOW; lease active for PID 12156); owner approved only same-branch local evidence/labeling continuation (2026-12-31 05:02 Tehran); **G0 owner approval of the filled bank/template registry and `TrackingRule` records is explicitly NOT granted** — 1 candidate rule + 2 pending candidates delivered for owner review; no auto-pass enabled; final closure waits on owner approval. |
| G1 build | n/a (recorded) | Documentation/JSON proposal only; no product/web/test build applicable; validator/consistency scripts run under `python -I`. |
| G2 L2 focused | pass (local validation) | `validate_rules_v2.py` → PASS 406/0; `consistency_check.py` → PASS 1391/0; `label.py inventory-validate` PASS 16 rows; local OCR pass completed 342/342; existing Python regressions 48/48. No host API/PostgreSQL involved (preparatory local analysis only — DB/server mode n/a). |
| G3 browser→API→PostgreSQL E2E | n/a (recorded) | No screen, API, app or DB changed. |
| G4 regression | pass (card scope) | Existing Python tests 48/48 pass; only the two owned files changed; full backend suite/L3-real round not applicable to a local docs/JSON prep card and not run (no product surface changed). No test/assertion/gate removed or weakened. |
| G5 graphify | n/a (recorded) | Documentation-only + JSON proposal; no source/test change; nothing staged for graphify; `graphify-out` never committed. |
| G6 synthetic/mock safety | pass | Aggregate counts + allowlisted vocabulary + synthetic fixtures only; no private values/sample ids/paths/raw OCR text in repo; `git ls-files sample` empty; no external model/provider/upload; no GPU/Ollama; no paid service; no install/network; no DB/server/UI; no secrets; `.claude/` untracked and never staged; single-thread light workload. |
| G7 handoff + commit + push | **partial — branch-only local commit (per instruction)** | Implementation commit (2 owned files) + handoff commit on branch `plan/rev4.8/OCR-04`; **not pushed, not merged, tracker NOT edited** (branch-only instruction; single integration steward handles merge/tracker/publication). Lease `ocr-prep-rules` retained for steward/owner decision; not released by this lane. |

## Rollback and downstream

- **Rollback:** revert the branch commits (two owned files only; no existing file touched); the first-pass commits precede this continuation. Optional: delete the private ignored derived outputs under `sample/derived/` (worktree `sample/derived/ocr-bank-inventory/` including `persian-ocr-evidence.json`; canonical `ocr-bank-inventory-proposed.json` and its backup in the evidence dir).
- **Downstream:** `OCR-05`, `OCR-09A/B`, `OCR-13A/B`, `OCR-16A`/`OCR-17` consume the approved registry/rules. Until the owner grants G0 approval of the filled registry and any `TrackingRule` records, no family is supported and no rule may be enabled; this card neither activates nor blocks any existing runtime behavior.
- **Next step for owner:** review the 16 structural families, Persian-OCR evidence, the F16 candidate rule and F12/F02 pending candidates; provide human double-labeled/adjudicated labels (OCR-01 label tooling, S11 double-review) and approve (or redirect) the registry vocabulary (`bank`/`method`/`form`/`version`) and concrete `TrackingRule` records; record G0 decision in `OWNER-DECISIONS.md` and the handoff. Until then G0 remains PENDING and no rule may be enabled.

## Continuation record (2026-12-31, same branch)

- **Owner approval:** 2026-12-31 05:02 Tehran ({selection: «ادامه تکمیل OCR-04», answer `Sentinel_dec9abcf37cc8191a2a480182c9b2871`}) — **local evidence/labeling continuation only; NOT G0 approval, NOT auto-pass, NOT OCR-service/payment implementation.**
- **Concurrency/lease:** worktree `D:/Project/goldsettel-wt/OCR-04`, branch `plan/rev4.8/OCR-04`; previous session PID 3036 dead; steward recovered stale `ocr-prep-rules` lease and acquired it for PID `12156` (`claude.exe --session-id 2cfd2fd4… --name "GoldSettle OCR-04 evidence continuation"`). `node scripts/concurrency-check.mjs --task OCR-04 --lane C --branch plan/rev4.8/OCR-04 --json` → **ALLOW** (exit 0; own lease active; blockers `[]`; V10-MERGED reached). Heartbeats refreshed (`heartbeat-1/2`). C11I lane A (`core-schema`, `telegram-owners`) disjoint; no new lease/DB/UI/browser/E2E/fixture/Telegram/Kimia resource touched. Lease retained at end for steward/owner decision; not released by this lane.
- **Work performed:** local-only Persian OCR evidence pass over 342 unique images (independent thread, isolated OCR-03 `fas` toolchain), prior Latin evidence reused; aggregate and private ignored derived outputs only; no raw OCR text emitted/committed; no product code/tracker/main edit/push.
- **Branch commits:** first-pass implementation `b7bab8a` + handoff `4d45c88` + SHA record `1308429`; continuation implementation commit (this file + `scripts/ocr-corpus/rules-proposal.json`) and handoff commit recorded in `handoffs/OCR-04.md`. Nothing pushed; tracker/main untouched (single integration steward owns integration/publication). G0 remains **PENDING**; session stops here.
## Annotation continuation record (2026-12-31, same branch)

- **Owner instruction:** 2026-12-31 — owner approved local OCR-04 labeling/rules completion acceleration within the same preparatory scope: local-only human-assisted double-labeling and adjudication workflow, CPU-light only, no product/tracker/main/push, **NOT G0 approval**, no auto rule and no financial activation.
- **Concurrency/lease:** worktree `D:/Project/goldsettel-wt/OCR-04`, branch `plan/rev4.8/OCR-04`, starting HEAD `b23d89f`. Own lease `ocr-prep-rules` (task OCR-04, lane C, branch `plan/rev4.8/OCR-04`, PID 6172, session `bff15eff-bce6-45a9-afb2-8b39efca8271`, acquired `2026-12-31T09:32:18.132Z`); `node scripts/concurrency-check.mjs --task OCR-04 --lane C --branch plan/rev4.8/OCR-04 --json` → **ALLOW** (exit 0; own lease active; blockers `[]`; V10-MERGED reached). Heartbeat refreshed before expiry. V09 lane A holds the `fixture` lease (disjoint; not touched); no fixture/DB/API/runtime/GPU/model/other worktree touched.
- **Work performed:** local-only annotation packet staged from existing private ignored derived artifacts (read-only re-use of `persian-ocr-evidence.json`, manifest, registry, features; no new OCR/model pass); 35-sample queue (17 F16 unique + 18 lookalike/missing-label examples), blank worksheet, empty label store, status/protocol summary, 2 local helpers; additive `annotationWorkflow` section in `scripts/ocr-corpus/rules-proposal.json`; 0 labels fabricated; 0 labels present; G0 remains **PENDING**.
- **Private packet (ignored, not committed):** `sample/derived/ocr-annotation-queue/`; `git ls-files sample` = 0.

## Owner-review continuation record (2027-01-01, same branch)

- **Owner instruction (2027-01-01):** owner-reviewed Astra-assisted 35-row r1 candidate file (private local, outside repo) — owner approved preparatory labeling/rules, confirmed row #22 non-receipt, corrected row #14 sign normalization candidate, others as proposed. This is preparatory reference only: **NOT independent blind truth, NOT official human label mutation, NOT G0 rule approval, NO final DONE**; no product code, no tracker, no remote push, no unit tests, no external model/provider/paid service/training; no raw image/receipt values/text displayed or transmitted; no shared input modified.
- **Concurrency / lease:** worktree `D:/Project/goldsettel-wt/OCR-04`, branch `plan/rev4.8/OCR-04`, starting HEAD `c5b8a11`. Official lease `ocr-prep-rules` acquired for genuine PID **34732** (lane B, branch `plan/rev4.8/OCR-04`, acquired `2027-01-01T00:07:45.850Z`, expires `01:07:45Z`); PID verified as this session's `claude.exe` (`--session-id dac02263-… --name "GoldSettle OCR-04 owner-reviewed rule candidates"`). `node scripts/concurrency-check.mjs --task OCR-04 --lane B --branch plan/rev4.8/OCR-04 --json` → **ALLOW** exit 0 (`preflight-check.json`; blockers `[]`; V10-MERGED reached). Heartbeat recorded (`heartbeat-1.json`, expiry `2027-01-01T01:12:34.244Z`). Other active leases (`core-schema`/`ui` D07U lane A; `gpu-model` OCR-16B lane C) disjoint; shared annotation packet read-only (OCR-16B worker's files untouched). Own lease released at the end via the documented V10 release (`lease-release.json`).
- **Work performed:** local aggregate-only script over the owner-reviewed CSV (same 35 queue samples; 0 values/ids/paths emitted; privacy self-check pass); additive `ownerReviewedR1` section in `scripts/ocr-corpus/rules-proposal.json` (6 digits-only candidate rule deltas with `UNVERIFIED` placeholders and `[0-9]{width}` patterns, all disabled; 3 blocked pattern groups `pattern: null`; 8 singletons; owner review counts 33/1/1; approved negative-transfer normalization rule; width conflict 22/0/22; 9 owner decisions still needed; 9 missing-for-independent-annotation items) + additive `CONTESTED` assessment on the prior F16/F12/F02 candidates + 2 appended gaps; this document section. No official labels written (label store still 0 records); no rule enabled; G0 remains **PENDING**.
- **Branch commits:** implementation commit (this file + `scripts/ocr-corpus/rules-proposal.json`) and handoff commit on `plan/rev4.8/OCR-04`, recorded in `handoffs/OCR-04.md`; local only (not pushed, tracker not edited). Session stops after this deliverable.
