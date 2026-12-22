'use strict';
// 07-settlement-timing.cjs — BS-24..BS-25: close-day form validation and submit, closed-day
// snapshots/notices/extra ledger, and the timing-case workflow (assign → request evidence →
// return → manager decision → finalize) driven across the owner and manager branches.
const assert = require('node:assert/strict');
const h = require('./lib/harness.cjs');
const fixtures = require('./lib/fixtures.cjs');
const controls = require('./lib/controls.cjs');
const manifest = require('./manifest.cjs');

const NAME = '07-settlement-timing';
const DAY = '2026-01-15';
const TODAY = '2026-01-16';

function timing(reason = 'BoundaryPending') {
  return {
    reason, due: DAY, bankDay: DAY, bankTime: '18:00:00', precision: 'second',
    sentAt: `${DAY}T18:01:00+03:30`, ingestedAt: `${DAY}T18:02:00+03:30`, closedAt: `${DAY}T18:00:10+03:30`
  };
}

function settlementCase(id, overrides = {}) {
  return {
    id, messageId: 1, heldIrr: '1231', originalDay: DAY, currentDay: TODAY, ageDays: 1,
    timing: timing(), evidence: 'مدرک مصنوعی', orderId: 1, receiveRequestId: 4,
    status: 'pending', owner: null, version: 1, actions: [], disposition: null, finalReference: null,
    assignmentTargets: [], canRequestEvidence: false, canDecide: false, canReturnToEvidence: false,
    canFinalize: false, ...overrides
  };
}

function richCases() {
  return [
    // 1: pending with assignment targets and evidence history
    settlementCase('receipt:1:0:slip-1', {
      messageId: 1, assignmentTargets: ['101'],
      history: [{ recordedAt: '2026-01-15T18:05:00Z', evidence: 'شاهد مصنوعی', timing: timing('AfterCutoffReview') }]
    }),
    // 2: claimed, owner may request evidence
    settlementCase('receipt:2:0:slip-2', {
      messageId: 2, status: 'claimed', owner: '101', canRequestEvidence: true, canOpenEvidence: true,
      timing: timing('PostCloseExtra')
    }),
    // 3: awaiting evidence, manager may decide or return
    settlementCase('receipt:3:0:slip-3', {
      messageId: 3, status: 'awaitingEvidence', owner: '102', canDecide: true, canReturnToEvidence: true,
      timing: timing('OverShare')
    }),
    // 4: decided, manager may finalize
    settlementCase('receipt:4:0:slip-4', {
      messageId: 4, status: 'decided', owner: '104', canFinalize: true,
      disposition: { value: 'credit', reason: 'پیشنهاد اعتبار مصنوعی' },
      creditProposal: true, creditProposalStale: true,
      timing: timing('UnknownTime')
    }),
    // 5: closed with history/actions and a final reference; no evidence open button
    settlementCase('receipt:5:0:slip-5', {
      messageId: 5, status: 'closed', owner: '104', canOpenEvidence: false, version: 4,
      finalReference: '000013',
      actions: [{ version: 1, actor: '104', at: '2026-01-15T19:00:00Z', reason: 'بستن مصنوعی', proof: 'اثبات مصنوعی' }],
      timing: timing('LateSubmission')
    })
  ];
}

function settlementConfig(overrides = {}) {
  return {
    today: TODAY,
    canClose: true,
    cases: richCases(),
    closedDays: [{
      day: DAY, closedAt: `${DAY}T18:00:10+03:30`, evidence: 'دلیل بستن مصنوعی',
      outstanding: [{ orderId: 1, outstandingIrr: '1231' }]
    }],
    notices: [{ day: DAY, kind: 'close', status: 'confirmed' }],
    extraLedger: [{ caseId: 'receipt:2:0:slip-2', amountIrr: '1500' }],
    ...overrides
  };
}

function baseState() {
  return fixtures.baseState({
    messages: [1, 2, 3, 4, 5].map(id => fixtures.message({ id, customer: '12' })),
    orders: [fixtures.order({ id: 1, receiver: '0012', payer: '0021', payerChat: -2101, day: DAY })]
  });
}

