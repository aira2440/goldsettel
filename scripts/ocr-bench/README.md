# OCR benchmark harness (OCR-16A)

Independent benchmark harness, locked split manifest builder and payment-group leakage checks for the
GoldSettle OCR workstream (revision 4.9, card `OCR-16A`). **This card implements the harness and executes
the synthetic dry-run only.** It does not run Tesseract, Ollama, a vision model, a GPU workload, an
external/paid provider, real receipt upload or bank rules. It makes no accuracy, auto-approval or
3,000-payment acceptance claim; synthetic smoke output is not field performance evidence.

## Commands

```bash
# complete synthetic dry-run (aggregate-only report + reproducible locked split check)
node scripts/ocr-bench/run.mjs --dataset synthetic --dry-run

# deterministic locked split manifest (fixed seed, payment-group split, strata bank x form x quality)
node scripts/ocr-bench/run.mjs build-split --dataset synthetic
node scripts/ocr-bench/run.mjs build-split --dataset synthetic --verify-locked

# leakage check
node scripts/ocr-bench/run.mjs check-leakage --dataset synthetic
node scripts/ocr-bench/run.mjs check-leakage --dataset synthetic \
  --split-manifest scripts/ocr-bench/synthetic/leakage-overlap.split.json

# negative CLI check: must exit 2 with LEAK_PAYMENT_GROUP_OVERLAP and no report
node scripts/ocr-bench/run.mjs --dataset synthetic --dry-run \
  --split-manifest scripts/ocr-bench/synthetic/leakage-overlap.split.json

# applicable E2E CLI checks (synthetic dry-run, manifest reproducibility,
# overlap/unlocked/path/self-verify refusals, aggregate attestation, no output on refusal)
node scripts/ocr-bench/check-e2e.mjs
```

Exit codes: `0` PASS; `2` REFUSED/BLOCKED; `1` usage or unexpected error.

Useful flags: `--split test|tune` (default `test`), `--candidate synthetic-dryrun`,
`--split-manifest <file>` (override; a scoring run still requires byte identity with the rebuilt locked
manifest after leakage validation), `--out <dir>` (new output directory outside the repository after
resolving symlinks/junctions, or at a git-ignored path; existing output is refused). `build-split --out`
uses the same unconditional path guard; output equal to the locked manifest path is refused, and
`--verify-locked` verifies before writing (no write on failed verification). Reports default to a unique
`%TEMP%/gs-evidence/<lane>/OCR-16A/<runId>/` path (`GOLDSETTLE_LANE` must be a simple lane identifier;
existing directories are refused) and stdout shows `%TEMP%/...` instead of local absolute user paths.

## Synthetic smoke dataset

Committed fixtures under `scripts/ocr-bench/synthetic/`:

- `dataset.json` — 9 synthetic receipt fixtures (2 payment groups share a duplicate receipt, 8 payment
  groups across 4 bank × form × quality strata), synthetic truth strings, opaque ids, input SHA-256.
- `samples/syn-s0*.png` — tiny generated synthetic PNG patterns (no real receipts/images).
- `predictions.json` — deterministic synthetic smoke predictions/confidence/decisions; **not a model**.
- `candidates.json` — `synthetic-dryrun` (dry-run only, no model/network/GPU) plus one excluded external
  example requiring an approved governance record.
- `locked-split.json` — committed locked split manifest; rebuilt byte-for-byte by `build-split`.
- `leakage-overlap.split.json` — deliberately invalid fixture with one payment group in tune and test.

## Locked split manifest and leakage rules

The split algorithm (`stratified-payment-group-sha256-v1`) assigns **whole payment groups** to tune/test,
stratified by `bank × form × quality`, using the fixed seed from `dataset.json`. Ordering is deterministic
UTF-16 code-unit sort (not locale-dependent). The manifest records:

- dataset id/version/hashes, label digest, input-set digest and truth digest;
- split config (algorithm, seed, group key, strata, ratio), counts, groups and sample assignments;
- per-sample input path/hash/bytes, strata and truth digest (no raw truth in the manifest).

Rebuilding from the dataset and fixed config must be byte-identical to `locked-split.json`; otherwise the
run refuses with `SPLIT_MANIFEST_NOT_REPRODUCIBLE`. Leakage checks refuse when:

