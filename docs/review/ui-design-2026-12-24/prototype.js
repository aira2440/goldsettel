/* GoldSettle — Q-17 Clickable Design Prototype (synthetic data only; review artifact, not product code).
   URL params: ?screen=<id>&role=owner|operator|accountant|manager&theme=light|dark&variant=default|form|loading|empty|error|validation|success|confirm|permission|pending&embed=1
   The review toolbar is NOT part of the product. All data below is synthetic. */
(function () {
  'use strict';

  // ---------- synthetic data ----------
  const SYN = {
    customers: [
      { code: '10012', name: 'شرکت زرین‌مهر', type: 'حقوقی', status: 'فعال' },
      { code: '10021', name: 'شرکت آفتاب‌رایان', type: 'حقوقی', status: 'فعال' },
      { code: '10033', name: 'آقای بهرام نادری', type: 'حقیقی', status: 'فعال' }
    ],
    members: [
      { id: '1000201', name: 'مریم احمدی', username: 'maryam_a', status: 'present', role: 'اپراتور', roleValue: 1, sender: false, customer: '—', lastSeen: '۱۴۰۴/۱۰/۲۴ ۱۰:۱۵', source: 'chat_member', joined: '۱۴۰۴/۰۹/۱۲' },
      { id: '1000202', name: 'حسین کریمی', username: 'hkarimi', status: 'present', role: 'بدون نقش', roleValue: '', sender: true, customer: '10012', lastSeen: '۱۴۰۴/۱۰/۲۴ ۰۹:۵۰', source: 'message', joined: '—' },
      { id: '1000203', name: 'زهرا رضایی', username: 'zrezaei', status: 'flagged', role: 'اپراتور', roleValue: 1, sender: false, customer: '—', lastSeen: '۱۴۰۴/۱۰/۲۳ ۱۸:۰۵', source: 'chat_member', joined: '۱۴۰۴/۰۸/۰۲' },
      { id: '1000204', name: 'علی محمدی', username: 'ali_m', status: 'present', role: 'بدون نقش', roleValue: '', sender: false, customer: '—', lastSeen: '۱۴۰۴/۱۰/۲۱ ۱۶:۳۰', source: 'admin', joined: '—' },
      { id: '1000205', name: 'ناشناس گروه', username: '', status: 'unknown', role: 'بدون نقش', roleValue: '', sender: false, customer: '—', lastSeen: '۱۴۰۴/۱۰/۱۰ ۱۲:۰۰', source: 'legacy_grant', joined: '—' }
    ],
    trades: [
      { id: 'T-1001', uuid: '1f0c…9a21', customer: '10012', name: 'شرکت زرین‌مهر', direction: 'CompanySale', kind: 'InsideGanjineh', amountIrr: 20000000000, mozneaIrr: 100000000, unit: 'irr', weight: null, status: 'draft', createdBy: 'مالک (۱۰۰۱)', createdById: '1001', createdAt: '۱۴۰۴/۱۰/۲۴ ۰۹:۱۰', gid: '', source: 'اعلامیهٔ شفاهی تلفنی — ثبت اپراتور' },
      { id: 'T-1002', uuid: '7f3a…c108', customer: '10021', name: 'شرکت آفتاب‌رایان', direction: 'CompanyPurchase', kind: 'OutsideGanjineh', amountIrr: 15000000000, mozneaIrr: 100000000, unit: 'irr', weight: null, status: 'pending_approval', createdBy: 'اپراتور (۱۰۰۲)', createdById: '1002', createdAt: '۱۴۰۴/۱۰/۲۴ ۰۸:۴۰', gid: '000123456789', source: 'اعلامیهٔ کتبی گنجینه — ورود دستی' },
      { id: 'T-1003', uuid: 'a927…01be', customer: '10033', name: 'آقای بهرام نادری', direction: 'CompanySale', kind: 'OutsideGanjineh', amountIrr: 10000000000, mozneaIrr: null, unit: 'irr', weight: null, status: 'approved', createdBy: 'مالک (۱۰۰۱)', createdById: '1001', createdAt: '۱۴۰۴/۱۰/۲۳ ۱۷:۲۰', gid: '000900112233', source: 'اعلامیهٔ کتبی گنجینه', approvedBy: 'حسابدار (۱۰۰۳)', approvedAt: '۱۴۰۴/۱۰/۲۳ ۱۷:۴۵' },
      { id: 'T-1004', uuid: 'cc41…7d0a', customer: '10012', name: 'شرکت زرین‌مهر', direction: 'CompanySale', kind: 'InsideGanjineh', amountIrr: 20000000000, mozneaIrr: 100000000, unit: 'irr', weight: '866.37', weightState: 'محاسبه‌شده', formula: 'moznea-v2', status: 'valued', createdBy: 'اپراتور (۱۰۰۲)', createdById: '1002', createdAt: '۱۴۰۴/۱۰/۲۳ ۱۵:۰۰', gid: '000900445566', source: 'اعلامیهٔ کتبی گنجینه', approvedBy: 'مالک (۱۰۰۱)', approvedAt: '۱۴۰۴/۱۰/۲۳ ۱۵:۳۰' },
      { id: 'T-1005', uuid: 'b880…f3c2', customer: '10021', name: 'شرکت آفتاب‌رایان', direction: 'CompanyPurchase', kind: 'OutsideGanjineh', amountIrr: 12000000000, mozneaIrr: 100000000, unit: 'irr', weight: '519.81', weightState: 'محاسبه‌شده', formula: 'moznea-v2', status: 'obligation_created', createdBy: 'مالک (۱۰۰۱)', createdById: '1001', createdAt: '۱۴۰۴/۱۰/۲۳ ۱۲:۱۰', gid: '000900778899', source: 'اعلامیهٔ کتبی گنجینه', approvedBy: 'حسابدار (۱۰۰۳)', approvedAt: '۱۴۰۴/۱۰/۲۳ ۱۲:۴۰', obligation: { id: 'OB-2201', side: 'قابل پرداخت (شرکت)', originalIrr: 12000000000, openIrr: 12000000000, due: '۱۴۰۴/۱۰/۲۳', status: 'باز' } },
      { id: 'T-1006', uuid: 'e2d1…6b44', customer: '10012', name: 'شرکت زرین‌مهر', direction: 'CompanySale', kind: 'InsideGanjineh', amountIrr: 20000000000, mozneaIrr: 100000000, unit: 'irr', weight: '866.37', weightState: 'محاسبه‌شده', formula: 'moznea-v2', status: 'posted', createdBy: 'اپراتور (۱۰۰۲)', createdById: '1002', createdAt: '۱۴۰۴/۱۰/۲۲ ۱۴:۰۰', gid: '000900991122', source: 'اعلامیهٔ کتبی گنجینه', approvedBy: 'مالک (۱۰۰۱)', approvedAt: '۱۴۰۴/۱۰/۲۲ ۱۴:۳۰', obligation: { id: 'OB-2180', side: 'دریافتنی (شرکت)', originalIrr: 20000000000, openIrr: 20000000000, due: '۱۴۰۴/۱۰/۲۲', status: 'باز' }, posting: { status: 'posted', refA: 'KM-A-884120', refB: 'KM-B-559013', at: '۱۴۰۴/۱۰/۲۲ ۱۶:۴۵' } },
      { id: 'T-1007', uuid: '91aa…44fe', customer: '10033', name: 'آقای بهرام نادری', direction: 'CompanyPurchase', kind: 'InsideGanjineh', amountIrr: 5000000000, mozneaIrr: 100000000, unit: 'irr', weight: null, status: 'rejected', createdBy: 'اپراتور (۱۰۰۲)', createdById: '1002', createdAt: '۱۴۰۴/۱۰/۲۱ ۱۱:۰۵', gid: '', source: 'اعلامیهٔ شفاهی — ثبت اپراتور', rejectReason: 'مشخصات معامله با اعلامیهٔ گنجینه مطابقت ندارد.' }
    ],
    tradeReviews: [
      { id: 'RV-301', customer: '10033', name: 'آقای بهرام نادری', direction: 'CompanySale', kind: 'InsideGanjineh', amountIrr: 5000000000, source: 'اعلامیهٔ شفاهی', reason: 'اعلامیهٔ مشابه بدون شناسهٔ گنجینه', similar: 'T-1004', createdAt: '۱۴۰۴/۱۰/۲۴ ۰۸:۰۵', status: 'در انتظار بررسی انسانی' }
    ],
    credit: {
      customer: '10012', name: 'شرکت زرین‌مهر', ceilingIrr: 50000000000, consumedIrr: 32000000000, remainingIrr: 18000000000,
      source: 'کیمیا (مرجع مانده)', asOf: '۱۴۰۴/۱۰/۲۴ ۱۰:۳۰', unknownReason: null,
      history: [
        { at: '۱۴۰۴/۱۰/۲۰ ۱۱:۲۰', fromIrr: 40000000000, toIrr: 50000000000, by: 'مدیر (۱۰۰۴)', reason: 'افزایش سقف فصلی', version: 2 },
        { at: '۱۴۰۴/۰۹/۱۵ ۰۹:۰۰', fromIrr: null, toIrr: 40000000000, by: 'مالک (۱۰۰۱)', reason: 'تعیین اولیه', version: 1 }
      ]
    },
    netting: {
      proposals: [
        { id: 'NT-1101', customer: '10012', name: 'شرکت زرین‌مهر', counterpart: '10021', counterpartName: 'شرکت آفتاب‌رایان', freeIrr: 15000000000, status: 'مورد توافق', version: 3, at: '۱۴۰۴/۱۰/۲۴ ۰۹:۳۰' },
        { id: 'NT-1098', customer: '10033', name: 'آقای بهرام نادری', counterpart: '10012', counterpartName: 'شرکت زرین‌مهر', freeIrr: 2500000000, status: 'اعمال‌شده', version: 5, at: '۱۴۰۴/۱۰/۲۰ ۱۴:۱۰' },
        { id: 'NT-1094', customer: '10021', name: 'شرکت آفتاب‌رایان', counterpart: '10033', counterpartName: 'آقای بهرام نادری', freeIrr: 8000000000, status: 'ردشده', version: 2, at: '۱۴۰۴/۱۰/۱۸ ۱۶:۲۵' }
      ],
      rows: [
        { id: 'OB-2101', side: 'دریافتنی', originalIrr: 10000000000, freeIrr: 6000000000, introducedIrr: 4000000000, activeIrr: 0, share: 4000000000, counter: 'OB-3102' },
        { id: 'OB-2102', side: 'دریافتنی', originalIrr: 12000000000, freeIrr: 9000000000, introducedIrr: 0, activeIrr: 3000000000, share: 5500000000, counter: 'OB-3101' }
      ],
      preserved: [
        { id: 'OB-2101', originalIrr: 10000000000, openIrr: 6000000000, ref: 'NT-1101' },
        { id: 'OB-2102', originalIrr: 12000000000, openIrr: 6500000000, ref: 'NT-1101' }
      ]
    },
    shares: {
      message: 1042, grossIrr: 10000000000, customer: '10012', status: 'matched',
      rows: [
        { id: 'OB-2201', side: 'دریافتنی', due: '۱۴۰۴/۱۰/۲۸', originalIrr: 3000000000, openIrr: 3000000000, shareIrr: 3000000000, state: 'در انتظار ثبت' },
        { id: 'OB-2202', side: 'دریافتنی', due: '۱۴۰۴/۱۰/۳۰', originalIrr: 5000000000, openIrr: 5000000000, shareIrr: 5000000000, state: 'در انتظار ثبت' },
        { id: 'OB-2203', side: 'دریافتنی', due: '۱۴۰۴/۱۱/۰۲', originalIrr: 2000000000, openIrr: 2000000000, shareIrr: 2000000000, state: 'در انتظار ثبت' }
      ]
    },
    allocation: {
      request: 501, introducing: '10021', amountIrr: 12000000000, due: '۱۴۰۴/۱۰/۲۸', effectiveDue: '۱۴۰۴/۱۰/۲۸', freeIrr: 12000000000,
      criteriaVersion: 'v3', criteria: ['سررسید مؤثر', 'کمترین تعداد دستور', 'اولویت مدیر'], planId: 'P-77', planVersion: 2,
      payers: [
        { code: '10012', name: 'شرکت زرین‌مهر', shareIrr: 5000000000, freeIrr: 7000000000, destCapacityIrr: 8000000000, reason: 'واجد شرایط', state: 'معتبر' },
        { code: '10033', name: 'آقای بهرام نادری', shareIrr: 4000000000, freeIrr: 5000000000, destCapacityIrr: 5000000000, reason: 'واجد شرایط', state: 'معتبر' },
        { code: '10021', name: 'شرکت آفتاب‌رایان', shareIrr: 0, freeIrr: 1500000000, destCapacityIrr: 3000000000, reason: 'ظرفیت کمتر از حداقل سهم', state: 'خطا' }
      ]
    },
    carryover: {
      day: '۱۴۰۴/۱۰/۲۴', cutoff: '۱۸:۰۰ تهران',
      rows: [
        { id: 'OB-2201', customer: '10012', name: 'شرکت زرین‌مهر', side: 'دریافتنی', originalIrr: 3000000000, openIrr: 3000000000, locked: false, transferIrr: 3000000000 },
        { id: 'OB-2202', customer: '10012', name: 'شرکت زرین‌مهر', side: 'دریافتنی', originalIrr: 5000000000, openIrr: 3500000000, locked: true, lockReason: 'دستور GS-812 فعال', transferIrr: 0 },
        { id: 'OB-2203', customer: '10033', name: 'آقای بهرام نادری', side: 'قابل پرداخت', originalIrr: 2000000000, openIrr: 2000000000, locked: false, transferIrr: 1000000000 }
      ]
    },
    reallocation: {
      order: { id: 812, payer: '10012', name: 'شرکت زرین‌مهر', receiver: '10021', receiverName: 'شرکت آفتاب‌رایان', due: '۱۴۰۴/۱۰/۲۴', amountIrr: 8000000000, paidIrr: 3000000000, remainingIrr: 5000000000, status: 'ماندهٔ پرداخت‌نشده' },
      replacement: { id: 845, payer: '10033', name: 'آقای بهرام نادری', status: 'پیشنهادشده' },
      inFlight: 'بررسی شد — آخرین تطبیق ۱۴۰۴/۱۰/۲۴ ۱۱:۰۰',
      overCollectionIrr: 0
    },
    collection: {
      paymentId: '9e12f7b0-84a1-4a44-9a2e-2f0c1f6b5d10', amountIrr: 10000000000, status: 'نامشخص',
      history: [
        { at: '۱۴۰۴/۱۰/۲۴ ۱۰:۰۵', status: 'نامشخص', actor: 'سامانه', note: 'ثبت مالی انجام شد؛ وضعیت وصول بانکی مستقل است.' }
      ]
    },
    surplus: {
      paymentId: '9e12f7b0-84a1-4a44-9a2e-2f0c1f6b5d10', surplusIrr: 2500000000, ordinaryIrr: 7500000000, extraIrr: 2500000000,
      options: [
        { key: 'assign', title: 'تخصیص به تعهد دیگر همان مشتری', desc: 'مازاد به تعهد باز دیگر همان مشتری اختصاص می‌یابد.' },
        { key: 'transfer', title: 'انتقال مازاد', desc: 'انتقال با تأیید مستقل و مرجع نهایی.' },
        { key: 'return', title: 'بازگشت مازاد', desc: 'بازگشت با مرجع نهایی ثبت می‌شود.' }
      ]
    },
    masking: {
      version: 2, policy: 'خلاصهٔ شش‌فیلدی — بدون هویت بدهکار', active: true,
      summary: [
        ['شناسهٔ دستور', 'GS-812'], ['مبلغ و واحد', '۸۰۰٬۰۰۰٬۰۰۰ تومان'], ['زمان بانک', '۱۴۰۴/۱۰/۲۴ ۱۳:۲۰'],
        ['وضعیت', 'ثبت مالی تأیید شد'], ['بانک', 'بانک ملت (نمونه)'], ['شماره پیگیری معتبر', '۷۲۸۴۹۰****']
      ],
      history: [
        { version: 2, at: '۱۴۰۴/۱۰/۲۲ ۱۰:۱۵', by: 'مالک (۱۰۰۱)', policy: 'خلاصهٔ شش‌فیلدی — بدون هویت بدهکار' },
        { version: 1, at: '۱۴۰۴/۱۰/۱۵ ۰۹:۰۰', by: 'مالک (۱۰۰۱)', policy: 'کنترل‌های محرمانگی موجود' }
      ]
    },
    authority: {
      rules: [],
      longStop: { minutes: null, escalateTo: null },
      queue: [
        { case: 'TC-41', claimOwner: 'اپراتور (۱۰۰۲)', claimedAt: '۱۴۰۴/۱۰/۲۴ ۰۸:۰۰', ageMinutes: 215, warning: true, escalated: false }
      ]
    },
    queueStats: { inbox: 4, requests: 2, reviews: 3, orders: 5, statements: 2, paidIrr: 42000000000, memberAlerts: 1 }
  };

  const ROLE_NAMES = { owner: 'مالک', operator: 'اپراتور', accountant: 'حسابدار', manager: 'مدیر' };
  const ROLE_USER_ID = { owner: '1001', operator: '1002', accountant: '1003', manager: '1004' };
  const ROLE_TABS = {
    owner: ['inbox', 'trades', 'requests', 'reviews', 'orders', 'settlement', 'groups', 'customers', 'staff', 'netting', 'dashboard', 'authority', 'activity'],
    operator: ['inbox', 'trades', 'requests', 'reviews', 'orders', 'settlement', 'dashboard'],
    accountant: ['inbox', 'trades', 'orders', 'dashboard'],
    manager: ['dashboard', 'settlement', 'authority']
  };
  const NAV_GROUPS = [
    { label: 'گردش کار روزانه', items: ['inbox', 'trades', 'requests', 'reviews', 'orders'] },
    { label: 'مدیریت و پایش', items: ['settlement', 'groups', 'customers', 'staff', 'netting', 'dashboard', 'authority', 'activity'] }
  ];
  const NAV_LABELS = {
    inbox: 'صف پیام‌ها', trades: 'معاملات و ارزش‌گذاری', requests: 'درخواست‌های حساب', reviews: 'صف بررسی فیش', orders: 'دستورهای پرداخت',
    settlement: 'بستن روز و موارد زمانی', groups: 'اتصال گروه‌ها', customers: 'مدیریت مشتریان', staff: 'کاربران و دسترسی پنل', netting: 'تهاتر مطالبات',
    dashboard: 'داشبورد تسویه', authority: 'اختیارات و صف', activity: 'سابقه ارسال و دریافت'
  };
  const NAV_ICONS = {
    inbox: '<path d="M3 13h5l1.5 3h5L16 13h5"/><path d="M5 5h14l2 8v6H3v-6z"/>',
    trades: '<path d="M4 7h16M4 12h10M4 17h7"/><circle cx="18" cy="15" r="3"/><path d="M18 13.5V15l1 .8"/>',
    requests: '<path d="M6 3h9l4 4v14H6z"/><path d="M15 3v4h4"/><path d="M9 12h7M9 16h5"/>',
    reviews: '<circle cx="11" cy="11" r="6.5"/><path d="m16 16 4.5 4.5"/><path d="M8.5 11l1.8 1.8 3.2-3.6"/>',
    orders: '<rect x="3" y="6" width="18" height="12" rx="2"/><circle cx="12" cy="12" r="2.5"/><path d="M6 9v6M18 9v6"/>',
    settlement: '<circle cx="12" cy="12" r="8.5"/><path d="M12 7v5l3.5 2"/>',
    groups: '<circle cx="9" cy="8" r="3.2"/><path d="M3 20c0-3.3 2.7-5.5 6-5.5s6 2.2 6 5.5"/><circle cx="17" cy="9" r="2.4"/><path d="M17 14.5c2 .4 4 1.9 4 4.5"/>',
    customers: '<rect x="3" y="5" width="18" height="15" rx="2"/><circle cx="9" cy="11.5" r="2.2"/><path d="M5.5 17c.6-1.8 2-2.7 3.5-2.7s2.9.9 3.5 2.7"/><path d="M15 10h3.5M15 13.5h3"/>',
    netting: '<path d="M4 8h13l-3-3M20 16H7l3 3"/><path d="M4 8v4M20 16v-4"/>',
    dashboard: '<path d="M4 20V10M10 20V4M16 20v-7M21 20H3"/>',
    authority: '<path d="M12 3l7 3v6c0 4.5-3 7.5-7 9-4-1.5-7-4.5-7-9V6z"/><path d="M9 12l2 2 4-4"/>',
    staff: '<circle cx="9" cy="8" r="3.2"/><path d="M3 20c0-3.3 2.7-5.5 6-5.5s6 2.2 6 5.5"/><path d="M17 8v6M14 11h6"/>',
    activity: '<path d="M3 12h4l2.5-6 5 12 2.5-6h4"/>'
  };

  const SCREEN_META = {
    trades: { title: 'معاملات و ارزش‌گذاری', nav: 'trades', task: 'D01U', spec: 'S-02', roles: ['owner', 'operator', 'accountant', 'manager'], note: 'ثبت، تأیید کارمند دیگر، ارزش‌گذاری، ایجاد تعهد و ثبت ماک کیمیا' },
    credit: { title: 'اعتبار مشتری (منبع کیمیا؛ نامشخص هرگز صفر/نامحدود نیست)', nav: 'customers', task: 'D08AU', spec: 'S-03', roles: ['owner'], context: 'مدیریت مشتریان › شرکت زرین‌مهر (10012)' },
    netting: { title: 'تهاتر مطالبات (فیش پرداخت به‌عنوان شاهد توافق)', nav: 'netting', task: 'D08BU', spec: 'S-04', roles: ['owner'] },
    shares: { title: 'سهم‌های چندتعهدی فیش', nav: 'reviews', task: 'D05U', spec: 'S-05', roles: ['owner', 'operator'], context: 'صف بررسی فیش › فیش ۱۰۴۲' },
    allocation: { title: 'پیش‌نمایش و ویرایش تخصیص (سه معیار مصوب؛ بدون امتیاز)', nav: 'requests', task: 'D02BU', spec: 'S-06', roles: ['owner', 'operator'], context: 'درخواست‌های حساب › درخواست ۵۰۱' },
    carryover: { title: 'انتقال به روز بعد (حفظ سررسید و معوق اصلی)', nav: 'settlement', task: 'D03U', spec: 'S-07', roles: ['owner', 'operator', 'manager'], context: 'بستن روز و موارد زمانی › انتقال به روز بعد' },
    reallocation: { title: 'جابه‌جایی دستور — بازنشسته با Q-08 (تاریخچه)', nav: 'orders', task: 'D04U', spec: 'S-08', roles: ['owner', 'operator', 'manager'], context: 'دستورهای پرداخت › دستور GS-812' },
    collection: { title: 'گزارش عدم وصول و هم‌ترازی', nav: 'reviews', task: 'D06AU', spec: 'S-09', roles: ['owner', 'operator', 'accountant'], context: 'صف بررسی فیش › پرداخت 9e12…5d10' },
    surplus: { title: 'ماندهٔ طلبکار مشتری (تأیید حسابدار)', nav: 'reviews', task: 'D06BU', spec: 'S-10', roles: ['owner', 'operator', 'accountant'], context: 'صف بررسی فیش › مازاد پرداخت 9e12…5d10' },
    masking: { title: 'پیش‌نمایش نسخهٔ طلبکار (شش‌فیلدی ثابت)', nav: 'dashboard', task: 'D07U', spec: 'S-11', roles: ['owner'], context: 'داشبورد تسویه › پیش‌نمایش نسخهٔ طلبکار' },
    authority: { title: 'هشدار عدم فعالیت صف', nav: 'authority', task: 'D09U', spec: 'S-12', roles: ['owner', 'manager'] },
    members: { title: 'اعضا و دسترسی گروه', nav: 'groups', task: 'C10U', spec: 'S-01', roles: ['owner', 'operator'], context: 'اتصال گروه‌ها › گروه زرین‌مهر' },
    'members-customer': { title: 'انتخاب عضو در مشتری و نماینده', nav: 'customers', task: 'C10U', spec: 'S-01', roles: ['owner'], context: 'مدیریت مشتریان › شرکت زرین‌مهر › نمایندگان مجاز' },
    'group-access': { title: 'گروه‌ها و اتصال مشتری', nav: 'groups', task: 'C11U3', spec: 'S-14', roles: ['owner'], note: 'اتصال گروه‌های تلگرام به مشتری و قطع اتصال از پنل بدون فرمان تلگرام' },
    'member-access': { title: 'هویت و دسترسی اعضا', nav: 'groups', task: 'C11U4', spec: 'S-15', roles: ['owner', 'operator'], context: 'اتصال گروه‌ها › گروه زرین‌مهر › اعضا و دسترسی' },
    staff: { title: 'کاربران و دسترسی پنل', nav: 'staff', task: 'C11U2', spec: 'S-16', roles: ['owner'] },
    login: { title: 'ورود به پنل', nav: 'login', task: 'C11U1', spec: 'S-17', roles: ['owner', 'operator', 'accountant', 'manager'], note: 'ورود با نام کاربری و گذرواژه (S-17)' }
  };

    const PENDING_TEXT = {
    credit: 'Q-03 مصوب ۲۰۲۶-۱۲-۲۵: کیمیا منبع مرجع مانده است؛ آخرین ماندهٔ تأییدشدهٔ کیمیا در زمان عملیات استفاده می‌شود؛ ماندهٔ نامشخص هرگز صفر یا نامحدود فرض نمی‌شود؛ تطبیق با حسابدار یا مدیر مجاز در نبود حسابدار است (EDGE-Q03-1).',
    netting: 'Q-12 مصوب ۲۰۲۶-۱۲-۲۵: فیش پرداخت معتبر به‌تنهایی شاهد توافق برای تهاتر دستی است؛ سند جداگانه لازم نیست؛ فقط بخش آزاد قابل تهاتر است و تأیید مستقل و سابقه حفظ می‌شود.',
    allocation: 'Q-07 و Q-24 مصوب ۲۰۲۶-۱۲-۲۵: سه معیار مصوب «سررسید زودتر»، «فوریت»، «کمترین تعداد پرداخت» با ترتیب قابل تنظیم مدیر؛ نتیجهٔ معادل → قدیمی‌ترین درخواست؛ بدون امتیاز اعتباری؛ بدون سقف عددی جدید (مقادیر فقط از سرور).',
    reallocation: 'Q-08 مصوب ۲۰۲۶-۱۲-۲۵: جابه‌جایی مانده به بدهکار دیگر خارج از دامنه است؛ D04A/D04B/D04U و S-08 بازنشسته‌اند و پیاده‌سازی نمی‌شوند.',
    collection: 'Q-09 مصوب ۲۰۲۶-۱۲-۲۵: فیش پرداخت معتبر گروه پرداخت محسوب می‌شود؛ در صورت عدم وصول، اپراتور تا ساعت ۱۸:۰۰ تهران همان روز گزارش می‌دهد؛ اصلاح با سازوکار حسابداری موجود و بدون اثر مالی دوم؛ EDGE-Q09-1/EDGE-Q09-2 علامت‌گذاری شد.',
    surplus: 'Q-10 مصوب ۲۰۲۶-۱۲-۲۵: اضافه‌پرداخت مانده طلبکار مشتری با تأیید حسابدار ایجاد می‌کند (۵۰۰ میلیون بدهی + ۵۵۰ میلیون پرداخت → ۵۰ میلیون اعتبار)؛ بدون تهاتر خودکار، بازپرداخت اختراعی یا تغییر سقف اعتبار.',
    masking: 'Q-11 مصوب ۲۰۲۶-۱۲-۲۵: نسخهٔ طلبکار فقط شش فیلد مصوب دارد؛ اطلاعات شخصی/داخلی پنهان می‌شود؛ اصل مدرک حفظ می‌شود و مدرک اصلی هرگز به طلبکار ارسال نمی‌شود؛ سیاست قابل انتخاب نیست.',
    authority: 'Q-14 مصوب ۲۰۲۶-۱۲-۲۵: بدون سقف‌های اختیار مالی یا تأیید اضافه بر اساس مبلغ؛ اختیارات نقش‌ها/تأیید مستقل/کنترل‌های امنیتی موجود حفظ می‌شود؛ مدیر مدت هشدار عدم فعالیت صف را تنظیم می‌کند؛ D09A بازنشسته شد.'
  };
  const SUCCESS_TEXT = {
    trades: 'معاملهٔ T-1005 برای ثبت در کیمیای ماک ارسال شد؛ نتیجه از طریق همان کلید پایدار خوانده می‌شود.',
    credit: 'سقف بدهی با تأیید مستقل ثبت شد؛ تاریخچه به‌روزرسانی شد.',
    netting: 'پیشنهاد تهاتر ثبت شد؛ وضعیت در انتظار توافق طرفین است.',
    shares: 'سهم‌های تعهدات با مبلغ ناخالص فیش برابر است و آمادهٔ ثبت است.',
    allocation: 'رزرو ثبت شد و دستورها در صف قرار گرفتند.',
    carryover: 'انتخاب انتقال به روز بعد ذخیره شد؛ پیش‌نمایش اجرای روز بعد آماده است.',
    reallocation: 'پیشنهاد جابه‌جایی ثبت شد؛ در انتظار تأیید مستقل و بررسی پرداخت در جریان.',
    collection: 'وصول بانکی ثبت شد؛ اثر مالی دوباره اعمال نشد.',
    surplus: 'تعیین تکلیف مازاد با تأیید مستقل ثبت شد.',
    masking: 'سیاست نقاب‌گذاری با تأیید مستقل ثبت شد؛ اصل مدرک تغییر نکرد.',
    authority: 'قواعد اختیار با تأیید مستقل ثبت شد.',
    members: 'نقش عضو با تأیید مستقل ثبت شد.',
    'members-customer': 'عضو انتخاب‌شده در فرم نماینده درج شد.',
    'group-access': 'گروه به مشتری متصل شد.',
    'member-access': 'نقش و دسترسی عضو با تأیید مستقل در پنل ثبت شد.',
    staff: 'کاربر پنل ثبت شد. برای ورود، کلید دسترسی صادر کنید.',
    login: 'ورود موفق؛ نشست پنل فعال شد.'
  };
  const CONFIRM_INFO = {
    trades: { action: 'تأیید معامله', subject: 'T-1002 · شرکت آفتاب‌رایان · ۱٬۵۰۰٬۰۰۰٬۰۰۰ تومان' },
    credit: { action: 'تعیین سقف بدهی', subject: 'شرکت زرین‌مهر (10012) · سقف جدید ۵٬۰۰۰٬۰۰۰٬۰۰۰ تومان' },
    netting: { action: 'اعمال تهاتر', subject: 'NT-1101 · بخش آزاد ۱٬۵۰۰٬۰۰۰٬۰۰۰ تومان' },
    allocation: { action: 'رزرو تخصیص', subject: 'درخواست ۵۰۱ · طرح P-77 نسخهٔ ۲' },
    carryover: { action: 'تأیید اجرای روز بعد', subject: 'روز ۱۴۰۴/۱۰/۲۴ · جمع انتقال ۴٬۰۰۰٬۰۰۰٬۰۰۰ تومان' },
    reallocation: { action: 'تأیید جابه‌جایی دستور', subject: 'GS-812 → جایگزین GS-845 · مانده ۵٬۰۰۰٬۰۰۰٬۰۰۰ تومان' },
    collection: { action: 'ثبت وصول بانکی', subject: 'پرداخت 9e12…5d10 · ۱٬۰۰۰٬۰۰۰٬۰۰۰ تومان' },
    surplus: { action: 'تأیید تعیین تکلیف مازاد', subject: 'پرداخت 9e12…5d10 · مازاد ۲۵۰٬۰۰۰٬۰۰۰ تومان' },
    masking: { action: 'ثبت سیاست نقاب‌گذاری', subject: 'خلاصهٔ شش‌فیلدی — بدون هویت بدهکار · نسخهٔ ۳' },
    authority: { action: 'ثبت قواعد اختیار', subject: 'قواعد اختیار و هشدار مهلت صف' },
    members: { action: 'تعیین نقش عضو', subject: 'مریم احمدی (1000201) · نقش: اپراتور' },
    'group-access': { action: 'اتصال گروه به مشتری', subject: 'گروه زرین‌مهر · -1001234567890 → مشتری 10012' },
    'member-access': { action: 'تعیین نقش عضو', subject: 'مریم احمدی (1000201) · نقش گروهی: اپراتور' },
    staff: { action: 'ایجاد کاربر پنل', subject: 'شناسهٔ تلگرام: 1005 · نقش: مدیر · دامنه: 10012' },
    login: { action: 'ورود به پنل', subject: 'نام کاربری و گذرواژه' }
  };

  // ---------- state ----------
  const params = new URLSearchParams(location.search);
  const S = {
    screen: params.get('screen') || 'trades',
    role: params.get('role') || 'owner',
    theme: params.get('theme') || 'light',
    variant: params.get('variant') || 'default',
    embed: params.get('embed') === '1',
    trade: params.get('trade') || 'T-1005',
    modal: null,
    notice: '',
    form: '',            // '' | 'trade' | 'valuation'
    formErrors: {},
    bell: false,
    acked: false,
    selectedNetting: 'NT-1101',
    allocationEdit: false,
    maskingPolicy: 'sh',
    surplusOption: '',
    railOpen: false
  };
  try { if (params.get('theme')) document.documentElement.dataset.theme = S.theme; } catch (e) {}

  // ---------- helpers ----------
  const faNum = new Intl.NumberFormat('fa-IR');
  const fa = n => faNum.format(n);
  const toman = irr => fa(Math.round(Number(irr) / 10)) + ' تومان';
  const rial = irr => fa(Number(irr)) + ' ریال';
  const esc = s => String(s == null ? '' : s).replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  const act = (name, attrs) => `data-act="${name}"` + (attrs ? ' ' + attrs : '');
  const pct = (a, b) => b ? Math.round(a / b * 100) : 0;

  const TRADE_STATUS = {
    draft: { label: 'پیش‌نویس', cls: '' }, pending_approval: { label: 'در انتظار تأیید', cls: 'amber' },
    approved: { label: 'تأییدشده', cls: 'green' }, valued: { label: 'ارزش‌گذاری‌شده', cls: 'gold' },
    obligation_created: { label: 'تعهد ایجادشده', cls: 'gold' }, posting_pending: { label: 'در انتظار ثبت کیمیا', cls: 'amber' },
    posted: { label: 'ثبت‌شده در کیمیا (ماک)', cls: 'green' }, unknown: { label: 'نتیجهٔ ثبت نامعلوم', cls: 'amber' },
    failed: { label: 'ثبت ناموفق', cls: 'danger' }, rejected: { label: 'ردشده', cls: 'danger' }
  };
  const DIRECTION = { CompanySale: 'فروش شرکت', CompanyPurchase: 'خرید شرکت' };
  const KIND = { InsideGanjineh: 'داخل گنجینه', OutsideGanjineh: 'خارج گنجینه' };
  const TRADE_STEPS = ['پیش‌نویس', 'در انتظار تأیید', 'تأییدشده', 'ارزش‌گذاری‌شده', 'تعهد ایجادشده', 'ثبت ماک کیمیا'];
  const tradeStep = s => ({ draft: 0, pending_approval: 1, approved: 2, valued: 3, obligation_created: 4, posting_pending: 5, posted: 5, unknown: 5, failed: 5 })[s] ?? 0;

  function tag(text, cls) { return `<span class="tag ${cls || ''}">${esc(text)}</span>`; }
  function pill(text, cls) { return `<span class="pill ${cls || ''}">${esc(text)}</span>`; }
  function icon(name) { return `<svg class="ico" viewBox="0 0 24 24" aria-hidden="true" focusable="false">${NAV_ICONS[name] || ''}</svg>`; }

  function pageHead(eyebrow, title, lede, actions) {
    return `<div class="page-head"><div><div class="eyebrow">${esc(eyebrow)}</div><h1>${esc(title)}</h1><p class="lede">${esc(lede)}</p></div><div class="actions-row">${actions || ''}</div></div>`;
  }
  function contextCrumb(text) { return `<div class="context-bar"><span>${esc(text)}</span></div>`; }
  function noticeBar() {
    if (S.notice) return `<p class="note" role="status">${esc(S.notice)}</p>`;
    return '';
  }
  function successBanner() {
    if (S.variant !== 'success') return '';
    return `<p class="banner ok" role="status">${esc(SUCCESS_TEXT[S.screen] || 'عملیات با موفقیت ثبت شد.')}</p>`;
  }
  function pendingBanner() {
    const meta = SCREEN_META[S.screen];
    if (S.variant !== 'pending') return '';
    const key = (meta && meta.pending) || S.screen;
    if (S.variant !== 'pending' || !meta || !meta.pending) return '';
    return `<p class="note pending"><span class="note-icon">◈</span>${esc(PENDING_TEXT[key] || PENDING_TEXT[S.screen] || 'این بخش منتظر تصمیم باز مالک است؛ هیچ سیاستی ساخته نشده است.')}<br><small>پیش‌نمایش طراحی — داده‌های نمایشی مقدار پیش‌فرض یا سیاست نیستند.</small></p>`;
  }
  function loadingBlock() {
    return `<div class="panel"><div class="padded"><div class="skeleton" role="status" aria-busy="true" aria-label="در حال خواندن"><i class="tall"></i><i></i><i></i><i></i><i style="width:62%"></i><i></i></div><p class="empty">در حال خواندن اطلاعات از سرور…</p></div></div>`;
  }
  function errorBlock(msg) {
    return `<div class="panel"><div class="padded"><p class="error" role="alert">${esc(msg || 'خواندن اطلاعات ناموفق بود. اتصال و دسترسی را بررسی کنید و دوباره تلاش کنید.')}</p><button type="button" ${act('notice', 'data-message="درخواست تازه ارسال شد."')}>تلاش دوباره</button></div></div>`;
  }
  function emptyBlock(title, text, action) {
    return `<div class="panel"><div class="empty-state"><strong>${esc(title)}</strong><span>${esc(text || '')}</span>${action || ''}</div></div>`;
  }
  function permissionBlock(text) {
    return `<div class="panel"><div class="empty-state"><strong>دسترسی به این بخش برای نقش شما فعال نیست</strong><span>${esc(text || 'کنترل‌های این صفحه فقط برای نقش‌های مجاز نمایش داده می‌شوند. دسترسی‌ها از سرور خوانده می‌شود و در این طراحی تغییری در مجوزها ایجاد نشده است.')}</span></div></div>`;
  }
  function approvalModal(m) {
    if (S.screen === 'login') return '';
    const waiting = !!m.different;
    const inbox = !!m.inbox;
    const webAuthn = `<div class="subpanel"><h4>تأیید با کلید عبور (WebAuthn)</h4>
        <p class="help">با کلید امنیتی یا اثر انگشت دستگاه تأیید کنید. کلید خصوصی روی دستگاه شما می‌ماند و سرور فقط کلید عمومی را نگه می‌دارد؛ این تأیید وابسته به همین درخواست است و پس از یک‌بار مصرف منقضی می‌شود.</p>
        <div class="actions-row"><button type="button" class="primary" ${act('modal-confirm')}>تأیید با کلید امنیتی یا اثر انگشت دستگاه</button><button type="button" class="sm" ${act('notice', 'data-message="ثبت کلید عبور: مرورگر از شما می‌خواهد کلید امنیتی یا اثر انگشت دستگاه را ثبت کنید (نمونه)."')}>ثبت کلید عبور</button></div>
        <p class="help">اگر هنوز کلید عبوری ثبت نکرده‌اید، ابتدا «ثبت کلید عبور» را بزنید؛ ورود دوبارهٔ گذرواژه به‌عنوان تأیید پذیرفته نیست.</p>
      </div>`;
    const waitingBlock = `<div class="subpanel"><h4>در انتظار تأیید کاربر مجاز دیگر</h4>
        <p class="help">این عملیات نیازمند تأیید کاربر مجاز دیگر است. درخواست برای کاربر مجاز دیگر ارسال می‌شود و او با کانال موجود تأیید مستقل تلگرام (فرمان <code dir="ltr">/approve</code>) آن را تأیید می‌کند؛ تأییدکننده نمی‌تواند درخواست خود را تأیید کند. پس از تأیید، همین درخواست به‌صورت خودکار ادامه می‌یابد.</p>
        <div class="actions-row"><button type="button" class="sm" disabled>در انتظار تأیید کاربر مجاز دیگر</button><button type="button" class="sm ghost" ${act('modal-inbox')}>پیش‌نمایش «صف تأیید» (کاربر مجاز دیگر)</button></div>
      </div>`;
    const inboxBlock = `<div class="subpanel"><h4>صف تأیید — درخواست‌های در انتظار شما</h4>
        <p class="help">این درخواست‌ها فقط برای تأییدکنندهٔ مجاز دیگر نمایش داده می‌شوند؛ درخواست‌کننده نمی‌تواند درخواست خود را تأیید کند.</p>
        <div class="subpanel"><p><strong>${esc(m.action)}</strong></p><p>${esc(m.subject || '')}</p><p class="help">درخواست‌کننده: کاربر مجاز دیگر · اعتبار: ۳ دقیقه · تأیید با کلید عبور خودتان</p>
          <div class="actions-row"><button type="button" class="primary" ${act('modal-confirm')}>تأیید با کلید امنیتی من</button><button type="button" class="danger sm" ${act('modal-reject')}>رد کردن</button></div></div>
      </div>`;
    return `<div class="approval-backdrop" role="presentation"><section class="approval" role="dialog" aria-modal="true" aria-label="تأیید مستقل عملیات">
      <div class="approval-k">تأیید مستقل عملیات · روش فعال: تأیید مستقل تلگرام موجود — S-18 (WebAuthn/Passkey) <span dir="ltr">[PENDING/DEFERRED — authentication workstream, rev 4.4]</span></div>
      <h3>${esc(m.action)}</h3>
      <p><strong>${esc(m.subject || '')}</strong></p>
      <p class="modal-note">این عملیات حساس است و فقط با تأیید مستقل انجام می‌شود. تأیید فقط برای همین درخواست معتبر است و پس از یک‌بار مصرف منقضی می‌شود. <strong>در دامنهٔ فعال (rev 4.4) تأیید از طریق کانال موجود تأیید مستقل تلگرام انجام می‌شود؛ ورود دوبارهٔ گذرواژه به‌عنوان تأیید پذیرفته نیست (Q-29 رد شد).</strong></p>
      ${inbox ? inboxBlock : (waiting ? waitingBlock : `<div class="subpanel"><h4>تأیید مستقل با تلگرام (روش موجود فعال)</h4>
        <p class="help">پس از زدن دکمهٔ عملیات، سرور یک درخواست تأیید یک‌بارمصرف ۳ دقیقه‌ای وابسته به همین درخواست می‌سازد؛ حساب مجاز باید فرمان زیر را در گفت‌وگوی خصوصی با ربات بفرستد. برای انجام کار در پنل، ورود دوبارهٔ گذرواژه لازم نیست و پذیرفته نمی‌شود (Q-29 رد شد).</p>
        <p class="help">فرمان تأیید در گفت‌وگوی خصوصی حساب مجاز با ربات: <code dir="ltr">/approve 4b9e2c71-8a0d-4c3e-9f51-2d7c1a6e0b83</code></p>
        <div class="actions-row"><button type="button" class="sm" ${act('modal-copy')}>کپی فرمان</button></div>
      </div>`)}
      <details><summary>روش آینده: تأیید با کلید امنیتی یا اثر انگشت دستگاه (WebAuthn/Passkey) — PENDING/DEFERRED · S-18 / C11U5</summary>${webAuthn}</details>
      <p class="note" role="status">اعتبار تأیید ۳ دقیقه · تأیید یک‌بارمصرف و وابسته به همین درخواست · روش تأیید از سرور خوانده می‌شود (روش موجود تلگرام؛ WebAuthn/Passkey معوق)</p>
      <div class="form-actions">
        ${waiting && !inbox ? '' : `<button type="button" class="primary" ${act('modal-confirm')}>پیش‌نمایش تأیید موفق (نمونه)</button>`}
        <button type="button" ${act('modal-cancel')}>انصراف</button>
      </div>
    </section></div>`;
  }
  function stepper(steps, current, rejected) {
    return `<ol class="stepper" aria-label="مراحل معامله">${steps.map((s, i) => `<li class="${rejected ? (i <= current ? 'done' : '') : (i < current ? 'done' : i === current ? 'now' : '')}">${i + 1}. ${esc(s)}</li>`).join('')}</ol>`;
  }
  function kv(items, cls) {
    return `<dl class="kv ${cls || ''}">${items.map(([k, v, extra]) => `<div><dt>${esc(k)}</dt><dd>${v}${extra ? `<small>${extra}</small>` : ''}</dd></div>`).join('')}</dl>`;
  }
  function options(list, selected) {
    return list.map(([v, l]) => `<option value="${esc(v)}" ${String(v) === String(selected) ? 'selected' : ''}>${esc(l)}</option>`).join('');
  }

  // ---------- screens ----------
  function screenTrades() {
    const v = S.variant;
    if (v === 'loading') return loadingBlock();
    if (v === 'error') return errorBlock();
    if (v === 'permission') return permissionBlock();
    if (v === 'empty') return pageHead('گردش کار روزانه', 'معاملات و ارزش‌گذاری', SCREEN_META.trades.note, `<button type="button" class="primary" ${act('open-form', 'data-form="trade"')}>ثبت معاملهٔ جدید</button>`) + emptyBlock('هنوز معامله‌ای ثبت نشده است', 'اعلامیهٔ معامله را ثبت کنید تا پس از تأیید کارمند دیگر ارزش‌گذاری و به تعهد تبدیل شود.', `<button type="button" class="primary" ${act('open-form', 'data-form="trade"')}>ثبت معاملهٔ جدید</button>`);
    const current = SYN.trades.find(t => t.id === S.trade) || SYN.trades[0];
    const roleId = ROLE_USER_ID[S.role] || '1001';
    const canWrite = ['owner', 'operator', 'accountant'].includes(S.role);
    const formOpen = S.form === 'trade' || v === 'form' || v === 'validation';
    let rows = SYN.trades;
    if (v === 'empty') rows = [];
    const showList = `<div class="panel"><div class="panel-head"><div><h2>دفتر معاملات</h2><p>${fa(SYN.trades.length)} معامله · ${fa(SYN.trades.filter(t => t.status === 'pending_approval').length)} در انتظار تأیید · ${fa(SYN.trades.filter(t => ['draft', 'rejected'].includes(t.status)).length)} پیش‌نویس/ردشده</p></div><button type="button" class="primary" ${act('open-form', 'data-form="trade"')} ${canWrite ? '' : 'disabled'}>ثبت معاملهٔ جدید</button></div>
      <div class="padded">
        <div class="filters"><label>جستجو (کد مشتری، شناسهٔ گنجینه یا شمارهٔ معامله)<input name="tradeSearch" placeholder="مثلاً 10012 یا 000900445566"></label>
          <label>وضعیت<select name="tradeStatus">${options([['', 'همه'], ['draft', 'پیش‌نویس'], ['pending_approval', 'در انتظار تأیید'], ['approved', 'تأییدشده'], ['valued', 'ارزش‌گذاری‌شده'], ['obligation_created', 'تعهد ایجادشده'], ['posted', 'ثبت‌شده در کیمیا (ماک)'], ['rejected', 'ردشده']], '')}</select></label>
          <label>جهت<select name="tradeDirection">${options([['', 'همه'], ['CompanySale', 'فروش شرکت'], ['CompanyPurchase', 'خرید شرکت']], '')}</select></label>
          <label>نوع<select name="tradeKind">${options([['', 'همه'], ['InsideGanjineh', 'داخل گنجینه'], ['OutsideGanjineh', 'خارج گنجینه']], '')}</select></label>
          <div class="form-actions" style="margin:0"><button type="button" ${act('notice', 'data-message="فیلترها اعمال شد (نمونهٔ طراحی)."')}>اعمال فیلتر</button><button type="button" class="ghost" ${act('notice', 'data-message="فیلترها پاک شد."')}>پاک‌کردن</button></div>
        </div>
        <div class="table"><table class="r-table"><thead><tr><th>معامله</th><th>مشتری</th><th>جهت / نوع</th><th>مبلغ</th><th>وزن طلا</th><th>وضعیت</th><th>ثبت‌کننده / تأییدکننده</th><th>عملیات</th></tr></thead><tbody>
        ${rows.map(t => `<tr class="${current.id === t.id ? 'is-selected' : ''}">
          <td data-l="معامله"><b class="bdi-box">${esc(t.id)}</b><small>${t.gid ? 'گنجینه: <bdi class="bdi-box">' + esc(t.gid) + '</bdi>' : 'بدون شناسهٔ گنجینه'}</small></td>
          <td data-l="مشتری"><bdi>${esc(t.customer)}</bdi> · ${esc(t.name)}</td>
          <td data-l="جهت / نوع">${DIRECTION[t.direction]}<small>${KIND[t.kind]}</small></td>
          <td data-l="مبلغ"><bdi>${toman(t.amountIrr)}</bdi><small>${rial(t.amountIrr)}</small></td>
          <td data-l="وزن طلا">${t.weight ? `<bdi>${esc(t.weight)} گرم</bdi><small>${esc(t.weightState || '')}</small>` : '—'}</td>
          <td data-l="وضعیت">${tag(TRADE_STATUS[t.status].label, TRADE_STATUS[t.status].cls)}</td>
          <td data-l="ثبت‌کننده / تأییدکننده">${esc(t.createdBy)}${t.approvedBy ? `<small>تأیید: ${esc(t.approvedBy)}</small>` : ''}</td>
          <td data-l="عملیات"><button type="button" class="sm" ${act('select-trade', `data-id="${t.id}"`)}>مشاهده</button></td>
        </tr>`).join('')}
        </tbody></table></div>
        <p class="help">شناسه‌ها و کدها با ارقام لاتین و <bdi>نمایش داده می‌شوند تا صفرهای ابتدایی حفظ شود؛ مبالغ به تومان با معادل ریالی نمایش داده می‌شوند. مبالغ ورودی می‌توانند ارقام فارسی/عربی داشته باشند و به ارقام لاتین نرمال می‌شوند.</p>
      </div></div>`;

    const formPanel = formOpen ? tradeFormPanel() : '';

    const detail = tradeDetailPanel(current, roleId, canWrite);

    const reviews = `<div class="panel"><div class="panel-head"><div><h2>موارد مشابه نیازمند بررسی انسانی</h2><p>اعلامیهٔ مشابه بدون شناسهٔ گنجینه هرگز معاملهٔ دوم یا تعهد نمی‌سازد.</p></div></div><div class="padded">
      <div class="table"><table class="r-table"><thead><tr><th>مورد</th><th>مشتری</th><th>جهت / نوع</th><th>مبلغ</th><th>دلیل</th><th>معاملهٔ مشابه</th><th>وضعیت</th></tr></thead><tbody>
      ${SYN.tradeReviews.map(r => `<tr><td data-l="مورد"><bdi>${esc(r.id)}</bdi><small>${esc(r.createdAt)}</small></td><td data-l="مشتری"><bdi>${esc(r.customer)}</bdi> · ${esc(r.name)}</td><td data-l="جهت / نوع">${DIRECTION[r.direction]} · ${KIND[r.kind]}</td><td data-l="مبلغ">${toman(r.amountIrr)}</td><td data-l="دلیل">${esc(r.reason)}</td><td data-l="معاملهٔ مشابه"><bdi>${esc(r.similar)}</bdi></td><td data-l="وضعیت">${tag(r.status, 'amber')}</td></tr>`).join('')}
      </tbody></table></div></div></div>`;

    return pageHead('گردش کار روزانه', 'معاملات و ارزش‌گذاری', SCREEN_META.trades.note, `<button type="button" class="primary" ${act('open-form', 'data-form="trade"')} ${canWrite ? '' : 'disabled'}>ثبت معاملهٔ جدید</button>`)
      + successBanner()
      + `<div class="metrics"><article><span>در انتظار تأیید</span><strong>${fa(1)}</strong><small>تأییدکننده نباید ثبت‌کننده باشد</small></article><article><span>آمادهٔ ارزش‌گذاری</span><strong>${fa(1)}</strong><small>مظنه/واحد لازم است</small></article><article><span>آمادهٔ ایجاد تعهد</span><strong>${fa(1)}</strong><small>فقط معاملهٔ ارزش‌گذاری‌شده</small></article><article><span>ثبت ماک کیمیا</span><strong>${fa(1)}</strong><small>دو مرجع ناشفاف</small></article></div>`
      + formPanel
      + `<div class="workspace wide-detail">${showList}${detail}</div>`
      + reviews;
  }

  function tradeFormPanel() {
    const errs = S.variant === 'validation' ? { customer: 'مشتری موردنظر یافت نشد.', amount: 'مبلغ معامله باید مثبت باشد.', moznea: 'مظنه باید مثبت باشد.', gid: 'شناسهٔ معاملهٔ گنجینه نامعتبر است.' } : {};
    const fieldErr = k => errs[k] ? `<span class="field-error" role="alert">${esc(errs[k])}</span>` : '';
    return `<div class="panel"><div class="panel-head"><div><h2>ثبت معاملهٔ جدید</h2><p>همهٔ مبالغ به ریال ذخیره می‌شوند؛ واحد انتخابی فقط برای ورود و نمایش است.</p></div><button type="button" class="ghost sm" ${act('close-form')}>بستن</button></div><div class="padded">
      <form data-form="trade" novalidate class="entryform">
        <div class="form-grid">
          <label class="field">مشتری<select name="customer" required><option value="">انتخاب مشتری…</option>${SYN.customers.map(c => `<option value="${esc(c.code)}">${esc(c.code)} · ${esc(c.name)}</option>`).join('')}</select>${fieldErr('customer')}<span class="help">انتخاب از پرونده‌های موجود؛ ساخت مشتری جدید فقط از «مدیریت مشتریان».</span></label>
          <label class="field">جهت معامله<select name="direction" required><option value="">انتخاب کنید…</option><option value="CompanySale">فروش شرکت</option><option value="CompanyPurchase">خرید شرکت</option></select></label>
          <label class="field">نوع معامله<select name="kind" required><option value="">انتخاب کنید…</option><option value="InsideGanjineh">داخل گنجینه</option><option value="OutsideGanjineh">خارج گنجینه</option></select></label>
          <label class="field">مبلغ<input name="amount" inputMode="decimal" required placeholder="مثلاً ۲۰۰۰۰۰۰۰۰۰">${fieldErr('amount')}<span class="help">ارقام فارسی/عربی پذیرفته و نرمال می‌شوند.</span></label>
          <label class="field">واحد مبلغ<select name="unit" required><option value="irr">ریال</option><option value="toman">تومان</option></select></label>
          <label class="field">مظنه (اختیاری)<input name="moznea" inputMode="decimal" placeholder="برای ارزش‌گذاری لازم است">${fieldErr('moznea')}<span class="help">در صورت ثبت، ارزش‌گذاری پس از تأیید محاسبه می‌شود.</span></label>
          <label class="field">شناسهٔ معاملهٔ گنجینه (اختیاری)<input name="ganjinehTradeId" dir="ltr" placeholder="مثلاً 000123456789">${fieldErr('gid')}<span class="help">شناسهٔ اصلی گنجینه؛ صفرهای ابتدایی حفظ می‌شود. بدون شناسه، اعلامیهٔ مشابه به بررسی انسانی می‌رود.</span></label>
          <label class="field">منشأ ثبت معامله<input name="source" required placeholder="اعلامیهٔ کتبی/شفاهی، مرجع و زمان">${fieldErr('source')}<span class="help">متن آزاد؛ اعلامیهٔ صریح معامله لازم است.</span></label>
        </div>
        <p class="note">این ثبت فقط «پیش‌نویس» می‌سازد؛ تعهد، تخصیص یا ثبت کیمیا ایجاد نمی‌شود. تأیید باید توسط کارمند دیگری انجام شود.</p>
        <div class="form-actions"><button type="submit" class="primary">ثبت پیش‌نویس</button><button type="button" ${act('close-form')}>انصراف</button></div>
      </form></div></div>`;
  }

  function tradeDetailPanel(t, roleId, canWrite) {
    const st = TRADE_STATUS[t.status];
    const creator = t.createdById === roleId;
    const step = tradeStep(t.status);
    const actions = [];
    if (canWrite && t.status === 'draft') {
      actions.push(`<button type="button" ${act('notice', 'data-message="پیش‌نویس ویرایش‌شده ذخیره شد (نمونه)."')}>ویرایش پیش‌نویس</button>`);
      actions.push(`<button type="button" class="primary" ${act('notice', 'data-message="معامله برای تأیید ارسال شد."')}>ارسال برای تأیید</button>`);
      actions.push(`<button type="button" class="danger" ${act('approval', `data-action="رد معامله" data-subject="${esc(t.id)} · ${esc(t.name)}"`)}>رد پیش‌نویس</button>`);
    }
    if (canWrite && t.status === 'pending_approval') {
      if (creator) actions.push(`<button type="button" class="primary" disabled title="ثبت‌کننده نمی‌تواند معاملهٔ خود را تأیید کند">تأیید معامله</button>`);
      else actions.push(`<button type="button" class="primary" ${act('approval', `data-action="تأیید معامله" data-subject="${esc(t.id)} · ${esc(t.name)} · ${toman(t.amountIrr)}" data-different="1"`)}>تأیید معامله</button>`);
      actions.push(`<button type="button" class="danger" ${act('approval', `data-action="رد معامله" data-subject="${esc(t.id)} · ${esc(t.name)}"`)}>رد معامله</button>`);
      if (creator) actions.push(`<p class="help mb0">ثبت‌کننده نمی‌تواند معاملهٔ خود را تأیید کند؛ کارمند دیگری باید تأیید یا رد کند.</p>`);
    }
    if (canWrite && t.status === 'approved') {
      actions.push(`<button type="button" class="primary" ${act('open-form', 'data-form="valuation"')}>محاسبه و ثبت ارزش‌گذاری</button>`);
    }
    if (canWrite && t.status === 'valued') {
      actions.push(`<button type="button" class="primary" ${act('approval', `data-action="ایجاد تعهد" data-subject="${esc(t.id)} · وزن ${esc(t.weight || '')} گرم"`)}>ایجاد تعهد</button>`);
    }
    if (canWrite && t.status === 'obligation_created') {
      actions.push(`<button type="button" class="primary" ${act('approval', `data-action="ثبت در کیمیا (ماک)" data-subject="${esc(t.id)} · تعهد ${esc(t.obligation.id)}"`)}>ثبت در کیمیا (ماک)</button>`);
    }
    if (canWrite && ['unknown', 'failed'].includes(t.status)) {
      actions.push(`<button type="button" ${act('notice', 'data-message="نتیجهٔ ثبت از همان کلید پایدار دوباره خوانده شد (نمونه)."')}>بررسی دوبارهٔ نتیجه</button>`);
    }

    const valuationBlock = (t.status === 'approved' && S.form === 'valuation') ? `<div class="subpanel" aria-label="ارزش‌گذاری مظنه‌ای">
      <h4>محاسبه و ثبت ارزش‌گذاری</h4>
      <div class="form-grid two-col">
        <label class="field">مظنه (ریال)<input name="valuationMoznea" inputMode="decimal" value="${'100000000'}"></label>
        <label class="field">واحد<select name="valuationUnit"><option value="irr">ریال</option><option value="toman">تومان</option></select></label>
      </div>
      <div class="preview-box"><strong>پیش‌نمایش محاسبه (Q-21 تعریف ب — مصوب ۲۰۲۶-۱۲-۲۴)</strong><p class="small">۲۰٬۰۰۰٬۰۰۰٬۰۰۰ ریال ÷ ۱۰۰٬۰۰۰٬۰۰۰ ریال = ۲۰۰ × ضریب ۴٫۳۳۱۸۰۲ = ۸۶۶٫۳۶۰۴ → خرید مشتری (CompanySale): <b>۸۶۶٫۳۷ گرم</b> · فروش مشتری (CompanyPurchase): <b>۸۶۶٫۳۶ گرم</b></p><p class="help">Q-21/OI-25 مصوب — گرد کردن به نفع مشتری برای هر معامله (نه فقط نیم‌فاصله): فروش شرکت / خرید مشتری (CompanySale) به بالا تا ۲ رقم اعشار؛ خرید شرکت / فروش مشتری (CompanyPurchase) به پایین تا ۲ رقم اعشار؛ مقدار دقیق دو رقمی بدون تغییر؛ مبلغ توافقی بدون تغییر؛ تمام دقت محاسبه تا گام نهایی حفظ می‌شود. Half-up لغو شده است. نسخهٔ فرمول: moznea-v2.</p></div>
      <div class="form-actions"><button type="button" class="primary" ${act('notice', 'data-message="ارزش‌گذاری ثبت شد: وزن ۸۶۶٫۳۷ گرم (Q-21 تعریف ب — خرید مشتری)؛ معامله به وضعیت «ارزش‌گذاری‌شده» رفت."')}>ثبت ارزش‌گذاری</button><button type="button" ${act('close-form')}>انصراف</button></div>
    </div>` : '';

    const obligationBlock = t.obligation ? `<div class="subpanel" aria-label="تعهد ایجادشده">
      <h4>تعهد ایجادشده</h4>
      ${kv([['شناسهٔ تعهد', `<bdi>${esc(t.obligation.id)}</bdi>`], ['سمت', esc(t.obligation.side)], ['مبلغ اصلی', toman(t.obligation.originalIrr)], ['مانده', toman(t.obligation.openIrr)], ['سررسید', `<bdi>${esc(t.obligation.due)} · ۱۸:۰۰ تهران</bdi>`], ['وضعیت', tag(t.obligation.status, 'green')]], 'four')}
      <p class="help">Q-23/AMB-05 مصوب ۲۰۲۶-۱۲-۲۵: سررسید اولیه همان روز تأیید معامله در ساعت ۱۸:۰۰ تهران است (از زمان تأیید ذخیره‌شده محاسبه می‌شود؛ ورودی/بازنویسی تاریخ سررسید وجود ندارد و سررسید به روز بعد منتقل نمی‌شود). مرز ۱۸:۰۰ تهران (C-03)، روزهای تعطیل صریح و قواعد فعلی پس از مهلت بدون تغییر حفظ می‌شوند.</p>
      <p class="help">یک معامله = یک تعهد؛ تعهد فقط از معاملهٔ ارزش‌گذاری‌شده ساخته می‌شود.</p>
    </div>` : '';

    const postingBlock = t.posting ? `<div class="subpanel" aria-label="ثبت ماک کیمیا">
      <h4>ثبت در کیمیا (ماک)</h4>
      ${kv([['وضعیت', tag('دو مرجع تأیید شد', 'green')], ['مرجع ناشفاف A', `<bdi class="bdi-box">${esc(t.posting.refA)}</bdi>`], ['مرجع ناشفاف B', `<bdi class="bdi-box">${esc(t.posting.refB)}</bdi>`], ['زمان ثبت', esc(t.posting.at)]], 'four')}
      <p class="note">این نسخه فقط کیمیای ماک است؛ هیچ وجه واقعی جابه‌جا نمی‌شود و ثبت پس از نتیجهٔ نامعلوم با همان کلید پایدار و «جستجو پیش از تلاش دوباره» پیگیری می‌شود.</p>
    </div>` : '';

    const history = `<details class="subpanel"><summary>سابقهٔ تغییرات (append-only)</summary>
      <ul class="timeline">
        <li class="ok"><strong>ثبت پیش‌نویس</strong><small>${esc(t.createdAt)} · ${esc(t.createdBy)}</small></li>
        ${t.approvedBy ? `<li class="ok"><strong>تأیید کارمند دیگر</strong><small>${esc(t.approvedAt || '')} · ${esc(t.approvedBy)}</small></li>` : ''}
        ${t.weight ? `<li class="ok"><strong>ارزش‌گذاری</strong><small>وزن ${esc(t.weight)} گرم · فرمول ${esc(t.formula || 'moznea-v2')}</small></li>` : ''}
        ${t.obligation ? `<li class="ok"><strong>ایجاد تعهد ${esc(t.obligation.id)}</strong><small>سمت ${esc(t.obligation.side)}</small></li>` : ''}
        ${t.posting ? `<li class="ok"><strong>ثبت ماک کیمیا</strong><small>${esc(t.posting.at)} · ${esc(t.posting.refA)} / ${esc(t.posting.refB)}</small></li>` : ''}
        ${t.rejectReason ? `<li><strong>رد</strong><small>${esc(t.rejectReason)}</small></li>` : ''}
      </ul>
    </details>`;

    const finalImmutableNotice = ['approved', 'valued', 'obligation_created', 'posting_pending', 'posted', 'unknown', 'failed'].includes(t.status) ? `<div class="note" role="note"><span class="note-icon">◈</span>این معامله تأیید شده و نهایی است؛ اصلاح یا لغو پس از تأیید مجاز نیست (Q-05 مصوب ۲۰۲۶-۱۲-۲۴).</div>` : '';

    return `<section class="panel" aria-label="جزئیات معامله"><div class="panel-head"><div><h2>معاملهٔ <bdi>${esc(t.id)}</bdi> · ${esc(t.name)}</h2><p><bdi>${esc(t.customer)}</bdi> · ${DIRECTION[t.direction]} · ${KIND[t.kind]} · ثبت ${esc(t.createdAt)}</p></div>${tag(st.label, st.cls)}</div><div class="padded">
      ${t.status === 'rejected' ? `<p class="error" role="alert">دلیل رد: ${esc(t.rejectReason || '—')}</p>` : stepper(TRADE_STEPS, step, t.status === 'rejected')}
      ${kv([['مبلغ', toman(t.amountIrr), rial(t.amountIrr)], ['مظنه', t.mozneaIrr ? toman(t.mozneaIrr) : 'ثبت نشده'], ['وزن طلا (۲ رقم اعشار)', t.weight ? `<bdi>${esc(t.weight)} گرم</bdi>` : '—', t.weight ? 'وضعیت: ' + esc(t.weightState || '') : ''], ['شناسهٔ گنجینه', t.gid ? `<bdi class="bdi-box">${esc(t.gid)}</bdi>` : 'ندارد'], ['منشأ ثبت', esc(t.source)], ['ثبت‌کننده', esc(t.createdBy)], ['تأییدکننده', t.approvedBy ? esc(t.approvedBy) : '—', t.approvedAt ? esc(t.approvedAt) : ''], ['نسخه', fa(1)]])}
      <div class="form-actions">${actions.join('')}</div>
      ${S.variant === 'validation' && S.form === 'valuation' ? '' : ''}
      ${valuationBlock}${obligationBlock}${postingBlock}${history}${finalImmutableNotice}
    </div></section>`;
  }

  function screenCredit() {
    if (S.variant === 'loading') return loadingBlock();
    if (S.variant === 'error') return errorBlock();
    if (S.variant === 'permission') return permissionBlock('پروندهٔ اعتباری مشتری در «مدیریت مشتریان» و فقط برای نقش‌های مجاز نمایش داده می‌شود.');
    if (S.variant === 'empty') return pageHead('مدیریت مشتریان', 'اعتبار مشتری', 'سقف بدهی، مصرف، باقی‌مانده و تاریخچهٔ تغییرات سقف.', '') + emptyBlock('اعتباری برای این مشتری ثبت نشده است', 'سقف بدهی هنوز تعیین نشده است؛ مقدار نامشخص هرگز صفر یا نامحدود فرض نمی‌شود.');
    const c = SYN.credit;
    const unknown = S.variant === 'pending';
    const over = S.variant === 'validation';
    const consumed = over ? 54000000000 : c.consumedIrr;
    const remaining = over ? 0 : c.remainingIrr;
    const ceiling = c.ceilingIrr;
    const tabs = ['اطلاعات مشتری', 'گروه‌های تلگرام', 'نمایندگان مجاز', 'مانده حساب', 'اعتبار مشتری', 'تاریخچه عملیات', 'سوابق تغییرات', 'تراکنش‌ها', 'بایگانی رسید', 'مغایرت‌ها', 'تحویل خلاصه'];
    return pageHead('مدیریت مشتریان', 'شرکت زرین‌مهر', 'کد کیمیا 10012 · پروندهٔ محرمانهٔ مشتری', `<span class="tag green">فعال</span>`)
      + successBanner()
      + `<div class="panel"><div class="padded">
        <div class="cm-tabs" role="tablist">${tabs.map(t => `<button type="button" role="tab" aria-selected="${t === 'اعتبار مشتری'}" ${act('notice', `data-message="این زبانه در نمونهٔ طراحی فعال نیست؛ صفحهٔ «اعتبار مشتری» باز است."`)}>${t}</button>`).join('')}</div>
        ${pendingBanner()}
        <div class="stat-grid">
          <div class="stat"><span>سقف بدهی</span><strong>${toman(ceiling)}</strong><small>${rial(ceiling)} · تعیین‌شده با تأیید مستقل</small></div>
          <div class="stat ${unknown ? 'warn' : ''}"><span>مصرف‌شده (بدهی معتبر جاری)</span><strong>${unknown ? tag('نامشخص', 'amber') : toman(consumed)}</strong><small>${unknown ? 'منبع معتبر در دسترس نیست' : 'شامل تعهدات معتبر هر دو کانال بدون شمارش دوباره'}</small></div>
          <div class="stat ${unknown ? 'warn' : over ? 'danger' : ''}"><span>باقی‌مانده</span><strong>${unknown ? tag('نامشخص', 'amber') : over ? tag('عبور از سقف', 'danger') : toman(remaining)}</strong><small>${unknown ? 'هرگز صفر یا نامحدود فرض نمی‌شود' : over ? 'مازاد مصرف: ' + toman(consumed - ceiling) : 'سقف منهای مصرف'}</small></div>
          <div class="stat"><span>منبع و زمان داده</span><strong>کیمیا</strong><small>${unknown ? 'از تاریخ: نامشخص' : 'از تاریخ: ' + c.asOf}</small></div>
        </div>
        ${unknown ? `<p class="note warn" role="status"><span class="note-icon">◈</span>ماندهٔ اعتبار از منبع معتبر در دسترس نیست (<span class="bdi-box">${esc('balance_source_unavailable')}</span>). تصمیم‌های افزایش بدهی تا مشخص‌شدن وضعیت به بررسی/توقف می‌روند و هرگز خودکار تأیید نمی‌شوند؛ پرداخت و بازپرداخت همچنان مجاز است.</p>` : ''}
        ${over ? `<p class="error" role="alert">مصرف از سقف عبور کرده است. افزایش بدهی جدید مسدود/نیازمند بررسی است؛ پرداخت، بازپرداخت و تهاتر بخش آزاد هرگز به‌خاطر سقف مسدود نمی‌شود.</p>` : ''}
        <p class="note">منبع مرجع ماندهٔ مشتری در اختلاف «کیمیا» است. سقف فقط با اقدام تأییدشده تعیین می‌شود؛ رزروها و معرفی حساب‌ها بدهی محسوب نمی‌شوند و «امتیاز اعتباری» در این نسخه نمایش داده نمی‌شود. <b>حداقل اعتبار</b> یک محدودیت جداگانه است و به‌عنوان سقف بدهی استفاده نمی‌شود.</p>
        <div class="split">
          <section class="subpanel" aria-label="تعیین سقف بدهی">
            <h3>تعیین سقف بدهی</h3>
            <p class="help">فقط نقش‌های مجاز؛ ثبت نهایی نیازمند تأیید مستقل تلگرام است.</p>
            <form data-form="credit" novalidate>
              <div class="form-grid two-col">
                <label class="field">سقف فعلی<input value="${fa(Math.round(ceiling / 10))} تومان" disabled></label>
                <label class="field">سقف جدید (تومان)<input name="ceilingToman" inputMode="numeric" placeholder="مثلاً 6000000000" required>${S.variant === 'validation' ? '<span class="field-error" role="alert">سقف جدید باید عددی مثبت باشد.</span>' : ''}<span class="help">معادل ریالی: ۶۰٬۰۰۰٬۰۰۰٬۰۰۰ ریال (نمونه)</span></label>
              </div>
              <label class="field">دلیل تغییر (توضیح)<textarea name="reason" rows="2" placeholder="مثلاً بازبینی سقف فصلی"></textarea></label>
              <div class="form-actions"><button type="button" ${act('notice', 'data-message="پیش‌نمایش تغییر سقف آماده شد؛ برای ثبت تأیید مستقل لازم است."')}>پیش‌نمایش تغییر</button><button type="button" class="primary" ${act('approval', `data-action="تعیین سقف بدهی" data-subject="شرکت زرین‌مهر (10012) · سقف جدید"`)}>ثبت با تأیید مستقل</button></div>
            </form>
          </section>
          <section class="subpanel" aria-label="تاریخچهٔ سقف بدهی">
            <h3>سابقهٔ تغییر سقف</h3>
            <div class="table"><table class="r-table"><thead><tr><th>زمان</th><th>سقف جدید</th><th>سقف قبلی</th><th>دلیل</th><th>تأییدکننده</th><th>نسخه</th></tr></thead><tbody>
              ${c.history.map(h => `<tr><td data-l="زمان">${esc(h.at)}</td><td data-l="سقف جدید"><bdi>${toman(h.toIrr)}</bdi></td><td data-l="سقف قبلی">${h.fromIrr ? toman(h.fromIrr) : '—'}</td><td data-l="دلیل">${esc(h.reason)}</td><td data-l="تأییدکننده">${esc(h.by)}</td><td data-l="نسخه">${fa(h.version)}</td></tr>`).join('')}
            </tbody></table></div>
          </section>
        </div>
      </div></div>`;
  }

  function screenNetting() {
    if (S.variant === 'loading') return loadingBlock();
    if (S.variant === 'error') return errorBlock();
    if (S.variant === 'permission') return permissionBlock('تهاتر مطالبات فقط برای نقش‌های مجاز نمایش داده می‌شود.');
    if (S.variant === 'empty') return pageHead('مدیریت و پایش', 'تهاتر مطالبات', SCREEN_META.netting.title, '') + emptyBlock('پیشنهاد تهاتری ثبت نشده است', 'برای شروع، تعهد باز مشتری را انتخاب کنید تا بخش آزاد قابل تهاتر محاسبه شود.');
    const n = SYN.netting;
    const sel = n.proposals.find(p => p.id === S.selectedNetting) || n.proposals[0];
    const invalid = S.variant === 'validation';
    const totalShare = n.rows.reduce((s, r) => s + r.share, 0);
    return pageHead('مدیریت و پایش', 'تهاتر مطالبات', 'تهاتر دستی فقط برای بخش آزاد تعهدات؛ با توافق دو طرف و تأیید مستقل. اصل تعهدات و مبلغ معرفی‌شده حفظ می‌شوند.', `<button type="button" class="primary" ${act('notice', 'data-message="فرم پیشنهاد تازه باز شد (نمونه)."')}>ساخت پیشنهاد تهاتر</button>`)
      + successBanner() + pendingBanner()
      + `<div class="metrics"><article><span>پیشنهادهای باز</span><strong>${fa(2)}</strong></article><article><span>آمادهٔ تأیید</span><strong>${fa(1)}</strong></article><article><span>اعمال‌شدهٔ این ماه</span><strong>${fa(3)}</strong></article><article><span>بخش آزاد قابل تهاتر (نمونه)</span><strong>${toman(totalShare)}</strong></article></div>
      <div class="panel"><div class="panel-head"><h2>پیشنهادهای تهاتر</h2></div><div class="padded"><div class="table"><table class="r-table"><thead><tr><th>پیشنهاد</th><th>طرف اول</th><th>طرف دوم</th><th>بخش آزاد</th><th>وضعیت</th><th>نسخه</th><th>آخرین تغییر</th><th>عملیات</th></tr></thead><tbody>
        ${n.proposals.map(p => `<tr class="${p.id === sel.id ? 'is-selected' : ''}"><td data-l="پیشنهاد"><bdi>${esc(p.id)}</bdi></td><td data-l="طرف اول"><bdi>${esc(p.customer)}</bdi> · ${esc(p.name)}</td><td data-l="طرف دوم"><bdi>${esc(p.counterpart)}</bdi> · ${esc(p.counterpartName)}</td><td data-l="بخش آزاد">${toman(p.freeIrr)}</td><td data-l="وضعیت">${tag(p.status, p.status === 'اعمال‌شده' ? 'green' : p.status === 'ردشده' ? 'danger' : 'amber')}</td><td data-l="نسخه">${fa(p.version)}</td><td data-l="آخرین تغییر">${esc(p.at)}</td><td data-l="عملیات"><button type="button" class="sm" ${act('select-netting', `data-id="${p.id}"`)}>مشاهده</button></td></tr>`).join('')}
      </tbody></table></div></div></div>
      <div class="panel"><div class="panel-head"><div><h2>ساخت و تکمیل پیشنهاد <bdi>${esc(sel.id)}</bdi></h2><p>${esc(sel.name)} ← ${esc(sel.counterpartName)} · وضعیت: ${esc(sel.status)}</p></div>${tag('فقط بخش آزاد', 'gold')}</div><div class="padded">
        <p class="note">بخش آزاد = تعهد منهای مبلغ معرفی‌شده و منهای رزرو/دستور فعال. «مبلغ معرفی‌شده» هرگز وارد تهاتر نمی‌شود (BR-06).</p>
        <div class="table"><table class="r-table"><thead><tr><th>تعهد</th><th>سمت</th><th>مبلغ اصلی</th><th>مبلغ معرفی‌شده (خارج از تهاتر)</th><th>دستور/رزرو فعال</th><th>بخش آزاد</th><th>سهم پیشنهادی (تومان)</th><th>تعهد مقابل</th></tr></thead><tbody>
          ${n.rows.map((r, i) => `<tr><td data-l="تعهد"><bdi>${esc(r.id)}</bdi></td><td data-l="سمت">${esc(r.side)}</td><td data-l="مبلغ اصلی">${toman(r.originalIrr)}</td><td data-l="مبلغ معرفی‌شده">${r.introducedIrr ? toman(r.introducedIrr) : '—'}</td><td data-l="دستور/رزرو فعال">${r.activeIrr ? toman(r.activeIrr) : '—'}</td><td data-l="بخش آزاد"><strong>${toman(r.freeIrr)}</strong></td><td data-l="سهم پیشنهادی"><input name="share${i}" inputMode="numeric" value="${fa(r.share / 10)}" ${invalid && i === 1 ? 'aria-invalid="true" style="border-color:var(--danger)"' : ''}></td><td data-l="تعهد مقابل"><select name="counter${i}">${options([['', 'بدون پیوند'], ['OB-3101', 'OB-3101 · آفتاب‌رایان'], ['OB-3102', 'OB-3102 · نادر'], ['OB-3103', 'OB-3103 · زرین‌مهر']], r.counter)}</select></td></tr>`).join('')}
        </tbody></table></div>
        ${invalid ? `<p class="error" role="alert">سهم پیشنهادی ردیف دوم از بخش آزاد تعهد بیشتر است؛ جمع پیشنهاد نمی‌تواند از بخش آزاد عبور کند.</p>` : ''}
        ${S.variant === 'validation' ? '' : ''}
        <div class="row between"><p class="help">جمع سهم پیشنهادی: <strong>${toman(totalShare)}</strong> · سقف بخش آزاد: ${toman(15000000000)}</p><button type="button" class="primary" ${act('approval', `data-action="ثبت پیشنهاد تهاتر" data-subject="${esc(sel.id)} · بخش آزاد ${toman(sel.freeIrr)}"`)}>ثبت پیشنهاد</button></div>
        <div class="split mt12">
          <section class="subpanel" aria-label="شاهد توافق طرفین">
            <h3>شاهد توافق دو طرف (قالب در انتظار Q-12)</h3>
            <p class="note pending mb8">قالب شاهد توافق هنوز تصویب نشده است. این فیلدها فقط جای‌نگهدار طراحی‌اند و مقدار پیش‌فرض ندارند.</p>
            <div class="form-grid two-col">
              <label class="field">طرف اول — نوع شاهد<select disabled><option>پس از ابلاغ Q-12</option></select></label>
              <label class="field">طرف اول — شناسه/ارجاع شاهد<input disabled placeholder="—"></label>
              <label class="field">طرف دوم — نوع شاهد<select disabled><option>پس از ابلاغ Q-12</option></select></label>
              <label class="field">طرف دوم — شناسه/ارجاع شاهد<input disabled placeholder="—"></label>
            </div>
            <p class="help">هر دو طرف باید توافق خود را ثبت کنند؛ تأیید مستقل مجزا الزامی است.</p>
          </section>
          <section class="subpanel" aria-label="تعهدات اصلی حفظ‌شده">
            <h3>تعهدات اصلی (بدون تغییر)</h3>
            <div class="table"><table class="r-table"><thead><tr><th>تعهد</th><th>مبلغ اصلی</th><th>مانده</th><th>ارجاع تهاتر</th></tr></thead><tbody>${n.preserved.map(p => `<tr><td data-l="تعهد"><bdi>${esc(p.id)}</bdi></td><td data-l="مبلغ اصلی">${toman(p.originalIrr)}</td><td data-l="مانده">${toman(p.openIrr)}</td><td data-l="ارجاع تهاتر"><bdi>${esc(p.ref)}</bdi></td></tr>`).join('')}</tbody></table></div>
            <div class="form-actions"><button type="button" ${act('approval', `data-action="ثبت توافق طرفین" data-subject="${esc(sel.id)}"`)}>ثبت توافق</button><button type="button" class="primary" ${act('approval', `data-action="اعمال تهاتر" data-subject="${esc(sel.id)} · ${toman(sel.freeIrr)}" data-different="1"`)}>اعمال تهاتر</button></div>
          </section>
        </div>
      </div></div>`;
  }

  function screenShares() {
    if (S.variant === 'loading') return loadingBlock();
    if (S.variant === 'error') return errorBlock();
    if (S.variant === 'empty') return pageHead('صف بررسی فیش', 'سهم‌های چندتعهدی فیش', SCREEN_META.shares.context, '') + emptyBlock('سهم چندتعهدی برای این فیش ثبت نشده است', 'فیش‌های یک‌تعهدی از مسیر موجود تطبیق و ثبت می‌شوند.');
    const d = SYN.shares;
    const mismatch = S.variant === 'validation';
    const sum = mismatch ? 9500000000 : d.rows.reduce((a, r) => a + r.shareIrr, 0);
    return pageHead('صف بررسی فیش', 'سهم‌های چندتعهدی فیش', 'یک فیش، یک جفت سند؛ سهم‌ها جمعاً برابر مبلغ ناخالص فیش هستند و مانده هر تعهد فقط یک‌بار کاهش می‌یابد.', '')
      + successBanner()
      + `<div class="panel"><div class="panel-head"><div><h2>فیش ۱۰۴۲ · مشتری <bdi>10012</bdi> · ${esc('شرکت زرین‌مهر')}</h2><p>مدرک: تصویر فیش بانکی · وضعیت تطبیق: ${tag('تطبیق‌شده', 'green')}</p></div>${tag('ثبت‌نشده', 'amber')}</div><div class="padded">
        ${contextCrumb('صف بررسی فیش › فیش ۱۰۴۲ › سهم‌های تعهدات')}
        <div class="stat-grid">
          <div class="stat"><span>مبلغ ناخالص فیش</span><strong>${toman(d.grossIrr)}</strong><small>${rial(d.grossIrr)}</small></div>
          <div class="stat"><span>مجموع سهم‌های تعهدات</span><strong>${toman(sum)}</strong><small>${mismatch ? tag('نابرابر با مبلغ فیش', 'danger') : tag('برابر با مبلغ ناخالص', 'green')}</small></div>
          <div class="stat"><span>تعداد تعهدات</span><strong>${fa(d.rows.length)}</strong><small>همه از یک مشتری</small></div>
          <div class="stat"><span>اسناد کیمیا</span><strong>یک جفت</strong><small>ثبت یک‌بار برای کل فیش</small></div>
        </div>
        ${mismatch ? `<p class="error" role="alert">مجموع سهم‌ها با مبلغ ناخالص فیش برابر نیست؛ اختلاف ۵۰٬۰۰۰٬۰۰۰ تومان. ثبت تا اصلاح یا ارجاع به بررسی ممکن نیست.</p>` : ''}
        <div class="table"><table class="r-table"><thead><tr><th>تعهد</th><th>سمت</th><th>سررسید</th><th>مبلغ اصلی</th><th>مانده پیش از ثبت</th><th>سهم این فیش</th><th>وضعیت سهم</th></tr></thead><tbody>
          ${d.rows.map(r => `<tr><td data-l="تعهد"><bdi>${esc(r.id)}</bdi></td><td data-l="سمت">${esc(r.side)}</td><td data-l="سررسید"><bdi>${esc(r.due)}</bdi></td><td data-l="مبلغ اصلی">${toman(r.originalIrr)}</td><td data-l="مانده پیش از ثبت">${toman(r.openIrr)}</td><td data-l="سهم این فیش"><strong>${toman(r.shareIrr)}</strong></td><td data-l="وضعیت سهم">${tag(r.state, 'amber')}</td></tr>`).join('')}
        </tbody></table></div>
        <p class="note">این فیش با یک جفت سند ماک ثبت می‌شود و سهم‌ها جمعاً برابر مبلغ ناخالص‌اند. مازاد بر مجموع تعهدات از مسیر تقسیم موجود («سهم عادی / سهم مازاد») می‌رود و هیچ سهمی دوباره مصرف نمی‌شود.</p>
        <div class="form-actions"><button type="button" class="primary" ${act('approval', 'data-action="ثبت سهم‌های فیش" data-subject="فیش ۱۰۴۲ · ۳ سهم · ۱٬۰۰۰٬۰۰۰٬۰۰۰ تومان"')} ${mismatch ? 'disabled' : ''}>ثبت جفت سند و اعمال سهم‌ها</button><button type="button" ${act('notice', 'data-message="فیش برای بررسی بیشتر به پروندهٔ تقسیم ارجاع شد (نمونه)."')}>ارجاع به بررسی</button></div>
        <p class="help">کنترل‌های موجود صف بررسی (ویرایش فیلد، تأیید واریزکننده، واگذاری و …) بدون تغییر باقی می‌مانند.</p>
      </div></div>`;
  }

  function screenAllocation() {
    if (S.variant === 'loading') return loadingBlock();
    if (S.variant === 'error') return errorBlock();
    if (S.variant === 'permission') return permissionBlock('تخصیص برای نقش‌های مجاز فعال است.');
    if (S.variant === 'empty') return pageHead('درخواست‌های حساب', 'پیش‌نمایش و ویرایش تخصیص', 'پیش‌نمایش طرح، ویرایش دستی سهم‌ها، ثبت نسخه و اجرای مجدد روی مانده‌های آزاد.', '') + emptyBlock('سهم واجد شرایطی پیدا نشد', 'همهٔ پرداخت‌کنندگان خارج از محدودیت یا فاقد ظرفیت آزاد هستند؛ دلایل هر نامزد در فهرست زیر نمایش داده می‌شود.');
    const a = SYN.allocation;
    const conflict = S.variant === 'validation';
    const edit = S.allocationEdit || S.variant === 'form';
    const totalShare = a.payers.reduce((s, p) => s + p.shareIrr, 0);
    const rowsHtml = a.payers.map((p, i) => {
      const rowInvalid = conflict && i === 0;
      return `<tr class="${rowInvalid ? 'is-warn' : ''}"><td data-l="پرداخت‌کننده"><bdi>${esc(p.code)}</bdi> · ${esc(p.name)}</td>
        <td data-l="سهم پیشنهادی">${edit ? `<input name="share${i}" inputMode="numeric" value="${fa(p.shareIrr / 10)}" aria-label="سهم ${esc(p.name)}" ${rowInvalid ? 'aria-invalid="true"' : ''}>` : `<strong>${toman(p.shareIrr)}</strong>`}${rowInvalid ? `<span class="field-error" role="alert">سهم از ظرفیت آزاد پرداخت‌کننده و سقف درخواست بیشتر است.</span>` : ''}</td>
        <td data-l="ظرفیت آزاد پرداخت‌کننده">${toman(p.freeIrr)}</td>
        <td data-l="ظرفیت حساب مقصد">${toman(p.destCapacityIrr)}</td>
        <td data-l="دلیل">${tag(p.reason, p.state === 'خطا' ? 'amber' : 'green')}</td>
        <td data-l="وضعیت">${p.state === 'خطا' ? tag('خارج از طرح', 'amber') : tag('معتبر', 'green')}</td></tr>`;
    }).join('');
    return pageHead('درخواست‌های حساب', 'پیش‌نمایش و ویرایش تخصیص', 'پیش‌نمایش طرح با دلایل و ظرفیت باقی‌مانده، ویرایش دستی، تشخیص نسخهٔ کهنه و اجرای مجدد روی مانده‌های آزاد.', `<span class="pill gold">درخواست ۵۰۱</span>`)
      + successBanner() + pendingBanner()
      + `<div class="panel"><div class="panel-head"><div><h2>درخواست ۵۰۱ · ${esc('شرکت آفتاب‌رایان')} ← ${esc('شرکت زرین‌مهر')}</h2><p>مبلغ درخواست ${toman(a.amountIrr)} · سررسید مؤثر <bdi>${esc(a.effectiveDue)}</bdi></p></div>${tag('تأییدشده', 'green')}</div><div class="padded">
        <div class="split">
          <section class="subpanel" aria-label="معیارهای تخصیص">
            <h3>معیارهای تخصیص <span class="pill gold">نسخهٔ ${esc(a.criteriaVersion)}</span></h3>
            <p class="help">ترتیب معیارها توسط مدیر انتخاب شده و با تأیید مستقل نسخه‌بندی می‌شود؛ این ترتیب از پاسخ سرور خوانده می‌شود.</p>
            <ol class="chips" style="padding-inline-start:18px">${a.criteria.map(c => `<li class="chip on">${esc(c)}</li>`).join('')}</ol>
            <div class="form-actions"><button type="button" ${act('notice', 'data-message="ویرایش معیارها فقط برای مدیر/مالک مجاز است (نمونه)."')}>ویرایش معیارها</button><button type="button" ${act('notice', 'data-message="تغییرات معیار پیش‌نمایش شد؛ ثبت نیازمند تأیید مستقل است."')}>پیش‌نمایش تغییر معیارها</button></div>
            <p class="help">هدف مصوب: حداکثر پوشش با کمترین تعداد پرداخت در چارچوب معیارها. اجرای مجدد فقط روی مانده‌های آزاد و با حفظ دستورهای قبلی.</p>
          </section>
          <section class="subpanel" aria-label="خلاصهٔ طرح">
            <h3>خلاصهٔ طرح <span class="pill gold">P-77 · نسخهٔ ${fa(a.planVersion)}</span></h3>
            ${kv([['ظرفیت آزاد درخواست', toman(a.freeIrr)], ['جمع سهم‌های طرح', toman(totalShare)], ['باقی‌مانده پس از رزرو پیشنهادی', toman(a.freeIrr - totalShare)], ['نسخهٔ معیارها', esc(a.criteriaVersion)]], 'two')}
            <p class="help">ویرایش دستی فقط در محدودهٔ ظرفیت آزاد پرداخت‌کننده، ظرفیت حساب مقصد، محدودیت‌های درخواست و سیاست‌های فعال مجاز است.</p>
          </section>
        </div>
        ${conflict ? `<p class="error" role="alert">نسخهٔ طرح یا مانده‌های آزاد تغییر کرده است (۴۰۹). پیش‌نمایش تازه بگیرید؛ ویرایش روی نسخهٔ کهنه ذخیره نمی‌شود.</p>` : ''}
        <div class="row between mt12"><h3>ردیف‌های طرح</h3><div class="actions-row"><button type="button" class="sm" ${act('toggle-edit')}>${edit ? 'پایان ویرایش' : 'ویرایش دستی سهم‌ها'}</button><button type="button" class="sm" ${act('notice', 'data-message="طرح دوباره فقط روی مانده‌های آزاد محاسبه شد؛ دستورهای قبلی حفظ شدند (نمونه)."')}>اجرای مجدد روی مانده‌های آزاد</button></div></div>
        <div class="table"><table class="r-table"><thead><tr><th>پرداخت‌کننده</th><th>سهم پیشنهادی</th><th>ظرفیت آزاد پرداخت‌کننده</th><th>ظرفیت حساب مقصد</th><th>دلیل انتخاب</th><th>وضعیت</th></tr></thead><tbody>${rowsHtml}</tbody></table></div>
        <div class="row between mt12"><p class="help">جمع سهم‌ها برابر مبلغ درخواست است؛ دو ظرفیت (ماندهٔ آزاد پرداخت‌کننده و ظرفیت حساب مقصد) هیچ‌گاه دوبار محاسبه نمی‌شوند.</p>
          <div class="actions-row"><button type="button" ${edit ? act('notice', 'data-message="ویرایش پیش‌نمایش ذخیره شد؛ طرح نسخهٔ ۳ شد."') : 'disabled'}>ذخیرهٔ ویرایش</button><button type="button" class="primary" ${act('approval', 'data-action="رزرو تخصیص" data-subject="درخواست ۵۰۱ · طرح P-77 · ۹۰۰٬۰۰۰٬۰۰۰ تومان"')} ${conflict ? 'disabled' : ''}>ثبت رزرو</button></div></div>
        <p class="note">پس از رزرو، دستورها با تأیید مستقل در صف قرار می‌گیرند. ردیف‌های خارج از طرح با دلیل نمایش داده می‌شوند و سهم‌های ذخیره‌شده تا اجرای مجدد حفظ می‌شوند.</p>
      </div></div>`;
  }

  function screenCarryover() {
    if (S.variant === 'loading') return loadingBlock();
    if (S.variant === 'error') return errorBlock();
    if (S.variant === 'empty') return pageHead('بستن روز و موارد زمانی', 'انتقال به روز بعد', 'مرز ۱۸:۰۰ تهران و روزهای تعطیل ثابت است (C-03).', '') + emptyBlock('تعهد قابل انتقالی برای این روز ثبت نشده است', 'پس از ثبت تعهدات روز، انتقال کامل یا جزئی تعهدات بدون قفل فعال انتخاب می‌شود.');
    const c = SYN.carryover;
    const invalid = S.variant === 'validation';
    const selected = c.rows.filter(r => !r.locked && r.transferIrr > 0);
    const total = selected.reduce((s, r) => s + r.transferIrr, 0);
    return pageHead('بستن روز و موارد زمانی', 'انتقال به روز بعد', 'انتخاب انتقال کامل یا جزئی تعهدات به روز بعد؛ تعهد دارای تخصیص فعال قابل انتقال نیست.', `<span class="pill gold">مرز ثابت ۱۸:۰۰ تهران</span>`)
      + successBanner()
      + `<div class="panel"><div class="panel-head"><div><h2>انتخاب تعهدات انتقال</h2><p>روز تسویهٔ تهران: <bdi>${esc(c.day)}</bdi> · مرز ۱۸:۰۰ تهران و روزهای تعطیل بدون تغییر</p></div></div><div class="padded">
        ${contextCrumb('بستن روز › انتقال به روز بعد')}
        <div class="filters"><label>روز تسویهٔ تهران<input value="۱۴۰۴/۱۰/۲۴" aria-label="روز تسویهٔ تهران"></label><div class="form-actions" style="margin:0"><button type="button" ${act('notice', 'data-message="تعهدات روز ۱۴۰۴/۱۰/۲۴ بارگذاری شد (نمونه)."')}>نمایش تعهدات روز</button></div></div>
        ${invalid ? `<p class="error" role="alert">مبلغ انتقال ردیف دوم از ماندهٔ تعهد بیشتر است؛ فقط عددی بین ۱ تا مانده مجاز است.</p>` : ''}
        <div class="table"><table class="r-table"><thead><tr><th>تعهد</th><th>مشتری</th><th>سمت</th><th>مبلغ اصلی</th><th>مانده</th><th>وضعیت انتقال</th><th>مبلغ انتقال (تومان)</th></tr></thead><tbody>
          ${c.rows.map((r, i) => `<tr class="${r.locked ? 'is-warn' : ''}"><td data-l="تعهد"><bdi>${esc(r.id)}</bdi></td><td data-l="مشتری"><bdi>${esc(r.customer)}</bdi> · ${esc(r.name)}</td><td data-l="سمت">${esc(r.side)}</td><td data-l="مبلغ اصلی">${toman(r.originalIrr)}</td><td data-l="مانده">${toman(r.openIrr)}</td><td data-l="وضعیت انتقال">${r.locked ? tag('قفل‌شده — ' + r.lockReason, 'amber') : tag('آزاد', 'green')}</td><td data-l="مبلغ انتقال">${r.locked ? `<input name="transfer${i}" disabled value="۰">` : `<input name="transfer${i}" inputMode="numeric" value="${fa(r.transferIrr / 10)}" aria-label="مبلغ انتقال ${esc(r.id)}" ${invalid && i === 2 ? 'aria-invalid="true" style="border-color:var(--danger)"' : ''}>`}</td></tr>`).join('')}
        </tbody></table></div>
        <p class="note">تعهد دارای دستور/رزرو فعال قفل است و منتقل نمی‌شود؛ انقضای مهلت هرگز به‌خودی‌خود دستور را لغو یا رزرو را آزاد نمی‌کند (B-06). انتقال جزئی فقط از ماندهٔ آزاد تعهد است.</p>
        <div class="split">
          <section class="subpanel" aria-label="خلاصهٔ انتقال">
            <h3>خلاصهٔ انتخاب</h3>
            ${kv([['تعداد تعهد انتخاب‌شده', fa(selected.length)], ['جمع مبلغ انتقال', toman(total)], ['تعهد قفل‌شده', fa(c.rows.filter(r => r.locked).length)]], 'three')}
            <label class="field">دلیل انتقال<input name="carryReason" placeholder="توضیح اختیاری/طبق قرارداد API"></label>
          </section>
          <section class="subpanel" aria-label="پیش‌نمایش و تأیید">
            <h3>پیش‌نمایش اجرای روز بعد</h3>
            <p class="help">اجرای روز بعد با برنامه‌ریز تخصیص روی تعهدات باقی‌مانده (به‌جز بخش منتقل‌شده) پیش‌نمایش می‌شود و با کلید یکتای <span class="bdi-box">carry:…:run</span> ثبت می‌شود.</p>
            <div class="form-actions"><button type="button" ${act('notice', 'data-message="انتخاب انتقال ذخیره شد؛ پیش‌نمایش اجرای روز بعد آماده است."')}>ذخیرهٔ انتخاب انتقال</button><button type="button" ${act('notice', 'data-message="پیش‌نمایش اجرای روز بعد: ۲ تعهد باقی‌مانده، ۱ دستور پیشنهادی (نمونه)."')}>پیش‌نمایش اجرای روز بعد</button><button type="button" class="primary" ${act('approval', 'data-action="تأیید اجرای روز بعد" data-subject="روز ۱۴۰۴/۱۰/۲۴ · جمع انتقال ۴٬۰۰۰٬۰۰۰٬۰۰۰ تومان"')} ${invalid ? 'disabled' : ''}>تأیید اجرای روز بعد</button></div>
          </section>
        </div>
      </div></div>`;
  }

  function screenReallocation() {
    return pageHead('دستورهای پرداخت', 'جابه‌جایی دستور — بازنشسته (Q-08)', 'جابه‌جایی ماندهٔ پرداخت‌نشده به بدهکار دیگر خارج از دامنه است؛ D04A/D04B/D04U و صفحهٔ S-08 بازنشسته‌اند. تخصیص عادی و انتقال همان بدهکار حفظ می‌شود.', '')
      + '<div class="panel"><div class="padded"><p class="note">این صفحه فقط تاریخچهٔ طراحی است و با Q-08 مصوب ۲۰۲۶-۱۲-۲۵ پیاده‌سازی نمی‌شود؛ هیچ کنترل جابه‌جایی در محصول ساخته نمی‌شود.</p></div></div>';
  }

  function screenCollection() {
    if (S.variant === 'loading') return loadingBlock();
    if (S.variant === 'error') return errorBlock();
    return pageHead('صف بررسی فیش', 'گزارش عدم وصول و هم‌ترازی', 'فیش پرداخت معتبر گروه پس از کنترل‌های موجود پرداخت محسوب می‌شود؛ در صورت عدم وصول، اپراتور تا ساعت ۱۸:۰۰ تهران همان روز گزارش می‌دهد؛ اصلاح با سازوکار حسابداری موجود و بدون اثر مالی دوم انجام می‌شود (Q-09 مصوب ۲۰۲۶-۱۲-۲۵).', '')
      + successBanner() + pendingBanner()
      + '<div class="panel"><div class="padded"><div class="stat-grid"><div class="stat"><span>وضعیت پرداخت/وصول</span><strong>نامعلوم</strong><small>هیچ وصول بانکی فرض نمی‌شود</small></div><div class="stat"><span>مهلت گزارش عدم وصول</span><strong>۱۸:۰۰ تهران همان روز</strong><small>EDGE-Q09-2: روز مبنا در صورت ابهام علامت‌گذاری می‌شود</small></div><div class="stat"><span>وضعیت اصلاح</span><strong>در انتظار گزارش</strong><small>سازوکار اصلاح حسابداری موجود؛ بدون اثر مالی دوم</small></div><div class="stat"><span>گزارش دیرهنگام</span><strong>علامت‌گذاری + بررسی هم‌ترازی</strong><small>EDGE-Q09-1: بدون اصلاح یا رد خودکار</small></div></div><p class="note">گزارش عدم وصول فقط توسط اپراتور و با تأیید مستقل ثبت می‌شود؛ هیچ دکمهٔ «تأیید وصول» یا «مهلت اعتراض» وجود ندارد. گزارش دیرهنگام با پرچم و سابقه ثبت و به بررسی هم‌ترازی ارجاع می‌شود.</p></div></div>';
  }

  function screenSurplus() {
    if (S.variant === 'loading') return loadingBlock();
    if (S.variant === 'error') return errorBlock();
    return pageHead('صف بررسی فیش', 'ماندهٔ طلبکار مشتری', 'اضافه‌پرداخت پس از تسویهٔ تعهدات، با تأیید حسابدار به ماندهٔ طلبکار مشتری تبدیل می‌شود؛ بدون تهاتر خودکار، بازپرداخت اختراعی یا تغییر سقف اعتبار (Q-10 مصوب ۲۰۲۶-۱۲-۲۵).', '')
      + successBanner() + pendingBanner()
      + '<div class="panel"><div class="padded"><div class="stat-grid"><div class="stat"><span>بدهی تسویه‌شده</span><strong>۵۰۰٬۰۰۰٬۰۰۰ تومان</strong><small>نمونهٔ مصوب</small></div><div class="stat"><span>پرداخت</span><strong>۵۵۰٬۰۰۰٬۰۰۰ تومان</strong><small>—</small></div><div class="stat"><span>اضافه‌پرداخت</span><strong>۵۰٬۰۰۰٬۰۰۰ تومان</strong><small>—</small></div><div class="stat"><span>ماندهٔ طلبکار مشتری</span><strong>در انتظار تأیید حسابدار</strong><small>بدون گزینه‌های تعیین تکلیف</small></div></div><p class="note">تأیید یا رد با دلیل فقط توسط حسابدار؛ بدون گزینهٔ انتقال/بازپرداخت/تهاتر خودکار و بدون تغییر سقف اعتبار یا حداقل اعتبار.</p><div class="form-actions"><button type="button" class="primary" data-action="approval" data-act="approval" data-action-name="ثبت مانده طلبکار مشتری">ثبت با تأیید حسابدار</button><button type="button" class="sm">رد با دلیل</button></div></div></div>';
  }

  function screenMasking() {
    if (S.variant === 'loading') return loadingBlock();
    if (S.variant === 'error') return errorBlock();
    return pageHead('داشبورد تسویه', 'پیش‌نمایش نسخهٔ طلبکار', 'نسخهٔ ارسالی به طلبکار فقط شش فیلد مصوب را دارد؛ اطلاعات شخصی و داخلی پنهان است؛ اصل مدرک حفظ می‌شود و مدرک اصلی هرگز ارسال نمی‌شود (Q-11 مصوب ۲۰۲۶-۱۲-۲۵).', '')
      + successBanner() + pendingBanner()
      + '<div class="panel"><div class="padded"><p class="note">هیچ انتخابگر سیاست یا سطح نقاب‌گذاری وجود ندارد؛ سیاست ثابت شش‌فیلدی است و خلاصهٔ تجمعی/باقی‌مانده نمایش داده نمی‌شود (C-01).</p><div class="table"><table class="r-table"><thead><tr><th>شماره دستور</th><th>مبلغ</th><th>تاریخ/ساعت بانکی</th><th>وضعیت</th><th>نام بانک</th><th>شماره پیگیری</th></tr></thead><tbody><tr><td data-l="شماره دستور"><bdi dir="ltr">INS-1042</bdi></td><td data-l="مبلغ">۱۰۰٬۰۰۰٬۰۰۰ تومان</td><td data-l="تاریخ/ساعت بانکی">۱۴۰۴/۱۰/۲۳ · ۱۴:۳۰</td><td data-l="وضعیت">ثبت‌شده</td><td data-l="نام بانک">بانک نمونه</td><td data-l="شماره پیگیری"><bdi dir="ltr">TRK-9e12</bdi></td></tr></tbody></table></div><p class="note">اصل مدرک بدون تغییر؛ هویت پرداخت‌کننده، حساب/کارت مبدأ، تلفن و اطلاعات گروه تلگرام حذف شده‌اند؛ نسخهٔ اصلی مدرک در این پیش‌نمایش نمایش داده نمی‌شود.</p></div></div>';
  }

  function screenAuthority() {
    if (S.variant === 'loading') return loadingBlock();
    if (S.variant === 'error') return errorBlock();
    return pageHead('مدیریت و پایش', 'هشدار عدم فعالیت صف', 'مدیر مدت هشدار عدم فعالیت صف را تنظیم می‌کند؛ هشدار فقط اطلاع‌رسانی/سابقه است و مالکیت پرونده را تغییر نمی‌دهد؛ هیچ سقف اختیار مالی یا تأیید دوم بر اساس مبلغ وجود ندارد (Q-14 مصوب ۲۰۲۶-۱۲-۲۵).', '')
      + successBanner() + pendingBanner()
      + '<div class="panel"><div class="panel-head"><div><h2>مدت هشدار عدم فعالیت صف</h2><p>مقدار مثبت به دقیقه یا غیرفعال؛ مقدار پیش‌فرض اختراع نمی‌شود.</p></div><span class="tag amber">پیکربندی‌نشده</span></div><div class="padded"><label class="field">مدت هشدار (دقیقه)<input name="warningMinutes" inputMode="numeric" placeholder="مثلاً ۳۰"></label><div class="form-actions"><button type="button" class="primary">ثبت با تأیید مستقل</button></div><p class="note">هیچ جدول سقف اختیار، حداقل/حداکثر مبلغ یا تأیید دوم مبتنی بر ارزش در این صفحه وجود ندارد؛ D09A بازنشسته است و اختیارات نقش‌ها/تأیید مستقل موجود بدون تغییر می‌مانند.</p></div></div>';
  }

  function screenMembers() {
    if (S.variant === 'loading') return loadingBlock();
    if (S.variant === 'error') return errorBlock();
    if (S.variant === 'permission') return permissionBlock('مشاهدهٔ اعضای گروه برای مالک و اپراتور مجازِ همان گروه است؛ تغییر نقش/دسترسی فقط با اقدام مالک و تأیید مستقل.');
    const canManage = S.role === 'owner';
    const all = SYN.members;
    const rows = S.variant === 'empty' ? [] : all;
    const alerts = S.acked ? 0 : 1;
    const flagged = all.find(m => m.status === 'flagged');
    return pageHead('مدیریت و پایش', 'اعضا و دسترسی گروه', 'اعضای مشاهده‌شدهٔ گروه تلگرام، نقش کارکنان، دسترسی فرستندهٔ مشتری و ثبت نماینده — انتخاب از میان اعضا به‌جای ورود دستی شناسه.', `<span class="pill gold">گروه زرین‌مهر · <bdi class="bdi-box">-1001234567890</bdi></span>`)
      + successBanner()
      + `<div class="panel"><div class="panel-head"><div><h2>اعضای مشاهده‌شده · گروه زرین‌مهر</h2><p>مشتری <bdi>10012</bdi> · آخرین تازه‌سازی فهرست مدیران: ${esc('۱۴۰۴/۱۰/۲۴ ۰۹:۰۰')} · ${fa(rows.length)} عضو</p></div><div class="actions-row">${canManage ? `<button type="button" ${act('notice', 'data-message="فهرست مدیران از تلگرام خوانده و با مشاهدات ادغام شد (نمونه)."')}>به‌روزرسانی فهرست مدیران</button><button type="button" class="primary" ${act('notice', 'data-message="کد عضویت MH-4821 ساخته شد؛ یک‌بارمصرف و ۵ دقیقه معتبر است."')}>ساخت کد عضویت (/member)</button>` : ''}</div></div><div class="padded">
        ${contextCrumb('اتصال گروه‌ها › گروه زرین‌مهر › اعضا و دسترسی')}
        <p class="note">ربات فقط اعضایی را می‌بیند که پیام فرستاده‌اند یا رویداد عضویت/خروج آن‌ها دریافت شده است؛ فهرست کامل نیست. برای دیدن اعضای خاموش، کد <span class="bdi-box">/member</span> را بفرستید تا پس از اجرا برای انتخاب مالک ثبت شوند. <strong>مشاهده به‌معنای مجوز نیست.</strong></p>
        ${S.variant === 'success' || S.notice ? '' : ''}
        <div class="subpanel" aria-label="کد عضویت"><h4>کد عضویت یک‌بارمصرف <span class="pill gold">۵ دقیقه</span></h4>
          <div class="row"><code dir="ltr" class="bdi-box">/member MH-4821</code><button type="button" class="sm" ${act('notice', 'data-message="فرمان /member MH-4821 کپی شد."')}>کپی فرمان</button><span class="help">با حساب عضو در گروه بفرستد؛ عضویت هیچ نقشی اعطا نمی‌کند و فقط در فهرست انتخاب ظاهر می‌شود.</span></div>
        </div>
        ${rows.length === 0 ? emptyBlock('عضوی مشاهده نشده است', 'هنوز پیامی از اعضا دریافت نشده یا رویداد عضویتی نرسیده است. «به‌روزرسانی فهرست مدیران» را بزنید یا کد /member را به اعضا بدهید.') : `
        <div class="filters"><label>جستجوی نام یا @نام‌کاربری<input name="memberSearch" placeholder="مثلاً مریم یا @maryam_a"></label><label>وضعیت<select name="memberStatus">${options([['', 'همه'], ['present', 'حاضر'], ['left', 'خارج‌شده'], ['flagged', 'نیازمند بررسی'], ['unknown', 'نامشخص']], '')}</select></label><div class="form-actions" style="margin:0"><button type="button" ${act('notice', 'data-message="فیلتر اعضا اعمال شد (نمونه)."')}>اعمال فیلتر</button></div></div>
        <div class="table"><table class="r-table"><thead><tr><th>عضو</th><th>شناسهٔ عددی</th><th>وضعیت</th><th>آخرین مشاهده</th><th>نقش فعلی</th><th>دسترسی فرستنده</th><th>اتصال مشتری</th><th>عملیات</th></tr></thead><tbody>
          ${rows.map(m => {
            const st = m.status === 'present' ? ['حاضر', 'green'] : m.status === 'flagged' ? ['خارج‌شده · نیازمند بررسی', 'amber'] : m.status === 'left' ? ['خارج‌شده', 'amber'] : ['نامشخص', ''];
            return `<tr class="${m.status === 'flagged' ? 'is-warn' : ''}">
              <td data-l="عضو"><span class="who"><span class="avatar" aria-hidden="true">${esc(m.name.slice(0, 1))}</span><span class="who-t"><b>${esc(m.name)}</b>${m.username ? `<small class="bdi-box">@${esc(m.username)}</small>` : '<small>بدون نام‌کاربری</small>'}</span></span></td>
              <td data-l="شناسهٔ عددی"><bdi class="bdi-box">${esc(m.id)}</bdi><button type="button" class="sm" ${act('notice', `data-message="شناسهٔ ${esc(m.id)} کپی شد."`)}>کپی</button></td>
              <td data-l="وضعیت">${tag(st[0], st[1])}<small>منبع: ${esc(m.source)}</small></td>
              <td data-l="آخرین مشاهده"><bdi>${esc(m.lastSeen)}</bdi></td>
              <td data-l="نقش فعلی">${m.roleValue ? tag(m.role, 'green') : '<span class="muted">بدون نقش</span>'}</td>
              <td data-l="دسترسی فرستنده">${m.sender ? tag('مجاز', 'green') : '<span class="muted">غیرمجاز</span>'}</td>
              <td data-l="اتصال مشتری">${m.customer !== '—' ? `<bdi>${esc(m.customer)}</bdi>` : '<span class="muted">—</span>'}</td>
              <td data-l="عملیات"><div class="actions-row">
                ${canManage ? `<select aria-label="تعیین نقش ${esc(m.name)}" name="rowRole${esc(m.id)}">${options([['', 'بدون نقش'], ['1', 'اپراتور'], ['2', 'حسابدار']], m.roleValue)}</select><button type="button" class="sm" ${act('approval', `data-action="تعیین نقش عضو" data-subject="${esc(m.name)} (${esc(m.id)})"`)}>ثبت نقش</button>` : ''}
                ${canManage ? `<button type="button" class="sm" ${act('notice', `data-message="انتخابگر مشتری برای اتصال ${esc(m.name)} باز شد؛ فقط پرونده‌های موجود."`)}>اتصال به مشتری…</button><button type="button" class="sm" ${act('notice', `data-message="نمایندهٔ ${esc(m.name)} به‌صورت در انتظار دسترسی ثبت شد."`)}>ثبت به‌عنوان نماینده</button>` : ''}
              </div></td></tr>`;
          }).join('')}
        </tbody></table></div>
        ${flagged ? `<p class="note warn"><span class="note-icon">◈</span>${esc(flagged.name)} از گروه خارج شده است. خروج فقط علامت‌گذاری و اطلاع‌رسانی می‌شود؛ <strong>دسترسی به‌صورت خودکار لغو نشد</strong>. برای تغییر نقش از کنترل «ثبت نقش» استفاده کنید.</p>` : ''}`}
        <div class="split mt12">
          <section class="subpanel" aria-label="فرم موجود ثبت عضویت">
            <h3>ثبت عضویت / تغییر نقش با شناسه</h3>
            <p class="help">فرم موجود (برای سازگاری با آزمون‌ها و ورود دستی) حفظ شده است؛ می‌توانید «شناسهٔ عددی تلگرام» را از کنترل «انتخاب از اعضا» پر کنید. فقط نقش‌های اپراتور و حسابدار قابل انتخاب‌اند.</p>
            <div class="form-grid two-col">
              <label class="field">انتخاب از اعضای مشاهده‌شده<select aria-label="انتخاب از اعضای گروه" name="pickMember"><option value="">انتخاب عضو…</option>${all.map(m => `<option value="${esc(m.id)}">${esc(m.name)} · ${esc(m.id)}</option>`).join('')}</select></label>
              <label class="field">شناسه عددی تلگرام<input name="userId" inputMode="numeric" required placeholder="از انتخابگر پر می‌شود"></label>
            </div>
            <div class="form-grid two-col">
              <label class="field">نقش گروه<select name="role">${options([['', 'بدون نقش'], ['1', 'اپراتور'], ['2', 'حسابدار']], '')}</select><span class="help">مدیر، پشتیبان و مالک از این انتخابگر قابل تعیین نیستند.</span></label>
              <div class="form-actions" style="margin:0"><button type="button" class="primary" ${act('approval', 'data-action="عضویت کارکنان" data-subject="تغییر نقش عضو گروه"')}>ثبت عضویت</button></div>
            </div>
          </section>
          <section class="subpanel" aria-label="دسترسی فرستندهٔ مشتری">
            <h3>دسترسی فرستندهٔ مشتری</h3>
            <div class="form-grid two-col">
              <label class="field">انتخاب از اعضا<select aria-label="انتخاب عضو برای دسترسی فرستنده" name="pickSender"><option value="">انتخاب عضو…</option>${all.map(m => `<option value="${esc(m.id)}">${esc(m.name)} · ${esc(m.id)}</option>`).join('')}</select></label>
              <label class="field">شناسهٔ فرستندهٔ مشتری<input name="customerSender" inputMode="numeric" required></label>
              <label class="field">دسترسی پیام مشتری<select name="senderAccess">${options([['grant', 'مجاز'], ['revoke', 'لغو']], 'grant')}</select></label>
            </div>
            <div class="form-actions"><button type="button" ${act('approval', 'data-action="دسترسی فرستنده" data-subject="تغییر دسترسی فرستندهٔ مشتری"')}>ثبت دسترسی فرستنده</button></div>
            <p class="help">هویت کارکنان و فرستندهٔ مشتری جدا می‌ماند؛ ثبت دسترسی نیازمند تأیید مستقل تلگرام است.</p>
          </section>
        </div>
        ${canManage ? `<p class="help mt12">«لغو اتصال» گروه در بخش اتصال گروه‌ها انجام می‌شود و در این جدول نیست.</p>` : `<p class="note">نقش شما اپراتور است: فهرست اعضا و اعلان‌های خروج را می‌بینید؛ تعیین نقش، دسترسی فرستنده، اتصال مشتری و ثبت نماینده فقط توسط مالک با تأیید مستقل انجام می‌شود.</p>`}
      </div></div>`;
  }

  function screenMembersCustomer() {
    if (S.variant === 'loading') return loadingBlock();
    if (S.variant === 'error') return errorBlock();
    if (S.variant === 'permission') return permissionBlock('نمایندگان مجاز و اتصال عضو فقط در «مدیریت مشتریان» و برای مالک نمایش داده می‌شود.');
    const tabs = ['اطلاعات مشتری', 'گروه‌های تلگرام', 'نمایندگان مجاز', 'مانده حساب', 'اعتبار مشتری', 'تاریخچه عملیات', 'سوابق تغییرات', 'تراکنش‌ها', 'بایگانی رسید', 'مغایرت‌ها', 'تحویل خلاصه'];
    return pageHead('مدیریت مشتریان', 'شرکت زرین‌مهر', 'نمایندگان مجاز · انتخاب عضو از اعضای مشاهده‌شدهٔ گروه‌های متصل', `<span class="tag green">فعال</span>`)
      + successBanner()
      + `<div class="panel"><div class="padded">
        <div class="cm-tabs" role="tablist">${tabs.map(t => `<button type="button" role="tab" aria-selected="${t === 'نمایندگان مجاز'}" ${act('notice', 'data-message="این زبانه در نمونهٔ طراحی فعال نیست؛ زبانهٔ نمایندگان مجاز باز است."')}>${t}</button>`).join('')}</div>
        <div class="split">
          <section class="subpanel" aria-label="ثبت نماینده">
            <h3>ثبت نمایندهٔ جدید</h3>
            <div class="subpanel">
              <h4>انتخاب از اعضای گروه‌های متصل مشتری</h4>
              <div class="form-grid two-col">
                <label class="field">گروه<select name="repGroup">${options([['-1001234567890', 'گروه زرین‌مهر · -1001234567890']], '-1001234567890')}</select></label>
                <label class="field">عضو<select name="repMember">${options([['1000201', 'مریم احمدی · @maryam_a · 1000201'], ['1000202', 'حسین کریمی · @hkarimi · 1000202'], ['1000204', 'علی محمدی · @ali_m · 1000204']], '1000201')}</select></label>
              </div>
              <div class="form-actions"><button type="button" ${act('notice', 'data-message="عضو انتخاب‌شده در فیلدهای نماینده درج شد؛ فیلدهای دستی همچنان قابل ویرایش‌اند."')}>استفاده از این عضو</button></div>
              <p class="help">پس از انتخاب، «شناسه عددی تلگرام» و در صورت مشاهده، نام پر می‌شود؛ ورود دستی به‌عنوان جایگزین حفظ شده است. عضویت نماینده در وضعیت «در انتظار دسترسی» ثبت می‌شود و تأیید آن جداگانه و با تأیید مستقل است.</p>
            </div>
            <h4>فیلدهای نماینده (نام‌های موجود حفظ شده‌اند)</h4>
            <div class="form-grid">
              <label class="field">نام کامل<input name="fullName" value="مریم احمدی"></label>
              <label class="field">موبایل<input name="mobile" dir="ltr"></label>
              <label class="field">شناسه عددی تلگرام<input name="telegramUserId" dir="ltr" value="1000201"></label>
            </div>
            <label class="field">گروه‌های مجاز<select name="groups" multiple size="2" style="height:auto"><option selected>گروه زرین‌مهر · -1001234567890</option><option>گروه دوم (نمونه)</option></select></label>
            <div class="form-actions"><button type="button" class="primary" ${act('notice', 'data-message="نماینده ثبت شد؛ دسترسی در انتظار تأیید مستقل است."')}>ثبت نماینده</button></div>
          </section>
          <section class="subpanel" aria-label="فهرست نمایندگان">
            <h3>نمایندگان ثبت‌شده</h3>
            <div class="table"><table class="r-table"><thead><tr><th>نام</th><th>موبایل</th><th>شناسه</th><th>وضعیت</th><th>گروه‌ها</th><th>عملیات</th></tr></thead><tbody>
              <tr><td data-l="نام">مریم احمدی</td><td data-l="موبایل">—</td><td data-l="شناسه"><bdi class="bdi-box">1000201</bdi></td><td data-l="وضعیت">${tag('در انتظار دسترسی', 'amber')}</td><td data-l="گروه‌ها"><bdi class="bdi-box">-1001234567890</bdi></td><td data-l="عملیات"><button type="button" ${act('approval', 'data-action="تأیید دسترسی نماینده" data-subject="مریم احمدی · 1000201"')}>تأیید دسترسی</button></td></tr>
              <tr><td data-l="نام">حسین کریمی</td><td data-l="موبایل">—</td><td data-l="شناسه"><bdi class="bdi-box">1000202</bdi></td><td data-l="وضعیت">${tag('مجاز', 'green')}</td><td data-l="گروه‌ها"><bdi class="bdi-box">-1001234567890</bdi></td><td data-l="عملیات"><button type="button" ${act('approval', 'data-action="لغو دسترسی نماینده" data-subject="حسین کریمی · 1000202"')}>لغو دسترسی</button></td></tr>
            </tbody></table></div>
            <p class="note">خروج عضو از گروه، نماینده را به‌صورت خودکار لغو نمی‌کند؛ خروج فقط علامت‌گذاری و اطلاع‌رسانی می‌شود.</p>
          </section>
        </div>
        <div class="subpanel"><h4>شناسهٔ تلگرام مشتری در ویرایش پروفایل</h4>
          <div class="form-grid two-col">
            <label class="field">انتخاب از اعضای گروه‌های متصل<select name="customerTelegramPicker">${options([['', 'انتخاب عضو…'], ['1000201', 'مریم احمدی · 1000201'], ['1000202', 'حسین کریمی · 1000202']], '')}</select><span class="help">فقط برای ویرایش پروفایلِ مشتری دارای گروه متصل فعال است؛ در ایجاد مشتری جدید توضیح می‌دهد که ابتدا پروفایل و گروه ثبت شوند.</span></label>
            <label class="field">شناسه عددی تلگرام مشتری<input name="telegramUserId" dir="ltr" value="1000202"></label>
          </div>
        </div>
      </div></div>`;
  }

  // ---------- revision 4.0 screens: S-14..S-18 (approved by the owner 2026-12-26: "new prototypes are approved"; rev 4.2 designs) ----------
  function planeLegend() {
    return `<div class="subpanel" aria-label="راهنمای سه سطح دسترسی"><h4>سه سطح دسترسی جدا از هم</h4><div class="form-grid two-col">
      <p><span class="tag">دسترسی گروه تلگرام</span> نقش گروهی و اجازهٔ فرستنده؛ فقط در همان گروه متصل اثر دارد.</p>
      <p><span class="tag">دسترسی پنل وب</span> حساب کاربر پنل با کلید دسترسی ۶۴ کاراکتری؛ نقش و دامنهٔ پنل — دایرکتوری کارکنان (ساخته‌شده در پنل) یا کارکنان پیکربندی موجود. مدل جدید (نام کاربری/گذرواژه، WebAuthn/Passkey) PENDING/DEFERRED است (rev 4.4).</p>
      <p><span class="tag">دسترسی اپ مشتری</span> حساب شبیه‌سازی‌شدهٔ مشتری؛ جدا از گروه و پنل.</p>
      <p class="help">عضویت یا مشاهده در گروه هیچ دسترسی ایجاد نمی‌کند؛ هر دسترسی فقط با اقدام صریح مالک و تأیید مستقل در پنل اعطا یا لغو می‌شود.</p>
    </div></div>`;
  }
  function screenGroupAccess() {
    if (S.variant === 'loading') return loadingBlock();
    if (S.variant === 'error') return errorBlock();
    if (S.variant === 'permission') return permissionBlock('اتصال و قطع اتصال گروه‌ها فقط برای مالک است.');
    const connected = S.variant === 'empty' ? [] : [
      { customer: '10012', name: 'شرکت زرین‌مهر', title: 'گروه زرین‌مهر', chat: '-1001234567890', version: 2, at: '۱۴۰۴/۱۰/۲۴ ۰۹:۰۰', members: 9 },
      { customer: '10021', name: 'شرکت آفتاب‌رایان', title: 'گروه آفتاب', chat: '-1001987654321', version: 1, at: '۱۴۰۴/۱۰/۲۰ ۱۱:۳۰', members: 4 }
    ];
    const discovered = S.variant === 'empty' ? [] : [
      { title: 'گروه آزمایشی جدید', chat: '-1001555000111', present: true, source: 'my_chat_member', first: '۱۴۰۴/۱۰/۲۵ ۰۸:۱۰', last: '۱۴۰۴/۱۰/۲۵ ۰۸:۱۰' },
      { title: 'گروه قدیمی همکاران', chat: '-1001555000222', present: false, source: 'group_message', first: '۱۴۰۴/۱۰/۱۸ ۱۲:۰۰', last: '۱۴۰۴/۱۰/۲۲ ۱۷:۴۵' }
    ];
    const conflicts = S.variant === 'empty' ? [] : [
      { customer: '10044', name: 'شرکت پارس‌تجارت', type: 'چند اتصال فعال', a: '-1001444000111', aTitle: 'گروه قدیمی پارس', b: '-1001444000222', bTitle: 'گروه جدید پارس' }
    ];
    const conflictPanel = conflicts.length === 0 ? '' : `<div class="panel"><div class="panel-head"><div><h2>تعارض اتصال گروه</h2><p>رکوردهای موجود به‌صورت خودکار حذف یا انتخاب نمی‌شوند؛ مالک باید تعارض را صریحاً رفع کند.</p></div></div><div class="padded">
        <p class="note warn" role="status"><span class="note-icon">◈</span>قاعده: هر مشتری فقط یک گروه متصل فعال دارد. رفع تعارض فقط با اقدام صریح مالک و تأیید مستقل انجام می‌شود و گروه‌های کنارگذاشته‌شده با حفظ کامل سابقه بایگانی می‌شوند.</p>
        ${conflicts.map(c => `<div class="subpanel"><h4><bdi>${esc(c.customer)}</bdi> · ${esc(c.name)} — ${esc(c.type)}</h4>
          <p class="help">اتصال‌های فعال: ${esc(c.aTitle)} · <bdi dir="ltr" class="bdi-box">${esc(c.a)}</bdi> — ${esc(c.bTitle)} · <bdi dir="ltr" class="bdi-box">${esc(c.b)}</bdi></p>
          <label>گروهی که متصل می‌ماند<select name="conflictKeep"><option value="">هیچ‌کدام — هر دو بایگانی شود</option><option value="${esc(c.a)}">${esc(c.aTitle)} · ${esc(c.a)}</option><option value="${esc(c.b)}">${esc(c.bTitle)} · ${esc(c.b)}</option></select></label>
          <p class="help">گروه‌های دیگر: لغو اتصال و بایگانی کامل (عنوان، اعضا، نقش‌ها و تاریخچه حفظ می‌شود).</p>
          <div class="actions-row"><button type="button" class="danger sm" ${act('approval', `data-action="رفع تعارض اتصال گروه" data-subject="مشتری ${esc(c.customer)} · ${esc(c.aTitle)} (${esc(c.a)}) / ${esc(c.bTitle)} (${esc(c.b)})"`)}>رفع تعارض با تأیید مستقل</button></div></div>`).join('')}
      </div></div>`;
    return pageHead('مدیریت و پایش', 'گروه‌ها و اتصال مشتری', 'اتصال گروه‌های تلگرام به مشتری، مشاهدهٔ گروه‌های شناسایی‌شده و قطع اتصال — همه از پنل.', `<span class="pill gold">ربات: @goldsettle_bot</span>`)
      + successBanner()
      + `<p class="note"><span class="note-icon">◈</span>افزودن ربات به گروه یک اقدام یک‌بارهٔ مدیر گروه در تلگرام است؛ بعد از افزودن، گروه به‌صورت خودکار در فهرست «گروه‌های شناسایی‌شده» ظاهر می‌شود و اتصال آن کاملاً از پنل انجام می‌شود. <a href="#" ${act('notice', 'data-message="پیوند افزودن ربات به گروه (نمونه طراحی)."')}>افزودن ربات به گروه</a></p>`
      + `<p class="note" role="status"><span class="note-icon">◈</span>هر مشتری فقط یک گروه متصل فعال دارد؛ هر گروه فقط به یک مشتری متصل می‌شود.</p>`
      + `<div class="panel"><div class="panel-head"><div><h2>گروه‌های متصل</h2><p>هر مشتری فقط یک گروه متصل فعال دارد؛ هر گروه در هر لحظه فقط به یک مشتری متصل است.</p></div></div><div class="padded">
        ${connected.length === 0 ? emptyBlock('هنوز گروهی به مشتری متصل نشده است.', 'ربات را به گروه اضافه کنید؛ سپس گروه در بخش «گروه‌های شناسایی‌شده» ظاهر می‌شود و از همین صفحه به مشتری متصل کنید.') : `<div class="table"><table class="r-table"><thead><tr><th>مشتری</th><th>عنوان گروه</th><th>شناسهٔ گروه</th><th>نسخهٔ اتصال</th><th>زمان اتصال</th><th>اعضای مشاهده‌شده</th><th>عملیات</th></tr></thead><tbody>
        ${connected.map(g => `<tr><td data-l="مشتری"><bdi>${g.customer}</bdi> · ${g.name}</td><td data-l="عنوان گروه">${g.title}</td><td data-l="شناسهٔ گروه"><bdi dir="ltr" class="bdi-box">${g.chat}</bdi></td><td data-l="نسخهٔ اتصال">${fa(g.version)}</td><td data-l="زمان اتصال">${g.at}</td><td data-l="اعضای مشاهده‌شده">${fa(g.members)}</td><td data-l="عملیات"><div class="actions-row"><button type="button" class="sm" ${act('nav', 'data-screen="member-access"')}>اعضای گروه و دسترسی</button><button type="button" class="danger sm" ${act('approval', `data-action="لغو اتصال گروه" data-subject="${esc(g.title)} · ${esc(g.chat)}"`)}>قطع اتصال</button></div></td></tr>`).join('')}
        </tbody></table></div><p class="help">قطع اتصال، پیوند سامانه را لغو و رکورد گروه را با حفظ کامل سابقه بایگانی می‌کند؛ ربات از گروه تلگرام حذف نمی‌شود. پس از آن می‌توانید گروه دیگری به همین مشتری متصل کنید.</p>`}
      </div></div>
      ${conflictPanel}
      <div class="panel"><div class="panel-head"><div><h2>گروه‌های شناسایی‌شده (بدون اتصال)</h2><p>گروه‌هایی که ربات در آن‌ها افزوده شده یا پیامی دریافت کرده است — بدون ذخیرهٔ محتوای پیام.</p></div></div><div class="padded">
        ${discovered.length === 0 ? emptyBlock('گروه شناسایی‌نشده‌ای در انتظار اتصال نیست.', 'برای شروع، ربات را به گروه تلگرام اضافه کنید؛ پس از دریافت اولین رویداد، اینجا نمایش داده می‌شود.') : `<div class="table"><table class="r-table"><thead><tr><th>عنوان گروه</th><th>شناسهٔ گروه</th><th>وضعیت حضور ربات</th><th>منبع</th><th>اولین / آخرین مشاهده</th><th>عملیات</th></tr></thead><tbody>
        ${discovered.map(g => `<tr><td data-l="عنوان گروه">${g.title}</td><td data-l="شناسهٔ گروه"><bdi dir="ltr" class="bdi-box">${g.chat}</bdi></td><td data-l="وضعیت حضور ربات">${g.present ? tag('ربات در گروه حاضر است', 'green') : tag('ربات خارج شده است', 'amber')}</td><td data-l="منبع"><small>${g.source === 'my_chat_member' ? 'افزودن ربات' : 'پیام گروه'}</small></td><td data-l="مشاهده">${g.first}<small>آخرین: ${g.last}</small></td><td data-l="عملیات"><div class="actions-row"><select name="bindCustomer" aria-label="مشتری"><option value="">انتخاب مشتری…</option><option value="10012" disabled>10012 · شرکت زرین‌مهر — قبلاً متصل: گروه زرین‌مهر (ابتدا قطع اتصال)</option><option value="10021" disabled>10021 · شرکت آفتاب‌رایان — قبلاً متصل: گروه آفتاب (ابتدا قطع اتصال)</option><option value="10044" disabled>10044 · شرکت پارس‌تجارت — تعارض اتصال (ابتدا رفع تعارض)</option><option value="10033">10033 · شرکت نمونهٔ آزاد</option></select><button type="button" class="primary sm" ${g.present ? act('approval', `data-action="اتصال گروه به مشتری" data-subject="${esc(g.title)} ← مشتری انتخاب‌شده"`) : 'disabled title="ربات از گروه خارج شده است"'}>اتصال به مشتری</button></div></td></tr>`).join('')}
        </tbody></table></div><p class="help">اگر مشتری از قبل گروه متصل فعال داشته باشد، در فهرست انتخاب غیرفعال است و دکمهٔ «اتصال به مشتری» تا قطع اتصال گروه فعلی یا رفع تعارض کار نمی‌کند: «این مشتری در حال حاضر یک گروه متصل فعال دارد؛ ابتدا اتصال گروه فعلی را قطع کنید.»</p>`}
        <details class="mt12"><summary>درخواست‌های اتصال قدیمی (سازگاری با /bind و /discover)</summary><p class="help">این روش‌های قدیمی همچنان کار می‌کنند اما برای انجام کار در پنل لازم نیستند؛ قاعدهٔ یک گروه فعال برای هر مشتری در این مسیر هم اعمال می‌شود.</p></details>
      </div></div>`;
  }
  function screenMemberAccess() {
    if (S.variant === 'loading') return loadingBlock();
    if (S.variant === 'error') return errorBlock();
    if (S.variant === 'permission') return permissionBlock('مشاهدهٔ اعضای گروه برای مالک و اپراتور مجاز همان گروه است؛ تغییر نقش/دسترسی فقط توسط مالک و با تأیید مستقل در پنل.');
    const canManage = S.role === 'owner';
    const rows = S.variant === 'empty' ? [] : [
      { id: '1000201', name: 'مریم احمدی', username: 'maryam_a', type: 'کارمند', typeCls: 'gold', role: 'اپراتور', indicators: 'کارمند فعال (دایرکتوری) · نقش پنل: اپراتور · کلید دسترسی: فعال', app: '—', rep: '—' },
      { id: '1000202', name: 'حسین کریمی', username: 'hkarimi', type: 'نمایندهٔ مشتری', typeCls: 'green', role: 'بدون نقش', indicators: 'نماینده: مجاز · فرستنده: مجاز', app: '—', rep: 'GRANTED' },
      { id: '1000204', name: 'علی محمدی', username: 'ali_m', type: 'مشتری', typeCls: '', role: 'بدون نقش', indicators: 'پروفایل مشتری: 10012', app: 'غیرفعال (بدون حساب)', rep: '—' },
      { id: '1000205', name: 'ناشناس گروه', username: '', type: 'نامشخص', typeCls: '', role: 'بدون نقش', indicators: 'بدون هویت', app: '—', rep: '—' }
    ];
    return pageHead('مدیریت و پایش', 'اعضای مشاهده‌شده · گروه زرین‌مهر', 'شناسایی نوع عضو (کارمند / نمایندهٔ مشتری / مشتری) و مدیریت دسترسی‌ها در سه سطح جدا از هم.', `<span class="pill gold">گروه زرین‌مهر · <bdi class="bdi-box">-1001234567890</bdi></span>`)
      + successBanner() + contextCrumb('اتصال گروه‌ها › گروه زرین‌مهر › اعضا و دسترسی')
      + `<div class="panel"><div class="padded">${planeLegend()}
        <p class="note">ربات فقط اعضایی را می‌بیند که پیام فرستاده‌اند یا رویداد عضویت/خروج آن‌ها دریافت شده است؛ فهرست کامل نیست. اعضای ساکت از طریق /member ثبت‌نام می‌کنند یا شناسه را دستی وارد کنید. <strong>مشاهده به‌معنای مجوز نیست.</strong></p>
        ${rows.length === 0 ? emptyBlock('عضوی مشاهده نشده است.', 'رویداد عضویت یا پیامی دریافت نشده است.') : `<div class="table"><table class="r-table"><thead><tr><th>عضو</th><th>شناسهٔ عددی</th><th>نوع عضو</th><th>نقش فعلی</th><th>سه سطح دسترسی</th><th>عملیات</th></tr></thead><tbody>
        ${rows.map(m => `<tr><td data-l="عضو"><span class="who"><span class="avatar" aria-hidden="true">${esc(m.name.slice(0,1))}</span><span class="who-t"><b>${esc(m.name)}</b>${m.username ? `<small class="bdi-box">@${esc(m.username)}</small>` : '<small>بدون نام‌کاربری</small>'}</span></span></td><td data-l="شناسهٔ عددی"><bdi dir="ltr" class="bdi-box">${esc(m.id)}</bdi></td><td data-l="نوع عضو">${tag(m.type, m.typeCls)}<small>${esc(m.indicators)}</small></td><td data-l="نقش فعلی">${m.role === 'بدون نقش' ? '<span class="muted">بدون نقش</span>' : tag(m.role, 'green')}</td><td data-l="سه سطح دسترسی"><small>گروه تلگرام: نقش ${esc(m.role)} · اپ مشتری: ${esc(m.app)}</small></td><td data-l="عملیات"><div class="actions-row">
          ${canManage ? `<select aria-label="تعیین نقش ${esc(m.name)}" name="rowRole${esc(m.id)}">${options([['', 'بدون نقش'], ['1', 'اپراتور'], ['2', 'حسابدار']], '')}</select><button type="button" class="sm" ${act('approval', `data-action="تعیین نقش عضو" data-subject="${esc(m.name)} (${esc(m.id)})"`)}>ثبت نقش</button><button type="button" class="sm" ${act('notice', `data-message="نمایش سه سطح دسترسی ${esc(m.name)} (نمونه)."`)}>نمایش سه سطح دسترسی</button>${m.rep === 'GRANTED' ? `<button type="button" class="danger sm" ${act('approval', 'data-action="لغو دسترسی نماینده" data-subject="' + esc(m.name) + '"')}>لغو دسترسی نماینده</button>` : ''}${m.type !== 'کارمند' ? `<button type="button" class="sm" ${act('approval', `data-action="ایجاد کاربر پنل" data-subject="${esc(m.name)} (${esc(m.id)})"`)}>ایجاد/اتصال حساب پنل</button>` : ''}` : '<span class="muted">فقط مالک</span>'}
        </div></td></tr>`).join('')}
        </tbody></table></div>`}
        ${canManage ? `<p class="note" role="status">دسترسی اپ مشتری فقط نمایش خواندنی است؛ تغییر آن از این صفحه ممکن نیست.</p>` : '<p class="note">نقش شما اپراتور است: فهرست اعضا را می‌بینید؛ تغییر نقش و دسترسی فقط توسط مالک با تأیید مستقل در پنل انجام می‌شود.</p>'}
      </div></div>`;
  }
  function screenStaff() {
    if (S.variant === 'loading') return loadingBlock();
    if (S.variant === 'error') return errorBlock();
    if (S.variant === 'permission') return permissionBlock('مدیریت کاربران پنل فقط برای مالک است.');
    const rows = S.variant === 'empty' ? [] : [
      { tg: '1001', name: 'مالک سامانه', role: 'مالک', scope: '—', active: true, key: 'فعال · صدور ۱۴۰۴/۱۰/۲۰', source: 'دایرکتوری', owner: true },
      { tg: '1004', name: 'مدیر شعبه', role: 'مدیر', scope: '10012، 10021', active: true, key: 'فعال · صدور ۱۴۰۴/۱۰/۲۴', source: 'دایرکتوری', owner: false },
      { tg: '1005', name: 'اپراتور صف', role: 'اپراتور', scope: '—', active: true, key: 'بدون کلید', source: 'دایرکتوری', owner: false },
      { tg: '1009', name: 'حسابدار قدیمی', role: 'حسابدار', scope: '—', active: false, key: 'باطل · ۱۴۰۴/۱۰/۲۵', source: 'دایرکتوری', owner: false },
      { tg: '1012', name: 'پشتیبان (پیکربندی)', role: 'پشتیبان', scope: '—', active: true, key: 'فعال · از پیکربندی', source: 'از پیکربندی', owner: false }
    ];
    const keyCell = u => u.key.startsWith('فعال') ? tag(u.key, 'green') : (u.key.startsWith('باطل') ? tag(u.key, '') : tag('بدون کلید', 'amber'));
    return pageHead('مدیریت و پایش', 'کاربران و دسترسی پنل', 'ایجاد و مدیریت کاربران پنل، نقش‌ها و دامنهٔ مدیر — بدون ویرایش فایل تنظیمات و بدون راه‌اندازی مجدد. ورود با کلید دسترسی ۶۴ کاراکتری موجود است؛ ورود با نام کاربری/گذرواژه، بازیابی و WebAuthn/Passkey در جریان کاری آیندهٔ احراز هویت معوق است.', `<button type="button" class="primary" ${act('notice', 'data-message="فرم «کاربر جدید» باز شد (نمونه): شناسهٔ عددی تلگرام، نام نمایشی، نقش پنل (مدیر پیش‌فرض)، دامنهٔ مدیر؛ سپس «ایجاد کاربر» با تأیید مستقل تلگرام."')}>کاربر جدید</button>`)
      + successBanner()
      + `<p class="note">هر تغییر با تأیید مستقل تلگرام انجام می‌شود. نقش گروه تلگرام و دسترسی اپ مشتری جداگانه‌اند و از این صفحه تغییر نمی‌کنند.</p>`
      + `<div class="panel"><div class="panel-head"><div><h2>کاربران پنل</h2><p>کاربران پنل با شناسهٔ عددی تلگرام شناخته می‌شوند؛ نقش، دامنه و کلید دسترسی بلافاصله پس از تأیید اعمال می‌شود. ردیف‌های «از پیکربندی» کارکنان تنظیمات موجود هستند تا وقتی در پنل ویرایش یا غیرفعال نشوند.</p></div></div><div class="padded">
        ${rows.length === 0 ? emptyBlock('هنوز کاربر پنلی ثبت نشده است.', 'با «کاربر جدید» اولین کاربر پنل را بسازید؛ سپس «صدور کلید دسترسی» را بزنید.') : `<div class="table"><table class="r-table"><thead><tr><th>شناسهٔ تلگرام</th><th>نام نمایشی</th><th>نقش پنل</th><th>دامنهٔ مدیر</th><th>وضعیت</th><th>کلید دسترسی</th><th>منبع</th><th>عملیات</th></tr></thead><tbody>
        ${rows.map(u => `<tr><td data-l="شناسهٔ تلگرام"><bdi dir="ltr" class="bdi-box">${u.tg}</bdi></td><td data-l="نام نمایشی">${esc(u.name)}</td><td data-l="نقش پنل">${tag(u.role, u.role === 'مالک' ? 'gold' : u.role === 'مدیر' ? 'green' : '')}</td><td data-l="دامنهٔ مدیر">${esc(u.scope)}</td><td data-l="وضعیت">${u.active ? tag('فعال', 'green') : tag('غیرفعال', 'amber')}</td><td data-l="کلید دسترسی">${keyCell(u)}</td><td data-l="منبع">${u.source === 'از پیکربندی' ? tag('از پیکربندی', 'amber') : esc(u.source)}</td><td data-l="عملیات"><div class="actions-row">${u.owner
          ? `<span class="muted">حساب مالک قابل تغییر نقش یا غیرفعال‌سازی نیست؛ برای تغییر کلید مالک، کلید جدید صادر کنید.</span><button type="button" class="sm" ${act('approval', 'data-action="صدور کلید دسترسی" data-subject="مالک سامانه (1001) — صدور کلید جدید؛ کلید قبلی بلافاصله نامعتبر می‌شود"')}>صدور کلید جدید</button>`
          : `<button type="button" class="sm" ${act('approval', `data-action="ویرایش کاربر پنل" data-subject="${esc(u.name)} (${u.tg})"`)}>ویرایش</button>
             ${u.active
               ? `<button type="button" class="danger sm" ${act('approval', `data-action="غیرفعال‌سازی کاربر پنل" data-subject="${esc(u.name)} (${u.tg}) — کلید دسترسی فعلی باطل و دسترسی فوراً قطع می‌شود"`)}>غیرفعال کردن</button>`
               : `<button type="button" class="sm" ${act('approval', `data-action="فعال‌سازی کاربر پنل" data-subject="${esc(u.name)} (${u.tg}) — پس از فعال‌سازی باید کلید دسترسی جدید صادر شود"`)}>فعال کردن</button>`}
             ${u.active ? (u.key === 'بدون کلید'
               ? `<button type="button" class="sm" ${act('approval', `data-action="صدور کلید دسترسی" data-subject="${esc(u.name)} (${u.tg}) — کلید ۶۴ کاراکتری فقط یک‌بار نمایش داده می‌شود"`)}>صدور کلید دسترسی</button>`
               : `<button type="button" class="sm" ${act('approval', `data-action="صدور کلید دسترسی" data-subject="${esc(u.name)} (${u.tg}) — صدور کلید جدید؛ کلید قبلی بلافاصله نامعتبر می‌شود"`)}>صدور کلید جدید</button><button type="button" class="danger sm" ${act('approval', `data-action="ابطال کلید دسترسی" data-subject="${esc(u.name)} (${u.tg}) — کلید فعلی بلافاصله نامعتبر می‌شود"`)}>ابطال کلید دسترسی</button>`) : ''}`}
          </div></td></tr>`).join('')}
        </tbody></table></div>`}
        <p class="help">نقش‌های قابل تخصیص: مدیر، اپراتور، حسابدار، پشتیبان. حساب مالک فقط از پیکربندی/راه‌اندازی اولیه شناخته می‌شود و قابل تغییر نقش یا غیرفعال‌سازی نیست. کلید دسترسی در قالب موجود ۶۴ کاراکتری صادر می‌شود و فقط هش آن ذخیره می‌شود؛ کلید خام فقط یک‌بار در دیالوگ «کلید دسترسی جدید» نمایش داده می‌شود.</p>
      </div></div>
      <div class="panel"><div class="panel-head"><div><h2>نمونهٔ دیالوگ کلید دسترسی جدید (فقط یک‌بار نمایش)</h2><p>پس از «صدور کلید دسترسی»، کلید ۶۴ کاراکتری فقط یک‌بار نمایش داده می‌شود؛ با «بستن» از حافظه و صفحه پاک می‌شود و دیگر هرگز نمایش داده نمی‌شود.</p></div></div><div class="padded">
        <div class="subpanel" role="dialog" aria-label="کلید دسترسی جدید">
          <p class="help">کلید دسترسی کاربر «اپراتور صف» (1005) — این کلید فقط یک‌بار نمایش داده می‌شود؛ آن را در جای امن نگه دارید. پنل این کلید را ذخیره نمی‌کند.</p>
          <p><bdi dir="ltr" style="font-family:ui-monospace,Menlo,Consolas,monospace;word-break:break-all">a3f1c9e07b52d4e18c6a0f3b9d2e7c415a8b6d0e2f4c7a9b1d3e5f7082c4a6b8</bdi></p>
          <div class="actions-row"><button type="button" class="sm" ${act('notice', 'data-message="کلید در کلیپ‌بورد کپی شد (نمونه)."')}>کپی کلید</button><button type="button" class="sm" ${act('notice', 'data-message="دیالوگ بسته شد؛ کلید از حافظه و صفحه پاک شد (نمونه)."')}>بستن</button></div>
        </div>
        <p class="help">نمونه است؛ هیچ کلید واقعی در این بستهٔ طراحی وجود ندارد. ردیف‌های «از پیکربندی» تا وقتی در پنل ویرایش، غیرفعال یا کلید صادر نشده‌اند معتبر می‌مانند و پس از آن بلافاصله بی‌اعتبار (۴۰۱) می‌شوند. ویرایش/غیرفعال‌سازی ردیف «از پیکربندی» ابتدا هشدار می‌دهد که کلید فعلی پیکربندی همان کاربر بلافاصله نامعتبر می‌شود.</p>
      </div></div>`;
  }
  function screenLogin() {
    const err = S.variant === 'error' ? '<p class="error" role="alert">نام کاربری یا گذرواژه معتبر نیست.</p>' : '';
    const validation = S.variant === 'validation' ? '<p class="error" role="alert">نام کاربری و گذرواژه را وارد کنید.</p>' : '';
    return `<div class="login-wrap"><main class="login-card">
      <div class="brand-lg"><div class="logo" aria-hidden="true">GS</div><div><strong>GoldSettle</strong><small>دفتر تسویهٔ طلا · پنل کارکنان</small></div></div>
      <h1>ورود به پنل</h1>
      <p class="lede">این پنل ویژهٔ کارکنان مجاز است. نام کاربری و گذرواژهٔ خود را وارد کنید.</p>
      ${err}${validation}
      <form data-form="login" novalidate>
        <div class="login-field"><label for="login-username">نام کاربری</label><p class="login-hint" id="login-username-hint">نام کاربری اختصاصی شما</p><input id="login-username" name="username" autocomplete="username" dir="ltr" required aria-describedby="login-username-hint"></div>
        <div class="login-field"><label for="login-password">گذرواژه</label><p class="login-hint" id="login-password-hint">گذرواژهٔ حساب پنل</p><input id="login-password" name="password" type="password" autocomplete="current-password" required aria-describedby="login-password-hint"></div>
        <button class="primary" type="submit" aria-label="ورود">ورود به پنل</button>
      </form>
      <p class="login-foot">ورود فقط با نام کاربری و گذرواژهٔ حساب پنل امکان‌پذیر است.</p>
      <p class="help">ورود بدون تلگرام است. تأییدهای حساس با روش مصوب WebAuthn/Passkey (کلید امنیتی یا اثر انگشت دستگاه) انجام می‌شود؛ ورود دوبارهٔ گذرواژه به‌عنوان تأیید پذیرفته نیست. <a href="#" ${act('nav', 'data-screen="group-access"')}>ادامهٔ نمونهٔ پنل</a></p>
      <details><summary>بازیابی حساب مالک</summary>
        <form data-form="recover" novalidate>
          <div class="login-field"><label for="rec-username">نام کاربری مالک</label><input id="rec-username" name="recoverUsername" autocomplete="username" dir="ltr"></div>
          <div class="login-field"><label for="rec-code">کد بازیابی</label><input id="rec-code" name="recoveryCode" autocomplete="one-time-code" dir="ltr"></div>
          <div class="login-field"><label for="rec-pass">گذرواژهٔ جدید</label><input id="rec-pass" name="newPassword" type="password" autocomplete="new-password" dir="ltr"></div>
          <button class="primary" type="button" ${act('notice', 'data-message="بازیابی حساب مالک (نمونه): کد یک‌بارمصرف بررسی، همهٔ نشست‌ها و کلیدهای قدیمی باطل و گذرواژه بازنشانی می‌شود."')}>بازیابی حساب مالک</button>
        </form>
        <p class="help">هر کد بازیابی فقط یک‌بار معتبر است؛ پس از راه‌اندازی اولیهٔ مالک، ۱۰ کد بازیابی فقط یک‌بار نمایش داده می‌شود.</p>
      </details>
    </main></div>`;
  }

  function renderPlaceholder(id) {
    return pageHead('GoldSettle', NAV_LABELS[id] || 'صفحه', 'این صفحه بخشی از جریان اصلی محصول است و در این بستهٔ طراحی Q-17 بازبینی نمی‌شود. از نوار «صفحه» در بالای نمونه یا صفحهٔ فهرست، صفحات نیازمند تصویب را انتخاب کنید.', `<a class="pill" href="index.html">بازگشت به فهرست طراحی</a>`)
      + emptyBlock('صفحهٔ نمونه برای این بخش ساخته نشده است', 'این صفحه در محصول موجود است و توسط کارت‌های Q-17 تغییری نمی‌کند.');
  }

  const RENDERERS = {
    trades: screenTrades,
    credit: screenCredit,
    netting: screenNetting,
    shares: screenShares,
    allocation: screenAllocation,
    carryover: screenCarryover,
    reallocation: screenReallocation,
    collection: screenCollection,
    surplus: screenSurplus,
    masking: screenMasking,
    authority: screenAuthority,
    members: screenMembers,
    'members-customer': screenMembersCustomer,
    'group-access': screenGroupAccess,
    'member-access': screenMemberAccess,
    staff: screenStaff,
    login: screenLogin
  };

  // ---------- shell ----------
  function visibleTabs(role) { return ROLE_TABS[role] || ROLE_TABS.owner; }

  function ribbon() {
    const tabs = visibleTabs(S.role);
    const steps = [
      { tab: 'inbox', label: 'پیام‌های دریافتی', value: fa(SYN.queueStats.inbox), target: 'inbox' },
      { tab: 'requests', label: 'درخواست‌های تازه', value: fa(SYN.queueStats.requests), target: 'allocation' },
      { tab: 'orders', label: 'دستورها', value: fa(SYN.queueStats.orders), target: 'reallocation' },
      { tab: 'reviews', label: 'اسناد ماک', value: fa(SYN.queueStats.statements), target: 'shares' },
      { tab: 'dashboard', label: 'تسویهٔ ماک', value: toman(SYN.queueStats.paidIrr), target: 'masking' }
    ].filter(s => tabs.includes(s.tab));
    return `<div class="flow-ribbon" aria-label="وضعیت زنجیرهٔ تسویه"><div class="ribbon-inner">${steps.map((s, i) => `${i ? '<span class="ribbon-sep" aria-hidden="true">←</span>' : ''}<button type="button" class="ribbon-step has" ${act('nav', `data-screen="${s.target}"`)}><i>${s.tab === 'dashboard' ? '' : s.value}</i><span>${s.label}</span>${s.tab === 'dashboard' ? `<small>${s.value}</small>` : ''}</button>`).join('')}</div></div>`;
  }

  function renderShell() {
    const meta = SCREEN_META[S.screen] || { title: NAV_LABELS[S.screen] || 'بازبینی طراحی', nav: S.screen, roles: Object.keys(ROLE_NAMES) };
    const tabs = visibleTabs(S.role);
    const renderer = RENDERERS[S.screen];
    let content;
    if (!meta.roles || !meta.roles.includes(S.role)) {
      content = pageHead('بازبینی طراحی', meta.title, '', '') + permissionBlock('این صفحه برای نقش انتخاب‌شده («' + ROLE_NAMES[S.role] + '») در نمونهٔ طراحی قابل مشاهده نیست؛ دسترسی واقعی را سرور تعیین می‌کند.');
    } else if (!renderer) {
      content = renderPlaceholder(meta.nav);
    } else {
      content = renderer();
      if (['loading', 'error', 'permission', 'empty'].includes(S.variant) && content.indexOf('<h1') === -1) {
        content = pageHead('بازبینی طراحی · ' + (meta.task || 'Q-17'), meta.title, meta.note || 'وضعیت صفحه در قالب ناوبری و عنوان ثابت صفحه نمایش داده می‌شود.', '') + content;
      }
    }
    const alerts = S.acked ? 0 : SYN.queueStats.memberAlerts;
    const bell = (S.role === 'owner' || S.role === 'operator') ? `<span class="bell-wrap"><button type="button" class="icon-btn" aria-label="اعلان‌های عضویت" aria-expanded="${S.bell}" ${act('toggle-bell')}>🔔${alerts > 0 ? `<span class="bell-dot">${fa(alerts)}</span>` : ''}</button></span>` : '';
    const popover = (S.bell && (S.role === 'owner' || S.role === 'operator')) ? `<div class="popover" role="dialog" aria-label="اعلان‌های عضویت"><div class="popover-head"><strong>اعلان‌های خروج اعضا</strong><button type="button" class="sm ghost" ${act('toggle-bell')}>بستن</button></div>
      <div class="padded">${S.acked ? '<p class="empty">اعلان بررسی‌نشده‌ای وجود ندارد.</p>' : `<div class="stack"><div class="subpanel"><strong>زهرا رضایی · <bdi class="bdi-box">1000203</bdi></strong><small>گروه زرین‌مهر · خروج از گروه · ۱۴۰۴/۱۰/۲۴ ۰۹:۱۵</small><p class="help">دسترسی این عضو به‌صورت خودکار لغو نشد؛ خروج فقط علامت‌گذاری شده است.</p><button type="button" class="sm primary" ${act('ack')}>علامت‌گذاری بررسی‌شده</button></div></div>`}<p class="help" style="margin-top:8px">اعلان‌ها فقط تعداد و جزئیات رویداد خروج را نشان می‌دهند؛ تغییر نقش با تأیید مستقل انجام می‌شود.</p></div></div>` : '';

    const tools = `<div class="topbar-tools">${bell}<span class="role-chip">${ROLE_NAMES[S.role]}</span><span>تلگرام · محیط محلی</span><button type="button" class="icon-btn" aria-label="تغییر روشنایی" title="تغییر روشنایی" ${act('toggle-theme')}>${S.theme === 'dark' ? '☀' : '☾'}</button></div>`;

    if (S.role === 'manager') {
      const managerTabs = `<div class="cm-tabs" role="tablist">${[['dashboard', 'داشبورد تسویه'], ['settlement', 'بستن روز و موارد زمانی'], ['authority', 'اختیارات و صف']].map(([k, l]) => `<button type="button" role="tab" aria-selected="${meta.nav === k}" ${act('nav', `data-screen="${k === 'dashboard' ? 'masking' : k === 'settlement' ? 'carryover' : 'authority'}"`)}>${l}</button>`).join('')}</div>`;
      return `<div class="app shell-plain"><div class="content main-col">
        <header class="topbar"><button type="button" class="nav-burger" aria-label="باز کردن منو" disabled>☰</button><div class="topbar-crumb"><small>GoldSettle · ${ROLE_NAMES.manager}</small><strong>${meta.title}</strong></div>${tools}</header>
        ${S.bell ? popover : ''}
        <main>${managerTabs}<p class="note">نمای مدیر (بدون ریل): در محصول واقعی این شاخه «داشبورد تسویه» و «بستن روز و موارد زمانی» را نشان می‌دهد؛ بخش «اختیارات و صف» برای مدیر در همین شاخه افزوده می‌شود. کنترل‌های این نمونه فقط برای بازبینی است.</p>${content}</main>
      </div></div>`;
    }

    const groups = NAV_GROUPS.map(g => ({ label: g.label, items: g.items.filter(k => tabs.includes(k)) })).filter(g => g.items.length);
    const rail = `<aside class="rail" id="rail">
      <div class="rail-head"><div class="brand"><div class="logo" aria-hidden="true">GS</div><div class="brand-t"><strong>GoldSettle</strong><small>دفتر تسویهٔ طلا</small></div></div></div>
      <nav class="rail-nav" aria-label="ناوبری پنل">${groups.map(g => `<div class="rail-group"><span class="rail-group-t">${g.label}</span>${g.items.map(k => `<button type="button" class="rail-link${meta.nav === k ? ' on' : ''}" ${meta.nav === k ? 'aria-current="page"' : ''} title="${NAV_LABELS[k]}" ${act('nav', `data-screen="${navTarget(k)}"`)}><span class="rail-ico">${icon(k)}</span><span class="rail-label">${NAV_LABELS[k]}</span>${k === 'inbox' ? `<i class="rail-badge" aria-hidden="true">${fa(SYN.queueStats.inbox)}</i>` : ''}</button>`).join('')}</div>`).join('')}</nav>
      <div class="rail-foot"><span class="rail-env"><i aria-hidden="true"></i>محیط محلی · کیمیای ماک</span><small style="color:var(--band-muted)">نمونهٔ طراحی · دادهٔ ساختگی</small></div>
    </aside><div class="rail-scrim" aria-hidden="true" ${act('close-rail')}></div>`;
    const ctx = meta.context ? `<div class="context-bar"><span>${esc(meta.context)}</span></div>` : '';
    return `<div class="app rail-shell${S.railOpen ? ' rail-open' : ''}">${rail}
      <div class="content main-col">
        <header class="topbar"><button type="button" class="nav-burger" aria-label="باز کردن منو" aria-controls="rail" aria-expanded="${S.railOpen}" ${act('open-rail')}>☰</button><div class="topbar-crumb"><small>GoldSettle · ${ROLE_NAMES[S.role]}${meta.task ? ' · ' + meta.task : ''}</small><strong>${esc(meta.title)}</strong></div>${tools}</header>
        ${popover}
        ${ribbon()}
        <main>${ctx}${content}</main>
      </div>
    </div>`;
  }

  function navTarget(k) {
    return ({ inbox: 'inbox', trades: 'trades', requests: 'allocation', reviews: 'shares', orders: 'reallocation', settlement: 'carryover', groups: 'group-access', customers: 'credit', staff: 'staff', netting: 'netting', dashboard: 'masking', authority: 'authority', activity: 'activity', login: 'login' })[k] || k;
  }

  // ---------- demo toolbar (review only) ----------
  const VARIANT_LABELS = { default: 'حالت پیش‌فرض', form: 'فرم باز', loading: 'در حال بارگذاری', empty: 'خالی', error: 'خطا', validation: 'خطای اعتبارسنجی/تعارض', success: 'موفقیت', confirm: 'تأیید مستقل', permission: 'بدون دسترسی', pending: 'در انتظار تصمیم مالک' };

  function renderDemoBar() {
    if (S.embed) return '';
    const screens = Object.entries(SCREEN_META).map(([k, m]) => `<option value="${k}" ${S.screen === k ? 'selected' : ''}>${m.task} — ${esc(m.title)}</option>`).join('');
    const roles = Object.entries(ROLE_NAMES).map(([k, l]) => `<option value="${k}" ${S.role === k ? 'selected' : ''}>${l}</option>`).join('');
    const variants = Object.entries(VARIANT_LABELS).map(([k, l]) => `<option value="${k}" ${S.variant === k ? 'selected' : ''}>${l}</option>`).join('');
    return `<div class="demo-bar" role="region" aria-label="نوار بازبینی طراحی (در محصول نیست)">
      <strong>GoldSettle · بازبینی طراحی Q-17</strong><span class="demo-tag">نوار بازبینی — بخشی از محصول نیست</span>
      <label>صفحه<select id="demo-screen">${screens}</select></label>
      <label>نقش<select id="demo-role">${roles}</select></label>
      <label>وضعیت<select id="demo-variant">${variants}</select></label>
      <button type="button" ${act('toggle-theme')}>روشن/تاریک</button>
      <a href="boards.html?screen=${encodeURIComponent(S.screen)}">نمای چهارگانه (دسکتاپ/موبایل × روشن/تاریک)</a>
      <a href="index.html">فهرست</a>
      <a href="design-system.html">سیستم طراحی</a>
    </div>`;
  }

  // ---------- render ----------
  function render() {
    try { document.documentElement.dataset.theme = S.theme; } catch (e) {}
    document.documentElement.lang = 'fa';
    document.documentElement.dir = 'rtl';
    document.body.classList.toggle('embed', S.embed);
    const meta = SCREEN_META[S.screen] || {};
    document.title = (meta.title || 'بازبینی طراحی') + ' · GoldSettle Q-17';
    const modalInfo = (S.variant === 'confirm' && CONFIRM_INFO[S.screen]) ? { action: CONFIRM_INFO[S.screen].action, subject: CONFIRM_INFO[S.screen].subject } : null;
    const modal = S.modal || modalInfo;
    const bar = document.getElementById('demo-bar');
    if (bar) bar.innerHTML = renderDemoBar();
    const app = document.getElementById('app');
    const bodyHtml = S.screen === 'login' ? screenLogin() : renderShell();
    app.innerHTML = (S.embed ? '' : `<div class="demo-note">داده‌های این نمونه ساختگی‌اند و هیچ اتصال یا عملیات واقعی انجام نمی‌شود. برای بازبینی هر صفحه، نوار بالا را تغییر دهید یا از صفحهٔ «نمای چهارگانه» دسکتاپ/موبایل و روشن/تاریک را ببینید. همهٔ صفحات و ۹ وضعیت (پیش‌فرض، فرم، بارگذاری، خالی، خطا، اعتبارسنجی، موفقیت، تأیید، بدون دسترسی، در انتظار تصمیم مالک) قابل انتخاب‌اند.</div>`) + bodyHtml + (modal ? approvalModal(modal) : '');
    bind();
  }

  function bind() {
    const bar = document.getElementById('demo-bar');
    if (bar) {
      const s = bar.querySelector('#demo-screen'); if (s) s.onchange = () => { S.screen = s.value; S.variant = 'default'; S.form = ''; S.notice = ''; S.modal = null; syncUrl(); render(); window.scrollTo(0, 0); };
      const r = bar.querySelector('#demo-role'); if (r) r.onchange = () => { S.role = r.value; S.notice = ''; S.modal = null; syncUrl(); render(); };
      const v = bar.querySelector('#demo-variant'); if (v) v.onchange = () => { S.variant = v.value; S.notice = ''; S.modal = null; syncUrl(); render(); };
    }
    const app = document.getElementById('app');
    app.onclick = event => {
      const el = event.target.closest('[data-act]');
      if (!el) return;
      const kind = el.getAttribute('data-act');
      if (kind === 'nav') { S.screen = el.getAttribute('data-screen'); S.variant = 'default'; S.form = ''; S.notice = ''; S.modal = null; S.railOpen = false; syncUrl(); render(); window.scrollTo(0, 0); }
      else if (kind === 'select-trade') { S.trade = el.getAttribute('data-id'); S.form = ''; render(); }
      else if (kind === 'open-form') { S.form = el.getAttribute('data-form') || ''; S.variant = S.variant === 'validation' ? 'default' : S.variant; render(); }
      else if (kind === 'close-form') { S.form = ''; render(); }
      else if (kind === 'toggle-edit') { S.allocationEdit = !S.allocationEdit; render(); }
      else if (kind === 'select-netting') { S.selectedNetting = el.getAttribute('data-id'); render(); }
      else if (kind === 'toggle-theme') { S.theme = S.theme === 'dark' ? 'light' : 'dark'; syncUrl(); render(); }
      else if (kind === 'toggle-bell') { S.bell = !S.bell; render(); }
      else if (kind === 'ack') { S.acked = true; S.bell = true; S.notice = 'اعلان خروج علامت‌گذاری بررسی‌شده شد.'; render(); }
      else if (kind === 'open-rail') { S.railOpen = true; render(); }
      else if (kind === 'close-rail') { S.railOpen = false; render(); }
      else if (kind === 'notice') { S.notice = el.getAttribute('data-message') || ''; render(); }
      else if (kind === 'approval') { S.modal = { action: el.getAttribute('data-action') || 'عملیات حساس', subject: el.getAttribute('data-subject') || '', different: el.getAttribute('data-different') === '1' }; render(); }
      else if (kind === 'modal-confirm') { S.modal = { pending: true, action: S.modal?.action || 'عملیات', subject: S.modal?.subject || '' }; render(); setTimeout(() => { const m = S.modal; S.modal = null; S.notice = 'تأیید مستقل دریافت شد؛ ' + (SUCCESS_TEXT[S.screen] || 'عملیات ثبت شد.'); render(); }, 450); }
      else if (kind === 'modal-cancel') { S.modal = null; S.notice = 'عملیات لغو شد.'; render(); }
      else if (kind === 'modal-inbox') { S.modal = Object.assign({}, S.modal, { inbox: true }); render(); }
      else if (kind === 'modal-reject') { S.modal = null; S.notice = 'درخواست رد شد؛ عملیاتی انجام نشد.'; render(); }
      else if (kind === 'modal-copy') { S.notice = 'فرمان تأیید کپی شد (نمونه).'; S.modal = null; render(); }
    };
    app.onchange = event => {
      const el = event.target;
      if (el.name === 'pickMember') { const input = app.querySelector('input[name="userId"]'); if (input && el.value) input.value = el.value; }
      if (el.name === 'pickSender') { const input = app.querySelector('input[name="customerSender"]'); if (input && el.value) input.value = el.value; }
      if (el.name === 'repMember') { const t = app.querySelector('input[name="telegramUserId"]'); if (t && el.value) t.value = el.value; }
      if (el.name === 'customerTelegramPicker') { const t = app.querySelector('input[name="telegramUserId"]'); if (t && el.value) t.value = el.value; }
      if (el.name === 'surplusOption') { S.surplusOption = el.value; render(); }
      if (el.name === 'maskingPolicy') { S.maskingPolicy = el.value; }
    };
    app.onsubmit = event => {
      event.preventDefault();
      const form = event.target;
      const name = form.getAttribute('data-form');
      if (name === 'trade') {
        const req = ['customer', 'direction', 'kind', 'amount', 'unit', 'source'];
        const missing = req.filter(k => !(form.elements[k] && String(form.elements[k].value).trim()));
        if (missing.length) { S.variant = 'validation'; render(); return; }
        S.form = ''; S.notice = 'پیش‌نویس معامله ثبت شد؛ برای تأیید، کارمند دیگری باید آن را تأیید کند.'; render();
      } else if (name === 'login') {
        const u = form.elements.username && String(form.elements.username.value).trim();
        const p = form.elements.password && String(form.elements.password.value);
        if (!u || !p) { S.variant = 'validation'; render(); return; }
        S.variant = 'default'; S.notice = 'ورود موفق (نمونهٔ طراحی).'; S.screen = 'group-access'; syncUrl(); render();
      } else if (name === 'credit') {
        const val = form.elements.ceilingToman && String(form.elements.ceilingToman.value).trim();
        if (!val) { S.variant = 'validation'; render(); return; }
        S.notice = 'سقف بدهی برای تأیید مستقل آماده شد.'; S.modal = { action: 'تعیین سقف بدهی', subject: 'شرکت زرین‌مهر (10012)' }; render();
      }
    };
  }

  function syncUrl() {
    try {
      const next = new URLSearchParams(location.search);
      next.set('screen', S.screen); next.set('role', S.role); next.set('theme', S.theme);
      if (S.variant === 'default') next.delete('variant'); else next.set('variant', S.variant);
      history.replaceState(null, '', location.pathname + '?' + next.toString() + location.hash);
    } catch (e) {}
  }

  // boot
  document.addEventListener('DOMContentLoaded', render);
  if (document.readyState === 'complete' || document.readyState === 'interactive') render();
})();
