'use strict';
// UXC5 — E2E-UXC5-1..2 action button variants (G-11) and Persian label coverage (G-12)
// (L3-real): real Chromium → real compiled panel (loopback) → real API host →
// disposable PostgreSQL. Zero /api/** interception.
//
// Fixture: RealE2EFixture.cs with the env-gated UXC5 flag (GOLDSETTLE_REAL_E2E_UXC5=1):
// two synthetic orders exposing the cancellation request/confirm buttons (GS-2/GS-3)
// and synthetic Activity rows for every previously-unmapped server kind. The flag is
// off by default, so every other fixture/test keeps its exact order/activity sets.
//
// E2E-UXC5-1: Groups/Orders/Customers destructive buttons carry the danger variant
//             (danger-soft bg, danger text/border, danger hover) and compact row
//             actions have the sm variant (29px height, 12px font); accessible names
//             and manifest entries are unchanged; light and dark tokens.
// E2E-UXC5-2: seeded Activity rows render concise Persian operation labels for the
//             previously-unmapped kinds (no raw Latin key); review filter placeholder
//             is «بدون مسئول» with the existing accessible label; light and dark.
//
// Run:
//   GOLDSETTLE_TEST_PG=<disposable server> NODE_PATH=<playwright folder> \
//   CHROMIUM_PATH=<chrome/chromium> node tests/e2e-real/34-labels-and-actions.cjs
const assert = require('node:assert/strict');
const h = require('./lib/harness.cjs');
const manifest = require('../e2e/manifest.cjs');

const NAME = '34-labels-and-actions';
const DANGER = {
  light: {
    color: 'rgb(163, 52, 44)', background: 'rgb(251, 232, 227)', border: 'rgb(238, 199, 191)',
    hoverBackground: 'rgb(163, 52, 44)', hoverColor: 'rgb(255, 255, 255)', hoverBorder: 'rgb(163, 52, 44)'
  },
  dark: {
    color: 'rgb(240, 163, 154)', background: 'rgb(61, 33, 28)', border: 'rgb(94, 47, 41)',
    hoverBackground: 'rgb(240, 163, 154)', hoverColor: 'rgb(255, 255, 255)', hoverBorder: 'rgb(240, 163, 154)'
  }
};
const KIND_LABELS = {
  receive: 'دریافت پیام',
  customer_sender: 'فرستندهٔ مجاز مشتری',
  owner_bootstrap: 'راه‌اندازی اولیهٔ مالک',
  group_link: 'اتصال گروه',
  group_member: 'عضو گروه',
  group_member_ack: 'بررسی اعلان خروج عضو',
  group_member_refresh: 'به‌روزرسانی اعضای گروه',
  group_migrate: 'انتقال گروه',
  group_revoke: 'لغو اتصال گروه',
  group_discovery: 'کشف گروه',
  allocation_reserved: 'رزرو تخصیص',
  authorization_denied: 'دسترسی رد شد',
  intake_quarantine: 'قرنطینهٔ ورودی',
  manual_import: 'ورود دستی مدرک',
  media_failure: 'خطای دریافت پیوست',
  media_retry: 'تلاش دوبارهٔ دریافت پیوست',
  membership_change: 'تغییر عضویت گروه',
  receipt_analysis: 'تحلیل فیش',
  recovery_started: 'شروع بازیابی',
  recovery_resumed: 'ادامهٔ بازیابی',
  sensitive_approval: 'تأیید حساس تلگرام',
  settlement_close: 'بستن روز',
  summary_follow_up: 'پیگیری خلاصه',
  trade: 'ثبت معامله',
  trade_review: 'بررسی معامله',
  release_intake_blocked: 'توقف ورودی گروه',
  release_flag_requested: 'درخواست پرچم انتشار',
  release_flag_approved: 'تأیید پرچم انتشار',
  release_flag_rejected: 'رد پرچم انتشار',
  release_stopped: 'توقف انتشار',
  release_resumed: 'ازسرگیری انتشار',
  release_rolled_back: 'بازگردانی انتشار',
  release_decision: 'تصمیم انتشار',
  release_shadow_matched: 'تطابق سایه',
  release_shadow_discrepancy: 'اختلاف سایه',
  release_discrepancy_resolved: 'رفع اختلاف سایه',
  app_text: 'پیام متنی اپ',
  app_document: 'مدرک اپ',
  app_dispute: 'اعتراض مشتری در اپ',
  app_correction_requested: 'درخواست اصلاح مشتری در اپ',
  app_collection_claim: 'ادعای وصول مشتری در اپ',
  app_receipt_acknowledged: 'تأیید رسید مشتری در اپ'
};
const SENSITIVE_MANIFEST = {
  'panel:owner:groups': ['لغو اتصال'],
  'panel:owner:orders': ['درخواست لغو', 'ثبت درخواست لغو', 'تأیید آزادسازی رزرو', 'تأیید لغو و آزادسازی'],
  'customers:list': ['مشاهده جزئیات', 'ویرایش', 'اتصال گروه تلگرام', 'تغییر وضعیت', 'قبلی', 'بعدی'],
  'customers:tab-groups': ['لغو اتصال'],
  'panel:owner:inbox': ['بررسی'],
  'panel:owner:reviews': ['شناسهٔ مسئول یا بدون مسئول', 'پالایش صف', 'بارخوانی همه']
};
const ROW_ACTIONS = ['مشاهده جزئیات', 'ویرایش', 'اتصال گروه تلگرام', 'تغییر وضعیت'];

