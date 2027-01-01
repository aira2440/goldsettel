# OCR service retention (OCR-14)

30-day lifecycle for **derived OCR artifacts** in the standalone `ocr` schema (owner decision OQ-7, OQ-7a; plan §8).
It never deletes GoldSettle originals, consumed reading evidence, payment/financial records or audit history.

## Scope

| Table (`ocr` schema) | Cleanup eligible | Guard |
|---|---|---|
| `Artifacts` (processed rasters/crops/enhanced images) | `expires_at <= now` | `expires_at` and `retention_start` non-null |
| `Annotations` (evidence/text overlays) | `expires_at <= now` | `expires_at` and `retention_start` non-null |
| `Reports` (benchmark/evaluation reports) | `expires_at <= now` | `expires_at` and `retention_start` non-null |
| `Readings` (transient reading versions) | `expires_at <= now` | `expires_at` and `retention_start` non-null |
| `Jobs` (job rows) | `expires_at <= now` | terminal `state IN ('succeeded','failed')`, retention columns non-null |
| `CleanupRuns` (deletion ledger) | **never deleted** | audit-retained |
| `PolicySnapshots` (policy/rule snapshots) | **never deleted** | audit-retained |

Rows with a null `expires_at` (queued/running jobs, un-stamped derived rows) fail closed and are kept.

## Lifecycle

- `retention_start` = instant the record reaches a terminal state; `expires_at = retention_start + 30 days`
  (`RetentionPolicy.ComputeWindow`; the window is fixed, not configurable). Jobs are stamped by `JobStore`
  terminal transitions; reading/artifact/annotation/report writers stamp with the same helper.
- Cleanup: `RetentionCleanupJob.RunAsync` deletes rows with `expires_at <= now` (boundary inclusive) in bounded
  batches (`FOR UPDATE SKIP LOCKED`, fixed PK order) from the five tables above. Runs are idempotent: a rerun at
  the same clock deletes nothing. Schedule daily runs with `RetentionSchedule.NextDailyRunUtc` (00:00 UTC).
- Ledger: every run appends one `ocr."CleanupRuns"` row (`run_id`, `actor`, `started_at`, `finished_at`,
  `cutoff_at`, per-table `deleted_*`, `failures`, `failure_detail`). The row is written before any deletion —
  if it cannot be written, nothing is deleted. `failure_detail` JSONB records
  `{"retries": n, "errors": [{"table", "batch", "attempts", "error"}]}`; `error` is only the exception type name
  plus optional SQLSTATE (no raw messages or row values). Per-batch retries are bounded by
  `RetentionCleanupOptions.MaxRetriesPerBatch`; a failed batch is recorded and the next table continues.
  The cleanup ledger and policy snapshots are never deleted.

## Backups and rotation

Database backups must not extend the 30-day retention of derived OCR tables. Either keep backup rotation for the
OCR service database at ≤ 30 days, or use a restore-and-purge procedure: restore the backup, run
`RetentionCleanupJob` against the restored database (all expired derived rows are deleted and the run is
recorded in `CleanupRuns`), then return the database to service. Backups/snapshots and restored copies stay
outside Git and under the same access control as the service database.

## Access control

Only the service role (and the migration/cleanup identity) accesses the `ocr` schema; panel users never call the
OCR service or query `ocr` directly and see results only through GoldSettle authentication/authorization. There is
no public delete route (frozen contract §4) and no direct export. The cleanup identity is recorded as
`CleanupRuns.actor`; connection strings and credentials are injected by the caller and never logged or stored.

## Sizing formula

`bytes/day ≈ receipts/day × (processed raster + crops + annotations)`; steady-state 30-day store =
`daily bytes × 30` (`RetentionSizing.EstimateBytesPerDay` / `EstimateRetentionStoreBytes`, decimal bytes).

- 500 receipts/day × 1.5 MB ≈ 750 MB/day → ≈ 22.5 GB for 30 days.
- 5,000 receipts/day × 1.5 MB ≈ 7.5 GB/day → ≈ 225 GB for 30 days.

Capacity decision belongs to the owner.

## Wiring

Connections are injected (`Func<DbConnection>`); the library has no provider/schema dependency. Host hosting and
scheduling of the job are outside OCR-14 ownership and remain a separate scoped change.
