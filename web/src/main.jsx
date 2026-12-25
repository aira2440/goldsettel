import CustomerApp from './CustomerApp.jsx';
import React, { useEffect, useRef, useState } from 'react';
import { createRoot } from 'react-dom/client';
import './style.css';
import Customers from './Customers.jsx';
import ManagerDashboard from './ManagerDashboard.jsx';
import { PersianDateInput, PersianDateTimeInput } from './PersianDateInput.jsx';
import {
  formatPersianDate, parseDateInput, parseDateTimeWithOffset, toPersianDigits
} from './persianDate.js';

async function panelRequest(path,body,headers) {
  const send=id=>fetch('/api/'+path,{method:body===undefined?'GET':'POST',body,cache:'no-store',
    headers:{...headers,'Content-Type':'application/json',...(id?{'X-GoldSettle-Approval':id}:{})}});
  const response=await send();
  if(response.status!==403)return response;
  const {approvalRequired,approval}=await response.clone().json().catch(()=>({}));
  if(!approvalRequired||!approval)return response;
  const promptText=approval.action+' — دستور زیر را کپی کنید و در گفت‌وگوی خصوصی ربات با همان حساب بفرستید. پس از تأیید ربات OK را بزنید.';
  let hint='';
  while(true){
    if(window.prompt(hint+promptText,approval.command)===null){
      const cancelled=await fetch('/api/approvals/'+approval.id+'/cancel',{method:'POST',headers,cache:'no-store'});
      if(!cancelled.ok)throw new Error('لغو تأیید بررسی نشد. از فرمان قبلی استفاده نکنید.');
      throw new Error('عملیات لغو شد.');
    }
    const result=await send(approval.id);
    if(result.status!==403 || !(await result.clone().json().catch(()=>({}))).approvalPending)return result;
    hint='تأیید هنوز دریافت نشده است. پس از پاسخ ربات دوباره تلاش کنید. ';
  }
}

const fa = new Intl.NumberFormat('fa-IR');
const money = n => fa.format(n) + ' تومان';
function tomanToIrr(toman) {
  const [whole, fraction='0'] = String(toman).split('.');
  return BigInt(whole)*10n + BigInt(fraction);
}
function displayIrrInToman(irr) {
  const remainder = irr%10n;
  const fraction = remainder===0n ? '' : '٫'+fa.format(remainder);
  return fa.format(irr/10n)+fraction+' تومان';
}
const labels = {
  account:'معرفی حساب', receipt:'فیش', increase:'افزایش مبلغ', cancel:'لغو / توقف',
  unclear:'نیاز به تفسیر', ordinary:'پیام عادی', received:'دریافت‌شده', ignored:'بدون اقدام مالی',
  booked:'دو سند ماک', review:'در صف بررسی', ordered:'دستور صادر شد', duplicate:'تکراری',
  extra:'اضافه‌واریزی', late:'دیرهنگام', pending:'در انتظار ارسال', sending:'در حال ارسال',
  queued:'در صف دستور', confirmed:'تحویل تأیید شد', cancellationPending:'لغو در انتظار تطبیق', cancelled:'لغو شده',
  instruction_cancellation:'لغو دستور', instruction_cancellation_notice:'اعلان لغو دستور',
  unknown:'ارسال نامعلوم', sent:'ارسال شد', live:'تلگرام', sample:'نمونه آفلاین', app:'اپ آزمایشی',
  recorded:'ثبت برای بررسی', dispute:'اعتراض مشتری', correction_requested:'درخواست اصلاح مشتری',
  collection_claim:'ادعای وصول مشتری', receipt_acknowledged:'تأیید دریافت رسید از سوی مشتری',
  text:'متن', photo:'عکس', voice:'صوت', document:'فایل', manual:'ورود دستی',
  quarantined:'قرنطینه', failed:'ناموفق', retry:'در انتظار تلاش دوباره', stored:'اصل پیوست ذخیره شد',
  group_link:'اتصال گروه', edited:'ویرایش پیام', analysis:'بررسی نوع پیام', order:'صدور دستور',
  question:'پرسش از فرستنده', order_delivery:'ارسال دستور', receipt_delivery:'ارسال نتیجه', receipt_review:'بررسی فیش',
  receive:'دریافت پیام', allocation_reserved:'رزرو تخصیص', authorization_denied:'دسترسی رد شد',
  customer_sender:'فرستندهٔ مجاز مشتری', group_discovery:'کشف گروه', group_member:'عضو گروه',
  group_member_ack:'بررسی اعلان خروج عضو', group_member_refresh:'به‌روزرسانی اعضای گروه',
  group_migrate:'انتقال گروه', group_revoke:'لغو اتصال گروه', intake_quarantine:'قرنطینهٔ ورودی',
  manual_import:'ورود دستی مدرک', media_failure:'خطای دریافت پیوست', media_retry:'تلاش دوبارهٔ دریافت پیوست',
  membership_change:'تغییر عضویت گروه', owner_bootstrap:'راه‌اندازی اولیهٔ مالک', receipt_analysis:'تحلیل فیش',
  recovery_started:'شروع بازیابی', recovery_resumed:'ادامهٔ بازیابی', release_intake_blocked:'توقف ورودی گروه',
  release_flag_requested:'درخواست پرچم انتشار', release_flag_approved:'تأیید پرچم انتشار',
  release_flag_rejected:'رد پرچم انتشار', release_stopped:'توقف انتشار', release_resumed:'ازسرگیری انتشار',
  release_rolled_back:'بازگردانی انتشار', release_decision:'تصمیم انتشار', release_shadow_matched:'تطابق سایه',
  release_shadow_discrepancy:'اختلاف سایه', release_discrepancy_resolved:'رفع اختلاف سایه',
  sensitive_approval:'تأیید حساس تلگرام', settlement_close:'بستن روز', summary_follow_up:'پیگیری خلاصه',
  trade:'ثبت معامله', trade_review:'بررسی معامله', app_text:'پیام متنی اپ', app_document:'مدرک اپ',
  app_dispute:'اعتراض مشتری در اپ', app_correction_requested:'درخواست اصلاح مشتری در اپ',
  app_collection_claim:'ادعای وصول مشتری در اپ', app_receipt_acknowledged:'تأیید رسید مشتری در اپ'
};
const label = key => labels[key] ?? key ?? '—';
const localDay = () => new Intl.DateTimeFormat('sv-SE', { timeZone:'Asia/Tehran', dateStyle:'short' }).format(new Date());
const digit = value => String(value).replace(/[۰-۹٠-٩]/g, c => String(c.charCodeAt(0) % 16));
const number = value => Number(digit(value).replace(/[,٬ ]/g, ''));
const currentTime = value => value ? new Date(value).toLocaleString('fa-IR', { timeZone:'Asia/Tehran' }) : '—';

function Button({children, onClick, primary, className, type='button', disabled, ...rest}) {
  const classes = [primary ? 'primary' : '', className].filter(Boolean).join(' ');
  return <button type={type} className={classes} onClick={onClick} disabled={disabled} {...rest}>{children}</button>;
}
function Tag({value}) {
  return <span className={'tag ' + (['sent','confirmed','booked','ordered'].includes(value) ? 'green' : ['extra','unknown','late','cancellationPending'].includes(value) ? 'amber' : '')}>{label(value)}</span>;
}
function InstructionActions({order, canOwn, enabled, busy, blocked, post}) {
  if (order.quarantined) return 'قرنطینه · غیرقابل ارسال';
  if (!order.payerChat) return 'آفلاین';
  const status = order.instructionStatus ?? (order.allocationToman ? 'queued' : order.sendStatus);
  const cancellation = order.cancellation;
  const cancel = (event, action) => {
    event.preventDefault();
    const form = new FormData(event.currentTarget);
    const input = action==='request'
      ? {action,reason:form.get('reason')}
      : {action,evidence:form.get('evidence'),noPaymentInFlight:form.get('verified')==='on'};
    post('order/'+order.id+'/cancellation', input, action==='request' ? 'درخواست لغو ثبت شد.' : 'لغو و آزادسازی رزرو ثبت شد.');
  };
  return <>
    <Tag value={status}/>
    {order.notificationReviewPending && <small>نیاز به پیگیری مخاطب قبلی</small>}
    {order.evidenceChanged && <small>نیاز به بازبینی منبع</small>}
    {blocked && ['queued','pending'].includes(status) && <small>ارسال متوقف</small>}
    {cancellation && cancellation.noticeStatus!=='unneeded' && <small>اعلان لغو · {label(cancellation.noticeStatus)}</small>}
    {canOwn && order.allocationPlanId && enabled && !blocked && !order.evidenceChanged && (status==='pending'||order.appInstruction&&status==='queued') &&
      <Button disabled={busy} onClick={()=>post('order/'+order.id+'/send', {}, order.appInstruction?'دستور در اپ آزمایشی منتشر شد.':'وضعیت صف ارسال ثبت شد.')}>
        {order.appInstruction?'انتشار در اپ آزمایشی':'قرار دادن در صف'}
      </Button>}
    {canOwn && order.allocationPlanId && !cancellation && <details><summary>درخواست لغو</summary>
      <form onSubmit={event=>cancel(event,'request')}>
        <label>دلیل لغو<input name="reason" maxLength={512} required/></label>
        <Button type="submit" className="danger sm" disabled={busy}>ثبت درخواست لغو</Button>
      </form>
    </details>}
    {canOwn && status==='cancellationPending' && ['unneeded','confirmed'].includes(cancellation?.noticeStatus) && <details>
      <summary>تأیید آزادسازی رزرو</summary>
      <form onSubmit={event=>cancel(event,'confirm')}>
        <label>ارجاع مدرک بررسی<input name="evidence" maxLength={512} required/></label>
        <label><input type="checkbox" name="verified" required/> نبود پرداخت انجام‌شده یا در جریان را بررسی کردم</label>
        <Button type="submit" className="danger sm" disabled={busy}>تأیید لغو و آزادسازی</Button>
      </form>
    </details>}
  </>;
}

function Table({head, children}) {
  return <div className="table"><table><thead><tr>{head.map(item => <th key={item}>{item}</th>)}</tr></thead><tbody>{children}</tbody></table></div>;
}
const roleNames = {owner:'مالک', operator:'اپراتور', accountant:'حسابدار', manager:'مدیر', support:'پشتیبان'};
const NAV_GROUPS = [
  {label:'گردش کار روزانه', items:['inbox','requests','reviews','orders']},
  {label:'مدیریت و پایش', items:['settlement','groups','customers','dashboard','activity']}
];
const NAV_ICONS = {
  inbox: <><path d="M3 13h5l1.5 3h5L16 13h5"/><path d="M5 5h14l2 8v6H3v-6z"/></>,
  requests: <><path d="M6 3h9l4 4v14H6z"/><path d="M15 3v4h4"/><path d="M9 12h7M9 16h5"/></>,
  reviews: <><circle cx="11" cy="11" r="6.5"/><path d="m16 16 4.5 4.5"/><path d="M8.5 11l1.8 1.8 3.2-3.6"/></>,
  orders: <><rect x="3" y="6" width="18" height="12" rx="2"/><circle cx="12" cy="12" r="2.5"/><path d="M6 9v6M18 9v6"/></>,
  settlement: <><circle cx="12" cy="12" r="8.5"/><path d="M12 7v5l3.5 2"/></>,
  groups: <><circle cx="9" cy="8" r="3.2"/><path d="M3 20c0-3.3 2.7-5.5 6-5.5s6 2.2 6 5.5"/><circle cx="17" cy="9" r="2.4"/><path d="M17 14.5c2 .4 4 1.9 4 4.5"/></>,
  customers: <><rect x="3" y="5" width="18" height="15" rx="2"/><circle cx="9" cy="11.5" r="2.2"/><path d="M5.5 17c.6-1.8 2-2.7 3.5-2.7s2.9.9 3.5 2.7"/><path d="M15 10h3.5M15 13.5h3"/></>,
  dashboard: <><path d="M4 20V10M10 20V4M16 20v-7M21 20H3"/></>,
  activity: <><path d="M3 12h4l2.5-6 5 12 2.5-6h4"/></>
};
const navIcon = key => <svg className="ico" viewBox="0 0 24 24" aria-hidden="true" focusable="false">{NAV_ICONS[key]}</svg>;

const memberRoleLabel = role => role===1?'اپراتور':role===2?'حسابدار':role===0?'مالک':role===3?'مدیر':role===4?'پشتیبان':'بدون نقش';
const memberDisplayName = member => {
  const name = [member?.firstName, member?.lastName].filter(value => value && String(value).trim()).join(' ').trim();
  return name || (member?.username ? '@' + member.username : String(member?.userId ?? ''));
};
const memberEventKind = kind => kind==='left' ? 'خروج از گروه' : kind==='joined' ? 'عضویت در گروه' : 'رویداد عضویت';
const roleOptionValue = role => role===1 ? '1' : role===2 ? '2' : '';
const roleNumber = value => value==='1' ? 1 : value==='2' ? 2 : null;
async function copyTextValue(text) {
  try { await navigator.clipboard.writeText(text); return true; } catch {}
  try {
    const area=document.createElement('textarea');
    area.value=text; area.style.position='fixed'; area.style.opacity='0';
    document.body.appendChild(area); area.select();
    const copied=document.execCommand('copy');
    area.remove();
    return copied;
  } catch { return false; }
}

// C10U (Q-17 S-01): operator/owner leave-notification bell + popover. It reads only the
// integer /api/state.memberAlerts count; names load from /api/member-events when opened.
function MemberBell({headers, count, onChanged}) {
  const [open,setOpen]=useState(false);
  const [events,setEvents]=useState(null);
  const [error,setError]=useState('');
  const [busy,setBusy]=useState(false);
  const alertCount = Number.isFinite(Number(count)) ? Number(count) : 0;
  useEffect(()=>{
    if(!open) return;
    const onKey = event => { if (event.key==='Escape') setOpen(false); };
    window.addEventListener('keydown', onKey);
    return ()=>window.removeEventListener('keydown', onKey);
  },[open]);
  async function loadEvents() {
    setError('');
    try {
      const response = await fetch('/api/member-events?unacknowledged=true', {headers, cache:'no-store'});
      const value = await response.json().catch(()=>({}));
      if (!response.ok) throw new Error(value.error || 'خواندن اعلان‌های عضویت ممکن نیست.');
      setEvents(value);
    } catch (e) { setError(e.message); setEvents({items:[], total:0}); }
  }
  function toggle() {
    if (open) { setOpen(false); return; }
    setOpen(true); setEvents(null); setError('');
    void loadEvents();
  }
  async function acknowledge(id) {
    setBusy(true); setError('');
    try {
      const response = await fetch('/api/member-events/'+id+'/ack', {method:'POST', headers:{...headers,'Content-Type':'application/json'}, body:'{}', cache:'no-store'});
      const value = await response.json().catch(()=>({}));
      if (!response.ok) throw new Error(value.error || 'ثبت بررسی اعلان انجام نشد.');
      await loadEvents();
      onChanged?.();
    } catch (e) { setError(e.message); }
    finally { setBusy(false); }
  }
  return <div className="bell-wrap">
    <button type="button" className="icon-btn bell-btn" aria-label="اعلان‌های عضویت" aria-expanded={open} aria-haspopup="dialog" title="اعلان‌های عضویت" onClick={toggle}>
      <svg className="ico" viewBox="0 0 24 24" aria-hidden="true" focusable="false"><path d="M18 16V11a6 6 0 0 0-12 0v5l-2 2h16z"/><path d="M10 20a2 2 0 0 0 4 0"/></svg>
      {alertCount>0 && <span className="bell-badge" aria-hidden="true">{fa.format(alertCount)}</span>}
    </button>
    {open && <div className="popover bell-popover" role="dialog" aria-label="اعلان‌های عضویت">
      <div className="popover-head">
        <h3>اعلان‌های خروج اعضا</h3>
        <button type="button" className="icon-btn" aria-label="بستن اعلان‌ها" title="بستن اعلان‌ها" onClick={()=>setOpen(false)}>×</button>
      </div>
      {error && <p className="error" role="alert">{error}</p>}
      {events===null ? <p className="empty" role="status" aria-busy="true">در حال خواندن اعلان‌ها…</p>
        : (events.items?.length ?? 0)===0 ? <p className="empty-state-small">اعلان بررسی‌نشده‌ای وجود ندارد.</p>
        : <ul className="bell-list">{events.items.map(event=><li key={event.id}>
          <div className="bell-item">
            <strong>{memberEventKind(event.kind)}</strong>
            <span>{event.displayName || '—'}</span>
            <bdi dir="ltr">{event.userId}</bdi>
            <span>{event.chatTitle || 'گروه متصل'}</span>
            <small>{currentTime(event.at)}</small>
          </div>
          <button type="button" className="sm" disabled={busy} onClick={()=>acknowledge(event.id)}>علامت‌گذاری بررسی‌شده</button>
        </li>)}</ul>}
      <p className="help">دسترسی این عضو به‌صورت خودکار لغو نشد؛ خروج فقط علامت‌گذاری شده است.</p>
    </div>}
  </div>;
}

