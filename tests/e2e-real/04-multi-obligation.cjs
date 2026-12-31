'use strict';
// D05U — S-05 Multi-obligation receipt shares UI (L3-real).
// Real Chromium → real compiled panel (loopback) → real API host → disposable PostgreSQL.
// No /api/** interception. The env-gated fixture variant (GOLDSETTLE_REAL_E2E_D05U=1) seeds
// synthetic open obligations 300/500/200M IRR for customer 12, a 600M receipt and a 1,200M
// over-total receipt (readings built by the real ReceiptReader parsing path from printed
// synthetic lines), payment-matching + review-queue policies and the mock FakeKimia journal.
// Every receipt/obligation is synthetic; no real Kimia, bank, customer data or Telegram group
// is contacted. Panel mutations use the real Telegram-based independent approval provider
// through the test-only host bridge (synthetic private /approve).
//
// E2E-D05U-1: 300/500/200M obligations + 600M receipt renders shares 500M then 100M on the
//             200M obligation (Q-22 order), sharesTotalIrr = gross, sharesSumMatchesGross
//             true, rendered from the real API/PG read model.
// E2E-D05U-2: posting succeeds once through the existing mock posting flow (one Kimia pair,
//             obligations reduced once, share statuses applied, idempotent primary action);
//             existing payment-review controls/labels preserved.
// E2E-D05U-3: over-total mismatch (1,200M receipt → ordinary 400M split, shares total 400M
//             ≠ gross 1,200M, remainder 800M on the existing split/surplus path) blocks the
//             primary action; unauthorized manager is hidden and receives server 403.
// E2E-D05U-4: dark/mobile/no horizontal overflow/no console errors across widths 1440/1024/
//             768/390 and light/dark.
//
// Run:
//   GOLDSETTLE_TEST_PG=<disposable server> NODE_PATH=<playwright folder> \
//   CHROMIUM_PATH=<chrome/chromium> node tests/e2e-real/04-multi-obligation.cjs
process.env.GOLDSETTLE_REAL_E2E_D05U = '1';

const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');
const h = require('./lib/harness.cjs');

const NAME = '04-multi-obligation';
const REVIEW_TAB = 'صف بررسی فیش';
const SHARES_HEADING = 'سهم‌های چندتعهدی فیش';
const EMPTY_TEXT = 'سهم چندتعهدی برای این فیش ثبت نشده است';
const PRIMARY_LABEL = 'ثبت جفت سند و اعمال سهم‌ها';
const MATCH_TAG = 'برابر با مبلغ ناخالص';
const MISMATCH_TAG = 'نابرابر با مبلغ فیش';
const MISMATCH_TEXT = 'مجموع سهم‌ها با مبلغ ناخالص فیش برابر نیست';
const SUCCESS_TEXT = 'جفت سند کیمیا ثبت شد و سهم‌ها یک‌بار اعمال شدند.';
const DUE_DAY_DISPLAY = '۱۴۰۴/۱۰/۲۵';
const faNumber = new Intl.NumberFormat('fa-IR');
const irrText = value => faNumber.format(BigInt(String(value))) + ' ریال';
const normalize = text => String(text ?? '').replace(/\s+/g, ' ').trim();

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
async function waitFor(predicate, label, timeout = 30000) {
  const deadline = Date.now() + timeout;
  let last;
  while (Date.now() < deadline) {
    try {
      const value = await predicate();
      if (value) return value;
      last = value;
    } catch (error) {
      last = error.message;
    }
    await delay(150);
  }
  throw new Error(`timeout waiting for ${label} (last=${JSON.stringify(last)})`);
}

function totalApi(panel, method, apiPath, status) {
  return panel.api.filter(entry => entry.method === method && entry.path === apiPath && entry.status === status).length;
}

async function waitForLoginReady(panel, token, { rail = true } = {}) {
  const page = panel.page;
  await page.goto(panel.baseUrl + '/');
  await h.waitForLogin(page);
  await h.login(page, token);
  if (rail) await page.locator('.rail-nav .rail-link').first().waitFor();
  else await page.locator('.app.shell-plain').waitFor();
  await waitFor(() => totalApi(panel, 'GET', '/api/state', 200) > 0, 'real /api/state 200');
}

async function goTab(page, tab) {
  await page.locator('.rail-nav .rail-link').filter({ hasText: tab }).click();
  await page.waitForFunction(label => document.querySelector('.topbar-crumb strong')?.textContent.trim() === label, tab);
  await page.getByRole('heading', { name: tab, level: 2, exact: true }).waitFor();
  await page.waitForTimeout(150);
}

