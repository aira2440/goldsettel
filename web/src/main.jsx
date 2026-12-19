import React, { useEffect, useRef, useState } from 'react';
import { createRoot } from 'react-dom/client';
import './style.css';

const fa = new Intl.NumberFormat('fa-IR');
const money = n => fa.format(n) + ' تومان';
const labels = {
  account:'معرفی حساب', receipt:'فیش', increase:'افزایش مبلغ', cancel:'لغو / توقف',
  unclear:'نیاز به تفسیر', ordinary:'پیام عادی', received:'دریافت‌شده', ignored:'بدون اقدام مالی',
  booked:'دو سند ماک', review:'در صف بررسی', ordered:'دستور صادر شد', duplicate:'تکراری',
  extra:'اضافه‌واریزی', late:'دیرهنگام', pending:'در انتظار ارسال', sending:'در حال ارسال',
  unknown:'ارسال نامعلوم', sent:'ارسال شد', live:'تلگرام', sample:'نمونه آفلاین',
  text:'متن', photo:'عکس', voice:'صوت', document:'فایل', manual:'ورود دستی',
  quarantined:'قرنطینه', failed:'ناموفق', retry:'در انتظار تلاش دوباره', stored:'اصل پیوست ذخیره شد',
  group_link:'اتصال گروه', edited:'ویرایش پیام', analysis:'بررسی نوع پیام', order:'صدور دستور',
  question:'پرسش از فرستنده', order_delivery:'ارسال دستور', receipt_delivery:'ارسال نتیجه', receipt_review:'بررسی فیش'
};
const label = key => labels[key] ?? key ?? '—';
const localDay = () => new Intl.DateTimeFormat('sv-SE', { timeZone:'Asia/Tehran', dateStyle:'short' }).format(new Date());
const digit = value => String(value).replace(/[۰-۹٠-٩]/g, c => String(c.charCodeAt(0) % 16));
const number = value => Number(digit(value).replace(/[,٬ ]/g, ''));
const currentTime = value => value ? new Date(value).toLocaleString('fa-IR', { timeZone:'Asia/Tehran' }) : '—';

