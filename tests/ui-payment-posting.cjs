const assert = require('node:assert/strict');
const { chromium } = require('playwright');

(async () => {
  const panel = process.env.GOLDSETTLE_TEST_PANEL;
  assert.match(panel ?? '', /^http:\/\/127\.0\.0\.1:[0-9]+$/);
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM_PATH, args:['--no-sandbox']});
  const page = await browser.newPage();
  const errors = [];
  const commands = [];
  page.on('pageerror', error => errors.push(error.message));
  const paymentId = '00000000-0000-4000-8000-000000000018';
  const posting = {paymentId,state:'partial',amountIrr:'1231',openIrr:'1231',bankStatus:'pending_credited',
    collectionStatus:'unknown',refA:'opaque-fixture-A',canReport:false};
  const item = {messageId:2,group:'-1201',customer:'21',slipId:'slip-fixture',version:7,sourceRevision:1,
    readingVersion:1,timing:'ordinary_eligible',readability:'readable',booking:'not_booked',collection:'unknown',
    status:'matched',bank:'Fixture',amountIrr:'1231',fields:{},history:[],transferTargets:[],postings:[posting]};
  await page.route('**/api/state', route => route.fulfill({json:{role:'operator',
    state:{messages:[],orders:[],entries:[],groups:[],activity:[]}}}));
  await page.route('**/api/review/queue?*', route => route.fulfill({json:[item]}));
  await page.route('**/api/payments/'+paymentId+'/non-payment', route => {
    commands.push(route.request().postDataJSON());
    if(commands.length===1) return route.abort();
    Object.assign(posting,{canReport:false,correctionState:'unknown',correctionReason:'lookup_unresolved'});
    return route.fulfill({json:posting});
  });
  try {
    await page.goto(panel);
    await page.getByRole('button',{name:'صف بررسی فیش',exact:true}).click();
    await page.getByRole('button',{name:'فیش ۲',exact:true}).click();
    await page.getByRole('heading',{name:'ثبت مالی ماک · ثبت ناقص',exact:true}).waitFor();
    assert.equal(await page.getByText('opaque-fixture-B',{exact:true}).count(),0);
    assert.equal(await page.getByRole('button',{name:'ثبت گزارش عدم واریز',exact:true}).count(),0);
    Object.assign(posting,{state:'verified',openIrr:'0',refB:'opaque-fixture-B',canReport:true,version:7,requestId:1,orderId:2,delivery:{state:'sent',attempts:[{at:'2026-01-01T10:00:00Z',outcome:'sent'}]}});
    await page.getByRole('button',{name:'بارخوانی همه',exact:true}).click();
    await page.getByRole('heading',{name:'ثبت مالی ماک · دو مرجع تأیید شد',exact:true}).waitFor();
    await page.getByText('opaque-fixture-B',{exact:true}).waitFor();
    await page.getByText('خلاصهٔ تلگرام · ارسال شد',{exact:true}).waitFor();
    await page.getByLabel('مستند عدم واریز').fill('bank case');
    await page.getByLabel('دلیل گزارش عدم واریز').fill('synthetic');
    const report = page.getByRole('button',{name:'ثبت گزارش عدم واریز',exact:true});
    await report.click();
    await page.waitForFunction(()=>!Array.from(document.querySelectorAll('button'))
      .find(button=>button.textContent==='ثبت گزارش عدم واریز').disabled);
    await report.click();
    await page.getByText('عدم واریز گزارش شده · اصلاح مالی نتیجهٔ نامعلوم',{exact:true}).waitFor();
    await page.getByText('استعلام قطعی در دسترس نیست',{exact:true}).waitFor();
    assert.deepEqual(commands.map(command=>command.reason),['synthetic','synthetic']);
    assert.equal(commands[0].key,commands[1].key);
    assert.equal(await page.getByRole('button',{name:'ثبت گزارش عدم واریز',exact:true}).count(),0);
    assert.deepEqual(errors,[]);
    console.log('S18 Chromium partial, verified and unresolved correction views passed');
  } finally { await browser.close(); }
})().catch(error=>{console.error(error);process.exitCode=1;});
