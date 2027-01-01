'use strict';
// V03 — L3-real round runner.
//
// Runs the unchanged tests/e2e-real/[0-9][0-9]-*.cjs scripts against one published
// panel per round and one template fixture per (lane, fixture variant) actually
// required by the scripts assigned to that lane. Every script receives its own
// database cloned from the matching template (CREATE DATABASE ... TEMPLATE) and its
// own copy of the template fixture directory (config.json/fixture.json paths, port
// and database rewritten; PostgreSQL state, store.json, activation marker and the
// D01U FakeKimia journal stay byte-identical to the template).
//
// Never touches goldsettle_stage_local, V01 task databases, existing disposable
// leftovers or non-round databases. GOLDSETTLE_TEST_PG is never printed or written.
const { spawn, spawnSync } = require('node:child_process');
const crypto = require('node:crypto');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const h = require('./lib/harness.cjs');
const seed = require('./lib/seed.cjs');

const REPO_ROOT = seed.REPO_ROOT;
const SCRIPTS_DIR = __dirname;
const REPORT_DEFAULT = path.join(os.tmpdir(), 'gs-e2e-real-reports');
const ROUND_PREFIX = 'goldsettle_stage_v03_';
const SCHEMA = 'goldsettle-e2e-real-round-v1';

const FLAG_KEYS = [
  'GOLDSETTLE_REAL_E2E_SUPPORT',
  'GOLDSETTLE_REAL_E2E_ACCOUNTANT',
  'GOLDSETTLE_REAL_E2E_UXC5',
  'GOLDSETTLE_REAL_E2E_D01U',
  'GOLDSETTLE_REAL_E2E_C11U3_CONFLICT',
  'GOLDSETTLE_REAL_E2E_D05U',
  'GOLDSETTLE_REAL_E2E_D07U',
  'GOLDSETTLE_REAL_E2E_D06AU'
];

const VARIANTS = {
  default: { key: 'def', flags: {} },
  support: { key: 'sup', flags: { GOLDSETTLE_REAL_E2E_SUPPORT: '1' } },
  accountant: { key: 'acc', flags: { GOLDSETTLE_REAL_E2E_ACCOUNTANT: '1' } },
  uxc5: { key: 'uxc5', flags: { GOLDSETTLE_REAL_E2E_UXC5: '1' } },
  d01u_accountant: { key: 'd01uacc', flags: { GOLDSETTLE_REAL_E2E_D01U: '1', GOLDSETTLE_REAL_E2E_ACCOUNTANT: '1' } },
  support_accountant: { key: 'supacc', flags: { GOLDSETTLE_REAL_E2E_SUPPORT: '1', GOLDSETTLE_REAL_E2E_ACCOUNTANT: '1' } },
  c11u3: { key: 'c11u3', flags: { GOLDSETTLE_REAL_E2E_C11U3_CONFLICT: '1' } },
  support_accountant_c11u3: { key: 'supacc_c11u3', flags: { GOLDSETTLE_REAL_E2E_SUPPORT: '1', GOLDSETTLE_REAL_E2E_ACCOUNTANT: '1', GOLDSETTLE_REAL_E2E_C11U3_CONFLICT: '1' } },
  d05u: { key: 'd05u', flags: { GOLDSETTLE_REAL_E2E_D05U: '1' } },
  d07u: { key: 'd07u', flags: { GOLDSETTLE_REAL_E2E_D07U: '1', GOLDSETTLE_REAL_E2E_SUPPORT: '1', GOLDSETTLE_REAL_E2E_ACCOUNTANT: '1' } },
  d06au: { key: 'd06au', flags: { GOLDSETTLE_REAL_E2E_D06AU: '1', GOLDSETTLE_REAL_E2E_SUPPORT: '1', GOLDSETTLE_REAL_E2E_ACCOUNTANT: '1' } }
};

const SCRIPT_VARIANTS = {
  '01': 'default',
  '04': 'd05u',
  '15': 'd01u_accountant',
  '20': 'default',
  '21': 'default',
  '22': 'default',
  '23': 'default',
  '30': 'support',
  '31': 'default',
  '32': 'default',
  '33': 'accountant',
  '34': 'uxc5',
  '40': 'c11u3',
  '41': 'default',
  '42': 'support_accountant',
  '45': 'support_accountant_c11u3',
  '46': 'support_accountant',
  '49': 'd07u',
  '51': 'd06au'
};

class CliError extends Error {
  constructor(message) {
    super(message);
    this.code = 2;
  }
}

function delay(ms) {
  return new Promise(resolve => setTimeout(resolve, ms));
}

