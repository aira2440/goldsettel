// Exercise the compiled RTL panel with loopback-only synthetic API responses.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');

(async () => {
  const panel = process.env.GOLDSETTLE_TEST_PANEL;
  assert.ok(panel && /^http:\/\/127\.0\.0\.1:[0-9]+$/.test(panel));
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM_PATH || undefined, headless:true, args:['--no-sandbox']});
  const page = await browser.newPage();
  const posts = [];
  const errors = [];
  const planId = 'c2338215-8428-4451-b320-128779541570';
  const request = {id:1,messageId:1,introducingCustomer:'0012',status:'approved',
    accounts:[{version:1,complete:true,mask:'••••0007'}],
    revisions:[{version:2,totalIrr:'1231',totalToman:'123.1',due:'2026-01-15',limits:{split:true,method:'روش نمونه'}}],
    notifications:[]};
  const versions = {requestVersion:2,policyVersion:3,snapshots:{'0021':4}};
  const share = {payer:'0021',amountIrr:'1231',amountToman:'123.1',remainingToman:'0.4',reason:'fewest_instructions'};
  const proposal = {planId,versions,due:'2026-01-15',freeToman:'123.1',remainingToman:'0',shares:[share],
    candidates:[{payer:'0021',reason:'eligible',remainingToman:'123.5'},{payer:'0035',reason:'snapshot_stale',remainingToman:null}]};
  const orders = [];
  page.on('pageerror', error => errors.push(error.message));
  await page.route('**/api/**', route => {
    const path = new URL(route.request().url()).pathname;
    if (path === '/api/state') return route.fulfill({json:{role:'owner',allocationEnabled:true,state:{
      owner:101,groups:[],messages:[],orders,entries:[],activity:[],receiveRequests:[request]
    }}});
    const body = route.request().postDataJSON();
    posts.push({path,body});
    if (path === '/api/receive-requests/1/allocation-proposal') return route.fulfill({json:proposal});
    if (path === '/api/receive-requests/1/allocation-reservation') {
      if (posts.length === 2) return route.fulfill({status:503,json:{error:'پاسخ رزرو موقتاً نامعلوم است'}});
      orders.push({id:1,receiver:'0012',payer:'0021',payerChat:-2101,day:'2026-01-15',amount:123,
        paid:0,allocationToman:share.amountToman,receiveRequestId:1,accountVersion:1,instructionStatus:'queued'});
      return route.fulfill({json:{planId,shares:[{...share,orderId:1}]}});
    }
    return route.fulfill({status:400,json:{error:'Unexpected browser action'}});
  });
  try {
    await page.goto(panel);
    await page.getByRole('button',{name:'درخواست‌های حساب',exact:true}).click();
    await page.getByText('پیشنهاد و رزرو سهم‌ها',{exact:true}).click();
    await page.getByRole('button',{name:'محاسبهٔ پیشنهاد'}).click();
    const row = page.getByRole('row').filter({hasText:'0021'});
    await row.getByText('123.1 تومان',{exact:true}).waitFor();
    await row.getByText('0.4 تومان',{exact:true}).waitFor();
    await row.getByText('کمترین تعداد دستور در سررسید مؤثر',{exact:true}).waitFor();
    await page.getByText('مانده منقضی',{exact:false}).waitFor();
    const reserve = page.getByRole('button',{name:'ثبت رزرو',exact:true});
    await reserve.click();
    await page.getByText('پاسخ رزرو موقتاً نامعلوم است',{exact:true}).waitFor();
    await reserve.click();
    await page.getByText('رزرو ثبت شد و دستورها در صف قرار گرفتند.',{exact:true}).waitFor();
    assert.equal(posts[0].body.method,'روش نمونه');
    assert.deepEqual(posts[1].body,posts[2].body);
    assert.deepEqual(posts[2].body.versions,versions);
    await page.getByRole('button',{name:'دستورهای پرداخت',exact:true}).click();
    await page.getByRole('row').filter({hasText:'GS-1'}).getByText('در صف دستور',{exact:true}).waitFor();
    assert.equal(await page.getByRole('button',{name:'ارسال',exact:true}).count(),0);
    assert.deepEqual(errors,[]);
    console.log(JSON.stringify({exactToman:true,reason:true,payerCapacity:true,retryKeyPreserved:true,dispatchBlocked:true,pageErrors:errors.length}));
  } finally { await browser.close(); }
})().catch(error=>{console.error(error);process.exitCode=1;});