const results = [];
async function step(name, fn) {
  try {
    const value = await fn();
    results.push({ name, status: 'pass' });
    console.log(`PASS ${name}`);
    return value;
  } catch (error) {
    results.push({ name, status: 'fail', error: error.message });
    console.error(`FAIL ${name}: ${error.message}`);
    throw error;
  }
}

function assertManifestEntry(screen, name) {
  const found = manifest.some(entry => entry.screen === screen && entry.name === name);
  assert.ok(found, `manifest ${screen} control «${name}» unchanged`);
}
function assertManifestUnchanged() {
  for (const [screen, names] of Object.entries(SENSITIVE_MANIFEST))
    for (const name of names) assertManifestEntry(screen, name);
  assert.ok(manifest.some(entry => entry.screen === 'panel:owner:settlement' &&
    entry.name instanceof RegExp && entry.name.source === '^فیش [۰-۹]+$'),
  'manifest settlement row action pattern unchanged');
}
function hasClass(className, name) {
  return String(className || '').split(/\s+/).includes(name);
}

async function openStaffPanel(browser, baseUrl, token, options = {}) {
  const width = options.width || 1440;
  const height = options.height || 900;
  const panel = await h.openPanel(browser, baseUrl, { width, height, colorScheme: options.colorScheme || 'light' });
  const { page } = panel;
  await page.goto(baseUrl + '/');
  await h.waitForLogin(page);
  await h.login(page, token);
  await page.getByRole('heading', { name: 'صف پیام‌ها', level: 2, exact: true }).waitFor();
  return panel;
}

async function goTab(page, tab) {
  await page.locator('.rail-nav .rail-link').filter({ hasText: tab }).click();
  await page.waitForFunction(label => document.querySelector('.topbar-crumb strong')?.textContent.trim() === label, tab);
  await page.getByRole('heading', { name: tab, level: 2, exact: true }).waitFor();
  await page.waitForTimeout(180);
}

async function styleOf(locator) {
  return locator.evaluate(element => {
    const style = getComputedStyle(element);
    const box = element.getBoundingClientRect();
    return {
      tag: element.tagName.toLowerCase(),
      className: typeof element.className === 'string' ? element.className : '',
      text: element.textContent.trim(),
      color: style.color,
      backgroundColor: style.backgroundColor,
      borderTopColor: style.borderTopColor,
      minHeight: style.minHeight,
      height: box.height,
      width: box.width,
      fontSize: style.fontSize,
      fontWeight: style.fontWeight,
      disabled: element.disabled,
      type: element.getAttribute('type')
    };
  });
}

