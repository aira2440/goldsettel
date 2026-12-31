#!/usr/bin/env node
// GoldSettle OCR-16A — independent benchmark harness, locked split manifest and leakage checks.
// Synthetic smoke only: no model inference, no GPU, no external provider, no network, no real receipts.
import path from 'node:path';
import {
  CliError,
  HARNESS_VERSION,
  assertOutputPathAllowed,
  defaultEvidenceDir,
  displayPath,
  randomHex,
  readJsonFile,
  sameFilePath,
  sha256Text,
  stableStringify,
  validateLane,
  writeOutputPairAtomic,
  writeTextFileAtomic,
} from './lib/common.mjs';
import {
  buildSplitManifest,
  checkLeakage,
  computeDatasetDigests,
  loadDataset,
  manifestToText,
  selectSplitSamples,
  validateDataset,
  verifySelectedInputs,
} from './lib/split.mjs';
import {
  buildIdentity,
  buildReport,
  buildRunManifest,
  collectAggregateExposure,
  collectHarnessAndContracts,
  collectHardware,
  executeCandidate,
  loadSyntheticAssets,
  resolveCandidate,
  runEvaluator,
  verifyAggregateOnly,
} from './lib/harness.mjs';

const CLI_SCHEMA = 'goldsettle-ocr-bench-cli-v1';

const USAGE = `Usage:
  node scripts/ocr-bench/run.mjs --dataset synthetic --dry-run [--split test|tune] [--candidate <id>] [--out <dir>]
  node scripts/ocr-bench/run.mjs --dataset synthetic --dry-run --split-manifest <file> [--out <dir>]
  node scripts/ocr-bench/run.mjs build-split --dataset synthetic [--verify-locked] [--out <file>]
  node scripts/ocr-bench/run.mjs check-leakage --dataset synthetic [--split-manifest <file>]

Options:
  --dataset synthetic|DIR   Built-in synthetic smoke dataset (default) or a guarded local dataset directory.
  --dry-run                 Required for run mode in OCR-16A; executes the deterministic synthetic fixture adapter only.
  --split test|tune         Locked split to evaluate (default: test; final frozen run uses test).
  --candidate ID            Candidate registry id (default: synthetic-dryrun).
  --split-manifest FILE     Override the locked split manifest (used for negative leakage checks).
  --out DIR|FILE            Report directory (outside repo or git-ignored) or split manifest output.
  --verify-locked           build-split: compare rebuilt manifest byte-for-byte with the locked manifest.
  --help                    Show this help.

Exit codes: 0 PASS; 2 REFUSED/BLOCKED; 1 usage or unexpected error.
The harness never writes reports into a tracked repository path and never prints per-sample truth or predictions.`;

function parseArgs(argv) {
  let command = 'run';
  const rest = [...argv];
  if (rest.length > 0 && !rest[0].startsWith('--')) {
    command = rest.shift();
  }
  if (command === 'help' || rest.includes('--help') || rest.includes('-h')) {
    return { command: 'help', opts: {} };
  }
  if (!['run', 'build-split', 'check-leakage'].includes(command)) {
    throw new CliError('USAGE', `unknown command: ${command}\n${USAGE}`, { exitCode: 1, blockers: [] });
  }
  const opts = {
    dataset: 'synthetic',
    split: 'test',
    candidate: 'synthetic-dryrun',
    dryRun: false,
    verifyLocked: false,
    splitManifest: null,
    out: null,
  };
  const valueFlags = new Map([
    ['--dataset', 'dataset'],
    ['--split', 'split'],
    ['--candidate', 'candidate'],
    ['--split-manifest', 'splitManifest'],
    ['--out', 'out'],
  ]);
  const boolFlags = new Map([
    ['--dry-run', 'dryRun'],
    ['--verify-locked', 'verifyLocked'],
  ]);
  while (rest.length > 0) {
    const token = rest.shift();
    if (boolFlags.has(token)) {
      opts[boolFlags.get(token)] = true;
      continue;
    }
    if (valueFlags.has(token)) {
      const value = rest.shift();
      if (value === undefined || value.startsWith('--')) {
        throw new CliError('USAGE', `${token} requires a value\n${USAGE}`, { exitCode: 1, blockers: [] });
      }
      opts[valueFlags.get(token)] = value;
      continue;
    }
    throw new CliError('USAGE', `unknown option: ${token}\n${USAGE}`, { exitCode: 1, blockers: [] });
  }
  return { command, opts };
}

function printJson(value) {
  process.stdout.write(JSON.stringify(value, null, 2) + '\n');
}

