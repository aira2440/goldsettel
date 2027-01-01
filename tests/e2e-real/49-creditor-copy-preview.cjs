'use strict';
// D07U — S-11 (Q-11 approved 2026-12-25, C-01 kept current): fixed six-field creditor copy
// preview UI. L3-real: real Chromium → real compiled panel (loopback relay in front of the
// real Program/API host) → disposable PostgreSQL. No /api/** interception (zero page.route).
// No real Telegram/Kimia/bank/customer traffic: synthetic D07U fixture only (one verified
// posting with the six-field summary, an authorized summary delivery and a sealed synthetic
// original receipt; the relay replaces only the outbound Telegram transport).
//
// E2E-D07U-1 preview renders exactly six approved fields from real API/PG.
// E2E-D07U-2 no policy selector and server-derived original-untouched indicator; fixed tags;
//             no cumulative/remaining copy.
// E2E-D07U-3 preview payload/DOM contains no forbidden personal/internal field, no hash/bytes,
//             no original media or media URL.
// E2E-D07U-4 unauthorized roles hidden/server 403 (operator/accountant/support, anonymous/wrong
//             key), existing Owner/Manager role gate + existing customer scope, existing UI
//             contracts, dark/mobile/no overflow/no console errors.
//
// Run with a disposable PostgreSQL server:
//   GOLDSETTLE_TEST_PG=<disposable> NODE_PATH=<playwright folder> \
//   CHROMIUM_PATH=<chrome/chromium> node tests/e2e-real/49-creditor-copy-preview.cjs
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const h = require('./lib/harness.cjs');

process.env.GOLDSETTLE_REAL_E2E_D07U = '1';
process.env.GOLDSETTLE_REAL_E2E_SUPPORT = '1';
process.env.GOLDSETTLE_REAL_E2E_ACCOUNTANT = '1';

const NAME = '49-creditor-copy-preview';
const PANEL_LABEL = 'پیش‌نمایش نسخهٔ طلبکار';
const TITLE = 'داشبورد تسویه';
const FIELDS = [
  ['instructionId', 'شماره دستور'],
  ['amount', 'مبلغ'],
  ['bankTime', 'تاریخ/ساعت بانکی'],
  ['status', 'وضعیت'],
  ['bank', 'نام بانک'],
  ['tracking', 'شماره پیگیری']
];
const TAGS = ['اصل مدرک بدون تغییر', 'هویت پرداخت‌کننده حذف شده', 'اطلاعات داخلی حذف شده', 'بدون خلاصهٔ تجمعی'];
const SUMMARY_KEYS = ['instructionId', 'amount', 'bankTime', 'status', 'bank', 'tracking'];
const FORBIDDEN = [
  'واریزکننده', 'صاحب آزمایشی', 'مالک آزمایشی', 'SyntheticOwner', 'IR000000000000000000000001',
  'original-', '.sealed', '%PDF-D07U', 'storageDigest', 'fileId', 'operationKey', 'payerChat',
  'remainingIrr', 'cumulative', 'paidIrr', 'مانده', 'باقیمانده', '/api/file', '/api/customers',
  'blob:', 'data:application', '<img', '<iframe', '<video', '<audio', '<object', '<embed'
];

const results = [];
let env = null;
let host = null;
let browser = null;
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

const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
async function waitFor(predicate, label, timeout = 30000) {
  const deadline = Date.now() + timeout;
  while (Date.now() < deadline) {
    const value = await predicate();
    if (value) return value;
    await delay(100);
  }
  throw new Error(`timed out waiting for ${label}`);
}

function assertNoForbiddenText(text, label) {
  for (const forbidden of FORBIDDEN)
    assert.equal(text.includes(forbidden), false, `${label} must not contain "${forbidden}"`);
  assert.equal(/[0-9a-f]{64}/i.test(text), false, `${label} must not contain any 64-hex hash/digest/token`);
}

function assertPreviewSummary(summary, expected, label) {
  assert.equal(JSON.stringify(summary && Object.keys(summary)), JSON.stringify(SUMMARY_KEYS), `${label} summary has exactly the six approved fields`);
  for (const [key] of FIELDS)
    assert.equal(summary[key], expected[key], `${label} ${key}`);
}

