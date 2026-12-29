'use strict';
// C10U — S-01/S-01b group members, member picker and operator leave notification (L3-real).
// Real Chromium → real application host (loopback Kestrel relay in front of the real
// Program/API host) → disposable PostgreSQL. No /api/** interception.
//
// The owner and operator panel actions that mutate membership (membership approval, row
// role assignment) are guarded by the real independent Telegram approval provider
// (TelegramSensitiveApproval). As in 22-manager-policy-notice, the test-only host bridge
// (tests/GoldSettle.Tests/RealE2EPolicyHost.cs) replaces only the outbound Telegram
// transport with a synthetic in-process handler; every browser /api/** request reaches
// the real API host and the disposable PostgreSQL database.
//
// E2E-C10U-1: owner picks an observed member from the picker, assigns Operator through the
//             real independent approval, reloads, and the role is read back from PG.
// E2E-C10U-2: all role selects offer exactly بدون نقش / اپراتور / حسابدار; the real API
//             rejects role 3/4 through the real approval flow.
// E2E-C10U-3: the seeded leave event shows the operator bell/badge + popover; ack clears
//             the count and persists; role/access are untouched (no auto-revoke).
// E2E-C10U-4: operator has no mutation controls; visual/dark/mobile/no-overflow; existing
//             host state and financial rows unchanged; host restart persistence.
//
// Run:
//   GOLDSETTLE_TEST_PG=<disposable server> NODE_PATH=<playwright folder> \
//   CHROMIUM_PATH=<chrome/chromium> node tests/e2e-real/23-group-members.cjs
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const h = require('./lib/harness.cjs');

const NAME = '23-group-members';
const GROUP_TITLE = 'گروه آزمایشی مصنوعی';
const ROLE_OPTIONS = ['بدون نقش', 'اپراتور', 'حسابدار'];
const BELL_LABEL = 'اعلان‌های عضویت';
const POPOVER_LABEL = 'اعلان‌های عضویت';
const EMPTY_ALERTS = 'اعلان بررسی‌نشده‌ای وجود ندارد.';
const ACK_NOTE = 'دسترسی این عضو به‌صورت خودکار لغو نشد؛ خروج فقط علامت‌گذاری شده است.';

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

// Opens a member-table row by its displayed name.
function rowFor(page, name) {
  return page.locator('.member-panel table.r-table tbody tr').filter({ hasText: name });
}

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

// Completes a panel-sensitive POST through the real independent Telegram approval:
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

