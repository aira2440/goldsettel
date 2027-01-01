'use strict';
// V11/V12 — adaptive host-resource admission (revision 4.10, OWNER-DECISIONS §AC) converged to the
// frozen canonical v2 host-admission contract (PM PROC-05, 2027-01-01; rev 4.11, OWNER-DECISIONS §AD)
// — real CLI E2E.
//
// Standalone CLI proof (no unit suite, no panel, no browser, no PostgreSQL, no network):
//   node tests/e2e-real/47-adaptive-host-admission.cjs
//
// Drives the real scripts/concurrency-check.mjs CLI against isolated temporary fixture
// directories (tracker, lease registry, temporary shared host-admission contract root, probe
// snapshots) with synthetic non-production data only. Nothing outside the temporary directories
// is written; the real %TEMP%/gs-lane-locks, the real D:/PMCopilot-Parallel/host-admission root
// and all GoldSettle data/databases are never touched.
//
// Scenarios (tracker e2eScenarios):
// E2E-V11-1  75% headroom allow with disjoint task (exact 75% boundary allowed)
// E2E-V11-2  75% exceed refuse (CPU and RAM projection)
// E2E-V11-3  no double-count of measured active load / pending reserved reservation counted once
// E2E-V11-4  storage occupancy is not workload load vs actual free write capacity (no fixed floor)
// E2E-V11-5  unknown probe / canonical profile / ambiguous demand fails closed
// E2E-V11-6  dependency/file/resource/PG/fixture-L3real/GPU/financial/tracker conflicts refuse
// E2E-V11-7  duplicate lane/PID/task/branch and port/DB refuse
// E2E-V11-8  canonical cross-project reservation / DTO corruption / atomic admission.lock race
// E2E-V11-9  legacy lease compatibility, pending-activation legacy mode, own-only heartbeat/release/recovery,
//            released retention + cleanup-released
// E2E-V11-10 refusal leaves no lease/registry/telemetry/lock and rollback is clean
// Plus: one real bounded live probe invocation on this host (no probe file) with validated output.
const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { spawn, spawnSync } = require('node:child_process');

const ROOT = path.resolve(__dirname, '..', '..');
const SCRIPT = path.join(ROOT, 'scripts', 'concurrency-check.mjs');
const NOW = '2027-01-01T12:00:00.000Z';
const EXPIRES = '2027-01-01T13:00:00.000Z';
const GIB = 1024 ** 3;
const MIB = 1024 ** 2;
const ALIVE_PID = process.pid;
const DEAD_PID = 2147483647;
const DTO = 'pmcopilot-host-admission/2.0';
const PROBE_SCHEMA = 'goldsettle-host-probe-v1';
const TOOL_VERSION = 'goldsettle-host-admission-2.0';
const CLASSES = ['db-free-engineering', 'runtime-engineering', 'e2e', 'non-engineering'];
const SESSION_ID_RE = /^[A-Za-z0-9._-]{1,80}$/;
const UTC_RE = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?Z$/;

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
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'gs-v11-e2e-'));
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

function parseJson(r) {
  try {
    return JSON.parse(r.stdout);
  } catch {
    return null;
  }
}

function runJson(args) {
  const r = runCli([...args, '--json']);
  return { ...r, json: parseJson(r) };
}

