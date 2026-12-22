// Regression check for web/src/persianDate.js: Jalali conversions match Intl, parsing accepts
// Persian/Jalali/Gregorian input, and outputs stay Gregorian ISO for the API.
const assert = require('node:assert/strict');

(async () => {
  const m = await import('../web/src/persianDate.js');
  const persian = '۰۱۲۳۴۵۶۷۸۹';
  const latin = text => String(text).replace(/[۰-۹]/g, character => String(persian.indexOf(character)));
  const formatter = new Intl.DateTimeFormat('fa-IR-u-ca-persian', {
    timeZone: 'UTC', year: 'numeric', month: '2-digit', day: '2-digit'
  });
  let matchedDays = 0;
  for (let time = Date.UTC(2020, 0, 1); time <= Date.UTC(2032, 11, 31); time += 86400000) {
    const date = new Date(time);
    const gy = date.getUTCFullYear();
    const gm = date.getUTCMonth() + 1;
    const gd = date.getUTCDate();
    const [jy, jm, jd] = m.gregorianToJalali(gy, gm, gd);
    const parts = Object.fromEntries(formatter.formatToParts(date)
      .filter(part => part.type !== 'literal').map(part => [part.type, latin(part.value)]));
    assert.deepEqual([jy, jm, jd], [Number(parts.year), Number(parts.month), Number(parts.day)], `${gy}-${gm}-${gd}`);
    assert.deepEqual(m.jalaliToGregorian(jy, jm, jd), [gy, gm, gd], 'round trip');
    assert.equal(m.parseDateInput(`${jy}/${jm}/${jd}`), `${gy}-${String(gm).padStart(2, '0')}-${String(gd).padStart(2, '0')}`);
    matchedDays += 1;
  }

  assert.equal(m.formatPersianDate('2026-01-15'), '۱۴۰۴/۱۰/۲۵');
  assert.equal(m.formatPersianDate('2026-01-16'), '۱۴۰۴/۱۰/۲۶');
  assert.equal(m.formatPersianDate(null), '—');
  assert.equal(m.formatPersianDate('2026-01-15T18:00:00'), '۱۴۰۴/۱۰/۲۵');
  assert.equal(m.parseDateInput('۱۴۰۴/۱۰/۲۵'), '2026-01-15');
  assert.equal(m.parseDateInput('1404-10-25'), '2026-01-15');
  assert.equal(m.parseDateInput('2026-01-15'), '2026-01-15');
  assert.equal(m.parseDateInput('1403/12/30'), '2025-03-20');
  assert.equal(m.parseDateInput('1404/12/30'), '');
  assert.equal(m.parseDateInput('not a date'), '');
  assert.equal(m.parseDateInput(''), '');
  assert.equal(m.parseDateTimeInput('۱۴۰۴/۱۰/۲۵ ۱۸:۰۰'), '2026-01-15T18:00');
  assert.equal(m.parseDateTimeInput('2026-01-15T18:00'), '2026-01-15T18:00');
  assert.equal(m.parseDateTimeInput('2026-01-15'), '');
  assert.equal(m.parseDateTimeWithOffset('۱۴۰۴/۱۰/۲۵ ۱۷:۵۵:۰۰+۰۳:۳۰'), '2026-01-15T17:55:00+03:30');
  assert.equal(m.parseDateTimeWithOffset('2026-01-15T17:55:00+03:30'), '2026-01-15T17:55:00+03:30');
  assert.equal(m.parseDateTimeWithOffset('1404/10/25 17:55'), '');
  assert.equal(m.formatPersianDateTime('2026-01-15T18:00:00'), '۱۴۰۴/۱۰/۲۵ ۱۸:۰۰:۰۰');
  assert.match(m.formatPersianDateTime('2026-01-15T14:25:00Z'), /^۱۴۰۴\/۱۰\/۲۵/);
  assert.deepEqual(JSON.parse(m.formatDetailValue({ day: '2026-01-15', note: 'x', n: 2 })),
    { day: '۱۴۰۴/۱۰/۲۵', note: 'x', n: 2 });
  assert.equal(m.toLatinDigits('۱۲۳۴۵۶۷۸۹۰'), '1234567890');
  assert.equal(m.toPersianDigits('18:00'), '۱۸:۰۰');

  console.log(`persian-date: ${matchedDays} days matched Intl; format/parse/offset/detail checks passed`);
})().catch(error => { console.error(error); process.exitCode = 1; });
