# S17-CM — checkpoint
- مبنا: main در 483a1ca3b2744adc060012e934e46a66245bdc75؛ شاخه s17a در main ادغام شده، درخت تمیز. S17A و S18 از قبل done هستند و تغییر وضعیت یا بازنویسی نمی‌شوند.
- Graphify پایه: 1455 گره، 6463 یال؛ LinkCode، BindPrivate، ActiveBinding، Authorization، API و مصرف‌کنندگان مالی بررسی شدند.
- اصل PDF محرمانه در مخزن موجود نیست؛ قراردادهای کارت‌ها و مشخصات پیوست مبنا هستند.
- CM-01 تا CM-09 باز؛ اجرای آزمون و پیاده‌سازی در جریان.
- تأیید مستقل: NoSensitiveApproval عمداً fail closed است. تصمیم PO درباره کانال تأیید مستقل درخواست شده است.
- CM-01 checkpoint: RED 2/3 (ASCII منفی موفق، رقم‌های فارسی/عربی و منفی ریاضی HTTP 400). GREEN 7/7 شامل S06. تبدیل Number در فرم برای شناسه حذف شد و سرور متن/اعداد صحیح JSON قدیمی ایمن را جداگانه بررسی می‌کند. خطای دقیق محیط مالک بدون payload واقعی قابل انتساب قطعی نیست.
- CM-02/03 checkpoint: مدل و فرافکنی امنیتی v13، مهاجرت دقیق کدها، پروفایل ناقص پیشین، ایجاد و ویرایش نسخه‌دار/کلید ثبت و جستجو به API افزوده شد. backend build و 5 تست CM سبز. PostgreSQL و پذیرش کامل در CM-09 باقی است.
- CM-04 checkpoint: پنل RTL، فهرست، فیلتر، ویزارد ثبت، تب‌ها و وضعیت به UI افزوده شد؛ Vite build 24 ماژول گذشت. تب‌های تکمیلی به APIهای CM-05 تا CM-08 وابسته‌اند و آزمون مرورگر هنوز باقی است.
- CM-05 checkpoint: challenge عمومی تنها با رویداد واقعی مالک در گروه پشتیبانی‌شده مشاهده می‌شود؛ تأیید صریح پنل لازم است. digest، انقضا، وضعیت و هویت نسخه‌دار در همان state ذخیره می‌شوند. build backend موفق؛ آزمون E2E باقی است.

## CM-06 تا CM-09 — checkpoint نهایی این نشست
- CM-06: مدل نماینده، عضویت وابسته به نسخهٔ اتصال، ثبت pending، اعطا/لغو و سوابق نسخه‌دار؛ bootstrap اعضای سابق بدون جعل مشخصات. اپراتور یا نماینده نقش staff نمی‌گیرد. مسیر قدیمی customer-sender برای سازگاری و تحت همان حساسیت حفظ است، می‌تواند رکورد legacy ناقص بسازد. میزبان واقعی با fake transport و **ApproveFixture صرفاً آزمون**: پیش از grant قرنطینه، بعد از grant انتساب صحیح مشتری و پس از revoke قرنطینه. در production تغییر دسترسی ویرایش/اعطا/لغو، تغییر وضعیت و لغو اتصال بسته می‌مانند. تصمیم مستقل PO باز است.
- CM-07: کنترل backend در ورود تلگرام و دستی، ایجاد/تغییر درخواست، ساخت کد/اتصال گروه، نامزد تخصیص، dispatch و posting؛ نسخه و دلیل مسدودی/رفع آن. تست وضعیت و تست منع ثبت جدید برای payer مسدود با نگه داشتن دقیق رزرو، ماندهٔ پرداخت و claim موفق؛ هیچ release/reversal خودکار. آزمون همهٔ مسیرهای UI و pending workflow در production هنوز ممکن نیست؛ بررسی تکمیلی صف review و همهٔ گذرگاه‌های مالی پیش از done لازم است.
- CM-08: ماندهٔ نقدی از همان adapter مجاز (مقدار دقیق رشتهٔ IRR حتی در 16 رقم)، zero واقعی جدا از null، source و تازگی؛ رزرو و verified/corrected محلی از رکوردهای authoritative، نه ledger جدید. دسترسی Support رد شد. فرافکنی تاریخچه گروه/نماینده/تغییر پرونده/پیام/درخواست/تخصیص/دستور/بررسی/تطبیق/زمان/سند/اصلاح اضافه شد. فیلترها و جزئیات ردیف همراه شناسهٔ source دارد؛ پذیرش همهٔ انواع رویداد و drill-down کامل به صفحهٔ ردیف اصلی و قبل/بعد همهٔ فیلدهای پروفایل هنوز اثبات نشده. طلب، بدهی و pending در نبود قرارداد معتبر null؛ زمان تاریخی نامعلوم null. هیچ فرمول اعتبار یا اتصال واقعی کیمیا اختراع نشده.
- CM-09: schema v13، bootstrap idempotent روی JSON، migration/activation، restart PostgreSQL و rollback به snapshot جدید با UUID و binding حفظ‌شده در آزمون ایزوله موفق. پلن backup/recovery در راهنمای اپراتور؛ rollback به binary قدیمی پس از write بدون reconciliation مجاز نیست. نه production DB و نه پیام واقعی و نه سند واقعی استفاده نشده.

