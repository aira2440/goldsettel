'use strict';
// V12 — canonical v2 host-admission interoperability (PM PROC-05 freeze, 2027-01-01) — real CLI E2E.
// V14 (rev 4.15) — real-tracker temporary Gold-only fallback maxLanes=10 alignment + real CLI cap-10 E2E.
//
// Standalone real-CLI proof (no unit suite, no panel, no browser, no PostgreSQL, no network):
//   node tests/e2e-real/49-host-admission-interop.cjs
//
// Drives the real scripts/concurrency-check.mjs CLI against isolated temporary fixture
// directories only. The frozen contract is:
//   D:/Project/jira/docs/acceptance/HOST-ADMISSION-CONTRACT-V2.md  (schema pmcopilot-host-admission/2.0)
// Every record written or read is validated by an independent strict v2 validator mirroring the
// frozen contract (exact field sets, lowercase namespaces, percent + decimal-MB units, nonce 32 hex,
// state reserved|active|released only, canonical profile/telemetry, v1/legacy refused).
// The real D:/PMCopilot-Parallel/host-admission root and %TEMP%/gs-lane-locks are never created or
// written by this script; all fixture roots are temporary directories under os.tmpdir().
//
// Scenarios (tracker e2eScenarios):
// E2E-V12-1 Gold CLI reads PM canonical v2 lock/reservation/profile/telemetry fixtures and applies the
//            75% projection / no-double-count / fail-closed rules (no v1 dialect)
// E2E-V12-2 Gold CLI writes canonical v2 reservation in lowercase goldsettle namespace with state
//            reserved|active|released and percent/MB demand; strict PM-v2-shaped reader accepts it
// E2E-V12-3 shared admission.lock atomic race admits exactly one; PM-shaped holder wait; refusal leaves
//            no lease/registry/telemetry/lock
// E2E-V12-4 released-state and gold-absent lifecycle: retention/own-only cleanup, absent Gold namespace
//            not misreported, foreign pmcopilot entries read-only/byte-identical
// E2E-V12-5 calibrate derives canonical profile from measured telemetry only; missing/unknown/
//            ambiguous/stale fails closed; no fabricated/default numeric values
// E2E-V12-6 legacy V10/V11 behavior and pending-activation fallback; synthetic maxLanes=3 unchanged
// E2E-V12-7 unknown/corrupt/unsupported DTO fails closed; temporary fixtures only; real shared root untouched
// E2E-V14-1 real tracker temporary fallback maxLanes=10; pending-activation adaptive status unchanged (no activation)
// E2E-V14-2 real CLI isolated temp root/tracker maxLanes=10: 10 disjoint lanes admitted, 11th refused;
//            fixture/resource/file conflict and stale lease fail-closed; refusal leaves no lease; no --max-lanes override
const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { spawn, spawnSync } = require('node:child_process');

const ROOT = path.resolve(__dirname, '..', '..');
const SCRIPT = path.join(ROOT, 'scripts', 'concurrency-check.mjs');
const REAL_TRACKER = path.join(ROOT, 'docs', 'review', '2026-12-23-task-tracker.json');
const REAL_HOST_ROOT = 'D:/PMCopilot-Parallel/host-admission';
const NOW = '2027-01-01T12:00:00.000Z';
const EXPIRES = '2027-01-01T13:00:00.000Z';
const GIB = 1024 ** 3;
const MIB = 1024 ** 2;
const ALIVE_PID = process.pid;
const DEAD_PID = 2147483647;
const DTO = 'pmcopilot-host-admission/2.0';
const PROBE_SCHEMA = 'goldsettle-host-probe-v1';
const TOOL_VERSION = 'goldsettle-host-admission-2.0';
const NAMESPACES = ['pmcopilot', 'goldsettle'];
const CLASSES = ['db-free-engineering', 'runtime-engineering', 'e2e', 'non-engineering'];
const STATES = ['reserved', 'active', 'released'];
const KINDS = ['admission-lock', 'reservation', 'profile', 'telemetry-sample', 'release'];
const UTC_RE = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?Z$/;
const SESSION_ID_RE = /^[A-Za-z0-9._-]{1,80}$/;
const NONCE_RE = /^[0-9a-f]{32}$/;

const tempDirs = [];
const sleepers = [];
const results = [];

function volumeKeyOf(target) {
  const root = path.parse(path.resolve(target)).root;
  const trimmed = root.replace(/[\\/]+$/, '');
  return process.platform === 'win32' ? trimmed.toUpperCase() : (trimmed || '/');
}
const TEMP_VOL = volumeKeyOf(os.tmpdir());
const WORKTREE_VOL = volumeKeyOf('D:/Project/goldsettel-wt/X');

function spawnSleeper() {
  const child = spawn(process.execPath, ['-e', 'setInterval(() => {}, 1000);'], { stdio: 'ignore', windowsHide: true });
  sleepers.push(child);
  return child.pid;
}

function gates(status = 'pass') {
  return Object.fromEntries(['G0', 'G1', 'G2', 'G3', 'G4', 'G5', 'G6', 'G7'].map((g) => [g, { status, evidence: `${g} synthetic evidence` }]));
}

function task(id, overrides = {}) {
  return {
    id,
    title: `fixture ${id}`,
    dependsOn: [],
    status: 'ready',
    demandClass: 'db-free-engineering',
    parallelClass: 'PARALLEL-SAFE',
    resources: [],
    ownedFiles: [],
    wave: 'W2',
    gates: gates(),
    commitSha: 'b'.repeat(40),
    ...overrides,
  };
}

function doneTask(id, overrides = {}) {
  return task(id, { status: 'done', ...overrides });
}

function v10Done() {
  return doneTask('V10', { wave: 'W0', resources: ['prep-tooling'], ownedFiles: ['scripts/concurrency-check.mjs'] });
}

const ADAPTIVE_POLICY = { status: 'active', revision: '4.11', thresholdPct: 75 };

function writeTracker(env, tasks, extra = {}) {
  const tracker = {
    revision: '4.11',
    planApproved: true,
    adaptiveHostAdmissionPolicy: ADAPTIVE_POLICY,
    order: tasks.map((t) => t.id),
    tasks,
    parallelPlan: { maxLanes: 3 },
    ...extra,
  };
  fs.writeFileSync(env.trackerPath, JSON.stringify(tracker, null, 2));
  return env.trackerPath;
}

function makeProbe(overrides = {}) {
  const base = {
    schema: PROBE_SCHEMA,
    sampledAt: NOW,
    cpu: { cores: 8, busyPct: 20 },
    memory: { totalBytes: 32 * GIB, usedBytes: 12 * GIB },
    volumes: {
      [TEMP_VOL]: { freeBytes: 100 * GIB, totalBytes: 1000 * GIB },
      [WORKTREE_VOL]: { freeBytes: 100 * GIB, totalBytes: 1000 * GIB },
    },
    disk: { busyPct: 10, readBytesPerSec: 1 * MIB, writeBytesPerSec: 1 * MIB },
    gpu: { utilPct: 10, vramUsedBytes: 1 * GIB, vramTotalBytes: 8 * GIB },
  };
  const result = { ...base, ...overrides };
  if (overrides.cpu) result.cpu = { ...base.cpu, ...overrides.cpu };
  if (overrides.memory) result.memory = { ...base.memory, ...overrides.memory };
  if (overrides.disk) result.disk = { ...base.disk, ...overrides.disk };
  if (Object.prototype.hasOwnProperty.call(overrides, 'gpu')) result.gpu = overrides.gpu === null ? null : { ...base.gpu, ...overrides.gpu };
  if (overrides.volumes) result.volumes = { ...base.volumes, ...overrides.volumes };
  return result;
}

function writeProbe(env, overrides) {
  fs.writeFileSync(env.probePath, JSON.stringify(makeProbe(overrides), null, 2));
  return env.probePath;
}

function makeEnv() {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'gs-v12-interop-'));
  tempDirs.push(dir);
  const env = {
    dir,
    locks: path.join(dir, 'locks'),
    repo: path.join(dir, 'repo'),
    hostRoot: path.join(dir, 'host-admission'),
    trackerPath: path.join(dir, 'tracker.json'),
    probePath: path.join(dir, 'probe.json'),
  };
  fs.mkdirSync(env.repo, { recursive: true });
  return env;
}

function baseArgs(env) {
  return ['--tracker', env.trackerPath, '--leases-dir', env.locks, '--repo', env.repo, '--host-admission-root', env.hostRoot, '--now', NOW];
}

function probeArgs(env) {
  return fs.existsSync(env.probePath) ? ['--probe-file', env.probePath] : [];
}

const cliEnv = () => {
  const env = { ...process.env };
  delete env.GOLDSETTLE_LANE_LOCKS_DIR;
  delete env.GOLDSETTLE_HOST_ADMISSION_ROOT;
  return env;
};

function runCli(args) {
  const r = spawnSync(process.execPath, [SCRIPT, ...args], { encoding: 'utf8', cwd: ROOT, windowsHide: true, env: cliEnv() });
  return { status: r.status, stdout: r.stdout || '', stderr: r.stderr || '' };
}

function parseJson(t) {
  try {
    return JSON.parse(t);
  } catch {
    return null;
  }
}

function runJson(args) {
  const r = runCli([...args, '--json']);
  return { ...r, json: parseJson(r.stdout) };
}

function check(env, taskId, extra = []) {
  return runJson(['--task', taskId, ...baseArgs(env), ...probeArgs(env), ...extra]);
}

function acquire(env, taskId, lane, branch, pid, extra = []) {
  return runJson([
    'acquire',
    '--task',
    taskId,
    '--lane',
    lane,
    '--branch',
    branch,
    '--pid',
    String(pid),
    '--ttl-seconds',
    '3600',
    ...baseArgs(env),
    ...probeArgs(env),
    ...extra,
  ]);
}

async function runCliAsync(args) {
  return new Promise((resolve) => {
    const child = spawn(process.execPath, [SCRIPT, ...args, '--json'], { cwd: ROOT, windowsHide: true, env: cliEnv() });
    let stdout = '';
    let stderr = '';
    child.stdout.on('data', (d) => { stdout += d; });
    child.stderr.on('data', (d) => { stderr += d; });
    child.on('close', (code) => resolve({ status: code, stdout, stderr, json: parseJson(stdout) }));
  });
}

function assertAllow(res, label) {
  assert.equal(res.status, 0, `${label}: expected exit 0, got ${res.status}; blockers=${JSON.stringify(res.json && res.json.blockers)}; stderr=${res.stderr.slice(0, 400)}`);
  assert.equal(res.json && res.json.decision, 'ALLOW', `${label}: expected ALLOW`);
  assert.deepEqual(res.json.blockers, [], `${label}: unexpected blockers ${JSON.stringify(res.json.blockers)}`);
}

function assertRefuse(res, pattern, label) {
  assert.equal(res.status, 2, `${label}: expected exit 2, got ${res.status}; stdout=${res.stdout.slice(0, 600)} stderr=${res.stderr.slice(0, 400)}`);
  assert.equal(res.json && res.json.decision, 'REFUSE', `${label}: expected REFUSE`);
  if (pattern) {
    const text = (res.json.blockers || []).join('\n');
    assert.match(text, pattern, `${label}: blockers did not match ${pattern}:\n${text}`);
  }
}

function leaseFiles(env) {
  if (!fs.existsSync(env.locks)) return [];
  return fs.readdirSync(env.locks).filter((n) => n.endsWith('.json')).sort();
}

function ownReservationFiles(env) {
  const dir = path.join(env.hostRoot, 'registry', 'goldsettle');
  if (!fs.existsSync(dir)) return [];
  return fs.readdirSync(dir).filter((n) => n.endsWith('.json')).sort();
}

function readJson(filePath) {
  return JSON.parse(fs.readFileSync(filePath, 'utf8'));
}

function assertNoLock(env, label) {
  assert.equal(fs.existsSync(path.join(env.hostRoot, 'admission.lock')), false, `${label}: admission.lock left behind`);
}

function assertNoResidue(env, label) {
  assertNoLock(env, label);
  assert.deepEqual(leaseFiles(env), [], `${label}: leases left behind`);
  assert.deepEqual(ownReservationFiles(env), [], `${label}: Gold registry entries left behind`);
  const telDir = path.join(env.hostRoot, 'telemetry', 'goldsettle');
  assert.equal(fs.existsSync(telDir), false, `${label}: Gold telemetry created`);
  assert.equal(fs.existsSync(path.join(env.hostRoot, 'registry', 'goldsettle')), false, `${label}: Gold registry dir created`);
}

// ---------- independent strict canonical v2 validator (mirrors the frozen contract) ----------