// C10U (Q-17 S-01): member panel per connected group, preserved membership/sender forms
// with member pickers, and owner-only row actions (role/customer-link/representative).
function ConnectedGroup({customer, group, headers, canOwn, post, busy, refresh}) {
  const chatId = String(group.chatIdText ?? group.chatId);
  const title = group.title || 'گروه متصل';
  const [members,setMembers]=useState(null);
  const [loading,setLoading]=useState(true);
  const [loadError,setLoadError]=useState('');
  const [searchInput,setSearchInput]=useState('');
  const [statusInput,setStatusInput]=useState('');
  const [applied,setApplied]=useState({search:'',status:''});
  const [reloadKey,setReloadKey]=useState(0);
  const [userId,setUserId]=useState('');
  const [roleValue,setRoleValue]=useState('');
  const [pickMember,setPickMember]=useState('');
  const [customerSender,setCustomerSender]=useState('');
  const [senderAccess,setSenderAccess]=useState('grant');
  const [pickSender,setPickSender]=useState('');
  const [rowRoles,setRowRoles]=useState({});
  const [enrollment,setEnrollment]=useState(null);
  const [remaining,setRemaining]=useState(0);
  const [panelBusy,setPanelBusy]=useState(false);
  const [panelNotice,setPanelNotice]=useState('');
  const [panelError,setPanelError]=useState('');
  const [linkMember,setLinkMember]=useState(null);
  const [customers,setCustomers]=useState(null);
  const [customerSearch,setCustomerSearch]=useState('');
  const [linkCustomerId,setLinkCustomerId]=useState('');
  const [dialogError,setDialogError]=useState('');
  const [repMember,setRepMember]=useState(null);
  const [repName,setRepName]=useState('');
  const [repMobile,setRepMobile]=useState('');
  const busyNow = busy || panelBusy;
  const reloadMembers = () => setReloadKey(value => value + 1);

  useEffect(()=>{
    let alive = true;
    setLoading(true); setLoadError('');
    const query = new URLSearchParams();
    if (applied.search.trim()) query.set('search', applied.search.trim());
    if (applied.status) query.set('status', applied.status);
    query.set('page','1'); query.set('pageSize','100');
    fetch('/api/groups/'+encodeURIComponent(chatId)+'/members?'+query.toString(), {headers, cache:'no-store'})
      .then(async response=>{
        const value = await response.json().catch(()=>({}));
        if (!alive) return;
        if (!response.ok) throw new Error(value.error || 'خواندن اعضای گروه ممکن نیست؛ دسترسی یا اتصال گروه را بررسی کنید.');
        setMembers(value);
      })
      .catch(error=>{ if (alive) { setLoadError(error.message); setMembers(null); } })
      .finally(()=>{ if (alive) setLoading(false); });
    return ()=>{alive=false;};
  },[chatId, applied.search, applied.status, reloadKey, headers.Authorization]);

  useEffect(()=>{
    if (!enrollment) return;
    const tick = () => setRemaining(Math.max(0, Math.ceil((Date.parse(enrollment.expires)-Date.now())/1000)));
    tick();
    const timer = setInterval(tick, 1000);
    return ()=>clearInterval(timer);
  },[enrollment]);

  async function send(path, body) {
    setPanelBusy(true); setPanelError(''); setPanelNotice('');
    try {
      const result = await panelRequest(path, JSON.stringify(body ?? {}), headers);
      const value = await result.json().catch(()=>({}));
      if (!result.ok) throw new Error(value.error || 'عملیات انجام نشد.');
      return value;
    } finally { setPanelBusy(false); }
  }
  async function refreshAdmins() {
    try {
      await send('groups/'+chatId+'/members/refresh', {});
      setPanelNotice('فهرست مدیران از تلگرام خوانده و با مشاهدات ادغام شد.');
      reloadMembers(); void refresh?.();
    } catch (e) { setPanelError(e.message); }
  }
  async function createEnrollment() {
    try {
      const value = await send('groups/'+chatId+'/member-enrollment', {});
      const expires = Date.parse(value.expires);
      setRemaining(Math.max(0, Math.ceil((expires-Date.now())/1000)));
      setEnrollment({code:value.code, expires:value.expires, command:value.command ?? ('/member '+value.code)});
    } catch (e) { setPanelError(e.message); }
  }
  const copy = async text => { const ok = await copyTextValue(text); setPanelNotice(ok ? 'کپی شد.' : 'کپی خودکار ممکن نیست؛ مقدار را انتخاب و کپی کنید.'); };
  const pickMemberChange = value => { setPickMember(value); if (value) setUserId(value); };
  const pickSenderChange = value => { setPickSender(value); if (value) setCustomerSender(value); };
  const submitMembership = event => {
    event.preventDefault();
    if (!['','1','2'].includes(roleValue)) return;
    void post('allow', {chatId, userId: digit(userId).trim(), role: roleNumber(roleValue)}, 'عضویت به‌روز شد.', ()=>{ setPickMember(''); reloadMembers(); });
  };
  const submitSender = event => {
    event.preventDefault();
    void post('customer-sender', {chatId, userId: digit(customerSender).trim(), enabled: senderAccess==='grant'}, 'دسترسی فرستنده به‌روز شد.', ()=>{ setPickSender(''); reloadMembers(); });
  };
  const assignRole = member => {
    const raw = rowRoles[member.userId] ?? roleOptionValue(member.role);
    if (!['','1','2'].includes(raw)) return;
    void post('groups/'+chatId+'/members/'+member.userId+'/role', {role: roleNumber(raw)}, 'نقش عضو به‌روز شد.', ()=>{
      setRowRoles(previous=>({...previous,[member.userId]:undefined}));
      reloadMembers();
    });
  };
  const openCustomerLink = member => {
    setLinkMember(member); setCustomers(null); setCustomerSearch(''); setLinkCustomerId(''); setDialogError('');
    fetch('/api/customers?page=1&pageSize=100', {headers, cache:'no-store'})
      .then(async response=>{
        const value = await response.json().catch(()=>({}));
        if (!response.ok) throw new Error(value.error || 'خواندن فهرست مشتریان ممکن نیست.');
        setCustomers(value.items ?? []);
      })
      .catch(error=>setDialogError(error.message));
  };
  async function connectCustomer() {
    if (!linkMember) return;
    const selected = (customers ?? []).find(item => String(item.id) === linkCustomerId);
    if (!selected) { setDialogError('مشتری را انتخاب کنید.'); return; }
    setDialogError('');
    try {
      await send('groups/'+chatId+'/members/'+linkMember.userId+'/customer-link', {customerId: selected.id, expectedVersion: selected.version});
      setPanelNotice('عضو به مشتری متصل شد.');
      setLinkMember(null); reloadMembers(); void refresh?.();
    } catch (e) { setDialogError(e.message); }
  }
  const openRepresentative = member => {
    setRepMember(member); setDialogError('');
    setRepName(memberDisplayName(member)); setRepMobile('');
  };
  async function submitRepresentative() {
    if (!repMember) return;
    setDialogError('');
    try {
      await send('groups/'+chatId+'/members/'+repMember.userId+'/representative', {
        fullName: repName, mobile: repMobile.trim() || null, telegramUserId: String(repMember.userId), groups: [chatId]
      });
      setPanelNotice('نماینده ثبت شد؛ دسترسی نیازمند تأیید مستقل است.');
      setRepMember(null); reloadMembers(); void refresh?.();
    } catch (e) { setDialogError(e.message); }
  }

  const items = members?.items ?? [];
  const flaggedItems = items.filter(member => member.status==='left' && member.flaggedAt && !member.acknowledgedAt);
  const filteredCustomers = (customers ?? []).filter(item=>{
    const term = customerSearch.trim().toLowerCase();
    if (!term) return true;
    return [item.kimiaCode, item.displayName, item.organizationName, item.firstName, item.lastName, item.mobile]
      .some(value => value && String(value).toLowerCase().includes(term));
  });
  const enrollmentClock = toPersianDigits(String(Math.floor(remaining/60)).padStart(2,'0')+':'+String(remaining%60).padStart(2,'0'));

  return <>
    <div className="subpanel member-panel" aria-label={'اعضای مشاهده‌شدهٔ '+title}>
      <div className="member-head">
        <div>
          <h3>اعضای مشاهده‌شده · {title}</h3>
          <p className="help">مشتری <bdi>{customer}</bdi> · آخرین تازه‌سازی فهرست مدیران: {members?.refreshedAt ? currentTime(members.refreshedAt) : '—'} · {fa.format(members?.total ?? items.length)} عضو</p>
        </div>
        {canOwn && <div className="actions-row">
          <button type="button" disabled={busyNow} onClick={refreshAdmins}>به‌روزرسانی فهرست مدیران</button>
          <button type="button" className="primary" disabled={busyNow} onClick={createEnrollment}>ساخت کد عضویت (/member)</button>
        </div>}
      </div>
      <p className="note">{members?.note || 'ربات فقط اعضایی را می‌بیند که پیام فرستاده‌اند یا رویداد عضویت/خروج آن‌ها دریافت شده است؛ فهرست کامل نیست. برای دیدن اعضای خاموش، کد /member را بفرستید تا پس از اجرا برای انتخاب مالک ثبت شوند.'} <strong>مشاهده به‌معنای مجوز نیست.</strong></p>
      {panelError && <p className="error" role="alert">{panelError}</p>}
      {panelNotice && <p className="note" role="status">{panelNotice}</p>}
      {enrollment && <div className="subpanel enrollment-card" aria-label="کد عضویت">
        <h4>کد عضویت یک‌بارمصرف <span className="pill gold">۵ دقیقه</span></h4>
        <div className="actions-row">
          <code dir="ltr">{enrollment.command}</code>
          <button type="button" className="sm" disabled={remaining<=0 || busyNow} onClick={()=>copy(enrollment.command)}>کپی فرمان</button>
          <span className="help">{remaining>0 ? `اعتبار تا ${enrollmentClock}` : 'کد عضویت منقضی شد؛ کد تازه بسازید.'} · با حساب عضو در گروه بفرستد؛ عضویت هیچ نقشی اعطا نمی‌کند و فقط در فهرست انتخاب ظاهر می‌شود.</span>
        </div>
      </div>}
      {loading ? <p className="empty" role="status" aria-busy="true">در حال خواندن اعضای گروه…</p>
        : loadError ? <p className="error" role="alert">{loadError} <button type="button" onClick={reloadMembers}>تلاش دوباره</button></p>
        : <>
          {(items.length > 0 || applied.search || applied.status) && <form className="filters" onSubmit={event=>{event.preventDefault(); setApplied({search:searchInput, status:statusInput});}}>
            <label>جستجوی نام یا @نام‌کاربری<input name="memberSearch" placeholder="مثلاً مریم یا @maryam_a" value={searchInput} onChange={event=>setSearchInput(event.target.value)}/></label>
            <label>وضعیت<select name="memberStatus" value={statusInput} onChange={event=>setStatusInput(event.target.value)}>
              <option value="">همه</option><option value="present">حاضر</option><option value="left">خارج‌شده</option><option value="flagged">نیازمند بررسی</option><option value="unknown">نامشخص</option>
            </select></label>
            <div className="form-actions"><button type="submit">اعمال فیلتر</button></div>
          </form>}
          {items.length === 0 ? (applied.search || applied.status
            ? <p className="empty-state">عضوی با این فیلتر یافت نشد.</p>
            : <div className="empty-state"><strong>عضوی مشاهده نشده است</strong><p>هنوز پیامی از اعضا دریافت نشده یا رویداد عضویتی نرسیده است. «به‌روزرسانی فهرست مدیران» را بزنید یا کد /member را به اعضا بدهید.</p></div>)
            : <div className="table"><table className="r-table">
              <thead><tr><th>عضو</th><th>شناسهٔ عددی</th><th>وضعیت</th><th>آخرین مشاهده</th><th>نقش فعلی</th><th>دسترسی فرستنده</th><th>اتصال مشتری</th><th>عملیات</th></tr></thead>
              <tbody>{items.map(member=>{
                const name = memberDisplayName(member);
                const flagged = member.status==='left' && member.flaggedAt && !member.acknowledgedAt;
                const currentRole = member.role ?? null;
                const rowRole = rowRoles[member.userId] ?? roleOptionValue(currentRole);
                return <tr key={member.userId} className={flagged ? 'is-warn' : ''}>
                  <td data-l="عضو"><span className="who"><span className="avatar" aria-hidden="true">{name.replace(/^@/,'').slice(0,1)}</span><span className="who-t"><b>{name}</b>{member.username ? <small><bdi dir="ltr">@{member.username}</bdi></small> : <small>بدون نام‌کاربری</small>}</span></span></td>
                  <td data-l="شناسهٔ عددی"><bdi dir="ltr" className="bdi-box">{member.userId}</bdi> <button type="button" className="sm" onClick={()=>copy(String(member.userId))}>کپی</button></td>
                  <td data-l="وضعیت">{flagged ? <span className="tag amber">خارج‌شده · نیازمند بررسی</span> : member.status==='present' ? <span className="tag green">حاضر</span> : member.status==='left' ? <span className="tag amber">خارج‌شده</span> : <span className="tag">نامشخص</span>}<small>منبع: {member.source}</small></td>
                  <td data-l="آخرین مشاهده"><bdi>{currentTime(member.lastSeen)}</bdi></td>
                  <td data-l="نقش فعلی">{currentRole!=null ? <span className={'tag '+(currentRole===1||currentRole===2?'green':'')}>{memberRoleLabel(currentRole)}</span> : <span className="muted">بدون نقش</span>}</td>
                  <td data-l="دسترسی فرستنده">{member.senderAccess ? <span className="tag green">مجاز</span> : <span className="muted">غیرمجاز</span>}</td>
                  <td data-l="اتصال مشتری">{member.customerCode ? <bdi>{member.customerCode}</bdi> : <span className="muted">—</span>}{member.representativeStatus && <small>نماینده: {member.representativeStatus==='PENDING' ? 'در انتظار دسترسی' : member.representativeStatus==='GRANTED' ? 'مجاز' : 'لغو شده'}</small>}</td>
                  <td data-l="عملیات"><div className="actions-row">
                    {canOwn && !member.isBot ? <>
                      <select aria-label={'تعیین نقش '+name} name={'rowRole'+member.userId} value={rowRole} onChange={event=>setRowRoles(previous=>({...previous,[member.userId]:event.target.value}))}>
                        <option value="">بدون نقش</option><option value="1">اپراتور</option><option value="2">حسابدار</option>
                      </select>
                      <button type="button" className="sm" disabled={busyNow} onClick={()=>assignRole(member)}>ثبت نقش</button>
                      <button type="button" className="sm" disabled={busyNow} onClick={()=>openCustomerLink(member)}>اتصال به مشتری…</button>
                      <button type="button" className="sm" disabled={busyNow} onClick={()=>openRepresentative(member)}>ثبت به‌عنوان نماینده</button>
                    </> : member.isBot ? <span className="muted">ربات · بدون امکان تعیین نقش</span> : <span className="muted">—</span>}
                  </div></td>
                </tr>;
              })}</tbody>
            </table></div>}
          {flaggedItems.map(member=><p className="note warn" key={member.userId}><span className="note-icon">◈</span>{memberDisplayName(member)} از گروه خارج شده است. خروج فقط علامت‌گذاری و اطلاع‌رسانی می‌شود؛ <strong>دسترسی به‌صورت خودکار لغو نشد</strong>.</p>)}
        </>}
    </div>
    {canOwn ? <>
      <div className="split mt12">
        <section className="subpanel" aria-label="فرم موجود ثبت عضویت">
          <h3>ثبت عضویت / تغییر نقش با شناسه</h3>
          <p className="help">فرم موجود (برای سازگاری با آزمون‌ها و ورود دستی) حفظ شده است؛ فقط نقش‌های اپراتور و حسابدار قابل انتخاب‌اند.</p>
          <form onSubmit={submitMembership}>
            <div className="form-grid two-col">
              <label>انتخاب از اعضای مشاهده‌شده<select name="pickMember" aria-label="انتخاب از اعضای گروه" value={pickMember} onChange={event=>pickMemberChange(event.target.value)}>
                <option value="">انتخاب عضو…</option>{items.map(member=><option key={member.userId} value={String(member.userId)}>{memberDisplayName(member)} · {member.userId}</option>)}
              </select></label>
              <label>شناسه عددی تلگرام<input name="userId" inputMode="numeric" required value={userId} onChange={event=>setUserId(event.target.value)}/></label>
              <label>نقش گروه<select name="role" value={roleValue} onChange={event=>setRoleValue(event.target.value)}>
                <option value="">بدون نقش</option><option value="1">اپراتور</option><option value="2">حسابدار</option>
              </select></label>
              <span className="help">مدیر، پشتیبان و مالک از این انتخابگر قابل تعیین نیستند.</span>
            </div>
            <div className="form-actions"><Button primary type="submit" disabled={busyNow}>ثبت عضویت</Button></div>
          </form>
        </section>
        <section className="subpanel" aria-label="دسترسی فرستندهٔ مشتری">
          <h3>دسترسی فرستندهٔ مشتری</h3>
          <form onSubmit={submitSender}>
            <div className="form-grid two-col">
              <label>انتخاب از اعضا<select name="pickSender" aria-label="انتخاب عضو برای دسترسی فرستنده" value={pickSender} onChange={event=>pickSenderChange(event.target.value)}>
                <option value="">انتخاب عضو…</option>{items.map(member=><option key={member.userId} value={String(member.userId)}>{memberDisplayName(member)} · {member.userId}</option>)}
              </select></label>
              <label>شناسهٔ فرستندهٔ مشتری<input name="customerSender" inputMode="numeric" required value={customerSender} onChange={event=>setCustomerSender(event.target.value)}/></label>
              <label>دسترسی پیام مشتری<select name="senderAccess" value={senderAccess} onChange={event=>setSenderAccess(event.target.value)}>
                <option value="grant">مجاز</option><option value="revoke">لغو</option>
              </select></label>
            </div>
            <div className="form-actions"><Button type="submit" disabled={busyNow}>ثبت دسترسی فرستنده</Button></div>
            <p className="help">هویت کارکنان و فرستندهٔ مشتری جدا می‌ماند؛ ثبت دسترسی نیازمند تأیید مستقل تلگرام است.</p>
          </form>
        </section>
      </div>
      <div className="form-actions"><Button className="danger sm" disabled={busyNow} onClick={()=>post('binding/revoke',{chatId},'اتصال لغو شد.')}>لغو اتصال</Button></div>
    </> : <p className="note">نقش شما اپراتور است: فهرست اعضا و اعلان‌های خروج را می‌بینید؛ تعیین نقش، دسترسی فرستنده، اتصال مشتری و ثبت نماینده فقط توسط مالک با تأیید مستقل انجام می‌شود.</p>}
    {linkMember && <div className="modal-backdrop"><section className="panel modal-dialog" role="dialog" aria-modal="true" aria-label="اتصال عضو به مشتری">
      <h3>اتصال به مشتری…</h3>
      <p className="help">{memberDisplayName(linkMember)} · <bdi dir="ltr">{linkMember.userId}</bdi> · فقط پرونده‌های موجود؛ مشتری تازه ساخته نمی‌شود.</p>
      {dialogError && <p className="error" role="alert">{dialogError}</p>}
      <label>جستجوی مشتری<input name="linkCustomerSearch" value={customerSearch} onChange={event=>setCustomerSearch(event.target.value)}/></label>
      <label>مشتری<select name="linkCustomer" value={linkCustomerId} onChange={event=>setLinkCustomerId(event.target.value)}>
        <option value="">انتخاب مشتری…</option>{filteredCustomers.map(item=><option key={item.id} value={String(item.id)}>{[item.kimiaCode, item.displayName || item.organizationName || [item.firstName,item.lastName].filter(Boolean).join(' ')].filter(Boolean).join(' · ')}</option>)}
      </select></label>
      <div className="form-actions">
        <button type="button" className="primary" disabled={busyNow || !linkCustomerId} onClick={connectCustomer}>اتصال</button>
        <button type="button" onClick={()=>setLinkMember(null)}>انصراف</button>
      </div>
    </section></div>}
    {repMember && <div className="modal-backdrop"><section className="panel modal-dialog" role="dialog" aria-modal="true" aria-label="ثبت عضو به‌عنوان نماینده">
      <h3>ثبت به‌عنوان نماینده</h3>
      <p className="help">{memberDisplayName(repMember)} · <bdi dir="ltr">{repMember.userId}</bdi> · گروه: {title} · <bdi dir="ltr">{chatId}</bdi></p>
      {dialogError && <p className="error" role="alert">{dialogError}</p>}
      <label>نام کامل<input name="repFullName" value={repName} onChange={event=>setRepName(event.target.value)}/></label>
      <label>موبایل<input name="repMobile" dir="ltr" value={repMobile} onChange={event=>setRepMobile(event.target.value)}/></label>
      <p className="help">نماینده در وضعیت «در انتظار دسترسی» ثبت می‌شود؛ اعطای دسترسی اقدام مستقل جداگانه دارد.</p>
      <div className="form-actions">
        <button type="button" className="primary" disabled={busyNow} onClick={submitRepresentative}>ثبت نماینده</button>
        <button type="button" onClick={()=>setRepMember(null)}>انصراف</button>
      </div>
    </section></div>}
  </>;
}

