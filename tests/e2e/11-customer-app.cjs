'use strict';
// 11-customer-app.cjs — BS-37..BS-39: customer app login (invalid and valid key),
// obligations, order detail, instruction copy, receipt upload, exception submission,
// balance query and receive-request form validation/submit.
const assert = require('node:assert/strict');
const h = require('./lib/harness.cjs');
const fixtures = require('./lib/fixtures.cjs');
const controls = require('./lib/controls.cjs');
const manifest = require('./manifest.cjs');

const NAME = '11-customer-app';
const T1 = fixtures.CUSTOMER_TOKEN_1;
const T2 = fixtures.CUSTOMER_TOKEN_2;

function customerAppConfig(overrides = {}) {
  return {
    profiles: {
      [T1]: {
        customer: '0012',
        orders: [{ id: 1, instructionId: 'GS-1', status: 'approved', remainingIrr: '800000000' }],
        requests: [{ id: 3, amountIrr: '1231', status: 'draft' }]
      },
      [T2]: {
        customer: '0021',
        orders: [{ id: 1, instructionId: 'GS-1', status: 'approved', remainingIrr: '500' }],
        requests: []
      }
    },
    orderDetails: {
      '1': {
        order: {
          id: 1, instructionId: 'GS-1', status: 'approved', remainingIrr: '800000000',
          canCopy: true, canUpload: true, role: 'payer'
        },
        uploads: [{ id: 'u1', status: 'review' }],
        payments: [{
          id: 'p1', status: 'verified', collection: 'verified', correction: 'reported_unpaid',
          summary: {
            instructionId: 'GS-1', amount: '۸۰۰٬۰۰۰٬۰۰۰ تومان', bankTime: '18:05:00',
            status: 'موفق', bank: 'بانک نمونه', tracking: 'TRK-01'
          }
        }],
        exceptions: [{ reason: 'dispute', status: 'review' }],
        submissions: [{ id: 's1', kind: 'dispute', status: 'review' }]
      }
    },
    instructionText: 'GS-1 · مبلغ ۸۰۰٬۰۰۰٬۰۰۰ تومان به حساب IR000000000000000000000001',
    balance: { source: 'کیمیای ماک', cashIrr: '1231', availableIrr: '1131', reservedIrr: '100' },
    ...overrides
  };
}

function createAppApi(configOverrides = {}) {
  const config = customerAppConfig(configOverrides);
  let uploads = 0;
  let submissions = 0;
  let requests = 0;
  const api = fixtures.createApi({
    token: T1,
    tokens: [T1, T2],
    state: null,
    config: { customerApp: config },
    handlers: {
      'POST /api/customer-app/orders/1/receipts': ctx => {
        uploads += 1;
        config.orderDetails['1'].uploads.push({ id: `u-new-${uploads}`, status: 'review' });
        return ctx.json({ ok: true });
      },
      'POST /api/customer-app/orders/1/actions': ctx => {
        submissions += 1;
        config.orderDetails['1'].submissions.push({ id: `s-new-${submissions}`, kind: ctx.body.kind, status: 'review' });
        return ctx.json({ ok: true });
      },
      'POST /api/customer-app/requests': ctx => {
        requests += 1;
        const profile = config.profiles[T1];
        const created = { id: 10 + requests, amountIrr: ctx.body.amount, status: 'draft' };
        profile.requests.push(created);
        return ctx.json({ id: created.id, status: 'draft' });
      }
    }
  });
  return api;
}

async function loginApp(page, key = T1) {
  await page.getByLabel('کلید اپ آزمایشی', { exact: true }).fill(key);
  await page.getByRole('button', { name: 'ورود', exact: true }).click();
}

