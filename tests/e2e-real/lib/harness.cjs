'use strict';
// E01 — real browser→API→PostgreSQL harness (L3-real).
//
// Starts a real compiled GoldSettle panel (dotnet publish + web/dist copied into
// wwwroot) on a loopback port, backed by a disposable PostgreSQL database prepared
// by tests/GoldSettle.Tests/RealE2EFixture.cs. Chromium drives the real panel and
// every /api/** call reaches the real API host — page.route interception of /api/**
// is forbidden and asserted to be zero at runtime and statically.
//
// Environment:
//   GOLDSETTLE_TEST_PG          disposable PostgreSQL server with CREATE DATABASE access (required)
//   NODE_PATH                   folder containing playwright (required by require('playwright'))
//   CHROMIUM_PATH               Chromium/Chrome executable (optional; Playwright default otherwise)
//   GOLDSETTLE_REAL_E2E_FIXTURE optional: reuse an already generated fixture directory
//   GOLDSETTLE_REAL_E2E_PANEL_DIR optional: reuse an already published panel directory
//   GOLDSETTLE_E2E_REAL_REPORT_DIR optional: where the JSON report is written (default OS temp)
// Fixtures, databases and reports stay in the temp directory and are never committed.
const { spawn, spawnSync } = require('node:child_process');
const fs = require('node:fs');
const net = require('node:net');
const os = require('node:os');
const path = require('node:path');
const seed = require('./seed.cjs');

const REPO_ROOT = seed.REPO_ROOT;
const DIST_ROOT = path.join(REPO_ROOT, 'web', 'dist');
const SERVER_PROJECT = path.join(REPO_ROOT, 'server', 'GoldSettle.csproj');

// U03 — starts the test-only real policy host (tests/GoldSettle.Tests/RealE2EPolicyHost.cs).
// It serves the real application host (the same Program, middleware, real independent
// Telegram approval provider, real RuntimeStore and the fixture's disposable PostgreSQL
// database) on the fixture loopback port and fakes only the outbound Telegram transport,
// so the manager policy confirmation approval can complete without external network.
// Every browser /api/** call still reaches the real API host; no page.route is used.
async function startPolicyHost(env, timeoutMs = 180000) {
  const readyPath = path.join(env.root, 'host-ready.json');
  try { fs.rmSync(readyPath, { force: true }); } catch { /* fresh start */ }
  const args = ['test', seed.TEST_PROJECT, '--nologo'];
  // V03: the round runner prebuilds the test project once and sets this flag so
  // concurrent lanes never contend on MSBuild output locks. Standalone runs keep
  // the exact previous build-on-demand behaviour.
  if (process.env.GOLDSETTLE_REAL_E2E_NO_BUILD === '1') args.push('--no-build');
  args.push('--filter', 'FullyQualifiedName~RealE2EPolicyHost');
  const child = spawn('dotnet', args, {
    cwd: REPO_ROOT,
    env: { ...process.env, GOLDSETTLE_REAL_E2E_HOST: '1', GOLDSETTLE_REAL_E2E_FIXTURE: env.root },
    stdio: ['ignore', 'pipe', 'pipe'],
    windowsHide: true
  });
  const output = { stdout: '', stderr: '' };
  child.stdout.setEncoding('utf8');
  child.stderr.setEncoding('utf8');
  child.stdout.on('data', chunk => { output.stdout += chunk; });
  child.stderr.on('data', chunk => { output.stderr += chunk; });
  let exit = null;
  const exited = new Promise(resolve => {
    child.once('exit', (code, signal) => { exit = { code, signal }; resolve(exit); });
  });
  const stop = async () => {
    if (!exit) {
      try { await fetch(env.baseUrl + '/__test/stop', { method: 'POST', signal: AbortSignal.timeout(5000) }); }
      catch { /* host not listening or already stopping */ }
      const stopped = await Promise.race([exited, delay(30000).then(() => null)]);
      if (!stopped && !exit) {
        child.kill();
        await Promise.race([exited, delay(5000)]);
        if (!exit) { try { child.kill('SIGKILL'); } catch { /* already gone */ } }
      }
    }
    try { fs.rmSync(readyPath, { force: true }); } catch { /* best effort */ }
  };
  const deadline = Date.now() + timeoutMs;
  let ready = null;
  while (Date.now() < deadline && !exit) {
    if (fs.existsSync(readyPath)) {
      try { ready = JSON.parse(fs.readFileSync(readyPath, 'utf8')); break; }
      catch { /* still being written */ }
    }
    await delay(200);
  }
  if (!ready) {
    await stop();
    throw new Error(`real policy host did not become ready (exit=${JSON.stringify(exit)}).\n${output.stdout}\n${output.stderr}`);
  }
  return {
    baseUrl: ready.baseUrl, port: ready.port, ready: true, child, output, exited, stop,
    get exit() { return exit; }
  };
}

