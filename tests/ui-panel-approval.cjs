// Browser half of PanelApprovalTests. No customer data or live Telegram.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');

(async () => {
  const panel = process.env.GOLDSETTLE_TEST_PANEL;
  assert.match(panel, /^http:\/\/127\.0\.0\.1:[0-9]+$/);
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM_PATH, args:['--no-sandbox']});
  try {
    const page = await browser.newPage();
    page.setDefaultTimeout(5000);
    const id = 'ab000000-0000-0000-0000-000000000001';
    const calls = [];
    let cancel = true, revoked = false, delayed = true;
    page.on('dialog', async dialog => {
      assert.equal(dialog.defaultValue(), '/approve synthetic');
      if (cancel) await dialog.dismiss();
      else await dialog.accept();
    });
    await page.route('**/api/**', route => {
      const request = route.request();
      if(request.method()==='GET') return route.continue();
      const path = new URL(request.url()).pathname;
      if(path==='/api/approvals/'+id+'/cancel'){
        revoked=true;
        return route.fulfill({status:204});
      }
      const key = request.headers()['x-goldsettle-approval'];
      calls.push({path,body:request.postData(),key});
      if(!key) return route.fulfill({status:403,json:{approvalRequired:true,approval:{id,action:'test',command:'/approve synthetic'}}});
      assert.equal(key,id);
      if(delayed){
        delayed=false;
        return route.fulfill({status:403,json:{approvalPending:true}});
      }
      return route.fulfill({json:{}});
    });
    await page.goto(panel);
    const click = name=>page.getByRole('button',{name,exact:true}).first().click();
    await page.getByLabel('کلید دسترسی پنل').fill('a'.repeat(64));
    await click('ورود');
    await click('اتصال گروه‌ها');
    await page.locator('[name=userId]').first().fill('۱۰۲');
    await click('ثبت عضویت');
    await page.getByText('عملیات لغو شد.',{exact:true}).waitFor();
    assert.equal(calls.length,1);
    assert.ok(revoked);
    cancel = false;
    for(const [name,path] of [['ثبت عضویت','allow'],['ثبت دسترسی فرستنده','customer-sender'],['لغو اتصال','binding/revoke']]){
      if(path==='customer-sender')await page.locator('[name=customerSender]').first().fill('۳۰۱');
      const done = page.waitForResponse(r=>r.url().endsWith('/api/'+path)&&r.ok());
      await click(name);
      await done;
      const attempt=calls.slice(path==='allow'?-3:-2);
      const issue=attempt[0],retry=attempt.at(-1);
      if(path==='allow')assert.deepEqual(attempt[1],retry);
      assert.equal(issue.body,retry.body);
      assert.equal(issue.key,undefined);
      assert.equal(retry.key,id);
      if(path!=='binding/revoke') assert.equal(JSON.parse(retry.body).userId,path==='allow'?'102':'301');
    }
    assert.equal(calls.length,8);
    console.log('Panel approval cancel and exact retry passed');
  } finally {await browser.close();}
})().catch(error=>{console.error(error);process.exitCode=1;});
