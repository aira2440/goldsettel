import fs from 'node:fs';
import path from 'node:path';
import os from 'node:os';
import { spawnSync } from 'node:child_process';
import {
  BENCH_DIR,
  CliError,
  EVALUATOR_PATH,
  HARNESS_VERSION,
  LIB_DIR,
  REPO_ROOT,
  canonicalHash,
  compareCodeUnits,
  createTempDir,
  listFilesRecursive,
  readJsonFile,
  removeDir,
  safeSha256TextFile,
  sha256Bytes,
  stableStringify,
} from './common.mjs';
import { REQUIRED_FIELDS } from './split.mjs';

export const REPORT_SCHEMA = 'goldsettle-ocr-bench-report-v1';
export const RUN_MANIFEST_SCHEMA = 'goldsettle-ocr-bench-run-manifest-v1';
export const POOL_SCHEMA = 'goldsettle-ocr-bench-synthetic-predictions-v1';
const CANDIDATES_SCHEMA = 'goldsettle-ocr-bench-candidates-v1';
const DECISIONS = new Set(['auto', 'review', 'duplicate', 'reject']);
const ALLOWED_CONFIDENCE_KEYS = new Set(REQUIRED_FIELDS);

export function loadSyntheticAssets(datasetDir) {
  const candidates = readJsonFile(path.join(datasetDir, 'candidates.json'), 'candidates.json');
  const predictions = readJsonFile(path.join(datasetDir, 'predictions.json'), 'predictions.json');
  if (!candidates.value || candidates.value.schema !== CANDIDATES_SCHEMA
      || !Array.isArray(candidates.value.candidates)) {
    throw new CliError('CANDIDATES_INVALID', `candidates.json schema must be ${CANDIDATES_SCHEMA}`);
  }
  if (!predictions.value || predictions.value.schema !== POOL_SCHEMA
      || predictions.value.synthetic !== true || typeof predictions.value.rows !== 'object'
      || Array.isArray(predictions.value.rows) || predictions.value.rows === null) {
    throw new CliError('PREDICTIONS_INVALID', 'synthetic predictions fixture is malformed');
  }
  return {
    candidates: candidates.value,
    candidatesSha256: candidates.sha256,
    predictions: predictions.value,
    predictionsSha256: predictions.sha256,
  };
}

export function resolveCandidate({ assets, dataset, candidateId, dryRun }) {
  const candidates = assets.candidates.candidates;
  const excludedCandidates = candidates
    .filter((candidate) => candidate && candidate.excluded === true)
    .map((candidate) => candidate.id)
    .sort();
  const candidate = candidates.find((entry) => entry && entry.id === candidateId);
  if (!candidate) {
    throw new CliError('UNKNOWN_CANDIDATE', `candidate ${candidateId} is not in the registry`);
  }
  if (candidate.excluded === true) {
    throw new CliError('CANDIDATE_EXCLUDED', `candidate ${candidate.id} is excluded from the benchmark`);
  }
  if (candidate.external === true) {
    const approval = candidate.governanceApproval;
    const approved = approval && approval.status === 'approved'
      && approval.candidateId === candidate.id && approval.scope === 'ocr-benchmark';
    if (!approved) {
      throw new CliError(
        'EXTERNAL_PROVIDER_NOT_APPROVED',
        'external provider candidate requires an approved governance record before any transfer or paid usage',
      );
    }
    throw new CliError('ADAPTER_UNAVAILABLE', 'no external provider adapter is implemented in OCR-16A');
  }
  if (dataset.synthetic !== true) {
    throw new CliError('SYNTHETIC_ADAPTER_REQUIRES_SYNTHETIC_DATASET', 'OCR-16A synthetic adapter only accepts the synthetic dataset');
  }
  if (candidate.adapter !== 'synthetic-dryrun') {
    throw new CliError('ADAPTER_UNAVAILABLE', `adapter ${candidate.adapter} is not implemented in OCR-16A`);
  }
  if (candidate.dryRunOnly === true && !dryRun) {
    throw new CliError('DRY_RUN_REQUIRED', 'synthetic-dryrun candidate is dry-run only; pass --dry-run');
  }
  if (candidate.dryRunOnly !== true && dryRun) {
    throw new CliError('CANDIDATE_NOT_DRY_RUN_COMPATIBLE', 'selected candidate is not a dry-run candidate');
  }
  const cfg = candidate.config || {};
  if (cfg.modelInference !== false || cfg.network !== false || cfg.gpu !== false) {
    throw new CliError(
      'SYNTHETIC_DRYRUN_SAFETY_VIOLATION',
      'synthetic-dryrun candidate config must disable model inference, network and GPU',
    );
  }
  return {
    candidate,
    excludedCandidates,
    configDigest: canonicalHash(candidate.config || {}),
    candidateDigest: canonicalHash(candidate),
  };
}

