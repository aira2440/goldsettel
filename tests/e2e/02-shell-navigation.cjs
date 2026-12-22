'use strict';
// 02-shell-navigation.cjs — BS-06..BS-09: rail navigation and titles, ribbon steps,
// theme persistence, desktop rail collapse and the mobile drawer.
const assert = require('node:assert/strict');
const h = require('./lib/harness.cjs');
const fixtures = require('./lib/fixtures.cjs');
const controls = require('./lib/controls.cjs');
const manifest = require('./manifest.cjs');

const NAME = '02-shell-navigation';
const RIBBON_TABS = {
  'پیام‌های دریافتی': 'صف پیام‌ها',
  'درخواست‌های تازه': 'درخواست‌های حساب',
  'دستورها': 'دستورهای پرداخت',
  'اسناد ماک': 'صف بررسی فیش',
  'تسویهٔ ماک': 'داشبورد تسویه'
};

(async () => {
  const result = h.createResult(NAME);
  const staticServer = await h.startStatic();
  const browser = await h.launch();
  const ownerFixture = () => fixtures.createApi({
    state: { messages: [fixtures.message()] }
  });
  try {
    await result.test('navigate-all-tabs', async () => {
      for (const role of ['owner', 'operator', 'accountant']) {
        const api = fixtures.createApi({
          config: { role },
          state: { messages: [fixtures.message()] }
        });
        const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
        await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
        for (const tab of manifest.ROLE_TABS[role]) {
          await page.locator('.rail-nav .rail-link').filter({ hasText: tab }).click();
          assert.equal(await page.locator('.rail-link[aria-current="page"]').count(), 1, `${role} ${tab}: one current`);
          assert.equal(
            (await page.locator('.rail-link[aria-current="page"] .rail-label').innerText()).trim(),
            tab
          );
          assert.equal((await page.locator('.topbar-crumb strong').innerText()).trim(), tab);
        }
        // Return to inbox (initial panel state) and verify the shell + inbox controls.
        await page.locator('.rail-nav .rail-link').filter({ hasText: 'صف پیام‌ها' }).click();
        result.screen(`shell:${role}`, `panel:${role}:inbox`);
        await controls.crawlScreen(page, [`shell:${role}`, `panel:${role}:inbox`], manifest, { record: result.record });
        h.assertClean(page);
        await page.context().close();
      }
      result.scenario('BS-06');
    });

    await result.test('ribbon-navigation', async () => {
      for (const role of ['owner', 'accountant']) {
        const api = fixtures.createApi({ config: { role }, state: { messages: [fixtures.message()] } });
        const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
        await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
        const labels = await page.locator('.ribbon-step').allTextContents();
        assert.equal(labels.length, manifest.RIBBON[role].length, `${role} ribbon steps`);
        for (const label of manifest.RIBBON[role]) {
          assert.ok(labels.some(text => text.includes(label)), `${role} ribbon shows ${label}`);
        }
        if (role === 'accountant') {
          assert.ok(!labels.some(text => text.includes('درخواست‌های تازه')));
          assert.ok(!labels.some(text => text.includes('اسناد ماک')));
        }
        for (const label of manifest.RIBBON[role]) {
          await page.locator('.ribbon-step').filter({ hasText: label }).click();
          assert.equal((await page.locator('.topbar-crumb strong').innerText()).trim(), RIBBON_TABS[label]);
        }
        h.assertClean(page);
        await page.context().close();
      }
      result.scenario('BS-07');
    });

    await result.test('rail-collapse-desktop', async () => {
      const api = ownerFixture();
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      const toggle = page.locator('.rail-toggle');
      assert.equal(await toggle.getAttribute('aria-label'), 'جمع کردن منو');
      await toggle.click();
      assert.equal(await page.locator('.app.rail-collapsed').count(), 1);
      assert.equal(await toggle.getAttribute('aria-label'), 'باز کردن منو');
      await toggle.click();
      assert.equal(await page.locator('.app.rail-collapsed').count(), 0);
      assert.equal(await toggle.getAttribute('aria-label'), 'جمع کردن منو');
      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-09');
    });

    await result.test('theme-toggle-persist', async () => {
      const api = ownerFixture();
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      await page.getByRole('button', { name: 'تغییر روشنایی', exact: true }).click();
      assert.equal(await page.locator('html').getAttribute('data-theme'), 'dark');
      assert.equal(await page.evaluate(() => localStorage.getItem('gs-theme')), 'dark');
      await page.reload();
      await page.getByLabel('کلید دسترسی پنل').waitFor();
      assert.equal(await page.locator('html').getAttribute('data-theme'), 'dark');
      assert.equal(await page.evaluate(() => localStorage.getItem('gs-theme')), 'dark');
      await h.login(page);
      await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      await page.getByRole('button', { name: 'تغییر روشنایی', exact: true }).click();
      assert.equal(await page.locator('html').getAttribute('data-theme'), 'light');
      assert.equal(await page.evaluate(() => localStorage.getItem('gs-theme')), 'light');
      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-08');
    });

    await result.test('mobile-drawer', async () => {
      const api = ownerFixture();
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url, width: 390, height: 844 });
      await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      const burger = page.locator('.nav-burger');
      assert.ok(await burger.isVisible(), 'burger visible at mobile width');
      assert.equal(await page.locator('.rail').isVisible(), false, 'rail hidden until drawer opens');

      await burger.click();
      await page.waitForFunction(() => document.querySelector('.app')?.classList.contains('rail-open'));
      assert.ok(await page.locator('.rail').isVisible(), 'drawer opened');
      result.screen('shell:owner', 'panel:owner:inbox');
      await controls.crawlScreen(page, ['shell:owner', 'panel:owner:inbox'], manifest, { record: result.record });

      await page.locator('.rail-nav .rail-link').filter({ hasText: 'دستورهای پرداخت' }).click();
      await page.waitForFunction(() => !document.querySelector('.app')?.classList.contains('rail-open'));
      assert.equal((await page.locator('.topbar-crumb strong').innerText()).trim(), 'دستورهای پرداخت');

      await burger.click();
      await page.waitForFunction(() => document.querySelector('.app')?.classList.contains('rail-open'));
      await page.locator('.rail-scrim').click({ position: { x: 20, y: 400 } });
      await page.waitForFunction(() => !document.querySelector('.app')?.classList.contains('rail-open'));

      await burger.click();
      await page.waitForFunction(() => document.querySelector('.app')?.classList.contains('rail-open'));
      await page.keyboard.press('Escape');
      await page.waitForFunction(() => !document.querySelector('.app')?.classList.contains('rail-open'));
      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-09');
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
