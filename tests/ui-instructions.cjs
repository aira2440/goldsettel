const assert = require('node:assert/strict');
const { chromium } = require('playwright');

(async () => {
  const panel = process.env.GOLDSETTLE_TEST_PANEL;
  assert.ok(panel && /^http:\/\/127\.0\.0\.1:[0-9]+$/.test(panel));
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM_PATH || undefined, headless:true, args:['--no-sandbox']});
  const page = await browser.newPage();
  const posts = [];
  const errors = [];
  const base = {receiver:'0012',payer:'0021',payerChat:-2101,day:'2026-01-15',amount:123,paid:0,
    allocationToman:'123.1',receiveRequestId:1,accountVersion:1,allocationPlanId:'synthetic-plan'};
  const orders = [
    {...base,id:1,instructionStatus:'pending'},
    {...base,id:2,instructionStatus:'unknown',notificationReviewPending:true},
    {...base,id:3,instructionStatus:'cancellationPending',cancellation:{noticeStatus:'unknown'}}
  ];
  page.on('pageerror', error => errors.push(error.message));
  await page.route('**/api/**', route => {
    const path = new URL(route.request().url()).pathname;
    if (path === '/api/state') return route.fulfill({json:{role:'owner',instructionDispatchEnabled:true,state:{
      owner:101,groups:[],messages:[],orders,entries:[],activity:[],receiveRequests:[{id:1,status:'approved',accounts:[{version:1}]}]
    }}});
    const body = route.request().postDataJSON();
    posts.push({path,body});
    if (path === '/api/order/1/send') {
      orders[0].instructionStatus = 'queued';
      return route.fulfill({json:{id:1,status:'queued'}});
    }
    if (path === '/api/order/2/cancellation' && body.action === 'request') {
      orders[1].instructionStatus = 'cancellationPending';
      orders[1].cancellation = {noticeStatus:'confirmed'};
      return route.fulfill({json:{id:2,status:'cancellationPending'}});
    }
    if (path === '/api/order/2/cancellation' && body.action === 'confirm') {
      orders[1].instructionStatus = 'cancelled';
      return route.fulfill({json:{id:2,status:'cancelled'}});
    }
    return route.fulfill({status:400,json:{error:'Unexpected browser action'}});
  });
  try {
    await page.goto(panel);
    await page.getByRole('button',{name:'دستورهای پرداخت',exact:true}).click();
    const [queued, uncertain, unresolved] = [1,2,3].map(id=>page.getByRole('row').filter({hasText:'GS-'+id}));
    await queued.getByRole('button',{name:'قرار دادن در صف'}).click();
    await queued.getByText('در صف دستور',{exact:true}).waitFor();
    assert.equal(await uncertain.getByRole('button',{name:'قرار دادن در صف'}).count(),0);
    await uncertain.getByText('نیاز به پیگیری مخاطب قبلی',{exact:true}).waitFor();
    await unresolved.getByText('اعلان لغو · ارسال نامعلوم',{exact:true}).waitFor();
    assert.equal(await unresolved.getByText('تأیید آزادسازی رزرو',{exact:true}).count(),0);

    await uncertain.getByText('درخواست لغو',{exact:true}).click();
    await uncertain.getByLabel('دلیل لغو').fill('دلیل مصنوعی');
    await uncertain.getByRole('button',{name:'ثبت درخواست لغو'}).click();
    await uncertain.getByText('لغو در انتظار تطبیق',{exact:true}).waitFor();
    await uncertain.getByText('تأیید آزادسازی رزرو',{exact:true}).click();
    await uncertain.getByLabel('ارجاع مدرک بررسی').fill('مرجع مصنوعی');
    await uncertain.getByRole('button',{name:'تأیید لغو و آزادسازی'}).click();
    assert.equal(posts.length,2);
    await uncertain.getByRole('checkbox').check();
    await uncertain.getByRole('button',{name:'تأیید لغو و آزادسازی'}).click();
    await uncertain.getByText('لغو شده',{exact:true}).waitFor();
    await uncertain.getByText('۰ تومان',{exact:true}).waitFor();
    assert.deepEqual(posts,[
      {path:'/api/order/1/send',body:{}},
      {path:'/api/order/2/cancellation',body:{action:'request',reason:'دلیل مصنوعی'}},
      {path:'/api/order/2/cancellation',body:{action:'confirm',evidence:'مرجع مصنوعی',noPaymentInFlight:true}}
    ]);
    assert.deepEqual(errors,[]);
    console.log(JSON.stringify({queuesOnly:true,unknownHeld:true,confirmationRequired:true,cancelled:true,pageErrors:errors.length}));
  } finally { await browser.close(); }
})().catch(error=>{console.error(error);process.exitCode=1;});
