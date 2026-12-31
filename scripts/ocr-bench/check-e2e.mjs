#!/usr/bin/env node
// OCR-16A applicable E2E CLI checks: synthetic dry-run, manifest reproducibility,
// leakage/unlocked-manifest/path/self-verify refusals, aggregate attestation and
// no output on refusal. No unit tests, no backend suite, no model run.
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { spawnSync } from 'node:child_process';
import {
  BENCH_DIR,
  REPO_ROOT,
  displayPath,
  normalizeLineEndings,
  sha256Text,
  stableStringify,
} from './lib/common.mjs';

const RUN_PATH = path.join(BENCH_DIR, 'run.mjs');
const SYNTHETIC_DIR = path.join(BENCH_DIR, 'synthetic');
const OVERLAP_FIXTURE = path.join(SYNTHETIC_DIR, 'leakage-overlap.split.json');
const LOCKED_SPLIT = path.join(SYNTHETIC_DIR, 'locked-split.json');

function spawnCli(args, envExtra = null) {
  const env = envExtra ? { ...process.env, ...envExtra } : process.env;
  const proc = spawnSync(process.execPath, [RUN_PATH, ...args], {
    cwd: REPO_ROOT,
    encoding: 'utf8',
    maxBuffer: 32 * 1024 * 1024,
    timeout: 120000,
    windowsHide: true,
    env,
  });
  let json = null;
  try {
    json = JSON.parse(proc.stdout);
  } catch {
    json = null;
  }
  return { status: proc.status, stdout: proc.stdout, stderr: proc.stderr, json };
}

function blockerCodes(json) {
  return Array.isArray(json?.blockers) ? json.blockers.map((entry) => entry.code) : [];
}

function hasCode(json, code) {
  return blockerCodes(json).includes(code);
}

function exposureFromSynthetic() {
  const dataset = JSON.parse(fs.readFileSync(path.join(SYNTHETIC_DIR, 'dataset.json'), 'utf8'));
  const predictions = JSON.parse(fs.readFileSync(path.join(SYNTHETIC_DIR, 'predictions.json'), 'utf8'));
  const rawValues = new Set();
  const identifiers = new Set();
  let truthValues = 0;
  let predictionRows = 0;
  let predictionValues = 0;
  for (const sample of dataset.samples) {
    for (const value of [sample.id, sample.paymentGroup, sample.input, path.basename(sample.input)]) {
      if (typeof value === 'string' && value.length > 0) identifiers.add(value);
    }
    for (const key of ['tracking', 'amount', 'unit']) {
      const value = sample.truth[key];
      if (typeof value === 'string' && value.length > 0) {
        rawValues.add(value);
        truthValues += 1;
      }
    }
  }
  for (const row of Object.values(predictions.rows || {})) {
    predictionRows += 1;
    for (const key of ['tracking', 'amount', 'unit']) {
      const value = row?.prediction?.[key];
      if (typeof value === 'string' && value.length > 0) {
        rawValues.add(value);
        predictionValues += 1;
      }
    }
  }
  return {
    rawValues: [...rawValues],
    identifiers: [...identifiers],
    truthValues,
    predictionRows,
    predictionValues,
    identifierValues: identifiers.size,
  };
}

function containsQuoted(serialized, values) {
  return values.find((value) => serialized.includes(JSON.stringify(value))) ?? null;
}

function cleanupJunction(link) {
  try {
    fs.unlinkSync(link);
    return;
  } catch {
    // Windows directory junction fallback
  }
  try {
    fs.rmdirSync(link);
  } catch {
    // best effort cleanup of the test junction only
  }
}

