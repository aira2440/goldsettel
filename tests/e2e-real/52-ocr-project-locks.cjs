'use strict';
// V15 — OCR project-scoped implicit locks in concurrency guard — real standalone CLI E2E.
//
// Standalone real-CLI proof (no unit suite, no panel, no browser, no PostgreSQL, no network):
//   node tests/e2e-real/52-ocr-project-locks.cjs
//
// Drives the real scripts/concurrency-check.mjs CLI against isolated temporary fixture
// directories only. The component-scoped implicit OCR lock contract is:
//   ocr-service/src/extraction/** -> ocr-extraction
//   ocr-service/src/parsing/**    -> ocr-parsing
//   ocr-service/contracts/**      -> ocr-contracts
//   other ocr-service/** paths    -> ocr-service (Host/Jobs/Storage/Auth/Retention/
//                                    Segmentation/Observability/Confidence/migrations/solution/csproj/README)
// The real %TEMP%/gs-lane-locks registry, real worktrees and the real shared host-admission
// root are never targeted: every CLI call passes explicit temp --leases-dir, --repo and
// --host-admission-root paths. All fixtures and leases are synthetic.
//
// Scenarios (tracker e2eScenarios):
// E2E-V15-1 exact required locks: OCR-05C {ocr-extraction, ocr-contracts}, OCR-09A {ocr-extraction},
//            OCR-10A {ocr-parsing}; narrow cards do not require ocr-service
// E2E-V15-2 lease isolation/refusal matrix: active ocr-service allows Host+parsing and the three
//            narrow cards; active ocr-extraction blocks OCR-05C/09A but not OCR-10A/07C; active
//            ocr-contracts blocks only OCR-05C; OCR-05C and OCR-09A are mutually exclusive
// E2E-V15-3 generic Host/Jobs/Storage/Auth/Retention/Segmentation/Observability/Confidence/
//            migrations/solution/csproj/README paths require ocr-service; file-overlap, fixture
//            and stale-lease conflicts refuse; refusals create no lease; existing implicit
//            locks/aliases preserved; --max-lanes cannot bypass conflicts; adaptive policy stays
//            pending/inactive and foreign namespace is byte-identical
const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { spawnSync } = require('node:child_process');

const ROOT = path.resolve(__dirname, '..', '..');
const SCRIPT = path.join(ROOT, 'scripts', 'concurrency-check.mjs');
const NOW = '2027-01-01T12:00:00.000Z';
const EXPIRES = '2027-01-01T13:00:00.000Z';
const ALIVE_PID = process.pid;
const DEAD_PID = 2147483647;

const tempDirs = [];
const tempEnvs = [];
const results = [];

function gates(status = 'pass') {
  return Object.fromEntries(['G0', 'G1', 'G2', 'G3', 'G4', 'G5', 'G6', 'G7'].map((g) => [g, { status, evidence: `${g} synthetic evidence` }]));
}

function task(id, overrides = {}) {
  return {
    id,
    title: `fixture ${id}`,
    dependsOn: [],
    status: 'ready',
    parallelClass: 'EXCLUSIVE',
    resources: [],
    ownedFiles: [],
    wave: 'W2',
    gates: gates(),
    commitSha: 'b'.repeat(40),
    ...overrides,
  };
}

function doneTask(id, overrides = {}) {
  return {
    id,
    title: `fixture ${id}`,
    dependsOn: [],
    status: 'done',
    parallelClass: 'PARALLEL-SAFE',
    resources: [],
    ownedFiles: [],
    wave: 'W2',
    gates: gates(),
    commitSha: 'b'.repeat(40),
    ...overrides,
  };
}

function v10Done() {
  return doneTask('V10', {
    wave: 'W0',
    resources: ['prep-tooling'],
    ownedFiles: ['scripts/concurrency-check.mjs'],
    commitSha: 'a'.repeat(40),
  });
}

