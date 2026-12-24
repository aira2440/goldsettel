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
      customers: {
        items: [{ id: 'cust-21', kimiaCode: '21', displayName: 'شرکت آفتاب‌رایان', type: 'Organization', status: 'ACTIVE', version: 3 }],
        total: 1, page: 1, pageSize: 100
      }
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
    config: { role: 'owner', ...(options.config || {}) },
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
      const noOwnerApi = createGroupsApi({ state: { owner: 0, bindings: [] } });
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