function redact(text) {
  let value = String(text ?? '');
  const pg = process.env.GOLDSETTLE_TEST_PG;
  if (pg) value = value.split(pg).join('<redacted>');
  return value
    .replace(/((?:Password|Pwd|Passwd)\s*=\s*)[^;'"\s]+/gi, '$1<redacted>')
    .replace(/(Bearer\s+)[A-Za-z0-9._-]+/g, '$1<redacted>');
}

function usage() {
  return [
    'Usage:',
    '  node tests/e2e-real/run-round.cjs --scripts 01,15,... [--lanes 1|2] [--report-dir <dir>] [--stop-on-fail]',
    '  node tests/e2e-real/run-round.cjs --all [--lanes 1|2] [--report-dir <dir>] [--stop-on-fail]',
    '  node tests/e2e-real/run-round.cjs --cleanup-round <round-summary.json>'
  ].join('\n');
}

function listScripts() {
  return fs.readdirSync(SCRIPTS_DIR)
    .filter(name => /^\d\d-.*\.cjs$/.test(name))
    .sort()
    .map(name => ({ id: name.slice(0, 2), file: name, path: path.join(SCRIPTS_DIR, name) }));
}

function parseArgs(argv) {
  const args = {
    scripts: null,
    all: false,
    lanes: 1,
    reportDir: REPORT_DEFAULT,
    stopOnFail: false,
    cleanupRound: null
  };
  for (let index = 0; index < argv.length; index += 1) {
    const token = argv[index];
    if (token === '--help' || token === '-h') {
      args.help = true;
    } else if (token === '--all') {
      args.all = true;
    } else if (token === '--stop-on-fail') {
      args.stopOnFail = true;
    } else if (token === '--scripts' || token === '--lanes' || token === '--report-dir' || token === '--cleanup-round') {
      if (index + 1 >= argv.length) throw new CliError(`missing value for ${token}`);
      const value = argv[++index];
      if (token === '--scripts') args.scripts = value;
      else if (token === '--lanes') {
        if (!/^[12]$/.test(value)) throw new CliError('--lanes must be 1 or 2');
        args.lanes = Number(value);
      } else if (token === '--report-dir') args.reportDir = value;
      else args.cleanupRound = value;
    } else {
      throw new CliError(`unknown option: ${token}`);
    }
  }
  if (args.help) return args;
  if (args.cleanupRound) {
    args.reportDir = path.resolve(args.reportDir);
    return args;
  }
  if (args.all && args.scripts !== null) throw new CliError('use either --all or --scripts, not both');
  if (!args.all && args.scripts === null) throw new CliError('select scripts with --scripts or --all');
  args.reportDir = path.resolve(args.reportDir);
  const relative = path.relative(REPO_ROOT, args.reportDir);
  if (relative === '' || (!relative.startsWith('..') && !path.isAbsolute(relative))) {
    throw new CliError('--report-dir must be outside the repository');
  }
  return args;
}

function normalizeSelection(args) {
  if (!process.env.GOLDSETTLE_TEST_PG) {
    throw new CliError('GOLDSETTLE_TEST_PG must be set to a disposable PostgreSQL server with CREATE DATABASE access.');
  }
  const database = (process.env.GOLDSETTLE_TEST_PG.match(/(?:^|;)\s*Database\s*=\s*([^;]*)/i) || [])[1];
  if (database && database.trim().toLowerCase() === 'goldsettle_stage_local') {
    throw new CliError('refusing GOLDSETTLE_TEST_PG pointing at goldsettle_stage_local (the application database).');
  }
  const discovered = listScripts();
  const byId = new Map(discovered.map(script => [script.id, script]));
  let scripts;
  if (args.all) {
    scripts = discovered;
  } else {
    const tokens = args.scripts.split(',').map(item => item.trim()).filter(Boolean);
    if (!tokens.length) throw new CliError('--scripts is empty');
    const seen = new Set();
    scripts = tokens.map(token => {
      if (!/^\d{1,2}$/.test(token)) throw new CliError(`invalid script selector: ${token}`);
      const id = token.padStart(2, '0');
      if (seen.has(id)) throw new CliError(`duplicate script selector: ${id}`);
      seen.add(id);
      if (!byId.has(id)) throw new CliError(`script not found: ${id}`);
      return byId.get(id);
    });
  }
  for (const script of scripts) {
    const variant = SCRIPT_VARIANTS[script.id];
    if (!variant) throw new CliError(`no fixture variant mapping for script ${script.id}; update run-round.cjs before running it`);
    const text = fs.readFileSync(script.path, 'utf8');
    const foundFlags = FLAG_KEYS.filter(key => new RegExp(`\\b${key}\\b`).test(text)).sort();
    const expectedFlags = Object.keys(VARIANTS[variant].flags).sort();
    if (JSON.stringify(foundFlags) !== JSON.stringify(expectedFlags)) {
      throw new CliError(`fixture flag mismatch for ${script.file}: expected [${expectedFlags.join(', ')}], script mentions [${foundFlags.join(', ')}]`);
    }
  }
  return scripts;
}

function makeRoundId() {
  const stamp = new Date().toISOString().replace(/[-:]/g, '').replace(/\.\d+Z$/, 'z').toLowerCase();
  return stamp + crypto.randomBytes(2).toString('hex');
}

function replaceJsonStringField(text, field, value, label) {
  const pattern = new RegExp(`("${field}"\\s*:\\s*)"((?:[^"\\\\]|\\\\.)*)"`);
  if (!pattern.test(text)) throw new Error(`fixture config has no ${field} field${label ? ` (${label})` : ''}`);
  return text.replace(pattern, (_, prefix) => `${prefix}${JSON.stringify(value)}`);
}

function rewriteConfigText(text, dataPath, database, port, templateDatabase) {
  // Do NOT JSON.parse/stringify config.json: it contains channelId values above
  // Number.MAX_SAFE_INTEGER (for example 9223372036854775795). Round-tripping through
  // JavaScript numbers corrupts them and the real panel refuses the config. Rewrite
  // only the three fields owned by the per-script clone and keep everything else raw.
  const connectionPattern = /("storeConnection"\s*:\s*)"((?:[^"\\]|\\.)*)"/;
  const match = text.match(connectionPattern);
  if (!match) throw new Error('fixture config has no storeConnection field');
  const originalConnection = JSON.parse(`"${match[2]}"`);
  const connection = String(originalConnection).replace(/(^|;)\s*Database\s*=\s*[^;]*/i, `$1Database=${database}`);
  if (!connection.includes(`Database=${database}`) || connection.includes(templateDatabase)) {
    throw new Error('could not rewrite the database name in the fixture config');
  }
  let rewritten = text.replace(connectionPattern, (_, prefix) => `${prefix}${JSON.stringify(connection)}`);
  rewritten = replaceJsonStringField(rewritten, 'dataPath', dataPath);
  const panelPattern = /("panel"\s*:\s*\{)([^{}]*?)(\})/;
  const panelMatch = rewritten.match(panelPattern);
  if (!panelMatch) throw new Error('fixture config has no panel object');
  const portPattern = /("port"\s*:\s*)\d+/;
  if (!portPattern.test(panelMatch[2])) throw new Error('fixture config panel has no port field');
  rewritten = rewritten.replace(panelPattern, (_, open, body, close) => open + body.replace(portPattern, `$1${port}`) + close);
  JSON.parse(rewritten); // syntax check only; never write the parsed object back
  return rewritten;
}

