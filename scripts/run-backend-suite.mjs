#!/usr/bin/env node
// V04 — full backend suite parallel lanes (revision 4.6, OWNER-DECISIONS §S + §U).
//
// Moves the intentional 120 s test DelayedModelDoesNotBlockPollingOrOwnerStatus off the
// critical path: it runs alone in lane 1 while lane 2 runs every other test, both
// concurrently as separate `dotnet test` processes. Wrapper only: no test body, filter
// coverage, gate or DisableTestParallelization is changed.
//
// Usage:
//   node scripts/run-backend-suite.mjs [--no-build] [--with-env-tools] [--report-dir <dir>]
//
//   --no-build        reuse the existing test build (default: dotnet build the test project first)
//   --with-env-tools  set GOLDSETTLE_S24_TOOLS=1 and GOLDSETTLE_TEST_RECEIPT_TOOLS=1 for both lanes
//                     so the tool-gated S24/S09 tests run instead of being skipped (requires the
//                     local tools documented in tests/README.md)
//   --report-dir      directory for lane logs, TRX files and summary.json
//                     (default <OS temp>/gs-backend-suite/<UTC stamp>-<rand>; must be outside the repo)
//
// Lanes (separate TRX result dirs, log files and V01 lane databases):
//   l1  dotnet test --no-build --filter "FullyQualifiedName~DelayedModelDoesNotBlockPollingOrOwnerStatus"
//       GOLDSETTLE_TEST_DB_LANE=l1, GOLDSETTLE_TEST_DB_RUN=<run>-l1  -> goldsettle_stage_task_<task>_l1
//   l2  dotnet test --no-build --filter "FullyQualifiedName!~DelayedModelDoesNotBlockPollingOrOwnerStatus"
//       GOLDSETTLE_TEST_DB_LANE=l2, GOLDSETTLE_TEST_DB_RUN=<run>-l2  -> goldsettle_stage_task_<task>_l2
// GOLDSETTLE_TEST_DB_TASK is passed through unchanged (default in V01: `default`).
//
// Coverage contract (E2E-V04-1): the discovered test list (`dotnet test --list-tests`, full
// suite) is compared against the union of both lane TRX files: every discovered test must
// appear exactly once, in the lane its filter selects; no test may be missing, unexpected or
// duplicated. Any mismatch, lane failure, failed test, missing TRX or build failure makes the
// runner exit non-zero.
//
// Optional V02 evidence record for the aggregate (wrap the runner call):
//   node scripts/verify.mjs record --id v04-g4-lanes-1 --card V04 --phase B -- \
//     node scripts/run-backend-suite.mjs --no-build
//
// Exit codes: 0 all tests in both lanes passed and coverage is complete; 1 lane failure,
// failed test, coverage mismatch or build failure; 2 usage/configuration refusal.
// Reports, TRX files and logs stay in the OS temp report dir, never inside the repository.
// The runner never prints GOLDSETTLE_TEST_PG and never connects to any database itself;
// V01 task databases are dropped with the documented cleanup helper command (tests/README.md).
import { spawn, spawnSync } from 'node:child_process';
import crypto from 'node:crypto';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const SCRIPT_PATH = fileURLToPath(import.meta.url);
const REPO_ROOT = path.resolve(path.dirname(SCRIPT_PATH), '..');
const TEST_PROJECT = 'tests/GoldSettle.Tests/GoldSettle.Tests.csproj';
const DELAYED_TEST = 'DelayedModelDoesNotBlockPollingOrOwnerStatus';
const SUMMARY_SCHEMA = 'goldsettle-backend-suite-v1';
const LANES = [
  { name: 'l1', lane: 'l1', filter: `FullyQualifiedName~${DELAYED_TEST}`, selects: (name) => name.includes(DELAYED_TEST) },
  { name: 'l2', lane: 'l2', filter: `FullyQualifiedName!~${DELAYED_TEST}`, selects: (name) => !name.includes(DELAYED_TEST) }
];

class CliError extends Error {
  constructor(message, exitCode = 2) {
    super(message);
    this.exitCode = exitCode;
  }
}

