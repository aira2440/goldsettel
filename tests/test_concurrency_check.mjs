// V10 — tests for scripts/concurrency-check.mjs (revision 4.8, card V10, prep tooling only).
// Uses temp directories, synthetic trackers and synthetic leases only: no product code,
// no database, no network, no real tracker mutation. The single real-tracker assertion is
// read-only (C11G is done and must stay REFUSE).
import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { spawnSync } from 'node:child_process';
import { fileURLToPath, pathToFileURL } from 'node:url';

const ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const SCRIPT = path.join(ROOT, 'scripts', 'concurrency-check.mjs');
const NOW = '2026-12-30T12:00:00.000Z';
const LATER = '2026-12-30T12:05:00.000Z';
const EXPIRED_VIEW = '2026-12-30T12:02:00.000Z';
const DEAD_PID = 2147483647;
const mod = await import(pathToFileURL(SCRIPT).href);

function mkTemp(t) {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'gs-v10-test-'));
  t.after(() => fs.rmSync(dir, { recursive: true, force: true }));
  return dir;
}

function gates(status = 'pass') {
  return Object.fromEntries(
    ['G0', 'G1', 'G2', 'G3', 'G4', 'G5', 'G6', 'G7'].map((g) => [g, { status, evidence: `${g} synthetic evidence` }])
  );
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
    commitSha: 'a'.repeat(40),
    ...overrides,
  };
}

function doneTask(id, overrides = {}) {
  return task(id, { status: 'done', ...overrides });
}

function readyTask(id, overrides = {}) {
  return task(id, { status: 'ready', ...overrides });
}

function v10Done(overrides = {}) {
  return doneTask('V10', { wave: 'W0', resources: ['prep-tooling'], ownedFiles: ['scripts/concurrency-check.mjs'], ...overrides });
}

function writeTracker(dir, tasks, extra = {}) {
  const trackerPath = path.join(dir, 'tracker.json');
  const tracker = {
    revision: '4.8',
    planApproved: true,
    order: tasks.map((t) => t.id),
    tasks,
    parallelPlan: { maxLanes: 3 },
    ...extra,
  };
  fs.writeFileSync(trackerPath, JSON.stringify(tracker, null, 2));
  return trackerPath;
}

function setup(dir) {
  const repo = path.join(dir, 'repo');
  fs.mkdirSync(repo, { recursive: true });
  return { dir, locks: path.join(dir, 'locks'), repo };
}

function runCli(args) {
  const r = spawnSync(process.execPath, [SCRIPT, ...args], {
    encoding: 'utf8',
    cwd: ROOT,
    windowsHide: true,
    env: { ...process.env, GOLDSETTLE_LANE_LOCKS_DIR: '' },
  });
  return { status: r.status, stdout: r.stdout || '', stderr: r.stderr || '' };
}

function runJson(args) {
  const r = runCli([...args, '--json']);
  let json = null;
  try {
    json = JSON.parse(r.stdout);
  } catch {
    json = null;
  }
  return { ...r, json };
}

function common(env, trackerPath, now = NOW) {
  return ['--tracker', trackerPath, '--leases-dir', env.locks, '--repo', env.repo, '--now', now];
}

function acquire(env, taskId, lane, branch, extra = [], now = NOW) {
  return runJson([
    'acquire',
    '--task',
    taskId,
    '--lane',
    lane,
    '--branch',
    branch,
    '--pid',
    String(process.pid),
    '--ttl-seconds',
    '3600',
    ...common(env, env.trackerPath, now),
    ...extra,
  ]);
}

function check(env, taskId, extra = [], now = NOW) {
  return runJson(['--task', taskId, ...common(env, env.trackerPath, now), ...extra]);
}

function leaseFiles(env) {
  if (!fs.existsSync(env.locks)) return [];
  return fs
    .readdirSync(env.locks)
    .filter((n) => n.endsWith('.json'))
    .sort();
}

function writeRawLease(env, resource, overrides = {}) {
  fs.mkdirSync(env.locks, { recursive: true });
  const lease = {
    schema: 'goldsettle-lane-lease-v1',
    resource,
    task: 'HOLD',
    lane: 'l1',
    branch: 'plan/rev4.8/HOLD',
    pid: process.pid,
    acquiredAt: NOW,
    heartbeatAt: NOW,
    expiresAt: '2026-12-30T13:00:00.000Z',
    ttlSeconds: 3600,
    ...overrides,
  };
  const filePath = path.join(env.locks, resource.replace(/[^A-Za-z0-9._-]/g, '-') + '.json');
  fs.writeFileSync(filePath, JSON.stringify(lease, null, 2));
  return filePath;
}

function blockerText(result) {
  return (result.json?.blockers || []).join('\n');
}

// ---------- check: ALLOW / REFUSE reasons ----------

