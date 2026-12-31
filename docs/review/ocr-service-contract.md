# GoldSettle OCR Receipt Reading Service — Generic Contract v1 (OCR-05A, frozen)

- **Task:** `OCR-05A` — OCR service contract freeze: bank-agnostic generic contract + project skeleton (split part 1/2 of OCR-05).
- **Revision / owner gate:** tracker revision 4.9, APPROVED 2026-12-31 (owner approval 15:22 Tehran, `OWNER-DECISIONS.md` §AB; `revisionApproval` approved; `OCR-05A` in `requiredFor`). Dependencies `E07` and `OCR-03` are done. Model/effort: `claude-sonnet-5-6`, high.
- **Scope:** freeze a generic, bank-agnostic versioned OpenAPI, `ReceiptReadingV2` JSON Schema, synthetic examples, auth/idempotency/error contract, and a disjoint-folder .NET 10 project skeleton. **No** bank-specific labels/templates/tracking rules, real provider connection, business OCR, auto-approval logic, thresholds, database access, secrets or private data. `OCR-05B` (after `OCR-04`) owns bank-specific inventory/rules acceptance and owner G0 approval.
- **Authoritative inputs:** `docs/review/2026-12-30-ocr-receipt-reading-service-plan.md` (rev 3, §3/§7/§8/§9), `docs/review/2026-12-30-parallel-development-plan.md`, `docs/review/2026-12-31-rev4.9-kimia-mock-auth-plan.md`, `OWNER-DECISIONS.md` §AB/§X/§AA/§Y, and tracker rev 4.9. No private corpus, labels, chat text, receipts, vendor documents or secrets were read or committed for this contract.

## 1. Frozen contract files

| File | Purpose |
|---|---|
| `ocr-service/contracts/openapi.v1.json` | OpenAPI 3.1.0 JSON for the versioned `/v1` API, bearer security scheme, idempotency parameter, error responses (RFC 9457 `application/problem+json`) and generic component schemas. External `$ref` to the standalone reading schema. |
| `ocr-service/contracts/receipt-reading-v2.schema.json` | JSON Schema draft 2020-12 for `ReceiptReadingV2` (`schemaVersion` 2, `apiVersion` v1). Fail-closed field states, evidence, segmentation, confidence aggregation and version metadata; no registry content or bank rules. |
| `ocr-service/contracts/examples/*.json` | Synthetic examples for create-job request/accepted/duplicate, job state, reading versions, version list and Problem errors. All use synthetic values and digests only. |

## 2. Versioning contract

- **HTTP API version:** every service operation is under `/v1` (`apiVersion: "v1"` in `ReceiptReadingV2` and reading summaries). `openapi.v1.json` describes contract version `1.0.0`.
- **Reading schema version:** `schemaVersion` is the constant `2` for `ReceiptReadingV2`. Consumers pin minimum supported `apiVersion`, `schemaVersion` and `readerVersion`; unsupported values fail closed to manual review rather than being coerced.
- **Recorded versions:** every reading records `readerVersion`, `apiVersion`, `configVersion`, `engineVersions` (raster, ocr, vision, qr; nullable when not used), per-slip `template.version` and optional `policyVersion` when a confidence policy snapshot applies. Template registry content and default thresholds are deliberately absent from this generic contract.
- **Change policy:** within a major version (`v1` / schema 2), only additive changes are allowed: new optional fields or new enum members require a contract amendment and deprecation window before removal. Renaming, removing, retyping or narrowing an existing field is a breaking change and requires a new major (`/v2` or `schemaVersion` 3). Consumers must ignore unknown additive fields. Downstream cards must not edit frozen contract files without an explicit contract amendment.
- **Deprecation window:** a deprecated field/endpoint remains documented and served for at least one approved release window before removal; the OpenAPI description records the deprecation and replacement. No deprecation is active at freeze.
- **Path/query identifiers:** `jobId` matches `^job:[A-Za-z0-9][A-Za-z0-9._-]*$`; `readingId` matches `^rr:<token>:v<readingVersion>$`; digests match `^sha256:[0-9a-f]{64}$`; identifiers are strings that retain leading zeros.

## 3. Authentication and authorization contract

