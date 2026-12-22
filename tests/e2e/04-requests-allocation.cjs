'use strict';
// 04-requests-allocation.cjs — BS-14..BS-16: receive-request statuses and every action
// (increase, destination, approve, freeze), allocation proposal + reserve with retries,
// notifications and the source-message link.
const assert = require('node:assert/strict');
const h = require('./lib/harness.cjs');
const fixtures = require('./lib/fixtures.cjs');
const controls = require('./lib/controls.cjs');
const manifest = require('./manifest.cjs');

const NAME = '04-requests-allocation';

function requestView(overrides = {}) {
  return {
    id: 1, messageId: 1, introducingCustomer: '0012', status: 'draft',
    accounts: [{
      version: 1, complete: true, mask: '••••0007', actualOwner: 'صاحب مستقل',
      ownerSource: 'مدرک صاحب', identifierSource: 'مدرک شناسه', bank: 'بانک نمونه', reportedBank: 'بانک نمونه'
    }],
    revisions: [{
      version: 1, totalIrr: '1231', totalToman: '123.1', due: '2026-01-15',
      limits: { split: true, minimumIrr: null, maximumIrr: null, count: null, method: 'روش نمونه' },
      fieldInputs: {}, at: '2026-01-15T14:25:00Z', sourceRevision: 0
    }],
    notifications: [],
    ...overrides
  };
}

function requestsState() {
  return fixtures.baseState({
    messages: [1, 2, 3, 4].map(id => fixtures.message({
      id, customer: id === 4 ? '21' : '12', other: undefined, status: 'review', intent: 'account', revision: 0
    })),
    receiveRequests: [
      requestView({ id: 1, messageId: 1, status: 'draft' }),
      requestView({
        id: 2, messageId: 2, status: 'approved',
        notifications: [{ orderId: 5, accountVersion: 1, status: 'queued' }]
      }),
      requestView({ id: 3, messageId: 3, status: 'frozen' }),
      requestView({ id: 4, messageId: 4, status: 'cancelled' })
    ]
  });
}

const planId = 'c2338215-8428-4451-b320-128779541570';
const versions = { requestVersion: 1, policyVersion: 3, snapshots: { '0021': 4 } };
const share = { payer: '0021', amountIrr: '1231', amountToman: '123.1', remainingToman: '0.4', reason: 'fewest_instructions' };
const proposal = {
  planId, versions, due: '2026-01-15', freeToman: '123.1', remainingToman: '0', shares: [share],
  candidates: [
    { payer: '0021', reason: 'eligible', remainingToman: '123.5' },
    { payer: '0035', reason: 'snapshot_stale', remainingToman: null }
  ]
};

function createRequestsApi(overrides = {}) {
  const state = requestsState();
  const api = fixtures.createApi({
    state,
    config: { role: 'owner', allocationEnabled: true, receiveApprovalsEnabled: true, ...(overrides.config || {}) },
    handlers: {
      'POST /api/receive-requests/2/allocation-proposal': ctx => ctx.json(proposal),
      'POST /api/receive-requests/2/allocation-reservation': ctx => {
        const posts = api.callsFor('POST', '/api/receive-requests/2/allocation-reservation');
        if (posts.length === 1) return ctx.json({ error: 'پاسخ رزرو موقتاً نامعلوم است' }, 503);
        return ctx.json({ planId, shares: [{ ...share, orderId: 1 }] });
      },
      'POST /api/receive-requests/1': ctx => changeRequest(api, 1, ctx),
      'POST /api/receive-requests/2': ctx => changeRequest(api, 2, ctx),
      'POST /api/receive-requests/3': ctx => changeRequest(api, 3, ctx)
    },
    ...(overrides.handlers ? { handlers: { ...overrides.handlers } } : {})
  });
  return api;
}

let received = [];
function changeRequest(api, id, ctx) {
  received.push({ id, body: ctx.body });
  const index = api.state.receiveRequests.findIndex(request => request.id === id);
  const request = api.state.receiveRequests[index];
  const current = request.revisions.at(-1);
  const next = { ...current, version: current.version + 1 };
  if (ctx.body.action === 'increase') {
    api.state.receiveRequests[index] = { ...request, revisions: [...request.revisions, { ...next, totalIrr: '1236', totalToman: '123.6' }] };
  } else if (ctx.body.action === 'destination') {
    const replacement = {
      version: request.accounts.length + 1, complete: true, mask: '••••0007', actualOwner: ctx.body.actualOwner,
      ownerSource: ctx.body.ownerSource, identifierSource: ctx.body.identifierSource,
      bank: ctx.body.bank, reportedBank: ctx.body.bank
    };
    api.state.receiveRequests[index] = { ...request, status: 'frozen', accounts: [...request.accounts, replacement], revisions: [...request.revisions, next] };
  } else if (ctx.body.action === 'approve') {
    api.state.receiveRequests[index] = { ...request, status: 'approved', revisions: [...request.revisions, next] };
  } else if (ctx.body.action === 'freeze') {
    api.state.receiveRequests[index] = { ...request, status: 'cancelled', revisions: [...request.revisions, next] };
  }
  return ctx.json(api.state.receiveRequests[index]);
}

