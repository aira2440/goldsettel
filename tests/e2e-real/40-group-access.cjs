'use strict';
// C11U3 — S-14 Groups & customer association UI (L3-real).
// Real Chromium → real application host (loopback Kestrel relay in front of the real
// Program/API host) → disposable PostgreSQL. No /api/** interception.
//
// All S-14 mutations (bind, disconnect, conflict resolution) use the existing real
// Telegram-based independent approval flow through panelRequest/window.prompt; the
// test-only host bridge (tests/GoldSettle.Tests/RealE2EPolicyHost.cs) replaces only the
// outbound Telegram transport with a synthetic in-process handler (private /approve
// messages and my_chat_member group updates). Every browser /api/** request reaches the
// real API host and the disposable PostgreSQL database. Legacy discovery confirmation
// stays an owner action without an approval prompt.
//
// The fixture variant (GOLDSETTLE_REAL_E2E_C11U3_CONFLICT=1) adds synthetic customers 31/32,
// three observed legacy discovery challenges (12/21/32) and a persisted legacy conflict for
// customer 21 (two active bindings -1402/-1403 and two group rows). Existing fixture data
// (customer 12 -> group -1201, customers 12/21) is unchanged.
//
// E2E-C11U3-1: synthetic my_chat_member updates appear as discovered groups; owner binds one
//             through the existing independent Telegram approval prompt; connected state persists
//             across reload and host restart.
// E2E-C11U3-2: bind select disables connected/conflict customers with the exact labels; a second
//             group for the same customer is rejected by the real API (400 active / 409 conflict)
//             and nothing is persisted.
// E2E-C11U3-3: disconnect via the existing independent approval prompt revokes the binding and
//             archives the full group snapshot; the chat returns to discovered and frees the slot.
// E2E-C11U3-4: seeded conflict panel shows bindings/rows/keep choice/exact revoke+archive sets;
//             stale conflict version is rejected; resolution through the approval prompt archives
//             both snapshots; the customer can bind a new group afterwards.
// E2E-C11U3-5: legacy pending discovery confirm works without a prompt; operator has no nav and
//             receives 403 on every S-14 endpoint; validation (disabled select/button) states.
// E2E-C11U3-6: dark/mobile/no overflow/zero console errors; zero /api/** interception; no secrets
//             in DOM; no Telegram outbound to any group chat.
//
// Run:
//   GOLDSETTLE_TEST_PG=<disposable server> NODE_PATH=<playwright folder> \
//   CHROMIUM_PATH=<chrome/chromium> node tests/e2e-real/40-group-access.cjs
process.env.GOLDSETTLE_REAL_E2E_C11U3_CONFLICT = '1';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const h = require('./lib/harness.cjs');

const NAME = '40-group-access';
const Z = '\u200c';
const FA1 = '\u06F1';
const FA2 = '\u06F2';
const MASK = '\u2212\u2022\u2022\u2022\u2022';

const GROUP_TITLE = 'گروه آزمایشی مصنوعی';
const CHAT_12 = '-1201';
const CONFLICT_A = '-1402';
const CONFLICT_A_TITLE = 'گروه تعارض یک';
const CONFLICT_B = '-1403';
const CONFLICT_B_TITLE = 'گروه تعارض دو';
const DISCOVERED_BIND = '-1401';
const DISCOVERED_BIND_TITLE = 'گروه کشف مصنوعی یک';
const DISCOVERED_REBIND = '-1404';
const DISCOVERED_REBIND_TITLE = 'گروه کشف مصنوعی دو';
const DISCOVERY_CHAT_32 = '-1407';
const DISCOVERY_TITLE_32 = 'گروه قدیمی ۳۲';
const CUSTOMER_12_NAME = 'مشتری آزمایشی اپ';
const CUSTOMER_21_NAME = 'بهرام نادری';
const CUSTOMER_31_NAME = 'شرکت آزمایشی سوم';
const CUSTOMER_32_NAME = 'شرکت آزمایشی چهارم';

// Exact S-14 copy (same strings as web/src/main.jsx and the server conflict messages).
const S14_COPY = `هر مشتری فقط یک گروه متصل فعال دارد؛ هر گروه فقط به یک مشتری متصل می${Z}شود.`;
const DISCONNECT_NOTE = `قطع اتصال، پیوند سامانه را لغو و رکورد گروه را با حفظ کامل سابقه بایگانی می${Z}کند؛ ربات از گروه تلگرام حذف نمی${Z}شود.`;
const ACTIVE_EXISTS = 'این مشتری در حال حاضر یک گروه متصل فعال دارد؛ ابتدا اتصال گروه فعلی را قطع کنید.';
const CONFLICT_EXISTS = `برای این مشتری تعارض اتصال گروه حل${Z}نشده وجود دارد؛ ابتدا تعارض را رفع کنید.`;
const CONFLICT_CHANGED = `نسخهٔ تعارض تغییر کرده است؛ فهرست تعارض${Z}ها را دوباره بخوانید.`;
const BOUND_NOTICE = 'گروه به مشتری متصل شد.';
const DISCONNECTED_NOTICE = 'اتصال گروه لغو و رکورد آن بایگانی شد.';
const CONFLICT_RESOLVED_NOTICE = 'تعارض اتصال گروه رفع شد.';

const RAIL_LINK = `اتصال گروه${Z}ها`;
const PAGE_HEADING = `گروه${Z}ها و اتصال مشتری`;
const CONNECTED_TITLE = `گروه${Z}های متصل`;
const DISCOVERED_TITLE = `گروه${Z}های شناسایی${Z}شده (بدون اتصال)`;
const CONFLICT_TITLE = 'تعارض اتصال گروه';
const PENDING_TITLE = `درخواست${Z}های اتصال قدیمی`;
const KEEP_LABEL = `گروهی که متصل می${Z}ماند`;
const KEEP_NONE_OPTION = `هیچ${Z}کدام — همه بایگانی شود`;
const BACK_TO_LIST = `بازگشت به فهرست گروه${Z}ها`;
const CONNECTED_EMPTY = 'هنوز گروهی به مشتری متصل نشده است.';
const DISCOVERED_EMPTY = `گروه شناسایی${Z}نشده${Z}ای در انتظار اتصال نیست.`;
const PENDING_EMPTY = 'درخواست اتصال قدیمی در انتظار نیست.';
const BOT_PRESENT = 'ربات در گروه حاضر است';
const PENDING_OBSERVED_TAG = 'گروه دیده شد؛ تأیید در پنل';
const LEGACY_PANEL_LABEL = 'روش قدیمی اتصال گروه';
const LEGACY_HEADING = `اتصال گروه${Z}ها`;
const LEGACY_STATUS_CONNECTED = 'گروه متصل طبق روش قدیمی';
const LEGACY_STATUS_NONE = 'بدون گروه متصل — فقط فرم ساخت کد اتصال قدیمی';
const ADD_BOT_LINK = 'افزودن ربات به گروه';
const REVOKE_LABEL = `اتصال${Z}های لغوشونده`;
const ARCHIVE_LABEL = `رکوردهای بایگانی${Z}شونده`;
const MEMBER_VIEW_HEADING = `اعضای مشاهده${Z}شده · ${GROUP_TITLE}`;
const CREDENTIAL_FIELDS = ['نام کاربری', 'گذرواژه', 'رمز عبور', 'پسکی', 'passkey', 'WebAuthn'];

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

async function selectGroups(page) {
  await page.locator('.rail-link').filter({ hasText: RAIL_LINK }).click();
  await page.locator('.groups-screen[data-inventory="ready"]').waitFor();
}

