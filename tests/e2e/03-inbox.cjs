'use strict';
// 03-inbox.cjs — BS-10..BS-13: show-all filter, manual intake, message review detail,
// question form, account draft (OrderForm), re-analysis, receipt re-read, attachment
// download and failed-attachment retry.
const assert = require('node:assert/strict');
const h = require('./lib/harness.cjs');
const fixtures = require('./lib/fixtures.cjs');
const controls = require('./lib/controls.cjs');
const manifest = require('./manifest.cjs');

const NAME = '03-inbox';

function proposals(messageId) {
  return [
    {
      version: 1, intent: 'account', amountRaw: '۲۱', amountIrr: null, destinationRaw: null, dueDate: null,
      outcome: 'parsed', question: 'پرسش نسخهٔ یک', missing: ['amount'],
      evidence: [{ field: 'amountRaw', source: 'message', quote: '۲۱' }]
    },
    {
      version: 2, intent: 'account', amountRaw: '۸۰۰ میلیون تومان', amountIrr: 8000000000,
      destinationRaw: 'DEMO-4821', dueDate: '2026-01-15', outcome: 'parsed', question: 'پرسش پیشنهادی آخر', missing: [],
      evidence: [{ field: 'amountRaw', source: 'message', quote: '۸۰۰ میلیون تومان' }]
    }
  ];
}

function inboxState(overrides = {}) {
  const messages = [
    fixtures.message({ id: 1, customer: '12', kind: 'text', text: 'معرفی حساب مصنوعی', status: 'review', intent: 'account', mode: 'live', file: true, revision: 0, proposals: proposals(1) }),
    fixtures.message({ id: 2, customer: '12', kind: 'photo', text: 'فیش مصنوعی', status: 'review', intent: 'receipt', mode: 'live', file: true, revision: 0 }),
    fixtures.message({ id: 3, customer: '12', kind: 'text', text: 'پیام تعیین‌وضعیت‌شده', status: 'ignored', intent: 'ordinary', mode: 'live' }),
    fixtures.message({ id: 4, customer: '21', kind: 'text', text: 'پیام دارای درخواست', status: 'review', intent: 'account', mode: 'live', revision: 0 }),
    fixtures.message({ id: 5, customer: '21', kind: 'text', text: 'پیام با پیوست ناموفق', status: 'review', intent: 'account', mode: 'live', mediaState: 'failed', retryAt: '2026-01-15T14:25:00Z' })
  ];
  return fixtures.baseState({
    messages,
    receiveRequests: [fixtures.receiveRequest({ id: 1, messageId: 4 })],
    ...overrides
  });
}