function validateRecord(rec, expected = {}) {
  const problems = [];
  const isObj = (v) => v !== null && typeof v === 'object' && !Array.isArray(v);
  const num = (v) => typeof v === 'number' && Number.isFinite(v);
  const ts = (v) => typeof v === 'string' && UTC_RE.test(v) && !Number.isNaN(Date.parse(v));
  const pct = (v, nullable = false) => (v === null ? nullable : num(v) && v >= 0 && v <= 100);
  const mb = (v) => num(v) && v >= 0;
  const hasExact = (obj, required, optional, label) => {
    const allowed = new Set([...required, ...optional]);
    const keys = Object.keys(obj);
    if (keys.some((k) => !allowed.has(k))) problems.push(`${label}-unknown-or-missing-field`);
    if (required.some((k) => !Object.prototype.hasOwnProperty.call(obj, k))) problems.push(`${label}-missing-field`);
  };
  const DEMAND = ['cpuPct', 'ramPct', 'gpuPct', 'vramPct', 'diskIoPct', 'diskWriteMB'];
  if (!isObj(rec)) return ['not-an-object'];
  if (rec.schema !== DTO) problems.push('schema');
  if (!KINDS.includes(rec.kind)) problems.push('kind');
  if (!NAMESPACES.includes(rec.project)) problems.push('project');
  if (rec.kind === 'admission-lock') {
    hasExact(rec, ['schema', 'kind', 'project', 'sessionId', 'card', 'lane', 'nonce', 'pid', 'acquiredAtUtc', 'heartbeatUtc', 'expiresAtUtc', 'ttlSeconds'], [], 'lock');
    if (!SESSION_ID_RE.test(String(rec.sessionId || ''))) problems.push('lock-sessionId');
    if (!(typeof rec.nonce === 'string' && NONCE_RE.test(rec.nonce))) problems.push('lock-nonce');
    if (!(Number.isInteger(rec.pid) && rec.pid > 0)) problems.push('lock-pid');
    for (const f of ['acquiredAtUtc', 'heartbeatUtc', 'expiresAtUtc']) if (!ts(rec[f])) problems.push('lock-' + f);
    if (!(Number.isInteger(rec.ttlSeconds) && rec.ttlSeconds > 0)) problems.push('lock-ttlSeconds');
    if (ts(rec.acquiredAtUtc) && ts(rec.expiresAtUtc) && Date.parse(rec.expiresAtUtc) - Date.parse(rec.acquiredAtUtc) !== rec.ttlSeconds * 1000) problems.push('lock-expiry-mismatch');
  } else if (rec.kind === 'reservation') {
    hasExact(
      rec,
      ['schema', 'kind', 'project', 'sessionId', 'card', 'lane', 'class', 'state', 'createdAtUtc', 'effectiveSinceUtc', 'heartbeatUtc', 'expiresAtUtc', 'ttlSeconds', 'demand', 'baseSample', 'host', 'toolVersion'],
      ['pending', 'releasedUtc'],
      'reservation'
    );
    if (!CLASSES.includes(rec.class)) problems.push('reservation-class');
    if (!SESSION_ID_RE.test(String(rec.sessionId || ''))) problems.push('reservation-sessionId');
    if (!STATES.includes(rec.state)) problems.push('reservation-state');
    if (rec.state === 'released' && !ts(rec.releasedUtc)) problems.push('reservation-releasedUtc-required');
    if (Object.prototype.hasOwnProperty.call(rec, 'releasedUtc') && rec.state !== 'released') problems.push('reservation-releasedUtc-state');
    for (const f of ['createdAtUtc', 'effectiveSinceUtc', 'heartbeatUtc', 'expiresAtUtc']) if (!ts(rec[f])) problems.push('reservation-' + f);
    if (!(Number.isInteger(rec.ttlSeconds) && rec.ttlSeconds > 0)) problems.push('reservation-ttl');
    if (!isObj(rec.demand) || Object.keys(rec.demand).sort().join(',') !== [...DEMAND].sort().join(',')) problems.push('demand-fields');
    else {
      if (!pct(rec.demand.cpuPct) || !pct(rec.demand.ramPct) || !mb(rec.demand.diskWriteMB)) problems.push('demand-units');
      for (const k of ['gpuPct', 'vramPct', 'diskIoPct']) if (!pct(rec.demand[k], true)) problems.push('demand-unit-' + k);
    }
    if (!isObj(rec.baseSample) || Object.keys(rec.baseSample).sort().join(',') !== ['cpuPct', 'ramUsedPct', 'gpuPct', 'vramPct', 'diskFreeMB'].sort().join(',')) problems.push('baseSample-fields');
    else if (!pct(rec.baseSample.cpuPct) || !pct(rec.baseSample.ramUsedPct) || !mb(rec.baseSample.diskFreeMB) || !pct(rec.baseSample.gpuPct, true) || !pct(rec.baseSample.vramPct, true)) problems.push('baseSample-units');
    if (!isObj(rec.host) || Object.keys(rec.host).sort().join(',') !== ['logicalCpu', 'ramTotalMB', 'gpuPresent'].sort().join(',')) problems.push('host-fields');
    else {
      if (!(Number.isInteger(rec.host.logicalCpu) && rec.host.logicalCpu > 0)) problems.push('host-logicalCpu');
      if (!(mb(rec.host.ramTotalMB) && rec.host.ramTotalMB > 0)) problems.push('host-ramTotalMB');
      if (typeof rec.host.gpuPresent !== 'boolean') problems.push('host-gpuPresent');
    }
    if (Object.prototype.hasOwnProperty.call(rec, 'pending')) {
      if (!Array.isArray(rec.pending)) problems.push('pending-not-array');
      else {
        for (const it of rec.pending) {
          if (!isObj(it) || Object.keys(it).sort().join(',') !== ['cpuPct', 'ramPct', 'gpuPct', 'vramPct', 'diskIoPct', 'diskWriteMB', 'sinceUtc'].sort().join(',')) {
            problems.push('pending-item-fields');
            continue;
          }
          if (!pct(it.cpuPct) || !pct(it.ramPct) || !pct(it.gpuPct, true) || !pct(it.vramPct, true) || !pct(it.diskIoPct, true) || !mb(it.diskWriteMB) || !ts(it.sinceUtc)) problems.push('pending-item-values');
        }
      }
    }
    if (typeof rec.toolVersion !== 'string' || !rec.toolVersion.trim()) problems.push('reservation-toolVersion');
  } else if (rec.kind === 'profile') {
    hasExact(rec, ['schema', 'kind', 'project', 'class', 'demand', 'samples', 'computedAtUtc', 'source', 'toolVersion'], [], 'profile');
    if (!CLASSES.includes(rec.class)) problems.push('profile-class');
    if (!isObj(rec.demand) || Object.keys(rec.demand).sort().join(',') !== [...DEMAND].sort().join(',')) problems.push('profile-demand-fields');
    else if (!pct(rec.demand.cpuPct) || !pct(rec.demand.ramPct) || !pct(rec.demand.gpuPct) || !pct(rec.demand.vramPct) || !pct(rec.demand.diskIoPct) || !mb(rec.demand.diskWriteMB)) problems.push('profile-demand-units');
    if (!isObj(rec.samples) || Object.keys(rec.samples).sort().join(',') !== 'minSamples,n') problems.push('profile-samples-fields');
    else if (!(Number.isInteger(rec.samples.n) && rec.samples.n >= 0 && rec.samples.minSamples === 3)) problems.push('profile-samples-values');
    if (!ts(rec.computedAtUtc)) problems.push('profile-computedAtUtc');
    if (rec.source !== 'measured-telemetry') problems.push('profile-source');
    if (typeof rec.toolVersion !== 'string' || !rec.toolVersion.trim()) problems.push('profile-toolVersion');
  } else if (rec.kind === 'telemetry-sample') {
    hasExact(rec, ['schema', 'kind', 'project', 'sessionId', 'card', 'sampledAtUtc', 'sample'], [], 'telemetry-sample');
    if (!SESSION_ID_RE.test(String(rec.sessionId || ''))) problems.push('telemetry-sessionId');
    if (!ts(rec.sampledAtUtc)) problems.push('telemetry-sampledAtUtc');
    const s = rec.sample;
    if (!isObj(s) || Object.keys(s).sort().join(',') !== ['cpuPct', 'ramUsedPct', 'ramFreeMB', 'gpuPct', 'vramPct', 'diskFreeMB', 'diskIoPct', 'logicalCpu', 'ramTotalMB', 'gpuPresent'].sort().join(',')) problems.push('telemetry-sample-body-fields');
    else {
      if (!pct(s.cpuPct) || !pct(s.ramUsedPct) || !mb(s.ramFreeMB) || !mb(s.diskFreeMB)) problems.push('telemetry-sample-units');
      for (const k of ['gpuPct', 'vramPct', 'diskIoPct']) if (!pct(s[k], true)) problems.push('telemetry-sample-unit-' + k);
      if (!(Number.isInteger(s.logicalCpu) && s.logicalCpu > 0)) problems.push('telemetry-logicalCpu');
      if (!(mb(s.ramTotalMB) && s.ramTotalMB > 0)) problems.push('telemetry-ramTotalMB');
      if (typeof s.gpuPresent !== 'boolean') problems.push('telemetry-gpuPresent');
    }
  } else if (rec.kind === 'release') {
    hasExact(rec, ['schema', 'kind', 'project', 'sessionId', 'card', 'releasedAtUtc'], [], 'release');
    if (!SESSION_ID_RE.test(String(rec.sessionId || ''))) problems.push('release-sessionId');
    if (!ts(rec.releasedAtUtc)) problems.push('release-releasedAtUtc');
  }
  if (expected.project !== undefined && rec.project !== expected.project) problems.push('project-mismatch');
  if (expected.sessionId !== undefined && rec.sessionId !== expected.sessionId) problems.push('sessionId-mismatch');
  if (expected.card !== undefined && rec.card !== expected.card) problems.push('card-mismatch');
  return problems;
}

function assertCanonical(rec, expected, label) {
  const problems = validateRecord(rec, expected);
  assert.deepEqual(problems, [], `${label}: independent strict v2 validator rejected record: ${problems.join(', ')}`);
}

// ---------- fixtures ----------

function canonicalDemand(overrides = {}) {
  return { cpuPct: 25, ramPct: 1.5625, gpuPct: 0, vramPct: 0, diskIoPct: 0, diskWriteMB: 64, ...overrides };
}

function writeProfile(env, project, cls, demand, overrides = {}) {
  const dir = path.join(env.hostRoot, 'profiles', project);
  fs.mkdirSync(dir, { recursive: true });
  const profile = {
    schema: DTO,
    kind: 'profile',
    project,
    class: cls,
    demand: { ...demand },
    samples: { n: 4, minSamples: 3 },
    computedAtUtc: NOW,
    source: 'measured-telemetry',
    toolVersion: project === 'goldsettle' ? TOOL_VERSION : 'proc06-host-admission-2.0',
    ...overrides,
  };
  const filePath = path.join(dir, `${cls}.json`);
  fs.writeFileSync(filePath, JSON.stringify(profile, null, 2));
  return { profile, filePath };
}

function baseReservation(overrides = {}) {
  const sessionId = overrides.sessionId || 'PROC-06';
  const project = overrides.project || 'pmcopilot';
  const state = overrides.state || 'reserved';
  const record = {
    schema: DTO,
    kind: 'reservation',
    project,
    sessionId,
    card: overrides.card || 'PROC-06',
    lane: overrides.lane || 'engineering',
    class: overrides.class || 'db-free-engineering',
    state,
    createdAtUtc: NOW,
    effectiveSinceUtc: NOW,
    heartbeatUtc: NOW,
    expiresAtUtc: EXPIRES,
    ttlSeconds: 3600,
    demand: { cpuPct: 5, ramPct: 4, gpuPct: null, vramPct: null, diskIoPct: null, diskWriteMB: 12.5 },
    baseSample: { cpuPct: 15, ramUsedPct: 57.5, gpuPct: null, vramPct: null, diskFreeMB: 106900 },
    host: { logicalCpu: 8, ramTotalMB: 31788, gpuPresent: false },
    pending: [],
    toolVersion: project === 'goldsettle' ? TOOL_VERSION : 'proc06-host-admission-2.0',
    ...overrides,
    project,
    sessionId,
  };
  if (state === 'released') record.releasedUtc = overrides.releasedUtc || NOW;
  else delete record.releasedUtc;
  return record;
}

function writeReservation(env, project, sessionId, overrides = {}) {
  const dir = path.join(env.hostRoot, 'registry', project);
  fs.mkdirSync(dir, { recursive: true });
  const record = baseReservation({ ...overrides, project, sessionId });
  const filePath = path.join(dir, `${sessionId}.json`);
  fs.writeFileSync(filePath, JSON.stringify(record, null, 2));
  return { record, filePath };
}

