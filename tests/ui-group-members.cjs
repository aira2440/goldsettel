'use strict';
// C10U — supplementary L1 fixture-intercepted UI contract for S-01/S-01b:
// member panel, member pickers, row actions, bell/popover and operator read-only shell.
// This script intercepts /api/** with synthetic fixtures only (L1 evidence). Real
// browser→API→PostgreSQL acceptance is tests/e2e-real/23-group-members.cjs (L3-real).
//
// Run:
//   NODE_PATH=<playwright folder> CHROMIUM_PATH=<chrome> node tests/ui-group-members.cjs
const assert = require('node:assert/strict');
const h = require('./e2e/lib/harness.cjs');
const fixtures = require('./e2e/lib/fixtures.cjs');

const ROLE_OPTIONS = ['بدون نقش', 'اپراتور', 'حسابدار'];
const NOTE = 'ربات فقط اعضایی را می‌بیند که پیام فرستاده‌اند یا رویداد عضویت/خروج آن‌ها دریافت شده است؛ فهرست کامل نیست.';

function members() {
  const base = { isBot: false, firstSeen: '2026-01-14T10:00:00Z', lastSeen: '2026-01-15T09:00:00Z', joinedAt: '2026-01-14T10:00:00Z', leftAt: null, messageCount: 0, flaggedAt: null, acknowledgedAt: null, acknowledgedBy: null, role: null, staffRole: null, customerCode: null, representativeStatus: null, senderAccess: false };
  return [
    { ...base, userId: 777001, firstName: 'مریم', lastName: 'احمدی', username: 'maryam_a', status: 'present', source: 'chat_member' },
    { ...base, userId: 777002, firstName: 'حسین', lastName: 'کریمی', username: 'hkarimi', status: 'left', source: 'chat_member', leftAt: '2026-01-15T08:00:00Z', flaggedAt: '2026-01-15T08:00:00Z', role: 1, customerCode: '12', senderAccess: true },
    { ...base, userId: 777004, firstName: 'سارا', lastName: 'محمدی', username: 'sara_m', status: 'present', source: 'message', messageCount: 3 },
    { ...base, userId: 777005, firstName: 'ربات', lastName: 'آزمایشی', username: 'test_bot', isBot: true, status: 'present', source: 'chat_member' }
  ];
}

function leaveEvent() {
  return { id: 'evt-777002', chatId: -1201, userId: 777002, displayName: 'حسین کریمی', chatTitle: 'گروه نمونه', kind: 'left', at: '2026-01-15T08:00:00Z', acknowledgedAt: null, acknowledgedBy: null };
}

function ownerApi() {
  const list = members();
  const events = [leaveEvent()];
  const calls = [];
  const approvable = path => {
    calls.push({ path });
    return true;
  };
  const api = fixtures.createApi({
    state: fixtures.baseState({
      owner: 101,
      groups: [{ customer: '12', title: 'گروه نمونه', chatId: -1201, chatIdText: '-1201', memberIds: ['777001', '777002', '777004'] }],
      bindings: [{ chatId: -1201, chatIdText: '-1201', revokedAt: null }]
    }),
    config: {
      role: 'owner',
      memberAlerts: 1,
      memberEvents: events,
      customers: {
        items: [
          { id: 'cust-21', kimiaCode: '21', displayName: 'شرکت آفتاب‌رایان', type: 'Organization', status: 'ACTIVE', version: 3 },
          { id: 'cust-12', kimiaCode: '12', displayName: 'مشتری آزمایشی', type: 'Individual', status: 'ACTIVE', version: 1 }
        ],
        total: 2, page: 1, pageSize: 100
      }
    },
    handlers: {
      'GET /api/groups/-1201/members': ctx => {
        const search = (ctx.query.search || '').trim();
        const status = (ctx.query.status || '').trim();
        const handle = search.replace(/^@/, '');
        const filtered = list.filter(member => {
          const matchesSearch = !search || String(member.userId) === search ||
            `${member.firstName} ${member.lastName}`.includes(search) || (member.username || '').includes(handle);
          const matchesStatus = !status || (status === 'flagged'
            ? member.status === 'left' && member.flaggedAt && !member.acknowledgedAt
            : member.status === status);
          return matchesSearch && matchesStatus;
        });
        return ctx.json({ chatId: -1201, refreshedAt: null, items: filtered, total: filtered.length, note: NOTE });
      },
      'POST /api/groups/-1201/members/777004/role': ctx => {
        approvable('/api/groups/-1201/members/777004/role');
        if (!ctx.call.approval) {
          return ctx.json({ approvalRequired: true, approval: {
            id: 'ab000000-0000-0000-0000-000000000001', action: 'تعیین نقش عضو',
            command: '/approve SYNTHETIC_ONLY', expires: new Date(Date.now() + 180000).toISOString()
          } }, 403);
        }
        const member = list.find(item => item.userId === 777004);
        member.role = ctx.body.role;
        api.roleCalls.push({ header: ctx.call.approval, body: ctx.body });
        return ctx.json({ ok: true });
      },
      'POST /api/groups/-1201/members/777004/customer-link': ctx => {
        assert.deepEqual(ctx.body, { customerId: 'cust-21', expectedVersion: 3 });
        list.find(item => item.userId === 777004).customerCode = '21';
        return ctx.json({ id: 'cust-21', kimiaCode: '21', version: 4 });
      },
      'POST /api/groups/-1201/members/777004/representative': ctx => {
        assert.deepEqual(ctx.body, { fullName: 'سارا محمدی', mobile: '09120000004', telegramUserId: '777004', groups: ['-1201'] });
        list.find(item => item.userId === 777004).representativeStatus = 'PENDING';
        return ctx.json({ id: 'rep-new', status: 'PENDING', telegramUserId: '777004', groups: ['-1201'] });
      },
      'POST /api/member-events/evt-777002/ack': ctx => {
        const event = events.find(item => item.id === 'evt-777002');
        if (!event.acknowledgedAt) {
          event.acknowledgedAt = '2026-01-15T12:05:00Z';
          event.acknowledgedBy = '101';
          api.config.memberAlerts = 0;
        }
        return ctx.json(event);
      }
    }
  });
  api.roleCalls = [];
  api.calls = calls;
  return api;
}