(async () => {
  const result = h.createResult(NAME);
  const staticServer = await h.startStatic();
  const browser = await h.launch();
  try {
    await result.test('show-all-filter', async () => {
      const api = fixtures.createApi({ state: inboxState(), config: { proposalFilling: true } });
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      assert.equal(await page.locator('.panel tbody tr').count(), 4, 'ignored message hidden by default');
      const filter = page.getByLabel('نمایش پیام‌های تعیین وضعیت‌شده');
      await filter.check();
      assert.equal(await page.locator('.panel tbody tr').count(), 5, 'show-all reveals the ignored message');
      await filter.uncheck();
      assert.equal(await page.locator('.panel tbody tr').count(), 4);
      result.screen('shell:owner', 'panel:owner:inbox');
      await controls.crawlScreen(page, ['shell:owner', 'panel:owner:inbox'], manifest, { record: result.record });
      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-11');
    });

    await result.test('manual-intake', async () => {
      const api = fixtures.createApi({
        state: inboxState(),
        handlers: {
          'POST /api/intake/manual': ctx => {
            api.state.messages.push(fixtures.message({
              id: 99, customer: ctx.body.customer, kind: 'manual', text: ctx.body.text, source: ctx.body.source,
              sentAt: ctx.body.sentAt, mode: 'manual', status: 'review', intent: 'account', revision: 0
            }));
            return ctx.json({ id: 99 });
          }
        }
      });
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      await page.getByText('ورود دستی مدرک', { exact: true }).click();
      await page.getByLabel('شناسهٔ گروه').fill('-1201');
      await page.getByLabel('کد مشتری').fill('21');
      await page.getByLabel('منبع مدرک').fill('مدرک آزمایشی دستی');
      await page.getByLabel('زمان اصلی با اختلاف ساعت').fill('۱۴۰۴/۱۰/۲۵ ۱۷:۵۵:۰۰+۰۳:۳۰');
      await page.getByLabel('متن مدرک').fill('متن مصنوعی ورود دستی');
      await page.getByLabel('اصل پیوست').setInputFiles({ name: 'synthetic.png', mimeType: 'image/png', buffer: fixtures.TINY_PNG });
      await page.getByRole('button', { name: 'ثبت برای بررسی', exact: true }).click();
      await page.getByRole('heading', { name: 'پیام #99 · مشتری 21', exact: true }).waitFor();
      const call = api.lastCall('POST', '/api/intake/manual');
      assert.deepEqual(
        { ...call.body, contentBase64: undefined },
        {
          chatId: '-1201', customer: '21', source: 'مدرک آزمایشی دستی',
          sentAt: '2026-01-15T17:55:00+03:30', text: 'متن مصنوعی ورود دستی',
          contentBase64: undefined, mime: 'image/png'
        }
      );
      assert.equal(call.body.contentBase64, fixtures.TINY_PNG.toString('base64'));
      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-10');
    });

    await result.test('open-close-detail', async () => {
      const api = fixtures.createApi({ state: inboxState(), config: { proposalFilling: true } });
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      await page.locator('.panel tbody tr').filter({ hasText: '#1' }).getByRole('button', { name: 'بررسی', exact: true }).click();
      await page.getByRole('heading', { name: 'پیام #1 · مشتری 12', exact: true }).waitFor();
      assert.equal(await page.getByRole('heading', { name: 'اصل پیام', exact: true }).count(), 1);
      result.screen('shell:owner', 'panel:owner:inbox', 'panel:owner:inbox-detail');
      await controls.crawlScreen(page, ['shell:owner', 'panel:owner:inbox', 'panel:owner:inbox-detail'], manifest, { record: result.record });
      await page.getByRole('button', { name: 'بستن', exact: true }).click();
      await page.getByRole('heading', { name: 'پیام #1 · مشتری 12', exact: true }).waitFor({ state: 'hidden' });
      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-11');
    });

    await result.test('reanalyze-and-proposal-fill', async () => {
      const api = fixtures.createApi({
        state: inboxState(),
        config: { proposalFilling: true },
        handlers: { 'POST /api/message/1/analyse': ctx => ctx.json({ version: 3 }) }
      });
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      await page.locator('.panel tbody tr').filter({ hasText: '#1' }).getByRole('button', { name: 'بررسی', exact: true }).click();
      await page.getByRole('heading', { name: 'پیام #1 · مشتری 12', exact: true }).waitFor();
      // Proposal version select shows current version 2 and fills the draft.
      assert.equal(await page.getByLabel('نسخهٔ برداشت').inputValue(), '');
      await page.getByLabel('نسخهٔ برداشت').selectOption('1');
      await page.getByText('پرسش نسخهٔ یک', { exact: true }).first().waitFor();
      await page.getByRole('button', { name: 'استفاده از پرسش پیشنهادی', exact: true }).click();
      assert.equal(await page.getByLabel('پرسش اپراتور').inputValue(), 'پرسش پیشنهادی آخر');
      await page.getByRole('button', { name: 'تحلیل دوباره متن', exact: true }).click();
      await page.getByText('نتیجه تحلیل به‌روز شد.', { exact: true }).waitFor();
      assert.ok(api.lastCall('POST', '/api/message/1/analyse'), 'analyse called');
      await page.getByLabel('نسخهٔ برداشت').selectOption('');
      await page.getByRole('button', { name: 'استفاده از مقادیر پیشنهادی', exact: true }).click();
      assert.equal(await page.getByLabel('مبلغ درخواست').inputValue(), '800000000');
      assert.equal(await page.getByLabel('شناسهٔ مقصد').inputValue(), 'DEMO-4821');
      assert.equal(await page.locator('.form-grid input[name=day]').first().inputValue(), '2026-01-15');
      assert.equal(await page.getByLabel('سررسید درخواست').inputValue(), '۱۴۰۴/۱۰/۲۵');
      h.assertClean(page);
      await page.context().close();
    });

    await result.test('question-form', async () => {
      const api = fixtures.createApi({
        state: inboxState(),
        handlers: { 'POST /api/question': ctx => ctx.json({ ok: true }) }
      });
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      await page.locator('.panel tbody tr').filter({ hasText: '#1' }).getByRole('button', { name: 'بررسی', exact: true }).click();
      await page.getByLabel('پرسش اپراتور').fill('پرسش آزمایشی');
      await page.getByRole('button', { name: 'ارسال پرسش به همان گروه', exact: true }).click();
      await page.getByText('پرسش در پاسخ به پیام اصلی ارسال شد.', { exact: true }).waitFor();
      assert.deepEqual(api.lastCall('POST', '/api/question').body, { messageId: 1, text: 'پرسش آزمایشی' });
      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-12');
    });

    await result.test('account-draft', async () => {
      const api = fixtures.createApi({
        state: inboxState(),
        handlers: { 'POST /api/receive-requests': ctx => ctx.json({ id: 7 }) }
      });
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      await page.locator('.panel tbody tr').filter({ hasText: '#1' }).getByRole('button', { name: 'بررسی', exact: true }).click();
      await page.getByLabel('مبلغ درخواست').fill('۱۲۳۱');
      await page.getByLabel('واحد مبلغ').selectOption('irr');
      await page.getByLabel('سررسید درخواست').fill('۱۴۰۴/۱۰/۲۵');
      await page.getByLabel('حداقل سهم (با واحد انتخابی)').fill('100');
      await page.getByLabel('حداکثر سهم (با واحد انتخابی)').fill('500');
      await page.getByLabel('تعداد سهم').fill('3');
      await page.getByLabel('روش انتقال').fill('روش آزمایشی');
      await page.getByLabel('منشأ مبلغ، سررسید و حدود').fill('فرم مصنوعی');
      await page.getByLabel('اجازهٔ تقسیم').check();
      await page.getByLabel('نوع شناسه').selectOption('iban');
      await page.getByLabel('شناسهٔ مقصد').fill('IR119870000000000000000007');
      await page.getByLabel('منشأ شناسه').fill('مدرک شناسه');
      await page.getByLabel('نام صاحب حساب', { exact: true }).fill('صاحب مستقل');
      await page.getByLabel('منشأ نام صاحب حساب').fill('مدرک صاحب حساب');
      await page.getByLabel('بانک در مدرک معرفی').fill('بانک نمونه');
      await page.getByRole('button', { name: 'ثبت پیش‌نویس', exact: true }).click();
      await page.getByText('پیش‌نویس درخواست حساب ثبت شد.', { exact: true }).waitFor();
      const body = api.lastCall('POST', '/api/receive-requests').body;
      assert.deepEqual(body, {
        kind: 'iban', actualOwner: 'صاحب مستقل', ownerSource: 'مدرک صاحب حساب',
        identifierSource: 'مدرک شناسه', bank: 'بانک نمونه', unit: 'irr', source: 'فرم مصنوعی',
        fieldSources: {}, messageId: 1, sourceRevision: 0, identifier: 'IR119870000000000000000007',
        due: '2026-01-15', amount: '۱۲۳۱', minimum: '100', maximum: '500', split: true,
        count: 3, method: 'روش آزمایشی'
      });
      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-13');
    });

    await result.test('receipt-detail', async () => {
      const api = fixtures.createApi({
        state: inboxState(),
        handlers: {
          'POST /api/message/2/analyse-receipt': ctx => ctx.json({ version: 1 }),
          'GET /api/state': ctx => ctx.json({
            ...api.config, state: api.state
          })
        }
      });
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      await page.locator('.panel tbody tr').filter({ hasText: '#2' }).getByRole('button', { name: 'بررسی', exact: true }).click();
      await page.getByRole('heading', { name: 'پیام #2 · مشتری 12', exact: true }).waitFor();
      result.screen('shell:owner', 'panel:owner:inbox', 'panel:owner:inbox-receipt-detail');
      await controls.crawlScreen(page, ['shell:owner', 'panel:owner:inbox', 'panel:owner:inbox-receipt-detail'], manifest, { record: result.record });
      await page.getByRole('button', { name: 'خواندن دوباره فیش', exact: true }).click();
      await page.getByText('نسخهٔ خوانش ثبت شد.', { exact: true }).waitFor();
      assert.ok(api.lastCall('POST', '/api/message/2/analyse-receipt'));
      await page.getByRole('button', { name: 'باز کردن صف بررسی فیش', exact: true }).click();
      await page.getByRole('heading', { name: 'صف بررسی فیش', exact: true }).waitFor();
      h.assertClean(page);
      await page.context().close();
    });

    await result.test('attachment-download-and-retry', async () => {
      const api = fixtures.createApi({
        state: inboxState(),
        handlers: {
          'POST /api/message/5/retry-original': ctx => ctx.json({ ok: true })
        }
      });
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      await page.locator('.panel tbody tr').filter({ hasText: '#1' }).getByRole('button', { name: 'بررسی', exact: true }).click();
      await page.getByRole('heading', { name: 'پیام #1 · مشتری 12', exact: true }).waitFor();
      const [download] = await Promise.all([
        page.waitForEvent('download'),
        page.getByRole('button', { name: 'دریافت اصل پیوست', exact: true }).click()
      ]);
      assert.equal(download.suggestedFilename(), 'synthetic.bin');
      await page.getByRole('button', { name: 'بستن', exact: true }).click();

      await page.locator('.panel tbody tr').filter({ hasText: '#5' }).getByRole('button', { name: 'بررسی', exact: true }).click();
      await page.getByRole('heading', { name: 'پیام #5 · مشتری 21', exact: true }).waitFor();
      result.screen('shell:owner', 'panel:owner:inbox', 'panel:owner:inbox-failed-media');
      await controls.crawlScreen(page, ['shell:owner', 'panel:owner:inbox', 'panel:owner:inbox-failed-media'], manifest, { record: result.record });
      await page.getByRole('button', { name: 'دریافت دوبارهٔ اصل پیوست', exact: true }).click();
      await page.getByText('پیوست به صف دریافت برگشت.', { exact: true }).waitFor();
      assert.ok(api.lastCall('POST', '/api/message/5/retry-original'));
      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-12');
    });

    await result.test('open-request-detail', async () => {
      const api = fixtures.createApi({ state: inboxState(), config: { allocationEnabled: true } });
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      await page.locator('.panel tbody tr').filter({ hasText: '#4' }).getByRole('button', { name: 'بررسی', exact: true }).click();
      await page.getByRole('heading', { name: 'پیام #4 · مشتری 21', exact: true }).waitFor();
      result.screen('shell:owner', 'panel:owner:inbox', 'panel:owner:inbox-requested-detail');
      await controls.crawlScreen(page, ['shell:owner', 'panel:owner:inbox', 'panel:owner:inbox-requested-detail'], manifest, { record: result.record });
      await page.getByRole('button', { name: 'دیدن درخواست حساب', exact: true }).click();
      await page.getByRole('heading', { name: 'درخواست‌های حساب', exact: true }).waitFor();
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
