# GoldSettle — OCR / Receipt Reading Service Plan — Revision 3 (2026-12-30, APPROVED status: owner approval of parallel revision 4.8 with conditions — OWNER-DECISIONS §AA; planning only)

**Revision 3 delta (2026-12-30, **APPROVED with conditions §AA and APPLIED as tracker revision 4.8** — see `docs/review/2026-12-30-parallel-development-plan.md` and OWNER-DECISIONS §Y/§Z/§AA):** owner approved OQ-7a (30-day retention for derived OCR artifacts only), the auto-approval confidence rule (minimum calibrated confidence across critical fields; strict `>` threshold; equality or any hard blocker → manual review; disabled for live activation until acceptance), P-1…P-8 reconciliation direction (§2 of parallel plan), and the D13/OCR-12 split: **D13 = single implementation once (D13A policy + D13B decision integration)**, **OCR-12 = integration/wiring only**, **OCR-13A/13B = acceptance tests**, **OCR-17 = final integrated acceptance**. OCR-12 in §10/§11 below is therefore re-scoped to integration-only and no longer contains decision logic; all cards are re-planned for parallel execution with runtime concurrency safety gate **V10** (first; no parallel development until V10 is merged). Parallel amendment **APPLIED** (tracker revision 4.8: 125 tasks, done 46, ready 16, blocked-prereq 42, blocked-external 1, deferred 20; next eligible **V10**). **Owner conditions (§AA):** max 3 sessions; all development cards Sonnet 5.6 Medium, Opus only planner; after V10, 2 heavy lanes + optional third light/OCR lane only when dependencies, exclusive locks, worktrees, ports, per-task DBs/evidence and workstation capacity are verified; Telegram chain through V09/E07 then OCR priority; independent OCR preparatory work only under approved guards; **P-1…P-8 and Q-A numeric targets are evaluation/benchmark targets only — not authorization for real auto-payment and not replacement of binding acceptance requirements**; S25 capacity waiver kept; no new binding accuracy/latency/coverage/cold-start/resource/queue/calibration threshold; zero critical errors; zero false auto-approvals; 3,000 unique payment locked validation; strict min-calibrated confidence > manager threshold; all hard blockers; feature flag OFF until separate acceptance/activation decision; derived-only 30-day retention; no paid provider or external receipt transfer unless separately approved; 26–30 working days estimate requires measurement.

**Status:** provisions the parallel plan revision 4.8 (APPROVED with conditions 2026-12-30 §AA; applied to tracker revision 4.8). Incorporates owner decisions OQ-1…OQ-9 (2026-12-30). **Planning/documentation only:** no application code, no paid model call, no external transfer, no auto-approval activation.
**Tracker amendment:** `docs/review/2026-12-30-rev4.8-parallel-tracker-amendment.json` — **APPLIED** (revision 4.8); old OCR-only amendment `docs/review/2026-12-30-ocr-rev2-tracker-amendment.json` is SUPERSEDED/history only.
**Sources read (authoritative order):** owner message OQ-1…OQ-9 and 2026-12-30 approval (§AA) > `docs/review/discovery-v0.9/OWNER-DECISIONS.md` (§A–§Z, §AA, C-11, B-15, OI-24, OI-26) > `tasks/S09.md`, `tasks/S10.md`, `tasks/S11.md`, `tasks/S17.md`, `tasks/S25.md` > `docs/review/2026-12-23-*` (replan, decision-list, traceability, task-breakdown) > tracker rev 4.8 (`2026-12-23-task-tracker.json`).
**Privacy:** aggregated counts and synthetic examples only, as in Rev 1; no private values.

---

## 0. Owner decisions incorporated (OQ-1…OQ-9)

| OQ | Decision (owner, 2026-12-30) | Effect on this plan |
|---|---|---|
| OQ-1 | Planner owns collection, dedup, labeling, verification of evaluation data; keep **3,000 unique payments** final target; use existing corpus for early evaluation; no fabricated samples; duplicates ≠ unique; independently verified truth; report collection gaps. | §6.2, OCR-01/02/04/16/17 |
| OQ-2 | Support every Iranian bank/receipt format in the corpus; produce **complete bank × form × version inventory**; explicit tracking rules per family. | §2 (OCR-MUST-30), OCR-04/09 |
| OQ-3 | Architecture = **independently deployable service** (not in-process): versioned APIs, async, durable jobs, auth, retries, idempotency, health, observability, failure isolation; financial/settlement authority stays in GoldSettle engine. | §3, §4, OCR-05/06/07/15 |
| OQ-4 | Derive accuracy/coverage/latency/throughput/concurrency/resource targets from product requirements, with citations; no invented numbers; unspecified metrics proposed separately. | §6 |
| OQ-5 | Manager-configured confidence thresholds (80 % only an example, **no fixed default**); below → manual review; above + all mandatory validations → **automatic PAYMENT approval**; calibrated field confidence ≠ measured accuracy; equality-at-threshold defined; aggregation defined; hard review blockers regardless of confidence; preserve approval authority/audit/read-back/idempotency/reconciliation; OCR confidence ≠ proof of bank collection; test with synthetic/mock only; no live activation. **D13 replanned.** | §7, §10 (OCR-11/12/13), D13 amendment |
| OQ-6 | All suitable methods allowed for evaluation (local training/fine-tuning, preprocessing, templates, local vision models, hybrid cascades, paid online AI); compare accuracy first then coverage, speed, cost, reliability, privacy on identical locked data; document provider retention/training/sharing/redaction/residency/cost/approval before any transfer or paid usage; no leakage; select by measurement. | §5, OCR-16 |
| OQ-7 | Store processed images, annotations, reports in DB with **30-day retention**; specify start, expiry, cleanup, backups, auditability, access control, sizing; reconcile with financial records/original evidence/audit retention; **flag conflicts**. | §8, OCR-14 |
| OQ-8 | Include Iranian bank SMS receipts; **exclude foreign-currency remittances**. | §2, OCR-09 |
| OQ-9 | Auto-detect, segment, process each receipt in multi-receipt images separately; preserve parent provenance, per-receipt identity, duplicate prevention, per-receipt validation; ambiguous segmentation → review. | §2, OCR-08 |

---

## 1. Observed facts (measured locally 2026-12-30; unchanged from Rev 1)