(async () => {
  const result = h.createResult(NAME);
  const staticServer = await h.startStatic();
  const browser = await h.launch();
  try {
    await result.test('customer-app-login-obligations-detail-copy', async () => {
      const api = createAppApi();
      const page = await h.panelPage(browser, {
        fixture: api,
        baseUrl: staticServer.url,
        url: '/?customer-app',
        login: false
      });
      await page.context().grantPermissions(['clipboard-read', 'clipboard-write'], { origin: staticServer.url });
      await page.getByRole('heading', { name: 'اپ مشتری آزمایشی', exact: true }).waitFor();

      // Login screen controls match the manifest.
      result.screen('customer-app:login');
      await controls.crawlScreen(page, ['customer-app:login'], manifest, { record: result.record });

      // Invalid key → API error shown, still on the login form.
      await loginApp(page, 'x'.repeat(64));
      await page.getByText('دسترسی مجاز نیست یا کلید معتبر نیست.', { exact: true }).waitFor();
      await page.getByLabel('کلید اپ آزمایشی', { exact: true }).waitFor();
      page.resetFailures();

      // Valid key → home with obligations, balance and request forms.
      await loginApp(page, T1);
      await page.getByText('کد کیمیا', { exact: false }).first().waitFor();
      await page.getByRole('heading', { name: 'تعهدات من', exact: true }).waitFor();
      await page.getByText('0012', { exact: true }).waitFor();
      await page.getByText('3 · 1231 ریال · پیش‌نویس', { exact: true }).waitFor();
      assert.ok(api.lastCall('GET', '/api/customer-app/me'), 'profile loaded');
      assert.equal((await page.locator('main').getAttribute('dir')), 'rtl');

      result.screen('customer-app:home');
      await controls.crawlScreen(page, ['customer-app:home'], manifest, { record: result.record });

      // Refresh obligations through the assistant route.
      await page.getByRole('button', { name: 'راهنما و تازه‌سازی تعهدات', exact: true }).click();
      await page.waitForFunction(() => true);
      assert.ok(api.callsFor('GET', '/api/customer-app/assistant').some(call => call.query.topic === 'obligations'));

      // Order detail.
      await page.getByRole('button', { name: /^GS-1 · / }).click();
      await page.getByRole('heading', { name: 'GS-1', exact: true }).waitFor();
      const detailCall = api.callsFor('GET', '/api/customer-app/assistant').find(call => call.query.topic === 'status' && call.query.id === '1');
      assert.ok(detailCall, 'order detail loaded through assistant status');
      await page.getByText('ثبت مالی تأیید شد · ثبت مالی تأیید شد · اصلاح عدم وصول گزارش شده', { exact: true }).waitFor();
      await page.getByText('اعتراض · در صف بررسی', { exact: true }).first().waitFor();
      await page.getByText('پیوست u1 · در صف بررسی', { exact: true }).waitFor();
      await page.getByText('۱۸:۰۵:۰۰', { exact: true }).waitFor();
      await page.getByText('TRK-01', { exact: true }).waitFor();

      // Copy instruction → textarea + clipboard.
      await page.getByRole('button', { name: 'کپی دستور', exact: true }).click();
      await page.getByText('دستور کپی شد.', { exact: true }).waitFor();
      assert.equal(await page.getByLabel('متن دستور', { exact: true }).inputValue(), api.config.customerApp.instructionText);
      assert.equal(await page.evaluate(() => navigator.clipboard.readText()), api.config.customerApp.instructionText);
      assert.ok(api.lastCall('GET', '/api/customer-app/orders/1/instruction'), 'instruction route called');

      result.screen('customer-app:detail');
      await controls.crawlScreen(page, ['customer-app:home', 'customer-app:detail'], manifest, { record: result.record });

      // Sign out returns to the key form and clears the home state.
      await page.getByRole('button', { name: 'خروج', exact: true }).click();
      await page.getByLabel('کلید اپ آزمایشی', { exact: true }).waitFor();
      assert.equal(await page.getByRole('heading', { name: 'تعهدات من', exact: true }).count(), 0);

      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-37');
    });

    await result.test('customer-app-receipts-and-exception', async () => {
      const api = createAppApi();
      const page = await h.panelPage(browser, {
        fixture: api,
        baseUrl: staticServer.url,
        url: '/?customer-app',
        login: false
      });
      await page.getByRole('heading', { name: 'اپ مشتری آزمایشی', exact: true }).waitFor();
      await loginApp(page, T1);
      await page.getByRole('button', { name: /^GS-1 · / }).click();
      await page.getByRole('heading', { name: 'GS-1', exact: true }).waitFor();

      // Upload two synthetic PNG buffers.
      await page.getByLabel('فیش‌ها', { exact: true }).setInputFiles([
        { name: 'synthetic-1.png', mimeType: 'image/png', buffer: fixtures.TINY_PNG },
        { name: 'synthetic-2.png', mimeType: 'image/png', buffer: fixtures.TINY_PNG }
      ]);
      await page.getByRole('button', { name: 'ثبت فیش‌ها', exact: true }).click();
      await page.getByText('پیوست‌ها برای بررسی ثبت شدند.', { exact: true }).waitFor();
      const uploads = api.callsFor('POST', '/api/customer-app/orders/1/receipts');
      assert.equal(uploads.length, 2);
      assert.deepEqual(uploads.map(call => Object.keys(call.body).sort()), [['contentBase64', 'key', 'mime'], ['contentBase64', 'key', 'mime']]);
      assert.equal(uploads[0].body.contentBase64, fixtures.TINY_PNG.toString('base64'));
      assert.equal(uploads[0].body.mime, 'image/png');
      assert.match(uploads[0].body.key, /^[0-9a-f-]{36}$/);
      assert.notEqual(uploads[0].body.key, uploads[1].body.key, 'each file gets its own key');
      await page.getByText('پیوست u-new-1 · در صف بررسی', { exact: true }).waitFor();
      await page.getByText('پیوست u-new-2 · در صف بررسی', { exact: true }).waitFor();

      // Exception report for the payer role (only dispute / correction requested).
      const actions = await page.locator('article select[name=kind] option').allTextContents();
      assert.deepEqual(actions, ['اعتراض', 'درخواست اصلاح']);
      await page.locator('article select[name=kind]').selectOption('correction_requested');
      await page.getByLabel('شرح', { exact: true }).fill('شرح مصنوعی');
      await page.getByRole('button', { name: 'ثبت برای بررسی', exact: true }).click();
      await page.getByText('اظهار شما برای بررسی ثبت شد.', { exact: true }).waitFor();
      const posted = api.lastCall('POST', '/api/customer-app/orders/1/actions');
      assert.equal(posted.body.kind, 'correction_requested');
      assert.equal(posted.body.note, 'شرح مصنوعی');
      assert.match(posted.body.key, /^[0-9a-f-]{36}$/);
      await page.getByText('درخواست اصلاح · در صف بررسی', { exact: true }).waitFor();

      // A receiver-role order additionally offers collection claim / receipt acknowledgment.
      const receiver = createAppApi();
      receiver.config.customerApp.orderDetails['1'].order.role = 'receiver';
      receiver.config.customerApp.orderDetails['1'].order.canCopy = false;
      const receiverPage = await h.panelPage(browser, {
        fixture: receiver,
        baseUrl: staticServer.url,
        url: '/?customer-app',
        login: false
      });
      await receiverPage.getByRole('heading', { name: 'اپ مشتری آزمایشی', exact: true }).waitFor();
      await loginApp(receiverPage, T2);
      await receiverPage.getByRole('button', { name: /^GS-1 · / }).click();
      await receiverPage.getByRole('heading', { name: 'GS-1', exact: true }).waitFor();
      assert.deepEqual(
        await receiverPage.locator('article select[name=kind] option').allTextContents(),
        ['اعتراض', 'درخواست اصلاح', 'ادعای وصول', 'تأیید دریافت رسید']
      );
      assert.equal(await receiverPage.getByRole('button', { name: 'کپی دستور', exact: true }).count(), 0);
      await receiverPage.locator('article select[name=kind]').selectOption('receipt_acknowledged');
      await receiverPage.getByRole('button', { name: 'ثبت برای بررسی', exact: true }).click();
      await receiverPage.getByText('اظهار شما برای بررسی ثبت شد.', { exact: true }).waitFor();
      assert.equal(receiver.lastCall('POST', '/api/customer-app/orders/1/actions').body.kind, 'receipt_acknowledged');
      h.assertClean(receiverPage);
      await receiverPage.context().close();

      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-38');
    });

    await result.test('customer-app-balance-and-request', async () => {
      const api = createAppApi();
      const page = await h.panelPage(browser, {
        fixture: api,
        baseUrl: staticServer.url,
        url: '/?customer-app',
        login: false
      });
      await page.getByRole('heading', { name: 'اپ مشتری آزمایشی', exact: true }).waitFor();
      await loginApp(page, T1);
      await page.getByRole('heading', { name: 'تعهدات من', exact: true }).waitFor();

      // Balance query sends the Gregorian due date and renders the amounts.
      const balanceDue = page.locator('section').filter({ has: page.getByRole('heading', { name: 'ماندهٔ من', exact: true }) });
      await balanceDue.getByLabel('تاریخ سررسید', { exact: true }).fill('۱۴۰۴/۱۰/۲۵');
      await balanceDue.getByRole('button', { name: 'مشاهده مانده', exact: true }).click();
      await page.getByText('کیمیای ماک · ماندهٔ نقدی 1231 ریال · قابل تخصیص 1131 ریال · رزرو 100 ریال', { exact: true }).waitFor();
      const balance = api.lastCall('GET', '/api/customer-app/balance');
      assert.equal(balance.query.due, '2026-01-15');

      // Invalid balance date → validation message and no request.
      const balanceCalls = api.callsFor('GET', '/api/customer-app/balance').length;
      await balanceDue.getByLabel('تاریخ سررسید', { exact: true }).fill('نامعتبر');
      await balanceDue.getByRole('button', { name: 'مشاهده مانده', exact: true }).click();
      await page.getByText('تاریخ سررسید معتبر نیست.', { exact: true }).waitFor();
      assert.equal(api.callsFor('GET', '/api/customer-app/balance').length, balanceCalls);

      // Request form: every field, then invalid due date blocks submission.
      const requestSection = page.locator('section').filter({ has: page.getByRole('heading', { name: 'درخواست دریافت', exact: true }) });
      await requestSection.locator('select[name=kind]').selectOption('iban');
      await requestSection.getByLabel('شناسه حساب', { exact: true }).fill('IR000000000000000000000001');
      await requestSection.getByLabel('صاحب حساب', { exact: true }).fill('صاحب حساب آزمایشی');
      await requestSection.getByLabel('بانک', { exact: true }).fill('بانک نمونه');
      await requestSection.getByLabel('مبلغ', { exact: true }).fill('1000');
      await requestSection.locator('select[name=unit]').selectOption('irr');
      await requestSection.getByLabel('سررسید درخواست', { exact: true }).fill('نامعتبر');
      await requestSection.getByRole('button', { name: 'ثبت پیش‌نویس', exact: true }).click();
      await page.getByText('سررسید درخواست معتبر نیست.', { exact: true }).waitFor();
      assert.equal(api.callsFor('POST', '/api/customer-app/requests').length, 0);

      // Valid request with split, limits, count and method.
      await requestSection.getByLabel('سررسید درخواست', { exact: true }).fill('۱۴۰۴/۱۰/۲۵');
      await requestSection.getByLabel('امکان چند پرداخت', { exact: true }).check();
      await requestSection.getByLabel('کمترین مبلغ', { exact: true }).fill('۱۰');
      await requestSection.getByLabel('بیشترین مبلغ', { exact: true }).fill('۱۰۰');
      await requestSection.getByLabel('تعداد پرداخت', { exact: true }).fill('3');
      await requestSection.getByLabel('روش پرداخت', { exact: true }).fill('کارت به کارت');
      await requestSection.getByRole('button', { name: 'ثبت پیش‌نویس', exact: true }).click();
      await page.getByText('درخواست برای بررسی ثبت شد.', { exact: true }).waitFor();
      const request = api.lastCall('POST', '/api/customer-app/requests');
      assert.equal(request.body.kind, 'iban');
      assert.equal(request.body.identifier, 'IR000000000000000000000001');
      assert.equal(request.body.actualOwner, 'صاحب حساب آزمایشی');
      assert.equal(request.body.bank, 'بانک نمونه');
      assert.equal(request.body.amount, '1000');
      assert.equal(request.body.unit, 'irr');
      assert.equal(request.body.due, '2026-01-15');
      assert.equal(request.body.split, true);
      assert.equal(request.body.minimum, '۱۰');
      assert.equal(request.body.maximum, '۱۰۰');
      assert.equal(request.body.count, 3);
      assert.equal(request.body.method, 'کارت به کارت');
      assert.match(request.body.key, /^[0-9a-f-]{36}$/);
      await page.getByText('11 · 1000 ریال · پیش‌نویس', { exact: true }).waitFor();

      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-39');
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