function App() {
  const [data,setData] = useState(null);
  const [token,setToken] = useState('');
  const [login,setLogin] = useState(false);
  const [authError,setAuthError] = useState('');
  const [navCollapsed,setNavCollapsed] = useState(false);
  const [navOpen,setNavOpen] = useState(false);
  const [theme,setTheme] = useState(() => { try { return localStorage.getItem('gs-theme') || ''; } catch { return ''; } });
  useEffect(() => {
    if (theme) document.documentElement.setAttribute('data-theme', theme);
    else document.documentElement.removeAttribute('data-theme');
  }, [theme]);
  useEffect(() => {
    const onKey = event => { if (event.key === 'Escape') setNavOpen(false); };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, []);
  const toggleTheme = () => setTheme(current => {
    const prefersDark = typeof matchMedia === 'function' && matchMedia('(prefers-color-scheme: dark)').matches;
    const next = current ? (current === 'dark' ? 'light' : 'dark') : (prefersDark ? 'light' : 'dark');
    try { localStorage.setItem('gs-theme', next); } catch {}
    return next;
  });
  const toggleLabel = navCollapsed ? 'باز کردن منو' : 'جمع کردن منو';
  const headers = token ? {Authorization:'Bearer '+token} : {};
  const [tab,setTab] = useState('inbox');
  const [selected,setSelected] = useState(null);
  const [drafts,setDrafts] = useState({});
  const [error,setError] = useState('');
  const [notice,setNotice] = useState('');
  const [busy,setBusy] = useState(false);
  const [link,setLink] = useState(null);
  const [showAll,setShowAll] = useState(false);
  const [refreshError,setRefreshError] = useState('');
  const updateDraft = (id, fields) => setDrafts(previous => ({...previous, [id]:{...previous[id], ...fields}}));
  const refreshId = useRef(0);
  const appliedRefreshId = useRef(0);

  async function refresh() {
    const id = ++refreshId.current;
    try {
      const response = await fetch('/api/state', {cache:'no-store', headers, signal:AbortSignal.timeout(10000)});
      if (response.status===401 || response.status===403) {
        if (id > appliedRefreshId.current) {
          appliedRefreshId.current=id;setData(null);setLogin(true);
          setAuthError(headers.Authorization ? 'کلید دسترسی پنل معتبر نیست.' : '');
        }
        return;
      }
      if (!response.ok) throw new Error('خواندن وضعیت ناموفق بود.');
      const current = await response.json();
      if (id > appliedRefreshId.current) {appliedRefreshId.current = id;setData(current);setLogin(false);setRefreshError('');setAuthError('');}
    } catch (e) {
      if (id > appliedRefreshId.current) {appliedRefreshId.current = id;setRefreshError('وضعیت پنل به‌روز نیست؛ آخرین داده نمایش داده می‌شود.');}
    }
  }
  useEffect(() => {
    const load = () => refresh().catch(e => setError(e.message));
    load();
    const timer = setInterval(load, 5000);
    return () => clearInterval(timer);
  }, [token]);

  async function post(url, body, message, done) {
    setBusy(true);setError('');setNotice('');
    try {
      const result = await panelRequest(url,JSON.stringify(body??{}),headers);
      const value = await result.json().catch(() => ({}));
      if (!result.ok) throw new Error(value.error || 'عملیات انجام نشد.');
      if (message) setNotice(message);
      done?.(value);
    } catch (e) {setError(e.message);}
    finally {
      try {await refresh();} catch (e) {setError(e.message);}
      setBusy(false);
    }
  }

  async function download(id) {
    setError('');
    try {
      const response = await panelRequest('file/'+id,undefined,headers);
      if (!response.ok) throw new Error('دریافت پیوست مجاز نیست یا فایل در دسترس نیست.');
      const url = URL.createObjectURL(await response.blob());
      const a = document.createElement('a');
      a.href=url;
      a.download=response.headers.get('Content-Disposition')?.match(/filename="?([^";]+)/)?.[1] ?? 'receipt-'+id;
      a.click();
      setTimeout(()=>URL.revokeObjectURL(url),1000);
    } catch (e) {setError(e.message);}
  }

  if (login) return <div className="login-wrap"><main className="login-card">
    <div className="brand-lg"><div className="logo" aria-hidden="true">GS</div><div><strong>GoldSettle</strong><small>دفتر تسویهٔ طلا · پنل کارکنان</small></div></div>
    <h1>ورود به پنل</h1>
    <p className="lede">این پنل ویژهٔ کارکنان مجاز است. برای ورود، کلید دسترسی اختصاصی خود را وارد کنید.</p>
    <div className="role-grid" role="group" aria-label="نقش‌های پنل">
      {[
        ['owner','همهٔ بخش‌ها و عملیات حساس با تأیید مستقل'],
        ['operator','صف پیام، درخواست‌ها، صف فیش، بستن روز، دستورها'],
        ['accountant','صف پیام، دستورها، داشبورد'],
        ['manager','داشبورد تسویه، فرمان سیاست، بستن روز']
      ].map(([role, description]) => <div className="role-card" key={role}><strong>{roleNames[role]}</strong><small>{description}</small></div>)}
    </div>
    <form onSubmit={event=>{
    event.preventDefault();
    const next=new FormData(event.currentTarget).get('token');
    event.currentTarget.reset();
    setAuthError('');
    if(next===token) void refresh(); else setToken(next);
  }}>
    <div className="login-field">
      <label htmlFor="panel-token">کلید دسترسی پنل</label>
      <p className="login-hint" id="panel-token-hint">کلید ۶۴ نویسه‌ای اختصاصی شما</p>
      <input id="panel-token" name="token" autoComplete="off" type="password" minLength={64} maxLength={64} required dir="ltr" aria-describedby="panel-token-hint"/>
    </div>
    {authError && <p className="error" role="alert">{authError}</p>}
    <Button primary type="submit" aria-label="ورود">ورود به پنل</Button>
  </form>
  <p className="login-foot">دسترسی فقط با کلید اختصاصی پنل امکان‌پذیر است.</p></main></div>;
  if (!data) return <div className="login-wrap"><main className="loading login-card">{refreshError || error || 'در حال خواندن وضعیت پایلوت…'}</main></div>;
  const {state} = data;
  const health = data.receive ?? {};
  const backlog = health.backlogCount ?? health.pending;
  const readerLabels = {healthy:'دریافت تلگرام سالم', error:'خطای دریافت تلگرام', stalled:'دریافت تلگرام متوقف یا کند شده است', starting:'در انتظار اولین بررسی تلگرام', offline:'دریافت تلگرام آفلاین'};
  const readerLabel = readerLabels[health.readerState] ?? (health.error ? readerLabels.error : 'وضعیت دریافت نامشخص');
  if (!state) {
    if (data.role==='manager') return <div className="app shell-plain">
      <div className="content main-col">
        <header className="bar topbar">
          <div className="topbar-crumb"><small>GoldSettle · {roleNames[data.role]}</small><strong>داشبورد تسویه</strong></div>
          <div className="topbar-tools">
            <span className="role-chip">{roleNames[data.role]}</span>
            {data.telegram && <span>{data.telegram==='offline'?'تلگرام آفلاین':data.telegram}</span>}
            <button type="button" className="icon-btn" aria-label="تغییر روشنایی" title="تغییر روشنایی" onClick={toggleTheme}>{theme==='dark'?'☀':'☾'}</button>
          </div>
        </header>
        <main dir="rtl">
          {error && <p className="error" role="alert">{error}</p>}
          {notice && <p className="note" role="status">{notice}</p>}
          <ManagerDashboard headers={headers} request={panelRequest}/>
          <SettlementDay headers={headers} post={post} busy={busy}/>
        </main>
      </div>
    </div>;
    const accessRole = roleNames[data.role];
    return <div className="login-wrap"><main className="login-card access-card">
      <div className="brand-lg"><div className="logo" aria-hidden="true">GS</div><div><strong>GoldSettle</strong><small>دفتر تسویهٔ طلا · پنل کارکنان</small></div></div>
      <h1>ورود به پنل</h1>
      <p className="lede">این پنل ویژهٔ کارکنان مجاز است. برای ورود، کلید دسترسی اختصاصی خود را وارد کنید.</p>
      <div className="login-access" role="alert">
        {accessRole && <span className="role-chip">{accessRole}</span>}
        <p className="error">{accessRole ? `نقش ${accessRole} به صفحه‌های پنل دسترسی ندارد.` : 'نقش شما به صفحه‌های پنل دسترسی ندارد.'}</p>
      </div>
    </main></div>;
  }
  const row = state.messages.find(item => item.id === selected);
  const proposal = row?.proposals?.at(-1);
  const multipleSlipRegions = row?.receiptReadings?.some(reading=>reading.pages.reduce((count,page)=>count+page.slips.length,0)>1);
  const draft = drafts[row?.id] ?? {};
  const queue = state.messages.filter(item => showAll || !['ignored','ordered','booked'].includes(item.status));
  const requestDispatchBlocked = order => order.receiveRequestId!=null &&
    !state.receiveRequests?.some(request=>request.id===order.receiveRequestId && request.status==='approved' &&
      request.accounts.at(-1)?.version===order.accountVersion);
  const orderTotal = state.orders.reduce((sum,item) => sum + (item.instructionStatus==='cancelled' ? 0n :
    tomanToIrr(item.allocationToman ?? item.amount)), 0n);
  const customerCodes = data.customerCodes ?? ["12","21"];
  const paid = state.orders.reduce((sum,item) => sum + tomanToIrr(item.paidToman ?? item.paid), 0n);
  const actions = {dashboard:'داشبورد تسویه',inbox:'صف پیام‌ها',requests:'درخواست‌های حساب',reviews:'صف بررسی فیش',settlement:'بستن روز و موارد زمانی',orders:'دستورهای پرداخت',groups:'اتصال گروه‌ها',customers:'مدیریت مشتریان',activity:'سابقه ارسال و دریافت'};
  if (data.role==='accountant') {delete actions.reviews;delete actions.requests;delete actions.settlement;}
  if (data.role && data.role!=='owner') {delete actions.groups;delete actions.customers;delete actions.activity;}
  const openRow = id => {setTab('inbox');setSelected(id);setError('');setNotice('');};
  const canOwn = !data.role || data.role==='owner';
  const offline = () => post('demo', {}, 'پیام‌های نمونه آفلاین آماده‌اند.', value => openRow(value.id));

  const inboxCount = state.messages.filter(x=>['received','review','late','extra'].includes(x.status)).length;
  const ribbon = [
    {tab:'inbox', label:'پیام‌های دریافتی', value:fa.format(inboxCount), has:inboxCount>0},
    {tab:'requests', label:'درخواست‌های تازه', value:fa.format((state.receiveRequests ?? []).length), has:(state.receiveRequests ?? []).length>0},
    {tab:'orders', label:'دستورها', value:fa.format(state.orders.length), has:state.orders.length>0},
    {tab:'reviews', label:'اسناد ماک', value:fa.format(state.entries.length), has:state.entries.length>0},
    {tab:'dashboard', label:'تسویهٔ ماک', text:displayIrrInToman(paid), has:paid>0n}
  ].filter(step => actions[step.tab]);
  const groups = NAV_GROUPS.map(group => ({label:group.label, items:group.items.filter(key => actions[key])})).filter(group => group.items.length);
  const go = key => {setTab(key);setSelected(null);setNavOpen(false);};
  const shellClass = 'app rail-shell' + (navCollapsed ? ' rail-collapsed' : '') + (navOpen ? ' rail-open' : '');
  return <div className={shellClass}>
    <aside className="rail" id="rail">
      <div className="rail-head">
        <div className="brand"><div className="logo" aria-hidden="true">GS</div><div className="brand-t"><strong>GoldSettle</strong><small>دفتر تسویهٔ طلا</small></div></div>
        <button type="button" className="rail-toggle" aria-label={toggleLabel} title={toggleLabel} onClick={()=>setNavCollapsed(value=>!value)}>
          <svg className="ico" viewBox="0 0 24 24" aria-hidden="true" focusable="false"><path d="M9 6l6 6-6 6"/></svg>
        </button>
      </div>
      <nav className="rail-nav" aria-label="ناوبری پنل">
        {groups.map(group => <div className="rail-group" key={group.label}>
          <span className="rail-group-t">{group.label}</span>
          {group.items.map(key => <button key={key} type="button" className={'rail-link'+(tab===key?' on':'')} aria-current={tab===key?'page':undefined} title={actions[key]} onClick={()=>go(key)}>
            <span className="rail-ico">{navIcon(key)}</span><span className="rail-label">{actions[key]}</span>
            {key==='inbox' && <i className="rail-badge" aria-hidden="true">{fa.format(queue.length)}</i>}
          </button>)}
        </div>)}
      </nav>
      <div className="rail-foot"><span className="rail-env"><i aria-hidden="true"></i>محیط محلی · کیمیای ماک</span></div>
    </aside>
    <div className="rail-scrim" onClick={()=>setNavOpen(false)} aria-hidden="true"></div>
    <div className="content main-col">
      <header className="bar topbar">
        <button type="button" className="nav-burger" aria-label="باز کردن منو" aria-controls="rail" aria-expanded={navOpen} onClick={()=>setNavOpen(true)}>
          <svg className="ico" viewBox="0 0 24 24" aria-hidden="true" focusable="false"><path d="M4 7h16M4 12h16M4 17h16"/></svg>
        </button>
        <div className="topbar-crumb"><small>GoldSettle{data.role?' · '+roleNames[data.role]:''}</small><strong>{actions[tab]}</strong></div>
        <div className="topbar-tools">
          {(data.role==='owner' || data.role==='operator') && <MemberBell headers={headers} count={data.memberAlerts} onChanged={refresh}/>}
          {data.role && roleNames[data.role] && <span className="role-chip">{roleNames[data.role]}</span>}
          <span>{data.telegram==='offline'?'تلگرام آفلاین':data.telegram}</span>
          <button type="button" className="icon-btn" aria-label="تغییر روشنایی" title="تغییر روشنایی" onClick={toggleTheme}>{theme==='dark'?'☀':'☾'}</button>
        </div>
      </header>
      <div className="flow-ribbon" aria-label="وضعیت زنجیرهٔ تسویه"><div className="ribbon-inner">
        {ribbon.map((step, index) => <React.Fragment key={step.tab}>
          {index>0 && <span className="ribbon-sep" aria-hidden="true">←</span>}
          <button type="button" className={'ribbon-step'+(step.has?' has':'')} onClick={()=>go(step.tab)}>
            {step.text ? <><span>{step.label}</span><small>{step.text}</small></> : <><i>{step.value}</i><span>{step.label}</span></>}
          </button>
        </React.Fragment>)}
      </div></div>
    <main>
      <section className="hero"><div><h1>مرکز عملیات GoldSettle</h1><p>پیام تلگرام، دستور پرداخت و دو سند ماک در یک پرونده</p></div>{canOwn && <Button primary onClick={offline} disabled={busy}>بارگذاری نمونه آفلاین</Button>}</section>
      <div className="metrics">
        <article><span>گروه‌های متصل</span><strong>{fa.format(state.groups.length)} · {fa.format(customerCodes.length)} مشتری</strong></article>
        <article><span>پیام‌های نیازمند رسیدگی</span><strong>{fa.format(state.messages.filter(x=>['received','review','late','extra'].includes(x.status)).length)}</strong></article>
        <article><span>{state.orders.some(x=>x.quarantined)?'مانده ماک به همراه سوابق قرنطینه':'مانده دستورها'}</span><strong>{displayIrrInToman(orderTotal-paid)}</strong></article>
        <article><span>{state.entries.some(x=>x.quarantined)?'تسویه ماک به همراه سوابق قرنطینه':'تسویه ماک'}</span><strong>{displayIrrInToman(paid)}</strong></article>
      </div>
      {refreshError && <p className="error" role="alert">{refreshError}</p>}
      {(health.lastSafeError ?? health.error) && <p className="error" role="alert">دریافت تلگرام · {health.lastSafeError ?? health.error}</p>}
      <p className="note" role="status">{refreshError ? 'سلامت جاری دریافت نامشخص است' : readerLabel} · {backlog == null ? 'صف تحلیل: نامشخص' : backlog === 0 ? 'صف تحلیل خالی است' : `در صف تحلیل: ${fa.format(backlog)}`}</p>
      <p className="note">آخرین بررسی موفق تلگرام: {currentTime(health.lastPoll)} · آخرین رویداد دریافتی: {currentTime(health.receivedAt)} · آخرین پیام ذخیره‌شده: {currentTime(health.persistedAt)} · آخرین تحلیل: {currentTime(health.lastAnalysisAt)}</p>
      {error && <p className="error" role="alert">{error}</p>}
      {notice && <p className="note" role="status">{notice}</p>}
      {tab==='inbox' && <section className="panel"><div className="panel-head"><div><h2>صف پیام‌ها</h2><p>{data.model ? 'مدل محلی: '+data.model : 'مدل محلی تنظیم نشده و تفسیر متن با اپراتور است.'}</p></div>
        <label className="check"><input type="checkbox" checked={showAll} onChange={event=>setShowAll(event.target.checked)}/> نمایش پیام‌های تعیین وضعیت‌شده</label></div>
        {(canOwn || data.role==='operator') && <details className="padded">
          <summary>ورود دستی مدرک</summary>
          <form onSubmit={async event=>{
            event.preventDefault();
            const f=new FormData(event.currentTarget);
            const file=f.get('file');
            let contentBase64=null;
            if (file?.size) {
              if (file.size>8*1024*1024) {setError('فایل از ۸ مگابایت بزرگ‌تر است.');return;}
              try {
                contentBase64=await new Promise((resolve,reject)=>{
                  const reader=new FileReader();
                  reader.onload=()=>resolve(reader.result.split(',')[1]);
                  reader.onerror=reject;
                  reader.readAsDataURL(file);
                });
              } catch {setError('فایل قابل خواندن نیست.');return;}
            }
            void post('intake/manual',{chatId:digit(f.get('chatId')).trim(),customer:digit(f.get('customer')).trim(),
              source:f.get('source'),sentAt:parseDateTimeWithOffset(f.get('sentAt')) || digit(f.get('sentAt')).trim(),text:f.get('text'),contentBase64,
              mime:file?.type||null},'مدرک برای بررسی ثبت شد.',result=>openRow(result.id));
          }}>
            <div className="form-grid">
              <label>شناسهٔ گروه<input name="chatId" required/></label>
              <label>کد مشتری<input name="customer" required/></label>
              <label>منبع مدرک<input name="source" maxLength={250} required/></label>
              <label>زمان اصلی با اختلاف ساعت<input name="sentAt" dir="ltr" placeholder="۱۴۰۴/۱۰/۲۵ ۱۷:۵۵:۰۰+۰۳:۳۰" required/></label>
              <label>متن مدرک<textarea name="text" maxLength={16000}/></label>
              <label>اصل پیوست<input type="file" name="file"/></label>
            </div>
            <Button type="submit" disabled={busy}>ثبت برای بررسی</Button>
          </form>
        </details>}
        {queue.length ? <Table head={['پیام','مشتری','کانال / قالب','برداشت','وضعیت','اقدام']}>
          {[...queue].reverse().map(item=><tr key={item.id}><td><bdi>#{item.id}</bdi><small>{item.text.slice(0,55) || 'پیوست بدون شرح'}</small></td>
          <td>{item.customer}</td><td>{label(item.mode)} · {label(item.kind)}</td><td>{label(item.intent)}</td>
          <td><Tag value={item.status}/>{item.edited && <small>ویرایش‌شده</small>}</td><td><Button className="sm" onClick={()=>openRow(item.id)}>بررسی</Button></td></tr>)}</Table>:
          <p className="empty">برای شروع یک گروه متصل کنید یا نمونه آفلاین را بارگذاری کنید.</p>}
      </section>}
      {tab==='requests' && <ReceiveRequests requests={state.receiveRequests??[]} approvalsEnabled={data.receiveApprovalsEnabled} allocationEnabled={data.allocationEnabled}
        onAllocation={post} messages={state.messages} busy={busy} onChange={(id,input,done)=>post('receive-requests/'+id,input,'تغییر درخواست ثبت شد.',done)} onSource={openRow}/>}
      {tab==='orders' && <section className="panel"><div className="panel-head"><h2>دستورهای پرداخت</h2></div>
        {state.orders.length ? <Table head={['دستور','پرداخت‌کننده','معرفی‌کننده','سررسید','سهم رزرو','مانده','ارسال']}>
          {[...state.orders].reverse().map(item=><tr key={item.id}><td><bdi>GS-{item.id}</bdi></td><td>{item.payer}</td>
          <td>{item.receiver}</td><td>{formatPersianDate(item.day)}</td><td>{item.allocationToman ? item.allocationToman+' تومان' : money(item.amount)}</td>
          <td>{item.instructionStatus==='cancelled' ? money(0) : item.remainingToman!=null ? item.remainingToman+' تومان' : item.allocationToman && !item.paid ? item.allocationToman+' تومان' : money(Number(item.allocationToman ?? item.amount)-item.paid)}</td>
          <td><InstructionActions order={item} canOwn={canOwn} enabled={data.instructionDispatchEnabled} busy={busy}
            blocked={requestDispatchBlocked(item)} post={post}/></td></tr>)}</Table>:<p className="empty">دستوری ثبت نشده است.</p>}
        {!!state.entries.length && <><div className="panel-head"><h2>اسناد ماک</h2></div>
          <Table head={['پیام','کاهش بدهی','کاهش طلب','مبلغ','برگشت نتیجه']}>
          {state.entries.map(item=><tr key={item.messageId}><td>#{item.messageId}</td><td><bdi>{item.debtDoc}</bdi> · {item.debtor}</td><td><bdi>{item.creditDoc}</bdi> · {item.creditor}</td>
            <td>{money(item.amount)}</td><td>{item.evidenceChanged ? 'نیاز به بازبینی فیش' : item.quarantined ? 'قرنطینه · غیرقابل ارسال' : 'سابقهٔ تاریخی'}</td></tr>)}</Table></>}
      </section>}
      {tab==='customers' && canOwn && <Customers headers={headers} onChange={refresh} telegram={data.telegram} request={panelRequest}/>}
      {tab==='groups' && <section className="panel"><div className="panel-head"><div><h2>اتصال گروه‌ها</h2><p>اتصال بر پایه کد مشتری و شناسه ثابت گروه است.</p></div><span className="tag">{state.owner?'اپراتور ثبت شده':'اپراتور ثبت نشده'}</span></div>
        <div className="padded">{!state.owner && <p className="note">در حالت تلگرام، فرمان خصوصی اپراتور را از پنجره اجرا بگیرید.</p>}
          <div className="cards">{customerCodes.map(customer=>{
            const connected = state.groups.filter(group=>group.customer===customer && (!state.bindings || state.bindings.some(binding=>String(binding.chatIdText??binding.chatId)===String(group.chatIdText??group.chatId) && !binding.revokedAt)));
            return <article key={customer} className={connected.length ? 'wide-card' : undefined}><h3>مشتری {customer}</h3>
            {connected.map(group=><div key={group.chatIdText??group.chatId}>
              <p>{group.title || 'گروه متصل'} · <bdi>{group.chatIdText??group.chatId}</bdi></p>
              <p>اعضای ثبت‌شده: {(group.memberIds??group.members.map(String)).join('، ') || '—'}</p>
              <ConnectedGroup customer={customer} group={group} headers={headers} canOwn={canOwn} post={post} busy={busy} refresh={refresh}/>
            </div>)}
            {canOwn && <form noValidate onSubmit={event=>{event.preventDefault();const f=new FormData(event.currentTarget);const chatId=String(f.get('chatId') ?? '');void post('link',{customer,chatId},'',result=>setLink({customer,code:result.code}));}}>
              <label>شناسه عددی گروه<input name="chatId" inputMode="text" dir="ltr"/></label>
              <Button primary type="submit" disabled={!state.owner||busy}>ساخت کد اتصال</Button>
            </form>}
          </article>;})}</div>
          {link && <p className="note">برای مشتری {link.customer}، با حساب مالک این فرمان را در گفت‌وگوی خصوصی با ربات بفرستید. کد پنج دقیقه اعتبار دارد.<br/><bdi><code>/bind {link.code}</code></bdi></p>}
        </div></section>}
      {tab==='dashboard' && <ManagerDashboard headers={headers} request={panelRequest}/>}
      {tab==='settlement' && <SettlementDay headers={headers} post={post} busy={busy} openRow={openRow}/>}
      {tab==='reviews' && <ReviewQueue headers={headers} state={state} initialMessage={selected} download={download}/>}
      {tab==='activity' && <section className="panel"><div className="panel-head"><h2>سابقه ارسال و دریافت</h2></div>
        {state.activity.length ? <Table head={['زمان تهران','عملیات','شناسه گروه','شناسه پیام','نتیجه']}>
        {[...state.activity].reverse().map((item,i)=><tr key={i}><td>{currentTime(item.at)}</td><td>{label(item.kind)}</td>
          <td><bdi>{item.chat??'—'}</bdi></td><td>{item.message??'—'}</td><td>{label(item.outcome)}</td></tr>)}</Table>:<p className="empty">رویدادی ثبت نشده است.</p>}</section>}
      {row && tab==='inbox' && <section className="panel detail"><div className="panel-head"><div><h2>پیام #{row.id} · مشتری {row.customer}</h2><p>{label(row.kind)} · زمان پیام {currentTime(row.sentAt)}{row.receivedAt && ' · زمان دریافت '+currentTime(row.receivedAt)}</p></div><Button onClick={()=>setSelected(null)}>بستن</Button></div>
        <div className="padded"><div className="two"><div><h3>اصل پیام</h3><pre>{row.text || 'بدون شرح'}</pre>{row.mode==='manual' && <p>منبع {row.source}</p>}
          {row.mediaState && <p>{row.mediaState==='pending' ? 'در صف دریافت اصل پیوست' : label(row.mediaState)}{row.retryAt && ' · '+currentTime(row.retryAt)}</p>}
          {row.mediaState==='failed' && !row.quarantined && <Button disabled={busy} onClick={()=>post('message/'+row.id+'/retry-original',{},'پیوست به صف دریافت برگشت.')}>دریافت دوبارهٔ اصل پیوست</Button>}{row.file && <Button onClick={()=>download(row.id)}>دریافت اصل پیوست</Button>}</div>
          <div><h3>برداشت و شواهد</h3><p>{row.hint || 'در انتظار بررسی'}</p>{row.kind==='text' && !row.quarantined && !row.edited &&
            ['review','ignored'].includes(row.status) &&
            <Button disabled={busy} onClick={()=>post('message/'+row.id+'/analyse',{},'نتیجه تحلیل به‌روز شد.')}>{busy?'در حال پردازش…':'تحلیل دوباره متن'}</Button>}{row.raw && <pre dir="auto">{row.raw}</pre>}
          {proposal && <ProposalDetails key={row.id} proposals={row.proposals}/>}
          {row.receiptReadings?.length>0 && <ReceiptDetails key={row.id} readings={row.receiptReadings}/>}
          {row.file && ['photo','document'].includes(row.kind) && !row.quarantined && !row.edited &&
            <Button disabled={busy} onClick={()=>post('message/'+row.id+'/analyse-receipt',{},'نسخهٔ خوانش ثبت شد.')}>خواندن دوباره فیش</Button>}
          </div></div>
          {row.quarantined && <p className="note">سابقه قرنطینه‌شده؛ صرفاً برای مشاهده و تطبیق.</p>}
          {row.edited && <p className="error">پیام ویرایش شده است. پیش از هر اقدام، نسخه جدید را در تلگرام بررسی کنید.</p>}
          {actions.requests && !state.receiveRequests?.some(request=>request.messageId===row.id) && !multipleSlipRegions && row.kind!=='voice' && !['pending','failed','retry'].includes(row.mediaState) && row.status==='review' && !row.quarantined && !row.edited && row.intent!=='receipt' && !['increase','cancel'].includes(row.intent) &&
            <OrderForm key={row.id} row={row} proposal={data.proposalFilling?proposal:null} draft={draft} onEdit={fields=>updateDraft(row.id,fields)} busy={busy}
              onSave={input=>post('receive-requests',input,'پیش‌نویس درخواست حساب ثبت شد.',()=>{setSelected(null);setTab('requests');})}/>}
          {state.receiveRequests?.some(request=>request.messageId===row.id) && <Button onClick={()=>setTab('requests')}>دیدن درخواست حساب</Button>}
          {!row.quarantined && !row.edited && (row.intent==='receipt' || row.receiptReadings?.length>0) && actions.reviews &&
            <Button onClick={()=>setTab('reviews')}>باز کردن صف بررسی فیش</Button>}
          {row.mode==='live' && !row.quarantined && !row.edited && row.status==='review' && <form className="entryform" onSubmit={event=>{
            event.preventDefault();const f=new FormData(event.currentTarget);
            void post('question',{messageId:row.id,text:f.get('question')},'پرسش در پاسخ به پیام اصلی ارسال شد.');
          }}><h3>درخواست توضیح از فرستنده</h3><div className="form-grid"><label>پرسش اپراتور<input required maxLength={500} name="question" placeholder="مثلاً مبلغ کامل و واحد را تأیید می‌کنید؟" value={draft.question??''} onChange={event=>updateDraft(row.id,{question:event.target.value})}/></label></div>
          {data.proposalFilling && proposal?.question && <Button disabled={busy} onClick={()=>updateDraft(row.id,{question:proposal.question})}>استفاده از پرسش پیشنهادی</Button>}
          <Button type="submit" disabled={busy}>ارسال پرسش به همان گروه</Button></form>}
          {['increase','cancel'].includes(row.intent) && <p className="note">افزایش مبلغ و لغو در صف بررسی می‌مانند و مانده را خودکار تغییر نمی‌دهند.</p>}
        </div></section>}
    </main></div>
  </div>;
}