const delay = ms => new Promise(resolve => setTimeout(resolve, ms));

function assertLoopback(baseUrl) {
  const url = new URL(baseUrl);
  if (!['127.0.0.1', 'localhost'].includes(url.hostname)) {
    throw new Error(`refusing non-loopback base URL: ${baseUrl}`);
  }
  return url;
}

function ensureDist() {
  if (!fs.existsSync(path.join(DIST_ROOT, 'index.html'))) {
    throw new Error(`web/dist/index.html not found at ${DIST_ROOT}; run "npm ci && npm run build" inside web/ first.`);
  }
}

// V09 (T04) — fail fast on a misconfigured L3-real environment before any
// publish/build/template/fixture work. Collects every missing item into one
// explicit error message and never includes the GOLDSETTLE_TEST_PG value (or
// any other secret) in it. Returns { ok: true } when the environment is usable.
function preflight() {
  const problems = [];
  const testPg = process.env.GOLDSETTLE_TEST_PG;
  if (!testPg || !testPg.trim()) {
    problems.push('GOLDSETTLE_TEST_PG is not set (required: disposable PostgreSQL server with CREATE DATABASE access, never goldsettle_stage_local)');
  } else {
    const database = (testPg.match(/(?:^|;)\s*Database\s*=\s*([^;]*)/i) || [])[1];
    if (database && database.trim().toLowerCase() === 'goldsettle_stage_local') {
      problems.push('GOLDSETTLE_TEST_PG must not point at goldsettle_stage_local (the application database)');
    }
  }
  try {
    require.resolve('playwright');
  } catch {
    problems.push('playwright is not resolvable (set NODE_PATH to a folder containing playwright or install it)');
  }
  const chromiumPath = process.env.CHROMIUM_PATH;
  if (chromiumPath) {
    let chromiumOk = false;
    try {
      chromiumOk = fs.statSync(chromiumPath).isFile();
    } catch {
      chromiumOk = false;
    }
    if (!chromiumOk) {
      problems.push(`CHROMIUM_PATH does not exist as a file: ${chromiumPath}`);
    }
  }
  const distIndex = path.join(DIST_ROOT, 'index.html');
  let distOk = false;
  try {
    distOk = fs.statSync(distIndex).isFile();
  } catch {
    distOk = false;
  }
  if (!distOk) {
    problems.push(`web/dist/index.html is missing at ${DIST_ROOT} (run "npm ci && npm run build" inside web/ first)`);
  }
  const dotnet = spawnSync('dotnet', ['--version'], {
    cwd: REPO_ROOT,
    encoding: 'utf8',
    env: process.env,
    windowsHide: true,
    maxBuffer: 1024 * 1024,
    timeout: 60000
  });
  if (dotnet.error || dotnet.status !== 0) {
    const detail = dotnet.error
      ? dotnet.error.message
      : dotnet.status === null
        ? `terminated by signal ${dotnet.signal || 'unknown'}`
        : `exit ${dotnet.status}`;
    problems.push(`dotnet --version failed (${detail})`);
  }
  if (problems.length) {
    throw new Error(`E2E environment preflight failed:\n${problems.map(problem => ` - ${problem}`).join('\n')}`);
  }
  return { ok: true };
}

function pickPort() {
  return new Promise((resolve, reject) => {
    const server = net.createServer();
    server.once('error', reject);
    server.listen(0, '127.0.0.1', () => {
      const { port } = server.address();
      server.close(() => resolve(port));
    });
  });
}

