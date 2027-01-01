'use strict';
// AUTH-06 (rewrites C11U2) — E2E-AUTH06-42-1..6 S-16 panel-account management UI (L3-real):
// real Chromium → real compiled panel (loopback) → real API host → disposable PostgreSQL.
// Zero /api/** interception; no non-loopback requests; synthetic fixture data only.
//
// Equivalent-or-stronger coverage for the S-16 staff-management journey after the approved
// rev 4.14 / §AG redesign: username accounts with display name, primary role, additional
// non-Owner roles, explicit customer/group scope independent of Telegram, status and credential
// status; one-time temporary-password dialog shown once and cleared from state/DOM on close;
// Owner row lacks credential/additional-role controls; no Telegram-id/access-key/config-source
// columns/controls; independent Manager approval inside the panel (second actor session, no
// Passkey, no Telegram command, no self-approval); legacy /api/staff + legacy config tokens
// preserved unchanged; unassigned non-Owner sessions get no nav item and direct 403.
const assert = require('node:assert/strict');
const h = require('./lib/harness.cjs');

const NAME = '42-staff-users';
const TITLE = 'کاربران و دسترسی پنل';
const LEDE = 'ایجاد و مدیریت حساب‌های پنل با نام کاربری، گذرواژهٔ موقت یک‌بارمصرف، نقش‌ها و دامنهٔ صریح مشتری/گروه — مستقل از تلگرام. ورود با نام کاربری و گذرواژه است و در نخستین ورود، تغییر گذرواژهٔ موقت الزامی است.';
const PAGE_NOTE = 'هر تغییر با تأیید مستقل مدیر دیگر درون پنل انجام می‌شود (بدون گذرواژهٔ مجدد و بدون تلگرام). نقش گروه تلگرام و دسترسی اپ مشتری جداگانه‌اند و از این صفحه تغییر نمی‌کنند.';
const OWNER_NOTE = 'حساب مالک فقط از راه‌اندازی اولیه و کدهای بازیابی مدیریت می‌شود؛ تغییر نقش، دامنه و بازنشانی گذرواژه برای مالک مجاز نیست.';
const HEADERS = ['نام کاربری', 'نام نمایشی', 'نقش اصلی', 'نقش‌های اضافه', 'دامنهٔ مشتریان', 'دامنهٔ گروه‌ها', 'وضعیت', 'وضعیت گذرواژه', 'عملیات'];
const ACCOUNT_VIEW_KEYS = ['active', 'additionalRoles', 'createdAt', 'customerScope', 'displayName', 'groupScope', 'hasCredential', 'id', 'mustChangePassword', 'primaryRole', 'updatedAt', 'username', 'version'];
const CRED_TEMP = 'گذرواژهٔ موقت · تغییر در نخستین ورود';
const CRED_ACTIVE = 'فعال · گذرواژهٔ شخصی';
const CREATE_NOTICE = 'حساب پنل ساخته شد؛ گذرواژهٔ موقت را یک‌بار به کاربر بدهید.';
const EDIT_NOTICE = 'تغییرات حساب پنل ذخیره شد.';
const TEMP_WARNING = 'این گذرواژه فقط یک‌بار نمایش داده می‌شود؛ آن را در جای امن به کاربر بدهید. پنل آن را ذخیره نمی‌کند و در نخستین ورود باید تغییر کند.';
const WAITING_TITLE = 'در انتظار تأیید مستقل مدیر';
const PENDING_TEXT = 'تأیید هنوز ثبت نشده است؛ پس از تأیید مدیر، عملیات به‌صورت خودکار ادامه می‌یابد.';
const STALE_ERROR = 'اطلاعات حساب پنل تغییر کرده است؛ فهرست را تازه کنید.';
const DUP_ERROR = 'این نام کاربری قبلاً برای حساب پنل ثبت شده است.';
const CANCELED_ERROR = 'عملیات لغو شد.';
const OWNER_RESET_ERROR = 'بازنشانی گذرواژه برای حساب مالک مجاز نیست.';
const FORBIDDEN_SCREEN_TEXT = ['شناسهٔ تلگرام', 'کلید دسترسی', 'از پیکربندی', 'دایرکتوری', 'منبع'];
const USER = 'manager.s42';
const DISPLAY = 'مدیر آزمایشی ۴۲';
const DISPLAY_EDIT = 'مدیر آزمایشی ۴۲ ویرایش';
const NEW_PASSWORD = 'AUTH06-Synthetic-Pass-42x';
const UNSCOPED = 'manager.noscope';
const UNSCOPED_PASS = 'AUTH06-Synthetic-Pass-43y';
const OWNER_NEW_DISPLAY = 'مالک آزمایشی ۴۲';

if (!process.env.GOLDSETTLE_REAL_E2E_SUPPORT) process.env.GOLDSETTLE_REAL_E2E_SUPPORT = '1';
if (!process.env.GOLDSETTLE_REAL_E2E_ACCOUNTANT) process.env.GOLDSETTLE_REAL_E2E_ACCOUNTANT = '1';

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

function trackPanelAccounts(page) {
  const requests = [];
  const responses = [];
  page.on('request', request => {
    const url = new URL(request.url());
    if (!url.pathname.startsWith('/api/panel-accounts')) return;
    requests.push({
      method: request.method(), path: url.pathname,
      approval: request.headers()['x-goldsettle-approval'] || null,
      postData: request.postData()
    });
  });
  page.on('response', response => {
    const url = new URL(response.url());
    if (!url.pathname.startsWith('/api/panel-accounts')) return;
    const entry = { method: response.request().method(), path: url.pathname, status: response.status(), body: null };
    responses.push(entry);
    response.json().then(body => { entry.body = body; }).catch(() => { entry.body = null; });
  });
  return { requests, responses };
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
    const challenge = entry.status === 403 && match(allow403);
    const conflict = entry.status === 409 && match(allow409);
    const unauthorized = entry.status === 401 && match(allow401);
    const expectedForbidden = entry.status === 403 && match(allowOther403);
    if (challenge || conflict || unauthorized || expectedForbidden) { excluded += 1; return false; }
    return true;
  });
  h.assertClean(panel);
  assert.equal(panel.interceptCalls.length, 0, 'zero page.route interception registered');
  assert.ok(panel.api.length > 0, 'browser issued real API calls');
  assert.equal(panel.nonLoopback.length, 0, 'loopback only');
  return excluded;
}

function assertNoSecretText(text, secrets, label) {
  for (const secret of secrets) {
    if (!secret) continue;
    assert.equal(String(text).includes(secret), false, `${label} must not contain a temporary password`);
  }
}

async function storageSnapshot(page) {
  return await page.evaluate(() => {
    const storage = [];
    try { for (let i = 0; i < localStorage.length; i++) storage.push(`local:${localStorage.key(i)}=${localStorage.getItem(localStorage.key(i))}`); } catch { /* none */ }
    try { for (let i = 0; i < sessionStorage.length; i++) storage.push(`session:${sessionStorage.key(i)}=${sessionStorage.getItem(sessionStorage.key(i))}`); } catch { /* none */ }
    return { html: document.documentElement.outerHTML, text: document.body ? document.body.innerText : '', storage };
  });
}

function assertNoSecretsInSnapshot(snapshot, secrets, label) {
  for (const secret of secrets) {
    if (!secret) continue;
    assert.equal(snapshot.html.includes(secret), false, `${label}: DOM HTML must not contain a secret`);
    assert.equal(snapshot.text.includes(secret), false, `${label}: DOM text must not contain a secret`);
    assert.equal(snapshot.storage.some(entry => entry.includes(secret)), false, `${label}: web storage must not contain a secret`);
  }
}

