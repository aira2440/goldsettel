#!/usr/bin/env node
// V02 — verification evidence recorder (revision 4.5, OWNER-DECISIONS §S).
//
// Wraps a verification command, records its exit code, duration, log paths and
// source fingerprint, and lets a later check detect stale evidence after the
// source, working tree or graphify index changed. Wraps commands only: it never
// changes test behaviour, assertions or gates, and never writes inside the repo.
//
// Usage:
//   node scripts/verify.mjs record --id <name> [--card <ID>] [--phase A|B] -- <command> [args...]
//   node scripts/verify.mjs check --record <record.json>
//   node scripts/verify.mjs list [--dir <dir>]
//   node scripts/verify.mjs --selftest
//
// Record directory: GOLDSETTLE_VERIFY_DIR, default <OS temp>/gs-verify (never the repo).
// Fingerprint: git HEAD + hash of tracked-dirty state (status + diff HEAD, untracked
// excluded) + graphify source SHA256 from graphify-out/manifest.json when present.
// Exit codes: record -> wrapped command exit code (127 if it could not start);
//             check -> 0 current, 1 stale (prints differing fields), 2 invalid record;
//             usage/configuration refusal -> 2.
// Redaction: environment-variable values are never recorded. Password=..., token/key-like
// values, Bearer tokens and 64-hex keys are redacted from recorded command text and from
// the local temp logs; GOLDSETTLE_TEST_PG is never printed.
import { spawn, spawnSync } from 'node:child_process';
import crypto from 'node:crypto';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const SCRIPT_PATH = fileURLToPath(import.meta.url);
const REPO_ROOT = path.resolve(path.dirname(SCRIPT_PATH), '..');
const RECORD_SCHEMA = 'goldsettle-verify-record-v1';
const REDACTED = '<redacted>';

function usage() {
  return [
    'Usage:',
    '  node scripts/verify.mjs record --id <name> [--card <ID>] [--phase A|B] -- <command> [args...]',
    '  node scripts/verify.mjs check --record <record.json>',
    '  node scripts/verify.mjs list [--dir <dir>]',
    '  node scripts/verify.mjs --selftest',
    '',
    'Environment: GOLDSETTLE_VERIFY_DIR overrides the record/log directory (default OS temp gs-verify).',
    'Records are never written inside the repository. Environment values are never recorded.',
    'Exit codes: record = wrapped command exit code (127 if not startable); check = 0 current,',
    '1 stale, 2 invalid record; usage or refusal = 2.'
  ].join('\n');
}

class CliError extends Error {
  constructor(message, exitCode = 2) {
    super(message);
    this.exitCode = exitCode;
  }
}

function defaultVerifyDir() {
  return path.join(os.tmpdir(), 'gs-verify');
}

function verifyDir() {
  const configured = process.env.GOLDSETTLE_VERIFY_DIR;
  return path.resolve(configured && configured.trim() ? configured : defaultVerifyDir());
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

// ---------- redaction ----------

// Values of sensitive environment variables (never recorded) and their Password= parts.
// Used to scrub any accidental echo in wrapped-command output before it reaches logs.
function sensitiveEnvValues() {
  const values = new Set();
  for (const [name, value] of Object.entries(process.env)) {
    if (typeof value !== 'string' || value.length < 6) continue;
    if (!/GOLDSETTLE_TEST_PG|PASSWORD|PASSWD|SECRET|TOKEN|CREDENTIAL|DATABASE_URL|CONNECTION_?STRING|API_?KEY|ACCESS_?KEY|_KEY$/i.test(name)) continue;
    values.add(value);
    for (const match of value.matchAll(/["']?(?:Password|Pwd)["']?\s*[=:]\s*["']?([^;"'\s}]+)/gi)) {
      if (match[1] && match[1].length >= 4) values.add(match[1]);
    }
  }
  return [...values].sort((a, b) => b.length - a.length);
}

const SENSITIVE_ENV_VALUES = sensitiveEnvValues();

function redactText(input) {
  let text = String(input);
  let count = 0;
  const replace = (regex, replacer) => {
    text = text.replace(regex, (...match) => {
      const replacement = typeof replacer === 'function' ? replacer(...match) : replacer;
      if (replacement !== match[0]) count += 1;
      return replacement;
    });
  };
  for (const value of SENSITIVE_ENV_VALUES) {
    if (text.includes(value)) {
      text = text.split(value).join(REDACTED);
      count += 1;
    }
  }
  // Connection-string password parameters (Npgsql etc.), including quoted values
  // and JSON-style "Password":"..." pairs.
  replace(/(\b(?:Password|Pwd|Passwd)\b"?\s*[:=]\s*)("[^"]*"|'[^']*'|[^;\s,'"}\]]*)/gi, (m, prefix) => `${prefix}${REDACTED}`);
  // Bearer tokens.
  replace(/\bBearer\s+[A-Za-z0-9._~+/=-]{6,}/gi, `Bearer ${REDACTED}`);
  // Environment-style assignments with sensitive names.
  replace(
    /\b([A-Za-z0-9_]*(?:TOKEN|SECRET|PASSWORD|PASSWD|TEST_PG|CONNECTION|API_?KEY|ACCESS_?KEY)[A-Za-z0-9_]*)=("[^"]*"|'[^']*'|[^\s'"]+)/gi,
    (m, name) => `${name}=${REDACTED}`
  );
  // 64-hex access keys / tokens.
  replace(/\b[0-9a-fA-F]{64}\b/g, REDACTED);
  // key=value / token: value for sensitive names.
  replace(
    /\b(token|secret|password|passwd|api[_-]?key|access[_-]?key|apikey)\b(\s*[=:]\s*)("[^"]*"|'[^']*'|[^\s,;'")\]}]+)/gi,
    (m, key, separator) => `${key}${separator}${REDACTED}`
  );
  // --token value / --key value / --password value.
  replace(/(--?(?:token|secret|password|passwd|api-?key|access-?key)\s+)(\S+)/gi, (m, flag) => `${flag}${REDACTED}`);
  return { text, count };
}

