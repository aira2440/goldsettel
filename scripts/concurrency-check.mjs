#!/usr/bin/env node
// GoldSettle — concurrency safety gate: runtime checker CLI + exclusive lease registry.
// V10 — revision 4.8 (APPROVED 2026-12-30, OWNER-DECISIONS §AA); card V10 (preparatory, tooling only).
// V11 — revision 4.10 (APPROVED, OWNER-DECISIONS §AC); adaptive host-resource admission.
// V12 — revision 4.11 (APPROVED 2027-01-01, OWNER-DECISIONS §AD); canonical v2 host-admission
//       interoperability (PM PROC-05 freeze): exact pmcopilot-host-admission/2.0 wire contract,
//       calibrate from measured telemetry only, released retention / gold-absent lifecycle.
//
// Mandatory runtime preflight before any GoldSettle task starts:
//   node scripts/concurrency-check.mjs --task <ID>
// It reads the authoritative tracker (status, dependsOn, gate evidence, parallel metadata),
// the lease registry outside the repository (%TEMP%/gs-lane-locks/<resource>.json) and the
// active branches/worktrees of the repository, then prints ALLOW or REFUSE with every
// blocker and exits 0 (ALLOW) or 2 (REFUSE). Any uncertainty, unknown task/dependency,
// corrupt or stale lease, missing evidence or failed safety probe fails closed (REFUSE).
//
// Adaptive host admission (revision 4.10, card V11; canonical v2 contract in revision 4.11,
// card V12) is active ONLY when the tracker carries `adaptiveHostAdmissionPolicy.status ===
// "active"` (pending activation; the legacy V10 rules, including parallelPlan.maxLanes,
// apply unchanged otherwise). When active, admission limits are ONLY fresh measured host
// hardware utilization <= 75% per relevant dimension (CPU busy%, RAM used%, GPU utilization/
// VRAM where applicable, disk I/O utilization where applicable, actual free bytes vs
// projected writes) plus genuine concurrency risk. No arbitrary fixed session/lane/worker
// count, no 60% rule, no fixed core/GiB/disk floor. Measured active load is never
// double-counted: only explicit pending/unreflected incremental reservations (canonical
// state `reserved`, effectiveSinceUtc within 120 s, not expired) and the new card's class
// profile demand are added (measured_current + profile_newclass + pending_unreflected <=
// 0.75 * capacity). Storage occupancy is not workload load. Unknown/corrupt/incomplete
// probe, profile, lease or reservation fails closed (REFUSE creates no lease). Host-wide
// observation, projection, admission and reservation commit are serialized by the single
// shared cross-project contract root D:/PMCopilot-Parallel/host-admission/ using the frozen
// canonical v2 wire contract (DTO pmcopilot-host-admission/2.0, one schema id + required
// `kind`; canonical lowercase namespaces pmcopilot|goldsettle; lock nonce 32 hex;
// reservation state reserved|active|released with percent/MB demand; canonical profile and
// per-session telemetry): admission.lock; registry/<project>/<sessionId>.json;
// profiles/<project>/<class>.json; telemetry/<project>/<sessionId>.jsonl. GoldSettle uses
// namespace `goldsettle`; foreign entries are read-only and never modified; v1/legacy/
// unknown/corrupt entries fail closed (no auto-migration). Released entries stay in place
// >= 30 days and are ignored for demand (own-only cleanup after retention). Existing
// %TEMP%/gs-lane-locks/<resource>.json remain the GoldSettle per-resource lease registry.
//
// Lease commands (atomic one-holder-per-resource leases; never auto-steal a stale lease):
//   acquire           check + acquire leases for the task's required resources (atomic wx)
//   heartbeat         extend own lease expiry and, when adaptive mode is active, set own
//                     canonical reservation state active + append a telemetry-sample line
//   release           remove only the leases owned by this task; own canonical reservation
//                     becomes state=released + releasedUtc (retained in place >= 30 days)
//   recover-stale     explicit owner/integration-lane recovery of an expired/dead-pid lease,
//                     the shared admission.lock (--resource admission-lock), or a stale own
//                     GoldSettle reservation (--resource reservation:<sessionId>)
//   calibrate         derive a canonical GoldSettle class profile from genuinely supplied
//                     measured telemetry sessions only (p95 incremental, n >= 3, fresh)
//   cleanup-released  own-only deletion of released reservations after the 30-day retention
//                     (dry-run unless --apply; foreign entries are never touched)
//   status            list leases (and existing GoldSettle host reservations) with state
//
// Usage:
//   node scripts/concurrency-check.mjs --task <ID> [--class <class>] [--json] [--lane <lane>] [--branch <branch>]
//   node scripts/concurrency-check.mjs acquire --task <ID> --lane <lane> --branch <branch> [--class <class>] [--pid <n>] [--ttl-seconds <n>]
//   node scripts/concurrency-check.mjs heartbeat --task <ID> [--lane <lane>] [--branch <branch>] [--pid <n>] [--ttl-seconds <n>]
//   node scripts/concurrency-check.mjs release --task <ID> [--lane <lane>] [--branch <branch>]
//   node scripts/concurrency-check.mjs recover-stale --resource <resource> --actor <who> --reason <why> [--allow-corrupt]
//   node scripts/concurrency-check.mjs calibrate --class <class> --telemetry <session.jsonl>... --max-age-seconds <n> [--json]
//   node scripts/concurrency-check.mjs cleanup-released [--apply] [--json]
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

