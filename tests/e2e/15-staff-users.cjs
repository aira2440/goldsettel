'use strict';
// 15-staff-users.cjs — C11U2 (Q-17 S-16 rev 4.4) UI contract for the Owner-only staff
// management screen under the existing 64-character access-key model (fixture-driven L1).
// Real browser -> compiled panel -> fixture API. The real browser -> API -> PostgreSQL
// acceptance is tests/e2e-real/42-staff-users.cjs (E2E-C11U2-1..6).
const assert = require('node:assert/strict');
const h = require('./lib/harness.cjs');
const fixtures = require('./lib/fixtures.cjs');
const controls = require('./lib/controls.cjs');
const manifest = require('./manifest.cjs');

const NAME = '15-staff-users';
const TITLE = 'کاربران و دسترسی پنل';
const MANAGER_SCOPE_ERROR = 'مدیر بدون دامنه به داده‌های مشتریان دسترسی ندارد';
const LEGACY_WARNING = 'پس از ویرایش یا غیرفعال‌سازی، کلید فعلی پیکربندی این کاربر بلافاصله نامعتبر می‌شود.';
const OWNER_NOTE = 'حساب مالک قابل تغییر نقش یا غیرفعال‌سازی نیست؛ برای تغییر کلید مالک، کلید جدید صادر کنید.';
const HEADERS = ['شناسهٔ تلگرام', 'نام نمایشی', 'نقش پنل', 'دامنهٔ مدیر', 'وضعیت', 'کلید دسترسی', 'منبع', 'عملیات'];
const ROLE_NUMBERS = { owner: 0, operator: 1, accountant: 2, manager: 3, support: 4 };

function legacyRow(id, roleKey, displayName) {
  return {
    telegramUserId: String(id), displayName, role: ROLE_NUMBERS[roleKey], roleKey, active: true,
    source: 'legacy-config', hasAccessKey: true, keyVersion: 0, keyIssuedAt: null, keyRevokedAt: null,
    managerCustomers: roleKey === 'manager' ? ['12'] : [], managerGlobalEmergency: false,
    version: 0, createdAt: null, updatedAt: null
  };
}

