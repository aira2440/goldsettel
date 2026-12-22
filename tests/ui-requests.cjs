// Run the compiled panel on loopback. All API traffic is intercepted.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');

(async () => {
  const panel = process.env.GOLDSETTLE_TEST_PANEL;
  assert.ok(panel && /^http:\/\/127\.0\.0\.1:[0-9]+$/.test(panel));
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM_PATH || undefined, headless:true, args:['--no-sandbox']});
  const page = await browser.newPage();
  const errors = [];
  const posts = [];
  let approvalsEnabled = true;
  let request;
  page.on('pageerror', error => errors.push(error.message));
  const message = {id:1, chatId:-1201, messageId:51, customer:'0012', text:'معرفی مصنوعی', kind:'text',
    status:'review', mode:'live', revision:0, intent:'account'};
  await page.route('**/api/**', async route => {
    const path = new URL(route.request().url()).pathname;
    if (path === '/api/state') return route.fulfill({json:{
      state:{owner:101, groups:[], messages:[message], orders:[], entries:[], activity:[], receiveRequests:request?[request]:[]},
      receiveApprovalsEnabled:approvalsEnabled, role:'operator'
    }});
    const body = route.request().postDataJSON();
    posts.push({path,body});
    if (path === '/api/receive-requests') {
      request = {id:1,messageId:1,introducingCustomer:'0012',status:'draft',accounts:[{
        version:1,mask:'••••0007',complete:true,actualOwner:body.actualOwner,ownerSource:body.ownerSource,
        identifierSource:body.identifierSource,bank:'بانک نمونه',reportedBank:body.bank
      }], revisions:[{version:1,totalIrr:'1231',totalToman:'123.1',due:body.due,
        limits:{split:true,minimumIrr:'100',maximumIrr:'500',count:3,method:'نمونه'},
        fieldInputs:{amount:{raw:body.amount,source:body.source}}}], notifications:[]};
      return route.fulfill({json:request});
    }
    if (path==='/api/receive-requests/1' && body.action==='increase') {
      if (posts.length===2) return route.fulfill({status:503,json:{error:'خطای مصنوعی برای تلاش دوباره'}});
      request.revisions.push({...request.revisions[0],version:2,totalIrr:'1236',totalToman:'123.6'});
      return route.fulfill({json:request});
    }
    return route.fulfill({status:400,json:{error:'Unexpected browser action'}});
  });
  try {
    await page.goto(panel);
    await page.getByRole('button',{name:'بررسی',exact:true}).click();
    const form = page.locator('form').filter({has:page.getByRole('heading',{name:'پیش‌نویس درخواست حساب'})});
    await form.getByLabel('مبلغ درخواست').fill('۱۲۳۱');
    await form.getByLabel('واحد مبلغ').selectOption('irr');
    await form.getByLabel('سررسید درخواست').fill('2026-01-15');
    await form.getByLabel('شناسهٔ مقصد').fill('IR119870000000000000000007');
    await form.getByLabel('منشأ شناسه').fill('مدرک شناسه');
    await form.getByLabel('نام صاحب حساب',{exact:true}).fill('صاحب مستقل');
    await form.getByLabel('منشأ نام صاحب حساب').fill('مدرک صاحب حساب');
    await form.getByLabel('بانک در مدرک معرفی').fill('بانک نمونه');
    await form.getByLabel('منشأ مبلغ، سررسید و حدود').fill('فرم مصنوعی');
    await form.getByRole('button',{name:'ثبت پیش‌نویس'}).click();
    await page.getByText('123.1 تومان',{exact:true}).waitFor();
    assert.equal(posts[0].body.amount,'۱۲۳۱');
    assert.equal(posts[0].body.unit,'irr');
    assert.equal(posts[0].body.sourceRevision,0);
    assert.equal(await page.getByText('IR119870000000000000000007',{exact:true}).count(),0);
    await page.getByText('••••0007',{exact:true}).waitFor();
    await page.getByText('منشأ فیلدهای درخواست',{exact:true}).click();
    await page.getByText('فرم مصنوعی',{exact:false}).waitFor();
    await page.getByLabel('افزایش، ریال').fill('۵');
    await page.getByLabel('منشأ افزایش').fill('مدرک مصنوعی افزایش');
    const increase = page.getByRole('button',{name:'ثبت افزایش'});
    await increase.click();
    await page.getByText('خطای مصنوعی برای تلاش دوباره',{exact:true}).waitFor();
    await increase.click();
    await page.getByText('123.6 تومان',{exact:true}).waitFor();
    assert.equal(posts[1].body.key,posts[2].body.key);
    assert.equal(posts[1].body.expectedVersion,posts[2].body.expectedVersion);
    assert.equal(posts[1].body.deltaIrr,'۵');
    await page.getByText('تأیید مستقل حساب',{exact:true}).waitFor();
    approvalsEnabled = false;
    await page.getByText('تأیید مستقل حساب',{exact:true}).waitFor({state:'hidden',timeout:12000});
    assert.deepEqual(posts.map(post=>post.path),['/api/receive-requests','/api/receive-requests/1','/api/receive-requests/1']);
    assert.deepEqual(errors,[]);
    console.log(JSON.stringify({draft:true,mask:true,toman:true,provenance:true,retryKeyPreserved:true,approvalRollback:true,pageErrors:errors.length}));
  } finally { await browser.close(); }
})().catch(error=>{console.error(error);process.exitCode=1;});
