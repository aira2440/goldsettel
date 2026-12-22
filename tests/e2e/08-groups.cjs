'use strict';
// 08-groups.cjs — BS-26..BS-27: group link code creation and binding revoke, plus the
// sender allow-list and customer-sender access forms.
const assert = require('node:assert/strict');
const h = require('./lib/harness.cjs');
const fixtures = require('./lib/fixtures.cjs');
const controls = require('./lib/controls.cjs');
const manifest = require('./manifest.cjs');

const NAME = '08-groups';

function groupsState(overrides = {}) {
  return fixtures.baseState({
    owner: 101,
    groups: [{ customer: '12', title: 'گروه نمونه', chatId: -1201, chatIdText: '-1201', memberIds: ['301', '302'] }],
    bindings: [{ chatId: -1201, chatIdText: '-1201', revokedAt: null }],
    ...overrides
  });
}

function createGroupsApi(options = {}) {
  const api = fixtures.createApi({
    state: groupsState(options.state),
    config: { role: 'owner', ...(options.config || {}) },
    handlers: {
      'POST /api/link': ctx => ctx.json({ code: 'ABC123' }),
      'POST /api/allow': ctx => ctx.empty(204),
      'POST /api/customer-sender': ctx => ctx.empty(204),
      'POST /api/binding/revoke': ctx => {
        const binding = api.state.bindings.find(item => String(item.chatIdText ?? item.chatId) === String(ctx.body.chatId));
        if (binding) binding.revokedAt = '2026-01-15T15:00:00Z';
        return ctx.json({ revoked: true });
      },
      ...(options.handlers || {})
    }
  });
  return api;
}

async function openGroups(page) {
  await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
  await page.locator('.rail-nav .rail-link').filter({ hasText: 'اتصال گروه‌ها' }).click();
  await page.getByRole('heading', { name: 'اتصال گروه‌ها', exact: true }).waitFor();
}

function customerCard(page, code) {
  return page.locator('article').filter({ has: page.getByRole('heading', { name: `مشتری ${code}`, exact: true }) });
}

(async () => {
  const result = h.createResult(NAME);
  const staticServer = await h.startStatic();
  const browser = await h.launch();
  try {
    await result.test('groups-link-and-revoke', async () => {
      const api = createGroupsApi();
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await openGroups(page);
      await page.getByText('اپراتور ثبت شده', { exact: true }).waitFor();
      await page.getByText('گروه نمونه', { exact: false }).first().waitFor();
      await page.getByText('اعضای ثبت‌شده: 301، 302', { exact: true }).waitFor();

      result.screen('shell:owner', 'panel:owner:groups');
      await controls.crawlScreen(page, ['shell:owner', 'panel:owner:groups'], manifest, { record: result.record });

      // Create a link code for customer 21.
      const second = customerCard(page, '21');
      await second.getByLabel('شناسه عددی گروه', { exact: true }).fill('-2101');
      await second.getByRole('button', { name: 'ساخت کد اتصال', exact: true }).click();
      await page.getByText('/bind ABC123', { exact: true }).waitFor();
      const link = api.lastCall('POST', '/api/link');
      assert.deepEqual(link.body, { customer: '21', chatId: '-2101' });

      // Revoke the existing group binding of customer 12.
      const first = customerCard(page, '12');
      await first.getByRole('button', { name: 'لغو اتصال', exact: true }).click();
      await page.getByText('اتصال لغو شد.', { exact: true }).waitFor();
      assert.deepEqual(api.lastCall('POST', '/api/binding/revoke').body, { chatId: '-1201' });
      await first.getByText('گروه نمونه', { exact: false }).waitFor({ state: 'hidden' });

      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-26');
    });

    await result.test('groups-sender-and-bindings', async () => {
      const api = createGroupsApi();
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await openGroups(page);
      const card = customerCard(page, '12');

      // Allow-list membership with Persian digits, numeric role and role clear.
      await card.getByLabel('شناسه عددی تلگرام', { exact: true }).fill('۳۰۵');
      await card.locator('select[name=role]').selectOption('2');
      await card.getByRole('button', { name: 'ثبت عضویت', exact: true }).click();
      await page.getByText('عضویت به‌روز شد.', { exact: true }).waitFor();
      let allow = api.callsFor('POST', '/api/allow');
      assert.equal(allow.length, 1);
      assert.deepEqual(allow[0].body, { chatId: '-1201', userId: '305', role: 2 });
      assert.match(allow[0].body.chatId, /^-1201$/);

      await card.getByLabel('شناسه عددی تلگرام', { exact: true }).fill('306');
      await card.locator('select[name=role]').selectOption('');
      await card.getByRole('button', { name: 'ثبت عضویت', exact: true }).click();
      await page.waitForFunction(() => true);
      allow = api.callsFor('POST', '/api/allow');
      assert.equal(allow.length, 2);
      assert.deepEqual(allow[1].body, { chatId: '-1201', userId: '306', role: null });

      // Customer-sender access revocation then grant.
      await card.getByLabel('شناسهٔ فرستندهٔ مشتری', { exact: true }).fill('۹۰۰۱');
      await card.locator('select[name=senderAccess]').selectOption('revoke');
      await card.getByRole('button', { name: 'ثبت دسترسی فرستنده', exact: true }).click();
      await page.getByText('دسترسی فرستنده به‌روز شد.', { exact: true }).waitFor();
      let sender = api.callsFor('POST', '/api/customer-sender');
      assert.equal(sender.length, 1);
      assert.deepEqual(sender[0].body, { chatId: '-1201', userId: '9001', enabled: false });

      await card.getByLabel('شناسهٔ فرستندهٔ مشتری', { exact: true }).fill('9002');
      await card.locator('select[name=senderAccess]').selectOption('grant');
      await card.getByRole('button', { name: 'ثبت دسترسی فرستنده', exact: true }).click();
      await page.waitForFunction(() => true);
      sender = api.callsFor('POST', '/api/customer-sender');
      assert.equal(sender.length, 2);
      assert.deepEqual(sender[1].body, { chatId: '-1201', userId: '9002', enabled: true });
      h.assertClean(page);
      await page.context().close();

      // Without a registered owner the link form is disabled and the operator note is shown.
      const noOwnerApi = createGroupsApi({ state: { owner: 0, bindings: [] } });
      const noOwner = await h.panelPage(browser, { fixture: noOwnerApi, baseUrl: staticServer.url });
      await openGroups(noOwner);
      await noOwner.getByText('اپراتور ثبت نشده', { exact: true }).waitFor();
      await noOwner.getByText('در حالت تلگرام، فرمان خصوصی اپراتور را از پنجره اجرا بگیرید.', { exact: true }).waitFor();
      assert.equal(await noOwner.getByRole('button', { name: 'ساخت کد اتصال', exact: true }).first().isDisabled(), true);
      assert.equal(await noOwner.getByRole('button', { name: 'ساخت کد اتصال', exact: true }).last().isDisabled(), true);
      await noOwner.getByText('گروه نمونه', { exact: false }).waitFor({ state: 'hidden' });
      h.assertClean(noOwner);
      await noOwner.context().close();
      result.scenario('BS-27');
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
