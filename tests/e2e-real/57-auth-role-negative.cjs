'use strict';
// AUTH-07 — E2E-AUTH07-1..12 real-browser positive/negative auth matrix (L3-real):
// real Chromium → compiled panel (loopback) → real API host → disposable PostgreSQL.
// Zero /api/** interception; no non-loopback request; no real Telegram/Kimia; synthetic data only.
//
// Acceptance covered (Owner approval 2027-01-01 11:20 Tehran, OWNER-DECISIONS §AG; rev4.14 auth
// contract; tracker AUTH-07):
//  - one server-authorized role per session, no role union, no privilege elevation, no second
//    role picker/endpoint; logout/re-login is the only way to switch role;
//  - Owner role is never grantable (UI and API) and the Owner account stays Owner-only;
//  - explicit customer/group scope per panel account independent of Telegram (no implicit
//    all-customers/all-groups scope, no Telegram numeric id);
//  - authorized independent Manager second-actor approval inside the panel without Passkey
//    (exact-intent challenge, {} approve body, single use), no self-approval (Owner or Manager),
//    reject path, changed-body rejection, legacy key rejected by the in-panel channel;
//  - immediate revocation (edit/scope/role/credential reset/disable/logout) and restart
//    invalidation of in-memory sessions and pending approvals, in API and real browser;
//  - no legacy 64-character panel access-key fallback into the new auth path (legacy API routes
//    preserved unchanged until AUTH-08);
//  - no password/temporary password/session token/hash in DOM, web storage, console, request
//    bodies, audit or host logs; non-panel CustomerAppIdentity /api/customer-app and business
//    Telegram state preserved; G4 n/a NOT RUN (targeted regressions only; no unit/full suite).
//
// Script ID: 57 — validated free at task start (55 occupied by AUTH-06, 56 reserved for APR-02A,
// 48/49/50 prohibited; no other 57-* file, tracker or manifest reference exists).
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const h = require('./lib/harness.cjs');
const fx = require('./lib/fixtures.cjs');

if (!process.env.GOLDSETTLE_REAL_E2E_AUTH07) process.env.GOLDSETTLE_REAL_E2E_AUTH07 = '1';

const NAME = '57-auth-role-negative';
const TITLE_LOGIN = 'ورود به پنل';
const TITLE_FORCED = 'تغییر گذرواژه';
const TITLE_S16 = 'کاربران و دسترسی پنل';
const WAITING_TITLE = 'در انتظار تأیید مستقل مدیر';
const PENDING_TEXT = 'تأیید هنوز ثبت نشده است؛ پس از تأیید مدیر، عملیات به‌صورت خودکار ادامه می‌یابد.';
const EXPIRED_NOTICE = 'نشست شما منقضی شده است؛ دوباره وارد شوید.';
const WRONG_ERROR = 'اطلاعات احراز هویت معتبر نیست یا نشست منقضی شده است.';
const OWNER_ROLE_FORBIDDEN = 'نقش مالک قابل تخصیص نیست؛ حساب مالک فقط از راه‌اندازی اولیه شناخته می‌شود.';
const OWNER_ADDITIONAL_FORBIDDEN = 'نقش مالک به‌عنوان نقش اضافه قابل تخصیص نیست.';
const OWNER_PROTECTED = 'حساب مالک قابل تغییر نقش، دامنه یا وضعیت فعال‌سازی نیست؛ فقط نام نمایشی قابل ویرایش است.';
const OWNER_DISABLE_PROTECTED = 'حساب مالک قابل تغییر نقش یا غیرفعال‌سازی نیست.';
const OWNER_RESET_FORBIDDEN = 'بازنشانی گذرواژه برای حساب مالک مجاز نیست.';
const INVALID_POSITIVE_GROUP = 'شناسه گروه تلگرام باید با علامت منفی آغاز شود.';
const INVALID_REQUEST = 'درخواست معتبر نیست.';
const CREATE_NOTICE = 'حساب پنل ساخته شد؛ گذرواژهٔ موقت را یک‌بار به کاربر بدهید.';
const TEMP_WARNING = 'این گذرواژه فقط یک‌بار نمایش داده می‌شود؛ آن را در جای امن به کاربر بدهید. پنل آن را ذخیره نمی‌کند و در نخستین ورود باید تغییر کند.';
const CRED_TEMP = 'گذرواژهٔ موقت · تغییر در نخستین ورود';
const SUPPORT_MESSAGE = 'نقش پشتیبان به صفحه‌های پنل دسترسی ندارد.';
const ROLE_LABELS = Object.freeze({ owner: 'مالک', manager: 'مدیر', operator: 'اپراتور', accountant: 'حسابدار', support: 'پشتیبان' });
const ROLE_ORDER = ['owner', 'manager', 'operator', 'accountant', 'support'];
const SESSION_TTL_MS = 12 * 60 * 60 * 1000;
const FIXTURE_CREATE_BODY = Object.freeze({
  username: fx.CREATED_ACCOUNT.username,
  displayName: fx.CREATED_ACCOUNT.displayName,
  primaryRole: fx.CREATED_ACCOUNT.primaryRole,
  additionalRoles: fx.CREATED_ACCOUNT.additionalRoles,
  customerScope: fx.CREATED_ACCOUNT.customerScope,
  groupScope: fx.CREATED_ACCOUNT.groupScope
});
const UNKNOWN_APPROVAL_ID = '00000000-0000-4000-8000-000000000000';

const results = [];
async function step(name, fn) {
  try {
    const value = await fn();
    results.push({ name, status: 'pass' });
    console.log(`PASS ${name}`);
    return value;
  } catch (error) {
    results.push({ name, status: 'fail', error: error.message });
    console.error(`FAIL ${name}: ${error.message}`);
    throw error;
  }
}

const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
async function waitFor(predicate, label, timeout = 30000) {
  const deadline = Date.now() + timeout;
  while (Date.now() < deadline) {
    const value = await predicate();
    if (value) return value;
    await delay(120);
  }
  throw new Error(`timed out waiting for ${label}`);
}
const escapeRegex = text => String(text).replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

function accountRow(page, username) {
  const cell = page.locator('td[data-l="نام کاربری"]').filter({ hasText: new RegExp(`^\\s*${escapeRegex(username)}\\s*$`) });
  return page.locator('.staff-screen table.r-table tbody tr').filter({ has: cell });
}

async function openTrackedPanel(browser, env, options) {
  const panel = await h.openPanel(browser, env.baseUrl, options);
  panel.consoleEntries = fx.watchConsole(panel.page);
  panel.requestBodies = [];
  panel.page.on('request', request => {
    try {
      const url = new URL(request.url());
      if (!url.pathname.startsWith('/api/')) return;
      panel.requestBodies.push({ method: request.method(), path: url.pathname, postData: request.postData() || '' });
    } catch { /* ignore malformed URL */ }
  });
  return panel;
}

async function openLogin(browser, env, options = { width: 1440, height: 900, colorScheme: 'light' }) {
  const panel = await openTrackedPanel(browser, env, options);
  const page = panel.page;
  await page.goto(env.baseUrl + '/');
  await h.waitForLogin(page);
  await page.getByRole('heading', { name: TITLE_LOGIN, level: 1, exact: true }).waitFor();
  return panel;
}

async function submitLogin(page, credentials) {
  const roleLabel = ROLE_LABELS[credentials.role] || credentials.role;
  await page.getByLabel('نام کاربری', { exact: true }).fill(credentials.username);
  await page.getByLabel('گذرواژه', { exact: true }).fill(credentials.password);
  await page.getByRole('radio', { name: roleLabel, exact: true }).check();
  const pending = page.waitForResponse(response => {
    try { return new URL(response.url()).pathname === '/api/auth/login' && response.request().method() === 'POST'; }
    catch { return false; }
  });
  await page.getByRole('button', { name: 'ورود', exact: true }).click();
  const response = await pending;
  const raw = await response.text();
  let body = null;
  try { body = raw ? JSON.parse(raw) : null; } catch { body = null; }
  return { response, status: response.status(), body, raw };
}

async function clickAndWait(page, pathname, method, action) {
  const pending = page.waitForResponse(response => {
    try { return new URL(response.url()).pathname === pathname && response.request().method() === method; }
    catch { return false; }
  });
  await action();
  const response = await pending;
  const raw = await response.text();
  let body = null;
  try { body = raw ? JSON.parse(raw) : null; } catch { body = null; }
  return { response, status: response.status(), body, raw };
}

async function logoutViaUi(page) {
  const pending = page.waitForResponse(response => {
    try { return new URL(response.url()).pathname === '/api/auth/logout' && response.request().method() === 'POST'; }
    catch { return false; }
  });
  await page.getByRole('button', { name: 'خروج از حساب', exact: true }).click();
  const response = await pending;
  await page.getByLabel('نام کاربری', { exact: true }).waitFor();
  assert.equal(response.status(), 204, 'logout returns 204');
  return response;
}

function claimFailedResponses(panel, predicate, label, minimum = 1) {
  const matched = panel.failedResponses.filter(predicate);
  assert.ok(matched.length >= minimum, `${label}: expected at least ${minimum} recorded response(s), found ${matched.length}`);
  panel.failedResponses = panel.failedResponses.filter(entry => !matched.includes(entry));
  return matched;
}

function cleanPanel(panel, allowed = {}) {
  const allow403 = allowed.challenge403 ?? [];
  const allow409 = allowed.conflict409 ?? [];
  const allow401 = allowed.unauthorized401 ?? [];
  const allowOther403 = allowed.expected403 ?? [];
  let excluded = 0;
  panel.failedResponses = panel.failedResponses.filter(entry => {
    const match = patterns => patterns.some(pattern =>
      (pattern.method ? pattern.method === entry.method : true) &&
      (pattern.path.endsWith('*') ? entry.path.startsWith(pattern.path.slice(0, -1)) : entry.path === pattern.path));
    const allowedEntry = (entry.status === 403 && (match(allow403) || match(allowOther403))) ||
      (entry.status === 409 && match(allow409)) || (entry.status === 401 && match(allow401));
    if (allowedEntry) { excluded += 1; return false; }
    return true;
  });
  h.assertClean(panel);
  assert.equal(panel.interceptCalls.length, 0, 'zero page.route interception registered');
  assert.ok(panel.api.length > 0, 'browser issued real API calls');
  assert.equal(panel.nonLoopback.length, 0, 'loopback only');
  return excluded;
}

async function assertNoSecretsInPanel(panel, sessionTokens, passwords, label) {
  const snapshot = await fx.snapshotPage(panel.page);
  fx.assertNoSecretsInPage(snapshot, [...sessionTokens, ...passwords], label, panel.consoleEntries);
  for (const token of sessionTokens) {
    if (!token) continue;
    assert.equal(panel.requestBodies.some(entry => entry.path.includes(token) || entry.postData.includes(token)), false,
      `${label}: request URL/body must not carry a session token`);
  }
  for (const password of passwords) {
    if (!password) continue;
    assert.equal(panel.requestBodies.some(entry => entry.path.includes(password)), false, `${label}: request URL must not carry a password`);
    for (const entry of panel.requestBodies) {
      if (!entry.postData.includes(password)) continue;
      assert.ok(entry.path === '/api/auth/login' || entry.path === '/api/auth/password/change',
        `${label}: password only allowed in login/password-change body (saw ${entry.path})`);
    }
  }
}

async function assertNoSecretsForPage(page, secrets, label, consoleEntries = []) {
  const snapshot = await fx.snapshotPage(page);
  fx.assertNoSecretsInPage(snapshot, secrets, label, consoleEntries);
}

async function assertNoSecondRolePicker(page, label) {
  assert.equal(await page.locator('.role-grid').count(), 0, `${label}: no second role picker grid`);
  assert.equal(await page.locator('input[name="role"], select[name="role"], input[type="radio"]').count(), 0, `${label}: no role selection control inside the panel`);
}

async function openStaff(page) {
  await page.locator('.rail-nav .rail-link').filter({ hasText: TITLE_S16 }).click();
  await page.getByRole('heading', { name: TITLE_S16, level: 1, exact: true }).waitFor();
  await page.locator('.staff-screen table.r-table tbody tr').first().waitFor();
}

