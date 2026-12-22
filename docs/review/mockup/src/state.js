/* GoldSettle full-app mockup — shared state, synthetic data and flow actions.
   No network, no storage of real data. Everything lives in memory for the demo. */
(function () {
  'use strict';
  const M = window.M = {};

  /* ---------- formatting helpers ---------- */
  const numFmt = new Intl.NumberFormat('fa-IR');
  M.fa = n => numFmt.format(Number(n));
  M.toman = n => n == null ? '—' : numFmt.format(Number(n)) + ' تومان';
  M.irr = n => n == null ? '—' : numFmt.format(Number(n)) + ' ریال';
  const fmt = o => new Intl.DateTimeFormat('fa-IR', Object.assign({ timeZone: 'Asia/Tehran' }, o));
  const fDate = fmt({ year: 'numeric', month: '2-digit', day: '2-digit' });
  const fClock = fmt({ hour: '2-digit', minute: '2-digit' });
  const fDT = fmt({ month: 'long', day: 'numeric', hour: '2-digit', minute: '2-digit', second: '2-digit' });
  const fDay = fmt({ month: 'long', day: 'numeric' });
  M.date = iso => iso ? fDate.format(new Date(iso)) : '—';
  M.clock = iso => iso ? fClock.format(new Date(iso)) : '—';
  M.dt = iso => iso ? fDT.format(new Date(iso)) : '—';
  M.dayName = iso => iso ? fDay.format(new Date(iso)) : '—';
  M.esc = s => String(s == null ? '' : s).replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  M.digits = s => String(s == null ? '' : s).replace(/[۰-۹]/g, d => String(d.charCodeAt(0) - 0x6F0)).replace(/[٠-٩]/g, d => String(d.charCodeAt(0) - 0x660));
  M.code4 = () => Math.floor(1000 + Math.random() * 9000).toString();

  /* Demo clock: starts at 2027-01-14 13:30 Tehran and advances two minutes per event. */
  const T0 = Date.parse('2027-01-14T13:30:00+03:30');
  let tick = 0;
  M.now = () => new Date(T0 + (tick++) * 120000).toISOString();
  const at = (dayOffset, hhmm) => {
    const base = new Date(Date.parse('2027-01-14T00:00:00+03:30') + dayOffset * 86400000);
    const d = new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Tehran', year: 'numeric', month: '2-digit', day: '2-digit' }).format(base);
    return new Date(d + 'T' + hhmm + ':00+03:30').toISOString();
  };

  /* ---------- static dictionaries ---------- */
  M.ROLES = { owner: 'مالک', operator: 'اپراتور', accountant: 'حسابدار', manager: 'مدیر' };
  M.STAFF_ROLE = { null: 'بدون نقش', 1: 'اپراتور', 2: 'حسابدار' };
  M.reqStatus = { draft: 'پیش‌نویس', approved: 'تأیید حساب', frozen: 'ارسال تازه متوقف', cancelled: 'لغوشده' };
  M.orderStatus = { pending: 'در انتظار ارسال', queued: 'در صف دستور', sent: 'ارسال شد', confirmed: 'تحویل تأیید شد', cancellationPending: 'لغو در انتظار تطبیق', cancelled: 'لغو شده' };
  M.reviewStatus = { open: 'در صف', matched: 'تطبیق‌شده', posted: 'ثبت مالی تأیید شد', delivered: 'خلاصه تحویل شد', held: 'توقف در مرز ۱۸:۰۰' };
  M.timingReasons = { BoundaryPending: 'پرداخت در ۱۸:۰۰:۰۰', BoundaryPrecision: 'دقت زمان بانک برای تعیین مرز کافی نیست', AfterCutoffReview: 'پرداخت پس از مرز زمانی', PostCloseExtra: 'مازاد پس از بستن روز', bank_date_conflict: 'تاریخ بانک نیازمند بررسی' };
  M.timingStatus = { pending: 'در انتظار واگذاری', claimed: 'واگذارشده', awaitingEvidence: 'در انتظار مدرک', decided: 'تصمیم ثبت شده', closed: 'بسته‌شده' };
  M.custStatus = { ACTIVE: 'فعال', INACTIVE: 'غیرفعال', BLOCKED: 'مسدود' };
  M.custType = { Individual: 'حقیقی', Organization: 'حقوقی' };
  M.actKind = { group_link: 'اتصال گروه', approval: 'تأیید مستقل', order: 'صدور دستور', order_delivery: 'ارسال دستور', receipt_review: 'بررسی فیش', receipt_delivery: 'ارسال خلاصه', group_member: 'عضویت گروه', message: 'دریافت پیام', policy: 'سیاست مدیر', customer: 'پرونده مشتری', settle: 'بستن روز' };
  M.decisionLabels = { 'توقف تخصیص': 'توقف تخصیص', 'توقف ثبت': 'توقف ثبت', 'انحصار': 'پرداخت‌کنندهٔ انحصاری', 'اولویت': 'اولویت', 'حد': 'حد صریح', 'تمدید': 'تمدید', 'توقف اضطراری': 'توقف اضطراری', 'رفع‌توقف': 'رفع توقف اضطراری' };

  /* ---------- seed data ---------- */
  function seed() {
    const customers = [
      { id: 'c12', code: '0012', type: 'Organization', name: 'فروشندگان طلای پارس', firstName: '', lastName: '', organizationName: 'فروشندگان طلای پارس', displayName: 'فروشندگان طلای پارس', mobile: '09121234567', telegramUserId: '771230', telegramUsername: 'sara_a', status: 'ACTIVE', kimiaVerification: 'unavailable', groups: ['-1002101'], created: at(-20, '09:10') },
      { id: 'c21', code: '0021', type: 'Organization', name: 'خریداران عمده زرین', organizationName: 'خریداران عمده زرین', displayName: 'خریداران عمده زرین', mobile: '09129876543', telegramUserId: '502114', telegramUsername: 'reza_m', status: 'ACTIVE', kimiaVerification: 'unavailable', groups: ['-1002044'], created: at(-18, '10:00') },
      { id: 'c34', code: '0034', type: 'Individual', name: 'مهدی نوروزی', firstName: 'مهدی', lastName: 'نوروزی', displayName: 'مهدی نوروزی', mobile: '09351112233', telegramUserId: '884120', telegramUsername: 'naser_r', status: 'ACTIVE', kimiaVerification: 'unavailable', groups: ['-1003099'], created: at(-12, '11:30') },
      { id: 'c55', code: '0055', type: 'Individual', name: 'طلافروشی نگین', firstName: 'زهرا', lastName: 'کاظمی', displayName: 'طلافروشی نگین', mobile: '09122223344', telegramUserId: '', telegramUsername: '', status: 'INACTIVE', kimiaVerification: 'unavailable', groups: [], created: at(-40, '12:00') },
      { id: 'c77', code: '0077', type: 'Individual', name: 'نیازمند تکمیل', firstName: '', lastName: '', displayName: '', mobile: '', telegramUserId: '', telegramUsername: '', status: 'ACTIVE', kimiaVerification: 'unavailable', groups: [], created: at(-3, '15:00'), requiresCompletion: true }
    ];

    const groups = [
      {
        id: '-1002101', title: 'گروه فروشندگان طلا', customer: '0012', version: 2, validFrom: at(-14, '09:00'), revokedAt: null,
        members: [
          { uid: '771230', name: 'سارا احمدی', username: 'sara_a', status: 'present', role: null, sender: false, rep: null, lastSeen: at(0, '12:58'), msgCount: 14, source: 'message' },
          { uid: '502114', name: 'رضا محمدی', username: 'reza_m', status: 'present', role: null, sender: true, rep: null, lastSeen: at(0, '13:05'), msgCount: 31, source: 'message' },
          { uid: '663901', name: 'محمد کریمی', username: 'm_karimi', status: 'left', role: 1, sender: false, rep: null, lastSeen: at(-2, '10:15'), msgCount: 8, source: 'chat_member', flag: 'خارج‌شده از گروه — دسترسی اپراتور نیازمند بررسی' },
          { uid: '884120', name: 'ناصر رضایی', username: 'naser_r', status: 'present', role: null, sender: false, rep: null, lastSeen: at(-1, '16:20'), msgCount: 5, source: 'message' },
          { uid: '991002', name: 'مریم صادقی', username: 'maryam_s', status: 'present', role: null, sender: false, rep: 'PENDING', lastSeen: at(0, '11:02'), msgCount: 9, source: 'message' }
        ]
      },
      {
        id: '-1002044', title: 'گروه خریداران عمده', customer: '0021', version: 1, validFrom: at(-11, '10:00'), revokedAt: null,
        members: [
          { uid: '502114', name: 'رضا محمدی', username: 'reza_m', status: 'present', role: null, sender: true, rep: null, lastSeen: at(0, '12:40'), msgCount: 22, source: 'message' },
          { uid: '120455', name: 'امیر تهرانی', username: 'amir_t', status: 'present', role: 2, sender: false, rep: null, lastSeen: at(0, '12:32'), msgCount: 17, source: 'message' },
          { uid: '330912', name: 'کاوه رستمی', username: 'kaveh_r', status: 'present', role: null, sender: false, rep: null, lastSeen: at(-1, '09:00'), msgCount: 3, source: 'admin' }
        ]
      },
      {
        id: '-1003099', title: 'گروه صرافی آفتاب', customer: '0034', version: 1, validFrom: at(-9, '10:30'), revokedAt: null,
        members: [
          { uid: '884120', name: 'ناصر رضایی', username: 'naser_r', status: 'present', role: null, sender: true, rep: null, lastSeen: at(-1, '16:20'), msgCount: 6, source: 'message' },
          { uid: '445001', name: 'مهدی نوروزی', username: 'naser_r', status: 'present', role: 1, sender: false, rep: null, lastSeen: at(0, '10:40'), msgCount: 11, source: 'chat_member' }
        ]
      }
    ];

    const messages = [
      { id: 101, customer: '0012', group: '-1002101', kind: 'text', mode: 'telegram', sender: 'رضا محمدی', text: 'سلام. حساب شبا IR120170000000123456789012 به نام فروشندگان طلای پارس. مبلغ ۸۰۰٬۰۰۰٬۰۰۰ تومان تا سررسید ۲۰۲۷-۰۱-۱۵. لطفاً دستور پرداخت صادر شود.', at: at(0, '12:41'), intent: 'account', status: 'review', hint: 'پیام معرفی حساب — آمادهٔ ساخت درخواست', proposal: { amountToman: 800000000, destination: 'IR120170000000123456789012', owner: 'فروشندگان طلای پارس', due: '2027-01-15' } },
      { id: 102, customer: '0021', group: '-1002044', kind: 'photo', mode: 'telegram', sender: 'امیر تهرانی', text: 'فیش واریز بابت دستور GS-1001 را فرستادم؛ لطفاً بررسی کنید.', at: at(0, '11:47'), intent: 'receipt', status: 'received', hint: 'فیش واریز — در صف بررسی' },
      { id: 103, customer: '0034', group: '-1003099', kind: 'text', mode: 'telegram', sender: 'مهدی نوروزی', text: 'پیگیری تلفنی انجام شد؛ منتظر تأیید هستیم.', at: at(0, '10:40'), intent: 'ordinary', status: 'received', hint: 'پیام عادی — بدون اقدام مالی' },
      { id: 104, customer: '0012', group: '-1002101', kind: 'voice', mode: 'telegram', sender: 'ناصر رضایی', text: '[پیام صوتی ۰:۲۴]', at: at(0, '09:12'), intent: 'unclear', status: 'review', hint: 'پیام صوتی — تفسیر دستی لازم است' },
      { id: 105, customer: '0034', group: '-1003099', kind: 'photo', mode: 'telegram', sender: 'مهدی نوروزی', text: 'فیش واریز بابت دستور GS-1002؛ ساعت ۱۸:۰۰ ثبت شده است.', at: at(0, '18:00'), intent: 'receipt', status: 'received', hint: 'فیش واریز در مرز ۱۸:۰۰ — نیازمند بررسی' }
    ];

    const requests = [
      { id: 1, customer: '0012', messageId: null, amountToman: 800000000, due: '2027-01-15', status: 'approved', created: at(-1, '10:00'), channel: 'تلگرام', note: 'درخواست هفتهٔ جاری', limits: { split: true, minimumToman: null, maximumToman: 500000000, count: 3, method: 'کارت به کارت' }, account: { kind: 'iban', identifier: 'IR120170000000123456789012', owner: 'فروشندگان طلای پارس', bank: 'بانک ملت', bankDocument: 'بانک ملت', complete: true, ownerSource: 'پیام مشتری در گروه', identifierSource: 'پیام معرفی حساب' }, verified: { bankIdentifier: 'IR120170000000123456789012', bankOwner: 'فروشندگان طلای پارس', evidence: 'اعلامیهٔ بانک ملت — ۱۴ دی', at: at(-1, '11:05') }, planId: 1 }
    ];

    const orders = [
      { id: 1000, payer: '0021', payerChat: '-1002044', receiver: '0012', receiverChat: '-1002101', requestId: null, due: '2027-01-13', allocationToman: 300000000, paidToman: 300000000, remainingToman: 0, instructionStatus: 'confirmed', created: at(-4, '09:00'), sentAt: at(-4, '09:30'), confirmedAt: at(-4, '12:10'), delivery: 'sent', cancellation: null },
      { id: 1001, payer: '0021', payerChat: '-1002044', receiver: '0012', receiverChat: '-1002101', requestId: 1, due: '2027-01-15', allocationToman: 500000000, paidToman: 0, remainingToman: 500000000, instructionStatus: 'sent', created: at(-1, '11:20'), sentAt: at(-1, '11:25'), delivery: 'sent', cancellation: null },
      { id: 1002, payer: '0034', payerChat: '-1003099', receiver: '0012', receiverChat: '-1002101', requestId: 1, due: '2027-01-15', allocationToman: 300000000, paidToman: 0, remainingToman: 300000000, instructionStatus: 'queued', created: at(-1, '11:20'), sentAt: null, delivery: 'pending', cancellation: null }
    ];

    const reviews = [
      { id: 'r1', messageId: 102, customer: '0021', group: '-1002044', bank: 'بانک ملت', amountIrr: 5000000000, tracking: '847291', depositor: 'خریداران عمده زرین', day: '2027-01-14', time: '11:42', readability: 'readable', timing: 'before_cutoff', status: 'open', owner: null, orderId: null, match: null, posting: { state: 'ready', refA: null, refB: null, delivery: null }, history: [] },
      { id: 'r2', messageId: 105, customer: '0034', group: '-1003099', bank: 'بانک سامان', amountIrr: 3000000000, tracking: '551908', depositor: 'مهدی نوروزی', day: '2027-01-14', time: '18:00:00', readability: 'readable', timing: 'cross_day_hold', status: 'held', owner: null, orderId: 1002, match: null, posting: { state: 'ready', refA: null, refB: null, delivery: null }, history: [] }
    ];

    const cases = [
      { id: 'tc1', messageId: 105, reason: 'BoundaryPending', status: 'pending', owner: null, orderId: 1002, heldIrr: 3000000000, ageDays: 0, timing: { bankDay: '2027-01-14', bankTime: '18:00:00', sentAt: at(0, '18:01'), ingestedAt: at(0, '18:01') }, evidence: 'فیش بانک سامان', history: [], assignmentTargets: ['اپراتور شیفت عصر', 'اپراتور شب'], disposition: null, finalReference: null }
    ];

    const activity = [
      { at: at(-4, '12:10'), kind: 'receipt_delivery', chat: '-1002101', message: 0, outcome: 'sent' },
      { at: at(-1, '11:05'), kind: 'approval', chat: '-1002101', message: 0, outcome: 'approved' },
      { at: at(-1, '11:25'), kind: 'order_delivery', chat: '-1002044', message: 1001, outcome: 'sent' },
      { at: at(0, '11:47'), kind: 'message', chat: '-1002044', message: 102, outcome: 'received' },
      { at: at(0, '12:41'), kind: 'message', chat: '-1002101', message: 101, outcome: 'received' },
      { at: at(0, '18:01'), kind: 'message', chat: '-1003099', message: 105, outcome: 'received' }
    ];

    const tg = {
      '-1002101': [
        { from: 'سارا احمدی', text: 'گزارش روزانه آماده شد.', at: at(0, '09:30') },
        { from: 'رضا محمدی', text: 'سلام. حساب شبا IR120170000000123456789012 به نام فروشندگان طلای پارس. مبلغ ۸۰۰٬۰۰۰٬۰۰۰ تومان تا سررسید ۲۰۲۷-۰۱-۱۵. لطفاً دستور پرداخت صادر شود.', at: at(0, '12:41') }
      ],
      '-1002044': [
        { from: 'امیر تهرانی', text: 'فیش واریز بابت دستور GS-1001 را فرستادم؛ لطفاً بررسی کنید.', at: at(0, '11:47'), photo: true }
      ],
      '-1003099': [
        { from: 'مهدی نوروزی', text: 'پیگیری تلفنی انجام شد؛ منتظر تأیید هستیم.', at: at(0, '10:40') }
      ],
      'owner': []
    };

    return {
      role: 'owner', tab: 'home', view: 'panel', loggedIn: false, loginRole: 'owner',
      customers, groups, messages, requests, orders, reviews, cases, activity, tg,
      policies: [{ version: 1, action: 'توقف تخصیص', customer: '0055', due: '2027-01-20', from: at(-3, '08:00'), to: at(3, '18:00'), active: false, recordedAt: at(-3, '08:05'), recordedBy: 'مالک' }],
      closedDays: [], seq: { message: 105, request: 1, order: 1002, review: 2, case: 1, policy: 1, customer: 77, rep: 2, approval: 0 },
      selected: null, openReview: null, openRequest: null, openOrder: null, openCustomer: null, openCustomerTab: 0,
      customerQuery: '', inboxFilter: 'open', showAll: false,
      approval: null, toast: null, sim: { open: false, chat: '-1002101' },
      tour: { step: 0, open: true, accountMsgId: null, requestId: null, orderId: null, reviewId: null, done: {} },
      theme: 'light', navCollapsed: false, navOpen: false, dialog: null, groupOpen: '-1002101', customerForm: null, linkFlow: null, discovery: null, repDraft: null
    };
  }

  M.seed = seed;
  M.state = M.seed();
  M.render = function () {};
  M.go = function (tab) { const s = M.state; s.view = 'panel'; s.tab = tab; s.navOpen = false; for (let i = 1; i < arguments.length; i++) Object.assign(s, arguments[i] || {}); M.render(); };

  M.toast = function (text, kind) {
    M.state.toast = { text, kind: kind || 'ok', at: Date.now() };
    M.render();
    const t = M.state.toast;
    setTimeout(() => { if (M.state.toast === t) { M.state.toast = null; M.render(); } }, 4200);
  };

  M.log = function (kind, chat, message, outcome) {
    M.state.activity.unshift({ at: M.now(), kind, chat: chat || null, message: message || 0, outcome: outcome || 'ok' });
  };

  M.customer = code => M.state.customers.find(c => c.code === code);
  M.customerName = code => { const c = M.customer(code); return c ? (c.displayName || c.name || c.code) : code; };
  M.group = id => M.state.groups.find(g => g.id === id);
  M.groupTitle = id => { const g = M.group(id); return g ? g.title : id; };
  M.request = id => M.state.requests.find(r => r.id === id);
  M.order = id => M.state.orders.find(o => o.id === id);
  M.review = id => M.state.reviews.find(r => r.id === id);

  /* ---------- approval (independent owner approval over private Telegram) ---------- */
  M.askApproval = function (opts) {
    const code = M.code4() + '-' + M.code4().slice(0, 2) + 'A';
    M.state.approval = { code, command: '/approve ' + code, title: opts.title, subject: opts.subject, lines: opts.lines || [], onConfirm: opts.onConfirm, confirmed: false, hint: '', issuedAt: M.now() };
    if (M.state.sim.open) M.state.sim.chat = 'owner';
    M.render();
  };
  M.simulateApproval = function () {
    const a = M.state.approval; if (!a) return;
    M.state.tg.owner.push({ from: 'مالک', text: a.command, at: M.now(), command: true });
    M.state.tg.owner.push({ from: 'ربات', text: 'تأیید ثبت شد ✓ (این تأیید فقط برای همان درخواست و تا ۳ دقیقه معتبر است)', at: M.now(), bot: true });
    a.confirmed = true;
    M.render();
  };
  M.confirmApproval = function () {
    const a = M.state.approval; if (!a) return;
    if (!a.confirmed) { a.hint = 'تأیید هنوز دریافت نشده است. فرمان را در گفت‌وگوی خصوصی ربات با حساب مالک بفرستید یا در شبیه‌ساز تلگرام دکمهٔ «ارسال فرمان تأیید» را بزنید.'; M.render(); return; }
    const run = a.onConfirm;
    M.state.approval = null;
    M.log('approval', null, 0, 'approved');
    if (run) run();
    M.render();
  };
  M.cancelApproval = function () { M.state.approval = null; M.render(); };

  /* ---------- Telegram simulator ---------- */
  M.simOpen = function (chat) { M.state.sim.open = true; if (chat) M.state.sim.chat = chat; M.render(); };
  M.simClose = function () { M.state.sim.open = false; M.render(); };

  function addMessageObj(o) {
    const s = M.state; const id = ++s.seq.message;
    const msg = Object.assign({ id, at: M.now(), mode: 'telegram', status: 'review' }, o);
    s.messages.push(msg); s.activity.unshift({ at: msg.at, kind: 'message', chat: msg.group, message: id, outcome: 'received' });
    return msg;
  }
  M.addMessageObj = addMessageObj;

  M.simSend = function (kind) {
    const s = M.state, chat = s.sim.chat;
    s.sim.open = false;
    const byChat = { '-1002101': '0012', '-1002044': '0021', '-1003099': '0034' };
    const senderByChat = { '-1002101': 'رضا محمدی', '-1002044': 'امیر تهرانی', '-1003099': 'مهدی نوروزی' };
    if (chat === 'owner') { M.toast('در گفت‌وگوی خصوصی مالک فقط فرمان‌های ربات معنا دارند.', 'info'); return; }
    const customer = byChat[chat];
    if (kind === 'account') {
      const text = 'سلام. حساب شبا IR180120000000998877665544 به نام ' + M.customerName(customer) + '. مبلغ ۴۵۰٬۰۰۰٬۰۰۰ تومان تا سررسید ۲۰۲۷-۰۱-۱۸. لطفاً دستور پرداخت صادر شود.';
      const msg = addMessageObj({ customer, group: chat, kind: 'text', sender: senderByChat[chat], text, intent: 'account', hint: 'پیام معرفی حساب — آمادهٔ ساخت درخواست', proposal: { amountToman: 450000000, destination: 'IR180120000000998877665544', owner: M.customerName(customer), due: '2027-01-18' } });
      s.tg[chat].push({ from: senderByChat[chat], text, at: msg.at });
      if (s.tour.step === 1) { s.tour.accountMsgId = msg.id; s.tour.done[1] = true; }
      s.selected = msg.id; s.tab = 'inbox';
      M.toast('پیام جدید از ' + M.groupTitle(chat) + ' در صف پیام‌ها ثبت شد.', 'ok');
    } else if (kind === 'receipt' || kind === 'receipt_late') {
      // find an open order for this payer that has been sent, else fall back to any open order
      const payer = customer;
      let order = s.orders.find(o => o.payer === payer && o.instructionStatus === 'sent' && o.remainingToman > 0 && o.delivery === 'sent');
      if (!order) { M.toast('برای این گروه دستور ارسال‌شدهٔ دارای مانده وجود ندارد. ابتدا دستور را در «دستورهای پرداخت» ارسال کنید.', 'warn'); return; }
      const late = kind === 'receipt_late';
      const amountIrr = order.remainingToman * 10;
      const tracking = String(100000 + Math.floor(Math.random() * 899999));
      const bank = payer === '0034' ? 'بانک سامان' : 'بانک ملت';
      const time = late ? '18:00:00' : '13:18';
      const text = 'فیش واریز بابت دستور ' + M.orderInstruction(order) + ' — مبلغ ' + M.toman(order.remainingToman) + (late ? ' — ساعت ۱۸:۰۰ ثبت شده.' : '.');
      const msg = addMessageObj({ customer: payer, group: chat, kind: 'photo', sender: senderByChat[chat], text, intent: 'receipt', status: 'received', hint: late ? 'فیش واریز در مرز ۱۸:۰۰ — نیازمند بررسی' : 'فیش واریز — در صف بررسی' });
      s.tg[chat].push({ from: senderByChat[chat], text, at: msg.at, photo: true });
      const rid = 'r' + (++s.seq.review);
      const review = { id: rid, messageId: msg.id, customer: payer, group: chat, bank, amountIrr, tracking, depositor: M.customerName(payer), day: '2027-01-14', time, readability: 'readable', timing: late ? 'cross_day_hold' : 'before_cutoff', status: late ? 'held' : 'open', owner: null, orderId: late ? order.id : null, match: null, posting: { state: 'ready', refA: null, refB: null, delivery: null }, history: [] };
      s.reviews.push(review);
      if (late) {
        const cid = 'tc' + (++s.seq.case);
        s.cases.push({ id: cid, messageId: msg.id, reason: 'BoundaryPending', status: 'pending', owner: null, orderId: order.id, heldIrr: amountIrr, ageDays: 0, timing: { bankDay: '2027-01-14', bankTime: '18:00:00', sentAt: msg.at, ingestedAt: msg.at }, evidence: 'فیش ' + bank, history: [], assignmentTargets: ['اپراتور شیفت عصر', 'اپراتور شب'], disposition: null, finalReference: null });
      }
      if (s.tour.step === 5 && !late) { s.tour.reviewId = rid; s.tour.done[5] = true; }
      s.tab = 'inbox'; s.selected = msg.id;
      M.toast('فیش واریز ثبت شد و در «صف بررسی فیش» قرار گرفت.', 'ok');
    } else if (kind === 'ordinary') {
      const text = 'سلام، وضعیت حساب را پیگیری می‌کنیم.';
      const msg = addMessageObj({ customer, group: chat, kind: 'text', sender: senderByChat[chat], text, intent: 'ordinary', status: 'received', hint: 'پیام عادی — بدون اقدام مالی' });
      s.tg[chat].push({ from: senderByChat[chat], text, at: msg.at });
      s.tab = 'inbox';
      M.toast('پیام عادی ثبت شد.', 'ok');
    }
    M.render();
  };

  M.simText = function (text) {
    const s = M.state, chat = s.sim.chat;
    if (!text.trim()) return;
    s.sim.open = false;
    if (chat === 'owner') { s.tg.owner.push({ from: 'مالک', text, at: M.now() }); M.render(); return; }
    const byChat = { '-1002101': '0012', '-1002044': '0021', '-1003099': '0034' };
    const senderByChat = { '-1002101': 'رضا محمدی', '-1002044': 'امیر تهرانی', '-1003099': 'مهدی نوروزی' };
    const msg = addMessageObj({ customer: byChat[chat], group: chat, kind: 'text', sender: senderByChat[chat], text, intent: 'ordinary', status: 'received', hint: 'پیام عادی — بدون اقدام مالی' });
    s.tg[chat].push({ from: senderByChat[chat], text, at: msg.at });
    s.tab = 'inbox';
    M.toast('پیام در صف پیام‌ها ثبت شد.', 'ok');
    M.render();
  };

  M.orderInstruction = o => 'GS-' + o.id;

  /* ---------- inbox ---------- */
  M.openMessage = function (id) { M.state.tab = 'inbox'; M.state.selected = id; M.render(); };
  M.closeMessage = function () { M.state.selected = null; M.render(); };
  M.ignoreMessage = function (id) {
    const m = M.state.messages.find(x => x.id === id); if (!m) return;
    m.status = 'ignored'; M.state.selected = null; M.toast('پیام بدون اقدام مالی آرشیو شد.', 'info'); M.render();
  };
  M.reanalyse = function (id) {
    const m = M.state.messages.find(x => x.id === id); if (!m) return;
    const d = M.digits(m.text || '');
    const amountMatch = d.match(/(\d{7,})/);
    if (amountMatch && m.intent !== 'receipt') {
      m.intent = 'account'; m.status = 'review';
      m.proposal = m.proposal || { amountToman: Number(amountMatch[1]), destination: '', owner: '', due: '2027-01-18' };
      m.hint = 'تحلیل دوباره: پیام معرفی حساب تشخیص داده شد.';
    }
    M.toast('نتیجهٔ تحلیل به‌روز شد.', 'ok'); M.render();
  };
  M.askQuestion = function (id, q) {
    const m = M.state.messages.find(x => x.id === id); if (!m || !q.trim()) return;
    M.state.tg[m.group].push({ from: 'ربات (پرسش اپراتور)', text: q, at: M.now(), bot: true });
    M.log('message', m.group, id, 'question');
    M.toast('پرسش در همان گروه ارسال شد.', 'ok'); M.render();
  };

  M.createRequest = function (msgId, f) {
    const s = M.state, m = s.messages.find(x => x.id === msgId); if (!m) return;
    const amount = Number(M.digits(f.amount)); if (!amount) { M.toast('مبلغ درخواست را وارد کنید.', 'warn'); return; }
    const req = { id: ++s.seq.request, customer: m.customer, messageId: msgId, amountToman: amount, due: f.due || '2027-01-18', status: 'draft', created: M.now(), channel: 'تلگرام', limits: { split: !!f.split, minimumToman: f.minimum ? Number(M.digits(f.minimum)) : null, maximumToman: f.maximum ? Number(M.digits(f.maximum)) : null, count: f.count ? Number(M.digits(f.count)) : null, method: f.method || null }, account: { kind: f.kind || 'iban', identifier: (f.destination || '').trim(), owner: (f.owner || '').trim(), bank: 'بانک ملت', bankDocument: 'بانک ملت', complete: /^IR\d{24}$/i.test((f.destination || '').trim()) || /^\d{16}$/.test((f.destination || '').trim()), ownerSource: f.source || 'پیام مشتری', identifierSource: f.source || 'پیام مشتری' }, verified: null, planId: null, tour: s.tour.step === 2 };
    s.requests.push(req); m.status = 'ordered';
    if (s.tour.step === 2) { s.tour.requestId = req.id; s.tour.done[2] = true; }
    s.selected = null; s.tab = 'requests'; s.openRequest = req.id;
    M.toast('پیش‌نویس درخواست حساب ثبت شد (شمارهٔ ' + M.fa(req.id) + ').', 'ok'); M.render();
  };

  M.approveRequest = function (id) {
    const r = M.request(id); if (!r) return;
    M.askApproval({
      title: 'تأیید مستقل حساب', subject: 'درخواست ' + M.fa(r.id) + ' · ' + M.customerName(r.customer),
      lines: ['مبلغ ' + M.toman(r.amountToman) + ' · سررسید ' + M.date(r.due), 'شناسهٔ مقصد ' + r.account.identifier, 'صاحب حساب ' + r.account.owner],
      onConfirm: () => {
        r.status = 'approved'; r.verified = { bankIdentifier: r.account.identifier, bankOwner: r.account.owner, evidence: 'تأیید مستقل مالک', at: M.now() };
        if (M.state.tour.step === 3) { r.tour = true; }
        M.toast('حساب درخواست ' + M.fa(r.id) + ' تأیید شد. اکنون می‌توانید سهم‌ها را پیشنهاد و رزرو کنید.', 'ok');
      }
    });
  };
  M.addIncrease = function (id, f) {
    const r = M.request(id); if (!r) return;
    const delta = Number(M.digits(f.delta)); if (!delta || !f.evidence) { M.toast('مبلغ افزایش و منشأ آن لازم است.', 'warn'); return; }
    r.amountToman += delta; r.increase = { delta, evidence: f.evidence, at: M.now() };
    M.toast('افزایش ثبت شد: ' + M.toman(delta), 'ok'); M.render();
  };
  M.changeAccount = function (id, f) {
    const r = M.request(id); if (!r) return;
    const ident = (f.destination || '').trim(); if (!ident) { M.toast('شناسهٔ مقصد را وارد کنید.', 'warn'); return; }
    r.account = { kind: f.kind || 'iban', identifier: ident, owner: f.owner || r.account.owner, bank: r.account.bank, bankDocument: r.account.bankDocument, complete: /^IR\d{24}$/i.test(ident) || /^\d{16}$/.test(ident), ownerSource: f.ownerSource || 'اصلاح اپراتور', identifierSource: f.identifierSource || 'اصلاح اپراتور' };
    r.status = 'draft'; r.verified = null;
    M.toast('نسخهٔ تازهٔ حساب ثبت شد؛ نیازمند تأیید مستقل است.', 'ok'); M.render();
  };
  M.freezeRequest = function (id, reason) {
    const r = M.request(id); if (!r || !reason) { M.toast('دلیل لغو را وارد کنید.', 'warn'); return; }
    r.status = 'frozen'; r.freezeReason = reason;
    M.toast('درخواست ' + M.fa(r.id) + ' متوقف شد؛ ارسال تازه انجام نمی‌شود.', 'info'); M.render();
  };
  M.proposeAllocation = function (id) {
    const r = M.request(id); if (!r || r.status !== 'approved') return;
    // synthetic shares: split request capacity across payers by remaining credit
    const cap = r.amountToman;
    const shares = [];
    const payers = ['0021', '0034'];
    const credits = { '0021': 600000000, '0034': 400000000 };
    let left = cap;
    for (const p of payers) {
      if (left <= 0) break;
      const s = Math.min(left, credits[p]);
      shares.push({ payer: p, amountToman: s, remainingToman: credits[p] - s, reason: 'واجد شرایط' });
      left -= s;
    }
    r.proposal = { shares, remaining: left, at: M.now() };
    M.toast('پیشنهاد سهم‌ها محاسبه شد.', 'ok'); M.render();
  };
  M.reserveAllocation = function (id) {
    const s = M.state, r = M.request(id); if (!r || !r.proposal) return;
    const created = [];
    for (const sh of r.proposal.shares) {
      const o = { id: ++s.seq.order, payer: sh.payer, payerChat: M.customer(sh.payer).groups[0], receiver: r.customer, receiverChat: M.customer(r.customer).groups[0], requestId: r.id, due: r.due, allocationToman: sh.amountToman, paidToman: 0, remainingToman: sh.amountToman, instructionStatus: 'queued', created: M.now(), sentAt: null, delivery: 'pending', cancellation: null };
      s.orders.push(o); created.push(o.id);
      M.log('order', o.payerChat, o.id, 'queued');
    }
    r.planId = (r.planId || 0) + 1; r.proposal = null; r.reserved = created;
    if (s.tour.step === 3) { s.tour.orderId = created[created.length - 1]; s.tour.done[3] = true; }
    s.tab = 'orders';
    M.toast('رزرو ثبت شد و ' + M.fa(created.length) + ' دستور در صف قرار گرفت.', 'ok'); M.render();
  };

  /* ---------- orders ---------- */
  M.sendOrder = function (id) {
    const s = M.state, o = M.order(id); if (!o) return;
    if (o.instructionStatus === 'queued' || o.instructionStatus === 'pending') {
      o.instructionStatus = 'sent'; o.delivery = 'sent'; o.sentAt = M.now();
      M.log('order_delivery', o.payerChat, o.id, 'sent');
      M.state.tg[o.payerChat].push({ from: 'ربات (دستور پرداخت)', text: 'دستور ' + M.orderInstruction(o) + ' — ' + M.toman(o.allocationToman) + ' — سررسید ' + M.date(o.due) + ' — بانک/شناسه: ' + (M.request(o.requestId)?.account.identifier || 'IR120170000000123456789012'), at: M.now(), bot: true });
      if (s.tour.step === 4) { s.tour.done[4] = true; }
      M.toast('دستور ' + M.orderInstruction(o) + ' به گروه پرداخت‌کننده ارسال شد.', 'ok');
    }
    M.render();
  };
  M.requestCancel = function (id, reason) {
    const o = M.order(id); if (!o || !reason) { M.toast('دلیل لغو را وارد کنید.', 'warn'); return; }
    o.instructionStatus = 'cancellationPending'; o.cancellation = { reason, at: M.now(), noticeStatus: 'confirmed' };
    M.toast('درخواست لغو ثبت شد؛ اعلان لغو به گروه پرداخت‌کننده رفت.', 'info'); M.render();
  };
  M.confirmCancel = function (id, evidence, checked) {
    const o = M.order(id); if (!o) return;
    if (!evidence || !checked) { M.toast('ارجاع مدرک و تأیید نبود پرداخت لازم است.', 'warn'); return; }
    o.instructionStatus = 'cancelled'; o.remainingToman = 0; o.cancellation = Object.assign({}, o.cancellation, { evidence, releasedAt: M.now() });
    M.log('order', o.payerChat, o.id, 'cancelled');
    M.toast('لغو تأیید و رزرو آزاد شد.', 'ok'); M.render();
  };

  /* ---------- receipts review ---------- */
  M.openReview = function (id) { const s = M.state; s.tab = 'reviews'; s.openReview = id; s.view = 'panel'; M.render(); };
  M.matchReceipt = function (rid, orderId) {
    const r = M.review(rid), o = M.order(Number(orderId)); if (!r || !o) { M.toast('دستور مرتبط را انتخاب کنید.', 'warn'); return; }
    if (o.payer !== r.customer) { M.toast('دستور انتخاب‌شده متعلق به پرداخت‌کنندهٔ همین گروه نیست.', 'warn'); return; }
    const amountToman = r.amountIrr / 10;
    if (amountToman > o.remainingToman) { M.toast('مبلغ فیش از ماندهٔ دستور بیشتر است؛ نیازمند تقسیم یا تطبیق.', 'warn'); return; }
    r.orderId = o.id; r.status = 'matched';
    r.match = { bankStatus: 'successful', collectionStatus: 'verified', paymentId: 'P-' + (1000 + Number(rid.replace(/\D/g, ''))) };
    r.history.push({ at: M.now(), action: 'تطبیق با دستور ' + M.orderInstruction(o) });
    M.toast('فیش با دستور ' + M.orderInstruction(o) + ' تطبیق داده شد.', 'ok'); M.render();
  };
  M.bookPosting = function (rid) {
    const r = M.review(rid); if (!r) return;
    if (!r.orderId) { M.toast('ابتدا فیش را با یک دستور تطبیق دهید.', 'warn'); return; }
    if (r.timing === 'cross_day_hold') { M.toast('این فیش در مرز ۱۸:۰۰ است؛ تا تصمیم پروندهٔ زمانی ثبت مالی انجام نمی‌شود.', 'warn'); return; }
    if (r.posting.state === 'verified') return;
    r.posting.state = 'verified';
    r.posting.refA = 'DOC-A-' + String(40000 + Math.floor(Math.random() * 9999));
    r.posting.refB = 'DOC-B-' + String(40000 + Math.floor(Math.random() * 9999));
    r.posting.at = M.now();
    const o = M.order(r.orderId);
    const amountToman = r.amountIrr / 10;
    o.paidToman += amountToman; o.remainingToman = Math.max(0, o.allocationToman - o.paidToman);
    r.status = 'posted'; r.posting.delivery = { state: 'pending', at: M.now() };
    r.history.push({ at: M.now(), action: 'ثبت دو سند ماک و استعلام دو مرجع' });
    M.log('receipt_review', r.group, r.messageId, 'posted');
    M.toast('دو سند ماک ثبت و هر دو مرجع تأیید شد. اکنون خلاصه را به گروه دریافت‌کننده تحویل دهید.', 'ok'); M.render();
  };
  M.deliverSummary = function (rid) {
    const r = M.review(rid); if (!r || r.posting.state !== 'verified') { M.toast('ابتدا ثبت مالی را انجام دهید.', 'warn'); return; }
    const o = M.order(r.orderId);
    r.posting.delivery = { state: 'sent', at: M.now() };
    r.status = 'delivered';
    if (o.remainingToman === 0) { o.instructionStatus = 'confirmed'; o.confirmedAt = M.now(); }
    M.log('receipt_delivery', o.receiverChat, r.messageId, 'sent');
    const summary = 'خلاصهٔ تحویل — دستور ' + M.orderInstruction(o) + ' · مبلغ ' + M.toman(r.amountIrr / 10) + ' · زمان تهران ' + M.dt(M.now()) + ' · وضعیت: تأیید شد · بانک ' + r.bank + ' · پیگیری ' + r.tracking;
    M.state.tg[o.receiverChat].push({ from: 'ربات (خلاصهٔ تحویل)', text: summary, at: M.now(), bot: true });
    if (M.state.tour.step === 6) { M.state.tour.done[6] = true; }
    M.toast('خلاصهٔ تحویل مجاز (بدون اصل فیش) به گروه دریافت‌کننده ارسال شد.', 'ok'); M.render();
  };

  /* ---------- settlement day ---------- */
  M.closeDay = function (f) {
    const s = M.state; if (!f.day || !f.evidence) { M.toast('روز تسویه و دلیل بستن لازم است.', 'warn'); return; }
    const outstanding = s.orders.filter(o => o.remainingToman > 0 && o.instructionStatus !== 'cancelled').map(o => ({ orderId: o.id, outstandingIrr: o.remainingToman * 10 }));
    s.closedDays.unshift({ day: f.day, closedAt: M.now(), evidence: f.evidence, outstanding });
    M.log('settle', null, 0, 'closed');
    M.toast('بستن روز ' + f.day + ' ثبت شد.', 'ok'); M.render();
  };
  M.caseAction = function (cid, action, f) {
    const s = M.state, c = s.cases.find(x => x.id === cid); if (!c) return;
    if (action === 'assign') {
      if (!f.target || !f.reason) { M.toast('مسئول و دلیل واگذاری لازم است.', 'warn'); return; }
      c.owner = f.target; c.status = 'claimed'; c.history.push({ at: M.now(), text: 'واگذاری به ' + f.target + ' — ' + f.reason });
    } else if (action === 'decide') {
      if (!f.reason || !f.outcome) { M.toast('نوع تصمیم و دلیل لازم است.', 'warn'); return; }
      c.disposition = { value: f.outcome, reason: f.reason }; c.status = 'decided';
      c.history.push({ at: M.now(), text: (f.outcome === 'credit' ? 'پیشنهاد اعتبار: ' : 'ثبت تعیین تکلیف: ') + f.reason });
    } else if (action === 'request_evidence') {
      if (!f.reason) { M.toast('شرح مدرک درخواستی لازم است.', 'warn'); return; }
      c.status = 'awaitingEvidence'; c.history.push({ at: M.now(), text: 'درخواست مدرک — ' + f.reason });
    } else if (action === 'close') {
      if (!f.proof || !f.finalReference || !f.reason) { M.toast('مدرک اقدام، مرجع نهایی و دلیل بستن لازم است.', 'warn'); return; }
      c.status = 'closed'; c.finalReference = f.finalReference; c.history.push({ at: M.now(), text: 'بستن پرونده — ' + f.reason + ' · مرجع ' + f.finalReference });
      if (c.reason === 'BoundaryPending') {
        const r = s.reviews.find(x => x.messageId === c.messageId);
        if (r) { r.timing = 'before_cutoff'; r.status = 'open'; }
      }
    }
    M.toast('گردش پرونده ثبت شد.', 'ok'); M.render();
  };

  /* ---------- groups & members ---------- */
  M.assignMemberRole = function (chatId, uid, role) {
    const g = M.group(chatId), m = g && g.members.find(x => x.uid === uid); if (!m) return;
    if (role === '' || role == null) {
      if (!m.role) return;
      M.askApproval({ title: 'لغو نقش گروه', subject: m.name + ' · ' + m.uid + ' · ' + g.title, lines: ['نقش فعلی: ' + M.STAFF_ROLE[m.role]], onConfirm: () => { m.role = null; M.log('group_member', chatId, 0, 'role-removed'); M.toast('نقش ' + m.name + ' لغو شد.', 'ok'); } });
      return;
    }
    const r = Number(role);
    if (![1, 2].includes(r)) { M.toast('از فهرست اعضا فقط نقش اپراتور یا حسابدار قابل تعیین است.', 'warn'); return; }
    M.askApproval({ title: 'تعیین نقش گروه', subject: m.name + ' · ' + m.uid + ' · ' + g.title, lines: ['نقش جدید: ' + M.STAFF_ROLE[r], 'مشاهده ≠ مجوز: این اقدام صریح مالک است و از طریق تأیید مستقل انجام می‌شود.'], onConfirm: () => { m.role = r; M.log('group_member', chatId, 0, 'role-' + r); M.toast('نقش «' + M.STAFF_ROLE[r] + '» برای ' + m.name + ' ثبت شد.', 'ok'); } });
  };
  M.toggleSender = function (chatId, uid) {
    const g = M.group(chatId), m = g && g.members.find(x => x.uid === uid); if (!m) return;
    if (m.role) { M.toast('کارکنان و اعضای دارای نقش نمی‌توانند فرستندهٔ مشتری شوند.', 'warn'); return; }
    M.askApproval({ title: m.sender ? 'لغو دسترسی فرستندهٔ مشتری' : 'اعطای دسترسی فرستندهٔ مشتری', subject: m.name + ' · ' + m.uid + ' · ' + g.title, lines: ['این دسترسی فقط به نسخهٔ فعلی اتصال همین گروه محدود است.'], onConfirm: () => { m.sender = !m.sender; M.log('group_member', chatId, 0, m.sender ? 'sender-granted' : 'sender-revoked'); M.toast(m.sender ? 'دسترسی فرستندهٔ مشتری برای ' + m.name + ' فعال شد.' : 'دسترسی فرستندهٔ مشتری لغو شد.', 'ok'); } });
  };
  M.registerRep = function (chatId, uid) {
    const s = M.state, g = M.group(chatId), m = g && g.members.find(x => x.uid === uid); if (!m) return;
    const cust = M.customer(g.customer);
    cust.reps = cust.reps || [];
    const rep = { id: ++s.seq.rep, fullName: m.name, mobile: '', telegramUserId: m.uid, groups: [chatId], status: 'PENDING', created: M.now() };
    cust.reps.push(rep); m.rep = 'PENDING';
    M.log('customer', chatId, 0, 'rep-pending');
    M.toast(m.name + ' به‌عنوان نمایندهٔ «' + cust.displayName + '» در وضعیت «در انتظار دسترسی» ثبت شد.', 'ok'); M.render();
  };
  M.grantRep = function (customerId, repId) {
    const cust = M.state.customers.find(c => c.id === customerId); const rep = cust && (cust.reps || []).find(r => r.id === repId); if (!rep) return;
    M.askApproval({ title: rep.status === 'PENDING' ? 'اعطای دسترسی نماینده' : 'لغو دسترسی نماینده', subject: rep.fullName + ' · ' + cust.displayName, lines: ['گروه‌ها: ' + rep.groups.map(M.groupTitle).join('، ')], onConfirm: () => { rep.status = rep.status === 'PENDING' ? 'GRANTED' : 'REVOKED'; const g = M.group(rep.groups[0]); if (g) { const m = g.members.find(x => x.uid === rep.telegramUserId); if (m) m.rep = rep.status; } M.toast(rep.status === 'GRANTED' ? 'دسترسی نماینده تأیید شد.' : 'دسترسی نماینده لغو شد.', 'ok'); } });
  };
  M.startLink = function (customerId, chatId) {
    if (!chatId || !/^-\d+$/.test(chatId.trim())) { M.toast('شناسهٔ گروه باید منفی و عددی باشد (مثل ‎-1002101).', 'warn'); return; }
    const code = 'BIND-' + M.code4();
    M.state.linkFlow = { customerId, chatId: chatId.trim(), code, expires: Date.now() + 300000 };
    M.render();
  };
  M.simulateBind = function () {
    const s = M.state, f = s.linkFlow; if (!f) return;
    const cust = s.customers.find(c => c.id === f.customerId);
    if (s.groups.some(g => g.id === f.chatId && !g.revokedAt)) { M.toast('این گروه قبلاً متصل است.', 'warn'); return; }
    s.groups.push({ id: f.chatId, title: 'گروه متصل ' + cust.displayName, customer: cust.code, version: 1, validFrom: M.now(), revokedAt: null, members: [] });
    if (!cust.groups.includes(f.chatId)) cust.groups.push(f.chatId);
    s.tg[f.chatId] = s.tg[f.chatId] || [];
    s.tg['owner'] = s.tg['owner'] || [];
    s.tg.owner.push({ from: 'مالک', text: '/bind ' + f.code, at: M.now(), command: true });
    s.tg.owner.push({ from: 'ربات', text: 'گروه «' + cust.displayName + '» به مشتری ' + cust.code + ' متصل شد ✓', at: M.now(), bot: true });
    M.log('group_link', f.chatId, 0, 'linked');
    s.linkFlow = null;
    M.toast('گروه ' + f.chatId + ' به ' + cust.displayName + ' متصل شد.', 'ok'); M.render();
  };
  M.startDiscovery = function (customerId) {
    M.state.discovery = { customerId, id: 'd' + M.code4(), challenge: 'DISC-' + M.code4(), state: 'waiting', startedAt: M.now() };
    M.render();
  };
  M.simulateDiscover = function () {
    const s = M.state, d = s.discovery; if (!d) return;
    const cust = s.customers.find(c => c.id === d.customerId);
    d.state = 'observed'; d.title = 'گروه جدید ' + cust.displayName; d.maskedChatId = '‎-100•••' + M.code4(); d.fullChatId = '-100' + M.code4(); d.observedAt = M.now();
    M.render();
  };
  M.confirmDiscovery = function () {
    const s = M.state, d = s.discovery; if (!d || d.state !== 'observed') return;
    const cust = s.customers.find(c => c.id === d.customerId);
    const id = d.fullChatId;
    if (s.groups.some(g => g.id === id && !g.revokedAt)) { M.toast('این گروه قبلاً متصل است.', 'warn'); return; }
    s.groups.push({ id, title: d.title, customer: cust.code, version: 1, validFrom: M.now(), revokedAt: null, members: [] });
    if (!cust.groups.includes(id)) cust.groups.push(id);
    s.tg[id] = [];
    M.log('group_link', id, 0, 'linked');
    s.discovery = null;
    M.toast('گروه مشاهده‌شده تأیید و متصل شد.', 'ok'); M.render();
  };
  M.revokeBinding = function (customerId, chatId) {
    const cust = M.state.customers.find(c => c.id === customerId); const g = M.group(chatId); if (!cust || !g) return;
    M.askApproval({ title: 'لغو اتصال گروه', subject: g.title + ' · ' + g.id, lines: ['دسترسی‌های متصل به این اتصال بسته می‌شود؛ سوابق باقی می‌ماند.'], onConfirm: () => { g.revokedAt = M.now(); cust.groups = cust.groups.filter(x => x !== chatId); M.log('group_link', chatId, 0, 'revoked'); M.toast('اتصال گروه لغو شد.', 'ok'); } });
  };

  /* ---------- customers ---------- */
  M.saveCustomer = function (f) {
    const s = M.state;
    if (!f.code || !f.name) { M.toast('کد کیمیا و نام مشتری لازم است.', 'warn'); return; }
    if (s.customers.some(c => c.code === f.code)) { M.toast('این کد کیمیا قبلاً ثبت شده است.', 'warn'); return; }
    const c = { id: 'c' + f.code, code: f.code, type: f.type || 'Individual', name: f.name, firstName: f.firstName || '', lastName: f.lastName || '', organizationName: f.organizationName || '', displayName: f.displayName || f.name, mobile: f.mobile || '', telegramUserId: f.telegramUserId || '', telegramUsername: f.telegramUsername || '', status: 'ACTIVE', kimiaVerification: 'unavailable', groups: [], created: M.now() };
    s.customers.push(c); M.log('customer', null, 0, 'created');
    s.customerForm = null; s.openCustomer = c.id; s.tab = 'customers'; s.openCustomerTab = 0;
    M.toast('پروفایل مشتری «' + c.displayName + '» ثبت شد.', 'ok'); M.render();
  };
  M.changeCustomerStatus = function (id, f) {
    const c = M.state.customers.find(x => x.id === id); if (!c) return;
    if (!f.reason) { M.toast('دلیل تغییر وضعیت (مسدودی یا رفع مسدودی) لازم است.', 'warn'); return; }
    if (f.status === c.status) { M.toast('وضعیت جدید با وضعیت فعلی یکسان است.', 'warn'); return; }
    M.askApproval({ title: 'تغییر وضعیت مشتری', subject: c.displayName + ' · ' + c.code, lines: ['از ' + M.custStatus[c.status] + ' به ' + M.custStatus[f.status], 'دلیل: ' + f.reason, 'سوابق و رزروهای مالی حذف یا آزاد نمی‌شوند.'], onConfirm: () => { c.status = f.status; M.log('customer', null, 0, 'status-' + f.status); M.toast('وضعیت مشتری به «' + M.custStatus[f.status] + '» تغییر کرد.', 'ok'); } });
  };
  M.customerBalance = null;

  /* ---------- manager policy ---------- */
  M.previewPolicy = function (text) {
    const d = M.digits(text || '').trim();
    const m = d.match(/^(\S+)\s+(\d{2,6})\s+(\d{4}-\d{2}-\d{2})\s+(\S+)\s+(\S+)/);
    if (!m) { M.toast('ساختار فرمان معتبر نیست. نمونه: توقف‌تخصیص 0012 2027-01-15 2027-01-15T10:00+03:30 2027-01-15T18:00+03:30', 'warn'); return; }
    const action = m[1].replace(/‌/g, '-');
    const known = { 'توقف-تخصیص': 'توقف تخصیص', 'توقف-ثبت': 'توقف ثبت', 'انحصار': 'پرداخت‌کنندهٔ انحصاری', 'اولویت': 'اولویت', 'حد': 'حد صریح', 'تمدید': 'تمدید', 'توقف-اضطراری': 'توقف اضطراری', 'رفع-توقف': 'رفع توقف اضطراری' };
    if (!known[action]) { M.toast('نوع فرمان شناخته نشد: ' + action, 'warn'); return; }
    M.state.policyPreview = { action: known[action], scope: { customer: m[2], due: m[3] }, effectiveFrom: m[4], expiresAt: m[5], confirmBefore: new Date(Date.now() + 120000).toISOString(), baseVersion: M.state.policies.length, requestCount: M.state.requests.filter(r => r.status === 'approved').length, pendingOrderCount: M.state.orders.filter(o => ['queued', 'pending'].includes(o.instructionStatus)).length, raw: text };
    M.render();
  };
  M.confirmPolicy = function () {
    const p = M.state.policyPreview; if (!p) return;
    M.askApproval({ title: 'ثبت سیاست مدیر', subject: p.action + ' · مشتری ' + p.scope.customer + ' · سررسید ' + p.scope.due, lines: ['اثر از ' + M.dt(p.effectiveFrom) + ' · انقضا ' + M.dt(p.expiresAt), 'نسخهٔ پایه ' + M.fa(p.baseVersion)], onConfirm: () => { const v = ++M.state.seq.policy; M.state.policies.unshift({ version: v, action: p.action, customer: p.scope.customer, due: p.scope.due, from: p.effectiveFrom, to: p.expiresAt, active: true, recordedAt: M.now(), recordedBy: M.ROLES[M.state.role] }); M.state.policyPreview = null; M.log('policy', null, 0, 'v' + v); M.toast('نسخهٔ سیاست ' + M.fa(v) + ' ثبت شد.', 'ok'); } });
  };

  /* ---------- customer app ---------- */
  M.custApp = { loggedIn: false, customer: '0012', openOrder: null, message: null, balance: null, instruction: '' };
  M.custLogin = function () { M.custApp.loggedIn = true; M.state.view = 'customer'; M.render(); };
  M.custLogout = function () { M.custApp.loggedIn = false; M.state.view = 'panel'; M.render(); };
  M.custOrders = function () {
    const code = M.custApp.customer;
    return M.state.orders.filter(o => o.instructionStatus !== 'cancelled' && (o.receiver === code || o.payer === code));
  };
  M.custCopyInstruction = function (id) {
    const o = M.order(id); if (!o) return;
    const text = 'دستور پرداخت ' + M.orderInstruction(o) + ' | مبلغ ' + M.toman(o.allocationToman) + ' | سررسید ' + M.date(o.due) + ' | ' + (o.payer === o.receiver ? '' : (o.payer === M.custApp.customer ? 'پرداخت‌کننده: ' + M.customerName(o.payer) : 'دریافت‌کننده: ' + M.customerName(o.receiver)));
    M.custApp.instruction = text;
    const ta = document.createElement('textarea'); ta.value = text; document.body.appendChild(ta); ta.select();
    try { document.execCommand('copy'); M.toast('متن دستور کپی شد.', 'ok'); } catch (e) { M.toast('متن دستور آماده است؛ از کادر زیر کپی کنید.', 'info'); }
    ta.remove(); M.render();
  };
  M.custSendReceipt = function (id) {
    const s = M.state, o = M.order(id); if (!o) return;
    const isPayer = o.payer === M.custApp.customer;
    if (!isPayer) { M.toast('ارسال فیش فقط برای دستور پرداخت‌کننده است.', 'warn'); return; }
    const amountIrr = o.remainingToman * 10, tracking = String(100000 + Math.floor(Math.random() * 899999));
    const text = 'فیش واریز بابت دستور ' + M.orderInstruction(o) + ' — ' + M.toman(o.remainingToman);
    const msg = addMessageObj({ customer: o.payer, group: o.payerChat, kind: 'photo', sender: M.customerName(o.payer), text, intent: 'receipt', status: 'received', hint: 'فیش واریز — در صف بررسی', channel: 'app' });
    s.tg[o.payerChat].push({ from: M.customerName(o.payer), text, at: msg.at, photo: true });
    const rid = 'r' + (++s.seq.review);
    s.reviews.push({ id: rid, messageId: msg.id, customer: o.payer, group: o.payerChat, bank: 'بانک ملت', amountIrr, tracking, depositor: M.customerName(o.payer), day: '2027-01-14', time: '13:20', readability: 'readable', timing: 'before_cutoff', status: 'open', owner: null, orderId: null, match: null, posting: { state: 'ready', refA: null, refB: null, delivery: null }, history: [], channel: 'app' });
    M.custApp.message = 'فیش برای بررسی ثبت شد.';
    M.toast('فیش در صف بررسی اپراتور قرار گرفت.', 'ok'); M.render();
  };
  M.custAction = function (id, kind, note) {
    const o = M.order(id); if (!o) return;
    M.state.custApp.lastAction = { kind, note, at: M.now() };
    M.log('message', o.payerChat, 0, kind);
    M.toast('اظهار شما برای بررسی ثبت شد.', 'ok'); M.render();
  };
  M.custBalance = function (due) {
    M.custApp.balance = { due, source: 'ماک کیمیا · snapshot روز ۱۴۰۵/۱۰/۲۴', cashIrr: 8500000000, availableIrr: 6200000000, reservedIrr: 2300000000, receivableIrr: null, payableIrr: null, pendingIrr: 16000000000, asOf: M.now(), status: 'fresh' };
    M.render();
  };
  M.custCreateRequest = function (f) {
    const s = M.state;
    const amount = Number(M.digits(f.amount || ''));
    if (!amount || !f.identifier || !f.owner || !f.due) { M.toast('شناسه حساب، صاحب حساب، مبلغ و سررسید لازم است.', 'warn'); return; }
    const tomanAmt = f.unit === 'irr' ? Math.round(amount / 10) : amount;
    const req = { id: ++s.seq.request, customer: M.custApp.customer, messageId: null, amountToman: tomanAmt, due: f.due, status: 'draft', created: M.now(), channel: 'اپ موبایل', limits: { split: !!f.split, minimumToman: null, maximumToman: null, count: null, method: f.method || null }, account: { kind: f.kind || 'iban', identifier: f.identifier, owner: f.actualOwner || M.customerName(M.custApp.customer), bank: f.bank || '', bankDocument: f.bank || '', complete: /^IR\d{24}$/i.test(f.identifier) || /^\d{16}$/.test(f.identifier), ownerSource: 'ثبت مشتری در اپ', identifierSource: 'ثبت مشتری در اپ' }, verified: null, planId: null };
    s.requests.push(req);
    M.log('customer', null, 0, 'app-request');
    M.toast('درخواست دریافت در پنل اپراتور ثبت شد.', 'ok'); M.render();
  };

  /* ---------- guided tour ---------- */
  M.tourSteps = [
    { title: 'اتصال گروه و مشاهدهٔ اعضا', goLabel: 'باز کردن اتصال گروه‌ها', text: 'در «اتصال گروه‌ها» اعضای مشاهده‌شدهٔ گروه را ببینید. تعیین نقش فقط از میان اپراتور و حسابدار و با تأیید مستقل انجام می‌شود. خروج عضو فقط علامت‌گذاری می‌شود.', tab: 'groups' },
    { title: 'پیام مشتری در صف پیام‌ها', goLabel: 'شبیه‌سازی پیام معرفی حساب', text: 'در شبیه‌ساز تلگرام (گوشهٔ صفحه) پیام معرفی حساب را از گروه فروشندگان بفرستید تا در صف پیام‌ها ظاهر شود.', tab: 'inbox', action: 'sim-account', actionLabel: 'شبیه‌سازی پیام معرفی حساب', done: s => !!s.tour.done[1] },
    { title: 'بررسی پیام و ساخت درخواست حساب', goLabel: 'باز کردن پیام تازه', text: 'پیام تازه را باز کنید، از «مقادیر پیشنهادی» کمک بگیرید و پیش‌نویس درخواست حساب را ثبت کنید.', tab: 'inbox', action: 'tour-open-msg', actionLabel: 'باز کردن پیام تازه', done: s => !!s.tour.done[2] },
    { title: 'تأیید مستقل حساب و رزرو سهم‌ها', goLabel: 'باز کردن درخواست‌های حساب', text: 'درخواست پیش‌نویس را با تأیید مستقل مالک (فرمان خصوصی ربات) به «تأیید حساب» ببرید، سپس سهم‌ها را پیشنهاد و رزرو کنید تا دستورها در صف قرار گیرند.', tab: 'requests', done: s => !!s.tour.done[3] },
    { title: 'ارسال دستور به گروه پرداخت‌کننده', goLabel: 'باز کردن دستورهای پرداخت', text: 'در «دستورهای پرداخت» دستور در صف را برای گروه پرداخت‌کننده ارسال کنید.', tab: 'orders', done: s => !!s.tour.done[4] },
    { title: 'ارسال فیش واریز از سوی پرداخت‌کننده', goLabel: 'شبیه‌سازی فیش واریز', text: 'در شبیه‌ساز تلگرام از گروه خریداران عمده «ارسال فیش واریز» را بزنید تا فیش در صف بررسی قرار گیرد.', tab: 'inbox', action: 'sim-receipt', actionLabel: 'شبیه‌سازی فیش واریز', done: s => !!s.tour.done[5] },
    { title: 'بررسی فیش، دو سند ماک و تحویل خلاصه', goLabel: 'باز کردن صف بررسی فیش', text: 'فیش را باز کنید، با دستور تطبیق دهید، دو سند ماک را ثبت و استعلام کنید، سپس خلاصهٔ مجاز را به گروه دریافت‌کننده تحویل دهید.', tab: 'reviews', done: s => !!s.tour.done[6] },
    { title: 'نتیجه در داشبورد مدیر', goLabel: 'باز کردن داشبورد تسویه', text: 'داشبورد تسویه اکنون گردش تأییدشده و درصد تکمیل را با داده‌های تازه نشان می‌دهد.', tab: 'dashboard', done: () => false }
  ];
  M.tourGo = function () {
    const t = M.state.tour, step = M.tourSteps[t.step]; if (!step) return;
    if (step.action === 'sim-account') { M.state.sim.open = true; M.state.sim.chat = '-1002101'; M.simSend('account'); return; }
    if (step.action === 'sim-receipt') { M.state.sim.open = true; M.state.sim.chat = '-1002044'; M.simSend('receipt'); return; }
    if (step.action === 'tour-open-msg') { M.state.tab = 'inbox'; M.state.selected = M.state.tour.accountMsgId || M.state.messages[M.state.messages.length - 1].id; M.render(); return; }
    M.go(step.tab);
  };
  M.tourNext = function () { const t = M.state.tour; if (t.step < M.tourSteps.length - 1) { t.step++; M.render(); } };
  M.tourPrev = function () { const t = M.state.tour; if (t.step > 0) { t.step--; M.render(); } };
  M.tourClose = function () { M.state.tour.open = false; M.render(); };
  M.tourOpen = function () { M.state.tour.open = true; M.render(); };

})();
