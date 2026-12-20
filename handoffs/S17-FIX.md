# S17-FIX — اصلاح تطبیق پس از بستن روز و ظرفیت ادعای باطل‌شده

## پایه و دامنه

- مبنا: `8c8b2080859d9260ea923c8df06da62e43370783` روی `main`. آخرین remote با GitHub connector تطبیق داده شد؛ صفر PR باز و صفر تغییر محلی در مبنا. تسک‌های قبلی و تاریخچه حفظ شدند.
- S17-FIX یک کارت اصلاحی P0 است و پیش‌نیاز S17A شد. S17A و S18 اجرا نشده‌اند. انتخاب‌گر ابتدا نام دارای `-FIX` را قبول نمی‌کرد؛ فقط الگوی نام کارت برای پسوند اصلاحی گسترش یافت. اعتبارسنجی پیش‌نیاز، تاریخچه و تک‌تسکی حفظ شد.
- تمام داده‌ها مصنوعی، کیمیا Fake و PostgreSQL ایزوله بوده‌اند. هیچ پایگاه عملیاتی، پیام مشتری، اعتبارنامه عملیاتی یا عملیات مالی واقعی استفاده نشده است.

## علت و رفتار قبل و بعد

| مورد | علت | قبل | بعد |
| --- | --- | --- | --- |
| BUG-01 | شرط مستقل `day_closed` در CheckPaymentMatch نتیجه صحیح ReviewTiming را نقض می‌کرد | پرداخت ۱۷:۵۵ و ارسال ۱۷:۵۵:۱۰، دریافت ۱۷:۵۵:۳۰، بستن ۱۸:۰۲ و تطبیق ۱۸:۰۳ با OrdinaryEligible همچنان reviewed_pending_validation بود | matched بدون پرونده زمان اضافی، دفتر مازاد یا ثبت مالی؛ روز و مدرک بستن بدون تغییر |
| BUG-02 | pendingForOrder تمام ادعاهای تاریخیِ تأییدنشده را حتی پس از اصلاح دائمی شواهد مصرف‌شده حساب می‌کرد؛ CurrentPaymentClaim=null فقط منع مصرف بود | ادعای ۱۲۳۱ ریالی پس از اصلاح tracking ظرفیت را نگه می‌داشت و پرداخت مستقل ۱۰۰ ریالی متوقف می‌شد | ابطال دائمیِ دارای اثبات ثبت‌نشدن از جمع ظرفیت کنار گذاشته می‌شود؛ پرداخت مستقل واجد شرایط تطبیق می‌گیرد |

RED هر دو بازتولید پیش از اصلاح production مربوطه اجرا شد: در هر اجرا یک تست شکست خورد؛ Expected=`matched` و Actual=`reviewed_pending_validation`. در BUG-01 assertion قبلی OrdinaryEligible نیز گذشته بود. علت‌های متوقف‌کننده در منبع به‌ترتیب `day_closed` و ظرفیت صفر/OverShare بودند. GREEN هر دو بازتولید در اجرای نهایی ۱۷۰تایی ثبت شد.

## چرخه ادعا و محاسبه ظرفیت