function sampleBody(overrides = {}) {
  return {
    cpuPct: 20,
    ramUsedPct: 60,
    ramFreeMB: 12715.2,
    gpuPct: null,
    vramPct: null,
    diskFreeMB: 106800,
    diskIoPct: null,
    logicalCpu: 8,
    ramTotalMB: 31788,
    gpuPresent: false,
    ...overrides,
  };
}

function telemetrySampleRecord(project, sessionId, card, sampledAtUtc, body = {}) {
  return {
    schema: DTO,
    kind: 'telemetry-sample',
    project,
    sessionId,
    card,
    sampledAtUtc,
    sample: sampleBody(body),
  };
}

function telemetryReleaseRecord(project, sessionId, card, releasedAtUtc) {
  return { schema: DTO, kind: 'release', project, sessionId, card, releasedAtUtc };
}

function writeTelemetry(env, project, sessionId, lines) {
  const dir = path.join(env.hostRoot, 'telemetry', project);
  fs.mkdirSync(dir, { recursive: true });
  const filePath = path.join(dir, `${sessionId}.jsonl`);
  fs.writeFileSync(filePath, lines.map((l) => JSON.stringify(l)).join('\n') + '\n');
  return filePath;
}

function writeRawLease(env, resource, overrides = {}) {
  fs.mkdirSync(env.locks, { recursive: true });
  const lease = {
    schema: 'goldsettle-lane-lease-v1',
    resource,
    task: 'HOLD',
    lane: 'l1',
    branch: 'plan/rev4.11/HOLD',
    pid: ALIVE_PID,
    acquiredAt: NOW,
    heartbeatAt: NOW,
    expiresAt: EXPIRES,
    ttlSeconds: 3600,
    ...overrides,
  };
  const filePath = path.join(env.locks, resource.replace(/[^A-Za-z0-9._-]/g, '-') + '.json');
  fs.writeFileSync(filePath, JSON.stringify(lease, null, 2));
  return filePath;
}

function snapshotTree(root) {
  if (!fs.existsSync(root)) return { exists: false };
  const out = {};
  const walk = (dir) => {
    for (const d of fs.readdirSync(dir, { withFileTypes: true })) {
      const p = path.join(dir, d.name);
      const rel = path.relative(root, p).replace(/\\/g, '/');
      if (d.isDirectory()) walk(p);
      else out[rel] = crypto.createHash('sha256').update(fs.readFileSync(p)).digest('hex');
    }
  };
  walk(root);
  return { exists: true, files: out };
}

function writeCalibrationSession(dir, sessionId, card, samples, opts = {}) {
  const lines = [];
  for (const s of samples) {
    const record = telemetrySampleRecord('goldsettle', sessionId, card, s.at, s.sample);
    if (opts.mutateRecord) opts.mutateRecord(record, lines.length);
    lines.push(record);
  }
  if (opts.releaseAt) lines.push(telemetryReleaseRecord('goldsettle', sessionId, card, opts.releaseAt));
  if (opts.extraLine) lines.push(opts.extraLine);
  const filePath = path.join(dir, `${sessionId}.jsonl`);
  fs.writeFileSync(filePath, lines.map((l) => (typeof l === 'string' ? l : JSON.stringify(l))).join('\n') + '\n');
  return filePath;
}

async function step(name, fn) {
  try {
    await fn();
    results.push({ name, status: 'pass' });
    console.log(`PASS ${name}`);
  } catch (error) {
    results.push({ name, status: 'fail', error: error.message });
    console.error(`FAIL ${name}: ${error.message}`);
  }
}