- **Service-to-service only:** callers use `Authorization: Bearer <64-hex>` following the existing GoldSettle access-key convention. The raw 64-character lowercase hexadecimal key is returned once on issue and is never logged, audited, listed or committed; only its SHA-256 hash is persisted. The frozen OpenAPI security scheme is `serviceBearer` (`type: http`, `scheme: bearer`, `bearerFormat: 64-hex`).
- **Scope:** the credential is scoped to `goldsettle-engine`. Missing or invalid credential returns **401** (`unauthorized`); a valid credential with a wrong scope returns **403** (`forbidden`). Optional deployment mTLS may add transport protection without changing this credential contract.
- **Panel isolation:** panel users never call the OCR service directly; all panel access remains behind GoldSettle authentication/authorization. No username/password, session, Owner recovery or WebAuthn/Passkey scope is introduced by this contract.
- **Health probes:** `/health/live` and `/health/ready` are unauthenticated and return no sensitive data (204 when healthy; readiness returns 503 `not-ready` when the store is unreachable or a required tool/model is missing). `/metrics` requires the service credential and returns only PII-free Prometheus-style counters/histograms.
- **Failures never leak values:** no raw receipt text, customer data, credentials or full keys may appear in logs, audit, metrics, error bodies or responses.

## 4. API surface (frozen)

| Operation | Path | Success | Principal error statuses |
|---|---|---|---|
| Create job (idempotent) | `POST /v1/jobs` | **202** new queued job; **200** duplicate existing job | 400, 401, 403, 409, 413, 429, 500, 503 |
| Get job state | `GET /v1/jobs/{jobId}` | **200** `Job` (incl. server-resolved `readerVersion`) | 400, 401, 403, 404, 500, 503 |
| Get immutable reading | `GET /v1/readings/{readingId}` | **200** `ReceiptReadingV2` | 400, 401, 403, 404, 500, 503 |
| List reading versions | `GET /v1/readings?attachmentId=&originalDigest=` | **200** `ReadingListResponse` | 400, 401, 403, 500, 503 |
| Liveness | `GET /health/live` | **204** | 500 |
| Readiness | `GET /health/ready` | **204** | 500, 503 `not-ready` |
| Metrics | `GET /metrics` | **200** `text/plain` Prometheus exposition | 401, 403, 500, 503 |

- `POST /v1/jobs` accepts `{attachmentId, originalDigest, sourceRevision, mime, byteLength, associationId?, configVersion, callbackUrl?, idempotencyKey?}`. `mime` is limited to `image/jpeg`, `image/png`, `image/webp`, `application/pdf`; declared MIME must equal sniffed bytes and unsupported input is an outcome, never a fabricated reading. `callbackUrl` is reserved and **MUST be null** in contract v1; any non-null value is rejected with **400** `validation-failed` (external callbacks/transfers require separate owner approval). `readerVersion` is **not** a client field and is not accepted in `CreateJobRequest`; it is server-resolved at first acceptance and exposed on `GET /v1/jobs/{jobId}` (`Job.readerVersion`), `ReceiptReadingV2` and `ReadingSummary` (not in `CreateJobResponse`).
- **No public `DELETE` route:** `DELETE /v1/readings/{readingId}` is intentionally not exposed. Retention cleanup of derived OCR artifacts (30-day derived-only scope, OCR-14) is an internal job with its own ledger; it must never delete GoldSettle originals, consumed reading evidence, financial records or audit history.

## 5. Idempotency contract