function main() {
  const evidenceDir = fs.mkdtempSync(path.join(os.tmpdir(), 'gs-ocr-bench-e2e-'));
  const checks = [];
  const record = (name, pass, detail) => {
    checks.push({
      name,
      status: pass ? 'pass' : 'fail',
      exitCode: detail.exitCode ?? null,
      ...detail,
    });
  };

  // 1. Split manifest reproducibility from dataset + fixed config.
  const build1 = spawnCli(['build-split', '--dataset', 'synthetic']);
  const build2 = spawnCli(['build-split', '--dataset', 'synthetic']);
  const lockedText = normalizeLineEndings(fs.readFileSync(LOCKED_SPLIT, 'utf8'));
  const lockedSha = sha256Text(lockedText);
  const build1Sha = sha256Text(build1.stdout);
  const build2Sha = sha256Text(build2.stdout);
  const reproducibleSplit = build1.status === 0 && build2.status === 0
    && build1Sha === lockedSha && build2Sha === lockedSha
    && build1.stdout === lockedText && build2.stdout === lockedText;
  record('split-manifest-reproducible', reproducibleSplit, {
    exitCode: build1.status,
    build1Sha256: build1Sha,
    build2Sha256: build2Sha,
    lockedSha256: lockedSha,
    byteIdentical: build1.stdout === lockedText && build2.stdout === lockedText,
  });

  // 2. Complete synthetic dry-run (positive).
  const run1Dir = path.join(evidenceDir, 'run1');
  const run1 = spawnCli(['--dataset', 'synthetic', '--dry-run', '--out', run1Dir]);
  const run1ReportPath = path.join(run1Dir, 'report.json');
  const run1ManifestPath = path.join(run1Dir, 'run-manifest.json');
  const run1ReportText = fs.existsSync(run1ReportPath) ? fs.readFileSync(run1ReportPath, 'utf8') : null;
  const run1ManifestText = fs.existsSync(run1ManifestPath) ? fs.readFileSync(run1ManifestPath, 'utf8') : null;
  const run1Report = run1ReportText ? JSON.parse(run1ReportText) : null;
  const run1Manifest = run1ManifestText ? JSON.parse(run1ManifestText) : null;
  const run1Files = fs.existsSync(run1Dir) ? [...fs.readdirSync(run1Dir)].sort() : [];
  const run1ReportPathSanitized = typeof run1.json?.reportPath === 'string'
    && run1.json.reportPath.startsWith('%TEMP%/')
    && !/^[A-Za-z]:/.test(run1.json.reportPath);
  const dryRunPass = run1.status === 0 && run1.json && run1.json.decision === 'PASS'
    && run1.json.status === 'DRY_RUN_OK'
    && run1.json.summary?.evaluator?.status === 'MEASURED'
    && run1.json.summary?.evaluator?.false_accept === 0
    && run1.json.summary?.leakageCheck?.ok === true
    && run1.json.summary?.identicalInputsTruth?.verified === true
    && run1.json.manifestReproducible?.byteIdentical === true
    && run1Report && run1Report.reportType === 'aggregate-only'
    && run1Manifest && run1Manifest.identityDigest === run1.json.manifestIdentityDigest
    && run1Files.length === 2
    && run1Files[0] === 'report.json' && run1Files[1] === 'run-manifest.json'
    && run1ReportPathSanitized;
  record('synthetic-dry-run-pass', Boolean(dryRunPass), {
    exitCode: run1.status,
    runDecision: run1.json?.decision ?? null,
    runStatus: run1.json?.status ?? null,
    evaluatorStatus: run1.json?.summary?.evaluator?.status ?? null,
    selectedSamples: run1.json?.summary?.split?.selectedSamples ?? null,
    selectedGroups: run1.json?.summary?.split?.selectedGroups ?? null,
    falseAccept: run1.json?.summary?.evaluator?.false_accept ?? null,
    outputFiles: run1Files,
    reportPathSanitized: run1ReportPathSanitized,
    manifestReproducible: run1.json?.manifestReproducible?.byteIdentical ?? null,
    manifestIdentityDigest: run1.json?.manifestIdentityDigest ?? null,
    reportSha256: run1.json?.reportSha256 ?? null,
    manifestFileSha256: run1.json?.manifestFileSha256 ?? null,
  });

  // 3. Aggregate attestation: truthful checked values/identifiers on real files.
  const exposure = exposureFromSynthetic();
  const privacy = run1Report?.privacy ?? null;
  const reportRawHit = run1ReportText ? containsQuoted(run1ReportText, [...exposure.rawValues, ...exposure.identifiers]) : 'missing-report';
  const manifestRawHit = run1ManifestText ? containsQuoted(run1ManifestText, [...exposure.rawValues, ...exposure.identifiers]) : 'missing-manifest';
  const attestationMatches = Boolean(privacy
    && privacy.aggregateOnly === true
    && privacy.perSampleRows === 0
    && privacy.rawTruthChecked === true
    && privacy.rawPredictionChecked === true
    && privacy.identifiersChecked === true
    && privacy.privatePathsIncluded === false
    && privacy.checked?.truthValues === exposure.truthValues
    && privacy.checked?.predictionRows === exposure.predictionRows
    && privacy.checked?.predictionValues === exposure.predictionValues
    && privacy.checked?.identifiers === exposure.identifierValues);
  const aggregatePass = !reportRawHit && !manifestRawHit && attestationMatches
    && Boolean(run1Manifest?.aggregateCheck?.aggregateOnly);
  record('aggregate-attestation-and-no-raw-values', aggregatePass, {
    exitCode: run1.status,
    attestationMatches,
    reportRawValueHit: reportRawHit !== null,
    manifestRawValueHit: manifestRawHit !== null,
    checked: privacy?.checked ?? null,
    expected: {
      truthValues: exposure.truthValues,
      predictionRows: exposure.predictionRows,
      predictionValues: exposure.predictionValues,
      identifiers: exposure.identifierValues,
    },
  });

  // 4. Run-manifest identity reproducibility across two dry-runs (same config/inputs).
  const run2Dir = path.join(evidenceDir, 'run2');
  const run2 = spawnCli(['--dataset', 'synthetic', '--dry-run', '--out', run2Dir]);
  const manifestReproducible = run2.status === 0 && run2.json?.decision === 'PASS'
    && run1.status === 0 && run1.json?.decision === 'PASS'
    && run1.json.manifestIdentityDigest === run2.json.manifestIdentityDigest
    && run1.json.manifestReproducible?.lockedManifestSha256 === run2.json.manifestReproducible?.lockedManifestSha256
    && run1.json.summary?.candidate?.configDigest === run2.json.summary?.candidate?.configDigest;
  record('run-manifest-identity-reproducible', Boolean(manifestReproducible), {
    exitCode: run2.status,
    run1IdentityDigest: run1.json?.manifestIdentityDigest ?? null,
    run2IdentityDigest: run2.json?.manifestIdentityDigest ?? null,
    run2ReportSha256: run2.json?.reportSha256 ?? null,
    run2ManifestFileSha256: run2.json?.manifestFileSha256 ?? null,
  });

  // 5. Negative overlapping payment-group refusal (before any candidate execution/report).
  const refusedDir = path.join(evidenceDir, 'refused');
  const refused = spawnCli([
    '--dataset', 'synthetic', '--dry-run',
    '--split-manifest', OVERLAP_FIXTURE,
    '--out', refusedDir,
  ]);
  const overlapRefused = refused.status === 2 && refused.json?.decision === 'REFUSED'
    && refused.json?.stage === 'leakage'
    && refused.json?.reportWritten === false
    && hasCode(refused.json, 'LEAK_PAYMENT_GROUP_OVERLAP')
    && !fs.existsSync(refusedDir)
    && !fs.existsSync(path.join(refusedDir, 'report.json'));
  record('overlapping-group-refusal', Boolean(overlapRefused), {
    exitCode: refused.status,
    decision: refused.json?.decision ?? null,
    stage: refused.json?.stage ?? null,
    blockerCodes: blockerCodes(refused.json),
    reportWritten: refused.json?.reportWritten ?? null,
    outputDirAbsent: !fs.existsSync(refusedDir),
  });

  // 6. Path guard (repo path + junction containment + invalid lane), overwrite refusal.
  const repoForbiddenBuild = path.join(BENCH_DIR, `.forbidden-output-${process.pid}.json`);
  const buildGuard = spawnCli(['build-split', '--dataset', 'synthetic', '--out', repoForbiddenBuild]);
  const repoForbiddenRun = path.join(BENCH_DIR, `.forbidden-report-${process.pid}`);
  const runGuard = spawnCli(['--dataset', 'synthetic', '--dry-run', '--out', repoForbiddenRun]);
  const junction = path.join(evidenceDir, 'junction-to-repo');
  let junctionCreated = false;
  let junctionRun = null;
  let junctionOutput = null;
  try {
    fs.symlinkSync(REPO_ROOT, junction, 'junction');
    junctionCreated = true;
    junctionOutput = path.join(junction, 'scripts', 'ocr-bench', `.forbidden-junction-${process.pid}`);
    junctionRun = spawnCli(['--dataset', 'synthetic', '--dry-run', '--out', junctionOutput]);
  } catch {
    junctionCreated = false;
  } finally {
    if (junctionCreated) cleanupJunction(junction);
  }
  const junctionTargetIntact = fs.existsSync(path.join(BENCH_DIR, 'run.mjs'));
  const laneRun = spawnCli(['--dataset', 'synthetic', '--dry-run'], { GOLDSETTLE_LANE: '../bad' });
  const collisionDir = path.join(evidenceDir, 'collision');
  fs.mkdirSync(collisionDir);
  fs.writeFileSync(path.join(collisionDir, 'marker.txt'), 'keep', 'utf8');
  const collisionRun = spawnCli(['--dataset', 'synthetic', '--dry-run', '--out', collisionDir]);
  const collisionMarker = fs.readFileSync(path.join(collisionDir, 'marker.txt'), 'utf8');
  const pathGuardPass = buildGuard.status === 2 && hasCode(buildGuard.json, 'OUTPUT_PATH_NOT_ALLOWED')
    && !fs.existsSync(repoForbiddenBuild)
    && runGuard.status === 2 && hasCode(runGuard.json, 'OUTPUT_PATH_NOT_ALLOWED')
    && !fs.existsSync(repoForbiddenRun)
    && junctionCreated && junctionRun && junctionRun.status === 2
    && hasCode(junctionRun.json, 'OUTPUT_PATH_NOT_ALLOWED')
    && junctionOutput && !fs.existsSync(junctionOutput)
    && junctionTargetIntact
    && laneRun.status === 2 && hasCode(laneRun.json, 'INVALID_LANE')
    && laneRun.json?.reportWritten === false
    && collisionRun.status === 2 && hasCode(collisionRun.json, 'OUTPUT_DIR_EXISTS')
    && collisionMarker === 'keep'
    && !fs.existsSync(path.join(collisionDir, 'report.json'));
  record('path-guard-and-overwrite-refusals', Boolean(pathGuardPass), {
    exitCode: buildGuard.status,
    buildSplitRepoOutBlocked: buildGuard.status === 2 && hasCode(buildGuard.json, 'OUTPUT_PATH_NOT_ALLOWED') && !fs.existsSync(repoForbiddenBuild),
    runRepoOutBlocked: runGuard.status === 2 && hasCode(runGuard.json, 'OUTPUT_PATH_NOT_ALLOWED') && !fs.existsSync(repoForbiddenRun),
    junctionCreated,
    junctionContainmentBlocked: Boolean(junctionRun && junctionRun.status === 2 && hasCode(junctionRun.json, 'OUTPUT_PATH_NOT_ALLOWED') && junctionOutput && !fs.existsSync(junctionOutput)),
    junctionTargetIntact,
    invalidLaneBlocked: laneRun.status === 2 && hasCode(laneRun.json, 'INVALID_LANE'),
    existingOutputDirBlocked: collisionRun.status === 2 && hasCode(collisionRun.json, 'OUTPUT_DIR_EXISTS') && collisionMarker === 'keep',
  });

  // 7. Self-verify refusal: output=locked path refused; failed verify writes nothing.
  const selfDir = path.join(evidenceDir, 'selfverify');
  fs.mkdirSync(selfDir);
  const lockedCopy = path.join(selfDir, 'locked-copy.json');
  fs.writeFileSync(lockedCopy, lockedText, 'utf8');
  const lockedCopyBefore = sha256Text(fs.readFileSync(lockedCopy, 'utf8'));
  const selfOut = spawnCli(['build-split', '--dataset', 'synthetic', '--verify-locked', '--split-manifest', lockedCopy, '--out', lockedCopy]);
  const lockedCopyAfter = sha256Text(fs.readFileSync(lockedCopy, 'utf8'));
  const tampered = JSON.parse(lockedText);
  tampered.splitConfig.seed = 'tampered-seed-for-failed-verify';
  const tamperedLocked = path.join(selfDir, 'tampered-locked.json');
  const tamperedText = stableStringify(tampered, 2) + '\n';
  fs.writeFileSync(tamperedLocked, tamperedText, 'utf8');
  const shouldNotWrite = path.join(selfDir, 'should-not-write.json');
  const failedVerify = spawnCli(['build-split', '--dataset', 'synthetic', '--verify-locked', '--split-manifest', tamperedLocked, '--out', shouldNotWrite]);
  const selfVerifyPass = selfOut.status === 2 && hasCode(selfOut.json, 'OUTPUT_PATH_IS_LOCKED_MANIFEST')
    && lockedCopyBefore === lockedCopyAfter
    && failedVerify.status === 2 && failedVerify.json?.decision === 'REFUSED'
    && failedVerify.json?.byteIdentical === false && failedVerify.json?.outWritten === false
    && !fs.existsSync(shouldNotWrite)
    && sha256Text(fs.readFileSync(tamperedLocked, 'utf8')) === sha256Text(tamperedText);
  record('self-verify-refusals', Boolean(selfVerifyPass), {
    exitCode: selfOut.status,
    lockedPathOutputBlocked: selfOut.status === 2 && hasCode(selfOut.json, 'OUTPUT_PATH_IS_LOCKED_MANIFEST') && lockedCopyBefore === lockedCopyAfter,
    failedVerifyWritesNothing: failedVerify.status === 2 && failedVerify.json?.byteIdentical === false && failedVerify.json?.outWritten === false && !fs.existsSync(shouldNotWrite),
  });

  // 8. Unlocked (leakage-valid but non-reproducible) scoring manifest refusal.
  const unlockedDir = path.join(evidenceDir, 'unlocked');
  fs.mkdirSync(unlockedDir);
  const unlockedPath = path.join(unlockedDir, 'unlocked-manifest.json');
  const unlocked = JSON.parse(lockedText);
  unlocked.splitConfig.seed = 'unlocked-tampered-seed';
  fs.writeFileSync(unlockedPath, stableStringify(unlocked, 2) + '\n', 'utf8');
  const unlockedLeakage = spawnCli(['check-leakage', '--dataset', 'synthetic', '--split-manifest', unlockedPath]);
  const unlockedOut = path.join(unlockedDir, 'out');
  const unlockedRun = spawnCli(['--dataset', 'synthetic', '--dry-run', '--split-manifest', unlockedPath, '--out', unlockedOut]);
  const unlockedPass = unlockedLeakage.status === 0 && unlockedLeakage.json?.decision === 'PASS'
    && unlockedRun.status === 2 && unlockedRun.json?.decision === 'REFUSED'
    && unlockedRun.json?.stage === 'split-manifest'
    && hasCode(unlockedRun.json, 'SPLIT_MANIFEST_NOT_REPRODUCIBLE')
    && unlockedRun.json?.reportWritten === false
    && !fs.existsSync(unlockedOut);
  record('unlocked-manifest-refusal', Boolean(unlockedPass), {
    exitCode: unlockedRun.status,
    leakageStillPasses: unlockedLeakage.status === 0 && unlockedLeakage.json?.decision === 'PASS',
    blockerCodes: blockerCodes(unlockedRun.json),
    stage: unlockedRun.json?.stage ?? null,
    reportWritten: unlockedRun.json?.reportWritten ?? null,
    outputDirAbsent: !fs.existsSync(unlockedOut),
  });

  const pass = checks.filter((c) => c.status === 'pass').length;
  const fail = checks.filter((c) => c.status === 'fail').length;
  const skip = checks.filter((c) => c.status === 'skip').length;
  const output = {
    schema: 'goldsettle-ocr-bench-e2e-v1',
    version: '2',
    decision: fail === 0 && skip === 0 ? 'PASS' : 'FAIL',
    synthetic: true,
    dryRun: true,
    actualModelBenchmark: false,
    evidenceDir: displayPath(evidenceDir),
    checks,
    counts: { total: checks.length, pass, fail, skip },
    limitations: [
      'Applicable E2E CLI checks only; no unit/focused/full backend tests and no actual model/GPU benchmark.',
      'Synthetic fixtures only; no real receipts, bank rules, external providers or accuracy/acceptance claims.',
      'Real/private dataset remains locked; real aggregate minimum-cell governance is not defined here and must be explicitly approved/gated.',
    ],
  };
  process.stdout.write(JSON.stringify(output, null, 2) + '\n');
  if (output.decision !== 'PASS') process.exitCode = 1;
}

main();