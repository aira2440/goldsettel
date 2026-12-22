'use strict';
// 06-reviews.cjs — BS-20..BS-23: review queue filters and detail, receipt matching with
// the selected order, crop comparison, attachment download, claim → field correction →
// depositor confirmation → recheck, substitute reference, workflow action, verified
// two-reference posting + summary delivery, non-payment report retry and split review
// approve/report (including the approval prompt cancel path).
const assert = require('node:assert/strict');
const h = require('./lib/harness.cjs');
const fixtures = require('./lib/fixtures.cjs');
const controls = require('./lib/controls.cjs');
const manifest = require('./manifest.cjs');

const NAME = '06-reviews';

async function waitForCall(api, method, path, predicate, label) {
  for (let attempt = 0; attempt < 120; attempt += 1) {
    const found = api.callsFor(method, path).some(call => predicate(call));
    if (found) return;
    await new Promise(resolve => setTimeout(resolve, 50));
  }
  throw new Error(`timed out waiting for ${method} ${path}${label ? ` (${label})` : ''}`);
}

function readings() {
  const slip = (id, tracking, uncertain) => ({
    id,
    region: { x: 50, y: 15, width: 300, height: 180 },
    uncertain,
    fields: { tracking, amount: '1231', fee: '200' },
    depositor: 'واریزکننده اصلی',
    evidence: [{ label: 'qr', raw: 'https://synthetic.invalid/receipt', method: 'zbar-qr' }]
  });
  return [
    { version: 1, outcome: 'review', unavailable: [], pages: [{ number: 1, slips: [slip('slip-a', '00041', [])] }] },
    { version: 2, outcome: 'review', unavailable: [], pages: [{ number: 1, slips: [slip('slip-b', 'AB-0007', ['tracking'])] }] }
  ];
}

function editItem(overrides = {}) {
  return {
    messageId: 2, group: '-1201', customer: '21', slipId: 'slip-current', version: 7,
    sourceRevision: 1, readingVersion: 1, timing: 'over_share', readability: 'readable',
    booking: 'not_booked', collection: 'unknown', status: 'reviewed_pending_validation',
    bank: 'بانک نمونه', amountIrr: '5500000000', day: '2026-01-16',
    canClaim: false, canEdit: true, canSubmit: true,
    fields: { depositor: { value: 'واریزکننده ثبت‌شده', source: 'OCR' } },
    originalDepositor: 'واریزکننده اصلی', depositor: 'واریزکننده ثبت‌شده', depositorApproval: null,
    tracking: 'AB-0007',
    history: [{
      version: 1, action: 'claim', field: null, before: null, after: null, source: null,
      reason: 'برداشت اولیه', actor: '301', at: '2026-01-15T12:00:00Z'
    }],
    transferTargets: ['301', '302'], orderId: 4, matchInstructions: [4, 5],
    match: {
      allocationId: 4, reasons: ['possible_duplicate', 'evidence_required'], bankStatus: 'pending_credited',
      collectionStatus: 'unknown', missing: ['tracking'], policyVersion: 3, ruleVersion: 'synthetic-1',
      identifier: 'AB-0007', identifierLabel: 'tracking', candidates: [4],
      comparison: {
        messageId: 1, slipId: 'slip-earlier', version: 11, reason: 'possible_duplicate',
        bank: 'بانک نمونه', day: '2026-01-15', amountIrr: '105', tracking: '00034', cropAvailable: true
      }
    },
    splitRemainingIrr: '5000000000',
    splits: [{
      paymentId: 'root-split', version: 1, grossIrr: '5500000000', ordinaryIrr: '5000000000',
      extraIrr: '500000000', status: 'split_held', reason: 'دلیل تقسیم مصنوعی',
      timingCaseId: 'receipt:2:0:slip-1', canApprove: true, canReport: true
    }],
    postings: [{
      paymentId: 'pay-1', state: 'verified', amountIrr: '1231', openIrr: '0',
      refA: 'ref-A-1', refB: 'ref-B-1', canReport: true, version: 3, requestId: 1, orderId: 4,
      collectionStatus: 'reported_unpaid',
      delivery: { state: 'sent', attempts: [{ at: '2026-01-15T14:00:00Z', outcome: 'sent' }], followUp: false }
    }],
    ...overrides
  };
}

