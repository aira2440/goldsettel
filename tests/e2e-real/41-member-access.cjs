'use strict';
// C11U4 — S-15 member identity classification and three-plane access UI (L3-real).
// Real Chromium → real application host (loopback Kestrel relay in front of the real
// Program/API host) → disposable PostgreSQL. No /api/** interception.
//
// The owner panel actions that mutate identity/access are guarded by the real independent
// Telegram approval provider. As in 23-group-members, the test-only host bridge
// (tests/GoldSettle.Tests/RealE2EPolicyHost.cs) replaces only the outbound Telegram
// transport with a synthetic in-process handler; every browser /api/** request reaches
// the real API host and the disposable PostgreSQL database.
//
// E2E-C11U4-1: owner sees member classification tags (staff/representative/customer/unclassified),
//             indicators, the exact three-plane legend/note and the owner-only three-plane
//             access dialog from the real API/PG (legacy-config staff + unclassified members).
// E2E-C11U4-2: role assign, sender toggle, representative register/grant/revoke through the
//             existing Telegram-based independent approval flow; PG persistence after reload.
// E2E-C11U4-3: create panel staff account from a member (Manager priority) via C11B POST /api/staff
//             → type «کارمند» + panelAccount; key issued from S-16 then the member logs in with
//             the 64-char key; no username/password/passkey anywhere.
// E2E-C11U4-4: conflict member blocked (UI disabled + real API conflict guard); operator read-only;
//             app plane read-only/no secrets; dark/mobile/no overflow; zero /api/** interception.
//
// Run:
//   GOLDSETTLE_TEST_PG=<disposable server> NODE_PATH=<playwright folder> \
//   CHROMIUM_PATH=<chrome/chromium> node tests/e2e-real/41-member-access.cjs
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const h = require('./lib/harness.cjs');

const NAME = '41-member-access';
const GROUP_TITLE = 'گروه آزمایشی مصنوعی';
const LEGEND_TITLE = 'سه سطح دسترسی جدا از هم';
const LEGEND_NOTE = 'عضویت یا مشاهده در گروه هیچ دسترسی ایجاد نمی‌کند؛ هر دسترسی فقط با اقدام صریح مالک و تأیید مستقل در پنل اعطا یا لغو می‌شود.';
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
const BELL_LABEL = 'اعلان‌های عضویت';
const POPOVER_LABEL = 'اعلان‌های عضویت';
const CREDENTIAL_FIELDS = ['نام کاربری', 'گذرواژه', 'رمز عبور', 'پسکی', 'passkey', 'WebAuthn'];
const ACCESS_DIALOG_NAME = 'سه سطح دسترسی عضو';
const STAFF_DIALOG_NAME = 'ایجاد/اتصال حساب پنل';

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
      path: url.pathname,
      search: url.search,
      approval: request.headers()['x-goldsettle-approval'] || null,
      postData: request.postData()
    });
  });
  page.on('response', response => {
    const url = new URL(response.url());
    if (!wanted.has(url.pathname)) return;
    const entry = { path: url.pathname, status: response.status(), body: null };
    responses.push(entry);
    response.json().then(body => { entry.body = body; }).catch(() => { entry.body = null; });
  });
  return { requests, responses };
}

const pathRequests = (track, apiPath) => track.requests.filter(entry => entry.path === apiPath);
const pathResponses = (track, apiPath) => track.responses.filter(entry => entry.path === apiPath);

// Opens a member-table row by its displayed name.
function rowFor(page, name) {
  return page.locator('.member-panel table.r-table tbody tr').filter({ hasText: name });
}
const typeCell = (page, name) => rowFor(page, name).locator('td[data-l="نوع عضو"]');

async function waitRows(page, count, label) {
  await waitFor(async () => (await page.locator('.member-panel table.r-table tbody tr').count()) === count, label);
}

async function selectMemberPanel(page) {
  await page.locator('.rail-link').filter({ hasText: 'اتصال گروه‌ها' }).click();
  await page.getByRole('heading', { name: `اعضای مشاهده‌شده · ${GROUP_TITLE}` }).waitFor();
}

async function ownerLogin(panel, token, baseUrl) {
  const page = panel.page;
  await page.goto(baseUrl + '/');
  await h.waitForLogin(page);
  await h.login(page, token);
  await page.locator('.rail-link').filter({ hasText: 'اتصال گروه‌ها' }).waitFor();
  await waitFor(() => countApi(panel, 'GET', '/api/state', 200) > 0, 'owner /api/state load');
}

async function operatorLogin(panel, token, baseUrl) {
  const page = panel.page;
  await page.goto(baseUrl + '/');
  await h.waitForLogin(page);
  await h.login(page, token);
  await page.getByRole('heading', { name: 'مرکز عملیات GoldSettle', level: 1 }).waitFor();
  await page.getByRole('button', { name: BELL_LABEL, exact: true }).waitFor();
  await waitFor(() => countApi(panel, 'GET', '/api/state', 200) > 0, 'operator /api/state load');
}

// Completes a panel/customer-sensitive POST through the real independent Telegram approval:
// first call without approval header -> 403 approvalRequired, synthetic private /approve
// message from the actor via the test-only control path, identical retry with the header.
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

