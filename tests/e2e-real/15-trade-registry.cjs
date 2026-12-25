'use strict';
// D01U — S-02 trade registry, approval, valuation, obligation and mock posting UI (L3-real).
// Real Chromium → real application host (loopback Kestrel relay in front of the real
// Program/API host) → disposable PostgreSQL. No /api/** interception.
//
// The approval-sensitive trade actions (approve, obligation, mock posting) are guarded by
// the real independent Telegram approval provider. As in 22/23, the test-only host bridge
// (tests/GoldSettle.Tests/RealE2EPolicyHost.cs) replaces ONLY the outbound Telegram
// transport with a synthetic in-process handler and records the mock-Kimia posting adapter
// calls; every browser /api/** request reaches the real API host and disposable PostgreSQL.
//
// E2E-D01U-1: register a draft with Persian digits → persisted via the real API/PG, zero
//             obligations; validation copy; identical Ganjineh ID idempotency note; changed
//             payload 409 conflict message.
// E2E-D01U-2: creator approve disabled + hint; server self-approval 403 even after a real
//             approval challenge; second staff approves via real independent approval; a
//             pending trade is rejected with a required reason.
// E2E-D01U-3: valuation UI shows the Q-21 Definition B preview (no Half-up text/values) and
//             the server-returned weight; API vectors assert Definition B only
//             (CompanySale ceiling / CompanyPurchase floor; exact 2dp unchanged).
// E2E-D01U-4: obligation confirm summary + created card show side/amount/server-returned due
//             «۱۴۰۴/۱۰/۲۵ · ۱۸:۰۰ تهران» (approval Tehran date, not creation/UTC date;
//             no due input/override/rollover; Q-23 helper); obligation creation + mock posting
//             opaque refs; one obligation; lookup-before-retry with a single submit.
// E2E-D01U-5: similar no-ID announcement → review list only, no trade/obligation.
// E2E-D01U-6: owner/operator/accountant nav visibility; accountant reads the permitted
//             /api/trades/customers (never /api/customers); manager read 200 / customers 403
//             and unchanged shell; dark/mobile/no overflow/no console errors + screenshots.
// E2E-D01U-7 (Q-05 mandatory): approved/posted trade shows the final/immutable notice and no
//             edit/amend/cancel/delete control; direct API edit/cancel attempts are rejected;
//             data/history unchanged after reload and real host restart; a draft can still be
//             edited and rejected with reason and a pending_approval trade approved from UI.
//
// Run:
//   GOLDSETTLE_TEST_PG=<disposable server> NODE_PATH=<playwright folder> \
//   CHROMIUM_PATH=<chrome/chromium> node tests/e2e-real/15-trade-registry.cjs
process.env.GOLDSETTLE_REAL_E2E_D01U = '1';
process.env.GOLDSETTLE_REAL_E2E_ACCOUNTANT = '1';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const h = require('./lib/harness.cjs');

const NAME = '15-trade-registry';
const DUE_DAY_DISPLAY = '۱۴۰۴/۱۰/۲۵ · ۱۸:۰۰ تهران'; // 2026-01-15 approval Tehran date (creation date is 2026-01-14)
const Q23_HELPER = 'سررسید اولیه همان روز تأیید معامله در ساعت ۱۸:۰۰ تهران است (Q-23 مصوب ۲۰۲۶-۱۲-۲۵)؛ مرز ۱۸:۰۰، روزهای تعطیل صریح و قواعد پس از مهلت طبق C-03 بدون تغییر است.';
const FINAL_NOTICE = 'این معامله تأیید شده و نهایی است؛ اصلاح یا لغو پس از تأیید مجاز نیست.';
const MOCK_NOTE = 'این نسخه فقط کیمیای ماک است؛ هیچ وجه واقعی جابه‌جا نمی‌شود';
const CREATOR_HINT = 'ثبت‌کننده نمی‌تواند معاملهٔ خود را تأیید کند؛ کارمند دیگری باید تأیید یا رد کند.';
const OP_KEY = /^trade:[0-9a-f]{32}:post:5$/i;
const OPAQUE_REF = /^KIMIA-FAKE-S13-\d{8}-[AB]$/;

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

const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
async function waitFor(predicate, label, timeout = 20000) {
  const deadline = Date.now() + timeout;
  while (Date.now() < deadline) {
    const value = await predicate();
    if (value) return value;
    await delay(100);
  }
  throw new Error(`timed out waiting for ${label}`);
}

function countApi(panel, method, apiPath, status) {
  return panel.api.filter(entry => entry.method === method && entry.path === apiPath &&
    (status === undefined || entry.status === status)).length;
}

function trackTradeResponses(page) {
  const responses = [];
  page.on('response', response => {
    const url = new URL(response.url());
    if (!url.pathname.startsWith('/api/trades')) return;
    const entry = { method: response.request().method(), path: url.pathname, status: response.status(), body: null };
    responses.push(entry);
    response.json().then(body => { entry.body = body; }).catch(() => { entry.body = null; });
  });
  return { responses };
}

async function approveControl(baseUrl, command, userId) {
  const control = await fetch(baseUrl + '/__test/telegram/approve', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ command, userId })
  });
  assert.equal(control.status, 204, `synthetic Telegram approval accepted for ${userId} (${control.status})`);
}

// Completes an in-panel approval dialog exactly like a staff member would: the command shown in
// the dialog is confirmed in synthetic private Telegram and the same request is retried.
async function completeApprovalDialog(page, baseUrl, userId, noticeText, expectedAction) {
  const dialog = page.getByRole('dialog', { name: 'تأیید مستقل عملیات', exact: true });
  await dialog.waitFor({ state: 'visible', timeout: 20000 });
  const notice = page.locator('.trades-screen > .note[role="status"]', { hasText: noticeText }).first();
  for (let attempt = 0; attempt < 5; attempt += 1) {
    if (attempt === 0) {
      const text = await dialog.innerText();
      if (expectedAction) assert.ok(text.includes(expectedAction), `approval dialog shows action «${expectedAction}»`);
      const command = (await dialog.locator('code').innerText()).trim();
      assert.match(command, /^\/approve [0-9a-f-]+$/i, 'approval command is shown in the dialog');
      await approveControl(baseUrl, command, userId);
    }
    await dialog.getByRole('button', { name: 'تأیید کردم؛ ادامه عملیات', exact: true }).click();
    for (let tick = 0; tick < 120; tick += 1) {
      await delay(150);
      const visible = await dialog.isVisible().catch(() => false);
      if (!visible && await notice.isVisible().catch(() => false)) return;
      if (visible) break; // re-prompt after approvalPending → click continue again
      const errorShown = await page.locator('.trades-screen > .error[role="alert"]').first().isVisible().catch(() => false);
      if (errorShown) {
        throw new Error('operation failed after approval: ' + (await page.locator('.trades-screen > .error[role="alert"]').first().innerText()));
      }
    }
  }
  throw new Error(`approval dialog did not complete for «${expectedAction}»`);
}

async function claimChallenge(panel, apiPath) {
  await waitFor(() => panel.track.responses
    .filter(entry => entry.status === 403 && entry.method === 'POST' && entry.path === apiPath)
    .every(entry => entry.body !== null), `challenge body for ${apiPath}`);
  const total = panel.track.responses.filter(entry => entry.status === 403 && entry.method === 'POST' && entry.path === apiPath).length;
  const verified = panel.track.responses.filter(entry => entry.status === 403 && entry.method === 'POST' && entry.path === apiPath &&
    entry.body && entry.body.approvalRequired === true).length;
  assert.equal(verified, total, `every 403 on ${apiPath} is a verified real approval challenge`);
  const claimedBefore = (panel.claimedCounts && panel.claimedCounts[apiPath]) || 0;
  const toRemove = total - claimedBefore;
  assert.ok(toRemove >= 1, `new approval challenge expected on ${apiPath}`);
  let removed = 0;
  panel.failedResponses = panel.failedResponses.filter(entry => {
    if (removed < toRemove && entry.method === 'POST' && entry.path === apiPath && entry.status === 403) { removed += 1; return false; }
    return true;
  });
  assert.equal(removed, toRemove, `removed ${toRemove} verified approval challenge 403(s) for ${apiPath}`);
  panel.claimedCounts = { ...(panel.claimedCounts || {}), [apiPath]: total };
}

function claimFailures(panel, predicate, expectedCount, label) {
  const matched = panel.failedResponses.filter(predicate);
  assert.equal(matched.length, expectedCount, `${label}: expected ${expectedCount} recorded failure(s), found ${matched.length}`);
  panel.failedResponses = panel.failedResponses.filter(entry => !predicate(entry));
  return matched;
}

async function openPanelAt(browser, baseUrl, options = {}) {
  const panel = await h.openPanel(browser, baseUrl, options);
  panel.track = trackTradeResponses(panel.page);
  panel.claimedCounts = {};
  await panel.page.goto(baseUrl + '/');
  await h.waitForLogin(panel.page);
  return panel;
}

async function loginStaff(panel, token) {
  const page = panel.page;
  await h.login(page, token);
  await page.getByRole('heading', { name: 'مرکز عملیات GoldSettle', exact: true }).waitFor();
  await waitFor(() => countApi(panel, 'GET', '/api/state', 200) > 0, 'real /api/state 200');
  return page;
}

async function refreshPanel(panel, token) {
  const page = panel.page;
  await page.reload();
  await h.waitForLogin(page);
  return loginStaff(panel, token);
}

async function goTrades(page) {
  const burger = page.locator('.nav-burger');
  if (await burger.isVisible().catch(() => false)) {
    if ((await burger.getAttribute('aria-expanded')) !== 'true') await burger.click();
    await page.locator('.rail').waitFor({ state: 'visible' });
  }
  await page.locator('.rail-nav .rail-link').filter({ hasText: 'معاملات و ارزش‌گذاری' }).click();
  await page.getByRole('heading', { name: 'معاملات و ارزش‌گذاری', exact: true }).waitFor();
  await page.locator('section[aria-label="دفتر معاملات"]').waitFor();
  await page.locator('.trades-screen .skeleton').waitFor({ state: 'detached' }).catch(() => {});
  await waitFor(async () => (await page.locator('section[aria-label="دفتر معاملات"]').innerText()).includes('دفتر معاملات') &&
    !(await page.locator('section[aria-label="دفتر معاملات"] .skeleton').count()), 'trades list loaded');
}

const detail = page => page.locator('section[aria-label="جزئیات معامله"]');
const noticeOf = (page, text) => page.locator('.trades-screen > .note[role="status"]', { hasText: text }).first();

async function selectTrade(page, id) {
  await page.getByRole('button', { name: 'مشاهدهٔ معاملهٔ ' + id, exact: true }).click();
  await detail(page).locator('h2', { hasText: id }).waitFor();
}

