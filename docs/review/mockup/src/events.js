/* GoldSettle mockup — event delegation and boot. */
(function () {
  'use strict';
  const M = window.M, S = () => M.state;
  let lastTab = null;

  const formObj = form => {
    const o = {};
    for (const [k, v] of new FormData(form).entries()) o[k] = v;
    o._split = form.querySelector('[name="split"]') ? form.querySelector('[name="split"]').checked : false;
    o._verified = form.querySelector('[name="verified"]') ? form.querySelector('[name="verified"]').checked : false;
    o._groups = form.querySelector('[name="groups"]') ? new FormData(form).getAll('groups') : [];
    return o;
  };

  function copyText(text, btn) {
    const done = ok => M.toast(ok ? 'در حافظه کپی شد.' : 'کپی خودکار ممکن نیست؛ متن را دستی انتخاب و کپی کنید.', ok ? 'ok' : 'info');
    if (navigator.clipboard && navigator.clipboard.writeText) {
      navigator.clipboard.writeText(text).then(() => done(true), () => fallback());
    } else fallback();
    function fallback() {
      const ta = document.createElement('textarea'); ta.value = text; ta.style.position = 'fixed'; ta.style.opacity = '0';
      document.body.appendChild(ta); ta.select();
      let ok = false; try { ok = document.execCommand('copy'); } catch (err) { ok = false; }
      ta.remove(); done(ok);
    }
  }

  function afterRender() {
    const s = S();
    document.documentElement.setAttribute('data-theme', s.theme === 'dark' ? 'dark' : 'light');
    if (s._focus) {
      const el = document.querySelector(s._focus);
      s._focus = null;
      if (el) { el.focus(); if (el.setSelectionRange && typeof el.value === 'string') { try { el.setSelectionRange(el.value.length, el.value.length); } catch (err) { /* noop */ } } }
    }
    if (s.tab !== lastTab) { lastTab = s.tab; const pg = document.getElementById('page'); if (pg) window.scrollTo({ top: 0, behavior: 'instant' }); }
  }

  M.render = function () {
    const s = S(), root = document.getElementById('root');
    // Keep open/closed state of every <details> across the full re-render.
    const openDetails = Array.prototype.map.call(root.querySelectorAll('details'), d => d.open);
    let html;
    if (s.view === 'customer') html = M.customerApp();
    else if (!s.loggedIn) html = M.login();
    else html = M.shell();
    root.innerHTML = html + M.approvalModal() + M.simulator() + (s.view === 'panel' ? M.tour() : '') + M.toastView();
    const nowOpen = root.querySelectorAll('details');
    if (nowOpen.length === openDetails.length) Array.prototype.forEach.call(nowOpen, (d, i) => { d.open = openDetails[i]; });
    afterRender();
  };

  function action(act, el) {
    const s = S(), d = el.dataset;
    const id = d.id, num = id != null ? Number(id) : null;
    switch (act) {
      case 'pick-role': s.loginRole = d.role; break;
      case 'go': s.navOpen = false; M.go(d.tab, d.tab !== 'customers' ? { openCustomer: null, customerForm: null } : {}, d.tab !== 'inbox' ? { selected: null } : {}); return;
      case 'nav-toggle': s.navCollapsed = !s.navCollapsed; break;
      case 'nav-open': s.navOpen = true; break;
      case 'nav-close': s.navOpen = false; break;
      case 'logout': s.loggedIn = false; s.view = 'panel'; s.sim.open = false; s.selected = null; s.openCustomer = null; s.customerForm = null; s.openReview = null; s.tab = 'home'; break;
      case 'back-panel': s.view = 'panel'; break;
      case 'cust-login-page': s.view = 'customer'; break;
      case 'reset': {
        const theme = s.theme, navCollapsed = s.navCollapsed; Object.assign(M.state, M.seed()); M.state.theme = theme; M.state.navCollapsed = navCollapsed; M.state.loggedIn = true; M.toast('نمایش از ابتدا شروع شد.', 'info'); return;
      }
      case 'toggle-theme': s.theme = s.theme === 'dark' ? 'light' : 'dark'; break;
      case 'sim-open': s.sim.open = true; if (s.sim.chat && !s.tg[s.sim.chat]) s.sim.chat = 'owner'; break;
      case 'sim-close': s.sim.open = false; break;
      case 'sim-chat': s.sim.chat = d.chat; break;
      case 'sim-send': M.simSend(d.kind); return;
      case 'sim-account': M.simOpen('-1002101'); M.simSend('account'); return;
      case 'sim-approve': M.simulateApproval(); return;
      case 'approve-confirm': M.confirmApproval(); return;
      case 'approve-cancel': M.cancelApproval(); return;
      case 'open-msg': s.tab = 'inbox'; s.selected = num; break;
      case 'close-msg': s.selected = null; break;
      case 'reanalyse': M.reanalyse(num); return;
      case 'ignore-msg': M.ignoreMessage(num); return;
      case 'open-review': s.tab = 'reviews'; s.openReview = id; break;
      case 'open-request': s.tab = 'requests'; break;
      case 'approve-request': M.approveRequest(num); return;
      case 'propose': M.proposeAllocation(num); return;
      case 'reserve': M.reserveAllocation(num); return;
      case 'send-order': M.sendOrder(num); return;
      case 'book': M.bookPosting(id); return;
      case 'deliver': M.deliverSummary(id); return;
      case 'confirm-policy': M.confirmPolicy(); return;
      case 'dash-metric': s.dashMetric = d.metric; break;
      case 'close-metric': s.dashMetric = null; break;
      case 'show-all': s.showAll = el.checked; break;
      case 'set-role': {
        const sel = el.closest('tr').querySelector('[data-role-select]');
        M.assignMemberRole(d.chat, d.uid, sel ? sel.value : ''); return;
      }
      case 'toggle-sender': M.toggleSender(d.chat, d.uid); return;
      case 'register-rep': M.registerRep(d.chat, d.uid); return;
      case 'flag-check': {
        const g = M.group(d.chat), m = g && g.members.find(x => x.uid === d.uid);
        M.toast(m ? m.name + ' از گروه خارج شده است؛ فقط علامت‌گذاری شده و اپراتور مطلع است. لغو دسترسی با تصمیم صریح مالک در همین ردیف انجام می‌شود.' : '', 'info'); return;
      }
      case 'simulate-bind': M.simulateBind(); return;
      case 'simulate-discover': M.simulateDiscover(); return;
      case 'confirm-discovery': M.confirmDiscovery(); return;
      case 'revoke-binding': M.revokeBinding(d.cust, d.chat); return;
      case 'start-discovery-customer': M.startDiscovery(num); return;
      case 'grant-rep': M.grantRep(d.cust, num); return;
      case 'copy': copyText(d.text || '', el); return;
      case 'customer-form-open': s.customerForm = {}; s.openCustomer = null; break;
      case 'customer-form-close': s.customerForm = null; break;
      case 'open-customer': s.openCustomer = id; s.openCustomerTab = 0; s.customerForm = null; break;
      case 'open-customer-tab': s.openCustomer = id; s.openCustomerTab = Number(d.tab || 0); s.customerForm = null; break;
      case 'customer-back': s.openCustomer = null; s.openCustomerTab = 0; break;
      case 'customer-tab': s.openCustomerTab = Number(d.tab); break;
      case 'cust-open': M.custApp.openOrder = num; break;
      case 'cust-copy': M.custCopyInstruction(num); return;
      case 'cust-receipt': M.custSendReceipt(num); return;
      case 'tour-go': M.tourGo(); return;
      case 'tour-next': M.tourNext(); return;
      case 'tour-prev': M.tourPrev(); return;
      case 'tour-close': M.tourClose(); return;
      default: break;
    }
    M.render();
  }

  function submit(form) {
    const s = S(), f = formObj(form), kind = form.dataset.form, id = form.dataset.id;
    const num = id != null ? Number(id) : null;
    switch (kind) {
      case 'login': s.loggedIn = true; s.role = s.loginRole; s.tab = M.navFor(s.role)[0][0]; break;
      case 'create-request': M.createRequest(num, { amount: f.amount, due: f.due, minimum: f.minimum, maximum: f.maximum, count: f.count, method: f.method, kind: f.kind, destination: f.destination, owner: f.owner, source: f.source, split: f._split }); return;
      case 'manual-intake': {
        const g = M.group(f.group);
        M.addMessageObj({ customer: g.customer, group: g.id, kind: 'text', mode: 'manual', sender: 'ورود دستی', text: f.text || 'مدرک دستی', intent: 'unclear', status: 'review', hint: 'ورود دستی — منبع ' + f.source, source: f.source, sentAt: f.sentAt });
        M.state.tab = 'inbox'; M.toast('مدرک دستی برای بررسی ثبت شد.', 'ok'); break;
      }
      case 'question': M.askQuestion(num, f.question || ''); return;
      case 'increase': M.addIncrease(num, f); return;
      case 'change-account': M.changeAccount(num, f); return;
      case 'freeze': M.freezeRequest(num, f.reason || ''); return;
      case 'cancel-order': M.requestCancel(num, f.reason || ''); return;
      case 'confirm-cancel': M.confirmCancel(num, f.evidence || '', f._verified); return;
      case 'match': M.matchReceipt(id, f.orderId); return;
      case 'close-day': M.closeDay(f); return;
      case 'case': M.caseAction(id, form.dataset.caseAct, f); return;
      case 'start-link': {
        const c = s.customers.find(x => x.id === f.customer); M.startLink(c.id, f.chatId); return;
      }
      case 'start-link-customer': M.startLink(id, f.chatId); return;
      case 'start-discovery': { const c = s.customers.find(x => x.id === f.customer); M.startDiscovery(c.id); }
        M.toast('فرمان شناسایی آماده شد؛ آن را در گروه مقصد بفرستید.', 'info'); return;
      case 'create-customer': M.saveCustomer(f); return;
      case 'customer-status': M.changeCustomerStatus(id, f); return;
      case 'register-rep': {
        const cust = s.customers.find(c => c.id === id); if (!cust) return;
        if (!f.telegramUserId) { M.toast('از اعضای مشاهده‌شدهٔ گروه‌های متصل یک نفر را انتخاب کنید.', 'warn'); return; }
        const g = M.group(f._groups[0] || cust.groups[0]);
        const m = g && g.members.find(x => x.uid === f.telegramUserId);
        cust.reps = cust.reps || [];
        cust.reps.push({ id: ++s.seq.rep, fullName: f.fullName || (m ? m.name : ''), mobile: f.mobile, telegramUserId: f.telegramUserId, groups: f._groups.length ? f._groups : [g.id], status: 'PENDING', created: M.now() });
        if (m) m.rep = 'PENDING';
        M.log('customer', g ? g.id : null, 0, 'rep-pending');
        M.toast('نماینده در وضعیت «در انتظار دسترسی» ثبت شد؛ اعطای دسترسی تأیید مستقل لازم دارد.', 'ok'); break;
      }
      case 'customer-balance': {
        s.balance = { code: s.customers.find(c => c.id === s.openCustomer).code, due: f.due, source: 'ماک کیمیا · snapshot روز ۱۴۰۵/۱۰/۲۴', status: 'fresh', cashIrr: 8500000000, reservedIrr: 2300000000, availableIrr: 6200000000, receivableIrr: null, payableIrr: null, pendingIrr: 16000000000, verifiedIrr: 3000000000, correctedIrr: null, extraIrr: null, asOf: M.now(), localAmountsSource: 'مبالغ محلی فقط از ردیف‌های ثبت‌شده ساخته می‌شوند؛ ماندهٔ قطعی کیمیا نیست.' };
        M.toast('مانده از ماک کیمیا خوانده شد.', 'ok'); break;
      }
      case 'policy': M.previewPolicy(f.text || ''); return;
      case 'cust-login': M.custApp.customer = f.customer || '0012'; M.custLogin(); return;
      case 'cust-action': M.custAction(num, f.kind, f.note); return;
      case 'cust-balance': M.custBalance(f.due); return;
      case 'cust-request': M.custCreateRequest(f); return;
      case 'sim-text': M.simText(f.text || ''); return;
      default: break;
    }
    M.render();
  }

  document.addEventListener('click', event => {
    const el = event.target.closest('[data-act]');
    if (!el) return;
    if (el.tagName === 'INPUT') return;
    if (el.closest('summary') && el.tagName !== 'BUTTON') return;
    event.preventDefault();
    action(el.dataset.act, el);
  });

  document.addEventListener('change', event => {
    const el = event.target;
    if (el.matches('input[data-act="show-all"]')) { S().showAll = el.checked; M.render(); }
  });

  document.addEventListener('input', event => {
    const el = event.target;
    if (el.matches('[data-filter]')) {
      S().customerQuery = el.value;
      S()._focus = '[data-filter="' + el.dataset.filter + '"]';
      M.render();
    }
  });

  document.addEventListener('submit', event => {
    const form = event.target.closest('form[data-form]');
    if (!form) return;
    event.preventDefault();
    submit(form);
  });

  document.addEventListener('keydown', event => {
    if (event.key === 'Escape') {
      const s = S();
      if (s.approval) { M.cancelApproval(); }
      else if (s.navOpen) { s.navOpen = false; M.render(); }
      else if (s.selected != null) { s.selected = null; M.render(); }
    }
  });

  M.boot = function () {
    M.seed = M.seed || null;
    M.state = M.state;
    M.render();
  };
})();