Corpus `D:\Project\goldsettel\sample` (locally excluded; 0 tracked files): 401 JPEG files (76 root + 325 export) → **342 unique SHA**; 50 exact-duplicate groups / 109 files; 43 perceptual-similarity clusters / 121 unique (heuristic). Chat TXT: 492 messages, 333 attachment messages / 330 unique refs (2 repeated), 12 captions, 5 PDF refs missing; 302/333 attachments on one date/hour (batch import). Visual triage (single reviewer, thumbnails ±): ≈202 digital receipts (162 native screenshot/web print, 31 photo-of-screen, 9 SMS), 105 paper slips; 2 foreign remittance (now **excluded** per OQ-8); 5 non-receipt bank docs; 24 unrelated; 4 unclear. At least one multi-slip stack photo (OQ-9 scope). Banks/brands seen: Bank Mellat mobile app (largest), Saman family (`b`/`btransfer`/SMS), `bam.ir` orange, Refah Kargaran, Bank Maskan, “H”-logo bank, several paper-slip banks — **complete inventory is card OCR-04**.

Environment: Tesseract 5.4.0 (eng+osd only, no `fas`), ImageMagick/Poppler/zbar absent, Ollama with local models incl. `qwen3.5:4b`, `glm-ocr`, `qwen3:14b` (cloud-tagged models excluded by default), RTX 3050 Laptop 4 GB VRAM, Python 3.14 + Pillow/numpy. Existing: `ReceiptReader` (`receipt-v1`), `LocalReceiptTools`, `ReceiptRaster`, `ReceiptTests.cs`, `scripts/receipt_eval.py` + `tests/test_receipt_eval.py`, `ReviewQueue` (`recheck`, `save_field`, `confirm_depositor`, `approve_substitute`), `PaymentMatching` (`PaymentClaim`, `TrackingRule`, `PaymentMatchingSettings`), `PaymentPosting` (mock posting), `MessageProposal`.

---

## 2. Requirement catalogue (revision 2)

IDs retained from Rev 1; new/changed rows marked **NEW/OQ**.

### 2.1 MUST

| ID | Requirement | Source |
|---|---|---|
| OCR-MUST-01 | OCR supplies evidence only; no authorization, recipient selection, digit fabrication or financial side effects. Reading, caption interpretation, duplicate detection, matching, verification, posting are separate stages. | S09 §3/§8, S17, AGENTS |
| OCR-MUST-02 | Bounded inputs: JPEG/PNG/WebP/PDF (PDF ≤ 8 pages, raster ≤ 2400×2400); declared MIME = sniffed bytes; unsupported → `unsupported` + manual review, original preserved. | S09 §5, existing `ReceiptReader` |
| OCR-MUST-03 | Originals immutable; crops traceable to `(attachmentId, originalDigest, sourceRevision, page, region, corners)`. Reprocessing appends a version; never overwrites a manual decision. | S09 §4, S07 |
| OCR-MUST-04 | Multi-slip images: each slip gets its own region ID; never treat a whole photo as one payment when ≥2 regions exist. | S09 §4/§5 |
| OCR-MUST-05 | Versioned result (`schemaVersion`, `readerVersion`, `engineVersions`, `templateVersion`, `policyVersion`); consumers pin minimum versions. | S09, OQ-3 |
| OCR-MUST-06 | Per-field evidence: label, raw, normalized, bbox, source (printed/handwriting-candidate/QR), method, calibrated confidence, uncertainty flags, version. | S09 §3 |
| OCR-MUST-07 | Separate fields: amount, fee, unit, bank, status, date, time, tracking, reference, transaction, form/request IDs, depositor, account owner, clerk, destination, template. Depositor ≠ sender ≠ account owner ≠ clerk. | S09 §3 |
| OCR-MUST-08 | Integer IRR: toman→IRR ×10, rial×1; missing/ambiguous unit → no normalized amount; fee separate, never added to principal. | S09 §3/§8, AGENTS |
| OCR-MUST-09 | Identifiers are strings retaining leading zeros; `?`, `؟`, `�`, `*`, `_`, `…`, `...`, control chars → not normalized. | S09 §8, S17 §3 |
| OCR-MUST-10 | Field state: `value` / `unknown` / `conflict` / `uncertain`; unknown never coerced to zero/empty. | S09, S10 |
| OCR-MUST-11 | Conflicts (printed vs printed, digits vs words, handwriting vs printed, QR vs printed) → `conflict`/`uncertain`, value withheld (fail-closed); non-printed evidence never fills missing printed fields. | S09 §5 |
| OCR-MUST-12 | QR treated as opaque data; never opened/executed/followed. | S09 §5 |
| OCR-MUST-13 | Bank-specific labels and tracking patterns come only from approved bank/method/form/version rules (`TrackingRule`); unmapped form cannot auto-pass → full reference/transaction ID only via explicit per-slip human approval. | S09 §8, S17 §3/§5 |
| OCR-MUST-14 | Stamp/colored ink overlapping a digit → field uncertain even if OCR read it. | S09 §5 |
| OCR-MUST-15 | Missing depositor stays null; requires manual entry with evidence **and** explicit human confirmation before acceptance; editing invalidates confirmation (human-only; never automated). | S09 §8, S10 §5 (AC14) |
| OCR-MUST-16 | Uncertain/conflicting/unreadable/unsupported/timeout → manual review. | S09, S10 |
| OCR-MUST-17 | Calibrated per-field confidence and engine metadata; abstention allowed and recorded; thresholds only via owner-approved configuration. | S11, OQ-5 |
| OCR-MUST-18 | Image↔message association records filename/attachment, message timestamp, export provenance, link confidence; caption is context evidence only; amount conflicts flagged, never reconciled by inference. | owner request (Rev 1) |
| OCR-MUST-19 | Idempotency on `(attachmentId, originalDigest, sourceRevision, readerVersion, configVersion)`; bounded retry with recorded failure class. | S07, S09, OQ-3 |
| OCR-MUST-20 | Bounded resources: per-job timeout, max pages, max pixels/bytes, max concurrency, bounded queue + backpressure; cancellation kills child tool/model processes. | S09, OQ-3 |
| OCR-MUST-21 | Restart recovery: queued/running jobs survive restart; crash mid-job leaves no partial result. | S07, OQ-3 |
| OCR-MUST-22 | Append-only audit of reading (actor, outcome, versions, timings, failure class); logs carry no raw sensitive values. | AGENTS, OQ-3 |
| OCR-MUST-23 | Local processing by default. External/paid AI only through the approved provider-governance gate (OCR-MUST-33). No telemetry upload. | OQ-3/6, B-15/OI-24 |
| OCR-MUST-24 | Fail-closed `unavailable` outcome naming the missing tool; original preserved; no silent pass. | S09, existing |
| OCR-MUST-25 | Queue wait and read time recorded separately; p95 with denominator (`p95_n`) and cost/staff-time fields. | S11 §3 |
| OCR-MUST-26 | S11 split by underlying payment incl. re-photographed variants; no duplicate across tune/test; one wrong digit in `001234` is a failure; synthetic ≠ field performance; no valid samples → N/A; low-quality strata separate; independent double review + accountant tie-break; no training on operational evidence (except approved evaluation training under OCR-MUST-33). | S11 §3/§4/§5 |
| OCR-MUST-27 | Final field acceptance requires **≥ 3,000 unique payments** (owner OQ-1, 2026-12-30; S11 §5 “several thousand”); corpus is early evaluation only; planner organizes collection/dedup/labeling/verification; no fabricated samples; duplicates not counted; real-data gap reported. | OQ-1, S11 |
| **OCR-MUST-29 (NEW)** | OCR runs as an **independently deployable service**: separate process/artifact, versioned HTTP API (`/v1`), async job model, durable job store, service authentication, retries, idempotency, health checks (live/ready), observability, failure isolation. Financial/settlement authority remains in GoldSettle central engine. | OQ-3 |
| **OCR-MUST-30 (NEW)** | Support every Iranian bank/receipt format represented in the corpus (incl. SMS receipts, OQ-8; excluding foreign-currency remittances); produce a **complete bank × form × version inventory**; explicit approved tracking-number rule per supported family; unlisted family → review/unsupported. | OQ-2, OQ-8 |
| **OCR-MUST-31 (NEW)** | Manager-configurable confidence threshold(s) (percentage, 80 % is only an example; no fixed default; explicit config required, versioned and audited). Below threshold → manual review. Define equality-at-threshold (see §7.3) and aggregation across critical fields (§7.4). Calibrated confidence is distinct from measured accuracy. | OQ-5 |
| **OCR-MUST-32 (NEW)** | Above threshold **and** after every mandatory business/safety validation passes, **automatic payment approval** (D13) is permitted under the manager policy; any hard blocker (§7.5) forces manual review regardless of confidence; OCR confidence never proves bank collection; existing approval authority, audit, read-back, idempotency, reconciliation preserved; auto-approval not activated until D13 gates pass. | OQ-5, S17, S10 |
| **OCR-MUST-33 (NEW)** | Evaluation may use any suitable method (local training/fine-tuning, preprocessing, templates, local vision models, hybrid cascades, paid online AI) — identical locked data; accuracy first, then coverage, speed, cost, reliability, privacy; for any external provider: documented retention, training/data-sharing terms, redaction, data residency, cost and explicit owner approval **before** transfer or paid usage. | OQ-6 |
| **OCR-MUST-34 (NEW)** | Processed images, annotations, reports stored in the database with a **30-day retention policy**; specify start, expiry, cleanup, backups, auditability, access control, sizing; never delete financial records/original evidence/audit history; conflicts flagged (§8). | OQ-7, B-15 |
| **OCR-MUST-35 (NEW)** | Iranian bank SMS-text receipts are in scope (digital receipt family). Foreign-currency remittance receipts are out of scope. | OQ-8 |
| **OCR-MUST-36 (NEW)** | Multi-receipt images: automatic detection, segmentation, and per-receipt processing; preserve parent-image provenance, per-receipt identity, per-receipt validation and duplicate prevention; ambiguous segmentation fails to review. | OQ-9, S09 |
| OCR-MUST-28 | Automated browser→API→PostgreSQL E2E mandatory for changed screens/journeys; fixture UI tests supplementary only. | AGENTS |

