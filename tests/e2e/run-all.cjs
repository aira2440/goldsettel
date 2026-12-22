'use strict';
// Runs every tests/e2e/NN-*.cjs scenario file, prints PASS/FAIL lines and writes a
// summary report (test counts + two separate coverage tracks) to the OS temp dir.
// Exit code 1 when any scenario fails.
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { spawnSync } = require('node:child_process');

const E2E_DIR = __dirname;
const REPO_ROOT = path.resolve(E2E_DIR, '..', '..');
const MANIFEST = require('./manifest.cjs');
const SCENARIO_TOTAL = 42;

function pct(part, whole) {
  if (!whole) return 0;
  return Math.round((part / whole) * 1000) / 10;
}

function manifestKey(entry) {
  const name = entry.name instanceof RegExp
    ? entry.name.source
    : String(entry.name ?? '').replace(/\s+/g, ' ').trim();
  return `${entry.screen}|${name}`;
}

const files = fs.readdirSync(E2E_DIR)
  .filter(name => /^\d{2}-.+\.cjs$/.test(name))
  .sort();
if (files.length === 0) {
  console.error('No scenario files (NN-*.cjs) found in tests/e2e/.');
  process.exit(1);
}

const realEnabled = process.env.GOLDSETTLE_E2E_REAL === '1' && Boolean(process.env.GOLDSETTLE_TEST_PANEL);
const resultsDir = fs.mkdtempSync(path.join(os.tmpdir(), 'gs-e2e-results-'));
const runs = [];

for (const file of files) {
  if (file.startsWith('14-') && !realEnabled) {
    console.log(`SKIP ${file} (set GOLDSETTLE_E2E_REAL=1 and GOLDSETTLE_TEST_PANEL to run the real-panel smoke)`);
    runs.push({ file, status: 'skipped', ms: 0 });
    continue;
  }
  const started = Date.now();
  const child = spawnSync(process.execPath, [path.join(E2E_DIR, file)], {
    cwd: REPO_ROOT,
    env: { ...process.env, GOLDSETTLE_E2E_RESULTS: resultsDir },
    encoding: 'utf8',
    stdio: ['ignore', 'pipe', 'pipe']
  });
  const ms = Date.now() - started;
  const output = `${child.stdout || ''}${child.stderr || ''}`.trim();
  if (output) console.log(output.split(/\r?\n/).map(line => `  [${file}] ${line}`).join('\n'));
  const ok = child.status === 0;
  console.log(`${ok ? 'PASS' : 'FAIL'} ${file} (${ms}ms)`);
  runs.push({ file, status: ok ? 'pass' : 'fail', ms, exitCode: child.status });
}

const results = [];
for (const name of fs.readdirSync(resultsDir).filter(file => file.endsWith('.json')).sort()) {
  try {
    results.push(JSON.parse(fs.readFileSync(path.join(resultsDir, name), 'utf8')));
  } catch {}
}
fs.rmSync(resultsDir, { recursive: true, force: true });

const passedTests = new Set();
const matchedKeys = new Set();
const screens = new Set();
const scenarioIds = new Set();
for (const result of results) {
  for (const testName of result.tests || []) passedTests.add(`${result.file}#${testName}`);
  for (const key of result.matched || []) matchedKeys.add(key);
  for (const id of result.screens || []) screens.add(id);
  for (const id of result.scenarios || []) scenarioIds.add(id);
}

const activeEntries = MANIFEST.filter(entry => entry.kind !== 'absent');
const absentEntries = MANIFEST.filter(entry => entry.kind === 'absent');
const exercised = activeEntries.filter(entry => passedTests.has(entry.test));
const matched = activeEntries.filter(entry => matchedKeys.has(manifestKey(entry)));

// Two independent coverage tracks (plan §3.2): never merged into one number.
const uiControls = {
  manifestTotal: activeEntries.length,
  matched: matched.length,
  exercised: exercised.length,
  percent: pct(exercised.length, activeEntries.length),
  screens: screens.size,
  ignores: (MANIFEST.IGNORES || []).length,
  absentContracts: absentEntries.length
};
const businessScenarios = {
  planned: SCENARIO_TOTAL,
  passed: scenarioIds.size,
  percent: pct(scenarioIds.size, SCENARIO_TOTAL),
  perFile: Object.fromEntries(results.map(result => [result.file, result.scenarios || []]))
};

const failed = runs.some(run => run.status === 'fail');
const report = {
  generatedAt: new Date().toISOString(),
  ok: !failed,
  files: runs,
  tests: { passed: results.reduce((sum, result) => sum + (result.tests || []).length, 0) },
  uiControls,
  businessScenarios
};
const reportFile = path.join(os.tmpdir(), `gs-e2e-report-${Date.now()}.json`);
fs.writeFileSync(reportFile, JSON.stringify(report, null, 2));

console.log(`ui-control coverage: ${uiControls.exercised}/${uiControls.manifestTotal} (${uiControls.percent}%) · screens: ${uiControls.screens}`);
console.log(`business-scenario coverage: ${businessScenarios.passed}/${businessScenarios.planned} (${businessScenarios.percent}%)`);
console.log(`report: ${reportFile}`);
if (failed) process.exitCode = 1;