function datasetSummary(dataset) {
  return {
    id: dataset.datasetId,
    version: dataset.datasetVersion,
    synthetic: dataset.synthetic === true,
  };
}

function runBuildSplit(opts) {
  const loaded = loadDataset(opts.dataset);
  const samples = validateDataset(loaded.dataset, loaded.datasetDir);
  const built = buildSplitManifest(loaded.dataset, samples, loaded.datasetHash);
  const builtText = manifestToText(built);
  const builtSha256 = sha256Text(builtText);
  const digests = computeDatasetDigests(samples);
  const lockedPath = opts.splitManifest
    ? path.resolve(opts.splitManifest)
    : path.join(loaded.datasetDir, 'locked-split.json');

  let outPath = null;
  if (opts.out) {
    outPath = assertOutputPathAllowed(opts.out, 'split manifest output');
    if (sameFilePath(outPath, lockedPath)) {
      throw new CliError('OUTPUT_PATH_IS_LOCKED_MANIFEST', 'split manifest output must not be the locked manifest path');
    }
  }

  if (opts.verifyLocked) {
    const locked = readJsonFile(lockedPath, 'locked split manifest');
    const byteIdentical = locked.text === builtText;
    let outWritten = false;
    if (byteIdentical && outPath) {
      writeTextFileAtomic(outPath, builtText);
      outWritten = true;
    }
    printJson({
      schema: CLI_SCHEMA,
      version: HARNESS_VERSION,
      command: 'build-split',
      decision: byteIdentical ? 'PASS' : 'REFUSED',
      dataset: datasetSummary(loaded.dataset),
      datasetHash: loaded.datasetHash,
      labelDigest: digests.labelDigest,
      inputSetDigest: digests.inputSetDigest,
      truthDigest: digests.truthDigest,
      byteIdentical,
      builtSha256,
      lockedSha256: locked.sha256,
      counts: built.counts,
      outWritten,
    });
    if (!byteIdentical) process.exitCode = 2;
    return;
  }

  if (outPath) {
    writeTextFileAtomic(outPath, builtText);
    printJson({
      schema: CLI_SCHEMA,
      version: HARNESS_VERSION,
      command: 'build-split',
      decision: 'PASS',
      dataset: datasetSummary(loaded.dataset),
      outWritten: true,
      sha256: builtSha256,
      counts: built.counts,
    });
    return;
  }
  process.stdout.write(builtText);
}

function runCheckLeakage(opts) {
  const loaded = loadDataset(opts.dataset);
  const samples = validateDataset(loaded.dataset, loaded.datasetDir);
  const manifestPath = opts.splitManifest
    ? path.resolve(opts.splitManifest)
    : path.join(loaded.datasetDir, 'locked-split.json');
  const parsed = readJsonFile(manifestPath, 'split manifest');
  const leakage = checkLeakage({
    dataset: loaded.dataset,
    samples,
    datasetHash: loaded.datasetHash,
    manifest: parsed.value,
  });
  printJson({
    schema: CLI_SCHEMA,
    version: HARNESS_VERSION,
    command: 'check-leakage',
    decision: leakage.ok ? 'PASS' : 'REFUSED',
    refusal: !leakage.ok,
    dataset: datasetSummary(loaded.dataset),
    splitManifestSha256: parsed.sha256,
    leakage,
    blockers: leakage.blockers,
  });
  if (!leakage.ok) process.exitCode = 2;
}

function refusalPayload(command, error, extra = {}) {
  return {
    schema: CLI_SCHEMA,
    version: HARNESS_VERSION,
    command,
    decision: 'REFUSED',
    refusal: true,
    reportWritten: false,
    blockers: error.blockers && error.blockers.length
      ? error.blockers
      : [{ code: error.code, message: error.message }],
    ...extra,
  };
}