function copyTemplateToScript(template, script) {
  fs.mkdirSync(script.fixtureDir, { recursive: true });
  fs.cpSync(template.root, script.fixtureDir, { recursive: true });
  const fixturePath = path.join(script.fixtureDir, 'fixture.json');
  const manifest = JSON.parse(fs.readFileSync(fixturePath, 'utf8'));
  const dataPath = path.join(script.fixtureDir, 'data');
  manifest.root = script.fixtureDir;
  manifest.configPath = path.join(script.fixtureDir, 'config.json');
  manifest.dataPath = dataPath;
  manifest.snapshotPath = path.join(dataPath, 'store.json');
  manifest.panelPort = script.port;
  manifest.database = script.dbName;
  fs.writeFileSync(fixturePath, JSON.stringify(manifest, null, 2));

  const configText = fs.readFileSync(manifest.configPath, 'utf8');
  const rewritten = rewriteConfigText(configText, dataPath, script.dbName, script.port, template.dbName);
  fs.writeFileSync(manifest.configPath, rewritten);
  return manifest;
}

function verifyTemplateManifest(manifest, template) {
  const flags = VARIANTS[template.variant].flags;
  const expectSupport = Boolean(flags.GOLDSETTLE_REAL_E2E_SUPPORT);
  const expectAccountant = Boolean(flags.GOLDSETTLE_REAL_E2E_ACCOUNTANT);
  const expectUxc5 = Boolean(flags.GOLDSETTLE_REAL_E2E_UXC5);
  const expectD01u = Boolean(flags.GOLDSETTLE_REAL_E2E_D01U);
  const expectC11u3 = Boolean(flags.GOLDSETTLE_REAL_E2E_C11U3_CONFLICT);
  const expectD05u = Boolean(flags.GOLDSETTLE_REAL_E2E_D05U);
  const expectD06au = Boolean(flags.GOLDSETTLE_REAL_E2E_D06AU);
  if (manifest.database !== template.dbName) throw new Error(`template database mismatch for ${template.variant}`);
  if (path.resolve(manifest.root) !== path.resolve(template.root)) throw new Error(`template root mismatch for ${template.variant}`);
  if (Number(manifest.panelPort) !== template.port) throw new Error(`template port mismatch for ${template.variant}`);
  if (Boolean(manifest.supportToken) !== expectSupport) throw new Error(`template support flag mismatch for ${template.variant}`);
  if (Boolean(manifest.accountantToken) !== expectAccountant) throw new Error(`template accountant flag mismatch for ${template.variant}`);
  if (Boolean(manifest.uxc5) !== expectUxc5) throw new Error(`template uxc5 flag mismatch for ${template.variant}`);
  if (Boolean(manifest.d01u) !== expectD01u) throw new Error(`template d01u flag mismatch for ${template.variant}`);
  if (Boolean(manifest.c11u3) !== expectC11u3) throw new Error(`template c11u3 flag mismatch for ${template.variant}`);
  if (Boolean(manifest.d05u) !== expectD05u) throw new Error(`template d05u flag mismatch for ${template.variant}`);
  if (Boolean(manifest.d06au) !== expectD06au) throw new Error(`template d06au flag mismatch for ${template.variant}`);
  if (expectD01u && !fs.existsSync(path.join(manifest.dataPath, 'KIMIA-FAKE-S13', 'journal.json'))) {
    throw new Error('template D01U FakeKimia journal is missing');
  }
  if (expectD05u && !fs.existsSync(path.join(manifest.dataPath, 'KIMIA-FAKE-S13', 'journal.json'))) {
    throw new Error('template D05U FakeKimia journal is missing');
  }
  return manifest;
}

