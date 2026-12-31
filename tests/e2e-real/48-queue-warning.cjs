'use strict';
// D09U — S-12 queue inactivity warning settings/audit UI (Q-17 approved 2026-12-24,
// Q-14 approved 2026-12-25). L3-real: real Chromium → real compiled panel (loopback
// relay in front of the real Program/API host) → disposable PostgreSQL. No /api/**
// interception. No real Telegram/Kimia traffic; synthetic D05U fixture data only.
//
// E2E-D09U-1 Manager/Owner configure the warning duration via real UI→API→PG
//             (preview/confirm/version, disable, stale 409 conflict, validation).
// E2E-D09U-2 Operator claims a queue item; past the 1-minute threshold the ReviewQueue
//             row shows the amber «هشدار مهلت» tag + «فراتر از آگاهی…» copy and the
//             warnings/escalation audit table shows the persisted warning (escalatedTo=101),
//             advisory only (ownership unchanged, no duplicate warning, audit activity).
// E2E-D09U-3 No authority-ceiling / value-based second-approval controls or endpoints exist;
//             existing independent approval and role permissions remain unchanged.
// E2E-D09U-4 Unauthorized hidden/403 (operator/accountant/support, anonymous 401),
//             existing UI contracts, dark/mobile/no overflow/no console errors, restart
//             persistence from PostgreSQL.
//
// Run with a disposable PostgreSQL server:
//   GOLDSETTLE_TEST_PG=<disposable> NODE_PATH=<playwright folder> \
//   CHROMIUM_PATH=<chrome/chromium> node tests/e2e-real/48-queue-warning.cjs
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const h = require('./lib/harness.cjs');

// Fixture variants used by this script: D05U adds two synthetic reviewable receipts and
// enables the review policy so the operator can claim an item; SUPPORT/ACCOUNTANT add
// the synthetic Support/Accountant staff tokens for the unauthorized role checks.
process.env.GOLDSETTLE_REAL_E2E_D05U = '1';
process.env.GOLDSETTLE_REAL_E2E_SUPPORT = '1';
process.env.GOLDSETTLE_REAL_E2E_ACCOUNTANT = '1';

const NAME = '48-queue-warning';
const TITLE = 'هشدار صف';
const SECTION = 'هشدار عدم فعالیت صف';
const CONFIRM_LABEL = 'ثبت مدت هشدار عدم فعالیت صف';
const VALIDATION = 'مدت هشدار باید عددی مثبت باشد.';
const CONFLICT = 'تنظیمات هشدار صف تغییر کرده است؛ اطلاعات را تازه کنید.';
const SUCCESS = 'مدت هشدار عدم فعالیت صف ثبت شد.';
const WARNING_TAG = 'هشدار مهلت';
const WARNING_COPY = 'فراتر از آستانه — نیازمند بررسی';
const faNumber = new Intl.NumberFormat('fa-IR');
const normalize = text => String(text ?? '').replace(/\s+/g, ' ').trim();
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
async function overflow(page) {
  return page.evaluate(() => ({
    sw: document.documentElement.scrollWidth,
    iw: window.innerWidth,
    overflow: document.documentElement.scrollWidth > window.innerWidth
  }));
}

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

async function waitFor(predicate, label, timeout = 30000) {
  const deadline = Date.now() + timeout;
  while (Date.now() < deadline) {
    const value = await predicate();
    if (value) return value;
    await delay(150);
  }
  throw new Error(`timed out waiting for ${label}`);
}

function countApi(panel, method, apiPath, status) {
  return panel.api.filter(entry => entry.method === method && entry.path === apiPath &&
    (status === undefined || entry.status === status)).length;
}

function trackSettings(page) {
  const requests = [];
  const responses = [];
  page.on('request', request => {
    const url = new URL(request.url());
    if (!url.pathname.startsWith('/api/review/queue/settings')) return;
    requests.push({
      method: request.method(), path: url.pathname,
      approval: request.headers()['x-goldsettle-approval'] || null,
      postData: request.postData()
    });
  });
  page.on('response', response => {
    const url = new URL(response.url());
    if (!url.pathname.startsWith('/api/review/queue/settings')) return;
    const entry = { method: response.request().method(), path: url.pathname, status: response.status(), body: null };
    responses.push(entry);
    response.json().then(body => { entry.body = body; }).catch(() => { entry.body = null; });
  });
  return { requests, responses };
}

function cleanPanel(panel, expected = {}) {
  let excluded = 0;
  panel.failedResponses = panel.failedResponses.filter(entry => {
    const confirmChallenge = entry.method === 'POST' && entry.path === '/api/review/queue/settings/confirm' && entry.status === 403;
    const settingsConflict = entry.method === 'POST' &&
      (entry.path === '/api/review/queue/settings/preview' || entry.path === '/api/review/queue/settings/confirm') &&
      entry.status === 409;
    const claimChallenge = entry.method === 'POST' && entry.path === '/api/review/queue/5' && entry.status === 403;
    if (confirmChallenge || settingsConflict || claimChallenge) { excluded += 1; return false; }
    return true;
  });
  h.assertClean(panel);
  assert.equal(panel.interceptCalls.length, 0, 'zero page.route interception registered');
  assert.equal(panel.nonLoopback.length, 0, 'loopback only');
  return excluded;
}

async function getSettings(baseUrl, token) {
  const response = await h.apiRequest(baseUrl, '/api/review/queue/settings', { token });
  return response;
}

async function queueItem(baseUrl, token, messageId) {
  const response = await h.apiRequest(baseUrl, '/api/review/queue', { token });
  assert.equal(response.status, 200, `GET /api/review/queue (${response.status})`);
  return (response.json || []).find(item => item.messageId === messageId) || null;
}