function createSettlementApi(options = {}) {
  const settlementDay = options.settlementDay ?? settlementConfig();
  const api = fixtures.createApi({
    state: options.manager ? null : baseState(),
    config: {
      role: options.manager ? 'manager' : 'owner',
      settlementDay,
      ...(options.dashboard ? { dashboard: options.dashboard } : {})
    },
    handle: ctx => {
      if (ctx.method === 'POST' && ctx.path === '/api/settlement-day/close') {
        const day = ctx.body.day;
        settlementDay.closedDays = [
          ...settlementDay.closedDays,
          { day, closedAt: `${day}T18:00:10+03:30`, evidence: ctx.body.evidence, outstanding: [{ orderId: 1, outstandingIrr: '1231' }] }
        ];
        settlementDay.notices = [...settlementDay.notices, { day, kind: 'close', status: 'confirmed' }];
        return ctx.json({ day });
      }
      if (ctx.method === 'POST' && ctx.path.startsWith('/api/settlement-day/cases/')) {
        const raw = decodeURIComponent(ctx.path.slice('/api/settlement-day/cases/'.length));
        const item = settlementDay.cases.find(entry => entry.id === raw);
        if (!item) return ctx.json({ error: 'پرونده پیدا نشد.' }, 404);
        if (ctx.body.expectedVersion !== item.version) return ctx.json({ error: 'نسخهٔ پرونده تغییر کرده است.' }, 409);
        const version = item.version + 1;
        const action = { version, actor: ctx.body.actor ?? '101', at: '2026-01-15T19:00:00Z', reason: ctx.body.reason ?? '' };
        if (ctx.body.proof) action.proof = ctx.body.proof;
        item.version = version;
        item.actions = [...item.actions, action];
        if (ctx.body.action === 'assign') {
          item.owner = ctx.body.target;
          item.status = 'claimed';
          item.assignmentTargets = [];
          item.canRequestEvidence = true;
        } else if (ctx.body.action === 'request_evidence') {
          item.status = 'awaitingEvidence';
          item.canRequestEvidence = false;
          item.canDecide = true;
          item.canReturnToEvidence = true;
        } else if (ctx.body.action === 'return_to_evidence') {
          item.status = 'awaitingEvidence';
          item.canDecide = true;
          item.canReturnToEvidence = false;
        } else if (ctx.body.action === 'decide') {
          item.status = 'decided';
          item.disposition = { value: ctx.body.outcome, reason: ctx.body.reason };
          item.canDecide = false;
          item.canReturnToEvidence = false;
          item.canFinalize = true;
        } else if (ctx.body.action === 'close') {
          item.status = 'closed';
          item.finalReference = ctx.body.finalReference;
          item.canFinalize = false;
        } else {
          return ctx.json({ error: 'عملیات نامعتبر' }, 400);
        }
        return ctx.empty(204);
      }
      return undefined;
    }
  });
  return api;
}

async function openSettlement(page) {
  await page.getByRole('heading', { name: 'صف پیام‌ها', exact: true }).waitFor();
  await page.locator('.rail-nav .rail-link').filter({ hasText: 'بستن روز و موارد زمانی' }).click();
  await page.getByRole('heading', { name: 'بستن روز و موارد زمانی', exact: true }).waitFor();
  await page.getByText('پرداخت در ۱۸:۰۰:۰۰', { exact: true }).waitFor();
}

function rowFor(page, text) {
  return page.getByRole('row').filter({ hasText: text });
}

async function ensureOpen(summary) {
  const details = summary.locator('xpath=ancestor::details[1]');
  if (!(await details.evaluate(element => element.open))) await summary.click();
}