function operatorApi() {
  const events = [leaveEvent()];
  const api = fixtures.createApi({
    state: fixtures.baseState({ owner: 101, messages: [fixtures.message()] }),
    config: { role: 'operator', memberAlerts: 1, memberEvents: events },
    handlers: {
      'POST /api/member-events/evt-777002/ack': ctx => {
        const event = events.find(item => item.id === 'evt-777002');
        if (!event.acknowledgedAt) {
          event.acknowledgedAt = '2026-01-15T12:05:00Z';
          event.acknowledgedBy = '102';
          api.config.memberAlerts = 0;
        }
        return ctx.json(event);
      }
    }
  });
  return api;
}

function customersApi() {
  const list = members();
  const reps = [];
  const customer = {
    id: 'cust-12', kimiaCode: '12', type: 'Individual', firstName: 'مشتری', lastName: 'آزمایشی',
    organizationName: null, displayName: 'مشتری آزمایشی', mobile: '+989120000012', telegramUserId: null,
    telegramUsername: null, status: 'ACTIVE', kimiaVerification: 'unavailable', requiresCompletion: false,
    version: 1, createdAt: '2026-01-10T10:00:00Z', updatedAt: '2026-01-10T10:00:00Z',
    groupCount: 1, representativeCount: 0, lastActivity: '2026-01-15T09:00:00Z'
  };
  const groups = [{ chatId: -1201, title: 'گروه نمونه', version: 1, validFrom: '2026-01-10T10:00:00Z', revokedAt: null }];
  return fixtures.createApi({
    state: fixtures.baseState({
      owner: 101,
      groups: [{ customer: '12', title: 'گروه نمونه', chatId: -1201, chatIdText: '-1201', memberIds: ['777001', '777004'] }],
      bindings: [{ chatId: -1201, chatIdText: '-1201', revokedAt: null }]
    }),
    config: {
      role: 'owner',
      customers: { items: [customer], total: 1, page: 1, pageSize: 15 },
      members: { chatId: -1201, refreshedAt: null, items: list, total: list.length, note: NOTE }
    },
    handlers: {
      'GET /api/groups/-1201/members': ctx => ctx.json({ chatId: -1201, refreshedAt: null, items: list, total: list.length, note: NOTE }),
      'GET /api/customers/cust-12': ctx => ctx.json(customer),
      'GET /api/customers/cust-12/groups': ctx => ctx.json(groups),
      'GET /api/customers/cust-12/representatives': ctx => ctx.json(reps),
      'GET /api/customers/cust-12/balances': ctx => ctx.json(fixtures.defaultBalances()),
      'POST /api/customers/cust-12/representatives': ctx => {
        assert.deepEqual(ctx.body, { fullName: 'سارا محمدی', mobile: '09120000004', telegramUserId: '777004', groups: ['-1201'] });
        const created = { id: 'rep-new', customerId: 'cust-12', fullName: ctx.body.fullName, mobile: '+989120000004', telegramUserId: '777004', status: 'PENDING', groups: ['-1201'], memberships: [{ chatId: '-1201', bindingVersion: 1, current: true }], version: 1 };
        reps.push(created);
        return ctx.json(created);
      }
    }
  });
}

