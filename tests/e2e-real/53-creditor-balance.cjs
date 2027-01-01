'use strict';
// D06BU — S-10 (Q-17 approved 2026-12-24; Q-10 approved 2026-12-25): customer creditor balance UI.
// L3-real: real Chromium → real compiled panel (loopback relay in front of the real Program/API
// host) → disposable PostgreSQL. No /api/** interception (zero page.route). Synthetic data only
// (existing env-gated D05U fixture variant + real API-created synthetic trade obligations); no
// real Kimia/Telegram/bank/customer traffic (the relay replaces only the outbound Telegram
// transport so the existing independent /approve can complete).
//
// Fixture note (no shared fixture/runner edits in this card): the existing env-gated
// GOLDSETTLE_REAL_E2E_D05U=1 variant seeds customer 12 with open obligations 300M/500M/200M and
// synthetic receipts 600M (message 5) and 1,200M (message 6) plus the split-enabled matching
// policy. The E2E adds a 150M obligation through the real trade API, so message 6 is a 1,200M
// overpayment against 1,150M open obligations: the existing split path proposes ordinary 1,150M /
// surplus 50M and its approval creates the pending 50M creditor balance (the Q-10 50M approved
// example), then the Accountant approves it through the real UI (S-10 screen, independent
// Telegram approval) → pending → approved. A second overpayment (message 5, 600M against a 50M
// obligation → ordinary 50M / surplus 550M) is rejected by the Accountant with a reason, confirming
// the rejected record + reason + audit/history and that no creditor balance is credited.
//
// E2E-D06BU-1 500M-debt/550M-payment 50M creditor-balance example: 1,200M payment against 1,150M
//             open obligations → ordinary 1,150M / surplus 50M → pending creditor balance approved
//             by the Accountant via real UI→API→PG.
// E2E-D06BU-2 no disposition/refund/netting/credit-ceiling controls present or callable (UI scan,
//             absent routes, credit ceiling/version unchanged, new obligation never auto-offset).
// E2E-D06BU-3 approval state, rejection reason and audit/history shown (owner review subpanel and
//             the Accountant screen; API read model history).
// E2E-D06BU-4 unauthorized controls hidden / server 403, existing split UI contracts preserved,
//             dark/mobile/RTL/no horizontal overflow/no console errors.
//
// Run standalone (lane F port, disposable PG, never the application database):
//   GOLDSETTLE_REAL_E2E_PORT=5292 GOLDSETTLE_TEST_PG=<disposable admin connection> \
//   NODE_PATH=<playwright folder> CHROMIUM_PATH=<chrome/chromium> \
//   node tests/e2e-real/53-creditor-balance.cjs
process.env.GOLDSETTLE_REAL_E2E_D05U = '1';
if (!process.env.GOLDSETTLE_REAL_E2E_SUPPORT) process.env.GOLDSETTLE_REAL_E2E_SUPPORT = '1';
if (!process.env.GOLDSETTLE_REAL_E2E_ACCOUNTANT) process.env.GOLDSETTLE_REAL_E2E_ACCOUNTANT = '1';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const h = require('./lib/harness.cjs');

const NAME = '53-creditor-balance';
const REVIEW_TAB = 'صف بررسی فیش';
const CREDITOR_TAB = 'ماندهٔ طلبکار مشتری';
const PANEL_LABEL = 'ماندهٔ طلبکار مشتری';
const APPROVED_NOTICE = 'ماندهٔ طلبکار مشتری با تأیید حسابدار ثبت شد.';
const REJECTED_NOTICE = 'ماندهٔ طلبکار مشتری رد شد؛ ماندهٔ طلبکاری ایجاد نشد.';
const EMPTY_TEXT = 'ماندهٔ طلبکاری برای این پرداخت ثبت نشده است';
const READ_ONLY_NOTE = 'تأیید یا رد ماندهٔ طلبکار مشتری فقط توسط حسابدار ممکن است';
const NO_AUTO_NET = 'بدون تهاتر خودکار';
const PENDING_LABEL = 'در انتظار تأیید حسابدار';
const APPROVED_LABEL = 'تأییدشدهٔ حسابدار';
const REJECTED_LABEL = 'ردشدهٔ حسابدار';
const APPROVE_REASON = 'تأیید ماندهٔ طلبکار مشتری — دادهٔ مصنوعی D06BU';
const REJECT_REASON = 'دلیل رد مصنوعی D06BU: نیازمند بررسی مجدد';
const PROPOSE_REASON = 'پیشنهاد تقسیم مصنوعی D06BU';
const SPLIT_APPROVE_REASON = 'تأیید تقسیم مصنوعی D06BU';
const GROSS6 = '1200000000';
const ORDINARY6 = '1150000000';
const SURPLUS6 = '50000000';
const OBLIGATION150 = '150000000';
const OBLIGATION50 = '50000000';
const GROSS5 = '600000000';
const ORDINARY5 = '50000000';
const SURPLUS5 = '550000000';
const FORBIDDEN_CONTROLS = ['بازپرداخت', 'انتقال مازاد', 'تخصیص به تعهد', 'تعیین تکلیف', 'سقف اعتبار', 'تهاتر', 'اعمال مازاد', 'گزینه'];
const DISPOSITION_SUFFIXES = ['refund', 'transfer', 'assign', 'apply', 'net', 'offset', 'disposition', 'settle'];
const faNumber = new Intl.NumberFormat('fa-IR');
const irrText = value => faNumber.format(BigInt(String(value))) + ' ریال';
const normalize = text => String(text ?? '').replace(/\s+/g, ' ').trim();
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));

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

async function waitFor(predicate, label, timeout = 30000) {
  const deadline = Date.now() + timeout;
  let last;
  while (Date.now() < deadline) {
    try {
      const value = await predicate();
      if (value) return value;
      last = value;
    } catch (error) { last = error.message; }
    await delay(150);
  }
  throw new Error(`timed out waiting for ${label} (last=${JSON.stringify(last)})`);
}

const approvalTrackers = new Map();
function trackApprovalResponses(page) {
  const entries = [];
  page.on('response', response => {
    const request = response.request();
    if (request.method() !== 'POST' || response.status() !== 403) return;
    const url = new URL(response.url());
    if (!url.pathname.startsWith('/api/')) return;
    const entry = { path: url.pathname, status: 403, body: null };
    entries.push(entry);
    response.json().then(body => { entry.body = body; }).catch(() => { entry.body = null; });
  });
  return entries;
}
async function openTrackedPanel(browserInstance, baseUrl, options) {
  const panel = await h.openPanel(browserInstance, baseUrl, options);
  approvalTrackers.set(panel, trackApprovalResponses(panel.page));
  return panel;
}
async function verifyAndFilterChallenges() {
  let total = 0;
  for (const panel of approvalTrackers.keys()) {
    const entries = approvalTrackers.get(panel) || [];
    await waitFor(() => entries.every(entry => entry.body !== null), 'approval challenge bodies captured');
    const counts = new Map();
    for (const entry of entries) {
      assert.ok(entry.body && (entry.body.approvalRequired === true || entry.body.approvalPending === true),
        `403 on ${entry.path} is a verified real approval challenge`);
      counts.set(entry.path, (counts.get(entry.path) || 0) + 1);
      total += 1;
    }
    panel.failedResponses = panel.failedResponses.filter(entry => {
      if (entry.method !== 'POST' || entry.status !== 403) return true;
      const remaining = counts.get(entry.path) || 0;
      if (remaining <= 0) return true;
      counts.set(entry.path, remaining - 1);
      return false;
    });
  }
  return total;
}

function countApi(panel, method, apiPath, status) {
  return panel.api.filter(entry => entry.method === method && entry.path === apiPath &&
    (status === undefined || entry.status === status)).length;
}