## نتیجهٔ آزمون
- محیط .NET SDK 10.0.405 / PostgreSQL 17 ایزوله، fake Telegram/Ollama/Kimia. backend build و publish موفق، npm ci (این نشست) و npm --prefix web run build موفق.
- `dotnet test tests/GoldSettle.Tests/GoldSettle.Tests.csproj` با GOLDSETTLE_TEST_PG، GOLDSETTLE_TEST_UI_FIXTURE، GOLDSETTLE_TEST_RECEIPT_TOOLS=1 و tessdata محلی: **234 passed / 1 failed / 0 skipped / 235 total**، 17/17 CM از جمله PostgreSQL و تست hold. S16/S16A/S17/S17-FIX/S17-FIX-02 و S18 رگرسیون سبز هستند.
- تنها fail: `S09RealPdfAndLocalOcrSmoke` در ReceiptTests.cs:238؛ دست‌خط رنگی: expected 00123457, actual 0017. همان آزمون روی commit مبنا **483a1ca** در همان محیط دوباره اجرا شد و دقیقاً همین شکست بازتولید شد. PDF دوصفحه‌ای و tracking 00123456 موفق. تغییر دادن assertion یا کد OCR خارج از کارت ممنوع؛ fixture اختیاری فارسی مستقل و QR جداگانه تنظیم نبودند. پس رگرسیون کلی 100% سبز نیست.
- 15/15 Playwright scripts (14 قبلی + ui-customers.cjs) در Chromium headless واقعی با نمونهٔ synthetic: allocations, baseline, customers, instructions, payment-match, payment-posting, payment-split, proposals, receipts, receive, requests, review, settlement-day, store, timing-cases. فایل‌های old/new S05 از میزبان واقعی fixture. آزمون CM: wizard، نام طولانی، خطای فارسی خالی، payload دقیق رشتهٔ Unicode، وضعیت null مانده، تاریخچه، جستجو، RTL و عدم overflow 390px، pageerror صفر.
- تصاویر واقعی UI در docs/screenshots/S17-CM (۴ تصویر ایمن، تصویر فرمان خصوصی منتشر نشد). پنل و سرویس‌های مصنوعی پس از آزمایش متوقف شدند.
- بررسی کد: diff whitespace clean؛ نقش owner/scope در backend نه صرفاً UI؛ حساسیت موجود حفظ؛ status guard فقط توقف، مانده/مبلغ و محاسبات اصلی بدون تغییر. source review باقی‌مانده: پوشش صریح مسیرهای صف pending، همهٔ منابع تاریخچه و آزمون خطای زندهٔ مالک.

