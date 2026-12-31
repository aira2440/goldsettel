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

export function readJsonFile(file, label) {
  let text;
  try {
    const raw = fs.readFileSync(file, 'utf8');
    text = raw.replace(/\r\n/g, '\n');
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

export function isInsideRepo(target, repoRoot = REPO_ROOT) {
  const resolved = path.resolve(target);
  const rel = path.relative(path.resolve(repoRoot), resolved);
  return rel !== '' && !rel.startsWith('..') && !path.isAbsolute(rel);
}

export function isOutsideOrGitIgnored(target, repoRoot = REPO_ROOT) {
  const resolved = path.resolve(target);
  if (!isInsideRepo(resolved, repoRoot)) return resolved !== path.resolve(repoRoot);
  const rel = path.relative(path.resolve(repoRoot), resolved).split(path.sep).join('/');
  const proc = spawnSync('git', ['-C', repoRoot, 'check-ignore', '-q', '--', rel], {
    encoding: 'utf8',
    windowsHide: true,
  });
  return proc.status === 0;
}

export function assertOutputPathAllowed(target, label, repoRoot = REPO_ROOT) {
  const resolved = path.resolve(target);
  if (resolved === path.resolve(repoRoot) || !isOutsideOrGitIgnored(resolved, repoRoot)) {
    throw new CliError(
      'OUTPUT_PATH_NOT_ALLOWED',
      `${label} must be outside the repository or at a git-ignored path`,
    );
  }
  return resolved;
}

export function defaultEvidenceDir(runId) {
  const lane = process.env.GOLDSETTLE_LANE || 'B';
  return path.join(os.tmpdir(), 'gs-evidence', lane, 'OCR-16A', runId);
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
    .sort((a, b) => a.name.localeCompare(b.name));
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