function templateEnvironment(template) {
  const env = { ...process.env };
  for (const key of FLAG_KEYS) delete env[key];
  for (const key of [
    'GOLDSETTLE_REAL_E2E_FIXTURE', 'GOLDSETTLE_REAL_E2E_PANEL_DIR', 'GOLDSETTLE_REAL_E2E_HOST',
    'GOLDSETTLE_REAL_E2E_CLEANUP', 'GOLDSETTLE_REAL_E2E_DATABASE', 'GOLDSETTLE_REAL_E2E_DB_PLAN',
    'GOLDSETTLE_REAL_E2E_DB_RESULT', 'GOLDSETTLE_REAL_E2E_NO_BUILD', 'GOLDSETTLE_E2E_REAL_REPORT_DIR'
  ]) delete env[key];
  Object.assign(env, VARIANTS[template.variant].flags);
  env.GOLDSETTLE_REAL_E2E_DATABASE = template.dbName;
  env.GOLDSETTLE_REAL_E2E_NO_BUILD = '1';
  return env;
}

function databasePlanEnvironment() {
  const env = { ...process.env };
  for (const key of FLAG_KEYS) delete env[key];
  for (const key of [
    'GOLDSETTLE_REAL_E2E_FIXTURE', 'GOLDSETTLE_REAL_E2E_PANEL_DIR', 'GOLDSETTLE_REAL_E2E_HOST',
    'GOLDSETTLE_REAL_E2E_CLEANUP', 'GOLDSETTLE_REAL_E2E_DATABASE', 'GOLDSETTLE_REAL_E2E_DB_PLAN',
    'GOLDSETTLE_REAL_E2E_DB_RESULT'
  ]) delete env[key];
  env.GOLDSETTLE_REAL_E2E_NO_BUILD = '1';
  return env;
}

function executeDatabasePlan(directory, label, roundPrefix, operations) {
  fs.mkdirSync(directory, { recursive: true });
  const token = crypto.randomBytes(4).toString('hex');
  const planPath = path.join(directory, `db-plan-${label}-${token}.json`);
  const resultPath = path.join(directory, `db-result-${label}-${token}.json`);
  fs.writeFileSync(planPath, JSON.stringify({ roundPrefix, operations }, null, 2));
  let spawnResult = null;
  let spawnError = null;
  try {
    spawnResult = seed.runRoundDatabasePlan(planPath, resultPath, { env: databasePlanEnvironment(), noBuild: true });
  } catch (error) {
    spawnError = redact(error.message);
  }
  let result = null;
  let resultError = null;
  if (fs.existsSync(resultPath)) {
    try { result = JSON.parse(fs.readFileSync(resultPath, 'utf8')); }
    catch (error) { resultError = redact(error.message); }
  } else if (!spawnError) {
    resultError = 'database plan produced no result JSON';
  }
  return {
    exitCode: spawnResult ? spawnResult.status : null,
    result,
    resultError,
    spawnError,
    stdout: redact(spawnResult ? spawnResult.stdout || '' : ''),
    stderr: redact(spawnResult ? spawnResult.stderr || '' : '')
  };
}

function readScriptReport(script) {
  if (!fs.existsSync(script.reportDir)) return null;
  const files = fs.readdirSync(script.reportDir)
    .filter(name => name.endsWith('.json'))
    .map(name => ({ name, full: path.join(script.reportDir, name), mtime: fs.statSync(path.join(script.reportDir, name)).mtimeMs }))
    .sort((a, b) => b.mtime - a.mtime);
  if (!files.length) return null;
  try {
    const data = JSON.parse(fs.readFileSync(files[0].full, 'utf8'));
    return { file: files[0].full, data };
  } catch {
    return { file: files[0].full, data: null };
  }
}

