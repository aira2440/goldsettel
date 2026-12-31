'use strict';
// 12-states-and-errors.cjs — BS-40: every empty-state text, role-hidden sections,
// long LTR/RTL bdi values without page overflow, API 400/403/500 errors shown in .error
// without crashing, busy disabled state under a delayed response (no duplicate submit),
// refresh poll updates and refreshError banner recovery.
const assert = require('node:assert/strict');
const h = require('./lib/harness.cjs');
const fixtures = require('./lib/fixtures.cjs');

const NAME = '12-states-and-errors';

async function waitForCall(api, method, path, predicate, label) {
  for (let attempt = 0; attempt < 160; attempt += 1) {
    const found = api.callsFor(method, path).find(call => predicate(call));
    if (found) return found;
    await new Promise(resolve => setTimeout(resolve, 50));
  }
  throw new Error(`timed out waiting for ${method} ${path}${label ? ` (${label})` : ''}`);
}

async function goto(page, tab) {
  await page.locator('.rail-nav .rail-link').filter({ hasText: tab }).click();
}

(async () => {
  const result = h.createResult(NAME);
  const staticServer = await h.startStatic();
  const browser = await h.launch();
  try {
    await result.test('empty-states-and-role-gating', async () => {
      const longToken = 'IR' + '0'.repeat(120) + '9';
      const api = fixtures.createApi({
        state: {
          owner: 101,
          messages: [fixtures.message({ id: 1, customer: '12', text: 'پیام با شناسهٔ طولانی ' + longToken })],
          orders: [fixtures.order({ id: 1, payer: '0021', receiver: '0012', payerChat: -2101 })],
          entries: [{
            messageId: 1, debtDoc: longToken, creditDoc: 'CREDIT-' + longToken, debtor: '0012',
            creditor: '0021', amount: 1231, evidenceChanged: false, quarantined: false
          }],
          activity: []
        },
        config: {
          reviewQueue: [],
          settlementDay: fixtures.defaultSettlementDay(),
          dashboard: fixtures.emptyDashboard({ role: 'owner' })
        }
      });
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();

      // Reviews, requests, settlement, activity empty texts.
      await goto(page, 'صف بررسی فیش');
      await page.getByText('فیشی در این محدوده نیست.', { exact: true }).waitFor();
      await goto(page, 'درخواست‌های حساب');
      await page.getByText('درخواستی ثبت نشده است.', { exact: true }).waitFor();
      await goto(page, 'بستن روز و موارد زمانی');
      await page.getByText('مورد زمانی ثبت نشده است.', { exact: true }).waitFor();
      await goto(page, 'سابقه ارسال و دریافت');
      await page.getByText('رویدادی ثبت نشده است.', { exact: true }).waitFor();

      // D01U S-02 trades empty state + review list (fixture default: no trades).
      await goto(page, 'معاملات و ارزش‌گذاری');
      await page.getByText('هنوز معامله‌ای ثبت نشده است', { exact: true }).waitFor();
      await page.getByText('مورد مشابهی برای بررسی انسانی ثبت نشده است.', { exact: true }).waitFor();
      // Orders table with long bdi values stays inside the page.
      await goto(page, 'دستورهای پرداخت');
      await page.getByText(longToken, { exact: true }).first().waitFor();
      const wide = await h.overflow(page);
      assert.equal(wide.overflow, false, `long bdi overflow at 1440: ${wide.sw} > ${wide.iw}`);

      // Customers list empty state.
      const customersApi = fixtures.createApi({
        state: {},
        config: { customers: { items: [], total: 0, page: 1, pageSize: 15 } }
      });
      const customersPage = await h.panelPage(browser, { fixture: customersApi, baseUrl: staticServer.url });
      await customersPage.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      await goto(customersPage, 'مدیریت مشتریان');
      await customersPage.getByText('مشتری یافت نشد.', { exact: true }).waitFor();
      await customersPage.getByText('صفحه 1 · 0 مشتری', { exact: true }).waitFor();
      assert.equal(await customersPage.getByRole('button', { name: 'قبلی', exact: true }).isDisabled(), true);
      assert.equal(await customersPage.getByRole('button', { name: 'بعدی', exact: true }).isDisabled(), true);
      h.assertClean(customersPage);
      await customersPage.context().close();

      // Empty inbox queue text (separate fixture with no messages).
      const emptyApi = fixtures.createApi({ state: {} });
      const emptyPage = await h.panelPage(browser, { fixture: emptyApi, baseUrl: staticServer.url });
      await emptyPage.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      await emptyPage.getByText('برای شروع یک گروه متصل کنید یا نمونه آفلاین را بارگذاری کنید.', { exact: true }).waitFor();
      await goto(emptyPage, 'دستورهای پرداخت');
      await emptyPage.getByText('دستوری ثبت نشده است.', { exact: true }).waitFor();
      await goto(emptyPage, 'داشبورد تسویه');
      await emptyPage.getByRole('heading', { name: 'داشبورد تسویه', exact: true }).waitFor();
      assert.equal(await emptyPage.getByRole('heading', { name: 'پیشنهاد فرمان مدیر', exact: true }).count(), 0);
      h.assertClean(emptyPage);
      await emptyPage.context().close();

      // Role gating: sections outside the role stay hidden.
      const accountantApi = fixtures.createApi({ config: { role: 'accountant' }, state: { messages: [fixtures.message()] } });
      const accountant = await h.panelPage(browser, { fixture: accountantApi, baseUrl: staticServer.url });
      await accountant.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      for (const hidden of ['مدیریت مشتریان', 'کاربران و دسترسی پنل', 'اتصال گروه‌ها', 'سابقه ارسال و دریافت', 'هشدار صف', 'صف بررسی فیش', 'درخواست‌های حساب', 'بستن روز و موارد زمانی']) {
        assert.equal(await accountant.locator('.rail-link').filter({ hasText: hidden }).count(), 0, `accountant must not see ${hidden}`);
      }
      assert.equal(await accountant.locator('summary').filter({ hasText: 'ورود دستی مدرک' }).count(), 0, 'accountant has no manual intake');
      h.assertClean(accountant);
      await accountant.context().close();

      const operatorApi = fixtures.createApi({ config: { role: 'operator' }, state: { messages: [fixtures.message()] } });
      const operator = await h.panelPage(browser, { fixture: operatorApi, baseUrl: staticServer.url });
      await operator.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      for (const hidden of ['مدیریت مشتریان', 'کاربران و دسترسی پنل', 'اتصال گروه‌ها', 'سابقه ارسال و دریافت', 'هشدار صف']) {
        assert.equal(await operator.locator('.rail-link').filter({ hasText: hidden }).count(), 0, `operator must not see ${hidden}`);
      }
      assert.equal(await operator.getByRole('button', { name: 'بارگذاری نمونه آفلاین', exact: true }).count(), 0, 'operator has no offline sample');
      h.assertClean(operator);
      await operator.context().close();

      h.assertClean(page);
      await page.context().close();
    });

    await result.test('api-errors-and-busy-submit', async () => {
      let mode = '400';
      let release = null;
      let stateFail = false;
      const state = fixtures.baseState({
        messages: [fixtures.message({ id: 1, customer: '12', text: 'پیام آزمایشی اول' })]
      });
      const api = fixtures.createApi({
        state,
        handlers: {
          'POST /api/demo': async ctx => {
            if (mode === 'delay') {
              await new Promise(resolve => { release = resolve; });
              return ctx.json({ id: 1 });
            }
            if (mode === '400') return ctx.json({ error: 'درخواست نامعتبر است.' }, 400);
            if (mode === '403') return ctx.json({ error: 'دسترسی مجاز نیست.' }, 403);
            if (mode === '500') return ctx.json({ error: 'خطای سرور آزمایشی' }, 500);
            return ctx.json({ id: 1 });
          },
          'POST /api/question': ctx => ctx.json({ error: 'متن پرسش نامعتبر است.' }, 400),
          'GET /api/state': ctx => stateFail ? ctx.json({ error: 'خطای موقت' }, 503) : undefined
        }
      });
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      const offline = page.getByRole('button', { name: 'بارگذاری نمونه آفلاین', exact: true });

      // 400, 403 and 500 responses surface in .error without crashing.
      await offline.click();
      await page.locator('.error').filter({ hasText: 'درخواست نامعتبر است.' }).waitFor();
      mode = '403';
      await offline.click();
      await page.locator('.error').filter({ hasText: 'دسترسی مجاز نیست.' }).waitFor();
      mode = '500';
      await offline.click();
      await page.locator('.error').filter({ hasText: 'خطای سرور آزمایشی' }).waitFor();
      assert.equal(await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).count(), 1, 'panel still rendered after errors');
      assert.equal(api.callsFor('POST', '/api/demo').length, 3);

      // Error inside the inbox detail form (400 on question submit).
      await page.getByRole('button', { name: 'بررسی', exact: true }).click();
      await page.getByRole('heading', { name: 'پیام #1 · مشتری 12', exact: true }).waitFor();
      await page.getByLabel('پرسش اپراتور', { exact: true }).fill('پرسش نامعتبر');
      await page.getByRole('button', { name: 'ارسال پرسش به همان گروه', exact: true }).click();
      await page.locator('.error').filter({ hasText: 'متن پرسش نامعتبر است.' }).waitFor();
      assert.equal(api.lastCall('POST', '/api/question').body.messageId, 1);

      // Delayed response: busy disables the control; a forced click cannot duplicate the call.
      mode = 'delay';
      await offline.click();
      await page.waitForFunction(() => Array.from(document.querySelectorAll('button'))
        .find(button => button.textContent === 'بارگذاری نمونه آفلاین')?.disabled === true);
      assert.equal(await offline.isDisabled(), true, 'control disabled while busy');
      await page.waitForTimeout(200);
      assert.equal(api.callsFor('POST', '/api/demo').length, 4, 'no duplicate submit while busy');
      release();
      await page.getByRole('heading', { name: 'پیام #1 · مشتری 12', exact: true }).waitFor();
      await page.waitForFunction(() => !Array.from(document.querySelectorAll('button'))
        .find(button => button.textContent === 'بارگذاری نمونه آفلاین')?.disabled);
      assert.equal(api.callsFor('POST', '/api/demo').length, 4);

      // Refresh poll picks up new state data without any user action.
      state.messages.push(fixtures.message({ id: 2, customer: '21', text: 'پیام آزمایشی دوم' }));
      await page.waitForFunction(() => document.body.innerText.includes('پیام آزمایشی دوم'), null, { timeout: 12000 });
      assert.ok(api.callsFor('GET', '/api/state').length >= 2, 'state was polled again');

      // refreshError banner appears and clears on recovery.
      stateFail = true;
      const banner = page.getByText('وضعیت پنل به‌روز نیست؛ آخرین داده نمایش داده می‌شود.', { exact: true });
      await banner.waitFor({ timeout: 12000 });
      stateFail = false;
      await banner.waitFor({ state: 'hidden', timeout: 12000 });

      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-40');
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
