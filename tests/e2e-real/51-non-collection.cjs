'use strict';
// D06AU — S-09 (Q-17 approved 2026-12-24; Q-09 approved 2026-12-25): Operator non-collection
// report/reconciliation UI. L3-real: real Chromium → real compiled panel (loopback relay in front
// of the real Program/API host) → disposable PostgreSQL. No /api/** interception (zero page.route).
// No real Telegram/Kimia/bank/customer traffic: synthetic D06AU fixture only (two verified
// postings: one on-time anchor day = fixture Tehran today, one late anchor day = previous Tehran
// day). The relay replaces only the outbound Telegram transport so the existing Operator-only
// independent approval (private /approve) can complete.
//
// E2E-D06AU-1 Operator reports non-collection via real UI→API→PG and the existing correction is
//             queued once (single correction entry, no second financial effect).
// E2E-D06AU-2 role-aware controls and audit/history rendered (Operator report form; Owner read-only
//             without report button; Accountant read API, no report form; audit timeline).
// E2E-D06AU-3 unauthorized 403/hidden controls (Manager/Support 403 + no review screen; anonymous/
//             wrong key 401; no positive collection confirmation or objection-period controls).
// E2E-D06AU-4 late report shows LateFlag/reconciliation review and no auto-correction.
// E2E-D06AU-5 existing payment screens preserved and dark/mobile/no overflow/no console errors.
//
// Run with a disposable PostgreSQL server:
//   GOLDSETTLE_TEST_PG=<disposable> NODE_PATH=<playwright folder> \
//   CHROMIUM_PATH=<chrome/chromium> node tests/e2e-real/51-non-collection.cjs
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const h = require('./lib/harness.cjs');

// Fixture variant used by this script (off by default; other fixtures unchanged).
process.env.GOLDSETTLE_REAL_E2E_D06AU = '1';
process.env.GOLDSETTLE_REAL_E2E_SUPPORT = '1';
process.env.GOLDSETTLE_REAL_E2E_ACCOUNTANT = '1';

const NAME = '51-non-collection';
const REVIEW_TAB = 'صف بررسی فیش';
const PANEL_LABEL = 'گزارش عدم وصول و هم‌ترازی';
const REPORT_BUTTON = 'گزارش عدم وصول';
const CONFIRM_BUTTON = 'تأیید و ثبت گزارش عدم وصول';
const SUCCESS = 'گزارش عدم وصول ثبت شد؛ اصلاح حسابداری طبق سازوکار موجود در صف قرار گرفت و اثر مالی دوباره اعمال نشد.';
const LATE = 'گزارش دیرهنگام ثبت شد و برای بررسی هم‌ترازی علامت‌گذاری شد؛ اصلاح خودکار اعمال نشد.';
const EMPTY = 'سابقهٔ عدم وصول برای این پرداخت ثبت نشده است';
const FORBIDDEN = ['تأیید وصول', 'ثبت وصول', 'اعتراض', 'دورهٔ اعتراض', 'collectionConfirmed', 'positiveConfirmation'];
const ON_REASON = 'مشتری اعلام کرد مبلغ به حساب نرسیده است';
const ON_EVIDENCE = 'استعلام تلفنی بانک — سند مصنوعی D06AU';
const ON_NOTE = 'بررسی هم‌ترازی اپراتور برای گزارش به‌موقع';
const LATE_REASON = 'مشتری بعد از مهلت اعلام عدم وصول کرد';
const LATE_EVIDENCE = 'صورت‌جلسهٔ متعاقب — سند مصنوعی D06AU';
const LATE_NOTE = 'گزارش پس از ۱۸:۰۰ تهران برای بررسی هم‌ترازی';
const faNumber = new Intl.NumberFormat('fa-IR');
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

async function waitForLoginReady(panel, token) {
  const page = panel.page;
  await page.goto(panel.baseUrl + '/');
  await h.waitForLogin(page);
  await h.login(page, token);
  await page.locator('.rail-nav .rail-link').first().waitFor();
  await waitFor(() => countApi(panel, 'GET', '/api/state', 200) > 0, 'real /api/state 200');
}

async function goReviewQueue(page) {
  const burger = page.locator('.nav-burger');
  if (await burger.isVisible().catch(() => false)) {
    if ((await burger.getAttribute('aria-expanded')) !== 'true') await burger.click();
    await page.locator('.rail').waitFor({ state: 'visible' });
  }
  await page.locator('.rail-nav .rail-link').filter({ hasText: REVIEW_TAB }).click();
  await page.waitForFunction(label => document.querySelector('.topbar-crumb strong')?.textContent.trim() === label, REVIEW_TAB);
  await page.getByRole('heading', { name: REVIEW_TAB, level: 2, exact: true }).waitFor();
}

