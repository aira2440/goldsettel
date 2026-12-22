/* GoldSettle mockup views, part 2: reviews, settlement, groups, customers, dashboard, activity, customer app, overlays. */
(function () {
  'use strict';
  const M = window.M, e = M.esc, S = () => M.state, tag = M.tag, btn = M.btn, ltr = M.ltr, empty = M.empty;
  const metric = (label, value, sub) => '<article class="metric"><span class="metric-l">' + e(label) + '</span><strong class="metric-v">' + value + '</strong>' + (sub ? '<span class="metric-s">' + sub + '</span>' : '') + '</article>';

  /* ================= reviews ================= */
  const rStatus = { open: 'در صف', held: 'توقف در مرز ۱۸:۰۰', matched: 'تطبیق‌شده', posted: 'ثبت مالی تأیید شد', delivered: 'خلاصه تحویل شد' };
  const rTag = st => tag(rStatus[st] || st, st === 'held' ? 'amber' : st === 'open' ? '' : 'green');
  function reviews() {
    const s = S();
    const open = s.reviews.find(r => r.id === s.openReview) || s.reviews.find(r => ['open', 'matched', 'posted', 'held'].includes(r.status)) || s.reviews[0];
    const head = ['فیش', 'گروه / بانک', 'مبلغ', 'زمان بانک', 'قاعدهٔ زمانی', 'وضعیت بررسی', 'مسئول', ''];
    const rows = s.reviews.slice().reverse().map(r => '<tr class="' + (open && open.id === r.id ? 'sel' : '') + '"><td>فیش #' + M.fa(r.messageId) + '<small>' + (r.channel === 'app' ? 'اپ آزمایشی' : 'تلگرام') + '</small></td><td>' + e(M.groupTitle(r.group)) + '<small>' + e(r.bank) + '</small></td><td>' + M.irr(r.amountIrr) + '</td><td>' + e(r.time) + '<small>' + M.date(r.day) + '</small></td>' +
      '<td>' + (r.timing === 'cross_day_hold' ? tag('توقف مرز ۱۸:۰۰', 'amber') : tag('پیش از مرز ۱۸:۰۰', 'green')) + '</td>' +
      '<td>' + rTag(r.status) + '</td><td>' + e(r.owner || '—') + '</td><td>' + btn('بررسی', 'open-review', 'data-id="' + r.id + '"', 'sm') + '</td></tr>').join('');

    let detail = '';
    if (open) {
      const candidates = s.orders.filter(o => o.payer === open.customer && o.instructionStatus !== 'cancelled' && o.remainingToman > 0);
      const o = open.orderId ? M.order(open.orderId) : null;
      const p = open.posting;
      let body = '<div class="kv-list"><div><dt>شماره پیگیری</dt><dd>' + ltr(open.tracking) + '</dd></div><div><dt>نام واریزکننده</dt><dd>' + e(open.depositor) + '</dd></div><div><dt>بانک</dt><dd>' + e(open.bank) + '</dd></div><div><dt>تاریخ و ساعت بانک (تهران)</dt><dd>' + ltr(open.day + ' ' + open.time) + '</dd></div><div><dt>قاعدهٔ زمانی</dt><dd>' + e(M.timingReasons[open.timing] || 'پیش از مرز ۱۸:۰۰') + '</dd></div><div><dt>منبع فیش</dt><dd>' + (open.channel === 'app' ? 'اپ آزمایشی مشتری' : 'گروه تلگرام') + '</dd></div></div>';
      if (open.timing === 'cross_day_hold' && open.status === 'held') body += '<p class="note warn">این فیش در مرز ۱۸:۰۰ ثبت شده و در پروندهٔ زمانی نگه داشته شده است. تصمیم در «بستن روز و موارد زمانی» ثبت می‌شود و تا آن زمان ثبت مالی انجام نمی‌شود. ' + btn('دیدن پروندهٔ زمانی', 'go', 'data-tab="settlement"', 'sm') + '</p>';
      if (!o) {
        body += '<form data-form="match" data-id="' + open.id + '" class="form-grid"><label>دستور مرتبط (پرداخت‌کننده ' + e(M.customerName(open.customer)) + ')<select name="orderId" required><option value="">انتخاب دستور…</option>' + candidates.map(x => '<option value="' + x.id + '">GS-' + x.id + ' · مانده ' + M.toman(x.remainingToman) + ' · سررسید ' + M.date(x.due) + '</option>').join('') + '</select></label><div class="form-actions"><button class="btn primary" type="submit">تطبیق فیش با دستور</button></div></form>' + (candidates.length ? '' : '<p class="muted">دستور باز و ارسال‌شده‌ای برای این پرداخت‌کننده وجود ندارد. ابتدا دستور را ارسال کنید.</p>');
      } else {
        body += '<div class="match-box"><h4>تطبیق با دستور ' + M.orderInstruction(o) + '</h4><p>مبلغ دستور ' + M.toman(o.allocationToman) + ' · پرداخت‌شده ' + M.toman(o.paidToman) + ' · مانده ' + M.toman(o.remainingToman) + '</p>';
        if (p.state === 'ready') body += '<div class="action-row">' + btn('ثبت دو سند ماک و استعلام دو مرجع', 'book', 'data-id="' + open.id + '"', 'primary') + '</div><p class="muted">پس از ثبت، دو مرجع مستقل (A و B) تولید و هر دو استعلام می‌شوند.</p>';
        if (p.state === 'verified') {
          body += '<div class="refs"><span>مرجع اول ' + ltr(p.refA) + '</span><span>مرجع دوم ' + ltr(p.refB) + '</span>' + tag('هر دو مرجع تأیید شد', 'green') + '</div>';
          body += (p.delivery && p.delivery.state === 'sent') ? tag('خلاصه به گروه دریافت‌کننده تحویل شد', 'green') : '<div class="action-row">' + btn('تحویل خلاصه به گروه دریافت‌کننده', 'deliver', 'data-id="' + open.id + '"', 'primary') + '</div><p class="muted">خلاصه شامل شناسهٔ دستور، مبلغ، زمان تهران، وضعیت، بانک و شناسهٔ پیگیری است؛ اصل فیش ارسال نمی‌شود.</p>';
        }
        body += '</div>';
      }
      if (open.history.length) body += '<details class="fold"><summary>سابقهٔ بررسی</summary><ul class="timeline">' + open.history.map(h => '<li><span>' + M.dt(h.at) + '</span>' + e(h.action) + '</li>').join('') + '</ul></details>';
      detail = '<section class="card detail" data-detail><div class="card-h"><div><h2>فیش #' + M.fa(open.messageId) + ' · ' + M.toman(open.amountIrr / 10) + '</h2><small>' + e(M.customerName(open.customer)) + ' · ' + e(M.groupTitle(open.group)) + '</small></div>' + rTag(open.status) + '</div><div class="card-b">' + body + '</div></section>';
    }
    return '<section class="split-inbox has-detail"><div><section class="card"><div class="card-h"><h2>صف بررسی فیش</h2><span class="muted">' + M.fa(s.reviews.length) + ' فیش</span></div>' + (s.reviews.length ? '<div class="table-wrap"><table><thead><tr>' + head.map(h => '<th>' + h + '</th>').join('') + '</tr></thead><tbody>' + rows + '</tbody></table></div>' : empty('فیشی در صف نیست. از شبیه‌ساز تلگرام «ارسال فیش واریز» را بزنید.')) + '</section></div><div>' + detail + '</div></section>';
  }
  M.reviews = reviews;

  /* ================= settlement ================= */
  function settlement() {
    const s = S();
    const closed = s.closedDays.length ? '<div class="stack">' + s.closedDays.map(d => '<details class="fold"><summary><bdi>' + ltr(d.day) + '</bdi> · بسته‌شده در ' + M.dt(d.closedAt) + ' · ' + M.fa(d.outstanding.length) + ' دستور دارای مانده</summary><p>' + e(d.evidence) + '</p><ul>' + d.outstanding.map(o => '<li>GS-' + o.orderId + ' · ' + M.irr(o.outstandingIrr) + '</li>').join('') + '</ul></details>').join('') + '</div>' : '';
    const cases = s.cases.map(c => {
      const dis = c.disposition;
      return '<article class="card case"><div class="card-h"><div><h3>پروندهٔ زمانی · فیش #' + M.fa(c.messageId) + '</h3><small>علت: ' + e(M.timingReasons[c.reason] || c.reason) + ' · مبلغ نگه‌داشته ' + M.irr(c.heldIrr) + ' · دستور ' + (c.orderId ? 'GS-' + c.orderId : '—') + '</small></div>' + tag(M.timingStatus[c.status], c.status === 'closed' ? 'green' : 'amber') + '</div><div class="card-b">' +
        '<div class="kv-list"><div><dt>زمان بانک</dt><dd>' + ltr(c.timing.bankDay + ' ' + c.timing.bankTime) + '</dd></div><div><dt>زمان دریافت</dt><dd>' + M.dt(c.timing.ingestedAt) + '</dd></div><div><dt>مسئول</dt><dd>' + e(c.owner || 'بدون مسئول') + '</dd></div>' + (dis ? '<div><dt>تصمیم</dt><dd>' + (dis.value === 'credit' ? 'پیشنهاد اعتبار: ' : 'ثبت تعیین تکلیف: ') + e(dis.reason) + '</dd></div>' : '') + (c.finalReference ? '<div><dt>مرجع نهایی</dt><dd>' + ltr(c.finalReference) + '</dd></div>' : '') + '</div>' +
        (c.status !== 'closed' ? '<details class="fold" open><summary>گردش پرونده</summary>' +
          '<form data-form="case" data-id="' + c.id + '" data-case-act="assign" class="form-grid"><label>مسئول پرونده<select name="target">' + c.assignmentTargets.map(t => '<option>' + e(t) + '</option>').join('') + '</select></label><label>دلیل واگذاری<input name="reason" required></label><div><button class="btn sm" type="submit">واگذاری پرونده</button></div></form>' +
          '<form data-form="case" data-id="' + c.id + '" data-case-act="decide" class="form-grid"><label>نوع تصمیم<select name="outcome" required><option value="">انتخاب کنید…</option><option value="record">ثبت تعیین تکلیف</option><option value="credit">پیشنهاد اعتبار برای اعتبارسنجی</option></select></label><label>دلیل تصمیم مدیر<input name="reason" required></label><div><button class="btn sm" type="submit">ثبت تصمیم</button></div></form>' +
          '<form data-form="case" data-id="' + c.id + '" data-case-act="close" class="form-grid"><label>مدرک اقدام<input name="proof" required placeholder="مثلاً تماس با بانک"></label><label>مرجع نهایی اقدام<input name="finalReference" required></label><label>دلیل بستن<input name="reason" required></label><div><button class="btn primary sm" type="submit">بستن پرونده</button></div></form>' +
          '</details>' : '') +
        (c.history.length ? '<ul class="timeline">' + c.history.map(h => '<li><span>' + M.dt(h.at) + '</span>' + e(h.text) + '</li>').join('') + '</ul>' : '') + '</div></article>';
    }).join('');
    return '<div class="stack">' +
      '<section class="card"><div class="card-h"><h2>بستن روز تسویه</h2><span class="muted">مرز ۱۸:۰۰ به وقت تهران</span></div><div class="card-b"><form data-form="close-day" class="form-grid"><label>روز تسویهٔ تهران<input name="day" type="date" value="2027-01-14" max="2027-01-14" required></label><label class="span-2">ارجاع یا دلیل بستن<input name="evidence" required placeholder="مثلاً پایان روز کاری ۱۴۰۵/۱۰/۲۴"></label><div><button class="btn primary" type="submit">بستن روز</button></div></form><p class="muted small">فیش‌های مرزی و مازاد پس از بستن روز در پرونده‌های زمانی می‌مانند تا تعیین تکلیف شوند.</p>' + closed + '</div></section>' +
      (s.cases.length ? cases : '<section class="card">' + empty('مورد زمانی ثبت نشده است.') + '</section>') + '</div>';
  }
  M.settlement = settlement;

  /* ================= groups & members ================= */
  function groups() {
    const s = S();
    const active = s.groups.filter(g => !g.revokedAt);
    const cards = active.map(g => {
      const members = g.members.length ? '<div class="table-wrap"><table class="members"><thead><tr><th>عضو</th><th>شناسه</th><th>وضعیت</th><th>آخرین مشاهده</th><th>نقش / دسترسی</th><th>عملیات</th></tr></thead><tbody>' + g.members.map(m =>
        '<tr data-row><td><span class="who"><span class="avatar" aria-hidden="true">' + e(m.name.slice(0, 1)) + '</span><span class="who-t"><b>' + e(m.name) + '</b><small>@' + e(m.username) + '</small></span></span></td><td>' + ltr(m.uid) + '</td>' +
        '<td>' + (m.status === 'present' ? tag('حاضر', 'green') : tag('خارج‌شده', 'red')) + (m.flag ? '<small class="flag">' + e(m.flag) + '</small>' : '') + '</td>' +
        '<td>' + M.dayName(m.lastSeen) + '<small>' + M.clock(m.lastSeen) + '</small></td>' +
        '<td><div class="chips">' + (m.role ? tag(M.STAFF_ROLE[m.role], 'teal') : tag('بدون نقش')) + (m.sender ? tag('فرستندهٔ مشتری مجاز', 'green') : '') + (m.rep ? tag('نماینده: ' + ({ PENDING: 'در انتظار', GRANTED: 'تأییدشده', REVOKED: 'لغوشده' }[m.rep] || m.rep), m.rep === 'GRANTED' ? 'green' : 'amber') : '') + '</div></td>' +
        '<td><div class="action-row"><select aria-label="نقش ' + e(m.name) + '" data-role-select data-chat="' + g.id + '" data-uid="' + m.uid + '">' + [['', 'بدون نقش'], ['1', 'اپراتور'], ['2', 'حسابدار']].map(o => '<option value="' + o[0] + '"' + (String(m.role || '') === o[0] ? ' selected' : '') + '>' + o[1] + '</option>').join('') + '</select>' + btn('ثبت نقش', 'set-role', 'data-chat="' + g.id + '" data-uid="' + m.uid + '"', 'sm') +
          (m.sender ? btn('لغو فرستنده', 'toggle-sender', 'data-chat="' + g.id + '" data-uid="' + m.uid + '"', 'sm ghost') : btn('اعطای فرستنده', 'toggle-sender', 'data-chat="' + g.id + '" data-uid="' + m.uid + '"', 'sm ghost')) +
          (!m.rep ? btn('ثبت به‌عنوان نماینده', 'register-rep', 'data-chat="' + g.id + '" data-uid="' + m.uid + '"', 'sm ghost') : '') +
          (m.flag ? btn('بررسی خروج', 'flag-check', 'data-chat="' + g.id + '" data-uid="' + m.uid + '"', 'sm warn') : '') + '</div></td></tr>').join('') + '</tbody></table></div>' : '<p class="muted">هنوز عضوی مشاهده نشده است. اعضا از پیام‌های گروه، رویداد عضویت و فهرست مدیران دیده می‌شوند.</p>';
      return '<article class="card"><div class="card-h"><div><h3>' + e(g.title) + '</h3><small>مشتری ' + e(M.customerName(g.customer)) + ' (' + g.customer + ') · نسخه ' + M.fa(g.version) + ' · اتصال از ' + M.date(g.validFrom) + '</small></div><div class="action-row">' + ltr(g.id) + btn('لغو اتصال', 'revoke-binding', 'data-chat="' + g.id + '" data-cust="' + M.customer(g.customer).id + '"', 'sm danger') + '</div></div><div class="card-b">' +
        '<p class="muted small">ربات فقط اعضایی را می‌بیند که پیام فرستاده‌اند، رویداد عضویتشان دریافت شده یا از فهرست مدیران خوانده شده‌اند؛ فهرست کامل نیست. خروج عضو فقط علامت‌گذاری می‌شود و دسترسی خودکار لغو نمی‌شود. از این فهرست فقط نقش اپراتور یا حسابدار قابل تعیین است.</p>' + members + '</div></article>';
    }).join('');

    const custOpts = s.customers.map(c => '<option value="' + c.id + '">' + e(c.displayName || c.code) + ' (' + c.code + ')</option>').join('');
    const link = '<section class="card"><div class="card-h"><h2>اتصال گروه جدید</h2><span class="muted">اتصال بر پایه کد مشتری و شناسهٔ ثابت گروه</span></div><div class="card-b"><div class="two-col">' +
      '<div><h4>با شناسهٔ گروه</h4><form data-form="start-link" class="form-grid"><label>مشتری<select name="customer">' + custOpts + '</select></label><label>شناسهٔ گروه (منفی)<input name="chatId" dir="ltr" placeholder="-1002101" required></label><div><button class="btn primary" type="submit">ساخت کد اتصال</button></div></form>' +
      (s.linkFlow ? '<div class="note"><p>کد اتصال برای مشتری «' + e(M.customerName(s.customers.find(c => c.id === s.linkFlow.customerId).code)) + '» و گروه ' + ltr(s.linkFlow.chatId) + ' ساخته شد. فرمان را فقط در گفت‌وگوی خصوصی مالک با ربات بفرستید.</p><code class="cmd">/bind ' + e(s.linkFlow.code) + '</code><div class="action-row">' + btn('کپی فرمان', 'copy', 'data-text="/bind ' + e(s.linkFlow.code) + '"', 'sm') + btn('شبیه‌سازی ارسال /bind در گفت‌وگوی خصوصی', 'simulate-bind', '', 'sm primary') + '</div><small>اعتبار ۵ دقیقه · یک‌بارمصرف</small></div>' : '') + '</div>' +
      '<div><h4>با شناسایی گروه در تلگرام</h4><p class="muted small">ربات باید عضو گروه باشد. مالک فرمان شناسایی را در گروه می‌فرستد و پس از مشاهده، در پنل تأیید می‌کند.</p><form data-form="start-discovery" class="form-grid"><label>مشتری<select name="customer">' + custOpts + '</select></label><div><button class="btn" type="submit">اتصال گروه جدید (شناسایی)</button></div></form>' +
      (s.discovery ? '<div class="note"><p>فرمان شناسایی را در گروه مقصد بفرستید:</p><code class="cmd">/discover ' + e(s.discovery.challenge) + '</code><div class="action-row">' + btn('کپی فرمان', 'copy', 'data-text="/discover ' + e(s.discovery.challenge) + '"', 'sm') + (s.discovery.state === 'waiting' ? btn('شبیه‌سازی ارسال فرمان در گروه', 'simulate-discover', '', 'sm') : '') + '</div>' +
      (s.discovery.state === 'observed' ? '<p><b>' + e(s.discovery.title) + '</b> · ' + ltr(s.discovery.maskedChatId) + '</p>' + btn('تأیید اتصال گروه', 'confirm-discovery', '', 'primary sm') : '<p class="muted">در انتظار مشاهدهٔ فرمان در گروه… (انقضا ۵ دقیقه)</p>') + '</div>' : '') + '</div></div></div></section>';
    return '<div class="stack">' + (cards || empty('گروهی متصل نیست.')) + link + '</div>';
  }
  M.groups = groups;

  /* ================= customers ================= */
  const CTABS = ['اطلاعات مشتری', 'گروه‌های تلگرام', 'نمایندگان مجاز', 'مانده حساب', 'تاریخچه عملیات', 'سوابق تغییرات', 'تراکنش‌ها', 'بایگانی رسید', 'مغایرت‌ها', 'تحویل خلاصه'];
  function customers() {
    const s = S();
    if (s.customerForm) {
      return '<section class="card"><div class="card-h"><div><h2>ثبت مشتری جدید</h2><small>اطلاعات محلی؛ تأیید کیمیا فقط با شواهد معتبر</small></div>' + btn('بازگشت به فهرست', 'customer-form-close', '', 'ghost sm') + '</div><div class="card-b"><form data-form="create-customer" class="form-grid"><label>کد کیمیا (رشته، صفرهای اول را نگه دارید)<input name="code" dir="ltr" required placeholder="مثلاً 0102"></label><label>نوع مشتری<select name="type"><option value="Organization">حقوقی</option><option value="Individual">حقیقی</option></select></label><label>نام / نام سازمان<input name="name" required></label><label>نام نمایشی<input name="displayName"></label><label>موبایل<input name="mobile" dir="ltr" required></label><label>شناسهٔ عددی تلگرام (اختیاری)<input name="telegramUserId" dir="ltr"></label><label>نام کاربری تلگرام (فقط اطلاعات کمکی)<input name="telegramUsername" dir="ltr"></label><div class="span-3"><button class="btn primary" type="submit">ذخیرهٔ پروفایل</button></div></form><p class="muted small">اتصال گروه و ثبت نمایندگان پس از ساخت پروفایل، از جزئیات مشتری انجام می‌شود. ایجاد موجودیت جدید فقط در همین بخش است.</p></div></section>';
    }
    if (s.openCustomer) return customerDetail(s.customers.find(c => c.id === s.openCustomer));
    const q = (s.customerQuery || '').trim();
    const items = s.customers.filter(c => !q || [c.code, c.displayName, c.name, c.mobile, c.telegramUserId].some(v => String(v || '').includes(q) || String(v || '').includes(M.digits(q))));
    const rows = items.map(c => '<tr><td><bdi>' + e(c.code) + '</bdi></td><td>' + e(c.displayName || c.name || 'نیازمند تکمیل') + (c.requiresCompletion ? '<small class="flag">پروفایل ناقص</small>' : '') + '</td><td>' + ltr(c.mobile || '—') + '</td><td>' + M.custType[c.type] + '</td><td>' + tag(M.custStatus[c.status], c.status === 'ACTIVE' ? 'green' : 'amber') + '</td><td>' + M.fa(c.groups.filter(id => { const g = M.group(id); return g && !g.revokedAt; }).length) + '</td><td>' + M.fa((c.reps || []).length) + '</td>' +
      '<td><small>استعلام لازم است</small></td><td><div class="action-row">' + btn('مشاهده جزئیات', 'open-customer', 'data-id="' + c.id + '"', 'sm') + btn('اتصال گروه', 'open-customer-tab', 'data-id="' + c.id + '" data-tab="1"', 'sm ghost') + '</div></td></tr>').join('');
    return '<section class="card"><div class="card-h"><div><h2>مدیریت مشتریان</h2><small>پروندهٔ محرمانه و اتصال مشتریان کیمیا</small></div>' + btn('ثبت مشتری جدید', 'customer-form-open', '', 'primary') + '</div><div class="card-b">' +
      '<div class="toolbar"><label class="search"><span>جستجو</span><input data-filter="customerQuery" value="' + e(s.customerQuery) + '" placeholder="کد، نام، موبایل، شناسهٔ تلگرام" aria-label="جستجوی مشتری"></label><span class="muted">' + M.fa(items.length) + ' از ' + M.fa(s.customers.length) + ' مشتری</span></div>' +
      '<div class="table-wrap"><table><thead><tr><th>کد کیمیا</th><th>نام مشتری</th><th>موبایل</th><th>نوع</th><th>وضعیت</th><th>گروه‌ها</th><th>نمایندگان</th><th>مانده</th><th>عملیات</th></tr></thead><tbody>' + (rows || '<tr><td colspan="9">' + empty('مشتری یافت نشد.') + '</td></tr>') + '</tbody></table></div></div></section>';
  }
  function customerDetail(c) {
    if (!c) { M.state.openCustomer = null; return customers(); }
    const s = S(), tab = s.openCustomerTab || 0;
    let body = '';
    if (tab === 0) {
      const fields = [['کد کیمیا', c.code], ['نوع', M.custType[c.type]], ['نام نمایشی', c.displayName || 'ثبت نشده'], ['نام / سازمان', c.name || 'ثبت نشده'], ['موبایل اصلی', c.mobile || 'ثبت نشده'], ['شناسهٔ عددی تلگرام', c.telegramUserId || 'ثبت نشده'], ['نام کاربری تلگرام', c.telegramUsername || 'ثبت نشده']];
      body = '<dl class="profile">' + fields.map(f => '<div><dt>' + f[0] + '</dt><dd>' + e(f[1]) + '</dd></div>').join('') + '</dl>' +
        '<form data-form="customer-status" data-id="' + c.id + '" class="entryform"><h3>تغییر وضعیت</h3><div class="form-grid"><label>وضعیت جدید<select name="status">' + Object.keys(M.custStatus).map(k => '<option value="' + k + '"' + (k === c.status ? ' selected' : '') + '>' + M.custStatus[k] + '</option>').join('') + '</select></label><label class="span-2">دلیل<input name="reason" required placeholder="برای مسدودی یا رفع مسدودی الزامی"></label></div><div class="form-actions"><button class="btn" type="submit">ثبت تغییر وضعیت</button><span class="hint">اقدام حساس؛ تأیید مستقل لازم است.</span></div></form>';
    } else if (tab === 1) {
      const gs = s.groups.filter(g => g.customer === c.code);
      body = '<div class="two-col"><div><h4>اتصال با شناسه گروه</h4><form data-form="start-link-customer" data-id="' + c.id + '" class="form-grid"><label>شناسهٔ عددی گروه (منفی)<input name="chatId" dir="ltr" placeholder="-1002101" required></label><div><button class="btn primary" type="submit">ساخت کد اتصال</button></div></form>' +
        (s.linkFlow && s.linkFlow.customerId === c.id ? '<div class="note"><p>فرمان را فقط در گفت‌وگوی خصوصی ربات با حساب مالک بفرستید.</p><code class="cmd">/bind ' + e(s.linkFlow.code) + '</code><div class="action-row">' + btn('کپی فرمان', 'copy', 'data-text="/bind ' + e(s.linkFlow.code) + '"', 'sm') + btn('شبیه‌سازی ارسال /bind در گفت‌وگوی خصوصی', 'simulate-bind', '', 'sm primary') + '</div></div>' : '') + '</div>' +
        '<div><h4>شناسایی گروه با تلگرام</h4><p class="muted small">ربات باید در گروه مقصد عضو و قادر به دریافت فرمان باشد. شناسایی فقط برای اتصال است و مجوز دریافت ایجاد نمی‌کند.</p>' + btn('اتصال گروه جدید (شناسایی)', 'start-discovery-customer', 'data-id="' + c.id + '"') +
        (s.discovery && s.discovery.customerId === c.id ? '<div class="note"><code class="cmd">/discover ' + e(s.discovery.challenge) + '</code><div class="action-row">' + btn('کپی فرمان', 'copy', 'data-text="/discover ' + e(s.discovery.challenge) + '"', 'sm') + (s.discovery.state === 'waiting' ? btn('شبیه‌سازی ارسال فرمان در گروه', 'simulate-discover', '', 'sm') : '') + '</div>' + (s.discovery.state === 'observed' ? '<p><b>' + e(s.discovery.title) + '</b> · ' + ltr(s.discovery.maskedChatId) + '</p>' + btn('تأیید اتصال گروه', 'confirm-discovery', '', 'primary sm') : '<p class="muted">در انتظار مشاهدهٔ فرمان…</p>') + '</div>' : '') + '</div></div>' +
        '<h3 class="section-title">سوابق اتصال گروه</h3>' + (gs.length ? '<div class="table-wrap"><table><thead><tr><th>گروه</th><th>شناسه</th><th>نسخه</th><th>اتصال</th><th>لغو</th><th>عملیات</th></tr></thead><tbody>' + gs.map(g => '<tr><td>' + e(g.title) + '</td><td>' + ltr(g.id) + '</td><td>' + M.fa(g.version) + '</td><td>' + M.date(g.validFrom) + '</td><td>' + (g.revokedAt ? M.date(g.revokedAt) : '—') + '</td><td>' + (!g.revokedAt ? btn('لغو اتصال', 'revoke-binding', 'data-chat="' + g.id + '" data-cust="' + c.id + '"', 'sm danger') : tag('لغوشده')) + '</td></tr>').join('') + '</tbody></table></div>' : empty('گروهی متصل نشده است.'));
    } else if (tab === 2) {
      const reps = c.reps || [];
      const memberOpts = s.groups.filter(g => c.groups.includes(g.id) && !g.revokedAt).flatMap(g => g.members.map(m => ({ g, m })));
      body = '<form data-form="register-rep" data-id="' + c.id + '" class="entryform"><h3>ثبت نماینده جدید</h3><div class="form-grid"><label>نام کامل<input name="fullName" required></label><label>موبایل<input name="mobile" dir="ltr" required></label><label>شناسهٔ عددی تلگرام<select name="telegramUserId" required>' + (memberOpts.length ? '<option value="">انتخاب از اعضای گروه‌های متصل…</option>' + memberOpts.map(x => '<option value="' + x.m.uid + '">' + e(x.m.name) + ' · ' + x.m.uid + ' · ' + e(x.g.title) + (x.m.status === 'left' ? ' (خارج‌شده)' : '') + '</option>').join('') : '<option value="">گروه متصل با عضو مشاهده‌شده وجود ندارد</option>') + '</select></label><label>گروه‌های مجاز<select name="groups" multiple size="3">' + s.groups.filter(g => c.groups.includes(g.id) && !g.revokedAt).map(g => '<option value="' + g.id + '">' + e(g.title) + '</option>').join('') + '</select></label></div><div class="form-actions"><button class="btn" type="submit">ثبت نماینده (در انتظار دسترسی)</button><span class="hint">هر نماینده با نسخهٔ همان اتصال گروه مرتبط است.</span></div></form>' +
        (reps.length ? '<div class="table-wrap"><table><thead><tr><th>نام</th><th>موبایل</th><th>شناسه</th><th>وضعیت</th><th>گروه‌ها</th><th>عملیات</th></tr></thead><tbody>' + reps.map(r => '<tr><td>' + e(r.fullName) + '</td><td>' + ltr(r.mobile || '—') + '</td><td>' + ltr(r.telegramUserId) + '</td><td>' + tag(({ PENDING: 'در انتظار دسترسی', GRANTED: 'مجاز', REVOKED: 'لغوشده' }[r.status]), r.status === 'GRANTED' ? 'green' : r.status === 'PENDING' ? 'amber' : '') + '</td><td>' + e(r.groups.map(M.groupTitle).join('، ')) + '</td><td>' + (r.status !== 'REVOKED' ? btn(r.status === 'PENDING' ? 'تأیید دسترسی' : 'لغو دسترسی', 'grant-rep', 'data-cust="' + c.id + '" data-rep="' + r.id + '"', 'sm') : '') + '</td></tr>').join('') + '</tbody></table></div>' : empty('نماینده‌ای ثبت نشده است.'));
    } else if (tab === 3) {
      const b = s.balance;
      body = '<form data-form="customer-balance" class="toolbar"><label>تاریخ سررسید<input type="date" name="due" dir="ltr" value="2027-01-15"></label><button class="btn primary" type="submit">استعلام مانده</button></form>' +
        (b && b.code === c.code ? '<p class="note">' + e(b.source) + ' ' + tag('به‌روز', 'green') + '</p><dl class="profile">' + [['مانده نقدی کیمیا', b.cashIrr], ['رزرو ثبت‌شده', b.reservedIrr], ['مبلغ قابل تخصیص', b.availableIrr], ['طلب', b.receivableIrr], ['بدهی', b.payableIrr], ['سهم عادی در انتظار ثبت (داخلی)', b.pendingIrr], ['پرداخت ثبت‌شده (ناخالص)', b.verifiedIrr], ['اضافه پرداخت', b.extraIrr]].map(x => '<div><dt>' + x[0] + '</dt><dd>' + (x[1] == null ? 'در دسترس نیست' : M.irr(x[1])) + '</dd></div>').join('') + '</dl><p class="muted">آخرین همگام‌سازی: ' + M.dt(b.asOf) + ' · ' + e(b.localAmountsSource) + '</p>' : empty('مانده‌ای استعلام نشده است. ناموجود با صفر تفاوت دارد.'));
    } else if (tab === 4 || tab === 5) {
      const rows = s.activity.filter(a => (tab === 4 ? true : ['approval', 'group_link', 'customer', 'group_member'].includes(a.kind))).map(a => '<tr><td>' + M.dt(a.at) + '</td><td>' + e(M.actKind[a.kind] || a.kind) + '</td><td>' + e(a.outcome) + '</td><td>' + ltr(a.chat || '—') + '</td></tr>').join('');
      body = '<div class="table-wrap"><table><thead><tr><th>زمان</th><th>نوع</th><th>نتیجه</th><th>مرجع</th></tr></thead><tbody>' + (rows || '<tr><td colspan="4">' + empty('سابقه‌ای یافت نشد.') + '</td></tr>') + '</tbody></table></div>';
    } else if (tab === 6) {
      const os = s.orders.filter(o => o.payer === c.code || o.receiver === c.code);
      body = os.length ? '<div class="table-wrap"><table><thead><tr><th>دستور</th><th>پرداخت‌کننده</th><th>دریافت‌کننده</th><th>مبلغ</th><th>وضعیت</th></tr></thead><tbody>' + os.map(o => '<tr><td>GS-' + o.id + '</td><td>' + e(M.customerName(o.payer)) + '</td><td>' + e(M.customerName(o.receiver)) + '</td><td>' + M.toman(o.allocationToman) + '</td><td>' + tag(M.orderStatus[o.instructionStatus]) + '</td></tr>').join('') + '</tbody></table></div>' : empty('تراکنشی ثبت نشده است.');
    } else if (tab === 7) {
      const rs = s.reviews.filter(r => r.customer === c.code);
      body = rs.length ? '<div class="table-wrap"><table><thead><tr><th>فیش</th><th>بانک</th><th>مبلغ</th><th>وضعیت</th><th>شناسهٔ پیگیری</th></tr></thead><tbody>' + rs.map(r => '<tr><td>#' + M.fa(r.messageId) + '</td><td>' + e(r.bank) + '</td><td>' + M.irr(r.amountIrr) + '</td><td>' + tag(({ open: 'در صف', held: 'مرز ۱۸:۰۰', matched: 'تطبیق‌شده', posted: 'ثبت مالی تأیید شد', delivered: 'تحویل خلاصه شد' }[r.status] || r.status)) + '</td><td>' + ltr(r.tracking) + '</td></tr>').join('') + '</tbody></table></div>' : empty('رسیدی بایگانی نشده است.');
    } else {
      body = '<div class="two-col"><div><h4>تحویل خلاصه</h4>' + (s.reviews.filter(r => r.posting.delivery && r.posting.delivery.state === 'sent').length ? '<ul>' + s.reviews.filter(r => r.posting.delivery && r.posting.delivery.state === 'sent').map(r => '<li>دستور GS-' + r.orderId + ' · ' + M.toman(r.amountIrr / 10) + ' · ' + M.dt(r.posting.delivery.at) + '</li>').join('') + '</ul>' : empty('خلاصه‌ای تحویل نشده است.')) + '</div><div><h4>مغایرت‌ها</h4>' + (s.cases.length ? '<ul>' + s.cases.map(x => '<li>فیش #' + M.fa(x.messageId) + ' · ' + e(M.timingReasons[x.reason] || x.reason) + ' · ' + e(M.timingStatus[x.status]) + '</li>').join('') + '</ul>' : empty('مغایرتی ثبت نشده است.')) + '</div></div>';
    }
    return '<section class="card"><div class="card-h"><div><h2>' + e(c.displayName || c.name || 'مشتری ' + c.code) + ' <small class="code">کد ' + e(c.code) + '</small></h2><small>' + tag(M.custStatus[c.status], c.status === 'ACTIVE' ? 'green' : 'amber') + ' · تأیید کیمیا: در دسترس نیست · ' + (c.requiresCompletion ? 'پروفایل نیازمند تکمیل' : 'پروفایل محلی ثبت‌شده') + '</small></div>' + btn('بازگشت به فهرست', 'customer-back', '', 'ghost sm') + '</div><div class="card-b">' +
      '<div class="tabs" role="tablist">' + CTABS.map((t, i) => '<button type="button" role="tab" aria-selected="' + (i === tab) + '" data-act="customer-tab" data-tab="' + i + '">' + t + '</button>').join('') + '</div>' + body + '</div></section>';
  }
  M.customers = customers;

  /* ================= dashboard ================= */
  function dashboard() {
    const s = S(), m = s.dashMetric || null;
    const live = s.orders.filter(o => o.instructionStatus !== 'cancelled');
    const completed = live.filter(o => o.remainingToman === 0);
    const paid = live.reduce((a, o) => a + o.paidToman, 0);
    const allocated = live.reduce((a, o) => a + o.allocationToman, 0);
    const outstanding = live.reduce((a, o) => a + o.remainingToman, 0);
    const verified = s.reviews.filter(r => r.posting.state === 'verified');
    const turnover = verified.reduce((a, r) => a + r.amountIrr / 10, 0);
    const rate = (a, b) => b ? M.fa(Math.round((a / b) * 100)) + '٪' : 'نامشخص';
    const tiles = '<div class="metrics">' +
      metric('تکمیل به تعداد دستور', rate(completed.length, live.length), M.fa(completed.length) + ' از ' + M.fa(live.length) + ' دستور') +
      metric('تکمیل به مبلغ دستور', rate(paid, allocated), M.toman(paid) + ' از ' + M.toman(allocated)) +
      metric('گردش خالص تأییدشده', M.toman(turnover), M.fa(verified.length) + ' پرداخت تأییدشده') +
      metric('ماندهٔ دستور و رزرو باز', M.toman(outstanding), 'اعتباردهی در انتظار وصول: —') + '</div>';
    const drills = [
      ['open', 'دستورهای باز', live.filter(o => o.remainingToman > 0).length],
      ['paid', 'پرداخت‌های گردش تأییدشده', verified.length],
      ['held', 'پرونده‌های زمانی باز', s.cases.filter(c => c.status !== 'closed').length],
      ['done', 'تحویل خلاصه', s.reviews.filter(r => r.posting.delivery && r.posting.delivery.state === 'sent').length]
    ];
    let table = '';
    if (m) {
      let rows = [];
      if (m === 'open') rows = live.filter(o => o.remainingToman > 0).map(o => ['GS-' + o.id, M.customerName(o.payer) + ' → ' + M.customerName(o.receiver), M.orderStatus[o.instructionStatus], M.toman(o.remainingToman), M.date(o.due)]);
      if (m === 'paid') rows = verified.map(r => ['فیش #' + M.fa(r.messageId), M.orderInstruction(M.order(r.orderId)), 'تأییدشده', M.toman(r.amountIrr / 10), r.posting.refA + ' / ' + r.posting.refB]);
      if (m === 'held') rows = s.cases.map(c => [c.id, 'فیش #' + M.fa(c.messageId), M.timingStatus[c.status], M.irr(c.heldIrr), M.timingReasons[c.reason] || c.reason]);
      if (m === 'done') rows = s.reviews.filter(r => r.posting.delivery && r.posting.delivery.state === 'sent').map(r => ['فیش #' + M.fa(r.messageId), M.orderInstruction(M.order(r.orderId)), 'تحویل شد', M.toman(r.amountIrr / 10), M.dt(r.posting.delivery.at)]);
      table = '<section class="card"><div class="card-h"><h2>جزئیات: ' + e(drills.find(d => d[0] === m)[1]) + '</h2>' + btn('بستن', 'close-metric', '', 'ghost sm') + '</div>' + (rows.length ? '<div class="table-wrap"><table><thead><tr><th>شناسه</th><th>مرجع</th><th>وضعیت</th><th>مبلغ</th><th>توضیح</th></tr></thead><tbody>' + rows.map(r => '<tr>' + r.map(c => '<td>' + e(c) + '</td>').join('') + '</tr>').join('') + '</tbody></table></div>' : empty('موردی در این بازه پیدا نشد.')) + '</section>';
    }
    const preview = s.policyPreview;
    return '<div class="stack">' + tiles +
      '<div class="drill-row">' + drills.map(d => btn(d[1] + ' · ' + M.fa(d[2]), 'dash-metric', 'data-metric="' + d[0] + '"', 'sm ghost')).join('') + '</div>' + table +
      '<div class="two-col"><section class="card"><div class="card-h"><h2>پیشنهاد فرمان مدیر</h2><span class="muted">متن یا صوت؛ پیش‌نمایش سپس تأیید مستقل</span></div><div class="card-b"><details class="fold"><summary>ساختار فرمان متنی</summary><p class="muted small">عمل، کد مشتری، سررسید و ابتدا و انتهای بازه را با فاصله وارد کنید. تاریخ میلادی و اختلاف ساعت صریح است.</p><code class="cmd">توقف‌تخصیص 0012 2027-01-15 2027-01-15T10:00+03:30 2027-01-15T18:00+03:30</code></details>' +
      '<form data-form="policy" class="entryform"><label>متن فرمان<textarea name="text" rows="2" required placeholder="توقف‌تخصیص 0012 2027-01-15 2027-01-15T10:00+03:30 2027-01-15T18:00+03:30"></textarea></label><div class="form-actions"><button class="btn primary" type="submit">پیش‌نمایش فرمان</button></div></form>' +
      (preview ? '<div class="note"><h4>' + e(preview.action) + '</h4><p>مشتری ' + e(preview.scope.customer) + ' · سررسید ' + ltr(preview.scope.due) + '</p><p>اثر از ' + M.dt(preview.effectiveFrom) + ' · انقضا ' + M.dt(preview.expiresAt) + '</p><p>نسخهٔ پایه ' + M.fa(preview.baseVersion) + ' · ' + M.fa(preview.requestCount) + ' درخواست و ' + M.fa(preview.pendingOrderCount) + ' دستور در صف</p>' + btn('تأیید مستقل و ثبت سیاست', 'confirm-policy', '', 'primary sm') + '</div>' : '') +
      '</div></section>' +
      '<section class="card"><div class="card-h"><h2>سیاست‌های ثبت‌شده</h2><span class="muted">' + M.fa(s.policies.length) + ' نسخه</span></div>' + (s.policies.length ? '<div class="table-wrap"><table><thead><tr><th>نسخه</th><th>اقدام</th><th>مشتری</th><th>سررسید</th><th>بازه</th><th>وضعیت</th></tr></thead><tbody>' + s.policies.map(p => '<tr><td>' + M.fa(p.version) + '</td><td>' + e(p.action) + '</td><td>' + e(p.customer) + '</td><td>' + ltr(p.due) + '</td><td><small>' + M.dt(p.from) + ' تا ' + M.dt(p.to) + '</small></td><td>' + tag(p.active ? 'فعال' : 'غیرفعال', p.active ? 'green' : '') + '</td></tr>').join('') + '</tbody></table></div>' : empty('سیاستی ثبت نشده است.')) + '</div></div>' + '</div>';
  }
  M.dashboard = dashboard;

  /* ================= activity ================= */
  function activity() {
    const s = S();
    return '<section class="card"><div class="card-h"><h2>سابقه ارسال و دریافت</h2><span class="muted">' + M.fa(s.activity.length) + ' رویداد</span></div>' + (s.activity.length ? '<div class="table-wrap"><table><thead><tr><th>زمان تهران</th><th>عملیات</th><th>شناسه گروه</th><th>مرجع</th><th>نتیجه</th></tr></thead><tbody>' + s.activity.map(a => '<tr><td>' + M.dt(a.at) + '</td><td>' + e(M.actKind[a.kind] || a.kind) + '</td><td>' + ltr(a.chat || '—') + '</td><td>' + (typeof a.message === 'number' && a.message >= 1000 ? 'GS-' + a.message : (a.message ? '#' + M.fa(a.message) : '—')) + '</td><td>' + e(a.outcome) + '</td></tr>').join('') + '</tbody></table></div>' : empty('رویدادی ثبت نشده است.')) + '</section>';
  }
  M.activity = activity;

  /* ================= customer app ================= */
  function customerApp() {
    const s = S(), c = M.custApp;
    if (!c.loggedIn) {
      return '<div class="login-wrap"><div class="login-card ca"><div class="brand-lg"><span class="logo">GS</span><div><strong>اپ مشتری آزمایشی</strong><small>نمونهٔ کامل تعاملی</small></div></div><h1>ورود مشتری</h1><p class="lede">مشتری با کلید اپ آزمایشی وارد می‌شود و فقط داده‌های خودش را می‌بیند.</p>' +
        '<form data-form="cust-login" class="login-form"><label>مشتری نمایشی<select name="customer"><option value="0012">فروشندگان طلای پارس (0012)</option><option value="0021">خریداران عمده زرین (0021)</option><option value="0034">مهدی نوروزی (0034)</option></select></label><label>کلید اپ آزمایشی<input name="key" type="password" dir="ltr" value="demo-app-key-000000000000" required></label><button class="btn primary wide" type="submit">ورود</button></form><div class="login-foot"><button type="button" class="btn link" data-act="back-panel">بازگشت به پنل</button></div></div></div>';
    }
    const code = c.customer, name = M.customerName(code);
    const orders = M.custOrders();
    const selected = c.openOrder ? M.order(c.openOrder) : null;
    const detail = selected ? (() => {
      const o = selected, isPayer = o.payer === code;
      const rev = s.reviews.filter(r => r.orderId === o.id && r.posting.state === 'verified');
      return '<section class="card"><div class="card-h"><div><h2>' + M.orderInstruction(o) + '</h2><small>' + (isPayer ? 'شما پرداخت‌کنندهٔ این دستور هستید' : 'شما دریافت‌کنندهٔ این دستور هستید') + ' · سررسید ' + M.date(o.due) + '</small></div>' + tag(M.orderStatus[o.instructionStatus], o.instructionStatus === 'confirmed' ? 'green' : 'amber') + '</div><div class="card-b">' +
        '<div class="kv-list"><div><dt>مبلغ دستور</dt><dd>' + M.toman(o.allocationToman) + '</dd></div><div><dt>سهم باقی‌مانده</dt><dd>' + M.toman(o.remainingToman) + '</dd></div><div><dt>' + (isPayer ? 'دریافت‌کننده' : 'پرداخت‌کننده') + '</dt><dd>' + e(M.customerName(isPayer ? o.receiver : o.payer)) + '</dd></div></div>' +
        (isPayer && o.remainingToman > 0 && o.instructionStatus !== 'cancelled' ? '<div class="action-row">' + btn('کپی دستور پرداخت', 'cust-copy', 'data-id="' + o.id + '"') + btn('ارسال فیش واریز (نمونه)', 'cust-receipt', 'data-id="' + o.id + '"', 'primary') + '</div>' + (c.instruction ? '<textarea class="instruction" readonly aria-label="متن دستور">' + e(c.instruction) + '</textarea>' : '') : '') +
        (rev.length ? '<div class="note"><h4>خلاصهٔ تحویل</h4>' + rev.map(r => '<dl class="kv"><div><dt>دستور</dt><dd>' + M.orderInstruction(o) + '</dd></div><div><dt>مبلغ</dt><dd>' + M.toman(r.amountIrr / 10) + '</dd></div><div><dt>زمان تهران</dt><dd>' + M.dt(r.posting.at) + '</dd></div><div><dt>وضعیت</dt><dd>تأیید شد</dd></div><div><dt>بانک</dt><dd>' + e(r.bank) + '</dd></div><div><dt>پیگیری</dt><dd>' + ltr(r.tracking) + '</dd></div></dl>').join('') + '</div>' : '') +
        '<form data-form="cust-action" data-id="' + o.id + '" class="entryform"><h3>اظهار نظر دربارهٔ دستور</h3><div class="form-grid"><label>اقدام<select name="kind"><option value="dispute">اعتراض</option><option value="correction_requested">درخواست اصلاح</option>' + (!isPayer ? '<option value="collection_claim">ادعای وصول</option><option value="receipt_acknowledged">تأیید دریافت رسید</option>' : '') + '</select></label><label class="span-2">شرح<input name="note" maxlength="300" placeholder="توضیح کوتاه"></label></div><div class="form-actions"><button class="btn" type="submit">ثبت برای بررسی</button></div></form>' +
        '</div></section>';
    })() : '';
    const reqs = s.requests.filter(r => r.customer === code);
    const bal = c.balance;
    return '<div class="app ca-app v-' + (M.V || 'a') + '"><header class="bar"><div><strong>اپ مشتری آزمایشی</strong><small>مشتری ' + e(name) + ' · ' + e(code) + '</small></div><div class="bar-tools"><span class="role-chip">اپ موبایل</span><button type="button" class="btn ghost sm" data-act="logout">خروج</button></div></header><main class="page ca-page">' +
      '<section class="card"><div class="card-h"><h2>تعهدات من</h2><span class="muted">' + M.fa(orders.length) + ' دستور</span></div><div class="card-b">' +
      (orders.length ? '<ul class="order-list">' + orders.map(o => '<li><button type="button" data-act="cust-open" data-id="' + o.id + '"><bdi>' + M.orderInstruction(o) + '</bdi><span>' + (o.payer === code ? 'پرداخت‌کننده' : 'دریافت‌کننده') + '</span><b>' + M.toman(o.remainingToman ? o.remainingToman : o.allocationToman) + '</b>' + tag(M.orderStatus[o.instructionStatus], o.instructionStatus === 'confirmed' ? 'green' : 'amber') + '</button></li>').join('') + '</ul>' : empty('تعهدی ثبت نشده است.')) + '</div></section>' + detail +
      '<div class="two-col"><section class="card"><div class="card-h"><h2>ماندهٔ من</h2></div><div class="card-b"><form data-form="cust-balance" class="toolbar"><label>تاریخ سررسید<input type="date" name="due" dir="ltr" value="2027-01-15"></label><button class="btn primary" type="submit">مشاهده مانده</button></form>' +
      (bal ? '<dl class="profile"><div><dt>مانده نقدی</dt><dd>' + (bal.cashIrr == null ? 'نامشخص' : M.irr(bal.cashIrr)) + '</dd></div><div><dt>قابل تخصیص</dt><dd>' + M.irr(bal.availableIrr) + '</dd></div><div><dt>رزرو</dt><dd>' + M.irr(bal.reservedIrr) + '</dd></div></dl><p class="muted">' + e(bal.source) + '</p>' : '') + '</div></section>' +
      '<section class="card"><div class="card-h"><h2>درخواست دریافت</h2><span class="muted">' + M.fa(reqs.length) + ' درخواست</span></div><div class="card-b">' + (reqs.length ? '<ul>' + reqs.slice().reverse().map(r => '<li>درخواست ' + M.fa(r.id) + ' · ' + M.toman(r.amountToman) + ' · ' + tag(M.reqStatus[r.status], r.status === 'approved' ? 'green' : 'amber') + '</li>').join('') + '</ul>' : '') +
      '<form data-form="cust-request" class="form-grid"><label>نوع حساب<select name="kind"><option value="iban">شبا</option><option value="card">کارت</option></select></label><label>شناسه حساب<input name="identifier" dir="ltr" required placeholder="IR…"></label><label>صاحب حساب<input name="actualOwner" required value="' + e(name) + '"></label><label>بانک<input name="bank" placeholder="بانک ملت"></label><label>مبلغ<input name="amount" inputmode="numeric" required></label><label>واحد<select name="unit"><option value="toman">تومان</option><option value="irr">ریال</option></select></label><label>سررسید<input name="due" type="date" required value="2027-01-18"></label><label class="check"><input type="checkbox" name="split"> امکان چند پرداخت</label><div class="span-3"><button class="btn primary" type="submit">ثبت پیش‌نویس درخواست</button></div></form></div></section></div>' +
      '</main></div>';
  }
  M.customerApp = customerApp;

  /* ================= overlays ================= */
  M.approvalModal = function () {
    const a = S().approval; if (!a) return '';
    return '<div class="backdrop" role="dialog" aria-modal="true" aria-label="تأیید مستقل عملیات"><div class="modal approval">' +
      '<div class="modal-h"><span class="modal-k">تأیید مستقل عملیات</span>' + tag(a.confirmed ? 'تأیید دریافت شد' : 'در انتظار تأیید', a.confirmed ? 'green' : 'amber') + '</div>' +
      '<h3>' + e(a.title) + '</h3><p class="subject">' + e(a.subject) + '</p>' +
      (a.lines.length ? '<ul class="approval-lines">' + a.lines.map(l => '<li>' + e(l) + '</li>').join('') + '</ul>' : '') +
      '<p class="muted small">فقط اگر این عملیات را خودتان آغاز کرده‌اید، فرمان زیر را در گفت‌وگوی خصوصی مالک با ربات بفرستید. آن را در گروه یا برای فرد دیگری نفرستید.</p>' +
      '<div class="cmd-row"><code class="cmd">' + e(a.command) + '</code>' + btn('کپی فرمان', 'copy', 'data-text="' + e(a.command) + '"', 'sm') + '</div>' +
      '<div class="telegram-preview" aria-label="پیش‌نمایش گفت‌وگوی خصوصی ربات"><div class="tg-top"><span class="tg-bot">ربات</span><b>گفت‌وگوی خصوصی مالک</b><small>فقط شما</small></div>' +
      '<div class="tg-body"><div class="tg-msg out">' + e(a.command) + '</div>' + (a.confirmed ? '<div class="tg-msg in">تأیید ثبت شد ✓<small>این تأیید فقط برای همان درخواست و تا ۳ دقیقه معتبر است</small></div>' : '<div class="tg-msg hint">ربات منتظر فرمان تأیید شماست…</div>') + '</div>' +
      '<div class="tg-foot">' + (a.confirmed ? '<span class="chip ok">تأیید دریافت شد</span>' : btn('ارسال فرمان تأیید در گفت‌وگوی خصوصی (نمونه)', 'sim-approve', '', 'primary sm')) + '</div></div>' +
      (a.hint ? '<p class="hint-error" role="alert">' + e(a.hint) + '</p>' : '') +
      '<div class="modal-actions">' + btn('تأیید کردم؛ ادامه عملیات', 'approve-confirm', '', 'primary') + btn('انصراف', 'approve-cancel', '', 'ghost') + '</div>' +
      '</div></div>';
  };

  M.simulator = function () {
    const s = S(), sim = s.sim; if (!sim.open) return '';
    const chats = [['owner', 'گفت‌وگوی خصوصی ربات با مالک']].concat(s.groups.filter(g => s.tg[g.id]).map(g => [g.id, g.title]));
    const msgs = s.tg[sim.chat] || [];
    const body = msgs.length ? msgs.map(m => '<div class="tg-msg ' + (m.bot ? 'in' : 'out') + (m.command ? ' cmdmsg' : '') + '">' + e(m.text) + '<small>' + e(m.from) + ' · ' + M.clock(m.at) + '</small></div>').join('') : '<p class="tg-empty">گفت‌وگویی ثبت نشده است.</p>';
    const controls = sim.chat === 'owner'
      ? '<p class="muted small">در گفت‌وگوی خصوصی مالک فقط فرمان‌های ربات معنا دارند. برای تأیید یک عملیات، از پنجرهٔ تأیید مستقل «ارسال فرمان تأیید» را بزنید.</p>'
      : '<div class="tg-quick">' + btn('ارسال پیام معرفی حساب', 'sim-send', 'data-kind="account"', 'sm') + btn('ارسال فیش واریز', 'sim-send', 'data-kind="receipt"', 'sm') + btn('فیش با زمان ۱۸:۰۰', 'sim-send', 'data-kind="receipt_late"', 'sm') + btn('پیام عادی', 'sim-send', 'data-kind="ordinary"', 'sm ghost') + '</div>' +
        '<form class="tg-input" data-form="sim-text"><input name="text" placeholder="پیام مشتری…" autocomplete="off" aria-label="پیام مشتری"><button class="btn primary sm" type="submit">ارسال</button></form>';
    return '<aside class="sim-drawer" aria-label="شبیه‌ساز تلگرام"><div class="sim-head"><div><span class="tg-bot">ربات</span><strong>شبیه‌ساز تلگرام</strong><small>پیام‌های ساختگی؛ بدون اتصال واقعی</small></div>' + btn('بستن', 'sim-close', '', 'ghost sm') + '</div>' +
      '<div class="sim-tabs">' + chats.map(c => '<button type="button" class="' + (sim.chat === c[0] ? 'on' : '') + '" data-act="sim-chat" data-chat="' + c[0] + '">' + e(c[1]) + '</button>').join('') + '</div>' +
      '<div class="sim-body">' + body + '</div>' + controls + '</aside>';
  };

  M.tour = function () {
    const s = S(), t = s.tour; if (!t.open || s.view !== 'panel' || !s.loggedIn) return '';
    const steps = M.tourSteps, step = steps[t.step];
    return '<section class="tour" aria-label="دموی گام‌به‌گام"><div class="tour-h"><span class="tour-k">دموی گام‌به‌گام · گام ' + M.fa(t.step + 1) + ' از ' + M.fa(steps.length) + '</span><button type="button" class="icon-btn" data-act="tour-close" aria-label="بستن دمو">✕</button></div>' +
      '<div class="tour-progress" aria-hidden="true">' + steps.map((x, i) => '<span class="' + (i < t.step ? 'done' : i === t.step ? 'now' : '') + '"></span>').join('') + '</div>' +
      '<h3>' + e(step.title) + '</h3><p>' + e(step.text) + '</p>' +
      (step.done && step.done(s) ? '<p class="tour-ok">این گام انجام شد ✓</p>' : '') +
      '<div class="tour-actions">' + (t.step > 0 ? btn('قبلی', 'tour-prev', '', 'ghost sm') : '') + btn(step.goLabel || (step.action ? step.actionLabel : 'باز کردن'), 'tour-go', '', 'primary sm') + (t.step < steps.length - 1 ? btn('گام بعد', 'tour-next', '', 'sm') : btn('پایان دمو', 'tour-close', '', 'sm')) + '</div></section>';
  };

  M.toastView = function () {
    const t = S().toast; if (!t) return '';
    return '<div class="toast ' + (t.kind || 'ok') + '" role="status">' + e(t.text) + '</div>';
  };
})();