(async () => {
  let env;
  let host;
  let browser;
  const hosts = [];
  let ownerToken = null;
  let ownerAccountId = null;
  let managerToken = null;
  let ownerPanel = null;
  let createdPanel = null;
  let createdAccountId = null;
  let temp1 = null;
  let temp2 = null;
  let baseline = null;
  const trackerState = { requests: [], responses: [] };
  const claimedChallenges = new Set();
  const sessionTokens = [];
  const passwords = [];
  const tempSecrets = [];
  const allSecrets = () => [...new Set([...sessionTokens, ...passwords])];
  const panels = [];
  const record = { scenario: 'E2E-AUTH07-1..12', task: 'AUTH-07', scriptId: 57, steps: [] };

  const nextChallenge = (method, path, label) => waitFor(() => {
    const hit = trackerState.responses.find(entry => entry.method === method && entry.path === path && entry.status === 403 &&
      entry.body && entry.body.approvalRequired === true && entry.body.approval && !claimedChallenges.has(entry.body.approval.id));
    if (!hit) return null;
    claimedChallenges.add(hit.body.approval.id);
    return hit.body.approval;
  }, label);

  const readTempPasswordDialog = async page => {
    const dialog = page.getByRole('dialog', { name: 'گذرواژهٔ موقت', exact: true });
    await dialog.waitFor();
    await dialog.getByText(TEMP_WARNING, { exact: true }).waitFor();
    const box = dialog.locator('.temp-pass-box code');
    await box.waitFor();
    const password = (await box.innerText()).trim();
    assert.match(password, /^[A-Za-z0-9_-]{32}$/, 'one-time temporary password is 32 base64url characters');
    assert.equal((await page.locator('body').innerText()).split(password).length - 1, 1, 'raw temporary password appears exactly once (inside the dialog)');
    passwords.push(password);
    tempSecrets.push(password);
    return { dialog, password };
  };
  const closeTempPasswordDialog = async (page, dialog, password) => {
    await dialog.getByRole('button', { name: 'بستن', exact: true }).click();
    await dialog.waitFor({ state: 'hidden' });
    assert.equal((await page.content()).includes(password), false, 'closed temporary-password dialog leaves no password in the DOM');
    assert.equal((await page.locator('body').innerText()).includes(password), false, 'closed temporary-password dialog leaves no password in visible text');
  };

  try {
    env = await h.createEnvironment();
    browser = await h.launch();
    const manifest = env.manifest;
    const logins = manifest.panelLogins;
    const matrixCreds = logins.auth07;
    assert.ok(matrixCreds, 'fixture must expose the additive AUTH-07 matrix panel account');
    assert.equal(matrixCreds.username, fx.MATRIX_FIXTURE.username);
    assert.equal(matrixCreds.role, fx.MATRIX_FIXTURE.primaryRole);
    assert.deepEqual(matrixCreds.additionalRoles, fx.MATRIX_FIXTURE.additionalRoles);
    assert.deepEqual(matrixCreds.customerScope, fx.MATRIX_FIXTURE.customerScope);
    assert.deepEqual(matrixCreds.groupScope, fx.MATRIX_FIXTURE.groupScope);
    assert.equal(matrixCreds.mustChangePassword, false);
    passwords.push(logins.owner.password, logins.manager.password, logins.operator.password,
      logins.accountant.password, logins.support.password, logins.tempOperator.password,
      matrixCreds.password, fx.CREATED_ACCOUNT.password, fx.CREATED_ACCOUNT.resetPassword);
    record.fixture = { panelPort: manifest.panelPort, database: manifest.database, matrixAccount: matrixCreds.username };

    await step('static-zero-api-interception-and-free-script-id', async () => {
      const hits = h.scanForApiRouteInterception();
      assert.deepEqual(hits, [], `tests/e2e-real must not register page.route for /api/: ${hits.join('; ')}`);
      const dir = path.join(h.REPO_ROOT, 'tests', 'e2e-real');
      const scripts = fs.readdirSync(dir).filter(name => name.endsWith('.cjs'));
      assert.deepEqual(scripts.filter(name => /^57-/.test(name)), ['57-auth-role-negative.cjs'], 'script ID 57 is unique');
      assert.equal(scripts.some(name => /^56-/.test(name)), false, 'ID 56 stays reserved for APR-02A');
      assert.equal(scripts.some(name => /^50-/.test(name)), false, 'ID 50 is never adopted');
      assert.ok(scripts.some(name => /^48-/.test(name)) && scripts.some(name => /^49-/.test(name)), 'occupied IDs 48/49 untouched');
      const manifestEntries = require('../e2e/manifest.cjs');
      const refs = manifestEntries.filter(entry => String(entry.test).startsWith(NAME + '#'));
      assert.equal(refs.length, 1, 'manifest carries exactly the single additive AUTH-07 support-logout mapping');
      assert.equal(refs[0].screen, 'shell:support');
      record.staticInterceptionHits = hits.length;
      record.scriptId = { id: 57, file: '57-auth-role-negative.cjs', manifestRefs: refs.length };
    });

    await step('start-real-host-against-disposable-postgresql-preserve-planes', async () => {
      host = await h.startPolicyHost(env);
      hosts.push(host);
      assert.equal(host.ready, true, `real policy host not ready: ${host.output.stderr || host.output.stdout}`);
      const ownerLogin = await h.apiLogin(host.baseUrl, logins.owner);
      assert.equal(ownerLogin.status, 200, 'Owner panel account logs in through the real API');
      ownerToken = ownerLogin.token;
      ownerAccountId = ownerLogin.json.account.id;
      sessionTokens.push(ownerToken);
      const managerLogin = await h.apiLogin(host.baseUrl, logins.manager);
      assert.equal(managerLogin.status, 200, 'Manager panel account logs in through the real API');
      managerToken = managerLogin.token;
      sessionTokens.push(managerToken);

      const list = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerToken });
      assert.equal(list.status, 200, 'Owner session lists panel accounts from PostgreSQL');
      assert.equal(list.json.items.length, 7, 'six base fixture panel accounts + one additive AUTH-07 matrix account');
      for (const item of list.json.items) {
        assert.deepEqual(Object.keys(item).sort(), [...fx.ACCOUNT_VIEW_KEYS].sort(), 'exact 13-key AccountView (no secret/Telegram/key/config fields)');
      }
      const listText = list.text;
      assert.equal(/"(password|hash|salt|accessKey|telegramUserId|configSource|sessionToken)"\s*:/i.test(listText), false, 'panel-account list exposes no secret or Telegram/key fields');
      for (const secret of allSecrets()) assert.equal(listText.includes(secret), false, 'panel-account list never echoes a secret');
      for (const secret of [logins.owner.password, logins.manager.password, matrixCreds.password]) {
        assert.equal(listText.includes(secret), false, 'panel-account list never echoes a password');
      }
      const matrixRow = list.json.items.find(item => item.username === fx.MATRIX_FIXTURE.username);
      assert.ok(matrixRow, 'additive matrix account is seeded from the fixture snapshot into PostgreSQL');
      assert.equal(matrixRow.primaryRole, 'operator');
      assert.deepEqual(matrixRow.additionalRoles, ['manager', 'accountant']);
      assert.deepEqual(matrixRow.customerScope, ['12']);
      assert.deepEqual(matrixRow.groupScope, [-1201]);
      assert.equal(matrixRow.active, true);
      assert.equal(matrixRow.hasCredential, true);
      assert.equal(matrixRow.mustChangePassword, false);
      assert.equal(matrixRow.version, 1);

      const state = await h.apiRequest(host.baseUrl, '/api/state', { token: ownerToken });
      assert.equal(state.status, 200);
      const legacyStaff = await h.apiRequest(host.baseUrl, '/api/staff', { token: manifest.ownerToken });
      assert.equal(legacyStaff.status, 200, 'legacy /api/staff directory is preserved unchanged until AUTH-08');
      assert.equal(legacyStaff.json.items.some(item => String(item.telegramUserId) === '101'), true, 'configured legacy Owner still listed');
      assert.equal(legacyStaff.json.items.some(item => item.username || item.displayName === fx.MATRIX_FIXTURE.username), false, 'panel accounts never appear in the legacy staff directory');
      const legacyState = await h.apiRequest(host.baseUrl, '/api/state', { token: manifest.ownerToken });
      assert.equal(legacyState.status, 200, 'legacy 64-char key API remains valid for direct API callers until AUTH-08');
      assert.equal(legacyState.json.role, 'owner');
      baseline = {
        accounts: list.json.items.length,
        legacyStaff: legacyStaff.json.items.length,
        orders: state.json.state.orders.length,
        entries: state.json.state.entries.length,
        messages: state.json.state.messages.length,
        groups: state.json.state.groups.length
      };
      record.baseline = baseline;
    });

    await step('role-matrix-one-role-per-session-no-union-no-elevation', async () => {
      const sessions = {};
      for (const role of ['operator', 'manager', 'accountant']) {
        const login = await h.apiLogin(host.baseUrl, { username: matrixCreds.username, password: matrixCreds.password, role });
        assert.equal(login.status, 200, `${role} login succeeds for the authorized additional/primary role`);
        assert.equal(login.json.role, role, `server authorizes exactly the selected ${role} role`);
        assert.equal(login.json.mustChangePassword, false);
        assert.match(login.token, /^gsps_[0-9a-f]{64}$/, 'opaque 69-char server session token (never a 64-char legacy key)');
        assert.equal(login.text.includes(matrixCreds.password), false, 'login response never echoes the password');
        assert.equal(/"salt|"hash/i.test(login.text), false, 'login response exposes no hash material');
        assert.deepEqual(Object.keys(login.json).sort(), ['account', 'expiresAt', 'mustChangePassword', 'role', 'sessionToken']);
        assert.deepEqual(Object.keys(login.json.account).sort(), ['displayName', 'id', 'username']);
        sessionTokens.push(login.token);
        const view = await h.apiSession(host.baseUrl, login.token);
        assert.equal(view.status, 200);
        assert.equal(view.json.role, role, 'session view carries only the one selected role');
        assert.equal(view.json.mustChangePassword, false);
        assert.deepEqual(Object.keys(view.json).sort(), ['account', 'expiresAt', 'issuedAt', 'mustChangePassword', 'role']);
        assert.equal(view.text.includes(login.token), false, 'session view never returns the token');
        assert.equal(Date.parse(view.json.expiresAt) - Date.parse(view.json.issuedAt), SESSION_TTL_MS, 'absolute non-sliding 12-hour session');
        sessions[role] = { token: login.token, accountId: login.json.account.id, role };
      }
      for (const role of ['owner', 'support']) {
        const bad = await h.apiLogin(host.baseUrl, { username: matrixCreds.username, password: matrixCreds.password, role });
        assert.equal(bad.status, 401, `unassigned ${role} role is a generic 401`);
        assert.equal(bad.json.error, WRONG_ERROR);
        assert.equal(bad.json.sessionToken, undefined);
      }
      const op = sessions.operator.token;
      const mgr = sessions.manager.token;
      const acc = sessions.accountant.token;
      const expectStatus = async (token, method, apiPath, expected, body, label) => {
        const result = await h.apiRequest(host.baseUrl, apiPath, { token, method, body });
        assert.equal(result.status, expected, `${label}: ${method} ${apiPath} expected ${expected} (saw ${result.status})`);
        return result;
      };

      // Operator session: one role only — no Manager/Accountant/Owner union or elevation.
      const opState = await expectStatus(op, 'GET', '/api/state', 200, undefined, 'operator state');
      assert.equal(opState.json.role, 'operator');
      assert.ok(Array.isArray(opState.json.state?.groups), 'operator reads state within explicit group scope');
      await expectStatus(op, 'GET', '/api/groups/-1201/members', 200, undefined, 'operator explicit group scope -1201');
      await expectStatus(op, 'GET', '/api/groups/-9999/members', 403, undefined, 'operator group outside scope');
      await expectStatus(op, 'GET', '/api/policies?customer=12&due=2026-01-15', 200, undefined, 'operator policy for bound customer 12');
      await expectStatus(op, 'GET', '/api/policies?customer=21&due=2026-01-15', 403, undefined, 'operator policy for customer 21 outside scope');
      await expectStatus(op, 'GET', '/api/panel-accounts', 403, undefined, 'operator cannot manage panel accounts (Owner-only)');
      await expectStatus(op, 'GET', '/api/approvals/inbox', 403, undefined, 'operator has no Manager approval inbox');
      await expectStatus(op, 'POST', `/api/approvals/${UNKNOWN_APPROVAL_ID}/approve`, 403, {}, 'operator cannot approve');
      await expectStatus(op, 'GET', '/api/manager-reports', 403, undefined, 'operator cannot reach manager-only reports');
      await expectStatus(op, 'GET', '/api/review/queue/settings', 403, undefined, 'operator cannot reach manager-only queue settings');

      // Manager session (same account, separate login): only the Manager role, only explicit customer 12.
      const mgrState = await expectStatus(mgr, 'GET', '/api/state', 200, undefined, 'manager state');
      assert.equal(mgrState.json.role, 'manager');
      assert.equal(mgrState.json.state, undefined, 'manager gets the reduced state view');
      await expectStatus(mgr, 'GET', '/api/policies?customer=12&due=2026-01-15', 200, undefined, 'manager explicit customer scope 12');
      await expectStatus(mgr, 'GET', '/api/policies?customer=21&due=2026-01-15', 403, undefined, 'manager customer 21 outside explicit scope');
      await expectStatus(mgr, 'GET', '/api/manager-reports', 200, undefined, 'manager with explicit scope reaches manager reports');
      await expectStatus(mgr, 'GET', '/api/review/queue/settings', 200, undefined, 'manager with explicit scope reaches queue settings');
      await expectStatus(mgr, 'GET', '/api/panel-accounts', 403, undefined, 'manager is never Owner (panel accounts Owner-only)');
      await expectStatus(mgr, 'GET', '/api/groups/-1201/members', 403, undefined, 'manager cannot use Operator-only member route');
      const mgrInbox = await h.apiInbox(host.baseUrl, mgr);
      assert.equal(mgrInbox.status, 200, 'Manager session is eligible for the approval inbox');
      assert.deepEqual(mgrInbox.json.items, [], 'no pending approvals at start');
      await expectStatus(mgr, 'POST', `/api/approvals/${UNKNOWN_APPROVAL_ID}/approve`, 404, {}, 'Manager role reaches the approval channel (unknown id 404)');

      // Accountant session: one role only — group scope does not grant Operator member APIs.
      const accState = await expectStatus(acc, 'GET', '/api/state', 200, undefined, 'accountant state');
      assert.equal(accState.json.role, 'accountant');
      assert.ok(Array.isArray(accState.json.state?.groups));
      await expectStatus(acc, 'GET', '/api/policies?customer=12&due=2026-01-15', 200, undefined, 'accountant policy customer 12 within scope');
      await expectStatus(acc, 'GET', '/api/policies?customer=21&due=2026-01-15', 403, undefined, 'accountant policy customer 21 outside scope');
      await expectStatus(acc, 'GET', '/api/groups/-1201/members', 403, undefined, 'accountant cannot use Operator-only member route');
      await expectStatus(acc, 'GET', '/api/manager-reports', 403, undefined, 'accountant cannot reach manager-only reports');
      await expectStatus(acc, 'GET', '/api/review/queue/settings', 403, undefined, 'accountant cannot reach manager-only queue settings');
      await expectStatus(acc, 'GET', '/api/panel-accounts', 403, undefined, 'accountant cannot manage panel accounts');
      await expectStatus(acc, 'GET', '/api/approvals/inbox', 403, undefined, 'accountant has no approval inbox');
      await expectStatus(acc, 'POST', `/api/approvals/${UNKNOWN_APPROVAL_ID}/approve`, 403, {}, 'accountant cannot approve');

      // No role-switch endpoint and no role union inside a session.
      for (const [method, apiPath] of [
        ['POST', '/api/auth/session/role'], ['POST', '/api/auth/role'],
        ['PUT', '/api/auth/session'], ['POST', '/api/auth/switch-role']
      ]) {
        const probe = await h.apiRequest(host.baseUrl, apiPath, { token: op, method, body: {} });
        assert.equal(probe.status, 404, `no second role picker/switch endpoint ${apiPath}`);
      }
      assert.equal((await h.apiSession(host.baseUrl, op)).json.role, 'operator', 'operator session role unchanged');
      assert.equal((await h.apiSession(host.baseUrl, mgr)).json.role, 'manager', 'manager session role unchanged');

      // Unscoped fixture Manager fails closed everywhere (no implicit all-customers scope);
      // fixture operator has no explicit GroupScope and fails closed on the connected group even
      // though a legacy Telegram operator role exists (panel scope is independent of Telegram).
      const unscoped = await h.apiLogin(host.baseUrl, logins.manager);
      assert.equal(unscoped.status, 200);
      sessionTokens.push(unscoped.token);
      await expectStatus(unscoped.token, 'GET', '/api/manager-reports', 403, undefined, 'unscoped manager fails closed on reports');
      await expectStatus(unscoped.token, 'GET', '/api/review/queue/settings', 403, undefined, 'unscoped manager fails closed on queue settings');
      await expectStatus(unscoped.token, 'GET', '/api/policies?customer=12&due=2026-01-15', 403, undefined, 'unscoped manager fails closed on customer 12');
      await expectStatus(unscoped.token, 'GET', '/api/policies?customer=21&due=2026-01-15', 403, undefined, 'unscoped manager fails closed on customer 21');
      const unscopedInbox = await h.apiInbox(host.baseUrl, unscoped.token);
      assert.equal(unscopedInbox.status, 200, 'unscoped Manager session can still act as independent approver (no scope widening)');
      const fixtureOperator = await h.apiLogin(host.baseUrl, logins.operator);
      assert.equal(fixtureOperator.status, 200);
      sessionTokens.push(fixtureOperator.token);
      await expectStatus(fixtureOperator.token, 'GET', '/api/groups/-1201/members', 403, undefined, 'panel operator with empty GroupScope fails closed (no Telegram role fallback)');
      await expectStatus(fixtureOperator.token, 'GET', '/api/policies?customer=12&due=2026-01-15', 403, undefined, 'panel operator with empty GroupScope fails closed on customer 12');
      record.roleMatrix = { sessions: ['operator', 'manager', 'accountant'], noUnion: true, unscopedFailClosed: true };
    });

    await step('browser-role-switch-requires-logout-and-unauthorized-role-401', async () => {
      const panel = await openLogin(browser, env);
      panels.push(panel);
      const page = panel.page;
      const consoleEntries = panel.consoleEntries;
      // Unauthorized role selection on the first login screen: generic 401 inline, no shell.
      for (const unauthorized of ['support', 'owner']) {
        const attempt = await submitLogin(page, { ...matrixCreds, role: unauthorized });
        assert.equal(attempt.status, 401, `browser unauthorized ${unauthorized} role is rejected`);
        assert.equal(attempt.body.error, WRONG_ERROR, 'generic 401 body (no account/role enumeration)');
        assert.equal(attempt.body.sessionToken, undefined, 'no session for unauthorized role');
        assert.equal(attempt.raw.includes(matrixCreds.password), false, 'login response never echoes the password');
        const alert = page.locator('.login-card .error[role="alert"]');
        await alert.waitFor({ state: 'visible' });
        assert.equal((await alert.textContent()).trim(), WRONG_ERROR);
        assert.equal(await page.locator('.rail-shell').count(), 0, 'no shell for unauthorized role');
        assert.equal(await page.getByRole('heading', { name: TITLE_LOGIN, level: 1, exact: true }).isVisible(), true);
      }
      claimFailedResponses(panel, entry => entry.method === 'POST' && entry.path === '/api/auth/login' && entry.status === 401 && !entry.hasAuth,
        'browser rejected unauthorized-role logins', 2);

      const roleOrder = [
        { role: 'operator', label: 'اپراتور', shape: 'shell', heading: 'صف پیام‌ها' },
        { role: 'manager', label: 'مدیر', shape: 'manager', heading: 'داشبورد تسویه' },
        { role: 'accountant', label: 'حسابدار', shape: 'shell', heading: 'صف پیام‌ها' }
      ];
      const observed = [];
      for (const item of roleOrder) {
        const login = await submitLogin(page, { ...matrixCreds, role: item.role });
        assert.equal(login.status, 200, `${item.label}: username/password login succeeds`);
        assert.equal(login.body.role, item.role, `${item.label}: one server-authorized role`);
        assert.equal(login.body.mustChangePassword, false);
        assert.match(login.body.sessionToken || '', /^gsps_[0-9a-f]{64}$/);
        sessionTokens.push(login.body.sessionToken);
        const token = login.body.sessionToken;
        await page.getByRole('heading', { name: item.heading, level: 2, exact: true }).waitFor();
        if (item.shape === 'shell') {
          assert.equal(await page.locator('.rail-shell').count(), 1, `${item.role}: rail shell rendered`);
        } else {
          assert.equal(await page.locator('.rail-shell').count(), 0, 'manager keeps the plain dashboard shell');
        }
        assert.equal(await page.locator('.role-chip').count(), 1, `${item.label}: exactly one role chip`);
        assert.equal((await page.locator('.role-chip').first().textContent()).trim(), item.label);
        assertNoSecondRolePicker(page, `${item.role} shell`);
        assert.equal((await h.apiSession(host.baseUrl, token)).json.role, item.role, 'browser session token maps to the selected role only');
        if (item.role === 'operator') {
          assert.equal(await page.locator('.rail-link').filter({ hasText: TITLE_S16 }).count(), 0, 'operator has no S-16 nav item');
          assert.equal(await page.getByRole('button', { name: 'غیرفعال کردن', exact: true }).count(), 0);
        }
        await assertNoSecretsForPage(page, [token, matrixCreds.password], `${item.role} browser shell`, consoleEntries);
        await logoutViaUi(page);
        assert.equal(await page.locator('.rail-shell').count(), 0, 'logout returns to the login screen');
        assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token })).status, 401, `${item.label}: logout revokes the session immediately`);
        assert.equal((await h.apiSession(host.baseUrl, token)).status, 401, `${item.label}: logged-out session invalid on session view`);
        await assertNoSecretsForPage(page, [token, matrixCreds.password], `after ${item.role} browser logout`, consoleEntries);
        observed.push(item.role);
      }
      assert.equal(observed.length, 3);
      cleanPanel(panel);
      await panel.context.close();
      record.browserRoles = { unauthorized401: 2, roles: observed, logoutRevoked: true };
    });

    await step('owner-role-never-grantable-ui-and-api', async () => {
      ownerPanel = await openLogin(browser, env);
      panels.push(ownerPanel);
      const page = ownerPanel.page;
      ownerPanel.tracker = fx.trackPanelAccountTraffic(page);
      trackerState.requests = ownerPanel.tracker.requests;
      trackerState.responses = ownerPanel.tracker.responses;
      const ownerLogin = await submitLogin(page, logins.owner);
      assert.equal(ownerLogin.status, 200, 'Owner browser login succeeds');
      sessionTokens.push(ownerLogin.body.sessionToken);
      await page.getByRole('heading', { name: 'صف پیام‌ها', level: 2, exact: true }).waitFor();
      await openStaff(page);

      // S-16 screen: Owner role is never offered in create/edit dialogs; additional-role checks exclude Owner.
      assert.deepEqual((await page.locator('.staff-screen table.r-table thead th').allTextContents()).map(text => text.trim()),
        ['نام کاربری', 'نام نمایشی', 'نقش اصلی', 'نقش‌های اضافه', 'دامنهٔ مشتریان', 'دامنهٔ گروه‌ها', 'وضعیت', 'وضعیت گذرواژه', 'عملیات'],
        'S-16 headers unchanged (no Telegram-id/access-key/config-source columns)');
      assert.equal(await page.locator('.staff-screen table.r-table tbody tr').count(), baseline.accounts);
      const ownerRow = accountRow(page, 'owner.panel');
      await ownerRow.waitFor();
      assert.deepEqual(await ownerRow.locator('button').allTextContents(), ['ویرایش نام نمایشی'], 'Owner row exposes only display-name edit (no credential/additional-role controls)');
      for (const hidden of ['بازنشانی گذرواژه', 'غیرفعال کردن', 'فعال کردن', 'ویرایش']) {
        assert.equal(await ownerRow.getByRole('button', { name: hidden, exact: true }).count(), 0, `Owner row has no «${hidden}» control`);
      }
      await page.getByRole('button', { name: 'حساب پنل جدید', exact: true }).click();
      const createDialog = page.getByRole('dialog', { name: 'حساب پنل جدید', exact: true });
      await createDialog.waitFor();
      const primarySelect = createDialog.getByLabel('نقش اصلی', { exact: true });
      assert.deepEqual(await primarySelect.locator('option').evaluateAll(options => options.map(option => option.value)),
        ['manager', 'operator', 'accountant', 'support'], 'Owner role is never offered as primary role');
      for (const value of ['manager', 'operator', 'accountant', 'support']) {
        await primarySelect.selectOption(value);
        const additionalValues = await createDialog.locator('input[name="additionalRoles"]').evaluateAll(inputs => inputs.map(input => input.value));
        assert.equal(additionalValues.includes('owner'), false, `additional roles never offer Owner (primary ${value})`);
        assert.equal(additionalValues.includes(value), false, `additional roles exclude the primary role (${value})`);
        for (const role of additionalValues) assert.ok(ROLE_ORDER.includes(role), 'additional role is a known non-Owner role');
      }
      assert.equal(await createDialog.locator('input[name="telegramUserId"], input[name="telegramId"], input[name="accessKey"], input[name="key"], input[name="configSource"]').count(), 0,
        'no Telegram-id/access-key/config-source input in create dialog');
      await createDialog.getByRole('button', { name: 'انصراف', exact: true }).click();
      await createDialog.waitFor({ state: 'hidden' });
      await accountRow(page, fx.MATRIX_FIXTURE.username).getByRole('button', { name: 'ویرایش', exact: true }).click();
      const editDialog = page.getByRole('dialog', { name: 'ویرایش حساب پنل', exact: true });
      await editDialog.waitFor();
      assert.deepEqual(await editDialog.getByLabel('نقش اصلی', { exact: true }).locator('option').evaluateAll(options => options.map(option => option.value)),
        ['manager', 'operator', 'accountant', 'support'], 'Owner role is never offered in the edit dialog either');
      assert.equal(await editDialog.locator('input[name="additionalRoles"]').evaluateAll(inputs => inputs.map(input => input.value)).then(values => values.includes('owner')), false,
        'edit dialog additional roles never offer Owner');
      await editDialog.getByRole('button', { name: 'انصراف', exact: true }).click();
      await editDialog.waitFor({ state: 'hidden' });
      await accountRow(page, 'owner.panel').getByRole('button', { name: 'ویرایش نام نمایشی', exact: true }).click();
      const ownerDialog = page.getByRole('dialog', { name: 'ویرایش نام نمایشی مالک', exact: true });
      await ownerDialog.waitFor();
      assert.equal(await ownerDialog.locator('input').count(), 1, 'Owner edit dialog has exactly the display-name input');
      assert.equal(await ownerDialog.locator('select, input[type="checkbox"], input[name="additionalRoles"], input[name="primaryRole"]').count(), 0, 'Owner edit dialog has no role/scope/additional-role controls');
      await ownerDialog.getByRole('button', { name: 'انصراف', exact: true }).click();
      await ownerDialog.waitFor({ state: 'hidden' });

      // API negative matrix: Owner is never grantable even after a real independent approval;
      // strict validation and Owner protections reject with 400 and change nothing.
      const ownerList = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerToken });
      const ownerAccount = ownerList.json.items.find(item => item.username === 'owner.panel');
      assert.ok(ownerAccount, 'Owner account present');
      const ownerId = ownerAccount.id;
      const matrixAccount = ownerList.json.items.find(item => item.username === fx.MATRIX_FIXTURE.username);
      const invalidCases = [
        { label: 'create with owner primary role', method: 'POST', path: '/api/panel-accounts', body: { username: 'owner.forbidden', displayName: 'نام مالک ممنوع', primaryRole: 'owner' }, status: 400, error: OWNER_ROLE_FORBIDDEN },
        { label: 'create with owner additional role', method: 'POST', path: '/api/panel-accounts', body: { username: 'owner.forbidden2', displayName: 'نام', primaryRole: 'manager', additionalRoles: ['owner'] }, status: 400, error: OWNER_ADDITIONAL_FORBIDDEN },
        { label: 'create with Telegram numeric id', method: 'POST', path: '/api/panel-accounts', body: { username: 'tg.forbidden', displayName: 'نام', primaryRole: 'operator', telegramUserId: 4242 }, status: 400, error: INVALID_REQUEST },
        { label: 'create with access key field', method: 'POST', path: '/api/panel-accounts', body: { username: 'key.forbidden', displayName: 'نام', primaryRole: 'operator', accessKey: 'x' }, status: 400, error: INVALID_REQUEST },
        { label: 'update to owner primary role', method: 'PUT', path: `/api/panel-accounts/${matrixAccount.id}`, body: { primaryRole: 'owner', expectedVersion: 1 }, status: 400, error: OWNER_ROLE_FORBIDDEN },
        { label: 'update with owner additional role', method: 'PUT', path: `/api/panel-accounts/${matrixAccount.id}`, body: { additionalRoles: ['owner'], expectedVersion: 1 }, status: 400, error: OWNER_ADDITIONAL_FORBIDDEN },
        { label: 'update with positive group scope', method: 'PUT', path: `/api/panel-accounts/${matrixAccount.id}`, body: { groupScope: [1201], expectedVersion: 1 }, status: 400, error: INVALID_POSITIVE_GROUP },
        { label: 'Owner credential reset', method: 'POST', path: `/api/panel-accounts/${ownerId}/credential/reset`, body: { expectedVersion: 1 }, status: 400, error: OWNER_RESET_FORBIDDEN },
        { label: 'Owner role change', method: 'PUT', path: `/api/panel-accounts/${ownerId}`, body: { primaryRole: 'operator', expectedVersion: 1 }, status: 400, error: OWNER_PROTECTED },
        { label: 'Owner scope change', method: 'PUT', path: `/api/panel-accounts/${ownerId}`, body: { customerScope: ['12'], expectedVersion: 1 }, status: 400, error: OWNER_PROTECTED },
        { label: 'Owner disable', method: 'POST', path: `/api/panel-accounts/${ownerId}/disable`, body: { expectedVersion: 1 }, status: 400, error: OWNER_DISABLE_PROTECTED }
      ];
      for (const testCase of invalidCases) {
        const outcome = await fx.approvedPanelMutation(h, {
          baseUrl: host.baseUrl, requesterToken: ownerToken, approverToken: managerToken,
          method: testCase.method, path: testCase.path, body: testCase.body, label: testCase.label
        });
        assert.equal(outcome.retry.status, testCase.status, `${testCase.label}: rejected with ${testCase.status} (saw ${outcome.retry.status} ${outcome.retry.text.slice(0, 160)})`);
        assert.equal(outcome.retry.json.error, testCase.error, `${testCase.label}: exact server validation error`);
        const replay = await fx.retryPanelMutation(h, host.baseUrl, ownerToken, testCase.method, testCase.path, testCase.body, outcome.approval.id);
        assert.equal(replay.status, 403, `${testCase.label}: approval is single-use and cannot be replayed`);
      }
      const afterInvalid = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerToken });
      assert.equal(afterInvalid.json.items.length, baseline.accounts, 'invalid Owner/grant attempts created no panel account');
      const matrixAfter = afterInvalid.json.items.find(item => item.id === matrixAccount.id);
      assert.equal(matrixAfter.version, 1, 'matrix account unchanged after rejected updates');
      assert.deepEqual(matrixAfter.additionalRoles, ['manager', 'accountant']);
      assert.deepEqual(matrixAfter.customerScope, ['12']);
      assert.deepEqual(matrixAfter.groupScope, [-1201]);
      const ownerAfter = afterInvalid.json.items.find(item => item.id === ownerId);
      assert.equal(ownerAfter.primaryRole, 'owner');
      assert.equal(ownerAfter.active, true);
      assert.deepEqual(ownerAfter.additionalRoles, []);
      await assertNoSecretsForPage(page, allSecrets(), 'Owner S-16 owner-role-negative screen', ownerPanel.consoleEntries);
      record.ownerNeverGrantable = { uiDialogs: true, apiCases: invalidCases.length, ownerProtected: true };
    });

    await step('create-account-browser-inpanel-approval-no-self-approval-no-passkey', async () => {
      const page = ownerPanel.page;
      await page.getByRole('button', { name: 'حساب پنل جدید', exact: true }).click();
      const dialog = page.getByRole('dialog', { name: 'حساب پنل جدید', exact: true });
      await dialog.waitFor();
      await dialog.getByLabel('نام کاربری', { exact: true }).fill(fx.CREATED_ACCOUNT.username);
      await dialog.getByLabel('نام نمایشی', { exact: true }).fill(fx.CREATED_ACCOUNT.displayName);
      await dialog.getByLabel('نقش اصلی', { exact: true }).selectOption(fx.CREATED_ACCOUNT.primaryRole);
      await dialog.locator(`input[name="additionalRoles"][value="${fx.CREATED_ACCOUNT.additionalRoles[0]}"]`).check();
      const customers = dialog.getByLabel('دامنهٔ مشتریان (اختیاری)', { exact: true });
      const groups = dialog.getByLabel('دامنهٔ گروه‌ها (اختیاری)', { exact: true });
      await waitFor(async () => (await customers.locator('option').evaluateAll(options => options.map(option => option.value))).includes('12'), 'customer 12 scope option');
      await waitFor(async () => (await groups.locator('option').evaluateAll(options => options.map(option => option.value))).includes('-1201'), 'group -1201 scope option');
      await customers.selectOption(fx.CREATED_ACCOUNT.customerScope.map(String));
      await groups.selectOption(fx.CREATED_ACCOUNT.groupScope.map(String));
      await dialog.getByRole('button', { name: 'ایجاد حساب پنل', exact: true }).click();

      const challenge = await nextChallenge('POST', '/api/panel-accounts', 'create-account in-panel challenge');
      fx.assertInPanelChallenge({ status: 403, json: { error: 'x', approvalRequired: true, approval: challenge }, text: '' }, 'create-account challenge');
      assert.equal(challenge.action, 'ایجاد حساب پنل');
      const waiting = page.getByRole('dialog', { name: WAITING_TITLE, exact: true });
      await waiting.waitFor();
      assert.equal((await waiting.innerText()).includes('/approve'), false, 'waiting dialog shows no Telegram approval command');
      await waiting.getByText(PENDING_TEXT, { exact: true }).waitFor({ timeout: 15000 });
      const pendingPolls = trackerState.requests.filter(entry => entry.method === 'POST' && entry.path === '/api/panel-accounts' && entry.approval === challenge.id);
      assert.ok(pendingPolls.length >= 1, 'the UI retried with X-GoldSettle-Approval while pending');
      const firstCreate = trackerState.requests.find(entry => entry.method === 'POST' && entry.path === '/api/panel-accounts' && entry.approval === null);
      assert.ok(firstCreate, 'first create request had no approval header');
      assert.equal(firstCreate.postData, pendingPolls[0].postData, 'approval retry replays the identical body');

      // Negative approval matrix while the challenge is pending (real API, real sessions).
      const selfApprove = await h.apiApproveInPanel(host.baseUrl, ownerToken, challenge.id, {});
      assert.equal(selfApprove.status, 403, 'Owner requester cannot approve its own request (no self-approval)');
      assert.equal((await h.apiInbox(host.baseUrl, ownerToken)).status, 403, 'Owner session has no Manager approval inbox');
      const operatorSession = await h.apiLogin(host.baseUrl, { username: matrixCreds.username, password: matrixCreds.password, role: 'operator' });
      assert.equal(operatorSession.status, 200);
      sessionTokens.push(operatorSession.token);
      assert.equal((await h.apiApproveInPanel(host.baseUrl, operatorSession.token, challenge.id, {})).status, 403, 'Operator session cannot approve');
      assert.equal((await h.apiInbox(host.baseUrl, operatorSession.token)).status, 403, 'Operator session has no approval inbox');
      const accountantSession = await h.apiLogin(host.baseUrl, { username: matrixCreds.username, password: matrixCreds.password, role: 'accountant' });
      assert.equal(accountantSession.status, 200);
      sessionTokens.push(accountantSession.token);
      assert.equal((await h.apiApproveInPanel(host.baseUrl, accountantSession.token, challenge.id, {})).status, 403, 'Accountant session cannot approve');
      const supportSession = await h.apiLogin(host.baseUrl, logins.support);
      assert.equal(supportSession.status, 200);
      sessionTokens.push(supportSession.token);
      assert.equal((await h.apiApproveInPanel(host.baseUrl, supportSession.token, challenge.id, {})).status, 403, 'Support session cannot approve');
      assert.equal((await h.apiInbox(host.baseUrl, supportSession.token)).status, 403, 'Support session has no approval inbox');
      assert.equal((await h.apiApproveInPanel(host.baseUrl, manifest.ownerToken, challenge.id, {})).status, 403, 'legacy 64-char key is never accepted by the in-panel approval channel');
      assert.equal((await h.apiInbox(host.baseUrl, manifest.ownerToken)).status, 403, 'legacy 64-char key has no approval inbox (no fallback)');

      // Approve body must be exactly {} — no password, Passkey or WebAuthn field.
      for (const [field, value] of [['password', 'x'], ['passkey', 'x'], ['webauthn', 'x'], ['code', 'x']]) {
        const bad = await h.apiApproveInPanel(host.baseUrl, managerToken, challenge.id, { [field]: value });
        assert.equal(bad.status, 400, `approve body field «${field}» is rejected (no password/Passkey factor)`);
      }
      assert.equal((await h.apiApproveInPanel(host.baseUrl, managerToken, UNKNOWN_APPROVAL_ID, {})).status, 404, 'unknown approval id is 404');

      // Independent Manager (different account, second actor panel session, no Passkey) sees the
      // exact-shape inbox item and approves with {}.
      const inbox = await h.apiInbox(host.baseUrl, managerToken);
      assert.equal(inbox.status, 200, 'independent Manager session reads the in-panel inbox');
      const item = inbox.json.items.find(entry => entry.id === challenge.id);
      assert.ok(item, 'pending request listed for the independent Manager');
      fx.assertInboxItem(item, 'create-account inbox item');
      assert.equal(item.operation, 'ایجاد حساب پنل');
      assert.equal(item.requestedBy.role, 'owner');
      assert.equal(item.requestedBy.accountId, ownerAccountId, 'inbox requester is the Owner panel account');
      const approve = await h.apiApproveInPanel(host.baseUrl, managerToken, challenge.id, {});
      assert.equal(approve.status, 204, 'independent Manager second-actor approval accepted without Passkey');
      const secondApprove = await h.apiApproveInPanel(host.baseUrl, managerToken, challenge.id, {});
      assert.equal(secondApprove.status, 409, 'an already-approved/consumed challenge is 409 (single use)');

      // The Owner UI waiting dialog auto-continues after approval and shows the one-time temp password.
      const { dialog: tempDialog, password } = await readTempPasswordDialog(page);
      temp1 = password;
      assert.ok((await tempDialog.innerText()).includes(fx.CREATED_ACCOUNT.username), 'temporary-password dialog names the account username');
      assert.ok((await tempDialog.innerText()).includes(fx.CREATED_ACCOUNT.displayName), 'temporary-password dialog names the account display name');
      await closeTempPasswordDialog(page, tempDialog, temp1);
      await dialog.waitFor({ state: 'hidden' });
      await page.getByText(CREATE_NOTICE, { exact: true }).waitFor();
      const row = accountRow(page, fx.CREATED_ACCOUNT.username);
      await row.waitFor();
      assert.equal((await row.locator('td[data-l="نام نمایشی"]').innerText()).trim(), fx.CREATED_ACCOUNT.displayName);
      assert.equal((await row.locator('td[data-l="نقش اصلی"]').innerText()).trim(), 'مدیر');
      assert.equal((await row.locator('td[data-l="نقش‌های اضافه"]').innerText()).trim(), 'اپراتور');
      assert.equal((await row.locator('td[data-l="دامنهٔ مشتریان"]').innerText()).trim(), '12');
      assert.equal((await row.locator('td[data-l="دامنهٔ گروه‌ها"]').innerText()).trim(), '-1201');
      assert.equal((await row.locator('td[data-l="وضعیت"]').innerText()).trim(), 'فعال');
      assert.equal((await row.locator('td[data-l="وضعیت گذرواژه"]').innerText()).trim(), CRED_TEMP);

      const posts = trackerState.requests.filter(entry => entry.method === 'POST' && entry.path === '/api/panel-accounts');
      assert.equal(posts[0].approval, null, 'first create request had no approval header');
      assert.equal(posts[0].postData, posts.at(-1).postData, 'approval retry replays the identical body');
      assert.deepEqual(JSON.parse(posts[0].postData), FIXTURE_CREATE_BODY);
      assert.equal(posts.at(-1).approval, challenge.id, 'approved retry carried X-GoldSettle-Approval');
      const createdResponse = trackerState.responses.filter(entry => entry.method === 'POST' && entry.path === '/api/panel-accounts' && entry.status === 201).at(-1);
      assert.ok(createdResponse && createdResponse.body, '201 created response recorded');
      assert.equal(createdResponse.body.temporaryPassword, temp1);
      assert.equal(createdResponse.body.account.mustChangePassword, true);
      assert.equal(JSON.stringify(createdResponse.body).split(temp1).length - 1, 1, 'create response carries the temporary password once only');
      assert.equal(/"(hash|salt|accessKey|telegramUserId|configSource)"\s*:/i.test(JSON.stringify(createdResponse.body)), false, 'create response exposes no hash/key/Telegram fields');

      const list = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerToken });
      const created = list.json.items.find(entry => entry.username === fx.CREATED_ACCOUNT.username);
      assert.ok(created, 'created panel account is persisted and listed from PostgreSQL');
      createdAccountId = created.id;
      assert.deepEqual(Object.keys(created).sort(), [...fx.ACCOUNT_VIEW_KEYS].sort());
      assert.equal(created.primaryRole, fx.CREATED_ACCOUNT.primaryRole);
      assert.deepEqual(created.additionalRoles, fx.CREATED_ACCOUNT.additionalRoles);
      assert.deepEqual(created.customerScope, fx.CREATED_ACCOUNT.customerScope);
      assert.deepEqual(created.groupScope, fx.CREATED_ACCOUNT.groupScope);
      assert.equal(created.active, true);
      assert.equal(created.hasCredential, true);
      assert.equal(created.mustChangePassword, true);
      assert.equal(created.version, 1);
      assert.equal(list.json.items.length, baseline.accounts + 1);
      await assertNoSecretsInPanel(ownerPanel, sessionTokens, passwords, 'Owner S-16 after create');
      assert.equal(tempSecrets.some(secret => trackerState.requests.some(entry => (entry.postData || '').includes(secret))), false,
        'temporary password is never sent in a request body');
      cleanPanel(ownerPanel, { challenge403: [{ method: 'POST', path: '/api/panel-accounts' }] });
      await ownerPanel.context.close();
      panels.splice(panels.indexOf(ownerPanel), 1);
      record.created = { username: created.username, version: created.version, tempPasswordOnce: true, noSelfApproval: true, noPasskey: true };
    });

    await step('independent-manager-negative-reject-and-changed-body', async () => {
      // Reject flow (no state change): non-Manager/requester reject 403; Manager reject 204;
      // approval after reject 409; retry with rejected id 403.
      const rejectBody = { displayName: fx.CREATED_ACCOUNT.rejectedDisplayName, expectedVersion: 1 };
      const rejected = await fx.challengePanelMutation(h, host.baseUrl, ownerToken, 'PUT', `/api/panel-accounts/${createdAccountId}`, rejectBody, 'reject-flow challenge');
      assert.equal(rejected.approval.action, 'ویرایش حساب پنل');
      const operatorLogin = await h.apiLogin(host.baseUrl, { username: matrixCreds.username, password: matrixCreds.password, role: 'operator' });
      assert.equal(operatorLogin.status, 200);
      sessionTokens.push(operatorLogin.token);
      assert.equal((await h.apiRejectInPanel(host.baseUrl, operatorLogin.token, rejected.approval.id, { reason: 'x' })).status, 403, 'Operator cannot reject');
      assert.equal((await h.apiRejectInPanel(host.baseUrl, ownerToken, rejected.approval.id, { reason: 'x' })).status, 403, 'requester cannot reject/approve its own approval');
      assert.equal((await h.apiRejectInPanel(host.baseUrl, manifest.ownerToken, rejected.approval.id, { reason: 'x' })).status, 403, 'legacy key cannot reject');
      assert.equal((await h.apiRejectInPanel(host.baseUrl, managerToken, rejected.approval.id, { reason: 123 })).status, 400, 'non-string reject reason is 400');
      assert.equal((await h.apiRejectInPanel(host.baseUrl, managerToken, rejected.approval.id, { command: '/approve x' })).status, 400, 'unknown reject field is 400');
      const reject = await h.apiRejectInPanel(host.baseUrl, managerToken, rejected.approval.id, { reason: 'رد آزمایشی AUTH-07' });
      assert.equal(reject.status, 204, 'independent Manager rejects the pending request');
      assert.equal((await h.apiApproveInPanel(host.baseUrl, managerToken, rejected.approval.id, {})).status, 409, 'rejected challenge can no longer be approved');
      assert.equal((await fx.retryPanelMutation(h, host.baseUrl, ownerToken, 'PUT', `/api/panel-accounts/${createdAccountId}`, rejectBody, rejected.approval.id)).status, 403, 'rejected request cannot execute on retry');
      const afterReject = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerToken });
      const afterRejectAccount = afterReject.json.items.find(item => item.id === createdAccountId);
      assert.equal(afterRejectAccount.displayName, fx.CREATED_ACCOUNT.displayName, 'reject left the account unchanged');
      assert.equal(afterRejectAccount.version, 1, 'reject left the account version unchanged');
      const inboxAfterReject = await h.apiInbox(host.baseUrl, managerToken);
      assert.equal(inboxAfterReject.json.items.some(entry => entry.id === rejected.approval.id), false, 'rejected request removed from inbox');

      // Changed-body flow (first real edit, version 1 -> 2): approved challenge is bound to the
      // exact method/path/body digest; a different body fails 403, the identical body executes
      // once, and replaying the consumed approval fails 403.
      const editBody = { displayName: fx.CREATED_ACCOUNT.changedDisplayName, expectedVersion: 1 };
      const edited = await fx.challengePanelMutation(h, host.baseUrl, ownerToken, 'PUT', `/api/panel-accounts/${createdAccountId}`, editBody, 'edit challenge');
      assert.equal((await h.apiApproveInPanel(host.baseUrl, managerToken, edited.approval.id, {})).status, 204, 'independent Manager approves the edit');
      const wrongBody = { displayName: fx.CREATED_ACCOUNT.wrongBodyDisplayName, expectedVersion: 1 };
      const changedAttempt = await fx.retryPanelMutation(h, host.baseUrl, ownerToken, 'PUT', `/api/panel-accounts/${createdAccountId}`, wrongBody, edited.approval.id);
      assert.equal(changedAttempt.status, 403, 'approval is bound to the exact body (changed body 403)');
      const exactRetry = await fx.retryPanelMutation(h, host.baseUrl, ownerToken, 'PUT', `/api/panel-accounts/${createdAccountId}`, editBody, edited.approval.id);
      assert.equal(exactRetry.status, 200, 'exact-intent retry with the approved body executes once');
      assert.equal(exactRetry.json.account.displayName, fx.CREATED_ACCOUNT.changedDisplayName);
      assert.equal(exactRetry.json.account.version, 2);
      const replay = await fx.retryPanelMutation(h, host.baseUrl, ownerToken, 'PUT', `/api/panel-accounts/${createdAccountId}`, editBody, edited.approval.id);
      assert.equal(replay.status, 403, 'consumed approval cannot be replayed');
      const listNow = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerToken });
      const editedRow = listNow.json.items.find(item => item.id === createdAccountId);
      assert.equal(editedRow.displayName, fx.CREATED_ACCOUNT.changedDisplayName, 'only the exact approved body applied (no wrong-body change)');
      assert.equal(editedRow.version, 2);
      record.negativeApproval = { reject: true, changedBody403: true, exactOnce: true, replay403: true };
    });

    await step('manager-sensitive-self-approval-denied-second-actor-approved', async () => {
      // A Manager-role session initiates a real Manager sensitive operation (queue warning
      // settings): the requester account cannot approve its own challenge (any session), cannot
      // see it in its own inbox, and an independent Manager account approves it without Passkey.
      const managerLogin = await h.apiLogin(host.baseUrl, { username: matrixCreds.username, password: matrixCreds.password, role: 'manager' });
      assert.equal(managerLogin.status, 200);
      sessionTokens.push(managerLogin.token);
      const mgr = managerLogin.token;
      const preview = await h.apiRequest(host.baseUrl, '/api/review/queue/settings/preview', { token: mgr, method: 'POST', body: { warningMinutes: 7, expectedVersion: 0 } });
      assert.equal(preview.status, 200, 'Manager-role session previews the queue-warning setting');
      assert.equal(preview.json.warningMinutes, 7);
      assert.match(preview.json.preview, /^[0-9a-f-]{36}$/);
      const confirmBody = { preview: preview.json.preview };
      const challenged = await fx.challengePanelMutation(h, host.baseUrl, mgr, 'POST', '/api/review/queue/settings/confirm', confirmBody, 'queue-warning confirm challenge');
      assert.equal(challenged.approval.action, 'ثبت مدت هشدار عدم فعالیت صف');
      // self-approval: same account/session -> 403; same account other role session -> 403
      assert.equal((await h.apiApproveInPanel(host.baseUrl, mgr, challenged.approval.id, {})).status, 403, 'Manager requester cannot approve its own request (self-approval denied)');
      const sameAccountAccountant = await h.apiLogin(host.baseUrl, { username: matrixCreds.username, password: matrixCreds.password, role: 'accountant' });
      assert.equal(sameAccountAccountant.status, 200);
      sessionTokens.push(sameAccountAccountant.token);
      assert.equal((await h.apiApproveInPanel(host.baseUrl, sameAccountAccountant.token, challenged.approval.id, {})).status, 403, 'same account any other session cannot approve (no self-approval)');
      const sameAccountOperator = await h.apiLogin(host.baseUrl, { username: matrixCreds.username, password: matrixCreds.password, role: 'operator' });
      assert.equal(sameAccountOperator.status, 200);
      sessionTokens.push(sameAccountOperator.token);
      assert.equal((await h.apiApproveInPanel(host.baseUrl, sameAccountOperator.token, challenged.approval.id, {})).status, 403, 'same account Operator role cannot approve');
      assert.equal((await h.apiApproveInPanel(host.baseUrl, ownerToken, challenged.approval.id, {})).status, 403, 'Owner session is not a Manager approver');
      // own inbox never lists the own-account request (no self-approval visibility)
      const ownInbox = await h.apiInbox(host.baseUrl, mgr);
      assert.equal(ownInbox.status, 200);
      assert.equal(ownInbox.json.items.some(entry => entry.id === challenged.approval.id), false, 'requester account inbox never lists its own request');
      // independent Manager (fixture manager.panel) approves with {} (no Passkey) and the
      // Manager requester completes the exact-intent retry once.
      const independentInbox = await h.apiInbox(host.baseUrl, managerToken);
      assert.equal(independentInbox.status, 200);
      const item = independentInbox.json.items.find(entry => entry.id === challenged.approval.id);
      assert.ok(item, 'independent Manager account sees the pending request');
      fx.assertInboxItem(item, 'queue-warning inbox item');
      assert.equal(item.requestedBy.role, 'manager');
      assert.notEqual(item.requestedBy.accountId, ownerAccountId, 'requester is the Manager account, not the Owner');
      const approve = await h.apiApproveInPanel(host.baseUrl, managerToken, challenged.approval.id, {});
      assert.equal(approve.status, 204, 'independent Manager second-actor approval accepted without Passkey');
      const retry = await fx.retryPanelMutation(h, host.baseUrl, mgr, 'POST', '/api/review/queue/settings/confirm', confirmBody, challenged.approval.id);
      assert.equal(retry.status, 200, 'exact-intent retry executes once after independent approval');
      const settings = await h.apiRequest(host.baseUrl, '/api/review/queue/settings', { token: mgr });
      assert.equal(settings.status, 200);
      assert.equal(settings.json.warningMinutes, 7, 'approved sensitive setting applied once');
      assert.equal(settings.json.version, 1);
      const replay = await fx.retryPanelMutation(h, host.baseUrl, mgr, 'POST', '/api/review/queue/settings/confirm', confirmBody, challenged.approval.id);
      assert.equal(replay.status, 403, 'consumed approval cannot execute twice');
      record.managerSelfApproval = { self403: true, ownInboxHidden: true, independentApproved: true, appliedOnce: true };
    });

    await step('created-account-browser-forced-change-additional-role-and-scope', async () => {
      createdPanel = await openLogin(browser, env);
      panels.push(createdPanel);
      const page = createdPanel.page;
      const consoleEntries = createdPanel.consoleEntries;
      const attempt = await submitLogin(page, { username: fx.CREATED_ACCOUNT.username, password: temp1, role: 'manager' });
      assert.equal(attempt.status, 200, 'temporary-password login succeeds in the real browser');
      assert.equal(attempt.body.mustChangePassword, true, 'forced password change required');
      assert.equal(attempt.body.role, 'manager');
      assert.match(attempt.body.sessionToken || '', /^gsps_[0-9a-f]{64}$/);
      assert.equal(attempt.raw.includes(temp1), false, 'login response never echoes the temporary password');
      sessionTokens.push(attempt.body.sessionToken);
      const forcedToken = attempt.body.sessionToken;
      await page.getByRole('heading', { name: TITLE_FORCED, level: 1, exact: true }).waitFor();
      assert.equal(await page.locator('.rail-shell').count(), 0, 'no panel data before the forced change');
      await assertNoSecretsForPage(page, [temp1, forcedToken], 'forced-change screen', consoleEntries);

      // Wrong current password: generic 401, session kept, still on the forced-change screen.
      await page.getByLabel('گذرواژهٔ فعلی', { exact: true }).fill('AUTH07-Synthetic-Wrong-Current-0z');
      await page.getByLabel('گذرواژهٔ جدید', { exact: true }).fill(fx.CREATED_ACCOUNT.password);
      await page.getByLabel('تکرار گذرواژهٔ جدید', { exact: true }).fill(fx.CREATED_ACCOUNT.password);
      const wrong = await clickAndWait(page, '/api/auth/password/change', 'POST', () => page.getByRole('button', { name: 'ذخیرهٔ گذرواژه', exact: true }).click());
      assert.equal(wrong.status, 401, 'wrong current password returns generic 401');
      assert.equal(wrong.body.error, WRONG_ERROR);
      await page.locator('.login-card .error[role="alert"]').waitFor();
      assert.equal((await page.locator('.login-card .error[role="alert"]').textContent()).trim(), WRONG_ERROR);
      assert.equal(await page.getByRole('heading', { name: TITLE_FORCED, level: 1, exact: true }).isVisible(), true);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: forcedToken })).status, 403, 'forced-change gate still blocks panel data');
      claimFailedResponses(createdPanel, entry => entry.method === 'POST' && entry.path === '/api/auth/password/change' && entry.status === 401 && entry.hasAuth,
        'browser wrong-current-password 401', 1);

      // Correct forced change: gate lifts, Manager shell loads with the same session.
      await page.getByLabel('گذرواژهٔ فعلی', { exact: true }).fill(temp1);
      await page.getByLabel('گذرواژهٔ جدید', { exact: true }).fill(fx.CREATED_ACCOUNT.password);
      await page.getByLabel('تکرار گذرواژهٔ جدید', { exact: true }).fill(fx.CREATED_ACCOUNT.password);
      const changed = await clickAndWait(page, '/api/auth/password/change', 'POST', () => page.getByRole('button', { name: 'ذخیرهٔ گذرواژه', exact: true }).click());
      assert.equal(changed.status, 200, 'forced password change succeeds');
      assert.equal(changed.body.mustChangePassword, false);
      assert.equal(changed.raw.includes(temp1) || changed.raw.includes(fx.CREATED_ACCOUNT.password), false, 'password change response echoes no password');
      await page.getByRole('heading', { name: 'داشبورد تسویه', level: 2, exact: true }).waitFor();
      assert.equal(await page.locator('.rail-shell').count(), 0, 'manager branch keeps the plain shell');
      assert.equal(await page.locator('.role-chip').count(), 1);
      assert.equal((await page.locator('.role-chip').first().textContent()).trim(), 'مدیر');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: forcedToken })).status, 200, 'forced-change gate lifted for the current session');
      await assertNoSecretsInPanel(createdPanel, sessionTokens, passwords, 'manager shell after forced change');

      // Old temp password rejected; new password logs in with primary Manager role + explicit scope.
      assert.equal((await h.apiLogin(host.baseUrl, { username: fx.CREATED_ACCOUNT.username, password: temp1, role: 'manager' })).status, 401, 'old temp password rejected immediately');
      const newManager = await h.apiLogin(host.baseUrl, { username: fx.CREATED_ACCOUNT.username, password: fx.CREATED_ACCOUNT.password, role: 'manager' });
      assert.equal(newManager.status, 200, 'new password logs in as Manager');
      assert.equal(newManager.json.mustChangePassword, false);
      sessionTokens.push(newManager.token);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/policies?customer=12&due=2026-01-15', { token: newManager.token })).status, 200, 'Manager explicit customer scope 12 allowed');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/policies?customer=21&due=2026-01-15', { token: newManager.token })).status, 403, 'Manager customer 21 denied');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/manager-reports', { token: newManager.token })).status, 200, 'scoped Manager reaches manager reports');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: newManager.token })).status, 403, 'Manager is never Owner');
      // Additional non-Owner role Operator: own role only, explicit group scope.
      const newOperator = await h.apiLogin(host.baseUrl, { username: fx.CREATED_ACCOUNT.username, password: fx.CREATED_ACCOUNT.password, role: 'operator' });
      assert.equal(newOperator.status, 200, 'additional non-Owner role Operator logs in');
      assert.equal(newOperator.json.role, 'operator');
      sessionTokens.push(newOperator.token);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/groups/-1201/members', { token: newOperator.token })).status, 200, 'Operator explicit group scope -1201 allowed');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/groups/-9999/members', { token: newOperator.token })).status, 403, 'Operator group outside scope denied');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/policies?customer=12&due=2026-01-15', { token: newOperator.token })).status, 200, 'Operator bound customer 12 allowed');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/policies?customer=21&due=2026-01-15', { token: newOperator.token })).status, 403, 'Operator customer 21 denied');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/manager-reports', { token: newOperator.token })).status, 403, 'Operator session is not elevated by the account additional roles');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: newOperator.token })).status, 403, 'Operator session cannot manage panel accounts');
      for (const unassigned of ['accountant', 'support', 'owner']) {
        const bad = await h.apiLogin(host.baseUrl, { username: fx.CREATED_ACCOUNT.username, password: fx.CREATED_ACCOUNT.password, role: unassigned });
        assert.equal(bad.status, 401, `unassigned ${unassigned} role is rejected for the created account`);
        assert.equal(bad.json.error, WRONG_ERROR);
      }
      cleanPanel(createdPanel);
      record.createdAccountBrowser = { forcedChange: true, primary: 'manager', additional: 'operator', scopeEnforced: true };
    });

    await step('immediate-revocation-edit-reset-disable-enable-browser-notices', async () => {
      const page = createdPanel.page;
      assert.equal(await page.getByRole('heading', { name: 'داشبورد تسویه', level: 2, exact: true }).isVisible(), true, 'created-account browser panel is still logged in');
      const preManager = await h.apiLogin(host.baseUrl, { username: fx.CREATED_ACCOUNT.username, password: fx.CREATED_ACCOUNT.password, role: 'manager' });
      assert.equal(preManager.status, 200);
      sessionTokens.push(preManager.token);
      const preOperator = await h.apiLogin(host.baseUrl, { username: fx.CREATED_ACCOUNT.username, password: fx.CREATED_ACCOUNT.password, role: 'operator' });
      assert.equal(preOperator.status, 200);
      sessionTokens.push(preOperator.token);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: preManager.token })).status, 200);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/groups/-1201/members', { token: preOperator.token })).status, 200);

      // Edit scope/role (version 2 -> 3): removed additional role and new customer scope.
      const editBody = { primaryRole: 'manager', additionalRoles: [], customerScope: ['21'], groupScope: [], expectedVersion: 2 };
      const edit = await fx.approvedPanelMutation(h, {
        baseUrl: host.baseUrl, requesterToken: ownerToken, approverToken: managerToken,
        method: 'PUT', path: `/api/panel-accounts/${createdAccountId}`, body: editBody, label: 'scope/role edit'
      });
      assert.equal(edit.retry.status, 200, 'approved scope/role edit succeeds');
      assert.equal(edit.retry.json.account.version, 3);
      assert.deepEqual(edit.retry.json.account.additionalRoles, []);
      assert.deepEqual(edit.retry.json.account.customerScope, ['21']);
      assert.deepEqual(edit.retry.json.account.groupScope, []);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: preManager.token })).status, 401, 'pre-edit Manager session revoked immediately');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: preOperator.token })).status, 401, 'pre-edit Operator session revoked immediately');
      assert.equal((await h.apiSession(host.baseUrl, preManager.token)).status, 401, 'revoked session invalid on session view');
      assert.equal((await h.apiLogin(host.baseUrl, { username: fx.CREATED_ACCOUNT.username, password: fx.CREATED_ACCOUNT.password, role: 'operator' })).status, 401, 'removed additional role Operator is 401');
      const postEdit = await h.apiLogin(host.baseUrl, { username: fx.CREATED_ACCOUNT.username, password: fx.CREATED_ACCOUNT.password, role: 'manager' });
      assert.equal(postEdit.status, 200, 'Manager login succeeds after edit');
      sessionTokens.push(postEdit.token);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/policies?customer=21&due=2026-01-15', { token: postEdit.token })).status, 200, 'new explicit customer scope 21 allowed');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/policies?customer=12&due=2026-01-15', { token: postEdit.token })).status, 403, 'old customer scope 12 denied');
      // Open browser panel: polled 401 -> login screen with the expiry notice.
      await page.getByRole('heading', { name: TITLE_LOGIN, level: 1, exact: true }).waitFor({ timeout: 20000 });
      await page.getByText(EXPIRED_NOTICE, { exact: true }).waitFor();
      claimFailedResponses(createdPanel, entry => entry.method === 'GET' && entry.path === '/api/state' && entry.status === 401 && entry.hasAuth,
        'browser poll 401 after edit revocation', 1);
      await assertNoSecretsForPage(page, allSecrets(), 'browser after edit revocation', createdPanel.consoleEntries);

      // Credential reset (version 3 -> 4): fresh one-time temp password, all prior sessions revoked.
      const reset = await fx.approvedPanelMutation(h, {
        baseUrl: host.baseUrl, requesterToken: ownerToken, approverToken: managerToken,
        method: 'POST', path: `/api/panel-accounts/${createdAccountId}/credential/reset`, body: { expectedVersion: 3 }, label: 'credential reset'
      });
      assert.equal(reset.retry.status, 200, 'approved credential reset succeeds');
      temp2 = reset.retry.json.temporaryPassword;
      assert.match(temp2, /^[A-Za-z0-9_-]{32}$/);
      assert.notEqual(temp2, temp1, 'reset issued a fresh temporary password');
      passwords.push(temp2);
      tempSecrets.push(temp2);
      assert.equal(reset.retry.json.account.mustChangePassword, true);
      assert.equal(reset.retry.json.account.version, 4);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: postEdit.token })).status, 401, 'pre-reset session revoked immediately');
      assert.equal((await h.apiLogin(host.baseUrl, { username: fx.CREATED_ACCOUNT.username, password: fx.CREATED_ACCOUNT.password, role: 'manager' })).status, 401, 'old password rejected after reset');
      const tempLogin = await h.apiLogin(host.baseUrl, { username: fx.CREATED_ACCOUNT.username, password: temp2, role: 'manager' });
      assert.equal(tempLogin.status, 200, 'temporary password logs in');
      assert.equal(tempLogin.json.mustChangePassword, true);
      sessionTokens.push(tempLogin.token);
      const gated = await h.apiRequest(host.baseUrl, '/api/state', { token: tempLogin.token });
      assert.equal(gated.status, 403, 'forced-change gate blocks panel data after reset');
      assert.equal(gated.json.passwordChangeRequired, true);

      // Browser: temp2 login -> forced change -> new personal password; the other temp session is revoked.
      const tempBrowserLogin = await submitLogin(page, { username: fx.CREATED_ACCOUNT.username, password: temp2, role: 'manager' });
      assert.equal(tempBrowserLogin.status, 200);
      assert.equal(tempBrowserLogin.body.mustChangePassword, true);
      sessionTokens.push(tempBrowserLogin.body.sessionToken);
      const browserResetToken = tempBrowserLogin.body.sessionToken;
      await page.getByRole('heading', { name: TITLE_FORCED, level: 1, exact: true }).waitFor();
      await page.getByLabel('گذرواژهٔ فعلی', { exact: true }).fill(temp2);
      await page.getByLabel('گذرواژهٔ جدید', { exact: true }).fill(fx.CREATED_ACCOUNT.resetPassword);
      await page.getByLabel('تکرار گذرواژهٔ جدید', { exact: true }).fill(fx.CREATED_ACCOUNT.resetPassword);
      const resetChange = await clickAndWait(page, '/api/auth/password/change', 'POST', () => page.getByRole('button', { name: 'ذخیرهٔ گذرواژه', exact: true }).click());
      assert.equal(resetChange.status, 200, 'forced change after reset succeeds in the browser');
      assert.equal(resetChange.body.mustChangePassword, false);
      await page.getByRole('heading', { name: 'داشبورد تسویه', level: 2, exact: true }).waitFor();
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: tempLogin.token })).status, 401, 'password change revokes the other session of the account');
      assert.equal((await h.apiLogin(host.baseUrl, { username: fx.CREATED_ACCOUNT.username, password: temp2, role: 'manager' })).status, 401, 'temporary password rejected after change');
      const afterReset = await h.apiLogin(host.baseUrl, { username: fx.CREATED_ACCOUNT.username, password: fx.CREATED_ACCOUNT.resetPassword, role: 'manager' });
      assert.equal(afterReset.status, 200, 'new personal password logs in');
      assert.equal(afterReset.json.mustChangePassword, false);
      sessionTokens.push(afterReset.token);
      await assertNoSecretsInPanel(createdPanel, sessionTokens, passwords, 'browser after reset forced change');

      // Disable (version 4 -> 5): immediate API + browser revocation; login rejected.
      const disable = await fx.approvedPanelMutation(h, {
        baseUrl: host.baseUrl, requesterToken: ownerToken, approverToken: managerToken,
        method: 'POST', path: `/api/panel-accounts/${createdAccountId}/disable`, body: { expectedVersion: 4 }, label: 'disable'
      });
      assert.equal(disable.retry.status, 200, 'approved disable succeeds');
      assert.equal(disable.retry.json.account.active, false);
      assert.equal(disable.retry.json.account.version, 5);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: browserResetToken })).status, 401, 'disabled account browser session is 401 immediately');
      assert.equal((await h.apiLogin(host.baseUrl, { username: fx.CREATED_ACCOUNT.username, password: fx.CREATED_ACCOUNT.resetPassword, role: 'manager' })).status, 401, 'disabled account cannot log in');
      await page.getByRole('heading', { name: TITLE_LOGIN, level: 1, exact: true }).waitFor({ timeout: 20000 });
      await page.getByText(EXPIRED_NOTICE, { exact: true }).waitFor();
      claimFailedResponses(createdPanel, entry => entry.method === 'GET' && entry.path === '/api/state' && entry.status === 401 && entry.hasAuth,
        'browser poll 401 after disable', 1);

      // Enable (version 5 -> 6): reactivation keeps the existing credential; no reset, no temp password.
      const enable = await fx.approvedPanelMutation(h, {
        baseUrl: host.baseUrl, requesterToken: ownerToken, approverToken: managerToken,
        method: 'POST', path: `/api/panel-accounts/${createdAccountId}/enable`, body: { expectedVersion: 5 }, label: 'enable'
      });
      assert.equal(enable.retry.status, 200, 'approved enable succeeds');
      assert.equal(enable.retry.json.account.active, true);
      assert.equal(enable.retry.json.account.mustChangePassword, false, 'reactivation does not clear/recreate a personal credential');
      assert.equal(enable.retry.json.account.version, 6);
      assert.equal('temporaryPassword' in enable.retry.json, false, 'enable returns no credential');
      const reEnabled = await h.apiLogin(host.baseUrl, { username: fx.CREATED_ACCOUNT.username, password: fx.CREATED_ACCOUNT.resetPassword, role: 'manager' });
      assert.equal(reEnabled.status, 200, 'reactivated account logs in with its existing personal password');
      assert.equal(reEnabled.json.mustChangePassword, false);
      sessionTokens.push(reEnabled.token);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: browserResetToken })).status, 401, 'pre-disable browser session remains revoked');
      cleanPanel(createdPanel, { unauthorized401: [{ method: 'GET', path: '/api/state' }, { method: 'GET', path: '/api/settlement-day' }] });
      record.revocation = { editImmediate: true, resetImmediate: true, disableImmediate: true, enableKeepsCredential: true, browserNotices: 3 };
    });

    let freshOwnerToken = null;
    let freshManagerToken = null;
    await step('restart-invalidates-sessions-and-pending-approvals', async () => {
      const page = createdPanel.page;
      const relogin = await submitLogin(page, { username: fx.CREATED_ACCOUNT.username, password: fx.CREATED_ACCOUNT.resetPassword, role: 'manager' });
      assert.equal(relogin.status, 200, 'reactivated account logs in through the browser');
      assert.equal(relogin.body.role, 'manager');
      sessionTokens.push(relogin.body.sessionToken);
      const browserToken = relogin.body.sessionToken;
      await page.getByRole('heading', { name: 'داشبورد تسویه', level: 2, exact: true }).waitFor();
      const ownerLogin = await h.apiLogin(host.baseUrl, logins.owner);
      assert.equal(ownerLogin.status, 200);
      sessionTokens.push(ownerLogin.token);
      const managerLogin = await h.apiLogin(host.baseUrl, logins.manager);
      assert.equal(managerLogin.status, 200);
      sessionTokens.push(managerLogin.token);
      const pendingBody = { displayName: fx.CREATED_ACCOUNT.restartDisplayName, expectedVersion: 6 };
      const pending = await fx.challengePanelMutation(h, host.baseUrl, ownerLogin.token, 'PUT', `/api/panel-accounts/${createdAccountId}`, pendingBody, 'pre-restart challenge');

      await host.stop();
      host = await h.startPolicyHost(env);
      hosts.push(host);
      assert.equal(host.ready, true, 'real host restarted against the same disposable PostgreSQL database');

      for (const [label, token] of [['Owner', ownerLogin.token], ['Manager', managerLogin.token], ['created account', browserToken]]) {
        assert.equal((await h.apiRequest(host.baseUrl, '/api/auth/session', { token })).status, 401, `${label}: pre-restart session invalid after restart`);
        assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token })).status, 401, `${label}: pre-restart session invalid on state after restart`);
      }
      await page.getByRole('heading', { name: TITLE_LOGIN, level: 1, exact: true }).waitFor({ timeout: 45000 });
      await page.getByText(EXPIRED_NOTICE, { exact: true }).waitFor();
      claimFailedResponses(createdPanel, entry => entry.method === 'GET' && entry.path === '/api/state' && entry.status === 401 && entry.hasAuth,
        'browser poll 401 after restart', 1);

      const freshOwner = await h.apiLogin(host.baseUrl, logins.owner);
      assert.equal(freshOwner.status, 200, 'Owner logs in again after restart');
      freshOwnerToken = freshOwner.token;
      sessionTokens.push(freshOwnerToken);
      const freshManager = await h.apiLogin(host.baseUrl, logins.manager);
      assert.equal(freshManager.status, 200, 'Manager logs in again after restart');
      freshManagerToken = freshManager.token;
      sessionTokens.push(freshManagerToken);

      // In-memory pending approval challenge does not survive restart: approve 404, retry 403.
      assert.equal((await h.apiApproveInPanel(host.baseUrl, freshManagerToken, pending.approval.id, {})).status, 404,
        'pending in-memory approval challenge is invalidated by restart (404)');
      const staleRetry = await fx.retryPanelMutation(h, host.baseUrl, freshOwnerToken, 'PUT', `/api/panel-accounts/${createdAccountId}`, pendingBody, pending.approval.id);
      assert.equal(staleRetry.status, 403, 'pre-restart approval id cannot authorize a mutation after restart');

      const list = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: freshOwnerToken });
      assert.equal(list.status, 200, 'panel accounts persisted across restart');
      assert.equal(list.json.items.length, baseline.accounts + 1, 'no extra account created by pre-restart pending/restart checks');
      const persisted = list.json.items.find(item => item.id === createdAccountId);
      assert.equal(persisted.displayName, fx.CREATED_ACCOUNT.changedDisplayName, 'rejected/restart-pending display edits never applied');
      assert.equal(persisted.primaryRole, 'manager');
      assert.deepEqual(persisted.additionalRoles, []);
      assert.deepEqual(persisted.customerScope, ['21']);
      assert.deepEqual(persisted.groupScope, []);
      assert.equal(persisted.active, true);
      assert.equal(persisted.hasCredential, true);
      assert.equal(persisted.mustChangePassword, false);
      assert.equal(persisted.version, 6);
      const matrixAfterRestart = list.json.items.find(item => item.username === fx.MATRIX_FIXTURE.username);
      assert.deepEqual(matrixAfterRestart.additionalRoles, ['manager', 'accountant']);
      assert.deepEqual(matrixAfterRestart.customerScope, ['12']);
      assert.deepEqual(matrixAfterRestart.groupScope, [-1201]);
      assert.equal(matrixAfterRestart.version, 1, 'matrix account untouched by the AUTH-07 matrix');
      const postRestartMatrix = await h.apiLogin(host.baseUrl, { username: matrixCreds.username, password: matrixCreds.password, role: 'operator' });
      assert.equal(postRestartMatrix.status, 200, 'matrix account logs in after restart');
      sessionTokens.push(postRestartMatrix.token);
      const postRestartCreated = await h.apiLogin(host.baseUrl, { username: fx.CREATED_ACCOUNT.username, password: fx.CREATED_ACCOUNT.resetPassword, role: 'manager' });
      assert.equal(postRestartCreated.status, 200, 'created account personal password persists across restart');
      sessionTokens.push(postRestartCreated.token);
      await assertNoSecretsForPage(page, allSecrets(), 'browser after restart', createdPanel.consoleEntries);
      cleanPanel(createdPanel, { unauthorized401: [{ method: 'GET', path: '/api/state' }, { method: 'GET', path: '/api/settlement-day' }] });
      await createdPanel.context.close();
      panels.splice(panels.indexOf(createdPanel), 1);
      createdPanel = null;
      record.restart = { sessionsInvalidated: true, pendingApprovalInvalidated: true, statePersisted: true, browserNotice: true };
    });

    await step('no-legacy-panel-key-fallback', async () => {
      const legacyKey = manifest.ownerToken;
      assert.match(legacyKey, /^a{64}$/, 'synthetic legacy 64-char fixture key');
      // Legacy 64-char key remains valid for the preserved legacy API routes until AUTH-08.
      const legacyState = await h.apiRequest(host.baseUrl, '/api/state', { token: legacyKey });
      assert.equal(legacyState.status, 200, 'legacy key API route preserved until AUTH-08');
      assert.equal(legacyState.json.role, 'owner');
      const legacyStaff = await h.apiRequest(host.baseUrl, '/api/staff', { token: legacyKey });
      assert.equal(legacyStaff.status, 200, 'legacy /api/staff preserved until AUTH-08');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: legacyKey })).status, 200, 'legacy Owner API read preserved until AUTH-08');
      // The new auth path never accepts or falls back to the legacy 64-char key.
      const asPassword = await h.apiLogin(host.baseUrl, { username: fx.MATRIX_FIXTURE.username, password: legacyKey, role: 'operator' });
      assert.equal(asPassword.status, 401, 'legacy 64-char key as password is rejected by /api/auth/login (no fallback)');
      assert.equal(asPassword.json.error, WRONG_ERROR);
      assert.equal(asPassword.json.sessionToken, undefined);
      for (const field of ['accessKey', 'key', 'token']) {
        const extra = await h.apiRequest(host.baseUrl, '/api/auth/login', {
          method: 'POST', body: { username: matrixCreds.username, password: matrixCreds.password, role: 'operator', [field]: legacyKey }
        });
        assert.equal(extra.status, 400, `legacy credential field ${field} is rejected by /api/auth/login (no fallback)`);
      }
      const sessionOnly = [
        ['GET', '/api/auth/session', undefined],
        ['POST', '/api/auth/logout', {}],
        ['POST', '/api/auth/password/change', { currentPassword: legacyKey, newPassword: 'AUTH07-Synthetic-Noop-1a' }]
      ];
      for (const [method, apiPath, body] of sessionOnly) {
        const probe = await h.apiRequest(host.baseUrl, apiPath, { token: legacyKey, method, body });
        assert.equal(probe.status, 401, `${method} ${apiPath} accepts only in-memory panel sessions, never a legacy key`);
      }
      assert.equal((await h.apiInbox(host.baseUrl, legacyKey)).status, 403, 'legacy key is rejected by the in-panel approval inbox');
      assert.equal((await h.apiApproveInPanel(host.baseUrl, legacyKey, UNKNOWN_APPROVAL_ID, {})).status, 403, 'legacy key is rejected by the in-panel approve route');
      assert.equal((await h.apiRejectInPanel(host.baseUrl, legacyKey, UNKNOWN_APPROVAL_ID, { reason: 'x' })).status, 403, 'legacy key is rejected by the in-panel reject route');
      // A session-prefixed token resolves only in the in-memory registry (no legacy fallback);
      // a legacy key dressed as a session token is an invalid session.
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: 'gsps_' + '0'.repeat(64) })).status, 401, 'unknown session token is 401 (no legacy fallback)');
      assert.equal((await h.apiSession(host.baseUrl, 'gsps_' + '0'.repeat(64))).status, 401, 'unknown session token rejected on session view');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: 'gsps_' + legacyKey })).status, 401, 'legacy key prefixed as a session token is still 401');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: freshOwnerToken })).status, 200, 'real in-memory session token reaches the panel');
      record.noLegacyFallback = { legacyPreserved: true, loginRejected401: true, sessionRoutes401: true, approvalChannel403: true };
    });

    await step('no-secret-in-dom-console-audit-or-host-logs', async () => {
      const list = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: freshOwnerToken });
      assert.equal(list.status, 200);
      for (const secret of allSecrets()) {
        if (!secret) continue;
        assert.equal(list.text.includes(secret), false, 'panel-account list response contains no password/token/temp secret');
      }
      assert.equal(/"(password|hash|salt|sessionToken|accessKey|telegramUserId|configSource)"\s*:/i.test(list.text), false, 'panel-account list exposes no secret fields');
      const state = await h.apiRequest(host.baseUrl, '/api/state', { token: freshOwnerToken });
      assert.equal(state.status, 200);
      for (const secret of allSecrets()) {
        if (!secret) continue;
        assert.equal(state.text.includes(secret), false, 'GET /api/state contains no password/token/temp secret');
      }
      const activity = state.json.state.activity ?? [];
      const panelRows = activity.filter(item => String(item.kind).startsWith('panel_account_') || item.kind === 'panel_password_changed');
      const panelRowsText = JSON.stringify(panelRows);
      for (const kind of ['panel_account_created', 'panel_account_updated', 'panel_account_credential_reset', 'panel_account_disabled', 'panel_account_enabled', 'panel_password_changed']) {
        assert.match(panelRowsText, new RegExp(kind), `audit contains ${kind}`);
      }
      for (const secret of allSecrets()) {
        if (!secret) continue;
        assert.equal(panelRowsText.includes(secret), false, 'panel account/password audit rows contain no secret');
      }
      assert.equal(/"password"\s*:|temporaryPassword|[0-9a-f]{64}/i.test(panelRowsText), false, 'panel account/password audit rows contain no password/hash/key material');
      const approvalRows = activity.filter(item => item.kind === 'sensitive_approval');
      assert.ok(approvalRows.length > 0, 'audit contains independent approval rows');
      const approvalRowsText = JSON.stringify(approvalRows);
      for (const secret of allSecrets()) {
        if (!secret) continue;
        assert.equal(approvalRowsText.includes(secret), false, 'sensitive_approval audit rows contain no secret');
      }
      assert.equal(/\/approve|temporaryPassword|"password"|passkey|webauthn/i.test(approvalRowsText), false, 'sensitive_approval audit rows carry no command/password/Passkey secret');
      assert.equal(/code=[0-9a-f]{32}/i.test(approvalRowsText), false, 'sensitive_approval audit rows carry no Telegram approval code');
      assert.match(approvalRowsText, /outcome=(approved|rejected|consumed)/, 'audit records the real approval decisions');
      // Host logs (both host instances so far) never contain any secret; re-scanned after final step too.
      const hostLogText = hosts.map(entry => `${entry.output.stdout}\n${entry.output.stderr}`).join('\n');
      assert.equal(/gsps_[0-9a-f]{64}/.test(hostLogText), false, 'host logs never contain a session token');
      for (const secret of allSecrets()) {
        if (!secret) continue;
        assert.equal(hostLogText.includes(secret), false, 'host logs never contain a password/temporary password/token');
      }
      assert.equal(/temporaryPassword|"password"\s*:/i.test(hostLogText), false, 'host logs never contain plaintext credential payloads');
      record.secrets = { dom: true, console: true, storage: true, requestBodies: true, audit: true, hostLogs: true, panelAuditRows: panelRows.length, approvalAuditRows: approvalRows.length };
    });

    await step('preserved-customer-app-identity-business-telegram-and-counts', async () => {
      if (host) { await host.stop(); host = null; }
      // Real compiled panel on the same disposable PostgreSQL database + fixture config
      // (AppSimulationEnabled + AppAccounts enabled only in the non-policy fixture config).
      const server = await env.startServer();
      try {
        assert.equal(server.ready, true, `compiled panel not ready: ${server.output.stderr || server.output.stdout}`);
        const appMe = await h.apiRequest(server.baseUrl, '/api/customer-app/me', { token: manifest.appToken });
        assert.equal(appMe.status, 200, 'CustomerAppIdentity /api/customer-app/me preserved unchanged');
        assert.equal(/"(password|sessionToken|accessKey)"\s*:/i.test(appMe.text), false, 'customer-app identity exposes no panel secret');
        const legacyAppState = await h.apiRequest(server.baseUrl, '/api/state', { token: manifest.ownerToken });
        assert.equal(legacyAppState.status, 200, 'legacy Owner API still reads the business state on the compiled panel');
        assert.equal(legacyAppState.json.state.orders.length, baseline.orders, 'financial orders unchanged');
        assert.equal(legacyAppState.json.state.entries.length, baseline.entries, 'financial entries unchanged');
        assert.equal(legacyAppState.json.state.messages.length, baseline.messages, 'business Telegram messages unchanged');
        assert.equal(legacyAppState.json.state.groups.length, baseline.groups, 'business Telegram groups unchanged');
        const legacyStaff = await h.apiRequest(server.baseUrl, '/api/staff', { token: manifest.ownerToken });
        assert.equal(legacyStaff.status, 200);
        assert.equal(legacyStaff.json.items.length, baseline.legacyStaff, 'legacy staff directory count unchanged');
        // Final host-log scan includes the compiled panel output.
        const allLogs = hosts.map(entry => `${entry.output.stdout}\n${entry.output.stderr}`).join('\n') +
          `\n${server.output.stdout}\n${server.output.stderr}`;
        assert.equal(/gsps_[0-9a-f]{64}/.test(allLogs), false, 'no session token in any host/compiled panel log');
        for (const secret of allSecrets()) {
          if (!secret) continue;
          assert.equal(allLogs.includes(secret), false, 'no password/temporary password/token in any host/compiled panel log');
        }
        assert.equal(server.output.stdout.includes(manifest.appToken), false, 'fixture app token never printed by the panel');
        record.preserved = { customerApp: 200, businessTelegram: true, legacyStaff: baseline.legacyStaff, counts: { orders: baseline.orders, entries: baseline.entries, messages: baseline.messages, groups: baseline.groups } };
      } finally {
        await server.stop().catch(() => {});
      }
    });

    record.steps = results;
    record.passed = results.filter(entry => entry.status === 'pass').length;
    record.total = results.length;
    const reportFile = h.writeReport(NAME, record);
    console.log(`REPORT ${reportFile}`);
    console.log(`${record.passed}/${record.total} steps passed`);
  } catch (error) {
    console.error(error.stack || error.message);
    try {
      if (ownerPanel) console.error('owner panel tail: ' + JSON.stringify(ownerPanel.failedResponses.slice(-10)));
      if (createdPanel) console.error('created panel tail: ' + JSON.stringify(createdPanel.failedResponses.slice(-10)));
      console.error('tracker tail: ' + JSON.stringify(trackerState.responses.slice(-6)));
    } catch { /* ignore */ }
    record.steps = results;
    record.passed = results.filter(entry => entry.status === 'pass').length;
    record.total = results.length;
    record.failure = error.message;
    try { console.log(`report: ${h.writeReport(NAME, record)}`); } catch { /* ignore */ }
    process.exitCode = 1;
  } finally {
    for (const panel of panels) { try { await panel.context.close(); } catch { /* ignore */ } }
    try { if (browser) await browser.close(); } catch { /* ignore */ }
    try { if (host) await host.stop(); } catch (error) { console.error(`host stop failed: ${error.message}`); }
    try { if (env) await env.cleanup(); } catch (error) { console.error(`cleanup failed: ${error.message}`); }
  }
})();