function validatePredictionRow(sampleId, row) {
  if (!row || typeof row !== 'object' || Array.isArray(row)) {
    throw new CliError('PREDICTIONS_INVALID', `synthetic prediction for ${sampleId} must be an object`);
  }
  if (!row.prediction || typeof row.prediction !== 'object' || Array.isArray(row.prediction)) {
    throw new CliError('PREDICTIONS_INVALID', `synthetic prediction for ${sampleId} is missing prediction fields`);
  }
  for (const key of REQUIRED_FIELDS) {
    const value = row.prediction[key];
    if (value !== undefined && value !== null && typeof value !== 'string') {
      throw new CliError('PREDICTIONS_INVALID', `synthetic prediction for ${sampleId} field ${key} must be a string or empty`);
    }
  }
  if (!['supported', 'duplicate', 'eligible'].every((key) => typeof row[key] === 'boolean')) {
    throw new CliError('PREDICTIONS_INVALID', `synthetic prediction for ${sampleId} flags must be booleans`);
  }
  if (!DECISIONS.has(row.decision)) {
    throw new CliError('PREDICTIONS_INVALID', `synthetic prediction for ${sampleId} has an invalid decision`);
  }
  if (row.confidence !== undefined) {
    if (!row.confidence || typeof row.confidence !== 'object' || Array.isArray(row.confidence)) {
      throw new CliError('PREDICTIONS_INVALID', `synthetic confidence for ${sampleId} is malformed`);
    }
    const keys = Object.keys(row.confidence).sort();
    if (stableStringify(keys) !== stableStringify([...ALLOWED_CONFIDENCE_KEYS].sort())) {
      throw new CliError('PREDICTIONS_INVALID', `synthetic confidence for ${sampleId} must contain tracking, amount and unit only`);
    }
    for (const key of REQUIRED_FIELDS) {
      const value = row.confidence[key];
      if (typeof value !== 'number' || !Number.isFinite(value) || value < 0 || value > 1) {
        throw new CliError('PREDICTIONS_INVALID', `synthetic confidence for ${sampleId} field ${key} must be in [0,1]`);
      }
    }
  }
}

export function invokeSyntheticDryRun({ sampleId, bytes, expectedSha256, predictions }) {
  const actual = sha256Bytes(bytes);
  if (actual !== expectedSha256) {
    throw new CliError('INPUT_BYTES_CHANGED', `input bytes for sample ${sampleId} do not match the locked manifest`);
  }
  const row = predictions.rows[sampleId];
  if (!row) {
    throw new CliError('SYNTHETIC_PREDICTION_MISSING', `no synthetic prediction fixture for sample ${sampleId}`);
  }
  validatePredictionRow(sampleId, row);
  const copy = {
    prediction: { ...row.prediction },
    supported: row.supported,
    duplicate: row.duplicate,
    eligible: row.eligible,
    decision: row.decision,
  };
  if (row.confidence !== undefined) copy.confidence = { ...row.confidence };
  return copy;
}

