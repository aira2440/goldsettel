'use strict';
// 01-login-roles.cjs — BS-01..BS-05: login validation, role visibility, session loss,
// poll failure/recovery and the independent-approval prompt protocol.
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
      result.scenario('BS-01');
    });

    await result.test('login-invalid-key', async () => {
      const api = fixtures.createApi();
      const page = await h.panelPage(browser, {
        fixture: api,
        baseUrl: staticServer.url,
        login: false
      });
      const input = page.getByLabel('کلید دسترسی پنل');
      await input.waitFor();
      const submit = page.getByRole('button', { name: 'ورود', exact: true });

      await submit.click();
      await page.waitForTimeout(100);
      assert.equal(await input.evaluate(element => element.validity.valueMissing), true, 'empty key blocked');
      assert.equal(page.failures.auth.length, 0, 'no request without a key');

      await input.fill('b'.repeat(63));
      assert.equal(await input.evaluate(element => element.validity.tooShort), true, 'short key blocked');
      await submit.click();
      await page.waitForTimeout(100);
      assert.equal(page.failures.auth.length, 0, 'short key did not reach the API');

      await input.fill('b'.repeat(64));
      await submit.click();
      await page.waitForTimeout(400);
      assert.ok(await input.isVisible(), 'wrong 64-char key keeps the login form');
      assert.ok(page.failures.auth.includes('GET /api/state'), 'wrong key reached the API and got 401');
      // The intentional 401 from the wrong key is expected; clear it before assertClean.
      page.resetFailures();
      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-01');
    });

    await result.test('role-visibility', async () => {
      for (const [role, shell, panel] of [
        ['owner', 'shell:owner', 'panel:owner:inbox'],
        ['operator', 'shell:operator', 'panel:operator:inbox'],
        ['accountant', 'shell:accountant', 'panel:accountant:inbox']
      ]) {
        const api = fixtures.createApi({
          config: { role },
          state: { messages: [fixtures.message()] }
        });
        const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
        await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
        const tabs = await page.locator('.rail-nav .rail-link .rail-label').allTextContents();
        assert.deepEqual([...tabs].map(text => text.trim()).sort(), [...manifest.ROLE_TABS[role]].sort(), `${role} tabs`);
        result.screen(shell, panel);
        await controls.crawlScreen(page, [shell, panel], manifest, { record: result.record });
        h.assertClean(page);
        await page.context().close();
      }
      const managerApi = fixtures.createApi({ state: null, config: { role: 'manager' } });
      const manager = await h.panelPage(browser, { fixture: managerApi, baseUrl: staticServer.url });
      await manager.getByRole('heading', { name: 'داشبورد تسویه', exact: true }).waitFor();
      await manager.getByRole('heading', { name: 'بستن روز و موارد زمانی', exact: true }).waitFor();
      assert.equal(await manager.locator('.rail-shell').count(), 0);
      assert.equal(await manager.locator('.rail-link').count(), 0);
      h.assertClean(manager);
      await manager.context().close();
      result.scenario('BS-02');
    });

    await result.test('session-loss', async () => {
      let deny = false;
      const api = fixtures.createApi({
        state: { messages: [fixtures.message()] },
        handlers: {
          'GET /api/state': ctx => deny ? ctx.json({ error: 'نشست منقضی شد.' }, 401) : undefined
        }
      });
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      deny = true;
      await page.getByLabel('کلید دسترسی پنل').waitFor({ timeout: 12000 });
      deny = false;
      await h.login(page);
      await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-03');
    });

    await result.test('poll-failure-recovery', async () => {
      let fail = false;
      const api = fixtures.createApi({
        state: { messages: [fixtures.message()] },
        handlers: {
          'GET /api/state': ctx => fail ? ctx.json({ error: 'خطای موقت' }, 503) : undefined
        }
      });
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      fail = true;
      const banner = page.getByText('وضعیت پنل به‌روز نیست؛ آخرین داده نمایش داده می‌شود.', { exact: true });
      await banner.waitFor({ timeout: 12000 });
      fail = false;
      await banner.waitFor({ state: 'hidden', timeout: 12000 });
      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-04');
    });

    await result.test('approval-prompt', async () => {
      let dialogMode = 'cancel';
      let dialogs = 0;
      let approvalRetries = 0;
      const api = fixtures.createApi({
        state: { messages: [fixtures.message()] },
        handlers: {
          'POST /api/demo': ctx => {
            if (!ctx.call.approval) {
              return ctx.json({
                approvalRequired: true,
                approval: { id: 'apr-1', action: 'تأیید نمونه', command: '/approve synthetic' }
              }, 403);
            }
            approvalRetries += 1;
            if (approvalRetries === 1) return ctx.json({ approvalPending: true }, 403);
            return ctx.json({ id: 1 });
          },
          'POST /api/approvals/apr-1/cancel': ctx => ctx.empty(204)
        }
      });
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      page.on('dialog', async dialog => {
        dialogs += 1;
        assert.equal(dialog.type(), 'prompt');
        assert.equal(dialog.defaultValue(), '/approve synthetic');
        if (dialogMode === 'cancel') await dialog.dismiss();
        else await dialog.accept();
      });
      await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();

      dialogMode = 'cancel';
      await page.getByRole('button', { name: 'بارگذاری نمونه آفلاین', exact: true }).click();
      await page.getByText('عملیات لغو شد.', { exact: true }).waitFor();
      assert.equal(dialogs, 1);
      assert.ok(api.lastCall('POST', '/api/approvals/apr-1/cancel'), 'cancel endpoint called');

      dialogMode = 'accept';
      await page.getByRole('button', { name: 'بارگذاری نمونه آفلاین', exact: true }).click();
      await page.getByRole('heading', { name: 'پیام #1 · مشتری 12', exact: true }).waitFor();
      const demoCalls = api.callsFor('POST', '/api/demo');
      assert.deepEqual(demoCalls.map(call => call.approval), [null, null, 'apr-1', 'apr-1']);
      assert.equal(dialogs, 3);
      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-05');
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
