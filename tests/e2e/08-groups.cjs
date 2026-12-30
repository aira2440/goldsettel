'use strict';
// 08-groups.cjs — BS-26..BS-27: group link code creation and binding revoke, plus the
// sender allow-list and customer-sender access forms.
const assert = require('node:assert/strict');
const h = require('./lib/harness.cjs');
const fixtures = require('./lib/fixtures.cjs');
const controls = require('./lib/controls.cjs');
const manifest = require('./manifest.cjs');

const NAME = '08-groups';

function groupsState(overrides = {}) {
  return fixtures.baseState({
    owner: 101,
    groups: [{ customer: '12', title: 'گروه نمونه', chatId: -1201, chatIdText: '-1201', memberIds: ['301', '302'] }],
    bindings: [{ chatId: -1201, chatIdText: '-1201', revokedAt: null }],
    ...overrides
  });
}

// C11U3 — S-14 synthetic customer list (active + one inactive) and inventory fixture.
const GROUP_CUSTOMERS = {
  items: [
    { id: 'cust-12', kimiaCode: '12', type: 'Individual', firstName: 'مشتری', lastName: '۱۲', displayName: 'مشتری ۱۲', organizationName: null, mobile: '+989120000012', status: 'ACTIVE', version: 1, groupCount: 1, representativeCount: 0 },
    { id: 'cust-21', kimiaCode: '21', type: 'Organization', firstName: null, lastName: null, displayName: 'شرکت آفتاب‌رایان', organizationName: 'شرکت آفتاب‌رایان', mobile: '+989120000021', status: 'ACTIVE', version: 3, groupCount: 0, representativeCount: 0 },
    { id: 'cust-31', kimiaCode: '31', type: 'Organization', firstName: null, lastName: null, displayName: 'شرکت زرین‌مهر', organizationName: 'شرکت زرین‌مهر', mobile: '+989120000031', status: 'ACTIVE', version: 1, groupCount: 0, representativeCount: 0 },
    { id: 'cust-44', kimiaCode: '44', type: 'Organization', firstName: null, lastName: null, displayName: 'شرکت پارس‌تجارت', organizationName: 'شرکت پارس‌تجارت', mobile: '+989120000044', status: 'ACTIVE', version: 1, groupCount: 0, representativeCount: 0 },
    { id: 'cust-99', kimiaCode: '99', type: 'Organization', firstName: null, lastName: null, displayName: 'شرکت غیرفعال', organizationName: 'شرکت غیرفعال', mobile: '+989120000099', status: 'INACTIVE', version: 1, groupCount: 0, representativeCount: 0 }
  ],
  total: 5, page: 1, pageSize: 100
};
function emptyInventory() {
  return { botUsername: null, addToGroupUrl: null, connected: [], discovered: [], conflicts: [], pendingChallenges: [] };
}
function s14Inventory() {
  return {
    botUsername: null,
    addToGroupUrl: null,
    connected: [
      { chatId: '-1201', customerCode: '12', customerName: 'مشتری ۱۲', title: 'گروه نمونه', bindingVersion: 1, boundAt: '2026-01-10T10:00:00Z', boundBy: '101', observedMembers: 2, lastObservedAt: '2026-01-15T09:00:00Z' }
    ],
    discovered: [
      { chatId: '-2101', title: 'گروه شناسایی‌شدهٔ نمونه', type: 'supergroup', source: 'my_chat_member', currentlyMember: true, firstSeen: '2026-01-14T10:00:00Z', lastSeen: '2026-01-15T09:00:00Z' }
    ],
    conflicts: [
      { customerCode: '44', customerName: 'شرکت پارس‌تجارت', type: 'multi_active_bindings', conflictVersion: 'A'.repeat(64),
        activeBindings: [
          { chatId: '-4401', version: 1, validFrom: '2026-01-10T10:00:00Z', actor: '101', title: 'گروه تعارض یک' },
          { chatId: '-4402', version: 2, validFrom: '2026-01-11T10:00:00Z', actor: '101', title: 'گروه تعارض دو' }
        ],
        groupRows: [
          { chatId: '-4401', title: 'گروه تعارض یک', memberCount: 1, bound: true },
          { chatId: '-4402', title: 'گروه تعارض دو', memberCount: 2, bound: true }
        ], blocksNewBinding: true }
    ],
    pendingChallenges: [
      { discoveryId: 'dd000000-0000-0000-0000-000000000021', customerCode: '21', state: 'observed', title: 'گروه قدیمی نمونه', maskedChatId: '−••••2102', expires: '2030-01-01T00:00:00Z', canConfirm: true }
    ]
  };
}
const S14_COPY = "هر مشتری فقط یک گروه متصل فعال دارد؛ هر گروه فقط به یک مشتری متصل می‌شود.";
const S14_DISCONNECT_NOTE = "قطع اتصال، پیوند سامانه را لغو و رکورد گروه را با حفظ کامل سابقه بایگانی می‌کند؛ ربات از گروه تلگرام حذف نمی‌شود.";