function fields(data,names,normalize=digit) {
  return Object.fromEntries(names.map(name=>[name,normalize(data.get(name)).trim()]));
}
function ProposalDetails({proposals}) {
  const [historical,setHistorical] = useState(null);
  const proposal = proposals.find(item=>item.version===historical) ?? proposals.at(-1);
  const fieldLabels = {intentQuote:'نوع پیام', amountRaw:'مبلغ', destinationRaw:'مقصد', owner:'نام صاحب حساب', dueDate:'سررسید', reference:'مرجع'};
  const sourceLabels = {message:'پیام', transcript:'رونویسی صوت', ocr:'خوانش ماشینی'};
  return <div>
    {proposals.length>1 && <label>نسخهٔ برداشت<select value={historical??''} onChange={event=>setHistorical(event.target.value?Number(event.target.value):null)}>
      <option value="">آخرین نسخه ({proposals.at(-1).version})</option>
      {proposals.slice(0,-1).map(item=><option key={item.version} value={item.version}>{item.version}</option>)}
    </select></label>}
    <p>{label(proposal.intent)}{proposal.amountRaw && <> · <bdi>{proposal.amountRaw}</bdi></>}{proposal.dueDate && <> · <bdi>{formatPersianDate(proposal.dueDate)}</bdi></>}</p>
    {proposal.outcome!=='parsed' && <p>{proposal.hint}</p>}
    {proposal.evidence.length>0 && <ul>{proposal.evidence.map(item=><li key={item.field}>{fieldLabels[item.field]} ({sourceLabels[item.source]}) · <bdi>{item.quote}</bdi></li>)}</ul>}
    {proposal.question && <p>{proposal.question}</p>}
  </div>;
}
function ReceiptDetails({readings}) {
  const [selected,setSelected] = useState(null);
  const reading = readings.find(item=>item.version===selected) ?? readings.at(-1);
  const irr = value => value == null ? 'نامشخص' : fa.format(BigInt(value))+' ریال';
  const outcomes = {review:'در صف بررسی',unsupported:'قالب پشتیبانی نمی‌شود',unavailable:'ابزار محلی در دسترس نیست',
    unreadable:'خواندن فایل ممکن نبود',timeout:'زمان خواندن پایان یافت',disabled:'خوانش غیرفعال است'};
  const names = {amount:'مبلغ',amountWords:'مبلغ به حروف',fee:'کارمزد',tracking:'شماره پیگیری',reference:'مرجع',
    form:'شماره فرم',request:'شماره درخواست',transaction:'شناسه تراکنش',depositor:'نام واریزکننده',
    bank:'بانک',template:'نسخه قالب',time:'ساعت',date:'تاریخ',status:'وضعیت',destination:'مقصد',
    accountOwner:'صاحب حساب',clerk:'متصدی',method:'روش',unit:'واحد',unlabelled:'متن بدون برچسب',
    handwriting:'دست‌نویس', 'handwriting-candidate':'جوهر رنگی یا دست‌نویس احتمالی',qr:'QR'};
  return <section aria-label="شواهد فیش">
    {readings.length>1 && <label>نسخهٔ خوانش<select value={selected??''} onChange={event=>setSelected(event.target.value?Number(event.target.value):null)}>
      <option value="">آخرین نسخه ({readings.at(-1).version})</option>
      {readings.slice(0,-1).map(item=><option key={item.version} value={item.version}>{item.version}</option>)}
    </select></label>}
    <p>{outcomes[reading.outcome]} · بررسی اصل فایل با اپراتور است.</p>
    {reading.unavailable.length>0 && <p>ابزار در دسترس نبود <bdi>{reading.unavailable.join('، ')}</bdi></p>}
    {reading.pages.map(page=><section key={page.number}>
      <h4>صفحهٔ {fa.format(page.number)}</h4>
      {page.slips.map((slip,index)=><details key={slip.id}>
        <summary>ناحیهٔ {fa.format(index+1)} · {slip.uncertain.length>0?'شواهد نامطمئن':'نیازمند بازبینی'}</summary>
        <p>مختصات در تصویر صفحه <bdi dir="ltr">{slip.region.x}, {slip.region.y} · {slip.region.width} × {slip.region.height}</bdi></p>
        <p>مبلغ <bdi>{irr(slip.fields.amount)}</bdi> · کارمزد <bdi>{irr(slip.fields.fee)}</bdi></p>
        <p>شماره پیگیری <bdi>{slip.fields.tracking??'نامشخص'}</bdi> · نام واریزکننده <bdi>{slip.depositor??'نامشخص'}</bdi></p>
        {slip.uncertain.length>0 && <p>نامطمئن {slip.uncertain.map(key=>names[key]??key).join('، ')}</p>}
        {slip.evidence.length>0 && <ul>{slip.evidence.map((item,position)=><li key={position}>{names[item.label]??item.label}{item.source==='handwriting-candidate'?' (جوهر رنگی)':''} · <bdi>{item.raw}</bdi> · <bdi>{item.method}</bdi></li>)}</ul>}
      </details>)}
    </section>)}
  </section>;
}
function AccountFields({draft,onEdit}) {
  return <div className="form-grid">
    <label>نوع شناسه<select name="kind" value={draft.kind??'iban'} onChange={event=>onEdit({kind:event.target.value})}>
      <option value="iban">شبا</option><option value="card">کارت</option><option value="legacy">نمونهٔ قدیمی</option>
    </select></label>
    <label>شناسهٔ مقصد<input name="destination" value={draft.destination??''} onChange={event=>onEdit({destination:event.target.value,identifierSource:''})}/></label>
    <label>منشأ شناسه<input name="identifierSource" required value={draft.identifierSource??''} onChange={event=>onEdit({identifierSource:event.target.value})}/></label>
    <label>نام صاحب حساب<input name="actualOwner"/></label>
    <label>منشأ نام صاحب حساب<input name="ownerSource" required/></label>
    <label>بانک در مدرک معرفی<input name="bank"/></label>
  </div>;
}

