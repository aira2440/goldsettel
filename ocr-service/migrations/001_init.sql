-- OCR receipt reading service schema migration 001 (OCR-06B).
--
-- Idempotent forward migration for the standalone `ocr` schema only.
-- This script never reads or writes the GoldSettle application schema (`goldsettle`) and
-- never touches any other schema. Every statement is either
--   CREATE SCHEMA/TABLE/INDEX ... IF NOT EXISTS   or   COMMENT ON ...
-- so running it twice on the same database is a no-op after the first run.
-- OcrSchemaMigration.ValidateIdempotentOcrDdl enforces this before execution.

CREATE SCHEMA IF NOT EXISTS ocr;

COMMENT ON SCHEMA ocr IS 'GoldSettle OCR receipt reading service schema (owned by the standalone OCR service, never by the GoldSettle application).';

-- Durable OCR jobs (state machine, idempotency, lease/heartbeat, retention window).
CREATE TABLE IF NOT EXISTS ocr."Jobs" (
    job_id           text        NOT NULL,
    idempotency_key  text        NOT NULL,
    attachment_id    bigint      NOT NULL,
    original_digest  text        NOT NULL,
    source_revision  integer     NOT NULL,
    mime             text        NOT NULL,
    byte_length      bigint      NOT NULL,
    association_id   text        NULL,
    config_version   text        NOT NULL,
    reader_version   text        NULL,
    state            text        NOT NULL,
    priority         smallint    NOT NULL DEFAULT 0,
    attempts         integer     NOT NULL DEFAULT 0,
    failure_class    text        NULL,
    lease_owner      text        NULL,
    lease_expires_at timestamptz NULL,
    heartbeat_at     timestamptz NULL,
    created_at       timestamptz NOT NULL DEFAULT now(),
    started_at       timestamptz NULL,
    finished_at      timestamptz NULL,
    retention_start  timestamptz NULL,
    expires_at       timestamptz NULL,
    CONSTRAINT "PK_Jobs" PRIMARY KEY (job_id),
    CONSTRAINT "UX_Jobs_idempotency_key" UNIQUE (idempotency_key),
    CONSTRAINT "CK_Jobs_state" CHECK (state IN ('queued', 'running', 'succeeded', 'failed')),
    CONSTRAINT "CK_Jobs_failure_class" CHECK (failure_class IS NULL OR failure_class IN ('tool-missing', 'tool-timeout', 'tool-crash', 'decode-failed', 'limits-exceeded', 'model-unavailable', 'model-timeout', 'internal')),
    CONSTRAINT "CK_Jobs_values" CHECK (attachment_id > 0 AND source_revision >= 0 AND byte_length >= 0 AND attempts >= 0),
    CONSTRAINT "CK_Jobs_retention_window" CHECK (expires_at IS NULL OR (retention_start IS NOT NULL AND expires_at >= retention_start))
);

CREATE INDEX IF NOT EXISTS "IX_Jobs_queue" ON ocr."Jobs" (state, priority DESC, created_at, job_id);

CREATE INDEX IF NOT EXISTS "IX_Jobs_lease" ON ocr."Jobs" (state, lease_expires_at);

CREATE INDEX IF NOT EXISTS "IX_Jobs_attachment" ON ocr."Jobs" (attachment_id, original_digest, source_revision);

CREATE INDEX IF NOT EXISTS "IX_Jobs_expires_at" ON ocr."Jobs" (expires_at) WHERE expires_at IS NOT NULL;