function claimItem(overrides = {}) {
  return {
    messageId: 3, group: '-1201', customer: '21', slipId: 'slip-claim', version: 2,
    sourceRevision: 0, readingVersion: 0, timing: 'late', readability: 'unreadable',
    booking: 'not_booked', collection: 'unknown', status: 'open', bank: 'بانک نمونه',
    amountIrr: '800000', day: '2026-01-15', canClaim: true, canEdit: false, canSubmit: false,
    fields: {}, originalDepositor: null, depositor: null, depositorApproval: null,
    tracking: '00041', history: [], transferTargets: ['301'], orderId: null,
    ...overrides
  };
}

function reviewState(items) {
  return fixtures.baseState({
    messages: [
      fixtures.message({ id: 1, customer: '21', kind: 'document', intent: 'receipt', text: 'فیش مقایسه', status: 'review', file: true }),
      fixtures.message({
        id: 2, customer: '21', kind: 'document', intent: 'receipt', text: 'فیش مصنوعی دوم', status: 'review',
        file: true, receiptReadings: readings()
      }),
      fixtures.message({ id: 3, customer: '21', kind: 'document', intent: 'receipt', text: 'فیش مصنوعی سوم', status: 'review', file: true })
    ],
    orders: [
      fixtures.order({ id: 4, receiver: '0012', payer: '21', payerChat: -1201, day: '2026-01-15' }),
      fixtures.order({ id: 5, receiver: '0012', payer: '21', payerChat: -1201, day: '2026-01-15' })
    ]
  });
}

function applyQueueCommand(item, command, actor = '301') {
  const next = { ...item, version: item.version + 1 };
  if (command.action === 'claim') {
    Object.assign(next, { owner: actor, canClaim: false, canEdit: true, claimExpires: '2026-01-15T15:00:00Z', status: 'claimed' });
  } else if (command.action === 'save_field') {
    const fields = { ...(next.fields ?? {}), [command.field]: { value: command.value, source: command.source } };
    Object.assign(next, { fields });
    if (command.field === 'depositor') {
      Object.assign(next, { depositor: command.value, depositorApproval: null, canSubmit: false, status: 'open' });
    }
    if (command.field === 'date') next.day = command.value;
  } else if (command.action === 'confirm_depositor') {
    Object.assign(next, {
      canSubmit: true,
      depositorApproval: { actor, at: '2026-01-15T14:59:31Z', source: command.source }
    });
  } else if (command.action === 'approve_substitute') {
    Object.assign(next, {
      substitute: { label: command.label, value: command.value },
      tracking: command.value,
      match: { ...(next.match ?? {}), identifier: command.value, identifierLabel: command.label }
    });
  } else if (command.action === 'recheck') {
    Object.assign(next, { status: 'matched', orderId: command.orderId, canSubmit: false });
  } else if (['request_evidence', 'escalate', 'follow_up', 'reject', 'transfer'].includes(command.action)) {
    const history = [...(next.history ?? []), {
      version: next.version, action: command.action, field: null, before: null, after: null,
      source: null, reason: command.reason, actor, at: '2026-01-15T15:00:00Z'
    }];
    Object.assign(next, { history });
    if (command.action === 'transfer' && command.target) next.owner = command.target;
  } else {
    throw new Error(`unexpected queue action ${command.action}`);
  }
  return next;
}