function runDotnet(args) {
  const result = spawnSync('dotnet', args, {
    cwd: REPO_ROOT,
    encoding: 'utf8',
    env: process.env,
    maxBuffer: 32 * 1024 * 1024
  });
  if (result.error) throw new Error(`dotnet ${args[0]} could not start: ${result.error.message}`);
  if (result.status !== 0) {
    throw new Error(`dotnet ${args.join(' ')} failed (exit ${result.status}).\n${result.stdout || ''}\n${result.stderr || ''}`);
  }
}

function publishPanel(panelDir) {
  ensureDist();
  fs.mkdirSync(panelDir, { recursive: true });
  runDotnet(['publish', SERVER_PROJECT, '--nologo', '-c', 'Release', '-o', panelDir]);
  const wwwroot = path.join(panelDir, 'wwwroot');
  fs.rmSync(wwwroot, { recursive: true, force: true });
  fs.mkdirSync(wwwroot, { recursive: true });
  fs.cpSync(DIST_ROOT, wwwroot, { recursive: true });
}

function serverCommand(panelDir) {
  if (process.platform === 'win32') {
    const exe = path.join(panelDir, 'GoldSettle.exe');
    if (fs.existsSync(exe)) return { command: exe, args: [] };
  }
  return { command: 'dotnet', args: [path.join(panelDir, 'GoldSettle.dll')] };
}

function panelBinaryExists(panelDir) {
  if (process.platform === 'win32' && fs.existsSync(path.join(panelDir, 'GoldSettle.exe'))) return true;
  return fs.existsSync(path.join(panelDir, 'GoldSettle.dll'));
}

// Starts the real compiled panel on loopback and waits for /health/live (204).
// Returns ready=false with exit info if the host fails to start (for example an
// unreachable/missing database), which proves the panel is truly database-backed.
async function startServer({ panelDir, configPath, port, timeoutMs = 90000 }) {
  const { command, args } = serverCommand(panelDir);
  const child = spawn(command, args, {
    cwd: panelDir,
    env: { ...process.env, GOLDSETTLE_CONFIG: configPath },
    stdio: ['ignore', 'pipe', 'pipe'],
    windowsHide: true
  });
  const output = { stdout: '', stderr: '' };
  child.stdout.setEncoding('utf8');
  child.stderr.setEncoding('utf8');
  child.stdout.on('data', chunk => { output.stdout += chunk; });
  child.stderr.on('data', chunk => { output.stderr += chunk; });
  let exit = null;
  const exited = new Promise(resolve => {
    child.once('exit', (code, signal) => {
      exit = { code, signal };
      resolve(exit);
    });
  });
  const baseUrl = `http://127.0.0.1:${port}`;
  const deadline = Date.now() + timeoutMs;
  let ready = false;
  while (Date.now() < deadline) {
    if (exit) break;
    try {
      const response = await fetch(baseUrl + '/health/live', { signal: AbortSignal.timeout(2000) });
      if (response.status === 204) { ready = true; break; }
    } catch {
      // Host not listening yet.
    }
    await delay(200);
  }
  const stop = async () => {
    if (exit) return;
    child.kill();
    await Promise.race([exited, delay(5000)]);
    if (!exit) {
      try { child.kill('SIGKILL'); } catch { /* already gone */ }
      await Promise.race([exited, delay(3000)]);
    }
  };
  return {
    baseUrl, port, ready, child, output, exited, stop,
    get exit() { return exit; }
  };
}

