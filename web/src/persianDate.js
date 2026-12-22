// Persian (Jalali) date display/input helpers for the web panel.
// API payloads, filters and stored values stay Gregorian ISO (`YYYY-MM-DD` / ISO datetime);
// only what the operator sees or types is Persian calendar with Persian digits.
const PERSIAN_DIGITS = '۰۱۲۳۴۵۶۷۸۹';
const ARABIC_DIGITS = '٠١٢٣٤٥٦٧٨٩';

export function toPersianDigits(value) {
  return String(value ?? '').replace(/[0-9]/g, digit => PERSIAN_DIGITS[Number(digit)]);
}

export function toLatinDigits(value) {
  return String(value ?? '')
    .replace(/[۰-۹]/g, character => String(PERSIAN_DIGITS.indexOf(character)))
    .replace(/[٠-٩]/g, character => String(ARABIC_DIGITS.indexOf(character)));
}

const pad2 = number => String(number).padStart(2, '0');

// Standard Jalali <-> Gregorian conversion (jdf.js algorithm), valid for 1600-2221 Gregorian.
export function gregorianToJalali(gy, gm, gd) {
  const gDaysInMonth = [0, 31, 59, 90, 120, 151, 181, 212, 243, 273, 304, 334];
  let jy = gy <= 1600 ? 0 : 979;
  gy -= gy <= 1600 ? 621 : 1600;
  const gy2 = gm > 2 ? gy + 1 : gy;
  let days = 365 * gy + Math.floor((gy2 + 3) / 4) - Math.floor((gy2 + 99) / 100) +
    Math.floor((gy2 + 399) / 400) - 80 + gd + gDaysInMonth[gm - 1];
  jy += 33 * Math.floor(days / 12053);
  days %= 12053;
  jy += 4 * Math.floor(days / 1461);
  days %= 1461;
  if (days > 365) {
    jy += Math.floor((days - 1) / 365);
    days = (days - 1) % 365;
  }
  const jm = days < 186 ? 1 + Math.floor(days / 31) : 7 + Math.floor((days - 186) / 30);
  const jd = 1 + (days < 186 ? days % 31 : (days - 186) % 30);
  return [jy, jm, jd];
}

export function jalaliToGregorian(jy, jm, jd) {
  let gy = jy <= 979 ? 621 : 1600;
  jy -= jy <= 979 ? 0 : 979;
  let days = 365 * jy + Math.floor(jy / 33) * 8 + Math.floor(((jy % 33) + 3) / 4) + 78 + jd +
    (jm < 7 ? (jm - 1) * 31 : (jm - 7) * 30 + 186);
  gy += 400 * Math.floor(days / 146097);
  days %= 146097;
  if (days > 36524) {
    days -= 1;
    gy += 100 * Math.floor(days / 36524);
    days %= 36524;
    if (days >= 365) days += 1;
  }
  gy += 4 * Math.floor(days / 1461);
  days %= 1461;
  if (days > 365) {
    gy += Math.floor((days - 1) / 365);
    days = (days - 1) % 365;
  }
  let gd = days + 1;
  const isLeap = (gy % 4 === 0 && gy % 100 !== 0) || gy % 400 === 0;
  const monthLengths = [0, 31, isLeap ? 29 : 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31];
  let gm = 1;
  while (gm <= 12 && gd > monthLengths[gm]) {
    gd -= monthLengths[gm];
    gm += 1;
  }
  return [gy, gm, gd];
}

function validGregorian(gy, gm, gd) {
  if (gy < 1700 || gy > 2400 || gm < 1 || gm > 12 || gd < 1 || gd > 31) return false;
  const date = new Date(Date.UTC(gy, gm - 1, gd));
  return date.getUTCFullYear() === gy && date.getUTCMonth() === gm - 1 && date.getUTCDate() === gd;
}

function validJalali(jy, jm, jd) {
  if (jy < 1000 || jy > 1600 || jm < 1 || jm > 12 || jd < 1 || jd > 31) return false;
  const [gy, gm, gd] = jalaliToGregorian(jy, jm, jd);
  if (!validGregorian(gy, gm, gd)) return false;
  const [jy2, jm2, jd2] = gregorianToJalali(gy, gm, gd);
  return jy2 === jy && jm2 === jm && jd2 === jd;
}

export function formatJalaliDate(jy, jm, jd) {
  return `${toPersianDigits(jy)}/${toPersianDigits(pad2(jm))}/${toPersianDigits(pad2(jd))}`;
}

// Gregorian ISO date (or the date prefix of an ISO datetime) -> Persian Jalali date string.
export function formatPersianDate(value, fallback = '—') {
  if (value == null || value === '') return fallback;
  const text = String(value).trim();
  const match = /^(\d{4})-(\d{2})-(\d{2})(?:$|[T\s])/.exec(text);
  if (!match) return text;
  const gy = Number(match[1]);
  const gm = Number(match[2]);
  const gd = Number(match[3]);
  if (!validGregorian(gy, gm, gd)) return text;
  const [jy, jm, jd] = gregorianToJalali(gy, gm, gd);
  return formatJalaliDate(jy, jm, jd);
}

export function formatPersianTime(value) {
  return toPersianDigits(value);
}

