'use strict';
// Deterministic Playwright harness for the fixture-driven GoldSettle E2E suite (L1).
// No server, Telegram, Kimia or PostgreSQL is contacted: web/dist is served from
// 127.0.0.1 and every /api/** request is answered in-process by a synthetic fixture.
const http = require('node:http');
const fs = require('node:fs');
const path = require('node:path');

const MIME = {
  '.html': 'text/html; charset=utf-8',
  '.js': 'text/javascript; charset=utf-8',
  '.mjs': 'text/javascript; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.woff2': 'font/woff2',
  '.woff': 'font/woff',
  '.svg': 'image/svg+xml',
  '.png': 'image/png',
  '.jpg': 'image/jpeg',
  '.jpeg': 'image/jpeg',
  '.json': 'application/json; charset=utf-8',
  '.ico': 'image/x-icon'
};

const REPO_ROOT = path.resolve(__dirname, '..', '..', '..');
const DIST_ROOT = path.join(REPO_ROOT, 'web', 'dist');

function startStatic(rootDir = DIST_ROOT) {
  const root = path.resolve(rootDir);
  if (!fs.existsSync(path.join(root, 'index.html'))) {
    throw new Error(`web/dist/index.html not found at ${root}; run "npm run build" inside web/ first.`);
  }
  const requests = [];
  const server = http.createServer((req, res) => {
    try {
      const url = new URL(req.url, 'http://127.0.0.1');
      const rel = decodeURIComponent(url.pathname);
      requests.push(rel);
      let file = path.resolve(root, '.' + (rel === '/' ? '/index.html' : rel));
      if (file !== root && !file.startsWith(root + path.sep)) {
        res.writeHead(403, { 'content-type': 'text/plain; charset=utf-8' });
        return res.end('forbidden');
      }
      if (!fs.existsSync(file) || !fs.statSync(file).isFile()) {
        if (path.extname(rel) === '') file = path.join(root, 'index.html');
        else {
          res.writeHead(404, { 'content-type': 'text/plain; charset=utf-8' });
          return res.end('not found');
        }
      }
      res.writeHead(200, {
        'content-type': MIME[path.extname(file).toLowerCase()] || 'application/octet-stream',
        'cache-control': 'no-store'
      });
      fs.createReadStream(file).pipe(res);
    } catch (error) {
      res.writeHead(500, { 'content-type': 'text/plain; charset=utf-8' });
      res.end(String(error));
    }
  });
  return new Promise((resolve, reject) => {
    server.once('error', reject);
    server.listen(0, '127.0.0.1', () => {
      const { port } = server.address();
      resolve({
        url: `http://127.0.0.1:${port}`,
        requests,
        close: () => new Promise(done => server.close(() => done()))
      });
    });
  });
}

async function launch() {
  const { chromium } = require('playwright');
  return chromium.launch({
    executablePath: process.env.CHROMIUM_PATH || undefined,
    headless: true,
    args: ['--no-sandbox']
  });
}

function normalizeError(text) {
  return String(text || '').replace(/\s+/g, ' ').trim();
}

// Create a page against a fixture API (see lib/fixtures.cjs createApi).
// Every /api/** request is intercepted; unhandled requests become 500 + a recorded failure.
async function panelPage(browser, options = {}) {
  const {
    fixture,
    width = 1440,
    height = 900,
    locale = 'fa-IR',
    token = fixture?.token ?? 'a'.repeat(64),
    login: autoLogin = true,
    url = '/',
    baseUrl
  } = options;
  if (!fixture || typeof fixture.handle !== 'function') throw new Error('panelPage requires a fixture API.');
  if (!baseUrl) throw new Error('panelPage requires a baseUrl from startStatic().');
  const context = await browser.newContext({
    viewport: { width, height },
    locale,
    acceptDownloads: true,
    colorScheme: options.colorScheme || 'light'
  });
  const page = await context.newPage();
  const failures = { pageErrors: [], consoleErrors: [], networkConsole: [], unhandled: [], auth: [], external: [] };
  page.failures = failures;
  page.fixture = fixture;
  page.resetFailures = () => {
    failures.pageErrors.length = 0;
    failures.consoleErrors.length = 0;
    failures.networkConsole.length = 0;
    failures.unhandled.length = 0;
    failures.auth.length = 0;
    failures.external.length = 0;
  };
  page.on('pageerror', error => failures.pageErrors.push(normalizeError(error.message)));
  page.on('console', message => {
    if (message.type() !== 'error') return;
    const text = normalizeError(message.text());
    if (/^Failed to load resource/i.test(text)) failures.networkConsole.push(text);
    else failures.consoleErrors.push(text);
  });
  page.on('request', request => {
    const target = new URL(request.url());
    if (['data:', 'blob:', 'about:'].includes(target.protocol)) return;
    if (!['127.0.0.1', 'localhost'].includes(target.hostname)) failures.external.push(request.url());
  });
  // The app probes GET /api/state without a key once on boot, before the login form is
  // shown; that single pre-login 401 is expected. Every request after the first valid
  // authenticated call must carry `Authorization: Bearer <token>`.
  let authenticated = false;
  await page.route('**/api/**', async route => {
    const request = route.request();
    const url = new URL(request.url());
    const method = request.method();
    const headers = request.headers();
    const auth = headers['authorization'] || '';
    const valid = Array.isArray(fixture.tokens) ? fixture.tokens : [fixture.token ?? 'a'.repeat(64)];
    if (!auth.startsWith('Bearer ') || !valid.includes(auth.slice(7))) {
      const preLoginProbe = !authenticated && method === 'GET' && url.pathname === '/api/state';
      if (!preLoginProbe) failures.auth.push(`${method} ${url.pathname}`);
      return route.fulfill({ status: 401, json: { error: 'دسترسی مجاز نیست یا کلید معتبر نیست.' } });
    }
    authenticated = true;
    let result;
    try {
      result = await fixture.handle(route);
    } catch (error) {
      failures.unhandled.push(`${method} ${url.pathname}: ${error.message}`);
      return route.fulfill({ status: 500, json: { error: `fixture error: ${error.message}` } });
    }
    if (result === null || result === undefined) {
      failures.unhandled.push(`${method} ${url.pathname}`);
      return route.fulfill({ status: 500, json: { error: `unhandled ${method} ${url.pathname}` } });
    }
  });
  await page.goto(baseUrl + url);
  if (autoLogin) await login(page, token);
  return page;
}