// Redacts a command argument array element by element, carrying the sensitive
// flag context across parts (e.g. ["--token", "<value>"] -> ["--token", "<redacted>"]).
function redactCommand(command) {
  const parts = [];
  let count = 0;
  let redactNext = false;
  for (const part of command) {
    if (redactNext && part) {
      parts.push(REDACTED);
      count += 1;
      redactNext = false;
      continue;
    }
    const flag = part.match(/^(--?(?:token|secret|password|passwd|api-?key|access-?key))(=.+)?$/i);
    if (flag) {
      if (flag[2]) {
        parts.push(`${flag[1]}=${REDACTED}`);
        count += 1;
      } else {
        parts.push(part);
        redactNext = true;
      }
      continue;
    }
    const result = redactText(part);
    parts.push(result.text);
    count += result.count;
  }
  return { parts, count };
}

// Line-buffered redacting writer for local temp logs.
function createRedactingLogWriter(logPath) {
  const stream = fs.createWriteStream(logPath, { encoding: 'utf8' });
  let pending = '';
  let redactions = 0;
  const writeChunk = (chunk) => {
    pending += chunk;
    const parts = pending.split(/\r?\n/);
    pending = parts.pop() || '';
    for (const line of parts) {
      const { text, count } = redactText(line);
      redactions += count;
      stream.write(text + '\n');
    }
  };
  return {
    write(chunk) { writeChunk(String(chunk)); },
    async close() {
      if (pending) {
        const { text, count } = redactText(pending);
        redactions += count;
        stream.write(text);
        pending = '';
      }
      await new Promise((resolve) => stream.end(resolve));
      return redactions;
    }
  };
}

// ---------- fingerprint ----------

function runGit(args, encoding = 'utf8') {
  const result = spawnSync('git', ['-C', REPO_ROOT, ...args], {
    encoding,
    maxBuffer: 256 * 1024 * 1024,
    windowsHide: true
  });
  if (result.error) throw new Error(`git ${args[0]} could not start: ${result.error.message}`);
  if (result.status !== 0) {
    const stderr = Buffer.isBuffer(result.stderr) ? result.stderr.toString('utf8') : result.stderr;
    throw new Error(`git ${args.join(' ')} failed (exit ${result.status}): ${String(stderr || '').trim()}`);
  }
  return result.stdout;
}

function readGraphifySources() {
  const manifestPath = path.join(REPO_ROOT, 'graphify-out', 'manifest.json');
  if (!fs.existsSync(manifestPath)) return null;
  try {
    const parsed = JSON.parse(fs.readFileSync(manifestPath, 'utf8'));
    return typeof parsed.sources === 'string' ? parsed.sources : null;
  } catch {
    return null;
  }
}