async function main() {
  const realRootBefore = snapshotTree(REAL_HOST_ROOT);
  console.log(`real shared root before tests: ${realRootBefore.exists ? `exists (${Object.keys(realRootBefore.files).length} file(s))` : 'absent'}`);

  // ---------- E2E-V12-1: Gold CLI reads PM canonical v2 fixtures; 75% projection / no double-count / fail-closed ----------
  await step('E2E-V12-1 Gold CLI reads PM canonical v2 lock/reservation/profile/telemetry fixtures; projection/no-double-count', () => {
    const env = makeEnv();
    writeProfile(env, 'goldsettle', 'db-free-engineering', canonicalDemand({ cpuPct: 25, ramPct: 1.5625, diskWriteMB: 64 }));
    const pmProfile = writeProfile(env, 'pmcopilot', 'db-free-engineering', { cpuPct: 8, ramPct: 6, gpuPct: 0, vramPct: 0, diskIoPct: 1, diskWriteMB: 50 });
    assertCanonical(pmProfile.profile, { project: 'pmcopilot', class: 'db-free-engineering' }, 'PM profile fixture');
    // PM active reservation (ignored for pending; active load is already in M)
    const pmActive = writeReservation(env, 'pmcopilot', 'PROC-06', {
      card: 'PROC-06',
      lane: 'engineering',
      state: 'active',
      effectiveSinceUtc: NOW,
      demand: { cpuPct: 8, ramPct: 6, gpuPct: 0, vramPct: 0, diskIoPct: 1, diskWriteMB: 50 },
    });
    assertCanonical(pmActive.record, { project: 'pmcopilot', sessionId: 'PROC-06' }, 'PM active reservation fixture');
    // PM reserved reservation within 120 s -> pending-unreflected (counted once, including diskWriteMB)
    const pmReserved = writeReservation(env, 'pmcopilot', 'PROC-07', {
      card: 'PROC-07',
      lane: 'engineering',
      state: 'reserved',
      effectiveSinceUtc: NOW,
      demand: { cpuPct: 5, ramPct: 4, gpuPct: null, vramPct: null, diskIoPct: null, diskWriteMB: 12.5 },
    });
    assertCanonical(pmReserved.record, { project: 'pmcopilot', sessionId: 'PROC-07' }, 'PM reserved reservation fixture');
    const pmTelemetry = writeTelemetry(env, 'pmcopilot', 'PROC-06', [
      telemetrySampleRecord('pmcopilot', 'PROC-06', 'PROC-06', NOW, { cpuPct: 21.5, ramUsedPct: 59, ramFreeMB: 13040, gpuPct: 0, vramPct: 0, diskFreeMB: 107100, diskIoPct: 2.5, logicalCpu: 8, ramTotalMB: 31788, gpuPresent: true }),
      telemetryReleaseRecord('pmcopilot', 'PROC-06', 'PROC-06', NOW),
    ]);
    const before = {
      active: fs.readFileSync(pmActive.filePath, 'utf8'),
      reserved: fs.readFileSync(pmReserved.filePath, 'utf8'),
      profile: fs.readFileSync(pmProfile.filePath, 'utf8'),
      telemetry: fs.readFileSync(pmTelemetry, 'utf8'),
    };
    writeTracker(env, [v10Done(), task('A', { resources: ['prep-a'], ownedFiles: ['scripts/a.mjs'] })]);
    // measured CPU 30% + pending 5% + new 25% = 60%; RAM 62.5% + pending 4% + new 1.5625% = 68.0625%
    writeProbe(env, { cpu: { cores: 8, busyPct: 30 }, memory: { totalBytes: 32 * GIB, usedBytes: 20 * GIB } });
    const allow = check(env, 'A');
    assertAllow(allow, 'E2E-V12-1 allow reading PM canonical fixtures');
    assert.equal(allow.json.hostAdmission.contract, DTO);
    assert.equal(allow.json.hostAdmission.reservations.foreign.length, 2);
    const fActive = allow.json.hostAdmission.reservations.foreign.find((r) => r.file === 'pmcopilot/PROC-06.json');
    const fReserved = allow.json.hostAdmission.reservations.foreign.find((r) => r.file === 'pmcopilot/PROC-07.json');
    assert.equal(fActive.pendingCounted, false);
    assert.equal(fReserved.pendingCounted, true);
    const proj = allow.json.hostAdmission.projection;
    assert.equal(proj.cpu.measuredBusyPct, 30);
    assert.equal(proj.cpu.pendingUnreflectedPct, 5);
    assert.equal(proj.cpu.newIncrementalPct, 25);
    assert.equal(proj.cpu.projectedPct, 60);
    assert.equal(proj.ram.measuredUsedPct, 62.5);
    assert.equal(proj.ram.pendingUnreflectedPct, 4);
    assert.equal(proj.ram.newIncrementalPct, 1.5625);
    assert.equal(proj.ram.projectedPct, 68.0625);
    assert.equal(allow.json.hostAdmission.pendingUnreflected.diskWriteMB, 12.5);
    assert.equal(proj.volumes.find((v) => v.volume === WORKTREE_VOL).projectedWritesMB, 76.5);
    // exact 75% boundary: 45% + 5% + 25% = 75 allowed; 45.01% -> 75.01% refused
    writeProbe(env, { cpu: { cores: 8, busyPct: 45 }, memory: { totalBytes: 32 * GIB, usedBytes: 20 * GIB } });
    assertAllow(check(env, 'A'), 'E2E-V12-1 exact 75% boundary');
    writeProbe(env, { cpu: { cores: 8, busyPct: 45.01 }, memory: { totalBytes: 32 * GIB, usedBytes: 20 * GIB } });
    assertRefuse(check(env, 'A'), /host CPU projection 75\.01% exceeds 75% of 8 logical CPUs \(measured 45\.01% \+ pending-unreflected 5% \+ profile-new 25%/, 'E2E-V12-1 over 75% refusal');
    // foreign entries remain byte-identical (read-only)
    assert.equal(fs.readFileSync(pmActive.filePath, 'utf8'), before.active);
    assert.equal(fs.readFileSync(pmReserved.filePath, 'utf8'), before.reserved);
    assert.equal(fs.readFileSync(pmProfile.filePath, 'utf8'), before.profile);
    assert.equal(fs.readFileSync(pmTelemetry, 'utf8'), before.telemetry);
    assertNoResidue(env, 'E2E-V12-1 no Gold residue');
  });

  // ---------- E2E-V12-2: Gold CLI writes canonical v2 reservation/profile/telemetry accepted by strict PM-v2 reader ----------
  await step('E2E-V12-2 Gold CLI writes canonical v2 reservation/active/released + telemetry accepted by strict PM-v2-shaped validator', () => {
    const env = makeEnv();
    writeProfile(env, 'goldsettle', 'db-free-engineering', canonicalDemand({ cpuPct: 25, ramPct: 1.5625, diskWriteMB: 64 }));
    writeTracker(env, [v10Done(), task('A', { resources: ['prep-a'], ownedFiles: ['scripts/a.mjs'] })]);
    writeProbe(env);
    const pid = spawnSleeper();
    const got = acquire(env, 'A', 'l1', 'plan/rev4.11/A', pid);
    assertAllow(got, 'E2E-V12-2 acquire');
    const resFile = ownReservationFiles(env)[0];
    assert.ok(resFile && resFile.endsWith('.json'));
    const resPath = path.join(env.hostRoot, 'registry', 'goldsettle', resFile);
    const reserved = readJson(resPath);
    assertCanonical(reserved, { project: 'goldsettle' }, 'E2E-V12-2 reserved reservation');
    assert.equal(reserved.sessionId, resFile.slice(0, -5));
    assert.equal(reserved.sessionId, got.json.sessionId);
    assert.equal(reserved.state, 'reserved');
    assert.equal(reserved.class, 'db-free-engineering');
    assert.equal(reserved.card, 'A');
    assert.equal(reserved.lane, 'l1');
    assert.deepEqual(reserved.demand, canonicalDemand({ cpuPct: 25, ramPct: 1.5625, diskWriteMB: 64 }));
    assert.equal(reserved.baseSample.cpuPct, 20);
    assert.equal(reserved.baseSample.diskFreeMB, Math.round((100 * GIB / 1e6) * 1000) / 1000);
    assert.equal(reserved.host.logicalCpu, 8);
    assert.equal(reserved.project, 'goldsettle');
    assert.equal(reserved.kind, 'reservation');
    assert.equal(reserved.schema, DTO);

    // heartbeat -> active + canonical telemetry-sample
    const beat = runJson(['heartbeat', '--task', 'A', '--lane', 'l1', '--branch', 'plan/rev4.11/A', '--ttl-seconds', '120', ...baseArgs(env), ...probeArgs(env)]);
    assert.equal(beat.status, 0, `heartbeat: ${beat.stdout.slice(0, 500)} stderr=${beat.stderr.slice(0, 200)}`);
    assert.equal(beat.json.decision, 'ALLOW');
    const active = readJson(resPath);
    assertCanonical(active, { project: 'goldsettle', sessionId: reserved.sessionId, card: 'A' }, 'E2E-V12-2 active reservation');
    assert.equal(active.state, 'active');
    assert.equal(active.expiresAtUtc, '2027-01-01T12:02:00.000Z');
    const telPath = path.join(env.hostRoot, 'telemetry', 'goldsettle', `${reserved.sessionId}.jsonl`);
    assert.equal(fs.existsSync(telPath), true);
    const tel = fs.readFileSync(telPath, 'utf8').trim().split('\n').map((l) => JSON.parse(l));
    assert.equal(tel.length, 1);
    assertCanonical(tel[0], { project: 'goldsettle', sessionId: reserved.sessionId, card: 'A' }, 'E2E-V12-2 telemetry-sample');
    assert.equal(tel[0].kind, 'telemetry-sample');
    assert.equal(tel[0].sample.cpuPct, 20);
    assert.equal(tel[0].sample.ramUsedPct, 37.5);
    assert.equal(tel[0].sample.gpuPresent, true);
    assert.equal(tel[0].sample.gpuPct, 10);

    // release -> state released + releasedUtc, file retained, release telemetry line
    const rel = runJson(['release', '--task', 'A', '--lane', 'l1', ...baseArgs(env)]);
    assert.equal(rel.status, 0, `release: ${rel.stdout}`);
    assert.equal(fs.existsSync(resPath), true, 'released entry retained in place');
    assert.deepEqual(ownReservationFiles(env), [resFile]);
    const released = readJson(resPath);
    assertCanonical(released, { project: 'goldsettle', sessionId: reserved.sessionId, card: 'A' }, 'E2E-V12-2 released reservation');
    assert.equal(released.state, 'released');
    assert.equal(released.releasedUtc, NOW);
    const tel2 = fs.readFileSync(telPath, 'utf8').trim().split('\n').map((l) => JSON.parse(l));
    assert.equal(tel2.length, 2);
    assertCanonical(tel2[1], { project: 'goldsettle', sessionId: reserved.sessionId, card: 'A' }, 'E2E-V12-2 release telemetry');
    assert.equal(tel2[1].kind, 'release');
    assert.deepEqual(leaseFiles(env), []);
    assertNoLock(env, 'E2E-V12-2');
    // re-acquire of a retained released session is refused (retention preserved; no silent overwrite)
    const reacquire = acquire(env, 'A', 'l1', 'plan/rev4.11/A', pid);
    assertRefuse(reacquire, /is already released and retained for 30 days; use a new session or cleanup-released after retention/, 'E2E-V12-2 released retention blocks silent overwrite');
  });

  // ---------- E2E-V12-3: shared admission.lock atomic race + PM-shaped holder wait + refusal residue ----------
  await step('E2E-V12-3 shared admission.lock atomic race exactly one ALLOW; PM-shaped holder wait; refusal leaves no residue', async () => {
    // (a) atomic race: two concurrent Gold acquires for the same task -> exactly one ALLOW
    const env = makeEnv();
    writeProfile(env, 'goldsettle', 'db-free-engineering', canonicalDemand());
    writeTracker(env, [v10Done(), task('A', { resources: ['prep-a'], ownedFiles: ['scripts/a.mjs'] })]);
    writeProbe(env);
    const pid1 = spawnSleeper();
    const pid2 = spawnSleeper();
    const base = baseArgs(env);
    const probe = probeArgs(env);
    const args1 = ['acquire', '--task', 'A', '--lane', 'l1', '--branch', 'plan/rev4.11/A', '--pid', String(pid1), '--ttl-seconds', '3600', ...base, ...probe];
    const args2 = ['acquire', '--task', 'A', '--lane', 'l2', '--branch', 'plan/rev4.11/A', '--pid', String(pid2), '--ttl-seconds', '3600', ...base, ...probe];
    const [r1, r2] = await Promise.all([runCliAsync(args1), runCliAsync(args2)]);
    const allows = [r1, r2].filter((r) => r.status === 0);
    const refuses = [r1, r2].filter((r) => r.status === 2);
    assert.equal(allows.length, 1, `atomic race must admit exactly one (statuses ${r1.status}, ${r2.status}; ${r1.stdout.slice(0, 300)} | ${r2.stdout.slice(0, 300)})`);
    assert.equal(refuses.length, 1, 'atomic race must refuse the loser');
    const loser = (refuses[0].json && refuses[0].json.blockers ? refuses[0].json.blockers : []).join('\n');
    assert.match(loser, /host admission lock held by project goldsettle|duplicate task A|duplicate lane/, `loser blocker: ${loser}`);
    assert.deepEqual(leaseFiles(env), ['prep-a.json']);
    assert.equal(ownReservationFiles(env).length, 1);
    assertNoLock(env, 'E2E-V12-3 race');

    // (b) PM-shaped canonical lock holder (short-lived real process) -> Gold waits <= 5 s then ALLOWs
    const waitEnv = makeEnv();
    writeProfile(waitEnv, 'goldsettle', 'db-free-engineering', canonicalDemand());
    writeTracker(waitEnv, [v10Done(), task('A', { resources: ['prep-a'], ownedFiles: ['scripts/a.mjs'] })]);
    writeProbe(waitEnv);
    const holderScript = `
const fs=require('fs'),path=require('path');
const p=path.join(process.argv[1],'admission.lock');
const lock={schema:'pmcopilot-host-admission/2.0',kind:'admission-lock',project:'pmcopilot',sessionId:'PROC-06',card:'PROC-06',lane:'engineering',nonce:'${'b'.repeat(32)}',pid:process.pid,acquiredAtUtc:'${NOW}',heartbeatUtc:'${NOW}',expiresAtUtc:'2027-01-01T12:01:00.000Z',ttlSeconds:60};
fs.mkdirSync(process.argv[1],{recursive:true});
fs.writeFileSync(p,JSON.stringify(lock,null,2));
setTimeout(()=>{try{fs.unlinkSync(p);}catch{}},600);
`;
    const holder = spawn(process.execPath, ['-e', holderScript, waitEnv.hostRoot], { stdio: 'ignore', windowsHide: true });
    sleepers.push(holder);
    await new Promise((r) => setTimeout(r, 150));
    const lockBody = readJson(path.join(waitEnv.hostRoot, 'admission.lock'));
    assertCanonical(lockBody, { project: 'pmcopilot', sessionId: 'PROC-06' }, 'PM-shaped lock holder fixture');
    const started = Date.now();
    const waited = check(waitEnv, 'A');
    const elapsed = Date.now() - started;
    assertAllow(waited, 'E2E-V12-3 Gold waits for PM-shaped lock holder then ALLOWs');
    assert.ok(elapsed >= 250 && elapsed < 5500, `expected bounded wait <= 5 s after PM lock release; elapsed ${elapsed}ms`);
    assertNoLock(waitEnv, 'E2E-V12-3 after PM holder wait');

    // (c) refusal leaves no lease/registry/telemetry/lock on a clean environment
    const clean = makeEnv();
    writeProfile(clean, 'goldsettle', 'db-free-engineering', canonicalDemand({ cpuPct: 100 }));
    writeTracker(clean, [v10Done(), task('OVER', { resources: ['prep-over'], ownedFiles: ['scripts/over.mjs'] })]);
    writeProbe(clean);
    const refused = acquire(clean, 'OVER', 'l1', 'plan/rev4.11/OVER', spawnSleeper());
    assertRefuse(refused, /host CPU projection .* exceeds 75%/, 'E2E-V12-3 over-75 refusal');
    assertNoResidue(clean, 'E2E-V12-3 refusal residue');
    assert.equal(fs.existsSync(clean.locks), false, 'refused acquire created no lease dir');
    assert.equal(fs.existsSync(path.join(clean.hostRoot, 'registry')), false, 'refused acquire created no registry');
    assert.equal(fs.existsSync(path.join(clean.hostRoot, 'telemetry')), false, 'refused acquire created no telemetry');
  });

  // ---------- E2E-V12-4: released-state and gold-absent lifecycle ----------
  await step('E2E-V12-4 released retention/own-only cleanup, gold-absent not misreported, foreign entries read-only', () => {
    // (a) gold-absent: root exists with PM canonical entries only; Gold namespace genuinely absent
    const env = makeEnv();
    writeProfile(env, 'goldsettle', 'db-free-engineering', canonicalDemand({ cpuPct: 25, ramPct: 1.5625 }));
    writeProfile(env, 'pmcopilot', 'db-free-engineering', { cpuPct: 8, ramPct: 6, gpuPct: 0, vramPct: 0, diskIoPct: 1, diskWriteMB: 50 });
    const pmRes = writeReservation(env, 'pmcopilot', 'PROC-06', {
      card: 'PROC-06',
      lane: 'engineering',
      state: 'reserved',
      effectiveSinceUtc: NOW,
      demand: { cpuPct: 5, ramPct: 4, gpuPct: null, vramPct: null, diskIoPct: null, diskWriteMB: 12.5 },
    });
    const pmTel = writeTelemetry(env, 'pmcopilot', 'PROC-06', [
      telemetrySampleRecord('pmcopilot', 'PROC-06', 'PROC-06', NOW),
      telemetryReleaseRecord('pmcopilot', 'PROC-06', 'PROC-06', NOW),
    ]);
    const pmResRaw = fs.readFileSync(pmRes.filePath, 'utf8');
    const pmTelRaw = fs.readFileSync(pmTel, 'utf8');
    writeTracker(env, [v10Done(), task('A', { resources: ['prep-a'], ownedFiles: ['scripts/a.mjs'] })]);
    writeProbe(env);
    assert.equal(fs.existsSync(path.join(env.hostRoot, 'registry', 'goldsettle')), false);
    assert.equal(fs.existsSync(path.join(env.hostRoot, 'telemetry', 'goldsettle')), false);
    const absentCheck = check(env, 'A');
    assertAllow(absentCheck, 'E2E-V12-4 gold-absent check allow (foreign pending only, no fabricated Gold load)');
    assert.equal(absentCheck.json.hostAdmission.goldNamespaceAbsent, true);
    assert.deepEqual(absentCheck.json.hostAdmission.reservations.own, []);
    assert.equal(absentCheck.json.hostAdmission.reservations.foreign[0].pendingCounted, true);
    assert.equal(absentCheck.json.hostAdmission.projection.cpu.projectedPct, 50); // 20 measured + 5 foreign pending + 25 new
    assert.equal(fs.existsSync(path.join(env.hostRoot, 'registry', 'goldsettle')), false, 'check does not create the absent Gold namespace');
    assert.equal(fs.existsSync(path.join(env.hostRoot, 'telemetry', 'goldsettle')), false);
    assertNoLock(env, 'E2E-V12-4 gold-absent check');
    const statusAbsent = runJson(['status', ...baseArgs(env)]);
    assert.equal(statusAbsent.status, 0);
    assert.equal(statusAbsent.json.hostAdmission.ownNamespace.absent, true);
    assert.deepEqual(statusAbsent.json.hostAdmission.reservations, []);
    const absentClean = runJson(['cleanup-released', ...baseArgs(env)]);
    assert.equal(absentClean.status, 0);
    assert.equal(absentClean.json.decision, 'ALLOW');
    assert.equal(absentClean.json.goldNamespaceAbsent, true);
    assertNoLock(env, 'E2E-V12-4 gold-absent cleanup');
    assert.equal(fs.readFileSync(pmRes.filePath, 'utf8'), pmResRaw);
    assert.equal(fs.readFileSync(pmTel, 'utf8'), pmTelRaw);

    // (b) acquire/heartbeat/release -> released retained; foreign released never deleted; own-only cleanup
    const pid = spawnSleeper();
    assertAllow(acquire(env, 'A', 'l1', 'plan/rev4.11/A', pid), 'E2E-V12-4 acquire');
    assert.equal(ownReservationFiles(env).length, 1);
    const ownPath = path.join(env.hostRoot, 'registry', 'goldsettle', ownReservationFiles(env)[0]);
    const reserved = readJson(ownPath);
    assertCanonical(reserved, { project: 'goldsettle', card: 'A' }, 'E2E-V12-4 own reservation');
    const beat = runJson(['heartbeat', '--task', 'A', '--lane', 'l1', '--branch', 'plan/rev4.11/A', '--ttl-seconds', '120', ...baseArgs(env), ...probeArgs(env)]);
    assert.equal(beat.status, 0);
    const rel = runJson(['release', '--task', 'A', '--lane', 'l1', ...baseArgs(env)]);
    assert.equal(rel.status, 0);
    const released = readJson(ownPath);
    assertCanonical(released, { project: 'goldsettle', card: 'A' }, 'E2E-V12-4 released');
    assert.equal(released.state, 'released');
    assert.equal(released.releasedUtc, NOW);
    assert.equal(fs.existsSync(ownPath), true, 'released reservation retained in place');
    // released entry with large demand is ignored for projection/pending
    const later = '2027-02-01T12:00:00.000Z'; // NOW + 31 days
    const foreignReleased = writeReservation(env, 'pmcopilot', 'PROC-03', {
      card: 'PROC-03',
      lane: 'review',
      class: 'non-engineering',
      state: 'released',
      releasedUtc: '2026-12-01T00:00:00.000Z',
      demand: { cpuPct: 90, ramPct: 90, gpuPct: null, vramPct: null, diskIoPct: null, diskWriteMB: 90 },
    });
    const foreignReleasedRaw = fs.readFileSync(foreignReleased.filePath, 'utf8');
    // recent own released (not past retention at cleanup time)
    const recent = writeReservation(env, 'goldsettle', 'recent-rel', {
      project: 'goldsettle',
      sessionId: 'recent-rel',
      card: 'RECENT',
      lane: 'lrecent',
      state: 'released',
      releasedUtc: '2027-02-01T00:00:00.000Z',
    });
    // released entries ignored for demand; check still ALLOW
    const afterReleased = check(env, 'A');
    assertAllow(afterReleased, 'E2E-V12-4 released ignored for pending/projection');
    assert.equal(afterReleased.json.hostAdmission.reservations.own.filter((r) => r.state === 'released').length, 2);
    assert.ok(afterReleased.json.hostAdmission.reservations.own.every((r) => r.state !== 'released' || r.ignored === true));
    assert.equal(afterReleased.json.hostAdmission.projection.cpu.pendingUnreflectedPct, 5); // only PM reserved PROC-06
    // cleanup dry-run at NOW+31d
    const dry = runJson(['cleanup-released', ...baseArgs(env), '--now', later]);
    assert.equal(dry.status, 0, dry.stdout);
    assert.equal(dry.json.decision, 'ALLOW');
    assert.deepEqual(dry.json.removed, []);
    assert.ok(dry.json.eligible.some((e) => e.sessionId === reserved.sessionId));
    assert.ok(dry.json.retained.some((e) => e.sessionId === 'recent-rel' && /retention 30 days not elapsed/.test(e.reason)));
    assert.equal(fs.existsSync(ownPath), true, 'dry-run removes nothing');
    // apply at NOW+31d
    const applied = runJson(['cleanup-released', '--apply', ...baseArgs(env), '--now', later]);
    assert.equal(applied.status, 0, applied.stdout);
    assert.equal(applied.json.decision, 'ALLOW');
    assert.ok(applied.json.removed.some((e) => e.sessionId === reserved.sessionId));
    assert.equal(fs.existsSync(ownPath), false, 'own released entry after 30-day retention removed with --apply');
    assert.equal(fs.existsSync(recent.filePath), true, 'recent released retained');
    assert.equal(fs.existsSync(foreignReleased.filePath), true, 'foreign released entry never deleted');
    assert.equal(fs.readFileSync(foreignReleased.filePath, 'utf8'), foreignReleasedRaw, 'foreign released entry byte-identical');
    assert.equal(fs.readFileSync(pmRes.filePath, 'utf8'), pmResRaw, 'foreign active entry byte-identical');
    assert.equal(fs.readFileSync(pmTel, 'utf8'), pmTelRaw, 'foreign telemetry byte-identical');
    assertNoLock(env, 'E2E-V12-4 cleanup');
  });

  // ---------- E2E-V12-5: calibrate from measured telemetry only ----------
  await step('E2E-V12-5 calibrate derives canonical profile from measured telemetry only; missing/unknown/ambiguous/stale fails closed', () => {
    const env = makeEnv();
    writeTracker(env, [v10Done(), task('A', { resources: ['prep-a'], ownedFiles: ['scripts/a.mjs'] })]);
    const inputDir = path.join(env.dir, 'calibration-input');
    fs.mkdirSync(inputDir, { recursive: true });
    // 3 sessions, all measurements inside maxAgeSeconds 3600 of NOW; gpuPresent=false (null GPU/diskIo -> not-applicable 0)
    const f1 = writeCalibrationSession(inputDir, 'cal-s1', 'C-1', [
      { at: '2027-01-01T11:30:00.000Z', sample: { cpuPct: 10, ramUsedPct: 40, diskFreeMB: 1000 } },
      { at: '2027-01-01T11:40:00.000Z', sample: { cpuPct: 25, ramUsedPct: 44, diskFreeMB: 900 } },
      { at: '2027-01-01T11:45:00.000Z', sample: { cpuPct: 20, ramUsedPct: 42.5, diskFreeMB: 940 } },
    ]);
    const f2 = writeCalibrationSession(inputDir, 'cal-s2', 'C-2', [
      { at: '2027-01-01T11:31:00.000Z', sample: { cpuPct: 12, ramUsedPct: 41, diskFreeMB: 1200 } },
      { at: '2027-01-01T11:41:00.000Z', sample: { cpuPct: 32, ramUsedPct: 49, diskFreeMB: 1100 } },
    ]);
    const f3 = writeCalibrationSession(
      inputDir,
      'cal-s3',
      'C-3',
      [
        { at: '2027-01-01T11:32:00.000Z', sample: { cpuPct: 11, ramUsedPct: 40, diskFreeMB: 2000 } },
        { at: '2027-01-01T11:42:00.000Z', sample: { cpuPct: 21, ramUsedPct: 45, diskFreeMB: 1950 } },
      ],
      { releaseAt: '2027-01-01T11:50:00.000Z' }
    );
    // deltas: s1 cpu15/ram4/diskWrite100 ; s2 cpu20/ram8/diskWrite100 ; s3 cpu10/ram5/diskWrite50 -> p95(n=3)=max
    const calArgs = (cls, files, extra = []) => ['calibrate', '--class', cls, ...files.flatMap((f) => ['--telemetry', f]), '--max-age-seconds', '3600', ...baseArgs(env), ...extra];
    const cal1 = runJson(calArgs('db-free-engineering', [f1, f2, f3]));
    assert.equal(cal1.status, 0, `calibrate: ${cal1.stdout} stderr=${cal1.stderr}`);
    assert.equal(cal1.json.decision, 'ALLOW');
    assert.deepEqual(cal1.json.profile.demand, { cpuPct: 20, ramPct: 8, gpuPct: 0, vramPct: 0, diskIoPct: 0, diskWriteMB: 100 });
    assert.deepEqual(cal1.json.profile.samples, { n: 3, minSamples: 3 });
    assert.equal(cal1.json.profile.source, 'measured-telemetry');
    assert.equal(cal1.json.profile.project, 'goldsettle');
    assert.equal(cal1.json.profile.class, 'db-free-engineering');
    assert.equal(cal1.json.profile.computedAtUtc, NOW);
    assert.equal(cal1.json.profile.toolVersion, TOOL_VERSION);
    assert.equal(cal1.json.sessions.length, 3);
    assert.equal(cal1.json.sessions[0].delta.diskWriteMB, 100);
    const profilePath = path.join(env.hostRoot, 'profiles', 'goldsettle', 'db-free-engineering.json');
    assert.equal(fs.existsSync(profilePath), true);
    const written = readJson(profilePath);
    assertCanonical(written, { project: 'goldsettle', class: 'db-free-engineering' }, 'E2E-V12-5 calibrated db-free profile');
    assert.deepEqual(written.demand, cal1.json.profile.demand);
    assertNoLock(env, 'E2E-V12-5 calibrate');

    // gpuPresent=true sessions with numeric GPU/VRAM/diskIo -> measured numeric p95 (not fabricated)
    const g1 = writeCalibrationSession(inputDir, 'gpu-s1', 'G-1', [
      { at: '2027-01-01T11:30:00.000Z', sample: { cpuPct: 10, ramUsedPct: 40, diskFreeMB: 1000, gpuPresent: true, gpuPct: 10, vramPct: 5, diskIoPct: 5 } },
      { at: '2027-01-01T11:40:00.000Z', sample: { cpuPct: 18, ramUsedPct: 43, diskFreeMB: 980, gpuPresent: true, gpuPct: 30, vramPct: 25, diskIoPct: 20 } },
    ]);
    const g2 = writeCalibrationSession(inputDir, 'gpu-s2', 'G-2', [
      { at: '2027-01-01T11:31:00.000Z', sample: { cpuPct: 11, ramUsedPct: 41, diskFreeMB: 2000, gpuPresent: true, gpuPct: 10, vramPct: 5, diskIoPct: 5 } },
      { at: '2027-01-01T11:41:00.000Z', sample: { cpuPct: 20, ramUsedPct: 46, diskFreeMB: 1950, gpuPresent: true, gpuPct: 25, vramPct: 15, diskIoPct: 10 } },
    ]);
    const g3 = writeCalibrationSession(inputDir, 'gpu-s3', 'G-3', [
      { at: '2027-01-01T11:32:00.000Z', sample: { cpuPct: 9, ramUsedPct: 39, diskFreeMB: 3000, gpuPresent: true, gpuPct: 10, vramPct: 5, diskIoPct: 5 } },
      { at: '2027-01-01T11:42:00.000Z', sample: { cpuPct: 19, ramUsedPct: 44, diskFreeMB: 2900, gpuPresent: true, gpuPct: 22, vramPct: 12, diskIoPct: 12 } },
    ]);
    const cal2 = runJson(calArgs('runtime-engineering', [g1, g2, g3]));
    assert.equal(cal2.status, 0, `calibrate GPU: ${cal2.stdout}`);
    assert.deepEqual(cal2.json.profile.demand, { cpuPct: 10, ramPct: 5, gpuPct: 20, vramPct: 20, diskIoPct: 15, diskWriteMB: 100 });
    const gpuProfilePath = path.join(env.hostRoot, 'profiles', 'goldsettle', 'runtime-engineering.json');
    assertCanonical(readJson(gpuProfilePath), { project: 'goldsettle', class: 'runtime-engineering' }, 'E2E-V12-5 calibrated runtime profile');

    // calibrated profile is usable by real check (no fabricated numbers)
    writeProbe(env);
    const checked = check(env, 'A');
    assertAllow(checked, 'E2E-V12-5 calibrated profile usable in admission');
    assert.equal(checked.json.hostAdmission.demand.cpuPct, 20);
    assert.equal(checked.json.hostAdmission.profile.class, 'db-free-engineering');

    // ---- fail-closed calibration cases ----
    const failBase = ['--class', 'e2e', '--max-age-seconds', '3600', ...baseArgs(env)];
    const beforeFail = fs.existsSync(path.join(env.hostRoot, 'profiles', 'goldsettle', 'e2e.json'));
    assertRefuse(runJson(['calibrate', ...failBase, '--telemetry', path.join(inputDir, 'missing.jsonl')]), /telemetry file unreadable: .*capacity:profile-unknown; fail closed/, 'E2E-V12-5 missing telemetry file');
    assertRefuse(runJson(['calibrate', ...failBase, '--telemetry', f1, '--telemetry', f2]), /calibrate requires at least 3 distinct measured sessions \(minSamples=3\); got 2; capacity:profile-unknown/, 'E2E-V12-5 fewer than 3 sessions');
    // stale sample beyond maxAgeSeconds
    const staleFile = path.join(inputDir, 'stale-s1.jsonl');
    fs.writeFileSync(staleFile, [
      JSON.stringify(telemetrySampleRecord('goldsettle', 'stale-s1', 'S-1', '2027-01-01T09:00:00.000Z')),
      JSON.stringify(telemetrySampleRecord('goldsettle', 'stale-s1', 'S-1', '2027-01-01T09:10:00.000Z')),
    ].join('\n') + '\n');
    assertRefuse(runJson(['calibrate', ...failBase, '--telemetry', staleFile, '--telemetry', f2, '--telemetry', f3]), /is stale \(age .* > maxAgeSeconds 3600s\); capacity:profile-unknown/, 'E2E-V12-5 stale measurement');
    // future sample
    const futureFile = path.join(inputDir, 'future-s1.jsonl');
    fs.writeFileSync(futureFile, [
      JSON.stringify(telemetrySampleRecord('goldsettle', 'future-s1', 'F-1', '2027-01-01T12:00:00.000Z')),
      JSON.stringify(telemetrySampleRecord('goldsettle', 'future-s1', 'F-1', '2027-01-01T12:00:10.000Z')),
    ].join('\n') + '\n');
    assertRefuse(runJson(['calibrate', ...failBase, '--telemetry', futureFile, '--telemetry', f2, '--telemetry', f3]), /is in the future relative to .*ambiguous measurement/, 'E2E-V12-5 future measurement');
    // invalid JSON
    const invalidJson = path.join(inputDir, 'badjson-s1.jsonl');
    fs.writeFileSync(invalidJson, '{bad\n');
    assertRefuse(runJson(['calibrate', ...failBase, '--telemetry', invalidJson, '--telemetry', f2, '--telemetry', f3]), /line 1 is invalid JSON/, 'E2E-V12-5 invalid JSON telemetry');
    // v1 telemetry schema / kind / foreign project / GB unit
    const v1Telemetry = path.join(inputDir, 'v1-s1.jsonl');
    fs.writeFileSync(v1Telemetry, JSON.stringify({ schema: 'pmcopilot-host-admission-telemetry/1.0', kind: 'telemetry-sample', project: 'goldsettle', sessionId: 'v1-s1', card: 'V1', sampledAtUtc: NOW, sample: sampleBody() }) + '\n');
    assertRefuse(runJson(['calibrate', ...failBase, '--telemetry', v1Telemetry, '--telemetry', f2, '--telemetry', f3]), /telemetry v1-s1\.jsonl line 1 is unsupported\/corrupt \(schema is "pmcopilot-host-admission-telemetry\/1\.0"/, 'E2E-V12-5 v1 telemetry schema refused');
    const badKind = path.join(inputDir, 'badkind-s1.jsonl');
    fs.writeFileSync(badKind, JSON.stringify({ ...telemetrySampleRecord('goldsettle', 'badkind-s1', 'K-1', NOW), kind: 'admission-sample' }) + '\n');
    assertRefuse(runJson(['calibrate', ...failBase, '--telemetry', badKind, '--telemetry', f2, '--telemetry', f3]), /unsupported telemetry kind; canonical kinds are telemetry-sample and release; v1 admission-sample\/recovery\/probe-sample refused/, 'E2E-V12-5 v1 telemetry kind refused');
    const foreignTelemetry = path.join(inputDir, 'foreign-s1.jsonl');
    fs.writeFileSync(foreignTelemetry, JSON.stringify(telemetrySampleRecord('pmcopilot', 'foreign-s1', 'P-1', NOW)) + '\n');
    assertRefuse(runJson(['calibrate', ...failBase, '--telemetry', foreignTelemetry, '--telemetry', f2, '--telemetry', f3]), /project "pmcopilot" is not goldsettle \(foreign telemetry refused read-only for Gold calibration/, 'E2E-V12-5 foreign telemetry refused');
    const gbTelemetry = path.join(inputDir, 'gb-s1.jsonl');
    const gbRecord = telemetrySampleRecord('goldsettle', 'gb-s1', 'GB-1', NOW);
    delete gbRecord.sample.diskFreeMB;
    gbRecord.sample.diskFreeGb = 100;
    fs.writeFileSync(gbTelemetry, JSON.stringify(gbRecord) + '\n');
    assertRefuse(runJson(['calibrate', ...failBase, '--telemetry', gbTelemetry, '--telemetry', f2, '--telemetry', f3]), /telemetry-sample.*unknown\/unsupported field|unsupported\/corrupt/, 'E2E-V12-5 GB unit refused');
    // single sample line / non-strict timestamps / mixed gpuPresent / gpuPresent=false numeric GPU / gpuPresent=true null GPU
    const single = path.join(inputDir, 'single-s1.jsonl');
    fs.writeFileSync(single, JSON.stringify(telemetrySampleRecord('goldsettle', 'single-s1', 'S-1', NOW)) + '\n');
    assertRefuse(runJson(['calibrate', ...failBase, '--telemetry', single, '--telemetry', f2, '--telemetry', f3]), /has 1 telemetry-sample line\(s\); at least 2 measured samples/, 'E2E-V12-5 single sample refused');
    const nonStrict = path.join(inputDir, 'nonstrict-s1.jsonl');
    fs.writeFileSync(nonStrict, [
      JSON.stringify(telemetrySampleRecord('goldsettle', 'nonstrict-s1', 'N-1', '2027-01-01T11:30:00.000Z')),
      JSON.stringify(telemetrySampleRecord('goldsettle', 'nonstrict-s1', 'N-1', '2027-01-01T11:30:00.000Z')),
    ].join('\n') + '\n');
    assertRefuse(runJson(['calibrate', ...failBase, '--telemetry', nonStrict, '--telemetry', f2, '--telemetry', f3]), /sample timestamps are not strictly increasing/, 'E2E-V12-5 non-strict timestamps refused');
    const mixedGpu = path.join(inputDir, 'mixed-s1.jsonl');
    fs.writeFileSync(mixedGpu, [
      JSON.stringify(telemetrySampleRecord('goldsettle', 'mixed-s1', 'M-1', '2027-01-01T11:30:00.000Z')),
      JSON.stringify(telemetrySampleRecord('goldsettle', 'mixed-s1', 'M-1', '2027-01-01T11:40:00.000Z', { gpuPresent: true, gpuPct: 10, vramPct: 5 })),
    ].join('\n') + '\n');
    assertRefuse(runJson(['calibrate', ...failBase, '--telemetry', mixedGpu, '--telemetry', f2, '--telemetry', f3]), /mixes gpuPresent values \(ambiguous measurement\)/, 'E2E-V12-5 mixed gpuPresent refused');
    const numericOnNoGpu = path.join(inputDir, 'nogpu-s1.jsonl');
    fs.writeFileSync(numericOnNoGpu, [
      JSON.stringify(telemetrySampleRecord('goldsettle', 'nogpu-s1', 'N-1', '2027-01-01T11:30:00.000Z', { gpuPct: 0, vramPct: 0 })),
      JSON.stringify(telemetrySampleRecord('goldsettle', 'nogpu-s1', 'N-1', '2027-01-01T11:40:00.000Z', { gpuPct: 5, vramPct: 5 })),
    ].join('\n') + '\n');
    assertRefuse(runJson(['calibrate', ...failBase, '--telemetry', numericOnNoGpu, '--telemetry', f2, '--telemetry', f3]), /mixes null and numeric gpuPct samples|gpuPresent=false but GPU utilization samples are numeric/, 'E2E-V12-5 GPU numeric on no-GPU host refused');
    const nullOnGpu = path.join(inputDir, 'gpupresent-null-s1.jsonl');
    fs.writeFileSync(nullOnGpu, [
      JSON.stringify(telemetrySampleRecord('goldsettle', 'gpupresent-null-s1', 'G-1', '2027-01-01T11:30:00.000Z', { gpuPresent: true })),
      JSON.stringify(telemetrySampleRecord('goldsettle', 'gpupresent-null-s1', 'G-1', '2027-01-01T11:40:00.000Z', { gpuPresent: true })),
    ].join('\n') + '\n');
    assertRefuse(runJson(['calibrate', ...failBase, '--telemetry', nullOnGpu, '--telemetry', f2, '--telemetry', f3]), /gpuPresent=true but gpuPct is null in every sample \(unmeasured GPU; unknown\)/, 'E2E-V12-5 unmeasured GPU on GPU host refused');
    // duplicate sessionId supplied twice
    assertRefuse(runJson(['calibrate', ...failBase, '--telemetry', f1, '--telemetry', f1, '--telemetry', f2, '--telemetry', f3]), /duplicate telemetry sessionId cal-s1 supplied \(ambiguous double count\)/, 'E2E-V12-5 duplicate sessionId refused');
    // usage errors: missing --max-age-seconds / missing --telemetry / invalid --class
    assert.equal(runJson(['calibrate', '--class', 'e2e', '--telemetry', f1, '--telemetry', f2, '--telemetry', f3, ...baseArgs(env)]).status, 2, 'missing --max-age-seconds rejected (no silent default threshold)');
    assert.equal(runJson(['calibrate', '--class', 'e2e', ...baseArgs(env)]).status, 2, 'missing --telemetry rejected');
    assertRefuse(runJson(['calibrate', '--class', 'backend', '--telemetry', f1, '--telemetry', f2, '--telemetry', f3, '--max-age-seconds', '3600', ...baseArgs(env)]), /class "backend" is not canonical/, 'E2E-V12-5 invalid class refused');
    assert.equal(fs.existsSync(path.join(env.hostRoot, 'profiles', 'goldsettle', 'e2e.json')), beforeFail, 'failed calibrations wrote no profile');
    assertNoLock(env, 'E2E-V12-5 refusals');

    // existing corrupt own profile refuses overwrite; foreign corrupt blocks calibrate
    const corruptEnv = makeEnv();
    writeTracker(corruptEnv, [v10Done(), task('A', { resources: ['prep-a'], ownedFiles: ['scripts/a.mjs'] })]);
    const ownProfileDir = path.join(corruptEnv.hostRoot, 'profiles', 'goldsettle');
    fs.mkdirSync(ownProfileDir, { recursive: true });
    const corruptOwn = path.join(ownProfileDir, 'e2e.json');
    fs.writeFileSync(corruptOwn, '{broken');
    const corruptCal = runJson(['calibrate', '--class', 'e2e', '--telemetry', f1, '--telemetry', f2, '--telemetry', f3, '--max-age-seconds', '3600', ...baseArgs(corruptEnv)]);
    assertRefuse(corruptCal, /existing own profile profiles\/goldsettle\/e2e\.json is corrupt\/unsupported|host profile goldsettle\/e2e\.json is corrupt JSON/, 'E2E-V12-5 existing corrupt own profile refuses overwrite');
    assert.equal(fs.readFileSync(corruptOwn, 'utf8'), '{broken');
    const foreignEnv = makeEnv();
    writeTracker(foreignEnv, [v10Done(), task('A', { resources: ['prep-a'], ownedFiles: ['scripts/a.mjs'] })]);
    const foreignProfileDir = path.join(foreignEnv.hostRoot, 'profiles', 'pmcopilot');
    fs.mkdirSync(foreignProfileDir, { recursive: true });
    const foreignBad = path.join(foreignProfileDir, 'e2e.json');
    fs.writeFileSync(foreignBad, '{bad');
    const foreignCal = runJson(['calibrate', '--class', 'e2e', '--telemetry', f1, '--telemetry', f2, '--telemetry', f3, '--max-age-seconds', '3600', ...baseArgs(foreignEnv)]);
    assertRefuse(foreignCal, /host profile pmcopilot\/e2e\.json is corrupt JSON/, 'E2E-V12-5 foreign corrupt profile blocks calibrate');
    assert.equal(fs.readFileSync(foreignBad, 'utf8'), '{bad');
    assert.equal(fs.existsSync(path.join(foreignEnv.hostRoot, 'profiles', 'goldsettle', 'e2e.json')), false, 'no profile written on foreign corruption');
    assertNoLock(foreignEnv, 'E2E-V12-5 foreign corruption');
  });

  // ---------- E2E-V12-6: legacy V10/V11 behavior and fallback unchanged ----------
  await step('E2E-V12-6 legacy V10/V11 fallback unchanged (pending activation, real fallback maxLanes=10, synthetic maxLanes=3, legacy lease fail-closed)', () => {
    // real tracker remains pending activation; rev 4.15 temporary Gold-only fallback maxLanes=10 (no activation)
    const realTracker = JSON.parse(fs.readFileSync(REAL_TRACKER, 'utf8'));
    assert.equal(realTracker.adaptiveHostAdmissionPolicy.status, 'approved-pending-activation');
    assert.equal(realTracker.parallelPlan.maxLanes, 10);

    // synthetic pending-activation tracker: legacy V10 lane limit maxLanes=3, host root never created
    const env = makeEnv();
    writeTracker(
      env,
      [
        v10Done(),
        task('H1', { resources: ['prep-h1'], ownedFiles: ['scripts/h1.mjs'] }),
        task('H2', { resources: ['prep-h2'], ownedFiles: ['scripts/h2.mjs'] }),
        task('H3', { resources: ['prep-h3'], ownedFiles: ['scripts/h3.mjs'] }),
        task('T4', { resources: ['prep-t4'], ownedFiles: ['scripts/t4.mjs'] }),
      ],
      { adaptiveHostAdmissionPolicy: { status: 'approved-pending-activation', revision: '4.11' } }
    );
    fs.mkdirSync(env.locks, { recursive: true });
    for (const t of ['H1', 'H2', 'H3']) writeRawLease(env, `prep-${t.toLowerCase()}`, { task: t, lane: 'l1', branch: `plan/rev4.11/${t}` });
    const legacy = check(env, 'T4');
    assertRefuse(legacy, /lane limit reached: 3 active task\(s\) \(H1, H2, H3\) >= max 3/, 'E2E-V12-6 legacy maxLanes=3 fallback');
    assert.equal(legacy.json.adaptiveHostAdmission, false);
    assert.equal(fs.existsSync(env.hostRoot), false, 'legacy mode never creates the shared host-admission root');
    const override = check(env, 'T4', ['--max-lanes', '4']);
    assertAllow(override, 'E2E-V12-6 legacy --max-lanes override intact');

    // adaptive mode: legacy V10 lease (no canonical v2 reservation) fails closed; own heartbeat/release still work
    const adaptiveEnv = makeEnv();
    writeProfile(adaptiveEnv, 'goldsettle', 'db-free-engineering', canonicalDemand());
    writeTracker(adaptiveEnv, [
      v10Done(),
      task('LEGACY', { resources: ['prep-legacy'], ownedFiles: ['scripts/legacy.mjs'] }),
      task('A', { resources: ['prep-a'], ownedFiles: ['scripts/a.mjs'] }),
    ]);
    writeProbe(adaptiveEnv);
    const legacyFile = writeRawLease(adaptiveEnv, 'prep-legacy', { task: 'LEGACY', lane: 'l1', branch: 'plan/rev4.11/LEGACY' });
    const legacyRaw = fs.readFileSync(legacyFile, 'utf8');
    assertRefuse(check(adaptiveEnv, 'A'), /active GoldSettle lease prep-legacy\.json .* has no matching canonical v2 reservation\/demand: unreflected incremental demand is unknown; fail closed/, 'E2E-V12-6 adaptive legacy lease fail-closed');
    fs.rmSync(adaptiveEnv.probePath, { force: true });
    const beat = runJson(['heartbeat', '--task', 'LEGACY', '--lane', 'l1', '--ttl-seconds', '120', ...baseArgs(adaptiveEnv)]);
    assert.equal(beat.status, 0, beat.stdout);
    assert.equal(beat.json.updated.length, 1);
    const rel = runJson(['release', '--task', 'LEGACY', '--lane', 'l1', ...baseArgs(adaptiveEnv)]);
    assert.equal(rel.status, 0);
    assert.deepEqual(leaseFiles(adaptiveEnv), []);
    assert.equal(fs.existsSync(legacyFile), false, 'legacy lease file removed by its owned release');
    writeProbe(adaptiveEnv);
    assertAllow(check(adaptiveEnv, 'A'), 'E2E-V12-6 allow after legacy lease owner release');
  });

  // ---------- E2E-V14-1: real tracker temporary Gold-only fallback maxLanes=10; pending activation unchanged ----------
  await step('E2E-V14-1 real tracker temporary fallback maxLanes=10; pending-activation status unchanged (no adaptive activation)', () => {
    const realTracker = JSON.parse(fs.readFileSync(REAL_TRACKER, 'utf8'));
    assert.equal(realTracker.parallelPlan.maxLanes, 10);
    assert.equal(realTracker.parallelPlan.temporaryFallback.active, true);
    assert.equal(realTracker.parallelPlan.temporaryFallback.goldOnly, true);
    assert.equal(realTracker.parallelPlan.temporaryFallback.maxLanes, 10);
    assert.equal(realTracker.parallelPlan.temporaryFallback.previousMaxLanes, 3);
    assert.equal(realTracker.adaptiveHostAdmissionPolicy.status, 'approved-pending-activation');
    assert.notEqual(realTracker.adaptiveHostAdmissionPolicy.status, 'active');
  });

  // ---------- E2E-V14-2: real CLI maxLanes=10 temporary Gold-only fallback: cap/conflict/stale proof ----------
  await step('E2E-V14-2 real CLI maxLanes=10: 10 disjoint lanes admitted, 11th refused; fixture/resource/file/stale refused; no --max-lanes override', () => {
    // No --max-lanes override is passed for any E2E-V14-2 invocation: the tracker's temporary fallback maxLanes=10 is authoritative.
    const pendingPolicy = { status: 'approved-pending-activation', revision: '4.15' };
    const capEnv = makeEnv();
    assert.equal(baseArgs(capEnv).includes('--max-lanes'), false, 'E2E-V14-2 no --max-lanes override in base args');
    const capTasks = [v10Done()];
    for (let i = 1; i <= 10; i += 1) {
      capTasks.push(task(`H${i}`, { resources: [`prep-h${i}`], ownedFiles: [`scripts/h${i}.mjs`] }));
    }
    capTasks.push(task('H11', { resources: ['prep-h11'], ownedFiles: ['scripts/h11.mjs'] }));
    writeTracker(capEnv, capTasks, { adaptiveHostAdmissionPolicy: pendingPolicy, parallelPlan: { maxLanes: 10 } });

    // Ten independent lanes admitted via real `acquire` (each with its own live PID/lane/branch/worktree slice)
    for (let i = 1; i <= 10; i += 1) {
      const acquired = acquire(capEnv, `H${i}`, `lane-${i}`, `plan/rev4.15/H${i}`, spawnSleeper());
      assertAllow(acquired, `E2E-V14-2 acquire H${i} (${i}/10 admitted)`);
      assert.equal(acquired.json.command, 'acquire');
      assert.deepEqual(acquired.json.leaseResources, [`prep-h${i}`]);
      assert.equal(acquired.json.adaptiveHostAdmission, false);
    }
    const tenLeases = Array.from({ length: 10 }, (_, i) => `prep-h${i + 1}.json`).sort();
    assert.deepEqual(leaseFiles(capEnv), tenLeases, 'E2E-V14-2 exactly ten independent leases admitted');
    assert.equal(fs.existsSync(capEnv.hostRoot), false, 'E2E-V14-2 legacy pending-activation never creates the host-admission root');

    // 11th lane refused by the temporary fallback cap 10 (not the old default 3); refusal leaves no lease
    const eleventh = acquire(capEnv, 'H11', 'lane-11', 'plan/rev4.15/H11', ALIVE_PID);
    assertRefuse(eleventh, /lane limit reached: 10 active task\(s\) \(H1, H10, H2, H3, H4, H5, H6, H7, H8, H9\) >= max 10/, 'E2E-V14-2 11th lane refused at max 10');
    assert.equal(eleventh.json.adaptiveHostAdmission, false);
    assert.deepEqual(leaseFiles(capEnv), tenLeases, 'E2E-V14-2 refused 11th acquire leaves no lease');
    assert.equal(fs.existsSync(path.join(capEnv.locks, 'prep-h11.json')), false, 'E2E-V14-2 no lease file for refused 11th lane');
    assert.equal(fs.existsSync(capEnv.hostRoot), false, 'E2E-V14-2 legacy pending-activation never creates the host-admission root');

    // Conflict/stale refusals below the cap (isolated temp root/tracker maxLanes=10, pending activation)
    const conflictEnv = makeEnv();
    writeTracker(
      conflictEnv,
      [
        v10Done(),
        task('F1', { resources: ['fixture'], ownedFiles: ['tests/e2e-real/lib/fixture-f1.cjs'] }),
        task('F2', { resources: ['fixture'], ownedFiles: ['tests/e2e-real/lib/fixture-f2.cjs'] }),
        task('R1', { resources: ['prep-shared'], ownedFiles: ['scripts/r1.mjs'] }),
        task('R2', { resources: ['prep-shared'], ownedFiles: ['scripts/r2.mjs'] }),
        task('W1', { resources: ['prep-w1'], ownedFiles: ['scripts/shared-target.mjs'] }),
        task('W2', { resources: ['prep-w2'], ownedFiles: ['scripts/shared-target.mjs'] }),
        task('STALE-CAND', { resources: ['prep-sc'], ownedFiles: ['scripts/sc.mjs'] }),
        task('DEAD', { resources: ['prep-dead', 'prep-expired'], ownedFiles: ['scripts/dead.mjs'] }),
      ],
      { adaptiveHostAdmissionPolicy: pendingPolicy, parallelPlan: { maxLanes: 10 } }
    );

    // fixture exclusive-resource conflict refused below the cap
    assertAllow(acquire(conflictEnv, 'F1', 'lane-f1', 'plan/rev4.15/F1', spawnSleeper()), 'E2E-V14-2 acquire F1 fixture');
    const fixtureConflict = acquire(conflictEnv, 'F2', 'lane-f2', 'plan/rev4.15/F2', ALIVE_PID);
    assertRefuse(fixtureConflict, /exclusive resource conflict: fixture is leased by task F1 lane lane-f1 branch plan\/rev4\.15\/F1 pid \d+/, 'E2E-V14-2 fixture conflict refused');
    assert.deepEqual(leaseFiles(conflictEnv), ['fixture.json'], 'E2E-V14-2 fixture conflict refusal leaves no lease');

    // exclusive resource conflict refused below the cap
    assertAllow(acquire(conflictEnv, 'R1', 'lane-r1', 'plan/rev4.15/R1', spawnSleeper()), 'E2E-V14-2 acquire R1');
    const resourceConflict = acquire(conflictEnv, 'R2', 'lane-r2', 'plan/rev4.15/R2', ALIVE_PID);
    assertRefuse(resourceConflict, /exclusive resource conflict: prep-shared is leased by task R1 lane lane-r1 branch plan\/rev4\.15\/R1 pid \d+/, 'E2E-V14-2 exclusive resource conflict refused');
    assert.deepEqual(leaseFiles(conflictEnv), ['fixture.json', 'prep-shared.json'], 'E2E-V14-2 resource conflict refusal leaves no lease');

    // file ownership overlap refused below the cap
    assertAllow(acquire(conflictEnv, 'W1', 'lane-w1', 'plan/rev4.15/W1', spawnSleeper()), 'E2E-V14-2 acquire W1');
    const fileConflict = acquire(conflictEnv, 'W2', 'lane-w2', 'plan/rev4.15/W2', ALIVE_PID);
    assertRefuse(fileConflict, /file ownership overlap with active task W1 \(lane lane-w1, branch plan\/rev4\.15\/W1, resource prep-w1\): scripts\/shared-target\.mjs/, 'E2E-V14-2 file ownership overlap refused');
    assert.deepEqual(leaseFiles(conflictEnv), ['fixture.json', 'prep-shared.json', 'prep-w1.json'], 'E2E-V14-2 file overlap refusal leaves no lease');

    // stale lease (dead PID) fails closed; refusal leaves no lease and never edits the stale file
    const deadLeaseFile = writeRawLease(conflictEnv, 'prep-dead', { task: 'DEAD', lane: 'lane-dead', branch: 'plan/rev4.15/DEAD', pid: DEAD_PID });
    const deadLeaseRaw = fs.readFileSync(deadLeaseFile, 'utf8');
    const withDeadLease = ['fixture.json', 'prep-dead.json', 'prep-shared.json', 'prep-w1.json'].sort();
    const deadRefused = acquire(conflictEnv, 'STALE-CAND', 'lane-sc', 'plan/rev4.15/STALE-CAND', ALIVE_PID);
    assertRefuse(
      deadRefused,
      new RegExp(`stale lease on prep-dead held by task DEAD lane lane-dead pid ${DEAD_PID} \\(pid ${DEAD_PID} is not alive\\); explicit owner/integration-lane recovery required: recover-stale --resource prep-dead`),
      'E2E-V14-2 stale dead-pid lease fails closed'
    );
    assert.equal(fs.readFileSync(deadLeaseFile, 'utf8'), deadLeaseRaw, 'E2E-V14-2 stale lease untouched by refusal');
    assert.deepEqual(leaseFiles(conflictEnv), withDeadLease, 'E2E-V14-2 stale lease refusal leaves no new lease');
    assert.equal(fs.existsSync(path.join(conflictEnv.locks, 'prep-sc.json')), false, 'E2E-V14-2 no lease for stale-blocked task');
    fs.rmSync(deadLeaseFile);

    // stale lease (expired) fails closed; refusal leaves no lease and never edits the stale file
    const expiredLeaseFile = writeRawLease(conflictEnv, 'prep-expired', {
      task: 'DEAD',
      lane: 'lane-expired',
      branch: 'plan/rev4.15/DEAD',
      pid: ALIVE_PID,
      acquiredAt: '2027-01-01T10:00:00.000Z',
      heartbeatAt: '2027-01-01T10:00:00.000Z',
      expiresAt: '2027-01-01T11:00:00.000Z',
    });
    const expiredLeaseRaw = fs.readFileSync(expiredLeaseFile, 'utf8');
    const withExpiredLease = ['fixture.json', 'prep-expired.json', 'prep-shared.json', 'prep-w1.json'].sort();
    const expiredRefused = acquire(conflictEnv, 'STALE-CAND', 'lane-sc', 'plan/rev4.15/STALE-CAND', ALIVE_PID);
    assertRefuse(
      expiredRefused,
      /stale lease on prep-expired held by task DEAD lane lane-expired pid \d+ \(expired at 2027-01-01T11:00:00\.000Z\); explicit owner\/integration-lane recovery required: recover-stale --resource prep-expired/,
      'E2E-V14-2 stale expired lease fails closed'
    );
    assert.equal(fs.readFileSync(expiredLeaseFile, 'utf8'), expiredLeaseRaw, 'E2E-V14-2 expired lease untouched by refusal');
    assert.deepEqual(leaseFiles(conflictEnv), withExpiredLease, 'E2E-V14-2 expired lease refusal leaves no new lease');
    assert.equal(fs.existsSync(path.join(conflictEnv.locks, 'prep-sc.json')), false, 'E2E-V14-2 no lease for expired-stale-blocked task');
    assert.equal(fs.existsSync(conflictEnv.hostRoot), false, 'E2E-V14-2 legacy pending-activation never creates the host-admission root');
  });

  // ---------- E2E-V12-7: unknown/corrupt/unsupported DTO fails closed; temporary fixtures only ----------
  await step('E2E-V12-7 unknown/corrupt/unsupported DTO fails closed; temporary fixtures only; real shared root untouched', () => {
    const env = makeEnv();
    writeProfile(env, 'goldsettle', 'db-free-engineering', canonicalDemand());
    writeTracker(env, [v10Done(), task('A', { resources: ['prep-a'], ownedFiles: ['scripts/a.mjs'] })]);
    writeProbe(env);
    assertAllow(check(env, 'A'), 'E2E-V12-7 baseline allow');
    assertNoResidue(env, 'E2E-V12-7 baseline');

    // lock v1 body (token/16-hex/branch schema 1.0) refused and left untouched
    const v1Lock = {
      schema: 'pmcopilot-host-admission/1.0',
      kind: 'admission-lock',
      project: 'PMcopilot',
      sessionId: 'x',
      card: 'x',
      lane: 'x',
      nonce: '0123456789abcdef',
      pid: ALIVE_PID,
      acquiredAtUtc: NOW,
      heartbeatUtc: NOW,
      expiresAtUtc: '2027-01-01T12:01:00.000Z',
      ttlSeconds: 60,
    };
    fs.mkdirSync(env.hostRoot, { recursive: true });
    const lockPath = path.join(env.hostRoot, 'admission.lock');
    fs.writeFileSync(lockPath, JSON.stringify(v1Lock, null, 2));
    assertRefuse(check(env, 'A'), /host admission lock corrupt\/invalid at .*expected pmcopilot-host-admission\/2\.0; v1\/unknown schema ids refused/, 'E2E-V12-7 v1 lock refused');
    assert.deepEqual(readJson(lockPath), v1Lock, 'v1 lock untouched by check');
    fs.rmSync(lockPath);
    // lock unknown field / invalid nonce / expiry mismatch via valid schema
    const badNonce = { schema: DTO, kind: 'admission-lock', project: 'pmcopilot', sessionId: 'PROC-06', card: 'PROC-06', lane: 'engineering', nonce: '0123456789abcdef', pid: ALIVE_PID, acquiredAtUtc: NOW, heartbeatUtc: NOW, expiresAtUtc: '2027-01-01T12:01:00.000Z', ttlSeconds: 60 };
    fs.writeFileSync(lockPath, JSON.stringify(badNonce));
    assertRefuse(check(env, 'A'), /host admission lock corrupt\/invalid at .*nonce must be 32 lowercase hex characters/, 'E2E-V12-7 short nonce refused');
    fs.rmSync(lockPath);
    const badExpiry = { ...badNonce, nonce: 'c'.repeat(32), ttlSeconds: 60, expiresAtUtc: '2027-01-01T12:02:00.000Z' };
    fs.writeFileSync(lockPath, JSON.stringify(badExpiry));
    assertRefuse(check(env, 'A'), /expiresAtUtc must equal acquiredAtUtc \+ ttlSeconds/, 'E2E-V12-7 lock expiry mismatch refused');
    fs.rmSync(lockPath);
    assertAllow(check(env, 'A'), 'E2E-V12-7 baseline allow after lock fixtures removed');

    // reservation mutation matrix in foreign pmcopilot namespace: fail closed + byte-identical
    const cases = [
      ['unknown kind', { kind: 'reservations' }, /kind is "reservations" \(expected reservation\)/],
      ['unknown field', { extra: 1 }, /unknown\/unsupported field extra/],
      ['project legacy casing', { project: 'PMCopilot' }, /namespace "PMCopilot" is legacy v1 casing/],
      ['state starting', { state: 'starting' }, /state "starting" is not canonical/],
      ['v1 schema id', { schema: 'pmcopilot-host-admission/1.0' }, /expected pmcopilot-host-admission\/2\.0; v1\/unknown schema ids refused/],
      ['v1 diskWriteMb key', { demand: { cpuPct: 5, ramPct: 4, gpuPct: null, vramPct: null, diskIoPct: null, diskWriteMb: 12.5 } }, /unknown\/unsupported field diskWriteMb/],
      ['v1 cores unit', { demand: { cpuPct: 5, ramPct: 4, gpuPct: null, vramPct: null, diskIoPct: null, diskWriteMB: 12.5, cpuCores: 1 } }, /unknown\/unsupported field cpuCores/],
      ['demand pct out of range', { demand: { cpuPct: 120, ramPct: 4, gpuPct: null, vramPct: null, diskIoPct: null, diskWriteMB: 12.5 } }, /cpuPct\/ramPct must be finite percent 0\.\.100/],
      ['v1 baseSample GB', { baseSample: { cpuPct: 15, ramUsedPct: 57.5, gpuPct: null, vramPct: null, diskFreeGb: 106.9 } }, /unknown\/unsupported field diskFreeGb|missing required field diskFreeMB/],
      ['host logicalCpu invalid', { host: { logicalCpu: 0, ramTotalMB: 31788, gpuPresent: false } }, /logicalCpu must be a positive integer/],
      ['released without releasedUtc', { state: 'released' }, /releasedUtc is required when state = released/],
      ['releasedUtc on reserved', { state: 'reserved', releasedUtc: NOW }, /releasedUtc present while state is not released/],
      ['missing state', { state: undefined }, /missing required field state/],
    ];
    for (const [label, mutate, pattern] of cases) {
      const record = baseReservation({ card: 'PROC-06', lane: 'engineering' });
      for (const [k, v] of Object.entries(mutate)) {
        if (v === undefined) delete record[k];
        else record[k] = v;
      }
      if (mutate.project) record.project = mutate.project;
      const dir = path.join(env.hostRoot, 'registry', 'pmcopilot');
      fs.mkdirSync(dir, { recursive: true });
      const filePath = path.join(dir, 'PROC-06.json');
      fs.writeFileSync(filePath, JSON.stringify(record, null, 2));
      const before = fs.readFileSync(filePath, 'utf8');
      const r = check(env, 'A');
      assertRefuse(r, pattern, `E2E-V12-7 reservation case: ${label}`);
      assert.equal(fs.readFileSync(filePath, 'utf8'), before, `E2E-V12-7 reservation case ${label}: foreign entry byte-identical`);
      fs.rmSync(filePath);
    }

    // profile mutation matrix (foreign pmcopilot profile)
    const profileDir = path.join(env.hostRoot, 'profiles', 'pmcopilot');
    const profileCases = [
      ['unknown profile class file', 'backend.json', { schema: DTO, kind: 'profile', project: 'pmcopilot', class: 'backend', demand: canonicalDemand(), samples: { n: 4, minSamples: 3 }, computedAtUtc: NOW, source: 'measured-telemetry', toolVersion: 'x' }, /class file name "backend" is not canonical/],
      ['profile v1 schema', 'e2e.json', { schema: 'pmcopilot-host-admission-profile/1.0', kind: 'profile', project: 'pmcopilot', class: 'e2e', demand: canonicalDemand(), samples: { n: 4, minSamples: 3 }, computedAtUtc: NOW, source: 'measured-telemetry', toolVersion: 'x' }, /expected pmcopilot-host-admission\/2\.0; v1\/unknown schema ids refused/],
      ['profile source fabricated', 'e2e.json', { schema: DTO, kind: 'profile', project: 'pmcopilot', class: 'e2e', demand: canonicalDemand(), samples: { n: 4, minSamples: 3 }, computedAtUtc: NOW, source: 'fabricated', toolVersion: 'x' }, /profile source must be "measured-telemetry"/],
      ['profile minSamples 1', 'e2e.json', { schema: DTO, kind: 'profile', project: 'pmcopilot', class: 'e2e', demand: canonicalDemand(), samples: { n: 4, minSamples: 1 }, computedAtUtc: NOW, source: 'measured-telemetry', toolVersion: 'x' }, /profile samples\.minSamples must be 3/],
      ['profile unknown field', 'e2e.json', { schema: DTO, kind: 'profile', project: 'pmcopilot', class: 'e2e', demand: canonicalDemand(), samples: { n: 4, minSamples: 3 }, computedAtUtc: NOW, source: 'measured-telemetry', toolVersion: 'x', provenance: {} }, /unknown\/unsupported field provenance/],
      ['profile unknown class in record', 'e2e.json', { schema: DTO, kind: 'profile', project: 'pmcopilot', class: 'backend', demand: canonicalDemand(), samples: { n: 4, minSamples: 3 }, computedAtUtc: NOW, source: 'measured-telemetry', toolVersion: 'x' }, /class "backend" is not canonical|does not match file name/],
    ];
    for (const [label, fileName, record, pattern] of profileCases) {
      fs.mkdirSync(profileDir, { recursive: true });
      const filePath = path.join(profileDir, fileName);
      fs.writeFileSync(filePath, JSON.stringify(record, null, 2));
      const before = fs.readFileSync(filePath, 'utf8');
      assertRefuse(check(env, 'A'), pattern, `E2E-V12-7 profile case: ${label}`);
      assert.equal(fs.readFileSync(filePath, 'utf8'), before, `E2E-V12-7 profile case ${label}: foreign entry byte-identical`);
      fs.rmSync(filePath);
    }

    // telemetry mutation matrix (foreign pmcopilot telemetry)
    const telDir = path.join(env.hostRoot, 'telemetry', 'pmcopilot');
    fs.mkdirSync(telDir, { recursive: true });
    const goodSample = telemetrySampleRecord('pmcopilot', 'PROC-06', 'PROC-06', NOW);
    const telemetryCases = [
      ['telemetry v1 schema', 'PROC-06.jsonl', JSON.stringify({ ...goodSample, schema: 'pmcopilot-host-admission-telemetry/1.0' }) + '\n', /expected pmcopilot-host-admission\/2\.0; v1\/unknown schema ids refused/],
      ['telemetry v1 kind', 'PROC-06.jsonl', JSON.stringify({ ...goodSample, kind: 'admission-sample' }) + '\n', /unsupported telemetry kind/],
      ['telemetry GB unit', 'PROC-06.jsonl', JSON.stringify({ ...goodSample, sample: { ...goodSample.sample, diskFreeGB: 100, diskFreeMB: undefined } }) + '\n', /telemetry-sample.*unknown\/unsupported field|unsupported\/corrupt/],
      ['telemetry unknown field', 'PROC-06.jsonl', JSON.stringify({ ...goodSample, task: 'PROC-06' }) + '\n', /unknown\/unsupported field task/],
      ['telemetry corrupt JSON', 'PROC-06.jsonl', '{bad}\n', /line 1 is corrupt JSON/],
      ['telemetry unexpected file', 'notes.txt', 'x', /telemetry pmcopilot contains unexpected entry notes\.txt/],
    ];
    for (const [label, fileName, content, pattern] of telemetryCases) {
      const filePath = path.join(telDir, fileName);
      fs.writeFileSync(filePath, content);
      const before = fs.readFileSync(filePath, 'utf8');
      assertRefuse(check(env, 'A'), pattern, `E2E-V12-7 telemetry case: ${label}`);
      assert.equal(fs.readFileSync(filePath, 'utf8'), before, `E2E-V12-7 telemetry case ${label}: foreign entry byte-identical`);
      fs.rmSync(filePath);
    }
    // unexpected registry entry non-json
    const regDir = path.join(env.hostRoot, 'registry', 'pmcopilot');
    fs.mkdirSync(regDir, { recursive: true });
    const weird = path.join(regDir, 'notes.txt');
    fs.writeFileSync(weird, 'x');
    assertRefuse(check(env, 'A'), /registry pmcopilot contains unexpected entry notes\.txt/, 'E2E-V12-7 unexpected registry entry');
    fs.rmSync(weird);
    assertAllow(check(env, 'A'), 'E2E-V12-7 allow after all invalid fixtures removed');
    assertNoResidue(env, 'E2E-V12-7 final');
    // real shared root never created/written: compare snapshot
    const realRootAfter = snapshotTree(REAL_HOST_ROOT);
    assert.deepEqual(realRootAfter, realRootBefore, `real shared root ${REAL_HOST_ROOT} must never be created or written by tests`);
    for (const d of tempDirs) assert.ok(path.resolve(d).toLowerCase().startsWith(path.resolve(os.tmpdir()).toLowerCase()), `temp fixture root ${d} must be under os.tmpdir()`);
  });
}

let failed = false;
main()
  .catch((error) => {
    failed = true;
    console.error(`E2E harness failure: ${error && error.stack ? error.stack : error}`);
  })
  .finally(() => {
    for (const child of sleepers) {
      try {
        child.kill();
      } catch {
        /* best effort */
      }
    }
    for (const dir of tempDirs) {
      try {
        fs.rmSync(dir, { recursive: true, force: true });
      } catch {
        /* best effort */
      }
    }
    for (const r of results) {
      if (r.status === 'fail') failed = true;
    }
    const passed = results.filter((r) => r.status === 'pass').length;
    const failedCount = results.filter((r) => r.status === 'fail').length;
    console.log(`49-host-admission-interop: ${passed}/${results.length} passed, ${failedCount} failed`);
    if (failed) process.exitCode = 1;
  });