async function waitTag(page, label) {
  await waitFor(async () => ((await detail(page).locator('.panel-head .tag').first().innerText()).trim() === label), `detail tag «${label}»`);
}

async function openCreateForm(page) {
  await page.locator('.trades-screen .page-head').getByRole('button', { name: 'ثبت معاملهٔ جدید', exact: true }).click();
  const form = page.locator('form[aria-label="ثبت معاملهٔ جدید"]');
  await form.waitFor();
  return form;
}

async function fillTradeForm(form, values) {
  if (values.customer !== undefined) await form.locator('select[name="customer"]').selectOption(values.customer);
  if (values.direction !== undefined) await form.locator('select[name="direction"]').selectOption(values.direction);
  if (values.kind !== undefined) await form.locator('select[name="kind"]').selectOption(values.kind);
  if (values.amount !== undefined) await form.locator('input[name="amount"]').fill(values.amount);
  if (values.unit !== undefined) await form.locator('select[name="unit"]').selectOption(values.unit);
  if (values.moznea !== undefined) await form.locator('input[name="moznea"]').fill(values.moznea);
  if (values.ganjinehTradeId !== undefined) await form.locator('input[name="ganjinehTradeId"]').fill(values.ganjinehTradeId);
  if (values.source !== undefined) await form.locator('input[name="source"]').fill(values.source);
}

async function apiTradeList(baseUrl, token) {
  const response = await h.apiRequest(baseUrl, '/api/trades', { token });
  assert.equal(response.status, 200, `/api/trades 200 (${response.status})`);
  return response.json;
}

async function apiTrade(baseUrl, token, id) {
  const response = await h.apiRequest(baseUrl, `/api/trades/${id}`, { token });
  assert.equal(response.status, 200, `/api/trades/${id} 200 (${response.status})`);
  return response.json;
}

async function apiApprove(baseUrl, token, id, expectedVersion, actorId) {
  const body = { expectedVersion };
  const first = await h.apiRequest(baseUrl, `/api/trades/${id}/approve`, { token, body });
  assert.equal(first.status, 403, 'approval challenge required');
  assert.equal(first.json && first.json.approvalRequired, true, 'real approvalRequired challenge');
  await approveControl(baseUrl, first.json.approval.command, actorId);
  const retry = await h.apiRequest(baseUrl, `/api/trades/${id}/approve`, {
    token, body, headers: { 'X-GoldSettle-Approval': first.json.approval.id }
  });
  assert.equal(retry.status, 200, `approval retry 200 (${retry.status})`);
  return retry.json;
}

async function kimiaCalls(baseUrl) {
  const response = await fetch(baseUrl + '/__test/kimia/calls');
  assert.equal(response.status, 200);
  return (await response.json()).calls;
}

// Creates an approved trade through the real API + real approval and values it, returning the
// server-returned weight string (hundredths of a gram).
async function valuationVector(baseUrl, tokens, ids, { direction, amountIrr, mozneaIrr, ganjinehTradeId }) {
  const created = await h.apiRequest(baseUrl, '/api/trades', {
    token: tokens.operator,
    body: { customer: '21', direction, kind: 'InsideGanjineh', amount: String(amountIrr), unit: 'irr',
      moznea: String(mozneaIrr), ganjinehTradeId, source: 'بردار ارزش‌گذاری مصنوعی — آزمون D01U' }
  });
  assert.equal(created.status, 200, `vector ${ganjinehTradeId} create (${created.status})`);
  const submitted = await h.apiRequest(baseUrl, `/api/trades/${created.json.id}/submit`, {
    token: tokens.operator, body: { expectedVersion: created.json.version }
  });
  assert.equal(submitted.status, 200, `vector ${ganjinehTradeId} submit (${submitted.status})`);
  const approved = await apiApprove(baseUrl, tokens.owner, created.json.id, submitted.json.version, ids.owner);
  assert.equal(approved.status, 'approved');
  const valued = await h.apiRequest(baseUrl, `/api/trades/${created.json.id}/valuation`, {
    token: tokens.operator,
    body: { moznea: String(mozneaIrr), unit: 'irr', expectedVersion: approved.version }
  });
  assert.equal(valued.status, 200, `vector ${ganjinehTradeId} valuation (${valued.status})`);
  assert.equal(valued.json.status, 'valued');
  assert.equal(valued.json.weightState, 'محاسبه‌شده');
  assert.equal(valued.json.formulaVersion, 'moznea-v2');
  return { id: created.json.id, weight: valued.json.weightGramsX100, trade: valued.json };
}

