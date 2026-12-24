const assert = require('node:assert/strict');
const { chromium } = require('playwright');

(async () => {
  const panel = process.env.GOLDSETTLE_TEST_PANEL;
  assert.match(panel, /^http:\/\/127\.0\.0\.1:[0-9]+$/);
  const browser = await chromium.launch({executablePath: process.env.CHROMIUM_PATH, args: ['--no-sandbox']});
  try {
    const page = await browser.newPage({viewport: {width: 390, height: 840}});
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    await page.goto(panel);
    await page.getByLabel('کلید دسترسی پنل').fill('d'.repeat(64));
    await page.getByRole('button', {name: 'ورود', exact: true}).click();
    await page.getByRole('heading', {name: 'داشبورد تسویه'}).waitFor();
    await page.getByText('۹۶٪', {exact: true}).waitFor();
    await page.getByRole('button', {name: 'دستورهای باز', exact: true}).click();
    const details = page.getByRole('region', {name: 'جزئیات داشبورد'});
    await details.getByRole('heading', {name: 'دستورهای باز · ۲', exact: true}).waitFor();
    assert.equal(await details.getByRole('row').count(), 3);
    await page.getByLabel('کد مشتری', {exact: true}).selectOption('12');
    await page.getByLabel('از تاریخ تهران').fill('2026-01-16');
    await page.getByRole('button', {name: 'اعمال بازه', exact: true}).click();
    await page.getByText('۰ از ۰', {exact: true}).waitFor();
    assert.equal(await page.locator('html').getAttribute('dir'), 'rtl');

    await page.setViewportSize({width: 1440, height: 900});
    await page.getByLabel('فایل صوتی').setInputFiles({
      name: 'synthetic.ogg', mimeType:'audio/ogg', buffer:Buffer.from('local synthetic fixture')
    });
    await page.getByRole('button', {name: 'خواندن صوت با متن‌خوان محلی'}).click();
    await page.getByText('متن‌خوان محلی آماده نیست.', {exact: false}).waitFor();
    // In the offline fixture the manager enters the transcript after local playback.
    await page.getByLabel('متن فرمان').fill('توقف‌اضطراری');
    await page.getByRole('button', {name: 'پیش‌نمایش فرمان'}).click();
    await page.getByRole('region', {name: 'پیش‌نمایش فرمان'}).getByRole('heading', {name:'توقف اضطراری'}).waitFor();
    await page.getByRole('button', {name: 'تأیید مستقل و ثبت سیاست'}).click();
    await page.getByRole('alert').filter({hasText: 'ربات تلگرام باید فعال باشد'}).waitFor();
    assert.equal(await page.getByText('توقف اضطراری فعال است.', {exact:true}).count(), 0);
    // U03: a denied confirmation never shows the persistent confirmation notice.
    assert.equal(await page.getByRole('region', {name: 'اعلان سیاست مدیر'}).count(), 0);
    assert.equal(await page.getByText('نسخهٔ سیاست ثبت شد', {exact: false}).count(), 0);
    assert.deepEqual(await page.evaluate(() => Object.keys(sessionStorage).filter(key => key.startsWith('gs-policy-notice:'))), []);

    const owner = await browser.newPage({viewport: {width: 1440, height: 900}});
    await owner.goto(panel);
    await owner.getByLabel('کلید دسترسی پنل').fill('a'.repeat(64));
    await owner.getByRole('button', {name: 'ورود', exact: true}).click();
    await owner.getByRole('button', {name: 'داشبورد تسویه', exact: true}).click();
    await owner.getByText('۹۶٪', {exact: true}).waitFor();
    assert.equal(await owner.getByRole('heading', {name: 'پیشنهاد فرمان مدیر'}).count(), 0);
    assert.deepEqual(errors, []);
    console.log('S22 browser: RTL, period filter, completion and drill-down, voice fallback, preview, offline private approval denial, owner read-only.');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