function createReviewApi(options = {}) {
  const items = options.items ?? [editItem(), claimItem()];
  const api = fixtures.createApi({
    state: reviewState(),
    config: { role: 'owner', reviewQueue: items, ...(options.config || {}) },
    handlers: {
      'POST /api/review/queue/2': ctx => {
        const index = api.config.reviewQueue.findIndex(item => item.messageId === 2);
        const next = applyQueueCommand(api.config.reviewQueue[index], ctx.body);
        api.config.reviewQueue[index] = next;
        return ctx.json(next);
      },
      'POST /api/review/queue/3': ctx => {
        const index = api.config.reviewQueue.findIndex(item => item.messageId === 3);
        const next = applyQueueCommand(api.config.reviewQueue[index], ctx.body);
        api.config.reviewQueue[index] = next;
        return ctx.json(next);
      },
      'POST /api/review/queue/2/split': ctx => {
        const index = api.config.reviewQueue.findIndex(item => item.messageId === 2);
        const item = api.config.reviewQueue[index];
        const splits = item.splits.map(split => ({ ...split, status: 'split_proposed', version: split.version + 1 }));
        api.config.reviewQueue[index] = { ...item, splits };
        return ctx.json(splits[0]);
      },
      'POST /api/payment-splits/root-split': ctx => {
        const index = api.config.reviewQueue.findIndex(item => item.messageId === 2);
        const item = api.config.reviewQueue[index];
        const split = item.splits[0];
        if (ctx.body.action === 'approve' && !ctx.call.approval) {
          return ctx.json({
            approvalRequired: true,
            approval: {
              id: 'apr-split', action: 'تأیید تقسیم', command: '/approve split-synthetic',
              expires: new Date(Date.now() + 180000).toISOString()
            }
          }, 403);
        }
        const status = ctx.body.action === 'approve' ? 'split_approved' : 'non_payment_reported';
        const updated = {
          ...split, status, version: split.version + 1, canApprove: false,
          canReport: ctx.body.action === 'approve',
          ordinary: { id: 'ordinary-id', amountIrr: split.ordinaryIrr, status },
          surplus: { id: 'extra-id', amountIrr: split.extraIrr, status }
        };
        api.config.reviewQueue[index] = { ...item, splits: [updated] };
        return ctx.json(updated);
      },
      'POST /api/approvals/apr-split/cancel': ctx => ctx.empty(204),
      ...(options.handlers || {})
    }
  });
  return api;
}

async function openReviews(page) {
  await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
  await page.locator('.rail-nav .rail-link').filter({ hasText: 'صف بررسی فیش' }).click();
  await page.getByRole('heading', { name: 'صف بررسی فیش', exact: true }).waitFor();
}

function splitBlock(page) {
  return page.locator('div.entryform > div.entryform');
}