(async () => {
  let env;
  let host;
  let browser;
  const panels = [];
  const record = { scenario: 'E2E-D01U-1..7', task: 'D01U', steps: [], screenshots: [], vectors: {}, scenarios: {} };
  const shotsDir = path.join(os.tmpdir(), 'gs-d01u-shots');
  fs.mkdirSync(shotsDir, { recursive: true });
  const state = {};

  try {
    env = await h.createEnvironment();
    browser = await h.launch();
    const manifest = env.manifest;
    assert.equal(manifest.d01u, true, 'D01U fixture seed enabled');
    assert.equal(manifest.d01uSeedTradeId, '20260115-0000-0000-0000-0000000000d1');
    const tokens = { owner: manifest.ownerToken, operator: manifest.operatorToken, manager: manifest.managerToken, accountant: manifest.accountantToken };
    const ids = { owner: manifest.ownerId, operator: manifest.operatorId, manager: manifest.managerId, accountant: manifest.accountantId };
    assert.ok(tokens.accountant && ids.accountant, 'accountant fixture account enabled');
    const baseUrl = env.baseUrl;
    record.fixture = {
      panelPort: manifest.panelPort,
      database: manifest.database,
      seedTradeId: manifest.d01uSeedTradeId,
      seedGanjinehId: manifest.d01uSeedGanjinehId,
      stageSourceSha256: manifest.stageSourceSha256
    };

    await step('static-zero-api-interception', async () => {
      const hits = h.scanForApiRouteInterception();
      assert.deepEqual(hits, [], `tests/e2e-real must not register page.route for /api/: ${hits.join('; ')}`);
      record.staticInterceptionHits = hits.length;
    });

    await step('start-real-host-against-disposable-postgresql', async () => {
      host = await h.startPolicyHost(env);
      assert.equal(host.ready, true);
      assert.equal(host.port, env.port, 'host relay listens on the fixture loopback port');
      assert.ok(fs.existsSync(path.join(manifest.dataPath, 'store.postgres')), 'PostgreSQL activation marker missing');
      assert.ok(fs.existsSync(path.join(manifest.dataPath, 'KIMIA-FAKE-S13', 'journal.json')), 'FakeKimia S13 journal exists');

      const seeded = await apiTrade(host.baseUrl, tokens.owner, manifest.d01uSeedTradeId);
      assert.equal(seeded.status, 'valued');
      assert.equal(seeded.direction, 'CompanySale');
      assert.equal(seeded.amountIrr, '20000000000');
      assert.equal(seeded.mozneaIrr, '100000000');
      assert.equal(seeded.weightGramsX100, '86637');
      assert.equal(seeded.approvedAt, '2026-01-15T00:15:00+03:30');
      assert.equal(seeded.approvedBy, String(ids.owner));
      assert.equal(seeded.createdBy, String(ids.operator));
      assert.equal(seeded.ganjinehTradeId, manifest.d01uSeedGanjinehId);
      assert.equal(seeded.obligation, null, 'no obligation is seeded');
      assert.equal(seeded.posting, null, 'no posting is seeded');
      assert.deepEqual(seeded.changes.map(change => change.action), ['create', 'submit', 'approve', 'valuation']);

      const list = await apiTradeList(host.baseUrl, tokens.operator);
      assert.equal(list.total, 1, 'only the seeded trade exists at start');
      const obligations = await h.apiRequest(host.baseUrl, '/api/obligations?customer=12', { token: tokens.owner });
      assert.equal(obligations.status, 200);
      assert.equal(obligations.json.total, 0, 'zero obligations before any real obligation creation');
      await fetch(host.baseUrl + '/__test/kimia/reset-calls', { method: 'POST' });
      const ownerState = await h.apiRequest(host.baseUrl, '/api/state', { token: tokens.owner });
      assert.equal(ownerState.status, 200);
      state.baseline = { orders: ownerState.json.state.orders.length, entries: ownerState.json.state.entries.length };
      assert.equal(state.baseline.orders, 1, 'one seeded legacy order');
    });

    // ---------------------------------------------------------------------------------------
    // E2E-D01U-1 — operator registers a draft with Persian digits; persisted; zero obligations
    // ---------------------------------------------------------------------------------------
    await step('e2e-d01u-1-register-draft-persian-digits', async () => {
      const panel = await openPanelAt(browser, baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(panel);
      state.operator = panel;
      const page = await loginStaff(panel, tokens.operator);
      await goTrades(page);
      // Seeded trade is listed and metrics count one ready-for-obligation trade.
      const metrics = await page.locator('.trades-screen .metrics article').allInnerTexts();
      assert.ok(metrics[2].includes('آمادهٔ ایجاد تعهد'), 'third metric is ready-for-obligation');
      await page.locator('.trades-screen .metrics article').nth(2).locator('strong').innerText().then(text => assert.equal(text.trim(), '۱'));

      const form = await openCreateForm(page);
      assert.equal(await form.locator('select[name="customer"] option').first().innerText(), 'انتخاب مشتری…');
      assert.ok((await form.locator('select[name="customer"] option').allInnerTexts()).some(text => text.includes('21 · بهرام نادری')));

      // Empty submit: exact validation copy and no API write.
      await form.getByRole('button', { name: 'ثبت پیش‌نویس', exact: true }).click();
      for (const message of [
        'مشتری موردنظر یافت نشد.', 'جهت معامله را انتخاب کنید.', 'نوع معامله را انتخاب کنید.',
        'مبلغ معامله باید مثبت باشد.', 'منشأ ثبت معامله لازم است.'
      ]) {
        await form.getByText(message, { exact: true }).waitFor();
      }
      assert.equal(countApi(panel, 'POST', '/api/trades'), 0, 'invalid form sends no request');
      const formPanelText = await page.locator('.trades-screen .trade-form').innerText();
      assert.ok(formPanelText.includes('همهٔ مبالغ به ریال ذخیره می‌شوند؛ واحد انتخابی فقط برای ورود و نمایش است.'));
      assert.ok(formPanelText.includes('این ثبت فقط «پیش‌نویس» می‌سازد'));

      // Negative amount and invalid Ganjineh ID messages.
      await fillTradeForm(form, {
        customer: '21', direction: 'CompanySale', kind: 'InsideGanjineh', amount: '۰', unit: 'irr',
        moznea: '-5', ganjinehTradeId: '000 123', source: ''
      });
      await form.getByRole('button', { name: 'ثبت پیش‌نویس', exact: true }).click();
      await form.getByText('مبلغ معامله باید مثبت باشد.', { exact: true }).waitFor();
      await form.getByText('مظنه باید مثبت باشد.', { exact: true }).waitFor();
      await form.getByText('شناسهٔ معاملهٔ گنجینه نامعتبر است.', { exact: true }).waitFor();
      await form.getByText('منشأ ثبت معامله لازم است.', { exact: true }).waitFor();
      assert.equal(countApi(panel, 'POST', '/api/trades'), 0, 'invalid form still sends no request');

      // Valid draft with Persian digits (20,000,000,000 IRR @ 100,000,000 IRR; Ganjineh 000123456789).
      await fillTradeForm(form, {
        customer: '21', direction: 'CompanySale', kind: 'InsideGanjineh', amount: '۲۰۰۰۰۰۰۰۰۰۰', unit: 'irr',
        moznea: '۱۰۰۰۰۰۰۰۰', ganjinehTradeId: '۰۰۰۱۲۳۴۵۶۷۸۹', source: 'اعلامیهٔ کتبی مصنوعی — ثبت آزمایشی D01U'
      });
      await form.getByRole('button', { name: 'ثبت پیش‌نویس', exact: true }).click();
      await noticeOf(page, 'معامله ثبت شد.').waitFor();
      assert.equal(await page.locator('form[aria-label="ثبت معاملهٔ جدید"]').count(), 0, 'form closes after success');

      const list = await apiTradeList(baseUrl, tokens.operator);
      assert.equal(list.total, 2);
      const created = list.items.find(item => item.ganjinehTradeId === '000123456789');
      assert.ok(created, 'draft persisted in PostgreSQL with normalized Ganjineh ID (leading zeros preserved)');
      assert.equal(created.status, 'draft');
      assert.equal(created.customer, '21');
      assert.equal(created.direction, 'CompanySale');
      assert.equal(created.kind, 'InsideGanjineh');
      assert.equal(created.amountIrr, '20000000000');
      assert.equal(created.unit, 'irr');
      assert.equal(created.mozneaIrr, '100000000');
      assert.equal(created.createdBy, String(ids.operator));
      assert.equal(created.createdByMe, true);
      assert.equal(created.version, 1);
      assert.equal(created.obligation, null);
      assert.equal(created.posting, null);
      assert.deepEqual(created.changes.map(change => change.action), ['create']);
      state.trade1 = created;
      await detail(page).locator('h2', { hasText: created.id }).waitFor();
      await waitTag(page, 'پیش‌نویس');
      const detailText = await detail(page).innerText();
      assert.ok(detailText.includes('۰۰۰۱۲۳۴۵۶۷۸۹') || detailText.includes('000123456789'), 'Ganjineh ID is shown in detail');
      assert.ok(detailText.includes('بهرام نادری'), 'customer name is shown in detail');
      assert.ok(detailText.includes('۲۰٬۰۰۰٬۰۰۰٬۰۰۰ ریال'), 'IRR amount shown');
      const obligations = await h.apiRequest(baseUrl, '/api/obligations?customer=21', { token: tokens.owner });
      assert.equal(obligations.json.total, 0, 'no obligation is created by registering a draft');
      state.seeded = await apiTrade(baseUrl, tokens.owner, manifest.d01uSeedTradeId);

      // Identical Ganjineh ID + identical payload → idempotent note and select existing trade.
      const form2 = await openCreateForm(page);
      await fillTradeForm(form2, {
        customer: '21', direction: 'CompanySale', kind: 'InsideGanjineh', amount: '۲۰۰۰۰۰۰۰۰۰۰', unit: 'irr',
        moznea: '۱۰۰۰۰۰۰۰۰', ganjinehTradeId: '۰۰۰۱۲۳۴۵۶۷۸۹', source: 'اعلامیهٔ کتبی مصنوعی — ثبت آزمایشی D01U'
      });
      await form2.getByRole('button', { name: 'ثبت پیش‌نویس', exact: true }).click();
      await noticeOf(page, 'این معامله قبلاً با همین شناسه ثبت شده است.').waitFor();
      await detail(page).locator('h2', { hasText: created.id }).waitFor();
      assert.equal((await apiTradeList(baseUrl, tokens.operator)).total, 2, 'idempotent duplicate creates no second trade');
      assert.equal((await apiTrade(baseUrl, tokens.operator, created.id)).changes.length, 1, 'idempotent duplicate adds no history row');

      // Same Ganjineh ID with a changed payload → 409 and the exact conflict message.
      const form3 = await openCreateForm(page);
      await fillTradeForm(form3, {
        customer: '21', direction: 'CompanySale', kind: 'InsideGanjineh', amount: '۱۹۰۰۰۰۰۰۰۰۰', unit: 'irr',
        moznea: '۱۰۰۰۰۰۰۰۰', ganjinehTradeId: '۰۰۰۱۲۳۴۵۶۷۸۹', source: 'اعلامیهٔ کتبی مصنوعی — ثبت آزمایشی D01U'
      });
      await form3.getByRole('button', { name: 'ثبت پیش‌نویس', exact: true }).click();
      await page.locator('.trades-screen > .error[role="alert"]', { hasText: 'معاملهٔ دیگری با این شناسهٔ گنجینه ثبت شده است.' }).waitFor();
      claimFailures(panel, entry => entry.method === 'POST' && entry.path === '/api/trades' && entry.status === 409, 1, 'Ganjineh conflict 409');
      await form3.getByRole('button', { name: 'انصراف', exact: true }).click();
      assert.equal((await apiTradeList(baseUrl, tokens.operator)).total, 2, 'conflict creates no trade');
      record.scenarios['E2E-D01U-1'] = { tradeId: created.id, ganjinehTradeId: created.ganjinehTradeId, version: created.version, changes: created.changes.length };
    });

    // ---------------------------------------------------------------------------------------
    // E2E-D01U-2 — self-approval blocked; second staff approval; reject with reason
    // ---------------------------------------------------------------------------------------
    await step('e2e-d01u-2-creator-blocked-second-staff-approval-and-reject', async () => {
      const page = state.operator.page;
      const trade1 = state.trade1;
      await selectTrade(page, trade1.id);
      await detail(page).getByRole('button', { name: 'ارسال برای تأیید', exact: true }).click();
      await noticeOf(page, 'معامله برای تأیید ارسال شد.').waitFor();
      await waitTag(page, 'در انتظار تأیید');
      assert.equal((await apiTrade(baseUrl, tokens.operator, trade1.id)).status, 'pending_approval');

      // Creator sees the approve button disabled with the exact hint.
      const approveButton = detail(page).getByRole('button', { name: 'تأیید معامله', exact: true });
      assert.equal(await approveButton.isDisabled(), true, 'creator approve button is disabled');
      assert.ok((await detail(page).innerText()).includes(CREATOR_HINT), 'creator hint is shown');

      // Direct API self-approval is rejected 403 even after a real independent approval challenge.
      const selfFirst = await h.apiRequest(baseUrl, `/api/trades/${trade1.id}/approve`, {
        token: tokens.operator, body: { expectedVersion: 2 }
      });
      assert.equal(selfFirst.status, 403);
      assert.equal(selfFirst.json.approvalRequired, true, 'self-approval reaches the real approval challenge');
      await approveControl(baseUrl, selfFirst.json.approval.command, ids.operator);
      const selfRetry = await h.apiRequest(baseUrl, `/api/trades/${trade1.id}/approve`, {
        token: tokens.operator, body: { expectedVersion: 2 }, headers: { 'X-GoldSettle-Approval': selfFirst.json.approval.id }
      });
      assert.equal(selfRetry.status, 403, 'server rejects creator self-approval');
      assert.equal(selfRetry.json.approvalRequired, undefined, 'scope rejection is not an approval prompt');
      const stillPending = await apiTrade(baseUrl, tokens.operator, trade1.id);
      assert.equal(stillPending.status, 'pending_approval');
      assert.equal(stillPending.version, 2, 'rejected self-approval leaves the trade unchanged');

      // Owner approves the same trade through the real UI approval dialog.
      const owner = await openPanelAt(browser, baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(owner);
      state.owner = owner;
      const ownerPage = await loginStaff(owner, tokens.owner);
      await goTrades(ownerPage);
      await selectTrade(ownerPage, trade1.id);
      assert.equal(await detail(ownerPage).getByRole('button', { name: 'تأیید معامله', exact: true }).isDisabled(), false, 'second staff can approve');
      await detail(ownerPage).getByRole('button', { name: 'تأیید معامله', exact: true }).click();
      await completeApprovalDialog(ownerPage, baseUrl, ids.owner, 'معامله تأیید شد.', 'تأیید معامله');
      await claimChallenge(owner, `/api/trades/${trade1.id}/approve`);
      await waitTag(ownerPage, 'تأییدشده');
      const approved = await apiTrade(baseUrl, tokens.owner, trade1.id);
      assert.equal(approved.status, 'approved');
      assert.equal(approved.version, 3);
      assert.equal(approved.approvedBy, String(ids.owner));
      assert.ok(approved.approvedAt, 'approval time stored');
      assert.deepEqual(approved.changes.map(change => change.action), ['create', 'submit', 'approve']);
      // Approved trade is final: final notice shown and no pre-approval controls remain.
      assert.ok((await detail(ownerPage).innerText()).includes(FINAL_NOTICE), 'Q-05 final notice shown after approval');
      for (const gone of ['ویرایش پیش‌نویس', 'ارسال برای تأیید', 'رد معامله', 'رد پیش‌نویس', 'تأیید معامله']) {
        assert.equal(await detail(ownerPage).getByRole('button', { name: gone, exact: true }).count(), 0, `no «${gone}» control after approval`);
      }

      // Operator registers a second trade (customer 12, CompanyPurchase) and submits it.
      const form = await openCreateForm(page);
      await fillTradeForm(form, {
        customer: '12', direction: 'CompanyPurchase', kind: 'OutsideGanjineh', amount: '۱۲۰۰۰۰۰۰۰۰۰', unit: 'irr',
        ganjinehTradeId: 'D01U-REJECT-0002', source: 'اعلامیهٔ مصنوعی برای مسیر رد — D01U'
      });
      await form.getByRole('button', { name: 'ثبت پیش‌نویس', exact: true }).click();
      await noticeOf(page, 'معامله ثبت شد.').waitFor();
      const trade2 = (await apiTradeList(baseUrl, tokens.operator)).items.find(item => item.ganjinehTradeId === 'D01U-REJECT-0002');
      assert.ok(trade2, 'second trade persisted');
      assert.equal(trade2.mozneaIrr, null, 'second trade has no moznea');
      assert.equal(trade2.createdByMe, true);
      await selectTrade(page, trade2.id);
      await detail(page).getByRole('button', { name: 'ارسال برای تأیید', exact: true }).click();
      await noticeOf(page, 'معامله برای تأیید ارسال شد.').waitFor();
      await waitTag(page, 'در انتظار تأیید');

      // Owner rejects it from the UI: reason is required first, then the real reject succeeds.
      // The owner page loaded its list before the operator created trade 2, so reload the panel.
      await refreshPanel(owner, tokens.owner);
      await goTrades(ownerPage);
      await selectTrade(ownerPage, trade2.id);
      await detail(ownerPage).getByRole('button', { name: 'رد معامله', exact: true }).click();
      const rejectDialog = ownerPage.getByRole('dialog', { name: 'رد معامله', exact: true });
      await rejectDialog.waitFor();
      await rejectDialog.getByRole('button', { name: 'ثبت رد', exact: true }).click();
      await rejectDialog.getByText('دلیل رد معامله لازم است.', { exact: true }).waitFor();
      const pendingBefore = await apiTrade(baseUrl, tokens.owner, trade2.id);
      assert.equal(pendingBefore.status, 'pending_approval', 'empty reject reason sends no request');
      await rejectDialog.locator('textarea[name="rejectReason"]').fill('مشخصات اعلامیه با اظهارنامه مطابقت ندارد (آزمون مصنوعی)');
      await rejectDialog.getByRole('button', { name: 'ثبت رد', exact: true }).click();
      await noticeOf(ownerPage, 'معامله رد شد.').waitFor();
      await waitTag(ownerPage, 'ردشده');
      const rejected = await apiTrade(baseUrl, tokens.owner, trade2.id);
      assert.equal(rejected.status, 'rejected');
      assert.equal(rejected.rejectReason, 'مشخصات اعلامیه با اظهارنامه مطابقت ندارد (آزمون مصنوعی)');
      assert.equal(rejected.changes.at(-1).action, 'reject');
      assert.equal(rejected.changes.at(-1).reason, rejected.rejectReason);
      await detail(ownerPage).getByText('دلیل رد: مشخصات اعلامیه با اظهارنامه مطابقت ندارد (آزمون مصنوعی)', { exact: true }).waitFor();
      assert.equal(await detail(ownerPage).locator('ol.stepper').count(), 0, 'rejected detail replaces stepper with reason box');
      state.trade2 = rejected;
      record.scenarios['E2E-D01U-2'] = {
        approvedTrade: approved.id, approvedVersion: approved.version, approvedBy: approved.approvedBy,
        selfApprovalStatus: selfRetry.status, rejectedTrade: rejected.id, rejectReason: rejected.rejectReason
      };
    });

    // ---------------------------------------------------------------------------------------
    // E2E-D01U-3 — valuation UI + Q-21 Definition B vectors (Half-up forbidden)
    // ---------------------------------------------------------------------------------------
    await step('e2e-d01u-3-valuation-and-definition-b-vectors', async () => {
      const page = state.owner.page;
      const trade1 = state.trade1;
      await selectTrade(page, trade1.id);
      await detail(page).getByRole('button', { name: 'محاسبه و ثبت ارزش‌گذاری', exact: true }).click();
      const valuationPanel = page.locator('.trades-screen .subpanel[aria-label="ارزش‌گذاری مظنه‌ای"]');
      await valuationPanel.waitFor();
      const preview = await valuationPanel.innerText();
      assert.ok(preview.includes('۴٫۳۳۱۸۰۲'), 'preview shows coefficient 4.331802');
      assert.ok(preview.includes('۸۶۶٫۳۷'), 'preview shows customer-buys rounding (866.37)');
      assert.ok(preview.includes('۸۶۶٫۳۶'), 'preview shows customer-sells rounding (866.36)');
      assert.ok(preview.includes('moznea-v2'), 'edge note names formula version moznea-v2');
      assert.ok(preview.includes('خرید مشتری به بالا، فروش مشتری به پایین'), 'preview states Q-21 customer-favorable rounding');
      assert.ok(preview.includes('گرد کردن به نفع مشتری برای هر معامله'), 'edge note explains Definition B');
      assert.ok(!preview.includes('Half-up') && !preview.includes('Half-Up') && !preview.includes('half-up'), 'no Half-up text in valuation preview');
      assert.ok(!(await page.locator('body').innerText()).includes('Half-up'), 'no Half-up text anywhere on the screen');
      const recordedMoznea = await valuationPanel.locator('input[name="valuationMoznea"]').inputValue();
      assert.equal(recordedMoznea, '100000000', 'recorded moznea is prefilled in IRR');
      assert.equal(await valuationPanel.locator('select[name="valuationUnit"]').inputValue(), 'irr');

      await valuationPanel.getByRole('button', { name: 'ثبت ارزش‌گذاری', exact: true }).click();
      await noticeOf(page, 'ارزش‌گذاری ثبت شد: وزن ۸۶۶٫۳۷ گرم').waitFor();
      await waitTag(page, 'ارزش‌گذاری‌شده');
      assert.equal(await page.locator('.trades-screen .subpanel[aria-label="ارزش‌گذاری مظنه‌ای"]').count(), 0, 'valuation panel closes after success');
      const valued = await apiTrade(baseUrl, tokens.owner, trade1.id);
      assert.equal(valued.status, 'valued');
      assert.equal(valued.weightGramsX100, '86637');
      assert.equal(valued.weightState, 'محاسبه‌شده');
      assert.equal(valued.formulaVersion, 'moznea-v2');
      assert.equal(valued.amountIrr, '20000000000', 'agreed monetary amount is unchanged by valuation');
      const kvText = await detail(page).locator('.kv').innerText();
      assert.ok(kvText.includes('۸۶۶٫۳۷ گرم'), 'server-returned weight is rendered in the detail KV');
      assert.ok(kvText.includes('محاسبه‌شده'), 'weight state is rendered');
      state.trade1Valued = valued;

      // Q-21 Definition B vector matrix via the real API (CompanySale ceiling / CompanyPurchase floor).
      // moznea = 4,331,802 IRR → weight(g) = amount / 1,000,000 exactly.
      const vectors = [
        { label: '10.1210', amountIrr: 10_121_000, mozneaIrr: 4_331_802, sale: '1013', purchase: '1012' },
        { label: '10.1240', amountIrr: 10_124_000, mozneaIrr: 4_331_802, sale: '1013', purchase: '1012' },
        { label: '10.1249', amountIrr: 10_124_900, mozneaIrr: 4_331_802, sale: '1013', purchase: '1012' },
        { label: '10.1250', amountIrr: 10_125_000, mozneaIrr: 4_331_802, sale: '1013', purchase: '1012' },
        { label: '10.1251', amountIrr: 10_125_100, mozneaIrr: 4_331_802, sale: '1013', purchase: '1012' },
        { label: '10.1260', amountIrr: 10_126_000, mozneaIrr: 4_331_802, sale: '1013', purchase: '1012' },
        { label: '10.1290', amountIrr: 10_129_000, mozneaIrr: 4_331_802, sale: '1013', purchase: '1012' },
        { label: '10.1200-exact', amountIrr: 10_120_000, mozneaIrr: 4_331_802, sale: '1012', purchase: '1012' },
        { label: '10.1300-exact', amountIrr: 10_130_000, mozneaIrr: 4_331_802, sale: '1013', purchase: '1013' },
        { label: '20e9-at-100e6', amountIrr: 20_000_000_000, mozneaIrr: 100_000_000, sale: '86637', purchase: '86636' }
      ];
      const observed = [];
      let index = 0;
      for (const vector of vectors) {
        index += 1;
        const sale = await valuationVector(baseUrl, tokens, ids, {
          direction: 'CompanySale', amountIrr: vector.amountIrr, mozneaIrr: vector.mozneaIrr,
          ganjinehTradeId: `D01U-VEC-${String(index).padStart(2, '0')}-S`
        });
        assert.equal(sale.weight, vector.sale, `CompanySale ${vector.label} → ${vector.sale} (got ${sale.weight})`);
        const purchase = await valuationVector(baseUrl, tokens, ids, {
          direction: 'CompanyPurchase', amountIrr: vector.amountIrr, mozneaIrr: vector.mozneaIrr,
          ganjinehTradeId: `D01U-VEC-${String(index).padStart(2, '0')}-P`
        });
        assert.equal(purchase.weight, vector.purchase, `CompanyPurchase ${vector.label} → ${vector.purchase} (got ${purchase.weight})`);
        observed.push({ label: vector.label, sale: sale.weight, purchase: purchase.weight });
      }
      // Half-up-only results must never appear: e.g. 10.1250 purchase must be 10.12 (not 10.13)
      // and 10.1249 sale must be 10.13 (not 10.12); exact two-decimal values are unchanged.
      const byLabel = Object.fromEntries(observed.map(item => [item.label, item]));
      assert.equal(byLabel['10.1250'].purchase, '1012', 'Half-up 10.13 must never appear for CompanyPurchase 10.1250');
      assert.equal(byLabel['10.1249'].sale, '1013', 'Half-up 10.12 must never appear for CompanySale 10.1249');
      assert.equal(byLabel['10.1200-exact'].sale, '1012');
      assert.equal(byLabel['10.1200-exact'].purchase, '1012');
      assert.equal(byLabel['10.1300-exact'].sale, '1013');
      assert.equal(byLabel['10.1300-exact'].purchase, '1013');
      // No vector valued trade carries a Half-up weight: a Half-up implementation would produce
      // 1013 for CompanyPurchase 10.1249/10.1250/10.1251-10.1260 and 1012 for CompanySale 10.1210/10.1240.
      const halfUpOnly = observed.filter(item => ['10.1210', '10.1240', '10.1249', '10.1250', '10.1251', '10.1260'].includes(item.label) &&
        (item.sale !== '1013' || item.purchase !== '1012'));
      assert.deepEqual(halfUpOnly, [], 'no Half-up-only weight was produced');
      record.vectors = { coefficient: '4.331802', formulaVersion: 'moznea-v2', observed };
      record.scenarios['E2E-D01U-3'] = { uiNotice: 'ارزش‌گذاری ثبت شد: وزن ۸۶۶٫۳۷ گرم', uiWeight: valued.weightGramsX100, vectors: observed.length };
    });

    // ---------------------------------------------------------------------------------------
    // E2E-D01U-4 — obligation due (Q-23) + create + mock posting opaque refs + lookup-before-retry
    // ---------------------------------------------------------------------------------------
    await step('e2e-d01u-4-obligation-due-and-mock-posting', async () => {
      const page = state.owner.page;
      const seedId = manifest.d01uSeedTradeId;
      await selectTrade(page, seedId);
      await waitTag(page, 'ارزش‌گذاری‌شده');
      const detailText = await detail(page).innerText();
      assert.ok(detailText.includes(FINAL_NOTICE), 'final/immutable notice is shown for an approved trade');
      assert.ok(detailText.includes('۸۶۶٫۳۷ گرم'), 'seeded valued trade weight rendered');
      // No due-date input anywhere in the trade UI (no registration/edit/obligation due field).
      assert.equal(await page.locator('.trades-screen input[type="date"]').count(), 0, 'no date input in trades UI');
      assert.equal(await page.locator('.trades-screen label:has-text("سررسید") input, .trades-screen label:has-text("سررسید") select, .trades-screen label:has-text("سررسید") textarea').count(), 0, 'no due input/select');
      assert.equal(await page.locator('.trades-screen input[name*="due" i], .trades-screen select[name*="due" i]').count(), 0, 'no due-named control');

      await detail(page).getByRole('button', { name: 'ایجاد تعهد', exact: true }).click();
      const confirmPanel = page.locator('.trades-screen .subpanel[aria-label="تأیید ایجاد تعهد"]');
      await confirmPanel.waitFor();
      const confirmText = await confirmPanel.innerText();
      assert.ok(confirmText.includes('دریافتنی (شرکت)'), 'CompanySale obligation side is receivable (دریافتنی (شرکت))');
      assert.ok(confirmText.includes('۲۰٬۰۰۰٬۰۰۰٬۰۰۰ ریال'), 'confirm summary shows the trade amount');
      assert.ok(confirmText.includes(DUE_DAY_DISPLAY), `confirm summary shows approval Tehran date + 18:00 Tehran (${DUE_DAY_DISPLAY})`);
      assert.ok(!confirmText.includes('۱۴۰۴/۱۰/۲۴'), 'confirm due never uses the creation Tehran date');
      assert.ok(confirmText.includes(Q23_HELPER), 'Q-23 helper text is exact');
      assert.equal(await confirmPanel.locator('input, select, textarea').count(), 0, 'obligation confirm has no editable input (no due override)');

      await confirmPanel.getByRole('button', { name: 'تأیید ایجاد تعهد', exact: true }).click();
      await completeApprovalDialog(page, baseUrl, ids.owner, 'تعهد ایجاد شد.', 'ایجاد تعهد');
      await claimChallenge(state.owner, `/api/trades/${seedId}/obligation`);
      await waitTag(page, 'تعهد ایجادشده');

      const withObligation = await apiTrade(baseUrl, tokens.owner, seedId);
      assert.equal(withObligation.status, 'obligation_created');
      assert.equal(withObligation.version, 5, 'seeded version 4 → obligation_created 5');
      assert.ok(withObligation.obligation, 'obligation returned by GET /api/trades/{id}');
      assert.equal(withObligation.obligation.side, 'receivable');
      assert.equal(withObligation.obligation.originalIrr, '20000000000');
      assert.equal(withObligation.obligation.openIrr, '20000000000');
      assert.equal(withObligation.obligation.due, '2026-01-15', 'Q-23 due = approval Tehran date (not creation 2026-01-14, not UTC 2026-01-14)');
      assert.equal(withObligation.obligation.status, 'open');
      assert.equal(withObligation.obligation.customer, '12');
      assert.equal(withObligation.changes.at(-1).action, 'obligation');
      const obligations = await h.apiRequest(baseUrl, '/api/obligations?customer=12', { token: tokens.owner });
      assert.equal(obligations.json.total, 1, 'exactly one obligation for the trade/customer');
      assert.equal(obligations.json.items[0].due, '2026-01-15');

      const obligationCard = page.locator('.trades-screen .subpanel[aria-label="تعهد ایجادشده"]');
      await obligationCard.waitFor();
      const cardText = await obligationCard.innerText();
      assert.ok(cardText.includes(withObligation.obligation.id), 'obligation card shows the server-returned id');
      assert.ok(cardText.includes('دریافتنی (شرکت)'), 'obligation card shows readable side');
      assert.ok(cardText.includes(DUE_DAY_DISPLAY), 'obligation card shows server-returned due + 18:00 Tehran');
      assert.ok(cardText.includes(Q23_HELPER), 'obligation card keeps the Q-23 helper');
      assert.ok(cardText.includes('باز'), 'obligation card shows open status');

      // Mock posting — first attempt: commit-then-timeout yields unknown with no exposure of refs.
      await fetch(baseUrl + '/__test/kimia/reset-calls', { method: 'POST' });
      const arm = await fetch(baseUrl + '/__test/kimia/timeout-next-submit', { method: 'POST' });
      assert.equal(arm.status, 204);
      await detail(page).getByRole('button', { name: 'ثبت در کیمیا (ماک)', exact: true }).click();
      const postConfirm = page.locator('.trades-screen .subpanel[aria-label="تأیید ثبت در کیمیا (ماک)"]');
      await postConfirm.waitFor();
      const postConfirmText = await postConfirm.innerText();
      assert.ok(postConfirmText.includes(withObligation.obligation.id), 'posting confirm shows the obligation');
      assert.ok(postConfirmText.includes(DUE_DAY_DISPLAY), 'posting confirm shows the due');
      assert.ok(postConfirmText.includes(MOCK_NOTE), 'posting confirm states mock-only Kimia');
      await postConfirm.getByRole('button', { name: 'تأیید و ثبت در کیمیا (ماک)', exact: true }).click();
      await completeApprovalDialog(page, baseUrl, ids.owner, 'نتیجهٔ ثبت نامعلوم است', 'ثبت در کیمیا (ماک)');
      await claimChallenge(state.owner, `/api/trades/${seedId}/post`);
      await waitTag(page, 'نتیجهٔ ثبت نامعلوم');
      const unknown = await apiTrade(baseUrl, tokens.owner, seedId);
      assert.equal(unknown.status, 'unknown');
      assert.equal(unknown.posting.status, 'unknown');
      assert.equal(unknown.posting.refA, null, 'no reference exposed while outcome is unknown');
      assert.equal(unknown.posting.refB, null, 'no reference exposed while outcome is unknown');
      assert.match(unknown.posting.operationKey, OP_KEY, 'stable posting key captured at first post from obligation_created version 5');
      const firstCalls = await kimiaCalls(baseUrl);
      assert.equal(firstCalls.length, 3, `first post attempt performs lookup → submit → lookup (${firstCalls.join(', ')})`);
      assert.equal(firstCalls[0], 'lookup:' + unknown.posting.operationKey, 'lookup happens before any submit');
      assert.equal(firstCalls[1], 'submit:' + unknown.posting.operationKey, 'single submit for the stable key');
      assert.equal(firstCalls[2], 'lookup:' + unknown.posting.operationKey, 'readback after submit');
      const postingCardUnknown = page.locator('.trades-screen .subpanel[aria-label="ثبت ماک کیمیا"]');
      await postingCardUnknown.waitFor();
      const unknownCardText = await postingCardUnknown.innerText();
      assert.ok(unknownCardText.includes('نتیجهٔ ثبت نامعلوم'), 'posting card shows unknown status');
      assert.ok(unknownCardText.includes(MOCK_NOTE), 'posting card keeps the mock-only note');
      assert.ok(unknownCardText.includes(unknown.posting.operationKey), 'posting card shows the stable operation key');
      assert.ok(!OPAQUE_REF.test(unknownCardText), 'no opaque reference is shown for an unknown outcome');

      // Retry: lookup-before-retry resolves the committed pair without a second submit.
      await detail(page).getByRole('button', { name: 'بررسی دوبارهٔ نتیجه', exact: true }).click();
      await completeApprovalDialog(page, baseUrl, ids.owner, 'ثبت در کیمیا (ماک) انجام شد.', 'ثبت در کیمیا (ماک)');
      await claimChallenge(state.owner, `/api/trades/${seedId}/post`);
      await waitTag(page, 'ثبت‌شده در کیمیا (ماک)');
      const posted = await apiTrade(baseUrl, tokens.owner, seedId);
      assert.equal(posted.status, 'posted');
      assert.equal(posted.posting.status, 'posted');
      assert.match(posted.posting.refA, OPAQUE_REF, 'opaque refA returned');
      assert.match(posted.posting.refB, OPAQUE_REF, 'opaque refB returned');
      assert.notEqual(posted.posting.refA, posted.posting.refB, 'two distinct opaque references');
      assert.equal(posted.posting.operationKey, unknown.posting.operationKey, 'same stable key reused on retry');
      assert.equal(posted.obligation.id, withObligation.obligation.id, 'the same single obligation is kept');
      assert.equal(posted.obligation.due, '2026-01-15', 'due preserved after posting');
      // Three posting transitions: obligation_created → posting_pending (intent), posting_pending → unknown, unknown → posted.
      assert.deepEqual(posted.changes.map(change => change.action), ['create', 'submit', 'approve', 'valuation', 'obligation', 'posting', 'posting', 'posting']);
      assert.deepEqual(posted.changes.slice(5).map(change => change.after.status), ['posting_pending', 'unknown', 'posted']);
      const allCalls = await kimiaCalls(baseUrl);
      assert.deepEqual(allCalls, [
        'lookup:' + posted.posting.operationKey,
        'submit:' + posted.posting.operationKey,
        'lookup:' + posted.posting.operationKey,
        'lookup:' + posted.posting.operationKey,
        'reference:' + posted.posting.refA,
        'reference:' + posted.posting.refB
      ], 'retry looks up by key and both references with exactly one submit overall');
      assert.equal(allCalls.filter(call => call.startsWith('submit:')).length, 1, 'never a second submit for the same posting');
      const retryCalls = allCalls.slice(3);
      assert.equal(retryCalls[0], 'lookup:' + posted.posting.operationKey, 'lookup-before-retry precedes reference lookups');
      const postingCard = page.locator('.trades-screen .subpanel[aria-label="ثبت ماک کیمیا"]');
      const postedCardText = await postingCard.innerText();
      assert.ok(postedCardText.includes('ثبت‌شده در کیمیا (ماک)'), 'posting card shows posted status');
      assert.ok(postedCardText.includes(posted.posting.refA) && postedCardText.includes(posted.posting.refB), 'opaque refA/refB rendered');
      assert.ok(postedCardText.includes(MOCK_NOTE), 'mock-only note remains for posted');
      assert.ok(!postedCardText.includes('KIMIA-FAKE-S13-00000001'), 'baseline snapshot reference is never used as a posting ref');

      // History timeline shows every append-only action with the reject reason where present.
      const history = detail(page).locator('details.subpanel', { hasText: 'سابقهٔ تغییرات (append-only)' });
      await history.locator('summary').click();
      const timeline = await history.locator('.timeline li').allInnerTexts();
      assert.equal(timeline.length, 8, 'eight append-only history rows for the seeded trade');
      for (const label of ['ثبت پیش‌نویس', 'ارسال برای تأیید', 'تأیید کارمند دیگر', 'ارزش‌گذاری', 'ایجاد تعهد', 'ثبت در کیمیا (ماک)']) {
        assert.ok(timeline.some(item => item.includes(label)), `history includes «${label}»`);
      }
      assert.ok(timeline.some(item => item.includes('ایجاد تعهد') && item.includes('تعهد ایجادشده')), 'history shows the obligation transition');
      assert.ok(timeline.some(item => item.includes('ثبت در کیمیا (ماک)') && item.includes('نتیجهٔ ثبت نامعلوم')), 'history preserves the unknown posting transition');
      assert.ok(timeline.some(item => item.includes('ثبت در کیمیا (ماک)') && item.includes('ثبت‌شده در کیمیا (ماک)')), 'history shows the posted transition');
      state.seedPosted = posted;
      record.scenarios['E2E-D01U-4'] = {
        obligationId: withObligation.obligation.id,
        due: withObligation.obligation.due,
        dueDisplay: DUE_DAY_DISPLAY,
        operationKey: posted.posting.operationKey,
        refA: posted.posting.refA, refB: posted.posting.refB,
        calls: allCalls, submitCount: allCalls.filter(call => call.startsWith('submit:')).length,
        historyActions: posted.changes.map(change => change.action)
      };
    });

    // ---------------------------------------------------------------------------------------
    // E2E-D01U-5 — similar no-ID announcement → human review list only
    // ---------------------------------------------------------------------------------------
    await step('e2e-d01u-5-similar-no-identifier-review-only', async () => {
      const page = state.operator.page;
      await goTrades(page);
      const before = await apiTradeList(baseUrl, tokens.operator);
      const obligationsBefore = (await h.apiRequest(baseUrl, '/api/obligations', { token: tokens.owner })).json.total;
      const form = await openCreateForm(page);
      await fillTradeForm(form, {
        customer: '12', direction: 'CompanySale', kind: 'InsideGanjineh', amount: '۲۰۰۰۰۰۰۰۰۰۰', unit: 'irr',
        moznea: '۱۰۰۰۰۰۰۰۰', ganjinehTradeId: '', source: 'اعلامیهٔ شفاهی مصنوعی — بدون شناسه D01U'
      });
      await form.getByRole('button', { name: 'ثبت پیش‌نویس', exact: true }).click();
      await noticeOf(page, 'معاملهٔ مشابه بدون شناسه برای بررسی انسانی ثبت شد و تعهدی ایجاد نمی‌کند.').waitFor();
      const after = await apiTradeList(baseUrl, tokens.operator);
      assert.equal(after.total, before.total, 'similar no-ID announcement creates no trade');
      assert.equal(after.reviews.length, 1, 'exactly one human review row recorded');
      const review = after.reviews[0];
      assert.equal(review.customer, '12');
      assert.equal(review.reason, 'similar_without_identifier');
      assert.equal(review.status, 'review');
      assert.equal(review.similarTradeId, manifest.d01uSeedTradeId, 'review links the similar existing trade');
      assert.equal((await h.apiRequest(baseUrl, '/api/obligations', { token: tokens.owner })).json.total, obligationsBefore, 'no obligation from review');
      const reviewPanel = page.locator('section[aria-label="موارد مشابه نیازمند بررسی انسانی"]');
      await reviewPanel.getByText('اعلامیهٔ مشابه بدون شناسهٔ گنجینه', { exact: true }).waitFor();
      const reviewText = await reviewPanel.innerText();
      assert.ok(reviewText.includes(manifest.d01uSeedTradeId), 'review row links the similar trade id');
      assert.ok(reviewText.includes('در انتظار بررسی انسانی'), 'review row shows human-review status');
      assert.ok(reviewText.includes('۱۲٬۰۰۰٬۰۰۰٬۰۰۰ تومان') || reviewText.includes('۲٬۰۰۰٬۰۰۰٬۰۰۰ تومان'), 'review row shows the IRR amount in toman');
      assert.ok(reviewText.includes('مشتری آزمایشی اپ'), 'review row shows customer name from permitted lookup');
      assert.equal(await reviewPanel.locator('button').count(), 0, 'review panel has no approval/obligation controls');
      record.scenarios['E2E-D01U-5'] = { reviewId: review.id, similarTradeId: review.similarTradeId, tradesTotal: after.total, reviews: after.reviews.length };
    });

    // ---------------------------------------------------------------------------------------
    // E2E-D01U-6 — role visibility, permitted customer read, manager shell, visual/dark/mobile
    // ---------------------------------------------------------------------------------------
    await step('e2e-d01u-6-roles-visual-dark-mobile', async () => {
      // Accountant: trades tab visible; permitted customer selector; never calls owner-only /api/customers.
      const accountant = await openPanelAt(browser, baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(accountant);
      state.accountant = accountant;
      const accountantPage = await loginStaff(accountant, tokens.accountant);
      const accountRail = accountantPage.locator('.rail-nav .rail-link').filter({ hasText: 'معاملات و ارزش‌گذاری' });
      assert.equal(await accountRail.count(), 1, 'accountant sees the trades rail link');
      await goTrades(accountantPage);
      await waitFor(() => countApi(accountant, 'GET', '/api/trades', 200) > 0, 'accountant /api/trades 200');
      await waitFor(() => countApi(accountant, 'GET', '/api/trades/customers', 200) > 0, 'accountant /api/trades/customers 200');
      const accountantForm = await openCreateForm(accountantPage);
      const options = await accountantForm.locator('select[name="customer"] option').allInnerTexts();
      assert.ok(options.some(text => text.includes('12 · مشتری آزمایشی اپ')), 'customer 12 offered from permitted read');
      assert.ok(options.some(text => text.includes('21 · بهرام نادری')), 'customer 21 offered from permitted read');
      await accountantForm.getByRole('button', { name: 'انصراف', exact: true }).click();
      assert.equal(accountant.api.filter(entry => entry.path === '/api/customers' || entry.path.startsWith('/api/customers/')).length, 0,
        'accountant trades UI never calls owner-only /api/customers');
      assert.equal(state.operator.api.filter(entry => entry.path === '/api/customers' || entry.path.startsWith('/api/customers/')).length, 0,
        'operator trades UI never calls owner-only /api/customers');
      assert.equal(state.owner.api.filter(entry => entry.path === '/api/customers' || entry.path.startsWith('/api/customers/')).length, 0,
        'owner trades UI never calls owner-only /api/customers');

      // Roles via API: owner/operator/accountant permitted; manager read 200, customers 403.
      for (const role of ['owner', 'operator', 'accountant']) {
        const list = await apiTradeList(baseUrl, tokens[role]);
        assert.ok(list.items.length >= 2, `${role} reads the trade list`);
        const customers = await h.apiRequest(baseUrl, '/api/trades/customers', { token: tokens[role] });
        assert.equal(customers.status, 200, `${role} reads permitted customer selector`);
        assert.ok(customers.json.items.every(item => Object.keys(item).sort().join(',') === 'code,name'), 'customer selector exposes code+name only');
        assert.ok(!JSON.stringify(customers.json).includes('0912') && !JSON.stringify(customers.json).includes('98912'), 'no customer PII in selector');
      }
      const managerList = await apiTradeList(baseUrl, tokens.manager);
      assert.equal(managerList.total, (await apiTradeList(baseUrl, tokens.owner)).total, 'manager can read trades (reader role)');
      assert.equal((await h.apiRequest(baseUrl, `/api/trades/${state.seedPosted.id}`, { token: tokens.manager })).status, 200, 'manager reads trade detail');
      assert.equal((await h.apiRequest(baseUrl, '/api/trades/customers', { token: tokens.manager })).status, 403, 'manager cannot read trade customer selector');
      assert.equal((await h.apiRequest(baseUrl, '/api/trades', { token: tokens.manager, body: { customer: '12', direction: 'CompanySale', kind: 'InsideGanjineh', amount: '1000', unit: 'irr', source: 'x' } })).status, 403, 'manager cannot register a trade');

      // Manager shell is unchanged: no rail, no trades screen.
      const manager = await openPanelAt(browser, baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(manager);
      const managerPage = manager.page;
      await h.login(managerPage, tokens.manager);
      await waitFor(async () => (await managerPage.locator('.topbar-crumb strong').innerText().catch(() => '')).trim() === 'داشبورد تسویه', 'manager dashboard shell');
      assert.equal(await managerPage.locator('.rail-nav').count(), 0, 'manager shell has no rail');
      assert.equal(await managerPage.locator('.trades-screen').count(), 0, 'manager shell has no trades screen');
      assert.equal(await managerPage.locator('.rail-link').filter({ hasText: 'معاملات و ارزش‌گذاری' }).count(), 0, 'manager has no trades nav link');
      await managerPage.getByRole('heading', { name: 'داشبورد تسویه', exact: true }).first().waitFor();
      assert.ok(!(await managerPage.locator('body').innerText()).includes('معاملات و ارزش‌گذاری'), 'manager shell never renders the trades label');

      // Visual acceptance: light/dark × desktop/tablet/mobile, no overflow, no console errors, screenshots.
      const visual = [];
      const checkViewport = async (panel, width, height, scheme, name) => {
        const page = panel.page;
        await page.setViewportSize({ width, height });
        await goTrades(page);
        await selectTrade(page, state.seedPosted.id);
        await waitTag(page, 'ثبت‌شده در کیمیا (ماک)');
        const metrics = await page.evaluate(() => ({
          overflow: document.documentElement.scrollWidth > document.documentElement.clientWidth + 1,
          sw: document.documentElement.scrollWidth,
          iw: document.documentElement.clientWidth,
          dir: document.documentElement.getAttribute('dir'),
          lang: document.documentElement.getAttribute('lang'),
          font: getComputedStyle(document.body).fontFamily,
          bg: getComputedStyle(document.body).backgroundColor
        }));
        assert.equal(metrics.dir, 'rtl');
        assert.equal(metrics.lang, 'fa');
        assert.ok(metrics.font.includes('Vazirmatn'), 'Vazirmatn font is applied');
        if (scheme === 'dark') assert.notEqual(metrics.bg, 'rgb(244, 241, 234)', `${name}: dark tokens applied`);
        else assert.equal(metrics.bg, 'rgb(244, 241, 234)', `${name}: light tokens applied`);
        assert.equal(metrics.overflow, false, `${name}: no page overflow (${metrics.sw} <= ${metrics.iw})`);
        const bodyText = await page.locator('.trades-screen').innerText();
        for (const demo of ['شروع تازه', 'دموی گام‌به‌گام', 'شبیه‌ساز تلگرام']) {
          assert.ok(!bodyText.includes(demo), `${name}: no demo control «${demo}»`);
        }
        await page.evaluate(() => window.scrollTo(0, 0));
        // Design reference (prototype ?screen=trades): desktop list cells stay on one line and the
        // panel's own .table scrolls horizontally; the page itself must never overflow. The trade
        // selection click auto-scrolls the table to the «مشاهده» column, so reset to the initial
        // inline-start view before capturing the comparison screenshot.
        let tableScroll = null;
        if (width > 1100) {
          const listTable = await page.evaluate(() => {
            const table = document.querySelector('.trades-screen section[aria-label="دفتر معاملات"] table.r-table');
            const wrap = table ? table.closest('.table') : null;
            const cell = table ? table.querySelector('tbody td') : null;
            return {
              whiteSpace: cell ? getComputedStyle(cell).whiteSpace : null,
              wrapClient: wrap ? wrap.clientWidth : null,
              wrapScroll: wrap ? wrap.scrollWidth : null,
              pageOverflow: document.documentElement.scrollWidth > document.documentElement.clientWidth + 1
            };
          });
          assert.equal(listTable.whiteSpace, 'nowrap', `${name}: desktop list cells stay on one line like the S-02 design reference`);
          assert.ok(listTable.wrapScroll > listTable.wrapClient,
            `${name}: desktop list scrolls inside its panel .table (${listTable.wrapScroll} > ${listTable.wrapClient})`);
          assert.equal(listTable.pageOverflow, false, `${name}: table horizontal scroll stays inside the panel`);
          await page.evaluate(() => {
            document.querySelectorAll('.trades-screen .table').forEach(element => { element.scrollLeft = 0; });
          });
          tableScroll = { client: listTable.wrapClient, scroll: listTable.wrapScroll };
        }
        const file = path.join(shotsDir, `trades-${name}.png`);
        await page.screenshot({ path: file });
        const fullFile = path.join(shotsDir, `trades-${name}-full.png`);
        await page.screenshot({ path: fullFile, fullPage: true });
        record.screenshots.push(file, fullFile);
        if (width <= 700) {
          await detail(page).scrollIntoViewIfNeeded();
          const detailFile = path.join(shotsDir, `trades-${name}-detail.png`);
          await page.screenshot({ path: detailFile });
          record.screenshots.push(detailFile);
        }
        visual.push({ name, width, height, scheme, overflow: metrics.sw - metrics.iw, screenshot: path.basename(file), tableScroll });
      };
      await checkViewport(state.owner, 1440, 900, 'light', '1440-light');
      await checkViewport(state.owner, 1024, 768, 'light', '1024-light');
      await checkViewport(state.owner, 768, 900, 'light', '768-light');
      await checkViewport(state.owner, 390, 844, 'light', '390-light');
      // Dark scheme panel (fresh context with colorScheme dark), desktop + mobile.
      const dark = await openPanelAt(browser, baseUrl, { width: 1440, height: 900, colorScheme: 'dark' });
      panels.push(dark);
      state.dark = dark;
      const darkPage = await loginStaff(dark, tokens.owner);
      await checkViewport(dark, 1440, 900, 'dark', '1440-dark');
      await checkViewport(dark, 390, 844, 'dark', '390-dark');
      // The create form at desktop light for visual comparison evidence.
      await state.owner.page.setViewportSize({ width: 1440, height: 900 });
      await goTrades(state.owner.page);
      const form = await openCreateForm(state.owner.page);
      await fillTradeForm(form, {
        customer: '21', direction: 'CompanySale', kind: 'InsideGanjineh', amount: '۱۰۰۰۰۰۰۰۰۰۰', unit: 'irr',
        moznea: '', ganjinehTradeId: 'D01U-FORM-VISUAL', source: 'نمونهٔ نمایشی فرم مصنوعی'
      });
      await state.owner.page.evaluate(() => window.scrollTo(0, 0));
      const formShot = path.join(shotsDir, 'trades-form-1440-light.png');
      await state.owner.page.screenshot({ path: formShot });
      const formFullShot = path.join(shotsDir, 'trades-form-1440-light-full.png');
      await state.owner.page.screenshot({ path: formFullShot, fullPage: true });
      record.screenshots.push(formShot, formFullShot);
      await form.getByRole('button', { name: 'انصراف', exact: true }).click();
      record.scenarios['E2E-D01U-6'] = {
        accountantReadsTradeCustomers: countApi(accountant, 'GET', '/api/trades/customers', 200),
        managerReadStatus: 200, managerCustomersStatus: 403, managerShellUnchanged: true, visual
      };
    });

    // ---------------------------------------------------------------------------------------
    // E2E-D01U-7 (Q-05) — final/immutable notice, no mutation controls, direct API rejected,
    // reload + restart persistence, draft edit/reject and pending approve still work.
    // ---------------------------------------------------------------------------------------
    await step('e2e-d01u-7-approved-trade-immutable-and-preserved-preapproval', async () => {
      const ownerPage = state.owner.page;
      const postedId = state.seedPosted.id;
      await goTrades(ownerPage);
      await selectTrade(ownerPage, postedId);
      await waitTag(ownerPage, 'ثبت‌شده در کیمیا (ماک)');
      const detailSection = detail(ownerPage);
      const postedDetailText = await detailSection.innerText();
      assert.ok(postedDetailText.includes(FINAL_NOTICE), 'final/immutable notice shown for posted trade');
      assert.ok(postedDetailText.includes('۸۶۶٫۳۷ گرم'), 'valuation data persisted and shown');
      assert.ok(postedDetailText.includes(DUE_DAY_DISPLAY), 'obligation due preserved and shown');
      assert.ok(postedDetailText.includes(state.seedPosted.posting.refA) && postedDetailText.includes(state.seedPosted.posting.refB), 'posting refs shown');
      // No edit/amendment/cancellation/deletion control in the detail for the final trade.
      assert.equal(await detailSection.locator('.form-actions button').count(), 0, 'no action buttons for a posted trade');
      const buttonTexts = (await ownerPage.locator('.trades-screen button').allInnerTexts()).map(text => text.trim());
      for (const forbidden of ['ویرایش پیش‌نویس', 'حذف', 'لغو', 'اصلاح', 'ابطال', 'اصلاح پس از تأیید', 'لغو معامله']) {
        assert.ok(!buttonTexts.some(text => text.includes(forbidden)), `no «${forbidden}» control anywhere on the trades screen`);
      }
      const screenText = await ownerPage.locator('.trades-screen').innerText();
      assert.ok(!/S-13|D01DU|اصلاح معامله|لغو معامله|حذف معامله/.test(screenText), 'no S-13/amendment/cancel/deletion link or panel');
      assert.equal(await ownerPage.locator('.trades-screen a[href*="amend"], .trades-screen a[href*="cancel"], .trades-screen a[href*="S-13"]').count(), 0, 'no amendment/cancel link');

      // Direct API attempts from the browser context must all be rejected by the real host.
      const attempts = [
        { label: 'edit', method: 'PUT', path: `/api/trades/${postedId}`, body: { customer: '12', direction: 'CompanySale', kind: 'InsideGanjineh', amount: '1', unit: 'irr', source: 'تلاش اصلاح', expectedVersion: state.seedPosted.version }, status: [409] },
        { label: 'reject', method: 'POST', path: `/api/trades/${postedId}/reject`, body: { expectedVersion: state.seedPosted.version, reason: 'تلاش لغو' }, status: [409] },
        { label: 'submit', method: 'POST', path: `/api/trades/${postedId}/submit`, body: { expectedVersion: state.seedPosted.version }, status: [409] },
        { label: 'approve-again', method: 'POST', path: `/api/trades/${postedId}/approve`, body: { expectedVersion: state.seedPosted.version }, status: [403, 409] },
        { label: 'cancel-route', method: 'POST', path: `/api/trades/${postedId}/cancel`, body: { expectedVersion: state.seedPosted.version }, status: [404, 405] },
        { label: 'amend-route', method: 'POST', path: `/api/trades/${postedId}/amend`, body: { expectedVersion: state.seedPosted.version }, status: [404, 405] },
        { label: 'delete-route', method: 'DELETE', path: `/api/trades/${postedId}`, body: undefined, status: [404, 405] }
      ];
      const attemptResults = await ownerPage.evaluate(async ({ base, token, attempts: list }) => {
        const out = [];
        for (const item of list) {
          const response = await fetch(base + item.path, {
            method: item.method,
            headers: { Authorization: 'Bearer ' + token, ...(item.body === undefined ? {} : { 'Content-Type': 'application/json' }) },
            body: item.body === undefined ? undefined : JSON.stringify(item.body)
          });
          out.push({ label: item.label, status: response.status });
        }
        return out;
      }, { base: baseUrl, token: tokens.owner, attempts });
      for (const [index, result] of attemptResults.entries()) {
        assert.ok(attempts[index].status.includes(result.status), `direct ${result.label} attempt rejected with an immutable/absent-route status (got ${result.status})`);
      }
      claimFailures(state.owner, entry => entry.path.startsWith(`/api/trades/${postedId}`) && ['PUT', 'POST', 'DELETE'].includes(entry.method) && [409, 403, 404, 405].includes(entry.status),
        attempts.length, 'direct post-approval attempts rejected');
      const afterAttempts = await apiTrade(baseUrl, tokens.owner, postedId);
      assert.deepEqual(afterAttempts, state.seedPosted, 'rejected attempts leave trade, obligation, posting and history unchanged');

      // Reload the page: data and history are unchanged from PostgreSQL.
      await ownerPage.reload();
      await h.waitForLogin(ownerPage);
      await h.login(ownerPage, tokens.owner);
      await ownerPage.getByRole('heading', { name: 'مرکز عملیات GoldSettle', exact: true }).waitFor();
      await goTrades(ownerPage);
      await selectTrade(ownerPage, postedId);
      await waitTag(ownerPage, 'ثبت‌شده در کیمیا (ماک)');
      assert.ok((await detail(ownerPage).innerText()).includes(FINAL_NOTICE), 'final notice persists after reload');
      assert.ok((await detail(ownerPage).innerText()).includes(DUE_DAY_DISPLAY), 'due persists after reload');
      assert.equal((await apiTrade(baseUrl, tokens.owner, postedId)).changes.length, 8, 'history length unchanged after reload');

      // Real host restart: PostgreSQL persistence and the same final UI state.
      for (const panel of panels) await panel.context.close().catch(() => {});
      await host.stop();
      host = await h.startPolicyHost(env);
      assert.equal(host.ready, true);
      const restarted = await apiTrade(host.baseUrl, tokens.owner, postedId);
      assert.deepEqual(restarted, state.seedPosted, 'posted trade, obligation, posting and history persisted across real host restart');
      const restartedTrade1 = await apiTrade(host.baseUrl, tokens.owner, state.trade1.id);
      assert.equal(restartedTrade1.weightGramsX100, '86637', 'valuation persisted in PostgreSQL');
      const restartedRejected = await apiTrade(host.baseUrl, tokens.owner, state.trade2.id);
      assert.equal(restartedRejected.status, 'rejected');
      assert.equal(restartedRejected.rejectReason, state.trade2.rejectReason, 'reject reason persisted');

      const owner2 = await openPanelAt(browser, host.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(owner2);
      state.owner2 = owner2;
      const owner2Page = await loginStaff(owner2, tokens.owner);
      await goTrades(owner2Page);
      await selectTrade(owner2Page, postedId);
      await waitTag(owner2Page, 'ثبت‌شده در کیمیا (ماک)');
      const afterRestartText = await detail(owner2Page).innerText();
      assert.ok(afterRestartText.includes(FINAL_NOTICE), 'final notice after restart');
      assert.ok(afterRestartText.includes(DUE_DAY_DISPLAY), 'due after restart');
      assert.ok(afterRestartText.includes(state.seedPosted.posting.refA) && afterRestartText.includes(state.seedPosted.posting.refB), 'opaque refs after restart');
      const historyAfter = detail(owner2Page).locator('details.subpanel', { hasText: 'سابقهٔ تغییرات (append-only)' });
      await historyAfter.locator('summary').click();
      const timelineAfter = await historyAfter.locator('.timeline li').allInnerTexts();
      assert.equal(timelineAfter.length, 8, 'history preserved after restart');
      assert.ok(timelineAfter.some(item => item.includes('نتیجهٔ ثبت نامعلوم')) && timelineAfter.some(item => item.includes('ثبت‌شده در کیمیا (ماک)')), 'history transitions preserved after restart');
      assert.equal(await detail(owner2Page).locator('.form-actions button').count(), 0, 'still no mutation controls after restart');

      // Pre-approval behavior preserved: operator creates + edits + rejects a draft with reason.
      const operator2 = await openPanelAt(browser, host.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(operator2);
      state.operator2 = operator2;
      const operator2Page = await loginStaff(operator2, tokens.operator);
      await goTrades(operator2Page);
      const draftForm = await openCreateForm(operator2Page);
      await fillTradeForm(draftForm, {
        customer: '21', direction: 'CompanyPurchase', kind: 'InsideGanjineh', amount: '۱۵۰۰۰۰۰۰۰۰۰', unit: 'irr',
        ganjinehTradeId: 'D01U-DRAFT-0003', source: 'پیش‌نویس مصنوعی برای ویرایش و رد — D01U'
      });
      await draftForm.getByRole('button', { name: 'ثبت پیش‌نویس', exact: true }).click();
      await noticeOf(operator2Page, 'معامله ثبت شد.').waitFor();
      const draft = (await apiTradeList(host.baseUrl, tokens.operator)).items.find(item => item.ganjinehTradeId === 'D01U-DRAFT-0003');
      assert.ok(draft, 'draft created after restart');
      await selectTrade(operator2Page, draft.id);
      await detail(operator2Page).getByRole('button', { name: 'ویرایش پیش‌نویس', exact: true }).click();
      const editForm = operator2Page.locator('form[aria-label="ویرایش پیش‌نویس"]');
      await editForm.waitFor();
      assert.equal(await editForm.locator('input[name="amount"]').inputValue(), '15000000000', 'edit form is prefilled with the stored IRR amount');
      assert.equal(await editForm.locator('select[name="customer"]').inputValue(), '21');
      await editForm.locator('input[name="amount"]').fill('۱۶۰۰۰۰۰۰۰۰۰');
      await editForm.locator('input[name="source"]').fill('پیش‌نویس مصنوعی ویرایش‌شده — D01U');
      await editForm.getByRole('button', { name: 'ذخیرهٔ تغییرات', exact: true }).click();
      await noticeOf(operator2Page, 'تغییرات پیش‌نویس ذخیره شد.').waitFor();
      const edited = await waitFor(async () => {
        const current = await apiTrade(host.baseUrl, tokens.operator, draft.id);
        return current.amountIrr === '16000000000' ? current : null;
      }, 'draft edit persisted');
      assert.equal(edited.status, 'draft');
      assert.equal(edited.version, 2);
      assert.deepEqual(edited.changes.map(change => change.action), ['create', 'edit']);
      await waitTag(operator2Page, 'پیش‌نویس');

      await detail(operator2Page).getByRole('button', { name: 'رد پیش‌نویس', exact: true }).click();
      const draftReject = operator2Page.getByRole('dialog', { name: 'رد معامله', exact: true });
      await draftReject.waitFor();
      await draftReject.getByRole('button', { name: 'ثبت رد', exact: true }).click();
      await draftReject.getByText('دلیل رد معامله لازم است.', { exact: true }).waitFor();
      await draftReject.locator('textarea[name="rejectReason"]').fill('پیش‌نویس تکراری است (آزمون مصنوعی)');
      await draftReject.getByRole('button', { name: 'ثبت رد', exact: true }).click();
      await noticeOf(operator2Page, 'معامله رد شد.').waitFor();
      await waitTag(operator2Page, 'ردشده');
      const draftRejected = await apiTrade(host.baseUrl, tokens.operator, draft.id);
      assert.equal(draftRejected.status, 'rejected');
      assert.equal(draftRejected.rejectReason, 'پیش‌نویس تکراری است (آزمون مصنوعی)');
      assert.equal(draftRejected.changes.at(-1).action, 'reject');
      await detail(operator2Page).getByText('دلیل رد: پیش‌نویس تکراری است (آزمون مصنوعی)', { exact: true }).waitFor();

      // Pending-approval approve still works from the same UI after restart.
      const pendingForm = await openCreateForm(operator2Page);
      await fillTradeForm(pendingForm, {
        customer: '12', direction: 'CompanySale', kind: 'InsideGanjineh', amount: '۹۰۰۰۰۰۰۰۰۰', unit: 'irr',
        ganjinehTradeId: 'D01U-APPROVE-0004', source: 'اعلامیهٔ مصنوعی برای تأیید پس از راه‌اندازی مجدد — D01U'
      });
      await pendingForm.getByRole('button', { name: 'ثبت پیش‌نویس', exact: true }).click();
      await noticeOf(operator2Page, 'معامله ثبت شد.').waitFor();
      const trade4 = (await apiTradeList(host.baseUrl, tokens.operator)).items.find(item => item.ganjinehTradeId === 'D01U-APPROVE-0004');
      assert.ok(trade4, 'pending-approval candidate created');
      await selectTrade(operator2Page, trade4.id);
      await detail(operator2Page).getByRole('button', { name: 'ارسال برای تأیید', exact: true }).click();
      await noticeOf(operator2Page, 'معامله برای تأیید ارسال شد.').waitFor();
      await waitTag(operator2Page, 'در انتظار تأیید');
      // The owner page loaded its list before trade 4 was created; reload it to pick up the new pending trade.
      await refreshPanel(owner2, tokens.owner);
      await goTrades(owner2Page);
      await selectTrade(owner2Page, trade4.id);
      await detail(owner2Page).getByRole('button', { name: 'تأیید معامله', exact: true }).click();
      await completeApprovalDialog(owner2Page, host.baseUrl, ids.owner, 'معامله تأیید شد.', 'تأیید معامله');
      await claimChallenge(owner2, `/api/trades/${trade4.id}/approve`);
      await waitTag(owner2Page, 'تأییدشده');
      const approved4 = await apiTrade(host.baseUrl, tokens.owner, trade4.id);
      assert.equal(approved4.status, 'approved');
      assert.equal(approved4.approvedBy, String(ids.owner));
      assert.ok((await detail(owner2Page).innerText()).includes(FINAL_NOTICE), 'final notice shown after post-restart approval');

      record.scenarios['E2E-D01U-7'] = {
        finalNotice: FINAL_NOTICE,
        directAttempts: attemptResults.map(item => `${item.label}:${item.status}`),
        historyAfterRestart: timelineAfter.length,
        draftEditVersion: edited.version,
        draftRejectReason: draftRejected.rejectReason,
        pendingApproveStatus: approved4.status,
        restartedObligationDue: restarted.obligation.due,
        restartedPostingRefs: [restarted.posting.refA, restarted.posting.refB]
      };
    });

    await step('real-loopback-api-zero-interception-and-clean-console', async () => {
      for (const panel of panels) {
        h.assertClean(panel);
        assert.equal(panel.interceptCalls.length, 0, 'zero page.route interception registered');
        assert.ok(panel.api.length > 0, 'browser issued real API calls');
        assert.ok(panel.api.every(entry => entry.origin === panel.baseUrl || entry.origin === baseUrl || entry.origin === host.baseUrl),
          'all /api calls hit the loopback real host');
        assert.equal(panel.nonLoopback.length, 0, 'no non-loopback request');
      }
      // No real financial rows were produced by the mock flows (existing orders/entries untouched).
      const ownerState = await h.apiRequest(host.baseUrl, '/api/state', { token: tokens.owner });
      assert.equal(ownerState.status, 200);
      assert.equal(ownerState.json.state.orders.length, state.baseline.orders, 'orders unchanged (no real financial effect)');
      assert.equal(ownerState.json.state.entries.length, state.baseline.entries, 'legacy entries unchanged');
      const obligations = await h.apiRequest(host.baseUrl, '/api/obligations', { token: tokens.owner });
      assert.equal(obligations.status, 200);
      const seedObligations = obligations.json.items.filter(item => item.sourceTradeId === manifest.d01uSeedTradeId);
      assert.equal(seedObligations.length, 1, 'exactly one obligation for the posted trade');
      assert.equal(seedObligations[0].due, '2026-01-15');
      record.api = {
        calls: panels.reduce((sum, panel) => sum + panel.api.length, 0),
        panels: panels.length,
        interceptCalls: 0,
        nonLoopback: 0,
        ordersUnchanged: true,
        obligationsTotal: obligations.json.total
      };
    });

    record.outcomes = state.seedPosted;
    record.total = results.length;
    record.passed = results.filter(entry => entry.status === 'pass').length;
    for (const entry of results) record.steps.push(entry);
    const reportFile = h.writeReport(NAME, record);
    console.log(`${NAME}: ${record.passed}/${record.total} passed`);
    console.log(`report: ${reportFile}`);
    console.log(`screenshots: ${shotsDir}`);
  } catch (error) {
    console.error(error);
    if (results.length) {
      record.steps = results;
      record.total = results.length;
      record.passed = results.filter(entry => entry.status === 'pass').length;
      record.failure = error.message;
      try { console.log(`report: ${h.writeReport(NAME, record)}`); } catch { /* ignore report failure */ }
    }
    process.exitCode = 1;
  } finally {
    for (const panel of panels) await panel.context.close().catch(() => {});
    if (browser) await browser.close().catch(() => {});
    if (host) await host.stop().catch(() => {});
    if (env) await env.cleanup();
  }
})();