- a payment group has samples in both tune and test (`LEAK_PAYMENT_GROUP_OVERLAP`);
- a sample appears in more than one split or is duplicated (`LEAK_SAMPLE_OVERLAP`);
- identical input bytes appear in both splits (`LEAK_INPUT_HASH_OVERLAP`);
- split values are outside `tune`/`test` (`SPLIT_VALUE_INVALID`);
- manifest identity/digests/counts do not match the dataset (`MANIFEST_INTEGRITY`).

The leakage check runs **before** candidate execution and report writing; a refusal writes no report.
After leakage passes, any scoring run (including one using `--split-manifest`) must also be byte-identical
to the rebuilt locked manifest; otherwise it refuses with `SPLIT_MANIFEST_NOT_REPRODUCIBLE` and writes no
report. `check-leakage` and negative overlap checks still use an override to exercise refusal.

## Identical inputs/truth and evaluation

For the selected locked split, the harness reads each input once, verifies its SHA-256 against the locked
manifest and dataset, passes the verified bytes to the candidate adapter, and records separate selected
input-set and truth digests. False-accept/unsupported-auto safety is delegated to the OCR-02 evaluator
(`scripts/receipt_eval.py`, v2): selected split rows are submitted as its held-out (`test`) slice after
locked-manifest leakage validation. The evaluator temp file lives outside the repository and is deleted.

## Run manifest and aggregate-only report

Each run writes the `report.json` + `run-manifest.json` pair **atomically** (both temp files written first,
then renamed; any failure removes both, leaving no partial report) into a new directory:

- **Run manifest:** harness version/LF-normalized text source hashes, Node version, OCR-01/02/03 contract
  hashes (LF-normalized text) and pinned toolchain component versions/hashes, dataset/split hashes,
  candidate id/version/config/config digest, fixture hashes (candidates + predictions), excluded
  candidates, mode flags, date, hardware (CPU/model/count, memory, OS, arch; GPU not probed),
  latency/resource sampling method and aggregate measurements, aggregate-check attestation, plus a stable
  `identityDigest` (includes fixture hashes and excludes volatile date/measured values) and report hash.
- **Report:** aggregate-only status, candidate/dataset/split summary, identical-input/truth verification,
  leakage check results, manifest-reproducibility result, aggregate latency (nearest-rank p50/p95 with
  denominator) and resource sampling (peak RSS/process max RSS/CPU totals), OCR-02 evaluator aggregate
  metrics, truthful privacy attestation and explicit limitations.

An aggregate-only guard rejects reports/manifests containing per-sample keys (`truth`, `prediction`,
`rows`, `samples` arrays) and scans **all** truth fields, prediction field values and per-sample
identifiers/input paths for quoted raw values; the report's privacy attestation records the actual checked
counts. No per-sample predictions, truth values, private paths, keys or secrets are printed or written.

## Real/private dataset and OCR-16B contract

- The real labeled corpus stays locked and private outside the repository (or at a git-ignored path).
  Local dataset paths are refused unless outside the repository or git-ignored; OCR-16A `run` accepts
  only `dataset.synthetic === true`, and any non-synthetic dataset is refused with `REAL_DATASET_LOCKED`.
- Synthetic singleton strata are harmless for this smoke fixture. Real aggregate output remains locked:
  any real aggregate minimum-cell governance/non-disclosure policy must be explicitly specified and
  owner-approved/gated before any real aggregate reporting; this card defines no new owner threshold and
  produces no real-data output.
- No private dataset, label, split manifest, report or receipt is committed. Only the synthetic fixtures
  above are committed.
- OCR-16B (later card) will add actual candidate adapters on top of this contract. It must preserve the
  same locked-split/leakage checks, identical-input/truth verification, aggregate-only output and
  governance gate. External/paid candidates stay `excluded` unless a matching approved governance record
  exists; this card implements no external adapter and makes no transfer/paid call.
- Owner decisions OQ-1..OQ-9 (`OWNER-DECISIONS.md` §X) and 2026-12-30 approvals (§Y, §AA) apply;
  benchmark numeric targets remain evaluation targets only and do not authorize auto-payment or replace
  binding acceptance requirements. The fixed 18:00 Tehran cutoff and real-Kimia P01 block are untouched.