function coreTasks() {
  return [
    v10Done(),
    task('OCR-05C', {
      resources: [],
      ownedFiles: [
        'ocr-service/contracts/rule-registry.schema.json (new additive)',
        'ocr-service/src/Extraction/RuleRegistry.cs (new)',
        'tests/ocr/RuleRegistryTests.cs (new; standalone executable E2E)',
      ],
    }),
    task('OCR-09A', {
      resources: [],
      ownedFiles: [
        'ocr-service/src/Extraction/Preprocess.cs',
        'tests/ocr/PreprocessTests.cs (standalone executable E2E)',
      ],
    }),
    task('OCR-10A', {
      resources: [],
      ownedFiles: [
        'ocr-service/src/Parsing/Fields.cs',
        'tests/ocr/FieldParsingTests.cs (standalone executable E2E)',
      ],
    }),
    task('OCR-07C', {
      resources: ['ocr-service'],
      ownedFiles: [
        'ocr-service/src/Host/OcrHostApp.cs',
        'ocr-service/src/Host/Program.cs',
        'ocr-service/src/Host/OcrHostSettings.cs',
        'ocr-service/src/Host/GoldSettle.Ocr.Host.csproj',
        'ocr-service/src/Host/JobApiWiring.cs (new)',
        'tests/ocr/OcrHostJobsTests.cs (new; real Host HTTP E2E)',
      ],
    }),
  ];
}

function writeTracker(env, tasks, extra = {}) {
  const tracker = {
    revision: '4.17',
    planApproved: true,
    revisionApproval: { revision: '4.17', approved: true, requiredFor: tasks.map((t) => t.id) },
    // Pending activation: the guard must keep legacy V10/V12 rules active and never activate
    // adaptive host admission from this card/test.
    adaptiveHostAdmissionPolicy: { status: 'approved-pending-activation', revision: '4.17', thresholdPct: 75 },
    order: tasks.map((t) => t.id),
    tasks,
    parallelPlan: { maxLanes: 10 },
    ...extra,
  };
  fs.writeFileSync(env.trackerPath, JSON.stringify(tracker, null, 2));
  return env.trackerPath;
}

function makeEnv(extraTasks = []) {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'gs-v15-ocr-locks-'));
  tempDirs.push(dir);
  const env = {
    dir,
    locks: path.join(dir, 'locks'),
    repo: path.join(dir, 'repo'),
    hostRoot: path.join(dir, 'host-admission'),
    trackerPath: path.join(dir, 'tracker.json'),
  };
  fs.mkdirSync(env.repo, { recursive: true });
  writeTracker(env, [...coreTasks(), ...extraTasks]);
  tempEnvs.push(env);
  return env;
}

function baseArgs(env) {
  return ['--tracker', env.trackerPath, '--leases-dir', env.locks, '--repo', env.repo, '--host-admission-root', env.hostRoot, '--now', NOW];
}

function cliEnv() {
  const env = { ...process.env };
  delete env.GOLDSETTLE_LANE_LOCKS_DIR;
  delete env.GOLDSETTLE_HOST_ADMISSION_ROOT;
  return env;
}

function runCli(args) {
  const r = spawnSync(process.execPath, [SCRIPT, ...args], { encoding: 'utf8', cwd: ROOT, windowsHide: true, env: cliEnv() });
  return { status: r.status, stdout: r.stdout || '', stderr: r.stderr || '' };
}

function parseJson(text) {
  try {
    return JSON.parse(text);
  } catch {
    return null;
  }
}

function runJson(args) {
  const r = runCli([...args, '--json']);
  return { ...r, json: parseJson(r.stdout) };
}

function check(env, taskId, extra = []) {
  return runJson(['--task', taskId, ...baseArgs(env), ...extra]);
}

function acquire(env, taskId, extra = []) {
  return runJson([
    'acquire',
    '--task',
    taskId,
    '--lane',
    `lane-${taskId.toLowerCase()}`,
    '--branch',
    `plan/rev4.17/${taskId}`,
    '--pid',
    String(ALIVE_PID),
    '--ttl-seconds',
    '3600',
    ...baseArgs(env),
    ...extra,
  ]);
}