function runScriptChild(script) {
  return new Promise(resolve => {
    const env = { ...process.env };
    for (const key of FLAG_KEYS) delete env[key];
    for (const key of [
      'GOLDSETTLE_REAL_E2E_FIXTURE', 'GOLDSETTLE_REAL_E2E_PANEL_DIR', 'GOLDSETTLE_REAL_E2E_HOST',
      'GOLDSETTLE_REAL_E2E_CLEANUP', 'GOLDSETTLE_REAL_E2E_DATABASE', 'GOLDSETTLE_REAL_E2E_DB_PLAN',
      'GOLDSETTLE_REAL_E2E_DB_RESULT'
    ]) delete env[key];
    env.GOLDSETTLE_REAL_E2E_FIXTURE = script.fixtureDir;
    env.GOLDSETTLE_REAL_E2E_PANEL_DIR = script.panelDir;
    env.GOLDSETTLE_E2E_REAL_REPORT_DIR = script.reportDir;
    env.GOLDSETTLE_REAL_E2E_NO_BUILD = '1';
    const started = Date.now();
    const startedAt = new Date().toISOString();
    const chunks = [];
    const child = spawn(process.execPath, [script.path], {
      cwd: REPO_ROOT,
      env,
      stdio: ['ignore', 'pipe', 'pipe'],
      windowsHide: true
    });
    child.stdout.on('data', chunk => chunks.push(chunk.toString('utf8')));
    child.stderr.on('data', chunk => chunks.push(chunk.toString('utf8')));
    let settled = false;
    const finish = result => {
      if (settled) return;
      settled = true;
      const output = redact(chunks.join(''));
      const durationMs = Date.now() - started;
      const finishedAt = new Date().toISOString();
      fs.mkdirSync(path.dirname(script.logFile), { recursive: true });
      fs.writeFileSync(script.logFile, output);
      const report = readScriptReport(script);
      let passed = report && report.data && typeof report.data.passed === 'number' ? report.data.passed : null;
      let total = report && report.data && typeof report.data.total === 'number' ? report.data.total : null;
      if (report && report.data && Array.isArray(report.data.steps)) {
        const stepPassed = report.data.steps.filter(step => step && (step.status === 'pass' || step.status === 'passed')).length;
        if (passed === null) passed = stepPassed;
        if (total === null) total = report.data.steps.length;
      }
      let status = 'passed';
      let error = null;
      if (result.error) {
        status = 'failed';
        error = result.error;
      } else if (result.exitCode !== 0) {
        status = 'failed';
        error = `script exited with code ${result.exitCode}`;
      } else if (!report || !report.data) {
        status = 'failed';
        error = 'script exited 0 but no readable report JSON was written';
      } else if (passed !== null && total !== null && passed !== total) {
        status = 'failed';
        error = `report counts ${passed}/${total} are not all passing`;
      }
      resolve({
        id: script.id,
        file: script.file,
        scenario: script.file,
        lane: script.lane,
        variant: script.variant,
        database: script.dbName,
        fixtureDir: script.fixtureDir,
        port: script.port,
        status,
        exitCode: result.exitCode,
        startedAt,
        finishedAt,
        durationMs,
        passed,
        total,
        reportFile: report ? report.file : null,
        logFile: script.logFile,
        error,
        outputTail: status === 'failed' ? output.slice(-4000) : null
      });
    };
    child.once('error', error => finish({ exitCode: null, error: `spawn failed: ${error.message}` }));
    child.once('exit', (code, signal) => finish({ exitCode: code, error: signal ? `terminated by signal ${signal}` : null }));
  });
}

function writeSummary(summary, reportDir) {
  const target = path.join(reportDir, `round-${summary.roundId}.json`);
  fs.mkdirSync(reportDir, { recursive: true });
  fs.writeFileSync(target, JSON.stringify(summary, null, 2));
  return target;
}

async function cleanupRoundDatabases(round, cleanupDirectory) {
  const summary = round.summary;
  const names = [...new Set([...(summary.databases.clones || []), ...(summary.databases.templates || [])])]
    .filter(Boolean);
  const cleanup = {
    attempted: false,
    dropped: [],
    failed: [],
    leftovers: [],
    removedDirs: [],
    failedDirs: [],
    planLabel: 'drop',
    error: null
  };
  summary.cleanup = cleanup;
  if (names.length) {
    cleanup.attempted = true;
    const operations = names.map(name => ({ op: 'drop', name }));
    const executed = executeDatabasePlan(cleanupDirectory, 'drop', summary.roundPrefix, operations);
    const operationsResult = executed.result && Array.isArray(executed.result.operations)
      ? executed.result.operations : [];
    const byName = new Map(operationsResult.map(entry => [entry.name, entry]));
    for (const name of names) {
      const operation = byName.get(name);
      if (operation && operation.ok) cleanup.dropped.push(name);
      else {
        const reason = operation && operation.error ? operation.error
          : executed.resultError || executed.spawnError || 'drop operation returned no result';
        cleanup.failed.push({ name, error: redact(reason) });
        cleanup.leftovers.push(name);
      }
    }
    if (executed.spawnError || executed.resultError) cleanup.error = executed.spawnError || executed.resultError;
    else if (executed.exitCode !== 0 && cleanup.leftovers.length === 0) cleanup.error = `database plan exit ${executed.exitCode}`;
  }
  return cleanup;
}

function removeDirectoryIfPresent(directory, cleanup) {
  if (!directory || !fs.existsSync(directory)) return;
  try {
    fs.rmSync(directory, { recursive: true, force: true, maxRetries: 5, retryDelay: 200 });
    cleanup.removedDirs.push(directory);
  } catch (error) {
    cleanup.failedDirs.push({ path: directory, error: redact(error.message) });
  }
}

