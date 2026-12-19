// Exercise the real compiled panel with a synthetic API, including old and missing optional keys.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
(async () => {
  const panel = process.env.GOLDSETTLE_TEST_PANEL;
  assert.ok(panel && /^http:\/\/127\.0\.0\.1:[0-9]+$/.test(panel));
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM_PATH || undefined,headless:true,args:['--no-sandbox']});
  const page = await browser.newPage();
  const errors = [];
  page.on('pageerror', e => errors.push(e.message));
  let receive = {pending:0, lastPoll:'2026-01-15T14:25:00Z',error:null};
  let fail = false;
  await page.route('**/api/state', route => fail ? route.fulfill({status:503,body:'unavailable'}) : route.fulfill({json:{
    state:{owner:101,groups:[],messages:[],orders:[],entries:[],activity:[]},telegram:'متصل',receive
  }}));
  try {
    await page.goto(panel);
    await page.getByText('وضعیت دریافت نامشخص · صف تحلیل خالی است',{exact:true}).waitFor();
    receive = undefined;
    await page.getByText('وضعیت دریافت نامشخص · صف تحلیل: نامشخص',{exact:true}).waitFor();
    receive = {readerState:'healthy',backlogCount:0,lastPoll:'2026-01-15T14:25:00Z'};
    await page.getByText('دریافت تلگرام سالم · صف تحلیل خالی است',{exact:true}).waitFor();
    receive = {readerState:'stalled',backlogCount:0};
    await page.getByText('دریافت تلگرام متوقف یا کند شده است · صف تحلیل خالی است',{exact:true}).waitFor();
    fail = true;
    await page.getByText('سلامت جاری دریافت نامشخص است · صف تحلیل خالی است',{exact:true}).waitFor();
    fail = false;
    receive = {readerState:'healthy',backlogCount:1};
    await page.getByText('دریافت تلگرام سالم · در صف تحلیل: ۱',{exact:true}).waitFor();
    assert.deepEqual(errors,[]);
    console.log('S02 UI: old/missing fields, idle, stalled, stale refresh and recovery: 6/6 passed');
  } finally {await browser.close();}
})().catch(e=>{console.error(e);process.exitCode=1;});