### 2.2 MUST NOT

| ID | Prohibition |
|---|---|
| OCR-NO-01 | No automatic receipt acceptance/posting outside the OQ-5 policy path; D13 inactive until its gates pass. |
| OCR-NO-02 | No training on operational evidence except approved evaluation training/experiments under OCR-MUST-33; no deployment of a trained model without owner approval. |
| OCR-NO-03 | No external/paid AI or model call with private data before the governance gate is approved (OQ-6); cloud-tagged models excluded by default. |
| OCR-NO-04 | No committing/uploading images, chat, labels, manifests, reports or identifying metadata to git/remote. |
| OCR-NO-05 | No opening/executing QR/links. |
| OCR-NO-06 | No guessing missing digits/units/names/times; no filling printed fields from handwriting/QR/captions. |
| OCR-NO-07 | No modifying originals; no OCR rerun overwriting manual decisions. |
| OCR-NO-08 | No weakening/removing tests, assertions, E2E, gates. |
| OCR-NO-09 | No writes to `goldsettle_stage_local` or other projects' DBs during testing/evaluation. |
| OCR-NO-10 | No synthetic data or the private corpus reported as proof of operational accuracy. |
| OCR-NO-11 | No bank inference from logo alone when template not in the approved registry. |
| OCR-NO-12 | No raw sensitive values in logs/audit. |
| **OCR-NO-13 (NEW)** | No auto-approval when any hard blocker exists; no confidence-as-collection-proof; no bypass of financial validations; no live activation or real financial posting during planning/development verification (mock/synthetic only). |
| **OCR-NO-14 (NEW)** | 30-day cleanup must never delete financial records, originals, audit history, or evidence tied to an open/disputed financial record; no silent conflict resolution. |

### 2.3 SHOULD (unchanged IDs) 
OCR-SH-01 fast path → bounded second pass → review; OCR-SH-02 preprocessing variants; OCR-SH-03 template/layout classification; OCR-SH-04 field validators; OCR-SH-05 dedupe grouping; OCR-SH-06 monitoring; OCR-SH-07 cold/warm + 18:00 burst measurement; OCR-SH-08 reproducible benchmark manifest; OCR-SH-09 failure isolation; OCR-SH-10 determinism or recorded stochasticity; OCR-SH-11 manual re-read audited.

---

## 3. Service boundary, API and data architecture (OQ-3)

### 3.1 Components
- **GoldSettle central engine (unchanged authority):** originals (S07), inbox, review queue, caption interpretation (`MessageProposal`), association records, duplicate detection (`PaymentMatching`), payment approval (manual or the OQ-5 automatic path), posting (mock Kimia), reconciliation, audit, summaries. It calls the OCR service as a client and stores the reading versions it consumes as evidence/financial-adjacent records under existing retention/audit rules.
- **OCR Receipt Reading Service (new, independently deployable .NET 10 project):** own process, own configuration, own database schema/store (`ocr` schema in the existing local PostgreSQL instance for development; separate database/instance permitted in deployment), versioned API, job queue/worker, engines (tools/models), retention cleanup, metrics/health. It never touches GoldSettle tables; it receives only a stored-input reference/tuple or uploaded bytes from the engine.
- **Deployment model:** the service may run on the same host as GoldSettle but is deployable/restartable independently; a failure of the OCR service degrades only reading (outcome `unavailable`; originals stay in review), never matching/posting.

