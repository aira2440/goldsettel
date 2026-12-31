'use strict';
// E07 — XE2E-06 group/member three-plane cross-access-plane journey + regressions (L3-real).
// Real Chromium → real compiled panel → real application/API host → disposable PostgreSQL.
// Zero /api/** interception; loopback only; no non-loopback requests.
//
// Scope (rev 4.4 active scope; rev 4.7/4.8 approvals): existing 64-character static access-key
// staff logins (owner/operator/accountant/manager/support as configured), passive chat
// observation, S-14 inventory/bind via the existing Telegram-based independent approval
// (synthetic in-process transport only in RealE2EPolicyHost), one-active-group rejection,
// disconnect archive snapshot, explicit seeded conflict resolution with archived snapshots,
// S-15 member classification/role/sender/representative actions, panel-account creation from
// a member via C11B, three separate access planes, conflict member blocked, observation/leave
// grants nothing and leave never auto-revokes, restart persistence, no financial mutation,
// zero /api/** interception, no secrets/DOM leaks, audit evidence, dark/mobile/no overflow.
//
// No username/password, recovery codes, sessions or WebAuthn/Passkey are exercised or expected
// (deferred authentication redesign C11A/C11S/C11U1/C11U5).
//
// Fixture variant: support + accountant legacy staff + the C11U3 conflict seed (customers
// 31/32, pending legacy discoveries, persisted conflict for customer 21). Existing fixture and
// host bridge are reused unchanged.
//
// E2E-E07-1 existing static-key staff logins work unchanged; deferred auth scope not present.
// E2E-E07-2 passive observation → S-14 bind via existing approval → PG; second group rejected in
//            UI+API not persisted; disconnect revokes binding and archives snapshot, group returns
//            discovered; seeded conflict resolved explicitly with archived snapshots retained;
//            another group can be bound after the slot frees.
// E2E-E07-3 S-15 classification/role/sender/representative via existing approval; panel account
//            created from member via C11B; observation/leave grants nothing, leave never revokes;
//            conflict member blocked; app plane read-only; web panel plane shows effective staff.
// E2E-E07-4 restart persists bindings/member actions/archived groups/directory entries; existing
//            static keys and authorization unchanged; financial rows untouched.
// E2E-E07-5 zero /api/** interception, no secrets/DOM leaks, audit evidence, dark/mobile/no
//            overflow.
//
// Run:
//   GOLDSETTLE_TEST_PG=<disposable server> NODE_PATH=<playwright folder> \
//   CHROMIUM_PATH=<chrome/chromium> node tests/e2e-real/45-cross-access-planes.cjs
if (!process.env.GOLDSETTLE_REAL_E2E_SUPPORT) process.env.GOLDSETTLE_REAL_E2E_SUPPORT = '1';
if (!process.env.GOLDSETTLE_REAL_E2E_ACCOUNTANT) process.env.GOLDSETTLE_REAL_E2E_ACCOUNTANT = '1';
process.env.GOLDSETTLE_REAL_E2E_C11U3_CONFLICT = '1';

const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const h = require('./lib/harness.cjs');

const NAME = '45-cross-access-planes';
const Z = '\u200c';
const FA1 = '\u06F1';
const FA2 = '\u06F2';

// Existing login / static-key copy.
const LOGIN_TITLE = 'ورود به پنل';
const LOGIN_LABEL = 'کلید دسترسی پنل';
const LOGIN_BUTTON = 'ورود';
const WRONG_ERROR = 'کلید دسترسی پنل معتبر نیست.';
const WRONG_TOKEN = 'z'.repeat(64);
const STAFF_TITLE = 'کاربران و دسترسی پنل';
const SUPPORT_MESSAGE = 'نقش پشتیبان به صفحه‌های پنل دسترسی ندارد.';

// S-14 copy (same strings as web/src/main.jsx and the server conflict messages).
const RAIL_LINK = `اتصال گروه${Z}ها`;
const PAGE_HEADING = `گروه${Z}ها و اتصال مشتری`;
const CONNECTED_TITLE = `گروه${Z}های متصل`;
const DISCOVERED_TITLE = `گروه${Z}های شناسایی${Z}شده (بدون اتصال)`;
const CONFLICT_TITLE = 'تعارض اتصال گروه';
const PENDING_TITLE = `درخواست${Z}های اتصال قدیمی`;
const KEEP_NONE_OPTION = `هیچ${Z}کدام — همه بایگانی شود`;
const REVOKE_LABEL = `اتصال${Z}های لغوشونده`;
const ARCHIVE_LABEL = `رکوردهای بایگانی${Z}شونده`;
const S14_COPY = `هر مشتری فقط یک گروه متصل فعال دارد؛ هر گروه فقط به یک مشتری متصل می${Z}شود.`;
const ACTIVE_EXISTS = 'این مشتری در حال حاضر یک گروه متصل فعال دارد؛ ابتدا اتصال گروه فعلی را قطع کنید.';
const CONFLICT_EXISTS = `برای این مشتری تعارض اتصال گروه حل${Z}نشده وجود دارد؛ ابتدا تعارض را رفع کنید.`;
const CONFLICT_CHANGED = `نسخهٔ تعارض تغییر کرده است؛ فهرست تعارض${Z}ها را دوباره بخوانید.`;
const BOUND_NOTICE = 'گروه به مشتری متصل شد.';
const DISCONNECTED_NOTICE = 'اتصال گروه لغو و رکورد آن بایگانی شد.';
const CONFLICT_RESOLVED_NOTICE = 'تعارض اتصال گروه رفع شد.';
const DISCOVERED_EMPTY = `گروه شناسایی${Z}نشده${Z}ای در انتظار اتصال نیست.`;
const BOT_PRESENT = 'ربات در گروه حاضر است';
const BACK_TO_LIST = `بازگشت به فهرست گروه${Z}ها`;
const MEMBER_ROW_ACTION = 'اعضای گروه و دسترسی';

// S-15 copy.
const LEGEND_TITLE = 'سه سطح دسترسی جدا از هم';
const LEGEND_NOTE = `عضویت یا مشاهده در گروه هیچ دسترسی ایجاد نمی${Z}کند؛ هر دسترسی فقط با اقدام صریح مالک و تأیید مستقل در پنل اعطا یا لغو می${Z}شود.`;
const ACCESS_NOTE = 'هیچ سطحی از سطح دیگری مجوز نمی‌گیرد.';
const CONFLICT_MESSAGE = 'این عضو هم‌زمان در بیش از یک هویت ثبت شده است؛ تا رفع تعارض، دسترسی جدید اعطا نمی‌شود.';
const API_CONFLICT_MESSAGE = 'تعارض هویت؛ ابتدا یکی از هویت‌ها را رفع کنید.';
const PLANE_LABELS = ['دسترسی گروه تلگرام', 'دسترسی پنل وب', 'دسترسی اپ مشتری'];
const PLANE_TEXTS = [
  'نقش گروهی و اجازهٔ فرستنده؛ فقط در همان گروه متصل اثر دارد.',
  'حساب کاربر پنل با کلید دسترسی ۶۴ کاراکتری؛ نقش و دامنهٔ پنل.',
  'حساب شبیه‌سازی‌شدهٔ مشتری؛ جدا از گروه و پنل.'
];
const HEADERS = ['عضو', 'شناسهٔ عددی', 'وضعیت', 'نوع عضو', 'آخرین مشاهده', 'نقش فعلی', 'دسترسی فرستنده', 'اتصال مشتری', 'عملیات'];
const ACCESS_DIALOG_NAME = 'سه سطح دسترسی عضو';
const STAFF_DIALOG_NAME = 'ایجاد/اتصال حساب پنل';
const BELL_LABEL = 'اعلان‌های عضویت';
const POPOVER_LABEL = 'اعلان‌های عضویت';
const CREDENTIAL_FIELDS = ['نام کاربری', 'گذرواژه', 'رمز عبور', 'پسکی', 'passkey', 'WebAuthn'];
const APP_READONLY_TEXT = 'اپ مشتری برای این مشتری فعال نیست';

// Synthetic group identities (disjoint from every other script's fixture chat ids).
const GROUP_A = '-1451';
const GROUP_A_TITLE = 'گروه کشف سه‌سطحی یک';
const GROUP_B = '-1452';
const GROUP_B_TITLE = 'گروه کشف سه‌سطحی دو';
const CONFLICT_A = '-1402';
const CONFLICT_A_TITLE = 'گروه تعارض یک';
const CONFLICT_B = '-1403';
const CONFLICT_B_TITLE = 'گروه تعارض دو';
const GROUP_TITLE = 'گروه آزمایشی مصنوعی';
const CHAT_12 = '-1201';
const CUSTOMER_12_NAME = 'مشتری آزمایشی اپ';
const CUSTOMER_21_NAME = 'بهرام نادری';
const CUSTOMER_31_NAME = 'شرکت آزمایشی سوم';
const CUSTOMER_32_NAME = 'شرکت آزمایشی چهارم';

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

function countApi(panel, method, apiPath, status) {
  return panel.api.filter(entry => entry.method === method && entry.path === apiPath &&
    (status === undefined || entry.status === status)).length;
}

function trackCalls(page, paths) {
  const wanted = new Set(paths);
  const requests = [];
  const responses = [];
  page.on('request', request => {
    const url = new URL(request.url());
    if (!wanted.has(url.pathname)) return;
    requests.push({
      method: request.method(),
      path: url.pathname,
      search: url.search,
      approval: request.headers()['x-goldsettle-approval'] || null,
      postData: request.postData()
    });
  });
  page.on('response', response => {
    const url = new URL(response.url());
    if (!wanted.has(url.pathname)) return;
    const entry = {
      method: response.request().method(),
      path: url.pathname,
      status: response.status(),
      body: null
    };
    responses.push(entry);
    response.json().then(body => { entry.body = body; }).catch(() => { entry.body = null; });
  });
  return { requests, responses };
}

const pathRequests = (track, apiPath, method) => track.requests.filter(entry =>
  entry.path === apiPath && (method === undefined || entry.method === method));
const pathResponses = (track, apiPath, method) => track.responses.filter(entry =>
  entry.path === apiPath && (method === undefined || entry.method === method));

// Completes a panel-sensitive POST through the real independent Telegram approval (Node path,
// not browser): first call without approval header -> 403 approvalRequired, synthetic private
// /approve message from the actor via the test-only control path, identical retry with header.
async function approveAndPost(baseUrl, apiPath, body, token, actorId) {
  const first = await h.apiRequest(baseUrl, apiPath, { token, body });
  if (first.status !== 403 || !first.json?.approvalRequired) return { first, approval: null, retry: first };
  const approval = first.json.approval;
  const control = await fetch(baseUrl + '/__test/telegram/approve', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ command: approval.command, userId: actorId })
  });
  assert.equal(control.status, 204, `synthetic Telegram approval accepted (${control.status})`);
  const retry = await h.apiRequest(baseUrl, apiPath, {
    token, body, headers: { 'X-GoldSettle-Approval': approval.id }
  });
  return { first, approval, retry };
}

async function groupMember(baseUrl, chatId, title, status = 'member') {
  const response = await fetch(baseUrl + '/__test/telegram/group-member', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ chatId: Number(chatId), title, status })
  });
  assert.equal(response.status, 204, `synthetic group member update for ${chatId} accepted (${response.status})`);
}

async function pilotSummary(baseUrl) {
  const response = await fetch(baseUrl + '/__test/pilot/summary');
  assert.equal(response.status, 200, 'test-only pilot summary readable');
  return response.json();
}

async function inventory(baseUrl, token) {
  const response = await h.apiRequest(baseUrl, '/api/groups/inventory', { token });
  assert.equal(response.status, 200, `GET /api/groups/inventory (${response.status})`);
  return response.json;
}

async function waitInventory(baseUrl, token, predicate, label, timeout = 30000) {
  let last = null;
  await waitFor(async () => {
    const value = await inventory(baseUrl, token);
    last = value;
    return predicate(value);
  }, label, timeout);
  return last;
}

function assertNoCredentialText(text, label) {
  assert.ok(!/[0-9a-f]{64}/i.test(text), `${label}: 64-hex credential/hash leaked into DOM text`);
  for (const word of CREDENTIAL_FIELDS) {
    assert.ok(!text.toLowerCase().includes(word.toLowerCase()), `${label}: unexpected credential field text «${word}»`);
  }
  for (const word of ['tokenSha256', 'accessKey', 'recoveryCode', 'username', 'password']) {
    assert.ok(!text.toLowerCase().includes(word.toLowerCase()), `${label}: unexpected credential word «${word}»`);
  }
}

// Asserts a JSON value carries no 64-hex key/hash and no credential fields (unless dryRun
// explicitly allows an expected conflict-version digest in the inventory read model).
function assertNoSecretInJson(value, label, options = {}) {
  const text = JSON.stringify(value);
  if (!options.allowConflictDigest) {
    assert.ok(!/[0-9a-f]{64}/i.test(text), `${label}: must not expose a 64-hex key or hash`);
  }
  const pattern = options.staffList
    ? /tokenSha256|"accessKey"\s*:|"hash"\s*:|"password"\s*:|"passkey"\s*:|recoveryCode|"username"\s*:/i
    : /tokenSha256|"accessKey"\s*:|"hash"\s*:|"password"\s*:|"passkey"\s*:|recoveryCode/i;
  assert.ok(!pattern.test(text), `${label}: must not expose credential fields`);
}

function assertNoRawKey(value, key, label) {
  const text = typeof value === 'string' ? value : JSON.stringify(value);
  assert.equal(text.includes(key), false, `${label} must not contain the raw access key`);
}

const connectedRow = (page, chatId) => page.locator(`.groups-connected tbody tr[data-chat-id="${chatId}"]`);
const discoveredRow = (page, chatId) => page.locator(`.groups-discovered tbody tr[data-chat-id="${chatId}"]`);
const conflictCard = (page, code) => page.locator(`.groups-conflicts .conflict-card[data-customer-code="${code}"]`);

function rowFor(page, name) {
  return page.locator('.member-panel table.r-table tbody tr').filter({ hasText: name });
}
const typeCell = (page, name) => rowFor(page, name).locator('td[data-l="نوع عضو"]');

async function waitRows(page, count, label) {
  await waitFor(async () => (await page.locator('.member-panel table.r-table tbody tr').count()) === count, label);
}

async function optionsOf(select) {
  return select.locator('option').evaluateAll(nodes => nodes.map(node => ({
    value: node.value, text: node.textContent.trim(), disabled: node.disabled
  })));
}

async function selectGroups(page) {
  await page.locator('.rail-link').filter({ hasText: RAIL_LINK }).click();
  await page.locator('.groups-screen[data-inventory="ready"]').waitFor();
}

async function openMemberView(page, chatId, title) {
  await connectedRow(page, chatId).getByRole('button', { name: MEMBER_ROW_ACTION, exact: true }).click();
  await page.getByRole('heading', { name: `اعضای مشاهده‌شده · ${title}`, exact: true }).waitFor();
}

async function backToList(page) {
  await page.getByRole('button', { name: BACK_TO_LIST, exact: true }).click();
  await page.locator('.groups-connected').waitFor();
}

async function loginPanel(page, baseUrl, token, expectedHeading) {
  await page.goto(baseUrl + '/');
  await h.waitForLogin(page);
  await h.login(page, token);
  if (expectedHeading) {
    await page.getByRole('heading', { name: expectedHeading.name, level: expectedHeading.level, exact: true }).waitFor();
  }
}

async function ownerLoginPanel(panel, token, baseUrl) {
  const page = panel.page;
  await page.goto(baseUrl + '/');
  await h.waitForLogin(page);
  await h.login(page, token);
  await page.getByRole('heading', { name: 'صف پیام‌ها', level: 2, exact: true }).waitFor();
  await page.locator('.rail-link').filter({ hasText: RAIL_LINK }).waitFor();
  await waitFor(() => countApi(panel, 'GET', '/api/state', 200) > 0, 'owner /api/state load');
}

function memberById(members, id) {
  return members.items.find(item => item.userId === id);
}

async function apiMember(baseUrl, token, groupId, userId) {
  const response = await h.apiRequest(baseUrl, `/api/groups/${groupId}/members?search=${userId}`, { token });
  assert.equal(response.status, 200, `members lookup for ${userId}`);
  const item = memberById(response.json, userId);
  assert.ok(item, `member ${userId} listed`);
  return item;
}

async function waitApiMember(baseUrl, token, groupId, userId, predicate, label) {
  let last = null;
  await waitFor(async () => {
    const response = await h.apiRequest(baseUrl, `/api/groups/${groupId}/members?search=${userId}`, { token });
    if (response.status !== 200) return false;
    last = memberById(response.json, userId) || null;
    return !!last && predicate(last);
  }, label);
  return last;
}