function assertDanger(metrics, palette, context) {
  assert.equal(metrics.tag, 'button', `${context}: is a real button`);
  assert.ok(hasClass(metrics.className, 'danger'), `${context}: carries danger class (${metrics.className})`);
  assert.equal(metrics.color, palette.color, `${context}: danger text color`);
  assert.equal(metrics.backgroundColor, palette.background, `${context}: danger-soft background`);
  assert.equal(metrics.borderTopColor, palette.border, `${context}: danger-line border`);
  assert.ok(metrics.width > 0 && metrics.height > 0, `${context}: visible`);
}
function assertCompact(metrics, context) {
  assert.equal(metrics.tag, 'button', `${context}: is a real button`);
  assert.ok(hasClass(metrics.className, 'sm'), `${context}: carries sm class (${metrics.className})`);
  assert.equal(metrics.minHeight, '29px', `${context}: min-height 29px`);
  assert.equal(Number.parseFloat(metrics.height), 29, `${context}: rendered height ${metrics.height}px compact`);
  assert.equal(metrics.fontSize, '12px', `${context}: compact font-size 12px`);
  assert.ok(metrics.width > 0 && metrics.height > 0, `${context}: visible`);
}

async function hoverDanger(page, locator, palette, context) {
  await locator.hover();
  await page.waitForTimeout(50);
  const hovered = await styleOf(locator);
  assert.equal(hovered.backgroundColor, palette.hoverBackground, `${context}: hover background uses danger token`);
  assert.equal(hovered.color, palette.hoverColor, `${context}: hover text color is white`);
  assert.equal(hovered.borderTopColor, palette.hoverBorder, `${context}: hover border uses danger token`);
  await page.mouse.move(1, 1);
  await page.waitForTimeout(30);
}

async function checkGroupsDanger(page, palette, context) {
  await goTab(page, 'اتصال گروه‌ها');
  await page.locator('.member-panel table.r-table tbody tr').first().waitFor();
  const revoke = page.getByRole('button', { name: 'لغو اتصال', exact: true });
  assert.equal(await revoke.count(), 1, `${context}: Groups has exactly one «لغو اتصال»`);
  const metrics = await styleOf(revoke);
  assert.equal(metrics.text, 'لغو اتصال', `${context}: accessible name unchanged`);
  assertDanger(metrics, palette, `${context} Groups «لغو اتصال»`);
  assertCompact(metrics, `${context} Groups «لغو اتصال»`);
  await hoverDanger(page, revoke, palette, `${context} Groups «لغو اتصال»`);
  return metrics;
}

async function checkOrdersDanger(page, palette, context) {
  await goTab(page, 'دستورهای پرداخت');
  const row2 = page.locator('main section.panel table tbody tr').filter({ hasText: 'GS-2' });
  await row2.waitFor();
  await row2.locator('summary', { hasText: 'درخواست لغو' }).click();
  const requestCancel = row2.getByRole('button', { name: 'ثبت درخواست لغو', exact: true });
  await requestCancel.waitFor();
  const requestMetrics = await styleOf(requestCancel);
  assert.equal(requestMetrics.text, 'ثبت درخواست لغو', `${context}: request-cancel accessible name unchanged`);
  assertDanger(requestMetrics, palette, `${context} Orders «ثبت درخواست لغو»`);
  assertCompact(requestMetrics, `${context} Orders «ثبت درخواست لغو»`);
  await hoverDanger(page, requestCancel, palette, `${context} Orders «ثبت درخواست لغو»`);

  const row3 = page.locator('main section.panel table tbody tr').filter({ hasText: 'GS-3' });
  await row3.waitFor();
  await row3.locator('summary', { hasText: 'تأیید آزادسازی رزرو' }).click();
  const confirmCancel = row3.getByRole('button', { name: 'تأیید لغو و آزادسازی', exact: true });
  await confirmCancel.waitFor();
  const confirmMetrics = await styleOf(confirmCancel);
  assert.equal(confirmMetrics.text, 'تأیید لغو و آزادسازی', `${context}: confirm-cancel accessible name unchanged`);
  assertDanger(confirmMetrics, palette, `${context} Orders «تأیید لغو و آزادسازی»`);
  assertCompact(confirmMetrics, `${context} Orders «تأیید لغو و آزادسازی»`);
  return { requestMetrics, confirmMetrics };
}