test('ALLOW only with deps done and complete gate evidence, no conflicts', (t) => {
  const env = setup(mkTemp(t));
  env.trackerPath = writeTracker(env.dir, [
    v10Done(),
    doneTask('D1', { wave: 'W2' }),
    readyTask('A', { dependsOn: ['D1'], resources: ['fixture'], ownedFiles: ['tests/e2e-real/01-x.cjs'] }),
  ]);

  const json = check(env, 'A');
  assert.equal(json.status, 0);
  assert.equal(json.json.decision, 'ALLOW');
  assert.deepEqual(json.json.blockers, []);
  assert.deepEqual(json.json.requiredLocks, ['fixture']);
  assert.equal(json.json.checkpoints.find((c) => c.id === 'V10-MERGED').reached, true);
  assert.equal(json.json.schema, 'goldsettle-concurrency-check-v1');

  const human = runCli(['--task', 'A', ...common(env, env.trackerPath)]);
  assert.equal(human.status, 0);
  assert.match(human.stdout, /^ALLOW task A/);
  assert.match(human.stdout, /Checkpoints: V10-MERGED=reached/);
});

test('REFUSE unknown task and non-ready statuses (blocked-prereq, done, deferred)', (t) => {
  const env = setup(mkTemp(t));
  env.trackerPath = writeTracker(env.dir, [
    v10Done(),
    readyTask('BLOCKED', { status: 'blocked-prereq' }),
    doneTask('DONE1'),
    readyTask('DEFER', { status: 'deferred' }),
    readyTask('OWNER', { status: 'blocked-owner' }),
  ]);

  const unknown = check(env, 'NOPE');
  assert.equal(unknown.status, 2);
  assert.equal(unknown.json.decision, 'REFUSE');
  assert.match(blockerText(unknown), /unknown task NOPE \(not in tracker\)/);

  const blocked = check(env, 'BLOCKED');
  assert.equal(blocked.status, 2);
  assert.match(blockerText(blocked), /task BLOCKED is not ready for start: status is blocked-prereq/);

  const done = check(env, 'DONE1');
  assert.equal(done.status, 2);
  assert.match(blockerText(done), /task DONE1 is not ready for start: already done \(completed\)/);

  assert.match(blockerText(check(env, 'DEFER')), /status is deferred/);
  assert.match(blockerText(check(env, 'OWNER')), /status is blocked-owner/);
});

test('REFUSE every dependency blocker: not done, missing evidence, missing commitSha, unknown', (t) => {
  const env = setup(mkTemp(t));
  const noEvidence = gates();
  noEvidence.G4 = { status: 'pass', evidence: '   ' };
  const badStatus = gates();
  badStatus.G2 = { status: 'not-run', evidence: 'nothing' };
  env.trackerPath = writeTracker(env.dir, [
    v10Done(),
    readyTask('NOTDONE'),
    doneTask('NOEVID', { gates: noEvidence }),
    doneTask('BADGATE', { gates: badStatus }),
    doneTask('NOCOMMIT', { commitSha: '' }),
    readyTask('A', { dependsOn: ['NOTDONE', 'NOEVID', 'BADGATE', 'NOCOMMIT', 'GHOST'] }),
  ]);

  const res = check(env, 'A');
  assert.equal(res.status, 2);
  const text = blockerText(res);
  assert.match(text, /dependency NOTDONE is not done \(status ready\)/);
  assert.match(text, /dependency NOEVID is done without complete gate evidence \(G4 evidence empty\)/);
  assert.match(text, /dependency BADGATE is done without complete gate evidence \(G2 status not-run\)/);
  assert.match(text, /dependency NOCOMMIT is done without complete gate evidence \(commitSha missing\)/);
  assert.match(text, /dependency GHOST is unknown in tracker/);
  // REFUSE names each blocker, not just the first one.
  assert.ok(res.json.blockers.length >= 5, `expected >=5 blockers, got ${res.json.blockers.length}`);
});

test('REFUSE until required checkpoint V10-MERGED is reached; V10 itself needs no checkpoint', (t) => {
  const env = setup(mkTemp(t));
  env.trackerPath = writeTracker(env.dir, [readyTask('V10', { wave: 'W0' }), readyTask('A', { wave: 'W2' })]);
  const before = check(env, 'A');
  assert.equal(before.status, 2);
  assert.match(blockerText(before), /required checkpoint V10-MERGED not reached/);
  assert.match(blockerText(before), /V10 status ready/);
  assert.equal(check(env, 'V10').status, 0, 'V10 itself is exempt from the V10-MERGED checkpoint');

  const noG7 = gates();
  noG7.G7 = { status: 'pass', evidence: '' };
  env.trackerPath = writeTracker(env.dir, [doneTask('V10', { wave: 'W0', gates: noG7 }), readyTask('A')]);
  const withoutEvidence = check(env, 'A');
  assert.equal(withoutEvidence.status, 2);
  assert.match(blockerText(withoutEvidence), /required checkpoint V10-MERGED not reached/);
  assert.match(blockerText(withoutEvidence), /V10 done without complete gate evidence \(G7 evidence empty\)/);

  env.trackerPath = writeTracker(env.dir, [v10Done(), readyTask('A')]);
  const after = check(env, 'A');
  assert.equal(after.status, 0);
  assert.equal(after.json.decision, 'ALLOW');
});

