'use strict';
// Verifies the owner requirement "all date inputs/objects in the UI are Persian" while every
// API payload/query stays Gregorian ISO. Uses the fixture harness (no server/PostgreSQL).
const assert = require('node:assert/strict');
const h = require('./e2e/lib/harness.cjs');
const fixtures = require('./e2e/lib/fixtures.cjs');

const PERSIAN_DATE = /^[۰-۹]{4}\/[۰-۹]{2}\/[۰-۹]{2}$/;
const todayPersian = (() => {
  const parts = new Intl.DateTimeFormat('fa-IR-u-ca-persian', {
    timeZone: 'Asia/Tehran', year: 'numeric', month: '2-digit', day: '2-digit'
  }).formatToParts(new Date());
  const get = type => parts.find(part => part.type === type).value;
  return `${get('year')}/${get('month')}/${get('day')}`;
})();

async function waitForCall(api, method, path, predicate) {
  for (let attempt = 0; attempt < 100; attempt += 1) {
    const found = api.callsFor(method, path).some(call => predicate(call));
    if (found) return true;
    await new Promise(resolve => setTimeout(resolve, 50));
  }
  throw new Error(`timed out waiting for ${method} ${path}`);
}

(async () => {
  const server = await h.startStatic();
  const browser = await h.launch();
  let checks = 0;
  try {
    const customerId = '11111111-1111-4111-8111-111111111111';
    const api = fixtures.createApi({
      state: {
        messages: [fixtures.message({ id: 1, mode: 'sample', status: 'review', intent: 'account' })],
        orders: [fixtures.order({ id: 1, day: '2026-01-15' })]
      },
      config: {
        settlementDay: {
          today: '2026-01-16',
          canClose: true,
          closedDays: [],
          notices: [],
          extraLedger: [],
          cases: [{
            id: 'receipt:1:0:slip-1', messageId: 1, heldIrr: '1231',
            originalDay: '2026-01-15', currentDay: '2026-01-16', ageDays: 1, status: 'pending', version: 1,
            timing: { reason: 'BoundaryPending', due: '2026-01-15', bankDay: '2026-01-15', bankTime: '18:00:00', precision: 'second' }
          }]
        },
        dashboard: fixtures.emptyDashboard({ role: 'owner', codes: ['12', '21'] }),
        customers: {
          items: [{
            id: customerId, kimiaCode: '0012', displayName: 'مشتری آزمایشی', mobile: '09120000000',
            type: 'Individual', status: 'ACTIVE', groupCount: 0, representativeCount: 0,
            requiresCompletion: false, lastActivity: '2026-01-15T14:25:00Z'
          }], total: 1, page: 1, pageSize: 15
        },
        customerProfile: {
          id: customerId, kimiaCode: '0012', firstName: 'مشتری', lastName: 'آزمایشی', displayName: 'مشتری آزمایشی',
          organizationName: '', mobile: '09120000000', telegramUserId: '', telegramUsername: '',
          type: 'Individual', status: 'ACTIVE', requiresCompletion: false, kimiaVerification: 'verified', version: 1
        },
        history: {
          items: [{
            kind: 'audit', id: 'rec-1', label: 'تغییر پرونده مشتری', status: 'ثبت شده',
            at: '2026-01-15T14:25:00Z', detail: { day: '2026-01-15', note: 'ثبت مصنوعی' }
          }], total: 1, page: 1, pageSize: 20
        },
        dossier: { items: [], total: 0, page: 1, pageSize: 20, exportsEnabled: true }
      },
      handlers: {
        'POST /api/settlement-day/close': ctx => ctx.json({ day: ctx.body.day })
      }
    });
    const page = await h.panelPage(browser, { fixture: api, baseUrl: server.url });

    // Orders table shows the due date in Persian.
    await page.getByRole('button', { name: 'دستورهای پرداخت', exact: true }).click();
    await page.getByText('۱۴۰۴/۱۰/۲۵', { exact: true }).waitFor();
    checks++;

    // Settlement day: Persian default/display, Persian input -> ISO payload.
    await page.getByRole('button', { name: 'بستن روز و موارد زمانی', exact: true }).click();
    const settlementInput = page.getByLabel('روز تسویهٔ تهران');
    assert.equal(await settlementInput.inputValue(), '۱۴۰۴/۱۰/۲۶');
    await page.getByText('۱۴۰۴/۱۰/۲۵ ۱۸:۰۰:۰۰', { exact: true }).waitFor();
    await settlementInput.fill('۱۴۰۴/۱۰/۲۵');
    assert.equal(await page.locator('input[name=day]').inputValue(), '2026-01-15');
    await page.getByLabel('ارجاع یا دلیل بستن').fill('دلیل آزمایشی');
    await page.getByRole('button', { name: 'بستن روز', exact: true }).click();
    await waitForCall(api, 'POST', '/api/settlement-day/close', () => true);
    assert.deepEqual(api.lastCall('POST', '/api/settlement-day/close').body, { day: '2026-01-15', evidence: 'دلیل آزمایشی' });
    checks++;

    // Inbox order draft: Persian default + Persian typing keep the hidden ISO value.
    await page.getByRole('button', { name: 'صف پیام‌ها', exact: true }).click();
    await page.getByRole('button', { name: 'بررسی', exact: true }).click();
    const orderForm = page.locator('form').filter({ has: page.getByRole('heading', { name: 'پیش‌نویس درخواست حساب' }) });
    const dueInput = orderForm.getByLabel('سررسید درخواست');
    assert.match(await dueInput.inputValue(), PERSIAN_DATE);
    assert.equal(await dueInput.inputValue(), todayPersian);
    assert.match(await orderForm.locator('input[name=day]').inputValue(), /^\d{4}-\d{2}-\d{2}$/);
    await dueInput.fill('۱۴۰۴/۱۰/۲۵');
    assert.equal(await orderForm.locator('input[name=day]').inputValue(), '2026-01-15');
    checks++;

    // Manager dashboard: Persian input -> ISO query parameter.
    await page.getByRole('button', { name: 'داشبورد تسویه', exact: true }).click();
    await page.getByLabel('از تاریخ تهران').fill('۱۴۰۴/۱۰/۲۵');
    await page.getByRole('button', { name: 'اعمال بازه', exact: true }).click();
    await waitForCall(api, 'GET', '/api/dashboard', call => call.query.from === '2026-01-15');
    assert.equal(api.lastCall('GET', '/api/dashboard').query.from, '2026-01-15');
    checks++;

    // Customers: history filters + Persian audit detail dates.
    await page.getByRole('button', { name: 'مدیریت مشتریان', exact: true }).click();
    await page.getByRole('button', { name: 'مشاهده جزئیات', exact: true }).click();
    await page.getByRole('tab', { name: 'سوابق تغییرات', exact: true }).click();
    await page.getByText('تغییر پرونده مشتری', { exact: true }).waitFor();
    await page.getByText('مشاهده سابقه', { exact: true }).click();
    await page.getByText('۱۴۰۴/۱۰/۲۵', { exact: true }).waitFor();
    await page.getByLabel('از تاریخ', { exact: true }).fill('۱۴۰۴/۱۰/۲۵');
    await waitForCall(api, 'GET', `/api/customers/${customerId}/history`, call => call.query.from === '2026-01-15');
    checks++;

    // Partner dossier filters use Persian input -> ISO query parameter.
    await page.getByRole('tab', { name: 'تراکنش‌ها', exact: true }).click();
    await page.getByLabel('از تاریخ', { exact: true }).fill('۱۴۰۴/۱۰/۲۵');
    await waitForCall(api, 'GET', `/api/customers/${customerId}/dossier`, call => call.query.from === '2026-01-15');
    checks++;

    h.assertClean(page);
    await page.context().close();

    // Customer app: balance due + request due use Persian input -> ISO API values.
    const appApi = fixtures.createApi({
      token: fixtures.CUSTOMER_TOKEN_1,
      config: {
        customerApp: {
          profiles: {
            [fixtures.CUSTOMER_TOKEN_1]: {
              customer: '12',
              orders: [{ id: 1, instructionId: 'GS-1', status: 'confirmed', remainingIrr: '1231' }],
              requests: []
            }
          },
          orderDetails: {
            '1': {
              order: { id: 1, instructionId: 'GS-1', status: 'confirmed', remainingIrr: '1231', role: 'payer', canCopy: false, canUpload: false },
              uploads: [], payments: [], exceptions: [], submissions: []
            }
          }
        }
      }
    });
    const app = await h.panelPage(browser, { fixture: appApi, baseUrl: server.url, url: '/?customer-app', login: false });
    await app.getByLabel('کلید اپ آزمایشی').fill(fixtures.CUSTOMER_TOKEN_1);
    await app.getByRole('button', { name: 'ورود', exact: true }).click();
    await app.getByRole('button', { name: /GS-1/ }).click();
    await app.getByLabel('تاریخ سررسید', { exact: true }).fill('۱۴۰۴/۱۰/۲۵');
    await app.getByRole('button', { name: 'مشاهده مانده', exact: true }).click();
    await waitForCall(appApi, 'GET', '/api/customer-app/balance', call => call.query.due === '2026-01-15');
    await app.getByLabel('شناسه حساب', { exact: true }).fill('IR329870000000000000012345');
    await app.getByLabel('صاحب حساب', { exact: true }).fill('آزمایش نرم افزار');
    await app.getByLabel('مبلغ', { exact: true }).fill('1000');
    await app.getByLabel('سررسید درخواست', { exact: true }).fill('۱۴۰۴/۱۰/۲۵');
    await app.getByRole('button', { name: 'ثبت پیش‌نویس', exact: true }).click();
    await waitForCall(appApi, 'POST', '/api/customer-app/requests', call => call.body?.due === '2026-01-15');
    assert.equal(appApi.lastCall('POST', '/api/customer-app/requests').body.due, '2026-01-15');
    h.assertClean(app);
    await app.context().close();
    checks++;

    console.log(`persian-dates-ui: ${checks}/${checks} passed (Persian display/input; API payloads remain Gregorian ISO)`);
  } finally {
    await browser.close();
    await server.close();
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