function runDryRun(opts) {
  if (!opts.dryRun) {
    throw new CliError('DRY_RUN_REQUIRED', 'OCR-16A executes only the synthetic dry-run; pass --dry-run');
  }
  if (!opts.out) validateLane();
  const loaded = loadDataset(opts.dataset);
  const samples = validateDataset(loaded.dataset, loaded.datasetDir);
  if (loaded.dataset.synthetic !== true) {
    throw new CliError(
      'REAL_DATASET_LOCKED',
      'OCR-16A run accepts the synthetic dataset only; the real/private dataset remains locked and is not executed',
    );
  }
  const assets = loadSyntheticAssets(loaded.datasetDir);

  const manifestPath = opts.splitManifest
    ? path.resolve(opts.splitManifest)
    : path.join(loaded.datasetDir, 'locked-split.json');
  const manifestParsed = readJsonFile(manifestPath, 'split manifest');
  const manifest = manifestParsed.value;
  const manifestSha256 = manifestParsed.sha256;
  const rebuilt = buildSplitManifest(loaded.dataset, samples, loaded.datasetHash);
  const rebuiltText = manifestToText(rebuilt);
  const rebuiltSha256 = sha256Text(rebuiltText);

  const leakage = checkLeakage({
    dataset: loaded.dataset,
    samples,
    datasetHash: loaded.datasetHash,
    manifest,
  });
  if (!leakage.ok) {
    printJson(refusalPayload('run', new CliError('LEAKAGE_CHECK_REFUSED', 'locked split leakage check refused the run', {
      blockers: leakage.blockers,
    }), {
      stage: 'leakage',
      dryRun: true,
      synthetic: true,
      dataset: datasetSummary(loaded.dataset),
      splitManifestSha256: manifestSha256,
      leakage,
      blockers: leakage.blockers,
    }));
    process.exitCode = 2;
    return;
  }

  if (manifestParsed.text !== rebuiltText) {
    printJson(refusalPayload('run', new CliError('SPLIT_MANIFEST_NOT_REPRODUCIBLE', 'locked split manifest is not byte-reproducible from the dataset and fixed split configuration', {
      blockers: [{
        code: 'SPLIT_MANIFEST_NOT_REPRODUCIBLE',
        message: 'locked split manifest is not byte-reproducible',
        lockedSha256: manifestSha256,
        rebuiltSha256,
      }],
    }), {
      stage: 'split-manifest',
      dryRun: true,
      synthetic: true,
      dataset: datasetSummary(loaded.dataset),
      splitManifestSha256: manifestSha256,
      rebuiltManifestSha256: rebuiltSha256,
      leakage,
      reportWritten: false,
    }));
    process.exitCode = 2;
    return;
  }

  let selected;
  try {
    selected = selectSplitSamples(manifest, opts.split);
  } catch (error) {
    if (error instanceof CliError && error.code === 'SPLIT_EMPTY') {
      printJson(refusalPayload('run', error, {
        stage: 'split-selection',
        dataset: datasetSummary(loaded.dataset),
        splitManifestSha256: manifestSha256,
      }));
      process.exitCode = 2;
      return;
    }
    throw error;
  }

  const resolved = resolveCandidate({
    assets,
    dataset: loaded.dataset,
    candidateId: opts.candidate,
    dryRun: opts.dryRun,
  });
  const { candidate, excludedCandidates, configDigest } = resolved;

  const verified = verifySelectedInputs(selected.samples, samples, loaded.datasetDir);
  const execution = executeCandidate({
    manifestSelected: selected.samples,
    datasetSamples: samples,
    bytesById: verified.bytesById,
    predictions: assets.predictions,
  });
  const evaluated = runEvaluator(execution.rows);
  const evaluatorResult = evaluated.result;

  const { harnessInfo, contracts } = collectHarnessAndContracts();
  const hardware = collectHardware();
  const runDate = new Date().toISOString();
  const datasetInfo = {
    id: loaded.dataset.datasetId,
    version: loaded.dataset.datasetVersion,
    synthetic: loaded.dataset.synthetic === true,
    datasetHash: loaded.datasetHash,
    splitManifestSha256: manifestSha256,
    labelDigest: manifest.labelDigest,
    inputSetDigest: manifest.inputSetDigest,
    truthDigest: manifest.truthDigest,
  };
  const identityDigest = buildIdentity({
    harnessInfo,
    contracts,
    datasetInfo,
    splitRequested: selected.splitName,
    candidate,
    configDigest,
    assets,
  });

  const exposure = collectAggregateExposure({
    datasetSamples: samples,
    predictions: assets.predictions,
  });
  const report = buildReport({
    dataset: loaded.dataset,
    manifest,
    manifestSha256,
    rebuiltManifestSha256: rebuiltSha256,
    selected,
    selectedVerification: verified,
    candidate,
    configDigest,
    identityDigest,
    execution,
    evaluatorResult,
    leakage,
  });
  const reportAttestation = verifyAggregateOnly(report, exposure, 'report');
  report.privacy = {
    aggregateOnly: reportAttestation.aggregateOnly,
    perSampleRows: reportAttestation.perSampleRows,
    rawTruthChecked: reportAttestation.rawTruthChecked,
    rawPredictionChecked: reportAttestation.rawPredictionChecked,
    identifiersChecked: reportAttestation.identifiersChecked,
    privatePathsIncluded: false,
    checked: {
      truthValues: reportAttestation.truthValuesChecked,
      predictionRows: reportAttestation.predictionRowsChecked,
      predictionValues: reportAttestation.predictionValuesChecked,
      identifiers: reportAttestation.identifierValuesChecked,
    },
  };
  verifyAggregateOnly(report, exposure, 'report');
  const reportText = stableStringify(report, 2) + '\n';
  const reportSha256 = sha256Text(reportText);

  const runManifest = buildRunManifest({
    harnessInfo,
    contracts,
    dataset: loaded.dataset,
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
  });
  const manifestAttestation = verifyAggregateOnly(runManifest, exposure, 'run manifest');
  runManifest.aggregateCheck = manifestAttestation;
  verifyAggregateOnly(runManifest, exposure, 'run manifest');
  const manifestText = stableStringify(runManifest, 2) + '\n';
  const manifestFileSha256 = sha256Text(manifestText);

  const stamp = runDate.replace(/[-:.]/g, '');
  const runId = `${stamp}-${identityDigest.slice(0, 8)}-${randomHex(4)}`;
  const outDir = opts.out
    ? assertOutputPathAllowed(opts.out, 'report output directory')
    : assertOutputPathAllowed(defaultEvidenceDir(runId), 'report output directory');
  const reportFile = path.join(outDir, 'report.json');
  const manifestFile = path.join(outDir, 'run-manifest.json');
  writeOutputPairAtomic(outDir, [
    { name: 'run-manifest.json', text: manifestText },
    { name: 'report.json', text: reportText },
  ]);

  const passed = report.status === 'DRY_RUN_OK';
  const overall = evaluatorResult.overall || {};
  const output = {
    schema: CLI_SCHEMA,
    version: HARNESS_VERSION,
    command: 'run',
    decision: passed ? 'PASS' : (report.status === 'BLOCKED' ? 'BLOCKED' : 'FAIL'),
    status: report.status,
    dryRun: true,
    synthetic: true,
    refusal: false,
    blockers: passed
      ? []
      : [{ code: evaluatorResult.status === 'BLOCKED' ? 'EVALUATOR_BLOCKED' : 'EVALUATOR_NOT_MEASURED', message: 'evaluator status is not MEASURED' }],
    reportWritten: true,
    reportPath: displayPath(reportFile),
    manifestPath: displayPath(manifestFile),
    reportSha256,
    manifestFileSha256,
    manifestIdentityDigest: identityDigest,
    manifestReproducible: report.manifestReproducible,
    summary: {
      candidate: report.candidate,
      split: report.split,
      identicalInputsTruth: report.identicalInputsTruth,
      leakageCheck: {
        ok: report.leakageCheck.ok,
        blockerCount: report.leakageCheck.blockerCount,
        checks: report.leakageCheck.checks,
      },
      evaluator: {
        status: evaluatorResult.status,
        input: evaluatorResult.input,
        n: overall.n,
        payments: overall.payments,
        auto: overall.auto,
        false_accept: overall.false_accept,
        receipt_correct: overall.receipt_correct,
        receipt_correct_rate: overall.receipt_correct_rate,
        manual_review_rate: overall.manual_review_rate,
        p50_ms: overall.p50_ms,
        p95_ms: overall.p95_ms,
        p50_n: overall.p50_n,
        p95_n: overall.p95_n,
        confidence_n: overall.confidence_n,
        receipt_ece: overall.receipt_ece,
      },
      latency: report.latency,
      resources: report.resources,
      privacy: report.privacy,
      notes: report.notes,
    },
  };
  printJson(output);
  if (!passed) process.exitCode = 2;
}

function main() {
  const rawArgs = process.argv.slice(2);
  let command = 'run';
  try {
    const parsed = parseArgs(rawArgs);
    command = parsed.command;
    if (command === 'help') {
      process.stdout.write(USAGE + '\n');
      return;
    }
    if (command === 'build-split') runBuildSplit(parsed.opts);
    else if (command === 'check-leakage') runCheckLeakage(parsed.opts);
    else runDryRun(parsed.opts);
  } catch (error) {
    if (error instanceof CliError) {
      if (error.exitCode === 1) {
        process.stderr.write(JSON.stringify({
          schema: CLI_SCHEMA,
          command,
          decision: 'ERROR',
          error: { code: error.code, message: error.message },
        }, null, 2) + '\n');
        process.exitCode = 1;
        return;
      }
      printJson(refusalPayload(command, error));
      process.exitCode = 2;
      return;
    }
    process.stderr.write(JSON.stringify({
      schema: CLI_SCHEMA,
      command,
      decision: 'ERROR',
      error: { code: 'UNEXPECTED_ERROR', message: 'unexpected harness error' },
    }, null, 2) + '\n');
    process.exitCode = 1;
  }
}

main();