'use strict';
// AUTH-06 — E2E-AUTH06-1..8 S-16 panel-account management UI (L3-real):
// real Chromium → real compiled panel (loopback) → real API host → disposable PostgreSQL.
// Zero /api/** interception; no non-loopback requests; synthetic fixture data only.
//
// Approved S-16 scope (Owner approval 2027-01-01 11:20 Tehran, OWNER-DECISIONS §AG):
// username accounts with display name, primary role, additional non-Owner roles, status and
// credential status; no Telegram-id/access-key/config-source columns or controls; explicit
// customer/group scope per panel account independent of Telegram; one-time temporary-password
// dialog shown once and cleared from state/DOM on close; Owner row lacks credential and
// additional-role controls; every mutation goes through the in-panel independent Manager
// approval channel (second actor panel session, no Passkey, no Telegram command, no
// self-approval, existing scope/authority retained); existing financial controls untouched.
//
// Script ID: 55 (next free validated ID after 54; 48/49 occupied, 50 not adopted, never reused).
const assert = require('node:assert/strict');
const h = require('./lib/harness.cjs');

const NAME = '55-staff-login-controls';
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
const NEW_USERNAME = 'manager.s16';
const NEW_DISPLAY = 'مدیر آزمایشی S16';
const NEW_DISPLAY_EDIT = 'مدیر آزمایشی S16 ویرایش';
const NEW_PASSWORD = 'AUTH06-Synthetic-New-Pass-9x';
const OWNER_NEW_DISPLAY = 'مالک آزمایشی S16';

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
    const pathMatch = patterns => patterns.some(pattern => pattern.endsWith('*')
      ? entry.path.startsWith(pattern.slice(0, -1)) : entry.path === pattern);
    const challenge = entry.status === 403 && allow403.some(pattern =>
      (pattern.method ? pattern.method === entry.method : true) &&
      (pattern.path.endsWith('*') ? entry.path.startsWith(pattern.path.slice(0, -1)) : entry.path === pattern.path));
    const conflict = entry.status === 409 && allow409.some(pattern =>
      (pattern.method ? pattern.method === entry.method : true) &&
      (pattern.path.endsWith('*') ? entry.path.startsWith(pattern.path.slice(0, -1)) : entry.path === pattern.path));
    const unauthorized = entry.status === 401 && allow401.some(pattern =>
      (pattern.method ? pattern.method === entry.method : true) &&
      (pattern.path.endsWith('*') ? entry.path.startsWith(pattern.path.slice(0, -1)) : entry.path === pattern.path));
    const expectedForbidden = entry.status === 403 && allowOther403.some(pattern =>
      (pattern.method ? pattern.method === entry.method : true) && entry.path === pattern.path);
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

async function ownerLogin(page, env, credentials) {
  await page.goto(env.baseUrl + '/');
  await h.waitForLogin(page);
  await h.login(page, credentials);
  await page.getByRole('heading', { name: 'صف پیام‌ها', level: 2, exact: true }).waitFor();
}
async function openStaff(page) {
  await page.locator('.rail-nav .rail-link').filter({ hasText: TITLE }).click();
  await page.getByRole('heading', { name: TITLE, level: 1, exact: true }).waitFor();
  await page.locator('.staff-screen table.r-table tbody tr').first().waitFor();
}

