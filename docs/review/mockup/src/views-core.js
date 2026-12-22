/* GoldSettle mockup views, part 1: login, shell, home, inbox, requests, orders. */
(function () {
  'use strict';
  const M = window.M, e = M.esc, S = () => M.state;
  M.V = '';

  M.tag = (t, k) => '<span class="tag ' + (k || '') + '">' + e(t) + '</span>';
  const tag = M.tag;
  M.btn = (label, act, attrs, cls) => '<button type="button" class="btn ' + (cls || '') + '" data-act="' + act + '" ' + (attrs || '') + '>' + label + '</button>';
  const btn = M.btn;
  const avatar = name => '<span class="avatar" aria-hidden="true">' + e((name || '?').trim().slice(0, 1)) + '</span>';
  const who = (name, sub) => '<span class="who">' + avatar(name) + '<span class="who-t"><b>' + e(name) + '</b>' + (sub ? '<small>' + sub + '</small>' : '') + '</span></span>';
  M.ltr = v => '<bdi class="ltr" dir="ltr">' + e(v) + '</bdi>';
  const ltr = M.ltr;
  M.empty = t => '<p class="empty">' + e(t) + '</p>';
  const empty = M.empty;
  const metric = (label, value, sub) => '<article class="metric"><span class="metric-l">' + e(label) + '</span><strong class="metric-v">' + value + '</strong>' + (sub ? '<span class="metric-s">' + sub + '</span>' : '') + '</article>';

  /* ================= login ================= */
  function login() {
    const s = S();
    const roles = Object.keys(M.ROLES).map(r => '<button type="button" class="role-card ' + (s.loginRole === r ? 'on' : '') + '" data-act="pick-role" data-role="' + r + '"><strong>' + M.ROLES[r] + '</strong><small>' + ({ owner: 'همهٔ بخش‌ها و عملیات حساس با تأیید مستقل', operator: 'صف پیام، درخواست‌ها، صف فیش، بستن روز، دستورها', accountant: 'صف پیام، دستورها، داشبورد', manager: 'داشبورد تسویه، فرمان سیاست، بستن روز' }[r]) + '</small></button>').join('');
    return '<div class="login-wrap"><div class="login-card">' +
      '<div class="brand-lg"><span class="logo">GS</span><div><strong>GoldSettle</strong><small>پایلوت عملیات تسویه · محیط محلی · کیمیای ماک</small></div></div>' +
      '<h1>ورود به پنل</h1><p class="lede">این یک نمونهٔ کامل و تعاملی از اپلیکیشن است؛ داده‌ها ساختگی‌اند و در همین صفحه می‌مانند.</p>' +
      '<div class="role-grid" role="group" aria-label="نقش">' + roles + '</div>' +
      '<form class="login-form" data-form="login"><label>کلید دسترسی پنل <small>در نسخهٔ نمایشی ازپیش پر شده است</small><input name="key" dir="ltr" value="demo-key-0000000000000000000000000000000000000000000000000000" required></label>' +
      '<button class="btn primary wide" type="submit">ورود به پنل</button></form>' +
      '<div class="login-foot"><button type="button" class="btn link" data-act="cust-login-page">ورود به اپ مشتری آزمایشی</button><span>یا</span><button type="button" class="btn link" data-act="sim-open">باز کردن شبیه‌ساز تلگرام</button></div>' +
      '</div></div>';
  }
  M.login = login;

  /* ================= shell ================= */
  const NAV = [
    ['home', 'مرکز عملیات'], ['inbox', 'صف پیام‌ها'], ['requests', 'درخواست‌های حساب'], ['reviews', 'صف بررسی فیش'],
    ['settlement', 'بستن روز و موارد زمانی'], ['orders', 'دستورهای پرداخت'], ['groups', 'اتصال گروه‌ها'],
    ['customers', 'مدیریت مشتریان'], ['dashboard', 'داشبورد تسویه'], ['activity', 'سابقه ارسال و دریافت']
  ];
  M.navFor = role => {
    let items = NAV.slice();
    if (role === 'accountant') items = items.filter(i => !['reviews', 'requests', 'settlement', 'groups', 'customers', 'activity'].includes(i[0]));
    else if (role === 'operator') items = items.filter(i => !['groups', 'customers', 'activity'].includes(i[0]));
    else if (role === 'manager') items = items.filter(i => ['dashboard', 'settlement'].includes(i[0]));
    return items;
  };
  function counts() {
    const s = S();
    return {
      inbox: s.messages.filter(m => ['review', 'received'].includes(m.status)).length,
      requests: s.requests.filter(r => r.status === 'draft').length,
      reviews: s.reviews.filter(r => ['open', 'matched', 'posted'].includes(r.status)).length,
      orders: s.orders.filter(o => ['queued', 'pending'].includes(o.instructionStatus)).length,
      settlement: s.cases.filter(c => c.status !== 'closed').length,
      groups: s.groups.filter(g => !g.revokedAt && g.members.some(m => m.flag)).length
    };
  }
  M.counts = counts;

  function pageLede(tab) {
    return ({
      home: 'پیام تلگرام، دستور پرداخت و دو سند ماک در یک پرونده', inbox: 'پیام‌های دریافتی گروه‌ها؛ برداشت، بررسی و ساخت درخواست حساب',
      requests: 'پیش‌نویس، تأیید مستقل حساب، پیشنهاد سهم و رزرو دستور', reviews: 'تطبیق فیش با دستور، ثبت دو سند ماک و تحویل خلاصهٔ مجاز',
      settlement: 'بستن روز تهران، مرز ۱۸:۰۰ و پرونده‌های زمانی', orders: 'دستورهای پرداخت، ارسال، لغو و مبلغ مانده',
      groups: 'اتصال گروه، اعضای مشاهده‌شده، نقش‌ها و دسترسی فرستنده', customers: 'پروندهٔ محرمانهٔ مشتریان، گروه‌ها، نمایندگان و مانده',
      dashboard: 'تکمیل، گردش تأییدشده، تأخیرها و سیاست‌های مدیر', activity: 'هر رویداد ارسال و دریافت با زمان تهران'
    })[tab] || '';
  }
  function flowRibbon() {
    const s = S();
    const steps = [
      ['پیام', s.messages.filter(m => m.status !== 'ignored').length, 'دریافتی‌ها'],
      ['درخواست', s.requests.length, 'حساب'],
      ['تأیید', s.requests.filter(r => r.verified).length, 'مستقل'],
      ['دستور', s.orders.length, 'پرداخت'],
      ['فیش', s.reviews.length, 'بررسی'],
      ['دو سند', s.reviews.filter(r => r.posting.state === 'verified').length, 'ماک'],
      ['خلاصه', s.reviews.filter(r => r.posting.delivery && r.posting.delivery.state === 'sent').length, 'تحویل']
    ];
    return '<div class="ribbon-inner">' + steps.map((x, i) => '<button type="button" class="ribbon-step' + (x[1] ? ' has' : '') + '" data-act="go" data-tab="' + ['inbox', 'requests', 'requests', 'orders', 'reviews', 'reviews', 'reviews'][i] + '"><i>' + M.fa(x[1]) + '</i><span>' + e(x[0]) + '</span><small>' + e(x[2]) + '</small></button>' + (i < steps.length - 1 ? '<span class="ribbon-sep" aria-hidden="true">←</span>' : '')).join('') + '</div>';
  }

  const ICON = {
    home: '<path d="M3 10.5 12 3l9 7.5"/><path d="M5 9.5V21h14V9.5"/><path d="M9.5 21v-6h5v6"/>',
    inbox: '<path d="M3 13h5l1.5 3h5L16 13h5"/><path d="M5 5h14l2 8v6H3v-6z"/>',
    requests: '<path d="M6 3h9l4 4v14H6z"/><path d="M15 3v4h4"/><path d="M9 12h7M9 16h5"/>',
    reviews: '<circle cx="11" cy="11" r="6.5"/><path d="m16 16 4.5 4.5"/><path d="M8.5 11l1.8 1.8 3.2-3.6"/>',
    orders: '<rect x="3" y="6" width="18" height="12" rx="2"/><circle cx="12" cy="12" r="2.5"/><path d="M6 9v6M18 9v6"/>',
    settlement: '<circle cx="12" cy="12" r="8.5"/><path d="M12 7v5l3.5 2"/>',
    groups: '<circle cx="9" cy="8" r="3.2"/><path d="M3 20c0-3.3 2.7-5.5 6-5.5s6 2.2 6 5.5"/><circle cx="17" cy="9" r="2.4"/><path d="M17 14.5c2 .4 4 1.9 4 4.5"/>',
    customers: '<rect x="3" y="5" width="18" height="15" rx="2"/><circle cx="9" cy="11.5" r="2.2"/><path d="M5.5 17c.6-1.8 2-2.7 3.5-2.7s2.9.9 3.5 2.7"/><path d="M15 10h3.5M15 13.5h3"/>',
    dashboard: '<path d="M4 20V10M10 20V4M16 20v-7M21 20H3"/>',
    activity: '<path d="M3 12h4l2.5-6 5 12 2.5-6h4"/>'
  };
  const ico = k => '<svg class="ico" viewBox="0 0 24 24" aria-hidden="true" focusable="false">' + (ICON[k] || '') + '</svg>';
  const NAV_GROUPS = [
    { label: 'گردش کار روزانه', items: ['home', 'inbox', 'requests', 'reviews', 'orders'] },
    { label: 'مدیریت و پایش', items: ['settlement', 'groups', 'customers', 'dashboard', 'activity'] }
  ];

  function shell() {
    const s = S(), V = M.V, c = counts();
    const nav = M.navFor(s.role);
    const cur = nav.find(n => n[0] === s.tab) || nav[0];
    const roleChip = '<span class="role-chip" title="نقش نمایشی">' + M.ROLES[s.role] + '</span>';
    const themeBtn = '<button type="button" class="icon-btn" data-act="toggle-theme" aria-label="تغییر روشنایی">' + (s.theme === 'dark' ? '☀' : '☾') + '</button>';
    const tools = roleChip + '<button type="button" class="btn ghost sm" data-act="sim-open">شبیه‌ساز تلگرام</button>' + themeBtn + '<button type="button" class="btn ghost sm" data-act="reset">شروع تازه</button><button type="button" class="btn ghost sm" data-act="logout">خروج</button>';
    if (V === 'b') {
      const labelOf = {};
      nav.forEach(n => { labelOf[n[0]] = n[1]; });
      const groups = NAV_GROUPS.map(g => ({ label: g.label, items: g.items.filter(id => labelOf[id]) })).filter(g => g.items.length);
      const railNav = groups.map(g =>
        '<div class="rail-group"><span class="rail-group-t">' + e(g.label) + '</span>' +
        g.items.map(id => {
          const on = s.tab === id, n = c[id];
          return '<button type="button" class="rail-link' + (on ? ' on' : '') + (n ? ' has-badge' : '') + '" data-act="go" data-tab="' + id + '"' + (on ? ' aria-current="page"' : '') + ' title="' + e(labelOf[id]) + '">' +
            '<span class="rail-ico">' + ico(id) + '</span><span class="rail-label">' + e(labelOf[id]) + '</span>' + (n ? '<i class="rail-badge">' + M.fa(n) + '</i>' : '') + '</button>';
        }).join('') + '</div>'
      ).join('');
      const toggleLabel = s.navCollapsed ? 'باز کردن منو' : 'جمع کردن منو';
      const shellCls = 'app v-b rail-shell' + (s.navCollapsed ? ' rail-collapsed' : '') + (s.navOpen ? ' rail-open' : '');
      return '<div class="' + shellCls + '">' +
        '<aside class="rail" id="rail"><div class="rail-head"><div class="brand"><span class="logo">GS</span><div class="brand-t"><strong>GoldSettle</strong><small>دفتر تسویهٔ طلا</small></div></div>' +
        '<button type="button" class="rail-toggle" data-act="nav-toggle" aria-label="' + toggleLabel + '" title="' + toggleLabel + '"><svg class="ico" viewBox="0 0 24 24" aria-hidden="true"><path d="M9 6l6 6-6 6"/></svg></button></div>' +
        '<nav class="rail-nav" aria-label="ناوبری پنل">' + railNav + '</nav>' +
        '<div class="rail-foot"><span class="rail-env"><i></i>محیط نمایشی · کیمیای ماک</span><small>دادهٔ ساختگی · بدون اتصال واقعی</small></div></aside>' +
        '<div class="rail-scrim" data-act="nav-close" aria-hidden="true"></div>' +
        '<div class="main-col"><header class="topbar"><button type="button" class="nav-burger" data-act="nav-open" aria-label="باز کردن منو" aria-controls="rail" aria-expanded="' + (s.navOpen ? 'true' : 'false') + '"><svg class="ico" viewBox="0 0 24 24" aria-hidden="true"><path d="M4 7h16M4 12h16M4 17h16"/></svg></button>' +
        '<div class="topbar-crumb"><small>GoldSettle · ' + M.ROLES[s.role] + '</small><strong>' + e(cur[1]) + '</strong></div>' +
        '<div class="topbar-tools">' + tools + '</div></header>' +
        '<div class="flow-ribbon" aria-label="وضعیت زنجیرهٔ تسویه">' + flowRibbon() + '</div>' +
        '<main class="page" id="page"><div class="page-head"><div><span class="eyebrow">' + M.ROLES[s.role] + ' · GoldSettle</span><h1>' + cur[1] + '</h1><p class="lede">' + pageLede(s.tab) + '</p></div>' +
        '<div class="page-head-actions">' + (['home', 'inbox'].includes(s.tab) ? btn('شبیه‌سازی پیام جدید مشتری', 'sim-account', '', 'primary') : '') + '</div></div>' + view(s.tab) + '</main></div></div>';
    }
    return '<div class="app v-a side-shell">' +
      '<aside class="sidebar"><div class="brand"><span class="logo">GS</span><div><strong>GoldSettle</strong><small>پایلوت عملیات تسویه</small></div></div>' +
      '<nav aria-label="ناوبری پنل">' + nav.map(n => '<button type="button" class="' + (s.tab === n[0] ? 'on' : '') + '" data-act="go" data-tab="' + n[0] + '"><span>' + n[1] + '</span>' + (c[n[0]] ? '<i>' + M.fa(c[n[0]]) + '</i>' : '') + '</button>').join('') + '</nav>' +
      '<div class="side-foot"><p>محیط محلی · کیمیای ماک</p></div></aside>' +
      '<div class="content"><header class="bar"><div><strong>' + cur[1] + '</strong><small>' + pageLede(s.tab) + '</small></div><div class="bar-tools">' + tools + '</div></header>' +
      '<main class="page" id="page">' + view(s.tab) + '</main></div></div>';
  }
  M.shell = shell;

  function view(tab) {
    switch (tab) {
      case 'home': return home();
      case 'inbox': return inbox();
      case 'requests': return requests();
      case 'reviews': return M.reviews ? M.reviews() : '';
      case 'settlement': return M.settlement ? M.settlement() : '';
      case 'orders': return orders();
      case 'groups': return M.groups ? M.groups() : '';
      case 'customers': return M.customers ? M.customers() : '';
      case 'dashboard': return M.dashboard ? M.dashboard() : '';
      case 'activity': return M.activity ? M.activity() : '';
      default: return home();
    }
  }

  /* ================= home ================= */
  function home() {
    const s = S();
    const activeGroups = s.groups.filter(g => !g.revokedAt);
    const live = s.orders.filter(o => o.instructionStatus !== 'cancelled');
    const outstanding = live.reduce((a, o) => a + o.remainingToman, 0);
    const paid = live.reduce((a, o) => a + o.paidToman, 0);
    const inboxN = s.messages.filter(m => ['review', 'received'].includes(m.status)).length;
    const todo = [];
    if (inboxN) todo.push({ tab: 'inbox', text: M.fa(inboxN) + ' پیام در صف رسیدگی', sub: 'بررسی و تعیین وضعیت' });
    const draftN = s.requests.filter(r => r.status === 'draft').length;
    if (draftN) todo.push({ tab: 'requests', text: M.fa(draftN) + ' درخواست حساب در انتظار تأیید مستقل', sub: 'تأیید مالک از طریق ربات خصوصی' });
    const revN = s.reviews.filter(r => ['open', 'matched', 'posted'].includes(r.status)).length;
    if (revN) todo.push({ tab: 'reviews', text: M.fa(revN) + ' فیش در صف بررسی', sub: 'تطبیق، دو سند ماک، خلاصه' });
    const ordN = s.orders.filter(o => ['queued', 'pending'].includes(o.instructionStatus)).length;
    if (ordN) todo.push({ tab: 'orders', text: M.fa(ordN) + ' دستور در صف ارسال', sub: 'ارسال به گروه پرداخت‌کننده' });
    const casN = s.cases.filter(c => c.status !== 'closed').length;
    if (casN) todo.push({ tab: 'settlement', text: M.fa(casN) + ' پروندهٔ زمانی باز', sub: 'مرز ۱۸:۰۰ و پیگیری' });
    for (const g of activeGroups) for (const m of g.members.filter(x => x.flag)) todo.push({ tab: 'groups', text: m.name + ' از «' + g.title + '» خارج شده', sub: 'فقط علامت‌گذاری — بدون لغو خودکار دسترسی', warn: true });

    const tiles = '<div class="metrics">' +
      metric('گروه‌های متصل', M.fa(activeGroups.length) + ' · ' + M.fa(s.customers.length) + ' مشتری') +
      metric('پیام‌های نیازمند رسیدگی', M.fa(inboxN)) +
      metric('مانده دستورها', M.toman(outstanding)) +
      metric('تسویه ماک', M.toman(paid)) + '</div>';
    const todoBlock = '<section class="card"><div class="card-h"><h2>اقدام‌های امروز</h2><span class="muted">' + M.fa(todo.length) + ' مورد</span></div>' +
      (todo.length ? '<ul class="todo">' + todo.map(t => '<li><span class="todo-dot ' + (t.warn ? 'warn' : '') + '"></span><div><b>' + e(t.text) + '</b><small>' + e(t.sub) + '</small></div>' + btn('باز کردن', 'go', 'data-tab="' + t.tab + '"', 'ghost sm') + '</li>').join('') + '</ul>' : empty('موردی نیازمند اقدام نیست.')) + '</section>';
    const flowBlock = '<section class="card"><div class="card-h"><h2>مسیر کامل یک پرداخت</h2><span class="muted">برای نمایش به کارفرما</span></div><ol class="flow">' + [
      ['پیام گروه', 'مشتری حساب را معرفی می‌کند؛ اپراتور در صف پیام‌ها بررسی می‌کند.'],
      ['درخواست حساب', 'پیش‌نویس با مقادیر پیشنهادی از پیام ساخته می‌شود.'],
      ['تأیید مستقل', 'مالک با فرمان خصوصی ربات حساب را تأیید می‌کند.'],
      ['رزرو و دستور', 'سهم پرداخت‌کنندگان رزرو و دستور به گروه‌ها ارسال می‌شود.'],
      ['فیش و دو سند', 'فیش با دستور تطبیق و دو سند ماک ثبت و استعلام می‌شود.'],
      ['خلاصهٔ تحویل', 'فقط خلاصهٔ مجاز به گروه دریافت‌کننده می‌رود؛ بدون اصل فیش.']
    ].map((x, i) => '<li><b>' + e(x[0]) + '</b><span>' + e(x[1]) + '</span></li>').join('') + '</ol></section>';
    const hero = M.V === 'b'
      ? '<section class="hero"><div><h2>نمای روزانه · ۲۴ دی ۱۴۰۵</h2><p>از پیام گروه تا دو سند ماک و خلاصهٔ تحویل — یک زنجیرهٔ قابل ردیابی.</p></div><div class="hero-actions">' + btn('شبیه‌سازی پیام جدید مشتری', 'sim-account', '', 'primary') + btn('باز کردن شبیه‌ساز تلگرام', 'sim-open') + '</div></section>'
      : '<section class="hero"><div><h2>مرکز عملیات GoldSettle</h2><p>پیام تلگرام، دستور پرداخت و دو سند ماک در یک پرونده</p></div><div class="hero-actions">' + btn('بارگذاری پیام نمونه', 'sim-account', '', 'primary') + btn('باز کردن شبیه‌ساز تلگرام', 'sim-open') + '</div></section>';
    return hero + tiles +
      '<p class="health ok">دریافت تلگرام سالم · صف تحلیل خالی است</p><p class="health">آخرین بررسی موفق تلگرام: ' + M.clock(M.now()) + ' · آخرین رویداد دریافتی: ' + M.clock(M.now()) + ' · آخرین تحلیل: ' + M.clock(M.now()) + '</p>' +
      '<div class="grid-2">' + todoBlock + flowBlock + '</div>';
  }

  /* ================= inbox ================= */
  function proposalBlock(m) {
    const p = m.proposal; if (!p) return '';
    return '<div class="extract"><h4>برداشت از پیام</h4><dl class="kv">' +
      '<div><dt>مبلغ</dt><dd>' + M.toman(p.amountToman) + '</dd></div>' +
      '<div><dt>مقصد</dt><dd>' + ltr(p.destination) + '</dd></div>' +
      '<div><dt>صاحب حساب</dt><dd>' + e(p.owner) + '</dd></div>' +
      '<div><dt>سررسید</dt><dd>' + ltr(p.due) + '</dd></div></dl></div>';
  }
  const intentLabel = { account: 'معرفی حساب', receipt: 'فیش', ordinary: 'پیام عادی', unclear: 'نیاز به تفسیر', increase: 'افزایش مبلغ', cancel: 'لغو / توقف' };
  const statusLabel = { review: 'در صف بررسی', received: 'دریافت‌شده', ignored: 'بدون اقدام مالی', ordered: 'دستور صادر شد', booked: 'دو سند ماک' };
  function inbox() {
    const s = S();
    const rows = s.messages.slice().reverse().filter(m => s.showAll || !['ignored', 'ordered'].includes(m.status));
    const head = ['پیام', 'مشتری', 'گروه', 'کانال / قالب', 'برداشت', 'وضعیت', 'اقدام'];
    const table = rows.length ? '<div class="table-wrap"><table><thead><tr>' + head.map(h => '<th>' + h + '</th>').join('') + '</tr></thead><tbody>' + rows.map(m =>
      '<tr class="' + (s.selected === m.id ? 'sel' : '') + '"><td><bdi>#' + M.fa(m.id) + '</bdi><small>' + e((m.text || '').slice(0, 48)) + (m.text && m.text.length > 48 ? '…' : '') + '</small></td>' +
      '<td>' + e(M.customerName(m.customer)) + '</td><td>' + e(M.groupTitle(m.group)) + '</td><td>' + ({ text: 'متن', photo: 'عکس', voice: 'صوت', document: 'فایل', manual: 'ورود دستی' }[m.kind] || m.kind) + ' · ' + (m.channel === 'app' ? 'اپ آزمایشی' : 'تلگرام') + '</td>' +
      '<td>' + e(intentLabel[m.intent] || m.intent) + '</td>' +
      '<td>' + tag(statusLabel[m.status] || m.status, ['review', 'received'].includes(m.status) ? 'amber' : m.status === 'ignored' ? '' : 'green') + '</td>' +
      '<td>' + btn('بررسی', 'open-msg', 'data-id="' + m.id + '"', 'sm') + '</td></tr>').join('') + '</tbody></table></div>' : empty('پیامی در صف نیست. از شبیه‌ساز تلگرام پیام بفرستید یا «نمایش تعیین‌وضعیت‌شده‌ها» را بزنید.');

    const manual = '<details class="fold"><summary>ورود دستی مدرک</summary><form data-form="manual-intake" class="form-grid">' +
      '<label>گروه متصل<select name="group">' + s.groups.filter(g => !g.revokedAt).map(g => '<option value="' + g.id + '">' + e(g.title) + '</option>').join('') + '</select></label>' +
      '<label>منبع مدرک<input name="source" required placeholder="مثلاً ارسال دستی از واتساپ"></label>' +
      '<label>زمان اصلی (تهران)<input name="sentAt" dir="ltr" value="2027-01-14T13:00+03:30" required></label>' +
      '<label class="span-2">متن مدرک<textarea name="text" rows="2" placeholder="متن یا شرح مدرک"></textarea></label>' +
      '<div class="span-2"><button type="submit" class="btn">ثبت برای بررسی</button></div></form></details>';
    const filterBar = '<div class="toolbar"><label class="check"><input type="checkbox" data-act="show-all" ' + (s.showAll ? 'checked' : '') + '> نمایش پیام‌های تعیین‌وضعیت‌شده (' + M.fa(s.messages.length - rows.length) + ')</label><span class="muted">مدل محلی: qwen3.5:4b</span></div>';

    const selected = s.messages.find(m => m.id === s.selected);
    let detail = '';
    if (selected) {
      const m = selected, existingReq = s.requests.find(r => r.messageId === m.id), existingRev = s.reviews.find(r => r.messageId === m.id);
      const p = m.proposal || {};
      let body = '';
      if (m.status === 'ignored') body = '<p class="note">این پیام بدون اقدام مالی آرشیو شده است.</p>';
      else if (m.intent === 'receipt' || existingRev) {
        body = '<p class="note">فیش واریز شناسایی شد.</p>' + (existingRev
          ? '<p>وضعیت بررسی: ' + tag(({ open: 'در صف بررسی', held: 'توقف در مرز ۱۸:۰۰', matched: 'تطبیق‌شده', posted: 'ثبت مالی تأیید شد', delivered: 'خلاصه تحویل شد' }[existingRev.status] || existingRev.status), existingRev.status === 'held' ? 'amber' : 'green') + '</p>' + btn('باز کردن در صف بررسی فیش', 'open-review', 'data-id="' + existingRev.id + '"', 'primary')
          : '<p class="muted">فیش هنوز در صف بررسی نیست.</p>');
      } else if (existingReq) {
        body = '<p class="note">برای این پیام درخواست حساب شمارهٔ ' + M.fa(existingReq.id) + ' ساخته شده است.</p>' + btn('دیدن درخواست حساب', 'open-request', 'data-id="' + existingReq.id + '"', 'primary');
      } else if (m.intent === 'account' || m.intent === 'unclear') {
        body = '<form data-form="create-request" data-id="' + m.id + '" class="entryform"><h3>پیش‌نویس درخواست حساب</h3>' +
          '<div class="form-grid">' +
          '<label>مبلغ درخواست (تومان)<input name="amount" inputmode="numeric" required value="' + (p.amountToman || '') + '"></label>' +
          '<label>سررسید میلادی<input name="due" type="date" required value="' + (p.due || '') + '"></label>' +
          '<label>حداکثر سهم (تومان)<input name="maximum" inputmode="numeric" placeholder="اختیاری"></label>' +
          '<label>حداقل سهم (تومان)<input name="minimum" inputmode="numeric" placeholder="اختیاری"></label>' +
          '<label>تعداد سهم<input name="count" type="number" min="1" placeholder="اختیاری"></label>' +
          '<label>روش انتقال<input name="method" placeholder="مثلاً کارت به کارت"></label>' +
          '<label>نوع شناسه<select name="kind"><option value="iban">شبا</option><option value="card">کارت</option><option value="legacy">نمونهٔ قدیمی</option></select></label>' +
          '<label>شناسهٔ مقصد<input name="destination" dir="ltr" required value="' + e(p.destination || '') + '"></label>' +
          '<label>صاحب حساب<input name="owner" required value="' + e(p.owner || '') + '"></label>' +
          '<label>منشأ مبلغ، سررسید و حدود<input name="source" required value="پیام مشتری در گروه — پیام #' + M.fa(m.id) + '"></label>' +
          '<label class="check"><input type="checkbox" name="split" checked> اجازهٔ تقسیم</label>' +
          '</div><div class="form-actions">' + (Object.keys(p).length ? '<span class="hint">مقادیر پیشنهادی از پیام پر شده‌اند؛ پیش از ثبت بازبینی کنید.</span>' : '') + '<button class="btn primary" type="submit">ثبت پیش‌نویس درخواست</button></div></form>';
      } else if (m.intent === 'ordinary') {
        body = '<p class="note">پیام عادی — بدون اقدام مالی. می‌توانید پرسش بفرستید یا آرشیو کنید.</p>';
      } else body = '<p class="muted">این نوع پیام خودکار پردازش نمی‌شود.</p>';

      const actionBtns = [];
      if (m.status !== 'ignored' && !existingReq) actionBtns.push(btn('تحلیل دوباره متن', 'reanalyse', 'data-id="' + m.id + '"', 'sm'));
      if (m.status !== 'ignored' && m.kind !== 'photo') actionBtns.push('<form class="inline-form" data-form="question" data-id="' + m.id + '"><input name="question" required maxlength="300" placeholder="پرسش از فرستنده…" aria-label="پرسش از فرستنده"><button class="btn sm" type="submit">ارسال پرسش</button></form>');
      if (m.status !== 'ignored' && !existingReq) actionBtns.push(btn('آرشیو بدون اقدام', 'ignore-msg', 'data-id="' + m.id + '"', 'sm ghost'));
      detail = '<section class="card detail" data-detail><div class="card-h"><div><h2>پیام #' + M.fa(m.id) + ' · ' + e(M.customerName(m.customer)) + '</h2><small>' + e(M.groupTitle(m.group)) + ' · از ' + e(m.sender) + ' · ' + M.dt(m.at) + '</small></div>' + btn('بستن', 'close-msg', '', 'ghost sm') + '</div>' +
        '<div class="detail-body"><div class="orig"><h3>اصل پیام</h3><pre>' + e(m.text || 'بدون شرح') + '</pre>' +
        (m.kind === 'photo' ? '<div class="receipt-thumb" aria-label="اصل فیش (نمونه)"><span>' + e(m.hint || 'فیش واریز') + '</span><small>اصل پیوست فقط با کنترل دسترسی در دسترس است</small></div>' : '') +
        proposalBlock(m) + '<p class="muted">' + e(m.hint || '') + '</p></div>' +
        '<div class="act">' + body + '<div class="action-row">' + actionBtns.join('') + '</div></div></div></section>';
    }
    return '<section class="split-inbox ' + (selected ? 'has-detail' : '') + '"><div class="inbox-list"><section class="card"><div class="card-h"><h2>صف پیام‌ها</h2><span class="muted">' + M.fa(rows.length) + ' پیام</span></div>' + filterBar + manual + '<div class="card-b">' + table + '</div></section></div><div class="inbox-detail">' + detail + '</div></section>';
  }

  /* ================= requests ================= */
  function requests() {
    const s = S();
    if (!s.requests.length) return '<section class="card">' + empty('درخواستی ثبت نشده است. از صف پیام‌ها یک پیام معرفی حساب را بررسی کنید.') + '</section>';
    const list = s.requests.slice().reverse().map(r => {
      const acc = r.account || {};
      const acts = [];
      if (r.status === 'draft' && acc.complete && acc.owner) acts.push(btn('تأیید مستقل حساب', 'approve-request', 'data-id="' + r.id + '"', 'primary'));
      if (r.status === 'approved' && !r.reserved) acts.push('<details class="fold"><summary>پیشنهاد و رزرو سهم‌ها</summary>' + (r.proposal
        ? '<div class="table-wrap"><table><thead><tr><th>مشتری پرداخت‌کننده</th><th>سهم پیشنهادی</th><th>ظرفیت باقی‌مانده</th><th>دلیل انتخاب</th></tr></thead><tbody>' + r.proposal.shares.map(sh => '<tr><td>' + e(M.customerName(sh.payer)) + ' <small>' + sh.payer + '</small></td><td>' + M.toman(sh.amountToman) + '</td><td>' + M.toman(sh.remainingToman) + '</td><td>' + e(sh.reason) + '</td></tr>').join('') + '</tbody></table></div>' + (r.proposal.remaining ? '<p class="muted">باقی‌ماندهٔ پوشش‌نیافته: ' + M.toman(r.proposal.remaining) + '</p>' : '') + btn('ثبت رزرو و ساخت دستورها', 'reserve', 'data-id="' + r.id + '"', 'primary')
        : btn('محاسبهٔ پیشنهاد سهم‌ها', 'propose', 'data-id="' + r.id + '"')) + '</details>');
      if (r.reserved) acts.push('<span class="chip ok">رزرو شد · ' + r.reserved.map(id => 'GS-' + id).join('، ') + '</span>' + btn('دیدن دستورها', 'go', 'data-tab="orders"', 'sm'));
      return '<article class="card req-card" data-req="' + r.id + '"><div class="card-h"><div><h3>درخواست ' + M.fa(r.id) + ' · ' + e(M.customerName(r.customer)) + '</h3><small>ثبت ' + M.dt(r.created) + ' · کانال ' + e(r.channel || 'تلگرام') + ' · سررسید ' + M.date(r.due) + '</small></div>' + tag(M.reqStatus[r.status], r.status === 'approved' ? 'green' : r.status === 'draft' ? 'amber' : '') + '</div>' +
        '<div class="card-b"><div class="req-grid">' +
        '<div><span class="muted">مبلغ درخواست</span><strong>' + M.toman(r.amountToman) + '</strong></div>' +
        '<div><span class="muted">شناسهٔ مقصد</span><strong>' + ltr(acc.identifier) + '</strong></div>' +
        '<div><span class="muted">صاحب حساب</span><strong>' + e(acc.owner || '—') + '</strong></div>' +
        '<div><span class="muted">بانک</span><strong>' + e(acc.bank || '—') + ' · مدرک ' + e(acc.bankDocument || '—') + '</strong></div>' +
        '<div><span class="muted">محدودیت‌ها</span><strong>' + (r.limits.split ? 'تقسیم مجاز' : 'تقسیم غیرفعال') + ' · حداکثر ' + (r.limits.maximumToman ? M.toman(r.limits.maximumToman) : '—') + ' · تعداد ' + (r.limits.count ? M.fa(r.limits.count) : '—') + '</strong></div>' +
        '<div><span class="muted">تأیید مستقل حساب</span><strong>' + (r.verified ? 'ثبت شد · ' + e(r.verified.evidence) + ' · ' + M.dt(r.verified.at) : 'ثبت نشده') + '</strong></div>' +
        '</div><div class="action-row">' + acts.join('') + (r.messageId ? btn('پیام منبع', 'open-msg', 'data-id="' + r.messageId + '"', 'sm') : '') + '</div>' +
        '<details class="fold"><summary>افزایش مبلغ، تغییر مقصد و لغو</summary>' +
        '<form data-form="increase" data-id="' + r.id + '" class="form-grid"><label>افزایش (تومان)<input name="delta" inputmode="numeric" required></label><label>منشأ افزایش<input name="evidence" required placeholder="مثلاً پیام مشتری #۱۲۳"></label><div class="span-2"><button class="btn" type="submit">ثبت افزایش</button></div></form>' +
        '<form data-form="change-account" data-id="' + r.id + '" class="form-grid"><label>نوع شناسه<select name="kind"><option value="iban">شبا</option><option value="card">کارت</option></select></label><label>شناسهٔ مقصد<input name="destination" dir="ltr" value="' + e(acc.identifier || '') + '" required></label><label>صاحب حساب<input name="owner" value="' + e(acc.owner || '') + '"></label><label>منشأ شناسه<input name="identifierSource" value="اصلاح اپراتور"></label><label>منشأ نام صاحب حساب<input name="ownerSource" value="اصلاح اپراتور"></label><div class="span-2"><button class="btn" type="submit">ذخیرهٔ نسخهٔ تازهٔ حساب</button></div></form>' +
        '<form data-form="freeze" data-id="' + r.id + '" class="form-grid"><label class="span-2">دلیل لغو / توقف<input name="reason" required></label><div><button class="btn danger" type="submit">لغو و توقف ارسال تازه</button></div></form></details></div></article>';
    }).join('');
    return '<div class="stack">' + list + '</div>';
  }

  /* ================= orders ================= */
  function orders() {
    const s = S();
    const head = ['دستور', 'پرداخت‌کننده', 'دریافت‌کننده', 'سررسید', 'سهم رزرو', 'مانده', 'وضعیت ارسال', 'اقدام'];
    const rows = s.orders.slice().reverse().map(o => {
      const c = o.cancellation;
      let acts = '';
      if (['queued', 'pending'].includes(o.instructionStatus)) acts += btn(o.instructionStatus === 'queued' ? 'ارسال به گروه پرداخت‌کننده' : 'قرار دادن در صف', 'send-order', 'data-id="' + o.id + '"', 'primary sm');
      if (!c && o.instructionStatus !== 'cancelled' && o.allocationToman) acts += '<details class="fold"><summary>درخواست لغو</summary><form data-form="cancel-order" data-id="' + o.id + '" class="mini-form"><input name="reason" required placeholder="دلیل لغو" aria-label="دلیل لغو"><button class="btn sm danger" type="submit">ثبت درخواست لغو</button></form></details>';
      if (o.instructionStatus === 'cancellationPending') acts += '<details class="fold" open><summary>تأیید آزادسازی رزرو</summary><form data-form="confirm-cancel" data-id="' + o.id + '" class="mini-form"><input name="evidence" required placeholder="ارجاع مدرک بررسی" aria-label="ارجاع مدرک بررسی"><label class="check"><input type="checkbox" name="verified" required> نبود پرداخت در جریان را بررسی کردم</label><button class="btn sm" type="submit">تأیید لغو و آزادسازی</button></form></details>';
      return '<tr><td><bdi>GS-' + o.id + '</bdi><small>' + (o.requestId ? 'درخواست ' + M.fa(o.requestId) : 'دستی') + '</small></td>' +
        '<td>' + e(M.customerName(o.payer)) + '</td><td>' + e(M.customerName(o.receiver)) + '</td><td>' + M.date(o.due) + '</td><td>' + M.toman(o.allocationToman) + '</td><td>' + M.toman(o.remainingToman) + '</td>' +
        '<td>' + tag(M.orderStatus[o.instructionStatus] || o.instructionStatus, o.instructionStatus === 'confirmed' ? 'green' : ['queued', 'pending', 'cancellationPending'].includes(o.instructionStatus) ? 'amber' : '') + (o.sentAt ? '<small>ارسال ' + M.clock(o.sentAt) + '</small>' : '') + (c && c.noticeStatus ? '<small>اعلان لغو · ' + ({ confirmed: 'تحویل تأیید شد', unneeded: 'لازم نبود' }[c.noticeStatus] || c.noticeStatus) + '</small>' : '') + '</td>' +
        '<td><div class="action-row">' + acts + '</div></td></tr>';
    }).join('');
    return '<section class="card"><div class="card-h"><h2>دستورهای پرداخت</h2><span class="muted">' + M.fa(s.orders.length) + ' دستور</span></div>' +
      (s.orders.length ? '<div class="table-wrap"><table><thead><tr>' + head.map(h => '<th>' + h + '</th>').join('') + '</tr></thead><tbody>' + rows + '</tbody></table></div>' : empty('دستوری ثبت نشده است.')) + '</section>';
  }
})();
