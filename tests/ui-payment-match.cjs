const assert = require('node:assert/strict');
const { chromium } = require('playwright');

(async () => {
  const panel = process.env.GOLDSETTLE_TEST_PANEL;
  assert.match(panel ?? '', /^http:\/\/127\.0\.0\.1:[0-9]+$/);
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM_PATH || undefined,
    headless:true,args:['--no-sandbox']});
  const page = await browser.newPage();
  const errors = [];
  const cropRequests = [];
  page.on('pageerror', error=>errors.push(error.message));
  const item = {
    messageId:2,group:'-1201',customer:'12',slipId:'slip-current',version:7,sourceRevision:1,readingVersion:1,
    timing:'before_cutoff',readability:'readable',booking:'not_booked',collection:'unknown',
    status:'reviewed_pending_validation',bank:'Test A',amountIrr:'100',day:'2026-01-16',canClaim:false,
    canEdit:true,canSubmit:true,fields:{},tracking:'AB-0007',history:[],transferTargets:[],orderId:4,
    matchInstructions:[4],match:{allocationId:4,reasons:['possible_duplicate'],bankStatus:'pending_credited',
      collectionStatus:'unknown',missing:[],policyVersion:3,ruleVersion:'synthetic-1',identifier:'AB-0007',
      identifierLabel:'tracking',candidates:[4],comparison:{messageId:1,slipId:'slip-earlier',version:11,
        reason:'possible_duplicate',bank:'Test A',day:'2026-01-15',amountIrr:'105',tracking:'00034',cropAvailable:true}}
  };
  await page.route('**/api/state', route=>route.fulfill({json:{role:'operator',
    state:{messages:[],orders:[],entries:[],groups:[],activity:[]}}}));
  await page.route('**/api/review/queue?*', route=>route.fulfill({json:[item]}));
  await page.route('**/api/review/queue/*/crop?*', route=>{
    const url = new URL(route.request().url());
    cropRequests.push([url.pathname,url.searchParams.get('slipId'),url.searchParams.get('version')]);
    return route.fulfill({contentType:'image/png',body:Buffer.from(
      'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jX1cAAAAASUVORK5CYII=','base64')});
  });
  try {
    await page.goto(panel);
    await page.getByRole('button',{name:'صف بررسی فیش',exact:true}).click();
    await page.getByRole('button',{name:'فیش ۲',exact:true}).click();
    await page.getByText('احتمال تکرار؛ نیازمند بررسی',{exact:true}).waitFor();
    await page.getByText('وصول مستقل بانک نامشخص',{exact:false}).waitFor();
    await page.getByRole('cell',{name:'00034',exact:true}).waitFor();
    await page.getByRole('cell',{name:'AB-0007',exact:true}).waitFor();
    assert.deepEqual(await page.locator('select[name=orderId] option').allTextContents(),['هنوز پیوند ندارد','GS-4']);
    await page.getByRole('button',{name:'مقایسهٔ تصویر فیش‌ها'}).click();
    await page.getByRole('img',{name:'تصویر ناحیهٔ فیش',exact:true}).waitFor();
    await page.getByRole('img',{name:'تصویر ناحیهٔ فیش مقایسه',exact:true}).waitFor();
    assert.deepEqual(cropRequests.sort(),[
      ['/api/review/queue/1/crop','slip-earlier','11'],['/api/review/queue/2/crop','slip-current','7']]);
    assert.deepEqual(errors,[]);
    console.log('S17 Chromium: comparison, leading zeros, scoped candidates and two versioned crop requests passed');
  } finally { await browser.close(); }
})().catch(error=>{console.error(error);process.exitCode=1;});
