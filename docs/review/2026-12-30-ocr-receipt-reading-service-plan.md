# GoldSettle — OCR / Receipt Reading Service Plan (proposal for owner review)

**Status:** PROPOSAL ONLY — 2026-12-30 — **not approved, tracker NOT updated, no product code changed.** This planning document is committed docs-only for review; the approved tracker (`2026-12-23-task-tracker.json`), `AGENTS.md` and all code remain unchanged until the owner approves the proposal and answers OQ-1…OQ-9.
**Inputs:** owner request (two messages, 2026-12-30) + private local sample corpus `D:\Project\goldsettel\sample` (locally excluded via `.git/info/exclude`, 0 tracked files) + current code (`server/ReceiptReader.cs`, `ReceiptTools.cs`, `ReceiptRaster.cs`, `PaymentMatching.cs`, `ReviewQueue.cs`, `MessageProposal.cs`, `Telegram.cs`) + `scripts/receipt_eval.py` / `tests/test_receipt_eval.py` + `tasks/S09.md`, `S10.md`, `S11.md`, `S17.md`, `S25.md` + rev 4.7 plan (`OWNER-DECISIONS.md` §W: OCR evaluation immediately after E07; D13 auto-acceptance deferred).
**Priority order (owner):** correctness & safety → usable coverage → latency → resource/cost efficiency. No engine or architecture is selected without benchmark evidence.
**Privacy:** this document contains only aggregated counts and structural facts. It contains no amounts, names, card/IBAN/account numbers, tracking codes, phone numbers, message text, chat title, image content, hashes or per-file identifiers. All analysis artifacts (manifest, thumbnails, contact sheets) live only under `%TEMP%\gs-ocr-plan\` (local, ephemeral) and the corpus stays untouched.

---

## 0. Executive summary

1. The corpus is **401 files but 342 unique images** (50 exact-duplicate groups covering 109 files; 43 perceptual-similarity clusters covering 121 unique images — heuristic, to be verified by labeling). At least 307 of 342 unique images (≈90 %) are bank-receipt-like: **202 digital** (162 app/web/printed screenshots, 31 photos of screens, 9 SMS-text receipts) and **105 paper slips/forms**; 2 foreign remittance receipts; 5 non-receipt bank documents; 24 unrelated; 4 unclear. One photo shows a stack of multiple paper slips → **401 images are not 401 payments**.
2. The chat export links **all 325 WhatsApp-exported images** through 333 attachment messages (330 unique file refs; 2 images repeated), but **only 12 of 333 have caption text**; 302 of 333 attachments share one date/hour (a batch import). Adjacent messages are useful context but never ground truth; association must be recorded explicitly with provenance and uncertainty flags.
3. Existing reader is `receipt-v1` (`ReceiptReader` + `LocalReceiptTools`): Tesseract CLI with the misnamed `-l fas+eng`, ImageMagick, Poppler, zbar. **On this machine Tesseract 5.4.0 has only `eng` + `osd` (no `fas`), and `magick`, `zbarimg`, `pdftoppm`, `pdfinfo` are not installed** → the current reader returns `unavailable` for the missing tools. S09's real-tool test is skip-gated by `GOLDSETTLE_TEST_RECEIPT_TOOLS=1`.
4. S11 already has an offline evaluator (`scripts/receipt_eval.py`, anonymized JSON rows, payment-group split, tuned/held-out, BLOCKED on false accept). It covers only `tracking/amount/unit` and "auto" decisions; it needs additive extensions for receipt-reading field-level quality (confidence bins, abstention, coverage, receipt-level correctness, p50/p95, per-bank/form/quality, latency, resources).
5. Proposal: keep OCR as **evidence only** inside the .NET 10 process behind a **versioned async `ReceiptReadingService`** (bounded queue + out-of-process tool/model adapters), separate from caption interpretation (existing `MessageProposal`), duplicate detection, payment matching (`PaymentMatching`) and settlement verification (P01, blocked). Fast path → bounded second pass → human review. **No automatic acceptance or posting (D13 stays deferred).**
6. Benchmark design: locked tune/test split grouped by deduplicated payment, independent double labeling + tie-break, identical input/truth across candidates (Tesseract, local Ollama vision models, template/layout + cascade), metrics on the actual target hardware (RTX 3050 Laptop 4 GB VRAM). Thresholds are **proposals pending owner approval**.
7. Delivery: 14 small cards (`OCR-01`…`OCR-14`, Sonnet 5.6 Medium). Three cards (`OCR-01`–`OCR-03`) are preparatory and do not touch product code or the active V06→E07 chain; the rest are prioritised immediately after E07 acceptance.

---

## 1. Observed facts (measured locally, 2026-12-30)

### 1.1 Corpus structure (measured)

| Fact | Value |
|---|---|
| Image files | 401 (76 in `sample\`, 325 in `sample\whatsapp-export-20261230\`); all JPEG |
| Chat-history files | 1 TXT (800 lines, UTF-8 no BOM); 5 PDF references in the chat have no local file |
| Unique SHA-256 | 342 |
| Exact-duplicate groups | 50 groups / 109 files (largest group 4 copies) |
| Root files that are byte-identical to a WhatsApp-export image | 57 of 76 (re-saved copies) |
| Root-only unique images | 17 (the earlier sample set) |
| Perceptual near-duplicate clusters (64-bit dHash Hamming ≤ 6) | 43 clusters / 121 unique images (heuristic, includes same-template false positives) |
| Chat attachment messages | 333 (1 ref each) → 330 unique refs; 2 images referenced twice; 325/325 export images referenced |
| Attachment messages with caption text | 12; file-only 321 |
| Attachment dates | 302 of 333 on 2026-12-30 (hour 13) — batch import; 31 spread over 20 dates from 2025-04 to 2026-12 |
| Dimensions | 360×224 minimum, 1920×2560 maximum; portrait 333, landscape 67, square 1 |
| File size | 12 KB – 1.13 MB |
| EXIF | 10 files carry EXIF; 2 have orientation=8; 0 GPS/Make/Model |

### 1.2 Visual triage (single reviewer, thumbnails; ± a few; to be confirmed by full-resolution double labeling)

| Category | Unique images |
|---|---|
| Digital receipt — native screenshot / web print / scan (app & internet-bank receipts, cheque-transfer receipts, bill-payment receipts) | 162 |
| Digital receipt — photograph of a screen (glare, reflections, moiré, perspective) | 31 |
| Digital receipt — SMS-text receipt screenshot | 9 |
| Paper slip/form — photograph or scan (stamps, handwriting, folds, perspective, low light) | 105 |
| Foreign remittance confirmation (English, non-IRR) | 2 |
| Bank document that is not a payment receipt (letters, cheque/statement) | 5 |
| Unrelated (ID card, banknote photos, IT/design screenshots, letter, art, blank) | 24 |
| Unclear at thumbnail size | 4 |
| **Total** | **342** |

Further observations:
- **Banks/brands (visible from headers/logos, non-exhaustive):** Bank Mellat mobile app is the largest single digital family (roughly 50 receipts + photos of screens); Saman-branded family (`b`/`btransfer`/SMS) roughly 30+; `bam.ir` orange “instant transfer” receipts roughly 15–20; Refah Kargaran; Bank Maskan (green); an “H”-logo bank app/slips; paper slips from several banks (Refah Kargaran, Keshavarzi, Mellat-family, Sepah-type forms and others). **Exact per-bank counts require the labeling pass (OCR-01/02).**
- **Payment methods seen in text:** PAYA (پایا), SATNA (ساتنا), card-to-card, instant/temporary transfer, internal transfer, voucher/remittance, bill payment, transfer request, ID-tagged deposit.
- **Labels seen:** amount (ریال; some toman), fee, tracking number (شماره پیگیری), reference (شماره مرجع), transaction/request identifiers, date, time, source/destination account (masked card or IBAN-like strings), depositor/recipient name, status (“successful / pending / request registered”).
- **Digit scripts:** Persian digits with `٬`/`,` separators dominate; Latin digits appear in identifiers; two English receipts.
- **Multiple receipts per image:** at least one photo of a stack of paper slips, and occasional two-document photos; exact count undetermined at thumbnail size.
- **Adversarial/quality issues present in the sample:** hand-drawn annotations and watermarks drawn over screenshots, red/green status stamps, torn paper, phone photos of screens, glare, rotation, heavy skew, old yellowed forms with handwriting.

### 1.3 Environment facts (this workstation)

| Item | State |
|---|---|
| Tesseract | 5.4.0 installed; languages **eng, osd only** → existing `-l fas+eng` call cannot succeed |
| ImageMagick (`magick`), `zbarimg`, `pdftoppm`, `pdfinfo` | **not installed / not on PATH** |
| Ollama | installed; local models include `qwen3.5:4b`, `glm-ocr:latest`, `qwen3:14b`, `qwen2.5:7b`, `qwen2.5:3b`, `nomic-embed-text`; several cloud-tagged models (must **not** be used for customer data) |
| GPU | NVIDIA GeForce RTX 3050 Laptop, 4 GB VRAM |
| Python | 3.14.6 with Pillow 12.1.1, numpy 2.4.6 (no OpenCV) |
| Node / .NET | Node 24.18; .NET 10 SDK present |
| Existing code | `ReceiptReader` (`receipt-v1`), `LocalReceiptTools`, `ReceiptRaster` (286 lines), `ReceiptTests.cs` (S09 tests incl. skip-gated real-tool test), `scripts/receipt_eval.py` + `tests/test_receipt_eval.py` (S11 evaluator + 9 unit tests), `tests/ui-receipts.cjs` |

---

## 2. Requirement catalogue (MUST / MUST NOT / SHOULD)

Traceability keys: `S09`/`S10`/`S11`/`S17`/`S25` = original cards; `AGENTS` = project rules; `REV4.7` = OWNER-DECISIONS §W; `OBS` = observed corpus/environment fact in §1; `PROP` = proposed by this plan (needs owner approval where marked †).

### 2.1 Service boundary & inputs (OCR-MUST-01…)

| ID | Requirement | Source |
|---|---|---|
| OCR-MUST-01 | OCR supplies **evidence only**; it never authorizes, selects a recipient, fabricates digits or causes financial side effects. Reading, caption interpretation, duplicate detection, matching and posting are separate stages. | S09, S17, AGENTS |
| OCR-MUST-02 | Accept bounded input: JPEG/PNG/WebP/PDF (PDF ≤ 8 pages, raster ≤ 2400×2400 per current limits), declared MIME must match sniffed bytes, unknown/unsupported formats → outcome `unsupported` and stay in manual queue with original preserved. | S09, existing `ReceiptReader` |
| OCR-MUST-03 | Original bytes are immutable; every crop/region/page traces to `(attachmentId, originalDigest, sourceRevision, page, region, originalCorners)`. Reprocessing **appends** a new reading version and can never overwrite a manual decision. | S09, S07 |
| OCR-MUST-04 | One image/PDF page may contain several slips: each slip gets its own region ID; never index a whole photo as one payment when two or more regions exist. | S09 |
| OCR-MUST-05 | Output is a **versioned** result (`schemaVersion`, `readerVersion`, `engineVersions`, `templateVersion`, `policyVersion`) with stable serialization; consumers pin a minimum schema version. | S09, PROP |
| OCR-MUST-06 | Every extracted field carries: canonical label, raw text, optional normalized value, bounding box, source (printed / handwriting-candidate / QR / template), method, calibrated confidence, uncertainty flags, and version. | S09 |
| OCR-MUST-07 | Fields are returned separately: amount, fee, unit, bank, status, date, time, tracking, reference, transaction ID, form/request IDs, depositor, account owner, clerk, destination, template. Depositor is never merged with message sender, account owner or clerk by name. | S09 |
| OCR-MUST-08 | Money normalization is integer IRR: `toman → IRR ×10`, `ریال/IRR → ×1`; ambiguous or missing unit → no normalized amount, field uncertain. Fee is separate and never added to principal. | S09, AGENTS |
| OCR-MUST-09 | Identifiers (tracking/reference/transaction/form/request) are strings and **retain leading zeros**; any `?`, `؟`, `�`, `*`, `_`, `…`, `...` or control char → not a normalized identifier. | S09, S17 |
| OCR-MUST-10 | Explicit state per field: `value` | `unknown` | `conflict` | `uncertain` (obscured/stamp/handwriting overlap). Unknown is never coerced to zero/empty string. | S09, S10 |
| OCR-MUST-11 | Conflicting evidence (printed vs printed variants, digits vs amount-in-words, handwriting vs printed, QR vs printed) → field forced to **conflict/uncertain**, value withheld (fail-closed). Non-printed evidence may dispute but never fill a missing printed field. | S09 |
| OCR-MUST-12 | QR content is treated as opaque data, never opened, never executed; embedded links are never followed. | S09 |
| OCR-MUST-13 | Bank-specific field labels and tracking patterns come from approved bank/method/form/version rules (`TrackingRule` in `PaymentMatching`); an unmapped form cannot auto-pass — only a full bank reference or transaction ID via explicit per-slip human approval (S10/S17). OCR must not invent labels, guess digits or apply generic length rules. | S09, S17 |
| OCR-MUST-14 | A stamp/colored ink overlapping a digit makes that field uncertain even if OCR read a digit confidently. | S09 |
| OCR-MUST-15 | Missing depositor name stays null and requires manual completion with evidence **and** explicit human confirmation before acceptance; editing a confirmed name invalidates confirmation. | S09, S10 |
| OCR-MUST-16 | All uncertain/conflicting/unreadable/unsupported/timeouts result in **manual review** (status remains review; no automatic acceptance). | S09, S10, REV4.7 |
| OCR-MUST-17 | Results carry calibrated confidence per field and engine metadata; an abstention (`unknown`/`uncertain`) is allowed and recorded; no threshold may be deployed automatically — only through owner-approved config. | S11, PROP† |
| OCR-MUST-18 | Image↔message association records filename/attachment, message timestamp, export provenance, link confidence; caption text is **context evidence only**, never silent ground truth; conflicting amounts between caption and receipt image are flagged, never reconciled by inference. | PROP (owner request §2)† |
| OCR-MUST-19 | The service is idempotent on `(attachmentId, originalDigest, sourceRevision, readerVersion, configVersion)`; duplicate delivery/restart yields one reading; retry of a transient failure is bounded with cap and records failure class. | S07, S09, PROP |
| OCR-MUST-20 | Bounded resources: per-file/per-job timeout, max pages, max pixels/bytes, max concurrent jobs, bounded queue with backpressure; cancellation propagates and kills child tool processes. | S09, existing `LocalReceiptTools`, PROP |
| OCR-MUST-21 | Restart recovery: queued/unfinished jobs survive restart and resume without duplicate results; a crash mid-job leaves no partial version. | S07, PROP |
| OCR-MUST-22 | Every receipt reading is append-only audited (actor, outcome, reader version, timings, failure class); logs hold no raw sensitive values (no amounts, names, identifiers, QR payloads, image bytes). | AGENTS, PROP |
| OCR-MUST-23 | Processing is local by default; **no receipt/chat data leaves the machine** — no cloud-tagged Ollama models, no external APIs, no telemetry upload. | owner request, AGENTS |
| OCR-MUST-24 | Fail-closed on tool/model unavailability: outcome `unavailable` with the missing tool name; original preserved; never a silent pass. | S09, existing code |
| OCR-MUST-25 | Reading time and age are recorded separately for queue/read; SLA metrics use denominators (`p95_n`). | S11 |
| OCR-MUST-26 | The S11 held-out sets are split by underlying payment (including re-photographed variants); duplicate group can never appear in both tune and test; a wrong digit in `001234` counts as a failure; synthetic accuracy never reported as field performance; no valid samples → N/A; low-quality strata reported separately. | S11 |
| OCR-MUST-27 | Final field acceptance requires **≥ 3,000 unique payments** (owner direction) collected with permission over several days; this exploration corpus is for design and validation only, not proof of operational accuracy. *(Note: the current `tasks/S11.md` text says “several thousand permissioned samples”; the exact 3,000 figure is not in the repo text and is recorded here as an owner-stated target to confirm — OQ-1.)* | owner request, S11 |
| OCR-MUST-28 | Automated browser→API→PostgreSQL E2E is mandatory for any changed screen/journey; fixture-intercepted UI tests are supplementary only. | AGENTS |

### 2.2 MUST NOT

| ID | Prohibition |
|---|---|
| OCR-NO-01 | No automatic receipt acceptance, no auto-posting, no automatic threshold deployment (D13 deferred). |
| OCR-NO-02 | No training on operational evidence; no fine-tuning a model on the private corpus without explicit owner decision (OQ-6). |
| OCR-NO-03 | No external model/API calls, no cloud-tagged model selection, no uploads of private images/chat/text. |
| OCR-NO-04 | No committing/uploading images, chat, extracted private values, identifying metadata, contact sheets, manifests or evaluation labels to git/remote. |
| OCR-NO-05 | No opening/executing QR or embedded links; no fetching media URLs inside receipts. |
| OCR-NO-06 | No guessing missing digits/units/names/times; no filling missing printed fields from handwriting/QR/captions. |
| OCR-NO-07 | No changing/overwriting S07 originals, no editing a confirmed manual decision from an OCR rerun. |
| OCR-NO-08 | No weakening or removing existing tests/assertions/E2E/gates to save time; no skipping a failing test or broadening it. |
| OCR-NO-09 | No writes to `goldsettle_stage_local` or other projects’ databases during evaluation; disposable DBs only. |
| OCR-NO-10 | No treating synthetic fixtures or this private corpus as proof of operational accuracy; no reporting accuracy without denominator and reviewer/checker provenance. |
| OCR-NO-11 | No inference of bank identity from a logo alone when the template is not in the approved registry (brand text vs approved template version). |
| OCR-NO-12 | No logging of raw field values, filenames with customer data, or image content in audit/log rows beyond opaque ids and outcomes. |

### 2.3 SHOULD

| ID | Requirement |
|---|---|
| OCR-SH-01 | Cheap fast path for clean digital receipts; uncertain/conflicting results trigger one bounded second pass (different preprocessing or a second engine), then review. |
| OCR-SH-02 | Preprocessing variants: deskew/rotate 90°/180°/270°, perspective rectification, contrast/threshold variants, colored-ink isolation; score by label count as the current reader does, but with a template-aware stop criterion. |
| OCR-SH-03 | Template/layout-aware classification (bank, form, version) to choose the field map and label rules and to preselect the fast path. |
| OCR-SH-04 | Field-specific validators (amount/words agreement, date/time format, tracking pattern per approved rule, digit-script normalization, check for obscured regions). |
| OCR-SH-05 | Dedupe group: exact hash + perceptual similarity + composite identity (bank, identifier, amount, date) to link re-photographed or re-sent receipts without merging distinct payments. |
| OCR-SH-06 | Monitoring: queue depth, job age, p50/p95 read time, timeout/unavailable/failure counts, abstention rate, second-pass rate, review rate, resource peaks (RAM/VRAM), all without PII. |
| OCR-SH-07 | Cold vs warm model timing; behavior under concurrent arrival near the 18:00 Tehran cutoff (no special financial effect — only throughput measurement). |
| OCR-SH-08 | Reproducible benchmark: pinned tool/model versions and hashes, fixed seeds, immutable run manifest (no private values in report). |
| OCR-SH-09 | Failure isolation: one bad image cannot block the queue or the next message. |
| OCR-SH-10 | Deterministic per-image result given identical config/versions (or recorded stochasticity). |
| OCR-SH-11 | Operator-triggered manual re-read from the panel (existing `POST /api/message/{id}/analyse-receipt`) remains available and audited. |

---

## 3. Service boundary and input/output contract

### 3.1 Boundaries (who owns what)

| Stage | Owner | Output | Never does |
|---|---|---|---|
| Intake & original storage | S07 / existing `Originals` | immutable bytes, digest, MIME, revision | no interpretation |
| **Receipt Reading Service (this plan)** | OCR workstream | versioned reading: slips, regions, fields, evidence, confidence, states | no captions, no dup detection, no matching, no posting |
| Caption/message interpretation | existing `MessageProposal` + `MessageReader` (local Ollama qwen3.5:4b, untrusted text) | intent + quoted evidence | no field fill from captions into receipt fields |
| Association (image↔message) | OCR-13 (new, evidence layer) | link record with provenance + confidence | does not assert truth |
| Duplicate detection | S17 `PaymentMatching` (`PaymentEvidence`, `RegionDigest`, `Similarity`) | dedupe claim | no merging of identities |
| Matching & verification | S17 / S16A / review queue (S10) | `MatchResult`, review items | no bank confirmation claim beyond evidence |
| Settlement verification & posting | P01 (blocked) / mock Kimia D05A2 | postings | untouched by OCR |

### 3.2 Input contract (illustrative, synthetic)

Request (`POST /api/receipt-reading/jobs` — proposed; existing routes stay):
```json
{
  "attachmentId": 9001,
  "originalDigest": "sha256:<64 hex — opaque>",
  "sourceRevision": 3,
  "mime": "image/jpeg",
  "byteLength": 81234,
  "associationId": "assoc:9001",
  "requestedBy": "system:telegram-intake",
  "configVersion": "ocr-config-v1"
}
```
The service reads bytes only from the immutable original store (never from the request body). MIME must equal sniffed bytes; otherwise `unsupported`.

### 3.3 Output contract (synthetic example, `ReceiptReadingV2`, proposed)

```json
{
  "schemaVersion": 2,
  "readingId": "rr:9001:v4",
  "attachmentId": 9001,
  "originalDigest": "sha256:…",
  "sourceRevision": 3,
  "readingVersion": 4,
  "readerVersion": "receipt-v2",
  "engineVersions": { "raster": "magick-x.y", "ocr": "tesseract-5.4.0-fas+eng-v1", "vision": null, "qr": "zbar-x.y" },
  "configVersion": "ocr-config-v1",
  "outcome": "review",
  "failureClass": null,
  "timings": { "queuedMs": 12, "readMs": 1830, "passes": 2 },
  "pages": [{
    "number": 1, "width": 1080, "height": 2400,
    "slips": [{
      "slipId": "9001:p1:r10,20,1000,600",
      "region": { "x": 10, "y": 20, "w": 1000, "h": 600 },
      "originalCorners": [{ "x": 10, "y": 20 }, { "x": 1009, "y": 20 }, { "x": 1009, "y": 619 }, { "x": 10, "y": 619 }],
      "rotation": 0,
      "template": { "bank": "BANK_A", "form": "PAYA_RECEIPT", "version": "v3", "source": "approved-registry" },
      "fields": {
        "amount":  { "state": "value",   "value": "800000000", "unit": "IRR" },
        "fee":     { "state": "value",   "value": "0", "unit": "IRR" },
        "tracking":{ "state": "conflict","value": null, "reason": "printed-vs-second-pass-mismatch" },
        "reference":{ "state": "unknown","value": null },
        "date":    { "state": "value",   "value": "1404-10-10", "calendar": "jalali" },
        "time":    { "state": "value",   "value": "13:41" },
        "depositor":{ "state": "unknown","value": null },
        "bank":    { "state": "value",   "value": "BANK_A" },
        "status":  { "state": "value",   "value": "registered" },
        "method":  { "state": "value",   "value": "PAYA" }
      },
      "evidence": [{
        "label": "amount", "raw": "۸۰۰٬۰۰۰٬۰۰۰ ریال", "normalized": "800000000",
        "bounds": { "x": 300, "y": 240, "w": 320, "h": 34 },
        "source": "printed", "method": "tesseract-psm6-original", "confidence": 0.82,
        "confidenceBin": "0.8-0.9", "version": 1
      }],
      "uncertain": ["tracking"],
      "regionDigest": "sha256:…",
      "secondPass": { "used": true, "reason": "tracking-mismatch", "engine": "local-vision-b" }
    }]
  }],
  "unavailable": [],
  "reviewRequired": true,
  "autoAccept": false
}
```
Rules: `autoAccept` is always `false` in this workstream (D13); `outcome ∈ {review, unavailable, unsupported, timeout, unreadable, disabled}`; `failureClass ∈ {tool-missing, tool-timeout, tool-crash, decode-failed, limits-exceeded, model-unavailable, model-timeout, internal}`. Field `state ∈ {value, unknown, conflict, uncertain}`.

### 3.4 API surface (proposed additions only)
- `POST /api/receipt-reading/jobs` — enqueue (idempotent); returns job id.
- `GET /api/receipt-reading/jobs/{id}` — status/outcome/version.
- `GET /api/receipt-reading/readings?attachmentId=` — versions (existing `receiptReadings` array stays).
- `POST /api/message/{id}/analyse-receipt` — existing manual re-read, now enqueues and is audited.
- Existing `/api/review/queue/{id}/crop` unchanged.

---

## 4. Candidate processing architectures (decision matrix — NOT yet chosen)

| Option | How | Strengths | Weaknesses / risks | Evidence needed before selection |
|---|---|---|---|---|
| A. Tesseract-only (current `receipt-v1` + `fas+eng`) | raster → crop/rectify → tesseract psm6 + psm11 contrast + colored ink + zbar QR | already integrated; offline; deterministic; low RAM; cheap | Persian digit/label accuracy unknown on this corpus; angular/skewed paper slips fail; screen photos fail; no semantic layout | baseline accuracy per stratum |
| B. Template/layout-aware OCR | detect bank/form template (header/logo/anchor text/QR), crop fields by template geometry, then OCR per field | high precision on known templates; cheap; explainable | template explosion (dozens of layouts); paper slips with handwriting vary; missing template coverage | template coverage % on corpus |
| C. Local vision LLM (Ollama) | e.g. `qwen3.5:4b`, `glm-ocr`, `qwen3:14b` with strict JSON schema, temperature 0, untrusted-image prompt | handles skewed/photographed/paper slips; semantic labels | hallucination risk on digits; 4 GB VRAM limits 14b; variable latency; non-determinism; confidence unreliable | exact-field accuracy incl. digit errors; latency/VRAM |
| D. Hybrid cascade (recommended to evaluate) | fast path A/B → verify (words vs digits, template sanity) → bounded second pass C or alternative preprocessing → review | best coverage/precision trade-off; abstention-aware | complexity; orchestration; cost of second pass; needs calibration | ablation on locked test set |
| E. Independently hosted service | separate process/container + queue | isolation, scaling, independent deploy | extra ops; no need at current volume; two deploy units | only if in-process fails SLO/limits (not expected) |

**Explicitly no assumption that any model is superior.** `glm-ocr:latest`, `qwen3.5:4b` and `qwen3:14b` are candidates only until the benchmark runs. Cloud-tagged models are excluded by OCR-NO-03.

### 4.1 Preprocessing candidates
Rotation (0/90/180/270 by label-count score — current approach), deskew ±15°, perspective quad detection/rectification (`ReceiptRaster.Rectify` exists), contrast/threshold variants (existing `contrast`), colored-ink isolation (`colored-ink`), upscale small crops, glare reduction (channel normalization), page split heuristics for multi-receipt photos, text-line segmentation.

### 4.2 Selective second-pass policy
- Fast path returns candidate fields with per-field evidence.
- Field-level consistency checks: amount vs amount-in-words; tracking pattern vs approved rule; date/time well-formed; obscured-region overlap.
- If any critical field (`amount`, `tracking`/approved identifier, `unit`) is `unknown`/`conflict`/`uncertain`, or label count < threshold, or a template's required fields are missing → one bounded second pass (different preprocessing or a second engine), capped by total timeout and attempt count.
- Second-pass output that disagrees with the first → `conflict`, never a majority vote.
- Still uncertain → manual review. Never loop, never auto-accept.

### 4.3 In-process vs hosted decision
Recommendation: **in-process modular service** in the existing .NET 10 host (`BackgroundService` + bounded `Channel` + `IReceiptReadingEngine` adapters that shell out to local tools/models, mirroring `LocalReceiptTools`), with a single worker process per machine (one writer, consistent with the local-PG “one writer” rule) and a documented extraction seam (`IReceiptReadingService`) if later scale requires hosting. Rationale: current volume (≤ a few hundred images/day at 18:00 peak), 4 GB VRAM shared with Ollama, one deployment unit, no new infrastructure; measured evidence from the benchmark can overturn this (OQ-3).

---

## 5. Evaluation / exploratory baseline design

### 5.1 Workload identity
- Unit of truth = **receipt in an image (or slip region)**, grouped by **deduplicated payment group** (exact SHA + perceptual similarity + composite identity bank/identifier/amount/date). 401 files → 342 unique images → distinct payment groups TBD by labeling (likely well below 342).
- Variants (re-photographed, re-sent, screenshots of same payment, duplicate chat attachments) live in the **same group** and never straddle tune/test.

### 5.2 Independent labeling
- Two independent labelers per slip (primary + checker must differ; S11 `reviewer != checker`), blinding: neither sees OCR output.
- Tie-break by accountant/owner per S11; disagreements recorded, not averaged.
- Labels capture: genuine receipt? slip regions, bank, form/template, method, quality class (clear/screenshot/photo-of-screen/paper-photo/scan/low-quality/obscured), language, expected values for `amount(IRR)`, `unit`, `fee`, `tracking`, `reference`, `transaction`, `form`, `date`, `time`, `depositor`, `status`, `bank`, `method`; each with reviewer, checker, adjudication.
- Chat association labels: linked message timestamp, caption present?, caption–receipt conflict (amount/identifier) flag, association confidence (high/medium/none), and `ambiguous` when adjacent messages could belong to the image.

### 5.3 Split
- Locked `tune`/`test` split at payment-group level, stratified by bank family × format (digital / photo-of-screen / SMS / paper) × quality class, with a fixed seed and an immutable split manifest. Stratum counts frozen before benchmark; any later addition goes to a separate hold-out 2 pending owner approval.

### 5.4 Metrics (per field, per stratum, with denominators)
- **Per-field exact accuracy**: `correct / labeled_present` (string-exact for identifiers; exact IRR for money; unit included).
- **Non-abstained precision** (accuracy when the engine returns a value) and **abstention rate**.
- **Coverage** = fraction of slips where the engine produced any value for the field; **usable coverage** = fraction where all critical fields correct and no conflict.
- **Receipt-level correctness** = all critical fields exact.
- **False-accept rate** and **incorrect high-confidence results** (confidence bin ≥ high): must be reported; any such error blocks a threshold proposal.
- **Errors by bank / form / quality** (confusion counts), low-quality strata separately.
- **Manual-review rate** = referral / total.
- **Latency**: p50/p95 read+queue with `p50_n`/`p95_n`; **throughput** (receipts/min at concurrency 1/2/4); **resources** (peak RSS, VRAM, CPU %) per engine/pass; **cold vs warm**; **concurrency near 18:00** simulation (burst of N); **failure cases** (missing tool, corrupt image, timeout, model not loaded, cancellation, restart mid-job).
- **Cost per receipt**: local compute time × measured energy proxy or wall-time; no external cost assumed.

### 5.5 Exploratory baseline (what this corpus can and cannot show)
- Can: design label schema, verify split/dedupe, debug extraction, compare engines on identical data, estimate abstention/review rates, latency on target hardware.
- Cannot: prove operational accuracy or set final acceptance thresholds. S11’s ≥ 3,000-unique-payment collection plan stays mandatory for eventual field acceptance. Synthetic fixtures (existing `receipt_eval.synthetic()`) are smoke only and never reported as field performance.

---

## 6. Fair benchmark design

1. Build one **frozen labeled dataset** from the private corpus (labeled slices in a private local store; only aggregate reports committed? — **no**, reports stay local/private, only final aggregated numbers may be recorded in the repo docs, no values).
2. Every candidate receives byte-identical inputs and identical ground truth; preprocessing options are explicitly part of the candidate configuration (reported).
3. Candidates: (a) current `receipt-v1` with corrected toolchain; (b) Tesseract `fas+eng` best-of variants; (c) template/layout variant; (d) local vision models (each separately, plus with/without preprocessing); (e) cascade combos.
4. Run each candidate on the locked tune split first; parameters frozen; then one run on the test split.
5. Report the full metric table (§5.4) per candidate and per stratum, with run manifest (versions, hashes of model files, config, date, hardware).
6. Failure-case suite (synthetic + selected labeled cases): clean digital, photo-of-screen, paper slip, multi-receipt photo, stamp-over-digit, handwriting overlay, QR-only, blurry, rotated, unsupported format, corrupt bytes, tool missing.
7. Cold-start (first call after model unload) vs warm; concurrency burst; restart mid-job.
8. Decision: owner reviews table → selects engine/config or requests more data (OQ-2/OQ-4).

**Proposed acceptance thresholds (for owner approval, not yet binding):**
- Field-level: exact accuracy ≥ 99.5% on critical fields (`amount`, `unit`, `tracking` under approved rule) on the final ≥3,000-payment test set, with lower bound of 95% CI ≥ 99.0%; **zero** false-accepts in the evaluation; any test split run producing a wrong high-confidence value on a critical field blocks deployment of that config.
- Coverage: usable coverage ≥ 80% on clear digital receipts; abstention allowed anywhere.
- Safety: no unsupported form accepted automatically; all conflicts/unknowns → review.
- Latency: p95 per single slip ≤ 8 s on target hardware for the fast path, ≤ 20 s including second pass (owner to confirm SLO; aligns with existing 20 s `OcrSettings.TimeoutSeconds`).
- Operations: queue depth and job age bounded; restart recovery 100% in tests; zero external calls (verified by outbound network audit during benchmark).
- Cost: local compute only; peak RSS within 1 GB per worker; VRAM within available 4 GB.

---

## 7. Service operation design

- **Queue:** bounded in-memory channel persisted through store (job rows) so restart recovers; per-attachment job with states `queued → running → done/failed(transient|permanent)`. Priority: manual re-read > app upload > Telegram backfill.
- **Concurrency:** default 1 OCR worker (child processes already single-threaded via `OMP_THREAD_LIMIT=1`), optional 2 with measurement; global semaphore; model lock for Ollama (single call at a time). Bounded queue depth; when full, enqueue is rejected with `backpressure` and the original stays in review (never dropped).
- **Limits:** existing raster 2400×2400×3+1024, text 384 KB, pages ≤ 8, width/height ≤ 6000, memory 128 MiB for magick; add per-job wall clock (default 20 s, configurable), per-tool stdout limits, max second passes = 1.
- **Timeouts/cancellation:** linked CTS per job; child tool processes killed (entire tree) on timeout/cancel.
- **Retry:** transient tool/model failures (model not loaded, temporary IO) retried up to 2 times with backoff; permanent failures (unsupported, decode error, limits) not retried; failure class stored.
- **Idempotency:** unique key `(attachmentId, originalDigest, sourceRevision, readerVersion, configVersion)`; repeated enqueue returns existing job; reading versions increment only on explicit re-read.
- **Restart recovery:** startup scans `running` jobs → reset to `queued` if lease expired; reading is applied atomically as one new version.
- **Monitoring (no PII):** counters/histograms — queue depth, job age, queue wait, read duration p50/p95, outcomes, failure classes, second-pass rate, review rate, unavailable tools, peak RSS, Ollama model load state.
- **Failure isolation:** one bad job never blocks others; tool crash kills only its child process; unavailable tool → `unavailable` outcome.
- **Reproducibility:** config version + tool/model version captured in every reading; benchmark manifest pinned.
- **DB:** additive schema bump (projection for jobs + reading v2 fields), idempotent `UpgradeSchema` forward migration, local PG updated per AGENTS §Local PostgreSQL update policy; schema version to be decided in OCR-04 (no schema change in OCR-01…03).

---

## 8. Security & privacy

- Local-only processing (OCR-MUST-23); block cloud-tagged Ollama models at the adapter level (reject model names containing `:cloud`); no outbound requests in the code path.
- Input validation: sniffed-format allowlist, MIME match, byte caps, PDF page cap, no embedded link fetching, no QR execution, decompression-bomb guards via magick limits.
- Original bytes immutable and encrypted at rest as today (S07); derived crops stored only as needed for review, keyed by `(attachmentId, digest, region)`.
- Logs/audit: opaque ids, outcome, versions, timings, failure class only; no raw text, no amount, no name, no tracking code, no image content; logs scrubbed.
- Access control: existing panel roles / 64-char access keys; reading endpoints scoped like existing receipt routes; no new authentication.
- Retention: rule for derived evaluation labels/splits and temporary crops; owner decision pending (OQ-7).
- The private corpus, its labels, splits, manifests and reports stay outside git; only aggregated counts/thresholds approved for documentation may be written in `docs/review` (no values).

---

## 9. Task cards (all executable by Sonnet 5.6 Medium; no oversized cards)

Each card follows the existing G0–G7 gate model (G0 owner gate, G1 build, G2 focused L2 with disposable PG, G3 real browser→API→PostgreSQL E2E where a screen/journey changes or the card’s L3-real, G4 regression full suite + affected UI, G5 graphify fresh + `--check`, G6 safety review, G7 handoff + commit + push with verified remote SHA). Three-phase verification (A focused → B final → C invalidation) applies. Cards marked **PREP** can start now without disturbing V06→E07; all others are ordered after E07.

### Phase 0 — preparatory now (no product code, no tracker change until owner approval)

| ID | Scope (exact) | Deps | Est. | Verification / evidence |
|---|---|---|---|---|
| **OCR-01** (PREP) | Local private corpus registry + annotation toolkit: script that builds an opaque manifest from `sample/` (SHA-256, dimensions, exact-dup groups, dHash clusters, chat-link map with message timestamps/caption presence) into a **gitignored** local path; CLI to record double labels and adjudication (JSONL, local only); no image copies into repo; guard test that fails if private paths are tracked. | — | 0.5–1 d | unit tests on synthetic fixtures; run on corpus → aggregate counts match §1; `git ls-files` proves no private files; G5 graphify; G6 no private values in code/tests. |
| **OCR-02** (PREP) | S11 evaluator v2 (additive): extend `scripts/receipt_eval.py` with field-level exact accuracy, non-abstained precision, coverage, receipt-level correctness, confidence-bin false-accept, manual-review rate, p50/p95 with denominators, per-bank/form/quality strata, keeping the existing JSON contract and BLOCKED rule; new unit tests. | — | 0.5–1 d | `python -m unittest tests.test_receipt_eval` (existing 9 + new); CLI synthetic smoke; no private data; G5. |
| **OCR-03** (PREP) | Windows OCR toolchain preflight + reproducible local setup: install/verify Tesseract `fas+eng` traineddata (version + SHA-256 recorded), ImageMagick, Poppler, zbar/ZXing; run `GOLDSETTLE_TEST_RECEIPT_TOOLS=1` S09 real-tool test; document exact versions and local paths only (no secrets); report what is available. | — | 0.5–1 d | version output + hash; test result; G5 (docs/script only); G6 no secrets. |

### Phase 1 — after E07 acceptance (OCR accuracy evaluation and improvement)

| ID | Scope | Deps | Est. | Verification / evidence |
|---|---|---|---|---|
| **OCR-04** | Service contract v2: `ReceiptReadingV2` schema, field states, `failureClass`, `engineVersions`, `configVersion`, idempotency key, proposed routes; additive to existing `ReceiptReading`; synthetic API examples; schema bump + idempotent `UpgradeSchema` + local PG upgrade per policy. | OCR-03 | 1–1.5 d | L2 contract tests (synthetic fixtures); full suite; graphify; local PG upgrade verification. |
| **OCR-05** | Async receipt-reading queue + worker: bounded channel, persistence for restart recovery, concurrency/timeout/cancellation/retry/backpressure/idempotency, per-attachment job states; no OCR engine change (wraps existing reader). | OCR-04 | 1.5–2 d | L2 tests for queue semantics, restart, duplicate enqueue, cancellation, backpressure; full suite; graphify. |
| **OCR-06** | Benchmark harness on the local private corpus: runs candidate configs on identical locked inputs/truth, emits aggregated report (no values) + resource/latency metrics; synthetic smoke dataset committed. | OCR-01, OCR-02, OCR-03 | 1–1.5 d | synthetic smoke; run manifest reproducibility; no private data in repo; graphify. |
| **OCR-07** | Baseline measurement: run current `receipt-v1` (and Tesseract fas+eng variants) on tune split; produce aggregate baseline report; owner gate G0 for engine selection. | OCR-06 | 0.5 d | aggregate report; decision record. |
| **OCR-08** | Preprocessing + bank/form template classification (deskew/rotation/perspective/contrast/colored-ink/upscale, multi-region split heuristics; template registry from approved rules only). | OCR-04, OCR-07 | 1.5–2 d | L2 with synthetic images; benchmark delta on tune split; graphify. |
| **OCR-09** | Field parser/validator hardening: label dictionary expansion (bank-specific labels via approved registry), money/unit, amount-in-words vs digits, string identifiers with leading zeros, date/time, conflict/obscured fail-closed; keep S09 tests green. | OCR-08 | 1.5–2 d | L2 tests (existing S09 + new cases from corpus patterns, synthetic); full suite; graphify. |
| **OCR-10** | Selective second-pass / cascade orchestration (fast path → checks → one bounded second pass → review), engine adapter interface, config versions; D13 untouched. | OCR-09 | 1.5–2 d | L2 cascade tests (fixtures); tune-split delta; full suite; graphify. |
| **OCR-11** | Local vision-model adapter (Ollama, local-only, cloud-tagged rejected, strict JSON schema, temperature 0, timeout, model lock) + candidate comparison on tune split (qwen3.5:4b, glm-ocr, qwen3:14b if VRAM allows). | OCR-06 | 1–1.5 d | adapter L2 tests (fake model); benchmark table on tune split; graphify. |
| **OCR-12** | Operations hardening: limits, timeouts, cancellation, retry policy, monitoring counters, failure isolation, restart recovery end-to-end tests; L3-real E2E for panel re-read flow + review queue unchanged. | OCR-05, OCR-10 | 1.5–2 d | L3-real E2E (real browser→API→PostgreSQL, synthetic fixtures only); full suite; graphify. |
| **OCR-13** | Image↔message association record + caption conflict flagging: provenance (filename, message timestamp, export), confidence, ambiguous links; adjacent-message context as evidence only; caption amount/identifier conflict ≠ truth. | OCR-04 | 1–1.5 d | L2 tests on synthetic chat fixtures; no inference; graphify. |
| **OCR-14** | Final evaluation & acceptance report on the locked test split of this corpus + design of the ≥3,000-unique-payment collection plan (S11); owner decision gate for thresholds. **No production acceptance claim from this corpus.** | OCR-06, OCR-08…OCR-13 | 1–2 d | aggregate report; owner sign-off. |

Estimated total: ≈ 15–21 person-days of implementation (excluding human labeling effort and the ≥3,000-payment collection). All cards Sonnet 5.6 Medium; none exceeds ~2 days.

---

## 10. Preparatory work that can be done now (without disturbing V06→E07)

- OCR-01 (registry/annotation tooling — local, gitignored outputs), OCR-02 (evaluator v2 — additive, existing tests keep passing), OCR-03 (toolchain preflight/setup — machine-local).
- Human labeling of the private corpus (owner/labeler time; no product change).
- Optional: owner decisions OQ-1…OQ-9 (below) — no code.

They do not touch `server/`, `web/`, existing tests, the tracker, or the local application database, and do not change the active order (V06 → V07 → V08 → C11U3 → C11F → C11G → C11H → C11I → C11J → V09 → E07).

---

## 11. Unanswered business decisions (need owner input)

| ID | Question | Options / default proposal |
|---|---|---|
| OQ-1 | Confirm the S11 final-acceptance sample target: ≥ 3,000 unique payments (repo text currently says “several thousand permissioned samples”). | Confirm 3,000; define collection window and who labels. |
| OQ-2 | Which banks/forms are in scope for the first release (priority order)? | Start with the families present in the corpus (Mellat-app family, Saman family, bam.ir, Refah Kargaran, Maskan, H-logo family, plus paper slips); owner to confirm list and exclusions. |
| OQ-3 | In-process modular service vs separately hosted service. | Proposal: in-process; revisit only on measured SLO/limit failure. |
| OQ-4 | Approve (or change) proposed acceptance thresholds in §6. | Proposed values are starting points only; binding thresholds need approval. |
| OQ-5 | Confidence calibration policy: what confidence level may be shown to operators as “high”, and may any threshold be introduced later? | Default: no automatic threshold; confidence is informational only; operator always confirms. |
| OQ-6 | May a local model be fine-tuned/trained on the private corpus (S11 says no training on operational evidence)? | Default: no training; only prompt/template tuning on the tune split. |
| OQ-7 | Retention period and storage location for derived labels/splits/crops and benchmark reports. | Default: local only, outside git, until owner sets duration. |
| OQ-8 | Are foreign-currency remittance confirmations (English) and SMS-text receipts in scope? | Proposal: exclude foreign remittance; keep SMS as “digital receipt” class. |
| OQ-9 | Should the service process multi-receipt photos automatically (split) or send them to manual review? | Proposal: detect and split, but always review; never auto-assign. |

Also unresolved from S09 scope and not invented here: approved bank/method/form/version tracking mappings (`TrackingRule` registry) must come from the owner/business before any automatic identifier validation; without them OCR only supplies evidence.

---

## 12. Risks & fallback

| Risk | Impact | Mitigation / fallback |
|---|---|---|
| Missing OCR toolchain on this machine (no `fas`, no magick/poppler/zbar) | Current reader `unavailable`; S09 real test skipped | OCR-03 preflight; fail-closed outcome `unavailable`; reader can be disabled (`ReceiptReaderEnabled: false`) routing originals to manual queue. |
| Private corpus too small / batch-skewed (302/333 attachments one day/hour) | Optimistic or biased rates | Never claim operational accuracy; S11 ≥3,000 collection plan; strata reporting; hold-out design. |
| Hallucinated digits by vision LLM | False high-confidence value | Fail-closed conflict rule (two-pass disagreement → conflict); exact-string tests; benchmark false-accept metric; default local Tesseract/template path. |
| Near-duplicate heuristic false positives (same template different payments) | Wrong dedupe grouping | Labeling verification; composite identity; never merge on similarity alone. |
| Image↔message association errors | Wrong context | Explicit provenance + confidence; ambiguous flagged; captions never ground truth. |
| 4 GB VRAM contention with Ollama | Timeouts | Single model lock; model-size limit; fallback to non-vision path on model unavailable. |
| Schema/migration side effects | Local app DB | Additive `UpgradeSchema`; local PG backup before upgrade; rollback via previous app version and reading versions preserved. |
| Rollback | — | Disable reader (`ReceiptReaderEnabled=false`) or new service flag; originals remain; readings are append-only versions; evaluation config revert only (S11). |

**Explicitly unsupported / out of scope:** real bank/Kimia settlement verification (P01 blocked), automatic receipt acceptance (D13 deferred), voice/transcript, cheques/statements as receipts, handwritten letters, ID documents, banknotes, foreign remittances, PDFs with >8 pages, cloud OCR/VLM services.

---

## 13. Acceptance test matrix (summary)

| Area | Test type | Cases |
|---|---|---|
| Contract | L2 synthetic | schema version, field states, failure classes, idempotency key, unsupported MIME, limits |
| Parsing | L2 synthetic (existing S09 + new) | toman→IRR, commas/Persian digits, amount-in-words mismatch, leading zeros, `?`/ellipsis, stamp overlap, QR opaque, missing depositor |
| Queue/ops | L2 | bounded queue, backpressure, timeout/cancel/kill, retry classes, restart recovery, duplicate enqueue |
| Association | L2 synthetic chat | link provenance, caption conflict flag, ambiguous adjacency, missing file ref |
| Privacy/safety | L2/audit | no external calls, cloud-model rejection, no sensitive log content, `git ls-files` clean of private data |
| Benchmark | harness | identical input/truth, split leakage blocked, denominators, synthetic smoke ≠ field performance |
| E2E | L3-real (when panel flow changes) | browser→API→PostgreSQL: review queue shows reading v2, crop trace, manual re-read appends version, no auto-accept/posting |
| Regression | G4 | full backend suite + affected UI scripts + graphify `--check` |

---

## 14. What happens next

1. Owner reviews this proposal and answers OQ-1…OQ-9 (at minimum OQ-1, OQ-2, OQ-4).
2. On approval, a separate planning commit records the approved OCR workstream in the tracker (new cards, order after E07) — **not done now**.
3. Preparatory cards OCR-01…OCR-03 may start immediately after owner approval, in parallel with the active chain; Phase 1 cards start only after E07 acceptance.
4. D13 automatic receipt acceptance remains deferred throughout; no automatic posting or acceptance in any card.
