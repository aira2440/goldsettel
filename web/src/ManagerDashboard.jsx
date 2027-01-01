import React, {useEffect, useState} from 'react';
import { PersianDateInput } from './PersianDateInput.jsx';
import { formatPersianDate } from './persianDate.js';

const number = new Intl.NumberFormat('fa-IR', {maximumFractionDigits: 2});
const count = value => value == null ? 'نامشخص' : number.format(value);
const money = value => {
  if (value == null) return 'نامشخص';
  const amount = BigInt(value);
  const fraction = amount % 10n;
  return number.format(amount / 10n) + (fraction ? '٫' + number.format(fraction) : '') + ' تومان';
};
const time = value => value ? new Date(value).toLocaleString('fa-IR', {timeZone:'Asia/Tehran'}) : '—';
const periods = {
  outstanding:'دستورهای باز',partial:'تکمیل جزئی',cancelled:'لغوشده‌ها',unknown_time:'زمان نامشخص',
  late:'خارج از مهلت',turnover:'گردش تأییدشده',non_payment:'عدم واریز در بررسی',exception:'استثناهای باز',
  incomplete_pair:'جفت‌های ناتمام',delivery:'تحویل خلاصه',operator:'اقدام‌های بررسی اپراتور',
  duplicate_suspected:'فیش‌های مشکوک به تکراری',overpayment_surplus:'مازاد پرداخت',overdue:'بدهی سررسیدگذشته'
};
const reportPeriods = {
  due:'سررسید',settled:'تسویه',outstanding:'مانده',partial:'تکمیل جزئی',paid:'پرداخت تأییدشده',
  non_payment:'عدم واریز',timing_open:'موارد زمانی باز',incomplete_pair:'جفت ناتمام',
  delivery_failure:'تحویل ناموفق',cancelled:'لغو',unknown_due:'سررسید نامشخص',unknown_timing:'زمان نامشخص'
};
const states = {
  pending:'در انتظار',claimed:'پذیرفته شده',awaitingEvidence:'در انتظار مدرک',decided:'در انتظار بستن',
  unpaid:'بدون ثبت تأییدشده',partial:'تکمیل جزئی',cancelled:'لغوشده',sending:'در حال ارسال',
  unknown:'نامشخص',ready:'آماده',held:'متوقف',available:'آمادهٔ مشاهده',failed:'ناموفق',delivered:'تحویل‌شده',
  verified:'تأییدشده',successful:'موفق طبق فیش',retry:'در انتظار تلاش دوباره',
  pending_credited:'اعتباردهی در انتظار وصول بانک',corrected:'اصلاح‌شده',reported_unpaid:'گزارش عدم واریز',
  unavailable:'زمان مدرک نامشخص',unknown_due:'سررسید نامشخص',review:'نیاز به بررسی',applied:'اعمال شده',
  assign:'ارجاع',claim:'پذیرش',release:'آزادسازی',save_field:'ثبت فیلد',submit:'ارسال برای تطبیق',
  duplicate_payment:'تکراری تأییدشده',duplicate_digest:'فایل تکراری',possible_duplicate:'احتمال تکراری',
  approved:'تأییدشده',sent:'ارسال‌شده',queued:'در صف'
};
const policyNames = ['','توقف تخصیص','توقف ثبت','پرداخت‌کنندهٔ انحصاری','اولویت','حد صریح','تمدید',
  'توقف اضطراری','رفع توقف اضطراری'];

async function responseJson(response) {
  const value = await response.json().catch(() => ({}));
  if (!response.ok) throw new Error(value.error || 'خواندن داشبورد یا فرمان انجام نشد.');
  return value;
}

// U03: the confirmed-policy notice survives dashboard refresh and page reload in this
// browser tab until dismissed or left (logout / leaving the dashboard).
const noticeKey = authorization => {
  let hash = 2166136261;
  for (const character of authorization || '') { hash ^= character.codePointAt(0); hash = Math.imul(hash, 16777619); }
  return 'gs-policy-notice:' + (hash >>> 0).toString(16);
};
const readPolicyNotice = authorization => {
  try {
    const value = Number(sessionStorage.getItem(noticeKey(authorization)));
    return Number.isInteger(value) && value > 0 ? value : null;
  } catch { return null; }
};
const savePolicyNotice = (authorization, version) => {
  try { sessionStorage.setItem(noticeKey(authorization), String(version)); } catch {}
};
const clearPolicyNotice = authorization => {
  try { sessionStorage.removeItem(noticeKey(authorization)); } catch {}
};