function usage() {
  return [
    'Usage:',
    '  node scripts/run-backend-suite.mjs [--no-build] [--with-env-tools] [--report-dir <dir>]',
    '',
    'Lane l1 runs only DelayedModelDoesNotBlockPollingOrOwnerStatus; lane l2 runs every other test.',
    'Both run concurrently as separate dotnet test processes with separate TRX dirs and V01',
    'task-database lanes (GOLDSETTLE_TEST_DB_LANE=l1/l2, GOLDSETTLE_TEST_DB_RUN=<run>-l1/-l2).',
    'Exit codes: 0 all passed and full coverage; 1 failure/mismatch; 2 usage or configuration refusal.',
    'Reports, TRX files and logs are written outside the repository (OS temp by default).'
  ].join('\n');
}

function parseArgs(argv) {
  const options = { noBuild: false, withEnvTools: false, reportDir: null, help: false };
  for (let index = 0; index < argv.length; index += 1) {
    const arg = argv[index];
    if (arg === '--help' || arg === '-h' || arg === 'help') { options.help = true; continue; }
    if (arg === '--no-build') { options.noBuild = true; continue; }
    if (arg === '--with-env-tools') { options.withEnvTools = true; continue; }
    if (arg === '--report-dir') {
      const value = argv[index + 1];
      if (!value) throw new CliError('--report-dir requires a directory');
      options.reportDir = value;
      index += 1;
      continue;
    }
    if (arg.startsWith('--report-dir=')) {
      const value = arg.slice('--report-dir='.length);
      if (!value) throw new CliError('--report-dir requires a directory');
      options.reportDir = value;
      continue;
    }
    throw new CliError(`unknown option: ${arg}\n${usage()}`);
  }
  return options;
}

function normalizeForCompare(value) {
  const resolved = path.resolve(value);
  return process.platform === 'win32' ? resolved.toLowerCase() : resolved;
}

function isInsideRepo(target) {
  const root = normalizeForCompare(REPO_ROOT);
  const candidate = normalizeForCompare(target);
  const relative = path.relative(root, candidate);
  if (relative === '') return true;
  return !relative.startsWith('..') && !path.isAbsolute(relative);
}

function compactUtcStamp(date) {
  return date.toISOString().replace(/[-:]/g, '').replace(/\.(\d{3})Z$/, '$1Z');
}

function resolveRunBase(stamp) {
  const configured = process.env.GOLDSETTLE_TEST_DB_RUN;
  if (configured && configured.trim()) {
    const value = configured.trim();
    // V01 accepts [A-Za-z0-9_.:-]{1,48}; the runner appends -l1/-l2 (3 chars).
    if (!/^[A-Za-z0-9_.:-]{1,45}$/.test(value)) {
      throw new CliError('GOLDSETTLE_TEST_DB_RUN must be 1-45 characters of [A-Za-z0-9_.:-] so the lane suffix (-l1/-l2) fits the V01 48-character run identifier limit');
    }
    return value;
  }
  return `v04-${stamp}`;
}

function laneDatabaseName(task, lane) {
  return `goldsettle_stage_task_${task}_${lane}`;
}

function laneEnv(options, runBase, lane) {
  const env = { ...process.env };
  env.GOLDSETTLE_TEST_DB_LANE = lane.lane;
  env.GOLDSETTLE_TEST_DB_RUN = `${runBase}-${lane.name}`;
  if (options.withEnvTools) {
    env.GOLDSETTLE_S24_TOOLS = '1';
    env.GOLDSETTLE_TEST_RECEIPT_TOOLS = '1';
  }
  return env;
}

