import React, {useEffect, useState} from 'react';
import { PersianDateInput } from './PersianDateInput.jsx';
import { formatPersianDateTime } from './persianDate.js';

const kinds = {
  instruction: 'دستور پرداخت', payment: 'پرداخت ناخالص', ordinary: 'سهم عادی', surplus: 'سهم مازاد',
  posting: 'ثبت جفت سند', historical_posting: 'سند تاریخی', receipt: 'مدرک دریافتی',
  non_payment: 'گزارش عدم واریز', correction: 'اصلاح مالی', invalidation: 'ابطال تطبیق',
  timing: 'پروندهٔ زمانی', summary: 'تحویل خلاصه',
};
const states = {
  verified: 'تأییدشده', unknown: 'نامعلوم', unrecorded: 'ثبت نشده', reported_unpaid: 'عدم واریز گزارش شده',
  corrected: 'اصلاح تأییدشده', approved: 'تأییدشده', sent: 'ارسال شده', held: 'متوقف',
  invalidated: 'ابطال شده', stored: 'اصل مدرک محفوظ است', pending_credited: 'محسوب‌شده در انتظار وصول بانکی',
  successful: 'موفق', pending: 'در انتظار', cancelled: 'لغو شده', historical: 'تاریخی',
};
const localTime = value => value ? new Date(value).toLocaleString('fa-IR', {timeZone: 'Asia/Tehran'}) : 'ثبت نشده';

function Amount({row}) {
  if (row.amountIrr == null) return states[row.amountState] ?? 'ثبت نشده';
  const irr = BigInt(row.amountIrr);
  const formatter = new Intl.NumberFormat('fa-IR');
  const magnitude = irr < 0n ? -irr : irr;
  const fraction = magnitude % 10n;
  const toman = (irr < 0n ? '−' : '') + formatter.format(magnitude / 10n) +
    (fraction === 0n ? '' : '٫' + formatter.format(fraction));
  return <><bdi>{toman} تومان</bdi><small><bdi>{row.amountIrr} ریال</bdi></small></>;
}

async function save(response, name) {
  const blobUrl = URL.createObjectURL(await response.blob());
  const anchor = document.createElement('a');
  anchor.href = blobUrl;
  anchor.download = response.headers.get('Content-Disposition')?.match(/filename="?([^";]+)/)?.[1] ?? name;
  anchor.click();
  setTimeout(() => URL.revokeObjectURL(blobUrl), 1000);
}

