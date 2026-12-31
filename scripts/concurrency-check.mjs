#!/usr/bin/env node
// GoldSettle — concurrency safety gate: runtime checker CLI + exclusive lease registry.
// V10 — revision 4.8 (APPROVED 2026-12-30, OWNER-DECISIONS §AA); card V10 (preparatory, tooling only).
// V11 — revision 4.10 (APPROVED, OWNER-DECISIONS §AC); adaptive host-resource admission.
//
// Mandatory runtime preflight before any GoldSettle task starts:
//   node scripts/concurrency-check.mjs --task <ID>
// It reads the authoritative tracker (status, dependsOn, gate evidence, parallel metadata),
// the lease registry outside the repository (%TEMP%/gs-lane-locks/<resource>.json) and the
// active branches/worktrees of the repository, then prints ALLOW or REFUSE with every
// blocker and exits 0 (ALLOW) or 2 (REFUSE). Any uncertainty, unknown task/dependency,
// corrupt or stale lease, missing evidence or failed safety probe fails closed (REFUSE).
//
// Adaptive host admission (revision 4.10, card V11) is active ONLY when the tracker carries
// `adaptiveHostAdmissionPolicy.status === "active"` (pending activation until V11 is tested
// and published; the legacy V10 rules, including parallelPlan.maxLanes, apply unchanged
// otherwise). When active, admission limits are ONLY fresh measured host hardware
// utilization <= 75% per relevant dimension (CPU busy%, RAM used%, GPU utilization/VRAM
// where the task or active work needs GPU, disk I/O utilization where material disk I/O
// applies, actual free bytes vs projected writes per volume) plus genuine concurrency
// risk. No arbitrary fixed session/lane/worker count, no 60% rule, no fixed core/GiB/disk
// floor. Measured active load is never double-counted: only explicit pending/unreflected
// incremental reservations and the new card's incremental demand are added
// (measured_current + pending_unreflected + new_incremental <= 0.75 * capacity). Storage
// occupancy is not workload load. Unknown/corrupt/incomplete probe, demand, lease or
// reservation fails closed (REFUSE creates no lease). Host-wide observation, projection,
// admission and reservation commit are serialized by the single shared cross-project
// contract root D:/PMCopilot-Parallel/host-admission/ (DTO pmcopilot-host-admission/1.0):
// admission.lock; registry/<project>/<sessionId>.json; profiles/<project>/<class>.json;
// telemetry/<project>/*.jsonl. GoldSettle uses project namespace `goldsettle`; foreign
// reservations/profiles/telemetry are read-only and never modified; corrupt/unknown/
// unsupported DTO entries fail closed. Existing %TEMP%/gs-lane-locks/<resource>.json
// remain the GoldSettle per-resource lease registry.
//
// Lease commands (atomic one-holder-per-resource leases; never auto-steal a stale lease):
//   acquire        check + acquire leases for the task's required resources (atomic wx)
//   heartbeat      extend own lease expiry (explicit owner refresh; updates pid/heartbeat
//                  and refreshes own host-admission registry reservation when present)
//   release        remove only the leases/reservations owned by this task (and filters)
//   recover-stale  explicit owner/integration-lane recovery of an expired/dead-pid lease,
//                  the shared admission.lock (--resource admission-lock) or a stale own
//                  GoldSettle reservation (--resource reservation:<sessionId>)
//   status         list leases (and existing GoldSettle host reservations) with state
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
//   --tracker <path>               tracker JSON (default: docs/review/2026-12-23-task-tracker.json)
//   --leases-dir <dir>             lease directory (default: GOLDSETTLE_LANE_LOCKS_DIR or <OS temp>/gs-lane-locks)
//   --host-admission-root <dir>    shared cross-project admission root
//                                  (default: GOLDSETTLE_HOST_ADMISSION_ROOT or D:/PMCopilot-Parallel/host-admission)
//   --probe-file <path>            fresh host probe snapshot JSON (input option, validated for freshness and
//                                  completeness; default: bounded live host sampling on every check/acquire)
//   --repo <dir>                   repository/worktree used for active-branch checks (default: script repo root)
//   --now <ISO time>               clock override for deterministic expiry/heartbeat evaluation
//   --max-lanes <n>                legacy V10 override parallelPlan.maxLanes (ignored with a warning in adaptive mode)
//   --skip-branches                skip the git active-branch check (recorded as a warning)
//   --json                         machine-readable JSON on stdout (nothing else on stdout)
//   --help                         usage
//
// Exit codes: ALLOW / successful lease command = 0; REFUSE / usage or configuration error = 2.
// Leases are never written inside the repository. No network, no database, no product code.
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import crypto from 'node:crypto';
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

// Adaptive host admission (revision 4.10, card V11).
const ADMISSION_THRESHOLD_PCT = 75;
const HOST_ADMISSION_DTO = 'pmcopilot-host-admission/1.0';
const GOLDSETTLE_PROJECT = 'goldsettle';
const HOST_ADMISSION_DEFAULT_ROOT = 'D:/PMCopilot-Parallel/host-admission';
const HOST_PROBE_SCHEMA = 'goldsettle-host-probe-v1';
const PROBE_MAX_AGE_MS = 10000;
const PROBE_FUTURE_TOLERANCE_MS = 2000;
const PROBE_CPU_SAMPLE_MS = 250;
const ADMISSION_LOCK_TTL_SECONDS = 30;
const PROHIBITED_RESOURCE_NAMES = new Set(['real-provider', 'financial-live', 'production', 'secrets', 'external-provider']);
const PROTECTED_PORTS = new Map([
  [5182, 'main application port'],
  [15441, 'shared PostgreSQL port'],
  [12434, 'Ollama inference port'],
]);
const TELEMETRY_KINDS = new Set(['admission-sample', 'release', 'recovery', 'probe-sample']);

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
  ['host-admission-root', { value: true }],
  ['probe-file', { value: true }],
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
    'Common options: --tracker <path> --leases-dir <dir> --host-admission-root <dir> --probe-file <path> --repo <dir> --now <ISO> --max-lanes <n> --skip-branches --json',
    'Lease dir defaults to GOLDSETTLE_LANE_LOCKS_DIR or <OS temp>/gs-lane-locks (never inside the repository).',
    'Host admission root defaults to GOLDSETTLE_HOST_ADMISSION_ROOT or D:/PMCopilot-Parallel/host-admission;',
    'adaptive 75%-utilization admission applies only when the tracker adaptiveHostAdmissionPolicy.status is active.',
    'recover-stale also accepts --resource admission-lock or --resource reservation:<sessionId> (own GoldSettle namespace only).',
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
  // Additive revision 4.10 fields: legacy leases without them stay valid; when present they
  // must be well-formed (adaptive mode still fails closed on missing demand/pending).
  if (lease.demand !== undefined) {
    const demandResult = normalizeDemand(lease.demand, 'lease demand');
    if (!demandResult.ok) return demandResult.problem;
  } else if (lease.pending !== undefined) {
    return 'pending reservation present without demand';
  }
  if (lease.pending !== undefined) {
    const pendingResult = normalizePending(lease.pending, 'lease pending', { required: true });
    if (!pendingResult.ok) return pendingResult.problem;
  }
  if (lease.ports !== undefined) {
    if (!Array.isArray(lease.ports) || lease.ports.some((p) => !Number.isInteger(p) || p < 1 || p > 65535)) return 'ports invalid';
  }
  if (lease.testDb !== undefined && lease.testDb !== null && (typeof lease.testDb !== 'string' || !lease.testDb.trim())) return 'testDb invalid';
  if (lease.worktree !== undefined && lease.worktree !== null && (typeof lease.worktree !== 'string' || !lease.worktree.trim())) return 'worktree invalid';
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

// ---------- adaptive host-resource admission (revision 4.10, card V11) ----------

const DEMAND_FIELDS = new Set([
  'cpuCores', 'ramBytes', 'gpu', 'gpuUtilPct', 'vramBytes', 'diskIo', 'diskIoPct', 'writeBytes',
  'volume', 'ports', 'testDb', 'worktree', 'pending', 'source', 'samples', 'recordedAt', 'note',
  'ollama', 'realProvider', 'production', 'financial', 'secrets',
]);
const PENDING_FIELDS = new Set(['cpuCores', 'ramBytes', 'gpuUtilPct', 'vramBytes', 'diskIoPct', 'writeBytes', 'volume']);
const ZERO_PENDING = Object.freeze({ cpuCores: 0, ramBytes: 0, gpuUtilPct: 0, vramBytes: 0, diskIoPct: 0, writeBytes: 0 });

function isPlainObject(value) {
  return value !== null && typeof value === 'object' && !Array.isArray(value);
}

function isFiniteNumber(value) {
  return typeof value === 'number' && Number.isFinite(value);
}

function round4(value) {
  return Math.round(value * 10000) / 10000;
}

function adaptivePolicyState(tracker) {
  const policy = tracker && tracker.adaptiveHostAdmissionPolicy;
  if (policy === undefined || policy === null) {
    return { active: false, pendingActivation: false, error: null, reason: 'tracker has no adaptiveHostAdmissionPolicy (legacy V10 rules apply)' };
  }
  if (!isPlainObject(policy)) {
    return { active: false, pendingActivation: false, error: 'adaptiveHostAdmissionPolicy is not an object; fail closed' };
  }
  if (policy.thresholdPct !== undefined && policy.thresholdPct !== ADMISSION_THRESHOLD_PCT) {
    return {
      active: false,
      pendingActivation: false,
      error: `adaptiveHostAdmissionPolicy thresholdPct ${JSON.stringify(policy.thresholdPct)} is unsupported (expected ${ADMISSION_THRESHOLD_PCT}); fail closed`,
    };
  }
  if (policy.status === 'active') {
    return { active: true, pendingActivation: false, error: null, reason: null };
  }
  if (policy.status === 'approved-pending-activation') {
    return { active: false, pendingActivation: true, error: null, reason: 'adaptiveHostAdmissionPolicy status approved-pending-activation: legacy V10 rules apply until the policy is activated after publication' };
  }
  return {
    active: false,
    pendingActivation: false,
    error: `adaptiveHostAdmissionPolicy status ${JSON.stringify(policy.status)} is unsupported; fail closed`,
  };
}

function volumeKeyForPath(targetPath) {
  const resolved = path.resolve(String(targetPath));
  const root = path.parse(resolved).root;
  const trimmed = root.replace(/[\\/]+$/, '');
  return process.platform === 'win32' ? trimmed.toUpperCase() : (trimmed || '/');
}

function volumeProbePath(key) {
  if (process.platform === 'win32') {
    if (/^[A-Z]:$/.test(key)) return key + '\\';
    return key;
  }
  return key;
}

function normalizeFsPath(value) {
  const resolved = path.resolve(String(value));
  return process.platform === 'win32' ? resolved.toLowerCase() : resolved;
}

function defaultWorktreeForTask(taskId) {
  return `D:/Project/goldsettel-wt/${taskId}`;
}

function testDbProblem(testDb, label) {
  if (testDb === null || testDb === undefined) return null;
  const name = String(testDb).trim().toLowerCase();
  if (name === 'goldsettle_stage_local') return `${label} declares the protected application database goldsettle_stage_local`;
  const disposable =
    (/^goldsettle_stage_task_[a-z0-9_]+$/.test(name) && name.length <= 63) ||
    (/^goldsettle_stage_v03_[a-z0-9_]+$/.test(name) && name.length <= 63) ||
    /^goldsettle_stage_[0-9a-f]{32}$/.test(name) ||
    (/^goldsettle_ocr_test_[a-z0-9_]+$/.test(name) && name.length <= 63);
  if (!disposable) {
    return `${label} declares non-disposable test database ${name} (allowed: goldsettle_stage_task_*, goldsettle_stage_v03_*, goldsettle_stage_<32hex>, goldsettle_ocr_test_*; never goldsettle_stage_local)`;
  }
  return null;
}

function prohibitedDemandScope(demand) {
  const hits = [];
  if (!demand) return hits;
  for (const flag of ['realProvider', 'production', 'financial', 'secrets']) {
    if (demand[flag] === true) hits.push(flag);
  }
  return hits;
}

function normalizePending(raw, label, { required = false } = {}) {
  if (raw === undefined) {
    if (required) return { ok: false, problem: `${label} missing (unknown pending unreflected reservation)` };
    return { ok: true, pending: { ...ZERO_PENDING } };
  }
  if (!isPlainObject(raw)) return { ok: false, problem: `${label} is not an object` };
  const pending = { ...ZERO_PENDING };
  for (const key of Object.keys(raw)) {
    if (!PENDING_FIELDS.has(key)) return { ok: false, problem: `${label} has unknown field ${key} (ambiguous reservation)` };
    const value = raw[key];
    if (key === 'volume') {
      if (typeof value !== 'string' || !value.trim() || !(path.isAbsolute(value) || /^[A-Za-z]:([\\/]|$)/.test(value))) {
        return { ok: false, problem: `${label}.volume must be an absolute path or volume root` };
      }
      pending.volume = value.trim();
      continue;
    }
    if (!isFiniteNumber(value) || value < 0) return { ok: false, problem: `${label}.${key} must be a finite non-negative number` };
    if ((key === 'gpuUtilPct' || key === 'diskIoPct') && value > 100) return { ok: false, problem: `${label}.${key} must be <= 100` };
    pending[key] = value;
  }
  return { ok: true, pending };
}

