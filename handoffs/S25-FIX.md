# S25-FIX — اصلاح یافته‌های بازبینی کد (Batch A: F-01, F-02)

مبنای `main` برابر `f076151d05fd09ab30fb3d20f03bd9d144abaeb4` بود. این کارت خارج از `progress.json` است و طبق تصمیم مالک (۲۰۲۶-۱۲-۲۱) به‌صورت یک تسک مستقل از S26 اجرا شد. فقط یافته‌های Batch A پیاده‌سازی شدند؛ Batch B و C باز مانده‌اند و F-08 در ردیف کارهای معوق است.

## تغییرات

| فایل | تغییر |
| --- | --- |
| `server/ManagerPolicies.cs` | `EffectivePolicies` ابتدا بازهٔ فعال (`EffectiveFrom <= now < ExpiresAt`) را فیلتر می‌کند و سپس آخرین نسخه را برمی‌گزیند (`MaxBy(Version)`). سیاست کوتاه‌مدت تازه دیگر سیاست فعال قدیمی‌تر همان دامنه و اقدام را پنهان نمی‌کند. (F-02) |
| `server/SensitiveApproval.cs` | افزودن `CustomerApprovalAction.SplitApprove`؛ مسیر `POST /api/payment-splits/{paymentId}` برای `action:"approve"` دیگر به چالش عمومی `Panel` تبدیل نمی‌شود و `expectedVersion` و scope خود را نگه می‌دارد؛ stamp چالش بر وضعیت claim/پستینگ/گزارش‌ها؛ `CheckIntent` با `CanApproveSplit` و نسخهٔ پیشنهاد؛ `SplitApprove` در allowlist تأیید غیرمالک و لغو؛ `CustomerApprovalReceipt.Action` و تطبیق آن در `WithCustomerApproval`. (F-01) |
| `tests/GoldSettle.Tests/ManagerPolicyTests.cs` | آزمون جدید `S13NewerShortPolicyDoesNotHideOlderActiveStopPolicy`. |
| `tests/GoldSettle.Tests/PaymentSplitTests.cs` | آزمون جدید `S17SplitApprovalThroughTelegramProviderAppliesExactlyOnce` (جریان HTTP با `TelegramSensitiveApproval` واقعی: 403 → تأیید خصوصی اپراتور → 200 یک‌بار → replay 403 → گزارش مالک 403 → بدنهٔ بدون `expectedVersion` 400). |
| `tests/GoldSettle.Tests/PanelApprovalTests.cs` | حذف ردیف `payment-splits/{id}` از نظریهٔ عمومی `PanelWaitCancelAndExpiry`؛ آن مسیر دیگر چالش عمومی نمی‌سازد و آزمون اختصاصی بالا پوشش می‌دهد. |

## آزمون‌ها و دستورها

- `dotnet build server/GoldSettle.csproj --nologo` → موفق، ۰ هشدار، ۰ خطا در این تغییرات.
- `dotnet build tests/GoldSettle.Tests/GoldSettle.Tests.csproj --nologo` → موفق؛ تنها هشدار پیشین `xUnit2031` در `BaselineTests.cs:152`.
- `dotnet test tests/GoldSettle.Tests/GoldSettle.Tests.csproj --nologo --filter "FullyQualifiedName~S13|FullyQualifiedName~Split|FullyQualifiedName~CM_Approval|FullyQualifiedName~PanelForms|FullyQualifiedName~PanelWaitCancel|FullyQualifiedName~S18BPrivateApproval"` → **۳۹ قبول، ۰ شکست، ۲ skip** (دو آزمون PostgreSQL بدون `GOLDSETTLE_TEST_PG`).
- دو آزمون جدید به‌صورت مجزا: **۲ قبول، ۰ شکست**.
- اجرای کامل بدون `GOLDSETTLE_TEST_PG`: ۲۶۵ قبول، ۲۶ skip، ۲ شکست، که هر دو شکست (`S18FailedLocalCommitRecoversVerifiedExternalPairWithoutNewWriteEvenWhileStopped` و `S18V11UpgradeAtomicCorrectionAndRollbackPreserveNetAndHistory`) در `StageTests.StageSandbox` با نبود متغیر محیطی PostgreSQL (`Parameter 'Host'`) رخ می‌دهد و به این تغییرات مرتبط نیست؛ با محیط PostgreSQL دورریختنی باید دوباره اجرا شوند. آزمون‌های skipشده نیز در همین شرایط اجرا می‌شوند.

## Graphify

پیش از تغییر: ۱۹۹۸ گره / ۸۹۰۲ یال. پس از تغییرات و پیش از commit: ۲۰۰۲ گره / ۸۹۵۴ یال؛ `python scripts/code_graph.py --check` موفق با SHA256 منبع `a81a569a74d8180ceee5aa923e38deb5511ed80d9e45d717600135f0823faf21` روی ۱۰۰ فایل.

## مستندات همراه

- `docs/review/2026-12-21-code-review-fix-plan.md` — برنامهٔ کامل رفع F-01…F-09 و وضعیت به‌روز.
- `docs/review/2026-12-21-sonnet-implementation-spec.md` — مشخصات توسعهٔ آماده برای مدل Sonnet (Batch A انجام‌شده + T-MEM-1 تا T-MEM-3).
- `docs/review/2026-12-21-panel-member-ux-proposal.md` — پیشنهاد اولیهٔ UX.
- `docs/review/goldsettle-ux-mockup.html` — ماک‌آپ محلی دو گزینه برای هر فرم (باز کردن مستقیم در مرورگر).
- `docs/review/goldsettle-review-report.html` — گزارش مدیریتی محلی.

## تصمیم‌های مالک (۲۰۲۶-۱۲-۲۱)

- Batch A در تسک مستقل تصویب و اجرا شد؛ F-08 در backlog بماند.
- خروج عضو گروه فقط پرچم «نیازمند بررسی» می‌سازد (بدون لغو خودکار)؛ اپراتور اعلان و نمایش در UI می‌بیند.
- ربات برای ردیابی عضویت لازم نیست مدیر گروه باشد.
- نقش‌های قابل واگذاری از انتخاب‌گر اعضا فقط اپراتور و حسابدار.

## بازگشت

تغییر طرح پایگاه داده یا مهاجرت داده‌ای وجود ندارد. برای بازگشت، commit را برگردانید؛ هر دو یافته پیش از این تغییر مستقل بودند و آزمون‌های جدید رفتار اصلاح‌شده را مشخص می‌کنند.

## باقی‌مانده

- Batch B (F-03، F-04) و Batch C (F-05، F-06، F-07، F-09) در `docs/review/2026-12-21-code-review-fix-plan.md`.
- T-MEM-1 تا T-MEM-3 در Part 2 مشخصات Sonnet؛ نیازمند تصویب کارت پیش از اجرا. S26 همان کارت بعدی در `progress.json` است.