(async () => {
  const result = h.createResult(NAME);
  const staticServer = await h.startStatic();
  const browser = await h.launch();
  try {
    await result.test('review-list-filters-and-match', async () => {
      const api = createReviewApi({ items: [editItem()] });
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await openReviews(page);

      // Queue list: row button and filter controls match the manifest.
      await page.getByRole('button', { name: 'فیش ۲', exact: true }).waitFor();
      result.screen('shell:owner', 'panel:owner:reviews');
      await controls.crawlScreen(page, ['shell:owner', 'panel:owner:reviews'], manifest, { record: result.record });

      await page.getByLabel('شناسهٔ گروه', { exact: true }).fill('-1201');
      await page.locator('select[name=cause]').selectOption('late');
      await page.getByRole('button', { name: 'پالایش صف', exact: true }).click();
      await waitForCall(api, 'GET', '/api/review/queue', call => call.query.group === '-1201' && call.query.cause === 'late', 'filtered query');
      await page.getByRole('button', { name: 'بارخوانی همه', exact: true }).click();
      await waitForCall(api, 'GET', '/api/review/queue', call => Object.keys(call.query).length === 0, 'unfiltered query');

      // Open the detail and verify matching + comparison information.
      await page.getByRole('button', { name: 'فیش ۲', exact: true }).click();
      await page.getByRole('heading', { name: 'فیش ۲ · نسخهٔ مدرک ۱ / خوانش ۱', exact: true }).waitFor();
      await page.getByText('احتمال تکرار؛ نیازمند بررسی', { exact: true }).waitFor();
      await page.getByText('خوانش اصل فیش لازم است', { exact: true }).waitFor();
      await page.getByText('وضعیت بانک پایا یا ساتنا در انتظار · وصول مستقل بانک نامشخص', { exact: true }).waitFor();
      await page.getByText('مدرک لازم برای شماره پیگیری', { exact: true }).waitFor();
      await page.getByRole('cell', { name: '00034', exact: true }).waitFor();
      assert.deepEqual(await page.locator('select[name=orderId] option').allTextContents(), ['هنوز پیوند ندارد', 'GS-4', 'GS-5']);

      // Full edit surface matches the manifest (all <details> opened by the crawler).
      result.screen('panel:owner:reviews-edit');
      await controls.crawlScreen(page, ['shell:owner', 'panel:owner:reviews', 'panel:owner:reviews-edit'], manifest, { record: result.record });

      // Receipt readings: older version selection and slip summary.
      await page.locator('section[aria-label="شواهد فیش"] select').selectOption('1');
      await page.getByText('ناحیهٔ ۱ · نیازمند بازبینی', { exact: true }).click();
      await page.getByText('00041', { exact: true }).waitFor();

      // Crop comparison requests both regions with their versions.
      await page.getByRole('button', { name: 'مقایسهٔ تصویر فیش‌ها', exact: true }).click();
      await page.getByRole('img', { name: 'تصویر ناحیهٔ فیش', exact: true }).waitFor();
      await page.getByRole('img', { name: 'تصویر ناحیهٔ فیش مقایسه', exact: true }).waitFor();
      const crops = api.callsFor('GET', /\/api\/review\/queue\/[12]\/crop$/).map(call => [call.path, call.query.slipId, call.query.version]);
      assert.deepEqual(crops.sort(), [
        ['/api/review/queue/1/crop', 'slip-earlier', '11'],
        ['/api/review/queue/2/crop', 'slip-current', '7']
      ]);

      // Attachment download.
      const [download] = await Promise.all([
        page.waitForEvent('download'),
        page.getByRole('button', { name: 'دریافت اصل پیوست', exact: true }).click()
      ]);
      assert.equal(download.suggestedFilename(), 'synthetic.bin');
      assert.equal(await download.failure(), null);

      // Match the receipt to the selected order and re-run the checks.
      await page.locator('select[name=orderId]').selectOption('5');
      await page.getByLabel('دلیل اجرای دوباره کنترل‌ها', { exact: true }).fill('دلیل تطبیق مصنوعی');
      await page.getByRole('button', { name: 'ثبت بررسی و اجرای مجدد کنترل‌ها', exact: true }).click();
      await page.getByText(/^وضعیت تطبیق‌شده/).first().waitFor();
      const recheck = api.callsFor('POST', '/api/review/queue/2').find(call => call.body.action === 'recheck');
      assert.equal(recheck.body.orderId, 5);
      assert.equal(recheck.body.slipId, 'slip-current');
      assert.equal(recheck.body.expectedVersion, 7);
      assert.equal(recheck.body.reason, 'دلیل تطبیق مصنوعی');
      assert.equal(recheck.body.completeUnmappedReference, false);
      assert.equal(recheck.body.followUpAt, null);
      assert.equal(api.callsFor('GET', '/api/review/queue/2/crop').length, 1);

      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-20');
    });

    await result.test('review-empty-state', async () => {
      const api = createReviewApi({ items: [] });
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await openReviews(page);
      await page.getByText('فیشی در این محدوده نیست.', { exact: true }).waitFor();
      h.assertClean(page);
      await page.context().close();
    });

    await result.test('claim-edit-confirm-workflow', async () => {
      const api = createReviewApi({ items: [editItem(), claimItem()] });
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await openReviews(page);
      await page.getByRole('button', { name: 'فیش ۳', exact: true }).click();
      await page.getByRole('heading', { name: 'فیش ۳ · نسخهٔ مدرک ۰ / خوانش ۰', exact: true }).waitFor();
      await page.getByRole('button', { name: 'برداشت فیش', exact: true }).waitFor();
      result.screen('panel:owner:reviews-claim');
      await controls.crawlScreen(page, ['shell:owner', 'panel:owner:reviews', 'panel:owner:reviews-claim'], manifest, { record: result.record });

      // Single-region crop preview before claiming.
      await page.getByRole('button', { name: 'نمایش تصویر برش', exact: true }).click();
      await page.getByRole('img', { name: 'تصویر ناحیهٔ فیش', exact: true }).waitFor();
      const singleCrop = api.callsFor('GET', '/api/review/queue/3/crop');
      assert.equal(singleCrop.length, 1);
      assert.equal(singleCrop[0].query.slipId, 'slip-claim');
      assert.equal(singleCrop[0].query.version, '2');

      // Claim → edit form appears, recheck starts disabled.
      await page.getByRole('button', { name: 'برداشت فیش', exact: true }).click();
      await page.getByRole('button', { name: 'ذخیره اصلاح', exact: true }).waitFor();
      const recheck = page.getByRole('button', { name: 'ثبت بررسی و اجرای مجدد کنترل‌ها', exact: true });
      assert.equal(await recheck.isDisabled(), true, 'recheck disabled before depositor confirmation');
      assert.equal(api.lastCall('POST', '/api/review/queue/3').body.action, 'claim');

      // Save the depositor field name.
      await page.locator('select[name=field]').selectOption('depositor');
      await page.getByLabel('مقدار', { exact: true }).fill('واریزکنندهٔ مصنوعی');
      await page.getByLabel('منبع مدرک', { exact: true }).fill('synthetic original');
      await page.getByLabel('دلیل اصلاح', { exact: true }).fill('synthetic correction');
      await page.getByRole('button', { name: 'ذخیره اصلاح', exact: true }).click();
      await page.getByText('واریزکنندهٔ مصنوعی', { exact: true }).first().waitFor();
      const saveDepositor = api.callsFor('POST', '/api/review/queue/3').at(-1).body;
      assert.equal(saveDepositor.action, 'save_field');
      assert.equal(saveDepositor.field, 'depositor');
      assert.equal(saveDepositor.value, 'واریزکنندهٔ مصنوعی');
      assert.equal(saveDepositor.source, 'synthetic original');
      assert.equal(saveDepositor.slipId, 'slip-claim');
      assert.equal(await recheck.isDisabled(), true, 'recheck disabled until explicit confirmation');

      // Confirm the depositor name explicitly.
      await page.getByLabel('مدرک تأیید نام', { exact: true }).fill('synthetic verification');
      await page.getByLabel('دلیل تأیید نام', { exact: true }).fill('synthetic confirmation');
      await page.getByRole('button', { name: 'تأیید صریح نام واریزکننده', exact: true }).click();
      await page.waitForFunction(() => [...document.querySelectorAll('button')].some(button =>
        button.textContent === 'ثبت بررسی و اجرای مجدد کنترل‌ها' && !button.disabled));
      const confirm = api.callsFor('POST', '/api/review/queue/3').at(-1).body;
      assert.equal(confirm.action, 'confirm_depositor');
      assert.equal(confirm.value, 'واریزکنندهٔ مصنوعی');
      assert.equal(confirm.source, 'synthetic verification');

      // Date field is entered as Persian and submitted as Gregorian ISO.
      await page.locator('select[name=field]').selectOption('date');
      await page.getByLabel('مقدار', { exact: true }).fill('۱۴۰۴/۱۰/۲۵');
      await page.getByLabel('منبع مدرک', { exact: true }).fill('synthetic date doc');
      await page.getByLabel('دلیل اصلاح', { exact: true }).fill('synthetic date correction');
      await page.getByRole('button', { name: 'ذخیره اصلاح', exact: true }).click();
      await waitForCall(api, 'POST', '/api/review/queue/3', call => call.body.field === 'date', 'date save');
      assert.equal(api.callsFor('POST', '/api/review/queue/3').at(-1).body.value, '2026-01-15');

      // Workflow action with Persian follow-up datetime → offset ISO.
      await page.getByText('پیگیری و واگذاری', { exact: true }).click();
      const workflowForm = page.locator('form').filter({ has: page.getByLabel('دلیل اقدام', { exact: true }) });
      await workflowForm.locator('select[name=action]').selectOption('transfer');
      await workflowForm.locator('select[name=target]').selectOption('301');
      await workflowForm.getByLabel('موعد پیگیری (تهران)', { exact: true }).fill('۱۴۰۴/۱۰/۲۵ ۱۸:۰۰');
      await workflowForm.getByLabel('دلیل اقدام', { exact: true }).fill('دلیل انتقال مصنوعی');
      await workflowForm.getByRole('button', { name: 'ثبت اقدام', exact: true }).click();
      await waitForCall(api, 'POST', '/api/review/queue/3', call => call.body.action === 'transfer', 'workflow');
      const workflow = api.callsFor('POST', '/api/review/queue/3').at(-1).body;
      assert.equal(workflow.target, '301');
      assert.equal(workflow.followUpAt, '2026-01-15T18:00:00+03:30');
      assert.equal(workflow.reason, 'دلیل انتقال مصنوعی');
      assert.equal(workflow.slipId, 'slip-claim');
      assert.equal(typeof workflow.expectedVersion, 'number');

      // Recheck with the related order.
      await page.locator('select[name=orderId]').selectOption('4');
      await page.getByLabel('دلیل اجرای دوباره کنترل‌ها', { exact: true }).fill('دلیل بررسی دوباره');
      await recheck.click();
      await page.getByText(/^وضعیت تطبیق‌شده/).first().waitFor();
      const lastCheck = api.callsFor('POST', '/api/review/queue/3').at(-1).body;
      assert.equal(lastCheck.action, 'recheck');
      assert.equal(lastCheck.orderId, 4);

      h.assertClean(page);
      await page.context().close();
    });

    await result.test('posting-verified-and-delivery', async () => {
      const api = createReviewApi({
        items: [editItem()],
        handlers: {
          'POST /api/payments/pay-1/non-payment': ctx => {
            const calls = api.callsFor('POST', '/api/payments/pay-1/non-payment');
            if (calls.length === 1) return ctx.json({ error: 'پاسخ نامعلوم' }, 503);
            const index = api.config.reviewQueue.findIndex(item => item.messageId === 2);
            const item = api.config.reviewQueue[index];
            const postings = item.postings.map(posting => ({
              ...posting, canReport: false, correctionState: 'unknown', correctionReason: 'lookup_unresolved'
            }));
            api.config.reviewQueue[index] = { ...item, postings };
            return ctx.json({ ...item.postings[0], canReport: false, correctionState: 'unknown', correctionReason: 'lookup_unresolved' });
          }
        }
      });
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await openReviews(page);
      await page.getByRole('button', { name: 'فیش ۲', exact: true }).click();

      // Verified two-reference posting + summary delivery.
      await page.getByRole('heading', { name: 'ثبت مالی ماک · دو مرجع تأیید شد', exact: true }).waitFor();
      await page.getByText('مرجع اول ref-A-1 · مرجع دوم ref-B-1', { exact: true }).waitFor();
      await page.getByText('خلاصهٔ تلگرام · ارسال شد', { exact: true }).waitFor();
      await page.getByText('وصول مستقل بانک عدم واریز گزارش شده', { exact: true }).waitFor();
      await page.getByRole('heading', { name: 'متوقف برای بررسی', exact: true }).waitFor();
      await page.getByText('بخش عادی (ریال)', { exact: true }).waitFor();

      // Report non-payment: first attempt fails with a transient error, retry keeps the key.
      const postingForm = page.locator('section.entryform').filter({ hasText: 'ثبت مالی ماک' });
      await postingForm.getByLabel('مستند عدم واریز', { exact: true }).fill('مدرک بانک مصنوعی');
      await postingForm.getByLabel('دلیل گزارش عدم واریز', { exact: true }).fill('دلیل گزارش مصنوعی');
      await postingForm.getByRole('button', { name: 'ثبت گزارش عدم واریز', exact: true }).click();
      await page.getByText('پاسخ نامعلوم', { exact: true }).waitFor();
      await postingForm.getByRole('button', { name: 'ثبت گزارش عدم واریز', exact: true }).click();
      await page.getByText('عدم واریز گزارش شده · اصلاح مالی نتیجهٔ نامعلوم', { exact: true }).waitFor();
      await page.getByText('استعلام قطعی در دسترس نیست', { exact: true }).waitFor();
      const reports = api.callsFor('POST', '/api/payments/pay-1/non-payment');
      assert.equal(reports.length, 2);
      assert.equal(reports[0].body.key, reports[1].body.key, 'retry reuses the idempotency key');
      assert.equal(reports[0].body.reason, 'دلیل گزارش مصنوعی');
      assert.equal(reports[0].body.evidence, 'مدرک بانک مصنوعی');
      assert.equal(reports[0].body.expectedVersion, 3);

      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-21', 'BS-22');
    });

    await result.test('split-review-approve-and-report', async () => {
      const api = createReviewApi({ items: [editItem()] });
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      const dialogs = [];
      let dialogMode = 'cancel';
      page.on('dialog', async dialog => {
        dialogs.push({ type: dialog.type(), defaultValue: dialog.defaultValue(), message: dialog.message() });
        if (dialogMode === 'cancel') await dialog.dismiss();
        else await dialog.accept();
      });
      await openReviews(page);
      await page.getByRole('button', { name: 'فیش ۲', exact: true }).click();
      const split = splitBlock(page);
      await split.getByRole('heading', { name: 'متوقف برای بررسی', exact: true }).waitFor();

      // Propose the split.
      const proposal = page.locator('form.entryform').filter({ hasText: 'پیشنهاد تقسیم مبلغ' });
      assert.equal(await proposal.getByLabel('بخش عادی (ریال)', { exact: true }).inputValue(), '5000000000');
      assert.equal(await proposal.getByLabel('بخش مازاد (ریال)', { exact: true }).inputValue(), '500000000');
      await proposal.getByLabel('بخش عادی (ریال)', { exact: true }).fill('۵۰۰۰۰۰۰۰۰۰');
      await proposal.getByLabel('دلیل پیشنهاد تقسیم', { exact: true }).fill('دلیل تقسیم مصنوعی');
      await proposal.getByRole('button', { name: 'ثبت پیشنهاد تقسیم', exact: true }).click();
      await page.getByRole('heading', { name: 'در انتظار تأیید تقسیم', exact: true }).waitFor();
      const propose = api.callsFor('POST', '/api/review/queue/2/split')[0].body;
      assert.equal(propose.action, 'propose');
      assert.equal(propose.ordinaryIrr, '5000000000');
      assert.equal(propose.extraIrr, '500000000');
      assert.equal(propose.reason, 'دلیل تقسیم مصنوعی');
      assert.equal(propose.expectedVersion, 1);
      assert.equal(propose.slipId, 'slip-current');
      assert.equal(propose.reviewVersion, 7);

      // Approve with the prompt cancelled → cancel endpoint called, error shown.
      dialogMode = 'cancel';
      await split.getByLabel('دلیل تأیید تقسیم', { exact: true }).fill('دلیل تأیید مصنوعی');
      await split.getByRole('button', { name: 'تأیید تقسیم', exact: true }).click();
      await page.getByText('عملیات لغو شد.', { exact: true }).waitFor();
      assert.equal(api.callsFor('POST', '/api/approvals/apr-split/cancel').length, 1);
      assert.equal(dialogs.length, 1);
      assert.equal(dialogs[0].type, 'prompt');
      assert.equal(dialogs[0].defaultValue, '/approve split-synthetic');

      // Approve accepting the prompt → retry carries the approval header.
      dialogMode = 'accept';
      await split.getByRole('button', { name: 'تأیید تقسیم', exact: true }).click();
      await page.getByText('ordinary-id', { exact: true }).waitFor();
      await page.getByText('extra-id', { exact: true }).waitFor();
      await page.getByRole('heading', { name: 'تقسیم تأیید شده', exact: true }).waitFor();
      assert.equal(dialogs.length, 2);
      const splitCalls = api.callsFor('POST', '/api/payment-splits/root-split');
      const approveCalls = splitCalls.filter(call => call.body.action === 'approve');
      assert.equal(approveCalls.length, 3, 'cancelled attempt + 403 then approved retry');
      assert.deepEqual(approveCalls.map(call => call.approval), [null, null, 'apr-split']);
      assert.deepEqual(approveCalls[2].body, approveCalls[1].body);
      assert.deepEqual(approveCalls[2].body, approveCalls[0].body);
      assert.equal(approveCalls[0].body.reason, 'دلیل تأیید مصنوعی');
      assert.equal(approveCalls[0].body.expectedVersion, 2);

      // Report non-payment for both split portions (enabled after approval).
      await split.getByLabel('مستند عدم واریز', { exact: true }).fill('مدرک بانک مصنوعی');
      await split.getByLabel('دلیل گزارش عدم واریز', { exact: true }).fill('دلیل گزارش تقسیم');
      await split.getByRole('button', { name: 'ثبت گزارش عدم واریز', exact: true }).click();
      await split.getByRole('heading', { name: 'عدم واریز گزارش شده', exact: true }).waitFor();
      assert.equal(await split.getByRole('cell', { name: 'عدم واریز گزارش شده', exact: true }).count(), 2);
      const report = api.callsFor('POST', '/api/payment-splits/root-split').at(-1).body;
      assert.equal(report.action, 'report_non_payment');
      assert.equal(report.evidence, 'مدرک بانک مصنوعی');
      assert.equal(report.reason, 'دلیل گزارش تقسیم');
      assert.equal(report.expectedVersion, 3);
      assert.equal(await split.getByRole('button', { name: 'ثبت گزارش عدم واریز', exact: true }).count(), 0);

      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-23');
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
