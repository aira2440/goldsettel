'use strict';
// 05-orders.cjs — BS-17..BS-19: payment orders table, InstructionActions guards
// (dispatch enabled/blocked/evidenceChanged, non-owner), cancellation request +
// verified release confirmation, and instruction copy on the clipboard.
const assert = require('node:assert/strict');
const h = require('./lib/harness.cjs');
const fixtures = require('./lib/fixtures.cjs');
const controls = require('./lib/controls.cjs');
const manifest = require('./manifest.cjs');

const NAME = '05-orders';

function ordersState(overrides = {}) {
  const approved = fixtures.receiveRequest({ id: 1, status: 'approved', accounts: [{ version: 1, complete: true, mask: '••••0007' }] });
  const orders = [
    fixtures.order({ id: 1, receiver: '0012', payer: '0021', instructionStatus: 'pending', allocationPlanId: 'plan-1', receiveRequestId: 1, accountVersion: 1 }),
    fixtures.order({ id: 2, receiver: '0012', payer: '0021', instructionStatus: 'pending', allocationPlanId: 'plan-1', receiveRequestId: 1, accountVersion: 1, appInstruction: 'GS-2 · متن دستور در اپ' }),
    fixtures.order({ id: 3, receiver: '0012', payer: '0021', instructionStatus: 'pending', allocationPlanId: 'plan-1', receiveRequestId: 2, accountVersion: 1 }),
    fixtures.order({ id: 4, receiver: '0012', payer: '0021', instructionStatus: 'cancellationPending', allocationPlanId: 'plan-1', receiveRequestId: 1, accountVersion: 1, cancellation: { noticeStatus: 'confirmed' } }),
    fixtures.order({ id: 5, receiver: '0012', payer: '0021', instructionStatus: 'pending', allocationPlanId: 'plan-1', receiveRequestId: 1, accountVersion: 1, evidenceChanged: true }),
    fixtures.order({ id: 6, receiver: '0012', payer: '0021', quarantined: true }),
    fixtures.order({ id: 7, receiver: '0012', payer: '0021', payerChat: null }),
    fixtures.order({ id: 8, receiver: '0012', payer: '0021', instructionStatus: 'cancellationPending', allocationPlanId: 'plan-1', receiveRequestId: 1, accountVersion: 1, cancellation: { noticeStatus: 'unknown' } }),
    fixtures.order({ id: 9, receiver: '0012', payer: '0021', instructionStatus: 'pending', allocationPlanId: 'plan-1', receiveRequestId: 1, accountVersion: 1, notificationReviewPending: true })
  ];
  return fixtures.baseState({
    receiveRequests: [approved],
    orders,
    entries: [{
      messageId: 1, debtDoc: 'DEBT-0001', creditDoc: 'CREDIT-0001', debtor: '0012', creditor: '0021',
      amount: 1231, evidenceChanged: false, quarantined: false
    }],
    ...overrides
  });
}

function createOrdersApi(overrides = {}) {
  let api;
  const handlers = {
    'POST /api/order/1/send': ctx => {
      const order = api.state.orders.find(item => item.id === 1);
      order.instructionStatus = 'queued';
      return ctx.json({ id: 1, status: 'queued' });
    },
    'POST /api/order/2/send': ctx => {
      const order = api.state.orders.find(item => item.id === 2);
      order.instructionStatus = 'sent';
      return ctx.json({ id: 2, status: 'sent' });
    },
    'POST /api/order/1/cancellation': ctx => {
      const order = api.state.orders.find(item => item.id === 1);
      if (ctx.body.action === 'request') {
        order.instructionStatus = 'cancellationPending';
        order.cancellation = { noticeStatus: 'confirmed' };
        return ctx.json({ id: 1, status: 'cancellationPending' });
      }
      if (ctx.body.action === 'confirm') {
        order.instructionStatus = 'cancelled';
        return ctx.json({ id: 1, status: 'cancelled' });
      }
      return ctx.json({ error: 'عملیات نامعتبر' }, 400);
    },
    'POST /api/order/4/cancellation': ctx => {
      const order = api.state.orders.find(item => item.id === 4);
      if (ctx.body.action === 'confirm') {
        order.instructionStatus = 'cancelled';
        return ctx.json({ id: 4, status: 'cancelled' });
      }
      return ctx.json({ error: 'عملیات نامعتبر' }, 400);
    }
  };
  api = fixtures.createApi({
    state: ordersState(),
    config: { role: 'owner', instructionDispatchEnabled: true },
    handlers: { ...handlers, ...(overrides.handlers || {}) },
    ...(overrides.config ? { config: { role: 'owner', instructionDispatchEnabled: true, ...overrides.config } } : {})
  });
  return api;
}

