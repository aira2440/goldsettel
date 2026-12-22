'use strict';
// 09-customers.cjs — BS-28..BS-34: customer registry list + filters + pagination edges,
// create wizard steps/validation/save, edit + status change via the independent approval
// dialog (accept, pending, cancel), Telegram group tab (link code, discovery, revoke),
// representatives tab, history/audit tabs (filters, pagination, source modal) and the
// partner dossier tabs (drill-down, evidence download, exports).
const assert = require('node:assert/strict');
const h = require('./lib/harness.cjs');
const fixtures = require('./lib/fixtures.cjs');
const controls = require('./lib/controls.cjs');
const manifest = require('./manifest.cjs');

const NAME = '09-customers';
const CUST_ID = '11111111-1111-4111-8111-111111111111';
const APPROVAL_ID = '11111111-2222-4333-8444-555555555555';

async function waitForCall(api, method, path, predicate, label) {
  for (let attempt = 0; attempt < 160; attempt += 1) {
    const found = api.callsFor(method, path).find(call => predicate(call));
    if (found) return found;
    await new Promise(resolve => setTimeout(resolve, 50));
  }
  throw new Error(`timed out waiting for ${method} ${path}${label ? ` (${label})` : ''}`);
}

function listItems() {
  const items = [];
  for (let index = 0; index < 20; index += 1) {
    const code = String(12 + index).padStart(4, '0');
    items.push({
      id: index === 0 ? CUST_ID : `22222222-2222-4222-8222-${String(index).padStart(12, '0')}`,
      kimiaCode: code,
      displayName: index === 0 ? 'مشتری آزمایشی' : `مشتری نمونه ${index + 1}`,
      mobile: `0912000${String(index).padStart(4, '0')}`,
      type: index % 5 === 0 && index > 0 ? 'Organization' : 'Individual',
      status: index === 3 ? 'BLOCKED' : 'ACTIVE',
      groupCount: index === 0 ? 1 : 0,
      representativeCount: index === 0 ? 2 : 0,
      requiresCompletion: index === 4,
      lastActivity: '2026-01-15T14:25:00Z'
    });
  }
  return items;
}

function baseProfile(overrides = {}) {
  return {
    id: CUST_ID, kimiaCode: '0012', firstName: 'مشتری', lastName: 'آزمایشی',
    displayName: 'مشتری آزمایشی', organizationName: '', mobile: '09120000000',
    telegramUserId: '', telegramUsername: '', type: 'Individual', status: 'ACTIVE',
    requiresCompletion: false, kimiaVerification: 'verified', version: 1, ...overrides
  };
}

function historyItems() {
  const items = [];
  for (let index = 1; index <= 21; index += 1) {
    const payment = index % 2 === 1;
    items.push({
      kind: payment ? 'payment' : 'audit',
      id: `rec-${index}`,
      label: payment ? 'تطبیق پرداخت' : 'تغییر پرونده مشتری',
      status: payment ? 'ثبت شد' : 'تأیید شد',
      at: index <= 11 ? '2026-01-15T14:25:00Z' : '2026-01-10T10:00:00Z',
      detail: { amount: '1231', when: '2026-01-15', nested: { inner: 1 }, flag: true, list: ['a', 'b'] },
      note: `سابقهٔ مصنوعی ${index}`
    });
  }
  return items;
}

function dossierRecords() {
  const trade = {
    kind: 'instruction', id: '00123456789012345678', status: 'verified',
    at: '2026-01-15T14:25:00Z', amountIrr: '1231', tracking: 'TRK-001', bank: 'بانک نمونه',
    trackingLabel: 'شماره پیگیری', bankTime: '2026-01-15T10:20:00Z',
    parentId: 'parent-1', refA: 'ref-A', refB: 'ref-B',
    evidenceId: 'ev-1', evidenceRevision: 3, deliveryId: 'del-1', evidenceUrl: '/api/file/ev-1'
  };
  const receipt = {
    kind: 'receipt', id: 'ev-1', status: 'stored', at: '2026-01-15T14:25:00Z',
    evidenceRevision: 3, evidenceUrl: '/api/file/ev-1'
  };
  const delivery = { kind: 'summary', id: 'del-1', status: 'sent', at: '2026-01-15T14:30:00Z' };
  const discrepancy = {
    kind: 'correction', id: 'corr-1', status: 'unknown', at: '2026-01-15T15:00:00Z',
    amountState: 'unrecorded', bankStatus: 'pending', collectionStatus: 'reported_unpaid',
    followUp: true, parentId: 'pay-1'
  };
  return { trade, receipt, delivery, discrepancy };
}

