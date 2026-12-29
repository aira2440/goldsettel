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
  const base = { isBot: false, firstSeen: '2026-01-14T10:00:00Z', lastSeen: '2026-01-15T09:00:00Z', joinedAt: '2026-01-14T10:00:00Z', leftAt: null, messageCount: 0, flaggedAt: null, acknowledgedAt: null, acknowledgedBy: null, role: null, staffRole: null, customerCode: null, representativeStatus: null, representativeId: null, representativeVersion: null, senderAccess: false,
    // C11U4 (S-15) classification fields (C11D read model)
    memberType: 'unclassified', indicators: { staff: false, staffActive: false, representative: false, customer: false, panelAccount: false }, conflict: false, panelAccount: null };
  return [
    { ...base, userId: 777001, firstName: 'مریم', lastName: 'احمدی', username: 'maryam_a', status: 'present', source: 'chat_member',
      memberType: 'staff', staffRole: 'manager', indicators: { staff: true, staffActive: true, representative: false, customer: false, panelAccount: true },
      panelAccount: { telegramUserId: '777001', role: 3, active: true, source: 'directory' } },
    { ...base, userId: 777002, firstName: 'حسین', lastName: 'کریمی', username: 'hkarimi', status: 'left', source: 'chat_member', leftAt: '2026-01-15T08:00:00Z', flaggedAt: '2026-01-15T08:00:00Z', role: 1, customerCode: '12', senderAccess: true,
      memberType: 'customer', indicators: { staff: false, staffActive: false, representative: false, customer: true, panelAccount: false } },
    { ...base, userId: 777004, firstName: 'سارا', lastName: 'محمدی', username: 'sara_m', status: 'present', source: 'message', messageCount: 3 },
    { ...base, userId: 777005, firstName: 'ربات', lastName: 'آزمایشی', username: 'test_bot', isBot: true, status: 'present', source: 'chat_member' }
  ];
}