function normalizeDemand(raw, label) {
  if (raw === undefined || raw === null) return { ok: false, problem: `${label} missing (unknown demand)` };
  if (!isPlainObject(raw)) return { ok: false, problem: `${label} is not an object` };
  for (const key of Object.keys(raw)) {
    if (!DEMAND_FIELDS.has(key)) return { ok: false, problem: `${label} has unknown field ${key} (ambiguous demand)` };
  }
  for (const field of ['cpuCores', 'ramBytes', 'writeBytes']) {
    if (!isFiniteNumber(raw[field]) || raw[field] < 0) {
      return { ok: false, problem: `${label}.${field} must be an explicit finite non-negative number` };
    }
  }
  if (typeof raw.gpu !== 'boolean') return { ok: false, problem: `${label}.gpu must be an explicit boolean` };
  if (typeof raw.diskIo !== 'boolean') return { ok: false, problem: `${label}.diskIo must be an explicit boolean` };
  let gpuUtilPct = 0;
  let vramBytes = 0;
  if (raw.gpu) {
    if (!isFiniteNumber(raw.gpuUtilPct) || raw.gpuUtilPct < 0 || raw.gpuUtilPct > 100) {
      return { ok: false, problem: `${label}.gpuUtilPct must be an explicit number 0..100 when gpu is true` };
    }
    if (!isFiniteNumber(raw.vramBytes) || raw.vramBytes < 0) {
      return { ok: false, problem: `${label}.vramBytes must be an explicit non-negative number when gpu is true` };
    }
    gpuUtilPct = raw.gpuUtilPct;
    vramBytes = raw.vramBytes;
  } else if ((raw.gpuUtilPct !== undefined && raw.gpuUtilPct !== 0) || (raw.vramBytes !== undefined && raw.vramBytes !== 0)) {
    return { ok: false, problem: `${label}.gpuUtilPct/vramBytes present while gpu is false (ambiguous demand)` };
  }
  let diskIoPct = 0;
  if (raw.diskIo) {
    if (!isFiniteNumber(raw.diskIoPct) || raw.diskIoPct < 0 || raw.diskIoPct > 100) {
      return { ok: false, problem: `${label}.diskIoPct must be an explicit number 0..100 when diskIo is true` };
    }
    diskIoPct = raw.diskIoPct;
  } else if (raw.diskIoPct !== undefined && raw.diskIoPct !== 0) {
    return { ok: false, problem: `${label}.diskIoPct present while diskIo is false (ambiguous demand)` };
  }
  for (const flag of ['ollama', 'realProvider', 'production', 'financial', 'secrets']) {
    if (raw[flag] !== undefined && typeof raw[flag] !== 'boolean') return { ok: false, problem: `${label}.${flag} must be a boolean` };
  }
  if (raw.ollama === true && raw.gpu !== true) {
    return { ok: false, problem: `${label}.ollama requires gpu: true (ambiguous GPU demand)` };
  }
  if (raw.volume !== undefined && raw.volume !== null && (typeof raw.volume !== 'string' || !raw.volume.trim() || !(path.isAbsolute(raw.volume) || /^[A-Za-z]:([\\/]|$)/.test(raw.volume)))) {
    return { ok: false, problem: `${label}.volume must be an absolute path or volume root` };
  }
  let ports = [];
  if (raw.ports !== undefined) {
    if (!Array.isArray(raw.ports)) return { ok: false, problem: `${label}.ports must be an array of TCP port numbers` };
    const seen = new Set();
    for (const port of raw.ports) {
      if (!Number.isInteger(port) || port < 1 || port > 65535) return { ok: false, problem: `${label}.ports has invalid port ${JSON.stringify(port)}` };
      if (seen.has(port)) return { ok: false, problem: `${label}.ports repeats port ${port}` };
      seen.add(port);
    }
    ports = [...seen];
  }
  let testDb = null;
  if (raw.testDb !== undefined && raw.testDb !== null) {
    if (typeof raw.testDb !== 'string' || !raw.testDb.trim()) return { ok: false, problem: `${label}.testDb is invalid` };
    testDb = raw.testDb.trim().toLowerCase();
    const dbProblem = testDbProblem(testDb, label);
    if (dbProblem) return { ok: false, problem: dbProblem };
  }
  let worktree = null;
  if (raw.worktree !== undefined && raw.worktree !== null) {
    if (typeof raw.worktree !== 'string' || !raw.worktree.trim()) return { ok: false, problem: `${label}.worktree is invalid` };
    worktree = raw.worktree.trim();
  }
  if (typeof raw.source !== 'string' || !raw.source.trim()) {
    return { ok: false, problem: `${label}.source missing: demand must be grounded in measured run history` };
  }
  if (!Number.isInteger(raw.samples) || raw.samples < 1) {
    return { ok: false, problem: `${label}.samples must be a positive integer: demand must be grounded in measured run history` };
  }
  if (raw.recordedAt !== undefined && raw.recordedAt !== null && (typeof raw.recordedAt !== 'string' || Number.isNaN(Date.parse(raw.recordedAt)))) {
    return { ok: false, problem: `${label}.recordedAt is invalid` };
  }
  if (raw.note !== undefined && raw.note !== null && typeof raw.note !== 'string') return { ok: false, problem: `${label}.note is invalid` };
  const pendingResult = normalizePending(raw.pending, `${label}.pending`);
  if (!pendingResult.ok) return pendingResult;
  const demand = {
    cpuCores: raw.cpuCores,
    ramBytes: raw.ramBytes,
    gpu: raw.gpu,
    gpuUtilPct,
    vramBytes,
    diskIo: raw.diskIo,
    diskIoPct,
    writeBytes: raw.writeBytes,
    volume: raw.volume === undefined || raw.volume === null ? null : raw.volume.trim(),
    ports,
    testDb,
    worktree,
    ollama: raw.ollama === true,
    realProvider: raw.realProvider === true,
    production: raw.production === true,
    financial: raw.financial === true,
    secrets: raw.secrets === true,
    source: raw.source.trim(),
    samples: raw.samples,
    recordedAt: raw.recordedAt ? new Date(raw.recordedAt).toISOString() : null,
    note: raw.note === undefined || raw.note === null ? null : raw.note,
    pending: pendingResult.pending,
  };
  return { ok: true, demand, pending: pendingResult.pending };
}

function probeSnapshotProblem(snapshot, now) {
  if (!isPlainObject(snapshot)) return 'probe snapshot is not an object';
  if (snapshot.schema !== HOST_PROBE_SCHEMA) return `probe schema is ${JSON.stringify(snapshot.schema)} (expected ${HOST_PROBE_SCHEMA})`;
  if (typeof snapshot.sampledAt !== 'string' || Number.isNaN(Date.parse(snapshot.sampledAt))) return 'probe sampledAt missing or invalid';
  const age = now.getTime() - Date.parse(snapshot.sampledAt);
  if (age > PROBE_MAX_AGE_MS) return `probe is stale (sampledAt ${snapshot.sampledAt}, age ${age}ms > ${PROBE_MAX_AGE_MS}ms)`;
  if (age < -PROBE_FUTURE_TOLERANCE_MS) return `probe sampledAt ${snapshot.sampledAt} is in the future relative to ${now.toISOString()}`;
  const cpu = snapshot.cpu;
  if (!isPlainObject(cpu) || !Number.isInteger(cpu.cores) || cpu.cores < 1 || !isFiniteNumber(cpu.busyPct) || cpu.busyPct < 0 || cpu.busyPct > 100) {
    return 'probe cpu {cores,busyPct} missing or invalid';
  }
  const mem = snapshot.memory;
  if (!isPlainObject(mem) || !isFiniteNumber(mem.usedBytes) || mem.usedBytes < 0 || !isFiniteNumber(mem.totalBytes) || mem.totalBytes <= 0 || mem.usedBytes > mem.totalBytes) {
    return 'probe memory {usedBytes,totalBytes} missing or invalid';
  }
  if (!isPlainObject(snapshot.volumes)) return 'probe volumes missing';
  for (const [key, value] of Object.entries(snapshot.volumes)) {
    if (!isPlainObject(value) || !isFiniteNumber(value.freeBytes) || value.freeBytes < 0) return `probe volume ${key} freeBytes missing or invalid`;
    if (value.totalBytes !== undefined && (!isFiniteNumber(value.totalBytes) || value.totalBytes <= 0)) return `probe volume ${key} totalBytes invalid`;
    if (value.totalBytes !== undefined && value.freeBytes > value.totalBytes) return `probe volume ${key} freeBytes > totalBytes`;
  }
  if (snapshot.disk !== undefined && snapshot.disk !== null) {
    const d = snapshot.disk;
    if (
      !isPlainObject(d) ||
      !isFiniteNumber(d.busyPct) || d.busyPct < 0 ||
      !isFiniteNumber(d.readBytesPerSec) || d.readBytesPerSec < 0 ||
      !isFiniteNumber(d.writeBytesPerSec) || d.writeBytesPerSec < 0
    ) {
      return 'probe disk {busyPct,readBytesPerSec,writeBytesPerSec} missing or invalid';
    }
  }
  if (snapshot.gpu !== undefined && snapshot.gpu !== null) {
    const g = snapshot.gpu;
    if (
      !isPlainObject(g) ||
      !isFiniteNumber(g.utilPct) || g.utilPct < 0 || g.utilPct > 100 ||
      !isFiniteNumber(g.vramUsedBytes) || g.vramUsedBytes < 0 ||
      !isFiniteNumber(g.vramTotalBytes) || g.vramTotalBytes <= 0 ||
      g.vramUsedBytes > g.vramTotalBytes
    ) {
      return 'probe gpu {utilPct,vramUsedBytes,vramTotalBytes} missing or invalid';
    }
  }
  return null;
}

function loadProbeFile(filePath, now) {
  let raw;
  try {
    raw = fs.readFileSync(filePath, 'utf8');
  } catch (e) {
    return { ok: false, problem: `probe file unreadable: ${filePath} (${e.code || e.message})` };
  }
  let snapshot;
  try {
    snapshot = JSON.parse(raw);
  } catch (e) {
    return { ok: false, problem: `probe file is not valid JSON: ${e.message}` };
  }
  const problem = probeSnapshotProblem(snapshot, now);
  if (problem) return { ok: false, problem };
  return { ok: true, probe: { ...snapshot, source: 'file' } };
}

function probeDiskIo() {
  if (process.platform === 'win32') {
    const script = "Get-CimInstance Win32_PerfFormattedData_PerfDisk_PhysicalDisk -Filter \"Name='_Total'\" | Select-Object PercentDiskTime,DiskReadBytesPersec,DiskWriteBytesPersec | ConvertTo-Json -Compress";
    const r = spawnSync('powershell', ['-NoProfile', '-NonInteractive', '-Command', script], {
      encoding: 'utf8',
      windowsHide: true,
      timeout: 20000,
    });
    if (r.error) throw new Error(r.error.message);
    if (r.status !== 0) throw new Error(`powershell exit ${r.status}: ${(r.stderr || '').trim().slice(0, 200)}`);
    let data;
    try {
      data = JSON.parse((r.stdout || '').trim());
    } catch {
      throw new Error('disk counter output is not JSON');
    }
    if (Array.isArray(data)) data = data[0];
    if (!isPlainObject(data)) throw new Error('disk counter output missing');
    const busyPct = Number(data.PercentDiskTime);
    const readBytesPerSec = Number(data.DiskReadBytesPersec);
    const writeBytesPerSec = Number(data.DiskWriteBytesPersec);
    if (!isFiniteNumber(busyPct) || busyPct < 0 || !isFiniteNumber(readBytesPerSec) || readBytesPerSec < 0 || !isFiniteNumber(writeBytesPerSec) || writeBytesPerSec < 0) {
      throw new Error('disk counter values invalid');
    }
    return { busyPct, readBytesPerSec, writeBytesPerSec, sampledAt: new Date().toISOString() };
  }
  const parse = () => {
    const text = fs.readFileSync('/proc/diskstats', 'utf8');
    let ticks = 0;
    for (const line of text.split(/\r?\n/)) {
      const parts = line.trim().split(/\s+/);
      if (parts.length < 14) continue;
      if (!/^(sd[a-z]+|vd[a-z]+|nvme\d+n\d+|xvd[a-z]+)$/.test(parts[2])) continue;
      const io = Number(parts[12]);
      if (isFiniteNumber(io)) ticks += io;
    }
    return { ticks, at: Date.now() };
  };
  const a = parse();
  Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0, PROBE_CPU_SAMPLE_MS);
  const b = parse();
  const elapsed = b.at - a.at;
  const delta = b.ticks - a.ticks;
  if (!(elapsed > 0) || !isFiniteNumber(delta) || delta < 0) throw new Error('/proc/diskstats delta invalid');
  return { busyPct: Math.min(100, (delta / elapsed) * 100), readBytesPerSec: 0, writeBytesPerSec: 0, sampledAt: new Date().toISOString() };
}