function createCustomersApi(options = {}) {
  const allItems = listItems();
  const records = options.records ?? dossierRecords();
  const history = historyItems();
  const config = {
    customers: { items: allItems, total: allItems.length, page: 1, pageSize: 15 },
    customerProfile: baseProfile(),
    customerGroups: options.customerGroups ?? [],
    representatives: options.representatives ?? [],
    history: { items: history.slice(0, 20), total: history.length, page: 1, pageSize: 20 },
    dossier: { items: [records.trade], total: 21, page: 1, pageSize: 20, exportsEnabled: true },
    ...(options.config || {})
  };
  const state = {
    statusAttempts: [],
    failNextApproved: true,
    cancelled: 0,
    discoveries: 0,
    groups: config.customerGroups,
    reps: config.representatives,
    createdPosts: []
  };

  const api = fixtures.createApi({
    state: {},
    config: { role: 'owner', ...config },
    handlers: {
      'GET /api/customers': ctx => {
        const { search = '', status = '', type = '', page = '1', pageSize = '15', group = '', tracking = '' } = ctx.query;
        let items = allItems.filter(item => {
          if (search && !`${item.kimiaCode} ${item.displayName} ${item.mobile}`.includes(search)) return false;
          if (status && item.status !== status) return false;
          if (type && item.type !== type) return false;
          if (group && item.kimiaCode !== group && !`${item.displayName}`.includes(group)) return false;
          if (tracking && (`${item.kimiaCode}${item.id}`) !== tracking && !tracking.startsWith(item.kimiaCode)) return false;
          return true;
        });
        const current = Number(page);
        const size = Number(pageSize);
        return ctx.json({
          items: items.slice((current - 1) * size, current * size),
          total: items.length, page: current, pageSize: size
        });
      },
      [`POST /api/customers`]: ctx => {
        state.createdPosts.push(ctx.body);
        const created = {
          ...baseProfile(), id: CUST_ID, kimiaCode: ctx.body.kimiaCode, firstName: ctx.body.firstName,
          lastName: ctx.body.lastName, displayName: ctx.body.displayName, organizationName: ctx.body.organizationName,
          mobile: ctx.body.mobile, telegramUserId: ctx.body.telegramUserId, telegramUsername: ctx.body.telegramUsername,
          type: ctx.body.type, status: 'ACTIVE', kimiaVerification: 'unavailable', version: 1
        };
        api.config.customerProfile = created;
        return ctx.json(created);
      },
      [`PUT /api/customers/${CUST_ID}`]: ctx => {
        const updated = { ...api.config.customerProfile, ...ctx.body, version: api.config.customerProfile.version + 1 };
        delete updated.key;
        delete updated.expectedVersion;
        api.config.customerProfile = updated;
        return ctx.json(updated);
      },
      [`GET /api/customers/${CUST_ID}/history`]: ctx => {
        const { kind = '', status = '', from = '', to = '', recordId = '', page = '1', pageSize = '20' } = ctx.query;
        let items = history.slice();
        if (recordId) items = items.filter(item => item.id === recordId);
        if (kind) items = items.filter(item => item.kind === kind);
        if (status) items = items.filter(item => item.label.includes(status) || item.status.includes(status));
        if (from) items = items.filter(item => item.at.slice(0, 10) >= from);
        if (to) items = items.filter(item => item.at.slice(0, 10) <= to);
        const current = Number(page);
        const size = Number(pageSize);
        return ctx.json({
          items: items.slice((current - 1) * size, current * size),
          total: items.length, page: current, pageSize: size
        });
      },
      [`POST /api/customers/${CUST_ID}/status`]: ctx => {
        state.statusAttempts.push({ body: ctx.body, approval: ctx.call.approval });
        if (!ctx.call.approval) {
          return ctx.json({
            approvalRequired: true,
            approval: {
              id: APPROVAL_ID, action: 'تغییر وضعیت مشتری', command: '/approve SYNTHETIC_TEST_ONLY',
              expires: new Date(Date.now() + 180000).toISOString()
            }
          }, 403);
        }
        if (state.failNextApproved) {
          state.failNextApproved = false;
          return ctx.json({ error: 'در انتظار تأیید' }, 403);
        }
        const updated = {
          ...api.config.customerProfile, status: ctx.body.status,
          version: api.config.customerProfile.version + 1
        };
        api.config.customerProfile = updated;
        return ctx.json(updated);
      },
      [`POST /api/customers/${CUST_ID}/approval/${APPROVAL_ID}/cancel`]: ctx => {
        state.cancelled += 1;
        return ctx.empty(204);
      },
      [`POST /api/customers/${CUST_ID}/groups/link`]: ctx => ctx.json({ code: 'LINK-42', expiresIn: 300 }),
      [`POST /api/customers/${CUST_ID}/groups/revoke`]: ctx => {
        const group = api.config.customerGroups.find(item => item.chatId === ctx.body.chatId);
        if (group) group.revokedAt = '2026-01-15T15:00:00Z';
        return ctx.json({ revoked: true });
      },
      [`POST /api/customers/${CUST_ID}/groups/discovery`]: ctx => {
        state.discoveries += 1;
        return ctx.json({
          id: `disc-${state.discoveries}`, state: 'pending', command: `/discover-${state.discoveries}`,
          expires: '2026-01-15T15:00:00Z', title: null, maskedChatId: null
        });
      },
      [`GET /api/customers/${CUST_ID}/groups/discovery/disc-1`]: ctx => ctx.json({
        id: 'disc-1', state: 'observed', command: null, expires: '2026-01-15T15:00:00Z',
        title: 'گروه یافت‌شده', maskedChatId: '-12••'
      }),
      [`GET /api/customers/${CUST_ID}/groups/discovery/disc-2`]: ctx => ctx.json({
        id: 'disc-2', state: 'expired', command: null, expires: '2026-01-15T15:00:00Z',
        title: null, maskedChatId: null
      }),
      [`POST /api/customers/${CUST_ID}/groups/discovery/disc-1/confirm`]: ctx => ctx.empty(204),
      [`POST /api/customers/${CUST_ID}/representatives`]: ctx => {
        const created = {
          id: 'rep-new', fullName: ctx.body.fullName, mobile: ctx.body.mobile,
          telegramUserId: ctx.body.telegramUserId, status: 'PENDING', groups: ctx.body.groups, version: 1
        };
        api.config.representatives = [...api.config.representatives, created];
        return ctx.json(created);
      },
      [`POST /api/customers/${CUST_ID}/representatives/rep-1/grant`]: ctx => {
        const rep = api.config.representatives.find(item => item.id === 'rep-1');
        rep.status = 'GRANTED';
        rep.version += 1;
        return ctx.json(rep);
      },
      [`POST /api/customers/${CUST_ID}/representatives/rep-2/revoke`]: ctx => {
        const rep = api.config.representatives.find(item => item.id === 'rep-2');
        rep.status = 'REVOKED';
        rep.version += 1;
        return ctx.json(rep);
      },
      [`GET /api/customers/${CUST_ID}/dossier`]: ctx => {
        const { section = '', recordId = '', page = '1', pageSize = '20' } = ctx.query;
        if (recordId) {
          const target = [records.receipt, records.delivery, records.trade].find(item => item.id === recordId);
          return ctx.json({ items: target ? [target] : [], total: target ? 1 : 0, page: 1, pageSize: 1, exportsEnabled: true });
        }
        let items = [records.trade];
        if (section === 'receipts') items = [records.trade, records.receipt];
        else if (section === 'discrepancies') items = [records.discrepancy];
        else if (section === 'delivery') items = [];
        const current = Number(page);
        const size = Number(pageSize);
        return ctx.json({
          items: items.slice((current - 1) * size, current * size),
          total: section === 'trades' ? 21 : items.length, page: current, pageSize: size, exportsEnabled: true
        });
      },
      ...(options.handlers || {})
    }
  });
  api.stateHelpers = state;
  return api;
}

