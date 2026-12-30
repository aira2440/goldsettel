#!/usr/bin/env node
// V10 — concurrency safety gate: runtime checker CLI + exclusive lease registry.
// Revision 4.8 (APPROVED 2026-12-30, OWNER-DECISIONS §AA); card V10 (preparatory, tooling only).
//
// Mandatory runtime preflight before any GoldSettle task starts:
//   node scripts/concurrency-check.mjs --task <ID>
// It reads the authoritative tracker (status, dependsOn, gate evidence, parallel metadata),
// the lease registry outside the repository (%TEMP%/gs-lane-locks/<resource>.json) and the
// active branches/worktrees of the repository, then prints ALLOW or REFUSE with every
// blocker and exits 0 (ALLOW) or 2 (REFUSE). Any uncertainty, unknown task/dependency,
// corrupt or stale lease, missing evidence or failed safety probe fails closed (REFUSE).
//
// Lease commands (atomic one-holder-per-resource leases; never auto-steal a stale lease):
//   acquire        check + acquire leases for the task's required resources (atomic wx)
//   heartbeat      extend own lease expiry (explicit owner refresh; updates pid/heartbeat)
//   release        remove only the leases owned by this task (and lane/branch filters)
//   recover-stale  explicit owner/integration-lane recovery of an expired/dead-pid lease
//   status         list leases with active/stale/corrupt state
//
// Usage:
//   node scripts/concurrency-check.mjs --task <ID> [--json] [--lane <lane>] [--branch <branch>]
//   node scripts/concurrency-check.mjs acquire --task <ID> --lane <lane> --branch <branch> [--pid <n>] [--ttl-seconds <n>]
//   node scripts/concurrency-check.mjs heartbeat --task <ID> [--lane <lane>] [--branch <branch>] [--pid <n>] [--ttl-seconds <n>]
//   node scripts/concurrency-check.mjs release --task <ID> [--lane <lane>] [--branch <branch>]
//   node scripts/concurrency-check.mjs recover-stale --resource <resource> --actor <who> --reason <why> [--allow-corrupt]
//   node scripts/concurrency-check.mjs status
//
// Common options:
//   --tracker <path>     tracker JSON (default: docs/review/2026-12-23-task-tracker.json)
//   --leases-dir <dir>   lease directory (default: GOLDSETTLE_LANE_LOCKS_DIR or <OS temp>/gs-lane-locks)
//   --repo <dir>         repository/worktree used for active-branch checks (default: script repo root)
//   --now <ISO time>     clock override for deterministic expiry/heartbeat evaluation
//   --max-lanes <n>      override parallelPlan.maxLanes (default: tracker value, else 3)
//   --skip-branches      skip the git active-branch check (recorded as a warning)
//   --json               machine-readable JSON on stdout (nothing else on stdout)
//   --help               usage
//
// Exit codes: ALLOW / successful lease command = 0; REFUSE / usage or configuration error = 2.
// Leases are never written inside the repository. No network, no database, no product code.
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const SCRIPT_PATH = fileURLToPath(import.meta.url);
const REPO_ROOT = path.resolve(path.dirname(SCRIPT_PATH), '..');
const DEFAULT_TRACKER_RELATIVE = 'docs/review/2026-12-23-task-tracker.json';
const LEASE_SCHEMA = 'goldsettle-lane-lease-v1';
const RECOVERY_SCHEMA = 'goldsettle-lane-lease-recovery-v1';
const CHECK_SCHEMA = 'goldsettle-concurrency-check-v1';
const DEFAULT_TTL_SECONDS = 3600;
const DEFAULT_MAX_LANES = 3;
const GATE_IDS = ['G0', 'G1', 'G2', 'G3', 'G4', 'G5', 'G6', 'G7'];
const SCHEMA_FILES = ['server/runtimestore.cs', 'server/transactionalstore.cs', 'server/authorization.cs'];

// Resource aliases used by the plan (§4.2/§4.3) normalized to the tracker's canonical lock names.
const RESOURCE_ALIASES = new Map([
  ['ocr-project', 'ocr-service'],
  ['tracker-merge', 'tracker'],
]);

// Locks implied by owned files even when a card's `resources` array omits them (plan §4.3).
const IMPLICIT_LOCKS = [
  {
    resource: 'tracker',
    match: (p) =>
      p === 'docs/review/2026-12-23-task-tracker.json' ||
      p === 'docs/review/mockup-b/progress.json' ||
      p === 'docs/review/discovery-v0.9/progress.json' ||
      p === 'progress.json',
  },
  {
    resource: 'core-schema',
    match: (p) =>
      [
        'server/program.cs',
        'server/pilot.cs',
        'server/runtimestore.cs',
        'server/transactionalstore.cs',
        'server/authorization.cs',
        'server/allocations.cs',
      ].includes(p),
  },
  {
    resource: 'ui',
    match: (p) => p === 'web/src/main.jsx' || p === 'web/src/style.css',
  },
  {
    resource: 'fixture',
    match: (p) =>
      [
        'tests/goldsettle.tests/reale2efixture.cs',
        'tests/e2e-real/lib/harness.cjs',
        'tests/e2e-real/run-round.cjs',
        'tests/e2e-real/lib/manifest.cjs',
        'tests/e2e-real/lib/fixtures.cjs',
      ].includes(p) || p.startsWith('tests/e2e/lib/'),
  },
  {
    resource: 'ocr-service',
    match: (p) => p === 'ocr-service' || p.startsWith('ocr-service/'),
  },
];

// Integration checkpoints that must be reached before a task may start (plan §4.2, §5.2, §8).
// "Required checkpoint reached" means every satisfying task is done with complete G0–G7 evidence.
const CHECKPOINTS = [
  {
    id: 'V10-MERGED',
    description: 'V10 concurrency checker merged and verified; no parallel development before V10 (owner condition 2026-12-30 §AA)',
    satisfiedBy: ['V10'],
    appliesTo: (task) => task.id !== 'V10',
  },
  {
    id: 'E07-MERGED',
    description: 'W3/W4 OCR work starts only after E07 merged with verified evidence (plan §5.2 W3)',
    satisfiedBy: ['E07'],
    appliesTo: (task) => (task.wave === 'W3' || task.wave === 'W4') && task.preparatory !== true,
  },
];