async function ownerLogin(panel, token, baseUrl) {
  const page = panel.page;
  await page.goto(baseUrl + '/');
  await h.waitForLogin(page);
  await h.login(page, token);
  await page.locator('.rail-link').filter({ hasText: RAIL_LINK }).waitFor();
  await waitFor(() => countApi(panel, 'GET', '/api/state', 200) > 0, 'owner /api/state load');
}

async function operatorLogin(panel, token, baseUrl) {
  const page = panel.page;
  await page.goto(baseUrl + '/');
  await h.waitForLogin(page);
  await h.login(page, token);
  await page.getByRole('heading', { name: 'مرکز عملیات GoldSettle', level: 1 }).waitFor();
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

const connectedRow = (page, chatId) => page.locator(`.groups-connected tbody tr[data-chat-id="${chatId}"]`);
const discoveredRow = (page, chatId) => page.locator(`.groups-discovered tbody tr[data-chat-id="${chatId}"]`);
const pendingRow = (page, code) => page.locator(`.groups-pending tbody tr[data-customer-code="${code}"]`);
const conflictCard = (page, code) => page.locator(`.groups-conflicts .conflict-card[data-customer-code="${code}"]`);
const legacyCard = (page, code) => page.locator('.legacy-groups article')
  .filter({ has: page.locator('h3', { hasText: new RegExp(`^مشتری ${code}$`) }) });

async function optionsOf(select) {
  return select.locator('option').evaluateAll(nodes => nodes.map(node => ({
    value: node.value, text: node.textContent.trim(), disabled: node.disabled
  })));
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

(async () => {
  let env;
  let host;
  let browser;
  let ownerPanel;
  let operatorPanel;
  let afterOwner;
  let ownerTrack;
  const panels = [];
  const record = { scenario: 'E2E-C11U3-1..6', task: 'C11U3', steps: [], screenshots: [] };
  const dialogs = [];
  const shotsDir = path.join(os.tmpdir(), 'gs-c11u3-shots');
  try {
    env = await h.createEnvironment();
    browser = await h.launch();
    const manifest = env.manifest;
    assert.equal(manifest.c11u3, true, 'C11U3 fixture variant enabled');
    const ownerToken = manifest.ownerToken;
    const operatorToken = manifest.operatorToken;
    const ownerId = manifest.ownerId;
    const profile12 = manifest.customerProfileId;
    const profile21 = manifest.customerLinkProfileId;
    const profile31 = manifest.c11u3Profiles.customer31;
    const profile32 = manifest.c11u3Profiles.customer32;
    const discovery32 = manifest.c11u3Profiles.discovery32;
    record.fixture = {
      panelPort: manifest.panelPort,
      c11u3: manifest.c11u3,
      c11u3Profiles: manifest.c11u3Profiles,
      c11u3ConflictChats: manifest.c11u3ConflictChats,
      stageSourceSha256: manifest.stageSourceSha256
    };

    await step('static-zero-api-interception', async () => {
      const hits = h.scanForApiRouteInterception();
      assert.deepEqual(hits, [], `tests/e2e-real must not register page.route for /api/: ${hits.join('; ')}`);
      record.staticInterceptionHits = hits.length;
    });

    const baseline = {};
    let conflictVersion = null;
    await step('start-real-host-against-disposable-postgresql', async () => {
      host = await h.startPolicyHost(env);
      assert.equal(host.ready, true);
      assert.equal(host.port, env.port, 'host relay listens on the fixture loopback port');
      assert.ok(fs.existsSync(path.join(manifest.dataPath, 'store.postgres')), 'PostgreSQL activation marker missing');

      const ownerState = await h.apiRequest(host.baseUrl, '/api/state', { token: ownerToken });
      assert.equal(ownerState.status, 200, `owner token must reach the real API (${ownerState.status})`);
      assert.equal(ownerState.json.role, 'owner');
      baseline.orders = ownerState.json.state.orders.length;
      baseline.entries = ownerState.json.state.entries.length;
      baseline.bindings = ownerState.json.state.bindings.length;
      assert.equal(baseline.bindings, 3, 'seeded bindings: -1201 plus the persisted conflict bindings -1402/-1403');

      const customers = await h.apiRequest(host.baseUrl, '/api/customers?page=1&pageSize=100', { token: ownerToken });
      assert.equal(customers.status, 200);
      assert.deepEqual(customers.json.items.map(item => item.kimiaCode), ['12', '21', '31', '32']);
      assert.ok(customers.json.items.every(item => item.status === 'ACTIVE'), 'all synthetic customers are ACTIVE');
      assert.equal(customers.json.items.find(item => item.kimiaCode === '12').id, profile12);
      assert.equal(customers.json.items.find(item => item.kimiaCode === '21').id, profile21);
      assert.equal(customers.json.items.find(item => item.kimiaCode === '31').id, profile31);
      assert.equal(customers.json.items.find(item => item.kimiaCode === '32').id, profile32);

      const inv0 = await inventory(host.baseUrl, ownerToken);
      assert.equal(inv0.botUsername, 'synthetic_bot', 'bot username comes from the real getMe of the synthetic transport');
      assert.equal(inv0.addToGroupUrl, 'https://t.me/synthetic_bot?startgroup=true');
      assert.deepEqual(inv0.connected.map(row => `${row.customerCode}:${row.chatId}:${row.bindingVersion}`),
        ['12:-1201:1', '21:-1403:2'], 'connected keeps at most one row per customer (latest active binding: -1403 for the conflicting customer 21)');
      const connected0_12 = inv0.connected.find(row => row.customerCode === '12');
      assert.equal(connected0_12.customerName, CUSTOMER_12_NAME);
      assert.equal(connected0_12.title, GROUP_TITLE);
      assert.equal(connected0_12.observedMembers, 8, 'five synthetic member observations plus three legacy-config staff observations');
      assert.equal(connected0_12.boundBy, String(ownerId));
      assert.equal(inv0.connected.find(row => row.customerCode === '21').title, CONFLICT_B_TITLE);
      assert.deepEqual(inv0.discovered.map(row => row.chatId), [], 'no discovered chat at baseline (conflict chats stay bound until resolution)');

      const conflicts0 = inv0.conflicts;
      assert.deepEqual(conflicts0.map(entry => [entry.customerCode, entry.type]),
        [['21', 'multi_active_bindings'], ['21', 'multiple_group_rows']]);
      conflictVersion = conflicts0[0].conflictVersion;
      assert.match(conflictVersion, /^[0-9A-F]{64}$/, 'conflict version is a SHA-256 hex digest');
      for (const entry of conflicts0) {
        assert.equal(entry.conflictVersion, conflictVersion, 'both conflict types share the same version');
        assert.equal(entry.customerName, CUSTOMER_21_NAME);
        assert.equal(entry.blocksNewBinding, true);
        assert.deepEqual(entry.activeBindings.map(b => [b.chatId, b.version, b.title]),
          [[CONFLICT_B, 2, CONFLICT_B_TITLE], [CONFLICT_A, 1, CONFLICT_A_TITLE]]);
        assert.deepEqual(entry.groupRows.map(r => [r.chatId, r.title, r.memberCount, r.bound]),
          [[CONFLICT_B, CONFLICT_B_TITLE, 2, true], [CONFLICT_A, CONFLICT_A_TITLE, 2, true]]);
      }

      const pending0 = inv0.pendingChallenges;
      assert.equal(pending0.length, 3, 'three observed legacy discovery challenges seeded');
      const pendingByCode = Object.fromEntries(pending0.map(item => [item.customerCode, item]));
      assert.equal(pendingByCode['12'].state, 'observed');
      assert.equal(pendingByCode['12'].title, 'گروه قدیمی ۱۲');
      assert.equal(pendingByCode['12'].maskedChatId, MASK + '1406');
      assert.equal(pendingByCode['12'].canConfirm, false, 'customer 12 has an active group');
      assert.equal(pendingByCode['21'].state, 'observed');
      assert.equal(pendingByCode['21'].title, 'گروه قدیمی ۲۱');
      assert.equal(pendingByCode['21'].maskedChatId, MASK + '1405');
      assert.equal(pendingByCode['21'].canConfirm, false, 'customer 21 has an unresolved conflict');
      assert.equal(pendingByCode['32'].state, 'observed');
      assert.equal(pendingByCode['32'].title, DISCOVERY_TITLE_32);
      assert.equal(pendingByCode['32'].maskedChatId, MASK + '1407');
      assert.equal(pendingByCode['32'].canConfirm, true);
      assert.equal(pendingByCode['32'].discoveryId, discovery32);

      const opInv = await h.apiRequest(host.baseUrl, '/api/groups/inventory', { token: operatorToken });
      assert.equal(opInv.status, 403, 'operator cannot read the group inventory');
      const opConf = await h.apiRequest(host.baseUrl, '/api/groups/conflicts', { token: operatorToken });
      assert.equal(opConf.status, 403, 'operator cannot read group conflicts');

      const summary0 = await pilotSummary(host.baseUrl);
      assert.deepEqual(summary0.archivedGroups, [], 'no archived group snapshot at baseline');
      assert.deepEqual(summary0.bindings.filter(b => !b.revoked).map(b => `${b.chatId}:${b.customer}:${b.version}`).sort(),
        ['-1201:12:1', '-1402:21:1', '-1403:21:2']);
      assert.deepEqual(summary0.groups.map(g => `${g.customer}:${g.chatId}`).sort(), ['12:-1201', '21:-1402', '21:-1403']);
      const observed0 = Object.fromEntries(summary0.observedChats.map(item => [item.chatId, item]));
      for (const chatId of [CHAT_12, CONFLICT_A, CONFLICT_B]) {
        assert.ok(observed0[chatId], `observed chat ${chatId} present (startup legacy bootstrap for active bindings)`);
        assert.equal(observed0[chatId].currentlyMember, true);
      }
      assert.ok(summary0.telegramSentChats.every(id => id === String(ownerId)),
        'no group Telegram outbound at baseline');

      record.baseline = {
        orders: baseline.orders,
        entries: baseline.entries,
        bindings: baseline.bindings,
        connected: inv0.connected.length,
        conflicts: conflicts0.length,
        discovered: inv0.discovered.length,
        pendingChallenges: pending0.length,
        observedChats: summary0.observedChats.length,
        telegramSentChats: summary0.telegramSentChats.length
      };
    });

    await step('owner-login-groups-screen', async () => {
      ownerPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(ownerPanel);
      const page = ownerPanel.page;
      ownerTrack = trackCalls(page, [
        '/api/groups/inventory',
        '/api/customers',
        `/api/groups/${DISCOVERED_BIND}/binding`,
        `/api/groups/${DISCOVERED_REBIND}/binding`,
        `/api/groups/${CONFLICT_A}/binding`,
        '/api/binding/revoke',
        '/api/groups/conflicts/21/resolve',
        `/api/customers/${profile32}/groups/discovery/${discovery32}/confirm`
      ]);
      page.on('dialog', async dialog => {
        const type = dialog.type();
        const message = dialog.message();
        if (type !== 'prompt') {
          dialogs.push({ type, message, command: null, controlOk: true, retryPrompt: false });
          await dialog.accept().catch(() => {});
          return;
        }
        const command = dialog.defaultValue();
        const alreadyApproved = dialogs.some(entry => entry.command === command && entry.controlOk);
        if (alreadyApproved) {
          dialogs.push({ type, message, command, controlOk: true, retryPrompt: true });
          await dialog.accept().catch(() => {});
          return;
        }
        let controlOk = true;
        let controlStatus = 0;
        try {
          const response = await fetch(env.baseUrl + '/__test/telegram/approve', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ command, userId: ownerId })
          });
          controlStatus = response.status;
          controlOk = response.ok;
        } catch {
          controlOk = false;
        }
        dialogs.push({ type, message, command, controlOk, controlStatus, retryPrompt: false });
        if (!controlOk) { await dialog.dismiss().catch(() => {}); return; }
        await dialog.accept().catch(() => {});
      });
      await ownerLogin(ownerPanel, ownerToken, env.baseUrl);
      await selectGroups(page);

      const screen = page.locator('.groups-screen');
      assert.equal((await screen.locator('.page-head h1').innerText()).trim(), PAGE_HEADING);
      assert.equal((await screen.locator('.page-head .pill').innerText()).trim(), 'ربات: @synthetic_bot');
      const addLink = screen.locator('a', { hasText: ADD_BOT_LINK });
      assert.equal(await addLink.count(), 1);
      assert.equal(await addLink.getAttribute('href'), 'https://t.me/synthetic_bot?startgroup=true');
      assert.equal(await addLink.getAttribute('target'), '_blank');
      assert.ok((await screen.locator('.note').allTextContents()).some(text => text.includes(S14_COPY)),
        'the single-active rule copy is shown');

      assert.equal((await screen.locator('.groups-connected h2').innerText()).trim(), CONNECTED_TITLE);
      const row12 = connectedRow(page, CHAT_12);
      await row12.waitFor();
      const row12Text = await row12.innerText();
      for (const text of [CUSTOMER_12_NAME, GROUP_TITLE, CHAT_12, FA1]) {
        assert.ok(row12Text.includes(text), `connected row 12 shows «${text}»: ${row12Text}`);
      }
      assert.ok((await screen.locator('.groups-connected').innerText()).includes(DISCONNECT_NOTE),
        'disconnect archive note is shown in the connected panel');
      assert.ok((await screen.locator('.groups-discovered').innerText()).includes(DISCOVERED_EMPTY),
        'the discovered panel is empty before any passive update');
      assert.equal((await screen.locator('.groups-discovered h2').innerText()).trim(), DISCOVERED_TITLE);
      assert.equal((await screen.locator('.groups-pending h2').innerText()).trim(), PENDING_TITLE);
      assert.equal((await screen.locator('.groups-pending tbody tr').count()), 3, 'three legacy pending rows');
      assert.equal((await legacyCard(page, '12').locator('.legacy-status').innerText()).trim(), LEGACY_STATUS_CONNECTED);
      assert.equal((await legacyCard(page, '21').locator('.legacy-status').innerText()).trim(), LEGACY_STATUS_CONNECTED,
        'legacy card 21 reflects its seeded conflicting group rows (never presented as the authoritative connected list)');
      assert.equal((await legacyCard(page, '31').locator('.legacy-status').innerText()).trim(), LEGACY_STATUS_NONE);
      assert.equal((await legacyCard(page, '32').locator('.legacy-status').innerText()).trim(), LEGACY_STATUS_NONE);
      assert.equal((await screen.locator('.legacy-groups h2').innerText()).trim(), LEGACY_HEADING);
      assert.equal(await screen.locator('.legacy-groups').getAttribute('aria-label'), LEGACY_PANEL_LABEL);
      record.ownerPanel = { heading: PAGE_HEADING, connectedRows: 1, pendingRows: 3, legacyCards: 4 };
    });

    await step('e2e-c11u3-1-passive-discovery-and-bind', async () => {
      const page = ownerPanel.page;
      await groupMember(host.baseUrl, DISCOVERED_BIND, DISCOVERED_BIND_TITLE, 'member');
      await groupMember(host.baseUrl, DISCOVERED_REBIND, DISCOVERED_REBIND_TITLE, 'member');
      const inv = await waitInventory(host.baseUrl, ownerToken,
        value => value.discovered.some(row => row.chatId === DISCOVERED_BIND) && value.discovered.some(row => row.chatId === DISCOVERED_REBIND),
        'passive my_chat_member updates appear in the discovered inventory');
      for (const row of inv.discovered) {
        assert.equal(row.source, 'my_chat_member', 'discovered chat source is the real my_chat_member update');
        assert.equal(row.currentlyMember, true);
        assert.equal(row.type, 'supergroup');
      }
      const byChat = Object.fromEntries(inv.discovered.map(row => [row.chatId, row]));
      assert.equal(byChat[DISCOVERED_BIND].title, DISCOVERED_BIND_TITLE);
      assert.equal(byChat[DISCOVERED_REBIND].title, DISCOVERED_REBIND_TITLE);

      // Reload proves the passive observations persisted in PostgreSQL before any UI action.
      await page.reload();
      await h.waitForLogin(page);
      await h.login(page, ownerToken);
      await page.locator('.rail-link').filter({ hasText: RAIL_LINK }).waitFor();
      await selectGroups(page);

      const rowBind = discoveredRow(page, DISCOVERED_BIND);
      await rowBind.waitFor();
      assert.ok((await rowBind.innerText()).includes(BOT_PRESENT), 'discovered row shows the bot is present');
      assert.ok((await rowBind.innerText()).includes(DISCOVERED_BIND_TITLE));
      const bindSelect = rowBind.locator('select[name="bindCustomer"]');
      await bindSelect.locator(`option[value="${profile32}"]`).waitFor({ state: 'attached' });
      const opts = await optionsOf(bindSelect);
      assert.deepEqual(opts.map(option => option.value), ['', profile12, profile21, profile31, profile32],
        'select lists only active customers (12/21/31/32) in API order');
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
      const bindButton = rowBind.getByRole('button', { name: 'اتصال به مشتری', exact: true });
      assert.equal(await bindButton.isDisabled(), true, 'bind button is disabled before a customer is selected');

      await bindSelect.selectOption(profile31);
      assert.equal(await bindButton.isDisabled(), false, 'bind button enables after selecting a free active customer');
      const dialogsBeforeBind = dialogs.length;
      await bindButton.click();
      await waitInventory(host.baseUrl, ownerToken,
        value => value.connected.some(row => row.chatId === DISCOVERED_BIND && row.customerCode === '31') &&
          !value.discovered.some(row => row.chatId === DISCOVERED_BIND),
        'binding -1401 to customer 31 persisted in PostgreSQL');
      await page.getByText(BOUND_NOTICE, { exact: true }).waitFor();
      const bindDialog = dialogs.slice(dialogsBeforeBind).find(entry => !entry.retryPrompt);
      assert.ok(bindDialog, 'binding used the existing Telegram-based independent approval prompt');
      assert.equal(bindDialog.type, 'prompt');
      assert.ok(bindDialog.message.includes('اتصال گروه به مشتری'), `prompt names the action: ${bindDialog.message}`);
      assert.equal(bindDialog.controlOk, true);
      await discoveredRow(page, DISCOVERED_BIND).waitFor({ state: 'detached' });
      await connectedRow(page, DISCOVERED_BIND).waitFor();
      const boundRowText = await connectedRow(page, DISCOVERED_BIND).innerText();
      for (const text of [CUSTOMER_31_NAME, DISCOVERED_BIND_TITLE, DISCOVERED_BIND]) {
        assert.ok(boundRowText.includes(text), `connected row shows «${text}»`);
      }
      const boundRequests = pathRequests(ownerTrack, `/api/groups/${DISCOVERED_BIND}/binding`);
      assert.equal(boundRequests.length, 2, 'panelRequest sent the challenge request and the approved retry');
      assert.equal(boundRequests[0].approval, null);
      assert.ok(boundRequests[1].approval, 'retry carried X-GoldSettle-Approval');
      assert.deepEqual(JSON.parse(boundRequests[1].postData), { customerId: profile31 });
      assert.ok(pathResponses(ownerTrack, `/api/groups/${DISCOVERED_BIND}/binding`).some(entry => entry.status === 200));

      const afterBind = await inventory(host.baseUrl, ownerToken);
      const connected31 = afterBind.connected.find(row => row.customerCode === '31');
      assert.deepEqual({
        chatId: connected31.chatId, customerName: connected31.customerName, title: connected31.title,
        bindingVersion: connected31.bindingVersion, observedMembers: connected31.observedMembers, lastObservedAt: connected31.lastObservedAt
      }, {
        chatId: DISCOVERED_BIND, customerName: CUSTOMER_31_NAME, title: DISCOVERED_BIND_TITLE,
        bindingVersion: 1, observedMembers: 0, lastObservedAt: null
      });
      assert.deepEqual(afterBind.discovered.map(row => row.chatId), [DISCOVERED_REBIND]);
      assert.equal((await legacyCard(page, '31').locator('.legacy-status').innerText()).trim(), LEGACY_STATUS_CONNECTED,
        'legacy compatibility card reflects the connected group after refresh');

      // Connected state persists across a full browser reload + fresh login.
      await page.reload();
      await h.waitForLogin(page);
      await h.login(page, ownerToken);
      await page.locator('.rail-link').filter({ hasText: RAIL_LINK }).waitFor();
      await selectGroups(page);
      await connectedRow(page, DISCOVERED_BIND).waitFor();
      assert.ok((await connectedRow(page, DISCOVERED_BIND).innerText()).includes(CUSTOMER_31_NAME));
      assert.equal(await discoveredRow(page, DISCOVERED_BIND).count(), 0);
      record.c11u3_1 = {
        discovered: [DISCOVERED_BIND, DISCOVERED_REBIND],
        boundChat: DISCOVERED_BIND, boundCustomer: '31', boundVersion: 1,
        approvalPrompt: bindDialog.message
      };
    });

    await step('e2e-c11u3-2-single-active-rejection', async () => {
      const page = ownerPanel.page;
      const rowRebind = discoveredRow(page, DISCOVERED_REBIND);
      await rowRebind.waitFor();
      const rebindSelect = rowRebind.locator('select[name="bindCustomer"]');
      await rebindSelect.locator(`option[value="${profile32}"]`).waitFor({ state: 'attached' });
      const opts = await optionsOf(rebindSelect);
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
        text: `31 · ${CUSTOMER_31_NAME} — قبلاً متصل: ${DISCOVERED_BIND_TITLE} (ابتدا قطع اتصال)`
      }, 'newly connected customer 31 is disabled with the exact label');
      assert.deepEqual(optionOf(profile32), { value: profile32, disabled: false, text: `32 · ${CUSTOMER_32_NAME}` });
      const discoveredText = await page.locator('.groups-discovered').innerText();
      assert.ok(discoveredText.includes(ACTIVE_EXISTS), 'the active-group rule help is shown under the discovered table');

      const rebindButton = rowRebind.getByRole('button', { name: 'اتصال به مشتری', exact: true });
      assert.equal(await rebindButton.isDisabled(), true, 'bind button disabled without a selection');
      await rebindSelect.selectOption(profile32);
      assert.equal(await rebindButton.isDisabled(), false);
      await rebindSelect.selectOption('');
      assert.equal(await rebindButton.isDisabled(), true, 'bind button disables again when the selection is cleared');

      // Real API rejects a second active group for the same customer and a conflicting customer.
      const summaryBefore = await pilotSummary(host.baseUrl);
      const second31 = await approveAndPost(host.baseUrl, `/api/groups/${DISCOVERED_REBIND}/binding`,
        { customerId: profile31 }, ownerToken, ownerId);
      assert.equal(second31.first.status, 403, 'second binding is challenged before any mutation');
      assert.equal(second31.first.json.approvalRequired, true);
      assert.equal(second31.first.json.approval.action, 'اتصال گروه به مشتری');
      assert.equal(second31.retry.status, 400, `second active group for customer 31 rejected (${second31.retry.status})`);
      assert.equal(second31.retry.json.error, ACTIVE_EXISTS);

      const second21 = await approveAndPost(host.baseUrl, `/api/groups/${DISCOVERED_REBIND}/binding`,
        { customerId: profile21 }, ownerToken, ownerId);
      assert.equal(second21.first.status, 403, 'conflicting customer binding is challenged first');
      assert.equal(second21.first.json.approval.action, 'اتصال گروه به مشتری');
      assert.equal(second21.retry.status, 409, `conflicting customer binding rejected (${second21.retry.status})`);
      assert.equal(second21.retry.json.error, CONFLICT_EXISTS);
      assert.equal(second21.retry.json.conflict.customerCode, '21');
      assert.equal(second21.retry.json.conflict.type, 'multi_active_bindings');
      assert.equal(second21.retry.json.conflict.conflictVersion, conflictVersion);

      const invAfterReject = await inventory(host.baseUrl, ownerToken);
      assert.ok(invAfterReject.discovered.some(row => row.chatId === DISCOVERED_REBIND && row.currentlyMember === true),
        'the rejected chat stays discovered');
      assert.deepEqual(invAfterReject.connected.map(row => `${row.customerCode}:${row.chatId}`).sort(),
        ['12:-1201', '21:-1403', '31:-1401']);
      assert.equal(invAfterReject.conflicts.length, 2, 'the seeded conflict is unchanged');

      const summaryAfterReject = await pilotSummary(host.baseUrl);
      assert.deepEqual(summaryAfterReject.bindings, summaryBefore.bindings, 'rejected attempts added no binding');
      assert.deepEqual(summaryAfterReject.groups, summaryBefore.groups, 'rejected attempts added no group row');
      assert.ok(!summaryAfterReject.bindings.some(b => b.chatId === DISCOVERED_REBIND));
      assert.ok(!summaryAfterReject.groups.some(g => g.chatId === DISCOVERED_REBIND));
      record.c11u3_2 = {
        disabledLabels: [optionOf(profile12).text, optionOf(profile21).text, optionOf(profile31).text],
        secondGroup31: { status: second31.retry.status, error: second31.retry.json.error },
        conflict21: { status: second21.retry.status, error: second21.retry.json.error, code: second21.retry.json.conflict.customerCode }
      };
    });

    await step('e2e-c11u3-3-disconnect-archives-and-frees-slot', async () => {
      const page = ownerPanel.page;
      const row12 = connectedRow(page, CHAT_12);
      await row12.waitFor();
      await row12.getByRole('button', { name: 'اعضای گروه و دسترسی', exact: true }).click();
      await page.getByRole('heading', { name: MEMBER_VIEW_HEADING, exact: true }).waitFor();
      await page.getByRole('button', { name: BACK_TO_LIST, exact: true }).click();
      await page.locator('.groups-connected tbody tr[data-chat-id="-1201"]').waitFor();
      await page.getByRole('button', { name: BACK_TO_LIST, exact: true }).waitFor({ state: 'detached' });

      const dialogsBeforeDisconnect = dialogs.length;
      await row12.getByRole('button', { name: 'قطع اتصال', exact: true }).click();
      await waitInventory(host.baseUrl, ownerToken,
        value => !value.connected.some(row => row.chatId === CHAT_12) &&
          value.discovered.some(row => row.chatId === CHAT_12 && row.currentlyMember === true),
        'disconnect revokes the binding and returns the group to discovered');
      await page.getByText(DISCONNECTED_NOTICE, { exact: true }).waitFor();
      const disconnectDialog = dialogs.slice(dialogsBeforeDisconnect).find(entry => !entry.retryPrompt);
      assert.ok(disconnectDialog, 'disconnect used the existing Telegram-based independent approval prompt');
      assert.equal(disconnectDialog.type, 'prompt');
      assert.ok(disconnectDialog.message.includes('لغو اتصال گروه'), `prompt names the action: ${disconnectDialog.message}`);
      assert.equal(disconnectDialog.controlOk, true);
      const revokeRequests = pathRequests(ownerTrack, '/api/binding/revoke');
      assert.equal(revokeRequests.length, 2, 'disconnect sent the challenge request and the approved retry');
      assert.deepEqual(JSON.parse(revokeRequests[1].postData), { chatId: Number(CHAT_12) });
      await connectedRow(page, CHAT_12).waitFor({ state: 'detached' });

      const row12Discovered = discoveredRow(page, CHAT_12);
      await row12Discovered.waitFor();
      const discoveredText = await row12Discovered.innerText();
      for (const text of [GROUP_TITLE, CHAT_12, BOT_PRESENT]) {
        assert.ok(discoveredText.includes(text), `disconnected chat is discovered with «${text}»`);
      }
      await waitFor(async () => (await legacyCard(page, '12').locator('.legacy-status').innerText()).includes(LEGACY_STATUS_NONE),
        'legacy compatibility card for customer 12 shows no connected group after refresh');

      const summary1 = await pilotSummary(host.baseUrl);
      const archived1201 = summary1.archivedGroups.find(entry => entry.chatId === CHAT_12);
      assert.ok(archived1201, 'disconnected group snapshot is archived');
      assert.equal(archived1201.customer, '12');
      assert.equal(archived1201.title, GROUP_TITLE);
      assert.equal(archived1201.reason, 'revoke');
      assert.equal(archived1201.archivedBy, String(ownerId));
      assert.deepEqual(archived1201.members, ['101', '102', '777002'], 'archived snapshot preserves the full member list');
      assert.deepEqual(archived1201.roles, { '102': 1, '777002': 1 }, 'archived snapshot preserves the role map');
      assert.equal(summary1.bindings.find(entry => entry.chatId === CHAT_12).revoked, true);
      assert.ok(!summary1.groups.some(group => group.chatId === CHAT_12));
      assert.ok(summary1.telegramSentChats.every(id => id === String(ownerId)),
        'disconnect sent no Telegram message to any group');

      // The freed customer slot can now receive another discovered group.
      const rowRebind = discoveredRow(page, DISCOVERED_REBIND);
      const rebindSelect = rowRebind.locator('select[name="bindCustomer"]');
      const opts = await optionsOf(rebindSelect);
      const option12 = opts.find(option => option.value === profile12);
      assert.equal(option12.disabled, false, 'customer 12 is selectable again after disconnect');
      assert.equal(option12.text, `12 · ${CUSTOMER_12_NAME}`);
      await rebindSelect.selectOption(profile12);
      const dialogsBeforeRebind = dialogs.length;
      await rowRebind.getByRole('button', { name: 'اتصال به مشتری', exact: true }).click();
      await waitInventory(host.baseUrl, ownerToken,
        value => value.connected.some(row => row.chatId === DISCOVERED_REBIND && row.customerCode === '12'),
        'discovered chat -1404 bound to customer 12 after the slot was freed');
      await page.getByText(BOUND_NOTICE, { exact: true }).waitFor();
      const rebindDialog = dialogs.slice(dialogsBeforeRebind).find(entry => !entry.retryPrompt);
      assert.ok(rebindDialog && rebindDialog.controlOk && rebindDialog.message.includes('اتصال گروه به مشتری'));
      await discoveredRow(page, DISCOVERED_REBIND).waitFor({ state: 'detached' });
      await connectedRow(page, DISCOVERED_REBIND).waitFor();

      const summary2 = await pilotSummary(host.baseUrl);
      const rebindGroup = summary2.groups.find(group => group.chatId === DISCOVERED_REBIND);
      assert.deepEqual(rebindGroup, { chatId: DISCOVERED_REBIND, customer: '12', title: DISCOVERED_REBIND_TITLE });
      const rebindBinding = summary2.bindings.find(entry => entry.chatId === DISCOVERED_REBIND);
      assert.deepEqual({ customer: rebindBinding.customer, version: rebindBinding.version, revoked: rebindBinding.revoked },
        { customer: '12', version: 1, revoked: false });
      record.c11u3_3 = {
        archived: { chatId: CHAT_12, reason: archived1201.reason, members: archived1201.members, roles: archived1201.roles },
        rebound: { chatId: DISCOVERED_REBIND, customer: '12', version: 1 }
      };
    });

    await step('e2e-c11u3-4-conflict-panel-and-resolution', async () => {
      const page = ownerPanel.page;
      // Legacy pending rows reflect the single-active rule: 12 and 21 are disabled with the exact reason.
      const rowPending12 = pendingRow(page, '12');
      await rowPending12.waitFor();
      assert.ok((await rowPending12.innerText()).includes(PENDING_OBSERVED_TAG));
      assert.equal(await rowPending12.getByRole('button', { name: 'تأیید اتصال', exact: true }).isDisabled(), true);
      assert.ok((await rowPending12.innerText()).includes(ACTIVE_EXISTS), 'pending 12 explains the active group');
      const rowPending21 = pendingRow(page, '21');
      await rowPending21.waitFor();
      assert.equal(await rowPending21.getByRole('button', { name: 'تأیید اتصال', exact: true }).isDisabled(), true);
      assert.ok((await rowPending21.innerText()).includes(CONFLICT_EXISTS), 'pending 21 explains the unresolved conflict');
      const rowPending32 = pendingRow(page, '32');
      await rowPending32.waitFor();
      assert.equal(await rowPending32.getByRole('button', { name: 'تأیید اتصال', exact: true }).isDisabled(), false,
        'pending 32 is confirmable (free active customer, no conflict)');
      assert.equal(await rowPending32.getAttribute('data-discovery-id'), discovery32);

      const card21 = conflictCard(page, '21');
      await card21.waitFor();
      assert.equal((await card21.locator('h4').innerText()).trim(), `21 · ${CUSTOMER_21_NAME} — چند اتصال فعال، چند رکورد گروه`);
      const cardText = await card21.innerText();
      for (const text of [
        `${CONFLICT_B_TITLE} · ${CONFLICT_B} · نسخهٔ ${FA2}`,
        `${CONFLICT_A_TITLE} · ${CONFLICT_A} · نسخهٔ ${FA1}`,
        `${CONFLICT_B_TITLE} · ${CONFLICT_B} · ${FA2} عضو · متصل`,
        `${CONFLICT_A_TITLE} · ${CONFLICT_A} · ${FA2} عضو · متصل`
      ]) {
        assert.ok(cardText.includes(text), `conflict card lists «${text}»`);
      }
      assert.ok(!cardText.includes(conflictVersion), 'the conflict version digest is not rendered in the DOM');
      const keepSelect = card21.locator('select[name="conflictKeep"]');
      await keepSelect.locator(`option[value="${CONFLICT_B}"]`).waitFor({ state: 'attached' });
      const keepOptions = await optionsOf(keepSelect);
      assert.deepEqual(keepOptions.map(option => ({ value: option.value, text: option.text })), [
        { value: '', text: KEEP_NONE_OPTION },
        { value: CONFLICT_B, text: `${CONFLICT_B_TITLE} · ${CONFLICT_B}` },
        { value: CONFLICT_A, text: `${CONFLICT_A_TITLE} · ${CONFLICT_A}` }
      ], 'keep select offers none plus the two distinct active bindings');

      const setsDefault = await card21.locator('.conflict-sets').innerText();
      assert.ok(setsDefault.includes(`${REVOKE_LABEL}: ${CONFLICT_B}، ${CONFLICT_A}`), `default revoke set: ${setsDefault}`);
      assert.ok(setsDefault.includes(`${ARCHIVE_LABEL}: ${CONFLICT_B}، ${CONFLICT_A}`), `default archive set: ${setsDefault}`);
      await keepSelect.selectOption(CONFLICT_B);
      const setsKeepB = await card21.locator('.conflict-sets').innerText();
      assert.ok(setsKeepB.includes(`${REVOKE_LABEL}: ${CONFLICT_A}`), `keeping -1403 revokes only -1402: ${setsKeepB}`);
      assert.ok(setsKeepB.includes(`${ARCHIVE_LABEL}: ${CONFLICT_A}`), `keeping -1403 archives only -1402: ${setsKeepB}`);
      assert.ok(!setsKeepB.includes(CONFLICT_B), 'the kept group is not in the revoke/archive sets');
      await keepSelect.selectOption('');
      assert.equal((await card21.locator('.conflict-sets').innerText()).trim(), setsDefault.trim());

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
      assert.equal(stale.retry.json.conflict.customerCode, '21');
      assert.equal(stale.retry.json.conflict.conflictVersion, conflictVersion);
      const invBeforeResolve = await inventory(host.baseUrl, ownerToken);
      assert.equal(invBeforeResolve.conflicts.length, 2, 'stale attempt changed no conflict state');
      assert.deepEqual(invBeforeResolve.connected.map(row => `${row.customerCode}:${row.chatId}`).sort(),
        ['12:-1404', '21:-1403', '31:-1401'], 'stale attempt changed no binding');

      // Explicit resolution (keep none) through the existing independent approval prompt.
      const dialogsBeforeResolve = dialogs.length;
      await card21.getByRole('button', { name: 'رفع تعارض با تأیید مستقل', exact: true }).click();
      await waitInventory(host.baseUrl, ownerToken, value => value.conflicts.length === 0, 'conflict resolution persisted');
      await page.getByText(CONFLICT_RESOLVED_NOTICE, { exact: true }).waitFor();
      const resolveDialog = dialogs.slice(dialogsBeforeResolve).find(entry => !entry.retryPrompt);
      assert.ok(resolveDialog, 'conflict resolution used the existing Telegram-based independent approval prompt');
      assert.equal(resolveDialog.type, 'prompt');
      assert.ok(resolveDialog.message.includes('رفع تعارض اتصال گروه'), `prompt names the action: ${resolveDialog.message}`);
      assert.equal(resolveDialog.controlOk, true);
      const resolveRequests = pathRequests(ownerTrack, '/api/groups/conflicts/21/resolve');
      assert.equal(resolveRequests.length, 2, 'resolve sent the challenge request and the approved retry');
      assert.deepEqual(JSON.parse(resolveRequests[1].postData), {
        conflictVersion, keepChatId: null,
        revokeChatIds: [CONFLICT_B, CONFLICT_A], archiveChatIds: [CONFLICT_B, CONFLICT_A], acknowledge: true
      });
      await page.locator('.groups-conflicts').waitFor({ state: 'detached' });

      const invResolved = await inventory(host.baseUrl, ownerToken);
      assert.deepEqual(invResolved.connected.map(row => `${row.customerCode}:${row.chatId}`).sort(), ['12:-1404', '31:-1401']);
      assert.deepEqual(invResolved.discovered.map(row => row.chatId).sort(), ['-1201', '-1402', '-1403'],
        'both archived conflict chats return to discovered');
      assert.ok(invResolved.discovered.every(row => row.currentlyMember === true));

      const summary3 = await pilotSummary(host.baseUrl);
      const archivedConflict = summary3.archivedGroups.filter(entry => entry.customer === '21' && entry.reason === 'conflict_resolution');
      assert.equal(archivedConflict.length, 2, 'both conflicting group rows were archived with the conflict_resolution reason');
      const archivedB = archivedConflict.find(entry => entry.chatId === CONFLICT_B);
      assert.equal(archivedB.title, CONFLICT_B_TITLE);
      assert.equal(archivedB.archivedBy, String(ownerId));
      assert.deepEqual(archivedB.members, ['101', '202']);
      assert.deepEqual(archivedB.roles, { '102': 1 }, 'archived conflict snapshot preserves the role map');
      const archivedA = archivedConflict.find(entry => entry.chatId === CONFLICT_A);
      assert.equal(archivedA.title, CONFLICT_A_TITLE);
      assert.deepEqual(archivedA.members, ['101', '201']);
      assert.deepEqual(archivedA.roles, {});
      assert.ok(summary3.bindings.filter(entry => entry.chatId === CONFLICT_A || entry.chatId === CONFLICT_B).every(entry => entry.revoked),
        'both conflicting bindings are revoked');
      assert.ok(!summary3.groups.some(group => group.customer === '21'), 'no active group row remains for customer 21');

      // The customer slot is free again: bind one of the returned chats as a new binding.
      const rowA = discoveredRow(page, CONFLICT_A);
      await rowA.waitFor();
      const rowASelect = rowA.locator('select[name="bindCustomer"]');
      await rowASelect.locator(`option[value="${profile21}"]`).waitFor({ state: 'attached' });
      const optsA = await optionsOf(rowASelect);
      const option21 = optsA.find(option => option.value === profile21);
      assert.equal(option21.disabled, false, 'customer 21 is selectable after conflict resolution');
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
        { chatId: CONFLICT_A, bindingVersion: 2, title: CONFLICT_A_TITLE }, 'new binding after conflict is version 2 of chat -1402');
      record.c11u3_4 = {
        conflictVersion: 'sha256-hex',
        keepOptions: keepOptions.map(option => option.text),
        defaultSets: setsDefault,
        keepBsets: setsKeepB,
        stale: { status: stale.retry.status, error: stale.retry.json.error },
        archived: archivedConflict.map(entry => ({ chatId: entry.chatId, memberCount: entry.members.length, roleKeys: Object.keys(entry.roles) })),
        rebound: { chatId: CONFLICT_A, customer: '21', version: 2 }
      };
    });

    await step('e2e-c11u3-5-pending-confirm-operator-forbidden', async () => {
      const page = ownerPanel.page;
      // Legacy pending discovery confirm is still an owner action (no approval prompt).
      const rowPending32 = pendingRow(page, '32');
      await rowPending32.waitFor();
      const dialogsBeforeConfirm = dialogs.length;
      await rowPending32.getByRole('button', { name: 'تأیید اتصال', exact: true }).click();
      await waitInventory(host.baseUrl, ownerToken,
        value => value.connected.some(row => row.chatId === DISCOVERY_CHAT_32 && row.customerCode === '32') &&
          !value.pendingChallenges.some(item => item.customerCode === '32'),
        'legacy pending discovery confirmed into a connected group');
      await page.getByText(BOUND_NOTICE, { exact: true }).waitFor();
      assert.equal(dialogs.length, dialogsBeforeConfirm, 'pending discovery confirmation needs no approval prompt');
      const confirmRequests = pathRequests(ownerTrack, `/api/customers/${profile32}/groups/discovery/${discovery32}/confirm`);
      assert.equal(confirmRequests.length, 1);
      assert.equal(confirmRequests[0].approval, null);
      const connected32 = (await inventory(host.baseUrl, ownerToken)).connected.find(row => row.customerCode === '32');
      assert.deepEqual({ chatId: connected32.chatId, title: connected32.title, bindingVersion: connected32.bindingVersion },
        { chatId: DISCOVERY_CHAT_32, title: DISCOVERY_TITLE_32, bindingVersion: 1 });
      await pendingRow(page, '32').waitFor({ state: 'detached' });
      assert.equal(await page.locator('.groups-pending tbody tr').count(), 2, 'only the disabled 12/21 legacy rows remain');
      for (const code of ['12', '21']) {
        const row = pendingRow(page, code);
        assert.equal(await row.getByRole('button', { name: 'تأیید اتصال', exact: true }).isDisabled(), true);
        assert.ok((await row.innerText()).includes(ACTIVE_EXISTS), `pending ${code} explains the active group`);
      }
      assert.ok((await legacyCard(page, '32').locator('.legacy-status').innerText()).includes(LEGACY_STATUS_CONNECTED));

      // Operator: no S-14 nav link, no S-14 controls, 403 on every S-14 endpoint, nothing changes.
      operatorPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(operatorPanel);
      await operatorLogin(operatorPanel, operatorToken, env.baseUrl);
      const op = operatorPanel.page;
      assert.equal(await op.locator('.rail-link').filter({ hasText: RAIL_LINK }).count(), 0, 'operator has no Groups nav link');
      for (const label of ['اتصال به مشتری', 'قطع اتصال', 'اعضای گروه و دسترسی', 'رفع تعارض با تأیید مستقل', 'تأیید اتصال']) {
        assert.equal(await op.getByRole('button', { name: label, exact: true }).count(), 0, `operator has no «${label}» control`);
      }
      for (const apiPath of ['/api/groups/inventory', '/api/groups/conflicts']) {
        const response = await h.apiRequest(host.baseUrl, apiPath, { token: operatorToken });
        assert.equal(response.status, 403, `operator GET ${apiPath} is denied (${response.status})`);
      }
      const summaryBeforeOp = await pilotSummary(host.baseUrl);
      const forbiddenPosts = [
        [`/api/groups/${DISCOVERED_BIND}/binding`, { customerId: profile31 }],
        ['/api/binding/revoke', { chatId: Number(CONFLICT_A) }],
        ['/api/groups/conflicts/21/resolve', { conflictVersion, keepChatId: null, revokeChatIds: [CONFLICT_A], archiveChatIds: [CONFLICT_A], acknowledge: true }],
        [`/api/customers/${profile12}/groups/discovery/${manifest.c11u3Profiles.discovery12}/confirm`, {}]
      ];
      for (const [apiPath, body] of forbiddenPosts) {
        const response = await h.apiRequest(host.baseUrl, apiPath, { token: operatorToken, body });
        assert.equal(response.status, 403, `operator POST ${apiPath} is denied (${response.status})`);
      }
      const summaryAfterOp = await pilotSummary(host.baseUrl);
      assert.deepEqual(summaryAfterOp.bindings, summaryBeforeOp.bindings, 'denied operator calls changed no binding');
      assert.deepEqual(summaryAfterOp.groups, summaryBeforeOp.groups, 'denied operator calls changed no group');
      record.c11u3_5 = {
        pendingConfirmed: { chatId: DISCOVERY_CHAT_32, customer: '32', approvalPrompt: false },
        operatorForbiddenGets: 2,
        operatorForbiddenPosts: forbiddenPosts.length,
        validation: { disabledSelectOptions: 3, bindButtonDisabledWithoutSelection: true }
      };
    });

    await step('e2e-c11u3-6-visual-dark-mobile-no-overflow', async () => {
      const page = ownerPanel.page;
      await selectGroups(page);
      await connectedRow(page, CONFLICT_A).waitFor();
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
            `owner groups screen overflows at ${width}px ${scheme}: ${JSON.stringify(metrics)}`);
          const shot = path.join(shotsDir, `owner-group-access-${width}-${scheme}.png`);
          await page.screenshot({ path: shot, fullPage: false });
          record.screenshots.push(shot);
          checks.push({ width, scheme, overflow: metrics.scrollWidth - metrics.clientWidth });
        }
      }
      await page.setViewportSize({ width: 1440, height: 900 });
      await page.emulateMedia({ colorScheme: 'light' });
      const bodyText = await page.locator('.groups-screen').innerText();
      assert.ok(bodyText.includes(PAGE_HEADING));
      assert.ok(bodyText.includes(S14_COPY));
      assert.ok(!bodyText.includes(conflictVersion), 'conflict version digest is not in the DOM');
      assertNoCredentialText(bodyText, 'owner groups screen');
      record.c11u3_6 = { fontOk, rtl: true, checks, connectedRows: await page.locator('.groups-connected tbody tr').count() };
    });

    await step('host-restart-persistence', async () => {
      await ownerPanel.context.close();
      if (operatorPanel) await operatorPanel.context.close();
      await host.stop();
      host = await h.startPolicyHost(env);
      assert.equal(host.ready, true);
      const finalInv = await inventory(host.baseUrl, ownerToken);
      assert.deepEqual(finalInv.conflicts, [], 'no conflict remains after restart');
      const connected = Object.fromEntries(finalInv.connected.map(row => [row.customerCode, row]));
      assert.deepEqual(Object.keys(connected).sort(), ['12', '21', '31', '32']);
      assert.deepEqual({
        c12: [connected['12'].chatId, connected['12'].bindingVersion],
        c21: [connected['21'].chatId, connected['21'].bindingVersion],
        c31: [connected['31'].chatId, connected['31'].bindingVersion],
        c32: [connected['32'].chatId, connected['32'].bindingVersion]
      }, {
        c12: [DISCOVERED_REBIND, 1],
        c21: [CONFLICT_A, 2],
        c31: [DISCOVERED_BIND, 1],
        c32: [DISCOVERY_CHAT_32, 1]
      }, 'all four connected groups persisted across the real host restart');
      assert.deepEqual(finalInv.discovered.map(row => row.chatId).sort(), ['-1201', '-1403']);
      assert.ok(finalInv.discovered.every(row => row.currentlyMember === true));
      const pendingFinal = Object.fromEntries(finalInv.pendingChallenges.map(item => [item.customerCode, item]));
      assert.deepEqual(Object.keys(pendingFinal).sort(), ['12', '21']);
      assert.equal(pendingFinal['12'].canConfirm, false);
      assert.equal(pendingFinal['21'].canConfirm, false);

      const summaryFinal = await pilotSummary(host.baseUrl);
      assert.equal(summaryFinal.archivedGroups.length, 3, 'three full group snapshots retained');
      assert.deepEqual(summaryFinal.archivedGroups.map(entry => `${entry.chatId}:${entry.customer}:${entry.reason}`).sort(),
        ['-1201:12:revoke', '-1402:21:conflict_resolution', '-1403:21:conflict_resolution']);
      assert.ok(summaryFinal.telegramSentChats.every(id => id === String(ownerId)),
        `no Telegram outbound to any group chat: ${summaryFinal.telegramSentChats.join(',')}`);

      const ownerState = await h.apiRequest(host.baseUrl, '/api/state', { token: ownerToken });
      assert.equal(ownerState.status, 200);
      assert.equal(ownerState.json.state.orders.length, baseline.orders, 'no financial order created across the session');
      assert.equal(ownerState.json.state.entries.length, baseline.entries, 'no entry created across the session');

      afterOwner = await h.openPanel(browser, host.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(afterOwner);
      await ownerLogin(afterOwner, ownerToken, host.baseUrl);
      await selectGroups(afterOwner.page);
      for (const chatId of [DISCOVERED_BIND, DISCOVERED_REBIND, CONFLICT_A, DISCOVERY_CHAT_32]) {
        await connectedRow(afterOwner.page, chatId).waitFor();
      }
      assert.equal(await afterOwner.page.locator('.groups-conflicts').count(), 0, 'no conflict panel after restart');
      assert.equal(await afterOwner.page.locator('.groups-discovered tbody tr').count(), 2);
      record.restart = {
        connected: Object.fromEntries(Object.entries(connected).map(([code, row]) => [code, `${row.chatId}:v${row.bindingVersion}`])),
        discovered: finalInv.discovered.map(row => row.chatId).sort(),
        pending: Object.keys(pendingFinal).sort(),
        archived: summaryFinal.archivedGroups.length,
        telegramSentChats: summaryFinal.telegramSentChats.length
      };
    });

    await step('real-loopback-api-zero-interception', async () => {
      const challengePaths = [
        `/api/groups/${DISCOVERED_BIND}/binding`,
        `/api/groups/${DISCOVERED_REBIND}/binding`,
        `/api/groups/${CONFLICT_A}/binding`,
        '/api/binding/revoke',
        '/api/groups/conflicts/21/resolve'
      ];
      await waitFor(() => ownerTrack.responses.filter(entry => entry.status === 403).every(entry => entry.body !== null),
        'tracked approval challenge response bodies');
      const challenges = ownerTrack.responses.filter(entry => entry.status === 403);
      assert.equal(challenges.length, challengePaths.length, 'one real approval challenge per UI mutation');
      for (const entry of challenges) {
        assert.ok(challengePaths.includes(entry.path), `unexpected 403 on ${entry.path}`);
        assert.ok(entry.body && (entry.body.approvalRequired === true || entry.body.approvalPending === true),
          `403 on ${entry.path} is a verified real approval challenge`);
      }
      for (const apiPath of challengePaths) {
        const responses = pathResponses(ownerTrack, apiPath);
        assert.ok(responses.some(entry => entry.status === 403), `challenge 403 expected on ${apiPath}`);
        assert.ok(responses.some(entry => entry.status === 200), `approved request on ${apiPath} returned 200`);
      }
      const allowedChallenges = new Set(challengePaths.map(apiPath => 'POST ' + apiPath));
      let excluded = 0;
      for (const current of panels) {
        const before = current.failedResponses.length;
        current.failedResponses = current.failedResponses.filter(entry => !(
          entry.status === 403 && allowedChallenges.has(entry.method + ' ' + entry.path)));
        excluded += before - current.failedResponses.length;
        h.assertClean(current);
        assert.equal(current.interceptCalls.length, 0, 'zero page.route interception registered');
        assert.ok(current.api.length > 0, 'browser issued real API calls');
        assert.ok(current.api.every(entry => entry.origin === current.baseUrl || entry.origin === env.baseUrl),
          'all /api calls hit the loopback real host');
      }
      assert.equal(excluded, challenges.length, 'only verified real approval-challenge 403s are excluded');
      const promptDialogs = dialogs.filter(entry => !entry.retryPrompt && entry.type === 'prompt');
      assert.equal(promptDialogs.length, 5, 'five UI mutations used the existing approval prompt');
      assert.ok(promptDialogs.every(entry => entry.controlOk), 'every approval prompt was confirmed through the synthetic private chat');
      record.api = {
        calls: panels.reduce((sum, current) => sum + current.api.length, 0),
        challenge403: excluded,
        approvalPrompts: promptDialogs.length,
        panels: panels.length
      };
    });

    record.dialogs = dialogs.map(entry => ({ type: entry.type, message: entry.message, controlOk: entry.controlOk, retryPrompt: !!entry.retryPrompt }));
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