async function openCustomers(page) {
  await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
  await page.locator('.rail-nav .rail-link').filter({ hasText: 'مدیریت مشتریان' }).click();
  await page.getByRole('heading', { name: 'مدیریت مشتریان', exact: true }).waitFor();
}

async function openFirstCustomer(page) {
  await openCustomers(page);
  await page.getByRole('button', { name: 'مشاهده جزئیات', exact: true }).first().click();
  await page.getByText('پروفایل محلی ثبت شده', { exact: true }).waitFor();
}

async function openCustomerTab(page, tabName) {
  await page.getByRole('tab', { name: tabName, exact: true }).click();
}

(async () => {
  const result = h.createResult(NAME);
  const staticServer = await h.startStatic();
  const browser = await h.launch();
  try {
    await result.test('customers-list-and-pagination', async () => {
      const api = createCustomersApi();
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await openCustomers(page);
      await page.getByText('مشتری آزمایشی', { exact: true }).first().waitFor();
      await page.getByText('صفحه 1 · 20 مشتری', { exact: true }).waitFor();

      result.screen('shell:owner', 'customers:list', 'customers:list-head');
      await controls.crawlScreen(page, ['shell:owner', 'customers:list', 'customers:list-head'], manifest, { record: result.record });
      assert.equal(await page.locator('.cm-filters button, .cm table tbody tr').count() > 0, true);

      // Pagination edges on page 1.
      const prev = page.getByRole('button', { name: 'قبلی', exact: true });
      const next = page.getByRole('button', { name: 'بعدی', exact: true });
      assert.equal(await prev.isDisabled(), true, 'previous disabled on page 1');
      assert.equal(await next.isDisabled(), false, 'next enabled on page 1');
      await next.click();
      await waitForCall(api, 'GET', '/api/customers', call => call.query.page === '2');
      await page.getByText('صفحه 2 · 20 مشتری', { exact: true }).waitFor();
      await page.getByText('مشتری نمونه 20', { exact: true }).waitFor();
      assert.equal(await prev.isDisabled(), false, 'previous enabled on page 2');
      assert.equal(await next.isDisabled(), true, 'next disabled on last page');
      await prev.click();
      await waitForCall(api, 'GET', '/api/customers', call => call.query.page === '1' && call.query.search === '');
      await page.getByText('مشتری آزمایشی', { exact: true }).first().waitFor();

      // Filters map onto the query string (debounced) and an empty result shows the empty text.
      await page.getByLabel('جستجو', { exact: true }).fill('ناموجود');
      await waitForCall(api, 'GET', '/api/customers', call => call.query.search === 'ناموجود' && call.query.page === '1');
      await page.getByText('مشتری یافت نشد.', { exact: true }).waitFor();
      await page.getByLabel('جستجو', { exact: true }).fill('');
      await page.getByLabel('گروه', { exact: true }).fill('گروه نمونه');
      await waitForCall(api, 'GET', '/api/customers', call => call.query.group === 'گروه نمونه');
      await page.getByLabel('کد پیگیری', { exact: true }).fill('0012');
      await waitForCall(api, 'GET', '/api/customers', call => call.query.tracking === '0012');
      await page.locator('main select').nth(0).selectOption('BLOCKED');
      await waitForCall(api, 'GET', '/api/customers', call => call.query.status === 'BLOCKED');
      await page.locator('main select').nth(1).selectOption('Organization');
      const last = await waitForCall(api, 'GET', '/api/customers', call => call.query.type === 'Organization');
      assert.equal(last.query.pageSize, '15');
      assert.equal(last.query.status, 'BLOCKED');
      assert.equal(last.query.group, 'گروه نمونه');
      assert.equal(last.query.tracking, '0012');

      // "ویرایش" and "اتصال گروه تلگرام" row actions open edit and group tabs directly.
      await page.getByLabel('جستجو', { exact: true }).fill('');
      await page.locator('main select').nth(0).selectOption('');
      await page.locator('main select').nth(1).selectOption('');
      await page.getByLabel('گروه', { exact: true }).fill('');
      await page.getByLabel('کد پیگیری', { exact: true }).fill('');
      await page.getByRole('button', { name: 'ویرایش', exact: true }).first().click();
      await page.getByRole('heading', { name: 'ویرایش مشتری', exact: true }).waitFor();
      await page.getByRole('button', { name: 'بازگشت به فهرست', exact: true }).click();
      await page.getByRole('heading', { name: 'مدیریت مشتریان', exact: true }).waitFor();
      await page.getByRole('button', { name: 'تغییر وضعیت', exact: true }).first().click();
      await page.getByRole('heading', { name: 'مشتری آزمایشی', exact: true }).waitFor();
      await page.getByRole('button', { name: 'بازگشت به فهرست', exact: true }).click();
      await page.getByRole('button', { name: 'اتصال گروه تلگرام', exact: true }).first().click();
      await page.getByRole('tab', { name: 'گروه‌های تلگرام', exact: true }).waitFor();

      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-28');
    });

    await result.test('customer-create-wizard', async () => {
      const api = createCustomersApi();
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await openCustomers(page);
      await page.getByRole('button', { name: 'ثبت مشتری جدید', exact: true }).click();
      await page.getByRole('heading', { name: 'ثبت مشتری جدید', exact: true }).waitFor();

      // Step 0 validation.
      result.screen('shell:owner', 'customers:mode-head', 'customers:create-tabs', 'customers:create-step0');
      await controls.crawlScreen(page, ['shell:owner', 'customers:mode-head', 'customers:create-tabs', 'customers:create-step0'], manifest, { record: result.record });
      await page.getByRole('button', { name: 'مرحله بعد', exact: true }).click();
      await page.getByRole('alert').filter({ hasText: 'کد کیمیا و نام کامل مشتری یا سازمان را وارد کنید.' }).waitFor();
      await page.getByLabel('کد کیمیا', { exact: true }).fill('00077');
      await page.getByLabel('نام', { exact: true }).fill('مشتری');
      await page.getByLabel('نام خانوادگی', { exact: true }).fill('آزمایشی');
      await page.getByLabel('نام نمایشی', { exact: true }).fill('مشتری آزمایشی نمایشی');
      // The Organization type switches the name fields; verify and switch back.
      await page.locator('select').first().selectOption('Organization');
      await page.getByLabel('نام سازمان', { exact: true }).waitFor();
      await page.locator('select').first().selectOption('Individual');
      await page.getByRole('button', { name: 'مرحله بعد', exact: true }).click();

      // Step 1 validation.
      result.screen('customers:create-step1');
      await controls.crawlScreen(page, ['shell:owner', 'customers:mode-head', 'customers:create-tabs', 'customers:create-step1'], manifest, { record: result.record });
      await page.getByRole('button', { name: 'مرحله بعد', exact: true }).click();
      await page.getByRole('alert').filter({ hasText: 'شماره موبایل را وارد کنید.' }).waitFor();
      await page.getByLabel('موبایل اصلی', { exact: true }).fill('09123456789');
      await page.getByLabel('شناسه عددی تلگرام مشتری', { exact: true }).fill('9009001');
      await page.getByRole('button', { name: 'مرحله بعد', exact: true }).click();

      // Step 2: tab navigation back and forward.
      result.screen('customers:create-step2');
      await controls.crawlScreen(page, ['shell:owner', 'customers:mode-head', 'customers:create-tabs', 'customers:create-step2'], manifest, { record: result.record });
      await page.getByRole('tab', { name: 'اطلاعات پایه', exact: true }).click();
      await page.getByLabel('کد کیمیا', { exact: true }).waitFor();
      await page.getByRole('button', { name: 'مرحله بعد', exact: true }).click();
      await page.getByRole('button', { name: 'مرحله بعد', exact: true }).click();
      await page.getByRole('button', { name: 'مرحله قبل', exact: true }).click();
      await page.getByLabel('موبایل اصلی', { exact: true }).waitFor();
      await page.getByRole('button', { name: 'مرحله بعد', exact: true }).click();

      // Save without Telegram from step 2.
      await page.getByRole('button', { name: 'ذخیره پروفایل بدون تلگرام', exact: true }).click();
      await page.getByText('پروفایل مشتری ذخیره شد. اتصال گروه و نمایندگان اختیاری هستند.', { exact: true }).waitFor();
      const first = api.stateHelpers.createdPosts[0];
      assert.equal(api.stateHelpers.createdPosts.length, 1);
      assert.equal(first.kimiaCode, '00077');
      assert.equal(first.firstName, 'مشتری');
      assert.equal(first.lastName, 'آزمایشی');
      assert.equal(first.displayName, 'مشتری آزمایشی نمایشی');
      assert.equal(first.mobile, '09123456789');
      assert.equal(first.telegramUserId, '9009001');
      assert.equal(first.type, 'Individual');
      assert.equal(first.expectedVersion, null);
      assert.match(first.key, /^[0-9a-f-]{36}$/);
      await page.getByText('مشتری آزمایشی نمایشی', { exact: true }).first().waitFor();
      await page.getByRole('tab', { name: 'اطلاعات مشتری', exact: true }).waitFor();

      // Second wizard completes via step 4 "ذخیره پروفایل".
      await page.getByRole('button', { name: 'بازگشت به فهرست', exact: true }).click();
      await page.getByRole('button', { name: 'ثبت مشتری جدید', exact: true }).click();
      await page.getByLabel('کد کیمیا', { exact: true }).fill('00078');
      await page.getByLabel('نام', { exact: true }).fill('دوم');
      await page.getByLabel('نام خانوادگی', { exact: true }).fill('نمونه');
      await page.getByRole('button', { name: 'مرحله بعد', exact: true }).click();
      await page.getByLabel('موبایل اصلی', { exact: true }).fill('09120000002');
      await page.getByLabel('نام کاربری تلگرام (اختیاری)', { exact: true }).fill('synthetic_user');
      await page.getByRole('button', { name: 'مرحله بعد', exact: true }).click();
      await page.getByRole('button', { name: 'مرحله بعد', exact: true }).click();
      result.screen('customers:create-step3');
      await controls.crawlScreen(page, ['shell:owner', 'customers:mode-head', 'customers:create-tabs', 'customers:create-step3'], manifest, { record: result.record });
      await page.getByRole('button', { name: 'مرحله بعد', exact: true }).click();
      result.screen('customers:create-step4');
      await controls.crawlScreen(page, ['shell:owner', 'customers:mode-head', 'customers:create-tabs', 'customers:create-step4'], manifest, { record: result.record });
      await page.getByText('اتصال گروه و نمایندگان: تکمیل نشده', { exact: true }).waitFor();
      await page.getByRole('button', { name: 'ذخیره پروفایل', exact: true }).click();
      await page.getByText('پروفایل مشتری ذخیره شد. اتصال گروه و نمایندگان اختیاری هستند.', { exact: true }).waitFor();
      assert.equal(api.stateHelpers.createdPosts.length, 2);
      assert.equal(api.stateHelpers.createdPosts[1].kimiaCode, '00078');
      assert.equal(api.stateHelpers.createdPosts[1].telegramUsername, 'synthetic_user');

      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-29');
    });

    await result.test('customer-edit-and-status', async () => {
      const api = createCustomersApi();
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await page.context().grantPermissions(['clipboard-read', 'clipboard-write'], { origin: staticServer.url });
      await openFirstCustomer(page);

      // Details tab 0 controls.
      result.screen('shell:owner', 'customers:mode-head', 'customers:detail-tabs', 'customers:detail-tab0');
      await controls.crawlScreen(page, ['shell:owner', 'customers:mode-head', 'customers:detail-tabs', 'customers:detail-tab0'], manifest, { record: result.record });
      await page.getByText('کد کیمیا: 0012', { exact: false }).waitFor();

      // Edit profile.
      await page.getByRole('button', { name: 'ویرایش اطلاعات', exact: true }).click();
      await page.getByRole('heading', { name: 'ویرایش مشتری', exact: true }).waitFor();
      result.screen('customers:edit');
      await controls.crawlScreen(page, ['shell:owner', 'customers:mode-head', 'customers:edit'], manifest, { record: result.record });
      assert.equal(await page.getByLabel('کد کیمیا', { exact: true }).isDisabled(), true, 'kimia code is immutable in edit');
      await page.getByLabel('نام نمایشی', { exact: true }).fill('مشتری ویرایش‌شده');
      await page.getByLabel('شناسه عددی تلگرام مشتری', { exact: true }).fill('9009002');
      await page.getByRole('button', { name: 'ذخیره پروفایل', exact: true }).click();
      await page.getByText('مشتری ویرایش‌شده', { exact: true }).first().waitFor();
      const put = api.lastCall('PUT', `/api/customers/${CUST_ID}`);
      assert.equal(put.body.displayName, 'مشتری ویرایش‌شده');
      assert.equal(put.body.telegramUserId, '9009002');
      assert.equal(put.body.expectedVersion, 1);
      assert.equal(put.body.key, null);

      // Sensitive status change: approval dialog → copy command → pending retry → applied.
      await page.getByRole('tab', { name: 'اطلاعات مشتری', exact: true }).click();
      await page.locator('select[name=status]').selectOption('INACTIVE');
      await page.locator('input[name=reason]').fill('دلیل آزمایشی');
      await page.getByRole('button', { name: 'ثبت تغییر وضعیت', exact: true }).click();
      const dialog = page.getByRole('dialog', { name: 'تأیید مستقل عملیات', exact: true });
      await dialog.waitFor();
      await dialog.getByText('تغییر وضعیت مشتری · مشتری ویرایش‌شده', { exact: true }).waitFor();
      await dialog.getByText('وضعیت جدید: غیرفعال', { exact: true }).waitFor();
      await dialog.getByText('/approve SYNTHETIC_TEST_ONLY', { exact: true }).waitFor();
      result.screen('customers:dialog-approval');
      await controls.crawlScreen(page, ['shell:owner', 'customers:mode-head', 'customers:detail-tabs', 'customers:detail-tab0', 'customers:dialog-approval'], manifest, { record: result.record });
      await dialog.getByRole('button', { name: 'کپی فرمان تأیید', exact: true }).click();
      await page.getByText('فرمان کپی شد.', { exact: true }).waitFor();
      assert.equal(await page.evaluate(() => navigator.clipboard.readText()), '/approve SYNTHETIC_TEST_ONLY');
      await dialog.getByRole('button', { name: 'تأیید کردم؛ ادامه عملیات', exact: true }).click();
      await dialog.getByText('تأیید هنوز دریافت نشده یا درخواست تغییر کرده است.', { exact: false }).waitFor();
      await dialog.getByRole('button', { name: 'تأیید کردم؛ ادامه عملیات', exact: true }).click();
      await page.getByText('وضعیت به‌روز شد.', { exact: true }).waitFor();
      await page.getByText('غیرفعال', { exact: true }).first().waitFor();
      await page.getByRole('button', { name: 'مشاهده موارد نیازمند بررسی', exact: true }).waitFor();
      result.screen('customers:detail-inactive');
      await controls.crawlScreen(page, ['shell:owner', 'customers:mode-head', 'customers:detail-tabs', 'customers:detail-tab0', 'customers:detail-inactive'], manifest, { record: result.record });
      const attempts = api.stateHelpers.statusAttempts;
      assert.equal(attempts.length, 3);
      assert.deepEqual(attempts.map(item => item.approval), [null, APPROVAL_ID, APPROVAL_ID]);
      assert.equal(attempts[0].body.status, 'INACTIVE');
      assert.equal(attempts[0].body.reason, 'دلیل آزمایشی');
      assert.equal(attempts[0].body.expectedVersion, 2);
      assert.equal(attempts[1].body.status, 'INACTIVE');
      assert.equal(attempts[2].body.reason, 'دلیل آزمایشی');

      // Inactive profile exposes the review-items shortcut which opens history with kind=hold.
      await page.getByRole('button', { name: 'مشاهده موارد نیازمند بررسی', exact: true }).click();
      await waitForCall(api, 'GET', `/api/customers/${CUST_ID}/history`, call => call.query.kind === 'hold');
      await page.getByRole('tab', { name: 'تاریخچه عملیات', exact: true }).waitFor();

      // Cancel path of the approval dialog.
      await page.getByRole('tab', { name: 'اطلاعات مشتری', exact: true }).click();
      await page.locator('select[name=status]').selectOption('ACTIVE');
      await page.locator('input[name=reason]').fill('');
      await page.getByRole('button', { name: 'ثبت تغییر وضعیت', exact: true }).click();
      const cancelDialog = page.getByRole('dialog', { name: 'تأیید مستقل عملیات', exact: true });
      await cancelDialog.waitFor();
      await cancelDialog.getByRole('button', { name: 'انصراف', exact: true }).click();
      await page.getByText('درخواست لغو شد.', { exact: true }).waitFor();
      assert.equal(api.stateHelpers.cancelled, 1);
      assert.equal(api.stateHelpers.statusAttempts.length, 4);
      assert.equal(api.stateHelpers.statusAttempts[3].approval, null);

      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-30');
    });

    await result.test('customer-groups-tab', async () => {
      const api = createCustomersApi({
        customerGroups: [{
          chatId: '-1201', title: 'گروه مشتری', version: 2, validFrom: '2026-01-01T00:00:00Z', revokedAt: null
        }]
      });
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await page.context().grantPermissions(['clipboard-read', 'clipboard-write'], { origin: staticServer.url });
      await openFirstCustomer(page);
      await openCustomerTab(page, 'گروه‌های تلگرام');
      await page.getByText('گروه مشتری', { exact: true }).waitFor();

      result.screen('customers:tab-groups');
      await controls.crawlScreen(page, ['shell:owner', 'customers:mode-head', 'customers:detail-tabs', 'customers:tab-groups'], manifest, { record: result.record });

      // Manual link code.
      await page.getByLabel('شناسه عددی گروه', { exact: true }).fill('-5342202');
      await page.getByRole('button', { name: 'ساخت کد اتصال', exact: true }).click();
      await page.getByText('/bind LINK-42', { exact: true }).waitFor();
      assert.deepEqual(api.lastCall('POST', `/api/customers/${CUST_ID}/groups/link`).body, { chatId: '-5342202' });
      await page.getByText('کد اتصال در گفت‌وگوی خصوصی مالک قابل استفاده است.', { exact: true }).waitFor();
      await page.getByRole('button', { name: 'کپی فرمان', exact: true }).click();
      await page.getByText('فرمان کپی شد.', { exact: true }).waitFor();
      assert.equal(await page.evaluate(() => navigator.clipboard.readText()), '/bind LINK-42');

      // Telegram discovery: pending → observed → confirm.
      await page.getByRole('button', { name: 'اتصال گروه جدید', exact: true }).click();
      await page.getByText('/discover-1', { exact: true }).waitFor();
      await page.getByText('گروه یافت‌شده', { exact: false }).first().waitFor({ timeout: 10000 });
      await page.getByRole('button', { name: 'کپی فرمان شناسایی', exact: true }).click();
      result.screen('customers:tab-groups-actions');
      await controls.crawlScreen(page, ['shell:owner', 'customers:mode-head', 'customers:detail-tabs', 'customers:tab-groups', 'customers:tab-groups-actions'], manifest, { record: result.record });
      await page.getByRole('button', { name: 'تأیید اتصال گروه', exact: true }).click();
      await page.getByText('گروه تأیید و متصل شد.', { exact: true }).waitFor();
      assert.equal(api.callsFor('POST', `/api/customers/${CUST_ID}/groups/discovery/disc-1/confirm`).length, 1);

      // Expired discovery code.
      await page.getByRole('button', { name: 'اتصال گروه جدید', exact: true }).click();
      await page.getByText('/discover-2', { exact: true }).waitFor();
      await page.getByText('کد منقضی شد؛ دوباره شروع کنید.', { exact: true }).waitFor({ timeout: 10000 });
      assert.equal(await page.getByRole('button', { name: 'تأیید اتصال گروه', exact: true }).count(), 0);

      // Revoke the existing group binding.
      await page.getByRole('button', { name: 'لغو اتصال', exact: true }).click();
      await page.getByText('اتصال لغو شد.', { exact: true }).waitFor();
      const revoke = api.lastCall('POST', `/api/customers/${CUST_ID}/groups/revoke`);
      assert.deepEqual(revoke.body, { chatId: '-1201', expectedVersion: 2 });
      await page.getByRole('button', { name: 'لغو اتصال', exact: true }).waitFor({ state: 'hidden' });

      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-31');
    });

    await result.test('customer-representatives-tab', async () => {
      const api = createCustomersApi({
        customerGroups: [{ chatId: '-1201', title: 'گروه مشتری', version: 2, validFrom: '2026-01-01T00:00:00Z', revokedAt: null }],
        representatives: [
          { id: 'rep-1', fullName: 'نماینده اول', mobile: '09120000001', telegramUserId: '7001', status: 'PENDING', groups: ['-1201'], version: 1 },
          { id: 'rep-2', fullName: 'نماینده دوم', mobile: '09120000002', telegramUserId: '7002', status: 'GRANTED', groups: ['-1201'], version: 1 },
          { id: 'rep-3', fullName: 'نماینده سوم', mobile: '09120000003', telegramUserId: '7003', status: 'REVOKED', groups: ['-1201'], version: 2 }
        ]
      });
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await openFirstCustomer(page);
      await openCustomerTab(page, 'نمایندگان مجاز');
      await page.getByText('نماینده اول', { exact: true }).waitFor();

      result.screen('customers:tab-reps');
      await controls.crawlScreen(page, ['shell:owner', 'customers:mode-head', 'customers:detail-tabs', 'customers:tab-reps'], manifest, { record: result.record });

      // Register a new representative.
      await page.getByLabel('نام کامل', { exact: true }).fill('نماینده تازه');
      await page.getByLabel('موبایل', { exact: true }).fill('09120000004');
      await page.getByLabel('شناسه عددی تلگرام', { exact: true }).fill('7004');
      await page.locator('select[name=groups]').selectOption(['-1201']);
      await page.getByRole('button', { name: 'ثبت نماینده', exact: true }).click();
      await page.getByText('نماینده ثبت شد؛ دسترسی نیازمند تأیید مستقل است.', { exact: true }).waitFor();
      const register = api.lastCall('POST', `/api/customers/${CUST_ID}/representatives`);
      assert.deepEqual(register.body, { fullName: 'نماینده تازه', mobile: '09120000004', telegramUserId: '7004', groups: ['-1201'] });
      await page.getByText('نماینده تازه', { exact: true }).waitFor();

      // Grant pending rep-1, revoke granted rep-2.
      await page.getByRole('row').filter({ hasText: 'نماینده اول' }).getByRole('button', { name: 'تأیید دسترسی', exact: true }).click();
      await page.getByText('دسترسی نماینده تأیید شد.', { exact: true }).waitFor();
      const grant = api.lastCall('POST', `/api/customers/${CUST_ID}/representatives/rep-1/grant`);
      assert.deepEqual(grant.body, { expectedVersion: 1 });
      await page.getByRole('row').filter({ hasText: 'نماینده دوم' }).getByRole('button', { name: 'لغو دسترسی', exact: true }).click();
      await page.getByText('دسترسی نماینده لغو شد.', { exact: true }).waitFor();
      const revoke = api.lastCall('POST', `/api/customers/${CUST_ID}/representatives/rep-2/revoke`);
      assert.deepEqual(revoke.body, { expectedVersion: 1 });
      await page.getByRole('row').filter({ hasText: 'نماینده دوم' }).getByText('لغو شده', { exact: true }).waitFor();

      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-32');
    });

    await result.test('customer-history-tab', async () => {
      const api = createCustomersApi();
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await openFirstCustomer(page);
      await openCustomerTab(page, 'تاریخچه عملیات');
      await page.getByText('21 سابقه', { exact: true }).waitFor();

      result.screen('customers:tab-history');
      await controls.crawlScreen(page, ['shell:owner', 'customers:mode-head', 'customers:detail-tabs', 'customers:tab-history'], manifest, { record: result.record });

      // Pagination edges (20 of 21 on page 1).
      const prev = page.getByRole('button', { name: 'قبلی', exact: true });
      const next = page.getByRole('button', { name: 'بعدی', exact: true });
      assert.equal(await prev.isDisabled(), true);
      assert.equal(await next.isDisabled(), false);
      await next.click();
      await waitForCall(api, 'GET', `/api/customers/${CUST_ID}/history`, call => call.query.page === '2' && call.query.pageSize === '20');
      await page.waitForTimeout(150);
      assert.equal(await prev.isDisabled(), false);
      assert.equal(await next.isDisabled(), true);
      await prev.click();
      await waitForCall(api, 'GET', `/api/customers/${CUST_ID}/history`, call => call.query.page === '1');

      // Filters: kind, status text and Persian date range map to query parameters.
      await page.locator('main select').first().selectOption('payment');
      await waitForCall(api, 'GET', `/api/customers/${CUST_ID}/history`, call => call.query.kind === 'payment' && call.query.page === '1');
      await page.getByLabel('وضعیت', { exact: true }).fill('ثبت شد');
      await waitForCall(api, 'GET', `/api/customers/${CUST_ID}/history`, call => call.query.status === 'ثبت شد');
      await page.getByLabel('از تاریخ', { exact: true }).fill('۱۴۰۴/۱۰/۲۵');
      const fromCall = await waitForCall(api, 'GET', `/api/customers/${CUST_ID}/history`, call => call.query.from === '2026-01-15');
      await page.getByLabel('تا تاریخ', { exact: true }).fill('۱۴۰۴/۱۰/۲۶');
      const toCall = await waitForCall(api, 'GET', `/api/customers/${CUST_ID}/history`, call => call.query.to === '2026-01-16');
      assert.equal(toCall.query.from, '2026-01-15');
      assert.equal(toCall.query.kind, 'payment');
      assert.equal(toCall.query.status, 'ثبت شد');
      assert.equal(fromCall.query.from, '2026-01-15');
      await page.getByText('مشاهده سابقه', { exact: true }).first().waitFor();

      // Source record modal (open the row details first).
      await page.getByText('مشاهده سابقه', { exact: true }).first().click();
      await page.getByRole('button', { name: 'خواندن مجدد سابقه منبع', exact: true }).first().click();
      const modal = page.getByRole('dialog', { name: 'سابقه منبع', exact: true });
      await modal.waitFor();
      await modal.getByRole('heading', { name: 'تطبیق پرداخت', exact: true }).waitFor();
      await modal.getByText('rec-1', { exact: true }).waitFor();
      const readCall = api.callsFor('GET', `/api/customers/${CUST_ID}/history`).find(call => call.query.recordId === 'rec-1');
      assert.equal(readCall.query.kind, 'payment');
      assert.equal(readCall.query.pageSize, '1');
      result.screen('customers:dialog-source');
      await controls.crawlScreen(page, ['shell:owner', 'customers:mode-head', 'customers:detail-tabs', 'customers:tab-history', 'customers:dialog-source'], manifest, { record: result.record });
      await modal.getByRole('button', { name: 'بستن', exact: true }).click();
      await modal.waitFor({ state: 'hidden' });

      // Clear the operational filters, then open the audit tab (date filters only, kind=audit).
      await page.getByLabel('وضعیت', { exact: true }).fill('');
      await page.getByLabel('از تاریخ', { exact: true }).fill('');
      await page.getByLabel('تا تاریخ', { exact: true }).fill('');
      await waitForCall(api, 'GET', `/api/customers/${CUST_ID}/history`, call => call.query.page === '1' && call.query.status === '' && call.query.from === undefined && call.query.to === undefined);
      await page.getByRole('tab', { name: 'سوابق تغییرات', exact: true }).click();
      await waitForCall(api, 'GET', `/api/customers/${CUST_ID}/history`, call => call.query.kind === 'audit');
      await page.getByText('تغییر پرونده مشتری', { exact: true }).first().waitFor();
      assert.equal(await page.locator('main select').count(), 0, 'audit tab has no kind select');
      result.screen('customers:tab-audit');
      await controls.crawlScreen(page, ['shell:owner', 'customers:mode-head', 'customers:detail-tabs', 'customers:tab-audit'], manifest, { record: result.record });

      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-33');
    });

    await result.test('customer-dossier-tabs', async () => {
      const api = createCustomersApi({
        customerGroups: [{ chatId: '-1201', title: 'گروه مشتری', version: 2, validFrom: '2026-01-01T00:00:00Z', revokedAt: null }]
      });
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await openFirstCustomer(page);
      await openCustomerTab(page, 'تراکنش‌ها');
      await page.getByText('00123456789012345678', { exact: true }).waitFor();

      result.screen('customers:dossier');
      await controls.crawlScreen(page, ['shell:owner', 'customers:mode-head', 'customers:detail-tabs', 'customers:dossier'], manifest, { record: result.record });
      assert.equal(await page.getByRole('button', { name: 'قبلی', exact: true }).isDisabled(), true);
      assert.equal(await page.getByRole('button', { name: 'بعدی', exact: true }).isDisabled(), false);

      // Filters map to the dossier query string.
      await page.getByLabel('شناسهٔ کانال', { exact: true }).fill('-1201');
      await waitForCall(api, 'GET', `/api/customers/${CUST_ID}/dossier`, call => call.query.channel === '-1201' && call.query.section === 'trades');
      await page.locator('main select').first().selectOption('verified');
      await waitForCall(api, 'GET', `/api/customers/${CUST_ID}/dossier`, call => call.query.status === 'verified');
      await page.getByLabel('از تاریخ', { exact: true }).fill('۱۴۰۴/۱۰/۲۵');
      await waitForCall(api, 'GET', `/api/customers/${CUST_ID}/dossier`, call => call.query.from === '2026-01-15');
      await page.getByLabel('تا تاریخ', { exact: true }).fill('۱۴۰۴/۱۰/۲۶');
      const filtered = await waitForCall(api, 'GET', `/api/customers/${CUST_ID}/dossier`, call => call.query.to === '2026-01-16');
      assert.equal(filtered.query.channel, '-1201');
      assert.equal(filtered.query.status, 'verified');
      assert.equal(filtered.query.from, '2026-01-15');
      const beforeRefresh = api.callsFor('GET', `/api/customers/${CUST_ID}/dossier`).length;
      await page.getByRole('button', { name: 'تازه‌سازی پرونده', exact: true }).click();
      for (let attempt = 0; attempt < 60 && api.callsFor('GET', `/api/customers/${CUST_ID}/dossier`).length <= beforeRefresh; attempt += 1) {
        await new Promise(resolve => setTimeout(resolve, 50));
      }
      assert.ok(api.callsFor('GET', `/api/customers/${CUST_ID}/dossier`).length > beforeRefresh, 'refresh triggers a dossier reload');

      // Drill-down: payment evidence record then delivery record.
      await page.getByRole('button', { name: 'مدرک پرداخت', exact: true }).click();
      const linked = page.getByRole('region', { name: 'سابقهٔ مرتبط', exact: true });
      await linked.getByRole('heading', { name: 'مدرک دریافتی · ev-1', exact: true }).waitFor();
      await linked.getByText('اصل مدرک محفوظ است', { exact: false }).waitFor();
      const drill = api.callsFor('GET', `/api/customers/${CUST_ID}/dossier`).find(call => call.query.recordId === 'ev-1');
      assert.equal(drill.query.section, 'receipts');
      assert.equal(drill.query.channel, '-1201');
      result.screen('customers:dossier-linked');
      await controls.crawlScreen(page, ['shell:owner', 'customers:mode-head', 'customers:detail-tabs', 'customers:dossier', 'customers:dossier-linked'], manifest, { record: result.record });
      await page.getByRole('button', { name: 'بستن سابقهٔ مرتبط', exact: true }).click();
      await linked.waitFor({ state: 'hidden' });

      await page.getByRole('button', { name: 'سابقهٔ تحویل', exact: true }).click();
      await linked.getByRole('heading', { name: 'تحویل خلاصه · del-1', exact: true }).waitFor();
      await page.getByRole('button', { name: 'بستن سابقهٔ مرتبط', exact: true }).click();

      // Evidence download from the row.
      const [evidence] = await Promise.all([
        page.waitForEvent('download'),
        page.getByRole('button', { name: 'دریافت اصل مدرک', exact: true }).first().click()
      ]);
      assert.equal(evidence.suggestedFilename(), 'synthetic.bin');
      assert.equal(await evidence.failure(), null);

      // Exports XLSX / CSV / JSON.
      for (const format of ['xlsx', 'csv', 'json']) {
        const [download] = await Promise.all([
          page.waitForEvent('download'),
          page.getByRole('button', { name: `خروجی ${format.toUpperCase()}`, exact: true }).click()
        ]);
        assert.equal(download.suggestedFilename(), 'partner-dossier.xlsx');
        assert.equal(await download.failure(), null);
        await waitForCall(api, 'GET', `/api/customers/${CUST_ID}/dossier/export`, call => call.query.format === format);
      }

      // Other dossier tabs render their own record kinds and empty states.
      await openCustomerTab(page, 'بایگانی رسید');
      await page.getByText('مدرک دریافتی', { exact: false }).first().waitFor();
      await openCustomerTab(page, 'مغایرت‌ها');
      await page.getByText('اصلاح مالی', { exact: false }).first().waitFor();
      await page.getByText('نیازمند پیگیری', { exact: false }).first().waitFor();
      await openCustomerTab(page, 'تحویل خلاصه');
      await page.getByText('سابقه‌ای یافت نشد.', { exact: true }).waitFor();

      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-34');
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