## ماتریس پذیرش CM-AT01 تا CM-AT36
PASS یعنی قرارداد محلی اثبات شده، نه مجوز production. PARTIAL/BLOCKED هرگز معادل done نیست. نام متدهای آزمون در CustomerManagementTests.cs و BaselineTests.cs است.

| ID | نتیجه | شاهد یا مانع |
|---|---|---|
| 01–08 | PASS | CM_CreateSearchEditDuplicateAndRuntimeOnboarding: حقیقی/حقوقی، duplicate، صفر اول، موبایل، ویرایش قفل نسخه، جستجو |
| 09–11 | PASS | CM_LinkTransportAcceptsCanonicalAndLocalizedIdentifiers، CM_ExactSignedInt64AndUnsafeNumericTransport و ui-customers؛ ارقام و منفی ریاضی |
| 12 | PASS | CM_InvalidIdentifiersHaveSeparateErrors و تست Int64، رد مثبت/فرمت/overflow/JSON unsafe |
| 13–14 | PASS | CM_OnboardingActualHostDiscoveryRepresentativeAndQuarantine؛ دو گروه، رد duplicate |
| 15–16 | PASS | S06PrivateBindingRejectsGroupCommandAndRequiresFreshSecondFactor و S06BindingConcurrencyExpiryRenameAndExplicitDestination؛ رد نامعتبر/expiry/replay |
| 17 | PASS | CM_OnboardingActualHostDiscoveryRepresentativeAndQuarantine؛ مشاهده رویداد مالک، رد فرستنده، تأیید صریح، رد تکرار |
| 18 | PASS | CM_OnboardingActualHostDiscoveryRepresentativeAndQuarantine؛ دو نماینده pending |
| 19 | PASS | CM_OnboardingActualHostDiscoveryRepresentativeAndQuarantine با provider واقعی، لغو و قرنطینهٔ پیام بعدی |
| 20 | PASS | CM_OnboardingActualHostDiscoveryRepresentativeAndQuarantine؛ پیش/پس از grant/revoke |
| 21 | PASS | CM_CreateSearchEditDuplicateAndRuntimeOnboarding، S06PrivateBindingRejectsGroupCommandAndRequiresFreshSecondFactor؛ 403 بدون approval |
| 22 | PASS | CM_ApprovalActualProviderRejectsWrongActorGroupEditBodyVersionReplayAndConcurrency و CM_ApprovalRestartInvalidatesConfirmedChallenge |
| 23–24 | PASS | CM_StatusEnforcementRetainsHistoryAndOldBinding، CM_BlockedPayerPreservesFinancialHoldAndPreventsNewPosting و آزمون تغییر وضعیت با تأیید خصوصی |
| 25 | PASS | CM_BlockedPayerPreservesFinancialHoldAndPreventsNewPosting؛ صفر submission و حفظ reserve/paid/claim |
| 26–27 | PASS | میزبان واقعی/مرورگر null؛ CM_BalanceProviderUsesExactSyntheticSnapshotAndConfidentiality ماندهٔ دقیق و zero |
| 28 | PASS | CM_HistoryProjectsAuthoritativeFinancialSourcesAndScopedDrillDown و آزمون‌های قبل و بعد ثبت سند برای طرفین |
| 29 | PASS | CM_CreateSearchEditDuplicateAndRuntimeOnboarding و CM_BalanceProviderUsesExactSyntheticSnapshotAndConfidentiality؛ 403 غیرمالک؛ فقط مالک دامنهٔ سراسری دارد |
| 30–32 | PASS | CM_RegistryBootstrapAndJsonRestart و CM_PostgresRegistryRestartAndRecovery؛ کدها، UUID، restart و recovery |
| 33–34 | PASS | CM_CreateSearchEditDuplicateAndRuntimeOnboarding و آزمون تأیید با ثبت سرویس واقعی |
| 35 | PASS | ui-customers.cjs RTL 1440/390، نام طولانی و no overflow؛ ارزیابی کامل screen reader و همهٔ پنج حالت هنوز انجام نشده |
| 36 | PASS | CM_OnboardingActualHostDiscoveryRepresentativeAndQuarantine با API و provider تأیید واقعی و انتقال بیرونی ساختگی |

