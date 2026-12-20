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
  const root = '00000000-0000-4000-8000-000000000001';
  const ordinaryId = '00000000-0000-4000-8000-000000000002';
  const extraId = '00000000-0000-4000-8000-000000000003';
  const item = {messageId:2,group:'-1201',customer:'12',slipId:'slip-split',version:7,sourceRevision:1,
    readingVersion:1,timing:'over_share',readability:'readable',booking:'not_booked',collection:'unknown',
    status:'reviewed_pending_validation',bank:'Test A',amountIrr:'5500000000',canEdit:true,fields:{},
    history:[],transferTargets:[],splitRemainingIrr:'5000000000',splits:[]};
  const split = {paymentId:root,version:1,grossIrr:item.amountIrr,ordinaryIrr:'5000000000',extraIrr:'500000000',
    status:'split_proposed',reason:'synthetic',canApprove:true};
  await page.route('**/api/state', route => route.fulfill({json:{role:'operator',
    state:{messages:[],orders:[],entries:[],groups:[],activity:[]}}}));
  await page.route('**/api/review/queue?*', route => route.fulfill({json:[item]}));
  await page.route('**/api/review/queue/2/split', route => {
    commands.push(route.request().postDataJSON());
    item.splits = [split];
    return route.fulfill({json:split});
  });
  await page.route('**/api/payment-splits/'+root, route => {
    const command = route.request().postDataJSON();
    commands.push(command);
    const status = command.action==='approve'?'split_approved':'non_payment_reported';
    Object.assign(split,{status,canApprove:false,canReport:command.action==='approve',
      ordinary:{id:ordinaryId,amountIrr:split.ordinaryIrr,status},surplus:{id:extraId,amountIrr:split.extraIrr,status}});
    return route.fulfill({json:split});
  });
  try {
    await page.goto(panel);
    await page.getByRole('button',{name:'صف بررسی فیش',exact:true}).click();
    await page.getByRole('button',{name:'فیش ۲',exact:true}).click();
    assert.equal(await page.getByLabel('بخش عادی (ریال)').inputValue(),'5000000000');
    assert.equal(await page.getByLabel('بخش مازاد (ریال)').inputValue(),'500000000');
    await page.getByLabel('بخش عادی (ریال)').fill('۵۰۰۰۰۰۰۰۰۰');
    await page.getByLabel('دلیل پیشنهاد تقسیم').fill('synthetic');
    await page.getByRole('button',{name:'ثبت پیشنهاد تقسیم'}).click();
    await page.getByRole('heading',{name:'در انتظار تأیید تقسیم'}).waitFor();
    assert.equal(await page.getByText(ordinaryId,{exact:true}).count(),0);
    await page.getByLabel('دلیل تأیید تقسیم').fill('synthetic');
    await page.getByRole('button',{name:'تأیید تقسیم',exact:true}).click();
    await page.getByText(ordinaryId,{exact:true}).waitFor();
    await page.getByText(extraId,{exact:true}).waitFor();
    await page.getByLabel('مستند عدم واریز').fill('bank case');
    await page.getByLabel('دلیل گزارش عدم واریز').fill('synthetic');
    await page.getByRole('button',{name:'ثبت گزارش عدم واریز'}).click();
    await page.getByRole('heading',{name:'عدم واریز گزارش شده'}).waitFor();
    assert.equal(await page.getByRole('cell',{name:'عدم واریز گزارش شده',exact:true}).count(),2);
    assert.deepEqual(commands.map(command=>[command.action,command.expectedVersion]),
      [['propose',0],['approve',1],['report_non_payment',1]]);
    assert.equal(commands[0].ordinaryIrr,'5000000000');
    assert.equal(commands[0].extraIrr,'500000000');
    assert.equal(new Set(commands.map(command=>command.key)).size,3);
    assert.deepEqual(errors,[]);
    console.log('S17A Chromium split workflow passed');
  } finally { await browser.close(); }
})().catch(error=>{console.error(error);process.exitCode=1;});
