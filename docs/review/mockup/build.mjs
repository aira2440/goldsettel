// Assembles the two self-contained GoldSettle mockup HTML files from docs/review/mockup/src.
// Usage: node docs/review/mockup/build.mjs
import { readFileSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const src = f => readFileSync(join(here, 'src', f), 'utf8');
const out = join(here, '..');

const js = ['state.js', 'views-core.js', 'views-admin.js', 'events.js'].map(src).join('\n');
const base = src('base.css');
// Embed the open-licensed Vazirmatn variable font (SIL OFL) so every demo file renders with a real Persian face offline.
const fontB64 = readFileSync(join(here, 'src', 'fonts', 'vazirmatn-var.woff2')).toString('base64');
const fontCss = `@font-face { font-family: "Vazirmatn"; src: url(data:font/woff2;base64,${fontB64}) format("woff2"); font-weight: 100 900; font-style: normal; font-display: swap; }`;

const versions = [
  {
    id: 'a', file: 'goldsettle-mockup-A-operations-desk.html', V: '',
    title: 'GoldSettle — میز عملیات (نسخه A)',
    css: src('a.css'), note: 'نسخهٔ A — میز عملیات: هویت فعلی GoldSettle با نوار کناری سرمه‌ای، رنگ سبز زمردی و جدول‌های فشردهٔ عملیاتی.'
  },
  {
    id: 'b', file: 'goldsettle-mockup-B-gold-ledger.html', V: 'b',
    title: 'GoldSettle — دفتر طلا (نسخه B)',
    css: src('b.css'), note: 'نسخهٔ B — دفتر طلا: کاغذ گرم عاجی، منوی کناری سرمه‌ای با گروه‌بندی و آیکون، قلم وزیرمتن و نوار زندهٔ زنجیرهٔ تسویه.'
  }
];

for (const v of versions) {
  const html = `<!doctype html>
<html lang="fa" dir="rtl" data-theme="light">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1, viewport-fit=cover">
<meta name="claude:viewport-fit-sides" content="cover">
<title>${v.title}</title>
<meta name="description" content="${v.note}">
<style>
${fontCss}
${base}
${v.css}
</style>
</head>
<body>
<div id="root"></div>
<script>
window.__MOCK_VERSION__ = ${JSON.stringify(v.V)};
${js.replace(/M\.V = '';/, 'M.V = ' + JSON.stringify(v.V) + ';')}
M.render();
</script>
</body>
</html>
`;
  writeFileSync(join(out, v.file), html, 'utf8');
  console.log('wrote', v.file, (html.length / 1024).toFixed(1) + ' KB');
}

const index = `<!doctype html>
<html lang="fa" dir="rtl">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>GoldSettle — انتخاب نسخهٔ ماکاپ</title>
<style>
${fontCss}
:root { color-scheme: light; --bg:#f4f1ea; --surface:#fffdf9; --ink:#1e2430; --muted:#6b7383; --line:#e2dccf; --a:#0a7a63; --b:#16233a; --gold:#b9903f; }
* { box-sizing: border-box; }
body { margin: 0; background: var(--bg); color: var(--ink); font: 15px/1.8 "Vazirmatn","IRANSansX","Segoe UI",Tahoma,sans-serif; padding: 32px 16px 64px; }
main { max-width: 980px; margin: 0 auto; display: grid; gap: 22px; }
h1 { margin: 0; font-size: 28px; }
.lede { color: var(--muted); margin: 0; max-width: 70ch; }
.cards { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 18px; }
a.card { display: grid; gap: 8px; text-decoration: none; color: inherit; background: var(--surface); border: 1px solid var(--line); border-radius: 16px; padding: 22px; box-shadow: 0 10px 26px -18px rgba(70,50,20,.4); transition: transform .15s, border-color .15s; }
a.card:hover { transform: translateY(-2px); border-color: var(--gold); }
.badge { display: inline-flex; align-items: center; justify-content: center; width: 42px; height: 42px; border-radius: 12px; font-weight: 800; color: #fff; font-family: Arial, sans-serif; }
.a .badge { background: var(--a); }
.b .badge { background: var(--b); color: #e9d9ae; }
strong { font-size: 19px; }
small { color: var(--muted); font-size: 13px; line-height: 1.8; }
ul { margin: 4px 0 0; padding-inline-start: 18px; color: var(--muted); font-size: 13px; }
.open { color: var(--gold); font-weight: 700; font-size: 13px; margin-top: 6px; }
@media (max-width: 720px) { .cards { grid-template-columns: 1fr; } }
</style>
</head>
<body>
<main>
  <div>
    <h1>GoldSettle — دو نسخهٔ کامل ماکاپ اپلیکیشن</h1>
    <p class="lede">هر دو فایل، یک اپلیکیشن کامل و تعاملی با دادهٔ ساختگی هستند: ورود با نقش، مرکز عملیات، صف پیام‌ها، درخواست‌های حساب، صف بررسی فیش، بستن روز، دستورهای پرداخت، اتصال گروه‌ها و اعضا، مدیریت مشتریان، داشبورد مدیر، سابقه، اپ مشتری، شبیه‌ساز تلگرام و تأیید مستقل. برای نمایش به کارفرما یکی را انتخاب کنید.</p>
  </div>
  <div class="cards">
    <a class="card a" href="goldsettle-mockup-A-operations-desk.html">
      <span class="badge">A</span>
      <strong>نسخهٔ A — میز عملیات</strong>
      <small>هویت فعلی GoldSettle، ساماندهی‌شده: نوار کناری سرمه‌ای، رنگ سبز زمردی، جدول‌های فشردهٔ عملیاتی و چیدمان پیشخوان کلاسیک. مناسب تیم‌های عملیاتی و کاربران آشنا با پنل فعلی.</small>
      <ul><li>ناوبری کناری با شمارندهٔ کارهای باز</li><li>کارت‌های متریک با خط رنگی سبز</li><li>جزئیات پیام و فیش در کنار یا زیر فهرست</li><li>شبیه‌ساز تلگرام و پنجرهٔ تأیید مستقل</li></ul>
      <span class="open">باز کردن نسخهٔ A ←</span>
    </a>
    <a class="card b" href="goldsettle-mockup-B-gold-ledger.html">
      <span class="badge">B</span>
      <strong>نسخهٔ B — دفتر طلا</strong>
      <small>هویت گرم و سندی: کاغذ عاجی، منوی کناری سرمه‌ای با تأکید طلایی، قلم فارسی وزیرمتن و نوار زندهٔ زنجیرهٔ تسویه (پیام ← درخواست ← تأیید ← دستور ← فیش ← دو سند ← خلاصه). مناسب ارائه به کارفرما و تأکید بر شفافیت گردش کار.</small>
      <ul><li>منوی کناری گروه‌بندی‌شده با آیکون، شمارنده و حالت جمع‌شونده</li><li>کشوی منو در موبایل به‌جای نوار شلوغ افقی</li><li>قلم فارسی وزیرمتن (داخل فایل، بدون اینترنت)</li><li>نوار زندهٔ زنجیرهٔ تسویه و همان امکانات کامل نسخهٔ A</li></ul>
      <span class="open">باز کردن نسخهٔ B ←</span>
    </a>
  </div>
  <p class="lede">هر فایل به‌تنهایی کامل است (بدون اینترنت و بدون سرور). برای نمایش: فایل را در مرورگر باز کنید، نقش مالک را انتخاب و «ورود به پنل» را بزنید، سپس با دکمهٔ «شبیه‌ساز تلگرام» پیام مشتری را بفرستید و دموی گام‌به‌گام گوشهٔ صفحه را دنبال کنید.</p>
</main>
</body>
</html>
`;
writeFileSync(join(out, 'goldsettle-mockup-index.html'), index, 'utf8');
console.log('wrote goldsettle-mockup-index.html');
