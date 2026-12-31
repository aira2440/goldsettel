import React, { useEffect, useRef, useState } from 'react';

// D09U (Q-17 S-12, Q-14 approved 2026-12-25): queue inactivity warning settings/audit UI.
// Manager/Owner configure a positive minute threshold or disable it through the D09B
// GET/POST preview/confirm contract (preview, independent Telegram approval, version).
// No authority-ceiling, monetary limit or value-based second-approval inputs exist here;
// existing role permissions and independent approvals stay unchanged. Warnings are
// advisory: ownership is never changed by this screen.

const fa = new Intl.NumberFormat('fa-IR');
const time = value => value ? new Date(value).toLocaleString('fa-IR', { timeZone: 'Asia/Tehran' }) : '—';
const normalizeDigits = value => String(value ?? '').replace(/[۰-۹٠-٩]/g, character => String(character.charCodeAt(0) % 16));
const VALIDATION_MESSAGE = 'مدت هشدار باید عددی مثبت باشد.';
const CONFLICT_MESSAGE = 'تنظیمات هشدار صف تغییر کرده است؛ اطلاعات را تازه کنید.';
const SUCCESS_MESSAGE = 'مدت هشدار عدم فعالیت صف ثبت شد.';
const APPROVAL_SUBJECT = 'مدت هشدار عدم فعالیت صف';

async function copyText(text) {
  try { await navigator.clipboard.writeText(text); return true; } catch {}
  try {
    const area = document.createElement('textarea');
    area.value = text; area.style.position = 'fixed'; area.style.opacity = '0';
    document.body.appendChild(area); area.select();
    const copied = document.execCommand('copy');
    area.remove();
    return copied;
  } catch { return false; }
}

function parseMinutes(text) {
  const raw = normalizeDigits(text).trim().replace(/[,٬\s]/g, '');
  if (!/^\d+$/.test(raw)) return null;
  const value = Number(raw);
  return Number.isSafeInteger(value) && value > 0 ? value : null;
}

const minutesText = value => value == null ? 'غیرفعال' : fa.format(value) + ' دقیقه';

