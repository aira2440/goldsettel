'use strict';
// Control manifest (plan §4). One entry per rendered interactive control.
// `test` = "<file>#<testName>" that performs the action (checked by run-all coverage in UX-B5).
// Screen ids:
//   login | shell:<role> | panel:<role>:<tab> | panel:...d-substate | manager-shell |
//   customer-app:<section> | dialog:<name>
// Screen ids like `shell:<role>` apply to every panel screen of that role.

const OWNER_TABS = [
  'داشبورد تسویه', 'صف پیام‌ها', 'معاملات و ارزش‌گذاری', 'درخواست‌های حساب', 'صف بررسی فیش', 'بستن روز و موارد زمانی',
  'دستورهای پرداخت', 'اتصال گروه‌ها', 'مدیریت مشتریان', 'کاربران و دسترسی پنل', 'هشدار صف', 'سابقه ارسال و دریافت'
];
const OPERATOR_TABS = [
  'داشبورد تسویه', 'صف پیام‌ها', 'معاملات و ارزش‌گذاری', 'درخواست‌های حساب', 'صف بررسی فیش', 'بستن روز و موارد زمانی', 'دستورهای پرداخت'
];
const ACCOUNTANT_TABS = ['داشبورد تسویه', 'صف پیام‌ها', 'معاملات و ارزش‌گذاری', 'دستورهای پرداخت'];
const RIBBON_LABELS = ['پیام‌های دریافتی', 'درخواست‌های تازه', 'دستورها', 'اسناد ماک', 'تسویهٔ ماک'];