async function waitForLoginReady(panel, token) {
  const page = panel.page;
  await page.goto(panel.baseUrl + '/');
  await h.waitForLogin(page);
  await h.login(page, token);
  await page.locator('.rail-nav .rail-link').first().waitFor();
  await waitFor(() => countApi(panel, 'GET', '/api/state', 200) > 0, 'real /api/state 200');
}

async function goTab(page, label) {
  const burger = page.locator('.nav-burger');
  if (await burger.isVisible().catch(() => false)) {
    if ((await burger.getAttribute('aria-expanded')) !== 'true') await burger.click();
    await page.locator('.rail').waitFor({ state: 'visible' });
  }
  await page.locator('.rail-nav .rail-link').filter({ hasText: label }).click();
  await page.waitForFunction(text => document.querySelector('.topbar-crumb strong')?.textContent.trim() === text, label);
  await page.getByRole('heading', { name: label, level: 2, exact: true }).waitFor();
}

async function openReceipt(page, messageId) {
  await page.getByRole('button', { name: `فیش ${faNumber.format(messageId)}`, exact: true }).click();
  await page.locator('.entryform').filter({ hasText: `فیش ${faNumber.format(messageId)}` }).first().waitFor();
}

async function queueItem(baseUrl, token, messageId) {
  const response = await h.apiRequest(baseUrl, '/api/review/queue', { token });
  assert.equal(response.status, 200, `GET /api/review/queue (${response.status})`);
  return (response.json || []).find(item => item.messageId === messageId) || null;
}

async function obligations(baseUrl, token) {
  const response = await h.apiRequest(baseUrl, '/api/obligations?customer=12', { token });
  assert.equal(response.status, 200, `GET /api/obligations?customer=12 (${response.status})`);
  return response.json.items;
}

async function creditorView(baseUrl, token, customerId) {
  const response = await h.apiRequest(baseUrl, `/api/customers/${customerId}/creditor-balance`, { token });
  assert.equal(response.status, 200, `GET creditor-balance (${response.status})`);
  return response.json;
}

async function creditSummary(baseUrl, token, customerId) {
  const response = await h.apiRequest(baseUrl, `/api/customers/${customerId}/credit`, { token });
  assert.equal(response.status, 200, `GET credit (${response.status})`);
  const body = response.json;
  return {
    customer: body.customer, ceilingIrr: body.ceilingIrr ?? null, version: body.version,
    historyLength: (body.history ?? []).length, reconciliationsLength: (body.reconciliations ?? []).length
  };
}

async function approveControl(command, userId) {
  const response = await fetch(env.baseUrl + '/__test/telegram/approve', {
    method: 'POST', headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ command, userId })
  });
  assert.equal(response.status, 204, `synthetic private /approve control confirmed (${response.status})`);
}

async function pendingApprovalRequest(apiPath, token, body) {
  const first = await h.apiRequest(host.baseUrl, apiPath, { token, body });
  assert.equal(first.status, 403, `${apiPath} requires the existing real approval challenge (${first.status})`);
  assert.equal(first.json && first.json.approvalRequired, true, `${apiPath} returned approvalRequired challenge`);
  assert.match(first.json.approval.command, /^\/approve [0-9A-Fa-f]{32}$/, `${apiPath} carries a real /approve command`);
  return first.json.approval;
}

// Real trade API + existing independent approval: creates a valued synthetic trade obligation for
// customer 12 (CompanySale → receivable). Operator registers/submits/values; Owner approves the
// trade (self-approval is forbidden) and confirms obligation creation through the real challenge.
async function createObligation(amountIrr, tag, actorIds, tokens) {
  const created = await h.apiRequest(host.baseUrl, '/api/trades', {
    token: tokens.operator,
    body: { customer: '12', direction: 'CompanySale', kind: 'InsideGanjineh', amount: String(amountIrr), unit: 'irr',
      moznea: '100000000', ganjinehTradeId: tag, source: 'اعلامیهٔ کتبی مصنوعی — آزمون D06BU' }
  });
  assert.equal(created.status, 200, `trade create ${tag} (${created.status})`);
  const submitted = await h.apiRequest(host.baseUrl, `/api/trades/${created.json.id}/submit`, {
    token: tokens.operator, body: { expectedVersion: created.json.version }
  });
  assert.equal(submitted.status, 200, `trade submit ${tag} (${submitted.status})`);
  const approval = await pendingApprovalRequest(`/api/trades/${created.json.id}/approve`, tokens.owner,
    { expectedVersion: submitted.json.version });
  await approveControl(approval.command, actorIds.owner);
  const approved = await h.apiRequest(host.baseUrl, `/api/trades/${created.json.id}/approve`, {
    token: tokens.owner, body: { expectedVersion: submitted.json.version },
    headers: { 'X-GoldSettle-Approval': approval.id }
  });
  assert.equal(approved.status, 200, `trade approve ${tag} (${approved.status})`);
  assert.equal(approved.json.status, 'approved');
  const valued = await h.apiRequest(host.baseUrl, `/api/trades/${created.json.id}/valuation`, {
    token: tokens.operator, body: { moznea: '100000000', unit: 'irr', expectedVersion: approved.json.version }
  });
  assert.equal(valued.status, 200, `trade valuation ${tag} (${valued.status})`);
  const obligationApproval = await pendingApprovalRequest(`/api/trades/${created.json.id}/obligation`, tokens.owner,
    { expectedVersion: valued.json.version });
  await approveControl(obligationApproval.command, actorIds.owner);
  const obligated = await h.apiRequest(host.baseUrl, `/api/trades/${created.json.id}/obligation`, {
    token: tokens.owner, body: { expectedVersion: valued.json.version },
    headers: { 'X-GoldSettle-Approval': obligationApproval.id }
  });
  assert.equal(obligated.status, 200, `trade obligation ${tag} (${obligated.status})`);
  assert.ok(obligated.json.obligation && obligated.json.obligation.id, 'real obligation returned');
  return { tradeId: created.json.id, obligation: obligated.json.obligation };
}

function trackCreditorResponses(page) {
  const entries = [];
  page.on('response', response => {
    const url = new URL(response.url());
    if (!/^\/api\/payment-splits\/[0-9a-f-]+\/creditor-balance\/(preview|confirm)$/.test(url.pathname) ||
        response.request().method() !== 'POST') return;
    const entry = { path: url.pathname, status: response.status(), body: null };
    entries.push(entry);
    response.json().then(body => { entry.body = body; }).catch(() => { entry.body = null; });
  });
  return entries;
}

function cleanPanel(panel) {
  h.assertClean(panel);
  assert.equal(panel.interceptCalls.length, 0, 'zero page.route interception registered');
  assert.ok(panel.api.length > 0, 'browser issued real API calls');
  assert.equal(panel.nonLoopback.length, 0, 'loopback only');
}

async function assertNoForbiddenControls(region, label) {
  // Prohibited disposition/refund/netting/ceiling CONTROLS: no select/option controls and no
  // button/link/input whose label or attribute offers a prohibited action (negating notes like
  // «بدون بازپرداخت» are required policy copy, not controls).
  assert.equal(await region.locator('select, option, [role="option"], [role="listbox"]').count(), 0,
    `${label}: no option/disposition selector`);
  const controls = region.locator('button, a, input, textarea, [role="button"]');
  const count = await controls.count();
  for (let index = 0; index < count; index += 1) {
    const control = controls.nth(index);
    const parts = [];
    parts.push(await control.innerText().catch(() => ''));
    for (const attribute of ['name', 'value', 'placeholder', 'aria-label', 'title', 'href'])
      parts.push(await control.getAttribute(attribute).catch(() => '') ?? '');
    const text = parts.join(' ');
    for (const phrase of FORBIDDEN_CONTROLS)
      assert.equal(text.includes(phrase), false, `${label} control must not offer "${phrase}" (got "${text.trim()}")`);
  }
}