-- Immutable reading versions (ReceiptReadingV2 JSON + provenance/config/policy versions).
CREATE TABLE IF NOT EXISTS ocr."Readings" (
    reading_id         text        NOT NULL,
    job_id             text        NOT NULL,
    attachment_id      bigint      NOT NULL,
    original_digest    text        NOT NULL,
    source_revision    integer     NOT NULL,
    reading_version    integer     NOT NULL,
    reader_version     text        NOT NULL,
    api_version        text        NOT NULL,
    config_version     text        NOT NULL,
    policy_snapshot_id text        NULL,
    parent_reading_id  text        NULL,
    parent_provenance  text        NULL,
    outcome            text        NOT NULL,
    failure_class      text        NULL,
    reading_json       jsonb       NOT NULL,
    created_at         timestamptz NOT NULL DEFAULT now(),
    retention_start    timestamptz NULL,
    expires_at         timestamptz NULL,
    CONSTRAINT "PK_Readings" PRIMARY KEY (reading_id),
    CONSTRAINT "CK_Readings_outcome" CHECK (outcome IN ('review', 'unavailable', 'unsupported', 'timeout', 'unreadable', 'disabled')),
    CONSTRAINT "CK_Readings_failure_class" CHECK (failure_class IS NULL OR failure_class IN ('tool-missing', 'tool-timeout', 'tool-crash', 'decode-failed', 'limits-exceeded', 'model-unavailable', 'model-timeout', 'internal')),
    CONSTRAINT "CK_Readings_values" CHECK (attachment_id > 0 AND source_revision >= 0 AND reading_version >= 1),
    CONSTRAINT "CK_Readings_retention_window" CHECK (expires_at IS NULL OR (retention_start IS NOT NULL AND expires_at >= retention_start))
);

CREATE INDEX IF NOT EXISTS "IX_Readings_lookup" ON ocr."Readings" (attachment_id, original_digest, reading_version DESC);

CREATE INDEX IF NOT EXISTS "IX_Readings_job" ON ocr."Readings" (job_id);

CREATE INDEX IF NOT EXISTS "IX_Readings_policy_snapshot" ON ocr."Readings" (policy_snapshot_id);

CREATE INDEX IF NOT EXISTS "IX_Readings_expires_at" ON ocr."Readings" (expires_at) WHERE expires_at IS NOT NULL;

-- Processed rasters/crops/enhanced images (derived artifacts only, never GoldSettle originals).
CREATE TABLE IF NOT EXISTS ocr."Artifacts" (
    artifact_id     bigint      GENERATED ALWAYS AS IDENTITY,
    job_id          text        NOT NULL,
    reading_id      text        NULL,
    kind            text        NOT NULL,
    content_hash    text        NOT NULL,
    byte_length     bigint      NOT NULL,
    content         bytea       NOT NULL,
    created_at      timestamptz NOT NULL DEFAULT now(),
    retention_start timestamptz NULL,
    expires_at      timestamptz NULL,
    CONSTRAINT "PK_Artifacts" PRIMARY KEY (artifact_id),
    CONSTRAINT "CK_Artifacts_kind" CHECK (length(kind) > 0),
    CONSTRAINT "CK_Artifacts_byte_length" CHECK (byte_length >= 0 AND byte_length = octet_length(content)),
    CONSTRAINT "CK_Artifacts_retention_window" CHECK (expires_at IS NULL OR (retention_start IS NOT NULL AND expires_at >= retention_start))
);

CREATE INDEX IF NOT EXISTS "IX_Artifacts_job" ON ocr."Artifacts" (job_id);

CREATE INDEX IF NOT EXISTS "IX_Artifacts_reading" ON ocr."Artifacts" (reading_id);

CREATE INDEX IF NOT EXISTS "IX_Artifacts_expires_at" ON ocr."Artifacts" (expires_at) WHERE expires_at IS NOT NULL;

-- OCR evidence/text overlays (no raw values are ever exported to logs).
CREATE TABLE IF NOT EXISTS ocr."Annotations" (
    annotation_id   bigint      GENERATED ALWAYS AS IDENTITY,
    job_id          text        NOT NULL,
    reading_id      text        NULL,
    slip_id         text        NULL,
    kind            text        NOT NULL,
    content_hash    text        NULL,
    payload         jsonb       NOT NULL,
    created_at      timestamptz NOT NULL DEFAULT now(),
    retention_start timestamptz NULL,
    expires_at      timestamptz NULL,
    CONSTRAINT "PK_Annotations" PRIMARY KEY (annotation_id),
    CONSTRAINT "CK_Annotations_kind" CHECK (length(kind) > 0),
    CONSTRAINT "CK_Annotations_retention_window" CHECK (expires_at IS NULL OR (retention_start IS NOT NULL AND expires_at >= retention_start))
);

CREATE INDEX IF NOT EXISTS "IX_Annotations_job" ON ocr."Annotations" (job_id);

CREATE INDEX IF NOT EXISTS "IX_Annotations_reading" ON ocr."Annotations" (reading_id);