// Gregorian ISO datetime (with or without zone) -> Persian date/time string.
// Zoned values are converted to Asia/Tehran; zone-less values are Tehran-local already.
export function formatPersianDateTime(value, fallback = '—') {
  if (value == null || value === '') return fallback;
  const text = String(value).trim();
  const match = /^(\d{4}-\d{2}-\d{2})([T ])(\d{2}):(\d{2})(?::(\d{2}))?(?:\.\d+)?(Z|[+-]\d{2}:?\d{2})?$/.exec(text);
  if (!match) return formatPersianDate(text, fallback);
  if (match[6]) {
    const date = new Date(text);
    if (!Number.isNaN(date.getTime())) return date.toLocaleString('fa-IR', {timeZone: 'Asia/Tehran'});
    return text;
  }
  const datePart = formatPersianDate(match[1], '');
  if (!datePart) return text;
  const time = `${pad2(match[3])}:${pad2(match[4])}${match[5] ? ':' + pad2(match[5]) : ''}`;
  return `${datePart} ${toPersianDigits(time)}`;
}

function parseDateParts(raw) {
  const text = toLatinDigits(raw).trim().replace(/[.\-]/g, '/');
  const match = /^(\d{4})\/(\d{1,2})\/(\d{1,2})$/.exec(text);
  if (!match) return null;
  const year = Number(match[1]);
  const month = Number(match[2]);
  const day = Number(match[3]);
  if (year >= 1700) {
    if (!validGregorian(year, month, day)) return null;
    return `${year}-${pad2(month)}-${pad2(day)}`;
  }
  if (year >= 1000 && year <= 1600) {
    if (!validJalali(year, month, day)) return null;
    const [gy, gm, gd] = jalaliToGregorian(year, month, day);
    return `${gy}-${pad2(gm)}-${pad2(gd)}`;
  }
  return null;
}

// Accepts a Gregorian ISO date or a Jalali date (Latin/Persian digits, / - . separators)
// and returns the Gregorian ISO date the API expects, or '' when the input is not a date.
export function parseDateInput(value) {
  return parseDateParts(value) || '';
}

// Accepts `YYYY-MM-DDTHH:mm` (hidden datetime-local value) or Jalali `1404/10/25 18:00`
// and returns `YYYY-MM-DDTHH:mm`, or ''.
export function parseDateTimeInput(value) {
  const text = toLatinDigits(value).trim().replace('T', ' ');
  const match = /^(\d{4}[.\-/]\d{1,2}[.\-/]\d{1,2})\s+(\d{1,2}):(\d{2})(?::(\d{2}))?$/.exec(text);
  if (!match) return '';
  const date = parseDateParts(match[1]);
  if (!date) return '';
  const hours = Number(match[2]);
  const minutes = Number(match[3]);
  const seconds = match[4] ? Number(match[4]) : 0;
  if (hours > 23 || minutes > 59 || seconds > 59) return '';
  return `${date}T${pad2(hours)}:${pad2(minutes)}`;
}

// Accepts the manual-intake time with explicit offset: Gregorian ISO
// `2026-01-15T17:55:00+03:30` or Persian/Jalali `۱۴۰۴/۱۰/۲۵ ۱۷:۵۵:۰۰+۰۳:۳۰`
// and returns `YYYY-MM-DDTHH:mm:ss±HH:MM`, or '' when unparseable.
export function parseDateTimeWithOffset(value) {
  let body = toLatinDigits(value).trim();
  let offset = '';
  if (/[zZ]$/.test(body)) {
    body = body.slice(0, -1).trim();
    offset = '+00:00';
  } else {
    const offsetMatch = /^(.*?)\s*([+-]\d{1,2}:?\d{2})$/.exec(body);
    if (offsetMatch) {
      body = offsetMatch[1].trim();
      const parts = /^([+-])(\d{1,2}):?(\d{2})$/.exec(offsetMatch[2]);
      if (!parts || Number(parts[2]) > 14 || Number(parts[3]) > 59) return '';
      offset = `${parts[1]}${pad2(Number(parts[2]))}:${parts[3]}`;
    }
  }
  if (!offset) return '';
  const match = /^(\d{4}[.\-/]\d{1,2}[.\-/]\d{1,2})[T\s]+(\d{1,2}):(\d{2})(?::(\d{2}))?$/.exec(body.replace('T', ' '));
  if (!match) return '';
  const date = parseDateParts(match[1]);
  if (!date) return '';
  const hours = Number(match[2]);
  const minutes = Number(match[3]);
  const seconds = match[4] ? Number(match[4]) : 0;
  if (hours > 23 || minutes > 59 || seconds > 59) return '';
  return `${date}T${pad2(hours)}:${pad2(minutes)}:${pad2(seconds)}${offset}`;
}

function formatDetailString(text) {
  if (/^\d{4}-\d{2}-\d{2}$/.test(text)) return formatPersianDate(text, text);
  if (/^\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}(?::\d{2})?$/.test(text)) return formatPersianDateTime(text, text);
  if (/^\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}(?::\d{2}(?:\.\d+)?)?(?:Z|[+-]\d{2}:?\d{2})$/.test(text)) {
    const date = new Date(text);
    return Number.isNaN(date.getTime()) ? text : date.toLocaleString('fa-IR', {timeZone: 'Asia/Tehran'});
  }
  return text;
}

// Display-only renderer for audit detail JSON: date strings anywhere in the value
// become Persian, everything else keeps its original shape/text.
export function formatDetailValue(value) {
  if (value == null) return '—';
  const convert = item => {
    if (Array.isArray(item)) return item.map(convert);
    if (item && typeof item === 'object') {
      return Object.fromEntries(Object.entries(item).map(([key, entry]) => [key, convert(entry)]));
    }
    return typeof item === 'string' ? formatDetailString(item) : item;
  };
  const rendered = convert(value);
  return typeof rendered === 'object' ? JSON.stringify(rendered, null, 2) : String(rendered);
}
