const assert = require('node:assert/strict');
const { chromium } = require('playwright');

(async () => {
  const panel = process.env.GOLDSETTLE_TEST_PANEL;
  assert.match(panel, /^http:\/\/127\.0\.0\.1:[0-9]+$/);
  const browser = await chromium.launch({executablePath: process.env.CHROMIUM_PATH, args: ['--no-sandbox']});
  try {
    const page = await browser.newPage({viewport: {width: 1440, height: 900}});
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    await page.goto(panel);
    await page.getByLabel('کلید دسترسی پنل').fill('d'.repeat(64));
    await page.getByRole('button', {name: 'ورود', exact: true}).click();
    await page.getByRole('heading', {name: 'داشبورد تسویه'}).waitFor();
    assert.equal(await page.locator('html').getAttribute('dir'), 'rtl');
    const reportSection = page.getByRole('region', {name: 'گزارش روزانهٔ مدیر'});
    await reportSection.getByRole('heading', {name: 'گزارش روزانهٔ مدیر', exact: true}).waitFor();
    await reportSection.getByText('ارسال‌شده', {exact: true}).waitFor();
    await reportSection.getByText('۱۴۰۴/۱۰/۲۵', {exact: true}).waitFor();
    assert.equal(await reportSection.getByRole('row').count(), 2);
    await reportSection.getByText('سررسید ۱ · ۵۰۰٬۰۰۰٬۰۰۰ تومان', {exact: true}).waitFor();
    await page.getByRole('button', {name: 'فیش‌های مشکوک به تکراری', exact: true}).click();
    const details = page.getByRole('region', {name: 'جزئیات داشبورد'});
    await details.getByRole('heading', {name: 'فیش‌های مشکوک به تکراری · ۲', exact: true}).waitFor();
    assert.equal(await details.getByRole('row').count(), 3);
    await page.getByRole('button', {name: 'مازاد پرداخت', exact: true}).click();
    await details.getByRole('heading', {name: 'مازاد پرداخت · ۱', exact: true}).waitFor();
    await details.getByText('۵۰٬۰۰۰٬۰۰۰ تومان', {exact: true}).waitFor();
    await page.getByRole('button', {name: 'بدهی سررسیدگذشته', exact: true}).click();
    await details.getByRole('heading', {name: 'بدهی سررسیدگذشته · ۱', exact: true}).waitFor();
    await details.getByRole('row').filter({hasText: 'بدون ثبت تأییدشده'}).getByRole('cell', {name: '1', exact: true}).first().waitFor();
    await page.setViewportSize({width: 390, height: 840});
    await page.getByRole('heading', {name: 'گزارش روزانهٔ مدیر', exact: true}).waitFor();
    assert.deepEqual(errors, []);
    console.log('D11 browser: manager daily report section, gap metric tiles with drill-down, RTL desktop and mobile.');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