async function openReceipt(page, messageId) {
  await page.getByRole('button', { name: `فیش ${faNumber.format(messageId)}`, exact: true }).click();
  await page.locator('.entryform').filter({ hasText: `فیش ${faNumber.format(messageId)}` }).first().waitFor();
}

async function queueItem(token, messageId) {
  const response = await h.apiRequest(host.baseUrl, '/api/review/queue', { token });
  assert.equal(response.status, 200, `GET /api/review/queue (${response.status})`);
  return (response.json || []).find(item => item.messageId === messageId) || null;
}

async function collectionView(token, paymentId) {
  const response = await h.apiRequest(host.baseUrl, `/api/payments/${paymentId}/collection`, { token });
  assert.equal(response.status, 200, `GET collection (${response.status})`);
  return response.json;
}

async function metricBacklog() {
  const response = await fetch(host.baseUrl + '/ops/metrics');
  assert.equal(response.status, 200, 'ops metrics readable');
  const text = await response.text();
  const match = /^goldsettle_correction_backlog ([0-9.]+)$/m.exec(text);
  assert.ok(match, 'goldsettle_correction_backlog metric present');
  return Number(match[1]);
}

function tehranDay(iso) {
  return new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Tehran', year: 'numeric', month: '2-digit', day: '2-digit' })
    .format(new Date(iso));
}

function tehranClock(iso) {
  return new Intl.DateTimeFormat('en-GB', { timeZone: 'Asia/Tehran', hour: '2-digit', minute: '2-digit', hour12: false })
    .format(new Date(iso));
}

function assertNoForbiddenText(text, label) {
  for (const phrase of FORBIDDEN)
    assert.equal(text.includes(phrase), false, `${label} must not contain "${phrase}"`);
}

function trackNonPaymentResponses(page) {
  const entries = [];
  page.on('response', response => {
    const url = new URL(response.url());
    if (!/^\/api\/payments\/[0-9a-f-]+\/non-payment$/.test(url.pathname) || response.request().method() !== 'POST') return;
    const entry = { path: url.pathname, status: response.status(), body: null };
    entries.push(entry);
    response.json().then(body => { entry.body = body; }).catch(() => { entry.body = null; });
  });
  return entries;
}

async function claimApprovalChallenges(panel) {
  const list = panel.nonPaymentResponses || [];
  await waitFor(() => list.filter(entry => entry.status === 403).every(entry => entry.body !== null),
    'non-payment approval challenge bodies captured');
  const challenges = list.filter(entry => entry.status === 403);
  assert.ok(challenges.length >= 1, 'at least one real approval challenge');
  assert.ok(challenges.every(entry => entry.body && (entry.body.approvalRequired === true || entry.body.approvalPending === true)),
    'every 403 is a verified real approval challenge/pending response');
  assert.ok(challenges.some(entry => entry.body.approvalRequired === true), 'a real approvalRequired challenge was issued');
  let removed = 0;
  panel.failedResponses = panel.failedResponses.filter(entry => {
    if (entry.method === 'POST' && /^\/api\/payments\/[0-9a-f-]+\/non-payment$/.test(entry.path) && entry.status === 403) {
      removed += 1;
      return false;
    }
    return true;
  });
  assert.equal(removed, challenges.length, 'removed verified approval-challenge 403(s)');
  return challenges.length;
}

function cleanPanel(panel) {
  h.assertClean(panel);
  assert.equal(panel.interceptCalls.length, 0, 'zero page.route interception registered');
  assert.ok(panel.api.length > 0, 'browser issued real API calls');
  assert.equal(panel.nonLoopback.length, 0, 'loopback only');
}

