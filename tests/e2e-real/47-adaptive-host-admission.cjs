'use strict';
// V11 — adaptive host-resource admission (revision 4.10, OWNER-DECISIONS §AC) — real CLI E2E.
//
// Standalone CLI proof (no unit suite, no panel, no browser, no PostgreSQL, no network):
//   node tests/e2e-real/47-adaptive-host-admission.cjs
//
// Drives the real scripts/concurrency-check.mjs CLI against isolated temporary fixture
// directories (tracker, lease registry, shared host-admission contract root, probe snapshot)
// with synthetic non-production data only. Nothing outside the temporary directories is
// written; the real %TEMP%/gs-lane-locks, the real D:/PMCopilot-Parallel/host-admission root
// and all GoldSettle data/databases are never touched.
//
// Scenarios (tracker e2eScenarios):
// E2E-V11-1  75% headroom allow with disjoint task (exact 75% boundary allowed)
// E2E-V11-2  75% exceed refuse (CPU and RAM projection)
// E2E-V11-3  no double-count of measured active load / pending unreflected reservation counted once
// E2E-V11-4  storage occupancy is not workload load vs actual free write capacity (no fixed floor)
// E2E-V11-5  unknown probe / demand / provenance / ambiguous demand fails closed (incl. profile fallback)
// E2E-V11-6  dependency/file/resource/PG/fixture-L3real/GPU/financial/tracker conflicts refuse
// E2E-V11-7  duplicate lane/PID/task/branch and port/DB refuse
// E2E-V11-8  cross-project reservation / DTO corruption / atomic admission.lock race serialization
// E2E-V11-9  legacy lease compatibility, pending-activation legacy mode, own-only heartbeat/release/recovery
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
const NOW = '2026-12-31T12:00:00.000Z';
const EXPIRES = '2026-12-31T13:00:00.000Z';
const GIB = 1024 ** 3;
const MIB = 1024 ** 2;
const ALIVE_PID = process.pid;
const DEAD_PID = 2147483647;
const DTO = 'pmcopilot-host-admission/1.0';
const PROBE_SCHEMA = 'goldsettle-host-probe-v1';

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

function demand(overrides = {}) {
  return {
    cpuCores: 0.5,
    ramBytes: 512 * MIB,
    gpu: false,
    diskIo: false,
    writeBytes: 64 * MIB,
    source: 'measured-run-history: synthetic E2E fixture demand',
    samples: 5,
    ...overrides,
  };
}

const ADAPTIVE_POLICY = { status: 'active', revision: '4.10', thresholdPct: 75 };