function runProcess(command, args, { env = process.env, logPath, tee = false }) {
  return new Promise((resolve) => {
    const stream = fs.createWriteStream(logPath);
    const started = Date.now();
    let settled = false;
    let child;
    const finish = (result) => {
      if (settled) return;
      settled = true;
      stream.end(() => resolve({ ...result, durationMs: Date.now() - started }));
    };
    try {
      child = spawn(command, args, { cwd: REPO_ROOT, env, stdio: ['ignore', 'pipe', 'pipe'], windowsHide: true });
    } catch (error) {
      stream.write(`[V04] spawn failed: ${error.message}\n`);
      finish({ exitCode: 127, signal: null, error: error.message });
      return;
    }
    const onData = (chunk) => {
      stream.write(chunk);
      if (tee) process.stdout.write(chunk);
    };
    child.stdout.on('data', onData);
    child.stderr.on('data', onData);
    child.on('error', (error) => {
      stream.write(`[V04] spawn error: ${error.message}\n`);
      finish({ exitCode: 127, signal: null, error: error.message });
    });
    child.on('close', (code, signal) => {
      finish({ exitCode: typeof code === 'number' ? code : (signal ? 1 : 0), signal: signal || null, error: null });
    });
  });
}

function discoverTests(logPath) {
  const result = spawnSync('dotnet', ['test', TEST_PROJECT, '--nologo', '--no-build', '--list-tests'], {
    cwd: REPO_ROOT,
    env: process.env,
    encoding: 'utf8',
    maxBuffer: 64 * 1024 * 1024,
    windowsHide: true
  });
  fs.writeFileSync(logPath, `${result.stdout || ''}${result.stderr || ''}`, 'utf8');
  if (result.error) throw new CliError(`dotnet test --list-tests could not start: ${result.error.message}`, 1);
  if (result.status !== 0) throw new CliError(`dotnet test --list-tests failed (exit ${result.status}); see ${logPath}`, 1);
  const lines = String(result.stdout || '').split(/\r?\n/);
  const header = lines.findIndex((line) => line.trim() === 'The following Tests are available:');
  if (header < 0) throw new CliError(`--list-tests output has no test list header; see ${logPath}`, 1);
  const names = [];
  for (let index = header + 1; index < lines.length; index += 1) {
    const line = lines[index];
    if (line === '') continue;
    if (!line.startsWith('    ')) break;
    const name = line.slice(4);
    if (name.trim()) names.push(name);
  }
  if (names.length === 0) throw new CliError(`--list-tests reported no tests; see ${logPath}`, 1);
  return names;
}

function decodeXml(value) {
  return value
    .replace(/&#x([0-9a-fA-F]+);/g, (_, hex) => String.fromCodePoint(parseInt(hex, 16)))
    .replace(/&#(\d+);/g, (_, dec) => String.fromCodePoint(Number(dec)))
    .replace(/&lt;/g, '<')
    .replace(/&gt;/g, '>')
    .replace(/&quot;/g, '"')
    .replace(/&apos;/g, "'")
    .replace(/&amp;/g, '&');
}

function attribute(attrs, name) {
  const match = new RegExp(`(?:^|\\s)${name}="([^"]*)"`).exec(attrs);
  return match ? match[1] : null;
}

function parseTrx(text) {
  const results = [];
  const resultTag = /<UnitTestResult\b([^>]*)>/g;
  let match;
  while ((match = resultTag.exec(text)) !== null) {
    const attrs = match[1];
    const name = attribute(attrs, 'testName');
    const outcome = attribute(attrs, 'outcome');
    if (name !== null && outcome !== null) results.push({ name: decodeXml(name), outcome });
  }
  let counters = null;
  const counterMatch = /<Counters\b([^>]*)\/?>/.exec(text);
  if (counterMatch) {
    counters = {};
    const attrRe = /(\w+)="([^"]*)"/g;
    let attr;
    while ((attr = attrRe.exec(counterMatch[1])) !== null) {
      const parsed = Number(attr[2]);
      if (Number.isFinite(parsed)) counters[attr[1]] = parsed;
    }
  }
  return { results, counters };
}

function classifyOutcome(outcome) {
  if (outcome === 'Passed' || outcome === 'Warning') return 'passed';
  if (outcome === 'NotExecuted' || outcome === 'Skipped') return 'skipped';
  return 'failed';
}

