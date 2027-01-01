#!/usr/bin/env node
// OCR-16C provisional crop/label-anchor diagnostic (evidence only; NOT final acceptance).
// Flags: PROVISIONAL_TUNE_ONLY / NO_INDEPENDENT_TRUTH / NOT_FINAL_ACCEPTANCE / NOT_MODEL_SELECTION.
// Output is aggregate-only (no receipt values, raw text, sample ids, images or private paths).
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import crypto from 'node:crypto';
import { spawn, spawnSync, execFile } from 'node:child_process';
import {
  CliError, sha256Bytes, sha256File, assertOutputPathAllowed, displayPath, REPO_ROOT,
} from './lib/common.mjs';

const SCHEMA = 'goldsettle-ocr16c-provisional-crop-eval-v1';
const PROTOCOL = 'goldsettle-ocr16c-provisional-crop-v1';
const CEILING_PCT = 75;
const MAX_ROWS = 35;
const PILOT_POSITIVES = ['1', '2', '10', '14', '32'];
const NEGATIVE_ROW = '22';
const POSITIVE_CLASS = 'AS_PROPOSED';
const NEGATIVE_CLASS = 'NON_RECEIPT_EXCLUDE_POSITIVE_BENCHMARK';
const STATUS_ACCEPTED = 'OWNER_REVIEWED_MACHINE_ASSISTED';
const STATUS_CORRECTED = 'OWNER_CORRECTED_NORMALIZATION_CANDIDATE';
const STATUS_NON_RECEIPT = 'OWNER_CONFIRMED_NON_RECEIPT';
const CAPS = {
  perToolTimeoutMs: 15000,
  perSlipCapMs: 30000,
  maxConsecutiveTimeouts: 2,
  pilotOverallCapMs: 150000,
  expandOverallCapMs: 420000,
  allOverallCapMs: 480000,
  cropOutputCapBytes: 64 * 1024,
  anchorOutputCapBytes: 384 * 1024,
  magickOutputCapBytes: 2400 * 2400 * 3 + 1024,
  rasterMaxDim: 2400,
  projectedWritesBoundBytes: 64 * 1024 * 1024,
  cropsPerFieldCap: 2,
};
const MAGICK_PREFIX = ['-limit', 'thread', '1', '-limit', 'memory', '128MiB', '-limit', 'map', '0',
  '-limit', 'disk', '0', '-limit', 'width', '6000', '-limit', 'height', '6000'];
const MAGICK_SUFFIX = ['-background', 'white', '-alpha', 'remove', '-colorspace', 'sRGB',
  '-resize', '2400x2400>', '-depth', '8', 'ppm:-'];
const CODER_BY_SUFFIX = { '.jpg': 'jpeg', '.jpeg': 'jpeg', '.png': 'png', '.webp': 'webp' };

class Refused extends Error {
  constructor(code, detail = '') {
    super(`${code}: ${detail}`);
    this.name = 'Refused';
    this.code = code;
    this.detail = detail;
  }
}
const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
const round1 = (value) => Math.round(value * 10) / 10;
const utcNow = () => new Date().toISOString();

function parseArgs(argv) {
  const args = { mode: null, flags: {} };
  const needValue = new Set(['mode', 'owner-reviewed', 'queue', 'sample-root', 'out-dir', 'repo', 'tools-dir', 'pilot-state']);
  for (let i = 0; i < argv.length; i += 1) {
    const token = argv[i];
    if (!token.startsWith('--')) throw new Refused('ARG_UNKNOWN', 'unexpected positional argument');
    const key = token.slice(2);
    if (!needValue.has(key)) throw new Refused('ARG_UNKNOWN', `unknown flag --${key}`);
    const value = argv[i + 1];
    if (value === undefined || value.startsWith('--')) throw new Refused('ARG_MISSING_VALUE', `--${key} requires a value`);
    args[key] = value;
    i += 1;
  }
  for (const key of ['mode', 'owner-reviewed', 'queue', 'sample-root', 'out-dir']) {
    if (!args[key]) throw new Refused('ARG_REQUIRED', `--${key} is required`);
  }
  if (!['pilot', 'expand', 'all'].includes(args.mode)) {
    throw new Refused('MODE_INVALID', 'mode must be pilot, expand or all');
  }
  args.repo = args.repo || REPO_ROOT;
  return args;
}

function normalizeText(value) {
  let out = '';
  for (const ch of String(value ?? '')) {
    const o = ch.codePointAt(0);
    if (o >= 0x06f0 && o <= 0x06f9) out += String.fromCharCode(48 + (o - 0x06f0));
    else if (o >= 0x0660 && o <= 0x0669) out += String.fromCharCode(48 + (o - 0x0660));
    else if (o === 0x066c) out += ',';
    else if (o === 0x066b) out += '.';
    else if (o === 0x064a || o === 0x0649 || o === 0x0626) out += '\u06cc';
    else if (o === 0x0643) out += '\u06a9';
    else if (o === 0x0629 || o === 0x06c0) out += '\u0647';
    else if (o === 0x0622 || o === 0x0623 || o === 0x0625 || o === 0x0671) out += '\u0627';
    else if (o === 0x0624) out += '\u0648';
    else if (o === 0x0621 || o === 0x0640 || o === 0x200c || o === 0x200d) out += '';
    else if (o >= 0x200e && o <= 0x200f) out += '';
    else if (o >= 0x202a && o <= 0x202e) out += '';
    else if (o === 0xfeff) out += '';
    else if (o === 0x00a0) out += ' ';
    else out += ch;
  }
  return out.replace(/[\p{Mn}\p{Cf}]/gu, '');
}
function compactLabel(value) {
  return normalizeText(value).toLowerCase().replace(/[^\p{L}\p{N}]/gu, '');
}
function digitsOnly(value) {
  let out = '';
  for (const ch of String(value ?? '')) {
    const o = ch.codePointAt(0);
    if (o >= 0x06f0 && o <= 0x06f9) out += String.fromCharCode(48 + (o - 0x06f0));
    else if (o >= 0x0660 && o <= 0x0669) out += String.fromCharCode(48 + (o - 0x0660));
    else if (o >= 48 && o <= 57) out += ch;
  }
  return out;
}
function signedNegative(value) {
  const t = String(value ?? '');
  return t.includes('-') || t.includes('\u2212') || t.includes('\u2013');
}
function canonicalUnit(value) {
  const t = String(value ?? '').trim().toLowerCase();
  if (!t) return '';
  if (t.includes('rial') || t.includes('\u0631\u06cc\u0627\u0644') || t === 'irr') return 'rial';
  if (t.includes('toman') || t.includes('\u062a\u0648\u0645\u0627\u0646') || t === 'irt') return 'toman';
  return 'other';
}

const TRACKING_LABEL_FORMS = [
  '\u0634\u0645\u0627\u0631\u0647 \u067e\u06cc\u06af\u06cc\u0631\u06cc', '\u06a9\u062f \u067e\u06cc\u06af\u06cc\u0631\u06cc',
  '\u0634\u0646\u0627\u0633\u0647 \u067e\u06cc\u06af\u06cc\u0631\u06cc', '\u067e\u06cc\u06af\u06cc\u0631\u06cc',
  '\u0634\u0645\u0627\u0631\u0647 \u062a\u0631\u0627\u06a9\u0646\u0634', '\u06a9\u062f \u062a\u0631\u0627\u06a9\u0646\u0634',
  '\u0634\u0646\u0627\u0633\u0647 \u062a\u0631\u0627\u06a9\u0646\u0634', '\u062a\u0631\u0627\u06a9\u0646\u0634',
  '\u0634\u0645\u0627\u0631\u0647 \u0645\u0631\u062c\u0639', '\u06a9\u062f \u0645\u0631\u062c\u0639',
  '\u0634\u0646\u0627\u0633\u0647 \u0645\u0631\u062c\u0639', '\u0645\u0631\u062c\u0639',
  '\u0634\u0645\u0627\u0631\u0647 \u0633\u0646\u062f', '\u06a9\u062f \u0633\u0646\u062f',
  '\u0634\u0645\u0627\u0631\u0647 \u0631\u0633\u06cc\u062f', '\u06a9\u062f \u0631\u0633\u06cc\u062f',
  '\u0634\u0646\u0627\u0633\u0647 \u0631\u0633\u06cc\u062f', '\u0634\u0645\u0627\u0631\u0647 \u0639\u0645\u0644\u06cc\u0627\u062a',
  '\u06a9\u062f \u0639\u0645\u0644\u06cc\u0627\u062a', '\u0634\u0645\u0627\u0631\u0647 \u0627\u0631\u062c\u0627\u0639',
  '\u06a9\u062f \u0627\u0631\u062c\u0627\u0639', '\u06a9\u062f \u0631\u0647\u06af\u06cc\u0631\u06cc',
  '\u0634\u0645\u0627\u0631\u0647 \u0631\u0647\u06af\u06cc\u0631\u06cc', '\u0634\u0645\u0627\u0631\u0647 \u062d\u0648\u0627\u0644\u0647',
  '\u06a9\u062f \u062d\u0648\u0627\u0644\u0647', '\u0634\u0645\u0627\u0631\u0647 \u067e\u0627\u06cc\u0627',
  '\u06a9\u062f \u067e\u0627\u06cc\u0627', '\u0634\u0645\u0627\u0631\u0647 \u0633\u0627\u062a\u0646\u0627',
  '\u06a9\u062f \u0633\u0627\u062a\u0646\u0627', '\u0634\u0646\u0627\u0633\u0647',
  '\u0634\u0646\u0627\u0633\u0647 \u0648\u0627\u0631\u06cc\u0632', '\u06a9\u062f \u0648\u0627\u0631\u06cc\u0632',
  '\u0634\u0645\u0627\u0631\u0647 \u0648\u0627\u0631\u06cc\u0632', '\u0634\u0646\u0627\u0633\u0647 \u067e\u0631\u062f\u0627\u062e\u062a',
  '\u06a9\u062f \u067e\u0631\u062f\u0627\u062e\u062a', '\u0634\u0645\u0627\u0631\u0647 \u0641\u06cc\u0634',
  '\u06a9\u062f \u0641\u06cc\u0634', 'tracking number', 'tracking no', 'tracking code', 'tracking id',
  'tracking', 'reference number', 'reference no', 'reference id', 'reference', 'transaction number',
  'transaction id', 'transaction no', 'trans id', 'trans no', 'transaction', 'receipt number', 'receipt no',
  'serial no', 'serial number', 'trace id', 'trace no', 'trace number',
];
const AMOUNT_LABEL_FORMS = [
  '\u0645\u0628\u0644\u063a \u0642\u0627\u0628\u0644 \u067e\u0631\u062f\u0627\u062e\u062a', '\u0645\u0628\u0644\u063a \u06a9\u0644',
  '\u06a9\u0644 \u0645\u0628\u0644\u063a', '\u062c\u0645\u0639 \u06a9\u0644', '\u0642\u0627\u0628\u0644 \u067e\u0631\u062f\u0627\u062e\u062a',
  '\u0645\u0628\u0644\u063a', 'amount', 'total', '\u062c\u0645\u0639', '\u0628\u062f\u0647\u06cc', '\u067e\u0631\u062f\u0627\u062e\u062a',
];
const UNIT_LABEL_FORMS = ['\u0631\u06cc\u0627\u0644', '\u062a\u0648\u0645\u0627\u0646', 'rial', 'toman'];
const TRACKING_FORMS = TRACKING_LABEL_FORMS.map(compactLabel).filter((s) => s.length >= 2);
const AMOUNT_FORMS = AMOUNT_LABEL_FORMS.map(compactLabel).filter((s) => s.length >= 2);
const UNIT_FORMS = UNIT_LABEL_FORMS.map(compactLabel).filter((s) => s.length >= 2);