function probeGpu() {
  const r = spawnSync('nvidia-smi', ['--query-gpu=utilization.gpu,memory.used,memory.total', '--format=csv,noheader,nounits'], {
    encoding: 'utf8',
    windowsHide: true,
    timeout: 15000,
  });
  if (r.error) throw new Error(r.error.message);
  if (r.status !== 0) throw new Error(`nvidia-smi exit ${r.status}: ${(r.stderr || '').trim().slice(0, 200)}`);
  const rows = (r.stdout || '').split(/\r?\n/).map((s) => s.trim()).filter(Boolean);
  if (rows.length === 0) throw new Error('nvidia-smi reported no GPU');
  let utilPct = 0;
  let vramUsedBytes = 0;
  let vramTotalBytes = 0;
  for (const row of rows) {
    const parts = row.split(',').map((s) => Number(s.trim()));
    if (parts.length < 3 || parts.some((n) => !isFiniteNumber(n) || n < 0)) throw new Error('nvidia-smi row invalid');
    utilPct = Math.max(utilPct, parts[0]);
    vramUsedBytes += parts[1] * 1024 * 1024;
    vramTotalBytes += parts[2] * 1024 * 1024;
  }
  if (!(vramTotalBytes > 0) || vramUsedBytes > vramTotalBytes || utilPct > 100) throw new Error('GPU values invalid');
  return { utilPct, vramUsedBytes, vramTotalBytes, sampledAt: new Date().toISOString() };
}

function runLiveProbe(neededVolumes, requirements) {
  const errors = [];
  const probe = { schema: HOST_PROBE_SCHEMA, source: 'live', sampledAt: null, cpu: null, memory: null, volumes: {}, disk: null, gpu: null };
  try {
    const before = os.cpus();
    Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0, PROBE_CPU_SAMPLE_MS);
    const after = os.cpus();
    if (!Array.isArray(before) || !Array.isArray(after) || before.length === 0 || before.length !== after.length) throw new Error('os.cpus() unavailable');
    let idle = 0;
    let total = 0;
    for (let i = 0; i < before.length; i++) {
      const a = before[i] && before[i].times;
      const b = after[i] && after[i].times;
      if (!a || !b) throw new Error('cpu times unavailable');
      for (const k of ['user', 'nice', 'sys', 'idle', 'irq']) {
        const d = (b[k] || 0) - (a[k] || 0);
        if (!isFiniteNumber(d) || d < 0) throw new Error(`cpu time delta invalid for ${k}`);
        total += d;
        if (k === 'idle') idle += d;
      }
    }
    if (!(total > 0)) throw new Error('cpu delta window produced no ticks');
    const busyPct = ((total - idle) / total) * 100;
    if (!isFiniteNumber(busyPct) || busyPct < 0 || busyPct > 100) throw new Error('cpu busyPct non-finite');
    probe.cpu = { cores: before.length, busyPct, sampledAt: new Date().toISOString() };
  } catch (e) {
    errors.push(`CPU probe unavailable: ${e.message}`);
  }
  try {
    const total = os.totalmem();
    const free = os.freemem();
    if (!isFiniteNumber(total) || total <= 0 || !isFiniteNumber(free) || free < 0 || free > total) throw new Error('memory totals invalid');
    probe.memory = { totalBytes: total, freeBytes: free, usedBytes: total - free, usedPct: ((total - free) / total) * 100, sampledAt: new Date().toISOString() };
  } catch (e) {
    errors.push(`RAM probe unavailable: ${e.message}`);
  }
  for (const volume of neededVolumes) {
    try {
      const st = fs.statfsSync(volumeProbePath(volume));
      const bsize = Number(st.bsize);
      const blocks = Number(st.blocks);
      const bavail = Number(st.bavail);
      if (!isFiniteNumber(bsize) || bsize <= 0 || !isFiniteNumber(blocks) || blocks <= 0 || !isFiniteNumber(bavail) || bavail < 0) throw new Error('statfs fields invalid');
      const totalBytes = blocks * bsize;
      const freeBytes = bavail * bsize;
      if (!isFiniteNumber(totalBytes) || totalBytes <= 0 || !isFiniteNumber(freeBytes) || freeBytes < 0 || freeBytes > totalBytes) throw new Error('statfs values invalid');
      probe.volumes[volume] = { freeBytes, totalBytes, occupancyPct: ((totalBytes - freeBytes) / totalBytes) * 100, sampledAt: new Date().toISOString() };
    } catch (e) {
      errors.push(`volume ${volume} probe unavailable: ${e.message}`);
    }
  }
  if (requirements.diskIo) {
    try {
      probe.disk = probeDiskIo();
    } catch (e) {
      errors.push(`disk I/O probe unavailable: ${e.message}`);
    }
  }
  if (requirements.gpu) {
    try {
      probe.gpu = probeGpu();
    } catch (e) {
      errors.push(`GPU probe unavailable: ${e.message}`);
    }
  }
  probe.sampledAt = new Date().toISOString();
  return { probe, errors };
}

function admissionRootPaths(root) {
  return {
    root,
    lock: path.join(root, 'admission.lock'),
    registry: path.join(root, 'registry'),
    profiles: path.join(root, 'profiles'),
    telemetry: path.join(root, 'telemetry'),
    ownRegistry: path.join(root, 'registry', GOLDSETTLE_PROJECT),
    ownProfiles: path.join(root, 'profiles', GOLDSETTLE_PROJECT),
    ownTelemetry: path.join(root, 'telemetry', GOLDSETTLE_PROJECT),
  };
}

function ensureAdmissionDirs(root) {
  fs.mkdirSync(path.join(root, 'registry', GOLDSETTLE_PROJECT), { recursive: true });
  fs.mkdirSync(path.join(root, 'telemetry', GOLDSETTLE_PROJECT), { recursive: true });
}

function sessionIdFor(taskId, lane, branch) {
  const safe = `${taskId}--${lane}--${branch}`.replace(/[^A-Za-z0-9._-]/g, '-').replace(/-+/g, '-').slice(0, 80);
  const digest = crypto.createHash('sha256').update(`${taskId}\n${lane}\n${branch}`).digest('hex').slice(0, 12);
  return `${safe}.${digest}`;
}

function admissionLockShapeProblem(lock) {
  if (!isPlainObject(lock)) return 'admission lock is not an object';
  if (lock.schema !== HOST_ADMISSION_DTO) return `schema is ${JSON.stringify(lock.schema)} (expected ${HOST_ADMISSION_DTO})`;
  if (lock.kind !== 'admission-lock') return `kind is ${JSON.stringify(lock.kind)} (expected admission-lock)`;
  if (typeof lock.project !== 'string' || !lock.project.trim()) return 'project missing';
  if (!Number.isInteger(lock.pid) || lock.pid <= 0) return 'pid missing or invalid';
  for (const field of ['acquiredAt', 'expiresAt']) {
    if (typeof lock[field] !== 'string' || Number.isNaN(Date.parse(lock[field]))) return `${field} missing or invalid`;
  }
  if (!Number.isInteger(lock.ttlSeconds) || lock.ttlSeconds <= 0) return 'ttlSeconds missing or invalid';
  return null;
}

function acquireAdmissionLock(options, holder) {
  const paths = admissionRootPaths(options.hostAdmissionRoot);
  try {
    ensureAdmissionDirs(options.hostAdmissionRoot);
  } catch (e) {
    return { ok: false, blocker: `host admission root unavailable: ${options.hostAdmissionRoot} (${e.code || e.message}); fail closed` };
  }
  const token = crypto.randomBytes(8).toString('hex');
  const lock = {
    schema: HOST_ADMISSION_DTO,
    kind: 'admission-lock',
    project: GOLDSETTLE_PROJECT,
    sessionId: `${holder.taskId || 'check'}:${holder.lane || 'check'}:${holder.branch || 'check'}`,
    task: holder.taskId || null,
    lane: holder.lane || null,
    branch: holder.branch || null,
    pid: process.pid,
    token,
    acquiredAt: options.now.toISOString(),
    heartbeatAt: options.now.toISOString(),
    expiresAt: new Date(options.now.getTime() + ADMISSION_LOCK_TTL_SECONDS * 1000).toISOString(),
    ttlSeconds: ADMISSION_LOCK_TTL_SECONDS,
  };
  const recoveryHint = `recover-stale --resource admission-lock --actor <owner/integration-steward> --reason <why> --host-admission-root ${options.hostAdmissionRoot}`;
  let fd;
  try {
    fd = fs.openSync(paths.lock, 'wx');
  } catch (error) {
    if (error && error.code === 'EEXIST') {
      let existingRaw;
      try {
        existingRaw = fs.readFileSync(paths.lock, 'utf8');
      } catch (e2) {
        return { ok: false, blocker: `host admission lock unreadable at ${paths.lock} (${e2.code || e2.message}); explicit recovery required: ${recoveryHint}` };
      }
      let existing = null;
      let parseError = null;
      try {
        existing = JSON.parse(existingRaw);
      } catch (e2) {
        parseError = e2.message;
      }
      if (parseError) {
        return { ok: false, blocker: `host admission lock corrupt at ${paths.lock} (${parseError}); explicit recovery required: ${recoveryHint} --allow-corrupt` };
      }
      const problem = admissionLockShapeProblem(existing);
      if (problem) {
        return { ok: false, blocker: `host admission lock corrupt at ${paths.lock} (${problem}); explicit recovery required: ${recoveryHint} --allow-corrupt` };
      }
      const expired = options.now.getTime() >= Date.parse(existing.expiresAt);
      const alive = isPidAlive(existing.pid);
      if (expired || !alive) {
        const why = [expired ? `expired at ${existing.expiresAt}` : null, !alive ? `pid ${existing.pid} is not alive` : null].filter(Boolean).join(', ');
        return {
          ok: false,
          blocker: `stale host admission lock at ${paths.lock} held by project ${existing.project} task ${existing.task || 'n/a'} lane ${existing.lane || 'n/a'} pid ${existing.pid} (${why}); explicit recovery required: ${recoveryHint}`,
        };
      }
      return {
        ok: false,
        blocker: `host admission lock held by project ${existing.project} task ${existing.task || 'n/a'} lane ${existing.lane || 'n/a'} branch ${existing.branch || 'n/a'} pid ${existing.pid} until ${existing.expiresAt} (host-wide observation/admission is serialized; retry after holder finishes)`,
      };
    }
    return { ok: false, blocker: `host admission lock could not be created at ${paths.lock} (${error.code || error.message}); fail closed` };
  }
  try {
    fs.writeFileSync(fd, JSON.stringify(lock, null, 2) + '\n', 'utf8');
  } finally {
    fs.closeSync(fd);
  }
  return { ok: true, lock: { ...lock, path: paths.lock } };
}

function releaseAdmissionLock(lock) {
  if (!lock || !lock.path) return;
  try {
    const current = JSON.parse(fs.readFileSync(lock.path, 'utf8'));
    if (current && current.token === lock.token && current.pid === lock.pid) fs.unlinkSync(lock.path);
  } catch {
    /* never delete another holder's lock; best-effort own-only release */
  }
}

function profileShapeProblem(profile, expected) {
  if (!isPlainObject(profile)) return 'profile is not an object';
  if (profile.schema !== HOST_ADMISSION_DTO) return `schema is ${JSON.stringify(profile.schema)} (expected ${HOST_ADMISSION_DTO})`;
  if (profile.kind !== 'profile') return `kind is ${JSON.stringify(profile.kind)} (expected profile)`;
  if (typeof profile.project !== 'string' || !profile.project.trim()) return 'project missing';
  if (typeof profile.class !== 'string' || !profile.class.trim()) return 'class missing';
  if (expected && expected.project !== undefined && profile.project !== expected.project) return `project ${profile.project} does not match directory ${expected.project}`;
  if (expected && expected.class !== undefined && profile.class !== expected.class) return `class ${profile.class} does not match file name ${expected.class}`;
  const demandResult = normalizeDemand(profile.demand, 'profile demand');
  if (!demandResult.ok) return demandResult.problem;
  return null;
}

