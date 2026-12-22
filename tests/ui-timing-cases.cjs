const assert = require('node:assert/strict');
const { chromium } = require('playwright');

(async () => {
  const panel = process.env.GOLDSETTLE_TEST_PANEL;
  assert.ok(panel && /^http:\/\/127\.0\.0\.1:[0-9]+$/.test(panel));
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM_PATH || undefined,headless:true,args:['--no-sandbox']});
  const day = '2026-01-15';
  const actions = [];
  const pageErrors = [];
  let status = 'pending', owner = null, version = 1, disposition = null, finalReference = null;

  async function openPanel(role) {
    const page = await browser.newPage();
    page.on('pageerror', error=>pageErrors.push(error.message));
    await page.route('**/api/**', route=>{
      const path = new URL(route.request().url()).pathname;
      switch (path) {
        case '/api/state':
          return route.fulfill({json:role==='manager' ? {role} : {role,state:{owner:101,groups:[],messages:[],orders:[],entries:[],activity:[]}}});
        case '/api/settlement-day':
          return route.fulfill({json:{today:'2026-01-16',canClose:false,extraLedger:[],cases:[{
            id:'receipt:1:0:slip-1',messageId:1,heldIrr:'1231',originalDay:day,currentDay:'2026-01-16',ageDays:1,
            timing:{reason:'BoundaryPending',due:day,bankDay:day,bankTime:'18:00:00',precision:'second'},
            evidence:'مدرک مصنوعی',orderId:1,receiveRequestId:4,status,owner,version,actions,disposition,finalReference,
            assignmentTargets:role==='owner' && status==='pending' ? ['101'] : [],
            canRequestEvidence:role==='owner' && status==='claimed',
            canDecide:role==='manager' && status==='awaitingEvidence',
            canFinalize:role==='manager' && status==='decided'
          }]}});
        case '/api/settlement-day/cases/receipt%3A1%3A0%3Aslip-1': {
          const values = route.request().postDataJSON();
          assert.equal(values.expectedVersion,version++);
          actions.push({...values,version,actor:role==='manager'?'104':'101'});
          switch (values.action) {
            case 'assign': owner=values.target;status='claimed';break;
            case 'request_evidence': status='awaitingEvidence';break;
            case 'decide': disposition={value:values.outcome,reason:values.reason};status='decided';break;
            case 'close': finalReference=values.finalReference;status='closed';break;
            default: throw new Error('Unexpected case command');
          }
          return route.fulfill({status:204});
        }
        default: return route.fulfill({status:404});
      }
    });
    await page.goto(panel);
    if (role==='owner') await page.getByRole('button',{name:'بستن روز و موارد زمانی',exact:true}).click();
    return page;
  }
  try {
    const operator = await openPanel('owner');
    const boundary = operator.getByRole('row').filter({hasText:'پرداخت در ۱۸:۰۰:۰۰'});
    await boundary.getByText('۱٬۲۳۱ ریال',{exact:true}).waitFor();
    assert.match(await boundary.textContent(), /۱۴۰۴\/۱۰\/۲۵ ۱۸:۰۰:۰۰/);
    assert.match(await boundary.textContent(), /۱۴۰۴\/۱۰\/۲۶/);
    await boundary.getByText('گردش پرونده').click();
    await boundary.getByLabel('دلیل واگذاری').fill('واگذاری مصنوعی');
    await boundary.getByRole('button',{name:'واگذاری پرونده'}).click();
    await boundary.getByText('واگذارشده',{exact:false}).waitFor();
    await boundary.getByText('گردش پرونده').click();
    await boundary.getByLabel('مدرک درخواستی و دلیل').fill('مدرک مصنوعی لازم است');
    await boundary.getByRole('button',{name:'ثبت درخواست مدرک'}).click();
    await boundary.getByText('در انتظار مدرک',{exact:false}).waitFor();
    assert.equal(await operator.getByRole('button',{name:'ثبت تصمیم مدیر'}).count(),0);
    await operator.close();

    const manager = await openPanel('manager');
    const managerCase = manager.getByRole('row').filter({hasText:'پرداخت در ۱۸:۰۰:۰۰'});
    await managerCase.getByText('گردش پرونده').click();
    await managerCase.getByLabel('نوع تصمیم').selectOption('record');
    await managerCase.getByLabel('دلیل تصمیم مدیر').fill('تعیین تکلیف مصنوعی');
    await managerCase.getByRole('button',{name:'ثبت تصمیم مدیر'}).click();
    await managerCase.getByText('تصمیم ثبت شده، در انتظار اثبات اقدام',{exact:false}).waitFor();
    await managerCase.getByText('گردش پرونده').click();
    await managerCase.getByLabel('مدرک اقدام').fill('اثبات مصنوعی اقدام');
    await managerCase.getByLabel('مرجع نهایی اقدام').fill('000013');
    await managerCase.getByLabel('دلیل بستن پرونده').fill('بستن مصنوعی پرونده');
    await managerCase.getByRole('button',{name:'بستن پرونده'}).click();
    await managerCase.getByText('بسته‌شده',{exact:false}).waitFor();
    await managerCase.getByText('گردش پرونده').click();
    await managerCase.getByText('000013',{exact:true}).waitFor();
    assert.equal(await managerCase.getByRole('button',{name:'بستن پرونده'}).count(),0);
    assert.deepEqual(actions.map(action=>action.action),['assign','request_evidence','decide','close']);
    assert.deepEqual(pageErrors,[]);
    console.log(JSON.stringify({nextDay:true,assigned:true,evidenceRequested:true,managerDecision:true,finalReference,pageErrors:0}));
  } finally { await browser.close(); }
})().catch(error=>{console.error(error);process.exitCode=1;});
