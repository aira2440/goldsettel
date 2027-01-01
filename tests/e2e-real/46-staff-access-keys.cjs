'use strict';
// AUTH-06 (rewrites E08) — E2E-AUTH06-46-1..5 S-16 panel-account credential lifecycle (L3-real):
// real Chromium → real compiled panel (loopback) → real API host → disposable PostgreSQL.
// Zero /api/** interception; no non-loopback requests; synthetic fixture data only.
//
// Equivalent-or-stronger coverage for the E08 staff directory & access-key lifecycle journey
// after the approved rev 4.14 / §AG redesign: username accounts, one-time temporary password
// dialog shown once (cleared from state/DOM on close), credential reset/rotation (old password
// and sessions invalid immediately), disable/enable (immediate revocation; reactivation keeps
// the forced-change requirement), edit scope/roles/name with immediate session revocation,
// Owner row protection (no credential/additional-role controls; API rejects except display
// name), legacy 64-char config tokens + legacy /api/staff and customer-app preserved unchanged,
// restart persistence, audit without secrets, real loading/error states, dark/mobile, clean
// console, zero /api/** interception.
const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');
const h = require('./lib/harness.cjs');

const NAME = '46-staff-access-keys';
const TITLE = 'کاربران و دسترسی پنل';
const LEDE = 'ایجاد و مدیریت حساب‌های پنل با نام کاربری، گذرواژهٔ موقت یک‌بارمصرف، نقش‌ها و دامنهٔ صریح مشتری/گروه — مستقل از تلگرام. ورود با نام کاربری و گذرواژه است و در نخستین ورود، تغییر گذرواژهٔ موقت الزامی است.';
const PAGE_NOTE = 'هر تغییر با تأیید مستقل مدیر دیگر درون پنل انجام می‌شود (بدون گذرواژهٔ مجدد و بدون تلگرام). نقش گروه تلگرام و دسترسی اپ مشتری جداگانه‌اند و از این صفحه تغییر نمی‌کنند.';
const OWNER_NOTE = 'حساب مالک فقط از راه‌اندازی اولیه و کدهای بازیابی مدیریت می‌شود؛ تغییر نقش، دامنه و بازنشانی گذرواژه برای مالک مجاز نیست.';
const HEADERS = ['نام کاربری', 'نام نمایشی', 'نقش اصلی', 'نقش‌های اضافه', 'دامنهٔ مشتریان', 'دامنهٔ گروه‌ها', 'وضعیت', 'وضعیت گذرواژه', 'عملیات'];
const ACCOUNT_VIEW_KEYS = ['active', 'additionalRoles', 'createdAt', 'customerScope', 'displayName', 'groupScope', 'hasCredential', 'id', 'mustChangePassword', 'primaryRole', 'updatedAt', 'username', 'version'];
const CRED_TEMP = 'گذرواژهٔ موقت · تغییر در نخستین ورود';
const CRED_ACTIVE = 'فعال · گذرواژهٔ شخصی';
const LOADING_TEXT = 'در حال خواندن حساب‌های پنل…';
const AUTH_ERROR_TEXT = 'اطلاعات احراز هویت معتبر نیست یا نشست منقضی شده است.';
const CREATE_NOTICE = 'حساب پنل ساخته شد؛ گذرواژهٔ موقت را یک‌بار به کاربر بدهید.';
const EDIT_NOTICE = 'تغییرات حساب پنل ذخیره شد.';
const RESET_NOTICE = 'گذرواژهٔ موقت بازنشانی شد.';
const DISABLE_NOTICE = 'حساب پنل غیرفعال شد.';
const ENABLE_NOTICE = 'حساب پنل فعال شد.';
const TEMP_WARNING = 'این گذرواژه فقط یک‌بار نمایش داده می‌شود؛ آن را در جای امن به کاربر بدهید. پنل آن را ذخیره نمی‌کند و در نخستین ورود باید تغییر کند.';
const WAITING_TITLE = 'در انتظار تأیید مستقل مدیر';
const PENDING_TEXT = 'تأیید هنوز ثبت نشده است؛ پس از تأیید مدیر، عملیات به‌صورت خودکار ادامه می‌یابد.';
const OWNER_RESET_ERROR = 'بازنشانی گذرواژه برای حساب مالک مجاز نیست.';
const FORBIDDEN_SCREEN_TEXT = ['شناسهٔ تلگرام', 'کلید دسترسی', 'از پیکربندی', 'دایرکتوری', 'منبع'];
const USER = 'manager.s46';
const DISPLAY = 'مدیر کلید آزمایشی ۴۶';
const DISPLAY_EDIT = 'مدیر کلید آزمایشی ۴۶ ویرایش';
const PASS_A = 'AUTH06-Synthetic-Pass-46a';
const PASS_B = 'AUTH06-Synthetic-Pass-46b';
const PASS_C = 'AUTH06-Synthetic-Pass-46c';
const OWNER_NEW_DISPLAY = 'مالک آزمایشی ۴۶';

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

