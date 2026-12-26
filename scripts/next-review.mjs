// Post-MVP (review workstream) task selector — reads the authoritative review tracker.
// The MVP selector is scripts/next.mjs (progress.json, 32/32 frozen); do not use it for post-MVP selection.
// Usage: node scripts/next-review.mjs [--json]
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { resolve } from 'node:path';
import assert from 'node:assert/strict';

const root = fileURLToPath(new URL('../', import.meta.url));
const trackerPath = resolve(root, 'docs/review/2026-12-23-task-tracker.json');
const tracker = JSON.parse(readFileSync(trackerPath, 'utf8'));

const tasks = tracker.tasks;
assert(Array.isArray(tasks) && tasks.length > 0, 'Tracker has no tasks.');
assert(Array.isArray(tracker.order) && tracker.order.length > 0, 'Tracker has no order array.');

const STATUSES = new Set(['done', 'ready', 'blocked-owner', 'blocked-prereq', 'blocked-external', 'deferred']);
const byId = new Map();
for (const t of tasks) {
  assert(typeof t.id === 'string' && t.id && !byId.has(t.id), 'Invalid or duplicate task id: ' + t.id);
  assert(STATUSES.has(t.status), `Invalid status for ${t.id}: ${t.status}`);
  assert(Array.isArray(t.dependsOn), `Missing dependsOn for ${t.id}`);
  byId.set(t.id, t);
}
assert.equal(new Set(tracker.order).size, tracker.order.length, 'Duplicate ids in order.');
assert.equal(tracker.order.length, tasks.length, `order (${tracker.order.length}) and tasks (${tasks.length}) differ.`);
for (const id of tracker.order) assert(byId.has(id), 'order references unknown task ' + id);
for (const t of tasks) {
  for (const d of t.dependsOn) assert(byId.has(d), `Task ${t.id} depends on unknown ${d}`);
  assert(!t.dependsOn.includes(t.id), `Task ${t.id} depends on itself`);
}

// cycle check (DFS)
{
  const state = new Map();
  const visit = (id, stack) => {
    if (state.get(id) === 2) return;
    assert.notEqual(state.get(id), 1, 'Dependency cycle: ' + [...stack, id].join(' -> '));
    state.set(id, 1);
    for (const d of byId.get(id).dependsOn) visit(d, [...stack, id]);
    state.set(id, 2);
  };
  for (const id of tracker.order) visit(id, []);
}

const counts = {};
for (const t of tasks) counts[t.status] = (counts[t.status] || 0) + 1;
const done = new Set(tasks.filter((t) => t.status === 'done').map((t) => t.id));
const depsDone = (t) => t.dependsOn.every((d) => done.has(d));

// A ready task is selectable only when its dependencies are done and the revision that requires approval is approved.
const approval = tracker.revisionApproval || { revision: tracker.revision, approved: true, requiredFor: [] };
const approvalBlocked = (t) => approval.approved === false && Array.isArray(approval.requiredFor) && approval.requiredFor.includes(t.id);
const selectable = (t) => t.status === 'ready' && depsDone(t) && !approvalBlocked(t);

const eligible = tracker.order.map((id) => byId.get(id)).filter(selectable);
const next = eligible[0] || null;

const notReady = tracker.order
  .map((id) => byId.get(id))
  .filter((t) => ['blocked-owner', 'blocked-prereq', 'blocked-external'].includes(t.status))
  .map((t) => ({ id: t.id, status: t.status, dependsOn: t.dependsOn }));

if (process.argv.includes('--json')) {
  console.log(JSON.stringify({
    revision: tracker.revision,
    updated: tracker.updated,
    planApproved: tracker.planApproved,
    revisionApproval: approval,
    counts,
    eligible: eligible.map((t) => t.id),
    next: next ? next.id : null,
    blockedOwner: tasks.filter((t) => t.status === 'blocked-owner').map((t) => t.id),
    deferred: tasks.filter((t) => t.status === 'deferred').map((t) => t.id),
    order: tracker.order,
  }, null, 2));
} else {
  console.log(`Review tracker revision ${tracker.revision} (${tracker.updated}) — ${tasks.length} tasks`);
  console.log('Counts: ' + Object.entries(counts).sort().map(([k, v]) => `${k}=${v}`).join(', '));
  console.log(`Plan approval: planApproved=${tracker.planApproved}; revision ${approval.revision} approved=${approval.approved}` +
    (approval.approved === false ? ` (requiredFor: ${(approval.requiredFor || []).join(', ')})` : ''));
  console.log('Eligible (ready, deps done, approval ok): ' + (eligible.length ? eligible.map((t) => t.id).join(', ') : 'none'));
  console.log('Next eligible task: ' + (next ? next.id : 'none — stop or wait for owner approval'));
  console.log('blocked-owner: ' + (tasks.filter((t) => t.status === 'blocked-owner').map((t) => t.id).join(', ') || 'none'));
  console.log('deferred: ' + (tasks.filter((t) => t.status === 'deferred').map((t) => t.id).join(', ') || 'none'));
  console.log('NOTE: this is the review-workstream selector. scripts/next.mjs + progress.json are the frozen MVP selector only.');
}