async function assertNoDecisionForm(region, label) {
  assert.equal(await region.locator('textarea[name="reason"]').count(), 0, `${label}: no Accountant reason textarea`);
  for (const button of ['پیش‌نمایش', 'ثبت با تأیید حسابدار', 'رد با دلیل'])
    assert.equal(await region.getByRole('button', { name: button, exact: true }).count(), 0,
      `${label}: no "${button}" control`);
}

(async () => {
  const panels = [];
  const dialogs = [];
  const record = { scenario: 'E2E-D06BU-1..4', task: 'D06BU', steps: [], dialogs: [] };

  try {
    env = await h.createEnvironment();
    browser = await h.launch();
    const manifest = env.manifest;
    assert.equal(manifest.d05u, true, 'D05U synthetic fixture variant is active (no fixture edit)');
    const tokens = {
      owner: manifest.ownerToken, operator: manifest.operatorToken, manager: manifest.managerToken,
      accountant: manifest.accountantToken, support: manifest.supportToken
    };
    assert.ok(tokens.accountant && tokens.support, 'synthetic accountant/support tokens available');
    const ids = { owner: manifest.ownerId, operator: manifest.operatorId, manager: manifest.managerId,
      accountant: manifest.accountantId, support: manifest.supportId };
    assert.ok(ids.accountant > 0, 'synthetic accountant id available');
    const customerId = manifest.customerProfileId;
    assert.match(customerId, /^[0-9a-f-]{36}$/, 'synthetic customer 12 profile id available');
    record.fixture = {
      panelPort: manifest.panelPort, database: manifest.database, customerId,
      stageSourceSha256: manifest.stageSourceSha256, d05u: manifest.d05u
    };

    const dialogHandler = actorId => async dialog => {
      const type = dialog.type();
      const message = dialog.message();
      if (type !== 'prompt') {
        dialogs.push({ type, message, actorId });
        await dialog.accept().catch(() => {});
        return;
      }
      const command = dialog.defaultValue();
      const alreadyApproved = dialogs.some(entry => entry.command === command && entry.controlOk);
      if (alreadyApproved) {
        dialogs.push({ type, message, command, actorId, controlOk: true, retryPrompt: true });
        await dialog.accept().catch(() => {});
        return;
      }
      const response = await fetch(env.baseUrl + '/__test/telegram/approve', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ command, userId: actorId })
      });
      const controlOk = response.status === 204;
      dialogs.push({ type, message, command, actorId, controlOk, controlStatus: response.status, retryPrompt: false });
      if (!controlOk) { await dialog.dismiss().catch(() => {}); return; }
      await dialog.accept().catch(() => {});
    };

    await step('static-zero-api-interception', async () => {
      const hits = h.scanForApiRouteInterception();
      assert.deepEqual(hits, [], `tests/e2e-real must not register page.route for /api/: ${hits.join('; ')}`);
      record.staticInterceptionHits = hits.length;
    });

    let obligationIds = null;
    let baselineCredit = null;
    let creditorChallengeCount = 0;

    await step('start-real-host-baseline-and-creditor-api-contract', async () => {
      host = await h.startPolicyHost(env);
      assert.equal(host.ready, true, 'real policy host ready');
      assert.ok(fs.existsSync(path.join(manifest.dataPath, 'store.postgres')), 'PostgreSQL activation marker missing');
      assert.ok(fs.existsSync(path.join(manifest.dataPath, 'KIMIA-FAKE-S13', 'journal.json')), 'synthetic FakeKimia journal missing');

      const initial = await obligations(host.baseUrl, tokens.owner);
      assert.equal(initial.length, 3, 'three seeded synthetic obligations for customer 12');
      assert.deepEqual(initial.map(item => item.openIrr).sort(), ['200000000', '300000000', '500000000']);
      assert.ok(initial.every(item => item.side === 'receivable' && item.status === 'open' && item.version === 1),
        'seeded obligations are open receivable obligations');
      obligationIds = {
        o500: initial.find(item => item.openIrr === '500000000').id,
        o300: initial.find(item => item.openIrr === '300000000').id,
        o200: initial.find(item => item.openIrr === '200000000').id
      };

      const item6 = await queueItem(host.baseUrl, tokens.owner, 6);
      assert.ok(item6, '1,200M synthetic receipt is in the real review queue');
      assert.equal(item6.amountIrr, GROSS6);
      assert.deepEqual(item6.match.reasons, ['OverShare'], '1,200M receipt is held OverShare');
      assert.equal(item6.match.paymentId, null, 'no claim before the split');
      assert.ok((item6.splits ?? []).length === 0, 'no split before the proposal');

      const before = await creditorView(host.baseUrl, tokens.owner, customerId);
      assert.equal(before.customer, '12', 'creditor balance read model is for customer 12');
      assert.equal(before.approvedTotalIrr, '0', 'no approved creditor balance initially');
      assert.deepEqual(before.balances, [], 'no creditor balance records initially');
      for (const forbidden of ['disposition', 'refund', 'netting', 'autoNet', 'creditCeiling', 'minimumCreditIrr'])
        assert.equal(Object.keys(before).includes(forbidden), false, `creditor-balance payload has no "${forbidden}" field`);

      baselineCredit = await creditSummary(host.baseUrl, tokens.owner, customerId);
      record.baseline = { obligations: obligationIds, credit: baselineCredit, item6Amount: item6.amountIrr };
    });

    await step('create-150m-obligation-via-real-trade-api', async () => {
      const created = await createObligation(OBLIGATION150, '860101', ids, tokens);
      const list = await obligations(host.baseUrl, tokens.owner);
      assert.equal(list.length, 4, 'four obligations for customer 12 after the real trade obligation');
      const totalOpen = list.filter(item => item.status === 'open').reduce((sum, item) => sum + BigInt(item.openIrr), 0n);
      assert.equal(totalOpen.toString(), '1150000000', 'open obligations total 1,150M (300M+500M+200M+150M)');
      assert.equal(created.obligation.openIrr, OBLIGATION150, 'new 150M obligation is open');
      record.createObligation = { tradeId: created.tradeId, obligationId: created.obligation.id, totalOpen: totalOpen.toString() };
    });

    let ownerPanel = null;
    let ownerCreditorResponses = null;

    await step('e2e-d06bu-1-owner-proposes-1150m-split-50m-surplus-and-approves-split', async () => {
      ownerPanel = await openTrackedPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(ownerPanel);
      const page = ownerPanel.page;
      ownerCreditorResponses = trackCreditorResponses(page);
      page.on('dialog', dialogHandler(ids.owner));
      await waitForLoginReady(ownerPanel, tokens.owner);
      await goTab(page, REVIEW_TAB);
      await openReceipt(page, 6);

      // Existing split UI path: claim + recheck → OverShare hold → split proposal form defaults.
      await page.getByRole('button', { name: 'برداشت فیش', exact: true }).click();
      const recheckButton = page.getByRole('button', { name: 'ثبت بررسی و اجرای مجدد کنترل‌ها', exact: true });
      await waitFor(() => recheckButton.isEnabled(), 'existing recheck control enabled after claim');
      await page.getByLabel('دلیل اجرای دوباره کنترل‌ها', { exact: true }).fill('بررسی فیش مازاد بر تعهدات D06BU');
      await recheckButton.click();
      const proposeButton = page.getByRole('button', { name: 'ثبت پیشنهاد تقسیم', exact: true });
      await proposeButton.waitFor();
      assert.equal(await page.locator('input[name="ordinaryIrr"]').inputValue(), ORDINARY6,
        'existing split ordinary defaults to the 1,150M open obligations');
      assert.equal(await page.locator('input[name="extraIrr"]').inputValue(), SURPLUS6,
        'existing split surplus defaults to the 50M overpayment remainder');
      await page.getByLabel('دلیل پیشنهاد تقسیم', { exact: true }).fill(PROPOSE_REASON);
      await proposeButton.click();
      const proposed = await waitFor(async () => {
        const item = await queueItem(host.baseUrl, tokens.owner, 6);
        return item && item.splits?.[0]?.status === 'split_proposed' && item.splits[0].creditorBalance == null ? item : null;
      }, 'over-total split proposed (no creditor balance before split approval)');
      assert.equal(proposed.splits[0].ordinaryIrr, ORDINARY6);
      assert.equal(proposed.splits[0].extraIrr, SURPLUS6);

      // The S-10 subpanel appears after the split block, with the empty state before approval.
      const creditorPanel = page.getByRole('region', { name: PANEL_LABEL, exact: true });
      await creditorPanel.waitFor();
      await waitFor(async () => normalize(await creditorPanel.innerText()).includes(EMPTY_TEXT),
        'creditor balance empty state rendered before split approval');
      assert.ok(normalize(await creditorPanel.innerText()).includes(NO_AUTO_NET), 'no-auto-net note rendered');
      await assertNoForbiddenControls(creditorPanel, 'creditor panel before approval');
      await assertNoDecisionForm(creditorPanel, 'owner before approval');

      // Existing Owner split approval control approves the split; the pending 50M creditor balance is created.
      const approveForm = page.locator('form').filter({ has: page.getByRole('button', { name: 'تأیید تقسیم', exact: true }) });
      await approveForm.getByLabel('دلیل تأیید تقسیم', { exact: true }).fill(SPLIT_APPROVE_REASON);
      await page.getByRole('button', { name: 'تأیید تقسیم', exact: true }).click();
      const approvedItem = await waitFor(async () => {
        const item = await queueItem(host.baseUrl, tokens.owner, 6);
        const split = item?.splits?.[0];
        return split && split.status === 'split_approved' && split.creditorBalance ? item : null;
      }, 'split approved with pending creditor balance visible in the real API');
      const split = approvedItem.splits[0];
      assert.equal(split.status, 'split_approved', 'existing split approval status preserved');
      assert.equal(split.ordinary.status, 'split_approved');
      assert.equal(split.surplus.status, 'split_approved');
      assert.equal(split.surplus.amountIrr, SURPLUS6, 'SurplusCase stays record-only 50M');
      assert.equal(split.creditorBalance.amountIrr, SURPLUS6, 'pending creditor balance is the exact 50M surplus');
      assert.equal(split.creditorBalance.status, 'pending');
      assert.equal(split.creditorBalance.version, 1);
      assert.equal(split.creditorBalance.createdBy, String(ids.owner), 'pending record created by the split approver');
      assert.equal(split.creditorBalance.operationKey, `surplus:${split.paymentId}:creditor`, 'idempotent operation key');
      assert.equal(split.creditorBalance.history.length, 1, 'pending audit event recorded');
      assert.equal(split.creditorBalance.history[0].action, 'pending');
      assert.equal(split.creditorBalance.history[0].status, 'pending');
      assert.equal(split.creditorBalance.history[0].amountIrr, SURPLUS6);

      const pendingView = await creditorView(host.baseUrl, tokens.owner, customerId);
      assert.equal(pendingView.approvedTotalIrr, '0', 'pending creditor balance is not counted as approved');
      assert.equal(pendingView.balances.length, 1);
      assert.equal(pendingView.balances[0].status, 'pending');
      assert.equal(pendingView.balances[0].amountIrr, SURPLUS6);

      // Owner review subpanel renders pending state, 50M surplus summary, audit timeline and role note.
      await waitFor(async () => {
        const text = normalize(await creditorPanel.innerText());
        return text.includes(PENDING_LABEL) && text.includes(irrText(SURPLUS6)) && text.includes(irrText(ORDINARY6));
      }, 'owner creditor panel refreshed from the real API');
      const panelText = normalize(await creditorPanel.innerText());
      for (const label of ['مبلغ کل پرداخت', 'سهم عادی / تعهدات تسویه‌شده', 'مبلغ مازاد', 'ماندهٔ طلبکار مشتری',
        PENDING_LABEL, READ_ONLY_NOTE, 'ثبت ماندهٔ در انتظار تأیید حسابدار'])
        assert.ok(panelText.includes(label), `owner creditor panel renders "${label}"`);
      assert.ok(panelText.includes(`surplus:${split.paymentId}:creditor`), 'operation key rendered');
      assert.ok(panelText.includes(split.paymentId), 'payment id rendered');
      await assertNoDecisionForm(creditorPanel, 'owner after approval');
      await assertNoForbiddenControls(creditorPanel, 'owner creditor panel');
      record.e2e1_pending = { paymentId: split.paymentId, creditorStatus: split.creditorBalance.status,
        amountIrr: split.creditorBalance.amountIrr, ordinaryIrr: split.ordinaryIrr, extraIrr: split.extraIrr };

      // Existing split UI contract in the same detail block remains rendered.
      const splitBlock = page.locator('.entryform').filter({ has: creditorPanel }).first();
      const splitText = normalize(await splitBlock.innerText());
      assert.ok(splitText.includes('تقسیم تأیید شده'), 'existing split status label preserved');
      assert.ok(splitText.includes('بخش') && splitText.includes('مبلغ (ریال)') && splitText.includes('وضعیت'),
        'existing split table headers preserved');
      assert.ok(splitText.includes(irrText(ORDINARY6)) && splitText.includes(irrText(SURPLUS6)),
        'existing split ordinary/surplus row amounts preserved');
      assert.equal(await page.getByRole('button', { name: 'تأیید تقسیم', exact: true }).count(), 0,
        'existing split approval control removed after approval');

      // Existing posting flow applies the ordinary 1,150M shares once over the four obligations (worker).
      const posted = await waitFor(async () => {
        const item = await queueItem(host.baseUrl, tokens.owner, 6);
        return item && item.postings?.some(posting => posting.state === 'verified') &&
          Array.isArray(item.shares) && item.shares.every(share => share.status === 'applied') ? item : null;
      }, 'existing mock posting verified and applied 1,150M ordinary shares once', 45000);
      assert.equal(posted.postings[0].amountIrr, ORDINARY6, 'only the ordinary portion is posted (no surplus posting)');
      assert.equal(posted.shares.length, 4, 'four Q-22 obligation shares (500/300/200/150)');
      assert.deepEqual(posted.shares.map(share => [share.order, share.shareIrr]),
        [[1, '500000000'], [2, '300000000'], [3, '200000000'], [4, '150000000']],
        'Q-22 closest-amount order across the four obligations');
      const afterPosting = await obligations(host.baseUrl, tokens.owner);
      assert.ok(afterPosting.every(item => item.openIrr === '0' && item.version === 2),
        'each obligation row preserved and reduced once by the existing posting');
      record.e2e1_posting = { postingAmount: posted.postings[0].amountIrr, shares: posted.shares.length };
    });

    let accountantPanel = null;
    let accountantCreditorResponses = null;

    await step('e2e-d06bu-1-accountant-ui-preview-and-approve-50m', async () => {
      accountantPanel = await openTrackedPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(accountantPanel);
      const page = accountantPanel.page;
      accountantCreditorResponses = trackCreditorResponses(page);
      page.on('dialog', dialogHandler(ids.accountant));
      await waitForLoginReady(accountantPanel, tokens.accountant);
      assert.equal(await page.locator('.rail-nav .rail-link').filter({ hasText: REVIEW_TAB }).count(), 0,
        'Accountant shell keeps no review queue screen (existing contract preserved)');
      assert.equal(await page.locator('.rail-nav .rail-link').filter({ hasText: CREDITOR_TAB }).count(), 1,
        'Accountant shell exposes the S-10 creditor balance screen');
      await goTab(page, CREDITOR_TAB);
      const screen = page.getByRole('region', { name: PANEL_LABEL, exact: true });
      await screen.waitFor();
      await screen.getByLabel('شناسهٔ مشتری', { exact: true }).fill(customerId);
      await screen.getByRole('button', { name: 'بارخوانی ماندهٔ طلبکار', exact: true }).click();
      await waitFor(() => countApi(accountantPanel, 'GET', `/api/customers/${customerId}/creditor-balance`, 200) > 0,
        'real Accountant GET creditor-balance 200');
      const recordLocator = screen.locator('.creditor-balance-record').filter({ hasText: PENDING_LABEL }).first();
      await recordLocator.waitFor();
      const beforeText = normalize(await recordLocator.innerText());
      assert.ok(beforeText.includes(irrText(SURPLUS6)), 'Accountant sees the 50M pending creditor balance');
      assert.ok(normalize(await screen.innerText()).includes('مجموع ماندهٔ تأییدشده: ' + irrText('0')), 'approved total is 0 before the decision');
      assert.ok(beforeText.includes(`surplus:${record.e2e1_pending.paymentId}:creditor`), 'operation key shown to Accountant');
      await assertNoForbiddenControls(recordLocator, 'accountant creditor screen');
      assert.equal(await recordLocator.locator('textarea[name="reason"]').count(), 1, 'Accountant reason/note textarea rendered');
      assert.equal(await recordLocator.getByRole('button', { name: 'پیش‌نمایش', exact: true }).count(), 1);
      assert.equal(await recordLocator.getByRole('button', { name: 'ثبت با تأیید حسابدار', exact: true }).count(), 1);
      assert.equal(await recordLocator.getByRole('button', { name: 'رد با دلیل', exact: true }).count(), 1);

      await recordLocator.locator('textarea[name="reason"]').fill(APPROVE_REASON);
      await recordLocator.getByRole('button', { name: 'پیش‌نمایش', exact: true }).click();
      const preview = recordLocator.locator('.creditor-balance-preview');
      await preview.waitFor();
      await waitFor(async () => normalize(await preview.innerText()).includes('تأیید ماندهٔ طلبکار مشتری'),
        'preview renders the approve decision');
      const previewText = normalize(await preview.innerText());
      assert.ok(previewText.includes('وضعیت بعدی: ' + APPROVED_LABEL), 'preview shows the next status approved');
      assert.ok(previewText.includes(irrText(SURPLUS6)), 'preview shows the exact 50M amount');
      assert.ok(previewText.includes(`surplus:${record.e2e1_pending.paymentId}:creditor`), 'preview shows the operation key');
      assert.ok(previewText.includes(APPROVE_REASON), 'preview shows the accountant reason/note');
      const previews = accountantCreditorResponses.filter(entry => entry.path.endsWith('/preview') && entry.status === 200);
      assert.ok(previews.length >= 1, 'real preview request 200 reached the API');
      assert.equal(accountantCreditorResponses.filter(entry => entry.path.endsWith('/confirm')).length, 0,
        'preview is read-only and issues no confirm');

      const dialogsBefore = dialogs.length;
      await recordLocator.getByRole('button', { name: 'ثبت با تأیید حسابدار', exact: true }).click();
      await waitFor(async () => normalize(await screen.innerText()).includes(APPROVED_NOTICE),
        'Accountant approval success notice rendered', 45000);
      const used = dialogs.slice(dialogsBefore).filter(entry => entry.type === 'prompt' && !entry.retryPrompt);
      assert.ok(used.length >= 1, 'existing real independent approval prompt was shown to the Accountant');
      assert.ok(used.every(entry => entry.controlOk && entry.actorId === ids.accountant),
        'Accountant private /approve confirmed through the synthetic Telegram transport');
      const confirms = accountantCreditorResponses.filter(entry => entry.path.endsWith('/confirm'));
      assert.ok(confirms.some(entry => entry.status === 403 && entry.body?.approvalRequired === true),
        'confirm used the existing real independent approval challenge');
      assert.ok(confirms.some(entry => entry.status === 200), 'confirm retry with the approval header returned 200');

      // Approved state, reason and audit/history rendered from the real API/PG.
      await waitFor(async () => {
        const text = normalize(await screen.innerText());
        return text.includes(APPROVED_LABEL) && text.includes(APPROVE_REASON) && text.includes('تأیید حسابدار');
      }, 'Accountant screen refreshed with approved state, reason and approval audit');
      const afterText = normalize(await recordLocator.innerText());
      assert.ok(normalize(await screen.innerText()).includes('مجموع ماندهٔ تأییدشده: ' + irrText(SURPLUS6)), 'approved total is 50M');
      assert.ok(afterText.includes('دلیل/توضیح') && afterText.includes(APPROVE_REASON), 'approval reason shown');
      assert.ok(afterText.includes('تصمیم‌گیرنده (حسابدار)') && afterText.includes(String(ids.accountant)),
        'deciding Accountant shown');
      const timeline = recordLocator.locator('.creditor-balance-timeline li');
      assert.equal(await timeline.count(), 2, 'audit timeline shows pending then approve');
      const timelineText = normalize(await recordLocator.locator('.creditor-balance-timeline').innerText());
      assert.ok(timelineText.includes('ثبت ماندهٔ در انتظار تأیید حسابدار') && timelineText.includes('تأیید حسابدار'),
        'timeline renders pending and approve events');
      assert.ok(timelineText.includes(`عامل ${ids.owner}`) && timelineText.includes(`عامل ${ids.accountant}`),
        'timeline renders the actors');
      await assertNoDecisionForm(recordLocator, 'Accountant after approval');

      const approved = await creditorView(host.baseUrl, tokens.accountant, customerId);
      assert.equal(approved.approvedTotalIrr, SURPLUS6, 'approved creditor total is the exact 50M');
      assert.equal(approved.balances.length, 1);
      const balance = approved.balances[0];
      assert.equal(balance.status, 'approved');
      assert.equal(balance.version, 2);
      assert.equal(balance.amountIrr, SURPLUS6);
      assert.equal(balance.approvedBy, String(ids.accountant));
      assert.ok(Date.parse(balance.approvedAt) > 0, 'approvedAt recorded');
      assert.equal(balance.reason, APPROVE_REASON);
      assert.deepEqual(balance.history.map(event => [event.action, event.status]),
        [['pending', 'pending'], ['approve', 'approved']], 'API audit history is pending → approve');
      assert.equal(balance.history[1].actor, String(ids.accountant));
      const queueAfter = await queueItem(host.baseUrl, tokens.owner, 6);
      assert.equal(queueAfter.splits[0].creditorBalance.status, 'approved', 'review item read model reflects approval');
      assert.equal(queueAfter.splits[0].creditorBalance.approvedBy, String(ids.accountant));
      record.e2e1 = {
        paymentId: balance.paymentId, amountIrr: balance.amountIrr, status: balance.status,
        approvedTotalIrr: approved.approvedTotalIrr, approvedBy: balance.approvedBy, reason: balance.reason,
        history: balance.history.map(event => `${event.action}:${event.status}:${event.actor}`),
        approvalChallenges: creditorChallengeCount
      };
    });

    let obligation50Id = null;

    await step('e2e-d06bu-2-no-disposition-refund-netting-ceiling', async () => {
      const paymentId = record.e2e1.paymentId;
      // Credit ceiling/version/history unchanged by the creditor balance (Q-10).
      const creditAfter = await creditSummary(host.baseUrl, tokens.owner, customerId);
      assert.deepEqual(creditAfter, baselineCredit, 'credit ceiling/version/history unchanged before/after the creditor balance');
      const approveCeiling = await h.apiRequest(host.baseUrl, `/api/customers/${customerId}/credit-ceiling/preview`, {
        token: tokens.accountant, body: { amountIrr: 1, expectedVersion: 0, reason: 'probe' }
      });
      assert.equal(approveCeiling.status, 403, 'Accountant cannot edit the credit ceiling (403)');

      // No disposition/refund/netting execution route exists or is callable.
      for (const suffix of DISPOSITION_SUFFIXES) {
        for (const [method, token, body] of [['GET', tokens.owner, undefined], ['POST', tokens.accountant, {}]]) {
          const splitRoute = await h.apiRequest(host.baseUrl,
            `/api/payment-splits/${paymentId}/creditor-balance/${suffix}`, { token, method, body });
          assert.ok([404, 405].includes(splitRoute.status),
            `no /creditor-balance/${suffix} route (${method} ${splitRoute.status})`);
          const customerRoute = await h.apiRequest(host.baseUrl,
            `/api/customers/${customerId}/creditor-balance/${suffix}`, { token, method, body });
          assert.ok([404, 405].includes(customerRoute.status),
            `no customer /creditor-balance/${suffix} route (${method} ${customerRoute.status})`);
        }
      }
      const splitView = await h.apiRequest(host.baseUrl, `/api/payment-splits/${paymentId}`, { token: tokens.owner });
      assert.equal(splitView.status, 200, 'existing split view readable');
      assert.equal(splitView.json.surplus.status, 'split_approved', 'SurplusCase stays record-only');
      assert.equal(splitView.json.surplus.amountIrr, SURPLUS6);
      const splitKeys = Object.keys(splitView.json);
      for (const forbidden of ['disposition', 'refund', 'netting', 'autoNet', 'ceiling', 'minimumCreditIrr'])
        assert.equal(splitKeys.includes(forbidden), false, `split view has no "${forbidden}" field`);
      assert.equal(Object.keys(splitView.json.creditorBalance).includes('disposition'), false,
        'creditor balance read model has no disposition field');

      // Q-10: the approved 50M creditor balance is never auto-offset against a new obligation.
      const created = await createObligation(OBLIGATION50, '860102', ids, tokens);
      obligation50Id = created.obligation.id;
      const withNew = await obligations(host.baseUrl, tokens.owner);
      assert.equal(withNew.length, 5, 'five obligations after the new 50M obligation');
      const newObligation = withNew.find(item => item.id === obligation50Id);
      assert.equal(newObligation.openIrr, OBLIGATION50, 'new 50M obligation is not auto-netted against the creditor balance');
      assert.equal(newObligation.version, 1, 'new obligation row untouched (no auto-offset)');
      assert.equal(newObligation.originalIrr, OBLIGATION50);
      const stillApproved = await creditorView(host.baseUrl, tokens.owner, customerId);
      assert.equal(stillApproved.approvedTotalIrr, SURPLUS6, 'approved creditor balance remains separate (no auto-apply)');
      assert.equal(stillApproved.balances.length, 1);
      record.e2e2 = { creditUnchanged: true, dispositionRoutesAbsent: DISPOSITION_SUFFIXES.length,
        newObligationOpen: newObligation.openIrr, approvedTotalIrr: stillApproved.approvedTotalIrr };
    });

    await step('e2e-d06bu-3-second-overpayment-rejected-with-reason-audit-history', async () => {
      const ownerPage = ownerPanel.page;
      await ownerPage.getByRole('button', { name: `فیش ${faNumber.format(5)}`, exact: true }).click();
      await ownerPage.locator('.entryform').filter({ hasText: `فیش ${faNumber.format(5)}` }).first().waitFor();
      await ownerPage.getByRole('button', { name: 'برداشت فیش', exact: true }).click();
      const recheckButton = ownerPage.getByRole('button', { name: 'ثبت بررسی و اجرای مجدد کنترل‌ها', exact: true });
      await waitFor(() => recheckButton.isEnabled(), 'item 5 claim active');
      await ownerPage.getByLabel('دلیل اجرای دوباره کنترل‌ها', { exact: true }).fill('بررسی فیش مازاد ۶۰۰ میلیونی D06BU');
      await recheckButton.click();
      const proposeButton = ownerPage.getByRole('button', { name: 'ثبت پیشنهاد تقسیم', exact: true });
      await proposeButton.waitFor();
      assert.equal(await ownerPage.locator('input[name="ordinaryIrr"]').inputValue(), ORDINARY5,
        'existing split ordinary defaults to the 50M open obligation');
      assert.equal(await ownerPage.locator('input[name="extraIrr"]').inputValue(), SURPLUS5,
        'existing split surplus defaults to the 550M overpayment remainder');
      await ownerPage.getByLabel('دلیل پیشنهاد تقسیم', { exact: true }).fill(PROPOSE_REASON);
      await proposeButton.click();
      await waitFor(async () => {
        const item = await queueItem(host.baseUrl, tokens.owner, 5);
        return item && item.splits?.[0]?.status === 'split_proposed' ? item : null;
      }, 'second over-total split proposed');
      const approveForm = ownerPage.locator('form').filter({ has: ownerPage.getByRole('button', { name: 'تأیید تقسیم', exact: true }) });
      await approveForm.getByLabel('دلیل تأیید تقسیم', { exact: true }).fill(SPLIT_APPROVE_REASON);
      await ownerPage.getByRole('button', { name: 'تأیید تقسیم', exact: true }).click();
      const pendingItem = await waitFor(async () => {
        const item = await queueItem(host.baseUrl, tokens.owner, 5);
        const split = item?.splits?.[0];
        return split && split.status === 'split_approved' && split.creditorBalance?.status === 'pending' &&
          split.creditorBalance.amountIrr === SURPLUS5 ? item : null;
      }, 'second split approved with pending 550M creditor balance');
      const secondPaymentId = pendingItem.splits[0].paymentId;

      const ownerCreditorPanel = ownerPage.getByRole('region', { name: PANEL_LABEL, exact: true });
      await ownerCreditorPanel.waitFor();
      await waitFor(async () => normalize(await ownerCreditorPanel.innerText()).includes(irrText(SURPLUS5)),
        'owner panel shows pending 550M creditor balance');
      await assertNoDecisionForm(ownerCreditorPanel, 'owner second payment');

      // Accountant rejects with a required reason through the real UI + independent approval.
      const accountantPage = accountantPanel.page;
      const screen = accountantPage.getByRole('region', { name: PANEL_LABEL, exact: true });
      await screen.getByRole('button', { name: 'بارخوانی ماندهٔ طلبکار', exact: true }).click();
      const pendingRecord = screen.locator('.creditor-balance-record').filter({ hasText: PENDING_LABEL })
        .filter({ hasText: irrText(SURPLUS5) }).first();
      await pendingRecord.waitFor();
      // Reject without a reason is blocked client-side and never calls the API.
      const confirmBefore = accountantCreditorResponses.filter(entry => entry.path.endsWith('/confirm')).length;
      await pendingRecord.getByRole('button', { name: 'رد با دلیل', exact: true }).click();
      await waitFor(async () => normalize(await pendingRecord.innerText()).includes('دلیل رد ماندهٔ طلبکار الزامی است.'),
        'reject without reason validation rendered');
      assert.equal(accountantCreditorResponses.filter(entry => entry.path.endsWith('/confirm')).length, confirmBefore,
        'reject without reason sends no confirm request');
      await pendingRecord.locator('textarea[name="reason"]').fill(REJECT_REASON);
      const dialogsBefore = dialogs.length;
      await pendingRecord.getByRole('button', { name: 'رد با دلیل', exact: true }).click();
      await waitFor(async () => normalize(await screen.innerText()).includes(REJECTED_NOTICE),
        'Accountant rejection success notice rendered', 45000);
      const used = dialogs.slice(dialogsBefore).filter(entry => entry.type === 'prompt' && !entry.retryPrompt);
      assert.ok(used.length >= 1 && used.every(entry => entry.controlOk && entry.actorId === ids.accountant),
        'rejection confirmed through the existing real independent Telegram approval');
      await waitFor(async () => {
        const text = normalize(await pendingRecord.innerText());
        return text.includes(REJECTED_LABEL) && text.includes(REJECT_REASON) && text.includes('دلیل رد');
      }, 'rejected status, reason and audit refreshed from the real API');
      const rejectedText = normalize(await pendingRecord.innerText());
      assert.ok(rejectedText.includes(irrText(SURPLUS5)), 'rejected record preserves the 550M pending amount');
      assert.ok(rejectedText.includes(String(ids.accountant)), 'deciding Accountant shown for the rejection');
      assert.equal(await pendingRecord.locator('.creditor-balance-timeline li').count(), 2,
        'rejection audit timeline shows pending then reject');
      const rejectTimeline = normalize(await pendingRecord.locator('.creditor-balance-timeline').innerText());
      assert.ok(rejectTimeline.includes('رد حسابدار با دلیل'), 'reject audit event rendered');
      await assertNoDecisionForm(pendingRecord, 'Accountant after rejection');

      const rejectedView = await creditorView(host.baseUrl, tokens.accountant, customerId);
      assert.equal(rejectedView.approvedTotalIrr, SURPLUS6,
        'rejected 550M is not credited; approved total stays the 50M approved record');
      assert.equal(rejectedView.balances.length, 2, 'one approved and one rejected record retained');
      const rejected = rejectedView.balances.find(balance => balance.paymentId === secondPaymentId);
      assert.equal(rejected.status, 'rejected');
      assert.equal(rejected.version, 2);
      assert.equal(rejected.amountIrr, SURPLUS5, 'rejected record keeps the pending amount as review flag');
      assert.equal(rejected.reason, REJECT_REASON);
      assert.equal(rejected.approvedBy, String(ids.accountant));
      assert.deepEqual(rejected.history.map(event => [event.action, event.status]),
        [['pending', 'pending'], ['reject', 'rejected']], 'rejection history pending → reject');
      const approvedStill = rejectedView.balances.find(balance => balance.paymentId === record.e2e1.paymentId);
      assert.equal(approvedStill.status, 'approved');

      const ownerQueue5 = await queueItem(host.baseUrl, tokens.owner, 5);
      assert.equal(ownerQueue5.splits[0].creditorBalance.status, 'rejected');
      assert.equal(ownerQueue5.splits[0].creditorBalance.reason, REJECT_REASON);
      await waitFor(async () => {
        const text = normalize(await ownerCreditorPanel.innerText());
        return text.includes(REJECTED_LABEL) && text.includes(REJECT_REASON);
      }, 'owner review subpanel shows rejected status with the reason');
      const ownerRejectedText = normalize(await ownerCreditorPanel.innerText());
      assert.ok(ownerRejectedText.includes('دلیل رد'), 'rejected reason label rendered for the reviewer');
      assert.ok(ownerRejectedText.includes('رد حسابدار با دلیل'), 'rejection audit rendered for the reviewer');
      record.e2e3 = { paymentId: secondPaymentId, status: rejected.status, reason: rejected.reason,
        approvedTotalIrr: rejectedView.approvedTotalIrr,
        history: rejected.history.map(event => `${event.action}:${event.status}:${event.actor}`) };
    });

    await step('e2e-d06bu-4-unauthorized-hidden-server-403-existing-split-dark-mobile-clean', async () => {
      const paymentId = record.e2e1.paymentId;
      const forbiddenPayload = { amountIrr: Number(SURPLUS6), expectedVersion: 1, reason: 'probe' };
      for (const [role, token] of [['owner', tokens.owner], ['operator', tokens.operator],
        ['manager', tokens.manager], ['support', tokens.support]]) {
        for (const action of ['preview', 'confirm']) {
          const response = await h.apiRequest(host.baseUrl, `/api/payment-splits/${paymentId}/creditor-balance/${action}`, {
            token, body: forbiddenPayload
          });
          assert.equal(response.status, 403, `${role} ${action} denied with 403 (${response.status})`);
        }
      }
      const anonymous = await h.apiRequest(host.baseUrl, `/api/payment-splits/${paymentId}/creditor-balance/preview`, {
        body: forbiddenPayload
      });
      assert.equal(anonymous.status, 401, 'anonymous preview denied with 401');
      const wrong = await h.apiRequest(host.baseUrl, `/api/payment-splits/${paymentId}/creditor-balance/confirm`, {
        token: 'z'.repeat(64), body: forbiddenPayload
      });
      assert.equal(wrong.status, 401, 'wrong access key denied with 401');
      const supportRead = await h.apiRequest(host.baseUrl, `/api/customers/${customerId}/creditor-balance`, { token: tokens.support });
      assert.equal(supportRead.status, 403, 'Support creditor-balance read denied with 403');
      const anaRead = await h.apiRequest(host.baseUrl, `/api/customers/${customerId}/creditor-balance`, {});
      assert.equal(anaRead.status, 401, 'anonymous creditor-balance read denied with 401');

      // Owner panel: decision controls hidden, existing split/shares/non-collection UI preserved.
      const ownerPage = ownerPanel.page;
      await ownerPage.getByRole('button', { name: `فیش ${faNumber.format(6)}`, exact: true }).click();
      const ownerRegion = ownerPage.getByRole('region', { name: PANEL_LABEL, exact: true });
      await ownerRegion.waitFor();
      await waitFor(async () => normalize(await ownerRegion.innerText()).includes(APPROVED_LABEL),
        'owner panel shows the approved state from the real API');
      const ownerRegionText = normalize(await ownerRegion.innerText());
      assert.ok(ownerRegionText.includes(APPROVE_REASON), 'owner sees the Accountant approval reason');
      assert.ok(ownerRegionText.includes(READ_ONLY_NOTE), 'owner sees the Accountant-only note');
      assert.ok(ownerRegionText.includes('تأیید حسابدار'), 'owner sees the approval audit event');
      await assertNoDecisionForm(ownerRegion, 'owner');
      const ownerSplitText = normalize(await ownerPage.locator('.entryform').filter({ has: ownerRegion }).first().innerText());
      assert.ok(ownerSplitText.includes('سهم‌های چندتعهدی فیش'), 'existing shares panel preserved next to S-10');
      assert.ok(ownerSplitText.includes('تقسیم تأیید شده'), 'existing split status preserved');
      assert.equal(await ownerPage.locator('.rail-nav .rail-link').filter({ hasText: CREDITOR_TAB }).count(), 0,
        'Owner shell has no Accountant-only creditor screen tab');
      const verifiedChallenges = await verifyAndFilterChallenges();
      creditorChallengeCount = verifiedChallenges;
      cleanPanel(ownerPanel);

      // Operator: review queue read-only view of the same record, no Accountant form, no creditor tab.
      const operatorPanel = await openTrackedPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(operatorPanel);
      await waitForLoginReady(operatorPanel, tokens.operator);
      assert.equal(await operatorPanel.page.locator('.rail-nav .rail-link').filter({ hasText: CREDITOR_TAB }).count(), 0,
        'Operator shell has no Accountant-only creditor screen tab');
      await goTab(operatorPanel.page, REVIEW_TAB);
      await openReceipt(operatorPanel.page, 6);
      const operatorRegion = operatorPanel.page.getByRole('region', { name: PANEL_LABEL, exact: true });
      await operatorRegion.waitFor();
      await waitFor(async () => normalize(await operatorRegion.innerText()).includes(APPROVED_LABEL),
        'Operator sees the approved creditor balance');
      assert.ok(normalize(await operatorRegion.innerText()).includes(READ_ONLY_NOTE), 'Operator sees the Accountant-only note');
      await assertNoDecisionForm(operatorRegion, 'operator');
      cleanPanel(operatorPanel);
      await operatorPanel.context.close();

      // Manager: plain dashboard shell, no review queue / creditor screen and no creditor region.
      const managerPanel = await openTrackedPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(managerPanel);
      await managerPanel.page.goto(env.baseUrl + '/');
      await h.waitForLogin(managerPanel.page);
      await h.login(managerPanel.page, tokens.manager);
      await managerPanel.page.getByRole('heading', { name: 'داشبورد تسویه', level: 2, exact: true }).waitFor();
      assert.equal(await managerPanel.page.locator('.rail-shell').count(), 0, 'Manager keeps the plain shell');
      assert.equal(await managerPanel.page.getByRole('region', { name: PANEL_LABEL, exact: true }).count(), 0,
        'Manager has no creditor balance panel');
      assert.equal(countApi(managerPanel, 'GET', '/api/review/queue'), 0, 'Manager never calls the review queue');
      cleanPanel(managerPanel);
      await managerPanel.context.close();

      // Support: non-access login state, no creditor screen/panel.
      const supportPanel = await openTrackedPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(supportPanel);
      await supportPanel.page.goto(env.baseUrl + '/');
      await h.waitForLogin(supportPanel.page);
      await h.login(supportPanel.page, tokens.support);
      await supportPanel.page.locator('.access-card').waitFor();
      assert.equal(await supportPanel.page.getByRole('region', { name: PANEL_LABEL, exact: true }).count(), 0,
        'Support has no creditor balance panel');
      cleanPanel(supportPanel);
      await supportPanel.context.close();

      // Existing split UI contracts (fixture msg 6): existing split table/labels still rendered.
      const existingPanel = await openTrackedPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(existingPanel);
      await waitForLoginReady(existingPanel, tokens.operator);
      await goTab(existingPanel.page, REVIEW_TAB);
      await openReceipt(existingPanel.page, 6);
      const existingDetail = existingPanel.page.locator('.entryform').filter({ hasText: 'ثبت مالی ماک' }).first();
      await existingDetail.waitFor();
      const detailText = normalize(await existingDetail.innerText());
      for (const label of ['تقسیم تأیید شده', 'بخش', 'مبلغ (ریال)', 'مرجع', 'وضعیت', 'عادی', 'مازاد',
        irrText(ORDINARY6), irrText(SURPLUS6)])
        assert.ok(detailText.includes(label), `existing split UI contract "${label}" preserved`);
      await assertNoForbiddenControls(existingPanel.page.getByRole('region', { name: PANEL_LABEL, exact: true }), 'existing review detail creditor panel');
      assert.equal(await existingPanel.page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true,
        'no horizontal overflow on desktop detail');
      assert.equal(await existingPanel.page.evaluate(() => getComputedStyle(document.body).direction), 'rtl',
        'RTL direction preserved');
      cleanPanel(existingPanel);
      await existingPanel.context.close();

      // Dark theme desktop: creditor panel visible, auditable, no overflow, RTL.
      const dark = await openTrackedPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'dark' });
      panels.push(dark);
      await waitForLoginReady(dark, tokens.owner);
      await goTab(dark.page, REVIEW_TAB);
      await openReceipt(dark.page, 6);
      const darkRegion = dark.page.getByRole('region', { name: PANEL_LABEL, exact: true });
      await darkRegion.waitFor();
      await waitFor(async () => normalize(await darkRegion.innerText()).includes(APPROVED_LABEL), 'dark panel shows approved state');
      assert.equal(await dark.page.evaluate(() => matchMedia('(prefers-color-scheme: dark)').matches), true, 'dark scheme active');
      assert.equal(await dark.page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true,
        'no horizontal overflow in dark desktop');
      assert.equal(await darkRegion.isVisible(), true, 'dark creditor panel visible');
      assert.ok(normalize(await darkRegion.innerText()).includes(irrText(SURPLUS6)), 'dark panel renders the 50M balance');
      cleanPanel(dark);
      await dark.context.close();

      // Mobile 390px: owner review subpanel single column, no overflow, no console errors.
      const mobile = await openTrackedPanel(browser, env.baseUrl, { width: 390, height: 844, colorScheme: 'light' });
      panels.push(mobile);
      const mobilePage = mobile.page;
      await mobilePage.goto(env.baseUrl + '/');
      await h.waitForLogin(mobilePage);
      await h.login(mobilePage, tokens.owner);
      await mobilePage.locator('.nav-burger').click();
      await mobilePage.locator('.rail').waitFor({ state: 'visible' });
      await goTab(mobilePage, REVIEW_TAB);
      await waitFor(async () => (await mobilePage.locator('.rail-open').count()) === 0, 'mobile drawer closes after nav');
      await openReceipt(mobilePage, 6);
      const mobileRegion = mobilePage.getByRole('region', { name: PANEL_LABEL, exact: true });
      await mobileRegion.waitFor();
      await waitFor(async () => normalize(await mobileRegion.innerText()).includes(APPROVED_LABEL), 'mobile panel shows approved state');
      const overflow = await mobilePage.evaluate(() => ({
        ok: document.documentElement.scrollWidth <= window.innerWidth,
        sw: document.documentElement.scrollWidth, iw: window.innerWidth
      }));
      assert.equal(overflow.ok, true, `no horizontal overflow on mobile (${overflow.sw} > ${overflow.iw})`);
      assert.equal(await mobileRegion.isVisible(), true, 'mobile creditor panel visible');
      assert.ok(normalize(await mobileRegion.innerText()).includes(irrText(SURPLUS6)), 'mobile panel renders the 50M balance');
      assert.equal(await mobilePage.evaluate(() => getComputedStyle(document.body).direction), 'rtl', 'mobile RTL preserved');
      cleanPanel(mobile);
      await mobile.context.close();

      // Mobile Accountant screen at 390px: pending/rejected record readable, no overflow.
      const mobileAccountant = await openTrackedPanel(browser, env.baseUrl, { width: 390, height: 844, colorScheme: 'dark' });
      panels.push(mobileAccountant);
      const maPage = mobileAccountant.page;
      await maPage.goto(env.baseUrl + '/');
      await h.waitForLogin(maPage);
      await h.login(maPage, tokens.accountant);
      await maPage.locator('.nav-burger').click();
      await maPage.locator('.rail').waitFor({ state: 'visible' });
      await goTab(maPage, CREDITOR_TAB);
      const maScreen = maPage.getByRole('region', { name: PANEL_LABEL, exact: true });
      await maScreen.waitFor();
      await maScreen.getByLabel('شناسهٔ مشتری', { exact: true }).fill(customerId);
      await maScreen.getByRole('button', { name: 'بارخوانی ماندهٔ طلبکار', exact: true }).click();
      await waitFor(async () => normalize(await maScreen.innerText()).includes(REJECTED_LABEL), 'mobile Accountant screen shows rejected record');
      assert.equal(await maPage.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true,
        'no horizontal overflow on Accountant mobile screen');
      assert.ok(normalize(await maScreen.innerText()).includes(REJECT_REASON), 'mobile Accountant screen shows the rejection reason');
      cleanPanel(mobileAccountant);
      await mobileAccountant.context.close();

      // The Accountant approval panel remains clean after all confirm challenges were verified.
      cleanPanel(accountantPanel);

      record.e2e4 = {
        unauthorized403: true, anonymous401: true, support403: true, hiddenControlsOwnerOperator: true,
        existingSplitContracts: true, dark: true, mobile: true, overflow: false, rtl: true,
        accountantRejections: dialectCount(dialogs, ids.accountant)
      };
    });

    function dialectCount(list, actorId) {
      return list.filter(entry => entry.actorId === actorId && entry.controlOk && !entry.retryPrompt).length;
    }

    record.dialogs = dialogs;
    for (const entry of results) record.steps.push(entry);
    const reportFile = h.writeReport(NAME, record);
    console.log(`REPORT ${reportFile}`);
    console.log(`${results.length}/${results.length} steps passed`);
  } catch (error) {
    console.error(error.stack || error.message);
    try { if (ownerPanel) console.error('owner API tail: ' + JSON.stringify(ownerPanel.api.slice(-15))); } catch { /* ignore */ }
    try { if (accountantPanel) console.error('accountant API tail: ' + JSON.stringify(accountantPanel.api.slice(-15))); } catch { /* ignore */ }
    process.exitCode = 1;
  } finally {
    try { if (browser) await browser.close(); } catch { /* ignore */ }
    try { if (host) await host.stop(); } catch (error) { console.error(`host stop failed: ${error.message}`); }
    try { if (env) await env.cleanup(); } catch (error) { console.error(`cleanup failed: ${error.message}`); }
  }
})();
