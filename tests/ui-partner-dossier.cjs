const assert = require('node:assert/strict');
const { chromium } = require('playwright');

(async () => {
  const panel = process.env.GOLDSETTLE_TEST_PANEL;
  assert.match(panel, /^http:\/\/127\.0\.0\.1:[0-9]+$/);
  const browser = await chromium.launch({executablePath: process.env.CHROMIUM_PATH, args: ['--no-sandbox']});
  try {
    const page = await browser.newPage({viewport: {width: 390, height: 840}, acceptDownloads: true});
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    await page.goto(panel);
    await page.getByLabel('کلید دسترسی پنل').fill('a'.repeat(64));
    await page.getByRole('button', {name: 'ورود', exact: true}).click();
    await page.locator('.nav-burger').click();
    await page.getByRole('button', {name: 'مدیریت مشتریان', exact: true}).click();
    await page.getByLabel('کد پیگیری', {exact: true}).fill('00123456789012345678');
    await page.getByLabel('گروه', {exact: true}).fill('گروه مصنوعی یکتا');
    await page.getByRole('row').filter({hasText: 'مشتری آزمایشی پرونده'}).waitFor();
    await page.getByRole('button', {name: 'مشاهده جزئیات', exact: true}).click();
    await page.getByRole('tab', {name: 'تراکنش‌ها', exact: true}).click();
    await page.getByText('00123456789012345678', {exact: true}).waitFor();
    await page.getByRole('button', {name: 'مدرک پرداخت', exact: true}).click();
    await page.getByRole('region', {name: 'سابقهٔ مرتبط'}).getByRole('button', {name: 'دریافت اصل مدرک'}).waitFor();
    await page.getByRole('button', {name: 'بستن سابقهٔ مرتبط'}).click();
    const [download] = await Promise.all([
      page.waitForEvent('download'), page.getByRole('button', {name: 'خروجی XLSX'}).click()
    ]);
    assert.equal(download.suggestedFilename(), 'partner-dossier.xlsx');
    assert.equal(await download.failure(), null);
    await page.getByRole('tab', {name: 'مغایرت‌ها', exact: true}).click();
    await page.getByText('اصلاح مالی', {exact: false}).first().waitFor();
    await page.getByRole('cell', {name: 'نامعلوم', exact: true}).waitFor();
    assert.equal(await page.locator('html').getAttribute('dir'), 'rtl');
    await page.setViewportSize({width: 1440, height: 900});
    await page.getByRole('tab', {name: 'بایگانی رسید', exact: true}).click();
    await page.getByRole('button', {name: 'دریافت اصل مدرک'}).waitFor();
    const app = await browser.newPage();
    await app.goto(panel + '/?customer-app');
    assert.equal(await app.getByRole('button', {name: 'مدیریت مشتریان', exact: true}).count(), 0);
    assert.deepEqual(errors, []);
    console.log('S21 browser: scoped tracking/group search, RTL mobile and desktop, evidence drill-down, XLSX download, discrepancies, app separation.');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