function cleanPanel(panel) {
  h.assertClean(panel);
  assert.equal(panel.interceptCalls.length, 0, 'zero page.route interception registered');
  assert.ok(panel.api.length > 0, 'browser issued real API calls');
  assert.equal(panel.nonLoopback.length, 0, 'loopback only');
}

function previewCalls(panel) {
  return panel.api.filter(entry => entry.method === 'GET' && entry.path === '/api/creditor-copy/preview');
}

async function loginOwnerOrManager(page, token, role) {
  await page.goto(env.baseUrl + '/');
  await h.waitForLogin(page);
  await h.login(page, token);
  if (role === 'owner') await page.getByRole('heading', { name: 'صف پیام‌ها', level: 2, exact: true }).waitFor();
  else await page.getByRole('heading', { name: TITLE, level: 2, exact: true }).waitFor();
}

async function openDashboardFromRail(page) {
  await page.locator('.rail-nav .rail-link').filter({ hasText: TITLE }).click();
  await page.getByRole('heading', { name: TITLE, exact: true }).first().waitFor();
}

async function waitForPreview(panel) {
  const region = panel.page.getByRole('region', { name: PANEL_LABEL, exact: true });
  await region.waitFor();
  await region.getByRole('heading', { name: PANEL_LABEL, exact: true }).waitFor();
  await waitFor(() => previewCalls(panel).some(entry => entry.status === 200 && entry.hasAuth),
    'real GET /api/creditor-copy/preview 200 with Authorization');
  return region;
}

