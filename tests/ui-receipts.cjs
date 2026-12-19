const assert = require('node:assert/strict');
const { chromium } = require('playwright');

(async () => {
  const panel = process.env.GOLDSETTLE_TEST_PANEL;
  assert.match(panel ?? '', /^http:\/\/127\.0\.0\.1:[0-9]+$/);
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM_PATH || undefined, headless:true, args:['--no-sandbox']});
  const page = await browser.newPage();
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  const region = (id, tracking) => ({
    id, region:{x:50,y:15,width:300,height:180}, uncertain:tracking ? [] : ['tracking'],
    fields:{tracking, amount:'9007199254740993', fee:'200'}, depositor:null,
    evidence:[{label:'qr',raw:'https://synthetic.invalid/receipt',method:'zbar-qr'}]
  });
  const reading = (version, tracking) => ({
    version, outcome:'review', unavailable:[],
    pages:[{number:1,slips:[region('a',tracking),region('b',null)]}]
  });
  await page.route('**/api/state', route => route.fulfill({json:{role:'owner',state:{
    messages:[{id:1,kind:'document',mode:'live',status:'review',intent:'receipt',text:'فیش آزمایشی دو ناحیه',
      file:'synthetic.sealed',receiptReadings:[reading(1,'00123456'),reading(2,null)]}],
    orders:[],entries:[],groups:[],activity:[]
  }}}));
  try {
    await page.goto(panel);
    await page.getByRole('row').filter({hasText:'فیش آزمایشی دو ناحیه'}).getByRole('button',{name:'بررسی',exact:true}).click();
    const details = page.getByRole('region',{name:'شواهد فیش'});
    await details.getByText('ناحیهٔ ۱ · شواهد نامطمئن',{exact:true}).click();
    await details.locator('details').first().getByText('https://synthetic.invalid/receipt',{exact:true}).waitFor();
    assert.equal(await details.getByRole('link').count(),0);
    assert.equal(await page.getByRole('button',{name:'ثبت دو سند ماک',exact:true}).count(),0);
    await details.getByLabel('نسخهٔ خوانش').selectOption('1');
    await details.getByText('00123456',{exact:true}).waitFor();
    await details.locator('details').first().getByText(new Intl.NumberFormat('fa-IR').format(9007199254740993n)+' ریال',{exact:true}).waitFor();
    assert.equal(await details.locator('summary').count(),2);
    assert.deepEqual(errors,[]);
    console.log(JSON.stringify({version:1,regions:2,leadingZeros:'00123456',qrLinks:0,pageErrors:errors.length}));
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