- PaymentClaim دو فیلد سازگار افزایشی دارد: `FinancialState` و `Invalidation`. ادعای تازه S17 با `unposted` ساخته می‌شود؛ مقدار پیش‌فرض تصویر قدیمی `unknown` است. ابطال، دلیل، عامل، timestamp، نسخه مرتبط بازبینی و نتیجه اثبات آزادسازی را نگه می‌دارد. هویت، تصویر، مبلغ، شناسه و OperationKey ادعای تاریخی بازنویسی یا حذف نمی‌شوند.
- save_field، confirm_depositor، approve_substitute و reject در همان SaveSecurity و قفل نویسنده ادعا را باطل می‌کنند. خوانش نسل تازه و ویرایش منبع نیز ثبت ابطال دارند. ویرایش منبع با شناسه update در همان تراکنش ذخیره می‌شود؛ خطای ذخیره هم بازبینی و هم ابطال را برمی‌گرداند.
- ظرفیت فقط زمانی آزاد می‌شود که marker صریح unposted، سهم و سفارش موجود، نبود اثر مرتبط در Entries، نبود کاربرد تأییدشده با همان کلید و نبود Paid، همراه با پاسخ معتبر NotFound بدون Pair از IKimiaLookup برقرار باشند. نبود lookup، timeout، Conflict، VerifiedPair و وضعیت نامعلوم، submitted، partially_posted، verified یا ناشناخته آینده ظرفیت را آزاد نمی‌کنند.
- CurrentPaymentClaim=null، توقف اضطراری، تغییر مجوز، سیاست، تنظیمات یا محدودیت زمانی هیچ‌کدام علت آزادسازی نیستند. ابطال ثبت‌شده دوباره اعمال نمی‌شود و تاریخ آن عوض نمی‌شود؛ آزادسازی، حذف از جمع مشتق‌شده است و هیچ شمارنده‌ای دو بار کم نمی‌شود.
- pending فقط ادعاهای آزادشده را کنار می‌گذارد و کلیدهای موجود در share.Verified را دوباره کم نمی‌کند. جمع pending، تفریق مانده و Outstanding از حساب صحیح checked استفاده می‌کنند. مانده تطبیق حداقل Outstanding و share.RemainingIrr، منهای pending و با کف صفر است. RemainingIrr خود سهم در این معماری، مانده پرداخت‌کننده پس از رزرو است؛ نباید با مبلغ دستور یکسان فرض شود.
- فیش اصلاح‌شده تا اجرای صریح و مجاز recheck با `claim_evidence_changed` متوقف می‌ماند. سپس تمام کنترل‌های جاری دوباره اجرا می‌شوند. فقط برای پیشینی که اثبات آزادسازی دارد ادعای جدید ساخته می‌شود. در تکرار recheck همان شناسه فعال برمی‌گردد. برای پیشین با اثر احتمالی مالی، کلید قبلی حفظ و ادعای جایگزین منع می‌شود.
- تمام آپلودهای دیگر با شواهد و هویت‌های تاریخی و اصلاح‌شده مقایسه می‌شوند. ابطال مجوز بارگذاری دوباره همان پرداخت نیست. هیچ مسیر ظرفیت CurrentPaymentClaim را به‌صورت بازگشتی صدا نمی‌زند.
- نتیجه ReviewTiming منبع اختیار زمانی است؛ حذف شرط متعارض بستن روز تغییری در کنترل‌های مستقل رزرو و ارسال S14/S15 ایجاد نمی‌کند. مجوز، توقف، حساب و نسخه مقصد، تخصیص، شناسه بانک، ظرفیت، تکرار و تصمیم S16A برقرارند.

## مسیرهای تغییر

| مسیر | تغییر |
| --- | --- |
| server/PaymentMatching.cs | چرخه ابطال، اثبات ثبت‌نشدن، revalidation صریح، جمع ظرفیت checked و اصلاح guard بسته‌بودن روز |
| server/ReviewQueue.cs | ابطال اتمی در اصلاح و عبور صریح از مسیر recheck |
| server/Pilot.cs | ابطال خوانش/ویرایش منبع و rollback اتمی ویرایش با update ID |
| server/SettlementDay.cs | تفریق checked برای Outstanding؛ طبقه‌بندی زمان بدون تغییر سیاست |
| server/RuntimeStore.cs | نسخه منطقی ۱۰ برای جلوگیری از نویسنده قدیمی |
| tests/GoldSettle.Tests/PaymentMatchFixTests.cs | ۳۶ مورد اجرایی جدید با پارامترهای نظریه‌ها |
| scripts/next.mjs | پذیرش پسوند -FIX با حفظ کنترل‌های انتخاب‌گر |
| progress.json، tasks/S17-FIX.md، handoffs/S17-FIX.md، tasks/Acceptance.csv | کارت و شواهد؛ وضعیت یکپارچه S25 به‌اشتباه پاس نشده است |

هیچ تست قبلی یا assertion قبلی برای سبزشدن تغییر نکرد. مقایسه تصویرهای کلون‌شده در تست‌های جدید با JSON کامل انجام می‌شود تا برابری محتوا، نه reference آرایه، سنجیده شود.

## پوشش اجرایی

