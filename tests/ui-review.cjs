const assert = require('node:assert/strict');
const { chromium } = require('playwright');

(async () => {
  const panel = process.env.GOLDSETTLE_TEST_PANEL;
  assert.match(panel ?? '', /^http:\/\/127\.0\.0\.1:[0-9]+$/);
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM_PATH || undefined,headless:true,args:['--no-sandbox']});
  const page = await browser.newPage();
  const errors = [];
  page.on('pageerror', error=>errors.push(error.message));
  const actions = [];
  const original = {
    messageId:1,group:'-1201',customer:'12',slipId:'original',sourceRevision:0,readingVersion:0,version:0,
    timing:'late',readability:'unreadable',booking:'not_booked',collection:'unknown',
    status:'open',bank:'TESTBANK',amountIrr:'800000',day:'2026-01-15',canClaim:true,canEdit:false,canSubmit:false,
    fields:{},originalDepositor:null,depositor:null,depositorApproval:null,tracking:'00041',history:[],transferTargets:[]
  };
  let item = original;
  await page.route('**/api/state', route=>route.fulfill({json:{role:'operator',state:{
    messages:[{id:1,mode:'live',status:'review',kind:'document',intent:'receipt',text:'فیش مصنوعی'}],
    orders:[],entries:[],groups:[],activity:[]
  }}}));
  await page.route('**/api/review/queue?*',route=>route.fulfill({json:[item]}));
  await page.route('**/api/review/queue/1',route=>{
    const command=route.request().postDataJSON();
    assert.equal(command.expectedVersion,item.version);
    assert.equal(command.slipId,'original');
    actions.push(command.action);
    const change={version:item.version+1};
    switch(command.action) {
      case 'claim':
        Object.assign(change,{owner:'301',canClaim:false,canEdit:true,claimExpires:'2026-01-15T15:00:00Z'});
        break;
      case 'save_field':
        assert.equal(command.field,'depositor');
        assert.equal(command.source,'synthetic original');
        Object.assign(change,{depositor:command.value,fields:{depositor:{value:command.value,source:command.source}},
          depositorApproval:null,canSubmit:false,status:'open'});
        break;
      case 'confirm_depositor':
        assert.equal(command.value,item.depositor);
        assert.equal(command.source,'synthetic verification');
        Object.assign(change,{canSubmit:true,depositorApproval:{actor:'301',at:'2026-01-15T14:59:31Z',source:command.source}});
        break;
      case 'recheck':
        Object.assign(change,{status:'reviewed_pending_validation',canSubmit:false});
        break;
      default:
        assert.fail('Unexpected queue command');
    }
    item={...item,...change};
    return route.fulfill({json:item});
  });

  async function saveName(name) {
    await page.locator('select[name=field]').selectOption('depositor');
    await page.getByLabel('مقدار',{exact:true}).fill(name);
    await page.getByLabel('منبع مدرک',{exact:true}).fill('synthetic original');
    await page.getByLabel('دلیل اصلاح',{exact:true}).fill('synthetic correction');
    await page.getByRole('button',{name:'ذخیره اصلاح'}).click();
    await page.getByText(name,{exact:true}).first().waitFor();
  }

  try {
    await page.goto(panel);
    await page.getByRole('button',{name:'صف بررسی فیش',exact:true}).click();
    await page.getByRole('cell',{name:'ناخوانا یا ناقص',exact:true}).waitFor();
    await page.getByRole('cell',{name:'ارسال دیرهنگام',exact:true}).waitFor();
    await page.getByRole('button',{name:'فیش ۱',exact:true}).click();
    await page.getByRole('button',{name:'برداشت فیش'}).click();
    const recheck=page.getByRole('button',{name:'ثبت بررسی و اجرای مجدد کنترل‌ها'});
    await recheck.waitFor();
    assert.equal(await recheck.isEnabled(),false);
    await saveName('واریزکنندهٔ مصنوعی');
    assert.equal(await recheck.isEnabled(),false);
    await page.getByLabel('مدرک تأیید نام',{exact:true}).fill('synthetic verification');
    await page.getByLabel('دلیل تأیید نام',{exact:true}).fill('synthetic confirmation');
    await page.getByRole('button',{name:'تأیید صریح نام واریزکننده'}).click();
    await page.waitForFunction(()=>[...document.querySelectorAll('button')].some(button=>
      button.textContent==='ثبت بررسی و اجرای مجدد کنترل‌ها' && !button.disabled));
    await page.getByLabel('دلیل اجرای دوباره کنترل‌ها',{exact:true}).fill('synthetic review');
    await recheck.click();
    await page.getByRole('cell',{name:'بررسی‌شده، در انتظار اعتبارسنجی',exact:true}).waitFor();
    await saveName('نام اصلاح‌شدهٔ مصنوعی');
    assert.equal(await recheck.isEnabled(),false);
    assert.equal(await page.getByRole('button',{name:'ثبت دو سند ماک',exact:true}).count(),0);
    assert.deepEqual(actions,['claim','save_field','confirm_depositor','recheck','save_field']);
    assert.deepEqual(errors,[]);
    console.log(JSON.stringify({checks:7,pageErrors:errors.length}));
  } finally {await browser.close();}
})().catch(error=>{console.error(error);process.exitCode=1;});