const rowFor = (page, name) => page.locator('.member-panel table.r-table tbody tr').filter({ hasText: name });

(async () => {
  const site = await h.startStatic();
  const browser = await h.launch();
  try {
    // ---- Owner: S-01 / S-01b panel, pickers, actions, bell ----
    const owner = await h.panelPage(browser, { fixture: ownerApi(), baseUrl: site.url, width: 1440, height: 900 });
    await owner.locator('.rail-link').filter({ hasText: 'اتصال گروه‌ها' }).click();
    await owner.getByRole('heading', { name: 'اعضای مشاهده‌شده · گروه نمونه' }).waitFor();
    await owner.locator('.member-panel table.r-table tbody tr').first().waitFor();
    assert.equal(await owner.locator('.member-panel table.r-table tbody tr').count(), 4);
    assert.match(await owner.locator('.member-panel .note.warn').innerText(), /حسین کریمی از گروه خارج شده است/);
    assert.deepEqual(await owner.locator('select[name=role] option').allTextContents(), ROLE_OPTIONS);
    assert.deepEqual(await rowFor(owner, 'سارا محمدی').locator('select[name=rowRole777004] option').allTextContents(), ROLE_OPTIONS);
    assert.equal(await rowFor(owner, 'ربات آزمایشی').locator('select').count(), 0, 'bot member is not assignable');
    assert.match(await rowFor(owner, 'ربات آزمایشی').innerText(), /ربات · بدون امکان تعیین نقش/);

    await owner.getByLabel('انتخاب از اعضای گروه', { exact: true }).selectOption('777001');
    assert.equal(await owner.getByLabel('شناسه عددی تلگرام', { exact: true }).inputValue(), '777001');
    await owner.getByLabel('انتخاب عضو برای دسترسی فرستنده', { exact: true }).selectOption('777004');
    assert.equal(await owner.getByLabel('شناسهٔ فرستندهٔ مشتری', { exact: true }).inputValue(), '777004');

    await owner.locator('select[name=rowRole777004]').selectOption('2');
    const prompt = await h.withDialog(owner, 'accept', () => rowFor(owner, 'سارا محمدی').getByRole('button', { name: 'ثبت نقش', exact: true }).click());
    assert.equal(prompt.type, 'prompt');
    assert.ok(prompt.message.includes('تعیین نقش عضو'));
    await owner.getByText('نقش عضو به‌روز شد.').waitFor();
    await rowFor(owner, 'سارا محمدی').locator('td[data-l="نقش فعلی"] .tag').filter({ hasText: 'حسابدار' }).waitFor();
    assert.equal(owner.fixture.roleCalls.length, 1);
    assert.equal(owner.fixture.roleCalls[0].header, 'ab000000-0000-0000-0000-000000000001');
    assert.deepEqual(owner.fixture.roleCalls[0].body, { role: 2 });

    await rowFor(owner, 'سارا محمدی').getByRole('button', { name: 'اتصال به مشتری…', exact: true }).click();
    const linkDialog = owner.getByRole('dialog', { name: 'اتصال عضو به مشتری', exact: true });
    await linkDialog.waitFor();
    await linkDialog.getByLabel('جستجوی مشتری', { exact: true }).fill('آفتاب');
    assert.deepEqual(await linkDialog.locator('select[name=linkCustomer] option').allTextContents(), ['انتخاب مشتری…', '21 · شرکت آفتاب‌رایان']);
    await linkDialog.locator('select[name=linkCustomer]').selectOption('cust-21');
    await linkDialog.getByRole('button', { name: 'اتصال', exact: true }).click();
    await owner.getByText('عضو به مشتری متصل شد.').waitFor();
    await rowFor(owner, 'سارا محمدی').locator('td[data-l="اتصال مشتری"]').getByText('21', { exact: true }).waitFor();

    await rowFor(owner, 'سارا محمدی').getByRole('button', { name: 'ثبت به‌عنوان نماینده', exact: true }).click();
    const repDialog = owner.getByRole('dialog', { name: 'ثبت عضو به‌عنوان نماینده', exact: true });
    await repDialog.waitFor();
    assert.equal(await repDialog.getByLabel('نام کامل', { exact: true }).inputValue(), 'سارا محمدی');
    await repDialog.getByLabel('موبایل', { exact: true }).fill('09120000004');
    await repDialog.getByRole('button', { name: 'ثبت نماینده', exact: true }).click();
    await owner.getByText('نماینده ثبت شد؛ دسترسی نیازمند تأیید مستقل است.').waitFor();
    assert.match(await rowFor(owner, 'سارا محمدی').locator('td[data-l="اتصال مشتری"]').innerText(), /نماینده: در انتظار دسترسی/);

    const bell = owner.getByRole('button', { name: 'اعلان‌های عضویت', exact: true });
    assert.equal((await bell.locator('.bell-badge').innerText()).trim(), '۱');
    await bell.click();
    const popover = owner.getByRole('dialog', { name: 'اعلان‌های عضویت', exact: true });
    await popover.waitFor();
    await popover.locator('.bell-item').first().waitFor();
    assert.match(await popover.innerText(), /خروج از گروه/);
    assert.match(await popover.innerText(), /حسین کریمی/);
    assert.ok((await popover.innerText()).includes('دسترسی این عضو به‌صورت خودکار لغو نشد؛ خروج فقط علامت‌گذاری شده است.'));
    await popover.getByRole('button', { name: 'علامت‌گذاری بررسی‌شده', exact: true }).click();
    await popover.getByText('اعلان بررسی‌نشده‌ای وجود ندارد.', { exact: true }).waitFor();
    await owner.waitForFunction(() => !document.querySelector('.bell-badge'));
    await owner.keyboard.press('Escape');
    await owner.waitForFunction(() => !document.querySelector('[role=dialog][aria-label="اعلان‌های عضویت"]'));

    // Dark/mobile/no overflow on the member panel.
    await owner.locator('.rail-link').filter({ hasText: 'اتصال گروه‌ها' }).click().catch(async () => {
      await owner.getByRole('button', { name: 'باز کردن منو', exact: true }).click();
      await owner.locator('.rail-link').filter({ hasText: 'اتصال گروه‌ها' }).click();
    });
    await owner.getByRole('heading', { name: 'اعضای مشاهده‌شده · گروه نمونه' }).waitFor();
    await owner.emulateMedia({ colorScheme: 'dark' });
    await owner.setViewportSize({ width: 390, height: 844 });
    await owner.evaluate(() => document.fonts.ready);
    assert.equal(await owner.evaluate(() => document.documentElement.dir), 'rtl');
    assert.equal(await owner.evaluate(() => document.fonts.check('14px Vazirmatn')), true);
    assert.equal((await h.overflow(owner)).overflow, false, 'owner member panel has no 390px overflow');
    await owner.emulateMedia({ colorScheme: 'light' });
    assert.equal((await h.overflow(owner)).overflow, false, 'owner member panel has no 390px light overflow');
    h.assertClean(owner);
    await owner.context().close();

    // ---- Owner: S-01b Customers representative + edit member pickers ----
    const customers = await h.panelPage(browser, { fixture: customersApi(), baseUrl: site.url, width: 1440, height: 900 });
    await customers.locator('.rail-link').filter({ hasText: 'مدیریت مشتریان' }).click();
    await customers.getByRole('heading', { name: 'مدیریت مشتریان', exact: true }).waitFor();
    await customers.getByRole('button', { name: 'مشاهده جزئیات', exact: true }).first().click();
    await customers.getByRole('tab', { name: 'نمایندگان مجاز', exact: true }).click();
    const repPickPanel = customers.getByRole('region', { name: 'مدیریت مشتریان' }).locator('.subpanel[aria-label="انتخاب از اعضای گروه‌های متصل مشتری"]');
    await repPickPanel.waitFor();
    await repPickPanel.locator('select[name=repGroup] option').first().waitFor({ state: 'attached' });
    assert.deepEqual(await repPickPanel.locator('select[name=repGroup] option').allTextContents(), ['گروه نمونه · -1201']);
    await repPickPanel.locator('select[name=repMember]').locator('option[value="777004"]').waitFor({ state: 'attached' });
    await repPickPanel.locator('select[name=repMember]').selectOption('777004');
    await repPickPanel.getByRole('button', { name: 'استفاده از این عضو', exact: true }).click();
    await customers.getByText('عضو انتخاب‌شده در فرم نماینده درج شد.', { exact: true }).waitFor();
    assert.equal(await customers.locator('input[name=fullName]').inputValue(), 'سارا محمدی');
    assert.equal(await customers.locator('input[name=telegramUserId]').inputValue(), '777004');
    await customers.locator('input[name=mobile]').fill('09120000004');
    await customers.locator('select[name=groups]').selectOption(['-1201']);
    await customers.getByRole('button', { name: 'ثبت نماینده', exact: true }).click();
    await customers.getByText('نماینده ثبت شد؛ دسترسی نیازمند تأیید مستقل است.', { exact: true }).waitFor();
    const posted = customers.fixture.callsFor('POST', '/api/customers/cust-12/representatives');
    assert.equal(posted.length, 1, 'representative form submits once');
    assert.deepEqual(posted[0].body, { fullName: 'سارا محمدی', mobile: '09120000004', telegramUserId: '777004', groups: ['-1201'] });
    await customers.locator('table').getByText('در انتظار دسترسی', { exact: true }).waitFor();

    // Profile edit picker fills telegramUserId/telegramUsername without auto-save.
    await customers.getByRole('tab', { name: 'اطلاعات مشتری', exact: true }).click();
    await customers.getByRole('button', { name: 'ویرایش اطلاعات', exact: true }).click();
    const editPicker = customers.locator('select[name=customerTelegramPicker]');
    await editPicker.waitFor();
    await editPicker.locator('option[value="777004"]').waitFor({ state: 'attached' });
    assert.equal(await editPicker.isDisabled(), false, 'edit picker is enabled when the customer has an active connected group');
    await editPicker.selectOption('777004');
    assert.equal(await customers.locator('input[name=telegramUserId]').inputValue(), '777004');
    assert.equal(await customers.locator('input[name=telegramUsername]').inputValue(), 'sara_m');
    assert.equal(customers.fixture.callsFor('PUT', '/api/customers/cust-12').length, 0, 'picker never auto-saves');

    // Create mode shows only the help text, no picker.
    await customers.getByRole('button', { name: 'بازگشت به فهرست', exact: true }).click();
    await customers.getByRole('button', { name: 'ثبت مشتری جدید', exact: true }).click();
    await customers.locator('input[name=kimiaCode]').fill('99');
    await customers.locator('input[name=firstName]').fill('مشتری');
    await customers.locator('input[name=lastName]').fill('تازه');
    await customers.getByRole('button', { name: 'مرحله بعد', exact: true }).click();
    await customers.getByText('پس از ثبت پروفایل و اتصال گروه، انتخاب از اعضا فعال می‌شود.', { exact: true }).waitFor();
    assert.equal(await customers.locator('select[name=customerTelegramPicker]').count(), 0, 'create mode has no member picker');
    h.assertClean(customers);
    await customers.context().close();

    // ---- Operator: read-only shell + bell/popover ----
    const operator = await h.panelPage(browser, { fixture: operatorApi(), baseUrl: site.url, width: 390, height: 844, colorScheme: 'dark' });
    const opBell = operator.getByRole('button', { name: 'اعلان‌های عضویت', exact: true });
    await opBell.waitFor();
    assert.equal((await opBell.locator('.bell-badge').innerText()).trim(), '۱');
    assert.equal(await operator.locator('.rail-link').filter({ hasText: 'اتصال گروه‌ها' }).count(), 0);
    assert.equal(await operator.locator('.rail-link').filter({ hasText: 'مدیریت مشتریان' }).count(), 0);
    for (const label of ['ثبت عضویت', 'ثبت نقش', 'به‌روزرسانی فهرست مدیران', 'ساخت کد عضویت (/member)', 'ثبت دسترسی فرستنده', 'لغو اتصال', 'ثبت به‌عنوان نماینده', 'اتصال به مشتری…']) {
      assert.equal(await operator.getByRole('button', { name: label, exact: true }).count(), 0, `operator has no «${label}» control`);
    }
    await opBell.click();
    const opPopover = operator.getByRole('dialog', { name: 'اعلان‌های عضویت', exact: true });
    await opPopover.waitFor();
    await opPopover.locator('.bell-item').first().waitFor();
    assert.match(await opPopover.innerText(), /حسین کریمی/);
    assert.equal((await h.overflow(operator)).overflow, false, 'operator popover has no 390px overflow');
    await opPopover.getByRole('button', { name: 'علامت‌گذاری بررسی‌شده', exact: true }).click();
    await opPopover.getByText('اعلان بررسی‌نشده‌ای وجود ندارد.', { exact: true }).waitFor();
    await operator.waitForFunction(() => !document.querySelector('.bell-badge'));
    await opPopover.getByRole('button', { name: 'بستن اعلان‌ها', exact: true }).click();
    await operator.waitForFunction(() => !document.querySelector('[role=dialog][aria-label="اعلان‌های عضویت"]'));
    h.assertClean(operator);
    await operator.context().close();

    console.log('ui-group-members: owner panel/pickers/dialogs/bell + operator read-only popover PASS (synthetic L1 fixture)');
  } finally {
    await browser.close();
    await site.close();
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
