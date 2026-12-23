import React, {useEffect, useRef, useState} from 'react';
import { PersianDateInput } from './PersianDateInput.jsx';
import { toLatinDigits, toPersianDigits } from './persianDate.js';

const labels = {
  draft: 'پیش‌نویس', approved: 'تأیید شده', pending: 'در انتظار', confirmed: 'ابلاغ شده',
  cancelled: 'لغو شده', cancellationPending: 'در فرایند لغو', review: 'در صف بررسی',
  recorded: 'ثبت برای بررسی', verified: 'ثبت مالی تأیید شد', unverified: 'وصول بانکی تأیید نشده',
  reported_unpaid: 'عدم وصول گزارش شده', review_required: 'نیازمند بررسی',
  successful: 'موفق', corrected: 'اصلاح تأییدشده',
  dispute: 'اعتراض', correction_requested: 'درخواست اصلاح', collection_claim: 'ادعای وصول',
  receipt_acknowledged: 'تأیید دریافت رسید'
};
const label = value => labels[value] ?? value;
const numberText = value => toLatinDigits(value).trim();
const readFile = file => new Promise((resolve, reject) => {
  const reader = new FileReader();
  reader.onload = () => resolve(reader.result.split(',')[1]);
  reader.onerror = reject;
  reader.readAsDataURL(file);
});

