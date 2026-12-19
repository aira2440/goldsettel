# GoldSettle

پایلوت محلی تسویه با .NET 10، React و کیمیای شبیه‌سازی‌شده.

## ادامه توسعه با Sol

مخزن را در سشن جدید باز کنید و بنویسید

> برو از آخرین نقطه توسعه را ادامه بده.

مدل باید [راهنمای اجرا](AGENTS.md) و [وضعیت فعلی](progress.json) را بخواند. هر سشن فقط یک کارت را اجرا می‌کند. تا وقتی وضعیت و گزارش تحویل روی شاخه قابل دسترسی ثبت نشده، سشن بعدی نمی‌تواند کار محلی را ببیند. وضعیت اولیه S01 است و هیچ تسکی در این واردسازی بسته نشده است.

- [کارت‌های نسخه دوم](tasks/) و [راهنمای شروع](tasks/00-START.md)
- [فهرست اولیه](tasks/Backlog.csv) و [آزمون‌های پذیرش](tasks/Acceptance.csv)
- [قالب تحویل](tasks/HANDOFF.md)

برای تشخیص تسک بعدی در ریشه پروژه اجرا کنید

```sh
node scripts/next.mjs
```

## راه‌اندازی ویندوز

در یک پوشه تازه با .NET 10 SDK و Node.js 22.12 یا بالاتر از شاخه ۲۲ و npm اجرا کنید. قبل از به‌روزرسانی نصب قدیمی از داده‌های محلی نسخه پشتیبان بگیرید.

```bat
BUILD-WINDOWS.cmd
START-WINDOWS.cmd
```

در اجرای اول فایل تنظیمات محلی ساخته می‌شود. برای تست آفلاین توکن را خالی بگذارید، فایل را ذخیره کنید و START-WINDOWS.cmd را دوباره اجرا کنید. پنل پیش‌فرض http://127.0.0.1:5182 است. مدل نمونه qwen3.5:4b و پورت محلی 12434 از goldsettle.example.json گرفته می‌شوند. هم‌زمان دو نمونه با توکن یکسان اجرا نکنید.

## Source build on Linux

```sh
(cd web && npm ci && npm run build)
dotnet publish server/GoldSettle.csproj -c Release -o app
mkdir -p app/wwwroot
cp -R web/dist/. app/wwwroot/
test -f goldsettle.local.json || cp goldsettle.example.json goldsettle.local.json
(cd app && dotnet GoldSettle.dll)
```

The source baseline is the Telegram Receive Update pilot. The task cards describe planned behavior, not shipped features. Use isolated synthetic fixtures only. Keep local secrets and operational data outside Git. This is not a production accounting deployment.

## Graphify

برای ساخت نقشه وابستگی‌های کد در ریشه مخزن، از Python 3.12 و uv استفاده کنید.

```sh
python scripts/code_graph.py
uv tool run --from graphifyy==0.9.131 graphify query "Pilot"
```

خروجی تعاملی در `graphify-out/graph.html` است. فقط فایل‌های کد ثبت‌شده در Git در مسیرهای مشخص بررسی می‌شوند. گراف شامل تغییرات محلی این فایل‌ها نیز هست. برای نمایش فایل جدید ابتدا آن را stage کنید. گزارش و گراف محلی می‌مانند.