const MEMBER_NOTE = 'ربات فقط اعضایی را می‌بیند که پیام فرستاده‌اند یا رویداد عضویتشان دریافت شده است؛ فهرست کامل نیست. اعضای ساکت از طریق /member ثبت‌نام می‌کنند.';
function memberFixtures() {
  return [
    { userId: 777001, firstName: 'مریم', lastName: 'احمدی', username: 'maryam_a', isBot: false, status: 'present', source: 'chat_member', firstSeen: '2026-01-14T10:00:00Z', lastSeen: '2026-01-15T09:00:00Z', joinedAt: '2026-01-14T10:00:00Z', leftAt: null, messageCount: 0, flaggedAt: null, acknowledgedAt: null, acknowledgedBy: null, role: null, staffRole: null, customerCode: null, representativeStatus: null, senderAccess: false },
    { userId: 777002, firstName: 'حسین', lastName: 'کریمی', username: 'hkarimi', isBot: false, status: 'left', source: 'chat_member', firstSeen: '2026-01-10T10:00:00Z', lastSeen: '2026-01-15T08:00:00Z', joinedAt: '2026-01-10T10:00:00Z', leftAt: '2026-01-15T08:00:00Z', messageCount: 0, flaggedAt: '2026-01-15T08:00:00Z', acknowledgedAt: null, acknowledgedBy: null, role: 1, staffRole: null, customerCode: '12', representativeStatus: null, senderAccess: true },
    { userId: 777004, firstName: 'سارا', lastName: 'محمدی', username: 'sara_m', isBot: false, status: 'present', source: 'message', firstSeen: '2026-01-12T10:00:00Z', lastSeen: '2026-01-15T07:00:00Z', joinedAt: null, leftAt: null, messageCount: 3, flaggedAt: null, acknowledgedAt: null, acknowledgedBy: null, role: null, staffRole: null, customerCode: null, representativeStatus: null, senderAccess: false },
    { userId: 777005, firstName: 'ربات', lastName: 'آزمایشی', username: 'test_bot', isBot: true, status: 'present', source: 'chat_member', firstSeen: '2026-01-12T10:00:00Z', lastSeen: '2026-01-15T07:00:00Z', joinedAt: null, leftAt: null, messageCount: 0, flaggedAt: null, acknowledgedAt: null, acknowledgedBy: null, role: null, staffRole: null, customerCode: null, representativeStatus: null, senderAccess: false }
  ];
}
function leaveEvent() {
  return { id: 'evt-777002', chatId: -1201, userId: 777002, displayName: 'حسین کریمی', chatTitle: 'گروه نمونه', kind: 'left', at: '2026-01-15T08:00:00Z', acknowledgedAt: null, acknowledgedBy: null };
}
function createMemberPanelApi() {
  const members = memberFixtures();
  const events = [leaveEvent()];
  const api = fixtures.createApi({
    state: groupsState(),
    config: {
      role: 'owner',
      memberAlerts: events.filter(event => !event.acknowledgedAt).length,
      memberEvents: events,
      customers: GROUP_CUSTOMERS,
      groupInventory: s14Inventory()
    },
    handlers: {
      'GET /api/groups/-1201/members': ctx => {
        const search = (ctx.query.search || '').trim();
        const status = (ctx.query.status || '').trim();
        const handle = search.replace(/^@/, '');
        const filtered = members.filter(member => {
          const matchesSearch = !search || String(member.userId) === search ||
            `${member.firstName} ${member.lastName}`.includes(search) || (member.username || '').includes(handle);
          const matchesStatus = !status || (status === 'flagged'
            ? member.status === 'left' && member.flaggedAt && !member.acknowledgedAt
            : member.status === status);
          return matchesSearch && matchesStatus;
        });
        return ctx.json({ chatId: -1201, refreshedAt: api.config.refreshedAt ?? null, items: filtered, total: filtered.length, note: MEMBER_NOTE });
      },
      'POST /api/groups/-1201/members/refresh': ctx => {
        if (!members.some(member => member.userId === 777010)) {
          members.push({ userId: 777010, firstName: 'مدیر', lastName: 'تلگرام', username: 'tg_admin', isBot: false, status: 'present', source: 'admin', firstSeen: '2026-01-15T12:00:00Z', lastSeen: '2026-01-15T12:00:00Z', joinedAt: '2026-01-15T12:00:00Z', leftAt: null, messageCount: 0, flaggedAt: null, acknowledgedAt: null, acknowledgedBy: null, role: null, staffRole: null, customerCode: null, representativeStatus: null, senderAccess: false });
        }
        api.config.refreshedAt = '2026-01-15T12:00:00Z';
        return ctx.json({ chatId: -1201, refreshedAt: api.config.refreshedAt, items: members, total: members.length, note: MEMBER_NOTE });
      },
      'POST /api/groups/-1201/member-enrollment': ctx => ctx.json({
        code: 'ABCD1234ABCD1234ABCD1234ABCD1234',
        expires: new Date(Date.now() + 300000).toISOString(),
        command: '/member ABCD1234ABCD1234ABCD1234ABCD1234'
      }),
      'POST /api/member-events/evt-777002/ack': ctx => {
        const event = events.find(item => item.id === 'evt-777002');
        if (!event.acknowledgedAt) {
          event.acknowledgedAt = '2026-01-15T12:05:00Z';
          event.acknowledgedBy = '101';
          api.config.memberAlerts = events.filter(item => !item.acknowledgedAt).length;
        }
        return ctx.json(event);
      },
      'POST /api/groups/-1201/members/777001/role': ctx => {
        if (!ctx.call.approval) {
          return ctx.json({ approvalRequired: true, approval: {
            id: 'ab000000-0000-0000-0000-000000000001', action: 'تعیین نقش عضو',
            command: '/approve SYNTHETIC_ONLY', expires: new Date(Date.now() + 180000).toISOString()
          } }, 403);
        }
        const member = members.find(item => item.userId === 777001);
        member.role = ctx.body.role;
        return ctx.json({ ok: true });
      },
      'POST /api/groups/-1201/members/777004/customer-link': ctx => {
        const member = members.find(item => item.userId === 777004);
        member.customerCode = '21';
        return ctx.json({ id: 'cust-21', kimiaCode: '21', version: 4 });
      },
      'POST /api/groups/-1201/members/777004/representative': ctx => ctx.json({
        id: 'rep-new', status: 'PENDING', fullName: ctx.body.fullName, telegramUserId: ctx.body.telegramUserId, groups: ctx.body.groups
      })
    }
  });
  api.members = members;
  api.events = events;
  return api;
}
function createOperatorNotificationApi() {
  const events = [leaveEvent()];
  const api = fixtures.createApi({
    state: fixtures.baseState({ owner: 101, messages: [fixtures.message()] }),
    config: { role: 'operator', memberAlerts: events.filter(event => !event.acknowledgedAt).length, memberEvents: events },
    handlers: {
      'POST /api/member-events/evt-777002/ack': ctx => {
        const event = events.find(item => item.id === 'evt-777002');
        if (!event.acknowledgedAt) {
          event.acknowledgedAt = '2026-01-15T12:05:00Z';
          event.acknowledgedBy = '102';
          api.config.memberAlerts = events.filter(item => !item.acknowledgedAt).length;
        }
        return ctx.json(event);
      }
    }
  });
  return api;
}

