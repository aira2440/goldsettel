import fs from 'node:fs';
import path from 'node:path';
import os from 'node:os';
import crypto from 'node:crypto';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

export const LIB_DIR = path.dirname(fileURLToPath(import.meta.url));
export const BENCH_DIR = path.resolve(LIB_DIR, '..');
export const REPO_ROOT = path.resolve(BENCH_DIR, '..', '..');
export const SYNTHETIC_DIR = path.join(BENCH_DIR, 'synthetic');
export const EVALUATOR_PATH = path.join(REPO_ROOT, 'scripts', 'receipt_eval.py');
export const HARNESS_VERSION = '1.0.0';

export class CliError extends Error {
  constructor(code, message, options = {}) {
    super(message);
    this.name = 'CliError';
    this.code = code;
    this.exitCode = options.exitCode ?? 2;
    this.blockers = options.blockers ?? [{ code, message }];
    this.details = options.details ?? {};
  }
}

export function sha256Bytes(data) {
  return crypto.createHash('sha256').update(data).digest('hex');
}

export function sha256Text(text) {
  return sha256Bytes(Buffer.from(text, 'utf8'));
}

export function sha256File(file) {
  return sha256Bytes(fs.readFileSync(file));
}

export function canonicalize(value) {
  if (Array.isArray(value)) return value.map(canonicalize);
  if (value && typeof value === 'object') {
    const out = {};
    for (const key of Object.keys(value).sort()) {
      if (value[key] !== undefined) out[key] = canonicalize(value[key]);
    }
    return out;
  }
  return value;
}

export function stableStringify(value, space = 0) {
  return JSON.stringify(canonicalize(value), null, space);
}

export function canonicalHash(value) {
  return sha256Text(stableStringify(value));
}

export function compareCodeUnits(a, b) {
  return a < b ? -1 : a > b ? 1 : 0;
}

export function randomHex(bytes = 4) {
  return crypto.randomBytes(bytes).toString('hex');
}

export function normalizeLineEndings(text) {
  return text.replace(/\r\n/g, '\n');
}

export function safeSha256TextFile(file) {
  try {
    return sha256Text(normalizeLineEndings(fs.readFileSync(file, 'utf8')));
  } catch {
    return null;
  }
}

export function readJsonFile(file, label) {
  let text;
  try {
    const raw = fs.readFileSync(file, 'utf8');
    text = normalizeLineEndings(raw);
  } catch {
    throw new CliError('FILE_UNREADABLE', `${label} could not be read`);
  }
  try {
    return { value: JSON.parse(text), text, sha256: sha256Text(text) };
  } catch {
    throw new CliError('INVALID_JSON', `${label} is not valid JSON`);
  }
}

export function writeTextFile(file, text) {
  fs.mkdirSync(path.dirname(file), { recursive: true });
  fs.writeFileSync(file, text, 'utf8');
}

export function writeJsonFile(file, value, pretty = true) {
  writeTextFile(file, stableStringify(value, pretty ? 2 : 0) + '\n');
}

export function writeTextFileAtomic(file, text) {
  const abs = path.resolve(file);
  const dir = path.dirname(abs);
  fs.mkdirSync(dir, { recursive: true });
  if (fs.existsSync(abs)) {
    throw new CliError('OUTPUT_EXISTS', 'output file already exists; refusing overwrite');
  }
  const tmp = path.join(dir, `.${path.basename(abs)}.tmp-${process.pid}-${randomHex()}`);
  try {
    fs.writeFileSync(tmp, text, { encoding: 'utf8', flag: 'wx' });
    fs.renameSync(tmp, abs);
  } catch (error) {
    try { fs.unlinkSync(tmp); } catch { /* best effort */ }
    if (error instanceof CliError) throw error;
    throw new CliError('OUTPUT_WRITE_FAILED', 'output file could not be written');
  }
}

export function writeOutputPairAtomic(outDir, files) {
  const dir = path.resolve(outDir);
  fs.mkdirSync(path.dirname(dir), { recursive: true });
  try {
    fs.mkdirSync(dir);
  } catch (error) {
    if (error && error.code === 'EEXIST') {
      throw new CliError('OUTPUT_DIR_EXISTS', 'output directory already exists; refusing overwrite');
    }
    throw new CliError('OUTPUT_WRITE_FAILED', 'output directory could not be created');
  }
  const staged = [];
  try {
    for (const { name, text } of files) {
      const final = path.join(dir, name);
      const tmp = path.join(dir, `.${name}.tmp-${process.pid}-${randomHex()}`);
      const entry = { tmp, final };
      staged.push(entry);
      fs.writeFileSync(tmp, text, { encoding: 'utf8', flag: 'wx' });
    }
    for (const entry of staged) fs.renameSync(entry.tmp, entry.final);
  } catch {
    for (const entry of staged) {
      try { fs.unlinkSync(entry.tmp); } catch { /* best effort */ }
      try { fs.unlinkSync(entry.final); } catch { /* best effort */ }
    }
    try { fs.rmdirSync(dir); } catch { /* best effort */ }
    throw new CliError('OUTPUT_WRITE_FAILED', 'report/manifest output pair could not be written atomically');
  }
}