// Adaptive host admission (revision 4.10 V11; canonical v2 contract revision 4.11 V12).
const ADMISSION_THRESHOLD_PCT = 75;
const HOST_ADMISSION_DTO = 'pmcopilot-host-admission/2.0';
const GOLDSETTLE_PROJECT = 'goldsettle';
const HOST_ADMISSION_DEFAULT_ROOT = 'D:/PMCopilot-Parallel/host-admission';
const HOST_PROBE_SCHEMA = 'goldsettle-host-probe-v1';
const PROBE_MAX_AGE_MS = 60000; // contract sampleTtlSeconds = 60 s (fresh M sample age <= 60 s)
const PROBE_FUTURE_TOLERANCE_MS = 2000;
const PROBE_CPU_SAMPLE_MS = 250;
const ADMISSION_LOCK_TTL_SECONDS = 60; // contract §6 default 60 s
const PROHIBITED_RESOURCE_NAMES = new Set(['real-provider', 'financial-live', 'production', 'secrets', 'external-provider']);
const PROTECTED_PORTS = new Map([
  [5182, 'main application port'],
  [15441, 'shared PostgreSQL port'],
  [12434, 'Ollama inference port'],
]);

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
    resource: 'ocr-contracts',
    match: (p) => p === 'ocr-service/contracts' || p.startsWith('ocr-service/contracts/'),
  },
  {
    resource: 'ocr-extraction',
    match: (p) => p === 'ocr-service/src/extraction' || p.startsWith('ocr-service/src/extraction/'),
  },
  {
    resource: 'ocr-parsing',
    match: (p) => p === 'ocr-service/src/parsing' || p.startsWith('ocr-service/src/parsing/'),
  },
  {
    // V15: generic ocr-service retains Host/Jobs/Storage/Auth/Retention/Segmentation/
    // Observability/Confidence/migrations/solution/csproj/README paths; the project-scoped
    // extraction/parsing/contracts subtrees above are owned by their narrower component locks.
    resource: 'ocr-service',
    match: (p) =>
      p === 'ocr-service' ||
      (p.startsWith('ocr-service/') &&
        !(
          p === 'ocr-service/contracts' ||
          p.startsWith('ocr-service/contracts/') ||
          p === 'ocr-service/src/extraction' ||
          p.startsWith('ocr-service/src/extraction/') ||
          p === 'ocr-service/src/parsing' ||
          p.startsWith('ocr-service/src/parsing/')
        )),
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

const COMMANDS = new Set(['check', 'acquire', 'heartbeat', 'release', 'recover-stale', 'calibrate', 'cleanup-released', 'status']);
const FLAG_SPECS = new Map([
  ['task', { value: true }],
  ['tracker', { value: true }],
  ['leases-dir', { value: true }],
  ['repo', { value: true }],
  ['lane', { value: true }],
  ['branch', { value: true }],
  ['class', { value: true }],
  ['telemetry', { value: true, repeat: true }],
  ['max-age-seconds', { value: true, integer: true }],
  ['apply', { value: false }],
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
    '  node scripts/concurrency-check.mjs calibrate --class <class> --telemetry <session.jsonl>... --max-age-seconds <n> [--json]',
    '  node scripts/concurrency-check.mjs cleanup-released [--apply] [--json]',
    '  node scripts/concurrency-check.mjs status',
    '',
    'Common options: --tracker <path> --leases-dir <dir> --host-admission-root <dir> --probe-file <path> --repo <dir> --class <class> --now <ISO> --max-lanes <n> --skip-branches --json',
    'Lease dir defaults to GOLDSETTLE_LANE_LOCKS_DIR or <OS temp>/gs-lane-locks (never inside the repository).',
    'Host admission root defaults to GOLDSETTLE_HOST_ADMISSION_ROOT or D:/PMCopilot-Parallel/host-admission;',
    'canonical v2 wire contract pmcopilot-host-admission/2.0 (lowercase namespaces pmcopilot|goldsettle, percent + decimal MB).',
    'Adaptive 75%-utilization admission applies only when the tracker adaptiveHostAdmissionPolicy.status is active.',
    'recover-stale also accepts --resource admission-lock or --resource reservation:<sessionId> (own GoldSettle namespace only).',
    'calibrate derives a canonical profile only from supplied measured telemetry sessions (p95 incremental, n >= 3, fresh within --max-age-seconds).',
    'cleanup-released deletes own released reservations only after the 30-day retention; dry-run unless --apply; foreign entries are never touched.',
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
      if (spec.repeat) {
        if (!Array.isArray(flags[name])) flags[name] = [];
        flags[name].push(value);
      } else {
        flags[name] = value;
      }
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
  // Additive Gold-internal concurrency fields (never written into canonical shared files):
  // legacy leases without them stay valid; when present they must be canonical v2 fields
  // (adaptive mode still fails closed on a lease without a matching canonical reservation).
  if (lease.contract !== undefined && lease.contract !== HOST_ADMISSION_DTO) {
    return `contract is ${JSON.stringify(lease.contract)} (expected ${HOST_ADMISSION_DTO}; v1 leases refused)`;
  }
  if (lease.pending !== undefined) {
    return 'pending field is not canonical in a V12 lease (demand comes from canonical reservations)';
  }
  if (lease.demandClass !== undefined || lease.demand !== undefined) {
    if (lease.demandClass === undefined) return 'demand present without canonical demandClass';
    if (!CANONICAL_CLASSES.has(lease.demandClass)) return `demandClass ${JSON.stringify(lease.demandClass)} is not a canonical class`;
    if (lease.demand === undefined) return 'demandClass present without canonical demand';
    const demandProblem = canonicalDemandProblem(lease.demand, 'lease demand', { nullableDims: false });
    if (demandProblem) return demandProblem;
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

// ---------- adaptive host-resource admission — canonical v2 contract (revision 4.11, card V12) ----------
//
// Normative frozen wire contract (PM PROC-05, 2027-01-01):
//   D:/Project/jira/docs/acceptance/HOST-ADMISSION-CONTRACT-V2.md (schema pmcopilot-host-admission/2.0)
// One schema id and a required `kind` for every shared-root JSON file/line; canonical lowercase
// namespaces `pmcopilot` / `goldsettle`; lock body with a 32-hex `nonce`; reservation state
// reserved|active|released with percent (*Pct 0..100) and decimal-MB (*MB) demand; canonical
// measured-telemetry profile (samples.n >= 3) and per-session telemetry/<project>/<sessionId>.jsonl.
// Any v1/legacy/unknown/corrupt field, casing, unit, namespace or schema id fails closed and stays
// read-only (no auto-migration, no silent deletion, foreign entries never modified).

const CANONICAL_NAMESPACES = new Set(['pmcopilot', 'goldsettle']);
const CANONICAL_CLASSES = new Set(['db-free-engineering', 'runtime-engineering', 'e2e', 'non-engineering']);
const RESERVATION_STATES = new Set(['reserved', 'active', 'released']);
const GOLD_TOOL_VERSION = 'goldsettle-host-admission-2.0';
const RELEASED_ENTRY_RETENTION_DAYS = 30;
const REFLECTION_WINDOW_SECONDS = 120;
const SAMPLE_TTL_SECONDS = 60;
const PROFILE_MIN_SAMPLES = 3;
const UTC_TS_RE = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?Z$/;
const SESSION_ID_RE = /^[A-Za-z0-9._-]{1,80}$/;
const NONCE_RE = /^[0-9a-f]{32}$/;
const CANONICAL_DEMAND_FIELDS = ['cpuPct', 'ramPct', 'gpuPct', 'vramPct', 'diskIoPct', 'diskWriteMB'];
const LOCK_FIELDS = ['schema', 'kind', 'project', 'sessionId', 'card', 'lane', 'nonce', 'pid', 'acquiredAtUtc', 'heartbeatUtc', 'expiresAtUtc', 'ttlSeconds'];
const RESERVATION_REQUIRED_FIELDS = ['schema', 'kind', 'project', 'sessionId', 'card', 'lane', 'class', 'state', 'createdAtUtc', 'effectiveSinceUtc', 'heartbeatUtc', 'expiresAtUtc', 'ttlSeconds', 'demand', 'baseSample', 'host', 'toolVersion'];
const RESERVATION_OPTIONAL_FIELDS = ['pending', 'releasedUtc'];
const PROFILE_FIELDS = ['schema', 'kind', 'project', 'class', 'demand', 'samples', 'computedAtUtc', 'source', 'toolVersion'];
const TELEMETRY_SAMPLE_FIELDS = ['schema', 'kind', 'project', 'sessionId', 'card', 'sampledAtUtc', 'sample'];
const TELEMETRY_RELEASE_FIELDS = ['schema', 'kind', 'project', 'sessionId', 'card', 'releasedAtUtc'];
const SAMPLE_FIELDS = ['cpuPct', 'ramUsedPct', 'ramFreeMB', 'gpuPct', 'vramPct', 'diskFreeMB', 'diskIoPct', 'logicalCpu', 'ramTotalMB', 'gpuPresent'];
const BASE_SAMPLE_FIELDS = ['cpuPct', 'ramUsedPct', 'gpuPct', 'vramPct', 'diskFreeMB'];
const HOST_FIELDS = ['logicalCpu', 'ramTotalMB', 'gpuPresent'];
const PENDING_ITEM_FIELDS = ['cpuPct', 'ramPct', 'gpuPct', 'vramPct', 'diskIoPct', 'diskWriteMB', 'sinceUtc'];
const ZERO_PENDING = Object.freeze({ cpuPct: 0, ramPct: 0, gpuPct: 0, vramPct: 0, diskIoPct: 0, diskWriteMB: 0 });

function isPlainObject(value) {
  return value !== null && typeof value === 'object' && !Array.isArray(value);
}

function isFiniteNumber(value) {
  return typeof value === 'number' && Number.isFinite(value);
}

function round4(value) {
  return Math.round(value * 10000) / 10000;
}

function round3(value) {
  return Math.round(value * 1000) / 1000;
}

function isUtcTimestamp(value) {
  return typeof value === 'string' && UTC_TS_RE.test(value) && !Number.isNaN(Date.parse(value));
}

function isPctValue(value, nullable = false) {
  if (value === null) return nullable;
  return isFiniteNumber(value) && value >= 0 && value <= 100;
}

function isMbValue(value) {
  return isFiniteNumber(value) && value >= 0;
}

function exactFieldsProblem(obj, required, optional, label) {
  const allowed = new Set([...required, ...optional]);
  for (const key of Object.keys(obj)) {
    if (!allowed.has(key)) return `${label} has unknown/unsupported field ${key} (capacity:registry; fail closed)`;
  }
  for (const field of required) {
    if (!Object.prototype.hasOwnProperty.call(obj, field)) return `${label} missing required field ${field} (capacity:registry; fail closed)`;
  }
  return null;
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

function canonicalNamespaceProblem(value) {
  if (typeof value !== 'string' || !value) return 'project/namespace missing';
  if (CANONICAL_NAMESPACES.has(value)) return null;
  const legacy = value === 'PMCopilot' || value === 'GoldSettle';
  return `namespace ${JSON.stringify(value)} is ${legacy ? 'legacy v1 casing (retired; no auto-migration)' : 'unknown'} (canonical lowercase namespaces: pmcopilot, goldsettle; capacity:registry)`;
}

function canonicalDemandProblem(demand, label, { nullableDims = true } = {}) {
  if (!isPlainObject(demand)) return `${label} is not an object`;
  const f = exactFieldsProblem(demand, CANONICAL_DEMAND_FIELDS, [], label);
  if (f) return f;
  if (!isPctValue(demand.cpuPct) || !isPctValue(demand.ramPct)) return `${label} cpuPct/ramPct must be finite percent 0..100`;
  for (const key of ['gpuPct', 'vramPct', 'diskIoPct']) {
    if (!isPctValue(demand[key], nullableDims)) return `${label}.${key} must be finite percent 0..100${nullableDims ? ' or null' : ''}`;
  }
  if (!isMbValue(demand.diskWriteMB)) return `${label}.diskWriteMB must be finite decimal MB >= 0 (no bytes/cores fields)`;
  return null;
}

function canonicalPendingItemProblem(item, label) {
  if (!isPlainObject(item)) return `${label} is not an object`;
  const f = exactFieldsProblem(item, PENDING_ITEM_FIELDS, [], label);
  if (f) return f;
  if (!isPctValue(item.cpuPct) || !isPctValue(item.ramPct)) return `${label} cpuPct/ramPct must be finite percent 0..100`;
  for (const key of ['gpuPct', 'vramPct', 'diskIoPct']) {
    if (!isPctValue(item[key], true)) return `${label}.${key} must be finite percent 0..100 or null`;
  }
  if (!isMbValue(item.diskWriteMB)) return `${label}.diskWriteMB must be finite decimal MB >= 0`;
  if (!isUtcTimestamp(item.sinceUtc)) return `${label}.sinceUtc must be UTC ISO-8601 ending in Z`;
  return null;
}

function canonicalBaseSampleProblem(baseSample, label) {
  if (!isPlainObject(baseSample)) return `${label} is not an object`;
  const f = exactFieldsProblem(baseSample, BASE_SAMPLE_FIELDS, [], label);
  if (f) return f;
  if (!isPctValue(baseSample.cpuPct) || !isPctValue(baseSample.ramUsedPct)) return `${label} cpuPct/ramUsedPct must be finite percent 0..100`;
  if (!isPctValue(baseSample.gpuPct, true) || !isPctValue(baseSample.vramPct, true)) return `${label} gpuPct/vramPct must be finite percent 0..100 or null`;
  if (!isMbValue(baseSample.diskFreeMB)) return `${label}.diskFreeMB must be finite decimal MB >= 0`;
  return null;
}

function canonicalHostProblem(host, label) {
  if (!isPlainObject(host)) return `${label} is not an object`;
  const f = exactFieldsProblem(host, HOST_FIELDS, [], label);
  if (f) return f;
  if (!Number.isInteger(host.logicalCpu) || host.logicalCpu <= 0) return `${label}.logicalCpu must be a positive integer`;
  if (!isMbValue(host.ramTotalMB) || host.ramTotalMB <= 0) return `${label}.ramTotalMB must be finite decimal MB > 0`;
  if (typeof host.gpuPresent !== 'boolean') return `${label}.gpuPresent must be a boolean`;
  return null;
}

function canonicalProfileProblem(profile, expected) {
  if (!isPlainObject(profile)) return 'profile is not an object';
  if (profile.schema !== HOST_ADMISSION_DTO) return `schema is ${JSON.stringify(profile.schema)} (expected ${HOST_ADMISSION_DTO}; v1/unknown schema ids refused)`;
  if (profile.kind !== 'profile') return `kind is ${JSON.stringify(profile.kind)} (expected profile)`;
  const f = exactFieldsProblem(profile, PROFILE_FIELDS, [], 'profile');
  if (f) return f;
  const ns = canonicalNamespaceProblem(profile.project);
  if (ns) return ns;
  if (expected && expected.project !== undefined && profile.project !== expected.project) return `project ${profile.project} does not match directory ${expected.project}`;
  if (!CANONICAL_CLASSES.has(profile.class)) return `class ${JSON.stringify(profile.class)} is not canonical (allowed: ${[...CANONICAL_CLASSES].join(', ')})`;
  if (expected && expected.class !== undefined && profile.class !== expected.class) return `class ${profile.class} does not match file name ${expected.class}`;
  const d = canonicalDemandProblem(profile.demand, 'profile demand', { nullableDims: false });
  if (d) return d;
  if (!isPlainObject(profile.samples)) return 'profile samples is not an object';
  const sf = exactFieldsProblem(profile.samples, ['n', 'minSamples'], [], 'profile samples');
  if (sf) return sf;
  if (!Number.isInteger(profile.samples.n) || profile.samples.n < 0) return 'profile samples.n must be a non-negative integer';
  if (profile.samples.minSamples !== PROFILE_MIN_SAMPLES) return `profile samples.minSamples must be ${PROFILE_MIN_SAMPLES}`;
  if (!isUtcTimestamp(profile.computedAtUtc)) return 'profile computedAtUtc must be UTC ISO-8601 ending in Z';
  if (profile.source !== 'measured-telemetry') return `profile source must be "measured-telemetry" (got ${JSON.stringify(profile.source)})`;
  if (typeof profile.toolVersion !== 'string' || !profile.toolVersion.trim()) return 'profile toolVersion missing';
  return null;
}

function canonicalReservationProblem(reservation, expected) {
  if (!isPlainObject(reservation)) return 'reservation is not an object';
  if (reservation.schema !== HOST_ADMISSION_DTO) return `schema is ${JSON.stringify(reservation.schema)} (expected ${HOST_ADMISSION_DTO}; v1/unknown schema ids refused)`;
  if (reservation.kind !== 'reservation') return `kind is ${JSON.stringify(reservation.kind)} (expected reservation)`;
  const f = exactFieldsProblem(reservation, RESERVATION_REQUIRED_FIELDS, RESERVATION_OPTIONAL_FIELDS, 'reservation');
  if (f) return f;
  const ns = canonicalNamespaceProblem(reservation.project);
  if (ns) return ns;
  if (typeof reservation.sessionId !== 'string' || !SESSION_ID_RE.test(reservation.sessionId)) return 'sessionId missing or not matching ^[A-Za-z0-9._-]{1,80}$';
  if (typeof reservation.card !== 'string' || !reservation.card.trim()) return 'card missing';
  if (typeof reservation.lane !== 'string' || !reservation.lane.trim()) return 'lane missing';
  if (!CANONICAL_CLASSES.has(reservation.class)) return `class ${JSON.stringify(reservation.class)} is not canonical (allowed: ${[...CANONICAL_CLASSES].join(', ')})`;
  if (!RESERVATION_STATES.has(reservation.state)) return `state ${JSON.stringify(reservation.state)} is not canonical (allowed: reserved, active, released; no starting)`;
  if (reservation.state === 'released') {
    if (!isUtcTimestamp(reservation.releasedUtc)) return 'releasedUtc is required when state = released and must be UTC ISO-8601 ending in Z';
  } else if (reservation.releasedUtc !== undefined) {
    return 'releasedUtc present while state is not released';
  }
  for (const field of ['createdAtUtc', 'effectiveSinceUtc', 'heartbeatUtc', 'expiresAtUtc']) {
    if (!isUtcTimestamp(reservation[field])) return `${field} must be UTC ISO-8601 ending in Z`;
  }
  if (!Number.isInteger(reservation.ttlSeconds) || reservation.ttlSeconds <= 0) return 'ttlSeconds must be a positive integer';
  const d = canonicalDemandProblem(reservation.demand, 'reservation demand', { nullableDims: true });
  if (d) return d;
  const b = canonicalBaseSampleProblem(reservation.baseSample, 'reservation baseSample');
  if (b) return b;
  const h = canonicalHostProblem(reservation.host, 'reservation host');
  if (h) return h;
  if (reservation.pending !== undefined) {
    if (!Array.isArray(reservation.pending)) return 'reservation pending must be an array';
    for (let i = 0; i < reservation.pending.length; i++) {
      const p = canonicalPendingItemProblem(reservation.pending[i], `reservation pending[${i}]`);
      if (p) return p;
    }
  }
  if (typeof reservation.toolVersion !== 'string' || !reservation.toolVersion.trim()) return 'toolVersion missing';
  if (expected) {
    if (expected.project !== undefined && reservation.project !== expected.project) return `project ${reservation.project} does not match directory ${expected.project}`;
    if (expected.sessionId !== undefined && reservation.sessionId !== expected.sessionId) return `sessionId ${reservation.sessionId} does not match file name ${expected.sessionId}`;
  }
  return null;
}

function admissionLockShapeProblem(lock) {
  if (!isPlainObject(lock)) return 'admission lock is not an object';
  if (lock.schema !== HOST_ADMISSION_DTO) return `schema is ${JSON.stringify(lock.schema)} (expected ${HOST_ADMISSION_DTO}; v1/unknown schema ids refused)`;
  if (lock.kind !== 'admission-lock') return `kind is ${JSON.stringify(lock.kind)} (expected admission-lock)`;
  const f = exactFieldsProblem(lock, LOCK_FIELDS, [], 'admission lock');
  if (f) return f;
  const ns = canonicalNamespaceProblem(lock.project);
  if (ns) return ns;
  if (typeof lock.sessionId !== 'string' || !SESSION_ID_RE.test(lock.sessionId)) return 'sessionId missing or not matching ^[A-Za-z0-9._-]{1,80}$';
  if (typeof lock.card !== 'string' || !lock.card.trim()) return 'card missing';
  if (typeof lock.lane !== 'string' || !lock.lane.trim()) return 'lane missing';
  if (typeof lock.nonce !== 'string' || !NONCE_RE.test(lock.nonce)) return 'nonce must be 32 lowercase hex characters';
  if (!Number.isInteger(lock.pid) || lock.pid <= 0) return 'pid missing or invalid';
  for (const field of ['acquiredAtUtc', 'heartbeatUtc', 'expiresAtUtc']) {
    if (!isUtcTimestamp(lock[field])) return `${field} must be UTC ISO-8601 ending in Z`;
  }
  if (!Number.isInteger(lock.ttlSeconds) || lock.ttlSeconds <= 0) return 'ttlSeconds missing or invalid';
  if (Date.parse(lock.expiresAtUtc) - Date.parse(lock.acquiredAtUtc) !== lock.ttlSeconds * 1000) return 'expiresAtUtc must equal acquiredAtUtc + ttlSeconds';
  return null;
}

function canonicalTelemetryRecordProblem(record, expected) {
  if (!isPlainObject(record)) return 'telemetry record is not an object';
  if (record.schema !== HOST_ADMISSION_DTO) return `schema is ${JSON.stringify(record.schema)} (expected ${HOST_ADMISSION_DTO}; v1/unknown schema ids refused)`;
  if (record.kind === 'telemetry-sample') {
    const f = exactFieldsProblem(record, TELEMETRY_SAMPLE_FIELDS, [], 'telemetry-sample');
    if (f) return f;
    const ns = canonicalNamespaceProblem(record.project);
    if (ns) return ns;
    if (typeof record.sessionId !== 'string' || !SESSION_ID_RE.test(record.sessionId)) return 'sessionId missing or invalid';
    if (typeof record.card !== 'string' || !record.card.trim()) return 'card missing';
    if (!isUtcTimestamp(record.sampledAtUtc)) return 'sampledAtUtc must be UTC ISO-8601 ending in Z';
    if (expected && expected.project !== undefined && record.project !== expected.project) return `project ${record.project} does not match directory ${expected.project}`;
    if (expected && expected.sessionId !== undefined && record.sessionId !== expected.sessionId) return `sessionId ${record.sessionId} does not match file name ${expected.sessionId}`;
    const sample = record.sample;
    if (!isPlainObject(sample)) return 'telemetry sample body missing';
    const sf = exactFieldsProblem(sample, SAMPLE_FIELDS, [], 'telemetry sample');
    if (sf) return sf;
    if (!isPctValue(sample.cpuPct) || !isPctValue(sample.ramUsedPct)) return 'telemetry sample cpuPct/ramUsedPct must be finite percent 0..100';
    if (!isMbValue(sample.ramFreeMB) || !isMbValue(sample.diskFreeMB)) return 'telemetry sample ramFreeMB/diskFreeMB must be finite decimal MB >= 0';
    for (const key of ['gpuPct', 'vramPct', 'diskIoPct']) {
      if (!isPctValue(sample[key], true)) return `telemetry sample ${key} must be finite percent 0..100 or null`;
    }
    if (!Number.isInteger(sample.logicalCpu) || sample.logicalCpu <= 0) return 'telemetry sample logicalCpu must be a positive integer';
    if (!isMbValue(sample.ramTotalMB) || sample.ramTotalMB <= 0) return 'telemetry sample ramTotalMB must be finite decimal MB > 0';
    if (typeof sample.gpuPresent !== 'boolean') return 'telemetry sample gpuPresent must be a boolean';
    return null;
  }
  if (record.kind === 'release') {
    const f = exactFieldsProblem(record, TELEMETRY_RELEASE_FIELDS, [], 'release');
    if (f) return f;
    const ns = canonicalNamespaceProblem(record.project);
    if (ns) return ns;
    if (typeof record.sessionId !== 'string' || !SESSION_ID_RE.test(record.sessionId)) return 'sessionId missing or invalid';
    if (typeof record.card !== 'string' || !record.card.trim()) return 'card missing';
    if (!isUtcTimestamp(record.releasedAtUtc)) return 'releasedAtUtc must be UTC ISO-8601 ending in Z';
    if (expected && expected.project !== undefined && record.project !== expected.project) return `project ${record.project} does not match directory ${expected.project}`;
    if (expected && expected.sessionId !== undefined && record.sessionId !== expected.sessionId) return `sessionId ${record.sessionId} does not match file name ${expected.sessionId}`;
    return null;
  }
  return `kind is ${JSON.stringify(record.kind)} (unsupported telemetry kind; canonical kinds are telemetry-sample and release; v1 admission-sample/recovery/probe-sample refused)`;
}

function probeSnapshotProblem(snapshot, now) {
  if (!isPlainObject(snapshot)) return 'probe snapshot is not an object';
  if (snapshot.schema !== HOST_PROBE_SCHEMA) return `probe schema is ${JSON.stringify(snapshot.schema)} (expected ${HOST_PROBE_SCHEMA})`;
  if (typeof snapshot.sampledAt !== 'string' || Number.isNaN(Date.parse(snapshot.sampledAt))) return 'probe sampledAt missing or invalid';
  const age = now.getTime() - Date.parse(snapshot.sampledAt);
  if (age > PROBE_MAX_AGE_MS) return `probe is stale (sampledAt ${snapshot.sampledAt}, age ${age}ms > ${PROBE_MAX_AGE_MS}ms = contract sampleTtlSeconds)`;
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

function ensureOwnRegistryDirs(root) {
  fs.mkdirSync(path.join(root, 'registry', GOLDSETTLE_PROJECT), { recursive: true });
}

function ensureOwnTelemetryDir(root) {
  fs.mkdirSync(path.join(root, 'telemetry', GOLDSETTLE_PROJECT), { recursive: true });
}

function sessionIdFor(taskId, lane, branch) {
  const digest = crypto.createHash('sha256').update(`${taskId}\n${lane}\n${branch}`).digest('hex').slice(0, 12);
  const maxSafe = 80 - 13; // '.' + 12 hex digest
  const safe = `${taskId}--${lane}--${branch}`.replace(/[^A-Za-z0-9._-]/g, '-').replace(/-+/g, '-').slice(0, maxSafe);
  return `${safe}.${digest}`;
}

function writeFileAtomic(filePath, content) {
  const tmp = `${filePath}.tmp-${process.pid}-${Date.now()}-${crypto.randomBytes(4).toString('hex')}`;
  fs.writeFileSync(tmp, content, 'utf8');
  try {
    fs.renameSync(tmp, filePath);
  } catch (error) {
    try {
      fs.unlinkSync(tmp);
    } catch {
      /* best effort */
    }
    if (error && (error.code === 'EEXIST' || error.code === 'EPERM' || error.code === 'EACCES')) {
      try {
        fs.unlinkSync(filePath);
        fs.writeFileSync(filePath, content, 'utf8');
        return;
      } catch {
        /* fall through to throw original */
      }
    }
    throw error;
  }
}

function appendOwnTelemetryLine(root, sessionId, record) {
  const problem = canonicalTelemetryRecordProblem(record, { project: GOLDSETTLE_PROJECT, sessionId });
  if (problem) throw new Error(`refusing to append non-canonical telemetry (${problem})`);
  ensureOwnTelemetryDir(root);
  fs.appendFileSync(path.join(admissionRootPaths(root).ownTelemetry, `${sessionId}.jsonl`), JSON.stringify(record) + '\n', 'utf8');
}

function admissionLockHolderText(lock) {
  return `project ${lock.project} card ${lock.card} lane ${lock.lane} pid ${lock.pid}`;
}

function sleepMs(ms) {
  if (ms > 0) Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0, ms);
}

function acquireAdmissionLock(options, holder) {
  const paths = admissionRootPaths(options.hostAdmissionRoot);
  try {
    fs.mkdirSync(paths.root, { recursive: true });
  } catch (e) {
    return { ok: false, blocker: `host admission root unavailable: ${options.hostAdmissionRoot} (${e.code || e.message}); fail closed` };
  }
  const nowMs = options.now.getTime();
  const nonce = crypto.randomBytes(16).toString('hex');
  const fallbackSessionId = sessionIdFor(holder.taskId || 'check', holder.lane || 'check', holder.branch || 'none');
  const sessionId = typeof holder.sessionId === 'string' && SESSION_ID_RE.test(holder.sessionId) ? holder.sessionId : fallbackSessionId;
  const lock = {
    schema: HOST_ADMISSION_DTO,
    kind: 'admission-lock',
    project: GOLDSETTLE_PROJECT,
    sessionId,
    card: String(holder.taskId || 'check'),
    lane: String(holder.lane || 'check'),
    nonce,
    pid: process.pid,
    acquiredAtUtc: options.now.toISOString(),
    heartbeatUtc: options.now.toISOString(),
    expiresAtUtc: new Date(nowMs + ADMISSION_LOCK_TTL_SECONDS * 1000).toISOString(),
    ttlSeconds: ADMISSION_LOCK_TTL_SECONDS,
  };
  const recoveryHint = `recover-stale --resource admission-lock --actor <owner/integration-steward> --reason <why> --host-admission-root ${options.hostAdmissionRoot}`;
  const deadline = Date.now() + 5000; // contract §6: fresh lock waited on <= 5 s, then REFUSE
  let waited = false;
  for (;;) {
    let fd;
    try {
      fd = fs.openSync(paths.lock, 'wx');
    } catch (error) {
      if (!error || error.code !== 'EEXIST') {
        return { ok: false, blocker: `host admission lock could not be created at ${paths.lock} (${(error && error.code) || (error && error.message)}); fail closed` };
      }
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
        return { ok: false, blocker: `host admission lock corrupt/invalid at ${paths.lock} (${problem}); explicit recovery required: ${recoveryHint} --allow-corrupt` };
      }
      const expired = options.now.getTime() >= Date.parse(existing.expiresAtUtc);
      const alive = isPidAlive(existing.pid);
      if (expired || !alive) {
        const why = [expired ? `expired at ${existing.expiresAtUtc}` : null, !alive ? `pid ${existing.pid} is not alive` : null].filter(Boolean).join(', ');
        return {
          ok: false,
          blocker: `stale host admission lock at ${paths.lock} held by ${admissionLockHolderText(existing)} (${why}); explicit recovery required: ${recoveryHint}`,
        };
      }
      const remaining = deadline - Date.now();
      if (remaining <= 0) {
        return {
          ok: false,
          blocker: `host admission lock held by ${admissionLockHolderText(existing)} until ${existing.expiresAtUtc} (host-wide observation/admission is serialized; retry after holder finishes)`,
        };
      }
      waited = true;
      sleepMs(Math.min(100, remaining));
      continue;
    }
    try {
      fs.writeFileSync(fd, JSON.stringify(lock, null, 2) + '\n', 'utf8');
    } finally {
      fs.closeSync(fd);
    }
    return { ok: true, lock: { ...lock, path: paths.lock, waited } };
  }
}

function releaseAdmissionLock(lock) {
  if (!lock || !lock.path) return;
  try {
    const current = JSON.parse(fs.readFileSync(lock.path, 'utf8'));
    if (
      current &&
      current.schema === HOST_ADMISSION_DTO &&
      current.kind === 'admission-lock' &&
      current.project === GOLDSETTLE_PROJECT &&
      current.sessionId === lock.sessionId &&
      current.nonce === lock.nonce
    ) {
      fs.unlinkSync(lock.path);
    }
  } catch {
    /* never delete another holder's lock; own-only (project+sessionId+nonce) release */
  }
}

function loadOwnProfile(root, demandClass) {
  const profilePath = path.join(admissionRootPaths(root).ownProfiles, `${demandClass}.json`);
  let raw;
  try {
    raw = fs.readFileSync(profilePath, 'utf8');
  } catch (e) {
    if (e && e.code === 'ENOENT') {
      return { ok: false, problem: `missing own class profile profiles/${GOLDSETTLE_PROJECT}/${demandClass}.json (capacity:profile-unknown; no fabricated/default demand)` };
    }
    return { ok: false, problem: `profile unreadable at ${profilePath} (${e.code || e.message}); capacity:profile-unknown; fail closed` };
  }
  let profile;
  try {
    profile = JSON.parse(raw);
  } catch (e) {
    return { ok: false, problem: `profile ${profilePath} is not valid JSON (${e.message}); capacity:profile-unknown; fail closed` };
  }
  const problem = canonicalProfileProblem(profile, { project: GOLDSETTLE_PROJECT, class: demandClass });
  if (problem) return { ok: false, problem: `profile profiles/${GOLDSETTLE_PROJECT}/${demandClass}.json is unsupported/corrupt (${problem}); capacity:profile-unknown; fail closed` };
  if (profile.samples.n < PROFILE_MIN_SAMPLES) {
    return { ok: false, problem: `profile profiles/${GOLDSETTLE_PROJECT}/${demandClass}.json has samples.n=${profile.samples.n} < minSamples=${PROFILE_MIN_SAMPLES} (capacity:profile-unknown; no fabricated/default demand)` };
  }
  return { ok: true, profile, demand: profile.demand, path: profilePath };
}

function readHostReservations(root, now) {
  const paths = admissionRootPaths(root);
  const out = { entries: [], blockers: [], registryExists: false, ownNamespacePresent: false, namespaces: [] };
  if (!fs.existsSync(paths.registry)) return out;
  out.registryExists = true;
  let projectDirs;
  try {
    projectDirs = fs.readdirSync(paths.registry, { withFileTypes: true });
  } catch (e) {
    out.blockers.push(`host admission registry unreadable: ${paths.registry} (${e.code || e.message}); capacity:registry; fail closed`);
    return out;
  }
  for (const pd of projectDirs) {
    if (!pd.isDirectory()) {
      out.blockers.push(`host admission registry contains unexpected non-directory entry ${pd.name}; capacity:registry; fail closed`);
      continue;
    }
    const project = pd.name;
    const nsProblem = canonicalNamespaceProblem(project);
    if (nsProblem) {
      out.blockers.push(`host admission registry namespace directory ${JSON.stringify(project)} is unknown/legacy (${nsProblem}); refused read-only, no auto-migration`);
      continue;
    }
    out.namespaces.push(project);
    if (project === GOLDSETTLE_PROJECT) out.ownNamespacePresent = true;
    const projectDir = path.join(paths.registry, project);
    let files;
    try {
      files = fs.readdirSync(projectDir, { withFileTypes: true });
    } catch (e) {
      out.blockers.push(`host admission registry namespace ${project} unreadable (${e.code || e.message}); capacity:registry; fail closed`);
      continue;
    }
    for (const f of files) {
      if (!f.isFile() || !f.name.toLowerCase().endsWith('.json')) {
        out.blockers.push(`host admission registry ${project} contains unexpected entry ${f.name}; capacity:registry; fail closed`);
        continue;
      }
      const sessionId = f.name.slice(0, -5);
      if (!SESSION_ID_RE.test(sessionId)) {
        out.blockers.push(`host reservation ${project}/${f.name} has invalid sessionId file stem (must match ${SESSION_ID_RE}); capacity:registry; fail closed`);
        continue;
      }
      const filePath = path.join(projectDir, f.name);
      let raw;
      try {
        raw = fs.readFileSync(filePath, 'utf8');
      } catch (e) {
        out.blockers.push(`host reservation ${project}/${f.name} unreadable (${e.code || e.message}); capacity:registry; fail closed`);
        continue;
      }
      let reservation;
      try {
        reservation = JSON.parse(raw);
      } catch (e) {
        const cap = project === GOLDSETTLE_PROJECT ? 'registry' : 'foreign-unknown';
        out.blockers.push(`host reservation ${project}/${f.name} is corrupt JSON (${e.message}); capacity:${cap}; fail closed${project !== GOLDSETTLE_PROJECT ? ' (foreign entries are never modified)' : ''}`);
        continue;
      }
      const problem = canonicalReservationProblem(reservation, { project, sessionId });
      if (problem) {
        const cap = project === GOLDSETTLE_PROJECT ? 'registry' : 'foreign-unknown';
        out.blockers.push(`host reservation ${project}/${f.name} is unsupported/corrupt (${problem}); capacity:${cap}; fail closed${project !== GOLDSETTLE_PROJECT ? ' (foreign entries are never modified)' : ''}`);
        continue;
      }
      const expired = now.getTime() >= Date.parse(reservation.expiresAtUtc);
      const stale = expired && reservation.state !== 'released';
      out.entries.push({ project, file: f.name, path: filePath, reservation, sessionId, expired, stale });
    }
  }
  out.entries.sort((a, b) => `${a.project}/${a.file}`.localeCompare(`${b.project}/${b.file}`));
  return out;
}

function validateHostContractEntries(root) {
  const blockers = [];
  const paths = admissionRootPaths(root);
  for (const [label, dirPath, ext] of [['profiles', paths.profiles, '.json'], ['telemetry', paths.telemetry, '.jsonl']]) {
    if (!fs.existsSync(dirPath)) continue;
    let projectDirs = [];
    try {
      projectDirs = fs.readdirSync(dirPath, { withFileTypes: true });
    } catch (e) {
      blockers.push(`host admission ${label} unreadable (${e.code || e.message}); capacity:registry; fail closed`);
      continue;
    }
    for (const pd of projectDirs) {
      if (!pd.isDirectory()) {
        blockers.push(`host admission ${label} contains unexpected non-directory entry ${pd.name}; capacity:registry; fail closed`);
        continue;
      }
      const project = pd.name;
      const nsProblem = canonicalNamespaceProblem(project);
      if (nsProblem) {
        blockers.push(`host admission ${label} namespace directory ${JSON.stringify(project)} is unknown/legacy (${nsProblem}); refused read-only, no auto-migration`);
        continue;
      }
      let files = [];
      try {
        files = fs.readdirSync(path.join(dirPath, project), { withFileTypes: true });
      } catch (e) {
        blockers.push(`host admission ${label} namespace ${project} unreadable (${e.code || e.message}); capacity:registry; fail closed`);
        continue;
      }
      for (const f of files) {
        if (!f.isFile() || !f.name.toLowerCase().endsWith(ext)) {
          blockers.push(`host admission ${label} ${project} contains unexpected entry ${f.name}; capacity:registry; fail closed`);
          continue;
        }
        const filePath = path.join(dirPath, project, f.name);
        const stem = f.name.slice(0, -ext.length);
        const isForeign = project !== GOLDSETTLE_PROJECT;
        const cap = isForeign ? 'foreign-unknown' : 'registry';
        if (label === 'profiles') {
          if (!CANONICAL_CLASSES.has(stem)) {
            blockers.push(`host profile ${project}/${f.name} class file name ${JSON.stringify(stem)} is not canonical; capacity:${cap}; fail closed`);
            continue;
          }
          let raw;
          try {
            raw = fs.readFileSync(filePath, 'utf8');
          } catch (e) {
            blockers.push(`host profile ${project}/${f.name} unreadable (${e.code || e.message}); capacity:${cap}; fail closed`);
            continue;
          }
          let profile;
          try {
            profile = JSON.parse(raw);
          } catch (e) {
            blockers.push(`host profile ${project}/${f.name} is corrupt JSON (${e.message}); capacity:${cap}; fail closed${isForeign ? ' (foreign entries are never modified)' : ''}`);
            continue;
          }
          const problem = canonicalProfileProblem(profile, { project, class: stem });
          if (problem) {
            blockers.push(`host profile ${project}/${f.name} is unsupported/corrupt (${problem}); capacity:${cap}; fail closed${isForeign ? ' (foreign entries are never modified)' : ''}`);
          }
        } else {
          if (!SESSION_ID_RE.test(stem)) {
            blockers.push(`host telemetry ${project}/${f.name} has invalid sessionId file stem; capacity:${cap}; fail closed`);
            continue;
          }
          let text;
          try {
            text = fs.readFileSync(filePath, 'utf8');
          } catch (e) {
            blockers.push(`host telemetry ${project}/${f.name} unreadable (${e.code || e.message}); capacity:${cap}; fail closed`);
            continue;
          }
          const lines = text.split(/\r?\n/).filter((l) => l.trim().length > 0);
          for (let i = 0; i < lines.length; i++) {
            let record;
            try {
              record = JSON.parse(lines[i]);
            } catch (e) {
              blockers.push(`host telemetry ${project}/${f.name} line ${i + 1} is corrupt JSON (${e.message}); capacity:${cap}; fail closed${isForeign ? ' (foreign entries are never modified)' : ''}`);
              continue;
            }
            const problem = canonicalTelemetryRecordProblem(record, { project, sessionId: stem });
            if (problem) {
              blockers.push(`host telemetry ${project}/${f.name} line ${i + 1} is unsupported/corrupt (${problem}); capacity:${cap}; fail closed${isForeign ? ' (foreign entries are never modified)' : ''}`);
            }
          }
        }
      }
    }
  }
  return blockers;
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
    if (!SESSION_ID_RE.test(sessionId)) {
      out.entries.push({ file: f.name, filePath, sessionId, error: 'invalid sessionId file stem' });
      continue;
    }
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
    const problem = canonicalReservationProblem(reservation, { project: GOLDSETTLE_PROJECT, sessionId });
    if (problem) {
      out.entries.push({ file: f.name, filePath, sessionId, error: problem });
      continue;
    }
    out.entries.push({ file: f.name, filePath, sessionId, reservation });
  }
  out.entries.sort((a, b) => a.file.localeCompare(b.file));
  return out;
}

function emptyPendingTotals() {
  return { cpuPct: 0, ramPct: 0, gpuPct: 0, vramPct: 0, diskIoPct: 0, diskWriteMB: 0, sources: [] };
}

function addPending(totals, demand, sourceLabel) {
  totals.cpuPct += demand.cpuPct || 0;
  totals.ramPct += demand.ramPct || 0;
  totals.gpuPct += demand.gpuPct || 0;
  totals.vramPct += demand.vramPct || 0;
  totals.diskIoPct += demand.diskIoPct || 0;
  totals.diskWriteMB += demand.diskWriteMB || 0;
  totals.sources.push(sourceLabel);
}

function serializePendingTotals(totals) {
  return {
    cpuPct: round4(totals.cpuPct),
    ramPct: round4(totals.ramPct),
    gpuPct: round4(totals.gpuPct),
    vramPct: round4(totals.vramPct),
    diskIoPct: round4(totals.diskIoPct),
    diskWriteMB: round4(totals.diskWriteMB),
    sources: totals.sources,
  };
}

function probeBaseSampleAndHost(probe, writeVolumeKey) {
  const pv = probe.volumes ? probe.volumes[writeVolumeKey] : null;
  if (!pv) return { ok: false, problem: `unknown host probe: volume ${writeVolumeKey} free bytes unavailable (baseSample/host); fail closed` };
  const gpuPresent = probe.gpu !== null && probe.gpu !== undefined;
  return {
    ok: true,
    baseSample: {
      cpuPct: round4(probe.cpu.busyPct),
      ramUsedPct: round4((probe.memory.usedBytes / probe.memory.totalBytes) * 100),
      gpuPct: gpuPresent ? round4(probe.gpu.utilPct) : null,
      vramPct: gpuPresent ? round4((probe.gpu.vramUsedBytes / probe.gpu.vramTotalBytes) * 100) : null,
      diskFreeMB: round3(pv.freeBytes / 1e6),
    },
    host: {
      logicalCpu: probe.cpu.cores,
      ramTotalMB: round3(probe.memory.totalBytes / 1e6),
      gpuPresent,
    },
  };
}

function buildTelemetrySample(probe, writeVolumeKey) {
  const pv = probe.volumes ? probe.volumes[writeVolumeKey] : null;
  if (!pv) return null;
  const gpuPresent = probe.gpu !== null && probe.gpu !== undefined;
  return {
    cpuPct: round4(probe.cpu.busyPct),
    ramUsedPct: round4((probe.memory.usedBytes / probe.memory.totalBytes) * 100),
    ramFreeMB: round3((probe.memory.totalBytes - probe.memory.usedBytes) / 1e6),
    gpuPct: gpuPresent ? round4(probe.gpu.utilPct) : null,
    vramPct: gpuPresent ? round4((probe.gpu.vramUsedBytes / probe.gpu.vramTotalBytes) * 100) : null,
    diskFreeMB: round3(pv.freeBytes / 1e6),
    diskIoPct: probe.disk ? round4(probe.disk.busyPct) : null,
    logicalCpu: probe.cpu.cores,
    ramTotalMB: round3(probe.memory.totalBytes / 1e6),
    gpuPresent,
  };
}

function measureHost(options, now, requirements, neededVolumes) {
  if (options.probeFile) {
    return loadProbeFile(options.probeFile, now);
  }
  const live = runLiveProbe(neededVolumes, requirements);
  if (live.errors.length > 0) return { ok: false, problem: live.errors.join('; '), rawProbe: live.probe };
  const problem = probeSnapshotProblem(live.probe, now);
  if (problem) return { ok: false, problem, rawProbe: live.probe };
  return { ok: true, probe: live.probe };
}

function isSelfReservation(reservation, taskId, lane, ownBranch) {
  if (reservation.project !== GOLDSETTLE_PROJECT) return false;
  if (reservation.card !== taskId) return false;
  if (lane !== null && reservation.lane !== lane) return false;
  if (ownBranch !== null && reservation.sessionId !== sessionIdFor(taskId, reservation.lane, ownBranch)) return false;
  return true;
}

function evaluateAdaptiveHostAdmission(ctx) {
  const { task, taskId, lane, ownBranch, canonicalLocks, leaseState, options } = ctx;
  const now = options.now;
  const root = options.hostAdmissionRoot;
  const blockers = [];
  const warnings = [];
  const hostAdmission = {
    active: true,
    revision: '4.11',
    contract: HOST_ADMISSION_DTO,
    policy: 'measured-hardware-75pct-plus-genuine-concurrency-risk',
    thresholdPct: ADMISSION_THRESHOLD_PCT,
    sampleTtlSeconds: SAMPLE_TTL_SECONDS,
    reflectionWindowSeconds: REFLECTION_WINDOW_SECONDS,
    releasedEntryRetentionDays: RELEASED_ENTRY_RETENTION_DAYS,
    hostAdmissionRoot: root,
    probe: null,
    profile: null,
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

  // Canonical v2 demand: only a measured profile profiles/goldsettle/<class>.json. Inline
  // task.demand (v1 Gold dialect) and fabricated/default demand are refused.
  if (task.demand !== undefined) {
    add(`task ${taskId} declares inline task.demand; canonical v2 demand must come from a measured profile profiles/${GOLDSETTLE_PROJECT}/<class>.json (no fabricated/default/independent demand; capacity:profile-unknown; fail closed)`);
    return out;
  }
  const explicitClass = options.demandClass !== undefined && options.demandClass !== null ? String(options.demandClass).trim() : '';
  const taskClass = typeof task.demandClass === 'string' ? task.demandClass.trim() : '';
  const demandClass = explicitClass || taskClass;
  if (!demandClass) {
    add(`unknown demand class for task ${taskId}: task.demandClass or --class is required (canonical classes: ${[...CANONICAL_CLASSES].join(', ')}); capacity:profile-unknown; fail closed`);
    return out;
  }
  if (!CANONICAL_CLASSES.has(demandClass)) {
    add(`task ${taskId} demand class ${JSON.stringify(demandClass)} is not a canonical v2 class (allowed: ${[...CANONICAL_CLASSES].join(', ')}); capacity:profile-unknown; fail closed`);
    return out;
  }
  const profileResult = loadOwnProfile(root, demandClass);
  if (!profileResult.ok) {
    add(`unknown demand for task ${taskId}: ${profileResult.problem}`);
    return out;
  }
  const profile = profileResult.profile;
  const newDemand = { ...profile.demand };
  hostAdmission.profile = {
    class: demandClass,
    path: profileResult.path,
    samples: profile.samples,
    computedAtUtc: profile.computedAtUtc,
    source: profile.source,
    toolVersion: profile.toolVersion,
  };
  hostAdmission.demand = { ...newDemand, demandSource: `profile:${demandClass}`, class: demandClass };

  // Gold-internal task metadata for true concurrency risks (never written into canonical files).
  let newPorts = [];
  if (task.ports !== undefined) {
    if (!Array.isArray(task.ports)) add(`task ${taskId} ports must be an array of TCP port numbers; fail closed`);
    else {
      const seen = new Set();
      for (const port of task.ports) {
        if (!Number.isInteger(port) || port < 1 || port > 65535) add(`task ${taskId} ports has invalid port ${JSON.stringify(port)}; fail closed`);
        else if (seen.has(port)) add(`task ${taskId} ports repeats port ${port}; fail closed`);
        else seen.add(port);
      }
      newPorts = [...seen];
    }
  }
  for (const port of newPorts) {
    if (PROTECTED_PORTS.has(port)) add(`task ${taskId} declares protected shared port ${port} (${PROTECTED_PORTS.get(port)}); port collision refused`);
  }
  let newTestDb = null;
  if (task.testDb !== undefined && task.testDb !== null) {
    if (typeof task.testDb !== 'string' || !task.testDb.trim()) add(`task ${taskId} testDb is invalid; fail closed`);
    else {
      newTestDb = task.testDb.trim().toLowerCase();
      const dbProblem = testDbProblem(newTestDb, `task ${taskId}`);
      if (dbProblem) add(dbProblem);
    }
  }
  const worktreeSetting = typeof task.worktree === 'string' && task.worktree.trim() ? task.worktree.trim() : defaultWorktreeForTask(taskId);
  const newWorktree = normalizeFsPath(worktreeSetting);
  const newWriteVolumeKey = volumeKeyForPath(worktreeSetting);
  const newSessionId = sessionIdFor(taskId, lane || 'check', ownBranch || 'nobranch');

  const profileGpuPositive = (newDemand.gpuPct || 0) > 0 || (newDemand.vramPct || 0) > 0;
  const requestNeedsGpu = profileGpuPositive || canonicalLocks.has('gpu-model') || resourceNames.includes('ollama');
  let needsGpu = requestNeedsGpu;
  let needsDiskIo = (newDemand.diskIoPct || 0) > 0;

  // Shared cross-project registry (canonical namespaces only; foreign entries read-only, validated read-only).
  const reservations = readHostReservations(root, now);
  for (const b of reservations.blockers) add(b);
  for (const b of validateHostContractEntries(root)) add(b);
  const ownReservationBySession = new Map();
  for (const entry of reservations.entries) {
    if (entry.project === GOLDSETTLE_PROJECT && entry.reservation.state !== 'released') {
      ownReservationBySession.set(entry.sessionId, entry);
    }
  }
  hostAdmission.goldNamespaceAbsent = !reservations.ownNamespacePresent;

  const pendingTotals = emptyPendingTotals();
  const seenLeaseHolders = new Set();
  const pidForDuplicate = options.pid;

  // Active GoldSettle lease registry: true concurrency risks and consistency with canonical reservation.
  for (const entry of leaseState) {
    if (entry.corrupt) continue;
    const lease = entry.lease;
    if (isSelfLease(lease, taskId, lane, ownBranch)) continue;
    if (entry.stale) continue;
    const holderKey = `${lease.task}|${lease.lane}|${lease.branch}|${lease.pid}`;
    const holderLabel = `lease ${entry.name} (task ${lease.task} lane ${lease.lane} branch ${lease.branch} pid ${lease.pid})`;
    if (seenLeaseHolders.has(holderKey)) continue;
    seenLeaseHolders.add(holderKey);
    const holderGpu = lease.resource === 'gpu-model' || lease.resource === 'ollama' || Boolean(lease.demand && ((lease.demand.gpuPct || 0) > 0 || (lease.demand.vramPct || 0) > 0));
    if (holderGpu) needsGpu = true;
    if (lease.demand && (lease.demand.diskIoPct || 0) > 0) needsDiskIo = true;
    if (lane && lease.lane === lane) add(`duplicate lane ${lane}: ${holderLabel} already uses lane ${lane}`);
    if (ownBranch && lease.branch === ownBranch && lease.task !== taskId) add(`duplicate branch ${ownBranch}: ${holderLabel} already uses branch ${ownBranch}`);
    if (pidForDuplicate !== undefined && lease.pid === pidForDuplicate) add(`duplicate live PID ${pidForDuplicate}: ${holderLabel} already uses this PID`);
    const ownRes = ownReservationBySession.get(sessionIdFor(lease.task, lease.lane, lease.branch));
    if (!lease.demand || lease.demandClass === undefined || !ownRes || ownRes.reservation.card !== lease.task || ownRes.reservation.lane !== lease.lane) {
      add(`active GoldSettle lease ${entry.name} (task ${lease.task} lane ${lease.lane} branch ${lease.branch}) has no matching canonical v2 reservation/demand: unreflected incremental demand is unknown; fail closed (owner must release or re-acquire with a canonical reservation)`);
      hostAdmission.reservations.leases.push({ file: entry.name, task: lease.task, lane: lease.lane, branch: lease.branch, pid: lease.pid, unmappedReservation: true });
      continue;
    }
    if (lease.testDb) {
      const dbProblem = testDbProblem(lease.testDb, holderLabel);
      if (dbProblem) add(dbProblem);
      if (newTestDb && String(lease.testDb).trim().toLowerCase() === newTestDb) add(`test database collision: ${newTestDb} is already reserved by ${holderLabel}`);
    }
    const leasePorts = Array.isArray(lease.ports) ? lease.ports : [];
    const portHits = leasePorts.filter((p) => newPorts.includes(p));
    if (portHits.length) add(`port collision: ${portHits.join(', ')} already reserved by ${holderLabel}`);
    if (lease.worktree && normalizeFsPath(lease.worktree) === newWorktree) add(`worktree collision: ${lease.worktree} is already used by ${holderLabel}`);
    if (requestNeedsGpu && holderGpu) add(`GPU/Ollama contention: ${holderLabel} requires GPU/Ollama inference`);
    hostAdmission.reservations.leases.push({ file: entry.name, task: lease.task, lane: lease.lane, branch: lease.branch, pid: lease.pid, demandClass: lease.demandClass, reservationSessionId: sessionIdFor(lease.task, lease.lane, lease.branch) });
  }

  // Shared cross-project canonical reservations (own + foreign; foreign read-only).
  for (const entry of reservations.entries) {
    const res = entry.reservation;
    const isOwnProject = entry.project === GOLDSETTLE_PROJECT;
    const holderLabel = `host reservation ${entry.project}/${entry.file} (card ${res.card} lane ${res.lane} class ${res.class} state ${res.state})`;
    if (res.state === 'released') {
      // Released entries stay in place >= 30 days, are ignored for demand/pending and are never deleted at release.
      if (isOwnProject) hostAdmission.reservations.own.push({ file: entry.file, card: res.card, lane: res.lane, class: res.class, state: 'released', releasedUtc: res.releasedUtc, ignored: true });
      else hostAdmission.reservations.foreign.push({ file: `${entry.project}/${entry.file}`, card: res.card, lane: res.lane, class: res.class, state: 'released', project: entry.project, ignored: true });
      continue;
    }
    if (isOwnProject && isSelfReservation(res, taskId, lane, ownBranch)) continue;
    if (entry.stale) {
      const why = `expired at ${res.expiresAtUtc}`;
      if (isOwnProject) {
        add(`stale host reservation ${entry.project}/${entry.file} (card ${res.card} lane ${res.lane} state ${res.state}; ${why}); explicit recovery required: recover-stale --resource reservation:${entry.sessionId} --actor <owner/integration-steward> --reason <why> --host-admission-root ${root}`);
      } else {
        add(`stale foreign host reservation ${entry.project}/${entry.file} (card ${res.card} lane ${res.lane} state ${res.state}; ${why}); capacity:foreign-unknown; foreign entries are read-only and fail closed until the foreign owner/steward clears it`);
      }
      continue;
    }
    if (isOwnProject) {
      if (res.card === taskId) add(`duplicate task ${taskId}: ${holderLabel} exists`);
      if (lane && res.lane === lane) add(`duplicate lane ${lane}: ${holderLabel} already uses lane ${lane}`);
      if (res.sessionId === newSessionId) add(`duplicate session ${newSessionId}: ${holderLabel} already exists`);
    }
    const rd = res.demand;
    if ((rd.gpuPct || 0) > 0 || (rd.vramPct || 0) > 0) needsGpu = true;
    if ((rd.diskIoPct || 0) > 0) needsDiskIo = true;
    let pendingCounted = false;
    if (res.state === 'reserved') {
      const effMs = Date.parse(res.effectiveSinceUtc);
      const delta = now.getTime() - effMs;
      if (delta < -1000) {
        add(`host reservation ${entry.project}/${entry.file} effectiveSinceUtc ${res.effectiveSinceUtc} is in the future relative to ${now.toISOString()} (ambiguous; capacity:registry; fail closed)`);
      } else if (delta <= REFLECTION_WINDOW_SECONDS * 1000) {
        pendingCounted = true;
        addPending(pendingTotals, rd, `${isOwnProject ? 'reservation' : 'foreign-reservation'}:${entry.project}/${entry.file}`);
      }
    }
    if (isOwnProject) {
      hostAdmission.reservations.own.push({ file: entry.file, card: res.card, lane: res.lane, class: res.class, state: res.state, pendingCounted, effectiveSinceUtc: res.effectiveSinceUtc, expiresAtUtc: res.expiresAtUtc });
    } else {
      hostAdmission.reservations.foreign.push({ file: `${entry.project}/${entry.file}`, card: res.card, lane: res.lane, class: res.class, state: res.state, pendingCounted, project: entry.project, effectiveSinceUtc: res.effectiveSinceUtc, expiresAtUtc: res.expiresAtUtc });
    }
  }

  // 4. Probe (fresh M: sample age <= sampleTtlSeconds = 60 s; bounded live sampling by default).
  const neededVolumeSet = new Set([
    volumeKeyForPath(options.repo || REPO_ROOT),
    volumeKeyForPath(os.tmpdir()),
    volumeKeyForPath(options.leasesDir),
    volumeKeyForPath(options.hostAdmissionRoot),
    newWriteVolumeKey,
  ]);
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

  // 5. Projection (contract §10): M + profile_newclass + pending_unreflected(reserved, <=120 s, not expired) <= 75%.
  const projection = {
    thresholdPct: ADMISSION_THRESHOLD_PCT,
    contract: HOST_ADMISSION_DTO,
    formula: 'measured_current + profile_newclass + pending_unreflected_reserved <= 0.75 * capacity',
    cpu: null,
    ram: null,
    gpu: null,
    diskIo: null,
    volumes: [],
    ok: true,
  };
  if (probe) {
    if (probe.cpu && probe.memory) {
      const pendingCpu = pendingTotals.cpuPct;
      const newCpu = newDemand.cpuPct;
      const projectedCpuPct = probe.cpu.busyPct + pendingCpu + newCpu;
      const okCpu = projectedCpuPct <= ADMISSION_THRESHOLD_PCT + 1e-9;
      projection.cpu = {
        cores: probe.cpu.cores,
        logicalCpu: probe.cpu.cores,
        measuredBusyPct: round4(probe.cpu.busyPct),
        pendingUnreflectedPct: round4(pendingCpu),
        newIncrementalPct: round4(newCpu),
        projectedPct: round4(projectedCpuPct),
        thresholdPct: ADMISSION_THRESHOLD_PCT,
        ok: okCpu,
      };
      if (!okCpu) {
        add(`host CPU projection ${projection.cpu.projectedPct}% exceeds ${ADMISSION_THRESHOLD_PCT}% of ${probe.cpu.cores} logical CPUs (measured ${projection.cpu.measuredBusyPct}% + pending-unreflected ${projection.cpu.pendingUnreflectedPct}% + profile-new ${projection.cpu.newIncrementalPct}%; active load already in the measurement is not double-counted)`);
      }
      const measuredRamPct = (probe.memory.usedBytes / probe.memory.totalBytes) * 100;
      const pendingRam = pendingTotals.ramPct;
      const newRam = newDemand.ramPct;
      const projectedRamPct = measuredRamPct + pendingRam + newRam;
      const okRam = projectedRamPct <= ADMISSION_THRESHOLD_PCT + 1e-9;
      projection.ram = {
        totalBytes: probe.memory.totalBytes,
        measuredUsedBytes: probe.memory.usedBytes,
        measuredUsedPct: round4(measuredRamPct),
        pendingUnreflectedPct: round4(pendingRam),
        newIncrementalPct: round4(newRam),
        projectedPct: round4(projectedRamPct),
        thresholdPct: ADMISSION_THRESHOLD_PCT,
        ok: okRam,
      };
      if (!okRam) {
        add(`host RAM projection ${projection.ram.projectedPct}% exceeds ${ADMISSION_THRESHOLD_PCT}% of ${probe.memory.totalBytes} bytes (measured used ${projection.ram.measuredUsedPct}% + pending-unreflected ${projection.ram.pendingUnreflectedPct}% + profile-new ${projection.ram.newIncrementalPct}%; active load already in the measurement is not double-counted)`);
      }
    } else {
      add('unknown host probe: CPU/memory measurement incomplete; fail closed');
    }
    if (needsGpu) {
      if (probe.gpu) {
        const measuredUtilPct = probe.gpu.utilPct;
        const measuredVramPct = (probe.gpu.vramUsedBytes / probe.gpu.vramTotalBytes) * 100;
        const pendingGpuPct = pendingTotals.gpuPct;
        const newGpuPct = newDemand.gpuPct;
        const pendingVramPct = pendingTotals.vramPct;
        const newVramPct = newDemand.vramPct;
        const projectedGpuPct = measuredUtilPct + pendingGpuPct + newGpuPct;
        const projectedVramPct = measuredVramPct + pendingVramPct + newVramPct;
        const okGpu = projectedGpuPct <= ADMISSION_THRESHOLD_PCT + 1e-9 && projectedVramPct <= ADMISSION_THRESHOLD_PCT + 1e-9;
        projection.gpu = {
          required: true,
          measuredUtilPct: round4(measuredUtilPct),
          pendingUnreflectedPct: round4(pendingGpuPct),
          newIncrementalPct: round4(newGpuPct),
          projectedUtilPct: round4(projectedGpuPct),
          measuredVramPct: round4(measuredVramPct),
          pendingUnreflectedVramPct: round4(pendingVramPct),
          newIncrementalVramPct: round4(newVramPct),
          projectedVramPct: round4(projectedVramPct),
          thresholdPct: ADMISSION_THRESHOLD_PCT,
          ok: okGpu,
        };
        if (!okGpu) {
          add(`host GPU/VRAM projection exceeds ${ADMISSION_THRESHOLD_PCT}% (GPU ${projection.gpu.projectedUtilPct}% vs ${ADMISSION_THRESHOLD_PCT}%, VRAM ${projection.gpu.projectedVramPct}% vs ${ADMISSION_THRESHOLD_PCT}%; measured + pending-unreflected + profile-new)`);
        }
      } else {
        add('unknown host probe: GPU utilization/VRAM required (GPU work involved) but unavailable; fail closed');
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
          pendingUnreflectedPct: round4(pendingTotals.diskIoPct),
          newIncrementalPct: round4(newDemand.diskIoPct),
          projectedPct: round4(projectedDiskPct),
          thresholdPct: ADMISSION_THRESHOLD_PCT,
          ok: okDisk,
          note: 'storage occupancy is not workload load; write space is checked against actual free bytes per volume',
        };
        if (!okDisk) {
          add(`host disk I/O projection ${projection.diskIo.projectedPct}% exceeds ${ADMISSION_THRESHOLD_PCT}% (measured ${projection.diskIo.measuredBusyPct}% + pending-unreflected ${projection.diskIo.pendingUnreflectedPct}% + profile-new ${projection.diskIo.newIncrementalPct}%)`);
        }
      } else {
        add('unknown host probe: disk I/O utilization/throughput required but unavailable; fail closed');
      }
    }
    const pendingWriteMB = pendingTotals.diskWriteMB;
    const projectedWriteMB = pendingWriteMB + newDemand.diskWriteMB;
    const projectedWriteBytes = Math.round(projectedWriteMB * 1e6);
    for (const vol of neededVolumes) {
      const pv = probe.volumes ? probe.volumes[vol] : null;
      const writesMB = vol === newWriteVolumeKey ? projectedWriteMB : 0;
      const writesBytes = vol === newWriteVolumeKey ? projectedWriteBytes : 0;
      const entry = {
        volume: vol,
        projectedWritesMB: round4(writesMB),
        projectedWritesBytes: writesBytes,
        freeBytes: pv ? pv.freeBytes : null,
        freeMB: pv ? round4(pv.freeBytes / 1e6) : null,
        totalBytes: pv && pv.totalBytes !== undefined ? pv.totalBytes : null,
        occupancyPct: pv && pv.totalBytes ? round4(((pv.totalBytes - pv.freeBytes) / pv.totalBytes) * 100) : null,
        ok: null,
        note: 'storage occupancy is not workload load; only actual free bytes vs defensible projected writes (profile diskWriteMB + pending-unreflected diskWriteMB) are compared (no arbitrary fixed disk floor)',
      };
      if (!pv) {
        add(`unknown host probe: volume ${vol} free bytes unavailable; fail closed`);
        entry.ok = false;
      } else if (writesBytes > pv.freeBytes) {
        add(`projected writes ${writesBytes} bytes (${round4(writesMB)} MB) exceed actual free bytes ${pv.freeBytes} bytes (${round4(pv.freeBytes / 1e6)} MB) on volume ${vol} (no arbitrary fixed disk floor; storage occupancy is not workload load)`);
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
    Boolean(probe) &&
    Boolean(projection.cpu && projection.cpu.ok && projection.ram && projection.ram.ok) &&
    (!needsGpu || Boolean(projection.gpu && projection.gpu.ok)) &&
    (!needsDiskIo || Boolean(projection.diskIo && projection.diskIo.ok)) &&
    projection.volumes.every((v) => v.ok !== false);
  hostAdmission.projection = projection;
  hostAdmission.pendingUnreflected = serializePendingTotals(pendingTotals);
  hostAdmission.requirements = { gpu: needsGpu, diskIo: needsDiskIo, volumes: neededVolumes };

  let baseSample = null;
  let host = null;
  if (probe) {
    const bs = probeBaseSampleAndHost(probe, newWriteVolumeKey);
    if (!bs.ok) add(bs.problem);
    else {
      baseSample = bs.baseSample;
      host = bs.host;
    }
  }
  hostAdmission.reservation = {
    sessionId: newSessionId,
    card: taskId,
    lane: lane || 'check',
    class: demandClass,
    demand: newDemand,
    baseSample,
    host,
    pending: [],
    toolVersion: GOLD_TOOL_VERSION,
    ports: newPorts,
    testDb: newTestDb,
    worktree: worktreeSetting,
  };
  out.blockers = blockers;
  out.warnings = warnings;
  return out;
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
        result.hostAdmission.lock = { holder: `${GOLDSETTLE_PROJECT}:${options.taskId || 'check'}`, pid: lockResult.lock.pid, acquiredAt: lockResult.lock.acquiredAtUtc, expiresAt: lockResult.lock.expiresAtUtc };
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
      lease.contract = HOST_ADMISSION_DTO;
      lease.demandClass = reservation.class;
      lease.demand = reservation.demand;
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
    // Shared cross-project canonical v2 reservation (own GoldSettle namespace only; foreign untouched).
    // Acquire writes state `reserved` (effectiveSinceUtc = now, under the shared admission.lock);
    // heartbeat transitions to `active` + telemetry sample; release sets `released` and retains.
    try {
      ensureOwnRegistryDirs(options.hostAdmissionRoot);
    } catch (e) {
      throw new Error(`host admission own registry unavailable: ${rootPaths.ownRegistry} (${e.code || e.message}); fail closed`);
    }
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
      const problem = parseError ? `invalid JSON (${parseError})` : canonicalReservationProblem(existing, { project: GOLDSETTLE_PROJECT, sessionId: reservation.sessionId });
      if (problem) throw new Error(`host reservation ${path.basename(reservationPath)} exists and is corrupt/unsupported (${problem}); explicit recovery required`);
      if (existing.state === 'released') {
        throw new Error(`host reservation ${path.basename(reservationPath)} is already released and retained for ${RELEASED_ENTRY_RETENTION_DAYS} days; use a new session or cleanup-released after retention`);
      }
      if (existing.card !== taskId || existing.lane !== lane) {
        throw new Error(`host reservation ${path.basename(reservationPath)} is already held by card ${existing.card} lane ${existing.lane}`);
      }
      existingReservation = existing;
    }
    const nowIso = now.toISOString();
    const nextState = existingReservation && existingReservation.state === 'active' ? 'active' : 'reserved';
    const reservationObj = {
      schema: HOST_ADMISSION_DTO,
      kind: 'reservation',
      project: GOLDSETTLE_PROJECT,
      sessionId: reservation.sessionId,
      card: taskId,
      lane,
      class: reservation.class,
      state: nextState,
      createdAtUtc: existingReservation ? existingReservation.createdAtUtc : nowIso,
      effectiveSinceUtc: existingReservation && nextState === 'active' ? existingReservation.effectiveSinceUtc : nowIso,
      heartbeatUtc: nowIso,
      expiresAtUtc: new Date(now.getTime() + ttlSeconds * 1000).toISOString(),
      ttlSeconds,
      demand: reservation.demand,
      baseSample: reservation.baseSample,
      host: reservation.host,
      pending: [],
      toolVersion: GOLD_TOOL_VERSION,
    };
    const reservationProblem = canonicalReservationProblem(reservationObj, { project: GOLDSETTLE_PROJECT, sessionId: reservation.sessionId });
    if (reservationProblem) throw new Error(`canonical v2 reservation is invalid (${reservationProblem}); fail closed`);
    if (reservationExisted) {
      writeFileAtomic(reservationPath, JSON.stringify(reservationObj, null, 2) + '\n');
    } else {
      const created = writeNewLeaseAtomic(reservationPath, reservationObj);
      if (!created) throw new Error('host reservation acquisition race: already created concurrently');
      registryCreated = true;
    }
    if (evaluation.hostAdmission) {
      evaluation.hostAdmission.lock = { holder: `${GOLDSETTLE_PROJECT}:${taskId}`, pid: lockResult.lock.pid, acquiredAt: lockResult.lock.acquiredAtUtc, expiresAt: lockResult.lock.expiresAtUtc };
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

// ---------- calibration from measured telemetry only (V12, canonical v2 profile) ----------

function nearestRankP95(values) {
  const sorted = values.map(Number).sort((a, b) => a - b);
  const rank = Math.max(1, Math.ceil(0.95 * sorted.length));
  return sorted[Math.min(sorted.length - 1, rank - 1)];
}

function parseTelemetrySessionFile(filePath, now, maxAgeSeconds) {
  let raw;
  try {
    raw = fs.readFileSync(filePath);
  } catch (e) {
    return { ok: false, problem: `telemetry file unreadable: ${filePath} (${e.code || e.message}); capacity:profile-unknown; fail closed` };
  }
  let text;
  try {
    text = raw.toString('utf8').replace(/^\uFEFF/, '');
  } catch (e) {
    return { ok: false, problem: `telemetry file unreadable: ${filePath} (${e.message}); capacity:profile-unknown; fail closed` };
  }
  const baseName = path.basename(filePath);
  const stem = baseName.toLowerCase().endsWith('.jsonl') ? baseName.slice(0, -6) : '';
  if (!SESSION_ID_RE.test(stem)) {
    return { ok: false, problem: `telemetry file name ${baseName} must be <sessionId>.jsonl (sessionId matching ${SESSION_ID_RE}); capacity:profile-unknown; fail closed` };
  }
  const lines = text.split(/\r?\n/).filter((l) => l.trim().length > 0);
  if (lines.length === 0) {
    return { ok: false, problem: `telemetry file ${baseName} is empty (no measured samples); capacity:profile-unknown; fail closed` };
  }
  const samples = [];
  let card = null;
  let release = null;
  for (let i = 0; i < lines.length; i++) {
    let record;
    try {
      record = JSON.parse(lines[i]);
    } catch (e) {
      return { ok: false, problem: `telemetry ${baseName} line ${i + 1} is invalid JSON (${e.message}); capacity:profile-unknown; fail closed` };
    }
    if (!isPlainObject(record)) return { ok: false, problem: `telemetry ${baseName} line ${i + 1} is not an object; capacity:profile-unknown; fail closed` };
    if (record.project !== GOLDSETTLE_PROJECT) {
      return { ok: false, problem: `telemetry ${baseName} line ${i + 1} project ${JSON.stringify(record.project)} is not ${GOLDSETTLE_PROJECT} (foreign telemetry refused read-only for Gold calibration; capacity:profile-unknown; fail closed)` };
    }
    const problem = canonicalTelemetryRecordProblem(record, { project: GOLDSETTLE_PROJECT, sessionId: stem });
    if (problem) {
      return { ok: false, problem: `telemetry ${baseName} line ${i + 1} is unsupported/corrupt (${problem}); capacity:profile-unknown; fail closed` };
    }
    if (card === null) card = record.card;
    else if (record.card !== card) {
      return { ok: false, problem: `telemetry ${baseName} mixes card ids ${JSON.stringify(card)} and ${JSON.stringify(record.card)} (ambiguous); capacity:profile-unknown; fail closed` };
    }
    if (record.kind === 'telemetry-sample') {
      const sampledMs = Date.parse(record.sampledAtUtc);
      if (sampledMs > now.getTime() + PROBE_FUTURE_TOLERANCE_MS) {
        return { ok: false, problem: `telemetry ${baseName} line ${i + 1} sampledAtUtc ${record.sampledAtUtc} is in the future relative to ${now.toISOString()} (ambiguous measurement); capacity:profile-unknown; fail closed` };
      }
      const ageMs = now.getTime() - sampledMs;
      if (ageMs > maxAgeSeconds * 1000) {
        return { ok: false, problem: `telemetry ${baseName} line ${i + 1} sampledAtUtc ${record.sampledAtUtc} is stale (age ${ageMs}ms > maxAgeSeconds ${maxAgeSeconds}s); capacity:profile-unknown; fail closed` };
      }
      if (samples.length > 0) {
        const prevMs = Date.parse(samples[samples.length - 1].sampledAtUtc);
        if (!(sampledMs > prevMs)) {
          return { ok: false, problem: `telemetry ${baseName} sample timestamps are not strictly increasing (${samples[samples.length - 1].sampledAtUtc} then ${record.sampledAtUtc}; ambiguous baseline/peak order); capacity:profile-unknown; fail closed` };
        }
      }
      samples.push(record);
    } else if (record.kind === 'release') {
      if (release !== null) return { ok: false, problem: `telemetry ${baseName} has more than one release line (ambiguous); capacity:profile-unknown; fail closed` };
      release = record;
    }
  }
  if (samples.length < 2) {
    return { ok: false, problem: `telemetry ${baseName} has ${samples.length} telemetry-sample line(s); at least 2 measured samples (baseline + peak) are required to derive incremental demand; capacity:profile-unknown; fail closed` };
  }
  const gpuPresent = samples[0].sample.gpuPresent;
  if (!samples.every((s) => s.sample.gpuPresent === gpuPresent)) {
    return { ok: false, problem: `telemetry ${baseName} mixes gpuPresent values (ambiguous measurement); capacity:profile-unknown; fail closed` };
  }
  return {
    ok: true,
    sessionId: stem,
    card,
    samples,
    release,
    sha256: crypto.createHash('sha256').update(raw).digest('hex'),
  };
}

function deriveSessionIncremental(samples, baseName) {
  const base = samples[0].sample;
  const dims = [
    ['cpuPct', 'cpuPct'],
    ['ramPct', 'ramUsedPct'],
    ['gpuPct', 'gpuPct'],
    ['vramPct', 'vramPct'],
    ['diskIoPct', 'diskIoPct'],
  ];
  const delta = {};
  for (const [outKey, srcKey] of dims) {
    let nullCount = 0;
    const numeric = [];
    for (const s of samples) {
      const value = s.sample[srcKey];
      if (value === null) nullCount++;
      else numeric.push(value);
    }
    if (nullCount === samples.length) {
      if ((srcKey === 'gpuPct' || srcKey === 'vramPct') && base.gpuPresent === true) {
        return { ok: false, problem: `telemetry ${baseName} reports gpuPresent=true but ${srcKey} is null in every sample (unmeasured GPU; unknown); capacity:profile-unknown; fail closed` };
      }
      delta[outKey] = 0;
      continue;
    }
    if (nullCount > 0) {
      return { ok: false, problem: `telemetry ${baseName} mixes null and numeric ${srcKey} samples (ambiguous measurement); capacity:profile-unknown; fail closed` };
    }
    if (!isFiniteNumber(base[srcKey])) {
      return { ok: false, problem: `telemetry ${baseName} ${srcKey} baseline is null while later samples are numeric (ambiguous measurement); capacity:profile-unknown; fail closed` };
    }
    const peak = Math.max(...numeric);
    delta[outKey] = round4(Math.max(0, peak - base[srcKey]));
  }
  if (base.gpuPresent === false && samples.some((s) => s.sample.gpuPct !== null || s.sample.vramPct !== null)) {
    return { ok: false, problem: `telemetry ${baseName} reports gpuPresent=false but GPU utilization samples are numeric (ambiguous measurement); capacity:profile-unknown; fail closed` };
  }
  const firstFree = base.diskFreeMB;
  const minFree = Math.min(...samples.map((s) => s.sample.diskFreeMB));
  delta.diskWriteMB = round4(Math.max(0, firstFree - minFree));
  for (const key of CANONICAL_DEMAND_FIELDS) {
    if (!isFiniteNumber(delta[key])) {
      return { ok: false, problem: `telemetry ${baseName} derived ${key} is not a finite number (unknown); capacity:profile-unknown; fail closed` };
    }
  }
  return { ok: true, delta };
}

function runCalibrate(options) {
  const { flags, now } = options;
  const blockers = [];
  const warnings = [];
  const demandClass = flags.class !== undefined ? String(flags.class).trim() : '';
  const telemetryArgs = Array.isArray(flags.telemetry) ? flags.telemetry.map((f) => String(f).trim()).filter(Boolean) : [];
  const maxAgeSeconds = flags['max-age-seconds'];
  const out = {
    schema: CHECK_SCHEMA,
    command: 'calibrate',
    decision: 'REFUSE',
    blockers,
    warnings,
    class: demandClass || null,
    hostAdmissionRoot: options.hostAdmissionRoot,
    now: now.toISOString(),
    profile: null,
    profilePath: null,
    sessions: [],
  };
  if (!demandClass) {
    throw new CliError(`calibrate requires --class <class> (allowed: ${[...CANONICAL_CLASSES].join(', ')})`);
  }
  if (!CANONICAL_CLASSES.has(demandClass)) {
    blockers.push(`calibrate class ${JSON.stringify(demandClass)} is not canonical (allowed: ${[...CANONICAL_CLASSES].join(', ')}); capacity:profile-unknown; fail closed`);
  }
  if (telemetryArgs.length === 0) {
    throw new CliError('calibrate requires --telemetry <session.jsonl> (repeatable; at least 3 measured sessions)');
  }
  if (!Number.isInteger(maxAgeSeconds) || maxAgeSeconds < 1) {
    throw new CliError('calibrate requires --max-age-seconds <positive integer> (explicit freshness bound; no silent default threshold)');
  }

  const sessions = [];
  const seenSessionIds = new Set();
  for (const arg of telemetryArgs) {
    const filePath = path.resolve(arg);
    const parsed = parseTelemetrySessionFile(filePath, now, maxAgeSeconds);
    if (!parsed.ok) {
      blockers.push(parsed.problem);
      continue;
    }
    if (seenSessionIds.has(parsed.sessionId)) {
      blockers.push(`duplicate telemetry sessionId ${parsed.sessionId} supplied (ambiguous double count); capacity:profile-unknown; fail closed`);
      continue;
    }
    seenSessionIds.add(parsed.sessionId);
    const incremental = deriveSessionIncremental(parsed.samples, path.basename(filePath));
    if (!incremental.ok) {
      blockers.push(incremental.problem);
      continue;
    }
    sessions.push({
      sessionId: parsed.sessionId,
      card: parsed.card,
      telemetryName: path.basename(filePath),
      telemetrySha256: parsed.sha256,
      samples: parsed.samples.length,
      baselineUtc: parsed.samples[0].sampledAtUtc,
      peakUtc: parsed.samples[parsed.samples.length - 1].sampledAtUtc,
      hasReleaseLine: parsed.release !== null,
      delta: incremental.delta,
    });
  }
  if (blockers.length === 0 && sessions.length < PROFILE_MIN_SAMPLES) {
    blockers.push(`calibrate requires at least ${PROFILE_MIN_SAMPLES} distinct measured sessions (minSamples=${PROFILE_MIN_SAMPLES}); got ${sessions.length}; capacity:profile-unknown; fail closed`);
  }

  let demand = null;
  let profile = null;
  const computedAtUtc = now.toISOString();
  if (blockers.length === 0) {
    demand = {};
    for (const key of CANONICAL_DEMAND_FIELDS) {
      const values = sessions.map((s) => s.delta[key]);
      if (values.some((v) => !isFiniteNumber(v))) {
        blockers.push(`calibrate-derived ${key} has a non-finite session value (unknown); capacity:profile-unknown; fail closed`);
      }
      demand[key] = round4(nearestRankP95(values));
    }
    if (blockers.length === 0) {
      profile = {
        schema: HOST_ADMISSION_DTO,
        kind: 'profile',
        project: GOLDSETTLE_PROJECT,
        class: demandClass,
        demand,
        samples: { n: sessions.length, minSamples: PROFILE_MIN_SAMPLES },
        computedAtUtc,
        source: 'measured-telemetry',
        toolVersion: GOLD_TOOL_VERSION,
      };
      const profileProblem = canonicalProfileProblem(profile, { project: GOLDSETTLE_PROJECT, class: demandClass });
      if (profileProblem) {
        blockers.push(`calibrate profile failed canonical v2 validation (${profileProblem}); capacity:profile-unknown; fail closed`);
        profile = null;
      }
    }
  }

  let lock = null;
  try {
    if (blockers.length === 0) {
      const lockResult = acquireAdmissionLock(options, { taskId: 'calibrate', lane: 'calibrate', branch: demandClass });
      if (!lockResult.ok) {
        blockers.push(lockResult.blocker);
      } else {
        lock = lockResult.lock;
      }
    }
    if (blockers.length === 0) {
      for (const b of validateHostContractEntries(options.hostAdmissionRoot)) blockers.push(b);
      const paths = admissionRootPaths(options.hostAdmissionRoot);
      const profilePath = path.join(paths.ownProfiles, `${demandClass}.json`);
      out.profilePath = profilePath;
      if (fs.existsSync(profilePath)) {
        let existing = null;
        let parseError = null;
        try {
          existing = JSON.parse(fs.readFileSync(profilePath, 'utf8'));
        } catch (e) {
          parseError = e.message;
        }
        const problem = parseError ? `invalid JSON (${parseError})` : canonicalProfileProblem(existing, { project: GOLDSETTLE_PROJECT, class: demandClass });
        if (problem) {
          blockers.push(`existing own profile profiles/${GOLDSETTLE_PROJECT}/${demandClass}.json is corrupt/unsupported (${problem}); refusing to overwrite; capacity:registry; fail closed`);
        }
      }
      if (blockers.length === 0) {
        fs.mkdirSync(paths.ownProfiles, { recursive: true });
        writeFileAtomic(profilePath, JSON.stringify(profile, null, 2) + '\n');
        out.profile = profile;
        out.demand = demand;
        out.samples = profile.samples;
        out.computedAtUtc = computedAtUtc;
        out.toolVersion = GOLD_TOOL_VERSION;
        out.sessions = sessions;
        out.maxAgeSeconds = maxAgeSeconds;
        out.decision = 'ALLOW';
      }
    }
  } catch (error) {
    blockers.push(error instanceof Error ? error.message : String(error));
  } finally {
    releaseAdmissionLock(lock);
  }
  if (out.decision !== 'ALLOW') out.decision = 'REFUSE';
  if (options.json) {
    console.log(JSON.stringify(out, null, 2));
  } else if (out.decision === 'ALLOW') {
    console.log(`ALLOW calibrate class=${demandClass} n=${out.profile.samples.n} minSamples=${PROFILE_MIN_SAMPLES} profile=${out.profilePath}`);
    console.log(`  demand cpuPct=${demand.cpuPct} ramPct=${demand.ramPct} gpuPct=${demand.gpuPct} vramPct=${demand.vramPct} diskIoPct=${demand.diskIoPct} diskWriteMB=${demand.diskWriteMB}`);
  } else {
    console.log(`REFUSE calibrate class=${demandClass || '<none>'}`);
    console.log('Blockers:');
    for (const b of blockers) console.log(` - ${b}`);
  }
  return out.decision === 'ALLOW' ? 0 : 2;
}

function runCleanupReleased(options) {
  const { flags, now } = options;
  const blockers = [];
  const warnings = [];
  const eligible = [];
  const retained = [];
  const removed = [];
  const paths = admissionRootPaths(options.hostAdmissionRoot);
  const out = {
    schema: CHECK_SCHEMA,
    command: 'cleanup-released',
    decision: 'REFUSE',
    blockers,
    warnings,
    apply: flags.apply === true,
    retentionDays: RELEASED_ENTRY_RETENTION_DAYS,
    hostAdmissionRoot: options.hostAdmissionRoot,
    now: now.toISOString(),
    eligible,
    retained,
    removed,
  };
  if (!fs.existsSync(paths.ownRegistry)) {
    // Genuinely absent GoldSettle namespace is not an error and never misreported as unknown.
    out.decision = 'ALLOW';
    out.goldNamespaceAbsent = true;
    if (options.json) console.log(JSON.stringify(out, null, 2));
    else console.log('ALLOW cleanup-released (GoldSettle namespace absent; nothing to clean)');
    return 0;
  }
  const lockResult = acquireAdmissionLock(options, { taskId: 'cleanup-released', lane: 'cleanup', branch: 'released' });
  if (!lockResult.ok) {
    blockers.push(lockResult.blocker);
    if (options.json) console.log(JSON.stringify(out, null, 2));
    else {
      console.log('REFUSE cleanup-released');
      for (const b of blockers) console.log(` - ${b}`);
    }
    return 2;
  }
  try {
    const registry = readOwnReservationFiles(options.hostAdmissionRoot);
    for (const entry of registry.entries) {
      if (entry.error) {
        blockers.push(`corrupt/unsupported own reservation file ${entry.file} left untouched (${entry.error}); explicit recovery required; capacity:registry; fail closed`);
        continue;
      }
      const res = entry.reservation;
      if (res.state !== 'released') {
        retained.push({ file: entry.file, sessionId: res.sessionId, card: res.card, lane: res.lane, state: res.state, reason: 'not-released' });
        continue;
      }
      const releasedMs = Date.parse(res.releasedUtc);
      const ageMs = now.getTime() - releasedMs;
      if (ageMs < 0) {
        blockers.push(`released reservation ${entry.file} releasedUtc ${res.releasedUtc} is in the future relative to ${now.toISOString()} (ambiguous; capacity:registry; fail closed)`);
        continue;
      }
      if (ageMs < RELEASED_ENTRY_RETENTION_DAYS * 86400000) {
        retained.push({
          file: entry.file,
          sessionId: res.sessionId,
          card: res.card,
          lane: res.lane,
          state: 'released',
          releasedUtc: res.releasedUtc,
          reason: `retention ${RELEASED_ENTRY_RETENTION_DAYS} days not elapsed (ageMs ${ageMs})`,
        });
        continue;
      }
      eligible.push({ file: entry.file, path: entry.filePath, sessionId: res.sessionId, card: res.card, lane: res.lane, releasedUtc: res.releasedUtc });
    }
    if (blockers.length === 0 && flags.apply === true) {
      for (const e of eligible) {
        fs.unlinkSync(e.path);
        removed.push({ file: e.file, sessionId: e.sessionId, card: e.card, lane: e.lane, releasedUtc: e.releasedUtc });
      }
    }
    if (blockers.length === 0) out.decision = 'ALLOW';
  } finally {
    releaseAdmissionLock(lockResult.lock);
  }
  if (options.json) {
    console.log(JSON.stringify(out, null, 2));
  } else if (out.decision === 'ALLOW') {
    console.log(`ALLOW cleanup-released (${flags.apply === true ? `removed ${removed.length}` : `dry-run eligible ${eligible.length}`}; retained ${retained.length}; retention ${RELEASED_ENTRY_RETENTION_DAYS} days)`);
    if (flags.apply !== true && eligible.length > 0) {
      console.log('  pass --apply to delete eligible own released entries after retention');
    }
  } else {
    console.log('REFUSE cleanup-released');
    console.log('Blockers:');
    for (const b of blockers) console.log(` - ${b}`);
  }
  return out.decision === 'ALLOW' ? 0 : 2;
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
  // Own canonical v2 reservations (own GoldSettle namespace only; foreign untouched; only when
  // the tracker adaptive policy is active so legacy V10 heartbeats stay isolated).
  const adaptiveActive = trackerAdaptiveStateFor(options).active;
  const ownRegistry = adaptiveActive ? readOwnReservationFiles(options.hostAdmissionRoot) : { exists: false, entries: [] };
  const ownReservations = [];
  if (ownRegistry.exists) {
    for (const entry of ownRegistry.entries) {
      if (entry.error) {
        blockers.push(`corrupt/unsupported host reservation file ${entry.file}: ${entry.error} (explicit recovery required before heartbeat)`);
        continue;
      }
      const res = entry.reservation;
      if (res.card !== taskId) continue;
      if (lane !== null && res.lane !== lane) continue;
      if (branch !== null && res.sessionId !== sessionIdFor(taskId, res.lane, branch)) continue;
      if (res.state === 'released') continue; // retained released entries are never revived by heartbeat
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
  let probe = null;
  let sample = null;
  let telemetryWritten = [];
  try {
    if (ownReservations.length > 0 && blockers.length === 0) {
      const lockResult = acquireAdmissionLock(options, { taskId, lane, branch });
      if (!lockResult.ok) {
        blockers.push(lockResult.blocker);
      } else {
        lock = lockResult.lock;
      }
    }
    if (ownReservations.length > 0 && blockers.length === 0) {
      const needsGpu = ownReservations.some((e) => (e.reservation.demand.gpuPct || 0) > 0 || (e.reservation.demand.vramPct || 0) > 0);
      const needsDiskIo = ownReservations.some((e) => (e.reservation.demand.diskIoPct || 0) > 0);
      const worktreeSetting = (own.map((e) => e.lease.worktree).find((w) => typeof w === 'string' && w.trim())) || defaultWorktreeForTask(taskId);
      const writeVolumeKey = volumeKeyForPath(worktreeSetting);
      const neededVolumeSet = new Set([
        volumeKeyForPath(options.repo || REPO_ROOT),
        volumeKeyForPath(os.tmpdir()),
        volumeKeyForPath(options.leasesDir),
        volumeKeyForPath(options.hostAdmissionRoot),
        writeVolumeKey,
      ]);
      const neededVolumes = [...neededVolumeSet].sort();
      const measured = measureHost(options, now, { gpu: needsGpu, diskIo: needsDiskIo }, neededVolumes);
      if (!measured.ok) {
        blockers.push(`unknown host probe: ${measured.problem}; fail closed`);
      } else {
        probe = measured.probe;
        if (needsGpu && (!probe.gpu || probe.gpu === null)) {
          blockers.push('unknown host probe: GPU utilization/VRAM required (reservation demand) but unavailable; fail closed');
        }
        if (needsDiskIo && (!probe.disk || probe.disk === null)) {
          blockers.push('unknown host probe: disk I/O utilization required (reservation demand) but unavailable; fail closed');
        }
        sample = buildTelemetrySample(probe, writeVolumeKey);
        if (!sample) blockers.push(`unknown host probe: volume ${writeVolumeKey} free bytes unavailable (telemetry sample); fail closed`);
      }
    }
    if (blockers.length > 0) {
      out.decision = 'REFUSE';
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
      writeFileAtomic(entry.path, JSON.stringify(lease, null, 2) + '\n');
      out.updated.push({ resource: lease.resource, path: entry.path, pid: lease.pid, heartbeatAt: lease.heartbeatAt, expiresAt: lease.expiresAt });
    }
    for (const entry of ownReservations) {
      const reservation = { ...entry.reservation };
      const ttlSeconds = flags['ttl-seconds'] !== undefined ? flags['ttl-seconds'] : reservation.ttlSeconds;
      reservation.state = 'active';
      reservation.ttlSeconds = ttlSeconds;
      reservation.heartbeatUtc = now.toISOString();
      reservation.expiresAtUtc = new Date(now.getTime() + ttlSeconds * 1000).toISOString();
      const problem = canonicalReservationProblem(reservation, { project: GOLDSETTLE_PROJECT, sessionId: reservation.sessionId });
      if (problem) {
        throw new Error(`canonical reservation ${entry.file} would become invalid (${problem}); fail closed`);
      }
      writeFileAtomic(entry.filePath, JSON.stringify(reservation, null, 2) + '\n');
      const telemetryRecord = {
        schema: HOST_ADMISSION_DTO,
        kind: 'telemetry-sample',
        project: GOLDSETTLE_PROJECT,
        sessionId: reservation.sessionId,
        card: reservation.card,
        sampledAtUtc: now.toISOString(),
        sample,
      };
      const telPath = path.join(admissionRootPaths(options.hostAdmissionRoot).ownTelemetry, `${reservation.sessionId}.jsonl`);
      appendOwnTelemetryLine(options.hostAdmissionRoot, reservation.sessionId, telemetryRecord);
      telemetryWritten.push({ sessionId: reservation.sessionId, path: telPath });
      out.updatedReservations.push({
        sessionId: reservation.sessionId,
        path: entry.filePath,
        state: reservation.state,
        heartbeatUtc: reservation.heartbeatUtc,
        expiresAtUtc: reservation.expiresAtUtc,
        telemetryPath: telPath,
      });
    }
  } catch (error) {
    blockers.push(error instanceof Error ? error.message : String(error));
    out.decision = 'REFUSE';
  } finally {
    releaseAdmissionLock(lock);
  }
  if (out.decision !== 'REFUSE') out.decision = 'ALLOW';
  if (options.json) {
    console.log(JSON.stringify(out, null, 2));
  } else if (out.decision === 'ALLOW') {
    console.log(`ALLOW heartbeat task ${taskId} (${out.updated.length} lease(s) updated${out.updatedReservations.length ? `, ${out.updatedReservations.length} reservation(s)` : ''})`);
    for (const u of out.updated) console.log(`  ${u.resource} -> ${u.path} (expires ${u.expiresAt})`);
    for (const u of out.updatedReservations) console.log(`  reservation ${u.sessionId} -> ${u.path} (state ${u.state}, expires ${u.expiresAtUtc})`);
    for (const w of warnings) console.log(`  warning: ${w}`);
  } else {
    console.log(`REFUSE heartbeat task ${taskId}`);
    console.log('Blockers:');
    for (const b of blockers) console.log(` - ${b}`);
  }
  return out.decision === 'ALLOW' ? 0 : 2;
}

function runRelease(options) {
  const { taskId, lane, branch, leasesDir, now } = options;
  if (!taskId) throw new CliError('release requires --task <ID>');
  const blockers = [];
  const warnings = [];
  const released = [];
  const releasedReservations = [];
  const alreadyReleased = [];
  const adaptiveActive = trackerAdaptiveStateFor(options).active;
  const rootPaths = admissionRootPaths(options.hostAdmissionRoot);
  let lock = null;
  if (adaptiveActive && fs.existsSync(rootPaths.ownRegistry)) {
    const lockResult = acquireAdmissionLock(options, { taskId, lane, branch });
    if (!lockResult.ok) {
      const refused = { schema: CHECK_SCHEMA, command: 'release', task: taskId, decision: 'REFUSE', blockers: [lockResult.blocker], warnings, released: [], releasedReservations: [], alreadyReleased, leasesDir, now: now.toISOString() };
      if (options.json) console.log(JSON.stringify(refused, null, 2));
      else {
        console.log(`REFUSE release task ${taskId}`);
        for (const b of refused.blockers) console.log(` - ${b}`);
      }
      return 2;
    }
    lock = lockResult.lock;
  }
  try {
    const entries = readLeaseEntries(leasesDir);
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
    // Own-only canonical reservation release: state=released + releasedUtc, retained in place
    // (>= 30 days), plus a canonical release telemetry line; foreign entries are never touched.
    if (adaptiveActive && fs.existsSync(rootPaths.ownRegistry)) {
      const registry = readOwnReservationFiles(options.hostAdmissionRoot);
      for (const entry of registry.entries) {
        if (entry.error) {
          warnings.push(`corrupt/unsupported reservation file ${entry.file} left untouched: ${entry.error}`);
          continue;
        }
        const res = entry.reservation;
        if (res.project !== GOLDSETTLE_PROJECT || res.card !== taskId) continue;
        if (lane !== null && res.lane !== lane) continue;
        if (branch !== null && res.sessionId !== sessionIdFor(taskId, res.lane, branch)) continue;
        if (res.state === 'released') {
          alreadyReleased.push({ sessionId: res.sessionId, file: entry.file, card: res.card, lane: res.lane, releasedUtc: res.releasedUtc });
          continue;
        }
        const releasedRecord = { ...res, state: 'released', releasedUtc: now.toISOString() };
        const problem = canonicalReservationProblem(releasedRecord, { project: GOLDSETTLE_PROJECT, sessionId: res.sessionId });
        if (problem) {
          blockers.push(`host reservation ${entry.file} cannot be released canonically (${problem}); fail closed`);
          continue;
        }
        const releaseTelemetry = {
          schema: HOST_ADMISSION_DTO,
          kind: 'release',
          project: GOLDSETTLE_PROJECT,
          sessionId: res.sessionId,
          card: res.card,
          releasedAtUtc: now.toISOString(),
        };
        const telemetryProblem = canonicalTelemetryRecordProblem(releaseTelemetry, { project: GOLDSETTLE_PROJECT, sessionId: res.sessionId });
        if (telemetryProblem) {
          blockers.push(`release telemetry for ${entry.file} is invalid (${telemetryProblem}); fail closed`);
          continue;
        }
        writeFileAtomic(entry.filePath, JSON.stringify(releasedRecord, null, 2) + '\n');
        try {
          appendOwnTelemetryLine(options.hostAdmissionRoot, res.sessionId, releaseTelemetry);
        } catch (e) {
          blockers.push(`release state written for ${entry.file} but release telemetry failed: ${e.message}`);
        }
        releasedReservations.push({
          sessionId: res.sessionId,
          file: entry.file,
          card: res.card,
          lane: res.lane,
          previousState: res.state,
          state: 'released',
          releasedUtc: releasedRecord.releasedUtc,
          retained: true,
          path: entry.filePath,
        });
      }
    }
  } finally {
    releaseAdmissionLock(lock);
  }
  const decision = blockers.length === 0 ? 'ALLOW' : 'REFUSE';
  const out = { schema: CHECK_SCHEMA, command: 'release', task: taskId, decision, blockers, released, releasedReservations, alreadyReleased, warnings, leasesDir, now: now.toISOString() };
  if (options.json) {
    console.log(JSON.stringify(out, null, 2));
  } else if (decision === 'ALLOW') {
    console.log(`RELEASED task ${taskId} (${released.length} lease(s)${releasedReservations.length ? `, ${releasedReservations.length} reservation(s) retained as released` : ''})`);
    for (const r of released) console.log(`  released ${r.resource} (${r.file})`);
    for (const r of releasedReservations) console.log(`  released reservation ${r.sessionId} (${r.file}; state=released retained >= ${RELEASED_ENTRY_RETENTION_DAYS} days)`);
    for (const r of alreadyReleased) console.log(`  reservation ${r.sessionId} already released at ${r.releasedUtc} (retained)`);
    for (const w of warnings) console.log(`  warning: ${w}`);
  } else {
    console.log(`REFUSE release task ${taskId}`);
    for (const b of blockers) console.log(` - ${b}`);
    for (const w of warnings) console.log(`  warning: ${w}`);
  }
  return decision === 'ALLOW' ? 0 : 2;
}

function recoverHostAdmissionEntry(options, out, kind) {
  const { flags, now, leasesDir } = options;
  const rootPaths = admissionRootPaths(options.hostAdmissionRoot);
  let targetPath;
  let expected = null;
  if (kind === 'admission-lock') {
    targetPath = rootPaths.lock;
  } else {
    const sessionId = kind;
    if (!SESSION_ID_RE.test(sessionId)) {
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
    const problem = kind === 'admission-lock' ? admissionLockShapeProblem(previous) : canonicalReservationProblem(previous, expected);
    if (problem) corruptError = problem;
  } catch (e) {
    corruptError = `invalid JSON (${e.message})`;
  }
  let action = null;
  if (corruptError) {
    if (flags['allow-corrupt'] !== true) {
      out.blockers.push(`${label} file ${path.basename(targetPath)} is corrupt (${corruptError}); pass --allow-corrupt for explicit integration-lane recovery`);
      return printRecovery(out, options.json, 2);
    }
    out.warnings.push(`explicit --allow-corrupt recovery of corrupt ${label} file ${path.basename(targetPath)} (${corruptError})`);
    action = kind === 'admission-lock' ? 'removed-corrupt-lock' : 'removed-corrupt-own-reservation';
  } else if (kind === 'admission-lock') {
    const expired = now.getTime() >= Date.parse(previous.expiresAtUtc);
    const alive = isPidAlive(previous.pid);
    if (!expired && alive) {
      out.blockers.push(`shared admission lock on ${out.resource} is active (${admissionLockHolderText(previous)}, expires ${previous.expiresAtUtc}); refusing stale recovery`);
      return printRecovery(out, options.json, 2);
    }
    const why = [expired ? `expired at ${previous.expiresAtUtc}` : null, !alive ? `pid ${previous.pid} is not alive` : null].filter(Boolean).join(', ');
    out.warnings.push(why);
    action = 'removed-stale-lock';
  } else {
    if (previous.state === 'released') {
      out.blockers.push(`host reservation on ${out.resource} is released (releasedUtc ${previous.releasedUtc}); retention applies for ${RELEASED_ENTRY_RETENTION_DAYS} days; use cleanup-released after retention; refusing stale recovery`);
      return printRecovery(out, options.json, 2);
    }
    const expired = now.getTime() >= Date.parse(previous.expiresAtUtc);
    if (!expired) {
      out.blockers.push(`host reservation on ${out.resource} is active (card ${previous.card} lane ${previous.lane} state ${previous.state}, expires ${previous.expiresAtUtc}); refusing stale recovery`);
      return printRecovery(out, options.json, 2);
    }
    out.warnings.push(`expired at ${previous.expiresAtUtc}`);
    action = 'marked-released';
  }
  // Recoveries are audited in the GoldSettle-internal lease registry (recoveries.jsonl),
  // never in canonical shared telemetry (v2 has only telemetry-sample and release kinds).
  const auditRecord = {
    schema: RECOVERY_SCHEMA,
    recoveredAt: now.toISOString(),
    resource: out.resource,
    actor: out.actor,
    reason: out.reason,
    file: path.basename(targetPath),
    contract: HOST_ADMISSION_DTO,
    project: GOLDSETTLE_PROJECT,
    action,
    previous,
  };
  fs.mkdirSync(leasesDir, { recursive: true });
  const auditPath = path.join(leasesDir, 'recoveries.jsonl');
  fs.appendFileSync(auditPath, JSON.stringify(auditRecord) + '\n', 'utf8');
  if (kind === 'admission-lock' || corruptError) {
    fs.unlinkSync(targetPath);
  } else {
    const releasedRecord = { ...previous, state: 'released', releasedUtc: now.toISOString() };
    const problem = canonicalReservationProblem(releasedRecord, expected);
    if (problem) {
      out.blockers.push(`released reservation ${path.basename(targetPath)} would be invalid (${problem}); fail closed`);
      return printRecovery(out, options.json, 2);
    }
    writeFileAtomic(targetPath, JSON.stringify(releasedRecord, null, 2) + '\n');
    try {
      appendOwnTelemetryLine(options.hostAdmissionRoot, previous.sessionId, {
        schema: HOST_ADMISSION_DTO,
        kind: 'release',
        project: GOLDSETTLE_PROJECT,
        sessionId: previous.sessionId,
        card: previous.card,
        releasedAtUtc: now.toISOString(),
      });
    } catch (e) {
      out.warnings.push(`release telemetry not recorded: ${e.message}`);
    }
  }
  out.decision = 'ALLOW';
  out.recovered = {
    resource: out.resource,
    file: path.basename(targetPath),
    action,
    actor: out.actor,
    reason: out.reason,
    recoveredAt: auditRecord.recoveredAt,
    auditPath,
  };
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
  const hostAdmission = {
    root: options.hostAdmissionRoot,
    exists: fs.existsSync(options.hostAdmissionRoot),
    contract: HOST_ADMISSION_DTO,
    registryPresent: fs.existsSync(rootPaths.registry),
    profilesPresent: fs.existsSync(rootPaths.profiles),
    telemetryPresent: fs.existsSync(rootPaths.telemetry),
    ownNamespace: {
      registry: fs.existsSync(rootPaths.ownRegistry),
      profiles: fs.existsSync(rootPaths.ownProfiles),
      telemetry: fs.existsSync(rootPaths.ownTelemetry),
      // Gold-absent means no Gold registry/telemetry entries exist; a Gold class profile may exist.
      absent: !fs.existsSync(rootPaths.ownRegistry) && !fs.existsSync(rootPaths.ownTelemetry),
    },
    reservations: [],
  };
  if (hostAdmission.exists) {
    const registry = readOwnReservationFiles(options.hostAdmissionRoot);
    for (const entry of registry.entries) {
      if (entry.error) {
        hostAdmission.reservations.push({ file: entry.file, status: entry.filePath ? 'corrupt' : 'unexpected', error: entry.error });
        continue;
      }
      const res = entry.reservation;
      const expired = now.getTime() >= Date.parse(res.expiresAtUtc);
      const released = res.state === 'released';
      const stale = !released && expired;
      const staleReasons = [];
      if (stale) staleReasons.push(`expired at ${res.expiresAtUtc}`);
      hostAdmission.reservations.push({
        file: entry.file,
        status: released ? 'released-retained' : stale ? 'stale' : res.state,
        state: res.state,
        stale,
        staleReasons,
        sessionId: res.sessionId,
        card: res.card,
        lane: res.lane,
        class: res.class,
        effectiveSinceUtc: res.effectiveSinceUtc,
        heartbeatUtc: res.heartbeatUtc,
        expiresAtUtc: res.expiresAtUtc,
        releasedUtc: released ? res.releasedUtc : null,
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
    if (hostAdmission.exists) {
      console.log(
        `Host admission (${hostAdmission.root}, ${hostAdmission.contract}): own namespace ${hostAdmission.ownNamespace.absent ? 'absent (gold-absent: no fabricated load)' : 'present'}`
      );
      if (hostAdmission.reservations.length > 0) {
        console.log(`Host admission reservations: ${hostAdmission.reservations.length}`);
        for (const r of hostAdmission.reservations) {
          if (r.status === 'corrupt' || r.status === 'unexpected') console.log(`  ${r.status} ${r.file}: ${r.error}`);
          else console.log(`  ${r.status} ${r.sessionId} card=${r.card} lane=${r.lane} class=${r.class} expires=${r.expiresAtUtc}${r.releasedUtc ? ` released=${r.releasedUtc}` : ''}${r.stale ? ` (${r.staleReasons.join(', ')})` : ''}`);
        }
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
    demandClass: flags.class !== undefined ? String(flags.class).trim() : null,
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
      case 'calibrate':
        return runCalibrate(options);
      case 'cleanup-released':
        return runCleanupReleased(options);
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
  CANONICAL_CLASSES,
  CANONICAL_NAMESPACES,
  CHECKPOINTS,
  CHECK_SCHEMA,
  DEFAULT_MAX_LANES,
  DEFAULT_TTL_SECONDS,
  GOLDSETTLE_PROJECT,
  GOLD_TOOL_VERSION,
  HOST_ADMISSION_DEFAULT_ROOT,
  HOST_ADMISSION_DTO,
  HOST_PROBE_SCHEMA,
  LEASE_SCHEMA,
  PROFILE_MIN_SAMPLES,
  RECOVERY_SCHEMA,
  REFLECTION_WINDOW_SECONDS,
  RELEASED_ENTRY_RETENTION_DAYS,
  SAMPLE_TTL_SECONDS,
  CliError,
  adaptivePolicyState,
  admissionLockShapeProblem,
  annotateLeaseEntry,
  canonicalDemandProblem,
  canonicalProfileProblem,
  canonicalReservationProblem,
  canonicalResource,
  canonicalTelemetryRecordProblem,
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
  probeSnapshotProblem,
  readLeaseEntries,
  requiredLocks,
  safeResourceName,
  sessionIdFor,
  testDbProblem,
};