function createGroupsApi(options = {}) {
  const api = fixtures.createApi({
    state: groupsState(options.state),
    config: { role: 'owner', customers: GROUP_CUSTOMERS, groupInventory: s14Inventory(), ...(options.config || {}) },
    handlers: {
      'POST /api/link': ctx => ctx.json({ code: 'ABC123' }),
      'POST /api/allow': ctx => ctx.empty(204),
      'POST /api/customer-sender': ctx => ctx.empty(204),
      'POST /api/binding/revoke': ctx => {
        const binding = api.state.bindings.find(item => String(item.chatIdText ?? item.chatId) === String(ctx.body.chatId));
        if (binding) binding.revokedAt = '2026-01-15T15:00:00Z';
        return ctx.json({ revoked: true });
      },
      ...(options.handlers || {})
    }
  });
  return api;
}

async function openGroups(page) {
  await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
  await page.locator('.rail-nav .rail-link').filter({ hasText: 'اتصال گروه‌ها' }).click();
  await page.getByRole('heading', { name: 'اتصال گروه‌ها', exact: true }).waitFor();
  await page.locator('.groups-screen[data-inventory="ready"]').waitFor();
}

function customerCard(page, code) {
  return page.locator('article').filter({ has: page.getByRole('heading', { name: `مشتری ${code}`, exact: true }) });
}