function assertNoSecretInJson(value, label) {
  const text = JSON.stringify(value);
  assert.ok(!/[0-9a-f]{64}/i.test(text), `${label}: must not expose a 64-hex key or hash`);
  assert.ok(!/tokenSha256|"accessKey"\s*:|"hash"\s*:|"password"\s*:|"passkey"\s*:|recoveryCode/i.test(text),
    `${label}: must not expose credential fields`);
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
  let operatorPanel;
  let afterOwner;
  let managerPanel;
  const panels = [];
  const record = { scenario: 'E2E-C11U4-1..4', task: 'C11U4', steps: [], screenshots: [] };
  const dialogs = [];
  const shotsDir = path.join(os.tmpdir(), 'gs-c11u4-shots');
  try {
    env = await h.createEnvironment();
    browser = await h.launch();
    const manifest = env.manifest;
    const ownerToken = manifest.ownerToken;
    const operatorToken = manifest.operatorToken;
    const ownerId = manifest.ownerId;
    const groupId = manifest.groupChatId;
    const profile21 = manifest.customerLinkProfileId;
    const profile12 = manifest.customerProfileId;
    const accessPath = id => `/api/groups/${groupId}/members/${id}/access`;
    record.fixture = {
      panelPort: manifest.panelPort,
      database: manifest.database,
      groupChatId: groupId,
      stageSourceSha256: manifest.stageSourceSha256
    };

    await step('static-zero-api-interception', async () => {
      const hits = h.scanForApiRouteInterception();
      assert.deepEqual(hits, [], `tests/e2e-real must not register page.route for /api/: ${hits.join('; ')}`);
      record.staticInterceptionHits = hits.length;
    });

    const baseline = {};
    await step('start-real-host-against-disposable-postgresql', async () => {
      host = await h.startPolicyHost(env);
      assert.equal(host.ready, true);
      assert.equal(host.port, env.port, 'host relay listens on the fixture loopback port');
      assert.ok(fs.existsSync(path.join(manifest.dataPath, 'store.postgres')), 'PostgreSQL activation marker missing');

      const ownerState = await h.apiRequest(host.baseUrl, '/api/state', { token: ownerToken });
      assert.equal(ownerState.status, 200, `owner token must reach the real API (${ownerState.status})`);
      assert.equal(ownerState.json.role, 'owner');
      const group = ownerState.json.state.groups.find(item => item.chatId === groupId);
      assert.ok(group, 'seeded connected group is returned by /api/state');
      assert.equal(group.title, GROUP_TITLE);
      assert.equal(group.roles[String(manifest.operatorId)], 1, 'seeded operator keeps Operator role');
      baseline.orders = ownerState.json.state.orders.length;
      baseline.entries = ownerState.json.state.entries.length;
      baseline.bindings = ownerState.json.state.bindings.length;

      const members = await h.apiRequest(host.baseUrl, `/api/groups/${groupId}/members?page=1&pageSize=100`, { token: ownerToken });
      assert.equal(members.status, 200);
      assert.equal(members.json.total, 8, 'five seeded observed members plus three legacy staff observations');
      assertNoSecretInJson(members.json, 'GET members (owner)');

      const legacy = [[manifest.ownerId, 0, 'کارمند فعال (پیکربندی) · نقش پنل: مالک', 'مالک'],
        [manifest.operatorId, 1, 'کارمند فعال (پیکربندی) · نقش پنل: اپراتور', 'اپراتور'],
        [manifest.managerId, 3, 'کارمند فعال (پیکربندی) · نقش پنل: مدیر', 'مدیر']];
      for (const [id, role, , ] of legacy) {
        const item = memberById(members.json, id);
        assert.ok(item, `legacy staff observation ${id} listed`);
        assert.equal(item.source, 'legacy_grant');
        assert.equal(item.memberType, 'staff');
        assert.deepEqual(item.indicators, { staff: true, staffActive: true, representative: false, customer: false, panelAccount: false });
        assert.equal(item.conflict, false);
        assert.equal(item.panelAccount.telegramUserId, String(id), 'owner list exposes the legacy-config panel account');
        assert.equal(item.panelAccount.role, role);
        assert.equal(item.panelAccount.active, true);
        assert.equal(item.panelAccount.source, 'legacy-config');
      }
      for (const id of [manifest.observedMemberId, manifest.leftMemberId, manifest.customerLinkMemberId,
        manifest.representativeCandidateId, manifest.rowRoleMemberId]) {
        const item = memberById(members.json, id);
        assert.equal(item.memberType, 'unclassified');
        assert.deepEqual(item.indicators, { staff: false, staffActive: false, representative: false, customer: false, panelAccount: false });
        assert.equal(item.conflict, false);
        assert.equal(item.panelAccount, null);
        assert.equal(item.representativeStatus, null);
      }

      // Operator list is readable but the panel-account details are owner-only.
      const operatorMembers = await h.apiRequest(host.baseUrl, `/api/groups/${groupId}/members?page=1&pageSize=100`, { token: operatorToken });
      assert.equal(operatorMembers.status, 200, 'operator can read the group-scoped member list via the real API');
      assert.equal(operatorMembers.json.total, 8);
      assert.ok(operatorMembers.json.items.every(item => item.panelAccount === null), 'panelAccount is owner-only');
      assert.equal(memberById(operatorMembers.json, manifest.ownerId).memberType, 'staff', 'classification fields stay readable for the operator');
      assert.equal(memberById(operatorMembers.json, manifest.observedMemberId).memberType, 'unclassified');

      // Owner-only three-plane read model for an unclassified member.
      const access = await h.apiRequest(host.baseUrl, accessPath(manifest.observedMemberId), { token: ownerToken });
      assert.equal(access.status, 200);
      assertNoSecretInJson(access.json, 'GET member access (owner)');
      assert.equal(access.json.member.userId, manifest.observedMemberId);
      assert.equal(access.json.member.displayName, 'مریم احمدی');
      assert.equal(access.json.memberType, 'unclassified');
      assert.equal(access.json.conflict, false);
      assert.equal(access.json.planes.telegramGroup.role, null);
      assert.equal(access.json.planes.telegramGroup.senderAccess, false);
      assert.equal(access.json.planes.telegramGroup.representativeStatus, null);
      assert.equal(access.json.planes.webPanel.linked, false);
      assert.equal(access.json.planes.webPanel.displayName, null);
      // The real E2E host keeps customer-app simulation disabled while a Telegram token is
      // configured (RealE2EPolicyHost.cs): the app plane is reported read-only and empty.
      assert.equal(access.json.planes.customerApp.simulationEnabled, false);
      assert.deepEqual(access.json.planes.customerApp.accounts, []);

      const operatorAccess = await h.apiRequest(host.baseUrl, accessPath(manifest.observedMemberId), { token: operatorToken });
      assert.equal(operatorAccess.status, 403, 'three-plane access read model is owner-only');
      const rolesOwner = await h.apiRequest(host.baseUrl, '/api/access/roles', { token: ownerToken });
      assert.equal(rolesOwner.status, 200);
      assert.equal(rolesOwner.json.planes.length, 3);

      record.baseline = {
        members: members.json.total,
        operatorPanelAccounts: operatorMembers.json.items.filter(item => item.panelAccount === null).length,
        ownerAccessStatus: access.status,
        operatorAccessStatus: operatorAccess.status,
        orders: baseline.orders,
        entries: baseline.entries
      };
    });

    let ownerTrack;
    await step('owner-login-groups-member-panel', async () => {
      ownerPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(ownerPanel);
      const page = ownerPanel.page;
      ownerTrack = trackCalls(page, [
        '/api/staff',
        '/api/customer-sender',
        `/api/groups/${groupId}/members/${manifest.observedMemberId}/role`,
        `/api/groups/${groupId}/members/${manifest.representativeCandidateId}/representative`,
        `/api/groups/${groupId}/members/${manifest.representativeCandidateId}/representative-access`,
        `/api/groups/${groupId}/members/${manifest.customerLinkMemberId}/customer-link`,
        `/api/groups/${groupId}/members/${manifest.customerLinkMemberId}/representative`,
        `/api/groups/${groupId}/members/${manifest.customerLinkMemberId}/representative-access`,
        accessPath(manifest.ownerId), accessPath(manifest.operatorId), accessPath(manifest.managerId),
        accessPath(manifest.observedMemberId), accessPath(manifest.representativeCandidateId),
        accessPath(manifest.customerLinkMemberId), accessPath(manifest.rowRoleMemberId)
      ]);
      page.on('dialog', async dialog => {
        if (dialog.type() !== 'prompt') { await dialog.accept(); return; }
        const command = dialog.defaultValue();
        const message = dialog.message();
        const alreadyApproved = dialogs.some(entry => entry.command === command && entry.controlOk);
        let controlOk = true;
        if (!alreadyApproved) {
          const response = await fetch(env.baseUrl + '/__test/telegram/approve', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ command, userId: ownerId })
          }).catch(error => ({ ok: false, status: 0, error }));
          controlOk = response.ok;
          dialogs.push({ command, message, controlOk, controlStatus: response.status });
          if (!controlOk) { await dialog.dismiss().catch(() => {}); return; }
        } else {
          dialogs.push({ command, message, controlOk: true, retryPrompt: true });
        }
        await dialog.accept().catch(() => {});
      });
      await ownerLogin(ownerPanel, ownerToken, env.baseUrl);
      await selectMemberPanel(page);
      await waitRows(page, 8, 'eight member rows rendered');
      record.ownerPanel = { rows: 8 };
    });

    await step('e2e-c11u4-1-owner-classification-legend-and-access-dialog', async () => {
      const page = ownerPanel.page;

      // Table header adds the exact «نوع عضو» column while keeping the S-01 columns.
      const headers = (await page.locator('.member-panel table.r-table thead th').allTextContents()).map(text => text.trim());
      assert.deepEqual(headers, HEADERS, 'member table header keeps S-01 columns and adds «نوع عضو»');

      // Three-plane legend with the exact section 8 labels, descriptions and note.
      const legend = page.locator('.member-panel .member-legend');
      assert.equal(await legend.count(), 1);
      assert.equal(await legend.getAttribute('aria-label'), 'راهنمای سه سطح دسترسی');
      assert.equal((await legend.locator('h4').innerText()).trim(), LEGEND_TITLE);
      const legendTags = (await legend.locator('.tag').allTextContents()).map(text => text.trim());
      assert.deepEqual(legendTags, PLANE_LABELS, 'legend shows the three exact plane labels');
      const legendText = await legend.innerText();
      for (const text of PLANE_TEXTS) assert.ok(legendText.includes(text), `legend describes «${text}»`);
      assert.ok(legendText.includes(LEGEND_NOTE), 'legend carries the exact no-access-from-membership note');

      // Classification tags and small indicators exactly match the real API for synthetic members.
      const expectedLegacy = { [manifest.ownerId]: 'کارمند فعال (پیکربندی) · نقش پنل: مالک',
        [manifest.operatorId]: 'کارمند فعال (پیکربندی) · نقش پنل: اپراتور',
        [manifest.managerId]: 'کارمند فعال (پیکربندی) · نقش پنل: مدیر' };
      for (const [id, indicators] of Object.entries(expectedLegacy)) {
        const cell = typeCell(page, String(id));
        assert.deepEqual((await cell.locator('.tag').allTextContents()).map(text => text.trim()), ['کارمند'],
          `legacy-config staff ${id} shows the «کارمند» tag`);
        assert.equal((await cell.locator('small.member-indicators').innerText()).trim(), indicators,
          `legacy-config staff ${id} indicators`);
      }
      for (const name of ['مریم احمدی', 'حسین کریمی', 'نگار رضایی', 'سارا محمدی', 'رضا کاظمی']) {
        const cell = typeCell(page, name);
        assert.deepEqual((await cell.locator('.tag').allTextContents()).map(text => text.trim()), ['نامشخص'],
          `${name} starts unclassified (no auto-classification)`);
        assert.equal((await cell.locator('small.member-indicators').innerText()).trim(), 'بدون هویت');
      }
      assert.equal(await page.locator('.member-panel .member-conflict-tag').count(), 0, 'no conflict tags at baseline');
      assert.equal(await page.locator('.member-panel .note.warn').count(), 1, 'only the seeded leave flag is shown');
      assert.equal(await page.locator('.member-panel .note.warn.member-conflict-note').count(), 0);

      // Owner row actions: staff rows do not offer «ایجاد/اتصال حساب پنل»; every non-bot row has the access dialog.
      const staffRow = rowFor(page, String(manifest.managerId));
      assert.equal(await staffRow.getByRole('button', { name: 'ایجاد/اتصال حساب پنل', exact: true }).count(), 0,
        'staff member is not offered «ایجاد/اتصال حساب پنل»');
      assert.equal(await staffRow.getByRole('button', { name: 'نمایش سه سطح دسترسی', exact: true }).count(), 1);
      const candidateRow = rowFor(page, 'سارا محمدی');
      assert.equal(await candidateRow.getByRole('button', { name: 'ایجاد/اتصال حساب پنل', exact: true }).count(), 1);
      assert.equal(await candidateRow.getByRole('button', { name: 'نمایش سه سطح دسترسی', exact: true }).count(), 1);
      assert.equal(await candidateRow.getByRole('button', { name: 'تأیید دسترسی نماینده', exact: true }).count(), 0);
      assert.equal(await candidateRow.getByRole('button', { name: 'لغو دسترسی نماینده', exact: true }).count(), 0);

      // Owner-only three-plane access dialog for legacy-config staff (web plane linked from config).
      const dialog = await openAccessDialog(page, String(manifest.managerId));
      assert.equal(await dialog.count(), 1);
      const cards = await dialog.locator('article.member-access-card').evaluateAll(nodes => nodes.map(node => node.getAttribute('aria-label')));
      assert.deepEqual(cards, PLANE_LABELS, 'dialog renders the three plane cards in order');
      const groupCard = dialog.locator('article[aria-label="دسترسی گروه تلگرام"]');
      const webCard = dialog.locator('article[aria-label="دسترسی پنل وب"]');
      const appCard = dialog.locator('article[aria-label="دسترسی اپ مشتری"]');
      const groupText = await groupCard.innerText();
      for (const text of ['نقش گروه', 'بدون نقش', 'دسترسی فرستنده', 'غیرمجاز', 'وضعیت نماینده', 'نماینده نیست', 'اتصال مشتری', 'وضعیت عضویت', 'حاضر']) {
        assert.ok(groupText.includes(text), `group plane card shows «${text}»`);
      }
      const webText = await webCard.innerText();
      for (const text of ['حساب پنل', 'مدیر', 'نقش پنل', 'فعال', 'منبع', 'از پیکربندی']) {
        assert.ok(webText.includes(text), `web panel card shows legacy-config staff «${text}»`);
      }
      const appText = await appCard.innerText();
      assert.ok(appText.includes('اپ مشتری برای این مشتری فعال نیست'), 'app plane shows the read-only not-enabled state');
      assert.equal(await appCard.locator('input, select, textarea, button').count(), 0, 'app plane exposes no editable control');
      assert.ok((await dialog.innerText()).includes(ACCESS_NOTE), 'access dialog states the planes are independent');

      // Read-only plane data: no credential inputs, no credential wording, no secrets.
      assert.equal(await dialog.locator('input, select, textarea').count(), 0, 'access dialog exposes no editable credential fields');
      assertNoCredentialText(await dialog.innerText(), 'access dialog (legacy staff)');
      const access101 = await h.apiRequest(host.baseUrl, accessPath(manifest.managerId), { token: ownerToken });
      assert.equal(access101.status, 200);
      assert.deepEqual(access101.json.planes.webPanel, {
        linked: true, telegramUserId: String(manifest.managerId), displayName: 'مدیر', role: 3, active: true, source: 'legacy-config'
      });
      assert.equal(access101.json.planes.customerApp.simulationEnabled, false);
      await closeAccessDialog(page, dialog);
      await waitFor(() => pathResponses(ownerTrack, accessPath(manifest.managerId)).some(entry => entry.status === 200), 'real access API answered the browser');

      // Same dialog for an unclassified member: no panel account linked, app plane still read-only.
      const dialog2 = await openAccessDialog(page, 'مریم احمدی');
      const webText2 = await dialog2.locator('article[aria-label="دسترسی پنل وب"]').innerText();
      assert.ok(webText2.includes('حساب پنل متصل نیست'), 'unclassified member shows no linked panel account');
      assert.ok((await dialog2.locator('article[aria-label="دسترسی اپ مشتری"]').innerText()).includes('اپ مشتری برای این مشتری فعال نیست'));
      assertNoCredentialText(await dialog2.innerText(), 'access dialog (unclassified member)');
      await closeAccessDialog(page, dialog2);
      assertNoCredentialText(await page.locator('.member-panel').innerText(), 'member panel');
      record.c11u4_1 = { headers, legendTags, legacyStaff: 3, unclassified: 5, dialogCards: cards, appSimulationEnabled: false };
    });

    let representativeId = null;
    await step('e2e-c11u4-2-role-sender-representative-through-real-approval', async () => {
      const page = ownerPanel.page;

      // Sender access grant then revoke through the same approval prompt. Done first: the existing
      // customer-sender rule rejects ids that already hold a group role («فرستندهٔ مشتری باید…
      // مستقل از کارکنان»), so 777001 toggles sender access before the Operator role is assigned.
      const observedRow = rowFor(page, 'مریم احمدی');
      const senderPath = '/api/customer-sender';
      const senderForm = async mode => {
        await page.locator('select[name=pickSender]').selectOption(String(manifest.observedMemberId));
        assert.equal(await page.locator('input[name=customerSender]').inputValue(), String(manifest.observedMemberId));
        await page.locator('select[name=senderAccess]').selectOption(mode);
        const before = pathResponses(ownerTrack, senderPath).filter(entry => entry.status === 200).length;
        await page.getByRole('button', { name: 'ثبت دسترسی فرستنده', exact: true }).click();
        await waitFor(() => pathResponses(ownerTrack, senderPath).filter(entry => entry.status === 200).length > before, `sender ${mode} answered 200`);
      };
      await senderForm('grant');
      assert.equal((await waitApiMember(host.baseUrl, ownerToken, groupId, manifest.observedMemberId,
        item => item.senderAccess === true, 'sender access granted in PG')).senderAccess, true);
      await waitFor(async () => (await observedRow.locator('td[data-l="دسترسی فرستنده"]').innerText()).includes('مجاز'), 'row sender access shows granted');
      await senderForm('revoke');
      assert.equal((await waitApiMember(host.baseUrl, ownerToken, groupId, manifest.observedMemberId,
        item => item.senderAccess === false && item.memberType === 'unclassified', 'sender access revoked in PG')).senderAccess, false);
      await waitFor(async () => (await observedRow.locator('td[data-l="دسترسی فرستنده"]').innerText()).includes('غیرمجاز'), 'row sender access shows revoked');
      const senderRequests = pathRequests(ownerTrack, senderPath);
      const senderResponses = pathResponses(ownerTrack, senderPath);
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
      assert.ok(dialogs.some(entry => !entry.retryPrompt && entry.controlOk && entry.message.includes('دسترسی فرستنده')), 'sender toggle used the existing independent approval prompt');

      // Role assign through the existing Telegram-based independent approval prompt.
      await observedRow.locator(`select[name=rowRole${manifest.observedMemberId}]`).selectOption('1');
      await observedRow.getByRole('button', { name: 'ثبت نقش', exact: true }).click();
      const rolePath = `/api/groups/${groupId}/members/${manifest.observedMemberId}/role`;
      await waitFor(() => {
        const list = pathResponses(ownerTrack, rolePath);
        const challenge = list.findIndex(entry => entry.status === 403 && entry.body?.approvalRequired === true);
        return challenge >= 0 && list.slice(challenge + 1).some(entry => entry.status === 200);
      }, 'role assignment challenged and approved on the real API');
      await page.getByText('نقش عضو به‌روز شد.').waitFor();
      const roleRequests = pathRequests(ownerTrack, rolePath);
      const roleResponses = pathResponses(ownerTrack, rolePath);
      assert.equal(roleRequests[0].approval, null, 'first role call has no approval header');
      assert.ok(roleRequests.slice(1).every(entry => entry.approval), 'role retry carries the approval header');
      assert.ok(roleRequests.every(entry => entry.postData === roleRequests[0].postData), 'role retry replays the identical body');
      assert.deepEqual(JSON.parse(roleRequests[0].postData), { role: 1 });
      assert.equal(roleResponses[0].status, 403);
      assert.equal(roleResponses[0].body.approval.action, 'تعیین نقش عضو');
      const rolePrompt = dialogs.find(entry => !entry.retryPrompt && entry.message.includes('تعیین نقش عضو'));
      assert.ok(rolePrompt && rolePrompt.controlOk, 'role action used the existing independent approval prompt');
      const roleMember = await waitApiMember(host.baseUrl, ownerToken, groupId, manifest.observedMemberId, item => item.role === 1, 'member role persisted as Operator');
      assert.equal(roleMember.memberType, 'unclassified', 'group role is not a staff identity');
      await waitFor(async () => (await observedRow.locator('td[data-l="نقش فعلی"] .tag').count()) === 1, 'row role tag refreshed');
      assert.equal((await observedRow.locator('td[data-l="نقش فعلی"] .tag').innerText()).trim(), 'اپراتور');

      // Register representative (PENDING only) through the existing dialog.
      const candidateRow = rowFor(page, 'سارا محمدی');
      await candidateRow.getByRole('button', { name: 'ثبت به‌عنوان نماینده', exact: true }).click();
      const repDialog = page.getByRole('dialog', { name: 'ثبت عضو به‌عنوان نماینده', exact: true });
      await repDialog.waitFor();
      assert.equal(await repDialog.getByLabel('نام کامل', { exact: true }).inputValue(), 'سارا محمدی', 'name pre-filled from the observation');
      await repDialog.getByLabel('موبایل', { exact: true }).fill('09120000004');
      await repDialog.getByRole('button', { name: 'ثبت نماینده', exact: true }).click();
      await page.getByText('نماینده ثبت شد؛ دسترسی نیازمند تأیید مستقل است.').waitFor();
      const repPath = `/api/groups/${groupId}/members/${manifest.representativeCandidateId}/representative`;
      await waitFor(() => pathResponses(ownerTrack, repPath).some(entry => entry.status === 200), 'representative registration answered 200');
      const pending = await waitApiMember(host.baseUrl, ownerToken, groupId, manifest.representativeCandidateId,
        item => item.representativeStatus === 'PENDING' && item.memberType === 'representative' && item.conflict === false,
        'representative registered as PENDING only');
      representativeId = pending.representativeId;
      assert.ok(representativeId, 'member list exposes the matched representative id to the owner');
      assert.equal(pending.representativeVersion, 1);
      assert.equal(pending.role, null, 'representative registration grants no staff role');
      assert.deepEqual(JSON.parse(pathRequests(ownerTrack, repPath)[0].postData), {
        fullName: 'سارا محمدی', mobile: '09120000004', telegramUserId: String(manifest.representativeCandidateId), groups: [String(groupId)]
      });
      await waitFor(async () => (await typeCell(page, 'سارا محمدی').locator('.tag').first().innerText()).trim() === 'نمایندهٔ مشتری', 'row type tag refreshed to representative');
      assert.equal((await typeCell(page, 'سارا محمدی').locator('small.member-indicators').innerText()).trim(), 'نماینده: در انتظار دسترسی');
      assert.equal(await candidateRow.getByRole('button', { name: 'تأیید دسترسی نماینده', exact: true }).count(), 1, 'PENDING member offers «تأیید دسترسی نماینده»');
      assert.equal(await candidateRow.getByRole('button', { name: 'لغو دسترسی نماینده', exact: true }).count(), 0);

      // Grant access through the customer-scoped independent Telegram approval prompt.
      const repAccessPath = `/api/groups/${groupId}/members/${manifest.representativeCandidateId}/representative-access`;
      await candidateRow.getByRole('button', { name: 'تأیید دسترسی نماینده', exact: true }).click();
      await waitFor(() => {
        const list = pathResponses(ownerTrack, repAccessPath);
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
      await waitFor(async () => (await candidateRow.locator('td[data-l="اتصال مشتری"]').innerText()).includes('نماینده: مجاز'), 'row shows granted representative');
      assert.ok((await candidateRow.locator('td[data-l="دسترسی فرستنده"]').innerText()).includes('مجاز'), 'granted representative receives sender access');
      assert.equal(await candidateRow.getByRole('button', { name: 'لغو دسترسی نماینده', exact: true }).count(), 1);
      assert.equal(await candidateRow.getByRole('button', { name: 'تأیید دسترسی نماینده', exact: true }).count(), 0);
      const grantRequests = pathRequests(ownerTrack, repAccessPath);
      const grantResponses = pathResponses(ownerTrack, repAccessPath);
      assert.equal(grantRequests[0].approval, null);
      assert.ok(grantRequests[1].approval, 'grant retry carries the approval header');
      assert.equal(grantRequests[0].postData, grantRequests[1].postData);
      assert.deepEqual(JSON.parse(grantRequests[0].postData), { action: 'grant', representativeId, expectedVersion: 1 });
      assert.equal(grantResponses[0].status, 403);
      assert.equal(grantResponses[0].body.approval.action, 'اعطای دسترسی نماینده');
      assert.equal(grantResponses[1].status, 200);
      assert.ok(dialogs.some(entry => !entry.retryPrompt && entry.controlOk && entry.message.includes('اعطای دسترسی نماینده')), 'grant used the existing independent approval prompt');

      // Revoke access through the same customer-scoped approval prompt (distinct label).
      await candidateRow.getByRole('button', { name: 'لغو دسترسی نماینده', exact: true }).click();
      await waitFor(() => pathResponses(ownerTrack, repAccessPath).filter(entry => entry.status === 200).length >= 2, 'representative revoke answered 200');
      const revoked = await waitApiMember(host.baseUrl, ownerToken, groupId, manifest.representativeCandidateId,
        item => item.representativeStatus === 'REVOKED' && item.senderAccess === false && item.memberType === 'unclassified',
        'representative revoked in PG');
      assert.equal(revoked.representativeVersion, 3);
      assert.equal(revoked.indicators.representative, false);
      await waitFor(async () => (await candidateRow.locator('td[data-l="اتصال مشتری"]').innerText()).includes('نماینده: لغو شده'), 'row shows revoked representative');
      assert.equal(await candidateRow.getByRole('button', { name: 'ثبت مجدد به‌عنوان نماینده', exact: true }).count(), 1);
      assert.equal(await candidateRow.getByRole('button', { name: 'لغو دسترسی نماینده', exact: true }).count(), 0);
      assert.deepEqual((await typeCell(page, 'سارا محمدی').locator('.tag').allTextContents()).map(text => text.trim()), ['نامشخص'], 'revoked representative is unclassified again');
      const revokeRequests = pathRequests(ownerTrack, repAccessPath);
      const revokeResponses = pathResponses(ownerTrack, repAccessPath);
      assert.equal(revokeRequests.length, 4);
      assert.equal(revokeRequests[2].approval, null);
      assert.ok(revokeRequests[3].approval, 'revoke retry carries the approval header');
      assert.deepEqual(JSON.parse(revokeRequests[2].postData), { action: 'revoke', representativeId, expectedVersion: 2 });
      assert.equal(revokeResponses[2].status, 403);
      assert.equal(revokeResponses[2].body.approval.action, 'لغو دسترسی نماینده');
      assert.equal(revokeResponses[3].status, 200);
      assert.ok(dialogs.some(entry => !entry.retryPrompt && entry.controlOk && entry.message.includes('لغو دسترسی نماینده')), 'revoke used the existing independent approval prompt');
      const reps = await h.apiRequest(host.baseUrl, `/api/customers/${profile12}/representatives`, { token: ownerToken });
      assert.equal(reps.status, 200);
      const rep = reps.json.find(item => item.telegramUserId === String(manifest.representativeCandidateId));
      assert.equal(rep.status, 'REVOKED');
      assert.equal(rep.version, 3);

      // Real reload: role/sender/representative state is read back from PostgreSQL.
      await page.reload();
      await h.waitForLogin(page);
      await h.login(page, ownerToken);
      await selectMemberPanel(page);
      await waitRows(page, 8, 'rows after reload');
      assert.equal((await rowFor(page, 'مریم احمدی').locator('td[data-l="نقش فعلی"] .tag').innerText()).trim(), 'اپراتور', 'role persisted after a real reload');
      assert.ok((await rowFor(page, 'مریم احمدی').locator('td[data-l="دسترسی فرستنده"]').innerText()).includes('غیرمجاز'), 'sender revoke persisted after a real reload');
      assert.ok((await rowFor(page, 'سارا محمدی').locator('td[data-l="اتصال مشتری"]').innerText()).includes('نماینده: لغو شده'), 'representative revoke persisted after a real reload');
      assert.deepEqual((await typeCell(page, 'سارا محمدی').locator('.tag').allTextContents()).map(text => text.trim()), ['نامشخص']);
      const state = await h.apiRequest(host.baseUrl, '/api/state', { token: ownerToken });
      const group = state.json.state.groups.find(item => item.chatId === groupId);
      assert.equal(group.roles[String(manifest.observedMemberId)], 1, 'server group roles include the assigned member');
      assert.equal(state.json.state.orders.length, baseline.orders, 'no financial row created');
      assert.equal(state.json.state.entries.length, baseline.entries, 'no entry created');
      record.c11u4_2 = {
        role: { assigned: 1, prompt: 'تعیین نقش عضو' },
        sender: { calls: senderResponses.map(entry => entry.status) },
        representative: { id: representativeId, statuses: ['PENDING', 'GRANTED', 'REVOKED'], version: 3 },
        prompts: dialogs.filter(entry => !entry.retryPrompt).map(entry => entry.message.split(' — ')[0])
      };
    });

    let managerKey = null;
    await step('e2e-c11u4-3-create-panel-account-and-key-login', async () => {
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
      assert.ok((await dialog.innerText()).includes('کلید دسترسی در این مرحله صادر نمی‌شود'), 'dialog states the key is issued later from S-16');
      assert.ok((await dialog.innerText()).includes('ایجاد نیازمند تأیید مستقل تلگرام است'), 'dialog states creation needs independent Telegram approval');
      await dialog.locator('select[name="managerCustomers"] option[value="12"]').waitFor({ state: 'attached' });
      const scopeValues = await dialog.locator('select[name="managerCustomers"] option').evaluateAll(options => options.map(option => option.value));
      assert.ok(scopeValues.includes('12') && scopeValues.includes('21'), `Manager scope lists the existing customers (${scopeValues})`);
      assert.equal(await dialog.locator('input[name=managerGlobalEmergency]').isChecked(), false);
      await dialog.locator('select[name="managerCustomers"]').selectOption(['12']);
      await dialog.getByRole('button', { name: 'ایجاد کاربر', exact: true }).click();
      await page.getByText('حساب پنل ایجاد و به عضو متصل شد.').waitFor();
      await waitFor(async () => (await page.getByRole('dialog', { name: STAFF_DIALOG_NAME, exact: true }).count()) === 0, 'staff dialog closed after creation');
      const staffPath = '/api/staff';
      await waitFor(() => {
        const list = pathResponses(ownerTrack, staffPath);
        const challenge = list.findIndex(entry => entry.status === 403 && entry.body?.approvalRequired === true);
        return challenge >= 0 && list.slice(challenge + 1).some(entry => entry.status === 200);
      }, 'staff creation challenged and approved on the real API');
      const staffRequests = pathRequests(ownerTrack, staffPath);
      const staffResponses = pathResponses(ownerTrack, staffPath);
      assert.equal(staffRequests[0].approval, null);
      assert.ok(staffRequests[1].approval, 'staff create retry carries the approval header');
      assert.equal(staffRequests[0].postData, staffRequests[1].postData, 'approval retry replays the identical body');
      assert.deepEqual(JSON.parse(staffRequests[0].postData), {
        telegramUserId: String(manifest.rowRoleMemberId), displayName: 'رضا کاظمی', role: 'manager',
        managerCustomers: ['12'], managerGlobalEmergency: false
      });
      assert.equal(staffResponses[0].status, 403);
      assert.equal(staffResponses[0].body.approval.action, 'ایجاد کاربر پنل');
      assert.equal(staffResponses[1].status, 200);
      const staffPrompt = dialogs.find(entry => !entry.retryPrompt && entry.controlOk && entry.message.includes('ایجاد کاربر پنل'));
      assert.ok(staffPrompt && staffPrompt.command.startsWith('/approve '), 'staff creation used the existing independent approval prompt');

      // Member now classifies as «کارمند» with a directory panel account.
      const staffMember = await waitApiMember(host.baseUrl, ownerToken, groupId, manifest.rowRoleMemberId,
        item => item.memberType === 'staff' && item.panelAccount?.source === 'directory' && item.conflict === false,
        'member classified as staff with directory panel account');
      assert.deepEqual(staffMember.indicators, { staff: true, staffActive: true, representative: false, customer: false, panelAccount: true });
      assert.deepEqual(staffMember.panelAccount, {
        telegramUserId: String(manifest.rowRoleMemberId), role: 3, active: true, source: 'directory'
      });
      await waitFor(async () => (await typeCell(page, 'رضا کاظمی').locator('.tag').first().innerText()).trim() === 'کارمند', 'row type tag refreshed to staff');
      assert.equal((await typeCell(page, 'رضا کاظمی').locator('small.member-indicators').innerText()).trim(), 'کارمند فعال (دایرکتوری) · نقش پنل: مدیر');
      assert.equal(await row.getByRole('button', { name: 'ایجاد/اتصال حساب پنل', exact: true }).count(), 0, 'staff member no longer offers account creation');
      assert.equal(await row.getByRole('button', { name: 'نمایش سه سطح دسترسی', exact: true }).count(), 1);

      // Key is not shown or issued on the member screen.
      const listedBefore = await h.apiRequest(host.baseUrl, '/api/staff', { token: ownerToken });
      assert.equal(listedBefore.status, 200);
      assertNoSecretInJson(listedBefore.json, 'GET /api/staff after member-scoped create');
      const created = listedBefore.json.items.find(item => item.telegramUserId === String(manifest.rowRoleMemberId));
      assert.ok(created, 'created Manager is persisted in the staff directory');
      assert.equal(created.displayName, 'رضا کاظمی');
      assert.equal(created.roleKey, 'manager');
      assert.equal(created.source, 'directory');
      assert.equal(created.active, true);
      assert.equal(created.hasAccessKey, false, 'no access key is issued on the member screen');
      assert.deepEqual(created.managerCustomers, ['12']);
      assert.equal(created.version, 1);
      assertNoCredentialText(await page.locator('.member-panel').innerText(), 'member panel after staff creation');

      // Access dialog shows the effective web-panel staff link (displayName/role/active) without credentials.
      const dialog2 = await openAccessDialog(page, 'رضا کاظمی');
      const webText = await dialog2.locator('article[aria-label="دسترسی پنل وب"]').innerText();
      for (const text of ['حساب پنل', 'رضا کاظمی', 'نقش پنل', 'مدیر', 'وضعیت', 'فعال', 'منبع', 'دایرکتوری']) {
        assert.ok(webText.includes(text), `web panel card shows linked staff «${text}»`);
      }
      assert.equal(await dialog2.locator('input, select, textarea').count(), 0);
      assertNoCredentialText(await dialog2.innerText(), 'access dialog (staff member)');
      await closeAccessDialog(page, dialog2);

      // Issue the 64-char access key from S-16 (owner + existing independent approval), then log in as the member.
      const issuePath = `/api/staff/${manifest.rowRoleMemberId}/access-key/issue`;
      const issued = await approveAndPost(host.baseUrl, issuePath, { expectedVersion: 1 }, ownerToken, ownerId);
      assert.equal(issued.first.status, 403, 'key issue is challenged by the real approval gate');
      assert.equal(issued.first.json.approvalRequired, true);
      assert.equal(issued.first.json.approval.action, 'صدور کلید دسترسی');
      assert.equal(issued.retry.status, 200, `key issue succeeds after approval (${issued.retry.status} ${issued.retry.text})`);
      managerKey = issued.retry.json.accessKey;
      assert.match(managerKey, /^[0-9a-f]{64}$/, 'issued access key is the existing 64-char hex format');
      assert.equal(issued.retry.json.keyVersion, 1);
      assert.ok(issued.retry.json.issuedAt, 'issue timestamp returned once');

      // The raw key is never listed by the API or rendered in the panel.
      const listedAfter = await h.apiRequest(host.baseUrl, '/api/staff', { token: ownerToken });
      assertNoSecretInJson(listedAfter.json, 'GET /api/staff after key issue');
      assert.ok(!JSON.stringify(listedAfter.json).includes(managerKey), 'raw key never listed by GET /api/staff');
      const afterIssue = listedAfter.json.items.find(item => item.telegramUserId === String(manifest.rowRoleMemberId));
      assert.equal(afterIssue.hasAccessKey, true);
      assert.equal(afterIssue.keyVersion, 1);
      const membersAfter = await h.apiRequest(host.baseUrl, `/api/groups/${groupId}/members?search=${manifest.rowRoleMemberId}`, { token: ownerToken });
      assertNoSecretInJson(membersAfter.json, 'GET members after key issue');
      assert.ok(!JSON.stringify(membersAfter.json).includes(managerKey));
      const accessAfter = await h.apiRequest(host.baseUrl, accessPath(manifest.rowRoleMemberId), { token: ownerToken });
      assertNoSecretInJson(accessAfter.json, 'GET member access after key issue');
      assert.ok(!JSON.stringify(accessAfter.json).includes(managerKey));
      assert.ok(!(await page.locator('body').innerText()).includes(managerKey), 'raw key never rendered in the owner panel DOM');

      // The member (777005) logs in with the 64-char key as a scoped Manager; no username/password/passkey.
      managerPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(managerPanel);
      const mp = managerPanel.page;
      await mp.goto(env.baseUrl + '/');
      await h.waitForLogin(mp);
      assert.equal(await mp.locator('.login-card input').count(), 1, 'login offers only the single access-key field');
      assert.equal(await mp.locator('#panel-token').getAttribute('type'), 'password', 'the existing access-key field stays masked');
      const loginText = await mp.locator('.login-card').innerText();
      for (const word of CREDENTIAL_FIELDS) assert.ok(!loginText.includes(word), `login screen has no «${word}» field`);
      await h.login(mp, managerKey);
      await mp.getByRole('heading', { name: 'داشبورد تسویه', level: 2, exact: true }).waitFor();
      assert.equal(await mp.locator('.rail-shell').count(), 0, 'Manager keeps the plain dashboard shell');
      assert.equal((await mp.locator('body').innerText()).includes('کاربران و دسترسی پنل'), false, 'Manager sees no staff screen');
      const managerState = await h.apiRequest(host.baseUrl, '/api/state', { token: managerKey });
      assert.equal(managerState.status, 200);
      assert.equal(managerState.json.role, 'manager');
      assert.equal(managerState.json.state, undefined, 'Manager state is the reduced scoped view');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/dashboard?customer=12', { token: managerKey })).status, 200);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/dashboard?customer=21', { token: managerKey })).status, 403);
      assert.equal((await h.apiRequest(host.baseUrl, '/api/staff', { token: managerKey })).status, 403);
      h.assertClean(managerPanel);
      assert.equal(managerPanel.interceptCalls.length, 0, 'zero page.route interception on the manager panel');
      await managerPanel.context.close();
      record.c11u4_3 = {
        telegramUserId: String(manifest.rowRoleMemberId),
        displayName: 'رضا کاظمی', role: 'manager', scope: ['12'],
        keyLength: managerKey.length, keyVersion: 1, keyRendered: false, managerRole: managerState.json.role
      };
    });

    await step('e2e-c11u4-4-conflict-blocked-and-operator-read-only', async () => {
      const page = ownerPanel.page;
      const linkPath = `/api/groups/${groupId}/members/${manifest.customerLinkMemberId}/customer-link`;
      const conflictRepPath = `/api/groups/${groupId}/members/${manifest.customerLinkMemberId}/representative`;
      const conflictAccessPath = `/api/groups/${groupId}/members/${manifest.customerLinkMemberId}/representative-access`;

      // Link 777003 to an existing customer profile through the preserved dialog.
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
      await waitFor(async () => (await typeCell(page, 'نگار رضایی').locator('.tag').first().innerText()).trim() === 'مشتری', 'row type tag refreshed to customer');
      assert.equal((await typeCell(page, 'نگار رضایی').locator('small.member-indicators').innerText()).trim(), 'پروفایل مشتری: 21');

      // Q-38/C11I: registering the customer-linked member as a representative would create a new
      // customer + representative identity conflict and is rejected fail-closed with the existing
      // conflict message; nothing is created and the member remains a non-conflicting customer.
      await rowFor(page, 'نگار رضایی').getByRole('button', { name: 'ثبت به‌عنوان نماینده', exact: true }).click();
      const repDialog = page.getByRole('dialog', { name: 'ثبت عضو به‌عنوان نماینده', exact: true });
      await repDialog.waitFor();
      assert.equal(await repDialog.getByLabel('نام کامل', { exact: true }).inputValue(), 'نگار رضایی');
      await repDialog.getByLabel('موبایل', { exact: true }).fill('09120000003');
      await repDialog.getByRole('button', { name: 'ثبت نماینده', exact: true }).click();
      await waitFor(() => pathResponses(ownerTrack, conflictRepPath).some(entry => entry.status === 400 &&
        entry.body?.error === API_CONFLICT_MESSAGE), 'conflicting representative registration rejected 400');
      const conflictAlert = repDialog.getByRole('alert');
      await conflictAlert.waitFor();
      assert.equal((await conflictAlert.innerText()).trim(), API_CONFLICT_MESSAGE, 'dialog shows the existing identity-conflict message');
      await repDialog.getByRole('button', { name: 'انصراف', exact: true }).click();
      await waitFor(async () => (await repDialog.count()) === 0, 'representative dialog closed after rejection');
      const unchangedCustomer = await waitApiMember(host.baseUrl, ownerToken, groupId, manifest.customerLinkMemberId,
        item => item.memberType === 'customer' && item.conflict === false && item.representativeStatus === null,
        'member unchanged after the rejected conflicting registration');
      assert.equal(unchangedCustomer.customerCode, '21');
      const repsAfterReject = await h.apiRequest(host.baseUrl, `/api/customers/${profile12}/representatives`, { token: ownerToken });
      assert.equal(repsAfterReject.status, 200);
      assert.equal(repsAfterReject.json.some(item => item.telegramUserId === String(manifest.customerLinkMemberId)), false,
        'no representative row created by the rejected transition');

      // Persisted legacy conflict (the only conflict state Q-38 keeps readable/flagged): seed the
      // legacy customer-profile (21) + PENDING-representative conflict through the test-only host
      // bridge (synthetic fixture data only; never auto-resolved), then reload the real panel.
      const seedControl = await fetch(host.baseUrl + '/__test/legacy-identity-conflict', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ chatId: groupId, telegramUserId: manifest.customerLinkMemberId })
      });
      assert.equal(seedControl.status, 204, `synthetic legacy identity-conflict seed accepted (${seedControl.status})`);
      await page.reload();
      await h.waitForLogin(page);
      await h.login(page, ownerToken);
      await selectMemberPanel(page);
      await waitRows(page, 8, 'rows after legacy conflict seed reload');
      const conflicted = await waitApiMember(host.baseUrl, ownerToken, groupId, manifest.customerLinkMemberId,
        item => item.representativeStatus === 'PENDING' && item.conflict === true && item.memberType === 'representative',
        'member flagged with identity conflict (customer + representative)');
      assert.equal(conflicted.representativeVersion, 1);
      const conflictRepId = conflicted.representativeId;
      assert.ok(conflictRepId, 'matched representative id exposed for the conflict member');
      assert.deepEqual(conflicted.indicators, { staff: false, staffActive: false, representative: true, customer: true, panelAccount: false });

      // Conflict row: amber tag, warning note, indicators; mutation buttons disabled, access dialog still enabled.
      const conflictRow = rowFor(page, 'نگار رضایی');
      await waitFor(async () => (await conflictRow.locator('.member-conflict-tag').count()) === 1, 'conflict amber tag rendered');
      assert.equal((await conflictRow.locator('.member-conflict-tag').innerText()).trim(), 'تعارض هویت');
      assert.equal((await conflictRow.locator('.member-conflict-tag').getAttribute('title')), CONFLICT_MESSAGE);
      assert.deepEqual((await typeCell(page, 'نگار رضایی').locator('.tag').allTextContents()).map(text => text.trim()), ['نمایندهٔ مشتری', 'تعارض هویت']);
      assert.equal((await typeCell(page, 'نگار رضایی').locator('small.member-indicators').innerText()).trim(), 'نماینده: در انتظار دسترسی · پروفایل مشتری: 21');
      assert.equal(await page.locator('.member-panel .note.warn.member-conflict-note').count(), 1, 'exactly one conflict note is shown');
      const conflictNote = await page.locator('.member-panel .note.warn.member-conflict-note').innerText();
      assert.ok(conflictNote.includes('نگار رضایی') && conflictNote.includes(CONFLICT_MESSAGE), `conflict note names the member and the rule: ${conflictNote}`);
      assert.equal(await page.locator('.member-panel .note.warn').count(), 2, 'seeded leave flag plus the conflict note');
      assert.equal(await conflictRow.locator(`select[name=rowRole${manifest.customerLinkMemberId}]`).isDisabled(), true, 'conflict row role select is disabled');
      for (const label of ['ثبت نقش', 'اتصال به مشتری…', 'ثبت به‌عنوان نماینده', 'تأیید دسترسی نماینده', 'ایجاد/اتصال حساب پنل']) {
        const button = conflictRow.getByRole('button', { name: label, exact: true });
        assert.equal(await button.count(), 1, `conflict row keeps «${label}» visible`);
        assert.equal(await button.isDisabled(), true, `conflict row disables «${label}»`);
      }
      assert.equal(await conflictRow.getByRole('button', { name: 'نمایش سه سطح دسترسی', exact: true }).isDisabled(), false, 'access dialog stays available for a conflict member');

      // Access dialog for the conflict member: read-only, mutation buttons disabled, app plane read-only/no secrets.
      const conflictDialog = await openAccessDialog(page, 'نگار رضایی');
      for (const label of ['اتصال به مشتری…', 'ثبت به‌عنوان نماینده', 'تأیید دسترسی نماینده', 'ایجاد/اتصال حساب پنل']) {
        const button = conflictDialog.getByRole('button', { name: label, exact: true });
        assert.equal(await button.count(), 1, `conflict access dialog shows «${label}»`);
        assert.equal(await button.isDisabled(), true, `conflict access dialog disables «${label}»`);
      }
      assert.equal(await conflictDialog.getByRole('button', { name: 'بستن', exact: true }).isDisabled(), false);
      const conflictGroupText = await conflictDialog.locator('article[aria-label="دسترسی گروه تلگرام"]').innerText();
      for (const text of ['وضعیت نماینده', 'در انتظار دسترسی', 'عضویت این گروه جاری است', '21']) {
        assert.ok(conflictGroupText.includes(text), `conflict member group plane shows «${text}»`);
      }
      const conflictAppCard = conflictDialog.locator('article[aria-label="دسترسی اپ مشتری"]');
      assert.equal(await conflictAppCard.locator('ul.member-access-app-list li').count(), 0, 'no app account is listed when simulation is disabled');
      const conflictAppText = await conflictAppCard.innerText();
      assert.ok(conflictAppText.includes('اپ مشتری برای این مشتری فعال نیست'), 'app plane is a read-only status line, not an action');
      assert.equal(await conflictAppCard.locator('input, select, textarea, button').count(), 0, 'app plane exposes no editable control');
      assert.equal(await conflictDialog.locator('input, select, textarea').count(), 0, 'access dialog exposes no editable credential fields');
      assertNoCredentialText(await conflictDialog.innerText(), 'access dialog (conflict member)');
      await closeAccessDialog(page, conflictDialog);

      // The real API fails closed for every member mutation while the conflict exists.
      const roleConflict = await approveAndPost(host.baseUrl, `/api/groups/${groupId}/members/${manifest.customerLinkMemberId}/role`,
        { role: 1 }, ownerToken, ownerId);
      assert.equal(roleConflict.first.status, 403, 'role on conflict member first hits the approval gate (no mutation without approval)');
      assert.equal(roleConflict.first.json.approval.action, 'تعیین نقش عضو');
      assert.equal(roleConflict.retry.status, 400, `conflict role mutation is rejected (${roleConflict.retry.status})`);
      assert.match(roleConflict.retry.json.error, /تعارض هویت/);
      const grantConflict = await approveAndPost(host.baseUrl, conflictAccessPath,
        { action: 'grant', representativeId: conflictRepId, expectedVersion: 1 }, ownerToken, ownerId);
      assert.equal(grantConflict.first.status, 403);
      assert.equal(grantConflict.first.json.approval.action, 'اعطای دسترسی نماینده');
      assert.equal(grantConflict.retry.status, 400, `conflict representative grant is rejected (${grantConflict.retry.status})`);
      assert.match(grantConflict.retry.json.error, /تعارض هویت/);
      const staffConflict = await approveAndPost(host.baseUrl, '/api/staff',
        { telegramUserId: String(manifest.customerLinkMemberId), displayName: 'نگار رضایی', role: 'operator', managerCustomers: [], managerGlobalEmergency: false },
        ownerToken, ownerId);
      assert.equal(staffConflict.first.status, 403);
      assert.equal(staffConflict.first.json.approval.action, 'ایجاد کاربر پنل');
      assert.equal(staffConflict.retry.status, 400, `conflict staff creation is rejected (${staffConflict.retry.status})`);
      assert.match(staffConflict.retry.json.error, /تعارض هویت/);
      const linkConflict = await h.apiRequest(host.baseUrl, linkPath, { token: ownerToken, body: { customerId: profile21, expectedVersion: 2 } });
      assert.equal(linkConflict.status, 400, 'conflict customer-link is rejected');
      assert.match(linkConflict.json.error, /تعارض هویت/);
      const stillConflict = await apiMember(host.baseUrl, ownerToken, groupId, manifest.customerLinkMemberId);
      assert.equal(stillConflict.role, null, 'blocked conflict mutations changed nothing');
      assert.equal(stillConflict.representativeStatus, 'PENDING');
      assert.equal(stillConflict.conflict, true);
      assert.equal(stillConflict.customerCode, '21');

      // Operator: read-only shell, no mutation controls; same classification read, no panel-account details.
      operatorPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(operatorPanel);
      await operatorLogin(operatorPanel, operatorToken, env.baseUrl);
      const op = operatorPanel.page;
      assert.equal(await op.locator('.rail-link').filter({ hasText: 'اتصال گروه‌ها' }).count(), 0, 'operator has no Groups tab');
      assert.equal(await op.locator('.rail-link').filter({ hasText: 'مدیریت مشتریان' }).count(), 0, 'operator has no Customers tab');
      const forbiddenControls = ['ثبت عضویت', 'ثبت نقش', 'به‌روزرسانی فهرست مدیران', 'ساخت کد عضویت (/member)', 'ثبت دسترسی فرستنده',
        'لغو اتصال', 'ثبت به‌عنوان نماینده', 'اتصال به مشتری…', 'نمایش سه سطح دسترسی', 'ایجاد/اتصال حساب پنل',
        'تأیید دسترسی نماینده', 'لغو دسترسی نماینده'];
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
      assert.equal(opMembers.status, 200);
      assert.equal(opMembers.json.total, 8);
      assert.ok(opMembers.json.items.every(item => item.panelAccount === null), 'operator list never carries panel-account details');
      const op777003 = memberById(opMembers.json, manifest.customerLinkMemberId);
      assert.equal(op777003.conflict, true);
      assert.equal(op777003.memberType, 'representative');
      assert.equal(memberById(opMembers.json, manifest.rowRoleMemberId).memberType, 'staff');
      assert.equal(memberById(opMembers.json, manifest.ownerId).memberType, 'staff');
      const opAccess = await h.apiRequest(host.baseUrl, accessPath(manifest.customerLinkMemberId), { token: operatorToken });
      assert.equal(opAccess.status, 403, 'three-plane access details are owner-only');
      const opRoles = await h.apiRequest(host.baseUrl, '/api/access/roles', { token: operatorToken });
      assert.equal(opRoles.status, 200, 'operator reads the read-only access role catalog');
      assert.deepEqual(opRoles.json.planes.map(plane => plane.label), PLANE_LABELS);
      const opForbidden = [
        [`/api/groups/${groupId}/members/${manifest.observedMemberId}/role`, { role: 2 }],
        [`/api/groups/${groupId}/members/${manifest.observedMemberId}/sender-access`, { enabled: true }],
        [conflictAccessPath, { action: 'grant', representativeId: conflictRepId, expectedVersion: 1 }],
        [linkPath, { customerId: profile21, expectedVersion: 2 }],
        ['/api/staff', { telegramUserId: '777099', displayName: 'اپراتور آزمایشی', role: 'operator', managerCustomers: [], managerGlobalEmergency: false }],
        [`/api/staff/${manifest.rowRoleMemberId}/access-key/issue`, { expectedVersion: 1 }]
      ];
      for (const [apiPath, body] of opForbidden) {
        const response = await h.apiRequest(host.baseUrl, apiPath, { token: operatorToken, body });
        assert.equal(response.status, 403, `operator POST ${apiPath} must be denied (${response.status})`);
      }
      assert.equal((await apiMember(host.baseUrl, ownerToken, groupId, manifest.observedMemberId)).role, 1, 'denied operator mutations changed nothing');
      record.c11u4_4 = {
        conflictMember: manifest.customerLinkMemberId,
        conflictMessage: CONFLICT_MESSAGE,
        blockedMutations: ['role', 'representative-access', 'staff', 'customer-link'],
        operatorForbiddenControls: forbiddenControls.length,
        operatorForbiddenApi: opForbidden.length,
        operatorAccessStatus: opAccess.status
      };
    });

    await step('e2e-c11u4-4-visual-dark-mobile-no-overflow', async () => {
      const page = ownerPanel.page;
      await selectMemberPanel(page);
      await waitRows(page, 8, 'rows before visual pass');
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
            clientWidth: document.documentElement.clientWidth
          }));
          assert.ok(metrics.scrollWidth <= metrics.clientWidth + 1,
            `owner groups page overflows at ${width}px ${scheme}: ${JSON.stringify(metrics)}`);
          const shot = path.join(shotsDir, `owner-member-access-${width}-${scheme}.png`);
          await page.screenshot({ path: shot, fullPage: false });
          record.screenshots.push(shot);
          checks.push({ width, scheme, overflow: metrics.scrollWidth - metrics.clientWidth });
        }
      }
      // The access dialog itself must fit the narrow dark viewport without horizontal overflow.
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
      const dialogShot = path.join(shotsDir, 'owner-member-access-dialog-390-dark.png');
      await page.screenshot({ path: dialogShot, fullPage: false });
      record.screenshots.push(dialogShot);
      await closeAccessDialog(page, dialog);
      await page.setViewportSize({ width: 1440, height: 900 });
      await page.emulateMedia({ colorScheme: 'light' });
      record.c11u4_4_visual = { fontOk, rtl: true, viewports: viewports.length, checks, dialogOverflow: dialogMetrics.scrollWidth - dialogMetrics.clientWidth };
    });

    await step('host-restart-persistence', async () => {
      await ownerPanel.context.close();
      await operatorPanel.context.close();
      await host.stop();
      host = await h.startPolicyHost(env);
      assert.equal(host.ready, true);
      const ownerState = await h.apiRequest(host.baseUrl, '/api/state', { token: ownerToken });
      assert.equal(ownerState.status, 200);
      assert.equal(ownerState.json.state.orders.length, baseline.orders, 'no financial row created across the session');
      assert.equal(ownerState.json.state.entries.length, baseline.entries, 'no entry created across the session');
      assert.equal(ownerState.json.state.bindings.length, baseline.bindings, 'no binding created across the session');
      const group = ownerState.json.state.groups.find(item => item.chatId === groupId);
      assert.equal(group.roles[String(manifest.observedMemberId)], 1, 'role assignment persisted across real host restart');

      const members = await h.apiRequest(host.baseUrl, `/api/groups/${groupId}/members?page=1&pageSize=100`, { token: ownerToken });
      assert.equal(members.status, 200);
      assert.equal(members.json.total, 8, 'all seeded observations persisted');
      const restoredStaff = memberById(members.json, manifest.rowRoleMemberId);
      assert.equal(restoredStaff.memberType, 'staff', 'staff identity persisted across restart');
      assert.equal(restoredStaff.panelAccount.source, 'directory');
      assert.equal(restoredStaff.panelAccount.role, 3);
      assert.equal(memberById(members.json, manifest.representativeCandidateId).representativeStatus, 'REVOKED');
      assert.equal(memberById(members.json, manifest.representativeCandidateId).memberType, 'unclassified');
      assert.equal(memberById(members.json, manifest.observedMemberId).senderAccess, false);
      const restoredConflict = memberById(members.json, manifest.customerLinkMemberId);
      assert.equal(restoredConflict.conflict, true, 'identity conflict stays flagged (never auto-resolved)');
      assert.equal(restoredConflict.memberType, 'representative');
      assert.equal(restoredConflict.customerCode, '21');
      assert.equal(memberById(members.json, manifest.ownerId).memberType, 'staff');
      const listed = await h.apiRequest(host.baseUrl, '/api/staff', { token: ownerToken });
      assert.equal(listed.status, 200);
      assertNoSecretInJson(listed.json, 'GET /api/staff after restart');
      const staffItem = listed.json.items.find(item => item.telegramUserId === String(manifest.rowRoleMemberId));
      assert.equal(staffItem.hasAccessKey, true);
      assert.equal(staffItem.keyVersion, 1);
      assert.ok(!JSON.stringify(listed.json).includes(managerKey), 'raw key never listed after restart');
      const managerState = await h.apiRequest(host.baseUrl, '/api/state', { token: managerKey });
      assert.equal(managerState.status, 200, 'issued member key still logs in after restart');
      assert.equal(managerState.json.role, 'manager');

      afterOwner = await h.openPanel(browser, host.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(afterOwner);
      await ownerLogin(afterOwner, ownerToken, host.baseUrl);
      await selectMemberPanel(afterOwner.page);
      await waitRows(afterOwner.page, 8, 'rows after restart');
      assert.equal((await typeCell(afterOwner.page, 'رضا کاظمی').locator('.tag').first().innerText()).trim(), 'کارمند');
      assert.equal((await typeCell(afterOwner.page, 'نگار رضایی').locator('.tag').first().innerText()).trim(), 'نمایندهٔ مشتری');
      assert.equal(await afterOwner.page.locator('.member-panel .member-conflict-tag').count(), 1);
      assert.equal(await afterOwner.page.locator('.member-panel .note.warn.member-conflict-note').count(), 1);
      assert.equal((await rowFor(afterOwner.page, 'مریم احمدی').locator('td[data-l="نقش فعلی"] .tag').innerText()).trim(), 'اپراتور');
      assert.ok((await rowFor(afterOwner.page, 'سارا محمدی').locator('td[data-l="اتصال مشتری"]').innerText()).includes('نماینده: لغو شده'));
      assertNoCredentialText(await afterOwner.page.locator('.member-panel').innerText(), 'member panel after restart');
      record.restart = {
        members: members.json.total,
        staffMember: manifest.rowRoleMemberId,
        conflictMember: manifest.customerLinkMemberId,
        observedRole: 1,
        representativeRevoked: true,
        managerKeyWorks: true
      };
    });

    await step('real-loopback-api-zero-interception', async () => {
      const challengePaths = [
        `/api/groups/${groupId}/members/${manifest.observedMemberId}/role`,
        '/api/customer-sender',
        `/api/groups/${groupId}/members/${manifest.representativeCandidateId}/representative-access`,
        '/api/staff'
      ];
      for (const apiPath of challengePaths) {
        const responses = pathResponses(ownerTrack, apiPath).filter(entry => entry.status === 403);
        assert.ok(responses.length >= 1, `real approval challenge expected on ${apiPath}`);
        for (const entry of responses) {
          assert.ok(entry.body && (entry.body.approvalRequired === true || entry.body.approvalPending === true),
            `403 on ${apiPath} is a verified real approval challenge`);
        }
        assert.ok(pathResponses(ownerTrack, apiPath).some(entry => entry.status === 200), `approved request on ${apiPath} returned 200`);
      }
      const allowedChallenges = new Set(challengePaths.map(item => 'POST ' + item));
      // Q-38/C11I: the conflicting representative registration in e2e-c11u4-4 is verified to fail
      // closed with the exact identity-conflict message; only that single 400 is an expected failure.
      const conflictRejectPath = `/api/groups/${groupId}/members/${manifest.customerLinkMemberId}/representative`;
      const trackedRejected = pathResponses(ownerTrack, conflictRejectPath).filter(entry => entry.status === 400 &&
        entry.body?.error === API_CONFLICT_MESSAGE);
      assert.equal(trackedRejected.length, 1, 'exactly one verified Q-38 identity-conflict rejection 400');
      let excluded = 0;
      let rejected = 0;
      for (const current of panels) {
        const before = current.failedResponses.length;
        current.failedResponses = current.failedResponses.filter(entry => !(
          entry.status === 403 && allowedChallenges.has(entry.method + ' ' + entry.path)));
        excluded += before - current.failedResponses.length;
        const beforeRejected = current.failedResponses.length;
        current.failedResponses = current.failedResponses.filter(entry => !(
          entry.status === 400 && entry.method === 'POST' && entry.path === conflictRejectPath));
        rejected += beforeRejected - current.failedResponses.length;
        h.assertClean(current);
        assert.equal(current.interceptCalls.length, 0, 'zero page.route interception registered');
        assert.ok(current.api.length > 0, 'browser issued real API calls');
        assert.ok(current.api.every(entry => entry.origin === current.baseUrl || entry.origin === env.baseUrl),
          'all /api calls hit the loopback real host');
      }
      const trackedChallenges = ownerTrack.responses.filter(entry => entry.status === 403).length;
      assert.equal(excluded, trackedChallenges, 'only verified real approval-challenge 403s are excluded');
      assert.equal(rejected, trackedRejected.length, 'only the verified Q-38 identity-conflict rejection 400 is excluded');
      record.api = {
        calls: panels.reduce((sum, current) => sum + current.api.length, 0),
        challenge403: excluded,
        conflictRejected: rejected,
        approvalPrompts: dialogs.filter(entry => !entry.retryPrompt).length,
        panels: panels.length
      };
    });

    record.dialogs = dialogs.map(entry => ({ message: entry.message, controlOk: entry.controlOk, retryPrompt: !!entry.retryPrompt }));
    for (const entry of results) record.steps.push(entry);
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
    for (const current of panels) await current.context.close().catch(() => {});
    if (browser) await browser.close().catch(() => {});
    if (host) await host.stop().catch(() => {});
    if (env) await env.cleanup();
  }
})();