test('REFUSE W3/W4 tasks until E07-MERGED checkpoint is reached (preparatory cards exempt)', (t) => {
  const env = setup(mkTemp(t));
  env.trackerPath = writeTracker(env.dir, [
    v10Done(),
    readyTask('E07', { wave: 'W1' }),
    readyTask('OCR-05', { wave: 'W3' }),
    readyTask('OCR-99', { wave: 'W3', preparatory: true }),
  ]);
  const w3 = check(env, 'OCR-05');
  assert.equal(w3.status, 2);
  assert.match(blockerText(w3), /required checkpoint E07-MERGED not reached/);
  assert.match(blockerText(w3), /E07 status ready/);

  const prep = check(env, 'OCR-99');
  assert.equal(prep.status, 0, 'preparatory W3 card is not gated on E07-MERGED');

  env.trackerPath = writeTracker(env.dir, [v10Done(), doneTask('E07', { wave: 'W1' }), readyTask('OCR-05', { wave: 'W3' })]);
  const reached = check(env, 'OCR-05');
  assert.equal(reached.status, 0);
  assert.equal(reached.json.decision, 'ALLOW');
});

test('revision approval and planApproved are enforced', (t) => {
  const env = setup(mkTemp(t));
  env.trackerPath = writeTracker(env.dir, [v10Done(), readyTask('A')], {
    revisionApproval: { revision: '4.8', approved: false, requiredFor: ['A'] },
  });
  const refused = check(env, 'A');
  assert.equal(refused.status, 2);
  assert.match(blockerText(refused), /revision 4\.8 is not approved for task A/);

  env.trackerPath = writeTracker(env.dir, [v10Done(), readyTask('A')], { planApproved: false });
  const noPlan = check(env, 'A');
  assert.equal(noPlan.status, 2);
  assert.match(blockerText(noPlan), /plan is not approved/);
});

// ---------- exclusive resource locks / tracker lock / file overlap ----------

test('exclusive resource conflict REFUSE; disjoint parallel-safe task ALLOW', (t) => {
  const env = setup(mkTemp(t));
  env.trackerPath = writeTracker(env.dir, [
    v10Done(),
    readyTask('T1', { resources: ['fixture'], ownedFiles: ['tests/e2e-real/01-x.cjs'] }),
    readyTask('T2', { resources: ['fixture'], ownedFiles: ['tests/e2e-real/02-y.cjs'] }),
    readyTask('T3', { resources: ['ui'], ownedFiles: ['tests/ui-a.cjs'] }),
  ]);
  const held = acquire(env, 'T1', 'l1', 'plan/rev4.8/T1');
  assert.equal(held.status, 0);
  assert.equal(held.json.decision, 'ALLOW');
  assert.deepEqual(leaseFiles(env), ['fixture.json']);

  const conflict = check(env, 'T2');
  assert.equal(conflict.status, 2);
  assert.match(blockerText(conflict), /exclusive resource conflict: fixture is leased by task T1 lane l1/);
  assert.match(blockerText(conflict), /branch plan\/rev4\.8\/T1 pid/);

  const parallel = check(env, 'T3');
  assert.equal(parallel.status, 0);
  assert.equal(parallel.json.decision, 'ALLOW');
});

test('tracker lock is implied by the tracker file and conflicts with a held tracker lease', (t) => {
  const env = setup(mkTemp(t));
  env.trackerPath = writeTracker(env.dir, [
    v10Done(),
    readyTask('STEWARD', { resources: ['tracker'], ownedFiles: ['docs/review/2026-12-23-task-tracker.json'] }),
    readyTask('EDITOR', { resources: [], ownedFiles: ['docs/review/2026-12-23-task-tracker.json, handoffs/EDITOR.md'] }),
    readyTask('OTHER', { resources: [], ownedFiles: ['handoffs/OTHER.md'] }),
  ]);
  assert.equal(acquire(env, 'STEWARD', 'steward', 'plan/rev4.8/STEWARD').status, 0);
  assert.deepEqual(leaseFiles(env), ['tracker.json']);

  const editor = check(env, 'EDITOR');
  assert.equal(editor.status, 2);
  assert.deepEqual(editor.json.requiredLocks, ['tracker']);
  assert.match(blockerText(editor), /exclusive resource conflict: tracker is leased by task STEWARD/);

  const other = check(env, 'OTHER');
  assert.equal(other.status, 0);
  assert.deepEqual(other.json.requiredLocks, []);
});