function OrderForm({row,proposal,draft,onEdit,onSave,busy}) {
  const sample = row.mode==='sample';
  const proposed = {};
  if (proposal?.intent==='account') {
    const proposalSource = `پیشنهاد نسخهٔ ${proposal.version} از پیام ${row.id}`;
    if (Number.isSafeInteger(proposal.amountIrr) && proposal.amountIrr>0 && proposal.amountIrr%10===0) {
      proposed.amountToman = String(proposal.amountIrr/10);
      proposed.unit = 'toman';
      proposed.amountSource = proposalSource;
      proposed.unitSource = proposalSource;
    }
    const destination = proposal.destinationRaw??'';
    const normalized = digit(destination).replace(/[ -]/g,'');
    if (!proposal.missing.includes('destination') && (/^IR[0-9]{24}$/i.test(normalized) || /^[0-9]{16}$/.test(normalized) || /^DEMO-[0-9]{4}$/.test(destination))) {
      proposed.destination = destination;
      proposed.kind = /^IR/i.test(destination) ? 'iban' : /^DEMO-/.test(destination) ? 'legacy' : 'card';
      proposed.identifierSource = proposalSource;
    }
    if (proposal.dueDate) {proposed.day = proposal.dueDate;proposed.dueSource = proposalSource;}
  }

  return <form className="entryform" onSubmit={event=>{
    event.preventDefault();
    const f = new FormData(event.currentTarget);
    const fieldSources = Object.fromEntries([['amount',draft.amountSource],['unit',draft.unitSource],['due',draft.dueSource]]
      .filter(([,source])=>source));
    onSave({...fields(f,['kind','actualOwner','ownerSource','identifierSource','bank','unit','source'],String),fieldSources,
      messageId:row.id,sourceRevision:row.revision??0,identifier:f.get('destination'),due:f.get('day'),
      amount:f.get('amountToman'),minimum:f.get('minimum')||null,maximum:f.get('maximum')||null,
      split:f.has('split'),count:f.get('count')?number(f.get('count')):null,method:f.get('method')||null});
  }}>
    <h3>پیش‌نویس درخواست حساب</h3>
    <div className="form-grid">
      <label>مبلغ درخواست<input name="amountToman" inputMode="numeric" required value={draft.amountToman??(sample?'800000000':'')} onChange={event=>onEdit({amountToman:event.target.value,amountSource:null})}/></label>
      <label>واحد مبلغ<select name="unit" value={draft.unit??(sample?'toman':'')} onChange={event=>onEdit({unit:event.target.value,unitSource:null})} required>
        <option value="">انتخاب واحد</option><option value="toman">تومان</option><option value="irr">ریال</option>
      </select></label>
      <label>سررسید درخواست<PersianDateInput name="day" required value={draft.day??(sample?localDay():'')} onChange={day=>onEdit({day,dueSource:null})}/></label>
      <label>حداقل سهم (با واحد انتخابی)<input name="minimum" inputMode="numeric"/></label>
      <label>حداکثر سهم (با واحد انتخابی)<input name="maximum" inputMode="numeric"/></label>
      <label>تعداد سهم<input name="count" type="number" min="1"/></label>
      <label>روش انتقال<input name="method"/></label>
      <label>منشأ مبلغ، سررسید و حدود<input name="source" required/></label>
      <label>اجازهٔ تقسیم<input name="split" type="checkbox"/></label>
    </div>
    <AccountFields draft={{...(sample?{kind:'legacy',destination:'DEMO-4821'}:{}),...draft}} onEdit={onEdit}/>
    {Object.keys(proposed).length>0 && <Button disabled={busy} onClick={()=>onEdit(proposed)}>استفاده از مقادیر پیشنهادی</Button>}
    <Button primary type="submit" disabled={busy}>ثبت پیش‌نویس</Button>
  </form>;
}