(async () => {
  const result = h.createResult(NAME);
  const staticServer = await h.startStatic();
  const browser = await h.launch();
  try {
    await result.test('requests-statuses-notifications-and-source', async () => {
      received = [];
      const api = createRequestsApi();
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      await page.locator('.rail-nav .rail-link').filter({ hasText: 'درخواست‌های حساب' }).click();
      await page.getByRole('heading', { name: 'درخواست‌های حساب', exact: true }).waitFor();
      for (const text of ['درخواست ۱ · پیش‌نویس', 'درخواست ۲ · تأیید حساب', 'درخواست ۳ · ارسال تازه متوقف', 'درخواست ۴ · لغوشده']) {
        await page.getByRole('heading', { name: text, exact: true }).waitFor();
      }
      assert.equal(await page.getByText('در انتظار پیگیری', { exact: false }).count(), 1, 'notification review list rendered');
      await page.getByText('۱۴۰۴/۱۰/25', { exact: false }).count().catch(() => 0);

      // Compute the allocation proposal on the approved request so every proposal control is rendered.
      await page.locator('details').filter({ has: page.getByText('پیشنهاد و رزرو سهم‌ها', { exact: true }) })
        .locator('summary').click();
      await page.getByRole('button', { name: 'محاسبهٔ پیشنهاد', exact: true }).click();
      await page.getByRole('button', { name: 'ثبت رزرو', exact: true }).waitFor();

      result.screen('shell:owner', 'panel:owner:requests');
      await controls.crawlScreen(page, ['shell:owner', 'panel:owner:requests'], manifest, { record: result.record });

      // Source message link opens the inbox detail.
      await page.locator('article').filter({ has: page.getByRole('heading', { name: 'درخواست ۴ · لغوشده', exact: true }) })
        .getByRole('button', { name: 'دیدن پیام منبع', exact: true }).click();
      await page.getByRole('heading', { name: 'پیام #4 · مشتری 21', exact: true }).waitFor();
      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-16');
    });

    await result.test('receive-request-actions', async () => {
      received = [];
      const api = createRequestsApi();
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      await page.locator('.rail-nav .rail-link').filter({ hasText: 'درخواست‌های حساب' }).click();
      await page.getByRole('heading', { name: 'درخواست‌های حساب', exact: true }).waitFor();
      const draft = page.locator('article').filter({ has: page.getByRole('heading', { name: 'درخواست ۱ · پیش‌نویس', exact: true }) });

      // increase with exact payload
      await draft.getByLabel('افزایش، ریال').fill('۵');
      await draft.getByLabel('منشأ افزایش').fill('مدرک مصنوعی افزایش');
      await draft.getByRole('button', { name: 'ثبت افزایش', exact: true }).click();
      await page.getByText('تغییر درخواست ثبت شد.', { exact: true }).waitFor();
      const increase = received.find(item => item.id === 1 && item.body.action === 'increase');
      assert.equal(increase.body.expectedVersion, 1);
      assert.equal(increase.body.deltaIrr, '۵');
      assert.equal(increase.body.evidence, 'مدرک مصنوعی افزایش');
      assert.match(increase.body.key, /^[0-9a-f-]{36}$/);

      // destination change through the account fields
      await draft.getByText('تغییر مقصد حساب', { exact: true }).click();
      await draft.getByLabel('نوع شناسه').selectOption('iban');
      await draft.getByLabel('شناسهٔ مقصد').fill('IR119870000000000000000007');
      await draft.getByLabel('منشأ شناسه').fill('مدرک شناسه');
      await draft.getByLabel('نام صاحب حساب', { exact: true }).fill('صاحب مستقل');
      await draft.getByLabel('منشأ نام صاحب حساب').fill('مدرک صاحب حساب');
      await draft.getByLabel('بانک در مدرک معرفی').fill('بانک نمونه');
      await draft.getByRole('button', { name: 'ذخیرهٔ نسخهٔ تازه', exact: true }).click();
      await page.waitForFunction(() => !document.body.innerText.includes('درخواست ۱ · پیش‌نویس'));
      const destination = received.find(item => item.id === 1 && item.body.action === 'destination');
      assert.equal(destination.body.expectedVersion, 2);
      assert.equal(destination.body.kind, 'iban');
      assert.equal(destination.body.identifier, 'IR119870000000000000000007');
      assert.equal(destination.body.actualOwner, 'صاحب مستقل');
      assert.equal(destination.body.ownerSource, 'مدرک صاحب حساب');
      assert.equal(destination.body.identifierSource, 'مدرک شناسه');
      assert.equal(destination.body.bank, 'بانک نمونه');
      assert.equal(destination.body.sourceRevision, 0);
      await page.getByRole('heading', { name: 'درخواست ۱ · ارسال تازه متوقف', exact: true }).waitFor();

      // approve on the frozen request (account stays complete after the destination change)
      const frozen = page.locator('article').filter({ has: page.getByRole('heading', { name: 'درخواست ۱ · ارسال تازه متوقف', exact: true }) });
      await frozen.getByText('تأیید مستقل حساب', { exact: true }).click();
      await frozen.getByLabel('شناسه در مدرک بانک').fill('IR119870000000000000000007');
      await frozen.getByLabel('صاحب حساب در مدرک بانک').fill('صاحب مستقل');
      await frozen.getByLabel('ارجاع مدرک بانک').fill('مدرک بانک مصنوعی');
      await frozen.getByRole('button', { name: 'ثبت تأیید مستقل', exact: true }).click();
      await page.getByRole('heading', { name: 'درخواست ۱ · تأیید حساب', exact: true }).waitFor();
      const approve = received.find(item => item.id === 1 && item.body.action === 'approve');
      assert.deepEqual(
        { action: approve.body.action, bankIdentifier: approve.body.bankIdentifier, bankOwner: approve.body.bankOwner, evidence: approve.body.evidence },
        { action: 'approve', bankIdentifier: 'IR119870000000000000000007', bankOwner: 'صاحب مستقل', evidence: 'مدرک بانک مصنوعی' }
      );

      // freeze / cancel with reason
      const approved = page.locator('article').filter({ has: page.getByRole('heading', { name: 'درخواست ۱ · تأیید حساب', exact: true }) });
      await approved.getByText('لغو و توقف ارسال', { exact: true }).click();
      await approved.getByLabel('دلیل لغو').fill('دلیل لغو مصنوعی');
      await approved.getByRole('button', { name: 'لغو درخواست', exact: true }).click();
      await page.getByRole('heading', { name: 'درخواست ۱ · لغوشده', exact: true }).waitFor();
      const freeze = received.find(item => item.id === 1 && item.body.action === 'freeze');
      assert.equal(freeze.body.reason, 'دلیل لغو مصنوعی');
      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-14');
    });

    await result.test('allocation-proposal-reserve', async () => {
      const api = createRequestsApi();
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
      await page.locator('.rail-nav .rail-link').filter({ hasText: 'درخواست‌های حساب' }).click();
      const approved = page.locator('article').filter({ has: page.getByRole('heading', { name: 'درخواست ۲ · تأیید حساب', exact: true }) });
      await approved.getByText('پیشنهاد و رزرو سهم‌ها', { exact: true }).click();
      await approved.getByRole('button', { name: 'محاسبهٔ پیشنهاد', exact: true }).click();
      await approved.getByText('کمترین تعداد دستور در سررسید مؤثر', { exact: true }).waitFor();
      assert.deepEqual(api.lastCall('POST', '/api/receive-requests/2/allocation-proposal').body, { method: 'روش نمونه' });
      // proposal view: share row, reasons (failure reason for excluded candidate), effective due in Persian.
      await approved.getByText('مانده منقضی').waitFor();
      await approved.getByText('۱۴۰۴/۱۰/۲۵', { exact: false }).first().waitFor();
      const reserve = approved.getByRole('button', { name: 'ثبت رزرو', exact: true });
      await reserve.click();
      await page.getByText('پاسخ رزرو موقتاً نامعلوم است', { exact: true }).waitFor();
      await reserve.click();
      await page.getByText('رزرو ثبت شد و دستورها در صف قرار گرفتند.', { exact: true }).waitFor();
      const reserveCalls = api.callsFor('POST', '/api/receive-requests/2/allocation-reservation');
      assert.equal(reserveCalls.length, 2);
      assert.deepEqual(reserveCalls[0].body, reserveCalls[1].body, 'retry keeps the same payload/key');
      assert.equal(reserveCalls[1].body.planId, planId);
      assert.deepEqual(reserveCalls[1].body.versions, versions);
      assert.match(reserveCalls[1].body.key, /^[0-9a-f-]{36}$/);
      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-15');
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