function assertAllow(res, label) {
  assert.equal(
    res.status,
    0,
    `${label}: expected exit 0, got ${res.status}; blockers=${JSON.stringify(res.json && res.json.blockers)}; stderr=${res.stderr.slice(0, 400)}`
  );
  assert.equal(res.json && res.json.decision, 'ALLOW', `${label}: expected ALLOW`);
  assert.deepEqual(res.json.blockers, [], `${label}: unexpected blockers ${JSON.stringify(res.json.blockers)}`);
}

function assertRefuse(res, pattern, label) {
  assert.equal(
    res.status,
    2,
    `${label}: expected exit 2, got ${res.status}; stdout=${res.stdout.slice(0, 600)} stderr=${res.stderr.slice(0, 400)}`
  );
  assert.equal(res.json && res.json.decision, 'REFUSE', `${label}: expected REFUSE`);
  if (pattern) {
    const text = (res.json.blockers || []).join('\n');
    assert.match(text, pattern, `${label}: blockers did not match ${pattern}:\n${text}`);
  }
}

function blockerText(res) {
  return (res.json && res.json.blockers ? res.json.blockers : []).join('\n');
}

function leaseFiles(env) {
  if (!fs.existsSync(env.locks)) return [];
  return fs.readdirSync(env.locks).filter((n) => n.endsWith('.json')).sort();
}

function readLease(env, resource) {
  return JSON.parse(fs.readFileSync(path.join(env.locks, `${resource}.json`), 'utf8'));
}

function writeRawLease(env, resource, overrides = {}) {
  fs.mkdirSync(env.locks, { recursive: true });
  const lease = {
    schema: 'goldsettle-lane-lease-v1',
    resource,
    task: 'HOLD',
    lane: 'stale-hold',
    branch: 'plan/rev4.17/HOLD',
    pid: ALIVE_PID,
    acquiredAt: NOW,
    heartbeatAt: NOW,
    expiresAt: EXPIRES,
    ttlSeconds: 3600,
    ...overrides,
  };
  const filePath = path.join(env.locks, `${resource}.json`);
  fs.writeFileSync(filePath, JSON.stringify(lease, null, 2));
  return filePath;
}

function snapshotTree(root) {
  if (!fs.existsSync(root)) return { exists: false };
  const files = {};
  const walk = (dir) => {
    for (const d of fs.readdirSync(dir, { withFileTypes: true })) {
      const p = path.join(dir, d.name);
      const rel = path.relative(root, p).replace(/\\/g, '/');
      if (d.isDirectory()) walk(p);
      else files[rel] = crypto.createHash('sha256').update(fs.readFileSync(p)).digest('hex');
    }
  };
  walk(root);
  return { exists: true, files };
}