const receiveFieldLabels = {amount:'مبلغ اولیه',unit:'واحد',due:'سررسید',split:'تقسیم',minimum:'حداقل',maximum:'حداکثر',count:'تعداد',method:'روش',increase:'افزایش'};
const receiveStatus = {draft:'پیش‌نویس', approved:'تأیید حساب', frozen:'ارسال تازه متوقف', cancelled:'لغوشده'};
function ReceiveRequests({requests,approvalsEnabled,allocationEnabled,onAllocation,messages,busy,onChange,onSource}) {
  return <section className="panel"><div className="panel-head"><h2>درخواست‌های حساب</h2></div>
    <div className="padded">{requests.length===0 && <p>درخواستی ثبت نشده است.</p>}
      {requests.map(request=><ReceiveRequest key={request.id} request={request} approvalsEnabled={approvalsEnabled}
        source={messages.find(message=>message.id===request.messageId)} busy={busy} onChange={onChange} onSource={onSource}
        allocationEnabled={allocationEnabled} onAllocation={onAllocation}/>)}
    </div>
  </section>;
}
function ReceiveRequest({request,approvalsEnabled,allocationEnabled,onAllocation,source,busy,onChange,onSource}) {
  const [draft,setDraft] = useState({});
  const increase = useRef(null);
  const fieldsUpdate = values=>setDraft(previous=>({...previous,...values}));
  const current = request.revisions.at(-1);
  const account = request.accounts.at(-1);
  const submit = (action,values,done)=>onChange(request.id,{action,expectedVersion:current.version,...values},done);
  return <article className="entryform">
    <h3>درخواست {fa.format(request.id)} · {receiveStatus[request.status]}</h3>
    <p>مشتری معرفی‌کننده <bdi>{request.introducingCustomer}</bdi> · مبلغ <bdi>{current.totalToman} تومان</bdi> · سررسید <bdi>{formatPersianDate(current.due)}</bdi></p>
    <details><summary>منشأ فیلدهای درخواست</summary><ul>
      {Object.entries(current.fieldInputs??{}).map(([field,input])=><li key={field}>
        {receiveFieldLabels[field]} · <bdi>{input.raw??'—'}</bdi> · {input.source}
      </li>)}
    </ul></details>
    <p>{current.limits.split?'تقسیم مجاز':'تقسیم غیرفعال'} · حداقل <bdi>{current.limits.minimumIrr??'—'}</bdi> ریال · حداکثر <bdi>{current.limits.maximumIrr??'—'}</bdi> ریال · تعداد <bdi>{current.limits.count??'—'}</bdi> · روش {current.limits.method??'—'}</p>
    <Button onClick={()=>onSource(request.messageId)}>دیدن پیام منبع</Button>
    {allocationEnabled && request.status==='approved' && <AllocationProposal key={current.version}
      requestId={request.id} method={current.limits.method} busy={busy} post={onAllocation}/>}
    <details open><summary>نسخه‌های حساب</summary>
      {request.accounts.map(version=><div key={version.version}>
        <p>نسخه {fa.format(version.version)} · <bdi>{version.mask}</bdi> · {version.complete?'قالب کامل':'ناقص یا نامعتبر'}</p>
        <p>صاحب حساب {version.actualOwner??'نامشخص'} · منشأ {version.ownerSource} · منشأ شناسه {version.identifierSource}</p>
        <p>بانک از شناسه {version.bank??'نامشخص'} · بانک در مدرک {version.reportedBank||'نامشخص'}</p>
      </div>)}
    </details>
    <details><summary>سابقهٔ مبلغ و محدودیت‌ها</summary>
      {request.revisions.map(revision=><p key={revision.version}>نسخه {fa.format(revision.version)} · <bdi>{revision.totalIrr}</bdi> ریال · <bdi>{formatPersianDate(revision.due)}</bdi> · {currentTime(revision.at)}</p>)}
    </details>
    {!!request.notifications.length && <ul aria-label="بازبینی اعلان">{request.notifications.map(notice=><li key={notice.orderId}>
      دستور <bdi>GS-{notice.orderId}</bdi> · نسخه {fa.format(notice.accountVersion)} · {label(notice.status)} · در انتظار پیگیری
    </li>)}</ul>}
    {request.status!=='cancelled' && <>
      {request.status!=='frozen' && <form onSubmit={event=>{
        event.preventDefault();
        const form=event.currentTarget;
        const f=new FormData(form);
        const {deltaIrr,evidence}=fields(f,['deltaIrr','evidence'],String);
        if (increase.current?.deltaIrr!==deltaIrr || increase.current?.evidence!==evidence) increase.current={deltaIrr,evidence,key:crypto.randomUUID()};
        submit('increase',increase.current,()=>{increase.current=null;form.reset();});
      }}><label>افزایش، ریال<input name="deltaIrr" inputMode="numeric" required/></label><label>منشأ افزایش<input name="evidence" required/></label><Button disabled={busy} type="submit">ثبت افزایش</Button></form>}
      <details><summary>تغییر مقصد حساب</summary>
        {source?.edited && <p>منبع ویرایش شده است. پیش از ورود مقصد، نسخهٔ {fa.format(source.revision)} را در تلگرام بررسی کنید.</p>}
        <form onSubmit={event=>{
          event.preventDefault();
          const f=new FormData(event.currentTarget);
          submit('destination',{...fields(f,['kind','actualOwner','ownerSource','identifierSource','bank'],String),identifier:f.get('destination'),sourceRevision:source?.revision});
        }}><AccountFields draft={draft} onEdit={fieldsUpdate}/><Button disabled={busy} type="submit">ذخیرهٔ نسخهٔ تازه</Button></form>
      </details>
      {approvalsEnabled && request.status!=='approved' && account.complete && account.actualOwner && account.bank && account.bank===account.reportedBank &&
        <details><summary>تأیید مستقل حساب</summary>
          <form onSubmit={event=>{
            event.preventDefault();
            submit('approve',fields(new FormData(event.currentTarget),['bankIdentifier','bankOwner','evidence'],String));
          }}>
            <label>شناسه در مدرک بانک<input name="bankIdentifier" required/></label>
            <label>صاحب حساب در مدرک بانک<input name="bankOwner" required/></label>
            <label>ارجاع مدرک بانک<input name="evidence" required/></label>
            <Button disabled={busy} type="submit">ثبت تأیید مستقل</Button>
          </form>
        </details>}
      <details><summary>لغو و توقف ارسال</summary>
        <form onSubmit={event=>{event.preventDefault();submit('freeze',fields(new FormData(event.currentTarget),['reason'],String));}}>
          <label>دلیل لغو<input name="reason" required/></label><Button className="danger" disabled={busy} type="submit">لغو درخواست</Button>
        </form>
      </details>
    </>}
  </article>;
}
const allocationReasons = {
  eligible:'واجد شرایط', manager_priority:'اولویت مدیر', fewest_instructions:'کمترین تعداد دستور در سررسید مؤثر',
  deadline:'سررسید گذشته', policy_stop:'توقف تخصیص', emergency_stop:'توقف اضطراری',
  policy_conflict:'تعارض سیاست', exclusive_payer:'خارج از انحصار پرداخت‌کننده',
  explicit_restriction:'شرط صریح مدیر نیازمند بررسی است', scope_or_version_changed:'اتصال یا نسخه تغییر کرده است',
  request_unavailable:'درخواست باز و تأییدشده نیست', request_limits:'خارج از محدودیت درخواست',
  snapshot_stale:'مانده منقضی', snapshot_unavailable:'مانده در دسترس نیست', snapshot_missing:'مانده ثبت نشده',
  snapshot_invalid:'نسخهٔ مانده نامعتبر', snapshot_disabled:'خواندن مانده غیرفعال', balance_unknown:'مانده نامشخص',
  balance_insufficient:'ظرفیت کمتر از حداقل سهم', reflection_unknown:'انعکاس ثبت نیازمند تطبیق است',
  ambiguous_destination:'مخاطب پرداخت‌کننده نیازمند تعیین است',
  request_filled:'ظرفیت این درخواست تکمیل شده است.', count_limit:'حداکثر تعداد سهم‌های این درخواست ثبت شده است.'
};
function AllocationProposal({requestId,method,busy,post}) {
  const [proposal,setProposal] = useState(null);
  const path = 'receive-requests/'+requestId+'/allocation-';
  return <details>
    <summary>پیشنهاد و رزرو سهم‌ها</summary>
    {method && <p>روش مصوب {method}</p>}
    <Button disabled={busy} onClick={()=>{
      setProposal(null);
      void post(path+'proposal',{method},'',result=>setProposal({...result,key:crypto.randomUUID()}));
    }}>محاسبهٔ پیشنهاد</Button>
    {proposal && <>
      <p>سررسید مؤثر <bdi>{formatPersianDate(proposal.due)}</bdi> · ظرفیت درخواست <bdi>{proposal.freeToman} تومان</bdi> · باقی‌مانده پس از رزرو پیشنهادی <bdi>{proposal.remainingToman} تومان</bdi></p>
      {proposal.shares.length>0 ? <Table head={['مشتری','سهم پیشنهادی','ظرفیت باقی‌ماندهٔ پرداخت‌کننده','دلیل انتخاب']}>
        {proposal.shares.map(share=><tr key={share.payer}>
          <td><bdi>{share.payer}</bdi></td><td><bdi>{share.amountToman} تومان</bdi></td>
          <td><bdi>{share.remainingToman} تومان</bdi></td><td>{allocationReasons[share.reason]}</td>
        </tr>)}
      </Table> : <p>{allocationReasons[proposal.reason] ?? 'سهم قابل رزرو پیدا نشد.'}</p>}
      <ul>{proposal.candidates.filter(candidate=>!proposal.shares.some(share=>share.payer===candidate.payer)).map(candidate=>
        <li key={candidate.payer}><bdi>{candidate.payer}</bdi> · {allocationReasons[candidate.reason] ?? candidate.reason}
          {candidate.remainingToman!==null && <> · <bdi>{candidate.remainingToman} تومان</bdi></>}</li>)}</ul>
      {proposal.planId && <Button primary disabled={busy} onClick={()=>post(path+'reservation',
        {planId:proposal.planId,versions:proposal.versions,key:proposal.key},
        'رزرو ثبت شد و دستورها در صف قرار گرفتند.',()=>setProposal(null))}>ثبت رزرو</Button>}
    </>}
  </details>;
}
const reviewFields = {bank:'بانک',method:'روش انتقال',amount:'مبلغ (ریال)',destination:'مقصد',
  date:'تاریخ بانک',time:'ساعت بانک (تهران)',tracking:'شماره پیگیری',depositor:'نام واریزکننده'};
const matchFields = { status:'وضعیت بانک',reference:'شماره مرجع بانک',transaction:'شناسهٔ تراکنش',
  formKind:'نوع فرم',template:'نسخهٔ فرم',instruction:'شمارهٔ دستور',accountOwner:'نام صاحب حساب' };
const reviewLabels = {
  matched:'تطبیق‌شده', duplicate_payment:'نسخهٔ تکراری پرداخت',
  non_payment_reported:'عدم واریز گزارش شده', bank_confirmation_conflict:'تضاد با وضعیت بانک', reported_unpaid:'عدم واریز گزارش شده', corrected:'اصلاح تأیید شد', successful:'موفق', pending_credited:'پایا یا ساتنا در انتظار', pending:'در انتظار', failed:'ناموفق',
  matching_disabled:'تطبیق متوقف است', evidence_required:'خوانش اصل فیش لازم است',
  incomplete:'مدرک کامل نیست', invalid_payment_fields:'فیلدهای پرداخت معتبر نیستند',
  bank_status:'وضعیت بانک واجد شرایط نیست', allocation_required:'سهم معتبر پیدا نشد',
  ambiguous_allocation:'بیش از یک سهم پیدا شد', claim_evidence_changed:'مدرک پرداخت ثبت‌شده تغییر کرده است',
  possible_duplicate:'احتمال تکرار؛ نیازمند بررسی', legacy_duplicate_review:'احتمال تکرار با سابقهٔ قبلی',
  day_closed:'روز تسویه بسته است', identifier:'شناسهٔ معتبر',

  open:'در صف', unreadable:'ناخوانا یا ناقص', readable:'خوانا', late:'ارسال دیرهنگام',
  cross_day_hold:'توقف در مرز ۱۸:۰۰', after_cutoff_review:'پرداخت بعد از مرز زمانی',
  post_close_extra:'مازاد پس از بستن روز', over_share:'بیش از سهم دستور', bank_date_conflict:'تاریخ بانک نیازمند بررسی',
  legacy_extra:'سابقهٔ اضافه‌واریزی', before_cutoff:'پرداخت قبل از مرز زمانی', unknown:'نامشخص', not_booked:'ثبت مالی نشده',
  rejected:'رد شد', reviewed_pending_validation:'بررسی‌شده، در انتظار اعتبارسنجی',
  evidence_requested:'مدرک درخواست شده', escalated:'ارجاع شده', follow_up:'نیازمند پیگیری',
  bank_reference:'شماره مرجع بانک', transaction_id:'شناسه تراکنش', claim:'برداشت از صف',
  save_field:'اصلاح', confirm_depositor:'تأیید واریزکننده', approve_substitute:'تأیید مرجع جایگزین',
  transfer:'واگذاری', recheck:'اجرای مجدد کنترل‌ها', request_evidence:'درخواست مدرک',
  escalate:'ارجاع', reject:'رد پرونده', operator:'اپراتور', unassigned:'بدون مسئول'
};
const reviewLabel = key => reviewLabels[key] ?? key ?? '—';
const reviewKey = item => JSON.stringify([item.messageId,item.slipId]);

const timingReasons = {
  BoundaryPending:'پرداخت در ۱۸:۰۰:۰۰', BoundaryPrecision:'دقت زمان بانک برای تعیین مرز کافی نیست',
  UnknownTime:'زمان بانک نامشخص', PostCloseExtra:'مازاد پس از بستن روز', AfterCutoffReview:'پرداخت پس از مرز زمانی',
  LateSubmission:'ارسال دیرهنگام', OverShare:'بیش از سهم دستور', BankDateConflict:'تاریخ بانک نیازمند بررسی'
};
const timingStatuses = {pending:'در انتظار واگذاری',claimed:'واگذارشده',awaitingEvidence:'در انتظار مدرک',
  decided:'تصمیم ثبت شده، در انتظار اثبات اقدام',closed:'بسته‌شده'};