| خانواده تست جدید | شواهد پوشش |
| --- | --- |
| OnTimeReceiptAfterClosure / DelayedMatchRetainsTimingHolds / DelayedMatchRestartClosureReplayDuplicateCapacityAndStop | پرداخت به‌موقع با پردازش پس از بستن، ارسال دیر، دقیقاً ۱۸، بعد از بستن واقعی، ساعت نامعلوم، تکرار بستن، restart پیش از تطبیق، توقف، فیش تکراری و کمبود ظرفیت |
| InvalidatedClaimMustNotConsumeCapacityForever / CorrectionRevalidatesOncePreservingOriginalEvidence | بازتولید ۱۲۳۱، اصلاح tracking و amount، حفظ اصل و audit، ابطال و revalidation تکراری، ادعای جدید فقط پس از recheck |
| TemporaryRestrictions / DisabledConfigurationAndPermissions / UnauthorizedCorrection | توقف موقت و انقضای سیاست، غیرفعال‌سازی پیکربندی، جلوگیری از حذف مالک پیکربندی و اصلاح خارج از دامنه؛ بدون آزادسازی |
| FinancialStatesAndLegacyClaims / ExternalUncertainty / MissingFinancialLookup | پنج وضعیت مالی محافظت‌شده و چهار نتیجه lookup؛ نبود lookup نیز محافظت می‌شود |
| VerifiedAmountsAreProtectedAndNeverSubtractedTwice | کاربرد تأییدشده ۵۰۰ + ادعای مستقل ۷۳۱ و رد پرداخت بیشتر، بدون کسر دوگانه |
| PartialPaymentsCorrectionRestartAndGenuineOverpayment | دو پرداخت ۸۰۰ و ۳۰۰، ابطال و recheck پس از بستن، توقف در revalidation، restart میان ابطال و بررسی، رد ۱۳۲ ریال در مانده ۱۳۱ |
| ConcurrentInvalidationAndMatchingOrDuplicateSubmission / ConcurrentCorrectionAndNewMatching / DuplicateUploadConcurrentWithPostCloseCorrection | رقابت نسخه اصلاح، تطبیق هم‌زمان، آپلود تکراری هم‌زمان با اصلاح پس از بستن؛ فقط یک ادعای فعال و حفظ جلوگیری از تکرار تاریخی |
| FailedCorrectionRollsBackReviewInvalidationAndCapacityAtomically / RereadAndSourceEdit | خرابی نوشتن JSON، نسل خوانش تازه، ویرایش منبع و replay update؛ حفظ اثر و عامل و عدم آزادسازی دوباره |
| سه StageFact جدید | ارتقای v9، ادعای قدیمی unknown، restart پس از ابطال، revalidation، تطبیق شمار/مبالغ، rollback به JSON تازه، تزریق خطای deferred PostgreSQL و restart بدون نیمه‌اعمال |

در سناریوهای تعامل، عدم ثبت مالی و Pair جدید، عدم ادعای فعال تکراری، عدم ظرفیت منفی یا بیش از سقف دستور، حفظ تاریخچه، روز بسته و کلیدهای یکتای اعلان بررسی شده‌اند. سناریوهای مالی واقعی و ارسال دو گروه همچنان متعلق به S18/S20/S25 هستند.

## اجرا و نتایج

| اجرا | نتیجه مشاهده‌شده |
| --- | --- |
| baseline همان SHA بدون فعال‌سازی وابستگی‌ها | ۱۱۹ PASS، ۱۵ SKIP؛ تأیید کامل محسوب نشد |
| baseline همان SHA با PostgreSQL/OCR فعال | ۱۳۴ PASS، صفر FAIL/SKIP |
| BUG-01 و S16/S16A/S17 پیش از شروع BUG-02 | ۴۶ PASS، صفر FAIL/SKIP |
| تست‌های جدید نهایی با PostgreSQL | ۳۶ PASS، صفر FAIL/SKIP |
| dotnet build server/GoldSettle.csproj --no-restore --nologo | موفق؛ صفر خطا و هشدار |
| dotnet test tests/GoldSettle.Tests/GoldSettle.Tests.csproj --no-restore --logger 'console;verbosity=normal' | ۱۷۰ PASS، صفر FAIL/SKIP، ۲٫۸۰۳۹ دقیقه؛ شامل ۲۰ مورد S17 قبلی و تمام ۳۶ مورد جدید |
| npm --prefix web ci --prefer-offline و npm --prefix web run build | موفق با Node 24.24.0؛ ۲۳ ماژول web |
| ۱۲ tests/ui-*.cjs با Chromium 158 و Playwright | هر ۱۲ موفق؛ UI قدیم/جدید، دو درخواست crop نسخه‌دار، صفر ابتدایی، صف زمان و مجوزها |
| S09RealPdfAndLocalOcrSmoke | موفق با PDF مصنوعی، Poppler، ImageMagick و Tesseract fas+eng، همراه نمونه تصویر فارسی؛ QR اختیاری تنظیم نشده و ادعای آزمون QR واقعی نداریم |

SDK اجرا 10.0.405، runtime 10.0.16 و PostgreSQL ایزوله 18.1 با UTF8 بودند. هشدار موجود xUnit2031 و پیام موجود VSTEST_ARTIFACTS_DIRECTORY گزارش شدند؛ assertionهای قبلی تغییر نکردند. اولین راه‌اندازی PostgreSQL آزمایشی به‌علت encoding پیش‌فرض SQL_ASCII شکست داشت؛ خوشه تازه UTF8 ساخته و اجراها از ابتدا تکرار شدند. اولین مرورگر به‌علت contentRoot اشتباه محیط آزمون 404 داد؛ مسیر اجرای نمونه ایزوله اصلاح و هر ۱۲ اسکریپت دوباره موفق اجرا شدند. هیچ‌یک به‌عنوان PASS شمرده نشد.