function reservationShapeProblem(reservation, expected) {
  if (!isPlainObject(reservation)) return 'reservation is not an object';
  if (reservation.schema !== HOST_ADMISSION_DTO) return `schema is ${JSON.stringify(reservation.schema)} (expected ${HOST_ADMISSION_DTO})`;
  if (reservation.kind !== 'reservation') return `kind is ${JSON.stringify(reservation.kind)} (expected reservation)`;
  for (const field of ['project', 'sessionId', 'task', 'lane', 'branch']) {
    if (typeof reservation[field] !== 'string' || !reservation[field].trim()) return `${field} missing`;
  }
  if (!Number.isInteger(reservation.pid) || reservation.pid <= 0) return 'pid missing or invalid';
  for (const field of ['createdAt', 'heartbeatAt', 'expiresAt']) {
    if (typeof reservation[field] !== 'string' || Number.isNaN(Date.parse(reservation[field]))) return `${field} missing or invalid`;
  }
  if (!Number.isInteger(reservation.ttlSeconds) || reservation.ttlSeconds <= 0) return 'ttlSeconds missing or invalid';
  const demandResult = normalizeDemand(reservation.demand, 'reservation demand');
  if (!demandResult.ok) return demandResult.problem;
  const pendingResult = normalizePending(reservation.pending, 'reservation pending', { required: true });
  if (!pendingResult.ok) return pendingResult.problem;
  if (!Array.isArray(reservation.ports) || reservation.ports.some((p) => !Number.isInteger(p) || p < 1 || p > 65535)) return 'ports missing or invalid';
  for (const field of ['resources', 'exclusive', 'paths']) {
    if (!Array.isArray(reservation[field]) || reservation[field].some((x) => typeof x !== 'string' || !x.trim())) return `${field} missing or invalid`;
  }
  if (reservation.testDb !== null && (typeof reservation.testDb !== 'string' || !reservation.testDb.trim())) return 'testDb missing or invalid';
  if (reservation.worktree !== null && (typeof reservation.worktree !== 'string' || !reservation.worktree.trim())) return 'worktree missing or invalid';
  if (expected) {
    if (expected.project !== undefined && reservation.project !== expected.project) return `project ${reservation.project} does not match directory ${expected.project}`;
    if (expected.sessionId !== undefined && reservation.sessionId !== expected.sessionId) return `sessionId ${reservation.sessionId} does not match file name ${expected.sessionId}`;
  }
  return null;
}

function readHostReservations(root, now) {
  const paths = admissionRootPaths(root);
  const out = { entries: [], blockers: [], registryExists: false };
  if (!fs.existsSync(paths.registry)) return out;
  out.registryExists = true;
  let projectDirs;
  try {
    projectDirs = fs.readdirSync(paths.registry, { withFileTypes: true });
  } catch (e) {
    out.blockers.push(`host admission registry unreadable: ${paths.registry} (${e.code || e.message})`);
    return out;
  }
  for (const pd of projectDirs) {
    if (!pd.isDirectory()) {
      out.blockers.push(`host admission registry contains unexpected non-directory entry ${pd.name}; fail closed`);
      continue;
    }
    const project = pd.name;
    const projectDir = path.join(paths.registry, project);
    let files;
    try {
      files = fs.readdirSync(projectDir, { withFileTypes: true });
    } catch (e) {
      out.blockers.push(`host admission registry project ${project} unreadable (${e.code || e.message}); fail closed`);
      continue;
    }
    for (const f of files) {
      if (!f.isFile() || !f.name.toLowerCase().endsWith('.json')) {
        out.blockers.push(`host admission registry ${project} contains unexpected entry ${f.name}; fail closed`);
        continue;
      }
      const sessionId = f.name.slice(0, -5);
      const filePath = path.join(projectDir, f.name);
      let raw;
      try {
        raw = fs.readFileSync(filePath, 'utf8');
      } catch (e) {
        out.blockers.push(`host reservation ${project}/${f.name} unreadable (${e.code || e.message}); fail closed`);
        continue;
      }
      let reservation;
      try {
        reservation = JSON.parse(raw);
      } catch (e) {
        out.blockers.push(`host reservation ${project}/${f.name} is corrupt JSON (${e.message}); fail closed (foreign entries are never modified)`);
        continue;
      }
      const problem = reservationShapeProblem(reservation, { project, sessionId });
      if (problem) {
        out.blockers.push(`host reservation ${project}/${f.name} is unsupported/corrupt (${problem}); fail closed${project !== GOLDSETTLE_PROJECT ? ' (foreign entry is read-only)' : ''}`);
        continue;
      }
      const expired = now.getTime() >= Date.parse(reservation.expiresAt);
      const pidAlive = isPidAlive(reservation.pid);
      const stale = expired || !pidAlive;
      out.entries.push({ project, file: f.name, path: filePath, reservation, expired, pidAlive, stale, sessionId });
    }
  }
  out.entries.sort((a, b) => `${a.project}/${a.file}`.localeCompare(`${b.project}/${b.file}`));
  return out;
}

function validateHostContractEntries(root) {
  const blockers = [];
  const paths = admissionRootPaths(root);
  if (fs.existsSync(paths.profiles)) {
    let projectDirs = [];
    try {
      projectDirs = fs.readdirSync(paths.profiles, { withFileTypes: true });
    } catch (e) {
      blockers.push(`host admission profiles unreadable (${e.code || e.message}); fail closed`);
    }
    for (const pd of projectDirs) {
      if (!pd.isDirectory()) {
        blockers.push(`host admission profiles contains unexpected entry ${pd.name}; fail closed`);
        continue;
      }
      let files = [];
      try {
        files = fs.readdirSync(path.join(paths.profiles, pd.name), { withFileTypes: true });
      } catch (e) {
        blockers.push(`host admission profiles project ${pd.name} unreadable (${e.code || e.message}); fail closed`);
        continue;
      }
      for (const f of files) {
        if (!f.isFile() || !f.name.toLowerCase().endsWith('.json')) {
          blockers.push(`host admission profiles ${pd.name} contains unexpected entry ${f.name}; fail closed`);
          continue;
        }
        const filePath = path.join(paths.profiles, pd.name, f.name);
        const expectedClass = f.name.slice(0, -5);
        let raw;
        try {
          raw = fs.readFileSync(filePath, 'utf8');
        } catch (e) {
          blockers.push(`host profile ${pd.name}/${f.name} unreadable (${e.code || e.message}); fail closed`);
          continue;
        }
        let profile;
        try {
          profile = JSON.parse(raw);
        } catch (e) {
          blockers.push(`host profile ${pd.name}/${f.name} is corrupt JSON (${e.message}); fail closed (foreign entries are never modified)`);
          continue;
        }
        const problem = profileShapeProblem(profile, { project: pd.name, class: expectedClass });
        if (problem) blockers.push(`host profile ${pd.name}/${f.name} is unsupported/corrupt (${problem}); fail closed`);
      }
    }
  }
  if (fs.existsSync(paths.telemetry)) {
    let projectDirs = [];
    try {
      projectDirs = fs.readdirSync(paths.telemetry, { withFileTypes: true });
    } catch (e) {
      blockers.push(`host admission telemetry unreadable (${e.code || e.message}); fail closed`);
    }
    for (const pd of projectDirs) {
      if (!pd.isDirectory()) {
        blockers.push(`host admission telemetry contains unexpected entry ${pd.name}; fail closed`);
        continue;
      }
      let files = [];
      try {
        files = fs.readdirSync(path.join(paths.telemetry, pd.name), { withFileTypes: true });
      } catch (e) {
        blockers.push(`host admission telemetry project ${pd.name} unreadable (${e.code || e.message}); fail closed`);
        continue;
      }
      for (const f of files) {
        if (!f.isFile() || !f.name.toLowerCase().endsWith('.jsonl')) {
          blockers.push(`host admission telemetry ${pd.name} contains unexpected entry ${f.name}; fail closed`);
          continue;
        }
        let text;
        try {
          text = fs.readFileSync(path.join(paths.telemetry, pd.name, f.name), 'utf8');
        } catch (e) {
          blockers.push(`host telemetry ${pd.name}/${f.name} unreadable (${e.code || e.message}); fail closed`);
          continue;
        }
        const lines = text.split(/\r?\n/).filter((l) => l.trim().length > 0);
        for (let i = 0; i < lines.length; i++) {
          let record;
          try {
            record = JSON.parse(lines[i]);
          } catch (e) {
            blockers.push(`host telemetry ${pd.name}/${f.name} line ${i + 1} is corrupt JSON (${e.message}); fail closed`);
            continue;
          }
          if (!isPlainObject(record) || record.schema !== HOST_ADMISSION_DTO || !TELEMETRY_KINDS.has(record.kind) || typeof record.project !== 'string' || !record.project.trim() || typeof record.at !== 'string' || Number.isNaN(Date.parse(record.at))) {
            blockers.push(`host telemetry ${pd.name}/${f.name} line ${i + 1} is unsupported/corrupt (DTO ${HOST_ADMISSION_DTO}); fail closed`);
          }
        }
      }
    }
  }
  return blockers;
}

function appendOwnTelemetry(root, record) {
  const paths = admissionRootPaths(root);
  fs.mkdirSync(paths.ownTelemetry, { recursive: true });
  fs.appendFileSync(path.join(paths.ownTelemetry, 'sessions.jsonl'), JSON.stringify(record) + '\n', 'utf8');
}

function emptyPendingTotals() {
  return { cpuCores: 0, ramBytes: 0, gpuUtilPct: 0, vramBytes: 0, diskIoPct: 0, writeBytes: 0, writeBytesByVolume: new Map(), sources: [] };
}

function addPending(totals, pending, volumeKey, sourceLabel) {
  totals.cpuCores += pending.cpuCores || 0;
  totals.ramBytes += pending.ramBytes || 0;
  totals.gpuUtilPct += pending.gpuUtilPct || 0;
  totals.vramBytes += pending.vramBytes || 0;
  totals.diskIoPct += pending.diskIoPct || 0;
  totals.writeBytes += pending.writeBytes || 0;
  if ((pending.writeBytes || 0) > 0) totals.writeBytesByVolume.set(volumeKey, (totals.writeBytesByVolume.get(volumeKey) || 0) + pending.writeBytes);
  totals.sources.push(sourceLabel);
}

function serializePendingTotals(totals) {
  return {
    cpuCores: totals.cpuCores,
    ramBytes: totals.ramBytes,
    gpuUtilPct: totals.gpuUtilPct,
    vramBytes: totals.vramBytes,
    diskIoPct: totals.diskIoPct,
    writeBytes: totals.writeBytes,
    writeBytesByVolume: Object.fromEntries([...totals.writeBytesByVolume.entries()].sort()),
    sources: totals.sources,
  };
}

function probeHeritageKey(demand, worktree) {
  if (demand && typeof demand.volume === 'string' && demand.volume) return volumeKeyForPath(demand.volume);
  if (typeof worktree === 'string' && worktree) return volumeKeyForPath(worktree);
  return null;
}