### 3.2 API (versioned, `/v1`; synthetic examples)
- `POST /v1/jobs` — idempotent create: `{ "attachmentId": 9001, "originalDigest": "sha256:…", "sourceRevision": 3, "mime": "image/jpeg", "byteLength": 81234, "associationId": "assoc:9001", "configVersion": "ocr-config-v1", "callbackUrl": null }` → `202 { "jobId": "job:…", "state": "queued", "idempotencyKey": "…" }`. Idempotency-Key header or body key; duplicate → `200` with existing job.
- `GET /v1/jobs/{jobId}` — state `queued|running|succeeded|failed`, attempts, failureClass, timings.
- `GET /v1/readings/{readingId}` — `ReceiptReadingV2` (§3.3). `GET /v1/readings?attachmentId=&originalDigest=` — versions list.
- `DELETE /v1/readings/{readingId}` — not allowed for accepted evidence; retention cleanup only (internal job).
- `GET /health/live`, `GET /health/ready` — readiness fails when required tool/model missing or store unavailable.
- `GET /metrics` — Prometheus-style counters/histograms (no PII) or authenticated JSON.
- **Authentication:** service-to-service credential (64-hex key hash persisted, existing access-key conventions; `Authorization: Bearer`), scoped per caller (`goldsettle-engine`); panel users never call the OCR service directly; all panel access stays behind GoldSettle auth. Optional mTLS in deployment. Unauthenticated → 401; wrong scope → 403.
- **Versioning:** `apiVersion` path (`/v1`), `schemaVersion` in payload; additive changes only within a major; deprecation window; engine/config versions recorded per reading.

### 3.3 `ReceiptReadingV2` (synthetic example; unchanged core from Rev 1 + `segmentation` and `confidence` blocks)
```json
{
  "schemaVersion": 2, "readingId": "rr:9001:v4", "jobId": "job:…",
  "attachmentId": 9001, "originalDigest": "sha256:…", "sourceRevision": 3, "readingVersion": 4,
  "readerVersion": "receipt-v2", "apiVersion": "v1", "configVersion": "ocr-config-v1",
  "engineVersions": { "raster": "magick-x.y", "ocr": "tesseract-5.4.0-fas+eng-v1", "vision": null, "qr": "zbar-x.y" },
  "outcome": "review", "failureClass": null,
  "timings": { "queuedMs": 12, "readMs": 1830, "passes": 2 },
  "segmentation": { "parentImageId": 9001, "method": "detected", "slips": 2, "ambiguous": false },
  "pages": [{ "number": 1, "width": 1080, "height": 2400, "slips": [{
    "slipId": "9001:p1:r10,20,1000,600", "parentProvenance": "9001:p1",
    "region": { "x": 10, "y": 20, "w": 1000, "h": 600 }, "rotation": 0,
    "template": { "bank": "BANK_A", "form": "PAYA_RECEIPT", "version": "v3", "source": "approved-registry" },
    "fields": {
      "amount":  { "state": "value", "value": "800000000", "unit": "IRR", "confidence": 0.93, "calibrated": true },
      "fee":     { "state": "value", "value": "0", "unit": "IRR", "confidence": 0.90, "calibrated": true },
      "tracking":{ "state": "conflict", "value": null, "confidence": 0.55, "reason": "printed-vs-second-pass-mismatch" },
      "depositor":{ "state": "unknown", "value": null, "confidence": 0.0 }
    },
    "criticalConfidence": 0.55, "aggregation": "min",
    "evidence": [{ "label": "amount", "raw": "۸۰۰٬۰۰۰٬۰۰۰ ریال", "normalized": "800000000",
      "bounds": { "x": 300, "y": 240, "w": 320, "h": 34 }, "source": "printed",
      "method": "tesseract-psm6-original", "confidence": 0.82, "confidenceBin": "0.8-0.9", "version": 1 }],
    "uncertain": ["tracking"], "regionDigest": "sha256:…",
    "secondPass": { "used": true, "reason": "tracking-mismatch", "engine": "local-vision-b" }
  }] }],
  "unavailable": [], "reviewRequired": true, "autoApprovalEligible": false
}
```
Outcome enum: `review`, `unavailable`, `unsupported`, `timeout`, `unreadable`, `disabled`. Failure classes: `tool-missing, tool-timeout, tool-crash, decode-failed, limits-exceeded, model-unavailable, model-timeout, internal`.

### 3.4 Data model (service DB schema `ocr`, proposed; synthetic identifiers)
| Table | Purpose | Retention |
|---|---|---|
| `ocr.Jobs` | durable job state, attempts, failure class, idempotency key, lease/heartbeat | 30 d after terminal state |
| `ocr.Readings` | immutable reading versions (`ReceiptReadingV2` JSON, parent/child provenance, config/policy versions) | 30 d (see conflict §8) |
| `ocr.Artifacts` | processed rasters/crops/enhanced images (bytea), hash, `retention_start`, `expires_at` | 30 d |
| `ocr.Annotations` | OCR evidence/text overlays (no raw values exported to logs) | 30 d |
| `ocr.Reports` | benchmark/evaluation aggregate reports | 30 d |
| `ocr.CleanupRuns` | deletion ledger (counts, cutoff, actor, run id, failures) | audit-retained (not deleted by cleanup) |
| `ocr.PolicySnapshots` | approved bank×form×version registry & tracking rules snapshots referenced by readings | retained with audit |
GoldSettle retains its own consumed reading versions inside its existing append-only evidence/audit model; the service’s 30-day rule does not delete GoldSettle records (conflict §8.4).

---