function checkLease() {
  const leasePath = path.join(os.tmpdir(), 'gs-lane-locks', 'gpu-model.json');
  if (!fs.existsSync(leasePath)) throw new Refused('LEASE_REQUIRED', 'gpu-model lease missing');
  let lease;
  try { lease = JSON.parse(fs.readFileSync(leasePath, 'utf8')); } catch { throw new Refused('LEASE_INVALID', 'lease not readable'); }
  const pid = Number(process.env.CLAUDE_PID);
  const ok = lease.resource === 'gpu-model' && lease.task === 'OCR-16C' && lease.lane === 'E'
    && lease.branch === 'plan/rev4.17/OCR-16C' && Number.isInteger(pid) && Number(lease.pid) === pid;
  if (!ok) throw new Refused('LEASE_MISMATCH', 'lease task/lane/branch/pid mismatch');
  if (!(Date.parse(lease.expiresAt) > Date.now())) throw new Refused('LEASE_EXPIRED', 'lease expired');
  return {
    resource: lease.resource, task: lease.task, lane: lease.lane, branch: lease.branch, pid: lease.pid,
    acquiredAt: lease.acquiredAt, heartbeatAt: lease.heartbeatAt, expiresAt: lease.expiresAt,
    checkedAtUtc: utcNow(), valid: true,
  };
}

function verifyToolchain(toolsDir) {
  const lockPath = path.join(toolsDir, 'toolchain.lock.json');
  if (!fs.existsSync(lockPath)) throw new Refused('TOOLCHAIN_LOCK_MISSING', 'toolchain.lock.json missing');
  let lock;
  try { lock = JSON.parse(fs.readFileSync(lockPath, 'utf8')); } catch { throw new Refused('TOOLCHAIN_LOCK_INVALID', 'lock not JSON'); }
  const comps = lock.components || {};
  const tess = comps.tesseract || {}; const td = comps.tessdata || {}; const magick = comps.imagemagick || {};
  const checks = {};
  const mark = (name, ok) => { checks[name] = !!ok; };
  const hashOk = (file, expected) => fs.existsSync(file) && sha256File(file) === String(expected || '').toLowerCase();
  mark('tesseract.exists', tess.path && fs.existsSync(tess.path));
  mark('tesseract.sha256', tess.path && hashOk(tess.path, tess.sha256));
  mark('tessdata.dir_isolated', td.dir && path.resolve(td.dir).toLowerCase() === path.resolve(toolsDir, 'tessdata').toLowerCase());
  const hashes = {};
  for (const f of (td.files || [])) {
    const p = path.join(td.dir || '', f.file);
    mark(`tessdata.${f.file}`, hashOk(p, f.sha256));
    if (fs.existsSync(p)) hashes[f.file] = sha256File(p);
  }
  mark('tessdata.configs_tsv', td.dir && fs.existsSync(path.join(td.dir, 'configs', 'tsv')));
  mark('imagemagick.exists', magick.exe && fs.existsSync(magick.exe));
  mark('imagemagick.sha256', magick.exe && hashOk(magick.exe, magick.exeSha256));
  const failed = Object.keys(checks).filter((k) => !checks[k]);
  if (failed.length) throw new Refused('TOOLCHAIN_LOCK_MISMATCH', failed.join(','));
  const env = { ...process.env };
  for (const key of Object.keys(env)) if (/^path$/i.test(key)) delete env[key];
  const pathDirs = [path.dirname(magick.exe)];
  if (comps.zbar && comps.zbar.exe) pathDirs.push(path.dirname(comps.zbar.exe));
  env.PATH = [...pathDirs, process.env.PATH || process.env.Path || ''].join(';');
  env.LC_ALL = 'C';
  env.OMP_THREAD_LIMIT = '1';
  env.OMP_NUM_THREADS = '1';
  env.TESSDATA_PREFIX = td.dir;
  if (tess.path) hashes.tesseract = sha256File(tess.path);
  if (magick.exe) hashes.magick = sha256File(magick.exe);
  return {
    tesseractExe: tess.path, tessdataDir: td.dir, magickExe: magick.exe, env,
    report: { checks, hashes, allChecksPass: true },
  };
}

function cpuSnapshot() {
  let idle = 0; let total = 0;
  for (const cpu of os.cpus()) {
    const t = cpu.times;
    idle += t.idle;
    total += t.user + t.nice + t.sys + t.idle + t.irq;
  }
  return { idle, total };
}
function cpuPctBetween(a, b) {
  const dt = b.total - a.total;
  if (dt <= 0) return 0;
  return Math.max(0, Math.min(100, 100 * (1 - (b.idle - a.idle) / dt)));
}
function ramPctNow() {
  const total = os.totalmem(); const free = os.freemem();
  return total > 0 ? 100 * (total - free) / total : null;
}
function diskFreeBytes(drive) {
  try {
    const s = fs.statfsSync(drive);
    const bytes = Number(s.bavail) * Number(s.bsize);
    return Number.isFinite(bytes) && bytes > 0 ? bytes : null;
  } catch { return null; }
}