async function runCleanupRound(args) {
  if (!process.env.GOLDSETTLE_TEST_PG) {
    throw new CliError('GOLDSETTLE_TEST_PG must be set to a disposable PostgreSQL server with CREATE DATABASE access.');
  }
  const summaryPath = path.resolve(args.cleanupRound);
  if (!fs.existsSync(summaryPath)) throw new CliError(`round summary not found: ${summaryPath}`);
  let summary;
  try { summary = JSON.parse(fs.readFileSync(summaryPath, 'utf8')); }
  catch (error) { throw new CliError(`round summary is not valid JSON: ${error.message}`); }
  if (summary.schema !== SCHEMA) throw new CliError(`unexpected round summary schema: ${summary.schema}`);
  const roundPrefix = summary.roundPrefix;
  const owned = /^goldsettle_stage_v03_[a-z0-9_]+$/;
  if (typeof roundPrefix !== 'string' || !roundPrefix.startsWith(ROUND_PREFIX) || roundPrefix.length <= ROUND_PREFIX.length || !owned.test(roundPrefix + 'x')) {
    throw new CliError('round summary has an invalid roundPrefix; refusing cleanup');
  }
  const names = [...new Set([...(summary.databases?.clones || []), ...(summary.databases?.templates || [])])];
  for (const name of names) {
    if (typeof name !== 'string' || name.length > 63 || !name.startsWith(roundPrefix) || !owned.test(name) || name.toLowerCase() === 'goldsettle_stage_local') {
      throw new CliError(`refusing cleanup target outside the round prefix: ${name}`);
    }
  }
  if (!names.length) {
    console.log(`CLEANUP ${summary.roundId}: no databases recorded`);
    return 0;
  }
  const tempRoot = fs.mkdtempSync(path.join(os.tmpdir(), 'gs-e2e-real-cleanup-'));
  try {
    const executed = executeDatabasePlan(tempRoot, 'cleanup', roundPrefix, names.map(name => ({ op: 'drop', name })));
    const operations = executed.result && Array.isArray(executed.result.operations) ? executed.result.operations : [];
    const byName = new Map(operations.map(entry => [entry.name, entry]));
    const failed = [];
    for (const name of names) {
      const operation = byName.get(name);
      if (operation && operation.ok) console.log(`CLEANUP drop ${name} ok existed=${Boolean(operation.existed)}`);
      else {
        const reason = operation && operation.error ? operation.error : executed.resultError || executed.spawnError || 'no result';
        failed.push({ name, error: redact(reason) });
        console.error(`CLEANUP drop ${name} FAILED: ${redact(reason)}`);
      }
    }
    if (executed.spawnError || executed.resultError) console.error(`CLEANUP plan error: ${executed.spawnError || executed.resultError}`);
    return failed.length || executed.spawnError || executed.resultError ? 1 : 0;
  } finally {
    try { fs.rmSync(tempRoot, { recursive: true, force: true, maxRetries: 5, retryDelay: 200 }); } catch { /* best effort */ }
  }
}

