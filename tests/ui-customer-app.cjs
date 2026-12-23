const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { chromium } = require('playwright');

(async () => {
  const panel = process.env.GOLDSETTLE_TEST_PANEL ?? 'http://127.0.0.1:51957';
  const fixture = process.env.GOLDSETTLE_S20_UI_FIXTURE;
  const due = fs.readFileSync(path.join(fixture, 'due.txt'), 'utf8');
  const browser = await chromium.launch({executablePath: process.env.CHROMIUM_PATH});
  try {
    const page = await browser.newPage({ viewport: { width: 390, height: 844 } });
    const failures = [];
    page.on('pageerror', error => failures.push(error.message));
    await page.goto(panel + '/?customer-app');
    await page.getByLabel('کلید اپ آزمایشی').fill('1'.repeat(64));
    await page.getByRole('button', { name: 'ورود' }).click();
    await page.getByRole('button', { name: /GS-1/ }).click();
    assert.equal(await page.getByRole('button', { name: /GS-2/ }).count(), 0);

    const unrelated = await page.request.get(panel + '/api/customer-app/orders/2', { headers: { Authorization: 'Bearer ' + '1'.repeat(64) } });
    assert.equal(unrelated.status(), 404);
    assert.equal(await unrelated.text(), '');
    const unrelatedInstruction = await page.request.get(panel + '/api/customer-app/orders/2/instruction',
      { headers: { Authorization: 'Bearer ' + '1'.repeat(64) } });
    assert.equal(unrelatedInstruction.status(), 404);

    await page.getByRole('button', { name: 'کپی دستور' }).click();
    assert.match(await page.getByLabel('متن دستور').inputValue(), /GS-1/);
    await page.getByLabel('فیش‌ها').setInputFiles([
      { name: 'synthetic-1.pdf', mimeType: 'application/pdf', buffer: Buffer.from('synthetic file one') },
      { name: 'synthetic-2.pdf', mimeType: 'application/pdf', buffer: Buffer.from('synthetic file two') }
    ]);
    await page.getByRole('button', { name: 'ثبت فیش‌ها' }).click();
    await page.getByText('پیوست‌ها برای بررسی ثبت شدند.').waitFor();
    assert.equal(await page.locator('article li').filter({ hasText: /پیوست/ }).count(), 2);

    await page.getByLabel('تاریخ سررسید').fill(due);
    await page.getByRole('button', { name: 'مشاهده مانده' }).click();
    await page.getByText(/رزرو.*1231/).waitFor();

    await page.getByRole('button', { name: 'خروج' }).click();
    await page.getByLabel('کلید اپ آزمایشی').fill('2'.repeat(64));
    await page.getByRole('button', { name: 'ورود' }).click();
    await page.getByRole('button', { name: /GS-1/ }).click();
    await page.getByLabel('اقدام').selectOption('receipt_acknowledged');
    await page.getByRole('button', { name: 'ثبت برای بررسی' }).click();
    await page.getByText('اظهار شما برای بررسی ثبت شد.').waitFor();
    assert.equal(await page.getByRole('button', { name: 'کپی دستور' }).count(), 0);
    assert.equal(await page.locator('article li').filter({ hasText: /پیوست/ }).count(), 0);

    await page.getByLabel('شناسه حساب').fill('IR329870000000000000012345');
    await page.getByLabel('صاحب حساب').fill('آزمایش نرم افزار');
    await page.getByLabel('مبلغ', {exact: true}).fill('1000');
    await page.getByLabel('کمترین مبلغ', {exact: true}).fill('۱۲۳');
    await page.getByLabel('بیشترین مبلغ', {exact: true}).fill('١٢٣');
    await page.getByLabel('سررسید درخواست').fill(due);
    await page.getByRole('button', { name: 'ثبت پیش‌نویس' }).click();
    await page.getByText('درخواست برای بررسی ثبت شد.').waitFor();
    const stored = JSON.parse(fs.readFileSync(path.join(fixture, 'data', 'store.json'), 'utf8'));
    const created = stored.receiveRequests[stored.receiveRequests.length - 1];
    assert.equal(created.revisions[0].fieldInputs.minimum.raw, '123');
    assert.equal(created.revisions[0].fieldInputs.maximum.raw, '123');
    assert.equal(created.revisions[0].limits.minimumIrr, 123);
    assert.equal(created.revisions[0].limits.maximumIrr, 123);
    assert.deepEqual(failures, []);
    console.log('S20 passed in Chromium with the isolated .NET panel and durable app routes.');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
