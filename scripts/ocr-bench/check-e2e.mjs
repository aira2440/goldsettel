#!/usr/bin/env node
// OCR-16A applicable E2E CLI checks: synthetic dry-run, manifest reproducibility and
// negative payment-group leakage refusal. No unit tests, no backend suite, no model run.
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { spawnSync } from 'node:child_process';
import {
  BENCH_DIR,
  REPO_ROOT,
  sha256Text,
} from './lib/common.mjs';

const RUN_PATH = path.join(BENCH_DIR, 'run.mjs');
const OVERLAP_FIXTURE = path.join(BENCH_DIR, 'synthetic', 'leakage-overlap.split.json');
const LOCKED_SPLIT = path.join(BENCH_DIR, 'synthetic', 'locked-split.json');

function spawnCli(args) {
  const proc = spawnSync(process.execPath, [RUN_PATH, ...args], {
    cwd: REPO_ROOT,
    encoding: 'utf8',
    maxBuffer: 32 * 1024 * 1024,
    timeout: 120000,
    windowsHide: true,
  });
  let json = null;
  try {
    json = JSON.parse(proc.stdout);
  } catch {
    json = null;
  }
  return { status: proc.status, stdout: proc.stdout, stderr: proc.stderr, json };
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
  const lockedText = fs.readFileSync(LOCKED_SPLIT, 'utf8').replace(/\r\n/g, '\n');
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
  const run1Report = fs.existsSync(run1ReportPath)
    ? JSON.parse(fs.readFileSync(run1ReportPath, 'utf8'))
    : null;
  const run1Manifest = fs.existsSync(run1ManifestPath)
    ? JSON.parse(fs.readFileSync(run1ManifestPath, 'utf8'))
    : null;
  const dryRunPass = run1.status === 0 && run1.json && run1.json.decision === 'PASS'
    && run1.json.status === 'DRY_RUN_OK'
    && run1.json.summary?.evaluator?.status === 'MEASURED'
    && run1.json.summary?.evaluator?.false_accept === 0
    && run1.json.summary?.leakageCheck?.ok === true
    && run1.json.summary?.identicalInputsTruth?.verified === true
    && run1.json.manifestReproducible?.byteIdentical === true
    && run1Report && run1Report.reportType === 'aggregate-only'
    && run1Report.privacy?.aggregateOnly === true
    && run1Manifest && run1Manifest.identityDigest === run1.json.manifestIdentityDigest;
  record('synthetic-dry-run-pass', Boolean(dryRunPass), {
    exitCode: run1.status,
    runDecision: run1.json?.decision ?? null,
    runStatus: run1.json?.status ?? null,
    evaluatorStatus: run1.json?.summary?.evaluator?.status ?? null,
    selectedSamples: run1.json?.summary?.split?.selectedSamples ?? null,
    selectedGroups: run1.json?.summary?.split?.selectedGroups ?? null,
    falseAccept: run1.json?.summary?.evaluator?.false_accept ?? null,
    aggregateOnly: run1Report?.privacy?.aggregateOnly ?? null,
    manifestReproducible: run1.json?.manifestReproducible?.byteIdentical ?? null,
    manifestIdentityDigest: run1.json?.manifestIdentityDigest ?? null,
    reportSha256: run1.json?.reportSha256 ?? null,
    manifestFileSha256: run1.json?.manifestFileSha256 ?? null,
  });

  // 3. Run-manifest identity reproducibility across two dry-runs (same config/inputs).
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

  // 4. Negative overlapping payment-group refusal (before any candidate execution/report).
  const refusedDir = path.join(evidenceDir, 'refused');
  const refused = spawnCli([
    '--dataset', 'synthetic', '--dry-run',
    '--split-manifest', OVERLAP_FIXTURE,
    '--out', refusedDir,
  ]);
  const blockerCodes = Array.isArray(refused.json?.blockers)
    ? refused.json.blockers.map((entry) => entry.code)
    : [];
  const overlapRefused = refused.status === 2 && refused.json?.decision === 'REFUSED'
    && refused.json?.stage === 'leakage'
    && refused.json?.reportWritten === false
    && blockerCodes.includes('LEAK_PAYMENT_GROUP_OVERLAP')
    && !fs.existsSync(path.join(refusedDir, 'report.json'));
  record('overlapping-group-refusal', Boolean(overlapRefused), {
    exitCode: refused.status,
    decision: refused.json?.decision ?? null,
    stage: refused.json?.stage ?? null,
    blockerCodes,
    reportWritten: refused.json?.reportWritten ?? null,
    reportAbsent: !fs.existsSync(path.join(refusedDir, 'report.json')),
  });

  const pass = checks.filter((c) => c.status === 'pass').length;
  const fail = checks.filter((c) => c.status === 'fail').length;
  const skip = checks.filter((c) => c.status === 'skip').length;
  const output = {
    schema: 'goldsettle-ocr-bench-e2e-v1',
    version: '1',
    decision: fail === 0 && skip === 0 ? 'PASS' : 'FAIL',
    synthetic: true,
    dryRun: true,
    actualModelBenchmark: false,
    evidenceDir,
    checks,
    counts: { total: checks.length, pass, fail, skip },
    limitations: [
      'Applicable E2E CLI checks only; no unit/focused/full backend tests and no actual model/GPU benchmark.',
      'Synthetic fixtures only; no real receipts, bank rules, external providers or accuracy/acceptance claims.',
    ],
  };
  process.stdout.write(JSON.stringify(output, null, 2) + '\n');
  if (output.decision !== 'PASS') process.exitCode = 1;
}

main();