function heartbeatAllow(env, taskId, lane, branch) {
  const r = runJson(['heartbeat', '--task', taskId, '--lane', lane, '--branch', branch, '--ttl-seconds', '3600', ...baseArgs(env), ...probeArgs(env)]);
  assert.equal(r.status, 0, `heartbeat ${taskId}: ${r.stdout.slice(0, 500)} stderr=${r.stderr.slice(0, 200)}`);
  assert.equal(r.json.decision, 'ALLOW');
  return r;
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

function leaseFiles(env) {
  if (!fs.existsSync(env.locks)) return [];
  return fs.readdirSync(env.locks).filter((n) => n.endsWith('.json')).sort();
}

function ownReservationFiles(env) {
  const dir = path.join(env.hostRoot, 'registry', 'goldsettle');
  if (!fs.existsSync(dir)) return [];
  return fs.readdirSync(dir).filter((n) => n.endsWith('.json')).sort();
}

function foreignReservationFiles(env, project) {
  const dir = path.join(env.hostRoot, 'registry', project);
  if (!fs.existsSync(dir)) return [];
  return fs.readdirSync(dir).filter((n) => n.endsWith('.json')).sort();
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

function assertNoLock(env, label) {
  assert.equal(fs.existsSync(path.join(env.hostRoot, 'admission.lock')), false, `${label}: admission.lock left behind`);
}

function readJson(filePath) {
  return JSON.parse(fs.readFileSync(filePath, 'utf8'));
}

function canonicalDemand(overrides = {}) {
  return { cpuPct: 25, ramPct: 1.5625, gpuPct: 0, vramPct: 0, diskIoPct: 0, diskWriteMB: 64, ...overrides };
}

function writeProfile(env, cls = 'db-free-engineering', demandOverrides = {}, overrides = {}) {
  const dir = path.join(env.hostRoot, 'profiles', 'goldsettle');
  fs.mkdirSync(dir, { recursive: true });
  const profile = {
    schema: DTO,
    kind: 'profile',
    project: 'goldsettle',
    class: cls,
    demand: canonicalDemand(demandOverrides),
    samples: { n: 5, minSamples: 3 },
    computedAtUtc: NOW,
    source: 'measured-telemetry',
    toolVersion: TOOL_VERSION,
    ...overrides,
  };
  if (overrides.demand === undefined) profile.demand = canonicalDemand(demandOverrides);
  fs.writeFileSync(path.join(dir, `${cls}.json`), JSON.stringify(profile, null, 2));
  return profile;
}

function setProfileRaw(env, cls, profile) {
  const dir = path.join(env.hostRoot, 'profiles', 'goldsettle');
  fs.mkdirSync(dir, { recursive: true });
  fs.writeFileSync(path.join(dir, `${cls}.json`), JSON.stringify(profile, null, 2));
}

function assertCanonicalReservation(res, label) {
  assert.equal(res.schema, DTO, `${label}: schema`);
  assert.equal(res.kind, 'reservation', `${label}: kind`);
  assert.ok(['pmcopilot', 'goldsettle'].includes(res.project), `${label}: project`);
  assert.match(res.sessionId, SESSION_ID_RE, `${label}: sessionId`);
  assert.ok(typeof res.card === 'string' && res.card, `${label}: card`);
  assert.ok(typeof res.lane === 'string' && res.lane, `${label}: lane`);
  assert.ok(CLASSES.includes(res.class), `${label}: class`);
  assert.ok(['reserved', 'active', 'released'].includes(res.state), `${label}: state`);
  for (const f of ['createdAtUtc', 'effectiveSinceUtc', 'heartbeatUtc', 'expiresAtUtc']) assert.match(res[f], UTC_RE, `${label}: ${f}`);
  assert.ok(Number.isInteger(res.ttlSeconds) && res.ttlSeconds > 0, `${label}: ttlSeconds`);
  assert.deepEqual(Object.keys(res.demand).sort(), ['cpuPct', 'diskIoPct', 'diskWriteMB', 'gpuPct', 'ramPct', 'vramPct'], `${label}: demand fields`);
  assert.deepEqual(Object.keys(res.baseSample).sort(), ['cpuPct', 'diskFreeMB', 'gpuPct', 'ramUsedPct', 'vramPct'], `${label}: baseSample fields`);
  assert.deepEqual(Object.keys(res.host).sort(), ['gpuPresent', 'logicalCpu', 'ramTotalMB'], `${label}: host fields`);
  assert.equal(typeof res.toolVersion, 'string', `${label}: toolVersion`);
  for (const forbidden of ['task', 'branch', 'pid', 'ports', 'testDb', 'worktree', 'resources', 'exclusive', 'paths', 'pending_old']) {
    assert.equal(Object.prototype.hasOwnProperty.call(res, forbidden), false, `${label}: non-canonical field ${forbidden}`);
  }
  if (res.state === 'released') assert.match(res.releasedUtc, UTC_RE, `${label}: releasedUtc`);
  else assert.equal(res.releasedUtc, undefined, `${label}: releasedUtc only on released`);
}

function assertCanonicalTelemetrySample(record, sessionId, label) {
  assert.deepEqual(Object.keys(record).sort(), ['card', 'kind', 'project', 'sample', 'sampledAtUtc', 'schema', 'sessionId'], `${label}: fields`);
  assert.equal(record.schema, DTO, `${label}: schema`);
  assert.equal(record.kind, 'telemetry-sample', `${label}: kind`);
  assert.equal(record.project, 'goldsettle', `${label}: project`);
  assert.equal(record.sessionId, sessionId, `${label}: sessionId`);
  assert.match(record.sampledAtUtc, UTC_RE, `${label}: sampledAtUtc`);
  assert.deepEqual(Object.keys(record.sample).sort(), ['cpuPct', 'diskFreeMB', 'diskIoPct', 'gpuPct', 'gpuPresent', 'logicalCpu', 'ramFreeMB', 'ramTotalMB', 'ramUsedPct', 'vramPct'], `${label}: sample fields`);
  assert.equal(typeof record.sample.gpuPresent, 'boolean', `${label}: gpuPresent`);
}

function assertCanonicalRelease(record, sessionId, label) {
  assert.deepEqual(Object.keys(record).sort(), ['card', 'kind', 'project', 'releasedAtUtc', 'schema', 'sessionId'], `${label}: fields`);
  assert.equal(record.kind, 'release', `${label}: kind`);
  assert.equal(record.project, 'goldsettle', `${label}: project`);
  assert.equal(record.sessionId, sessionId, `${label}: sessionId`);
  assert.match(record.releasedAtUtc, UTC_RE, `${label}: releasedAtUtc`);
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

function baseReservation(overrides = {}) {
  const sessionId = overrides.sessionId || 'PROC-06';
  const project = overrides.project || 'pmcopilot';
  const state = overrides.state || 'reserved';
  const reserve = {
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
    demand: { cpuPct: 0, ramPct: 30, gpuPct: null, vramPct: null, diskIoPct: null, diskWriteMB: 0 },
    baseSample: { cpuPct: 17, ramUsedPct: 58, gpuPct: null, vramPct: null, diskFreeMB: 107400 },
    host: { logicalCpu: 8, ramTotalMB: 31788, gpuPresent: false },
    pending: [],
    toolVersion: 'proc06-host-admission-2.0',
    ...overrides,
    project,
    sessionId,
  };
  if (state === 'released') reserve.releasedUtc = overrides.releasedUtc || NOW;
  else delete reserve.releasedUtc;
  return reserve;
}

function writeReservation(env, project, sessionId, overrides = {}) {
  const dir = path.join(env.hostRoot, 'registry', project);
  fs.mkdirSync(dir, { recursive: true });
  const reservation = baseReservation({ ...overrides, project, sessionId });
  const filePath = path.join(dir, `${sessionId}.json`);
  fs.writeFileSync(filePath, JSON.stringify(reservation, null, 2));
  return { filePath, reservation };
}

function baseLock(overrides = {}) {
  return {
    schema: DTO,
    kind: 'admission-lock',
    project: 'pmcopilot',
    sessionId: 'PROC-06',
    card: 'PROC-06',
    lane: 'engineering',
    nonce: 'a'.repeat(32),
    pid: ALIVE_PID,
    acquiredAtUtc: NOW,
    heartbeatUtc: NOW,
    expiresAtUtc: '2027-01-01T12:01:00.000Z',
    ttlSeconds: 60,
    ...overrides,
  };
}

function writeLock(env, overrides = {}) {
  fs.mkdirSync(env.hostRoot, { recursive: true });
  const lock = baseLock(overrides);
  const filePath = path.join(env.hostRoot, 'admission.lock');
  fs.writeFileSync(filePath, JSON.stringify(lock, null, 2));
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

async function runCliAsync(args) {
  return new Promise((resolve) => {
    const child = spawn(process.execPath, [SCRIPT, ...args, '--json'], { cwd: ROOT, windowsHide: true, env: cliEnv() });
    let stdout = '';
    let stderr = '';
    child.stdout.on('data', (d) => { stdout += d; });
    child.stderr.on('data', (d) => { stderr += d; });
    child.on('close', (code) => resolve({ status: code, stdout, stderr, json: parseJson({ stdout }) }));
  });
}

function blockerTextOf(res) {
  return (res.json && res.json.blockers ? res.json.blockers : []).join('\n');
}

async function main() {
  // ---------- E2E-V11-1: 75% headroom allow with disjoint task; exact 75% boundary allowed ----------
  await step('E2E-V11-1 75% headroom allow + exact 75% boundary allowed (canonical v2 profile + reservation)', () => {
    const env = makeEnv();
    writeProfile(env, 'db-free-engineering', { cpuPct: 25, ramPct: 1.5625 });
    writeTracker(env, [v10Done(), task('A', { resources: ['prep-a'], ownedFiles: ['scripts/a.mjs'] })]);
    // measured CPU 50% + profile 25% = 75.0% exact; measured RAM 73.4375% + profile 1.5625% = 75% exact
    writeProbe(env, { cpu: { cores: 8, busyPct: 50 }, memory: { totalBytes: 32 * GIB, usedBytes: 24 * GIB - 512 * MIB } });
    const pre = check(env, 'A');
    assertAllow(pre, 'E2E-V11-1 preflight');
    assert.equal(pre.json.adaptiveHostAdmission, true);
    assert.equal(pre.json.hostAdmission.active, true);
    assert.equal(pre.json.hostAdmission.contract, DTO);
    assert.equal(pre.json.hostAdmission.thresholdPct, 75);
    assert.equal(pre.json.hostAdmission.probe.source, 'file');
    assert.equal(pre.json.hostAdmission.projection.cpu.projectedPct, 75);
    assert.equal(pre.json.hostAdmission.projection.cpu.ok, true);
    assert.equal(pre.json.hostAdmission.projection.cpu.pendingUnreflectedPct, 0);
    assert.equal(pre.json.hostAdmission.projection.cpu.newIncrementalPct, 25);
    assert.equal(pre.json.hostAdmission.projection.ram.projectedPct, 75);
    assert.equal(pre.json.hostAdmission.projection.ram.ok, true);
    assertNoLock(env, 'E2E-V11-1 preflight');

    const pid = spawnSleeper();
    const got = acquire(env, 'A', 'l1', 'plan/rev4.11/A', pid);
    assertAllow(got, 'E2E-V11-1 acquire');
    assert.deepEqual(leaseFiles(env), ['prep-a.json']);
    assert.equal(ownReservationFiles(env).length, 1);
    const lease = readJson(path.join(env.locks, 'prep-a.json'));
    assert.equal(lease.task, 'A');
    assert.equal(lease.lane, 'l1');
    assert.equal(lease.contract, DTO);
    assert.equal(lease.demandClass, 'db-free-engineering');
    assert.deepEqual(lease.demand, canonicalDemand());
    assert.equal(lease.worktree, 'D:/Project/goldsettel-wt/A');
    const resFile = ownReservationFiles(env)[0];
    const reservation = readJson(path.join(env.hostRoot, 'registry', 'goldsettle', resFile));
    assertCanonicalReservation(reservation, 'E2E-V11-1 reservation');
    assert.equal(reservation.project, 'goldsettle');
    assert.equal(reservation.card, 'A');
    assert.equal(reservation.lane, 'l1');
    assert.equal(reservation.class, 'db-free-engineering');
    assert.equal(reservation.state, 'reserved');
    assert.equal(reservation.sessionId, got.json.sessionId);
    assert.deepEqual(reservation.demand, canonicalDemand());
    assert.equal(reservation.demand.cpuPct, 25);
    assert.equal(reservation.baseSample.cpuPct, 50);
    assert.equal(reservation.baseSample.ramUsedPct, 73.4375);
    assert.equal(reservation.host.logicalCpu, 8);
    assert.equal(reservation.host.gpuPresent, true);
    assert.equal(reservation.toolVersion, TOOL_VERSION);
    assert.equal(fs.existsSync(path.join(env.hostRoot, 'telemetry', 'goldsettle')), false, 'acquire writes reserved state; heartbeat appends the telemetry sample');
    assertNoLock(env, 'E2E-V11-1 acquire');

    // own lease + own reservation are not conflicts for the same task/lane/branch (idempotent refresh)
    const ownCheck = check(env, 'A', ['--lane', 'l1', '--branch', 'plan/rev4.11/A']);
    assertAllow(ownCheck, 'E2E-V11-1 own lease check');
    assert.equal(ownCheck.json.hostAdmission.goldNamespaceAbsent, false);
    assert.match(ownCheck.json.warnings.join('\n'), /own lease active/);
  });

  // ---------- E2E-V11-2: 75% exceed refuse ----------
  await step('E2E-V11-2 projection above 75% refuses (CPU and RAM)', () => {
    const env = makeEnv();
    writeProfile(env, 'db-free-engineering', { cpuPct: 25, ramPct: 1.5625 });
    writeTracker(env, [v10Done(), task('A', { resources: ['prep-a'], ownedFiles: ['scripts/a.mjs'] })]);
    // CPU: 50.01% + 25% = 75.01% > 75%
    writeProbe(env, { cpu: { cores: 8, busyPct: 50.01 }, memory: { totalBytes: 32 * GIB, usedBytes: 12 * GIB } });
    const cpuRefuse = check(env, 'A');
    assertRefuse(cpuRefuse, /host CPU projection 75\.01% exceeds 75% of 8 logical CPUs/, 'E2E-V11-2 CPU exceed');
    const cpuAcquire = acquire(env, 'A', 'l1', 'plan/rev4.11/A', spawnSleeper());
    assertRefuse(cpuAcquire, /host CPU projection/, 'E2E-V11-2 CPU acquire refuse');
    assert.equal(fs.existsSync(env.locks), false, 'refused acquire created no leases dir/files');
    assert.deepEqual(ownReservationFiles(env), [], 'refused acquire created no reservation');
    assert.equal(fs.existsSync(path.join(env.hostRoot, 'registry')), false, 'refused acquire created no registry');
    assertNoLock(env, 'E2E-V11-2 CPU');

    // RAM: 73.4375% + 4 MiB used (0.003125%) + 1.5625% = 75.003125% > 75%
    writeProbe(env, { cpu: { cores: 8, busyPct: 20 }, memory: { totalBytes: 32 * GIB, usedBytes: 24 * GIB - 512 * MIB + 4 * MIB } });
    const ramRefuse = check(env, 'A');
    assertRefuse(ramRefuse, /host RAM projection .* exceeds 75%/, 'E2E-V11-2 RAM exceed');
    assert.equal(ramRefuse.json.hostAdmission.projection.ram.ok, false);
  });

  // ---------- E2E-V11-3: no double-count + pending reserved reservation ----------
  await step('E2E-V11-3 active load is not double-counted; pending reserved reservation counted once', () => {
    const env = makeEnv();
    writeProfile(env, 'db-free-engineering', { cpuPct: 31.25, ramPct: 1.5625 });
    writeProfile(env, 'e2e', { cpuPct: 6.25, ramPct: 1.5625 });
    writeTracker(env, [
      v10Done(),
      task('H', { resources: ['prep-h'], ownedFiles: ['scripts/h.mjs'] }),
      task('N', { resources: ['prep-n'], ownedFiles: ['scripts/n.mjs'], demandClass: 'e2e' }),
      task('F', { resources: ['prep-f'], ownedFiles: ['scripts/f.mjs'], demandClass: 'e2e' }),
    ]);
    // H admission: measured 20% + profile 31.25% = 51.25% <= 75%
    writeProbe(env, { cpu: { cores: 32, busyPct: 20 }, memory: { totalBytes: 32 * GIB, usedBytes: 12 * GIB } });
    const hPid = spawnSleeper();
    const hGot = acquire(env, 'H', 'l1', 'plan/rev4.11/H', hPid);
    assertAllow(hGot, 'E2E-V11-3 acquire H');
    const hResFile = ownReservationFiles(env).find((f) => f.endsWith('.json'));
    const hRes = readJson(path.join(env.hostRoot, 'registry', 'goldsettle', hResFile));
    assertCanonicalReservation(hRes, 'E2E-V11-3 H reservation');
    assert.equal(hRes.card, 'H');
    assert.equal(hRes.state, 'reserved');
    assert.equal(hRes.demand.cpuPct, 31.25);
    assert.equal(hRes.effectiveSinceUtc, NOW);

    // measured 20% + pending reserved 31.25% + new 6.25% = 57.5% <= 75% -> ALLOW; pending counted once
    const nCheck = check(env, 'N');
    assertAllow(nCheck, 'E2E-V11-3 pending reserved counted once');
    const proj = nCheck.json.hostAdmission.projection;
    assert.equal(proj.cpu.pendingUnreflectedPct, 31.25, 'pending reserved reservation demand counted once');
    assert.equal(proj.cpu.newIncrementalPct, 6.25);
    assert.equal(proj.cpu.projectedPct, 57.5);
    assert.equal(proj.cpu.measuredBusyPct, 20);
    assert.equal(nCheck.json.hostAdmission.pendingUnreflected.cpuPct, 31.25);
    assert.equal(nCheck.json.hostAdmission.reservations.own.length, 1);
    assert.equal(nCheck.json.hostAdmission.reservations.own[0].pendingCounted, true);

    // measured 40% + pending 31.25% + new 6.25% = 77.5% > 75% -> REFUSE naming pending + profile-new
    writeProbe(env, { cpu: { cores: 32, busyPct: 40 }, memory: { totalBytes: 32 * GIB, usedBytes: 12 * GIB } });
    const nRefuse = check(env, 'N');
    assertRefuse(nRefuse, /host CPU projection 77\.5% exceeds 75% of 32 logical CPUs .*pending-unreflected 31\.25% \+ profile-new 6\.25%/, 'E2E-V11-3 pending exceed');
    const nAcquire = acquire(env, 'N', 'l2', 'plan/rev4.11/N', spawnSleeper());
    assertRefuse(nAcquire, /host CPU projection 77\.5%/, 'E2E-V11-3 acquire refuse');
    assert.deepEqual(leaseFiles(env), ['prep-h.json'], 'refused acquire added no lease');
    assert.equal(ownReservationFiles(env).length, 1, 'refused acquire added no reservation');
    assertNoLock(env, 'E2E-V11-3');

    // heartbeat H -> state active + canonical telemetry-sample; active load is already measured (no double count)
    const beatH = runJson(['heartbeat', '--task', 'H', '--lane', 'l1', '--branch', 'plan/rev4.11/H', '--ttl-seconds', '120', ...baseArgs(env), ...probeArgs(env)]);
    assert.equal(beatH.status, 0, `heartbeat H: ${beatH.stdout.slice(0, 400)} stderr=${beatH.stderr.slice(0, 200)}`);
    assert.equal(beatH.json.decision, 'ALLOW');
    assert.equal(beatH.json.updatedReservations.length, 1);
    const hAfter = readJson(path.join(env.hostRoot, 'registry', 'goldsettle', hResFile));
    assertCanonicalReservation(hAfter, 'E2E-V11-3 H active');
    assert.equal(hAfter.state, 'active');
    assert.equal(hAfter.expiresAtUtc, '2027-01-01T12:02:00.000Z');
    assert.equal(hAfter.effectiveSinceUtc, NOW);
    const telPath = path.join(env.hostRoot, 'telemetry', 'goldsettle', `${hAfter.sessionId}.jsonl`);
    const telLines = fs.readFileSync(telPath, 'utf8').trim().split('\n');
    assert.equal(telLines.length, 1);
    assertCanonicalTelemetrySample(JSON.parse(telLines[0]), hAfter.sessionId, 'E2E-V11-3 telemetry sample');
    assert.equal(JSON.parse(telLines[0]).sample.cpuPct, 40);
    // active reservation (state active) is NOT added again: 40% + new 6.25% = 46.25% -> ALLOW
    const nAfterBeat = check(env, 'N');
    assertAllow(nAfterBeat, 'E2E-V11-3 active reservation not double-counted');
    assert.equal(nAfterBeat.json.hostAdmission.projection.cpu.pendingUnreflectedPct, 0);
    assert.equal(nAfterBeat.json.hostAdmission.projection.cpu.projectedPct, 46.25);
    assert.equal(nAfterBeat.json.hostAdmission.reservations.own[0].pendingCounted, false);
    assert.equal(fs.existsSync(telPath.replace(hAfter.sessionId, 'sessions.jsonl')), false, 'no v1 sessions.jsonl telemetry file');
    assertNoLock(env, 'E2E-V11-3 after heartbeat');
  });

  // ---------- E2E-V11-4: storage occupancy vs free write capacity ----------
  await step('E2E-V11-4 storage occupancy is not workload load; free bytes vs projected writes only', () => {
    const env = makeEnv();
    writeProfile(env, 'db-free-engineering', { diskWriteMB: 1000 });
    writeProfile(env, 'e2e', { diskWriteMB: 256 });
    writeProfile(env, 'runtime-engineering', { diskWriteMB: 2048 });
    writeTracker(env, [
      v10Done(),
      task('W1', { resources: ['prep-w1'], ownedFiles: ['scripts/w1.mjs'] }),
      task('W2', { resources: ['prep-w2'], ownedFiles: ['scripts/w2.mjs'], demandClass: 'e2e' }),
      task('W3', { resources: ['prep-w3'], ownedFiles: ['scripts/w3.mjs'], demandClass: 'runtime-engineering' }),
    ]);
    // High occupancy (90% used, only 100 GiB free of 1000 GiB) with 1000 MB projected writes -> ALLOW
    writeProbe(env, { volumes: { [WORKTREE_VOL]: { freeBytes: 100 * GIB, totalBytes: 1000 * GIB } } });
    const highOccupancy = check(env, 'W1');
    assertAllow(highOccupancy, 'E2E-V11-4 high occupancy but ample free bytes');
    const vol = highOccupancy.json.hostAdmission.projection.volumes.find((v) => v.volume === WORKTREE_VOL);
    assert.equal(vol.occupancyPct, 90);
    assert.equal(vol.ok, true);
    assert.equal(vol.projectedWritesMB, 1000);

    // No fixed floor: only 300 MB free is still ALLOWED when 256 MB projected writes fit (no arbitrary floor)
    writeProbe(env, { volumes: { [WORKTREE_VOL]: { freeBytes: 300 * 1e6, totalBytes: 1000 * GIB } } });
    const smallFree = check(env, 'W2');
    assertAllow(smallFree, 'E2E-V11-4 small free space but projected writes fit (no arbitrary floor)');
    const smallVol = smallFree.json.hostAdmission.projection.volumes.find((v) => v.volume === WORKTREE_VOL);
    assert.equal(smallVol.freeBytes, 300 * 1e6);
    assert.equal(smallVol.projectedWritesMB, 256);
    assert.equal(smallVol.ok, true);

    // Projected writes (2048 MB) exceed actual free bytes (300 MB) -> REFUSE
    const exceed = check(env, 'W3');
    assertRefuse(exceed, /projected writes 2048000000 bytes \(2048 MB\) exceed actual free bytes 300000000 bytes \(300 MB\) on volume/, 'E2E-V11-4 writes exceed free bytes');
    assert.equal(exceed.json.hostAdmission.projection.volumes.find((v) => v.volume === WORKTREE_VOL).ok, false);
  });

  // ---------- E2E-V11-5: unknown probe/profile fail closed ----------
  await step('E2E-V11-5 unknown probe / canonical profile / ambiguous demand fail closed; profile works', () => {
    const env = makeEnv();
    const write = (tasks, extra) => writeTracker(env, [v10Done(), ...tasks], extra);

    // missing probe file
    writeProfile(env);
    write([task('A', { resources: ['prep-a'], ownedFiles: ['scripts/a.mjs'] })]);
    const missingProbe = check(env, 'A', ['--probe-file', path.join(env.dir, 'does-not-exist-probe.json')]);
    assertRefuse(missingProbe, /unknown host probe: probe file unreadable/, 'E2E-V11-5 missing probe');

    // stale probe (61 s old; contract sampleTtlSeconds = 60 s)
    writeProbe(env, { sampledAt: '2027-01-01T11:58:59.000Z' });
    assertRefuse(check(env, 'A'), /unknown host probe: probe is stale/, 'E2E-V11-5 stale probe');

    // invalid probe value
    writeProbe(env, { cpu: { cores: 8, busyPct: 150 } });
    assertRefuse(check(env, 'A'), /unknown host probe: probe cpu \{cores,busyPct\} missing or invalid/, 'E2E-V11-5 invalid probe');

    // GPU work requires GPU probe -> fail closed
    writeProfile(env, 'runtime-engineering', { gpuPct: 10, vramPct: 12.5 });
    write([task('G', { resources: ['gpu-model'], ownedFiles: ['scripts/g.mjs'], demandClass: 'runtime-engineering' })]);
    writeProbe(env, { gpu: null });
    assertRefuse(check(env, 'G'), /unknown host probe: GPU utilization\/VRAM required \(GPU work involved\) but unavailable/, 'E2E-V11-5 missing GPU probe');

    // missing own class profile -> capacity:profile-unknown (no fabricated/default demand)
    writeProbe(env);
    write([task('U', { resources: ['prep-u'], ownedFiles: ['scripts/u.mjs'], demandClass: 'non-engineering' })]);
    assertRefuse(check(env, 'U'), /unknown demand for task U: missing own class profile profiles\/goldsettle\/non-engineering\.json \(capacity:profile-unknown/, 'E2E-V11-5 missing class profile');

    // inline task.demand (v1 Gold dialect) refused
    write([task('V', { resources: ['prep-v'], ownedFiles: ['scripts/v.mjs'], demand: { cpuCores: 1 } })]);
    assertRefuse(check(env, 'V'), /declares inline task\.demand; canonical v2 demand must come from a measured profile/, 'E2E-V11-5 inline v1 demand refused');

    // non-canonical demand class refused
    write([task('V2', { resources: ['prep-v2'], ownedFiles: ['scripts/v2.mjs'], demandClass: 'backend' })]);
    assertRefuse(check(env, 'V2'), /demand class "backend" is not a canonical v2 class/, 'E2E-V11-5 invalid demand class');

    // profile samples.n < 3 -> profile unknown
    writeProfile(env, 'e2e', {}, { samples: { n: 2, minSamples: 3 } });
    write([task('E', { resources: ['prep-e'], ownedFiles: ['scripts/e.mjs'], demandClass: 'e2e' })]);
    assertRefuse(check(env, 'E'), /has samples\.n=2 < minSamples=3 \(capacity:profile-unknown/, 'E2E-V11-5 profile n<3');

    // fabricated source refused
    writeProfile(env, 'e2e', {}, { source: 'fabricated' });
    assertRefuse(check(env, 'E'), /profile .*unsupported\/corrupt \(profile source must be "measured-telemetry"/, 'E2E-V11-5 fabricated profile source');

    // v1 demand units / unknown fields refused
    writeProfile(env, 'e2e', {}, { demand: { cpuCores: 1, ramBytes: 1024, gpu: false, diskIo: false, writeBytes: 10 } });
    assertRefuse(check(env, 'E'), /profile demand has unknown\/unsupported field|profile demand.*missing required field/, 'E2E-V11-5 v1 demand units refused');
    writeProfile(env, 'e2e', {}, { demand: { ...canonicalDemand(), diskWriteMb: 64 } });
    assertRefuse(check(env, 'E'), /profile demand has unknown\/unsupported field diskWriteMb|unknown\/unsupported field/, 'E2E-V11-5 diskWriteMb v1 key refused');
    // v1 schema id refused
    writeProfile(env, 'e2e', {}, { schema: 'pmcopilot-host-admission/1.0' });
    assertRefuse(check(env, 'E'), /expected pmcopilot-host-admission\/2\.0; v1\/unknown schema ids refused/, 'E2E-V11-5 v1 schema refused');

    // valid canonical class profile allows
    writeProfile(env, 'e2e');
    writeProbe(env);
    write([task('PB', { resources: ['prep-pb'], ownedFiles: ['scripts/pb.mjs'], demandClass: 'e2e' })]);
    const profileAllow = check(env, 'PB');
    assertAllow(profileAllow, 'E2E-V11-5 profile demand allow');
    assert.equal(profileAllow.json.hostAdmission.demand.demandSource, 'profile:e2e');
    assert.equal(profileAllow.json.hostAdmission.demand.cpuPct, 25);
    assert.equal(profileAllow.json.hostAdmission.profile.samples.n, 5);
    // corrupt profile -> fail closed
    setProfileRaw(env, 'e2e', { schema: DTO, kind: 'profile', project: 'goldsettle', class: 'e2e' });
    assertRefuse(check(env, 'PB'), /profile profiles\/goldsettle\/e2e\.json is unsupported\/corrupt/, 'E2E-V11-5 corrupt profile');
  });

  // ---------- E2E-V11-6: dependency/file/resource/PG/fixture-L3real/GPU/financial/tracker conflicts ----------
  await step('E2E-V11-6 dependency/file/resource/PG/fixture-GPU-financial-tracker conflicts refuse', () => {
    const env = makeEnv();
    writeProfile(env, 'db-free-engineering');
    writeProfile(env, 'runtime-engineering', { cpuPct: 12.5, ramPct: 1.5625, gpuPct: 10, vramPct: 12.5, diskWriteMB: 32 });
    writeTracker(env, [
      v10Done(),
      task('DEPDONE', { status: 'ready' }),
      task('DEP', { resources: ['prep-dep'], ownedFiles: ['scripts/dep.mjs'], dependsOn: ['DEPDONE'] }),
      task('H', { resources: ['prep-h'], ownedFiles: ['server/Shared.cs'], testDb: 'goldsettle_stage_task_h_l1' }),
      task('OVERLAP', { resources: ['prep-ov'], ownedFiles: ['server/**'] }),
      task('F1', { resources: ['fixture'], ownedFiles: ['tests/e2e-real/lib/fixture-x.cjs'] }),
      task('F2', { resources: ['fixture'], ownedFiles: ['tests/e2e-real/lib/fixture-y.cjs'] }),
      task('LOCKER', { resources: ['e2e-real-run'], ownedFiles: ['scripts/locker.mjs'] }),
      task('FIX', { resources: ['fixture'], ownedFiles: ['tests/e2e-real/lib/fixture-z.cjs'] }),
      task('DB2', { resources: ['prep-db2'], ownedFiles: ['scripts/db2.mjs'], testDb: 'goldsettle_stage_task_h_l1' }),
      task('PROTECTEDDB', { resources: ['prep-pdb'], ownedFiles: ['scripts/pdb.mjs'], testDb: 'goldsettle_stage_local' }),
      task('NONDISPOSABLE', { resources: ['prep-ndb'], ownedFiles: ['scripts/ndb.mjs'], testDb: 'goldsettle_stage_local_other' }),
      task('G1', { resources: ['gpu-model'], ownedFiles: ['scripts/g1.mjs'], demandClass: 'runtime-engineering' }),
      task('G2', { resources: ['prep-g2'], ownedFiles: ['scripts/g2.mjs'], demandClass: 'runtime-engineering' }),
      task('FIN2', { resources: ['real-provider'], ownedFiles: ['scripts/fin2.mjs'] }),
      task('STEWARD', { resources: ['tracker'], ownedFiles: ['docs/review/2026-12-23-task-tracker.json'] }),
      task('EDITOR', { resources: [], ownedFiles: ['docs/review/2026-12-23-task-tracker.json, handoffs/EDITOR.md'] }),
      task('S1', { resources: ['core-schema'], ownedFiles: ['server/Allocations.cs'] }),
      task('S2', { resources: ['core-schema'], ownedFiles: ['scripts/s2.mjs'] }),
    ]);
    writeProbe(env);
    const p = [spawnSleeper(), spawnSleeper(), spawnSleeper(), spawnSleeper(), spawnSleeper()];

    // dependency not done
    assertRefuse(check(env, 'DEP'), /dependency DEPDONE is not done \(status ready\)/, 'E2E-V11-6 dependency');

    // active H lease -> file overlap / DB collision / resource/path conflicts
    assertAllow(acquire(env, 'H', 'l1', 'plan/rev4.11/H', p[0]), 'E2E-V11-6 acquire H');
    heartbeatAllow(env, 'H', 'l1', 'plan/rev4.11/H');
    assertRefuse(check(env, 'OVERLAP'), /file ownership overlap with active task H .*server\/shared\.cs/, 'E2E-V11-6 file overlap');
    assertRefuse(check(env, 'DB2'), /test database collision: goldsettle_stage_task_h_l1 is already reserved by/, 'E2E-V11-6 test DB collision');
    assertRefuse(check(env, 'PROTECTEDDB'), /protected application database goldsettle_stage_local/, 'E2E-V11-6 protected DB');
    assertRefuse(check(env, 'NONDISPOSABLE'), /non-disposable test database goldsettle_stage_local_other/, 'E2E-V11-6 non-disposable DB name');
    assertRefuse(check(env, 'FIN2'), /declares prohibited resource real-provider/, 'E2E-V11-6 financial scope resource');

    // fixture lock implies steward-serialized e2e-real-run lock in adaptive mode
    const f1Lease = acquire(env, 'F1', 'l2', 'plan/rev4.11/F1', p[1]);
    assertAllow(f1Lease, 'E2E-V11-6 acquire F1 fixture');
    heartbeatAllow(env, 'F1', 'l2', 'plan/rev4.11/F1');
    assert.ok(f1Lease.json.requiredLocks.includes('e2e-real-run'), `requiredLocks must include e2e-real-run: ${JSON.stringify(f1Lease.json.requiredLocks)}`);
    assert.deepEqual(leaseFiles(env), ['e2e-real-run.json', 'fixture.json', 'prep-h.json']);
    assertRefuse(check(env, 'F2'), /exclusive resource conflict: fixture is leased by task F1/, 'E2E-V11-6 fixture conflict');
    const locker = acquire(env, 'LOCKER', 'l3', 'plan/rev4.11/LOCKER', p[2]);
    assertRefuse(locker, /exclusive resource conflict: e2e-real-run is leased by task F1/, 'E2E-V11-6 L3-real round serialization');
    assertRefuse(check(env, 'FIX'), /exclusive resource conflict: (fixture|e2e-real-run) is leased by task F1/, 'E2E-V11-6 fixture/L3-real not steward-serialized');

    // GPU/Ollama contention (no shared gpu-model resource between G1 and G2; G2 profile requests GPU)
    assertAllow(acquire(env, 'G1', 'l4', 'plan/rev4.11/G1', p[3]), 'E2E-V11-6 acquire G1 GPU');
    heartbeatAllow(env, 'G1', 'l4', 'plan/rev4.11/G1');
    assertRefuse(check(env, 'G2'), /GPU\/Ollama contention: .* requires GPU\/Ollama inference/, 'E2E-V11-6 GPU/Ollama contention');

    // tracker single-writer conflict and schema migration in flight
    const steward = acquire(env, 'STEWARD', 'steward', 'plan/rev4.11/STEWARD', p[4]);
    assertAllow(steward, 'E2E-V11-6 acquire STEWARD tracker');
    heartbeatAllow(env, 'STEWARD', 'steward', 'plan/rev4.11/STEWARD');
    assertRefuse(check(env, 'EDITOR'), /exclusive resource conflict: tracker is leased by task STEWARD/, 'E2E-V11-6 tracker single writer');

    const s1 = acquire(env, 'S1', 'l5', 'plan/rev4.11/S1', spawnSleeper());
    assertAllow(s1, 'E2E-V11-6 acquire S1 core-schema');
    heartbeatAllow(env, 'S1', 'l5', 'plan/rev4.11/S1');
    assertRefuse(check(env, 'S2'), /exclusive resource conflict: core-schema is leased by task S1[\s\S]*schema migration in flight: core-schema lease held by task S1/, 'E2E-V11-6 schema migration in flight');
    assertNoLock(env, 'E2E-V11-6');
  });

  // ---------- E2E-V11-7: duplicate lane/PID/task/branch and port/DB refuse ----------
  await step('E2E-V11-7 duplicate lane/PID/task/branch and port/test-DB collision refuse', () => {
    const env = makeEnv();
    writeProfile(env);
    writeTracker(env, [
      v10Done(),
      task('A', { resources: ['prep-a'], ownedFiles: ['scripts/a.mjs'], ports: [5192], testDb: 'goldsettle_stage_task_a_l1' }),
      task('B', { resources: ['prep-b'], ownedFiles: ['scripts/b.mjs'], ports: [5193], testDb: 'goldsettle_stage_task_b_l1' }),
      task('C', { resources: ['prep-c'], ownedFiles: ['scripts/c.mjs'], ports: [5192] }),
      task('D', { resources: ['prep-d'], ownedFiles: ['scripts/d.mjs'], testDb: 'goldsettle_stage_task_a_l1' }),
      task('E', { resources: ['prep-e'], ownedFiles: ['scripts/e.mjs'], ports: [5182] }),
    ]);
    writeProbe(env);
    const p1 = spawnSleeper();
    const p2 = spawnSleeper();
    const p3 = spawnSleeper();

    const gotA = acquire(env, 'A', 'l1', 'plan/rev4.11/A', p1);
    assertAllow(gotA, 'E2E-V11-7 acquire A');
    assert.deepEqual(leaseFiles(env), ['prep-a.json']);
    assert.equal(ownReservationFiles(env).length, 1);
    const leaseA = readJson(path.join(env.locks, 'prep-a.json'));
    assert.deepEqual(leaseA.ports, [5192]);
    assert.equal(leaseA.testDb, 'goldsettle_stage_task_a_l1');

    assertRefuse(acquire(env, 'A', 'l2', 'plan/rev4.11/A', p2), /duplicate task A: another lease exists/, 'E2E-V11-7 duplicate task');
    assertRefuse(acquire(env, 'A', 'l1', 'other-branch', p2), /duplicate task A: another lease exists/, 'E2E-V11-7 duplicate task other branch');
    assertRefuse(acquire(env, 'B', 'l1', 'plan/rev4.11/B', p2), /duplicate lane l1: .*already uses lane l1/, 'E2E-V11-7 duplicate lane');
    assertRefuse(acquire(env, 'B', 'l2', 'plan/rev4.11/A', p2), /duplicate branch plan\/rev4\.11\/A: .*already uses branch plan\/rev4\.11\/A/, 'E2E-V11-7 duplicate branch');
    assertRefuse(acquire(env, 'B', 'l2', 'plan/rev4.11/B', p1), /duplicate live PID \d+: .*already uses this PID/, 'E2E-V11-7 duplicate live PID');
    assertRefuse(acquire(env, 'C', 'l3', 'plan/rev4.11/C', p3), /port collision: 5192 already reserved by/, 'E2E-V11-7 port collision');
    assertRefuse(acquire(env, 'D', 'l3', 'plan/rev4.11/D', p3), /test database collision: goldsettle_stage_task_a_l1 is already reserved by/, 'E2E-V11-7 test DB collision');
    assertRefuse(check(env, 'E'), /declares protected shared port 5182 \(main application port\); port collision refused/, 'E2E-V11-7 protected port');

    assert.deepEqual(leaseFiles(env), ['prep-a.json'], 'refusals created no extra leases');
    assert.equal(ownReservationFiles(env).length, 1, 'refusals created no extra reservations');
    assertNoLock(env, 'E2E-V11-7');
  });

  // ---------- E2E-V11-8: cross-project canonical reservation / DTO corruption / atomic lock race ----------
  await step('E2E-V11-8 cross-project canonical reservation, corrupt DTO fail-closed and atomic admission.lock race', async () => {
    // (a) foreign PM canonical reserved reservation pending pushes RAM >75%
    let env = makeEnv();
    writeProfile(env, 'db-free-engineering', { cpuPct: 25, ramPct: 1.5625 });
    writeTracker(env, [v10Done(), task('A', { resources: ['prep-a'], ownedFiles: ['scripts/a.mjs'] })]);
    writeProbe(env, { memory: { totalBytes: 32 * GIB, usedBytes: 24 * GIB - 512 * MIB } });
    writeReservation(env, 'pmcopilot', 'PROC-06', { state: 'reserved', effectiveSinceUtc: NOW });
    const foreignPending = check(env, 'A');
    assertRefuse(foreignPending, /host RAM projection .* exceeds 75% .*pending-unreflected 30% \+ profile-new 1\.5625%/, 'E2E-V11-8 foreign pending projection');
    assert.equal(foreignPending.json.hostAdmission.projection.ram.pendingUnreflectedPct, 30);
    assert.equal(foreignPending.json.hostAdmission.reservations.foreign.length, 1);
    assert.equal(foreignPending.json.hostAdmission.reservations.foreign[0].pendingCounted, true);
    assert.equal(foreignPending.json.hostAdmission.reservations.foreign[0].project, 'pmcopilot');

    // active foreign reservation is not pending (active load already in measurement; no double count)
    writeReservation(env, 'pmcopilot', 'PROC-06', { state: 'active', effectiveSinceUtc: NOW });
    writeProbe(env);
    const foreignActive = check(env, 'A');
    assertAllow(foreignActive, 'E2E-V11-8 foreign active not double-counted');
    assert.equal(foreignActive.json.hostAdmission.projection.ram.pendingUnreflectedPct, 0);
    assert.equal(foreignActive.json.hostAdmission.reservations.foreign[0].pendingCounted, false);

    // (b) corrupt / unsupported / v1 / legacy entries fail closed and stay byte-identical
    env = makeEnv();
    writeProfile(env);
    writeTracker(env, [v10Done(), task('A', { resources: ['prep-a'], ownedFiles: ['scripts/a.mjs'] })]);
    writeProbe(env);
    const badDir = path.join(env.hostRoot, 'registry', 'pmcopilot');
    fs.mkdirSync(badDir, { recursive: true });
    const badFile = path.join(badDir, 'bad.json');
    fs.writeFileSync(badFile, '{not valid json');
    const badBefore = fs.readFileSync(badFile, 'utf8');
    assertRefuse(check(env, 'A'), /host reservation pmcopilot\/bad\.json is corrupt JSON .*capacity:foreign-unknown; fail closed \(foreign entries are never modified\)/, 'E2E-V11-8 corrupt foreign reservation');
    assert.equal(fs.readFileSync(badFile, 'utf8'), badBefore, 'foreign corrupt entry untouched');
    const badAcquire = acquire(env, 'A', 'l1', 'plan/rev4.11/A', spawnSleeper());
    assertRefuse(badAcquire, /pmcopilot\/bad\.json is corrupt JSON/, 'E2E-V11-8 corrupt foreign blocks acquire');
    assert.equal(fs.existsSync(env.locks), false, 'refused acquire created no leases');
    assert.equal(fs.readFileSync(badFile, 'utf8'), badBefore, 'foreign corrupt entry untouched after refused acquire');
    fs.rmSync(badFile);

    // v1 schema + Gold V11 field names in foreign namespace refused read-only
    const v1 = writeReservation(env, 'pmcopilot', 'v1-sess', { schema: 'pmcopilot-host-admission/1.0' });
    const v1Raw = fs.readFileSync(v1.filePath, 'utf8');
    assertRefuse(check(env, 'A'), /host reservation pmcopilot\/v1-sess\.json is unsupported\/corrupt \(schema is "pmcopilot-host-admission\/1\.0"/, 'E2E-V11-8 v1 DTO refused');
    assert.equal(fs.readFileSync(v1.filePath, 'utf8'), v1Raw, 'foreign v1 entry untouched');
    fs.rmSync(v1.filePath);
    const stateStarting = writeReservation(env, 'pmcopilot', 'starting-sess', { state: 'starting' });
    assertRefuse(check(env, 'A'), /state "starting" is not canonical \(allowed: reserved, active, released; no starting\)/, 'E2E-V11-8 state starting refused');
    fs.rmSync(stateStarting.filePath);
    const units = writeReservation(env, 'pmcopilot', 'units-sess', { demand: { cpuCores: 1, ramBytes: 1024 } });
    const unitsRaw = fs.readFileSync(units.filePath, 'utf8');
    assertRefuse(check(env, 'A'), /host reservation pmcopilot\/units-sess\.json is unsupported\/corrupt/, 'E2E-V11-8 v1 demand units refused');
    assert.equal(fs.readFileSync(units.filePath, 'utf8'), unitsRaw, 'foreign units entry byte-identical');
    fs.rmSync(units.filePath);
    // legacy namespace directory refused (no auto-migration, dir untouched)
    const legacyDir = path.join(env.hostRoot, 'registry', 'GoldSettle');
    fs.mkdirSync(legacyDir, { recursive: true });
    const legacyFile = path.join(legacyDir, 'x.json');
    fs.writeFileSync(legacyFile, JSON.stringify(baseReservation({ project: 'GoldSettle', sessionId: 'x' }), null, 2));
    const legacyRaw = fs.readFileSync(legacyFile, 'utf8');
    assertRefuse(check(env, 'A'), /registry namespace directory "GoldSettle" is unknown\/legacy \(namespace "GoldSettle" is legacy v1 casing \(retired; no auto-migration\)/, 'E2E-V11-8 legacy namespace refused');
    assert.equal(fs.readFileSync(legacyFile, 'utf8'), legacyRaw, 'legacy dir entry untouched');
    fs.rmSync(legacyDir, { recursive: true, force: true });
    // corrupt foreign profile / v1 profile / corrupt foreign telemetry lines
    const profileDir = path.join(env.hostRoot, 'profiles', 'pmcopilot');
    fs.mkdirSync(profileDir, { recursive: true });
    const badProfile = path.join(profileDir, 'db-free-engineering.json');
    fs.writeFileSync(badProfile, '{bad');
    assertRefuse(check(env, 'A'), /host profile pmcopilot\/db-free-engineering\.json is corrupt JSON/, 'E2E-V11-8 corrupt foreign profile');
    fs.writeFileSync(badProfile, JSON.stringify({ schema: 'pmcopilot-host-admission-profile/1.0', project: 'pmcopilot', class: 'db-free-engineering' }));
    assertRefuse(check(env, 'A'), /host profile pmcopilot\/db-free-engineering\.json is unsupported\/corrupt \(schema is "pmcopilot-host-admission-profile\/1\.0"/, 'E2E-V11-8 v1 foreign profile refused');
    fs.rmSync(badProfile);
    const telemetryDir = path.join(env.hostRoot, 'telemetry', 'pmcopilot');
    fs.mkdirSync(telemetryDir, { recursive: true });
    const badTelemetry = path.join(telemetryDir, 'sessions.jsonl');
    fs.writeFileSync(badTelemetry, '{bad}\n');
    assertRefuse(check(env, 'A'), /host telemetry pmcopilot\/sessions\.jsonl line 1 is corrupt JSON/, 'E2E-V11-8 corrupt foreign telemetry');
    fs.writeFileSync(badTelemetry, JSON.stringify({ schema: DTO, kind: 'admission-sample', project: 'pmcopilot', sessionId: 'sessions' }) + '\n');
    assertRefuse(check(env, 'A'), /unsupported\/corrupt \(kind is "admission-sample" \(unsupported telemetry kind; canonical kinds are telemetry-sample and release/, 'E2E-V11-8 v1 telemetry kind refused');
    fs.rmSync(badTelemetry);
    fs.rmSync(telemetryDir, { recursive: true, force: true });

    // (c) active canonical foreign admission.lock serializes and refuses; lock untouched
    env = makeEnv();
    writeProfile(env);
    writeTracker(env, [v10Done(), task('A', { resources: ['prep-a'], ownedFiles: ['scripts/a.mjs'] })]);
    writeProbe(env);
    const lockFile = writeLock(env, { project: 'pmcopilot', card: 'PROC-06', lane: 'engineering', pid: ALIVE_PID });
    const lockBefore = fs.readFileSync(lockFile, 'utf8');
    assertRefuse(check(env, 'A'), /host admission lock held by project pmcopilot card PROC-06 lane engineering pid .* \(host-wide observation\/admission is serialized; retry after holder finishes\)/, 'E2E-V11-8 active lock check');
    assert.equal(fs.readFileSync(lockFile, 'utf8'), lockBefore, 'active foreign lock left untouched');

    // (d) stale admission.lock fails closed until explicit audited recover-stale
    writeLock(env, { project: 'pmcopilot', card: 'PROC-06', lane: 'engineering', pid: DEAD_PID });
    assertRefuse(check(env, 'A'), /stale host admission lock at .* held by project pmcopilot card PROC-06 lane engineering pid 2147483647 \(pid 2147483647 is not alive\); explicit recovery required: recover-stale --resource admission-lock/, 'E2E-V11-8 stale lock');
    const recMissingReason = runJson(['recover-stale', '--resource', 'admission-lock', '--actor', 'integration-steward', ...baseArgs(env)]);
    assert.equal(recMissingReason.status, 2);
    const recovered = runJson(['recover-stale', '--resource', 'admission-lock', '--actor', 'integration-steward', '--reason', 'foreign lane crashed; lock expired', ...baseArgs(env)]);
    assert.equal(recovered.status, 0, `recover admission-lock: ${recovered.stdout}`);
    assert.equal(recovered.json.decision, 'ALLOW');
    assert.equal(recovered.json.recovered.resource, 'admission-lock');
    assert.equal(recovered.json.recovered.action, 'removed-stale-lock');
    assert.equal(fs.existsSync(lockFile), false, 'stale lock removed by explicit recovery');
    const audit = fs.readFileSync(path.join(env.locks, 'recoveries.jsonl'), 'utf8').trim().split('\n');
    const auditRecord = JSON.parse(audit[audit.length - 1]);
    assert.equal(auditRecord.schema, 'goldsettle-lane-lease-recovery-v1');
    assert.equal(auditRecord.contract, DTO);
    assert.equal(auditRecord.resource, 'admission-lock');
    assert.equal(auditRecord.actor, 'integration-steward');
    assert.equal(auditRecord.action, 'removed-stale-lock');
    assert.equal(fs.existsSync(path.join(env.hostRoot, 'telemetry', 'goldsettle', 'recoveries.jsonl')), false, 'recoveries never written as non-canonical shared telemetry');
    assertAllow(check(env, 'A'), 'E2E-V11-8 allow after explicit lock recovery');

    // (e) atomic race: two concurrent acquires for the same task -> exactly one ALLOW
    env = makeEnv();
    writeProfile(env);
    writeTracker(env, [v10Done(), task('A', { resources: ['prep-a'], ownedFiles: ['scripts/a.mjs'] })]);
    writeProbe(env);
    const racePid1 = spawnSleeper();
    const racePid2 = spawnSleeper();
    const base = baseArgs(env);
    const probe = probeArgs(env);
    const args1 = ['acquire', '--task', 'A', '--lane', 'l1', '--branch', 'plan/rev4.11/A', '--pid', String(racePid1), '--ttl-seconds', '3600', ...base, ...probe];
    const args2 = ['acquire', '--task', 'A', '--lane', 'l2', '--branch', 'plan/rev4.11/A', '--pid', String(racePid2), '--ttl-seconds', '3600', ...base, ...probe];
    const [r1, r2] = await Promise.all([runCliAsync(args1), runCliAsync(args2)]);
    const allows = [r1, r2].filter((r) => r.status === 0);
    const refuses = [r1, r2].filter((r) => r.status === 2);
    assert.equal(allows.length, 1, `atomic race must admit exactly one (statuses ${r1.status}, ${r2.status}; ${r1.stdout.slice(0, 300)} | ${r2.stdout.slice(0, 300)})`);
    assert.equal(refuses.length, 1, 'atomic race must refuse the loser');
    const loserText = (refuses[0].json && refuses[0].json.blockers ? refuses[0].json.blockers : []).join('\n');
    assert.match(loserText, /host admission lock held by project goldsettle|duplicate task A|duplicate lane/, `loser blocker: ${loserText}`);
    assert.deepEqual(leaseFiles(env), ['prep-a.json'], 'exactly one lease after race');
    assert.equal(ownReservationFiles(env).length, 1, 'exactly one reservation after race');
    assertNoLock(env, 'E2E-V11-8 race');
  });

  // ---------- E2E-V11-9: legacy lease compatibility and own-only lifecycle/recovery/retention ----------
  await step('E2E-V11-9 legacy lease compatibility, legacy mode unchanged, own-only heartbeat/release/recovery, released retention', () => {
    // (a) pending activation / no adaptive policy keeps legacy V10 behaviour (maxLanes=3) and never creates the root
    let env = makeEnv();
    writeTracker(
      env,
      [
        v10Done(),
        task('H1', { resources: ['fixture'], ownedFiles: ['tests/a.cjs'] }),
        task('H2', { resources: ['ui'], ownedFiles: ['tests/b.cjs'] }),
        task('H3', { resources: ['core-schema'], ownedFiles: ['tests/c.cjs'] }),
        task('T4', { resources: ['ocr-service'], ownedFiles: ['ocr-service/x.cs'] }),
      ],
      { adaptiveHostAdmissionPolicy: { status: 'approved-pending-activation', revision: '4.11' } }
    );
    fs.mkdirSync(env.locks, { recursive: true });
    for (const [res, t] of [['fixture', 'H1'], ['ui', 'H2'], ['core-schema', 'H3']]) {
      writeRawLease(env, res, { task: t, lane: 'l1', branch: `plan/rev4.11/${t}` });
    }
    const legacy = check(env, 'T4');
    assertRefuse(legacy, /lane limit reached: 3 active task\(s\) \(H1, H2, H3\) >= max 3/, 'E2E-V11-9 legacy pending activation lane limit');
    assert.equal(legacy.json.adaptiveHostAdmission, false);
    assert.equal(fs.existsSync(env.hostRoot), false, 'legacy mode never creates the shared host-admission root');

    // (b) in adaptive mode a legacy lease (no canonical reservation/demand) stays valid (not corrupt) but fails closed
    env = makeEnv();
    writeProfile(env, 'db-free-engineering');
    writeTracker(env, [
      v10Done(),
      task('LEGACY', { resources: ['prep-legacy'], ownedFiles: ['scripts/legacy.mjs'] }),
      task('A', { resources: ['prep-a'], ownedFiles: ['scripts/a.mjs'] }),
      task('B', { resources: ['prep-b'], ownedFiles: ['scripts/b.mjs'] }),
    ]);
    writeProbe(env);
    const legacyFile = writeRawLease(env, 'prep-legacy', { task: 'LEGACY', lane: 'l1', branch: 'plan/rev4.11/LEGACY' });
    const legacyRaw = fs.readFileSync(legacyFile, 'utf8');
    const status = runJson(['status', ...baseArgs(env)]);
    assert.equal(status.status, 0);
    assert.equal(status.json.leases.find((l) => l.resource === 'prep-legacy').status, 'active');
    assert.equal(status.json.hostAdmission.contract, DTO);
    assert.match(
      blockerTextOf(check(env, 'A')),
      /active GoldSettle lease prep-legacy\.json \(task LEGACY lane l1 branch plan\/rev4\.11\/LEGACY\) has no matching canonical v2 reservation\/demand: unreflected incremental demand is unknown; fail closed/,
      'E2E-V11-9 legacy lease conservative fail-closed'
    );
    // another task's release never removes the legacy lease
    const otherRelease = runJson(['release', '--task', 'A', ...baseArgs(env)]);
    assert.equal(otherRelease.status, 0);
    assert.deepEqual(otherRelease.json.released, []);
    assert.equal(fs.existsSync(legacyFile), true, 'legacy lease never removed by another lane');
    assert.equal(fs.readFileSync(legacyFile, 'utf8'), legacyRaw, 'legacy lease never edited by another lane');
    // own heartbeat/release work on the legacy lease (no reservation -> no probe/lock needed)
    fs.rmSync(env.probePath, { force: true });
    const ownBeat = runJson(['heartbeat', '--task', 'LEGACY', '--lane', 'l1', '--ttl-seconds', '120', ...baseArgs(env)]);
    assert.equal(ownBeat.status, 0, `legacy heartbeat: ${ownBeat.stdout}`);
    assert.equal(ownBeat.json.updated.length, 1);
    const ownRelease = runJson(['release', '--task', 'LEGACY', '--lane', 'l1', ...baseArgs(env)]);
    assert.equal(ownRelease.status, 0);
    assert.deepEqual(leaseFiles(env), []);
    writeProbe(env);
    assertAllow(check(env, 'A'), 'E2E-V11-9 allow after legacy lease released');

    // (c) own-only heartbeat/release of canonical reservation + telemetry-sample/release lines; foreign untouched
    const pidB = spawnSleeper();
    assertAllow(acquire(env, 'B', 'l5', 'plan/rev4.11/B', pidB), 'E2E-V11-9 acquire B');
    const ownResFile = ownReservationFiles(env)[0];
    const ownResPath = path.join(env.hostRoot, 'registry', 'goldsettle', ownResFile);
    const ownRes = readJson(ownResPath);
    assertCanonicalReservation(ownRes, 'E2E-V11-9 B reservation');
    // active own reservation recovery is refused
    const activeRecover = runJson(['recover-stale', '--resource', `reservation:${ownRes.sessionId}`, '--actor', 'integration-steward', '--reason', 'not stale', ...baseArgs(env)]);
    assert.equal(activeRecover.status, 2);
    assert.match(activeRecover.json.blockers.join('\n'), /is active .*refusing stale recovery/);
    // foreign canonical reservation (pmcopilot) stays byte-identical
    const foreign = writeReservation(env, 'pmcopilot', 'PROC-05', { state: 'active', card: 'PROC-05', lane: 'review', class: 'non-engineering', demand: { cpuPct: 1, ramPct: 1, gpuPct: null, vramPct: null, diskIoPct: null, diskWriteMB: 0.5 } });
    const foreignRaw = fs.readFileSync(foreign.filePath, 'utf8');
    const beatB = runJson(['heartbeat', '--task', 'B', '--lane', 'l5', '--ttl-seconds', '120', ...baseArgs(env), ...probeArgs(env)]);
    assert.equal(beatB.status, 0, `heartbeat B: ${beatB.stdout.slice(0, 400)} stderr=${beatB.stderr.slice(0, 200)}`);
    assert.equal(beatB.json.updated.length, 1);
    assert.equal(beatB.json.updatedReservations.length, 1);
    const beatLease = readJson(path.join(env.locks, 'prep-b.json'));
    assert.equal(beatLease.demand.cpuPct, 25, 'heartbeat preserved canonical additive demand field');
    assert.equal(beatLease.expiresAt, '2027-01-01T12:02:00.000Z');
    const beatRes = readJson(ownResPath);
    assertCanonicalReservation(beatRes, 'E2E-V11-9 B active');
    assert.equal(beatRes.state, 'active');
    assert.equal(beatRes.expiresAtUtc, '2027-01-01T12:02:00.000Z');
    assert.equal(beatRes.demand.cpuPct, 25);
    const telLines = fs.readFileSync(path.join(env.hostRoot, 'telemetry', 'goldsettle', `${ownRes.sessionId}.jsonl`), 'utf8').trim().split('\n');
    assert.equal(telLines.length, 1);
    assertCanonicalTelemetrySample(JSON.parse(telLines[0]), ownRes.sessionId, 'E2E-V11-9 heartbeat telemetry sample');
    // wrong lane release releases nothing; correct lane release retains released state + release telemetry
    const wrongLaneRelease = runJson(['release', '--task', 'B', '--lane', 'l9', ...baseArgs(env)]);
    assert.equal(wrongLaneRelease.status, 0);
    assert.deepEqual(wrongLaneRelease.json.released, []);
    assert.deepEqual(wrongLaneRelease.json.releasedReservations, []);
    const relB = runJson(['release', '--task', 'B', '--lane', 'l5', ...baseArgs(env)]);
    assert.equal(relB.status, 0, `release B: ${relB.stdout}`);
    assert.deepEqual(relB.json.released.length, 1);
    assert.equal(relB.json.releasedReservations.length, 1);
    assert.equal(relB.json.releasedReservations[0].state, 'released');
    assert.equal(relB.json.releasedReservations[0].retained, true);
    assert.deepEqual(leaseFiles(env), []);
    assert.deepEqual(ownReservationFiles(env), [ownResFile], 'released reservation stays in place (never deleted at release)');
    const releasedRes = readJson(ownResPath);
    assertCanonicalReservation(releasedRes, 'E2E-V11-9 B released');
    assert.equal(releasedRes.state, 'released');
    assert.equal(releasedRes.releasedUtc, NOW);
    const telAfterRelease = fs.readFileSync(path.join(env.hostRoot, 'telemetry', 'goldsettle', `${ownRes.sessionId}.jsonl`), 'utf8').trim().split('\n');
    assert.equal(telAfterRelease.length, 2);
    assertCanonicalRelease(JSON.parse(telAfterRelease[1]), ownRes.sessionId, 'E2E-V11-9 release telemetry');
    assert.deepEqual(foreignReservationFiles(env, 'pmcopilot'), ['PROC-05.json']);
    assert.equal(fs.readFileSync(foreign.filePath, 'utf8'), foreignRaw, 'foreign reservation never modified');
    // foreign card name in release must not touch foreign namespace
    const foreignNamedRelease = runJson(['release', '--task', 'PROC-05', ...baseArgs(env)]);
    assert.equal(foreignNamedRelease.status, 0);
    assert.deepEqual(foreignNamedRelease.json.releasedReservations, []);
    assert.equal(fs.existsSync(foreign.filePath), true, 'foreign reservation untouched by release');
    // released reservation is ignored for pending/projection even with huge demand
    const releasedHuge = writeReservation(env, 'goldsettle', 'huge-released', {
      project: 'goldsettle',
      sessionId: 'huge-released',
      card: 'OLD',
      lane: 'lold',
      state: 'released',
      releasedUtc: NOW,
      demand: { cpuPct: 95, ramPct: 95, gpuPct: null, vramPct: null, diskIoPct: null, diskWriteMB: 95 },
      effectiveSinceUtc: NOW,
    });
    const checkAfterReleased = check(env, 'A');
    assertAllow(checkAfterReleased, 'E2E-V11-9 released entry ignored for demand');
    assert.equal(checkAfterReleased.json.hostAdmission.projection.cpu.pendingUnreflectedPct, 0);
    assert.ok(checkAfterReleased.json.hostAdmission.reservations.own.some((r) => r.state === 'released' && r.ignored === true));

    // (d) stale own reservation (expired): fail closed; explicit recover marks released (retained), release telemetry line
    const staleOwn = writeReservation(env, 'goldsettle', 'dead-sess', {
      project: 'goldsettle',
      sessionId: 'dead-sess',
      card: 'STALE',
      lane: 'l6',
      state: 'reserved',
      createdAtUtc: '2027-01-01T10:00:00.000Z',
      effectiveSinceUtc: '2027-01-01T10:00:00.000Z',
      heartbeatUtc: '2027-01-01T10:00:00.000Z',
      expiresAtUtc: '2027-01-01T11:00:00.000Z',
    });
    assertRefuse(check(env, 'A'), /stale host reservation goldsettle\/dead-sess\.json \(card STALE lane l6 state reserved; expired at 2027-01-01T11:00:00\.000Z\); explicit recovery required: recover-stale --resource reservation:dead-sess/, 'E2E-V11-9 stale own reservation');
    const recOwn = runJson(['recover-stale', '--resource', 'reservation:dead-sess', '--actor', 'integration-steward', '--reason', 'lane crashed', ...baseArgs(env)]);
    assert.equal(recOwn.status, 0, `recover own reservation: ${recOwn.stdout}`);
    assert.equal(recOwn.json.recovered.action, 'marked-released');
    assert.equal(fs.existsSync(staleOwn.filePath), true, 'stale own reservation recovery retains released entry');
    const staleAfter = readJson(staleOwn.filePath);
    assertCanonicalReservation(staleAfter, 'E2E-V11-9 stale recovered');
    assert.equal(staleAfter.state, 'released');
    assert.equal(staleAfter.releasedUtc, NOW);
    const recAudit = fs.readFileSync(path.join(env.locks, 'recoveries.jsonl'), 'utf8').trim().split('\n').map((l) => JSON.parse(l));
    assert.ok(recAudit.some((r) => r.resource === 'reservation:dead-sess' && r.action === 'marked-released'));
    assert.equal(fs.existsSync(path.join(env.hostRoot, 'telemetry', 'goldsettle', 'recoveries.jsonl')), false, 'no non-canonical shared recovery telemetry');
    // releasing/recovering an already released reservation is refused
    const releasedRecover = runJson(['recover-stale', '--resource', 'reservation:dead-sess', '--actor', 'integration-steward', '--reason', 'retained', ...baseArgs(env)]);
    assert.equal(releasedRecover.status, 2);
    assert.match(releasedRecover.json.blockers.join('\n'), /is released .*retention applies for 30 days/);
    // foreign stale reservation: fails closed read-only; GoldSettle cannot recover it
    const foreignStale = writeReservation(env, 'pmcopilot', 'dead-foreign', {
      card: 'PROC-OLD',
      lane: 'x',
      state: 'reserved',
      createdAtUtc: '2027-01-01T10:00:00.000Z',
      effectiveSinceUtc: '2027-01-01T10:00:00.000Z',
      heartbeatUtc: '2027-01-01T10:00:00.000Z',
      expiresAtUtc: '2027-01-01T11:00:00.000Z',
    });
    const foreignRaw2 = fs.readFileSync(foreignStale.filePath, 'utf8');
    assertRefuse(check(env, 'A'), /stale foreign host reservation pmcopilot\/dead-foreign\.json .* capacity:foreign-unknown; foreign entries are read-only and fail closed/, 'E2E-V11-9 stale foreign reservation');
    const foreignRecover = runJson(['recover-stale', '--resource', 'reservation:dead-foreign', '--actor', 'integration-steward', '--reason', 'foreign', ...baseArgs(env)]);
    assert.equal(foreignRecover.status, 2);
    assert.match(foreignRecover.json.blockers.join('\n'), /no host reservation file at .*goldsettle.*dead-foreign\.json|no host reservation file at .*goldsettle\/dead-foreign\.json/);
    assert.equal(fs.existsSync(foreignStale.filePath), true, 'foreign stale reservation untouched');
    assert.equal(fs.readFileSync(foreignStale.filePath, 'utf8'), foreignRaw2, 'foreign stale reservation byte-identical');
    fs.rmSync(foreignStale.filePath);

    // (e) corrupt own reservation requires --allow-corrupt
    const corruptDir = path.join(env.hostRoot, 'registry', 'goldsettle');
    const corruptFile = path.join(corruptDir, 'corrupt.json');
    fs.writeFileSync(corruptFile, '{oops');
    assertRefuse(check(env, 'A'), /host reservation goldsettle\/corrupt\.json is corrupt JSON/, 'E2E-V11-9 corrupt own reservation fail closed');
    const noFlag = runJson(['recover-stale', '--resource', 'reservation:corrupt', '--actor', 'integration-steward', '--reason', 'cleanup', ...baseArgs(env)]);
    assert.equal(noFlag.status, 2);
    assert.match(noFlag.json.blockers.join('\n'), /is corrupt .*pass --allow-corrupt/);
    const withFlag = runJson(['recover-stale', '--resource', 'reservation:corrupt', '--actor', 'integration-steward', '--reason', 'corrupt cleanup', '--allow-corrupt', ...baseArgs(env)]);
    assert.equal(withFlag.status, 0, `corrupt reservation recovery: ${withFlag.stdout}`);
    assert.equal(withFlag.json.recovered.action, 'removed-corrupt-own-reservation');
    assert.equal(fs.existsSync(corruptFile), false);
    assertAllow(check(env, 'A'), 'E2E-V11-9 clean after corrupt recovery');
    assertNoLock(env, 'E2E-V11-9');

    // (f) released retention + own-only cleanup-released (dry-run, --apply; foreign released never deleted)
    const nowLater = '2027-02-01T12:00:00.000Z'; // 31 days after NOW
    const recent = writeReservation(env, 'goldsettle', 'recent-rel', {
      project: 'goldsettle',
      sessionId: 'recent-rel',
      card: 'RECENT',
      lane: 'lrecent',
      state: 'released',
      releasedUtc: '2027-02-01T00:00:00.000Z', // 12h old at cleanup -> retained
    });
    const foreignReleased = writeReservation(env, 'pmcopilot', 'PROC-03', {
      card: 'PROC-03',
      lane: 'review',
      state: 'released',
      releasedUtc: '2026-12-01T00:00:00.000Z',
    });
    const foreignReleasedRaw = fs.readFileSync(foreignReleased.filePath, 'utf8');
    const ownBeforeCleanup = ownReservationFiles(env);
    // B released at NOW (31 days old at nowLater), dead-sess released at NOW, huge-released released NOW, recent-rel fresh
    const dryRun = runJson(['cleanup-released', ...baseArgs(env), '--now', nowLater]);
    assert.equal(dryRun.status, 0, `cleanup dry-run: ${dryRun.stdout}`);
    assert.equal(dryRun.json.decision, 'ALLOW');
    assert.equal(dryRun.json.apply, false);
    assert.deepEqual(dryRun.json.removed, []);
    assert.ok(dryRun.json.eligible.length >= 3, `eligible released entries: ${JSON.stringify(dryRun.json.eligible)}`);
    assert.ok(dryRun.json.eligible.some((e) => e.sessionId === ownRes.sessionId));
    assert.ok(dryRun.json.retained.some((e) => e.sessionId === 'recent-rel' && /retention 30 days not elapsed/.test(e.reason)));
    assert.deepEqual(ownReservationFiles(env), ownBeforeCleanup, 'dry-run deletes nothing');
    const applied = runJson(['cleanup-released', '--apply', ...baseArgs(env), '--now', nowLater]);
    assert.equal(applied.status, 0, `cleanup apply: ${applied.stdout}`);
    assert.equal(applied.json.decision, 'ALLOW');
    assert.ok(applied.json.removed.some((e) => e.sessionId === ownRes.sessionId));
    assert.ok(applied.json.removed.some((e) => e.sessionId === 'dead-sess'));
    assert.equal(fs.existsSync(recent.filePath), true, 'released entry younger than 30 days retained');
    assert.equal(fs.existsSync(foreignReleased.filePath), true, 'foreign released entry never deleted');
    assert.equal(fs.readFileSync(foreignReleased.filePath, 'utf8'), foreignReleasedRaw, 'foreign released entry byte-identical');
    assert.equal(ownReservationFiles(env).includes(ownResFile), false, 'own released entry after 30 days removed with --apply');
    // cleanup on a genuinely absent GoldSettle namespace: ALLOW, not an error, not fabricated load
    const absentEnv = makeEnv();
    writeTracker(absentEnv, [v10Done(), task('A', { resources: ['prep-a'], ownedFiles: ['scripts/a.mjs'] })]);
    const absentCleanup = runJson(['cleanup-released', ...baseArgs(absentEnv)]);
    assert.equal(absentCleanup.status, 0);
    assert.equal(absentCleanup.json.decision, 'ALLOW');
    assert.equal(absentCleanup.json.goldNamespaceAbsent, true);
    assert.equal(fs.existsSync(absentEnv.hostRoot), false, 'absent cleanup does not create the host root');
  });

  // ---------- E2E-V11-10: refusal leaves no lease and rollback clean ----------
  await step('E2E-V11-10 refusal leaves no lease/registry/telemetry/lock and rollback is clean', () => {
    const env = makeEnv();
    writeProfile(env, 'db-free-engineering');
    writeProfile(env, 'e2e', { cpuPct: 100 });
    writeTracker(env, [
      v10Done(),
      task('OK', { resources: ['prep-ok'], ownedFiles: ['scripts/ok.mjs'] }),
      task('OVER', { resources: ['prep-over'], ownedFiles: ['scripts/over.mjs'], demandClass: 'e2e' }),
      task('MULTI', { resources: ['prep-m1', 'prep-m2'], ownedFiles: ['scripts/multi.mjs'] }),
      task('HOLDER', { resources: ['prep-m2'], ownedFiles: ['scripts/holder.mjs'] }),
      task('TWO', { resources: ['prep-t1', 'prep-t2'], ownedFiles: ['scripts/two.mjs'] }),
    ]);
    writeProbe(env);
    // over-75 refuse on a clean env: no leases dir, no reservation, no telemetry, no lock
    const over = acquire(env, 'OVER', 'l1', 'plan/rev4.11/OVER', spawnSleeper());
    assertRefuse(over, /host CPU projection .* exceeds 75%/, 'E2E-V11-10 over-75 refuse');
    assert.equal(fs.existsSync(env.locks), false);
    assert.deepEqual(ownReservationFiles(env), []);
    assert.equal(fs.existsSync(path.join(env.hostRoot, 'telemetry', 'goldsettle')), false);
    assertNoLock(env, 'E2E-V11-10 over-75');

    // multi-resource task with one resource held: refused before any write (no partial prep-m1.json)
    assertAllow(acquire(env, 'HOLDER', 'lh', 'plan/rev4.11/HOLDER', spawnSleeper()), 'E2E-V11-10 acquire HOLDER');
    const before = leaseFiles(env);
    assert.deepEqual(before, ['prep-m2.json']);
    const multi = acquire(env, 'MULTI', 'lm', 'plan/rev4.11/MULTI', spawnSleeper());
    assertRefuse(multi, /exclusive resource conflict: prep-m2 is leased by task HOLDER/, 'E2E-V11-10 multi-resource refuse');
    assert.deepEqual(leaseFiles(env), ['prep-m2.json'], 'no partial lease created for refused multi-resource task');
    assert.equal(ownReservationFiles(env).length, 1, 'no reservation created for refused multi-resource task');

    // corrupt lease file in registry blocks acquire and writes nothing
    const corruptLease = path.join(env.locks, 'broken.json');
    fs.writeFileSync(corruptLease, '{broken');
    const two = acquire(env, 'TWO', 'lt', 'plan/rev4.11/TWO', spawnSleeper());
    assertRefuse(two, /corrupt lease file broken\.json/, 'E2E-V11-10 corrupt lease refuse');
    assert.equal(fs.existsSync(path.join(env.locks, 'prep-t1.json')), false, 'no partial lease on corrupt registry');
    assert.equal(fs.existsSync(path.join(env.locks, 'prep-t2.json')), false, 'no partial lease on corrupt registry');
    assert.equal(ownReservationFiles(env).length, 1);
    fs.rmSync(corruptLease);

    // successful acquire then release leaves no lock; reservation retained as released
    const okPid = spawnSleeper();
    const ok = acquire(env, 'OK', 'lo', 'plan/rev4.11/OK', okPid);
    assertAllow(ok, 'E2E-V11-10 acquire OK');
    assertNoLock(env, 'E2E-V11-10 after allow');
    const rel = runJson(['release', '--task', 'OK', '--lane', 'lo', ...baseArgs(env)]);
    assert.equal(rel.status, 0);
    assert.deepEqual(leaseFiles(env), ['prep-m2.json']);
    const afterRel = ownReservationFiles(env).map((f) => readJson(path.join(env.hostRoot, 'registry', 'goldsettle', f)));
    assert.equal(afterRel.length, 2, 'HOLDER reserved + OK released retained');
    assert.ok(afterRel.some((r) => r.card === 'HOLDER' && r.state === 'reserved'));
    assert.ok(afterRel.some((r) => r.card === 'OK' && r.state === 'released' && r.releasedUtc === NOW));
    assert.equal(fs.existsSync(path.join(env.hostRoot, 'admission.lock')), false);
  });

  // ---------- live probe on this host (real bounded sampling, no probe file) ----------
  await step('live host probe (no --probe-file): fresh bounded measurement and validated output', () => {
    const env = makeEnv();
    writeProfile(env, 'db-free-engineering', { cpuPct: 0, ramPct: 0, diskWriteMB: 0 });
    writeTracker(env, [v10Done(), task('LIVE', { resources: ['prep-live'], ownedFiles: ['scripts/live.mjs'] })]);
    // Live probe must be evaluated against the real clock (no --now override, no --probe-file).
    const args = ['--task', 'LIVE', ...baseArgs(env).filter((a, i, all) => a !== '--now' && all[i - 1] !== '--now')];
    const res = runJson(args);
    assert.ok(res.status === 0 || res.status === 2, `live probe exit code ${res.status}: ${res.stderr.slice(0, 300)}`);
    assert.ok(res.json, `live probe produced no JSON: ${res.stdout.slice(0, 300)}`);
    assert.equal(res.json.adaptiveHostAdmission, true);
    const ha = res.json.hostAdmission;
    assert.equal(ha.probe.source, 'live');
    assert.ok(Number.isInteger(ha.probe.cpu.cores) && ha.probe.cpu.cores >= 1);
    assert.ok(ha.probe.cpu.busyPct >= 0 && ha.probe.cpu.busyPct <= 100);
    assert.ok(ha.probe.memory.totalBytes > 0 && ha.probe.memory.usedBytes >= 0 && ha.probe.memory.usedBytes <= ha.probe.memory.totalBytes);
    assert.ok(ha.projection && ha.projection.cpu && ha.projection.ram);
    assert.ok(ha.projection.volumes.length >= 1);
    for (const v of ha.projection.volumes) assert.ok(typeof v.volume === 'string' && v.volume.length > 0);
    if (res.status === 0) {
      assert.equal(res.json.decision, 'ALLOW');
      assert.deepEqual(res.json.blockers, []);
    } else {
      assert.equal(res.json.decision, 'REFUSE');
      assert.ok(Array.isArray(res.json.blockers) && res.json.blockers.length > 0, 'live-probe refusal must name blockers');
    }
    assertNoLock(env, 'live probe');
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
    console.log(`47-adaptive-host-admission: ${passed}/${results.length} passed, ${failedCount} failed`);
    if (failed) process.exitCode = 1;
  });