export function executeCandidate({ manifestSelected, datasetSamples, bytesById, predictions }) {
  const sourceById = new Map(datasetSamples.map((sample) => [sample.id, sample]));
  const rows = [];
  const latencies = [];
  const cpuUser = [];
  const cpuSystem = [];
  let peakRssBytes = 0;
  let cpus = null;

  for (const entry of manifestSelected) {
    const source = sourceById.get(entry.id);
    const bytes = bytesById.get(entry.id);
    if (!source || !bytes) {
      throw new CliError('INPUT_TRUTH_MISMATCH', `selected sample ${entry.id} is missing from locked inputs`);
    }
    const cpuStart = process.cpuUsage();
    const rssStart = process.memoryUsage().rss;
    const h0 = process.hrtime.bigint();
    const result = invokeSyntheticDryRun({
      sampleId: entry.id,
      bytes,
      expectedSha256: entry.inputSha256,
      predictions,
    });
    const h1 = process.hrtime.bigint();
    const cpuDelta = process.cpuUsage(cpuStart);
    const rssEnd = process.memoryUsage().rss;
    const latencyMs = Number(h1 - h0) / 1e6;
    latencies.push(latencyMs);
    cpuUser.push(cpuDelta.user / 1000);
    cpuSystem.push(cpuDelta.system / 1000);
    peakRssBytes = Math.max(peakRssBytes, rssStart, rssEnd);

    const strata = source.strata;
    const row = {
      sample: entry.id,
      payment: entry.paymentGroup,
      bank: strata.bank,
      quality: strata.quality,
      form: strata.form,
      channel: strata.channel,
      reviewer: 'synthetic-reviewer-A',
      checker: 'synthetic-reviewer-B',
      split: 'test',
      decision: result.decision,
      supported: result.supported,
      duplicate: result.duplicate,
      eligible: result.eligible,
      queue_ms: 0,
      read_ms: latencyMs,
      staff_seconds: 0,
      cost_irr: 0,
      truth: { ...source.truth },
      prediction: { ...result.prediction },
    };
    if (result.confidence !== undefined) row.confidence = { ...result.confidence };
    rows.push(row);
  }

  if (process.resourceUsage) {
    try {
      cpus = process.resourceUsage().maxRSS;
    } catch {
      cpus = null;
    }
  }
  return {
    rows,
    latency: summarizeLatency(latencies),
    resources: {
      sampleCount: rows.length,
      peakObservedRssBytes: peakRssBytes,
      processMaxRssKb: typeof cpus === 'number' ? cpus : null,
      cpuUserMsTotal: round(cpuUser.reduce((a, b) => a + b, 0)),
      cpuSystemMsTotal: round(cpuSystem.reduce((a, b) => a + b, 0)),
      samplingMethod: 'per-invocation process.hrtime.bigint wall clock, process.cpuUsage delta and process.memoryUsage.rss before/after; aggregate only',
    },
  };
}

function round(value) {
  return Math.round(value * 10000) / 10000;
}

export function summarizeLatency(values) {
  const sorted = [...values].sort((a, b) => a - b);
  const n = sorted.length;
  if (n === 0) {
    return { n: 0, minMs: null, p50Ms: null, p95Ms: null, maxMs: null, meanMs: null, samplingMethod: 'nearest-rank with denominator' };
  }
  const at = (q) => sorted[Math.max(0, Math.ceil(q * n) - 1)];
  const total = sorted.reduce((a, b) => a + b, 0);
  return {
    n,
    minMs: round(sorted[0]),
    p50Ms: round(at(0.5)),
    p95Ms: round(at(0.95)),
    maxMs: round(sorted[n - 1]),
    meanMs: round(total / n),
    samplingMethod: 'per-invocation wall clock; nearest-rank p50/p95 with denominator n',
  };
}

export function runEvaluator(rows) {
  const tempDir = createTempDir('gs-ocr-bench-eval-');
  try {
    const inputFile = path.join(tempDir, 'eval-input.json');
    fs.writeFileSync(inputFile, JSON.stringify(rows), 'utf8');
    const python = process.env.GOLDSETTLE_PYTHON || 'python';
    const proc = spawnSync(python, ['-I', '-B', EVALUATOR_PATH, inputFile], {
      encoding: 'utf8',
      maxBuffer: 32 * 1024 * 1024,
      timeout: 120000,
      windowsHide: true,
    });
    if (proc.error) {
      throw new CliError('EVALUATOR_UNAVAILABLE', 'OCR-02 evaluator could not be executed');
    }
    if (proc.status !== 0 && proc.status !== 2) {
      throw new CliError('EVALUATOR_REJECTED_INPUT', 'OCR-02 evaluator rejected the harness evaluation rows', {
        details: { exitCode: proc.status },
      });
    }
    let result;
    try {
      result = JSON.parse(proc.stdout);
    } catch {
      throw new CliError('EVALUATOR_OUTPUT_INVALID', 'OCR-02 evaluator returned invalid JSON');
    }
    if (!result || !['MEASURED', 'BLOCKED', 'N/A'].includes(result.status)) {
      throw new CliError('EVALUATOR_OUTPUT_INVALID', 'OCR-02 evaluator returned an unexpected status');
    }
    return { result, exitCode: proc.status };
  } finally {
    removeDir(tempDir);
  }
}