// Creates (or reuses) the temp fixture directory, disposable PostgreSQL database,
// panel config and published panel. With an external GOLDSETTLE_REAL_E2E_FIXTURE the
// caller owns cleanup; otherwise cleanup() drops the database and deletes the dir.
async function createEnvironment() {
  preflight();
  ensureDist();
  const external = process.env.GOLDSETTLE_REAL_E2E_FIXTURE;
  let root;
  let owned;
  if (external) {
    root = path.resolve(external);
    if (!fs.existsSync(path.join(root, 'fixture.json'))) {
      throw new Error(`GOLDSETTLE_REAL_E2E_FIXTURE=${root} has no fixture.json; generate it with the RealE2E fixture test first.`);
    }
    owned = false;
  } else {
    root = fs.mkdtempSync(path.join(os.tmpdir(), 'gs-e2e-real-'));
    owned = true;
  }
  let manifest;
  if (fs.existsSync(path.join(root, 'fixture.json'))) {
    manifest = seed.readManifest(root);
  } else {
    manifest = seed.generateFixture(root, await pickPort());
  }
  const configuredPanel = process.env.GOLDSETTLE_REAL_E2E_PANEL_DIR;
  const panelDir = configuredPanel ? path.resolve(configuredPanel) : path.join(root, 'panel-app');
  if (!panelBinaryExists(panelDir)) publishPanel(panelDir);
  const port = manifest.panelPort;
  const baseUrl = `http://127.0.0.1:${port}`;
  return {
    root, manifest, panelDir, owned, port, baseUrl,
    startServer: (overrides = {}) => startServer({
      panelDir,
      configPath: overrides.configPath || manifest.configPath,
      port: overrides.port || port,
      timeoutMs: overrides.timeoutMs
    }),
    cleanup: async () => {
      if (!owned) return null;
      const dropped = seed.cleanupFixture(root);
      try { fs.rmSync(root, { recursive: true, force: true, maxRetries: 5, retryDelay: 200 }); }
      catch (error) { console.error(`temp fixture removal failed: ${error.message}`); }
      return dropped;
    }
  };
}

// Writes a config copy whose storeConnection points at a database that does not
// exist on the disposable PostgreSQL server. The real host must refuse to start.
function writeUnreachableConfig(env) {
  const config = JSON.parse(fs.readFileSync(env.manifest.configPath, 'utf8'));
  const connection = String(config.storeConnection || '');
  if (!connection) throw new Error('fixture config has no storeConnection to break');
  const missing = `goldsettle_missing_${Date.now().toString(36)}`;
  config.storeConnection = connection.replace(/Database=[^;]+/i, `Database=${missing}`);
  if (!config.storeConnection.includes(missing)) throw new Error('could not rewrite the database name in storeConnection');
  const target = path.join(env.root, 'config-unreachable.json');
  fs.writeFileSync(target, JSON.stringify(config, null, 2));
  return target;
}

async function launch() {
  const { chromium } = require('playwright');
  return chromium.launch({
    executablePath: process.env.CHROMIUM_PATH || undefined,
    headless: true,
    args: ['--no-sandbox']
  });
}

// Opens a browser page that talks only to the real loopback panel. No page.route
// interception is installed; any attempt is recorded in interceptCalls and fails.
async function openPanel(browser, baseUrl, options = {}) {
  assertLoopback(baseUrl);
  const context = await browser.newContext({
    viewport: { width: options.width || 1440, height: options.height || 900 },
    locale: 'fa-IR',
    colorScheme: options.colorScheme || 'light'
  });
  const page = await context.newPage();
  const state = {
    baseUrl,
    page,
    context,
    interceptCalls: [],
    api: [],
    failedResponses: [],
    pageErrors: [],
    consoleErrors: [],
    nonLoopback: []
  };
  const route = page.route.bind(page);
  page.route = (...args) => {
    state.interceptCalls.push(String(args[0]));
    return route(...args);
  };
  if (typeof page.routeFromHAR === 'function') {
    const har = page.routeFromHAR.bind(page);
    page.routeFromHAR = (...args) => {
      state.interceptCalls.push(`routeFromHAR:${String(args[0])}`);
      return har(...args);
    };
  }
  page.on('pageerror', error => state.pageErrors.push(String(error.message)));
  page.on('console', message => {
    if (message.type() !== 'error') return;
    const text = message.text();
    state.consoleErrors.push({ network: /^Failed to load resource/i.test(text), text });
  });
  page.on('request', request => {
    const url = new URL(request.url());
    if (['data:', 'blob:', 'about:'].includes(url.protocol)) return;
    if (!['127.0.0.1', 'localhost'].includes(url.hostname)) state.nonLoopback.push(request.url());
  });
  page.on('response', response => {
    const url = new URL(response.url());
    const request = response.request();
    const record = {
      method: request.method(),
      path: url.pathname,
      origin: url.origin,
      status: response.status(),
      hasAuth: Boolean(request.headers()['authorization'])
    };
    if (url.pathname.startsWith('/api/')) state.api.push(record);
    if (response.status() >= 400) state.failedResponses.push(record);
  });
  return state;
}