function evaluateAdaptiveHostAdmission(ctx) {
  const { task, taskId, lane, ownBranch, canonicalLocks, ownedPaths, leaseState, options } = ctx;
  const now = options.now;
  const root = options.hostAdmissionRoot;
  const blockers = [];
  const warnings = [];
  const hostAdmission = {
    active: true,
    revision: '4.10',
    policy: 'measured-hardware-75pct-plus-genuine-concurrency-risk',
    thresholdPct: ADMISSION_THRESHOLD_PCT,
    hostAdmissionRoot: root,
    probe: null,
    demand: null,
    pendingUnreflected: null,
    projection: null,
    reservations: { leases: [], own: [], foreign: [] },
    reservation: null,
    lock: null,
  };
  const out = { blockers, warnings, hostAdmission };
  const add = (message) => {
    if (!blockers.includes(message)) blockers.push(message);
  };
  if (!options.underAdmissionLock) {
    add('adaptive host admission requires the shared admission.lock (internal guard misuse refused)');
    return out;
  }

  // Prohibited scope on the card itself (mock-only preserved; P01/D10 blocked).
  const resourceNames = Array.isArray(task.resources) ? task.resources.map((r) => String(r).trim()) : [];
  for (const r of resourceNames) {
    if (PROHIBITED_RESOURCE_NAMES.has(r)) {
      add(`task ${taskId} declares prohibited resource ${r} (real-provider/financial/production/secret scope is blocked; P01/D10 blocked, mock-only)`);
    }
  }

  // 1. New card demand (explicit task.demand, else GoldSettle class profile in the shared contract).
  const demandClass =
    (typeof task.demandClass === 'string' && task.demandClass.trim()) ||
    (typeof task.parallelClass === 'string' && task.parallelClass.trim()) ||
    'default';
  let demandResult = null;
  let demandSource = null;
  if (task.demand !== undefined) {
    demandResult = normalizeDemand(task.demand, `task ${taskId} demand`);
    demandSource = 'task.demand';
  } else if (!/^[A-Za-z0-9._-]+$/.test(demandClass)) {
    add(`task ${taskId} demandClass ${JSON.stringify(demandClass)} is invalid; fail closed`);
  } else {
    const profilePath = path.join(admissionRootPaths(root).ownProfiles, `${demandClass}.json`);
    let raw = null;
    try {
      raw = fs.readFileSync(profilePath, 'utf8');
    } catch (e) {
      if (e && e.code === 'ENOENT') {
        add(`unknown demand for task ${taskId}: no task.demand and no profile profiles/${GOLDSETTLE_PROJECT}/${demandClass}.json (fail closed)`);
      } else {
        add(`task ${taskId} demand profile unreadable: ${profilePath} (${e.code || e.message}); fail closed`);
      }
    }
    if (raw !== null) {
      let profile = null;
      try {
        profile = JSON.parse(raw);
      } catch (e) {
        add(`task ${taskId} demand profile ${profilePath} is not valid JSON (${e.message}); fail closed`);
      }
      if (profile !== null) {
        const problem = profileShapeProblem(profile, { project: GOLDSETTLE_PROJECT, class: demandClass });
        if (problem) add(`task ${taskId} demand profile ${profilePath} is unsupported/corrupt (${problem}); fail closed`);
        else {
          demandResult = normalizeDemand(profile.demand, `profile ${demandClass} demand`);
          demandSource = `profile:${demandClass}`;
        }
      }
    }
  }
  if (demandResult && !demandResult.ok) add(`unknown demand for task ${taskId}: ${demandResult.problem}; fail closed`);
  if (!demandResult || !demandResult.ok) {
    out.blockers = blockers;
    return out;
  }
  const newDemand = demandResult.demand;
  const newPending = demandResult.pending;
  hostAdmission.demand = { ...newDemand, demandSource };

  const scopeHits = prohibitedDemandScope(newDemand);
  if (scopeHits.length) add(`task ${taskId} demand requests prohibited ${scopeHits.join(', ')} scope (real-provider/financial/production/secret scope is blocked; mock-only)`);
  if (newDemand.testDb) {
    const dbProblem = testDbProblem(newDemand.testDb, `task ${taskId}`);
    if (dbProblem) add(dbProblem);
  }
  const newPorts = newDemand.ports || [];
  for (const port of newPorts) {
    if (PROTECTED_PORTS.has(port)) add(`task ${taskId} declares protected shared port ${port} (${PROTECTED_PORTS.get(port)}); port collision refused`);
  }
  const worktreeSetting = newDemand.worktree || defaultWorktreeForTask(taskId);
  const newWorktree = normalizeFsPath(worktreeSetting);
  const newWriteVolumeKey = newDemand.volume ? volumeKeyForPath(newDemand.volume) : volumeKeyForPath(worktreeSetting);
  const newSessionId = sessionIdFor(taskId, lane || 'check', ownBranch || 'nobranch');
  const needsGpuNew = newDemand.gpu === true || newDemand.ollama === true || canonicalLocks.has('gpu-model') || resourceNames.includes('ollama');

  const pendingTotals = emptyPendingTotals();
  const processedLeaseKeys = new Set();
  const seenLeaseHolders = new Set();
  let anyActiveGpu = needsGpuNew;
  let anyActiveDiskIo = newDemand.diskIo === true;
  const probePid = options.pid;

  // 2. Active GoldSettle lease registry (legacy leases remain valid but fail closed for projection).
  for (const entry of leaseState) {
    if (entry.corrupt) continue; // already a blocker in the common check
    const lease = entry.lease;
    if (isSelfLease(lease, taskId, lane, ownBranch)) continue;
    if (entry.stale) continue; // stale lease already fails closed in the common check
    const holderKey = `${lease.task}|${lease.lane}|${lease.branch}|${lease.pid}`;
    const holderLabel = `lease ${entry.name} (task ${lease.task} lane ${lease.lane} branch ${lease.branch} pid ${lease.pid})`;
    if (seenLeaseHolders.has(holderKey)) continue;
    seenLeaseHolders.add(holderKey);
    if (lease.resource === 'gpu-model' || lease.resource === 'ollama') anyActiveGpu = true;
    if (lane && lease.lane === lane) add(`duplicate lane ${lane}: ${holderLabel} already uses lane ${lane}`);
    if (ownBranch && lease.branch === ownBranch && lease.task !== taskId) add(`duplicate branch ${ownBranch}: ${holderLabel} already uses branch ${ownBranch}`);
    if (probePid !== undefined && lease.pid === probePid) add(`duplicate live PID ${probePid}: ${holderLabel} already uses this PID`);
    if (lease.demand === undefined) {
      add(`active legacy lease ${entry.name} (task ${lease.task} lane ${lease.lane} branch ${lease.branch}) has no demand/pending reservation: unreflected incremental demand is unknown; fail closed (owner must heartbeat/release or re-acquire with a demand reservation)`);
      hostAdmission.reservations.leases.push({ file: entry.name, task: lease.task, lane: lease.lane, branch: lease.branch, pid: lease.pid, legacy: true });
      continue;
    }
    const leaseDemand = normalizeDemand(lease.demand, `lease ${entry.name} demand`);
    const leasePending = normalizePending(lease.pending, `lease ${entry.name} pending`, { required: true });
    if (!leaseDemand.ok || !leasePending.ok) {
      add(`lease ${entry.name} demand/pending reservation is invalid (${leaseDemand.ok ? leasePending.problem : leaseDemand.problem}); fail closed`);
      continue;
    }
    const ld = leaseDemand.demand;
    const lp = leasePending.pending;
    const scope = prohibitedDemandScope(ld);
    if (scope.length) add(`${holderLabel} requests prohibited ${scope.join(', ')} scope; fail closed`);
    const leaseDbProblem = testDbProblem(lease.testDb === undefined ? ld.testDb : lease.testDb, holderLabel);
    if (leaseDbProblem) add(leaseDbProblem);
    if (lease.testDb && newDemand.testDb && String(lease.testDb).trim().toLowerCase() === newDemand.testDb) {
      add(`test database collision: ${newDemand.testDb} is already reserved by ${holderLabel}`);
    }
    const leasePorts = Array.isArray(lease.ports) ? lease.ports : [];
    const portHits = leasePorts.filter((p) => newPorts.includes(p));
    if (portHits.length) add(`port collision: ${portHits.join(', ')} already reserved by ${holderLabel}`);
    if (lease.worktree && normalizeFsPath(lease.worktree) === newWorktree) {
      add(`worktree collision: ${lease.worktree} is already used by ${holderLabel}`);
    }
    if (needsGpuNew && (ld.gpu || ld.ollama || lease.resource === 'gpu-model' || lease.resource === 'ollama')) {
      add(`GPU/Ollama contention: ${holderLabel} requires GPU/Ollama inference`);
    }
    if (ld.gpu || ld.ollama || lp.gpuUtilPct > 0 || lp.vramBytes > 0) anyActiveGpu = true;
    if (ld.diskIo || lp.diskIoPct > 0) anyActiveDiskIo = true;
    processedLeaseKeys.add(holderKey);
    const pendingVolume = probeHeritageKey(ld, lease.worktree) || newWriteVolumeKey;
    addPending(pendingTotals, lp, pendingVolume, `lease:${entry.name}`);
    hostAdmission.reservations.leases.push({ file: entry.name, task: lease.task, lane: lease.lane, branch: lease.branch, pid: lease.pid, pending: lp, legacy: false });
  }

  // 3. Shared cross-project reservation ledger (own + foreign, read-only for foreign).
  const reservations = readHostReservations(root, now);
  for (const b of reservations.blockers) add(b);
  for (const b of validateHostContractEntries(root)) add(b);
  for (const entry of reservations.entries) {
    const res = entry.reservation;
    const isOwnProject = entry.project === GOLDSETTLE_PROJECT;
    const holderLabel = `host reservation ${entry.project}/${entry.file} (task ${res.task} lane ${res.lane} branch ${res.branch} pid ${res.pid})`;
    if (isOwnProject && isSelfReservation(res, taskId, lane, ownBranch)) continue;
    if (entry.stale) {
      const why = [entry.expired ? `expired at ${res.expiresAt}` : null, !entry.pidAlive ? `pid ${res.pid} is not alive` : null].filter(Boolean).join(', ');
      if (isOwnProject) {
        add(`stale host reservation ${entry.project}/${entry.file} (task ${res.task} lane ${res.lane} pid ${res.pid}; ${why}); explicit recovery required: recover-stale --resource reservation:${entry.sessionId} --actor <owner/integration-steward> --reason <why> --host-admission-root ${root}`);
      } else {
        add(`stale foreign host reservation ${entry.project}/${entry.file} (task ${res.task} lane ${res.lane} pid ${res.pid}; ${why}); foreign entries are read-only and fail closed until the foreign owner/steward clears it`);
      }
      continue;
    }
    const rd = res.demand;
    const rp = res.pending;
    if (isOwnProject) {
      if (res.task === taskId && lane !== null && res.lane !== lane && (ownBranch === null || res.branch === ownBranch)) add(`duplicate task ${taskId}: ${holderLabel} exists`);
      else if (res.task === taskId && ownBranch !== null && res.branch !== ownBranch) add(`duplicate task ${taskId}: ${holderLabel} exists`);
      if (lane && res.lane === lane) add(`duplicate lane ${lane}: ${holderLabel} already uses lane ${lane}`);
      if (ownBranch && res.branch === ownBranch && res.task !== taskId) add(`duplicate branch ${ownBranch}: ${holderLabel} already uses branch ${ownBranch}`);
      if (probePid !== undefined && res.pid === probePid) add(`duplicate live PID ${probePid}: ${holderLabel} already uses this PID`);
      if (res.sessionId === newSessionId) add(`duplicate session ${newSessionId}: ${holderLabel} already exists`);
    }
    const scope = prohibitedDemandScope(rd);
    if (scope.length) add(`${holderLabel} requests prohibited ${scope.join(', ')} scope; fail closed`);
    const resDbProblem = testDbProblem(res.testDb === null ? rd.testDb : res.testDb, holderLabel);
    if (resDbProblem) add(resDbProblem);
    if (res.testDb && newDemand.testDb && String(res.testDb).trim().toLowerCase() === newDemand.testDb) {
      add(`test database collision: ${newDemand.testDb} is already reserved by ${holderLabel}`);
    }
    const resPorts = Array.isArray(res.ports) ? res.ports : [];
    const portHits = resPorts.filter((p) => newPorts.includes(p));
    if (portHits.length) add(`port collision: ${portHits.join(', ')} already reserved by ${holderLabel}`);
    if (res.worktree && normalizeFsPath(res.worktree) === newWorktree) add(`worktree collision: ${res.worktree} is already used by ${holderLabel}`);
    if (needsGpuNew && (rd.gpu || rd.ollama)) add(`GPU/Ollama contention: ${holderLabel} requires GPU/Ollama inference`);
    if (rd.gpu || rd.ollama || rp.gpuUtilPct > 0 || rp.vramBytes > 0) anyActiveGpu = true;
    if (rd.diskIo || rp.diskIoPct > 0) anyActiveDiskIo = true;
    const exclusiveNames = [...(Array.isArray(res.exclusive) ? res.exclusive : []), ...(Array.isArray(res.resources) ? res.resources : [])].map(canonicalResource);
    const lockHits = exclusiveNames.filter((r) => canonicalLocks.has(r));
    if (lockHits.length) add(`shared/exclusive resource conflict across projects: ${[...new Set(lockHits)].join(', ')} is reserved by ${holderLabel}`);
    const pathOverlaps = overlapPathSets(ownedPaths, Array.isArray(res.paths) ? res.paths : []);
    if (pathOverlaps.length) add(`workspace path overlap across projects: ${pathOverlaps.slice(0, 8).join(', ')} with ${holderLabel}`);
    if (isOwnProject && (res.resources || []).length === 0 && (res.exclusive || []).length === 0) {
      add(`${holderLabel} declares no resources/exclusive locks (unsupported reservation); fail closed`);
    }
    const pendingKey = `${res.task}|${res.lane}|${res.branch}|${res.pid}`;
    if (isOwnProject && processedLeaseKeys.has(pendingKey)) {
      hostAdmission.reservations.own.push({ file: entry.file, task: res.task, lane: res.lane, branch: res.branch, pid: res.pid, pending: rp, dedupedWithLease: true });
    } else {
      const pendingVolume = probeHeritageKey(rd, res.worktree) || newWriteVolumeKey;
      addPending(pendingTotals, rp, pendingVolume, `${isOwnProject ? 'reservation' : 'foreign-reservation'}:${entry.project}/${entry.file}`);
      if (isOwnProject) hostAdmission.reservations.own.push({ file: entry.file, task: res.task, lane: res.lane, branch: res.branch, pid: res.pid, pending: rp, dedupedWithLease: false });
      else hostAdmission.reservations.foreign.push({ file: `${entry.project}/${entry.file}`, task: res.task, lane: res.lane, branch: res.branch, pid: res.pid, pending: rp, project: entry.project });
    }
  }

  // 4. Probe (fresh measurement each check/acquire; bounded sampling by default).
  const needsGpu = anyActiveGpu;
  const needsDiskIo = anyActiveDiskIo;
  const neededVolumeSet = new Set([
    volumeKeyForPath(options.repo || REPO_ROOT),
    volumeKeyForPath(os.tmpdir()),
    volumeKeyForPath(options.leasesDir),
    volumeKeyForPath(options.hostAdmissionRoot),
    volumeKeyForPath(worktreeSetting),
    newWriteVolumeKey,
  ]);
  for (const v of pendingTotals.writeBytesByVolume.keys()) neededVolumeSet.add(v);
  const neededVolumes = [...neededVolumeSet].sort();
  let probe = null;
  if (options.probeFile) {
    const loaded = loadProbeFile(options.probeFile, now);
    if (!loaded.ok) add(`unknown host probe: ${loaded.problem}; fail closed`);
    else probe = loaded.probe;
  } else {
    const live = runLiveProbe(neededVolumes, { gpu: needsGpu, diskIo: needsDiskIo });
    for (const err of live.errors) add(`unknown host probe: ${err}; fail closed`);
    if (live.errors.length === 0) {
      const problem = probeSnapshotProblem(live.probe, now);
      if (problem) add(`unknown host probe: ${problem}; fail closed`);
      else probe = live.probe;
    }
    if (!probe) hostAdmission.probe = live.probe;
  }
  if (probe) {
    hostAdmission.probe = {
      source: probe.source || 'file',
      sampledAt: probe.sampledAt,
      cpu: probe.cpu,
      memory: probe.memory,
      gpu: probe.gpu === undefined ? null : probe.gpu,
      disk: probe.disk === undefined ? null : probe.disk,
      volumes: probe.volumes,
    };
  }

  // 5. Projection without double-counting:
  //    measured_current + pending_unreflected + new_incremental <= 0.75 * capacity
  const projection = { thresholdPct: ADMISSION_THRESHOLD_PCT, formula: 'measured_current + pending_unreflected + new_incremental <= 0.75 * capacity', cpu: null, ram: null, gpu: null, diskIo: null, volumes: [], ok: true };
  if (probe) {
    if (probe.cpu && probe.memory) {
      const cores = probe.cpu.cores;
      const busyPct = probe.cpu.busyPct;
      const pendingCpu = pendingTotals.cpuCores;
      const newCpu = newDemand.cpuCores;
      const projectedCpuPct = busyPct + ((pendingCpu + newCpu) * 100) / cores;
      const okCpu = projectedCpuPct <= ADMISSION_THRESHOLD_PCT + 1e-9;
      projection.cpu = {
        cores,
        measuredBusyPct: round4(busyPct),
        pendingUnreflectedCores: pendingCpu,
        newIncrementalCores: newCpu,
        projectedPct: round4(projectedCpuPct),
        thresholdPct: ADMISSION_THRESHOLD_PCT,
        ok: okCpu,
      };
      if (!okCpu) {
        add(`host CPU projection ${projection.cpu.projectedPct}% exceeds ${ADMISSION_THRESHOLD_PCT}% of ${cores} cores (measured ${projection.cpu.measuredBusyPct}% + pending ${pendingCpu} cores + new ${newCpu} cores; active load already in the measurement is not double-counted)`);
      }
      const total = probe.memory.totalBytes;
      const used = probe.memory.usedBytes;
      const pendingRam = pendingTotals.ramBytes;
      const newRam = newDemand.ramBytes;
      const projectedRam = used + pendingRam + newRam;
      const projectedRamPct = (projectedRam / total) * 100;
      const okRam = projectedRamPct <= ADMISSION_THRESHOLD_PCT + 1e-9;
      projection.ram = {
        totalBytes: total,
        measuredUsedBytes: used,
        measuredUsedPct: round4((used / total) * 100),
        pendingUnreflectedBytes: pendingRam,
        newIncrementalBytes: newRam,
        projectedBytes: projectedRam,
        projectedPct: round4(projectedRamPct),
        thresholdPct: ADMISSION_THRESHOLD_PCT,
        ok: okRam,
      };
      if (!okRam) {
        add(`host RAM projection ${projection.ram.projectedPct}% exceeds ${ADMISSION_THRESHOLD_PCT}% of ${total} bytes (measured used ${used} + pending ${pendingRam} + new ${newRam}; active load already in the measurement is not double-counted)`);
      }
    } else {
      add('unknown host probe: CPU/memory measurement incomplete; fail closed');
    }
    if (needsGpu) {
      if (probe.gpu) {
        const pendingGpu = pendingTotals.gpuUtilPct;
        const newGpuPct = newDemand.gpu ? newDemand.gpuUtilPct : 0;
        const projectedGpuPct = probe.gpu.utilPct + pendingGpu + newGpuPct;
        const pendingVram = pendingTotals.vramBytes;
        const newVram = newDemand.gpu ? newDemand.vramBytes : 0;
        const projectedVram = probe.gpu.vramUsedBytes + pendingVram + newVram;
        const projectedVramPct = (projectedVram / probe.gpu.vramTotalBytes) * 100;
        const okGpu = projectedGpuPct <= ADMISSION_THRESHOLD_PCT + 1e-9 && projectedVramPct <= ADMISSION_THRESHOLD_PCT + 1e-9;
        projection.gpu = {
          required: true,
          measuredUtilPct: round4(probe.gpu.utilPct),
          pendingUnreflectedPct: pendingGpu,
          newIncrementalPct: newGpuPct,
          projectedUtilPct: round4(projectedGpuPct),
          vramTotalBytes: probe.gpu.vramTotalBytes,
          measuredVramUsedBytes: probe.gpu.vramUsedBytes,
          projectedVramBytes: projectedVram,
          projectedVramPct: round4(projectedVramPct),
          thresholdPct: ADMISSION_THRESHOLD_PCT,
          ok: okGpu,
        };
        if (!okGpu) {
          add(`host GPU/VRAM projection exceeds ${ADMISSION_THRESHOLD_PCT}% (GPU ${projection.gpu.projectedUtilPct}% vs ${ADMISSION_THRESHOLD_PCT}%, VRAM ${projection.gpu.projectedVramPct}% vs ${ADMISSION_THRESHOLD_PCT}%; measured + pending + new incremental)`);
        }
      } else {
        add('unknown host probe: GPU utilization/VRAM required (gpu-model or GPU inference involved) but unavailable; fail closed');
      }
    }
    if (needsDiskIo) {
      if (probe.disk) {
        const projectedDiskPct = probe.disk.busyPct + pendingTotals.diskIoPct + newDemand.diskIoPct;
        const okDisk = projectedDiskPct <= ADMISSION_THRESHOLD_PCT + 1e-9;
        projection.diskIo = {
          required: true,
          measuredBusyPct: round4(probe.disk.busyPct),
          measuredReadBytesPerSec: probe.disk.readBytesPerSec,
          measuredWriteBytesPerSec: probe.disk.writeBytesPerSec,
          pendingUnreflectedPct: pendingTotals.diskIoPct,
          newIncrementalPct: newDemand.diskIoPct,
          projectedPct: round4(projectedDiskPct),
          thresholdPct: ADMISSION_THRESHOLD_PCT,
          ok: okDisk,
          note: 'storage occupancy is not workload load; write space is checked against actual free bytes per volume',
        };
        if (!okDisk) {
          add(`host disk I/O projection ${projection.diskIo.projectedPct}% exceeds ${ADMISSION_THRESHOLD_PCT}% (measured ${projection.diskIo.measuredBusyPct}% + pending ${projection.diskIo.pendingUnreflectedPct}% + new ${projection.diskIo.newIncrementalPct}%)`);
        }
      } else {
        add('unknown host probe: disk I/O utilization/throughput required but unavailable; fail closed');
      }
    }
    const writesByVolume = new Map();
    for (const [v, bytes] of pendingTotals.writeBytesByVolume.entries()) writesByVolume.set(v, (writesByVolume.get(v) || 0) + bytes);
    writesByVolume.set(newWriteVolumeKey, (writesByVolume.get(newWriteVolumeKey) || 0) + newDemand.writeBytes);
    for (const vol of neededVolumes) {
      const pv = probe.volumes ? probe.volumes[vol] : null;
      const projectedWrites = writesByVolume.get(vol) || 0;
      const entry = {
        volume: vol,
        projectedWritesBytes: projectedWrites,
        freeBytes: pv ? pv.freeBytes : null,
        totalBytes: pv && pv.totalBytes !== undefined ? pv.totalBytes : null,
        occupancyPct: pv && pv.totalBytes ? round4(((pv.totalBytes - pv.freeBytes) / pv.totalBytes) * 100) : null,
        ok: null,
        note: 'storage occupancy is not workload load; only actual free bytes vs defensible projected writes are compared (no arbitrary fixed disk floor)',
      };
      if (!pv) {
        add(`unknown host probe: volume ${vol} free bytes unavailable; fail closed`);
        entry.ok = false;
      } else if (projectedWrites > pv.freeBytes) {
        add(`projected writes ${projectedWrites} bytes exceed actual free bytes ${pv.freeBytes} bytes on volume ${vol} (no arbitrary fixed disk floor; storage occupancy is not workload load)`);
        entry.ok = false;
      } else {
        entry.ok = true;
      }
      projection.volumes.push(entry);
    }
  } else {
    projection.ok = false;
  }
  projection.ok =
    !blockers.some((b) => b.includes('projection') || b.includes('projected writes') || b.includes('unknown host probe') || b.includes('host GPU') || b.includes('disk I/O projection')) &&
    projection.volumes.every((v) => v.ok !== false);
  hostAdmission.projection = projection;
  hostAdmission.pendingUnreflected = serializePendingTotals(pendingTotals);
  hostAdmission.requirements = { gpu: needsGpu, diskIo: needsDiskIo, volumes: neededVolumes };
  hostAdmission.reservation = {
    sessionId: newSessionId,
    demand: newDemand,
    pending: newPending,
    ports: newPorts,
    testDb: newDemand.testDb,
    worktree: worktreeSetting,
  };
  out.blockers = blockers;
  out.warnings = warnings;
  return out;
}