function writeTracker(env, tasks, extra = {}) {
  const tracker = {
    revision: '4.10',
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
      [WORKTREE_VOL]: { freeBytes: 100 * GIB, totalBytes: 800 * GIB },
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
  assert.equal(res.status, 2, `${label}: expected exit 2, got ${res.status}; stdout=${res.stdout.slice(0, 500)} stderr=${res.stderr.slice(0, 400)}`);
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

function writeRawLease(env, resource, overrides = {}) {
  fs.mkdirSync(env.locks, { recursive: true });
  const lease = {
    schema: 'goldsettle-lane-lease-v1',
    resource,
    task: 'HOLD',
    lane: 'l1',
    branch: 'plan/rev4.10/HOLD',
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

function makeReservation(overrides = {}) {
  const sessionId = overrides.sessionId || 'sess-1';
  const project = overrides.project || 'otherproj';
  return {
    schema: DTO,
    kind: 'reservation',
    project,
    sessionId,
    task: 'P-1',
    lane: 'x',
    branch: 'foreign-branch',
    pid: ALIVE_PID,
    worktree: 'D:/OtherProject/wt/P-1',
    createdAt: NOW,
    heartbeatAt: NOW,
    expiresAt: EXPIRES,
    ttlSeconds: 3600,
    demand: {
      cpuCores: 0.25,
      ramBytes: 64 * MIB,
      gpu: false,
      diskIo: false,
      writeBytes: 8 * MIB,
      source: 'foreign-measured-run-history: synthetic',
      samples: 2,
    },
    pending: { cpuCores: 0, ramBytes: 0, gpuUtilPct: 0, vramBytes: 0, diskIoPct: 0, writeBytes: 0 },
    ports: [],
    testDb: null,
    resources: [],
    exclusive: [],
    paths: [],
    ...overrides,
    project,
    sessionId,
  };
}

function writeReservation(env, project, sessionId, overrides = {}) {
  const dir = path.join(env.hostRoot, 'registry', project);
  fs.mkdirSync(dir, { recursive: true });
  const reservation = makeReservation({ ...overrides, project, sessionId });
  const filePath = path.join(dir, `${sessionId}.json`);
  fs.writeFileSync(filePath, JSON.stringify(reservation, null, 2));
  return { filePath, reservation };
}

function writeLock(env, overrides = {}) {
  fs.mkdirSync(env.hostRoot, { recursive: true });
  const lock = {
    schema: DTO,
    kind: 'admission-lock',
    project: 'otherproj',
    sessionId: 'otherproj:x:foreign',
    task: 'P-1',
    lane: 'x',
    branch: 'foreign-branch',
    pid: ALIVE_PID,
    token: 'foreign-token',
    acquiredAt: NOW,
    heartbeatAt: NOW,
    expiresAt: '2026-12-31T12:05:00.000Z',
    ttlSeconds: 300,
    ...overrides,
  };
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

async function main() {
  // ---------- E2E-V11-1: 75% headroom allow with disjoint task; exact 75% boundary allowed ----------
  await step('E2E-V11-1 75% headroom allow + exact 75% boundary allowed', () => {
    const env = makeEnv();
    writeTracker(env, [v10Done(), task('A', { resources: ['prep-a'], ownedFiles: ['scripts/a.mjs'], demand: demand({ cpuCores: 2, ramBytes: 512 * MIB }) })]);
    // measured CPU 50% (8 cores) + new 2 cores (25%) = 75.0% exact; measured RAM 23.5 GiB + 0.5 GiB = 24 GiB = 75% of 32 GiB exact
    writeProbe(env, { cpu: { cores: 8, busyPct: 50 }, memory: { totalBytes: 32 * GIB, usedBytes: 24 * GIB - 512 * MIB } });
    const pre = check(env, 'A');
    assertAllow(pre, 'E2E-V11-1 preflight');
    assert.equal(pre.json.adaptiveHostAdmission, true);
    assert.equal(pre.json.hostAdmission.active, true);
    assert.equal(pre.json.hostAdmission.thresholdPct, 75);
    assert.equal(pre.json.hostAdmission.probe.source, 'file');
    assert.equal(pre.json.hostAdmission.projection.cpu.projectedPct, 75);
    assert.equal(pre.json.hostAdmission.projection.cpu.ok, true);
    assert.equal(pre.json.hostAdmission.projection.ram.projectedPct, 75);
    assert.equal(pre.json.hostAdmission.projection.ram.ok, true);
    assertNoLock(env, 'E2E-V11-1 preflight');

    const pid = spawnSleeper();
    const got = acquire(env, 'A', 'l1', 'plan/rev4.10/A', pid);
    assertAllow(got, 'E2E-V11-1 acquire');
    assert.deepEqual(leaseFiles(env), ['prep-a.json']);
    assert.equal(ownReservationFiles(env).length, 1);
    const lease = readJson(path.join(env.locks, 'prep-a.json'));
    assert.equal(lease.task, 'A');
    assert.equal(lease.lane, 'l1');
    assert.equal(lease.demand.cpuCores, 2);
    assert.equal(lease.demand.ramBytes, 512 * MIB);
    assert.equal(lease.demand.samples, 5);
    assert.match(lease.demand.source, /measured-run-history/);
    assert.ok(Array.isArray(lease.demand.ports));
    assert.equal(lease.pending.cpuCores, 0);
    assert.equal(lease.worktree, 'D:/Project/goldsettel-wt/A');
    const resFile = ownReservationFiles(env)[0];
    const reservation = readJson(path.join(env.hostRoot, 'registry', 'goldsettle', resFile));
    assert.equal(reservation.schema, DTO);
    assert.equal(reservation.kind, 'reservation');
    assert.equal(reservation.project, 'goldsettle');
    assert.equal(reservation.task, 'A');
    assert.equal(reservation.sessionId, got.json.sessionId);
    assert.equal(reservation.demand.cpuCores, 2);
    assert.ok(reservation.resources.includes('prep-a'));
    assert.ok(reservation.paths.includes('scripts/a.mjs'));
    const telemetry = fs.readFileSync(path.join(env.hostRoot, 'telemetry', 'goldsettle', 'sessions.jsonl'), 'utf8').trim().split('\n');
    const sample = JSON.parse(telemetry[telemetry.length - 1]);
    assert.equal(sample.schema, DTO);
    assert.equal(sample.kind, 'admission-sample');
    assert.equal(sample.decision, 'ALLOW');
    assertNoLock(env, 'E2E-V11-1 acquire');

    // own lease + own reservation are not conflicts for the same task/lane/branch (idempotent refresh)
    const ownCheck = check(env, 'A', ['--lane', 'l1', '--branch', 'plan/rev4.10/A']);
    assertAllow(ownCheck, 'E2E-V11-1 own lease check');
    assert.match(ownCheck.json.warnings.join('\n'), /own lease active/);
  });

  // ---------- E2E-V11-2: 75% exceed refuse ----------
  await step('E2E-V11-2 projection above 75% refuses (CPU and RAM)', () => {
    const env = makeEnv();
    writeTracker(env, [v10Done(), task('A', { resources: ['prep-a'], ownedFiles: ['scripts/a.mjs'], demand: demand({ cpuCores: 2, ramBytes: 512 * MIB }) })]);
    // CPU: 50.01% + 25% = 75.01% > 75%
    writeProbe(env, { cpu: { cores: 8, busyPct: 50.01 }, memory: { totalBytes: 32 * GIB, usedBytes: 12 * GIB } });
    const cpuRefuse = check(env, 'A');
    assertRefuse(cpuRefuse, /host CPU projection 75\.01% exceeds 75% of 8 cores/, 'E2E-V11-2 CPU exceed');
    const pid = spawnSleeper();
    const cpuAcquire = acquire(env, 'A', 'l1', 'plan/rev4.10/A', pid);
    assertRefuse(cpuAcquire, /host CPU projection/, 'E2E-V11-2 CPU acquire refuse');
    assert.equal(fs.existsSync(env.locks), false, 'refused acquire created no leases dir/files');
    assert.deepEqual(ownReservationFiles(env), [], 'refused acquire created no reservation');
    assertNoLock(env, 'E2E-V11-2 CPU');

    // RAM: 23.5 GiB + 4 MiB used + 0.5 GiB new = 24 GiB + 4 MiB > 75% of 32 GiB
    writeProbe(env, { cpu: { cores: 8, busyPct: 20 }, memory: { totalBytes: 32 * GIB, usedBytes: 24 * GIB - 512 * MIB + 4 * MIB } });
    const ramRefuse = check(env, 'A');
    assertRefuse(ramRefuse, /host RAM projection .* exceeds 75%/, 'E2E-V11-2 RAM exceed');
    assert.equal(ramRefuse.json.hostAdmission.projection.ram.ok, false);
  });

  // ---------- E2E-V11-3: no double-count + pending unreflected reservation ----------
  await step('E2E-V11-3 active load is not double-counted; pending unreflected reservation counted once', () => {
    const env = makeEnv();
    writeTracker(env, [
      v10Done(),
      task('H', { resources: ['prep-h'], ownedFiles: ['scripts/h.mjs'], demand: demand({ cpuCores: 20, ramBytes: 1 * GIB, writeBytes: 10 * MIB, pending: { cpuCores: 10 } }) }),
      task('N', { resources: ['prep-n'], ownedFiles: ['scripts/n.mjs'], demand: demand({ cpuCores: 2, ramBytes: 512 * MIB }) }),
      task('F', { resources: ['prep-f'], ownedFiles: ['scripts/f.mjs'], demand: demand({ cpuCores: 2, ramBytes: 512 * MIB }) }),
    ]);
    // H admission: measured 5% + new 20 cores = 62.5% of 32 cores -> 67.5% <= 75%
    writeProbe(env, { cpu: { cores: 32, busyPct: 5 } });
    const hPid = spawnSleeper();
    const hGot = acquire(env, 'H', 'l1', 'plan/rev4.10/H', hPid);
    assertAllow(hGot, 'E2E-V11-3 acquire H');
    const hLease = readJson(path.join(env.locks, 'prep-h.json'));
    assert.equal(hLease.demand.cpuCores, 20);
    assert.equal(hLease.pending.cpuCores, 10);
    const hResFile = ownReservationFiles(env).find((f) => f.endsWith('.json'));
    const hRes = readJson(path.join(env.hostRoot, 'registry', 'goldsettle', hResFile));
    assert.equal(hRes.pending.cpuCores, 10);
    assert.equal(hRes.task, 'H');

    // measured 20% (H running, already in the measurement). Full H demand (62.5%) must NOT be added:
    // 20% + pending 10 cores (31.25%) + new 2 cores (6.25%) = 57.5% <= 75% -> ALLOW.
    // pending is counted once although both the lease and the reservation record it.
    writeProbe(env, { cpu: { cores: 32, busyPct: 20 } });
    const nCheck = check(env, 'N');
    assertAllow(nCheck, 'E2E-V11-3 no double count');
    const proj = nCheck.json.hostAdmission.projection;
    assert.equal(proj.cpu.pendingUnreflectedCores, 10, 'pending counted once (lease+reservation deduped)');
    assert.equal(proj.cpu.newIncrementalCores, 2);
    assert.equal(proj.cpu.projectedPct, 57.5);
    assert.equal(proj.cpu.measuredBusyPct, 20);
    assert.equal(nCheck.json.hostAdmission.pendingUnreflected.cpuCores, 10);

    // measured 40% + pending 31.25% + new 6.25% = 77.5% > 75% -> REFUSE naming the pending reservation
    writeProbe(env, { cpu: { cores: 32, busyPct: 40 } });
    const nRefuse = check(env, 'N');
    assertRefuse(nRefuse, /host CPU projection 77\.5% exceeds 75% of 32 cores .*pending 10 cores \+ new 2 cores/, 'E2E-V11-3 pending exceed');
    const fPid = spawnSleeper();
    const nAcquire = acquire(env, 'N', 'l2', 'plan/rev4.10/N', fPid);
    assertRefuse(nAcquire, /host CPU projection 77\.5%/, 'E2E-V11-3 acquire refuse');
    assert.deepEqual(leaseFiles(env), ['prep-h.json'], 'refused acquire added no lease');
    assert.equal(ownReservationFiles(env).length, 1, 'refused acquire added no reservation');
    assertNoLock(env, 'E2E-V11-3');
  });

  // ---------- E2E-V11-4: storage occupancy vs free write capacity (no fixed floor) ----------
  await step('E2E-V11-4 storage occupancy is not workload load; free bytes vs projected writes only', () => {
    const env = makeEnv();
    writeTracker(env, [
      v10Done(),
      task('W1', { resources: ['prep-w1'], ownedFiles: ['scripts/w1.mjs'], demand: demand({ writeBytes: 1 * GIB, volume: env.repo }) }),
      task('W2', { resources: ['prep-w2'], ownedFiles: ['scripts/w2.mjs'], demand: demand({ writeBytes: 256 * MIB, volume: env.repo }) }),
      task('W3', { resources: ['prep-w3'], ownedFiles: ['scripts/w3.mjs'], demand: demand({ writeBytes: 2 * GIB, volume: env.repo }) }),
    ]);
    // High occupancy (90% used, only 100 GiB free of 1000 GiB) with 1 GiB projected writes -> ALLOW
    writeProbe(env, { volumes: { [TEMP_VOL]: { freeBytes: 100 * GIB, totalBytes: 1000 * GIB } } });
    const highOccupancy = check(env, 'W1');
    assertAllow(highOccupancy, 'E2E-V11-4 high occupancy but ample free bytes');
    const vol = highOccupancy.json.hostAdmission.projection.volumes.find((v) => v.volume === TEMP_VOL);
    assert.equal(vol.occupancyPct, 90);
    assert.equal(vol.ok, true);
    assert.equal(vol.projectedWritesBytes, 1 * GIB);

    // No fixed floor: free bytes (256 MiB) < 1 GiB is still ALLOWED when projected writes (256 MiB) fit exactly
    writeProbe(env, { volumes: { [TEMP_VOL]: { freeBytes: 256 * MIB, totalBytes: 1000 * GIB } } });
    const smallFree = check(env, 'W2');
    assertAllow(smallFree, 'E2E-V11-4 small free space but projected writes fit (no arbitrary floor)');
    assert.equal(smallFree.json.hostAdmission.projection.volumes.find((v) => v.volume === TEMP_VOL).freeBytes, 256 * MIB);

    // Projected writes (2 GiB) exceed actual free bytes (512 MiB) -> REFUSE
    writeProbe(env, { volumes: { [TEMP_VOL]: { freeBytes: 512 * MIB, totalBytes: 1000 * GIB } } });
    const exceed = check(env, 'W3');
    assertRefuse(exceed, /projected writes 2147483648 bytes exceed actual free bytes 536870912 bytes on volume/, 'E2E-V11-4 writes exceed free bytes');
    assert.equal(exceed.json.hostAdmission.projection.volumes.find((v) => v.volume === TEMP_VOL).ok, false);
  });

  // ---------- E2E-V11-5: unknown probe/demand fail closed ----------
  await step('E2E-V11-5 unknown probe/demand/provenance/ambiguous demand fail closed; profile fallback works', () => {
    const env = makeEnv();
    const write = (tasks, extra) => writeTracker(env, [v10Done(), ...tasks], extra);

    // missing probe file
    write([task('A', { resources: ['prep-a'], ownedFiles: ['scripts/a.mjs'], demand: demand() })]);
    const missingProbe = check(env, 'A', ['--probe-file', path.join(env.dir, 'does-not-exist-probe.json')]);
    assertRefuse(missingProbe, /unknown host probe: probe file unreadable/, 'E2E-V11-5 missing probe');

    // stale probe (60 s old)
    writeProbe(env, { sampledAt: '2026-12-31T11:59:00.000Z' });
    assertRefuse(check(env, 'A'), /unknown host probe: probe is stale/, 'E2E-V11-5 stale probe');

    // invalid probe value
    writeProbe(env, { cpu: { cores: 8, busyPct: 150 } });
    assertRefuse(check(env, 'A'), /unknown host probe: probe cpu \{cores,busyPct\} missing or invalid/, 'E2E-V11-5 invalid probe');

    // GPU task with no GPU probe -> fail closed
    writeProbe(env);
    write([task('G', { resources: ['gpu-model'], ownedFiles: ['scripts/g.mjs'], demand: demand({ gpu: true, gpuUtilPct: 10, vramBytes: 1 * GIB }) })]);
    const gpuProbe = makeProbe();
    gpuProbe.gpu = null;
    fs.writeFileSync(env.probePath, JSON.stringify(gpuProbe));
    assertRefuse(check(env, 'G'), /unknown host probe: GPU utilization\/VRAM required .* unavailable/, 'E2E-V11-5 missing GPU probe');

    // unknown demand: no task.demand and no class profile
    write([task('U', { resources: ['prep-u'], ownedFiles: ['scripts/u.mjs'] })]);
    assertRefuse(check(env, 'U'), /unknown demand for task U: no task\.demand and no profile profiles\/goldsettle\/PARALLEL-SAFE\.json/, 'E2E-V11-5 unknown demand');

    // demand without measured-run-history provenance
    write([task('V', { resources: ['prep-v'], ownedFiles: ['scripts/v.mjs'], demand: demand({ source: '' }) })]);
    assertRefuse(check(env, 'V'), /unknown demand for task V: .*source missing: demand must be grounded in measured run history/, 'E2E-V11-5 missing provenance');
    write([task('V', { resources: ['prep-v'], ownedFiles: ['scripts/v.mjs'], demand: demand({ samples: 0 }) })]);
    assertRefuse(check(env, 'V'), /unknown demand for task V: .*samples must be a positive integer/, 'E2E-V11-5 invalid samples');

    // ambiguous/unknown demand field
    write([task('W', { resources: ['prep-w'], ownedFiles: ['scripts/w.mjs'], demand: { ...demand(), cpu: 3 } })]);
    assertRefuse(check(env, 'W'), /unknown demand for task W: task W demand has unknown field cpu \(ambiguous demand\)/, 'E2E-V11-5 ambiguous demand');
    // gpu true without explicit GPU demand
    write([task('W2', { resources: ['prep-w2'], ownedFiles: ['scripts/w2.mjs'], demand: { ...demand(), gpu: true } })]);
    assertRefuse(check(env, 'W2'), /gpuUtilPct must be an explicit number 0\.\.100 when gpu is true/, 'E2E-V11-5 ambiguous GPU demand');

    // valid class profile fallback profiles/goldsettle/<class>.json
    writeProbe(env);
    write([task('PB', { resources: ['prep-pb'], ownedFiles: ['scripts/pb.mjs'], parallelClass: 'backend', demandClass: 'backend' })]);
    const profileDir = path.join(env.hostRoot, 'profiles', 'goldsettle');
    fs.mkdirSync(profileDir, { recursive: true });
    fs.writeFileSync(
      path.join(profileDir, 'backend.json'),
      JSON.stringify({ schema: DTO, kind: 'profile', project: 'goldsettle', class: 'backend', demand: demand({ cpuCores: 1, ramBytes: 256 * MIB }) }, null, 2)
    );
    const profileAllow = check(env, 'PB');
    assertAllow(profileAllow, 'E2E-V11-5 profile demand fallback');
    assert.equal(profileAllow.json.hostAdmission.demand.demandSource, 'profile:backend');

    // corrupt profile -> fail closed
    fs.writeFileSync(path.join(profileDir, 'backend.json'), JSON.stringify({ schema: DTO, kind: 'profile', project: 'goldsettle', class: 'backend' }, null, 2));
    assertRefuse(check(env, 'PB'), /demand profile .*unsupported\/corrupt \(profile demand missing \(unknown demand\)\)/, 'E2E-V11-5 corrupt profile');
    fs.rmSync(path.join(profileDir, 'backend.json'));
  });

  // ---------- E2E-V11-6: dependency/file/resource/PG/fixture-L3real/GPU/financial/tracker conflicts ----------
  await step('E2E-V11-6 dependency/file/resource/PG/fixture-GPU-financial-tracker conflicts refuse', () => {
    const env = makeEnv();
    writeTracker(env, [
      v10Done(),
      task('DEPDONE', { status: 'ready' }),
      task('DEP', { resources: ['prep-dep'], ownedFiles: ['scripts/dep.mjs'], dependsOn: ['DEPDONE'], demand: demand() }),
      task('H', { resources: ['prep-h'], ownedFiles: ['server/Shared.cs'], demand: demand({ testDb: 'goldsettle_stage_task_h_l1' }) }),
      task('OVERLAP', { resources: ['prep-ov'], ownedFiles: ['server/**'], demand: demand() }),
      task('F1', { resources: ['fixture'], ownedFiles: ['tests/e2e-real/lib/fixture-x.cjs'], demand: demand() }),
      task('F2', { resources: ['fixture'], ownedFiles: ['tests/e2e-real/lib/fixture-y.cjs'], demand: demand() }),
      task('LOCKER', { resources: ['e2e-real-run'], ownedFiles: ['scripts/locker.mjs'], demand: demand() }),
      task('FIX', { resources: ['fixture'], ownedFiles: ['tests/e2e-real/lib/fixture-z.cjs'], demand: demand() }),
      task('DB1', { resources: ['prep-db1'], ownedFiles: ['scripts/db1.mjs'], demand: demand({ testDb: 'goldsettle_stage_task_h_l1' }) }),
      task('DB2', { resources: ['prep-db2'], ownedFiles: ['scripts/db2.mjs'], demand: demand({ testDb: 'goldsettle_stage_task_h_l1' }) }),
      task('PROTECTEDDB', { resources: ['prep-pdb'], ownedFiles: ['scripts/pdb.mjs'], demand: demand({ testDb: 'goldsettle_stage_local' }) }),
      task('NONDISPOSABLE', { resources: ['prep-ndb'], ownedFiles: ['scripts/ndb.mjs'], demand: demand({ testDb: 'goldsettle_stage_local_other' }) }),
      task('G1', { resources: ['prep-g1'], ownedFiles: ['scripts/g1.mjs'], demand: demand({ gpu: true, ollama: true, gpuUtilPct: 10, vramBytes: 1 * GIB }) }),
      task('G2', { resources: ['prep-g2'], ownedFiles: ['scripts/g2.mjs'], demand: demand({ gpu: true, gpuUtilPct: 10, vramBytes: 1 * GIB }) }),
      task('FIN', { resources: ['prep-fin'], ownedFiles: ['scripts/fin.mjs'], demand: demand({ realProvider: true }) }),
      task('FIN2', { resources: ['real-provider'], ownedFiles: ['scripts/fin2.mjs'], demand: demand() }),
      task('STEWARD', { resources: ['tracker'], ownedFiles: ['docs/review/2026-12-23-task-tracker.json'], demand: demand() }),
      task('EDITOR', { resources: [], ownedFiles: ['docs/review/2026-12-23-task-tracker.json, handoffs/EDITOR.md'], demand: demand() }),
      task('S1', { resources: ['core-schema'], ownedFiles: ['server/Allocations.cs'], demand: demand() }),
      task('S2', { resources: ['core-schema'], ownedFiles: ['scripts/s2.mjs'], demand: demand() }),
    ]);
    writeProbe(env);
    const p = [spawnSleeper(), spawnSleeper(), spawnSleeper(), spawnSleeper(), spawnSleeper()];

    // dependency not done
    assertRefuse(check(env, 'DEP'), /dependency DEPDONE is not done \(status ready\)/, 'E2E-V11-6 dependency');

    // active H lease -> file overlap, then port/DB/GPU/financial/tracker/resource conflicts against it
    assertAllow(acquire(env, 'H', 'l1', 'plan/rev4.10/H', p[0]), 'E2E-V11-6 acquire H');
    assertRefuse(check(env, 'OVERLAP'), /file ownership overlap with active task H .*server\/shared\.cs/, 'E2E-V11-6 file overlap');
    assertRefuse(check(env, 'DB2'), /test database collision: goldsettle_stage_task_h_l1 is already reserved by/, 'E2E-V11-6 test DB collision');
    assertRefuse(check(env, 'PROTECTEDDB'), /protected application database goldsettle_stage_local/, 'E2E-V11-6 protected DB');
    assertRefuse(check(env, 'NONDISPOSABLE'), /non-disposable test database goldsettle_stage_local_other/, 'E2E-V11-6 non-disposable DB name');
    assertRefuse(check(env, 'FIN'), /prohibited realProvider scope/, 'E2E-V11-6 financial scope demand');
    assertRefuse(check(env, 'FIN2'), /declares prohibited resource real-provider/, 'E2E-V11-6 financial scope resource');

    // fixture lock implies steward-serialized e2e-real-run lock in adaptive mode
    const f1Lease = acquire(env, 'F1', 'l2', 'plan/rev4.10/F1', p[1]);
    assertAllow(f1Lease, 'E2E-V11-6 acquire F1 fixture');
    assert.ok(f1Lease.json.requiredLocks.includes('e2e-real-run'), `requiredLocks must include e2e-real-run: ${JSON.stringify(f1Lease.json.requiredLocks)}`);
    assert.deepEqual(leaseFiles(env), ['e2e-real-run.json', 'fixture.json', 'prep-h.json']);
    assertRefuse(check(env, 'F2'), /exclusive resource conflict: fixture is leased by task F1/, 'E2E-V11-6 fixture conflict');
    const locker = acquire(env, 'LOCKER', 'l3', 'plan/rev4.10/LOCKER', p[2]);
    // e2e-real-run is already leased by F1 (fixture implies it) -> LOCKER must be refused
    assertRefuse(locker, /exclusive resource conflict: e2e-real-run is leased by task F1/, 'E2E-V11-6 L3-real round serialization');
    assertRefuse(check(env, 'FIX'), /exclusive resource conflict: (fixture|e2e-real-run) is leased by task F1/, 'E2E-V11-6 fixture/L3-real not steward-serialized');

    // GPU/Ollama contention (no shared gpu-model resource between G1 and G2)
    assertAllow(acquire(env, 'G1', 'l4', 'plan/rev4.10/G1', p[3]), 'E2E-V11-6 acquire G1 GPU');
    assertRefuse(check(env, 'G2'), /GPU\/Ollama contention: .* requires GPU\/Ollama inference/, 'E2E-V11-6 GPU/Ollama contention');

    // tracker single-writer conflict and schema migration in flight
    const steward = acquire(env, 'STEWARD', 'steward', 'plan/rev4.10/STEWARD', p[4]);
    assertAllow(steward, 'E2E-V11-6 acquire STEWARD tracker');
    assertRefuse(check(env, 'EDITOR'), /exclusive resource conflict: tracker is leased by task STEWARD/, 'E2E-V11-6 tracker single writer');

    const s1 = acquire(env, 'S1', 'l5', 'plan/rev4.10/S1', spawnSleeper());
    assertAllow(s1, 'E2E-V11-6 acquire S1 core-schema');
    assertRefuse(check(env, 'S2'), /exclusive resource conflict: core-schema is leased by task S1[\s\S]*schema migration in flight: core-schema lease held by task S1/, 'E2E-V11-6 schema migration in flight');
    assertNoLock(env, 'E2E-V11-6');
  });

  // ---------- E2E-V11-7: duplicate lane/PID/task/branch and port/DB refuse ----------
  await step('E2E-V11-7 duplicate lane/PID/task/branch, port and test-DB collision refuse', () => {
    const env = makeEnv();
    writeTracker(env, [
      v10Done(),
      task('A', { resources: ['prep-a'], ownedFiles: ['scripts/a.mjs'], demand: demand({ ports: [5192], testDb: 'goldsettle_stage_task_a_l1' }) }),
      task('B', { resources: ['prep-b'], ownedFiles: ['scripts/b.mjs'], demand: demand({ ports: [5193], testDb: 'goldsettle_stage_task_b_l1' }) }),
      task('C', { resources: ['prep-c'], ownedFiles: ['scripts/c.mjs'], demand: demand({ ports: [5192] }) }),
      task('D', { resources: ['prep-d'], ownedFiles: ['scripts/d.mjs'], demand: demand({ testDb: 'goldsettle_stage_task_a_l1' }) }),
      task('E', { resources: ['prep-e'], ownedFiles: ['scripts/e.mjs'], demand: demand({ ports: [5182] }) }),
    ]);
    writeProbe(env);
    const p1 = spawnSleeper();
    const p2 = spawnSleeper();
    const p3 = spawnSleeper();

    const gotA = acquire(env, 'A', 'l1', 'plan/rev4.10/A', p1);
    assertAllow(gotA, 'E2E-V11-7 acquire A');
    assert.deepEqual(leaseFiles(env), ['prep-a.json']);
    assert.equal(ownReservationFiles(env).length, 1);

    assertRefuse(acquire(env, 'A', 'l2', 'plan/rev4.10/A', p2), /duplicate task A: another lease exists/, 'E2E-V11-7 duplicate task');
    assertRefuse(acquire(env, 'A', 'l1', 'other-branch', p2), /duplicate task A: another lease exists/, 'E2E-V11-7 duplicate task other branch');
    assertRefuse(acquire(env, 'B', 'l1', 'plan/rev4.10/B', p2), /duplicate lane l1: .*already uses lane l1/, 'E2E-V11-7 duplicate lane');
    assertRefuse(acquire(env, 'B', 'l2', 'plan/rev4.10/A', p2), /duplicate branch plan\/rev4\.10\/A: .*already uses branch plan\/rev4\.10\/A/, 'E2E-V11-7 duplicate branch');
    assertRefuse(acquire(env, 'B', 'l2', 'plan/rev4.10/B', p1), /duplicate live PID \d+: .*already uses this PID/, 'E2E-V11-7 duplicate live PID');
    assertRefuse(acquire(env, 'C', 'l3', 'plan/rev4.10/C', p3), /port collision: 5192 already reserved by/, 'E2E-V11-7 port collision');
    assertRefuse(acquire(env, 'D', 'l3', 'plan/rev4.10/D', p3), /test database collision: goldsettle_stage_task_a_l1 is already reserved by/, 'E2E-V11-7 test DB collision');
    assertRefuse(check(env, 'E'), /declares protected shared port 5182 \(main application port\); port collision refused/, 'E2E-V11-7 protected port');

    assert.deepEqual(leaseFiles(env), ['prep-a.json'], 'refusals created no extra leases');
    assert.equal(ownReservationFiles(env).length, 1, 'refusals created no extra reservations');
    assertNoLock(env, 'E2E-V11-7');
  });

  // ---------- E2E-V11-8: cross-project reservation / DTO corruption / atomic lock race ----------
  await step('E2E-V11-8 cross-project reservation, corrupt DTO fail-closed and atomic admission.lock race', async () => {
    // (a) foreign reservation pending pushes projection over 75%
    let env = makeEnv();
    writeTracker(env, [v10Done(), task('A', { resources: ['prep-a'], ownedFiles: ['scripts/a.mjs'], demand: demand() })]);
    writeProbe(env);
    writeReservation(env, 'otherproj', 'sess-1', { pending: { ramBytes: 30 * GIB, cpuCores: 0, gpuUtilPct: 0, vramBytes: 0, diskIoPct: 0, writeBytes: 0 } });
    const foreignPending = check(env, 'A');
    assertRefuse(foreignPending, /host RAM projection .* exceeds 75% .*pending 32212254720 \+ new 536870912/, 'E2E-V11-8 foreign pending projection');
    assert.equal(foreignPending.json.hostAdmission.projection.ram.pendingUnreflectedBytes, 30 * GIB);
    assert.equal(foreignPending.json.hostAdmission.reservations.foreign.length, 1);

    // (b) foreign port / workspace / GPU contention
    env = makeEnv();
    writeTracker(env, [
      v10Done(),
      task('A', { resources: ['prep-a'], ownedFiles: ['tests/e2e-real/01-x.cjs'], demand: demand({ ports: [5192] }) }),
      task('G', { resources: ['gpu-model'], ownedFiles: ['scripts/g.mjs'], demand: demand({ gpu: true, gpuUtilPct: 10, vramBytes: 1 * GIB }) }),
    ]);
    writeProbe(env);
    writeReservation(env, 'otherproj', 'sess-1', {
      ports: [5192],
      paths: ['tests/e2e-real/01-x.cjs'],
      demand: { cpuCores: 0.25, ramBytes: 64 * MIB, gpu: true, gpuUtilPct: 5, vramBytes: 1 * GIB, diskIo: false, writeBytes: 8 * MIB, source: 'foreign-measured-run-history: synthetic', samples: 2 },
    });
    const foreignConflict = check(env, 'A');
    assertRefuse(foreignConflict, /port collision: 5192 already reserved by host reservation otherproj\/sess-1\.json/, 'E2E-V11-8 foreign port conflict');
    assert.match(foreignConflict.json.blockers.join('\n'), /workspace path overlap across projects: tests\/e2e-real\/01-x\.cjs/, 'E2E-V11-8 foreign path overlap');
    assertRefuse(check(env, 'G'), /GPU\/Ollama contention: host reservation otherproj\/sess-1\.json .* requires GPU\/Ollama inference/, 'E2E-V11-8 foreign GPU contention');

    // (c) corrupt / unsupported foreign DTO entries fail closed and are never modified
    env = makeEnv();
    writeTracker(env, [v10Done(), task('A', { resources: ['prep-a'], ownedFiles: ['scripts/a.mjs'], demand: demand() })]);
    writeProbe(env);
    const badDir = path.join(env.hostRoot, 'registry', 'otherproj');
    fs.mkdirSync(badDir, { recursive: true });
    const badFile = path.join(badDir, 'bad.json');
    fs.writeFileSync(badFile, '{not valid json');
    const badBefore = fs.readFileSync(badFile, 'utf8');
    assertRefuse(check(env, 'A'), /host reservation otherproj\/bad\.json is corrupt JSON .*fail closed \(foreign entries are never modified\)/, 'E2E-V11-8 corrupt foreign reservation');
    assert.equal(fs.readFileSync(badFile, 'utf8'), badBefore, 'foreign corrupt entry untouched');
    const badPid = acquire(env, 'A', 'l1', 'plan/rev4.10/A', spawnSleeper());
    assertRefuse(badPid, /otherproj\/bad\.json is corrupt JSON/, 'E2E-V11-8 corrupt foreign blocks acquire');
    assert.equal(fs.existsSync(env.locks), false, 'refused acquire created no leases');
    assert.equal(fs.readFileSync(badFile, 'utf8'), badBefore, 'foreign corrupt entry untouched after refused acquire');
    fs.rmSync(badFile);
    writeReservation(env, 'otherproj', 'v9', { schema: 'pmcopilot-host-admission/9.9' });
    assertRefuse(check(env, 'A'), /host reservation otherproj\/v9\.json is unsupported\/corrupt \(schema is "pmcopilot-host-admission\/9\.9"/, 'E2E-V11-8 unsupported DTO');
    fs.rmSync(path.join(badDir, 'v9.json'));
    const profileDir = path.join(env.hostRoot, 'profiles', 'otherproj');
    fs.mkdirSync(profileDir, { recursive: true });
    const badProfile = path.join(profileDir, 'default.json');
    fs.writeFileSync(badProfile, '{bad');
    assertRefuse(check(env, 'A'), /host profile otherproj\/default\.json is corrupt JSON/, 'E2E-V11-8 corrupt foreign profile');
    fs.rmSync(badProfile);
    const telemetryDir = path.join(env.hostRoot, 'telemetry', 'otherproj');
    fs.mkdirSync(telemetryDir, { recursive: true });
    const badTelemetry = path.join(telemetryDir, 'sessions.jsonl');
    fs.writeFileSync(badTelemetry, '{bad}\n');
    assertRefuse(check(env, 'A'), /host telemetry otherproj\/sessions\.jsonl line 1 is corrupt JSON/, 'E2E-V11-8 corrupt foreign telemetry');
    fs.rmSync(badTelemetry);

    // (d) active admission.lock by another project serializes and refuses
    env = makeEnv();
    writeTracker(env, [v10Done(), task('A', { resources: ['prep-a'], ownedFiles: ['scripts/a.mjs'], demand: demand() })]);
    writeProbe(env);
    const lockFile = writeLock(env);
    const lockBefore = fs.readFileSync(lockFile, 'utf8');
    assertRefuse(check(env, 'A'), /host admission lock held by project otherproj task P-1 lane x branch foreign-branch pid .* \(host-wide observation\/admission is serialized; retry after holder finishes\)/, 'E2E-V11-8 active lock check');
    assertRefuse(acquire(env, 'A', 'l1', 'plan/rev4.10/A', spawnSleeper()), /host admission lock held by project otherproj/, 'E2E-V11-8 active lock acquire');
    assert.equal(fs.existsSync(env.locks), false, 'lock-held acquire created no lease dir');
    assert.deepEqual(ownReservationFiles(env), [], 'lock-held acquire created no reservation');
    assert.equal(fs.readFileSync(lockFile, 'utf8'), lockBefore, 'foreign active lock left untouched');

    // (e) stale admission.lock fails closed until explicit audited recover-stale
    writeLock(env, { pid: DEAD_PID });
    assertRefuse(check(env, 'A'), /stale host admission lock at .* \(pid 2147483647 is not alive\); explicit recovery required: recover-stale --resource admission-lock/, 'E2E-V11-8 stale lock');
    const recMissingReason = runJson(['recover-stale', '--resource', 'admission-lock', '--actor', 'integration-steward', ...baseArgs(env)]);
    assert.equal(recMissingReason.status, 2);
    const recovered = runJson(['recover-stale', '--resource', 'admission-lock', '--actor', 'integration-steward', '--reason', 'foreign lane crashed; lock expired', ...baseArgs(env)]);
    assert.equal(recovered.status, 0, `recover admission-lock: ${recovered.stdout}`);
    assert.equal(recovered.json.decision, 'ALLOW');
    assert.equal(recovered.json.recovered.resource, 'admission-lock');
    assert.equal(fs.existsSync(lockFile), false, 'stale lock removed by explicit recovery');
    const audit = fs.readFileSync(path.join(env.hostRoot, 'telemetry', 'goldsettle', 'recoveries.jsonl'), 'utf8').trim().split('\n');
    const auditRecord = JSON.parse(audit[audit.length - 1]);
    assert.equal(auditRecord.schema, DTO);
    assert.equal(auditRecord.kind, 'recovery');
    assert.equal(auditRecord.project, 'goldsettle');
    assert.equal(auditRecord.resource, 'admission-lock');
    assert.equal(auditRecord.actor, 'integration-steward');
    assertAllow(check(env, 'A'), 'E2E-V11-8 allow after explicit lock recovery');

    // (f) atomic race: two concurrent acquires for the same task -> exactly one ALLOW
    env = makeEnv();
    writeTracker(env, [v10Done(), task('A', { resources: ['prep-a'], ownedFiles: ['scripts/a.mjs'], demand: demand() })]);
    writeProbe(env);
    const racePid1 = spawnSleeper();
    const racePid2 = spawnSleeper();
    const base = baseArgs(env);
    const probe = probeArgs(env);
    const args1 = ['acquire', '--task', 'A', '--lane', 'l1', '--branch', 'plan/rev4.10/A', '--pid', String(racePid1), '--ttl-seconds', '3600', ...base, ...probe];
    const args2 = ['acquire', '--task', 'A', '--lane', 'l2', '--branch', 'plan/rev4.10/A', '--pid', String(racePid2), '--ttl-seconds', '3600', ...base, ...probe];
    const [r1, r2] = await Promise.all([runCliAsync(args1), runCliAsync(args2)]);
    const allows = [r1, r2].filter((r) => r.status === 0);
    const refuses = [r1, r2].filter((r) => r.status === 2);
    assert.equal(allows.length, 1, `atomic race must admit exactly one (statuses ${r1.status}, ${r2.status}; ${r1.stdout.slice(0, 300)} | ${r2.stdout.slice(0, 300)})`);
    assert.equal(refuses.length, 1, 'atomic race must refuse the loser');
    const loserText = (refuses[0].json && refuses[0].json.blockers ? refuses[0].json.blockers : []).join('\n');
    assert.match(loserText, /host admission lock held by project goldsettle|duplicate task A/, `loser blocker: ${loserText}`);
    assert.deepEqual(leaseFiles(env), ['prep-a.json'], 'exactly one lease after race');
    assert.equal(ownReservationFiles(env).length, 1, 'exactly one reservation after race');
    assertNoLock(env, 'E2E-V11-8 race');
  });

  // ---------- E2E-V11-9: legacy lease compatibility and own-only release/recovery ----------
  await step('E2E-V11-9 legacy lease compatibility, legacy mode unchanged, own-only heartbeat/release/recovery', () => {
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
      { adaptiveHostAdmissionPolicy: { status: 'approved-pending-activation', revision: '4.10' } }
    );
    fs.mkdirSync(env.locks, { recursive: true });
    for (const [res, t] of [['fixture', 'H1'], ['ui', 'H2'], ['core-schema', 'H3']]) {
      writeRawLease(env, res, { task: t, lane: 'l1', branch: `plan/rev4.10/${t}` });
    }
    const legacy = check(env, 'T4');
    assertRefuse(legacy, /lane limit reached: 3 active task\(s\) \(H1, H2, H3\) >= max 3/, 'E2E-V11-9 legacy pending activation lane limit');
    assert.equal(legacy.json.adaptiveHostAdmission, false);
    assert.equal(fs.existsSync(env.hostRoot), false, 'legacy mode never creates the shared host-admission root');

    // (b) in adaptive mode a legacy lease (no demand) stays valid (not corrupt) but fails closed for projection
    env = makeEnv();
    writeTracker(env, [
      v10Done(),
      task('LEGACY', { resources: ['prep-legacy'], ownedFiles: ['scripts/legacy.mjs'] }),
      task('A', { resources: ['prep-a'], ownedFiles: ['scripts/a.mjs'], demand: demand() }),
      task('B', { resources: ['prep-b'], ownedFiles: ['scripts/b.mjs'], demand: demand() }),
    ]);
    writeProbe(env);
    const legacyFile = writeRawLease(env, 'prep-legacy', { task: 'LEGACY', lane: 'l1', branch: 'plan/rev4.10/LEGACY' });
    const legacyRaw = fs.readFileSync(legacyFile, 'utf8');
    const status = runJson(['status', ...baseArgs(env)]);
    assert.equal(status.status, 0);
    assert.equal(status.json.leases.find((l) => l.resource === 'prep-legacy').status, 'active');
    assert.match(
      blockerTextOf(check(env, 'A')),
      /active legacy lease prep-legacy\.json \(task LEGACY lane l1 branch plan\/rev4\.10\/LEGACY\) has no demand\/pending reservation: unreflected incremental demand is unknown; fail closed/,
      'E2E-V11-9 legacy lease conservative fail-closed'
    );
    // another task's release never removes the legacy lease
    const otherRelease = runJson(['release', '--task', 'A', ...baseArgs(env)]);
    assert.equal(otherRelease.status, 0);
    assert.deepEqual(otherRelease.json.released, []);
    assert.equal(fs.existsSync(legacyFile), true, 'legacy lease never removed by another lane');
    assert.equal(fs.readFileSync(legacyFile, 'utf8'), legacyRaw, 'legacy lease never edited by another lane');
    // own heartbeat/release work on the legacy lease
    const ownBeat = runJson(['heartbeat', '--task', 'LEGACY', '--lane', 'l1', '--ttl-seconds', '120', ...baseArgs(env)]);
    assert.equal(ownBeat.status, 0, `legacy heartbeat: ${ownBeat.stdout}`);
    assert.equal(ownBeat.json.updated.length, 1);
    const ownRelease = runJson(['release', '--task', 'LEGACY', '--lane', 'l1', ...baseArgs(env)]);
    assert.equal(ownRelease.status, 0);
    assert.deepEqual(leaseFiles(env), []);
    assertAllow(check(env, 'A'), 'E2E-V11-9 allow after legacy lease released');

    // (c) own-only heartbeat/release of an adaptive lease + reservation; foreign reservation untouched
    const pidB = spawnSleeper();
    assertAllow(acquire(env, 'B', 'l5', 'plan/rev4.10/B', pidB), 'E2E-V11-9 acquire B');
    const foreign = writeReservation(env, 'otherproj', 'foreign-keep', {});
    const foreignRaw = fs.readFileSync(foreign.filePath, 'utf8');
    const resFilesBefore = ownReservationFiles(env);
    assert.equal(resFilesBefore.length, 1);
    const beatB = runJson(['heartbeat', '--task', 'B', '--lane', 'l5', '--ttl-seconds', '120', ...baseArgs(env)]);
    assert.equal(beatB.status, 0, `heartbeat B: ${beatB.stdout}`);
    assert.equal(beatB.json.updated.length, 1);
    assert.equal(beatB.json.updatedReservations.length, 1);
    const beatLease = readJson(path.join(env.locks, 'prep-b.json'));
    assert.equal(beatLease.demand.cpuCores, 0.5, 'heartbeat preserved additive demand field');
    assert.equal(beatLease.expiresAt, '2026-12-31T12:02:00.000Z');
    const beatRes = readJson(path.join(env.hostRoot, 'registry', 'goldsettle', resFilesBefore[0]));
    assert.equal(beatRes.expiresAt, '2026-12-31T12:02:00.000Z');
    assert.equal(beatRes.demand.cpuCores, 0.5);
    const wrongLaneRelease = runJson(['release', '--task', 'B', '--lane', 'l9', ...baseArgs(env)]);
    assert.equal(wrongLaneRelease.status, 0);
    assert.deepEqual(wrongLaneRelease.json.released, []);
    assert.deepEqual(wrongLaneRelease.json.releasedReservations, []);
    const relB = runJson(['release', '--task', 'B', '--lane', 'l5', ...baseArgs(env)]);
    assert.equal(relB.status, 0);
    assert.deepEqual(relB.json.released.length, 1);
    assert.deepEqual(relB.json.releasedReservations.length, 1);
    assert.deepEqual(leaseFiles(env), []);
    assert.deepEqual(ownReservationFiles(env), []);
    assert.deepEqual(foreignReservationFiles(env, 'otherproj'), ['foreign-keep.json']);
    assert.equal(fs.readFileSync(foreign.filePath, 'utf8'), foreignRaw, 'foreign reservation never modified');
    // foreign task name in release must not touch foreign namespace
    const foreignNamedRelease = runJson(['release', '--task', 'P-1', ...baseArgs(env)]);
    assert.equal(foreignNamedRelease.status, 0);
    assert.deepEqual(foreignNamedRelease.json.releasedReservations, []);
    assert.equal(fs.existsSync(foreign.filePath), true, 'foreign reservation untouched by release');

    // (d) stale own reservation: fail closed, active recovery refused, explicit audited recover-stale clears
    const deadOwn = writeReservation(env, 'goldsettle', 'dead-sess', { task: 'B', lane: 'l6', branch: 'plan/rev4.10/B', pid: DEAD_PID });
    assertRefuse(check(env, 'A'), /stale host reservation goldsettle\/dead-sess\.json \(task B lane l6 pid 2147483647; pid 2147483647 is not alive\); explicit recovery required: recover-stale --resource reservation:dead-sess/, 'E2E-V11-9 stale own reservation');
    const recOwn = runJson(['recover-stale', '--resource', 'reservation:dead-sess', '--actor', 'integration-steward', '--reason', 'lane B crashed', ...baseArgs(env)]);
    assert.equal(recOwn.status, 0, `recover own reservation: ${recOwn.stdout}`);
    assert.equal(fs.existsSync(deadOwn.filePath), false);
    const recAudit = fs.readFileSync(path.join(env.hostRoot, 'telemetry', 'goldsettle', 'recoveries.jsonl'), 'utf8').trim().split('\n').map((l) => JSON.parse(l));
    assert.ok(recAudit.some((r) => r.resource === 'reservation:dead-sess' && r.project === 'goldsettle'));

    // active own reservation cannot be recovered; foreign stale cannot be recovered by GoldSettle
    const pidC = spawnSleeper();
    assertAllow(acquire(env, 'B', 'l7', 'plan/rev4.10/B', pidC), 'E2E-V11-9 re-acquire B for active recover');
    const activeResFile = ownReservationFiles(env)[0];
    const activeRecover = runJson(['recover-stale', '--resource', `reservation:${activeResFile.slice(0, -5)}`, '--actor', 'integration-steward', '--reason', 'not stale', ...baseArgs(env)]);
    assert.equal(activeRecover.status, 2);
    assert.match(activeRecover.json.blockers.join('\n'), /is active .*refusing stale recovery/);
    const foreignStale = writeReservation(env, 'otherproj', 'dead-foreign', { pid: DEAD_PID });
    const foreignRaw2 = fs.readFileSync(foreignStale.filePath, 'utf8');
    assertRefuse(check(env, 'A'), /stale foreign host reservation otherproj\/dead-foreign\.json .* foreign entries are read-only and fail closed/, 'E2E-V11-9 stale foreign reservation');
    const foreignRecover = runJson(['recover-stale', '--resource', 'reservation:dead-foreign', '--actor', 'integration-steward', '--reason', 'foreign', ...baseArgs(env)]);
    assert.equal(foreignRecover.status, 2);
    assert.match(foreignRecover.json.blockers.join('\n'), /no host reservation file at .*registry\\goldsettle\\dead-foreign\.json|no host reservation file at .*registry\/goldsettle\/dead-foreign\.json/);
    assert.equal(fs.existsSync(foreignStale.filePath), true, 'foreign stale reservation untouched');
    assert.equal(fs.readFileSync(foreignStale.filePath, 'utf8'), foreignRaw2, 'foreign stale reservation byte-identical');
    fs.rmSync(foreignStale.filePath);
    runJson(['release', '--task', 'B', '--lane', 'l7', ...baseArgs(env)]);
    assert.deepEqual(leaseFiles(env), []);
    assert.deepEqual(ownReservationFiles(env), []);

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
    assert.equal(fs.existsSync(corruptFile), false);
    assertAllow(check(env, 'A'), 'E2E-V11-9 clean after corrupt recovery');
    assertNoLock(env, 'E2E-V11-9');
  });

  // ---------- E2E-V11-10: refusal leaves no lease and rollback clean ----------
  await step('E2E-V11-10 refusal leaves no lease/registry/telemetry/lock and rollback is clean', () => {
    const env = makeEnv();
    writeTracker(env, [
      v10Done(),
      task('OK', { resources: ['prep-ok'], ownedFiles: ['scripts/ok.mjs'], demand: demand() }),
      task('OVER', { resources: ['prep-over'], ownedFiles: ['scripts/over.mjs'], demand: demand({ cpuCores: 100 }) }),
      task('MULTI', { resources: ['prep-m1', 'prep-m2'], ownedFiles: ['scripts/multi.mjs'], demand: demand() }),
      task('HOLDER', { resources: ['prep-m2'], ownedFiles: ['scripts/holder.mjs'], demand: demand() }),
      task('TWO', { resources: ['prep-t1', 'prep-t2'], ownedFiles: ['scripts/two.mjs'], demand: demand() }),
    ]);
    writeProbe(env);
    // over-75 refuse on a clean env: no leases dir, no reservation, no telemetry, no lock
    const over = acquire(env, 'OVER', 'l1', 'plan/rev4.10/OVER', spawnSleeper());
    assertRefuse(over, /host CPU projection .* exceeds 75%/, 'E2E-V11-10 over-75 refuse');
    assert.equal(fs.existsSync(env.locks), false);
    assert.deepEqual(ownReservationFiles(env), []);
    assert.equal(fs.existsSync(path.join(env.hostRoot, 'telemetry', 'goldsettle', 'sessions.jsonl')), false);
    assertNoLock(env, 'E2E-V11-10 over-75');

    // multi-resource task with one resource held: refused before any write (no partial prep-m1.json)
    assertAllow(acquire(env, 'HOLDER', 'lh', 'plan/rev4.10/HOLDER', spawnSleeper()), 'E2E-V11-10 acquire HOLDER');
    const before = leaseFiles(env);
    assert.deepEqual(before, ['prep-m2.json']);
    const multi = acquire(env, 'MULTI', 'lm', 'plan/rev4.10/MULTI', spawnSleeper());
    assertRefuse(multi, /exclusive resource conflict: prep-m2 is leased by task HOLDER/, 'E2E-V11-10 multi-resource refuse');
    assert.deepEqual(leaseFiles(env), ['prep-m2.json'], 'no partial lease created for refused multi-resource task');
    assert.equal(ownReservationFiles(env).length, 1, 'no reservation created for refused multi-resource task');

    // corrupt lease file in registry blocks acquire and writes nothing
    const corruptLease = path.join(env.locks, 'broken.json');
    fs.writeFileSync(corruptLease, '{broken');
    const two = acquire(env, 'TWO', 'lt', 'plan/rev4.10/TWO', spawnSleeper());
    assertRefuse(two, /corrupt lease file broken\.json/, 'E2E-V11-10 corrupt lease refuse');
    assert.equal(fs.existsSync(path.join(env.locks, 'prep-t1.json')), false, 'no partial lease on corrupt registry');
    assert.equal(fs.existsSync(path.join(env.locks, 'prep-t2.json')), false, 'no partial lease on corrupt registry');
    assert.equal(ownReservationFiles(env).length, 1);
    fs.rmSync(corruptLease);

    // successful acquire then remove leaves no lock and consistent telemetry
    const okPid = spawnSleeper();
    const ok = acquire(env, 'OK', 'lo', 'plan/rev4.10/OK', okPid);
    assertAllow(ok, 'E2E-V11-10 acquire OK');
    assertNoLock(env, 'E2E-V11-10 after allow');
    const rel = runJson(['release', '--task', 'OK', '--lane', 'lo', ...baseArgs(env)]);
    assert.equal(rel.status, 0);
    assert.deepEqual(leaseFiles(env), ['prep-m2.json']);
    assert.equal(ownReservationFiles(env).length, 1);
    assert.equal(fs.existsSync(path.join(env.hostRoot, 'admission.lock')), false);
  });

  // ---------- live probe on this host (real bounded sampling, no probe file) ----------
  await step('live host probe (no --probe-file): fresh bounded measurement and validated output', () => {
    const env = makeEnv();
    writeTracker(env, [v10Done(), task('LIVE', { resources: ['prep-live'], ownedFiles: ['scripts/live.mjs'], demand: demand({ cpuCores: 0, ramBytes: 0, writeBytes: 0 }) })]);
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

function blockerTextOf(res) {
  return (res.json && res.json.blockers ? res.json.blockers : []).join('\n');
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