function computeFingerprint() {
  const head = String(runGit(['rev-parse', 'HEAD'])).trim();
  if (!/^[0-9a-fA-F]{7,64}$/.test(head)) throw new Error(`unexpected git HEAD value: ${head}`);
  const status = runGit(['status', '--porcelain=v1', '-z', '--untracked-files=no'], 'buffer');
  const diff = runGit(['diff', '--binary', 'HEAD', '--'], 'buffer');
  const hash = crypto.createHash('sha256');
  hash.update(status);
  hash.update('\0');
  hash.update(diff);
  const trackedDirtySha256 = hash.digest('hex');
  const statusText = status.toString('utf8');
  const dirtyCount = statusText ? statusText.split('\0').filter(Boolean).length : 0;
  return {
    head,
    trackedDirty: dirtyCount > 0 || diff.length > 0,
    dirtyCount,
    trackedDirtySha256,
    graphifySourcesSha256: readGraphifySources()
  };
}

// ---------- record ----------

function parseRecordArgs(argv) {
  const separator = argv.indexOf('--');
  if (separator === -1) throw new CliError('record requires "-- <command> [args...]"');
  const optionArgs = argv.slice(0, separator);
  const command = argv.slice(separator + 1);
  if (!command.length) throw new CliError('record requires a command after "--"');
  let id = null;
  let card = null;
  let phase = null;
  for (let index = 0; index < optionArgs.length; index += 1) {
    const item = optionArgs[index];
    const next = () => {
      if (index + 1 >= optionArgs.length) throw new CliError(`${item} requires a value`);
      index += 1;
      return optionArgs[index];
    };
    if (item === '--id') id = next();
    else if (item === '--card') card = next();
    else if (item === '--phase') phase = next();
    else throw new CliError(`unknown record option: ${item}`);
  }
  if (!id || !id.trim()) throw new CliError('record requires --id <name>');
  if (card !== null && !card.trim()) throw new CliError('--card requires a non-empty value');
  if (phase !== null) {
    phase = phase.toUpperCase();
    if (phase !== 'A' && phase !== 'B') throw new CliError('--phase must be A or B');
  }
  return { id: id.trim(), card: card ? card.trim() : null, phase, command };
}

function resolveExecutable(command) {
  if (path.isAbsolute(command) || command.includes('/') || command.includes('\\')) return command;
  const extensions = process.platform === 'win32'
    ? (process.env.PATHEXT || '.COM;.EXE;.BAT;.CMD').split(';').filter(Boolean)
    : [''];
  const directories = (process.env.PATH || '').split(path.delimiter).filter(Boolean);
  for (const directory of directories) {
    for (const extension of extensions) {
      const candidate = path.join(directory, command + extension);
      try {
        if (fs.existsSync(candidate) && fs.statSync(candidate).isFile()) return candidate;
      } catch { /* unreadable PATH entry */ }
    }
  }
  return command;
}