function PolicyCommands({headers,request,refresh,onConfirmed}) {
  const [text,setText]=useState('');
  const [audio,setAudio]=useState(null);
  const [url,setUrl]=useState(null);
  const [preview,setPreview]=useState(null);
  const [error,setError]=useState('');
  const [success,setSuccess]=useState('');
  const [busy,setBusy]=useState(false);
  useEffect(()=>{
    if(!audio)return;
    const next=URL.createObjectURL(audio);
    setUrl(next);
    return ()=>{URL.revokeObjectURL(next);setUrl(null);};
  },[audio]);
  async function run(action) {
    setBusy(true);setError('');setSuccess('');
    try {await action();}
    catch(error) {setError(error.message);}
    finally {setBusy(false);}
  }
  async function transcribe() {
    setPreview(null);
    if(audio.size>2*1024*1024)throw new Error('حد فایل صوتی دو مگابایت است.');
    const contentBase64=await new Promise((resolve,reject)=>{
      const reader=new FileReader();
      reader.onload=()=>resolve(reader.result.split(',')[1]);
      reader.onerror=()=>reject(new Error('فایل صوتی قابل خواندن نیست.'));
      reader.readAsDataURL(audio);
    });
    const data=await responseJson(await request('policies/voice-transcript',
      JSON.stringify({contentBase64,mime:audio.type}),headers));
    if(data.state==='transcribed') {
      setText(data.text);
      setSuccess('متن صوت را بازبینی کنید و سپس پیش‌نمایش بگیرید.');
    } else setSuccess('متن‌خوان محلی آماده نیست. پس از شنیدن صوت، متن فرمان را وارد کنید.');
  }
  return <section className="panel padded">
    <h2>پیشنهاد فرمان مدیر</h2>
    <details><summary>ساختار فرمان متنی و صوتی</summary>
      <p>عمل، کد مشتری، سررسید و ابتدا و انتهای بازه را با فاصله وارد کنید. تاریخ میلادی و اختلاف ساعت را صریح بنویسید.</p>
      <p><code dir="ltr">توقف‌تخصیص 0012 2026-01-15 2026-01-15T10:00+03:30 2026-01-15T18:00+03:30</code></p>
      <p>«توقف‌ثبت» همین ساختار را دارد. برای «انحصار» و «اولویت»، کد پرداخت‌کننده را در پایان وارد کنید.
      برای «حد»، سقف و حداقل اعتبار را به ریال وارد کنید و برای مقدار تعیین‌نشده از خط تیره استفاده کنید.
      برای «تمدید»، شناسهٔ درخواست و سررسید جدید را اضافه کنید. «توقف‌اضطراری» و «رفع‌توقف» دامنهٔ جداگانه دارند.</p>
    </details>
    <form onSubmit={event=>{event.preventDefault();void run(async()=>{
      setPreview(null);
      setPreview(await responseJson(await request('policies/text-preview',JSON.stringify({text}),headers)));
    });}}>
      <label>متن فرمان<textarea required maxLength={4096} value={text}
        onChange={event=>{setText(event.target.value);setPreview(null);}}/></label>
      <label>فایل صوتی<input type="file" accept="audio/ogg,audio/wav,audio/webm,audio/mpeg,audio/mp4"
        onChange={event=>{setAudio(event.target.files[0]??null);setPreview(null);setText('');}}/></label>
      {url&&<audio aria-label="بازشنوی فرمان صوتی" controls src={url}/>}
      {audio&&<button type="button" disabled={busy} onClick={()=>void run(transcribe)}>خواندن صوت با متن‌خوان محلی</button>}
      <button type="submit" className="primary" disabled={busy}>پیش‌نمایش فرمان</button>
    </form>
    {preview&&<section aria-label="پیش‌نمایش فرمان" className="note">
      <h3>{policyNames[preview.rule.action]}</h3>
      <p>{preview.rule.scope ? <>مشتری <bdi>{preview.rule.scope.customer}</bdi> · سررسید <bdi>{formatPersianDate(preview.rule.scope.due)}</bdi></> : 'دامنهٔ اضطراری سراسری'}</p>
      <p>اثر از {time(preview.rule.effectiveFrom)} · انقضا {time(preview.rule.expiresAt)} · اعتبار پیش‌نمایش تا {time(preview.confirmBefore)}</p>
      <p>نسخهٔ پایه {count(preview.baseVersion)} · {count(preview.requestCount)} درخواست و {count(preview.pendingOrderCount)} دستور در صف</p>
      {preview.rule.payer&&<p>پرداخت‌کننده <bdi>{preview.rule.payer}</bdi></p>}
      {preview.rule.maximumIrr!=null&&<p>سقف صریح {money(preview.rule.maximumIrr)}</p>}
      {preview.rule.minimumCreditIrr!=null&&<p>حداقل اعتبار صریح {money(preview.rule.minimumCreditIrr)}</p>}
      {preview.rule.extendedDue&&<p>درخواست <bdi>{preview.rule.scope.requestId}</bdi> · سررسید جدید <bdi>{formatPersianDate(preview.rule.extendedDue)}</bdi></p>}
      <button type="button" className="primary" disabled={busy} onClick={()=>void run(async()=>{
        const result=await responseJson(await request('policies/confirm',JSON.stringify({preview:preview.preview}),headers));
        setPreview(null);onConfirmed(result.version);refresh();
      })}>تأیید مستقل و ثبت سیاست</button>
    </section>}
    {error&&<p className="error" role="alert">{error}</p>}
    {success&&<p role="status">{success}</p>}
  </section>;
}

