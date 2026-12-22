import React, {useEffect, useRef, useState} from 'react';
import {formatPersianDate, formatPersianDateTime, parseDateInput, parseDateTimeInput} from './persianDate.js';

function usePersianInput({value, defaultValue, onChange, format, parse}) {
  const controlled = value !== undefined;
  const display = iso => (iso ? format(iso) : '');
  const [text, setText] = useState(() => display(controlled ? value : defaultValue));
  const lastEmitted = useRef(controlled ? value || '' : null);

  useEffect(() => {
    if (!controlled) return;
    const next = value || '';
    if (next === lastEmitted.current) return;
    lastEmitted.current = next;
    setText(display(next));
  }, [controlled, value]);

  const emit = nextText => {
    setText(nextText);
    const parsed = parse(nextText) || '';
    lastEmitted.current = parsed;
    onChange?.(parsed);
  };
  const blur = () => {
    const parsed = parse(text);
    if (parsed) setText(display(parsed));
  };
  return {text, iso: parse(text) || '', emit, blur};
}

// Visible Persian (Jalali) date text input; when `name` is given, a hidden input with that
// name carries the Gregorian ISO `YYYY-MM-DD` value used by forms and API payloads.
export function PersianDateInput({name, value, defaultValue = '', onChange, required = false, placeholder = '۱۴۰۴/۱۰/۲۵', id, disabled = false, ariaLabel}) {
  const {text, iso, emit, blur} = usePersianInput({
    value, defaultValue, onChange, format: iso => formatPersianDate(iso, ''), parse: parseDateInput
  });
  return <>
    <input id={id} type="text" value={text} dir="ltr" inputMode="numeric" autoComplete="off"
      placeholder={placeholder} required={required} disabled={disabled} aria-label={ariaLabel}
      onChange={event => emit(event.target.value)} onBlur={blur}/>
    {name && <input type="hidden" name={name} value={iso}/>}
  </>;
}

// Same for `datetime-local` fields; the hidden value is Gregorian `YYYY-MM-DDTHH:mm`.
export function PersianDateTimeInput({name, value, defaultValue = '', onChange, required = false, placeholder = '۱۴۰۴/۱۰/۲۵ ۱۸:۰۰', id, disabled = false, ariaLabel}) {
  const {text, iso, emit, blur} = usePersianInput({
    value, defaultValue, onChange, format: iso => formatPersianDateTime(iso, ''), parse: parseDateTimeInput
  });
  return <>
    <input id={id} type="text" value={text} dir="ltr" inputMode="numeric" autoComplete="off"
      placeholder={placeholder} required={required} disabled={disabled} aria-label={ariaLabel}
      onChange={event => emit(event.target.value)} onBlur={blur}/>
    {name && <input type="hidden" name={name} value={iso}/>}
  </>;
}