## 4. Service operation
- **Async queue / durable jobs:** persisted job rows; states `queued → running → succeeded | failed(transient|permanent)`; lease/heartbeat; startup requeues expired running jobs; priority: manual re-read > app upload > backfill.
- **Concurrency:** worker semaphore default 1, configurable; single model lock for Ollama-like engines; ≥20 parallel is a documented target (C-11, deferred) to be measured, not assumed; bounded queue depth with `backpressure` rejection (job not dropped; original stays in review).
- **Limits/timeouts/cancellation:** per-job wall clock (default 20 s configurable — existing `OcrSettings.TimeoutSeconds`), page/pixel/byte caps as in Rev 1, child process kill on timeout/cancel; one bounded second pass.
- **Retries:** transient (tool crash, model not loaded) ≤2 with backoff; permanent (unsupported, decode, limits, conflicts) no retry.
- **Idempotency:** unique key; repeated enqueue returns existing job; reading versions increment only on explicit re-read or changed config version.
- **Health:** `/health/live` (process), `/health/ready` (store reachable + required tools/models available).
- **Observability (no PII):** queue depth, job age, queue wait, read duration p50/p95, outcomes, failure classes, second-pass rate, review rate, auto-approval-eligible rate, unavailable tools, peak RSS/VRAM, model load state.
- **Failure isolation:** job-level failure cannot block others; OCR service down → GoldSettle records `unavailable` and continues; model failure → fallback to non-vision path per config.
- **Reproducibility:** config + tool/model versions per reading; benchmark manifests pinned.

---

## 5. Model / method benchmark plan (OQ-6)

1. **Locked evaluation data:** labeled corpus (OCR-01/02) split by payment group (tune/test, fixed seed, strata bank × format × quality); benchmark inputs and truth byte-identical for all candidates; **no leakage** (no test data in tuning/prompt/calibration/training).
2. **Candidate families (all permitted, nothing assumed superior):**
   - local OCR (Tesseract `fas+eng` variants; preprocessing/template-aware field crops);
   - bank-specific templates/layout extraction (per inventory OCR-04);
   - local vision models (Ollama local models; none cloud-tagged);
   - local model training/fine-tuning experiments (allowed for evaluation; no deployment without owner approval; keeps split discipline);
   - hybrid cascades (fast path → checks → bounded second pass → review);
   - paid online AI services (only after governance gate; see 5.3).
3. **External/provider governance gate (required before any transfer or paid usage):** per provider record — provider/product & version, data retention, use of data for training, sub-processing/sharing, redaction applied (what is sent: synthetic redaction? full receipt? crops?), data residency, per-receipt cost and budget cap, DPA/terms link, approval (owner) and scope. **No private receipt leaves the machine and no paid call is made until this record is approved.** Transfers must use redacted/minimal payloads per approved policy and be logged (provider, time, digest, approval id). The benchmark table lists the gate column; unapproved providers are `excluded`.
4. **Comparison order (owner OQ-6):** accuracy → coverage → speed → cost → reliability → privacy. **Selection by measured results**, recorded with run manifest (versions, hashes, config, date, hardware).
5. **Metrics:** per-field exact accuracy, non-abstained precision, abstention, coverage, receipt-level correctness, incorrect high-confidence results, false-accept, errors by bank/form/quality, manual-review rate, p50/p95 (with n), throughput, peak RAM/VRAM/CPU, cold vs warm, concurrency burst, failure cases, cost per receipt.
6. **Runs:** tune split for iteration; one frozen run on test split per candidate; final report to owner; owner selects engine/config and approves thresholds (OQ-4/OQ-5).

---

## 6. Acceptance targets derived from product requirements (OQ-4)

### 6.1 Documented targets (with citations; status per product docs)
| Metric | Documented requirement | Source | Status / OCR-workstream derivation |
|---|---|---|---|
| Critical financial correctness | “zero critical errors”; “Any critical financial error blocks release” | OWNER-DECISIONS C-11 (Ch 17 proposed targets); S25 §5.6 | **Hard gate** — reactivated for OCR workstream (any wrong critical field leading to auto-approval is a critical error → blocks release/activation). |
| Auto-approval/coverage rate | “≥80% auto-post” | OWNER-DECISIONS C-11 (Ch 17 proposed targets); S25 §5.5 historical list | Documented but **deferred/unverified** under S25 waiver; proposed to reactivate as OCR coverage target (§6.2 proposal P-3) pending owner confirmation. |
| Throughput / volume | 5,000 receipts/day; 1,000 groups; historical baseline 100+ groups / 500+ daily | C-11; S25 §5.5 | Documented, deferred/unverified; OCR service must be **designed and measured** against 5,000 receipts/day and the 100+/500+ baseline; acceptance only when owner reactivates (D14 deferred). |
| Concurrency | ≥20 parallel; peak 20 parallel; pre-close burst | C-11; S25 §5.5 | Documented, deferred/unverified; benchmark includes ≥20 concurrent jobs and an 18:00-cutoff burst simulation. |
| Latency | “p95 targets of 10 s / 60 s” (S25 §5.5); “<10 s/<60 s” (C-11) | S25 §5.5; C-11 | Documented, deferred/unverified; **mapping ambiguous** → proposed mapping P-2 below. |
| 18:00 Tehran cutoff | keep current fixed 18:00 Asia/Tehran cutoff; no guessing times/holidays | C-03; AGENTS; S09 §8 | Unchanged; OCR must never invent bank time; timing cases route to existing rules. |
| Retention | B-15: preserve originals/append-only; normal staff cannot permanently delete; retention/export/external AI need owner approval. OI-24 retention deferred. **OQ-7 now sets 30-day retention for processed images/annotations/reports in DB.** | decision-list B-15; OWNER-DECISIONS OI-24; OQ-7 | New within OCR service scope; conflict with evidence/audit retention flagged (§8.4). |
| Final field acceptance sample | “≥3,000 unique payments” (owner OQ-1); S11 “several thousand permissioned samples” | OQ-1; S11 §5.3 | Retained; exploration corpus not proof. |
| External AI / training | B-15/OI-24: no external AI/training without permission; superseded inside OCR evaluation by OQ-6 (governance gate) | decision-list B-15; OQ-6 | Gate record + owner approval before any transfer/paid usage. |
| S11 evaluation integrity | split by payment; no leakage; exact tracking string; false acceptance; p95 with denominator; low-quality strata separate; synthetic ≠ field performance; double review + tie-break | S11 §3/§5 | Binding for benchmark & final evaluation. |