(async () => {
  const panels = [];
  const dialogs = [];
  let operatorPanel = null;
  const record = { scenario: 'E2E-D06AU-1..5', task: 'D06AU', steps: [], dialogs: [], screenshots: [] };

  try {
    env = await h.createEnvironment();
    browser = await h.launch();
    const manifest = env.manifest;
    assert.equal(manifest.d06au, true, 'D06AU synthetic fixture variant is active');
    assert.ok(manifest.d06auOnTimePaymentId && manifest.d06auLatePaymentId, 'both synthetic payment ids present');
    assert.equal(manifest.d06auMessageOnTime, 5, 'synthetic on-time message id');
    assert.equal(manifest.d06auMessageLate, 6, 'synthetic late message id');
    const ownerToken = manifest.ownerToken;
    const operatorToken = manifest.operatorToken;
    const managerToken = manifest.managerToken;
    const accountantToken = manifest.accountantToken;
    const supportToken = manifest.supportToken;
    assert.ok(accountantToken && supportToken, 'synthetic accountant/support tokens available');
    const onTimeId = manifest.d06auOnTimePaymentId;
    const lateId = manifest.d06auLatePaymentId;
    const onKey = onTimeId.replace(/-/g, '');
    record.fixture = {
      panelPort: manifest.panelPort, database: manifest.database,
      onTimePaymentId: onTimeId, latePaymentId: lateId,
      onTimeDay: manifest.d06auOnTimeDay, lateDay: manifest.d06auLateDay,
      stageSourceSha256: manifest.stageSourceSha256
    };

    await step('static-zero-api-interception', async () => {
      const hits = h.scanForApiRouteInterception();
      assert.deepEqual(hits, [], `tests/e2e-real must not register page.route for /api/: ${hits.join('; ')}`);
      record.staticInterceptionHits = hits.length;
    });

    await step('start-real-host-baseline-and-api-contract', async () => {
      host = await h.startPolicyHost(env);
      assert.equal(host.ready, true);
      assert.ok(fs.existsSync(path.join(manifest.dataPath, 'store.postgres')), 'PostgreSQL activation marker missing');
      assert.ok(fs.existsSync(path.join(manifest.dataPath, 'KIMIA-FAKE-S13', 'journal.json')), 'D06AU FakeKimia journal missing');
      assert.equal(await metricBacklog(), 0, 'no correction queued before any report');

      const operatorItem = await queueItem(operatorToken, manifest.d06auMessageOnTime);
      assert.ok(operatorItem, 'on-time synthetic receipt is in the real review queue');
      const onPosting = (operatorItem.postings ?? []).find(posting => posting.paymentId === onTimeId);
      assert.ok(onPosting, 'on-time verified posting visible in the review item');
      assert.equal(onPosting.state, 'verified', 'original posting verified');
      assert.equal(onPosting.collectionStatus, 'unknown', 'bank collection is never assumed');
      assert.equal(onPosting.canReport, true, 'Operator can report on-time non-collection');
      const lateItem = await queueItem(operatorToken, manifest.d06auMessageLate);
      const latePosting = (lateItem?.postings ?? []).find(posting => posting.paymentId === lateId);
      assert.ok(latePosting, 'late verified posting visible in the review item');
      assert.equal(latePosting.canReport, true, 'Operator can report late non-collection');

      const before = await collectionView(operatorToken, onTimeId);
      assert.equal(before.collectionStatus, 'unknown');
      assert.equal(before.reconciliationStatus, null);
      assert.equal(before.report, null);
      assert.equal(before.correction, null);
      assert.equal(before.canReport, true, 'Operator canReport true on the collection view');
      assert.deepEqual(before.audit, [], 'no report audit before reporting');
      const keys = Object.keys(before);
      for (const forbidden of ['collected', 'collectionConfirmed', 'positiveConfirmation', 'bankCollection', 'objection'])
        assert.equal(keys.includes(forbidden), false, `collection payload has no "${forbidden}" field`);
      assertNoForbiddenText(JSON.stringify(before), 'collection API payload');

      const ownerRead = await h.apiRequest(host.baseUrl, `/api/payments/${onTimeId}/collection`, { token: ownerToken });
      assert.equal(ownerRead.status, 200, 'Owner can read the collection view');
      assert.equal(ownerRead.json.canReport, false, 'Owner has no report action');
      const accountantRead = await h.apiRequest(host.baseUrl, `/api/payments/${onTimeId}/collection`, { token: accountantToken });
      assert.equal(accountantRead.status, 200, 'Accountant can read the collection view');
      assert.equal(accountantRead.json.canReport, false, 'Accountant has no report action');
      assert.equal(accountantRead.json.report, null);

      // No positive collection-confirmation route or objection route exists; the resource is read-only.
      const postCollection = await h.apiRequest(host.baseUrl, `/api/payments/${onTimeId}/collection`, { token: operatorToken, body: { confirm: true } });
      assert.ok([404, 405].includes(postCollection.status), `POST collection is not allowed (${postCollection.status})`);
      const confirmCollection = await h.apiRequest(host.baseUrl, `/api/payments/${onTimeId}/collection/confirm`, { token: operatorToken, body: {} });
      assert.ok([404, 405].includes(confirmCollection.status), `collection confirm route absent (${confirmCollection.status})`);
      const objection = await h.apiRequest(host.baseUrl, `/api/payments/${onTimeId}/objection`, { token: operatorToken, body: {} });
      assert.ok([404, 405].includes(objection.status), `objection route absent (${objection.status})`);

      record.baseline = {
        onTimePosting: { state: onPosting.state, canReport: onPosting.canReport },
        latePosting: { state: latePosting.state, canReport: latePosting.canReport },
        backlog: 0
      };
    });

    const approveOperatorDialog = async dialog => {
      const type = dialog.type();
      const message = dialog.message();
      if (type !== 'prompt') {
        dialogs.push({ type, message });
        await dialog.accept().catch(() => {});
        return;
      }
      const command = dialog.defaultValue();
      const alreadyApproved = dialogs.some(entry => entry.command === command && entry.controlOk);
      if (alreadyApproved) {
        dialogs.push({ type, message, command, controlOk: true, retryPrompt: true });
        await dialog.accept().catch(() => {});
        return;
      }
      const response = await fetch(host.baseUrl + '/__test/telegram/approve', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ command, userId: manifest.operatorId })
      });
      const controlOk = response.status === 204;
      dialogs.push({ type, message, command, controlOk, controlStatus: response.status, retryPrompt: false });
      if (!controlOk) { await dialog.dismiss().catch(() => {}); return; }
      await dialog.accept().catch(() => {});
    };

    await step('e2e-d06au-1-operator-reports-via-ui-queues-correction-once', async () => {
      operatorPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(operatorPanel);
      const page = operatorPanel.page;
      operatorPanel.nonPaymentResponses = trackNonPaymentResponses(page);
      page.on('dialog', approveOperatorDialog);
      await waitForLoginReady(operatorPanel, operatorToken);
      await goReviewQueue(page);
      await openReceipt(page, manifest.d06auMessageOnTime);
      const panel = page.getByRole('region', { name: PANEL_LABEL, exact: true });
      await panel.waitFor();
      await panel.getByRole('heading', { name: PANEL_LABEL, exact: true }).waitFor();
      await waitFor(() => countApi(operatorPanel, 'GET', `/api/payments/${onTimeId}/collection`, 200) > 0,
        'real GET collection 200 with Authorization');
      await waitFor(async () => normalize(await panel.innerText()).includes(EMPTY), 'empty state rendered');
      const baselineText = normalize(await panel.innerText());
      for (const label of ['وضعیت پرداخت / وصول', 'وضعیت گزارش', 'مهلت ۱۸:۰۰ تهران روزانه', 'وضعیت اصلاح حسابداری',
        'بدون اثر مالی دوباره', '۱۸:۰۰ تهران', 'نامشخص', 'گزارش ثبت نشده است'])
        assert.ok(baselineText.includes(label), `panel renders "${label}"`);
      assert.equal(await panel.locator('.metrics article').count(), 4, 'four stat tiles');
      assertNoForbiddenText(baselineText, 'operator non-collection panel before report');
      assert.equal(await panel.getByRole('button', { name: REPORT_BUTTON, exact: true }).count(), 1, 'Operator report button rendered');
      assert.equal(await panel.locator('input[name="reason"]').count(), 1, 'reason input rendered');
      assert.equal(await panel.locator('input[name="evidence"]').count(), 1, 'evidence input rendered');
      assert.equal(await panel.locator('input[name="note"]').count(), 1, 'reconciliation note input rendered');

      await panel.locator('input[name="reason"]').fill(ON_REASON);
      await panel.locator('input[name="evidence"]').fill(ON_EVIDENCE);
      await panel.locator('input[name="note"]').fill(ON_NOTE);
      await panel.getByRole('button', { name: REPORT_BUTTON, exact: true }).click();
      const confirm = panel.getByRole('group', { name: 'تأیید گزارش عدم وصول', exact: true });
      await confirm.waitFor();
      const confirmText = normalize(await confirm.innerText());
      assert.ok(confirmText.includes(ON_REASON), 'confirm step shows the reason');
      assert.ok(confirmText.includes(ON_EVIDENCE), 'confirm step shows the evidence');
      const dialogsBefore = dialogs.length;
      await panel.getByRole('button', { name: CONFIRM_BUTTON, exact: true }).click();
      await waitFor(async () => normalize(await panel.innerText()).includes(SUCCESS), 'on-time success message rendered', 45000);
      const used = dialogs.slice(dialogsBefore).filter(entry => entry.type === 'prompt' && !entry.retryPrompt);
      assert.ok(used.length >= 1, 'existing real independent approval prompt was shown');
      assert.ok(used.every(entry => entry.controlOk), 'Operator approval confirmed via synthetic private /approve');
      assert.ok(used[0].message.includes('گزارش عدم واریز'), 'approval prompt names the existing non-payment approval action');
      assert.match(used[0].command, /^\/approve [0-9A-Fa-f]{32}$/, 'approval prompt carries the real /approve command');

      // API/PG readback: report recorded, existing correction queued once, original posting unchanged.
      const view = await collectionView(operatorToken, onTimeId);
      assert.equal(view.collectionStatus, 'reported_unpaid', 'collection status reports unpaid without assuming bank collection');
      assert.equal(view.reconciliationStatus, 'correction_queued', 'on-time report queues the existing correction');
      assert.equal(view.onTime, true, 'report is on time');
      assert.equal(view.lateFlag, false, 'on-time report has no late flag');
      assert.equal(view.anchorAmbiguous ?? null, null, 'anchor day is unambiguous');
      assert.equal(view.report.actor, String(manifest.operatorId), 'report actor is the Operator');
      assert.equal(view.report.reason, ON_REASON);
      assert.equal(view.report.evidence, ON_EVIDENCE);
      assert.equal(view.report.reconciliationNote, ON_NOTE);
      assert.equal(tehranDay(view.dueAt), manifest.d06auOnTimeDay, 'deadline is 18:00 Tehran on the anchor day');
      assert.equal(tehranClock(view.dueAt), '18:00', 'deadline clock is 18:00 Tehran');
      assert.equal(view.correction.key, `${onKey}:non-payment`, 'existing correction key queued once');
      assert.equal(view.correction.originalKey, onKey, 'correction references the original posting');
      assert.equal(view.correction.verified, false, 'correction is queued, not an invented second effect');
      assert.equal(view.postingState, 'verified', 'original posting remains verified');
      assert.equal(view.postingRefA, 'KM-A-D06AU-2', 'original RefA preserved');
      assert.equal(view.postingRefB, 'KM-B-D06AU-2', 'original RefB preserved');
      assert.ok(view.summary, 'original posting summary preserved');
      assert.ok(view.audit.some(event => event.kind === 'non_payment_report'), 'report audit entry recorded');
      assert.ok(view.audit.some(event => event.kind === 'sensitive_approval'), 'independent approval audit recorded');
      assert.equal(view.canReport, false, 'second report is not offered');
      assert.equal(await metricBacklog(), 1, 'exactly one correction is queued in the existing queue');

      const refreshedItem = await queueItem(operatorToken, manifest.d06auMessageOnTime);
      const refreshedPosting = (refreshedItem.postings ?? []).find(posting => posting.paymentId === onTimeId);
      assert.equal(refreshedPosting.canReport, false, 'PostingView no longer offers reporting');
      assert.equal(refreshedPosting.correctionState, 'ready', 'existing correction queued once');
      assert.equal(refreshedPosting.collectionStatus, 'reported_unpaid');

      await waitFor(async () => normalize(await panel.innerText()).includes('گزارش ثبت‌شده توسط'), 'panel refreshed from real API');
      const afterText = normalize(await panel.innerText());
      assert.ok(afterText.includes(ON_REASON) && afterText.includes(ON_EVIDENCE) && afterText.includes(ON_NOTE),
        'report reason/evidence/note rendered from PG');
      assert.ok(afterText.includes('در صف اصلاح حسابداری'), 'correction tile shows the queued existing correction');
      assert.ok(afterText.includes(`${onKey}:non-payment`), 'correction key rendered');
      assert.equal(await panel.getByRole('button', { name: REPORT_BUTTON, exact: true }).count(), 0, 'report button removed after reporting');
      // Existing PostingReview non-payment/payment controls remain rendered next to the new panel.
      const detailText = normalize(await page.locator('.entryform').filter({ has: panel }).first().innerText());
      assert.ok(detailText.includes('ثبت مالی ماک'), 'existing PostingReview block preserved');
      assert.ok(detailText.includes('مرجع اول') && detailText.includes('مرجع دوم'), 'existing posting references preserved');
      await claimApprovalChallenges(operatorPanel);
      cleanPanel(operatorPanel);
      record.e2e_d06au_1 = {
        actor: view.report.actor, onTime: view.onTime, lateFlag: view.lateFlag,
        reconciliationStatus: view.reconciliationStatus, correctionKey: view.correction.key,
        correctionState: refreshedPosting.correctionState, backlog: 1,
        approvals: used.length, success: SUCCESS
      };
    });

    await step('e2e-d06au-2-role-aware-controls-and-audit-history', async () => {
      // Owner: read-only reviewer of the same review item (no report form/button), audit/history visible.
      const ownerPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(ownerPanel);
      await waitForLoginReady(ownerPanel, ownerToken);
      await goReviewQueue(ownerPanel.page);
      await openReceipt(ownerPanel.page, manifest.d06auMessageOnTime);
      const ownerRegion = ownerPanel.page.getByRole('region', { name: PANEL_LABEL, exact: true });
      await ownerRegion.waitFor();
      await waitFor(() => countApi(ownerPanel, 'GET', `/api/payments/${onTimeId}/collection`, 200) > 0,
        'Owner GET collection 200');
      await waitFor(async () => normalize(await ownerRegion.innerText()).includes('گزارش ثبت‌شده توسط'), 'Owner sees the stored report');
      const ownerText = normalize(await ownerRegion.innerText());
      assert.ok(ownerText.includes('گزارش ثبت‌شده توسط'), 'report actor/time rendered');
      assert.ok(ownerText.includes('به‌موقع'), 'on-time flag rendered');
      assert.ok(ownerText.includes(ON_REASON) && ownerText.includes(ON_EVIDENCE) && ownerText.includes(ON_NOTE),
        'report details rendered');
      assert.ok(ownerText.includes(`${onKey}:non-payment`), 'correction key in history');
      const ownerTimelineCount = await ownerRegion.locator('.non-collection-timeline li').count();
      assert.ok(ownerTimelineCount >= 3, 'audit/history timeline rendered');
      assert.ok(ownerText.includes('تأیید مستقل تلگرام'), 'approval audit rendered in the timeline');
      assert.equal(await ownerRegion.getByRole('button', { name: REPORT_BUTTON, exact: true }).count(), 0, 'Owner has no report button');
      assert.equal(await ownerRegion.locator('input[name="reason"]').count(), 0, 'Owner has no report form');
      assert.ok(ownerText.includes('فقط توسط اپراتور'), 'Owner sees the Operator-only permission note');
      assertNoForbiddenText(ownerText, 'owner non-collection panel');
      cleanPanel(ownerPanel);
      await ownerPanel.context.close();

      // Accountant: read-only API access (200, canReport false), POST denied; the Accountant shell
      // has no review queue screen, so no report controls exist and the panel is never rendered.
      const accountantView = await collectionView(accountantToken, onTimeId);
      assert.equal(accountantView.canReport, false, 'Accountant canReport is false');
      assert.equal(accountantView.report.reason, ON_REASON, 'Accountant reads the persisted report');
      const accountantPost = await h.apiRequest(host.baseUrl, `/api/payments/${onTimeId}/non-payment`, {
        token: accountantToken, body: { key: '9f6a1d62-5b4e-4f2c-9d8a-000000000001', reason: 'x', evidence: 'x', expectedVersion: 1 }
      });
      assert.equal(accountantPost.status, 403, 'Accountant cannot report non-collection (403)');
      const accountantPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(accountantPanel);
      await accountantPanel.page.goto(env.baseUrl + '/');
      await h.waitForLogin(accountantPanel.page);
      await h.login(accountantPanel.page, accountantToken);
      await accountantPanel.page.locator('.rail-nav .rail-link').first().waitFor();
      assert.equal(await accountantPanel.page.locator('.rail-nav .rail-link').filter({ hasText: REVIEW_TAB }).count(), 0,
        'Accountant shell has no review queue screen');
      assert.equal(await accountantPanel.page.getByRole('region', { name: PANEL_LABEL, exact: true }).count(), 0,
        'Accountant UI never renders the report panel');
      cleanPanel(accountantPanel);
      await accountantPanel.context.close();

      record.e2e_d06au_2 = {
        ownerReadOnly: true, ownerReportControls: 0, timelineEntries: ownerTimelineCount,
        accountantRead: accountantView.canReport === false && accountantView.report.reason === ON_REASON,
        accountantPost: 403, accountantReviewScreen: false
      };
    });

    await step('e2e-d06au-3-unauthorized-403-hidden-controls', async () => {
      for (const [role, token] of [['manager', managerToken], ['support', supportToken]]) {
        const read = await h.apiRequest(host.baseUrl, `/api/payments/${onTimeId}/collection`, { token });
        assert.equal(read.status, 403, `${role} collection read is 403`);
        const post = await h.apiRequest(host.baseUrl, `/api/payments/${onTimeId}/non-payment`, {
          token, body: { key: '9f6a1d62-5b4e-4f2c-9d8a-000000000002', reason: 'x', evidence: 'x', expectedVersion: 1 }
        });
        assert.equal(post.status, 403, `${role} non-payment report is 403`);
      }
      const anonymousRead = await h.apiRequest(host.baseUrl, `/api/payments/${onTimeId}/collection`, {});
      assert.equal(anonymousRead.status, 401, 'anonymous collection read is 401');
      const wrongKey = await h.apiRequest(host.baseUrl, `/api/payments/${onTimeId}/collection`, { token: 'z'.repeat(64) });
      assert.equal(wrongKey.status, 401, 'wrong access key is 401');

      const managerPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(managerPanel);
      await managerPanel.page.goto(env.baseUrl + '/');
      await h.waitForLogin(managerPanel.page);
      await h.login(managerPanel.page, managerToken);
      await managerPanel.page.getByRole('heading', { name: 'داشبورد تسویه', level: 2, exact: true }).waitFor();
      assert.equal(await managerPanel.page.locator('.rail-shell').count(), 0, 'Manager keeps the plain shell');
      assert.equal(await managerPanel.page.getByRole('region', { name: PANEL_LABEL, exact: true }).count(), 0, 'Manager has no report panel');
      assert.equal(countApi(managerPanel, 'GET', '/api/review/queue'), 0, 'Manager never calls the review queue');
      cleanPanel(managerPanel);
      await managerPanel.context.close();

      const supportPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(supportPanel);
      await supportPanel.page.goto(env.baseUrl + '/');
      await h.waitForLogin(supportPanel.page);
      await h.login(supportPanel.page, supportToken);
      await supportPanel.page.locator('.access-card').waitFor();
      assert.equal(await supportPanel.page.getByRole('region', { name: PANEL_LABEL, exact: true }).count(), 0, 'Support has no report panel');
      assert.equal((await supportPanel.page.locator('body').innerText()).includes(PANEL_LABEL), false, 'Support body has no report panel');
      cleanPanel(supportPanel);
      await supportPanel.context.close();

      // No positive collection confirmation / objection-period controls exist anywhere in the UI code.
      const source = fs.readFileSync(path.join(h.REPO_ROOT, 'web', 'src', 'main.jsx'), 'utf8');
      for (const phrase of ['تأیید وصول', 'ثبت وصول', 'دورهٔ اعتراض'])
        assert.equal(source.includes(phrase), false, `UI source must not contain "${phrase}"`);

      record.e2e_d06au_3 = { manager403: true, support403: true, anonymous401: true, wrongKey401: true, forbiddenControls: 0 };
    });

    await step('e2e-d06au-4-late-report-flag-reconciliation-no-auto-correction', async () => {
      const latePanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(latePanel);
      const page = latePanel.page;
      latePanel.nonPaymentResponses = trackNonPaymentResponses(page);
      page.on('dialog', approveOperatorDialog);
      await waitForLoginReady(latePanel, operatorToken);
      await goReviewQueue(page);
      await openReceipt(page, manifest.d06auMessageLate);
      const panel = page.getByRole('region', { name: PANEL_LABEL, exact: true });
      await panel.waitFor();
      await waitFor(() => countApi(latePanel, 'GET', `/api/payments/${lateId}/collection`, 200) > 0,
        'real GET late collection 200');
      const backlogBefore = await metricBacklog();
      await panel.locator('input[name="reason"]').fill(LATE_REASON);
      await panel.locator('input[name="evidence"]').fill(LATE_EVIDENCE);
      await panel.locator('input[name="note"]').fill(LATE_NOTE);
      await panel.getByRole('button', { name: REPORT_BUTTON, exact: true }).click();
      await panel.getByRole('group', { name: 'تأیید گزارش عدم وصول', exact: true }).waitFor();
      await panel.getByRole('button', { name: CONFIRM_BUTTON, exact: true }).click();
      await waitFor(async () => normalize(await panel.innerText()).includes(LATE), 'late report message rendered', 45000);

      const view = await collectionView(operatorToken, lateId);
      assert.equal(view.collectionStatus, 'reported_unpaid');
      assert.equal(view.reconciliationStatus, 'late_review', 'late report goes to reconciliation review');
      assert.equal(view.onTime, false, 'report is late');
      assert.equal(view.lateFlag, true, 'LateFlag is true');
      assert.equal(view.anchorAmbiguous ?? null, null, 'late anchor day is unambiguous');
      assert.equal(view.correction, null, 'late report does not queue automatic correction');
      assert.equal(view.correctionState ?? null, null, 'no correction state');
      assert.equal(view.postingState, 'verified', 'original posting remains verified');
      assert.equal(view.postingRefA, 'KM-A-D06AU-3', 'original RefA preserved');
      assert.equal(view.report.reason, LATE_REASON);
      assert.equal(view.report.reconciliationNote, LATE_NOTE);
      assert.equal(view.canReport, false);
      assert.equal(await metricBacklog(), backlogBefore, 'correction backlog unchanged by the late report');
      assert.ok(view.audit.some(event => event.kind === 'non_payment_report' && event.outcome.includes('edge=EDGE-Q09-1')),
        'late report audit records EDGE-Q09-1');
      assert.equal(view.audit.some(event => event.kind === 'payment_posting' && event.outcome.includes('non_payment_correction')), false,
        'no automatic correction posting for a late report');

      await waitFor(async () => normalize(await panel.innerText()).includes('گزارش ثبت‌شده توسط'), 'late panel refreshed');
      const text = normalize(await panel.innerText());
      assert.ok(text.includes('گزارش دیرهنگام'), 'late flag rendered');
      assert.ok(text.includes('LateFlag'), 'LateFlag label rendered');
      assert.ok(text.includes('نیازمند بررسی هم‌ترازی'), 'reconciliation review status rendered');
      assert.equal(await panel.getByRole('button', { name: REPORT_BUTTON, exact: true }).count(), 0, 'no second report control');
      const lateItem = await queueItem(operatorToken, manifest.d06auMessageLate);
      const latePosting = (lateItem.postings ?? []).find(posting => posting.paymentId === lateId);
      assert.equal(latePosting.canReport, false);
      assert.equal(latePosting.correctionState ?? null, null, 'no correction created for late report');
      assert.equal(latePosting.reconcile, false, 'late report is not a bank-conflict reconciliation');
      await claimApprovalChallenges(latePanel);
      cleanPanel(latePanel);
      await latePanel.context.close();
      record.e2e_d06au_4 = {
        lateFlag: view.lateFlag, onTime: view.onTime, reconciliationStatus: view.reconciliationStatus,
        correction: view.correction, backlogBefore, message: LATE
      };
    });

    await step('e2e-d06au-5-existing-payment-screens-dark-mobile-clean', async () => {
      // Existing payment screens remain usable next to the new panel (Operator view of the late item).
      const existing = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(existing);
      await waitForLoginReady(existing, operatorToken);
      await goReviewQueue(existing.page);
      await openReceipt(existing.page, manifest.d06auMessageLate);
      const existingDetail = existing.page.locator('.entryform').filter({ hasText: 'ثبت مالی ماک' }).first();
      await existingDetail.waitFor();
      const detailText = normalize(await existingDetail.innerText());
      assert.ok(detailText.includes('ثبت مالی ماک'), 'existing payment posting block preserved');
      assert.ok(detailText.includes('مرجع اول') && detailText.includes('مرجع دوم'), 'existing posting references preserved');
      assert.ok(detailText.includes('وصول مستقل بانک'), 'existing collection wording preserved');
      assert.ok(detailText.includes('شناسهٔ پرداخت') || detailText.includes(`${lateId}`), 'payment identity rendered');
      assertNoForbiddenText(detailText, 'existing payment screen');
      assert.equal(await existing.page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true,
        'no horizontal overflow on desktop detail');
      cleanPanel(existing);
      await existing.context.close();

      // Dark theme desktop.
      const dark = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'dark' });
      panels.push(dark);
      await waitForLoginReady(dark, operatorToken);
      await goReviewQueue(dark.page);
      await openReceipt(dark.page, manifest.d06auMessageOnTime);
      const darkRegion = dark.page.getByRole('region', { name: PANEL_LABEL, exact: true });
      await darkRegion.waitFor();
      await waitFor(() => countApi(dark, 'GET', `/api/payments/${onTimeId}/collection`, 200) > 0, 'dark GET collection 200');
      assert.equal(await dark.page.evaluate(() => matchMedia('(prefers-color-scheme: dark)').matches), true, 'dark scheme active');
      assert.equal(await dark.page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true,
        'no horizontal overflow in dark desktop');
      assert.equal(await darkRegion.isVisible(), true, 'dark panel visible');
      cleanPanel(dark);
      await dark.context.close();

      // Mobile 390px.
      const mobile = await h.openPanel(browser, env.baseUrl, { width: 390, height: 844, colorScheme: 'light' });
      panels.push(mobile);
      const mobilePage = mobile.page;
      await mobilePage.goto(env.baseUrl + '/');
      await h.waitForLogin(mobilePage);
      await h.login(mobilePage, operatorToken);
      await mobilePage.locator('.nav-burger').click();
      await mobilePage.locator('.rail').waitFor({ state: 'visible' });
      await goReviewQueue(mobilePage);
      await waitFor(async () => (await mobilePage.locator('.rail-open').count()) === 0, 'mobile drawer closes after nav');
      await openReceipt(mobilePage, manifest.d06auMessageOnTime);
      const mobileRegion = mobilePage.getByRole('region', { name: PANEL_LABEL, exact: true });
      await mobileRegion.waitFor();
      await waitFor(() => countApi(mobile, 'GET', `/api/payments/${onTimeId}/collection`, 200) > 0, 'mobile GET collection 200');
      const overflow = await mobilePage.evaluate(() => ({
        ok: document.documentElement.scrollWidth <= window.innerWidth,
        sw: document.documentElement.scrollWidth, iw: window.innerWidth
      }));
      assert.equal(overflow.ok, true, `no horizontal overflow on mobile (${overflow.sw} > ${overflow.iw})`);
      assert.equal(await mobileRegion.isVisible(), true, 'mobile panel visible');
      assert.equal(await mobileRegion.locator('.metrics article').count(), 4, 'mobile tiles rendered');
      assert.ok(normalize(await mobileRegion.innerText()).includes(ON_REASON), 'mobile report details visible');
      cleanPanel(mobile);
      await mobile.context.close();

      record.e2e_d06au_5 = { existingPaymentScreen: true, dark: true, mobile: true, overflow: false, consoleErrors: 0 };
    });

    record.dialogs = dialogs;
    for (const entry of results) record.steps.push(entry);
    const reportFile = h.writeReport(NAME, record);
    console.log(`REPORT ${reportFile}`);
    console.log(`${results.length}/${results.length} steps passed`);
  } catch (error) {
    console.error(error.stack || error.message);
    try { if (operatorPanel) console.error('operator API tail: ' + JSON.stringify(operatorPanel.api.slice(-20))); } catch { /* ignore */ }
    process.exitCode = 1;
  } finally {
    try { if (browser) await browser.close(); } catch { /* ignore */ }
    try { if (host) await host.stop(); } catch (error) { console.error(`host stop failed: ${error.message}`); }
    try { if (env) await env.cleanup(); } catch (error) { console.error(`cleanup failed: ${error.message}`); }
  }
})();
