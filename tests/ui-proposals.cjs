// Run the compiled panel on loopback. All API traffic is intercepted.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');

(async () => {
  const panel = process.env.GOLDSETTLE_TEST_PANEL;
  assert.ok(panel && /^http:\/\/127\.0\.0\.1:[0-9]+$/.test(panel));
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM_PATH || undefined, headless:true, args:['--no-sandbox']});
  const page = await browser.newPage();
  const errors = [];
  const requests = [];
  page.on('pageerror', error => errors.push(error.message));
  const initial = {
    version:1, intent:'account', amountRaw:'۲۱', amountIrr:null, destinationRaw:null, dueDate:null, outcome:'parsed',
    question:'مبلغ کامل و واحد آن را مشخص می‌کنید؟', missing:['amount','destination','dueDate'],
    evidence:[{field:'amountRaw',source:'message',quote:'۲۱'}]
  };
  const reviewed = {
    version:2, intent:'account', amountRaw:'۸۰۰ میلیون تومان', amountIrr:8000000000, destinationRaw:'DEMO-4821',
    dueDate:'2026-01-15', outcome:'parsed', question:null, missing:[],
    evidence:[{field:'amountRaw',source:'message',quote:'۸۰۰ میلیون تومان'}]
  };
  const row = {id:1, chatId:-1201, messageId:51, customer:'12', text:'حساب آزمایشی', kind:'text',
    status:'review', mode:'live', hint:'برداشت آزمایشی', proposals:[initial]};
  let proposalFilling = true;
  await page.route('**/api/**', async route => {
    const path = new URL(route.request().url()).pathname;
    if (path === '/api/state') return route.fulfill({json:{
      state:{owner:101, groups:[], messages:[row], orders:[], entries:[], activity:[]},
      proposalFilling, model:'synthetic-model', role:'owner'
    }});
    requests.push(path);
    if (path === '/api/message/1/analyse') {
      row.proposals = [initial, reviewed];
      return route.fulfill({json:reviewed});
    }
    return route.fulfill({status:400, json:{error:'Unexpected browser action'}});
  });
  try {
    await page.goto(panel);
    await page.getByRole('button', {name:'بررسی',exact:true}).click();
    const amount = page.locator('input[name=amountToman]');
    const question = page.getByRole('textbox', {name:'پرسش اپراتور'});
    assert.equal(await amount.inputValue(), '');
    assert.equal(await amount.getAttribute('required'), '');
    await page.getByRole('button', {name:'استفاده از پرسش پیشنهادی'}).click();
    assert.equal(await question.inputValue(), initial.question);
    assert.deepEqual(requests, []);
    await requiredFill(amount, '123');
    await requiredFill(question, 'متن ویرایش‌شدهٔ اپراتور');
    await page.getByRole('button', {name:'تحلیل دوباره متن'}).click();
    const apply = page.getByRole('button', {name:'استفاده از مقادیر پیشنهادی'});
    await apply.waitFor();
    assert.equal(await amount.inputValue(), '123');
    assert.equal(await question.inputValue(), 'متن ویرایش‌شدهٔ اپراتور');
    await apply.click();
    assert.equal(await amount.inputValue(), '800000000');
    assert.equal(await page.locator('input[name=destination]').inputValue(), 'DEMO-4821');
    assert.equal(await page.locator('input[name=day]').inputValue(), '2026-01-15');
    await page.getByLabel('نسخهٔ برداشت').selectOption('1');
    await page.getByText(initial.question, {exact:true}).waitFor();
    proposalFilling = false;
    await apply.waitFor({state:'hidden',timeout:12000});
    assert.equal(await amount.inputValue(), '800000000');
    assert.deepEqual(requests, ['/api/message/1/analyse']);
    assert.deepEqual(errors, []);
    console.log(JSON.stringify({missingAmount:true, questionDraft:true, userEditsPreserved:true, explicitFill:true,
      historyVisible:true, rollbackFlag:true, posts:requests}));
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });

async function requiredFill(input,value) {
  await input.fill(value);
  assert.equal(await input.inputValue(), value);
}