### 6.2 Metrics unspecified in product documents — **proposals for separate owner approval (not binding)**
| ID | Proposed value (starting point only) | Rationale |
|---|---|---|
| P-1 | Critical-field exact accuracy ≥ 99.5 % with 95 % CI lower bound ≥ 99.0 % on the final ≥3,000-unique-payment test set; **0** false auto-approvals of a wrong critical field | S11 requires exactness and counts false accepts; no numeric % documented. |
| P-2 | Latency mapping: fast-path read p95 ≤ 10 s per slip; end-to-end p95 (queue + read + ≤1 second pass) ≤ 60 s on target hardware | Resolves C-11/S25 “10 s/60 s” ambiguity. |
| P-3 | Usable coverage (all critical fields correct, no conflict) ≥ 80 % on clear digital receipts; auto-approval rate ≥ 80 % only above manager threshold and with zero blockers | Reactivates documented “≥80 % auto-post” with safety qualifiers. |
| P-4 | Cold-start: first receipt after service/model restart ≤ 60 s on target hardware; warm fast path as P-2 | Not documented. |
| P-5 | Resource bounds: peak RSS ≤ 1 GB per worker; VRAM within available 4 GB GPU; child tool memory caps as existing (128 MiB magick) | Not documented numerically. |
| P-6 | Cost: local compute only by default; any paid provider requires approved per-receipt budget cap (OQ-6) | Not documented. |
| P-7 | Queue limits: bounded queue (e.g., 500 jobs), max 1 job per attachment in flight, second-pass budget 1 attempt | Not documented. |
| P-8 | Calibration tolerance: expected calibration error ≤ 5 % per confidence bin with n ≥ 50 (reported; not a safety gate by itself) | Not documented. |

---

## 7. Confidence, thresholds and automatic payment approval (OQ-5; D13 replan)

### 7.1 Distinction: calibrated confidence vs measured accuracy
- **Calibrated confidence** = a probability-like score attached to a field value, produced/calibrated on the tune split (reliability diagram, ECE/Brier; method and calibration version recorded per engine/config). It estimates the chance the value is correct for that engine/config/stratum — it is **not** a measured rate and not a bank confirmation.
- **Measured accuracy** = exact-match rate on an independent labeled test split per stratum. Only measured accuracy may be quoted as accuracy; confidence may be quoted only after calibration evidence (with ECE) exists.
- Confidence is **per field** and per method; multi-evidence aggregation never converts conflicting evidence into higher confidence (conflict → hard blocker).

### 7.2 Manager configuration (no fixed default)
- Threshold(s) are manager-configurable (existing `ManagerPolicies`/policy versioning mechanism, Owner-approved configuration; percentage; 80 % is only an example). **No implicit default:** auto-approval requires an explicitly saved, versioned, audited policy; absent/disabled policy → manual review only.
- The policy records: threshold value(s), scope (which banks/forms/families), policy version, author, effective time. Changes apply only to new readings (in-flight jobs keep the policy version they started with); every decision records the policy version used.

### 7.3 Equality at threshold
- Proposed rule (fail-closed): auto-approval requires `confidence > threshold` (strictly greater). A confidence **equal** to the threshold routes to manual review. (If the owner prefers inclusive `>=`, it must be an explicit owner decision; default in this plan is strict.)

### 7.4 Aggregation across critical fields
- Critical fields for a slip: amount (IRR) + unit, approved tracking identifier (or approved substitute), bank/method/form/version/template, bank date/time (when required by timing rules), status, depositor presence (not value automation). Fee is recorded but not a critical approval field.
- **Receipt critical confidence = minimum of the calibrated confidences of the critical fields** (weakest-link, conservative). Any field below threshold → the slip confidence is below threshold. No averaging/multiplication.
- Per-field threshold may be configured; the effective decision uses the minimum.

### 7.5 Hard review blockers (regardless of confidence)
Unreadable mandatory field; any `conflict`/`uncertain` state; duplicate payment (existing `duplicate_payment`); unsupported/invalid receipt or unlisted bank/form/template; unmapped form without explicit per-slip substitute approval; missing depositor (human confirmation required — AC14); failed financial validations (positive amount, capacity, timing/18:00 cutoff hold, eligibility, release flags, quarantine, evidence changed); rule/policy missing; OCR service unavailable/timeout; ambiguous multi-receipt segmentation; association ambiguity where required; anything not explicitly passing every existing `CheckPaymentMatch` rule.

### 7.6 Automatic payment approval path (D13)
- Trigger: OCR reading (all slips) + association + all mandatory validations (S17 `CheckPaymentMatch`, S10 guards, timing/cutoff, duplicates, release state) pass and slip critical confidence > threshold under a saved policy.
- Action: the system performs the same state transition as the operator-approved `recheck` path in `ReviewQueue`/`PaymentMatching` (`ClaimMatch`/payment claim) — **only** the approval decision; posting stays under the existing posting path/rules (mock Kimia now; no real Kimia). Existing independent Telegram approval for sensitive panel actions remains for human actions; the automatic path is a distinct audited system actor authorized by the owner policy, recorded with actor `system:auto-approval`, policy version, reading version, evidence and reasons. Idempotent; concurrency-safe; read-back and reconciliation rules unchanged.
- Bank collection status remains independently `unknown`/unverified: OCR confidence is never proof of collection; summaries keep the existing allowlist and must not describe pending settlement as bank-confirmed (S09 §8).
- Activation: feature flag/config **off by default**; D13 leaves `deferred` only when this revision is approved and its own G0–G7 gates + benchmark evidence pass; no live activation/postings in development verification (mock/synthetic only).

---

## 8. Retention lifecycle (OQ-7) and conflict reconciliation

### 8.1 Scope and lifecycle
- **Applies to (OCR service DB):** processed images (rasters, crops, enhanced variants), annotations/evidence overlays, benchmark/evaluation reports.
- **Retention start:** `retention_start` = time the artifact/record reaches a terminal state (reading succeeded/failed permanently or report generated); stored explicitly. **Expiry:** `expires_at = retention_start + 30 days`.
- **Cleanup:** scheduled idempotent job (daily; batches; per-row checks); deletes by `expires_at <= now` from `ocr.Artifacts/Annotations/Reports/Readings/Jobs`; writes `ocr.CleanupRuns` ledger (counts, cutoff, run id, failures, retries). VACUUM/space reclamation documented.
- **Backups:** database backups must not extend retention beyond 30 days for these tables — backup rotation ≤ 30 days or restore-and-purge procedure documented; recorded in runbook.
- **Auditability:** deletion ledger is retained (audit); readings consumed by GoldSettle remain in GoldSettle audit; cleanup actions are audited.
- **Access control:** only the service role (and migration/cleanup identity) accesses `ocr` schema; panel users see results only via GoldSettle auth; no direct export.
- **Sizing (formula):** bytes/day ≈ receipts × (processed raster + crops + annotations); 30-day store ≈ daily × 30; worked example with hypothetical numbers (e.g., 500/day × 1.5 MB ≈ 22.5 GB; 5,000/day × 1.5 MB ≈ 225 GB — capacity decision for owner).