test('file ownership overlap REFUSE (exact, directory, wildcard); no overlap ALLOW', (t) => {
  const env = setup(mkTemp(t));
  env.trackerPath = writeTracker(env.dir, [
    v10Done(),
    readyTask('H', { resources: ['prep-tooling'], ownedFiles: ['server/Shared.cs, tests/SharedTests.cs'] }),
    readyTask('C', { resources: ['ocr-prep-eval'], ownedFiles: 'server/Shared.cs' }),
    readyTask('C2', { resources: ['ocr-prep-rules'], ownedFiles: 'server/Other.cs' }),
    readyTask('W', { resources: ['ocr-prep-wild'], ownedFiles: ['server/**'] }),
    readyTask('H2', { resources: ['gpu-model'], ownedFiles: ['server/Deep/File.cs'] }),
  ]);
  assert.equal(acquire(env, 'H', 'l1', 'plan/rev4.8/H').status, 0);
  const overlap = check(env, 'C');
  assert.equal(overlap.status, 2);
  assert.match(blockerText(overlap), /file ownership overlap with active task H/);
  assert.match(blockerText(overlap), /server\/shared\.cs/);

  assert.equal(check(env, 'C2').status, 0);

  assert.equal(acquire(env, 'H2', 'l2', 'plan/rev4.8/H2').status, 0);
  const wildcard = check(env, 'W');
  assert.equal(wildcard.status, 2);
  assert.match(blockerText(wildcard), /file ownership overlap with active task H2/);

  const unit = { ownedFiles: ['server/RuntimeStore.cs', 'web/src/main.jsx', 'tests/GoldSettle.Tests/RealE2EFixture.cs', 'ocr-service/foo/bar.cs', 'docs/review/2026-12-23-task-tracker.json'] };
  assert.deepEqual(mod.requiredLocks(unit), ['core-schema', 'fixture', 'ocr-service', 'tracker', 'ui']);
  assert.deepEqual(mod.extractOwnedPaths({ ownedFiles: 'server/GroupMembers.cs, tests/GoldSettle.Tests/GroupMemberTests.cs, handoffs/C11H.md; docs notes' }), [
    'handoffs/c11h.md',
    'server/groupmembers.cs',
    'tests/goldsettle.tests/groupmembertests.cs',
  ]);
  assert.equal(mod.patternsOverlap('scripts/ocr-corpus/manifest.*', 'scripts/ocr-corpus/manifest.json'), true);
  assert.equal(mod.patternsOverlap('server/**', 'server/deep/x.cs'), true);
  assert.equal(mod.patternsOverlap('server/a.cs', 'server/b.cs'), false);
  assert.equal(mod.patternsOverlap('web/src/main.jsx', 'web/src/main.jsx'), true);
  assert.equal(mod.canonicalResource('ocr-project'), 'ocr-service');
  assert.equal(mod.canonicalResource('tracker-merge'), 'tracker');
});

// ---------- duplicate task / stale / corrupt leases ----------

test('duplicate task REFUSE across lanes/branches; own lease is not a conflict', (t) => {
  const env = setup(mkTemp(t));
  env.trackerPath = writeTracker(env.dir, [
    v10Done(),
    readyTask('T1', { resources: ['fixture', 'ui'], ownedFiles: ['tests/e2e-real/01-x.cjs'] }),
  ]);
  const first = acquire(env, 'T1', 'l1', 'plan/rev4.8/T1');
  assert.equal(first.status, 0);
  assert.deepEqual(leaseFiles(env), ['fixture.json', 'ui.json']);

  const secondLane = acquire(env, 'T1', 'l2', 'plan/rev4.8/T1');
  assert.equal(secondLane.status, 2);
  assert.match(blockerText(secondLane), /duplicate task T1: another lease exists/);
  assert.deepEqual(leaseFiles(env), ['fixture.json', 'ui.json'], 'no partial leases created for the duplicate');

  const otherBranch = acquire(env, 'T1', 'l1', 'other-branch');
  assert.equal(otherBranch.status, 2);
  assert.match(blockerText(otherBranch), /duplicate task T1/);

  const own = check(env, 'T1', ['--lane', 'l1', '--branch', 'plan/rev4.8/T1']);
  assert.equal(own.status, 0);
  assert.equal(own.json.decision, 'ALLOW');
  assert.match(own.json.warnings.join('\n'), /own lease active/);

  const dupCheck = check(env, 'T1', ['--lane', 'l2', '--branch', 'plan/rev4.8/T1']);
  assert.equal(dupCheck.status, 2);
  assert.match(blockerText(dupCheck), /duplicate task T1/);
});