export default function PartnerDossier({path, section, headers, request}) {
  const [channel, setChannel] = useState(''), [status, setStatus] = useState('');
  const [from, setFrom] = useState(''), [to, setTo] = useState(''), [page, setPage] = useState(1);
  const [data, setData] = useState(null), [linked, setLinked] = useState(null);
  const [error, setError] = useState(''), [busy, setBusy] = useState(false), [refresh, setRefresh] = useState(0);
  const query = new URLSearchParams({section, page, pageSize: 20});
  for (const [key, value] of Object.entries({channel, status, from, to})) if (value) query.set(key, value);
  const url = path + '/dossier';
  const listUrl = '/api/' + url + '?' + query;
  useEffect(() => {
    const controller = new AbortController();
    setData(null);
    setLinked(null);
    setError('');
    fetch(listUrl, {headers, cache: 'no-store', signal: controller.signal}).then(async response => {
      if (!response.ok) throw new Error('خواندن پرونده با این فیلترها ممکن نیست.');
      const result = await response.json();
      if (!controller.signal.aborted) setData(result);
    }).catch(problem => { if (!controller.signal.aborted) setError(problem.message); });
    return () => controller.abort();
  }, [listUrl, headers.Authorization, refresh]);

  const change = setter => event => { setter(event.target.value); setPage(1); };
  const act = async work => {
    setBusy(true);
    setError('');
    try { await work(); }
    catch (problem) { setError(problem.message); }
    finally { setBusy(false); }
  };
  const drill = (kind, id, revision) => act(async () => {
    const params = new URLSearchParams({section: kind, recordId: id});
    if (channel) params.set('channel', channel);
    const response = await fetch('/api/' + url + '?' + params, {headers, cache: 'no-store'});
    const details = response.ok ? (await response.json()).items[0] : null;
    if (!details || revision != null && details.evidenceRevision !== revision) throw new Error('نسخهٔ سابقهٔ مرتبط در دسترس نیست.');
    setLinked(details);
  });
  const downloadEvidence = row => act(async () => {
    const response = await request(row.evidenceUrl.slice('/api/'.length), undefined, headers);
    if (!response.ok) throw new Error('مدرک در دسترس نیست. پرونده را تازه کنید یا دسترسی را بررسی کنید.');
    await save(response, 'receipt-' + row.id);
  });
  const exportRows = format => act(async () => {
    const params = new URLSearchParams(query);
    params.delete('page');
    params.delete('pageSize');
    params.set('format', format);
    const response = await fetch('/api/' + url + '/export?' + params, {headers, cache: 'no-store'});
    if (!response.ok) throw new Error((await response.json().catch(() => ({}))).error ?? 'خروجی در دسترس نیست.');
    await save(response, 'partner-dossier.' + format);
  });
  const evidenceButton = row => row.evidenceUrl && <button className="sm" disabled={busy} onClick={() => downloadEvidence(row)}>دریافت اصل مدرک</button>;
  return <section>
    <div className="cm-filters cm-filters-4">
      <label>شناسهٔ کانال<input dir="ltr" value={channel} onChange={change(setChannel)}/></label>
      <label>وضعیت سابقه<select value={status} onChange={change(setStatus)}><option value="">همه</option>
        {Object.entries(states).map(([key, title]) => <option key={key} value={key}>{title}</option>)}
      </select></label>
      <label>از تاریخ<PersianDateInput value={from} onChange={value => { setFrom(value); setPage(1); }}/></label>
      <label>تا تاریخ<PersianDateInput value={to} onChange={value => { setTo(value); setPage(1); }}/></label>
    </div>
    {error && <p role="alert">{error}</p>}
    <div className="cm-actions">
      <button onClick={() => setRefresh(value => value + 1)}>تازه‌سازی پرونده</button>
      {data?.exportsEnabled && ['xlsx', 'csv', 'json'].map(format =>
        <button key={format} disabled={busy} onClick={() => exportRows(format)}>خروجی {format.toUpperCase()}</button>)}
    </div>
    {linked && <section aria-label="سابقهٔ مرتبط">
      <h3>{kinds[linked.kind]} · <bdi>{linked.id}</bdi></h3>
      <p>{states[linked.status] ?? linked.status} · {localTime(linked.at)}</p>
      {linked.followUp && <p>نیازمند پیگیری</p>}
      {evidenceButton(linked)}
      <button onClick={() => setLinked(null)}>بستن سابقهٔ مرتبط</button>
    </section>}
    {!data && !error && <p>در حال خواندن…</p>}
    {data && (data.items.length === 0 ? <p>سابقه‌ای یافت نشد.</p> :
      <div className="table"><table>
        <thead><tr>{['زمان ثبت', 'سابقه', 'وضعیت', 'مبلغ', 'مراجع و پیوندها'].map(title => <th key={title}>{title}</th>)}</tr></thead>
        <tbody>{data.items.map(row => <tr key={row.kind + ':' + row.id}>
          <td>{localTime(row.at)}</td><td>{kinds[row.kind] ?? row.kind} <bdi>{row.id}</bdi></td>
          <td>{states[row.status] ?? row.status}
            {row.bankStatus && <small>{states[row.bankStatus] ?? row.bankStatus}</small>}
            {row.collectionStatus && <small>وصول بانکی · {states[row.collectionStatus] ?? row.collectionStatus}</small>}
            {row.followUp && <small>نیازمند پیگیری</small>}
          </td>
          <td><Amount row={row}/></td>
          <td>
            {row.tracking && <div>{row.bank} · {row.trackingLabel} <bdi>{row.tracking}</bdi> · <bdi>{formatPersianDateTime(row.bankTime)}</bdi></div>}
            {[row.parentId, row.refA, row.refB].filter(Boolean).map((reference, i) => <div key={i}><bdi>{reference}</bdi></div>)}
            {row.evidenceId && <button className="sm" disabled={busy} onClick={() => drill('receipts', row.evidenceId, row.evidenceRevision)}>مدرک پرداخت</button>}
            {row.deliveryId && <button className="sm" disabled={busy} onClick={() => drill('delivery', row.deliveryId)}>سابقهٔ تحویل</button>}
            {evidenceButton(row)}
          </td>
        </tr>)}</tbody>
      </table></div>)}
    {data && <div className="cm-actions">
      <button className="sm" disabled={page <= 1} onClick={() => setPage(page - 1)}>قبلی</button>
      <span>{data.total} سابقه</span>
      <button className="sm" disabled={page * data.pageSize >= data.total} onClick={() => setPage(page + 1)}>بعدی</button>
    </div>}
  </section>;
}
