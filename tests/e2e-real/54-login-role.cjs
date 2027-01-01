'use strict';
// AUTH-05 — E2E-AUTH05-1..5 S-17 login UI (L3-real):
// real Chromium → real compiled panel (loopback) → real API host → disposable PostgreSQL.
// Zero /api/** interception. First login screen shows exactly five authorized roles
// (مالک، مدیر، اپراتور، حسابدار، پشتیبان) as a single-select; username/password including Owner;
// one server-authorized role per session; no second role picker; no 64-character access-key
// field/fallback; forced one-time temporary-password change; logout for every role; no token or
// password in DOM/localStorage/sessionStorage/console; dark/mobile/RTL/no console errors.
// Synthetic fixture data only; no production DB or external provider.
//
// Script ID: 54 (next validated free ID after 53; 48/49/50 are occupied/reserved and not used).
const assert = require('node:assert/strict');
const h = require('./lib/harness.cjs');

const NAME = '54-login-role';
const TITLE = 'ورود به پنل';
const FORCED_TITLE = 'تغییر گذرواژه';
const USERNAME_LABEL = 'نام کاربری';
const PASSWORD_LABEL = 'گذرواژه';
const SUBMIT_LABEL = 'ورود';
const LOGOUT_LABEL = 'خروج از حساب';
const WRONG_ERROR = 'اطلاعات احراز هویت معتبر نیست یا نشست منقضی شده است.';
const SUPPORT_MESSAGE = 'نقش پشتیبان به صفحه‌های پنل دسترسی ندارد.';
const ROLE_ORDER = [
  { role: 'owner', label: 'مالک' },
  { role: 'manager', label: 'مدیر' },
  { role: 'operator', label: 'اپراتور' },
  { role: 'accountant', label: 'حسابدار' },
  { role: 'support', label: 'پشتیبان' }
];
const ROLE_LABELS = Object.freeze(Object.fromEntries(ROLE_ORDER.map(item => [item.role, item.label])));
const FORCED_NEW_PASSWORD = 'AUTH05-Synthetic-New-Pass-7g';
const FORCED_WRONG_CURRENT = 'Synthetic-Wrong-Current-Pass-0z';
const FORBIDDEN_LOGIN_TEXT = ['کلید دسترسی', '۶۴ نویسه', 'demo', 'mock', 'accessKey', 'panel-token'];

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

async function waitFor(predicate, label, timeout = 30000) {
  const deadline = Date.now() + timeout;
  while (Date.now() < deadline) {
    const value = await predicate();
    if (value) return value;
    await new Promise(resolve => setTimeout(resolve, 150));
  }
  throw new Error(`timed out waiting for ${label}`);
}

function watchConsole(page) {
  const entries = [];
  page.on('console', message => entries.push({ type: message.type(), text: message.text() }));
  return entries;
}

async function assertNoSecrets(page, secrets, label, consoleEntries = []) {
  const snapshot = await page.evaluate(() => {
    const storage = [];
    try {
      for (let i = 0; i < localStorage.length; i++) {
        const key = localStorage.key(i);
        storage.push(`local:${key}=${localStorage.getItem(key)}`);
      }
    } catch { /* storage unavailable */ }
    try {
      for (let i = 0; i < sessionStorage.length; i++) {
        const key = sessionStorage.key(i);
        storage.push(`session:${key}=${sessionStorage.getItem(key)}`);
      }
    } catch { /* storage unavailable */ }
    return {
      html: document.documentElement.outerHTML,
      text: document.body ? document.body.innerText : '',
      storage
    };
  });
  for (const raw of secrets) {
    const secret = String(raw || '');
    if (!secret) continue;
    assert.equal(snapshot.html.includes(secret), false, `${label}: DOM HTML must not contain a secret`);
    assert.equal(snapshot.text.includes(secret), false, `${label}: DOM text must not contain a secret`);
    assert.equal(snapshot.storage.some(entry => entry.includes(secret)), false, `${label}: web storage must not contain a secret`);
    assert.equal(consoleEntries.some(entry => entry.text.includes(secret)), false, `${label}: console must not contain a secret`);
  }
}

async function openLogin(browser, baseUrl, options = {}) {
  const panel = await h.openPanel(browser, baseUrl, options);
  await panel.page.goto(baseUrl + '/');
  await h.waitForLogin(panel.page);
  await panel.page.getByRole('heading', { name: TITLE, level: 1, exact: true }).waitFor();
  return panel;
}

async function submitLogin(page, credentials) {
  const roleLabel = ROLE_LABELS[credentials.role] || credentials.role;
  await page.getByLabel(USERNAME_LABEL, { exact: true }).fill(credentials.username);
  await page.getByLabel(PASSWORD_LABEL, { exact: true }).fill(credentials.password);
  await page.getByRole('radio', { name: roleLabel, exact: true }).check();
  const pending = page.waitForResponse(response => {
    try { return new URL(response.url()).pathname === '/api/auth/login' && response.request().method() === 'POST'; }
    catch { return false; }
  });
  await page.getByRole('button', { name: SUBMIT_LABEL, exact: true }).click();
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
  await page.getByRole('button', { name: LOGOUT_LABEL, exact: true }).click();
  const response = await pending;
  await page.getByLabel(USERNAME_LABEL, { exact: true }).waitFor();
  return response;
}