test('stale lease (expired) blocks with explicit recovery requirement; recover-stale clears it', (t) => {
  const env = setup(mkTemp(t));
  env.trackerPath = writeTracker(env.dir, [
    v10Done(),
    readyTask('T1', { resources: ['fixture'], ownedFiles: ['tests/e2e-real/01-x.cjs'] }),
    readyTask('T2', { resources: ['fixture', 'ui'], ownedFiles: ['tests/e2e-real/02-y.cjs'] }),
  ]);
  const acquired = acquire(env, 'T1', 'l1', 'plan/rev4.8/T1', ['--ttl-seconds', '60']);
  assert.equal(acquired.status, 0);

  const stale = check(env, 'T2', [], EXPIRED_VIEW);
  assert.equal(stale.status, 2);
  assert.match(blockerText(stale), /stale lease on fixture held by task T1 lane l1 pid/);
  assert.match(blockerText(stale), /expired at 2026-12-30T12:01:00\.000Z/);
  assert.match(blockerText(stale), /explicit owner\/integration-lane recovery required/);

  const refusedAcquire = acquire(env, 'T2', 'l2', 'plan/rev4.8/T2', ['--ttl-seconds', '60'], EXPIRED_VIEW);
  assert.equal(refusedAcquire.status, 2);
  assert.match(blockerText(refusedAcquire), /stale lease on fixture/);
  assert.deepEqual(leaseFiles(env), ['fixture.json'], 'refused acquire created no partial lease (no ui.json)');

  const status = runJson(['status', '--leases-dir', env.locks, '--now', EXPIRED_VIEW]);
  assert.equal(status.status, 0);
  assert.equal(status.json.leases[0].status, 'stale');
  assert.equal(status.json.leases[0].resource, 'fixture');

  const missingReason = runJson([
    'recover-stale', '--resource', 'fixture', '--actor', 'integration', '--leases-dir', env.locks, '--now', EXPIRED_VIEW,
  ]);
  assert.equal(missingReason.status, 2);
  assert.match(blockerText(missingReason), /recover-stale requires --reason/);

  const recovered = runJson([
    'recover-stale', '--resource', 'fixture', '--actor', 'integration-lane', '--reason', 'owner crashed; lease expired', '--leases-dir', env.locks, '--now', EXPIRED_VIEW,
  ]);
  assert.equal(recovered.status, 0);
  assert.equal(recovered.json.decision, 'ALLOW');
  assert.equal(recovered.json.recovered.actor, 'integration-lane');
  assert.deepEqual(leaseFiles(env), []);
  const log = fs.readFileSync(path.join(env.locks, 'recoveries.jsonl'), 'utf8').trim().split('\n');
  assert.equal(log.length, 1);
  const record = JSON.parse(log[0]);
  assert.equal(record.schema, 'goldsettle-lane-lease-recovery-v1');
  assert.equal(record.resource, 'fixture');
  assert.equal(record.previous.task, 'T1');

  const again = runJson([
    'recover-stale', '--resource', 'fixture', '--actor', 'integration-lane', '--reason', 'duplicate', '--leases-dir', env.locks, '--now', EXPIRED_VIEW,
  ]);
  assert.equal(again.status, 2);
  assert.match(blockerText(again), /no lease file for resource fixture/);

  const after = check(env, 'T2', [], EXPIRED_VIEW);
  assert.equal(after.status, 0);
  assert.equal(after.json.decision, 'ALLOW');
});

test('stale lease (dead pid) blocks; live lease cannot be recovered', (t) => {
  const env = setup(mkTemp(t));
  env.trackerPath = writeTracker(env.dir, [
    v10Done(),
    readyTask('H', { resources: ['fixture'], ownedFiles: ['tests/h.cjs'] }),
    readyTask('T2', { resources: ['fixture'], ownedFiles: ['tests/t.cjs'] }),
  ]);
  writeRawLease(env, 'fixture', { task: 'H', branch: 'plan/rev4.8/H', pid: DEAD_PID });
  const res = check(env, 'T2');
  assert.equal(res.status, 2);
  assert.match(blockerText(res), new RegExp(`pid ${DEAD_PID} is not alive`));
  assert.match(blockerText(res), /stale lease on fixture/);

  const recovered = runJson([
    'recover-stale', '--resource', 'fixture', '--actor', 'integration-lane', '--reason', 'dead pid recovery', '--leases-dir', env.locks, '--now', NOW,
  ]);
  assert.equal(recovered.status, 0);

  assert.equal(acquire(env, 'H', 'l1', 'plan/rev4.8/H').status, 0);
  const liveRecovery = runJson([
    'recover-stale', '--resource', 'fixture', '--actor', 'integration-lane', '--reason', 'not stale', '--leases-dir', env.locks, '--now', NOW,
  ]);
  assert.equal(liveRecovery.status, 2);
  assert.match(blockerText(liveRecovery), /is active .*refusing stale recovery/);
});

