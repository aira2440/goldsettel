// Run against an isolated offline panel containing the synthetic account fixture in tests/README.md.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
(async () => {
  const panel = process.env.GOLDSETTLE_TEST_PANEL;
  assert.ok(panel && /^http:\/\/127\.0\.0\.1:[0-9]+$/.test(panel), 'Specify a disposable local panel.');
  const browser = await chromium.launch({ executablePath: process.env.CHROMIUM_PATH || undefined,
    headless: true, args: ['--no-sandbox'] });
  const page = await browser.newPage();
  try {
    const token = 'a'.repeat(64); // Synthetic fixture only.
    await page.goto(panel);
    await page.getByLabel('کلید دسترسی پنل').fill(token);
    await page.getByRole('button', { name: 'ورود', exact: true }).click();
    await page.getByText('حساب آزمایشی بدون مبلغ', { exact: true }).waitFor();
    await page.getByRole('button', { name: 'بررسی', exact: true }).click();
    await page.getByText('مبلغ مشخص نیست', { exact: true }).waitFor();
    const amount = page.locator('input[name=amountToman]');
    assert.equal(await amount.inputValue(), '');
    assert.equal(await amount.getAttribute('required'), '');
    const state = await (await page.request.get(panel + '/api/state', { headers: { Authorization: 'Bearer '+token } })).json();
    assert.equal(state.state.messages.length, 1);
    assert.equal(state.state.messages[0].intent, 'account');
    assert.equal(state.state.orders.length, 0);
    assert.equal(state.state.entries.length, 0);
    console.log(JSON.stringify({ received: true, persisted: true, classified: true, fieldsComplete: false,
      amountInput: await amount.inputValue(), orders: state.state.orders.length, entries: state.state.entries.length }));
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
