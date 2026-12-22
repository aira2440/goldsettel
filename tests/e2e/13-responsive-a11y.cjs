'use strict';
// 13-responsive-a11y.cjs — BS-41: every role × visible tab at 1440/1024/768/390 has no
// page-level horizontal overflow and every rendered control has an accessible name;
// mobile drawer open/close (nav click, scrim, Escape); desktop collapse at 1280;
// keyboard-only Tab reaches rail buttons (focus-visible outline) and Enter activates them;
// html[dir=rtl].
const assert = require('node:assert/strict');
const h = require('./lib/harness.cjs');
const fixtures = require('./lib/fixtures.cjs');
const controls = require('./lib/controls.cjs');
const manifest = require('./manifest.cjs');

const NAME = '13-responsive-a11y';
const LONG_TEXT = 'متن طولانی آزمایشی برای بررسی سرریز جدول و کارت‌ها در پنل فارسی ' +
  'بدون هیچ داده واقعی و تنها با مقادیر مصنوعی تولیدشده برای آزمون چیدمان راست‌به‌چپ';
const LONG_LTR = 'IR' + '0'.repeat(80) + '9';

function richState() {
  return fixtures.baseState({
    owner: 101,
    messages: [
      fixtures.message({ id: 1, customer: '12', text: LONG_TEXT, status: 'review', intent: 'account' }),
      fixtures.message({ id: 2, customer: '21', text: 'فیش آزمایشی ' + LONG_LTR, kind: 'photo', intent: 'receipt', status: 'review' })
    ],
    orders: [
      fixtures.order({
        id: 1, receiver: '0012', payer: '0021', payerChat: -2101, day: '2026-01-15',
        instructionStatus: 'queued', allocationToman: '800000000', remainingToman: '800000000'
      })
    ],
    receiveRequests: [fixtures.receiveRequest({ id: 1, messageId: 2, status: 'draft' })],
    entries: [{
      messageId: 1, debtDoc: 'DEBT-' + LONG_LTR, creditDoc: 'CREDIT-' + LONG_LTR, debtor: '0012',
      creditor: '0021', amount: 1231, evidenceChanged: false, quarantined: false
    }],
    activity: [{ at: '2026-01-15T14:25:00Z', kind: 'order', chat: -1201, message: 51, outcome: 'sent' }],
    groups: [{ customer: '12', title: 'گروه آزمایشی', chatId: -1201, chatIdText: '-1201', memberIds: ['301', '302'] }],
    bindings: [{ chatId: -1201, chatIdText: '-1201', revokedAt: null }]
  });
}

function richConfig(role) {
  return {
    role,
    reviewQueue: [{
      messageId: 2, group: '-1201', customer: '21', slipId: 'slip-1', version: 1,
      sourceRevision: 0, readingVersion: 0, timing: 'late', readability: 'readable',
      booking: 'not_booked', collection: 'unknown', status: 'open', bank: 'بانک نمونه',
      amountIrr: '1231', day: '2026-01-15', canClaim: true, canEdit: false, canSubmit: false,
      fields: {}, history: [], transferTargets: [], tracking: '00041'
    }],
    settlementDay: fixtures.defaultSettlementDay(),
    dashboard: fixtures.emptyDashboard({ role }),
    customers: {
      items: [{
        id: '11111111-1111-4111-8111-111111111111', kimiaCode: '0012',
        displayName: 'مشتری آزمایشی با نام نمایشی بسیار طولانی برای بررسی چیدمان ' + LONG_LTR,
        mobile: '09120000000', type: 'Individual', status: 'ACTIVE', groupCount: 1,
        representativeCount: 0, requiresCompletion: false, lastActivity: '2026-01-15T14:25:00Z'
      }],
      total: 1, page: 1, pageSize: 15
    }
  };
}

function createRichApi(role) {
  return fixtures.createApi({
    config: richConfig(role),
    state: richState()
  });
}

function isMobileWidth(width) {
  return width <= 960;
}

