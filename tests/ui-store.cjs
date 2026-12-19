// Replays redacted synthetic GET /api/state responses captured from real legacy and PostgreSQL API hosts.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { chromium } = require('playwright');
(async () => {
  const panel = process.env.GOLDSETTLE_TEST_PANEL;
  const fixtures = process.env.GOLDSETTLE_TEST_UI_FIXTURE;
  assert.ok(panel && /^http:\/\/127\.0\.0\.1:[0-9]+$/.test(panel) && fixtures);
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM_PATH || undefined,headless:true,args:['--no-sandbox']});
  const page = await browser.newPage();
  const errors = []; page.on('pageerror', e => errors.push(e.message));
  let response = JSON.parse(fs.readFileSync(path.join(fixtures,'old.json'),'utf8'));
  await page.route('**/api/state', route => route.fulfill({json:response}));
  const money = n => new Intl.NumberFormat('fa-IR').format(n)+' تومان';
  try {
    await page.goto(panel);
    await page.getByText('مانده دستورها',{exact:true}).waitFor();
    const old = await page.locator('.metrics article strong').allTextContents();
    assert.equal(old[2],money(500000000)); assert.equal(old[3],money(300000000));
    response = JSON.parse(fs.readFileSync(path.join(fixtures,'new.json'),'utf8'));
    await page.getByText('مانده ماک به همراه سوابق قرنطینه',{exact:true}).waitFor();
    const after = await page.locator('.metrics article strong').allTextContents();
    assert.equal(after[2],old[2]); assert.equal(after[3],old[3]);
    await page.getByRole('button',{name:'دستورهای پرداخت',exact:true}).click();
    assert.equal(await page.getByText('قرنطینه · غیرقابل ارسال',{exact:true}).count(),2);
    assert.equal(await page.getByRole('button',{name:'ارسال',exact:true}).count(),0);
    assert.equal(await page.getByRole('button',{name:'ارسال خلاصه',exact:true}).count(),0);
    assert.deepEqual(errors,[]);
    console.log(JSON.stringify({oldToman:old.slice(2),newToman:after.slice(2),held:2,pageErrors:errors.length}));
  } finally {await browser.close();}
})().catch(e=>{console.error(e);process.exitCode=1;});