// C11U4 (S-15) owner-only three-plane access read model mirroring GET /api/groups/{chatId}/members/{userId}/access.
function memberAccess(member) {
  const name = [member.firstName, member.lastName].filter(Boolean).join(' ');
  return {
    member: { userId: member.userId, displayName: name, status: member.status, source: member.source, lastSeen: member.lastSeen, isBot: !!member.isBot },
    memberType: member.memberType,
    indicators: member.indicators,
    conflict: !!member.conflict,
    planes: {
      telegramGroup: { role: member.role ?? null, senderAccess: !!member.senderAccess, representativeStatus: member.representativeStatus, representativeId: member.representativeId, representativeVersion: member.representativeVersion, customerCode: member.customerCode, customerId: member.customerCode === '21' ? 'cust-21' : member.customerCode ? 'cust-12' : null, membershipCurrent: !!member.representativeStatus },
      webPanel: member.panelAccount
        ? { linked: true, telegramUserId: String(member.panelAccount.telegramUserId), displayName: name, role: member.panelAccount.role, active: member.panelAccount.active, source: member.panelAccount.source }
        : { linked: false, telegramUserId: null, displayName: null, role: null, active: null, source: null },
      customerApp: member.customerCode === '21' ? { simulationEnabled: true, accounts: [{ channelId: 'channel-21', version: 2, active: true }] } : { simulationEnabled: false, accounts: [] }
    }
  };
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
        const member = list.find(item => item.userId === 777004);
        member.representativeStatus = 'PENDING';
        member.representativeId = '11111111-1111-1111-1111-111111111111';
        member.representativeVersion = 1;
        member.memberType = 'representative';
        member.indicators = { ...member.indicators, representative: true };
        return ctx.json({ id: member.representativeId, status: 'PENDING', telegramUserId: '777004', groups: ['-1201'] });
      },
      // C11U4 (S-15) additive handlers: three-plane access read model, representative grant/revoke, panel-account create.
      'GET /api/groups/-1201/members/777004/access': ctx => ctx.json(memberAccess(list.find(item => item.userId === 777004))),
      'POST /api/groups/-1201/members/777004/representative-access': ctx => {
        if (!ctx.call.approval) {
          return ctx.json({ approvalRequired: true, approval: {
            id: 'ab000000-0000-0000-0000-000000000002',
            action: ctx.body.action === 'grant' ? 'اعطای دسترسی نماینده' : 'لغو دسترسی نماینده',
            command: '/approve SYNTHETIC_ONLY', expires: new Date(Date.now() + 180000).toISOString()
          } }, 403);
        }
        const member = list.find(item => item.userId === 777004);
        assert.equal(ctx.body.representativeId, '11111111-1111-1111-1111-111111111111');
        assert.equal(ctx.body.expectedVersion, member.representativeVersion);
        member.representativeStatus = ctx.body.action === 'grant' ? 'GRANTED' : 'REVOKED';
        member.representativeVersion += 1;
        member.indicators = { ...member.indicators, representative: member.representativeStatus !== 'REVOKED' };
        member.memberType = member.representativeStatus === 'GRANTED' ? 'representative' : (member.indicators.customer ? 'customer' : 'unclassified');
        api.repCalls.push({ header: ctx.call.approval, body: ctx.body });
        return ctx.json({ id: member.representativeId, status: member.representativeStatus, version: member.representativeVersion });
      },
      'POST /api/staff': ctx => {
        if (!ctx.call.approval) {
          return ctx.json({ approvalRequired: true, approval: {
            id: 'ab000000-0000-0000-0000-000000000003', action: 'ایجاد کاربر پنل',
            command: '/approve SYNTHETIC_ONLY', expires: new Date(Date.now() + 180000).toISOString()
          } }, 403);
        }
        api.staffCalls.push({ header: ctx.call.approval, body: ctx.body });
        const member = list.find(item => item.userId === 777004);
        member.memberType = 'staff';
        member.panelAccount = { telegramUserId: ctx.body.telegramUserId, role: 3, active: true, source: 'directory' };
        member.indicators = { ...member.indicators, staff: true, staffActive: true, panelAccount: true };
        return ctx.json({ telegramUserId: ctx.body.telegramUserId, displayName: ctx.body.displayName, role: 3, roleKey: ctx.body.role, active: true, source: 'directory', hasAccessKey: false, keyVersion: 0, keyIssuedAt: null, keyRevokedAt: null, managerCustomers: ctx.body.managerCustomers ?? [], managerGlobalEmergency: false, version: 1, createdAt: '2026-01-15T12:00:00Z', updatedAt: null });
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
  api.repCalls = [];
  api.staffCalls = [];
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

    // ---- C11U4 (S-15): classification tags, three-plane legend/dialog, representative grant/revoke, panel-account create ----
    const legend = owner.locator('.member-legend');
    await legend.waitFor();
    const legendText = await legend.innerText();
    for (const piece of ['دسترسی گروه تلگرام', 'نقش گروهی و اجازهٔ فرستنده؛ فقط در همان گروه متصل اثر دارد.', 'دسترسی پنل وب', 'حساب کاربر پنل با کلید دسترسی ۶۴ کاراکتری؛ نقش و دامنهٔ پنل.', 'دسترسی اپ مشتری', 'حساب شبیه‌سازی‌شدهٔ مشتری؛ جدا از گروه و پنل.', 'عضویت یا مشاهده در گروه هیچ دسترسی ایجاد نمی‌کند؛ هر دسترسی فقط با اقدام صریح مالک و تأیید مستقل در پنل اعطا یا لغو می‌شود.']) {
      assert.ok(legendText.includes(piece), `three-plane legend includes «${piece}»`);
    }
    assert.equal((await rowFor(owner, 'مریم احمدی').locator('td[data-l="نوع عضو"] .tag').first().innerText()).trim(), 'کارمند');
    assert.match(await rowFor(owner, 'مریم احمدی').locator('td[data-l="نوع عضو"] .member-indicators').innerText(), /کارمند فعال \(دایرکتوری\) · نقش پنل: مدیر/);
    assert.equal(await rowFor(owner, 'مریم احمدی').getByRole('button', { name: 'ایجاد/اتصال حساب پنل', exact: true }).count(), 0, 'staff member has no panel-account create action');
    assert.equal((await rowFor(owner, 'حسین کریمی').locator('td[data-l="نوع عضو"] .tag').first().innerText()).trim(), 'مشتری');
    assert.equal((await rowFor(owner, 'سارا محمدی').locator('td[data-l="نوع عضو"] .tag').first().innerText()).trim(), 'نمایندهٔ مشتری');
    assert.equal(await rowFor(owner, 'سارا محمدی').getByRole('button', { name: 'تأیید دسترسی نماینده', exact: true }).count(), 1);

    const grantPrompt = await h.withDialog(owner, 'accept', () => rowFor(owner, 'سارا محمدی').getByRole('button', { name: 'تأیید دسترسی نماینده', exact: true }).click());
    assert.equal(grantPrompt.type, 'prompt');
    assert.ok(grantPrompt.message.includes('اعطای دسترسی نماینده'));
    await owner.getByText('دسترسی نماینده تأیید شد.').waitFor();
    await rowFor(owner, 'سارا محمدی').locator('td[data-l="اتصال مشتری"]').getByText('نماینده: مجاز', { exact: true }).waitFor();
    assert.equal(owner.fixture.repCalls.length, 1);
    assert.equal(owner.fixture.repCalls[0].header, 'ab000000-0000-0000-0000-000000000002');
    assert.deepEqual(owner.fixture.repCalls[0].body, { action: 'grant', representativeId: '11111111-1111-1111-1111-111111111111', expectedVersion: 1 });

    const revokePrompt = await h.withDialog(owner, 'accept', () => rowFor(owner, 'سارا محمدی').getByRole('button', { name: 'لغو دسترسی نماینده', exact: true }).click());
    assert.equal(revokePrompt.type, 'prompt');
    assert.ok(revokePrompt.message.includes('لغو دسترسی نماینده'));
    await owner.getByText('دسترسی نماینده لغو شد.').waitFor();
    await rowFor(owner, 'سارا محمدی').locator('td[data-l="اتصال مشتری"]').getByText('نماینده: لغو شده', { exact: true }).waitFor();
    assert.equal(owner.fixture.repCalls.length, 2);
    assert.deepEqual(owner.fixture.repCalls[1].body, { action: 'revoke', representativeId: '11111111-1111-1111-1111-111111111111', expectedVersion: 2 });
    await rowFor(owner, 'سارا محمدی').getByRole('button', { name: 'ثبت مجدد به‌عنوان نماینده', exact: true }).waitFor();

    await rowFor(owner, 'سارا محمدی').getByRole('button', { name: 'نمایش سه سطح دسترسی', exact: true }).click();
    const accessDialog = owner.getByRole('dialog', { name: 'سه سطح دسترسی عضو', exact: true });
    await accessDialog.waitFor();
    await accessDialog.locator('.member-access-card').first().waitFor();
    const accessText = await accessDialog.innerText();
    for (const piece of ['دسترسی گروه تلگرام', 'دسترسی پنل وب', 'دسترسی اپ مشتری', 'هیچ سطحی از سطح دیگری مجوز نمی‌گیرد.']) assert.ok(accessText.includes(piece), `access dialog includes «${piece}»`);
    assert.match(await accessDialog.locator('.member-access-card[aria-label="دسترسی پنل وب"]').innerText(), /حساب پنل متصل نیست/);
    assert.match(await accessDialog.locator('.member-access-card[aria-label="دسترسی اپ مشتری"]').innerText(), /channel-21/);
    assert.equal(await accessDialog.locator('input, select, textarea, [type=password]').count(), 0, 'three-plane access dialog is read-only (no credential fields)');
    assert.ok(!/[0-9a-f]{64}/i.test(accessText), 'no secret-like value in the access dialog');
    await accessDialog.getByRole('button', { name: 'بستن', exact: true }).click();
    await owner.waitForFunction(() => !document.querySelector('[role=dialog][aria-label="سه سطح دسترسی عضو"]'));

    await rowFor(owner, 'سارا محمدی').getByRole('button', { name: 'ایجاد/اتصال حساب پنل', exact: true }).click();
    const staffDialog = owner.getByRole('dialog', { name: 'ایجاد/اتصال حساب پنل', exact: true });
    await staffDialog.waitFor();
    assert.equal(await staffDialog.locator('input[name=memberStaffTelegramId]').inputValue(), '777004');
    assert.equal(await staffDialog.locator('input[name=memberStaffDisplayName]').inputValue(), 'سارا محمدی');
    assert.equal(await staffDialog.locator('select[name=memberStaffRole]').inputValue(), 'manager');
    assert.deepEqual(await staffDialog.locator('select[name=memberStaffRole] option').allTextContents(), ['مدیر', 'اپراتور', 'حسابدار', 'پشتیبان']);
    await staffDialog.locator('select[name=managerCustomers] option[value="21"]').waitFor({ state: 'attached' });
    await staffDialog.locator('select[name=managerCustomers]').selectOption(['21']);
    const createPrompt = await h.withDialog(owner, 'accept', () => staffDialog.getByRole('button', { name: 'ایجاد کاربر', exact: true }).click());
    assert.equal(createPrompt.type, 'prompt');
    assert.ok(createPrompt.message.includes('ایجاد کاربر پنل'));
    await owner.getByText('حساب پنل ایجاد و به عضو متصل شد. برای صدور کلید دسترسی به «کاربران و دسترسی پنل» بروید.').waitFor();
    assert.equal(owner.fixture.staffCalls.length, 1);
    assert.equal(owner.fixture.staffCalls[0].header, 'ab000000-0000-0000-0000-000000000003');
    assert.deepEqual(owner.fixture.staffCalls[0].body, { telegramUserId: '777004', displayName: 'سارا محمدی', role: 'manager', managerCustomers: ['21'], managerGlobalEmergency: false });
    await rowFor(owner, 'سارا محمدی').locator('td[data-l="نوع عضو"] .tag').filter({ hasText: 'کارمند' }).waitFor();
    assert.equal(await rowFor(owner, 'سارا محمدی').getByRole('button', { name: 'ایجاد/اتصال حساب پنل', exact: true }).count(), 0, 'linked staff member has no panel-account create action');
    assert.match(await rowFor(owner, 'سارا محمدی').locator('td[data-l="نوع عضو"] .member-indicators').innerText(), /کارمند فعال \(دایرکتوری\) · نقش پنل: مدیر/);
    assert.ok(!/[0-9a-f]{64}/i.test(await owner.locator('.member-panel').innerText()), 'no access key or secret rendered in the member panel');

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
    for (const label of ['ثبت عضویت', 'ثبت نقش', 'به‌روزرسانی فهرست مدیران', 'ساخت کد عضویت (/member)', 'ثبت دسترسی فرستنده', 'لغو اتصال', 'ثبت به‌عنوان نماینده', 'اتصال به مشتری…', 'نمایش سه سطح دسترسی', 'ایجاد/اتصال حساب پنل', 'تأیید دسترسی نماینده', 'لغو دسترسی نماینده']) {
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