(async () => {
  let env;
  let host;
  let browser;
  const panels = [];
  const tempSecrets = [];
  const consoleTexts = [];
  const claimedChallenges = new Set();
  let ownerPanel = null;
  let tracker = null;
  let ownerCreds = null;
  let managerCreds = null;
  const confirms = [];
  const createdRoleTokens = [];
  const record = { scenario: 'E2E-AUTH06-1..8', task: 'AUTH-06', steps: [], scriptId: 55 };

  const nextChallenge = (method, path, label) => waitFor(() => {
    const hit = tracker.responses.find(entry => entry.method === method && entry.path === path && entry.status === 403 &&
      entry.body && entry.body.approvalRequired === true && entry.body.approval && !claimedChallenges.has(entry.body.approval.id));
    if (!hit) return null;
    claimedChallenges.add(hit.body.approval.id);
    return hit.body.approval;
  }, label);

  const apiPanelRequest = async (ownerToken, managerToken, method, apiPath, body) => {
    const first = await h.apiRequest(host.baseUrl, apiPath, { token: ownerToken, method, body });
    assert.equal(first.status, 403, `${method} ${apiPath} first call is challenged`);
    assert.equal(first.json?.approvalRequired, true, `${method} ${apiPath} requires in-panel approval`);
    assert.equal('command' in (first.json.approval ?? {}), false, 'in-panel challenge carries no Telegram command/secret');
    const approvalId = first.json.approval.id;
    const approve = await h.apiApproveInPanel(host.baseUrl, managerToken, approvalId, {});
    assert.equal(approve.status, 204, 'independent Manager approval accepted without Passkey');
    const retry = await h.apiRequest(host.baseUrl, apiPath, { token: ownerToken, method, body, headers: { 'X-GoldSettle-Approval': approvalId } });
    return { first, approvalId, retry };
  };

  const readTempPasswordDialog = async page => {
    const dialog = page.getByRole('dialog', { name: 'گذرواژهٔ موقت', exact: true });
    await dialog.waitFor();
    await dialog.getByText(TEMP_WARNING, { exact: true }).waitFor();
    const box = dialog.locator('.temp-pass-box code');
    await box.waitFor();
    const password = (await box.innerText()).trim();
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

  // Drives a real UI mutation through the in-panel independent Manager approval: the browser
  // receives the 403 challenge, the Owner UI shows the waiting dialog, an independent Manager
  // API session (second actor, no Passkey) approves it, and the UI auto-continues.
  const approveUiMutation = async ({ method, path, action, managerToken, ownerApiToken, waitPending = true, approver = null }) => {
    const challenge = await nextChallenge(method, path, `${action} challenge`);
    assert.equal(challenge.action, action, 'challenge names the operation label');
    assert.equal('command' in challenge, false, 'in-panel challenge has no Telegram command/secret');
    const waiting = ownerPanel.page.getByRole('dialog', { name: WAITING_TITLE, exact: true });
    await waiting.waitFor();
    assert.ok((await waiting.innerText()).includes(action), 'waiting dialog shows the operation label');
    assert.equal((await waiting.innerText()).includes('/approve'), false, 'waiting dialog shows no Telegram approval command');
    if (waitPending) {
      await waiting.getByText(PENDING_TEXT, { exact: true }).waitFor({ timeout: 15000 });
      const pendingRequests = tracker.requests.filter(entry => entry.method === method && entry.path === path && entry.approval === challenge.id);
      assert.ok(pendingRequests.length >= 1, 'the UI retried with X-GoldSettle-Approval while pending');
      const firstIndex = tracker.requests.indexOf(pendingRequests[0]);
      const firstRequest = tracker.requests.slice(0, firstIndex).reverse().find(entry =>
        entry.method === method && entry.path === path && entry.approval === null);
      assert.ok(firstRequest, 'first request had no approval header');
      assert.equal(firstRequest.postData, pendingRequests[0].postData, 'approval retry replays the identical body');
    }
    if (ownerApiToken !== null) {
      const ownerApprove = await h.apiApproveInPanel(host.baseUrl, ownerApiToken, challenge.id, {});
      assert.equal(ownerApprove.status, 403, 'Owner (non-Manager requester) cannot approve its own request');
      const ownerInbox = await h.apiInbox(host.baseUrl, ownerApiToken);
      assert.equal(ownerInbox.status, 403, 'Owner session has no Manager approval inbox');
      const operatorLogin = await h.apiLogin(host.baseUrl, env.manifest.panelLogins.operator);
      assert.equal(operatorLogin.status, 200);
      const operatorInbox = await h.apiInbox(host.baseUrl, operatorLogin.token);
      assert.equal(operatorInbox.status, 403, 'non-Manager session has no approval inbox');
      const operatorApprove = await h.apiApproveInPanel(host.baseUrl, operatorLogin.token, challenge.id, {});
      assert.equal(operatorApprove.status, 403, 'non-Manager session cannot approve');
    }
    const inbox = await h.apiInbox(host.baseUrl, managerToken);
    assert.equal(inbox.status, 200, 'independent Manager session reads the in-panel inbox');
    const item = inbox.json.items.find(entry => entry.id === challenge.id);
    assert.ok(item, 'inbox lists the pending request');
    assert.equal(item.operation, action);
    assert.equal(item.status, 'pending');
    assert.deepEqual(Object.keys(item).sort(), ['expiresAt', 'id', 'operation', 'requestedAt', 'requestedBy', 'status']);
    assert.equal('command' in item || 'digest' in item || 'requestSha256' in item, false, 'inbox item carries no secret/digest');
    const approverToken = approver || managerToken;
    const approve = await h.apiApproveInPanel(host.baseUrl, approverToken, challenge.id, {});
    assert.equal(approve.status, 204, `independent Manager approved ${action} without Passkey`);
    return { challenge, item };
  };

  try {
    env = await h.createEnvironment();
    browser = await h.launch();
    const manifest = env.manifest;
    ownerCreds = manifest.panelLogins.owner;
    managerCreds = manifest.panelLogins.manager;
    record.fixture = { panelPort: manifest.panelPort, database: manifest.database, stageSourceSha256: manifest.stageSourceSha256 };

    await step('static-zero-api-interception', async () => {
      const hits = h.scanForApiRouteInterception();
      assert.deepEqual(hits, [], `tests/e2e-real must not register page.route for /api/: ${hits.join('; ')}`);
      record.staticInterceptionHits = hits.length;
    });

    let baseline;
    let managerToken;
    let ownerApiToken;
    await step('start-real-host-against-disposable-postgresql', async () => {
      host = await h.startPolicyHost(env);
      assert.equal(host.ready, true);
      const ownerLogin = await h.apiLogin(host.baseUrl, ownerCreds);
      assert.equal(ownerLogin.status, 200, 'Owner panel account logs in through the real API');
      ownerApiToken = ownerLogin.token;
      const managerLogin = await h.apiLogin(host.baseUrl, managerCreds);
      assert.equal(managerLogin.status, 200, 'Manager panel account logs in through the real API');
      managerToken = managerLogin.token;
      const list = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerApiToken });
      assert.equal(list.status, 200, 'Owner session reads /api/panel-accounts');
      assert.equal(list.json.items.length, 6, 'six synthetic fixture panel accounts are seeded');
      for (const item of list.json.items) assert.deepEqual(Object.keys(item).sort(), ACCOUNT_VIEW_KEYS, 'AccountView shape has no secret/Telegram/access-key/config fields');
      const listText = JSON.stringify(list.json);
      assert.equal(/"(password|hash|salt|accessKey|telegramUserId|configSource|sessionToken)"\s*:/i.test(listText), false, 'panel-account list exposes no secret or Telegram/key fields');
      const ownerRow = list.json.items.find(item => item.username === 'owner.panel');
      assert.equal(ownerRow.primaryRole, 'owner');
      assert.deepEqual(ownerRow.additionalRoles, []);
      assert.deepEqual(ownerRow.customerScope, []);
      assert.deepEqual(ownerRow.groupScope, []);
      assert.equal(ownerRow.active, true);
      const tempRow = list.json.items.find(item => item.username === 'operator.temp');
      assert.equal(tempRow.mustChangePassword, true, 'seeded temporary-password account requires change');
      const state = await h.apiRequest(host.baseUrl, '/api/state', { token: ownerApiToken });
      assert.equal(state.status, 200);
      const legacy = await h.apiRequest(host.baseUrl, '/api/staff', { token: manifest.ownerToken });
      assert.equal(legacy.status, 200, 'legacy /api/staff directory is preserved unchanged');
      assert.equal(legacy.json.items.some(item => String(item.telegramUserId) === 'owner.panel' || item.username), false, 'panel accounts never appear in the legacy staff directory');
      assert.equal(legacy.json.items.some(item => item.telegramUserId === '101'), true, 'legacy config staff still listed');
      baseline = {
        accounts: list.json.items.length,
        legacyStaff: legacy.json.items.length,
        orders: state.json.state.orders.length,
        entries: state.json.state.entries.length,
        messages: state.json.state.messages.length,
        groups: state.json.state.groups.length
      };
      record.baseline = baseline;
    });

    await step('non-owner-no-nav-and-direct-403', async () => {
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
        assert.equal((await page.locator('body').innerText()).includes('حساب‌های پنل'), false, `${role} body mentions no panel-account screen`);
        const apiSession = await h.apiLogin(host.baseUrl, credentials);
        assert.equal(apiSession.status, 200, `${role} real API login`);
        const token = apiSession.token;
        for (const [method, apiPath, body] of [
          ['GET', '/api/panel-accounts', undefined],
          ['POST', '/api/panel-accounts', { username: 'blocked.account', displayName: 'x', primaryRole: 'operator' }],
          ['PUT', '/api/panel-accounts/00000000-0000-0000-0000-000000000001', { displayName: 'x', expectedVersion: 1 }],
          ['POST', '/api/panel-accounts/00000000-0000-0000-0000-000000000001/credential/reset', { expectedVersion: 1 }],
          ['POST', '/api/panel-accounts/00000000-0000-0000-0000-000000000001/disable', { expectedVersion: 1 }],
          ['POST', '/api/panel-accounts/00000000-0000-0000-0000-000000000001/enable', { expectedVersion: 1 }],
          ['GET', '/api/approvals/inbox', undefined]
        ]) {
          if (method === 'GET' && apiPath === '/api/approvals/inbox' && role === 'manager') {
            const managerInbox = await h.apiRequest(host.baseUrl, apiPath, { token });
            assert.equal(managerInbox.status, 200, 'Manager session can list the empty in-panel inbox');
            assert.deepEqual(managerInbox.json.items, [], 'no pending approvals at start');
            continue;
          }
          const outcome = await h.apiRequest(host.baseUrl, apiPath, { token, method, body });
          assert.equal(outcome.status, 403, `${role} ${method} ${apiPath} must be 403 (saw ${outcome.status})`);
          assert.equal(outcome.json?.approvalRequired, undefined, 'non-Owner is denied before any approval challenge');
        }
        const legacyInbox = await h.apiRequest(host.baseUrl, '/api/approvals/inbox', { token: manifest.ownerToken });
        assert.equal(legacyInbox.status, 403, 'legacy 64-char key is rejected by the in-panel approval channel (no fallback)');
        if (role === 'manager') {
          // Fixture Manager panel account has no explicit CustomerScope yet; the existing
          // Manager-only report/queue-settings endpoints fail closed 403 (asserted in AUTH-05).
          assert.ok(panel.failedResponses.some(entry => entry.path === '/api/manager-reports' && entry.status === 403), 'unscoped panel Manager fails closed on manager reports');
          cleanPanel(panel, { expected403: [{ method: 'GET', path: '/api/manager-reports' }, { method: 'GET', path: '/api/review/queue/settings' }] });
        } else {
          cleanPanel(panel);
        }
        observed.push(role);
        await panel.context.close();
      }
      record.nonOwners = observed;
      const list = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerApiToken });
      assert.equal(list.json.items.length, baseline.accounts, 'non-owner attempts created no panel account');
    });

    await step('owner-s16-screen-controls-owner-row-no-credential-controls', async () => {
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
      await ownerLogin(page, env, ownerCreds);
      await openStaff(page);
      assert.equal((await page.locator('.staff-screen h1').innerText()).trim(), TITLE);
      assert.ok((await page.locator('.staff-screen').innerText()).includes(LEDE), 'S-16 lede is shown');
      assert.ok((await page.locator('.staff-screen').innerText()).includes(PAGE_NOTE), 'in-panel approval note is shown');
      assert.equal((await page.locator('.staff-screen .panel h2').innerText()).trim(), 'حساب‌های پنل');
      const headers = (await page.locator('.staff-screen table.r-table thead th').allTextContents()).map(text => text.trim());
      assert.deepEqual(headers, HEADERS, 'S-16 headers: username accounts/credential state/roles/scope; no Telegram id, access key or source column');
      assert.equal(await page.locator('.staff-screen table.r-table tbody tr').count(), baseline.accounts);
      const screenText = await page.locator('.staff-screen').innerText();
      for (const forbidden of FORBIDDEN_SCREEN_TEXT) assert.equal(screenText.includes(forbidden), false, `S-16 screen must not show «${forbidden}»`);
      const ownerRow = accountRow(page, 'owner.panel');
      await ownerRow.waitFor();
      assert.ok((await ownerRow.innerText()).includes(OWNER_NOTE), 'Owner row shows the protected-account note');
      assert.deepEqual(await ownerRow.locator('button').allTextContents(), ['ویرایش نام نمایشی'], 'Owner row has only the display-name control');
      for (const hidden of ['بازنشانی گذرواژه', 'غیرفعال کردن', 'فعال کردن', 'ویرایش']) {
        assert.equal(await ownerRow.getByRole('button', { name: hidden, exact: true }).count(), 0, `Owner row has no «${hidden}» control`);
      }
      assert.equal((await ownerRow.locator('td[data-l="نقش‌های اضافه"]').innerText()).trim(), '—', 'Owner row has no additional roles');
      assert.equal((await ownerRow.locator('td[data-l="وضعیت گذرواژه"]').innerText()).trim(), CRED_ACTIVE);
      const tempRow = accountRow(page, 'operator.temp');
      assert.equal((await tempRow.locator('td[data-l="وضعیت گذرواژه"]').innerText()).trim(), CRED_TEMP, 'temporary credential state is shown');
      const operatorRow = accountRow(page, 'operator.panel');
      assert.equal((await operatorRow.locator('td[data-l="وضعیت گذرواژه"]').innerText()).trim(), CRED_ACTIVE);
      for (const action of ['ویرایش', 'بازنشانی گذرواژه', 'غیرفعال کردن']) {
        assert.equal(await tempRow.getByRole('button', { name: action, exact: true }).count(), 1, `non-Owner row exposes «${action}»`);
      }

      // Create dialog: username account fields only; Owner is never offered as a role.
      await page.getByRole('button', { name: 'حساب پنل جدید', exact: true }).click();
      const dialog = page.getByRole('dialog', { name: 'حساب پنل جدید', exact: true });
      await dialog.waitFor();
      const role = dialog.getByLabel('نقش اصلی', { exact: true });
      assert.deepEqual(await role.locator('option').allTextContents(), ['مدیر', 'اپراتور', 'حسابدار', 'پشتیبان']);
      assert.deepEqual(await role.locator('option').evaluateAll(options => options.map(option => option.value)), ['manager', 'operator', 'accountant', 'support'], 'Owner role is never grantable');
      assert.equal(await dialog.locator('input[name="telegramUserId"], input[name="telegramId"], input[name="accessKey"], input[name="key"], input[name="configSource"]').count(), 0, 'no Telegram id/access-key/config-source input');
      assert.equal(await dialog.getByLabel('نام کاربری', { exact: true }).count(), 1);
      assert.equal(await dialog.getByLabel('نام نمایشی', { exact: true }).count(), 1);
      const firstChecks = await dialog.locator('input[name="additionalRoles"]').evaluateAll(inputs => inputs.map(input => input.value));
      assert.deepEqual(firstChecks, ['manager', 'accountant', 'support'], 'additional-role checks exclude the primary role and Owner');
      await role.selectOption('manager');
      const secondChecks = await dialog.locator('input[name="additionalRoles"]').evaluateAll(inputs => inputs.map(input => input.value));
      assert.deepEqual(secondChecks, ['operator', 'accountant', 'support'], 'additional-role checks never offer Owner');
      const customers = dialog.getByLabel('دامنهٔ مشتریان (اختیاری)', { exact: true });
      const groups = dialog.getByLabel('دامنهٔ گروه‌ها (اختیاری)', { exact: true });
      await waitFor(async () => {
        const values = await customers.locator('option').evaluateAll(options => options.map(option => option.value));
        return values.includes('12') && values.includes('21');
      }, 'customer scope options loaded');
      await waitFor(async () => {
        const values = await groups.locator('option').evaluateAll(options => options.map(option => option.value));
        return values.includes('-1201');
      }, 'group scope options loaded');
      assert.ok((await groups.locator('option').allTextContents()).some(text => text.includes('گروه آزمایشی مصنوعی')), 'known group title is shown');
      await dialog.getByRole('button', { name: 'انصراف', exact: true }).click();
      await dialog.waitFor({ state: 'hidden' });
      record.screen = { headers, rows: baseline.accounts };
    });

    let firstTempPassword;
    await step('create-account-inpanel-approval-waiting-temp-password-once-scope-additional-roles', async () => {
      const page = ownerPanel.page;
      await page.getByRole('button', { name: 'حساب پنل جدید', exact: true }).click();
      const dialog = page.getByRole('dialog', { name: 'حساب پنل جدید', exact: true });
      await dialog.waitFor();
      await dialog.getByLabel('نام کاربری', { exact: true }).fill(NEW_USERNAME);
      await dialog.getByLabel('نام نمایشی', { exact: true }).fill(NEW_DISPLAY);
      await dialog.getByLabel('نقش اصلی', { exact: true }).selectOption('manager');
      await dialog.locator('input[name="additionalRoles"][value="accountant"]').check();
      await dialog.locator('input[name="additionalRoles"][value="operator"]').check();
      const customers = dialog.getByLabel('دامنهٔ مشتریان (اختیاری)', { exact: true });
      const groups = dialog.getByLabel('دامنهٔ گروه‌ها (اختیاری)', { exact: true });
      await waitFor(async () => (await customers.locator('option').evaluateAll(options => options.map(option => option.value))).includes('12'), 'customer 12 option');
      await waitFor(async () => (await groups.locator('option').evaluateAll(options => options.map(option => option.value))).includes('-1201'), 'group -1201 option');
      await customers.selectOption(['12']);
      await groups.selectOption(['-1201']);
      await dialog.getByRole('button', { name: 'ایجاد حساب پنل', exact: true }).click();

      await approveUiMutation({ method: 'POST', path: '/api/panel-accounts', action: 'ایجاد حساب پنل', managerToken, ownerApiToken });

      const { dialog: tempDialog, password } = await readTempPasswordDialog(page);
      firstTempPassword = password;
      assert.ok((await tempDialog.innerText()).includes(NEW_USERNAME), 'temporary-password dialog names the account username');
      assert.ok((await tempDialog.innerText()).includes(NEW_DISPLAY), 'temporary-password dialog names the account display name');
      await closeTempPasswordDialog(page, tempDialog, password);
      await dialog.waitFor({ state: 'hidden' });
      await page.getByText(CREATE_NOTICE, { exact: true }).waitFor();

      const row = accountRow(page, NEW_USERNAME);
      await row.waitFor();
      assert.equal((await row.locator('td[data-l="نام نمایشی"]').innerText()).trim(), NEW_DISPLAY);
      assert.equal((await row.locator('td[data-l="نقش اصلی"]').innerText()).trim(), 'مدیر');
      assert.equal((await row.locator('td[data-l="نقش‌های اضافه"]').innerText()).trim(), 'حسابدار، اپراتور');
      assert.equal((await row.locator('td[data-l="دامنهٔ مشتریان"]').innerText()).trim(), '12');
      assert.equal((await row.locator('td[data-l="دامنهٔ گروه‌ها"]').innerText()).trim(), '-1201');
      assert.equal((await row.locator('td[data-l="وضعیت"]').innerText()).trim(), 'فعال');
      assert.equal((await row.locator('td[data-l="وضعیت گذرواژه"]').innerText()).trim(), CRED_TEMP);

      const posts = tracker.requests.filter(entry => entry.method === 'POST' && entry.path === '/api/panel-accounts');
      assert.ok(posts.length >= 2, 'challenge request + approved retry recorded');
      assert.equal(posts[0].approval, null, 'first create request had no approval header');
      assert.equal(posts.at(-1).approval, [...claimedChallenges].at(-1), 'approved retry carried X-GoldSettle-Approval');
      assert.equal(posts[0].postData, posts.at(-1).postData, 'approval retry replays the identical body');
      assert.deepEqual(JSON.parse(posts[0].postData), {
        username: NEW_USERNAME, displayName: NEW_DISPLAY, primaryRole: 'manager',
        additionalRoles: ['accountant', 'operator'], customerScope: ['12'], groupScope: [-1201]
      });
      const createResponse = tracker.responses.filter(entry => entry.method === 'POST' && entry.path === '/api/panel-accounts' && entry.status === 201).at(-1);
      assert.ok(createResponse, '201 created response recorded');
      const createJson = JSON.stringify(createResponse.body);
      assert.equal(/"(hash|salt|accessKey|telegramUserId|configSource)"\s*:/i.test(createJson), false, 'create response exposes no hash/key/Telegram fields');
      assert.equal(createJson.split(password).length - 1, 1, 'create response carries the temporary password once (inside temporaryPassword)');
      assert.equal(createResponse.body.temporaryPassword, password);
      assert.equal(createResponse.body.account.mustChangePassword, true);

      const list = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerApiToken });
      const created = list.json.items.find(item => item.username === NEW_USERNAME);
      assert.ok(created, 'created panel account is persisted and listed from PostgreSQL');
      assert.equal(created.primaryRole, 'manager');
      assert.deepEqual(created.additionalRoles, ['accountant', 'operator']);
      assert.deepEqual(created.customerScope, ['12']);
      assert.deepEqual(created.groupScope, [-1201]);
      assert.equal(created.active, true);
      assert.equal(created.hasCredential, true);
      assert.equal(created.mustChangePassword, true);
      assert.equal(created.version, 1);
      record.created = { username: NEW_USERNAME, roles: created.additionalRoles, customerScope: created.customerScope, groupScope: created.groupScope };
    });

    await step('login-temp-forced-change-additional-role-and-scope', async () => {
      // Temp-password login in the real browser → forced change → manager shell.
      const panel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(panel);
      const page = panel.page;
      await page.goto(env.baseUrl + '/');
      await h.waitForLogin(page);
      await h.login(page, { username: NEW_USERNAME, password: firstTempPassword, role: 'manager' });
      await page.getByRole('heading', { name: 'تغییر گذرواژه', level: 1, exact: true }).waitFor();
      await page.getByLabel('گذرواژهٔ فعلی', { exact: true }).fill(firstTempPassword);
      await page.getByLabel('گذرواژهٔ جدید', { exact: true }).fill(NEW_PASSWORD);
      await page.getByLabel('تکرار گذرواژهٔ جدید', { exact: true }).fill(NEW_PASSWORD);
      await page.getByRole('button', { name: 'ذخیرهٔ گذرواژه', exact: true }).click();
      await page.getByRole('heading', { name: 'داشبورد تسویه', level: 2, exact: true }).waitFor();
      const snapshot = await storageSnapshot(page);
      assertNoSecretsInSnapshot(snapshot, [firstTempPassword, NEW_PASSWORD], 'manager shell after forced change');
      cleanPanel(panel);
      await panel.context.close();

      assert.equal((await h.apiLogin(host.baseUrl, { username: NEW_USERNAME, password: firstTempPassword, role: 'manager' })).status, 401, 'old temporary password is rejected after first change');
      const managerLogin = await h.apiLogin(host.baseUrl, { username: NEW_USERNAME, password: NEW_PASSWORD, role: 'manager' });
      assert.equal(managerLogin.status, 200, 'new password logs in as primary manager role');
      assert.equal(managerLogin.json.mustChangePassword, false);
      const mgrToken = managerLogin.token;
      const state = await h.apiRequest(host.baseUrl, '/api/state', { token: mgrToken });
      assert.equal(state.status, 200);
      assert.equal(state.json.role, 'manager');
      assert.equal(state.json.state, undefined, 'Manager state is the reduced scoped view');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/policies?customer=12&due=2026-01-15', { token: mgrToken })).status, 200, 'explicit customer scope 12 allowed');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/policies?customer=21&due=2026-01-15', { token: mgrToken })).status, 403, 'explicit customer scope 21 denied');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: mgrToken })).status, 403, 'Manager panel account cannot manage panel accounts');
      const accountantLogin = await h.apiLogin(host.baseUrl, { username: NEW_USERNAME, password: NEW_PASSWORD, role: 'accountant' });
      assert.equal(accountantLogin.status, 200, 'additional non-Owner role accountant logs in');
      assert.equal(accountantLogin.json.role, 'accountant');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: accountantLogin.token })).status, 200, 'accountant role session reaches its panel state');
      const operatorLogin = await h.apiLogin(host.baseUrl, { username: NEW_USERNAME, password: NEW_PASSWORD, role: 'operator' });
      assert.equal(operatorLogin.status, 200, 'additional non-Owner role operator logs in');
      assert.equal(operatorLogin.json.role, 'operator');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/groups/-1201/members', { token: operatorLogin.token })).status, 200, 'explicit group scope -1201 allows the known group');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/groups/-9999/members', { token: operatorLogin.token })).status, 403, 'group outside the explicit scope is denied');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: operatorLogin.token })).status, 200, 'operator state succeeds within explicit group scope');
      createdRoleTokens.push(mgrToken, accountantLogin.token, operatorLogin.token);
      for (const unauthorizedRole of ['support', 'owner']) {
        const attempt = await h.apiLogin(host.baseUrl, { username: NEW_USERNAME, password: NEW_PASSWORD, role: unauthorizedRole });
        assert.equal(attempt.status, 401, `unassigned role ${unauthorizedRole} is rejected`);
      }
      record.rolesAndScope = { primary: 'manager', additional: ['accountant', 'operator'], uniqueRolePerSession: true };
    });

    let accountId;
    await step('edit-scope-role-immediate-revocation-stale-409-duplicate-409', async () => {
      const page = ownerPanel.page;
      const listBefore = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerApiToken });
      const created = listBefore.json.items.find(item => item.username === NEW_USERNAME);
      accountId = created.id;
      assert.equal(created.version, 1, 'forced first-login change does not bump the account version');

      const managerLogin = await h.apiLogin(host.baseUrl, { username: NEW_USERNAME, password: NEW_PASSWORD, role: 'manager' });
      const accountantLogin = await h.apiLogin(host.baseUrl, { username: NEW_USERNAME, password: NEW_PASSWORD, role: 'accountant' });
      assert.equal(managerLogin.status, 200);
      assert.equal(accountantLogin.status, 200);
      const oldManagerToken = managerLogin.token;
      const oldAccountantToken = accountantLogin.token;
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: oldManagerToken })).status, 200);

      const row = accountRow(page, NEW_USERNAME);
      await row.getByRole('button', { name: 'ویرایش', exact: true }).click();
      const dialog = page.getByRole('dialog', { name: 'ویرایش حساب پنل', exact: true });
      await dialog.waitFor();
      assert.ok((await dialog.innerText()).includes(NEW_USERNAME), 'edit dialog shows the immutable username');
      assert.equal(await dialog.locator('input[name="username"], input[name="telegramUserId"], input[name="accessKey"]').count(), 0, 'username is not editable and no Telegram/key fields exist');
      assert.deepEqual(await dialog.getByLabel('نقش اصلی', { exact: true }).locator('option').evaluateAll(options => options.map(option => option.value)), ['manager', 'operator', 'accountant', 'support']);
      await dialog.getByLabel('نام نمایشی', { exact: true }).fill(NEW_DISPLAY_EDIT);
      await dialog.locator('input[name="additionalRoles"][value="accountant"]').uncheck();
      await dialog.locator('input[name="additionalRoles"][value="operator"]').uncheck();
      await dialog.locator('input[name="additionalRoles"][value="support"]').check();
      const customers = dialog.getByLabel('دامنهٔ مشتریان (اختیاری)', { exact: true });
      const groups = dialog.getByLabel('دامنهٔ گروه‌ها (اختیاری)', { exact: true });
      await waitFor(async () => (await customers.locator('option').evaluateAll(options => options.map(option => option.value))).includes('21'), 'customer 21 option');
      await customers.selectOption(['21']);
      await groups.selectOption([]);
      await dialog.getByRole('button', { name: 'ذخیرهٔ تغییرات', exact: true }).click();

      await approveUiMutation({ method: 'PUT', path: `/api/panel-accounts/${accountId}`, action: 'ویرایش حساب پنل', managerToken, ownerApiToken });
      await dialog.waitFor({ state: 'hidden' });
      await page.getByText(EDIT_NOTICE, { exact: true }).waitFor();
      await waitFor(async () => (await accountRow(page, NEW_USERNAME).locator('td[data-l="دامنهٔ مشتریان"]').innerText()).trim() === '21', 'scope updated in row');
      const updatedRow = accountRow(page, NEW_USERNAME);
      assert.equal((await updatedRow.locator('td[data-l="نام نمایشی"]').innerText()).trim(), NEW_DISPLAY_EDIT);
      assert.equal((await updatedRow.locator('td[data-l="نقش‌های اضافه"]').innerText()).trim(), 'پشتیبان');
      assert.equal((await updatedRow.locator('td[data-l="دامنهٔ گروه‌ها"]').innerText()).trim(), '—');
      assert.equal((await updatedRow.locator('td[data-l="وضعیت گذرواژه"]').innerText()).trim(), CRED_ACTIVE, 'credential status reflects the changed personal password');
      const putRequests = tracker.requests.filter(entry => entry.method === 'PUT' && entry.path === `/api/panel-accounts/${accountId}`);
      assert.ok(putRequests.length >= 2);
      assert.deepEqual(JSON.parse(putRequests[0].postData), {
        displayName: NEW_DISPLAY_EDIT, primaryRole: 'manager', additionalRoles: ['support'],
        customerScope: ['21'], groupScope: [], expectedVersion: 1
      });
      assert.equal(putRequests[0].postData, putRequests.at(-1).postData);
      assert.equal(putRequests.at(-1).approval, [...claimedChallenges].at(-1));

      // Immediate revocation: every session of the edited account is 401 on the next request.
      for (const token of createdRoleTokens) {
        assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token })).status, 401, 'every pre-edit session of the account is revoked immediately');
      }
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: oldManagerToken })).status, 401, 'edited account manager session revoked immediately');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: oldAccountantToken })).status, 401, 'edited account accountant session revoked immediately');
      const freshManager = await h.apiLogin(host.baseUrl, { username: NEW_USERNAME, password: NEW_PASSWORD, role: 'manager' });
      assert.equal(freshManager.status, 200);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/policies?customer=21&due=2026-01-15', { token: freshManager.token })).status, 200, 'new scope 21 allowed');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/policies?customer=12&due=2026-01-15', { token: freshManager.token })).status, 403, 'old scope 12 denied');
      assert.equal((await h.apiLogin(host.baseUrl, { username: NEW_USERNAME, password: NEW_PASSWORD, role: 'accountant' })).status, 401, 'removed additional role accountant is 401');
      assert.equal((await h.apiLogin(host.baseUrl, { username: NEW_USERNAME, password: NEW_PASSWORD, role: 'operator' })).status, 401, 'removed additional role operator is 401');
      const supportLogin = await h.apiLogin(host.baseUrl, { username: NEW_USERNAME, password: NEW_PASSWORD, role: 'support' });
      assert.equal(supportLogin.status, 200, 'newly added additional role support logs in');

      // Stale version: out-of-band approved update bumps version; open UI dialog then 409 inline.
      const current = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerApiToken });
      const currentAccount = current.json.items.find(item => item.id === accountId);
      assert.equal(currentAccount.version, 2);
      const bump = await apiPanelRequest(ownerApiToken, managerToken, 'PUT', `/api/panel-accounts/${accountId}`, {
        displayName: 'مدیر آزمایشی S16 ویرایش ۲', expectedVersion: 2
      });
      assert.equal(bump.retry.status, 200, 'out-of-band approved update succeeds');
      assert.equal(bump.retry.json.account.version, 3);
      // UI row still holds version 2 until reload.
      await accountRow(page, NEW_USERNAME).getByRole('button', { name: 'ویرایش', exact: true }).click();
      await dialog.waitFor();
      await dialog.getByLabel('نام نمایشی', { exact: true }).fill('نام قدیمی');
      await dialog.getByRole('button', { name: 'ذخیرهٔ تغییرات', exact: true }).click();
      const staleChallenge = await nextChallenge('PUT', `/api/panel-accounts/${accountId}`, 'stale-version challenge');
      const staleWaiting = page.getByRole('dialog', { name: WAITING_TITLE, exact: true });
      await staleWaiting.waitFor();
      await staleWaiting.getByText(PENDING_TEXT, { exact: true }).waitFor({ timeout: 15000 });
      const staleApprove = await h.apiApproveInPanel(host.baseUrl, managerToken, staleChallenge.id, {});
      assert.equal(staleApprove.status, 204, 'pending stale-version challenge approved');
      await dialog.getByText(STALE_ERROR, { exact: true }).waitFor();
      assert.equal(await dialog.isVisible(), true, 'stale edit keeps the dialog open');
      await dialog.getByRole('button', { name: 'انصراف', exact: true }).click();
      await dialog.waitFor({ state: 'hidden' });

      // Reload to refresh the list (memory-only session) before the duplicate/validation checks.
      await page.reload();
      await h.waitForLogin(page);
      await h.login(page, ownerCreds);
      await page.getByRole('heading', { name: 'صف پیام‌ها', level: 2, exact: true }).waitFor();
      await openStaff(page);

      // Duplicate username: real server 409 after independent Manager approval, inline in the dialog.
      await page.getByRole('button', { name: 'حساب پنل جدید', exact: true }).click();
      const createDialog = page.getByRole('dialog', { name: 'حساب پنل جدید', exact: true });
      await createDialog.waitFor();
      await createDialog.getByLabel('نام کاربری', { exact: true }).fill('manager.panel');
      await createDialog.getByLabel('نام نمایشی', { exact: true }).fill('نام کاربری تکراری');
      await createDialog.getByLabel('نقش اصلی', { exact: true }).selectOption('operator');
      await createDialog.getByRole('button', { name: 'ایجاد حساب پنل', exact: true }).click();
      await approveUiMutation({ method: 'POST', path: '/api/panel-accounts', action: 'ایجاد حساب پنل', managerToken, ownerApiToken });
      await createDialog.getByText(DUP_ERROR, { exact: true }).waitFor();
      assert.equal(await createDialog.isVisible(), true, 'duplicate username keeps the create dialog open');
      await createDialog.getByRole('button', { name: 'انصراف', exact: true }).click();
      await createDialog.waitFor({ state: 'hidden' });
      const afterDuplicate = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerApiToken });
      assert.equal(afterDuplicate.json.items.length, baseline.accounts + 1, 'duplicate username created nothing');

      // Client-side validation never reaches the API.
      const postsBefore = tracker.requests.filter(entry => entry.method === 'POST' && entry.path === '/api/panel-accounts').length;
      await page.getByRole('button', { name: 'حساب پنل جدید', exact: true }).click();
      await createDialog.waitFor();
      await createDialog.getByRole('button', { name: 'ایجاد حساب پنل', exact: true }).click();
      await createDialog.getByText('نام کاربری الزامی است.', { exact: true }).waitFor();
      await createDialog.getByLabel('نام کاربری', { exact: true }).fill('bad name');
      await createDialog.getByLabel('نام نمایشی', { exact: true }).fill('نام');
      await createDialog.getByRole('button', { name: 'ایجاد حساب پنل', exact: true }).click();
      await createDialog.getByText('نام کاربری باید بدون فاصله و حداکثر ۶۴ نویسه باشد.', { exact: true }).waitFor();
      await createDialog.getByLabel('نام کاربری', { exact: true }).fill('valid.new');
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
      record.edit = { revokedSessions: true, stale409: true, duplicate409: true, clientValidation: true };
    });

    let secondTempPassword;
    await step('reset-disable-enable-and-owner-negative', async () => {
      const page = ownerPanel.page;
      // Reload to see the latest version (3) after the out-of-band bump.
      await page.reload();
      await h.waitForLogin(page);
      await h.login(page, ownerCreds);
      await page.getByRole('heading', { name: 'صف پیام‌ها', level: 2, exact: true }).waitFor();
      await openStaff(page);

      // Credential reset: confirm → in-panel approval → fresh one-time temporary password.
      const confirmBefore = confirms.length;
      await accountRow(page, NEW_USERNAME).getByRole('button', { name: 'بازنشانی گذرواژه', exact: true }).click();
      await waitFor(() => confirms.length === confirmBefore + 1, 'reset confirm dialog');
      assert.equal(confirms.at(-1).type, 'confirm');
      assert.equal(confirms.at(-1).message, 'با بازنشانی گذرواژه، گذرواژهٔ قبلی نامعتبر و همهٔ نشست‌های این حساب فوراً قطع می‌شود.');
      await approveUiMutation({ method: 'POST', path: `/api/panel-accounts/${accountId}/credential/reset`, action: 'بازنشانی گذرواژهٔ حساب پنل', managerToken, ownerApiToken });
      const { dialog: resetDialog, password } = await readTempPasswordDialog(page);
      secondTempPassword = password;
      assert.notEqual(secondTempPassword, firstTempPassword, 'reset issues a fresh temporary password');
      await closeTempPasswordDialog(page, resetDialog, secondTempPassword);
      await page.getByText('گذرواژهٔ موقت بازنشانی شد.', { exact: true }).waitFor();
      const resetPosts = tracker.requests.filter(entry => entry.method === 'POST' && entry.path === `/api/panel-accounts/${accountId}/credential/reset`);
      assert.deepEqual(JSON.parse(resetPosts[0].postData), { expectedVersion: 3 });
      assert.equal((await h.apiLogin(host.baseUrl, { username: NEW_USERNAME, password: NEW_PASSWORD, role: 'manager' })).status, 401, 'old password rejected after reset');
      const tempLogin = await h.apiLogin(host.baseUrl, { username: NEW_USERNAME, password: secondTempPassword, role: 'manager' });
      assert.equal(tempLogin.status, 200, 'new temporary password logs in');
      assert.equal(tempLogin.json.mustChangePassword, true);
      const tempSession = tempLogin.token;

      // Disable: session revoked immediately, login rejected, row inactive.
      const disableConfirmBefore = confirms.length;
      await accountRow(page, NEW_USERNAME).getByRole('button', { name: 'غیرفعال کردن', exact: true }).click();
      await waitFor(() => confirms.length === disableConfirmBefore + 1, 'disable confirm dialog');
      assert.equal(confirms.at(-1).message, 'با غیرفعال‌سازی، دسترسی این حساب پنل فوراً قطع می‌شود.');
      await approveUiMutation({ method: 'POST', path: `/api/panel-accounts/${accountId}/disable`, action: 'غیرفعال‌سازی حساب پنل', managerToken, ownerApiToken });
      await page.getByText('حساب پنل غیرفعال شد.', { exact: true }).waitFor();
      await waitFor(async () => (await accountRow(page, NEW_USERNAME).locator('td[data-l="وضعیت"]').innerText()).trim() === 'غیرفعال', 'row inactive');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: tempSession })).status, 401, 'disabled account session is 401 immediately');
      assert.equal((await h.apiLogin(host.baseUrl, { username: NEW_USERNAME, password: secondTempPassword, role: 'manager' })).status, 401, 'disabled account cannot log in');
      const disabledRow = accountRow(page, NEW_USERNAME);
      assert.equal(await disabledRow.getByRole('button', { name: 'فعال کردن', exact: true }).count(), 1);
      assert.equal(await disabledRow.getByRole('button', { name: 'غیرفعال کردن', exact: true }).count(), 0);

      // Enable: reactivation keeps the temporary-password requirement (no credential reset).
      await accountRow(page, NEW_USERNAME).getByRole('button', { name: 'فعال کردن', exact: true }).click();
      await approveUiMutation({ method: 'POST', path: `/api/panel-accounts/${accountId}/enable`, action: 'فعال‌سازی حساب پنل', managerToken, ownerApiToken });
      await page.getByText('حساب پنل فعال شد.', { exact: true }).waitFor();
      await waitFor(async () => (await accountRow(page, NEW_USERNAME).locator('td[data-l="وضعیت"]').innerText()).trim() === 'فعال', 'row active again');
      assert.equal((await accountRow(page, NEW_USERNAME).locator('td[data-l="وضعیت گذرواژه"]').innerText()).trim(), CRED_TEMP, 'reactivation does not clear mustChangePassword');
      const reLogin = await h.apiLogin(host.baseUrl, { username: NEW_USERNAME, password: secondTempPassword, role: 'manager' });
      assert.equal(reLogin.status, 200);
      assert.equal(reLogin.json.mustChangePassword, true);

      // Cancel from the waiting dialog: real cancel request, no state change, no pending approval.
      const versionBeforeCancel = (await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerApiToken })).json.items.find(item => item.id === accountId).version;
      const cancelConfirmBefore = confirms.length;
      await accountRow(page, NEW_USERNAME).getByRole('button', { name: 'بازنشانی گذرواژه', exact: true }).click();
      await waitFor(() => confirms.length === cancelConfirmBefore + 1, 'cancel-flow confirm');
      const cancelChallenge = await nextChallenge('POST', `/api/panel-accounts/${accountId}/credential/reset`, 'cancel challenge');
      const waiting = page.getByRole('dialog', { name: WAITING_TITLE, exact: true });
      await waiting.waitFor();
      await waiting.getByText(PENDING_TEXT, { exact: true }).waitFor({ timeout: 15000 });
      await waiting.getByRole('button', { name: 'لغو درخواست', exact: true }).click();
      await waiting.waitFor({ state: 'hidden' });
      await page.getByText(CANCELED_ERROR, { exact: true }).waitFor();
      const inboxAfterCancel = await h.apiInbox(host.baseUrl, managerToken);
      assert.equal(inboxAfterCancel.json.items.some(item => item.id === cancelChallenge.id), false, 'cancelled request disappears from the Manager inbox');
      const approveAfterCancel = await h.apiApproveInPanel(host.baseUrl, managerToken, cancelChallenge.id, {});
      assert.equal(approveAfterCancel.status, 409, 'cancelled request can no longer be approved');
      const afterCancel = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerApiToken });
      assert.equal(afterCancel.json.items.find(item => item.id === accountId).version, versionBeforeCancel, 'cancel changed nothing');
      assert.equal((await h.apiLogin(host.baseUrl, { username: NEW_USERNAME, password: secondTempPassword, role: 'manager' })).status, 200, 'credential unchanged after cancel');

      // Missing approval on the real API leaves state unchanged.
      const missing = await h.apiRequest(host.baseUrl, '/api/panel-accounts', {
        token: ownerApiToken, method: 'POST', body: { username: 'unapproved.s16', displayName: 'بدون تأیید', primaryRole: 'operator' }
      });
      assert.equal(missing.status, 403);
      assert.equal(missing.json.approvalRequired, true);
      const cancelMissing = await h.apiRequest(host.baseUrl, `/api/approvals/${missing.json.approval.id}/cancel`, { token: ownerApiToken, method: 'POST' });
      assert.equal(cancelMissing.status, 204);
      const retryMissing = await h.apiRequest(host.baseUrl, '/api/panel-accounts', {
        token: ownerApiToken, method: 'POST', body: { username: 'unapproved.s16', displayName: 'بدون تأیید', primaryRole: 'operator' },
        headers: { 'X-GoldSettle-Approval': missing.json.approval.id }
      });
      assert.equal(retryMissing.status, 403, 'cancelled approval cannot authorize the mutation');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerApiToken })).json.items.some(item => item.username === 'unapproved.s16'), false);

      // Owner protections: API rejects reset/disable/enable/role/scope/active after approval; only display name may change.
      const ownerId = (await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerApiToken })).json.items.find(item => item.username === 'owner.panel').id;
      const ownerReset = await apiPanelRequest(ownerApiToken, managerToken, 'POST', `/api/panel-accounts/${ownerId}/credential/reset`, { expectedVersion: 1 });
      assert.equal(ownerReset.retry.status, 400, 'Owner credential reset is rejected even after approval');
      assert.equal(ownerReset.retry.json.error, OWNER_RESET_ERROR);
      const ownerDisable = await apiPanelRequest(ownerApiToken, managerToken, 'POST', `/api/panel-accounts/${ownerId}/disable`, { expectedVersion: 1 });
      assert.equal(ownerDisable.retry.status, 400, 'Owner disable is rejected even after approval');
      assert.ok(ownerDisable.retry.json.error.includes('مالک'));
      const ownerRole = await apiPanelRequest(ownerApiToken, managerToken, 'PUT', `/api/panel-accounts/${ownerId}`, { primaryRole: 'operator', expectedVersion: 1 });
      assert.equal(ownerRole.retry.status, 400, 'Owner role change is rejected');
      const ownerScope = await apiPanelRequest(ownerApiToken, managerToken, 'PUT', `/api/panel-accounts/${ownerId}`, { customerScope: ['12'], expectedVersion: 1 });
      assert.equal(ownerScope.retry.status, 400, 'Owner scope change is rejected');
      const ownerActive = await apiPanelRequest(ownerApiToken, managerToken, 'PUT', `/api/panel-accounts/${ownerId}`, { active: false, expectedVersion: 1 });
      assert.equal(ownerActive.retry.status, 400, 'Owner active change is rejected');

      // Owner display-name-only edit through the real UI: only display name field; approval; Owner session revoked.
      await accountRow(page, 'owner.panel').getByRole('button', { name: 'ویرایش نام نمایشی', exact: true }).click();
      const ownerDialog = page.getByRole('dialog', { name: 'ویرایش نام نمایشی مالک', exact: true });
      await ownerDialog.waitFor();
      assert.equal(await ownerDialog.locator('input').count(), 1, 'Owner edit dialog has only the display name input');
      assert.equal(await ownerDialog.locator('select, input[type="checkbox"], input[name="additionalRoles"]').count(), 0, 'Owner edit dialog has no role/scope/additional-role controls');
      assert.equal(await ownerDialog.locator('input[name="displayName"]').count(), 1);
      await ownerDialog.getByLabel('نام نمایشی', { exact: true }).fill(OWNER_NEW_DISPLAY);
      await ownerDialog.getByRole('button', { name: 'ذخیرهٔ تغییرات', exact: true }).click();
      const ownerChallenge = await nextChallenge('PUT', `/api/panel-accounts/${ownerId}`, 'Owner display-name challenge');
      const ownerWaiting = page.getByRole('dialog', { name: WAITING_TITLE, exact: true });
      await ownerWaiting.waitFor();
      await ownerWaiting.getByText(PENDING_TEXT, { exact: true }).waitFor({ timeout: 15000 });
      const ownerApprove = await h.apiApproveInPanel(host.baseUrl, managerToken, ownerChallenge.id, {});
      assert.equal(ownerApprove.status, 204, 'Owner display-name challenge approved by independent Manager');
      // Owner edit revokes the Owner's own sessions → UI returns to the login screen with the expiry notice.
      await page.getByRole('heading', { name: 'ورود به پنل', level: 1, exact: true }).waitFor({ timeout: 20000 });
      await page.getByText('نشست شما منقضی شده است؛ دوباره وارد شوید.', { exact: true }).waitFor();
      await h.login(page, ownerCreds);
      // The App keeps the last selected tab across an in-place re-login; the staff screen may
      // already be open, so only navigate when the inbox is showing.
      await waitFor(async () => (await page.locator('.staff-screen h1').count()) > 0 ||
        (await page.getByRole('heading', { name: 'صف پیام‌ها', level: 2, exact: true }).count()) > 0, 'post-login view');
      if ((await page.locator('.staff-screen h1').count()) === 0) await openStaff(page);
      await page.locator('.staff-screen table.r-table tbody tr').first().waitFor();
      assert.ok((await accountRow(page, 'owner.panel').locator('td[data-l="نام نمایشی"]').innerText()).trim() === OWNER_NEW_DISPLAY, 'Owner display name updated and Owner still Owner-only');
      assert.equal((await accountRow(page, 'owner.panel').locator('td[data-l="نقش اصلی"]').innerText()).trim(), 'مالک');
      assert.equal((await accountRow(page, 'owner.panel').locator('td[data-l="وضعیت"]').innerText()).trim(), 'فعال');
      record.owner = { apiResetRejected: true, apiRoleScopeRejected: true, displayNameEdited: true, sessionRevoked: true };

      // Secrets never leak to DOM, storage or console.
      const snapshot = await storageSnapshot(page);
      assertNoSecretsInSnapshot(snapshot, tempSecrets, 'Owner S-16 screen after lifecycle');
      assert.equal(consoleTexts.some(text => tempSecrets.some(secret => text.includes(secret))), false, 'console never logs a temporary password');
      assert.equal(tracker.requests.some(entry => tempSecrets.some(secret => (entry.postData ?? '').includes(secret))), false, 'temporary passwords are never sent in request bodies');
      record.secretLeaks = 0;
    });

    await step('restart-persistence-audit-no-secrets', async () => {
      assert.equal(tracker.responses.filter(entry => entry.path.startsWith('/api/panel-accounts') && entry.status === 403)
        .every(entry => entry.body && (entry.body.approvalRequired === true || entry.body.approvalPending === true)), true, 'every 403 on panel-account routes is a real approval challenge/pending');
      assert.equal(tracker.responses.filter(entry => entry.path.startsWith('/api/panel-accounts') && entry.status === 409)
        .every(entry => entry.body && typeof entry.body.error === 'string'), true, '409 conflicts carry the real server error');
      const excluded = cleanPanel(ownerPanel, {
        challenge403: [{ path: '/api/panel-accounts*' }],
        conflict409: [{ method: 'PUT', path: '/api/panel-accounts*' }, { method: 'POST', path: '/api/panel-accounts' }],
        unauthorized401: [{ method: 'GET', path: '/api/state' }, { method: 'GET', path: '/api/panel-accounts' }]
      });
      record.ownerClean = { excluded, challenges: claimedChallenges.size };
      await ownerPanel.context.close();
      const index = panels.indexOf(ownerPanel);
      if (index >= 0) panels.splice(index, 1);
      ownerPanel = null;

      // The Owner display-name edit revoked every earlier Owner session; start a fresh Owner API
      // session for the post-lifecycle reads (it is itself invalidated by the restart below).
      const preRestartOwner = await h.apiLogin(host.baseUrl, ownerCreds);
      assert.equal(preRestartOwner.status, 200);
      const before = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: preRestartOwner.token });
      assert.equal(before.status, 200);
      const beforeAccount = before.json.items.find(item => item.id === accountId);
      assert.equal(beforeAccount.displayName, 'مدیر آزمایشی S16 ویرایش ۲');
      assert.deepEqual(beforeAccount.additionalRoles, ['support']);
      assert.deepEqual(beforeAccount.customerScope, ['21']);
      assert.equal(beforeAccount.active, true);
      assert.equal(beforeAccount.mustChangePassword, true);

      const stateBefore = await h.apiRequest(host.baseUrl, '/api/state', { token: preRestartOwner.token });
      assert.equal(stateBefore.status, 200);
      const activity = stateBefore.json.state.activity ?? [];
      const accountActivity = activity.filter(item => String(item.kind).startsWith('panel_account_'));
      const activityText = JSON.stringify(accountActivity);
      for (const kind of ['panel_account_created', 'panel_account_updated', 'panel_account_credential_reset', 'panel_account_disabled', 'panel_account_enabled']) {
        assert.match(activityText, new RegExp(kind), `audit contains ${kind}`);
      }
      assert.ok(activity.some(item => item.kind === 'sensitive_approval'), 'audit contains independent approval rows');
      const auditRelevant = JSON.stringify(activity.filter(item => String(item.kind).startsWith('panel_account_') || item.kind === 'sensitive_approval'));
      assertNoSecretText(auditRelevant, tempSecrets, 'panel_account/sensitive_approval audit rows');
      assert.equal(/"password"\s*:|temporaryPassword|[0-9a-f]{64}/i.test(activityText), false, 'panel_account audit rows contain no password/hash/key material');
      const approvalRows = JSON.stringify(activity.filter(item => item.kind === 'sensitive_approval'));
      assert.equal(/\/approve|temporaryPassword|"password"/i.test(approvalRows), false, 'sensitive_approval audit rows carry no command/password/secret');
      assertNoSecretText(JSON.stringify(stateBefore.json), tempSecrets, 'GET /api/state');
      const snapshot = stateBefore.json.state;
      assert.equal(snapshot.orders.length, baseline.orders, 'financial orders untouched');
      assert.equal(snapshot.entries.length, baseline.entries, 'financial entries untouched');
      assert.equal(snapshot.messages.length, baseline.messages, 'messages untouched');
      assert.equal(snapshot.groups.length, baseline.groups, 'groups untouched');

      await host.stop();
      host = await h.startPolicyHost(env);
      assert.equal(host.ready, true, 'real host restarted against the same disposable PostgreSQL database');

      // Restart invalidates in-memory sessions; persisted panel accounts/roles/scopes persist.
      assert.equal((await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: ownerApiToken })).status, 401, 'pre-restart Owner session is 401');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: preRestartOwner.token })).status, 401, 'pre-restart API session is invalidated by restart');
      const freshOwner = await h.apiLogin(host.baseUrl, ownerCreds);
      assert.equal(freshOwner.status, 200);
      const after = await h.apiRequest(host.baseUrl, '/api/panel-accounts', { token: freshOwner.token });
      const afterAccount = after.json.items.find(item => item.id === accountId);
      assert.ok(afterAccount, 'panel account persisted across restart');
      assert.equal(afterAccount.displayName, 'مدیر آزمایشی S16 ویرایش ۲');
      assert.equal(afterAccount.primaryRole, 'manager');
      assert.deepEqual(afterAccount.additionalRoles, ['support']);
      assert.deepEqual(afterAccount.customerScope, ['21']);
      assert.deepEqual(afterAccount.groupScope, []);
      assert.equal(afterAccount.active, true);
      assert.equal(afterAccount.hasCredential, true);
      assert.equal(afterAccount.mustChangePassword, true);
      assert.equal(afterAccount.version, beforeAccount.version);
      const ownerAfter = after.json.items.find(item => item.username === 'owner.panel');
      assert.equal(ownerAfter.displayName, OWNER_NEW_DISPLAY);
      assert.equal(ownerAfter.primaryRole, 'owner');
      assert.equal(ownerAfter.active, true);
      const postRestartLogin = await h.apiLogin(host.baseUrl, { username: NEW_USERNAME, password: secondTempPassword, role: 'manager' });
      assert.equal(postRestartLogin.status, 200, 'temporary credential persists across restart');
      assert.equal(postRestartLogin.json.mustChangePassword, true, 'mustChangePassword persists across restart');
      const legacy = await h.apiRequest(host.baseUrl, '/api/staff', { token: manifest.ownerToken });
      assert.equal(legacy.status, 200);
      assert.equal(legacy.json.items.length, baseline.legacyStaff, 'legacy staff directory unchanged by panel-account lifecycle');
      record.restart = { persisted: true, sessionInvalidated: true, legacyUntouched: true };
    });

    await step('dark-mobile-clean-reload', async () => {
      const dark = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'dark' });
      panels.push(dark);
      await ownerLogin(dark.page, env, ownerCreds);
      await openStaff(dark.page);
      assert.equal(await dark.page.evaluate(() => matchMedia('(prefers-color-scheme: dark)').matches), true, 'dark scheme active');
      const darkBg = await dark.page.evaluate(() => getComputedStyle(document.body).backgroundColor);
      assert.notEqual(darkBg, 'rgb(244, 241, 234)', 'dark surface is not the light paper color');
      assert.ok(await dark.page.locator('.staff-screen table.r-table tbody tr').count() >= baseline.accounts);
      assert.equal(await dark.page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true, 'no horizontal overflow in dark desktop');

      // Open and close the create dialog in dark to confirm it renders cleanly.
      await dark.page.getByRole('button', { name: 'حساب پنل جدید', exact: true }).click();
      const darkDialog = dark.page.getByRole('dialog', { name: 'حساب پنل جدید', exact: true });
      await darkDialog.waitFor();
      assert.equal(await dark.page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true, 'no horizontal overflow with dialog open');
      await darkDialog.getByRole('button', { name: 'انصراف', exact: true }).click();
      await darkDialog.waitFor({ state: 'hidden' });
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
      const mobileOverflow = await mobilePage.evaluate(() => ({
        ok: document.documentElement.scrollWidth <= window.innerWidth,
        sw: document.documentElement.scrollWidth, iw: window.innerWidth
      }));
      assert.equal(mobileOverflow.ok, true, `no horizontal overflow on mobile (${mobileOverflow.sw} > ${mobileOverflow.iw})`);
      assert.equal(await mobilePage.locator('.staff-screen thead').isVisible(), false, 'table headers collapse into cards on mobile');
      assert.equal(await mobilePage.locator('td[data-l="وضعیت گذرواژه"]').first().isVisible(), true, 'mobile cards expose labelled cells');
      assert.equal(await mobilePage.getByRole('button', { name: 'حساب پنل جدید', exact: true }).isVisible(), true, 'primary action visible on mobile');
      assert.equal((await mobilePage.locator('body').innerText()).includes(OWNER_NOTE), true, 'Owner protected note visible on mobile cards');
      const mobileSnapshot = await storageSnapshot(mobilePage);
      assertNoSecretsInSnapshot(mobileSnapshot, tempSecrets, 'mobile S-16 screen');
      cleanPanel(mobile);
      await mobile.context.close();
      record.ui = { dark: true, mobile: true, overflow: false, consoleErrors: 0 };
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