function Button({children, onClick, primary, type='button', disabled}) {
  return <button type={type} className={primary ? 'primary' : ''} onClick={onClick} disabled={disabled}>{children}</button>;
}
function Tag({value}) {
  return <span className={'tag ' + (['sent','booked','ordered'].includes(value) ? 'green' : ['extra','unknown','late'].includes(value) ? 'amber' : '')}>{label(value)}</span>;
}
function Table({head, children}) {
  return <div className="table"><table><thead><tr>{head.map(item => <th key={item}>{item}</th>)}</tr></thead><tbody>{children}</tbody></table></div>;
}
function App() {
  const [data,setData] = useState(null);
  const [token,setToken] = useState('');
  const [login,setLogin] = useState(false);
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
        if (id > appliedRefreshId.current) {appliedRefreshId.current=id;setData(null);setLogin(true);}
        return;
      }
      if (!response.ok) throw new Error('خواندن وضعیت ناموفق بود.');
      const current = await response.json();
      if (id > appliedRefreshId.current) {appliedRefreshId.current = id;setData(current);setLogin(false);setRefreshError('');}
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
      const result = await fetch('/api/' + url, {
        method:'POST', headers:{...headers,'Content-Type':'application/json'}, body:JSON.stringify(body)
      });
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
      const response = await fetch('/api/file/'+id,{headers,cache:'no-store'});
      if (!response.ok) throw new Error('دریافت پیوست مجاز نیست یا فایل در دسترس نیست.');
      const url = URL.createObjectURL(await response.blob());
      const a = document.createElement('a');
      a.href=url;
      a.download=response.headers.get('Content-Disposition')?.match(/filename="?([^";]+)/)?.[1] ?? 'receipt-'+id;
      a.click();
      setTimeout(()=>URL.revokeObjectURL(url),1000);
    } catch (e) {setError(e.message);}
  }

  if (login) return <main className="loading"><form onSubmit={event=>{
    event.preventDefault();
    const next=new FormData(event.currentTarget).get('token');
    event.currentTarget.reset();
    if(next===token) void refresh(); else setToken(next);
  }}><label>کلید دسترسی پنل<input name="token" autoComplete="off" type="password" minLength={64} maxLength={64} required/></label>
  <Button primary type="submit">ورود</Button></form></main>;
  if (!data) return <main className="loading">{refreshError || error || 'در حال خواندن وضعیت پایلوت…'}</main>;
  const {state} = data;
  const health = data.receive ?? {};
  const backlog = health.backlogCount ?? health.pending;
  const readerLabels = {healthy:'دریافت تلگرام سالم', error:'خطای دریافت تلگرام', stalled:'دریافت تلگرام متوقف یا کند شده است', starting:'در انتظار اولین بررسی تلگرام', offline:'دریافت تلگرام آفلاین'};
  const readerLabel = readerLabels[health.readerState] ?? (health.error ? readerLabels.error : 'وضعیت دریافت نامشخص');
  if (!state) return <main className="loading"><p role="status">{readerLabel}</p></main>;
  const row = state.messages.find(item => item.id === selected);
  const proposal = row?.proposals?.at(-1);
  const multipleSlipRegions = row?.receiptReadings?.some(reading=>reading.pages.reduce((count,page)=>count+page.slips.length,0)>1);
  const draft = drafts[row?.id] ?? {};
  const queue = state.messages.filter(item => showAll || !['ignored','ordered','booked'].includes(item.status));
  const orderTotal = state.orders.reduce((sum,item) => sum + item.amount, 0);
  const paid = state.orders.reduce((sum,item) => sum + item.paid, 0);
  const actions = {inbox:'صف پیام‌ها',orders:'دستورهای پرداخت',groups:'اتصال گروه‌ها',activity:'سابقه ارسال و دریافت'};
  if (data.role && data.role!=='owner') {delete actions.groups;delete actions.activity;}
  const openRow = id => {setTab('inbox');setSelected(id);setError('');setNotice('');};
  const canOwn = !data.role || data.role==='owner';
  const offline = () => post('demo', {}, 'پیام‌های نمونه آفلاین آماده‌اند.', value => openRow(value.id));

  return <div className="layout">
    <aside><div className="brand"><div className="logo" aria-hidden="true">GS</div><div><strong>GoldSettle</strong><small>پایلوت عملیات تسویه</small></div></div>
      <nav aria-label="ناوبری پنل">
        {Object.entries(actions).map(([key,title]) => <button key={key} aria-current={tab===key?'page':undefined} onClick={() => {setTab(key);setSelected(null);}}>{title}{key==='inbox' && <span>{fa.format(queue.length)}</span>}</button>)}
      </nav>
      <p className="aside-note">محیط محلی · کیمیای ماک</p>
    </aside>
    <div className="content"><header className="bar"><strong>{actions[tab]}</strong><span>{data.telegram==='offline'?'تلگرام آفلاین':data.telegram}</span></header>
    <main>
      <section className="hero"><div><h1>مرکز عملیات GoldSettle</h1><p>پیام تلگرام، دستور پرداخت و دو سند ماک در یک پرونده</p></div>{canOwn && <Button primary onClick={offline} disabled={busy}>بارگذاری نمونه آفلاین</Button>}</section>
      <div className="metrics">
        <article><span>گروه‌های متصل</span><strong>{fa.format(state.groups.length)} از ۲</strong></article>
        <article><span>پیام‌های نیازمند رسیدگی</span><strong>{fa.format(state.messages.filter(x=>['received','review','late','extra'].includes(x.status)).length)}</strong></article>
        <article><span>{state.orders.some(x=>x.quarantined)?'مانده ماک به همراه سوابق قرنطینه':'مانده دستورها'}</span><strong>{money(orderTotal-paid)}</strong></article>
        <article><span>{state.entries.some(x=>x.quarantined)?'تسویه ماک به همراه سوابق قرنطینه':'تسویه ماک'}</span><strong>{money(paid)}</strong></article>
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
            void post('intake/manual',{chatId:number(f.get('chatId')),customer:digit(f.get('customer')).trim(),
              source:f.get('source'),sentAt:digit(f.get('sentAt')).trim(),text:f.get('text'),contentBase64,
              mime:file?.type||null},'مدرک برای بررسی ثبت شد.',result=>openRow(result.id));
          }}>
            <div className="form-grid">
              <label>شناسهٔ گروه<input name="chatId" required/></label>
              <label>کد مشتری<input name="customer" required/></label>
              <label>منبع مدرک<input name="source" maxLength={250} required/></label>
              <label>زمان اصلی با اختلاف ساعت<input name="sentAt" dir="ltr" placeholder="2026-01-15T17:55:00+03:30" required/></label>
              <label>متن مدرک<textarea name="text" maxLength={16000}/></label>
              <label>اصل پیوست<input type="file" name="file"/></label>
            </div>
            <Button type="submit" disabled={busy}>ثبت برای بررسی</Button>
          </form>
        </details>}
        {queue.length ? <Table head={['پیام','مشتری','کانال / قالب','برداشت','وضعیت','اقدام']}>
          {[...queue].reverse().map(item=><tr key={item.id}><td><bdi>#{item.id}</bdi><small>{item.text.slice(0,55) || 'پیوست بدون شرح'}</small></td>
          <td>{item.customer}</td><td>{label(item.mode)} · {label(item.kind)}</td><td>{label(item.intent)}</td>
          <td><Tag value={item.status}/>{item.edited && <small>ویرایش‌شده</small>}</td><td><Button onClick={()=>openRow(item.id)}>بررسی</Button></td></tr>)}</Table>:
          <p className="empty">برای شروع یک گروه متصل کنید یا نمونه آفلاین را بارگذاری کنید.</p>}
      </section>}
      {tab==='orders' && <section className="panel"><div className="panel-head"><h2>دستورهای پرداخت</h2></div>
        {state.orders.length ? <Table head={['دستور','پرداخت‌کننده','معرفی‌کننده','سررسید','سهم رزرو','مانده','ارسال']}>
          {[...state.orders].reverse().map(item=><tr key={item.id}><td><bdi>GS-{item.id}</bdi></td><td>{item.payer}</td>
          <td>{item.receiver}</td><td>{item.day}</td><td>{money(item.amount)}</td><td>{money(item.amount-item.paid)}</td>
          <td>{item.evidenceChanged ? 'نیاز به بازبینی منبع' : item.quarantined ? 'قرنطینه · غیرقابل ارسال' : item.payerChat ? <><Tag value={item.sendStatus}/>{canOwn && item.sendStatus==='pending' && <Button disabled={busy} onClick={()=>post('order/'+item.id+'/send',{},'دستور به تلگرام ارسال شد.')}>ارسال</Button>}</>:'آفلاین'}</td></tr>)}</Table>:<p className="empty">دستوری ثبت نشده است.</p>}
        {!!state.entries.length && <><div className="panel-head"><h2>اسناد ماک</h2></div>
          <Table head={['پیام','کاهش بدهی','کاهش طلب','مبلغ','برگشت نتیجه']}>
          {state.entries.map(item=><tr key={item.messageId}><td>#{item.messageId}</td><td><bdi>{item.debtDoc}</bdi> · {item.debtor}</td><td><bdi>{item.creditDoc}</bdi> · {item.creditor}</td>
            <td>{money(item.amount)}</td><td>{item.evidenceChanged ? 'نیاز به بازبینی فیش' : item.quarantined ? 'قرنطینه · غیرقابل ارسال' : state.orders.find(order=>order.id===item.orderId)?.receiverChat ?
            <><Tag value={item.delivery}/>{canOwn && item.delivery==='pending' && <Button disabled={busy} onClick={()=>post('deliver',{messageId:item.messageId},'خلاصه به گروه معرفی‌کننده ارسال شد.')}>ارسال خلاصه</Button>}</>:'آفلاین'}</td></tr>)}</Table></>}
      </section>}
      {tab==='groups' && <section className="panel"><div className="panel-head"><div><h2>اتصال گروه‌ها</h2><p>اتصال بر پایه کد مشتری و شناسه ثابت گروه است.</p></div><span className="tag">{state.owner?'اپراتور ثبت شده':'اپراتور ثبت نشده'}</span></div>
        <div className="padded">{!state.owner && <p className="note">در حالت تلگرام، فرمان خصوصی اپراتور را از پنجره اجرا بگیرید.</p>}
          <div className="cards">{['12','21'].map(customer=><article key={customer}><h3>مشتری {customer}</h3>
            {state.groups.filter(group=>group.customer===customer && (!state.bindings || state.bindings.some(binding=>binding.chatId===group.chatId && !binding.revokedAt))).map(group=><div key={group.chatId}>
              <p>{group.title || 'گروه متصل'} · <bdi>{group.chatId}</bdi></p>
              <p>اعضای ثبت‌شده: {group.members.map(String).join('، ') || '—'}</p>
              <form onSubmit={event=>{event.preventDefault();const f=new FormData(event.currentTarget);void post('allow',{chatId:group.chatId,userId:number(f.get('userId')),role:f.get('role')===''?null:Number(f.get('role'))},'عضویت به‌روز شد.');}}>
                <label>شناسه عددی تلگرام<input name="userId" inputMode="numeric" required/></label>
                <label>نقش گروه<select name="role"><option value="1">اپراتور</option><option value="2">حسابدار</option><option value="3">مدیر</option><option value="4">پشتیبان</option><option value="">لغو عضویت</option></select></label>
                <Button type="submit" disabled={busy}>ثبت عضویت</Button>
              </form>
              <form onSubmit={event=>{event.preventDefault();const f=new FormData(event.currentTarget);
                void post('customer-sender',{chatId:group.chatId,userId:number(f.get('customerSender')),enabled:f.get('senderAccess')==='grant'},'دسترسی فرستنده به‌روز شد.');
              }}>
                <label>شناسهٔ فرستندهٔ مشتری<input name="customerSender" inputMode="numeric" required/></label>
                <label>دسترسی پیام مشتری<select name="senderAccess"><option value="grant">مجاز</option><option value="revoke">لغو</option></select></label>
                <Button type="submit" disabled={busy}>ثبت دسترسی فرستنده</Button>
              </form>
              <Button disabled={busy} onClick={()=>post('binding/revoke',{chatId:group.chatId},'اتصال لغو شد.')}>لغو اتصال</Button>
            </div>)}
            <form onSubmit={event=>{event.preventDefault();const f=new FormData(event.currentTarget);const chatId=number(f.get('chatId'));void post('link',{customer,chatId},'',result=>setLink({customer,code:result.code}));}}>
              <label>شناسه عددی گروه<input name="chatId" inputMode="text" required/></label>
              <Button primary type="submit" disabled={!state.owner||busy}>ساخت کد اتصال</Button>
            </form></article>)}</div>
          {link && <p className="note">برای مشتری {link.customer}، با حساب مالک این فرمان را در گفت‌وگوی خصوصی با ربات بفرستید. کد پنج دقیقه اعتبار دارد.<br/><bdi><code>/bind {link.code}</code></bdi></p>}
        </div></section>}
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
          {canOwn && !multipleSlipRegions && row.mode!=='manual' && row.kind!=='voice' && !['pending','failed','retry'].includes(row.mediaState) && row.status==='review' && !row.quarantined && !row.edited && row.intent!=='receipt' && !['increase','cancel'].includes(row.intent) &&
            <OrderForm key={row.id} row={row} proposal={data.proposalFilling?proposal:null} draft={draft} onEdit={fields=>updateDraft(row.id,fields)} groups={state.groups.filter(group=>group.customer!==row.customer && state.bindings?.some(binding=>binding.chatId===group.chatId && !binding.revokedAt))} busy={busy} onSave={input=>post('order',input,'دستور آزمایشی ثبت شد.',()=>{setSelected(null);setTab('orders');})}/>}
          {!row.receiptReadings?.length && row.mode!=='manual' && row.kind!=='voice' && row.status==='review' && !row.quarantined && !row.edited && (row.intent==='receipt' || row.file && row.intent==='unclear') &&
            <ReviewForm key={row.id} row={row} orders={state.orders} busy={busy}
              onSave={input=>post('review',input,'دو سند ماک ثبت شد.',()=>{setSelected(null);setTab('orders');})}/>}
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