function quoteCmdArg(value) {
  if (value === '') return '""';
  if (!/[\s"&|<>^()%!]/.test(value)) return value;
  return `"${value.replace(/"/g, '\\"')}"`;
}

function spawnWrapped(command, args) {
  const resolved = resolveExecutable(command);
  if (process.platform === 'win32' && /\.(cmd|bat)$/i.test(resolved)) {
    const comspec = process.env.ComSpec || 'cmd.exe';
    return spawn(comspec, ['/d', '/s', '/c', [resolved, ...args].map(quoteCmdArg).join(' ')], {
      cwd: REPO_ROOT,
      env: process.env,
      stdio: ['ignore', 'pipe', 'pipe'],
      windowsHide: true
    });
  }
  return spawn(resolved, args, {
    cwd: REPO_ROOT,
    env: process.env,
    stdio: ['ignore', 'pipe', 'pipe'],
    windowsHide: true
  });
}

function timestampForFilename(date) {
  return date.toISOString().replace(/[-:]/g, '').replace(/\.(\d{3})Z$/, '$1Z');
}

async function recordCommand(argv) {
  const parsed = parseRecordArgs(argv);
  const directory = verifyDir();
  if (isInsideRepo(directory)) {
    throw new CliError(`refusing to write verification records inside the repository: ${directory}`);
  }
  const fingerprint = computeFingerprint();
  fs.mkdirSync(directory, { recursive: true });
  const logsDir = path.join(directory, 'logs');
  fs.mkdirSync(logsDir, { recursive: true });
  const safeId = parsed.id.replace(/[^A-Za-z0-9._-]+/g, '_').slice(0, 60) || 'record';
  const startedAt = new Date();
  const baseName = `${timestampForFilename(startedAt)}-${safeId}-${crypto.randomBytes(3).toString('hex')}`;
  const recordPath = path.join(directory, `${baseName}.json`);
  const stdoutLog = path.join(logsDir, `${baseName}.stdout.log`);
  const stderrLog = path.join(logsDir, `${baseName}.stderr.log`);

  const stdoutWriter = createRedactingLogWriter(stdoutLog);
  const stderrWriter = createRedactingLogWriter(stderrLog);
  const startedNanos = process.hrtime.bigint();
  let spawnError = null;
  let exitCode = 127;
  let signal = null;

  await new Promise((resolve) => {
    let child;
    try {
      child = spawnWrapped(parsed.command[0], parsed.command.slice(1));
    } catch (error) {
      spawnError = error;
      resolve();
      return;
    }
    child.stdout.setEncoding('utf8');
    child.stderr.setEncoding('utf8');
    child.stdout.on('data', (chunk) => stdoutWriter.write(chunk));
    child.stderr.on('data', (chunk) => stderrWriter.write(chunk));
    child.on('error', (error) => {
      spawnError = error;
      resolve();
    });
    child.on('close', (code, closeSignal) => {
      if (!spawnError) {
        exitCode = typeof code === 'number' ? code : (closeSignal ? 1 : 0);
        signal = closeSignal || null;
      }
      resolve();
    });
  });
  const durationMs = Number((process.hrtime.bigint() - startedNanos) / 1000000n);
  const finishedAt = new Date();
  if (spawnError) {
    exitCode = 127;
    stderrWriter.write(`verify: wrapped command could not start: ${spawnError.message}\n`);
  }
  const stdoutRedactions = await stdoutWriter.close();
  const stderrRedactions = await stderrWriter.close();

  const redactedCommand = redactCommand(parsed.command);
  const commandRedactions = redactedCommand.count;
  const status = !spawnError && exitCode === 0 ? 'passed' : 'failed';
  const record = {
    schema: RECORD_SCHEMA,
    id: parsed.id,
    card: parsed.card,
    phase: parsed.phase,
    status,
    exitCode,
    signal,
    startedAt: startedAt.toISOString(),
    finishedAt: finishedAt.toISOString(),
    durationMs,
    recordedAt: new Date().toISOString(),
    cwd: REPO_ROOT,
    command: redactedCommand.parts,
    commandText: redactedCommand.parts.join(' '),
    fingerprint,
    logs: { stdout: stdoutLog, stderr: stderrLog },
    redactions: commandRedactions + stdoutRedactions + stderrRedactions,
    error: spawnError ? redactText(spawnError.message).text : null
  };
  fs.writeFileSync(recordPath, JSON.stringify(record, null, 2) + '\n', 'utf8');
  console.log(`record: ${recordPath}`);
  console.log(`result: ${status} exit=${exitCode} durationMs=${durationMs}`);
  process.exitCode = spawnError ? 127 : exitCode;
}

// ---------- check ----------

function validateRecord(record) {
  if (!record || typeof record !== 'object' || Array.isArray(record)) return 'record is not a JSON object';
  if (record.schema !== RECORD_SCHEMA) return `unexpected schema: ${record.schema}`;
  if (typeof record.id !== 'string' || !record.id) return 'missing id';
  if (!record.fingerprint || typeof record.fingerprint !== 'object') return 'missing fingerprint';
  if (typeof record.fingerprint.head !== 'string' || !record.fingerprint.head) return 'missing fingerprint.head';
  if (typeof record.fingerprint.trackedDirtySha256 !== 'string' || !record.fingerprint.trackedDirtySha256) {
    return 'missing fingerprint.trackedDirtySha256';
  }
  if (!('graphifySourcesSha256' in record.fingerprint)) return 'missing fingerprint.graphifySourcesSha256';
  const graphify = record.fingerprint.graphifySourcesSha256;
  if (graphify !== null && typeof graphify !== 'string') return 'invalid fingerprint.graphifySourcesSha256';
  return null;
}

function readRecord(recordPath) {
  let raw;
  try {
    raw = fs.readFileSync(recordPath, 'utf8');
  } catch (error) {
    throw new CliError(`invalid record: cannot read ${recordPath}: ${error.message}`);
  }
  let parsed;
  try {
    parsed = JSON.parse(raw);
  } catch (error) {
    throw new CliError(`invalid record: invalid JSON in ${recordPath}: ${error.message}`);
  }
  const problem = validateRecord(parsed);
  if (problem) throw new CliError(`invalid record: ${problem}`);
  return parsed;
}

function displayValue(value) {
  return value === null || value === undefined ? '(absent)' : String(value);
}

function checkRecord(argv) {
  let recordPath = null;
  for (let index = 0; index < argv.length; index += 1) {
    if (argv[index] === '--record') {
      index += 1;
      if (index >= argv.length) throw new CliError('--record requires a path');
      recordPath = argv[index];
    } else {
      throw new CliError(`unknown check option: ${argv[index]}`);
    }
  }
  if (!recordPath) throw new CliError('check requires --record <path>');
  const record = readRecord(recordPath);
  const current = computeFingerprint();
  const fields = ['head', 'trackedDirtySha256', 'graphifySourcesSha256'];
  const differences = [];
  for (const field of fields) {
    const recorded = record.fingerprint[field];
    if (recorded !== current[field]) differences.push({ field, recorded, current: current[field] });
  }
  if (differences.length === 0) {
    console.log(`current: ${record.id} (${recordPath})`);
    return 0;
  }
  console.log(`stale: ${record.id} (${recordPath})`);
  for (const item of differences) {
    console.log(`- ${item.field} differs: recorded=${displayValue(item.recorded)} current=${displayValue(item.current)}`);
  }
  return 1;
}

// ---------- list ----------

function listRecords(argv) {
  let directory = null;
  for (let index = 0; index < argv.length; index += 1) {
    if (argv[index] === '--dir') {
      index += 1;
      if (index >= argv.length) throw new CliError('--dir requires a path');
      directory = argv[index];
    } else {
      throw new CliError(`unknown list option: ${argv[index]}`);
    }
  }
  const target = path.resolve(directory || verifyDir());
  if (!fs.existsSync(target)) {
    console.log(`no records in ${target}`);
    return 0;
  }
  const entries = [];
  for (const name of fs.readdirSync(target)) {
    if (!name.toLowerCase().endsWith('.json')) continue;
    const filePath = path.join(target, name);
    let stat;
    try { stat = fs.statSync(filePath); } catch { continue; }
    if (!stat.isFile()) continue;
    try {
      const parsed = JSON.parse(fs.readFileSync(filePath, 'utf8'));
      if (validateRecord(parsed)) continue;
      entries.push({ record: parsed, filePath, mtimeMs: stat.mtimeMs });
    } catch { /* ignore non-record or unreadable json */ }
  }
  entries.sort((a, b) => {
    const timeA = Date.parse(a.record.startedAt || a.record.recordedAt || '') || 0;
    const timeB = Date.parse(b.record.startedAt || b.record.recordedAt || '') || 0;
    if (timeB !== timeA) return timeB - timeA;
    if (b.mtimeMs !== a.mtimeMs) return b.mtimeMs - a.mtimeMs;
    return b.filePath.localeCompare(a.filePath);
  });
  if (!entries.length) {
    console.log(`no records in ${target}`);
    return 0;
  }
  for (const item of entries) {
    const r = item.record;
    const started = r.startedAt || r.recordedAt || '';
    const card = r.card ? r.card : '-';
    const phase = r.phase ? r.phase : '-';
    console.log(`${started}  id=${r.id}  card=${card}  phase=${phase}  status=${r.status}  exit=${r.exitCode}  durationMs=${r.durationMs}  record=${item.filePath}`);
  }
  return 0;
}

// ---------- selftest ----------

function runNode(scriptPath, args, options = {}) {
  const result = spawnSync(process.execPath, [scriptPath, ...args], {
    cwd: options.cwd || REPO_ROOT,
    env: { ...process.env, ...(options.env || {}) },
    encoding: 'utf8',
    windowsHide: true
  });
  if (result.error) throw new Error(`could not start node: ${result.error.message}`);
  return { status: result.status, stdout: result.stdout || '', stderr: result.stderr || '' };
}

function runGitSync(cwd, args) {
  const result = spawnSync('git', ['-C', cwd, ...args], { encoding: 'utf8', windowsHide: true });
  if (result.error) throw new Error(`git could not start: ${result.error.message}`);
  if (result.status !== 0) throw new Error(`git ${args.join(' ')} failed: ${result.stderr}`);
  return result.stdout;
}

function selftest() {
  const tempRoot = fs.mkdtempSync(path.join(os.tmpdir(), 'gs-verify-selftest-'));
  const results = [];
  const check = (name, condition, detail = '') => {
    results.push({ name, pass: Boolean(condition), detail });
    console.log(`${condition ? 'pass' : 'not-ok'}: ${name}${condition || !detail ? '' : ` (${detail})`}`);
  };
  const recordFiles = (dir) => (fs.existsSync(dir) ? fs.readdirSync(dir).filter((name) => name.endsWith('.json')) : []);
  try {
    const repo = path.join(tempRoot, 'repo');
    const verifyOut = path.join(tempRoot, 'verify-out');
    fs.mkdirSync(path.join(repo, 'scripts'), { recursive: true });
    const copiedScript = path.join(repo, 'scripts', 'verify.mjs');
    fs.copyFileSync(SCRIPT_PATH, copiedScript);
    fs.writeFileSync(path.join(repo, 'synthetic.txt'), 'alpha\n', 'utf8');
    fs.writeFileSync(path.join(repo, '.gitignore'), 'verify-out/\ngraphify-out/\n', 'utf8');
    runGitSync(repo, ['init', '-q']);
    runGitSync(repo, ['config', 'user.email', 'selftest@example.invalid']);
    runGitSync(repo, ['config', 'user.name', 'selftest']);
    runGitSync(repo, ['add', '.']);
    runGitSync(repo, ['commit', '-q', '-m', 'selftest baseline']);
    const manifestDir = path.join(repo, 'graphify-out');
    fs.mkdirSync(manifestDir, { recursive: true });
    const manifestPath = path.join(manifestDir, 'manifest.json');
    const graphifyA = 'a'.repeat(64);
    const graphifyB = 'b'.repeat(64);
    fs.writeFileSync(manifestPath, JSON.stringify({ sources: graphifyA, outputs: {} }), 'utf8');
    const envBase = { GOLDSETTLE_VERIFY_DIR: verifyOut };
    const runVerify = (args, extraEnv = {}) => runNode(copiedScript, args, { cwd: repo, env: { ...envBase, ...extraEnv } });

    // E2E-V02-2a: passing command -> exit 0, valid record, check current.
    const pass = runVerify(['record', '--id', 'selftest-pass', '--card', 'V02', '--phase', 'A', '--', process.execPath, '-e', "console.log('selftest pass output')"]);
    const passFiles = recordFiles(verifyOut);
    check('record passing command exits 0', pass.status === 0, `status=${pass.status}`);
    check('record prints record path', /^record: .+\.json$/m.test(pass.stdout), pass.stdout.trim());
    check('record JSON written to temp dir', passFiles.length === 1, `files=${passFiles.join(',')}`);
    const passPath = passFiles.length ? path.join(verifyOut, passFiles[0]) : null;
    const passRecord = passPath ? JSON.parse(fs.readFileSync(passPath, 'utf8')) : null;
    check('passing record is valid JSON with passed status', passRecord && passRecord.schema === RECORD_SCHEMA && passRecord.status === 'passed' && passRecord.exitCode === 0);
    check('record captures duration, UTC timestamps, logs, fingerprint', passRecord
      && Number.isFinite(passRecord.durationMs) && passRecord.durationMs >= 0
      && /Z$/.test(passRecord.startedAt) && /Z$/.test(passRecord.finishedAt)
      && fs.existsSync(passRecord.logs.stdout) && fs.existsSync(passRecord.logs.stderr)
      && /^[0-9a-f]{40,64}$/.test(passRecord.fingerprint.head)
      && /^[0-9a-f]{64}$/.test(passRecord.fingerprint.trackedDirtySha256)
      && passRecord.fingerprint.graphifySourcesSha256 === graphifyA);
    check('record runs command from repo root', passRecord && fs.readFileSync(passRecord.logs.stdout, 'utf8').includes('selftest pass output'));
    check('record path is outside the repository', passPath && !isInsideRepo(path.dirname(passPath)));

    // E2E-V02-2b: failing command keeps its exit code and writes a failed record.
    const fail = runVerify(['record', '--id', 'selftest-fail', '--', process.execPath, '-e', 'process.exit(7)']);
    const failFile = recordFiles(verifyOut).find((name) => name.includes('selftest-fail'));
    const failRecord = failFile ? JSON.parse(fs.readFileSync(path.join(verifyOut, failFile), 'utf8')) : null;
    check('failing command exit code preserved', fail.status === 7, `status=${fail.status}`);
    check('failing record says failed with exit code', failRecord && failRecord.status === 'failed' && failRecord.exitCode === 7);

    // Check current / invalid record exit 2.
    const checkPass = runVerify(['check', '--record', passPath]);
    check('check current record exits 0', checkPass.status === 0 && /^current:/m.test(checkPass.stdout), checkPass.stdout.trim());
    const checkFail = runVerify(['check', '--record', path.join(verifyOut, failFile)]);
    check('check failing-but-current record exits 0', checkFail.status === 0, checkFail.stdout.trim());
    const corruptPath = path.join(tempRoot, 'corrupt.json');
    fs.writeFileSync(corruptPath, '{not valid json', 'utf8');
    const checkCorrupt = runVerify(['check', '--record', corruptPath]);
    check('check invalid JSON record exits 2', checkCorrupt.status === 2, `status=${checkCorrupt.status}`);
    const missingFieldPath = path.join(tempRoot, 'missing-fingerprint.json');
    fs.writeFileSync(missingFieldPath, JSON.stringify({ schema: RECORD_SCHEMA, id: 'x', fingerprint: { head: 'abc' } }), 'utf8');
    const checkMissing = runVerify(['check', '--record', missingFieldPath]);
    check('check record without fingerprint exits 2', checkMissing.status === 2, `status=${checkMissing.status}`);

    // E2E-V02-3: edit tracked source -> stale trackedDirtySha256; commit -> stale head; graphify change -> stale graphifySourcesSha256.
    fs.appendFileSync(path.join(repo, 'synthetic.txt'), 'beta\n', 'utf8');
    const staleDirty = runVerify(['check', '--record', passPath]);
    check('source edit makes check stale (exit 1) naming trackedDirtySha256', staleDirty.status === 1 && staleDirty.stdout.includes('trackedDirtySha256'), `${staleDirty.status} ${staleDirty.stdout.trim()}`);
    runGitSync(repo, ['add', 'synthetic.txt']);
    runGitSync(repo, ['commit', '-q', '-m', 'selftest source edit']);
    const staleHead = runVerify(['check', '--record', passPath]);
    check('commit after record makes check stale (exit 1) naming head', staleHead.status === 1 && /head differs/.test(staleHead.stdout), `${staleHead.status} ${staleHead.stdout.trim()}`);
    const cleanRecord = runVerify(['record', '--id', 'selftest-graphify', '--', process.execPath, '-e', 'process.exit(0)']);
    const cleanFile = recordFiles(verifyOut).find((name) => name.includes('selftest-graphify'));
    const cleanPath = path.join(verifyOut, cleanFile);
    check('clean record after commit is current', cleanRecord.status === 0 && runVerify(['check', '--record', cleanPath]).status === 0);
    fs.writeFileSync(manifestPath, JSON.stringify({ sources: graphifyB, outputs: {} }), 'utf8');
    const staleGraphify = runVerify(['check', '--record', cleanPath]);
    check('graphify source change makes check stale (exit 1) naming graphifySourcesSha256', staleGraphify.status === 1 && staleGraphify.stdout.includes('graphifySourcesSha256'), `${staleGraphify.status} ${staleGraphify.stdout.trim()}`);
    const freshRecord = runVerify(['record', '--id', 'selftest-after-graphify', '--', process.execPath, '-e', 'process.exit(0)']);
    const freshFile = recordFiles(verifyOut).find((name) => name.includes('selftest-after-graphify'));
    const freshPath = path.join(verifyOut, freshFile);
    check('record after graphify refresh is current', freshRecord.status === 0 && runVerify(['check', '--record', freshPath]).status === 0);

    // E2E-V02-4: no password/token/GOLDSETTLE_TEST_PG/64-hex in record JSON, logs or stdout.
    const sentinelPg = 'Host=selftest-pg.invalid;Port=59999;Username=selftest;Password=SI_SECRET_PASSWORD_PG;Database=postgres';
    const secretCode = [
      "console.log('Password=SI_SECRET_PASSWORD_OUT');",
      "console.log('Password=\"SI_SECRET_PASSWORD_QUOTED\";Host=x');",
      "console.error('{\"Password\":\"SI_SECRET_PASSWORD_JSON\"}');",
      "console.log('token=SI_SECRET_TOKEN_OUT');",
      "console.log('Bearer SI_SECRET_BEARER_VALUE');",
      "console.log('key=" + 'f'.repeat(64) + "');",
      "console.log(process.env.GOLDSETTLE_TEST_PG || '');"
    ].join(' ');
    const redactionRecord = runVerify(
      ['record', '--id', 'selftest-redaction', '--', process.execPath, '-e', secretCode, 'Password=SI_SECRET_PASSWORD_ARG;Host=x', '--token', 'SI_SECRET_TOKEN_ARG'],
      { GOLDSETTLE_TEST_PG: sentinelPg }
    );
    const redactionFile = recordFiles(verifyOut).find((name) => name.includes('selftest-redaction'));
    const redactionPath = path.join(verifyOut, redactionFile);
    const redactionRaw = fs.readFileSync(redactionPath, 'utf8');
    const redactionParsed = JSON.parse(redactionRaw);
    const redactionLogText = fs.readFileSync(redactionParsed.logs.stdout, 'utf8') + fs.readFileSync(redactionParsed.logs.stderr, 'utf8');
    const secretNeedles = [
      'SI_SECRET_PASSWORD_PG', 'SI_SECRET_PASSWORD_OUT', 'SI_SECRET_PASSWORD_QUOTED', 'SI_SECRET_PASSWORD_JSON',
      'SI_SECRET_TOKEN_OUT', 'SI_SECRET_BEARER_VALUE', 'SI_SECRET_PASSWORD_ARG', 'SI_SECRET_TOKEN_ARG',
      'selftest-pg.invalid', 'f'.repeat(64)
    ];
    check('redaction record exit code preserved', redactionRecord.status === 0, `status=${redactionRecord.status}`);
    check('record JSON contains no secret values', secretNeedles.every((needle) => !redactionRaw.includes(needle)), secretNeedles.filter((n) => redactionRaw.includes(n)).join('|'));
    check('record stdout contains no secret values', secretNeedles.every((needle) => !redactionRecord.stdout.includes(needle) && !redactionRecord.stderr.includes(needle)));
    check('local log files contain no secret values (stdout+stderr)', secretNeedles.every((needle) => !redactionLogText.includes(needle)), secretNeedles.filter((n) => redactionLogText.includes(n)).join('|'));
    check('quoted and JSON password lines redacted to marker', /Password="?<redacted>/.test(redactionLogText) && /Password":[^A-Za-z0-9]*<redacted>/.test(redactionLogText), redactionLogText.trim().slice(0, 300));
    check('redaction marker recorded in commandText', redactionParsed.commandText.includes(REDACTED) && redactionParsed.redactions > 0);
    check('record does not store environment values', !redactionRaw.includes('GOLDSETTLE_TEST_PG=') || redactionRaw.includes('GOLDSETTLE_TEST_PG=<redacted>'));

    // E2E-V02-5: records never written inside the repository (refuse inside-repo override).
    const insideDir = path.join(repo, 'verify-out');
    const refused = runVerify(['record', '--id', 'selftest-inside', '--', process.execPath, '-e', 'process.exit(0)'], { GOLDSETTLE_VERIFY_DIR: insideDir });
    check('inside-repo record directory refused (exit 2)', refused.status === 2, `status=${refused.status} ${refused.stderr.trim()}`);
    check('no record written inside repository', !fs.existsSync(insideDir) && fs.readdirSync(path.join(repo, 'scripts')).every((name) => name === 'verify.mjs'));

    // list: newest first.
    const list = runVerify(['list', '--dir', verifyOut]);
    check('list exits 0 and is newest first', list.status === 0 && list.stdout.indexOf('selftest-redaction') < list.stdout.indexOf('selftest-pass'), list.stdout.split('\n')[0]);
    check('list does not print secrets', secretNeedles.every((needle) => !list.stdout.includes(needle)));

    const failed = results.filter((item) => !item.pass);
    console.log(`selftest: ${results.length - failed.length}/${results.length} passed`);
    return failed.length === 0 ? 0 : 1;
  } catch (error) {
    console.error(`selftest error: ${error.message}`);
    return 1;
  } finally {
    try { fs.rmSync(tempRoot, { recursive: true, force: true, maxRetries: 5, retryDelay: 100 }); }
    catch { /* temp cleanup best effort */ }
  }
}

// ---------- main ----------

async function main() {
  const argv = process.argv.slice(2);
  if (argv.length === 0 || argv[0] === '--help' || argv[0] === '-h' || argv[0] === 'help') {
    console.log(usage());
    return argv.length === 0 ? 2 : 0;
  }
  if (argv[0] === '--selftest') return selftest();
  if (argv[0] === 'record') {
    await recordCommand(argv.slice(1));
    return process.exitCode ?? 0;
  }
  if (argv[0] === 'check') return checkRecord(argv.slice(1));
  if (argv[0] === 'list') return listRecords(argv.slice(1));
  throw new CliError(`unknown command: ${argv[0]}\n${usage()}`);
}

try {
  const code = await main();
  process.exitCode = typeof code === 'number' ? code : 0;
} catch (error) {
  if (error instanceof CliError) {
    console.error(`verify: ${error.message}`);
    process.exitCode = error.exitCode;
  } else {
    console.error(`verify: ${error.message}`);
    process.exitCode = 2;
  }
}