CREATE INDEX IF NOT EXISTS "IX_Annotations_expires_at" ON ocr."Annotations" (expires_at) WHERE expires_at IS NOT NULL;

-- Benchmark/evaluation aggregate reports (aggregate-only, no private values).
CREATE TABLE IF NOT EXISTS ocr."Reports" (
    report_id       text        NOT NULL,
    kind            text        NOT NULL,
    content_hash    text        NULL,
    report_json     jsonb       NOT NULL,
    created_at      timestamptz NOT NULL DEFAULT now(),
    retention_start timestamptz NULL,
    expires_at      timestamptz NULL,
    CONSTRAINT "PK_Reports" PRIMARY KEY (report_id),
    CONSTRAINT "CK_Reports_kind" CHECK (length(kind) > 0),
    CONSTRAINT "CK_Reports_retention_window" CHECK (expires_at IS NULL OR (retention_start IS NOT NULL AND expires_at >= retention_start))
);

CREATE INDEX IF NOT EXISTS "IX_Reports_expires_at" ON ocr."Reports" (expires_at) WHERE expires_at IS NOT NULL;

-- Deletion ledger (audit-retained; never deleted by retention cleanup).
CREATE TABLE IF NOT EXISTS ocr."CleanupRuns" (
    run_id              text        NOT NULL,
    actor               text        NOT NULL,
    started_at          timestamptz NOT NULL DEFAULT now(),
    finished_at         timestamptz NULL,
    cutoff_at           timestamptz NOT NULL,
    deleted_jobs        bigint      NOT NULL DEFAULT 0,
    deleted_readings    bigint      NOT NULL DEFAULT 0,
    deleted_artifacts   bigint      NOT NULL DEFAULT 0,
    deleted_annotations bigint      NOT NULL DEFAULT 0,
    deleted_reports     bigint      NOT NULL DEFAULT 0,
    failures            bigint      NOT NULL DEFAULT 0,
    failure_detail      jsonb       NULL,
    CONSTRAINT "PK_CleanupRuns" PRIMARY KEY (run_id),
    CONSTRAINT "CK_CleanupRuns_counts" CHECK (deleted_jobs >= 0 AND deleted_readings >= 0 AND deleted_artifacts >= 0 AND deleted_annotations >= 0 AND deleted_reports >= 0 AND failures >= 0)
);

CREATE INDEX IF NOT EXISTS "IX_CleanupRuns_started_at" ON ocr."CleanupRuns" (started_at DESC);

-- Approved bank x form x version registry and tracking-rule snapshots (audit-retained).
CREATE TABLE IF NOT EXISTS ocr."PolicySnapshots" (
    policy_snapshot_id text        NOT NULL,
    policy_version     text        NOT NULL,
    bank               text        NULL,
    form               text        NULL,
    content_hash       text        NOT NULL,
    snapshot_json      jsonb       NOT NULL,
    created_at         timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT "PK_PolicySnapshots" PRIMARY KEY (policy_snapshot_id),
    CONSTRAINT "CK_PolicySnapshots_version" CHECK (length(policy_version) > 0)
);

CREATE INDEX IF NOT EXISTS "IX_PolicySnapshots_lookup" ON ocr."PolicySnapshots" (bank, form, policy_version);

COMMENT ON TABLE ocr."Jobs" IS 'OCR service durable jobs: state, idempotency key, lease/heartbeat, retention window (30 d after terminal state).';
COMMENT ON TABLE ocr."Readings" IS 'OCR service immutable reading versions (ReceiptReadingV2 JSON) with provenance, config/policy versions and retention window.';
COMMENT ON TABLE ocr."Artifacts" IS 'OCR service derived processed artifacts (raster/crop/enhanced) with content hash and retention window.';
COMMENT ON TABLE ocr."Annotations" IS 'OCR service evidence/text overlays with retention window; raw values are never exported to logs.';
COMMENT ON TABLE ocr."Reports" IS 'OCR service benchmark/evaluation aggregate reports with retention window.';
COMMENT ON TABLE ocr."CleanupRuns" IS 'OCR service retention cleanup ledger; audit-retained and never deleted by cleanup.';
COMMENT ON TABLE ocr."PolicySnapshots" IS 'OCR service approved policy/tracking-rule snapshots; audit-retained.';