### 8.2 Conflict with existing records (must be flagged, not silently resolved)
- **S07/S09/S17:** originals are immutable evidence; accepted readings/claims become payment evidence linked to financial records and audit. Deleting them at 30 days would conflict with B-15 (“preserve originals/append-only; normal staff cannot permanently delete”) and financial/audit retention.
- **Resolution in this plan:** 30-day retention applies **only to OCR-service derived artifacts** (`ocr` schema: processed images, annotations, reports, transient readings). GoldSettle-side originals, consumed reading evidence, payment claims/postings/audit are **not** deleted by OCR cleanup and follow the existing (deferred OI-24) retention rules.
- **Flagged for owner (OQ-7a):** confirm (a) that 30-day deletion is limited to OCR-service derived artifacts, and (b) the retention of GoldSettle-side consumed readings/evidence (existing B-15 defaults: kept). If the owner intends 30-day deletion of originals/evidence too, that conflicts with existing evidence and audit rules and requires an explicit owner decision plus legal/audit review before any code changes.

---

## 9. Security & privacy (updated)
- Local processing default; external/AI providers only after approved governance gate (§5.3); cloud-tagged models rejected; outbound calls audited with digests.
- Input validation as Rev 1 (sniffed MIME, byte/pixel/page caps, no link fetch, no QR execution, decompression guards).
- Originals immutable; service holds processed artifacts only; 30-day lifecycle; least-privilege DB roles; service credential hashed; per-caller scope.
- Logs/audit without raw values; deletion ledger; PII-free metrics.
- Access control via existing GoldSettle roles/64-char keys; no new user auth.
- Private corpus/labels/splits/reports stay out of git; only aggregated counts and approved thresholds in docs.

---

## 10. Task cards (OCR-01…OCR-17; all Sonnet 5.6 Medium; gates G0–G7; three-phase verification)

**Prep cards (may start now in parallel; do not touch product code/tracker/chain):**

| ID | Scope | Deps | Est. | Acceptance / verification / evidence |
|---|---|---|---|---|
| **OCR-01** (prep) | Private corpus registry + annotation/adjudication tooling (local, gitignored store): SHA/dedupe groups (exact+dHash verified), chat-link map (timestamp/caption/provenance/confidence), double-label JSONL + adjudication, bank×form×quality strata fields; guard test no private paths tracked. | — | 1 d | Synthetic unit tests; aggregate counts reproduce §1; `git ls-files` clean; G5 graphify; G6 privacy; evidence = test output + aggregate counts. |
| **OCR-02** (prep) | S11 evaluator v2 (additive to `scripts/receipt_eval.py`): per-field exact accuracy, non-abstained precision, coverage, receipt-level correctness, confidence bins/ECE, manual-review rate, p50/p95 with denominators, strata bank×form×quality, duplication-group leakage; existing contract/BLOCKED rule preserved. | — | 1 d | `python -m unittest tests.test_receipt_eval` (existing 9 + new); synthetic CLI smoke; G5. |
| **OCR-03** (prep) | Windows OCR toolchain preflight: install/verify Tesseract `fas+eng` traineddata (version+SHA-256), ImageMagick, Poppler, zbar/ZXing; run `GOLDSETTLE_TEST_RECEIPT_TOOLS=1` S09 real-tool test; document versions/paths only. | — | 1 d | Version/hash output; test result; G5 docs/script; G6 no secrets. |
| **OCR-04** (prep) | Complete **bank × form × version inventory** from the corpus + per-family tracking-number rules proposal (`TrackingRule` records for Owner approval; SMS family included; foreign-currency excluded); template registry proposal; coverage gaps listed. | OCR-01 | 1 d | Inventory doc with counts (no private values); schema-valid rule fixtures; G0 owner approval of registry; G5. |

**Phase 1 (strictly after E07 acceptance; every card depends on E07):**

| ID | Scope | Deps | Est. | Acceptance / verification / evidence |
|---|---|---|---|---|
| **OCR-05** | Service contract v2: versioned OpenAPI/JSON schema, auth, idempotency headers, error/failure classes, synthetic contract fixtures; doc for engine client. | E07, OCR-03, OCR-04 | 1.5 d | L2 contract tests; schema validation; G5. |
| **OCR-06** | Independently deployable OCR service skeleton: own .NET project/exe, `/health/live|ready`, `/metrics`, service-key auth (hash-only), config (tool/model paths, limits, feature flag), service DB schema `ocr` with idempotent migration; GoldSettle client adapter + config flag (off by default). | OCR-05 | 2 d | L2 auth/health/limits tests; service starts/stops independently; GoldSettle unchanged when service down; G1/G4/G5. |
| **OCR-07** | Durable job store + async worker: state machine, lease/heartbeat, retries (transient/permanent), idempotency, restart recovery, bounded queue/backpressure, timeout/cancel/kill. | OCR-06 | 2 d | L2 job tests (fake clock, crash/restart, duplicate enqueue, backpressure, cancel); G5. |
| **OCR-08** | Multi-receipt auto segmentation: detect regions, parent provenance, per-slip identity, per-slip validation routing, duplicate prevention across slips, ambiguous→review. | OCR-05 | 1.5 d | L2 synthetic multi-slip fixtures (2 slips, overlapping, ambiguous); S09 existing tests green; G5. |
| **OCR-09** | Preprocessing + template classification + tracking-rule integration (approved registry only; SMS family; exclude foreign-currency) including rotation/perspective/contrast/colored-ink/upscale and per-field crops. | OCR-05, OCR-04, OCR-03 | 2 d | L2 synthetic image fixtures; tune-split delta report; S09 tests green; G5. |
| **OCR-10** | Field parsing/validation: bank-specific labels, money/unit, words-vs-digits, IDs with leading zeros, date/time, obscured/conflict fail-closed states, hard-blocker flags; S09 contract preserved. | OCR-05, OCR-09 | 2 d | L2 unit tests incl. all S09 cases with synthetic inputs; full suite; G5. |
| **OCR-11** | Confidence calibration + threshold policy engine: calibration pipeline/versions (ECE/Brier), field confidence, critical-field aggregation (min), equality rule (strict >), policy storage (manager-configured; no default), versioned/audited; below threshold → review; above → eligible flag only. | OCR-10, OCR-02 | 1.5 d | L2 policy tests (no default, equality, aggregation, change mid-flight); calibration report on tune split; G5. |
| **OCR-12** | Automatic payment approval integration (D13 core) in GoldSettle engine: system actor path invoking existing matching/validation/claim/idempotency/read-back/reconciliation rules; hard blockers; audit with policy/reading versions; feature flag off; no collection-proof claim; mock only. | OCR-06, OCR-11 | 2 d | L2 tests: eligible auto-approve on mock flow; each hard blocker prevents; idempotent; concurrent; audit; flag off = manual only; G4/G5. |
| **OCR-13** | Automatic approval safety + L3-real E2E: synthetic/mock financial flows only; hard-blocker matrix; equality-at-threshold; threshold change; duplicate; pending PAYA/SATNA semantics preserved; no proof of collection; reconciliation/read-back; panel/API behavior; no real posting. | OCR-12 | 2 d | L3-real browser→API→PostgreSQL E2E (synthetic fixtures); full suite; G4/G5/G6. |
| **OCR-14** | 30-day retention lifecycle in service DB: `retention_start/expires_at`, cleanup job, deletion ledger, backup/rotation note, access control, sizing formula; conflict guard (never delete GoldSettle originals/records); fake-clock deletion tests. | OCR-07 | 1.5 d | L2 tests with fake clock (before/at/after expiry; idempotent reruns; backup note); deletion audit; G5. |
| **OCR-15** | Observability + resilience: metrics/logs (PII-free), health readiness (tool/model/store), failure isolation, dependency outage, restart, cold/warm, concurrency/backpressure measurement harness. | OCR-06, OCR-07 | 1.5 d | L2 resilience tests; metrics assertions; benchmark run of concurrency burst; G5. |
| **OCR-16** | Benchmark harness + actual candidate evaluation (accuracy-first; identical locked data; leakage checks; resource/latency/cost): local OCR, templates, local vision models, training/fine-tuning experiments (evaluation only), hybrid cascades; external/paid providers only after approved governance gate (otherwise `excluded`). | OCR-01, OCR-02, OCR-03, E07 | 2 d | Reproducible manifest; aggregate report (no private values); owner selection gate G0; G5. |
| **OCR-17** | Integrated E2E acceptance & 3,000-payment evaluation readiness: service↔engine↔review/auto-approval integration E2E; benchmark report; collection gap report; activation checklist for D13; final target measurements against §6. | OCR-08…OCR-16 | 1.5 d | L3-real E2E; full regression; report; owner gate G0 for D13 activation; G5. |