test('corrupt lease fails closed for check/acquire; recover-stale needs --allow-corrupt', (t) => {
  const env = setup(mkTemp(t));
  env.trackerPath = writeTracker(env.dir, [v10Done(), readyTask('A', { resources: ['ui'], ownedFiles: ['tests/a.cjs'] })]);
  fs.mkdirSync(env.locks, { recursive: true });
  fs.writeFileSync(path.join(env.locks, 'bogus.json'), '{not valid json');
  const badShape = writeRawLease(env, 'broken', { schema: 'wrong-schema' });

  const res = check(env, 'A');
  assert.equal(res.status, 2);
  assert.match(blockerText(res), /corrupt lease file bogus\.json: invalid JSON/);
  assert.match(blockerText(res), /corrupt lease file broken\.json: schema is "wrong-schema"/);

  const refused = runJson([
    'recover-stale', '--resource', 'bogus', '--actor', 'integration', '--reason', 'cleanup', '--leases-dir', env.locks, '--now', NOW,
  ]);
  assert.equal(refused.status, 2);
  assert.match(blockerText(refused), /is corrupt .*pass --allow-corrupt/);

  const recovered = runJson([
    'recover-stale', '--resource', 'bogus', '--actor', 'integration', '--reason', 'corrupt lease cleanup', '--allow-corrupt', '--leases-dir', env.locks, '--now', NOW,
  ]);
  assert.equal(recovered.status, 0);
  assert.equal(fs.existsSync(path.join(env.locks, 'bogus.json')), false);
  assert.equal(fs.existsSync(badShape), true, 'unrelated corrupt lease untouched');

  const acquired = acquire(env, 'A', 'l1', 'plan/rev4.8/A');
  assert.equal(acquired.status, 2);
  assert.match(blockerText(acquired), /corrupt lease file broken\.json/);
  assert.equal(fs.existsSync(path.join(env.locks, 'ui.json')), false);
});

// ---------- acquire / heartbeat / release lifecycle ----------

test('acquire is idempotent for the same lane/branch; heartbeat extends; release removes only own leases', (t) => {
  const env = setup(mkTemp(t));
  env.trackerPath = writeTracker(env.dir, [
    v10Done(),
    readyTask('T1', { resources: ['fixture'], ownedFiles: ['tests/a.cjs'] }),
    readyTask('T2', { resources: ['fixture'], ownedFiles: ['tests/b.cjs'] }),
  ]);
  const first = acquire(env, 'T1', 'l1', 'plan/rev4.8/T1', ['--ttl-seconds', '600']);
  assert.equal(first.status, 0);
  assert.equal(first.json.acquired.length, 1);
  const leaseBefore = JSON.parse(fs.readFileSync(path.join(env.locks, 'fixture.json'), 'utf8'));
  assert.equal(leaseBefore.expiresAt, '2026-12-30T12:10:00.000Z');
  assert.equal(leaseBefore.schema, 'goldsettle-lane-lease-v1');
  assert.equal(leaseBefore.task, 'T1');
  assert.equal(leaseBefore.lane, 'l1');
  assert.equal(leaseBefore.branch, 'plan/rev4.8/T1');

  const again = acquire(env, 'T1', 'l1', 'plan/rev4.8/T1', ['--ttl-seconds', '600']);
  assert.equal(again.status, 0);
  assert.equal(again.json.refreshed.length, 1);
  assert.equal(again.json.acquired.length, 0);

  const beat = runJson([
    'heartbeat', '--task', 'T1', '--lane', 'l1', '--ttl-seconds', '120', '--pid', String(process.pid),
    '--leases-dir', env.locks, '--now', LATER,
  ]);
  assert.equal(beat.status, 0);
  assert.equal(beat.json.updated.length, 1);
  assert.equal(beat.json.updated[0].expiresAt, '2026-12-30T12:07:00.000Z');
  const leaseAfterBeat = JSON.parse(fs.readFileSync(path.join(env.locks, 'fixture.json'), 'utf8'));
  assert.equal(leaseAfterBeat.heartbeatAt, LATER);
  assert.equal(leaseAfterBeat.acquiredAt, NOW);

  const noLease = runJson(['heartbeat', '--task', 'NOPE', '--leases-dir', env.locks, '--now', LATER]);
  assert.equal(noLease.status, 2);
  assert.match(blockerText(noLease), /no leases held by task NOPE/);

  const wrongLane = runJson(['release', '--task', 'T1', '--lane', 'l2', '--leases-dir', env.locks, '--now', LATER, '--json']);
  assert.equal(wrongLane.status, 0);
  assert.deepEqual(wrongLane.json.released, []);
  assert.deepEqual(leaseFiles(env), ['fixture.json']);

  const released = runJson(['release', '--task', 'T1', '--lane', 'l1', '--leases-dir', env.locks, '--now', LATER, '--json']);
  assert.equal(released.status, 0);
  assert.equal(released.json.released.length, 1);
  assert.deepEqual(leaseFiles(env), []);

  const afterRelease = runJson(['heartbeat', '--task', 'T1', '--leases-dir', env.locks, '--now', LATER]);
  assert.equal(afterRelease.status, 2);

  const idempotent = runJson(['release', '--task', 'T1', '--leases-dir', env.locks, '--now', LATER, '--json']);
  assert.equal(idempotent.status, 0);
  assert.deepEqual(idempotent.json.released, []);

  const t2 = check(env, 'T2', [], LATER);
  assert.equal(t2.status, 0);
  assert.equal(t2.json.decision, 'ALLOW');
});