function trackCalls(page, paths) {
  const wanted = new Set(paths);
  const requests = [];
  const responses = [];
  page.on('request', request => {
    const url = new URL(request.url());
    if (!wanted.has(url.pathname)) return;
    requests.push({
      path: url.pathname,
      search: url.search,
      approval: request.headers()['x-goldsettle-approval'] || null,
      postData: request.postData()
    });
  });
  page.on('response', response => {
    const url = new URL(response.url());
    if (!wanted.has(url.pathname)) return;
    const entry = { path: url.pathname, status: response.status(), body: null };
    responses.push(entry);
    response.json().then(body => { entry.body = body; }).catch(() => { entry.body = null; });
  });
  return { requests, responses };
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

async function kimiaCalls(baseUrl) {
  const response = await fetch(baseUrl + '/__test/kimia/calls');
  assert.equal(response.status, 200, 'test-only Kimia probe readable');
  return (await response.json()).calls;
}

function obligationByOpen(items, openIrr) {
  const found = items.find(item => item.openIrr === openIrr);
  assert.ok(found, `obligation with openIrr ${openIrr} present`);
  return found;
}

(async () => {
  let env;
  let host;
  let browser;
  const panels = [];
  const dialogs = [];
  const record = { scenario: 'E2E-D05U-1..4', task: 'D05U', steps: [] };
  const shotsDir = process.env.GOLDSETTLE_D05U_SHOTS || '';

  try {
    env = await h.createEnvironment();
    browser = await h.launch();
    const ownerToken = env.manifest.ownerToken;
    const managerToken = env.manifest.managerToken;
    const ownerId = env.manifest.ownerId;

    await step('static-zero-api-interception', async () => {
      const hits = h.scanForApiRouteInterception();
      assert.deepEqual(hits, [], `tests/e2e-real must not register page.route for /api/: ${hits.join('; ')}`);
      record.staticInterceptionHits = hits.length;
    });

    let obligationIds = null;
    let claimId = null;
    let item5Slip = null;
    let item6Slip = null;

    await step('start-real-host-synthetic-obligations-and-receipts-from-pg', async () => {
      host = await h.startPolicyHost(env);
      assert.equal(host.ready, true, 'real policy host ready');
      assert.equal(host.port, env.port, 'host relay listens on the fixture loopback port');
      assert.ok(fs.existsSync(path.join(env.manifest.dataPath, 'store.postgres')), 'PostgreSQL activation marker missing');
      assert.equal(env.manifest.d05u, true, 'D05U fixture variant active');
      record.fixture = {
        panelPort: env.manifest.panelPort,
        database: env.manifest.database,
        d05u: env.manifest.d05u,
        stageSourceSha256: env.manifest.stageSourceSha256
      };

      const ownerState = await h.apiRequest(host.baseUrl, '/api/state', { token: ownerToken });
      assert.equal(ownerState.status, 200, `owner token reaches the real API (${ownerState.status})`);
      assert.equal(ownerState.json.role, 'owner');

      const initial = await obligations(host.baseUrl, ownerToken);
      assert.equal(initial.length, 3, 'three seeded synthetic obligations for customer 12');
      assert.deepEqual(initial.map(item => item.openIrr).sort(), ['200000000', '300000000', '500000000']);
      assert.ok(initial.every(item => item.side === 'receivable' && item.status === 'open' && item.due === '2026-01-15' && item.version === 1),
        'seeded obligations are open receivable obligations due 2026-01-15');
      obligationIds = {
        o300: obligationByOpen(initial, '300000000').id,
        o500: obligationByOpen(initial, '500000000').id,
        o200: obligationByOpen(initial, '200000000').id
      };

      const item5 = await queueItem(host.baseUrl, ownerToken, 5);
      const item6 = await queueItem(host.baseUrl, ownerToken, 6);
      assert.ok(item5 && item6, 'both synthetic receipt items are in the real review queue');
      assert.equal(item5.amountIrr, '600000000', '600M receipt amount from PG');
      assert.equal(item6.amountIrr, '1200000000', '1,200M over-total receipt amount from PG');
      for (const item of [item5, item6]) {
        assert.equal(item.shares, null, 'no persisted shares before a claim exists');
        assert.equal(item.sharesTotalIrr, null, 'sharesTotalIrr null before a claim exists');
        assert.equal(item.sharesSumMatchesGross, null, 'sharesSumMatchesGross null before a claim exists');
      }
      assert.deepEqual(item5.match.obligationShares.map(share => share.shareIrr), [500000000, 100000000],
        'read-only Q-22 plan for 600M is 500M then 100M');
      assert.deepEqual(item5.match.obligationShares.map(share => share.obligationId), [obligationIds.o500, obligationIds.o200],
        'plan targets 500M then 200M obligation');
      assert.deepEqual(item6.match.reasons, ['OverShare'], '1,200M receipt is held OverShare before any claim');
      assert.equal(item6.match.obligationShares.reduce((sum, share) => sum + share.shareIrr, 0), 1000000000,
        'over-total plan never exceeds the total open amount');
      item5Slip = item5.slipId;
      item6Slip = item6.slipId;
      record.baseline = { obligations: obligationIds, item5Amount: item5.amountIrr, item6Amount: item6.amountIrr };
    });

    let ownerPanel;
    let ownerTrack;
    const approveOwner = async dialog => {
      const type = dialog.type();
      const message = dialog.message();
      if (type !== 'prompt') {
        dialogs.push({ type, message, command: null, controlOk: true, retryPrompt: false });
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
      const response = await fetch(env.baseUrl + '/__test/telegram/approve', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ command, userId: ownerId })
      });
      const controlOk = response.ok;
      dialogs.push({ type, message, command, controlOk, controlStatus: response.status, retryPrompt: false });
      if (!controlOk) { await dialog.dismiss().catch(() => {}); return; }
      await dialog.accept().catch(() => {});
    };

    await step('e2e-d05u-1-owner-login-and-empty-shares-state', async () => {
      ownerPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(ownerPanel);
      const page = ownerPanel.page;
      ownerTrack = trackCalls(page, ['/api/review/queue/5', '/api/review/queue/6', '/api/review/queue/6/split']);
      page.on('dialog', approveOwner);
      await waitForLoginReady(ownerPanel, ownerToken);
      await goTab(page, REVIEW_TAB);
      await page.getByRole('button', { name: `فیش ${faNumber.format(5)}`, exact: true }).click();
      const sharesPanel = page.locator('.shares-panel');
      await sharesPanel.waitFor();
      assert.equal(normalize(await sharesPanel.locator('h3').innerText()), SHARES_HEADING, 'shares subpanel heading is exact');
      assert.equal(await sharesPanel.locator('.metrics article').count(), 4, 'four stat tiles');
      const emptyText = normalize(await sharesPanel.innerText());
      assert.ok(emptyText.includes(EMPTY_TEXT), 'empty state shown before shares are registered');
      assert.ok(emptyText.includes(irrText('600000000')), 'gross receipt amount shown in tiles');
      assert.equal(await sharesPanel.locator('table tbody tr').count(), 0, 'no shares table before the claim');
      const entryText = normalize(await page.locator('.entryform').filter({ has: page.locator('.shares-panel') }).locator('h3').first().innerText());
      assert.ok(entryText.includes(`فیش ${faNumber.format(5)}`), 'shares panel is inside the ReviewQueue receipt detail');
    });

    await step('e2e-d05u-1-claim-recheck-renders-500-then-100-total-equals-gross', async () => {
      const page = ownerPanel.page;
      const dialogsBefore = dialogs.length;
      await page.getByRole('button', { name: 'برداشت فیش', exact: true }).click();
      const recheckButton = page.getByRole('button', { name: 'ثبت بررسی و اجرای مجدد کنترل‌ها', exact: true });
      await waitFor(() => recheckButton.isEnabled(), 'existing recheck control enabled after claim');
      await page.getByLabel('دلیل اجرای دوباره کنترل‌ها', { exact: true }).fill('بررسی سهم‌های چندتعهدی فیش');
      await recheckButton.click();
      const item5 = await waitFor(async () => {
        const item = await queueItem(host.baseUrl, ownerToken, 5);
        return item && item.status === 'matched' && Array.isArray(item.shares) && item.shares.length === 2 ? item : null;
      }, '600M receipt matched with two persisted shares');
      const newDialogs = dialogs.slice(dialogsBefore).filter(entry => entry.type === 'prompt' && !entry.retryPrompt);
      assert.ok(newDialogs.length >= 2, 'claim and recheck used the existing real approval prompt');
      assert.ok(newDialogs.every(entry => entry.controlOk), 'every claim/recheck approval was confirmed via synthetic private /approve');

      assert.equal(item5.sharesTotalIrr, '600000000', 'sharesTotalIrr equals gross');
      assert.equal(item5.sharesSumMatchesGross, true, 'sharesSumMatchesGross true');
      assert.deepEqual(item5.shares.map(share => ({
        order: share.order, obligationId: share.obligationId, side: share.side, due: share.due,
        originalIrr: share.originalIrr, openIrr: share.openIrr, shareIrr: share.shareIrr, remainingAfterIrr: share.remainingAfterIrr
      })), [
        { order: 1, obligationId: obligationIds.o500, side: 'receivable', due: '2026-01-15', originalIrr: '500000000', openIrr: '500000000', shareIrr: '500000000', remainingAfterIrr: '100000000' },
        { order: 2, obligationId: obligationIds.o200, side: 'receivable', due: '2026-01-15', originalIrr: '200000000', openIrr: '200000000', shareIrr: '100000000', remainingAfterIrr: '0' }
      ], 'Q-22 closest-amount order: 500M then 100M on 200M obligation');
      assert.ok(item5.shares.every(share => ['pending', 'applied'].includes(share.status)), 'share status pending or applied after worker');
      claimId = item5.match.paymentId;
      assert.ok(claimId, 'claim id exposed by the real API');

      const shareView = await h.apiRequest(host.baseUrl, `/api/payment-shares/${claimId}`, { token: ownerToken });
      assert.equal(shareView.status, 200, 'GET /api/payment-shares/{paymentId} 200');
      assert.equal(shareView.json.grossIrr, '600000000');
      assert.equal(shareView.json.sharesTotalIrr, '600000000');
      assert.equal(shareView.json.sharesSumMatchesGross, true);
      assert.equal(shareView.json.shares.length, 2);

      const sharesPanel = page.locator('.shares-panel');
      await waitFor(async () => (await sharesPanel.locator('table tbody tr').count()) === 2, 'shares table renders two rows');
      const rows = sharesPanel.locator('table tbody tr');
      const firstRow = normalize(await rows.nth(0).innerText());
      const secondRow = normalize(await rows.nth(1).innerText());
      assert.ok(firstRow.includes(obligationIds.o500) && !firstRow.includes(obligationIds.o200), 'first rendered share row is the 500M obligation');
      assert.ok(secondRow.includes(obligationIds.o200) && !secondRow.includes(obligationIds.o500), 'second rendered share row is the 200M obligation');
      assert.ok(firstRow.includes('دریافتنی (شرکت)'), 'share side label rendered');
      assert.ok(firstRow.includes(DUE_DAY_DISPLAY), 'due date rendered in Persian calendar');
      assert.ok(firstRow.includes(irrText('500000000')), 'row shows original/open/share 500M');
      assert.ok(firstRow.includes(irrText('100000000')), 'row shows remaining receipt 100M after step 1');
      assert.ok(secondRow.includes(irrText('200000000')), 'row shows 200M original/open');
      assert.ok(secondRow.includes(irrText('100000000')), 'row shows 100M share for the 200M obligation');
      assert.ok(secondRow.includes(irrText('0')), 'row shows remaining receipt 0 after step 2');
      const shareStatusLabels = { pending: 'در انتظار ثبت', applied: 'اعمال‌شده', invalidated: 'بی‌اعتبارشده' };
      for (const [label, rowText] of [['first', firstRow], ['second', secondRow]]) {
        assert.ok(Object.values(shareStatusLabels).some(value => rowText.includes(value)),
          `${label} rendered share row carries a known status label`);
      }
      record.shareStatusLabels = shareStatusLabels;

      const panelText = normalize(await sharesPanel.innerText());
      assert.ok(panelText.includes('مبلغ ناخالص فیش'), 'gross tile label');
      assert.ok(panelText.includes('مجموع سهم‌های تعهدات'), 'shares total tile label');
      assert.ok(panelText.includes(MATCH_TAG), 'gross equality tag shown');
      assert.ok(panelText.includes('تعداد تعهدات'), 'obligation count tile label');
      assert.ok(panelText.includes('اسناد کیمیا'), 'Kimia documents tile label');
      assert.ok(panelText.includes('یک جفت'), 'single Kimia pair label');
      assert.ok(panelText.includes('نزدیک‌ترین ماندهٔ تعهد'), 'closest-amount algorithm note shown');
      assert.ok(panelText.includes('سهم عادی / سهم مازاد'), 'over-total split/surplus path note shown');
      assert.ok(panelText.includes(PRIMARY_LABEL), 'primary action label rendered');
      assert.ok(!panelText.includes(MISMATCH_TAG), 'no mismatch tag when shares total equals gross');
      record.e2e1 = {
        claimId,
        shares: item5.shares.map(share => ({ order: share.order, obligationId: share.obligationId, shareIrr: share.shareIrr, remainingAfterIrr: share.remainingAfterIrr })),
        sharesTotalIrr: item5.sharesTotalIrr,
        sharesSumMatchesGross: item5.sharesSumMatchesGross
      };
    });

    await step('e2e-d05u-2-posting-once-balances-once-and-existing-controls', async () => {
      const page = ownerPanel.page;
      const claimKey = String(claimId).replace(/-/g, '');
      const item5Posted = await waitFor(async () => {
        const item = await queueItem(host.baseUrl, ownerToken, 5);
        return item && item.postings?.[0]?.state === 'verified' &&
          item.shares.every(share => share.status === 'applied') ? item : null;
      }, 'real mock posting worker verified one pair and applied both shares', 45000);
      const posting = item5Posted.postings[0];
      assert.equal(posting.amountIrr, '600000000', 'one Kimia pair posts the whole 600M receipt once');
      assert.ok(posting.refA && posting.refB && posting.refA !== posting.refB, 'two distinct mock Kimia references recorded');

      const after = await obligations(host.baseUrl, ownerToken);
      const o300 = after.find(item => item.id === obligationIds.o300);
      const o500 = after.find(item => item.id === obligationIds.o500);
      const o200 = after.find(item => item.id === obligationIds.o200);
      assert.equal(o500.openIrr, '0', '500M obligation fully settled once');
      assert.equal(o500.version, 2, '500M obligation version bumped once');
      assert.equal(o200.openIrr, '100000000', '200M obligation reduced once by 100M');
      assert.equal(o200.version, 2, '200M obligation version bumped once');
      assert.equal(o300.openIrr, '300000000', '300M obligation untouched');
      assert.equal(o300.version, 1, '300M obligation version unchanged');

      const shareView = await h.apiRequest(host.baseUrl, `/api/payment-shares/${claimId}`, { token: ownerToken });
      assert.equal(shareView.status, 200);
      assert.equal(shareView.json.status, 'applied');
      assert.equal(shareView.json.posting.state, 'verified');
      assert.equal(shareView.json.posting.refA, posting.refA);
      assert.equal(shareView.json.posting.refB, posting.refB);
      assert.ok(shareView.json.shares.every(share => share.status === 'applied'), 'all persisted shares applied');

      const calls = await kimiaCalls(host.baseUrl);
      assert.equal(calls.filter(call => call === `submit:${claimKey}`).length, 1, 'exactly one Kimia submit for the claim key');
      assert.equal(calls.filter(call => call.startsWith('submit:')).length, 1, 'no other Kimia submission');
      assert.ok(calls.includes(`lookup:${claimKey}`), 'lookup-before-submit uses the same stable key');

      const sharesPanel = page.locator('.shares-panel');
      await waitFor(async () => normalize(await sharesPanel.innerText()).includes('اعمال‌شده'), 'UI renders applied shares', 30000);
      const panelText = normalize(await sharesPanel.innerText());
      assert.ok(panelText.includes(SUCCESS_TEXT), 'success state for applied shares shown');
      const rows = sharesPanel.locator('table tbody tr');
      assert.equal(await rows.count(), 2, 'two applied share rows remain rendered');
      assert.ok(normalize(await rows.nth(0).innerText()).includes('اعمال‌شده'), 'first row applied status');
      assert.ok(normalize(await rows.nth(1).innerText()).includes('اعمال‌شده'), 'second row applied status');

      const detail = page.locator('.entryform').filter({ has: page.locator('.shares-panel') });
      const detailText = normalize(await detail.innerText());
      const abovePosting = await page.evaluate(() => {
        const shares = document.querySelector('.shares-panel');
        const postingHeading = [...document.querySelectorAll('.entryform h4')]
          .find(node => node.textContent.includes('ثبت مالی ماک'));
        return Boolean(shares && postingHeading &&
          (shares.compareDocumentPosition(postingHeading) & Node.DOCUMENT_POSITION_FOLLOWING));
      });
      assert.equal(abovePosting, true, 'MultiObligationShares renders above PostingReview in the ReviewQueue detail');
      assert.ok(detailText.includes('ثبت مالی ماک · دو مرجع تأیید شد'), 'existing PostingReview label preserved');
      assert.ok(detailText.includes('مرجع اول') && detailText.includes('مرجع دوم'), 'existing posting references labels preserved');
      assert.ok(detailText.includes('وضعیت تطبیق‌شده'), 'existing review status label preserved');
      assert.equal(await page.getByRole('button', { name: 'ذخیره اصلاح', exact: true }).count(), 1, 'existing edit control preserved');
      assert.equal(await page.getByRole('button', { name: 'ثبت بررسی و اجرای مجدد کنترل‌ها', exact: true }).count(), 1, 'existing recheck control preserved');
      assert.equal(await page.getByRole('button', { name: 'پالایش صف', exact: true }).count(), 1, 'existing queue filter control preserved');
      assert.equal(await page.getByRole('button', { name: 'بارخوانی همه', exact: true }).count(), 1, 'existing reload control preserved');
      assert.ok(await page.locator('summary').filter({ hasText: 'پیگیری و واگذاری' }).count() >= 1, 'existing follow-up/transfer section preserved');
      assert.ok(await page.locator('summary').filter({ hasText: 'سابقهٔ بررسی و واگذاری' }).count() >= 1, 'existing history section preserved');

      const primary = page.getByRole('button', { name: PRIMARY_LABEL, exact: true });
      await waitFor(() => primary.isEnabled(), 'primary shares action enabled when shares match gross');
      const promptsBefore = dialogs.filter(entry => entry.type === 'prompt' && !entry.retryPrompt).length;
      await primary.click();
      await waitFor(() => dialogs.filter(entry => entry.type === 'prompt' && !entry.retryPrompt).length > promptsBefore,
        'primary action delegates to the existing approved review command');
      await waitFor(async () => {
        const item = await queueItem(host.baseUrl, ownerToken, 5);
        return item && item.status === 'matched' && item.postings?.[0]?.state === 'verified';
      }, 'idempotent recheck after primary action');
      await delay(4500);
      const afterRetry = await obligations(host.baseUrl, ownerToken);
      assert.equal(afterRetry.find(item => item.id === obligationIds.o500).version, 2, 'no second application on 500M obligation');
      assert.equal(afterRetry.find(item => item.id === obligationIds.o200).openIrr, '100000000', '200M open unchanged after retry');
      assert.equal(afterRetry.find(item => item.id === obligationIds.o200).version, 2, '200M version unchanged after retry');
      assert.equal(afterRetry.find(item => item.id === obligationIds.o300).openIrr, '300000000', '300M open unchanged after retry');
      const callsAfter = await kimiaCalls(host.baseUrl);
      assert.equal(callsAfter.filter(call => call === `submit:${claimKey}`).length, 1, 'primary action never submits a second Kimia pair');
      assert.equal(callsAfter.filter(call => call.startsWith('submit:')).length, 1, 'still a single Kimia submission overall');
      const shareViewAfter = await h.apiRequest(host.baseUrl, `/api/payment-shares/${claimId}`, { token: ownerToken });
      assert.equal(shareViewAfter.json.posting.refA, posting.refA, 'posted references unchanged');
      assert.equal(shareViewAfter.json.posting.refB, posting.refB, 'posted references unchanged');
      record.e2e2 = {
        claimKey,
        refs: { refA: posting.refA, refB: posting.refB },
        balances: { o300: [o300.openIrr, o300.version], o500: [o500.openIrr, o500.version], o200: [o200.openIrr, o200.version] },
        kimiaSubmits: 1
      };
    });

    let item6State = null;
    await step('e2e-d05u-3-over-total-mismatch-blocked', async () => {
      const page = ownerPanel.page;
      await page.getByRole('button', { name: `فیش ${faNumber.format(6)}`, exact: true }).click();
      const sharesPanel = page.locator('.shares-panel');
      await sharesPanel.waitFor();
      assert.ok(normalize(await sharesPanel.innerText()).includes(EMPTY_TEXT), 'empty shares state before any over-total claim');
      assert.equal(await sharesPanel.locator('table tbody tr').count(), 0, 'no share rows before the split proposal');

      await page.getByRole('button', { name: 'برداشت فیش', exact: true }).click();
      const recheckButton = page.getByRole('button', { name: 'ثبت بررسی و اجرای مجدد کنترل‌ها', exact: true });
      await waitFor(() => recheckButton.isEnabled(), 'item 6 claim active');
      await page.getByLabel('دلیل اجرای دوباره کنترل‌ها', { exact: true }).fill('بررسی فیش مازاد بر تعهدات');
      await recheckButton.click();
      const proposeButton = page.getByRole('button', { name: 'ثبت پیشنهاد تقسیم', exact: true });
      await proposeButton.waitFor();
      assert.equal(await page.locator('input[name="ordinaryIrr"]').inputValue(), '400000000', 'existing split ordinary defaults to remaining open amount');
      assert.equal(await page.locator('input[name="extraIrr"]').inputValue(), '800000000', 'existing split extra defaults to over-total remainder');
      const held = await queueItem(host.baseUrl, ownerToken, 6);
      assert.equal(held.status, 'reviewed_pending_validation', 'over-total receipt held for validation');
      assert.deepEqual(held.match.reasons, ['OverShare'], 'OverShare reason from real API');
      assert.equal(held.shares, null, 'no obligation shares persisted on the OverShare hold');
      assert.equal(held.match.paymentId, null, 'no claim created by the OverShare hold');

      await page.getByLabel('دلیل پیشنهاد تقسیم', { exact: true }).fill('تقسیم فیش مازاد بر مجموع تعهدات');
      await proposeButton.click();
      const item6 = await waitFor(async () => {
        const item = await queueItem(host.baseUrl, ownerToken, 6);
        return item && item.splits?.[0]?.status === 'split_proposed' && Array.isArray(item.shares) && item.shares.length === 2 ? item : null;
      }, 'over-total split proposed with persisted shares');
      assert.equal(item6.sharesTotalIrr, '400000000', 'shares total is the ordinary portion only');
      assert.equal(item6.sharesSumMatchesGross, false, 'shares do not equal gross for the over-total split');
      assert.equal(item6.splits[0].ordinaryIrr, '400000000', 'ordinary share on existing split path');
      assert.equal(item6.splits[0].extraIrr, '800000000', 'over-total remainder stays on the split/surplus path');
      assert.deepEqual(item6.shares.map(share => [share.order, share.obligationId, share.shareIrr, share.remainingAfterIrr]), [
        [1, obligationIds.o300, '300000000', '100000000'],
        [2, obligationIds.o200, '100000000', '0']
      ], 'ordinary 400M is shared 300M then 100M over current open obligations');
      assert.equal((item6.postings ?? []).length, 0, 'unapproved over-total split has no posting operation');
      const unchanged = await obligations(host.baseUrl, ownerToken);
      assert.equal(unchanged.find(item => item.id === obligationIds.o300).version, 1, 'split proposal does not change obligations');
      assert.equal(unchanged.find(item => item.id === obligationIds.o200).openIrr, '100000000', 'split proposal does not apply shares');

      await waitFor(async () => normalize(await sharesPanel.innerText()).includes(MISMATCH_TAG), 'mismatch tag rendered', 20000);
      const panelText = normalize(await sharesPanel.innerText());
      assert.ok(panelText.includes(MISMATCH_TEXT), 'mismatch error text rendered');
      assert.ok(panelText.includes('اختلاف ' + irrText('800000000')), 'mismatch difference 800M IRR shown');
      assert.ok(panelText.includes('ثبت تا اصلاح یا ارجاع به بررسی ممکن نیست.'), 'mismatch blocking message shown');
      assert.ok(panelText.includes('مازاد بر مجموع تعهدات به‌عنوان سهم تعهد ثبت نمی‌شود'), 'over-total remainder note rendered');
      assert.equal(await sharesPanel.locator('table tbody tr').count(), 2, 'mismatch shares table rendered');
      const primary = page.getByRole('button', { name: PRIMARY_LABEL, exact: true });
      assert.equal(await primary.isDisabled(), true, 'primary apply action is disabled on mismatch');
      const postsBefore = ownerTrack.requests.filter(entry => entry.path === '/api/review/queue/6').length;
      await primary.click({ force: true, timeout: 1000 }).catch(() => {});
      await delay(500);
      assert.equal(ownerTrack.requests.filter(entry => entry.path === '/api/review/queue/6').length, postsBefore,
        'disabled mismatch action issued no request');
      assert.equal(await page.getByRole('button', { name: 'تأیید تقسیم', exact: true }).count(), 1,
        'existing split/surplus approval control preserved on the mismatch path');
      item6State = item6;
      record.e2e3 = {
        sharesTotalIrr: item6.sharesTotalIrr,
        sharesSumMatchesGross: item6.sharesSumMatchesGross,
        split: { ordinaryIrr: item6.splits[0].ordinaryIrr, extraIrr: item6.splits[0].extraIrr },
        differenceIrr: '800000000'
      };
    });

    await step('e2e-d05u-3-unauthorized-hidden-and-server-403', async () => {
      const managerToken = env.manifest.managerToken;
      const denied = [
        ['GET', '/api/review/queue', undefined],
        ['GET', `/api/payment-shares/${claimId}`, undefined],
        ['POST', '/api/review/queue/5', { action: 'recheck', reason: 'unauthorized probe', slipId: item5Slip, expectedVersion: 99 }],
        ['POST', '/api/review/queue/6/split', { action: 'propose', key: crypto.randomUUID(), expectedVersion: 99, reason: 'unauthorized probe', slipId: item6Slip, reviewVersion: 99, ordinaryIrr: '100', extraIrr: '100' }]
      ];
      for (const [method, apiPath, body] of denied) {
        const response = await h.apiRequest(host.baseUrl, apiPath, { token: managerToken, method, body });
        assert.equal(response.status, 403, `manager ${method} ${apiPath} denied with 403 (got ${response.status})`);
      }
      const anonymous = await h.apiRequest(host.baseUrl, '/api/review/queue', {});
      assert.equal(anonymous.status, 401, 'anonymous review queue read denied with 401');
      const wrongToken = await h.apiRequest(host.baseUrl, '/api/review/queue', { token: 'f'.repeat(64) });
      assert.equal(wrongToken.status, 401, 'invalid access key denied with 401');

      const managerPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      panels.push(managerPanel);
      await waitForLoginReady(managerPanel, managerToken, { rail: false });
      const managerPage = managerPanel.page;
      assert.equal(await managerPage.locator('.rail-nav .rail-link').filter({ hasText: REVIEW_TAB }).count(), 0,
        'manager has no review-queue navigation');
      assert.equal(await managerPage.locator('.shares-panel').count(), 0, 'manager renders no multi-obligation shares controls');
      assert.equal(await managerPage.getByRole('button', { name: PRIMARY_LABEL }).count(), 0, 'manager sees no shares primary action');
      await managerPanel.context.close();
      record.e2e3Auth = { managerDenied: denied.map(([method, apiPath]) => `${method} ${apiPath}`), anonymous: anonymous.status, wrongToken: wrongToken.status };
    });

    await step('e2e-d05u-4-responsive-dark-mobile-no-overflow', async () => {
      const page = ownerPanel.page;
      const visual = [];
      if (shotsDir) fs.mkdirSync(shotsDir, { recursive: true });
      for (const messageId of [5, 6]) {
        await page.setViewportSize({ width: 1440, height: 900 });
        await page.emulateMedia({ colorScheme: 'light' });
        await page.getByRole('button', { name: `فیش ${faNumber.format(messageId)}`, exact: true }).click();
        await page.locator('.shares-panel').waitFor();
        for (const [width, height] of [[1440, 900], [1024, 768], [768, 900], [390, 844]]) {
          for (const scheme of ['light', 'dark']) {
            await page.setViewportSize({ width, height });
            await page.emulateMedia({ colorScheme: scheme });
            await page.waitForTimeout(120);
            const metrics = await page.evaluate(() => {
              const panel = document.querySelector('.shares-panel');
              return {
                scrollWidth: document.documentElement.scrollWidth,
                clientWidth: document.documentElement.clientWidth,
                dark: matchMedia('(prefers-color-scheme: dark)').matches,
                background: getComputedStyle(document.body).backgroundColor,
                direction: getComputedStyle(document.documentElement).direction,
                sharesVisible: Boolean(panel),
                heading: panel?.querySelector('h3')?.textContent.trim() || '',
                tiles: panel ? panel.querySelectorAll('.metrics article').length : 0,
                rows: panel ? panel.querySelectorAll('table tbody tr').length : 0
              };
            });
            assert.ok(metrics.scrollWidth <= metrics.clientWidth + 1,
              `shares panel overflows at ${width}px ${scheme} message ${messageId}: ${JSON.stringify(metrics)}`);
            assert.equal(metrics.dark, scheme === 'dark', `color scheme ${scheme} active at ${width}px`);
            if (scheme === 'dark') assert.notEqual(metrics.background, 'rgb(244, 241, 234)', 'dark surface active');
            assert.equal(metrics.sharesVisible, true, 'shares panel visible');
            assert.equal(metrics.heading, SHARES_HEADING, 'shares heading visible');
            assert.equal(metrics.tiles, 4, 'four tiles visible');
            assert.equal(metrics.rows, 2, 'two share rows visible');
            assert.equal(metrics.direction, 'rtl', 'RTL layout');
            visual.push({ messageId, width, scheme, overflow: metrics.scrollWidth - metrics.clientWidth });
            if (shotsDir) {
              await page.screenshot({ path: path.join(shotsDir, `d05u-msg${messageId}-${width}-${scheme}.png`) });
            }
          }
        }
      }
      await page.setViewportSize({ width: 1440, height: 900 });
      await page.emulateMedia({ colorScheme: 'light' });
      record.visual = visual;
    });

    await step('real-loopback-api-zero-interception-and-clean', async () => {
      const challengePaths = ['/api/review/queue/5', '/api/review/queue/6', '/api/review/queue/6/split'];
      await waitFor(() => ownerTrack.responses.filter(entry => entry.status === 403).every(entry => entry.body !== null),
        'tracked approval challenge bodies');
      const challenges = ownerTrack.responses.filter(entry => entry.status === 403);
      assert.ok(challenges.length >= 6, 'each owner mutation used a real approval challenge');
      for (const entry of challenges) {
        assert.ok(challengePaths.includes(entry.path), `unexpected 403 on ${entry.path}`);
        assert.ok(entry.body && (entry.body.approvalRequired === true || entry.body.approvalPending === true),
          `403 on ${entry.path} is a verified real approval challenge`);
      }
      assert.ok(pathIncludes(ownerTrack, '/api/review/queue/5'), 'queue item 5 approval flow tracked');
      const allowedChallenges = new Set(challengePaths.map(apiPath => 'POST ' + apiPath));
      let excluded = 0;
      for (const panel of panels) {
        const before = panel.failedResponses.length;
        panel.failedResponses = panel.failedResponses.filter(entry => !(
          entry.status === 403 && allowedChallenges.has(entry.method + ' ' + entry.path)));
        excluded += before - panel.failedResponses.length;
        h.assertClean(panel);
        assert.equal(panel.interceptCalls.length, 0, 'zero page.route interception registered');
        assert.ok(panel.api.length > 0, 'browser issued real API calls');
        assert.ok(panel.api.every(entry => entry.origin === panel.baseUrl), 'all /api calls hit the loopback real host');
      }
      const promptDialogs = dialogs.filter(entry => !entry.retryPrompt && entry.type === 'prompt');
      assert.equal(promptDialogs.length, 6, 'six UI mutations used the existing approval prompt');
      assert.ok(promptDialogs.every(entry => entry.controlOk), 'every approval prompt confirmed via synthetic private chat');
      record.api = {
        calls: panels.reduce((sum, panel) => sum + panel.api.length, 0),
        challenge403: excluded,
        approvalPrompts: promptDialogs.length,
        panels: panels.length
      };
    });

    record.dialogs = dialogs.map(entry => ({ type: entry.type, message: entry.message, controlOk: entry.controlOk, retryPrompt: !!entry.retryPrompt }));
    record.steps = results;
    record.passed = results.filter(entry => entry.status === 'pass').length;
    record.total = results.length;
    const reportFile = h.writeReport(NAME, record);
    console.log(`${NAME}: ${record.passed}/${record.total} passed`);
    console.log(`report: ${reportFile}`);
  } catch (error) {
    console.error(error);
    record.steps = results;
    record.passed = results.filter(entry => entry.status === 'pass').length;
    record.total = results.length;
    record.failure = error.message;
    try { console.log(`report: ${h.writeReport(NAME, record)}`); } catch { /* best effort */ }
    process.exitCode = 1;
  } finally {
    if (browser) await browser.close().catch(() => {});
    if (host) await host.stop().catch(() => {});
    if (env) await env.cleanup();
  }
})();

function pathIncludes(track, apiPath) {
  return track.requests.some(entry => entry.path === apiPath && entry.approval);
}