function claimFailedResponses(panel, predicate, label, minimum = 1) {
  const matched = panel.failedResponses.filter(predicate);
  assert.ok(matched.length >= minimum, `${label}: expected at least ${minimum} recorded response(s), found ${matched.length}`);
  panel.failedResponses = panel.failedResponses.filter(entry => !matched.includes(entry));
  return matched;
}

function apiLogin(server, credentials) {
  return h.apiRequest(server.baseUrl, '/api/auth/login', {
    method: 'POST',
    body: { username: credentials.username, password: credentials.password, role: credentials.role }
  });
}

async function assertNoSecondRolePicker(page, label) {
  assert.equal(await page.locator('.role-grid').count(), 0, `${label}: no second role picker grid`);
  assert.equal(await page.locator('input[type="radio"], input[name="role"], select[name="role"]').count(), 0,
    `${label}: no second role picker control`);
}

(async () => {
  let env;
  let server;
  let browser;
  const record = { scenario: 'E2E-AUTH05-1..5', task: 'AUTH-05', steps: [] };
  try {
    env = await h.createEnvironment();
    browser = await h.launch();
    const manifest = env.manifest;
    const panelLogins = manifest.panelLogins;
    assert.ok(panelLogins && panelLogins.owner && panelLogins.manager && panelLogins.operator &&
      panelLogins.accountant && panelLogins.support && panelLogins.tempOperator,
      'fixture must expose the synthetic username/password panel accounts');
    for (const item of ROLE_ORDER) {
      assert.equal(panelLogins[item.role].role, item.role, `fixture panel login role for ${item.role}`);
      assert.equal(typeof panelLogins[item.role].username, 'string');
      assert.equal(typeof panelLogins[item.role].password, 'string');
      assert.equal(panelLogins[item.role].mustChangePassword, false);
    }
    assert.equal(panelLogins.tempOperator.mustChangePassword, true, 'fixture temp operator forces a password change');
    record.fixture = {
      panelPort: manifest.panelPort,
      database: manifest.database,
      scriptId: 54,
      panelAccounts: Object.keys(panelLogins)
    };

    await step('static-zero-api-interception', async () => {
      const hits = h.scanForApiRouteInterception();
      assert.deepEqual(hits, [], `tests/e2e-real must not register page.route for /api/: ${hits.join('; ')}`);
      record.staticInterceptionHits = hits.length;
    });

    await step('start-real-panel-and-preserve-existing-auth', async () => {
      server = await env.startServer();
      assert.equal(server.ready, true, `panel not ready: ${server.output.stderr || server.output.stdout}`);
      assert.match(server.output.stdout, new RegExp(`GoldSettle panel: http://127\\.0\\.0\\.1:${env.port}`));
      // Existing legacy access-key path remains valid for direct API clients until AUTH-08.
      const ownerLegacy = await h.apiRequest(server.baseUrl, '/api/state', { token: manifest.ownerToken });
      assert.equal(ownerLegacy.status, 200, 'legacy owner API key still reaches the real panel');
      assert.equal(ownerLegacy.json.role, 'owner');
      assert.ok(ownerLegacy.json.state.groups.length > 0, 'owner legacy API reads PG state');
      // Customer-app service identity is preserved.
      const appMe = await h.apiRequest(server.baseUrl, '/api/customer-app/me', { token: manifest.appToken });
      assert.equal(appMe.status, 200, 'CustomerAppIdentity /api/customer-app/me still authenticates');
      // The new login endpoint never accepts the legacy 64-character key as a password.
      const legacyAsPassword = await apiLogin(server, {
        username: panelLogins.owner.username,
        password: manifest.ownerToken,
        role: 'owner'
      });
      assert.equal(legacyAsPassword.status, 401, 'legacy 64-char key as password is rejected by /api/auth/login');
      assert.equal(legacyAsPassword.json.error, WRONG_ERROR);
      assert.equal(legacyAsPassword.json.sessionToken, undefined);
      record.preservation = { legacyApi: ownerLegacy.status, customerApp: appMe.status, legacyAsPassword: legacyAsPassword.status };
    });

    await step('login-screen-five-roles-single-select-no-key', async () => {
      const panel = await openLogin(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      const page = panel.page;
      assert.equal(await page.locator('.rail-shell').count(), 0, 'no shell before login');
      assert.equal(await page.locator('.access-card').count(), 0, 'no access card before login');
      const view = await page.evaluate(() => {
        const card = document.querySelector('.login-card');
        const inputs = [...card.querySelectorAll('input')].map(input => ({
          name: input.getAttribute('name'),
          type: input.getAttribute('type'),
          value: input.value,
          minLength: input.getAttribute('minlength'),
          maxLength: input.getAttribute('maxlength'),
          required: input.required,
          ariaLabel: input.getAttribute('aria-label')
        }));
        const radios = [...card.querySelectorAll('input[type="radio"]')].map(input => {
          const label = input.closest('label');
          return {
            name: input.getAttribute('name'),
            value: input.value,
            ariaLabel: input.getAttribute('aria-label'),
            required: input.required,
            checked: input.checked,
            title: label?.querySelector('strong')?.textContent?.trim(),
            description: label?.querySelector('small')?.textContent?.trim()
          };
        });
        const buttons = [...card.querySelectorAll('button')].map(button => ({
          type: button.getAttribute('type'),
          text: button.textContent.trim(),
          ariaLabel: button.getAttribute('aria-label')
        }));
        const roleField = card.querySelector('.login-role-field');
        return {
          inputs,
          radios,
          buttons,
          roleLegend: roleField?.querySelector('legend')?.textContent?.trim() || null,
          roleGridLabel: card.querySelector('.role-grid')?.getAttribute('aria-label') || null,
          selects: card.querySelectorAll('select').length,
          textareas: card.querySelectorAll('textarea').length,
          keyFields: card.querySelectorAll('input[name="token"], #panel-token').length,
          text: card.innerText
        };
      });
      assert.equal(view.keyFields, 0, 'no 64-character access-key input exists');
      assert.equal(view.inputs.filter(input => input.name === 'token').length, 0, 'no token credential input');
      assert.equal(view.inputs.filter(input => input.minLength === '64' || input.maxLength === '64').length, 0, 'no 64-char length field');
      assert.equal(view.inputs.length, 7, 'exactly username, password and five role radios');
      const username = view.inputs.find(input => input.name === 'username');
      const password = view.inputs.find(input => input.name === 'password');
      assert.deepEqual({ type: username?.type, required: username?.required }, { type: 'text', required: true });
      assert.deepEqual({ type: password?.type, required: password?.required }, { type: 'password', required: true });
      assert.equal(view.selects, 0, 'no extra role select');
      assert.equal(view.textareas, 0);
      assert.equal(view.buttons.length, 1, 'exactly one submit button (no second role picker button)');
      assert.equal(view.buttons[0].type, 'submit');
      assert.equal(view.buttons[0].ariaLabel, SUBMIT_LABEL);
      assert.equal(view.buttons[0].text, 'ورود به پنل');
      assert.equal(view.roleLegend, 'نقش پنل');
      assert.equal(view.roleGridLabel, 'نقش‌های پنل');
      assert.equal(view.radios.length, 5, 'first login screen shows exactly five roles');
      assert.deepEqual(view.radios.map(item => ({ value: item.value, label: item.ariaLabel, title: item.title })),
        ROLE_ORDER.map(item => ({ value: item.role, label: item.label, title: item.label })),
        'five authorized roles in approved order');
      assert.deepEqual(view.radios.map(item => item.description), [
        'همهٔ بخش‌ها و عملیات حساس با تأیید مستقل',
        'داشبورد تسویه، فرمان سیاست، بستن روز',
        'صف پیام، درخواست‌ها، صف فیش، بستن روز، دستورها',
        'صف پیام، دستورها، داشبورد',
        'فقط دریافت وضعیت سلامت صف؛ بدون دسترسی به صفحه‌های پنل'
      ]);
      for (const radio of view.radios) {
        assert.equal(radio.name, 'role');
        assert.equal(radio.required, true);
        assert.equal(radio.checked, false, 'no role is silently preselected');
      }
      for (const forbidden of FORBIDDEN_LOGIN_TEXT) {
        assert.equal(view.text.toLowerCase().includes(forbidden.toLowerCase()), false,
          `login copy must not mention legacy key wording: ${forbidden}`);
      }
      assert.ok(view.text.includes('ورود فقط با نام کاربری و گذرواژهٔ حساب پنل امکان‌پذیر است.'), 'new footer copy');
      // Single-select: choosing each role leaves exactly one selection.
      for (const item of ROLE_ORDER) {
        await page.getByRole('radio', { name: item.label, exact: true }).check();
        const checked = await page.locator('.login-card input[type="radio"]:checked').evaluateAll(nodes => nodes.map(node => node.value));
        assert.deepEqual(checked, [item.role], `single-select role ${item.label}`);
      }
      await page.getByRole('radio', { name: 'پشتیبان', exact: true }).check();
      await page.getByRole('radio', { name: 'مالک', exact: true }).check();
      const finalChecked = await page.locator('.login-card input[type="radio"]:checked').evaluateAll(nodes => nodes.map(node => node.value));
      assert.deepEqual(finalChecked, ['owner'], 'single selection only (no role union)');
      assert.equal(await page.locator('.login-card input[type="radio"]').count(), 5, 'no extra role control exists');
      h.assertClean(panel);
      assert.equal(panel.interceptCalls.length, 0, 'zero interception');
      assert.equal(panel.nonLoopback.length, 0, 'loopback only');
      record.loginScreen = { roles: ROLE_ORDER.map(item => item.label), keyField: false, controls: 8 };
      await panel.context.close();
    });

    await step('unauthorized-role-and-legacy-key-generic-401', async () => {
      const panel = await openLogin(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      const page = panel.page;
      const consoleEntries = watchConsole(page);
      const operatorCreds = panelLogins.operator;
      // Operator account is authorized only for Operator: Manager and Owner selections are 401.
      for (const unauthorized of ['manager', 'owner']) {
        const attempt = await submitLogin(page, { ...operatorCreds, role: unauthorized });
        assert.equal(attempt.status, 401, `unauthorized ${unauthorized} role is rejected`);
        assert.equal(attempt.body.error, WRONG_ERROR, 'generic 401 for unauthorized role');
        assert.equal(attempt.body.sessionToken, undefined, 'no session for unauthorized role');
        assert.equal(attempt.raw.includes(operatorCreds.password), false, 'response never echoes the password');
        const alert = page.locator('.login-card .error[role="alert"]');
        await alert.waitFor({ state: 'visible' });
        assert.equal((await alert.textContent()).trim(), WRONG_ERROR, 'generic inline unauthorized-role error');
        assert.equal(await page.locator('.rail-shell').count(), 0, `no shell for unauthorized ${unauthorized} role`);
        assert.equal(await page.getByRole('heading', { name: TITLE, level: 1, exact: true }).isVisible(), true);
      }
      // Legacy 64-character key as password with the authorized role: generic 401, no fallback.
      const legacyAttempt = await submitLogin(page, { ...operatorCreds, password: manifest.ownerToken, role: 'operator' });
      assert.equal(legacyAttempt.status, 401, 'legacy access key as password is rejected for an authorized account');
      assert.equal(legacyAttempt.body.error, WRONG_ERROR);
      assert.equal(legacyAttempt.body.sessionToken, undefined);
      const alert = page.locator('.login-card .error[role="alert"]');
      await alert.waitFor({ state: 'visible' });
      assert.equal((await alert.textContent()).trim(), WRONG_ERROR);
      assert.equal(await page.locator('.rail-shell').count(), 0);
      claimFailedResponses(panel, entry => entry.method === 'POST' && entry.path === '/api/auth/login' &&
        entry.status === 401 && !entry.hasAuth, 'verified browser rejected logins', 3);
      await assertNoSecrets(page, [manifest.ownerToken, operatorCreds.password], 'login failures');
      assert.equal(consoleEntries.some(entry => entry.text.includes(manifest.ownerToken) || entry.text.includes(operatorCreds.password)), false);

      // Direct real-API matrix for unauthorized roles and no legacy key field/fallback.
      for (const unauthorized of ['owner', 'manager', 'accountant', 'support']) {
        const attempt = await apiLogin(server, { ...operatorCreds, role: unauthorized });
        assert.equal(attempt.status, 401, `API unauthorized ${unauthorized} role is generic 401`);
        assert.equal(attempt.json.error, WRONG_ERROR);
        assert.equal(attempt.json.sessionToken, undefined);
      }
      const ownerWrongRole = await apiLogin(server, { ...panelLogins.owner, role: 'manager' });
      assert.equal(ownerWrongRole.status, 401, 'Owner account authorizes Owner only');
      assert.equal(ownerWrongRole.json.error, WRONG_ERROR);
      const ownerRight = await apiLogin(server, { ...panelLogins.owner, role: 'owner' });
      assert.equal(ownerRight.status, 200, 'Owner username/password owner-role login succeeds');
      await h.apiRequest(server.baseUrl, '/api/auth/logout', { method: 'POST', body: {}, token: ownerRight.json.sessionToken });
      const legacyAsPassword = await apiLogin(server, { ...operatorCreds, password: manifest.ownerToken, role: 'operator' });
      assert.equal(legacyAsPassword.status, 401, 'API legacy key as password rejected');
      for (const extraField of ['accessKey', 'key', 'token']) {
        const extra = await h.apiRequest(server.baseUrl, '/api/auth/login', {
          method: 'POST',
          body: { username: operatorCreds.username, password: operatorCreds.password, role: 'operator', [extraField]: manifest.ownerToken }
        });
        assert.equal(extra.status, 400, `legacy credential field ${extraField} is rejected with 400 (no fallback)`);
      }
      const invalidRole = await h.apiRequest(server.baseUrl, '/api/auth/login', {
        method: 'POST',
        body: { username: operatorCreds.username, password: operatorCreds.password, role: 'admin' }
      });
      assert.equal(invalidRole.status, 400, 'extra/unknown role is rejected');
      h.assertClean(panel);
      assert.equal(panel.interceptCalls.length, 0, 'zero interception');
      record.unauthorized = { browser401: 3, apiRolesRejected: 4, legacyKeyRejected: true, extraFields400: 3 };
      await panel.context.close();
    });

    await step('owner-login-logout-session-revoked', async () => {
      const panel = await openLogin(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      const page = panel.page;
      const consoleEntries = watchConsole(page);
      const ownerCreds = panelLogins.owner;
      const login = await submitLogin(page, ownerCreds);
      assert.equal(login.status, 200, 'Owner username/password login succeeds');
      assert.match(login.body.sessionToken || '', /^gsps_[0-9a-f]{64}$/, 'opaque 69-char server session token (not a 64-char key)');
      assert.equal(login.body.sessionToken.length, 69);
      assert.equal(login.body.role, 'owner');
      assert.equal(login.body.mustChangePassword, false);
      assert.equal(login.body.account?.username, ownerCreds.username);
      assert.equal(login.raw.includes(ownerCreds.password), false, 'login response never echoes the password');
      assert.equal(/"salt|"hash/i.test(login.raw), false, 'login response has no hash material');
      const token = login.body.sessionToken;
      await page.getByRole('heading', { name: 'صف پیام‌ها', level: 2, exact: true }).waitFor();
      assert.equal(await page.locator('.rail-shell').count(), 1, 'owner reaches the rail shell');
      assert.equal((await page.locator('.role-chip').first().textContent()).trim(), 'مالک');
      assert.equal(await page.locator('.role-chip').count(), 1, 'one authorized role chip');
      await assertNoSecondRolePicker(page, 'owner shell');
      assert.equal(await page.getByRole('button', { name: LOGOUT_LABEL, exact: true }).count(), 1, 'logout action present');
      const sessionView = await h.apiRequest(server.baseUrl, '/api/auth/session', { token });
      assert.equal(sessionView.status, 200);
      assert.equal(sessionView.json.role, 'owner');
      assert.equal(sessionView.json.mustChangePassword, false);
      assert.equal(sessionView.json.account?.username, ownerCreds.username);
      assert.equal('sessionToken' in sessionView.json, false, 'session view never returns the token');
      assert.equal(sessionView.text.includes(token) || sessionView.text.includes(ownerCreds.password), false, 'session view leaks no secret');
      assert.ok(panel.api.some(entry => entry.method === 'POST' && entry.path === '/api/auth/login' && entry.status === 200),
        'owner login reached the real API');
      assert.ok(panel.api.some(entry => entry.method === 'GET' && entry.path === '/api/state' && entry.status === 200 && entry.hasAuth),
        'owner state loaded with the session token');
      await assertNoSecrets(page, [token, ownerCreds.password], 'owner shell', consoleEntries);
      const logout = await logoutViaUi(page);
      assert.equal(logout.status(), 204, 'logout returns 204');
      assert.equal(await page.locator('.rail-shell').count(), 0, 'logout returns to the login screen');
      assert.equal(await page.getByLabel(USERNAME_LABEL, { exact: true }).isVisible(), true);
      assert.equal((await h.apiRequest(server.baseUrl, '/api/state', { token })).status, 401, 'logged-out session token is revoked immediately');
      assert.equal((await h.apiRequest(server.baseUrl, '/api/auth/session', { token })).status, 401, 'logged-out session is invalid on session view');
      assert.equal((await h.apiRequest(server.baseUrl, '/api/state', { token: manifest.ownerToken })).status, 200,
        'legacy API key remains unchanged for direct API callers until AUTH-08');
      await assertNoSecrets(page, [token, ownerCreds.password], 'after owner logout', consoleEntries);
      h.assertClean(panel);
      assert.equal(panel.interceptCalls.length, 0, 'zero interception');
      assert.equal(panel.nonLoopback.length, 0, 'loopback only');
      record.owner = { role: 'owner', tokenLength: token.length, logout: 204, sessionRevoked: 401, legacyApiPreserved: 200 };
      await panel.context.close();
    });

    await step('all-five-roles-login-logout-single-role', async () => {
      const verified = [];
      for (const item of ROLE_ORDER) {
        const creds = panelLogins[item.role];
        const panel = await openLogin(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
        const page = panel.page;
        const consoleEntries = watchConsole(page);
        const login = await submitLogin(page, creds);
        assert.equal(login.status, 200, `${item.label}: username/password login succeeds`);
        assert.equal(login.body.role, item.role, `${item.label}: server authorizes the selected role`);
        assert.equal(login.body.mustChangePassword, false, `${item.label}: normal account needs no forced change`);
        assert.match(login.body.sessionToken || '', /^gsps_[0-9a-f]{64}$/);
        assert.equal(login.raw.includes(creds.password), false, `${item.label}: password not echoed`);
        const token = login.body.sessionToken;
        if (item.role === 'support') {
          await page.locator('.access-card').waitFor();
          assert.equal((await page.locator('.access-card .error').textContent()).trim(), SUPPORT_MESSAGE);
          assert.equal((await page.locator('.access-card .role-chip').textContent()).trim(), item.label);
          assert.equal(await page.locator('.rail-shell').count(), 0, 'support has no shell');
          const supportState = await h.apiRequest(server.baseUrl, '/api/state', { token });
          assert.equal(supportState.status, 200);
          assert.equal(supportState.json.role, 'support');
          assert.equal(supportState.json.state, undefined);
        } else if (item.role === 'manager') {
          await page.getByRole('heading', { name: 'داشبورد تسویه', level: 2, exact: true }).waitFor();
          assert.equal(await page.locator('.rail-shell').count(), 0, 'manager branch keeps the simple shell');
          assert.equal((await page.locator('.role-chip').first().textContent()).trim(), item.label);
          assert.equal(await page.locator('.role-chip').count(), 1, 'one selected role chip');
          await assertNoSecondRolePicker(page, 'manager shell');
          // Explicit panel account customer/group scope is AUTH-04; until then the Manager
          // session fails closed on the legacy Telegram-scoped report endpoint (no fallback).
          const denied = await waitFor(() => {
            const matched = panel.failedResponses.filter(entry => entry.method === 'GET' &&
              entry.path === '/api/manager-reports' && entry.status === 403);
            return matched.length ? matched : null;
          }, 'manager-reports fail-closed 403');
          assert.ok(denied.length >= 1);
          claimFailedResponses(panel, entry => entry.method === 'GET' && entry.path === '/api/manager-reports' &&
            entry.status === 403 && entry.hasAuth, 'manager scope-denied 403', 1);
          const queueDenied = await waitFor(() => {
            const matched = panel.failedResponses.filter(entry => entry.method === 'GET' &&
              entry.path === '/api/review/queue/settings' && entry.status === 403);
            return matched.length ? matched : null;
          }, 'queue-settings fail-closed 403');
          assert.ok(queueDenied.length >= 1);
          claimFailedResponses(panel, entry => entry.method === 'GET' && entry.path === '/api/review/queue/settings' &&
            entry.status === 403 && entry.hasAuth, 'queue-settings scope-denied 403', 1);
        } else {
          await page.getByRole('heading', { name: 'صف پیام‌ها', level: 2, exact: true }).waitFor();
          assert.equal(await page.locator('.rail-shell').count(), 1, `${item.label}: rail shell rendered`);
          assert.equal((await page.locator('.role-chip').first().textContent()).trim(), item.label);
          assert.equal(await page.locator('.role-chip').count(), 1, 'one selected role chip');
          await assertNoSecondRolePicker(page, `${item.role} shell`);
          const state = await h.apiRequest(server.baseUrl, '/api/state', { token });
          assert.equal(state.status, 200);
          assert.equal(state.json.role, item.role);
        }
        assert.equal(await page.getByRole('button', { name: LOGOUT_LABEL, exact: true }).count(), 1,
          `${item.label}: logout action exists for all roles`);
        await assertNoSecrets(page, [token, creds.password], `${item.role} shell`, consoleEntries);
        const logout = await logoutViaUi(page);
        assert.equal(logout.status(), 204, `${item.label}: logout returns 204`);
        assert.equal((await h.apiRequest(server.baseUrl, '/api/state', { token })).status, 401,
          `${item.label}: session revoked on logout`);
        await assertNoSecrets(page, [token, creds.password], `after ${item.role} logout`, consoleEntries);
        h.assertClean(panel);
        assert.equal(panel.interceptCalls.length, 0, `${item.label}: zero interception`);
        verified.push({ role: item.role, label: item.label, login: 200, logout: 204, revoked: 401 });
        await panel.context.close();
      }
      assert.equal(verified.length, 5);
      record.allRoles = verified;
    });

    await step('forced-password-change-dark-mobile-rtl-no-console-errors', async () => {
      const panel = await openLogin(browser, env.baseUrl, { width: 390, height: 844, colorScheme: 'dark' });
      const page = panel.page;
      const consoleEntries = watchConsole(page);
      const loginLayout = await page.evaluate(() => {
        const card = document.querySelector('.login-wrap .login-card');
        const grid = card.querySelector('.role-grid');
        const username = card.querySelector('input[name="username"]').getBoundingClientRect();
        const password = card.querySelector('input[name="password"]').getBoundingClientRect();
        return {
          dir: document.documentElement.getAttribute('dir'),
          overflow: { scrollWidth: document.documentElement.scrollWidth, innerWidth: window.innerWidth },
          surface: getComputedStyle(card).backgroundColor,
          columns: getComputedStyle(grid).gridTemplateColumns.trim().split(/\s+/).length,
          radios: grid.querySelectorAll('input[type="radio"]').length,
          username: { x: username.x, right: username.right, width: username.width },
          password: { x: password.x, right: password.right, width: password.width }
        };
      });
      assert.equal(loginLayout.dir, 'rtl', 'RTL document on mobile dark login');
      assert.ok(loginLayout.overflow.scrollWidth <= loginLayout.overflow.innerWidth, 'no mobile horizontal overflow');
      assert.equal(loginLayout.surface, 'rgb(23, 28, 38)', 'dark card surface token');
      assert.equal(loginLayout.columns, 1, 'single-column role grid on mobile');
      assert.equal(loginLayout.radios, 5, 'five roles on mobile');
      for (const rect of [loginLayout.username, loginLayout.password]) {
        assert.ok(rect.x >= -0.5 && rect.right <= 390.5 && rect.width > 0, 'input fits mobile viewport');
      }
      const tempCreds = panelLogins.tempOperator;
      const login = await submitLogin(page, tempCreds);
      assert.equal(login.status, 200, 'temporary-password login succeeds');
      assert.equal(login.body.mustChangePassword, true, 'forced password change required');
      assert.equal(login.body.role, 'operator');
      assert.match(login.body.sessionToken || '', /^gsps_[0-9a-f]{64}$/);
      assert.equal(login.raw.includes(tempCreds.password), false, 'temp password not echoed');
      const token = login.body.sessionToken;
      await page.getByRole('heading', { name: FORCED_TITLE, level: 1, exact: true }).waitFor();
      assert.equal(await page.locator('.rail-shell').count(), 0, 'no panel data before forced change');
      assert.equal(await page.locator('.hero').count(), 0, 'no dashboard hero before forced change');
      assert.equal(await page.locator('table').count(), 0, 'no data table before forced change');
      const forcedView = await page.evaluate(() => {
        const card = document.querySelector('.login-card');
        return {
          dir: document.documentElement.getAttribute('dir'),
          overflow: { scrollWidth: document.documentElement.scrollWidth, innerWidth: window.innerWidth },
          surface: getComputedStyle(card).backgroundColor,
          inputs: [...card.querySelectorAll('input')].map(input => ({
            name: input.getAttribute('name'),
            type: input.getAttribute('type'),
            value: input.value,
            required: input.required
          })),
          buttons: [...card.querySelectorAll('button')].map(button => ({
            text: button.textContent.trim(),
            ariaLabel: button.getAttribute('aria-label')
          })),
          text: card.innerText
        };
      });
      assert.equal(forcedView.dir, 'rtl', 'RTL forced-change view');
      assert.ok(forcedView.overflow.scrollWidth <= forcedView.overflow.innerWidth, 'no mobile horizontal overflow on forced change');
      assert.equal(forcedView.surface, 'rgb(23, 28, 38)', 'dark forced-change card surface token');
      assert.deepEqual(forcedView.inputs.map(input => ({ name: input.name, type: input.type, value: input.value, required: input.required })), [
        { name: 'currentPassword', type: 'password', value: '', required: true },
        { name: 'newPassword', type: 'password', value: '', required: true },
        { name: 'confirmPassword', type: 'password', value: '', required: true }
      ]);
      assert.ok(forcedView.buttons.some(button => button.text === 'ذخیرهٔ گذرواژه'), 'save password button');
      assert.ok(forcedView.buttons.some(button => button.ariaLabel === LOGOUT_LABEL), 'logout available on forced-change view');
      assert.equal(await page.getByLabel('گذرواژهٔ فعلی', { exact: true }).isVisible(), true);
      assert.equal(await page.getByLabel('گذرواژهٔ جدید', { exact: true }).isVisible(), true);
      assert.equal(await page.getByLabel('تکرار گذرواژهٔ جدید', { exact: true }).isVisible(), true);
      await assertNoSecrets(page, [tempCreds.password, token], 'forced change screen', consoleEntries);
      h.assertClean(panel);

      // Forced-change gate on the real API: session view allowed, all other panel data 403.
      const session = await h.apiRequest(server.baseUrl, '/api/auth/session', { token });
      assert.equal(session.status, 200);
      assert.equal(session.json.mustChangePassword, true);
      const gated = await h.apiRequest(server.baseUrl, '/api/state', { token });
      assert.equal(gated.status, 403, 'forced-change gate blocks panel data');
      assert.equal(gated.json.passwordChangeRequired, true);

      // Wrong current password: generic 401, session kept, still on the forced-change screen.
      await page.getByLabel('گذرواژهٔ فعلی', { exact: true }).fill(FORCED_WRONG_CURRENT);
      await page.getByLabel('گذرواژهٔ جدید', { exact: true }).fill(FORCED_NEW_PASSWORD);
      await page.getByLabel('تکرار گذرواژهٔ جدید', { exact: true }).fill(FORCED_NEW_PASSWORD);
      const wrongPending = page.waitForResponse(response => {
        try { return new URL(response.url()).pathname === '/api/auth/password/change' && response.request().method() === 'POST'; }
        catch { return false; }
      });
      await page.getByRole('button', { name: 'ذخیرهٔ گذرواژه', exact: true }).click();
      const wrongResponse = await wrongPending;
      assert.equal(wrongResponse.status(), 401, 'wrong current password returns generic 401');
      const forcedAlert = page.locator('.login-card .error[role="alert"]');
      await forcedAlert.waitFor({ state: 'visible' });
      assert.equal((await forcedAlert.textContent()).trim(), WRONG_ERROR);
      assert.equal(await page.getByRole('heading', { name: FORCED_TITLE, level: 1, exact: true }).isVisible(), true);
      assert.equal((await h.apiRequest(server.baseUrl, '/api/auth/session', { token })).status, 200, 'session kept after wrong current password');
      // Mismatched confirmation is blocked client-side without a request.
      await page.getByLabel('گذرواژهٔ فعلی', { exact: true }).fill(tempCreds.password);
      await page.getByLabel('گذرواژهٔ جدید', { exact: true }).fill(FORCED_NEW_PASSWORD);
      await page.getByLabel('تکرار گذرواژهٔ جدید', { exact: true }).fill('Different-New-Password-Confirm');
      const apiBeforeMismatch = panel.api.length;
      await page.getByRole('button', { name: 'ذخیرهٔ گذرواژه', exact: true }).click();
      await page.waitForTimeout(250);
      assert.equal(panel.api.length, apiBeforeMismatch, 'confirmation mismatch does not reach the API');
      assert.equal((await page.locator('.login-card .error[role="alert"]').textContent()).trim(), 'تکرار گذرواژهٔ جدید مطابقت ندارد.');

      // Correct forced change: gate lifts, operator shell loads with the same session.
      await page.getByLabel('گذرواژهٔ فعلی', { exact: true }).fill(tempCreds.password);
      await page.getByLabel('گذرواژهٔ جدید', { exact: true }).fill(FORCED_NEW_PASSWORD);
      await page.getByLabel('تکرار گذرواژهٔ جدید', { exact: true }).fill(FORCED_NEW_PASSWORD);
      const changePending = page.waitForResponse(response => {
        try { return new URL(response.url()).pathname === '/api/auth/password/change' && response.request().method() === 'POST'; }
        catch { return false; }
      });
      await page.getByRole('button', { name: 'ذخیرهٔ گذرواژه', exact: true }).click();
      const changeResponse = await changePending;
      assert.equal(changeResponse.status(), 200, 'forced password change succeeds');
      const changeRaw = await changeResponse.text();
      const changeBody = JSON.parse(changeRaw);
      assert.equal(changeBody.mustChangePassword, false);
      assert.equal(changeRaw.includes(tempCreds.password) || changeRaw.includes(FORCED_NEW_PASSWORD), false,
        'password change response echoes no password');
      await page.getByRole('heading', { name: 'صف پیام‌ها', level: 2, exact: true }).waitFor();
      assert.equal(await page.locator('.rail-shell').count(), 1, 'operator shell loads after forced change');
      assert.equal((await page.locator('.role-chip').first().textContent()).trim(), 'اپراتور');
      assert.equal(await page.getByRole('heading', { name: FORCED_TITLE, level: 1, exact: true }).count(), 0);
      assert.equal((await h.apiRequest(server.baseUrl, '/api/state', { token })).status, 200, 'forced-change gate lifted for current session');
      const oldPasswordLogin = await apiLogin(server, { username: tempCreds.username, password: tempCreds.password, role: 'operator' });
      assert.equal(oldPasswordLogin.status, 401, 'old temporary password is rejected immediately');
      const newPasswordLogin = await apiLogin(server, { username: tempCreds.username, password: FORCED_NEW_PASSWORD, role: 'operator' });
      assert.equal(newPasswordLogin.status, 200, 'new password logs in');
      assert.equal(newPasswordLogin.json.mustChangePassword, false);
      const newSession = newPasswordLogin.json.sessionToken;
      assert.equal((await h.apiRequest(server.baseUrl, '/api/auth/logout', { method: 'POST', body: {}, token: newSession })).status, 204);
      await assertNoSecrets(page, [tempCreds.password, FORCED_NEW_PASSWORD, token], 'operator shell after forced change', consoleEntries);
      claimFailedResponses(panel, entry => entry.method === 'POST' && entry.path === '/api/auth/password/change' &&
        entry.status === 401 && entry.hasAuth, 'verified wrong-current-password 401', 1);
      const logout = await logoutViaUi(page);
      assert.equal(logout.status(), 204, 'logout after forced change returns 204');
      assert.equal((await h.apiRequest(server.baseUrl, '/api/state', { token })).status, 401, 'logout revokes the current session');
      await assertNoSecrets(page, [tempCreds.password, FORCED_NEW_PASSWORD, token, newSession], 'after forced-change logout', consoleEntries);
      h.assertClean(panel);
      assert.equal(panel.interceptCalls.length, 0, 'zero interception');
      assert.equal(panel.nonLoopback.length, 0, 'loopback only');
      record.forcedChange = {
        darkMobile: true, dir: loginLayout.dir, mustChangePassword: true,
        gated403: gated.status, wrongCurrent401: 1, changed: 200,
        oldPassword401: oldPasswordLogin.status, newPassword200: newPasswordLogin.status, logout: 204
      };
      await panel.context.close();
    });

    record.steps = results;
    record.passed = results.filter(entry => entry.status === 'pass').length;
    record.total = results.length;
    const reportFile = h.writeReport(NAME, record);
    console.log(`${NAME}: ${record.passed}/${record.total} passed`);
    console.log(`report: ${reportFile}`);
  } catch (error) {
    console.error(error);
    if (results.length) {
      record.steps = results;
      record.passed = results.filter(entry => entry.status === 'pass').length;
      record.total = results.length;
      record.failure = error.message;
      try { console.log(`report: ${h.writeReport(NAME, record)}`); } catch { /* ignore report failure */ }
    }
    process.exitCode = 1;
  } finally {
    if (browser) await browser.close().catch(() => {});
    if (server) await server.stop().catch(() => {});
    if (env) await env.cleanup();
  }
})();