async function goTab(page, tab, width) {
  if (isMobileWidth(width)) {
    const burger = page.locator('.nav-burger');
    await burger.waitFor({ state: 'visible' });
    if ((await burger.getAttribute('aria-expanded')) !== 'true') await burger.click();
    await page.locator('.rail').waitFor({ state: 'visible' });
  }
  await page.locator('.rail-nav .rail-link').filter({ hasText: tab }).click();
  await page.waitForFunction(label => document.querySelector('.topbar-crumb strong')?.textContent.trim() === label, tab);
  await page.getByRole('heading', { name: tab, level: 2, exact: true }).waitFor();
  await page.waitForTimeout(120);
}

(async () => {
  const result = h.createResult(NAME);
  const staticServer = await h.startStatic();
  const browser = await h.launch();
  try {
    await result.test('responsive-overflow-all-roles-tabs', async () => {
      const widths = [1440, 1024, 768, 390];
      const unnamed = [];
      for (const role of ['owner', 'operator', 'accountant']) {
        for (const width of widths) {
          const api = createRichApi(role);
          const page = await h.panelPage(browser, {
            fixture: api,
            baseUrl: staticServer.url,
            width,
            height: 900
          });
          await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
          assert.equal(await page.locator('html').getAttribute('dir'), 'rtl');
          if (isMobileWidth(width)) {
            assert.equal(await page.locator('.nav-burger').isVisible(), true, `${role}@${width}: burger visible`);
            assert.equal(await page.locator('.rail').isVisible(), false, `${role}@${width}: rail hidden before opening`);
          }
          for (const tab of manifest.ROLE_TABS[role]) {
            await goTab(page, tab, width);
            const wide = await h.overflow(page);
            assert.equal(wide.overflow, false, `${role} ${tab} @${width}: scrollWidth ${wide.sw} > ${wide.iw}`);
            // Every rendered control has a non-empty accessible name.
            const collected = await controls.collect(page);
            for (const control of collected) {
              if (!control.name || !control.name.trim()) {
                unnamed.push(`${role} ${tab} @${width}: ${control.kind}${control.nameAttr ? `[name=${control.nameAttr}]` : ''}`);
              }
            }
            if (isMobileWidth(width)) {
              // Drawer closed again after choosing a tab.
              assert.equal(await page.locator('.rail-open').count(), 0, `drawer closes after nav click @${width}`);
            }
          }
          h.assertClean(page);
          await page.context().close();
        }
      }
      assert.deepEqual(unnamed, [], `controls without accessible names: ${unnamed.join(' | ')}`);
      result.scenario('BS-41');
    });

    await result.test('drawer-and-desktop-collapse', async () => {
      // Mobile 390: drawer opens via burger, closes via scrim, Escape and nav click.
      const mobileApi = createRichApi('owner');
      const mobile = await h.panelPage(browser, { fixture: mobileApi, baseUrl: staticServer.url, width: 390, height: 844 });
      await mobile.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      const burger = mobile.locator('.nav-burger');
      await burger.waitFor({ state: 'visible' });
      assert.equal(await burger.getAttribute('aria-expanded'), 'false');
      assert.equal(await mobile.locator('.rail').isVisible(), false);

      await burger.click();
      await mobile.locator('.rail-open').waitFor();
      assert.equal(await burger.getAttribute('aria-expanded'), 'true');
      await mobile.locator('.rail').waitFor({ state: 'visible' });
      await mobile.locator('.rail-scrim').click({ position: { x: 20, y: 400 } });
      await mobile.locator('.rail-open').waitFor({ state: 'hidden' });
      assert.equal(await burger.getAttribute('aria-expanded'), 'false');

      await burger.click();
      await mobile.locator('.rail-open').waitFor();
      await mobile.keyboard.press('Escape');
      await mobile.locator('.rail-open').waitFor({ state: 'hidden' });
      await mobile.locator('.rail').waitFor({ state: 'hidden' });

      await burger.click();
      await mobile.locator('.rail-open').waitFor();
      await mobile.locator('.rail-nav .rail-link').filter({ hasText: 'دستورهای پرداخت' }).click();
      await mobile.locator('.rail-open').waitFor({ state: 'hidden' });
      assert.equal((await mobile.locator('.topbar-crumb strong').innerText()).trim(), 'دستورهای پرداخت');
      assert.equal((await h.overflow(mobile)).overflow, false);
      h.assertClean(mobile);
      await mobile.context().close();

      // Desktop 1280: rail visible, collapse toggles the class without overflow.
      const desktopApi = createRichApi('owner');
      const desktop = await h.panelPage(browser, { fixture: desktopApi, baseUrl: staticServer.url, width: 1280, height: 900 });
      await desktop.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      assert.equal(await desktop.locator('.nav-burger').isVisible(), false);
      assert.equal(await desktop.locator('.rail').isVisible(), true);
      assert.equal((await h.overflow(desktop)).overflow, false);
      const toggle = desktop.locator('.rail-toggle');
      assert.equal(await toggle.getAttribute('aria-label'), 'جمع کردن منو');
      await toggle.click();
      await desktop.locator('.app.rail-collapsed').waitFor();
      assert.equal(await toggle.getAttribute('aria-label'), 'باز کردن منو');
      assert.equal((await h.overflow(desktop)).overflow, false);
      for (const tab of ['درخواست‌های حساب', 'مدیریت مشتریان', 'داشبورد تسویه']) {
        await goTab(desktop, tab, 1280);
        assert.equal((await h.overflow(desktop)).overflow, false, `${tab} @1280 collapsed`);
      }
      await toggle.click();
      await desktop.locator('.app.rail-collapsed').waitFor({ state: 'detached' });
      assert.equal(await toggle.getAttribute('aria-label'), 'جمع کردن منو');
      h.assertClean(desktop);
      await desktop.context().close();
    });

    await result.test('keyboard-navigation-and-focus', async () => {
      const api = createRichApi('owner');
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url, width: 1440, height: 900 });
      await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      await page.locator('main').click({ position: { x: 5, y: 5 } });

      // Tab until a rail link is focused.
      let focused = null;
      for (let attempt = 0; attempt < 80; attempt += 1) {
        await page.keyboard.press('Tab');
        focused = await page.evaluate(() => {
          const el = document.activeElement;
          if (!el) return null;
          const style = getComputedStyle(el);
          return {
            cls: typeof el.className === 'string' ? el.className : '',
            label: el.querySelector?.('.rail-label')?.textContent.trim() || '',
            outlineStyle: style.outlineStyle,
            outlineWidth: style.outlineWidth,
            focusVisible: el.matches(':focus-visible'),
            tag: el.tagName
          };
        });
        if (focused && focused.cls.split(/\s+/).includes('rail-link')) break;
      }
      assert.ok(focused && focused.cls.split(/\s+/).includes('rail-link'), 'Tab reaches a rail button');
      assert.equal(focused.focusVisible, true, 'keyboard focus matches :focus-visible');
      assert.notEqual(focused.outlineStyle, 'none', 'focus-visible outline style is set');
      assert.notEqual(focused.outlineWidth, '0px', 'focus-visible outline width is non-zero');
      const targetLabel = focused.label;
      assert.ok(targetLabel && targetLabel.length > 0, 'focused rail link has a label');

      // Enter activates the focused rail button.
      await page.keyboard.press('Enter');
      await page.waitForFunction(label => document.querySelector('.topbar-crumb strong')?.textContent.trim() === label, targetLabel);
      const current = await page.locator('.rail-link[aria-current="page"] .rail-label').innerText();
      assert.equal(current.trim(), targetLabel);
      await page.getByRole('heading', { name: targetLabel, level: 2, exact: true }).waitFor();

      // The tabbar/rail and topbar link roles stay RTL.
      assert.equal(await page.locator('html').getAttribute('dir'), 'rtl');
      assert.equal(await page.locator('html').getAttribute('lang'), 'fa');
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