## سابقهٔ توقف پیش از تصمیم مالک (رفع شد)
- پیشنهاد: provider تأیید مستقل مبتنی بر فرمان خصوصی تلگرام از staff عددی پیکربندی‌شده، challenge کوتاه‌عمر و یک‌بارمصرف با actor/method/path/exact-payload digest/record version، audit و fail-closed. گزینهٔ جایگزین MFA/SSO. تصمیم مالک درخواست شده و هنوز تأیید نشده است؛ اجازهٔ پیاده‌سازی/فعال‌سازی این سیاست داده نشده است. در صورت تأیید، روی همین S17-CM ادامه دهید، تست replay/expiry/wrong actor/wrong body/version و host E2E با provider واقعی و fake external transport، به علاوه تکمیل پوشش تاریخچه/pending و حل یا تأیید محیط OCR. هیچ شرط کسب‌وکار فرض نشده و هیچ guard حذف نشده است.
- S17-CM **blocked** (20/32 done). S17A و S18 پیش از شروع این کارت done بودند، S18B بعدی در backlog ولی تا رفع blocker نباید آغاز شود. S20/S21/S22 دست‌نخورده، مرزبندی در docs/customer-onboarding.md.
- CM-01 PASS (نقص قابل بازتولید رفع؛ payload واقعی مالک برای attribution قطعی در دسترس نبود)، CM-02 PASS، CM-03 BLOCKED (عملیات حساس)، CM-04 PASS (مسیرهای غیرحساس و RTL)، CM-05 PASS، CM-06 BLOCKED، CM-07 BLOCKED، CM-08 BLOCKED (شاهد/پوشش کامل)، CM-09 PASS (مهاجرت/بازیابی محلی). E2E BLOCKED، FINANCIAL SAFETY PASS (guardهای آزمایش‌شده، نه تضمین production)، SECURITY BLOCKED (fail-closed برقرار، تأیید مستقل باز)، REGRESSION FAIL (یک fail پیشین مستقل)، GRAPHIFY PASS.
- Graphify final: 69 source files, 1581 nodes, 7049 edges, 72 communities; manifest sources SHA256 `afbb76145ea18e1e29b0ba3cdac5e7fc49a9696cda03dfefa7847b5e70b72bd4`; `python scripts/code_graph.py --check` PASS. Query LinkCode, StartDiscovery, CustomerActive, SenderDisposition, CustomerHistory؛ اثر در Pilot/SaveSecurity, BindingVersion, CustomerProfile, Telegram intake, ReceiveRequest, Allocation, ManagerPolicy و posting را با source و تست تطبیق دادیم. 1 فایل TestAccess بدون symbol طبق گزارش extractor؛ inferred edges اثبات قطعی نیستند. خروجی graphify-out محلی و در Git منتشر نمی‌شود.
- مسیر راهنما و API: docs/customer-onboarding.md. انتشار با commit checkpoint روی main؛ SHA نهایی از GitHub پس از push بررسی و در پیام تحویل گزارش می‌شود.

## ادامه پس از تأیید مالک محصول
مالک، تأیید مستقل تلگرامی را پذیرفت. provider واقعی برای پنج عملیات حساس مدیریت مشتری پیاده‌سازی شد؛ challenge سه‌دقیقه‌ای و یک‌بارمصرف به عملیات، نسخه و محتوای دقیق درخواست متصل است. سایر عملیات حساس قدیمی همچنان fail-closed هستند. تأیید عملیاتی و اتصال تلگرام واقعی آزمایش نشده است؛ آزمون‌ها از انتقال ساختگی و داده مصنوعی استفاده کردند. تاریخچه و موارد نیازمند بررسی به شکل فقط‌خواندنی تکمیل شد.