- **Key inputs:** provide `Idempotency-Key` header or request-body `idempotencyKey` (1..200 characters). If both are present they must be equal; neither or mismatch returns **400** `validation-failed`.
- **Canonical request fingerprint:** the server computes the idempotency fingerprint from the **complete canonical request excluding `idempotencyKey`**: `attachmentId`, `originalDigest`, `sourceRevision`, `mime`, `byteLength`, `associationId` (omitted/null canonicalizes to null), `configVersion`, `callbackUrl` (must be null), **plus the server-resolved `readerVersion` resolved at first acceptance**. `readerVersion` is read-only/server-resolved, never accepted from the client, and is stored with the saved canonical request.
- **New work:** a new key with a valid request returns **202** with `{jobId, state, idempotencyKey}` and a `Location: /v1/jobs/{jobId}` header, persisting the canonical fingerprint and server-resolved `readerVersion`.
- **Duplicate work — 200:** repeating the same key with the same canonical request fingerprint (identical `attachmentId`, `originalDigest`, `sourceRevision`, `mime`, `byteLength`, `associationId`, `configVersion`, `callbackUrl: null`) returns **200** with the existing job and creates no duplicate job or duplicate reading. If the server's active `readerVersion` has changed since first acceptance, the existing key still maps to the **saved canonical readerVersion**; retry does not recompute/re-evaluate the reader version, does not return 409 for that server-side change and does not increment `readingVersion`.
- **Conflict — 409:** reusing the same key with any different client canonical request field (including `attachmentId`, `originalDigest`, `sourceRevision`, `mime`, `byteLength`, `associationId` or `configVersion`) returns **409** `idempotency-conflict`. To target a new `readerVersion`, a changed `configVersion`, changed input metadata or an explicit re-read, use a **new idempotency key**, which creates a new job/reading version. Non-null `callbackUrl` is rejected earlier with **400** `validation-failed`.
- **Idempotency vs reading dimensions:** the reading identity dimensions remain `(attachmentId, originalDigest, sourceRevision, readerVersion, configVersion)`; the idempotency fingerprint additionally binds `mime`, `byteLength`, `associationId` and `callbackUrl` to the complete canonical request. Reading versions increment only on an explicit re-read or changed `configVersion` under a new idempotency key; repeat enqueue returns the existing job. No duplicate processing or duplicate payment evidence is created by retry.
- **Bounded queue:** when the bounded queue is full, `POST /v1/jobs` returns **429** `backpressure`; the job is not silently dropped or accepted and the original remains in manual review. The original input is preserved.
- **Retries:** transient job-level failures may be retried within the bounded retry policy; permanent failures record a `failureClass` without retry. This contract defines the wire behavior; queue/retry implementation belongs to OCR-07A/OCR-07B.

## 6. Error contract and failure classes

- **Problem Details:** non-success API errors use RFC 9457 `application/problem+json` with required `type`, `title`, `status`, `code`; optional `detail`, `instance`, `failureClass`, `traceId` and `errors` (JSON Pointer + code + safe detail). Error bodies never echo raw input or sensitive values.

| `code` | HTTP status | Meaning |
|---|---|---|
| `unauthorized` | 401 | Missing/invalid service credential |
| `forbidden` | 403 | Valid credential without required scope |
| `validation-failed` | 400 | Missing/invalid field, identifier, query or idempotency-key argument |
| `not-found` | 404 | Unknown job or reading |
| `idempotency-conflict` | 409 | Same idempotency key, different canonical request fingerprint |
| `payload-too-large` | 413 | Configured byte/page/pixel limit exceeded |
| `backpressure` | 429 | Bounded queue full; job not accepted and not dropped |
| `service-unavailable` | 503 | Store/tool/model/dependency unavailable; no fabricated result |
| `not-ready` | 503 | Readiness probe failed |
| `internal` | 500 | Unclassified internal error without raw data |

- **500 responses:** all OpenAPI operations declare `500` with `application/problem+json` `Problem` (`code: internal`) for unclassified internal failures; health dependency failures remain 503 `not-ready` (readiness) or `service-unavailable`, and no raw input/receipt/credential data is returned. The OpenAPI `InternalError` response documents this safe behavior.

- **Failure classes (`failureClass`, nullable):** `tool-missing`, `tool-timeout`, `tool-crash`, `decode-failed`, `limits-exceeded`, `model-unavailable`, `model-timeout`, `internal`. A failure class is evidence about the reading attempt, never a financial outcome.
- **Reading outcomes (`outcome`):** `review`, `unavailable`, `unsupported`, `timeout`, `unreadable`, `disabled`. Any non-review outcome is evidence-only and routes to manual review; `unavailable` names the missing tool/component in `unavailable[]` and preserves the original.
- **Observability:** metrics counters/histograms cover queue depth, queue wait, read duration, outcomes, failure classes, second-pass/review rates and unavailable tools; they contain no PII or raw values.

## 7. `ReceiptReadingV2` contract (schemaVersion 2)