const COMMANDS = new Set(['check', 'acquire', 'heartbeat', 'release', 'recover-stale', 'status']);
const FLAG_SPECS = new Map([
  ['task', { value: true }],
  ['tracker', { value: true }],
  ['leases-dir', { value: true }],
  ['repo', { value: true }],
  ['lane', { value: true }],
  ['branch', { value: true }],
  ['pid', { value: true, integer: true }],
  ['ttl-seconds', { value: true, integer: true }],
  ['max-lanes', { value: true, integer: true }],
  ['now', { value: true }],
  ['resource', { value: true }],
  ['actor', { value: true }],
  ['reason', { value: true }],
  ['json', { value: false }],
  ['allow-corrupt', { value: false }],
  ['skip-branches', { value: false }],
  ['help', { value: false }],
]);

class CliError extends Error {
  constructor(message) {
    super(message);
    this.name = 'CliError';
    this.exitCode = 2;
  }
}

function usage() {
  return [
    'Usage:',
    '  node scripts/concurrency-check.mjs --task <ID> [--json] [--lane <lane>] [--branch <branch>]',
    '  node scripts/concurrency-check.mjs acquire --task <ID> --lane <lane> --branch <branch> [--pid <n>] [--ttl-seconds <n>]',
    '  node scripts/concurrency-check.mjs heartbeat --task <ID> [--lane <lane>] [--branch <branch>] [--pid <n>] [--ttl-seconds <n>]',
    '  node scripts/concurrency-check.mjs release --task <ID> [--lane <lane>] [--branch <branch>]',
    '  node scripts/concurrency-check.mjs recover-stale --resource <resource> --actor <who> --reason <why> [--allow-corrupt]',
    '  node scripts/concurrency-check.mjs status',
    '',
    'Common options: --tracker <path> --leases-dir <dir> --repo <dir> --now <ISO> --max-lanes <n> --skip-branches --json',
    'Lease dir defaults to GOLDSETTLE_LANE_LOCKS_DIR or <OS temp>/gs-lane-locks (never inside the repository).',
    'Exit codes: ALLOW / ok = 0; REFUSE / error = 2.',
  ].join('\n');
}

// ---------- argument parsing ----------

function parseArgv(argv) {
  const flags = {};
  const positional = [];
  for (let i = 0; i < argv.length; i++) {
    const arg = argv[i];
    if (arg === '-h') {
      flags.help = true;
      continue;
    }
    if (arg !== '--' && arg.startsWith('--')) {
      let name = arg.slice(2);
      let inline = null;
      const eq = name.indexOf('=');
      if (eq >= 0) {
        inline = name.slice(eq + 1);
        name = name.slice(0, eq);
      }
      const spec = FLAG_SPECS.get(name);
      if (!spec) throw new CliError(`unknown option --${name}`);
      if (!spec.value) {
        if (inline !== null) throw new CliError(`option --${name} takes no value`);
        flags[name] = true;
        continue;
      }
      let value = inline;
      if (value === null) {
        if (i + 1 >= argv.length) throw new CliError(`option --${name} requires a value`);
        value = argv[++i];
      }
      if (spec.integer) {
        if (!/^[0-9]+$/.test(value)) throw new CliError(`option --${name} requires a non-negative integer`);
        value = Number(value);
      }
      flags[name] = value;
    } else {
      positional.push(arg);
    }
  }
  let command = 'check';
  if (positional.length > 0) {
    if (!COMMANDS.has(positional[0])) throw new CliError(`unknown command '${positional[0]}'`);
    command = positional[0];
    if (positional.length > 1) throw new CliError(`unexpected argument '${positional[1]}'`);
  }
  if (flags.help) return { command, flags };
  if (flags.pid !== undefined && flags.pid < 1) throw new CliError('--pid must be a positive integer');
  if (flags['ttl-seconds'] !== undefined && flags['ttl-seconds'] < 1) throw new CliError('--ttl-seconds must be a positive integer');
  if (flags['max-lanes'] !== undefined && flags['max-lanes'] < 1) throw new CliError('--max-lanes must be a positive integer');
  if (flags.now !== undefined && Number.isNaN(Date.parse(flags.now))) throw new CliError(`invalid --now timestamp '${flags.now}'`);
  return { command, flags };
}

// ---------- path / ownership helpers ----------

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

