'use strict';
// E08 — XE2Y-07 staff directory & access-key lifecycle journey (L3-real).
// Real Chromium → real compiled panel → real API host → disposable PostgreSQL.
// Zero /api/** interception; no non-loopback requests; the real existing Telegram
// approval provider is used with only the outbound Telegram transport replaced by the
// synthetic in-process handler in tests/GoldSettle.Tests/RealE2EPolicyHost.cs.
//
// Existing 64-character access-key authentication and the existing Telegram-based
// independent approval are preserved; no username/password, recovery, session or
// WebAuthn/Passkey scope (deferred authentication redesign).
//
// E2E-E08-1 Owner (existing config key) logs in → S-16 create Manager with scope via
//             existing Telegram approval → issue key (shown once) → Manager logs in with
//             Bearer 64-char key and reaches only permitted scoped features.
// E2E-E08-2 key rotation (old 401 / new 200), revoke (401), deactivate (401 immediately),
//             reactivate + new key works, edit scope/name persisted; Owner rotation works
//             (old key 401 immediately) and Owner revoke/role-change/deactivate/reactivate
//             are rejected before and after rotation.
// E2E-E08-3 legacy config Operator deactivated and Accountant edited from S-16 → their
//             config tokens 401 immediately; untouched legacy config staff still 200.
// E2E-E08-4 real host restart restores directory/scopes/revocations/keys from PostgreSQL;
//             audit rows carry no raw key or hash; no raw key remains in the DOM after the
//             one-time dialog closes; financial rows untouched; no deferred-auth routes.
// E2E-E08-5 non-owner 403/no nav; loading/error/validation/approval/key-dialog S-16 states
//             (empty state is structurally unreachable against real configured staff and is
//             covered by the L1 fixture contract tests/e2e/15-staff-users.cjs); dark/mobile
//             no overflow; zero console/page errors; zero page.route interception.
const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');
const h = require('./lib/harness.cjs');

const NAME = '46-staff-access-keys';
const TITLE = 'کاربران و دسترسی پنل';
const LEDE = 'ایجاد و مدیریت کاربران پنل، نقش‌ها و دامنهٔ مدیر — بدون ویرایش فایل تنظیمات و بدون راه‌اندازی مجدد. ورود با کلید دسترسی ۶۴ کاراکتری موجود است؛ ورود با نام کاربری/گذرواژه، بازیابی و WebAuthn/Passkey در جریان کاری آیندهٔ احراز هویت معوق است.';
const PAGE_NOTE = 'هر تغییر با تأیید مستقل تلگرام انجام می‌شود. نقش گروه تلگرام و دسترسی اپ مشتری جداگانه‌اند و از این صفحه تغییر نمی‌شوند.';
const OWNER_NOTE = 'حساب مالک قابل تغییر نقش یا غیرفعال‌سازی نیست؛ برای تغییر کلید مالک، کلید جدید صادر کنید.';
const LEGACY_WARNING = 'پس از ویرایش یا غیرفعال‌سازی، کلید فعلی پیکربندی این کاربر بلافاصله نامعتبر می‌شود.';
const KEY_WARNING = 'این کلید فقط یک‌بار نمایش داده می‌شود؛ آن را در جای امن نگه دارید. پنل این کلید را ذخیره نمی‌کند.';
const HEADERS = ['شناسهٔ تلگرام', 'نام نمایشی', 'نقش پنل', 'دامنهٔ مدیر', 'وضعیت', 'کلید دسترسی', 'منبع', 'عملیات'];
const STAFF_ITEM_KEYS = [
  'active', 'createdAt', 'displayName', 'hasAccessKey', 'keyIssuedAt', 'keyRevokedAt', 'keyVersion',
  'managerCustomers', 'managerGlobalEmergency', 'role', 'roleKey', 'source', 'telegramUserId', 'updatedAt', 'version'
];
const CREATED_ID = '882001';
const LOADING_TEXT = 'در حال خواندن کاربران پنل…';
const AUTH_ERROR_TEXT = 'کلید دسترسی پنل معتبر نیست.';
const OWNER_PROTECTED = 'حساب مالک قابل تغییر نقش یا غیرفعال‌سازی نیست.';
const OWNER_KEY_ROTATE = 'برای تغییر کلید مالک، کلید جدید صادر کنید.';
const OWNER_ACTIVE = 'کاربر پنل فعال است.';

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

// Asserts a JSON value carries no 64-hex key/hash and no deferred-auth credential fields.
function assertNoSecretInJson(value, label) {
  const text = JSON.stringify(value);
  assert.equal(/[0-9a-f]{64}/i.test(text), false, `${label} must not contain a 64-hex key/hash`);
  assert.equal(/tokenSha256|"accessKey"\s*:|"hash"\s*:|"password"\s*:|"passkey"\s*:|recoveryCode|"username"\s*:/i.test(text), false,
    `${label} must not expose key/hash/password/passkey/recovery/username fields`);
}

function assertNoRawKeys(value, keys, label) {
  const text = typeof value === 'string' ? value : JSON.stringify(value);
  for (const key of keys) {
    assert.equal(text.includes(key), false, `${label} must not contain a raw access key`);
  }
}

function assertStaffItemShape(item) {
  assert.deepEqual(Object.keys(item).sort(), STAFF_ITEM_KEYS, 'GET /api/staff item exposes only the existing access-key contract fields');
}