async function waitForLogin(page) {
  await page.getByLabel('نام کاربری', { exact: true }).waitFor();
}

// AUTH-05 (S-17): the login screen accepts username/password + one first-screen role only;
// the legacy 64-character access-key field/fallback is gone. Synthetic fixture tokens (unchanged
// for direct API probes until AUTH-08) map to the synthetic fixture panel accounts seeded by
// RealE2EFixture.cs, so existing L3-real callers of login(page, token) keep using the new UI.
const ROLE_LABELS = Object.freeze({
  owner: 'مالک', manager: 'مدیر', operator: 'اپراتور', accountant: 'حسابدار', support: 'پشتیبان'
});
const FIXTURE_PANEL_LOGINS = Object.freeze({
  ['a'.repeat(64)]: { username: 'owner.panel', password: 'AUTH05-Synthetic-Owner-Pass-1a', role: 'owner' },
  ['c'.repeat(64)]: { username: 'manager.panel', password: 'AUTH05-Synthetic-Manager-Pass-2b', role: 'manager' },
  ['b'.repeat(64)]: { username: 'operator.panel', password: 'AUTH05-Synthetic-Operator-Pass-3c', role: 'operator' },
  ['e'.repeat(64)]: { username: 'accountant.panel', password: 'AUTH05-Synthetic-Accountant-Pass-4d', role: 'accountant' },
  ['d'.repeat(64)]: { username: 'support.panel', password: 'AUTH05-Synthetic-Support-Pass-5e', role: 'support' }
});

async function login(page, credentialsOrToken) {
  let credentials = credentialsOrToken;
  if (typeof credentialsOrToken === 'string') credentials = FIXTURE_PANEL_LOGINS[credentialsOrToken];
  if (!credentials || !credentials.username || !credentials.password || !credentials.role) {
    throw new Error('No username/password fixture login is mapped for this token; the S-17 login UI accepts username/password and a first-screen role only (no 64-character access-key field or fallback).');
  }
  const roleLabel = ROLE_LABELS[credentials.role] || credentials.role;
  await page.getByLabel('نام کاربری', { exact: true }).fill(credentials.username);
  await page.getByLabel('گذرواژه', { exact: true }).fill(credentials.password);
  await page.getByRole('radio', { name: roleLabel, exact: true }).check();
  await page.getByRole('button', { name: 'ورود', exact: true }).click();
}

function allowedProbe(record) {
  return record.method === 'GET' && record.path === '/api/state' && record.status === 401 && !record.hasAuth;
}

// Fails on any console/page error, failed response other than the expected
// token-less GET /api/state 401 login probe, non-loopback request, or any attempt
// to intercept /api/** via page.route.
function assertClean(panel) {
  const problems = [];
  if (panel.interceptCalls.length) problems.push(`page.route interception registered: ${panel.interceptCalls.join(', ')}`);
  if (panel.pageErrors.length) problems.push(`page errors: ${panel.pageErrors.join(' | ')}`);
  const consoleIssues = panel.consoleErrors.filter(entry => !entry.network);
  if (consoleIssues.length) problems.push(`console errors: ${consoleIssues.map(entry => entry.text).join(' | ')}`);
  const unexpected = panel.failedResponses.filter(record => !allowedProbe(record));
  if (unexpected.length) {
    problems.push(`unexpected failed responses: ${unexpected.map(r => `${r.method} ${r.path} -> ${r.status}`).join(' | ')}`);
  }
  if (panel.nonLoopback.length) problems.push(`non-loopback requests: ${panel.nonLoopback.join(' | ')}`);
  if (problems.length) throw new Error(problems.join('; '));
}

