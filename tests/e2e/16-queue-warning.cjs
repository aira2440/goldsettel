'use strict';
// 16-queue-warning.cjs — D09U (Q-17 S-12, Q-14 approved 2026-12-25) UI contract for the
// queue inactivity warning settings/audit screen (fixture-driven L1, supplementary only).
// Real browser -> compiled panel -> fixture API. The real browser -> API -> PostgreSQL
// acceptance is tests/e2e-real/48-queue-warning.cjs (E2E-D09U-1..4).
const assert = require('node:assert/strict');
const h = require('./lib/harness.cjs');
const fixtures = require('./lib/fixtures.cjs');
const controls = require('./lib/controls.cjs');
const manifest = require('./manifest.cjs');

const NAME = '16-queue-warning';
const TITLE = 'هشدار صف';
const SECTION = 'هشدار عدم فعالیت صف';
const VALIDATION = 'مدت هشدار باید عددی مثبت باشد.';
const SUCCESS = 'مدت هشدار عدم فعالیت صف ثبت شد.';
const CONFLICT = 'تنظیمات هشدار صف تغییر کرده است؛ اطلاعات را تازه کنید.';
const APPROVAL_DIRECTORY = 'dialog:queue-warning-approval';
const faNumber = new Intl.NumberFormat('fa-IR');

function createQueueWarningApi(options = {}) {
  const store = {
    warningMinutes: null, version: 0, updatedBy: '', updatedAt: null,
    history: [], warnings: [], previews: new Map(), nextPreview: 1
  };
  const settings = () => ({
    warningMinutes: store.warningMinutes, version: store.version, updatedBy: store.updatedBy,
    updatedAt: store.updatedAt, history: store.history.slice(), warnings: store.warnings.slice()
  });
  const api = fixtures.createApi({
    state: options.state === undefined ? fixtures.baseState({ messages: [fixtures.message()] }) : options.state,
    config: { role: options.role ?? 'owner' },
    handlers: options.handlers,
    handle: async ctx => {
      if (ctx.path === '/api/review/queue/settings' && ctx.method === 'GET') return ctx.json(settings());
      if (ctx.path === '/api/review/queue/settings/preview' && ctx.method === 'POST') {
        if (ctx.body?.expectedVersion !== store.version) return ctx.json({ error: 'conflict' }, 409);
        if ((ctx.body?.warningMinutes ?? 0) <= 0 && ctx.body?.warningMinutes !== null) return ctx.json({ error: VALIDATION }, 400);
        const preview = String(store.nextPreview++).padStart(8, '0') + '-1111-4111-8111-111111111111';
        store.previews.set(preview, ctx.body?.warningMinutes ?? null);
        return ctx.json({
          preview, warningMinutes: ctx.body?.warningMinutes ?? null, baseVersion: store.version,
          confirmBefore: '2026-01-16T12:00:00Z',
          current: { warningMinutes: store.warningMinutes, version: store.version, updatedBy: store.updatedBy, updatedAt: store.updatedAt }
        });
      }
      if (ctx.path === '/api/review/queue/settings/confirm' && ctx.method === 'POST') {
        if (!ctx.call.approval) {
          return ctx.json({
            approvalRequired: true,
            approval: {
              id: '22222222-2222-4222-8222-222222222222', action: 'ثبت مدت هشدار عدم فعالیت صف',
              command: '/approve ' + 'A'.repeat(32), expires: new Date(Date.now() + 300000).toISOString()
            }
          }, 403);
        }
        const preview = ctx.body?.preview;
        if (!store.previews.has(preview)) return ctx.json({ error: 'conflict' }, 409);
        const warningMinutes = store.previews.get(preview);
        store.previews.delete(preview);
        store.warningMinutes = warningMinutes ?? null;
        store.version += 1;
        store.updatedBy = '101';
        store.updatedAt = '2026-01-16T12:00:00Z';
        store.history.push({ warningMinutes: store.warningMinutes, version: store.version, updatedBy: store.updatedBy, updatedAt: store.updatedAt });
        return ctx.json({ warningMinutes: store.warningMinutes, version: store.version, updatedBy: store.updatedBy, updatedAt: store.updatedAt });
      }
      return undefined;
    }
  });
  return { api, store };
}

function recordMatched(result, page, screens) {
  return controls.recordMatched ? controls.recordMatched(result, page, screens) : null;
}

