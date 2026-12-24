'use strict';
// 10-manager-dashboard.cjs — BS-35..BS-36: manager dashboard period filter, metric cards,
// drill-down table and pagination, empty state, policy command preview → confirm with
// the independent approval prompt, audio transcript fallback, and the manager branch
// shell (no rail/ribbon, theme toggle, dashboard + settlement only).
const assert = require('node:assert/strict');
const h = require('./lib/harness.cjs');
const fixtures = require('./lib/fixtures.cjs');
const controls = require('./lib/controls.cjs');
const manifest = require('./manifest.cjs');

const NAME = '10-manager-dashboard';

async function waitForCall(api, method, path, predicate, label) {
  for (let attempt = 0; attempt < 160; attempt += 1) {
    const found = api.callsFor(method, path).find(call => predicate(call));
    if (found) return found;
    await new Promise(resolve => setTimeout(resolve, 50));
  }
  throw new Error(`timed out waiting for ${method} ${path}${label ? ` (${label})` : ''}`);
}

function dashboardBase(overrides = {}) {
  return fixtures.emptyDashboard({
    role: 'owner',
    codes: ['12', '21'],
    commandAvailable: true,
    completion: { percent: 50, completed: 1, total: 2 },
    completionValue: { creditedIrr: 5000, assignedIrr: 10000 },
    turnoverIrr: 1231,
    outstandingIrr: 500,
    exposureIrr: 100,
    creditedPendingIrr: 100,
    independentlyCollectedIrr: 100,
    onTime: { percent: 96, completed: 96, total: 100 },
    customerDelay: { samples: 2, unknown: 1, meanSeconds: 10, medianSeconds: 9 },
    serverDelay: { samples: 3, unknown: 0, meanSeconds: 5, medianSeconds: 4 },
    operatorRechecks: { completed: 1, total: 2 },
    creditIrr: 1231,
    unknownDue: 0,
    limits: [{
      version: 3, customer: '0012', due: '2026-01-15', maximumIrr: 1231,
      minimumCreditIrr: 100, active: true, recordedAt: '2026-01-15T10:00:00Z'
    }],
    partial: 1,
    cancelled: 2,
    unknownTiming: 3,
    selectedExceptions: 5,
    selectedNonPayment: 6,
    selectedIncomplete: 7,
    delivery: { sent: 2, pending: 1 },
    operatorActions: { claim: 4 },
    ...overrides
  });
}

function previewResponse() {
  return {
    preview: 'preview-token-1',
    rule: {
      action: 1,
      scope: { customer: '0012', due: '2026-01-15' },
      effectiveFrom: '2026-01-15T10:00:00Z',
      expiresAt: '2026-01-15T18:00:00Z',
      payer: null,
      maximumIrr: null,
      minimumCreditIrr: null,
      extendedDue: null
    },
    confirmBefore: '2026-01-15T14:30:00Z',
    baseVersion: 3,
    requestCount: 2,
    pendingOrderCount: 1
  };
}

function createDashboardApi(options = {}) {
  const base = options.dashboard ?? dashboardBase();
  const api = fixtures.createApi({
    state: options.manager ? null : fixtures.baseState({ messages: [fixtures.message()] }),
    config: { role: options.manager ? 'manager' : 'owner' },
    handlers: {
      'GET /api/dashboard': ctx => {
        const metric = ctx.query.metric || null;
        const page = Number(ctx.query.page || 1);
        const totalCases = metric ? (metric === 'incomplete_pair' ? 0 : 25) : 0;
        const cases = metric && totalCases ? [
          { metric, id: 'case-11', instructionId: 'GS-11', status: 'pending', amountIrr: '1231', at: '2026-01-15T14:25:00Z', ageSeconds: 120 },
          { metric, id: 'case-12', instructionId: null, status: 'claimed', amountIrr: null, at: '2026-01-15T14:26:00Z', ageSeconds: 60 }
        ] : [];
        return ctx.json({
          ...base, role: options.manager ? 'manager' : 'owner', codes: base.codes, metric, page, pageSize: 20,
          totalCases, cases
        });
      },
      'GET /api/manager-reports': ctx => ctx.json({ reports: options.reports ?? [] }),
      'POST /api/policies/text-preview': ctx => {
        if (ctx.body.text === 'خطا') return ctx.json({ error: 'فرمان نامعتبر است.' }, 400);
        return ctx.json(previewResponse());
      },
      'POST /api/policies/voice-transcript': ctx => ctx.json({ state: 'unavailable' }),
      'POST /api/policies/confirm': ctx => {
        if (!ctx.call.approval) {
          return ctx.json({
            approvalRequired: true,
            approval: {
              id: 'apr-pol', action: 'ثبت سیاست', command: '/approve policy-synthetic',
              expires: new Date(Date.now() + 180000).toISOString()
            }
          }, 403);
        }
        return ctx.json({ version: 4 });
      },
      ...(options.handlers || {})
    }
  });
  return api;
}