// Static guard: no script in tests/e2e-real/ may register a page.route for /api/**.
function scanForApiRouteInterception() {
  const dir = path.join(REPO_ROOT, 'tests', 'e2e-real');
  const hits = [];
  const walk = current => {
    for (const entry of fs.readdirSync(current, { withFileTypes: true })) {
      const full = path.join(current, entry.name);
      if (entry.isDirectory()) walk(full);
      else if (entry.name.endsWith('.cjs')) {
        const text = fs.readFileSync(full, 'utf8');
        for (const match of text.matchAll(/\.(?:route|routeFromHAR)\([^\n]*/g)) {
          if (/\/api/.test(match[0])) hits.push(`${path.relative(REPO_ROOT, full)}: ${match[0].trim()}`);
        }
      }
    }
  };
  walk(dir);
  return hits;
}

function writeReport(name, data) {
  const dir = process.env.GOLDSETTLE_E2E_REAL_REPORT_DIR || path.join(os.tmpdir(), 'gs-e2e-real-reports');
  fs.mkdirSync(dir, { recursive: true });
  const file = path.join(dir, `${name}-${Date.now()}.json`);
  fs.writeFileSync(file, JSON.stringify({ name, at: new Date().toISOString(), evidenceClass: 'L3-real', ...data }, null, 2));
  return file;
}

// AUTH-06 (S-16): additive real-API helpers for panel-account E2E. A second actor panel session
// (independent Manager) is obtained through the real username/password + role login endpoint;
// approval inbox/approve use the real APR-01 in-panel channel (no Passkey, no Telegram).
async function apiLogin(baseUrl, credentials) {
  assertLoopback(baseUrl);
  const response = await fetch(baseUrl + '/api/auth/login', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ username: credentials.username, password: credentials.password, role: credentials.role }),
    cache: 'no-store'
  });
  const text = await response.text();
  let json = null;
  try { json = text ? JSON.parse(text) : null; } catch { json = null; }
  return { status: response.status, ok: response.ok, json, text, token: json?.sessionToken || null };
}

async function apiInbox(baseUrl, managerSessionToken) {
  assertLoopback(baseUrl);
  const response = await fetch(baseUrl + '/api/approvals/inbox', {
    headers: { Authorization: 'Bearer ' + managerSessionToken }, cache: 'no-store'
  });
  const text = await response.text();
  let json = null;
  try { json = text ? JSON.parse(text) : null; } catch { json = null; }
  return { status: response.status, ok: response.ok, json, text };
}

async function apiApproveInPanel(baseUrl, managerSessionToken, approvalId, body = {}) {
  assertLoopback(baseUrl);
  const response = await fetch(baseUrl + '/api/approvals/' + encodeURIComponent(approvalId) + '/approve', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', Authorization: 'Bearer ' + managerSessionToken },
    body: JSON.stringify(body), cache: 'no-store'
  });
  const text = await response.text();
  let json = null;
  try { json = text ? JSON.parse(text) : null; } catch { json = null; }
  return { status: response.status, ok: response.ok, json, text };
}

// AUTH-07: additive real-API helpers for the role/negative auth matrix. Session view and
// in-panel rejection use the same loopback real host (session token only; legacy keys never
// resolve here and no response is mocked or intercepted).
async function apiSession(baseUrl, sessionToken) {
  assertLoopback(baseUrl);
  const response = await fetch(baseUrl + '/api/auth/session', {
    headers: { Authorization: 'Bearer ' + sessionToken }, cache: 'no-store'
  });
  const text = await response.text();
  let json = null;
  try { json = text ? JSON.parse(text) : null; } catch { json = null; }
  return { status: response.status, ok: response.ok, json, text };
}

async function apiRejectInPanel(baseUrl, managerSessionToken, approvalId, body = {}) {
  assertLoopback(baseUrl);
  const response = await fetch(baseUrl + '/api/approvals/' + encodeURIComponent(approvalId) + '/reject', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', Authorization: 'Bearer ' + managerSessionToken },
    body: JSON.stringify(body), cache: 'no-store'
  });
  const text = await response.text();
  let json = null;
  try { json = text ? JSON.parse(text) : null; } catch { json = null; }
  return { status: response.status, ok: response.ok, json, text };
}

module.exports = {
  REPO_ROOT,
  DIST_ROOT,
  assertLoopback,
  ensureDist,
  preflight,
  pickPort,
  publishPanel,
  startServer,
  startPolicyHost,
  startApprovalHost: startPolicyHost,
  createEnvironment,
  writeUnreachableConfig,
  launch,
  openPanel,
  waitForLogin,
  login,
  assertClean,
  scanForApiRouteInterception,
  writeReport,
  apiRequest: seed.apiRequest,
  apiLogin,
  apiInbox,
  apiApproveInPanel,
  apiSession,
  apiRejectInPanel,
  FIXTURE_TOKENS: seed.FIXTURE_TOKENS
};