function analyzeLane(lane, expectedNames, execution, trxPath, logPath, database) {
  const entry = {
    lane: lane.name,
    filter: lane.filter,
    database,
    runId: execution.runId,
    exitCode: execution.exitCode,
    signal: execution.signal,
    durationMs: execution.durationMs,
    error: execution.error,
    trx: trxPath,
    log: logPath,
    trxPresent: false,
    counts: { total: 0, passed: 0, failed: 0, skipped: 0 },
    counters: null,
    counterConsistent: null,
    failedTests: [],
    missing: expectedNames.slice(),
    unexpected: [],
    duplicates: [],
    names: []
  };
  if (!fs.existsSync(trxPath)) return entry;
  entry.trxPresent = true;
  const parsed = parseTrx(fs.readFileSync(trxPath, 'utf8'));
  entry.counters = parsed.counters;
  const expected = new Set(expectedNames);
  const seen = new Map();
  const duplicates = [];
  for (const item of parsed.results) {
    if (seen.has(item.name)) duplicates.push(item.name);
    else seen.set(item.name, item.outcome);
  }
  entry.names = [...seen.keys()];
  entry.missing = expectedNames.filter((name) => !seen.has(name));
  entry.unexpected = entry.names.filter((name) => !expected.has(name));
  entry.duplicates = duplicates;
  for (const item of parsed.results) {
    const kind = classifyOutcome(item.outcome);
    entry.counts.total += 1;
    entry.counts[kind] += 1;
    if (kind === 'failed') entry.failedTests.push(item.name);
  }
  // TRX <Counters total=...> = all result rows (passed + failed + not executed);
  // passed/failed compare directly; executed = passed + failed.
  entry.counterConsistent = parsed.counters
    ? parsed.counters.total === entry.counts.total
      && parsed.counters.passed === entry.counts.passed
      && parsed.counters.failed === entry.counts.failed
      && (parsed.counters.executed === undefined || parsed.counters.executed === entry.counts.passed + entry.counts.failed)
    : null;
  return entry;
}

function listNames(names, limit = 20) {
  if (names.length <= limit) return names.join(', ');
  return `${names.slice(0, limit).join(', ')}, ... (+${names.length - limit} more)`;
}