(async () => {
  const result = h.createResult(NAME);
  const staticServer = await h.startStatic();
  const browser = await h.launch();
  try {
    await result.test('groups-link-and-revoke', async () => {
      const api = createGroupsApi();
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await openGroups(page);
      await page.getByText('اپراتور ثبت شده', { exact: true }).waitFor();
      await page.getByText('گروه نمونه', { exact: false }).first().waitFor();
      await page.getByText('اعضای ثبت‌شده: 301، 302', { exact: true }).waitFor();

      result.screen('shell:owner', 'panel:owner:groups');
      await controls.crawlScreen(page, ['shell:owner', 'panel:owner:groups'], manifest, { record: result.record });

      // Create a link code for customer 21.
      const second = customerCard(page, '21');
      await second.getByLabel('شناسه عددی گروه', { exact: true }).fill('-2101');
      await second.getByRole('button', { name: 'ساخت کد اتصال', exact: true }).click();
      await page.getByText('/bind ABC123', { exact: true }).waitFor();
      const link = api.lastCall('POST', '/api/link');
      assert.deepEqual(link.body, { customer: '21', chatId: '-2101' });

      // Revoke the existing group binding of customer 12.
      const first = customerCard(page, '12');
      await first.getByRole('button', { name: 'لغو اتصال', exact: true }).click();
      await page.getByText('اتصال لغو شد.', { exact: true }).waitFor();
      assert.deepEqual(api.lastCall('POST', '/api/binding/revoke').body, { chatId: '-1201' });
      await first.getByText('گروه نمونه', { exact: false }).waitFor({ state: 'hidden' });

      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-26');
    });

    await result.test('groups-s14-inventory-bind-conflict', async () => {
      const inventory = s14Inventory();
      const approval = action => ({ approvalRequired: true, approval: {
        id: 'ab000000-0000-0000-0000-0000000000c3', action, command: '/approve SYNTHETIC_GROUP',
        expires: new Date(Date.now() + 180000).toISOString()
      } });
      const api = fixtures.createApi({
        state: groupsState(),
        config: { role: 'owner', customers: GROUP_CUSTOMERS },
        handlers: {
          'GET /api/groups/inventory': ctx => ctx.json(inventory),
          'POST /api/groups/-2101/binding': ctx => {
            if (!ctx.call.approval) return ctx.json(approval('اتصال گروه به مشتری'), 403);
            assert.deepEqual(ctx.body, { customerId: 'cust-31' });
            inventory.discovered = inventory.discovered.filter(row => row.chatId !== '-2101');
            inventory.connected.push({ chatId: '-2101', customerCode: '31', customerName: 'شرکت زرین‌مهر', title: 'گروه شناسایی‌شدهٔ نمونه', bindingVersion: 1, boundAt: '2026-01-15T12:00:00Z', boundBy: '101', observedMembers: 0, lastObservedAt: null });
            return ctx.json({ chatId: '-2101', customerCode: '31', state: 'bound' });
          },
          'POST /api/binding/revoke': ctx => {
            if (!ctx.call.approval) return ctx.json(approval('لغو اتصال گروه'), 403);
            assert.deepEqual(ctx.body, { chatId: -1201 });
            inventory.connected = inventory.connected.filter(row => row.chatId !== '-1201');
            inventory.discovered.push({ chatId: '-1201', title: 'گروه نمونه', type: 'supergroup', source: 'legacy', currentlyMember: true, firstSeen: '2026-01-10T10:00:00Z', lastSeen: '2026-01-15T12:00:00Z' });
            return ctx.json({ revoked: true });
          },
          'POST /api/groups/conflicts/44/resolve': ctx => {
            if (!ctx.call.approval) return ctx.json(approval('رفع تعارض اتصال گروه'), 403);
            assert.deepEqual(ctx.body, { conflictVersion: 'A'.repeat(64), keepChatId: '-4401', revokeChatIds: ['-4402'], archiveChatIds: ['-4402'], acknowledge: true });
            inventory.conflicts = [];
            return ctx.json({ customerCode: '44', resolved: true });
          },
          'POST /api/customers/cust-21/groups/discovery/dd000000-0000-0000-0000-000000000021/confirm': ctx => {
            inventory.pendingChallenges = [];
            inventory.connected.push({ chatId: '-2102', customerCode: '21', customerName: 'شرکت آفتاب‌رایان', title: 'گروه قدیمی نمونه', bindingVersion: 1, boundAt: '2026-01-15T12:05:00Z', boundBy: '101', observedMembers: 0, lastObservedAt: null });
            return ctx.json({ chatId: '-2102', state: 'confirmed' });
          }
        }
      });
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await openGroups(page);
      const screen = page.locator('.groups-screen');
      assert.equal((await screen.locator('.page-head h1').innerText()).trim(), 'گروه‌ها و اتصال مشتری');
      assert.ok((await screen.locator('.note').allTextContents()).some(text => text.includes(S14_COPY)), 'single-active rule copy is shown');
      const connectedPanel = screen.locator('.groups-connected');
      assert.ok((await connectedPanel.innerText()).includes(S14_DISCONNECT_NOTE), 'disconnect archive note is shown');
      const connectedRow12 = connectedPanel.locator('tbody tr').filter({ hasText: 'مشتری ۱۲' });
      assert.equal(await connectedRow12.count(), 1);
      assert.ok((await connectedRow12.innerText()).includes('-1201'));
      assert.ok((await screen.locator('.legacy-groups .legacy-status').first().innerText()).includes('گروه متصل طبق روش قدیمی'));
      assert.ok((await screen.locator('.legacy-groups .legacy-status').last().innerText()).includes('بدون گروه متصل — فقط فرم ساخت کد اتصال قدیمی'));

      // Bind select lists active customers only; connected/conflict customers are disabled with the exact labels.
      const discoveredSelect = screen.locator('.groups-discovered select[name=bindCustomer]');
      const options = await discoveredSelect.locator('option').evaluateAll(nodes => nodes.map(node => ({ value: node.value, text: node.textContent.trim(), disabled: node.disabled })));
      assert.ok(!options.some(option => option.text.includes('99')), 'inactive customer is not offered');
      const option12 = options.find(option => option.value === 'cust-12');
      assert.equal(option12.disabled, true);
      assert.equal(option12.text, '12 · مشتری ۱۲ — قبلاً متصل: گروه نمونه (ابتدا قطع اتصال)');
      const option44 = options.find(option => option.value === 'cust-44');
      assert.equal(option44.disabled, true);
      assert.equal(option44.text, '44 · شرکت پارس‌تجارت — تعارض اتصال (ابتدا رفع تعارض)');
      const option31 = options.find(option => option.value === 'cust-31');
      assert.equal(option31.disabled, false);
      assert.equal(option31.text, '31 · شرکت زرین‌مهر');
      assert.equal(await screen.locator('.groups-discovered button', { hasText: 'اتصال به مشتری' }).isDisabled(), true, 'bind button is disabled before a customer is selected');

      // Copy chat id (best effort clipboard; either notice is accepted).
      await connectedRow12.getByRole('button', { name: 'کپی', exact: true }).click();
      await page.waitForFunction(() => /کپی شد\.|کپی خودکار ممکن نیست/.test(document.querySelector('.groups-screen')?.innerText || ''));

      // Bind the discovered chat to free customer 31 through the existing approval prompt.
      await discoveredSelect.selectOption('cust-31');
      const bindPrompt = await h.withDialog(page, 'accept', () => screen.getByRole('button', { name: 'اتصال به مشتری', exact: true }).click());
      assert.equal(bindPrompt.type, 'prompt');
      assert.ok(bindPrompt.message.includes('اتصال گروه به مشتری'));
      await page.getByText('گروه به مشتری متصل شد.', { exact: true }).waitFor();
      await page.locator('.groups-connected tbody tr').filter({ hasText: 'شرکت زرین‌مهر' }).waitFor();
      const bindCalls = api.callsFor('POST', '/api/groups/-2101/binding');
      assert.equal(bindCalls.length, 2);
      assert.equal(bindCalls[0].approval, null);
      assert.ok(bindCalls[1].approval);
      await screen.locator('.groups-discovered .empty-state').getByText('گروه شناسایی‌نشده‌ای در انتظار اتصال نیست.', { exact: false }).waitFor();

      // Disconnect customer 12 via the S-14 danger action (independent approval, archived server-side).
      const disconnectPrompt = await h.withDialog(page, 'accept', () => connectedRow12.getByRole('button', { name: 'قطع اتصال', exact: true }).click());
      assert.ok(disconnectPrompt.message.includes('لغو اتصال گروه'));
      await page.getByText('اتصال گروه لغو و رکورد آن بایگانی شد.', { exact: true }).waitFor();
      await page.locator('.groups-discovered tbody tr').filter({ hasText: '-1201' }).waitFor();
      assert.ok((await page.locator('.groups-discovered tbody tr').filter({ hasText: '-1201' }).innerText()).includes('ربات در گروه حاضر است'));
      assert.equal(await page.locator('.groups-connected tbody tr').filter({ hasText: 'مشتری ۱۲' }).count(), 0);

      // Conflict panel: keep choice computes the exact revoke/archive sets; resolve through the proxy approval prompt.
      const conflictPanel = screen.locator('.groups-conflicts');
      assert.equal(await conflictPanel.count(), 1);
      assert.ok((await conflictPanel.innerText()).includes('گروه تعارض یک') && (await conflictPanel.innerText()).includes('گروه تعارض دو'));
      const keepSelect = conflictPanel.locator('select[name=conflictKeep]');
      await keepSelect.selectOption('-4401');
      const conflictSets = await conflictPanel.locator('.conflict-sets').innerText();
      assert.ok(conflictSets.includes('-4402'), 'extra group is listed for revoke/archive');
      const resolvePrompt = await h.withDialog(page, 'accept', () => conflictPanel.getByRole('button', { name: 'رفع تعارض با تأیید مستقل', exact: true }).click());
      assert.ok(resolvePrompt.message.includes('رفع تعارض اتصال گروه'));
      await page.getByText('تعارض اتصال گروه رفع شد.', { exact: true }).waitFor();
      await screen.locator('.groups-conflicts').waitFor({ state: 'detached' });

      // Legacy pending discovery confirm through the S-14 pending panel (no approval prompt required).
      const pendingRow = screen.locator('.groups-pending tbody tr').filter({ hasText: 'گروه قدیمی نمونه' });
      await pendingRow.getByRole('button', { name: 'تأیید اتصال', exact: true }).click();
      await page.getByText('گروه به مشتری متصل شد.', { exact: true }).waitFor();
      await screen.locator('.groups-pending').getByText('درخواست اتصال قدیمی در انتظار نیست.', { exact: true }).waitFor();
      await screen.locator('.groups-connected tbody tr').filter({ hasText: 'شرکت آفتاب‌رایان' }).waitFor();

      h.assertClean(page);
      await page.context().close();
    });

    await result.test('groups-s14-empty-loading-error-states', async () => {
      let releaseFirst = null;
      let inventoryCalls = 0;
      const errorText = 'فهرست گروه\u200cها در دسترس نیست.';
      const api = fixtures.createApi({
        state: groupsState(),
        config: { role: 'owner', customers: GROUP_CUSTOMERS },
        handlers: {
          'GET /api/groups/inventory': async ctx => {
            inventoryCalls += 1;
            if (inventoryCalls === 1) {
              await new Promise(resolve => { releaseFirst = resolve; });
              return ctx.json({ error: errorText }, 503);
            }
            return ctx.json(emptyInventory());
          }
        }
      });
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      await page.locator('.rail-nav .rail-link').filter({ hasText: 'اتصال گروه‌ها' }).click();
      await page.locator('.groups-screen[data-inventory="loading"]').waitFor();
      const loading = page.locator('.groups-screen p.empty[role="status"]');
      assert.equal((await loading.innerText()).trim(), 'در حال خواندن گروه\u200cها…');
      assert.equal(await loading.getAttribute('aria-busy'), 'true');
      assert.equal(await page.getByRole('button', { name: 'تلاش دوباره', exact: true }).count(), 0);
      for (let i = 0; i < 100 && !releaseFirst; i++) await new Promise(resolve => setTimeout(resolve, 20));
      assert.ok(releaseFirst, 'inventory request reached the fixture handler');

      releaseFirst();
      await page.locator('.groups-screen[data-inventory="error"]').waitFor();
      const errorBox = page.locator('.groups-screen > p.error[role="alert"]').first();
      assert.ok((await errorBox.innerText()).includes(errorText), 'inventory error message is surfaced');
      const retry = page.getByRole('button', { name: 'تلاش دوباره', exact: true });
      assert.equal(await retry.count(), 1);
      await retry.click();
      await page.locator('.groups-screen[data-inventory="ready"]').waitFor();

      // Empty inventory: empty connected/discovered/pending states, offline bot pill, legacy cards preserved.
      assert.equal((await page.locator('.groups-screen .page-head .pill').innerText()).trim(), 'ربات: آفلاین');
      assert.ok((await page.locator('.groups-connected').innerText()).includes('هنوز گروهی به مشتری متصل نشده است.'));
      assert.ok((await page.locator('.groups-discovered').innerText()).includes('گروه شناسایی\u200cنشده\u200cای در انتظار اتصال نیست.'), 'empty discovered state is shown');
      assert.ok((await page.locator('.groups-pending').innerText()).includes('درخواست اتصال قدیمی در انتظار نیست.'));
      assert.equal(await page.locator('.groups-screen .groups-conflicts').count(), 0, 'no conflict panel when there are no conflicts');
      assert.equal(await page.locator('.groups-screen a', { hasText: 'افزودن ربات به گروه' }).count(), 0, 'no add-bot link when the bot username is unavailable');
      assert.ok((await page.locator('.groups-screen').innerText()).includes('ربات آفلاین است یا نام کاربری آن در دسترس نیست'));
      assert.equal(await page.locator('.legacy-groups article').count(), 2, 'legacy customer cards are preserved');
      h.assertClean(page);
      await page.context().close();
    });

    await result.test('groups-sender-and-bindings', async () => {
      const api = createGroupsApi();
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await openGroups(page);
      const card = customerCard(page, '12');

      // Allow-list membership with Persian digits, numeric role and role clear.
      await card.getByLabel('شناسه عددی تلگرام', { exact: true }).fill('۳۰۵');
      await card.locator('select[name=role]').selectOption('2');
      await card.getByRole('button', { name: 'ثبت عضویت', exact: true }).click();
      await page.getByText('عضویت به‌روز شد.', { exact: true }).waitFor();
      let allow = api.callsFor('POST', '/api/allow');
      assert.equal(allow.length, 1);
      assert.deepEqual(allow[0].body, { chatId: '-1201', userId: '305', role: 2 });
      assert.match(allow[0].body.chatId, /^-1201$/);

      await card.getByLabel('شناسه عددی تلگرام', { exact: true }).fill('306');
      await card.locator('select[name=role]').selectOption('');
      await card.getByRole('button', { name: 'ثبت عضویت', exact: true }).click();
      await page.waitForFunction(() => true);
      allow = api.callsFor('POST', '/api/allow');
      assert.equal(allow.length, 2);
      assert.deepEqual(allow[1].body, { chatId: '-1201', userId: '306', role: null });

      // Customer-sender access revocation then grant.
      await card.getByLabel('شناسهٔ فرستندهٔ مشتری', { exact: true }).fill('۹۰۰۱');
      await card.locator('select[name=senderAccess]').selectOption('revoke');
      await card.getByRole('button', { name: 'ثبت دسترسی فرستنده', exact: true }).click();
      await page.getByText('دسترسی فرستنده به‌روز شد.', { exact: true }).waitFor();
      let sender = api.callsFor('POST', '/api/customer-sender');
      assert.equal(sender.length, 1);
      assert.deepEqual(sender[0].body, { chatId: '-1201', userId: '9001', enabled: false });

      await card.getByLabel('شناسهٔ فرستندهٔ مشتری', { exact: true }).fill('9002');
      await card.locator('select[name=senderAccess]').selectOption('grant');
      await card.getByRole('button', { name: 'ثبت دسترسی فرستنده', exact: true }).click();
      await page.waitForFunction(() => true);
      sender = api.callsFor('POST', '/api/customer-sender');
      assert.equal(sender.length, 2);
      assert.deepEqual(sender[1].body, { chatId: '-1201', userId: '9002', enabled: true });
      h.assertClean(page);
      await page.context().close();

      // Without a registered owner the link form is disabled and the operator note is shown.
      const noOwnerApi = createGroupsApi({ state: { owner: 0, bindings: [] }, config: { groupInventory: emptyInventory() } });
      const noOwner = await h.panelPage(browser, { fixture: noOwnerApi, baseUrl: staticServer.url });
      await openGroups(noOwner);
      await noOwner.getByText('اپراتور ثبت نشده', { exact: true }).waitFor();
      await noOwner.getByText('در حالت تلگرام، فرمان خصوصی اپراتور را از پنجره اجرا بگیرید.', { exact: true }).waitFor();
      assert.equal(await noOwner.getByRole('button', { name: 'ساخت کد اتصال', exact: true }).first().isDisabled(), true);
      assert.equal(await noOwner.getByRole('button', { name: 'ساخت کد اتصال', exact: true }).last().isDisabled(), true);
      await noOwner.getByText('گروه نمونه', { exact: false }).waitFor({ state: 'hidden' });
      h.assertClean(noOwner);
      await noOwner.context().close();
      result.scenario('BS-27');
    });

    await result.test('groups-member-panel', async () => {
      const api = createMemberPanelApi();
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await page.context().grantPermissions(['clipboard-read', 'clipboard-write'], { origin: staticServer.url });
      await openGroups(page);
      await page.getByRole('heading', { name: 'اعضای مشاهده‌شده · گروه نمونه', exact: true }).waitFor();
      await page.getByText('مریم احمدی', { exact: true }).waitFor();
      await page.locator('.note.warn').filter({ hasText: 'حسین کریمی از گروه خارج شده است' }).waitFor();
      assert.ok((await page.locator('.note.warn').innerText()).includes('دسترسی به‌صورت خودکار لغو نشد'));

      // Role controls offer only no-role/Operator/Accountant (never Manager/Support/Owner).
      const roleOptions = async locator => locator.locator('option').evaluateAll(options =>
        options.map(option => ({ value: option.value, text: option.textContent.trim() })));
      const expectedRoleOptions = [
        { value: '', text: 'بدون نقش' }, { value: '1', text: 'اپراتور' }, { value: '2', text: 'حسابدار' }
      ];
      assert.deepEqual(await roleOptions(page.locator('select[name=role]')), expectedRoleOptions);
      assert.deepEqual(await roleOptions(page.locator('select[name=rowRole777001]')), expectedRoleOptions);
      assert.equal(await page.locator('select[name=rowRole777005]').count(), 0, 'bot member is not assignable');

      // One-use /member enrollment card.
      const enrollmentPromise = page.waitForResponse(response => response.url().endsWith('/api/groups/-1201/member-enrollment') && response.ok());
      await page.getByRole('button', { name: 'ساخت کد عضویت (/member)', exact: true }).click();
      await enrollmentPromise;
      const enrollment = page.locator('.enrollment-card');
      await enrollment.getByText('/member ABCD1234ABCD1234ABCD1234ABCD1234', { exact: true }).waitFor();
      await enrollment.getByRole('button', { name: 'کپی فرمان', exact: true }).click();
      await page.getByText('کپی شد.', { exact: true }).waitFor();
      assert.equal(await page.evaluate(() => navigator.clipboard.readText()), '/member ABCD1234ABCD1234ABCD1234ABCD1234');

      // Refresh admins merges the synthetic Telegram admin into the list.
      const refreshPromise = page.waitForResponse(response => response.url().endsWith('/api/groups/-1201/members/refresh') && response.ok());
      await page.getByRole('button', { name: 'به‌روزرسانی فهرست مدیران', exact: true }).click();
      await refreshPromise;
      await page.getByText('مدیر تلگرام', { exact: true }).waitFor();
      assert.equal(api.callsFor('POST', '/api/groups/-1201/members/refresh').length, 1);

      // Server-side search/status filter.
      await page.locator('input[name=memberSearch]').fill('مریم');
      await page.locator('select[name=memberStatus]').selectOption('present');
      await page.getByRole('button', { name: 'اعمال فیلتر', exact: true }).click();
      await page.getByRole('row').filter({ hasText: 'مریم احمدی' }).waitFor();
      assert.equal(await page.getByRole('row').filter({ hasText: 'حسین کریمی' }).count(), 0);
      const filtered = api.callsFor('GET', '/api/groups/-1201/members').at(-1);
      assert.equal(filtered.query.search, 'مریم');
      assert.equal(filtered.query.status, 'present');
      await page.locator('input[name=memberSearch]').fill('');
      await page.locator('select[name=memberStatus]').selectOption('');
      await page.getByRole('button', { name: 'اعمال فیلتر', exact: true }).click();
      await page.getByRole('row').filter({ hasText: 'حسین کریمی' }).waitFor();

      result.screen('shell:owner', 'panel:owner:groups', 'panel:owner:groups-members');
      await controls.crawlScreen(page, ['shell:owner', 'panel:owner:groups', 'panel:owner:groups-members'], manifest, { record: result.record });

      // Row role assignment uses the preserved native approval prompt and exact retry body.
      const row1 = page.getByRole('row').filter({ hasText: 'مریم احمدی' });
      await row1.locator('select[name=rowRole777001]').selectOption('1');
      await h.withDialog(page, 'accept', () => row1.getByRole('button', { name: 'ثبت نقش', exact: true }).click());
      await page.getByText('نقش عضو به‌روز شد.', { exact: true }).waitFor();
      await row1.locator('td[data-l="نقش فعلی"] .tag').filter({ hasText: 'اپراتور' }).waitFor();
      const roleCalls = api.callsFor('POST', '/api/groups/-1201/members/777001/role');
      assert.equal(roleCalls.length, 2);
      assert.deepEqual(roleCalls[0].body, { role: 1 });
      assert.deepEqual(roleCalls[1].body, { role: 1 });
      assert.equal(roleCalls[0].approval, null);
      assert.ok(roleCalls[1].approval);

      // Row customer-link dialog lists existing profiles only and sends version.
      const row4 = page.getByRole('row').filter({ hasText: 'سارا محمدی' });
      await row4.getByRole('button', { name: 'اتصال به مشتری…', exact: true }).click();
      const linkDialog = page.getByRole('dialog', { name: 'اتصال عضو به مشتری' });
      await linkDialog.waitFor();
      await page.waitForFunction(() => document.querySelectorAll('select[name=linkCustomer] option').length > 1);
      await controls.crawlScreen(page, ['shell:owner', 'panel:owner:groups', 'panel:owner:groups-members', 'dialog:member-customer-link'], manifest, { record: result.record });
      await linkDialog.locator('select[name=linkCustomer]').selectOption('cust-21');
      await linkDialog.getByRole('button', { name: 'اتصال', exact: true }).click();
      await page.getByText('عضو به مشتری متصل شد.', { exact: true }).waitFor();
      const linkCall = api.lastCall('POST', '/api/groups/-1201/members/777004/customer-link');
      assert.deepEqual(linkCall.body, { customerId: 'cust-21', expectedVersion: 3 });
      await linkDialog.waitFor({ state: 'hidden' });
      await row4.locator('td[data-l="اتصال مشتری"]').filter({ hasText: '21' }).waitFor();

      // Row representative dialog is prefilled from the observation and posts PENDING.
      await row4.getByRole('button', { name: 'ثبت به‌عنوان نماینده', exact: true }).click();
      const repDialog = page.getByRole('dialog', { name: 'ثبت عضو به‌عنوان نماینده' });
      await repDialog.waitFor();
      assert.equal(await repDialog.locator('input[name=repFullName]').inputValue(), 'سارا محمدی');
      await controls.crawlScreen(page, ['shell:owner', 'panel:owner:groups', 'panel:owner:groups-members', 'dialog:member-representative'], manifest, { record: result.record });
      await repDialog.locator('input[name=repMobile]').fill('09120000004');
      await repDialog.getByRole('button', { name: 'ثبت نماینده', exact: true }).click();
      await page.getByText('نماینده ثبت شد؛ دسترسی نیازمند تأیید مستقل است.', { exact: true }).waitFor();
      const repCall = api.lastCall('POST', '/api/groups/-1201/members/777004/representative');
      assert.deepEqual(repCall.body, { fullName: 'سارا محمدی', mobile: '09120000004', telegramUserId: '777004', groups: ['-1201'] });
      await repDialog.waitFor({ state: 'hidden' });

      // Preserved membership/sender forms: pickers fill the existing numeric inputs.
      await page.locator('select[name=pickMember]').selectOption('777001');
      assert.equal(await page.locator('input[name=userId]').inputValue(), '777001');
      await page.locator('select[name=pickSender]').selectOption('777002');
      assert.equal(await page.locator('input[name=customerSender]').inputValue(), '777002');

      // Bell popover and acknowledgement for the same event.
      await page.getByRole('button', { name: 'اعلان‌های عضویت', exact: true }).click();
      const popover = page.getByRole('dialog', { name: 'اعلان‌های عضویت' });
      await popover.getByText('خروج از گروه', { exact: true }).waitFor();
      await controls.crawlScreen(page, ['shell:owner', 'panel:owner:groups', 'panel:owner:groups-members', 'dialog:notifications'], manifest, { record: result.record });
      await popover.getByRole('button', { name: 'علامت‌گذاری بررسی‌شده', exact: true }).click();
      await popover.getByText('اعلان بررسی‌نشده‌ای وجود ندارد.', { exact: true }).waitFor();
      assert.equal(api.callsFor('POST', '/api/member-events/evt-777002/ack').length, 1);
      await popover.getByRole('button', { name: 'بستن اعلان‌ها', exact: true }).click();
      await popover.waitFor({ state: 'hidden' });

      h.assertClean(page);
      await page.context().close();
    });

    await result.test('groups-operator-notifications', async () => {
      const api = createOperatorNotificationApi();
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url, token: 'a'.repeat(64) });
      await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      const bell = page.getByRole('button', { name: 'اعلان‌های عضویت', exact: true });
      await bell.waitFor();
      assert.equal(await bell.getAttribute('aria-expanded'), 'false');
      assert.equal(await bell.locator('.bell-badge').innerText(), '۱');
      assert.equal(await page.locator('.rail-nav .rail-link').filter({ hasText: 'اتصال گروه‌ها' }).count(), 0);
      for (const name of ['ثبت نقش', 'ثبت عضویت', 'ثبت دسترسی فرستنده', 'به‌روزرسانی فهرست مدیران', 'ساخت کد عضویت (/member)', 'ثبت به‌عنوان نماینده', 'اتصال به مشتری…']) {
        assert.equal(await page.getByRole('button', { name, exact: true }).count(), 0, `operator must not see ${name}`);
      }
      await controls.crawlScreen(page, ['shell:operator', 'panel:operator:inbox'], manifest, { record: result.record });
      await bell.click();
      const popover = page.getByRole('dialog', { name: 'اعلان‌های عضویت' });
      await popover.getByText('خروج از گروه', { exact: true }).waitFor();
      const text = await popover.innerText();
      assert.ok(text.includes('حسین کریمی'));
      assert.ok(text.includes('777002'));
      assert.ok(text.includes('گروه نمونه'));
      assert.ok(text.includes('دسترسی این عضو به‌صورت خودکار لغو نشد؛ خروج فقط علامت‌گذاری شده است.'));
      await controls.crawlScreen(page, ['shell:operator', 'panel:operator:inbox', 'dialog:notifications'], manifest, { record: result.record });
      const ackPromise = page.waitForResponse(response => response.url().endsWith('/api/member-events/evt-777002/ack') && response.ok());
      await popover.getByRole('button', { name: 'علامت‌گذاری بررسی‌شده', exact: true }).click();
      await ackPromise;
      await popover.getByText('اعلان بررسی‌نشده‌ای وجود ندارد.', { exact: true }).waitFor();
      assert.equal(await bell.locator('.bell-badge').count(), 0);
      assert.ok(api.lastCall('POST', '/api/member-events/evt-777002/ack'));
      await page.keyboard.press('Escape');
      await popover.waitFor({ state: 'hidden' });
      await bell.click();
      const reopened = page.getByRole('dialog', { name: 'اعلان‌های عضویت' });
      await reopened.getByText('اعلان بررسی‌نشده‌ای وجود ندارد.', { exact: true }).waitFor();
      await reopened.getByRole('button', { name: 'بستن اعلان‌ها', exact: true }).click();
      await reopened.waitFor({ state: 'hidden' });
      h.assertClean(page);
      await page.context().close();
    });

    result.write();
    console.log(`${NAME}: ${result.passed}/${result.total} passed`);
  } catch (error) {
    console.error(error);
    process.exitCode = 1;
    console.log(`${NAME}: ${result.passed}/${result.total} passed`);
  } finally {
    await browser.close();
    await staticServer.close();
  }
})();