- **Identity and provenance:** `readingId`, `jobId`, `attachmentId`, `originalDigest`, `sourceRevision`, `readingVersion`, `readerVersion`, `apiVersion`, `configVersion`, `engineVersions`, `timings` (`queuedMs`, `readMs`, `passes`), `segmentation` (`parentImageId`, `method`, `slips`, `ambiguous`), `pages[]`, `unavailable[]`, `outcome`, `failureClass`, `reviewRequired`, `autoApprovalEligible`, optional `policyVersion`.
- **Multi-receipt provenance:** each slip has its own `slipId`, `parentProvenance`, `region`, `rotation`, `template`, `regionDigest` and fields/evidence. A multi-slip photo is never treated as one payment; ambiguous segmentation sets `ambiguous: true` and routes to review.
- **Fields:** canonical field keys cover amount, amountWords, fee, unit, bank, status, date, time, tracking, reference, transaction, form, request, formKind, depositor, accountOwner, clerk, destination and template. Each field has `state` in `value | unknown | conflict | uncertain`; `value` is a string (identifiers retain leading zeros). For **amount** and **fee**, `state: "value"` requires a normalized integer IRR string matching `^(0|[1-9][0-9]*)$` (ASCII digits only; no separators, sign, words or thresholds/policy) **and** explicit `unit: "IRR"`; toman ×10 and rial ×1; fee is never added to principal. Missing or ambiguous unit must not be `state: "value"` and must withhold the normalized value (null/absent). **Fail-closed:** when `state` is not `value`, `value` must be null or absent; conflict/uncertain/unknown never coerces a value, zero or empty string. No approval positivity threshold or confidence policy is encoded in this schema.
- **Evidence:** per-field evidence records `label`, `raw`, `normalized`, `bounds`, `source` (`printed | handwriting-candidate | qr`), `method`, `confidence`, optional `confidenceBin`/`calibrated` and `version`. Non-printed evidence never fills missing printed fields; QR is opaque data and is never opened/executed.
- **Confidence:** per-slip `aggregation` is the constant `min`; `criticalConfidence` is the minimum calibrated confidence across applicable critical fields (weakest-link, no averaging/multiplication). It is calibrated confidence, not measured accuracy and never proof of bank collection. Threshold comparison is strict `>` with a manager-configured, versioned, audited policy (no default); equality routes to manual review.
- **Approval safety preserved:** `autoApprovalEligible` is an evidence flag only and never approval. OCR supplies evidence only: no authorization, recipient selection, digit fabrication or financial side effects. Automatic payment approval belongs to the GoldSettle engine (D13) under all hard blockers, zero critical errors, zero false auto-approval, strict min-calibrated confidence > manager threshold and the final 3,000 unique payment locked validation requirement; the OCR/D13 feature flag OFF until separate acceptance/activation, mock/synthetic-only verification, derived-only 30-day retention and the fixed 18:00 Asia/Tehran cutoff remain unchanged. Synthetic examples always have `reviewRequired: true` and `autoApprovalEligible: false`.

## 8. Bank-agnostic boundary

- The generic contract contains **no** bank-specific labels, templates, tracking rules, account/payment-method catalogues, default threshold or auto-pass flag. Template `bank`/`form` values are opaque approved-registry keys; examples use clearly synthetic placeholders such as `SYNTHETIC_BANK_A` and `SYNTHETIC_FORM_A` with source `approved-registry`, and a placeholder template must never be treated as an actual bank registration.
- Unmapped/unapproved templates cannot auto-pass; logo-only bank inference is prohibited; a complete reference/transaction identifier substitute requires explicit per-slip human approval. Bank × form × version inventory and `TrackingRule` records are owned by `OCR-04`/`OCR-05B` and require owner G0 approval; they are not assumed or invented here.
- No external/paid provider, real Kimia integration, payment network, credential, live data or private receipt is connected by this contract. P01/KIM/AUTH gates remain separate and blocked; external transfers require separate approval.

## 9. Synthetic examples and workflow

All examples use synthetic identifiers, synthetic digests (`sha256:` + 64 lowercase hex placeholder), and synthetic Persian/ASCII text only; no real receipt, bank, customer, secret or private path appears.

| Example | Validated against | Purpose |
|---|---|---|
| `examples/create-job.request.json` | `POST /v1/jobs` request schema | Synthetic create request with body idempotency key |
| `examples/create-job.response.202.json` | `POST /v1/jobs` 202 schema | New queued job |
| `examples/create-job.response.200.json` | `POST /v1/jobs` 200 schema | Duplicate returns same existing job |
| `examples/get-job.response.json` | `GET /v1/jobs/{jobId}` 200 schema | Durable job state, attempts, timings, server-resolved `readerVersion` |
| `examples/receipt-reading-v2.review.json` | `GET /v1/readings/{readingId}` and standalone schema | Two-slip review reading with conflict/uncertain withheld values, min aggregation, reviewRequired true, autoApprovalEligible false |
| `examples/receipt-reading-v2.unavailable.json` | `GET /v1/readings/{readingId}` and standalone schema | Unavailable/tool-missing fail-closed reading with no pages |
| `examples/list-readings.response.json` | `GET /v1/readings` 200 schema | Version list summary |
| `examples/error.400.validation.json`, `error.401.unauthorized.json`, `error.403.forbidden.json`, `error.409.idempotency-conflict.json`, `error.429.backpressure.json`, `error.503.unavailable.json` | `Problem` schema | Error classes and Problem Details |