export default function QueueWarningPanel({ headers }) {
  const [data, setData] = useState(null);
  const [loadError, setLoadError] = useState('');
  const [permissionDenied, setPermissionDenied] = useState(false);
  const [minutes, setMinutes] = useState('');
  const [disable, setDisable] = useState(false);
  const [validationError, setValidationError] = useState('');
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const [busy, setBusy] = useState(false);
  const [preview, setPreview] = useState(null);
  const [approval, setApproval] = useState(null);
  const approvalWait = useRef(null);
  const initialized = useRef(false);

  useEffect(() => () => { approvalWait.current?.(false); approvalWait.current = null; }, []);

  async function queueRequest(path, method = 'GET', body) {
    // Capture the serialized payload once so approval retries always submit identical content.
    const raw = body === undefined ? undefined : JSON.stringify(body);
    const send = approvalId => fetch('/api/' + path, {
      method, cache: 'no-store',
      headers: { ...headers, ...(raw !== undefined ? {'Content-Type': 'application/json'} : {}),
        ...(approvalId ? {'X-GoldSettle-Approval': approvalId} : {}) },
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
            setApproval({...prompt, subject: APPROVAL_SUBJECT, hint});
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

  async function load() {
    setLoadError('');
    try {
      const response = await fetch('/api/review/queue/settings', {headers, cache:'no-store'});
      const result = await response.json().catch(() => ({}));
      if (response.status === 403) {
        setPermissionDenied(true);
        setData(null);
        return;
      }
      if (!response.ok) throw new Error(result.error || 'خواندن تنظیمات هشدار صف ممکن نیست.');
      setPermissionDenied(false);
      setData(result);
      if (!initialized.current) {
        initialized.current = true;
        setMinutes(result.warningMinutes == null ? '' : String(result.warningMinutes));
        setDisable(result.warningMinutes == null && result.version > 0);
      }
    } catch (problem) { setLoadError(problem.message); }
  }

  useEffect(() => {
    void load();
  }, [headers?.Authorization]);

  const refresh = () => { setError(''); void load(); };
  const onMinutesChange = event => { setMinutes(event.target.value); setPreview(null); setValidationError(''); };
  const onDisableChange = event => { setDisable(event.target.checked); setPreview(null); setValidationError(''); };

  async function submitPreview() {
    if (!data || busy) return;
    setValidationError('');
    setError('');
    setNotice('');
    let warningMinutes = null;
    if (!disable) {
      warningMinutes = parseMinutes(minutes);
      if (warningMinutes === null) { setValidationError(VALIDATION_MESSAGE); return; }
    }
    setBusy(true);
    setPreview(null);
    try {
      const result = await queueRequest('review/queue/settings/preview', 'POST', {
        warningMinutes, expectedVersion: data.version
      });
      if (result.ok) { setPreview(result.body); return; }
      if (result.status === 409) { setError(CONFLICT_MESSAGE); return; }
      if (result.status === 400) { setValidationError(VALIDATION_MESSAGE); return; }
      throw new Error(result.body?.error || 'پیش‌نمایش تغییر انجام نشد.');
    } catch (problem) { setError(problem.message); }
    finally { setBusy(false); }
  }

  async function submitConfirm() {
    if (!preview || busy) return;
    setBusy(true);
    setError('');
    setNotice('');
    try {
      const result = await queueRequest('review/queue/settings/confirm', 'POST', {preview: preview.preview});
      if (result.ok) {
        const saved = result.body;
        setPreview(null);
        setValidationError('');
        setNotice(SUCCESS_MESSAGE);
        setMinutes(saved.warningMinutes == null ? '' : String(saved.warningMinutes));
        setDisable(saved.warningMinutes == null);
        setData(previous => previous ? {...previous, warningMinutes: saved.warningMinutes, version: saved.version,
          updatedBy: saved.updatedBy, updatedAt: saved.updatedAt} : previous);
        await load();
        return;
      }
      if (result.status === 409) { setPreview(null); setError(CONFLICT_MESSAGE); return; }
      if (result.status === 400) { setPreview(null); setValidationError(VALIDATION_MESSAGE); return; }
      throw new Error(result.body?.error || 'ثبت مدت هشدار انجام نشد.');
    } catch (problem) { setError(problem.message); }
    finally { setBusy(false); }
  }

  const history = data?.history ?? [];
  const warnings = data?.warnings ?? [];
  return <section className="queue-warning-screen" aria-label="هشدار صف">
    <div className="page-head">
      <div>
        <div className="eyebrow">مدیریت و پایش</div>
        <h1>هشدار صف</h1>
        <p className="lede">مدیر مدت هشدار عدم فعالیت صف را تنظیم می‌کند؛ هشدار فقط اطلاع‌رسانی و سابقه است و مالکیت پرونده را تغییر نمی‌دهد. اختیارات نقش‌ها و تأیید مستقل موجود بدون تغییر می‌مانند و هیچ تأیید دومی بر اساس مبلغ افزوده نمی‌شود.</p>
      </div>
    </div>
    <p className="note">تنظیم مدت هشدار عدم فعالیت صف فقط با پیش‌نمایش، تأیید مستقل و نسخه‌بندی انجام می‌شود؛ مقدار پیش‌فرضی اختراع نمی‌شود و غیرفعال‌سازی نیز ممکن است.</p>
    <section className="panel" aria-label="هشدار عدم فعالیت صف">
      <div className="panel-head">
        <div>
          <h2>هشدار عدم فعالیت صف</h2>
          <p>مقدار مثبت به دقیقه یا غیرفعال؛ مقدار پیش‌فرض اختراع نمی‌شود.</p>
        </div>
        <div className="actions-row">
          {data && (data.warningMinutes == null
            ? <span className="tag amber">پیکربندی‌نشده</span>
            : <span className="tag green">{minutesText(data.warningMinutes)}</span>)}
          <button type="button" className="sm" onClick={refresh} disabled={busy}>تازه‌سازی</button>
        </div>
      </div>
      <div className="padded">
        {permissionDenied && <div className="empty-state"><strong>دسترسی به تنظیمات هشدار صف مجاز نیست</strong><p>این بخش فقط برای مالک و مدیر با دامنهٔ مجاز در دسترس است.</p></div>}
        {!permissionDenied && data === null && !loadError && <p role="status" aria-busy="true">در حال خواندن تنظیمات هشدار صف…</p>}
        {!permissionDenied && loadError && <p className="error" role="alert">{loadError}</p>}
        {!permissionDenied && data && <>
          <p>نسخهٔ فعلی {fa.format(data.version)} · آخرین ثبت {time(data.updatedAt)} · ثبت‌کننده <bdi>{data.updatedBy || '—'}</bdi></p>
          {data.warningMinutes == null && <div className="empty-state"><strong>مدت هشدار تنظیم نشده است</strong><p>مقدار مثبت به دقیقه وارد کنید یا هشدار را غیرفعال کنید.</p></div>}
          <form noValidate onSubmit={event => { event.preventDefault(); void submitPreview(); }}>
            <div className="form-grid two-col">
              <div className="field">
                <label>مدت هشدار (دقیقه)
                  <input name="warningMinutes" inputMode="numeric" autoComplete="off" value={minutes} disabled={disable}
                    onChange={onMinutesChange} aria-invalid={validationError ? 'true' : undefined}
                    aria-describedby={validationError ? 'queue-warning-validation' : 'queue-warning-help'}/>
                </label>
                <span className="help" id="queue-warning-help">مقدار مثبت به دقیقه یا غیرفعال؛ مقدار پیش‌فرضی اختراع نمی‌شود.</span>
              </div>
              <label className="check"><input type="checkbox" name="disableWarning" checked={disable} onChange={onDisableChange}/> غیرفعال کردن هشدار</label>
            </div>
            {validationError && <span className="field-error" role="alert" id="queue-warning-validation">{validationError}</span>}
            <div className="form-actions">
              <button type="button" onClick={submitPreview} disabled={busy}>پیش‌نمایش تغییر</button>
              <button type="button" className="primary" onClick={submitConfirm} disabled={busy || !preview}>ثبت با تأیید مستقل</button>
            </div>
          </form>
          {preview && <section className="note" aria-label="پیش‌نمایش تغییر هشدار صف">
            <h3>پیش‌نمایش تغییر</h3>
            <p>مقدار جدید: {minutesText(preview.warningMinutes)}</p>
            <p>نسخهٔ پایه {fa.format(preview.baseVersion)} · نسخهٔ فعلی {fa.format(preview.current?.version ?? 0)} · اعتبار پیش‌نمایش تا {time(preview.confirmBefore)}</p>
            <p>تغییر فقط پس از تأیید مستقل و ثبت اعمال می‌شود.</p>
          </section>}
          {error && <p className="error" role="alert">{error}</p>}
          {notice && <p className="note" role="status">{notice}</p>}
          <h3>سابقهٔ تنظیمات</h3>
          {history.length === 0
            ? <p className="empty">سابقه‌ای ثبت نشده است.</p>
            : <div className="table"><table className="r-table">
              <thead><tr><th>نسخه</th><th>مدت هشدار</th><th>ثبت‌کننده</th><th>زمان ثبت</th></tr></thead>
              <tbody>{[...history].reverse().map(item => <tr key={item.version}>
                <td data-l="نسخه">{fa.format(item.version)}</td>
                <td data-l="مدت هشدار">{minutesText(item.warningMinutes)}</td>
                <td data-l="ثبت‌کننده"><bdi>{item.updatedBy || '—'}</bdi></td>
                <td data-l="زمان ثبت">{time(item.updatedAt)}</td>
              </tr>)}</tbody>
            </table></div>}
        </>}
      </div>
    </section>
    <section className="panel" aria-label="هشدارهای صف">
      <div className="panel-head"><div><h2>هشدارهای صف</h2><p>هشدار عدم فعالیت فقط اطلاع‌رسانی و سابقه است؛ مالکیت پرونده را تغییر نمی‌دهد و آزادسازی یا انتقال خودکار انجام نمی‌شود.</p></div></div>
      <div className="padded">
        {!permissionDenied && data === null && !loadError && <p role="status" aria-busy="true">در حال خواندن هشدارهای صف…</p>}
        {!permissionDenied && data && (warnings.length === 0
          ? <div className="empty-state"><strong>هشداری ثبت نشده است</strong><p>هنگامی که موردی در صف از آستانهٔ تعیین‌شده فراتر رود، هشدار و ارجاع آن اینجا نمایش داده می‌شود.</p></div>
          : <div className="table"><table className="r-table">
            <thead><tr><th>مورد</th><th>مسئول</th><th>زمان شروع/آخرین فعالیت</th><th>مدت بی‌فعالیتی</th><th>وضعیت هشدار</th><th>مسئول ارجاع</th></tr></thead>
            <tbody>{warnings.map(item => <tr key={item.key}>
              <td data-l="مورد"><bdi>فیش {fa.format(item.messageId)}</bdi> · <bdi>{item.slipId}</bdi> · مشتری <bdi>{item.customer}</bdi></td>
              <td data-l="مسئول"><bdi>{item.owner}</bdi></td>
              <td data-l="زمان شروع/آخرین فعالیت">شروع {time(item.claimedAt)} · آخرین فعالیت {time(item.lastActivityAt)}</td>
              <td data-l="مدت بی‌فعالیتی">{fa.format(item.ageMinutes)} دقیقه</td>
              <td data-l="وضعیت هشدار"><span className="tag amber">هشدار مهلت</span><small>فراتر از آستانه — نیازمند بررسی · آستانه {fa.format(item.thresholdMinutes)} دقیقه</small></td>
              <td data-l="مسئول ارجاع"><bdi>{item.escalatedTo ?? '—'}</bdi></td>
            </tr>)}</tbody>
          </table></div>)}
      </div>
    </section>
    {approval && <div className="cm-approval-backdrop"><section className="panel cm-approval" role="dialog" aria-modal="true" aria-label="تأیید مستقل عملیات">
      <h3>تأیید مستقل عملیات</h3>
      <p><strong>{approval.action}</strong> · {approval.subject}</p>
      <p>اعتبار تا {time(approval.expires)}</p>
      <p>فقط اگر این عملیات را خودتان آغاز کرده‌اید، فرمان زیر را در گفت‌وگوی خصوصی ربات با همان حساب بفرستید. آن را در گروه یا برای فرد دیگری نفرستید.</p>
      <code dir="ltr">{approval.command}</code>
      <button type="button" onClick={() => void copyText(approval.command)}>کپی فرمان تأیید</button>
      {approval.hint && <p role="alert" className="error">{approval.hint}</p>}
      <div className="cm-actions">
        <button type="button" className="primary" onClick={() => { const cb = approvalWait.current; approvalWait.current = null; setApproval(null); cb?.(true); }}>تأیید کردم؛ ادامه عملیات</button>
        <button type="button" onClick={() => { const cb = approvalWait.current; approvalWait.current = null; setApproval(null); cb?.(false); }}>انصراف</button>
      </div>
    </section></div>}
  </section>;
}