function isSelfReservation(reservation, taskId, lane, branch) {
  if (reservation.project !== GOLDSETTLE_PROJECT) return false;
  if (reservation.task !== taskId) return false;
  if (lane !== null && reservation.lane !== lane) return false;
  if (branch !== null && reservation.branch !== branch) return false;
  return true;
}

function trackerAdaptiveStateFor(options) {
  try {
    const { tracker } = loadTracker(options.trackerPath);
    return adaptivePolicyState(tracker);
  } catch {
    return { active: false, pendingActivation: false, error: null, loadFailed: true };
  }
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
    pid = undefined,
    probeFile = null,
    hostAdmissionRoot = null,
    underAdmissionLock = false,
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
  const policyState = adaptivePolicyState(tracker);
  const adaptiveActive = policyState.active === true;
  result.adaptiveHostAdmission = adaptiveActive;
  if (policyState.error) blockers.push(policyState.error);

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
  if (adaptiveActive && locks.includes('fixture') && !locks.includes('e2e-real-run')) {
    // Adaptive mode: fixture/harness changes stay serialized against whole L3-real rounds
    // (steward-owned e2e-real-run lock); this is an additive true resource lock, never a cap.
    locks.push('e2e-real-run');
    locks.sort();
  }
  result.requiredLocks = locks;
  result.ownedPaths = extractOwnedPaths(task);
  const canonicalLocks = new Set(locks.map(canonicalResource));

  const maxLanes =
    Number.isInteger(maxLanesOption) && maxLanesOption > 0
      ? maxLanesOption
      : Number.isInteger(tracker.parallelPlan?.maxLanes) && tracker.parallelPlan.maxLanes > 0
        ? tracker.parallelPlan.maxLanes
        : DEFAULT_MAX_LANES;
  if (adaptiveActive && maxLanesOption !== null) {
    warnings.push('--max-lanes ignored in adaptive host-admission mode (no arbitrary fixed lane/session/worker count; admission is measured hardware <=75% plus genuine concurrency risk)');
  }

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

  if (adaptiveActive) {
    const adaptiveResult = evaluateAdaptiveHostAdmission({
      tracker,
      task,
      taskId,
      lane,
      ownBranch,
      canonicalLocks,
      ownedPaths: result.ownedPaths,
      leaseState,
      options: { ...options, now, repo, leasesDir, hostAdmissionRoot, probeFile, pid, underAdmissionLock },
    });
    for (const blocker of adaptiveResult.blockers) blockers.push(blocker);
    for (const warning of adaptiveResult.warnings) warnings.push(warning);
    result.hostAdmission = adaptiveResult.hostAdmission;
  } else if (otherActiveTasks.size >= maxLanes) {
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
  const ha = result.hostAdmission;
  if (ha && ha.active) {
    if (ha.probe) {
      const cpu = ha.probe.cpu ? `${ha.probe.cpu.busyPct.toFixed(2)}%` : 'n/a';
      const ram = ha.probe.memory ? `${((ha.probe.memory.usedBytes / ha.probe.memory.totalBytes) * 100).toFixed(2)}%` : 'n/a';
      const gpu = ha.probe.gpu ? `${ha.probe.gpu.utilPct}%` : 'n/a';
      const disk = ha.probe.disk ? `${ha.probe.disk.busyPct}%` : 'n/a';
      console.log(`Host probe (${ha.probe.source}, ${ha.probe.sampledAt}): cpu=${cpu} ram=${ram} gpu=${gpu} diskIo=${disk}`);
    }
    if (ha.projection) {
      const p = ha.projection;
      const parts = [];
      if (p.cpu) parts.push(`CPU=${p.cpu.projectedPct}%`);
      if (p.ram) parts.push(`RAM=${p.ram.projectedPct}%`);
      if (p.gpu) parts.push(`GPU=${p.gpu.projectedUtilPct}% VRAM=${p.gpu.projectedVramPct}%`);
      if (p.diskIo) parts.push(`diskIo=${p.diskIo.projectedPct}%`);
      for (const v of p.volumes || []) {
        parts.push(`${v.volume}:free=${v.freeBytes === null ? 'unknown' : v.freeBytes},writes=${v.projectedWritesBytes}`);
      }
      console.log(`Adaptive projection (<=${ha.thresholdPct}%): ${parts.join(' ') || 'n/a'}`);
    }
    if (ha.lock && ha.lock.holder) {
      console.log(`Host admission lock: ${ha.lock.holder} pid=${ha.lock.pid} until ${ha.lock.expiresAt}`);
    }
  }
  console.log(`Leases dir: ${result.leasesDir}`);
}

function lockRefusalResult(options, blocker) {
  return {
    schema: CHECK_SCHEMA,
    decision: 'REFUSE',
    task: options.taskId ?? null,
    blockers: [blocker],
    warnings: [],
    checkpoints: [],
    activeLeases: [],
    leasesDir: options.leasesDir,
    tracker: options.trackerPath,
    repo: options.repo,
    lane: options.lane,
    branch: options.branch,
    now: options.now.toISOString(),
    hostAdmission: { active: true, lock: { ok: false, blocker } },
  };
}

function runCheck(options) {
  const policyState = trackerAdaptiveStateFor(options);
  if (policyState.active) {
    const lockResult = acquireAdmissionLock(options, { taskId: options.taskId, lane: options.lane, branch: options.branch });
    if (!lockResult.ok) {
      printCheckResult(lockRefusalResult(options, lockResult.blocker), options.json);
      return 2;
    }
    try {
      const result = evaluateTask({ ...options, underAdmissionLock: true });
      if (result.hostAdmission) {
        result.hostAdmission.lock = { holder: `${GOLDSETTLE_PROJECT}:${options.taskId || 'check'}`, pid: lockResult.lock.pid, acquiredAt: lockResult.lock.acquiredAt, expiresAt: lockResult.lock.expiresAt };
      }
      printCheckResult(result, options.json);
      return result.decision === 'ALLOW' ? 0 : 2;
    } finally {
      releaseAdmissionLock(lockResult.lock);
    }
  }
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

function runAdaptiveAcquire(options) {
  const { flags, now, taskId, lane, branch, leasesDir, pid } = options;
  const ttlSeconds = options.ttlSeconds !== undefined ? options.ttlSeconds : (flags['ttl-seconds'] !== undefined ? flags['ttl-seconds'] : DEFAULT_TTL_SECONDS);
  const lockResult = acquireAdmissionLock(options, { taskId, lane, branch });
  if (!lockResult.ok) {
    const refused = lockRefusalResult(options, lockResult.blocker);
    refused.command = 'acquire';
    printCheckResult(refused, options.json);
    return 2;
  }
  const rootPaths = admissionRootPaths(options.hostAdmissionRoot);
  const createdPaths = [];
  const leaseBackups = [];
  let reservationPath = null;
  let reservationBackupRaw = null;
  let reservationExisted = false;
  let registryCreated = false;
  const rollback = () => {
    for (const p of createdPaths) {
      try {
        fs.unlinkSync(p);
      } catch {
        /* best effort rollback of newly created leases only */
      }
    }
    for (const backup of leaseBackups) {
      try {
        fs.writeFileSync(backup.path, backup.raw, 'utf8');
      } catch {
        /* best effort restore of refreshed lease */
      }
    }
    if (reservationPath) {
      try {
        if (registryCreated) fs.unlinkSync(reservationPath);
        else if (reservationExisted && reservationBackupRaw !== null) fs.writeFileSync(reservationPath, reservationBackupRaw, 'utf8');
      } catch {
        /* best effort rollback of the new reservation only */
      }
    }
  };
  try {
    const evaluation = evaluateTask({ ...options, lane, branch, pid, underAdmissionLock: true });
    if (evaluation.decision !== 'ALLOW') {
      printCheckResult(evaluation, options.json);
      return 2;
    }
    const ha = evaluation.hostAdmission;
    const reservation = ha && ha.reservation;
    if (!reservation || !reservation.demand || !reservation.sessionId) {
      const refused = { ...evaluation, decision: 'REFUSE', blockers: [...evaluation.blockers, 'adaptive admission produced no demand reservation (fail closed)'] };
      printCheckResult(refused, options.json);
      return 2;
    }
    const leaseResources = evaluation.requiredLocks.length > 0 ? evaluation.requiredLocks : [`task:${taskId}`];
    fs.mkdirSync(leasesDir, { recursive: true });
    const acquired = [];
    const refreshed = [];
    for (const resource of leaseResources) {
      const targetPath = leasePathFor(leasesDir, resource);
      let existing = null;
      if (fs.existsSync(targetPath)) {
        const entries = readLeaseEntries(leasesDir).filter((e) => path.resolve(e.path) === path.resolve(targetPath));
        const entry = entries[0];
        if (!entry || entry.error) {
          throw new Error(`lease acquisition race: existing lease file ${path.basename(targetPath)} is corrupt (${entry ? entry.error : 'unreadable'}); explicit recovery required`);
        }
        if (!(entry.lease.task === taskId && entry.lease.lane === lane && entry.lease.branch === branch)) {
          throw new Error(`lease acquisition race: ${resource} is already held by task ${entry.lease.task} lane ${entry.lease.lane} branch ${entry.lease.branch}`);
        }
        existing = entry;
      }
      const lease = leaseObject({
        resource,
        taskId,
        lane,
        branch,
        pid,
        now,
        ttlSeconds: existing ? (ttlSeconds || existing.lease.ttlSeconds) : ttlSeconds,
        acquiredAt: existing && existing.lease.acquiredAt ? existing.lease.acquiredAt : now.toISOString(),
      });
      lease.demand = reservation.demand;
      lease.pending = reservation.pending;
      lease.ports = reservation.ports;
      lease.testDb = reservation.testDb;
      lease.worktree = reservation.worktree;
      if (existing) {
        leaseBackups.push({ path: targetPath, raw: fs.readFileSync(targetPath, 'utf8') });
        fs.writeFileSync(targetPath, JSON.stringify(lease, null, 2) + '\n', 'utf8');
        refreshed.push({ resource, path: targetPath, expiresAt: lease.expiresAt });
      } else {
        const created = writeNewLeaseAtomic(targetPath, lease);
        if (!created) throw new Error(`lease acquisition race: ${resource} was acquired concurrently`);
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
    // Shared cross-project reservation (own GoldSettle namespace only; foreign untouched).
    reservationPath = path.join(rootPaths.ownRegistry, `${reservation.sessionId}.json`);
    let existingReservation = null;
    if (fs.existsSync(reservationPath)) {
      reservationExisted = true;
      reservationBackupRaw = fs.readFileSync(reservationPath, 'utf8');
      let existing = null;
      let parseError = null;
      try {
        existing = JSON.parse(reservationBackupRaw);
      } catch (e) {
        parseError = e.message;
      }
      const problem = parseError ? `invalid JSON (${parseError})` : reservationShapeProblem(existing, { project: GOLDSETTLE_PROJECT, sessionId: reservation.sessionId });
      if (problem) throw new Error(`host reservation ${path.basename(reservationPath)} exists and is corrupt/unsupported (${problem}); explicit recovery required`);
      if (!(existing.task === taskId && existing.lane === lane && existing.branch === branch)) {
        throw new Error(`host reservation ${path.basename(reservationPath)} is already held by task ${existing.task} lane ${existing.lane} branch ${existing.branch}`);
      }
      existingReservation = existing;
    }
    const reservationObj = {
      schema: HOST_ADMISSION_DTO,
      kind: 'reservation',
      project: GOLDSETTLE_PROJECT,
      sessionId: reservation.sessionId,
      task: taskId,
      lane,
      branch,
      pid,
      worktree: reservation.worktree,
      createdAt: existingReservation ? existingReservation.createdAt : now.toISOString(),
      heartbeatAt: now.toISOString(),
      expiresAt: new Date(now.getTime() + ttlSeconds * 1000).toISOString(),
      ttlSeconds,
      demand: reservation.demand,
      pending: reservation.pending,
      ports: reservation.ports,
      testDb: reservation.testDb,
      resources: leaseResources,
      exclusive: leaseResources,
      paths: evaluation.ownedPaths,
    };
    if (reservationExisted) {
      fs.writeFileSync(reservationPath, JSON.stringify(reservationObj, null, 2) + '\n', 'utf8');
    } else {
      const created = writeNewLeaseAtomic(reservationPath, reservationObj);
      if (!created) throw new Error('host reservation acquisition race: already created concurrently');
      registryCreated = true;
    }
    appendOwnTelemetry(options.hostAdmissionRoot, {
      schema: HOST_ADMISSION_DTO,
      kind: 'admission-sample',
      project: GOLDSETTLE_PROJECT,
      sessionId: reservation.sessionId,
      task: taskId,
      lane,
      branch,
      pid,
      at: now.toISOString(),
      decision: 'ALLOW',
      probe: ha.probe
        ? { source: ha.probe.source, sampledAt: ha.probe.sampledAt, cpu: ha.probe.cpu, memory: ha.probe.memory, gpu: ha.probe.gpu, disk: ha.probe.disk }
        : null,
      demand: reservation.demand,
      pending: reservation.pending,
      projection: ha.projection,
      locks: leaseResources,
    });
    if (evaluation.hostAdmission) {
      evaluation.hostAdmission.lock = { holder: `${GOLDSETTLE_PROJECT}:${taskId}`, pid: lockResult.lock.pid, acquiredAt: lockResult.lock.acquiredAt, expiresAt: lockResult.lock.expiresAt };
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
      sessionId: reservation.sessionId,
      reservationPath,
    };
    if (options.json) {
      console.log(JSON.stringify(out, null, 2));
    } else {
      console.log(`ALLOW task ${taskId} (acquired leases)`);
      for (const a of acquired) console.log(`  acquired ${a.resource} -> ${a.path} (expires ${a.expiresAt})`);
      for (const r of refreshed) console.log(`  refreshed ${r.resource} -> ${r.path} (expires ${r.expiresAt})`);
      console.log(`  host reservation -> ${reservationPath}`);
      for (const w of out.warnings) console.log(`  warning: ${w}`);
      console.log(`Leases dir: ${leasesDir}`);
    }
    return 0;
  } catch (error) {
    rollback();
    const message = error instanceof Error ? error.message : String(error);
    const refused = {
      schema: CHECK_SCHEMA,
      decision: 'REFUSE',
      command: 'acquire',
      task: taskId,
      blockers: [message],
      warnings: [],
      activeLeases: [],
      leasesDir,
      tracker: options.trackerPath,
      repo: options.repo,
      lane,
      branch,
      now: now.toISOString(),
      admissionRoot: options.hostAdmissionRoot,
    };
    printCheckResult(refused, options.json);
    return 2;
  } finally {
    releaseAdmissionLock(lockResult.lock);
  }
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

  if (trackerAdaptiveStateFor(options).active) {
    return runAdaptiveAcquire({ ...options, lane, branch, pid, ttlSeconds });
  }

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

function readOwnReservationFiles(root) {
  const paths = admissionRootPaths(root);
  const out = { exists: fs.existsSync(paths.ownRegistry), entries: [] };
  if (!out.exists) return out;
  let dirEntries = [];
  try {
    dirEntries = fs.readdirSync(paths.ownRegistry, { withFileTypes: true });
  } catch (e) {
    out.entries.push({ file: '<registry>', error: `unreadable (${e.code || e.message})` });
    return out;
  }
  for (const f of dirEntries) {
    if (!f.isFile() || !f.name.toLowerCase().endsWith('.json')) {
      out.entries.push({ file: f.name, error: 'unexpected non-reservation entry' });
      continue;
    }
    const filePath = path.join(paths.ownRegistry, f.name);
    const sessionId = f.name.slice(0, -5);
    let raw;
    try {
      raw = fs.readFileSync(filePath, 'utf8');
    } catch (e) {
      out.entries.push({ file: f.name, filePath, sessionId, error: `unreadable (${e.code || e.message})` });
      continue;
    }
    let reservation;
    try {
      reservation = JSON.parse(raw);
    } catch (e) {
      out.entries.push({ file: f.name, filePath, sessionId, error: `invalid JSON (${e.message})` });
      continue;
    }
    const problem = reservationShapeProblem(reservation, { project: GOLDSETTLE_PROJECT, sessionId });
    if (problem) {
      out.entries.push({ file: f.name, filePath, sessionId, error: problem });
      continue;
    }
    out.entries.push({ file: f.name, filePath, sessionId, reservation });
  }
  out.entries.sort((a, b) => a.file.localeCompare(b.file));
  return out;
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
  // Own host-admission registry reservations (own GoldSettle namespace only; foreign untouched;
  // only when the tracker's adaptive policy is active, so legacy V10 heartbeats are isolated).
  const adaptiveActive = trackerAdaptiveStateFor(options).active;
  const ownRegistry = adaptiveActive ? readOwnReservationFiles(options.hostAdmissionRoot) : { exists: false, entries: [] };
  const ownReservations = [];
  if (ownRegistry.exists) {
    for (const entry of ownRegistry.entries) {
      if (entry.error) {
        blockers.push(`corrupt host reservation file ${entry.file}: ${entry.error} (explicit recovery required before heartbeat)`);
        continue;
      }
      const res = entry.reservation;
      if (res.task !== taskId) continue;
      if (lane !== null && res.lane !== lane) continue;
      if (branch !== null && res.branch !== branch) continue;
      ownReservations.push(entry);
    }
  }
  const out = {
    schema: CHECK_SCHEMA,
    command: 'heartbeat',
    task: taskId,
    decision: blockers.length === 0 ? 'ALLOW' : 'REFUSE',
    blockers,
    warnings,
    updated: [],
    updatedReservations: [],
    leasesDir,
    now: now.toISOString(),
  };
  let lock = null;
  if (ownReservations.length > 0 && blockers.length === 0) {
    const lockResult = acquireAdmissionLock(options, { taskId, lane, branch });
    if (!lockResult.ok) {
      blockers.push(lockResult.blocker);
      out.decision = 'REFUSE';
    } else {
      lock = lockResult.lock;
    }
  }
  try {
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
    for (const entry of ownReservations) {
      const reservation = { ...entry.reservation };
      const ttlSeconds = flags['ttl-seconds'] !== undefined ? flags['ttl-seconds'] : reservation.ttlSeconds;
      if (flags.pid !== undefined) reservation.pid = flags.pid;
      reservation.ttlSeconds = ttlSeconds;
      reservation.heartbeatAt = now.toISOString();
      reservation.expiresAt = new Date(now.getTime() + ttlSeconds * 1000).toISOString();
      fs.writeFileSync(entry.filePath, JSON.stringify(reservation, null, 2) + '\n', 'utf8');
      out.updatedReservations.push({ sessionId: reservation.sessionId, path: entry.filePath, pid: reservation.pid, heartbeatAt: reservation.heartbeatAt, expiresAt: reservation.expiresAt });
    }
  } finally {
    releaseAdmissionLock(lock);
  }
  if (options.json) {
    console.log(JSON.stringify(out, null, 2));
  } else {
    console.log(`ALLOW heartbeat task ${taskId} (${out.updated.length} lease(s) updated${out.updatedReservations.length ? `, ${out.updatedReservations.length} reservation(s)` : ''})`);
    for (const u of out.updated) console.log(`  ${u.resource} -> ${u.path} (expires ${u.expiresAt})`);
    for (const u of out.updatedReservations) console.log(`  reservation ${u.sessionId} -> ${u.path} (expires ${u.expiresAt})`);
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
  // Own-only host-admission reservation release (own GoldSettle namespace only; never foreign;
  // only when the tracker's adaptive policy is active, keeping legacy V10 release isolated).
  const releasedReservations = [];
  const rootPaths = admissionRootPaths(options.hostAdmissionRoot);
  if (trackerAdaptiveStateFor(options).active && fs.existsSync(rootPaths.ownRegistry)) {
    let dirEntries = [];
    try {
      dirEntries = fs.readdirSync(rootPaths.ownRegistry, { withFileTypes: true });
    } catch (e) {
      warnings.push(`host reservation registry unreadable (${e.code || e.message})`);
    }
    for (const f of dirEntries) {
      if (!f.isFile() || !f.name.toLowerCase().endsWith('.json')) continue;
      const filePath = path.join(rootPaths.ownRegistry, f.name);
      let reservation;
      try {
        reservation = JSON.parse(fs.readFileSync(filePath, 'utf8'));
      } catch (e) {
        warnings.push(`corrupt reservation file ${f.name} left untouched: ${e.message}`);
        continue;
      }
      if (!isPlainObject(reservation) || reservation.project !== GOLDSETTLE_PROJECT || reservation.task !== taskId) continue;
      if (lane !== null && reservation.lane !== lane) continue;
      if (branch !== null && reservation.branch !== branch) continue;
      fs.unlinkSync(filePath);
      releasedReservations.push({ sessionId: reservation.sessionId, file: f.name, task: reservation.task, lane: reservation.lane, branch: reservation.branch });
    }
    if (releasedReservations.length > 0) {
      try {
        appendOwnTelemetry(options.hostAdmissionRoot, {
          schema: HOST_ADMISSION_DTO,
          kind: 'release',
          project: GOLDSETTLE_PROJECT,
          task: taskId,
          at: now.toISOString(),
          releasedReservations,
        });
      } catch (e) {
        warnings.push(`release telemetry not recorded: ${e.message}`);
      }
    }
  }
  const out = { schema: CHECK_SCHEMA, command: 'release', task: taskId, decision: 'ALLOW', released, releasedReservations, warnings, leasesDir, now: now.toISOString() };
  if (options.json) {
    console.log(JSON.stringify(out, null, 2));
  } else {
    console.log(`RELEASED task ${taskId} (${released.length} lease(s)${releasedReservations.length ? `, ${releasedReservations.length} reservation(s)` : ''})`);
    for (const r of released) console.log(`  released ${r.resource} (${r.file})`);
    for (const r of releasedReservations) console.log(`  released reservation ${r.sessionId} (${r.file})`);
    for (const w of warnings) console.log(`  warning: ${w}`);
  }
  return 0;
}

function recoverHostAdmissionEntry(options, out, kind) {
  const { flags, now } = options;
  const rootPaths = admissionRootPaths(options.hostAdmissionRoot);
  let targetPath;
  let expected = null;
  if (kind === 'admission-lock') {
    targetPath = rootPaths.lock;
  } else {
    const sessionId = kind;
    if (!/^[A-Za-z0-9._-]+$/.test(sessionId)) {
      out.blockers.push(`invalid reservation sessionId ${JSON.stringify(sessionId)} (own GoldSettle namespace only)`);
      return printRecovery(out, options.json, 2);
    }
    targetPath = path.join(rootPaths.ownRegistry, `${sessionId}.json`);
    expected = { project: GOLDSETTLE_PROJECT, sessionId };
  }
  const label = kind === 'admission-lock' ? 'shared admission lock' : 'host reservation';
  if (!fs.existsSync(targetPath)) {
    out.blockers.push(`no ${label} file at ${targetPath}`);
    return printRecovery(out, options.json, 2);
  }
  let raw;
  try {
    raw = fs.readFileSync(targetPath, 'utf8');
  } catch (e) {
    out.blockers.push(`${label} unreadable at ${targetPath} (${e.code || e.message}); fail closed`);
    return printRecovery(out, options.json, 2);
  }
  let previous = null;
  let corruptError = null;
  try {
    previous = JSON.parse(raw);
    const problem = kind === 'admission-lock' ? admissionLockShapeProblem(previous) : reservationShapeProblem(previous, expected);
    if (problem) corruptError = problem;
  } catch (e) {
    corruptError = `invalid JSON (${e.message})`;
  }
  if (corruptError) {
    if (flags['allow-corrupt'] !== true) {
      out.blockers.push(`${label} file ${path.basename(targetPath)} is corrupt (${corruptError}); pass --allow-corrupt for explicit integration-lane recovery`);
      return printRecovery(out, options.json, 2);
    }
    out.warnings.push(`explicit --allow-corrupt recovery of corrupt ${label} file ${path.basename(targetPath)} (${corruptError})`);
  } else {
    const expired = now.getTime() >= Date.parse(previous.expiresAt);
    const alive = isPidAlive(previous.pid);
    if (!expired && alive) {
      out.blockers.push(`${label} on ${out.resource} is active (project ${previous.project} task ${previous.task || 'n/a'} lane ${previous.lane || 'n/a'} pid ${previous.pid}, expires ${previous.expiresAt}); refusing stale recovery`);
      return printRecovery(out, options.json, 2);
    }
    const why = [expired ? `expired at ${previous.expiresAt}` : null, !alive ? `pid ${previous.pid} is not alive` : null].filter(Boolean).join(', ');
    out.warnings.push(why);
  }
  const record = {
    schema: HOST_ADMISSION_DTO,
    kind: 'recovery',
    project: GOLDSETTLE_PROJECT,
    resource: out.resource,
    actor: out.actor,
    reason: out.reason,
    at: now.toISOString(),
    recoveredAt: now.toISOString(),
    file: path.basename(targetPath),
    previous,
  };
  fs.mkdirSync(rootPaths.ownTelemetry, { recursive: true });
  fs.appendFileSync(path.join(rootPaths.ownTelemetry, 'recoveries.jsonl'), JSON.stringify(record) + '\n', 'utf8');
  fs.unlinkSync(targetPath);
  out.decision = 'ALLOW';
  out.recovered = { resource: out.resource, file: path.basename(targetPath), actor: out.actor, reason: out.reason, recoveredAt: record.recoveredAt };
  return printRecovery(out, options.json, 0);
}

function runRecoverStale(options) {
  const { flags, now, leasesDir } = options;
  const resource = flags.resource;
  const actor = flags.actor;
  const reason = flags.reason;
  if (!resource || !String(resource).trim()) throw new CliError('recover-stale requires --resource <resource>');
  if (!actor || !String(actor).trim()) throw new CliError('recover-stale requires --actor <owner/integration-lane>');
  if (!reason || !String(reason).trim()) throw new CliError('recover-stale requires --reason <text>');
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
  const rawResource = String(resource).trim();
  if (/^(admission-lock|host-admission-lock)$/.test(rawResource)) {
    return recoverHostAdmissionEntry(options, out, 'admission-lock');
  }
  if (rawResource.startsWith('reservation:')) {
    return recoverHostAdmissionEntry(options, out, rawResource.slice('reservation:'.length));
  }
  const targetPath = leasePathFor(leasesDir, resource);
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
  const rootPaths = admissionRootPaths(options.hostAdmissionRoot);
  const hostAdmission = { root: options.hostAdmissionRoot, exists: fs.existsSync(options.hostAdmissionRoot), reservations: [] };
  if (hostAdmission.exists) {
    const registry = readOwnReservationFiles(options.hostAdmissionRoot);
    for (const entry of registry.entries) {
      if (entry.error) {
        hostAdmission.reservations.push({ file: entry.file, status: entry.filePath ? 'corrupt' : 'unexpected', error: entry.error });
        continue;
      }
      const res = entry.reservation;
      const expired = now.getTime() >= Date.parse(res.expiresAt);
      const pidAlive = isPidAlive(res.pid);
      const stale = expired || !pidAlive;
      const staleReasons = [];
      if (expired) staleReasons.push(`expired at ${res.expiresAt}`);
      if (!pidAlive) staleReasons.push(`pid ${res.pid} is not alive`);
      hostAdmission.reservations.push({
        file: entry.file,
        status: stale ? 'stale' : 'active',
        stale,
        staleReasons,
        sessionId: res.sessionId,
        task: res.task,
        lane: res.lane,
        branch: res.branch,
        pid: res.pid,
        expiresAt: res.expiresAt,
      });
    }
  }
  out.hostAdmission = hostAdmission;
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
    if (hostAdmission.reservations.length > 0) {
      console.log(`Host admission reservations (${hostAdmission.root}): ${hostAdmission.reservations.length}`);
      for (const r of hostAdmission.reservations) {
        if (r.status === 'corrupt' || r.status === 'unexpected') console.log(`  ${r.status} ${r.file}: ${r.error}`);
        else console.log(`  ${r.status} ${r.sessionId} task=${r.task} lane=${r.lane} branch=${r.branch} pid=${r.pid} expires=${r.expiresAt}${r.stale ? ` (${r.staleReasons.join(', ')})` : ''}`);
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
  const envRoot = process.env.GOLDSETTLE_HOST_ADMISSION_ROOT && process.env.GOLDSETTLE_HOST_ADMISSION_ROOT.trim();
  const hostAdmissionRoot = flags['host-admission-root']
    ? path.resolve(flags['host-admission-root'])
    : envRoot
      ? path.resolve(envRoot)
      : path.resolve(HOST_ADMISSION_DEFAULT_ROOT);
  if (isInsideRepo(hostAdmissionRoot)) {
    throw new CliError(`refusing host admission root inside the repository: ${hostAdmissionRoot}`);
  }
  const probeFile = flags['probe-file'] ? path.resolve(flags['probe-file']) : null;
  const repo = flags.repo ? path.resolve(flags.repo) : REPO_ROOT;
  return {
    flags,
    json: flags.json === true,
    now,
    trackerPath,
    leasesDir,
    hostAdmissionRoot,
    probeFile,
    repo,
    taskId: flags.task ? String(flags.task).trim() : null,
    lane: flags.lane !== undefined ? String(flags.lane).trim() : null,
    branch: flags.branch !== undefined ? String(flags.branch).trim() : null,
    pid: flags.pid !== undefined ? flags.pid : undefined,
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
  ADMISSION_THRESHOLD_PCT,
  CHECKPOINTS,
  CHECK_SCHEMA,
  DEFAULT_MAX_LANES,
  DEFAULT_TTL_SECONDS,
  GOLDSETTLE_PROJECT,
  HOST_ADMISSION_DEFAULT_ROOT,
  HOST_ADMISSION_DTO,
  HOST_PROBE_SCHEMA,
  LEASE_SCHEMA,
  RECOVERY_SCHEMA,
  CliError,
  adaptivePolicyState,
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
  normalizeDemand,
  normalizePending,
  overlapPathSets,
  parseArgv,
  patternMatchesPath,
  patternsOverlap,
  probeSnapshotProblem,
  readLeaseEntries,
  requiredLocks,
  reservationShapeProblem,
  safeResourceName,
  sessionIdFor,
  testDbProblem,
};
