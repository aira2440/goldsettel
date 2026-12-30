'use strict';
// C11U2 — S-16 re-scoped staff/user management UI (existing 64-char access-key model).
// L3-real: real Chromium → real compiled panel (loopback relay in front of the real
// Program/API host) → disposable PostgreSQL. No /api/** interception.
//
// The owner mutations are guarded by the real independent Telegram approval provider
// (TelegramSensitiveApproval). As in 22/23, tests/GoldSettle.Tests/RealE2EPolicyHost.cs
// replaces only the outbound Telegram transport with a synthetic in-process handler;
// every browser /api/** request reaches the real API host and the disposable PostgreSQL
// database. No real Telegram outbound and no real customer data.
//
// E2E-C11U2-1 create Manager with scope via real form + approval; issue 64-char key in
//             the one-time dialog; Manager login and scoped access; owner-only 403.
// E2E-C11U2-2 one-time key dialog clears the key from the DOM on close; rotation/renewal
//             invalidates the old key; revoke invalidates the key; list/audit hold no raw key.
// E2E-C11U2-3 edit role/scope immediate effect after reload; deactivate/reactivate + new key;
//             stale version and duplicate/no-scope/invalid-role inline errors.
// E2E-C11U2-4 legacy-config staff edited/deactivated → config token 401; untouched legacy
//             config staff still 200; Owner row protected (rotation only).
// E2E-C11U2-5 non-owner roles have no nav item and get 403; cancelled/missing approval
//             leaves state unchanged.
// E2E-C11U2-6 restart persists directory/scopes/revocations; dark/mobile/no overflow;
//             zero console/page errors; zero page.route interception.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const h = require('./lib/harness.cjs');

const NAME = '42-staff-users';
const TITLE = 'کاربران و دسترسی پنل';
const LEDE = 'ایجاد و مدیریت کاربران پنل، نقش‌ها و دامنهٔ مدیر — بدون ویرایش فایل تنظیمات و بدون راه‌اندازی مجدد. ورود با کلید دسترسی ۶۴ کاراکتری موجود است؛ ورود با نام کاربری/گذرواژه، بازیابی و WebAuthn/Passkey در جریان کاری آیندهٔ احراز هویت معوق است.';
const PAGE_NOTE = 'هر تغییر با تأیید مستقل تلگرام انجام می‌شود. نقش گروه تلگرام و دسترسی اپ مشتری جداگانه‌اند و از این صفحه تغییر نمی‌شوند.';
const OWNER_NOTE = 'حساب مالک قابل تغییر نقش یا غیرفعال‌سازی نیست؛ برای تغییر کلید مالک، کلید جدید صادر کنید.';
const LEGACY_WARNING = 'پس از ویرایش یا غیرفعال‌سازی، کلید فعلی پیکربندی این کاربر بلافاصله نامعتبر می‌شود.';
const MANAGER_SCOPE_ERROR = 'مدیر بدون دامنه به داده‌های مشتریان دسترسی ندارد';
const KEY_WARNING = 'این کلید فقط یک‌بار نمایش داده می‌شود؛ آن را در جای امن نگه دارید. پنل این کلید را ذخیره نمی‌کند.';
const STALE_ERROR = 'اطلاعات کاربر تغییر کرده است؛ فهرست را تازه کنید.';
const HEADERS = ['شناسهٔ تلگرام', 'نام نمایشی', 'نقش پنل', 'دامنهٔ مدیر', 'وضعیت', 'کلید دسترسی', 'منبع', 'عملیات'];
const CREATED_ID = '881001';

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
    await delay(100);
  }
  throw new Error(`timed out waiting for ${label}`);
}

function rowFor(page, id) {
  const cell = page.locator('td[data-l="شناسهٔ تلگرام"]').filter({ hasText: new RegExp(`^\\s*${id}\\s*$`) });
  return page.locator('.staff-screen table.r-table tbody tr').filter({ has: cell });
}

function trackStaff(page) {
  const requests = [];
  const responses = [];
  page.on('request', request => {
    const url = new URL(request.url());
    if (!url.pathname.startsWith('/api/staff')) return;
    requests.push({
      method: request.method(), path: url.pathname,
      approval: request.headers()['x-goldsettle-approval'] || null,
      postData: request.postData()
    });
  });
  page.on('response', response => {
    const url = new URL(response.url());
    if (!url.pathname.startsWith('/api/staff')) return;
    const entry = { method: response.request().method(), path: url.pathname, status: response.status(), body: null };
    responses.push(entry);
    response.json().then(body => { entry.body = body; }).catch(() => { entry.body = null; });
  });
  return { requests, responses };
}

function staffRequests(requests, method, apiPath) {
  return requests.filter(entry => entry.method === method && entry.path === apiPath);
}
function staffResponses(responses, method, apiPath) {
  return responses.filter(entry => entry.method === method && entry.path === apiPath);
}
function assertNoSecretInJson(value, label) {
  const text = JSON.stringify(value);
  assert.equal(/[0-9a-f]{64}/i.test(text), false, `${label} must not contain a 64-hex key/hash`);
  assert.equal(/tokenSha256|"accessKey"\s*:|"hash"\s*:|"password"\s*:|"passkey"\s*:|recoveryCode/i.test(text), false,
    `${label} must not expose key/hash/password/passkey fields`);
}

function cleanPanel(panel, expected = {}) {
  const allowed403 = expected.challenge403 ?? [];
  const allowed409 = expected.conflict409 ?? [];
  let excluded = 0;
  panel.failedResponses = panel.failedResponses.filter(entry => {
    const pathAllowed = allowed403.some(pattern => pattern.endsWith('*')
      ? entry.path.startsWith(pattern.slice(0, -1)) : entry.path === pattern);
    const challenge = entry.status === 403 && (entry.method === 'POST' || entry.method === 'PUT') &&
      entry.path.startsWith('/api/staff') && pathAllowed;
    const conflict = entry.status === 409 && allowed409.includes(entry.path);
    if (challenge || conflict) { excluded += 1; return false; }
    return true;
  });
  h.assertClean(panel);
  assert.equal(panel.interceptCalls.length, 0, 'zero page.route interception registered');
  assert.ok(panel.api.length > 0, 'browser issued real API calls');
  assert.equal(panel.nonLoopback.length, 0, 'loopback only');
  return excluded;
}

async function apiApprove(baseUrl, method, apiPath, body, token, actorId) {
  const first = await h.apiRequest(baseUrl, apiPath, { token, method, body });
  assert.equal(first.status, 403, `${method} ${apiPath} first call is challenged`);
  assert.equal(first.json?.approvalRequired, true, `${method} ${apiPath} requires independent approval`);
  const approval = first.json.approval;
  const control = await fetch(baseUrl + '/__test/telegram/approve', {
    method: 'POST', headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ command: approval.command, userId: actorId })
  });
  assert.equal(control.status, 204, 'synthetic Telegram approval accepted');
  const retry = await h.apiRequest(baseUrl, apiPath, { token, method, body, headers: { 'X-GoldSettle-Approval': approval.id } });
  return { first, approval, retry };
}