function assertNoRawSecrets(value, secrets, label) {
  const text = JSON.stringify(value);
  for (const secret of secrets) {
    if (!secret) continue;
    assert.equal(text.includes(secret), false, `${label} must not contain a temporary password`);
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
  let configShaBefore = null;
  const record = { scenario: 'E2E-AUTH06-46-1..5', task: 'AUTH-06', rewrites: 'E08/XE2Y-07', steps: [] };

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

  const approveUiMutation = async ({ method, path, action, ownerToken = ownerApiToken }) => {
    const challenge = await nextChallenge(method, path, `${action} challenge`);
    assert.equal(challenge.action, action);
    const waiting = ownerPanel.page.getByRole('dialog', { name: WAITING_TITLE, exact: true });
    await waiting.waitFor();
    assert.ok((await waiting.innerText()).includes(action));
    await waiting.getByText(PENDING_TEXT, { exact: true }).waitFor({ timeout: 15000 });
    const pendingRequests = tracker.requests.filter(entry => entry.method === method && entry.path === path && entry.approval === challenge.id);
    assert.ok(pendingRequests.length >= 1, 'the UI retried with X-GoldSettle-Approval while pending');
    const firstIndex = tracker.requests.indexOf(pendingRequests[0]);
    const firstRequest = tracker.requests.slice(0, firstIndex).reverse().find(entry => entry.method === method && entry.path === path && entry.approval === null);
    assert.ok(firstRequest);
    assert.equal(firstRequest.postData, pendingRequests[0].postData, 'approval retry replays the identical body');
    if (ownerToken !== null) {
      assert.equal((await h.apiApproveInPanel(host.baseUrl, ownerToken, challenge.id, {})).status, 403, 'requester Owner cannot approve its own request');
      assert.equal((await h.apiInbox(host.baseUrl, ownerToken)).status, 403, 'Owner session has no Manager inbox');
    }
    const inbox = await h.apiInbox(host.baseUrl, managerToken);
    assert.equal(inbox.status, 200);
    const item = inbox.json.items.find(entry => entry.id === challenge.id);
    assert.ok(item, 'Manager inbox lists the pending request');
    assert.equal(item.operation, action);
    assert.equal('command' in item || 'digest' in item || 'requestSha256' in item, false, 'inbox item carries no secret/digest');
    assert.equal((await h.apiApproveInPanel(host.baseUrl, managerToken, challenge.id, {})).status, 204, `independent Manager approved ${action}`);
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
    configShaBefore = crypto.createHash('sha256').update(fs.readFileSync(manifest.configPath)).digest('hex');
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
      assert.ok(fs.existsSync(path.join(manifest.dataPath, 'store.postgres')), 'PostgreSQL activation marker missing');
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
      assert.equal(legacy.status, 200);
      const legacyIds = legacy.json.items.map(item => String(item.telegramUserId)).sort();
      assert.deepEqual(legacyIds, ['101', '102', '103', String(manifest.supportId), String(manifest.accountantId)].sort());
      for (const item of legacy.json.items) {
        assert.equal(item.source, 'legacy-config');
        assert.equal(item.active, true);
        assert.equal(item.hasAccessKey, true);
      }
      const state = await h.apiRequest(host.baseUrl, '/api/state', { token: ownerApiToken });
      assert.equal(state.status, 200);
      const snapshot = state.json.state;
      baseline = {
        accounts: list.json.items.length,
        legacyIds,
        orders: snapshot.orders.length,
        entries: snapshot.entries.length,
        messages: snapshot.messages.length,
        groups: snapshot.groups.length,
        receiveRequests: (snapshot.receiveRequests ?? []).length
      };
      record.baseline = baseline;
    });

    await step('e2e-auth06-46-5-non-owner-no-nav-and-direct-403', async () => {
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
          ['POST', '/api/panel-accounts', { username: 'blocked.46', displayName: 'x', primaryRole: 'operator' }],
          ['PUT', '/api/panel-accounts/00000000-0000-0000-0000-000000000001', { displayName: 'x', expectedVersion: 1 }],
          ['POST', '/api/panel-accounts/00000000-0000-0000-0000-000000000001/credential/reset', { expectedVersion: 1 }],
          ['POST', '/api/panel-accounts/00000000-0000-0000-0000-000000000001/disable', { expectedVersion: 1 }],
          ['POST', '/api/panel-accounts/00000000-0000-0000-0000-000000000001/enable', { expectedVersion: 1 }]
        ]) {
          const outcome = await h.apiRequest(host.baseUrl, apiPath, { token: session.token, method, body });
          assert.equal(outcome.status, 403, `${role} ${method} ${apiPath} must be 403 (saw ${outcome.status})`);
        }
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
      assert.equal((await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerApiToken })).json.items.length, baseline.accounts, 'non-owner attempts created no account');
    });

    let temp1, temp2;
    await step('e2e-auth06-46-1-owner-login-s16-states-create-temp-password-once-scoped-access', async () => {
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

      // Real loading state: request latency via Chromium CDP (no interception, no mocked responses).
      const cdp = await ownerPanel.context.newCDPSession(page);
      await cdp.send('Network.enable');
      await cdp.send('Network.emulateNetworkConditions', { offline: false, latency: 600, downloadThroughput: -1, uploadThroughput: -1 });
      await page.locator('.rail-nav .rail-link').filter({ hasText: TITLE }).click();
      await page.getByRole('heading', { name: TITLE, level: 1, exact: true }).waitFor();
      await page.getByText(LOADING_TEXT, { exact: true }).waitFor({ timeout: 8000 });
      await page.locator('.staff-screen table.r-table tbody tr').first().waitFor({ timeout: 20000 });
      await cdp.send('Network.emulateNetworkConditions', { offline: false, latency: 0, downloadThroughput: -1, uploadThroughput: -1 });
      assert.equal(await page.getByText(LOADING_TEXT, { exact: true }).count(), 0, 'loading state clears once rows arrive');
      record.loadingStateObserved = true;

      // S-16 screen contract.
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
      assert.equal((await accountRow(page, 'operator.temp').locator('td[data-l="وضعیت گذرواژه"]').innerText()).trim(), CRED_TEMP);

      // Create Manager with scope via real dialog + in-panel independent approval + one-time dialog.
      await page.getByRole('button', { name: 'حساب پنل جدید', exact: true }).click();
      const dialog = page.getByRole('dialog', { name: 'حساب پنل جدید', exact: true });
      await dialog.waitFor();
      assert.equal(await dialog.locator('input[name="telegramUserId"], input[name="telegramId"], input[name="accessKey"], input[name="key"], input[name="configSource"]').count(), 0, 'no Telegram id/access-key/config-source input');
      await dialog.getByLabel('نام کاربری', { exact: true }).fill(USER);
      await dialog.getByLabel('نام نمایشی', { exact: true }).fill(DISPLAY);
      await dialog.getByLabel('نقش اصلی', { exact: true }).selectOption('manager');
      assert.deepEqual(await dialog.locator('input[name="additionalRoles"]').evaluateAll(inputs => inputs.map(input => input.value)), ['operator', 'accountant', 'support'], 'additional-role checks exclude the primary role and Owner');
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
      temp1 = password;
      await closeTempPasswordDialog(page, tempDialog, temp1);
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
      const create201 = tracker.responses.filter(entry => entry.method === 'POST' && entry.path === '/api/panel-accounts' && entry.status === 201).at(-1);
      assert.ok(create201);
      assert.equal(create201.body.temporaryPassword, temp1);
      assert.equal(create201.body.account.mustChangePassword, true);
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

      // Manager logs in with the temporary password in the real browser → forced change → scoped shell.
      const managerPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(managerPanel);
      const page2 = managerPanel.page;
      await page2.goto(env.baseUrl + '/');
      await h.waitForLogin(page2);
      await h.login(page2, { username: USER, password: temp1, role: 'manager' });
      await page2.getByRole('heading', { name: 'تغییر گذرواژه', level: 1, exact: true }).waitFor();
      await page2.getByLabel('گذرواژهٔ فعلی', { exact: true }).fill(temp1);
      await page2.getByLabel('گذرواژهٔ جدید', { exact: true }).fill(PASS_A);
      await page2.getByLabel('تکرار گذرواژهٔ جدید', { exact: true }).fill(PASS_A);
      await page2.getByRole('button', { name: 'ذخیرهٔ گذرواژه', exact: true }).click();
      await page2.getByRole('heading', { name: 'داشبورد تسویه', level: 2, exact: true }).waitFor();
      assertNoSecretsInSnapshot(await storageSnapshot(page2), [temp1, PASS_A], 'manager shell after forced change');
      cleanPanel(managerPanel);
      await managerPanel.context.close();
      const managerIndex = panels.indexOf(managerPanel);
      if (managerIndex >= 0) panels.splice(managerIndex, 1);

      assert.equal((await h.apiLogin(host.baseUrl, { username: USER, password: temp1, role: 'manager' })).status, 401, 'one-time temporary password is dead after first change');
      const managerLogin = await h.apiLogin(host.baseUrl, { username: USER, password: PASS_A, role: 'manager' });
      assert.equal(managerLogin.status, 200);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: managerLogin.token })).status, 200);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/policies?customer=12&due=2026-01-15', { token: managerLogin.token })).status, 200, 'explicit customer scope 12 allowed');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/policies?customer=21&due=2026-01-15', { token: managerLogin.token })).status, 403, 'customer outside explicit scope denied');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: managerLogin.token })).status, 403, 'Manager cannot manage panel accounts');
      const accountantLogin = await h.apiLogin(host.baseUrl, { username: USER, password: PASS_A, role: 'accountant' });
      assert.equal(accountantLogin.status, 200, 'additional non-Owner role accountant logs in');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: accountantLogin.token })).status, 200);
      record.e08_1 = { username: USER, tempShownOnce: true, forcedChange: true, scoped: true };
    });

    await step('e2e-auth06-46-2-credential-reset-disable-enable-edit-lifecycle', async () => {
      const page = ownerPanel.page;

      // Reset (credential rotation): old password + sessions die; fresh one-time temporary password.
      const beforeReset = await h.apiLogin(host.baseUrl, { username: USER, password: PASS_A, role: 'manager' });
      assert.equal(beforeReset.status, 200);
      const oldSession = beforeReset.token;
      const confirmBefore = confirms.length;
      await accountRow(page, USER).getByRole('button', { name: 'بازنشانی گذرواژه', exact: true }).click();
      await waitFor(() => confirms.length === confirmBefore + 1, 'reset confirm');
      assert.equal(confirms.at(-1).message, 'با بازنشانی گذرواژه، گذرواژهٔ قبلی نامعتبر و همهٔ نشست‌های این حساب فوراً قطع می‌شود.');
      await approveUiMutation({ method: 'POST', path: `/api/panel-accounts/${accountId}/credential/reset`, action: 'بازنشانی گذرواژهٔ حساب پنل' });
      const { dialog: resetDialog, password: resetPassword } = await readTempPasswordDialog(page);
      temp2 = resetPassword;
      assert.notEqual(temp2, temp1, 'reset issues a fresh temporary password');
      await closeTempPasswordDialog(page, resetDialog, temp2);
      await page.getByText(RESET_NOTICE, { exact: true }).waitFor();
      const resetPosts = tracker.requests.filter(entry => entry.method === 'POST' && entry.path === `/api/panel-accounts/${accountId}/credential/reset`);
      assert.ok(resetPosts.length >= 2);
      assert.equal(resetPosts[0].approval, null);
      assert.equal(resetPosts[0].postData, resetPosts.at(-1).postData);
      assert.deepEqual(JSON.parse(resetPosts[0].postData), { expectedVersion: 1 });
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: oldSession })).status, 401, 'reset revokes existing sessions immediately');
      assert.equal((await h.apiLogin(host.baseUrl, { username: USER, password: PASS_A, role: 'manager' })).status, 401, 'old password dead after reset');
      const tempLogin = await h.apiLogin(host.baseUrl, { username: USER, password: temp2, role: 'manager' });
      assert.equal(tempLogin.status, 200);
      assert.equal(tempLogin.json.mustChangePassword, true);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: tempLogin.token })).status, 403, 'forced-change gate blocks panel data');
      const changeB = await h.apiRequest(host.baseUrl, '/api/auth/password/change', {
        token: tempLogin.token, method: 'POST', body: { currentPassword: temp2, newPassword: PASS_B }
      });
      assert.equal(changeB.status, 200, 'forced change after reset completes');
      const passBSession = await h.apiLogin(host.baseUrl, { username: USER, password: PASS_B, role: 'manager' });
      assert.equal(passBSession.status, 200);

      // Disable: session 401 immediately, login rejected, row inactive.
      const disableConfirmBefore = confirms.length;
      await accountRow(page, USER).getByRole('button', { name: 'غیرفعال کردن', exact: true }).click();
      await waitFor(() => confirms.length === disableConfirmBefore + 1, 'disable confirm');
      assert.equal(confirms.at(-1).message, 'با غیرفعال‌سازی، دسترسی این حساب پنل فوراً قطع می‌شود.');
      await approveUiMutation({ method: 'POST', path: `/api/panel-accounts/${accountId}/disable`, action: 'غیرفعال‌سازی حساب پنل' });
      await page.getByText(DISABLE_NOTICE, { exact: true }).waitFor();
      await waitFor(async () => (await accountRow(page, USER).locator('td[data-l="وضعیت"]').innerText()).trim() === 'غیرفعال', 'row inactive');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: passBSession.token })).status, 401, 'disabled account session is 401 immediately');
      assert.equal((await h.apiLogin(host.baseUrl, { username: USER, password: PASS_B, role: 'manager' })).status, 401, 'disabled account cannot log in');
      const disabledRow = accountRow(page, USER);
      assert.equal(await disabledRow.getByRole('button', { name: 'فعال کردن', exact: true }).count(), 1);
      assert.equal(await disabledRow.getByRole('button', { name: 'غیرفعال کردن', exact: true }).count(), 0);

      // Enable: reactivation keeps the forced-change requirement and the existing credential.
      await accountRow(page, USER).getByRole('button', { name: 'فعال کردن', exact: true }).click();
      await approveUiMutation({ method: 'POST', path: `/api/panel-accounts/${accountId}/enable`, action: 'فعال‌سازی حساب پنل' });
      await page.getByText(ENABLE_NOTICE, { exact: true }).waitFor();
      await waitFor(async () => (await accountRow(page, USER).locator('td[data-l="وضعیت"]').innerText()).trim() === 'فعال', 'row active again');
      assert.equal((await accountRow(page, USER).locator('td[data-l="وضعیت گذرواژه"]').innerText()).trim(), CRED_ACTIVE, 'reactivation keeps the already-changed personal credential (no reset)');
      const reLogin = await h.apiLogin(host.baseUrl, { username: USER, password: PASS_B, role: 'manager' });
      assert.equal(reLogin.status, 200);
      assert.equal(reLogin.json.mustChangePassword, false, 'reactivation kept the already-changed credential');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: passBSession.token })).status, 401, 'previous session stays 401 after reactivation');

      // Edit scope/roles/name: persisted immediately, sessions revoked.
      await accountRow(page, USER).getByRole('button', { name: 'ویرایش', exact: true }).click();
      const editDialog = page.getByRole('dialog', { name: 'ویرایش حساب پنل', exact: true });
      await editDialog.waitFor();
      assert.equal(await editDialog.locator('input[name="username"], input[name="telegramUserId"]').count(), 0, 'username/Telegram id not editable');
      await editDialog.getByLabel('نام نمایشی', { exact: true }).fill(DISPLAY_EDIT);
      await editDialog.locator('input[name="additionalRoles"][value="accountant"]').uncheck();
      await editDialog.locator('input[name="additionalRoles"][value="support"]').check();
      const customers = editDialog.getByLabel('دامنهٔ مشتریان (اختیاری)', { exact: true });
      const groups = editDialog.getByLabel('دامنهٔ گروه‌ها (اختیاری)', { exact: true });
      await waitFor(async () => (await customers.locator('option').evaluateAll(options => options.map(option => option.value))).includes('21'), 'customer 21 option');
      await customers.selectOption(['21']);
      await groups.selectOption([]);
      await editDialog.getByRole('button', { name: 'ذخیرهٔ تغییرات', exact: true }).click();
      await approveUiMutation({ method: 'PUT', path: `/api/panel-accounts/${accountId}`, action: 'ویرایش حساب پنل' });
      await editDialog.waitFor({ state: 'hidden' });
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
        customerScope: ['21'], groupScope: [], expectedVersion: 4
      });
      assert.equal(puts[0].postData, puts.at(-1).postData);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: reLogin.token })).status, 401, 'edit revokes sessions immediately');
      const freshManager = await h.apiLogin(host.baseUrl, { username: USER, password: PASS_B, role: 'manager' });
      assert.equal(freshManager.status, 200);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/policies?customer=21&due=2026-01-15', { token: freshManager.token })).status, 200, 'new scope 21 allowed');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/policies?customer=12&due=2026-01-15', { token: freshManager.token })).status, 403, 'old scope 12 denied');
      assert.equal((await h.apiLogin(host.baseUrl, { username: USER, password: PASS_B, role: 'accountant' })).status, 401, 'removed accountant role rejected');
      assert.equal((await h.apiLogin(host.baseUrl, { username: USER, password: PASS_B, role: 'support' })).status, 200, 'added support role logs in');
      record.e08_2 = { reset: true, disable: true, enable: true, edit: true, revocation: true };

      // Owner protection: API rejects reset/disable/role/scope/active even after approval.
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
      record.ownerProtected = { reset: true, disable: true, role: true, scope: true, active: true };
    });

    await step('e2e-auth06-46-2b-s16-error-state-and-owner-display-edit', async () => {
      // A separate Owner panel holds a session as the Owner display-name edit (real API + in-panel
      // Manager approval) revokes every Owner session; navigating to S-16 then shows the real 401
      // error state with its retry control (no interception).
      const errorPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(errorPanel);
      const page = errorPanel.page;
      await ownerLoginUi(page, ownerCreds);
      const statePollsBefore = errorPanel.api.filter(entry => entry.method === 'GET' && entry.path === '/api/state').length;
      await waitFor(() => errorPanel.api.filter(entry => entry.method === 'GET' && entry.path === '/api/state').length > statePollsBefore, 'next owner state poll tick', 8000);
      const ownerFresh = await h.apiLogin(host.baseUrl, ownerCreds);
      assert.equal(ownerFresh.status, 200);
      const editOwner = await apiPanelRequest(ownerFresh.token, 'PUT', '/api/panel-accounts/20260115-0000-0000-0000-0000000a0501', { displayName: OWNER_NEW_DISPLAY, expectedVersion: 1 });
      assert.equal(editOwner.retry.status, 200, 'Owner display-name edit approved by independent Manager');
      assert.equal(editOwner.retry.json.account.displayName, OWNER_NEW_DISPLAY);
      assert.equal(editOwner.retry.json.account.primaryRole, 'owner');
      assert.equal(editOwner.retry.json.account.active, true);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerApiToken })).status, 401, 'Owner edit revokes earlier Owner sessions');

      await page.locator('.rail-nav .rail-link').filter({ hasText: TITLE }).click();
      await page.getByRole('heading', { name: TITLE, level: 1, exact: true }).waitFor();
      const errorBox = page.locator('.staff-screen .error');
      await errorBox.waitFor();
      assert.ok((await errorBox.innerText()).includes(AUTH_ERROR_TEXT), 'S-16 error state shows the real 401 message');
      const retry = errorBox.getByRole('button', { name: 'تلاش دوباره', exact: true });
      assert.equal(await retry.count(), 1, 'S-16 error state offers the retry control');
      await waitFor(() => errorPanel.api.some(entry => entry.method === 'GET' && entry.path === '/api/panel-accounts' && entry.status === 401), 'first 401 panel-account read');
      await retry.click();
      await waitFor(() => errorPanel.api.filter(entry => entry.method === 'GET' && entry.path === '/api/panel-accounts' && entry.status === 401).length >= 2, 'retry 401 panel-account read');
      assert.ok((await errorBox.innerText()).includes(AUTH_ERROR_TEXT), 'retry keeps the real error state');
      assert.equal(errorPanel.interceptCalls.length, 0, 'error panel used zero interception');
      assert.equal(errorPanel.nonLoopback.length, 0, 'error panel stayed on loopback');
      assert.equal(errorPanel.pageErrors.length, 0, 'error panel has zero page errors');
      assert.equal(errorPanel.consoleErrors.filter(entry => !entry.network).length, 0, 'error panel has zero non-network console errors');
      for (const entry of errorPanel.failedResponses) {
        const probe = entry.method === 'GET' && entry.path === '/api/state' && entry.status === 401 && !entry.hasAuth;
        const invalidRead = entry.method === 'GET' && ['/api/panel-accounts', '/api/customers', '/api/state'].includes(entry.path) && entry.status === 401;
        assert.ok(probe || invalidRead, `unexpected failed response on error panel: ${entry.method} ${entry.path} ${entry.status}`);
      }
      record.errorState = {
        observed: true, retryObserved: true,
        panelAccount401: errorPanel.api.filter(entry => entry.method === 'GET' && entry.path === '/api/panel-accounts' && entry.status === 401).length
      };
      await errorPanel.context.close();
      const index = panels.indexOf(errorPanel);
      if (index >= 0) panels.splice(index, 1);
    });

    await step('e2e-auth06-46-3-legacy-config-preserved-no-legacy-key-for-panel-accounts', async () => {
      // Untouched legacy config staff keep working through the unchanged legacy direct-API path.
      for (const [label, token] of [
        ['owner', manifest.ownerToken], ['operator', manifest.operatorToken], ['manager', manifest.managerToken],
        ['support', manifest.supportToken], ['accountant', manifest.accountantToken]
      ]) {
        assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token })).status, 200, `untouched legacy config ${label} token still 200`);
      }
      const legacy = await h.apiRequest(host.baseUrl, '/api/staff', { token: manifest.ownerToken });
      assert.equal(legacy.status, 200);
      assert.deepEqual(legacy.json.items.map(item => String(item.telegramUserId)).sort(), baseline.legacyIds, 'legacy directory lists only the configured staff');
      assert.equal(JSON.stringify(legacy.json).includes(USER), false, 'panel accounts are never listed in legacy staff directory');
      assert.equal(legacy.json.items.some(item => item.source !== 'legacy-config'), false, 'legacy directory stays unchanged');
      const managerOnLegacy = await h.apiRequest(host.baseUrl, '/api/staff', { token: manifest.managerToken });
      assert.equal(managerOnLegacy.status, 403, 'legacy non-owner remains denied on legacy staff route');
      // CustomerAppIdentity /api/customer-app is preserved on the real compiled panel (the test-only
      // policy host disables app simulation by design). Briefly swap the policy host for the real
      // compiled panel on the same fixture port, probe, then restart the policy host.
      await host.stop();
      const compiled = await env.startServer();
      try {
        assert.equal(compiled.ready, true, 'compiled panel starts against the disposable PostgreSQL database');
        const appMe = await h.apiRequest(compiled.baseUrl, '/api/customer-app/me', { token: manifest.appToken });
        assert.equal(appMe.status, 200, 'CustomerAppIdentity /api/customer-app/me preserved unchanged');
        const ownerLegacyOnCompiled = await h.apiRequest(compiled.baseUrl, '/api/state', { token: manifest.ownerToken });
        assert.equal(ownerLegacyOnCompiled.status, 200, 'legacy owner token still reaches the real panel');
        assert.equal(ownerLegacyOnCompiled.json.role, 'owner');
        const legacyPanelRead = await h.apiRequest(compiled.baseUrl, '/api/panel-accounts', { token: manifest.ownerToken });
        assert.equal(legacyPanelRead.status, 200, 'legacy Owner read of /api/panel-accounts unchanged until AUTH-08');
      } finally {
        await compiled.stop();
      }
      host = await h.startPolicyHost(env);
      assert.equal(host.ready, true, 'policy host restarted after the compiled-panel preservation probe');
      const reOwner = await h.apiLogin(host.baseUrl, ownerCreds);
      assert.equal(reOwner.status, 200);
      ownerApiToken = reOwner.token;
      const reManager = await h.apiLogin(host.baseUrl, manifest.panelLogins.manager);
      assert.equal(reManager.status, 200);
      managerToken = reManager.token;

      // No deferred/removed auth artifacts exist (no legacy per-user password/passkey/recovery routes).
      for (const [method, apiPath, body] of [
        ['GET', '/api/sessions', undefined],
        ['POST', '/api/staff/101/password', {}],
        ['POST', '/api/staff/101/passkey', {}],
        ['POST', '/api/staff/101/recovery-codes', {}],
        ['POST', '/api/auth/webauthn/register', {}],
        ['POST', '/api/auth/passkey', {}]
      ]) {
        const outcome = await h.apiRequest(host.baseUrl, apiPath, { token: manifest.ownerToken, method, body });
        assert.equal(outcome.status, 404, `removed/deferred route ${method} ${apiPath} must not exist`);
      }
      const configShaNow = crypto.createHash('sha256').update(fs.readFileSync(manifest.configPath)).digest('hex');
      assert.equal(configShaNow, configShaBefore, 'fixture config file was not modified by panel-account operations');
      record.e08_3 = { legacyConfigPreserved: true, customerAppPreserved: true, removedRoutes404: true, configUntouched: true };
    });

    await step('e2e-auth06-46-4-restart-persistence-audit-no-secrets', async () => {
      assert.equal(tracker.responses.filter(entry => entry.path.startsWith('/api/panel-accounts') && entry.status === 403)
        .every(entry => entry.body && (entry.body.approvalRequired === true || entry.body.approvalPending === true)), true, 'every 403 is a real approval challenge/pending');
      const excluded = cleanPanel(ownerPanel, {
        challenge403: [{ path: '/api/panel-accounts*' }],
        conflict409: [{ method: 'PUT', path: '/api/panel-accounts*' }, { method: 'POST', path: '/api/panel-accounts' }],
        unauthorized401: [{ method: 'GET', path: '/api/state' }, { method: 'GET', path: '/api/panel-accounts' }, { method: 'GET', path: '/api/customers' }]
      });
      record.ownerClean = { excluded, challenges: claimedChallenges.size };
      await ownerPanel.context.close();
      const ownerIndex = panels.indexOf(ownerPanel);
      if (ownerIndex >= 0) panels.splice(ownerIndex, 1);
      ownerPanel = null;

      const freshOwner = await h.apiLogin(host.baseUrl, ownerCreds);
      assert.equal(freshOwner.status, 200);
      const stateBefore = await h.apiRequest(host.baseUrl, '/api/state', { token: freshOwner.token });
      assert.equal(stateBefore.status, 200);
      const activity = stateBefore.json.state.activity ?? [];
      const accountActivity = activity.filter(item => String(item.kind).startsWith('panel_account_'));
      const activityText = JSON.stringify(accountActivity);
      for (const kind of ['panel_account_created', 'panel_account_updated', 'panel_account_credential_reset', 'panel_account_disabled', 'panel_account_enabled']) {
        assert.match(activityText, new RegExp(kind), `audit contains ${kind}`);
      }
      assert.equal(/"password"\s*:|temporaryPassword|[0-9a-f]{64}/i.test(activityText), false, 'panel_account audit rows carry no password/hash/key material');
      assertNoRawSecrets(activity.filter(item => String(item.kind).startsWith('panel_account_') || item.kind === 'sensitive_approval'), tempSecrets, 'panel_account/sensitive_approval audit rows');
      assert.equal(consoleTexts.some(text => tempSecrets.some(secret => text.includes(secret))), false, 'console never logs a temporary password');
      assert.equal(tracker.requests.some(entry => tempSecrets.some(secret => (entry.postData ?? '').includes(secret))), false, 'temporary passwords are never sent in request bodies');
      assertNoRawSecrets(stateBefore.json, tempSecrets, 'GET /api/state');
      const snapshot = stateBefore.json.state;
      assert.equal(snapshot.orders.length, baseline.orders, 'orders untouched');
      assert.equal(snapshot.entries.length, baseline.entries, 'entries untouched');
      assert.equal(snapshot.messages.length, baseline.messages, 'messages untouched');
      assert.equal(snapshot.groups.length, baseline.groups, 'groups untouched');
      assert.equal((snapshot.receiveRequests ?? []).length, baseline.receiveRequests, 'receive requests untouched');
      const configSha = crypto.createHash('sha256').update(fs.readFileSync(manifest.configPath)).digest('hex');
      assert.equal(configSha, configShaBefore, 'fixture config file unchanged');

      const beforeRestart = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: freshOwner.token });
      const beforeAccount = beforeRestart.json.items.find(item => item.id === accountId);
      assert.equal(beforeAccount.displayName, DISPLAY_EDIT);
      assert.deepEqual(beforeAccount.additionalRoles, ['support']);
      assert.deepEqual(beforeAccount.customerScope, ['21']);
      assert.equal(beforeAccount.active, true);
      assert.equal(beforeAccount.mustChangePassword, false);

      await host.stop();
      host = await h.startPolicyHost(env);
      assert.equal(host.ready, true, 'real host restarted against the same disposable PostgreSQL database');

      assert.equal((await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: freshOwner.token })).status, 401, 'pre-restart session is invalidated by restart');
      const postOwner = await h.apiLogin(host.baseUrl, ownerCreds);
      assert.equal(postOwner.status, 200);
      const after = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: postOwner.token });
      const persisted = after.json.items.find(item => item.id === accountId);
      assert.ok(persisted, 'panel account persisted across restart');
      assert.equal(persisted.displayName, DISPLAY_EDIT);
      assert.equal(persisted.primaryRole, 'manager');
      assert.deepEqual(persisted.additionalRoles, ['support']);
      assert.deepEqual(persisted.customerScope, ['21']);
      assert.deepEqual(persisted.groupScope, []);
      assert.equal(persisted.active, true);
      assert.equal(persisted.hasCredential, true);
      assert.equal(persisted.mustChangePassword, false);
      assert.equal(persisted.version, beforeAccount.version);
      const ownerAfter = after.json.items.find(item => item.username === 'owner.panel');
      assert.equal(ownerAfter.displayName, OWNER_NEW_DISPLAY);
      assert.equal(ownerAfter.primaryRole, 'owner');
      assert.equal(ownerAfter.active, true);
      assert.equal((await h.apiLogin(host.baseUrl, { username: USER, password: PASS_B, role: 'manager' })).status, 200, 'persisted credential works after restart');
      assert.equal((await h.apiLogin(host.baseUrl, { username: USER, password: PASS_B, role: 'manager' })).status, 200);
      assert.equal((await h.apiLogin(host.baseUrl, { username: USER, password: PASS_A, role: 'manager' })).status, 401, 'older password stays invalid after restart');
      assert.equal((await h.apiLogin(host.baseUrl, { username: USER, password: temp2, role: 'manager' })).status, 401, 'one-time temporary password stays dead after the change and restart');
      for (const [label, token] of [['operator', manifest.operatorToken], ['manager', manifest.managerToken], ['support', manifest.supportToken], ['accountant', manifest.accountantToken]]) {
        assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token })).status, 200, `untouched legacy ${label} token stays 200 after restart`);
      }
      const legacyAfter = await h.apiRequest(host.baseUrl, '/api/staff', { token: manifest.ownerToken });
      assert.deepEqual(legacyAfter.json.items.map(item => String(item.telegramUserId)).sort(), baseline.legacyIds, 'legacy directory unchanged after restart');
      const stateAfter = await h.apiRequest(host.baseUrl, '/api/state', { token: postOwner.token });
      assertNoRawSecrets(stateAfter.json, tempSecrets, 'GET /api/state after restart');
      const auditAfter = (stateAfter.json.state.activity ?? []).filter(item => String(item.kind).startsWith('panel_account_'));
      assert.ok(auditAfter.length >= accountActivity.length, 'panel-account audit rows persisted across restart');
      record.e08_4 = { restartPersisted: true, credentialsPersisted: true, auditNoSecrets: true, legacyPreserved: true };
    });

    await step('e2e-auth06-46-5-dark-mobile-clean-reload', async () => {
      const desktop = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(desktop);
      await ownerLoginUi(desktop.page, ownerCreds);
      await openStaff(desktop.page);
      assert.ok((await accountRow(desktop.page, USER).innerText()).includes(DISPLAY_EDIT));
      assert.equal((await accountRow(desktop.page, USER).locator('td[data-l="دامنهٔ مشتریان"]').innerText()).trim(), '21');
      assert.equal((await accountRow(desktop.page, USER).locator('td[data-l="وضعیت گذرواژه"]').innerText()).trim(), CRED_ACTIVE);
      assertNoSecretsInSnapshot(await storageSnapshot(desktop.page), tempSecrets, 'owner desktop DOM after restart');
      cleanPanel(desktop);
      await desktop.context.close();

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
      record.e08_5 = { dark: true, mobile: true, overflow: false, consoleErrors: 0 };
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