export function collectHarnessAndContracts() {
  const sourceFiles = [];
  for (const rel of ['run.mjs', 'check-e2e.mjs', ...listFilesRecursive(LIB_DIR).map((f) => `lib/${f}`)]) {
    const file = path.join(BENCH_DIR, rel);
    const sha = safeSha256TextFile(file);
    if (sha) sourceFiles.push({ path: rel, sha256: sha });
  }
  sourceFiles.sort((a, b) => compareCodeUnits(a.path, b.path));
  const harnessInfo = {
    version: HARNESS_VERSION,
    nodeVersion: process.version,
    sourceFiles,
    sourceDigest: canonicalHash(sourceFiles),
  };

  const toolchainPath = path.join(REPO_ROOT, 'scripts', 'ocr-toolchain', 'manifest.json');
  const toolchainManifest = {
    path: 'scripts/ocr-toolchain/manifest.json',
    sha256: safeSha256TextFile(toolchainPath),
    components: [],
  };
  try {
    const parsed = JSON.parse(fs.readFileSync(toolchainPath, 'utf8'));
    toolchainManifest.schema = parsed.schema ?? null;
    toolchainManifest.tesseractVersion = parsed.tesseract?.expectedVersion ?? null;
    toolchainManifest.tessdataCommit = parsed.tessdata?.commit ?? null;
    toolchainManifest.components = (parsed.downloads || []).map((entry) => ({
      id: entry.id,
      version: entry.version,
      sha256: entry.sha256,
    }));
  } catch {
    toolchainManifest.status = 'unavailable';
  }

  const contracts = {
    evaluator: {
      path: 'scripts/receipt_eval.py',
      sha256: safeSha256TextFile(EVALUATOR_PATH),
    },
    corpusManifest: {
      path: 'scripts/ocr-corpus/manifest.py',
      sha256: safeSha256TextFile(path.join(REPO_ROOT, 'scripts', 'ocr-corpus', 'manifest.py')),
    },
    corpusLabel: {
      path: 'scripts/ocr-corpus/label.py',
      sha256: safeSha256TextFile(path.join(REPO_ROOT, 'scripts', 'ocr-corpus', 'label.py')),
    },
    toolchainManifest,
  };
  return { harnessInfo, contracts };
}

export function collectHardware() {
  const cpus = os.cpus();
  return {
    platform: os.platform(),
    release: os.release(),
    version: typeof os.version === 'function' ? os.version() : null,
    arch: os.arch(),
    cpuModel: (cpus[0] && cpus[0].model ? cpus[0].model.trim() : 'unknown'),
    cpuCount: cpus.length,
    totalMemoryBytes: os.totalmem(),
    nodeVersion: process.version,
    gpu: null,
    gpuNote: 'not probed; synthetic dry-run executes no GPU workload',
  };
}

export function buildIdentity({ harnessInfo, contracts, datasetInfo, splitRequested, candidate, configDigest, assets }) {
  return canonicalHash({
    schema: 'goldsettle-ocr-bench-run-identity-v1',
    harness: { version: harnessInfo.version, sourceDigest: harnessInfo.sourceDigest },
    contracts,
    dataset: datasetInfo,
    splitRequested,
    candidate: {
      id: candidate.id,
      version: candidate.version,
      kind: candidate.kind,
      adapter: candidate.adapter,
      dryRunOnly: candidate.dryRunOnly,
      external: candidate.external,
      governanceApproval: candidate.governanceApproval ?? null,
      config: candidate.config ?? {},
      configDigest,
    },
    fixtures: {
      candidatesSha256: assets.candidatesSha256,
      predictionsSha256: assets.predictionsSha256,
    },
    mode: {
      dryRun: true,
      actualModelBenchmark: false,
      adapter: 'synthetic-dryrun',
    },
  });
}