(async () => {
  let env;
  let host;
  let browser;
  let ownerPanel;
  let operatorPanel;
  let afterOwner;
  let afterOperator;
  const panels = [];
  const record = { scenario: 'E2E-C10U-1..4', task: 'C10U', steps: [], screenshots: [] };
  const dialogs = [];
  const shotsDir = path.join(os.tmpdir(), 'gs-c10u-shots');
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
    const leaveEventId = manifest.leaveEventId;
    record.fixture = {
      panelPort: manifest.panelPort,
      database: manifest.database,
      groupChatId: groupId,
      leaveEventId,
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
      assert.equal(ownerState.json.memberAlerts, 1, 'one unacknowledged leave event is seeded');
      assert.ok(!JSON.stringify(ownerState.json).includes('کریمی'), 'owner /api/state never carries member names');
      const group = ownerState.json.state.groups.find(item => item.chatId === groupId);
      assert.ok(group, 'seeded connected group is returned by /api/state');
      assert.equal(group.title, GROUP_TITLE);
      assert.equal(group.roles[String(manifest.operatorId)], 1, 'seeded operator keeps Operator role');
      assert.equal(group.roles[String(manifest.leftMemberId)], 1, 'seeded left member keeps Operator role');
      baseline.orders = ownerState.json.state.orders.length;
      baseline.entries = ownerState.json.state.entries.length;
      baseline.bindings = ownerState.json.state.bindings.length;

      const operatorState = await h.apiRequest(host.baseUrl, '/api/state', { token: operatorToken });
      assert.equal(operatorState.status, 200);
      assert.equal(operatorState.json.role, 'operator');
      assert.equal(operatorState.json.memberAlerts, 1, 'operator receives only the integer alert count');
      assert.deepEqual(operatorState.json.state.groups, [], 'operator snapshot carries no group list');
      assert.equal(operatorState.json.state.bindings, null, 'operator snapshot carries no bindings');
      assert.ok(!JSON.stringify(operatorState.json).includes('کریمی'), 'operator /api/state never carries member names');

      const members = await h.apiRequest(host.baseUrl, `/api/groups/${groupId}/members?page=1&pageSize=100`, { token: ownerToken });
      assert.equal(members.status, 200);
      assert.equal(members.json.total, 8, 'five seeded observed members plus three legacy staff observations');
      const left = memberById(members.json, manifest.leftMemberId);
      assert.equal(left.status, 'left');
      assert.ok(left.flaggedAt, 'left member is flagged');
      assert.equal(left.acknowledgedAt, null);
      assert.equal(left.role, 1, 'left member still holds Operator role (no auto-revoke)');
      baseline.leftSenderAccess = left.senderAccess;
      assert.equal(memberById(members.json, manifest.observedMemberId).role, null);
      assert.equal(memberById(members.json, manifest.rowRoleMemberId).role, null);
      assert.equal(memberById(members.json, manifest.customerLinkMemberId).customerCode, null);

      const operatorMembers = await h.apiRequest(host.baseUrl, `/api/groups/${groupId}/members?page=1&pageSize=100`, { token: operatorToken });
      assert.equal(operatorMembers.status, 200, 'operator can read the group-scoped member list via the real API');
      assert.equal(operatorMembers.json.total, 8);
      assert.ok(operatorMembers.json.items.every(item => item.panelAccount === null), 'C11U4: panel-account details stay owner-only');

      const events = await h.apiRequest(host.baseUrl, '/api/member-events?unacknowledged=true', { token: operatorToken });
      assert.equal(events.status, 200);
      assert.equal(events.json.total, 1);
      assert.equal(events.json.items[0].id, leaveEventId);
      assert.equal(events.json.items[0].kind, 'left');
      assert.equal(events.json.items[0].userId, manifest.leftMemberId);
      assert.ok(events.json.items[0].displayName.includes('کریمی'));
      assert.equal(events.json.items[0].chatTitle, GROUP_TITLE);
      record.baseline = {
        ownerMemberAlerts: ownerState.json.memberAlerts,
        operatorMemberAlerts: operatorState.json.memberAlerts,
        operatorGroups: operatorState.json.state.groups.length,
        operatorBindings: operatorState.json.state.bindings,
        members: members.json.total,
        events: events.json.total,
        orders: baseline.orders,
        entries: baseline.entries
      };
    });

    const memberRequests = [];
    const memberResponses = [];
    let ownerTrack;
    await step('owner-login-groups-member-panel', async () => {
      ownerPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(ownerPanel);
      const page = ownerPanel.page;
      ownerTrack = trackCalls(page, ['/api/allow', `/api/groups/${groupId}/members/refresh`, `/api/groups/${groupId}/member-enrollment`,
        `/api/groups/${groupId}/members/${manifest.rowRoleMemberId}/role`, `/api/groups/${groupId}/members/${manifest.customerLinkMemberId}/customer-link`,
        `/api/groups/${groupId}/members/${manifest.representativeCandidateId}/representative`, '/api/customers']);
      page.on('request', request => {
        const url = new URL(request.url());
        if (url.pathname === `/api/groups/${groupId}/members`) memberRequests.push(url.search);
      });
      page.on('response', response => {
        const url = new URL(response.url());
        if (url.pathname === `/api/groups/${groupId}/members`) memberResponses.push(response.status());
      });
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
      await waitFor(() => memberResponses.includes(200), 'GET members 200');

      assert.equal(await page.locator('.member-panel .note.warn').count(), 1, 'flagged leave note is shown once');
      const warn = await page.locator('.member-panel .note.warn').innerText();
      assert.ok(warn.includes('حسین کریمی از گروه خارج شده است'), `flagged note names the member: ${warn}`);
      assert.ok(warn.includes('دسترسی به‌صورت خودکار لغو نشد'), 'flagged note states access was not auto-revoked');

      const leftRow = rowFor(page, 'حسین کریمی');
      assert.match(await leftRow.locator('td[data-l="وضعیت"] .tag').innerText(), /خارج‌شده · نیازمند بررسی/);
      assert.equal((await leftRow.locator('td[data-l="نقش فعلی"] .tag').innerText()).trim(), 'اپراتور');
      assert.equal((await rowFor(page, 'مریم احمدی').locator('td[data-l="نقش فعلی"]').innerText()).trim(), 'بدون نقش');
      assert.equal((await rowFor(page, 'سارا محمدی').locator('td[data-l="وضعیت"] .tag').innerText()).trim(), 'حاضر');

      // C11U4 (S-15): classification column, three-plane legend, indicators and owner row actions.
      const headers = (await page.locator('.member-panel table.r-table thead th').allTextContents()).map(text => text.trim());
      assert.ok(headers.includes('نوع عضو'), 'member table exposes the «نوع عضو» classification column');
      const legend = page.locator('.member-panel .member-legend');
      assert.equal(await legend.count(), 1, 'three-plane legend is rendered once');
      assert.deepEqual((await legend.locator('.tag').allTextContents()).map(text => text.trim()),
        ['دسترسی گروه تلگرام', 'دسترسی پنل وب', 'دسترسی اپ مشتری'], 'legend shows the exact three plane labels');
      const typeCell = name => rowFor(page, name).locator('td[data-l="نوع عضو"]');
      for (const [name, expected] of [['101', 'کارمند'], ['102', 'کارمند'], ['103', 'کارمند'],
        ['مریم احمدی', 'نامشخص'], ['حسین کریمی', 'نامشخص'], ['نگار رضایی', 'نامشخص'], ['سارا محمدی', 'نامشخص'], ['رضا کاظمی', 'نامشخص']]) {
        assert.deepEqual((await typeCell(name).locator('.tag').allTextContents()).map(text => text.trim()), [expected],
          `${name} classification tag`);
      }
      assert.equal(await page.locator('.member-panel .member-conflict-tag').count(), 0, 'no identity conflict at baseline');
      assert.equal((await typeCell('مریم احمدی').locator('small.member-indicators').innerText()).trim(), 'بدون هویت');
      assert.equal((await typeCell('101').locator('small.member-indicators').innerText()).trim(), 'کارمند فعال (پیکربندی) · نقش پنل: مالک');
      assert.equal(await rowFor(page, '101').getByRole('button', { name: 'ایجاد/اتصال حساب پنل', exact: true }).count(), 0,
        'staff row does not offer panel account creation');
      assert.equal(await rowFor(page, 'مریم احمدی').getByRole('button', { name: 'ایجاد/اتصال حساب پنل', exact: true }).count(), 1);
      assert.equal(await rowFor(page, 'مریم احمدی').getByRole('button', { name: 'نمایش سه سطح دسترسی', exact: true }).count(), 1);
      assert.equal((await h.apiRequest(host.baseUrl, `/api/groups/${groupId}/members/${manifest.observedMemberId}/access`, { token: operatorToken })).status, 403,
        'C11U4: three-plane access read model is owner-only');

      const bell = page.getByRole('button', { name: BELL_LABEL, exact: true });
      assert.equal(await bell.getAttribute('aria-expanded'), 'false');
      await waitFor(async () => (await bell.locator('.bell-badge').count()) === 1, 'owner bell badge from memberAlerts');
      assert.equal((await bell.locator('.bell-badge').innerText()).trim(), '۱');
      record.panel = {
        rows: 8,
        flaggedNote: true,
        bellBadge: '۱',
        roleOptions: await page.locator('select[name=role] option').allTextContents()
      };
    });

    await step('e2e-c10u-1-picker-assigns-operator-through-real-approval', async () => {
      const page = ownerPanel.page;
      const picker = page.getByLabel('انتخاب از اعضای گروه', { exact: true });
      assert.equal(await picker.evaluate(element => element.tagName), 'SELECT');
      await picker.selectOption(String(manifest.observedMemberId));
      assert.equal(await page.getByLabel('شناسه عددی تلگرام', { exact: true }).inputValue(), String(manifest.observedMemberId),
        'picker fills the preserved numeric Telegram ID input');
      await page.locator('select[name=role]').selectOption('1');
      await page.getByRole('button', { name: 'ثبت عضویت', exact: true }).click();
      await page.getByText('عضویت به‌روز شد.').waitFor();
      await waitFor(() => ownerTrack.requests.some(entry => entry.path === '/api/allow'), '/api/allow request');
      const allowRequests = ownerTrack.requests.filter(entry => entry.path === '/api/allow');
      const allowResponses = ownerTrack.responses.filter(entry => entry.path === '/api/allow');
      await waitFor(() => allowResponses.length >= 2 && allowResponses.every(entry => entry.body !== null), 'allow responses');
      assert.ok(allowRequests.length >= 2, `two allow calls expected, saw ${allowRequests.length}`);
      assert.equal(allowRequests[0].approval, null, 'first allow call has no approval header');
      assert.ok(allowRequests.slice(1).every(entry => entry.approval), 'retry calls carry the approval header');
      assert.ok(allowRequests.every(entry => entry.postData === allowRequests[0].postData), 'every allow call sends the identical body');
      assert.deepEqual(JSON.parse(allowRequests[0].postData), {
        chatId: String(groupId), userId: String(manifest.observedMemberId), role: 1
      });
      const first = allowResponses[0];
      assert.equal(first.status, 403, 'first allow call is challenged by the real approval gate');
      assert.equal(first.body.approvalRequired, true);
      assert.equal(first.body.approval.action, 'عضویت کارکنان');
      assert.match(first.body.approval.command, /^\/approve [0-9A-F]{32}$/);
      const approvalId = first.body.approval.id;
      assert.ok(allowRequests.slice(1).every(entry => entry.approval === approvalId), 'retries send the exact approval id');
      const last = allowResponses[allowResponses.length - 1];
      assert.equal(last.status, 200, 'approved membership call succeeds');
      const allowDialog = dialogs.find(entry => entry.message.includes('عضویت کارکنان') && !entry.retryPrompt);
      assert.ok(allowDialog, 'native prompt named the panel operation');
      assert.equal(allowDialog.command, first.body.approval.command, 'prompt carried the real /approve command');
      assert.ok(allowDialog.controlOk, 'synthetic Telegram approval accepted');

      // Role persists in the real API/PG and is reflected in the row after a refresh.
      await waitFor(async () => {
        const list = await h.apiRequest(host.baseUrl, `/api/groups/${groupId}/members?search=${manifest.observedMemberId}`, { token: ownerToken });
        return list.status === 200 && memberById(list.json, manifest.observedMemberId)?.role === 1;
      }, 'member role persisted as Operator via real API');
      const list = await h.apiRequest(host.baseUrl, `/api/groups/${groupId}/members?search=${manifest.observedMemberId}`, { token: ownerToken });
      assert.equal(list.json.total, 1);
      assert.equal(memberById(list.json, manifest.observedMemberId).role, 1);
      const state = await h.apiRequest(host.baseUrl, '/api/state', { token: ownerToken });
      const group = state.json.state.groups.find(item => item.chatId === groupId);
      assert.equal(group.roles[String(manifest.observedMemberId)], 1, 'server group roles now include the picked member as Operator');
      await waitFor(async () => (await rowFor(page, 'مریم احمدی').locator('td[data-l="نقش فعلی"] .tag').count()) === 1,
        'row role tag refreshed after allow');
      assert.equal((await rowFor(page, 'مریم احمدی').locator('td[data-l="نقش فعلی"] .tag').innerText()).trim(), 'اپراتور');

      // Real page reload + login: the role is read back from PostgreSQL.
      await page.reload();
      await h.waitForLogin(page);
      await h.login(page, ownerToken);
      await selectMemberPanel(page);
      await waitRows(page, 8, 'rows after reload');
      assert.equal((await rowFor(page, 'مریم احمدی').locator('td[data-l="نقش فعلی"] .tag').innerText()).trim(), 'اپراتور',
        'picked member still shows Operator after a real reload');
      record.c10u1 = {
        pickedMember: manifest.observedMemberId,
        allowCalls: allowRequests.length,
        firstStatus: first.status,
        lastStatus: last.status,
        prompt: allowDialog.message,
        roleAfterReload: 1
      };
    });

    await step('e2e-c10u-2-role-options-and-api-rejects-3-4', async () => {
      const page = ownerPanel.page;
      assert.deepEqual(await page.locator('select[name=role] option').allTextContents(), ROLE_OPTIONS,
        'membership role select offers exactly بدون نقش/اپراتور/حسابدار');
      assert.deepEqual(await page.locator('select[name=role] option').evaluateAll(options => options.map(option => option.value)),
        ['', '1', '2']);
      const rowSelect = rowFor(page, 'رضا کاظمی').locator(`select[name=rowRole${manifest.rowRoleMemberId}]`);
      assert.deepEqual(await rowSelect.locator('option').allTextContents(), ROLE_OPTIONS,
        'row role select offers exactly بدون نقش/اپراتور/حسابدار');
      assert.deepEqual(await rowSelect.locator('option').evaluateAll(options => options.map(option => option.value)),
        ['', '1', '2']);
      for (const [name, id] of [['مریم احمدی', manifest.observedMemberId], ['حسین کریمی', manifest.leftMemberId],
        ['نگار رضایی', manifest.customerLinkMemberId], ['سارا محمدی', manifest.representativeCandidateId], ['رضا کاظمی', manifest.rowRoleMemberId]]) {
        const values = await rowFor(page, name).locator(`select[name=rowRole${id}] option`).evaluateAll(options => options.map(option => option.value));
        assert.deepEqual(values, ['', '1', '2'], `row ${name} never offers Manager/Support/Owner`);
      }
      const rejections = [];
      for (const role of [3, 4]) {
        const path = `/api/groups/${groupId}/members/${manifest.rowRoleMemberId}/role`;
        const outcome = await approveAndPost(host.baseUrl, path, { role }, ownerToken, ownerId);
        assert.equal(outcome.first.status, 403, `role ${role} first call is challenged by the real approval gate`);
        assert.equal(outcome.first.json.approvalRequired, true);
        assert.equal(outcome.first.json.approval.action, 'تعیین نقش عضو');
        assert.equal(outcome.retry.status, 400, `role ${role} is rejected by the real API after approval`);
        assert.match(outcome.retry.json.error, /فقط نقش اپراتور یا حسابدار/);
        rejections.push({ role, first: outcome.first.status, retry: outcome.retry.status, error: outcome.retry.json.error });
      }
      const list = await h.apiRequest(host.baseUrl, `/api/groups/${groupId}/members?search=${manifest.rowRoleMemberId}`, { token: ownerToken });
      assert.equal(memberById(list.json, manifest.rowRoleMemberId).role, null, 'rejected role attempts never changed the member');
      record.c10u2 = { roleOptions: ROLE_OPTIONS, rejections };
    });

    await step('row-role-action-accountant-through-real-approval', async () => {
      const page = ownerPanel.page;
      const row = rowFor(page, 'رضا کاظمی');
      await row.locator(`select[name=rowRole${manifest.rowRoleMemberId}]`).selectOption('2');
      await row.getByRole('button', { name: 'ثبت نقش', exact: true }).click();
      await page.getByText('نقش عضو به‌روز شد.').waitFor();
      const rolePath = `/api/groups/${groupId}/members/${manifest.rowRoleMemberId}/role`;
      const requests = ownerTrack.requests.filter(entry => entry.path === rolePath);
      const responses = ownerTrack.responses.filter(entry => entry.path === rolePath);
      await waitFor(() => responses.length >= 2 && responses.every(entry => entry.body !== null), 'row role responses');
      assert.equal(requests[0].approval, null);
      assert.ok(requests.slice(1).every(entry => entry.approval), 'row role retry carries the approval header');
      assert.ok(requests.every(entry => entry.postData === requests[0].postData));
      assert.deepEqual(JSON.parse(requests[0].postData), { role: 2 });
      const first = responses[0];
      assert.equal(first.status, 403);
      assert.equal(first.body.approval.action, 'تعیین نقش عضو');
      const last = responses[responses.length - 1];
      assert.equal(last.status, 200);
      const roleDialog = dialogs.find(entry => entry.message.includes('تعیین نقش عضو') && !entry.retryPrompt);
      assert.ok(roleDialog, 'row role action went through the existing independent approval prompt');
      await waitFor(async () => {
        const list = await h.apiRequest(host.baseUrl, `/api/groups/${groupId}/members?search=${manifest.rowRoleMemberId}`, { token: ownerToken });
        return memberById(list.json, manifest.rowRoleMemberId)?.role === 2;
      }, 'row role persisted as Accountant');
      await waitFor(async () => (await row.locator('td[data-l="نقش فعلی"] .tag').count()) === 1, 'row tag refreshed');
      assert.equal((await row.locator('td[data-l="نقش فعلی"] .tag').innerText()).trim(), 'حسابدار');
      record.rowRole = { calls: requests.length, firstStatus: first.status, lastStatus: last.status, role: 2 };
    });

    await step('member-search-and-status-filters', async () => {
      const page = ownerPanel.page;
      const before = memberRequests.length;
      await page.getByLabel('جستجوی نام یا @نام‌کاربری', { exact: true }).fill('حسین');
      await page.getByRole('button', { name: 'اعمال فیلتر', exact: true }).click();
      await waitFor(() => memberRequests.length > before && memberRequests[memberRequests.length - 1].includes('search='), 'search query request');
      await waitRows(page, 1, 'search filter leaves one row');
      assert.equal(await rowFor(page, 'حسین کریمی').count(), 1);
      const searchQuery = decodeURIComponent(memberRequests[memberRequests.length - 1]);
      assert.match(searchQuery, /search=حسین/);

      await page.getByLabel('جستجوی نام یا @نام‌کاربری', { exact: true }).fill('');
      await page.locator('select[name=memberStatus]').selectOption('present');
      const beforeStatus = memberRequests.length;
      await page.getByRole('button', { name: 'اعمال فیلتر', exact: true }).click();
      await waitFor(() => memberRequests.length > beforeStatus && memberRequests[memberRequests.length - 1].includes('status=present'), 'status query request');
      await waitRows(page, 7, 'present filter shows seven rows');
      assert.equal(await rowFor(page, 'حسین کریمی').count(), 0);

      await page.locator('select[name=memberStatus]').selectOption('flagged');
      const beforeFlagged = memberRequests.length;
      await page.getByRole('button', { name: 'اعمال فیلتر', exact: true }).click();
      await waitFor(() => memberRequests.length > beforeFlagged && memberRequests[memberRequests.length - 1].includes('status=flagged'), 'flagged query request');
      await waitRows(page, 1, 'flagged filter shows the left member');
      assert.equal(await rowFor(page, 'حسین کریمی').count(), 1);

      await page.locator('select[name=memberStatus]').selectOption('');
      await page.getByRole('button', { name: 'اعمال فیلتر', exact: true }).click();
      await waitRows(page, 8, 'filters reset to all eight rows');
      record.filters = { search: 'حسین', present: 7, flagged: 1, all: 8 };
    });

    await step('refresh-admins-and-member-enrollment', async () => {
      const page = ownerPanel.page;
      await page.getByRole('button', { name: 'به‌روزرسانی فهرست مدیران', exact: true }).click();
      await page.getByText('فهرست مدیران از تلگرام خوانده و با مشاهدات ادغام شد.').waitFor();
      const refreshResponses = ownerTrack.responses.filter(entry => entry.path === `/api/groups/${groupId}/members/refresh`);
      await waitFor(() => refreshResponses.length >= 1 && refreshResponses[0].body !== null, 'refresh response');
      assert.equal(refreshResponses[0].status, 200, 'refresh reads getChatAdministrators from the synthetic Telegram transport');
      await waitRows(page, 9, 'refresh merges the synthetic admin');
      const adminRow = rowFor(page, 'مدیر تلگرام');
      assert.equal(await adminRow.count(), 1);
      assert.match(await adminRow.locator('td[data-l="وضعیت"]').innerText(), /حاضر/);
      assert.match(await adminRow.locator('td[data-l="وضعیت"]').innerText(), /منبع: admin/);
      const header = await page.locator('.member-panel .member-head').innerText();
      assert.ok(!header.includes('آخرین تازه‌سازی فهرست مدیران: —'), `refresh timestamp is shown: ${header}`);
      const state = await h.apiRequest(host.baseUrl, '/api/state', { token: ownerToken });
      assert.ok(!JSON.stringify(state.json).includes('تلگرام'), 'admin name never appears in /api/state');

      await page.getByRole('button', { name: 'ساخت کد عضویت (/member)', exact: true }).click();
      const card = page.locator('.enrollment-card');
      await card.waitFor();
      const enrollResponses = ownerTrack.responses.filter(entry => entry.path === `/api/groups/${groupId}/member-enrollment`);
      await waitFor(() => enrollResponses.length >= 1 && enrollResponses[0].body !== null, 'enrollment response');
      assert.equal(enrollResponses[0].status, 200);
      const code = enrollResponses[0].body.code;
      assert.match(code, /^[0-9A-F]{32}$/);
      const command = enrollResponses[0].body.command || `/member ${code}`;
      assert.equal((await card.locator('code').innerText()).trim(), command);
      assert.match(await card.innerText(), /۵ دقیقه/);
      await card.getByRole('button', { name: 'کپی فرمان', exact: true }).click();
      await waitFor(async () => /کپی شد\.|کپی خودکار ممکن نیست/.test(await page.locator('.member-panel').innerText()), 'copy notice');
      // Enrollment is one-use and grants nothing by itself.
      const afterEnroll = await h.apiRequest(host.baseUrl, `/api/groups/${groupId}/members?search=${manifest.observedMemberId}`, { token: ownerToken });
      assert.equal(memberById(afterEnroll.json, manifest.observedMemberId).role, 1, 'enrollment does not alter roles');
      record.refresh = { adminMerged: 777010, rows: 9, enrollmentCommand: command };
    });

    await step('customer-link-dialog', async () => {
      const page = ownerPanel.page;
      const customersBefore = await h.apiRequest(host.baseUrl, '/api/customers?page=1&pageSize=100', { token: ownerToken });
      assert.equal(customersBefore.status, 200);
      assert.equal(customersBefore.json.total, 2, 'only existing profiles are offered');
      const row = rowFor(page, 'نگار رضایی');
      await row.getByRole('button', { name: 'اتصال به مشتری…', exact: true }).click();
      const dialog = page.getByRole('dialog', { name: 'اتصال عضو به مشتری', exact: true });
      await dialog.waitFor();
      await dialog.getByLabel('جستجوی مشتری', { exact: true }).fill('بهرام');
      // C11U2: the dialog fetches /api/customers asynchronously; wait for the filtered option
      // instead of racing the fetch before asserting the exact option list.
      await dialog.locator('select[name=linkCustomer] option').filter({ hasText: '21 · بهرام نادری' }).waitFor({ state: 'attached' });
      const options = await dialog.locator('select[name=linkCustomer] option').allTextContents();
      assert.deepEqual(options, ['انتخاب مشتری…', '21 · بهرام نادری'], 'search narrows the existing-customer select');
      await dialog.locator('select[name=linkCustomer]').selectOption(profile21);
      await dialog.getByRole('button', { name: 'اتصال', exact: true }).click();
      await page.getByText('عضو به مشتری متصل شد.').waitFor();
      const linkResponses = ownerTrack.responses.filter(entry => entry.path === `/api/groups/${groupId}/members/${manifest.customerLinkMemberId}/customer-link`);
      await waitFor(() => linkResponses.length >= 1 && linkResponses[0].body !== null, 'customer-link response');
      assert.equal(linkResponses[0].status, 200);
      const linkRequests = ownerTrack.requests.filter(entry => entry.path === `/api/groups/${groupId}/members/${manifest.customerLinkMemberId}/customer-link`);
      assert.deepEqual(JSON.parse(linkRequests[0].postData), { customerId: profile21, expectedVersion: 1 });
      assert.equal(await dialog.count(), 0, 'customer-link dialog closes after success');
      await waitFor(async () => (await row.locator('td[data-l="اتصال مشتری"]').innerText()).includes('21'), 'row shows customer code 21');
      const customersAfter = await h.apiRequest(host.baseUrl, '/api/customers?page=1&pageSize=100', { token: ownerToken });
      assert.equal(customersAfter.json.total, 2, 'customer-link never creates a customer');
      const profile = await h.apiRequest(host.baseUrl, `/api/customers/${profile21}`, { token: ownerToken });
      assert.equal(profile.status, 200);
      assert.equal(profile.json.telegramUserId, String(manifest.customerLinkMemberId));
      assert.equal(profile.json.version, 2);
      const linked = await h.apiRequest(host.baseUrl, `/api/groups/${groupId}/members?search=${manifest.customerLinkMemberId}`, { token: ownerToken });
      assert.equal(memberById(linked.json, manifest.customerLinkMemberId).customerCode, '21');
      assert.equal(memberById(linked.json, manifest.customerLinkMemberId).customerId, profile21);
      const ownerState = await h.apiRequest(host.baseUrl, '/api/state', { token: ownerToken });
      assert.equal(ownerState.json.state.orders.length, baseline.orders, 'customer-link creates no financial row');
      assert.equal(ownerState.json.state.entries.length, baseline.entries, 'customer-link creates no entry');
      record.customerLink = { member: manifest.customerLinkMemberId, customerCode: '21', profileVersion: profile.json.version };
    });

    await step('representative-dialog-creates-pending-only', async () => {
      const page = ownerPanel.page;
      const row = rowFor(page, 'سارا محمدی');
      await row.getByRole('button', { name: 'ثبت به‌عنوان نماینده', exact: true }).click();
      const dialog = page.getByRole('dialog', { name: 'ثبت عضو به‌عنوان نماینده', exact: true });
      await dialog.waitFor();
      assert.equal(await dialog.getByLabel('نام کامل', { exact: true }).inputValue(), 'سارا محمدی', 'name pre-filled from the observation');
      await dialog.getByLabel('موبایل', { exact: true }).fill('09120000004');
      await dialog.getByRole('button', { name: 'ثبت نماینده', exact: true }).click();
      await page.getByText('نماینده ثبت شد؛ دسترسی نیازمند تأیید مستقل است.').waitFor();
      const repResponses = ownerTrack.responses.filter(entry => entry.path === `/api/groups/${groupId}/members/${manifest.representativeCandidateId}/representative`);
      await waitFor(() => repResponses.length >= 1 && repResponses[0].body !== null, 'representative response');
      assert.equal(repResponses[0].status, 200);
      const repRequests = ownerTrack.requests.filter(entry => entry.path === `/api/groups/${groupId}/members/${manifest.representativeCandidateId}/representative`);
      assert.deepEqual(JSON.parse(repRequests[0].postData), {
        fullName: 'سارا محمدی', mobile: '09120000004',
        telegramUserId: String(manifest.representativeCandidateId), groups: [String(groupId)]
      });
      await waitFor(async () => (await row.locator('td[data-l="اتصال مشتری"]').innerText()).includes('نماینده: در انتظار دسترسی'),
        'row shows PENDING representative status');
      const reps = await h.apiRequest(host.baseUrl, `/api/customers/${profile12}/representatives`, { token: ownerToken });
      assert.equal(reps.status, 200);
      const rep = reps.json.find(item => item.telegramUserId === String(manifest.representativeCandidateId));
      assert.ok(rep, 'representative registered under the connected customer profile');
      assert.equal(rep.status, 'PENDING', 'registration creates a PENDING representative only');
      assert.equal(rep.mobile, '+989120000004', 'mobile is normalized by the existing representative validation');
      assert.equal(rep.groups[0], String(groupId));
      const members = await h.apiRequest(host.baseUrl, `/api/groups/${groupId}/members?search=${manifest.representativeCandidateId}`, { token: ownerToken });
      assert.equal(memberById(members.json, manifest.representativeCandidateId).representativeStatus, 'PENDING');
      assert.equal(memberById(members.json, manifest.representativeCandidateId).role, null, 'representative registration grants no staff role');
      record.representative = { member: manifest.representativeCandidateId, status: rep.status, groups: rep.groups };
    });

    await step('e2e-c10u-3-operator-bell-popover-ack', async () => {
      operatorPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(operatorPanel);
      const page = operatorPanel.page;
      await operatorLogin(operatorPanel, operatorToken, env.baseUrl);
      assert.equal(await page.locator('.rail-link').filter({ hasText: 'اتصال گروه‌ها' }).count(), 0, 'operator has no Groups tab');
      assert.equal(await page.locator('.rail-link').filter({ hasText: 'مدیریت مشتریان' }).count(), 0, 'operator has no Customers tab');
      for (const label of ['ثبت عضویت', 'ثبت نقش', 'به‌روزرسانی فهرست مدیران', 'ساخت کد عضویت (/member)', 'ثبت دسترسی فرستنده', 'لغو اتصال', 'ثبت به‌عنوان نماینده', 'اتصال به مشتری…',
        'نمایش سه سطح دسترسی', 'ایجاد/اتصال حساب پنل', 'تأیید دسترسی نماینده', 'لغو دسترسی نماینده']) {
        assert.equal(await page.getByRole('button', { name: label, exact: true }).count(), 0, `operator has no «${label}» control`);
      }
      const bell = page.getByRole('button', { name: BELL_LABEL, exact: true });
      assert.equal(await bell.getAttribute('aria-haspopup'), 'dialog');
      await waitFor(async () => (await bell.locator('.bell-badge').count()) === 1, 'operator bell badge');
      assert.equal((await bell.locator('.bell-badge').innerText()).trim(), '۱');

      await bell.click();
      const popover = page.getByRole('dialog', { name: POPOVER_LABEL, exact: true });
      await popover.waitFor();
      await popover.getByRole('heading', { name: 'اعلان‌های خروج اعضا', exact: true }).waitFor();
      await waitFor(async () => (await popover.locator('.bell-item').count()) === 1, 'one unacknowledged leave event');
      const item = popover.locator('.bell-item').first();
      assert.match(await item.innerText(), /خروج از گروه/);
      assert.match(await item.innerText(), /حسین کریمی/);
      assert.match(await item.innerText(), /777002/);
      assert.match(await item.innerText(), /گروه آزمایشی مصنوعی/);
      assert.ok((await popover.innerText()).includes(ACK_NOTE), 'popover states that access was not auto-revoked');
      const eventRequests = operatorPanel.api.filter(entry => entry.method === 'GET' && entry.path === '/api/member-events');
      assert.ok(eventRequests.length >= 1 && eventRequests.every(entry => entry.status === 200), 'real member-events API answered 200');

      const stateLoadsBeforeAck = countApi(operatorPanel, 'GET', '/api/state', 200);
      await popover.getByRole('button', { name: 'علامت‌گذاری بررسی‌شده', exact: true }).click();
      await popover.getByText(EMPTY_ALERTS, { exact: true }).waitFor();
      await waitFor(async () => (await bell.locator('.bell-badge').count()) === 0, 'badge cleared after acknowledgement');
      const ackCalls = operatorPanel.api.filter(entry => entry.method === 'POST' && entry.path === `/api/member-events/${leaveEventId}/ack`);
      assert.ok(ackCalls.length === 1 && ackCalls[0].status === 200, 'real ack API answered 200');
      await waitFor(() => countApi(operatorPanel, 'GET', '/api/state', 200) > stateLoadsBeforeAck, 'state refreshed after ack');

      // Escape closes and reopening stays empty.
      await page.keyboard.press('Escape');
      await waitFor(async () => (await popover.count()) === 0, 'Escape closes popover');
      await bell.click();
      await page.getByRole('dialog', { name: POPOVER_LABEL, exact: true }).getByText(EMPTY_ALERTS, { exact: true }).waitFor();
      await page.getByRole('dialog', { name: POPOVER_LABEL, exact: true }).getByRole('button', { name: 'بستن اعلان‌ها', exact: true }).click();
      await waitFor(async () => (await page.getByRole('dialog', { name: POPOVER_LABEL, exact: true }).count()) === 0, 'close button closes popover');

      // Real reload: ack persisted in PostgreSQL, count stays zero.
      await page.reload();
      await h.waitForLogin(page);
      await h.login(page, operatorToken);
      await page.getByRole('heading', { name: 'مرکز عملیات GoldSettle', level: 1 }).waitFor();
      await waitFor(async () => (await bell.locator('.bell-badge').count()) === 0, 'no badge after reload');
      const operatorState = await h.apiRequest(host.baseUrl, '/api/state', { token: operatorToken });
      assert.equal(operatorState.json.memberAlerts, 0, 'operator memberAlerts is zero after ack');
      const events = await h.apiRequest(host.baseUrl, '/api/member-events?unacknowledged=true', { token: operatorToken });
      assert.equal(events.json.total, 0);

      // Acknowledging a leave never revokes the member's role or sender access.
      const members = await h.apiRequest(host.baseUrl, `/api/groups/${groupId}/members?page=1&pageSize=100`, { token: ownerToken });
      const left = memberById(members.json, manifest.leftMemberId);
      assert.ok(left, 'left member is still listed');
      assert.equal(left.status, 'left');
      assert.equal(left.role, 1, 'Operator role untouched by leave acknowledgement');
      assert.equal(left.senderAccess, baseline.leftSenderAccess, 'sender access untouched by leave acknowledgement');
      assert.ok(left.acknowledgedAt, 'left observation is acknowledged');
      assert.equal(left.acknowledgedBy, manifest.operatorId);
      const ownerState = await h.apiRequest(host.baseUrl, '/api/state', { token: ownerToken });
      const group = ownerState.json.state.groups.find(item => item.chatId === groupId);
      assert.equal(group.roles[String(manifest.leftMemberId)], 1, 'group roles untouched (no auto-revoke)');
      assert.ok(group.members.includes(manifest.leftMemberId), 'left member still in the group member list');
      assert.equal(ownerState.json.memberAlerts, 0, 'owner alert count cleared too');
      assert.equal(ownerState.json.state.orders.length, baseline.orders, 'no financial row created');
      assert.equal(ownerState.json.state.entries.length, baseline.entries, 'no entry created');

      // Operator cannot mutate through the real API.
      const forbidden = [
        ['/api/allow', { chatId: groupId, userId: manifest.rowRoleMemberId, role: 1 }],
        [`/api/groups/${groupId}/members/${manifest.rowRoleMemberId}/role`, { role: 1 }],
        [`/api/groups/${groupId}/members/${manifest.rowRoleMemberId}/sender-access`, { enabled: true }],
        [`/api/groups/${groupId}/members/refresh`, {}],
        [`/api/groups/${groupId}/member-enrollment`, {}],
        [`/api/groups/${groupId}/members/${manifest.customerLinkMemberId}/customer-link`, { customerId: profile21, expectedVersion: 2 }],
        [`/api/groups/${groupId}/members/${manifest.representativeCandidateId}/representative`, { fullName: 'x', mobile: '09120000004', telegramUserId: String(manifest.representativeCandidateId), groups: [String(groupId)] }],
        ['/api/binding/revoke', { chatId: groupId }],
        ['/api/link', { customer: '12', chatId: String(groupId) }]
      ];
      const denied = [];
      for (const [apiPath, body] of forbidden) {
        const response = await h.apiRequest(host.baseUrl, apiPath, { token: operatorToken, body });
        assert.equal(response.status, 403, `operator POST ${apiPath} must be denied (${response.status})`);
        denied.push({ path: apiPath, status: response.status });
      }
      const afterDenied = await h.apiRequest(host.baseUrl, `/api/groups/${groupId}/members?page=1&pageSize=100`, { token: ownerToken });
      assert.equal(memberById(afterDenied.json, manifest.rowRoleMemberId).role, 2, 'denied operator mutation changed nothing');
      assert.equal(memberById(afterDenied.json, manifest.leftMemberId).role, 1);
      record.c10u3 = {
        badgeBefore: '۱',
        badgeAfter: 0,
        ackCalls: ackCalls.length,
        operatorDenied: denied.length,
        leftRoleAfterAck: left.role,
        leftAcknowledgedBy: left.acknowledgedBy
      };
    });

    await step('e2e-c10u-4-visual-dark-mobile-no-overflow', async () => {
      const page = ownerPanel.page;
      await selectMemberPanel(page);
      await waitRows(page, 9, 'rows before visual pass');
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
            bodyScroll: document.body.scrollWidth
          }));
          assert.ok(metrics.scrollWidth <= metrics.clientWidth + 1,
            `owner groups page overflows at ${width}px ${scheme}: ${JSON.stringify(metrics)}`);
          const shot = path.join(shotsDir, `owner-groups-${width}-${scheme}.png`);
          await page.screenshot({ path: shot, fullPage: false });
          record.screenshots.push(shot);
          checks.push({ width, scheme, overflow: metrics.scrollWidth - metrics.clientWidth });
        }
      }
      // Operator shell + open popover at mobile dark width.
      const op = operatorPanel.page;
      await op.setViewportSize({ width: 390, height: 844 });
      await op.emulateMedia({ colorScheme: 'dark' });
      const bell = op.getByRole('button', { name: BELL_LABEL, exact: true });
      await bell.click();
      await op.getByRole('dialog', { name: POPOVER_LABEL, exact: true }).waitFor();
      await delay(120);
      const opMetrics = await op.evaluate(() => ({
        scrollWidth: document.documentElement.scrollWidth,
        clientWidth: document.documentElement.clientWidth
      }));
      assert.ok(opMetrics.scrollWidth <= opMetrics.clientWidth + 1,
        `operator popover overflows at 390px dark: ${JSON.stringify(opMetrics)}`);
      const opShot = path.join(shotsDir, 'operator-notifications-390-dark.png');
      await op.screenshot({ path: opShot, fullPage: false });
      record.screenshots.push(opShot);
      await op.keyboard.press('Escape');
      record.c10u4 = { fontOk, rtl: true, viewports: viewports.length, checks, operatorMobileOverflow: opMetrics.scrollWidth - opMetrics.clientWidth };
    });

    await step('host-restart-persistence', async () => {
      await ownerPanel.context.close();
      await operatorPanel.context.close();
      await host.stop();
      host = await h.startPolicyHost(env);
      assert.equal(host.ready, true);
      const ownerState = await h.apiRequest(host.baseUrl, '/api/state', { token: ownerToken });
      assert.equal(ownerState.status, 200);
      assert.equal(ownerState.json.memberAlerts, 0, 'acknowledgement persisted across real host restart');
      assert.equal(ownerState.json.state.orders.length, baseline.orders);
      assert.equal(ownerState.json.state.entries.length, baseline.entries);
      const group = ownerState.json.state.groups.find(item => item.chatId === groupId);
      assert.equal(group.roles[String(manifest.observedMemberId)], 1, 'Operator assignment persisted in PostgreSQL');
      assert.equal(group.roles[String(manifest.rowRoleMemberId)], 2, 'Accountant assignment persisted in PostgreSQL');
      assert.equal(group.roles[String(manifest.leftMemberId)], 1, 'left member role still untouched');
      const members = await h.apiRequest(host.baseUrl, `/api/groups/${groupId}/members?page=1&pageSize=100`, { token: ownerToken });
      assert.equal(members.status, 200);
      assert.equal(members.json.total, 9, 'observed members (including refreshed admin) persisted');
      assert.equal(memberById(members.json, manifest.observedMemberId).role, 1);
      assert.equal(memberById(members.json, manifest.rowRoleMemberId).role, 2);
      assert.equal(memberById(members.json, manifest.customerLinkMemberId).customerCode, '21');
      assert.equal(memberById(members.json, manifest.representativeCandidateId).representativeStatus, 'PENDING');
      assert.equal(memberById(members.json, 777010).source, 'admin');
      const left = memberById(members.json, manifest.leftMemberId);
      assert.equal(left.role, 1);
      assert.ok(left.acknowledgedAt, 'acknowledgement persisted');
      const events = await h.apiRequest(host.baseUrl, '/api/member-events?unacknowledged=true', { token: ownerToken });
      assert.equal(events.json.total, 0);
      const profile = await h.apiRequest(host.baseUrl, `/api/customers/${profile21}`, { token: ownerToken });
      assert.equal(profile.json.telegramUserId, String(manifest.customerLinkMemberId));
      const reps = await h.apiRequest(host.baseUrl, `/api/customers/${profile12}/representatives`, { token: ownerToken });
      assert.equal(reps.json.filter(item => item.telegramUserId === String(manifest.representativeCandidateId))[0].status, 'PENDING');

      afterOwner = await h.openPanel(browser, host.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(afterOwner);
      await ownerLogin(afterOwner, ownerToken, host.baseUrl);
      await selectMemberPanel(afterOwner.page);
      await waitRows(afterOwner.page, 9, 'rows after restart');
      assert.equal((await rowFor(afterOwner.page, 'مریم احمدی').locator('td[data-l="نقش فعلی"] .tag').innerText()).trim(), 'اپراتور');
      assert.equal((await rowFor(afterOwner.page, 'رضا کاظمی').locator('td[data-l="نقش فعلی"] .tag').innerText()).trim(), 'حسابدار');
      assert.match((await rowFor(afterOwner.page, 'حسین کریمی').locator('td[data-l="وضعیت"] .tag').innerText()).trim(), /^خارج‌شده$/);
      assert.equal(await afterOwner.page.locator('.member-panel .note.warn').count(), 0, 'acknowledged leave is no longer flagged');
      assert.equal((await afterOwner.page.getByRole('button', { name: BELL_LABEL, exact: true }).locator('.bell-badge').count()), 0,
        'owner bell badge stays clear after restart');
      assert.ok((await rowFor(afterOwner.page, 'نگار رضایی').locator('td[data-l="اتصال مشتری"]').innerText()).includes('21'));
      assert.ok((await rowFor(afterOwner.page, 'سارا محمدی').locator('td[data-l="اتصال مشتری"]').innerText()).includes('نماینده: در انتظار دسترسی'));
      const restartTypeTag = async name => (await rowFor(afterOwner.page, name).locator('td[data-l="نوع عضو"] .tag').first().innerText()).trim();
      assert.equal(await restartTypeTag('مریم احمدی'), 'نامشخص', 'role assignment never classifies the member as staff');
      assert.equal(await restartTypeTag('نگار رضایی'), 'مشتری', 'customer-link classifies the member as customer after restart');
      assert.equal(await restartTypeTag('سارا محمدی'), 'نمایندهٔ مشتری', 'PENDING representative is classified after restart');
      assert.equal(await restartTypeTag('101'), 'کارمند', 'legacy config staff stays classified after restart');
      assert.equal(await afterOwner.page.locator('.member-panel .member-conflict-tag').count(), 0, 'no identity conflict in the C10U flow');

      afterOperator = await h.openPanel(browser, host.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(afterOperator);
      await operatorLogin(afterOperator, operatorToken, host.baseUrl);
      const opBell = afterOperator.page.getByRole('button', { name: BELL_LABEL, exact: true });
      assert.equal(await opBell.locator('.bell-badge').count(), 0, 'operator bell badge stays clear after restart');
      await opBell.click();
      await afterOperator.page.getByRole('dialog', { name: POPOVER_LABEL, exact: true }).getByText(EMPTY_ALERTS, { exact: true }).waitFor();
      await afterOperator.page.keyboard.press('Escape');
      record.restart = {
        members: members.json.total,
        observedRole: 1,
        rowRole: 2,
        leftRole: 1,
        customerCode: '21',
        representative: 'PENDING',
        unacknowledgedEvents: 0
      };
    });

    await step('real-loopback-api-zero-interception', async () => {
      assert.equal(countApi(ownerPanel, 'GET', '/api/state', 200) > 0, true, 'owner page used the real state API');
      assert.equal(countApi(operatorPanel, 'GET', '/api/state', 200) > 0, true, 'operator page used the real state API');
      // Only real approval-challenge 403s verified through their response bodies are excluded.
      for (const path of ['/api/allow', `/api/groups/${groupId}/members/${manifest.rowRoleMemberId}/role`]) {
        const responses = ownerTrack.responses.filter(entry => entry.path === path && entry.status === 403);
        assert.ok(responses.length >= 1, `real approval challenge expected on ${path}`);
        for (const entry of responses) {
          assert.ok(entry.body && (entry.body.approvalRequired === true || entry.body.approvalPending === true),
            `403 on ${path} is a verified real approval challenge`);
        }
      }
      let excluded = 0;
      for (const current of panels) {
        const before = current.failedResponses.length;
        current.failedResponses = current.failedResponses.filter(entry => !(
          entry.method === 'POST' &&
          (entry.path === '/api/allow' || entry.path === `/api/groups/${groupId}/members/${manifest.rowRoleMemberId}/role`) &&
          entry.status === 403));
        excluded += before - current.failedResponses.length;
        h.assertClean(current);
        assert.equal(current.interceptCalls.length, 0, 'zero page.route interception registered');
        assert.ok(current.api.length > 0, 'browser issued real API calls');
        assert.ok(current.api.every(entry => entry.origin === current.baseUrl || entry.origin === env.baseUrl),
          'all /api calls hit the loopback real host');
      }
      const allowAndRoleChallenges = ownerTrack.responses.filter(entry => entry.status === 403 &&
        (entry.path === '/api/allow' || entry.path === `/api/groups/${groupId}/members/${manifest.rowRoleMemberId}/role`)).length;
      assert.equal(excluded, allowAndRoleChallenges, 'only verified real approval-challenge 403s are excluded');
      record.api = {
        calls: panels.reduce((sum, current) => sum + current.api.length, 0),
        challenge403: excluded,
        approvalPrompts: dialogs.filter(entry => !entry.retryPrompt).length,
        panels: panels.length
      };
    });

    record.dialogs = dialogs;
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
