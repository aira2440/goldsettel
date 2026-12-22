'use strict';
// 01-login-roles.cjs — UX-B4 skeleton (login -> inbox renders) plus the controls
// crawler self-check. UX-B5 fills the remaining login/role/approval tests here.
const assert = require('node:assert/strict');
const h = require('./lib/harness.cjs');
const fixtures = require('./lib/fixtures.cjs');
const controls = require('./lib/controls.cjs');
const manifest = require('./manifest.cjs');

const NAME = '01-login-roles';

(async () => {
  const result = h.createResult(NAME);
  const staticServer = await h.startStatic();
  const browser = await h.launch();
  try {
    await result.test('login-correct-key', async () => {
      const api = fixtures.createApi({
        state: { messages: [fixtures.message()] }
      });
      const page = await h.panelPage(browser, {
        fixture: api,
        baseUrl: staticServer.url,
        login: false
      });
      await page.getByLabel('کلید دسترسی پنل').waitFor();
      result.screen('login');
      await controls.crawlScreen(page, ['login'], manifest, {
        record: result.record,
        openDetails: false
      });

      await h.login(page);
      await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      assert.equal(
        await page.getByRole('button', { name: 'صف پیام‌ها', exact: true }).getAttribute('aria-current'),
        'page'
      );
      result.screen('shell:owner', 'panel:owner:inbox');
      await controls.crawlScreen(page, ['shell:owner', 'panel:owner:inbox'], manifest, {
        record: result.record
      });
      assert.ok(await page.getByRole('button', { name: 'بررسی', exact: true }).isVisible());
      h.assertClean(page);
      await page.context().close();
    });

    await result.test('controls-selfcheck', async () => {
      const api = fixtures.createApi();
      const page = await h.panelPage(browser, {
        fixture: api,
        baseUrl: staticServer.url,
        login: false
      });
      await page.getByLabel('کلید دسترسی پنل').waitFor();

      const collected = await controls.collect(page);
      assert.ok(collected.length > 0, 'collect() must return rendered controls');
      assert.ok(
        collected.every(control => typeof control.name === 'string' && control.name.length > 0),
        'every collected control must have an accessible name'
      );

      assert.throws(
        () => controls.checkManifest(collected, []),
        /empty/i,
        'checkManifest must reject an empty manifest'
      );
      assert.throws(
        () => controls.checkManifest(
          [{ name: 'کنترل ناموجود در فهرست', kind: 'button' }],
          [{ screen: 'login', name: 'ورود', kind: 'submit', test: '01-login-roles#login-correct-key' }]
        ),
        /Manifest mismatch/,
        'checkManifest must reject an unmatched rendered control'
      );
      assert.doesNotThrow(
        () => controls.checkManifest(collected, controls.entriesForScreens(manifest, ['login']), manifest.IGNORES, ['login']),
        'login screen must match the manifest'
      );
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