async function main() {
  const options = parseArgs(process.argv.slice(2));
  if (options.help) {
    console.log(usage());
    return 0;
  }
  const startedAt = new Date();
  const stamp = compactUtcStamp(startedAt);
  const runBase = resolveRunBase(stamp);
  const task = process.env.GOLDSETTLE_TEST_DB_TASK || 'default';
  const reportDir = options.reportDir
    ? path.resolve(options.reportDir)
    : path.join(os.tmpdir(), 'gs-backend-suite', `${stamp}-${crypto.randomBytes(2).toString('hex')}`);
  if (isInsideRepo(reportDir)) throw new CliError(`refusing to write reports inside the repository: ${reportDir}`);
  fs.mkdirSync(reportDir, { recursive: true });

  const summaryPath = path.join(reportDir, 'summary.json');
  const summary = {
    schema: SUMMARY_SCHEMA,
    startedAt: startedAt.toISOString(),
    finishedAt: null,
    durationMs: null,
    runBase,
    task,
    withEnvTools: options.withEnvTools,
    reportDir,
    testProject: TEST_PROJECT,
    delayedTest: DELAYED_TEST,
    build: null,
    discovered: null,
    lanes: [],
    merged: null,
    coverage: null,
    result: 'failed',
    exitCode: 1
  };
  const writeSummary = () => {
    summary.finishedAt = new Date().toISOString();
    summary.durationMs = Date.now() - startedAt.getTime();
    fs.writeFileSync(summaryPath, `${JSON.stringify(summary, null, 2)}\n`, 'utf8');
  };

  console.log(`[V04] start ${summary.startedAt} runBase=${runBase} task=${task} withEnvTools=${options.withEnvTools}`);
  console.log(`[V04] expected lane databases: ${LANES.map((lane) => `${lane.name}=${laneDatabaseName(task, lane.lane)}`).join(' ')}`);
  console.log(`[V04] reportDir ${reportDir}`);
  if (!process.env.GOLDSETTLE_TEST_PG) {
    console.log('[V04] warning: GOLDSETTLE_TEST_PG is not set; StageFact tests will be skipped.');
  } else {
    console.log('[V04] GOLDSETTLE_TEST_PG is set (value not printed).');
  }
  if (!/^[a-z0-9_]+$/.test(task)) {
    console.log(`[V04] warning: GOLDSETTLE_TEST_DB_TASK '${task}' is not lowercase [a-z0-9_]+; V01 name guards will refuse the task databases.`);
  }

  if (!options.noBuild) {
    const buildLog = path.join(reportDir, 'build.log');
    console.log('[V04] build start');
    const build = await runProcess('dotnet', ['build', TEST_PROJECT, '--nologo'], { logPath: buildLog, tee: true });
    summary.build = { skipped: false, exitCode: build.exitCode, durationMs: build.durationMs, log: buildLog };
    if (build.exitCode !== 0) {
      summary.result = 'build-failed';
      summary.exitCode = 1;
      writeSummary();
      console.log(`[V04] build failed exit=${build.exitCode} durationMs=${build.durationMs} log=${buildLog}`);
      console.log(`[V04] summary ${summaryPath}`);
      console.log(`[V04] result=build-failed exitCode=1`);
      return 1;
    }
    console.log(`[V04] build ok exit=0 durationMs=${build.durationMs}`);
  } else {
    summary.build = { skipped: true, exitCode: null, durationMs: 0, log: null };
    console.log('[V04] build skipped (--no-build)');
  }

  // Discovery: the full-suite test list is the reference for the coverage contract.
  const discoveryLog = path.join(reportDir, 'discovery.log');
  const discovered = discoverTests(discoveryLog);
  const expectedByLane = LANES.map((lane) => discovered.filter((name) => lane.selects(name)));
  const expectedNames = new Set(discovered);
  if (expectedNames.size !== discovered.length) {
    const dups = discovered.filter((name, index) => discovered.indexOf(name) !== index);
    throw new CliError(`--list-tests reported duplicate test names: ${listNames([...new Set(dups)])}`, 1);
  }
  if (expectedByLane[0].length === 0) {
    throw new CliError(`the delayed test ${DELAYED_TEST} was not discovered; lane 1 would run no tests`, 1);
  }
  summary.discovered = {
    count: discovered.length,
    listLog: discoveryLog,
    lane1Expected: expectedByLane[0].length,
    lane2Expected: expectedByLane[1].length
  };
  console.log(`[V04] discovered ${discovered.length} tests (lane l1 expected=${expectedByLane[0].length}, lane l2 expected=${expectedByLane[1].length})`);

  // Start both lanes concurrently.
  const lanePromises = LANES.map((lane, laneIndex) => {
    const laneDir = path.join(reportDir, `lane${laneIndex + 1}`);
    fs.mkdirSync(laneDir, { recursive: true });
    const trxPath = path.join(laneDir, 'result.trx');
    const logPath = path.join(reportDir, `lane${lane.name}.log`);
    const env = laneEnv(options, runBase, lane);
    const args = [
      'test', TEST_PROJECT, '--nologo', '--no-build',
      '--filter', lane.filter,
      '--results-directory', laneDir,
      '--logger', 'trx;LogFileName=result.trx'
    ];
    console.log(`[V04] ${lane.name} start filter="${lane.filter}" db=${laneDatabaseName(task, lane.lane)} run=${env.GOLDSETTLE_TEST_DB_RUN}`);
    return runProcess('dotnet', args, { env, logPath })
      .then((execution) => ({ lane, laneIndex, laneDir, trxPath, logPath, execution, env }));
  });

  const rawResults = await Promise.all(lanePromises);
  const lanes = rawResults.map((item) => {
    const entry = analyzeLane(item.lane, expectedByLane[item.laneIndex], { ...item.execution, runId: item.env.GOLDSETTLE_TEST_DB_RUN }, item.trxPath, item.logPath, laneDatabaseName(task, item.lane.lane));
    console.log(`[V04] ${item.lane.name} exit=${entry.exitCode} durationMs=${entry.durationMs} trx=${entry.trxPresent ? 'present' : 'MISSING'} tests=${entry.counts.total} passed=${entry.counts.passed} failed=${entry.counts.failed} skipped=${entry.counts.skipped}`);
    return entry;
  });
  summary.lanes = lanes;

  const merged = { total: 0, passed: 0, failed: 0, skipped: 0 };
  for (const lane of lanes) {
    merged.total += lane.counts.total;
    merged.passed += lane.counts.passed;
    merged.failed += lane.counts.failed;
    merged.skipped += lane.counts.skipped;
  }
  summary.merged = merged;

  const lane2Names = new Set(lanes[1].names);
  const crossLaneDuplicates = lanes[0].names.filter((name) => lane2Names.has(name));
  const missing = [...new Set(lanes.flatMap((lane) => lane.missing))];
  const unexpected = [...new Set(lanes.flatMap((lane) => lane.unexpected))];
  const duplicates = [...new Set(lanes.flatMap((lane) => lane.duplicates))];
  const failedTests = lanes.flatMap((lane) => lane.failedTests);
  const countersOk = lanes.every((lane) => lane.counterConsistent !== false);
  const coverageOk = missing.length === 0
    && unexpected.length === 0
    && duplicates.length === 0
    && crossLaneDuplicates.length === 0
    && merged.total === discovered.length
    && lanes[0].counts.total === expectedByLane[0].length
    && lanes[1].counts.total === expectedByLane[1].length
    && lanes.every((lane) => lane.trxPresent)
    && lanes.every((lane) => lane.unexpected.length === 0 && lane.missing.length === 0 && lane.duplicates.length === 0);
  summary.coverage = {
    ok: coverageOk && countersOk,
    missing: missing.slice(0, 50),
    unexpected: unexpected.slice(0, 50),
    duplicates: duplicates.slice(0, 50),
    crossLaneDuplicates: crossLaneDuplicates.slice(0, 50),
    countersConsistent: countersOk
  };
  summary.failedTests = failedTests.slice(0, 50);

  const lanesPass = lanes.every((lane) => lane.exitCode === 0 && lane.trxPresent && !lane.error);
  const passed = lanesPass && coverageOk && countersOk && merged.failed === 0 && failedTests.length === 0;
  summary.result = passed ? 'passed' : 'failed';
  summary.exitCode = passed ? 0 : 1;
  writeSummary();

  console.log(`[V04] merged total=${merged.total} passed=${merged.passed} failed=${merged.failed} skipped=${merged.skipped} (discovered=${discovered.length})`);
  console.log(`[V04] coverage ${coverageOk && countersOk ? 'ok' : 'FAILED'} missing=${missing.length} unexpected=${unexpected.length} duplicates=${duplicates.length} crossLaneDuplicates=${crossLaneDuplicates.length} countersConsistent=${countersOk}`);
  if (missing.length) console.log(`[V04] missing tests: ${listNames(missing)}`);
  if (unexpected.length) console.log(`[V04] unexpected tests: ${listNames(unexpected)}`);
  if (duplicates.length) console.log(`[V04] duplicate tests: ${listNames(duplicates)}`);
  if (crossLaneDuplicates.length) console.log(`[V04] cross-lane duplicate tests: ${listNames(crossLaneDuplicates)}`);
  if (failedTests.length) console.log(`[V04] failed tests (${failedTests.length}): ${listNames(failedTests)}`);
  console.log(`[V04] durationMs=${summary.durationMs}`);
  console.log(`[V04] summary ${summaryPath}`);
  console.log(`[V04] result=${summary.result} exitCode=${summary.exitCode}`);
  return summary.exitCode;
}

try {
  const code = await main();
  process.exitCode = typeof code === 'number' ? code : 0;
} catch (error) {
  if (error instanceof CliError) {
    console.error(`run-backend-suite: ${error.message}`);
    process.exitCode = error.exitCode;
  } else {
    console.error(`run-backend-suite: ${error.stack || error.message}`);
    process.exitCode = 2;
  }
}