function fields(data,names) {
  return Object.fromEntries(names.map(name=>[name,digit(data.get(name)).trim()]));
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
    <p>{label(proposal.intent)}{proposal.amountRaw && <> · <bdi>{proposal.amountRaw}</bdi></>}{proposal.dueDate && <> · <bdi>{proposal.dueDate}</bdi></>}</p>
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
function OrderForm({row,proposal,draft,onEdit,groups,onSave,busy}) {
  const sample = row.mode==='sample';
  const proposed = {};
  if (proposal?.intent==='account') {
    if (Number.isSafeInteger(proposal.amountIrr) && proposal.amountIrr>0 && proposal.amountIrr%10===0)
      proposed.amountToman = String(proposal.amountIrr/10);
    if (!proposal.missing.includes('destination') && /^DEMO-[0-9]{4}$/.test(proposal.destinationRaw??'')) proposed.destination = proposal.destinationRaw;
    if (proposal.dueDate) proposed.day = proposal.dueDate;
  }

  return <form className="entryform" onSubmit={e=>{e.preventDefault();const f=new FormData(e.currentTarget);
    onSave({...fields(f,['day','destination']),messageId:row.id,amountToman:number(f.get('amountToman')),payerChatId:f.get('payerChatId')?Number(f.get('payerChatId')):null});}}>
    <h3>تأیید معرفی حساب و ساخت دستور</h3>
    <div className="form-grid"><label>مبلغ درخواست، تومان<input name="amountToman" inputMode="numeric" required value={draft.amountToman??(sample?'800000000':'')} onChange={event=>onEdit({amountToman:event.target.value})}/></label>
    <label>مقصد ساختگی<input name="destination" placeholder="DEMO-4821" required value={draft.destination??(sample?'DEMO-4821':'')} onChange={event=>onEdit({destination:event.target.value})}/></label>
    <label>سررسید میلادی<input name="day" type="date" required value={draft.day??(sample?localDay():'')} onChange={event=>onEdit({day:event.target.value})}/></label></div>
    {row.mode==='live' && groups.length>1 && <label>گروه پرداخت‌کننده<select name="payerChatId" required><option value="">انتخاب گروه</option>{groups.map(group=><option key={group.chatId} value={group.chatId}>{group.title} · {group.chatId}</option>)}</select></label>}
    {Object.keys(proposed).length>0 && <Button disabled={busy} onClick={()=>onEdit(proposed)}>استفاده از مقادیر پیشنهادی</Button>}
    <Button primary type="submit" disabled={busy}>تأیید و رزرو آزمایشی</Button>
  </form>;
}
function ReviewForm({row,orders,onSave,busy}) {
  const candidates=orders.filter(order=>!order.quarantined && order.payer===row.customer && (!row.orderId||row.orderId===order.id)
    && (row.mode==='live')===Boolean(order.payerChat));
  if(!candidates.length) return <p className="note">ابتدا دستور پرداخت مرتبط را ثبت کنید.</p>;
  const example=row.mode==='sample';
  const first=candidates[0];
  const sample1=row.raw?.includes('00041');
  return <form className="entryform" onSubmit={e=>{e.preventDefault();const f=new FormData(e.currentTarget);
    onSave({...fields(f,['destination','bank','method','reference','paymentDay','paymentTime']),
      orderId:number(f.get('orderId')),messageId:row.id,amountToman:number(f.get('amountToman'))});}}>
    <h3>تأیید دستی فیش و ثبت دو سند ماک</h3>
    <div className="form-grid"><label>دستور مرتبط<select name="orderId">{candidates.map(order=><option key={order.id} value={order.id}>GS-{order.id} · {money(order.amount-order.paid)} باقی‌مانده</option>)}</select></label>
    <label>مبلغ، تومان<input name="amountToman" inputMode="numeric" required defaultValue={example?(sample1?'300000000':'500000000'):''}/></label>
    <label>مقصد فیش<input name="destination" required defaultValue={example?first.destination:''}/></label>
    <label>بانک<input name="bank" required defaultValue={example?'TESTBANK':''}/></label><label>روش انتقال<input name="method" required defaultValue={example?'MOCK':''}/></label>
    <label>شماره پیگیری<input name="reference" inputMode="numeric" required defaultValue={example?(sample1?'00041':'00042'):''}/></label>
    <label>تاریخ واریز<input name="paymentDay" type="date" required defaultValue={example?first.day:''}/></label>
    <label>ساعت واریز تهران<input name="paymentTime" type="time" required defaultValue={example?(sample1?'17:30':'17:45'):''}/></label></div>
    <Button primary type="submit" disabled={busy}>ثبت دو سند ماک</Button>
  </form>;
}
createRoot(document.getElementById('root')).render(<App/>);