function normalizePathPattern(p) {
  return String(p).replace(/\\/g, '/').replace(/^\.\//, '').replace(/\/+$/, '').toLowerCase();
}

function globToRegExp(pattern) {
  const p = normalizePathPattern(pattern);
  let out = '^';
  for (let i = 0; i < p.length; i++) {
    const c = p[i];
    if (c === '*') {
      if (p[i + 1] === '*') {
        i++;
        if (p[i + 1] === '/') {
          i++;
          out += '(?:.*/)?';
        } else {
          out += '.*';
        }
      } else {
        out += '[^/]*';
      }
    } else if (c === '?') {
      out += '[^/]';
    } else {
      out += c.replace(/[.+^${}()|[\]\\]/g, '\\$&');
    }
  }
  return new RegExp(out + '$');
}

function concreteSample(pattern) {
  return normalizePathPattern(pattern).replace(/\*\*/g, 'x').replace(/\*/g, 'x').replace(/\?/g, 'x');
}

function patternMatchesPath(pattern, file) {
  const np = normalizePathPattern(pattern);
  const nf = normalizePathPattern(file);
  if (!np || !nf) return false;
  if (/[*?]/.test(np)) return globToRegExp(np).test(nf);
  return nf === np || nf.startsWith(np + '/') || np.startsWith(nf + '/');
}

function patternsOverlap(a, b) {
  const na = normalizePathPattern(a);
  const nb = normalizePathPattern(b);
  if (!na || !nb) return false;
  const wa = /[*?]/.test(na);
  const wb = /[*?]/.test(nb);
  if (!wa && !wb) return na === nb || na.startsWith(nb + '/') || nb.startsWith(na + '/');
  if (wa && globToRegExp(na).test(concreteSample(nb))) return true;
  if (wb && globToRegExp(nb).test(concreteSample(na))) return true;
  return false;
}

function rawOwnedText(task) {
  const of = task && task.ownedFiles;
  if (Array.isArray(of)) return of.filter((x) => typeof x === 'string').join('\n');
  return typeof of === 'string' ? of : '';
}

const PATH_TOKEN_RE = /(?:^|[\s(,;])((?:[A-Za-z0-9_.\-*]+\/)+[A-Za-z0-9_.\-*\/]*)/g;

function extractOwnedPaths(task) {
  const text = rawOwnedText(task);
  const paths = new Set();
  let match;
  PATH_TOKEN_RE.lastIndex = 0;
  while ((match = PATH_TOKEN_RE.exec(text)) !== null) {
    const p = normalizePathPattern(match[1]).replace(/[.,;:]+$/, '');
    if (p && p.includes('/')) paths.add(p);
  }
  return [...paths].sort();
}

function canonicalResource(resource) {
  const r = String(resource || '').trim();
  return RESOURCE_ALIASES.get(r) || r;
}

function requiredLocks(task) {
  const locks = new Set();
  for (const r of Array.isArray(task.resources) ? task.resources : []) {
    if (typeof r === 'string' && r.trim()) locks.add(r.trim());
  }
  for (const p of extractOwnedPaths(task)) {
    for (const rule of IMPLICIT_LOCKS) {
      if (rule.match(p)) locks.add(rule.resource);
    }
  }
  return [...locks].sort();
}

function overlapPathSets(a, b) {
  const overlaps = new Set();
  for (const pa of a) {
    for (const pb of b) {
      if (patternsOverlap(pa, pb)) {
        overlaps.add(pa === pb ? pa : `${pa} <-> ${pb}`);
      }
    }
  }
  return [...overlaps].sort();
}

// ---------- tracker helpers ----------

function loadTracker(trackerPath) {
  let raw;
  try {
    raw = fs.readFileSync(trackerPath, 'utf8');
  } catch (e) {
    throw new CliError(`tracker unreadable: ${trackerPath} (${e.code || e.message})`);
  }
  let tracker;
  try {
    tracker = JSON.parse(raw);
  } catch (e) {
    throw new CliError(`tracker is not valid JSON: ${e.message}`);
  }
  if (!tracker || !Array.isArray(tracker.tasks) || !Array.isArray(tracker.order)) {
    throw new CliError('tracker missing tasks/order arrays');
  }
  const byId = new Map();
  for (const t of tracker.tasks) {
    if (!t || typeof t.id !== 'string' || !t.id) throw new CliError('tracker has a task without id');
    if (byId.has(t.id)) throw new CliError(`tracker has duplicate task id ${t.id}`);
    byId.set(t.id, t);
  }
  return { tracker, byId };
}

function gateEvidenceProblem(task) {
  if (!task.gates || typeof task.gates !== 'object') return 'gates missing';
  for (const id of GATE_IDS) {
    const gate = task.gates[id];
    if (!gate || typeof gate !== 'object') return `${id} missing`;
    if (!['pass', 'n/a'].includes(gate.status)) return `${id} status ${gate.status || 'empty'}`;
    if (typeof gate.evidence !== 'string' || !gate.evidence.trim()) return `${id} evidence empty`;
  }
  return null;
}

function hasCompleteEvidence(task) {
  const problem = gateEvidenceProblem(task);
  if (problem) return { ok: false, reason: problem };
  if (typeof task.commitSha !== 'string' || !task.commitSha.trim()) return { ok: false, reason: 'commitSha missing' };
  return { ok: true };
}

// ---------- lease registry ----------

function defaultLeasesDir() {
  const env = process.env.GOLDSETTLE_LANE_LOCKS_DIR;
  return env && env.trim() ? path.resolve(env.trim()) : path.join(os.tmpdir(), 'gs-lane-locks');
}

function safeResourceName(resource) {
  return String(resource).replace(/[^A-Za-z0-9._-]/g, '-');
}

function leasePathFor(leasesDir, resource) {
  return path.join(leasesDir, safeResourceName(resource) + '.json');
}

function isPidAlive(pid) {
  if (!Number.isInteger(pid) || pid <= 0) return false;
  try {
    process.kill(pid, 0);
    return true;
  } catch (error) {
    return Boolean(error && error.code === 'EPERM');
  }
}

function leaseShapeProblem(lease) {
  if (!lease || typeof lease !== 'object' || Array.isArray(lease)) return 'lease is not an object';
  if (lease.schema !== LEASE_SCHEMA) return `schema is ${JSON.stringify(lease.schema)} (expected ${LEASE_SCHEMA})`;
  for (const field of ['resource', 'task', 'lane', 'branch']) {
    if (typeof lease[field] !== 'string' || !lease[field].trim()) return `${field} missing`;
  }
  if (!Number.isInteger(lease.pid) || lease.pid <= 0) return 'pid missing or invalid';
  for (const field of ['acquiredAt', 'heartbeatAt', 'expiresAt']) {
    if (typeof lease[field] !== 'string' || Number.isNaN(Date.parse(lease[field]))) return `${field} missing or invalid`;
  }
  if (!Number.isInteger(lease.ttlSeconds) || lease.ttlSeconds <= 0) return 'ttlSeconds missing or invalid';
  return null;
}

function readLeaseEntries(leasesDir) {
  if (!fs.existsSync(leasesDir)) return [];
  const entries = [];
  for (const dirent of fs.readdirSync(leasesDir, { withFileTypes: true })) {
    if (!dirent.isFile() || !dirent.name.toLowerCase().endsWith('.json')) continue;
    const filePath = path.join(leasesDir, dirent.name);
    let raw;
    try {
      raw = fs.readFileSync(filePath, 'utf8');
    } catch (e) {
      entries.push({ name: dirent.name, path: filePath, error: `unreadable (${e.code || e.message})` });
      continue;
    }
    let lease;
    try {
      lease = JSON.parse(raw);
    } catch (e) {
      entries.push({ name: dirent.name, path: filePath, error: `invalid JSON (${e.message})` });
      continue;
    }
    const problem = leaseShapeProblem(lease);
    if (problem) {
      entries.push({ name: dirent.name, path: filePath, lease: lease && typeof lease === 'object' ? lease : null, error: problem });
      continue;
    }
    entries.push({ name: dirent.name, path: filePath, lease });
  }
  entries.sort((a, b) => a.name.localeCompare(b.name));
  return entries;
}

function annotateLeaseEntry(entry, now) {
  if (entry.error) {
    return {
      ...entry,
      corrupt: true,
      stale: false,
      status: 'corrupt',
      staleReasons: [`corrupt lease file ${entry.name}: ${entry.error}`],
    };
  }
  const expiresMs = Date.parse(entry.lease.expiresAt);
  const expired = now.getTime() >= expiresMs;
  const pidAlive = isPidAlive(entry.lease.pid);
  const staleReasons = [];
  if (expired) staleReasons.push(`expired at ${entry.lease.expiresAt}`);
  if (!pidAlive) staleReasons.push(`pid ${entry.lease.pid} is not alive`);
  const stale = expired || !pidAlive;
  return { ...entry, corrupt: false, expired, pidAlive, stale, staleReasons, status: stale ? 'stale' : 'active' };
}

function loadLeaseState(leasesDir, now) {
  return readLeaseEntries(leasesDir).map((entry) => annotateLeaseEntry(entry, now));
}

function leaseSummary(entry) {
  if (entry.corrupt) {
    return { file: entry.name, status: 'corrupt', stale: false, error: entry.error };
  }
  return {
    file: entry.name,
    status: entry.status,
    stale: entry.stale,
    staleReasons: entry.staleReasons,
    resource: entry.lease.resource,
    task: entry.lease.task,
    lane: entry.lease.lane,
    branch: entry.lease.branch,
    pid: entry.lease.pid,
    acquiredAt: entry.lease.acquiredAt,
    heartbeatAt: entry.lease.heartbeatAt,
    expiresAt: entry.lease.expiresAt,
    ttlSeconds: entry.lease.ttlSeconds,
  };
}

function isSelfLease(lease, taskId, lane, branch) {
  if (lease.task !== taskId) return false;
  if (lane !== null && lease.lane !== lane) return false;
  if (branch !== null && lease.branch !== branch) return false;
  return true;
}

function isDuplicateTaskLease(lease, taskId, lane, branch) {
  if (lease.task !== taskId) return false;
  return !isSelfLease(lease, taskId, lane, branch);
}

// ---------- git active-branch inspection ----------

function execGitSafe(repo, args) {
  if (!repo || !fs.existsSync(repo)) return { status: 1, stdout: '', stderr: `repository path missing: ${repo}` };
  const result = spawnSync('git', ['-C', repo, ...args], {
    encoding: 'utf8',
    windowsHide: true,
    timeout: 20000,
  });
  if (result.error) return { status: 1, stdout: '', stderr: result.error.message };
  return { status: result.status, stdout: result.stdout || '', stderr: result.stderr || '' };
}

function detectGit(repo) {
  if (!fs.existsSync(repo)) {
    return { isRepo: false, currentBranch: null, note: `repository path missing: ${repo}; active-branch overlap check skipped`, failed: false };
  }
  const probe = execGitSafe(repo, ['rev-parse', '--git-dir']);
  if (probe.status !== 0) {
    const hasGitMarker = fs.existsSync(path.join(repo, '.git'));
    return {
      isRepo: false,
      currentBranch: null,
      note: hasGitMarker
        ? null
        : 'not a git repository; active-branch overlap check skipped',
      failed: hasGitMarker,
      failure: hasGitMarker ? `git branch check failed: ${(probe.stderr || 'git rev-parse failed').trim()}` : null,
    };
  }
  const branch = execGitSafe(repo, ['rev-parse', '--abbrev-ref', 'HEAD']);
  return {
    isRepo: true,
    currentBranch: branch.status === 0 ? branch.stdout.trim() : null,
    note: null,
    failed: false,
  };
}

function inspectActiveBranches(repo, gitInfo, task, taskId, locks, ownBranch, skipBranches) {
  const out = { checked: false, blockers: [], warnings: [] };
  if (skipBranches) {
    out.warnings.push('active-branch overlap check skipped (--skip-branches)');
    return out;
  }
  if (gitInfo.failed) {
    out.blockers.push(gitInfo.failure);
    return out;
  }
  if (!gitInfo.isRepo) {
    if (gitInfo.note) out.warnings.push(gitInfo.note);
    return out;
  }
  out.checked = true;
  let base = null;
  for (const candidate of ['origin/main', 'main']) {
    const verify = execGitSafe(repo, ['rev-parse', '--verify', '--quiet', `${candidate}^{commit}`]);
    if (verify.status === 0) {
      base = candidate;
      break;
    }
  }
  if (!base) {
    out.warnings.push('no main/origin-main branch found; active-branch overlap check skipped');
    return out;
  }
  const list = execGitSafe(repo, ['for-each-ref', '--format=%(refname:short)', 'refs/heads/plan/rev4.8/', 'refs/heads/worktree-']);
  if (list.status !== 0) {
    out.blockers.push(`git branch listing failed: ${(list.stderr || 'for-each-ref failed').trim()}`);
    return out;
  }
  const branches = list.stdout
    .split(/\r?\n/)
    .map((s) => s.trim())
    .filter(Boolean);
  const owned = extractOwnedPaths(task);
  const touchesSchema =
    locks.includes('core-schema') || owned.some((p) => SCHEMA_FILES.some((s) => p === s || patternMatchesPath(p, s)));
  for (const branch of branches) {
    if (branch === ownBranch) continue;
    if (branch === `plan/rev4.8/${taskId}`) continue;
    const ancestor = execGitSafe(repo, ['merge-base', '--is-ancestor', branch, base]);
    if (ancestor.status === 0) continue;
    if (ancestor.status !== 1) {
      out.warnings.push(`git merge-base check failed for branch ${branch}; skipped`);
      continue;
    }
    const diff = execGitSafe(repo, ['diff', '--name-only', `${base}...${branch}`]);
    if (diff.status !== 0) {
      out.warnings.push(`git diff failed for branch ${branch}; skipped`);
      continue;
    }
    const files = diff.stdout
      .split(/\r?\n/)
      .map((s) => normalizePathPattern(s.trim()))
      .filter(Boolean);
    const overlappingFiles = new Set();
    for (const p of owned) {
      for (const f of files) {
        if (patternMatchesPath(p, f)) overlappingFiles.add(f);
      }
    }
    if (overlappingFiles.size > 0) {
      out.blockers.push(
        `active branch ${branch} has unmerged changes overlapping owned files: ${[...overlappingFiles].sort().slice(0, 8).join(', ')}`
      );
    }
    if (touchesSchema) {
      const schemaHits = files.filter((f) => SCHEMA_FILES.includes(f));
      if (schemaHits.length > 0) {
        out.blockers.push(`schema migration in flight on branch ${branch}: ${[...new Set(schemaHits)].join(', ')}`);
      }
    }
  }
  return out;
}

// ---------- core evaluation (the check) ----------

function evaluateTask(options) {
  const {
    trackerPath,
    leasesDir,
    repo,
    taskId,
    lane = null,
    branch = null,
    now,
    maxLanes: maxLanesOption = null,
    skipBranches = false,
  } = options;

  const blockers = [];
  const warnings = [];
  const activeLeases = [];
  const result = {
    schema: CHECK_SCHEMA,
    decision: 'REFUSE',
    task: taskId ?? null,
    taskStatus: null,
    wave: null,
    parallelClass: null,
    resources: [],
    requiredLocks: [],
    ownedPaths: [],
    checkpoints: [],
    blockers,
    warnings,
    activeLeases,
    leasesDir,
    tracker: trackerPath,
    repo,
    lane,
    branch,
    now: now.toISOString(),
  };

  let tracker;
  let byId;
  try {
    ({ tracker, byId } = loadTracker(trackerPath));
  } catch (e) {
    blockers.push(e.message);
    return result;
  }

  if (tracker.planApproved !== true) blockers.push('plan is not approved (tracker.planApproved !== true)');
  if (!taskId) blockers.push('missing --task <ID>');
  const task = taskId ? byId.get(taskId) : null;
  if (taskId && !task) {
    blockers.push(`unknown task ${taskId} (not in tracker)`);
    return result;
  }
  if (!task) return result;

  result.taskStatus = task.status;
  result.wave = task.wave ?? null;
  result.parallelClass = task.parallelClass ?? null;
  result.resources = Array.isArray(task.resources) ? task.resources : [];

  const approval = tracker.revisionApproval;
  if (
    approval &&
    approval.approved === false &&
    Array.isArray(approval.requiredFor) &&
    approval.requiredFor.includes(taskId)
  ) {
    blockers.push(`revision ${approval.revision || tracker.revision} is not approved for task ${taskId}`);
  }

  if (task.status !== 'ready') {
    const label = task.status === 'done' ? 'already done (completed)' : `status is ${task.status}`;
    blockers.push(`task ${taskId} is not ready for start: ${label}`);
  }

  const deps = Array.isArray(task.dependsOn) ? task.dependsOn : [];
  for (const depId of deps) {
    const dep = byId.get(depId);
    if (!dep) {
      blockers.push(`dependency ${depId} is unknown in tracker`);
      continue;
    }
    if (dep.status !== 'done') {
      blockers.push(`dependency ${depId} is not done (status ${dep.status})`);
      continue;
    }
    const evidence = hasCompleteEvidence(dep);
    if (!evidence.ok) {
      blockers.push(`dependency ${depId} is done without complete gate evidence (${evidence.reason})`);
    }
  }

  for (const checkpoint of CHECKPOINTS) {
    if (!checkpoint.appliesTo(task)) continue;
    const missing = [];
    for (const needId of checkpoint.satisfiedBy) {
      const need = byId.get(needId);
      if (!need) {
        missing.push(`${needId} unknown in tracker`);
        continue;
      }
      if (need.status !== 'done') {
        missing.push(`${needId} status ${need.status}`);
        continue;
      }
      const evidence = hasCompleteEvidence(need);
      if (!evidence.ok) missing.push(`${needId} done without complete gate evidence (${evidence.reason})`);
    }
    const reached = missing.length === 0;
    result.checkpoints.push({ id: checkpoint.id, reached, missing });
    if (!reached) {
      blockers.push(`required checkpoint ${checkpoint.id} not reached (${checkpoint.description}): ${missing.join('; ')}`);
    }
  }

  const locks = requiredLocks(task);
  result.requiredLocks = locks;
  result.ownedPaths = extractOwnedPaths(task);
  const canonicalLocks = new Set(locks.map(canonicalResource));

  const maxLanes =
    Number.isInteger(maxLanesOption) && maxLanesOption > 0
      ? maxLanesOption
      : Number.isInteger(tracker.parallelPlan?.maxLanes) && tracker.parallelPlan.maxLanes > 0
        ? tracker.parallelPlan.maxLanes
        : DEFAULT_MAX_LANES;

  const gitInfo = detectGit(repo);
  const ownBranch = branch || (gitInfo.isRepo ? gitInfo.currentBranch : null);

  const leaseState = loadLeaseState(leasesDir, now);
  const otherActiveTasks = new Set();

  for (const entry of leaseState) {
    if (entry.corrupt) {
      blockers.push(`corrupt lease file ${entry.name}: ${entry.error} (explicit owner/integration-lane recovery required)`);
      continue;
    }
    const lease = entry.lease;
    const holderText = `resource ${lease.resource} held by task ${lease.task} lane ${lease.lane} branch ${lease.branch} pid ${lease.pid}`;
    if (isSelfLease(lease, taskId, lane, ownBranch)) {
      if (entry.stale) {
        warnings.push(`own lease is stale (${holderText}: ${entry.staleReasons.join(', ')}); run heartbeat, release or explicit recover-stale`);
      } else {
        warnings.push(`own lease active (${holderText})`);
      }
      activeLeases.push({ ...leaseSummary(entry), own: true });
      continue;
    }
    if (isDuplicateTaskLease(lease, taskId, lane, ownBranch)) {
      blockers.push(
        `duplicate task ${taskId}: another lease exists (${holderText}${entry.stale ? `; stale: ${entry.staleReasons.join(', ')}` : ''})`
      );
      activeLeases.push({ ...leaseSummary(entry), own: false });
      continue;
    }
    activeLeases.push({ ...leaseSummary(entry), own: false });
    if (entry.stale) {
      blockers.push(
        `stale lease on ${lease.resource} held by task ${lease.task} lane ${lease.lane} pid ${lease.pid} (${entry.staleReasons.join(', ')}); explicit owner/integration-lane recovery required: recover-stale --resource ${lease.resource} --actor <lane> --reason <why>`
      );
      continue;
    }
    otherActiveTasks.add(lease.task);
    if (canonicalLocks.has(canonicalResource(lease.resource))) {
      blockers.push(
        `exclusive resource conflict: ${lease.resource} is leased by task ${lease.task} lane ${lease.lane} branch ${lease.branch} pid ${lease.pid}`
      );
      if (canonicalResource(lease.resource) === 'core-schema') {
        blockers.push(`schema migration in flight: core-schema lease held by task ${lease.task} lane ${lease.lane}`);
      }
    }
    const holderTask = byId.get(lease.task);
    if (!holderTask) {
      blockers.push(`unknown lease holder task ${lease.task} on resource ${lease.resource} (cannot verify file ownership; fail closed)`);
      continue;
    }
    const overlaps = overlapPathSets(result.ownedPaths, extractOwnedPaths(holderTask));
    if (overlaps.length > 0) {
      blockers.push(
        `file ownership overlap with active task ${lease.task} (lane ${lease.lane}, branch ${lease.branch}, resource ${lease.resource}): ${overlaps.slice(0, 8).join(', ')}`
      );
    }
  }

  if (otherActiveTasks.size >= maxLanes) {
    blockers.push(
      `lane limit reached: ${otherActiveTasks.size} active task(s) (${[...otherActiveTasks].sort().join(', ')}) >= max ${maxLanes}`
    );
  }

  const branchResult = inspectActiveBranches(repo, gitInfo, task, taskId, locks, ownBranch, skipBranches);
  for (const blocker of branchResult.blockers) blockers.push(blocker);
  for (const warning of branchResult.warnings) warnings.push(warning);
  result.branchCheck = { checked: branchResult.checked };

  result.decision = blockers.length === 0 ? 'ALLOW' : 'REFUSE';
  return result;
}

// ---------- commands ----------

function printCheckResult(result, json) {
  if (json) {
    console.log(JSON.stringify(result, null, 2));
    return;
  }
  console.log(`${result.decision} task ${result.task ?? '<none>'}`);
  if (result.taskStatus) {
    console.log(
      `  status=${result.taskStatus} wave=${result.wave ?? 'n/a'} class=${result.parallelClass ?? 'n/a'} locks=${result.requiredLocks.join(',') || 'none'}`
    );
  }
  if (result.blockers.length > 0) {
    console.log('Blockers:');
    for (const b of result.blockers) console.log(` - ${b}`);
  }
  if (result.warnings.length > 0) {
    console.log('Warnings:');
    for (const w of result.warnings) console.log(` - ${w}`);
  }
  if (result.checkpoints.length > 0) {
    console.log(
      'Checkpoints: ' + result.checkpoints.map((c) => `${c.id}=${c.reached ? 'reached' : 'missing'}`).join(', ')
    );
  }
  console.log(`Leases dir: ${result.leasesDir}`);
}

function runCheck(options) {
  const result = evaluateTask(options);
  printCheckResult(result, options.json);
  return result.decision === 'ALLOW' ? 0 : 2;
}

function leaseObject({ resource, taskId, lane, branch, pid, now, ttlSeconds, acquiredAt }) {
  return {
    schema: LEASE_SCHEMA,
    resource,
    task: taskId,
    lane,
    branch,
    pid,
    acquiredAt,
    heartbeatAt: now.toISOString(),
    expiresAt: new Date(now.getTime() + ttlSeconds * 1000).toISOString(),
    ttlSeconds,
  };
}

function writeNewLeaseAtomic(filePath, lease) {
  // O_CREAT|O_EXCL: fails if any other process created the file first (one holder per resource).
  let fd;
  try {
    fd = fs.openSync(filePath, 'wx');
  } catch (error) {
    if (error && error.code === 'EEXIST') return false;
    throw error;
  }
  try {
    fs.writeFileSync(fd, JSON.stringify(lease, null, 2) + '\n', 'utf8');
  } finally {
    fs.closeSync(fd);
  }
  return true;
}

function runAcquire(options) {
  const { flags, now, taskId, lane, branch, leasesDir } = options;
  if (!taskId) throw new CliError('acquire requires --task <ID>');
  if (!lane) throw new CliError('acquire requires --lane <lane>');
  if (!branch) throw new CliError('acquire requires --branch <branch>');
  if (flags.pid === undefined) {
    throw new CliError('acquire requires --pid <lane session PID> (long-lived process for this lane)');
  }
  const pid = flags.pid;
  if (!isPidAlive(pid)) {
    throw new CliError(`--pid ${pid} is not alive; a lease must reference the long-lived lane session process`);
  }
  const ttlSeconds = flags['ttl-seconds'] !== undefined ? flags['ttl-seconds'] : DEFAULT_TTL_SECONDS;

  const evaluation = evaluateTask({ ...options, lane, branch });
  if (evaluation.decision !== 'ALLOW') {
    printCheckResult(evaluation, options.json);
    return 2;
  }

  const leaseResources =
    evaluation.requiredLocks.length > 0 ? evaluation.requiredLocks : [`task:${taskId}`];

  fs.mkdirSync(leasesDir, { recursive: true });
  const acquired = [];
  const refreshed = [];
  const createdPaths = [];

  const rollback = () => {
    for (const p of createdPaths) {
      try {
        fs.unlinkSync(p);
      } catch {
        /* best effort rollback of newly created leases only */
      }
    }
  };

  try {
    for (const resource of leaseResources) {
      const targetPath = leasePathFor(leasesDir, resource);
      let existing = null;
      if (fs.existsSync(targetPath)) {
        const entries = readLeaseEntries(leasesDir).filter((e) => path.resolve(e.path) === path.resolve(targetPath));
        const entry = entries[0];
        if (!entry || entry.error) {
          rollback();
          const blockers = [
            ...evaluation.blockers,
            `lease acquisition race: existing lease file ${path.basename(targetPath)} is corrupt (${entry ? entry.error : 'unreadable'}); explicit recovery required`,
          ];
          const refused = { ...evaluation, decision: 'REFUSE', blockers };
          printCheckResult(refused, options.json);
          return 2;
        }
        existing = entry;
        if (!(existing.lease.task === taskId && existing.lease.lane === lane && existing.lease.branch === branch)) {
          rollback();
          const blockers = [
            ...evaluation.blockers,
            `lease acquisition race: ${resource} is already held by task ${existing.lease.task} lane ${existing.lease.lane} branch ${existing.lease.branch}`,
          ];
          const refused = { ...evaluation, decision: 'REFUSE', blockers };
          printCheckResult(refused, options.json);
          return 2;
        }
      }
      const lease = leaseObject({
        resource,
        taskId,
        lane,
        branch,
        pid,
        now,
        ttlSeconds: existing ? ttlSeconds || existing.lease.ttlSeconds : ttlSeconds,
        acquiredAt: existing && existing.lease.acquiredAt ? existing.lease.acquiredAt : now.toISOString(),
      });
      if (existing) {
        // Same task/lane/branch: explicit owner refresh (idempotent re-acquire / owner recovery).
        fs.writeFileSync(targetPath, JSON.stringify(lease, null, 2) + '\n', 'utf8');
        refreshed.push({ resource, path: targetPath, expiresAt: lease.expiresAt });
      } else {
        const created = writeNewLeaseAtomic(targetPath, lease);
        if (!created) {
          rollback();
          const blockers = [...evaluation.blockers, `lease acquisition race: ${resource} was acquired concurrently`];
          const refused = { ...evaluation, decision: 'REFUSE', blockers };
          printCheckResult(refused, options.json);
          return 2;
        }
        createdPaths.push(targetPath);
        acquired.push({ resource, path: targetPath, expiresAt: lease.expiresAt });
      }
      evaluation.activeLeases.push({
        file: path.basename(targetPath),
        status: 'active',
        stale: false,
        resource,
        task: taskId,
        lane,
        branch,
        pid,
        acquiredAt: lease.acquiredAt,
        heartbeatAt: lease.heartbeatAt,
        expiresAt: lease.expiresAt,
        ttlSeconds: lease.ttlSeconds,
        own: true,
      });
    }
  } catch (error) {
    rollback();
    throw error;
  }

  const out = {
    ...evaluation,
    decision: 'ALLOW',
    command: 'acquire',
    acquired,
    refreshed,
    leaseResources,
    pid,
    ttlSeconds,
  };
  if (options.json) {
    console.log(JSON.stringify(out, null, 2));
  } else {
    console.log(`ALLOW task ${taskId} (acquired leases)`);
    for (const a of acquired) console.log(`  acquired ${a.resource} -> ${a.path} (expires ${a.expiresAt})`);
    for (const r of refreshed) console.log(`  refreshed ${r.resource} -> ${r.path} (expires ${r.expiresAt})`);
    for (const w of out.warnings) console.log(`  warning: ${w}`);
    console.log(`Leases dir: ${leasesDir}`);
  }
  return 0;
}

function runHeartbeat(options) {
  const { flags, now, taskId, lane, branch, leasesDir } = options;
  if (!taskId) throw new CliError('heartbeat requires --task <ID>');
  const entries = loadLeaseState(leasesDir, now);
  const blockers = [];
  const warnings = [];
  const corrupt = entries.filter((e) => e.corrupt);
  for (const c of corrupt) {
    blockers.push(`corrupt lease file ${c.name}: ${c.error} (explicit recovery required before heartbeat)`);
  }
  const own = entries.filter(
    (e) =>
      !e.corrupt &&
      e.lease.task === taskId &&
      (lane === null || e.lease.lane === lane) &&
      (branch === null || e.lease.branch === branch)
  );
  if (own.length === 0) blockers.push(`no leases held by task ${taskId}${lane ? ` lane ${lane}` : ''}${branch ? ` branch ${branch}` : ''}`);
  if (flags.pid !== undefined && !isPidAlive(flags.pid)) {
    blockers.push(`--pid ${flags.pid} is not alive; a lease must reference the long-lived lane session process`);
  }
  const out = {
    schema: CHECK_SCHEMA,
    command: 'heartbeat',
    task: taskId,
    decision: blockers.length === 0 ? 'ALLOW' : 'REFUSE',
    blockers,
    warnings,
    updated: [],
    leasesDir,
    now: now.toISOString(),
  };
  if (blockers.length > 0) {
    if (options.json) console.log(JSON.stringify(out, null, 2));
    else {
      console.log(`REFUSE heartbeat task ${taskId}`);
      console.log('Blockers:');
      for (const b of blockers) console.log(` - ${b}`);
    }
    return 2;
  }
  for (const entry of own) {
    const lease = { ...entry.lease };
    if (entry.stale) {
      warnings.push(`own lease ${lease.resource} was stale (${entry.staleReasons.join(', ')}); refreshed by explicit owner heartbeat`);
    }
    const ttlSeconds = flags['ttl-seconds'] !== undefined ? flags['ttl-seconds'] : lease.ttlSeconds;
    if (flags.pid !== undefined) lease.pid = flags.pid;
    lease.ttlSeconds = ttlSeconds;
    lease.heartbeatAt = now.toISOString();
    lease.expiresAt = new Date(now.getTime() + ttlSeconds * 1000).toISOString();
    fs.writeFileSync(entry.path, JSON.stringify(lease, null, 2) + '\n', 'utf8');
    out.updated.push({ resource: lease.resource, path: entry.path, pid: lease.pid, heartbeatAt: lease.heartbeatAt, expiresAt: lease.expiresAt });
  }
  if (options.json) {
    console.log(JSON.stringify(out, null, 2));
  } else {
    console.log(`ALLOW heartbeat task ${taskId} (${out.updated.length} lease(s) updated)`);
    for (const u of out.updated) console.log(`  ${u.resource} -> ${u.path} (expires ${u.expiresAt})`);
    for (const w of warnings) console.log(`  warning: ${w}`);
  }
  return 0;
}

function runRelease(options) {
  const { taskId, lane, branch, leasesDir, now } = options;
  if (!taskId) throw new CliError('release requires --task <ID>');
  const entries = readLeaseEntries(leasesDir);
  const released = [];
  const warnings = [];
  for (const entry of entries) {
    if (entry.error) {
      warnings.push(`corrupt lease file ${entry.name} left untouched: ${entry.error}`);
      continue;
    }
    const lease = entry.lease;
    if (lease.task !== taskId) continue;
    if (lane !== null && lease.lane !== lane) continue;
    if (branch !== null && lease.branch !== branch) continue;
    fs.unlinkSync(entry.path);
    released.push({ resource: lease.resource, file: entry.name, lane: lease.lane, branch: lease.branch });
  }
  const out = { schema: CHECK_SCHEMA, command: 'release', task: taskId, decision: 'ALLOW', released, warnings, leasesDir, now: now.toISOString() };
  if (options.json) {
    console.log(JSON.stringify(out, null, 2));
  } else {
    console.log(`RELEASED task ${taskId} (${released.length} lease(s))`);
    for (const r of released) console.log(`  released ${r.resource} (${r.file})`);
    for (const w of warnings) console.log(`  warning: ${w}`);
  }
  return 0;
}

function runRecoverStale(options) {
  const { flags, now, leasesDir } = options;
  const resource = flags.resource;
  const actor = flags.actor;
  const reason = flags.reason;
  if (!resource || !String(resource).trim()) throw new CliError('recover-stale requires --resource <resource>');
  if (!actor || !String(actor).trim()) throw new CliError('recover-stale requires --actor <owner/integration-lane>');
  if (!reason || !String(reason).trim()) throw new CliError('recover-stale requires --reason <text>');
  const targetPath = leasePathFor(leasesDir, resource);
  const out = {
    schema: CHECK_SCHEMA,
    command: 'recover-stale',
    resource,
    actor,
    reason,
    decision: 'REFUSE',
    blockers: [],
    warnings: [],
    recovered: null,
    leasesDir,
    now: now.toISOString(),
  };
  if (!fs.existsSync(targetPath)) {
    out.blockers.push(`no lease file for resource ${resource} at ${targetPath}`);
    return printRecovery(out, options.json, 2);
  }
  const raw = fs.readFileSync(targetPath, 'utf8');
  let lease = null;
  let corruptError = null;
  try {
    lease = JSON.parse(raw);
    const problem = leaseShapeProblem(lease);
    if (problem) corruptError = problem;
  } catch (e) {
    corruptError = `invalid JSON (${e.message})`;
  }
  if (corruptError) {
    if (flags['allow-corrupt'] !== true) {
      out.blockers.push(`lease file ${path.basename(targetPath)} is corrupt (${corruptError}); pass --allow-corrupt for explicit integration-lane recovery`);
      return printRecovery(out, options.json, 2);
    }
    out.warnings.push(`explicit --allow-corrupt recovery of corrupt lease file ${path.basename(targetPath)} (${corruptError})`);
  } else {
    const annotated = annotateLeaseEntry({ name: path.basename(targetPath), path: targetPath, lease }, now);
    if (!annotated.stale) {
      out.blockers.push(
        `lease on ${resource} is active (task ${lease.task} lane ${lease.lane} branch ${lease.branch} pid ${lease.pid}, expires ${lease.expiresAt}); refusing stale recovery`
      );
      return printRecovery(out, options.json, 2);
    }
    out.warnings.push(...annotated.staleReasons);
  }
  const record = {
    schema: RECOVERY_SCHEMA,
    recoveredAt: now.toISOString(),
    resource,
    actor,
    reason,
    file: path.basename(targetPath),
    previous: lease,
  };
  fs.appendFileSync(path.join(leasesDir, 'recoveries.jsonl'), JSON.stringify(record) + '\n', 'utf8');
  fs.unlinkSync(targetPath);
  out.decision = 'ALLOW';
  out.recovered = { resource, file: path.basename(targetPath), actor, reason, recoveredAt: record.recoveredAt };
  return printRecovery(out, options.json, 0);
}

function printRecovery(out, json, exitCode) {
  if (json) {
    console.log(JSON.stringify(out, null, 2));
  } else if (out.decision === 'ALLOW') {
    console.log(`RECOVERED stale lease on ${out.resource} (actor ${out.actor}: ${out.reason})`);
    for (const w of out.warnings) console.log(`  note: ${w}`);
  } else {
    console.log(`REFUSE recover-stale ${out.resource}`);
    console.log('Blockers:');
    for (const b of out.blockers) console.log(` - ${b}`);
  }
  return exitCode;
}

function runStatus(options) {
  const { leasesDir, now } = options;
  const entries = loadLeaseState(leasesDir, now).map(leaseSummary);
  const out = { schema: CHECK_SCHEMA, command: 'status', leasesDir, now: now.toISOString(), leases: entries };
  if (options.json) {
    console.log(JSON.stringify(out, null, 2));
  } else {
    console.log(`Leases dir: ${leasesDir} (${entries.length} lease file(s))`);
    for (const e of entries) {
      if (e.status === 'corrupt') {
        console.log(`  corrupt ${e.file}: ${e.error}`);
      } else {
        console.log(
          `  ${e.status} ${e.resource} task=${e.task} lane=${e.lane} branch=${e.branch} pid=${e.pid} expires=${e.expiresAt}${e.stale ? ` (${e.staleReasons.join(', ')})` : ''}`
        );
      }
    }
  }
  return 0;
}

// ---------- main ----------

function resolveCommonOptions(flags, now) {
  const trackerPath = flags.tracker ? path.resolve(flags.tracker) : path.join(REPO_ROOT, DEFAULT_TRACKER_RELATIVE);
  const leasesDir = flags['leases-dir'] ? path.resolve(flags['leases-dir']) : defaultLeasesDir();
  if (isInsideRepo(leasesDir)) {
    throw new CliError(`refusing lease directory inside the repository: ${leasesDir}`);
  }
  const repo = flags.repo ? path.resolve(flags.repo) : REPO_ROOT;
  return {
    flags,
    json: flags.json === true,
    now,
    trackerPath,
    leasesDir,
    repo,
    taskId: flags.task ? String(flags.task).trim() : null,
    lane: flags.lane !== undefined ? String(flags.lane).trim() : null,
    branch: flags.branch !== undefined ? String(flags.branch).trim() : null,
    maxLanes: flags['max-lanes'] !== undefined ? flags['max-lanes'] : null,
    skipBranches: flags['skip-branches'] === true,
  };
}

function main(argv) {
  let parsed;
  try {
    parsed = parseArgv(argv);
  } catch (error) {
    const message = error instanceof Error ? error.message : String(error);
    if (argv.includes('--json')) console.log(JSON.stringify({ schema: CHECK_SCHEMA, decision: 'REFUSE', blockers: [message] }, null, 2));
    else console.error(`REFUSE: ${message}`);
    return 2;
  }
  if (parsed.flags.help) {
    console.log(usage());
    return 0;
  }
  try {
    const now = parsed.flags.now !== undefined ? new Date(parsed.flags.now) : new Date();
    const options = resolveCommonOptions(parsed.flags, now);
    switch (parsed.command) {
      case 'check':
        return runCheck(options);
      case 'acquire':
        return runAcquire(options);
      case 'heartbeat':
        return runHeartbeat(options);
      case 'release':
        return runRelease(options);
      case 'recover-stale':
        return runRecoverStale(options);
      case 'status':
        return runStatus(options);
      default:
        throw new CliError(`unknown command '${parsed.command}'`);
    }
  } catch (error) {
    const message = error instanceof Error ? error.message : String(error);
    if (parsed.flags.json) {
      console.log(JSON.stringify({ schema: CHECK_SCHEMA, decision: 'REFUSE', error: true, blockers: [message] }, null, 2));
    } else {
      console.error(`REFUSE: ${message}`);
    }
    return 2;
  }
}

const invokedDirectly =
  Boolean(process.argv[1]) &&
  (process.platform === 'win32'
    ? path.resolve(process.argv[1]).toLowerCase() === path.resolve(SCRIPT_PATH).toLowerCase()
    : path.resolve(process.argv[1]) === path.resolve(SCRIPT_PATH));

if (invokedDirectly) {
  process.exitCode = main(process.argv.slice(2));
}

export {
  CHECKPOINTS,
  CHECK_SCHEMA,
  DEFAULT_MAX_LANES,
  DEFAULT_TTL_SECONDS,
  LEASE_SCHEMA,
  RECOVERY_SCHEMA,
  CliError,
  annotateLeaseEntry,
  canonicalResource,
  evaluateTask,
  extractOwnedPaths,
  globToRegExp,
  hasCompleteEvidence,
  inspectActiveBranches,
  isInsideRepo,
  isPidAlive,
  leasePathFor,
  leaseShapeProblem,
  loadLeaseState,
  loadTracker,
  main,
  overlapPathSets,
  parseArgv,
  patternMatchesPath,
  patternsOverlap,
  readLeaseEntries,
  requiredLocks,
  safeResourceName,
};