async function runRound(args) {
  // V09 (T04): refuse a misconfigured environment before any report dir,
  // temp root, publish, build, fixture or template work starts.
  try {
    h.preflight();
  } catch (error) {
    throw new CliError(error && error.message ? error.message : String(error));
  }
  const selected = normalizeSelection(args);
  const roundId = makeRoundId();
  const roundPrefix = `${ROUND_PREFIX}${roundId}_`;
  const started = Date.now();
  const startedAt = new Date().toISOString();
  fs.mkdirSync(args.reportDir, { recursive: true });
  const roundReportDir = path.join(args.reportDir, `round-${roundId}`);
  fs.mkdirSync(roundReportDir, { recursive: true });
  const roundRoot = fs.mkdtempSync(path.join(os.tmpdir(), `gs-e2e-real-round-${roundId}-`));
  const panelDir = path.join(roundRoot, 'panel-app');

  const summary = {
    schema: SCHEMA,
    task: 'V03',
    roundId,
    roundPrefix,
    startedAt,
    finishedAt: null,
    durationMs: null,
    lanes: args.lanes,
    stopOnFail: args.stopOnFail,
    requestedScripts: selected.map(script => script.id),
    publish: { count: 0, panelDir, durationMs: null, exitCode: null },
    buildTests: { durationMs: null, exitCode: null },
    templateGenerations: 0,
    fixtureCount: 0,
    lanePorts: {},
    templates: [],
    requiredTemplates: [],
    databases: { templates: [], clones: [] },
    clones: [],
    scripts: [],
    cleanup: {
      attempted: false, dropped: [], failed: [], leftovers: [],
      removedDirs: [], failedDirs: [], error: null
    },
    leftovers: { databases: [], paths: [] },
    result: 'running',
    exitCode: null,
    error: null
  };

  let fatal = null;
  let cleanupDone = false;
  try {
    // 1) Publish the real compiled panel exactly once for the whole round.
    const publishStarted = Date.now();
    h.publishPanel(panelDir);
    summary.publish = { count: 1, panelDir, durationMs: Date.now() - publishStarted, exitCode: 0 };

    // 2) Build the test project once so concurrent --no-build lanes and policy hosts
    //    never contend on MSBuild output locks.
    const buildStarted = Date.now();
    const build = spawnSync('dotnet', ['build', seed.TEST_PROJECT, '--nologo'], {
      cwd: REPO_ROOT,
      encoding: 'utf8',
      env: process.env,
      maxBuffer: 32 * 1024 * 1024
    });
    summary.buildTests = { durationMs: Date.now() - buildStarted, exitCode: build.status };
    if (build.error) throw new Error(`dotnet build could not start: ${build.error.message}`);
    if (build.status !== 0) {
      throw new Error(`dotnet build tests/GoldSettle.Tests failed (exit ${build.status}).\n${redact((build.stdout || '') + (build.stderr || ''))}`);
    }

    // 3) Assign scripts to lanes and allocate one distinct loopback port per lane.
    const lanePorts = {};
    const usedPorts = new Set();
    for (let lane = 1; lane <= args.lanes; lane += 1) {
      let port;
      do { port = await h.pickPort(); } while (usedPorts.has(port) || port === 5182);
      usedPorts.add(port);
      lanePorts[lane] = port;
    }
    summary.lanePorts = lanePorts;
    selected.forEach((script, index) => {
      script.lane = (index % args.lanes) + 1;
      script.variant = SCRIPT_VARIANTS[script.id];
      script.port = lanePorts[script.lane];
      script.panelDir = panelDir;
      script.dbName = `${roundPrefix}${script.id}_l${script.lane}`;
      script.fixtureDir = path.join(roundRoot, `script-${script.id}-l${script.lane}`);
      script.reportDir = path.join(roundReportDir, 'scripts', script.id);
      script.logFile = path.join(roundReportDir, 'logs', `${script.id}.log`);
    });

    // 4) Generate one template fixture per distinct (lane, variant) actually needed by
    //    the scripts assigned to that lane. No unused variant is generated in either lane.
    const neededTemplates = [];
    const templatesByKey = new Map();
    for (let lane = 1; lane <= args.lanes; lane += 1) {
      const seen = new Set();
      for (const script of selected.filter(item => item.lane === lane)) {
        if (seen.has(script.variant)) continue;
        seen.add(script.variant);
        const template = {
          lane,
          variant: script.variant,
          key: VARIANTS[script.variant].key,
          dbName: `${roundPrefix}t_${VARIANTS[script.variant].key}_l${lane}`,
          root: path.join(roundRoot, `template-l${lane}-${script.variant}`),
          port: lanePorts[lane]
        };
        neededTemplates.push(template);
        templatesByKey.set(`${lane}|${script.variant}`, template);
      }
    }
    for (const template of neededTemplates) {
      summary.databases.templates.push(template.dbName);
      summary.requiredTemplates.push({ lane: template.lane, variant: template.variant, database: template.dbName });
    }
    for (const template of neededTemplates) {
      const startedTemplate = Date.now();
      const manifest = seed.generateFixture(template.root, template.port, {
        env: templateEnvironment(template),
        noBuild: true
      });
      verifyTemplateManifest(manifest, template);
      summary.templateGenerations += 1;
      summary.fixtureCount = summary.templateGenerations;
      summary.templates.push({
        lane: template.lane,
        variant: template.variant,
        database: template.dbName,
        fixtureDir: template.root,
        port: template.port,
        durationMs: Date.now() - startedTemplate,
        manifestOk: true
      });
    }

    // 5) Prepare per-script fixture directories/configs and clone databases in one batch.
    for (const script of selected) {
      const template = templatesByKey.get(`${script.lane}|${script.variant}`);
      script.template = template;
      summary.databases.clones.push(script.dbName);
      copyTemplateToScript(template, script);
    }
    const cloneOperations = selected.map(script => ({ op: 'clone', from: script.template.dbName, to: script.dbName }));
    const cloneExecution = executeDatabasePlan(roundRoot, 'clone', roundPrefix, cloneOperations);
    const cloneByTarget = new Map();
    if (cloneExecution.result && Array.isArray(cloneExecution.result.operations)) {
      for (const operation of cloneExecution.result.operations) {
        if (operation && operation.to) cloneByTarget.set(operation.to, operation);
      }
    }
    for (const script of selected) {
      const operation = cloneByTarget.get(script.dbName);
      script.clone = operation || {
        ok: false,
        error: cloneExecution.resultError || cloneExecution.spawnError || 'clone operation returned no result'
      };
    }
    summary.cloneBatch = {
      exitCode: cloneExecution.exitCode,
      ok: cloneExecution.result ? Boolean(cloneExecution.result.ok) : false,
      resultError: cloneExecution.resultError,
      spawnError: cloneExecution.spawnError
    };
    summary.clones = selected.map(script => ({
      script: script.id,
      lane: script.lane,
      variant: script.variant,
      template: script.template.dbName,
      database: script.dbName,
      ok: Boolean(script.clone && script.clone.ok),
      activeTemplateSessions: script.clone && typeof script.clone.activeTemplateSessions === 'number'
        ? script.clone.activeTemplateSessions : null,
      // V06: additive wait time (ms) the clone spent draining transient template sessions.
      activeTemplateWaitMs: script.clone && typeof script.clone.activeTemplateWaitMs === 'number'
        ? script.clone.activeTemplateWaitMs : null,
      durationMs: script.clone && typeof script.clone.durationMs === 'number' ? script.clone.durationMs : null,
      error: script.clone && script.clone.error ? redact(script.clone.error) : null
    }));

    // 6) Run scripts. One worker per lane; scripts within a lane are sequential.
    const resultsById = new Map();
    let anyFailed = false;
    const state = { stopped: false };
    const runOne = async script => {
      if (!script.clone || !script.clone.ok) {
        return {
          id: script.id, file: script.file, scenario: script.file,
          lane: script.lane, variant: script.variant, database: script.dbName,
          fixtureDir: script.fixtureDir, port: script.port,
          status: 'failed', exitCode: null, startedAt: new Date().toISOString(), finishedAt: new Date().toISOString(),
          durationMs: 0, passed: 0, total: 0, reportFile: null, logFile: null,
          error: `database clone failed: ${redact(script.clone.error || 'unknown error')}`, outputTail: null
        };
      }
      return runScriptChild(script);
    };
    const laneWorker = async lane => {
      const laneScripts = selected.filter(script => script.lane === lane);
      for (const script of laneScripts) {
        if (args.stopOnFail && state.stopped) break;
        const result = await runOne(script);
        resultsById.set(script.id, result);
        console.log(`L3REAL ${script.file} exit=${result.exitCode} ms=${result.durationMs} counts=${result.passed}/${result.total} lane=${lane} variant=${script.variant}`);
        if (result.status !== 'passed') {
          anyFailed = true;
          if (result.outputTail) console.error(redact(result.outputTail).slice(-2000));
          if (args.stopOnFail) state.stopped = true;
        }
      }
    };
    await Promise.all(Array.from({ length: args.lanes }, (_, index) => laneWorker(index + 1)));
    summary.scripts = selected.map(script => resultsById.get(script.id) || {
      id: script.id, file: script.file, scenario: script.file,
      lane: script.lane, variant: script.variant, database: script.dbName,
      fixtureDir: script.fixtureDir, port: script.port,
      status: 'not-run', exitCode: null, startedAt: null, finishedAt: null,
      durationMs: 0, passed: 0, total: 0, reportFile: null, logFile: null,
      error: 'not run because --stop-on-fail stopped the round after an earlier failure', outputTail: null
    });
    summary.scriptFailures = summary.scripts.filter(script => script.status !== 'passed').map(script => script.id);
    summary.result = summary.scriptFailures.length ? 'failed' : 'passed';
  } catch (error) {
    fatal = error;
    summary.error = redact(error.message);
    summary.result = 'failed';
  } finally {
    try {
      await cleanupRoundDatabases({ summary }, roundRoot);
      cleanupDone = true;
    } catch (error) {
      summary.cleanup = summary.cleanup || { attempted: false, dropped: [], failed: [], leftovers: [], removedDirs: [], failedDirs: [], error: null };
      summary.cleanup.error = `cleanup exception: ${redact(error.message)}`;
    }
    const cleanup = summary.cleanup;
    if (!cleanup.removedDirs) cleanup.removedDirs = [];
    if (!cleanup.failedDirs) cleanup.failedDirs = [];
    removeDirectoryIfPresent(roundRoot, cleanup);
    summary.leftovers = {
      databases: [...(cleanup.leftovers || [])],
      paths: (cleanup.failedDirs || []).map(entry => entry.path)
    };
    summary.finishedAt = new Date().toISOString();
    summary.durationMs = Date.now() - started;
    const failed = Boolean(fatal) || summary.result !== 'passed' ||
      (cleanup.failed && cleanup.failed.length > 0) ||
      (cleanup.leftovers && cleanup.leftovers.length > 0) ||
      Boolean(cleanup.error) ||
      (cleanup.failedDirs && cleanup.failedDirs.length > 0);
    summary.exitCode = failed ? 1 : 0;
    summary.result = failed ? 'failed' : 'passed';
    if (!summary.scriptFailures) summary.scriptFailures = [];
    summary.summaryPath = writeSummary(summary, args.reportDir);
    console.log(`V03 round ${roundId}: result=${summary.result} scripts=${summary.scripts.length} passed=${summary.scripts.filter(s => s.status === 'passed').length} templates=${summary.templateGenerations} publishCount=${summary.publish.count} durationMs=${summary.durationMs}`);
    console.log(`summary: ${summary.summaryPath}`);
    if (summary.leftovers.databases.length || summary.leftovers.paths.length) {
      console.error(`LEFTOVERS databases=${summary.leftovers.databases.join(',') || 'none'} paths=${summary.leftovers.paths.join(',') || 'none'}`);
      console.error(`cleanup retry: node tests/e2e-real/run-round.cjs --cleanup-round "${summary.summaryPath}"`);
    }
    if (summary.error) console.error(`round error: ${summary.error}`);
  }
  return summary.exitCode;
}

(async () => {
  try {
    const args = parseArgs(process.argv.slice(2));
    if (args.help) {
      console.log(usage());
      process.exitCode = 0;
      return;
    }
    if (args.cleanupRound) {
      process.exitCode = await runCleanupRound(args);
      return;
    }
    process.exitCode = await runRound(args);
  } catch (error) {
    if (error instanceof CliError) {
      console.error(error.message);
      if (error.message.includes('select scripts') || error.message.includes('unknown option') || error.message.includes('--lanes')) {
        console.error(usage());
      }
      process.exitCode = error.code;
    } else {
      console.error(redact(error && error.stack ? error.stack : error));
      process.exitCode = 1;
    }
  }
})();