const roleLabels = {owner:'مالک', manager:'مدیر'};
const creditorCopyFields = [
  ['instructionId', 'شماره دستور'],
  ['amount', 'مبلغ'],
  ['bankTime', 'تاریخ/ساعت بانکی'],
  ['status', 'وضعیت'],
  ['bank', 'نام بانک'],
  ['tracking', 'شماره پیگیری']
];

// D07U — S-11 (Q-11/C-01): fixed-policy read-only preview of the six-field creditor copy.
// Values come verbatim from the server DTO; the browser never builds masking text, offers no
// policy selector, shows no cumulative/remaining figure and never displays original media.
function CreditorCopyPreviewPanel({headers, role, customer}) {
  const [state,setState]=useState({status:'loading',preview:null,error:''});
  const authorization=headers?.Authorization;
  useEffect(()=>{
    const controller=new AbortController();
    const auth=authorization?{Authorization:authorization}:{};
    const query=customer?'?customer='+encodeURIComponent(customer):'';
    setState({status:'loading',preview:null,error:''});
    fetch('/api/creditor-copy/preview'+query,{headers:auth,cache:'no-store',signal:controller.signal})
      .then(responseJson)
      .then(value=>{if(!controller.signal.aborted)setState({status:'success',preview:value.preview??null,error:''});})
      .catch(error=>{if(!controller.signal.aborted)setState({status:'error',preview:null,error:error.message});});
    return ()=>controller.abort();
  },[authorization,customer]);
  const preview=state.preview;
  return <section className="panel padded creditor-copy-preview" aria-label="پیش‌نمایش نسخهٔ طلبکار">
    <div className="panel-head">
      <div>
        <h2>پیش‌نمایش نسخهٔ طلبکار</h2>
        <p>نسخهٔ ارسالی به طلبکار فقط شش فیلد مصوب را دارد؛ اطلاعات شخصی و داخلی پنهان است؛ اصل مدرک حفظ می‌شود و مدرک اصلی هرگز ارسال نمی‌شود (Q-11 مصوب ۲۰۲۶-۱۲-۲۵).</p>
      </div>
      <span className="tag" data-l="نقش">{roleLabels[role]??role}</span>
    </div>
    <p className="note">سیاست نقاب‌گذاری ثابت و غیرقابل انتخاب است (Q-11)؛ هیچ انتخابگر سیاست یا سطح نقاب‌گذاری وجود ندارد و خلاصهٔ تجمعی نمایش داده نمی‌شود (C-01).</p>
    {state.status==='loading'&&<p role="status">در حال خواندن نسخهٔ طلبکار…</p>}
    {state.status==='error'&&<p className="error" role="alert">{state.error}</p>}
    {state.status==='success'&&(preview==null
      ?<p role="status">نسخهٔ طلبکار آماده نیست</p>
      :<>
        <div className="split">
          <article className="note" aria-label="پیام نسخهٔ طلبکار">
            <dl>
              {creditorCopyFields.map(([key,label])=><div key={key}>
                <dt>{label}</dt>
                <dd>{key==='instructionId'||key==='tracking'?<bdi dir="ltr">{preview.summary[key]}</bdi>:preview.summary[key]}</dd>
              </div>)}
            </dl>
          </article>
          <section aria-label="فیلدهای مجاز نسخهٔ طلبکار">
            <h3>فیلدهای مجاز</h3>
            <ul>{creditorCopyFields.map(([key,label])=><li key={key}>{label}</li>)}</ul>
          </section>
        </div>
        <div role="group" aria-label="برچسب‌های سیاست ثابت" className="creditor-copy-tags">
          {preview.originalUntouched
            ?<span className="tag green" data-l="اصل مدرک">اصل مدرک بدون تغییر</span>
            :<span className="tag amber" data-l="اصل مدرک">اصل مدرک بدون تغییر نیست</span>}
          <span className="tag">هویت پرداخت‌کننده حذف شده</span>
          <span className="tag">اطلاعات داخلی حذف شده</span>
          <span className="tag">بدون خلاصهٔ تجمعی</span>
        </div>
        <p className="note" data-l="شاخص اصل مدرک">
          {preview.originalUntouched
            ?'شاخص اصل مدرک: اصل مدرک بدون تغییر است و فقط همین شش فیلد برای طلبکار قابل ارسال است؛ مدرک اصلی در این پیش‌نمایش نمایش داده نمی‌شود.'
            :'شاخص اصل مدرک: سرور نتوانست بدون تغییر بودن اصل مدرک را تأیید کند؛ نسخهٔ طلبکار فقط از شش فیلد مصوب سرور ساخته شده است و مدرک اصلی نمایش داده نمی‌شود.'}
        </p>
      </>)}
  </section>;
}

