import CustomerApp from './CustomerApp.jsx';
import React, { useEffect, useRef, useState } from 'react';
import { createRoot } from 'react-dom/client';
import './style.css';
import Customers from './Customers.jsx';
import ManagerDashboard from './ManagerDashboard.jsx';
import QueueWarningPanel from './QueueWarning.jsx';
import { PersianDateInput, PersianDateTimeInput } from './PersianDateInput.jsx';
import {
  formatPersianDate, parseDateInput, parseDateTimeWithOffset, toPersianDigits
} from './persianDate.js';

async function panelRequest(path,body,headers,method) {
  const verb=method ?? (body===undefined?'GET':'POST');
  const send=id=>fetch('/api/'+path,{method:verb,body,cache:'no-store',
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
  queue_warning:'هشدار عدم فعالیت صف', queue_warning_settings:'ثبت مدت هشدار صف',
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
// S-17 (AUTH-05): first-screen role selection offers exactly the five authorized roles; one
// selection per session, server-authorized only, no second role picker and no legacy key field.
const LOGIN_ROLES = ['owner', 'manager', 'operator', 'accountant', 'support'];
const loginRoleDescriptions = {
  owner: 'همهٔ بخش‌ها و عملیات حساس با تأیید مستقل',
  manager: 'داشبورد تسویه، فرمان سیاست، بستن روز',
  operator: 'صف پیام، درخواست‌ها، صف فیش، بستن روز، دستورها',
  accountant: 'صف پیام، دستورها، داشبورد',
  support: 'فقط دریافت وضعیت سلامت صف؛ بدون دسترسی به صفحه‌های پنل'
};
const authGenericError = 'اطلاعات احراز هویت معتبر نیست یا نشست منقضی شده است.';
const NAV_GROUPS = [
  {label:'گردش کار روزانه', items:['inbox','trades','requests','reviews','orders','creditor']},
  {label:'مدیریت و پایش', items:['settlement','groups','customers','staff','dashboard','authority','activity']}
];
const NAV_ICONS = {
  inbox: <><path d="M3 13h5l1.5 3h5L16 13h5"/><path d="M5 5h14l2 8v6H3v-6z"/></>,
  trades: <><path d="M4 7h16M4 12h10M4 17h7"/><circle cx="18" cy="15" r="3"/><path d="M18 13.5V15l1 .8"/></>,
  requests: <><path d="M6 3h9l4 4v14H6z"/><path d="M15 3v4h4"/><path d="M9 12h7M9 16h5"/></>,
  reviews: <><circle cx="11" cy="11" r="6.5"/><path d="m16 16 4.5 4.5"/><path d="M8.5 11l1.8 1.8 3.2-3.6"/></>,
  orders: <><rect x="3" y="6" width="18" height="12" rx="2"/><circle cx="12" cy="12" r="2.5"/><path d="M6 9v6M18 9v6"/></>,
  settlement: <><circle cx="12" cy="12" r="8.5"/><path d="M12 7v5l3.5 2"/></>,
  groups: <><circle cx="9" cy="8" r="3.2"/><path d="M3 20c0-3.3 2.7-5.5 6-5.5s6 2.2 6 5.5"/><circle cx="17" cy="9" r="2.4"/><path d="M17 14.5c2 .4 4 1.9 4 4.5"/></>,
  customers: <><rect x="3" y="5" width="18" height="15" rx="2"/><circle cx="9" cy="11.5" r="2.2"/><path d="M5.5 17c.6-1.8 2-2.7 3.5-2.7s2.9.9 3.5 2.7"/><path d="M15 10h3.5M15 13.5h3"/></>,
  staff: <><circle cx="9" cy="8" r="3"/><path d="M3 20c0-3.3 2.7-5.5 6-5.5s6 2.2 6 5.5"/><path d="M18 9v6M15 12h6"/></>,
  dashboard: <><path d="M4 20V10M10 20V4M16 20v-7M21 20H3"/></>,
  authority: <><path d="M12 3a6 6 0 0 0-6 6v4l-2 3h16l-2-3V9a6 6 0 0 0-6-6Z"/><path d="M10 20a2 2 0 0 0 4 0"/></>,
  activity: <><path d="M3 12h4l2.5-6 5 12 2.5-6h4"/></>,
  creditor: <><circle cx="12" cy="12" r="8.5"/><path d="M8.5 12h7M12 8.5c1.4 0 2.2.8 2.2 1.8s-.8 1.7-2.2 1.7-2.2.8-2.2 1.8.8 1.7 2.2 1.7"/></>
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
// C11U4 (Q-17 S-15 rev 4.4): member identity classification labels and the shared three-plane
// legend (design section 8.2). Classification and plane state are read-only projections of the
// C11D API; nothing here grants access on observation, leave or membership, and no credential is
// rendered (no username/password/passkey fields).
const memberTypeLabel = type => type==='staff' ? 'کارمند' : type==='representative' ? 'نمایندهٔ مشتری' : type==='customer' ? 'مشتری' : 'نامشخص';
const memberTypeClass = type => type==='staff' ? 'gold' : type==='representative' ? 'green' : type==='customer' ? 'accent' : '';
const memberRepresentativeLabel = status => status==='PENDING' ? 'در انتظار دسترسی' : status==='GRANTED' ? 'مجاز' : status==='REVOKED' ? 'لغو شده' : '—';
const memberPanelSourceLabel = source => source==='legacy-config' ? 'از پیکربندی' : source==='directory' ? 'دایرکتوری' : '—';
const memberConflictMessage = 'این عضو هم‌زمان در بیش از یک هویت ثبت شده است؛ تا رفع تعارض، دسترسی جدید اعطا نمی‌شود.';
const memberAccessNote = 'هیچ سطحی از سطح دیگری مجوز نمی‌گیرد.';
const memberPlaneList = [
  ['دسترسی گروه تلگرام', 'نقش گروهی و اجازهٔ فرستنده؛ فقط در همان گروه متصل اثر دارد.'],
  ['دسترسی پنل وب', 'حساب کاربر پنل با کلید دسترسی ۶۴ کاراکتری؛ نقش و دامنهٔ پنل.'],
  ['دسترسی اپ مشتری', 'حساب شبیه‌سازی‌شدهٔ مشتری؛ جدا از گروه و پنل.']
];
const memberPlaneNote = 'عضویت یا مشاهده در گروه هیچ دسترسی ایجاد نمی‌کند؛ هر دسترسی فقط با اقدام صریح مالک و تأیید مستقل در پنل اعطا یا لغو می‌شود.';
const memberIndicatorsText = member => {
  const ind = member?.indicators;
  if (!ind || typeof ind !== 'object') return '';
  const parts = [];
  if (ind.staff) {
    const source = member.panelAccount?.source === 'legacy-config' ? 'پیکربندی' : 'دایرکتوری';
    parts.push('کارمند ' + (ind.staffActive ? 'فعال' : 'غیرفعال') + ' (' + source + ')');
    if (member.panelAccount && member.panelAccount.role != null) parts.push('نقش پنل: ' + memberRoleLabel(member.panelAccount.role));
  }
  if (ind.representative) parts.push('نماینده: ' + memberRepresentativeLabel(member.representativeStatus));
  if (ind.customer) parts.push('پروفایل مشتری' + (member.customerCode ? ': ' + member.customerCode : ''));
  return parts.length ? parts.join(' · ') : 'بدون هویت';
};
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
  const [accessMember,setAccessMember]=useState(null);
  const [accessData,setAccessData]=useState(null);
  const [accessLoading,setAccessLoading]=useState(false);
  const [accessError,setAccessError]=useState('');
  const [staffMember,setStaffMember]=useState(null);
  const [staffForm,setStaffForm]=useState({telegramUserId:'', displayName:'', role:'manager', managerCustomers:[], managerGlobalEmergency:false});
  const [staffCustomers,setStaffCustomers]=useState([]);
  const [staffCustomersError,setStaffCustomersError]=useState('');
  const [staffError,setStaffError]=useState('');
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
  const closeAccess = () => { setAccessMember(null); setAccessData(null); setAccessError(''); setAccessLoading(false); };
  const openAccess = member => {
    setAccessMember(member); setAccessData(null); setAccessError(''); setAccessLoading(true);
    fetch('/api/groups/'+encodeURIComponent(chatId)+'/members/'+member.userId+'/access', {headers, cache:'no-store'})
      .then(async response=>{
        const value = await response.json().catch(()=>({}));
        if (!response.ok) throw new Error(value.error || 'خواندن سه سطح دسترسی ممکن نیست.');
        setAccessData(value);
      })
      .catch(error=>setAccessError(error.message))
      .finally(()=>setAccessLoading(false));
  };
  const changeRepresentativeAccess = (member, action, representativeId, expectedVersion) => {
    void post('groups/'+chatId+'/members/'+member.userId+'/representative-access',
      {action, representativeId, expectedVersion},
      action==='grant' ? 'دسترسی نماینده تأیید شد.' : 'دسترسی نماینده لغو شد.', ()=>{ closeAccess(); reloadMembers(); });
  };
  const openStaffAccount = member => {
    setStaffMember(member); setStaffError(''); setStaffCustomers([]); setStaffCustomersError('');
    setStaffForm({telegramUserId: String(member.userId), displayName: memberDisplayName(member), role:'manager', managerCustomers:[], managerGlobalEmergency:false});
    fetch('/api/customers?page=1&pageSize=100', {headers, cache:'no-store'})
      .then(async response=>{
        const value = await response.json().catch(()=>({}));
        if (!response.ok) throw new Error(value.error || 'خواندن فهرست مشتریان ممکن نیست.');
        setStaffCustomers(value.items ?? []);
      })
      .catch(error=>{ setStaffCustomers([]); setStaffCustomersError(error.message); });
  };
  async function submitStaffAccount() {
    if (!staffMember || busyNow) return;
    setStaffError('');
    const invalid = validateStaffForm(staffForm, 'create');
    if (invalid) { setStaffError(invalid); return; }
    setPanelBusy(true); setPanelError(''); setPanelNotice('');
    try {
      const body = {
        telegramUserId: digit(staffForm.telegramUserId).trim(),
        displayName: staffForm.displayName.trim(),
        role: staffForm.role,
        managerCustomers: staffForm.role === 'manager' ? staffForm.managerCustomers : [],
        managerGlobalEmergency: staffForm.role === 'manager' && !!staffForm.managerGlobalEmergency
      };
      const result = await panelRequest('staff', JSON.stringify(body), headers);
      const value = await result.json().catch(()=>({}));
      if (!result.ok) throw new Error(staffErrorText(value.error || 'ایجاد کاربر پنل انجام نشد.'));
      setPanelNotice('حساب پنل ایجاد و به عضو متصل شد. برای صدور کلید دسترسی به «کاربران و دسترسی پنل» بروید.');
      setStaffMember(null); reloadMembers(); void refresh?.();
    } catch (failure) { setStaffError(staffErrorText(failure.message)); }
    finally { setPanelBusy(false); }
  }

  const items = members?.items ?? [];
  const flaggedItems = items.filter(member => member.status==='left' && member.flaggedAt && !member.acknowledgedAt);
  const conflictItems = items.filter(member => member.conflict);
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
      <div className="subpanel member-legend" aria-label="راهنمای سه سطح دسترسی">
        <h4>سه سطح دسترسی جدا از هم</h4>
        <div className="form-grid two-col">
          {memberPlaneList.map(([label, text])=><p key={label}><span className="tag">{label}</span> {text}</p>)}
          <p className="help">{memberPlaneNote}</p>
        </div>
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
              <thead><tr><th>عضو</th><th>شناسهٔ عددی</th><th>وضعیت</th><th>نوع عضو</th><th>آخرین مشاهده</th><th>نقش فعلی</th><th>دسترسی فرستنده</th><th>اتصال مشتری</th><th>عملیات</th></tr></thead>
              <tbody>{items.map(member=>{
                const name = memberDisplayName(member);
                const flagged = member.status==='left' && member.flaggedAt && !member.acknowledgedAt;
                const conflict = !!member.conflict;
                const indicators = memberIndicatorsText(member);
                const currentRole = member.role ?? null;
                const rowRole = rowRoles[member.userId] ?? roleOptionValue(currentRole);
                return <tr key={member.userId} className={flagged ? 'is-warn' : ''}>
                  <td data-l="عضو"><span className="who"><span className="avatar" aria-hidden="true">{name.replace(/^@/,'').slice(0,1)}</span><span className="who-t"><b>{name}</b>{member.username ? <small><bdi dir="ltr">@{member.username}</bdi></small> : <small>بدون نام‌کاربری</small>}</span></span></td>
                  <td data-l="شناسهٔ عددی"><bdi dir="ltr" className="bdi-box">{member.userId}</bdi> <button type="button" className="sm" onClick={()=>copy(String(member.userId))}>کپی</button></td>
                  <td data-l="وضعیت">{flagged ? <span className="tag amber">خارج‌شده · نیازمند بررسی</span> : member.status==='present' ? <span className="tag green">حاضر</span> : member.status==='left' ? <span className="tag amber">خارج‌شده</span> : <span className="tag">نامشخص</span>}<small>منبع: {member.source}</small></td>
                  <td data-l="نوع عضو"><span className={'tag '+memberTypeClass(member.memberType)}>{memberTypeLabel(member.memberType)}</span>{conflict && <span className="tag amber member-conflict-tag" title={memberConflictMessage}>تعارض هویت</span>}{indicators && <small className="member-indicators">{indicators}</small>}</td>
                  <td data-l="آخرین مشاهده"><bdi>{currentTime(member.lastSeen)}</bdi></td>
                  <td data-l="نقش فعلی">{currentRole!=null ? <span className={'tag '+(currentRole===1||currentRole===2?'green':'')}>{memberRoleLabel(currentRole)}</span> : <span className="muted">بدون نقش</span>}</td>
                  <td data-l="دسترسی فرستنده">{member.senderAccess ? <span className="tag green">مجاز</span> : <span className="muted">غیرمجاز</span>}</td>
                  <td data-l="اتصال مشتری">{member.customerCode ? <bdi>{member.customerCode}</bdi> : <span className="muted">—</span>}{member.representativeStatus && <small>نماینده: {memberRepresentativeLabel(member.representativeStatus)}</small>}</td>
                  <td data-l="عملیات"><div className="actions-row">
                    {canOwn && !member.isBot ? <>
                      <select aria-label={'تعیین نقش '+name} name={'rowRole'+member.userId} value={rowRole} disabled={busyNow || conflict} onChange={event=>setRowRoles(previous=>({...previous,[member.userId]:event.target.value}))}>
                        <option value="">بدون نقش</option><option value="1">اپراتور</option><option value="2">حسابدار</option>
                      </select>
                      <button type="button" className="sm" disabled={busyNow || conflict} onClick={()=>assignRole(member)}>ثبت نقش</button>
                      <button type="button" className="sm" disabled={busyNow || conflict} onClick={()=>openCustomerLink(member)}>اتصال به مشتری…</button>
                      <button type="button" className="sm" disabled={busyNow || conflict} onClick={()=>openRepresentative(member)}>ثبت به‌عنوان نماینده</button>
                      {member.representativeStatus==='PENDING' && <button type="button" className="sm" disabled={busyNow || conflict} onClick={()=>changeRepresentativeAccess(member,'grant',member.representativeId,member.representativeVersion)}>تأیید دسترسی نماینده</button>}
                      {member.representativeStatus==='GRANTED' && <button type="button" className="danger sm" disabled={busyNow || conflict} onClick={()=>changeRepresentativeAccess(member,'revoke',member.representativeId,member.representativeVersion)}>لغو دسترسی نماینده</button>}
                      {member.representativeStatus==='REVOKED' && <button type="button" className="sm" disabled={busyNow || conflict} onClick={()=>openRepresentative(member)}>ثبت مجدد به‌عنوان نماینده</button>}
                      {member.memberType !== 'staff' && <button type="button" className="sm" disabled={busyNow || conflict} onClick={()=>openStaffAccount(member)}>ایجاد/اتصال حساب پنل</button>}
                      <button type="button" className="sm" onClick={()=>openAccess(member)}>نمایش سه سطح دسترسی</button>
                    </> : member.isBot ? <span className="muted">ربات · بدون امکان تعیین نقش</span> : <span className="muted">—</span>}
                  </div></td>
                </tr>;
              })}</tbody>
            </table></div>}
          {flaggedItems.map(member=><p className="note warn" key={member.userId}><span className="note-icon">◈</span>{memberDisplayName(member)} از گروه خارج شده است. خروج فقط علامت‌گذاری و اطلاع‌رسانی می‌شود؛ <strong>دسترسی به‌صورت خودکار لغو نشد</strong>.</p>)}
          {conflictItems.map(member=><p className="note warn member-conflict-note" key={'conflict-'+member.userId}><span className="note-icon">◈</span>{memberDisplayName(member)} · {memberConflictMessage}</p>)}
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
    {accessMember && <div className="modal-backdrop"><section className="panel modal-dialog member-access-dialog" role="dialog" aria-modal="true" aria-label="سه سطح دسترسی عضو">
      <h3>سه سطح دسترسی عضو</h3>
      <p className="help">{memberDisplayName(accessMember)} · <bdi dir="ltr">{accessMember.userId}</bdi> · {title}</p>
      {accessLoading && <p className="empty" role="status" aria-busy="true">در حال خواندن سه سطح دسترسی…</p>}
      {accessError && <p className="error" role="alert">{accessError} <button type="button" className="sm" onClick={()=>openAccess(accessMember)}>تلاش دوباره</button></p>}
      {accessData && <div className="member-access-cards">
        <article className="member-access-card" aria-label="دسترسی گروه تلگرام">
          <h4><span className="tag">دسترسی گروه تلگرام</span></h4>
          <dl className="member-access-kv">
            <dt>نقش گروه</dt><dd>{accessData.planes?.telegramGroup?.role != null ? <span className={'tag '+(accessData.planes.telegramGroup.role===1||accessData.planes.telegramGroup.role===2?'green':'')}>{memberRoleLabel(accessData.planes.telegramGroup.role)}</span> : <span className="muted">بدون نقش</span>}</dd>
            <dt>دسترسی فرستنده</dt><dd>{accessData.planes?.telegramGroup?.senderAccess ? <span className="tag green">مجاز</span> : <span className="muted">غیرمجاز</span>}</dd>
            <dt>وضعیت نماینده</dt><dd>{accessData.planes?.telegramGroup?.representativeStatus ? memberRepresentativeLabel(accessData.planes.telegramGroup.representativeStatus) : <span className="muted">نماینده نیست</span>}{accessData.planes?.telegramGroup?.membershipCurrent ? ' · عضویت این گروه جاری است' : ''}</dd>
            <dt>اتصال مشتری</dt><dd>{accessData.planes?.telegramGroup?.customerCode ? <bdi>{accessData.planes.telegramGroup.customerCode}</bdi> : <span className="muted">—</span>}</dd>
            <dt>وضعیت عضویت</dt><dd>{accessData.member?.status==='present' ? <span className="tag green">حاضر</span> : accessData.member?.status==='left' ? <span className="tag amber">خارج‌شده</span> : <span className="tag">نامشخص</span>}{accessData.member?.source && <small> · منبع: {accessData.member.source}</small>}</dd>
          </dl>
        </article>
        <article className="member-access-card" aria-label="دسترسی پنل وب">
          <h4><span className="tag">دسترسی پنل وب</span></h4>
          {accessData.planes?.webPanel?.linked ? <dl className="member-access-kv">
            <dt>حساب پنل</dt><dd>{accessData.planes.webPanel.displayName || '—'}</dd>
            <dt>نقش پنل</dt><dd><span className={'tag '+(accessData.planes.webPanel.role===0?'gold':'')}>{memberRoleLabel(accessData.planes.webPanel.role)}</span></dd>
            <dt>وضعیت</dt><dd>{accessData.planes.webPanel.active ? <span className="tag green">فعال</span> : <span className="tag amber">غیرفعال</span>}</dd>
            <dt>منبع</dt><dd>{memberPanelSourceLabel(accessData.planes.webPanel.source)}</dd>
            {Array.isArray(accessData.planes.webPanel.managerCustomers) && accessData.planes.webPanel.managerCustomers.length > 0 && <><dt>دامنهٔ مدیر</dt><dd>{accessData.planes.webPanel.managerCustomers.join('، ')}</dd></>}
            {accessData.planes.webPanel.managerGlobalEmergency && <><dt>دامنهٔ مدیر</dt><dd>همهٔ اضطراری</dd></>}
          </dl> : <p className="muted">حساب پنل متصل نیست</p>}
        </article>
        <article className="member-access-card" aria-label="دسترسی اپ مشتری">
          <h4><span className="tag">دسترسی اپ مشتری</span></h4>
          {accessData.planes?.customerApp?.simulationEnabled && (accessData.planes?.customerApp?.accounts ?? []).length > 0
            ? <ul className="member-access-app-list">{accessData.planes.customerApp.accounts.map(account => <li key={account.channelId + ':' + account.version}>
                <bdi dir="ltr">{account.channelId}</bdi> · {account.active ? <span className="tag green">فعال</span> : <span className="tag amber">غیرفعال</span>}
              </li>)}</ul>
            : <p className="muted">اپ مشتری برای این مشتری فعال نیست</p>}
          {(accessData.planes?.customerApp?.accounts ?? []).length > 0 && <p className="help">این سطح فقط خواندنی است؛ تغییر آن از این صفحه ممکن نیست.</p>}
        </article>
      </div>}
      <p className="note">{memberAccessNote}</p>
      <div className="form-actions">
        {canOwn && accessData && !accessData.member?.isBot && <>
          <button type="button" className="sm" disabled={busyNow || !!accessData.conflict} onClick={()=>{ closeAccess(); openCustomerLink(accessMember); }}>اتصال به مشتری…</button>
          <button type="button" className="sm" disabled={busyNow || !!accessData.conflict} onClick={()=>{ closeAccess(); openRepresentative(accessMember); }}>ثبت به‌عنوان نماینده</button>
          {accessData.planes?.telegramGroup?.representativeStatus==='PENDING' && <button type="button" className="sm" disabled={busyNow || !!accessData.conflict} onClick={()=>changeRepresentativeAccess(accessMember,'grant',accessData.planes.telegramGroup.representativeId,accessData.planes.telegramGroup.representativeVersion)}>تأیید دسترسی نماینده</button>}
          {accessData.planes?.telegramGroup?.representativeStatus==='GRANTED' && <button type="button" className="danger sm" disabled={busyNow || !!accessData.conflict} onClick={()=>changeRepresentativeAccess(accessMember,'revoke',accessData.planes.telegramGroup.representativeId,accessData.planes.telegramGroup.representativeVersion)}>لغو دسترسی نماینده</button>}
          {accessData.memberType !== 'staff' && <button type="button" className="sm" disabled={busyNow || !!accessData.conflict} onClick={()=>{ closeAccess(); openStaffAccount(accessMember); }}>ایجاد/اتصال حساب پنل</button>}
        </>}
        <button type="button" onClick={closeAccess}>بستن</button>
      </div>
    </section></div>}
    {staffMember && <div className="modal-backdrop"><section className="panel modal-dialog staff-dialog member-staff-dialog" role="dialog" aria-modal="true" aria-label="ایجاد/اتصال حساب پنل">
      <h3>ایجاد/اتصال حساب پنل</h3>
      <p className="help">{memberDisplayName(staffMember)} · <bdi dir="ltr">{staffMember.userId}</bdi> · حساب پنل با همین شناسهٔ تلگرام ساخته می‌شود؛ ایجاد نیازمند تأیید مستقل تلگرام است.</p>
      {staffError && <p className="error" role="alert">{staffError}</p>}
      <label htmlFor="member-staff-create-id">شناسهٔ عددی تلگرام</label>
      <input id="member-staff-create-id" name="memberStaffTelegramId" dir="ltr" inputMode="numeric" value={staffForm.telegramUserId}
        onChange={event=>setStaffForm(old=>({...old, telegramUserId:event.target.value}))}/>
      <label htmlFor="member-staff-create-name">نام نمایشی</label>
      <input id="member-staff-create-name" name="memberStaffDisplayName" maxLength={100} value={staffForm.displayName}
        onChange={event=>setStaffForm(old=>({...old, displayName:event.target.value}))}/>
      <label htmlFor="member-staff-create-role">نقش پنل</label>
      <select id="member-staff-create-role" name="memberStaffRole" value={staffForm.role}
        onChange={event=>setStaffForm(old=>({...old, role:event.target.value}))}>
        {staffRoleOptions.map(([value, title]) => <option key={value} value={value}>{title}</option>)}
      </select>
      <span className="help">مدیر برای داشبورد تسویه و سیاست‌هاست؛ دامنهٔ مشتریان را تعیین کنید.</span>
      {staffForm.role === 'manager' && <StaffScopeFields prefix="member-staff-create" form={staffForm} setForm={setStaffForm} customers={staffCustomers} customersError={staffCustomersError}/>}
      <p className="help">کلید دسترسی در این مرحله صادر نمی‌شود؛ پس از ایجاد، کلید دسترسی از صفحهٔ «کاربران و دسترسی پنل» صادر می‌شود.</p>
      <div className="form-actions">
        <button type="button" className="primary" disabled={busyNow} onClick={submitStaffAccount}>ایجاد کاربر</button>
        <button type="button" disabled={busyNow} onClick={()=>setStaffMember(null)}>انصراف</button>
      </div>
    </section></div>}
  </>;
}

// C11U3 (Q-17 S-14 rev 4.3): Groups & customer association UI. Single active group per customer
// (Q-36 revised), passive discovery, explicit Telegram-based independent approval for bind /
// disconnect / conflict resolution, and the preserved legacy (/bind + /discover) compatibility
// section. The server remains the authority for single-active, conflict and archive rules.
const groupConflictTypeLabels = {
  multi_active_bindings: 'چند اتصال فعال',
  multiple_group_rows: 'چند رکورد گروه',
  stale_channel_row: 'رکورد گروه آزادنشده'
};
const groupActiveExistsMessage = 'این مشتری در حال حاضر یک گروه متصل فعال دارد؛ ابتدا اتصال گروه فعلی را قطع کنید.';
const groupConflictExistsMessage = 'برای این مشتری تعارض اتصال گروه حل‌نشده وجود دارد؛ ابتدا تعارض را رفع کنید.';
const groupSourceLabel = source => source === 'my_chat_member' ? 'افزودن ربات'
  : source === 'group_message' ? 'پیام گروه'
  : source === 'chat_member' ? 'رویداد عضویت'
  : source === 'legacy' ? 'اتصال قدیمی' : (source || '—');
function groupCustomerName(customer) {
  return customer?.displayName || customer?.organizationName
    || [customer?.firstName, customer?.lastName].filter(Boolean).join(' ')
    || customer?.kimiaCode || '';
}

function GroupAccess({headers, refresh, post, busy, state, customerCodes, canOwn, appError, appNotice, refreshError}) {
  const [inventory,setInventory] = useState(null);
  const [loading,setLoading] = useState(true);
  const [loadError,setLoadError] = useState('');
  const [customers,setCustomers] = useState([]);
  const [customersError,setCustomersError] = useState('');
  const [reloadKey,setReloadKey] = useState(0);
  const [actionBusy,setActionBusy] = useState(false);
  const [notice,setNotice] = useState('');
  const [error,setError] = useState('');
  const [bindCustomer,setBindCustomer] = useState({});
  const [keepGroup,setKeepGroup] = useState({});
  const [customerSearch,setCustomerSearch] = useState('');
  const [memberGroup,setMemberGroup] = useState(null);
  const [link,setLink] = useState(null);
  const busyNow = busy || actionBusy;

  useEffect(()=>{
    let alive = true;
    setLoadError('');
    fetch('/api/groups/inventory', {headers, cache:'no-store'})
      .then(async response=>{
        const value = await response.json().catch(()=>({}));
        if (!alive) return;
        if (!response.ok) throw new Error(value.error || 'خواندن فهرست گروه‌ها ممکن نیست.');
        setInventory(value);
      })
      .catch(failure=>{ if (alive) setLoadError(failure.message || 'خواندن فهرست گروه‌ها ممکن نیست.'); })
      .finally(()=>{ if (alive) setLoading(false); });
    return ()=>{alive=false;};
  },[headers.Authorization, reloadKey]);

  useEffect(()=>{
    let alive = true;
    setCustomersError('');
    fetch('/api/customers?page=1&pageSize=100', {headers, cache:'no-store'})
      .then(async response=>{
        const value = await response.json().catch(()=>({}));
        if (!alive) return;
        if (!response.ok) throw new Error(value.error || 'خواندن فهرست مشتریان ممکن نیست.');
        setCustomers(value.items ?? []);
      })
      .catch(failure=>{ if (alive) { setCustomers([]); setCustomersError(failure.message || 'خواندن فهرست مشتریان ممکن نیست.'); } });
    return ()=>{alive=false;};
  },[headers.Authorization, reloadKey]);

  const reloadAll = () => { setReloadKey(key=>key+1); void refresh?.(); };
  const connected = inventory?.connected ?? [];
  const discovered = inventory?.discovered ?? [];
  const pendingChallenges = inventory?.pendingChallenges ?? [];
  const connectedByCustomer = new Map(connected.map(row=>[row.customerCode, row]));
  const conflictGroups = [];
  const conflictByCustomer = new Map();
  for (const entry of (inventory?.conflicts ?? [])) {
    let group = conflictByCustomer.get(entry.customerCode);
    if (!group) {
      group = { customerCode: entry.customerCode, customerName: entry.customerName || entry.customerCode,
        conflictVersion: entry.conflictVersion, types: [], activeBindings: entry.activeBindings ?? [],
        groupRows: entry.groupRows ?? [], blocksNewBinding: !!entry.blocksNewBinding };
      conflictByCustomer.set(entry.customerCode, group);
      conflictGroups.push(group);
    }
    if (entry.type && !group.types.includes(entry.type)) group.types.push(entry.type);
  }
  const activeCustomers = customers.filter(customer=>customer.status === 'ACTIVE');
  const searchText = customerSearch.trim().toLowerCase();
  const filteredCustomers = activeCustomers.filter(customer=>!searchText ||
    [customer.kimiaCode, customer.displayName, customer.organizationName, customer.firstName, customer.lastName, customer.mobile]
      .some(value=>value && String(value).toLowerCase().includes(searchText)));
  const customerBlockedReason = code => conflictByCustomer.has(code) ? groupConflictExistsMessage
    : connectedByCustomer.has(code) ? groupActiveExistsMessage : '';
  const customerOptionLabel = customer => {
    const base = customer.kimiaCode + ' · ' + (groupCustomerName(customer) || customer.kimiaCode);
    const activeGroup = connectedByCustomer.get(customer.kimiaCode);
    // A conflicting customer is blocked by the conflict rule first (server checks conflicts before active bindings).
    if (conflictByCustomer.has(customer.kimiaCode)) return base + ' — تعارض اتصال (ابتدا رفع تعارض)';
    if (activeGroup) return base + ' — قبلاً متصل: ' + (activeGroup.title || 'گروه متصل') + ' (ابتدا قطع اتصال)';
    return base;
  };
  const conflictPlan = group => {
    const keep = keepGroup[group.customerCode] ?? '';
    const activeIds = [...new Set(group.activeBindings.map(binding=>String(binding.chatId)))];
    const rowIds = [...new Set(group.groupRows.map(row=>String(row.chatId)))];
    const keepId = keep && activeIds.includes(keep) ? keep : '';
    return { keepId, revokeChatIds: activeIds.filter(id=>id !== keepId), archiveChatIds: rowIds.filter(id=>id !== keepId) };
  };
  const copy = async text => {
    const ok = await copyTextValue(text);
    if (ok) setNotice('کپی شد.');
    else setError('کپی خودکار ممکن نیست؛ مقدار را انتخاب و کپی کنید.');
  };
  const runAction = async (fn, successMessage) => {
    if (busyNow) return;
    setActionBusy(true); setError(''); setNotice('');
    try {
      const failure = await fn();
      if (failure) { setError(failure); return; }
      if (successMessage) setNotice(successMessage);
      reloadAll();
    } catch (failure) { setError(failure.message || 'عملیات انجام نشد.'); }
    finally { setActionBusy(false); }
  };
  const selectedCustomerFor = chatId => activeCustomers.find(customer=>String(customer.id) === String(bindCustomer[chatId] ?? ''));
  const bindGroup = row => {
    const customer = selectedCustomerFor(row.chatId);
    if (!customer) { setError('مشتری را انتخاب کنید.'); return; }
    const blocked = customerBlockedReason(customer.kimiaCode);
    if (blocked) { setError(blocked); return; }
    void runAction(async ()=>{
      const result = await panelRequest('groups/' + encodeURIComponent(row.chatId) + '/binding', JSON.stringify({customerId: customer.id}), headers);
      const value = await result.json().catch(()=>({}));
      if (!result.ok) {
        if (result.status === 409) setReloadKey(key=>key+1);
        return value.error || 'اتصال گروه به مشتری انجام نشد.';
      }
      setBindCustomer(previous=>({...previous, [row.chatId]: ''}));
      return '';
    }, 'گروه به مشتری متصل شد.');
  };
  const disconnectGroup = row => {
    void runAction(async ()=>{
      const result = await panelRequest('binding/revoke', JSON.stringify({chatId: Number(row.chatId)}), headers);
      const value = await result.json().catch(()=>({}));
      if (!result.ok) return value.error || 'قطع اتصال انجام نشد.';
      return '';
    }, 'اتصال گروه لغو و رکورد آن بایگانی شد.');
  };
  const resolveConflict = group => {
    const plan = conflictPlan(group);
    void runAction(async ()=>{
      const body = { conflictVersion: group.conflictVersion, keepChatId: plan.keepId || null,
        revokeChatIds: plan.revokeChatIds, archiveChatIds: plan.archiveChatIds, acknowledge: true };
      const result = await panelRequest('groups/conflicts/' + encodeURIComponent(group.customerCode) + '/resolve', JSON.stringify(body), headers);
      const value = await result.json().catch(()=>({}));
      if (!result.ok) {
        if (result.status === 409) setReloadKey(key=>key+1);
        return value.error || 'رفع تعارض اتصال گروه انجام نشد.';
      }
      setKeepGroup(previous=>({...previous, [group.customerCode]: ''}));
      return '';
    }, 'تعارض اتصال گروه رفع شد.');
  };
  const confirmPending = pending => {
    const customer = customers.find(item=>item.kimiaCode === pending.customerCode);
    if (!customer) { setError('مشتری موردنظر یافت نشد.'); return; }
    void runAction(async ()=>{
      const result = await panelRequest('customers/' + encodeURIComponent(customer.id) + '/groups/discovery/' + encodeURIComponent(pending.discoveryId) + '/confirm', JSON.stringify({}), headers);
      const value = await result.json().catch(()=>({}));
      if (!result.ok) return value.error || 'تأیید اتصال گروه انجام نشد.';
      return '';
    }, 'گروه به مشتری متصل شد.');
  };

  const inventoryState = inventory ? 'ready' : loadError ? 'error' : 'loading';
  const head = <div className="page-head">
    <div>
      <div className="eyebrow">مدیریت و پایش</div>
      <h1>گروه‌ها و اتصال مشتری</h1>
      <p className="lede">اتصال گروه‌های تلگرام به مشتری، مشاهدهٔ گروه‌های شناسایی‌شده و قطع اتصال — همه از پنل.</p>
    </div>
    <span className="pill gold">{inventory?.botUsername ? `ربات: @${inventory.botUsername}` : 'ربات: آفلاین'}</span>
  </div>;

  if (memberGroup) return <section className="groups-screen" aria-label="گروه‌ها و اتصال مشتری" data-inventory={inventoryState}>
    {head}
    {error && <p className="error" role="alert">{error}</p>}
    {notice && <p className="note" role="status">{notice}</p>}
    <div className="form-actions"><button type="button" onClick={()=>setMemberGroup(null)}>بازگشت به فهرست گروه‌ها</button></div>
    <ConnectedGroup key={memberGroup.chatId} customer={memberGroup.customerCode}
      group={{chatId: memberGroup.chatId, chatIdText: memberGroup.chatId, title: memberGroup.title}}
      headers={headers} canOwn={canOwn} post={post} busy={busy} refresh={refresh}/>
  </section>;

  return <section className="groups-screen" aria-label="گروه‌ها و اتصال مشتری" data-inventory={inventoryState}>
    {head}
    <p className="note"><span className="note-icon">◈</span>افزودن ربات به گروه یک اقدام یک‌بارهٔ مدیر گروه در تلگرام است؛ بعد از افزودن، گروه به‌صورت خودکار در فهرست «گروه‌های شناسایی‌شده» ظاهر می‌شود و اتصال آن کاملاً از پنل انجام می‌شود. {inventory?.addToGroupUrl && <a href={inventory.addToGroupUrl} target="_blank" rel="noopener noreferrer">افزودن ربات به گروه</a>}{!inventory?.botUsername && ' ربات آفلاین است یا نام کاربری آن در دسترس نیست؛ اتصال گروه‌های شناسایی‌شده از پنل همچنان ممکن است.'}</p>
    <p className="note" role="status"><span className="note-icon">◈</span>هر مشتری فقط یک گروه متصل فعال دارد؛ هر گروه فقط به یک مشتری متصل می‌شود.</p>
    {error && <p className="error" role="alert">{error}</p>}
    {notice && <p className="note" role="status">{notice}</p>}
    {appError && <p className="error" role="alert">{appError}</p>}
    {appNotice && <p className="note" role="status">{appNotice}</p>}
    {refreshError && <p className="error" role="alert">{refreshError}</p>}
    {loading && !inventory && <p className="empty" role="status" aria-busy="true">در حال خواندن گروه‌ها…</p>}
    {loadError && <p className="error" role="alert">{loadError} <button type="button" onClick={()=>{setLoading(true);setLoadError('');setReloadKey(key=>key+1);}}>تلاش دوباره</button></p>}
    {inventory && <>
      <section className="panel groups-connected" aria-label="گروه‌های متصل">
        <div className="panel-head"><div><h2>گروه‌های متصل</h2><p>هر مشتری فقط یک گروه متصل فعال دارد؛ هر گروه در هر لحظه فقط به یک مشتری متصل است.</p></div></div>
        <div className="padded">
          {connected.length === 0
            ? <div className="empty-state"><strong>هنوز گروهی به مشتری متصل نشده است.</strong><p>ربات را به گروه اضافه کنید؛ سپس گروه در بخش «گروه‌های شناسایی‌شده» ظاهر می‌شود و از همین صفحه به مشتری متصل کنید.</p></div>
            : <>
              <div className="table"><table className="r-table">
                <thead><tr><th>مشتری</th><th>عنوان گروه</th><th>شناسهٔ گروه</th><th>نسخهٔ اتصال</th><th>زمان اتصال</th><th>اعضای مشاهده‌شده</th><th>عملیات</th></tr></thead>
                <tbody>{connected.map(row => <tr key={row.chatId} data-chat-id={row.chatId}>
                  <td data-l="مشتری"><bdi>{row.customerCode}</bdi> · {row.customerName || row.customerCode}{conflictByCustomer.has(row.customerCode) && <span className="tag amber" title={groupConflictExistsMessage}>تعارض اتصال</span>}</td>
                  <td data-l="عنوان گروه">{row.title || 'گروه متصل'}</td>
                  <td data-l="شناسهٔ گروه"><bdi dir="ltr" className="bdi-box">{row.chatId}</bdi> <button type="button" className="sm" onClick={()=>copy(row.chatId)}>کپی</button></td>
                  <td data-l="نسخهٔ اتصال">{fa.format(row.bindingVersion ?? 0)}</td>
                  <td data-l="زمان اتصال">{currentTime(row.boundAt)}</td>
                  <td data-l="اعضای مشاهده‌شده">{fa.format(row.observedMembers ?? 0)}</td>
                  <td data-l="عملیات"><div className="actions-row">
                    <button type="button" className="sm" onClick={()=>setMemberGroup({chatId: row.chatId, customerCode: row.customerCode, title: row.title || 'گروه متصل'})}>اعضای گروه و دسترسی</button>
                    <button type="button" className="danger sm" disabled={busyNow} onClick={()=>disconnectGroup(row)}>قطع اتصال</button>
                  </div></td>
                </tr>)}</tbody>
              </table></div>
              <p className="help">قطع اتصال، پیوند سامانه را لغو و رکورد گروه را با حفظ کامل سابقه بایگانی می‌کند؛ ربات از گروه تلگرام حذف نمی‌شود. پس از آن می‌توانید گروه دیگری به همین مشتری متصل کنید.</p>
            </>}
        </div>
      </section>
      {conflictGroups.length > 0 && <section className="panel groups-conflicts" aria-label="تعارض اتصال گروه">
        <div className="panel-head"><div><h2>تعارض اتصال گروه</h2><p>رکوردهای موجود به‌صورت خودکار حذف یا انتخاب نمی‌شوند؛ مالک باید تعارض را صریحاً رفع کند.</p></div></div>
        <div className="padded">
          <p className="note group-conflict-note" role="status"><span className="note-icon">◈</span>قاعده: هر مشتری فقط یک گروه متصل فعال دارد. رکوردهای موجود به‌صورت خودکار حذف یا انتخاب نمی‌شوند؛ مالک باید تعارض را صریحاً رفع کند. رفع تعارض فقط با اقدام صریح مالک و تأیید مستقل انجام می‌شود و گروه‌های کنارگذاشته‌شده با حفظ کامل سابقه بایگانی می‌شوند.</p>
          {conflictGroups.map(group => {
            const plan = conflictPlan(group);
            const keepOptions = [];
            const seenChats = new Set();
            for (const binding of group.activeBindings) {
              if (seenChats.has(binding.chatId)) continue;
              seenChats.add(binding.chatId);
              keepOptions.push({chatId: binding.chatId, title: binding.title || 'گروه متصل'});
            }
            return <div className="subpanel conflict-card" key={group.customerCode} data-customer-code={group.customerCode}>
              <h4><bdi>{group.customerCode}</bdi> · {group.customerName || group.customerCode} — {group.types.map(type=>groupConflictTypeLabels[type] ?? type).join('، ')}</h4>
              <p className="help">اتصال‌های فعال: {group.activeBindings.length === 0 ? 'هیچ اتصال فعالی نیست' : group.activeBindings.map(binding=>`${binding.title || 'گروه متصل'} · ${binding.chatId} · نسخهٔ ${fa.format(binding.version)}`).join(' — ')}</p>
              <p className="help">رکوردهای گروه: {group.groupRows.length === 0 ? '—' : group.groupRows.map(row=>`${row.title || 'گروه'} · ${row.chatId} · ${fa.format(row.memberCount ?? 0)} عضو${row.bound ? ' · متصل' : ' · بدون اتصال فعال'}`).join(' — ')}</p>
              <label>گروهی که متصل می‌ماند<select name="conflictKeep" value={plan.keepId} onChange={event=>setKeepGroup(previous=>({...previous,[group.customerCode]:event.target.value}))}>
                <option value="">هیچ‌کدام — همه بایگانی شود</option>
                {keepOptions.map(option=><option key={option.chatId} value={option.chatId}>{option.title} · {option.chatId}</option>)}
              </select></label>
              <p className="help">گروه‌های دیگر: لغو اتصال و بایگانی کامل (عنوان، اعضا، نقش‌ها و تاریخچه حفظ می‌شود).</p>
              <p className="help conflict-sets">اتصال‌های لغوشونده: <bdi dir="ltr">{plan.revokeChatIds.length ? plan.revokeChatIds.join('، ') : '—'}</bdi> · رکوردهای بایگانی‌شونده: <bdi dir="ltr">{plan.archiveChatIds.length ? plan.archiveChatIds.join('، ') : '—'}</bdi></p>
              <div className="actions-row"><button type="button" className="danger sm" disabled={busyNow} onClick={()=>resolveConflict(group)}>رفع تعارض با تأیید مستقل</button></div>
            </div>;
          })}
        </div>
      </section>}
      <section className="panel groups-discovered" aria-label="گروه‌های شناسایی‌شده (بدون اتصال)">
        <div className="panel-head"><div><h2>گروه‌های شناسایی‌شده (بدون اتصال)</h2><p>گروه‌هایی که ربات در آن‌ها افزوده شده یا پیامی دریافت کرده است — بدون ذخیرهٔ محتوای پیام.</p></div></div>
        <div className="padded">
          {customersError && <p className="error" role="alert">{customersError}</p>}
          {discovered.length === 0
            ? <div className="empty-state"><strong>گروه شناسایی‌نشده‌ای در انتظار اتصال نیست.</strong><p>برای شروع، ربات را به گروه تلگرام اضافه کنید؛ پس از دریافت اولین رویداد، اینجا نمایش داده می‌شود.</p></div>
            : <>
              <div className="form-grid two-col groups-bind-search">
                <label>جستجوی مشتری<input name="bindCustomerSearch" value={customerSearch} onChange={event=>setCustomerSearch(event.target.value)} placeholder="کد یا نام مشتری…"/></label>
                <p className="help">فقط مشتریان فعال در فهرست انتخاب هستند؛ مشتری متصل یا دارای تعارض غیرفعال است.</p>
              </div>
              <div className="table"><table className="r-table">
                <thead><tr><th>عنوان گروه</th><th>شناسهٔ گروه</th><th>وضعیت حضور ربات</th><th>منبع</th><th>اولین / آخرین مشاهده</th><th>عملیات</th></tr></thead>
                <tbody>{discovered.map(row => {
                  const selectedId = bindCustomer[row.chatId] ?? '';
                  const customer = activeCustomers.find(item=>String(item.id) === String(selectedId));
                  const blocked = customer ? customerBlockedReason(customer.kimiaCode) : '';
                  const disabled = busyNow || !row.currentlyMember || !customer || !!blocked;
                  return <tr key={row.chatId} data-chat-id={row.chatId}>
                    <td data-l="عنوان گروه">{row.title || 'گروه بدون عنوان'}</td>
                    <td data-l="شناسهٔ گروه"><bdi dir="ltr" className="bdi-box">{row.chatId}</bdi></td>
                    <td data-l="وضعیت حضور ربات">{row.currentlyMember ? <span className="tag green">ربات در گروه حاضر است</span> : <span className="tag amber">ربات خارج شده است</span>}</td>
                    <td data-l="منبع"><small>{groupSourceLabel(row.source)}</small></td>
                    <td data-l="مشاهده">{currentTime(row.firstSeen)}<small>آخرین: {currentTime(row.lastSeen)}</small></td>
                    <td data-l="عملیات">
                      <div className="actions-row bind-row">
                        <select name="bindCustomer" aria-label="مشتری" value={selectedId} disabled={busyNow || !row.currentlyMember} onChange={event=>setBindCustomer(previous=>({...previous,[row.chatId]:event.target.value}))}>
                          <option value="">انتخاب مشتری…</option>
                          {filteredCustomers.map(item=>{
                            const reason = customerBlockedReason(item.kimiaCode);
                            return <option key={item.id} value={String(item.id)} disabled={!!reason}>{customerOptionLabel(item)}</option>;
                          })}
                        </select>
                        <button type="button" className="primary sm" disabled={disabled} title={!row.currentlyMember ? 'ربات از گروه خارج شده است' : blocked || undefined} onClick={()=>bindGroup(row)}>اتصال به مشتری</button>
                      </div>
                      {blocked && <p className="error" role="alert">{blocked}</p>}
                      {!row.currentlyMember && <p className="help">ربات از این گروه خارج شده است؛ اتصال به مشتری ممکن نیست.</p>}
                    </td>
                  </tr>;
                })}</tbody>
              </table></div>
              <p className="help">اگر مشتری از قبل گروه متصل فعال داشته باشد، در فهرست انتخاب غیرفعال است و دکمهٔ «اتصال به مشتری» تا قطع اتصال گروه فعلی یا رفع تعارض کار نمی‌کند: «این مشتری در حال حاضر یک گروه متصل فعال دارد؛ ابتدا اتصال گروه فعلی را قطع کنید.»</p>
            </>}
        </div>
      </section>
      <section className="panel groups-pending" aria-label="درخواست‌های اتصال قدیمی">
        <div className="panel-head"><div><h2>درخواست‌های اتصال قدیمی</h2><p>این روش قدیمی همچنان کار می‌کند اما برای کار در پنل لازم نیست؛ قاعدهٔ یک گروه فعال برای هر مشتری در این مسیر هم اعمال می‌شود.</p></div></div>
        <div className="padded">
          {pendingChallenges.length === 0
            ? <p className="empty">درخواست اتصال قدیمی در انتظار نیست.</p>
            : <div className="table"><table className="r-table">
              <thead><tr><th>مشتری</th><th>وضعیت</th><th>گروه</th><th>شناسهٔ محفوظ</th><th>انقضا</th><th>عملیات</th></tr></thead>
              <tbody>{pendingChallenges.map(pending => {
                const customer = customers.find(item=>item.kimiaCode === pending.customerCode);
                const blocked = conflictByCustomer.has(pending.customerCode) ? groupConflictExistsMessage
                  : connectedByCustomer.has(pending.customerCode) ? groupActiveExistsMessage : '';
                const canConfirm = pending.state === 'observed' && pending.canConfirm && !!customer;
                return <tr key={pending.discoveryId} data-discovery-id={pending.discoveryId} data-customer-code={pending.customerCode}>
                  <td data-l="مشتری"><bdi>{pending.customerCode}</bdi>{customer ? ' · ' + groupCustomerName(customer) : ''}</td>
                  <td data-l="وضعیت">{pending.state === 'observed' ? <span className="tag green">گروه دیده شد؛ تأیید در پنل</span> : pending.state === 'expired' ? <span className="tag amber">منقضی</span> : <span className="tag">در انتظار فرمان در تلگرام</span>}</td>
                  <td data-l="گروه">{pending.title || '—'}</td>
                  <td data-l="شناسهٔ محفوظ"><bdi dir="ltr">{pending.maskedChatId || '—'}</bdi></td>
                  <td data-l="انقضا">{currentTime(pending.expires)}</td>
                  <td data-l="عملیات">
                    {pending.state === 'observed' && <button type="button" className="sm" disabled={busyNow || !canConfirm} title={!canConfirm ? (blocked || (customer ? 'تأیید اتصال در حال حاضر ممکن نیست.' : 'مشتری موردنظر یافت نشد.')) : undefined} onClick={()=>confirmPending(pending)}>تأیید اتصال</button>}
                    {pending.state === 'observed' && !canConfirm && <p className="help">{blocked || (customer ? 'تأیید اتصال در حال حاضر ممکن نیست.' : 'مشتری موردنظر یافت نشد.')}</p>}
                    {pending.state === 'pending' && <span className="help">فرمان /discover را در گروه بفرستید تا در پنل قابل تأیید شود.</span>}
                    {pending.state === 'expired' && <span className="help">کد منقضی شده است؛ فرمان تازه بسازید.</span>}
                  </td>
                </tr>;
              })}</tbody>
            </table></div>}
        </div>
      </section>
    </>}
    <section className="panel legacy-groups" aria-label="روش قدیمی اتصال گروه">
      <div className="panel-head"><div><h2>اتصال گروه‌ها</h2><p>روش قدیمی (/bind و /discover) برای سازگاری حفظ شده است؛ این کارت‌ها فهرست گروه‌های متصل نیستند و وضعیت واقعی اتصال فقط در بخش‌های بالا نمایش داده می‌شود.</p></div><span className="tag">{state.owner?'اپراتور ثبت شده':'اپراتور ثبت نشده'}</span></div>
      <div className="padded">{!state.owner && <p className="note">در حالت تلگرام، فرمان خصوصی اپراتور را از پنجره اجرا بگیرید.</p>}
        <div className="cards">{customerCodes.map(customer=>{
          const connectedGroups = state.groups.filter(group=>group.customer===customer && (!state.bindings || state.bindings.some(binding=>String(binding.chatIdText??binding.chatId)===String(group.chatIdText??group.chatId) && !binding.revokedAt)));
          return <article key={customer} className={connectedGroups.length ? 'wide-card' : undefined}><h3>مشتری {customer}</h3>
          <p className="help legacy-status">{connectedGroups.length ? 'گروه متصل طبق روش قدیمی' : 'بدون گروه متصل — فقط فرم ساخت کد اتصال قدیمی'}</p>
          {connectedGroups.map(group=><div key={group.chatIdText??group.chatId}>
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
      </div>
    </section>
  </section>;
}

// D01U (Q-17 S-02): trade registry, approval, valuation, obligation and mock posting UI.
// Server is authority for valuation/obligation/posting; the UI never computes the obligation due
// from the browser clock and offers no due input/override/rollover. Approved trades are final
// and immutable (Q-05): no edit/amend/cancel/delete controls after approval.
const tradeStatusLabels = {
  draft:'پیش‌نویس', pending_approval:'در انتظار تأیید', approved:'تأییدشده', valued:'ارزش‌گذاری‌شده',
  obligation_created:'تعهد ایجادشده', posting_pending:'در انتظار ثبت کیمیا', posted:'ثبت‌شده در کیمیا (ماک)',
  unknown:'نتیجهٔ ثبت نامعلوم', failed:'ثبت ناموفق', rejected:'ردشده'
};
const tradeStatusClasses = {
  pending_approval:'amber', approved:'green', valued:'gold', obligation_created:'gold',
  posting_pending:'amber', posted:'green', unknown:'amber', failed:'danger', rejected:'danger'
};
const tradeDirectionLabels = { CompanySale:'فروش شرکت', CompanyPurchase:'خرید شرکت' };
const tradeKindLabels = { InsideGanjineh:'داخل گنجینه', OutsideGanjineh:'خارج گنجینه' };
const tradeActionLabels = {
  create:'ثبت پیش‌نویس', edit:'ویرایش پیش‌نویس', submit:'ارسال برای تأیید', approve:'تأیید کارمند دیگر',
  reject:'رد', valuation:'ارزش‌گذاری', obligation:'ایجاد تعهد', posting:'ثبت در کیمیا (ماک)'
};
const tradeFinalStatuses = ['approved','valued','obligation_created','posting_pending','posted','unknown','failed'];
const tradeObligationSide = side => ({ receivable:'دریافتنی (شرکت)', payable:'قابل پرداخت (شرکت)' })[side] ?? side ?? '—';
const tradeDirectedSide = direction => direction === 'CompanySale' ? 'receivable' : 'payable';
const tradeWeightFormat = new Intl.NumberFormat('fa-IR', { minimumFractionDigits:2, maximumFractionDigits:2 });
const tradeWeightText = value => value == null ? '—' : tradeWeightFormat.format(Number(value) / 100) + ' گرم';
const tradeIrrText = value => value == null ? '—' : fa.format(Number(value)) + ' ریال';
const tradeTomanText = value => value == null ? '—' : displayIrrInToman(BigInt(value));
const tradeDueText = day => day ? formatPersianDate(day) + ' · ۱۸:۰۰ تهران' : '—';
const tradeTehranDay = value => {
  if (!value) return '';
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return '';
  return new Intl.DateTimeFormat('en-CA', { timeZone:'Asia/Tehran', year:'numeric', month:'2-digit', day:'2-digit' }).format(date);
};
const tradeDigits = value => digit(String(value ?? ''));
const tradeCleanAmount = value => tradeDigits(value).replace(/[,٬\s]/g, '');
const tradeCleanIdentifier = value => tradeDigits(value)
  .replace(/^[\s؜‎‏‪-‮⁦-⁩]+|[\s؜‎‏‪-‮⁦-⁩]+$/g, '');
const tradePositiveDigits = value => /^\d+$/.test(value) && /[1-9]/.test(value);
const tradeEmptyForm = { customer:'', direction:'', kind:'', amount:'', unit:'irr', moznea:'', ganjinehTradeId:'', source:'' };
const tradeEmptyFilters = { search:'', status:'', direction:'', kind:'' };

function tradeValidateForm(values) {
  const errors = {};
  if (!values.customer) errors.customer = 'مشتری موردنظر یافت نشد.';
  if (!values.direction) errors.direction = 'جهت معامله را انتخاب کنید.';
  if (!values.kind) errors.kind = 'نوع معامله را انتخاب کنید.';
  if (!values.unit) errors.unit = 'واحد مبلغ معامله را انتخاب کنید.';
  if (!tradePositiveDigits(tradeCleanAmount(values.amount))) errors.amount = 'مبلغ معامله باید مثبت باشد.';
  if (String(values.moznea ?? '').trim() !== '' && !tradePositiveDigits(tradeCleanAmount(values.moznea))) errors.moznea = 'مظنه باید مثبت باشد.';
  if (!String(values.source ?? '').trim()) errors.source = 'منشأ ثبت معامله لازم است.';
  const rawId = String(values.ganjinehTradeId ?? '').trim();
  if (rawId !== '') {
    const gid = tradeCleanIdentifier(rawId);
    if (gid.length === 0 || gid.length > 128 || /[\s؜‎‏‪-‮⁦-⁩]/.test(gid) ||
      [...gid].some(c => c.charCodeAt(0) < 32 || c.charCodeAt(0) === 127)) errors.ganjinehTradeId = 'شناسهٔ معاملهٔ گنجینه نامعتبر است.';
  }
  return errors;
}

function Trades({headers, role}) {
  const [list,setList] = useState(null);
  const [customers,setCustomers] = useState([]);
  const [selectedId,setSelectedId] = useState(null);
  const [detail,setDetail] = useState(null);
  const [error,setError] = useState('');
  const [notice,setNotice] = useState('');
  const [conflict,setConflict] = useState(false);
  const [busy,setBusy] = useState(false);
  const [form,setForm] = useState(null);
  const [valuation,setValuation] = useState({moznea:'', unit:'irr', error:''});
  const [showValuation,setShowValuation] = useState(false);
  const [confirmAction,setConfirmAction] = useState(null);
  const [rejecting,setRejecting] = useState(null);
  const [filtersDraft,setFiltersDraft] = useState(tradeEmptyFilters);
  const [filters,setFilters] = useState(tradeEmptyFilters);
  const [approval,setApproval] = useState(null);
  const approvalWait = useRef(null);
  const canWrite = ['owner','operator','accountant'].includes(role);

  useEffect(() => () => { approvalWait.current?.(false); approvalWait.current = null; }, []);

  async function tradeRequest(path, method = 'GET', body, subject = '') {
    const raw = body === undefined ? undefined : JSON.stringify(body);
    const send = approvalId => fetch('/api/' + path, {
      method, cache:'no-store',
      headers: {...headers, ...(raw !== undefined ? {'Content-Type':'application/json'} : {}),
        ...(approvalId ? {'X-GoldSettle-Approval': approvalId} : {})},
      ...(raw !== undefined ? {body: raw} : {})
    });
    let response = await send();
    let result = await response.json().catch(() => ({}));
    if (response.status === 403 && result.approvalRequired && result.approval) {
      const prompt = result.approval;
      let hint = '';
      try {
        while (Date.now() < Date.parse(prompt.expires)) {
          const proceed = await new Promise(resolve => {
            approvalWait.current = resolve;
            setApproval({...prompt, subject, hint});
          });
          approvalWait.current = null;
          if (!proceed) {
            const cancelled = await fetch('/api/approvals/' + prompt.id + '/cancel', {method:'POST', headers, cache:'no-store'});
            if (!cancelled.ok) throw new Error('لغو تأیید قابل بررسی نبود؛ تا انقضا دوباره از فرمان استفاده نکنید.');
            throw new Error('درخواست لغو شد.');
          }
          if (Date.now() >= Date.parse(prompt.expires)) break;
          response = await send(prompt.id);
          result = await response.json().catch(() => ({}));
          if (response.ok) return {ok:true, status:response.status, body:result};
          if (response.status !== 403) return {ok:false, status:response.status, body:result};
          if (result.approvalPending) {
            hint = 'تأیید هنوز دریافت نشده یا درخواست تغییر کرده است. پس از تأیید در تلگرام دوباره تلاش کنید.';
            continue;
          }
          return {ok:false, status:response.status, body:result};
        }
        throw new Error('زمان تأیید تمام شد؛ عملیات را دوباره آغاز کنید.');
      } finally { setApproval(null); }
    }
    return {ok:response.ok, status:response.status, body:result};
  }

  const customerName = code => customers.find(item => item.code === code)?.name ?? '—';

  async function load(focusId) {
    const response = await tradeRequest('trades');
    if (!response.ok) {
      setError(response.body?.error || 'خواندن معاملات ناموفق بود.');
      return;
    }
    const data = response.body;
    setList(data);
    const items = data.items ?? [];
    const wanted = focusId !== undefined ? focusId : selectedId;
    const target = wanted && items.some(item => item.id === wanted) ? wanted : (items[0]?.id ?? null);
    setSelectedId(target);
    if (target) {
      const detailResponse = await tradeRequest('trades/' + target);
      if (detailResponse.ok) setDetail(detailResponse.body);
    } else {
      setDetail(null);
    }
  }

  useEffect(() => {
    let alive = true;
    (async () => {
      try {
        const customersResponse = await tradeRequest('trades/customers');
        if (alive && customersResponse.ok) setCustomers(customersResponse.body.items ?? []);
        if (!alive) return;
        await load();
      } catch (e) { if (alive) setError(e.message || 'خواندن معاملات ناموفق بود.'); }
    })();
    return () => { alive = false; };
  }, []);

  async function selectTrade(id) {
    setSelectedId(id);
    setShowValuation(false);
    setConfirmAction(null);
    setError('');
    setNotice('');
    setConflict(false);
    try {
      const response = await tradeRequest('trades/' + id);
      if (response.ok) setDetail(response.body);
    } catch (e) { setError(e.message || 'خواندن معامله ناموفق بود.'); }
  }

  async function runAction(execute, successMessage, focusId) {
    setBusy(true); setError(''); setNotice(''); setConflict(false);
    try {
      const outcome = await execute();
      if (!outcome.ok) {
        if (outcome.status === 409) {
          setConflict(true);
          setError('وضعیت معامله تغییر کرده است؛ فهرست را تازه کنید.');
        } else setError(outcome.body?.error || 'عملیات انجام نشد.');
        return false;
      }
      if (successMessage) setNotice(typeof successMessage === 'function' ? successMessage(outcome.body) : successMessage);
      await load(focusId ?? outcome.body?.id);
      return true;
    } catch (e) { setError(e.message || 'عملیات انجام نشد.'); return false; }
    finally { setBusy(false); }
  }

  function openCreate() {
    setForm({mode:'create', id:null, expectedVersion:null, values:{...tradeEmptyForm}, errors:{}});
    setShowValuation(false); setConfirmAction(null); setRejecting(null); setError(''); setNotice(''); setConflict(false);
  }

  function openEdit(trade) {
    setForm({mode:'edit', id:trade.id, expectedVersion:trade.version,
      values:{customer:trade.customer, direction:trade.direction, kind:trade.kind, amount:trade.amountIrr,
        unit:'irr', moznea:trade.mozneaIrr ?? '', ganjinehTradeId:trade.ganjinehTradeId ?? '', source:trade.source}, errors:{}});
    setShowValuation(false); setConfirmAction(null); setError(''); setNotice(''); setConflict(false);
  }

  const changeForm = (name, value) => setForm(old => old ? {...old, values:{...old.values, [name]:value},
    errors:{...old.errors, [name]:undefined}} : old);

  async function submitForm(event) {
    event.preventDefault();
    if (!form) return;
    const errors = tradeValidateForm(form.values);
    if (Object.keys(errors).length) { setForm({...form, errors}); return; }
    setForm({...form, errors:{}});
    setBusy(true); setError(''); setNotice(''); setConflict(false);
    try {
      const amount = tradeCleanAmount(form.values.amount);
      const mozneaRaw = String(form.values.moznea ?? '').trim();
      const moznea = mozneaRaw === '' ? null : tradeCleanAmount(mozneaRaw);
      const gidRaw = String(form.values.ganjinehTradeId ?? '').trim();
      const gid = gidRaw === '' ? null : tradeCleanIdentifier(gidRaw);
      const body = {customer:form.values.customer, direction:form.values.direction, kind:form.values.kind,
        amount, unit:form.values.unit, moznea, ganjinehTradeId:gid, source:form.values.source.trim(),
        expectedVersion:form.mode === 'edit' ? form.expectedVersion : null};
      const existing = form.mode === 'create' && gid
        ? (list?.items ?? []).find(item => item.ganjinehTradeId === gid) : null;
      const outcome = await tradeRequest(form.mode === 'edit' ? 'trades/' + form.id : 'trades',
        form.mode === 'edit' ? 'PUT' : 'POST', body, form.mode === 'edit' ? 'ویرایش پیش‌نویس معامله' : 'ثبت معامله');
      if (!outcome.ok) {
        if (outcome.status === 409) {
          if (form.mode === 'edit') setConflict(true);
          setError(form.mode === 'edit' ? 'وضعیت معامله تغییر کرده است؛ فهرست را تازه کنید.'
            : 'معاملهٔ دیگری با این شناسهٔ گنجینه ثبت شده است.');
        } else setError(outcome.body?.error || 'ثبت معامله انجام نشد.');
        return;
      }
      const created = outcome.body;
      if (form.mode === 'create' && gid && existing?.id === created.id) {
        setNotice('این معامله قبلاً با همین شناسه ثبت شده است.');
        setForm(null);
        await load(created.id);
      } else if (created.status === 'review') {
        setNotice('معاملهٔ مشابه بدون شناسه برای بررسی انسانی ثبت شد و تعهدی ایجاد نمی‌کند.');
        setForm(null);
        await load(undefined);
      } else {
        setNotice(form.mode === 'edit' ? 'تغییرات پیش‌نویس ذخیره شد.' : 'معامله ثبت شد.');
        setForm(null);
        await load(created.id);
      }
    } catch (e) { setError(e.message || 'ثبت معامله انجام نشد.'); }
    finally { setBusy(false); }
  }

  function openReject(trade) {
    setRejecting({id:trade.id, expectedVersion:trade.version, reason:'', error:''});
    setShowValuation(false); setConfirmAction(null); setError(''); setNotice('');
  }

  async function submitReject() {
    if (!rejecting) return;
    const reason = rejecting.reason.trim();
    if (!reason) { setRejecting({...rejecting, error:'دلیل رد معامله لازم است.'}); return; }
    setBusy(true); setError(''); setNotice(''); setConflict(false);
    try {
      const outcome = await tradeRequest('trades/' + rejecting.id + '/reject', 'POST',
        {expectedVersion:rejecting.expectedVersion, reason}, 'رد معامله');
      if (!outcome.ok) {
        if (outcome.status === 409) {
          setConflict(true);
          setError('وضعیت معامله تغییر کرده است؛ فهرست را تازه کنید.');
        } else setError(outcome.body?.error || 'رد معامله انجام نشد.');
        setRejecting(null);
        return;
      }
      const id = outcome.body.id;
      setRejecting(null);
      setNotice('معامله رد شد.');
      await load(id);
    } catch (e) { setError(e.message || 'رد معامله انجام نشد.'); }
    finally { setBusy(false); }
  }

  function openValuation(trade) {
    setShowValuation(true);
    setConfirmAction(null);
    setValuation({moznea:trade.mozneaIrr ?? '', unit:'irr', error:''});
  }

  async function submitValuation(trade) {
    const raw = String(valuation.moznea ?? '').trim();
    if (raw === '') {
      if (!trade.mozneaIrr) { setValuation(old => ({...old, error:'مظنهٔ معامله ثبت نشده است؛ مظنه را وارد کنید.'})); return; }
    } else if (!tradePositiveDigits(tradeCleanAmount(raw))) {
      setValuation(old => ({...old, error:'مظنه باید مثبت باشد.'})); return;
    }
    const moznea = raw === '' ? null : tradeCleanAmount(raw);
    setBusy(true); setError(''); setNotice(''); setConflict(false);
    try {
      const outcome = await tradeRequest('trades/' + trade.id + '/valuation', 'POST',
        {moznea, unit:valuation.unit, expectedVersion:trade.version}, 'ارزش‌گذاری معامله');
      if (!outcome.ok) {
        if (outcome.status === 409) {
          setConflict(true);
          setError('وضعیت معامله تغییر کرده است؛ فهرست را تازه کنید.');
        } else setError(outcome.body?.error || 'ارزش‌گذاری ثبت نشد.');
        return;
      }
      setNotice(`ارزش‌گذاری ثبت شد: وزن ${tradeWeightText(outcome.body?.weightGramsX100)}`);
      setShowValuation(false);
      await load(trade.id);
    } catch (e) { setError(e.message || 'ارزش‌گذاری ثبت نشد.'); }
    finally { setBusy(false); }
  }

  async function submitObligation(trade) {
    setConfirmAction(null);
    await runAction(() => tradeRequest('trades/' + trade.id + '/obligation', 'POST',
      {expectedVersion:trade.version}, 'ایجاد تعهد'), 'تعهد ایجاد شد.', trade.id);
  }

  async function submitPosting(trade, subject) {
    setConfirmAction(null);
    setBusy(true); setError(''); setNotice(''); setConflict(false);
    try {
      const outcome = await tradeRequest('trades/' + trade.id + '/post', 'POST',
        {expectedVersion:trade.version}, subject);
      if (!outcome.ok) {
        if (outcome.status === 409) {
          setConflict(true);
          setError('وضعیت معامله تغییر کرده است؛ فهرست را تازه کنید.');
        } else setError(outcome.body?.error || 'ثبت در کیمیا (ماک) انجام نشد.');
        return;
      }
      const status = outcome.body?.status;
      if (status === 'posted') setNotice('ثبت در کیمیا (ماک) انجام شد.');
      else if (status === 'unknown') setNotice('نتیجهٔ ثبت نامعلوم است؛ «بررسی دوبارهٔ نتیجه» را از همان کلید پایدار اجرا کنید.');
      else if (status === 'failed') setNotice('ثبت ماک ناموفق شد؛ با همان کلید پایدار «بررسی دوبارهٔ نتیجه» را اجرا کنید.');
      else setNotice('');
      await load(trade.id);
    } catch (e) { setError(e.message || 'ثبت در کیمیا (ماک) انجام نشد.'); }
    finally { setBusy(false); }
  }

  const copyApproval = async command => {
    const copied = await copyTextValue(command);
    if (copied) setNotice('فرمان کپی شد.');
    else setError('کپی خودکار ممکن نیست؛ فرمان را انتخاب و کپی کنید.');
  };

  const items = list?.items ?? [];
  const searchText = tradeDigits(filters.search).trim().toLowerCase();
  const filtered = items.filter(item => {
    if (filters.status && item.status !== filters.status) return false;
    if (filters.direction && item.direction !== filters.direction) return false;
    if (filters.kind && item.kind !== filters.kind) return false;
    if (!searchText) return true;
    return [item.customer, item.ganjinehTradeId ?? '', item.id]
      .some(value => String(value).toLowerCase().includes(searchText));
  });
  const selectedTrade = detail && detail.id === selectedId ? detail
    : items.find(item => item.id === selectedId) ?? null;
  const changes = selectedTrade?.changes ?? [];
  const customersForForm = form && form.values.customer && !customers.some(item => item.code === form.values.customer)
    ? [{code:form.values.customer, name:customerName(form.values.customer)}, ...customers]
    : customers;
  const countStatus = statuses => items.filter(item => statuses.includes(item.status)).length;

  return <section className="trades-screen" aria-label="معاملات و ارزش‌گذاری">
    <div className="page-head">
      <div>
        <div className="eyebrow">گردش کار روزانه</div>
        <h1>معاملات و ارزش‌گذاری</h1>
        <p className="lede">ثبت، تأیید کارمند دیگر، ارزش‌گذاری، ایجاد تعهد و ثبت ماک کیمیا</p>
      </div>
      <div className="actions-row">
        <Button primary onClick={openCreate} disabled={busy || !canWrite}>ثبت معاملهٔ جدید</Button>
      </div>
    </div>
    {error && <p className="error" role="alert">{error} <button type="button" onClick={()=>{setConflict(false);setError('');void load();}}>{conflict ? 'تازه‌سازی فهرست' : 'تلاش دوباره'}</button></p>}
    {notice && <p className="note" role="status">{notice}</p>}
    <div className="metrics">
      <article><span>در انتظار تأیید</span><strong>{fa.format(countStatus(['pending_approval']))}</strong><small>تأییدکننده نباید ثبت‌کننده باشد</small></article>
      <article><span>آمادهٔ ارزش‌گذاری</span><strong>{fa.format(countStatus(['approved']))}</strong><small>مظنه/واحد لازم است</small></article>
      <article><span>آمادهٔ ایجاد تعهد</span><strong>{fa.format(countStatus(['valued']))}</strong><small>فقط معاملهٔ ارزش‌گذاری‌شده</small></article>
      <article><span>ثبت ماک کیمیا</span><strong>{fa.format(countStatus(['posted']))}</strong><small>دو مرجع ناشفاف</small></article>
    </div>
    {form && <section className="panel trade-form">
      <div className="panel-head"><div><h2>{form.mode === 'edit' ? 'ویرایش پیش‌نویس' : 'ثبت معاملهٔ جدید'}</h2><p>همهٔ مبالغ به ریال ذخیره می‌شوند؛ واحد انتخابی فقط برای ورود و نمایش است.</p></div>
        <Button className="sm" onClick={()=>setForm(null)} disabled={busy}>بستن</Button></div>
      <div className="padded">
        <form aria-label={form.mode === 'edit' ? 'ویرایش پیش‌نویس' : 'ثبت معاملهٔ جدید'} noValidate onSubmit={submitForm} className="entryform">
          <div className="form-grid">
            <div className="field"><label>مشتری<select name="customer" value={form.values.customer} aria-invalid={!!form.errors.customer} onChange={e=>changeForm('customer', e.target.value)}>
              <option value="">انتخاب مشتری…</option>
              {customersForForm.map(customer=><option key={customer.code} value={customer.code}>{customer.code} · {customer.name ?? '—'}</option>)}
            </select></label>{form.errors.customer && <span className="field-error" role="alert">{form.errors.customer}</span>}<span className="help">انتخاب از پرونده‌های موجود؛ ساخت مشتری جدید فقط از «مدیریت مشتریان».</span></div>
            <div className="field"><label>جهت معامله<select name="direction" value={form.values.direction} aria-invalid={!!form.errors.direction} onChange={e=>changeForm('direction', e.target.value)}>
              <option value="">انتخاب کنید…</option>
              {Object.entries(tradeDirectionLabels).map(([value,label])=><option key={value} value={value}>{label}</option>)}
            </select></label>{form.errors.direction && <span className="field-error" role="alert">{form.errors.direction}</span>}</div>
            <div className="field"><label>نوع معامله<select name="kind" value={form.values.kind} aria-invalid={!!form.errors.kind} onChange={e=>changeForm('kind', e.target.value)}>
              <option value="">انتخاب کنید…</option>
              {Object.entries(tradeKindLabels).map(([value,label])=><option key={value} value={value}>{label}</option>)}
            </select></label>{form.errors.kind && <span className="field-error" role="alert">{form.errors.kind}</span>}</div>
            <div className="field"><label>مبلغ<input name="amount" inputMode="decimal" value={form.values.amount} aria-invalid={!!form.errors.amount} onChange={e=>changeForm('amount', e.target.value)} placeholder="مثلاً ۲۰۰۰۰۰۰۰۰۰"/></label>{form.errors.amount && <span className="field-error" role="alert">{form.errors.amount}</span>}<span className="help">ارقام فارسی/عربی پذیرفته و نرمال می‌شوند.</span></div>
            <div className="field"><label>واحد مبلغ<select name="unit" value={form.values.unit} aria-invalid={!!form.errors.unit} onChange={e=>changeForm('unit', e.target.value)}>
              <option value="irr">ریال</option><option value="toman">تومان</option>
            </select></label>{form.errors.unit && <span className="field-error" role="alert">{form.errors.unit}</span>}</div>
            <div className="field"><label>مظنه (اختیاری)<input name="moznea" inputMode="decimal" value={form.values.moznea} aria-invalid={!!form.errors.moznea} onChange={e=>changeForm('moznea', e.target.value)} placeholder="برای ارزش‌گذاری لازم است"/></label>{form.errors.moznea && <span className="field-error" role="alert">{form.errors.moznea}</span>}<span className="help">در صورت ثبت، ارزش‌گذاری پس از تأیید محاسبه می‌شود.</span></div>
            <div className="field"><label>شناسهٔ معاملهٔ گنجینه (اختیاری)<input name="ganjinehTradeId" dir="ltr" value={form.values.ganjinehTradeId} aria-invalid={!!form.errors.ganjinehTradeId} onChange={e=>changeForm('ganjinehTradeId', e.target.value)} placeholder="مثلاً 000123456789"/></label>{form.errors.ganjinehTradeId && <span className="field-error" role="alert">{form.errors.ganjinehTradeId}</span>}<span className="help">شناسهٔ اصلی گنجینه؛ صفرهای ابتدایی حفظ می‌شود. بدون شناسه، اعلامیهٔ مشابه به بررسی انسانی می‌رود.</span></div>
            <div className="field"><label>منشأ ثبت معامله<input name="source" value={form.values.source} aria-invalid={!!form.errors.source} onChange={e=>changeForm('source', e.target.value)} placeholder="اعلامیهٔ کتبی/شفاهی، مرجع و زمان"/></label>{form.errors.source && <span className="field-error" role="alert">{form.errors.source}</span>}<span className="help">متن آزاد؛ اعلامیهٔ صریح معامله لازم است.</span></div>
          </div>
          <p className="note">این ثبت فقط «پیش‌نویس» می‌سازد؛ تعهد، تخصیص یا ثبت کیمیا ایجاد نمی‌شود. تأیید باید توسط کارمند دیگری انجام شود.</p>
          <div className="form-actions">
            <Button primary type="submit" disabled={busy}>{form.mode === 'edit' ? 'ذخیرهٔ تغییرات' : 'ثبت پیش‌نویس'}</Button>
            <Button onClick={()=>setForm(null)} disabled={busy}>انصراف</Button>
          </div>
        </form>
      </div>
    </section>}
    <div className="workspace wide-detail">
      <section className="panel" aria-label="دفتر معاملات">
        <div className="panel-head"><div><h2>دفتر معاملات</h2><p>{fa.format(list?.total ?? 0)} معامله · {fa.format(countStatus(['pending_approval']))} در انتظار تأیید · {fa.format(countStatus(['draft','rejected']))} پیش‌نویس/ردشده</p></div>
          <Button primary onClick={openCreate} disabled={busy || !canWrite}>ثبت معاملهٔ جدید</Button></div>
        <div className="padded">
          <div className="trade-filters">
            <label>جستجو (کد مشتری، شناسهٔ گنجینه یا شمارهٔ معامله)<input name="tradeSearch" value={filtersDraft.search} onChange={e=>setFiltersDraft(old=>({...old, search:e.target.value}))} placeholder="مثلاً 10012 یا 000900445566"/></label>
            <label>وضعیت<select name="tradeStatus" value={filtersDraft.status} onChange={e=>setFiltersDraft(old=>({...old, status:e.target.value}))}>
              <option value="">همه</option>{Object.entries(tradeStatusLabels).map(([value,label])=><option key={value} value={value}>{label}</option>)}
            </select></label>
            <label>جهت<select name="tradeDirection" value={filtersDraft.direction} onChange={e=>setFiltersDraft(old=>({...old, direction:e.target.value}))}>
              <option value="">همه</option>{Object.entries(tradeDirectionLabels).map(([value,label])=><option key={value} value={value}>{label}</option>)}
            </select></label>
            <label>نوع<select name="tradeKind" value={filtersDraft.kind} onChange={e=>setFiltersDraft(old=>({...old, kind:e.target.value}))}>
              <option value="">همه</option>{Object.entries(tradeKindLabels).map(([value,label])=><option key={value} value={value}>{label}</option>)}
            </select></label>
          </div>
          <div className="form-actions">
            <Button onClick={()=>setFilters({...filtersDraft})} disabled={busy}>اعمال فیلتر</Button>
            <Button onClick={()=>{setFiltersDraft(tradeEmptyFilters);setFilters(tradeEmptyFilters);}} disabled={busy}>پاک‌کردن</Button>
          </div>
          {!list ? <div className="padded"><div className="skeleton" role="status" aria-busy="true" aria-label="در حال خواندن"><i className="tall"></i><i></i><i></i><i></i><i style={{width:'62%'}}></i></div><p className="empty">در حال خواندن معاملات…</p></div>
            : items.length === 0 ? <div className="empty-state"><strong>هنوز معامله‌ای ثبت نشده است</strong><span>اعلامیهٔ معامله را ثبت کنید تا پس از تأیید کارمند دیگر ارزش‌گذاری و به تعهد تبدیل شود.</span>{canWrite && <Button primary onClick={openCreate} disabled={busy}>ثبت معاملهٔ جدید</Button>}</div>
            : filtered.length === 0 ? <p className="empty">معامله‌ای با این فیلترها یافت نشد.</p>
            : <div className="table"><table className="r-table"><thead><tr><th>معامله</th><th>مشتری</th><th>جهت / نوع</th><th>مبلغ</th><th>وزن طلا</th><th>وضعیت</th><th>ثبت‌کننده / تأییدکننده</th><th>عملیات</th></tr></thead><tbody>
              {filtered.map(item=><tr key={item.id} className={selectedId === item.id ? 'is-selected' : undefined}>
                <td data-l="معامله"><bdi className="bdi-box trade-id">{item.id}</bdi><small>{item.ganjinehTradeId ? <>گنجینه: <bdi className="bdi-box">{item.ganjinehTradeId}</bdi></> : 'بدون شناسهٔ گنجینه'}</small></td>
                <td data-l="مشتری"><bdi>{item.customer}</bdi> · {customerName(item.customer)}</td>
                <td data-l="جهت / نوع">{tradeDirectionLabels[item.direction] ?? item.direction}<small>{tradeKindLabels[item.kind] ?? item.kind}</small></td>
                <td data-l="مبلغ"><bdi>{tradeTomanText(item.amountIrr)}</bdi><small>{tradeIrrText(item.amountIrr)}</small></td>
                <td data-l="وزن طلا">{item.weightGramsX100 != null ? <><bdi>{tradeWeightText(item.weightGramsX100)}</bdi><small>{item.weightState ?? ''}</small></> : '—'}</td>
                <td data-l="وضعیت"><span className={'tag ' + (tradeStatusClasses[item.status] ?? '')}>{tradeStatusLabels[item.status] ?? item.status}</span></td>
                <td data-l="ثبت‌کننده / تأییدکننده"><bdi>{item.createdBy}</bdi>{item.approvedBy && <small>تأیید: <bdi>{item.approvedBy}</bdi></small>}</td>
                <td data-l="عملیات"><button type="button" className="sm" aria-label={'مشاهدهٔ معاملهٔ ' + item.id} onClick={()=>selectTrade(item.id)}>مشاهده</button></td>
              </tr>)}
            </tbody></table></div>}
          <p className="help">شناسه‌ها و کدها با ارقام لاتین و نمایش داده می‌شوند تا صفرهای ابتدایی حفظ شود؛ مبالغ به تومان با معادل ریالی نمایش داده می‌شوند. مبالغ ورودی می‌توانند ارقام فارسی/عربی داشته باشند و به ارقام لاتین نرمال می‌شوند.</p>
        </div>
      </section>
      <section className="panel" aria-label="جزئیات معامله">
        {!selectedTrade ? <div className="padded"><p className="empty">معامله‌ای برای نمایش انتخاب نشده است.</p></div>
        : <>
          <div className="panel-head"><div><h2>معاملهٔ <bdi>{selectedTrade.id}</bdi> · {customerName(selectedTrade.customer)}</h2>
            <p><bdi>{selectedTrade.customer}</bdi> · {tradeDirectionLabels[selectedTrade.direction] ?? selectedTrade.direction} · {tradeKindLabels[selectedTrade.kind] ?? selectedTrade.kind} · ثبت {currentTime(selectedTrade.createdAt)}</p></div>
            <span className={'tag ' + (tradeStatusClasses[selectedTrade.status] ?? '')}>{tradeStatusLabels[selectedTrade.status] ?? selectedTrade.status}</span></div>
          <div className="padded">
            {selectedTrade.status === 'rejected'
              ? <p className="error" role="alert">دلیل رد: {selectedTrade.rejectReason || '—'}</p>
              : <ol className="stepper" aria-label="مراحل معامله">
                  {['پیش‌نویس','در انتظار تأیید','تأییدشده','ارزش‌گذاری‌شده','تعهد ایجادشده','ثبت ماک کیمیا'].map((label, index) => {
                    const currentStep = ({draft:0,pending_approval:1,approved:2,valued:3,obligation_created:4,posting_pending:5,posted:6,unknown:5,failed:5})[selectedTrade.status] ?? 0;
                    const cls = index < currentStep ? 'done' : index === currentStep ? 'now' : '';
                    return <li key={label} className={cls}>{index + 1}. {label}</li>;
                  })}
                </ol>}
            <dl className="kv">
              <div><dt>مبلغ</dt><dd>{tradeTomanText(selectedTrade.amountIrr)}<small>{tradeIrrText(selectedTrade.amountIrr)}</small></dd></div>
              <div><dt>مظنه</dt><dd>{selectedTrade.mozneaIrr ? tradeTomanText(selectedTrade.mozneaIrr) : 'ثبت نشده'}</dd></div>
              <div><dt>وزن طلا (۲ رقم اعشار)</dt><dd>{selectedTrade.weightGramsX100 != null ? <><bdi>{tradeWeightText(selectedTrade.weightGramsX100)}</bdi><small>وضعیت: {selectedTrade.weightState ?? '—'}</small></> : '—'}</dd></div>
              <div><dt>شناسهٔ گنجینه</dt><dd>{selectedTrade.ganjinehTradeId ? <bdi className="bdi-box">{selectedTrade.ganjinehTradeId}</bdi> : 'ندارد'}</dd></div>
              <div><dt>منشأ ثبت</dt><dd>{selectedTrade.source}</dd></div>
              <div><dt>ثبت‌کننده</dt><dd><bdi>{selectedTrade.createdBy}</bdi>{selectedTrade.createdByMe && <small>شما</small>}</dd></div>
              <div><dt>تأییدکننده</dt><dd>{selectedTrade.approvedBy ? <><bdi>{selectedTrade.approvedBy}</bdi><small>{currentTime(selectedTrade.approvedAt)}</small></> : '—'}</dd></div>
              <div><dt>نسخه</dt><dd>{fa.format(selectedTrade.version)}</dd></div>
            </dl>
            {tradeFinalStatuses.includes(selectedTrade.status) && <div className="note" role="note"><span className="note-icon">◈</span>این معامله تأیید شده و نهایی است؛ اصلاح یا لغو پس از تأیید مجاز نیست.<small>Q-05 مصوب ۲۰۲۶-۱۲-۲۴</small></div>}
            <div className="form-actions">
              {canWrite && selectedTrade.status === 'draft' && <>
                <Button onClick={()=>openEdit(selectedTrade)} disabled={busy}>ویرایش پیش‌نویس</Button>
                <Button primary disabled={busy} onClick={()=>runAction(()=>tradeRequest('trades/' + selectedTrade.id + '/submit', 'POST', {expectedVersion:selectedTrade.version}, 'ارسال برای تأیید'), 'معامله برای تأیید ارسال شد.', selectedTrade.id)}>ارسال برای تأیید</Button>
                <Button className="danger" onClick={()=>openReject(selectedTrade)} disabled={busy}>رد پیش‌نویس</Button>
              </>}
              {canWrite && selectedTrade.status === 'pending_approval' && <>
                {selectedTrade.createdByMe
                  ? <Button primary disabled title="ثبت‌کننده نمی‌تواند معاملهٔ خود را تأیید کند">تأیید معامله</Button>
                  : <Button primary disabled={busy} onClick={()=>runAction(()=>tradeRequest('trades/' + selectedTrade.id + '/approve', 'POST', {expectedVersion:selectedTrade.version}, 'تأیید معامله'), 'معامله تأیید شد.', selectedTrade.id)}>تأیید معامله</Button>}
                <Button className="danger" onClick={()=>openReject(selectedTrade)} disabled={busy}>رد معامله</Button>
              </>}
              {canWrite && selectedTrade.status === 'approved' && <Button primary disabled={busy} onClick={()=>openValuation(selectedTrade)}>محاسبه و ثبت ارزش‌گذاری</Button>}
              {canWrite && selectedTrade.status === 'valued' && <Button primary disabled={busy} onClick={()=>setConfirmAction('obligation')}>ایجاد تعهد</Button>}
              {canWrite && selectedTrade.status === 'obligation_created' && <Button primary disabled={busy} onClick={()=>setConfirmAction('posting')}>ثبت در کیمیا (ماک)</Button>}
              {canWrite && ['posting_pending','unknown','failed'].includes(selectedTrade.status) && <Button disabled={busy} onClick={()=>submitPosting(selectedTrade, 'بررسی دوبارهٔ نتیجه')}>بررسی دوبارهٔ نتیجه</Button>}
            </div>
            {canWrite && selectedTrade.status === 'pending_approval' && selectedTrade.createdByMe && <p className="help mb0">ثبت‌کننده نمی‌تواند معاملهٔ خود را تأیید کند؛ کارمند دیگری باید تأیید یا رد کند.</p>}
            {selectedTrade.status === 'approved' && showValuation && <div className="subpanel" aria-label="ارزش‌گذاری مظنه‌ای">
              <h4>محاسبه و ثبت ارزش‌گذاری</h4>
              <div className="form-grid two-col">
                <label>مظنه (ریال)<input name="valuationMoznea" inputMode="decimal" value={valuation.moznea} aria-invalid={!!valuation.error} onChange={e=>setValuation(old=>({...old, moznea:e.target.value, error:''}))}/></label>
                <label>واحد<select name="valuationUnit" value={valuation.unit} onChange={e=>setValuation(old=>({...old, unit:e.target.value}))}><option value="irr">ریال</option><option value="toman">تومان</option></select></label>
              </div>
              {valuation.error && <p className="field-error" role="alert">{valuation.error}</p>}
              <div className="preview-box">
                <strong>پیش‌نمایش محاسبه (Q-21 تعریف ب — مصوب ۲۰۲۶-۱۲-۲۴)</strong>
                <p className="small">۲۰٬۰۰۰٬۰۰۰٬۰۰۰ ریال ÷ ۱۰۰٬۰۰۰٬۰۰۰ ریال = ۲۰۰ × ضریب ۴٫۳۳۱۸۰۲ = ۸۶۶٫۳۶۰۴ → خرید مشتری (CompanySale): <b>۸۶۶٫۳۷ گرم</b> · فروش مشتری (CompanyPurchase): <b>۸۶۶٫۳۶ گرم</b></p>
                <p className="help">مبلغ ÷ مظنه = نسبت × ۴٫۳۳۱۸۰۲ → وزن (گرد کردن به نفع مشتری — Q-21 مصوب: خرید مشتری به بالا، فروش مشتری به پایین)</p>
                <p className="help">گرد کردن به نفع مشتری برای هر معامله (Q-21/OI-25 مصوب — تعریف ب): برای فروش شرکت / خرید مشتری (CompanySale) گرد کردن به بالا تا ۲ رقم اعشار؛ برای خرید شرکت / فروش مشتری (CompanyPurchase) گرد کردن به پایین تا ۲ رقم اعشار؛ مقدار دقیق دو رقمی بدون تغییر؛ مبلغ توافقی بدون تغییر؛ تمام دقت محاسبه تا گام نهایی حفظ می‌شود. نسخهٔ فرمول: moznea-v2.</p>
              </div>
              <div className="form-actions"><Button primary disabled={busy} onClick={()=>submitValuation(selectedTrade)}>ثبت ارزش‌گذاری</Button><Button disabled={busy} onClick={()=>setShowValuation(false)}>انصراف</Button></div>
            </div>}
            {selectedTrade.status === 'valued' && confirmAction === 'obligation' && <div className="subpanel" aria-label="تأیید ایجاد تعهد">
              <h4>تأیید ایجاد تعهد</h4>
              <dl className="kv four">
                <div><dt>سمت تعهد</dt><dd>{tradeObligationSide(tradeDirectedSide(selectedTrade.direction))}</dd></div>
                <div><dt>مبلغ</dt><dd>{tradeTomanText(selectedTrade.amountIrr)}<small>{tradeIrrText(selectedTrade.amountIrr)}</small></dd></div>
                <div><dt>سررسید</dt><dd><bdi>{tradeDueText(tradeTehranDay(selectedTrade.approvedAt))}</bdi></dd></div>
                <div><dt>وضعیت پس از تأیید</dt><dd>تعهد ایجادشده</dd></div>
              </dl>
              <p className="help">سررسید اولیه همان روز تأیید معامله در ساعت ۱۸:۰۰ تهران است (Q-23 مصوب ۲۰۲۶-۱۲-۲۵)؛ مرز ۱۸:۰۰، روزهای تعطیل صریح و قواعد پس از مهلت طبق C-03 بدون تغییر است.</p>
              <div className="form-actions"><Button primary disabled={busy} onClick={()=>submitObligation(selectedTrade)}>تأیید ایجاد تعهد</Button><Button disabled={busy} onClick={()=>setConfirmAction(null)}>انصراف</Button></div>
            </div>}
            {selectedTrade.obligation && <div className="subpanel" aria-label="تعهد ایجادشده">
              <h4>تعهد ایجادشده</h4>
              <dl className="kv four">
                <div><dt>شناسهٔ تعهد</dt><dd><bdi className="bdi-box">{selectedTrade.obligation.id}</bdi></dd></div>
                <div><dt>سمت</dt><dd>{tradeObligationSide(selectedTrade.obligation.side)}</dd></div>
                <div><dt>مبلغ اصلی</dt><dd>{tradeTomanText(selectedTrade.obligation.originalIrr)}</dd></div>
                <div><dt>مانده</dt><dd>{tradeTomanText(selectedTrade.obligation.openIrr)}</dd></div>
                <div><dt>سررسید</dt><dd><bdi>{tradeDueText(selectedTrade.obligation.due)}</bdi></dd></div>
                <div><dt>وضعیت</dt><dd><span className="tag green">{selectedTrade.obligation.status === 'open' ? 'باز' : selectedTrade.obligation.status}</span></dd></div>
              </dl>
              <p className="help">سررسید اولیه همان روز تأیید معامله در ساعت ۱۸:۰۰ تهران است (Q-23 مصوب ۲۰۲۶-۱۲-۲۵)؛ مرز ۱۸:۰۰، روزهای تعطیل صریح و قواعد پس از مهلت طبق C-03 بدون تغییر است.</p>
              <p className="help">یک معامله = یک تعهد؛ تعهد فقط از معاملهٔ ارزش‌گذاری‌شده ساخته می‌شود.</p>
            </div>}
            {selectedTrade.status === 'obligation_created' && confirmAction === 'posting' && <div className="subpanel" aria-label="تأیید ثبت در کیمیا (ماک)">
              <h4>تأیید ثبت در کیمیا (ماک)</h4>
              <dl className="kv four">
                <div><dt>شناسهٔ تعهد</dt><dd><bdi className="bdi-box">{selectedTrade.obligation?.id ?? '—'}</bdi></dd></div>
                <div><dt>سمت</dt><dd>{tradeObligationSide(selectedTrade.obligation?.side)}</dd></div>
                <div><dt>مبلغ</dt><dd>{tradeTomanText(selectedTrade.obligation?.originalIrr)}</dd></div>
                <div><dt>سررسید</dt><dd><bdi>{tradeDueText(selectedTrade.obligation?.due)}</bdi></dd></div>
              </dl>
              <p className="note">این نسخه فقط کیمیای ماک است؛ هیچ وجه واقعی جابه‌جا نمی‌شود و ثبت پس از نتیجهٔ نامعلوم با همان کلید پایدار و «جستجو پیش از تلاش دوباره» پیگیری می‌شود.</p>
              <div className="form-actions"><Button primary disabled={busy} onClick={()=>submitPosting(selectedTrade, 'ثبت در کیمیا (ماک)')}>تأیید و ثبت در کیمیا (ماک)</Button><Button disabled={busy} onClick={()=>setConfirmAction(null)}>انصراف</Button></div>
            </div>}
            {selectedTrade.posting && <div className="subpanel" aria-label="ثبت ماک کیمیا">
              <h4>ثبت در کیمیا (ماک)</h4>
              <dl className="kv four">
                <div><dt>وضعیت</dt><dd><span className={'tag ' + (tradeStatusClasses[selectedTrade.posting.status] ?? '')}>{tradeStatusLabels[selectedTrade.posting.status] ?? selectedTrade.posting.status}</span></dd></div>
                <div><dt>مرجع ناشفاف A</dt><dd><bdi className="bdi-box">{selectedTrade.posting.refA ?? '—'}</bdi></dd></div>
                <div><dt>مرجع ناشفاف B</dt><dd><bdi className="bdi-box">{selectedTrade.posting.refB ?? '—'}</bdi></dd></div>
                <div><dt>زمان ثبت</dt><dd>{currentTime(selectedTrade.posting.at)}</dd></div>
              </dl>
              <p className="help">کلید پایدار عملیات: <bdi className="bdi-box">{selectedTrade.posting.operationKey}</bdi></p>
              <p className="note">این نسخه فقط کیمیای ماک است؛ هیچ وجه واقعی جابه‌جا نمی‌شود و ثبت پس از نتیجهٔ نامعلوم با همان کلید پایدار و «جستجو پیش از تلاش دوباره» پیگیری می‌شود.</p>
            </div>}
            <details className="subpanel"><summary>سابقهٔ تغییرات (append-only)</summary>
              {changes.length ? <ul className="timeline">{changes.map((change, index)=><li key={change.at + ':' + change.action + ':' + index} className={index === changes.length - 1 ? 'now' : 'ok'}>
                <strong>{tradeActionLabels[change.action] ?? change.action}</strong>
                <small>{currentTime(change.at)} · <bdi>{change.actor}</bdi></small>
                <small>{change.before ? (tradeStatusLabels[change.before.status] ?? change.before.status) : '—'} → {tradeStatusLabels[change.after?.status] ?? change.after?.status}</small>
                {change.reason && <small>دلیل: {change.reason}</small>}
              </li>)}</ul> : <p className="empty">سابقه‌ای ثبت نشده است.</p>}
            </details>
          </div>
        </>}
      </section>
    </div>
    <section className="panel" aria-label="موارد مشابه نیازمند بررسی انسانی">
      <div className="panel-head"><div><h2>موارد مشابه نیازمند بررسی انسانی</h2><p>اعلامیهٔ مشابه بدون شناسهٔ گنجینه هرگز معاملهٔ دوم یا تعهد نمی‌سازد.</p></div></div>
      <div className="padded">
        {!list ? <p className="empty" role="status">در حال خواندن…</p>
          : (list.reviews ?? []).length === 0 ? <p className="empty">مورد مشابهی برای بررسی انسانی ثبت نشده است.</p>
          : <div className="table"><table className="r-table"><thead><tr><th>مورد</th><th>مشتری</th><th>جهت / نوع</th><th>مبلغ</th><th>دلیل</th><th>معاملهٔ مشابه</th><th>وضعیت</th></tr></thead><tbody>
            {(list.reviews ?? []).map(review=><tr key={review.id}>
              <td data-l="مورد"><bdi className="bdi-box trade-id">{review.id}</bdi><small>{currentTime(review.createdAt)}</small></td>
              <td data-l="مشتری"><bdi>{review.customer}</bdi> · {customerName(review.customer)}</td>
              <td data-l="جهت / نوع">{tradeDirectionLabels[review.direction] ?? review.direction} · {tradeKindLabels[review.kind] ?? review.kind}</td>
              <td data-l="مبلغ">{tradeTomanText(review.amountIrr)}</td>
              <td data-l="دلیل">{review.reason === 'similar_without_identifier' ? 'اعلامیهٔ مشابه بدون شناسهٔ گنجینه' : review.reason}</td>
              <td data-l="معاملهٔ مشابه"><bdi className="bdi-box">{review.similarTradeId ?? '—'}</bdi></td>
              <td data-l="وضعیت"><span className="tag amber">{review.status === 'review' ? 'در انتظار بررسی انسانی' : review.status}</span></td>
            </tr>)}
          </tbody></table></div>}
      </div>
    </section>
    {rejecting && <div className="cm-approval-backdrop"><section className="panel cm-approval" role="dialog" aria-modal="true" aria-label="رد معامله">
      <h3>رد معامله</h3>
      <p>معاملهٔ <bdi>{rejecting.id}</bdi></p>
      <label>دلیل رد<textarea name="rejectReason" rows="3" value={rejecting.reason} onChange={e=>setRejecting({...rejecting, reason:e.target.value, error:''})}/></label>
      {rejecting.error && <p className="error" role="alert">{rejecting.error}</p>}
      <div className="cm-actions"><button type="button" className="danger" disabled={busy} onClick={submitReject}>ثبت رد</button><button type="button" disabled={busy} onClick={()=>setRejecting(null)}>انصراف</button></div>
    </section></div>}
    {approval && <div className="cm-approval-backdrop"><section className="panel cm-approval" role="dialog" aria-modal="true" aria-label="تأیید مستقل عملیات">
      <h3>تأیید مستقل عملیات</h3>
      <p><strong>{approval.action}</strong> · {approval.subject}</p>
      <p>اعتبار تا {currentTime(approval.expires)}</p>
      <p>فقط اگر این عملیات را خودتان آغاز کرده‌اید، فرمان زیر را در گفت‌وگوی خصوصی ربات با همان حساب بفرستید. آن را در گروه یا برای فرد دیگری نفرستید.</p>
      <code dir="ltr">{approval.command}</code>
      <button type="button" onClick={()=>copyApproval(approval.command)}>کپی فرمان تأیید</button>
      {approval.hint && <p role="alert" className="error">{approval.hint}</p>}
      <div className="cm-actions">
        <button type="button" className="primary" onClick={()=>{const cb=approvalWait.current;approvalWait.current=null;setApproval(null);cb?.(true);}}>تأیید کردم؛ ادامه عملیات</button>
        <button type="button" onClick={()=>{const cb=approvalWait.current;approvalWait.current=null;setApproval(null);cb?.(false);}}>انصراف</button>
      </div>
    </section></div>}
  </section>;
}

// Legacy S-15/C11B member-connect helpers (kept unchanged): the member «ایجاد/اتصال حساب پنل»
// dialog still creates legacy Telegram-keyed staff through the existing 64-character access-key
// model; the legacy /api/staff routes remain in force until AUTH-08.
const staffRoleOptions = [['manager','مدیر'],['operator','اپراتور'],['accountant','حسابدار'],['support','پشتیبان']];
const staffManagerScopeMessage = 'مدیر بدون دامنه به داده‌های مشتریان دسترسی ندارد';
const staffCustomerLabel = customer => [
  customer?.kimiaCode,
  customer?.displayName || customer?.organizationName || [customer?.firstName, customer?.lastName].filter(Boolean).join(' ')
].filter(Boolean).join(' · ');
const staffErrorText = message => {
  const text = String(message ?? '');
  return text.includes('مدیر بدون دامنه') ? staffManagerScopeMessage : text;
};
function validateStaffForm(form, mode) {
  if (mode === 'create') {
    const id = digit(form.telegramUserId ?? '').trim();
    if (!id) return 'شناسهٔ عددی تلگرام الزامی است.';
    if (!/^\d+$/.test(id) || !/[1-9]/.test(id)) return 'شناسهٔ عددی تلگرام باید عدد مثبت باشد.';
  }
  const name = String(form.displayName ?? '').trim();
  if (!name) return 'نام نمایشی الزامی است.';
  if (name.length > 100) return 'نام نمایشی باید بین ۱ تا ۱۰۰ نویسه باشد.';
  if (!staffRoleOptions.some(([value]) => value === form.role)) return 'نقش پنل معتبر نیست.';
  if (form.role === 'manager' && !form.managerGlobalEmergency && (form.managerCustomers ?? []).length === 0) return staffManagerScopeMessage;
  return '';
}
function StaffScopeFields({prefix, form, setForm, customers, customersError}) {
  return <>
    <label htmlFor={prefix+'-customers'}>دامنهٔ مدیر</label>
    <select id={prefix+'-customers'} name="managerCustomers" multiple size={Math.min(Math.max(customers.length, 2), 6)}
      value={form.managerCustomers ?? []} onChange={event=>{
        const selected = [...event.target.selectedOptions].map(option => option.value);
        setForm(old => ({...old, managerCustomers: selected}));
      }}>
      {customers.map(customer => <option key={customer.id ?? customer.kimiaCode} value={customer.kimiaCode}>{staffCustomerLabel(customer)}</option>)}
    </select>
    {customersError && <span className="field-error" role="alert">{customersError}</span>}
    <label className="check"><input type="checkbox" name="managerGlobalEmergency" checked={!!form.managerGlobalEmergency}
      onChange={event=>setForm(old => ({...old, managerGlobalEmergency: event.target.checked}))}/> دسترسی اضطراری سراسری (GlobalEmergency)</label>
    <span className="help">حداقل یک مشتری انتخاب کنید، یا در صورت نیاز «دسترسی اضطراری سراسری» را فعال کنید.</span>
  </>;
}

// AUTH-06 (S-16 approved rev 4.14 / OWNER-DECISIONS §AG): Owner-only panel-account management UI
// over the AUTH-04 /api/panel-accounts backend. Panel accounts are username accounts independent
// of Telegram: primary role + additional non-Owner roles, explicit customer/group scope,
// credential status and a one-time temporary-password dialog (shown once, cleared from state/DOM
// on close). Every mutation goes through the in-panel independent Manager approval channel: the
// Owner UI shows a waiting dialog for the exact-intent challenge (no Telegram command/secret, no
// Passkey) and retries the identical request with X-GoldSettle-Approval once an independent
// Manager session has approved it. No Telegram id, access-key or config-source columns/controls;
// the Owner row has no credential/additional-role controls. No password/token/hash is stored in
// state, storage, DOM after close, or logs.
const panelAssignableRoleOptions = [['manager','مدیر'],['operator','اپراتور'],['accountant','حسابدار'],['support','پشتیبان']];
const panelAccountOwnerNote = 'حساب مالک فقط از راه‌اندازی اولیه و کدهای بازیابی مدیریت می‌شود؛ تغییر نقش، دامنه و بازنشانی گذرواژه برای مالک مجاز نیست.';
const panelCredentialStatus = item => {
  if (!item.hasCredential) return { text:'بدون گذرواژه', cls:'' };
  if (item.mustChangePassword) return { text:'گذرواژهٔ موقت · تغییر در نخستین ورود', cls:'amber' };
  return { text:'فعال · گذرواژهٔ شخصی', cls:'green' };
};
const panelScopeText = values => (values ?? []).length ? (values ?? []).join('، ') : '—';
const panelRolesText = values => {
  const list = (values ?? []).map(role => roleNames[role] ?? role).filter(Boolean);
  return list.length ? list.join('، ') : '—';
};
const staffGroupLabel = group => [group.title || 'گروه', String(group.chatIdText ?? group.chatId ?? '')].filter(Boolean).join(' · ');
function validatePanelAccountForm(form, mode) {
  if (mode === 'create') {
    const username = String(form.username ?? '').trim().toLowerCase();
    if (!username) return 'نام کاربری الزامی است.';
    if (username.length > 64 || /\s/.test(username) || /[\u0000-\u001f\u007f]/.test(username)) return 'نام کاربری باید بدون فاصله و حداکثر ۶۴ نویسه باشد.';
  }
  const name = String(form.displayName ?? '').trim();
  if (!name) return 'نام نمایشی الزامی است.';
  if (name.length > 100) return 'نام نمایشی باید بین ۱ تا ۱۰۰ نویسه باشد.';
  if (!panelAssignableRoleOptions.some(([value]) => value === form.primaryRole)) return 'نقش اصلی معتبر نیست.';
  const extra = form.additionalRoles ?? [];
  if (extra.some(role => !panelAssignableRoleOptions.some(([value]) => value === role))) return 'نقش‌های اضافه معتبر نیستند.';
  if (extra.includes(form.primaryRole)) return 'نقش اضافه نمی‌تواند با نقش اصلی یکسان باشد.';
  if (new Set(extra).size !== extra.length) return 'نقش‌های اضافه نباید تکراری باشند.';
  return '';
}
function PanelRoleChecks({form, setForm}) {
  return <fieldset className="staff-roles-field">
    <legend>نقش‌های اضافه (غیر مالک)</legend>
    <div className="staff-role-checks" role="group" aria-label="نقش‌های اضافه">
      {panelAssignableRoleOptions.filter(([value]) => value !== form.primaryRole).map(([value, title]) =>
        <label className="check" key={value}>
          <input type="checkbox" name="additionalRoles" value={value} checked={(form.additionalRoles ?? []).includes(value)}
            onChange={event => setForm(old => {
              const current = new Set(old.additionalRoles ?? []);
              if (event.target.checked) current.add(value); else current.delete(value);
              return {...old, additionalRoles: [...current]};
            })}/>
          {title}
        </label>)}
    </div>
  </fieldset>;
}
function PanelScopeFields({prefix, form, setForm, customerOptions, groupOptions, customersError, groupsError}) {
  return <>
    <label htmlFor={prefix+'-customers'}>دامنهٔ مشتریان (اختیاری)</label>
    <select id={prefix+'-customers'} name="customerScope" multiple size={Math.min(Math.max(customerOptions.length, 2), 6)}
      value={form.customerScope ?? []} onChange={event => {
        const selected = [...event.target.selectedOptions].map(option => option.value);
        setForm(old => ({...old, customerScope: selected}));
      }}>
      {customerOptions.map(option => <option key={option.value} value={option.value}>{option.label}</option>)}
    </select>
    {customersError && <span className="field-error" role="alert">{customersError}</span>}
    <label htmlFor={prefix+'-groups'}>دامنهٔ گروه‌ها (اختیاری)</label>
    <select id={prefix+'-groups'} name="groupScope" multiple size={Math.min(Math.max(groupOptions.length, 2), 6)}
      value={form.groupScope ?? []} onChange={event => {
        const selected = [...event.target.selectedOptions].map(option => option.value);
        setForm(old => ({...old, groupScope: selected}));
      }}>
      {groupOptions.map(option => <option key={option.value} value={option.value}>{option.label}</option>)}
    </select>
    {groupsError && <span className="field-error" role="alert">{groupsError}</span>}
    <span className="help">دامنهٔ صریح مستقل از تلگرام؛ خالی‌گذاشتن دامنه یعنی بدون دسترسی (هیچ دامنهٔ سراسری ضمنی وجود ندارد).</span>
  </>;
}
function Staff({headers}) {
  const [items,setItems] = useState(null);
  const [loadError,setLoadError] = useState('');
  const [error,setError] = useState('');
  const [notice,setNotice] = useState('');
  const [busy,setBusy] = useState(false);
  const [reload,setReload] = useState(0);
  const [customers,setCustomers] = useState([]);
  const [customersError,setCustomersError] = useState('');
  const [groups,setGroups] = useState([]);
  const [groupsError,setGroupsError] = useState('');
  const [createOpen,setCreateOpen] = useState(false);
  const [createForm,setCreateForm] = useState({username:'', displayName:'', primaryRole:'operator', additionalRoles:[], customerScope:[], groupScope:[]});
  const [createError,setCreateError] = useState('');
  const [editTarget,setEditTarget] = useState(null);
  const [editForm,setEditForm] = useState({displayName:'', primaryRole:'operator', additionalRoles:[], customerScope:[], groupScope:[]});
  const [editError,setEditError] = useState('');
  const [tempPass,setTempPass] = useState(null);
  const [copyNote,setCopyNote] = useState('');
  const [copyError,setCopyError] = useState('');
  const secretRef = useRef(null);
  const [approval,setApproval] = useState(null);
  const approvalControl = useRef(null);

  useEffect(() => () => { approvalControl.current?.stop?.(); }, []);

  useEffect(() => {
    let alive = true;
    setLoadError('');
    fetch('/api/panel-accounts', {headers, cache:'no-store'})
      .then(async response => {
        const value = await response.json().catch(()=>({}));
        if (!alive) return;
        if (!response.ok) throw new Error(value.error || (response.status===401 ? 'نشست شما معتبر نیست؛ دوباره وارد شوید.' : 'خواندن حساب‌های پنل ممکن نیست.'));
        setItems(Array.isArray(value.items) ? value.items : []);
      })
      .catch(failure => { if (alive) { setItems(null); setLoadError(failure.message); } });
    return () => { alive = false; };
  }, [headers.Authorization, reload]);

  useEffect(() => {
    let alive = true;
    setCustomersError('');
    fetch('/api/customers?page=1&pageSize=100', {headers, cache:'no-store'})
      .then(async response => {
        const value = await response.json().catch(()=>({}));
        if (!alive) return;
        if (!response.ok) throw new Error(value.error || 'خواندن فهرست مشتریان ممکن نیست.');
        setCustomers(value.items ?? []);
      })
      .catch(failure => { if (alive) { setCustomers([]); setCustomersError(failure.message); } });
    return () => { alive = false; };
  }, [headers.Authorization]);

  useEffect(() => {
    let alive = true;
    setGroupsError('');
    fetch('/api/state', {headers, cache:'no-store'})
      .then(async response => {
        const value = await response.json().catch(()=>({}));
        if (!alive) return;
        if (!response.ok) throw new Error(value.error || 'خواندن فهرست گروه‌ها ممکن نیست.');
        setGroups(Array.isArray(value.state?.groups) ? value.state.groups : []);
      })
      .catch(failure => { if (alive) { setGroups([]); setGroupsError(failure.message); } });
    return () => { alive = false; };
  }, [headers.Authorization]);

  const reloadRows = () => setReload(value => value + 1);
  const openTempPassword = (password, account, fallbackName) => {
    setTempPass({password, username: account?.username ?? '', displayName: account?.displayName ?? fallbackName ?? ''});
    setCopyNote(''); setCopyError('');
  };
  const closeTempPassword = () => { setTempPass(null); setCopyNote(''); setCopyError(''); };

  function waitForPanelApproval(prompt, send) {
    return new Promise((resolve, reject) => {
      let settled = false, inFlight = false, timer = null;
      const control = {
        stop: () => { settled = true; if (timer) { clearTimeout(timer); timer = null; } if (approvalControl.current === control) approvalControl.current = null; },
        check: () => { if (timer) { clearTimeout(timer); timer = null; } void attempt(); },
        cancel: async () => {
          try { await fetch('/api/approvals/' + prompt.id + '/cancel', {method:'POST', headers, cache:'no-store'}); } catch { /* cancel is best effort */ }
          if (!settled) { const failure = new Error('عملیات لغو شد.'); failure.cancelled = true; fail(failure); }
        }
      };
      const cleanup = () => { if (timer) { clearTimeout(timer); timer = null; } if (approvalControl.current === control) approvalControl.current = null; setApproval(null); };
      const finish = response => { if (settled) return; settled = true; cleanup(); resolve(response); };
      const fail = failure => { if (settled) return; settled = true; cleanup(); reject(failure); };
      async function attempt() {
        if (settled || inFlight) return;
        inFlight = true;
        try {
          const result = await send(prompt.id);
          if (settled) return;
          if (result.status === 403) {
            const value = await result.clone().json().catch(()=>({}));
            if (value.approvalPending) {
              setApproval(current => current && current.id === prompt.id ? {...current, pending: true} : current);
              return;
            }
          }
          finish(result);
        } catch { /* transient network issue: keep waiting */ }
        finally { inFlight = false; if (!settled) timer = setTimeout(attempt, 1200); }
      }
      approvalControl.current = control;
      setApproval({id: prompt.id, action: prompt.action, expires: prompt.expires, pending: false});
      timer = setTimeout(attempt, 600);
    });
  }

  async function requestPanelAccount(path, body, method) {
    const send = approvalId => fetch('/api/' + path, {
      method, body, cache:'no-store',
      headers:{...headers, 'Content-Type':'application/json', ...(approvalId ? {'X-GoldSettle-Approval': approvalId} : {})}
    });
    const response = await send();
    if (response.status !== 403) return response;
    const value = await response.clone().json().catch(()=>({}));
    if (!value.approvalRequired || !value.approval) return response;
    const prompt = value.approval;
    if (prompt.command) {
      // Legacy Telegram adapter path (not produced for a panel session; the in-panel challenge
      // carries no command/secret and never opens a Telegram prompt).
      let hint = '';
      while (true) {
        const text = 'این عملیات نیازمند تأیید مستقل تلگرام است. فرمان تأیید را در گفت‌وگوی خصوصی ربات بفرستید.';
        if (window.prompt(hint + text, prompt.command) === null) {
          const cancelled = await fetch('/api/approvals/' + prompt.id + '/cancel', {method:'POST', headers, cache:'no-store'});
          if (!cancelled.ok) throw new Error('لغو تأیید بررسی نشد. از فرمان قبلی استفاده نکنید.');
          throw new Error('عملیات لغو شد.');
        }
        const result = await send(prompt.id);
        if (result.status !== 403 || !(await result.clone().json().catch(()=>({}))).approvalPending) return result;
        hint = 'تأیید هنوز دریافت نشده است. پس از پاسخ ربات دوباره تلاش کنید. ';
      }
    }
    return await waitForPanelApproval(prompt, send);
  }

  const openCreate = () => {
    setCreateForm({username:'', displayName:'', primaryRole:'operator', additionalRoles:[], customerScope:[], groupScope:[]});
    setCreateError(''); setError(''); setNotice(''); setCreateOpen(true);
  };
  const closeCreate = () => { if (busy) return; setCreateOpen(false); setCreateError(''); };

  async function submitCreate() {
    if (busy) return;
    setCreateError(''); setError(''); setNotice('');
    const invalid = validatePanelAccountForm(createForm, 'create');
    if (invalid) { setCreateError(invalid); return; }
    setBusy(true);
    try {
      const body = {
        username: createForm.username.trim().toLowerCase(),
        displayName: createForm.displayName.trim(),
        primaryRole: createForm.primaryRole,
        additionalRoles: (createForm.additionalRoles ?? []).filter(role => role !== createForm.primaryRole),
        customerScope: createForm.customerScope ?? [],
        groupScope: (createForm.groupScope ?? []).map(value => Number(value))
      };
      const result = await requestPanelAccount('panel-accounts', JSON.stringify(body), 'POST');
      const value = await result.json().catch(()=>({}));
      if (!result.ok) throw new Error(staffErrorText(value.error || 'ایجاد حساب پنل انجام نشد.'));
      setCreateOpen(false);
      setNotice('حساب پنل ساخته شد؛ گذرواژهٔ موقت را یک‌بار به کاربر بدهید.');
      if (value.temporaryPassword) openTempPassword(value.temporaryPassword, value.account, createForm.displayName);
      reloadRows();
    } catch (failure) {
      setCreateError(staffErrorText(failure.message));
    } finally { setBusy(false); }
  }

  const openEdit = item => {
    setEditTarget(item);
    setEditForm({
      displayName: item.displayName ?? '',
      primaryRole: panelAssignableRoleOptions.some(([value]) => value === item.primaryRole) ? item.primaryRole : 'operator',
      additionalRoles: [...(item.additionalRoles ?? [])].filter(role => panelAssignableRoleOptions.some(([value]) => value === role)),
      customerScope: [...(item.customerScope ?? [])].map(String),
      groupScope: [...(item.groupScope ?? [])].map(String)
    });
    setEditError(''); setError(''); setNotice('');
  };
  const closeEdit = () => { if (busy) return; setEditTarget(null); setEditError(''); };

  async function submitEdit() {
    if (!editTarget || busy) return;
    setEditError(''); setError(''); setNotice('');
    const isOwner = editTarget.primaryRole === 'owner';
    if (isOwner) {
      const name = String(editForm.displayName ?? '').trim();
      if (!name) { setEditError('نام نمایشی الزامی است.'); return; }
      if (name.length > 100) { setEditError('نام نمایشی باید بین ۱ تا ۱۰۰ نویسه باشد.'); return; }
    } else {
      const invalid = validatePanelAccountForm(editForm, 'edit');
      if (invalid) { setEditError(invalid); return; }
    }
    setBusy(true);
    try {
      const body = isOwner
        ? { displayName: editForm.displayName.trim(), expectedVersion: editTarget.version }
        : {
            displayName: editForm.displayName.trim(),
            primaryRole: editForm.primaryRole,
            additionalRoles: (editForm.additionalRoles ?? []).filter(role => role !== editForm.primaryRole),
            customerScope: editForm.customerScope ?? [],
            groupScope: (editForm.groupScope ?? []).map(value => Number(value)),
            expectedVersion: editTarget.version
          };
      const result = await requestPanelAccount('panel-accounts/' + editTarget.id, JSON.stringify(body), 'PUT');
      const value = await result.json().catch(()=>({}));
      if (!result.ok) throw new Error(staffErrorText(value.error || 'ذخیرهٔ تغییرات انجام نشد.'));
      setEditTarget(null);
      setNotice(isOwner ? 'نام نمایشی مالک ذخیره شد.' : 'تغییرات حساب پنل ذخیره شد.');
      reloadRows();
    } catch (failure) {
      setEditError(staffErrorText(failure.message));
    } finally { setBusy(false); }
  }

  async function rowAction(fn, success) {
    setBusy(true); setError(''); setNotice('');
    try {
      await fn();
      if (success) setNotice(success);
      reloadRows();
    } catch (failure) {
      setError(failure.message || 'عملیات انجام نشد.');
    } finally { setBusy(false); }
  }
  const postPanelAccount = async (path, body) => {
    const result = await requestPanelAccount(path, JSON.stringify(body), 'POST');
    const value = await result.json().catch(()=>({}));
    if (!result.ok) throw new Error(value.error || 'عملیات انجام نشد.');
    return value;
  };
  const resetCredential = async item => {
    if (!window.confirm('با بازنشانی گذرواژه، گذرواژهٔ قبلی نامعتبر و همهٔ نشست‌های این حساب فوراً قطع می‌شود.')) return;
    await rowAction(async () => {
      const value = await postPanelAccount(`panel-accounts/${item.id}/credential/reset`, { expectedVersion: item.version });
      if (!value.temporaryPassword) throw new Error('گذرواژهٔ موقت صادر نشد.');
      openTempPassword(value.temporaryPassword, value.account ?? item, item.displayName);
    }, 'گذرواژهٔ موقت بازنشانی شد.');
  };
  const disableAccount = async item => {
    if (!window.confirm('با غیرفعال‌سازی، دسترسی این حساب پنل فوراً قطع می‌شود.')) return;
    await rowAction(() => postPanelAccount(`panel-accounts/${item.id}/disable`, { expectedVersion: item.version }), 'حساب پنل غیرفعال شد.');
  };
  const enableAccount = item => rowAction(() => postPanelAccount(`panel-accounts/${item.id}/enable`, { expectedVersion: item.version }), 'حساب پنل فعال شد.');

  const copyTempPassword = async () => {
    if (!tempPass) return;
    setCopyNote(''); setCopyError('');
    const copied = await copyTextValue(tempPass.password);
    if (copied) setCopyNote('گذرواژه کپی شد.');
    else {
      setCopyError('کپی خودکار ممکن نیست؛ گذرواژه را انتخاب و کپی کنید.');
      secretRef.current?.focus();
      secretRef.current?.select?.();
    }
  };

  const customerOptions = (() => {
    const map = new Map();
    for (const customer of customers) if (customer?.kimiaCode) map.set(String(customer.kimiaCode), staffCustomerLabel(customer));
    for (const item of (items ?? [])) for (const code of (item.customerScope ?? [])) if (!map.has(String(code))) map.set(String(code), String(code));
    if (editTarget) for (const code of (editTarget.customerScope ?? [])) if (!map.has(String(code))) map.set(String(code), String(code));
    return [...map.entries()].map(([value, label]) => ({value, label}));
  })();
  const groupOptions = (() => {
    const map = new Map();
    for (const group of groups) map.set(String(group.chatIdText ?? group.chatId), staffGroupLabel(group));
    for (const item of (items ?? [])) for (const chat of (item.groupScope ?? [])) if (!map.has(String(chat))) map.set(String(chat), 'گروه ' + String(chat));
    if (editTarget) for (const chat of (editTarget.groupScope ?? [])) if (!map.has(String(chat))) map.set(String(chat), 'گروه ' + String(chat));
    return [...map.entries()].map(([value, label]) => ({value, label}));
  })();

  const rows = items ?? [];
  const editIsOwner = editTarget?.primaryRole === 'owner';
  return <section className="staff-screen" aria-label="کاربران و دسترسی پنل">
    <div className="page-head">
      <div>
        <h1>کاربران و دسترسی پنل</h1>
        <p className="lede">ایجاد و مدیریت حساب‌های پنل با نام کاربری، گذرواژهٔ موقت یک‌بارمصرف، نقش‌ها و دامنهٔ صریح مشتری/گروه — مستقل از تلگرام. ورود با نام کاربری و گذرواژه است و در نخستین ورود، تغییر گذرواژهٔ موقت الزامی است.</p>
      </div>
      <button type="button" className="primary" disabled={busy} onClick={openCreate}>حساب پنل جدید</button>
    </div>
    <p className="note">هر تغییر با تأیید مستقل مدیر دیگر درون پنل انجام می‌شود (بدون گذرواژهٔ مجدد و بدون تلگرام). نقش گروه تلگرام و دسترسی اپ مشتری جداگانه‌اند و از این صفحه تغییر نمی‌کنند.</p>
    {error && <p className="error" role="alert">{error}</p>}
    {notice && <p className="note" role="status">{notice}</p>}
    <section className="panel" aria-label="حساب‌های پنل">
      <div className="panel-head"><div><h2>حساب‌های پنل</h2><p>حساب‌های پنل با نام کاربری شناخته می‌شوند؛ نقش اصلی، نقش‌های اضافهٔ غیر مالک، دامنهٔ صریح مشتری/گروه و وضعیت گذرواژه بلافاصله پس از تأیید اعمال می‌شود.</p></div></div>
      <div className="padded">
        {items === null && !loadError && <p className="empty" role="status" aria-busy="true">در حال خواندن حساب‌های پنل…</p>}
        {loadError && <p className="error" role="alert">{loadError} <button type="button" className="sm" onClick={reloadRows}>تلاش دوباره</button></p>}
        {items !== null && rows.length === 0 && <p className="empty">حسابی ثبت نشده است</p>}
        {items !== null && rows.length > 0 && <div className="table"><table className="r-table">
          <thead><tr><th>نام کاربری</th><th>نام نمایشی</th><th>نقش اصلی</th><th>نقش‌های اضافه</th><th>دامنهٔ مشتریان</th><th>دامنهٔ گروه‌ها</th><th>وضعیت</th><th>وضعیت گذرواژه</th><th>عملیات</th></tr></thead>
          <tbody>{rows.map(item => {
            const isOwner = item.primaryRole === 'owner';
            const credential = panelCredentialStatus(item);
            return <tr key={item.id}>
              <td data-l="نام کاربری"><bdi dir="ltr" className="bdi-box">{item.username}</bdi></td>
              <td data-l="نام نمایشی">{item.displayName}</td>
              <td data-l="نقش اصلی"><span className={'tag '+(isOwner ? 'gold' : item.primaryRole === 'manager' ? 'green' : '')}>{roleNames[item.primaryRole] ?? item.primaryRole}</span></td>
              <td data-l="نقش‌های اضافه">{isOwner ? '—' : panelRolesText(item.additionalRoles)}</td>
              <td data-l="دامنهٔ مشتریان">{panelScopeText(item.customerScope)}</td>
              <td data-l="دامنهٔ گروه‌ها">{panelScopeText(item.groupScope)}</td>
              <td data-l="وضعیت">{item.active ? <span className="tag green">فعال</span> : <span className="tag amber">غیرفعال</span>}</td>
              <td data-l="وضعیت گذرواژه"><span className={'tag '+credential.cls}>{credential.text}</span></td>
              <td data-l="عملیات">
                <div className="actions-row">
                  {isOwner
                    ? <><span className="muted">{panelAccountOwnerNote}</span>
                        <button type="button" className="sm" disabled={busy} onClick={()=>openEdit(item)}>ویرایش نام نمایشی</button></>
                    : <>
                        <button type="button" className="sm" disabled={busy} onClick={()=>openEdit(item)}>ویرایش</button>
                        <button type="button" className="sm" disabled={busy} onClick={()=>resetCredential(item)}>بازنشانی گذرواژه</button>
                        {item.active
                          ? <button type="button" className="danger sm" disabled={busy} onClick={()=>disableAccount(item)}>غیرفعال کردن</button>
                          : <button type="button" className="sm" disabled={busy} onClick={()=>enableAccount(item)}>فعال کردن</button>}
                      </>}
                </div>
              </td>
            </tr>;
          })}</tbody>
        </table></div>}
        <p className="help">نقش‌های قابل تخصیص: مدیر، اپراتور، حسابدار، پشتیبان. نقش مالک قابل تخصیص نیست؛ حساب مالک فقط از راه‌اندازی اولیه و کدهای بازیابی مدیریت می‌شود و کنترل گذرواژه یا نقش اضافه ندارد. هر حساب با نام کاربری و گذرواژهٔ موقت یک‌بارمصرف ساخته می‌شود که در نخستین ورود باید تغییر کند؛ فقط هش گذرواژه ذخیره می‌شود و گذرواژهٔ موقت فقط یک‌بار در دیالوگ «گذرواژهٔ موقت» نمایش داده می‌شود.</p>
      </div>
    </section>

    {createOpen && <div className="modal-backdrop"><section className="panel modal-dialog staff-dialog" role="dialog" aria-modal="true" aria-label="حساب پنل جدید">
      <h3>حساب پنل جدید</h3>
      {createError && <p className="error" role="alert">{createError}</p>}
      <label htmlFor="panel-account-create-username">نام کاربری</label>
      <input id="panel-account-create-username" name="username" dir="ltr" autoComplete="off" maxLength={64} value={createForm.username}
        onChange={event=>setCreateForm(old=>({...old, username:event.target.value}))}/>
      <span className="help">نام کاربری یکتا و مستقل از تلگرام؛ بدون فاصله و حداکثر ۶۴ نویسه.</span>
      <label htmlFor="panel-account-create-name">نام نمایشی</label>
      <input id="panel-account-create-name" name="displayName" maxLength={100} value={createForm.displayName}
        onChange={event=>setCreateForm(old=>({...old, displayName:event.target.value}))}/>
      <label htmlFor="panel-account-create-role">نقش اصلی</label>
      <select id="panel-account-create-role" name="primaryRole" value={createForm.primaryRole}
        onChange={event=>setCreateForm(old=>({...old, primaryRole:event.target.value, additionalRoles:(old.additionalRoles ?? []).filter(role=>role!==event.target.value)}))}>
        {panelAssignableRoleOptions.map(([value, title]) => <option key={value} value={value}>{title}</option>)}
      </select>
      <PanelRoleChecks form={createForm} setForm={setCreateForm}/>
      <PanelScopeFields prefix="panel-account-create" form={createForm} setForm={setCreateForm}
        customerOptions={customerOptions} groupOptions={groupOptions} customersError={customersError} groupsError={groupsError}/>
      <div className="form-actions">
        <button type="button" className="primary" disabled={busy} onClick={submitCreate}>ایجاد حساب پنل</button>
        <button type="button" disabled={busy} onClick={closeCreate}>انصراف</button>
      </div>
    </section></div>}

    {editTarget && <div className="modal-backdrop"><section className="panel modal-dialog staff-dialog" role="dialog" aria-modal="true" aria-label={editIsOwner ? 'ویرایش نام نمایشی مالک' : 'ویرایش حساب پنل'}>
      <h3>{editIsOwner ? 'ویرایش نام نمایشی مالک' : 'ویرایش حساب پنل'}</h3>
      <p className="help">نام کاربری: <bdi dir="ltr" className="bdi-box">{editTarget.username}</bdi> — نام کاربری قابل تغییر نیست.</p>
      {editIsOwner && <p className="note">حساب مالک فقط نام نمایشی قابل ویرایش دارد؛ نقش، دامنه، وضعیت و گذرواژهٔ مالک از این صفحه قابل تغییر نیستند.</p>}
      {editError && <p className="error" role="alert">{editError}</p>}
      <label htmlFor="panel-account-edit-name">نام نمایشی</label>
      <input id="panel-account-edit-name" name="displayName" maxLength={100} value={editForm.displayName}
        onChange={event=>setEditForm(old=>({...old, displayName:event.target.value}))}/>
      {!editIsOwner && <>
        <label htmlFor="panel-account-edit-role">نقش اصلی</label>
        <select id="panel-account-edit-role" name="primaryRole" value={editForm.primaryRole}
          onChange={event=>setEditForm(old=>({...old, primaryRole:event.target.value, additionalRoles:(old.additionalRoles ?? []).filter(role=>role!==event.target.value)}))}>
          {panelAssignableRoleOptions.map(([value, title]) => <option key={value} value={value}>{title}</option>)}
        </select>
        <PanelRoleChecks form={editForm} setForm={setEditForm}/>
        <PanelScopeFields prefix="panel-account-edit" form={editForm} setForm={setEditForm}
          customerOptions={customerOptions} groupOptions={groupOptions} customersError={customersError} groupsError={groupsError}/>
      </>}
      <div className="form-actions">
        <button type="button" className="primary" disabled={busy} onClick={submitEdit}>ذخیرهٔ تغییرات</button>
        <button type="button" disabled={busy} onClick={closeEdit}>انصراف</button>
      </div>
    </section></div>}

    {approval && <div className="modal-backdrop"><section className="panel modal-dialog staff-dialog staff-approval-dialog" role="dialog" aria-modal="true" aria-label="در انتظار تأیید مستقل مدیر">
      <h3>در انتظار تأیید مستقل مدیر</h3>
      <p className="help">عملیات «{approval.action}» نیازمند تأیید مستقل یک مدیر دیگر درون پنل است؛ هیچ گذرواژهٔ مجدد یا تأیید تلگرامی لازم نیست.</p>
      <p className="note" role="status">{approval.pending ? 'تأیید هنوز ثبت نشده است؛ پس از تأیید مدیر، عملیات به‌صورت خودکار ادامه می‌یابد.' : 'در انتظار تأیید مدیر…'}</p>
      <p className="help">اعتبار درخواست تا {currentTime(approval.expires)}</p>
      <div className="form-actions">
        <button type="button" className="primary" onClick={()=>approvalControl.current?.check()}>بررسی و ادامه</button>
        <button type="button" onClick={()=>approvalControl.current?.cancel()}>لغو درخواست</button>
      </div>
    </section></div>}

    {tempPass && <div className="modal-backdrop"><section className="panel modal-dialog staff-dialog staff-key-dialog" role="dialog" aria-modal="true" aria-label="گذرواژهٔ موقت">
      <h3>گذرواژهٔ موقت</h3>
      <p className="help">گذرواژهٔ موقت حساب «{tempPass.displayName}» (نام کاربری: <bdi dir="ltr" className="bdi-box">{tempPass.username}</bdi>)</p>
      <p className="note">این گذرواژه فقط یک‌بار نمایش داده می‌شود؛ آن را در جای امن به کاربر بدهید. پنل آن را ذخیره نمی‌کند و در نخستین ورود باید تغییر کند.</p>
      {copyNote && <p className="note" role="status">{copyNote}</p>}
      {copyError && <p className="error" role="alert">{copyError}</p>}
      <div className="staff-key-box temp-pass-box" dir="ltr"><code ref={secretRef}>{tempPass.password}</code></div>
      <div className="form-actions">
        <button type="button" onClick={copyTempPassword}>کپی گذرواژه</button>
        <button type="button" className="primary" onClick={closeTempPassword}>بستن</button>
      </div>
    </section></div>}
  </section>;
}

function LogoutButton({onLogout, busy}) {
  return <button type="button" className="logout-btn" aria-label="خروج از حساب" title="خروج از حساب" disabled={busy} onClick={onLogout}>
    <svg className="ico" viewBox="0 0 24 24" aria-hidden="true" focusable="false"><path d="M10 5H6a2 2 0 0 0-2 2v10a2 2 0 0 0 2 2h4M14 8l4 4-4 4M18 12H9"/></svg>
    <span aria-hidden="true">خروج</span>
  </button>;
}

function LoginCard({busy, error, notice, onSubmit}) {
  return <div className="login-wrap"><main className="login-card login-screen">
    <div className="brand-lg"><div className="logo" aria-hidden="true">GS</div><div><strong>GoldSettle</strong><small>دفتر تسویهٔ طلا · پنل کارکنان</small></div></div>
    <h1>ورود به پنل</h1>
    <p className="lede">این پنل ویژهٔ کارکنان مجاز است. نام کاربری و گذرواژهٔ خود را وارد کنید.</p>
    <form onSubmit={onSubmit}>
      <div className="login-field">
        <label htmlFor="login-username">نام کاربری</label>
        <p className="login-hint" id="login-username-hint">نام کاربری اختصاصی شما</p>
        <input id="login-username" name="username" autoComplete="username" type="text" required dir="ltr" aria-describedby="login-username-hint"/>
      </div>
      <div className="login-field">
        <label htmlFor="login-password">گذرواژه</label>
        <input id="login-password" name="password" autoComplete="current-password" type="password" required dir="ltr"/>
      </div>
      <fieldset className="login-role-field">
        <legend>نقش پنل</legend>
        <div className="role-grid" role="group" aria-label="نقش‌های پنل">
          {LOGIN_ROLES.map(role => <label className="role-card role-option" key={role}>
            <input type="radio" name="role" value={role} required aria-label={roleNames[role]}/>
            <span className="role-option-text"><strong>{roleNames[role]}</strong><small>{loginRoleDescriptions[role]}</small></span>
          </label>)}
        </div>
      </fieldset>
      {notice && <p className="note" role="status">{notice}</p>}
      {error && <p className="error" role="alert">{error}</p>}
      <Button primary type="submit" aria-label="ورود" disabled={busy}>ورود به پنل</Button>
    </form>
    <p className="login-foot">ورود فقط با نام کاربری و گذرواژهٔ حساب پنل امکان‌پذیر است.</p>
  </main></div>;
}

function ForcedPasswordChange({busy, error, onSubmit, onLogout}) {
  return <div className="login-wrap"><main className="login-card login-force-change">
    <div className="brand-lg"><div className="logo" aria-hidden="true">GS</div><div><strong>GoldSettle</strong><small>دفتر تسویهٔ طلا · پنل کارکنان</small></div></div>
    <h1>تغییر گذرواژه</h1>
    <p className="lede">برای ادامه، گذرواژهٔ جدید را تعیین کنید.</p>
    <form onSubmit={onSubmit}>
      <div className="login-field">
        <label htmlFor="change-current-password">گذرواژهٔ فعلی</label>
        <input id="change-current-password" name="currentPassword" autoComplete="current-password" type="password" required dir="ltr"/>
      </div>
      <div className="login-field">
        <label htmlFor="change-new-password">گذرواژهٔ جدید</label>
        <input id="change-new-password" name="newPassword" autoComplete="new-password" type="password" required dir="ltr"/>
      </div>
      <div className="login-field">
        <label htmlFor="change-confirm-password">تکرار گذرواژهٔ جدید</label>
        <input id="change-confirm-password" name="confirmPassword" autoComplete="new-password" type="password" required dir="ltr"/>
      </div>
      {error && <p className="error" role="alert">{error}</p>}
      <Button primary type="submit" disabled={busy}>ذخیرهٔ گذرواژه</Button>
    </form>
    <p className="login-foot"><LogoutButton onLogout={onLogout} busy={busy}/></p>
  </main></div>;
}

function App() {
  const [data,setData] = useState(null);
  const [session,setSession] = useState(null);
  const token = session?.token || '';
  const mustChangePassword = Boolean(session?.mustChangePassword);
  const [authError,setAuthError] = useState('');
  const [loginNotice,setLoginNotice] = useState('');
  const [forcedError,setForcedError] = useState('');
  const [logoutBusy,setLogoutBusy] = useState(false);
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

  async function refresh(activeToken = token) {
    if (!activeToken) return;
    const id = ++refreshId.current;
    try {
      const response = await fetch('/api/state', {cache:'no-store', headers:{Authorization:'Bearer '+activeToken}, signal:AbortSignal.timeout(10000)});
      if (response.status===401) {
        if (id > appliedRefreshId.current) {
          appliedRefreshId.current=id;setData(null);
          setSession(current => current && current.token===activeToken ? null : current);
          setLoginNotice('نشست شما منقضی شده است؛ دوباره وارد شوید.');
        }
        return;
      }
      if (response.status===403) {
        const value = await response.json().catch(()=>({}));
        if (value.passwordChangeRequired) {
          if (id > appliedRefreshId.current) {
            appliedRefreshId.current=id;setData(null);
            setSession(current => current && current.token===activeToken ? {...current, mustChangePassword:true} : current);
            setForcedError('');
          }
          return;
        }
        if (id > appliedRefreshId.current) {appliedRefreshId.current=id;setRefreshError(value.error || 'دسترسی مجاز نیست.');}
        return;
      }
      if (!response.ok) throw new Error('خواندن وضعیت ناموفق بود.');
      const current = await response.json();
      if (id > appliedRefreshId.current) {appliedRefreshId.current = id;setData(current);setRefreshError('');setAuthError('');setLoginNotice('');}
    } catch (e) {
      if (id > appliedRefreshId.current) {appliedRefreshId.current = id;setRefreshError('وضعیت پنل به‌روز نیست؛ آخرین داده نمایش داده می‌شود.');}
    }
  }
  useEffect(() => {
    if (!token || mustChangePassword) return;
    const load = () => refresh(token).catch(e => setError(e.message));
    load();
    const timer = setInterval(load, 5000);
    return () => clearInterval(timer);
  }, [token, mustChangePassword]);

  async function submitLogin(event) {
    event.preventDefault();
    const form = new FormData(event.currentTarget);
    const username = String(form.get('username') || '');
    const password = String(form.get('password') || '');
    const role = String(form.get('role') || '');
    setAuthError('');setLoginNotice('');
    if (!role) { setAuthError('نقش پنل را انتخاب کنید.'); return; }
    setBusy(true);
    try {
      const response = await fetch('/api/auth/login', {method:'POST', cache:'no-store',
        headers:{'Content-Type':'application/json'}, body:JSON.stringify({username, password, role}),
        signal:AbortSignal.timeout(15000)});
      const value = await response.json().catch(()=>({}));
      if (!response.ok) { setAuthError(typeof value.error==='string' ? value.error : authGenericError); return; }
      setData(null);setError('');setNotice('');setForcedError('');setRefreshError('');setAuthError('');
      setSession({token:value.sessionToken, role:value.role, mustChangePassword:Boolean(value.mustChangePassword),
        account:value.account, expiresAt:value.expiresAt});
    } catch (e) { setAuthError('ارتباط با سرور برقرار نشد. دوباره تلاش کنید.'); }
    finally { setBusy(false); }
  }

  async function submitPasswordChange(event) {
    event.preventDefault();
    const form = new FormData(event.currentTarget);
    const currentPassword = String(form.get('currentPassword') || '');
    const newPassword = String(form.get('newPassword') || '');
    const confirmPassword = String(form.get('confirmPassword') || '');
    setForcedError('');
    if (newPassword !== confirmPassword) { setForcedError('تکرار گذرواژهٔ جدید مطابقت ندارد.'); return; }
    const activeToken = session?.token;
    if (!activeToken) return;
    setBusy(true);
    try {
      const response = await fetch('/api/auth/password/change', {method:'POST', cache:'no-store',
        headers:{'Content-Type':'application/json', Authorization:'Bearer '+activeToken},
        body:JSON.stringify({currentPassword, newPassword}), signal:AbortSignal.timeout(15000)});
      const value = await response.json().catch(()=>({}));
      if (!response.ok) { setForcedError(typeof value.error==='string' ? value.error : 'تغییر گذرواژه انجام نشد.'); return; }
      setData(null);
      setSession(current => current && current.token===activeToken ? {...current, mustChangePassword:false} : current);
    } catch (e) { setForcedError('ارتباط با سرور برقرار نشد. دوباره تلاش کنید.'); }
    finally { setBusy(false); }
  }

  async function logout() {
    const activeToken = session?.token;
    setLogoutBusy(true);
    refreshId.current += 1; appliedRefreshId.current = refreshId.current;
    // Clear the in-memory session and stop polling immediately; wait briefly so an already
    // in-flight /api/state request settles before the server revokes the token.
    setSession(null);setData(null);setSelected(null);setError('');setNotice('');setRefreshError('');
    setAuthError('');setForcedError('');setLoginNotice('');
    try {
      if (activeToken) {
        await new Promise(resolve => setTimeout(resolve, 60));
        await fetch('/api/auth/logout', {method:'POST', cache:'no-store',
          headers:{'Content-Type':'application/json', Authorization:'Bearer '+activeToken},
          body:'{}', signal:AbortSignal.timeout(10000)}).catch(()=>{});
      }
    } finally {
      setLogoutBusy(false);
    }
  }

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

  if (!session) return <LoginCard busy={busy} error={authError} notice={loginNotice} onSubmit={submitLogin}/>;
  if (mustChangePassword) return <ForcedPasswordChange busy={busy} error={forcedError} onSubmit={submitPasswordChange} onLogout={logout}/>;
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
            <LogoutButton onLogout={logout} busy={logoutBusy}/>
            <span className="role-chip">{roleNames[data.role]}</span>
            {data.telegram && <span>{data.telegram==='offline'?'تلگرام آفلاین':data.telegram}</span>}
            <button type="button" className="icon-btn" aria-label="تغییر روشنایی" title="تغییر روشنایی" onClick={toggleTheme}>{theme==='dark'?'☀':'☾'}</button>
          </div>
        </header>
        <main dir="rtl">
          {error && <p className="error" role="alert">{error}</p>}
          {notice && <p className="note" role="status">{notice}</p>}
          <ManagerDashboard headers={headers} request={panelRequest}/>
          <QueueWarningPanel headers={headers}/>
          <SettlementDay headers={headers} post={post} busy={busy}/>
        </main>
      </div>
    </div>;
    const accessRole = roleNames[data.role];
    return <div className="login-wrap"><main className="login-card access-card">
      <div className="brand-lg"><div className="logo" aria-hidden="true">GS</div><div><strong>GoldSettle</strong><small>دفتر تسویهٔ طلا · پنل کارکنان</small></div></div>
      <h1>ورود به پنل</h1>
      <p className="lede">این پنل ویژهٔ کارکنان مجاز است.</p>
      <div className="login-access" role="alert">
        {accessRole && <span className="role-chip">{accessRole}</span>}
        <p className="error">{accessRole ? `نقش ${accessRole} به صفحه‌های پنل دسترسی ندارد.` : 'نقش شما به صفحه‌های پنل دسترسی ندارد.'}</p>
      </div>
      <p className="login-foot"><LogoutButton onLogout={logout} busy={logoutBusy}/></p>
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
  const actions = {dashboard:'داشبورد تسویه',inbox:'صف پیام‌ها',trades:'معاملات و ارزش‌گذاری',requests:'درخواست‌های حساب',reviews:'صف بررسی فیش',settlement:'بستن روز و موارد زمانی',orders:'دستورهای پرداخت',groups:'اتصال گروه‌ها',customers:'مدیریت مشتریان',staff:'کاربران و دسترسی پنل',authority:'هشدار صف',activity:'سابقه ارسال و دریافت',creditor:'ماندهٔ طلبکار مشتری'};
  if (data.role==='accountant') {delete actions.reviews;delete actions.requests;delete actions.settlement;}
  if (data.role!=='accountant') delete actions.creditor;
  if (data.role && data.role!=='owner') {delete actions.groups;delete actions.customers;delete actions.staff;delete actions.authority;delete actions.activity;}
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
          <LogoutButton onLogout={logout} busy={logoutBusy}/>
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
      {tab==='trades' ? <Trades headers={headers} role={data.role}/> : tab==='staff' && canOwn ? <Staff headers={headers}/> : <>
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
      {tab==='groups' && canOwn && <GroupAccess headers={headers} refresh={refresh} post={post} busy={busy} state={state} customerCodes={customerCodes} canOwn={canOwn}/>}
      {tab==='dashboard' && <ManagerDashboard headers={headers} request={panelRequest}/>}
      {tab==='authority' && <QueueWarningPanel headers={headers}/>}
      {tab==='settlement' && <SettlementDay headers={headers} post={post} busy={busy} openRow={openRow}/>}
      {tab==='reviews' && <ReviewQueue headers={headers} state={state} initialMessage={selected} download={download} role={data.role}/>}
      {tab==='creditor' && data.role==='accountant' && <CreditorBalanceScreen headers={headers}/>}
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
      </>}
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

const shareStatusLabels = { pending:'در انتظار ثبت', applied:'اعمال‌شده', invalidated:'بی‌اعتبارشده' };

// D05U — S-05 (Q-17 approved 2026-12-24; Q-22 approved 2026-12-25): read-only shares of one
// receipt, deterministic closest-amount allocation order and remaining receipt per step.
// Shares are rendered only from the server's additive read model (shares, sharesTotalIrr,
// sharesSumMatchesGross); posting never duplicates a backend endpoint and delegates to the
// existing review command flow, while the existing mock posting worker applies shares once.
function MultiObligationShares({item,formSubmit,busy}) {
  const shares = Array.isArray(item.shares) ? item.shares : null;
  const planPresent = (item.match?.obligationShares?.length ?? 0) > 0;
  if (shares === null && !planPresent) return null;
  const gross = item.amountIrr ?? item.match?.grossIrr ?? null;
  const total = item.sharesTotalIrr ?? null;
  const ordered = shares ? [...shares].sort((left,right)=>(left.order??0)-(right.order??0)) : [];
  const mismatch = shares ? (item.sharesSumMatchesGross === false ||
    (total != null && gross != null && BigInt(total) !== BigInt(gross))) : false;
  const difference = mismatch && total != null && gross != null && BigInt(gross) > BigInt(total)
    ? (BigInt(gross) - BigInt(total)).toString() : null;
  const single = ordered.length === 1;
  const allApplied = ordered.length > 0 && ordered.every(share=>share.status === 'applied');
  const money = value => value == null ? '—' : fa.format(BigInt(value)) + ' ریال';
  const shareTable = <Table head={['تعهد','سمت','سررسید','مبلغ اصلی','مانده پیش از ثبت','سهم این فیش','ماندهٔ باقی‌ماندهٔ فیش در این گام','وضعیت سهم']}>
    {ordered.map(share=><tr key={share.obligationId}>
      <td><bdi>{share.obligationId}</bdi></td>
      <td>{tradeObligationSide(share.side)}</td>
      <td><bdi>{share.due ? formatPersianDate(share.due) : '—'}</bdi></td>
      <td>{money(share.originalIrr)}</td>
      <td>{money(share.openIrr)}</td>
      <td><strong>{money(share.shareIrr)}</strong></td>
      <td>{money(share.remainingAfterIrr)}</td>
      <td><span className={'tag ' + (share.status === 'applied' ? 'green' : share.status === 'invalidated' ? 'danger' : 'amber')}>{shareStatusLabels[share.status] ?? share.status}</span></td>
    </tr>)}
  </Table>;
  return <section className="subpanel shares-panel" aria-label="سهم‌های چندتعهدی فیش">
    <h3>سهم‌های چندتعهدی فیش</h3>
    <div className="metrics">
      <article><span>مبلغ ناخالص فیش</span><strong>{money(gross)}</strong></article>
      <article><span>مجموع سهم‌های تعهدات</span><strong>{money(total)}</strong>
        {shares && item.sharesSumMatchesGross === true && <small><span className="tag green">برابر با مبلغ ناخالص</span></small>}
        {mismatch && <small><span className="tag danger">نابرابر با مبلغ فیش</span></small>}
      </article>
      <article><span>تعداد تعهدات</span><strong>{shares ? (single ? 'یک تعهد' : fa.format(ordered.length)) : '—'}</strong>
        {shares && <small>{fa.format(ordered.length)} سهم</small>}</article>
      <article><span>اسناد کیمیا</span><strong>یک جفت</strong><small>ثبت یک‌بار برای کل فیش</small></article>
    </div>
    {mismatch && <p className="error" role="alert">مجموع سهم‌ها با مبلغ ناخالص فیش برابر نیست{difference != null && <>؛ اختلاف {money(difference)}</>}. ثبت تا اصلاح یا ارجاع به بررسی ممکن نیست.</p>}
    {shares === null
      ? <p className="empty">سهم چندتعهدی برای این فیش ثبت نشده است؛ فیش‌های یک‌تعهدی از مسیر موجود تطبیق و ثبت می‌شوند.</p>
      : single
        ? <details className="shares-single"><summary>یک تعهد · <bdi>{ordered[0].obligationId}</bdi> · {money(ordered[0].shareIrr)}</summary>{shareTable}</details>
        : shareTable}
    <p className="note">تخصیص با الگوریتم مصوب «نزدیک‌ترین ماندهٔ تعهد به مبلغ باقی‌ماندهٔ فیش» در هر گام و با اولویت تعهد قدیمی‌تر در فاصلهٔ برابر انجام می‌شود. مجموع سهم‌ها برابر مبلغ ناخالص فیش است و هر تعهد فقط تا ماندهٔ خود و یک‌بار کاهش می‌یابد. مازاد بر مجموع تعهدات به‌عنوان سهم تعهد ثبت نمی‌شود و از مسیر تقسیم موجود («سهم عادی / سهم مازاد») می‌رود.</p>
    {shares && <div className="shares-actions">
      <form onSubmit={formSubmit('recheck')}>
        <input type="hidden" name="reason" value="ثبت جفت سند و اعمال سهم‌ها"/>
        <Button primary type="submit" disabled={busy || mismatch || !item.mine || item.status === 'rejected'}>ثبت جفت سند و اعمال سهم‌ها</Button>
      </form>
      {allApplied && <p className="note" role="status">جفت سند کیمیا ثبت شد و سهم‌ها یک‌بار اعمال شدند.</p>}
    </div>}
    {shares && <details className="shares-escalate">
      <summary>ارجاع به بررسی</summary>
      <form className="entryform" onSubmit={formSubmit('escalate')}>
        <label>دلیل ارجاع به بررسی<input name="reason" required maxLength={500}/></label>
        <Button type="submit" disabled={busy || !item.mine}>ارجاع به بررسی</Button>
      </form>
    </details>}
  </section>;
}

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

// D06AU (S-09; Q-09 approved 2026-12-25): Operator non-collection report and reconciliation status.
// Read from the existing D06A1 contract GET /api/payments/{paymentId}/collection; the report uses the
// existing Operator-only POST /api/payments/{paymentId}/non-payment (panel approval). No positive
// collection confirmation, objection-period or assumed bank collection controls are rendered.
const nonCollectionStatusLabels = {unknown:'نامشخص', reported_unpaid:'عدم واریز گزارش شده', corrected:'اصلاح تأیید شد'};
const nonCollectionStatusTags = {unknown:'', reported_unpaid:'amber', corrected:'green'};
const nonCollectionReconciliationLabels = {
  reported:'گزارش ثبت شد', correction_queued:'در صف اصلاح حسابداری', corrected:'اصلاح تأیید شد',
  late_review:'نیازمند بررسی هم‌ترازی'
};
const nonCollectionCorrectionLabels = {
  ready:'در صف اصلاح حسابداری', submitted:'در صف اصلاح حسابداری', partial:'ثبت ناقص',
  unknown:'نتیجهٔ نامعلوم، بررسی دستی', verified:'اصلاح تأیید شد', correctiveReview:'نیاز به تطبیق مالی'
};
const nonCollectionAuditLabels = {
  non_payment_report:'ثبت گزارش عدم وصول', payment_posting:'ثبت مالی', sensitive_approval:'تأیید مستقل تلگرام'
};
function nonCollectionAuditFields(outcome) {
  const fields = {};
  for (const part of String(outcome ?? '').split(';')) {
    const index = part.indexOf('=');
    if (index > 0) fields[part.slice(0, index)] = part.slice(index + 1);
  }
  return fields;
}
function nonCollectionAuditSummary(event) {
  const fields = nonCollectionAuditFields(event.outcome);
  if (event.kind === 'non_payment_report') {
    const parts = [];
    if (fields.status) parts.push('وضعیت: ' + (nonCollectionReconciliationLabels[fields.status] ?? fields.status));
    if (fields.late === 'true') parts.push('دیرهنگام');
    else if (fields.onTime === 'true') parts.push('به‌موقع');
    if (fields.anchorAmbiguous === 'true') parts.push('روز لنگر نامشخص');
    if (fields.edge && fields.edge !== 'none') parts.push('لبه: ' + fields.edge);
    if (fields.reportedAt) parts.push('زمان گزارش: ' + currentTime(fields.reportedAt));
    return parts.join(' · ') || 'ثبت شد';
  }
  if (event.kind === 'sensitive_approval') {
    const parts = [];
    if (fields.action) parts.push('عملیات: ' + (fields.action === 'NonPayment' ? 'گزارش عدم واریز' : fields.action));
    if (fields.outcome) parts.push('نتیجه: ' + fields.outcome);
    return parts.join(' · ') || 'رویداد تأیید';
  }
  if (event.kind === 'payment_posting') {
    const parts = [];
    if (fields.action) parts.push(fields.action);
    if (fields.status) parts.push(fields.status);
    if (fields.key) parts.push('کلید: ' + fields.key);
    return parts.join(' · ') || 'رویداد ثبت مالی';
  }
  return 'رویداد';
}
function tehranDayOf(value) {
  if (!value) return null;
  return new Intl.DateTimeFormat('en-CA', {timeZone:'Asia/Tehran', year:'numeric', month:'2-digit', day:'2-digit'})
    .format(new Date(value));
}

function NonCollectionPanel({item, headers, onChanged}) {
  const payments = [...new Set((item.postings ?? []).map(posting => posting.paymentId).filter(Boolean))];
  const key = payments.join('|');
  const [views, setViews] = useState({});
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [busyId, setBusyId] = useState('');
  const [drafts, setDrafts] = useState({});
  const [confirmId, setConfirmId] = useState('');
  const [notices, setNotices] = useState({});
  const requestRef = useRef(0);
  const retryRef = useRef({});

  async function loadCollections() {
    const request = ++requestRef.current;
    if (!payments.length) { setLoading(false); return; }
    try {
      const next = {};
      for (const paymentId of payments) {
        const result = await panelRequest('payments/' + paymentId + '/collection', undefined, headers);
        const body = await result.json().catch(() => ({}));
        if (!result.ok) throw new Error(body.error || 'خواندن وضعیت عدم وصول ممکن نیست.');
        next[paymentId] = body;
      }
      if (request === requestRef.current) { setViews(next); setError(''); }
    } catch (problem) {
      if (request === requestRef.current) setError(problem.message);
    } finally {
      if (request === requestRef.current) setLoading(false);
    }
  }

  useEffect(() => {
    setLoading(true);
    setViews({});
    setError('');
    setConfirmId('');
    setDrafts({});
    setNotices({});
    void loadCollections();
    return () => { ++requestRef.current; };
  }, [key]);

  if (!payments.length) return null;

  function startConfirm(event, paymentId) {
    event.preventDefault();
    const form = event.currentTarget;
    if (!form.reportValidity()) return;
    const values = Object.fromEntries(new FormData(form));
    if (!String(values.reason ?? '').trim() || !String(values.evidence ?? '').trim()) {
      setError('دلیل و مستند گزارش عدم وصول الزامی است.');
      return;
    }
    setError('');
    setDrafts(previous => ({...previous, [paymentId]: values}));
    setConfirmId(paymentId);
  }

  async function submitReport(paymentId, view) {
    const draft = drafts[paymentId];
    if (!draft) return;
    const command = {
      reason: String(draft.reason ?? '').trim(),
      evidence: String(draft.evidence ?? '').trim(),
      note: String(draft.note ?? '').trim() || null,
      expectedVersion: view.version
    };
    const payload = JSON.stringify(command);
    if (!retryRef.current[paymentId] || retryRef.current[paymentId].payload !== payload)
      retryRef.current[paymentId] = {payload, key: crypto.randomUUID()};
    setBusyId(paymentId);
    setError('');
    try {
      const body = JSON.stringify({...command, key: retryRef.current[paymentId].key});
      const result = await panelRequest('payments/' + paymentId + '/non-payment', body, headers);
      const resultBody = await result.json().catch(() => ({}));
      if (!result.ok) throw new Error(resultBody.error || 'گزارش عدم وصول ثبت نشد.');
      retryRef.current[paymentId] = null;
      setConfirmId('');
      setDrafts(previous => ({...previous, [paymentId]: undefined}));
      const fresh = await panelRequest('payments/' + paymentId + '/collection', undefined, headers);
      const freshView = await fresh.json().catch(() => ({}));
      if (fresh.ok) {
        const late = freshView.report?.lateFlag === true || freshView.reconciliationStatus === 'late_review';
        setNotices(previous => ({...previous, [paymentId]: late
          ? 'گزارش دیرهنگام ثبت شد و برای بررسی هم‌ترازی علامت‌گذاری شد؛ اصلاح خودکار اعمال نشد.'
          : 'گزارش عدم وصول ثبت شد؛ اصلاح حسابداری طبق سازوکار موجود در صف قرار گرفت و اثر مالی دوباره اعمال نشد.'}));
      }
      await loadCollections();
      onChanged?.();
    } catch (problem) {setError(problem.message);}
    finally {setBusyId('');}
  }

  return <section className="subpanel non-collection-panel" aria-label="گزارش عدم وصول و هم‌ترازی">
    <h3>گزارش عدم وصول و هم‌ترازی</h3>
    <p className="note">فیش پرداخت معتبر پس از کنترل‌های اعتبارسنجی موجود، پرداخت محسوب می‌شود و وصول بانک فرض نمی‌شود (Q-09). گزارش عدم وصول تا ساعت ۱۸:۰۰ تهران در همان روز لنگر ممکن است؛ اصلاح حسابداری فقط از سازوکار مصوب موجود و بدون اثر مالی دوباره در صف قرار می‌گیرد و گزارش دیرهنگام یا روز لنگر نامشخص فقط برای بررسی هم‌ترازی علامت‌گذاری می‌شود.</p>
    {loading && <p role="status">در حال خواندن وضعیت عدم وصول…</p>}
    {error && <p className="error" role="alert">{error}</p>}
    {payments.map(paymentId => {
      const view = views[paymentId];
      if (!view) return null;
      const report = view.report;
      const correction = view.correction;
      const collection = view.collectionStatus ?? 'unknown';
      const reconciliation = view.reconciliationStatus;
      const reconciliationText = reconciliation
        ? (nonCollectionReconciliationLabels[reconciliation] ?? reconciliation) : 'گزارش ثبت نشده است';
      const late = report?.lateFlag === true || reconciliation === 'late_review';
      const ambiguous = report?.anchorAmbiguous === true;
      const dueText = view.dueAt ? `${formatPersianDate(tehranDayOf(view.dueAt))} · ۱۸:۰۰ تهران` : 'نامشخص';
      const correctionText = correction
        ? (nonCollectionCorrectionLabels[correction.state] ?? postingLabels[correction.state] ?? correction.state ?? 'در صف اصلاح حسابداری')
        : 'اصلاحی در صف نیست';
      return <div className="non-collection-payment" key={paymentId} data-payment-id={paymentId}>
        <p className="non-collection-identity">شناسهٔ پرداخت <bdi>{paymentId}</bdi> · مبلغ {fa.format(BigInt(view.amountIrr ?? 0))} ریال{view.bank &&
          <> · بانک {view.bank}</>} · روز بانک <bdi>{formatPersianDate(view.bankDay)}</bdi></p>
        <div className="metrics non-collection-metrics">
          <article><span>وضعیت پرداخت / وصول</span><strong>
            <span className={'tag ' + (nonCollectionStatusTags[collection] ?? '')}>{nonCollectionStatusLabels[collection] ?? 'نامشخص'}</span>
          </strong><small>وصول بانک فرض نمی‌شود</small></article>
          <article><span>وضعیت گزارش</span><strong>{reconciliationText}</strong>
            <small>{late && <span className="tag amber">گزارش دیرهنگام · LateFlag</span>}
              {ambiguous && <span className="tag amber"> روز لنگر نامشخص · EDGE-Q09-2</span>}</small></article>
          <article><span>مهلت ۱۸:۰۰ تهران روزانه</span><strong>{dueText}</strong>
            <small>مهلت گزارش در همان روز لنگر</small></article>
          <article><span>وضعیت اصلاح حسابداری</span><strong>{correctionText}</strong>
            <small>بدون اثر مالی دوباره{correction?.key && <> · کلید <bdi>{correction.key}</bdi></>}</small></article>
        </div>
        <div className="split non-collection-split">
          <div className="non-collection-report">
            <h4>ثبت گزارش عدم وصول</h4>
            {view.canReport && !report && (confirmId !== paymentId
              ? <form onSubmit={event => startConfirm(event, paymentId)}>
                  <p className="note">مهلت گزارش: {dueText} · گزارش فقط توسط اپراتور ثبت می‌شود و نیازمند تأیید مستقل تلگرام است.</p>
                  <label>دلیل گزارش عدم وصول<input name="reason" required maxLength={500}/></label>
                  <label>مستند عدم وصول<input name="evidence" required maxLength={500}/></label>
                  <label>توضیح/یادداشت هم‌ترازی (اختیاری)<input name="note" maxLength={500}/></label>
                  <Button className="danger" type="submit" disabled={busyId === paymentId}>گزارش عدم وصول</Button>
                </form>
              : <div role="group" aria-label="تأیید گزارش عدم وصول">
                  <p className="note">گزارش عدم وصول ثبت شود؟ این گزارش فقط ثبت می‌شود و اصلاح حسابداری از سازوکار موجود و بدون اثر مالی دوباره در صف قرار می‌گیرد؛ گزارش دیرهنگام فقط برای بررسی هم‌ترازی علامت‌گذاری می‌شود.</p>
                  <dl>
                    <dt>دلیل گزارش</dt><dd>{String(drafts[paymentId]?.reason ?? '').trim()}</dd>
                    <dt>مستند عدم وصول</dt><dd>{String(drafts[paymentId]?.evidence ?? '').trim()}</dd>
                    {String(drafts[paymentId]?.note ?? '').trim() && <>
                      <dt>یادداشت هم‌ترازی</dt><dd>{String(drafts[paymentId]?.note ?? '').trim()}</dd></>}
                  </dl>
                  <div className="non-collection-actions">
                    <Button className="danger" onClick={() => void submitReport(paymentId, view)} disabled={busyId === paymentId}>تأیید و ثبت گزارش عدم وصول</Button>
                    <Button onClick={() => setConfirmId('')} disabled={busyId === paymentId}>انصراف</Button>
                  </div>
                </div>)}
            {!view.canReport && <p className="note" role="status">ثبت گزارش عدم وصول فقط توسط اپراتور و برای پرداخت واجد شرایط ممکن است؛ این نقش فقط می‌تواند وضعیت و سابقه را ببیند.</p>}
            {report && <div>
              <p>گزارش ثبت‌شده توسط <bdi>{report.actor}</bdi> · زمان گزارش {currentTime(report.reportedAt)} · {report.onTime === true
                ? 'به‌موقع' : report.lateFlag === true ? 'دیرهنگام' : report.anchorAmbiguous === true ? 'روز لنگر نامشخص' : 'وضعیت زمانی نامشخص'}</p>
              {report.lateFlag === true && <p className="note warn" role="status">گزارش دیرهنگام ثبت شد و برای بررسی هم‌ترازی علامت‌گذاری شد؛ اصلاح خودکار اعمال نشد.</p>}
              {report.anchorAmbiguous === true && <p className="note warn" role="status">روز لنگر گزارش نامشخص است (EDGE-Q09-2)؛ گزارش برای بررسی هم‌ترازی علامت‌گذاری شد و اصلاح خودکار اعمال نشد.</p>}
              <p>دلیل: {report.reason} · مستند: {report.evidence}</p>
              {report.reconciliationNote && <p>یادداشت هم‌ترازی: {report.reconciliationNote}</p>}
              <p>کلید گزارش <bdi>{report.key}</bdi></p>
            </div>}
            {notices[paymentId] && <p className="note" role="status">{notices[paymentId]}</p>}
          </div>
          <div className="non-collection-history">
            <h4>هم‌ترازی و سابقه</h4>
            {!report && !correction && (view.audit?.length ?? 0) === 0 &&
              <p className="empty">سابقهٔ عدم وصول برای این پرداخت ثبت نشده است</p>}
            {(report || correction || (view.audit?.length ?? 0) > 0) && <ol className="non-collection-timeline">
              {report && <li><strong>گزارش عدم وصول</strong>{' '}
                <span className={'tag ' + (report.lateFlag === true ? 'amber' : 'green')}>{report.lateFlag === true ? 'گزارش دیرهنگام · LateFlag' : 'به‌موقع'}</span>
                <small>{currentTime(report.reportedAt)} · عامل <bdi>{report.actor}</bdi></small></li>}
              {correction && <li><strong>اصلاح حسابداری: {correctionText}</strong>
                <small>کلید <bdi>{correction.key}</bdi>{correction.refA && <> · مرجع اول <bdi>{correction.refA}</bdi></>}{correction.refB && <> · مرجع دوم <bdi>{correction.refB}</bdi></>}</small></li>}
              {(view.audit ?? []).map((event, index) => <li key={index}>
                <strong>{nonCollectionAuditLabels[event.kind] ?? event.kind}</strong>
                <small>{currentTime(event.at)} · {nonCollectionAuditSummary(event)}</small></li>)}
            </ol>}
          </div>
        </div>
      </div>;
    })}
  </section>;
}

// D06BU — S-10 (Q-17 approved 2026-12-24; Q-10 approved 2026-12-25): customer creditor balance UI.
// The approved split's overpayment surplus (500M debt + 550M payment → 50M example) becomes a
// customer creditor balance only after Accountant preview/confirm of the exact surplus; the
// Accountant may reject with a reason (no creditor balance created). Read from the existing D06B1
// contract: splits[].creditorBalance on the review item and GET /api/customers/{id}/creditor-balance;
// preview/confirm use POST /api/payment-splits/{paymentId}/creditor-balance/preview|confirm with
// the existing independent Telegram approval. No disposition option selector, no refund/transfer/
// assign/apply/auto-net control and no credit-ceiling edit exist here; SurplusCase stays record-only.
const creditorStatusLabels = {
  pending:'در انتظار تأیید حسابدار', approved:'تأییدشدهٔ حسابدار', rejected:'ردشدهٔ حسابدار'
};
const creditorStatusTags = {pending:'amber', approved:'green', rejected:'danger'};
const creditorActionLabels = {
  pending:'ثبت ماندهٔ در انتظار تأیید حسابدار', approve:'تأیید حسابدار', reject:'رد حسابدار با دلیل'
};
const creditorDecisionLabels = {approve:'تأیید ماندهٔ طلبکار مشتری', reject:'رد ماندهٔ طلبکار مشتری'};
const creditorMoney = value => value == null ? '—' : fa.format(BigInt(value)) + ' ریال';
const creditorApprovedNotice = 'ماندهٔ طلبکار مشتری با تأیید حسابدار ثبت شد.';
const creditorRejectedNotice = 'ماندهٔ طلبکار مشتری رد شد؛ ماندهٔ طلبکاری ایجاد نشد.';

function CreditorBalanceRecord({balance, headers, paymentId, canDecide, grossIrr, ordinaryIrr, extraIrr, onDecided}) {
  const [reason, setReason] = useState('');
  const [preview, setPreview] = useState(null);
  const [notice, setNotice] = useState('');
  const [error, setError] = useState('');
  const [busy, setBusy] = useState('');
  const pending = balance.status === 'pending';
  const targetPaymentId = paymentId ?? balance.paymentId;
  const hasSplitAmounts = grossIrr != null || ordinaryIrr != null || extraIrr != null;

  async function runPreview() {
    setBusy('preview'); setError(''); setNotice(''); setPreview(null);
    try {
      const result = await panelRequest('payment-splits/' + targetPaymentId + '/creditor-balance/preview',
        JSON.stringify({amountIrr: Number(balance.amountIrr), expectedVersion: balance.version, reason: reason.trim() || null}), headers);
      const body = await result.json().catch(() => ({}));
      if (!result.ok) throw new Error(body.error || 'پیش‌نمایش تصمیم ماندهٔ طلبکار مشتری ممکن نیست.');
      setPreview(body);
    } catch (problem) { setError(problem.message); }
    finally { setBusy(''); }
  }

  async function decide(decision) {
    const trimmed = reason.trim();
    if (decision === 'reject' && !trimmed) { setError('دلیل رد ماندهٔ طلبکار الزامی است.'); return; }
    setBusy(decision); setError(''); setNotice(''); setPreview(null);
    try {
      const result = await panelRequest('payment-splits/' + targetPaymentId + '/creditor-balance/confirm',
        JSON.stringify({amountIrr: decision === 'reject' ? 0 : Number(balance.amountIrr), expectedVersion: balance.version, reason: trimmed || null}), headers);
      const body = await result.json().catch(() => ({}));
      if (!result.ok) throw new Error(body.error || 'ثبت تصمیم ماندهٔ طلبکار مشتری انجام نشد.');
      setNotice(decision === 'reject' ? creditorRejectedNotice : creditorApprovedNotice);
      setReason('');
      onDecided?.(decision, body);
    } catch (problem) { setError(problem.message); }
    finally { setBusy(''); }
  }

  return <div className="creditor-balance-record">
    {hasSplitAmounts
      ? <div className="metrics creditor-balance-metrics">
          <article><span>مبلغ کل پرداخت</span><strong>{creditorMoney(grossIrr)}</strong></article>
          <article><span>سهم عادی / تعهدات تسویه‌شده</span><strong>{creditorMoney(ordinaryIrr)}</strong></article>
          <article><span>مبلغ مازاد</span><strong>{creditorMoney(extraIrr)}</strong></article>
          <article><span>ماندهٔ طلبکار مشتری</span><strong>{creditorMoney(balance.amountIrr)}</strong>
            <small><span className={'tag ' + (creditorStatusTags[balance.status] ?? '')}>{creditorStatusLabels[balance.status] ?? balance.status}</span></small></article>
        </div>
      : <div className="metrics creditor-balance-metrics creditor-balance-metrics-simple">
          <article><span>ماندهٔ طلبکار مشتری</span><strong>{creditorMoney(balance.amountIrr)}</strong>
            <small><span className={'tag ' + (creditorStatusTags[balance.status] ?? '')}>{creditorStatusLabels[balance.status] ?? balance.status}</span></small></article>
          <article><span>وضعیت تصمیم حسابدار</span><strong>{creditorStatusLabels[balance.status] ?? balance.status}</strong>
            <small>بدون گزینه‌های تعیین تکلیف، بازپرداخت یا تهاتر خودکار</small></article>
        </div>}
    <dl className="creditor-balance-facts">
      <dt>وضعیت ماندهٔ طلبکار مشتری</dt><dd>{creditorStatusLabels[balance.status] ?? balance.status}</dd>
      <dt>شناسهٔ پرداخت</dt><dd><bdi>{balance.paymentId}</bdi></dd>
      <dt>ثبت‌کننده</dt><dd><bdi>{balance.createdBy ?? '—'}</bdi> · {currentTime(balance.createdAt)}</dd>
      {balance.approvedBy != null && <><dt>تصمیم‌گیرنده (حسابدار)</dt><dd><bdi>{balance.approvedBy}</bdi> · {currentTime(balance.approvedAt)}</dd></>}
      {balance.reason && <><dt>{balance.status === 'rejected' ? 'دلیل رد' : 'دلیل/توضیح'}</dt><dd>{balance.reason}</dd></>}
      <dt>کلید عملیات</dt><dd><bdi>{balance.operationKey ?? '—'}</bdi> · نسخهٔ {fa.format(balance.version)}</dd>
    </dl>
    <h4>سابقه و ممیزی ماندهٔ طلبکار مشتری</h4>
    {(balance.history ?? []).length === 0
      ? <p className="empty">سابقه‌ای برای ماندهٔ طلبکار مشتری ثبت نشده است</p>
      : <ol className="creditor-balance-timeline">
          {balance.history.map((event, index) => <li key={index}>
            <strong>{creditorActionLabels[event.action] ?? event.action}</strong>
            <small>{currentTime(event.at)} · عامل <bdi>{event.actor}</bdi> · مبلغ {creditorMoney(event.amountIrr)}
              {' '}· وضعیت {creditorStatusLabels[event.status] ?? event.status}</small></li>)}
        </ol>}
    {pending && canDecide && <form className="entryform creditor-balance-decision" onSubmit={event => event.preventDefault()}>
      <h4>تصمیم حسابدار دربارهٔ ماندهٔ طلبکار مشتری</h4>
      <p className="note">تأیید فقط برای مبلغ دقیق مازاد ثبت‌شده اعمال می‌شود و نیازمند تأیید مستقل تلگرام است؛ رد با دلیل ماندهٔ طلبکاری ایجاد نمی‌کند. هیچ تهاتر خودکار، بازپرداخت یا تغییر سقف اعتباری انجام نمی‌شود.</p>
      <label>دلیل/توضیح<textarea name="reason" maxLength={512} value={reason} onChange={event => { setReason(event.target.value); setPreview(null); }}/></label>
      <div className="creditor-balance-actions">
        <Button type="button" onClick={() => void runPreview()} disabled={!!busy}>پیش‌نمایش</Button>
        <Button primary type="button" onClick={() => void decide('approve')} disabled={!!busy}>ثبت با تأیید حسابدار</Button>
        <Button className="danger" type="button" onClick={() => void decide('reject')} disabled={!!busy}>رد با دلیل</Button>
      </div>
      {preview && <div className="creditor-balance-preview" role="status">
        <p>پیش‌نمایش: {creditorDecisionLabels[preview.decision] ?? preview.decision} · وضعیت بعدی: {creditorStatusLabels[preview.nextStatus] ?? preview.nextStatus}</p>
        <p>مبلغ {creditorMoney(preview.amountIrr)} · نسخهٔ {fa.format(preview.version)} · کلید عملیات <bdi>{preview.operationKey}</bdi>
          {preview.reason && <> · دلیل: {preview.reason}</>}</p>
      </div>}
      {error && <p className="error" role="alert">{error}</p>}
      {notice && <p className="note" role="status">{notice}</p>}
    </form>}
    {!canDecide && <p className="note" role="status">تأیید یا رد ماندهٔ طلبکار مشتری فقط توسط حسابدار ممکن است؛ این نقش فقط می‌تواند وضعیت و سابقه را ببیند.</p>}
    {!pending && error && <p className="error" role="alert">{error}</p>}
    {!pending && notice && <p className="note" role="status">{notice}</p>}
  </div>;
}

function CreditorBalancePanel({item, headers, role, onChanged}) {
  const splits = (item.splits ?? []).filter(split => split.creditorBalance);
  if ((item.splits ?? []).length === 0) return null;
  const canDecide = role === 'accountant';
  return <section className="subpanel creditor-balance-panel" aria-label="ماندهٔ طلبکار مشتری">
    <h3>ماندهٔ طلبکار مشتری</h3>
    <p className="note">اضافه‌پرداخت باقی‌مانده پس از تسویهٔ تعهدات فقط با تأیید حسابدار به ماندهٔ طلبکار مشتری تبدیل می‌شود؛ بدون تهاتر خودکار با تعهدات دیگر، بدون بازپرداخت یا گزینهٔ تعیین تکلیف و بدون تغییر سقف اعتبار. سطر هر تعهد حفظ می‌شود و تأیید یا رد فقط توسط حسابدار ممکن است.</p>
    {splits.length === 0
      ? <p className="empty">ماندهٔ طلبکاری برای این پرداخت ثبت نشده است</p>
      : splits.map(split => <CreditorBalanceRecord key={split.paymentId} balance={split.creditorBalance}
          paymentId={split.paymentId} headers={headers} canDecide={canDecide}
          grossIrr={split.grossIrr} ordinaryIrr={split.ordinaryIrr} extraIrr={split.extraIrr}
          onDecided={() => onChanged?.()}/>)}
  </section>;
}

// D06BU — Accountant-only customer creditor balance screen. The Accountant shell has no review
// queue access (existing queueReaders = Owner/Operator), so the S-10 Accountant approval control
// lives on this dedicated screen backed by the existing D06B1 read/decision routes. It shows the
// customer's creditor balances (pending/approved/rejected), reason and audit/history, and allows
// preview + confirm of the exact pending surplus or rejection with reason through the existing
// independent Telegram approval. No disposition option selector, refund/transfer/assign/apply/
// auto-net button and no credit-ceiling edit exist on this screen.
function CreditorBalanceScreen({headers}) {
  const [customerId, setCustomerId] = useState('');
  const [view, setView] = useState(null);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');

  async function load(idOverride) {
    const id = String(idOverride ?? customerId).trim();
    if (!/^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$/.test(id)) {
      setError('شناسهٔ مشتری معتبر نیست.');
      setView(null);
      return;
    }
    setLoading(true); setError('');
    try {
      const result = await panelRequest('customers/' + id + '/creditor-balance', undefined, headers);
      const body = await result.json().catch(() => ({}));
      if (!result.ok) throw new Error(body.error || 'خواندن ماندهٔ طلبکار مشتری ممکن نیست.');
      setView(body);
    } catch (problem) { setError(problem.message); setView(null); }
    finally { setLoading(false); }
  }

  return <section className="panel creditor-balance-screen" aria-label="ماندهٔ طلبکار مشتری">
    <div className="panel-head"><h2>ماندهٔ طلبکار مشتری</h2></div>
    <div className="padded">
      <p className="note">اضافه‌پرداخت باقی‌مانده پس از تسویهٔ تعهدات فقط با تأیید حسابدار به ماندهٔ طلبکار مشتری تبدیل می‌شود؛ بدون تهاتر خودکار با تعهدات دیگر، بدون بازپرداخت یا گزینهٔ تعیین تکلیف و بدون تغییر سقف اعتبار. تأییدیهٔ هر تصمیم از طریق تأیید مستقل تلگرام ثبت می‌شود.</p>
      <form className="creditor-balance-lookup" onSubmit={event => { event.preventDefault(); void load(); }}>
        <label>شناسهٔ مشتری<input name="customerId" dir="ltr" value={customerId} onChange={event => setCustomerId(event.target.value)} required/></label>
        <Button primary type="submit" disabled={loading}>{loading ? 'در حال خواندن…' : 'بارخوانی ماندهٔ طلبکار'}</Button>
      </form>
      {notice && <p className="note" role="status">{notice}</p>}
      {error && <p className="error" role="alert">{error}</p>}
      {view && <div className="creditor-balance-customer">
        <p className="creditor-balance-identity">مشتری <bdi>{view.customer ?? '—'}</bdi> · مجموع ماندهٔ تأییدشده: <strong>{creditorMoney(view.approvedTotalIrr)}</strong></p>
        {(view.balances ?? []).length === 0
          ? <p className="empty">ماندهٔ طلبکاری برای این مشتری ثبت نشده است</p>
          : (view.balances ?? []).map(balance => <CreditorBalanceRecord key={balance.id} balance={balance}
            headers={headers} canDecide={true}
            onDecided={(decision) => { setNotice(decision === 'reject' ? creditorRejectedNotice : creditorApprovedNotice); void load(); }}/>)}
      </div>}
    </div>
  </section>;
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

function ReviewQueue({headers,state,initialMessage,download,role}) {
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
          <td>{currentTime(row.followUpAt??row.deadline)}</td>
          <td>{reviewLabel(row.status)}
            {row.queueWarning?.warned && <>
              <span className="tag amber">هشدار مهلت</span>
              <small className="help">فراتر از آستانه — نیازمند بررسی</small>
            </>}
          </td>
          <td><bdi>{row.owner??'—'}</bdi></td>
        </tr>)}
      </Table> : <p className="empty">فیشی در این محدوده نیست.</p>}
      {item && <div className="entryform" key={reviewKey(item)}>
        <h3>فیش {fa.format(item.messageId)} · نسخهٔ مدرک {fa.format(item.sourceRevision)} / خوانش {fa.format(item.readingVersion)}</h3>
        <p>ثبت مالی {reviewLabel(item.booking)} · وصول بانک {reviewLabel(item.collection)}</p>
        <p>وضعیت {reviewLabel(item.status)} · پایان واگذاری {currentTime(item.claimExpires)}</p>
        {item.queueWarning?.warned && <p className="note warn" role="status">
          <span className="tag amber">هشدار مهلت</span> فراتر از آستانه — نیازمند بررسی · آستانه {fa.format(item.queueWarning.thresholdMinutes)} دقیقه · مدت بی‌فعالیتی {fa.format(item.queueWarning.ageMinutes)} دقیقه · مسئول ارجاع <bdi>{item.queueWarning.escalatedTo??'—'}</bdi> · هشدار فقط اطلاع‌رسانی است و مالکیت پرونده را تغییر نمی‌دهد.
        </p>}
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
        <MultiObligationShares item={item} formSubmit={submit} busy={busy}/>
        <PostingReview item={item} submit={submitPaymentAction} busy={busy}/>
        <NonCollectionPanel item={item} headers={headers} onChanged={()=>{void load(filter);}}/>
        <SplitReview item={item} submit={submitPaymentAction} busy={busy}/>
        <CreditorBalancePanel item={item} headers={headers} role={role} onChanged={()=>{void load(filter);}}/>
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