export function collectAggregateExposure({ datasetSamples, predictions }) {
  const rawValues = new Set();
  const identifiers = new Set();
  let truthValues = 0;
  let predictionRows = 0;
  let predictionValues = 0;
  let identifierValues = 0;
  for (const sample of datasetSamples) {
    for (const value of [sample.id, sample.paymentGroup, sample.input, path.basename(sample.input)]) {
      if (typeof value === 'string' && value.length > 0) identifiers.add(value);
    }
    for (const key of REQUIRED_FIELDS) {
      const value = sample.truth ? sample.truth[key] : null;
      if (typeof value === 'string' && value.length > 0) {
        rawValues.add(value);
        truthValues += 1;
      }
    }
  }
  const rows = predictions && predictions.rows && typeof predictions.rows === 'object' ? predictions.rows : {};
  for (const row of Object.values(rows)) {
    predictionRows += 1;
    if (row && row.prediction && typeof row.prediction === 'object') {
      for (const key of REQUIRED_FIELDS) {
        const value = row.prediction[key];
        if (typeof value === 'string' && value.length > 0) {
          rawValues.add(value);
          predictionValues += 1;
        }
      }
    }
  }
  identifierValues = identifiers.size;
  return {
    rawValues: [...rawValues].sort(compareCodeUnits),
    identifiers: [...identifiers].sort(compareCodeUnits),
    counts: { truthValues, predictionRows, predictionValues, identifierValues },
  };
}

export function verifyAggregateOnly(value, exposure, label) {
  const forbiddenKeys = new Set(['truth', 'prediction', 'predictions', 'rows']);
  const walk = (node, trail) => {
    if (Array.isArray(node)) {
      node.forEach((item, index) => walk(item, `${trail}[${index}]`));
      return;
    }
    if (!node || typeof node !== 'object') return;
    for (const [key, child] of Object.entries(node)) {
      if (forbiddenKeys.has(key) || (key === 'samples' && Array.isArray(child))) {
        throw new CliError('REPORT_NOT_AGGREGATE_ONLY', `${label} contains forbidden per-sample key ${trail ? `${trail}.` : ''}${key}`);
      }
      walk(child, `${trail ? `${trail}.` : ''}${key}`);
    }
  };
  walk(value, '');
  const serialized = JSON.stringify(value);
  for (const raw of exposure.rawValues) {
    if (serialized.includes(JSON.stringify(raw))) {
      throw new CliError('REPORT_NOT_AGGREGATE_ONLY', `${label} contains a raw per-sample truth or prediction value`);
    }
  }
  for (const identifier of exposure.identifiers) {
    if (serialized.includes(JSON.stringify(identifier))) {
      throw new CliError('REPORT_NOT_AGGREGATE_ONLY', `${label} contains a per-sample identifier or input path`);
    }
  }
  return {
    aggregateOnly: true,
    perSampleRows: 0,
    truthValuesChecked: exposure.counts.truthValues,
    predictionRowsChecked: exposure.counts.predictionRows,
    predictionValuesChecked: exposure.counts.predictionValues,
    identifierValuesChecked: exposure.counts.identifierValues,
    rawTruthChecked: exposure.counts.truthValues > 0,
    rawPredictionChecked: exposure.counts.predictionRows > 0,
    identifiersChecked: exposure.counts.identifierValues > 0,
  };
}