function createStaffApi() {
  const state = {
    staff: [
      legacyRow(101, 'owner', 'مالک سامانه'),
      legacyRow(102, 'operator', 'اپراتور (پیکربندی)'),
      {
        telegramUserId: '103', displayName: 'مدیر شعبه', role: 3, roleKey: 'manager', active: true,
        source: 'directory', hasAccessKey: true, keyVersion: 1, keyIssuedAt: '2026-01-15T10:00:00Z',
        keyRevokedAt: null, managerCustomers: ['12'], managerGlobalEmergency: false, version: 2,
        createdAt: '2026-01-14T10:00:00Z', updatedAt: '2026-01-15T10:00:00Z'
      },
      {
        telegramUserId: '105', displayName: 'اپراتور صف', role: 1, roleKey: 'operator', active: true,
        source: 'directory', hasAccessKey: false, keyVersion: 0, keyIssuedAt: null, keyRevokedAt: null,
        managerCustomers: [], managerGlobalEmergency: false, version: 1,
        createdAt: '2026-01-14T10:00:00Z', updatedAt: '2026-01-14T10:00:00Z'
      },
      {
        telegramUserId: '106', displayName: 'حسابدار قدیمی', role: 2, roleKey: 'accountant', active: false,
        source: 'directory', hasAccessKey: false, keyVersion: 1, keyIssuedAt: '2026-01-10T10:00:00Z',
        keyRevokedAt: '2026-01-15T09:00:00Z', managerCustomers: [], managerGlobalEmergency: false, version: 2,
        createdAt: '2026-01-10T10:00:00Z', updatedAt: '2026-01-15T09:00:00Z'
      }
    ],
    keys: 0,
    staleNext: false
  };
  const find = id => state.staff.find(item => item.telegramUserId === String(id));
  const itemNumber = value => ROLE_NUMBERS[value] ?? 3;
  const api = fixtures.createApi({
    config: {
      role: 'owner',
      customers: {
        items: [
          { id: '11111111-1111-4111-8111-111111111111', kimiaCode: '12', displayName: 'مشتری دوازده' },
          { id: '22222222-2222-4222-8222-222222222222', kimiaCode: '21', displayName: 'مشتری بیست‌ویک' }
        ],
        total: 2, page: 1, pageSize: 100
      }
    },
    handle: async ctx => {
      const staffMatch = /^\/api\/staff(?:\/(\d+))?(?:\/(deactivate|reactivate|access-key\/issue|access-key\/revoke))?$/.exec(ctx.path);
      if (!staffMatch) return undefined;
      if (ctx.method === 'GET' && !staffMatch[1]) return ctx.json({ items: state.staff.map(item => ({ ...item })) });
      if (ctx.method === 'POST' && !staffMatch[1]) {
        const body = ctx.body ?? {};
        if (find(body.telegramUserId)) return ctx.json({ error: 'این شناسهٔ تلگرام قبلاً به‌عنوان کاربر پنل ثبت شده است.' }, 409);
        const roleKey = body.role;
        const created = {
          telegramUserId: String(body.telegramUserId), displayName: body.displayName, role: itemNumber(roleKey), roleKey,
          active: true, source: 'directory', hasAccessKey: false, keyVersion: 0, keyIssuedAt: null, keyRevokedAt: null,
          managerCustomers: roleKey === 'manager' ? (body.managerCustomers ?? []) : [],
          managerGlobalEmergency: roleKey === 'manager' && !!body.managerGlobalEmergency,
          version: 1, createdAt: '2026-01-16T10:00:00Z', updatedAt: '2026-01-16T10:00:00Z'
        };
        state.staff.push(created);
        return ctx.json({ ...created });
      }
      const target = find(staffMatch[1]);
      if (!target) return ctx.json({ error: 'کاربر پنل یافت نشد.' }, 404);
      if (ctx.method === 'PUT' && !staffMatch[2]) {
        if (state.staleNext || (ctx.body?.expectedVersion ?? 0) !== target.version) {
          state.staleNext = false;
          return ctx.json({ error: 'اطلاعات کاربر تغییر کرده است؛ فهرست را تازه کنید.' }, 409);
        }
        const body = ctx.body ?? {};
        target.displayName = String(body.displayName ?? target.displayName).trim();
        target.roleKey = body.role;
        target.role = itemNumber(body.role);
        target.managerCustomers = body.role === 'manager' ? (body.managerCustomers ?? []) : [];
        target.managerGlobalEmergency = body.role === 'manager' && !!body.managerGlobalEmergency;
        target.source = 'directory';
        target.version += 1;
        return ctx.json({ ...target });
      }
      if (ctx.method === 'POST' && ctx.body?.expectedVersion !== target.version) {
        return ctx.json({ error: 'اطلاعات کاربر تغییر کرده است؛ فهرست را تازه کنید.' }, 409);
      }
      const action = staffMatch[2];
      if (action === 'deactivate') {
        target.active = false; target.hasAccessKey = false; target.keyRevokedAt = '2026-01-16T12:00:00Z'; target.version += 1;
      } else if (action === 'reactivate') {
        target.active = true; target.version += 1;
      } else if (action === 'access-key/issue') {
        state.keys += 1;
        const accessKey = state.keys.toString(16).padStart(2, '0').repeat(32);
        target.source = 'directory';
        target.hasAccessKey = true; target.keyVersion += 1; target.keyIssuedAt = '2026-01-16T12:00:00Z';
        target.keyRevokedAt = null; target.version += 1;
        return ctx.json({ accessKey, keyVersion: target.keyVersion, issuedAt: target.keyIssuedAt });
      } else if (action === 'access-key/revoke') {
        target.hasAccessKey = false; target.keyRevokedAt = '2026-01-16T12:00:00Z'; target.version += 1;
      }
      return ctx.json({ ...target });
    }
  });
  return { api, state };
}

function rowFor(page, id) {
  return page.locator('.staff-screen table.r-table tbody tr').filter({ hasText: String(id) });
}

async function openStaff(page) {
  await page.locator('.rail-nav .rail-link').filter({ hasText: TITLE }).click();
  await page.getByRole('heading', { name: TITLE, level: 1, exact: true }).waitFor();
  await page.locator('.staff-screen table.r-table tbody tr').first().waitFor();
}

async function waitText(page, text) {
  await page.getByText(text, { exact: true }).first().waitFor({ timeout: 10000 });
}

async function recordMatched(result, page, screens) {
  const visible = await controls.collect(page);
  const entries = controls.entriesForScreens(manifest, screens).filter(entry => entry.kind !== 'absent');
  const missing = [];
  for (const entry of entries) {
    if (visible.some(control => controls.matchesEntry(control, entry))) {
      result.record(`${entry.screen}|${entry.name instanceof RegExp ? entry.name.source : controls.normalize(entry.name)}`);
    } else missing.push(`${entry.screen}:${entry.name}`);
  }
  return missing;
}