class ResourceGuard {
  constructor(drives = ['C:/', 'D:/'], ceilingPct = CEILING_PCT) {
    this.drives = drives;
    this.ceiling = ceilingPct;
    this.samples = 0;
    this.peakCpu = 0; this.peakRam = 0; this.peakGpu = 0; this.peakVram = 0;
    this.vramTotal = 0; this.peakDisk = 0;
    this.minFree = Object.fromEntries(drives.map((d) => [d, null]));
    this.diskBusy = null; this.diskAt = 0; this.diskError = null; this.diskProc = null; this.diskBuf = '';
    this.gpuPct = null; this.gpuAt = 0; this.gpuError = null; this.gpuBusy = false;
    this.prevCpu = null; this.timer = null; this.baseline = null; this.firstBreach = null;
    this.localErrors = [];
  }
  startTypeperf() {
    try {
      this.diskProc = spawn('typeperf', ['\\PhysicalDisk(_Total)\\% Disk Time', '-si', '1'], { windowsHide: true });
      this.diskProc.stdout.on('data', (chunk) => {
        this.diskBuf += chunk.toString('utf8');
        let idx;
        while ((idx = this.diskBuf.indexOf('\n')) >= 0) {
          const line = this.diskBuf.slice(0, idx).replace(/\r$/, '');
          this.diskBuf = this.diskBuf.slice(idx + 1);
          const parts = line.split('","');
          if (parts.length < 2) continue;
          const raw = parts[parts.length - 1].replace(/"/g, '').trim();
          const val = Number(raw);
          if (Number.isFinite(val)) {
            this.diskBusy = Math.max(0, val); this.diskAt = Date.now();
            this.peakDisk = Math.max(this.peakDisk, this.diskBusy);
          }
        }
      });
      this.diskProc.stderr.on('data', () => {});
      this.diskProc.on('error', (e) => { this.diskError = e.code || 'typeperf error'; });
      this.diskProc.on('exit', () => { this.diskProc = null; });
    } catch (e) { this.diskError = 'typeperf spawn failed'; }
  }
  async waitDisk(ms) {
    const start = Date.now();
    while (Date.now() - start < ms) {
      if (this.diskAt > 0 && this.diskAt >= start - 100) return true;
      if (this.diskError) return false;
      await sleep(100);
    }
    return this.diskAt > 0;
  }
  sampleGpu() {
    if (this.gpuBusy) return Promise.resolve();
    this.gpuBusy = true;
    return new Promise((resolve) => {
      execFile('nvidia-smi', ['--query-gpu=utilization.gpu,memory.used,memory.total', '--format=csv,noheader,nounits'],
        { timeout: 5000, windowsHide: true }, (err, stdout) => {
          this.gpuBusy = false;
          if (err) { this.gpuError = 'nvidia-smi error'; resolve(); return; }
          const line = String(stdout || '').trim().split(/\r?\n/)[0] || '';
          const parts = line.split(',').map((s) => Number(s.trim()));
          if (parts.length < 3 || !parts.every((v) => Number.isFinite(v))) { this.gpuError = 'nvidia-smi parse'; resolve(); return; }
          const [pct, used, total] = parts;
          this.gpuPct = Math.max(0, pct); this.peakGpu = Math.max(this.peakGpu, this.gpuPct);
          this.peakVram = Math.max(this.peakVram, used); this.vramTotal = total || this.vramTotal;
          this.gpuAt = Date.now(); this.gpuError = null;
          resolve();
        });
    });
  }
  sampleLocal() {
    const c = cpuSnapshot();
    if (this.prevCpu) {
      const pct = cpuPctBetween(this.prevCpu, c);
      this.peakCpu = Math.max(this.peakCpu, pct);
    }
    this.prevCpu = c;
    const ram = ramPctNow();
    if (ram !== null) { this.peakRam = Math.max(this.peakRam, ram); }
    for (const d of this.drives) {
      const free = diskFreeBytes(d);
      if (free !== null) this.minFree[d] = this.minFree[d] === null ? free : Math.min(this.minFree[d], free);
      else this.localErrors.push(`disk_free unavailable ${d}`);
    }
    this.samples += 1;
  }
  reasons() {
    const out = [];
    if (this.peakCpu > this.ceiling) out.push(`cpu ${round1(this.peakCpu)}%`);
    if (this.peakRam > this.ceiling) out.push(`ram ${round1(this.peakRam)}%`);
    if (this.gpuAt === 0 || Date.now() - this.gpuAt > 8000 || this.gpuError) out.push('gpu probe unavailable');
    else {
      if (this.peakGpu > this.ceiling) out.push(`gpu ${round1(this.peakGpu)}%`);
      if (this.vramTotal > 0 && 100 * this.peakVram / this.vramTotal > this.ceiling) {
        out.push(`vram ${round1(100 * this.peakVram / this.vramTotal)}%`);
      }
    }
    if (this.diskAt === 0 || Date.now() - this.diskAt > 8000) out.push('disk_busy probe unavailable');
    else if (this.peakDisk > this.ceiling) out.push(`disk_busy ${round1(this.peakDisk)}%`);
    for (const e of new Set(this.localErrors)) out.push(e);
    return out;
  }
  async startFreshBaseline() {
    this.startTypeperf();
    const diskReady = await this.waitDisk(5000);
    await this.sampleGpu();
    const c0 = cpuSnapshot();
    await sleep(1000);
    const c1 = cpuSnapshot();
    const cpuPct = cpuPctBetween(c0, c1);
    const ramPct = ramPctNow();
    const free = {};
    for (const d of this.drives) { free[d] = diskFreeBytes(d); this.minFree[d] = free[d]; }
    const diskPct = this.diskAt > 0 ? this.diskBusy : null;
    const gpuPct = this.gpuAt > 0 ? this.gpuPct : null;
    const vramUsed = this.gpuAt > 0 ? this.peakVram : null;
    const vramTotal = this.gpuAt > 0 ? this.vramTotal : null;
    const vramPct = vramTotal > 0 ? 100 * vramUsed / vramTotal : null;
    const base = {
      atUtc: utcNow(), cpuPct: round1(cpuPct), ramPct: ramPct === null ? null : round1(ramPct),
      gpuPct: gpuPct === null ? null : round1(gpuPct), vramUsedMib: vramUsed, vramTotalMib: vramTotal,
      vramPct: vramPct === null ? null : round1(vramPct), diskBusyPct: diskPct === null ? null : round1(diskPct),
      freeBytes: free,
    };
    this.baseline = base;
    const reasons = [];
    if (!diskReady || diskPct === null) reasons.push('disk_busy probe unavailable');
    if (gpuPct === null || vramTotal === null) reasons.push('gpu probe unavailable');
    if (base.cpuPct > this.ceiling) reasons.push(`baseline cpu ${base.cpuPct}%`);
    if (base.ramPct === null) reasons.push('ram probe unavailable');
    else if (base.ramPct > this.ceiling) reasons.push(`baseline ram ${base.ramPct}%`);
    if (base.gpuPct !== null && base.gpuPct > this.ceiling) reasons.push(`baseline gpu ${base.gpuPct}%`);
    if (base.vramPct !== null && base.vramPct > this.ceiling) reasons.push(`baseline vram ${base.vramPct}%`);
    if (base.diskBusyPct !== null && base.diskBusyPct > this.ceiling) reasons.push(`baseline disk_busy ${base.diskBusyPct}%`);
    for (const d of this.drives) {
      if (free[d] === null) reasons.push(`disk_free unavailable ${d}`);
      else if (free[d] < CAPS.projectedWritesBoundBytes) reasons.push(`disk capacity insufficient ${d}`);
    }
    if (reasons.length) {
      this.stop();
      const code = reasons.some((r) => r.includes('unavailable')) ? 'RESOURCE_PROBE_UNAVAILABLE' : 'RESOURCE_CEILING_EXCEEDED';
      throw new Refused(code, reasons.join('; '));
    }
    this.peakCpu = Math.max(this.peakCpu, cpuPct);
    this.peakRam = Math.max(this.peakRam, ramPct);
    this.peakDisk = Math.max(this.peakDisk, diskPct);
    this.prevCpu = c1;
    this.timer = setInterval(() => {
      this.sampleLocal();
      if (Date.now() - this.gpuAt >= 1500) this.sampleGpu().catch(() => {});
      const r = this.reasons();
      if (r.length && !this.firstBreach) this.firstBreach = { atUtc: utcNow(), reasons: r };
    }, 500);
    return base;
  }
  stop() {
    if (this.timer) { clearInterval(this.timer); this.timer = null; }
    if (this.diskProc) {
      try { spawnSync('taskkill', ['/F', '/T', '/PID', String(this.diskProc.pid)], { windowsHide: true, timeout: 10000 }); } catch {}
      try { this.diskProc.kill(); } catch {}
      this.diskProc = null;
    }
    const vramPct = this.vramTotal > 0 ? round1(100 * this.peakVram / this.vramTotal) : null;
    const diskCap = {};
    for (const d of this.drives) diskCap[d] = this.minFree[d] !== null && this.minFree[d] >= CAPS.projectedWritesBoundBytes;
    return {
      samples: this.samples, peakCpuPct: round1(this.peakCpu), peakRamPct: round1(this.peakRam),
      peakGpuPct: round1(this.peakGpu), peakVramMib: this.peakVram, vramTotalMib: this.vramTotal,
      peakVramPct: vramPct, peakDiskBusyPct: round1(this.peakDisk), minDiskFreeBytes: this.minFree,
      projectedWritesBoundBytes: CAPS.projectedWritesBoundBytes, diskCapacitySufficient: diskCap,
      ceilingPct: this.ceiling, baseline: this.baseline, firstBreach: this.firstBreach,
      breaches: this.reasons(),
    };
  }
}

function killTree(pid) {
  if (!pid) return;
  try { spawnSync('taskkill', ['/F', '/T', '/PID', String(pid)], { windowsHide: true, timeout: 10000 }); } catch {}
}

function runToolGuarded(exe, args, input, env, guard, timeoutMs, outputCapBytes) {
  return new Promise((resolve, reject) => {
    const t0 = Date.now();
    let proc;
    try {
      proc = spawn(exe, args, { env, windowsHide: true, stdio: ['pipe', 'pipe', 'pipe'] });
    } catch (e) { reject(new Refused('TOOL_SPAWN_FAILED', path.basename(exe))); return; }
    const out = []; const err = [];
    let outLen = 0; let errLen = 0; let capExceeded = false; let timedOut = false; let guardReasons = null; let done = false;
    const kill = () => { killTree(proc.pid); try { proc.kill(); } catch {} };
    const finish = (error, result) => {
      if (done) return; done = true; clearInterval(poll);
      if (error) reject(error); else resolve(result);
    };
    proc.stdout.on('data', (chunk) => {
      outLen += chunk.length;
      if (outLen > outputCapBytes) { capExceeded = true; kill(); } else out.push(chunk);
    });
    proc.stderr.on('data', (chunk) => {
      errLen += chunk.length;
      if (errLen <= outputCapBytes) err.push(chunk);
    });
    proc.on('error', () => finish(new Refused('TOOL_SPAWN_FAILED', path.basename(exe))));
    const poll = setInterval(() => {
      if (done) return;
      const reasons = guard.reasons();
      if (reasons.length) { guardReasons = reasons; kill(); return; }
      if (Date.now() - t0 > timeoutMs) { timedOut = true; kill(); }
    }, 100);
    proc.on('close', (code) => {
      const ms = round1(Date.now() - t0);
      if (guardReasons) return finish(new Refused('RESOURCE_CEILING_EXCEEDED', guardReasons.join('; ')));
      if (timedOut) return finish(new Refused('TOOL_TIMEOUT', `${path.basename(exe)} exceeded ${timeoutMs}ms`));
      if (capExceeded) return finish(new Refused('TOOL_OUTPUT_LIMIT', `${path.basename(exe)} output cap exceeded`));
      return finish(null, { code, stdout: Buffer.concat(out), stderr: Buffer.concat(err).toString('utf8'), ms });
    });
    try { proc.stdin.on('error', () => {}); proc.stdin.end(input); } catch { /* ignore */ }
  });
}

function parsePpm(buf) {
  let i = 0;
  const n = buf.length;
  const nextToken = () => {
    while (i < n) {
      const ch = buf[i];
      if (ch === 9 || ch === 10 || ch === 13 || ch === 32) { i += 1; continue; }
      if (ch === 35) { while (i < n && buf[i] !== 10) i += 1; continue; }
      break;
    }
    const start = i;
    while (i < n && !(buf[i] === 9 || buf[i] === 10 || buf[i] === 13 || buf[i] === 32) && i - start < 24) i += 1;
    return buf.subarray(start, i).toString('ascii');
  };
  const magic = nextToken(); const w = Number(nextToken()); const h = Number(nextToken()); const maxv = nextToken();
  if (magic !== 'P6' || !Number.isInteger(w) || !Number.isInteger(h) || w < 1 || h < 1) throw new Refused('RASTER_INVALID', 'header');
  if (w > 2400 || h > 2400 || maxv !== '255') throw new Refused('RASTER_INVALID', 'dims/maxval');
  if (buf[i] === 13 && buf[i + 1] === 10) i += 2; else if (i < n) i += 1;
  const rgb = buf.subarray(i);
  if (rgb.length !== w * h * 3) throw new Refused('RASTER_INVALID', 'pixel length');
  return { w, h, rgb };
}
function cropPpm(raster, y0, y1) {
  const height = y1 - y0;
  const header = Buffer.from(`P6\n${raster.w} ${height}\n255\n`, 'ascii');
  const rowBytes = raster.w * 3;
  const slice = raster.rgb.subarray(y0 * rowBytes, y1 * rowBytes);
  return Buffer.concat([header, slice]);
}
function parseTsvWords(tsvText, width, height) {
  const lines = String(tsvText || '').split(/\r?\n/);
  const header = (lines[0] || '').split('\t');
  const idx = {};
  header.forEach((name, i) => { idx[name] = i; });
  const required = ['level', 'left', 'top', 'width', 'height', 'conf', 'text'];
  if (required.some((k) => idx[k] === undefined)) throw new Refused('TSV_INVALID', 'missing columns');
  const words = [];
  for (const line of lines.slice(1)) {
    const p = line.split('\t');
    if (p.length < header.length) continue;
    if (p[idx.level] !== '5') continue;
    const x = Number(p[idx.left]); const y = Number(p[idx.top]);
    const w = Number(p[idx.width]); const h = Number(p[idx.height]); const conf = Number(p[idx.conf]);
    const text = p.slice(idx.text).join('\t').trim();
    if (!text || !Number.isFinite(conf) || conf < 0 || conf > 100) continue;
    if (![x, y, w, h].every(Number.isFinite) || x < 0 || y < 0 || w < 1 || h < 1 || w > width - x || h > height - y) continue;
    words.push({ left: x, top: y, w, h, conf, text });
  }
  return words;
}

function visualRows(words) {
  const sorted = words.slice().sort((a, b) => (a.top - b.top) || (a.left - b.left));
  const rows = [];
  for (const word of sorted) {
    const cy = word.top + word.h / 2;
    let hit = null; let best = Infinity;
    for (const row of rows) {
      const tolerance = 0.6 * Math.max(word.h, row.h);
      const d = Math.abs(cy - row.cy);
      if (d <= tolerance && d < best) { best = d; hit = row; }
    }
    if (!hit) {
      hit = { words: [], top: word.top, bottom: word.top + word.h, left: word.left, right: word.left + word.w, h: word.h, cy };
      rows.push(hit);
    }
    hit.words.push(word);
    hit.top = Math.min(hit.top, word.top); hit.bottom = Math.max(hit.bottom, word.top + word.h);
    hit.left = Math.min(hit.left, word.left); hit.right = Math.max(hit.right, word.left + word.w);
    hit.h = Math.max(hit.h, word.h); hit.cy = (hit.top + hit.bottom) / 2;
  }
  rows.sort((a, b) => a.top - b.top);
  for (const row of rows) {
    row.words.sort((a, b) => a.left - b.left);
    const fwd = row.words.map((w) => compactLabel(w.text)).join('');
    const rev = row.words.slice().reverse().map((w) => compactLabel(w.text)).join('');
    row.fwd = fwd; row.rev = rev;
  }
  return rows;
}
function findAnchorRow(rows, forms) {
  const usable = (forms || []).filter((f) => typeof f === 'string' && f.length >= 2);
  if (!usable.length) return null;
  for (const row of rows) {
    for (const form of usable) {
      if (row.fwd.includes(form) || row.rev.includes(form)) return row;
    }
  }
  return null;
}
function cropBand(row, kind, height) {
  const h = Math.max(12, row.bottom - row.top);
  const y0raw = Math.floor(row.top - 0.35 * h);
  const y1raw = Math.ceil(row.bottom + (kind === 'A' ? 0.9 : 1.9) * h);
  const y0 = Math.max(0, Math.min(height - 1, y0raw));
  const y1 = Math.max(y0 + 1, Math.min(height, y1raw));
  return { y0, y1 };
}
function trackingAnchorForms(row) {
  const specific = compactLabel(row.printedLabelRaw);
  const forms = [];
  if (specific.length >= 2 && specific !== 'none' && specific !== 'unknown') forms.push(specific);
  return forms.concat(TRACKING_FORMS);
}

function parseCsv(text) {
  const s = String(text || '').replace(/^\uFEFF/, '');
  const rows = []; let row = []; let field = ''; let quoted = false;
  for (let i = 0; i < s.length; i += 1) {
    const ch = s[i];
    if (quoted) {
      if (ch === '"') { if (s[i + 1] === '"') { field += '"'; i += 1; } else quoted = false; }
      else field += ch;
    } else if (ch === '"') quoted = true;
    else if (ch === ',') { row.push(field); field = ''; }
    else if (ch === '\r') { if (s[i + 1] === '\n') i += 1; row.push(field); field = ''; rows.push(row); row = []; }
    else if (ch === '\n') { row.push(field); field = ''; rows.push(row); row = []; }
    else field += ch;
  }
  if (field.length > 0 || row.length > 0) { row.push(field); rows.push(row); }
  return rows.filter((r) => !(r.length === 1 && r[0] === ''));
}

function readOwnerCsv(file) {
  if (!fs.existsSync(file)) throw new Refused('INPUT_MISSING', 'owner-reviewed CSV missing');
  const table = parseCsv(fs.readFileSync(file, 'utf8'));
  if (table.length !== 36) throw new Refused('NOT_PROVISIONAL_OWNER_REVIEWED', `expected 35 rows, got ${table.length - 1}`);
  const header = table[0];
  const rows = table.slice(1).map((cells) => {
    const obj = {};
    header.forEach((h, i) => { obj[h] = cells[i] ?? ''; });
    return obj;
  });
  if (rows.map((r) => r.number).join(',') !== Array.from({ length: 35 }, (_, i) => String(i + 1)).join(',')) {
    throw new Refused('OWNER_REVIEWED_ORDER', 'row numbers are not 1..35 in order');
  }
  const sampleSet = new Set(rows.map((r) => r.sample));
  if (sampleSet.size !== 35 || rows.some((r) => !/^f-[0-9a-f]{16}$/.test(r.sample))) {
    throw new Refused('OWNER_REVIEWED_SAMPLES', 'sample ids invalid or duplicated');
  }
  if (rows.some((r) => r.humanIndependentLabel !== 'false')) {
    throw new Refused('NOT_PROVISIONAL_OWNER_REVIEWED', 'independent human label marker present');
  }
  if (rows.some((r) => r.reviewStatus !== 'CANDIDATE_PENDING_HUMAN_REVIEW')) {
    throw new Refused('NOT_PROVISIONAL_OWNER_REVIEWED', 'reviewStatus changed from machine review aid');
  }
  const statusShape = {}; const classShape = {};
  for (const r of rows) {
    statusShape[r.ownerReviewStatus] = (statusShape[r.ownerReviewStatus] || 0) + 1;
    classShape[r.ownerClassification] = (classShape[r.ownerClassification] || 0) + 1;
  }
  const statusOk = JSON.stringify(statusShape) === JSON.stringify({
    [STATUS_ACCEPTED]: 33, [STATUS_CORRECTED]: 1, [STATUS_NON_RECEIPT]: 1,
  });
  if (!statusOk || classShape[POSITIVE_CLASS] !== 34 || classShape[NEGATIVE_CLASS] !== 1 || Object.keys(classShape).length !== 2) {
    throw new Refused('OWNER_REVIEWED_STATUS_SHAPE', 'owner review shape differs from r1');
  }
  const byNum = Object.fromEntries(rows.map((r) => [r.number, r]));
  if (byNum['14'].ownerReviewStatus !== STATUS_CORRECTED || byNum['22'].ownerReviewStatus !== STATUS_NON_RECEIPT) {
    throw new Refused('OWNER_REVIEWED_ROWS', 'row 14/22 owner status mismatch');
  }
  if (byNum['22'].ownerClassification !== NEGATIVE_CLASS || byNum['14'].ownerClassification !== POSITIVE_CLASS) {
    throw new Refused('OWNER_REVIEWED_ROWS', 'row 14/22 classification mismatch');
  }
  if (!signedNegative(byNum['14'].amount) || signedNegative(byNum['14'].normalizedAmountCandidate)) {
    throw new Refused('OWNER_SIGN_SHAPE_MISMATCH', 'row 14 must preserve original negative and normalized positive');
  }
  if (!signedNegative(byNum['32'].amount) || !signedNegative(byNum['32'].normalizedAmountCandidate)) {
    throw new Refused('OWNER_SIGN_SHAPE_MISMATCH', 'row 32 signed original/normalized required');
  }
  for (const r of rows) {
    if (r.ownerClassification !== POSITIVE_CLASS) continue;
    if (r.normalizedAmountCandidate.trim() === '' || digitsOnly(r.tracking) === '' || digitsOnly(r.amount) === '') {
      throw new Refused('OWNER_REFERENCE_SHAPE', 'positive reference missing normalized amount or digits');
    }
  }
  if (JSON.stringify(rows).toLowerCase().includes('synthetic')) {
    throw new Refused('SYNTHETIC_OR_TEST_DATA_REFUSED', 'synthetic marker in owner-reviewed input');
  }
  return rows;
}

function readQueue(file) {
  if (!fs.existsSync(file)) throw new Refused('INPUT_MISSING', 'annotation queue missing');
  const rows = fs.readFileSync(file, 'utf8').split(/\r?\n/).filter((l) => l.trim()).map((l) => JSON.parse(l));
  if (rows.length !== MAX_ROWS) throw new Refused('QUEUE_SHAPE', `queue rows ${rows.length}`);
  if (rows.some((r) => r.truth !== null && r.truth !== undefined)) throw new Refused('QUEUE_TRUTH_PRESENT', 'queue must have null truth');
  if (rows.some((r) => String(r.sample || '').startsWith('syn'))) throw new Refused('SYNTHETIC_OR_TEST_DATA_REFUSED', 'synthetic queue sample');
  return rows;
}

function opaqueId(relativePosix) {
  return 'f-' + sha256Bytes(Buffer.from('file:' + relativePosix, 'utf8')).slice(0, 16);
}
function walkImages(root) {
  const out = [];
  const visit = (dir) => {
    const entries = fs.readdirSync(dir, { withFileTypes: true }).sort((a, b) => (a.name < b.name ? -1 : a.name > b.name ? 1 : 0));
    for (const entry of entries) {
      const full = path.join(dir, entry.name);
      if (entry.isDirectory()) {
        if (path.resolve(full).toLowerCase() === path.resolve(root, 'derived').toLowerCase()) continue;
        visit(full);
      } else if (entry.isFile()) {
        const suffix = path.extname(entry.name).toLowerCase();
        if (CODER_BY_SUFFIX[suffix]) out.push(full);
      }
    }
  };
  visit(root);
  return out;
}

function resolveImages(queue, sampleRoot) {
  if (!fs.existsSync(sampleRoot)) throw new Refused('INPUT_MISSING', 'sample root missing');
  const root = path.resolve(sampleRoot);
  const found = new Map();
  for (const full of walkImages(root)) {
    const rel = path.relative(root, full).split(path.sep).join('/');
    found.set(opaqueId(rel), full);
  }
  const out = {};
  let shaMismatched = 0; let resolved = 0;
  for (const row of queue) {
    const file = found.get(row.sample);
    if (!file) continue;
    resolved += 1;
    const digest = sha256File(file);
    if (digest !== row.sha256) shaMismatched += 1;
    out[row.sample] = { file, digest };
  }
  if (resolved !== queue.length) throw new Refused('IMAGE_RESOLUTION_MISSING', `resolved ${resolved}/${queue.length}`);
  if (shaMismatched) throw new Refused('IMAGE_SHA_MISMATCH', `${shaMismatched} image SHA mismatches`);
  return out;
}

function bankCode(raw) {
  const lower = normalizeText(raw).toLowerCase();
  const rules = [
    ['baambank.ir', 'B_BAM_DOMAIN'], ['baam.bmi.ir', 'B_BAM_BMI_DOMAIN'], ['blubank', 'B_BLUBANK'],
    ['refah', 'B_REFAH_KARGARAN'], ['unknown', 'UNKNOWN'], ['none', 'NONE'],
    ['\u06a9\u0634\u0627\u0648\u0631\u0632\u06cc', 'B_KESHAVARZI'], ['\u0645\u0644\u06cc', 'B_MELLI'],
    ['\u062a\u062c\u0627\u0631\u062a', 'B_TEJARAT'], ['\u067e\u0627\u0633\u0627\u0631\u06af\u0627\u062f', 'B_PASARGAD'],
    ['\u0635\u0627\u062f\u0631\u0627\u062a', 'B_SADERAT'], ['\u0645\u0647\u0631', 'B_MEHRIRAN'],
  ];
  for (const [needle, code] of rules) if (lower.includes(needle)) return code;
  if (lower === '\u0628\u0627\u0645') return 'B_BAM';
  return 'B_OTHER_' + sha256Bytes(Buffer.from(String(raw || ''), 'utf8')).slice(0, 6);
}

function referenceShape(rows) {
  const positives = rows.filter((r) => r.ownerClassification === POSITIVE_CLASS);
  const units = {};
  for (const r of positives) { const u = canonicalUnit(r.unit) || 'empty'; units[u] = (units[u] || 0) + 1; }
  return {
    positiveN: positives.length,
    negativeN: rows.length - positives.length,
    trackingLatinTokenRows: positives.filter((r) => /[A-Za-z]/.test(r.tracking)).length,
    unitCanonical: units,
    signedNegativePositiveRows: rows.filter((r) => r.ownerClassification === POSITIVE_CLASS && signedNegative(r.amount)).map((r) => r.number),
    normalizedPositiveVsSignedRows: rows.filter((r) => signedNegative(r.amount) !== signedNegative(r.normalizedAmountCandidate)).map((r) => r.number),
  };
}

function extractRuns(normText) {
  const runs = [];
  const re = /[0-9](?:[0-9,]*[0-9])?/g;
  let m;
  while ((m = re.exec(normText)) !== null) {
    const digits = m[0].replace(/,/g, '');
    if (!digits) continue;
    let j = m.index - 1;
    while (j >= 0 && (normText[j] === ' ' || normText[j] === '\t')) j -= 1;
    const negative = j >= 0 && ('-\u2212\u2013'.includes(normText[j]));
    runs.push({ start: m.index, end: m.index + m[0].length, digits, negative });
  }
  return runs;
}
function literalKey(value) {
  return normalizeText(value).toLowerCase().replace(/\s+/g, '');
}
function extractFieldCandidate(field, text) {
  const norm = normalizeText(text || '');
  if (!norm.trim()) return null;
  if (field === 'tracking') {
    const runs = extractRuns(norm);
    if (!runs.length) return null;
    let best = runs[0];
    for (const r of runs) {
      if (r.digits.length > best.digits.length || (r.digits.length === best.digits.length && r.start < best.start)) best = r;
    }
    let literal = best.digits;
    const tokRe = /[A-Za-z0-9]+/g; let m;
    while ((m = tokRe.exec(norm)) !== null) {
      if (m.index <= best.start && m.index + m[0].length > best.start) { literal = m[0]; break; }
    }
    return { digits: best.digits, literal };
  }
  if (field === 'amount') {
    const runs = extractRuns(norm);
    if (!runs.length) return null;
    const val = (d) => BigInt(d.replace(/^0+/, '') || '0');
    let best = runs[0];
    for (const r of runs) {
      const rv = val(r.digits); const bv = val(best.digits);
      if (rv > bv || (rv === bv && r.start < best.start)) best = r;
    }
    return { digits: best.digits, negative: best.negative };
  }
  const lower = norm.toLowerCase();
  const hits = [];
  for (const [unit, tokens] of [['rial', ['rial', '\u0631\u06cc\u0627\u0644']], ['toman', ['toman', '\u062a\u0648\u0645\u0627\u0646']]]) {
    for (const token of tokens) { const idx = lower.indexOf(token); if (idx >= 0) hits.push({ idx, unit }); }
  }
  if (!hits.length) return null;
  hits.sort((a, b) => a.idx - b.idx);
  return { unit: hits[0].unit };
}

function referenceFor(row) {
  return {
    trackingDigits: digitsOnly(row.tracking),
    trackingLiteral: literalKey(row.tracking),
    amountDigits: digitsOnly(row.amount),
    amountNegative: signedNegative(row.amount),
    normDigits: digitsOnly(row.normalizedAmountCandidate || row.amount),
    normNegative: signedNegative(row.normalizedAmountCandidate || row.amount),
    unit: canonicalUnit(row.unit),
  };
}
function evalPositiveVariant(variantFields, ref) {
  const tc = variantFields.tracking.candidate;
  const ac = variantFields.amount.candidate;
  const uc = variantFields.unit.candidate;
  return {
    tracking: {
      present: !!tc,
      status: !tc ? 'missing' : (tc.digits === ref.trackingDigits ? 'match' : 'mismatch'),
      literalExact: !!tc && literalKey(tc.literal) === ref.trackingLiteral,
    },
    amount: {
      present: !!ac,
      valueStatus: !ac ? 'missing' : (ac.digits === ref.amountDigits ? 'match' : 'mismatch'),
      signedStatus: ac && ac.digits === ref.amountDigits ? (ac.negative === ref.amountNegative ? 'match' : 'mismatch') : 'na',
      normStatus: !ac ? 'missing' : ((ac.digits === ref.normDigits && ac.negative === ref.normNegative) ? 'match' : 'mismatch'),
    },
    unit: {
      present: !!uc,
      status: !uc ? 'missing' : (uc.unit === ref.unit ? 'match' : 'mismatch'),
    },
  };
}
function evalNegativeVariant(variantFields) {
  const out = {};
  for (const field of ['tracking', 'amount', 'unit']) {
    const vf = variantFields[field];
    out[field] = { textNonEmpty: !!vf.textNonEmpty, candidatePresent: !!vf.candidate };
  }
  return out;
}

function emptyBucket() {
  return {
    n: 0,
    tracking: { exactDigitsMatch: 0, digitsMismatch: 0, candidateMissing: 0, literalExactMatch: 0, literalExactMismatch: 0 },
    amount: {
      valueMatch: 0, valueMismatch: 0, candidateMissing: 0, signedMatch: 0, signedMismatch: 0, signedNotApplicable: 0,
      matchingNormMatch: 0, matchingNormMismatch: 0, matchingNormMissing: 0,
    },
    unit: { match: 0, mismatch: 0, candidateMissing: 0 },
    allThreeValueMatch: 0, allThreeLiteralMatch: 0,
  };
}
function createPositiveAgg() {
  return { n: 0, byVariant: { psm7: emptyBucket(), psm13: emptyBucket() }, anyVariant: emptyBucket(), perBank: {} };
}
function createNegativeAgg() {
  return {
    n: 0, excludedFromPositiveMetrics: true, isReceiptDerived: false,
    textNonEmpty: { psm7: { tracking: 0, amount: 0, unit: 0 }, psm13: { tracking: 0, amount: 0, unit: 0 } },
    candidatePresent: { psm7: { tracking: 0, amount: 0, unit: 0 }, psm13: { tracking: 0, amount: 0, unit: 0 } },
  };
}
function addVariantBucket(bucket, ev, allThreeValue, allThreeLiteral) {
  bucket.n += 1;
  const t = ev.tracking; const a = ev.amount; const u = ev.unit;
  if (t.status === 'match') bucket.tracking.exactDigitsMatch += 1;
  else if (t.status === 'mismatch') bucket.tracking.digitsMismatch += 1;
  else bucket.tracking.candidateMissing += 1;
  if (t.present) { if (t.literalExact) bucket.tracking.literalExactMatch += 1; else bucket.tracking.literalExactMismatch += 1; }
  if (a.valueStatus === 'match') bucket.amount.valueMatch += 1;
  else if (a.valueStatus === 'mismatch') bucket.amount.valueMismatch += 1;
  else bucket.amount.candidateMissing += 1;
  if (a.signedStatus === 'match') bucket.amount.signedMatch += 1;
  else if (a.signedStatus === 'mismatch') bucket.amount.signedMismatch += 1;
  else bucket.amount.signedNotApplicable += 1;
  if (a.normStatus === 'match') bucket.amount.matchingNormMatch += 1;
  else if (a.normStatus === 'mismatch') bucket.amount.matchingNormMismatch += 1;
  else bucket.amount.matchingNormMissing += 1;
  if (u.status === 'match') bucket.unit.match += 1;
  else if (u.status === 'mismatch') bucket.unit.mismatch += 1;
  else bucket.unit.candidateMissing += 1;
  if (allThreeValue) bucket.allThreeValueMatch += 1;
  if (allThreeLiteral) bucket.allThreeLiteralMatch += 1;
}
function unionStatus(values) {
  if (values.some((v) => v === 'match')) return 'match';
  if (values.some((v) => v === 'mismatch')) return 'mismatch';
  if (values.some((v) => v === 'na')) return 'na';
  return 'missing';
}
function addPositiveRow(agg, rowEval, bank) {
  const p7 = rowEval.perVariant.psm7; const p13 = rowEval.perVariant.psm13;
  const variants = [['psm7', p7], ['psm13', p13]];
  agg.n += 1;
  for (const [key, ev] of variants) {
    const sameVal = ev.tracking.status === 'match' && ev.amount.valueStatus === 'match' && ev.unit.status === 'match';
    const sameLit = ev.tracking.literalExact && ev.amount.signedStatus === 'match' && ev.unit.status === 'match';
    addVariantBucket(agg.byVariant[key], ev, sameVal, sameLit);
  }
  const tStatus = unionStatus([p7.tracking.status, p13.tracking.status]);
  const tPresent = p7.tracking.present || p13.tracking.present;
  const tLiteralExact = p7.tracking.literalExact || p13.tracking.literalExact;
  const aValueStatus = unionStatus([p7.amount.valueStatus, p13.amount.valueStatus]);
  const aSigned = (p7.amount.signedStatus === 'match' || p13.amount.signedStatus === 'match') ? 'match'
    : ((p7.amount.signedStatus === 'mismatch' || p13.amount.signedStatus === 'mismatch') ? 'mismatch' : 'na');
  const aNormStatus = unionStatus([p7.amount.normStatus, p13.amount.normStatus]);
  const uStatus = unionStatus([p7.unit.status, p13.unit.status]);
  const aPresent = p7.amount.present || p13.amount.present;
  const uPresent = p7.unit.present || p13.unit.present;
  const unionEv = {
    tracking: { present: tPresent, status: tStatus, literalExact: tLiteralExact },
    amount: { present: aPresent, valueStatus: aValueStatus, signedStatus: aSigned, normStatus: aNormStatus },
    unit: { present: uPresent, status: uStatus },
  };
  const allThreeUnion = tStatus === 'match' && aValueStatus === 'match' && uStatus === 'match';
  const allThreeLiteralUnion = tPresent && tLiteralExact && aSigned === 'match' && uStatus === 'match';
  const sameVariantValue = variants.some(([, ev]) => ev.tracking.status === 'match' && ev.amount.valueStatus === 'match' && ev.unit.status === 'match');
  const sameVariantLiteral = variants.some(([, ev]) => ev.tracking.literalExact && ev.amount.signedStatus === 'match' && ev.unit.status === 'match');
  addVariantBucket(agg.anyVariant, unionEv, allThreeUnion, allThreeLiteralUnion);
  agg.anyVariant.allThreeValueSameVariant = (agg.anyVariant.allThreeValueSameVariant || 0) + (sameVariantValue ? 1 : 0);
  agg.anyVariant.allThreeLiteralSameVariant = (agg.anyVariant.allThreeLiteralSameVariant || 0) + (sameVariantLiteral ? 1 : 0);
  const be = agg.perBank[bank] || (agg.perBank[bank] = {
    n: 0, trackingExactDigitsMatch: 0, trackingLiteralExactMatch: 0, amountValueMatch: 0, amountSignedMatch: 0,
    amountMatchingNormMatch: 0, unitMatch: 0, allThreeValueMatch: 0, allThreeLiteralMatch: 0,
  });
  be.n += 1;
  if (tStatus === 'match') be.trackingExactDigitsMatch += 1;
  if (tPresent && tLiteralExact) be.trackingLiteralExactMatch += 1;
  if (aValueStatus === 'match') be.amountValueMatch += 1;
  if (aSigned === 'match') be.amountSignedMatch += 1;
  if (aNormStatus === 'match') be.amountMatchingNormMatch += 1;
  if (uStatus === 'match') be.unitMatch += 1;
  if (allThreeUnion) be.allThreeValueMatch += 1;
  if (allThreeLiteralUnion) be.allThreeLiteralMatch += 1;
}
function addNegativeRow(agg, rowEval) {
  agg.n += 1;
  for (const v of ['psm7', 'psm13']) {
    const ev = rowEval.perVariant[v];
    for (const f of ['tracking', 'amount', 'unit']) {
      if (ev[f].textNonEmpty) agg.textNonEmpty[v][f] += 1;
      if (ev[f].candidatePresent) agg.candidatePresent[v][f] += 1;
    }
  }
}
function mergeNumericObject(target, src) {
  for (const [k, v] of Object.entries(src || {})) {
    if (typeof v === 'number') target[k] = (target[k] || 0) + v;
    else if (v && typeof v === 'object') {
      if (!target[k] || typeof target[k] !== 'object') target[k] = {};
      mergeNumericObject(target[k], v);
    }
  }
  return target;
}
function mergePositiveAgg(pilot, expand) {
  const out = createPositiveAgg();
  out.n = pilot.n + expand.n;
  for (const v of ['psm7', 'psm13']) {
    mergeNumericObject(out.byVariant[v], pilot.byVariant[v]);
    mergeNumericObject(out.byVariant[v], expand.byVariant[v]);
  }
  mergeNumericObject(out.anyVariant, pilot.anyVariant);
  mergeNumericObject(out.anyVariant, expand.anyVariant);
  out.perBank = {};
  for (const [bank, entry] of Object.entries(pilot.perBank)) out.perBank[bank] = { ...entry };
  for (const [bank, entry] of Object.entries(expand.perBank)) {
    if (!out.perBank[bank]) out.perBank[bank] = { ...entry };
    else mergeNumericObject(out.perBank[bank], entry);
  }
  return out;
}
function emptyOcrCalls() {
  const c = { magickCalls: 0, anchorTesseractCalls: 0, cropTesseractCalls: 0, tesseractCallFailures: 0,
    cropsAttempted: 0, cropsOk: 0, cropsNonEmptyText: 0, anchorsMatched: { tracking: 0, amount: 0, unit: 0 },
    cropsByFieldVariant: {} };
  for (const f of ['tracking', 'amount', 'unit']) {
    c.cropsByFieldVariant[f] = { psm7: { attempted: 0, ok: 0, textNonEmpty: 0 }, psm13: { attempted: 0, ok: 0, textNonEmpty: 0 } };
  }
  return c;
}

function collectSensitiveStrings(owner, queue, paths) {
  const set = new Set();
  const fields = ['sample', 'tracking', 'amount', 'unit', 'bank', 'form', 'version', 'printedLabelRaw',
    'valueLocation', 'sourceAmountLiteral', 'normalizedAmountCandidate'];
  for (const row of owner) {
    for (const f of fields) { const v = String(row[f] ?? '').trim(); if (v) set.add(v); }
  }
  for (const q of queue) { if (q.sample) set.add(q.sample); if (q.sha256) set.add(q.sha256); }
  for (const p of paths) { if (!p) continue; set.add(String(p)); set.add(path.resolve(String(p))); }
  return set;
}
function verifyAggregateOnly(report, sensitive) {
  const forbidden = new Set(['truth', 'prediction', 'predictions', 'rows']);
  const walk = (node, trail) => {
    if (Array.isArray(node)) { node.forEach((item, i) => walk(item, `${trail}[${i}]`)); return; }
    if (!node || typeof node !== 'object') return;
    for (const [k, child] of Object.entries(node)) {
      if (forbidden.has(k) || (k === 'samples' && Array.isArray(child))) {
        throw new Refused('REPORT_NOT_AGGREGATE_ONLY', `forbidden key ${trail ? `${trail}.` : ''}${k}`);
      }
      walk(child, `${trail ? `${trail}.` : ''}${k}`);
    }
  };
  walk(report, '');
  const serialized = JSON.stringify(report);
  for (const raw of sensitive) {
    if (raw.length < 2) continue;
    if (serialized.includes(JSON.stringify(raw))) throw new Refused('PRIVACY_GUARD_FAILED', 'report contains raw private value');
  }
  return {
    aggregateOnly: true, perSampleRows: 0, rawValuesChecked: sensitive.size,
    cropTextsStored: 0, imagesEmbedded: 0, guardPassed: true,
  };
}
function writeJsonNew(file, obj) {
  if (fs.existsSync(file)) throw new Refused('OUTPUT_EXISTS', 'refusing to overwrite existing output file');
  fs.mkdirSync(path.dirname(file), { recursive: true });
  const tmp = `${file}.tmp-${process.pid}-${crypto.randomBytes(4).toString('hex')}`;
  try {
    fs.writeFileSync(tmp, JSON.stringify(obj, null, 2) + '\n', { encoding: 'utf8', flag: 'wx' });
    fs.renameSync(tmp, file);
  } catch (e) {
    try { fs.unlinkSync(tmp); } catch { /* ignore */ }
    throw new Refused('OUTPUT_WRITE_FAILED', 'file could not be written');
  }
}

function remainingTimeout(stageStart, slipStart, overallCapMs, caps) {
  const now = Date.now();
  const overallLeft = overallCapMs - (now - stageStart);
  if (overallLeft <= 100) throw new Refused('OVERALL_TIME_CAP', 'overall time cap reached');
  const slipLeft = caps.perSlipCapMs - (now - slipStart);
  if (slipLeft <= 100) throw new Refused('PER_SLIP_CAP_EXCEEDED', 'per-slip cap reached');
  return Math.max(200, Math.min(caps.perToolTimeoutMs, slipLeft, overallLeft));
}
async function processSlip(row, imageFile, tool, guard, caps, stageStart, overallCapMs, ocrCalls) {
  const slipStart = Date.now();
  const timeout = () => remainingTimeout(stageStart, slipStart, overallCapMs, caps);
  const suffix = path.extname(imageFile).toLowerCase();
  const coder = CODER_BY_SUFFIX[suffix];
  if (!coder) throw new Refused('IMAGE_FORMAT_UNSUPPORTED', 'unsupported suffix');
  const imageData = fs.readFileSync(imageFile);
  const mag = await runToolGuarded(tool.magickExe, [...MAGICK_PREFIX, `${coder}:-[0]`, ...MAGICK_SUFFIX],
    imageData, tool.env, guard, timeout(), caps.magickOutputCapBytes);
  ocrCalls.magickCalls += 1;
  if (mag.code !== 0) throw new Refused('RASTER_DECODE_FAILED', `magick exit ${mag.code}`);
  const raster = parsePpm(mag.stdout);
  const anchorRes = await runToolGuarded(tool.tesseractExe,
    ['stdin', 'stdout', '-l', 'fas+eng', '--psm', '11', '--oem', '1', '-c', 'preserve_interword_spaces=1', 'tsv'],
    mag.stdout, tool.env, guard, timeout(), caps.anchorOutputCapBytes);
  ocrCalls.anchorTesseractCalls += 1;
  if ((anchorRes.stderr || '').includes('Failed loading language')) {
    throw new Refused('TESSERACT_LANGUAGE_UNAVAILABLE', 'fas+eng not loaded from isolated tessdata');
  }
  let rows = [];
  if (anchorRes.code !== 0) {
    ocrCalls.tesseractCallFailures += 1;
  } else {
    rows = visualRows(parseTsvWords(anchorRes.stdout.toString('utf8'), raster.w, raster.h));
  }
  const fieldDefs = [
    { name: 'tracking', forms: trackingAnchorForms(row) },
    { name: 'amount', forms: AMOUNT_FORMS },
    { name: 'unit', forms: UNIT_FORMS.concat(AMOUNT_FORMS) },
  ];
  const fields = { tracking: {}, amount: {}, unit: {} };
  const anchorFound = { tracking: false, amount: false, unit: false };
  for (const fd of fieldDefs) {
    const anchorRow = findAnchorRow(rows, fd.forms);
    if (anchorRow) anchorFound[fd.name] = true;
    fields[fd.name] = {};
    for (const variant of [{ key: 'psm7', psm: 7, kind: 'A' }, { key: 'psm13', psm: 13, kind: 'B' }]) {
      const entry = { textNonEmpty: false, candidate: null };
      fields[fd.name][variant.key] = entry;
      if (!anchorRow) continue;
      const band = cropBand(anchorRow, variant.kind, raster.h);
      const crop = cropPpm(raster, band.y0, band.y1);
      const slot = ocrCalls.cropsByFieldVariant[fd.name][variant.key];
      ocrCalls.cropsAttempted += 1; slot.attempted += 1;
      const res = await runToolGuarded(tool.tesseractExe,
        ['stdin', 'stdout', '-l', 'fas+eng', '--psm', String(variant.psm), '--oem', '1', '-c', 'preserve_interword_spaces=1'],
        crop, tool.env, guard, timeout(), caps.cropOutputCapBytes);
      ocrCalls.cropTesseractCalls += 1;
      if ((res.stderr || '').includes('Failed loading language')) {
        throw new Refused('TESSERACT_LANGUAGE_UNAVAILABLE', 'fas+eng not loaded from isolated tessdata');
      }
      if (res.code !== 0) { ocrCalls.tesseractCallFailures += 1; continue; }
      slot.ok += 1; ocrCalls.cropsOk += 1;
      const text = res.stdout.toString('utf8');
      if (text.trim()) { entry.textNonEmpty = true; slot.textNonEmpty += 1; ocrCalls.cropsNonEmptyText += 1; }
      entry.candidate = extractFieldCandidate(fd.name, text);
    }
  }
  for (const f of ['tracking', 'amount', 'unit']) if (anchorFound[f]) ocrCalls.anchorsMatched[f] += 1;
  const isPositive = row.ownerClassification === POSITIVE_CLASS;
  const perVariant = {};
  if (isPositive) {
    const ref = referenceFor(row);
    for (const v of ['psm7', 'psm13']) {
      perVariant[v] = evalPositiveVariant({ tracking: fields.tracking[v], amount: fields.amount[v], unit: fields.unit[v] }, ref);
    }
  } else {
    for (const v of ['psm7', 'psm13']) {
      perVariant[v] = evalNegativeVariant({ tracking: fields.tracking[v], amount: fields.amount[v], unit: fields.unit[v] });
    }
  }
  const elapsedMs = Date.now() - slipStart;
  if (elapsedMs > caps.perSlipCapMs) throw new Refused('PER_SLIP_CAP_EXCEEDED', 'per-slip cap exceeded');
  return {
    evaluation: { positive: isPositive, number: row.number, bankCode: bankCode(row.bank), anchorFound, perVariant },
    elapsedMs,
  };
}

async function runRows(rowsToRun, ctx) {
  const { images, tool, guard, caps, overallCapMs } = ctx;
  const positiveAgg = createPositiveAgg();
  const negativeAgg = createNegativeAgg();
  const ocrCalls = emptyOcrCalls();
  const latencies = [];
  let consecutiveTimeouts = 0; let timedOutRows = 0; let completedRows = 0; let stop = null;
  const stageStart = Date.now();
  for (const row of rowsToRun) {
    if (Date.now() - stageStart >= overallCapMs) { stop = { status: 'STOPPED_OVERALL_TIME_CAP' }; break; }
    const image = images[row.sample];
    if (!image) throw new Refused('IMAGE_RESOLUTION_MISSING', 'image missing for row');
    try {
      const { evaluation, elapsedMs } = await processSlip(row, image.file, tool, guard, caps, stageStart, overallCapMs, ocrCalls);
      latencies.push(elapsedMs);
      completedRows += 1;
      consecutiveTimeouts = 0;
      if (evaluation.positive) addPositiveRow(positiveAgg, evaluation, evaluation.bankCode);
      else addNegativeRow(negativeAgg, evaluation);
    } catch (e) {
      if (e instanceof Refused && (e.code === 'TOOL_TIMEOUT' || e.code === 'PER_SLIP_CAP_EXCEEDED')) {
        timedOutRows += 1;
        consecutiveTimeouts += 1;
        if (consecutiveTimeouts >= caps.maxConsecutiveTimeouts) { stop = { status: 'STOPPED_REPEATED_TIMEOUT' }; break; }
        continue;
      }
      if (e instanceof Refused && e.code === 'OVERALL_TIME_CAP') { stop = { status: 'STOPPED_OVERALL_TIME_CAP' }; break; }
      throw e;
    }
  }
  return {
    positiveAgg, negativeAgg, ocrCalls, latencies, timedOutRows, completedRows,
    attemptedRows: completedRows + timedOutRows, stop, stageElapsedMs: Date.now() - stageStart,
  };
}

function percentile(sorted, p) {
  if (!sorted.length) return null;
  const idx = Math.min(sorted.length - 1, Math.max(0, Math.round((p / 100) * (sorted.length - 1))));
  return round1(sorted[idx]);
}
function timingStats(latencies) {
  const s = latencies.slice().sort((a, b) => a - b);
  return {
    n: s.length, p50: percentile(s, 50), p95: percentile(s, 95),
    min: s.length ? round1(s[0]) : null, max: s.length ? round1(s[s.length - 1]) : null,
    total: round1(latencies.reduce((a, b) => a + b, 0)),
    method: 'nearest-rank index round(p/100*(n-1)) on sorted per-slip wall ms',
  };
}
const CREDIBLE_CRITERION = 'pilot positive rows: anyVariant.tracking.exactDigitsMatch >= 1 OR anyVariant.amount.matchingNormMatch >= 1 (prior OCR-16B lane-B full-image baseline: tracking 0/34, amount matching-norm 0/34)';
function credibleImprovement(positiveAgg) {
  const any = positiveAgg.anyVariant;
  const trackingExact = any.tracking.exactDigitsMatch;
  const amountNorm = any.amount.matchingNormMatch;
  return {
    criterion: CREDIBLE_CRITERION, pilotPositiveN: positiveAgg.n,
    trackingExactMatchAny: trackingExact, amountMatchingNormMatchAny: amountNorm,
    credible: trackingExact >= 1 || amountNorm >= 1,
  };
}
const PRIOR_OCR16B_LANE_B_BASELINE = {
  source: 'prior OCR-16B lane-B full-image Tesseract fas+eng report-all.json (35 provisional tune rows; NOT independent truth)',
  positiveN: 34,
  support: { trackingSubstring: 0, trackingRunExact: 0, amountSubstring: 1, amountRunValue: 1, amountSignedRunValue: 0, unitToken: 12, allSubstringAndUnit: 0 },
  evaluate: { trackingMatch: 0, amountValueMatch: 0, amountMatchingNormMatch: 0, unitMatch: 12, allThreeMatch: 0 },
  note: 'descriptive reference only; different pipeline (full-page PSM 6/11) and not a baseline rerun in this card',
};
function inputMeta(owner, queue, ownerFile, queueFile, images) {
  return {
    ownerReviewedRows: owner.length, queueRows: queue.length,
    ownerReviewedSha256: sha256File(ownerFile), queueSha256: sha256File(queueFile),
    ownerStatusShape: {
      acceptedAsProposed: owner.filter((r) => r.ownerReviewStatus === STATUS_ACCEPTED).length,
      correctedNormalization: owner.filter((r) => r.ownerReviewStatus === STATUS_CORRECTED).length,
      confirmedNonReceipt: owner.filter((r) => r.ownerReviewStatus === STATUS_NON_RECEIPT).length,
    },
    ownerClassificationShape: {
      positiveBenchmark: owner.filter((r) => r.ownerClassification === POSITIVE_CLASS).length,
      nonReceiptExcluded: owner.filter((r) => r.ownerClassification === NEGATIVE_CLASS).length,
    },
    humanIndependentLabelAllFalse: owner.every((r) => r.humanIndependentLabel === 'false'),
    queueTruthAllNull: queue.every((r) => r.truth === null || r.truth === undefined),
    referenceShape: referenceShape(owner),
    imageResolved: Object.keys(images).length, imageShaMatched: Object.keys(images).length, imageShaMismatched: 0,
  };
}

function baseReport(args) {
  const { mode, owner, queue, ownerFile, queueFile, images, tool, lease, overallCapMs } = args;
  return {
    schema: SCHEMA, protocol: PROTOCOL, task: 'OCR-16C', mode, scope: 'PROVISIONAL_TUNE_ONLY',
    flags: {
      PROVISIONAL_TUNE_ONLY: true, NO_INDEPENDENT_TRUTH: true, NOT_FINAL_ACCEPTANCE: true, NOT_MODEL_SELECTION: true,
      independentGroundTruth: false, finalAcceptance: false, modelSelection: false, thresholdPolicy: 'none',
      autoApproval: false, falseAcceptPolicy: 'none', isReceiptDerived: false,
      officialHarnessExecutedOnPrivateData: false,
    },
    generatedAtUtc: utcNow(),
    inputs: inputMeta(owner, queue, ownerFile, queueFile, images),
    pipeline: {
      candidate: 'isolated-tesseract-fas+eng-label-anchor-crop', singleThreaded: true, sequential: true,
      env: ['LC_ALL=C', 'OMP_THREAD_LIMIT=1', 'OMP_NUM_THREADS=1', 'TESSDATA_PREFIX=<isolated tessdata>'],
      raster: 'magick (thread 1, 128MiB, 2400x2400 max) -> P6 PPM kept in memory',
      anchorPass: 'tesseract -l fas+eng --psm 11 --oem 1 tsv (anchor/label row detection only)',
      cropPasses: 'at most 2 crops per field per slip: cropA anchor-row band PSM 7; cropB anchor+adjacent band PSM 13; fixed PSM; text output; sequential single in-flight',
      cropsPerFieldCap: CAPS.cropsPerFieldCap, fieldCount: 3, psmFixed: [7, 13],
      caps: {
        perToolTimeoutMs: CAPS.perToolTimeoutMs, perSlipCapMs: CAPS.perSlipCapMs, overallCapMs,
        maxConsecutiveTimeouts: CAPS.maxConsecutiveTimeouts, cropOutputCapBytes: CAPS.cropOutputCapBytes,
        anchorOutputCapBytes: CAPS.anchorOutputCapBytes, rasterMaxDim: CAPS.rasterMaxDim,
        projectedWritesBoundBytes: CAPS.projectedWritesBoundBytes, maxRows: MAX_ROWS,
      },
      toolchain: tool.report,
      extractionExperimental: 'experimental tune-only in-memory rules (tracking=longest digit run; amount=largest numeric run; unit=first rial/toman token); NOT product policy; no confidence threshold/auto-approval/false-accept; is_receipt not derived',
      metricDefinitions: {
        trackingExact: 'digitsOnly(candidate) === digitsOnly(reference tracking); exact digit string',
        trackingLiteralExact: 'normalized candidate alphanumeric token containing digits === reference tracking literal without whitespace',
        amountValue: 'digitsOnly(candidate amount) === digitsOnly(reference amount)',
        amountSigned: 'value digits equal AND candidate sign === original reference amount sign (#14 original negative preserved)',
        amountMatchingNorm: 'candidate digits+sign equal owner normalizedAmountCandidate (matching comparison only; row 14 normalized positive; row 32 stays signed; no blanket abs)',
        unit: 'canonicalUnit(candidate) === canonicalUnit(reference); missing cannot match',
        allThreeValue: 'tracking exact + amount value + unit',
        allThreeLiteral: 'tracking literal exact + amount signed + unit',
      },
    },
    lease,
    baselineComparison: PRIOR_OCR16B_LANE_B_BASELINE,
    resources: { ceilingPct: CEILING_PCT, projectedWritesBoundBytes: CAPS.projectedWritesBoundBytes, stages: {} },
    limitations: [
      'PROVISIONAL_TUNE_ONLY: reference is 35-row machine-assisted owner review r1, NOT independent blind ground truth;',
      'NOT_FINAL_ACCEPTANCE / NOT_MODEL_SELECTION; no held-out locked split; no 3,000-unique-payment acceptance;',
      'no confidence threshold, auto-approval or false-accept policy; is_receipt not derived;',
      'single-threaded local CPU sequential run; aggregate-only; no receipt values/raw text/images/ids/private paths stored;',
      'no external/paid/network/LLM provider; official OCR-16A locked harness not executed on private data.',
    ],
  };
}

function resolveOut(args) {
  const outDir = assertOutputPathAllowed(args['out-dir'], 'out-dir', args.repo);
  const stateFile = args['pilot-state'] ? path.resolve(args['pilot-state']) : path.join(outDir, 'state-pilot.json');
  return { outDir, stateFile };
}
function selectPilotRows(owner) {
  const wanted = new Set([...PILOT_POSITIVES, NEGATIVE_ROW]);
  const rows = owner.filter((r) => wanted.has(r.number));
  const positives = rows.filter((r) => r.ownerClassification === POSITIVE_CLASS).map((r) => r.number);
  const negatives = rows.filter((r) => r.ownerClassification === NEGATIVE_CLASS).map((r) => r.number);
  if (rows.length !== 6 || positives.join(',') !== PILOT_POSITIVES.join(',') || negatives.join(',') !== NEGATIVE_ROW) {
    throw new Refused('PILOT_ROW_SET_MISMATCH', 'provisional pilot rows differ from expected 5 positive + 1 negative');
  }
  return { rows, positiveNumbers: positives, negativeNumbers: negatives };
}
async function runPilot(ctx) {
  const { args, owner, queue, ownerFile, queueFile, sampleRoot, images, tool, lease } = ctx;
  const { outDir, stateFile } = resolveOut(args);
  const reportFile = path.join(outDir, 'report-pilot.json');
  if (fs.existsSync(reportFile)) throw new Refused('OUTPUT_EXISTS', 'report-pilot.json already exists');
  if (fs.existsSync(stateFile)) throw new Refused('OUTPUT_EXISTS', 'pilot state already exists');
  const pilot = selectPilotRows(owner);
  const overallCapMs = CAPS.pilotOverallCapMs;
  const guard = new ResourceGuard();
  const baseline = await guard.startFreshBaseline();
  let result; let measured;
  try {
    result = await runRows(pilot.rows, { images, tool, guard, caps: CAPS, overallCapMs });
  } finally {
    measured = guard.stop();
  }
  const report = baseReport({ mode: 'pilot', owner, queue, ownerFile, queueFile, images, tool, lease, overallCapMs });
  report.resources.stages.pilot = { baseline, measured };
  report.stage = {
    name: 'pilot', rowsRequested: pilot.rows.length, rowsCompleted: result.completedRows,
    rowsTimedOut: result.timedOutRows, rowsAttempted: result.attemptedRows,
    pilotPositiveNumbers: pilot.positiveNumbers, negativeNumbers: pilot.negativeNumbers, stop: result.stop,
  };
  report.ocrCalls = result.ocrCalls;
  report.timingMs = {
    combined: timingStats(result.latencies), stages: { pilot: timingStats(result.latencies) },
    caps: { perToolTimeoutMs: CAPS.perToolTimeoutMs, perSlipCapMs: CAPS.perSlipCapMs, overallCapMs },
  };
  if (result.stop) {
    report.status = result.stop.status;
    report.partialResultsNotReported = true;
    report.metrics = null;
    report.expansion = null;
  } else {
    const credible = credibleImprovement(result.positiveAgg);
    const complete = result.completedRows === pilot.rows.length && result.timedOutRows === 0;
    report.metrics = { positiveReferenceRows: result.positiveAgg, negativeReferenceRows: result.negativeAgg };
    report.expansion = { ...credible, expanded: false, pilotComplete: complete, expandEligible: complete && credible.credible };
    report.status = result.timedOutRows > 0 ? 'PILOT_COMPLETED_WITH_TIMEOUTS'
      : (credible.credible ? 'PILOT_COMPLETE_CREDIBLE_IMPROVEMENT_EXPAND_ELIGIBLE' : 'PILOT_COMPLETE_NO_CREDIBLE_IMPROVEMENT_STOPPED');
  }
  const sensitive = collectSensitiveStrings(owner, queue, [ownerFile, queueFile, sampleRoot]);
  report.privacy = verifyAggregateOnly(report, sensitive);
  writeJsonNew(reportFile, report);
  let stateWritten = false;
  if (!result.stop) {
    const state = {
      schema: 'goldsettle-ocr16c-pilot-state-v1',
      ownerReviewedSha256: report.inputs.ownerReviewedSha256,
      queueSha256: report.inputs.queueSha256,
      pilotRowNumbers: pilot.rows.map((r) => r.number),
      negativeRowNumbers: pilot.negativeNumbers,
      status: report.status,
      credibleImprovement: report.expansion,
      latenciesMs: result.latencies,
      report,
    };
    verifyAggregateOnly(state, sensitive);
    writeJsonNew(stateFile, state);
    stateWritten = true;
  }
  return { report, reportFile, stateWritten };
}

async function runExpand(ctx) {
  const { args, owner, queue, ownerFile, queueFile, sampleRoot, images, tool, lease } = ctx;
  const { outDir, stateFile } = resolveOut(args);
  if (!fs.existsSync(stateFile)) throw new Refused('PILOT_STATE_MISSING', 'pilot state file missing');
  let state;
  try { state = JSON.parse(fs.readFileSync(stateFile, 'utf8')); } catch { throw new Refused('PILOT_STATE_INVALID', 'pilot state not JSON'); }
  const ownerSha = sha256File(ownerFile); const queueSha = sha256File(queueFile);
  if (state.ownerReviewedSha256 !== ownerSha || state.queueSha256 !== queueSha) {
    throw new Refused('PILOT_STATE_INPUT_MISMATCH', 'pilot state input hashes differ from current inputs');
  }
  const wanted = new Set([...PILOT_POSITIVES, NEGATIVE_ROW]);
  const expectedPilot = owner.filter((r) => wanted.has(r.number)).map((r) => r.number);
  if (JSON.stringify(state.pilotRowNumbers) !== JSON.stringify(expectedPilot)
    || JSON.stringify(state.negativeRowNumbers) !== JSON.stringify([NEGATIVE_ROW])) {
    throw new Refused('PILOT_STATE_INVALID', 'pilot row set mismatch');
  }
  if (state.status !== 'PILOT_COMPLETE_CREDIBLE_IMPROVEMENT_EXPAND_ELIGIBLE'
    || !state.credibleImprovement || state.credibleImprovement.credible !== true) {
    throw new Refused('EXPANSION_REFUSED_NO_CREDIBLE_IMPROVEMENT', 'pilot did not meet credible-improvement criterion');
  }
  const reportAllFile = path.join(outDir, 'report-all.json');
  const stoppedFile = path.join(outDir, 'report-expand-stopped.json');
  if (fs.existsSync(reportAllFile) || fs.existsSync(stoppedFile)) throw new Refused('OUTPUT_EXISTS', 'expand output already exists');
  const pilotSet = new Set(state.pilotRowNumbers);
  const remaining = owner.filter((r) => !pilotSet.has(r.number));
  if (remaining.length !== 29 || remaining.some((r) => r.ownerClassification !== POSITIVE_CLASS)) {
    throw new Refused('EXPANSION_ROW_SET_MISMATCH', 'remaining row set is not 29 positive rows');
  }
  const overallCapMs = CAPS.expandOverallCapMs;
  const guard = new ResourceGuard();
  const baseline = await guard.startFreshBaseline();
  let result; let measured;
  try {
    result = await runRows(remaining, { images, tool, guard, caps: CAPS, overallCapMs });
  } finally {
    measured = guard.stop();
  }
  const sensitive = collectSensitiveStrings(owner, queue, [ownerFile, queueFile, sampleRoot]);
  const pilotLatencies = Array.isArray(state.latenciesMs) ? state.latenciesMs : [];
  const capsInfo = {
    perToolTimeoutMs: CAPS.perToolTimeoutMs, perSlipCapMs: CAPS.perSlipCapMs,
    pilotOverallCapMs: CAPS.pilotOverallCapMs, expandOverallCapMs: overallCapMs,
  };
  if (result.stop) {
    const report = baseReport({ mode: 'expand', owner, queue, ownerFile, queueFile, images, tool, lease, overallCapMs });
    report.resources.stages.pilot = { baseline: state.report.resources.stages.pilot.baseline, measured: state.report.resources.stages.pilot.measured };
    report.resources.stages.expand = { baseline, measured };
    report.stage = {
      name: 'expand', rowsRequested: remaining.length, rowsCompleted: result.completedRows,
      rowsTimedOut: result.timedOutRows, rowsAttempted: result.attemptedRows, stop: result.stop,
    };
    report.ocrCalls = mergeNumericObject(emptyOcrCalls(), state.report.ocrCalls);
    mergeNumericObject(report.ocrCalls, result.ocrCalls);
    report.timingMs = {
      combined: timingStats(pilotLatencies.concat(result.latencies)),
      stages: { pilot: timingStats(pilotLatencies), expand: timingStats(result.latencies) }, caps: capsInfo,
    };
    report.status = result.stop.status;
    report.partialResultsNotReported = true;
    report.metrics = null;
    report.expansion = { ...state.credibleImprovement, expanded: false, stoppedBeforeCompletion: true };
    report.privacy = verifyAggregateOnly(report, sensitive);
    writeJsonNew(stoppedFile, report);
    return { report, reportFile: stoppedFile, stateWritten: false };
  }
  const pilotReport = state.report;
  const combinedAgg = mergePositiveAgg(pilotReport.metrics.positiveReferenceRows, result.positiveAgg);
  if (result.negativeAgg.n !== 0) throw new Refused('EXPANSION_ROW_SET_MISMATCH', 'unexpected negative rows in expand stage');
  const report = baseReport({ mode: 'expand', owner, queue, ownerFile, queueFile, images, tool, lease, overallCapMs });
  report.resources.stages.pilot = { baseline: pilotReport.resources.stages.pilot.baseline, measured: pilotReport.resources.stages.pilot.measured };
  report.resources.stages.expand = { baseline, measured };
  const totalRows = state.pilotRowNumbers.length + result.completedRows;
  report.stage = {
    name: 'expand', pilotRows: state.pilotRowNumbers.length, expandRowsRequested: remaining.length,
    expandRowsCompleted: result.completedRows, expandRowsTimedOut: result.timedOutRows, totalRows, stop: null,
  };
  report.ocrCalls = mergeNumericObject(emptyOcrCalls(), pilotReport.ocrCalls);
  mergeNumericObject(report.ocrCalls, result.ocrCalls);
  report.timingMs = {
    combined: timingStats(pilotLatencies.concat(result.latencies)),
    stages: { pilot: timingStats(pilotLatencies), expand: timingStats(result.latencies) }, caps: capsInfo,
  };
  report.metrics = { positiveReferenceRows: combinedAgg, negativeReferenceRows: pilotReport.metrics.negativeReferenceRows };
  report.expansion = {
    ...state.credibleImprovement, expanded: true, pilotRows: state.pilotRowNumbers.length,
    expandedRows: result.completedRows, totalRows, freshHostProbePassed: true,
  };
  report.status = result.timedOutRows > 0 ? 'ALL_MEASURED_PILOT_PLUS_EXPANSION_WITH_TIMEOUTS' : 'ALL_MEASURED_PILOT_PLUS_EXPANSION';
  report.privacy = verifyAggregateOnly(report, sensitive);
  writeJsonNew(reportAllFile, report);
  return { report, reportFile: reportAllFile, stateWritten: false };
}

async function runAll(ctx) {
  const { args, owner, queue, ownerFile, queueFile, sampleRoot, images, tool, lease } = ctx;
  const { outDir } = resolveOut(args);
  const reportFile = path.join(outDir, 'report-all.json');
  if (fs.existsSync(reportFile)) throw new Refused('OUTPUT_EXISTS', 'report-all.json already exists');
  const overallCapMs = CAPS.allOverallCapMs;
  const guard = new ResourceGuard();
  const baseline = await guard.startFreshBaseline();
  let result; let measured;
  try {
    result = await runRows(owner, { images, tool, guard, caps: CAPS, overallCapMs });
  } finally {
    measured = guard.stop();
  }
  const report = baseReport({ mode: 'all', owner, queue, ownerFile, queueFile, images, tool, lease, overallCapMs });
  report.resources.stages.all = { baseline, measured };
  report.stage = {
    name: 'all', rowsRequested: owner.length, rowsCompleted: result.completedRows,
    rowsTimedOut: result.timedOutRows, rowsAttempted: result.attemptedRows, stop: result.stop,
  };
  report.ocrCalls = result.ocrCalls;
  report.timingMs = {
    combined: timingStats(result.latencies), stages: { all: timingStats(result.latencies) },
    caps: { perToolTimeoutMs: CAPS.perToolTimeoutMs, perSlipCapMs: CAPS.perSlipCapMs, overallCapMs },
  };
  if (result.stop) {
    report.status = result.stop.status;
    report.partialResultsNotReported = true;
    report.metrics = null;
    report.expansion = null;
  } else {
    report.metrics = { positiveReferenceRows: result.positiveAgg, negativeReferenceRows: result.negativeAgg };
    report.expansion = null;
    report.status = result.timedOutRows > 0 ? 'ALL_COMPLETED_WITH_TIMEOUTS' : 'ALL_MEASURED_SINGLE_PASS';
  }
  const sensitive = collectSensitiveStrings(owner, queue, [ownerFile, queueFile, sampleRoot]);
  report.privacy = verifyAggregateOnly(report, sensitive);
  writeJsonNew(reportFile, report);
  return { report, reportFile, stateWritten: false };
}

async function main(argv) {
  const args = parseArgs(argv);
  const ownerFile = path.resolve(args['owner-reviewed']);
  const queueFile = path.resolve(args.queue);
  const sampleRoot = path.resolve(args['sample-root']);
  const toolsDir = path.resolve(args['tools-dir'] || path.join(process.env.LOCALAPPDATA || '', 'GoldSettle', 'ocr-toolchain'));
  const owner = readOwnerCsv(ownerFile);
  const queue = readQueue(queueFile);
  if (owner.map((r) => r.sample).join(',') !== queue.map((r) => r.sample).join(',')) {
    throw new Refused('QUEUE_ID_ORDER_MISMATCH', 'owner/queue sample id order mismatch');
  }
  const images = resolveImages(queue, sampleRoot);
  const tool = verifyToolchain(toolsDir);
  const lease = checkLease();
  const ctx = { args, owner, queue, ownerFile, queueFile, sampleRoot, images, tool, lease };
  let out;
  if (args.mode === 'pilot') out = await runPilot(ctx);
  else if (args.mode === 'expand') out = await runExpand(ctx);
  else out = await runAll(ctx);
  const report = out.report;
  const summary = {
    ok: true, task: 'OCR-16C', mode: report.mode, status: report.status,
    flags: report.flags, stage: report.stage, expansion: report.expansion,
    metrics: report.metrics ? {
      positive: report.metrics.positiveReferenceRows, negative: report.metrics.negativeReferenceRows,
    } : null,
    ocrCalls: report.ocrCalls, timingMs: report.timingMs, resources: report.resources, privacy: report.privacy,
    out: displayPath(out.reportFile), sha256: sha256File(out.reportFile),
  };
  console.log(JSON.stringify(summary, null, 2));
  return 0;
}
main(process.argv.slice(2)).then((code) => process.exit(code)).catch((error) => {
  const isRefused = error instanceof Refused;
  const isCli = error instanceof CliError;
  const code = isRefused ? error.code : (isCli ? error.code : 'UNEXPECTED_ERROR');
  const detail = isRefused ? error.detail : (isCli ? error.message : (error && error.message ? error.message : 'internal error'));
  console.log(JSON.stringify({ ok: false, refused: code, detail }));
  process.exit(2);
});
