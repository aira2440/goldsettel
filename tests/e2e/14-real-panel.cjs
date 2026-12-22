'use strict';
// 14-real-panel.cjs — BS-42: real-panel smoke against the compiled server fixture.
// Runs only when GOLDSETTLE_E2E_REAL=1 and GOLDSETTLE_TEST_PANEL are set (see run-all.cjs).
// No route interception: requests go to the loopback compiled panel with synthetic fixture data.
const assert = require('node:assert/strict');
const h = require('./lib/harness.cjs');
const manifest = require('./manifest.cjs');

const NAME = '14-real-panel';
const panel = process.env.GOLDSETTLE_TEST_PANEL;
const token = process.env.GOLDSETTLE_TEST_PANEL_TOKEN || 'a'.repeat(64);

(async () => {
  const result = h.createResult(NAME);
  if (process.env.GOLDSETTLE_E2E_REAL !== '1' || !panel) {
    console.log(`${NAME}: skipped (set GOLDSETTLE_E2E_REAL=1 and GOLDSETTLE_TEST_PANEL)`);
    return;
  }
  assert.match(panel, /^http:\/\/127\.0\.0\.1:[0-9]+$/, 'GOLDSETTLE_TEST_PANEL must be loopback');
  const probe = await fetch(panel + '/api/state', { headers: { Authorization: 'Bearer ' + token } });
  assert.equal(probe.status, 200, 'fixture token is accepted by the compiled panel');
  const environment = await probe.json();
  const role = environment.role || 'owner';
  const browser = await h.launch();
  try {
    await result.test('real-panel-smoke', async () => {
      const context = await browser.newContext({ viewport: { width: 1440, height: 900 }, locale: 'fa-IR' });
      const page = await context.newPage();
      const failures = { pageErrors: [], consoleErrors: [], external: [] };
      page.on('pageerror', error => failures.pageErrors.push(String(error.message)));
      page.on('console', message => {
        if (message.type() !== 'error') return;
        const text = message.text();
        // Initial token-less GET /api/state probe returns 401 by design; resource load logs are expected.
        if (/^Failed to load resource/i.test(text)) return;
        failures.consoleErrors.push(text);
      });
      page.on('request', request => {
        const url = new URL(request.url());
        if (['data:', 'blob:', 'about:'].includes(url.protocol)) return;
        if (!['127.0.0.1', 'localhost'].includes(url.hostname)) failures.external.push(request.url());
      });

      await page.goto(panel + '/');
      await page.getByLabel('کلید دسترسی پنل', { exact: true }).fill(token);
      await page.getByRole('button', { name: 'ورود', exact: true }).click();
      await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      assert.equal(await page.locator('html').getAttribute('dir'), 'rtl');
      assert.equal(await page.locator('.rail-shell .rail').count(), 1, 'rail rendered');
      assert.ok(await page.locator('.flow-ribbon .ribbon-step').count() > 0, 'ribbon rendered');
      await page.evaluate(() => document.fonts.ready);
      assert.equal(await page.evaluate(() => document.fonts.check('14px Vazirmatn')), true, 'Vazirmatn font loaded');

      // Visit every tab visible to the fixture role.
      for (const tab of manifest.ROLE_TABS[role] || manifest.ROLE_TABS.owner) {
        await page.locator('.rail-nav .rail-link').filter({ hasText: tab }).click();
        await page.waitForFunction(label => document.querySelector('.topbar-crumb strong')?.textContent.trim() === label, tab);
        await page.getByRole('heading', { name: tab, level: 2, exact: true }).waitFor();
        assert.equal(await page.locator('.rail-link[aria-current="page"]').count(), 1, `${tab}: single current tab`);
        const wide = await h.overflow(page);
        assert.equal(wide.overflow, false, `${tab}: page-level horizontal overflow ${wide.sw} > ${wide.iw}`);
        await page.waitForTimeout(100);
      }

      // Open one inbox row when the synthetic fixture has a message.
      await page.locator('.rail-nav .rail-link').filter({ hasText: 'صف پیام‌ها' }).click();
      await page.getByRole('heading', { name: 'صف پیام‌ها', level: 2, exact: true }).waitFor();
      const rows = page.getByRole('button', { name: 'بررسی', exact: true });
      if (await rows.count() > 0) {
        await rows.first().click();
        await page.getByRole('heading', { name: /^پیام #[0-9]+ · مشتری / }).waitFor();
        await page.getByRole('button', { name: 'بستن', exact: true }).click();
      } else {
        console.log(`${NAME}: fixture inbox is empty; inbox row open not exercised`);
      }

      assert.deepEqual(failures, { pageErrors: [], consoleErrors: [], external: [] });
      result.screen('real-panel:smoke');
      result.scenario('BS-42');
      await context.close();
    });

    result.write();
    console.log(`${NAME}: ${result.passed}/${result.total} passed`);
  } catch (error) {
    console.error(error);
    process.exitCode = 1;
    console.log(`${NAME}: ${result.passed}/${result.total} passed`);
  } finally {
    await browser.close();
  }
})();