export default function ManagerDashboard({headers,request}) {
  const authorization=headers.Authorization;
  const [filter,setFilter]=useState({customer:'',from:'',to:'',metric:'',page:1});
  const [data,setData]=useState(null);
  const [reports,setReports]=useState(null);
  const [policyNotice,setPolicyNotice]=useState(()=>readPolicyNotice(authorization));
  const [error,setError]=useState('');
  const [reload,setReload]=useState(0);
  useEffect(()=>{setPolicyNotice(readPolicyNotice(authorization));},[authorization]);
  useEffect(()=>()=>{clearPolicyNotice(authorization);},[authorization]);
  const confirmPolicy=version=>{setPolicyNotice(version);savePolicyNotice(authorization,version);};
  const dismissPolicyNotice=()=>{setPolicyNotice(null);clearPolicyNotice(authorization);};
  useEffect(()=>{
    const controller=new AbortController();
    const params=new URLSearchParams(Object.entries(filter).filter(([,value])=>value!==''));
    setData(null);
    setError('');
    const auth=authorization?{Authorization:authorization}:{};
    setReports(null);
    fetch('/api/dashboard?'+params,{headers:auth,cache:'no-store',signal:controller.signal}).then(responseJson).then(value=>{
      setData(value);
      if(value.role!=='owner'&&value.role!=='manager'){setReports([]);return;}
      return fetch('/api/manager-reports',{headers:auth,cache:'no-store',signal:controller.signal}).then(responseJson)
        .then(result=>setReports(result.reports||[])).catch(error=>{
          if(!controller.signal.aborted)setReports([]);
        });
    }).catch(error=>{
      if(!controller.signal.aborted)setError(error.message);
    });
    return ()=>controller.abort();
  },[filter,authorization,reload]);
  const drill=metric=>setFilter({...filter,metric,page:1});
  const rate=value=>value.percent==null?'نامشخص':number.format(value.percent)+'٪';
  const reportMetric=item=>(reportPeriods[item.key]??item.key)+' '+count(item.count)+(item.amountIrr==null?'':' · '+money(item.amountIrr));
  const refresh=()=>setReload(value=>value+1);
  return <div dir="rtl">
    {policyNotice!=null&&<section className="panel padded" aria-label="اعلان سیاست مدیر">
      <p className="note" role="status">{'نسخهٔ سیاست ثبت شد · '+count(policyNotice)}</p>
      <button type="button" onClick={dismissPolicyNotice}>بستن اعلان</button>
    </section>}
    <section className="panel padded">
      <h2>داشبورد تسویه</h2>
      <form className="form-grid period-form" onSubmit={event=>{
        event.preventDefault();
        const form=new FormData(event.currentTarget);
        setFilter({customer:form.get('customer'),from:form.get('from'),to:form.get('to'),metric:'',page:1});
      }}>
        <div><label htmlFor="dashboard-customer">کد مشتری</label>
          <select id="dashboard-customer" name="customer" defaultValue={filter.customer}>
            <option value="">دامنهٔ مجاز</option>
            {(data?.codes??(filter.customer?[filter.customer]:[])).map(code=><option key={code}>{code}</option>)}
          </select>
        </div>
        <label>از تاریخ تهران<PersianDateInput name="from" defaultValue={filter.from}/></label>
        <label>تا تاریخ تهران<PersianDateInput name="to" defaultValue={filter.to}/></label>
        <div className="form-actions span-3"><button type="submit">اعمال بازه</button></div>
      </form>
      {error&&<p role="alert" className="error">{error}</p>}
      {!data&&!error&&<p role="status">در حال خواندن داشبورد…</p>}
      {data&&<>
        {data.emergencyStopped&&<p role="status" className="note">توقف اضطراری فعال است.</p>}
        <div className="metrics metrics-7">
          <article><span>تکمیل به تعداد دستور</span><strong>{rate(data.completion)}</strong><span>{count(data.completion.completed)} از {count(data.completion.total)}</span>
            <button type="button" onClick={()=>drill('outstanding')}>دستورهای باز</button></article>
          <article><span>تکمیل به مبلغ دستور</span><strong>{rate(data.completionValue)}</strong>
            <span>{money(data.completionValue.creditedIrr)} از {money(data.completionValue.assignedIrr)}</span></article>
          <article><span>گردش خالص تأییدشده</span><strong>{money(data.turnoverIrr)}</strong>
            <button type="button" onClick={()=>drill('turnover')}>پرداخت‌های گردش</button></article>
          <article><span>ماندهٔ دستور و رزرو باز</span><strong>{money(data.outstandingIrr)}</strong><span>رزرو {money(data.exposureIrr)}</span></article>
          <article><span>فیش‌های مشکوک به تکراری</span><strong>{count(data.duplicateSuspected)}</strong>
            <button type="button" onClick={()=>drill('duplicate_suspected')}>فیش‌های مشکوک به تکراری</button></article>
          <article><span>مازاد پرداخت تأییدشده</span><strong>{money(data.overpaymentSurplusIrr)}</strong>
            <button type="button" onClick={()=>drill('overpayment_surplus')}>مازاد پرداخت</button></article>
          <article><span>بدهی سررسیدگذشته</span><strong>{money(data.overdueIrr)}</strong>
            <button type="button" onClick={()=>drill('overdue')}>بدهی سررسیدگذشته</button></article>
        </div>
        <p>موارد مشکوک به تکراری {count(data.duplicateSuspected)} · مازاد پرداخت {count(data.overpaymentSurplus)} مورد · بدهی سررسیدگذشته {count(data.overdue)} مورد</p>
        <p>اعتباردهیِ در انتظار وصول {money(data.creditedPendingIrr)} · وصول مستقل بانک {money(data.independentlyCollectedIrr)}</p>
        <p>پرداخت و ارسال در مهلت {rate(data.onTime)} · {count(data.onTime.completed)} از {count(data.onTime.total)} نمونهٔ دارای زمان</p>
        <div className="table"><table><thead><tr><th>تأخیر</th><th>نمونه</th><th>نامشخص</th><th>میانگین (ثانیه)</th><th>میانه (ثانیه)</th></tr></thead>
          <tbody>{[['بانک تا ارسال مشتری',data.customerDelay],['ارسال تا دریافت سرور',data.serverDelay]].map(([label,delay])=><tr key={label}>
            <td>{label}</td><td>{count(delay.samples)}</td><td>{count(delay.unknown)}</td><td>{count(delay.meanSeconds)}</td><td>{count(delay.medianSeconds)}</td>
          </tr>)}</tbody></table></div>
        {data.role!=='accountant'&&<p>تطبیق در بازبینی اپراتور {count(data.operatorRechecks.completed)} از {count(data.operatorRechecks.total)} تلاش</p>}
        <p>اعتبار ثبت‌شده {money(data.creditIrr)} · سررسید نامشخص {count(data.unknownDue)}</p>
        {data.limits.map(limit=><p key={limit.version}>
          کد <bdi>{limit.customer}</bdi> · سررسید <bdi>{formatPersianDate(limit.due)}</bdi> · سقف {money(limit.maximumIrr)} · حداقل اعتبار {money(limit.minimumCreditIrr)}
          {' · '}منبع ورود دستی، سیاست مدیر نسخهٔ {count(limit.version)} · {limit.active?'فعال':'غیرفعال'} · {time(limit.recordedAt)}
        </p>)}
        <nav className="dash-detail-nav" aria-label="جزئیات داشبورد">
          {Object.entries({partial:data.partial,cancelled:data.cancelled,unknown_time:data.unknownTiming,
            late:data.onTime.total-data.onTime.completed,exception:data.selectedExceptions,non_payment:data.selectedNonPayment,
            incomplete_pair:data.selectedIncomplete,delivery:Object.values(data.delivery).reduce((sum,value)=>sum+value,0),
            operator:Object.values(data.operatorActions).reduce((sum,value)=>sum+value,0)}).map(([metric,value])=>
            <button type="button" key={metric} aria-pressed={data.metric===metric}
              className={data.metric===metric?'active':undefined} onClick={()=>drill(metric)}>{periods[metric]} · {count(value)}</button>)}
        </nav>
        {data.metric&&<section aria-label="جزئیات داشبورد">
          <h3>{periods[data.metric]} · {count(data.totalCases)}</h3>
          {data.totalCases===0?<p>موردی در بازه پیدا نشد.</p>:<div className="table"><table>
            <thead><tr><th>شناسه</th><th>دستور</th><th>وضعیت</th><th>مبلغ</th><th>زمان</th><th>عمر (ثانیه)</th></tr></thead>
            <tbody>{data.cases.map(item=><tr key={[item.metric,item.id,item.detail].join(':')}>
              <td><bdi>{item.id}</bdi></td><td><bdi>{item.instructionId??'—'}</bdi></td><td>{states[item.status]??item.status}</td>
              <td>{item.amountIrr==null?'—':money(item.amountIrr)}</td><td>{time(item.at)}</td><td>{item.ageSeconds==null?'—':count(item.ageSeconds)}</td>
            </tr>)}</tbody>
          </table></div>}
          {data.page>1&&<button type="button" onClick={()=>setFilter({...filter,page:data.page-1})}>صفحهٔ قبل</button>}
          {data.page*data.pageSize<data.totalCases&&<button type="button" onClick={()=>setFilter({...filter,page:data.page+1})}>صفحهٔ بعد</button>}
        </section>}
      </>}
    </section>
    {data&&(data.role==='owner'||data.role==='manager')&&<CreditorCopyPreviewPanel headers={headers} role={data.role} customer={filter.customer}/>}
    {data&&(data.role==='owner'||data.role==='manager')&&<section className="panel padded" aria-label="گزارش روزانهٔ مدیر">
      <h2>گزارش روزانهٔ مدیر</h2>
      {reports==null?<p role="status">در حال خواندن گزارش روزانه…</p>:
        reports.length===0?<p>گزارشی برای نمایش ثبت نشده است.</p>:
        <div className="table"><table>
          <thead><tr><th>روز</th><th>گیرنده</th><th>دامنه</th><th>وضعیت</th><th>شاخص‌ها</th><th>زمان ثبت</th></tr></thead>
          <tbody>{reports.map(item=><tr key={item.key}>
            <td><bdi>{formatPersianDate(item.day)}</bdi></td>
            <td><bdi>{count(item.recipient)}</bdi></td>
            <td>{item.payload?.customers?.length?item.payload.customers.join('، '):'نامشخص'}</td>
            <td>{states[item.status]??item.status}</td>
            <td><ul>{(item.payload?.metrics??[]).map(metric=><li key={metric.key}>{reportMetric(metric)}</li>)}</ul></td>
            <td>{time(item.queuedAt)}</td>
          </tr>)}</tbody>
        </table></div>}
    </section>}
    {data?.commandAvailable&&<PolicyCommands headers={headers} request={request} refresh={refresh} onConfirmed={confirmPolicy}/>}
  </div>;
}