async function login(page, token = 'a'.repeat(64)) {
  await page.getByLabel('کلید دسترسی پنل').fill(token);
  await page.getByRole('button', { name: 'ورود', exact: true }).click();
}

// Drive a native prompt() from main.jsx panelRequest; returns the dialog details.
async function withDialog(page, action, trigger) {
  const dialogEvent = page.waitForEvent('dialog');
  const triggered = Promise.resolve().then(trigger);
  const dialog = await dialogEvent;
  const details = {
    type: dialog.type(),
    message: dialog.message(),
    defaultValue: dialog.defaultValue()
  };
  if (action === 'accept') await dialog.accept(details.defaultValue);
  else await dialog.dismiss();
  await triggered;
  return details;
}

function assertClean(page) {
  const failures = page.failures;
  const problems = [];
  if (failures.pageErrors.length) problems.push(`pageErrors: ${failures.pageErrors.join(' | ')}`);
  if (failures.consoleErrors.length) problems.push(`consoleErrors: ${failures.consoleErrors.join(' | ')}`);
  if (failures.unhandled.length) problems.push(`unhandled API: ${failures.unhandled.join(' | ')}`);
  if (failures.auth.length) problems.push(`missing/invalid Authorization: ${failures.auth.join(' | ')}`);
  if (failures.external.length) problems.push(`non-loopback request: ${failures.external.join(' | ')}`);
  if (problems.length) throw new Error(problems.join('; '));
}

// Per-scenario result recorder. `run-all.cjs` sets GOLDSETTLE_E2E_RESULTS to a temp
// directory; standalone runs simply keep the counters in memory.
function createResult(fileName) {
  const result = {
    file: fileName,
    passed: 0,
    total: 0,
    tests: [],
    screens: [],
    matched: [],
    scenarios: []
  };
  result.test = async (name, fn) => {
    result.total++;
    await fn();
    result.passed++;
    result.tests.push(name);
  };
  result.screen = (...ids) => {
    for (const id of ids) if (!result.screens.includes(id)) result.screens.push(id);
  };
  result.record = key => {
    if (!result.matched.includes(key)) result.matched.push(key);
  };
  result.scenario = (...ids) => {
    for (const id of ids) if (!result.scenarios.includes(id)) result.scenarios.push(id);
  };
  result.write = () => {
    const dir = process.env.GOLDSETTLE_E2E_RESULTS;
    if (!dir) return;
    fs.mkdirSync(dir, { recursive: true });
    fs.writeFileSync(path.join(dir, `${path.basename(fileName, '.cjs')}.json`), JSON.stringify(result, null, 2));
  };
  return result;
}

async function overflow(page) {
  return page.evaluate(() => ({
    sw: document.documentElement.scrollWidth,
    iw: window.innerWidth,
    overflow: document.documentElement.scrollWidth > window.innerWidth
  }));
}

async function shot(page, name) {
  const dir = process.env.GOLDSETTLE_E2E_SHOTS;
  if (!dir) return null;
  fs.mkdirSync(dir, { recursive: true });
  const file = path.join(dir, `${name}.png`);
  await page.screenshot({ path: file, fullPage: true });
  return file;
}

module.exports = {
  REPO_ROOT,
  DIST_ROOT,
  startStatic,
  launch,
  panelPage,
  login,
  withDialog,
  assertClean,
  overflow,
  shot,
  createResult
};
