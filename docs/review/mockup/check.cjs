// Drives both GoldSettle mockup builds end-to-end in Chromium: full flow, mobile overflow, screenshots.
// Run: set CHROMIUM_PATH and NODE_PATH (folder containing playwright), then: node docs/review/mockup/check.cjs
const { chromium } = require('playwright');
const { pathToFileURL } = require('node:url');
const path = require('node:path');
const os = require('node:os');
const fs = require('node:fs');

const dir = __dirname;
const shots = fs.mkdtempSync(path.join(os.tmpdir(), 'gs-mockup-shots-'));
const files = [
  ['A', 'goldsettle-mockup-A-operations-desk.html'],
  ['B', 'goldsettle-mockup-B-gold-ledger.html']
];

const overflow = page => page.evaluate(() => ({ sw: document.documentElement.scrollWidth, iw: window.innerWidth }));

(async () => {
  const browser = await chromium.launch({ executablePath: process.env.CHROMIUM_PATH || undefined, headless: true, args: ['--no-sandbox'] });
  const report = {};
  for (const [ver, file] of files) {
    const errors = [], log = [];
    const note = m => { log.push(m); console.log(ver, m); };
    const ctx = await browser.newContext({ viewport: { width: 1440, height: 900 }, locale: 'fa-IR' });
    const page = await ctx.newPage();
    page.setDefaultTimeout(8000);
    page.on('pageerror', e => errors.push('pageerror: ' + e.message));
    page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
    const shot = name => page.screenshot({ path: path.join(shots, ver + '-' + name + '.png'), fullPage: false });
    await page.goto(pathToFileURL(path.join(dir, '..', file)).href);

    await page.locator('.login-card').waitFor();
    await shot('01-login');
    await page.getByRole('button', { name: 'ورود به پنل' }).click();
    await page.locator('.metrics').waitFor();
    await shot('02-home');
    note('login ok');

    // groups: assign accountant role with independent approval
    await page.getByRole('button', { name: /اتصال گروه‌ها/ }).first().click();
    await page.locator('.members').first().waitFor();
    const saraRow = page.locator('tr', { hasText: 'سارا احمدی' });
    await saraRow.locator('select').selectOption('2');
    await saraRow.getByRole('button', { name: 'ثبت نقش' }).click();
    await page.getByRole('dialog', { name: 'تأیید مستقل عملیات' }).waitFor();
    await page.getByRole('button', { name: /ارسال فرمان تأیید/ }).click();
    await shot('03-approval');
    await page.getByRole('button', { name: 'تأیید کردم؛ ادامه عملیات' }).click();
    await saraRow.locator('.tag', { hasText: 'حسابدار' }).waitFor();
    await shot('04-groups');
    note('role assigned via independent approval');

    // inbox → new account message → request draft
    await page.getByRole('button', { name: /صف پیام‌ها/ }).first().click();
    const accRow = page.locator('tbody tr', { hasText: 'معرفی حساب' }).first();
    await accRow.getByRole('button', { name: 'بررسی' }).click();
    await page.getByRole('button', { name: 'ثبت پیش‌نویس درخواست' }).waitFor();
    await shot('05-inbox-detail');
    await page.getByRole('button', { name: 'ثبت پیش‌نویس درخواست' }).click();
    await page.locator('[data-req="2"]').waitFor();
    note('request draft created from message');

    // approve request with independent approval
    await page.locator('[data-req="2"]').getByRole('button', { name: 'تأیید مستقل حساب' }).click();
    await page.getByRole('dialog', { name: 'تأیید مستقل عملیات' }).waitFor();
    await page.getByRole('button', { name: 'تأیید کردم؛ ادامه عملیات' }).click();
    await page.locator('.hint-error').waitFor();
    await page.getByRole('button', { name: /ارسال فرمان تأیید/ }).click();
    await page.getByRole('button', { name: 'تأیید کردم؛ ادامه عملیات' }).click();
    const req2 = page.locator('[data-req="2"]'); await req2.locator('summary', { hasText: 'پیشنهاد و رزرو سهم‌ها' }).click();
    await req2.getByRole('button', { name: 'محاسبهٔ پیشنهاد سهم‌ها' }).click();
    await req2.getByRole('button', { name: 'ثبت رزرو و ساخت دستورها' }).click();
    await page.getByText('GS-1003').first().waitFor();
    await shot('06-orders');
    note('request approved (approval gate verified), shares reserved, order GS-1003 queued');

    // send all queued orders for the payer group
    await page.getByRole('button', { name: 'ارسال به گروه پرداخت‌کننده' }).first().click();
    await page.waitForTimeout(100);
    if (await page.getByRole('button', { name: 'ارسال به گروه پرداخت‌کننده' }).count()) await page.getByRole('button', { name: 'ارسال به گروه پرداخت‌کننده' }).first().click();
    await page.locator('.tag', { hasText: 'ارسال شد' }).first().waitFor();
    note('orders sent to payer groups');

    // simulator receipt
    await page.getByRole('button', { name: 'شبیه‌ساز تلگرام' }).first().click();
    await page.locator('.sim-tabs button', { hasText: 'گروه خریداران عمده' }).click();
    await page.getByRole('button', { name: 'ارسال فیش واریز', exact: true }).click();
    await page.locator('.toast').waitFor();
    await shot('07-simulator');
    note('receipt sent from simulator');

    // reviews: newest row, match, two mock documents, summary delivery
    await page.getByRole('button', { name: /صف بررسی فیش/ }).first().click();
    await page.locator('.table-wrap tbody tr').first().getByRole('button', { name: 'بررسی' }).click();
    const orderSel = page.locator('select[name="orderId"]');
    const optVal = await orderSel.locator('option', { hasText: 'GS-1001' }).first().getAttribute('value');
    await orderSel.selectOption(optVal);
    await page.getByRole('button', { name: 'تطبیق فیش با دستور' }).click();
    await page.getByRole('heading', { name: 'تطبیق با دستور GS-1001' }).waitFor();
    await page.getByRole('button', { name: /ثبت دو سند ماک/ }).click();
    await page.getByText('هر دو مرجع تأیید شد', { exact: true }).waitFor();
    await shot('08-review-posting');
    await page.getByRole('button', { name: 'تحویل خلاصه به گروه دریافت‌کننده' }).click();
    await page.getByText('خلاصه به گروه دریافت‌کننده تحویل شد', { exact: true }).waitFor();
    note('receipt matched, two mock documents verified, summary delivered');

    // customers
    await page.getByRole('button', { name: /مدیریت مشتریان/ }).first().click();
    await page.getByRole('button', { name: 'مشاهده جزئیات' }).first().click();
    await page.getByRole('tab', { name: 'گروه‌های تلگرام' }).click();
    await page.getByText('شناسایی گروه با تلگرام').waitFor();
    await shot('09-customer-groups');
    await page.getByRole('button', { name: 'بازگشت به فهرست' }).click();
    await shot('10-customers');
    note('customers list + dossier tabs ok');

    // dashboard
    await page.getByRole('button', { name: /داشبورد تسویه/ }).first().click();
    await page.getByText('گردش خالص تأییدشده').waitFor();
    await page.getByRole('button', { name: /پرداخت‌های گردش تأییدشده/ }).click();
    await page.locator('.table-wrap tbody tr').first().waitFor();
    await shot('11-dashboard');
    note('dashboard drill-down ok');

    // customer app
    await page.getByRole('button', { name: 'خروج' }).last().click();
    await page.getByRole('button', { name: 'ورود به اپ مشتری آزمایشی' }).click();
    await page.locator('select[name="customer"]').selectOption('0021');
    await page.getByRole('button', { name: 'ورود', exact: true }).click();
    await page.getByText('تعهدات من').waitFor();
    await page.locator('.order-list button', { hasText: 'GS-1003' }).click();
    await page.getByRole('button', { name: 'کپی دستور پرداخت' }).click();
    await shot('12-customer-app');
    await page.getByRole('button', { name: 'ارسال فیش واریز (نمونه)' }).click();
    await page.locator('.toast').waitFor();
    note('customer app ok');

    // dark theme on panel
    await page.getByRole('button', { name: 'خروج' }).last().click();
    await page.getByRole('button', { name: 'ورود به پنل' }).click();
    await page.locator('.metrics').waitFor();
    await page.locator('.icon-btn[data-act="toggle-theme"]').click();
    await page.waitForTimeout(120);
    await page.locator('.metrics').waitFor();
    await shot('13-home-dark');
    const desktop = await overflow(page);
    await ctx.close();

    // mobile pass
    const mctx = await browser.newContext({ viewport: { width: 390, height: 844 }, locale: 'fa-IR' });
    const mp = await mctx.newPage();
    mp.setDefaultTimeout(8000);
    mp.on('pageerror', e => errors.push('mobile pageerror: ' + e.message));
    await mp.goto(pathToFileURL(path.join(dir, '..', file)).href);
    await mp.getByRole('button', { name: 'ورود به پنل' }).click();
    await mp.locator('.metrics').waitFor();
    const mob = {};
    for (const [key, nav] of [['home', null], ['inbox', /صف پیام‌ها/], ['groups', /اتصال گروه‌ها/], ['customers', /مدیریت مشتریان/], ['dashboard', /داشبورد تسویه/]]) {
      if (nav) {
        const burger = mp.locator('.nav-burger:visible');
        if (await burger.count()) {
          await burger.click();
          await mp.locator('.rail-shell.rail-open').waitFor();
          await mp.waitForTimeout(280);
          if (key === 'inbox') await mp.screenshot({ path: path.join(shots, ver + '-13-mobile-menu.png'), fullPage: false });
        }
        await mp.getByRole('button', { name: nav }).first().click();
        await mp.waitForTimeout(200);
        if (await mp.locator('.rail-shell.rail-open').count()) throw new Error(ver + ': mobile drawer did not close after navigating to ' + key);
      }
      mob[key] = await overflow(mp);
      await mp.screenshot({ path: path.join(shots, ver + '-14-mobile-' + key + '.png'), fullPage: false });
    }
    if (ver === 'B') {
      // desktop collapse: icon-only rail keeps the layout and reveals tooltips
      await mp.setViewportSize({ width: 1280, height: 800 });
      await mp.locator('.rail-toggle').click();
      await mp.locator('.rail-shell.rail-collapsed').waitFor();
      mob.collapsedOverflow = await overflow(mp);
      await mp.screenshot({ path: path.join(shots, ver + '-15-rail-collapsed.png'), fullPage: false });
      await mp.locator('.rail-toggle').click();
      await mp.locator('.rail-shell:not(.rail-collapsed)').waitFor();
    }
    const mobile = { overflow: mob, loginOk: true };
    await mctx.close();

    report[ver] = { errors, log, desktop, mobile };
  }
  await browser.close();
  console.log('SHOTS ' + shots);
  console.log(JSON.stringify(report, null, 2));
})().catch(e => { console.error('CHECK FAILED', e); process.exitCode = 1; });