The synthetic full contract/schema workflow in `tests/GoldSettle.Ocr.ContractTests` exercises: OpenAPI structure/version/auth/idempotency/error responses (including 500 `internal` Problem responses and callbackUrl-null constraint); validation of every example through its OpenAPI schema and the standalone `ReceiptReadingV2` schema (including normalized integer IRR amount/fee and explicit `IRR` unit); a request → 202/200 duplicate → job (`readerVersion` saved) → reading → version-list join; negative fail-closed schema mutations (conflict/uncertain values withheld, missing/non-integer amount unit, non-null callbackUrl); second-pass engine/version consistency; no bank-specific/threshold/secret keys and no private paths or 64-hex Bearer literals; and contract-document content. It is supplemental synthetic contract/schema evidence only — **not** actual host/API/PostgreSQL/browser E2E (the skeleton has no executable host/API yet). Run via `dotnet test tests/GoldSettle.Ocr.ContractTests --filter "Category=Contract"`; execution evidence is recorded per frozen revision in the handoff.

## 10. Project skeleton and disjoint ownership

- Solution: `ocr-service/GoldSettle.Ocr.sln` (independent of `GoldSettle.sln`; no GoldSettle server/web/DB reference). Projects are SDK-style `net10.0` class libraries with a single boundary marker each; **no business logic, endpoints, engines, provider calls, parsing, thresholds or auto-approval** are implemented by OCR-05A.
- **Folder ownership / downstream cards:** each area has its own folder and its own csproj; downstream cards add code inside their owned folder and the SDK includes files automatically, so **no shared csproj must be edited** (there is no csproj at `ocr-service/` or `ocr-service/src/` root; no project uses cross-folder `<Compile Include>`). `OCR-06B` later owns `ocr-service/src/Storage/**` and `ocr-service/migrations/001_init.sql` in its own folder/project.

| Ownership folder | Project | Downstream owner |
|---|---|---|
| `ocr-service/src/Host/` | `GoldSettle.Ocr.Host.csproj` | OCR-06A (host/health/metrics; converts skeleton within its own folder) |
| `ocr-service/src/Auth/` | `GoldSettle.Ocr.Auth.csproj` | OCR-06A (service-key auth) |
| `ocr-service/src/Jobs/` | `GoldSettle.Ocr.Jobs.csproj` | OCR-07A / OCR-07B |
| `ocr-service/src/Segmentation/` | `GoldSettle.Ocr.Segmentation.csproj` | OCR-08 |
| `ocr-service/src/Extraction/` | `GoldSettle.Ocr.Extraction.csproj` | OCR-09A / OCR-09B |
| `ocr-service/src/Parsing/` | `GoldSettle.Ocr.Parsing.csproj` | OCR-10A / OCR-10B |
| `ocr-service/src/Confidence/` | `GoldSettle.Ocr.Confidence.csproj` | OCR-11 |
| `ocr-service/src/Retention/` | `GoldSettle.Ocr.Retention.csproj` | OCR-14 |
| `ocr-service/src/Observability/` | `GoldSettle.Ocr.Observability.csproj` | OCR-15 |

- Contract tests live in the new `tests/GoldSettle.Ocr.ContractTests/` project (`Category=Contract`, no backend reference); existing `tests/GoldSettle.Tests` and OCR-04 queue/labels are untouched. Build with `dotnet build ocr-service/GoldSettle.Ocr.sln --nologo`.

## 11. Safety, rollback and non-goals

- **No DB/schema/config change:** no PostgreSQL connection, no `ocr` schema/migration, no app `goldsettle_stage_local` write, no port/service start, no credentials; local PostgreSQL policy is explicitly not affected by this contract/skeleton card.
- **No production writes / no real providers:** only synthetic fixtures in the repo; no live data, no external network calls, no Kimia/Ganjineh/Telegram traffic, no paid model calls, no private corpus or labels. `P01`, `D10`, `AUTH-*`, `KIM-*`, `OCR-04` human-label gate and `OCR-05B` owner G0 remain blocked/open as recorded in the tracker; this card does not start them.
- **Rollback:** revert the OCR-05A implementation commit (contracts, skeleton, test project, this doc); no migration, schema, config or external state to undo.