async function openOwnerDashboard(page) {
  await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
  await page.locator('.rail-nav .rail-link').filter({ hasText: 'داشبورد تسویه' }).click();
  await page.getByRole('heading', { name: 'داشبورد تسویه', exact: true }).waitFor();
  await page.getByText('۵۰٪', { exact: true }).waitFor();
}

(async () => {
  const result = h.createResult(NAME);
  const staticServer = await h.startStatic();
  const browser = await h.launch();
  try {
    await result.test('dashboard-period-drilldown', async () => {
      const api = createDashboardApi();
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await openOwnerDashboard(page);

      // Core dashboard + policy form controls match the manifest.
      result.screen('shell:owner', 'dashboard:core', 'panel:owner:dashboard');
      await controls.crawlScreen(page, ['shell:owner', 'dashboard:core', 'panel:owner:dashboard'], manifest, {
        record: result.record
      });
      // Metric values, delays and policy limit text render with Persian digits.
      await page.getByText('۵۰٪', { exact: true }).waitFor();
      await page.getByText('پرداخت و ارسال در مهلت ۹۶٪ · ۹۶ از ۱۰۰ نمونهٔ دارای زمان', { exact: true }).waitFor();
      await page.getByText('تطبیق در بازبینی اپراتور ۱ از ۲ تلاش', { exact: true }).waitFor();
      await page.getByText('کد 0012 · سررسید ۱۴۰۴/۱۰/۲۵', { exact: false }).first().waitFor();

      // Period filter: Persian date inputs become Gregorian ISO query parameters.
      await page.getByLabel('کد مشتری', { exact: true }).selectOption('12');
      await page.getByLabel('از تاریخ تهران', { exact: true }).fill('۱۴۰۴/۱۰/۲۵');
      await page.getByLabel('تا تاریخ تهران', { exact: true }).fill('۱۴۰۴/۱۰/۲۶');
      await page.getByRole('button', { name: 'اعمال بازه', exact: true }).click();
      const period = await waitForCall(api, 'GET', '/api/dashboard', call =>
        call.query.customer === '12' && call.query.from === '2026-01-15' && call.query.to === '2026-01-16');
      assert.equal(period.query.metric, undefined);
      await page.getByText('۵۰٪', { exact: true }).waitFor();

      // Drill-down metric card → table, page 1 → next page → previous page.
      await page.getByRole('button', { name: 'دستورهای باز', exact: true }).click();
      const detail = page.getByRole('region', { name: 'جزئیات داشبورد', exact: true });
      await detail.getByRole('heading', { name: 'دستورهای باز · ۲۵', exact: true }).waitFor();
      assert.equal(await detail.getByRole('row').count(), 3, 'header + two case rows');
      await detail.getByText('GS-11', { exact: true }).waitFor();
      assert.equal(await page.getByRole('button', { name: 'صفحهٔ قبل', exact: true }).count(), 0);
      result.screen('dashboard:metric-p1');
      await controls.crawlScreen(page, ['shell:owner', 'dashboard:core', 'panel:owner:dashboard', 'dashboard:metric-p1'], manifest, {
        record: result.record
      });
      await page.getByRole('button', { name: 'صفحهٔ بعد', exact: true }).click();
      await waitForCall(api, 'GET', '/api/dashboard', call => call.query.metric === 'outstanding' && call.query.page === '2');
      await page.getByRole('button', { name: 'صفحهٔ قبل', exact: true }).waitFor();
      assert.equal(await page.getByRole('button', { name: 'صفحهٔ بعد', exact: true }).count(), 0);
      result.screen('dashboard:metric-p2');
      await controls.crawlScreen(page, ['shell:owner', 'dashboard:core', 'panel:owner:dashboard', 'dashboard:metric-p2'], manifest, {
        record: result.record
      });
      await page.getByRole('button', { name: 'صفحهٔ قبل', exact: true }).click();
      await waitForCall(api, 'GET', '/api/dashboard', call => call.query.metric === 'outstanding' && call.query.page === '1');

      // Second drill-down button (turnover) and the empty-state period detail.
      await page.getByRole('button', { name: 'پرداخت‌های گردش', exact: true }).click();
      await detail.getByRole('heading', { name: 'گردش تأییدشده · ۲۵', exact: true }).waitFor();
      await page.getByRole('button', { name: 'جفت‌های ناتمام · ۷', exact: true }).click();
      await waitForCall(api, 'GET', '/api/dashboard', call => call.query.metric === 'incomplete_pair');
      await detail.getByRole('heading', { name: 'جفت‌های ناتمام · ۰', exact: true }).waitFor();
      await detail.getByText('موردی در بازه پیدا نشد.', { exact: true }).waitFor();

      // Owner tab shows no policy section when the command is unavailable.
      const closed = createDashboardApi({ dashboard: dashboardBase({ commandAvailable: false }) });
      const reader = await h.panelPage(browser, { fixture: closed, baseUrl: staticServer.url });
      await reader.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      await reader.locator('.rail-nav .rail-link').filter({ hasText: 'داشبورد تسویه' }).click();
      await reader.getByText('۵۰٪', { exact: true }).waitFor();
      await reader.locator('.rail-link').filter({ hasText: 'دستورهای پرداخت' }).waitFor();
      assert.equal(await reader.getByRole('heading', { name: 'پیشنهاد فرمان مدیر', exact: true }).count(), 0);
      await reader.context().close();

      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-35');
    });

    await result.test('policy-preview-confirm', async () => {
      const api = createDashboardApi();
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      const dialogs = [];
      page.on('dialog', async dialog => {
        dialogs.push({ type: dialog.type(), defaultValue: dialog.defaultValue(), message: dialog.message() });
        await dialog.accept(dialog.defaultValue());
      });
      await openOwnerDashboard(page);
      await page.getByRole('heading', { name: 'پیشنهاد فرمان مدیر', exact: true }).waitFor();

      // Audio attachment shows the player and transcript button; local transcript unavailable.
      await page.getByLabel('فایل صوتی', { exact: true }).setInputFiles({
        name: 'synthetic.ogg', mimeType: 'audio/ogg', buffer: Buffer.from('local synthetic audio fixture')
      });
      await page.locator('audio[aria-label="بازشنوی فرمان صوتی"]').waitFor();
      await page.getByRole('button', { name: 'خواندن صوت با متن‌خوان محلی', exact: true }).click();
      await page.getByText('متن‌خوان محلی آماده نیست. پس از شنیدن صوت، متن فرمان را وارد کنید.', { exact: true }).waitFor();
      const voice = api.lastCall('POST', '/api/policies/voice-transcript');
      assert.equal(voice.body.mime, 'audio/ogg');
      assert.equal(voice.body.contentBase64, Buffer.from('local synthetic audio fixture').toString('base64'));

      // Preview error path.
      await page.locator('textarea').first().fill('خطا');
      await page.getByRole('button', { name: 'پیش‌نمایش فرمان', exact: true }).click();
      await page.getByRole('alert').filter({ hasText: 'فرمان نامعتبر است.' }).waitFor();
      assert.equal(api.lastCall('POST', '/api/policies/text-preview').body.text, 'خطا');

      // Valid preview shows rule scope, Persian dates and counts.
      const command = 'توقف‌تخصیص 0012 2026-01-15 2026-01-15T10:00+03:30 2026-01-15T18:00+03:30';
      await page.locator('textarea').first().fill(command);
      await page.getByRole('button', { name: 'پیش‌نمایش فرمان', exact: true }).click();
      const preview = page.getByRole('region', { name: 'پیش‌نمایش فرمان', exact: true });
      await preview.getByRole('heading', { name: 'توقف تخصیص', exact: true }).waitFor();
      await preview.getByText('۱۴۰۴/۱۰/۲۵', { exact: true }).waitFor();
      await preview.getByText('نسخهٔ پایه ۳ · ۲ درخواست و ۱ دستور در صف', { exact: true }).waitFor();
      assert.equal(api.lastCall('POST', '/api/policies/text-preview').body.text, command);

      result.screen('dashboard:policy-preview');
      await controls.crawlScreen(page, ['shell:owner', 'dashboard:core', 'panel:owner:dashboard', 'dashboard:policy-preview'], manifest, {
        record: result.record
      });

      // Confirm goes through the independent approval prompt and retries with the header.
      const dashboardLoads = api.callsFor('GET', '/api/dashboard').length;
      await page.getByRole('button', { name: 'تأیید مستقل و ثبت سیاست', exact: true }).click();
      await preview.waitFor({ state: 'hidden' });
      for (let attempt = 0; attempt < 100 && api.callsFor('GET', '/api/dashboard').length <= dashboardLoads; attempt += 1) {
        await new Promise(resolve => setTimeout(resolve, 50));
      }
      assert.ok(api.callsFor('GET', '/api/dashboard').length > dashboardLoads, 'dashboard reloads after policy confirm');
      const confirms = api.callsFor('POST', '/api/policies/confirm');
      assert.equal(confirms.length, 2);
      assert.deepEqual(confirms.map(call => call.approval), [null, 'apr-pol']);
      assert.deepEqual(confirms[0].body, { preview: 'preview-token-1' });
      assert.deepEqual(confirms[1].body, { preview: 'preview-token-1' });
      assert.equal(dialogs.length, 1);
      assert.equal(dialogs[0].type, 'prompt');
      assert.equal(dialogs[0].defaultValue, '/approve policy-synthetic');
      assert.match(dialogs[0].message, /ثبت سیاست/);
      assert.equal(await preview.count(), 0, 'preview closes after a successful confirm');

      // U03: the confirmation notice survives the dashboard refresh and a real page reload until dismissed.
      const notice = page.getByRole('region', { name: 'اعلان سیاست مدیر', exact: true });
      await notice.getByRole('status').filter({ hasText: 'نسخهٔ سیاست ثبت شد · ۴' }).waitFor();
      await page.reload();
      await h.login(page, 'a'.repeat(64));
      await openOwnerDashboard(page);
      await notice.getByRole('status').filter({ hasText: 'نسخهٔ سیاست ثبت شد · ۴' }).waitFor();
      await page.getByRole('button', { name: 'بستن اعلان', exact: true }).click();
      await notice.waitFor({ state: 'hidden' });
      await page.reload();
      await h.login(page, 'a'.repeat(64));
      await openOwnerDashboard(page);
      assert.equal(await notice.count(), 0, 'dismissed notice stays hidden after another reload');

      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-36');
    });

    await result.test('manager-branch-shell-and-dashboard', async () => {
      const api = createDashboardApi({ manager: true, dashboard: dashboardBase({ role: 'manager', commandAvailable: false }) });
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await page.getByRole('heading', { name: 'داشبورد تسویه', exact: true }).waitFor();
      await page.getByRole('heading', { name: 'بستن روز و موارد زمانی', exact: true }).waitFor();
      await page.getByText('۵۰٪', { exact: true }).waitFor();
      assert.equal(await page.locator('.rail-shell').count(), 0, 'manager branch has no rail');
      assert.equal(await page.locator('.rail-link').count(), 0);
      assert.equal(await page.locator('.flow-ribbon').count(), 0, 'manager branch has no ribbon');

      // Theme toggle exists and persists.
      const toggle = page.getByRole('button', { name: 'تغییر روشنایی', exact: true });
      await toggle.click();
      assert.equal(await page.locator('html').getAttribute('data-theme'), 'dark');
      assert.equal(await page.evaluate(() => localStorage.getItem('gs-theme')), 'dark');
      result.screen('manager-shell', 'dashboard:core');
      await controls.crawlScreen(page, ['manager-shell', 'dashboard:core'], manifest, { record: result.record });

      // Period filter works on the manager branch too.
      await page.getByLabel('کد مشتری', { exact: true }).selectOption('21');
      await page.getByLabel('از تاریخ تهران', { exact: true }).fill('۱۴۰۴/۱۰/۲۵');
      await page.getByRole('button', { name: 'اعمال بازه', exact: true }).click();
      const period = await waitForCall(api, 'GET', '/api/dashboard', call => call.query.customer === '21' && call.query.from === '2026-01-15');
      assert.equal(period.query.to, undefined);

      h.assertClean(page);
      await page.context().close();
    });

    await result.test('dashboard-gap-metrics-and-daily-report', async () => {
      const dailyReport = {
        key: 'report:2026-01-15:104', day: '2026-01-15', recipient: 104, recipientRole: 'manager', status: 'sent',
        message: 901, queuedAt: '2026-01-15T14:30:00Z', text: 'گزارش روزانهٔ تسویهٔ 2026-01-15',
        payload: {
          day: '2026-01-15', scope: 'scoped', customers: ['12'],
          metrics: [
            { key: 'due', count: 50, amountIrr: '5000000490', ids: [] },
            { key: 'outstanding', count: 2, amountIrr: '15', ids: ['49', '50'] }
          ]
        }
      };
      const api = createDashboardApi({
        dashboard: dashboardBase({ duplicateSuspected: 2, overpaymentSurplus: 1, overpaymentSurplusIrr: '5000', overdue: 1, overdueIrr: '100' }),
        reports: [dailyReport]
      });
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await openOwnerDashboard(page);
      const reportSection = page.getByRole('region', { name: 'گزارش روزانهٔ مدیر', exact: true });
      await reportSection.getByRole('heading', { name: 'گزارش روزانهٔ مدیر', exact: true }).waitFor();
      await reportSection.getByText('ارسال‌شده', { exact: true }).waitFor();
      await reportSection.getByText('۱۴۰۴/۱۰/۲۵', { exact: true }).waitFor();
      await reportSection.getByText('سررسید ۵۰ · ۵۰۰٬۰۰۰٬۰۴۹ تومان', { exact: true }).waitFor();
      await reportSection.getByText('مانده ۲ · ۱٫۵ تومان', { exact: true }).waitFor();

      const detail = page.getByRole('region', { name: 'جزئیات داشبورد', exact: true });
      await page.getByRole('button', { name: 'فیش‌های مشکوک به تکراری', exact: true }).click();
      await waitForCall(api, 'GET', '/api/dashboard', call => call.query.metric === 'duplicate_suspected');
      await detail.getByRole('heading', { name: 'فیش‌های مشکوک به تکراری · ۲۵', exact: true }).waitFor();
      await page.getByRole('button', { name: 'مازاد پرداخت', exact: true }).click();
      await waitForCall(api, 'GET', '/api/dashboard', call => call.query.metric === 'overpayment_surplus');
      await detail.getByRole('heading', { name: 'مازاد پرداخت · ۲۵', exact: true }).waitFor();
      await page.getByRole('button', { name: 'بدهی سررسیدگذشته', exact: true }).click();
      await waitForCall(api, 'GET', '/api/dashboard', call => call.query.metric === 'overdue');
      await detail.getByRole('heading', { name: 'بدهی سررسیدگذشته · ۲۵', exact: true }).waitFor();
      result.screen('dashboard:core');
      await controls.crawlScreen(page, ['shell:owner', 'dashboard:core', 'panel:owner:dashboard', 'dashboard:metric-p1'], manifest, {
        record: result.record
      });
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