(async () => {
  let env;
  let host;
  let browser;
  const panels = [];
  const tempSecrets = [];
  const consoleTexts = [];
  const claimedChallenges = new Set();
  const confirms = [];
  let ownerPanel = null;
  let tracker = null;
  let ownerCreds = null;
  let managerToken = null;
  let ownerApiToken = null;
  let accountId = null;
  const record = { scenario: 'E2E-AUTH06-42-1..6', task: 'AUTH-06', rewrites: 'C11U2/E2E-C11U2-1..6', steps: [] };

  const nextChallenge = (method, path, label) => waitFor(() => {
    const hit = tracker.responses.find(entry => entry.method === method && entry.path === path && entry.status === 403 &&
      entry.body && entry.body.approvalRequired === true && entry.body.approval && !claimedChallenges.has(entry.body.approval.id));
    if (!hit) return null;
    claimedChallenges.add(hit.body.approval.id);
    return hit.body.approval;
  }, label);

  const apiPanelRequest = async (requestToken, method, apiPath, body) => {
    const first = await h.apiRequest(host.baseUrl, apiPath, { token: requestToken, method, body });
    assert.equal(first.status, 403, `${method} ${apiPath} first call is challenged`);
    assert.equal(first.json?.approvalRequired, true);
    assert.equal('command' in (first.json.approval ?? {}), false, 'in-panel challenge carries no Telegram command/secret');
    const approvalId = first.json.approval.id;
    const approve = await h.apiApproveInPanel(host.baseUrl, managerToken, approvalId, {});
    assert.equal(approve.status, 204, 'independent Manager approval accepted without Passkey');
    const retry = await h.apiRequest(host.baseUrl, apiPath, { token: requestToken, method, body, headers: { 'X-GoldSettle-Approval': approvalId } });
    return { first, approvalId, retry };
  };

  const readTempPasswordDialog = async page => {
    const dialog = page.getByRole('dialog', { name: 'گذرواژهٔ موقت', exact: true });
    await dialog.waitFor();
    await dialog.getByText(TEMP_WARNING, { exact: true }).waitFor();
    const password = (await dialog.locator('.temp-pass-box code').innerText()).trim();
    assert.match(password, /^[A-Za-z0-9_-]{32}$/, 'one-time temporary password is 32 base64url characters');
    assert.equal((await page.locator('body').innerText()).split(password).length - 1, 1, 'raw temporary password appears exactly once (inside the dialog)');
    tempSecrets.push(password);
    return { dialog, password };
  };
  const closeTempPasswordDialog = async (page, dialog, password) => {
    await dialog.getByRole('button', { name: 'بستن', exact: true }).click();
    await dialog.waitFor({ state: 'hidden' });
    assert.equal((await page.content()).includes(password), false, 'closed temporary-password dialog leaves no password in the DOM');
    assert.equal((await page.locator('body').innerText()).includes(password), false, 'closed temporary-password dialog leaves no password in visible text');
    assert.equal(consoleTexts.some(text => text.includes(password)), false, 'console never logs the temporary password');
  };

  const approveUiMutation = async ({ method, path, action, ownerToken = ownerApiToken, approver = managerToken }) => {
    const challenge = await nextChallenge(method, path, `${action} challenge`);
    assert.equal(challenge.action, action);
    const waiting = ownerPanel.page.getByRole('dialog', { name: WAITING_TITLE, exact: true });
    await waiting.waitFor();
    assert.ok((await waiting.innerText()).includes(action), 'waiting dialog shows the operation label');
    assert.equal((await waiting.innerText()).includes('/approve'), false, 'waiting dialog shows no Telegram approval command');
    await waiting.getByText(PENDING_TEXT, { exact: true }).waitFor({ timeout: 15000 });
    const pendingRequests = tracker.requests.filter(entry => entry.method === method && entry.path === path && entry.approval === challenge.id);
    assert.ok(pendingRequests.length >= 1, 'the UI retried with X-GoldSettle-Approval while pending');
    const firstIndex = tracker.requests.indexOf(pendingRequests[0]);
    const firstRequest = tracker.requests.slice(0, firstIndex).reverse().find(entry => entry.method === method && entry.path === path && entry.approval === null);
    assert.ok(firstRequest, 'first request had no approval header');
    assert.equal(firstRequest.postData, pendingRequests[0].postData, 'approval retry replays the identical body');
    if (ownerToken !== null) {
      const ownerApprove = await h.apiApproveInPanel(host.baseUrl, ownerToken, challenge.id, {});
      assert.equal(ownerApprove.status, 403, 'requester Owner session cannot approve its own request');
      const ownerInbox = await h.apiInbox(host.baseUrl, ownerToken);
      assert.equal(ownerInbox.status, 403, 'Owner session has no Manager approval inbox');
    }
    const inbox = await h.apiInbox(host.baseUrl, managerToken);
    assert.equal(inbox.status, 200);
    const item = inbox.json.items.find(entry => entry.id === challenge.id);
    assert.ok(item, 'Manager inbox lists the pending request');
    assert.equal(item.operation, action);
    assert.equal(item.status, 'pending');
    assert.deepEqual(Object.keys(item).sort(), ['expiresAt', 'id', 'operation', 'requestedAt', 'requestedBy', 'status']);
    const approve = await h.apiApproveInPanel(host.baseUrl, approver, challenge.id, {});
    assert.equal(approve.status, 204, `independent Manager approved ${action}`);
    return { challenge, item };
  };

  const ownerLoginUi = async (page, credentials) => {
    await page.goto(env.baseUrl + '/');
    await h.waitForLogin(page);
    await h.login(page, credentials);
    await page.getByRole('heading', { name: 'صف پیام‌ها', level: 2, exact: true }).waitFor();
  };
  const openStaff = async page => {
    await page.locator('.rail-nav .rail-link').filter({ hasText: TITLE }).click();
    await page.getByRole('heading', { name: TITLE, level: 1, exact: true }).waitFor();
    await page.locator('.staff-screen table.r-table tbody tr').first().waitFor();
  };

  try {
    env = await h.createEnvironment();
    browser = await h.launch();
    const manifest = env.manifest;
    ownerCreds = manifest.panelLogins.owner;
    record.fixture = { panelPort: manifest.panelPort, database: manifest.database, stageSourceSha256: manifest.stageSourceSha256 };

    await step('static-zero-api-interception', async () => {
      const hits = h.scanForApiRouteInterception();
      assert.deepEqual(hits, [], `tests/e2e-real must not register page.route for /api/: ${hits.join('; ')}`);
      record.staticInterceptionHits = hits.length;
    });

    let baseline;
    await step('start-real-host-against-disposable-postgresql', async () => {
      host = await h.startPolicyHost(env);
      assert.equal(host.ready, true);
      const ownerLogin = await h.apiLogin(host.baseUrl, ownerCreds);
      assert.equal(ownerLogin.status, 200);
      ownerApiToken = ownerLogin.token;
      const managerLogin = await h.apiLogin(host.baseUrl, manifest.panelLogins.manager);
      assert.equal(managerLogin.status, 200);
      managerToken = managerLogin.token;
      const list = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerApiToken });
      assert.equal(list.status, 200);
      assert.equal(list.json.items.length, 6);
      for (const item of list.json.items) assert.deepEqual(Object.keys(item).sort(), ACCOUNT_VIEW_KEYS);
      assert.equal(/"(password|hash|salt|accessKey|telegramUserId|configSource|sessionToken)"\s*:/i.test(JSON.stringify(list.json)), false, 'panel-account list exposes no secret/Telegram/key fields');
      const legacy = await h.apiRequest(host.baseUrl, '/api/staff', { token: manifest.ownerToken });
      assert.equal(legacy.status, 200, 'legacy /api/staff directory preserved');
      const expectedLegacyIds = ['101', '102', '103', String(manifest.supportId), String(manifest.accountantId)].sort();
      assert.deepEqual(legacy.json.items.map(item => String(item.telegramUserId)).sort(), expectedLegacyIds, 'legacy directory lists only configured staff');
      for (const item of legacy.json.items) {
        assert.equal(item.source, 'legacy-config');
        assert.equal(item.hasAccessKey, true);
      }
      const state = await h.apiRequest(host.baseUrl, '/api/state', { token: ownerApiToken });
      assert.equal(state.status, 200);
      baseline = {
        accounts: list.json.items.length,
        legacyStaff: legacy.json.items.length,
        orders: state.json.state.orders.length,
        entries: state.json.state.entries.length,
        messages: state.json.state.messages.length,
        groups: state.json.state.groups.length,
        receiveRequests: (state.json.state.receiveRequests ?? []).length
      };
      record.baseline = baseline;
    });

    await step('e2e-auth06-42-5-non-owner-no-nav-and-direct-403', async () => {
      const nonOwners = [
        ['operator', manifest.panelLogins.operator, 'shell'],
        ['manager', manifest.panelLogins.manager, 'manager'],
        ['accountant', manifest.panelLogins.accountant, 'shell'],
        ['support', manifest.panelLogins.support, 'support']
      ];
      const observed = [];
      for (const [role, credentials, shape] of nonOwners) {
        const panel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
        panels.push(panel);
        const page = panel.page;
        await page.goto(env.baseUrl + '/');
        await h.waitForLogin(page);
        await h.login(page, credentials);
        if (shape === 'manager') {
          await page.getByRole('heading', { name: 'داشبورد تسویه', level: 2, exact: true }).waitFor();
          assert.equal(await page.locator('.rail-shell').count(), 0, 'manager keeps the plain dashboard shell');
        } else if (shape === 'support') {
          await page.locator('.access-card').waitFor();
          assert.equal(await page.locator('.rail-link').count(), 0, 'support has no tabs');
        } else {
          await page.getByRole('heading', { name: 'صف پیام‌ها', level: 2, exact: true }).waitFor();
        }
        assert.equal(await page.locator('.rail-link').filter({ hasText: TITLE }).count(), 0, `${role} has no panel-account nav item`);
        assert.equal((await page.locator('body').innerText()).includes(TITLE), false, `${role} body mentions no panel-account screen`);
        const session = await h.apiLogin(host.baseUrl, credentials);
        assert.equal(session.status, 200);
        for (const [method, apiPath, body] of [
          ['GET', '/api/panel-accounts', undefined],
          ['POST', '/api/panel-accounts', { username: 'blocked.42', displayName: 'x', primaryRole: 'operator' }],
          ['PUT', '/api/panel-accounts/00000000-0000-0000-0000-000000000001', { displayName: 'x', expectedVersion: 1 }],
          ['POST', '/api/panel-accounts/00000000-0000-0000-0000-000000000001/credential/reset', { expectedVersion: 1 }],
          ['POST', '/api/panel-accounts/00000000-0000-0000-0000-000000000001/disable', { expectedVersion: 1 }],
          ['POST', '/api/panel-accounts/00000000-0000-0000-0000-000000000001/enable', { expectedVersion: 1 }]
        ]) {
          const outcome = await h.apiRequest(host.baseUrl, apiPath, { token: session.token, method, body });
          assert.equal(outcome.status, 403, `${role} ${method} ${apiPath} must be 403 (saw ${outcome.status})`);
          assert.equal(outcome.json?.approvalRequired, undefined, 'role gate denies before any approval challenge');
        }
        const inbox = await h.apiRequest(host.baseUrl, '/api/approvals/inbox', { token: session.token });
        assert.equal(inbox.status, role === 'manager' ? 200 : 403, `${role} inbox eligibility`);
        if (role === 'manager') assert.deepEqual(inbox.json.items, []);
        if (role === 'manager') {
          assert.ok(panel.failedResponses.some(entry => entry.path === '/api/manager-reports' && entry.status === 403), 'unscoped fixture Manager fails closed on manager reports');
          cleanPanel(panel, { expected403: [{ method: 'GET', path: '/api/manager-reports' }, { method: 'GET', path: '/api/review/queue/settings' }] });
        } else {
          cleanPanel(panel);
        }
        observed.push(role);
        await panel.context.close();
        const index = panels.indexOf(panel);
        if (index >= 0) panels.splice(index, 1);
      }
      record.nonOwners = observed;
      const legacyInbox = await h.apiRequest(host.baseUrl, '/api/approvals/inbox', { token: manifest.ownerToken });
      assert.equal(legacyInbox.status, 403, 'legacy 64-char key is rejected by the in-panel approval channel');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerApiToken })).json.items.length, baseline.accounts, 'non-owner attempts created no account');
    });

    await step('owner-login-open-staff-screen', async () => {
      ownerPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(ownerPanel);
      const page = ownerPanel.page;
      page.on('console', message => consoleTexts.push(message.text()));
      page.on('dialog', async dialog => {
        confirms.push({ type: dialog.type(), message: dialog.message() });
        if (dialog.type() === 'confirm') await dialog.accept().catch(() => {});
        else await dialog.dismiss().catch(() => {});
      });
      tracker = trackPanelAccounts(page);
      await ownerLoginUi(page, ownerCreds);
      await openStaff(page);
      assert.equal((await page.locator('.staff-screen h1').innerText()).trim(), TITLE);
      assert.ok((await page.locator('.staff-screen').innerText()).includes(LEDE));
      assert.ok((await page.locator('.staff-screen').innerText()).includes(PAGE_NOTE));
      assert.equal((await page.locator('.staff-screen .panel h2').innerText()).trim(), 'حساب‌های پنل');
      assert.deepEqual((await page.locator('.staff-screen table.r-table thead th').allTextContents()).map(text => text.trim()), HEADERS);
      assert.equal(await page.locator('.staff-screen table.r-table tbody tr').count(), baseline.accounts);
      const screenText = await page.locator('.staff-screen').innerText();
      for (const forbidden of FORBIDDEN_SCREEN_TEXT) assert.equal(screenText.includes(forbidden), false, `S-16 screen must not show «${forbidden}»`);
      const ownerRow = accountRow(page, 'owner.panel');
      assert.ok((await ownerRow.innerText()).includes(OWNER_NOTE));
      assert.deepEqual(await ownerRow.locator('button').allTextContents(), ['ویرایش نام نمایشی']);
      for (const hidden of ['بازنشانی گذرواژه', 'غیرفعال کردن', 'فعال کردن', 'ویرایش']) {
        assert.equal(await ownerRow.getByRole('button', { name: hidden, exact: true }).count(), 0, `Owner row has no «${hidden}»`);
      }
      assert.equal((await accountRow(page, 'operator.temp').locator('td[data-l="وضعیت گذرواژه"]').innerText()).trim(), CRED_TEMP);
      record.screen = { rows: baseline.accounts };
    });

    let firstTemp;
    await step('e2e-auth06-42-1-create-manager-scope-additional-roles-inpanel-approval-temp-password', async () => {
      const page = ownerPanel.page;
      await page.getByRole('button', { name: 'حساب پنل جدید', exact: true }).click();
      const dialog = page.getByRole('dialog', { name: 'حساب پنل جدید', exact: true });
      await dialog.waitFor();
      assert.deepEqual(await dialog.getByLabel('نقش اصلی', { exact: true }).locator('option').evaluateAll(options => options.map(option => option.value)), ['manager', 'operator', 'accountant', 'support'], 'Owner is never grantable');
      assert.equal(await dialog.locator('input[name="telegramUserId"], input[name="telegramId"], input[name="accessKey"], input[name="key"], input[name="configSource"]').count(), 0, 'no Telegram id/access-key/config-source input');
      await dialog.getByLabel('نام کاربری', { exact: true }).fill(USER);
      await dialog.getByLabel('نام نمایشی', { exact: true }).fill(DISPLAY);
      await dialog.getByLabel('نقش اصلی', { exact: true }).selectOption('manager');
      assert.deepEqual(await dialog.locator('input[name="additionalRoles"]').evaluateAll(inputs => inputs.map(input => input.value)), ['operator', 'accountant', 'support'], 'additional-role checks never offer Owner');
      await dialog.locator('input[name="additionalRoles"][value="accountant"]').check();
      const customers = dialog.getByLabel('دامنهٔ مشتریان (اختیاری)', { exact: true });
      const groups = dialog.getByLabel('دامنهٔ گروه‌ها (اختیاری)', { exact: true });
      await waitFor(async () => (await customers.locator('option').evaluateAll(options => options.map(option => option.value))).includes('12'), 'customer 12 option');
      await waitFor(async () => (await groups.locator('option').evaluateAll(options => options.map(option => option.value))).includes('-1201'), 'group -1201 option');
      await customers.selectOption(['12']);
      await groups.selectOption(['-1201']);
      await dialog.getByRole('button', { name: 'ایجاد حساب پنل', exact: true }).click();

      await approveUiMutation({ method: 'POST', path: '/api/panel-accounts', action: 'ایجاد حساب پنل' });
      const { dialog: tempDialog, password } = await readTempPasswordDialog(page);
      firstTemp = password;
      await closeTempPasswordDialog(page, tempDialog, firstTemp);
      await dialog.waitFor({ state: 'hidden' });
      await page.getByText(CREATE_NOTICE, { exact: true }).waitFor();
      const row = accountRow(page, USER);
      await row.waitFor();
      assert.equal((await row.locator('td[data-l="نام نمایشی"]').innerText()).trim(), DISPLAY);
      assert.equal((await row.locator('td[data-l="نقش اصلی"]').innerText()).trim(), 'مدیر');
      assert.equal((await row.locator('td[data-l="نقش‌های اضافه"]').innerText()).trim(), 'حسابدار');
      assert.equal((await row.locator('td[data-l="دامنهٔ مشتریان"]').innerText()).trim(), '12');
      assert.equal((await row.locator('td[data-l="دامنهٔ گروه‌ها"]').innerText()).trim(), '-1201');
      assert.equal((await row.locator('td[data-l="وضعیت گذرواژه"]').innerText()).trim(), CRED_TEMP);

      const posts = tracker.requests.filter(entry => entry.method === 'POST' && entry.path === '/api/panel-accounts');
      assert.ok(posts.length >= 2);
      assert.equal(posts[0].approval, null);
      assert.equal(posts[0].postData, posts.at(-1).postData, 'approval retry replays the identical body');
      assert.deepEqual(JSON.parse(posts.at(-1).postData), {
        username: USER, displayName: DISPLAY, primaryRole: 'manager',
        additionalRoles: ['accountant'], customerScope: ['12'], groupScope: [-1201]
      });
      const created201 = tracker.responses.filter(entry => entry.method === 'POST' && entry.path === '/api/panel-accounts' && entry.status === 201).at(-1);
      assert.ok(created201);
      assert.equal(created201.body.temporaryPassword, firstTemp);
      assert.equal(created201.body.account.mustChangePassword, true);
      assert.equal(/"(hash|salt|accessKey|telegramUserId|configSource)"\s*:/i.test(JSON.stringify(created201.body)), false, 'create response carries no hash/key/Telegram fields');

      const list = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerApiToken });
      const created = list.json.items.find(item => item.username === USER);
      accountId = created.id;
      assert.equal(created.primaryRole, 'manager');
      assert.deepEqual(created.additionalRoles, ['accountant']);
      assert.deepEqual(created.customerScope, ['12']);
      assert.deepEqual(created.groupScope, [-1201]);
      assert.equal(created.active, true);
      assert.equal(created.hasCredential, true);
      assert.equal(created.mustChangePassword, true);
      assert.equal(created.version, 1);

      // Created Manager logs in with the one-time temporary password in the real browser,
      // changes it on the forced-change screen, then reaches only its explicit scope.
      const managerPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(managerPanel);
      const page2 = managerPanel.page;
      await page2.goto(env.baseUrl + '/');
      await h.waitForLogin(page2);
      await h.login(page2, { username: USER, password: firstTemp, role: 'manager' });
      await page2.getByRole('heading', { name: 'تغییر گذرواژه', level: 1, exact: true }).waitFor();
      await page2.getByLabel('گذرواژهٔ فعلی', { exact: true }).fill(firstTemp);
      await page2.getByLabel('گذرواژهٔ جدید', { exact: true }).fill(NEW_PASSWORD);
      await page2.getByLabel('تکرار گذرواژهٔ جدید', { exact: true }).fill(NEW_PASSWORD);
      await page2.getByRole('button', { name: 'ذخیرهٔ گذرواژه', exact: true }).click();
      await page2.getByRole('heading', { name: 'داشبورد تسویه', level: 2, exact: true }).waitFor();
      assertNoSecretsInSnapshot(await storageSnapshot(page2), [firstTemp, NEW_PASSWORD], 'manager shell after forced change');
      cleanPanel(managerPanel);
      await managerPanel.context.close();
      const panelIndex = panels.indexOf(managerPanel);
      if (panelIndex >= 0) panels.splice(panelIndex, 1);

      assert.equal((await h.apiLogin(host.baseUrl, { username: USER, password: firstTemp, role: 'manager' })).status, 401, 'old temporary password rejected after first change');
      const managerLogin = await h.apiLogin(host.baseUrl, { username: USER, password: NEW_PASSWORD, role: 'manager' });
      assert.equal(managerLogin.status, 200);
      const mgrToken = managerLogin.token;
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: mgrToken })).status, 200);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/policies?customer=12&due=2026-01-15', { token: mgrToken })).status, 200, 'explicit customer scope 12 allowed');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/policies?customer=21&due=2026-01-15', { token: mgrToken })).status, 403, 'customer outside explicit scope denied');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: mgrToken })).status, 403, 'Manager cannot manage panel accounts');
      const accountantLogin = await h.apiLogin(host.baseUrl, { username: USER, password: NEW_PASSWORD, role: 'accountant' });
      assert.equal(accountantLogin.status, 200, 'additional role accountant logs in');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: accountantLogin.token })).status, 200);
      for (const role of ['operator', 'support', 'owner']) {
        assert.equal((await h.apiLogin(host.baseUrl, { username: USER, password: NEW_PASSWORD, role })).status, 401, `unassigned role ${role} rejected`);
      }
      record.created = { username: USER, roles: created.additionalRoles, customerScope: created.customerScope, groupScope: created.groupScope };
    });

    let resetTemp;
    await step('e2e-auth06-42-2-temp-password-dialog-once-reset-invalidates-no-secrets', async () => {
      const page = ownerPanel.page;
      const beforeLogin = await h.apiLogin(host.baseUrl, { username: USER, password: NEW_PASSWORD, role: 'manager' });
      assert.equal(beforeLogin.status, 200);
      const oldSession = beforeLogin.token;
      const confirmBefore = confirms.length;
      await accountRow(page, USER).getByRole('button', { name: 'بازنشانی گذرواژه', exact: true }).click();
      await waitFor(() => confirms.length === confirmBefore + 1, 'reset confirm');
      assert.equal(confirms.at(-1).message, 'با بازنشانی گذرواژه، گذرواژهٔ قبلی نامعتبر و همهٔ نشست‌های این حساب فوراً قطع می‌شود.');
      await approveUiMutation({ method: 'POST', path: `/api/panel-accounts/${accountId}/credential/reset`, action: 'بازنشانی گذرواژهٔ حساب پنل' });
      const { dialog: tempDialog, password } = await readTempPasswordDialog(page);
      resetTemp = password;
      assert.notEqual(resetTemp, firstTemp, 'reset issues a fresh temporary password');
      // Copy behaviour preserved: either the copied note or the manual-copy fallback appears.
      await tempDialog.getByRole('button', { name: 'کپی گذرواژه', exact: true }).click();
      await waitFor(async () => (await tempDialog.locator('[role="status"], [role="alert"]').count()) > 0, 'copy feedback shown');
      const copyFeedback = (await tempDialog.locator('[role="status"], [role="alert"]').allTextContents()).join(' ');
      assert.ok(copyFeedback.includes('گذرواژه کپی شد.') || copyFeedback.includes('کپی خودکار ممکن نیست؛ گذرواژه را انتخاب و کپی کنید.'), `copy feedback is a real outcome (${copyFeedback})`);
      await closeTempPasswordDialog(page, tempDialog, resetTemp);
      await page.getByText('گذرواژهٔ موقت بازنشانی شد.', { exact: true }).waitFor();
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: oldSession })).status, 401, 'reset revokes existing sessions immediately');
      assert.equal((await h.apiLogin(host.baseUrl, { username: USER, password: NEW_PASSWORD, role: 'manager' })).status, 401, 'previous password invalid after reset');
      const tempLogin = await h.apiLogin(host.baseUrl, { username: USER, password: resetTemp, role: 'manager' });
      assert.equal(tempLogin.status, 200);
      assert.equal(tempLogin.json.mustChangePassword, true, 'reset sets mustChangePassword');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: tempLogin.token })).status, 403, 'forced-change gate blocks panel data');
      const list = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerApiToken });
      const listed = list.json.items.find(item => item.id === accountId);
      assert.equal(listed.hasCredential, true);
      assert.equal(listed.mustChangePassword, true);
      assertNoSecretText(JSON.stringify(list.json), tempSecrets, 'GET /api/panel-accounts');
      assert.equal(consoleTexts.some(text => tempSecrets.some(secret => text.includes(secret))), false, 'console never logs a temporary password');
      const snapshot = await storageSnapshot(page);
      assertNoSecretsInSnapshot(snapshot, tempSecrets, 'Owner screen after reset');
      record.reset = { fresh: true, oldSession401: true, oldPassword401: true, copyFeedback: true };
    });

    await step('e2e-auth06-42-3-edit-scope-role-revocation-stale-duplicate-no-scope-inline-errors', async () => {
      const page = ownerPanel.page;
      const tempLogin = await h.apiLogin(host.baseUrl, { username: USER, password: resetTemp, role: 'manager' });
      assert.equal(tempLogin.status, 200);
      const accountantLogin = await h.apiLogin(host.baseUrl, { username: USER, password: resetTemp, role: 'accountant' });
      assert.equal(accountantLogin.status, 200);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: accountantLogin.token })).status, 403, 'forced-change gate applies to additional roles too');
      await accountRow(page, USER).getByRole('button', { name: 'ویرایش', exact: true }).click();
      const dialog = page.getByRole('dialog', { name: 'ویرایش حساب پنل', exact: true });
      await dialog.waitFor();
      assert.equal(await dialog.locator('input[name="username"], input[name="telegramUserId"], input[name="accessKey"]').count(), 0, 'no editable username/Telegram/key field');
      assert.deepEqual(await dialog.getByLabel('نقش اصلی', { exact: true }).locator('option').evaluateAll(options => options.map(option => option.value)), ['manager', 'operator', 'accountant', 'support']);
      await dialog.getByLabel('نام نمایشی', { exact: true }).fill(DISPLAY_EDIT);
      await dialog.locator('input[name="additionalRoles"][value="accountant"]').uncheck();
      await dialog.locator('input[name="additionalRoles"][value="support"]').check();
      const customers = dialog.getByLabel('دامنهٔ مشتریان (اختیاری)', { exact: true });
      const groups = dialog.getByLabel('دامنهٔ گروه‌ها (اختیاری)', { exact: true });
      await waitFor(async () => (await customers.locator('option').evaluateAll(options => options.map(option => option.value))).includes('21'), 'customer 21 option');
      await customers.selectOption(['21']);
      await groups.selectOption([]);
      await dialog.getByRole('button', { name: 'ذخیرهٔ تغییرات', exact: true }).click();
      await approveUiMutation({ method: 'PUT', path: `/api/panel-accounts/${accountId}`, action: 'ویرایش حساب پنل' });
      await dialog.waitFor({ state: 'hidden' });
      await page.getByText(EDIT_NOTICE, { exact: true }).waitFor();
      await waitFor(async () => (await accountRow(page, USER).locator('td[data-l="دامنهٔ مشتریان"]').innerText()).trim() === '21', 'scope updated in row');
      const row = accountRow(page, USER);
      assert.equal((await row.locator('td[data-l="نام نمایشی"]').innerText()).trim(), DISPLAY_EDIT);
      assert.equal((await row.locator('td[data-l="نقش‌های اضافه"]').innerText()).trim(), 'پشتیبان');
      assert.equal((await row.locator('td[data-l="دامنهٔ گروه‌ها"]').innerText()).trim(), '—');
      const puts = tracker.requests.filter(entry => entry.method === 'PUT' && entry.path === `/api/panel-accounts/${accountId}`);
      assert.ok(puts.length >= 2);
      assert.deepEqual(JSON.parse(puts[0].postData), {
        displayName: DISPLAY_EDIT, primaryRole: 'manager', additionalRoles: ['support'],
        customerScope: ['21'], groupScope: [], expectedVersion: 2
      });
      assert.equal(puts[0].postData, puts.at(-1).postData);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: tempLogin.token })).status, 401, 'edited account session revoked immediately');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: accountantLogin.token })).status, 401, 'edited account additional-role session revoked immediately');
      // The reset credential still requires a first-login change; complete it through the real API.
      const freshManager = await h.apiLogin(host.baseUrl, { username: USER, password: resetTemp, role: 'manager' });
      assert.equal(freshManager.status, 200);
      assert.equal(freshManager.json.mustChangePassword, true);
      const changeAgain = await h.apiRequest(host.baseUrl, '/api/auth/password/change', {
        token: freshManager.token, method: 'POST', body: { currentPassword: resetTemp, newPassword: NEW_PASSWORD }
      });
      assert.equal(changeAgain.status, 200, 'forced change after reset completes');
      const scopedManager = await h.apiLogin(host.baseUrl, { username: USER, password: NEW_PASSWORD, role: 'manager' });
      assert.equal(scopedManager.status, 200);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/policies?customer=21&due=2026-01-15', { token: scopedManager.token })).status, 200, 'new scope 21 allowed');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/policies?customer=12&due=2026-01-15', { token: scopedManager.token })).status, 403, 'old scope 12 denied');
      assert.equal((await h.apiLogin(host.baseUrl, { username: USER, password: NEW_PASSWORD, role: 'accountant' })).status, 401, 'removed additional role accountant rejected');
      assert.equal((await h.apiLogin(host.baseUrl, { username: USER, password: NEW_PASSWORD, role: 'support' })).status, 200, 'new additional role support logs in');

      // Manager with empty explicit scope is allowed to be created but fails closed (no implicit all-customers).
      await page.getByRole('button', { name: 'حساب پنل جدید', exact: true }).click();
      const createDialog = page.getByRole('dialog', { name: 'حساب پنل جدید', exact: true });
      await createDialog.waitFor();
      await createDialog.getByLabel('نام کاربری', { exact: true }).fill(UNSCOPED);
      await createDialog.getByLabel('نام نمایشی', { exact: true }).fill('مدیر بدون دامنه ۴۲');
      await createDialog.getByLabel('نقش اصلی', { exact: true }).selectOption('manager');
      await createDialog.getByRole('button', { name: 'ایجاد حساب پنل', exact: true }).click();
      await approveUiMutation({ method: 'POST', path: '/api/panel-accounts', action: 'ایجاد حساب پنل' });
      const { dialog: unscopedTempDialog, password: unscopedTemp } = await readTempPasswordDialog(page);
      await closeTempPasswordDialog(page, unscopedTempDialog, unscopedTemp);
      await createDialog.waitFor({ state: 'hidden' });
      const unscopedLogin = await h.apiLogin(host.baseUrl, { username: UNSCOPED, password: unscopedTemp, role: 'manager' });
      assert.equal(unscopedLogin.status, 200);
      const change = await h.apiRequest(host.baseUrl, '/api/auth/password/change', {
        token: unscopedLogin.token, method: 'POST', body: { currentPassword: unscopedTemp, newPassword: UNSCOPED_PASS }
      });
      assert.equal(change.status, 200, 'forced change completes for the unscoped Manager');
      const unscopedManager = await h.apiLogin(host.baseUrl, { username: UNSCOPED, password: UNSCOPED_PASS, role: 'manager' });
      assert.equal(unscopedManager.status, 200);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: unscopedManager.token })).status, 200, 'reduced manager state still allowed');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/policies?customer=12&due=2026-01-15', { token: unscopedManager.token })).status, 403, 'unscoped Manager fails closed on every customer');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/policies?customer=21&due=2026-01-15', { token: unscopedManager.token })).status, 403, 'no implicit all-customers scope');

      // Stale version: out-of-band approved update bumps the version; the open UI dialog 409s inline.
      const beforeBump = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerApiToken });
      const current = beforeBump.json.items.find(item => item.id === accountId);
      assert.equal(current.version, 3);
      const bump = await apiPanelRequest(ownerApiToken, 'PUT', `/api/panel-accounts/${accountId}`, { displayName: 'مدیر آزمایشی ۴۲ ویرایش ۲', expectedVersion: 3 });
      assert.equal(bump.retry.status, 200);
      assert.equal(bump.retry.json.account.version, 4);
      await accountRow(page, USER).getByRole('button', { name: 'ویرایش', exact: true }).click();
      await dialog.waitFor();
      await dialog.getByLabel('نام نمایشی', { exact: true }).fill('نام قدیمی');
      await dialog.getByRole('button', { name: 'ذخیرهٔ تغییرات', exact: true }).click();
      const staleChallenge = await nextChallenge('PUT', `/api/panel-accounts/${accountId}`, 'stale challenge');
      const staleWaiting = page.getByRole('dialog', { name: WAITING_TITLE, exact: true });
      await staleWaiting.waitFor();
      await staleWaiting.getByText(PENDING_TEXT, { exact: true }).waitFor({ timeout: 15000 });
      assert.equal((await h.apiApproveInPanel(host.baseUrl, managerToken, staleChallenge.id, {})).status, 204);
      await dialog.getByText(STALE_ERROR, { exact: true }).waitFor();
      assert.equal(await dialog.isVisible(), true, 'stale edit keeps the dialog open');
      await dialog.getByRole('button', { name: 'انصراف', exact: true }).click();
      await dialog.waitFor({ state: 'hidden' });

      // Reload (memory-only session) and re-open the staff screen with fresh versions.
      await page.reload();
      await h.waitForLogin(page);
      await h.login(page, ownerCreds);
      await page.getByRole('heading', { name: 'صف پیام‌ها', level: 2, exact: true }).waitFor();
      await openStaff(page);

      // Duplicate username: real 409 inline after approval.
      await page.getByRole('button', { name: 'حساب پنل جدید', exact: true }).click();
      await createDialog.waitFor();
      await createDialog.getByLabel('نام کاربری', { exact: true }).fill('owner.panel');
      await createDialog.getByLabel('نام نمایشی', { exact: true }).fill('نام کاربری تکراری');
      await createDialog.getByRole('button', { name: 'ایجاد حساب پنل', exact: true }).click();
      await approveUiMutation({ method: 'POST', path: '/api/panel-accounts', action: 'ایجاد حساب پنل' });
      await createDialog.getByText(DUP_ERROR, { exact: true }).waitFor();
      assert.equal(await createDialog.isVisible(), true);
      await createDialog.getByRole('button', { name: 'انصراف', exact: true }).click();
      await createDialog.waitFor({ state: 'hidden' });

      // Client-side validation never reaches the API (invalid/empty fields, tampered Owner role).
      const postsBefore = tracker.requests.filter(entry => entry.method === 'POST' && entry.path === '/api/panel-accounts').length;
      await page.getByRole('button', { name: 'حساب پنل جدید', exact: true }).click();
      await createDialog.waitFor();
      await createDialog.getByRole('button', { name: 'ایجاد حساب پنل', exact: true }).click();
      await createDialog.getByText('نام کاربری الزامی است.', { exact: true }).waitFor();
      await createDialog.getByLabel('نام کاربری', { exact: true }).fill('bad name');
      await createDialog.getByLabel('نام نمایشی', { exact: true }).fill('نام');
      await createDialog.getByRole('button', { name: 'ایجاد حساب پنل', exact: true }).click();
      await createDialog.getByText('نام کاربری باید بدون فاصله و حداکثر ۶۴ نویسه باشد.', { exact: true }).waitFor();
      await createDialog.getByLabel('نام کاربری', { exact: true }).fill('valid.42');
      await createDialog.getByLabel('نام نمایشی', { exact: true }).fill('');
      await createDialog.getByRole('button', { name: 'ایجاد حساب پنل', exact: true }).click();
      await createDialog.getByText('نام نمایشی الزامی است.', { exact: true }).waitFor();
      await createDialog.getByLabel('نام نمایشی', { exact: true }).fill('نقش نامعتبر');
      await createDialog.getByLabel('نقش اصلی', { exact: true }).evaluate(select => {
        const option = document.createElement('option');
        option.value = 'owner'; option.textContent = 'مالک';
        select.appendChild(option);
      });
      await createDialog.getByLabel('نقش اصلی', { exact: true }).selectOption('owner');
      await createDialog.getByRole('button', { name: 'ایجاد حساب پنل', exact: true }).click();
      await createDialog.getByText('نقش اصلی معتبر نیست.', { exact: true }).waitFor();
      assert.equal(tracker.requests.filter(entry => entry.method === 'POST' && entry.path === '/api/panel-accounts').length, postsBefore, 'invalid form values never reach the API');
      await createDialog.getByRole('button', { name: 'انصراف', exact: true }).click();
      await createDialog.waitFor({ state: 'hidden' });

      // Server-side strict validation: Owner role/additional Owner/Telegram-id/key/config-source/
      // positive-group/duplicate-role bodies are rejected 400 after the independent Manager approval
      // and create nothing (the sensitive route always challenges first).
      for (const body of [
        { username: 'bad.owner', displayName: 'x', primaryRole: 'owner' },
        { username: 'bad.addowner', displayName: 'x', primaryRole: 'operator', additionalRoles: ['owner'] },
        { username: 'bad.telegram', displayName: 'x', primaryRole: 'operator', telegramUserId: '12345' },
        { username: 'bad.accesskey', displayName: 'x', primaryRole: 'operator', accessKey: 'x' },
        { username: 'bad.configsrc', displayName: 'x', primaryRole: 'operator', configSource: 'config' },
        { username: 'bad.group', displayName: 'x', primaryRole: 'operator', groupScope: [1201] },
        { username: 'bad.dup', displayName: 'x', primaryRole: 'operator', additionalRoles: ['operator'] }
      ]) {
        const outcome = await apiPanelRequest(ownerApiToken, 'POST', '/api/panel-accounts', body);
        assert.equal(outcome.retry.status, 400, `strict create validation rejects ${JSON.stringify(body)} (saw ${outcome.retry.status})`);
      }
      const afterNegatives = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerApiToken });
      assert.equal(afterNegatives.json.items.some(item => String(item.username).startsWith('bad.')), false, 'invalid create bodies created nothing');
      record.edit = { revoked: true, stale409: true, duplicate409: true, unscopedFailClosed: true, clientValidation: true, strictServer400: true };
    });

    await step('e2e-auth06-42-4-legacy-staff-unchanged-and-owner-protected', async () => {
      const page = ownerPanel.page;
      // Legacy config tokens still authenticate the unchanged legacy direct-API path.
      for (const [label, token] of [
        ['owner', manifest.ownerToken], ['operator', manifest.operatorToken], ['manager', manifest.managerToken],
        ['support', manifest.supportToken], ['accountant', manifest.accountantToken]
      ]) {
        assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token })).status, 200, `untouched legacy config ${label} token still 200`);
      }
      const legacy = await h.apiRequest(host.baseUrl, '/api/staff', { token: manifest.ownerToken });
      assert.equal(legacy.status, 200);
      assert.equal(legacy.json.items.length, baseline.legacyStaff, 'legacy staff directory count unchanged');
      assert.equal(legacy.json.items.some(item => item.username || item.telegramUserId === USER), false, 'panel accounts are never listed in the legacy staff directory');
      const legacyText = JSON.stringify(legacy.json);
      assert.equal(legacyText.includes(USER) || legacyText.includes(UNSCOPED), false, 'no legacy access key/directory row exists for panel accounts');

      // Owner row protection: API rejects reset/disable/role/scope/active even after approval.
      const ownerId = (await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerApiToken })).json.items.find(item => item.username === 'owner.panel').id;
      const ownerReset = await apiPanelRequest(ownerApiToken, 'POST', `/api/panel-accounts/${ownerId}/credential/reset`, { expectedVersion: 1 });
      assert.equal(ownerReset.retry.status, 400);
      assert.equal(ownerReset.retry.json.error, OWNER_RESET_ERROR);
      const ownerDisable = await apiPanelRequest(ownerApiToken, 'POST', `/api/panel-accounts/${ownerId}/disable`, { expectedVersion: 1 });
      assert.equal(ownerDisable.retry.status, 400);
      assert.ok(ownerDisable.retry.json.error.includes('مالک'));
      for (const body of [{ primaryRole: 'operator', expectedVersion: 1 }, { additionalRoles: ['operator'], expectedVersion: 1 }, { customerScope: ['12'], expectedVersion: 1 }, { active: false, expectedVersion: 1 }]) {
        const outcome = await apiPanelRequest(ownerApiToken, 'PUT', `/api/panel-accounts/${ownerId}`, body);
        assert.equal(outcome.retry.status, 400, `Owner change ${JSON.stringify(body)} rejected`);
      }
      const ownerRow = accountRow(page, 'owner.panel');
      assert.ok((await ownerRow.innerText()).includes(OWNER_NOTE));
      assert.deepEqual(await ownerRow.locator('button').allTextContents(), ['ویرایش نام نمایشی']);

      // Owner display-name-only edit through the real UI: only display name; approval; session revoked.
      await ownerRow.getByRole('button', { name: 'ویرایش نام نمایشی', exact: true }).click();
      const ownerDialog = page.getByRole('dialog', { name: 'ویرایش نام نمایشی مالک', exact: true });
      await ownerDialog.waitFor();
      assert.equal(await ownerDialog.locator('input').count(), 1, 'Owner edit dialog has only the display name input');
      assert.equal(await ownerDialog.locator('select, input[type="checkbox"], input[name="additionalRoles"]').count(), 0, 'Owner edit dialog has no role/scope/additional-role controls');
      await ownerDialog.getByLabel('نام نمایشی', { exact: true }).fill(OWNER_NEW_DISPLAY);
      await ownerDialog.getByRole('button', { name: 'ذخیرهٔ تغییرات', exact: true }).click();
      const ownerChallenge = await nextChallenge('PUT', `/api/panel-accounts/${ownerId}`, 'Owner display-name challenge');
      const ownerWaiting = page.getByRole('dialog', { name: WAITING_TITLE, exact: true });
      await ownerWaiting.waitFor();
      await ownerWaiting.getByText(PENDING_TEXT, { exact: true }).waitFor({ timeout: 15000 });
      assert.equal((await h.apiApproveInPanel(host.baseUrl, managerToken, ownerChallenge.id, {})).status, 204);
      await page.getByRole('heading', { name: 'ورود به پنل', level: 1, exact: true }).waitFor({ timeout: 20000 });
      await page.getByText('نشست شما منقضی شده است؛ دوباره وارد شوید.', { exact: true }).waitFor();
      await h.login(page, ownerCreds);
      await waitFor(async () => (await page.locator('.staff-screen h1').count()) > 0 ||
        (await page.getByRole('heading', { name: 'صف پیام‌ها', level: 2, exact: true }).count()) > 0, 'post-login view');
      if ((await page.locator('.staff-screen h1').count()) === 0) await openStaff(page);
      await page.locator('.staff-screen table.r-table tbody tr').first().waitFor();
      assert.equal((await accountRow(page, 'owner.panel').locator('td[data-l="نام نمایشی"]').innerText()).trim(), OWNER_NEW_DISPLAY);
      assert.equal((await accountRow(page, 'owner.panel').locator('td[data-l="نقش اصلی"]').innerText()).trim(), 'مالک');
      assert.equal((await accountRow(page, 'owner.panel').locator('td[data-l="وضعیت"]').innerText()).trim(), 'فعال');
      record.legacyOwner = { legacyTokens200: true, ownerProtected: true, ownerDisplayEdited: true };
    });

    await step('e2e-auth06-42-5-cancelled-changed-body-missing-approval-no-change', async () => {
      const page = ownerPanel.page;
      const ownerFresh = await h.apiLogin(host.baseUrl, ownerCreds);
      assert.equal(ownerFresh.status, 200);
      const ownerToken = ownerFresh.token;
      const before = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerToken });
      const versionBefore = before.json.items.find(item => item.id === accountId).version;

      // Cancel from the waiting dialog: no change, pending request disappears, approve -> 409.
      const confirmBefore = confirms.length;
      await accountRow(page, USER).getByRole('button', { name: 'بازنشانی گذرواژه', exact: true }).click();
      await waitFor(() => confirms.length === confirmBefore + 1, 'cancel-flow confirm');
      const cancelChallenge = await nextChallenge('POST', `/api/panel-accounts/${accountId}/credential/reset`, 'cancel challenge');
      const waiting = page.getByRole('dialog', { name: WAITING_TITLE, exact: true });
      await waiting.waitFor();
      await waiting.getByText(PENDING_TEXT, { exact: true }).waitFor({ timeout: 15000 });
      await waiting.getByRole('button', { name: 'لغو درخواست', exact: true }).click();
      await waiting.waitFor({ state: 'hidden' });
      await page.getByText(CANCELED_ERROR, { exact: true }).waitFor();
      assert.equal((await h.apiInbox(host.baseUrl, managerToken)).json.items.some(item => item.id === cancelChallenge.id), false, 'cancelled request removed from inbox');
      assert.equal((await h.apiApproveInPanel(host.baseUrl, managerToken, cancelChallenge.id, {})).status, 409, 'cancelled request cannot be approved');
      const afterCancel = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerToken });
      assert.equal(afterCancel.json.items.find(item => item.id === accountId).version, versionBefore, 'cancel changed nothing');

      // Changed body with an approved id fails closed (no mutation); the exact intent still
      // consumes the single-use approval once, and any replay fails closed.
      const bodyA = { username: 'changed.body.42', displayName: 'بدنهٔ اصلی', primaryRole: 'operator' };
      const bodyB = { username: 'changed.body.42', displayName: 'بدنهٔ تغییر‌یافته', primaryRole: 'operator' };
      const first = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerToken, method: 'POST', body: bodyA });
      assert.equal(first.status, 403);
      const approvalId = first.json.approval.id;
      assert.equal((await h.apiApproveInPanel(host.baseUrl, managerToken, approvalId, {})).status, 204);
      const changed = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerToken, method: 'POST', body: bodyB, headers: { 'X-GoldSettle-Approval': approvalId } });
      assert.equal(changed.status, 403, 'changed body with approved id is rejected');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerToken })).json.items.some(item => item.username === 'changed.body.42'), false, 'changed-body attempt created nothing');
      const exact = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerToken, method: 'POST', body: bodyA, headers: { 'X-GoldSettle-Approval': approvalId } });
      assert.equal(exact.status, 201, 'exact intent executes once with the approved id');
      assert.equal(exact.json.account.displayName, 'بدنهٔ اصلی', 'only the approved exact body is applied');
      if (exact.json.temporaryPassword) tempSecrets.push(exact.json.temporaryPassword);
      const replay = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerToken, method: 'POST', body: bodyA, headers: { 'X-GoldSettle-Approval': approvalId } });
      assert.equal(replay.status, 403, 'replay of the consumed approval is rejected');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerToken })).json.items.filter(item => item.username === 'changed.body.42').length, 1, 'single-use approval created exactly one account');

      // Missing approval on the real API leaves state unchanged.
      const missing = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerToken, method: 'POST', body: { username: 'missing.approval.42', displayName: 'بدون تأیید', primaryRole: 'operator' } });
      assert.equal(missing.status, 403);
      assert.equal(missing.json.approvalRequired, true);
      assert.equal((await h.apiRequest(host.baseUrl, `/api/approvals/${missing.json.approval.id}/cancel`, { token: ownerToken, method: 'POST' })).status, 204);
      const retryMissing = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerToken, method: 'POST', body: { username: 'missing.approval.42', displayName: 'بدون تأیید', primaryRole: 'operator' }, headers: { 'X-GoldSettle-Approval': missing.json.approval.id } });
      assert.equal(retryMissing.status, 403, 'cancelled approval cannot authorize');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerToken })).json.items.some(item => item.username === 'missing.approval.42'), false);
      record.approvals = { cancelNoChange: true, changedBody403: true, missingApproval403: true };
    });

    await step('e2e-auth06-42-6-restart-persistence-dark-mobile-clean', async () => {
      assert.equal(tracker.responses.filter(entry => entry.path.startsWith('/api/panel-accounts') && entry.status === 403)
        .every(entry => entry.body && (entry.body.approvalRequired === true || entry.body.approvalPending === true)), true, 'every 403 is a real approval challenge/pending');
      assert.equal(tracker.responses.filter(entry => entry.path.startsWith('/api/panel-accounts') && entry.status === 409)
        .every(entry => entry.body && typeof entry.body.error === 'string'), true, '409 conflicts carry the real server error');
      const excluded = cleanPanel(ownerPanel, {
        challenge403: [{ path: '/api/panel-accounts*' }],
        conflict409: [{ method: 'PUT', path: '/api/panel-accounts*' }, { method: 'POST', path: '/api/panel-accounts' }],
        unauthorized401: [{ method: 'GET', path: '/api/state' }, { method: 'GET', path: '/api/panel-accounts' }, { method: 'GET', path: '/api/customers' }]
      });
      record.ownerClean = { excluded, challenges: claimedChallenges.size };
      await ownerPanel.context.close();
      const index = panels.indexOf(ownerPanel);
      if (index >= 0) panels.splice(index, 1);
      ownerPanel = null;

      const preOwner = await h.apiLogin(host.baseUrl, ownerCreds);
      assert.equal(preOwner.status, 200);
      const before = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: preOwner.token });
      const stateBefore = await h.apiRequest(host.baseUrl, '/api/state', { token: preOwner.token });
      const activity = (stateBefore.json.state.activity ?? []).filter(item => String(item.kind).startsWith('panel_account_'));
      const activityText = JSON.stringify(activity);
      for (const kind of ['panel_account_created', 'panel_account_updated', 'panel_account_credential_reset']) {
        assert.match(activityText, new RegExp(kind), `audit contains ${kind}`);
      }
      assertNoSecretText(JSON.stringify(stateBefore.json), tempSecrets, 'GET /api/state');
      assert.equal(/"password"\s*:|temporaryPassword|[0-9a-f]{64}/i.test(activityText), false, 'panel_account audit rows carry no password/hash/key material');
      const snapshot = stateBefore.json.state;
      assert.equal(snapshot.orders.length, baseline.orders, 'orders untouched');
      assert.equal(snapshot.entries.length, baseline.entries, 'entries untouched');
      assert.equal(snapshot.messages.length, baseline.messages, 'messages untouched');
      assert.equal(snapshot.groups.length, baseline.groups, 'groups untouched');
      assert.equal((snapshot.receiveRequests ?? []).length, baseline.receiveRequests, 'receive requests untouched');

      await host.stop();
      host = await h.startPolicyHost(env);
      assert.equal(host.ready, true, 'real host restarted');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerApiToken })).status, 401, 'pre-restart session is 401');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: preOwner.token })).status, 401, 'pre-restart session is invalidated by restart');
      const freshOwner = await h.apiLogin(host.baseUrl, ownerCreds);
      assert.equal(freshOwner.status, 200);
      const after = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: freshOwner.token });
      const persisted = after.json.items.find(item => item.id === accountId);
      assert.ok(persisted, 'panel account persisted across restart');
      assert.equal(persisted.displayName, 'مدیر آزمایشی ۴۲ ویرایش ۲');
      assert.equal(persisted.primaryRole, 'manager');
      assert.deepEqual(persisted.additionalRoles, ['support']);
      assert.deepEqual(persisted.customerScope, ['21']);
      assert.deepEqual(persisted.groupScope, []);
      assert.equal(persisted.active, true);
      assert.equal(persisted.mustChangePassword, false, 'changed password persists as non-temporary across restart');
      assert.equal(persisted.version, before.json.items.find(item => item.id === accountId).version);
      const unscopedAfter = after.json.items.find(item => item.username === UNSCOPED);
      assert.ok(unscopedAfter, 'unscoped Manager persisted across restart');
      assert.deepEqual(unscopedAfter.customerScope, []);
      assert.equal((await h.apiLogin(host.baseUrl, { username: UNSCOPED, password: UNSCOPED_PASS, role: 'manager' })).status, 200, 'unscoped Manager password persisted across restart');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: manifest.operatorToken })).status, 200, 'untouched legacy Operator token valid after restart');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/staff', { token: manifest.ownerToken })).json.items.length, baseline.legacyStaff, 'legacy staff directory unchanged after restart');

      // Fresh owner desktop after restart: persisted rows visible, no secret in DOM.
      const desktop = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(desktop);
      await ownerLoginUi(desktop.page, ownerCreds);
      await openStaff(desktop.page);
      assert.ok((await accountRow(desktop.page, USER).innerText()).includes('مدیر آزمایشی ۴۲ ویرایش ۲'));
      assert.equal((await accountRow(desktop.page, USER).locator('td[data-l="دامنهٔ مشتریان"]').innerText()).trim(), '21');
      assertNoSecretsInSnapshot(await storageSnapshot(desktop.page), tempSecrets, 'owner desktop DOM after restart');
      cleanPanel(desktop);
      await desktop.context.close();

      // Dark theme: clean render, no overflow.
      const dark = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'dark' });
      panels.push(dark);
      await ownerLoginUi(dark.page, ownerCreds);
      await openStaff(dark.page);
      assert.equal(await dark.page.evaluate(() => matchMedia('(prefers-color-scheme: dark)').matches), true, 'dark scheme active');
      const darkBg = await dark.page.evaluate(() => getComputedStyle(document.body).backgroundColor);
      assert.notEqual(darkBg, 'rgb(244, 241, 234)', 'dark surface is not the light paper color');
      assert.equal(await dark.page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true, 'no dark desktop overflow');
      cleanPanel(dark);
      await dark.context.close();

      // Mobile 390px: drawer → staff cards → no overflow → clean console.
      const mobile = await h.openPanel(browser, env.baseUrl, { width: 390, height: 844, colorScheme: 'light' });
      panels.push(mobile);
      const mobilePage = mobile.page;
      await mobilePage.goto(env.baseUrl + '/');
      await h.waitForLogin(mobilePage);
      await h.login(mobilePage, ownerCreds);
      await mobilePage.getByRole('heading', { name: 'صف پیام‌ها', level: 2, exact: true }).waitFor();
      await mobilePage.locator('.nav-burger').click();
      await mobilePage.locator('.rail').waitFor({ state: 'visible' });
      await mobilePage.locator('.rail-nav .rail-link').filter({ hasText: TITLE }).click();
      await mobilePage.getByRole('heading', { name: TITLE, level: 1, exact: true }).waitFor();
      await mobilePage.locator('td[data-l="نام کاربری"]').first().waitFor();
      await waitFor(async () => (await mobilePage.locator('.rail-open').count()) === 0, 'mobile drawer closes after nav');
      const mobileOverflow = await mobilePage.evaluate(() => ({ ok: document.documentElement.scrollWidth <= window.innerWidth, sw: document.documentElement.scrollWidth, iw: window.innerWidth }));
      assert.equal(mobileOverflow.ok, true, `no mobile horizontal overflow (${mobileOverflow.sw} > ${mobileOverflow.iw})`);
      assert.equal(await mobilePage.locator('.staff-screen thead').isVisible(), false, 'table headers collapse into cards on mobile');
      assert.equal(await mobilePage.locator('td[data-l="وضعیت گذرواژه"]').first().isVisible(), true, 'mobile cards expose labelled cells');
      assert.equal(await mobilePage.getByRole('button', { name: 'حساب پنل جدید', exact: true }).isVisible(), true, 'primary action visible on mobile');
      assertNoSecretsInSnapshot(await storageSnapshot(mobilePage), tempSecrets, 'mobile DOM');
      cleanPanel(mobile);
      await mobile.context.close();
      record.restartUi = { persisted: true, dark: true, mobile: true, overflow: false, consoleErrors: 0 };
    });

    for (const entry of results) record.steps.push(entry);
    const reportFile = h.writeReport(NAME, record);
    console.log(`REPORT ${reportFile}`);
    console.log(`${results.length}/${results.length} steps passed`);
  } catch (error) {
    console.error(error.stack || error.message);
    try { if (ownerPanel) console.error('owner API tail: ' + JSON.stringify(ownerPanel.api.slice(-15))); } catch { /* ignore */ }
    try { if (tracker) console.error('panel-account tail: ' + JSON.stringify(tracker.responses.slice(-8))); } catch { /* ignore */ }
    process.exitCode = 1;
  } finally {
    try { if (browser) await browser.close(); } catch { /* ignore */ }
    try { if (host) await host.stop(); } catch (error) { console.error(`host stop failed: ${error.message}`); }
    try { if (env) await env.cleanup(); } catch (error) { console.error(`cleanup failed: ${error.message}`); }
  }
})();