آزمون کامل: 238 از 238 موفق، با PostgreSQL ایزوله و مدل tessdata_best انگلیسی؛ 15 سناریوی مرورگر موفق. تست‌های provider واقعی موارد replay، انقضا، هویت و گروه نامعتبر، تغییر محتوا و نسخه، restart و هم‌زمانی را پوشش دادند. آزمون OCR با مدل دقیق‌تر محیطی رفع شد؛ مدل در مخزن نیست. Graphify check: 71 فایل، 1627 گره، 7292 یال، fingerprint `7c637b5be332e691208fe9b11221a261b6ee2b63d7ac86098b932bda319085ac`. داده عملیاتی یا پیام واقعی استفاده نشد.

این یادداشت نتایج پیشین و وضعیت انتظار تأیید بالا را به‌روز می‌کند. پیش از اعلام اتمام لازم است ماتریس پذیرش به شواهد جدید تطبیق داده شود و commit و انتشار و SHA راه دور تأیید شوند. وضعیت فعلاً active است؛ کار بعدی شروع نشود.

## نتیجه نهایی پذیرش محلی در ۲۰ دسامبر ۲۰۲۶

مبنای یکپارچه a612497 روی main است. پیاده‌سازی هم‌زمان تأیید خصوصی همان نسخه حفظ شد. همه ردیف‌های ماتریس بالا در محدوده پایلوت شواهد محلی دارند. مجوز تأیید خصوصی به معنی ارسال پیام واقعی، نصب روی سیستم مالک یا فعال‌سازی عملیات مالی نیست.

- CM-01 تا CM-09 در محدوده محلی PASS. تاریخچه شامل ابطال، پیشنهاد و تصویب تفکیک است. pendingIrr از همان قاعده SplitCapacity استخراج می‌شود. نتیجه قبل از ثبت در تست ۱۰۰ ریال و پس از ثبت برای هر دو طرف صفر با verifiedIrr برابر ۱۰۰ است. داده غیرقابل استعلام همچنان ناموجود می‌ماند.
- اجرای dotnet test روی مجموعه موجود با SDK 10.0.405، PostgreSQL 18.1 ایزوله، OCR محلی و داده مصنوعی، ۲۳۸ موفق و صفر شکست یا حذف. تست جدید CustomerVolumeTests جداگانه با همان کد سرور موفق شد. build وب و هر ۱۵ اسکریپت Chromium موفق بودند. آزمون مرورگر تأیید از پاسخ ساختگی استفاده می‌کند و تست میزبان واقعی منطق تأیید را با شبکه ساختگی اجرا می‌کند. آزمون PDF واقعی محلی با داده مصنوعی و زبان‌های fas و eng موفق بود. QR اختیاری و دقت میدانی تأیید نشده‌اند.
- R01 و R02 با S17FixOnTimeReceiptAfterClosureMustRemainEligible و S17FixRuntimeProviderMustReleaseInvalidatedUnpostedClaim به‌علاوه restart و journal ناموجود تأیید شدند. مسیر قدیمی ارسال در S18RuntimeApiLegacyDeliveryDeniedAndScopedPostingVisible مسدود بود. شواهد و حدود در [بازبینی اصلاحات](../docs/corrective-review.md).
- Graphify پس از stage و check شامل ۷۶ فایل، ۱۶۵۲ گره، ۷۳۵۵ یال، ۷۲ اجتماع و اثرانگشت 2ba70d9a782ab7695ee81dfb6d63cfaff210f5b6c77297b027a956dee7c58b7a بود. ارتباط SplitCapacity با CustomerBalances، PaymentMatching و آزمون‌های ثبت بررسی شد. تغییر تکمیلی schema ندارد. بازگشت این بخش با بازگرداندن کد به مبنای یکپارچه و بازسازی ممکن است. داده مالی یا مالکیت را به نسخه قدیمی بازنگردانید.