async function openOrders(page) {
  await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
  await page.locator('.rail-nav .rail-link').filter({ hasText: 'دستورهای پرداخت' }).click();
  await page.getByRole('heading', { name: 'دستورهای پرداخت', exact: true }).waitFor();
}

function row(page, id) {
  return page.getByRole('row').filter({ has: page.getByRole('cell', { name: `GS-${id}`, exact: true }) });
}

(async () => {
  const result = h.createResult(NAME);
  const staticServer = await h.startStatic();
  const browser = await h.launch();
  try {
    await result.test('orders-dispatch-and-guards', async () => {
      const api = createOrdersApi();
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await openOrders(page);

      // Entries table (mock documents) renders alongside the orders table.
      await page.getByRole('heading', { name: 'اسناد ماک', exact: true }).waitFor();
      await page.getByText('DEBT-0001', { exact: true }).waitFor();
      await page.getByText('۱۴۰۴/۱۰/۲۵', { exact: true }).first().waitFor();

      // Guarded rows: blocked, evidenceChanged, quarantined, offline, cancellation notice.
      const blocked = row(page, 3);
      await blocked.getByText('ارسال متوقف', { exact: true }).waitFor();
      assert.equal(await blocked.getByRole('button', { name: 'قرار دادن در صف', exact: true }).count(), 0);
      const changed = row(page, 5);
      await changed.getByText('نیاز به بازبینی منبع', { exact: true }).waitFor();
      assert.equal(await changed.getByRole('button', { name: 'قرار دادن در صف', exact: true }).count(), 0);
      await row(page, 6).getByText('قرنطینه · غیرقابل ارسال', { exact: true }).waitFor();
      await row(page, 7).getByText('آفلاین', { exact: true }).waitFor();
      await row(page, 8).getByText('اعلان لغو · ارسال نامعلوم', { exact: true }).waitFor();
      assert.equal(await row(page, 8).getByText('تأیید آزادسازی رزرو', { exact: true }).count(), 0);
      await row(page, 9).getByText('نیاز به پیگیری مخاطب قبلی', { exact: true }).waitFor();
      await row(page, 4).getByText('اعلان لغو · تحویل تأیید شد', { exact: true }).waitFor();

      // Every rendered control matches the manifest before any status changes.
      result.screen('shell:owner', 'panel:owner:orders');
      await controls.crawlScreen(page, ['shell:owner', 'panel:owner:orders'], manifest, { record: result.record });

      await row(page, 1).getByRole('button', { name: 'قرار دادن در صف', exact: true }).click();
      await page.getByText('وضعیت صف ارسال ثبت شد.', { exact: true }).waitFor();
      await row(page, 1).getByText('در صف دستور', { exact: true }).waitFor();
      assert.deepEqual(api.lastCall('POST', '/api/order/1/send').body, {});

      await row(page, 2).getByRole('button', { name: 'انتشار در اپ آزمایشی', exact: true }).click();
      await page.getByText('دستور در اپ آزمایشی منتشر شد.', { exact: true }).waitFor();
      await row(page, 2).getByText('ارسال شد', { exact: true }).waitFor();
      assert.deepEqual(api.lastCall('POST', '/api/order/2/send').body, {});
      assert.equal(api.callsFor('POST', '/api/order/3/send').length, 0);
      assert.equal(api.callsFor('POST', '/api/order/5/send').length, 0);

      // Non-owner (operator) never sees dispatch/cancellation controls.
      const operatorApi = fixtures.createApi({
        state: ordersState(),
        config: { role: 'operator', instructionDispatchEnabled: true }
      });
      const operator = await h.panelPage(browser, { fixture: operatorApi, baseUrl: staticServer.url });
      await openOrders(operator);
      assert.equal(await operator.getByRole('button', { name: 'قرار دادن در صف', exact: true }).count(), 0);
      assert.equal(await operator.getByText('درخواست لغو', { exact: true }).count(), 0);
      assert.equal(await operator.getByText('تأیید آزادسازی رزرو', { exact: true }).count(), 0);
      await operator.getByRole('row').filter({ has: operator.getByRole('cell', { name: 'GS-9', exact: true }) })
        .getByText('نیاز به پیگیری مخاطب قبلی', { exact: true }).waitFor();
      h.assertClean(operator);
      await operator.context().close();

      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-17');
    });

    await result.test('order-cancellation-flow', async () => {
      const api = createOrdersApi();
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await openOrders(page);

      // Cancellation request (cancel path) on order 1.
      const first = row(page, 1);
      await first.getByText('درخواست لغو', { exact: true }).click();
      await first.getByLabel('دلیل لغو', { exact: true }).fill('دلیل مصنوعی');
      await first.getByRole('button', { name: 'ثبت درخواست لغو', exact: true }).click();
      await page.getByText('درخواست لغو ثبت شد.', { exact: true }).waitFor();
      await first.getByText('لغو در انتظار تطبیق', { exact: true }).waitFor();
      await first.getByText('اعلان لغو · تحویل تأیید شد', { exact: true }).waitFor();
      assert.deepEqual(api.callsFor('POST', '/api/order/1/cancellation')[0].body, { action: 'request', reason: 'دلیل مصنوعی' });

      // Release confirmation is blocked until the verified checkbox is checked.
      await first.getByText('تأیید آزادسازی رزرو', { exact: true }).click();
      await first.getByLabel('ارجاع مدرک بررسی', { exact: true }).fill('مرجع مصنوعی');
      await first.getByRole('button', { name: 'تأیید لغو و آزادسازی', exact: true }).click();
      await page.waitForTimeout(150);
      assert.equal(api.callsFor('POST', '/api/order/1/cancellation').length, 1, 'unchecked release is not submitted');
      await first.getByRole('checkbox', { name: 'نبود پرداخت انجام‌شده یا در جریان را بررسی کردم', exact: true }).check();
      await first.getByRole('button', { name: 'تأیید لغو و آزادسازی', exact: true }).click();
      await page.getByText('لغو و آزادسازی رزرو ثبت شد.', { exact: true }).waitFor();
      await first.getByText('لغو شده', { exact: true }).waitFor();
      await first.getByText('۰ تومان', { exact: true }).waitFor();
      const posts = api.callsFor('POST', '/api/order/1/cancellation');
      assert.equal(posts.length, 2);
      assert.deepEqual(posts[1].body, { action: 'confirm', evidence: 'مرجع مصنوعی', noPaymentInFlight: true });

      // Release path directly on an already confirmed pending cancellation (order 4).
      const fourth = row(page, 4);
      await fourth.getByText('تأیید آزادسازی رزرو', { exact: true }).click();
      await fourth.getByLabel('ارجاع مدرک بررسی', { exact: true }).fill('مرجع دوم');
      await fourth.getByRole('checkbox', { name: 'نبود پرداخت انجام‌شده یا در جریان را بررسی کردم', exact: true }).check();
      await fourth.getByRole('button', { name: 'تأیید لغو و آزادسازی', exact: true }).click();
      await page.getByText('لغو و آزادسازی رزرو ثبت شد.', { exact: true }).waitFor();
      await fourth.getByText('لغو شده', { exact: true }).waitFor();

      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-18');
    });

    await result.test('instruction-copy', async () => {
      // The panel table has no copy control; the payment instruction text is copied from
      // the customer app ("کپی دستور") — verified here on the clipboard.
      const instruction = 'GS-1 · مبلغ ۸۰۰٬۰۰۰٬۰۰۰ تومان به حساب IR000000000000000000000001';
      const api = fixtures.createApi({
        token: fixtures.CUSTOMER_TOKEN_1,
        tokens: [fixtures.CUSTOMER_TOKEN_1],
        state: null,
        config: {
          customerApp: {
            profiles: {
              [fixtures.CUSTOMER_TOKEN_1]: {
                customer: '0012',
                orders: [{ id: 1, instructionId: 'GS-1', status: 'approved', remainingIrr: '800000000' }],
                requests: []
              }
            },
            orderDetails: {
              '1': {
                order: { id: 1, instructionId: 'GS-1', status: 'approved', remainingIrr: '800000000', canCopy: true, canUpload: false, role: 'payer' },
                uploads: [], payments: [], exceptions: [], submissions: []
              }
            },
            instructionText: instruction
          }
        }
      });
      const page = await h.panelPage(browser, {
        fixture: api,
        baseUrl: staticServer.url,
        url: '/?customer-app',
        login: false
      });
      await page.context().grantPermissions(['clipboard-read', 'clipboard-write'], { origin: staticServer.url });
      await page.getByLabel('کلید اپ آزمایشی', { exact: true }).fill(fixtures.CUSTOMER_TOKEN_1);
      await page.getByRole('button', { name: 'ورود', exact: true }).click();
      await page.getByRole('heading', { name: 'تعهدات من', exact: true }).waitFor();
      await page.getByRole('button', { name: /^GS-1 · / }).click();
      await page.getByRole('button', { name: 'کپی دستور', exact: true }).click();
      await page.getByText('دستور کپی شد.', { exact: true }).waitFor();
      assert.equal(await page.getByLabel('متن دستور', { exact: true }).inputValue(), instruction);
      assert.equal(await page.evaluate(() => navigator.clipboard.readText()), instruction);
      assert.ok(api.lastCall('GET', '/api/customer-app/orders/1/instruction'), 'instruction endpoint called');
      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-19');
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