async function checkCustomers(page, palette, context, env, ownerToken) {
  await goTab(page, 'مدیریت مشتریان');
  await page.getByText('صفحه 1 · 2 مشتری', { exact: true }).waitFor();
  assert.equal(await page.locator('main table tbody tr').count(), 2, `${context}: two customer rows`);

  // Compact row actions: 2 rows x 4 buttons, plus pagination.
  for (const name of ROW_ACTIONS) {
    const buttons = page.getByRole('button', { name, exact: true });
    assert.equal(await buttons.count(), 2, `${context}: Customers row action «${name}» count unchanged (2)`);
    const metrics = await buttons.evaluateAll(elements => elements.map(element => {
      const style = getComputedStyle(element);
      const box = element.getBoundingClientRect();
      return {
        tag: element.tagName.toLowerCase(), className: typeof element.className === 'string' ? element.className : '',
        text: element.textContent.trim(), minHeight: style.minHeight, height: box.height, fontSize: style.fontSize,
        width: box.width
      };
    }));
    for (const [index, item] of metrics.entries()) {
      assert.equal(item.text, name, `${context}: Customers row action accessible name unchanged`);
      assertCompact(item, `${context} Customers row action «${name}» #${index + 1}`);
    }
  }
  for (const name of ['قبلی', 'بعدی']) {
    const button = page.getByRole('button', { name, exact: true });
    assert.equal(await button.count(), 1, `${context}: Customers pagination «${name}» unchanged`);
    assertCompact(await styleOf(button), `${context} Customers pagination «${name}»`);
  }

  // Destructive button inside a customer dossier: group history «لغو اتصال».
  const list = await h.apiRequest(env.baseUrl, '/api/customers?page=1&pageSize=15', { token: ownerToken });
  assert.equal(list.status, 200, 'real customers list 200');
  const customer = list.json.items.find(item => item.kimiaCode === '12');
  assert.ok(customer, 'fixture customer 12 present');
  const row = page.locator('main table tbody tr').filter({ has: page.getByText('12', { exact: true }) }).first();
  await row.getByRole('button', { name: 'مشاهده جزئیات', exact: true }).click();
  await page.getByRole('heading', { name: 'مشتری آزمایشی اپ', level: 2, exact: true }).waitFor();
  const groupsResponse = page.waitForResponse(response => {
    const url = new URL(response.url());
    return url.pathname === `/api/customers/${customer.id}/groups` && response.request().method() === 'GET';
  });
  await page.getByRole('tab', { name: 'گروه‌های تلگرام', exact: true }).click();
  assert.equal((await groupsResponse).status(), 200, 'real customer groups API 200');
  const customerRevoke = page.getByRole('button', { name: 'لغو اتصال', exact: true });
  await customerRevoke.waitFor();
  assert.equal(await customerRevoke.count(), 1, `${context}: Customers group history has one «لغو اتصال»`);
  const customerMetrics = await styleOf(customerRevoke);
  assert.equal(customerMetrics.text, 'لغو اتصال', `${context}: Customers «لغو اتصال» accessible name unchanged`);
  assertDanger(customerMetrics, palette, `${context} Customers «لغو اتصال»`);
  assertCompact(customerMetrics, `${context} Customers «لغو اتصال»`);
  return customerMetrics;
}

async function readActivityOperations(page) {
  return page.evaluate(() => [...document.querySelectorAll('main section.panel table tbody tr')]
    .map(row => row.children[1]?.textContent.trim() ?? ''));
}
function assertActivityOperations(operations, context) {
  assert.ok(operations.length >= Object.keys(KIND_LABELS).length,
    `${context}: seeded activity rows rendered (${operations.length}/${Object.keys(KIND_LABELS).length})`);
  for (const [kind, label] of Object.entries(KIND_LABELS))
    assert.ok(operations.includes(label), `${context}: kind ${kind} renders Persian label «${label}»`);
  for (const operation of operations)
    assert.equal(/[A-Za-z_]/.test(operation), false, `${context}: no raw Latin key in operation column («${operation}»)`);
  for (const raw of ['customer_sender', 'owner_bootstrap', 'group_link', 'allocation_reserved', 'sensitive_approval', 'app_dispute'])
    assert.ok(!operations.includes(raw), `${context}: raw key ${raw} is not displayed`);
}