(async () => {
  const panels = [];
  let ownerPanel = null;
  const record = { scenario: 'E2E-D07U-1..4', task: 'D07U', steps: [], screenshots: [] };

  try {
    env = await h.createEnvironment();
    browser = await h.launch();
    const manifest = env.manifest;
    assert.equal(manifest.d07u, true, 'D07U synthetic fixture variant is active');
    assert.equal(manifest.d07uOrderId, 2, 'D07U synthetic order id');
    assert.ok(manifest.d07uSummary, 'D07U expected six-field summary is present in the fixture manifest');
    const ownerToken = manifest.ownerToken;
    const operatorToken = manifest.operatorToken;
    const managerToken = manifest.managerToken;
    const accountantToken = manifest.accountantToken;
    const supportToken = manifest.supportToken;
    assert.ok(accountantToken && supportToken, 'synthetic accountant/support tokens available for unauthorized checks');
    record.fixture = {
      panelPort: manifest.panelPort, database: manifest.database, d07uOrderId: manifest.d07uOrderId,
      d07uSummary: manifest.d07uSummary, stageSourceSha256: manifest.stageSourceSha256
    };

    await step('static-zero-api-interception', async () => {
      const hits = h.scanForApiRouteInterception();
      assert.deepEqual(hits, [], `tests/e2e-real must not register page.route for /api/: ${hits.join('; ')}`);
      record.staticInterceptionHits = hits.length;
    });

    await step('start-real-host-and-api-contract', async () => {
      host = await h.startPolicyHost(env);
      assert.equal(host.ready, true);
      assert.ok(fs.existsSync(path.join(manifest.dataPath, 'store.postgres')), 'PostgreSQL activation marker missing');
      const response = await h.apiRequest(host.baseUrl, '/api/creditor-copy/preview', { token: ownerToken });
      assert.equal(response.status, 200, `GET /api/creditor-copy/preview (${response.status})`);
      assert.deepEqual(Object.keys(response.json), ['preview'], 'preview envelope has only the preview key');
      assert.deepEqual(Object.keys(response.json.preview), ['summary', 'originalUntouched'], 'preview has only summary and originalUntouched');
      assertPreviewSummary(response.json.preview.summary, manifest.d07uSummary, 'real API preview');
      assert.equal(response.json.preview.originalUntouched, true, 'server-derived original-untouched indicator is true');
      const raw = JSON.stringify(response.json);
      assertNoForbiddenText(raw, 'preview API JSON');
      assert.equal(raw.includes('remaining'), false, 'no remaining/cumulative field in the preview payload');
      assert.equal(raw.includes('payer'), false, 'no payer identity field in the preview payload');
      record.api = { status: 200, summary: response.json.preview.summary, originalUntouched: response.json.preview.originalUntouched };
    });

    await step('e2e-d07u-1-preview-renders-exactly-six-approved-fields', async () => {
      ownerPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(ownerPanel);
      const page = ownerPanel.page;
      await loginOwnerOrManager(page, ownerToken, 'owner');
      await openDashboardFromRail(page);
      const region = await waitForPreview(ownerPanel);
      const list = region.locator('dl');
      for (const [key, label] of FIELDS) {
        await list.getByText(label, { exact: true }).waitFor();
        await list.getByText(manifest.d07uSummary[key], { exact: true }).waitFor();
      }
      assert.equal(await list.locator('div').count(), 6, 'preview message card renders exactly six field rows');
      const allowed = region.getByRole('region', { name: 'فیلدهای مجاز نسخهٔ طلبکار', exact: true });
      for (const [, label] of FIELDS) assert.equal(await allowed.getByRole('listitem').filter({ hasText: label }).count(), 1, `allowed field ${label}`);
      assert.equal(await allowed.getByRole('listitem').count(), 6, 'allowed-fields list lists exactly six approved fields');
      const roleBadge = region.locator('[data-l="نقش"]');
      assert.equal((await roleBadge.innerText()).trim(), 'مالک', 'header role badge shows the authorized role');
      record.e2e_d07u_1 = { fields: 6, allowedList: 6, roleBadge: 'مالک' };
    });

    await step('e2e-d07u-2-no-policy-selector-and-original-indicator', async () => {
      const page = ownerPanel.page;
      const region = page.getByRole('region', { name: PANEL_LABEL, exact: true });
      for (const tag of TAGS) assert.equal(await region.getByText(tag, { exact: true }).count(), 1, `fixed tag "${tag}"`);
      const indicator = region.locator('[data-l="شاخص اصل مدرک"]');
      const indicatorText = await indicator.innerText();
      assert.ok(indicatorText.includes('اصل مدرک بدون تغییر است'), 'server-derived original-untouched indicator is shown');
      assert.equal(await region.locator('input, select, textarea, option, button, [role="radio"], [role="checkbox"], [role="combobox"]').count(), 0,
        'preview panel has no policy selector, option or action control');
      assert.equal(await page.locator('select').filter({ hasText: 'سیاست' }).count(), 0, 'no masking-policy selector exists');
      const policy = await h.apiRequest(host.baseUrl, '/api/creditor-copy/policy', { token: ownerToken });
      assert.equal(policy.status, 404, 'no masking-policy route exists');
      const settings = await h.apiRequest(host.baseUrl, '/api/creditor-copy/settings', { token: ownerToken });
      assert.equal(settings.status, 404, 'no masking-policy settings route exists');
      record.e2e_d07u_2 = { tags: TAGS, originalUntouched: true, policySelector: false, policyRoute: 404 };
    });

    await step('e2e-d07u-3-payload-has-no-forbidden-fields-or-original-media', async () => {
      const page = ownerPanel.page;
      const region = page.getByRole('region', { name: PANEL_LABEL, exact: true });
      const html = await region.innerHTML();
      const text = await region.innerText();
      assertNoForbiddenText(html, 'preview panel DOM');
      assertNoForbiddenText(text, 'preview panel text');
      for (const tag of ['img', 'iframe', 'video', 'audio', 'object', 'embed', 'a[href]', '[download]', '[src]', '[href]']) {
        assert.equal(await region.locator(tag).count(), 0, `preview panel has no ${tag}`);
      }
      const api = await h.apiRequest(host.baseUrl, '/api/creditor-copy/preview', { token: ownerToken });
      const raw = JSON.stringify(api.json);
      assertNoForbiddenText(raw, 'preview API payload');
      assertPreviewSummary(api.json.preview.summary, manifest.d07uSummary, 'recipient-copy summary');
      record.e2e_d07u_3 = { forbiddenHits: 0, mediaElements: 0, digestHashes: 0 };
    });

    await step('e2e-d07u-4-manager-scope-and-unauthorized-roles', async () => {
      // Existing customer scope: manager (scope ["12"] in the fixture) sees customer 12's preview,
      // gets an empty preview for the other fixture customer and 403 for an unknown customer.
      const managerApi = await h.apiRequest(host.baseUrl, '/api/creditor-copy/preview', { token: managerToken });
      assert.equal(managerApi.status, 200, `manager preview (${managerApi.status})`);
      assertPreviewSummary(managerApi.json.preview.summary, manifest.d07uSummary, 'manager preview');
      const managerOther = await h.apiRequest(host.baseUrl, '/api/creditor-copy/preview?customer=21', { token: managerToken });
      assert.equal(managerOther.status, 403, 'manager cannot read an out-of-scope customer (403)');
      const managerUnknown = await h.apiRequest(host.baseUrl, '/api/creditor-copy/preview?customer=99', { token: managerToken });
      assert.equal(managerUnknown.status, 403, 'manager unknown customer is rejected (403)');
      const ownerUnknown = await h.apiRequest(host.baseUrl, '/api/creditor-copy/preview?customer=99', { token: ownerToken });
      assert.equal(ownerUnknown.status, 403, 'owner unknown customer is rejected (403)');

      // Server 401/403 for unauthorized callers.
      const anonymous = await h.apiRequest(host.baseUrl, '/api/creditor-copy/preview', {});
      assert.equal(anonymous.status, 401, 'anonymous preview call is 401');
      const wrong = await h.apiRequest(host.baseUrl, '/api/creditor-copy/preview', { token: 'z'.repeat(64) });
      assert.equal(wrong.status, 401, 'wrong access key is 401');
      for (const [role, token] of [['operator', operatorToken], ['accountant', accountantToken], ['support', supportToken]]) {
        const denied = await h.apiRequest(host.baseUrl, '/api/creditor-copy/preview', { token });
        assert.equal(denied.status, 403, `${role} preview call is 403`);
      }

      // Unauthorized roles never render the preview panel nor call its API.
      const operatorPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(operatorPanel);
      await operatorPanel.page.goto(env.baseUrl + '/');
      await h.waitForLogin(operatorPanel.page);
      await h.login(operatorPanel.page, operatorToken);
      await operatorPanel.page.getByRole('heading', { name: 'صف پیام‌ها', level: 2, exact: true }).waitFor();
      await openDashboardFromRail(operatorPanel.page);
      await operatorPanel.page.getByRole('button', { name: 'اعمال بازه', exact: true }).waitFor();
      assert.equal(await operatorPanel.page.getByRole('region', { name: PANEL_LABEL, exact: true }).count(), 0, 'operator has no preview panel');
      assert.equal((await operatorPanel.page.locator('body').innerText()).includes(PANEL_LABEL), false, 'operator body text has no preview panel');
      assert.equal(previewCalls(operatorPanel).length, 0, 'operator browser never calls the preview API');
      cleanPanel(operatorPanel);

      const accountantPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(accountantPanel);
      await accountantPanel.page.goto(env.baseUrl + '/');
      await h.waitForLogin(accountantPanel.page);
      await h.login(accountantPanel.page, accountantToken);
      await accountantPanel.page.getByRole('heading', { name: 'صف پیام‌ها', level: 2, exact: true }).waitFor();
      await openDashboardFromRail(accountantPanel.page);
      await accountantPanel.page.getByRole('heading', { name: TITLE, exact: true }).first().waitFor();
      assert.equal(await accountantPanel.page.getByRole('region', { name: PANEL_LABEL, exact: true }).count(), 0, 'accountant has no preview panel');
      assert.equal(previewCalls(accountantPanel).length, 0, 'accountant browser never calls the preview API');
      cleanPanel(accountantPanel);

      const supportPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(supportPanel);
      await supportPanel.page.goto(env.baseUrl + '/');
      await h.waitForLogin(supportPanel.page);
      await h.login(supportPanel.page, supportToken);
      await supportPanel.page.locator('.access-card').waitFor();
      assert.equal(await supportPanel.page.getByRole('region', { name: PANEL_LABEL, exact: true }).count(), 0, 'support has no preview panel');
      assert.equal((await supportPanel.page.locator('body').innerText()).includes(PANEL_LABEL), false, 'support body text has no preview panel');
      assert.equal(previewCalls(supportPanel).length, 0, 'support browser never calls the preview API');
      cleanPanel(supportPanel);

      // Authorized manager branch: plain dashboard shell with the read-only preview.
      const managerPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(managerPanel);
      await managerPanel.page.goto(env.baseUrl + '/');
      await h.waitForLogin(managerPanel.page);
      await h.login(managerPanel.page, managerToken);
      await managerPanel.page.getByRole('heading', { name: TITLE, level: 2, exact: true }).waitFor();
      assert.equal(await managerPanel.page.locator('.rail-shell').count(), 0, 'manager branch keeps the plain shell');
      const managerRegion = await waitForPreview(managerPanel);
      assert.equal((await managerRegion.locator('[data-l="نقش"]').innerText()).trim(), 'مدیر', 'manager role badge');
      for (const key of SUMMARY_KEYS)
        await managerRegion.locator('dl').getByText(manifest.d07uSummary[key], { exact: true }).waitFor();
      cleanPanel(managerPanel);

      record.e2e_d07u_4 = { operator403: true, accountant403: true, support403: true, anonymous401: true, managerScoped: true };
    });

    await step('e2e-d07u-4-existing-ui-contracts-dark-mobile-clean', async () => {
      // Existing owner dashboard contracts remain intact next to the read-only panel.
      const page = ownerPanel.page;
      await page.getByLabel('کد مشتری', { exact: true }).waitFor();
      await page.getByRole('button', { name: 'اعمال بازه', exact: true }).waitFor();
      await page.getByRole('region', { name: 'گزارش روزانهٔ مدیر', exact: true }).waitFor();
      cleanPanel(ownerPanel);
      assert.equal(await ownerPanel.page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true,
        'no horizontal overflow on owner dashboard desktop');
      await ownerPanel.context.close();

      // Dark theme: panel renders with dark color scheme and no overflow.
      const dark = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'dark' });
      panels.push(dark);
      await loginOwnerOrManager(dark.page, ownerToken, 'owner');
      await openDashboardFromRail(dark.page);
      const darkRegion = await waitForPreview(dark);
      assert.equal(await dark.page.evaluate(() => matchMedia('(prefers-color-scheme: dark)').matches), true, 'dark scheme active');
      assert.equal(await dark.page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true, 'no horizontal overflow in dark desktop');
      await darkRegion.locator('dl').getByText(manifest.d07uSummary.instructionId, { exact: true }).waitFor();
      cleanPanel(dark);
      await dark.context.close();

      // Mobile 390px: dashboard panel is visible, cards collapse, no overflow, clean console.
      const mobile = await h.openPanel(browser, env.baseUrl, { width: 390, height: 844, colorScheme: 'light' });
      panels.push(mobile);
      await mobile.page.goto(env.baseUrl + '/');
      await h.waitForLogin(mobile.page);
      await h.login(mobile.page, ownerToken);
      await mobile.page.getByRole('heading', { name: 'صف پیام‌ها', level: 2, exact: true }).waitFor();
      await mobile.page.locator('.nav-burger').click();
      await mobile.page.locator('.rail').waitFor({ state: 'visible' });
      await openDashboardFromRail(mobile.page);
      const mobileRegion = await waitForPreview(mobile);
      await waitFor(async () => (await mobile.page.locator('.rail-open').count()) === 0, 'mobile drawer closes after nav');
      const overflow = await mobile.page.evaluate(() => ({
        ok: document.documentElement.scrollWidth <= window.innerWidth,
        sw: document.documentElement.scrollWidth, iw: window.innerWidth
      }));
      assert.equal(overflow.ok, true, `no horizontal overflow on mobile (${overflow.sw} > ${overflow.iw})`);
      assert.equal(await mobileRegion.isVisible(), true, 'mobile preview panel visible');
      assert.equal(await mobileRegion.locator('dl').getByText(manifest.d07uSummary.bank, { exact: true }).isVisible(), true, 'mobile preview fields visible');
      cleanPanel(mobile);
      await mobile.context.close();

      record.e2e_d07u_4_ui = { dark: true, mobile: true, overflow: false, consoleErrors: 0, existingDashboard: true };
    });

    for (const entry of results) record.steps.push(entry);
    const reportFile = h.writeReport(NAME, record);
    console.log(`REPORT ${reportFile}`);
    console.log(`${results.length}/${results.length} steps passed`);
  } catch (error) {
    console.error(error.stack || error.message);
    try { if (ownerPanel) console.error('owner API tail: ' + JSON.stringify(ownerPanel.api.slice(-15))); } catch { /* ignore */ }
    process.exitCode = 1;
  } finally {
    try { if (browser) await browser.close(); } catch { /* ignore */ }
    try { if (host) await host.stop(); } catch (error) { console.error(`host stop failed: ${error.message}`); }
    try { if (env) await env.cleanup(); } catch (error) { console.error(`cleanup failed: ${error.message}`); }
  }
})();