test('owner heartbeat explicitly refreshes a stale own lease and records a warning', (t) => {
  const env = setup(mkTemp(t));
  env.trackerPath = writeTracker(env.dir, [
    v10Done(),
    readyTask('T1', { resources: ['fixture'], ownedFiles: ['tests/a.cjs'] }),
    readyTask('T2', { resources: ['fixture'], ownedFiles: ['tests/b.cjs'] }),
  ]);
  assert.equal(acquire(env, 'T1', 'l1', 'plan/rev4.8/T1', ['--ttl-seconds', '60']).status, 0);
  const beat = runJson([
    'heartbeat', '--task', 'T1', '--lane', 'l1', '--branch', 'plan/rev4.8/T1', '--ttl-seconds', '3600',
    '--leases-dir', env.locks, '--now', LATER,
  ]);
  assert.equal(beat.status, 0);
  assert.equal(beat.json.updated[0].expiresAt, '2026-12-30T13:05:00.000Z');
  assert.match(beat.json.warnings.join('\n'), /was stale \(expired at/);
  const conflict = check(env, 'T2', [], LATER);
  assert.equal(conflict.status, 2);
  assert.match(blockerText(conflict), /exclusive resource conflict: fixture is leased by task T1/);
});

test('lane limit (max 3) blocks a fourth concurrent task; --max-lanes overrides', (t) => {
  const env = setup(mkTemp(t));
  env.trackerPath = writeTracker(env.dir, [
    v10Done(),
    readyTask('H1', { resources: ['fixture'], ownedFiles: ['tests/a.cjs'] }),
    readyTask('H2', { resources: ['ui'], ownedFiles: ['tests/b.cjs'] }),
    readyTask('H3', { resources: ['core-schema'], ownedFiles: ['tests/c.cjs'] }),
    readyTask('T4', { resources: ['ocr-service'], ownedFiles: ['ocr-service/x.cs'] }),
  ]);
  assert.equal(acquire(env, 'H1', 'l1', 'plan/rev4.8/H1').status, 0);
  assert.equal(acquire(env, 'H2', 'l2', 'plan/rev4.8/H2').status, 0);
  assert.equal(acquire(env, 'H3', 'l3', 'plan/rev4.8/H3').status, 0);

  const limited = check(env, 'T4');
  assert.equal(limited.status, 2);
  assert.match(blockerText(limited), /lane limit reached: 3 active task\(s\) \(H1, H2, H3\) >= max 3/);

  const overridden = check(env, 'T4', ['--max-lanes', '4']);
  assert.equal(overridden.status, 0);
  assert.equal(overridden.json.decision, 'ALLOW');

  const limitedAcquire = acquire(env, 'T4', 'l4', 'plan/rev4.8/T4');
  assert.equal(limitedAcquire.status, 2);
  assert.match(blockerText(limitedAcquire), /lane limit reached/);
});

test('acquire refuses cleanly when blockers exist and writes no leases', (t) => {
  const env = setup(mkTemp(t));
  env.trackerPath = writeTracker(env.dir, [
    v10Done(),
    readyTask('MISSING'),
    readyTask('A', { resources: ['fixture', 'ui'], dependsOn: ['MISSING'] }),
  ]);
  const res = acquire(env, 'A', 'l1', 'plan/rev4.8/A');
  assert.equal(res.status, 2);
  assert.match(blockerText(res), /dependency MISSING is not done/);
  assert.equal(fs.existsSync(env.locks), false, 'no lease directory/leases created on REFUSE');
});

test('usage errors exit 2; --help exits 0; lease dir inside the repository is refused', (t) => {
  const env = setup(mkTemp(t));
  const trackerPath = writeTracker(env.dir, [v10Done()]);

  const help = runCli(['--help']);
  assert.equal(help.status, 0);
  assert.match(help.stdout, /^Usage:/);

  const unknownOption = runCli(['--task', 'V10', '--bogus']);
  assert.equal(unknownOption.status, 2);
  assert.match(unknownOption.stderr, /unknown option --bogus/);

  const unknownCommand = runCli(['frobnicate']);
  assert.equal(unknownCommand.status, 2);
  assert.match(unknownCommand.stderr, /unknown command 'frobnicate'/);

  const badNow = runCli(['--task', 'V10', '--now', 'not-a-date']);
  assert.equal(badNow.status, 2);
  assert.match(badNow.stderr, /invalid --now timestamp/);

  const missingLane = runCli(['acquire', '--task', 'V10', '--branch', 'b', ...common(env, trackerPath)]);
  assert.equal(missingLane.status, 2);
  assert.match(missingLane.stderr, /acquire requires --lane/);

  const missingPid = runCli(['acquire', '--task', 'V10', '--lane', 'l1', '--branch', 'b', ...common(env, trackerPath)]);
  assert.equal(missingPid.status, 2);
  assert.match(missingPid.stderr, /acquire requires --pid/);

  const deadPid = runCli([
    'acquire', '--task', 'V10', '--lane', 'l1', '--branch', 'b', '--pid', String(DEAD_PID), ...common(env, trackerPath),
  ]);
  assert.equal(deadPid.status, 2);
  assert.match(deadPid.stderr, /is not alive; a lease must reference the long-lived lane session process/);

  const missingTask = runCli([...common(env, trackerPath)]);
  assert.equal(missingTask.status, 2);
  assert.match(missingTask.stdout, /missing --task <ID>/);

  const insideRepo = path.join(ROOT, 'v10-locks-should-not-exist');
  const refused = runCli(['--task', 'V10', '--tracker', trackerPath, '--leases-dir', insideRepo, '--repo', env.repo, '--now', NOW]);
  assert.equal(refused.status, 2);
  assert.match(refused.stderr, /refusing lease directory inside the repository/);
  assert.equal(fs.existsSync(insideRepo), false);
});

// ---------- active branch / schema migration in flight ----------

test('active unmerged branch changes overlapping files REFUSE; schema migration in flight REFUSE; merged branch ALLOW', (t) => {
  const probe = spawnSync('git', ['--version'], { encoding: 'utf8', windowsHide: true });
  if (probe.status !== 0) {
    t.skip('git not available on PATH');
    return;
  }
  const dir = mkTemp(t);
  const gitRepo = path.join(dir, 'gitrepo');
  fs.mkdirSync(gitRepo, { recursive: true });
  const git = (args) =>
    spawnSync('git', ['-C', gitRepo, '-c', 'user.name=V10 Test', '-c', 'user.email=v10@example.invalid', '-c', 'core.autocrlf=false', '-c', 'commit.gpgsign=false', ...args], {
      encoding: 'utf8',
      windowsHide: true,
    });
  const must = (args) => {
    const r = git(args);
    assert.equal(r.status, 0, `git ${args.join(' ')} failed: ${r.stderr || r.stdout}`);
    return r;
  };
  must(['init']);
  must(['symbolic-ref', 'HEAD', 'refs/heads/main']);
  fs.mkdirSync(path.join(gitRepo, 'server'), { recursive: true });
  fs.writeFileSync(path.join(gitRepo, 'server', 'Shared.cs'), '// base shared\n');
  fs.writeFileSync(path.join(gitRepo, 'server', 'Other.cs'), '// base other\n');
  fs.writeFileSync(path.join(gitRepo, 'server', 'RuntimeStore.cs'), '// base schema version\n');
  must(['add', '-A']);
  must(['commit', '-m', 'base']);

  must(['checkout', '-b', 'plan/rev4.8/OTHER']);
  fs.writeFileSync(path.join(gitRepo, 'server', 'Shared.cs'), '// other branch edit\n');
  fs.writeFileSync(path.join(gitRepo, 'server', 'RuntimeStore.cs'), '// other branch schema bump\n');
  must(['add', '-A']);
  must(['commit', '-m', 'other branch unmerged work']);
  must(['checkout', 'main']);

  const trackerPath = writeTracker(dir, [
    v10Done(),
    readyTask('A', { resources: ['prep-a'], ownedFiles: ['server/Shared.cs'] }),
    readyTask('B', { resources: ['prep-b'], ownedFiles: ['server/Other.cs'] }),
    readyTask('S', { resources: ['core-schema'], ownedFiles: ['server/Credit.cs'] }),
  ]);
  const base = ['--tracker', trackerPath, '--leases-dir', path.join(dir, 'locks'), '--repo', gitRepo, '--now', NOW];

  const overlapping = runJson(['--task', 'A', ...base]);
  assert.equal(overlapping.status, 2);
  assert.match(blockerText(overlapping), /active branch plan\/rev4\.8\/OTHER has unmerged changes overlapping owned files: server\/shared\.cs/);

  const disjoint = runJson(['--task', 'B', ...base]);
  assert.equal(disjoint.status, 0, blockerText(disjoint));

  const schema = runJson(['--task', 'S', ...base]);
  assert.equal(schema.status, 2);
  assert.match(blockerText(schema), /schema migration in flight on branch plan\/rev4\.8\/OTHER: server\/runtimestore\.cs/);

  must(['checkout', 'main']);
  must(['merge', '--no-ff', 'plan/rev4.8/OTHER', '-m', 'merge other']);
  must(['checkout', 'main']);

  const afterMergeA = runJson(['--task', 'A', ...base]);
  assert.equal(afterMergeA.status, 0, blockerText(afterMergeA));
  const afterMergeS = runJson(['--task', 'S', ...base]);
  assert.equal(afterMergeS.status, 0, blockerText(afterMergeS));
});

// ---------- real tracker fixture state (read-only) ----------

test('real approved tracker: C11G is REFUSE (already done; independent of V10-MERGED state)', (t) => {
  const env = setup(mkTemp(t));
  const res = runJson(['--task', 'C11G', '--leases-dir', env.locks, '--repo', env.repo, '--now', NOW]);
  assert.equal(res.status, 2);
  assert.equal(res.json.decision, 'REFUSE');
  assert.match(blockerText(res), /task C11G is not ready for start: already done \(completed\)/);
  // V10-MERGED checkpoint state depends on the live tracker closure of V10; it is covered by the
  // synthetic checkpoint tests above and must not be asserted against the live tracker state here.
  assert.ok(Array.isArray(res.json.checkpoints) && res.json.checkpoints.some((c) => c.id === 'V10-MERGED'));
});