export function buildReport({
  dataset,
  manifest,
  manifestSha256,
  rebuiltManifestSha256,
  selected,
  selectedVerification,
  candidate,
  configDigest,
  identityDigest,
  execution,
  evaluatorResult,
  leakage,
}) {
  const status = evaluatorResult.status === 'MEASURED'
    ? 'DRY_RUN_OK'
    : evaluatorResult.status;
  return {
    schema: REPORT_SCHEMA,
    version: '1',
    reportType: 'aggregate-only',
    synthetic: dataset.synthetic === true,
    dryRun: true,
    actualModelBenchmark: false,
    status,
    candidate: {
      id: candidate.id,
      version: candidate.version,
      configDigest,
    },
    dataset: {
      id: dataset.datasetId,
      version: dataset.datasetVersion,
      synthetic: dataset.synthetic === true,
      locked: true,
      datasetHash: manifest.datasetHash,
      splitManifestSha256: manifestSha256,
      labelDigest: manifest.labelDigest,
      inputSetDigest: manifest.inputSetDigest,
      truthDigest: manifest.truthDigest,
    },
    split: {
      requested: selected.splitName,
      selectedSamples: selected.samples.length,
      selectedGroups: selected.groupCount,
      lockedCounts: manifest.counts,
    },
    identicalInputsTruth: {
      verified: true,
      verifiedCount: selectedVerification.verifiedCount,
      bytesVerified: selectedVerification.bytesVerified,
      selectedInputDigest: selectedVerification.selectedInputDigest,
      selectedTruthDigest: selectedVerification.selectedTruthDigest,
    },
    leakageCheck: {
      ok: leakage.ok,
      checks: leakage.checks,
      blockerCount: leakage.blockers.length,
      lockedCounts: leakage.counts,
    },
    manifestReproducible: {
      lockedManifestSha256: manifestSha256,
      rebuiltManifestSha256,
      byteIdentical: manifestSha256 === rebuiltManifestSha256,
      harnessIdentityDigest: identityDigest,
    },
    execution: {
      adapter: 'synthetic-dryrun',
      modelInference: false,
      network: false,
      gpu: false,
      externalProvidersUsed: false,
      fixture: 'synthetic/predictions.json',
    },
    latency: execution.latency,
    resources: execution.resources,
    metrics: evaluatorResult,
    privacy: null,
    notes: [
      'Synthetic smoke only; not an actual model benchmark and not field performance evidence.',
      'Synthetic fixtures and aggregate metrics only; no real receipts, no bank rules, no external provider and no paid call.',
      'No accuracy target, auto-approval policy or 3,000-payment acceptance claim is made by this dry-run.',
      'Real/private dataset remains locked; real aggregate minimum-cell governance is not defined here and must be explicitly approved/gated before any real aggregate output; synthetic singleton strata are harmless.',
      'Selected locked split rows are submitted to the OCR-02 evaluator as its held-out test slice after locked-manifest leakage validation and byte-reproducibility verification.',
    ],
  };
}

export function buildRunManifest({
  harnessInfo,
  contracts,
  dataset,
  manifest,
  manifestSha256,
  candidate,
  excludedCandidates,
  configDigest,
  selected,
  identityDigest,
  hardware,
  execution,
  runDate,
  report,
  reportSha256,
  assets,
}) {
  return {
    schema: RUN_MANIFEST_SCHEMA,
    manifestVersion: '1',
    harness: harnessInfo,
    contracts,
    dataset: {
      id: dataset.datasetId,
      version: dataset.datasetVersion,
      synthetic: dataset.synthetic === true,
      locked: true,
      datasetHash: manifest.datasetHash,
      splitManifest: {
        schema: manifest.schema,
        manifestVersion: manifest.manifestVersion,
        sha256: manifestSha256,
        counts: manifest.counts,
      },
      labelDigest: manifest.labelDigest,
      inputSetDigest: manifest.inputSetDigest,
      truthDigest: manifest.truthDigest,
    },
    split: {
      requested: selected.splitName,
      selectedSamples: selected.samples.length,
      selectedGroups: selected.groupCount,
      lockedCounts: manifest.counts,
    },
    candidate: {
      id: candidate.id,
      version: candidate.version,
      kind: candidate.kind,
      adapter: candidate.adapter,
      dryRunOnly: candidate.dryRunOnly,
      external: candidate.external,
      governanceApproval: candidate.governanceApproval ?? null,
      config: candidate.config ?? {},
      configDigest,
      assetsSha256: {
        candidates: assets.candidatesSha256,
        syntheticFixtureRows: assets.predictionsSha256,
      },
    },
    excludedCandidates,
    mode: {
      dryRun: true,
      actualModelBenchmark: false,
      adapter: 'synthetic-dryrun',
      modelInference: false,
      network: false,
      gpu: false,
      externalProvidersUsed: false,
    },
    config: {
      splitConfig: manifest.splitConfig,
      evaluatorSplitMapping: 'selected locked split rows are submitted to the OCR-02 evaluator as its held-out ("test") slice after locked-manifest leakage validation',
      latencySampling: execution.latency.samplingMethod,
      resourceSampling: execution.resources.samplingMethod,
    },
    date: runDate,
    hardware,
    resources: execution.resources,
    latency: execution.latency,
    identityDigest,
    report: {
      file: 'report.json',
      schema: report.schema,
      status: report.status,
      aggregateOnly: true,
      sha256: reportSha256,
    },
  };
}