(async () => {
  const result = h.createResult(NAME);
  const staticServer = await h.startStatic();
  const browser = await h.launch();
  try {
    await result.test('close-day-validation-and-submit', async () => {
      const api = createSettlementApi({ settlementDay: settlementConfig() });
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      await openSettlement(page);

      // Every rendered control (cases, closed-day details, extra ledger, close form) matches.
      result.screen('shell:owner', 'panel:owner:settlement', 'panel:any:settlement');
      await controls.crawlScreen(page, ['shell:owner', 'panel:owner:settlement', 'panel:any:settlement'], manifest, { record: result.record });

      // Closed-day ledger and notices render.
      await page.getByText('دفتر مازاد پس از بستن روز', { exact: true }).waitFor();
      await page.getByText('receipt:2:0:slip-2', { exact: true }).waitFor();
      await page.getByText('اعلان بستن · تحویل تأیید شد', { exact: true }).waitFor();
      await page.getByText('دلیل بستن مصنوعی', { exact: true }).waitFor();
      // Case 4 shows disposition, credit proposal and stale notices; the closed case shows its reference.
      await page.getByText(/^پیشنهاد اعتبار · /).waitFor();
      await page.getByText('پیشنهاد اعتبار در انتظار اعتبارسنجی', { exact: true }).waitFor();
      await page.getByText('مدرک پیشنهاد اعتبار تغییر کرده و به بررسی نیاز دارد.', { exact: true }).waitFor();
      await page.getByText('مرجع نهایی اقدام 000013').waitFor();
      // History observation and Persian bank time in the case row.
      const boundary = rowFor(page, 'پرداخت در ۱۸:۰۰:۰۰');
      assert.match(await boundary.textContent(), /۱۴۰۴\/۱۰\/۲۵ ۱۸:۰۰:۰۰/);
      assert.match(await boundary.textContent(), /۱۴۰۴\/۱۰\/۲۶/);
      await boundary.getByText('۱٬۲۳۱ ریال', { exact: true }).waitFor();
      await boundary.getByText('شاهد مصنوعی', { exact: false }).first().waitFor();

      // Evidence button opens the inbox message.
      await page.getByRole('button', { name: 'فیش ۱', exact: true }).click();
      await page.getByRole('heading', { name: 'پیام #1 · مشتری 12', exact: true }).waitFor();
      await page.locator('.rail-nav .rail-link').filter({ hasText: 'بستن روز و موارد زمانی' }).click();
      await page.getByRole('heading', { name: 'بستن روز و موارد زمانی', exact: true }).waitFor();

      // Validation: non-Persian date input → invalid.
      const dayInput = page.locator('form.entryform input[type=text]').first();
      const evidence = page.getByLabel('ارجاع یا دلیل بستن', { exact: true });
      await dayInput.fill('نامعتبر');
      await evidence.fill('دلیل مصنوعی بستن');
      await page.getByRole('button', { name: 'بستن روز', exact: true }).click();
      await page.getByRole('alert').filter({ hasText: 'تاریخ روز تسویه معتبر نیست.' }).waitFor();
      assert.equal(api.callsFor('POST', '/api/settlement-day/close').length, 0);

      // Validation: a day after today is rejected in Persian input.
      await dayInput.fill('۱۴۰۴/۱۰/۲۷');
      await page.getByRole('button', { name: 'بستن روز', exact: true }).click();
      await page.getByRole('alert').filter({ hasText: 'روز تسویه نمی‌تواند بعد از امروز باشد.' }).waitFor();
      assert.equal(api.callsFor('POST', '/api/settlement-day/close').length, 0);

      // Valid close: Persian date converted to Gregorian ISO in the payload.
      await dayInput.fill('۱۴۰۴/۱۰/۲۵');
      await dayInput.blur();
      await page.getByRole('button', { name: 'بستن روز', exact: true }).click();
      await page.getByText('بستن روز ثبت شد.', { exact: true }).waitFor();
      const close = api.callsFor('POST', '/api/settlement-day/close');
      assert.equal(close.length, 1);
      assert.deepEqual(close[0].body, { day: DAY, evidence: 'دلیل مصنوعی بستن' });
      await page.getByText(/بسته‌شده در/, { exact: false }).last().waitFor();
      h.assertClean(page);
      await page.context().close();
      result.scenario('BS-24');
    });

    await result.test('timing-case-workflow', async () => {
      const settlementDay = settlementConfig({
        canClose: false,
        closedDays: [],
        notices: [],
        extraLedger: [],
        cases: [
          settlementCase('receipt:1:0:slip-1', {
            messageId: 1, assignmentTargets: ['101'], evidence: 'مدرک مصنوعی'
          }),
          settlementCase('receipt:3:0:slip-3', {
            messageId: 3, status: 'awaitingEvidence', owner: '102', canDecide: true, canReturnToEvidence: true,
            timing: timing('OverShare')
          })
        ]
      });

      // Owner: assign the pending case, then request evidence.
      const ownerApi = createSettlementApi({ settlementDay });
      const owner = await h.panelPage(browser, { fixture: ownerApi, baseUrl: staticServer.url });
      await openSettlement(owner);
      const boundary = rowFor(owner, 'پرداخت در ۱۸:۰۰:۰۰');
      await boundary.getByText('گردش پرونده', { exact: true }).click();
      await boundary.getByLabel('دلیل واگذاری', { exact: true }).fill('واگذاری مصنوعی');
      await boundary.getByRole('button', { name: 'واگذاری پرونده', exact: true }).click();
      await boundary.getByText('واگذارشده', { exact: false }).first().waitFor();
      await boundary.getByText('گردش پرونده', { exact: true }).click();
      await boundary.getByLabel('مدرک درخواستی و دلیل', { exact: true }).fill('مدرک مصنوعی لازم است');
      await boundary.getByRole('button', { name: 'ثبت درخواست مدرک', exact: true }).click();
      await boundary.getByText('در انتظار مدرک', { exact: false }).first().waitFor();
      assert.equal(await owner.getByRole('button', { name: 'ثبت تصمیم مدیر', exact: true }).count(), 0);
      h.assertClean(owner);
      await owner.context().close();

      // Manager: return to evidence, decide, finalize.
      const managerApi = createSettlementApi({ settlementDay, manager: true });
      const dialogs = [];
      const manager = await h.panelPage(browser, { fixture: managerApi, baseUrl: staticServer.url });
      manager.on('dialog', async dialog => { dialogs.push(dialog.type()); await dialog.dismiss(); });
      await manager.getByRole('heading', { name: 'داشبورد تسویه', exact: true }).waitFor();
      await manager.getByRole('heading', { name: 'بستن روز و موارد زمانی', exact: true }).waitFor();
      result.screen('manager-shell', 'dashboard:core', 'panel:manager:settlement');
      await controls.crawlScreen(manager, ['manager-shell', 'dashboard:core', 'panel:manager:settlement'], manifest, { record: result.record });
      const managerRow = rowFor(manager, 'پرداخت در ۱۸:۰۰:۰۰');
      await ensureOpen(managerRow.getByText('گردش پرونده', { exact: true }));
      await managerRow.getByLabel('دلیل بازگشت برای بررسی مدرک', { exact: true }).fill('بازگشت مصنوعی برای مدرک');
      await managerRow.getByRole('button', { name: 'بازگشت برای بررسی مدرک', exact: true }).click();
      await managerRow.getByRole('button', { name: 'بازگشت برای بررسی مدرک', exact: true }).waitFor({ state: 'hidden' });
      await ensureOpen(managerRow.getByText('گردش پرونده', { exact: true }));
      await managerRow.locator('select[name=outcome]').selectOption('record');
      await managerRow.getByLabel('دلیل تصمیم مدیر', { exact: true }).fill('تعیین تکلیف مصنوعی');
      await managerRow.getByRole('button', { name: 'ثبت تصمیم مدیر', exact: true }).click();
      await managerRow.getByText('تصمیم ثبت شده، در انتظار اثبات اقدام', { exact: false }).first().waitFor();
      await ensureOpen(managerRow.getByText('گردش پرونده', { exact: true }));
      await managerRow.getByLabel('مدرک اقدام', { exact: true }).fill('اثبات مصنوعی اقدام');
      await managerRow.getByLabel('مرجع نهایی اقدام', { exact: true }).fill('000013');
      await managerRow.getByLabel('دلیل بستن پرونده', { exact: true }).fill('بستن مصنوعی پرونده');
      await managerRow.getByRole('button', { name: 'بستن پرونده', exact: true }).click();
      await managerRow.getByText('بسته‌شده', { exact: false }).first().waitFor();
      await ensureOpen(managerRow.getByText('گردش پرونده', { exact: true }));
      await managerRow.getByText('مرجع نهایی اقدام 000013').waitFor();
      assert.equal(await managerRow.getByRole('button', { name: 'بستن پرونده', exact: true }).count(), 0);

      // Verify the posted bodies and ordering.
      const decoded = settlementDay.cases[0].actions;
      assert.equal(decoded.length, 5);
      assert.ok(settlementDay.cases[0].finalReference === '000013');
      const actions = [];
      for (const call of ownerApi.calls.concat(managerApi.calls)) {
        if (call.method === 'POST' && call.path.startsWith('/api/settlement-day/cases/')) actions.push(call.body.action);
      }
      assert.deepEqual(actions, ['assign', 'request_evidence', 'return_to_evidence', 'decide', 'close']);
      assert.equal(dialogs.length, 0, 'manager branch needs no native prompt for timing cases');
      h.assertClean(manager);
      await manager.context().close();
      result.scenario('BS-25');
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
