'use strict';
// Control manifest (plan §4). One entry per rendered interactive control.
// `test` = "<file>#<testName>" that performs the action (checked by run-all coverage in UX-B5).
// Screen ids:
//   login | shell:<role> | panel:<role>:<tab> | panel:...d-substate | manager-shell |
//   customer-app:<section> | dialog:<name>
// Screen ids like `shell:<role>` apply to every panel screen of that role.

const OWNER_TABS = [
  'داشبورد تسویه', 'صف پیام‌ها', 'درخواست‌های حساب', 'صف بررسی فیش', 'بستن روز و موارد زمانی',
  'دستورهای پرداخت', 'اتصال گروه‌ها', 'مدیریت مشتریان', 'سابقه ارسال و دریافت'
];
const OPERATOR_TABS = [
  'داشبورد تسویه', 'صف پیام‌ها', 'درخواست‌های حساب', 'صف بررسی فیش', 'بستن روز و موارد زمانی', 'دستورهای پرداخت'
];
const ACCOUNTANT_TABS = ['داشبورد تسویه', 'صف پیام‌ها', 'دستورهای پرداخت'];
const RIBBON_LABELS = ['پیام‌های دریافتی', 'درخواست‌های تازه', 'دستورها', 'اسناد ماک', 'تسویهٔ ماک'];

function shellEntries(role, tabs, { ribbon = RIBBON_LABELS, offline = false } = {}) {
  const entries = tabs.map(name => ({
    screen: `shell:${role}`, name, kind: 'button', test: '02-shell-navigation#navigate-all-tabs'
  }));
  entries.push(
    { screen: `shell:${role}`, name: 'جمع کردن منو', kind: 'button', test: '02-shell-navigation#rail-collapse-desktop' },
    { screen: `shell:${role}`, name: 'تغییر روشنایی', kind: 'button', test: '02-shell-navigation#theme-toggle-persist' }
  );
  if (offline) {
    entries.push({ screen: `shell:${role}`, name: 'بارگذاری نمونه آفلاین', kind: 'button', test: '03-inbox#offline-sample' });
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
    name: /شروع تازه|دموی گام‌به‌گام|شبیه‌ساز تلگرام|خروج/,
    kind: 'absent',
    note: 'mockup-only affordances must NOT exist in the real panel'
  });
  return entries;
}

const entries = [
  // Login screen
  { screen: 'login', name: 'کلید دسترسی پنل', kind: 'input', test: '01-login-roles#login-correct-key' },
  { screen: 'login', name: 'ورود', kind: 'submit', test: '01-login-roles#login-correct-key' },

  // Shell per role (applies to every panel screen of that role)
  ...shellEntries('owner', OWNER_TABS, { offline: true }),
  ...shellEntries('operator', OPERATOR_TABS),
  ...shellEntries('accountant', ACCOUNTANT_TABS, {
    ribbon: ['پیام‌های دریافتی', 'دستورها', 'تسویهٔ ماک']
  }),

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
  { screen: 'panel:owner:inbox', name: 'بررسی', kind: 'button', test: '03-inbox#open-close-detail' }
];

entries.IGNORES = [];
module.exports = entries;