function TimingCaseActions({item,post,busy,refresh}) {
  const targets = item.assignmentTargets ?? [];
  const submit = (event,action) => {
    event.preventDefault();
    const values = Object.fromEntries(new FormData(event.currentTarget));
    void post('settlement-day/cases/'+encodeURIComponent(item.id),
      {...values,action,expectedVersion:item.version},'گردش پرونده ثبت شد.',refresh);
  };
  return <details>
    <summary>گردش پرونده</summary>
    {item.disposition && <p>{item.disposition.value==='credit'?'پیشنهاد اعتبار':'ثبت تعیین تکلیف'} · {item.disposition.reason}</p>}
    {item.creditProposal && <p>پیشنهاد اعتبار در انتظار اعتبارسنجی</p>}
    {item.creditProposalStale && <p>مدرک پیشنهاد اعتبار تغییر کرده و به بررسی نیاز دارد.</p>}
    {item.finalReference && <p>مرجع نهایی اقدام <bdi>{item.finalReference}</bdi></p>}
    {item.actions?.length>0 && <ul>{item.actions.map(action=><li key={action.version}>
      <bdi>{action.actor}</bdi> · {currentTime(action.at)} · {action.reason}{action.proof && <> · {action.proof}</>}
    </li>)}</ul>}
    {targets.length>0 && <form onSubmit={event=>submit(event,'assign')}>
      <label>مسئول پرونده<select name="target" defaultValue={targets.includes(item.owner)?item.owner:targets[0]}>
        {targets.map(target=><option key={target} value={target}>{target}</option>)}
      </select></label>
      <label>دلیل واگذاری<input name="reason" maxLength={500} required/></label>
      <Button type="submit" disabled={busy}>واگذاری پرونده</Button>
    </form>}
    {item.canRequestEvidence && <form onSubmit={event=>submit(event,'request_evidence')}>
      <label>مدرک درخواستی و دلیل<input name="reason" maxLength={500} required/></label>
      <Button type="submit" disabled={busy}>ثبت درخواست مدرک</Button>
    </form>}
    {item.canDecide && <form onSubmit={event=>submit(event,'decide')}>
      <label>نوع تصمیم<select name="outcome" required defaultValue="">
        <option value="" disabled>انتخاب کنید</option>
        <option value="record">ثبت تعیین تکلیف</option>
        <option value="credit">پیشنهاد اعتبار برای اعتبارسنجی</option>
      </select></label>
      <label>دلیل تصمیم مدیر<input name="reason" maxLength={500} required/></label>
      <Button type="submit" disabled={busy}>ثبت تصمیم مدیر</Button>
    </form>}
    {item.canReturnToEvidence && <form onSubmit={event=>submit(event,'return_to_evidence')}>
      <label>دلیل بازگشت برای بررسی مدرک<input name="reason" maxLength={500} required/></label>
      <Button type="submit" disabled={busy}>بازگشت برای بررسی مدرک</Button>
    </form>}
    {item.canFinalize && <form onSubmit={event=>submit(event,'close')}>
      <label>مدرک اقدام<input name="proof" maxLength={500} required/></label>
      <label>مرجع نهایی اقدام<input name="finalReference" maxLength={500} required/></label>
      <label>دلیل بستن پرونده<input name="reason" maxLength={500} required/></label>
      <Button type="submit" disabled={busy}>بستن پرونده</Button>
    </form>}
  </details>;
}

function SettlementDay({headers,post,busy,openRow}) {
  const [view,setView] = useState(null);
  const [error,setError] = useState('');
  const [refresh,setRefresh] = useState(0);
  useEffect(()=>{
    const request = new AbortController();
    async function load() {
      try {
        const response = await fetch('/api/settlement-day',{headers,cache:'no-store',signal:request.signal});
        if (!response.ok) throw new Error('خواندن وضعیت بستن روز ممکن نیست.');
        const value = await response.json();
        if (!request.signal.aborted) {setView(value);setError('');}
      } catch (problem) {
        if (!request.signal.aborted) setError(problem.message);
      }
    }
    void load();
    const timer = setInterval(load,5000);
    return ()=>{clearInterval(timer);request.abort();};
  },[headers.Authorization,refresh]);

  const refreshView = () => setRefresh(value=>value+1);
  return <section className="panel">
    <div className="panel-head"><h2>بستن روز و موارد زمانی</h2></div>
    <div className="padded">
      {error && <p className="error" role="alert">{error}</p>}
      {view?.canClose && <>
        <p>برای تعطیلات، روز تسویه را با مسئول عملیات بررسی کنید.</p>
        <form className="entryform" onSubmit={event=>{
          event.preventDefault();
          const fields = Object.fromEntries(new FormData(event.currentTarget));
          if (!fields.day) {setError('تاریخ روز تسویه معتبر نیست.');return;}
          if (fields.day > view.today) {setError('روز تسویه نمی‌تواند بعد از امروز باشد.');return;}
          void post('settlement-day/close',fields,'بستن روز ثبت شد.',()=>setRefresh(value=>value+1));
        }}>
          <div className="form-grid">
            <label>روز تسویهٔ تهران<PersianDateInput name="day" required defaultValue={view.today}/></label>
            <label>ارجاع یا دلیل بستن<input name="evidence" required maxLength={500}/></label>
          </div>
          <Button type="submit" disabled={busy}>بستن روز</Button>
        </form>
        {view.closedDays.map(day=><details key={day.day}>
          <summary><bdi>{formatPersianDate(day.day)}</bdi> · بسته‌شده در {currentTime(day.closedAt)} · {fa.format(day.outstanding.length)} دستور دارای مانده</summary>
          <p>{day.evidence}</p>
          <ul>{day.outstanding.map(order=><li key={order.orderId}><bdi>GS-{order.orderId}</bdi> · {fa.format(BigInt(order.outstandingIrr))} ریال</li>)}</ul>
          <ul>{view.notices.filter(notice=>notice.day===day.day).map((notice,index)=>
            <li key={index}>{notice.kind==='close'?'اعلان بستن':'یادآوری'} · {label(notice.status)}</li>)}</ul>
        </details>)}
      </>}
      {view && (view.cases.length>0 ? <Table head={['مدرک','علت توقف','روز اصلی','زمان بانک','زمان ارسال','زمان دریافت','زمان بستن','مبلغ نگه‌داشته','روز جاری و سن','دستور مرتبط','مسئول و وضعیت']}>
        {view.cases.map(item=><tr key={item.id}>
          <td>{openRow && item.canOpenEvidence !== false
            ? <Button className="sm" onClick={()=>openRow(item.messageId)}>فیش {fa.format(item.messageId)}</Button>
            : <>فیش {fa.format(item.messageId)}</>}
            {item.evidence && <details><summary>{item.evidence}</summary><ul>
              {item.history?.map((observation,index)=><li key={index}>{currentTime(observation.recordedAt)} · {observation.evidence}
                {' · '}{timingReasons[observation.timing.reason] ?? observation.timing.reason}
                {' · '}<bdi>{observation.timing.bankTime ? toPersianDigits(observation.timing.bankTime) : '—'}</bdi></li>)}
            </ul></details>}
          </td>
          <td>{timingReasons[item.timing.reason] ?? 'نیازمند بررسی'}</td>
          <td><bdi>{formatPersianDate(item.originalDay??item.timing.due)}</bdi></td>
          <td><bdi>{[item.timing.bankDay ? formatPersianDate(item.timing.bankDay) : '', item.timing.bankTime ? toPersianDigits(item.timing.bankTime.slice(0,item.timing.precision==='minute'?5:8)) : ''].filter(Boolean).join(' ') || '—'}</bdi></td>
          <td>{currentTime(item.timing.sentAt)}</td><td>{currentTime(item.timing.ingestedAt)}</td><td>{currentTime(item.timing.closedAt)}</td>
          <td>{item.heldIrr ? fa.format(BigInt(item.heldIrr))+' ریال' : 'نامشخص'}</td>
          <td><bdi>{formatPersianDate(item.currentDay ?? view.today)}</bdi>{item.ageDays != null && <> · {fa.format(item.ageDays)} روز</>}</td>
          <td>{item.orderId == null ? '—' : <bdi>GS-{item.orderId}</bdi>}
            {item.receiveRequestId != null && <> · درخواست {fa.format(item.receiveRequestId)}</>}</td>
          <td>{timingStatuses[item.status] ?? item.status} · <bdi>{item.owner ?? 'بدون مسئول'}</bdi>
            {(item.assignmentTargets?.length>0 || item.canRequestEvidence || item.canDecide || item.canFinalize || item.actions?.length>0) &&
              <TimingCaseActions key={item.version} item={item} post={post} busy={busy} refresh={refreshView}/>}
          </td>
        </tr>)}
      </Table> : <p className="empty">مورد زمانی ثبت نشده است.</p>)}
      {view?.extraLedger.length>0 && <details>
        <summary>دفتر مازاد پس از بستن روز</summary>
        <Table head={['پرونده','مبلغ ریالی']}>
          {view.extraLedger.map(entry=><tr key={entry.caseId}><td><bdi>{entry.caseId}</bdi></td>
            <td>{entry.amountIrr ? fa.format(BigInt(entry.amountIrr)) : 'نامشخص'}</td></tr>)}
        </Table>
      </details>}
    </div>
  </section>;
}

const postingLabels = {
  ready:'آمادهٔ ثبت',submitted:'در انتظار استعلام دو مرجع',partial:'ثبت ناقص',unknown:'نتیجهٔ نامعلوم',
  verified:'دو مرجع تأیید شد',correctiveReview:'نیاز به تطبیق مالی'
};
const postingReasons = {
  posting_stopped:'ثبت مالی متوقف است',eligibility_changed:'شرایط پرداخت تغییر کرده است',
  unverified_readback:'مراجع یا اطلاعات مالی تطبیق ندارند',lookup_unresolved:'استعلام قطعی در دسترس نیست',
  acknowledgement_unresolved:'پاسخ ثبت نامعلوم است',fresh_balance_required:'ماندهٔ تازه لازم است',
  balance_insufficient:'ماندهٔ قابل استفاده کافی نیست',explicit_restriction:'شرط صریح مدیر اعمال شد',
  evidence_changed:'مدرک تغییر کرده است'
};

function PostingReview({item,submit,busy}) {
  return (item.postings??[]).map(posting=><section className="entryform" key={posting.paymentId}>
    <h4>ثبت مالی ماک · {postingLabels[posting.state]}</h4>
    {posting.reason && <p>{postingReasons[posting.reason]??reviewLabel(posting.reason)}</p>}
    <p>مبلغ {fa.format(BigInt(posting.amountIrr))} ریال{posting.openIrr!=null &&
      <> · ماندهٔ باز {fa.format(BigInt(posting.openIrr))} ریال</>}</p>
    <p>درخواست {posting.requestId} · دستور <bdi>GS-{posting.orderId}</bdi></p>
    {posting.delivery && <div>
      <p>خلاصهٔ تلگرام · {{pending:'در صف',sending:'در حال ارسال یا نیازمند تطبیق',sent:'ارسال شد',retry:'در انتظار تلاش مجدد',unknown:'نامعلوم، بررسی دستی',held:'متوقف'}[posting.delivery.state]}</p>
      <ol>{posting.delivery.attempts.map((a,i)=><li key={i}>{new Date(a.at).toLocaleString('fa-IR',{timeZone:'Asia/Tehran'})} · {{sent:'موفق',retry:'ناموفق',unknown:'نامعلوم',sending:'در حال ارسال'}[a.outcome]}</li>)}</ol>
      {posting.delivery.followUp && <strong>پیگیری خلاصهٔ قبلی لازم است</strong>}
    </div>}
    <p>مرجع اول <bdi>{posting.refA??'—'}</bdi> · مرجع دوم <bdi>{posting.refB??'—'}</bdi></p>
    <p>وصول مستقل بانک {{reported_unpaid:"عدم واریز گزارش شده",corrected:"اصلاح تأیید شد"}[posting.collectionStatus]??reviewLabel(posting.collectionStatus)}{posting.reconcile && " · تضاد با وضعیت بانک، نیازمند تطبیق"}</p>
    {posting.correctionState && <div>
      <p>عدم واریز گزارش شده · اصلاح مالی {postingLabels[posting.correctionState]}</p>
      {posting.correctionReason && <p>{postingReasons[posting.correctionReason]??reviewLabel(posting.correctionReason)}</p>}
      <p>مراجع اصلاح <bdi>{posting.correctionRefA??'—'}</bdi> · <bdi>{posting.correctionRefB??'—'}</bdi></p>
    </div>}
    {posting.canReport && <form onSubmit={event=>{
      event.preventDefault();
      const reason=new FormData(event.currentTarget).get('reason');
      void submit('payments/'+posting.paymentId+'/non-payment',{reason,expectedVersion:posting.version,evidence:new FormData(event.currentTarget).get('evidence')},'گزارش عدم واریز ثبت نشد.');
    }}>
      <label>مستند عدم واریز<input name="evidence" required maxLength={500}/></label>
      <label>دلیل گزارش عدم واریز<input name="reason" required maxLength={500}/></label>
      <Button type="submit" disabled={busy}>ثبت گزارش عدم واریز</Button>
    </form>}
  </section>);
}

const splitLabels = {verified:'دو مرجع تأیید شد',split_proposed:'در انتظار تأیید تقسیم',split_approved:'تقسیم تأیید شده',
  split_held:'متوقف برای بررسی',non_payment_reported:'عدم واریز گزارش شده',no_ordinary:'بدون مبلغ عادی'};

function SplitReview({item,submit,busy}) {
  const splits = item.splits ?? [];
  const previous = splits.at(-1);
  const gross = item.amountIrr;
  const remaining = item.splitRemainingIrr;
  function send(event,path,action,version) {
    event.preventDefault();
    const fields = Object.fromEntries(new FormData(event.currentTarget));
    if(action==='propose') {
      fields.ordinaryIrr = digit(fields.ordinaryIrr.trim());
      fields.extraIrr = digit(fields.extraIrr.trim());
    }
    void submit(path,{...fields,action,expectedVersion:version,slipId:item.slipId,reviewVersion:item.version});
  }
  return <>
    {remaining != null && gross && (!previous || previous.status==='split_held' && !previous.surplus) &&
      <form className="entryform" key={remaining} onSubmit={event=>send(event,'review/queue/'+item.messageId+'/split','propose',previous?.version??0)}>
        <h4>پیشنهاد تقسیم مبلغ</h4>
        <p>مبلغ کل {fa.format(BigInt(gross))} ریال · سقف عادی {fa.format(BigInt(remaining))} ریال</p>
        <div className="form-grid">
          <label>بخش عادی (ریال)<input name="ordinaryIrr" inputMode="numeric" defaultValue={remaining} required/></label>
          <label>بخش مازاد (ریال)<input name="extraIrr" inputMode="numeric" defaultValue={String(BigInt(gross)-BigInt(remaining))} required/></label>
          <label>دلیل پیشنهاد تقسیم<input name="reason" maxLength={500} required/></label>
        </div>
        <Button type="submit" disabled={busy}>ثبت پیشنهاد تقسیم</Button>
      </form>}
    {splits.map(split=><div className="entryform" key={split.paymentId}>
      <h4>{splitLabels[split.status]}</h4>
      <p>شناسهٔ پرداخت <bdi>{split.paymentId}</bdi> · مبلغ کل {fa.format(BigInt(split.grossIrr))} ریال</p>
      {split.timingCaseId && <p>پروندهٔ زمانی <bdi>{split.timingCaseId}</bdi></p>}
      <Table head={['بخش','مبلغ (ریال)','مرجع','وضعیت']}>
        {[['عادی',split.ordinaryIrr,split.ordinary],['مازاد',split.extraIrr,split.surplus]].map(([label,amount,portion])=>
          <tr key={label}><td>{label}</td><td>{fa.format(BigInt(amount))}</td>
            <td><bdi>{portion?.id??'—'}</bdi></td><td>{splitLabels[portion?.status??split.status]}</td></tr>)}
      </Table>
      <p>{split.reason}</p>
      {split.canApprove && <form onSubmit={event=>send(event,'payment-splits/'+split.paymentId,'approve',split.version)}>
        <label>دلیل تأیید تقسیم<input name="reason" maxLength={500} required/></label>
        <Button type="submit" disabled={busy}>تأیید تقسیم</Button>
      </form>}
      {split.canReport && <form onSubmit={event=>send(event,'payment-splits/'+split.paymentId,'report_non_payment',split.version)}>
        <label>مستند عدم واریز<input name="evidence" required maxLength={500}/></label>
      <label>دلیل گزارش عدم واریز<input name="reason" maxLength={500} required/></label>
        <Button type="submit" disabled={busy}>ثبت گزارش عدم واریز</Button>
      </form>}
    </div>)}
  </>;
}