**Estimates:** prep ≈ 4 days; Phase 1 serial sum ≈ 23 days; **critical path after E07 ≈ 12.5–13 days** (OCR-05 → OCR-09 → OCR-10 → OCR-11 → OCR-12 → OCR-13 → OCR-17), with parallel lanes (OCR-06/07/14/15 and OCR-08, OCR-16) giving elapsed ≈ 2.5–3 weeks for one developer/agent lane. All durations are estimates pending owner confirmation.

---

## 11. Proposed tracker amendment (pending approval; exact JSON in `docs/review/2026-12-30-ocr-rev2-tracker-amendment.json`)

- **New revision:** 4.8 (base 4.7, 99 tasks). **Applies only after owner approval.**
- **Insert in `order` after `E07`:** `OCR-01, OCR-02, OCR-03, OCR-04, OCR-05, OCR-06, OCR-07, OCR-08, OCR-09, OCR-10, OCR-11, OCR-12, OCR-13, OCR-14, OCR-15, OCR-16, OCR-17` (existing chain V06→…→E07 untouched; `E07` remains next eligible target after C11G…).
- **New tasks:** 17; `OCR-01..04` prep `ready` with `preparatory: true` (allowed in parallel; do not displace chain selection because they follow E07 in `order`); `OCR-05..17` `blocked-prereq` with `E07` in `dependsOn` plus their dependencies above.
- **D13 change:** status `deferred` → `blocked-prereq`; `dependsOn` = existing `["D05A2","D02B2"]` + `["OCR-12","OCR-13","OCR-14","OCR-17"]`; `ownerGate` updated (OQ-5 approved 2026-12-30: automatic payment approval permitted above manager-configured calibrated confidence threshold after all mandatory validations; hard blockers; mock-only verification; D13 gates + owner activation required; no live activation).
- **Counts after apply (relative to rev 4.7 as of 2026-12-30):** 116 tasks = done 45, ready 17 (13 existing + OCR-01..04), blocked-prereq 33 (19 + 13 OCR + D13), blocked-external 1, deferred 20. Next eligible unchanged (`C11G` per current tracker; recomputed at apply time).
- **Revision approval:** proposed `revision 4.8`, `approved: false` until owner approval quote recorded; `requiredFor` = OCR-01…OCR-17 + D13 change.

---

## 12. Remaining owner approvals needed after OQ-1…OQ-9

1. **OQ-4 proposals:** approve/change P-1…P-8 (§6.2) — notably accuracy %, latency mapping, coverage, cold-start and resource bounds.
2. **OQ-7a:** confirm 30-day retention is limited to OCR-service derived artifacts (originals/evidence/audit keep existing B-15 rules), or direct otherwise.
3. **OQ-2 follow-up:** approve the OCR-04 bank × form × version inventory and each family’s tracking-number rules (`TrackingRule` registry) when delivered.
4. **OQ-6 follow-up:** approve/reject any named external provider (with terms) before any transfer/paid usage.
5. **OQ-5 follow-up:** confirm the proposed strict `>` equality rule and min-aggregation; confirm manager role authority for thresholds and policy-change approval workflow.
6. **Plan approval (revision 4.8)** and permission to apply the tracker amendment.

---

## 13. Risks / fallback / unsupported (updated)

| Risk | Mitigation |
|---|---|
| OCR service unavailable / toolchain missing | fail-closed `unavailable`; GoldSettle continues; reader disabled flag; OCR-03 preflight. |
| Auto-approval false accept (hallucinated digit) | calibrated confidence + strict threshold + min aggregation + hard blockers + zero-false-accept gate; synthetic/mock tests; feature flag off; rollback to manual-only. |
| Misconfigured threshold (too low) | no default; explicit versioned policy; manager authority + audit; recomputation with historical readings not auto-applied. |
| External provider leaks/drifts terms | governance gate; default local; cloud-tagged models blocked; per-call audit. |
| 30-day cleanup deletes evidence | scope limited to `ocr` schema; conflict guard; deletion ledger; owner confirmation OQ-7a. |
| Corpus bias (batch import) / gaps | 3,000 collection plan; strata; gap report; no operational claim. |
| Multi-receipt mis-segmentation | ambiguous → review; parent provenance; per-slip validation. |
| D02B2 dependency not done | D13 remains blocked-prereq until D02B2 done (planner chain continues after E07). |

**Explicitly excluded/unsupported:** foreign-currency remittances (OQ-8), real Kimia settlement verification (P01 blocked), live financial posting during development, cloud AI without gate, QR execution, documents that are not payment receipts (cheques/letters/IDs/banknotes), PDFs > 8 pages.