export function resolveRealPath(target) {
  const abs = path.resolve(target);
  try {
    return fs.realpathSync.native(abs);
  } catch {
    // Resolve the nearest existing ancestor so symlink/junction containment is checked.
  }
  let current = abs;
  const tail = [];
  while (true) {
    const parent = path.dirname(current);
    if (parent === current) break;
    tail.unshift(path.basename(current));
    current = parent;
    try {
      const realAncestor = fs.realpathSync.native(current);
      return path.join(realAncestor, ...tail);
    } catch {
      // keep walking up
    }
  }
  return abs;
}

export function sameFilePath(a, b) {
  const left = resolveRealPath(path.resolve(a));
  const right = resolveRealPath(path.resolve(b));
  if (process.platform === 'win32') return left.toLowerCase() === right.toLowerCase();
  return left === right;
}

function repoPathGuard(target, repoRoot) {
  const repoAbs = path.resolve(repoRoot);
  const repoReal = resolveRealPath(repoAbs);
  const abs = path.resolve(target);
  const real = resolveRealPath(abs);
  const pairs = [
    { target: abs, base: repoAbs },
    { target: real, base: repoReal },
  ];
  for (const { target: candidate, base } of pairs) {
    const rel = path.relative(base, candidate);
    if (rel === '' || (!rel.startsWith('..') && !path.isAbsolute(rel))) {
      const relPosix = rel.split(path.sep).join('/');
      if (!relPosix) return false;
      const proc = spawnSync('git', ['-C', repoAbs, 'check-ignore', '-q', '--', relPosix], {
        encoding: 'utf8',
        windowsHide: true,
      });
      if (proc.status !== 0) return false;
    }
  }
  return abs !== repoAbs && real !== repoReal;
}

export function isInsideRepo(target, repoRoot = REPO_ROOT) {
  const rel = path.relative(path.resolve(repoRoot), path.resolve(target));
  return rel !== '' && !rel.startsWith('..') && !path.isAbsolute(rel);
}

export function isOutsideOrGitIgnored(target, repoRoot = REPO_ROOT) {
  return repoPathGuard(target, repoRoot);
}

export function assertOutputPathAllowed(target, label, repoRoot = REPO_ROOT) {
  const resolved = path.resolve(target);
  if (resolved === path.resolve(repoRoot) || !isOutsideOrGitIgnored(resolved, repoRoot)) {
    throw new CliError(
      'OUTPUT_PATH_NOT_ALLOWED',
      `${label} must be outside the repository or at a git-ignored path (after resolving symlinks/junctions)`,
    );
  }
  return resolved;
}

export function validateLane() {
  const lane = (process.env.GOLDSETTLE_LANE || 'B').trim();
  if (!/^[A-Za-z][A-Za-z0-9_-]{0,31}$/.test(lane)) {
    throw new CliError('INVALID_LANE', 'GOLDSETTLE_LANE must be a simple lane identifier (letters, digits, _ or -)');
  }
  return lane;
}

export function defaultEvidenceDir(runId) {
  const lane = validateLane();
  if (!/^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$/.test(runId)) {
    throw new CliError('INVALID_RUN_ID', 'run identifier is invalid');
  }
  return path.join(os.tmpdir(), 'gs-evidence', lane, 'OCR-16A', runId);
}

export function displayPath(target) {
  const abs = path.resolve(target);
  const tempRoot = path.resolve(os.tmpdir());
  const rel = path.relative(tempRoot, abs);
  if (rel && !rel.startsWith('..') && !path.isAbsolute(rel)) {
    return '%TEMP%/' + rel.split(path.sep).join('/');
  }
  return path.basename(abs);
}

export function createTempDir(prefix) {
  return fs.mkdtempSync(path.join(os.tmpdir(), prefix));
}

export function removeDir(dir) {
  try {
    fs.rmSync(dir, { recursive: true, force: true });
  } catch {
    // best-effort cleanup of a disposable temp directory
  }
}

export function listFilesRecursive(baseDir, relativeDir = '') {
  const dir = path.join(baseDir, relativeDir);
  const entries = fs.readdirSync(dir, { withFileTypes: true })
    .sort((a, b) => compareCodeUnits(a.name, b.name));
  const files = [];
  for (const entry of entries) {
    const rel = path.join(relativeDir, entry.name);
    if (entry.isDirectory()) files.push(...listFilesRecursive(baseDir, rel));
    else if (entry.isFile()) files.push(rel.split(path.sep).join('/'));
  }
  return files;
}

export function safeSha256File(file) {
  try {
    return sha256File(file);
  } catch {
    return null;
  }
}

export function blocker(code, message, extra = {}) {
  return { code, message, ...extra };
}