(async () => {
  const result = h.createResult(NAME);
  const staticServer = await h.startStatic();
  const browser = await h.launch();
  try {
    await result.test('staff-screen-controls-and-dialogs', async () => {
      const { api } = createStaffApi();
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      try {
        await openStaff(page);

        assert.deepEqual(await recordMatched(result, page, ['panel:owner:staff']), [], 'every staff-screen manifest control is rendered');
        const headers = (await page.locator('.staff-screen table.r-table thead th').allTextContents()).map(text => text.trim());
        assert.deepEqual(headers, HEADERS);
        await waitText(page, 'هر تغییر با تأیید مستقل تلگرام انجام می‌شود. نقش گروه تلگرام و دسترسی اپ مشتری جداگانه‌اند و از این صفحه تغییر نمی‌شوند.');

        const ownerRow = rowFor(page, 101);
        assert.equal((await ownerRow.locator('td[data-l="نام نمایشی"]').innerText()).trim(), 'مالک سامانه');
        assert.ok((await ownerRow.innerText()).includes(OWNER_NOTE), 'Owner row shows the protected-account note');
        assert.deepEqual(await ownerRow.locator('button').allTextContents(), ['صدور کلید جدید']);

        const legacyRow = rowFor(page, 102);
        assert.ok((await legacyRow.locator('td[data-l="منبع"]').innerText()).includes('از پیکربندی'));
        assert.equal((await legacyRow.locator('td[data-l="کلید دسترسی"]').innerText()).trim(), 'فعال · از پیکربندی');
        assert.ok((await legacyRow.innerText()).includes(LEGACY_WARNING), 'legacy-config row carries the warning');

        assert.equal((await rowFor(page, 103).locator('td[data-l="دامنهٔ مدیر"]').innerText()).trim(), '12');
        assert.equal((await rowFor(page, 106).locator('td[data-l="وضعیت"]').innerText()).trim(), 'غیرفعال');

        await page.getByRole('button', { name: 'کاربر جدید', exact: true }).click();
        const dialog = page.getByRole('dialog', { name: 'کاربر پنل', exact: true });
        await dialog.waitFor();
        const roleSelect = dialog.getByLabel('نقش پنل', { exact: true });
        assert.deepEqual(await roleSelect.locator('option').allTextContents(), ['مدیر', 'اپراتور', 'حسابدار', 'پشتیبان']);
        assert.deepEqual(await roleSelect.locator('option').evaluateAll(options => options.map(option => option.value)),
          ['manager', 'operator', 'accountant', 'support']);
        assert.equal(await roleSelect.inputValue(), 'manager');
        assert.ok(!(await roleSelect.locator('option').allTextContents()).includes('مالک'), 'Owner role is never offered');
        const scope = dialog.getByLabel('دامنهٔ مدیر', { exact: true });
        assert.deepEqual(await scope.locator('option').evaluateAll(options => options.map(option => option.value)), ['12', '21']);
        assert.equal(await dialog.getByLabel('دسترسی اضطراری سراسری (GlobalEmergency)', { exact: true }).count(), 1);
        assert.deepEqual(await recordMatched(result, page, ['dialog:staff-create']), [], 'every create-dialog manifest control is rendered');

        // Validation: required Telegram id, then Manager without scope (exact inline copy).
        await dialog.getByRole('button', { name: 'ایجاد کاربر', exact: true }).click();
        await dialog.getByText('شناسهٔ عددی تلگرام الزامی است.', { exact: true }).waitFor();
        await dialog.getByLabel('شناسهٔ عددی تلگرام', { exact: true }).fill('880001');
        await dialog.getByLabel('نام نمایشی', { exact: true }).fill('مدیر آزمایشی');
        await dialog.getByRole('button', { name: 'ایجاد کاربر', exact: true }).click();
        await dialog.getByText(MANAGER_SCOPE_ERROR, { exact: true }).waitFor();
        assert.equal(api.callsFor('POST', '/api/staff').length, 0, 'client validation never calls the API');

        // Create Manager with customer scope; the row appears without reload.
        await scope.selectOption(['12']);
        await dialog.getByRole('button', { name: 'ایجاد کاربر', exact: true }).click();
        await waitText(page, 'کاربر پنل ثبت شد. برای ورود، کلید دسترسی صادر کنید.');
        await rowFor(page, 880001).waitFor();
        assert.equal((await rowFor(page, 880001).locator('td[data-l="کلید دسترسی"]').innerText()).trim(), 'بدون کلید');
        assert.deepEqual(api.lastCall('POST', '/api/staff').body, {
          telegramUserId: '880001', displayName: 'مدیر آزمایشی', role: 'manager',
          managerCustomers: ['12'], managerGlobalEmergency: false
        });

        // Duplicate Telegram id: server 409 message is shown inline in the dialog.
        await page.getByRole('button', { name: 'کاربر جدید', exact: true }).click();
        await dialog.waitFor();
        await dialog.getByLabel('شناسهٔ عددی تلگرام', { exact: true }).fill('102');
        await dialog.getByLabel('نام نمایشی', { exact: true }).fill('تکراری');
        await dialog.getByLabel('دامنهٔ مدیر', { exact: true }).selectOption(['12']);
        await dialog.getByRole('button', { name: 'ایجاد کاربر', exact: true }).click();
        await dialog.getByText('این شناسهٔ تلگرام قبلاً به‌عنوان کاربر پنل ثبت شده است.', { exact: true }).waitFor();

        // Invalid role (tampered select) is rejected inline before any API call.
        const postsBefore = api.callsFor('POST', '/api/staff').length;
        await dialog.getByLabel('شناسهٔ عددی تلگرام', { exact: true }).fill('880003');
        await dialog.getByLabel('نام نمایشی', { exact: true }).fill('نقش نامعتبر');
        await dialog.getByLabel('نقش پنل', { exact: true }).evaluate(select => {
          const option = document.createElement('option');
          option.value = 'owner'; option.textContent = 'مالک';
          select.appendChild(option);
        });
        await dialog.getByLabel('نقش پنل', { exact: true }).selectOption('owner');
        await dialog.getByRole('button', { name: 'ایجاد کاربر', exact: true }).click();
        await dialog.getByText('نقش پنل معتبر نیست.', { exact: true }).waitFor();
        assert.equal(api.callsFor('POST', '/api/staff').length, postsBefore, 'invalid role never reaches the API');
        await dialog.getByRole('button', { name: 'انصراف', exact: true }).click();
        await dialog.waitFor({ state: 'hidden' });

        result.screen('panel:owner:staff', 'dialog:staff-create');
        h.assertClean(page);
      } finally { await page.context().close(); }
    });

    await result.test('staff-row-actions-owner-and-legacy', async () => {
      const { api, state } = createStaffApi();
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      try {
        await openStaff(page);
        const keyDialog = page.getByRole('dialog', { name: 'کلید دسترسی جدید', exact: true });

        // Rotation of a directory key: confirm copy, one-time key dialog, ghost key after close.
        const confirmRotate = await h.withDialog(page, 'accept', () =>
          rowFor(page, 103).getByRole('button', { name: 'صدور کلید جدید', exact: true }).click());
        assert.equal(confirmRotate.message, 'کلید قبلی بلافاصله نامعتبر می‌شود.');
        await keyDialog.waitFor();
        const rotatedKey = (await keyDialog.locator('.staff-key-box code').innerText()).trim();
        assert.match(rotatedKey, /^[0-9a-f]{64}$/);
        await keyDialog.getByText('این کلید فقط یک‌بار نمایش داده می‌شود؛ آن را در جای امن نگه دارید. پنل این کلید را ذخیره نمی‌کند.', { exact: true }).waitFor();
        assert.deepEqual(await recordMatched(result, page, ['dialog:staff-key']), [], 'every one-time key dialog manifest control is rendered');
        await keyDialog.getByRole('button', { name: 'کپی کلید', exact: true }).click();
        await keyDialog.getByRole('button', { name: 'بستن', exact: true }).click();
        await keyDialog.waitFor({ state: 'hidden' });
        assert.equal((await page.content()).includes(rotatedKey), false, 'closed dialog leaves no key in the DOM');
        assert.ok((await rowFor(page, 103).locator('td[data-l="کلید دسترسی"]').innerText()).startsWith('فعال · صدور'));

        // Issue on a keyless row: no rotation confirm.
        await rowFor(page, 105).getByRole('button', { name: 'صدور کلید دسترسی', exact: true }).click();
        await keyDialog.waitFor();
        const issuedKey = (await keyDialog.locator('.staff-key-box code').innerText()).trim();
        assert.match(issuedKey, /^[0-9a-f]{64}$/);
        await keyDialog.getByRole('button', { name: 'بستن', exact: true }).click();
        await keyDialog.waitFor({ state: 'hidden' });
        assert.equal((await page.content()).includes(issuedKey), false, 'issued key is removed on close');
        assert.equal(api.lastCall('POST', '/api/staff/105/access-key/issue').body.expectedVersion, 1);

        // Revoke.
        const confirmRevoke = await h.withDialog(page, 'accept', () =>
          rowFor(page, 103).getByRole('button', { name: 'ابطال کلید دسترسی', exact: true }).click());
        assert.equal(confirmRevoke.message, 'کلید فعلی بلافاصله نامعتبر می‌شود؛ کاربر باید کلید جدید دریافت کند.');
        await waitText(page, 'کلید دسترسی باطل شد.');
        assert.ok((await rowFor(page, 103).locator('td[data-l="کلید دسترسی"]').innerText()).startsWith('باطل ·'));
        assert.equal(await rowFor(page, 103).getByRole('button', { name: 'صدور کلید دسترسی', exact: true }).count(), 1);

        // Deactivate + reactivate.
        const confirmDeactivate = await h.withDialog(page, 'accept', () =>
          rowFor(page, 105).getByRole('button', { name: 'غیرفعال کردن', exact: true }).click());
        assert.equal(confirmDeactivate.message, 'با غیرفعال‌سازی، کلید دسترسی فعلی باطل و دسترسی فوراً قطع می‌شود.');
        await waitText(page, 'کاربر غیرفعال شد؛ کلید دسترسی او باطل شد.');
        assert.equal((await rowFor(page, 105).locator('td[data-l="وضعیت"]').innerText()).trim(), 'غیرفعال');
        assert.equal(await rowFor(page, 105).getByRole('button', { name: 'صدور کلید دسترسی', exact: true }).count(), 0);
        await rowFor(page, 105).getByRole('button', { name: 'فعال کردن', exact: true }).click();
        await waitText(page, 'کاربر فعال شد. برای ورود، کلید دسترسی جدید صادر کنید.');
        assert.equal(await rowFor(page, 105).getByRole('button', { name: 'صدور کلید دسترسی', exact: true }).count(), 1);

        // Edit directory row (PUT with expectedVersion).
        await rowFor(page, 105).getByRole('button', { name: 'ویرایش', exact: true }).click();
        const editDialog = page.getByRole('dialog', { name: 'ویرایش کاربر پنل', exact: true });
        await editDialog.waitFor();
        await editDialog.getByLabel('نام نمایشی', { exact: true }).fill('اپراتور ویرایش‌شده');
        await editDialog.getByLabel('نقش پنل', { exact: true }).selectOption('support');
        await editDialog.getByRole('button', { name: 'ذخیره تغییرات', exact: true }).click();
        await waitText(page, 'تغییرات ذخیره شد.');
        await editDialog.waitFor({ state: 'hidden' });
        const put = api.lastCall('PUT', '/api/staff/105');
        assert.equal(put.body.expectedVersion, 4, 'issue + deactivate + reactivate incremented the version from 1 to 4');
        assert.equal(put.body.role, 'support');
        assert.ok((await rowFor(page, 105).innerText()).includes('اپراتور ویرایش‌شده'));
        assert.ok((await rowFor(page, 105).locator('td[data-l="نقش پنل"]').innerText()).includes('پشتیبان'));

        // Edit legacy-config row: warning shown, entry becomes directory after save.
        await rowFor(page, 102).getByRole('button', { name: 'ویرایش', exact: true }).click();
        await editDialog.waitFor();
        assert.ok((await editDialog.innerText()).includes(LEGACY_WARNING));
        await editDialog.getByLabel('نام نمایشی', { exact: true }).fill('اپراتور پس از تبدیل');
        await editDialog.getByRole('button', { name: 'ذخیره تغییرات', exact: true }).click();
        await waitText(page, 'تغییرات ذخیره شد.');
        await editDialog.waitFor({ state: 'hidden' });
        assert.equal(api.lastCall('PUT', '/api/staff/102').body.expectedVersion, 0);
        assert.equal((await rowFor(page, 102).locator('td[data-l="منبع"]').innerText()).trim(), 'دایرکتوری');
        assert.ok((await rowFor(page, 102).innerText()).includes('اپراتور پس از تبدیل'));

        // Stale version 409 is shown inline in the edit dialog.
        state.staleNext = true;
        await rowFor(page, 103).getByRole('button', { name: 'ویرایش', exact: true }).click();
        await editDialog.waitFor();
        assert.deepEqual(await recordMatched(result, page, ['dialog:staff-edit']), [], 'every edit-dialog manifest control is rendered');
        await editDialog.getByLabel('نام نمایشی', { exact: true }).fill('نام تازه');
        await editDialog.getByRole('button', { name: 'ذخیره تغییرات', exact: true }).click();
        await editDialog.getByText('اطلاعات کاربر تغییر کرده است؛ فهرست را تازه کنید.', { exact: true }).waitFor();
        assert.equal(await editDialog.isVisible(), true, 'stale edit keeps the dialog open');
        await editDialog.getByRole('button', { name: 'انصراف', exact: true }).click();
        await editDialog.waitFor({ state: 'hidden' });

        result.screen('panel:owner:staff', 'dialog:staff-edit', 'dialog:staff-key');
        h.assertClean(page);
      } finally { await page.context().close(); }
    });

    // E08 supplementary coverage for the S-16 loading, empty and error states
    // (the real L3-real journey in tests/e2e-real/46-staff-access-keys.cjs covers
    // loading and error against the real API; the empty list is structurally
    // unreachable with a configured Owner, so it is contract-checked here).
    await result.test('staff-screen-states-loading-empty-error', async () => {
      const state = { mode: 'loading' };
      const api = fixtures.createApi({
        config: { role: 'owner' },
        handle: async ctx => {
          if (ctx.method === 'GET' && ctx.path === '/api/staff') {
            if (state.mode === 'loading') {
              await new Promise(resolve => setTimeout(resolve, 400));
              return ctx.json({ items: [] });
            }
            if (state.mode === 'error') return ctx.json({ error: 'کلید دسترسی پنل معتبر نیست.' }, 401);
            return ctx.json({ items: [legacyRow(101, 'owner', 'مالک سامانه')] });
          }
          return undefined;
        }
      });
      const page = await h.panelPage(browser, { fixture: api, baseUrl: staticServer.url });
      try {
        await page.locator('.rail-nav .rail-link').filter({ hasText: TITLE }).click();
        await page.getByRole('heading', { name: TITLE, level: 1, exact: true }).waitFor();
        await page.getByText('در حال خواندن کاربران پنل…', { exact: true }).waitFor({ timeout: 5000 });
        await page.getByText('کاربری ثبت نشده است', { exact: true }).waitFor({ timeout: 5000 });
        assert.equal(await page.getByText('در حال خواندن کاربران پنل…', { exact: true }).count(), 0,
          'loading state clears after the response');

        state.mode = 'error';
        await page.locator('.rail-nav .rail-link').filter({ hasText: 'صف پیام‌ها' }).click();
        await page.getByRole('heading', { name: 'صف پیام‌ها', level: 2, exact: true }).waitFor();
        await page.locator('.rail-nav .rail-link').filter({ hasText: TITLE }).click();
        await page.getByRole('heading', { name: TITLE, level: 1, exact: true }).waitFor();
        const errorBox = page.locator('.staff-screen .error');
        await errorBox.waitFor();
        assert.ok((await errorBox.innerText()).includes('کلید دسترسی پنل معتبر نیست.'));
        const retry = errorBox.getByRole('button', { name: 'تلاش دوباره', exact: true });
        await retry.click();
        await page.waitForTimeout(150);
        assert.ok((await errorBox.innerText()).includes('کلید دسترسی پنل معتبر نیست.'),
          'retry keeps the error state while the API still fails');
        assert.equal(api.callsFor('GET', '/api/staff').length, 3, 'initial load + failed load + retry reached the fixture');

        state.mode = 'ok';
        await retry.click();
        await rowFor(page, 101).waitFor();
        assert.equal((await rowFor(page, 101).locator('td[data-l="نام نمایشی"]').innerText()).trim(), 'مالک سامانه');
        assert.equal(api.callsFor('GET', '/api/staff').length, 4, 'successful retry reloaded the staff list');
        h.assertClean(page);
      } finally { await page.context().close(); }
    });
  } finally {
    await browser.close();
    await staticServer.close();
    result.write();
  }
  console.log(`${result.passed}/${result.total} passed`);
})().catch(error => { console.error(error.stack || error.message); process.exit(1); });
