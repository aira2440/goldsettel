import React, {useEffect, useRef, useState} from 'react';
import PartnerDossier from './PartnerDossier.jsx';
import { PersianDateInput } from './PersianDateInput.jsx';
import { formatDetailValue } from './persianDate.js';

const statuses={ACTIVE:'فعال',INACTIVE:'غیرفعال',BLOCKED:'مسدود'};
const types={Individual:'حقیقی',Organization:'حقوقی'};
const empty={kimiaCode:'',type:'Individual',firstName:'',lastName:'',organizationName:'',displayName:'',mobile:'',telegramUserId:'',telegramUsername:''};
const time=value=>value?new Date(value).toLocaleString('fa-IR',{timeZone:'Asia/Tehran'}):'—';
const localDay=()=>new Intl.DateTimeFormat('sv-SE',{timeZone:'Asia/Tehran',dateStyle:'short'}).format(new Date());
const tabs=['اطلاعات مشتری','گروه‌های تلگرام','نمایندگان مجاز','مانده حساب','تاریخچه عملیات','سوابق تغییرات','تراکنش‌ها','بایگانی رسید','مغایرت‌ها','تحویل خلاصه'];
const dossierSections=['trades','receipts','discrepancies','delivery'];
const steps=['اطلاعات پایه','اطلاعات ارتباطی','اتصال گروه تلگرام','نمایندگان مجاز','بررسی و تأیید'];
const fieldDefs={kimiaCode:'کد کیمیا',firstName:'نام',lastName:'نام خانوادگی',organizationName:'نام سازمان',displayName:'نام نمایشی',mobile:'موبایل اصلی',telegramUserId:'شناسه عددی تلگرام مشتری',telegramUsername:'نام کاربری تلگرام (اختیاری)'};
const ltr=new Set(['kimiaCode','mobile','telegramUserId','telegramUsername']);
const memberName=m=>[m?.firstName,m?.lastName].filter(v=>v&&String(v).trim()).join(' ').trim()||(m?.username?'@'+m.username:String(m?.userId??''));
const memberOptionLabel=m=>[memberName(m),m?.username?'@'+m.username:null,String(m?.userId??'')].filter((v,i,a)=>v&&a.indexOf(v)===i).join(' · ');
function Field({name,value,onChange,disabled=false}) {
  return <label>{fieldDefs[name]}<input name={name} dir={ltr.has(name)?'ltr':undefined} value={value??''} onChange={e=>onChange(name,e.target.value)} disabled={disabled}/></label>
}
function DataTable({heads,children}) {return <div className="table"><table><thead><tr>{heads.map(h=><th key={h}>{h}</th>)}</tr></thead><tbody>{children}</tbody></table></div>}
function Badge({status}) {return <span className={'tag '+(status==='ACTIVE'?'green':status==='BLOCKED'?'amber':'')}>{statuses[status]??status}</span>}
function Tabs({items,selected,change}) {return <div className="cm-tabs" role="tablist">{items.map((item,i)=><button role="tab" aria-selected={selected===i} key={item} onClick={()=>change(i)}>{item}</button>)}</div>}
export default function Customers({headers,onChange,telegram,request}) {
  const [list,setList]=useState(null), [search,setSearch]=useState(''), [status,setStatus]=useState(''), [type,setType]=useState(''), [page,setPage]=useState(1);
  const [groupSearch,setGroupSearch]=useState(''), [tracking,setTracking]=useState('');
  const [selected,setSelected]=useState(null), [tab,setTab]=useState(0), [mode,setMode]=useState('list'), [draft,setDraft]=useState(empty), [step,setStep]=useState(0);
  const [error,setError]=useState(''), [notice,setNotice]=useState(''), [busy,setBusy]=useState(false), [refresh,setRefresh]=useState(0);
  const [groups,setGroups]=useState(null), [link,setLink]=useState(null), [remaining,setRemaining]=useState(0);
  const [reps,setReps]=useState(null), [history,setHistory]=useState(null), [balances,setBalances]=useState(null);
  const [due,setDue]=useState(localDay), [historyPage,setHistoryPage]=useState(1), [kind,setKind]=useState(''), [from,setFrom]=useState(''), [to,setTo]=useState(''), [historyStatus,setHistoryStatus]=useState('');
  const [discovery,setDiscovery]=useState(null), [sourceRecord,setSourceRecord]=useState(null);
  const [repDraft,setRepDraft]=useState({fullName:'',mobile:'',telegramUserId:''});
  const [repPickGroup,setRepPickGroup]=useState(''), [repPickMembers,setRepPickMembers]=useState(null), [repPickMember,setRepPickMember]=useState('');
  const [editGroups,setEditGroups]=useState(null), [editMembers,setEditMembers]=useState(null), [editPick,setEditPick]=useState('');
  const creationKey=useRef(null), approvalWait=useRef(null);
  const [approval,setApproval]=useState(null);
  useEffect(()=>()=>{approvalWait.current?.(false);approvalWait.current=null;},[]);
  const path=selected?'customers/'+selected.id:'customers';
  async function api(url, method='GET', body) {
    // Capture the serialized payload exactly once. Confirmation can never submit edited fields.
    const raw=body===undefined?undefined:JSON.stringify(body);
    const send=(approvalId)=>fetch('/api/'+url,{method,headers:{...headers,...(raw===undefined?{}:{'Content-Type':'application/json'}),...(approvalId?{'X-GoldSettle-Approval':approvalId}:{})},cache:'no-store',...(raw===undefined?{}:{body:raw})});
    let response=await send();
    let result=await response.json().catch(()=>({}));
    if(response.status===403&&result.approvalRequired&&result.approval){
      const prompt=result.approval, subject=selected?.displayName??selected?.kimiaCode;
      const rep=reps?.find(r=>url.includes('/representatives/'+r.id));
      const cancelPath='customers/'+selected.id+'/approval/'+prompt.id+'/cancel';
      let hint='';
      try{
        while(Date.now()<Date.parse(prompt.expires)){
          const proceed=await new Promise(resolve=>{
            approvalWait.current=resolve;
            setApproval({...prompt,subject,representative:rep?.fullName,group:body?.chatId,status:body?.status,version:body?.expectedVersion,hint});
          });
          approvalWait.current=null;
          if(!proceed){
            // Cancellation is idempotent and revokes even an already confirmed pending challenge.
            const cancelled=await fetch('/api/'+cancelPath,{method:'POST',headers,cache:'no-store'});
            if(!cancelled.ok)throw new Error('لغو تأیید قابل بررسی نبود؛ تا انقضا دوباره از فرمان استفاده نکنید.');
            throw new Error('درخواست لغو شد.');
          }
          if(Date.now()>=Date.parse(prompt.expires))break;
          response=await send(prompt.id);
          result=await response.json().catch(()=>({}));
          if(response.ok)return result;
          if(response.status!==403)break;
          hint='تأیید هنوز دریافت نشده یا درخواست تغییر کرده است. پس از تأیید در تلگرام دوباره تلاش کنید یا درخواست تازه بسازید.';
        }
        if(Date.now()>=Date.parse(prompt.expires))throw new Error('زمان تأیید تمام شد؛ عملیات را دوباره آغاز کنید.');
      }finally{setApproval(null);}
    }
    if(!response.ok) throw new Error(result.error??(response.status===403?'عملیات به تأیید مستقل و دسترسی مجاز نیاز دارد.':'عملیات انجام نشد.'));
    return result;
  }
  async function action(fn,success) {
    setBusy(true);setError('');setNotice('');
    try {await fn();if(success)setNotice(success);}
    catch(e){setError(e.message);}
    finally{setBusy(false);}
  }
  useEffect(()=>{
    let alive=true;setList(null);
    const query=new URLSearchParams({search,status,type,page,pageSize:15,group:groupSearch,tracking});
    const timer=setTimeout(()=>api('customers?'+query).then(v=>alive&&setList(v)).catch(e=>alive&&setError(e.message)),180);
    return()=>{alive=false;clearTimeout(timer);};
  },[search,status,type,page,refresh,groupSearch,tracking]);
  useEffect(()=>{
    if(!selected)return;
    let alive=true;
    const fetchData=async()=>{
      try{
        const profile=await api(path);
        if(!alive)return;
        setSelected(profile);
        if(tab===1){const data=await api(path+'/groups');if(alive)setGroups(data);}
        if(tab===2){const [data,groupData]=await Promise.all([api(path+'/representatives'),api(path+'/groups')]);if(alive){setReps(data);setGroups(groupData);const active=(groupData??[]).filter(g=>!g.revokedAt);setRepPickGroup(previous=>active.some(g=>String(g.chatId)===String(previous))?previous:(active[0]?String(active[0].chatId):''));}}
        if(tab===3){const data=await api(path+'/balances?due='+due);if(alive)setBalances(data);}
        if(tab===4||tab===5){const query=new URLSearchParams({page:historyPage,pageSize:20,kind:tab===5?'audit':kind,status:historyStatus});if(from)query.set('from',from);if(to)query.set('to',to);const data=await api(path+'/history?'+query);if(alive)setHistory(data);}
      }catch(e){if(alive)setError(e.message);}
    };
    void fetchData();
    const timer=tab===1?setInterval(fetchData,3500):null;
    return()=>{alive=false;if(timer)clearInterval(timer);};
  },[selected?.id,tab,refresh,due,historyPage,kind,from,to,historyStatus]);
  useEffect(()=>{
    if(!link)return;
    const tick=()=>setRemaining(Math.max(0,Math.ceil((link.expires-Date.now())/1000)));
    tick();const timer=setInterval(tick,1000);return()=>clearInterval(timer);
  },[link]);
  useEffect(()=>{
    if(tab!==2 || !selected || !repPickGroup){setRepPickMembers(null);return;}
    let alive=true;setRepPickMembers(null);
    api('groups/'+encodeURIComponent(repPickGroup)+'/members?page=1&pageSize=100')
      .then(value=>{if(alive)setRepPickMembers(value.items??[]);})
      .catch(e=>{if(alive){setRepPickMembers([]);setError(e.message);}});
    return()=>{alive=false;};
  },[tab,selected?.id,repPickGroup,refresh]);
  useEffect(()=>{
    if(mode!=='edit' || !selected){setEditGroups(null);setEditMembers(null);return;}
    let alive=true;
    api(path+'/groups').then(async groupData=>{
      if(!alive)return;
      const active=(groupData??[]).filter(g=>!g.revokedAt);
      setEditGroups(active);
      const lists=await Promise.all(active.map(g=>api('groups/'+encodeURIComponent(g.chatId)+'/members?page=1&pageSize=100').then(v=>v.items??[]).catch(()=>[])));
      if(!alive)return;
      const seen=new Set(),merged=[];
      for(const list of lists)for(const member of list){const key=String(member.userId);if(!seen.has(key)){seen.add(key);merged.push(member);}}
      merged.sort((a,b)=>(a.status==='present'?0:1)-(b.status==='present'?0:1));
      setEditMembers(merged);
    }).catch(e=>{if(alive){setEditGroups([]);setEditMembers([]);setError(e.message);}});
    return()=>{alive=false;};
  },[mode,selected?.id,refresh]);
  useEffect(()=>{
    if(!discovery||discovery.state==='confirmed')return;
    let alive=true;
    const timer=setInterval(()=>api(path+'/groups/discovery/'+discovery.id).then(value=>{if(alive)setDiscovery(old=>({...old,...value,command:old?.command}));}).catch(e=>alive&&setError(e.message)),2500);
    return()=>{alive=false;clearInterval(timer);};
  },[discovery?.id,discovery?.state,path]);
  const readSource=async row=>{
    try {
      const query=new URLSearchParams({kind:row.kind,recordId:row.id,pageSize:1});
      const data=await api(path+'/history?'+query);
      if(!data.items?.length)throw new Error('سابقه دیگر در دسترس نیست یا وضعیت آن تغییر کرده است.');
      setSourceRecord(data.items[0]);
    }catch(e){setError(e.message);}
  };
  const change=(name,value)=>setDraft(old=>({...old,[name]:value}));
  const choose=(customer,nextTab=0)=>{setSelected(customer);setMode('details');setTab(nextTab);setError('');setNotice('');setGroups(null);setReps(null);setHistory(null);setBalances(null);setLink(null);setDiscovery(null);setHistoryPage(1);setSourceRecord(null);setRepPickGroup('');setRepPickMember('');setRepPickMembers(null);setEditGroups(null);setEditMembers(null);setEditPick('');};
  const reload=()=>{setRefresh(x=>x+1);onChange?.();};
  function begin(customer=null){setDraft(customer?{...empty,...customer,type:customer.type??"Individual"}:empty);setMode(customer?'edit':'create');setStep(0);setError('');setNotice('');setEditPick('');creationKey.current=crypto.randomUUID();}
  function validate(stage){
    if(stage===0&&(!draft.kimiaCode.trim()||(draft.type==='Individual'?!(draft.firstName?.trim()&&draft.lastName?.trim()):!draft.organizationName?.trim())))throw new Error('کد کیمیا و نام کامل مشتری یا سازمان را وارد کنید.');
    if(stage===1&&!draft.mobile?.trim())throw new Error('شماره موبایل را وارد کنید.');
  }
  function save(){return action(async()=>{
    validate(0);validate(1);
    const body=Object.fromEntries(Object.keys(empty).map(k=>[k,draft[k]]));
    const data=await api(mode==='edit'?path:'customers',mode==='edit'?'PUT':'POST',{...body,expectedVersion:mode==='edit'?draft.version:null,key:mode==='create'?creationKey.current:null});
    choose(data);reload();
  },'پروفایل مشتری ذخیره شد. اتصال گروه و نمایندگان اختیاری هستند.');}
  const manual=e=>{e.preventDefault();const f=new FormData(e.currentTarget);void action(async()=>{
    const result=await api(path+'/groups/link','POST',{chatId:String(f.get('chatId')??'')});
    setLink({code:result.code,expires:Date.now()+1000*(result.expiresIn??300)});
  },'کد اتصال در گفت‌وگوی خصوصی مالک قابل استفاده است.');}
  function beginDiscovery(){void action(async()=>{setDiscovery(await api(path+'/groups/discovery','POST',{}));},'فرمان شناسایی گروه آماده شد.')}
  const confirmDiscovery=()=>action(async()=>{await api(path+'/groups/discovery/'+discovery.id+'/confirm','POST',{});setDiscovery(null);reload();},'گروه تأیید و متصل شد.');
  const copy=async value=>{try{await navigator.clipboard.writeText(value);setNotice('فرمان کپی شد.');}catch{setError('کپی خودکار ممکن نیست؛ فرمان را انتخاب و کپی کنید.');}};
  const changeStatus=e=>{e.preventDefault();const f=new FormData(e.currentTarget);void action(async()=>{const result=await api(path+'/status','POST',{status:f.get('status'),reason:f.get('reason'),expectedVersion:selected.version});setSelected(result);reload();},'وضعیت به‌روز شد.');};
  const registerRep=e=>{e.preventDefault();const f=new FormData(e.currentTarget);void action(async()=>{await api(path+'/representatives','POST',{fullName:f.get('fullName'),mobile:f.get('mobile'),telegramUserId:f.get('telegramUserId'),groups:f.getAll('groups')});setRepDraft({fullName:'',mobile:'',telegramUserId:''});reload();},'نماینده ثبت شد؛ دسترسی نیازمند تأیید مستقل است.');};
  const useRepMember=()=>{const member=(repPickMembers??[]).find(item=>String(item.userId)===String(repPickMember));if(!member)return;setRepDraft(old=>({...old,fullName:old.fullName?.trim()?old.fullName:memberName(member),telegramUserId:String(member.userId)}));setNotice('عضو انتخاب‌شده در فرم نماینده درج شد.');};
  const useEditMember=value=>{setEditPick(value);const member=(editMembers??[]).find(item=>String(item.userId)===String(value));if(!member)return;change('telegramUserId',String(member.userId));if(member.username)change('telegramUsername',member.username);};
  const repAction=(r,grant)=>action(async()=>{await api(path+'/representatives/'+r.id+(grant?'/grant':'/revoke'),'POST',{expectedVersion:r.version});reload();},grant?'دسترسی نماینده تأیید شد.':'دسترسی نماینده لغو شد.');
  return <section className="panel cm" aria-label="مدیریت مشتریان">
    <div className="panel-head"><div><h2>{mode==='list'?'مدیریت مشتریان':mode==='create'?'ثبت مشتری جدید':mode==='edit'?'ویرایش مشتری':selected?.displayName??'مشتری '+selected?.kimiaCode}</h2><p>{mode==='list'?'پرونده محرمانه و اتصال مشتریان کیمیا':'اطلاعات محلی؛ تأیید کیمیا فقط با شواهد معتبر'}</p></div>
      {mode==='list'?<button className="primary" onClick={()=>begin()}>ثبت مشتری جدید</button>:<button onClick={()=>{setMode('list');setSelected(null);setError('');setNotice('');}}>بازگشت به فهرست</button>}</div>
    <div className="padded">
      {approval&&<div className="cm-approval-backdrop"><section className="panel cm-approval" role="dialog" aria-modal="true" aria-label="تأیید مستقل عملیات">
        <h3>تأیید مستقل عملیات</h3><p><strong>{approval.action}</strong> · {approval.subject}</p>
        {approval.representative&&<p>نماینده: {approval.representative}</p>}{approval.group&&<p>گروه: <bdi>{approval.group}</bdi></p>}{approval.status&&<p>وضعیت جدید: {statuses[approval.status]}</p>}
        <p>نسخه: {approval.version} · اعتبار تا {time(approval.expires)}</p>
        <p>فقط اگر این عملیات را خودتان آغاز کرده‌اید، فرمان زیر را در گفت‌وگوی خصوصی مالک با ربات بفرستید. آن را در گروه یا برای فرد دیگری نفرستید.</p>
        <code dir="ltr">{approval.command}</code><button onClick={()=>copy(approval.command)}>کپی فرمان تأیید</button>
        {approval.hint&&<p role="alert" className="error">{approval.hint}</p>}
        <div className="cm-actions"><button className="primary" onClick={()=>{const cb=approvalWait.current;approvalWait.current=null;setApproval(null);cb?.(true);}}>تأیید کردم؛ ادامه عملیات</button><button onClick={()=>{const cb=approvalWait.current;approvalWait.current=null;setApproval(null);cb?.(false);}}>انصراف</button></div>
      </section></div>}
      {sourceRecord&&<div className="cm-approval-backdrop"><section className="panel cm-approval" role="dialog" aria-modal="true" aria-label="سابقه منبع"><h3>{sourceRecord.label}</h3><p><bdi>{sourceRecord.id}</bdi> · {time(sourceRecord.at)}</p><dl className="cm-record">{Object.entries(sourceRecord.detail??{}).map(([k,v])=><div key={k}><dt>{k}</dt><dd dir="auto">{formatDetailValue(v)}</dd></div>)}</dl><button onClick={()=>setSourceRecord(null)}>بستن</button></section></div>}
      {error&&<p className="error" role="alert">{error}</p>}{notice&&<p className="note" role="status">{notice}</p>}
      {mode==='list'&&<>
        <div className="cm-filters cm-filters-5"><label>جستجو<input value={search} placeholder="کد، نام، موبایل، شناسه تلگرام" onChange={e=>{setSearch(e.target.value);setPage(1);}}/></label><label>گروه<input value={groupSearch} placeholder="عنوان یا شناسهٔ گروه" onChange={e=>{setGroupSearch(e.target.value);setPage(1);}}/></label><label>کد پیگیری<input dir="ltr" value={tracking} onChange={e=>{setTracking(e.target.value);setPage(1);}}/></label><label>وضعیت<select value={status} onChange={e=>{setStatus(e.target.value);setPage(1);}}><option value="">همه</option>{Object.entries(statuses).map(([v,n])=><option key={v} value={v}>{n}</option>)}</select></label><label>نوع مشتری<select value={type} onChange={e=>{setType(e.target.value);setPage(1);}}><option value="">همه</option>{Object.entries(types).map(([v,n])=><option key={v} value={v}>{n}</option>)}</select></label></div>
        {!list?<p className="empty" role="status">در حال خواندن مشتریان…</p>:list.items.length===0?<p className="empty">مشتری یافت نشد.</p>:<DataTable heads={['کد کیمیا','نام مشتری','موبایل','نوع','وضعیت','گروه‌ها','نمایندگان','مانده','آخرین فعالیت','عملیات']}>{list.items.map(c=><tr key={c.id}><td><bdi>{c.kimiaCode}</bdi></td><td className="cm-name">{c.displayName??'نیازمند تکمیل'}{c.requiresCompletion&&<small>پروفایل ناقص</small>}</td><td><bdi>{c.mobile??'—'}</bdi></td><td>{types[c.type]??'ثبت نشده'}</td><td><Badge status={c.status}/></td><td>{c.groupCount}</td><td>{c.representativeCount}</td><td>استعلام لازم است</td><td>{time(c.lastActivity)}</td><td><div className="cm-actions"><button className="sm" onClick={()=>choose(c)}>مشاهده جزئیات</button><button className="sm" onClick={()=>{choose(c);begin(c);}}>ویرایش</button><button className="sm" onClick={()=>choose(c,1)}>اتصال گروه تلگرام</button><button className="sm" onClick={()=>choose(c)}>تغییر وضعیت</button></div></td></tr>)}</DataTable>}
        {list&&<div className="cm-actions"><button className="sm" disabled={page<=1} onClick={()=>setPage(page-1)}>قبلی</button><span>صفحه {page} · {list.total} مشتری</span><button className="sm" disabled={page*list.pageSize>=list.total} onClick={()=>setPage(page+1)}>بعدی</button></div>}
      </>}
      {(mode==='create'||mode==='edit')&&<>
        {mode==='create'&&<Tabs items={steps} selected={step} change={i=>{if(i<=step)setStep(i);}}/>}
        <form noValidate onSubmit={e=>{e.preventDefault();if(mode==='edit'||step===4)void save();else try{validate(step);setStep(x=>x+1);setError('');}catch(e){setError(e.message);}}}>
          {(mode==='edit'||step===0)&&<div className="form-grid">{['kimiaCode'].map(name=><Field key={name} name={name} value={draft[name]} onChange={change} disabled={mode==='edit'}/>)}<label>نوع مشتری<select value={draft.type??'Individual'} onChange={e=>change('type',e.target.value)}>{Object.entries(types).map(([v,n])=><option key={v} value={v}>{n}</option>)}</select></label>{(draft.type==='Organization'?['organizationName','firstName','lastName','displayName']:['firstName','lastName','displayName']).map(name=><Field key={name} name={name} value={draft[name]} onChange={change}/>)}</div>}
          {(mode==='edit'||step===1)&&<div className="form-grid">{['mobile','telegramUserId','telegramUsername'].map(name=><Field key={name} name={name} value={draft[name]} onChange={change}/>)}</div>}
          {mode==='edit'&&<><label>انتخاب از اعضای گروه‌های متصل<select name="customerTelegramPicker" aria-label="انتخاب از اعضای گروه‌های متصل" disabled={!editGroups?.length} value={editPick} onChange={e=>useEditMember(e.target.value)}>
            <option value="">{editGroups===null?'در حال خواندن…':editGroups.length?'انتخاب عضو…':'گروه متصل فعالی وجود ندارد'}</option>
            {(editMembers??[]).map(member=><option key={member.userId} value={String(member.userId)}>{memberOptionLabel(member)}</option>)}
          </select></label><span className="help">انتخاب عضو، «شناسه عددی تلگرام» و در صورت مشاهده «نام کاربری تلگرام» را پر می‌کند؛ ورود دستی همچنان ممکن است.</span></>}
          {mode==='create'&&step===1&&<p className="help">پس از ثبت پروفایل و اتصال گروه، انتخاب از اعضا فعال می‌شود.</p>}
          {mode==='create'&&step===2&&<p className="note">اختیاری — پس از ثبت پروفایل از جزئیات مشتری گروه تلگرام را متصل کنید.</p>}
          {mode==='create'&&step===3&&<p className="note">اختیاری — پس از ثبت پروفایل، نمایندگان را ثبت و دسترسی آنها را جداگانه تأیید کنید.</p>}
          {mode==='create'&&step===4&&<div className="two"><div><h3>اطلاعات پایه</h3><p><bdi>{draft.kimiaCode}</bdi> · {types[draft.type]}</p><p>{draft.displayName||draft.organizationName||draft.firstName+' '+draft.lastName}</p></div><div><h3>اطلاعات ارتباطی</h3><p><bdi>{draft.mobile}</bdi></p><p>اتصال گروه و نمایندگان: تکمیل نشده</p></div></div>}
          <div className="cm-actions">{mode==='create'&&step>0&&<button type="button" onClick={()=>setStep(x=>x-1)}>مرحله قبل</button>}<button className="primary" disabled={busy} type="submit">{mode==='edit'||step===4?'ذخیره پروفایل':'مرحله بعد'}</button>{mode==='create'&&step>1&&step<4&&<button type="button" disabled={busy} onClick={save}>ذخیره پروفایل بدون تلگرام</button>}</div>
        </form>
      </>}
      {mode==='details'&&selected&&<>
        <div className="cm-profile-summary"><Badge status={selected.status}/><span>کد کیمیا: <bdi>{selected.kimiaCode}</bdi></span><span>{selected.requiresCompletion?'پروفایل نیازمند تکمیل':'پروفایل محلی ثبت شده'}</span><span>تأیید کیمیا: {selected.kimiaVerification==='verified'?'تأیید شده':selected.kimiaVerification==='failed'?'ناموفق':'در دسترس نیست'}</span></div>
        {selected.status!=='ACTIVE'&&<p className="note">فعالیت جدید متوقف است؛ سوابق و رزروها محفوظ‌اند. <button onClick={()=>{setKind('hold');setHistoryPage(1);setTab(4);}}>مشاهده موارد نیازمند بررسی</button></p>}
        <Tabs items={tabs} selected={tab} change={i=>{setTab(i);setHistoryPage(1);setError('');}}/>
        {tab===0&&<><dl className="cm-profile">{Object.keys(fieldDefs).map(k=><div key={k}><dt>{fieldDefs[k]}</dt><dd dir={ltr.has(k)?'ltr':undefined}>{selected[k]??'ثبت نشده'}</dd></div>)}</dl><button onClick={()=>begin(selected)}>ویرایش اطلاعات</button><form className="entryform" noValidate onSubmit={changeStatus}><h3>تغییر وضعیت</h3><div className="form-grid"><label>وضعیت جدید<select name="status" defaultValue={selected.status} key={selected.status}>{Object.entries(statuses).map(([v,n])=><option value={v} key={v}>{n}</option>)}</select></label><label>دلیل<input name="reason" placeholder="برای مسدودی یا رفع مسدودی الزامی"/></label></div><button disabled={busy}>ثبت تغییر وضعیت</button><small>اقدام حساس؛ تأیید مستقل لازم است.</small></form></>}
        {tab===1&&<><div className="two"><div><h3>اتصال با شناسه گروه</h3><form noValidate onSubmit={manual}><label>شناسه عددی گروه<input name="chatId" dir="ltr" placeholder="-..."/></label><button className="primary" disabled={busy||selected.status!=='ACTIVE'}>ساخت کد اتصال</button></form>{link&&<div className="note"><p>فرمان را فقط در گفت‌وگوی خصوصی ربات با حساب مالک بفرستید.</p><code dir="ltr">/bind {link.code}</code><p>اعتبار: {remaining} ثانیه</p><button disabled={!remaining} onClick={()=>copy('/bind '+link.code)}>کپی فرمان</button></div>}</div><div><h3>شناسایی گروه با تلگرام</h3><p>مالک فرمان شناسایی را در گروه مقصد ارسال و سپس در پنل تأیید می‌کند.</p>{telegram==='offline'&&<p className="note">تلگرام آفلاین است؛ اتصال ربات و مجوز دریافت پیام‌ها را بررسی کنید.</p>}<button disabled={busy||selected.status!=='ACTIVE'||telegram==='offline'} onClick={beginDiscovery}>اتصال گروه جدید</button>{discovery&&<div className="note"><code dir="ltr">{discovery.command}</code><p>انقضا: {time(discovery.expires)}</p><button onClick={()=>copy(discovery.command)}>کپی فرمان شناسایی</button>{discovery.state==='observed'&&<><p>{discovery.title} · <bdi>{discovery.maskedChatId}</bdi></p><button className="primary" onClick={confirmDiscovery}>تأیید اتصال گروه</button></>}{discovery.state==='expired'&&<p>کد منقضی شد؛ دوباره شروع کنید.</p>}</div>}</div></div>
          <h3 className="cm-section-title">سوابق اتصال گروه</h3>{groups===null?<p className="empty">در حال خواندن…</p>:groups.length===0?<p className="empty">گروهی متصل نشده است.</p>:<DataTable heads={['گروه','شناسه','نسخه','اتصال','لغو','عملیات']}>{groups.map(g=><tr key={g.chatId+':'+g.version}><td>{g.title||'گروه تلگرام'}</td><td><bdi>{g.chatId}</bdi></td><td>{g.version}</td><td>{time(g.validFrom)}</td><td>{time(g.revokedAt)}</td><td>{!g.revokedAt&&<button className="danger sm" disabled={busy} onClick={()=>action(async()=>{await api(path+'/groups/revoke','POST',{chatId:g.chatId,expectedVersion:g.version});reload();},'اتصال لغو شد.')}>لغو اتصال</button>}</td></tr>)}</DataTable>}</>}
        {tab===2&&<><form className="entryform" noValidate onSubmit={registerRep}><h3>ثبت نماینده جدید</h3>
          {(groups??[]).some(g=>!g.revokedAt) ? <div className="subpanel" aria-label="انتخاب از اعضای گروه‌های متصل مشتری">
            <h4>انتخاب از اعضای گروه‌های متصل مشتری</h4>
            <div className="form-grid two-col">
              <label>گروه<select name="repGroup" value={repPickGroup} onChange={e=>{setRepPickGroup(e.target.value);setRepPickMember('');setRepPickMembers(null);}}>{(groups??[]).filter(g=>!g.revokedAt).map(g=><option key={g.chatId} value={String(g.chatId)}>{g.title||'گروه متصل'} · {g.chatId}</option>)}</select></label>
              <label>عضو<select name="repMember" value={repPickMember} onChange={e=>setRepPickMember(e.target.value)}>
                <option value="">{repPickMembers===null?'در حال خواندن اعضا…':'انتخاب عضو…'}</option>
                {(repPickMembers??[]).map(member=><option key={member.userId} value={String(member.userId)}>{memberOptionLabel(member)}</option>)}
              </select></label>
            </div>
            <div className="form-actions"><button type="button" disabled={!repPickMember} onClick={useRepMember}>استفاده از این عضو</button></div>
            <p className="help">پس از انتخاب، «شناسه عددی تلگرام» و در صورت مشاهده، نام پر می‌شود؛ ورود دستی به‌عنوان جایگزین حفظ شده است. عضویت نماینده در وضعیت «در انتظار دسترسی» ثبت می‌شود و تأیید آن جداگانه و با تأیید مستقل است.</p>
          </div> : <div className="subpanel" aria-label="انتخاب از اعضای گروه‌های متصل مشتری"><h4>انتخاب از اعضای گروه‌های متصل مشتری</h4><p className="help">گروه متصل فعالی برای این مشتری وجود ندارد؛ ابتدا گروه را متصل کنید یا شناسه را دستی وارد کنید.</p></div>}
          <div className="form-grid"><label>نام کامل<input name="fullName" value={repDraft.fullName} onChange={e=>setRepDraft(old=>({...old,fullName:e.target.value}))}/></label><label>موبایل<input name="mobile" dir="ltr" value={repDraft.mobile} onChange={e=>setRepDraft(old=>({...old,mobile:e.target.value}))}/></label><label>شناسه عددی تلگرام<input name="telegramUserId" dir="ltr" value={repDraft.telegramUserId} onChange={e=>setRepDraft(old=>({...old,telegramUserId:e.target.value}))}/></label></div><label>گروه‌های مجاز<select name="groups" multiple size="3">{(groups??[]).filter(g=>!g.revokedAt).map(g=><option key={g.chatId} value={g.chatId}>{g.title||g.chatId}</option>)}</select></label><button disabled={busy}>ثبت نماینده</button></form>{reps===null?<p className="empty">در حال خواندن…</p>:reps.length===0?<p className="empty">نماینده‌ای ثبت نشده است.</p>:<DataTable heads={['نام','موبایل','شناسه','وضعیت','گروه‌ها','عملیات']}>{reps.map(r=><tr key={r.id}><td>{r.fullName??'نیازمند تکمیل'}</td><td><bdi>{r.mobile??'—'}</bdi></td><td><bdi>{r.telegramUserId}</bdi></td><td>{({PENDING:'در انتظار دسترسی',GRANTED:'مجاز',REVOKED:'لغو شده'})[r.status]}</td><td><bdi>{r.groups.join('، ')}</bdi></td><td>{r.status!=='REVOKED'&&<button className={r.status==='PENDING'?'sm':'danger sm'} disabled={busy} onClick={()=>repAction(r,r.status==='PENDING')}>{r.status==='PENDING'?'تأیید دسترسی':'لغو دسترسی'}</button>}</td></tr>)}</DataTable>}</>}
        {tab>=6&&<PartnerDossier key={selected.id+':'+tab} path={path} section={dossierSections[tab-6]} headers={headers} request={request}/>}
        {tab===3&&<><label>تاریخ سررسید<PersianDateInput value={due} onChange={value=>{setDue(value);setBalances(null);}}/></label>{balances?<><p className="note">{balances.source} · {balances.status==='fresh'?'به‌روز':balances.status==='stale'?'کهنه':'داده در دسترس نیست'}</p><dl className="cm-profile">{Object.entries({cashIrr:'مانده نقدی کیمیا',reservedIrr:'رزرو ثبت‌شده',availableIrr:'مبلغ قابل تخصیص',receivableIrr:'طلب',payableIrr:'بدهی',pendingIrr:'سهم عادی در انتظار ثبت (داخلی)',verifiedIrr:'پرداخت ثبت‌شده (ناخالص)',correctedIrr:'اصلاح تأییدشده',extraIrr:'اضافه پرداخت'}).map(([key,title])=><div key={key}><dt>{title}</dt><dd>{balances[key]==null?'در دسترس نیست':<bdi>{balances[key]} IRR</bdi>}</dd></div>)}</dl><p>آخرین همگام‌سازی: {time(balances.asOf)}</p><small>{balances.localAmountsSource}</small></>:<p className="empty">در حال استعلام مانده…</p>}</>}
        {(tab===4||tab===5)&&<><div className={'cm-filters '+(tab===4?'cm-filters-4':'cm-filters-2')}><label>از تاریخ<PersianDateInput value={from} onChange={value=>{setFrom(value);setHistoryPage(1);}}/></label><label>تا تاریخ<PersianDateInput value={to} onChange={value=>{setTo(value);setHistoryPage(1);}}/></label>{tab===4&&<><label>نوع عملیات<select value={kind} onChange={e=>{setKind(e.target.value);setHistoryPage(1);}}><option value="">همه</option>{Object.entries({audit:'تغییر پرونده',group:'گروه تلگرام',representative:'نماینده',approval:'تأیید مستقل',message:'پیام و مدرک',receive:'درخواست دریافت',allocation:'رزرو تخصیص',instruction:'دستور پرداخت',review:'بررسی',payment:'تطبیق',timing:'پرونده زمانی',document:'سند',correction:'اصلاح',hold:'نیازمند بررسی وضعیت مشتری'}).map(([k,label])=><option key={k} value={k}>{label}</option>)}</select></label><label>وضعیت<input value={historyStatus} onChange={e=>{setHistoryStatus(e.target.value);setHistoryPage(1);}}/></label></>}</div>{history===null?<p className="empty">در حال خواندن…</p>:!history.items.length?<p className="empty">سابقه‌ای یافت نشد.</p>:<DataTable heads={['زمان','نوع','وضعیت','مرجع','جزئیات']}>{history.items.map((row,i)=><tr key={row.kind+':'+row.id+':'+i}><td>{time(row.at)}</td><td>{row.label}</td><td>{row.status??'—'}</td><td><bdi>{row.id}</bdi></td><td><details><summary>مشاهده سابقه</summary><dl className="cm-record">{Object.entries(row.detail??{}).map(([k,v])=><div key={k}><dt>{k}</dt><dd dir="auto">{formatDetailValue(v)}</dd></div>)}</dl><button onClick={()=>readSource(row)}>خواندن مجدد سابقه منبع</button></details></td></tr>)}</DataTable>}{history&&<div className="cm-actions"><button className="sm" disabled={historyPage<=1} onClick={()=>setHistoryPage(x=>x-1)}>قبلی</button><span>{history.total} سابقه</span><button className="sm" disabled={historyPage*history.pageSize>=history.total} onClick={()=>setHistoryPage(x=>x+1)}>بعدی</button></div>}</>}
      </>}
    </div>
  </section>;
}