(async () => {
  let env;
  let host;
  let browser;
  const panels = [];
  let ownerPanel = null;
  let ownerTrack = null;
  let ownerDialogs = null;
  const record = { scenario: 'E2E-C11U2-1..6', task: 'C11U2', steps: [], screenshots: [] };

  const ownerLogin = async (panel, token) => {
    const page = panel.page;
    await page.goto(env.baseUrl + '/');
    await h.waitForLogin(page);
    await h.login(page, token);
    await page.getByRole('heading', { name: 'صف پیام‌ها', level: 2, exact: true }).waitFor();
  };
  const openStaff = async page => {
    await page.locator('.rail-nav .rail-link').filter({ hasText: TITLE }).click();
    await page.getByRole('heading', { name: TITLE, level: 1, exact: true }).waitFor();
    await page.locator('.staff-screen table.r-table tbody tr').first().waitFor();
  };
  const openCreate = async page => {
    await page.getByRole('button', { name: 'کاربر جدید', exact: true }).click();
    const dialog = page.getByRole('dialog', { name: 'کاربر پنل', exact: true });
    await dialog.waitFor();
    return dialog;
  };
  const readKeyDialog = async (page, dialog) => {
    const box = dialog.locator('.staff-key-box code');
    await box.waitFor();
    const key = (await box.innerText()).trim();
    assert.match(key, /^[0-9a-f]{64}$/, 'one-time key is 64 lowercase hex characters');
    return key;
  };
  const closeKeyDialog = async (page, dialog, key) => {
    await dialog.getByRole('button', { name: 'بستن', exact: true }).click();
    await dialog.waitFor({ state: 'hidden' });
    assert.equal((await page.content()).includes(key), false, 'closed one-time dialog leaves no key in the DOM');
    assert.equal((await page.locator('body').innerText()).includes(key), false, 'closed one-time dialog leaves no key in visible text');
  };
  const assertChallenge403s = responses => {
    const challenged = responses.filter(entry => entry.status === 403);
    assert.ok(challenged.length >= 1, 'at least one real approval challenge was recorded');
    for (const entry of challenged) {
      assert.ok(entry.body && (entry.body.approvalRequired === true || entry.body.approvalPending === true),
        `403 on ${entry.path} is a verified real approval challenge`);
    }
    return challenged.length;
  };

  try {
    env = await h.createEnvironment();
    browser = await h.launch();
    const manifest = env.manifest;
    const ownerToken = manifest.ownerToken;
    const operatorToken = manifest.operatorToken;
    const managerToken = manifest.managerToken;
    const ownerId = manifest.ownerId;
    const expectedLegacyIds = ['101', '102', '103'];
    if (manifest.supportToken) expectedLegacyIds.push(String(manifest.supportId));
    if (manifest.accountantToken) expectedLegacyIds.push(String(manifest.accountantId));
    record.fixture = {
      panelPort: manifest.panelPort, database: manifest.database,
      support: Boolean(manifest.supportToken), accountant: Boolean(manifest.accountantToken),
      stageSourceSha256: manifest.stageSourceSha256
    };

    await step('static-zero-api-interception', async () => {
      const hits = h.scanForApiRouteInterception();
      assert.deepEqual(hits, [], `tests/e2e-real must not register page.route for /api/: ${hits.join('; ')}`);
      record.staticInterceptionHits = hits.length;
    });

    let baseline;
    await step('start-real-host-against-disposable-postgresql', async () => {
      host = await h.startPolicyHost(env);
      assert.equal(host.ready, true);
      assert.equal(host.port, env.port, 'host relay listens on the fixture loopback port');
      assert.ok(fs.existsSync(path.join(manifest.dataPath, 'store.postgres')), 'PostgreSQL activation marker missing');
      const list = await h.apiRequest(host.baseUrl, '/api/staff', { token: ownerToken });
      assert.equal(list.status, 200);
      assert.deepEqual(list.json.items.map(item => item.telegramUserId).sort(), [...expectedLegacyIds].sort());
      for (const item of list.json.items) {
        assert.equal(item.source, 'legacy-config');
        assert.equal(item.active, true);
        assert.equal(item.hasAccessKey, true);
        assert.equal(item.version, 0);
        assert.equal(item.keyIssuedAt, null);
      }
      const manager = list.json.items.find(item => item.telegramUserId === '103');
      assert.equal(manager.roleKey, 'manager');
      assert.deepEqual(manager.managerCustomers, ['12']);
      assertNoSecretInJson(list.json, 'GET /api/staff');
      const state = await h.apiRequest(host.baseUrl, '/api/state', { token: ownerToken });
      assert.equal(state.status, 200);
      baseline = {
        orders: state.json.state.orders.length,
        entries: state.json.state.entries.length,
        staff: list.json.items.length
      };
      record.baseline = { ...baseline, legacyIds: expectedLegacyIds };
    });

    await step('e2e-c11u2-5-non-owner-no-nav-and-direct-403', async () => {
      const nonOwners = [['operator', operatorToken, 'shell'], ['manager', managerToken, 'manager']];
      if (manifest.accountantToken) nonOwners.push(['accountant', manifest.accountantToken, 'shell']);
      if (manifest.supportToken) nonOwners.push(['support', manifest.supportToken, 'support']);
      const observed = [];
      for (const [role, token, shape] of nonOwners) {
        const panel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
        panels.push(panel);
        const page = panel.page;
        await page.goto(env.baseUrl + '/');
        await h.waitForLogin(page);
        await h.login(page, token);
        if (shape === 'manager') {
          await page.getByRole('heading', { name: 'داشبورد تسویه', level: 2, exact: true }).waitFor();
          assert.equal(await page.locator('.rail-shell').count(), 0, 'manager keeps the plain dashboard shell');
        } else if (shape === 'support') {
          await page.locator('.access-card').waitFor();
          assert.equal(await page.locator('.rail-link').count(), 0, 'support has no tabs');
        } else {
          await page.getByRole('heading', { name: 'صف پیام‌ها', level: 2, exact: true }).waitFor();
          assert.ok(await page.locator('.rail-link').count() > 0, `${role} has its panel tabs`);
        }
        assert.equal(await page.locator('.rail-link').filter({ hasText: TITLE }).count(), 0, `${role} has no staff nav item`);
        assert.equal((await page.locator('body').innerText()).includes(TITLE), false, `${role} body mentions no staff screen`);
        for (const [method, apiPath, body] of [
          ['GET', '/api/staff', undefined],
          ['POST', '/api/staff', { telegramUserId: '889901', displayName: 'x', role: 'operator' }],
          ['PUT', '/api/staff/103', { displayName: 'x', expectedVersion: 0 }],
          ['POST', '/api/staff/103/deactivate', { expectedVersion: 0 }],
          ['POST', '/api/staff/103/access-key/issue', { expectedVersion: 0 }]
        ]) {
          const outcome = await h.apiRequest(host.baseUrl, apiPath, { token, method, body });
          assert.equal(outcome.status, 403, `${role} ${method} ${apiPath} must be 403 (saw ${outcome.status})`);
        }
        cleanPanel(panel);
        observed.push(role);
        await panel.context.close();
      }
      record.nonOwners = observed;
      const list = await h.apiRequest(host.baseUrl, '/api/staff', { token: ownerToken });
      assert.equal(list.json.items.length, baseline.staff, 'non-owner attempts created no staff row');
    });

    await step('owner-login-open-staff-screen', async () => {
      ownerPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(ownerPanel);
      const page = ownerPanel.page;
      ownerDialogs = { prompts: [], confirms: [] };
      ownerTrack = trackStaff(page);
      let cancelNextPrompt = false;
      const consoleTexts = [];
      record.consoleTexts = consoleTexts;
      page.on('console', message => consoleTexts.push(message.text()));
      page.on('dialog', async dialog => {
        if (dialog.type() === 'prompt') {
          const command = dialog.defaultValue();
          const message = dialog.message();
          if (cancelNextPrompt) {
            cancelNextPrompt = false;
            ownerDialogs.prompts.push({ command, message, cancelled: true });
            await dialog.dismiss();
            return;
          }
          const response = await fetch(env.baseUrl + '/__test/telegram/approve', {
            method: 'POST', headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ command, userId: ownerId })
          }).catch(error => ({ ok: false, status: 0, error }));
          ownerDialogs.prompts.push({ command, message, approved: response.ok, status: response.status });
          if (!response.ok) { await dialog.dismiss().catch(() => {}); return; }
          await dialog.accept().catch(() => {});
          return;
        }
        ownerDialogs.confirms.push({ type: dialog.type(), message: dialog.message() });
        await dialog.accept().catch(() => {});
      });
      record.setCancelPrompt = value => { cancelNextPrompt = value; };
      record.getCancelPrompt = () => cancelNextPrompt;
      await ownerLogin(ownerPanel, ownerToken);
      await openStaff(page);
      assert.equal((await page.locator('.staff-screen h1').innerText()).trim(), TITLE);
      assert.ok((await page.locator('.staff-screen').innerText()).includes(LEDE), 'lede is shown');
      assert.ok((await page.locator('.staff-screen').innerText()).includes(PAGE_NOTE), 'approval note is shown');
      assert.equal((await page.locator('.staff-screen .panel h2').innerText()).trim(), 'کاربران پنل');
      const headers = (await page.locator('.staff-screen table.r-table thead th').allTextContents()).map(text => text.trim());
      assert.deepEqual(headers, HEADERS);
      assert.equal(await page.locator('.staff-screen table.r-table tbody tr').count(), baseline.staff);
      const ownerRow = rowFor(page, '101');
      assert.ok((await ownerRow.innerText()).includes(OWNER_NOTE), 'Owner row shows the protected-account note');
      assert.deepEqual(await ownerRow.locator('button').allTextContents(), ['صدور کلید جدید']);
      for (const hidden of ['ویرایش', 'غیرفعال کردن', 'ابطال کلید دسترسی']) {
        assert.equal(await ownerRow.getByRole('button', { name: hidden, exact: true }).count(), 0, `Owner row has no ${hidden}`);
      }
      for (const id of ['102', '103']) {
        const row = rowFor(page, id);
        assert.ok((await row.locator('td[data-l="منبع"]').innerText()).includes('از پیکربندی'));
        assert.equal((await row.locator('td[data-l="کلید دسترسی"]').innerText()).trim(), 'فعال · از پیکربندی');
        assert.ok((await row.innerText()).includes(LEGACY_WARNING), `legacy row ${id} carries the warning`);
      }
      record.opened = { rows: baseline.staff, headers };
    });

    let key1, key2, key3, key4;
    await step('e2e-c11u2-1-create-manager-issue-key-scoped-login', async () => {
      const page = ownerPanel.page;
      const dialog = await openCreate(page);
      const role = dialog.getByLabel('نقش پنل', { exact: true });
      assert.deepEqual(await role.locator('option').allTextContents(), ['مدیر', 'اپراتور', 'حسابدار', 'پشتیبان']);
      assert.deepEqual(await role.locator('option').evaluateAll(options => options.map(option => option.value)),
        ['manager', 'operator', 'accountant', 'support']);
      assert.equal(await role.inputValue(), 'manager');
      await dialog.getByLabel('شناسهٔ عددی تلگرام', { exact: true }).fill(CREATED_ID);
      await dialog.getByLabel('نام نمایشی', { exact: true }).fill('مدیر آزمایشی');
      const scope = dialog.getByLabel('دامنهٔ مدیر', { exact: true });
      // V07: wait for the asynchronous customer picker (/api/customers on mount) before reading options.
      await waitFor(async () => {
        const values = await scope.locator('option').evaluateAll(options => options.map(option => option.value));
        return values.includes('12') && values.includes('21');
      }, 'customer picker options loaded');
      const scopeValues = await scope.locator('option').evaluateAll(options => options.map(option => option.value));
      assert.ok(scopeValues.includes('12') && scopeValues.includes('21'), `customer picker lists existing customers (${scopeValues})`);
      await scope.selectOption(['12']);
      await dialog.getByRole('button', { name: 'ایجاد کاربر', exact: true }).click();
      await page.getByText('کاربر پنل ثبت شد. برای ورود، کلید دسترسی صادر کنید.', { exact: true }).waitFor();
      await dialog.waitFor({ state: 'hidden' });
      await rowFor(page, CREATED_ID).waitFor();
      assert.equal((await rowFor(page, CREATED_ID).locator('td[data-l="کلید دسترسی"]').innerText()).trim(), 'بدون کلید');
      assert.ok((await rowFor(page, CREATED_ID).locator('td[data-l="وضعیت"]').innerText()).includes('فعال'));
      assert.equal((await rowFor(page, CREATED_ID).locator('td[data-l="دامنهٔ مدیر"]').innerText()).trim(), '12');
      assert.equal((await rowFor(page, CREATED_ID).locator('td[data-l="منبع"]').innerText()).trim(), 'دایرکتوری');

      const createResponses = staffResponses(ownerTrack.responses, 'POST', '/api/staff');
      await waitFor(() => createResponses.length >= 2 && createResponses[0].body && createResponses[1].status === 200, 'create responses');
      assert.equal(createResponses[0].status, 403);
      assert.equal(createResponses[0].body.approvalRequired, true);
      assert.equal(createResponses[0].body.approval.action, 'ایجاد کاربر پنل');
      assert.equal(createResponses[1].status, 200);
      const createRequests = staffRequests(ownerTrack.requests, 'POST', '/api/staff');
      assert.equal(createRequests[0].approval, null);
      assert.equal(createRequests[1].approval, createResponses[0].body.approval.id);
      assert.equal(createRequests[0].postData, createRequests[1].postData, 'approval retry replays the identical body');
      assert.deepEqual(JSON.parse(createRequests[0].postData), {
        telegramUserId: CREATED_ID, displayName: 'مدیر آزمایشی', role: 'manager',
        managerCustomers: ['12'], managerGlobalEmergency: false
      });
      const createPrompt = ownerDialogs.prompts.at(-1);
      assert.ok(createPrompt.message.includes('ایجاد کاربر پنل'), `prompt names the operation (${createPrompt.message})`);
      assert.match(createPrompt.command, /^\/approve [0-9A-F]{32}$/);
      assert.equal(createPrompt.approved, true);

      const listed = await h.apiRequest(host.baseUrl, '/api/staff', { token: ownerToken });
      const created = listed.json.items.find(item => item.telegramUserId === CREATED_ID);
      assert.ok(created, 'created Manager is persisted and listed from PostgreSQL');
      assert.equal(created.displayName, 'مدیر آزمایشی');
      assert.equal(created.roleKey, 'manager');
      assert.deepEqual(created.managerCustomers, ['12']);
      assert.equal(created.active, true);
      assert.equal(created.source, 'directory');
      assert.equal(created.hasAccessKey, false);
      assert.equal(created.version, 1);
      assertNoSecretInJson(listed.json, 'GET /api/staff after create');

      // Issue the first access key from the row: one-time dialog.
      await rowFor(page, CREATED_ID).getByRole('button', { name: 'صدور کلید دسترسی', exact: true }).click();
      const keyDialog = page.getByRole('dialog', { name: 'کلید دسترسی جدید', exact: true });
      await keyDialog.waitFor();
      key1 = await readKeyDialog(page, keyDialog);
      await keyDialog.getByText(KEY_WARNING, { exact: true }).waitFor();
      assert.ok((await keyDialog.innerText()).includes('مدیر آزمایشی'));
      assert.equal((await page.locator('body').innerText()).split(key1).length - 1, 1, 'raw key appears exactly once (inside the dialog)');
      await closeKeyDialog(page, keyDialog, key1);
      await waitFor(async () => (await rowFor(page, CREATED_ID).locator('td[data-l="کلید دسترسی"]').innerText()).startsWith('فعال · صدور'),
        'row shows the active key');
      const issuePrompt = ownerDialogs.prompts.at(-1);
      assert.ok(issuePrompt.message.includes('صدور کلید دسترسی'));
      assert.equal(issuePrompt.approved, true);

      // Manager logs in with the issued 64-char key and gets scoped access only.
      const managerPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(managerPanel);
      await managerPanel.page.goto(env.baseUrl + '/');
      await h.waitForLogin(managerPanel.page);
      await h.login(managerPanel.page, key1);
      await managerPanel.page.getByRole('heading', { name: 'داشبورد تسویه', level: 2, exact: true }).waitFor();
      assert.equal(await managerPanel.page.locator('.rail-shell').count(), 0, 'Manager keeps the plain dashboard shell');
      assert.equal((await managerPanel.page.locator('body').innerText()).includes(TITLE), false, 'Manager sees no staff screen');
      cleanPanel(managerPanel);
      await managerPanel.context.close();

      const managerState = await h.apiRequest(host.baseUrl, '/api/state', { token: key1 });
      assert.equal(managerState.status, 200);
      assert.equal(managerState.json.role, 'manager');
      assert.equal(managerState.json.state, undefined, 'Manager state is the reduced scoped view');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/dashboard?customer=12', { token: key1 })).status, 200);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/dashboard?customer=21', { token: key1 })).status, 403);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/manager-reports', { token: key1 })).status, 200);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/staff', { token: key1 })).status, 403);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/customers?page=1&pageSize=100', { token: key1 })).status, 403);
      record.c11u2_1 = { createdId: CREATED_ID, keyIssued: key1.length, approvalAction: createResponses[0].body.approval.action };
    });

    await step('e2e-c11u2-2-key-dialog-rotation-revoke-no-secret', async () => {
      const page = ownerPanel.page;
      const confirmBefore = ownerDialogs.confirms.length;
      await rowFor(page, CREATED_ID).getByRole('button', { name: 'صدور کلید جدید', exact: true }).click();
      await waitFor(() => ownerDialogs.confirms.length === confirmBefore + 1, 'rotation confirm');
      assert.equal(ownerDialogs.confirms.at(-1).message, 'کلید قبلی بلافاصله نامعتبر می‌شود.');
      const keyDialog = page.getByRole('dialog', { name: 'کلید دسترسی جدید', exact: true });
      await keyDialog.waitFor();
      key2 = await readKeyDialog(page, keyDialog);
      assert.notEqual(key2, key1, 'rotation issues a fresh key');
      await closeKeyDialog(page, keyDialog, key2);
      await waitFor(async () => (await h.apiRequest(host.baseUrl, '/api/state', { token: key2 })).status === 200, 'rotated key works');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: key1 })).status, 401, 'old key is invalid immediately');
      assert.ok(ownerDialogs.prompts.at(-1).message.includes('صدور کلید دسترسی'));

      // Revoke invalidates the current key.
      const revokeConfirmBefore = ownerDialogs.confirms.length;
      await rowFor(page, CREATED_ID).getByRole('button', { name: 'ابطال کلید دسترسی', exact: true }).click();
      await waitFor(() => ownerDialogs.confirms.length === revokeConfirmBefore + 1, 'revoke confirm');
      assert.equal(ownerDialogs.confirms.at(-1).message, 'کلید فعلی بلافاصله نامعتبر می‌شود؛ کاربر باید کلید جدید دریافت کند.');
      await page.getByText('کلید دسترسی باطل شد.', { exact: true }).waitFor();
      await waitFor(async () => (await rowFor(page, CREATED_ID).locator('td[data-l="کلید دسترسی"]').innerText()).startsWith('باطل ·'),
        'row shows revoked key');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: key2 })).status, 401, 'revoked key is invalid immediately');

      // List, DOM and audit never carry the raw key or hash.
      const listed = await h.apiRequest(host.baseUrl, '/api/staff', { token: ownerToken });
      assertNoSecretInJson(listed.json, 'GET /api/staff after rotation/revoke');
      const listedText = JSON.stringify(listed.json);
      assert.equal(listedText.includes(key1) || listedText.includes(key2), false, 'list never exposes raw keys');
      const html = await page.content();
      assert.equal(html.includes(key1) || html.includes(key2), false, 'DOM never exposes a closed key');
      const state = await h.apiRequest(host.baseUrl, '/api/state', { token: ownerToken });
      const staffActivity = (state.json.state.activity ?? []).filter(item => String(item.kind).startsWith('staff_'));
      const activityText = JSON.stringify(staffActivity);
      assert.match(activityText, /staff_key_issued/);
      assert.match(activityText, /staff_key_revoked/);
      assert.equal(activityText.includes(key1) || activityText.includes(key2), false, 'staff audit rows never store a raw key');
      assert.equal(/[0-9a-f]{64}/i.test(activityText), false, 'staff audit rows never store a 64-hex key or hash');
      assert.equal(record.consoleTexts.some(text => text.includes(key1) || text.includes(key2)), false, 'console never logs a raw key');
      assert.equal(
        staffRequests(ownerTrack.requests, 'POST', `/api/staff/${CREATED_ID}/access-key/issue`).every(entry => !(entry.postData ?? '').includes(key2)),
        true, 'raw key is never sent in a request body');
      assert.equal(
        staffResponses(ownerTrack.responses, 'POST', `/api/staff/${CREATED_ID}/access-key/issue`).every(entry =>
          !JSON.stringify(entry.body ?? {}).includes(key2) || entry.body?.accessKey === key2),
        true, 'issue response carries the raw key only in accessKey');
      record.c11u2_2 = { rotated: true, revoked: true, old401: true, auditNoSecret: true };
    });

    await step('e2e-c11u2-3-edit-deactivate-reactivate-stale-inline-errors', async () => {
      const page = ownerPanel.page;
      // Issue a new key after revoke (no rotation confirm; the key is already revoked).
      const confirmBeforeIssue = ownerDialogs.confirms.length;
      await rowFor(page, CREATED_ID).getByRole('button', { name: 'صدور کلید دسترسی', exact: true }).click();
      const keyDialog = page.getByRole('dialog', { name: 'کلید دسترسی جدید', exact: true });
      await keyDialog.waitFor();
      key3 = await readKeyDialog(page, keyDialog);
      await closeKeyDialog(page, keyDialog, key3);
      assert.equal(ownerDialogs.confirms.length, confirmBeforeIssue, 'issuing from a revoked/keyless row needs no rotation confirm');
      await waitFor(async () => (await h.apiRequest(host.baseUrl, '/api/state', { token: key3 })).status === 200, 'new key works');

      // Edit scope 12 -> 21 and display name through the real PUT approval flow.
      await rowFor(page, CREATED_ID).getByRole('button', { name: 'ویرایش', exact: true }).click();
      const editDialog = page.getByRole('dialog', { name: 'ویرایش کاربر پنل', exact: true });
      await editDialog.waitFor();
      assert.equal(await editDialog.locator('input[name="telegramUserId"]').count(), 0, 'Telegram id is not editable');
      await editDialog.getByLabel('نام نمایشی', { exact: true }).fill('مدیر آزمایشی ۲');
      await editDialog.getByLabel('دامنهٔ مدیر', { exact: true }).selectOption(['21']);
      await editDialog.getByRole('button', { name: 'ذخیره تغییرات', exact: true }).click();
      await page.getByText('تغییرات ذخیره شد.', { exact: true }).waitFor();
      await editDialog.waitFor({ state: 'hidden' });
      await waitFor(async () => (await rowFor(page, CREATED_ID).locator('td[data-l="دامنهٔ مدیر"]').innerText()).trim() === '21', 'scope updated in row');
      assert.ok((await rowFor(page, CREATED_ID).innerText()).includes('مدیر آزمایشی ۲'));
      const putResponses = staffResponses(ownerTrack.responses, 'PUT', `/api/staff/${CREATED_ID}`);
      await waitFor(() => putResponses.length >= 2 && putResponses[0].body && putResponses[1].status === 200, 'edit responses');
      assert.equal(putResponses[0].status, 403);
      assert.equal(putResponses[0].body.approval.action, 'ویرایش کاربر پنل');
      assert.equal(putResponses[1].status, 200);
      const putRequests = staffRequests(ownerTrack.requests, 'PUT', `/api/staff/${CREATED_ID}`);
      assert.equal(putRequests[0].approval, null);
      assert.equal(putRequests[1].approval, putResponses[0].body.approval.id);
      assert.deepEqual(JSON.parse(putRequests[0].postData), {
        displayName: 'مدیر آزمایشی ۲', role: 'manager', managerCustomers: ['21'],
        managerGlobalEmergency: false, expectedVersion: 5
      });
      assert.ok(ownerDialogs.prompts.at(-1).message.includes('ویرایش کاربر پنل'));
      assert.equal((await h.apiRequest(host.baseUrl, '/api/dashboard?customer=21', { token: key3 })).status, 200);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/dashboard?customer=12', { token: key3 })).status, 403);

      // Immediate effect after a real page reload (re-login; token is memory-only).
      await page.reload();
      await h.waitForLogin(page);
      await h.login(page, ownerToken);
      await page.getByRole('heading', { name: 'صف پیام‌ها', level: 2, exact: true }).waitFor();
      await openStaff(page);
      assert.ok((await rowFor(page, CREATED_ID).innerText()).includes('مدیر آزمایشی ۲'));
      assert.equal((await rowFor(page, CREATED_ID).locator('td[data-l="دامنهٔ مدیر"]').innerText()).trim(), '21');

      // Deactivate: key 401 immediately and row غیرفعال.
      const deactivateConfirmBefore = ownerDialogs.confirms.length;
      await rowFor(page, CREATED_ID).getByRole('button', { name: 'غیرفعال کردن', exact: true }).click();
      await waitFor(() => ownerDialogs.confirms.length === deactivateConfirmBefore + 1, 'deactivate confirm');
      assert.equal(ownerDialogs.confirms.at(-1).message, 'با غیرفعال‌سازی، کلید دسترسی فعلی باطل و دسترسی فوراً قطع می‌شود.');
      await page.getByText('کاربر غیرفعال شد؛ کلید دسترسی او باطل شد.', { exact: true }).waitFor();
      await waitFor(async () => (await rowFor(page, CREATED_ID).locator('td[data-l="وضعیت"]').innerText()).trim() === 'غیرفعال', 'row inactive');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: key3 })).status, 401, 'deactivated key is 401');
      assert.ok(ownerDialogs.prompts.at(-1).message.includes('غیرفعال‌سازی کاربر پنل'));
      assert.equal(await rowFor(page, CREATED_ID).getByRole('button', { name: 'صدور کلید دسترسی', exact: true }).count(), 0);
      assert.equal(await rowFor(page, CREATED_ID).getByRole('button', { name: 'ابطال کلید دسترسی', exact: true }).count(), 0);

      // Reactivate: no key until a new one is issued.
      await rowFor(page, CREATED_ID).getByRole('button', { name: 'فعال کردن', exact: true }).click();
      await page.getByText('کاربر فعال شد. برای ورود، کلید دسترسی جدید صادر کنید.', { exact: true }).waitFor();
      await waitFor(async () => (await rowFor(page, CREATED_ID).locator('td[data-l="وضعیت"]').innerText()).trim() === 'فعال', 'row active');
      assert.ok(ownerDialogs.prompts.at(-1).message.includes('فعال‌سازی کاربر پنل'));
      assert.equal(await rowFor(page, CREATED_ID).getByRole('button', { name: 'صدور کلید دسترسی', exact: true }).count(), 1);

      // Reactivated + new key works.
      await rowFor(page, CREATED_ID).getByRole('button', { name: 'صدور کلید دسترسی', exact: true }).click();
      await keyDialog.waitFor();
      key4 = await readKeyDialog(page, keyDialog);
      await closeKeyDialog(page, keyDialog, key4);
      await waitFor(async () => (await h.apiRequest(host.baseUrl, '/api/state', { token: key4 })).status === 200, 'reactivated key works');

      // Stale version: out-of-band edit bumps the version, the open UI then receives 409 inline.
      const currentList = await h.apiRequest(host.baseUrl, '/api/staff', { token: ownerToken });
      const current = currentList.json.items.find(item => item.telegramUserId === CREATED_ID);
      const bump = await apiApprove(host.baseUrl, 'PUT', `/api/staff/${CREATED_ID}`, {
        displayName: 'مدیر آزمایشی ۲', role: 'manager', managerCustomers: ['21'],
        managerGlobalEmergency: false, expectedVersion: current.version
      }, ownerToken, ownerId);
      assert.equal(bump.retry.status, 200, 'out-of-band edit bump succeeds');
      assert.equal(bump.retry.json.version, current.version + 1);
      await rowFor(page, CREATED_ID).getByRole('button', { name: 'ویرایش', exact: true }).click();
      await editDialog.waitFor();
      await editDialog.getByLabel('نام نمایشی', { exact: true }).fill('نام قدیمی');
      await editDialog.getByRole('button', { name: 'ذخیره تغییرات', exact: true }).click();
      await editDialog.getByText(STALE_ERROR, { exact: true }).waitFor();
      assert.equal(await editDialog.isVisible(), true, 'stale edit keeps the dialog open');
      await editDialog.getByRole('button', { name: 'انصراف', exact: true }).click();
      await editDialog.waitFor({ state: 'hidden' });

      // Reload to refresh versions before inline validation checks.
      await page.reload();
      await h.waitForLogin(page);
      await h.login(page, ownerToken);
      await page.getByRole('heading', { name: 'صف پیام‌ها', level: 2, exact: true }).waitFor();
      await openStaff(page);

      // Duplicate Telegram id inline error.
      let dialog = await openCreate(page);
      await dialog.getByLabel('شناسهٔ عددی تلگرام', { exact: true }).fill('102');
      await dialog.getByLabel('نام نمایشی', { exact: true }).fill('شناسهٔ تکراری');
      await dialog.getByLabel('دامنهٔ مدیر', { exact: true }).selectOption(['12']);
      await dialog.getByRole('button', { name: 'ایجاد کاربر', exact: true }).click();
      await dialog.getByText('این شناسهٔ تلگرام قبلاً به‌عنوان کاربر پنل ثبت شده است.', { exact: true }).waitFor();
      await dialog.getByRole('button', { name: 'انصراف', exact: true }).click();
      await dialog.waitFor({ state: 'hidden' });

      // Manager without scope inline error (no API call).
      const postsBeforeNoScope = staffRequests(ownerTrack.requests, 'POST', '/api/staff').length;
      dialog = await openCreate(page);
      await dialog.getByLabel('شناسهٔ عددی تلگرام', { exact: true }).fill('881002');
      await dialog.getByLabel('نام نمایشی', { exact: true }).fill('بدون دامنه');
      await dialog.getByRole('button', { name: 'ایجاد کاربر', exact: true }).click();
      await dialog.getByText(MANAGER_SCOPE_ERROR, { exact: true }).waitFor();
      assert.equal(staffRequests(ownerTrack.requests, 'POST', '/api/staff').length, postsBeforeNoScope,
        'Manager without scope is rejected before the API call');

      // Invalid role inline error (tampered select never reaches the API).
      await dialog.getByLabel('شناسهٔ عددی تلگرام', { exact: true }).fill('881003');
      await dialog.getByLabel('نام نمایشی', { exact: true }).fill('نقش نامعتبر');
      await dialog.getByLabel('نقش پنل', { exact: true }).evaluate(select => {
        const option = document.createElement('option');
        option.value = 'owner'; option.textContent = 'مالک';
        select.appendChild(option);
      });
      await dialog.getByLabel('نقش پنل', { exact: true }).selectOption('owner');
      await dialog.getByRole('button', { name: 'ایجاد کاربر', exact: true }).click();
      await dialog.getByText('نقش پنل معتبر نیست.', { exact: true }).waitFor();
      assert.equal(staffRequests(ownerTrack.requests, 'POST', '/api/staff').length, postsBeforeNoScope,
        'invalid role is rejected before the API call');
      await dialog.getByRole('button', { name: 'انصراف', exact: true }).click();
      await dialog.waitFor({ state: 'hidden' });
      const finalList = await h.apiRequest(host.baseUrl, '/api/staff', { token: ownerToken });
      assert.equal(finalList.json.items.some(item => item.telegramUserId === '881002' || item.telegramUserId === '881003'), false,
        'rejected rows were never created');
      record.c11u2_3 = { edited: true, deactivated: true, reactivated: true, keyRenewed: true, stale409: true, inlineErrors: true };
    });

    await step('e2e-c11u2-4-legacy-config-supersede-owner-protected', async () => {
      const page = ownerPanel.page;
      // Deactivate the legacy-config operator 102 → config token 401 immediately.
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: operatorToken })).status, 200, 'operator config token valid before');
      const confirmBefore = ownerDialogs.confirms.length;
      await rowFor(page, '102').getByRole('button', { name: 'غیرفعال کردن', exact: true }).click();
      await waitFor(() => ownerDialogs.confirms.length === confirmBefore + 1, 'legacy deactivate confirm');
      await page.getByText('کاربر غیرفعال شد؛ کلید دسترسی او باطل شد.', { exact: true }).waitFor();
      await waitFor(async () => (await rowFor(page, '102').locator('td[data-l="وضعیت"]').innerText()).trim() === 'غیرفعال', 'legacy row inactive');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: operatorToken })).status, 401, 'superseded legacy config token is 401');
      assert.equal((await rowFor(page, '102').locator('td[data-l="منبع"]').innerText()).trim(), 'دایرکتوری');

      // Edit the legacy-config accountant 105 (if enabled) → config token 401 immediately.
      let editedLegacy = null;
      if (manifest.accountantToken) {
        assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: manifest.accountantToken })).status, 200);
        const editConfirmBefore = ownerDialogs.confirms.length;
        await rowFor(page, String(manifest.accountantId)).getByRole('button', { name: 'ویرایش', exact: true }).click();
        const editDialog = page.getByRole('dialog', { name: 'ویرایش کاربر پنل', exact: true });
        await editDialog.waitFor();
        assert.ok((await editDialog.innerText()).includes(LEGACY_WARNING), 'legacy edit dialog warns about the config key');
        await editDialog.getByLabel('نام نمایشی', { exact: true }).fill('حسابدار تبدیل‌شده');
        await editDialog.getByRole('button', { name: 'ذخیره تغییرات', exact: true }).click();
        await page.getByText('تغییرات ذخیره شد.', { exact: true }).waitFor();
        await editDialog.waitFor({ state: 'hidden' });
        assert.equal(ownerDialogs.confirms.length, editConfirmBefore, 'edit needs no confirm');
        assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: manifest.accountantToken })).status, 401,
          'edited legacy accountant config token is 401 immediately');
        await waitFor(async () => (await rowFor(page, String(manifest.accountantId)).locator('td[data-l="منبع"]').innerText()).trim() === 'دایرکتوری', 'edited legacy row is directory');
        assert.equal((await rowFor(page, String(manifest.accountantId)).locator('td[data-l="کلید دسترسی"]').innerText()).trim(), 'بدون کلید');
        editedLegacy = String(manifest.accountantId);
      }

      // Untouched legacy config staff keep working.
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: managerToken })).status, 200, 'untouched legacy Manager token still valid');
      if (manifest.supportToken) {
        assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: manifest.supportToken })).status, 200, 'untouched legacy Support token still valid');
      }

      // Owner row protection (rotation only).
      const ownerRow = rowFor(page, '101');
      assert.ok((await ownerRow.innerText()).includes(OWNER_NOTE));
      assert.deepEqual(await ownerRow.locator('button').allTextContents(), ['صدور کلید جدید']);
      const ownerApi = await apiApprove(host.baseUrl, 'POST', '/api/staff/101/deactivate', { expectedVersion: 0 }, ownerToken, ownerId);
      assert.equal(ownerApi.retry.status, 400, 'Owner deactivate is rejected by the real API even after approval');
      assert.ok(ownerApi.retry.json.error.includes('مالک'));
      record.c11u2_4 = { legacyOperatorSuperseded: true, editedLegacy, untouchedManager: true, ownerProtected: true };
    });

    await step('e2e-c11u2-5-cancelled-and-missing-approval-no-change', async () => {
      const page = ownerPanel.page;
      const before = await h.apiRequest(host.baseUrl, '/api/staff', { token: ownerToken });
      // Cancelled prompt through the real UI: dialog dismiss → challenge cancelled → no state change.
      record.setCancelPrompt(true);
      const dialog = await openCreate(page);
      await dialog.getByLabel('شناسهٔ عددی تلگرام', { exact: true }).fill('889999');
      await dialog.getByLabel('نام نمایشی', { exact: true }).fill('لغو آزمایشی');
      await dialog.getByLabel('دامنهٔ مدیر', { exact: true }).selectOption(['12']);
      await dialog.getByRole('button', { name: 'ایجاد کاربر', exact: true }).click();
      await dialog.getByText('عملیات لغو شد.', { exact: true }).waitFor();
      assert.equal(record.getCancelPrompt(), false, 'the next prompt cancellation flag was consumed');
      assert.equal(ownerDialogs.prompts.at(-1).cancelled, true, 'prompt was dismissed');
      await dialog.getByRole('button', { name: 'انصراف', exact: true }).click();
      await dialog.waitFor({ state: 'hidden' });

      // Missing approval on the real API leaves state unchanged.
      const missing = await h.apiRequest(host.baseUrl, '/api/staff', {
        token: ownerToken, method: 'POST',
        body: { telegramUserId: '889998', displayName: 'بدون تأیید', role: 'operator' }
      });
      assert.equal(missing.status, 403);
      assert.equal(missing.json.approvalRequired, true);
      const cancel = await h.apiRequest(host.baseUrl, `/api/approvals/${missing.json.approval.id}/cancel`, { token: ownerToken, method: 'POST' });
      assert.equal(cancel.status, 204);
      const retry = await h.apiRequest(host.baseUrl, '/api/staff', {
        token: ownerToken, method: 'POST',
        body: { telegramUserId: '889998', displayName: 'بدون تأیید', role: 'operator' },
        headers: { 'X-GoldSettle-Approval': missing.json.approval.id }
      });
      assert.equal(retry.status, 403, 'cancelled approval cannot authorize the mutation');
      const after = await h.apiRequest(host.baseUrl, '/api/staff', { token: ownerToken });
      assert.equal(after.json.items.length, before.json.items.length, 'no row was created');
      assert.equal(after.json.items.some(item => item.telegramUserId === '889999' || item.telegramUserId === '889998'), false);
      record.c11u2_5 = { promptCancelled: true, missingApproval403: true, unchanged: true };
    });

    let snapshotBeforeRestart;
    await step('e2e-c11u2-6-restart-persistence', async () => {
      const page = ownerPanel.page;
      // Assert clean owner panel before closing (approval challenge 403s and inline 409s are verified separately).
      const expectedChallengePaths = ['/api/staff*'];
      for (const response of ownerTrack.responses.filter(entry => entry.status === 403)) {
        assert.ok(response.body && (response.body.approvalRequired === true || response.body.approvalPending === true),
          `403 on ${response.method} ${response.path} is a real approval challenge`);
      }
      const excluded = cleanPanel(ownerPanel, {
        challenge403: expectedChallengePaths,
        conflict409: ['/api/staff', `/api/staff/${CREATED_ID}`]
      });
      record.ownerClean = { excluded, challenges: assertChallenge403s(ownerTrack.responses) };
      await ownerPanel.context.close();
      const ownerPanelIndex = panels.indexOf(ownerPanel);
      if (ownerPanelIndex >= 0) panels.splice(ownerPanelIndex, 1);
      ownerPanel = null;

      const before = await h.apiRequest(host.baseUrl, '/api/staff', { token: ownerToken });
      snapshotBeforeRestart = before.json.items;
      await host.stop();
      host = await h.startPolicyHost(env);
      assert.equal(host.ready, true, 'real host restarted');

      const after = await h.apiRequest(host.baseUrl, '/api/staff', { token: ownerToken });
      assert.equal(after.status, 200);
      const created = after.json.items.find(item => item.telegramUserId === CREATED_ID);
      const beforeCreated = snapshotBeforeRestart.find(item => item.telegramUserId === CREATED_ID);
      assert.ok(created, 'directory entry persisted across restart');
      assert.equal(created.displayName, 'مدیر آزمایشی ۲');
      assert.equal(created.roleKey, 'manager');
      assert.deepEqual(created.managerCustomers, ['21']);
      assert.equal(created.active, true);
      assert.equal(created.hasAccessKey, true);
      assert.equal(created.version, beforeCreated.version);
      const operatorRow = after.json.items.find(item => item.telegramUserId === '102');
      assert.equal(operatorRow.active, false, 'deactivation persisted (64 missing)');
      assert.equal(operatorRow.hasAccessKey, false);
      assert.equal(operatorRow.source, 'directory');
      if (manifest.accountantToken) {
        const edited = after.json.items.find(item => item.telegramUserId === String(manifest.accountantId));
        assert.equal(edited.source, 'directory');
        assert.equal(edited.displayName, 'حسابدار تبدیل‌شده');
        assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: manifest.accountantToken })).status, 401,
          'superseded legacy accountant token stays 401 after restart');
      }
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: operatorToken })).status, 401,
        'superseded legacy operator token stays 401 after restart');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: key4 })).status, 200, 'issued key still valid after restart');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/dashboard?customer=21', { token: key4 })).status, 200, 'persisted scope works after restart');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/dashboard?customer=12', { token: key4 })).status, 403);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: managerToken })).status, 200, 'untouched legacy Manager token valid after restart');
      record.c11u2_6_restart = { createdVersion: created.version, scope: created.managerCustomers, deactivated401: true, keyWorks: true };
    });

    await step('e2e-c11u2-6-dark-mobile-clean-reload', async () => {
      // Fresh owner page after restart: persisted rows visible.
      const desktop = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(desktop);
      await ownerLogin(desktop, ownerToken);
      await openStaff(desktop.page);
      assert.ok((await rowFor(desktop.page, CREATED_ID).innerText()).includes('مدیر آزمایشی ۲'));
      assert.equal((await rowFor(desktop.page, CREATED_ID).locator('td[data-l="دامنهٔ مدیر"]').innerText()).trim(), '21');
      assert.equal((await rowFor(desktop.page, '102').locator('td[data-l="وضعیت"]').innerText()).trim(), 'غیرفعال');
      cleanPanel(desktop);
      await desktop.context.close();

      // Dark theme: screen renders cleanly with dark color scheme.
      const dark = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'dark' });
      panels.push(dark);
      await ownerLogin(dark, ownerToken);
      await openStaff(dark.page);
      assert.equal(await dark.page.evaluate(() => matchMedia('(prefers-color-scheme: dark)').matches), true, 'dark scheme active');
      const darkBg = await dark.page.evaluate(() => getComputedStyle(document.body).backgroundColor);
      assert.notEqual(darkBg, 'rgb(244, 241, 234)', 'dark surface is not the light paper color');
      assert.equal(await dark.page.locator('.staff-screen table.r-table tbody tr').count() > 0, true);
      const darkOverflow = await dark.page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth);
      assert.equal(darkOverflow, true, 'no horizontal overflow in dark desktop');
      cleanPanel(dark);
      await dark.context.close();

      // Mobile 390px: drawer opens, staff screen becomes cards, no overflow, no console errors.
      const mobile = await h.openPanel(browser, env.baseUrl, { width: 390, height: 844, colorScheme: 'light' });
      panels.push(mobile);
      const mobilePage = mobile.page;
      await mobilePage.goto(env.baseUrl + '/');
      await h.waitForLogin(mobilePage);
      await h.login(mobilePage, ownerToken);
      await mobilePage.getByRole('heading', { name: 'صف پیام‌ها', level: 2, exact: true }).waitFor();
      await mobilePage.locator('.nav-burger').click();
      await mobilePage.locator('.rail').waitFor({ state: 'visible' });
      await mobilePage.locator('.rail-nav .rail-link').filter({ hasText: TITLE }).click();
      await mobilePage.getByRole('heading', { name: TITLE, level: 1, exact: true }).waitFor();
      await mobilePage.locator('td[data-l="شناسهٔ تلگرام"]').first().waitFor();
      await waitFor(async () => (await mobilePage.locator('.rail-open').count()) === 0, 'mobile drawer closes after nav');
      const mobileOverflow = await mobilePage.evaluate(() => ({
        ok: document.documentElement.scrollWidth <= window.innerWidth,
        sw: document.documentElement.scrollWidth, iw: window.innerWidth
      }));
      assert.equal(mobileOverflow.ok, true, `no horizontal overflow on mobile (${mobileOverflow.sw} > ${mobileOverflow.iw})`);
      assert.equal(await mobilePage.locator('.staff-screen thead').isVisible(), false, 'table headers collapse into cards on mobile');
      assert.equal(await mobilePage.locator('td[data-l="کلید دسترسی"]').first().isVisible(), true, 'mobile cards expose labelled cells');
      assert.equal(await mobilePage.getByRole('button', { name: 'کاربر جدید', exact: true }).isVisible(), true, 'primary action visible on mobile');
      cleanPanel(mobile);
      await mobile.context.close();
      record.c11u2_6_ui = { dark: true, mobile: true, overflow: false, consoleErrors: 0 };
    });

    record.dialogs = ownerDialogs;
    for (const entry of results) record.steps.push(entry);
    const reportFile = h.writeReport(NAME, record);
    console.log(`REPORT ${reportFile}`);
    console.log(`${results.length}/${results.length} steps passed`);
  } catch (error) {
    console.error(error.stack || error.message);
    try { if (ownerDialogs) console.error('dialogs: ' + JSON.stringify(ownerDialogs)); } catch { /* ignore */ }
    try { if (ownerPanel) console.error('owner API tail: ' + JSON.stringify(ownerPanel.api.slice(-15))); } catch { /* ignore */ }
    process.exitCode = 1;
  } finally {
    try { if (browser) await browser.close(); } catch { /* ignore */ }
    try { if (host) await host.stop(); } catch (error) { console.error(`host stop failed: ${error.message}`); }
    try { if (env) await env.cleanup(); } catch (error) { console.error(`cleanup failed: ${error.message}`); }
  }
})();