async function apiApprove(baseUrl, token, actorId, warningMinutes) {
  const current = await getSettings(baseUrl, token);
  assert.equal(current.status, 200, 'settings read for API update');
  const preview = await h.apiRequest(baseUrl, '/api/review/queue/settings/preview', {
    token, method: 'POST', body: { warningMinutes, expectedVersion: current.json.version }
  });
  assert.equal(preview.status, 200, `preview ${warningMinutes} (${preview.status})`);
  const first = await h.apiRequest(baseUrl, '/api/review/queue/settings/confirm', {
    token, method: 'POST', body: { preview: preview.json.preview }
  });
  assert.equal(first.status, 403, 'confirm is challenged by the real independent approval gate');
  assert.equal(first.json.approvalRequired, true);
  assert.equal(first.json.approval.action, CONFIRM_LABEL);
  const control = await fetch(baseUrl + '/__test/telegram/approve', {
    method: 'POST', headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ command: first.json.approval.command, userId: actorId })
  });
  assert.equal(control.status, 204, 'synthetic Telegram approval accepted');
  const retry = await h.apiRequest(baseUrl, '/api/review/queue/settings/confirm', {
    token, method: 'POST', body: { preview: preview.json.preview },
    headers: { 'X-GoldSettle-Approval': first.json.approval.id }
  });
  assert.equal(retry.status, 200, `confirm ${warningMinutes} (${retry.status})`);
  return retry.json;
}

async function confirmThroughModal(page, baseUrl, actorId) {
  const dialog = page.getByRole('dialog', { name: 'تأیید مستقل عملیات', exact: true });
  await dialog.waitFor();
  const text = normalize(await dialog.innerText());
  assert.ok(text.includes(CONFIRM_LABEL), 'approval modal names the exact panel operation');
  const command = (await dialog.locator('code').innerText()).trim();
  assert.match(command, /^\/approve [0-9A-F]{32}$/, 'approval modal shows the real /approve command');
  const control = await fetch(baseUrl + '/__test/telegram/approve', {
    method: 'POST', headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ command, userId: actorId })
  });
  assert.equal(control.status, 204, 'synthetic Telegram approval accepted');
  await dialog.getByRole('button', { name: 'تأیید کردم؛ ادامه عملیات', exact: true }).click();
  await dialog.waitFor({ state: 'hidden' });
  return command;
}

async function openOwnerAuthority(page, baseUrl, token, width = 1440) {
  await page.goto(baseUrl + '/');
  await h.waitForLogin(page);
  await h.login(page, token);
  await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
  if (width <= 960) {
    await page.locator('.nav-burger').click();
    await page.locator('.rail').waitFor({ state: 'visible' });
  }
  await page.locator('.rail-nav .rail-link').filter({ hasText: TITLE }).click();
  await page.getByRole('heading', { name: TITLE, level: 1, exact: true }).waitFor();
  await page.getByRole('heading', { name: SECTION, level: 2, exact: true }).waitFor();
}

async function auditScreenDom(page) {
  return page.evaluate(() => {
    const root = document.querySelector('.queue-warning-screen');
    const nameOf = el => {
      const aria = el.getAttribute('aria-label');
      if (aria) return aria.replace(/\s+/g, ' ').trim();
      const labels = el.labels ? [...el.labels].map(label => label.textContent).join(' ') : '';
      return (labels || el.textContent || '').replace(/\s+/g, ' ').trim();
    };
    const visible = el => {
      const style = getComputedStyle(el);
      if (style.display === 'none' || style.visibility === 'hidden') return false;
      const rect = el.getBoundingClientRect();
      return rect.width > 0 && rect.height > 0;
    };
    return {
      text: root.innerText,
      controls: [...root.querySelectorAll('button, input, select, textarea, a, summary')].filter(visible).map(nameOf),
      headings: [...root.querySelectorAll('h1, h2, h3, h4')].map(el => el.textContent.replace(/\s+/g, ' ').trim()),
      headers: [...root.querySelectorAll('table th')].map(el => el.textContent.trim()),
      inputs: [...root.querySelectorAll('input')].map(el => ({ name: el.name, type: el.type, inputMode: el.getAttribute('inputmode') }))
    };
  });
}

function assertNoAuthorityControls(dom, label) {
  const allowedControls = ['مدت هشدار (دقیقه)', 'غیرفعال کردن هشدار', 'پیش‌نمایش تغییر', 'ثبت با تأیید مستقل', 'تازه‌سازی'];
  assert.deepEqual([...dom.controls].sort(), [...allowedControls].sort(), `${label}: only queue-warning controls exist`);
  assert.deepEqual(dom.controls.filter(name => /سقف|اختیار|مبلغ|تأیید دوم|حداقل|حداکثر/.test(name)), [],
    `${label}: no authority-ceiling or value-based approval controls`);
  assert.deepEqual(dom.headings.filter(name => /سقف|اختیار مالی|تأیید دوم|حداقل|حداکثر/.test(name)), [],
    `${label}: no authority-ceiling section headings`);
  assert.deepEqual(dom.headers.filter(name => /سقف|اختیار|حداقل|حداکثر|تأیید دوم/.test(name)), [],
    `${label}: no authority-ceiling table columns`);
  assert.equal(/سقف‌های اختیار|سقف اختیار مالی|جدول سقف|حداقل اعتبار|حداکثر اعتبار/.test(dom.text), false,
    `${label}: no authority-ceiling copy`);
  assert.equal(/تومان|ریال/.test(dom.text), false, `${label}: no monetary/sample values`);
  assert.deepEqual(dom.inputs, [
    { name: 'warningMinutes', type: 'text', inputMode: 'numeric' },
    { name: 'disableWarning', type: 'checkbox', inputMode: null }
  ], `${label}: only the warning duration input and disable checkbox exist`);
}

function assertSettingsEndpoints(requests, label) {
  const allowed = new Set([
    'GET /api/review/queue/settings',
    'POST /api/review/queue/settings/preview',
    'POST /api/review/queue/settings/confirm'
  ]);
  for (const entry of requests) {
    assert.ok(allowed.has(`${entry.method} ${entry.path}`), `${label}: unexpected settings endpoint ${entry.method} ${entry.path}`);
    assert.equal(/authority|ceiling|second-approval|value-approval/i.test(entry.path), false, `${label}: no authority endpoint called`);
    if (entry.postData) {
      const body = JSON.parse(entry.postData);
      if (entry.path.endsWith('/preview')) {
        assert.deepEqual(Object.keys(body).sort(), ['expectedVersion', 'warningMinutes'], `${label}: preview body keys`);
      } else if (entry.path.endsWith('/confirm')) {
        assert.deepEqual(Object.keys(body), ['preview'], `${label}: confirm body carries only the preview id`);
      }
    }
  }
}