function shellEntries(role, tabs, { ribbon = RIBBON_LABELS, offline = false, bell = false } = {}) {
  const entries = tabs.map(name => ({
    screen: `shell:${role}`, name, kind: 'button', test: '02-shell-navigation#navigate-all-tabs'
  }));
  entries.push(
    { screen: `shell:${role}`, name: /جمع کردن منو|باز کردن منو/, kind: 'button', test: '02-shell-navigation#rail-collapse-desktop' },
    { screen: `shell:${role}`, name: 'خروج از حساب', kind: 'button', test: '54-login-role#logout-all-roles' },
    { screen: `shell:${role}`, name: 'تغییر روشنایی', kind: 'button', test: '02-shell-navigation#theme-toggle-persist' }
  );
  if (bell) {
    entries.push({ screen: `shell:${role}`, name: 'اعلان‌های عضویت', kind: 'button', test: '08-groups#groups-operator-notifications' });
  }
  if (offline) {
    entries.push({ screen: `shell:${role}`, name: 'بارگذاری نمونه آفلاین', kind: 'button', test: '01-login-roles#approval-prompt' });
  }
  for (const label of ribbon) {
    entries.push({
      screen: `shell:${role}`,
      name: new RegExp(label.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')),
      kind: 'button',
      test: '02-shell-navigation#ribbon-navigation'
    });
  }
  entries.push({
    screen: `shell:${role}`,
    name: /^(شروع تازه|دموی گام‌به‌گام|شبیه‌ساز تلگرام|خروج)$/,
    kind: 'absent',
    note: 'mockup-only affordances must NOT exist in the real panel'
  });
  return entries;
}

const entries = [
  // Login screen — AUTH-05 S-17: username/password, exactly five first-screen roles
  // (single-select, server-authorized), no 64-character access-key field/fallback.
  { screen: 'login', name: 'نام کاربری', kind: 'input', test: '54-login-role#login-screen-five-roles-single-select-no-key' },
  { screen: 'login', name: 'گذرواژه', kind: 'input', test: '54-login-role#login-screen-five-roles-single-select-no-key' },
  { screen: 'login', name: 'مالک', kind: 'radio', test: '54-login-role#login-screen-five-roles-single-select-no-key' },
  { screen: 'login', name: 'مدیر', kind: 'radio', test: '54-login-role#login-screen-five-roles-single-select-no-key' },
  { screen: 'login', name: 'اپراتور', kind: 'radio', test: '54-login-role#login-screen-five-roles-single-select-no-key' },
  { screen: 'login', name: 'حسابدار', kind: 'radio', test: '54-login-role#login-screen-five-roles-single-select-no-key' },
  { screen: 'login', name: 'پشتیبان', kind: 'radio', test: '54-login-role#login-screen-five-roles-single-select-no-key' },
  { screen: 'login', name: 'ورود', kind: 'submit', test: '54-login-role#owner-login-logout-session-revoked' },

  // Shell per role (applies to every panel screen of that role)
  ...shellEntries('owner', OWNER_TABS, { offline: true, bell: true }),
  ...shellEntries('operator', OPERATOR_TABS, { bell: true }),
  ...shellEntries('accountant', ACCOUNTANT_TABS, {
    ribbon: ['پیام‌های دریافتی', 'دستورها', 'تسویهٔ ماک']
  }),
  // AUTH-07 (negative auth matrix): the support access-card logout control is exercised by the
  // real-browser AUTH-07 acceptance script (additive only; no new AUTH-07 screen/control).
  { screen: 'shell:support', name: 'خروج از حساب', kind: 'button', test: '57-auth-role-negative#browser-role-switch-requires-logout-and-unauthorized-role-401' },

  // Inbox list screen (owner)
  { screen: 'panel:owner:inbox', name: 'نمایش پیام‌های تعیین وضعیت‌شده', kind: 'checkbox', test: '03-inbox#show-all-filter' },
  { screen: 'panel:owner:inbox', name: 'ورود دستی مدرک', kind: 'summary', test: '03-inbox#manual-intake' },
  { screen: 'panel:owner:inbox', name: 'شناسهٔ گروه', kind: 'input', test: '03-inbox#manual-intake' },
  { screen: 'panel:owner:inbox', name: 'کد مشتری', kind: 'input', test: '03-inbox#manual-intake' },
  { screen: 'panel:owner:inbox', name: 'منبع مدرک', kind: 'input', test: '03-inbox#manual-intake' },
  { screen: 'panel:owner:inbox', name: 'زمان اصلی با اختلاف ساعت', kind: 'input', test: '03-inbox#manual-intake' },
  { screen: 'panel:owner:inbox', name: 'متن مدرک', kind: 'textarea', test: '03-inbox#manual-intake' },
  { screen: 'panel:owner:inbox', name: 'اصل پیوست', kind: 'file', test: '03-inbox#manual-intake' },
  { screen: 'panel:owner:inbox', name: 'ثبت برای بررسی', kind: 'submit', test: '03-inbox#manual-intake' },
  { screen: 'panel:owner:inbox', name: 'بررسی', kind: 'button', test: '03-inbox#open-close-detail' },

  // Inbox list screens for operator (manual intake allowed) and accountant (no intake)
  { screen: 'panel:operator:inbox', name: 'نمایش پیام‌های تعیین وضعیت‌شده', kind: 'checkbox', test: '03-inbox#show-all-filter' },
  { screen: 'panel:operator:inbox', name: 'ورود دستی مدرک', kind: 'summary', test: '03-inbox#manual-intake' },
  { screen: 'panel:operator:inbox', name: 'شناسهٔ گروه', kind: 'input', test: '03-inbox#manual-intake' },
  { screen: 'panel:operator:inbox', name: 'کد مشتری', kind: 'input', test: '03-inbox#manual-intake' },
  { screen: 'panel:operator:inbox', name: 'منبع مدرک', kind: 'input', test: '03-inbox#manual-intake' },
  { screen: 'panel:operator:inbox', name: 'زمان اصلی با اختلاف ساعت', kind: 'input', test: '03-inbox#manual-intake' },
  { screen: 'panel:operator:inbox', name: 'متن مدرک', kind: 'textarea', test: '03-inbox#manual-intake' },
  { screen: 'panel:operator:inbox', name: 'اصل پیوست', kind: 'file', test: '03-inbox#manual-intake' },
  { screen: 'panel:operator:inbox', name: 'ثبت برای بررسی', kind: 'submit', test: '03-inbox#manual-intake' },
  { screen: 'panel:operator:inbox', name: 'بررسی', kind: 'button', test: '03-inbox#open-close-detail' },
  { screen: 'panel:accountant:inbox', name: 'نمایش پیام‌های تعیین وضعیت‌شده', kind: 'checkbox', test: '03-inbox#show-all-filter' },
  { screen: 'panel:accountant:inbox', name: 'بررسی', kind: 'button', test: '03-inbox#open-close-detail' },

  // Inbox detail: text message with proposal, question form and account draft (OrderForm)
  { screen: 'panel:owner:inbox-detail', name: 'بستن', kind: 'button', test: '03-inbox#open-close-detail' },
  { screen: 'panel:owner:inbox-detail', name: 'دریافت اصل پیوست', kind: 'button', test: '03-inbox#attachment-download-and-retry' },
  { screen: 'panel:owner:inbox-detail', name: 'تحلیل دوباره متن', kind: 'button', test: '03-inbox#reanalyze-and-proposal-fill' },
  { screen: 'panel:owner:inbox-detail', name: 'نسخهٔ برداشت', kind: 'select', test: '03-inbox#reanalyze-and-proposal-fill' },
  { screen: 'panel:owner:inbox-detail', name: 'استفاده از پرسش پیشنهادی', kind: 'button', test: '03-inbox#reanalyze-and-proposal-fill' },
  { screen: 'panel:owner:inbox-detail', name: 'پرسش اپراتور', kind: 'input', test: '03-inbox#question-form' },
  { screen: 'panel:owner:inbox-detail', name: 'ارسال پرسش به همان گروه', kind: 'submit', test: '03-inbox#question-form' },
  { screen: 'panel:owner:inbox-detail', name: 'مبلغ درخواست', kind: 'input', test: '03-inbox#account-draft' },
  { screen: 'panel:owner:inbox-detail', name: 'واحد مبلغ', kind: 'select', test: '03-inbox#account-draft' },
  { screen: 'panel:owner:inbox-detail', name: 'سررسید درخواست', kind: 'input', test: '03-inbox#account-draft' },
  { screen: 'panel:owner:inbox-detail', name: 'حداقل سهم (با واحد انتخابی)', kind: 'input', test: '03-inbox#account-draft' },
  { screen: 'panel:owner:inbox-detail', name: 'حداکثر سهم (با واحد انتخابی)', kind: 'input', test: '03-inbox#account-draft' },
  { screen: 'panel:owner:inbox-detail', name: 'تعداد سهم', kind: 'input', test: '03-inbox#account-draft' },
  { screen: 'panel:owner:inbox-detail', name: 'روش انتقال', kind: 'input', test: '03-inbox#account-draft' },
  { screen: 'panel:owner:inbox-detail', name: 'منشأ مبلغ، سررسید و حدود', kind: 'input', test: '03-inbox#account-draft' },
  { screen: 'panel:owner:inbox-detail', name: 'اجازهٔ تقسیم', kind: 'checkbox', test: '03-inbox#account-draft' },
  { screen: 'panel:owner:inbox-detail', name: 'نوع شناسه', kind: 'select', test: '03-inbox#account-draft' },
  { screen: 'panel:owner:inbox-detail', name: 'شناسهٔ مقصد', kind: 'input', test: '03-inbox#account-draft' },
  { screen: 'panel:owner:inbox-detail', name: 'منشأ شناسه', kind: 'input', test: '03-inbox#account-draft' },
  { screen: 'panel:owner:inbox-detail', name: 'نام صاحب حساب', kind: 'input', test: '03-inbox#account-draft' },
  { screen: 'panel:owner:inbox-detail', name: 'منشأ نام صاحب حساب', kind: 'input', test: '03-inbox#account-draft' },
  { screen: 'panel:owner:inbox-detail', name: 'بانک در مدرک معرفی', kind: 'input', test: '03-inbox#account-draft' },
  { screen: 'panel:owner:inbox-detail', name: 'استفاده از مقادیر پیشنهادی', kind: 'button', test: '03-inbox#reanalyze-and-proposal-fill' },
  { screen: 'panel:owner:inbox-detail', name: 'ثبت پیش‌نویس', kind: 'submit', test: '03-inbox#account-draft' },

  // Inbox detail: receipt message (re-read + open review queue)
  { screen: 'panel:owner:inbox-receipt-detail', name: 'بستن', kind: 'button', test: '03-inbox#open-close-detail' },
  { screen: 'panel:owner:inbox-receipt-detail', name: 'دریافت اصل پیوست', kind: 'button', test: '03-inbox#attachment-download-and-retry' },
  { screen: 'panel:owner:inbox-receipt-detail', name: 'خواندن دوباره فیش', kind: 'button', test: '03-inbox#receipt-detail' },
  { screen: 'panel:owner:inbox-receipt-detail', name: 'باز کردن صف بررسی فیش', kind: 'button', test: '03-inbox#receipt-detail' },
  { screen: 'panel:owner:inbox-receipt-detail', name: 'پرسش اپراتور', kind: 'input', test: '03-inbox#question-form' },
  { screen: 'panel:owner:inbox-receipt-detail', name: 'ارسال پرسش به همان گروه', kind: 'submit', test: '03-inbox#question-form' },

  // Inbox detail: message with failed attachment (retry button)
  { screen: 'panel:owner:inbox-failed-media', name: 'بستن', kind: 'button', test: '03-inbox#open-close-detail' },
  { screen: 'panel:owner:inbox-failed-media', name: 'دریافت دوبارهٔ اصل پیوست', kind: 'button', test: '03-inbox#attachment-download-and-retry' },
  { screen: 'panel:owner:inbox-failed-media', name: 'تحلیل دوباره متن', kind: 'button', test: '03-inbox#reanalyze-and-proposal-fill' },
  { screen: 'panel:owner:inbox-failed-media', name: 'پرسش اپراتور', kind: 'input', test: '03-inbox#question-form' },
  { screen: 'panel:owner:inbox-failed-media', name: 'ارسال پرسش به همان گروه', kind: 'submit', test: '03-inbox#question-form' },

  // Inbox detail: message that already has a receive request
  { screen: 'panel:owner:inbox-requested-detail', name: 'بستن', kind: 'button', test: '03-inbox#open-close-detail' },
  { screen: 'panel:owner:inbox-requested-detail', name: 'تحلیل دوباره متن', kind: 'button', test: '03-inbox#reanalyze-and-proposal-fill' },
  { screen: 'panel:owner:inbox-requested-detail', name: 'دیدن درخواست حساب', kind: 'button', test: '03-inbox#open-request-detail' },
  { screen: 'panel:owner:inbox-requested-detail', name: 'پرسش اپراتور', kind: 'input', test: '03-inbox#question-form' },
  { screen: 'panel:owner:inbox-requested-detail', name: 'ارسال پرسش به همان گروه', kind: 'submit', test: '03-inbox#question-form' },

  // Customer app: login screen
  { screen: 'customer-app:login', name: 'کلید اپ آزمایشی', kind: 'input', test: '11-customer-app#customer-app-login-obligations-detail-copy' },
  { screen: 'customer-app:login', name: 'ورود', kind: 'submit', test: '11-customer-app#customer-app-login-obligations-detail-copy' },

  // Customer app: home (header, obligations, balance and request forms)
  { screen: 'customer-app:home', name: 'خروج', kind: 'button', test: '11-customer-app#customer-app-login-obligations-detail-copy' },
  { screen: 'customer-app:home', name: 'راهنما و تازه‌سازی تعهدات', kind: 'button', test: '11-customer-app#customer-app-login-obligations-detail-copy' },
  { screen: 'customer-app:home', name: /^GS-[0-9]+ · /, kind: 'button', test: '11-customer-app#customer-app-login-obligations-detail-copy' },
  { screen: 'customer-app:home', name: 'تاریخ سررسید', kind: 'input', test: '11-customer-app#customer-app-balance-and-request' },
  { screen: 'customer-app:home', name: 'مشاهده مانده', kind: 'submit', test: '11-customer-app#customer-app-balance-and-request' },
  { screen: 'customer-app:home', name: 'نوع حساب', kind: 'select', test: '11-customer-app#customer-app-balance-and-request' },
  { screen: 'customer-app:home', name: 'شناسه حساب', kind: 'input', test: '11-customer-app#customer-app-balance-and-request' },
  { screen: 'customer-app:home', name: 'صاحب حساب', kind: 'input', test: '11-customer-app#customer-app-balance-and-request' },
  { screen: 'customer-app:home', name: 'بانک', kind: 'input', test: '11-customer-app#customer-app-balance-and-request' },
  { screen: 'customer-app:home', name: 'مبلغ', kind: 'input', test: '11-customer-app#customer-app-balance-and-request' },
  { screen: 'customer-app:home', name: 'واحد', kind: 'select', test: '11-customer-app#customer-app-balance-and-request' },
  { screen: 'customer-app:home', name: 'سررسید درخواست', kind: 'input', test: '11-customer-app#customer-app-balance-and-request' },
  { screen: 'customer-app:home', name: 'امکان چند پرداخت', kind: 'checkbox', test: '11-customer-app#customer-app-balance-and-request' },
  { screen: 'customer-app:home', name: 'کمترین مبلغ', kind: 'input', test: '11-customer-app#customer-app-balance-and-request' },
  { screen: 'customer-app:home', name: 'بیشترین مبلغ', kind: 'input', test: '11-customer-app#customer-app-balance-and-request' },
  { screen: 'customer-app:home', name: 'تعداد پرداخت', kind: 'input', test: '11-customer-app#customer-app-balance-and-request' },
  { screen: 'customer-app:home', name: 'روش پرداخت', kind: 'input', test: '11-customer-app#customer-app-balance-and-request' },
  { screen: 'customer-app:home', name: 'ثبت پیش‌نویس', kind: 'submit', test: '11-customer-app#customer-app-balance-and-request' },

  // Customer app: order detail
  { screen: 'customer-app:detail', name: 'کپی دستور', kind: 'button', test: '11-customer-app#customer-app-login-obligations-detail-copy' },
  { screen: 'customer-app:detail', name: 'متن دستور', kind: 'textarea', test: '11-customer-app#customer-app-login-obligations-detail-copy' },
  { screen: 'customer-app:detail', name: 'فیش‌ها', kind: 'file', test: '11-customer-app#customer-app-receipts-and-exception' },
  { screen: 'customer-app:detail', name: 'ثبت فیش‌ها', kind: 'submit', test: '11-customer-app#customer-app-receipts-and-exception' },
  { screen: 'customer-app:detail', name: 'اقدام', kind: 'select', test: '11-customer-app#customer-app-receipts-and-exception' },
  { screen: 'customer-app:detail', name: 'شرح', kind: 'input', test: '11-customer-app#customer-app-receipts-and-exception' },
  { screen: 'customer-app:detail', name: 'ثبت برای بررسی', kind: 'submit', test: '11-customer-app#customer-app-receipts-and-exception' },

  // Customers list header (only in list mode)
  { screen: 'customers:list-head', name: 'ثبت مشتری جدید', kind: 'button', test: '09-customers#customers-list-and-pagination' },

  // Customers non-list header (create/edit/details)
  { screen: 'customers:mode-head', name: 'بازگشت به فهرست', kind: 'button', test: '09-customers#customer-create-wizard' },

  // Customers list: filters, row actions and pagination
  { screen: 'customers:list', name: 'جستجو', kind: 'input', test: '09-customers#customers-list-and-pagination' },
  { screen: 'customers:list', name: 'گروه', kind: 'input', test: '09-customers#customers-list-and-pagination' },
  { screen: 'customers:list', name: 'کد پیگیری', kind: 'input', test: '09-customers#customers-list-and-pagination' },
  { screen: 'customers:list', name: 'وضعیت', kind: 'select', test: '09-customers#customers-list-and-pagination' },
  { screen: 'customers:list', name: 'نوع مشتری', kind: 'select', test: '09-customers#customers-list-and-pagination' },
  { screen: 'customers:list', name: 'مشاهده جزئیات', kind: 'button', test: '09-customers#customers-list-and-pagination' },
  { screen: 'customers:list', name: 'ویرایش', kind: 'button', test: '09-customers#customers-list-and-pagination' },
  { screen: 'customers:list', name: 'اتصال گروه تلگرام', kind: 'button', test: '09-customers#customers-list-and-pagination' },
  { screen: 'customers:list', name: 'تغییر وضعیت', kind: 'button', test: '09-customers#customers-list-and-pagination' },
  { screen: 'customers:list', name: 'قبلی', kind: 'button', test: '09-customers#customers-list-and-pagination' },
  { screen: 'customers:list', name: 'بعدی', kind: 'button', test: '09-customers#customers-list-and-pagination' },

  // Customers create wizard tabs
  { screen: 'customers:create-tabs', name: 'اطلاعات پایه', kind: 'tab', test: '09-customers#customer-create-wizard' },
  { screen: 'customers:create-tabs', name: 'اطلاعات ارتباطی', kind: 'tab', test: '09-customers#customer-create-wizard' },
  { screen: 'customers:create-tabs', name: 'اتصال گروه تلگرام', kind: 'tab', test: '09-customers#customer-create-wizard' },
  { screen: 'customers:create-tabs', name: 'نمایندگان مجاز', kind: 'tab', test: '09-customers#customer-create-wizard' },
  { screen: 'customers:create-tabs', name: 'بررسی و تأیید', kind: 'tab', test: '09-customers#customer-create-wizard' },

  // Wizard step 0: base information
  { screen: 'customers:create-step0', name: 'کد کیمیا', kind: 'input', test: '09-customers#customer-create-wizard' },
  { screen: 'customers:create-step0', name: 'نوع مشتری', kind: 'select', test: '09-customers#customer-create-wizard' },
  { screen: 'customers:create-step0', name: 'نام', kind: 'input', test: '09-customers#customer-create-wizard' },
  { screen: 'customers:create-step0', name: 'نام خانوادگی', kind: 'input', test: '09-customers#customer-create-wizard' },
  { screen: 'customers:create-step0', name: 'نام نمایشی', kind: 'input', test: '09-customers#customer-create-wizard' },
  { screen: 'customers:create-step0', name: 'مرحله بعد', kind: 'submit', test: '09-customers#customer-create-wizard' },

  // Wizard step 1: contact information
  { screen: 'customers:create-step1', name: 'موبایل اصلی', kind: 'input', test: '09-customers#customer-create-wizard' },
  { screen: 'customers:create-step1', name: 'شناسه عددی تلگرام مشتری', kind: 'input', test: '09-customers#customer-create-wizard' },
  { screen: 'customers:create-step1', name: 'نام کاربری تلگرام (اختیاری)', kind: 'input', test: '09-customers#customer-create-wizard' },
  { screen: 'customers:create-step1', name: 'مرحله قبل', kind: 'button', test: '09-customers#customer-create-wizard' },
  { screen: 'customers:create-step1', name: 'مرحله بعد', kind: 'submit', test: '09-customers#customer-create-wizard' },

  // Wizard steps 2 and 3: optional group and representatives (navigation only)
  { screen: 'customers:create-step2', name: 'مرحله قبل', kind: 'button', test: '09-customers#customer-create-wizard' },
  { screen: 'customers:create-step2', name: 'مرحله بعد', kind: 'submit', test: '09-customers#customer-create-wizard' },
  { screen: 'customers:create-step2', name: 'ذخیره پروفایل بدون تلگرام', kind: 'button', test: '09-customers#customer-create-wizard' },
  { screen: 'customers:create-step3', name: 'مرحله قبل', kind: 'button', test: '09-customers#customer-create-wizard' },
  { screen: 'customers:create-step3', name: 'مرحله بعد', kind: 'submit', test: '09-customers#customer-create-wizard' },
  { screen: 'customers:create-step3', name: 'ذخیره پروفایل بدون تلگرام', kind: 'button', test: '09-customers#customer-create-wizard' },

  // Wizard step 4: review and save
  { screen: 'customers:create-step4', name: 'مرحله قبل', kind: 'button', test: '09-customers#customer-create-wizard' },
  { screen: 'customers:create-step4', name: 'ذخیره پروفایل', kind: 'submit', test: '09-customers#customer-create-wizard' },

  // Customer edit form
  { screen: 'customers:edit', name: 'کد کیمیا', kind: 'input', test: '09-customers#customer-edit-and-status' },
  { screen: 'customers:edit', name: 'نوع مشتری', kind: 'select', test: '09-customers#customer-edit-and-status' },
  { screen: 'customers:edit', name: 'نام', kind: 'input', test: '09-customers#customer-edit-and-status' },
  { screen: 'customers:edit', name: 'نام خانوادگی', kind: 'input', test: '09-customers#customer-edit-and-status' },
  { screen: 'customers:edit', name: 'نام نمایشی', kind: 'input', test: '09-customers#customer-edit-and-status' },
  { screen: 'customers:edit', name: 'موبایل اصلی', kind: 'input', test: '09-customers#customer-edit-and-status' },
  { screen: 'customers:edit', name: 'شناسه عددی تلگرام مشتری', kind: 'input', test: '09-customers#customer-edit-and-status' },
  { screen: 'customers:edit', name: 'نام کاربری تلگرام (اختیاری)', kind: 'input', test: '09-customers#customer-edit-and-status' },
  { screen: 'customers:edit', name: 'انتخاب از اعضای گروه‌های متصل', kind: 'select', test: '09-customers#customer-edit-and-status' },
  { screen: 'customers:edit', name: 'ذخیره پروفایل', kind: 'submit', test: '09-customers#customer-edit-and-status' },

  // Customer detail tabs
  { screen: 'customers:detail-tabs', name: 'اطلاعات مشتری', kind: 'tab', test: '09-customers#customer-edit-and-status' },
  { screen: 'customers:detail-tabs', name: 'گروه‌های تلگرام', kind: 'tab', test: '09-customers#customer-groups-tab' },
  { screen: 'customers:detail-tabs', name: 'نمایندگان مجاز', kind: 'tab', test: '09-customers#customer-representatives-tab' },
  { screen: 'customers:detail-tabs', name: 'مانده حساب', kind: 'tab', test: '09-customers#customer-edit-and-status' },
  { screen: 'customers:detail-tabs', name: 'تاریخچه عملیات', kind: 'tab', test: '09-customers#customer-history-tab' },
  { screen: 'customers:detail-tabs', name: 'سوابق تغییرات', kind: 'tab', test: '09-customers#customer-history-tab' },
  { screen: 'customers:detail-tabs', name: 'تراکنش‌ها', kind: 'tab', test: '09-customers#customer-dossier-tabs' },
  { screen: 'customers:detail-tabs', name: 'بایگانی رسید', kind: 'tab', test: '09-customers#customer-dossier-tabs' },
  { screen: 'customers:detail-tabs', name: 'مغایرت‌ها', kind: 'tab', test: '09-customers#customer-dossier-tabs' },
  { screen: 'customers:detail-tabs', name: 'تحویل خلاصه', kind: 'tab', test: '09-customers#customer-dossier-tabs' },

  // Customer detail tab 0: profile actions and status change
  { screen: 'customers:detail-tab0', name: 'ویرایش اطلاعات', kind: 'button', test: '09-customers#customer-edit-and-status' },
  { screen: 'customers:detail-tab0', name: 'وضعیت جدید', kind: 'select', test: '09-customers#customer-edit-and-status' },
  { screen: 'customers:detail-tab0', name: 'دلیل', kind: 'input', test: '09-customers#customer-edit-and-status' },
  { screen: 'customers:detail-tab0', name: 'ثبت تغییر وضعیت', kind: 'submit', test: '09-customers#customer-edit-and-status' },

  // Inactive profile shortcut to review items
  { screen: 'customers:detail-inactive', name: 'مشاهده موارد نیازمند بررسی', kind: 'button', test: '09-customers#customer-edit-and-status' },

  // Independent approval dialog
  { screen: 'customers:dialog-approval', name: 'کپی فرمان تأیید', kind: 'button', test: '09-customers#customer-edit-and-status' },
  { screen: 'customers:dialog-approval', name: 'تأیید کردم؛ ادامه عملیات', kind: 'button', test: '09-customers#customer-edit-and-status' },
  { screen: 'customers:dialog-approval', name: 'انصراف', kind: 'button', test: '09-customers#customer-edit-and-status' },

  // Customer groups tab
  { screen: 'customers:tab-groups', name: 'شناسه عددی گروه', kind: 'input', test: '09-customers#customer-groups-tab' },
  { screen: 'customers:tab-groups', name: 'ساخت کد اتصال', kind: 'submit', test: '09-customers#customer-groups-tab' },
  { screen: 'customers:tab-groups', name: 'اتصال گروه جدید', kind: 'button', test: '09-customers#customer-groups-tab' },
  { screen: 'customers:tab-groups', name: 'لغو اتصال', kind: 'button', test: '09-customers#customer-groups-tab' },
  { screen: 'customers:tab-groups-actions', name: 'کپی فرمان', kind: 'button', test: '09-customers#customer-groups-tab' },
  { screen: 'customers:tab-groups-actions', name: 'کپی فرمان شناسایی', kind: 'button', test: '09-customers#customer-groups-tab' },
  { screen: 'customers:tab-groups-actions', name: 'تأیید اتصال گروه', kind: 'button', test: '09-customers#customer-groups-tab' },

  // Customer representatives tab
  { screen: 'customers:tab-reps', name: 'نام کامل', kind: 'input', test: '09-customers#customer-representatives-tab' },
  { screen: 'customers:tab-reps', name: 'موبایل', kind: 'input', test: '09-customers#customer-representatives-tab' },
  { screen: 'customers:tab-reps', name: 'شناسه عددی تلگرام', kind: 'input', test: '09-customers#customer-representatives-tab' },
  { screen: 'customers:tab-reps', name: 'گروه', kind: 'select', test: '09-customers#customer-representatives-tab' },
  { screen: 'customers:tab-reps', name: 'عضو', kind: 'select', test: '09-customers#customer-representatives-tab' },
  { screen: 'customers:tab-reps', name: 'استفاده از این عضو', kind: 'button', test: '09-customers#customer-representatives-tab' },
  { screen: 'customers:tab-reps', name: 'گروه‌های مجاز', kind: 'select', test: '09-customers#customer-representatives-tab' },
  { screen: 'customers:tab-reps', name: 'ثبت نماینده', kind: 'submit', test: '09-customers#customer-representatives-tab' },
  { screen: 'customers:tab-reps', name: 'تأیید دسترسی', kind: 'button', test: '09-customers#customer-representatives-tab' },
  { screen: 'customers:tab-reps', name: 'لغو دسترسی', kind: 'button', test: '09-customers#customer-representatives-tab' },

  // Customer history (operations) tab
  { screen: 'customers:tab-history', name: 'از تاریخ', kind: 'input', test: '09-customers#customer-history-tab' },
  { screen: 'customers:tab-history', name: 'تا تاریخ', kind: 'input', test: '09-customers#customer-history-tab' },
  { screen: 'customers:tab-history', name: 'نوع عملیات', kind: 'select', test: '09-customers#customer-history-tab' },
  { screen: 'customers:tab-history', name: 'وضعیت', kind: 'input', test: '09-customers#customer-history-tab' },
  { screen: 'customers:tab-history', name: 'مشاهده سابقه', kind: 'summary', test: '09-customers#customer-history-tab' },
  { screen: 'customers:tab-history', name: 'خواندن مجدد سابقه منبع', kind: 'button', test: '09-customers#customer-history-tab' },
  { screen: 'customers:tab-history', name: 'قبلی', kind: 'button', test: '09-customers#customer-history-tab' },
  { screen: 'customers:tab-history', name: 'بعدی', kind: 'button', test: '09-customers#customer-history-tab' },

  // Customer audit tab (date filters only)
  { screen: 'customers:tab-audit', name: 'از تاریخ', kind: 'input', test: '09-customers#customer-history-tab' },
  { screen: 'customers:tab-audit', name: 'تا تاریخ', kind: 'input', test: '09-customers#customer-history-tab' },
  { screen: 'customers:tab-audit', name: 'مشاهده سابقه', kind: 'summary', test: '09-customers#customer-history-tab' },
  { screen: 'customers:tab-audit', name: 'خواندن مجدد سابقه منبع', kind: 'button', test: '09-customers#customer-history-tab' },
  { screen: 'customers:tab-audit', name: 'قبلی', kind: 'button', test: '09-customers#customer-history-tab' },
  { screen: 'customers:tab-audit', name: 'بعدی', kind: 'button', test: '09-customers#customer-history-tab' },

  // Source record modal
  { screen: 'customers:dialog-source', name: 'بستن', kind: 'button', test: '09-customers#customer-history-tab' },

  // Partner dossier tabs
  { screen: 'customers:dossier', name: 'شناسهٔ کانال', kind: 'input', test: '09-customers#customer-dossier-tabs' },
  { screen: 'customers:dossier', name: 'وضعیت سابقه', kind: 'select', test: '09-customers#customer-dossier-tabs' },
  { screen: 'customers:dossier', name: 'از تاریخ', kind: 'input', test: '09-customers#customer-dossier-tabs' },
  { screen: 'customers:dossier', name: 'تا تاریخ', kind: 'input', test: '09-customers#customer-dossier-tabs' },
  { screen: 'customers:dossier', name: 'تازه‌سازی پرونده', kind: 'button', test: '09-customers#customer-dossier-tabs' },
  { screen: 'customers:dossier', name: 'خروجی XLSX', kind: 'button', test: '09-customers#customer-dossier-tabs' },
  { screen: 'customers:dossier', name: 'خروجی CSV', kind: 'button', test: '09-customers#customer-dossier-tabs' },
  { screen: 'customers:dossier', name: 'خروجی JSON', kind: 'button', test: '09-customers#customer-dossier-tabs' },
  { screen: 'customers:dossier', name: 'مدرک پرداخت', kind: 'button', test: '09-customers#customer-dossier-tabs' },
  { screen: 'customers:dossier', name: 'سابقهٔ تحویل', kind: 'button', test: '09-customers#customer-dossier-tabs' },
  { screen: 'customers:dossier', name: 'دریافت اصل مدرک', kind: 'button', test: '09-customers#customer-dossier-tabs' },
  { screen: 'customers:dossier', name: 'قبلی', kind: 'button', test: '09-customers#customer-dossier-tabs' },
  { screen: 'customers:dossier', name: 'بعدی', kind: 'button', test: '09-customers#customer-dossier-tabs' },
  { screen: 'customers:dossier-linked', name: 'بستن سابقهٔ مرتبط', kind: 'button', test: '09-customers#customer-dossier-tabs' },

  // Groups tab: per-customer link, membership, customer sender and revoke forms
  { screen: 'panel:owner:groups', name: 'شناسه عددی تلگرام', kind: 'input', test: '08-groups#groups-sender-and-bindings' },
  { screen: 'panel:owner:groups', name: 'انتخاب از اعضای گروه', kind: 'select', test: '08-groups#groups-member-panel' },
  { screen: 'panel:owner:groups', name: 'انتخاب عضو برای دسترسی فرستنده', kind: 'select', test: '08-groups#groups-member-panel' },
  { screen: 'panel:owner:groups', name: 'به‌روزرسانی فهرست مدیران', kind: 'button', test: '08-groups#groups-member-panel' },
  { screen: 'panel:owner:groups', name: 'ساخت کد عضویت (/member)', kind: 'button', test: '08-groups#groups-member-panel' },
  { screen: 'panel:owner:groups', name: 'نقش گروه', kind: 'select', test: '08-groups#groups-sender-and-bindings' },
  { screen: 'panel:owner:groups', name: 'ثبت عضویت', kind: 'submit', test: '08-groups#groups-sender-and-bindings' },
  { screen: 'panel:owner:groups', name: 'شناسهٔ فرستندهٔ مشتری', kind: 'input', test: '08-groups#groups-sender-and-bindings' },
  { screen: 'panel:owner:groups', name: 'دسترسی پیام مشتری', kind: 'select', test: '08-groups#groups-sender-and-bindings' },
  { screen: 'panel:owner:groups', name: 'ثبت دسترسی فرستنده', kind: 'submit', test: '08-groups#groups-sender-and-bindings' },
  { screen: 'panel:owner:groups', name: 'لغو اتصال', kind: 'button', test: '08-groups#groups-link-and-revoke' },
  { screen: 'panel:owner:groups', name: 'شناسه عددی گروه', kind: 'input', test: '08-groups#groups-link-and-revoke' },
  { screen: 'panel:owner:groups', name: 'ساخت کد اتصال', kind: 'submit', test: '08-groups#groups-link-and-revoke' },

  // C11U3 (S-14): groups & customer association (fixture inventory in 08-groups)
  { screen: 'panel:owner:groups', name: "اعضای گروه و دسترسی", kind: 'button', test: '08-groups#groups-s14-inventory-bind-conflict' },
  { screen: 'panel:owner:groups', name: "قطع اتصال", kind: 'button', test: '08-groups#groups-s14-inventory-bind-conflict' },
  { screen: 'panel:owner:groups', name: "کپی", kind: 'button', test: '08-groups#groups-s14-inventory-bind-conflict' },
  { screen: 'panel:owner:groups', name: "جستجوی مشتری", kind: 'input', test: '08-groups#groups-s14-inventory-bind-conflict' },
  { screen: 'panel:owner:groups', name: "مشتری", kind: 'select', test: '08-groups#groups-s14-inventory-bind-conflict' },
  { screen: 'panel:owner:groups', name: "اتصال به مشتری", kind: 'button', test: '08-groups#groups-s14-inventory-bind-conflict' },
  { screen: 'panel:owner:groups', name: "گروهی که متصل می‌ماند", kind: 'select', test: '08-groups#groups-s14-inventory-bind-conflict' },
  { screen: 'panel:owner:groups', name: "رفع تعارض با تأیید مستقل", kind: 'button', test: '08-groups#groups-s14-inventory-bind-conflict' },
  { screen: 'panel:owner:groups', name: "تأیید اتصال", kind: 'button', test: '08-groups#groups-s14-inventory-bind-conflict' },

  // C10U member panel states (rich observed-member fixture in 08-groups)
  { screen: 'panel:owner:groups-members', name: 'جستجوی نام یا @نام‌کاربری', kind: 'input', test: '08-groups#groups-member-panel' },
  { screen: 'panel:owner:groups-members', name: 'وضعیت', kind: 'select', test: '08-groups#groups-member-panel' },
  { screen: 'panel:owner:groups-members', name: 'اعمال فیلتر', kind: 'submit', test: '08-groups#groups-member-panel' },
  { screen: 'panel:owner:groups-members', name: 'کپی', kind: 'button', test: '08-groups#groups-member-panel' },
  { screen: 'panel:owner:groups-members', name: /^تعیین نقش /, kind: 'select', test: '08-groups#groups-member-panel' },
  { screen: 'panel:owner:groups-members', name: 'ثبت نقش', kind: 'button', test: '08-groups#groups-member-panel' },
  { screen: 'panel:owner:groups-members', name: 'اتصال به مشتری…', kind: 'button', test: '08-groups#groups-member-panel' },
  { screen: 'panel:owner:groups-members', name: 'ثبت به‌عنوان نماینده', kind: 'button', test: '08-groups#groups-member-panel' },
  // C11U4 (S-15): member identity classification row actions rendered for every non-bot member row
  { screen: 'panel:owner:groups-members', name: 'نمایش سه سطح دسترسی', kind: 'button', test: '08-groups#groups-member-panel' },
  { screen: 'panel:owner:groups-members', name: 'ایجاد/اتصال حساب پنل', kind: 'button', test: '08-groups#groups-member-panel' },
  { screen: 'panel:owner:groups-members', name: 'کپی فرمان', kind: 'button', test: '08-groups#groups-member-panel' },
  { screen: 'dialog:member-customer-link', name: 'جستجوی مشتری', kind: 'input', test: '08-groups#groups-member-panel' },
  { screen: 'dialog:member-customer-link', name: 'مشتری', kind: 'select', test: '08-groups#groups-member-panel' },
  { screen: 'dialog:member-customer-link', name: 'اتصال', kind: 'button', test: '08-groups#groups-member-panel' },
  { screen: 'dialog:member-customer-link', name: 'انصراف', kind: 'button', test: '08-groups#groups-member-panel' },
  { screen: 'dialog:member-representative', name: 'نام کامل', kind: 'input', test: '08-groups#groups-member-panel' },
  { screen: 'dialog:member-representative', name: 'موبایل', kind: 'input', test: '08-groups#groups-member-panel' },
  { screen: 'dialog:member-representative', name: 'ثبت نماینده', kind: 'button', test: '08-groups#groups-member-panel' },
  { screen: 'dialog:member-representative', name: 'انصراف', kind: 'button', test: '08-groups#groups-member-panel' },
  { screen: 'dialog:notifications', name: 'علامت‌گذاری بررسی‌شده', kind: 'button', test: '08-groups#groups-operator-notifications' },
  { screen: 'dialog:notifications', name: 'بستن اعلان‌ها', kind: 'button', test: '08-groups#groups-operator-notifications' },

  // Owner dashboard tab: policy command form and metric pagination extras
  { screen: 'panel:owner:dashboard', name: 'ساختار فرمان متنی و صوتی', kind: 'summary', test: '10-manager-dashboard#dashboard-period-drilldown' },
  { screen: 'panel:owner:dashboard', name: 'متن فرمان', kind: 'textarea', test: '10-manager-dashboard#dashboard-period-drilldown' },
  { screen: 'panel:owner:dashboard', name: 'فایل صوتی', kind: 'file', test: '10-manager-dashboard#dashboard-period-drilldown' },
  { screen: 'panel:owner:dashboard', name: 'پیش‌نمایش فرمان', kind: 'submit', test: '10-manager-dashboard#dashboard-period-drilldown' },
  { screen: 'dashboard:policy-preview', name: 'خواندن صوت با متن‌خوان محلی', kind: 'button', test: '10-manager-dashboard#policy-preview-confirm' },
  { screen: 'dashboard:policy-preview', name: 'تأیید مستقل و ثبت سیاست', kind: 'button', test: '10-manager-dashboard#policy-preview-confirm' },
  { screen: 'dashboard:metric-p1', name: 'صفحهٔ بعد', kind: 'button', test: '10-manager-dashboard#dashboard-period-drilldown' },
  { screen: 'dashboard:metric-p2', name: 'صفحهٔ قبل', kind: 'button', test: '10-manager-dashboard#dashboard-period-drilldown' },

  // Manager branch (no rail/ribbon; dashboard + settlement screens)
  { screen: 'manager-shell', name: 'خروج از حساب', kind: 'button', test: '54-login-role#logout-all-roles' },
  { screen: 'manager-shell', name: 'تغییر روشنایی', kind: 'button', test: '10-manager-dashboard#manager-branch-shell-and-dashboard' },

  // Dashboard core controls (rendered for owner tab and manager branch)
  { screen: 'dashboard:core', name: 'کد مشتری', kind: 'select', test: '10-manager-dashboard#dashboard-period-drilldown' },
  { screen: 'dashboard:core', name: 'از تاریخ تهران', kind: 'input', test: '10-manager-dashboard#dashboard-period-drilldown' },
  { screen: 'dashboard:core', name: 'تا تاریخ تهران', kind: 'input', test: '10-manager-dashboard#dashboard-period-drilldown' },
  { screen: 'dashboard:core', name: 'اعمال بازه', kind: 'submit', test: '10-manager-dashboard#dashboard-period-drilldown' },
  { screen: 'dashboard:core', name: 'دستورهای باز', kind: 'button', test: '10-manager-dashboard#dashboard-period-drilldown' },
  { screen: 'dashboard:core', name: 'پرداخت‌های گردش', kind: 'button', test: '10-manager-dashboard#dashboard-period-drilldown' },
  { screen: 'dashboard:core', name: 'فیش‌های مشکوک به تکراری', kind: 'button', test: '10-manager-dashboard#dashboard-gap-metrics-and-daily-report' },
  { screen: 'dashboard:core', name: 'مازاد پرداخت', kind: 'button', test: '10-manager-dashboard#dashboard-gap-metrics-and-daily-report' },
  { screen: 'dashboard:core', name: 'بدهی سررسیدگذشته', kind: 'button', test: '10-manager-dashboard#dashboard-gap-metrics-and-daily-report' },
  { screen: 'dashboard:core', name: /^تکمیل جزئی · /, kind: 'button', test: '10-manager-dashboard#dashboard-period-drilldown' },
  { screen: 'dashboard:core', name: /^لغوشده‌ها · /, kind: 'button', test: '10-manager-dashboard#dashboard-period-drilldown' },
  { screen: 'dashboard:core', name: /^زمان نامشخص · /, kind: 'button', test: '10-manager-dashboard#dashboard-period-drilldown' },
  { screen: 'dashboard:core', name: /^خارج از مهلت · /, kind: 'button', test: '10-manager-dashboard#dashboard-period-drilldown' },
  { screen: 'dashboard:core', name: /^استثناهای باز · /, kind: 'button', test: '10-manager-dashboard#dashboard-period-drilldown' },
  { screen: 'dashboard:core', name: /^عدم واریز در بررسی · /, kind: 'button', test: '10-manager-dashboard#dashboard-period-drilldown' },
  { screen: 'dashboard:core', name: /^جفت‌های ناتمام · /, kind: 'button', test: '10-manager-dashboard#dashboard-period-drilldown' },
  { screen: 'dashboard:core', name: /^تحویل خلاصه · /, kind: 'button', test: '10-manager-dashboard#dashboard-period-drilldown' },
  { screen: 'dashboard:core', name: /^اقدام‌های بررسی اپراتور · /, kind: 'button', test: '10-manager-dashboard#dashboard-period-drilldown' },

  // Settlement day: shared timing-case controls (owner tab and manager branch)
  { screen: 'panel:any:settlement', name: 'گردش پرونده', kind: 'summary', test: '07-settlement-timing#timing-case-workflow' },
  { screen: 'panel:any:settlement', name: 'مدرک مصنوعی', kind: 'summary', test: '07-settlement-timing#close-day-validation-and-submit' },
  { screen: 'panel:any:settlement', name: 'مسئول پرونده', kind: 'select', test: '07-settlement-timing#timing-case-workflow' },
  { screen: 'panel:any:settlement', name: 'دلیل واگذاری', kind: 'input', test: '07-settlement-timing#timing-case-workflow' },
  { screen: 'panel:any:settlement', name: 'واگذاری پرونده', kind: 'submit', test: '07-settlement-timing#timing-case-workflow' },
  { screen: 'panel:any:settlement', name: 'مدرک درخواستی و دلیل', kind: 'input', test: '07-settlement-timing#timing-case-workflow' },
  { screen: 'panel:any:settlement', name: 'ثبت درخواست مدرک', kind: 'submit', test: '07-settlement-timing#timing-case-workflow' },
  { screen: 'panel:any:settlement', name: 'نوع تصمیم', kind: 'select', test: '07-settlement-timing#timing-case-workflow' },
  { screen: 'panel:any:settlement', name: 'دلیل تصمیم مدیر', kind: 'input', test: '07-settlement-timing#timing-case-workflow' },
  { screen: 'panel:any:settlement', name: 'ثبت تصمیم مدیر', kind: 'submit', test: '07-settlement-timing#timing-case-workflow' },
  { screen: 'panel:any:settlement', name: 'دلیل بازگشت برای بررسی مدرک', kind: 'input', test: '07-settlement-timing#timing-case-workflow' },
  { screen: 'panel:any:settlement', name: 'بازگشت برای بررسی مدرک', kind: 'submit', test: '07-settlement-timing#timing-case-workflow' },
  { screen: 'panel:any:settlement', name: 'مدرک اقدام', kind: 'input', test: '07-settlement-timing#timing-case-workflow' },
  { screen: 'panel:any:settlement', name: 'مرجع نهایی اقدام', kind: 'input', test: '07-settlement-timing#timing-case-workflow' },
  { screen: 'panel:any:settlement', name: 'دلیل بستن پرونده', kind: 'input', test: '07-settlement-timing#timing-case-workflow' },
  { screen: 'panel:any:settlement', name: 'بستن پرونده', kind: 'submit', test: '07-settlement-timing#timing-case-workflow' },
  { screen: 'panel:any:settlement', name: 'دفتر مازاد پس از بستن روز', kind: 'summary', test: '07-settlement-timing#close-day-validation-and-submit' },
  { screen: 'panel:any:settlement', name: /بسته‌شده در/, kind: 'summary', test: '07-settlement-timing#close-day-validation-and-submit' },

  // Manager branch settlement: decision and evidence-return controls
  { screen: 'panel:manager:settlement', name: 'گردش پرونده', kind: 'summary', test: '07-settlement-timing#timing-case-workflow' },
  { screen: 'panel:manager:settlement', name: 'مدرک مصنوعی', kind: 'summary', test: '07-settlement-timing#timing-case-workflow' },
  { screen: 'panel:manager:settlement', name: 'نوع تصمیم', kind: 'select', test: '07-settlement-timing#timing-case-workflow' },
  { screen: 'panel:manager:settlement', name: 'دلیل تصمیم مدیر', kind: 'input', test: '07-settlement-timing#timing-case-workflow' },
  { screen: 'panel:manager:settlement', name: 'ثبت تصمیم مدیر', kind: 'submit', test: '07-settlement-timing#timing-case-workflow' },
  { screen: 'panel:manager:settlement', name: 'دلیل بازگشت برای بررسی مدرک', kind: 'input', test: '07-settlement-timing#timing-case-workflow' },
  { screen: 'panel:manager:settlement', name: 'بازگشت برای بررسی مدرک', kind: 'submit', test: '07-settlement-timing#timing-case-workflow' },

  // Owner settlement tab adds the close-day form and evidence buttons
  { screen: 'panel:owner:settlement', name: 'روز تسویهٔ تهران', kind: 'input', test: '07-settlement-timing#close-day-validation-and-submit' },
  { screen: 'panel:owner:settlement', name: 'ارجاع یا دلیل بستن', kind: 'input', test: '07-settlement-timing#close-day-validation-and-submit' },
  { screen: 'panel:owner:settlement', name: 'بستن روز', kind: 'submit', test: '07-settlement-timing#close-day-validation-and-submit' },
  { screen: 'panel:owner:settlement', name: /^فیش [۰-۹]+$/, kind: 'button', test: '07-settlement-timing#close-day-validation-and-submit' },

  // Review queue list, filters and shared detail controls
  { screen: 'panel:owner:reviews', name: 'شناسهٔ گروه', kind: 'input', test: '06-reviews#review-list-filters-and-match' },
  { screen: 'panel:owner:reviews', name: 'بانک', kind: 'input', test: '06-reviews#review-list-filters-and-match' },
  { screen: 'panel:owner:reviews', name: 'مبلغ، ریال', kind: 'input', test: '06-reviews#review-list-filters-and-match' },
  { screen: 'panel:owner:reviews', name: 'تاریخ بانک', kind: 'input', test: '06-reviews#review-list-filters-and-match' },
  { screen: 'panel:owner:reviews', name: 'علت یا وضعیت', kind: 'select', test: '06-reviews#review-list-filters-and-match' },
  { screen: 'panel:owner:reviews', name: 'شناسهٔ مسئول یا بدون مسئول', kind: 'input', test: '06-reviews#review-list-filters-and-match' },
  { screen: 'panel:owner:reviews', name: 'پالایش صف', kind: 'submit', test: '06-reviews#review-list-filters-and-match' },
  { screen: 'panel:owner:reviews', name: 'بارخوانی همه', kind: 'button', test: '06-reviews#review-list-filters-and-match' },
  { screen: 'panel:owner:reviews', name: /^فیش [۰-۹]+$/, kind: 'button', test: '06-reviews#claim-edit-confirm-workflow' },

  // Review detail with match, postings, split, edit and workflow forms
  { screen: 'panel:owner:reviews-edit', name: 'دریافت اصل پیوست', kind: 'button', test: '06-reviews#review-list-filters-and-match' },
  { screen: 'panel:owner:reviews-edit', name: 'مقایسهٔ تصویر فیش‌ها', kind: 'button', test: '06-reviews#review-list-filters-and-match' },
  { screen: 'panel:owner:reviews-edit', name: 'نسخهٔ خوانش', kind: 'select', test: '06-reviews#review-list-filters-and-match' },
  { screen: 'panel:owner:reviews-edit', name: 'ناحیهٔ ۱ · شواهد نامطمئن', kind: 'summary', test: '06-reviews#review-list-filters-and-match' },
  { screen: 'panel:owner:reviews-edit', name: 'مستند عدم واریز', kind: 'input', test: '06-reviews#split-review-approve-and-report' },
  { screen: 'panel:owner:reviews-edit', name: 'دلیل گزارش عدم واریز', kind: 'input', test: '06-reviews#split-review-approve-and-report' },
  { screen: 'panel:owner:reviews-edit', name: 'ثبت گزارش عدم واریز', kind: 'submit', test: '06-reviews#split-review-approve-and-report' },
  { screen: 'panel:owner:reviews-edit', name: 'بخش عادی (ریال)', kind: 'input', test: '06-reviews#split-review-approve-and-report' },
  { screen: 'panel:owner:reviews-edit', name: 'بخش مازاد (ریال)', kind: 'input', test: '06-reviews#split-review-approve-and-report' },
  { screen: 'panel:owner:reviews-edit', name: 'دلیل پیشنهاد تقسیم', kind: 'input', test: '06-reviews#split-review-approve-and-report' },
  { screen: 'panel:owner:reviews-edit', name: 'ثبت پیشنهاد تقسیم', kind: 'submit', test: '06-reviews#split-review-approve-and-report' },
  { screen: 'panel:owner:reviews-edit', name: 'دلیل تأیید تقسیم', kind: 'input', test: '06-reviews#split-review-approve-and-report' },
  { screen: 'panel:owner:reviews-edit', name: 'تأیید تقسیم', kind: 'submit', test: '06-reviews#split-review-approve-and-report' },
  { screen: 'panel:owner:reviews-edit', name: 'فیلد', kind: 'select', test: '06-reviews#claim-edit-confirm-workflow' },
  { screen: 'panel:owner:reviews-edit', name: 'مقدار', kind: 'input', test: '06-reviews#claim-edit-confirm-workflow' },
  { screen: 'panel:owner:reviews-edit', name: 'برچسب اصل شناسه', kind: 'input', test: '06-reviews#claim-edit-confirm-workflow' },
  { screen: 'panel:owner:reviews-edit', name: 'منبع مدرک', kind: 'input', test: '06-reviews#claim-edit-confirm-workflow' },
  { screen: 'panel:owner:reviews-edit', name: 'دلیل اصلاح', kind: 'input', test: '06-reviews#claim-edit-confirm-workflow' },
  { screen: 'panel:owner:reviews-edit', name: 'ذخیره اصلاح', kind: 'submit', test: '06-reviews#claim-edit-confirm-workflow' },
  { screen: 'panel:owner:reviews-edit', name: 'مدرک تأیید نام', kind: 'input', test: '06-reviews#claim-edit-confirm-workflow' },
  { screen: 'panel:owner:reviews-edit', name: 'دلیل تأیید نام', kind: 'input', test: '06-reviews#claim-edit-confirm-workflow' },
  { screen: 'panel:owner:reviews-edit', name: 'تأیید صریح نام واریزکننده', kind: 'submit', test: '06-reviews#claim-edit-confirm-workflow' },
  { screen: 'panel:owner:reviews-edit', name: 'مرجع جایگزین برای همین فیش', kind: 'summary', test: '06-reviews#claim-edit-confirm-workflow' },
  { screen: 'panel:owner:reviews-edit', name: 'برچسب اصل', kind: 'select', test: '06-reviews#claim-edit-confirm-workflow' },
  { screen: 'panel:owner:reviews-edit', name: 'مقدار کامل', kind: 'input', test: '06-reviews#claim-edit-confirm-workflow' },
  { screen: 'panel:owner:reviews-edit', name: 'مدرک مرجع', kind: 'input', test: '06-reviews#claim-edit-confirm-workflow' },
  { screen: 'panel:owner:reviews-edit', name: 'دلیل استثنا', kind: 'input', test: '06-reviews#claim-edit-confirm-workflow' },
  { screen: 'panel:owner:reviews-edit', name: 'مرجع کامل است و فرم نگاشت مصوب ندارد', kind: 'checkbox', test: '06-reviews#claim-edit-confirm-workflow' },
  { screen: 'panel:owner:reviews-edit', name: 'تأیید مرجع جایگزین', kind: 'submit', test: '06-reviews#claim-edit-confirm-workflow' },
  { screen: 'panel:owner:reviews-edit', name: 'دستور مرتبط', kind: 'select', test: '06-reviews#review-list-filters-and-match' },
  { screen: 'panel:owner:reviews-edit', name: 'دلیل اجرای دوباره کنترل‌ها', kind: 'input', test: '06-reviews#review-list-filters-and-match' },
  { screen: 'panel:owner:reviews-edit', name: 'ثبت بررسی و اجرای مجدد کنترل‌ها', kind: 'submit', test: '06-reviews#review-list-filters-and-match' },
  { screen: 'panel:owner:reviews-edit', name: 'پیگیری و واگذاری', kind: 'summary', test: '06-reviews#claim-edit-confirm-workflow' },
  { screen: 'panel:owner:reviews-edit', name: 'اقدام', kind: 'select', test: '06-reviews#claim-edit-confirm-workflow' },
  { screen: 'panel:owner:reviews-edit', name: 'مسئول بعدی', kind: 'select', test: '06-reviews#claim-edit-confirm-workflow' },
  { screen: 'panel:owner:reviews-edit', name: 'موعد پیگیری (تهران)', kind: 'input', test: '06-reviews#claim-edit-confirm-workflow' },
  { screen: 'panel:owner:reviews-edit', name: 'دلیل اقدام', kind: 'input', test: '06-reviews#claim-edit-confirm-workflow' },
  { screen: 'panel:owner:reviews-edit', name: 'ثبت اقدام', kind: 'submit', test: '06-reviews#claim-edit-confirm-workflow' },
  { screen: 'panel:owner:reviews-edit', name: 'سابقهٔ بررسی و واگذاری', kind: 'summary', test: '06-reviews#claim-edit-confirm-workflow' },

  // Review detail for an unclaimed item
  { screen: 'panel:owner:reviews-claim', name: 'دریافت اصل پیوست', kind: 'button', test: '06-reviews#claim-edit-confirm-workflow' },
  { screen: 'panel:owner:reviews-claim', name: 'نمایش تصویر برش', kind: 'button', test: '06-reviews#claim-edit-confirm-workflow' },
  { screen: 'panel:owner:reviews-claim', name: 'برداشت فیش', kind: 'submit', test: '06-reviews#claim-edit-confirm-workflow' },

  // Orders tab (dispatch, cancellation request/release, cancellation notices)
  { screen: 'panel:owner:orders', name: 'درخواست لغو', kind: 'summary', test: '05-orders#orders-dispatch-and-guards' },
  { screen: 'panel:owner:orders', name: 'دلیل لغو', kind: 'input', test: '05-orders#order-cancellation-flow' },
  { screen: 'panel:owner:orders', name: 'ثبت درخواست لغو', kind: 'submit', test: '05-orders#order-cancellation-flow' },
  { screen: 'panel:owner:orders', name: 'تأیید آزادسازی رزرو', kind: 'summary', test: '05-orders#orders-dispatch-and-guards' },
  { screen: 'panel:owner:orders', name: 'ارجاع مدرک بررسی', kind: 'input', test: '05-orders#order-cancellation-flow' },
  { screen: 'panel:owner:orders', name: 'نبود پرداخت انجام‌شده یا در جریان را بررسی کردم', kind: 'checkbox', test: '05-orders#order-cancellation-flow' },
  { screen: 'panel:owner:orders', name: 'تأیید لغو و آزادسازی', kind: 'submit', test: '05-orders#order-cancellation-flow' },
  { screen: 'panel:owner:orders', name: 'قرار دادن در صف', kind: 'button', test: '05-orders#orders-dispatch-and-guards' },
  { screen: 'panel:owner:orders', name: 'انتشار در اپ آزمایشی', kind: 'button', test: '05-orders#orders-dispatch-and-guards' },
  { screen: 'shell:owner', name: 'دستورهای پرداخت', kind: 'button', test: '02-shell-navigation#navigate-all-tabs' },

  // Receive-requests tab (all statuses + approved allocation proposal)
  { screen: 'panel:owner:requests', name: 'منشأ فیلدهای درخواست', kind: 'summary', test: '04-requests-allocation#requests-statuses-notifications-and-source' },
  { screen: 'panel:owner:requests', name: 'دیدن پیام منبع', kind: 'button', test: '04-requests-allocation#requests-statuses-notifications-and-source' },
  { screen: 'panel:owner:requests', name: 'پیشنهاد و رزرو سهم‌ها', kind: 'summary', test: '04-requests-allocation#allocation-proposal-reserve' },
  { screen: 'panel:owner:requests', name: 'محاسبهٔ پیشنهاد', kind: 'button', test: '04-requests-allocation#allocation-proposal-reserve' },
  { screen: 'panel:owner:requests', name: 'ثبت رزرو', kind: 'button', test: '04-requests-allocation#allocation-proposal-reserve' },
  { screen: 'panel:owner:requests', name: 'نسخه‌های حساب', kind: 'summary', test: '04-requests-allocation#requests-statuses-notifications-and-source' },
  { screen: 'panel:owner:requests', name: 'سابقهٔ مبلغ و محدودیت‌ها', kind: 'summary', test: '04-requests-allocation#requests-statuses-notifications-and-source' },
  { screen: 'panel:owner:requests', name: 'افزایش، ریال', kind: 'input', test: '04-requests-allocation#receive-request-actions' },
  { screen: 'panel:owner:requests', name: 'منشأ افزایش', kind: 'input', test: '04-requests-allocation#receive-request-actions' },
  { screen: 'panel:owner:requests', name: 'ثبت افزایش', kind: 'submit', test: '04-requests-allocation#receive-request-actions' },
  { screen: 'panel:owner:requests', name: 'تغییر مقصد حساب', kind: 'summary', test: '04-requests-allocation#receive-request-actions' },
  { screen: 'panel:owner:requests', name: 'نوع شناسه', kind: 'select', test: '04-requests-allocation#receive-request-actions' },
  { screen: 'panel:owner:requests', name: 'شناسهٔ مقصد', kind: 'input', test: '04-requests-allocation#receive-request-actions' },
  { screen: 'panel:owner:requests', name: 'منشأ شناسه', kind: 'input', test: '04-requests-allocation#receive-request-actions' },
  { screen: 'panel:owner:requests', name: 'نام صاحب حساب', kind: 'input', test: '04-requests-allocation#receive-request-actions' },
  { screen: 'panel:owner:requests', name: 'منشأ نام صاحب حساب', kind: 'input', test: '04-requests-allocation#receive-request-actions' },
  { screen: 'panel:owner:requests', name: 'بانک در مدرک معرفی', kind: 'input', test: '04-requests-allocation#receive-request-actions' },
  { screen: 'panel:owner:requests', name: 'ذخیرهٔ نسخهٔ تازه', kind: 'submit', test: '04-requests-allocation#receive-request-actions' },
  { screen: 'panel:owner:requests', name: 'تأیید مستقل حساب', kind: 'summary', test: '04-requests-allocation#receive-request-actions' },
  { screen: 'panel:owner:requests', name: 'شناسه در مدرک بانک', kind: 'input', test: '04-requests-allocation#receive-request-actions' },
  { screen: 'panel:owner:requests', name: 'صاحب حساب در مدرک بانک', kind: 'input', test: '04-requests-allocation#receive-request-actions' },
  { screen: 'panel:owner:requests', name: 'ارجاع مدرک بانک', kind: 'input', test: '04-requests-allocation#receive-request-actions' },
  { screen: 'panel:owner:requests', name: 'ثبت تأیید مستقل', kind: 'submit', test: '04-requests-allocation#receive-request-actions' },
  { screen: 'panel:owner:requests', name: 'لغو و توقف ارسال', kind: 'summary', test: '04-requests-allocation#receive-request-actions' },
  { screen: 'panel:owner:requests', name: 'دلیل لغو', kind: 'input', test: '04-requests-allocation#receive-request-actions' },
  { screen: 'panel:owner:requests', name: 'لغو درخواست', kind: 'submit', test: '04-requests-allocation#receive-request-actions' },

  // AUTH-06 — S-16 panel-account management UI (AUTH-04 backend; in-panel independent Manager
  // approval; username accounts, credential status, additional non-Owner roles, explicit
  // customer/group scope, one-time temporary-password dialog; Owner row has no credential or
  // additional-role controls). No Telegram-id/access-key/config-source controls.
  { screen: 'panel:owner:staff', name: 'حساب پنل جدید', kind: 'button', test: '55-staff-login-controls#owner-s16-screen-controls-owner-row-no-credential-controls' },
  { screen: 'panel:owner:staff', name: 'ویرایش', kind: 'button', test: '55-staff-login-controls#edit-scope-role-immediate-revocation-stale-409-duplicate-409' },
  { screen: 'panel:owner:staff', name: 'ویرایش نام نمایشی', kind: 'button', test: '55-staff-login-controls#reset-disable-enable-and-owner-negative' },
  { screen: 'panel:owner:staff', name: 'بازنشانی گذرواژه', kind: 'button', test: '55-staff-login-controls#reset-disable-enable-and-owner-negative' },
  { screen: 'panel:owner:staff', name: 'غیرفعال کردن', kind: 'button', test: '55-staff-login-controls#reset-disable-enable-and-owner-negative' },
  { screen: 'panel:owner:staff', name: 'فعال کردن', kind: 'button', test: '55-staff-login-controls#reset-disable-enable-and-owner-negative' },
  { screen: 'panel:owner:staff', name: 'تلاش دوباره', kind: 'button', test: '46-staff-access-keys#e2e-auth06-46-2b-s16-error-state-and-owner-display-edit' },
  { screen: 'dialog:panel-account-create', name: 'نام کاربری', kind: 'input', test: '55-staff-login-controls#owner-s16-screen-controls-owner-row-no-credential-controls' },
  { screen: 'dialog:panel-account-create', name: 'نام نمایشی', kind: 'input', test: '55-staff-login-controls#owner-s16-screen-controls-owner-row-no-credential-controls' },
  { screen: 'dialog:panel-account-create', name: 'نقش اصلی', kind: 'select', test: '55-staff-login-controls#owner-s16-screen-controls-owner-row-no-credential-controls' },
  { screen: 'dialog:panel-account-create', name: 'نقش‌های اضافه (غیر مالک)', kind: 'checkbox', test: '55-staff-login-controls#owner-s16-screen-controls-owner-row-no-credential-controls' },
  { screen: 'dialog:panel-account-create', name: 'دامنهٔ مشتریان (اختیاری)', kind: 'select', test: '55-staff-login-controls#create-account-inpanel-approval-waiting-temp-password-once-scope-additional-roles' },
  { screen: 'dialog:panel-account-create', name: 'دامنهٔ گروه‌ها (اختیاری)', kind: 'select', test: '55-staff-login-controls#create-account-inpanel-approval-waiting-temp-password-once-scope-additional-roles' },
  { screen: 'dialog:panel-account-create', name: 'ایجاد حساب پنل', kind: 'button', test: '55-staff-login-controls#create-account-inpanel-approval-waiting-temp-password-once-scope-additional-roles' },
  { screen: 'dialog:panel-account-create', name: 'انصراف', kind: 'button', test: '55-staff-login-controls#edit-scope-role-immediate-revocation-stale-409-duplicate-409' },
  { screen: 'dialog:panel-account-edit', name: 'نام نمایشی', kind: 'input', test: '55-staff-login-controls#edit-scope-role-immediate-revocation-stale-409-duplicate-409' },
  { screen: 'dialog:panel-account-edit', name: 'نقش اصلی', kind: 'select', test: '55-staff-login-controls#edit-scope-role-immediate-revocation-stale-409-duplicate-409' },
  { screen: 'dialog:panel-account-edit', name: 'نقش‌های اضافه (غیر مالک)', kind: 'checkbox', test: '55-staff-login-controls#edit-scope-role-immediate-revocation-stale-409-duplicate-409' },
  { screen: 'dialog:panel-account-edit', name: 'دامنهٔ مشتریان (اختیاری)', kind: 'select', test: '55-staff-login-controls#edit-scope-role-immediate-revocation-stale-409-duplicate-409' },
  { screen: 'dialog:panel-account-edit', name: 'دامنهٔ گروه‌ها (اختیاری)', kind: 'select', test: '55-staff-login-controls#edit-scope-role-immediate-revocation-stale-409-duplicate-409' },
  { screen: 'dialog:panel-account-edit', name: 'ذخیرهٔ تغییرات', kind: 'button', test: '55-staff-login-controls#edit-scope-role-immediate-revocation-stale-409-duplicate-409' },
  { screen: 'dialog:panel-account-edit', name: 'انصراف', kind: 'button', test: '55-staff-login-controls#edit-scope-role-immediate-revocation-stale-409-duplicate-409' },
  { screen: 'dialog:panel-account-approval', name: 'بررسی و ادامه', kind: 'button', test: '55-staff-login-controls#create-account-inpanel-approval-waiting-temp-password-once-scope-additional-roles' },
  { screen: 'dialog:panel-account-approval', name: 'لغو درخواست', kind: 'button', test: '55-staff-login-controls#reset-disable-enable-and-owner-negative' },
  { screen: 'dialog:panel-account-temp-password', name: 'کپی گذرواژه', kind: 'button', test: '55-staff-login-controls#create-account-inpanel-approval-waiting-temp-password-once-scope-additional-roles' },
  { screen: 'dialog:panel-account-temp-password', name: 'بستن', kind: 'button', test: '55-staff-login-controls#create-account-inpanel-approval-waiting-temp-password-once-scope-additional-roles' },

  // D09U (Q-17 S-12, Q-14) — queue inactivity warning settings/audit (owner rail tab + manager branch)
  { screen: 'panel:owner:authority', name: 'مدت هشدار (دقیقه)', kind: 'input', test: '16-queue-warning#queue-warning-screen-controls' },
  { screen: 'panel:owner:authority', name: 'غیرفعال کردن هشدار', kind: 'checkbox', test: '16-queue-warning#queue-warning-screen-controls' },
  { screen: 'panel:owner:authority', name: 'پیش‌نمایش تغییر', kind: 'button', test: '16-queue-warning#queue-warning-screen-controls' },
  { screen: 'panel:owner:authority', name: 'ثبت با تأیید مستقل', kind: 'button', test: '16-queue-warning#queue-warning-screen-controls' },
  { screen: 'panel:owner:authority', name: 'تازه‌سازی', kind: 'button', test: '16-queue-warning#queue-warning-screen-controls' },
  { screen: 'manager-shell', name: 'مدت هشدار (دقیقه)', kind: 'input', test: '16-queue-warning#queue-warning-manager-branch' },
  { screen: 'manager-shell', name: 'غیرفعال کردن هشدار', kind: 'checkbox', test: '16-queue-warning#queue-warning-manager-branch' },
  { screen: 'manager-shell', name: 'پیش‌نمایش تغییر', kind: 'button', test: '16-queue-warning#queue-warning-manager-branch' },
  { screen: 'manager-shell', name: 'ثبت با تأیید مستقل', kind: 'button', test: '16-queue-warning#queue-warning-manager-branch' },
  { screen: 'manager-shell', name: 'تازه‌سازی', kind: 'button', test: '16-queue-warning#queue-warning-manager-branch' },
  { screen: 'dialog:queue-warning-approval', name: 'کپی فرمان تأیید', kind: 'button', test: '16-queue-warning#queue-warning-screen-controls' },
  { screen: 'dialog:queue-warning-approval', name: 'تأیید کردم؛ ادامه عملیات', kind: 'button', test: '16-queue-warning#queue-warning-screen-controls' },
  { screen: 'dialog:queue-warning-approval', name: 'انصراف', kind: 'button', test: '16-queue-warning#queue-warning-screen-controls' }
];

entries.IGNORES = [];
entries.ROLE_TABS = { owner: OWNER_TABS, operator: OPERATOR_TABS, accountant: ACCOUNTANT_TABS };
entries.RIBBON = {
  owner: RIBBON_LABELS,
  operator: RIBBON_LABELS,
  accountant: ['پیام‌های دریافتی', 'دستورها', 'تسویهٔ ماک']
};
module.exports = entries;