(async () => {
  let env;
  let server;
  let browser;
  const record = { scenario: 'E2E-UXC5-1..2', task: 'UXC5', steps: [] };
  try {
    // Ask the fixture generator for the optional UXC5 synthetic seeds (off by default).
    process.env.GOLDSETTLE_REAL_E2E_UXC5 = '1';
    env = await h.createEnvironment();
    browser = await h.launch();
    const ownerToken = env.manifest.ownerToken;
    assert.equal(env.manifest.uxc5, true, 'fixture manifest reports the env-gated UXC5 seeds');
    record.fixture = { panelPort: env.manifest.panelPort, database: env.manifest.database, uxc5: env.manifest.uxc5 };
    assertManifestUnchanged();

    await step('static-zero-api-interception', async () => {
      const hits = h.scanForApiRouteInterception();
      assert.deepEqual(hits, [], `tests/e2e-real must not register page.route for /api/: ${hits.join('; ')}`);
      record.staticInterceptionHits = hits.length;
    });

    await step('start-real-panel-against-disposable-postgresql', async () => {
      server = await env.startServer();
      assert.equal(server.ready, true, `panel not ready: ${server.output.stderr || server.output.stdout}`);
      assert.match(server.output.stdout, new RegExp(`GoldSettle panel: http://127\\.0\\.0\\.1:${env.port}`));
      const health = await fetch(server.baseUrl + '/health/live');
      assert.equal(health.status, 204, 'real panel health/live 204');
      const state = await h.apiRequest(server.baseUrl, '/api/state', { token: ownerToken });
      assert.equal(state.status, 200, 'owner /api/state 200');
      assert.equal(state.json.role, 'owner');
      const orders = state.json.state.orders;
      assert.equal(orders.length, 3, 'three seeded orders persisted in PG');
      assert.equal(orders[0].id, 1);
      const requestOrder = orders.find(order => order.id === 2);
      const confirmOrder = orders.find(order => order.id === 3);
      assert.ok(requestOrder?.allocationPlanId, 'GS-2 has an allocation plan (cancellation request visible)');
      assert.equal(requestOrder.cancellation, null);
      assert.equal(confirmOrder?.cancellation?.noticeStatus, 'unneeded', 'GS-3 is cancellationPending with unneeded notice');
      assert.equal(confirmOrder.instructionStatus, 'cancellationPending');
      const activityKinds = state.json.state.activity.map(item => item.kind);
      for (const kind of Object.keys(KIND_LABELS))
        assert.ok(activityKinds.includes(kind), `real /api/state activity includes seeded kind ${kind}`);
      record.apiBaseline = {
        orders: orders.map(order => ({ id: order.id, instructionStatus: order.instructionStatus, cancellation: order.cancellation?.noticeStatus ?? null })),
        activityRows: activityKinds.length
      };
    });

    await step('e2e-uxc5-1-danger-buttons-light', async () => {
      const panel = await openStaffPanel(browser, env.baseUrl, ownerToken, { colorScheme: 'light' });
      const { page } = panel;
      // Neutral baseline height for comparison (hero primary button stays 36px).
      const neutral = await styleOf(page.getByRole('button', { name: 'بارگذاری نمونه آفلاین', exact: true }));
      assert.equal(Number.parseFloat(neutral.height), 36, 'neutral button baseline height 36px');
      assert.equal(neutral.fontSize, '14px', 'neutral button baseline font-size 14px');

      // Inbox row action «بررسی» is compact.
      const inboxReview = page.getByRole('button', { name: 'بررسی', exact: true });
      assert.equal(await inboxReview.count(), 2, 'Inbox has two «بررسی» row actions');
      const inboxMetrics = await inboxReview.evaluateAll(elements => elements.map(element => {
        const style = getComputedStyle(element);
        const box = element.getBoundingClientRect();
        return {
          tag: element.tagName.toLowerCase(), className: typeof element.className === 'string' ? element.className : '',
          text: element.textContent.trim(), minHeight: style.minHeight, height: box.height, fontSize: style.fontSize, width: box.width
        };
      }));
      for (const [index, item] of inboxMetrics.entries()) assertCompact(item, `Inbox row action «بررسی» #${index + 1}`);

      const groups = await checkGroupsDanger(page, DANGER.light, 'light');
      const orders = await checkOrdersDanger(page, DANGER.light, 'light');
      const customers = await checkCustomers(page, DANGER.light, 'light', env, ownerToken);
      h.assertClean(panel);
      record.light = { neutral, groups, orders, customers };
      await panel.context.close();
    });

    await step('e2e-uxc5-1-danger-buttons-dark', async () => {
      const panel = await openStaffPanel(browser, env.baseUrl, ownerToken, { colorScheme: 'dark' });
      const { page } = panel;
      const dangerToken = await page.evaluate(() => getComputedStyle(document.documentElement).getPropertyValue('--danger').trim());
      assert.equal(dangerToken, '#f0a39a', 'dark color scheme danger token applied');
      const groups = await checkGroupsDanger(page, DANGER.dark, 'dark');
      const orders = await checkOrdersDanger(page, DANGER.dark, 'dark');
      const customers = await checkCustomers(page, DANGER.dark, 'dark', env, ownerToken);
      h.assertClean(panel);
      record.dark = { groups, orders, customers };
      await panel.context.close();
    });

    await step('e2e-uxc5-2-activity-labels-light-dark', async () => {
      const panel = await openStaffPanel(browser, env.baseUrl, ownerToken, { colorScheme: 'light' });
      const { page } = panel;
      await goTab(page, 'سابقه ارسال و دریافت');
      await page.locator('main section.panel table').waitFor();
      const light = await readActivityOperations(page);
      assertActivityOperations(light, 'activity light');

      await page.locator('button[aria-label="تغییر روشنایی"]').click();
      await page.locator('html[data-theme="dark"]').waitFor();
      await page.waitForTimeout(150);
      const dark = await readActivityOperations(page);
      assertActivityOperations(dark, 'activity dark');
      h.assertClean(panel);
      record.activity = { lightRows: light.length, darkRows: dark.length, sample: light.slice(0, 6) };
      await panel.context.close();
    });

    await step('e2e-uxc5-2-review-placeholder-light-dark', async () => {
      const panel = await openStaffPanel(browser, env.baseUrl, ownerToken, { colorScheme: 'light' });
      const { page } = panel;
      await goTab(page, 'صف بررسی فیش');
      const ownerInput = page.locator('input[name="owner"]');
      await ownerInput.waitFor();
      assert.equal(await ownerInput.getAttribute('placeholder'), 'بدون مسئول', 'review filter placeholder is «بدون مسئول» (light)');
      const labelled = page.getByLabel('شناسهٔ مسئول یا بدون مسئول', { exact: true });
      assert.equal(await labelled.count(), 1, 'review owner accessible label unchanged (light)');
      assert.equal(await labelled.getAttribute('name'), 'owner', 'review owner input name unchanged');
      assert.equal(await page.locator('input[placeholder="unassigned"]').count(), 0, 'raw English placeholder removed');

      await page.locator('button[aria-label="تغییر روشنایی"]').click();
      await page.locator('html[data-theme="dark"]').waitFor();
      await page.waitForTimeout(150);
      assert.equal(await ownerInput.getAttribute('placeholder'), 'بدون مسئول', 'review filter placeholder is «بدون مسئول» (dark)');
      assert.equal(await labelled.count(), 1, 'review owner accessible label unchanged (dark)');
      assert.equal(await page.locator('input[placeholder="unassigned"]').count(), 0, 'raw English placeholder absent (dark)');
      h.assertClean(panel);
      record.review = { placeholder: 'بدون مسئول', label: 'شناسهٔ مسئول یا بدون مسئول', name: 'owner' };
      await panel.context.close();
    });

    record.steps = results;
    record.passed = results.filter(entry => entry.status === 'pass').length;
    record.total = results.length;
    const reportFile = h.writeReport(NAME, record);
    console.log(`${NAME}: ${record.passed}/${record.total} passed`);
    console.log(`report: ${reportFile}`);
  } catch (error) {
    console.error(error);
    if (results.length) {
      record.steps = results;
      record.passed = results.filter(entry => entry.status === 'pass').length;
      record.total = results.length;
      record.failure = error.message;
      try { console.log(`report: ${h.writeReport(NAME, record)}`); } catch { /* ignore report failure */ }
    }
    process.exitCode = 1;
  } finally {
    if (browser) await browser.close().catch(() => {});
    if (server) await server.stop().catch(() => {});
    if (env) await env.cleanup();
  }
})();