async function openAccessDialog(page, name) {
  await rowFor(page, name).getByRole('button', { name: 'نمایش سه سطح دسترسی', exact: true }).click();
  const dialog = page.getByRole('dialog', { name: ACCESS_DIALOG_NAME, exact: true });
  await dialog.waitFor();
  await waitFor(async () => (await dialog.locator('article.member-access-card').count()) === 3, 'three access cards');
  return dialog;
}

async function closeAccessDialog(page, dialog) {
  await dialog.getByRole('button', { name: 'بستن', exact: true }).click();
  await waitFor(async () => (await page.getByRole('dialog', { name: ACCESS_DIALOG_NAME, exact: true }).count()) === 0, 'access dialog closed');
}

(async () => {
  let env;
  let host;
  let browser;
  let ownerPanel;
  let wrongPanel;
  let afterOwner;
  let managerKeyPanel;
  let operatorPanel;
  let ownerTrack;
  let ownerDialogs;
  let managerKey = null;
  let configPath = null;
  let configShaBefore = null;
  let conflictVersion = null;
  const panels = [];
  const consoleTexts = [];
  const dialogs = [];
  const record = { scenario: 'E2E-E07-1..5', task: 'E07', steps: [], screenshots: [] };
  const shotsDir = path.join(os.tmpdir(), 'gs-e07-shots');
  const accessPath = id => `/api/groups/${CHAT_12}/members/${id}/access`;

  const attachConsole = panel => {
    panel.page.on('console', message => consoleTexts.push(message.text()));
  };

  const attachApprovalDialogs = page => {
    page.on('dialog', async dialog => {
      if (dialog.type() !== 'prompt') {
        dialogs.push({ type: dialog.type(), message: dialog.message(), controlOk: true, retryPrompt: false });
        await dialog.accept().catch(() => {});
        return;
      }
      const command = dialog.defaultValue();
      const message = dialog.message();
      const alreadyApproved = dialogs.some(entry => entry.command === command && entry.controlOk);
      let controlOk = true;
      let controlStatus = 204;
      if (!alreadyApproved) {
        const response = await fetch(env.baseUrl + '/__test/telegram/approve', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ command, userId: env.manifest.ownerId })
        }).catch(() => ({ ok: false, status: 0 }));
        controlStatus = response.status;
        controlOk = response.ok;
        dialogs.push({ type: 'prompt', message, command, controlOk, controlStatus, retryPrompt: false });
        if (!controlOk) { await dialog.dismiss().catch(() => {}); return; }
      } else {
        dialogs.push({ type: 'prompt', message, command, controlOk: true, controlStatus: 204, retryPrompt: true });
      }
      await dialog.accept().catch(() => {});
    });
  };

  const baseline = {};
  try {
    env = await h.createEnvironment();
    browser = await h.launch();
    const manifest = env.manifest;
    const ownerToken = manifest.ownerToken;
    const operatorToken = manifest.operatorToken;
    const managerToken = manifest.managerToken;
    const accountantToken = manifest.accountantToken;
    const supportToken = manifest.supportToken;
    assert.ok(accountantToken && supportToken, 'fixture seeds optional synthetic Support and Accountant legacy staff');
    assert.equal(manifest.c11u3, true, 'C11U3 conflict fixture variant enabled');
    const ownerId = manifest.ownerId;
    const groupId = manifest.groupChatId;
    const profile12 = manifest.customerProfileId;
    const profile21 = manifest.customerLinkProfileId;
    const profile31 = manifest.c11u3Profiles.customer31;
    const profile32 = manifest.c11u3Profiles.customer32;
    const legacyIds = ['101', '102', '103', String(manifest.supportId), String(manifest.accountantId)];
    const memberIds = [manifest.observedMemberId, manifest.leftMemberId, manifest.customerLinkMemberId,
      manifest.representativeCandidateId, manifest.rowRoleMemberId].map(String);
    record.fixture = {
      panelPort: manifest.panelPort,
      database: manifest.database,
      support: Boolean(manifest.supportToken),
      accountant: Boolean(manifest.accountantToken),
      c11u3: manifest.c11u3,
      stageSourceSha256: manifest.stageSourceSha256
    };

    await step('static-zero-api-interception', async () => {
      const hits = h.scanForApiRouteInterception();
      assert.deepEqual(hits, [], `tests/e2e-real must not register page.route for /api/: ${hits.join('; ')}`);
      record.staticInterceptionHits = hits.length;
    });

    await step('start-real-host-against-disposable-postgresql', async () => {
      host = await h.startPolicyHost(env);
      assert.equal(host.ready, true);
      assert.equal(host.port, env.port, 'host relay listens on the fixture loopback port');
      assert.ok(fs.existsSync(path.join(manifest.dataPath, 'store.postgres')), 'PostgreSQL activation marker missing');
      configPath = manifest.configPath;
      configShaBefore = crypto.createHash('sha256').update(fs.readFileSync(configPath)).digest('hex');

      const ownerState = await h.apiRequest(host.baseUrl, '/api/state', { token: ownerToken });
      assert.equal(ownerState.status, 200, `owner token must reach the real API (${ownerState.status})`);
      assert.equal(ownerState.json.role, 'owner');
      assert.equal(ownerState.json.state.groups.find(g => g.chatId === groupId).title, GROUP_TITLE);
      const snapshot = ownerState.json.state;
      baseline.orders = snapshot.orders.length;
      baseline.entries = snapshot.entries.length;
      baseline.messages = snapshot.messages.length;
      baseline.receiveRequests = snapshot.receiveRequests.length;
      baseline.groups = snapshot.groups.length;
      baseline.bindings = snapshot.bindings.length;
      baseline.activityKinds = [...new Set((snapshot.activity ?? []).map(item => String(item.kind)))].sort();

      const staff = await h.apiRequest(host.baseUrl, '/api/staff', { token: ownerToken });
      assert.equal(staff.status, 200);
      assert.deepEqual(staff.json.items.map(item => item.telegramUserId).sort(), [...legacyIds].sort());
      for (const item of staff.json.items) {
        assert.equal(item.source, 'legacy-config');
        assert.equal(item.active, true);
        assert.equal(item.hasAccessKey, true);
        assert.equal(item.version, 0);
      }
      assertNoSecretInJson(staff.json, 'GET /api/staff baseline', { staffList: true });

      const inv0 = await inventory(host.baseUrl, ownerToken);
      assert.equal(inv0.botUsername, 'synthetic_bot');
      assert.deepEqual(inv0.connected.map(row => `${row.customerCode}:${row.chatId}:${row.bindingVersion}`),
        ['12:-1201:1', '21:-1403:2'], 'connected keeps at most one row per customer (seeded conflict customer 21)');
      assert.equal(inv0.connected.find(row => row.customerCode === '12').title, GROUP_TITLE);
      assert.equal(inv0.connected.find(row => row.customerCode === '12').observedMembers, 10,
        'five synthetic member observations plus five legacy-config staff observations');
      assert.deepEqual(inv0.discovered.map(row => row.chatId), [], 'no discovered chat at baseline (empty state)');
      assert.deepEqual(inv0.conflicts.map(entry => [entry.customerCode, entry.type]),
        [['21', 'multi_active_bindings'], ['21', 'multiple_group_rows']]);
      conflictVersion = inv0.conflicts[0].conflictVersion;
      assert.match(conflictVersion, /^[0-9A-F]{64}$/, 'conflict version is a SHA-256 hex digest');
      for (const entry of inv0.conflicts) {
        assert.equal(entry.conflictVersion, conflictVersion);
        assert.equal(entry.customerName, CUSTOMER_21_NAME);
        assert.equal(entry.blocksNewBinding, true);
        assert.deepEqual(entry.activeBindings.map(b => [b.chatId, b.version, b.title]),
          [[CONFLICT_B, 2, CONFLICT_B_TITLE], [CONFLICT_A, 1, CONFLICT_A_TITLE]]);
        assert.deepEqual(entry.groupRows.map(r => [r.chatId, r.title, r.memberCount, r.bound]),
          [[CONFLICT_B, CONFLICT_B_TITLE, 2, true], [CONFLICT_A, CONFLICT_A_TITLE, 2, true]]);
      }
      assert.equal(inv0.pendingChallenges.length, 3, 'three observed legacy discovery challenges seeded');
      assertNoSecretInJson(inv0, 'GET /api/groups/inventory baseline', { allowConflictDigest: true });

      const summary0 = await pilotSummary(host.baseUrl);
      assert.deepEqual(summary0.archivedGroups, [], 'no archived group snapshot at baseline');
      assert.deepEqual(summary0.bindings.filter(b => !b.revoked).map(b => `${b.chatId}:${b.customer}:${b.version}`).sort(),
        ['-1201:12:1', '-1402:21:1', '-1403:21:2']);
      assert.ok(summary0.telegramSentChats.every(id => id === String(ownerId)), 'no group Telegram outbound at baseline');

      const kimiaCalls = await fetch(host.baseUrl + '/__test/kimia/calls');
      assert.equal(kimiaCalls.status, 200);
      assert.deepEqual((await kimiaCalls.json()).calls, [], 'no mock Kimia financial operation at baseline');

      record.baseline = {
        orders: baseline.orders,
        entries: baseline.entries,
        messages: baseline.messages,
        receiveRequests: baseline.receiveRequests,
        groups: baseline.groups,
        bindings: baseline.bindings,
        connected: inv0.connected.length,
        conflicts: inv0.conflicts.length,
        pendingChallenges: inv0.pendingChallenges.length
      };
    });

    let wrongPanelFailed401 = 0;
    await step('e2e-e07-1-existing-static-key-staff-logins-deferred-auth-absent', async () => {
      // Invalid/expired static key: existing inline error state, no shell/data.
      wrongPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(wrongPanel);
      attachConsole(wrongPanel);
      const wp = wrongPanel.page;
      await wp.goto(env.baseUrl + '/');
      await h.waitForLogin(wp);
      await wp.getByRole('heading', { name: LOGIN_TITLE, level: 1, exact: true }).waitFor();
      const loginText = await wp.locator('.login-card').innerText();
      assert.equal(await wp.locator('.login-card input').count(), 1, 'login offers only the single access-key field');
      assert.equal(await wp.locator('#panel-token').getAttribute('type'), 'password', 'access-key field stays masked');
      for (const word of CREDENTIAL_FIELDS) {
        assert.ok(!loginText.includes(word), `login screen has no deferred-auth field «${word}»`);
      }
      await wp.getByLabel(LOGIN_LABEL, { exact: true }).fill(WRONG_TOKEN);
      await wp.getByRole('button', { name: LOGIN_BUTTON, exact: true }).click();
      const alert = wp.locator('.login-card .error[role="alert"]');
      await alert.waitFor({ state: 'visible' });
      assert.equal((await alert.textContent()).trim(), WRONG_ERROR, 'invalid/expired access key shows the existing inline error');
      assert.equal(await wp.locator('.rail-shell').count(), 0, 'no shell after invalid key');
      assert.equal(await wp.locator('table').count(), 0, 'no data table after invalid key');
      wrongPanelFailed401 = wrongPanel.failedResponses.filter(entry => entry.method === 'GET' &&
        entry.path === '/api/state' && entry.status === 401 && entry.hasAuth).length;
      assert.ok(wrongPanelFailed401 >= 1, 'wrong static key reached the real API and got 401');
      await wrongPanel.context.close();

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
        const outcome = await h.apiRequest(host.baseUrl, apiPath, { token: ownerToken, method, body: method === 'POST' ? {} : undefined });
        assert.equal(outcome.status, 404, `deferred auth route ${method} ${apiPath} must not exist`);
      }

      // Owner static-key login (existing 64-char Bearer key) reaches the owner rail shell.
      ownerPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(ownerPanel);
      attachConsole(ownerPanel);
      ownerDialogs = attachApprovalDialogs(ownerPanel.page);
      ownerTrack = trackCalls(ownerPanel.page, [
        '/api/groups/inventory',
        '/api/customers',
        `/api/groups/${GROUP_A}/binding`,
        `/api/groups/${GROUP_B}/binding`,
        `/api/groups/${CONFLICT_A}/binding`,
        '/api/binding/revoke',
        '/api/groups/conflicts/21/resolve',
        '/api/customer-sender',
        `/api/groups/${groupId}/members/${manifest.observedMemberId}/role`,
        `/api/groups/${groupId}/members/${manifest.representativeCandidateId}/representative`,
        `/api/groups/${groupId}/members/${manifest.representativeCandidateId}/representative-access`,
        `/api/groups/${groupId}/members/${manifest.customerLinkMemberId}/customer-link`,
        `/api/groups/${groupId}/members/${manifest.customerLinkMemberId}/representative`,
        '/api/staff',
        accessPath(manifest.ownerId), accessPath(manifest.operatorId), accessPath(manifest.managerId),
        accessPath(String(manifest.supportId)), accessPath(String(manifest.accountantId)),
        accessPath(manifest.observedMemberId), accessPath(manifest.representativeCandidateId),
        accessPath(manifest.customerLinkMemberId), accessPath(manifest.rowRoleMemberId)
      ]);
      await ownerLoginPanel(ownerPanel, ownerToken, env.baseUrl);
      const page = ownerPanel.page;
      assert.equal((await page.locator('.role-chip').first().textContent()).trim(), 'مالک');
      assert.equal(await page.locator('.rail-link').filter({ hasText: RAIL_LINK }).count(), 1, 'owner reaches S-14');
      assert.equal(await page.locator('.rail-link').filter({ hasText: STAFF_TITLE }).count(), 1, 'owner reaches S-16');
      const ownerState = await h.apiRequest(host.baseUrl, '/api/state', { token: ownerToken });
      assert.equal(ownerState.status, 200);
      assert.equal(ownerState.json.role, 'owner');

      // Configured static-key staff logins: operator, accountant, manager, support.
      const roleChecks = [
        ['operator', operatorToken, 'shell'],
        ['accountant', accountantToken, 'shell'],
        ['manager', managerToken, 'manager'],
        ['support', supportToken, 'support']
      ];
      const observedRoles = [];
      for (const [role, token, shape] of roleChecks) {
        const panel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
        panels.push(panel);
        attachConsole(panel);
        const rolePage = panel.page;
        await rolePage.goto(env.baseUrl + '/');
        await h.waitForLogin(rolePage);
        await h.login(rolePage, token);
        if (shape === 'manager') {
          await rolePage.getByRole('heading', { name: 'داشبورد تسویه', level: 2, exact: true }).waitFor();
          assert.equal(await rolePage.locator('.rail-shell').count(), 0, 'manager keeps the plain dashboard shell');
        } else if (shape === 'support') {
          await rolePage.locator('.access-card').waitFor();
          assert.equal((await rolePage.locator('.access-card .error').textContent()).trim(), SUPPORT_MESSAGE,
            'support sees the existing non-access state');
          assert.equal(await rolePage.locator('.rail-link').count(), 0, 'support has no panel tabs');
          assert.equal(await rolePage.locator('.access-card form').count(), 0, 'support card has no form');
        } else {
          await rolePage.getByRole('heading', { name: 'صف پیام‌ها', level: 2, exact: true }).waitFor();
          assert.equal(await rolePage.locator('.rail-shell').count(), 1, `${role} reaches the rail shell`);
          assert.ok(await rolePage.locator('.rail-link').count() > 0, `${role} has its existing panel tabs`);
        }
        assert.equal(await rolePage.locator('.rail-link').filter({ hasText: RAIL_LINK }).count(), 0, `${role} has no groups nav`);
        assert.equal(await rolePage.locator('.rail-link').filter({ hasText: STAFF_TITLE }).count(), 0, `${role} has no staff nav`);
        const roleBody = await rolePage.locator('body').innerText();
        assert.equal(roleBody.includes(STAFF_TITLE), false, `${role} body mentions no staff screen`);
        assert.equal(roleBody.includes(PAGE_HEADING), false, `${role} body mentions no groups screen`);
        const probe = await h.apiRequest(host.baseUrl, '/api/state', { token });
        assert.equal(probe.status, 200, `${role} static key works unchanged`);
        assert.equal(probe.json.role, role);
        if (role === 'manager') {
          assert.equal(probe.json.state, undefined, 'manager state is the existing reduced scoped view');
          assert.equal((await h.apiRequest(host.baseUrl, '/api/dashboard?customer=12', { token })).status, 200);
          assert.equal((await h.apiRequest(host.baseUrl, '/api/dashboard?customer=21', { token })).status, 403);
        }
        for (const apiPath of ['/api/staff', '/api/groups/inventory', '/api/groups/conflicts']) {
          const denied = await h.apiRequest(host.baseUrl, apiPath, { token });
          assert.equal(denied.status, 403, `${role} GET ${apiPath} is denied (${denied.status})`);
        }
        await panel.context.close();
        observedRoles.push(role);
      }
      record.e07_1 = {
        wrongKeyError: WRONG_ERROR,
        wrongKey401: wrongPanelFailed401,
        deferredRoutes404: 7,
        roles: ['owner', ...observedRoles],
        staticKeysUnchanged: true
      };
    });

    await step('e2e-e07-2a-passive-observation-empty-state-and-bind-via-approval', async () => {
      const page = ownerPanel.page;
      // Loading state via real CDP request latency (no interception, no mocked responses).
      const cdp = await ownerPanel.context.newCDPSession(page);
      await cdp.send('Network.enable');
      await cdp.send('Network.emulateNetworkConditions', {
        offline: false, latency: 600, downloadThroughput: -1, uploadThroughput: -1
      });
      await page.locator('.rail-link').filter({ hasText: RAIL_LINK }).click();
      await page.locator('.groups-screen').waitFor();
      await page.getByText('در حال خواندن گروه‌ها…', { exact: true }).waitFor({ timeout: 5000 });
      await page.locator('.groups-screen[data-inventory="ready"]').waitFor({ timeout: 20000 });
      await cdp.send('Network.emulateNetworkConditions', {
        offline: false, latency: 0, downloadThroughput: -1, uploadThroughput: -1
      });
      assert.equal(await page.getByText('در حال خواندن گروه‌ها…', { exact: true }).count(), 0, 'groups loading state clears on ready');
      record.loadingObserved = true;

      const screen = page.locator('.groups-screen');
      assert.equal((await screen.locator('.page-head h1').innerText()).trim(), PAGE_HEADING);
      assert.equal((await screen.locator('.page-head .pill').innerText()).trim(), 'ربات: @synthetic_bot');
      assert.ok((await screen.locator('.note').allTextContents()).some(text => text.includes(S14_COPY)),
        'single-active rule copy is shown');
      assert.equal((await screen.locator('.groups-connected h2').innerText()).trim(), CONNECTED_TITLE);
      await connectedRow(page, CHAT_12).waitFor();
      await connectedRow(page, CONFLICT_B).waitFor();
      const row12Text = await connectedRow(page, CHAT_12).innerText();
      for (const text of [CUSTOMER_12_NAME, GROUP_TITLE, CHAT_12, FA1, '۱۰']) {
        assert.ok(row12Text.includes(text), `connected row 12 shows «${text}»: ${row12Text}`);
      }
      assert.ok((await screen.locator('.groups-discovered').innerText()).includes(DISCOVERED_EMPTY),
        'discovered panel shows the empty state before passive observation');
      assert.equal((await screen.locator('.groups-discovered h2').innerText()).trim(), DISCOVERED_TITLE);
      assert.equal((await screen.locator('.groups-pending h2').innerText()).trim(), PENDING_TITLE);
      assert.equal(await screen.locator('.groups-pending tbody tr').count(), 3, 'three legacy pending rows');
      const card21 = conflictCard(page, '21');
      await card21.waitFor();
      assert.ok((await card21.innerText()).includes(CONFLICT_B_TITLE));
      assert.ok(!(await card21.innerText()).includes(conflictVersion), 'the conflict version digest is not rendered in the DOM');

      // Passive my_chat_member observation of two new groups (no roles/access are granted).
      await groupMember(host.baseUrl, GROUP_A, GROUP_A_TITLE, 'member');
      await groupMember(host.baseUrl, GROUP_B, GROUP_B_TITLE, 'member');
      const invPassive = await waitInventory(host.baseUrl, ownerToken,
        value => value.discovered.some(row => row.chatId === GROUP_A) && value.discovered.some(row => row.chatId === GROUP_B),
        'passive my_chat_member updates appear as discovered groups');
      for (const chatId of [GROUP_A, GROUP_B]) {
        const row = invPassive.discovered.find(item => item.chatId === chatId);
        assert.equal(row.source, 'my_chat_member', 'discovered source is the real my_chat_member update');
        assert.equal(row.currentlyMember, true);
        assert.equal(row.type, 'supergroup');
      }
      assert.equal(invPassive.discovered.find(row => row.chatId === GROUP_A).title, GROUP_A_TITLE);
      assert.equal(invPassive.discovered.find(row => row.chatId === GROUP_B).title, GROUP_B_TITLE);
      // Observation grants nothing and materializes no member/sender data for unconnected chats.
      for (const chatId of [GROUP_A, GROUP_B]) {
        const memberProbe = await h.apiRequest(host.baseUrl, `/api/groups/${chatId}/members`, { token: ownerToken });
        assert.equal(memberProbe.status, 403, `unconnected chat ${chatId} exposes no member data (${memberProbe.status})`);
      }
      const summaryObserved = await pilotSummary(host.baseUrl);
      assert.ok(summaryObserved.observedChats.some(item => item.chatId === GROUP_A));
      assert.ok(summaryObserved.observedChats.some(item => item.chatId === GROUP_B));
      assert.ok(!summaryObserved.groups.some(group => group.chatId === GROUP_A || group.chatId === GROUP_B));
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: ownerToken })).json.state.groups.length,
        baseline.groups, 'passive observation adds no group roles/membership rows');

      // Reload proves passive observations persisted in PostgreSQL before any UI action.
      await page.reload();
      await h.waitForLogin(page);
      await h.login(page, ownerToken);
      await page.locator('.rail-link').filter({ hasText: RAIL_LINK }).waitFor();
      await selectGroups(page);
      const rowA = discoveredRow(page, GROUP_A);
      await rowA.waitFor();
      await discoveredRow(page, GROUP_B).waitFor();
      assert.ok((await rowA.innerText()).includes(BOT_PRESENT));
      assert.ok((await rowA.innerText()).includes(GROUP_A_TITLE));
      const selectA = rowA.locator('select[name="bindCustomer"]');
      await selectA.locator(`option[value="${profile32}"]`).waitFor({ state: 'attached' });
      const opts = await optionsOf(selectA);
      assert.deepEqual(opts.map(option => option.value), ['', profile12, profile21, profile31, profile32],
        'select lists only active customers in API order');
      const optionOf = (list, value) => list.find(option => option.value === value);
      assert.equal(optionOf(opts, '').text, 'انتخاب مشتری…');
      assert.deepEqual(optionOf(opts, profile12), {
        value: profile12, disabled: true,
        text: `12 · ${CUSTOMER_12_NAME} — قبلاً متصل: ${GROUP_TITLE} (ابتدا قطع اتصال)`
      });
      assert.deepEqual(optionOf(opts, profile21), {
        value: profile21, disabled: true,
        text: `21 · ${CUSTOMER_21_NAME} — تعارض اتصال (ابتدا رفع تعارض)`
      });
      assert.deepEqual(optionOf(opts, profile31), { value: profile31, disabled: false, text: `31 · ${CUSTOMER_31_NAME}` });
      assert.deepEqual(optionOf(opts, profile32), { value: profile32, disabled: false, text: `32 · ${CUSTOMER_32_NAME}` });
      const bindButton = rowA.getByRole('button', { name: 'اتصال به مشتری', exact: true });
      assert.equal(await bindButton.isDisabled(), true, 'validation: bind button disabled before a customer is selected');
      await selectA.selectOption(profile31);
      assert.equal(await bindButton.isDisabled(), false, 'bind button enables after selecting a free active customer');

      // Bind GROUP_A to customer 31 through the existing independent Telegram approval prompt.
      const dialogsBeforeBind = dialogs.length;
      await bindButton.click();
      await waitInventory(host.baseUrl, ownerToken,
        value => value.connected.some(row => row.chatId === GROUP_A && row.customerCode === '31') &&
          !value.discovered.some(row => row.chatId === GROUP_A),
        'binding GROUP_A to customer 31 persisted in PostgreSQL');
      await page.getByText(BOUND_NOTICE, { exact: true }).waitFor();
      const bindDialog = dialogs.slice(dialogsBeforeBind).find(entry => !entry.retryPrompt);
      assert.ok(bindDialog, 'binding used the existing Telegram-based independent approval prompt');
      assert.equal(bindDialog.type, 'prompt');
      assert.ok(bindDialog.message.includes('اتصال گروه به مشتری'), `prompt names the action: ${bindDialog.message}`);
      assert.equal(bindDialog.controlOk, true);
      await discoveredRow(page, GROUP_A).waitFor({ state: 'detached' });
      await connectedRow(page, GROUP_A).waitFor();
      const boundRowText = await connectedRow(page, GROUP_A).innerText();
      for (const text of [CUSTOMER_31_NAME, GROUP_A_TITLE, GROUP_A]) {
        assert.ok(boundRowText.includes(text), `connected row shows «${text}»`);
      }
      const bindPath = `/api/groups/${GROUP_A}/binding`;
      const boundRequests = pathRequests(ownerTrack, bindPath, 'POST');
      assert.equal(boundRequests.length, 2, 'panelRequest sent the challenge request and the approved retry');
      assert.equal(boundRequests[0].approval, null);
      assert.ok(boundRequests[1].approval, 'retry carried X-GoldSettle-Approval');
      assert.deepEqual(JSON.parse(boundRequests[1].postData), { customerId: profile31 });
      assert.deepEqual(pathResponses(ownerTrack, bindPath, 'POST').map(entry => entry.status), [403, 200]);
      const afterBind = await inventory(host.baseUrl, ownerToken);
      const connected31 = afterBind.connected.find(row => row.customerCode === '31');
      assert.deepEqual({
        chatId: connected31.chatId, customerName: connected31.customerName, title: connected31.title,
        bindingVersion: connected31.bindingVersion, observedMembers: connected31.observedMembers, lastObservedAt: connected31.lastObservedAt
      }, {
        chatId: GROUP_A, customerName: CUSTOMER_31_NAME, title: GROUP_A_TITLE,
        bindingVersion: 1, observedMembers: 0, lastObservedAt: null
      });
      const summaryAfterBind = await pilotSummary(host.baseUrl);
      assert.deepEqual(summaryAfterBind.groups.find(group => group.chatId === GROUP_A),
        { chatId: GROUP_A, customer: '31', title: GROUP_A_TITLE });
      assert.equal(summaryAfterBind.bindings.find(binding => binding.chatId === GROUP_A).version, 1);
      record.e07_2a = {
        discovered: [GROUP_A, GROUP_B],
        bound: { chatId: GROUP_A, customer: '31', version: 1 },
        approvalPrompt: bindDialog.message
      };
    });

    await step('e2e-e07-2b-second-active-group-rejected-ui-and-api-not-persisted', async () => {
      const page = ownerPanel.page;
      const rowB = discoveredRow(page, GROUP_B);
      await rowB.waitFor();
      const selectB = rowB.locator('select[name="bindCustomer"]');
      await selectB.locator(`option[value="${profile32}"]`).waitFor({ state: 'attached' });
      const opts = await optionsOf(selectB);
      const optionOf = value => opts.find(option => option.value === value);
      assert.deepEqual(optionOf(profile12), {
        value: profile12, disabled: true,
        text: `12 · ${CUSTOMER_12_NAME} — قبلاً متصل: ${GROUP_TITLE} (ابتدا قطع اتصال)`
      }, 'connected customer 12 is disabled with the exact label');
      assert.deepEqual(optionOf(profile21), {
        value: profile21, disabled: true,
        text: `21 · ${CUSTOMER_21_NAME} — تعارض اتصال (ابتدا رفع تعارض)`
      }, 'conflicting customer 21 is disabled with the exact label');
      assert.deepEqual(optionOf(profile31), {
        value: profile31, disabled: true,
        text: `31 · ${CUSTOMER_31_NAME} — قبلاً متصل: ${GROUP_A_TITLE} (ابتدا قطع اتصال)`
      }, 'newly connected customer 31 is disabled with the exact label');
      assert.deepEqual(optionOf(profile32), { value: profile32, disabled: false, text: `32 · ${CUSTOMER_32_NAME}` });
      assert.ok((await page.locator('.groups-discovered').innerText()).includes(ACTIVE_EXISTS),
        'the active-group rule help is shown under the discovered table');
      const bindButton = rowB.getByRole('button', { name: 'اتصال به مشتری', exact: true });
      assert.equal(await bindButton.isDisabled(), true, 'validation: bind disabled without selection');
      await selectB.selectOption(profile32);
      assert.equal(await bindButton.isDisabled(), false);
      await selectB.selectOption('');
      assert.equal(await bindButton.isDisabled(), true, 'bind disables again when selection is cleared');

      // Real API rejects a second active group for the same customer and a conflicting customer.
      const summaryBefore = await pilotSummary(host.baseUrl);
      const second31 = await approveAndPost(host.baseUrl, `/api/groups/${GROUP_B}/binding`,
        { customerId: profile31 }, ownerToken, ownerId);
      assert.equal(second31.first.status, 403, 'second binding is challenged before any mutation');
      assert.equal(second31.first.json.approvalRequired, true);
      assert.equal(second31.first.json.approval.action, 'اتصال گروه به مشتری');
      assert.equal(second31.retry.status, 400, `second active group for customer 31 rejected (${second31.retry.status})`);
      assert.equal(second31.retry.json.error, ACTIVE_EXISTS);

      const second21 = await approveAndPost(host.baseUrl, `/api/groups/${GROUP_B}/binding`,
        { customerId: profile21 }, ownerToken, ownerId);
      assert.equal(second21.first.status, 403, 'conflicting customer binding is challenged first');
      assert.equal(second21.first.json.approval.action, 'اتصال گروه به مشتری');
      assert.equal(second21.retry.status, 409, `conflicting customer binding rejected (${second21.retry.status})`);
      assert.equal(second21.retry.json.error, CONFLICT_EXISTS);
      assert.equal(second21.retry.json.conflict.customerCode, '21');
      assert.equal(second21.retry.json.conflict.conflictVersion, conflictVersion);

      const invAfterReject = await inventory(host.baseUrl, ownerToken);
      assert.ok(invAfterReject.discovered.some(row => row.chatId === GROUP_B && row.currentlyMember === true),
        'the rejected chat stays discovered');
      assert.deepEqual(invAfterReject.connected.map(row => `${row.customerCode}:${row.chatId}`).sort(),
        ['12:-1201', '21:-1403', '31:-1451']);
      assert.equal(invAfterReject.conflicts.length, 2, 'the seeded conflict is unchanged');
      assert.equal(invAfterReject.connected.filter(row => row.customerCode === '31').length, 1,
        'still at most one active connected group per customer');
      const summaryAfterReject = await pilotSummary(host.baseUrl);
      assert.deepEqual(summaryAfterReject.bindings, summaryBefore.bindings, 'rejected attempts added no binding');
      assert.deepEqual(summaryAfterReject.groups, summaryBefore.groups, 'rejected attempts added no group row');
      record.e07_2b = {
        disabledLabels: [optionOf(profile12).text, optionOf(profile21).text, optionOf(profile31).text],
        secondGroup31: { status: second31.retry.status, error: second31.retry.json.error },
        conflict21: { status: second21.retry.status, error: second21.retry.json.error, customerCode: '21' }
      };
    });

    await step('e2e-e07-2c-disconnect-archives-snapshot-frees-slot-and-rebind', async () => {
      const page = ownerPanel.page;
      const rowA = connectedRow(page, GROUP_A);
      await rowA.waitFor();
      const dialogsBeforeDisconnect = dialogs.length;
      await rowA.getByRole('button', { name: 'قطع اتصال', exact: true }).click();
      await waitInventory(host.baseUrl, ownerToken,
        value => !value.connected.some(row => row.chatId === GROUP_A) &&
          value.discovered.some(row => row.chatId === GROUP_A && row.currentlyMember === true),
        'disconnect revokes the binding and returns the group to discovered');
      await page.getByText(DISCONNECTED_NOTICE, { exact: true }).waitFor();
      const disconnectDialog = dialogs.slice(dialogsBeforeDisconnect).find(entry => !entry.retryPrompt);
      assert.ok(disconnectDialog, 'disconnect used the existing Telegram-based independent approval prompt');
      assert.equal(disconnectDialog.type, 'prompt');
      assert.ok(disconnectDialog.message.includes('لغو اتصال گروه'), `prompt names the action: ${disconnectDialog.message}`);
      assert.equal(disconnectDialog.controlOk, true);
      const revokeRequests = pathRequests(ownerTrack, '/api/binding/revoke', 'POST');
      assert.equal(revokeRequests.length, 2, 'disconnect sent the challenge request and the approved retry');
      assert.equal(revokeRequests[0].approval, null);
      assert.ok(revokeRequests[1].approval);
      assert.deepEqual(JSON.parse(revokeRequests[1].postData), { chatId: Number(GROUP_A) });
      assert.deepEqual(pathResponses(ownerTrack, '/api/binding/revoke', 'POST').map(entry => entry.status), [403, 200]);
      await connectedRow(page, GROUP_A).waitFor({ state: 'detached' });
      const rowADiscovered = discoveredRow(page, GROUP_A);
      await rowADiscovered.waitFor();
      const discoveredText = await rowADiscovered.innerText();
      for (const text of [GROUP_A_TITLE, GROUP_A, BOT_PRESENT]) {
        assert.ok(discoveredText.includes(text), `disconnected chat is discovered with «${text}»`);
      }
      assert.ok((await page.locator('.groups-connected').innerText()).includes('قطع اتصال، پیوند سامانه را لغو و رکورد گروه را با حفظ کامل سابقه بایگانی می‌کند'));

      const summary1 = await pilotSummary(host.baseUrl);
      const archived = summary1.archivedGroups.find(entry => entry.chatId === GROUP_A);
      assert.ok(archived, 'disconnected group snapshot is archived');
      assert.equal(archived.customer, '31');
      assert.equal(archived.title, GROUP_A_TITLE);
      assert.equal(archived.reason, 'revoke');
      assert.equal(archived.archivedBy, String(ownerId));
      assert.deepEqual(archived.members, []);
      assert.deepEqual(archived.roles, {});
      assert.equal(summary1.bindings.find(entry => entry.chatId === GROUP_A).revoked, true, 'binding is revoked, not deleted');
      assert.ok(!summary1.groups.some(group => group.chatId === GROUP_A), 'no active group row remains');
      assert.ok(summary1.archivedGroups.some(entry => entry.chatId === GROUP_A), 'archive record retained (no channel record discarded)');
      assert.ok(summary1.telegramSentChats.every(id => id === String(ownerId)), 'disconnect sent no Telegram message to any group');

      // The freed customer 31 slot accepts another discovered group (GROUP_B).
      const rowB = discoveredRow(page, GROUP_B);
      const selectB = rowB.locator('select[name="bindCustomer"]');
      const opts = await optionsOf(selectB);
      const option31 = opts.find(option => option.value === profile31);
      assert.equal(option31.disabled, false, 'customer 31 selectable again after disconnect');
      assert.equal(option31.text, `31 · ${CUSTOMER_31_NAME}`);
      await selectB.selectOption(profile31);
      const dialogsBeforeRebind = dialogs.length;
      await rowB.getByRole('button', { name: 'اتصال به مشتری', exact: true }).click();
      await waitInventory(host.baseUrl, ownerToken,
        value => value.connected.some(row => row.chatId === GROUP_B && row.customerCode === '31'),
        'discovered GROUP_B bound to customer 31 after the slot was freed');
      await page.getByText(BOUND_NOTICE, { exact: true }).waitFor();
      const rebindDialog = dialogs.slice(dialogsBeforeRebind).find(entry => !entry.retryPrompt);
      assert.ok(rebindDialog && rebindDialog.controlOk && rebindDialog.message.includes('اتصال گروه به مشتری'));
      await discoveredRow(page, GROUP_B).waitFor({ state: 'detached' });
      await connectedRow(page, GROUP_B).waitFor();
      const summary2 = await pilotSummary(host.baseUrl);
      assert.deepEqual(summary2.groups.find(group => group.chatId === GROUP_B),
        { chatId: GROUP_B, customer: '31', title: GROUP_B_TITLE });
      const rebind = summary2.bindings.find(entry => entry.chatId === GROUP_B);
      assert.deepEqual({ customer: rebind.customer, version: rebind.version, revoked: rebind.revoked },
        { customer: '31', version: 1, revoked: false });
      assert.ok(summary2.archivedGroups.some(entry => entry.chatId === GROUP_A), 'archive snapshot retained after rebinding the slot');
      record.e07_2c = {
        disconnected: { chatId: GROUP_A, customer: '31', reason: archived.reason, archived: true },
        rebound: { chatId: GROUP_B, customer: '31', version: 1 }
      };
    });

    await step('e2e-e07-2d-seeded-conflict-resolved-explicitly-archived-and-rebound', async () => {
      const page = ownerPanel.page;
      const card21 = conflictCard(page, '21');
      await card21.waitFor();
      const cardText = await card21.innerText();
      for (const text of [
        `${CONFLICT_B_TITLE} · ${CONFLICT_B} · نسخهٔ ${FA2}`,
        `${CONFLICT_A_TITLE} · ${CONFLICT_A} · نسخهٔ ${FA1}`,
        `${CONFLICT_B_TITLE} · ${CONFLICT_B} · ${FA2} عضو · متصل`,
        `${CONFLICT_A_TITLE} · ${CONFLICT_A} · ${FA2} عضو · متصل`
      ]) {
        assert.ok(cardText.includes(text), `conflict card lists «${text}»`);
      }
      assert.ok(!cardText.includes(conflictVersion), 'conflict version digest not rendered in DOM');
      const keepSelect = card21.locator('select[name="conflictKeep"]');
      await keepSelect.locator(`option[value="${CONFLICT_B}"]`).waitFor({ state: 'attached' });
      const keepOptions = await optionsOf(keepSelect);
      assert.deepEqual(keepOptions.map(option => ({ value: option.value, text: option.text })), [
        { value: '', text: KEEP_NONE_OPTION },
        { value: CONFLICT_B, text: `${CONFLICT_B_TITLE} · ${CONFLICT_B}` },
        { value: CONFLICT_A, text: `${CONFLICT_A_TITLE} · ${CONFLICT_A}` }
      ]);
      const setsDefault = await card21.locator('.conflict-sets').innerText();
      assert.ok(setsDefault.includes(`${REVOKE_LABEL}: ${CONFLICT_B}، ${CONFLICT_A}`));
      assert.ok(setsDefault.includes(`${ARCHIVE_LABEL}: ${CONFLICT_B}، ${CONFLICT_A}`));

      // Stale conflict version is rejected after a real approved attempt; nothing changes.
      const stale = await approveAndPost(host.baseUrl, '/api/groups/conflicts/21/resolve', {
        conflictVersion: '0'.repeat(64), keepChatId: null,
        revokeChatIds: [CONFLICT_B, CONFLICT_A], archiveChatIds: [CONFLICT_B, CONFLICT_A], acknowledge: true
      }, ownerToken, ownerId);
      assert.equal(stale.first.status, 403, 'conflict resolution is challenged before any mutation');
      assert.equal(stale.first.json.approvalRequired, true);
      assert.equal(stale.first.json.approval.action, 'رفع تعارض اتصال گروه');
      assert.equal(stale.retry.status, 409, `stale conflict version rejected (${stale.retry.status})`);
      assert.equal(stale.retry.json.error, CONFLICT_CHANGED);
      assert.equal(stale.retry.json.conflict.conflictVersion, conflictVersion);
      const invBeforeResolve = await inventory(host.baseUrl, ownerToken);
      assert.equal(invBeforeResolve.conflicts.length, 2, 'stale attempt changed no conflict state');
      assert.deepEqual(invBeforeResolve.connected.map(row => `${row.customerCode}:${row.chatId}`).sort(),
        ['12:-1201', '21:-1403', '31:-1452']);

      // Explicit conflict resolution (archive both) through the existing independent approval prompt.
      const dialogsBeforeResolve = dialogs.length;
      await card21.getByRole('button', { name: 'رفع تعارض با تأیید مستقل', exact: true }).click();
      await waitInventory(host.baseUrl, ownerToken, value => value.conflicts.length === 0, 'conflict resolution persisted');
      await page.getByText(CONFLICT_RESOLVED_NOTICE, { exact: true }).waitFor();
      const resolveDialog = dialogs.slice(dialogsBeforeResolve).find(entry => !entry.retryPrompt);
      assert.ok(resolveDialog, 'conflict resolution used the existing Telegram-based independent approval prompt');
      assert.equal(resolveDialog.type, 'prompt');
      assert.ok(resolveDialog.message.includes('رفع تعارض اتصال گروه'), `prompt names the action: ${resolveDialog.message}`);
      assert.equal(resolveDialog.controlOk, true);
      const resolvePath = '/api/groups/conflicts/21/resolve';
      const resolveRequests = pathRequests(ownerTrack, resolvePath, 'POST');
      assert.equal(resolveRequests.length, 2, 'resolve sent the challenge request and the approved retry');
      assert.equal(resolveRequests[0].approval, null);
      assert.ok(resolveRequests[1].approval);
      assert.deepEqual(JSON.parse(resolveRequests[1].postData), {
        conflictVersion, keepChatId: null,
        revokeChatIds: [CONFLICT_B, CONFLICT_A], archiveChatIds: [CONFLICT_B, CONFLICT_A], acknowledge: true
      });
      assert.deepEqual(pathResponses(ownerTrack, resolvePath, 'POST').map(entry => entry.status), [403, 200]);
      await page.locator('.groups-conflicts').waitFor({ state: 'detached' });

      const invResolved = await inventory(host.baseUrl, ownerToken);
      assert.deepEqual(invResolved.connected.map(row => `${row.customerCode}:${row.chatId}`).sort(),
        ['12:-1201', '31:-1452']);
      assert.deepEqual(invResolved.discovered.map(row => row.chatId).sort(), ['-1402', '-1403', '-1451'],
        'both archived conflict chats return to discovered');
      assert.ok(invResolved.discovered.every(row => row.currentlyMember === true));

      const summary3 = await pilotSummary(host.baseUrl);
      const archivedConflict = summary3.archivedGroups.filter(entry => entry.customer === '21' && entry.reason === 'conflict_resolution');
      assert.equal(archivedConflict.length, 2, 'both conflicting group rows archived with conflict_resolution reason');
      const archivedB = archivedConflict.find(entry => entry.chatId === CONFLICT_B);
      assert.equal(archivedB.title, CONFLICT_B_TITLE);
      assert.equal(archivedB.archivedBy, String(ownerId));
      assert.deepEqual(archivedB.members, ['101', '202'], 'archived snapshot preserves members');
      assert.deepEqual(archivedB.roles, { '102': 1 }, 'archived snapshot preserves role map');
      const archivedA = archivedConflict.find(entry => entry.chatId === CONFLICT_A);
      assert.equal(archivedA.title, CONFLICT_A_TITLE);
      assert.deepEqual(archivedA.members, ['101', '201']);
      assert.deepEqual(archivedA.roles, {});
      assert.ok(summary3.bindings.filter(entry => entry.chatId === CONFLICT_A || entry.chatId === CONFLICT_B).every(entry => entry.revoked),
        'both conflicting bindings are revoked, not deleted');
      assert.ok(!summary3.groups.some(group => group.customer === '21'), 'no active group row remains for customer 21');

      // Customer 21 slot is free: bind one of the returned chats after explicit resolution.
      const rowA = discoveredRow(page, CONFLICT_A);
      await rowA.waitFor();
      const rowASelect = rowA.locator('select[name="bindCustomer"]');
      await rowASelect.locator(`option[value="${profile21}"]`).waitFor({ state: 'attached' });
      const optsA = await optionsOf(rowASelect);
      const option21 = optsA.find(option => option.value === profile21);
      assert.equal(option21.disabled, false, 'customer 21 selectable after conflict resolution');
      assert.equal(option21.text, `21 · ${CUSTOMER_21_NAME}`);
      await rowASelect.selectOption(profile21);
      const dialogsBeforeBindA = dialogs.length;
      await rowA.getByRole('button', { name: 'اتصال به مشتری', exact: true }).click();
      await waitInventory(host.baseUrl, ownerToken,
        value => value.connected.some(row => row.chatId === CONFLICT_A && row.customerCode === '21'),
        'conflict chat bound to customer 21 after resolution');
      await page.getByText(BOUND_NOTICE, { exact: true }).waitFor();
      const bindADialog = dialogs.slice(dialogsBeforeBindA).find(entry => !entry.retryPrompt);
      assert.ok(bindADialog && bindADialog.controlOk && bindADialog.message.includes('اتصال گروه به مشتری'));
      await discoveredRow(page, CONFLICT_A).waitFor({ state: 'detached' });
      const connected21 = (await inventory(host.baseUrl, ownerToken)).connected.find(row => row.customerCode === '21');
      assert.deepEqual({ chatId: connected21.chatId, bindingVersion: connected21.bindingVersion, title: connected21.title },
        { chatId: CONFLICT_A, bindingVersion: 2, title: CONFLICT_A_TITLE });
      const summary4 = await pilotSummary(host.baseUrl);
      assert.equal(summary4.archivedGroups.filter(entry => entry.customer === '21' && entry.reason === 'conflict_resolution').length, 2,
        'archived conflict snapshots retained after rebinding the freed slot');
      record.e07_2d = {
        stale: { status: stale.retry.status, error: stale.retry.json.error },
        archived: archivedConflict.map(entry => ({ chatId: entry.chatId, members: entry.members.length, roles: Object.keys(entry.roles).length })),
        rebound: { chatId: CONFLICT_A, customer: '21', version: 2 }
      };
    });

    await step('e2e-e07-3a-s15-legend-classification-observation-leave-and-three-planes', async () => {
      const page = ownerPanel.page;
      await openMemberView(page, CHAT_12, GROUP_TITLE);
      await waitRows(page, 10, 'ten member rows rendered (five observations + five legacy-config staff)');

      const headers = (await page.locator('.member-panel table.r-table thead th').allTextContents()).map(text => text.trim());
      assert.deepEqual(headers, HEADERS, 'member table header keeps S-01 columns and adds «نوع عضو»');
      const legend = page.locator('.member-panel .member-legend');
      assert.equal(await legend.count(), 1);
      assert.equal(await legend.getAttribute('aria-label'), 'راهنمای سه سطح دسترسی');
      assert.equal((await legend.locator('h4').innerText()).trim(), LEGEND_TITLE);
      const legendTags = (await legend.locator('.tag').allTextContents()).map(text => text.trim());
      assert.deepEqual(legendTags, PLANE_LABELS, 'legend shows the three exact plane labels');
      const legendText = await legend.innerText();
      for (const text of PLANE_TEXTS) assert.ok(legendText.includes(text), `legend describes «${text}»`);
      assert.ok(legendText.includes(LEGEND_NOTE), 'legend carries the exact no-access-from-membership note');
      assert.equal(await page.locator('.member-panel .note.warn').count(), 1, 'only the seeded leave flag is shown at baseline');
      const leaveNote = await page.locator('.member-panel .note.warn').innerText();
      assert.ok(leaveNote.includes('حسین کریمی') && leaveNote.includes('دسترسی به‌صورت خودکار لغو نشد'),
        'leave flag states exclusion was not auto-revoked');
      assert.equal(await page.locator('.member-panel .member-conflict-tag').count(), 0);

      const membersPath = `/api/groups/${groupId}/members?page=1&pageSize=100`;
      const members = await h.apiRequest(host.baseUrl, membersPath, { token: ownerToken });
      assert.equal(members.status, 200);
      assert.equal(members.json.total, 10, 'five seeded observations plus five legacy-config staff observations');
      assertNoSecretInJson(members.json, 'GET members (owner)');
      const expectedLegacy = {
        [manifest.ownerId]: [0, 'مالک', 'کارمند فعال (پیکربندی) · نقش پنل: مالک'],
        [manifest.operatorId]: [1, 'اپراتور', 'کارمند فعال (پیکربندی) · نقش پنل: اپراتور'],
        [manifest.managerId]: [3, 'مدیر', 'کارمند فعال (پیکربندی) · نقش پنل: مدیر'],
        [manifest.supportId]: [4, 'پشتیبان', 'کارمند فعال (پیکربندی) · نقش پنل: پشتیبان'],
        [manifest.accountantId]: [2, 'حسابدار', 'کارمند فعال (پیکربندی) · نقش پنل: حسابدار']
      };
      for (const [id, [role, roleLabel, indicatorsText]] of Object.entries(expectedLegacy)) {
        const item = memberById(members.json, Number(id));
        assert.ok(item, `legacy staff observation ${id} listed`);
        assert.equal(item.source, 'legacy_grant');
        assert.equal(item.memberType, 'staff');
        assert.deepEqual(item.indicators, { staff: true, staffActive: true, representative: false, customer: false, panelAccount: false });
        assert.equal(item.conflict, false);
        assert.deepEqual(item.panelAccount, {
          telegramUserId: String(id), role, active: true, source: 'legacy-config'
        });
        const cell = typeCell(page, String(id));
        assert.deepEqual((await cell.locator('.tag').allTextContents()).map(text => text.trim()), ['کارمند']);
        assert.equal((await cell.locator('small.member-indicators').innerText()).trim(), indicatorsText);
      }
      for (const id of [manifest.observedMemberId, manifest.representativeCandidateId, manifest.rowRoleMemberId]) {
        const item = memberById(members.json, id);
        assert.equal(item.memberType, 'unclassified', `${id} starts unclassified (no auto-classification/grant)`);
        assert.deepEqual(item.indicators, { staff: false, staffActive: false, representative: false, customer: false, panelAccount: false });
        assert.equal(item.conflict, false);
        assert.equal(item.panelAccount, null);
        assert.equal(item.representativeStatus, null);
        assert.equal(item.role, null);
      }
      // Leave never revokes: the seeded left member keeps the legacy Operator role and gains no other identity.
      const left = memberById(members.json, manifest.leftMemberId);
      assert.equal(left.status, 'left');
      assert.ok(left.flaggedAt, 'left member is flagged');
      assert.equal(left.role, 1, 'left member still holds the legacy Operator role (no auto-revoke)');
      assert.equal(left.memberType, 'unclassified', 'leave grants no staff/access identity');
      assert.deepEqual(left.indicators, { staff: false, staffActive: false, representative: false, customer: false, panelAccount: false });
      assert.equal(left.panelAccount, null);
      const leftRow = rowFor(page, 'حسین کریمی');
      assert.ok((await leftRow.locator('td[data-l="وضعیت"]').innerText()).includes('خارج‌شده · نیازمند بررسی'));
      assert.equal((await leftRow.locator('td[data-l="نقش فعلی"] .tag').innerText()).trim(), 'اپراتور');
      const observedRow = rowFor(page, 'مریم احمدی');
      assert.deepEqual((await typeCell(page, 'مریم احمدی').locator('.tag').allTextContents()).map(text => text.trim()), ['نامشخص']);
      assert.equal((await typeCell(page, 'مریم احمدی').locator('small.member-indicators').innerText()).trim(), 'بدون هویت');
      assert.ok((await observedRow.locator('td[data-l="دسترسی فرستنده"]').innerText()).includes('غیرمجاز'));
      assert.equal((await observedRow.locator('td[data-l="نقش فعلی"]').innerText()).trim(), 'بدون نقش');

      // Owner-only three-plane read model: no cross-plane grants, app plane read-only.
      const access = await h.apiRequest(host.baseUrl, accessPath(manifest.observedMemberId), { token: ownerToken });
      assert.equal(access.status, 200);
      assertNoSecretInJson(access.json, 'GET member access (owner)');
      assert.equal(access.json.memberType, 'unclassified');
      assert.equal(access.json.conflict, false);
      assert.equal(access.json.planes.telegramGroup.role, null);
      assert.equal(access.json.planes.telegramGroup.senderAccess, false);
      assert.equal(access.json.planes.telegramGroup.representativeStatus, null);
      assert.deepEqual(access.json.planes.webPanel,
        { linked: false, telegramUserId: null, displayName: null, role: null, active: null, source: null });
      assert.equal(access.json.planes.customerApp.simulationEnabled, false);
      assert.deepEqual(access.json.planes.customerApp.accounts, []);
      const operatorAccess = await h.apiRequest(host.baseUrl, accessPath(manifest.observedMemberId), { token: operatorToken });
      assert.equal(operatorAccess.status, 403, 'three-plane access read model is owner-only');
      const rolesOwner = await h.apiRequest(host.baseUrl, '/api/access/roles', { token: ownerToken });
      assert.equal(rolesOwner.status, 200);
      assert.deepEqual(rolesOwner.json.planes.map(plane => plane.label), PLANE_LABELS);

      // Three-plane dialog for an unclassified member: cards separate, app read-only, no credential fields.
      const dialog = await openAccessDialog(page, 'مریم احمدی');
      const cards = await dialog.locator('article.member-access-card').evaluateAll(nodes => nodes.map(node => node.getAttribute('aria-label')));
      assert.deepEqual(cards, PLANE_LABELS, 'dialog renders the three plane cards in order');
      const groupText = await dialog.locator('article[aria-label="دسترسی گروه تلگرام"]').innerText();
      for (const text of ['نقش گروه', 'بدون نقش', 'دسترسی فرستنده', 'غیرمجاز', 'وضعیت نماینده', 'نماینده نیست', 'اتصال مشتری', 'وضعیت عضویت', 'حاضر']) {
        assert.ok(groupText.includes(text), `group plane card shows «${text}»`);
      }
      const webText = await dialog.locator('article[aria-label="دسترسی پنل وب"]').innerText();
      assert.ok(webText.includes('حساب پنل متصل نیست'), 'unclassified member shows no linked panel account');
      const appCard = dialog.locator('article[aria-label="دسترسی اپ مشتری"]');
      assert.ok((await appCard.innerText()).includes(APP_READONLY_TEXT), 'app plane shows the read-only not-enabled state');
      assert.equal(await appCard.locator('input, select, textarea, button').count(), 0, 'app plane exposes no editable control');
      assert.ok((await dialog.innerText()).includes(ACCESS_NOTE), 'access dialog states the planes are independent');
      assert.equal(await dialog.locator('input, select, textarea').count(), 0, 'access dialog exposes no editable credential fields');
      assertNoCredentialText(await dialog.innerText(), 'access dialog (unclassified member)');
      await closeAccessDialog(page, dialog);

      // Legacy-config staff web plane shows effective staff displayName/role/active (config source).
      const dialogLegacy = await openAccessDialog(page, '101');
      const webLegacy = await dialogLegacy.locator('article[aria-label="دسترسی پنل وب"]').innerText();
      for (const text of ['حساب پنل', 'مالک', 'نقش پنل', 'فعال', 'منبع', 'از پیکربندی']) {
        assert.ok(webLegacy.includes(text), `legacy web panel card shows «${text}»`);
      }
      assert.equal(await dialogLegacy.locator('input, select, textarea').count(), 0);
      assert.equal(await dialogLegacy.locator('article[aria-label="دسترسی اپ مشتری"] input, article[aria-label="دسترسی اپ مشتری"] button').count(), 0);
      assertNoCredentialText(await dialogLegacy.innerText(), 'access dialog (legacy staff)');
      await closeAccessDialog(page, dialogLegacy);
      const access101 = await h.apiRequest(host.baseUrl, accessPath(manifest.ownerId), { token: ownerToken });
      assert.equal(access101.status, 200);
      assert.deepEqual(access101.json.planes.webPanel,
        { linked: true, telegramUserId: String(manifest.ownerId), displayName: 'مالک', role: 0, active: true, source: 'legacy-config' });
      assert.equal(access101.json.planes.customerApp.simulationEnabled, false);
      record.e07_3a = {
        headers,
        legendTags,
        legacyStaff: legacyIds,
        members: 10,
        threePlanes: cards,
        appSimulationEnabled: false
      };
    });

    let representativeId = null;
    await step('e2e-e07-3b-sender-role-representative-through-existing-approval', async () => {
      const page = ownerPanel.page;
      const senderPath = '/api/customer-sender';
      const senderForm = async mode => {
        await page.locator('select[name=pickSender]').selectOption(String(manifest.observedMemberId));
        assert.equal(await page.locator('input[name=customerSender]').inputValue(), String(manifest.observedMemberId));
        await page.locator('select[name=senderAccess]').selectOption(mode);
        const before = pathResponses(ownerTrack, senderPath, 'POST').filter(entry => entry.status === 200).length;
        await page.getByRole('button', { name: 'ثبت دسترسی فرستنده', exact: true }).click();
        await waitFor(() => pathResponses(ownerTrack, senderPath, 'POST').filter(entry => entry.status === 200).length > before, `sender ${mode} answered 200`);
      };
      // Sender access grant then revoke (approval each time) before the id holds a group role.
      await senderForm('grant');
      assert.equal((await waitApiMember(host.baseUrl, ownerToken, groupId, manifest.observedMemberId,
        item => item.senderAccess === true, 'sender access granted in PG')).senderAccess, true);
      await waitFor(async () => (await rowFor(page, 'مریم احمدی').locator('td[data-l="دسترسی فرستنده"]').innerText()).includes('مجاز'), 'row shows sender granted');
      await senderForm('revoke');
      assert.equal((await waitApiMember(host.baseUrl, ownerToken, groupId, manifest.observedMemberId,
        item => item.senderAccess === false && item.memberType === 'unclassified', 'sender access revoked in PG')).senderAccess, false);
      await waitFor(async () => (await rowFor(page, 'مریم احمدی').locator('td[data-l="دسترسی فرستنده"]').innerText()).includes('غیرمجاز'), 'row shows sender revoked');
      const senderRequests = pathRequests(ownerTrack, senderPath, 'POST');
      const senderResponses = pathResponses(ownerTrack, senderPath, 'POST');
      assert.equal(senderRequests.length, 4, 'two approval flows for the sender form');
      assert.deepEqual([senderRequests[0].approval, senderRequests[2].approval], [null, null]);
      assert.ok(senderRequests[1].approval && senderRequests[3].approval, 'sender retries carry the approval header');
      assert.equal(senderRequests[0].postData, senderRequests[1].postData);
      assert.equal(senderRequests[2].postData, senderRequests[3].postData);
      assert.deepEqual(JSON.parse(senderRequests[0].postData), { chatId: String(groupId), userId: String(manifest.observedMemberId), enabled: true });
      assert.deepEqual(JSON.parse(senderRequests[2].postData), { chatId: String(groupId), userId: String(manifest.observedMemberId), enabled: false });
      assert.deepEqual(senderResponses.map(entry => entry.status), [403, 200, 403, 200]);
      await waitFor(() => senderResponses.every(entry => entry.status === 200 || entry.body !== null), 'sender challenge bodies parsed');
      assert.equal(senderResponses[0].body.approval.action, 'دسترسی فرستنده');
      assert.equal(senderResponses[2].body.approval.action, 'دسترسی فرستنده');
      assert.ok(dialogs.some(entry => !entry.retryPrompt && entry.controlOk && entry.message.includes('دسترسی فرستنده')),
        'sender toggle used the existing independent approval prompt');

      // Role assign through the existing Telegram-based independent approval prompt.
      const observedRow = rowFor(page, 'مریم احمدی');
      await observedRow.locator(`select[name=rowRole${manifest.observedMemberId}]`).selectOption('1');
      await observedRow.getByRole('button', { name: 'ثبت نقش', exact: true }).click();
      const rolePath = `/api/groups/${groupId}/members/${manifest.observedMemberId}/role`;
      await waitFor(() => {
        const list = pathResponses(ownerTrack, rolePath, 'POST');
        const challenge = list.findIndex(entry => entry.status === 403 && entry.body?.approvalRequired === true);
        return challenge >= 0 && list.slice(challenge + 1).some(entry => entry.status === 200);
      }, 'role assignment challenged and approved on the real API');
      await page.getByText('نقش عضو به‌روز شد.').waitFor();
      const roleRequests = pathRequests(ownerTrack, rolePath, 'POST');
      const roleResponses = pathResponses(ownerTrack, rolePath, 'POST');
      assert.equal(roleRequests[0].approval, null);
      assert.ok(roleRequests.slice(1).every(entry => entry.approval));
      assert.ok(roleRequests.every(entry => entry.postData === roleRequests[0].postData));
      assert.deepEqual(JSON.parse(roleRequests[0].postData), { role: 1 });
      assert.equal(roleResponses[0].status, 403);
      assert.equal(roleResponses[0].body.approval.action, 'تعیین نقش عضو');
      const rolePrompt = dialogs.find(entry => !entry.retryPrompt && entry.message.includes('تعیین نقش عضو'));
      assert.ok(rolePrompt && rolePrompt.controlOk);
      const roleMember = await waitApiMember(host.baseUrl, ownerToken, groupId, manifest.observedMemberId,
        item => item.role === 1, 'member role persisted as Operator');
      assert.equal(roleMember.memberType, 'unclassified', 'group role is not a staff identity (no cross-plane grant)');
      assert.equal(roleMember.panelAccount, null, 'group role grants no web-panel account');
      await waitFor(async () => (await observedRow.locator('td[data-l="نقش فعلی"] .tag').count()) === 1, 'row role tag refreshed');
      assert.equal((await observedRow.locator('td[data-l="نقش فعلی"] .tag').innerText()).trim(), 'اپراتور');

      // Representative registration (PENDING only), grant and revoke through existing approval.
      const candidateRow = rowFor(page, 'سارا محمدی');
      await candidateRow.getByRole('button', { name: 'ثبت به‌عنوان نماینده', exact: true }).click();
      const repDialog = page.getByRole('dialog', { name: 'ثبت عضو به‌عنوان نماینده', exact: true });
      await repDialog.waitFor();
      assert.equal(await repDialog.getByLabel('نام کامل', { exact: true }).inputValue(), 'سارا محمدی');
      await repDialog.getByLabel('موبایل', { exact: true }).fill('09120000004');
      await repDialog.getByRole('button', { name: 'ثبت نماینده', exact: true }).click();
      await page.getByText('نماینده ثبت شد؛ دسترسی نیازمند تأیید مستقل است.').waitFor();
      const repPath = `/api/groups/${groupId}/members/${manifest.representativeCandidateId}/representative`;
      await waitFor(() => pathResponses(ownerTrack, repPath, 'POST').some(entry => entry.status === 200), 'representative registration answered 200');
      const pending = await waitApiMember(host.baseUrl, ownerToken, groupId, manifest.representativeCandidateId,
        item => item.representativeStatus === 'PENDING' && item.memberType === 'representative' && item.conflict === false,
        'representative registered as PENDING only');
      representativeId = pending.representativeId;
      assert.ok(representativeId);
      assert.equal(pending.representativeVersion, 1);
      assert.equal(pending.role, null, 'representative registration grants no staff role');
      assert.deepEqual(JSON.parse(pathRequests(ownerTrack, repPath, 'POST')[0].postData), {
        fullName: 'سارا محمدی', mobile: '09120000004', telegramUserId: String(manifest.representativeCandidateId), groups: [String(groupId)]
      });
      await waitFor(async () => (await typeCell(page, 'سارا محمدی').locator('.tag').first().innerText()).trim() === 'نمایندهٔ مشتری', 'row type tag refreshed to representative');
      assert.equal((await typeCell(page, 'سارا محمدی').locator('small.member-indicators').innerText()).trim(), 'نماینده: در انتظار دسترسی');
      assert.equal(await candidateRow.getByRole('button', { name: 'تأیید دسترسی نماینده', exact: true }).count(), 1);
      assert.equal(await candidateRow.getByRole('button', { name: 'لغو دسترسی نماینده', exact: true }).count(), 0);

      const repAccessPath = `/api/groups/${groupId}/members/${manifest.representativeCandidateId}/representative-access`;
      await candidateRow.getByRole('button', { name: 'تأیید دسترسی نماینده', exact: true }).click();
      await waitFor(() => {
        const list = pathResponses(ownerTrack, repAccessPath, 'POST');
        const challenge = list.findIndex(entry => entry.status === 403 && entry.body?.approvalRequired === true);
        return challenge >= 0 && list.slice(challenge + 1).some(entry => entry.status === 200);
      }, 'representative grant challenged and approved on the real API');
      await page.getByText('دسترسی نماینده تأیید شد.').waitFor();
      const granted = await waitApiMember(host.baseUrl, ownerToken, groupId, manifest.representativeCandidateId,
        item => item.representativeStatus === 'GRANTED' && item.senderAccess === true, 'representative granted in PG');
      assert.equal(granted.representativeVersion, 2);
      assert.equal(granted.memberType, 'representative');
      assert.equal(granted.conflict, false);
      assert.equal(granted.indicators.representative, true);
      assert.equal(granted.panelAccount, null, 'representative grant creates no web-panel account');
      await waitFor(async () => (await candidateRow.locator('td[data-l="اتصال مشتری"]').innerText()).includes('نماینده: مجاز'), 'row shows granted representative');
      assert.ok((await candidateRow.locator('td[data-l="دسترسی فرستنده"]').innerText()).includes('مجاز'));
      const grantRequests = pathRequests(ownerTrack, repAccessPath, 'POST');
      const grantResponses = pathResponses(ownerTrack, repAccessPath, 'POST');
      assert.equal(grantRequests[0].approval, null);
      assert.ok(grantRequests[1].approval);
      assert.equal(grantRequests[0].postData, grantRequests[1].postData);
      assert.deepEqual(JSON.parse(grantRequests[0].postData), { action: 'grant', representativeId, expectedVersion: 1 });
      assert.equal(grantResponses[0].status, 403);
      assert.equal(grantResponses[0].body.approval.action, 'اعطای دسترسی نماینده');
      assert.equal(grantResponses[1].status, 200);
      assert.ok(dialogs.some(entry => !entry.retryPrompt && entry.controlOk && entry.message.includes('اعطای دسترسی نماینده')));

      await candidateRow.getByRole('button', { name: 'لغو دسترسی نماینده', exact: true }).click();
      await waitFor(() => pathResponses(ownerTrack, repAccessPath, 'POST').filter(entry => entry.status === 200).length >= 2, 'representative revoke answered 200');
      const revoked = await waitApiMember(host.baseUrl, ownerToken, groupId, manifest.representativeCandidateId,
        item => item.representativeStatus === 'REVOKED' && item.senderAccess === false && item.memberType === 'unclassified',
        'representative revoked in PG');
      assert.equal(revoked.representativeVersion, 3);
      assert.equal(revoked.indicators.representative, false);
      await waitFor(async () => (await candidateRow.locator('td[data-l="اتصال مشتری"]').innerText()).includes('نماینده: لغو شده'), 'row shows revoked representative');
      assert.equal(await candidateRow.getByRole('button', { name: 'ثبت مجدد به‌عنوان نماینده', exact: true }).count(), 1);
      assert.equal(await candidateRow.getByRole('button', { name: 'لغو دسترسی نماینده', exact: true }).count(), 0);
      assert.deepEqual((await typeCell(page, 'سارا محمدی').locator('.tag').allTextContents()).map(text => text.trim()), ['نامشخص']);
      const revokeRequests = pathRequests(ownerTrack, repAccessPath, 'POST');
      const revokeResponses = pathResponses(ownerTrack, repAccessPath, 'POST');
      assert.equal(revokeRequests.length, 4);
      assert.equal(revokeRequests[2].approval, null);
      assert.ok(revokeRequests[3].approval);
      assert.deepEqual(JSON.parse(revokeRequests[2].postData), { action: 'revoke', representativeId, expectedVersion: 2 });
      assert.equal(revokeResponses[2].status, 403);
      assert.equal(revokeResponses[2].body.approval.action, 'لغو دسترسی نماینده');
      assert.equal(revokeResponses[3].status, 200);
      assert.ok(dialogs.some(entry => !entry.retryPrompt && entry.controlOk && entry.message.includes('لغو دسترسی نماینده')));
      const reps = await h.apiRequest(host.baseUrl, `/api/customers/${profile12}/representatives`, { token: ownerToken });
      assert.equal(reps.status, 200);
      const rep = reps.json.find(item => item.telegramUserId === String(manifest.representativeCandidateId));
      assert.equal(rep.status, 'REVOKED');
      assert.equal(rep.version, 3);
      const staffBefore = await h.apiRequest(host.baseUrl, '/api/staff', { token: ownerToken });
      assert.ok(!staffBefore.json.items.some(item => item.telegramUserId === String(manifest.observedMemberId) ||
        item.telegramUserId === String(manifest.representativeCandidateId)), 'group role/representative create no staff directory entries');
      record.e07_3b = {
        sender: { statuses: senderResponses.map(entry => entry.status), enabled: [true, false] },
        role: { assigned: 1 },
        representative: { id: representativeId, statuses: ['PENDING', 'GRANTED', 'REVOKED'], version: 3 }
      };
    });

    let createdStaffExpectedVersion = null;
    let staffVersionAfterIssue = null;
    await step('e2e-e07-3c-create-panel-account-from-member-issue-key-and-manager-login', async () => {
      const page = ownerPanel.page;
      const row = rowFor(page, 'رضا کاظمی');
      await row.getByRole('button', { name: 'ایجاد/اتصال حساب پنل', exact: true }).click();
      const dialog = page.getByRole('dialog', { name: STAFF_DIALOG_NAME, exact: true });
      await dialog.waitFor();
      assert.equal(await dialog.locator('#member-staff-create-id').inputValue(), String(manifest.rowRoleMemberId), 'telegram id prefilled from the member');
      assert.equal(await dialog.locator('#member-staff-create-name').inputValue(), 'رضا کاظمی', 'display name prefilled from the member');
      const roleSelect = dialog.locator('select[name=memberStaffRole]');
      assert.equal(await roleSelect.inputValue(), 'manager', 'Manager is the default priority role');
      assert.deepEqual((await roleSelect.locator('option').allTextContents()).map(text => text.trim()), ['مدیر', 'اپراتور', 'حسابدار', 'پشتیبان']);
      assert.deepEqual(await roleSelect.locator('option').evaluateAll(options => options.map(option => option.value)), ['manager', 'operator', 'accountant', 'support']);
      assert.ok((await dialog.innerText()).includes('کلید دسترسی در این مرحله صادر نمی‌شود'));
      assert.ok((await dialog.innerText()).includes('ایجاد نیازمند تأیید مستقل تلگرام است'));
      await dialog.locator('select[name="managerCustomers"] option[value="12"]').waitFor({ state: 'attached' });
      const scopeValues = await dialog.locator('select[name="managerCustomers"] option').evaluateAll(options => options.map(option => option.value));
      assert.ok(scopeValues.includes('12') && scopeValues.includes('21'));
      assert.equal(await dialog.locator('input[name=managerGlobalEmergency]').isChecked(), false);
      await dialog.locator('select[name="managerCustomers"]').selectOption(['12']);
      await dialog.getByRole('button', { name: 'ایجاد کاربر', exact: true }).click();
      await page.getByText('حساب پنل ایجاد و به عضو متصل شد.').waitFor();
      await waitFor(async () => (await page.getByRole('dialog', { name: STAFF_DIALOG_NAME, exact: true }).count()) === 0, 'staff dialog closed after creation');
      await waitFor(() => {
        const list = pathResponses(ownerTrack, '/api/staff', 'POST');
        const challenge = list.findIndex(entry => entry.status === 403 && entry.body?.approvalRequired === true);
        return challenge >= 0 && list.slice(challenge + 1).some(entry => entry.status === 200);
      }, 'staff creation challenged and approved on the real API');
      const staffRequests = pathRequests(ownerTrack, '/api/staff', 'POST');
      const staffResponses = pathResponses(ownerTrack, '/api/staff', 'POST');
      assert.equal(staffRequests[0].approval, null);
      assert.ok(staffRequests[1].approval);
      assert.equal(staffRequests[0].postData, staffRequests[1].postData);
      assert.deepEqual(JSON.parse(staffRequests[0].postData), {
        telegramUserId: String(manifest.rowRoleMemberId), displayName: 'رضا کاظمی', role: 'manager',
        managerCustomers: ['12'], managerGlobalEmergency: false
      });
      assert.equal(staffResponses[0].status, 403);
      assert.equal(staffResponses[0].body.approval.action, 'ایجاد کاربر پنل');
      assert.equal(staffResponses[1].status, 200);
      const staffPrompt = dialogs.find(entry => !entry.retryPrompt && entry.controlOk && entry.message.includes('ایجاد کاربر پنل'));
      assert.ok(staffPrompt && staffPrompt.command.startsWith('/approve '));

      // Member now classifies as staff with a directory panel account; group plane unchanged (no cross-plane grant).
      const staffMember = await waitApiMember(host.baseUrl, ownerToken, groupId, manifest.rowRoleMemberId,
        item => item.memberType === 'staff' && item.panelAccount?.source === 'directory' && item.conflict === false,
        'member classified as staff with directory panel account');
      assert.deepEqual(staffMember.indicators, { staff: true, staffActive: true, representative: false, customer: false, panelAccount: true });
      assert.deepEqual(staffMember.panelAccount, {
        telegramUserId: String(manifest.rowRoleMemberId), role: 3, active: true, source: 'directory'
      });
      assert.equal(staffMember.role, null, 'panel account creation grants no Telegram group role');
      assert.equal(staffMember.senderAccess, false);
      await waitFor(async () => (await typeCell(page, 'رضا کاظمی').locator('.tag').first().innerText()).trim() === 'کارمند', 'row type tag refreshed to staff');
      assert.equal((await typeCell(page, 'رضا کاظمی').locator('small.member-indicators').innerText()).trim(), 'کارمند فعال (دایرکتوری) · نقش پنل: مدیر');
      assert.equal(await row.getByRole('button', { name: 'ایجاد/اتصال حساب پنل', exact: true }).count(), 0);
      assert.equal(await row.getByRole('button', { name: 'نمایش سه سطح دسترسی', exact: true }).count(), 1);

      // Three-plane access dialog: web plane shows effective staff displayName/role/active; app read-only.
      const dialog2 = await openAccessDialog(page, 'رضا کاظمی');
      const webText = await dialog2.locator('article[aria-label="دسترسی پنل وب"]').innerText();
      for (const text of ['حساب پنل', 'رضا کاظمی', 'نقش پنل', 'مدیر', 'وضعیت', 'فعال', 'منبع', 'دایرکتوری']) {
        assert.ok(webText.includes(text), `web panel card shows linked staff «${text}»`);
      }
      const groupText = await dialog2.locator('article[aria-label="دسترسی گروه تلگرام"]').innerText();
      for (const text of ['نقش گروه', 'بدون نقش', 'دسترسی فرستنده', 'غیرمجاز']) {
        assert.ok(groupText.includes(text), `group plane stays independent and shows «${text}»`);
      }
      const appCard = dialog2.locator('article[aria-label="دسترسی اپ مشتری"]');
      assert.ok((await appCard.innerText()).includes(APP_READONLY_TEXT));
      assert.equal(await appCard.locator('input, select, textarea, button').count(), 0);
      assert.equal(await dialog2.locator('input, select, textarea').count(), 0);
      assertNoCredentialText(await dialog2.innerText(), 'access dialog (staff member)');
      await closeAccessDialog(page, dialog2);
      const accessStaff = await h.apiRequest(host.baseUrl, accessPath(manifest.rowRoleMemberId), { token: ownerToken });
      assert.equal(accessStaff.status, 200);
      assertNoSecretInJson(accessStaff.json, 'GET member access (staff member)');
      assert.deepEqual(accessStaff.json.planes.webPanel, {
        linked: true, telegramUserId: String(manifest.rowRoleMemberId), displayName: 'رضا کاظمی', role: 3, active: true, source: 'directory'
      });
      assert.equal(accessStaff.json.planes.telegramGroup.role, null);
      assert.equal(accessStaff.json.planes.customerApp.simulationEnabled, false);

      // Staff directory entry + one-time 64-char key issue via C11B, then scoped Manager login.
      const listedBefore = await h.apiRequest(host.baseUrl, '/api/staff', { token: ownerToken });
      assert.equal(listedBefore.status, 200);
      assertNoSecretInJson(listedBefore.json, 'GET /api/staff after member-scoped create', { staffList: true });
      const created = listedBefore.json.items.find(item => item.telegramUserId === String(manifest.rowRoleMemberId));
      assert.ok(created);
      assert.equal(created.displayName, 'رضا کاظمی');
      assert.equal(created.roleKey, 'manager');
      assert.equal(created.source, 'directory');
      assert.equal(created.active, true);
      assert.equal(created.hasAccessKey, false);
      assert.deepEqual(created.managerCustomers, ['12']);
      assert.equal(created.version, 1);
      createdStaffExpectedVersion = created.version;
      const issuePath = `/api/staff/${manifest.rowRoleMemberId}/access-key/issue`;
      const issued = await approveAndPost(host.baseUrl, issuePath, { expectedVersion: created.version }, ownerToken, ownerId);
      assert.equal(issued.first.status, 403, 'key issue is challenged by the real approval gate');
      assert.equal(issued.first.json.approvalRequired, true);
      assert.equal(issued.first.json.approval.action, 'صدور کلید دسترسی');
      assert.equal(issued.retry.status, 200, `key issue succeeds after approval (${issued.retry.status} ${issued.retry.text})`);
      managerKey = issued.retry.json.accessKey;
      assert.match(managerKey, /^[0-9a-f]{64}$/, 'issued access key is the existing 64-char hex format');
      assert.equal(issued.retry.json.keyVersion, 1);
      assert.ok(issued.retry.json.issuedAt);
      const listedAfter = await h.apiRequest(host.baseUrl, '/api/staff', { token: ownerToken });
      assertNoSecretInJson(listedAfter.json, 'GET /api/staff after key issue', { staffList: true });
      assertNoRawKey(listedAfter.json, managerKey, 'GET /api/staff after key issue');
      const afterIssue = listedAfter.json.items.find(item => item.telegramUserId === String(manifest.rowRoleMemberId));
      assert.equal(afterIssue.hasAccessKey, true);
      assert.equal(afterIssue.keyVersion, 1);
      assert.ok(afterIssue.version > created.version, 'key issue bumps the directory entry version');
      staffVersionAfterIssue = afterIssue.version;
      const membersAfter = await h.apiRequest(host.baseUrl, `/api/groups/${groupId}/members?search=${manifest.rowRoleMemberId}`, { token: ownerToken });
      assertNoSecretInJson(membersAfter.json, 'GET members after key issue');
      assertNoRawKey(membersAfter.json, managerKey, 'GET members after key issue');
      assertNoRawKey(accessStaff.json, managerKey, 'GET member access before issue response');
      assertNoRawKey(await page.content(), managerKey, 'owner panel DOM');

      managerKeyPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(managerKeyPanel);
      attachConsole(managerKeyPanel);
      const mp = managerKeyPanel.page;
      await mp.goto(env.baseUrl + '/');
      await h.waitForLogin(mp);
      assert.equal(await mp.locator('.login-card input').count(), 1, 'login offers only the single access-key field');
      const keyLoginText = await mp.locator('.login-card').innerText();
      for (const word of CREDENTIAL_FIELDS) assert.ok(!keyLoginText.includes(word), `login screen has no «${word}» field`);
      await h.login(mp, managerKey);
      await mp.getByRole('heading', { name: 'داشبورد تسویه', level: 2, exact: true }).waitFor();
      assert.equal(await mp.locator('.rail-shell').count(), 0, 'Manager keeps the plain dashboard shell');
      assert.equal((await mp.locator('body').innerText()).includes(STAFF_TITLE), false, 'Manager sees no staff screen');
      assertNoRawKey(await mp.content(), managerKey, 'manager panel DOM after login');
      const managerState = await h.apiRequest(host.baseUrl, '/api/state', { token: managerKey });
      assert.equal(managerState.status, 200);
      assert.equal(managerState.json.role, 'manager');
      assert.equal(managerState.json.state, undefined);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/dashboard?customer=12', { token: managerKey })).status, 200);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/dashboard?customer=21', { token: managerKey })).status, 403);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/staff', { token: managerKey })).status, 403);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/groups/inventory', { token: managerKey })).status, 403);
      assert.equal((await h.apiRequest(host.baseUrl, `/api/groups/${groupId}/members?search=${manifest.rowRoleMemberId}`, { token: managerKey })).status, 403);
      await managerKeyPanel.context.close();
      record.e07_3c = {
        telegramUserId: String(manifest.rowRoleMemberId),
        displayName: 'رضا کاظمی',
        role: 'manager',
        scope: ['12'],
        directorySource: 'directory',
        keyLength: managerKey.length,
        keyVersion: 1,
        keyRendered: false,
        managerRole: managerState.json.role
      };
    });

    await step('e2e-e07-3d-conflict-member-blocked-and-operator-read-only', async () => {
      const page = ownerPanel.page;
      // Link 777003 to the existing customer profile 21 through the preserved dialog.
      const linkDialog = async () => {
        await rowFor(page, 'نگار رضایی').getByRole('button', { name: 'اتصال به مشتری…', exact: true }).click();
        const dialog = page.getByRole('dialog', { name: 'اتصال عضو به مشتری', exact: true });
        await dialog.waitFor();
        await dialog.getByLabel('جستجوی مشتری', { exact: true }).fill('بهرام');
        await dialog.locator('select[name=linkCustomer] option').filter({ hasText: '21 · بهرام نادری' }).waitFor({ state: 'attached' });
        await dialog.locator('select[name=linkCustomer]').selectOption(profile21);
        await dialog.getByRole('button', { name: 'اتصال', exact: true }).click();
        return dialog;
      };
      const linkDialogEl = await linkDialog();
      await page.getByText('عضو به مشتری متصل شد.').waitFor();
      await waitFor(async () => (await linkDialogEl.count()) === 0, 'customer-link dialog closed');
      const customerMember = await waitApiMember(host.baseUrl, ownerToken, groupId, manifest.customerLinkMemberId,
        item => item.customerCode === '21' && item.memberType === 'customer' && item.conflict === false, 'member linked to customer profile 21');
      assert.equal(customerMember.conflict, false);
      assert.equal(customerMember.panelAccount, null);
      await waitFor(async () => (await typeCell(page, 'نگار رضایی').locator('.tag').first().innerText()).trim() === 'مشتری', 'row type tag refreshed to customer');
      assert.equal((await typeCell(page, 'نگار رضایی').locator('small.member-indicators').innerText()).trim(), 'پروفایل مشتری: 21');

      // Seed a persisted legacy identity conflict (customer + PENDING representative) on the running
      // host through the existing test-only bridge (synthetic fixture data only; never auto-resolved).
      const seedControl = await fetch(host.baseUrl + '/__test/legacy-identity-conflict', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ chatId: groupId, telegramUserId: manifest.customerLinkMemberId })
      });
      assert.equal(seedControl.status, 204, `synthetic legacy identity-conflict seed accepted (${seedControl.status})`);
      await page.reload();
      await h.waitForLogin(page);
      await h.login(page, ownerToken);
      await page.locator('.rail-link').filter({ hasText: RAIL_LINK }).waitFor();
      await selectGroups(page);
      await connectedRow(page, CHAT_12).waitFor();
      await openMemberView(page, CHAT_12, GROUP_TITLE);
      await waitRows(page, 10, 'rows after legacy conflict seed reload');
      const conflicted = await waitApiMember(host.baseUrl, ownerToken, groupId, manifest.customerLinkMemberId,
        item => item.representativeStatus === 'PENDING' && item.conflict === true && item.memberType === 'representative',
        'member flagged with identity conflict (customer + representative)');
      assert.equal(conflicted.representativeVersion, 1);
      const conflictRepId = conflicted.representativeId;
      assert.ok(conflictRepId);
      assert.deepEqual(conflicted.indicators, { staff: false, staffActive: false, representative: true, customer: true, panelAccount: false });
      assert.equal(conflicted.panelAccount, null);

      const conflictRow = rowFor(page, 'نگار رضایی');
      await waitFor(async () => (await conflictRow.locator('.member-conflict-tag').count()) === 1, 'conflict amber tag rendered');
      assert.equal((await conflictRow.locator('.member-conflict-tag').innerText()).trim(), 'تعارض هویت');
      assert.equal(await conflictRow.locator('.member-conflict-tag').getAttribute('title'), CONFLICT_MESSAGE);
      assert.deepEqual((await typeCell(page, 'نگار رضایی').locator('.tag').allTextContents()).map(text => text.trim()),
        ['نمایندهٔ مشتری', 'تعارض هویت']);
      assert.equal((await typeCell(page, 'نگار رضایی').locator('small.member-indicators').innerText()).trim(),
        'نماینده: در انتظار دسترسی · پروفایل مشتری: 21');
      assert.equal(await page.locator('.member-panel .note.warn.member-conflict-note').count(), 1);
      const conflictNote = await page.locator('.member-panel .note.warn.member-conflict-note').innerText();
      assert.ok(conflictNote.includes('نگار رضایی') && conflictNote.includes(CONFLICT_MESSAGE));
      assert.equal(await page.locator('.member-panel .note.warn').count(), 2, 'seeded leave flag plus the conflict note');
      assert.equal(await conflictRow.locator(`select[name=rowRole${manifest.customerLinkMemberId}]`).isDisabled(), true);
      for (const label of ['ثبت نقش', 'اتصال به مشتری…', 'ثبت به‌عنوان نماینده', 'تأیید دسترسی نماینده', 'ایجاد/اتصال حساب پنل']) {
        const button = conflictRow.getByRole('button', { name: label, exact: true });
        assert.equal(await button.count(), 1, `conflict row keeps «${label}» visible`);
        assert.equal(await button.isDisabled(), true, `conflict row disables «${label}»`);
      }
      assert.equal(await conflictRow.getByRole('button', { name: 'نمایش سه سطح دسترسی', exact: true }).isDisabled(), false);

      // Conflict member access dialog: read-only planes, mutation buttons disabled, app plane read-only.
      const conflictDialog = await openAccessDialog(page, 'نگار رضایی');
      for (const label of ['اتصال به مشتری…', 'ثبت به‌عنوان نماینده', 'تأیید دسترسی نماینده', 'ایجاد/اتصال حساب پنل']) {
        const button = conflictDialog.getByRole('button', { name: label, exact: true });
        assert.equal(await button.count(), 1);
        assert.equal(await button.isDisabled(), true, `conflict access dialog disables «${label}»`);
      }
      assert.equal(await conflictDialog.getByRole('button', { name: 'بستن', exact: true }).isDisabled(), false);
      const conflictGroupText = await conflictDialog.locator('article[aria-label="دسترسی گروه تلگرام"]').innerText();
      for (const text of ['وضعیت نماینده', 'در انتظار دسترسی', 'عضویت این گروه جاری است', '21']) {
        assert.ok(conflictGroupText.includes(text), `conflict member group plane shows «${text}»`);
      }
      const conflictAppCard = conflictDialog.locator('article[aria-label="دسترسی اپ مشتری"]');
      assert.equal(await conflictAppCard.locator('ul.member-access-app-list li').count(), 0);
      assert.ok((await conflictAppCard.innerText()).includes(APP_READONLY_TEXT));
      assert.equal(await conflictAppCard.locator('input, select, textarea, button').count(), 0);
      assert.equal(await conflictDialog.locator('input, select, textarea').count(), 0);
      assertNoCredentialText(await conflictDialog.innerText(), 'access dialog (conflict member)');
      await closeAccessDialog(page, conflictDialog);

      // Real API fails closed for every mutation on the conflict member (Node paths; nothing changes).
      const roleConflict = await approveAndPost(host.baseUrl, `/api/groups/${groupId}/members/${manifest.customerLinkMemberId}/role`,
        { role: 1 }, ownerToken, ownerId);
      assert.equal(roleConflict.first.status, 403);
      assert.equal(roleConflict.first.json.approval.action, 'تعیین نقش عضو');
      assert.equal(roleConflict.retry.status, 400);
      assert.match(roleConflict.retry.json.error, /تعارض هویت/);
      const conflictAccessPath = `/api/groups/${groupId}/members/${manifest.customerLinkMemberId}/representative-access`;
      const grantConflict = await approveAndPost(host.baseUrl, conflictAccessPath,
        { action: 'grant', representativeId: conflictRepId, expectedVersion: 1 }, ownerToken, ownerId);
      assert.equal(grantConflict.first.status, 403);
      assert.equal(grantConflict.first.json.approval.action, 'اعطای دسترسی نماینده');
      assert.equal(grantConflict.retry.status, 400);
      assert.match(grantConflict.retry.json.error, /تعارض هویت/);
      const staffConflict = await approveAndPost(host.baseUrl, '/api/staff',
        { telegramUserId: String(manifest.customerLinkMemberId), displayName: 'نگار رضایی', role: 'operator', managerCustomers: [], managerGlobalEmergency: false },
        ownerToken, ownerId);
      assert.equal(staffConflict.first.status, 403);
      assert.equal(staffConflict.first.json.approval.action, 'ایجاد کاربر پنل');
      assert.equal(staffConflict.retry.status, 400);
      assert.match(staffConflict.retry.json.error, /تعارض هویت/);
      const linkConflict = await h.apiRequest(host.baseUrl, `/api/groups/${groupId}/members/${manifest.customerLinkMemberId}/customer-link`,
        { token: ownerToken, body: { customerId: profile21, expectedVersion: 2 } });
      assert.equal(linkConflict.status, 400);
      assert.match(linkConflict.json.error, /تعارض هویت/);
      const stillConflict = await apiMember(host.baseUrl, ownerToken, groupId, manifest.customerLinkMemberId);
      assert.equal(stillConflict.role, null);
      assert.equal(stillConflict.representativeStatus, 'PENDING');
      assert.equal(stillConflict.conflict, true);
      assert.equal(stillConflict.customerCode, '21');

      // Operator: read-only shell, no S-14/S-15 mutation controls, 403 on owner endpoints.
      operatorPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(operatorPanel);
      attachConsole(operatorPanel);
      const op = operatorPanel.page;
      await op.goto(env.baseUrl + '/');
      await h.waitForLogin(op);
      await h.login(op, operatorToken);
      await op.getByRole('heading', { name: 'صف پیام‌ها', level: 2, exact: true }).waitFor();
      await waitFor(() => countApi(operatorPanel, 'GET', '/api/state', 200) > 0, 'operator /api/state load');
      assert.equal(await op.locator('.rail-link').filter({ hasText: RAIL_LINK }).count(), 0, 'operator has no Groups tab');
      assert.equal(await op.locator('.rail-link').filter({ hasText: STAFF_TITLE }).count(), 0, 'operator has no Staff tab');
      assert.equal(await op.locator('.rail-link').filter({ hasText: 'مدیریت مشتریان' }).count(), 0, 'operator has no Customers tab');
      const forbiddenControls = ['اتصال به مشتری', 'قطع اتصال', 'رفع تعارض با تأیید مستقل', 'تأیید اتصال', 'ثبت عضویت', 'ثبت نقش',
        'به‌روزرسانی فهرست مدیران', 'ساخت کد عضویت (/member)', 'ثبت دسترسی فرستنده', 'لغو اتصال', 'ثبت به‌عنوان نماینده',
        'اتصال به مشتری…', 'نمایش سه سطح دسترسی', 'ایجاد/اتصال حساب پنل', 'تأیید دسترسی نماینده', 'لغو دسترسی نماینده'];
      for (const label of forbiddenControls) {
        assert.equal(await op.getByRole('button', { name: label, exact: true }).count(), 0, `operator has no «${label}» control`);
      }
      const opBell = op.getByRole('button', { name: BELL_LABEL, exact: true });
      await opBell.click();
      const popover = op.getByRole('dialog', { name: POPOVER_LABEL, exact: true });
      await popover.waitFor();
      await waitFor(async () => (await popover.locator('.bell-item').count()) === 1, 'operator sees the unacknowledged leave event');
      await op.keyboard.press('Escape');
      await waitFor(async () => (await popover.count()) === 0, 'Escape closes the operator popover');

      const opMembers = await h.apiRequest(host.baseUrl, `/api/groups/${groupId}/members?page=1&pageSize=100`, { token: operatorToken });
      assert.equal(opMembers.status, 200, 'operator can read the group-scoped member list via the real API');
      assert.equal(opMembers.json.total, 10);
      assert.ok(opMembers.json.items.every(item => item.panelAccount === null), 'operator list never carries panel-account details');
      assert.equal(memberById(opMembers.json, manifest.customerLinkMemberId).conflict, true);
      assert.equal(memberById(opMembers.json, manifest.customerLinkMemberId).memberType, 'representative');
      assert.equal(memberById(opMembers.json, manifest.rowRoleMemberId).memberType, 'staff');
      assert.equal(memberById(opMembers.json, manifest.ownerId).memberType, 'staff');
      assert.equal(memberById(opMembers.json, manifest.observedMemberId).role, 1);
      const opAccess = await h.apiRequest(host.baseUrl, accessPath(manifest.customerLinkMemberId), { token: operatorToken });
      assert.equal(opAccess.status, 403, 'three-plane access details are owner-only');
      const opRoles = await h.apiRequest(host.baseUrl, '/api/access/roles', { token: operatorToken });
      assert.equal(opRoles.status, 200, 'operator reads the read-only access role catalog');
      assert.deepEqual(opRoles.json.planes.map(plane => plane.label), PLANE_LABELS);
      const opForbidden = [
        [`/api/groups/${groupId}/members/${manifest.observedMemberId}/role`, { role: 2 }],
        [`/api/groups/${groupId}/members/${manifest.observedMemberId}/sender-access`, { enabled: true }],
        [conflictAccessPath, { action: 'grant', representativeId: conflictRepId, expectedVersion: 1 }],
        [`/api/groups/${groupId}/members/${manifest.customerLinkMemberId}/customer-link`, { customerId: profile21, expectedVersion: 2 }],
        ['/api/staff', { telegramUserId: '777099', displayName: 'اپراتور آزمایشی', role: 'operator', managerCustomers: [], managerGlobalEmergency: false }],
        [`/api/staff/${manifest.rowRoleMemberId}/access-key/issue`, { expectedVersion: 1 }],
        ['/api/groups/inventory', undefined],
        ['/api/groups/conflicts', undefined]
      ];
      for (const [apiPath, body] of opForbidden) {
        const response = await h.apiRequest(host.baseUrl, apiPath, { token: operatorToken, body });
        assert.equal(response.status, 403, `operator ${body === undefined ? 'GET' : 'POST'} ${apiPath} must be denied (${response.status})`);
      }
      assert.equal((await apiMember(host.baseUrl, ownerToken, groupId, manifest.observedMemberId)).role, 1, 'denied operator mutations changed nothing');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/staff', { token: ownerToken })).json.items.some(item => item.telegramUserId === '777099'), false);
      await operatorPanel.context.close();
      record.e07_3d = {
        conflictMember: manifest.customerLinkMemberId,
        conflictMessage: CONFLICT_MESSAGE,
        blockedMutations: ['role', 'representative-access', 'staff', 'customer-link'],
        operatorForbiddenControls: forbiddenControls.length,
        operatorForbiddenApi: opForbidden.length,
        operatorAccessStatus: opAccess.status
      };
    });

    await step('e2e-e07-4-restart-persistence-and-unchanged-static-keys', async () => {
      const configShaAfter = crypto.createHash('sha256').update(fs.readFileSync(configPath)).digest('hex');
      assert.equal(configShaAfter, configShaBefore, 'fixture config file was not modified by panel operations');

      // Close the owner page, restart the real host on the same disposable PostgreSQL database.
      await ownerPanel.context.close();
      await host.stop();
      host = await h.startPolicyHost(env);
      assert.equal(host.ready, true, 'real host restarted against the same disposable PostgreSQL database');

      // Existing static keys and authorization unchanged after restart.
      for (const [role, token] of [['owner', ownerToken], ['operator', operatorToken], ['accountant', accountantToken],
        ['manager', managerToken], ['support', supportToken]]) {
        const probe = await h.apiRequest(host.baseUrl, '/api/state', { token });
        assert.equal(probe.status, 200, `${role} static key still works after restart`);
        assert.equal(probe.json.role, role);
        if (role === 'manager') assert.equal(probe.json.state, undefined);
      }
      assert.equal((await h.apiRequest(host.baseUrl, '/api/staff', { token: operatorToken })).status, 403);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/groups/inventory', { token: operatorToken })).status, 403);

      const ownerState = await h.apiRequest(host.baseUrl, '/api/state', { token: ownerToken });
      assert.equal(ownerState.status, 200);
      const snapshot = ownerState.json.state;
      assert.equal(snapshot.orders.length, baseline.orders, 'no financial order created across the session');
      assert.equal(snapshot.entries.length, baseline.entries, 'no entry created across the session');
      assert.equal(snapshot.messages.length, baseline.messages, 'no message row changed across the session');
      assert.equal(snapshot.receiveRequests.length, baseline.receiveRequests, 'no receive request changed across the session');
      const kimiaAfter = await fetch(host.baseUrl + '/__test/kimia/calls');
      assert.deepEqual((await kimiaAfter.json()).calls, [], 'no mock Kimia financial operation during the journey');

      const inv = await inventory(host.baseUrl, ownerToken);
      assert.deepEqual(inv.conflicts, [], 'no conflict remains after explicit resolution');
      const connected = Object.fromEntries(inv.connected.map(row => [row.customerCode, row]));
      assert.deepEqual(Object.keys(connected).sort(), ['12', '21', '31']);
      assert.deepEqual({
        c12: [connected['12'].chatId, connected['12'].bindingVersion],
        c21: [connected['21'].chatId, connected['21'].bindingVersion],
        c31: [connected['31'].chatId, connected['31'].bindingVersion]
      }, {
        c12: [CHAT_12, 1],
        c21: [CONFLICT_A, 2],
        c31: [GROUP_B, 1]
      }, 'all connected group bindings persisted across the real host restart');
      assert.deepEqual(inv.discovered.map(row => row.chatId).sort(), ['-1403', '-1451']);
      assert.ok(inv.discovered.every(row => row.currentlyMember === true));
      assert.equal(inv.pendingChallenges.length, 3);

      const summary = await pilotSummary(host.baseUrl);
      assert.deepEqual(summary.archivedGroups.map(entry => `${entry.chatId}:${entry.customer}:${entry.reason}`).sort(),
        ['-1402:21:conflict_resolution', '-1403:21:conflict_resolution', '-1451:31:revoke'],
        'archived snapshots persisted across restart (no channel record discarded)');
      assert.deepEqual(summary.archivedGroups.find(entry => entry.chatId === CONFLICT_B).roles, { '102': 1 });
      assert.deepEqual(summary.archivedGroups.find(entry => entry.chatId === CONFLICT_B).members, ['101', '202']);
      assert.deepEqual(summary.bindings.filter(entry => entry.chatId === GROUP_A).map(entry => entry.revoked), [true]);
      assert.ok(summary.telegramSentChats.every(id => id === String(ownerId)),
        `only private synthetic approval messages were sent: ${summary.telegramSentChats.join(',')}`);

      // Directory entries and issued key persist; no raw key in list or state.
      const staff = await h.apiRequest(host.baseUrl, '/api/staff', { token: ownerToken });
      assert.equal(staff.status, 200);
      assertNoSecretInJson(staff.json, 'GET /api/staff after restart', { staffList: true });
      assertNoRawKey(staff.json, managerKey, 'GET /api/staff after restart');
      for (const id of legacyIds) {
        const item = staff.json.items.find(entry => entry.telegramUserId === id);
        assert.equal(item.source, 'legacy-config', `legacy ${id} remains untouched config staff`);
        assert.equal(item.active, true);
      }
      const managerStaff = staff.json.items.find(item => item.telegramUserId === String(manifest.rowRoleMemberId));
      assert.equal(managerStaff.source, 'directory');
      assert.equal(managerStaff.displayName, 'رضا کاظمی');
      assert.equal(managerStaff.roleKey, 'manager');
      assert.deepEqual(managerStaff.managerCustomers, ['12']);
      assert.equal(managerStaff.active, true);
      assert.equal(managerStaff.hasAccessKey, true);
      assert.equal(managerStaff.version, staffVersionAfterIssue);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/state', { token: managerKey })).status, 200, 'directory Manager key still works after restart');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/dashboard?customer=12', { token: managerKey })).status, 200);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/dashboard?customer=21', { token: managerKey })).status, 403);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/staff', { token: managerKey })).status, 403);
      assertNoRawKey(ownerState.json, managerKey, 'GET /api/state after restart');

      // Member actions persist from PostgreSQL.
      const members = await h.apiRequest(host.baseUrl, `/api/groups/${groupId}/members?page=1&pageSize=100`, { token: ownerToken });
      assert.equal(members.status, 200);
      assert.equal(members.json.total, 10);
      assertNoSecretInJson(members.json, 'GET members after restart');
      const restoredRole = memberById(members.json, manifest.observedMemberId);
      assert.equal(restoredRole.role, 1, 'role assignment persisted across real host restart');
      assert.equal(restoredRole.memberType, 'unclassified');
      assert.equal(restoredRole.senderAccess, false, 'sender revoke persisted');
      const restoredLeft = memberById(members.json, manifest.leftMemberId);
      assert.equal(restoredLeft.role, 1, 'leave never auto-revoked the legacy role across restart');
      assert.ok(restoredLeft.flaggedAt);
      const restoredRep = memberById(members.json, manifest.representativeCandidateId);
      assert.equal(restoredRep.representativeStatus, 'REVOKED');
      assert.equal(restoredRep.memberType, 'unclassified');
      assert.equal(restoredRep.senderAccess, false);
      const restoredConflict = memberById(members.json, manifest.customerLinkMemberId);
      assert.equal(restoredConflict.conflict, true, 'identity conflict stays flagged (never auto-resolved)');
      assert.equal(restoredConflict.representativeStatus, 'PENDING');
      assert.equal(restoredConflict.memberType, 'representative');
      assert.equal(restoredConflict.customerCode, '21');
      const restoredStaff = memberById(members.json, manifest.rowRoleMemberId);
      assert.equal(restoredStaff.memberType, 'staff');
      assert.deepEqual(restoredStaff.panelAccount, {
        telegramUserId: String(manifest.rowRoleMemberId), role: 3, active: true, source: 'directory'
      });

      // Audit rows persisted and carry no raw key/64-hex staff secrets.
      const activity = snapshot.activity ?? [];
      const kinds = new Set(activity.map(item => String(item.kind)));
      for (const kind of ['chat_observed', 'group_link', 'group_revoke', 'group_archived', 'group_conflict_resolved',
        'membership_change', 'customer_sender', 'staff_created', 'staff_key_issued', 'sensitive_approval']) {
        assert.ok(kinds.has(kind), `audit contains ${kind}`);
      }
      const staffActivity = activity.filter(item => String(item.kind).startsWith('staff_'));
      const staffActivityText = JSON.stringify(staffActivity);
      assert.match(staffActivityText, /staff_created/);
      assert.match(staffActivityText, /staff_key_issued/);
      assert.equal(/[0-9a-f]{64}/i.test(staffActivityText), false, 'staff audit rows never store a 64-hex key or hash');
      assertNoRawKey(staffActivity, managerKey, 'staff audit rows');
      assertNoRawKey(snapshot, managerKey, 'GET /api/state snapshot');
      assertNoRawKey(await (await h.apiRequest(host.baseUrl, `/api/groups/${groupId}/members/${manifest.rowRoleMemberId}/access`, { token: ownerToken })).json,
        managerKey, 'member access after restart');
      assert.equal(consoleTexts.some(text => text.includes(managerKey)), false, 'console never logs the raw issue key');

      // Post-restart UI: persisted bindings/archived/discovered/member actions render from the real API.
      afterOwner = await h.openPanel(browser, host.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(afterOwner);
      attachConsole(afterOwner);
      attachApprovalDialogs(afterOwner.page);
      await ownerLoginPanel(afterOwner, ownerToken, host.baseUrl);
      const afterPage = afterOwner.page;
      await selectGroups(afterPage);
      for (const chatId of [CHAT_12, GROUP_B, CONFLICT_A]) {
        await connectedRow(afterPage, chatId).waitFor();
      }
      assert.equal(await afterPage.locator('.groups-conflicts').count(), 0, 'no conflict panel after explicit resolution/restart');
      assert.equal(await afterPage.locator('.groups-discovered tbody tr').count(), 2, 'two discovered groups after restart');
      await discoveredRow(afterPage, GROUP_A).waitFor();
      await discoveredRow(afterPage, CONFLICT_B).waitFor();
      await openMemberView(afterPage, CHAT_12, GROUP_TITLE);
      await waitRows(afterPage, 10, 'rows after restart');
      assert.equal((await typeCell(afterPage, 'رضا کاظمی').locator('.tag').first().innerText()).trim(), 'کارمند');
      assert.equal((await typeCell(afterPage, 'نگار رضایی').locator('.tag').first().innerText()).trim(), 'نمایندهٔ مشتری');
      assert.equal(await afterPage.locator('.member-panel .member-conflict-tag').count(), 1);
      assert.equal(await afterPage.locator('.member-panel .note.warn.member-conflict-note').count(), 1);
      assert.equal(await afterPage.locator('.member-panel .note.warn').count(), 2);
      assert.equal((await rowFor(afterPage, 'مریم احمدی').locator('td[data-l="نقش فعلی"] .tag').innerText()).trim(), 'اپراتور');
      assert.ok((await rowFor(afterPage, 'سارا محمدی').locator('td[data-l="اتصال مشتری"]').innerText()).includes('نماینده: لغو شده'));
      assert.equal((await rowFor(afterPage, 'حسین کریمی').locator('td[data-l="نقش فعلی"] .tag').innerText()).trim(), 'اپراتور',
        'left member role remains visible after restart (no auto-revoke)');
      assertNoCredentialText(await afterPage.locator('.member-panel').innerText(), 'member panel after restart');
      assertNoRawKey(await afterPage.content(), managerKey, 'owner post-restart DOM');
      record.e07_4 = {
        restartPersisted: true,
        connected: Object.fromEntries(Object.entries(connected).map(([code, row]) => [code, `${row.chatId}:v${row.bindingVersion}`])),
        discovered: inv.discovered.map(row => row.chatId).sort(),
        archived: summary.archivedGroups.length,
        staticKeysUnchanged: true,
        memberActionsPersisted: true,
        directoryKeyWorks: true,
        financialUnchanged: true
      };
    });

    await step('e2e-e07-5-audit-secrets-visual-zero-interception', async () => {
      const page = afterOwner.page;
      // Audit evidence / no secrets in API, DOM, console or request bodies.
      const ownerState = await h.apiRequest(host.baseUrl, '/api/state', { token: ownerToken });
      const activity = ownerState.json.state.activity ?? [];
      const kinds = new Set(activity.map(item => String(item.kind)));
      for (const kind of ['chat_observed', 'group_link', 'group_revoke', 'group_archived', 'group_conflict_resolved',
        'membership_change', 'customer_sender', 'staff_created', 'staff_key_issued', 'sensitive_approval']) {
        assert.ok(kinds.has(kind), `audit contains ${kind}`);
      }
      assertNoRawKey(ownerState.json, managerKey, 'GET /api/state final');
      assertNoRawKey(await page.content(), managerKey, 'final owner DOM');
      assert.equal(consoleTexts.some(text => text.includes(managerKey)), false, 'console never logs the raw issue key');
      assert.equal(ownerTrack.requests.some(entry => (entry.postData ?? '').includes(managerKey)), false,
        'raw key is never sent in a browser request body');
      assertNoCredentialText(await page.locator('.member-panel').innerText(), 'final member panel');
      const memberPanelText = await page.locator('.member-panel').innerText();
      assert.equal(memberPanelText.includes(conflictVersion), false, 'conflict version digest is not rendered in the DOM');
      for (const apiPath of [`/api/groups/${groupId}/members?page=1&pageSize=100`,
        `/api/groups/${groupId}/members/${manifest.rowRoleMemberId}/access`, '/api/staff']) {
        const response = await h.apiRequest(host.baseUrl, apiPath, { token: ownerToken });
        assert.equal(response.status, 200);
        assertNoSecretInJson(response.json, `final ${apiPath}`, { staffList: apiPath === '/api/staff' });
        assertNoRawKey(response.json, managerKey, `final ${apiPath}`);
      }
      const summary = await pilotSummary(host.baseUrl);
      assertNoRawKey(summary, managerKey, 'final pilot summary');

      // Audit rows persisted; staff audit rows have no key/hash.
      const staffActivity = activity.filter(item => String(item.kind).startsWith('staff_'));
      assert.equal(/[0-9a-f]{64}/i.test(JSON.stringify(staffActivity)), false, 'staff audit rows never store a 64-hex key or hash');
      assertNoRawKey(activity, managerKey, 'final audit rows');

      // Visual sweep: member panel + groups list across desktop/tablet/mobile and light/dark.
      const viewports = [[1440, 900], [1024, 768], [768, 1024], [390, 844]];
      const checks = [];
      await page.evaluate(() => document.fonts.ready);
      const fontOk = await page.evaluate(() => document.fonts.check('14px Vazirmatn'));
      assert.equal(fontOk, true, 'Vazirmatn font is loaded');
      assert.equal(await page.evaluate(() => document.documentElement.dir), 'rtl');
      fs.mkdirSync(shotsDir, { recursive: true });
      for (const [width, height] of viewports) {
        await page.setViewportSize({ width, height });
        for (const scheme of ['light', 'dark']) {
          await page.emulateMedia({ colorScheme: scheme });
          await delay(120);
          const metrics = await page.evaluate(() => ({
            scrollWidth: document.documentElement.scrollWidth,
            clientWidth: document.documentElement.clientWidth,
            dark: matchMedia('(prefers-color-scheme: dark)').matches,
            background: getComputedStyle(document.body).backgroundColor
          }));
          assert.ok(metrics.scrollWidth <= metrics.clientWidth + 1,
            `owner member panel overflows at ${width}px ${scheme}: ${JSON.stringify(metrics)}`);
          assert.equal(metrics.dark, scheme === 'dark', `color scheme ${scheme} active at ${width}px`);
          if (scheme === 'dark') assert.notEqual(metrics.background, 'rgb(244, 241, 234)', 'dark surface is not the light paper color');
          const shot = path.join(shotsDir, `owner-member-${width}-${scheme}.png`);
          await page.screenshot({ path: shot, fullPage: false });
          record.screenshots.push(shot);
          checks.push({ screen: 'member', width, scheme, overflow: metrics.scrollWidth - metrics.clientWidth });
        }
      }
      // Access dialog fits the narrow dark viewport without horizontal overflow.
      await page.setViewportSize({ width: 390, height: 844 });
      await page.emulateMedia({ colorScheme: 'dark' });
      const dialog = await openAccessDialog(page, 'نگار رضایی');
      await delay(120);
      const dialogMetrics = await page.evaluate(() => ({
        scrollWidth: document.documentElement.scrollWidth,
        clientWidth: document.documentElement.clientWidth
      }));
      assert.ok(dialogMetrics.scrollWidth <= dialogMetrics.clientWidth + 1,
        `access dialog overflows at 390px dark: ${JSON.stringify(dialogMetrics)}`);
      const dialogShot = path.join(shotsDir, 'owner-access-dialog-390-dark.png');
      await page.screenshot({ path: dialogShot, fullPage: false });
      record.screenshots.push(dialogShot);
      await closeAccessDialog(page, dialog);

      // Groups list visual sweep after restart.
      await backToList(page);
      await delay(120);
      for (const [width, height] of viewports) {
        await page.setViewportSize({ width, height });
        for (const scheme of ['light', 'dark']) {
          await page.emulateMedia({ colorScheme: scheme });
          await delay(120);
          const metrics = await page.evaluate(() => ({
            scrollWidth: document.documentElement.scrollWidth,
            clientWidth: document.documentElement.clientWidth
          }));
          assert.ok(metrics.scrollWidth <= metrics.clientWidth + 1,
            `owner groups list overflows at ${width}px ${scheme}: ${JSON.stringify(metrics)}`);
          const shot = path.join(shotsDir, `owner-groups-${width}-${scheme}.png`);
          await page.screenshot({ path: shot, fullPage: false });
          record.screenshots.push(shot);
          checks.push({ screen: 'groups', width, scheme, overflow: metrics.scrollWidth - metrics.clientWidth });
        }
      }
      await page.setViewportSize({ width: 1440, height: 900 });
      await page.emulateMedia({ colorScheme: 'light' });
      const groupsText = await page.locator('.groups-screen').innerText();
      assert.ok(groupsText.includes(PAGE_HEADING));
      assert.ok(groupsText.includes(S14_COPY));
      assertNoCredentialText(groupsText, 'final groups screen');

      // Zero /api/** interception, loopback only, clean console/page errors on every panel.
      await waitFor(() => ownerTrack.responses.filter(entry => entry.status === 403).every(entry => entry.body !== null),
        'tracked approval challenge response bodies');
      const trackedChallenges = ownerTrack.responses.filter(entry => entry.status === 403);
      const verifiedChallengeKeys = new Set();
      for (const entry of trackedChallenges) {
        assert.equal(entry.method, 'POST', `403 challenge on tracked path must be a sensitive POST (${entry.path})`);
        assert.ok(entry.body && (entry.body.approvalRequired === true || entry.body.approvalPending === true),
          `403 on ${entry.path} is a verified real approval challenge`);
        verifiedChallengeKeys.add(`${entry.method} ${entry.path}`);
      }
      let excludedChallenges = 0;
      let excludedWrongToken = 0;
      const wrongPanelVerified401 = wrongPanel.failedResponses.filter(entry => entry.method === 'GET' &&
        entry.path === '/api/state' && entry.status === 401 && entry.hasAuth).length;
      for (const current of panels) {
        let removedChallenge = 0;
        let removedWrong = 0;
        current.failedResponses = current.failedResponses.filter(entry => {
          if (entry.status === 403 && verifiedChallengeKeys.has(`${entry.method} ${entry.path}`)) {
            removedChallenge += 1;
            return false;
          }
          if (current === wrongPanel && entry.method === 'GET' && entry.path === '/api/state' &&
            entry.status === 401 && entry.hasAuth) {
            removedWrong += 1;
            return false;
          }
          return true;
        });
        excludedChallenges += removedChallenge;
        if (current === wrongPanel) excludedWrongToken = removedWrong;
        h.assertClean(current);
        assert.equal(current.interceptCalls.length, 0, 'zero page.route interception registered');
        assert.ok(current.api.length > 0, 'browser issued real API calls');
        assert.ok(current.api.every(entry => entry.origin === current.baseUrl || entry.origin === env.baseUrl),
          'all /api calls hit the loopback real host');
      }
      assert.equal(excludedChallenges, trackedChallenges.length, 'only verified real approval-challenge 403s are excluded');
      assert.equal(excludedWrongToken, wrongPanelVerified401, 'only verified wrong-token 401 responses are excluded');
      assert.ok(excludedWrongToken >= 1, 'at least one verified wrong-token 401 response was excluded');
      const promptDialogs = dialogs.filter(entry => !entry.retryPrompt && entry.type === 'prompt');
      assert.equal(promptDialogs.length, 11, 'eleven UI mutations used the existing approval prompt');
      assert.ok(promptDialogs.every(entry => entry.controlOk), 'every approval prompt was confirmed through the synthetic private chat');
      assert.equal(dialogs.filter(entry => entry.type !== 'prompt').length, 0, 'no native confirm dialogs were required');
      record.e07_5 = {
        auditKinds: [...kinds].sort(),
        staticInterceptionHits: 0,
        runtimeInterceptCalls: 0,
        apiCalls: panels.reduce((sum, current) => sum + current.api.length, 0),
        challenge403: excludedChallenges,
        wrongToken401: excludedWrongToken,
        approvalPrompts: promptDialogs.length,
        panels: panels.length,
        visualChecks: checks.length,
        dialogOverflow: dialogMetrics.scrollWidth - dialogMetrics.clientWidth,
        fontOk,
        rtl: true
      };
    });

    record.dialogs = dialogs.map(entry => ({
      type: entry.type, message: entry.message, controlOk: entry.controlOk, retryPrompt: !!entry.retryPrompt
    }));
    for (const entry of results) record.steps.push(entry);
    record.passed = results.filter(entry => entry.status === 'pass').length;
    record.total = results.length;
    const reportFile = h.writeReport(NAME, record);
    console.log(`${NAME}: ${record.passed}/${record.total} passed`);
    console.log(`report: ${reportFile}`);
  } catch (error) {
    console.error(error.stack || error.message);
    if (results.length) {
      record.steps = results;
      record.passed = results.filter(entry => entry.status === 'pass').length;
      record.total = results.length;
      record.failure = error.message;
      try { console.log(`report: ${h.writeReport(NAME, record)}`); } catch { /* ignore report failure */ }
    }
    process.exitCode = 1;
  } finally {
    for (const current of panels) await current.context.close().catch(() => {});
    if (browser) await browser.close().catch(() => {});
    if (host) await host.stop().catch(() => {});
    if (env) await env.cleanup();
  }
})();