(async () => {
  let env;
  let host;
  let browser;
  const panels = [];
  const record = { scenario: 'E2E-D09U-1..4', task: 'D09U', steps: [] };
  const shotsDir = process.env.GOLDSETTLE_D09U_SHOTS || path.join(os.tmpdir(), 'gs-d09u-shots');
  fs.mkdirSync(shotsDir, { recursive: true });

  try {
    env = await h.createEnvironment();
    browser = await h.launch();
    const ownerToken = env.manifest.ownerToken;
    const managerToken = env.manifest.managerToken;
    const operatorToken = env.manifest.operatorToken;
    const accountantToken = env.manifest.accountantToken;
    const supportToken = env.manifest.supportToken;
    const ownerId = env.manifest.ownerId;
    const managerId = env.manifest.managerId;
    const operatorId = env.manifest.operatorId;
    assert.ok(accountantToken && supportToken, 'accountant/support fixture tokens available');
    assert.equal(env.manifest.d05u, true, 'D05U fixture variant active (reviewable receipts + review policy)');

    await step('static-zero-api-interception', async () => {
      const hits = h.scanForApiRouteInterception();
      assert.deepEqual(hits, [], `tests/e2e-real must not register page.route for /api/: ${hits.join('; ')}`);
      record.staticInterceptionHits = hits.length;
    });

    let baseline;
    let managerPanel;
    let ownerPanel;
    let operatorPanel;
    let managerTrack;
    let ownerTrack;
    const managerApprovals = [];

    await step('start-real-host-baseline-unconfigured-and-unauthorized-api', async () => {
      host = await h.startPolicyHost(env);
      assert.equal(host.ready, true);
      assert.equal(host.port, env.port, 'host relay listens on the fixture loopback port');
      assert.ok(fs.existsSync(path.join(env.manifest.dataPath, 'store.postgres')), 'PostgreSQL activation marker missing');
      record.fixture = {
        panelPort: env.manifest.panelPort, database: env.manifest.database,
        d05u: env.manifest.d05u, stageSourceSha256: env.manifest.stageSourceSha256
      };
      const ownerState = await h.apiRequest(host.baseUrl, '/api/state', { token: ownerToken });
      assert.equal(ownerState.status, 200);
      baseline = {
        orders: ownerState.json.state.orders.length,
        entries: ownerState.json.state.entries.length,
        messages: ownerState.json.state.messages.length
      };
      const initial = await getSettings(host.baseUrl, ownerToken);
      assert.equal(initial.status, 200);
      assert.equal(initial.json.warningMinutes, null, 'no default duration invented');
      assert.equal(initial.json.version, 0);
      assert.deepEqual(initial.json.history, []);
      assert.deepEqual(initial.json.warnings, []);
      const managerRead = await getSettings(host.baseUrl, managerToken);
      assert.equal(managerRead.status, 200);
      assert.equal(managerRead.json.version, 0);
      const items = await h.apiRequest(host.baseUrl, '/api/review/queue', { token: ownerToken });
      assert.equal(items.status, 200);
      assert.ok((items.json || []).some(item => item.messageId === 5 && item.canClaim === true), 'synthetic receipt 5 is claimable');
      assert.equal(await h.apiRequest(host.baseUrl, '/api/review/queue/settings', {}).then(r => r.status), 401, 'anonymous settings read 401');
      record.baseline = { ...baseline, settingsVersion: initial.json.version, warningMinutes: initial.json.warningMinutes };
    });

    await step('e2e-d09u-1-manager-ui-configures-duration-preview-confirm-version', async () => {
      managerPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(managerPanel);
      managerTrack = trackSettings(managerPanel.page);
      managerPanel.page.on('dialog', async dialog => {
        if (dialog.type() !== 'prompt') { await dialog.accept().catch(() => {}); return; }
        const command = dialog.defaultValue();
        const response = await fetch(env.baseUrl + '/__test/telegram/approve', {
          method: 'POST', headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ command, userId: managerId })
        });
        managerApprovals.push({ command, status: response.status });
        if (!response.ok) { await dialog.dismiss().catch(() => {}); return; }
        await dialog.accept().catch(() => {});
      });
      const page = managerPanel.page;
      await page.goto(env.baseUrl + '/');
      await h.waitForLogin(page);
      await h.login(page, managerToken);
      await page.getByRole('heading', { name: TITLE, level: 1, exact: true }).waitFor();
      await page.getByRole('heading', { name: SECTION, level: 2, exact: true }).waitFor();
      assert.equal(await page.locator('.rail-shell').count(), 0, 'manager branch has no rail');
      await page.getByText('مدت هشدار تنظیم نشده است', { exact: true }).waitFor();

      // Manager configures 1 minute using a Persian digit (normalized to Latin before sending).
      await page.getByLabel('مدت هشدار (دقیقه)', { exact: true }).fill('۱');
      await page.getByRole('button', { name: 'پیش‌نمایش تغییر', exact: true }).click();
      const preview = page.getByRole('region', { name: 'پیش‌نمایش تغییر هشدار صف', exact: true });
      await preview.waitFor();
      const previewText = normalize(await preview.innerText());
      assert.ok(previewText.includes('مقدار جدید: ' + faNumber.format(1) + ' دقیقه'), 'preview shows the new duration');
      assert.ok(previewText.includes('نسخهٔ پایه ' + faNumber.format(0)), 'preview shows base version 0');
      await page.getByRole('button', { name: 'ثبت با تأیید مستقل', exact: true }).click();
      await confirmThroughModal(page, env.baseUrl, managerId);
      await page.getByText(SUCCESS, { exact: true }).waitFor();
      await page.reload();
      await h.waitForLogin(page);
      await h.login(page, managerToken);
      await page.getByRole('heading', { name: TITLE, level: 1, exact: true }).waitFor();
      await page.locator('.queue-warning-screen').getByText('نسخهٔ فعلی ' + faNumber.format(1), { exact: false }).first().waitFor();

      const confirmRequests = managerTrack.requests.filter(entry => entry.method === 'POST' && entry.path === '/api/review/queue/settings/confirm');
      const confirmResponses = managerTrack.responses.filter(entry => entry.method === 'POST' && entry.path === '/api/review/queue/settings/confirm');
      assert.equal(confirmRequests.length, 2, 'one challenged confirm call + one approved retry');
      assert.equal(confirmRequests[0].approval, null, 'first confirm call has no approval header');
      assert.ok(confirmRequests[1].approval, 'approved retry carries the real approval header');
      assert.equal(confirmRequests[0].postData, confirmRequests[1].postData, 'retry sends the identical confirm body');
      assert.equal(JSON.parse(confirmRequests[0].postData).preview.length, 36, 'confirm body carries the preview id');
      assert.equal(confirmResponses[0].status, 403);
      assert.equal(confirmResponses[0].body.approvalRequired, true);
      assert.equal(confirmResponses[0].body.approval.action, CONFIRM_LABEL);
      assert.match(confirmResponses[0].body.approval.command, /^\/approve [0-9A-F]{32}$/);
      assert.equal(confirmRequests[1].approval, confirmResponses[0].body.approval.id, 'retry uses the exact approval id');
      assert.equal(confirmResponses[1].status, 200);
      assert.equal(confirmResponses[1].body.warningMinutes, 1);
      assert.equal(confirmResponses[1].body.version, 1);
      assert.equal(confirmResponses[1].body.updatedBy, String(managerId));

      const readback = await getSettings(host.baseUrl, managerToken);
      assert.equal(readback.json.version, 1);
      assert.equal(readback.json.warningMinutes, 1);
      assert.equal(readback.json.updatedBy, String(managerId));
      assert.equal(readback.json.history.length, 1);
      assert.equal(readback.json.history[0].version, 1);
      assert.equal(readback.json.history[0].warningMinutes, 1);
      const ownerReadback = await getSettings(host.baseUrl, ownerToken);
      assert.equal(ownerReadback.json.version, 1, 'PostgreSQL readback as owner: version 1');
      assert.equal(ownerReadback.json.warningMinutes, 1);
      record.managerConfigure = { version: 1, warningMinutes: 1, updatedBy: readback.json.updatedBy, challengeStatus: 403, approvedStatus: 200 };
    });

    await step('e2e-d09u-1-owner-ui-conflict-disable-reenable-and-approval', async () => {
      ownerPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(ownerPanel);
      ownerTrack = trackSettings(ownerPanel.page);
      const page = ownerPanel.page;
      await page.goto(env.baseUrl + '/');
      await h.waitForLogin(page);
      await h.login(page, ownerToken);
      await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      const railLabels = (await page.locator('.rail-nav .rail-link .rail-label').allTextContents()).map(text => text.trim());
      const dashboardIndex = railLabels.indexOf('داشبورد تسویه');
      assert.ok(dashboardIndex >= 0 && railLabels[dashboardIndex + 1] === TITLE && railLabels[dashboardIndex + 2] === 'سابقه ارسال و دریافت',
        'owner rail places «هشدار صف» after «داشبورد تسویه» and before «سابقه ارسال و دریافت»');
      await page.locator('.rail-nav .rail-link').filter({ hasText: TITLE }).click();
      await page.getByRole('heading', { name: TITLE, level: 1, exact: true }).waitFor();
      await page.getByRole('heading', { name: SECTION, level: 2, exact: true }).waitFor();
      const screen = page.locator('.queue-warning-screen');
      await screen.getByText('نسخهٔ فعلی ' + faNumber.format(1), { exact: false }).first().waitFor();
      await screen.getByText(faNumber.format(1) + ' دقیقه', { exact: true }).first().waitFor();
      assert.equal((await page.locator('.rail-link[aria-current="page"] .rail-label').innerText()).trim(), TITLE);

      // Another actor updates the setting: the open owner screen is now stale (409 conflict).
      const second = await apiApprove(host.baseUrl, managerToken, managerId, 2);
      assert.equal(second.version, 2);
      assert.equal(second.warningMinutes, 2);
      await page.getByLabel('مدت هشدار (دقیقه)', { exact: true }).fill('3');
      await page.getByRole('button', { name: 'پیش‌نمایش تغییر', exact: true }).click();
      await screen.getByText(CONFLICT, { exact: true }).waitFor();
      assert.equal(await screen.getByRole('region', { name: 'پیش‌نمایش تغییر هشدار صف', exact: true }).count(), 0, 'stale preview is not shown');
      await screen.getByRole('button', { name: 'تازه‌سازی', exact: true }).click();
      await screen.getByText('نسخهٔ فعلی ' + faNumber.format(2), { exact: false }).first().waitFor();
      await screen.getByText(faNumber.format(2) + ' دقیقه', { exact: true }).first().waitFor();

      // Client validation: non-positive/non-numeric input never calls the preview API.
      const previewCallsBefore = ownerTrack.requests.filter(entry => entry.path === '/api/review/queue/settings/preview').length;
      await page.getByLabel('مدت هشدار (دقیقه)', { exact: true }).fill('۰');
      await page.getByRole('button', { name: 'پیش‌نمایش تغییر', exact: true }).click();
      await screen.getByText(VALIDATION, { exact: true }).waitFor();
      await page.getByLabel('مدت هشدار (دقیقه)', { exact: true }).fill('');
      await page.getByRole('button', { name: 'پیش‌نمایش تغییر', exact: true }).click();
      await screen.getByText(VALIDATION, { exact: true }).waitFor();
      assert.equal(ownerTrack.requests.filter(entry => entry.path === '/api/review/queue/settings/preview').length, previewCallsBefore,
        'client validation blocks the preview API');

      // Owner disables the warning (null) via preview/confirm/version 3.
      await page.getByLabel('غیرفعال کردن هشدار', { exact: true }).check();
      assert.equal(await page.getByLabel('مدت هشدار (دقیقه)', { exact: true }).isDisabled(), true, 'duration input disabled when disable is checked');
      await page.getByRole('button', { name: 'پیش‌نمایش تغییر', exact: true }).click();
      const preview = page.getByRole('region', { name: 'پیش‌نمایش تغییر هشدار صف', exact: true });
      await preview.waitFor();
      assert.ok(normalize(await preview.innerText()).includes('مقدار جدید: غیرفعال'), 'preview shows disabled state');
      await page.getByRole('button', { name: 'ثبت با تأیید مستقل', exact: true }).click();
      await confirmThroughModal(page, env.baseUrl, ownerId);
      await screen.getByText(SUCCESS, { exact: true }).waitFor();
      await screen.getByText('مدت هشدار تنظیم نشده است', { exact: true }).waitFor();
      await screen.getByText('پیکربندی‌نشده', { exact: true }).waitFor();
      await screen.getByText('نسخهٔ فعلی ' + faNumber.format(3), { exact: false }).first().waitFor();
      const disabledRead = await getSettings(host.baseUrl, ownerToken);
      assert.equal(disabledRead.json.version, 3);
      assert.equal(disabledRead.json.warningMinutes, null, 'disable persisted as null (no default invented)');
      assert.equal(disabledRead.json.updatedBy, String(ownerId));

      // Owner re-enables 1 minute via preview/confirm/version 4 (threshold for E2E-D09U-2).
      await page.getByLabel('غیرفعال کردن هشدار', { exact: true }).uncheck();
      await page.getByLabel('مدت هشدار (دقیقه)', { exact: true }).fill('1');
      await page.getByRole('button', { name: 'پیش‌نمایش تغییر', exact: true }).click();
      await preview.waitFor();
      assert.ok(normalize(await preview.innerText()).includes('مقدار جدید: ' + faNumber.format(1) + ' دقیقه'));
      await page.getByRole('button', { name: 'ثبت با تأیید مستقل', exact: true }).click();
      await confirmThroughModal(page, env.baseUrl, ownerId);
      await screen.getByText(SUCCESS, { exact: true }).waitFor();
      await screen.getByText('نسخهٔ فعلی ' + faNumber.format(4), { exact: false }).first().waitFor();
      await screen.getByText(faNumber.format(1) + ' دقیقه', { exact: true }).first().waitFor();

      // Every confirm went through the real independent approval (challenge 403 + approved retry).
      const confirms = ownerTrack.requests.filter(entry => entry.method === 'POST' && entry.path === '/api/review/queue/settings/confirm');
      const confirmResponses = ownerTrack.responses.filter(entry => entry.method === 'POST' && entry.path === '/api/review/queue/settings/confirm');
      assert.equal(confirms.length, 4, 'two owner confirms: each challenged once and retried once with approval');
      for (const index of [0, 2]) {
        assert.equal(confirms[index].approval, null, 'first call of a confirm has no approval header');
        assert.ok(confirms[index + 1].approval, 'retry call carries the approval header');
        assert.equal(confirms[index].postData, confirms[index + 1].postData, 'identical confirm body per attempt');
        const challenge = confirmResponses[index];
        assert.equal(challenge.status, 403);
        assert.equal(challenge.body.approvalRequired, true);
        assert.equal(challenge.body.approval.action, CONFIRM_LABEL);
        assert.equal(confirms[index + 1].approval, challenge.body.approval.id);
        assert.equal(confirmResponses[index + 1].status, 200);
      }

      const finalRead = await getSettings(host.baseUrl, ownerToken);
      assert.equal(finalRead.json.version, 4);
      assert.equal(finalRead.json.warningMinutes, 1);
      assert.equal(finalRead.json.updatedBy, String(ownerId));
      assert.deepEqual(finalRead.json.history.map(item => [item.version, item.warningMinutes, item.updatedBy]), [
        [1, 1, String(managerId)], [2, 2, String(managerId)], [3, null, String(ownerId)], [4, 1, String(ownerId)]
      ], 'versioned settings history persisted in PostgreSQL');
      record.ownerConfigure = {
        versions: finalRead.json.history.map(item => item.version),
        durations: finalRead.json.history.map(item => item.warningMinutes)
      };
    });

    await step('e2e-d09u-2-operator-claim-warning-tag-and-advisory-audit', async () => {
      operatorPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(operatorPanel);
      const page = operatorPanel.page;
      const operatorDialogs = [];
      page.on('dialog', async dialog => {
        if (dialog.type() !== 'prompt') { await dialog.accept().catch(() => {}); return; }
        const command = dialog.defaultValue();
        const response = await fetch(env.baseUrl + '/__test/telegram/approve', {
          method: 'POST', headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ command, userId: operatorId })
        });
        operatorDialogs.push({ type: dialog.type(), message: dialog.message(), command, status: response.status });
        if (!response.ok) { await dialog.dismiss().catch(() => {}); return; }
        await dialog.accept().catch(() => {});
      });
      await page.goto(env.baseUrl + '/');
      await h.waitForLogin(page);
      await h.login(page, operatorToken);
      await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      assert.equal(await page.locator('.rail-link').filter({ hasText: TITLE }).count(), 0, 'operator has no queue-warning rail tab');
      await page.locator('.rail-nav .rail-link').filter({ hasText: 'صف بررسی فیش' }).click();
      await page.getByRole('heading', { name: 'صف بررسی فیش', exact: true }).waitFor();
      const rowButton = page.getByRole('button', { name: `فیش ${faNumber.format(5)}`, exact: true });
      await rowButton.waitFor();
      await rowButton.click();
      const claimButton = page.getByRole('button', { name: 'برداشت فیش', exact: true });
      await claimButton.waitFor();
      await claimButton.click();
      const claimed = await waitFor(async () => {
        const item = await queueItem(host.baseUrl, ownerToken, 5);
        return item && item.owner === String(operatorId) ? item : null;
      }, 'operator claim persisted in PostgreSQL', 20000);
      assert.ok(operatorDialogs.some(entry => entry.type === 'prompt' && entry.message.includes('بررسی فیش') && entry.status === 204),
        'claim used the preserved existing independent approval prompt');
      assert.equal(claimed.queueWarning.thresholdMinutes, 1, 'queue read exposes the configured threshold');
      assert.equal(claimed.queueWarning.warned, false, 'no warning at claim time');
      assert.equal(claimed.queueWarning.escalatedTo, null, 'no escalation before the threshold is crossed');
      const claimAt = Date.now();
      const beforeThreshold = await getSettings(host.baseUrl, ownerToken);
      assert.equal(beforeThreshold.json.warnings.length, 0, 'no warning persisted before the threshold');

      // Wait past the 1-minute threshold (strictly greater), then refresh the real queue.
      const remaining = claimAt + 64000 - Date.now();
      if (remaining > 0) await delay(remaining);
      await page.getByRole('button', { name: 'بارخوانی همه', exact: true }).click();
      const targetRow = page.locator('table tbody tr').filter({ has: page.getByRole('button', { name: `فیش ${faNumber.format(5)}`, exact: true }) });
      await waitFor(async () => normalize(await targetRow.innerText()).includes(WARNING_TAG), 'amber queue warning tag on claimed row', 30000);
      const rowText = normalize(await targetRow.innerText());
      assert.ok(rowText.includes(WARNING_TAG), 'claimed row past threshold shows the amber tag «هشدار مهلت»');
      assert.ok(rowText.includes(WARNING_COPY), 'claimed row past threshold shows «فراتر از آستانه — نیازمند بررسی»');
      assert.ok(rowText.includes(String(operatorId)), 'row still shows the same owner (no ownership change)');

      const warned = await queueItem(host.baseUrl, ownerToken, 5);
      assert.equal(warned.owner, String(operatorId), 'warning is advisory: ownership unchanged');
      assert.equal(warned.status, 'open', 'warning is advisory: status unchanged');
      assert.equal(warned.canClaim, false, 'case stays claimed');
      assert.equal(warned.queueWarning.warned, true);
      assert.equal(warned.queueWarning.thresholdMinutes, 1);
      assert.equal(warned.queueWarning.escalatedTo, String(ownerId), 'escalation target is the configured existing Owner');
      assert.ok(warned.queueWarning.ageMinutes >= 1, 'idle duration is at least one minute');
      assert.ok(warned.queueWarning.claimedAt && warned.queueWarning.lastActivityAt);

      const afterWarning = await getSettings(host.baseUrl, ownerToken);
      assert.equal(afterWarning.json.warnings.length, 1, 'exactly one warning persisted');
      const warning = afterWarning.json.warnings[0];
      assert.equal(warning.messageId, 5);
      assert.equal(warning.owner, String(operatorId));
      assert.equal(warning.escalatedTo, String(ownerId));
      assert.equal(warning.customer, '12');
      assert.equal(warning.thresholdMinutes, 1);
      assert.equal(warning.settingsVersion, 4);
      assert.ok(warning.ageMinutes >= 1);
      assert.equal(warning.status, 'warned');

      // Repeated reads never duplicate the warning or the audit activity.
      await h.apiRequest(host.baseUrl, '/api/review/queue', { token: ownerToken });
      await h.apiRequest(host.baseUrl, '/api/review/queue', { token: operatorToken });
      const repeated = await getSettings(host.baseUrl, ownerToken);
      assert.equal(repeated.json.warnings.length, 1, 'repeated queue/settings reads do not duplicate the warning');
      const ownerState = await h.apiRequest(host.baseUrl, '/api/state', { token: ownerToken });
      const activity = ownerState.json.state.activity;
      const warningActivity = activity.filter(item => item.kind === 'queue_warning');
      const settingsActivity = activity.filter(item => item.kind === 'queue_warning_settings');
      assert.equal(warningActivity.length, 1, 'one queue_warning audit activity');
      assert.ok(warningActivity[0].outcome.includes('threshold=1') && warningActivity[0].outcome.includes('owner=' + operatorId) &&
        warningActivity[0].outcome.includes('escalatedTo=' + ownerId) && warningActivity[0].outcome.includes('settingsVersion=4'),
      'queue_warning audit activity carries threshold/owner/escalation/settingsVersion');
      assert.equal(settingsActivity.length, 4, 'four queue_warning_settings audit activities for versions 1..4');

      // Manager branch shows the warnings/escalation audit table (scoped to customer 12).
      const managerScreen = managerPanel.page.locator('.queue-warning-screen');
      await managerScreen.getByRole('button', { name: 'تازه‌سازی', exact: true }).click();
      const managerRows = managerScreen.locator('table.r-table').last().locator('tbody tr');
      await waitFor(async () => (await managerRows.count()) === 1, 'manager warnings audit row', 20000);
      const managerRow = managerRows.first();
      assert.ok(normalize(await managerRow.locator('td[data-l="مورد"]').innerText()).includes(`فیش ${faNumber.format(5)}`));
      assert.ok(normalize(await managerRow.locator('td[data-l="مورد"]').innerText()).includes('12'));
      assert.equal(normalize(await managerRow.locator('td[data-l="مسئول"]').innerText()), String(operatorId));
      const timingCell = normalize(await managerRow.locator('td[data-l="زمان شروع/آخرین فعالیت"]').innerText());
      assert.ok(timingCell.includes('شروع') && timingCell.includes('آخرین فعالیت'), 'claimed/last-activity timestamps rendered');
      assert.ok(normalize(await managerRow.locator('td[data-l="مدت بی‌فعالیتی"]').innerText()).includes('دقیقه'));
      const statusCell = normalize(await managerRow.locator('td[data-l="وضعیت هشدار"]').innerText());
      assert.ok(statusCell.includes(WARNING_TAG) && statusCell.includes(WARNING_COPY), 'warning status cell shows the amber tag and threshold copy');
      assert.equal(normalize(await managerRow.locator('td[data-l="مسئول ارجاع"]').innerText()), String(ownerId));
      const managerRead = await getSettings(host.baseUrl, managerToken);
      assert.equal(managerRead.json.warnings.length, 1, 'manager-scoped warnings readback from PostgreSQL');

      // Owner authority tab shows the same warnings/escalation audit + settings history.
      const ownerScreen = ownerPanel.page.locator('.queue-warning-screen');
      await ownerScreen.getByRole('button', { name: 'تازه‌سازی', exact: true }).click();
      const ownerWarningRows = ownerScreen.locator('section[aria-label="هشدارهای صف"] table.r-table tbody tr');
      await waitFor(async () => (await ownerWarningRows.count()) === 1, 'owner warnings audit row', 20000);
      assert.ok(normalize(await ownerWarningRows.first().innerText()).includes(WARNING_TAG));
      assert.equal(await ownerScreen.locator('section[aria-label="هشدار عدم فعالیت صف"] table.r-table tbody tr').count(), 4,
        'settings history shows four versions');

      record.warning = {
        messageId: 5, owner: warning.owner, escalatedTo: warning.escalatedTo, thresholdMinutes: warning.thresholdMinutes,
        ageMinutes: warning.ageMinutes, settingsVersion: warning.settingsVersion,
        queueWarningTag: WARNING_TAG, queueWarningCopy: WARNING_COPY,
        auditActivity: warningActivity.length, settingsActivity: settingsActivity.length
      };
    });

    await step('e2e-d09u-3-no-authority-ceiling-or-value-based-second-approval', async () => {
      const ownerDom = await auditScreenDom(ownerPanel.page);
      assertNoAuthorityControls(ownerDom, 'owner authority screen');
      const managerDom = await auditScreenDom(managerPanel.page);
      assertNoAuthorityControls(managerDom, 'manager branch');
      assertSettingsEndpoints(ownerTrack.requests, 'owner panel');
      assertSettingsEndpoints(managerTrack.requests, 'manager panel');
      // Existing role permissions/independent approvals remain the only authority path.
      assert.ok(managerTrack.requests.filter(entry => entry.method === 'POST' && entry.path.endsWith('/confirm'))
        .some(entry => entry.approval), 'manager confirm used the existing independent approval header');
      assert.ok(ownerTrack.requests.filter(entry => entry.method === 'POST' && entry.path.endsWith('/confirm'))
        .some(entry => entry.approval), 'owner confirm used the existing independent approval header');
      // Existing screens still respond (review queue + dashboard) after the change.
      const page = ownerPanel.page;
      await page.locator('.rail-nav .rail-link').filter({ hasText: 'صف بررسی فیش' }).click();
      await page.getByRole('heading', { name: 'صف بررسی فیش', exact: true }).waitFor();
      await page.getByRole('button', { name: `فیش ${faNumber.format(5)}`, exact: true }).waitFor();
      assert.ok(await page.getByRole('button', { name: `فیش ${faNumber.format(5)}`, exact: true }).count() >= 1,
        'existing review queue still lists the synthetic receipt');
      await page.locator('.rail-nav .rail-link').filter({ hasText: 'هشدار صف' }).click();
      await page.getByRole('heading', { name: TITLE, level: 1, exact: true }).waitFor();
      await page.locator('.rail-nav .rail-link').filter({ hasText: 'داشبورد تسویه' }).click();
      await page.getByRole('heading', { name: 'داشبورد تسویه', level: 2, exact: true }).waitFor();
      await page.locator('.rail-nav .rail-link').filter({ hasText: 'هشدار صف' }).click();
      await page.getByRole('heading', { name: TITLE, level: 1, exact: true }).waitFor();
      record.noAuthorityControls = { ownerControls: ownerDom.controls.length, managerControls: managerDom.controls.length };
    });

    await step('e2e-d09u-4-unauthorized-hidden-403-and-visual-responsive', async () => {
      // Direct API: anonymous 401; operator/accountant/support 403 for read/preview/confirm; no mutation.
      assert.equal((await h.apiRequest(host.baseUrl, '/api/review/queue/settings', {})).status, 401, 'anonymous GET settings 401');
      assert.equal((await h.apiRequest(host.baseUrl, '/api/review/queue/settings/preview', { body: { warningMinutes: 5, expectedVersion: 4 } })).status, 401,
        'anonymous preview 401');
      for (const [role, token] of [['operator', operatorToken], ['accountant', accountantToken], ['support', supportToken]]) {
        const read = await getSettings(host.baseUrl, token);
        assert.equal(read.status, 403, `${role} GET settings 403`);
        const preview = await h.apiRequest(host.baseUrl, '/api/review/queue/settings/preview', {
          token, body: { warningMinutes: 5, expectedVersion: 4 }
        });
        assert.equal(preview.status, 403, `${role} preview 403`);
        const confirm = await h.apiRequest(host.baseUrl, '/api/review/queue/settings/confirm', {
          token, body: { preview: '00000000-0000-0000-0000-000000000000' }
        });
        assert.equal(confirm.status, 403, `${role} confirm 403`);
      }
      assert.equal((await getSettings(host.baseUrl, ownerToken)).json.version, 4, 'unauthorized attempts changed nothing');

      // Accountant UI: authenticated shell, no queue-warning tab and no screen.
      const accountantPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900 });
      panels.push(accountantPanel);
      await accountantPanel.page.goto(env.baseUrl + '/');
      await h.waitForLogin(accountantPanel.page);
      await h.login(accountantPanel.page, accountantToken);
      await accountantPanel.page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      assert.equal(await accountantPanel.page.locator('.rail-link').filter({ hasText: TITLE }).count(), 0, 'accountant has no queue-warning tab');
      assert.equal(await accountantPanel.page.getByRole('heading', { name: TITLE, level: 1, exact: true }).count(), 0);
      assert.equal(cleanPanel(accountantPanel), 0, 'accountant panel clean');

      // Support UI: intact access-denied card, no panel access.
      const supportPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900 });
      panels.push(supportPanel);
      await supportPanel.page.goto(env.baseUrl + '/');
      await h.waitForLogin(supportPanel.page);
      await h.login(supportPanel.page, supportToken);
      await supportPanel.page.getByText('نقش پشتیبان به صفحه‌های پنل دسترسی ندارد.', { exact: true }).waitFor();
      assert.equal(await supportPanel.page.locator('.rail-link').count(), 0);
      assert.equal(cleanPanel(supportPanel), 0, 'support panel clean');

      // Operator UI already proved no rail tab; assert it stays hidden after reload.
      await operatorPanel.page.reload();
      await h.waitForLogin(operatorPanel.page);
      await h.login(operatorPanel.page, operatorToken);
      await operatorPanel.page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      assert.equal(await operatorPanel.page.locator('.rail-link').filter({ hasText: TITLE }).count(), 0, 'operator has no queue-warning tab after reload');

      // Visual acceptance: 1440/1024/768/390 × light/dark on the owner screen; no overflow/console/page errors.
      const shots = [];
      for (const scheme of ['light', 'dark']) {
        for (const width of [1440, 1024, 768, 390]) {
          const panel = await h.openPanel(browser, env.baseUrl, { width, height: 900, colorScheme: scheme });
          panels.push(panel);
          await openOwnerAuthority(panel.page, env.baseUrl, ownerToken, width);
          const screen = panel.page.locator('.queue-warning-screen');
          await screen.getByText('نسخهٔ فعلی ' + faNumber.format(4), { exact: false }).first().waitFor();
          await screen.locator('section[aria-label="هشدارهای صف"] table.r-table tbody tr').first().waitFor();
          const wide = await overflow(panel.page);
          assert.equal(wide.overflow, false, `owner ${TITLE} ${scheme}@${width}: scrollWidth ${wide.sw} > ${wide.iw}`);
          assert.equal(await panel.page.locator('html').getAttribute('dir'), 'rtl');
          const unnamed = await panel.page.evaluate(() => {
            const root = document.querySelector('.queue-warning-screen');
            return [...root.querySelectorAll('button, input')].filter(el => {
              const style = getComputedStyle(el);
              if (style.display === 'none' || style.visibility === 'hidden') return false;
              const aria = el.getAttribute('aria-label');
              const labels = el.labels ? [...el.labels].map(label => label.textContent).join(' ').trim() : '';
              return !(aria || labels || el.textContent.trim());
            }).length;
          });
          assert.equal(unnamed, 0, `owner ${TITLE} ${scheme}@${width}: every control has an accessible name`);
          const shot = path.join(shotsDir, `owner-${scheme}-${width}.png`);
          await panel.page.screenshot({ path: shot, fullPage: true });
          shots.push(shot);
          assert.equal(cleanPanel(panel), 0, `owner visual ${scheme}@${width} clean`);
          await panel.context.close();
        }
      }
      for (const scheme of ['light', 'dark']) {
        for (const width of [1440, 390]) {
          const panel = await h.openPanel(browser, env.baseUrl, { width, height: 900, colorScheme: scheme });
          panels.push(panel);
          await panel.page.goto(env.baseUrl + '/');
          await h.waitForLogin(panel.page);
          await h.login(panel.page, managerToken);
          await panel.page.getByRole('heading', { name: TITLE, level: 1, exact: true }).waitFor();
          await panel.page.getByRole('heading', { name: SECTION, level: 2, exact: true }).waitFor();
          const screen = panel.page.locator('.queue-warning-screen');
          await screen.getByText('نسخهٔ فعلی ' + faNumber.format(4), { exact: false }).first().waitFor();
          await screen.locator('section[aria-label="هشدارهای صف"] table.r-table tbody tr').first().waitFor();
          const wide = await overflow(panel.page);
          assert.equal(wide.overflow, false, `manager ${TITLE} ${scheme}@${width}: scrollWidth ${wide.sw} > ${wide.iw}`);
          const shot = path.join(shotsDir, `manager-${scheme}-${width}.png`);
          await panel.page.screenshot({ path: shot, fullPage: true });
          shots.push(shot);
          assert.equal(cleanPanel(panel), 0, `manager visual ${scheme}@${width} clean`);
          await panel.context.close();
        }
      }
      record.visual = { shots: shots.length, shotsDir };
    });

    await step('e2e-d09u-4-restart-persistence-and-no-financial-side-effects', async () => {
      // Close flow panels, restart the real host, verify PostgreSQL persistence through the API.
      for (const panel of [managerPanel, ownerPanel, operatorPanel]) await panel.context.close().catch(() => {});
      await host.stop();
      host = await h.startPolicyHost(env);
      assert.equal(host.ready, true);
      const settings = await getSettings(host.baseUrl, ownerToken);
      assert.equal(settings.status, 200);
      assert.equal(settings.json.version, 4, 'settings version survives restart');
      assert.equal(settings.json.warningMinutes, 1, 'warning duration survives restart');
      assert.equal(settings.json.history.length, 4, 'settings history survives restart');
      assert.equal(settings.json.warnings.length, 1, 'warning audit survives restart');
      assert.equal(settings.json.warnings[0].owner, String(operatorId));
      assert.equal(settings.json.warnings[0].escalatedTo, String(ownerId));
      const item = await queueItem(host.baseUrl, ownerToken, 5);
      assert.equal(item.owner, String(operatorId), 'claim persists after restart (advisory warning only)');
      assert.equal(item.queueWarning.warned, true, 'queue warning state survives restart');
      const state = await h.apiRequest(host.baseUrl, '/api/state', { token: ownerToken });
      assert.equal(state.status, 200);
      assert.equal(state.json.state.orders.length, baseline.orders, 'no order created or removed');
      assert.equal(state.json.state.entries.length, baseline.entries, 'no financial entry created or removed');
      assert.equal(state.json.state.activity.filter(entry => entry.kind === 'queue_warning').length, 1, 'one queue_warning audit after restart');
      assert.equal(state.json.state.activity.filter(entry => entry.kind === 'queue_warning_settings').length, 4,
        'four queue_warning_settings audit rows after restart');
      const after = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900 });
      panels.push(after);
      await openOwnerAuthority(after.page, env.baseUrl, ownerToken, 1440);
      await after.page.locator('.queue-warning-screen').getByText('نسخهٔ فعلی ' + faNumber.format(4), { exact: false }).first().waitFor();
      await after.page.locator('.queue-warning-screen section[aria-label="هشدارهای صف"] table.r-table tbody tr').first().waitFor();
      assert.equal(cleanPanel(after), 0, 'post-restart owner panel clean');
      record.restart = {
        version: settings.json.version, warningMinutes: settings.json.warningMinutes,
        history: settings.json.history.length, warnings: settings.json.warnings.length,
        orderDelta: state.json.state.orders.length - baseline.orders,
        entryDelta: state.json.state.entries.length - baseline.entries
      };
    });

    await step('clean-browser-requests-and-interception', async () => {
      // Flow panels: exclude only verified real approval challenges (403), the stale-preview
      // conflict (409) and the operator claim approval prompt (403); nothing else may fail.
      const managerExcluded = cleanPanel(managerPanel);
      const ownerExcluded = cleanPanel(ownerPanel);
      const operatorExcluded = cleanPanel(operatorPanel);
      assert.ok(managerExcluded >= 1, 'manager panel had the verified confirm approval challenge(s)');
      assert.ok(ownerExcluded >= 3, 'owner panel had two confirm challenges and one stale-preview conflict');
      assert.ok(operatorExcluded >= 1, 'operator panel had the verified claim approval challenge');
      for (const panel of panels) {
        assert.equal(panel.interceptCalls.length, 0, 'zero page.route interception registered on every panel');
        assert.equal(panel.nonLoopback.length, 0, 'loopback-only requests on every panel');
        assert.ok(panel.api.length > 0, 'browser issued real API calls');
        assert.ok(panel.api.every(entry => entry.origin === env.baseUrl), 'all /api calls hit the loopback real host');
      }
      record.api = {
        excluded: { manager: managerExcluded, owner: ownerExcluded, operator: operatorExcluded },
        panels: panels.length
      };
    });

    for (const entry of results) record.steps.push(entry);
    const passed = results.filter(entry => entry.status === 'pass').length;
    record.passed = passed;
    record.total = results.length;
    const reportFile = h.writeReport(NAME, record);
    console.log(`${NAME}: ${passed}/${results.length} passed`);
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
    for (const panel of panels) await panel.context?.close().catch(() => {});
    if (browser) await browser.close().catch(() => {});
    if (host) await host.stop().catch(() => {});
    if (env) await env.cleanup();
  }
})();
