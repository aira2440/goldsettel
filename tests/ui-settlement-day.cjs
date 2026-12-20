const assert = require('node:assert/strict');
const { chromium } = require('playwright');

(async () => {
  const panel = process.env.GOLDSETTLE_TEST_PANEL;
  assert.ok(panel && /^http:\/\/127\.0\.0\.1:[0-9]+$/.test(panel));
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM_PATH || undefined,headless:true,args:['--no-sandbox']});
  const page = await browser.newPage();
  const day = '2026-01-15';
  const posts = [];
  const errors = [];
  let closed = false;
  page.on('pageerror', error=>errors.push(error.message));
  await page.route('**/api/**', route=>{
    const url = new URL(route.request().url());
    switch (url.pathname) {
      case '/api/state':
        return route.fulfill({json:{role:'owner',state:{owner:101,groups:[],messages:[],orders:[],entries:[],activity:[]}}});
      case '/api/settlement-day':
        return route.fulfill({json:{today:'2026-01-16',canClose:true,
          cases:[
            {id:'receipt:1:0:slip-1',messageId:1,heldIrr:'1231',timing:{reason:'BoundaryPending',due:day,
              bankDay:day,bankTime:'18:00:00',precision:'second',sentAt:day+'T18:01:00+03:30',ingestedAt:day+'T18:02:00+03:30'}},
            {id:'receipt:2:0:slip-2',messageId:2,heldIrr:'1500',timing:{reason:'PostCloseExtra',due:day,
              bankDay:day,bankTime:'18:05:00',precision:'minute',sentAt:day+'T18:07:00+03:30',ingestedAt:day+'T18:08:00+03:30'}}
          ],
          extraLedger:[{caseId:'receipt:2:0:slip-2',amountIrr:'1500'}],
          closedDays:closed ? [{day,closedAt:day+'T18:00:10+03:30',evidence:'دلیل مصنوعی',
            outstanding:[{orderId:1,outstandingIrr:'1231'}]}] : [],
          notices:closed ? [{day,kind:'close',status:'confirmed'}] : []
        }});
      case '/api/settlement-day/close':
        posts.push(route.request().postDataJSON());
        closed = true;
        return route.fulfill({json:{day}});
      default:
        return route.fulfill({status:404});
    }
  });
  try {
    await page.goto(panel);
    await page.getByRole('button',{name:'بستن روز و موارد زمانی',exact:true}).click();
    const boundary = page.getByRole('row').filter({hasText:'پرداخت در ۱۸:۰۰:۰۰'});
    await boundary.getByText('۱٬۲۳۱ ریال',{exact:true}).waitFor();
    assert.match(await boundary.textContent(), /2026-01-15 18:00:00/);
    await page.getByText('دفتر مازاد پس از بستن روز',{exact:true}).click();
    await page.getByText('receipt:2:0:slip-2',{exact:true}).waitFor();
    await page.getByLabel('روز تسویهٔ تهران (میلادی)').fill(day);
    await page.getByLabel('ارجاع یا دلیل بستن').fill('دلیل مصنوعی');
    await page.getByRole('button',{name:'بستن روز',exact:true}).click();
    await page.getByText(/دستور دارای مانده/).click();
    await page.getByText('اعلان بستن · تحویل تأیید شد',{exact:true}).waitFor();
    assert.deepEqual(posts,[{day,evidence:'دلیل مصنوعی'}]);
    assert.deepEqual(errors,[]);
    console.log(JSON.stringify({boundaryVisibleNextDay:true,extraLedgerVisible:true,closeSnapshotVisible:true,pageErrors:0}));
  } finally { await browser.close(); }
})().catch(error=>{console.error(error);process.exitCode=1;});