function cleanPanel(panel, expected = {}) {
  const allowed403 = expected.challenge403 ?? [];
  let excluded = 0;
  panel.failedResponses = panel.failedResponses.filter(entry => {
    const pathAllowed = allowed403.some(pattern => pattern.endsWith('*')
      ? entry.path.startsWith(pattern.slice(0, -1)) : entry.path === pattern);
    const challenge = entry.status === 403 && (entry.method === 'POST' || entry.method === 'PUT') &&
      entry.path.startsWith('/api/staff') && pathAllowed;
    if (challenge) { excluded += 1; return false; }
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
  let owner2Panel = null;
  let owner2Track = null;
  let owner2Dialogs = null;
  const record = { scenario: 'E2E-E08-1..5', task: 'E08', steps: [], screenshots: [] };
  // Raw keys live only in memory; never written to the report or logged.
  const rawKeys = [];
  const consoleTexts = [];

  const attachApprovalDialogs = (page, ownerId) => {
    const dialogs = { prompts: [], confirms: [] };
    page.on('dialog', async dialog => {
      if (dialog.type() === 'prompt') {
        const command = dialog.defaultValue();
        const message = dialog.message();
        const response = await fetch(env.baseUrl + '/__test/telegram/approve', {
          method: 'POST', headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ command, userId: ownerId })
        }).catch(error => ({ ok: false, status: 0, error }));
        dialogs.prompts.push({ command, message, approved: response.ok, status: response.status });
        if (!response.ok) { await dialog.dismiss().catch(() => {}); return; }
        await dialog.accept().catch(() => {});
        return;
      }
      dialogs.confirms.push({ type: dialog.type(), message: dialog.message() });
      await dialog.accept().catch(() => {});
    });
    return dialogs;
  };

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
  const readKeyDialog = async dialog => {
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
  const staffList = async token => {
    const listed = await h.apiRequest(host.baseUrl, '/api/staff', { token });
    assert.equal(listed.status, 200, 'GET /api/staff owner-only read succeeds');
    assertNoSecretInJson(listed.json, 'GET /api/staff');
    assertNoRawKeys(listed.json, rawKeys, 'GET /api/staff');
    for (const item of listed.json.items) assertStaffItemShape(item);
    return listed.json.items;
  };
  const openManagerPanel = async (token, label, expectedScope) => {
    const panel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
    panels.push(panel);
    await panel.page.goto(env.baseUrl + '/');
    await h.waitForLogin(panel.page);
    await h.login(panel.page, token);
    await panel.page.getByRole('heading', { name: 'داشبورد تسویه', level: 2, exact: true }).waitFor();
    assert.equal(await panel.page.locator('.rail-shell').count(), 0, `${label} keeps the plain dashboard shell`);
    assert.equal(await panel.page.locator('.rail-link').filter({ hasText: TITLE }).count(), 0, `${label} sees no staff nav item`);
    assert.equal((await panel.page.locator('body').innerText()).includes(TITLE), false, `${label} body mentions no staff screen`);
    if (expectedScope) {
      await waitFor(async () => (await panel.page.locator('#dashboard-customer option').count()) >= 2, `${label} dashboard scope options`);
      assert.deepEqual(await panel.page.locator('#dashboard-customer option').evaluateAll(options => options.map(option => option.value)),
        ['', ...expectedScope], `${label} dashboard offers only the permitted customer scope`);
    }
    cleanPanel(panel);
    await panel.context.close();
    const index = panels.indexOf(panel);
    if (index >= 0) panels.splice(index, 1);
  };

  try {
    env = await h.createEnvironment();
    browser = await h.launch();
    const manifest = env.manifest;
    const ownerToken = manifest.ownerToken;
    const operatorToken = manifest.operatorToken;
    const managerToken = manifest.managerToken;
    const accountantToken = manifest.accountantToken;
    const supportToken = manifest.supportToken;
    const ownerId = manifest.ownerId;
    assert.ok(accountantToken && supportToken, 'fixture seeds optional synthetic Support and Accountant legacy staff');
    const expectedLegacyIds = ['101', '102', '103', String(manifest.supportId), String(manifest.accountantId)];
    const configPath = manifest.configPath;
    const configShaBefore = crypto.createHash('sha256').update(fs.readFileSync(configPath)).digest('hex');
    record.fixture = {
      panelPort: manifest.panelPort, database: manifest.database,
      supportId: manifest.supportId, accountantId: manifest.accountantId,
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
      const items = await staffList(ownerToken);
      assert.deepEqual(items.map(item => item.telegramUserId).sort(), [...expectedLegacyIds].sort());
      for (const item of items) {
        assert.equal(item.source, 'legacy-config');
        assert.equal(item.active, true);
        assert.equal(item.hasAccessKey, true);
        assert.equal(item.version, 0);
        assert.equal(item.keyIssuedAt, null);
      }
      const legacyManager = items.find(item => item.telegramUserId === '103');
      assert.equal(legacyManager.roleKey, 'manager');
      assert.deepEqual(legacyManager.managerCustomers, ['12']);
      assert.equal(items.find(item => item.telegramUserId === '102').roleKey, 'operator');
      assert.equal(items.find(item => item.telegramUserId === String(manifest.accountantId)).roleKey, 'accountant');
      const state = await h.apiRequest(host.baseUrl, '/api/state', { token: ownerToken });
      assert.equal(state.status, 200);
      const snapshot = state.json.state;
      baseline = {
        orders: snapshot.orders.length,
        entries: snapshot.entries.length,
        messages: snapshot.messages.length,
        groups: snapshot.groups.length,
        receiveRequests: snapshot.receiveRequests.length,
        activityKinds: [...new Set((snapshot.activity ?? []).map(item => String(item.kind)))].sort()
      };
      record.baseline = { ...baseline, legacyIds: expectedLegacyIds, ownerRole: state.json.role };
    });

    await step('e2e-e08-5-non-owner-no-nav-and-direct-403', async () => {
      const nonOwners = [
        ['operator', operatorToken, 'shell'],
        ['manager', managerToken, 'manager'],
        ['accountant', accountantToken, 'shell'],
        ['support', supportToken, 'support']
      ];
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
          ['POST', '/api/staff/103/reactivate', { expectedVersion: 0 }],
          ['POST', '/api/staff/103/access-key/issue', { expectedVersion: 0 }],
          ['POST', '/api/staff/103/access-key/revoke', { expectedVersion: 0 }]
        ]) {
          const outcome = await h.apiRequest(host.baseUrl, apiPath, { token, method, body });
          assert.equal(outcome.status, 403, `${role} ${method} ${apiPath} must be 403 (saw ${outcome.status})`);
        }
        cleanPanel(panel);
        observed.push(role);
        await panel.context.close();
        const index = panels.indexOf(panel);
        if (index >= 0) panels.splice(index, 1);
      }
      record.nonOwners = observed;
      assert.equal((await staffList(ownerToken)).length, expectedLegacyIds.length, 'non-owner attempts created no staff row');
    });

    let key1, key2, key3, key4, ownerKey2, ownerKey3;
    await step('e2e-e08-1-owner-login-s16-states-create-manager-issue-key-scoped-access', async () => {
      ownerPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(ownerPanel);
      const page = ownerPanel.page;
      record.consoleTexts = consoleTexts;
      page.on('console', message => consoleTexts.push(message.text()));
      ownerDialogs = attachApprovalDialogs(page, ownerId);
      ownerTrack = trackStaff(page);
      const { prompts: promptLog, confirms: confirmLog } = ownerDialogs;

      // Existing Owner config-key login (requires no directory entry yet).
      await ownerLogin(ownerPanel, ownerToken);

      // Loading state: real request latency via Chromium CDP (no interception, no mocked responses).
      const cdp = await ownerPanel.context.newCDPSession(page);
      await cdp.send('Network.enable');
      await cdp.send('Network.emulateNetworkConditions', {
        offline: false, latency: 600, downloadThroughput: -1, uploadThroughput: -1
      });
      await page.locator('.rail-nav .rail-link').filter({ hasText: TITLE }).click();
      await page.getByRole('heading', { name: TITLE, level: 1, exact: true }).waitFor();
      await page.getByText(LOADING_TEXT, { exact: true }).waitFor({ timeout: 5000 });
      await page.locator('.staff-screen table.r-table tbody tr').first().waitFor({ timeout: 15000 });
      await cdp.send('Network.emulateNetworkConditions', {
        offline: false, latency: 0, downloadThroughput: -1, uploadThroughput: -1
      });
      assert.equal(await page.getByText(LOADING_TEXT, { exact: true }).count(), 0, 'loading state clears once rows arrive');
      record.loadingStateObserved = true;

      // S-16 screen contract.
      assert.equal((await page.locator('.staff-screen h1').innerText()).trim(), TITLE);
      assert.ok((await page.locator('.staff-screen').innerText()).includes(LEDE), 'lede is shown');
      assert.ok((await page.locator('.staff-screen').innerText()).includes(PAGE_NOTE), 'approval note is shown');
      assert.equal((await page.locator('.staff-screen .panel h2').innerText()).trim(), 'کاربران پنل');
      assert.deepEqual((await page.locator('.staff-screen table.r-table thead th').allTextContents()).map(text => text.trim()), HEADERS);
      assert.equal(await page.locator('.staff-screen table.r-table tbody tr').count(), expectedLegacyIds.length);
      const ownerRow = rowFor(page, '101');
      assert.ok((await ownerRow.innerText()).includes(OWNER_NOTE), 'Owner row shows the protected-account note');
      assert.deepEqual(await ownerRow.locator('button').allTextContents(), ['صدور کلید جدید']);
      for (const id of ['102', '103', String(manifest.supportId), String(manifest.accountantId)]) {
        const row = rowFor(page, id);
        assert.ok((await row.locator('td[data-l="منبع"]').innerText()).includes('از پیکربندی'));
        assert.equal((await row.locator('td[data-l="کلید دسترسی"]').innerText()).trim(), 'فعال · از پیکربندی');
        assert.ok((await row.innerText()).includes(LEGACY_WARNING), `legacy row ${id} carries the warning`);
      }

      // Create Manager with scope via real dialog + existing Telegram approval.
      const dialog = await openCreate(page);
      const role = dialog.getByLabel('نقش پنل', { exact: true });
      assert.deepEqual(await role.locator('option').allTextContents(), ['مدیر', 'اپراتور', 'حسابدار', 'پشتیبان']);
      assert.deepEqual(await role.locator('option').evaluateAll(options => options.map(option => option.value)),
        ['manager', 'operator', 'accountant', 'support']);
      assert.equal(await role.inputValue(), 'manager');
      await dialog.getByLabel('شناسهٔ عددی تلگرام', { exact: true }).fill(CREATED_ID);
      await dialog.getByLabel('نام نمایشی', { exact: true }).fill('مدیر کلید آزمایشی');
      const scope = dialog.getByLabel('دامنهٔ مدیر', { exact: true });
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
        telegramUserId: CREATED_ID, displayName: 'مدیر کلید آزمایشی', role: 'manager',
        managerCustomers: ['12'], managerGlobalEmergency: false
      });
      const createPrompt = promptLog.at(-1);
      assert.ok(createPrompt.message.includes('ایجاد کاربر پنل'), `prompt names the operation (${createPrompt.message})`);
      assert.match(createPrompt.command, /^\/approve [0-9A-F]{32}$/);
      assert.equal(createPrompt.approved, true);

      let listed = await staffList(ownerToken);
      const created = listed.find(item => item.telegramUserId === CREATED_ID);
      assert.ok(created, 'created Manager is persisted and listed from PostgreSQL');
      assert.equal(created.displayName, 'مدیر کلید آزمایشی');
      assert.equal(created.roleKey, 'manager');
      assert.deepEqual(created.managerCustomers, ['12']);
      assert.equal(created.active, true);
      assert.equal(created.source, 'directory');
      assert.equal(created.hasAccessKey, false);
      assert.equal(created.version, 1);

      // Issue the Manager key: shown once in the one-time dialog.
      await rowFor(page, CREATED_ID).getByRole('button', { name: 'صدور کلید دسترسی', exact: true }).click();
      const keyDialog = page.getByRole('dialog', { name: 'کلید دسترسی جدید', exact: true });
      await keyDialog.waitFor();
      key1 = await readKeyDialog(keyDialog);
      rawKeys.push(key1);
      await keyDialog.getByText(KEY_WARNING, { exact: true }).waitFor();
      assert.ok((await keyDialog.innerText()).includes('مدیر کلید آزمایشی'));
      assert.equal((await page.locator('body').innerText()).split(key1).length - 1, 1, 'raw key appears exactly once (inside the dialog)');
      await closeKeyDialog(page, keyDialog, key1);
      await waitFor(async () => (await rowFor(page, CREATED_ID).locator('td[data-l="کلید دسترسی"]').innerText()).startsWith('فعال · صدور'),
        'row shows the active key');
      const issuePrompt = promptLog.at(-1);
      assert.ok(issuePrompt.message.includes('صدور کلید دسترسی'));
      assert.equal(issuePrompt.approved, true);
      assert.equal(confirmLog.length, 0, 'issuing on a keyless row needs no rotation confirm');
      listed = await staffList(ownerToken);
      const issuedItem = listed.find(item => item.telegramUserId === CREATED_ID);
      assert.deepEqual(issuedItem.managerCustomers, ['12']);
      assert.equal(issuedItem.hasAccessKey, true);
      assert.equal(issuedItem.version, 2);
      assert.equal(JSON.stringify(listed).includes(key1), false, 'list never exposes the raw key');

      // Manager logs in with the issued 64-char key and only reaches permitted scoped features.
      await openManagerPanel(key1, 'Manager', ['12']);
      const managerState = await h.apiRequest(host.baseUrl, '/api/state', { token: key1 });
      assert.equal(managerState.status, 200);
      assert.equal(managerState.json.role, 'manager');
      assert.equal(managerState.json.state, undefined, 'Manager state is the reduced scoped view');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/dashboard?customer=12', { token: key1 })).status, 200, 'scoped customer 12 dashboard');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/dashboard?customer=21', { token: key1 })).status, 403, 'out-of-scope customer 21 denied');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/manager-reports', { token: key1 })).status, 200, 'manager reports allowed');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/staff', { token: key1 })).status, 403, 'owner-only staff list denied');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/customers?page=1&pageSize=100', { token: key1 })).status, 403, 'owner-only customers denied');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/staff', {
        token: key1, method: 'POST', body: { telegramUserId: '889902', displayName: 'x', role: 'operator' }
      })).status, 403, 'manager cannot create staff');
      assert.equal((await h.apiRequest(host.baseUrl, `/api/staff/${CREATED_ID}/access-key/issue`, {
        token: key1, method: 'POST', body: { expectedVersion: 2 }
      })).status, 403, 'manager cannot issue keys');
      record.e08_1 = {
        createdId: CREATED_ID, keyLength: key1.length,
        approvalAction: createResponses[0].body.approval.action,
        managerScoped: true, managerOwnerOnly403: true
      };
    });

    await step('e2e-e08-2-key-rotation-revoke-deactivate-reactivate-edit', async () => {
      const page = ownerPanel.page;
      const { prompts: promptLog, confirms: confirmLog } = ownerDialogs;

      // Rotation: old key 401, new key 200.
      let confirmBefore = confirmLog.length;
      await rowFor(page, CREATED_ID).getByRole('button', { name: 'صدور کلید جدید', exact: true }).click();
      await waitFor(() => confirmLog.length === confirmBefore + 1, 'rotation confirm');
      assert.equal(confirmLog.at(-1).message, 'کلید قبلی بلافاصله نامعتبر می‌شود.');
      const keyDialog = page.getByRole('dialog', { name: 'کلید دسترسی جدید', exact: true });
      await keyDialog.waitFor();
      key2 = await readKeyDialog(keyDialog);
      rawKeys.push(key2);
      assert.notEqual(key2, key1, 'rotation issues a fresh key');
      await closeKeyDialog(page, keyDialog, key2);
      await waitFor(async () => (await h.apiRequest(host.baseUrl, '/api/state', { token: key2 })).status === 200, 'rotated key works');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: key1 })).status, 401, 'old key is invalid immediately');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/dashboard?customer=12', { token: key2 })).status, 200);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/dashboard?customer=21', { token: key2 })).status, 403);
      assert.ok(promptLog.length > 0);
      assert.ok(promptLog.at(-1).message.includes('صدور کلید دسترسی'));

      // Revoke: key 401 immediately.
      confirmBefore = confirmLog.length;
      await rowFor(page, CREATED_ID).getByRole('button', { name: 'ابطال کلید دسترسی', exact: true }).click();
      await waitFor(() => confirmLog.length === confirmBefore + 1, 'revoke confirm');
      assert.equal(confirmLog.at(-1).message, 'کلید فعلی بلافاصله نامعتبر می‌شود؛ کاربر باید کلید جدید دریافت کند.');
      await page.getByText('کلید دسترسی باطل شد.', { exact: true }).waitFor();
      await waitFor(async () => (await rowFor(page, CREATED_ID).locator('td[data-l="کلید دسترسی"]').innerText()).startsWith('باطل ·'),
        'row shows revoked key');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: key2 })).status, 401, 'revoked key is invalid immediately');

      // Issue a new key from the revoked row (no rotation confirm).
      confirmBefore = confirmLog.length;
      await rowFor(page, CREATED_ID).getByRole('button', { name: 'صدور کلید دسترسی', exact: true }).click();
      await keyDialog.waitFor();
      key3 = await readKeyDialog(keyDialog);
      rawKeys.push(key3);
      await closeKeyDialog(page, keyDialog, key3);
      assert.equal(confirmLog.length, confirmBefore, 'issuing from a revoked/keyless row needs no rotation confirm');
      await waitFor(async () => (await h.apiRequest(host.baseUrl, '/api/state', { token: key3 })).status === 200, 'new key works');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/dashboard?customer=12', { token: key3 })).status, 200);

      // Deactivate: key 401 immediately, row inactive.
      confirmBefore = confirmLog.length;
      await rowFor(page, CREATED_ID).getByRole('button', { name: 'غیرفعال کردن', exact: true }).click();
      await waitFor(() => confirmLog.length === confirmBefore + 1, 'deactivate confirm');
      assert.equal(confirmLog.at(-1).message, 'با غیرفعال‌سازی، کلید دسترسی فعلی باطل و دسترسی فوراً قطع می‌شود.');
      await page.getByText('کاربر غیرفعال شد؛ کلید دسترسی او باطل شد.', { exact: true }).waitFor();
      await waitFor(async () => (await rowFor(page, CREATED_ID).locator('td[data-l="وضعیت"]').innerText()).trim() === 'غیرفعال', 'row inactive');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: key3 })).status, 401, 'deactivated key is 401');
      assert.ok(promptLog.at(-1).message.includes('غیرفعال‌سازی کاربر پنل'));
      assert.equal(await rowFor(page, CREATED_ID).getByRole('button', { name: 'صدور کلید دسترسی', exact: true }).count(), 0);
      assert.equal(await rowFor(page, CREATED_ID).getByRole('button', { name: 'ابطال کلید دسترسی', exact: true }).count(), 0);

      // Reactivate: keyless until a new key is issued.
      await rowFor(page, CREATED_ID).getByRole('button', { name: 'فعال کردن', exact: true }).click();
      await page.getByText('کاربر فعال شد. برای ورود، کلید دسترسی جدید صادر کنید.', { exact: true }).waitFor();
      await waitFor(async () => (await rowFor(page, CREATED_ID).locator('td[data-l="وضعیت"]').innerText()).trim() === 'فعال', 'row active');
      assert.ok(promptLog.at(-1).message.includes('فعال‌سازی کاربر پنل'));
      assert.equal(await rowFor(page, CREATED_ID).getByRole('button', { name: 'صدور کلید دسترسی', exact: true }).count(), 1);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: key3 })).status, 401, 'old key stays invalid after reactivation');

      await rowFor(page, CREATED_ID).getByRole('button', { name: 'صدور کلید دسترسی', exact: true }).click();
      await keyDialog.waitFor();
      key4 = await readKeyDialog(keyDialog);
      rawKeys.push(key4);
      await closeKeyDialog(page, keyDialog, key4);
      await waitFor(async () => (await h.apiRequest(host.baseUrl, '/api/state', { token: key4 })).status === 200, 'reactivated new key works');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/dashboard?customer=12', { token: key4 })).status, 200);

      // Edit scope 12 -> 21 and display name through the real PUT approval flow.
      await rowFor(page, CREATED_ID).getByRole('button', { name: 'ویرایش', exact: true }).click();
      const editDialog = page.getByRole('dialog', { name: 'ویرایش کاربر پنل', exact: true });
      await editDialog.waitFor();
      assert.equal(await editDialog.locator('input[name="telegramUserId"]').count(), 0, 'Telegram id is not editable');
      await editDialog.getByLabel('نام نمایشی', { exact: true }).fill('مدیر کلید آزمایشی ۲');
      await editDialog.getByLabel('دامنهٔ مدیر', { exact: true }).selectOption(['21']);
      await editDialog.getByRole('button', { name: 'ذخیره تغییرات', exact: true }).click();
      await page.getByText('تغییرات ذخیره شد.', { exact: true }).waitFor();
      await editDialog.waitFor({ state: 'hidden' });
      await waitFor(async () => (await rowFor(page, CREATED_ID).locator('td[data-l="دامنهٔ مدیر"]').innerText()).trim() === '21', 'scope updated in row');
      assert.ok((await rowFor(page, CREATED_ID).innerText()).includes('مدیر کلید آزمایشی ۲'));
      const putResponses = staffResponses(ownerTrack.responses, 'PUT', `/api/staff/${CREATED_ID}`);
      await waitFor(() => putResponses.length >= 2 && putResponses[0].body && putResponses[1].status === 200, 'edit responses');
      assert.equal(putResponses[0].status, 403);
      assert.equal(putResponses[0].body.approval.action, 'ویرایش کاربر پنل');
      assert.equal(putResponses[1].status, 200);
      const putRequests = staffRequests(ownerTrack.requests, 'PUT', `/api/staff/${CREATED_ID}`);
      assert.equal(putRequests[0].approval, null);
      assert.equal(putRequests[1].approval, putResponses[0].body.approval.id);
      assert.deepEqual(JSON.parse(putRequests[0].postData), {
        displayName: 'مدیر کلید آزمایشی ۲', role: 'manager', managerCustomers: ['21'],
        managerGlobalEmergency: false, expectedVersion: 8
      });
      assert.equal((await h.apiRequest(host.baseUrl, '/api/dashboard?customer=21', { token: key4 })).status, 200);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/dashboard?customer=12', { token: key4 })).status, 403);
      // Scoped UI reflects the edited scope immediately (fresh Manager login with the same key).
      await openManagerPanel(key4, 'rescoped Manager', ['21']);

      // Owner protection before rotation (config-only Owner).
      const ownerRow = rowFor(page, '101');
      assert.ok((await ownerRow.innerText()).includes(OWNER_NOTE));
      assert.deepEqual(await ownerRow.locator('button').allTextContents(), ['صدور کلید جدید']);
      for (const hidden of ['ویرایش', 'غیرفعال کردن', 'ابطال کلید دسترسی']) {
        assert.equal(await ownerRow.getByRole('button', { name: hidden, exact: true }).count(), 0, `Owner row has no ${hidden}`);
      }
      const ownerPut = await apiApprove(host.baseUrl, 'PUT', '/api/staff/101', {
        displayName: 'مالک', role: 'manager', managerCustomers: ['12'], managerGlobalEmergency: false, expectedVersion: 0
      }, ownerToken, ownerId);
      assert.equal(ownerPut.first.json.approval.action, 'ویرایش کاربر پنل');
      assert.equal(ownerPut.retry.status, 400, 'Owner role change rejected');
      assert.equal(ownerPut.retry.json.error, OWNER_PROTECTED);
      const ownerDeactivate = await apiApprove(host.baseUrl, 'POST', '/api/staff/101/deactivate', { expectedVersion: 0 }, ownerToken, ownerId);
      assert.equal(ownerDeactivate.first.json.approval.action, 'غیرفعال‌سازی کاربر پنل');
      assert.equal(ownerDeactivate.retry.status, 400, 'Owner deactivate rejected');
      assert.equal(ownerDeactivate.retry.json.error, OWNER_PROTECTED);
      const ownerRevoke = await apiApprove(host.baseUrl, 'POST', '/api/staff/101/access-key/revoke', { expectedVersion: 0 }, ownerToken, ownerId);
      assert.equal(ownerRevoke.first.json.approval.action, 'ابطال کلید دسترسی');
      assert.equal(ownerRevoke.retry.status, 400, 'Owner revoke rejected');
      assert.equal(ownerRevoke.retry.json.error, OWNER_KEY_ROTATE);
      const ownerReactivate = await apiApprove(host.baseUrl, 'POST', '/api/staff/101/reactivate', { expectedVersion: 0 }, ownerToken, ownerId);
      assert.equal(ownerReactivate.first.json.approval.action, 'فعال‌سازی کاربر پنل');
      assert.equal(ownerReactivate.retry.status, 400, 'Owner reactivate rejected');
      assert.equal(ownerReactivate.retry.json.error, OWNER_ACTIVE);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: ownerToken })).status, 200, 'rejected Owner actions leave the config key working');

      // Clean owner panel before the rotation invalidates this panel's in-memory key.
      for (const response of ownerTrack.responses.filter(entry => entry.status === 403)) {
        assert.ok(response.body && (response.body.approvalRequired === true || response.body.approvalPending === true),
          `403 on ${response.method} ${response.path} is a real approval challenge`);
      }
      const excluded = cleanPanel(ownerPanel, { challenge403: ['/api/staff*'] });
      record.ownerPanel = { excluded, challenges: assertChallenge403s(ownerTrack.responses) };

      // Owner rotation via the real UI: old config key 401 immediately, new 64-char key works.
      // Align with the panel's 5-second state poll so reading/closing the one-time Owner key
      // dialog completes right after a poll tick, before the next poll can react to the 401.
      const ownerPollsBefore = ownerPanel.api.filter(entry => entry.method === 'GET' && entry.path === '/api/state').length;
      await waitFor(() => ownerPanel.api.filter(entry => entry.method === 'GET' && entry.path === '/api/state').length > ownerPollsBefore,
        'next owner state poll tick before rotation', 8000);
      confirmBefore = confirmLog.length;
      await rowFor(page, '101').getByRole('button', { name: 'صدور کلید جدید', exact: true }).click();
      await waitFor(() => confirmLog.length === confirmBefore + 1, 'Owner rotation confirm');
      assert.equal(confirmLog.at(-1).message, 'کلید قبلی بلافاصله نامعتبر می‌شود.');
      const ownerKeyDialog = page.getByRole('dialog', { name: 'کلید دسترسی جدید', exact: true });
      await ownerKeyDialog.waitFor();
      ownerKey2 = await readKeyDialog(ownerKeyDialog);
      rawKeys.push(ownerKey2);
      assert.notEqual(ownerKey2, ownerToken, 'Owner rotation issues a fresh key');
      await closeKeyDialog(page, ownerKeyDialog, ownerKey2);
      assert.ok(promptLog.at(-1).message.includes('صدور کلید دسترسی'));
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: ownerToken })).status, 401, 'old Owner config key is 401 immediately');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/staff', { token: ownerToken })).status, 401, 'old Owner config key cannot list staff');
      const rotatedState = await h.apiRequest(host.baseUrl, '/api/state', { token: ownerKey2 });
      assert.equal(rotatedState.status, 200, 'rotated Owner key works');
      assert.equal(rotatedState.json.role, 'owner');
      assert.equal(rotatedState.json.state.owner, ownerId);
      const afterOwnerRotation = await staffList(ownerKey2);
      const ownerDir = afterOwnerRotation.find(item => item.telegramUserId === '101');
      assert.equal(ownerDir.roleKey, 'owner');
      assert.equal(ownerDir.active, true);
      assert.equal(ownerDir.source, 'directory');
      assert.equal(ownerDir.hasAccessKey, true);
      assert.equal(ownerDir.keyVersion, 1);
      assert.equal(ownerDir.version, 1);

      // Owner protection also holds for the directory Owner entry after rotation.
      const dirOwnerRevoke = await apiApprove(host.baseUrl, 'POST', '/api/staff/101/access-key/revoke', { expectedVersion: 1 }, ownerKey2, ownerId);
      assert.equal(dirOwnerRevoke.retry.status, 400);
      assert.equal(dirOwnerRevoke.retry.json.error, OWNER_KEY_ROTATE);
      const dirOwnerPut = await apiApprove(host.baseUrl, 'PUT', '/api/staff/101', {
        displayName: 'مالک', role: 'operator', managerCustomers: [], managerGlobalEmergency: false, expectedVersion: 1
      }, ownerKey2, ownerId);
      assert.equal(dirOwnerPut.retry.status, 400);
      assert.equal(dirOwnerPut.retry.json.error, OWNER_PROTECTED);
      const dirOwnerDeactivate = await apiApprove(host.baseUrl, 'POST', '/api/staff/101/deactivate', { expectedVersion: 1 }, ownerKey2, ownerId);
      assert.equal(dirOwnerDeactivate.retry.status, 400);
      assert.equal(dirOwnerDeactivate.retry.json.error, OWNER_PROTECTED);

      record.e08_2a = {
        rotated: true, old401: true, new200: true, revoked: true, deactivated: true,
        reactivatedNewKey: true, editScope: true, ownerRotated: true,
        ownerProtectedBeforeAndAfter: true
      };

      // This panel's in-memory key was the rotated config key; close it immediately
      // (its post-rotation reload is expected to be challenged 401).
      await ownerPanel.context.close();
      const panelIndex = panels.indexOf(ownerPanel);
      if (panelIndex >= 0) panels.splice(panelIndex, 1);
      ownerPanel = null;
    });

    await step('e2e-e08-2b-s16-error-state-and-second-owner-rotation', async () => {
      // Real S-16 error state: an open panel holding a key that becomes invalid after an
      // Owner rotation performed through the real API + real Telegram approval.
      const errorPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(errorPanel);
      const page = errorPanel.page;
      await ownerLogin(errorPanel, ownerKey2);
      await openStaff(page);
      // Align with the panel's 5-second state poll so the rotation and the error-state
      // assertions below run right after a poll tick, leaving the full poll interval.
      const statePollsBefore = errorPanel.api.filter(entry => entry.method === 'GET' && entry.path === '/api/state').length;
      await waitFor(() => errorPanel.api.filter(entry => entry.method === 'GET' && entry.path === '/api/state').length > statePollsBefore,
        'next owner state poll tick', 8000);

      const rotation = await apiApprove(host.baseUrl, 'POST', '/api/staff/101/access-key/issue', { expectedVersion: 1 }, ownerKey2, ownerId);
      assert.equal(rotation.first.json.approval.action, 'صدور کلید دسترسی');
      assert.equal(rotation.retry.status, 200, 'second Owner rotation succeeds through the real approval flow');
      ownerKey3 = String(rotation.retry.json.accessKey ?? '');
      assert.match(ownerKey3, /^[0-9a-f]{64}$/);
      assert.equal(rotation.retry.json.keyVersion, 2);
      assert.notEqual(ownerKey3, ownerKey2);
      rawKeys.push(ownerKey3);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: ownerKey2 })).status, 401, 'previous Owner directory key is 401 immediately');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: ownerKey3 })).status, 200, 'new Owner key works');

      // Trigger the Staff read with the invalidated key: the real S-16 error state renders
      // with the retry control, and retry repeats the real 401 request.
      await page.locator('.rail-nav .rail-link').filter({ hasText: 'صف پیام‌ها' }).click();
      await page.getByRole('heading', { name: 'صف پیام‌ها', level: 2, exact: true }).waitFor();
      await page.locator('.rail-nav .rail-link').filter({ hasText: TITLE }).click();
      await page.getByRole('heading', { name: TITLE, level: 1, exact: true }).waitFor();
      const errorBox = page.locator('.staff-screen .error');
      await errorBox.waitFor();
      assert.ok((await errorBox.innerText()).includes(AUTH_ERROR_TEXT), 'S-16 error state shows the real 401 message');
      const retry = errorBox.getByRole('button', { name: 'تلاش دوباره', exact: true });
      assert.equal(await retry.count(), 1, 'S-16 error state offers the retry control');
      await waitFor(() => errorPanel.api.some(entry => entry.method === 'GET' && entry.path === '/api/staff' && entry.status === 401),
        'first 401 staff read');
      await retry.click();
      await waitFor(() => errorPanel.api.filter(entry => entry.method === 'GET' && entry.path === '/api/staff' && entry.status === 401).length >= 2,
        'retry 401 staff read');
      assert.ok((await errorBox.innerText()).includes(AUTH_ERROR_TEXT), 'retry keeps the real error state');
      assert.equal(errorPanel.interceptCalls.length, 0, 'error panel used zero interception');
      assert.equal(errorPanel.nonLoopback.length, 0, 'error panel stayed on loopback');
      assert.equal(errorPanel.pageErrors.length, 0, 'error panel has zero page errors');
      assert.equal(errorPanel.consoleErrors.filter(entry => !entry.network).length, 0, 'error panel has zero non-network console errors');
      for (const entry of errorPanel.failedResponses) {
        const probe = entry.method === 'GET' && entry.path === '/api/state' && entry.status === 401 && !entry.hasAuth;
        const invalidStaff = entry.method === 'GET' && entry.path === '/api/staff' && entry.status === 401;
        const invalidPicker = entry.method === 'GET' && entry.path === '/api/customers' && entry.status === 401;
        assert.ok(probe || invalidStaff || invalidPicker,
          `unexpected failed response on error panel: ${entry.method} ${entry.path} ${entry.status}`);
      }
      const stateAfterRotation = await staffList(ownerKey3);
      const ownerEntry = stateAfterRotation.find(item => item.telegramUserId === '101');
      assert.equal(ownerEntry.source, 'directory');
      assert.equal(ownerEntry.keyVersion, 2);
      assert.equal(ownerEntry.version, 2);
      record.errorState = {
        observed: true, retryObserved: true,
        staff401Responses: errorPanel.api.filter(entry => entry.method === 'GET' && entry.path === '/api/staff' && entry.status === 401).length
      };
      await errorPanel.context.close();
      const panelIndex = panels.indexOf(errorPanel);
      if (panelIndex >= 0) panels.splice(panelIndex, 1);
    });

    await step('e2e-e08-3-legacy-config-staff-superseded', async () => {
      // Fresh owner panel with the current directory Owner key.
      owner2Panel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(owner2Panel);
      const page = owner2Panel.page;
      owner2Dialogs = attachApprovalDialogs(page, ownerId);
      owner2Track = trackStaff(page);
      const { confirms: confirmLog } = owner2Dialogs;
      await ownerLogin(owner2Panel, ownerKey3);
      await openStaff(page);
      assert.equal((await rowFor(page, '101').locator('td[data-l="منبع"]').innerText()).trim(), 'دایرکتوری');

      // All legacy config tokens work before the legacy rows are touched.
      for (const [label, token] of [['operator', operatorToken], ['accountant', accountantToken], ['manager', managerToken], ['support', supportToken]]) {
        assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token })).status, 200, `${label} config token valid before supersede`);
      }

      // Deactivate legacy Operator 102 from S-16 → config token 401 immediately.
      let confirmBefore = confirmLog.length;
      await rowFor(page, '102').getByRole('button', { name: 'غیرفعال کردن', exact: true }).click();
      await waitFor(() => confirmLog.length === confirmBefore + 1, 'legacy operator deactivate confirm');
      assert.equal(confirmLog.at(-1).message, 'با غیرفعال‌سازی، کلید دسترسی فعلی باطل و دسترسی فوراً قطع می‌شود.');
      await page.getByText('کاربر غیرفعال شد؛ کلید دسترسی او باطل شد.', { exact: true }).waitFor();
      await waitFor(async () => (await rowFor(page, '102').locator('td[data-l="وضعیت"]').innerText()).trim() === 'غیرفعال', 'legacy operator inactive');
      assert.equal((await rowFor(page, '102').locator('td[data-l="منبع"]').innerText()).trim(), 'دایرکتوری');
      assert.ok((await rowFor(page, '102').locator('td[data-l="کلید دسترسی"]').innerText()).trim().startsWith('باطل ·'),
        'deactivated legacy operator row shows the revoked key label');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: operatorToken })).status, 401, 'superseded legacy operator config token is 401 immediately');

      // Edit legacy Accountant 105 from S-16 → config token 401 immediately.
      await rowFor(page, String(manifest.accountantId)).getByRole('button', { name: 'ویرایش', exact: true }).click();
      const editDialog = page.getByRole('dialog', { name: 'ویرایش کاربر پنل', exact: true });
      await editDialog.waitFor();
      assert.ok((await editDialog.innerText()).includes(LEGACY_WARNING), 'legacy edit dialog warns about the config key');
      await editDialog.getByLabel('نام نمایشی', { exact: true }).fill('حسابدار تبدیل‌شده');
      await editDialog.getByRole('button', { name: 'ذخیره تغییرات', exact: true }).click();
      await page.getByText('تغییرات ذخیره شد.', { exact: true }).waitFor();
      await editDialog.waitFor({ state: 'hidden' });
      assert.equal(confirmLog.length, confirmBefore + 1, 'legacy edit needs no confirm dialog');
      await waitFor(async () => (await rowFor(page, String(manifest.accountantId)).locator('td[data-l="منبع"]').innerText()).trim() === 'دایرکتوری', 'edited legacy accountant is directory');
      assert.equal((await rowFor(page, String(manifest.accountantId)).locator('td[data-l="کلید دسترسی"]').innerText()).trim(), 'بدون کلید');
      assert.ok((await rowFor(page, String(manifest.accountantId)).innerText()).includes('حسابدار تبدیل‌شده'));
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: accountantToken })).status, 401, 'superseded legacy accountant config token is 401 immediately');

      // Untouched legacy config staff keep working.
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: managerToken })).status, 200, 'untouched legacy Manager token still valid');
      const legacyManagerState = await h.apiRequest(host.baseUrl, '/api/state', { token: managerToken });
      assert.equal(legacyManagerState.json.role, 'manager');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: supportToken })).status, 200, 'untouched legacy Support token still valid');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: key4 })).status, 200, 'directory Manager key still valid');

      // Approval challenge evidence and clean panel.
      const deactivateResponses = staffResponses(owner2Track.responses, 'POST', '/api/staff/102/deactivate');
      await waitFor(() => deactivateResponses.length >= 2 && deactivateResponses[0].body && deactivateResponses[1].status === 200, 'legacy deactivate responses');
      assert.equal(deactivateResponses[0].status, 403);
      assert.equal(deactivateResponses[0].body.approval.action, 'غیرفعال‌سازی کاربر پنل');
      const editResponses = staffResponses(owner2Track.responses, 'PUT', `/api/staff/${manifest.accountantId}`);
      await waitFor(() => editResponses.length >= 2 && editResponses[0].body && editResponses[1].status === 200, 'legacy edit responses');
      assert.equal(editResponses[0].status, 403);
      assert.equal(editResponses[0].body.approval.action, 'ویرایش کاربر پنل');
      const excluded = cleanPanel(owner2Panel, { challenge403: ['/api/staff*'] });
      record.legacyPanel = { excluded, challenges: assertChallenge403s(owner2Track.responses) };

      // Deferred authentication routes must not exist (no username/password/session/recovery/passkey).
      for (const [method, apiPath] of [
        ['GET', '/api/sessions'],
        ['POST', '/api/auth/login'],
        ['POST', '/api/auth/recover-owner'],
        ['GET', '/api/auth/session'],
        ['POST', '/api/staff/101/password'],
        ['POST', '/api/staff/101/passkey'],
        ['POST', '/api/staff/101/recovery-codes']
      ]) {
        const outcome = await h.apiRequest(host.baseUrl, apiPath, { token: ownerKey3, method, body: method === 'POST' ? {} : undefined });
        assert.equal(outcome.status, 404, `deferred auth route ${method} ${apiPath} must not exist`);
      }
      record.e08_3 = { operatorSuperseded401: true, accountantSuperseded401: true, untouchedManager200: true, untouchedSupport200: true, deferredRoutes404: true };
    });

    let snapshotBeforeRestart;
    await step('e2e-e08-4-restart-persistence-audit-and-no-secrets', async () => {
      // Audit rows: staff_* rows carry no raw key/hash; state holds no raw key anywhere.
      const stateBefore = await h.apiRequest(host.baseUrl, '/api/state', { token: ownerKey3 });
      assert.equal(stateBefore.status, 200);
      const activityBefore = stateBefore.json.state.activity ?? [];
      const staffActivity = activityBefore.filter(item => String(item.kind).startsWith('staff_'));
      const activityText = JSON.stringify(staffActivity);
      for (const kind of ['staff_created', 'staff_updated', 'staff_key_issued', 'staff_key_revoked', 'staff_deactivated', 'staff_reactivated']) {
        assert.match(activityText, new RegExp(kind), `audit contains ${kind}`);
      }
      assert.match(activityText, /actor=101;target=882001/);
      assert.match(activityText, /actor=101;target=101/);
      assert.equal(/[0-9a-f]{64}/i.test(activityText), false, 'staff audit rows never store a 64-hex key or hash');
      assertNoRawKeys(staffActivity, rawKeys, 'staff audit rows');
      assertNoRawKeys(stateBefore.json, rawKeys, 'GET /api/state');
      assert.equal(consoleTexts.some(text => rawKeys.some(key => text.includes(key))), false, 'console never logs a raw key');
      for (const key of rawKeys) {
        assert.equal(
          ownerTrack.requests.some(entry => (entry.postData ?? '').includes(key)),
          false, 'raw key is never sent in a request body');
        assert.equal(
          owner2Track.requests.some(entry => (entry.postData ?? '').includes(key)),
          false, 'raw key is never sent in a request body');
      }

      // Financial lists and non-staff activity are untouched by the staff lifecycle.
      const snapshot = stateBefore.json.state;
      assert.equal(snapshot.orders.length, baseline.orders, 'orders untouched');
      assert.equal(snapshot.entries.length, baseline.entries, 'entries untouched');
      assert.equal(snapshot.messages.length, baseline.messages, 'messages untouched');
      assert.equal(snapshot.groups.length, baseline.groups, 'groups untouched');
      assert.equal(snapshot.receiveRequests.length, baseline.receiveRequests, 'receive requests untouched');
      const auditOnly = new Set(['sensitive_approval', 'authorization_denied']);
      const nonStaffKinds = [...new Set(activityBefore.map(item => String(item.kind))
        .filter(kind => !kind.startsWith('staff_') && !auditOnly.has(kind)))].sort();
      assert.deepEqual(nonStaffKinds, baseline.activityKinds, 'no unrelated activity kinds introduced');

      // No config file writes.
      const configShaAfter = crypto.createHash('sha256').update(fs.readFileSync(configPath)).digest('hex');
      assert.equal(configShaAfter, configShaBefore, 'fixture config file was not modified by panel staff operations');

      snapshotBeforeRestart = await staffList(ownerKey3);
      const beforeManager = snapshotBeforeRestart.find(item => item.telegramUserId === CREATED_ID);
      assert.equal(beforeManager.displayName, 'مدیر کلید آزمایشی ۲');
      assert.deepEqual(beforeManager.managerCustomers, ['21']);
      assert.equal(beforeManager.version, 9);
      assert.equal(beforeManager.keyVersion, 4);
      assert.equal(beforeManager.hasAccessKey, true);

      await host.stop();
      host = await h.startPolicyHost(env);
      assert.equal(host.ready, true, 'real host restarted against the same disposable PostgreSQL database');

      // Owner directory key and directory state persist.
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: ownerKey3 })).status, 200, 'Owner directory key works after restart');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: ownerKey2 })).status, 401, 'previous Owner directory key stays 401 after restart');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: ownerToken })).status, 401, 'original Owner config key stays 401 after restart');
      const after = await staffList(ownerKey3);
      const ownerEntry = after.find(item => item.telegramUserId === '101');
      assert.equal(ownerEntry.source, 'directory');
      assert.equal(ownerEntry.roleKey, 'owner');
      assert.equal(ownerEntry.active, true);
      assert.equal(ownerEntry.hasAccessKey, true);
      assert.equal(ownerEntry.version, 2);
      assert.equal(ownerEntry.keyVersion, 2);
      const manager = after.find(item => item.telegramUserId === CREATED_ID);
      assert.equal(manager.source, 'directory');
      assert.equal(manager.displayName, 'مدیر کلید آزمایشی ۲');
      assert.equal(manager.roleKey, 'manager');
      assert.deepEqual(manager.managerCustomers, ['21']);
      assert.equal(manager.active, true);
      assert.equal(manager.hasAccessKey, true);
      assert.equal(manager.version, 9);
      assert.equal(manager.keyVersion, 4);
      const operatorRow = after.find(item => item.telegramUserId === '102');
      assert.equal(operatorRow.source, 'directory');
      assert.equal(operatorRow.active, false);
      assert.equal(operatorRow.hasAccessKey, false);
      assert.equal(operatorRow.version, 1);
      const accountantRow = after.find(item => item.telegramUserId === String(manifest.accountantId));
      assert.equal(accountantRow.source, 'directory');
      assert.equal(accountantRow.displayName, 'حسابدار تبدیل‌شده');
      assert.equal(accountantRow.active, true);
      assert.equal(accountantRow.hasAccessKey, false);
      assert.equal(accountantRow.version, 1);
      const legacyManager = after.find(item => item.telegramUserId === '103');
      assert.equal(legacyManager.source, 'legacy-config');
      assert.equal(legacyManager.active, true);
      const legacySupport = after.find(item => item.telegramUserId === String(manifest.supportId));
      assert.equal(legacySupport.source, 'legacy-config');
      assert.equal(legacySupport.active, true);

      // Keys and revocations persist across restart.
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: key4 })).status, 200, 'current Manager key works after restart');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/dashboard?customer=21', { token: key4 })).status, 200, 'persisted scope 21 works after restart');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/dashboard?customer=12', { token: key4 })).status, 403, 'old scope 12 stays denied after restart');
      for (const [label, token] of [['key1', key1], ['key2', key2], ['key3', key3]]) {
        assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token })).status, 401, `${label} stays invalid after restart`);
      }
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: operatorToken })).status, 401, 'superseded legacy operator stays 401 after restart');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: accountantToken })).status, 401, 'superseded legacy accountant stays 401 after restart');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: managerToken })).status, 200, 'untouched legacy Manager stays 200 after restart');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: supportToken })).status, 200, 'untouched legacy Support stays 200 after restart');

      // Audit persists after restart with no secrets.
      const stateAfter = await h.apiRequest(host.baseUrl, '/api/state', { token: ownerKey3 });
      const staffAfter = (stateAfter.json.state.activity ?? []).filter(item => String(item.kind).startsWith('staff_'));
      assert.ok(staffAfter.length >= staffActivity.length, 'staff audit rows persisted across restart');
      assert.equal(/[0-9a-f]{64}/i.test(JSON.stringify(staffAfter)), false, 'persisted staff audit rows carry no key/hash');
      assertNoRawKeys(stateAfter.json, rawKeys, 'GET /api/state after restart');

      // Post-restart UI: Manager key still gets only the dashboard.
      await openManagerPanel(key4, 'post-restart Manager', ['21']);
      record.e08_4 = {
        restartPersisted: true, directoryKeysWork: true, revokedKeys401: true,
        legacySuperseded401: true, untouchedLegacy200: true,
        staffAuditRows: staffAfter.length, rawKeysInAudit: 0, rawKeysInState: 0
      };
    });

    await step('e2e-e08-5-dark-mobile-clean-reload', async () => {
      // Fresh owner desktop after restart: persisted rows visible, no key in DOM.
      const desktop = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(desktop);
      await ownerLogin(desktop, ownerKey3);
      await openStaff(desktop.page);
      assert.ok((await rowFor(desktop.page, CREATED_ID).innerText()).includes('مدیر کلید آزمایشی ۲'));
      assert.equal((await rowFor(desktop.page, CREATED_ID).locator('td[data-l="دامنهٔ مدیر"]').innerText()).trim(), '21');
      assert.equal((await rowFor(desktop.page, '102').locator('td[data-l="وضعیت"]').innerText()).trim(), 'غیرفعال');
      assert.equal((await rowFor(desktop.page, String(manifest.accountantId)).locator('td[data-l="کلید دسترسی"]').innerText()).trim(), 'بدون کلید');
      assertNoRawKeys(await desktop.page.content(), rawKeys, 'owner desktop DOM');
      cleanPanel(desktop);
      await desktop.context.close();

      // Dark theme 1440: clean render, no overflow.
      const dark = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'dark' });
      panels.push(dark);
      await ownerLogin(dark, ownerKey3);
      await openStaff(dark.page);
      assert.equal(await dark.page.evaluate(() => matchMedia('(prefers-color-scheme: dark)').matches), true, 'dark scheme active');
      const darkBg = await dark.page.evaluate(() => getComputedStyle(document.body).backgroundColor);
      assert.notEqual(darkBg, 'rgb(244, 241, 234)', 'dark surface is not the light paper color');
      assert.equal(await dark.page.locator('.staff-screen table.r-table tbody tr').count() > 0, true);
      assert.equal(await dark.page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true, 'no horizontal overflow in dark desktop');
      cleanPanel(dark);
      await dark.context.close();

      // Mobile 390px: drawer opens, screen becomes cards, no overflow, clean console.
      const mobile = await h.openPanel(browser, env.baseUrl, { width: 390, height: 844, colorScheme: 'light' });
      panels.push(mobile);
      const mobilePage = mobile.page;
      await mobilePage.goto(env.baseUrl + '/');
      await h.waitForLogin(mobilePage);
      await h.login(mobilePage, ownerKey3);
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
      assertNoRawKeys(await mobilePage.content(), rawKeys, 'mobile DOM');
      cleanPanel(mobile);
      await mobile.context.close();
      record.e08_5 = { dark: true, mobile: true, overflow: false, consoleErrors: 0 };
    });

    record.dialogCounts = {
      prompts: ownerDialogs.prompts.length + owner2Dialogs.prompts.length,
      confirms: ownerDialogs.confirms.length + owner2Dialogs.confirms.length
    };
    for (const entry of results) record.steps.push(entry);
    const reportFile = h.writeReport(NAME, record);
    console.log(`REPORT ${reportFile}`);
    console.log(`${results.length}/${results.length} steps passed`);
  } catch (error) {
    console.error(error.stack || error.message);
    try { if (ownerDialogs) console.error('owner dialogs: ' + JSON.stringify(ownerDialogs)); } catch { /* ignore */ }
    try { if (ownerPanel) console.error('owner API tail: ' + JSON.stringify(ownerPanel.api.slice(-15))); } catch { /* ignore */ }
    try { if (owner2Panel) console.error('owner2 API tail: ' + JSON.stringify(owner2Panel.api.slice(-15))); } catch { /* ignore */ }
    process.exitCode = 1;
  } finally {
    try { if (browser) await browser.close(); } catch { /* ignore */ }
    try { if (host) await host.stop(); } catch (error) { console.error(`host stop failed: ${error.message}`); }
    try { if (env) await env.cleanup(); } catch (error) { console.error(`cleanup failed: ${error.message}`); }
  }
})();