export default function CustomerApp() {
  const [token, setToken] = useState('');
  const [home, setHome] = useState(null);
  const [detail, setDetail] = useState(null);
  const [instruction, setInstruction] = useState('');
  const [balance, setBalance] = useState(null);
  const [feedback, setFeedback] = useState('');
  const [busy, setBusy] = useState(false);
  const retries = useRef(new Map());
  const fileRetries = useRef(new WeakMap());
  const current = useRef(null);

  useEffect(() => () => current.current?.abort(), []);

  async function api(path, body, signal, credential = token) {
    const response = await fetch('/api/customer-app/' + path, {
      method: body === undefined ? 'GET' : 'POST',
      cache: 'no-store', signal,
      headers: {Authorization: 'Bearer ' + credential, ...(body === undefined ? {} : {'Content-Type': 'application/json'})},
      body: body === undefined ? undefined : JSON.stringify(body)
    });
    if (!response.ok) {
      const problem = await response.json().catch(() => null);
      throw new Error(problem?.error || (response.status === 401 ? 'دسترسی اپ آزمایشی فعال نیست یا کلید معتبر نیست.' :
        response.status === 404 ? 'دستور در دسترس نیست.' : 'عملیات انجام نشد.'));
    }
    return response.json();
  }

  async function run(action) {
    const abort = new AbortController();
    current.current?.abort();
    current.current = abort;
    setFeedback('');
    setBusy(true);
    try { await action(abort.signal); }
    catch (error) { if (!abort.signal.aborted) setFeedback(error.message || 'عملیات انجام نشد.'); }
    finally { if (current.current === abort) setBusy(false); }
  }

  function signOut() {
    current.current?.abort();
    retries.current.clear();
    fileRetries.current = new WeakMap();
    setToken(''); setHome(null); setDetail(null); setBalance(null); setInstruction(''); setFeedback(''); setBusy(false);
  }

  async function command(path, body, signal) {
    const fingerprint = JSON.stringify([path, body]);
    const key = retries.current.get(fingerprint) ?? crypto.randomUUID();
    retries.current.set(fingerprint, key);
    const result = await api(path, {...body, key}, signal);
    retries.current.delete(fingerprint);
    return result;
  }

  function createRequest(event) {
    event.preventDefault();
    const form = event.currentTarget;
    const values = new FormData(form);
    const body = Object.fromEntries([...values].filter(([, value]) => value !== ''));
    body.split = values.has('split');
    if (body.count) body.count = Number(numberText(body.count));
    if (body.minimum) body.minimum = numberText(body.minimum);
    if (body.maximum) body.maximum = numberText(body.maximum);
    if (!body.due) { setFeedback('سررسید درخواست معتبر نیست.'); return; }
    void run(async signal => {
      await command('requests', body, signal);
      setHome(await api('me', undefined, signal));
      form.reset();
      setFeedback('درخواست برای بررسی ثبت شد.');
    });
  }

  function upload(event) {
    event.preventDefault();
    const form = event.currentTarget;
    const files = [...form.elements.files.files];
    void run(async signal => {
      for (const file of files) {
        if (file.size > 8 * 1024 * 1024) throw new Error('هر فایل باید حداکثر ۸ مگابایت باشد.');
        const key = fileRetries.current.get(file) ?? crypto.randomUUID();
        fileRetries.current.set(file, key);
        const contentBase64 = await readFile(file);
        await api('orders/' + detail.order.id + '/receipts', {key, mime: file.type, contentBase64}, signal);
      }
      setDetail(await api('orders/' + detail.order.id, undefined, signal));
      form.reset();
      setFeedback('پیوست‌ها برای بررسی ثبت شدند.');
    });
  }

  function action(event) {
    event.preventDefault();
    const form = event.currentTarget;
    const body = Object.fromEntries(new FormData(form));
    void run(async signal => {
      await command('orders/' + detail.order.id + '/actions', body, signal);
      setDetail(await api('orders/' + detail.order.id, undefined, signal));
      form.reset();
      setFeedback('اظهار شما برای بررسی ثبت شد.');
    });
  }

  return <main className="customer-app" dir="rtl">
    <header>
      <h1>اپ مشتری آزمایشی</h1>
      {home && <><span>کد کیمیا <bdi>{home.customer}</bdi></span><button type="button" onClick={signOut}>خروج</button></>}
    </header>
    {feedback && <p role="status">{feedback}</p>}
    {!home ? <form onSubmit={event => {
      event.preventDefault();
      const credential = new FormData(event.currentTarget).get('credential').trim();
      void run(async signal => {
        const profile = await api('me', undefined, signal, credential);
        setToken(credential);
        setHome(profile);
      });
    }}>
      <label>کلید اپ آزمایشی<input type="password" name="credential" required autoComplete="off" /></label>
      <button disabled={busy}>ورود</button>
    </form> : <>
      <section>
        <h2>تعهدات من</h2>
        <button disabled={busy} onClick={() => run(async signal => setHome(await api('assistant?topic=obligations', undefined, signal)))}>
          راهنما و تازه‌سازی تعهدات
        </button>
        {!home.orders.length && <p>تعهدی ثبت نشده است.</p>}
        <ul>{home.orders.map(order => <li key={order.id}>
          <button disabled={busy} onClick={() => run(async signal => {
            setInstruction('');
            setDetail(await api('assistant?topic=status&id=' + order.id, undefined, signal));
          })}><bdi>{order.instructionId}</bdi> · {label(order.status)} · مانده <bdi>{order.remainingIrr}</bdi> ریال</button>
        </li>)}</ul>
        {detail && <article>
          <h3><bdi>{detail.order.instructionId}</bdi></h3>
          <p>وضعیت {label(detail.order.status)} · سهم باقی‌مانده <bdi>{detail.order.remainingIrr}</bdi> ریال</p>
          {detail.order.canCopy && <button disabled={busy} onClick={() => run(async signal => {
            const result = await api('orders/' + detail.order.id + '/instruction', undefined, signal);
            setInstruction(result.text);
            try { await navigator.clipboard.writeText(result.text); setFeedback('دستور کپی شد.'); }
            catch { setFeedback('متن دستور برای کپی آماده است.'); }
          })}>کپی دستور</button>}
          {instruction && <textarea aria-label="متن دستور" value={instruction} readOnly />}
          {detail.order.canUpload && <form onSubmit={upload}>
            <label>فیش‌ها<input name="files" type="file" multiple required accept="image/jpeg,image/png,image/webp,application/pdf" /></label>
            <button disabled={busy}>ثبت فیش‌ها</button>
          </form>}
          <ul>{detail.uploads.map(upload => <li key={upload.id}>پیوست <bdi>{upload.id}</bdi> · {label(upload.status)}</li>)}</ul>
          {detail.payments.map(payment => <div key={payment.id}>
            <p>{label(payment.status)} · {label(payment.collection)} {payment.correction && <>· اصلاح {label(payment.correction)}</>}</p>
            {payment.summary && <dl className="customer-summary">
              <dt>دستور</dt><dd><bdi>{payment.summary.instructionId}</bdi></dd>
              <dt>مبلغ</dt><dd>{payment.summary.amount}</dd>
              <dt>زمان بانک</dt><dd>{toPersianDigits(payment.summary.bankTime)}</dd>
              <dt>وضعیت</dt><dd>{payment.summary.status}</dd>
              <dt>بانک</dt><dd>{payment.summary.bank}</dd>
              <dt>پیگیری</dt><dd>{payment.summary.tracking}</dd>
            </dl>}
          </div>)}
          {!!detail.exceptions.length && <ul aria-label="استثناهای دستور">{detail.exceptions.map((item, index) =>
            <li key={index}>{label(item.reason)} · {label(item.status)}</li>)}</ul>}
          <form onSubmit={action}>
            <label>اقدام<select name="kind">
              <option value="dispute">{label('dispute')}</option>
              <option value="correction_requested">{label('correction_requested')}</option>
              {detail.order.role === 'receiver' && <>
                <option value="collection_claim">{label('collection_claim')}</option>
                <option value="receipt_acknowledged">{label('receipt_acknowledged')}</option>
              </>}
            </select></label>
            <label>شرح<input name="note" maxLength={512} /></label>
            <button disabled={busy}>ثبت برای بررسی</button>
          </form>
          <ul>{detail.submissions.map(item => <li key={item.id}>{label(item.kind)} · {label(item.status)}</li>)}</ul>
        </article>}
      </section>
      <section>
        <h2>ماندهٔ من</h2>
        <form onSubmit={event => {
          event.preventDefault();
          const due = new FormData(event.currentTarget).get('due');
          if (!due) { setFeedback('تاریخ سررسید معتبر نیست.'); return; }
          void run(async signal => setBalance(await api('balance?due=' + encodeURIComponent(due), undefined, signal)));
        }}>
          <label>تاریخ سررسید<PersianDateInput name="due" required/></label>
          <button disabled={busy}>مشاهده مانده</button>
        </form>
        {balance && <p>{balance.source} · ماندهٔ نقدی <bdi>{balance.cashIrr ?? 'نامشخص'}</bdi> ریال ·
          قابل تخصیص <bdi>{balance.availableIrr ?? 'نامشخص'}</bdi> ریال · رزرو <bdi>{balance.reservedIrr}</bdi> ریال</p>}
      </section>
      <section>
        <h2>درخواست دریافت</h2>
        <ul>{home.requests.map(request => <li key={request.id}><bdi>{request.id}</bdi> · <bdi>{request.amountIrr}</bdi> ریال · {label(request.status)}</li>)}</ul>
        <form onSubmit={createRequest}>
          <label>نوع حساب<select name="kind"><option value="iban">شبا</option><option value="card">کارت</option></select></label>
          <label>شناسه حساب<input name="identifier" dir="ltr" maxLength={128} required /></label>
          <label>صاحب حساب<input name="actualOwner" maxLength={250} required /></label>
          <label>بانک<input name="bank" maxLength={250} /></label>
          <label>مبلغ<input inputMode="numeric" name="amount" required /></label>
          <label>واحد<select name="unit"><option value="irr">ریال</option><option value="toman">تومان</option></select></label>
          <label>سررسید درخواست<PersianDateInput name="due" required/></label>
          <label><input type="checkbox" name="split" /> امکان چند پرداخت</label>
          <label>کمترین مبلغ<input name="minimum" inputMode="numeric" /></label>
          <label>بیشترین مبلغ<input name="maximum" inputMode="numeric" /></label>
          <label>تعداد پرداخت<input name="count" type="number" min="1" /></label>
          <label>روش پرداخت<input name="method" /></label>
          <button disabled={busy}>ثبت پیش‌نویس</button>
        </form>
      </section>
    </>}
  </main>;
}