function seedForeignNamespace(env) {
  const registry = path.join(env.hostRoot, 'registry', 'pmcopilot');
  const profiles = path.join(env.hostRoot, 'profiles', 'pmcopilot');
  const telemetry = path.join(env.hostRoot, 'telemetry', 'pmcopilot');
  for (const dir of [registry, profiles, telemetry]) fs.mkdirSync(dir, { recursive: true });
  const sentinel = 'foreign-namespace-fixture-do-not-mutate';
  fs.writeFileSync(
    path.join(registry, 'PROC-06.json'),
    JSON.stringify({ schema: 'pmcopilot-host-admission/2.0', kind: 'reservation', project: 'pmcopilot', sessionId: 'PROC-06', sentinel }, null, 2) + '\n'
  );
  fs.writeFileSync(
    path.join(profiles, 'db-free-engineering.json'),
    JSON.stringify({ schema: 'pmcopilot-host-admission/2.0', kind: 'profile', project: 'pmcopilot', class: 'db-free-engineering', sentinel }, null, 2) + '\n'
  );
  fs.writeFileSync(
    path.join(telemetry, 'PROC-06.jsonl'),
    JSON.stringify({ schema: 'pmcopilot-host-admission/2.0', kind: 'telemetry-sample', project: 'pmcopilot', sessionId: 'PROC-06', sentinel }) + '\n'
  );
  return snapshotTree(env.hostRoot);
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
  // ---------- E2E-V15-1: exact component-scoped required locks ----------
  await step('E2E-V15-1 exact required locks {ocr-extraction, ocr-contracts}/{ocr-extraction}/{ocr-parsing}', () => {
    const env = makeEnv([
      task('OCR-05C-EXPLICIT', {
        resources: ['ocr-extraction', 'ocr-contracts'],
        ownedFiles: [
          'ocr-service/contracts/rule-registry.schema.json (new additive)',
          'ocr-service/src/Extraction/RuleRegistry.cs (new)',
          'tests/ocr/RuleRegistryTests.cs (new; standalone executable E2E)',
        ],
      }),
      task('COMP-EXTRACTION-CSPROJ', {
        ownedFiles: ['ocr-service/src/Extraction/GoldSettle.Ocr.Extraction.csproj'],
      }),
      task('COMP-PARSING-CSPROJ', {
        ownedFiles: ['ocr-service/src/Parsing/GoldSettle.Ocr.Parsing.csproj'],
      }),
      task('COMP-CONTRACT-JSON', {
        ownedFiles: ['ocr-service/contracts/receipt-reading-v2.schema.json'],
      }),
    ]);

    const expected = {
      'OCR-05C': ['ocr-contracts', 'ocr-extraction'],
      'OCR-09A': ['ocr-extraction'],
      'OCR-10A': ['ocr-parsing'],
      'OCR-05C-EXPLICIT': ['ocr-contracts', 'ocr-extraction'],
      'COMP-EXTRACTION-CSPROJ': ['ocr-extraction'],
      'COMP-PARSING-CSPROJ': ['ocr-parsing'],
      'COMP-CONTRACT-JSON': ['ocr-contracts'],
    };
    for (const [taskId, locks] of Object.entries(expected)) {
      const res = check(env, taskId);
      assertAllow(res, `required locks ${taskId}`);
      assert.deepEqual(res.json.requiredLocks, locks, `${taskId}: requiredLocks must be exactly ${JSON.stringify(locks)}`);
      assert.equal(res.json.requiredLocks.includes('ocr-service'), false, `${taskId}: narrow card must not require broad ocr-service`);
    }
    assert.deepEqual(leaseFiles(env), [], 'read-only checks must create no lease');
  });

  // ---------- E2E-V15-2: lease isolation / refusal matrix ----------
  await step('E2E-V15-2a active ocr-service does not block OCR-05C/09A/10A; Host+parsing coexist; contracts does not block 09A', () => {
    const env = makeEnv([
      task('CONTRACTS-HOLDER', {
        ownedFiles: ['ocr-service/contracts/other.schema.json'],
      }),
    ]);
    const hostAcquire = acquire(env, 'OCR-07C');
    assertAllow(hostAcquire, 'acquire OCR-07C ocr-service');
    assert.deepEqual(hostAcquire.json.acquired.map((a) => a.resource), ['ocr-service']);
    assert.deepEqual(leaseFiles(env), ['ocr-service.json']);

    for (const taskId of ['OCR-05C', 'OCR-09A', 'OCR-10A']) {
      const res = check(env, taskId);
      assertAllow(res, `active ocr-service allows ${taskId}`);
    }

    const parsingAcquire = acquire(env, 'OCR-10A');
    assertAllow(parsingAcquire, 'acquire OCR-10A ocr-parsing while host active');
    assert.deepEqual(parsingAcquire.json.acquired.map((a) => a.resource), ['ocr-parsing']);
    assert.deepEqual(leaseFiles(env), ['ocr-parsing.json', 'ocr-service.json']);

    const contractsAcquire = acquire(env, 'CONTRACTS-HOLDER');
    assertAllow(contractsAcquire, 'acquire contracts holder');
    assert.deepEqual(contractsAcquire.json.acquired.map((a) => a.resource), ['ocr-contracts']);
    assert.deepEqual(leaseFiles(env), ['ocr-contracts.json', 'ocr-parsing.json', 'ocr-service.json']);

    // Three other active tasks: default parallelPlan.maxLanes=10 must still admit a fourth
    // candidate (legacy maxLanes=3 would refuse this as a lane limit), and contracts must not
    // block extraction-only OCR-09A.
    const extractionOnly = check(env, 'OCR-09A');
    assertAllow(extractionOnly, 'OCR-09A allowed with Host+parsing+contracts active (maxLanes=10)');
    assert.deepEqual(extractionOnly.json.requiredLocks, ['ocr-extraction']);
    assert.equal(blockerText(extractionOnly).includes('lane limit reached'), false);
  });

  await step('E2E-V15-2b active ocr-extraction blocks OCR-05C/09A but not OCR-10A/OCR-07C; no partial lease', () => {
    const env = makeEnv([
      task('EXTRACTION-HOLDER', {
        ownedFiles: ['ocr-service/src/Extraction/SharedComponent.cs'],
      }),
    ]);
    const holder = acquire(env, 'EXTRACTION-HOLDER');
    assertAllow(holder, 'acquire extraction holder');
    assert.deepEqual(holder.json.acquired.map((a) => a.resource), ['ocr-extraction']);
    assert.deepEqual(leaseFiles(env), ['ocr-extraction.json']);

    for (const blockedId of ['OCR-09A', 'OCR-05C']) {
      const res = check(env, blockedId);
      assertRefuse(res, /exclusive resource conflict: ocr-extraction is leased by task EXTRACTION-HOLDER/, `active ocr-extraction blocks ${blockedId}`);
      const refusedAcquire = acquire(env, blockedId);
      assertRefuse(refusedAcquire, /exclusive resource conflict: ocr-extraction is leased by task EXTRACTION-HOLDER/, `acquire ${blockedId} refused`);
      assert.deepEqual(leaseFiles(env), ['ocr-extraction.json'], `refused acquire ${blockedId} must create no lease`);
    }
    for (const allowedId of ['OCR-10A', 'OCR-07C']) {
      assertAllow(check(env, allowedId), `active ocr-extraction does not block ${allowedId}`);
    }
  });

  await step('E2E-V15-2c OCR-05C and OCR-09A mutually exclusive (same ocr-extraction lock); OCR-05C acquires both locks', () => {
    const env = makeEnv();
    const acquired = acquire(env, 'OCR-05C');
    assertAllow(acquired, 'acquire OCR-05C');
    assert.deepEqual(acquired.json.leaseResources, ['ocr-contracts', 'ocr-extraction']);
    assert.deepEqual(acquired.json.acquired.map((a) => a.resource), ['ocr-contracts', 'ocr-extraction']);
    assert.deepEqual(leaseFiles(env), ['ocr-contracts.json', 'ocr-extraction.json']);
    assert.equal(readLease(env, 'ocr-contracts').resource, 'ocr-contracts');
    assert.equal(readLease(env, 'ocr-extraction').task, 'OCR-05C');

    const conflict = check(env, 'OCR-09A');
    assertRefuse(conflict, /exclusive resource conflict: ocr-extraction is leased by task OCR-05C/, 'OCR-05C blocks OCR-09A');
    const refused = acquire(env, 'OCR-09A');
    assertRefuse(refused, /exclusive resource conflict: ocr-extraction is leased by task OCR-05C/, 'acquire OCR-09A refused');
    assert.deepEqual(leaseFiles(env), ['ocr-contracts.json', 'ocr-extraction.json']);
    assertAllow(check(env, 'OCR-10A'), 'OCR-05C does not block OCR-10A');
    assertAllow(check(env, 'OCR-07C'), 'OCR-05C does not block OCR-07C');
  });

  await step('E2E-V15-2d active ocr-contracts blocks only OCR-05C; refusal creates no partial extraction/contracts lease', () => {
    const env = makeEnv([
      task('CONTRACTS-HOLDER', {
        ownedFiles: ['ocr-service/contracts/other.schema.json'],
      }),
    ]);
    const holder = acquire(env, 'CONTRACTS-HOLDER');
    assertAllow(holder, 'acquire contracts holder');
    assert.deepEqual(holder.json.acquired.map((a) => a.resource), ['ocr-contracts']);
    assert.deepEqual(leaseFiles(env), ['ocr-contracts.json']);

    assertRefuse(check(env, 'OCR-05C'), /exclusive resource conflict: ocr-contracts is leased by task CONTRACTS-HOLDER/, 'contracts blocks OCR-05C');
    assertRefuse(acquire(env, 'OCR-05C'), /exclusive resource conflict: ocr-contracts is leased by task CONTRACTS-HOLDER/, 'acquire OCR-05C refused');
    assert.deepEqual(leaseFiles(env), ['ocr-contracts.json'], 'refused OCR-05C acquire must create no ocr-extraction lease');
    for (const allowedId of ['OCR-09A', 'OCR-10A', 'OCR-07C']) {
      assertAllow(check(env, allowedId), `active ocr-contracts does not block ${allowedId}`);
    }
  });

  // ---------- E2E-V15-3: generic paths, conflicts, refusals, no bypass ----------
  await step('E2E-V15-3a generic ocr-service paths still require ocr-service; existing implicit locks/alias preserved', () => {
    const genericOwned = {
      'GENERIC-HOST': 'ocr-service/src/Host/ContractValidation.cs',
      'GENERIC-JOBS': 'ocr-service/src/Jobs/Worker.cs',
      'GENERIC-STORAGE': 'ocr-service/src/Storage/OcrStoreConnection.cs',
      'GENERIC-AUTH': 'ocr-service/src/Auth/ServiceKeyAuthenticator.cs',
      'GENERIC-RETENTION': 'ocr-service/src/Retention/RetentionPolicy.cs',
      'GENERIC-SEGMENTATION': 'ocr-service/src/Segmentation/Raster.cs',
      'GENERIC-OBSERVABILITY': 'ocr-service/src/Observability/OcrMetricsCollector.cs',
      'GENERIC-CONFIDENCE': 'ocr-service/src/Confidence/Boundary.cs',
      'GENERIC-MIGRATIONS': 'ocr-service/migrations/001_init.sql',
      'GENERIC-SLN': 'ocr-service/GoldSettle.Ocr.sln',
      'GENERIC-CSPROJ': 'ocr-service/src/Host/GoldSettle.Ocr.Host.csproj',
      'GENERIC-README': 'ocr-service/README.md',
    };
    const extras = Object.entries(genericOwned).map(([id, owned]) => task(id, { ownedFiles: [owned] }));
    extras.push(
      task('TRACKER-IMPLICIT', { ownedFiles: ['docs/review/2026-12-23-task-tracker.json'] }),
      task('UI-IMPLICIT', { ownedFiles: ['web/src/main.jsx'] }),
      task('SCHEMA-IMPLICIT', { ownedFiles: ['server/Program.cs'] }),
      task('ALIAS-OCR-PROJECT', { resources: ['ocr-project'], ownedFiles: [] })
    );
    const env = makeEnv(extras);

    for (const id of Object.keys(genericOwned)) {
      const res = check(env, id);
      assertAllow(res, `generic path ${id}`);
      assert.deepEqual(res.json.requiredLocks, ['ocr-service'], `${id}: generic path must require exactly ocr-service`);
    }
    const implicitExpected = {
      'TRACKER-IMPLICIT': ['tracker'],
      'UI-IMPLICIT': ['ui'],
      'SCHEMA-IMPLICIT': ['core-schema'],
    };
    for (const [id, locks] of Object.entries(implicitExpected)) {
      const res = check(env, id);
      assertAllow(res, `existing implicit ${id}`);
      assert.deepEqual(res.json.requiredLocks, locks, `${id}: existing implicit lock preserved`);
    }

    assertAllow(acquire(env, 'OCR-07C'), 'acquire OCR-07C for generic conflict checks');
    for (const id of ['GENERIC-HOST', 'GENERIC-SLN']) {
      assertRefuse(check(env, id), /exclusive resource conflict: ocr-service is leased by task OCR-07C/, `active ocr-service blocks ${id}`);
    }
    assertRefuse(check(env, 'ALIAS-OCR-PROJECT'), /exclusive resource conflict: ocr-service is leased by task OCR-07C/, 'alias ocr-project still conflicts with ocr-service');
    assertRefuse(acquire(env, 'GENERIC-SLN'), /exclusive resource conflict: ocr-service is leased by task OCR-07C/, 'acquire generic solution refused');
    assert.deepEqual(leaseFiles(env), ['ocr-service.json']);
  });

  await step('E2E-V15-3b file-overlap and fixture conflicts refuse; refusal creates no lease', () => {
    const env = makeEnv([
      task('OVERLAP-HOLDER', { ownedFiles: ['docs/notes/shared.md'] }),
      task('OVERLAP-CONTENDER', { ownedFiles: ['docs/notes/shared.md'] }),
      task('OVERLAP-WILDCARD', { ownedFiles: ['docs/notes/*'] }),
      task('FIXTURE-HOLDER', { ownedFiles: ['tests/e2e-real/lib/harness.cjs'] }),
      task('FIXTURE-CONTENDER', { ownedFiles: ['tests/e2e/lib/other-fixture.cjs'] }),
    ]);

    assertAllow(acquire(env, 'OVERLAP-HOLDER'), 'acquire overlap holder');
    assert.deepEqual(leaseFiles(env), ['task-OVERLAP-HOLDER.json']);
    for (const id of ['OVERLAP-CONTENDER', 'OVERLAP-WILDCARD']) {
      assertRefuse(check(env, id), /file ownership overlap with active task OVERLAP-HOLDER.*docs\/notes\/shared\.md/, `file overlap ${id}`);
      assertRefuse(acquire(env, id), /file ownership overlap with active task OVERLAP-HOLDER/, `acquire overlap ${id} refused`);
      assert.deepEqual(leaseFiles(env), ['task-OVERLAP-HOLDER.json'], `refused overlap acquire ${id} must create no lease`);
    }

    const fx = acquire(env, 'FIXTURE-HOLDER');
    assertAllow(fx, 'acquire fixture holder');
    assert.deepEqual(fx.json.acquired.map((a) => a.resource), ['fixture']);
    assert.deepEqual(leaseFiles(env), ['fixture.json', 'task-OVERLAP-HOLDER.json']);
    assertRefuse(check(env, 'FIXTURE-CONTENDER'), /exclusive resource conflict: fixture is leased by task FIXTURE-HOLDER/, 'fixture conflict refused');
    assertRefuse(acquire(env, 'FIXTURE-CONTENDER'), /exclusive resource conflict: fixture is leased by task FIXTURE-HOLDER/, 'acquire fixture contender refused');
    assert.deepEqual(leaseFiles(env), ['fixture.json', 'task-OVERLAP-HOLDER.json'], 'refused fixture acquire must create no lease');
  });

  await step('E2E-V15-3c stale leases remain fail closed for component and generic locks; refusal creates no lease', () => {
    const env1 = makeEnv();
    writeRawLease(env1, 'ocr-extraction', {
      task: 'HOLD',
      lane: 'stale-extraction',
      branch: 'plan/rev4.17/HOLD',
      pid: DEAD_PID,
      expiresAt: '2027-01-01T11:00:00.000Z',
    });
    const staleExtraction = check(env1, 'OCR-09A');
    assertRefuse(staleExtraction, /stale lease on ocr-extraction held by task HOLD lane stale-extraction pid/, 'stale ocr-extraction blocks OCR-09A');
    assert.match(blockerText(staleExtraction), /expired at 2027-01-01T11:00:00\.000Z/);
    assert.match(blockerText(staleExtraction), /explicit owner\/integration-lane recovery required/);
    assertRefuse(acquire(env1, 'OCR-09A'), /stale lease on ocr-extraction/, 'acquire OCR-09A refused on stale lease');
    assert.deepEqual(leaseFiles(env1), ['ocr-extraction.json'], 'stale refusal must create no new lease');

    const env2 = makeEnv([
      task('GENERIC-HOST', { ownedFiles: ['ocr-service/src/Host/ContractValidation.cs'] }),
    ]);
    writeRawLease(env2, 'ocr-service', {
      task: 'HOLD',
      lane: 'stale-host',
      branch: 'plan/rev4.17/HOLD',
      pid: DEAD_PID,
      expiresAt: '2027-01-01T11:00:00.000Z',
    });
    assertRefuse(check(env2, 'GENERIC-HOST'), /stale lease on ocr-service held by task HOLD lane stale-host pid/, 'stale ocr-service blocks generic Host');
    assertRefuse(acquire(env2, 'GENERIC-HOST'), /stale lease on ocr-service/, 'acquire generic Host refused on stale lease');
    assert.deepEqual(leaseFiles(env2), ['ocr-service.json'], 'stale generic refusal must create no new lease');
  });

  await step('E2E-V15-3d --max-lanes cannot bypass conflicts; adaptive stays pending/inactive; foreign namespace byte-identical', () => {
    const env = makeEnv();
    const foreignBefore = seedForeignNamespace(env);
    const acceptedLease = acquire(env, 'OCR-09A');
    assertAllow(acceptedLease, 'acquire OCR-09A before bypass checks');
    assert.deepEqual(leaseFiles(env), ['ocr-extraction.json']);

    const checks = [
      check(env, 'OCR-05C', ['--max-lanes', '100']),
      acquire(env, 'OCR-05C', ['--max-lanes', '100']),
    ];
    for (const res of checks) {
      assertRefuse(res, /exclusive resource conflict: ocr-extraction is leased by task OCR-09A/, '--max-lanes override must not bypass ocr-extraction conflict');
      assert.equal(res.json.adaptiveHostAdmission, false, 'adaptive host admission must stay pending/inactive');
      assert.equal(res.json.hostAdmission, undefined, 'pending adaptive policy must not produce host admission state');
    }
    assert.deepEqual(leaseFiles(env), ['ocr-extraction.json'], 'refused override acquire must create no partial lease');
    const foreignAfter = snapshotTree(env.hostRoot);
    assert.deepEqual(foreignAfter, foreignBefore, 'foreign namespace/host root must be byte-identical (no goldsettle write)');
    for (const ns of ['registry', 'profiles', 'telemetry']) {
      assert.equal(fs.existsSync(path.join(env.hostRoot, ns, 'goldsettle')), false, `no goldsettle ${ns} namespace may be created`);
    }
    assert.equal(fs.existsSync(path.join(env.hostRoot, 'admission.lock')), false, 'no admission.lock may be created while pending');
  });

  // All fixture homes must be isolated under os.tmpdir(); synthetic repos/worktrees untouched.
  for (const env of tempEnvs) {
    const tmp = path.resolve(os.tmpdir()).toLowerCase();
    assert.ok(path.resolve(env.dir).toLowerCase().startsWith(tmp), `fixture ${env.dir} must live under os.tmpdir()`);
    assert.deepEqual(fs.readdirSync(env.repo), [], `synthetic repo/worktree ${env.repo} must never be written`);
  }
}

let failed = false;
main()
  .catch((error) => {
    failed = true;
    console.error(`E2E harness failure: ${error && error.stack ? error.stack : error}`);
  })
  .finally(() => {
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
    console.log(`52-ocr-project-locks: ${passed}/${results.length} passed, ${failedCount} failed`);
    if (failed) process.exitCode = 1;
  });