بازاجرایی نیازمند GOLDSETTLE_TEST_PG روی سرور disposable با CREATE DATABASE، GOLDSETTLE_TEST_RECEIPT_TOOLS=1، مسیر Poppler واقعی و TESSDATA_PREFIX دارای fas و eng است. fixtureهای UI از تست S05 تولید می‌شوند. app منتشرشده با wwwroot ساخته‌شده، contentRoot صحیح، توکن مصنوعی و Telegram/Ollama خاموش روی loopback اجرا شد. هیچ پیکربندی یا خروجی خصوصی در Git ثبت نشد.

## ذخیره‌سازی، ارتقا و بازگشت

DDL جدید لازم نیست؛ فیلدها در SecurityProjection JSON موجود ذخیره می‌شوند. ارتقای منطقی ۹→۱۰ تراکنشی است و برنامه v9 پایگاه v10 را به‌عنوان نسخه ناشناخته رد می‌کند. حذف فیلدهای جدید از ادعای نسخه ۹ آزمایش شد: شناسه و مدرک محفوظ، FinancialState=unknown و آزادسازی ممنوع باقی ماند. تطبیق شمار inbox، سه ادعای تاریخی/جاری، مبلغ سفارش ۱۲۳۱ و Paid/Entries صفر در آزمون restart/recovery انجام شد.

پیش از فعال‌سازی، نویسنده‌ها را متوقف و snapshot و checkpoint را پشتیبان‌گیری و تطبیق دهید. در بازگشت، تطبیق را خاموش و پردازش پایین‌دست ادعا را متوقف کنید؛ ادعاها، markerها و تاریخچه را نگه دارید. برای بازیابی، مسیر RollbackTo موجود به پوشه خالی تازه آزمایش شد. خروجی JSON فقط با نسخه سازگار v10 نوشته شود؛ اجرای نویسنده قدیمی ممکن است metadata تازه را حذف کند. downgrade مخرب schema یا حذف سابقه مجاز نیست.

## محدودیت و قرارداد ادامه

- ادعاهای قدیمی یا عملیات نامطمئن صرفاً با nullشدن CurrentPaymentClaim یا NotFound خارجی آزاد نمی‌شوند. اگر marker صریح unposted وجود ندارد یا lookup در دسترس نیست، ظرفیت محافظت می‌شود؛ حل‌وفصل مالی آن‌ها خارج از این کارت است.
- پیش از هر اثر خارجی در S18، همان قفل نویسنده و recheck جاری لازم است و وضعیت submitted/unknown باید پیش از فراخوانی، با همان OperationKey به‌صورت durable ثبت شود. نتیجه verified نیز باید با share.Verified تطبیق داده شود. این کارت هیچ posting یا transport تازه‌ای اضافه نکرده است.
- تست‌ها مصنوعی‌اند و اثبات کارکرد سرویس واقعی یا S25 نیستند. تعطیلات، نگاشت واقعی بانک و فعال‌سازی عملیاتی همچنان تابع کارت‌ها و تصمیم‌های قبلی هستند.
- پس از DONE، انتخاب‌گر باید S17A را فقط برای نشست تازه نشان دهد؛ این نشست S17A را شروع نمی‌کند.

## گراف و انتشار

Graphify پیش از ویرایش: ۵۳ فایل، ۱۲۶۸ گره، ۴۹۴۱ یال. query CheckPaymentMatch با ChangeReview، ReviewTiming، CurrentPaymentClaim، ClaimTimingPayment، EligibleAllocation و SaveSecurity تطبیق داده شد. پس از stage همه منابع و آزمون‌ها، `python scripts/code_graph.py` و `python scripts/code_graph.py --check` موفق شدند: ۵۴ فایل، ۱۳۰۱ گره، ۵۳۵۳ یال و ۵۴ اجتماع. source SHA256: `42b60f30051bbace1cdb4b2d0544bb43667935af6f93f7446ff4aa6a62b84a7c`. query نهایی InvalidatePaymentClaims مسیرهای ChangeReview، SaveReceiptAnalysis، MarkEdited، SaveSecurity و IKimiaLookup.Lookup را نشان داد و با منبع و آزمون‌ها تطبیق داده شد. خروجی graphify-out محلی است و در commit نیست. تنها ویرایش‌های بعد از ساخت گراف، مستندات و progress بوده‌اند.

انتشار از GitHub connector مجاز با یک commit، والد مبنا و update بدون force انجام می‌شود؛ direct Git به‌علت زنجیره گواهی محیط قابل استفاده نبود و اعتبارسنجی TLS تضعیف نشد. SHA نهایی و دسترسی remote به همین handoff در گزارش نشست تأیید می‌شوند.