async function collectMatched(result, page, screens) {
  const visible = await controls.collect(page);
  const entries = controls.entriesForScreens(manifest, screens).filter(entry => entry.kind !== 'absent');
  const missing = [];
  for (const entry of entries) {
    if (visible.some(control => controls.matchesEntry(control, entry))) {
      result.record(`${entry.screen}|${entry.name instanceof RegExp ? entry.name.source : controls.normalize(entry.name)}`);
    } else missing.push(`${entry.screen}:${entry.name}`);
  }
  return missing;
}

async function openAuthority(page) {
  await page.locator('.rail-nav .rail-link').filter({ hasText: TITLE }).click();
  await page.getByRole('heading', { name: TITLE, level: 1, exact: true }).waitFor();
  await page.getByRole('heading', { name: SECTION, level: 2, exact: true }).waitFor();
}

(async () => {
  const result = h.createResult(NAME);
  const staticServer = await h.startStatic();
  const browser = await h.launch();
  try {
    await result.test('queue-warning-screen-controls', async () => {
      const { api, store } = createQueueWarningApi();
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      try {
        await openAuthority(page);
        await page.getByText('مدت هشدار تنظیم نشده است', { exact: true }).waitFor();
        result.screen('shell:owner', 'panel:owner:authority');
        assert.deepEqual(await collectMatched(result, page, ['panel:owner:authority']), [],
          'every authority-screen manifest control is rendered');
        const names = (await controls.collect(page)).map(control => control.name);
        assert.deepEqual(names.filter(name => /سقف|مبلغ|دوم/.test(name)), [], 'no authority-ceiling/value-based control names exist');
        assert.equal(await page.getByText('سقف‌های اختیار', { exact: true }).count(), 0, 'no authority-ceiling section');

        // Client validation: empty / invalid minute input never calls the preview API.
        await page.getByRole('button', { name: 'پیش‌نمایش تغییر', exact: true }).click();
        await page.getByText(VALIDATION, { exact: true }).waitFor();
        await page.getByLabel('مدت هشدار (دقیقه)', { exact: true }).fill('۰');
        await page.getByRole('button', { name: 'پیش‌نمایش تغییر', exact: true }).click();
        await page.getByText(VALIDATION, { exact: true }).waitFor();
        assert.equal(api.callsFor('POST', '/api/review/queue/settings/preview').length, 0, 'client validation blocks the preview API');

        // Preview → independent approval modal → confirm (version 1).
        await page.getByLabel('مدت هشدار (دقیقه)', { exact: true }).fill('۳۰');
        await page.getByRole('button', { name: 'پیش‌نمایش تغییر', exact: true }).click();
        const preview = page.getByRole('region', { name: 'پیش‌نمایش تغییر هشدار صف', exact: true });
        await preview.waitFor();
        assert.ok((await preview.innerText()).includes('مقدار جدید: ' + faNumber.format(30) + ' دقیقه'));
        assert.deepEqual(api.lastCall('POST', '/api/review/queue/settings/preview').body,
          { warningMinutes: 30, expectedVersion: 0 });
        await page.getByRole('button', { name: 'ثبت با تأیید مستقل', exact: true }).click();
        const dialog = page.getByRole('dialog', { name: 'تأیید مستقل عملیات', exact: true });
        await dialog.waitFor();
        await dialog.getByText('ثبت مدت هشدار عدم فعالیت صف').first().waitFor();
        assert.match(await dialog.locator('code').innerText(), /^\/approve A{32}$/);
        result.screen(APPROVAL_DIRECTORY);
        assert.deepEqual(await collectMatched(result, page, [APPROVAL_DIRECTORY]), [], 'approval dialog manifest controls are rendered');
        await dialog.getByRole('button', { name: 'تأیید کردم؛ ادامه عملیات', exact: true }).click();
        await page.getByText(SUCCESS, { exact: true }).waitFor();
        assert.equal(api.lastCall('POST', '/api/review/queue/settings/confirm').body?.preview?.length, 36);
        assert.equal(api.lastCall('POST', '/api/review/queue/settings/confirm').approval, '22222222-2222-4222-8222-222222222222');
        await page.getByText(faNumber.format(30) + ' دقیقه', { exact: true }).first().waitFor();
        assert.ok((await page.locator('.queue-warning-screen').innerText()).includes('نسخهٔ فعلی ' + faNumber.format(1)));

        // Disable with preview/confirm (version 2, unconfigured empty state returns).
        await page.getByLabel('غیرفعال کردن هشدار', { exact: true }).check();
        await page.getByRole('button', { name: 'پیش‌نمایش تغییر', exact: true }).click();
        await preview.waitFor();
        assert.ok((await preview.innerText()).includes('مقدار جدید: غیرفعال'));
        await page.getByRole('button', { name: 'ثبت با تأیید مستقل', exact: true }).click();
        await dialog.waitFor();
        await dialog.getByRole('button', { name: 'تأیید کردم؛ ادامه عملیات', exact: true }).click();
        await page.getByText('مدت هشدار تنظیم نشده است', { exact: true }).waitFor();
        await page.getByText('پیکربندی‌نشده', { exact: true }).waitFor();
        assert.ok((await page.locator('.queue-warning-screen').innerText()).includes('نسخهٔ فعلی ' + faNumber.format(2)));

        // Stale expectedVersion (another actor changed the setting) surfaces the 409 conflict copy;
        // «تازه‌سازی» reloads the real read model.
        store.warningMinutes = 5;
        store.version = 3;
        store.updatedBy = '103';
        store.updatedAt = '2026-01-16T13:00:00Z';
        store.history.push({ warningMinutes: 5, version: 3, updatedBy: '103', updatedAt: store.updatedAt });
        await page.getByLabel('غیرفعال کردن هشدار', { exact: true }).uncheck();
        await page.getByLabel('مدت هشدار (دقیقه)', { exact: true }).fill('10');
        await page.getByRole('button', { name: 'پیش‌نمایش تغییر', exact: true }).click();
        await page.getByText(CONFLICT, { exact: true }).waitFor();
        await page.getByRole('button', { name: 'تازه‌سازی', exact: true }).click();
        await page.getByText(faNumber.format(5) + ' دقیقه', { exact: true }).first().waitFor();
        assert.ok((await page.locator('.queue-warning-screen').innerText()).includes('نسخهٔ فعلی ' + faNumber.format(3)));
        h.assertClean(page);
      } finally { await page.context().close(); }
    });

    await result.test('queue-warning-manager-branch', async () => {
      const dashboard = fixtures.emptyDashboard({
        role: 'manager', codes: ['12', '21'], commandAvailable: false,
        completion: { percent: 50, completed: 1, total: 2 }
      });
      const api = fixtures.createApi({
        state: null,
        config: { role: 'manager' },
        handlers: {
          'GET /api/dashboard': ctx => ctx.json({ ...dashboard, role: 'manager', codes: ['12', '21'] })
        }
      });
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      try {
        await page.getByRole('heading', { name: 'داشبورد تسویه', exact: true }).waitFor();
        await page.getByRole('heading', { name: TITLE, level: 1, exact: true }).waitFor();
        await page.getByRole('heading', { name: SECTION, level: 2, exact: true }).waitFor();
        await page.getByText('مدت هشدار تنظیم نشده است', { exact: true }).waitFor();
        assert.equal(await page.locator('.rail-shell').count(), 0, 'manager branch has no rail');
        assert.equal(await page.locator('.rail-link').count(), 0);
        result.screen('manager-shell');
        await controls.crawlScreen(page, ['manager-shell', 'dashboard:core'], manifest, { record: result.record });
        assert.equal(await page.getByText('سقف‌های اختیار', { exact: true }).count(), 0, 'no authority-ceiling section');
        h.assertClean(page);
      } finally { await page.context().close(); }
    });

    await result.test('queue-warning-unauthorized', async () => {
      for (const role of ['operator', 'accountant']) {
        const api = fixtures.createApi({ config: { role }, state: { messages: [fixtures.message()] } });
        const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
        try {
          await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
          assert.equal(await page.locator('.rail-link').filter({ hasText: TITLE }).count(), 0, `${role} must not see ${TITLE}`);
          assert.equal(await page.getByRole('heading', { name: TITLE, level: 1, exact: true }).count(), 0);
          h.assertClean(page);
        } finally { await page.context().close(); }
      }
    });

    result.write();
    console.log(`${NAME}: ${result.passed}/${result.total} passed`);
  } catch (error) {
    console.error(error);
    process.exitCode = 1;
  } finally {
    await browser.close();
    await staticServer.close();
  }
})();