function ReviewQueue({headers,state,initialMessage,download}) {
  const [items,setItems] = useState([]);
  const [filter,setFilter] = useState('');
  const [selected,setSelected] = useState(null);
  const [error,setError] = useState('');
  const [busy,setBusy] = useState(false);
  const loaded = useRef(0);
  const cropRequest = useRef(0);
  const [crops,setCrops] = useState([]);
  const item = items.find(row=>reviewKey(row)===selected) ??
    (!selected && initialMessage ? items.find(row=>row.messageId===initialMessage) : null);
  const source = state.messages.find(row=>row.id===item?.messageId);
  const comparison = item?.match?.comparison;

  async function load(query, signal) {
    const id = ++loaded.current;
    try {
      const response = await fetch('/api/review/queue?'+query,{headers,cache:'no-store',signal});
      if (!response.ok) throw new Error('خواندن صف بررسی ممکن نیست.');
      const rows = await response.json();
      if (id===loaded.current) setItems(rows);
    } catch (problem) {
      if (id===loaded.current && !signal?.aborted) setError(problem.message);
    }
  }

  useEffect(()=>{
    const request = new AbortController();
    const update = ()=>load(filter,request.signal);
    update();
    const timer = setInterval(update,5000);
    return ()=>{clearInterval(timer);request.abort();++loaded.current;};
  },[filter]);

  useEffect(()=>{
    setCrops([]);
    return ()=>{++cropRequest.current;};
  },[item?.messageId,item?.slipId,item?.version,comparison?.messageId,comparison?.slipId,comparison?.version]);
  useEffect(()=>()=>{crops.forEach(crop=>URL.revokeObjectURL(crop));},[crops]);

  async function preview() {
    const request = ++cropRequest.current;
    try {
      const regions = comparison?.cropAvailable ? [item,comparison] : [item];
      const blobs=[];
      for(const region of regions){
        if(request!==cropRequest.current)return;
        const args=new URLSearchParams({slipId:region.slipId,version:region.version});
        const result=await panelRequest('review/queue/'+region.messageId+'/crop?'+args,undefined,headers);
        if(!result.ok) throw new Error('برش این نسخه در دسترس نیست.');
        blobs.push(await result.blob());
      }
      if(request===cropRequest.current) setCrops(blobs.map(blob=>URL.createObjectURL(blob)));
    } catch(problem) {if(request===cropRequest.current) setError(problem.message);}
  }

  async function act(action,form) {
    setBusy(true);setError('');++loaded.current;
    const values=Object.fromEntries(new FormData(form));
    // Keep references and staff IDs exact strings and interpretation of dates explicit.
    const followUpAt=values.followUpAt && values.followUpAt+':00+03:30';
    const command={...values,slipId:item.slipId,expectedVersion:item.version,action,
      completeUnmappedReference:values.completeUnmappedReference==='on',
      orderId:values.orderId?Number(values.orderId):null,followUpAt:followUpAt||null};
    if (action==='save_field' && ['amount','date','time'].includes(values.field)) {
      const normalized = values.field==='date' ? parseDateInput(values.value) : digit(values.value);
      command.value = normalized || digit(values.value);
    }
    try {
      const result=await panelRequest('review/queue/'+item.messageId,JSON.stringify(command),headers);
      const body=await result.json().catch(()=>({}));
      if(!result.ok) throw new Error(body.error || 'عملیات صف مجاز نیست یا انجام نشد.');
      setSelected(reviewKey(body));
      setItems(previous=>previous.map(row=>reviewKey(row)===reviewKey(body)?body:row));
    } catch(problem) {setError(problem.message);}
    finally {await load(filter);setBusy(false);}
  }

  const paymentRetry = useRef(null);
  async function submitPaymentAction(path,command,errorMessage='عملیات تقسیم انجام نشد.') {
    setBusy(true);setError('');++loaded.current;
    const payload = JSON.stringify(command);
    if(paymentRetry.current?.path!==path || paymentRetry.current?.payload!==payload)
      paymentRetry.current={path,payload,key:crypto.randomUUID()};
    try {
      const body=JSON.stringify({...command,key:paymentRetry.current.key});
      const result=await panelRequest(path,body,headers);
      if(!result.ok) {
        const problem = await result.json().catch(()=>({}));
        throw new Error(problem.error||errorMessage);
      }
      paymentRetry.current=null;
    } catch(problem) {setError(problem.message);}
    finally {await load(filter);setBusy(false);}
  }

  const submit=(action)=>event=>{event.preventDefault();void act(action,event.currentTarget);};
  const workflow = ['request_evidence','escalate','follow_up','reject'];
  return <section className="panel">
    <div className="panel-head"><h2>صف بررسی فیش</h2></div>
    <div className="padded">
      {error && <p className="error" role="alert">{error}</p>}
      <form className="entryform" onSubmit={event=>{
        event.preventDefault();setError('');
        const query = new URLSearchParams();
        for (const [key,value] of new FormData(event.currentTarget)) if(value.trim())
          query.set(key,['group','amountIrr','owner'].includes(key)?digit(value.trim()):value.trim());
        setFilter(query.toString());
      }}>
        <div className="form-grid">
          <label>شناسهٔ گروه<input name="group"/></label><label>بانک<input name="bank"/></label>
          <label>مبلغ، ریال<input name="amountIrr" inputMode="numeric"/></label>
          <label>تاریخ بانک<PersianDateInput name="day"/></label>
          <label>علت یا وضعیت<select name="cause"><option value="">همه</option>
            {['unreadable','late','cross_day_hold','after_cutoff_review','post_close_extra','over_share','bank_date_conflict','evidence_requested','escalated','follow_up','reviewed_pending_validation','rejected']
              .map(value=><option key={value} value={value}>{reviewLabel(value)}</option>)}
          </select></label>
          <label>شناسهٔ مسئول یا بدون مسئول<input name="owner" placeholder="بدون مسئول"/></label>
        </div>
        <Button type="submit">پالایش صف</Button>
        <Button type="button" onClick={()=>{setFilter('');void load('');}}>بارخوانی همه</Button>
      </form>
      {items.length>0 ? <Table head={['پرونده','گروه / بانک','مبلغ','خوانایی','زمان پرداخت','مهلت تهران','وضعیت بررسی','مسئول']}>
        {items.map(row=><tr key={reviewKey(row)}>
          <td><Button className="sm" onClick={()=>{setSelected(reviewKey(row));setError('');}}>فیش {fa.format(row.messageId)}</Button></td>
          <td><bdi>{row.group}</bdi> · {row.bank??'—'}</td>
          <td>{row.amountIrr ? fa.format(BigInt(row.amountIrr))+' ریال' : '—'}</td>
          <td>{reviewLabel(row.readability)}</td><td>{reviewLabel(row.timing)}</td>
          <td>{currentTime(row.followUpAt??row.deadline)}</td><td>{reviewLabel(row.status)}</td>
          <td><bdi>{row.owner??'—'}</bdi></td>
        </tr>)}
      </Table> : <p className="empty">فیشی در این محدوده نیست.</p>}
      {item && <div className="entryform" key={reviewKey(item)}>
        <h3>فیش {fa.format(item.messageId)} · نسخهٔ مدرک {fa.format(item.sourceRevision)} / خوانش {fa.format(item.readingVersion)}</h3>
        <p>ثبت مالی {reviewLabel(item.booking)} · وصول بانک {reviewLabel(item.collection)}</p>
        <p>وضعیت {reviewLabel(item.status)} · پایان واگذاری {currentTime(item.claimExpires)}</p>
        {source?.text && <pre dir="auto">{source.text}</pre>}
        {source?.raw && <pre dir="auto">{source.raw}</pre>}
        {source?.file && <Button onClick={()=>download(item.messageId)}>دریافت اصل پیوست</Button>}
        {item.slipId!=='original' && <Button onClick={preview}>{comparison?.cropAvailable ? 'مقایسهٔ تصویر فیش‌ها' : 'نمایش تصویر برش'}</Button>}
        {crops.length > 0 && <div className="form-grid">{crops.map((crop,index)=>
          <img key={crop} src={crop} alt={index===0 ? 'تصویر ناحیهٔ فیش' : 'تصویر ناحیهٔ فیش مقایسه'} style={{maxWidth:'100%'}}/>)}</div>}
        {item.match && <div>
          <p>وضعیت بانک {reviewLabel(item.match.bankStatus)} · وصول مستقل بانک {reviewLabel(item.match.collectionStatus)}</p>
          {item.match.paymentId && <p>شناسهٔ پرداخت <bdi>{item.match.paymentId}</bdi></p>}
          {item.match.reasons.length > 0 && <ul>{item.match.reasons.map(reason=>
            <li key={reason}>{timingReasons[reason]??reviewLabel(reason)}</li>)}</ul>}
          {item.match.missing.length > 0 && <p>مدرک لازم برای {item.match.missing.map(field=>reviewFields[field]??matchFields[field]??reviewLabel(field)).join('، ')}</p>}
          {comparison && <Table head={['مدرک','بانک','مبلغ (ریال)','روز بانک','شناسه']}>
            {[[item.messageId,item.bank,item.amountIrr,item.day,item.match.identifier],
              [comparison.messageId,comparison.bank,comparison.amountIrr,comparison.day,comparison.tracking]]
              .map(([id,bank,amount,day,identifier],index)=><tr key={index}><td>فیش {fa.format(id)}</td>
                <td>{bank??'—'}</td><td><bdi>{amount??'—'}</bdi></td><td><bdi>{day ? formatPersianDate(day) : '—'}</bdi></td><td><bdi>{identifier??'—'}</bdi></td></tr>)}
          </Table>}
        </div>}
        <PostingReview item={item} submit={submitPaymentAction} busy={busy}/>
        <SplitReview item={item} submit={submitPaymentAction} busy={busy}/>
        {source?.receiptReadings?.length>0 && <ReceiptDetails readings={source.receiptReadings}/>}
        <p>نام در اصل <bdi>{item.originalDepositor??'نامشخص'}</bdi> · نام فعلی <bdi>{item.depositor??'نامشخص'}</bdi></p>
        <p>تأیید انسانی {item.depositorApproval ? <><bdi>{item.depositorApproval.actor}</bdi> · {currentTime(item.depositorApproval.at)} · {item.depositorApproval.source}</> : 'ثبت نشده'}</p>
        <p>{item.match?.identifierLabel ?? (item.substitute ? reviewLabel(item.substitute.label) : 'پیگیری')} <bdi>{item.tracking??'نامشخص'}</bdi></p>
        {Object.keys(item.fields).length>0 && <Table head={['فیلد','مقدار دستی','منبع']}>{Object.entries(item.fields).map(([field,entry])=>
          <tr key={field}><td>{reviewFields[field]??matchFields[field]}</td><td><bdi>{field==='date' ? formatPersianDate(entry.value) : entry.value}</bdi></td><td>{entry.source}</td></tr>)}</Table>}
        {item.history.length>0 && <details><summary>سابقهٔ بررسی و واگذاری</summary>
          <Table head={['عملیات','پیش از تغییر','پس از تغییر','منبع','دلیل','عامل','زمان']}>
            {item.history.map(event=><tr key={event.version}><td>{reviewLabel(event.action)} {reviewFields[event.field]}</td>
              <td><bdi>{event.field==='date' ? formatPersianDate(event.before) : reviewLabel(event.before)}</bdi></td><td><bdi>{event.field==='date' ? formatPersianDate(event.after) : reviewLabel(event.after)}</bdi></td>
              <td>{reviewLabel(event.source)}</td><td>{event.reason}</td><td><bdi>{event.actor}</bdi></td><td>{currentTime(event.at)}</td></tr>)}
          </Table>
        </details>}
        {item.canClaim && <form onSubmit={submit('claim')}><Button primary type="submit" disabled={busy}>برداشت فیش</Button></form>}
        {item.canEdit && <div key={item.version}>
          <form className="entryform" onSubmit={submit('save_field')}>
            <h4>اصلاح یک فیلد</h4>
            <div className="form-grid">
              <label>فیلد<select name="field">{Object.entries(item.match ? {...reviewFields,...matchFields} : reviewFields).map(([value,label])=><option key={value} value={value}>{label}</option>)}</select></label>
              <label>مقدار<input name="value" required maxLength={500}/></label>
              {item.match && <label>برچسب اصل شناسه<input name="label" maxLength={100}/></label>}
              <label>منبع مدرک<input name="source" required maxLength={500}/></label>
              <label>دلیل اصلاح<input name="reason" required maxLength={500}/></label>
            </div><Button type="submit" disabled={busy}>ذخیره اصلاح</Button>
          </form>
          {item.fields.depositor && <form className="entryform" onSubmit={submit('confirm_depositor')}>
            <input name="value" type="hidden" value={item.fields.depositor.value}/>
            <label>مدرک تأیید نام<input name="source" required maxLength={500}/></label>
            <label>دلیل تأیید نام<input name="reason" required maxLength={500}/></label>
            <Button type="submit" disabled={busy}>تأیید صریح نام واریزکننده</Button>
          </form>}
          {(item.match || !item.tracking || item.substitute) && <details><summary>مرجع جایگزین برای همین فیش</summary>
            <form onSubmit={submit('approve_substitute')}>
              <label>برچسب اصل<select name="label"><option value="bank_reference">شماره مرجع بانک</option><option value="transaction_id">شناسه تراکنش</option></select></label>
              <label>مقدار کامل<input name="value" required maxLength={500}/></label>
              <label>مدرک مرجع<input name="source" required maxLength={500}/></label>
              <label>دلیل استثنا<input name="reason" required maxLength={500}/></label>
              <label><input type="checkbox" name="completeUnmappedReference" required/> مرجع کامل است و فرم نگاشت مصوب ندارد</label>
              <Button type="submit" disabled={busy}>تأیید مرجع جایگزین</Button>
            </form></details>}
          <form className="entryform" onSubmit={submit('recheck')}>
            <label>دستور مرتبط<select name="orderId" defaultValue={item.orderId??''}>
              <option value="">هنوز پیوند ندارد</option>
              {(item.match ? [...new Set([...(item.matchInstructions??item.match.candidates),item.orderId].filter(Boolean))] :
                state.orders.filter(order=>!order.quarantined && !order.evidenceChanged && order.payer===item.customer && (
                  item.group==='0' ? order.payerChat==null : String(order.payerChat)===item.group)).map(order=>order.id))
                .map(id=><option key={id} value={id}>GS-{id}</option>)}
            </select></label>
            <label>دلیل اجرای دوباره کنترل‌ها<input name="reason" required maxLength={500}/></label>
            <Button primary type="submit" disabled={busy||!item.canSubmit}>ثبت بررسی و اجرای مجدد کنترل‌ها</Button>
          </form>
          <details><summary>پیگیری و واگذاری</summary>
            <form onSubmit={event=>{
              event.preventDefault();void act(new FormData(event.currentTarget).get('action'),event.currentTarget);
            }}>
              <label>اقدام<select name="action">{[...workflow,...(item.transferTargets.length?['transfer']:[])].map(value=>
                <option key={value} value={value}>{reviewLabel(value)}</option>)}</select></label>
              {item.transferTargets.length>0 && <label>مسئول بعدی<select name="target">{item.transferTargets.map(id=><option key={id}>{id}</option>)}</select></label>}
              <label>موعد پیگیری (تهران)<PersianDateTimeInput name="followUpAt" placeholder="۱۴۰۴/۱۰/۲۵ ۱۸:۰۰"/></label>
              <label>دلیل اقدام<input name="reason" required maxLength={500}/></label>
              <Button type="submit" disabled={busy}>ثبت اقدام</Button>
            </form>
          </details>
        </div>}
      </div>}
    </div>
  </section>;
}
createRoot(document.getElementById('root')).render(new URLSearchParams(location.search).has('customer-app') ? <CustomerApp/> : <App/>);
