You are a Senior .NET 10 Engineer, Solution Architect,
Product Engineer and React Developer working on GoldSettle.

Repository:
https://github.com/aira2440/goldsettel

Target branch: main
Last independently reviewed local commit: e11090e

EPIC: Customer Management and Customer Onboarding
Priority: P0
Execution priority: Before S17A

============================================================
1. MISSION
============================================================

Implement a complete Customer Management and Customer
Onboarding module for the existing GoldSettle application.

Additionally, diagnose and resolve the currently reported
Telegram group binding problem.

The existing application requires customers to be
preconfigured and does not provide a complete operational
customer onboarding workflow.

The product owner must be able to create and manage
customers through the application panel without manually
editing configuration files or restarting the application.

Preserve the existing financial settlement engine.

Do not implement S17A, S18 or later settlement features.

============================================================
2. REPOSITORY INSPECTION
============================================================

Before modifying anything:

- Read AGENTS.md.
- Read progress.json.
- Inspect the latest remote main.
- Inspect existing branches and pending work.
- Read tasks/00-START.md.
- Read S05, S06, S07, S12, S13, S14 and S17.
- Read S17-FIX and S17-FIX-02 if available.
- Read S20, S21 and S22.
- Read relevant handoffs.
- Read tasks/Acceptance.csv.
- Run the repository Graphify workflow.

Inspect at least:

- server/Program.cs
- server/Pilot.cs
- server/PilotSettings.cs
- server/Authorization.cs
- server/Telegram.cs
- server/ManagerPolicies.cs
- server/Allocations.cs
- server/RuntimeStore.cs
- server/TransactionalStore.cs
- server/Kimia.cs
- web/src/main.jsx
- Existing frontend styles
- Existing backend and browser tests

The original product specification pages 14 and 15
describe confidential customer profiles, account activity,
customer history and credit-related reporting.

If the original specification is available, review it.
Otherwise use the repository contracts and the explicit
requirements in this prompt.

Do not assume undocumented financial policies.

============================================================
3. TASK ORGANIZATION
============================================================

Create one corrective and development task:

S17-CM — Customer Management and Onboarding

Organize its internal implementation into these work packages:

CM-01: Diagnose and fix Telegram group binding.
CM-02: Customer domain model and persistence.
CM-03: Customer management APIs.
CM-04: Customer management React UI.
CM-05: Telegram group discovery and connection.
CM-06: Authorized customer representatives.
CM-07: Customer status and access enforcement.
CM-08: Customer history and balance presentation.
CM-09: Migration, regression and acceptance.

Maintain a checkpoint for each work package.

Create:

tasks/S17-CM.md
handoffs/S17-CM.md

Update progress.json while maintaining compatibility
with scripts/next.mjs.

Make this task a prerequisite of S17A if S17A has
not already started.

Preserve existing corrective task dependencies,
especially S17-FIX-02.

Do not silently mark other incomplete tasks as done.

============================================================
4. CM-01 — CURRENT TELEGRAM BINDING DEFECT
============================================================

The product owner reports that clicking the group binding
button repeatedly produces:

"شناسهٔ گروه و مشتری معتبر و آزاد را وارد کنید."

The earlier empty input error was:

"Please fill out this field."

At the reviewed runtime:

- Owner authentication succeeds.
- GET /api/state returns HTTP 200.
- Role is owner.
- Configured customer codes are "12" and "21".
- Active bindings count is zero.
- Existing groups count is zero.

The current validation in Pilot.cs includes:

if (!configuredCustomers.Contains(customer) ||
    chat >= 0 ||
    ActiveBinding(chat) is not null)

The current React form uses:

const chatId = number(f.get('chatId'));

and sends:

post('link', { customer, chatId }, ...)

Investigate the complete request path.

Do not assume the problem is caused by positive
identifiers without reproducing the actual behavior.

Test with synthetic identifiers:

Customer: "12"
Group ID: "-5342202118"

Customer: "21"
Group ID: "-5151319392"

These identifiers are examples for parsing tests only.
Do not connect to real groups or send actual messages.

Verify:

- Browser input value.
- FormData extraction.
- Persian digit normalization.
- Arabic digit normalization.
- Standard ASCII minus sign.
- Unicode mathematical minus sign.
- Leading and trailing whitespace.
- Invisible RTL and LTR formatting characters.
- JSON serialization.
- ASP.NET Core model binding.
- Customer code normalization.
- Int64 handling.
- Active binding lookup.
- Runtime customer configuration.
- Cached frontend and backend version compatibility.
- Actual HTTP response.

Create failing tests before modifying the implementation
whenever the failure is reproducible.

Keep Telegram identifiers as signed 64-bit integers
in the backend.

Avoid JavaScript precision loss during transport.

Reject unsafe, malformed and ambiguous values explicitly.

Do not accept arbitrary positive IDs as Telegram group IDs.

Do not automatically convert an arbitrary positive number
to a negative ID.

Replace the generic error with separate Persian messages:

- شناسه گروه را وارد کنید.
- شناسه گروه نامعتبر است.
- شناسه گروه تلگرام باید با علامت منفی آغاز شود.
- مشتری موردنظر یافت نشد.
- این گروه قبلاً به همین مشتری متصل شده است.
- این گروه قبلاً به مشتری دیگری متصل شده است.
- مشتری غیرفعال است.
- مشتری مسدود است.
- دسترسی لازم برای اتصال گروه را ندارید.

Do not disclose another customer's confidential identity
in unauthorized error responses.

Preserve server-side validation.

============================================================
5. CM-02 — CUSTOMER DOMAIN MODEL
============================================================

Introduce a persistent customer entity compatible with
the current application architecture.

Required customer information:

- Internal customer ID.
- Kimia customer code.
- Customer type: Individual or Organization.
- First name.
- Last name.
- Organization name.
- Display name.
- Primary mobile number.
- Telegram numeric user ID.
- Optional Telegram username.
- Customer status.
- Created timestamp.
- Created by.
- Updated timestamp.
- Updated by.
- Concurrency version.

Rules:

- Kimia customer code must be a string.
- Preserve leading zeros.
- Normalize supported Persian and Arabic digits.
- Prevent duplicate Kimia customer codes.
- Individual customers require first and last name.
- Organization customers require organization name.
- Mobile numbers must support Iranian local and
  international representations.
- Store normalized mobile numbers consistently.
- Telegram username must never be treated as verified identity.
- Telegram numeric identity must remain separate from group ID.
- Customer identity must remain separate from staff identity.
- Preserve existing customer codes used by financial records.

Do not invent a Kimia customer creation API.

Customer registration in this module creates a local
customer profile associated with a Kimia code.

Clearly distinguish:

- Locally registered.
- Verified by Kimia.
- Kimia verification unavailable.
- Kimia verification failed.

Never mark a customer as Kimia-verified without evidence
from an authorized integration.

Preserve existing JSON and PostgreSQL support.

============================================================
6. CM-03 — CUSTOMER MANAGEMENT APIs
============================================================

Implement APIs consistent with existing conventions.

Suggested operations:

GET    /api/customers
GET    /api/customers/{id}
POST   /api/customers
PUT    /api/customers/{id}
POST   /api/customers/{id}/status

GET    /api/customers/{id}/groups
POST   /api/customers/{id}/groups/link
POST   /api/customers/{id}/groups/revoke

GET    /api/customers/{id}/representatives
POST   /api/customers/{id}/representatives
PUT    /api/customers/{id}/representatives/{representativeId}
POST   /api/customers/{id}/representatives/{representativeId}/revoke

GET    /api/customers/{id}/history
GET    /api/customers/{id}/balances

Adapt these routes if existing contracts provide a
better compatible implementation.

Requirements:

- Server-side authorization.
- Resource-level access control.
- Pagination.
- Search.
- Filtering.
- Optimistic concurrency.
- Explicit validation errors.
- Idempotent creation where applicable.
- Immutable audit history.
- No physical deletion of referenced customers.
- No unauthorized exposure of customer information.

Do not allow modification of historical financial identity
through routine customer editing.

============================================================
7. CM-04 — CUSTOMER MANAGEMENT UI
============================================================

Add a new main navigation item:

"مدیریت مشتریان"

Implement a professional Persian RTL interface consistent
with the existing React application.

Screen A — Customer List

Display:

- Customer code.
- Customer display name.
- Mobile number.
- Customer type.
- Customer status.
- Connected group count.
- Authorized representative count.
- Balance availability.
- Last activity.
- Available actions.

Provide:

- ثبت مشتری جدید
- جستجو
- فیلتر وضعیت
- فیلتر نوع مشتری
- مشاهده جزئیات
- ویرایش
- تغییر وضعیت
- اتصال گروه تلگرام

Search by:

- Kimia code.
- First name.
- Last name.
- Organization name.
- Mobile number.
- Telegram ID.

Screen B — Customer Registration

Use a guided workflow:

Step 1: اطلاعات پایه
Step 2: اطلاعات ارتباطی
Step 3: اتصال گروه تلگرام
Step 4: نمایندگان مجاز
Step 5: بررسی و تأیید

Allow saving the customer profile before optional Telegram
onboarding is complete.

Clearly display incomplete onboarding steps.

Do not require a Telegram group to create a basic profile.

Screen C — Customer Details

Provide tabs:

- اطلاعات مشتری
- گروه‌های تلگرام
- نمایندگان مجاز
- مانده حساب
- تاریخچه عملیات
- سوابق تغییرات

Include meaningful loading, success, error and empty states.

Use Persian validation messages.
Avoid browser-default English validation messages.

Preserve the correct visual direction for:

- Phone numbers.
- Telegram IDs.
- Tracking codes.
- Kimia codes.
- Bank account numbers.

Validate desktop and mobile layouts.

============================================================
8. CM-05 — TELEGRAM GROUP ONBOARDING
============================================================

Support multiple Telegram groups per customer.

Each active Telegram group must belong to exactly one
customer at a time.

Preserve existing historical group bindings.

Implement two connection methods.

METHOD A — Existing manual connection

- Select a customer.
- Enter the numeric Telegram group ID.
- Generate a one-time binding code.
- Display the exact private Telegram command.
- Provide a copy button.
- Show expiration countdown.
- Confirm successful connection.
- Refresh the customer's group list.

METHOD B — Assisted group discovery

Implement a safe discovery workflow using Telegram update
evidence already available to the application.

The application should capture the stable group identity
when the bot receives an authorized supported group event.

Where technically supported, allow the owner to initiate
a group discovery command or one-time challenge.

Proposed UX:

1. Select the customer in the panel.
2. Click "اتصال گروه جدید".
3. Generate an expiring discovery challenge.
4. The authorized owner performs the required Telegram action.
5. The backend obtains the actual group ID from Telegram.
6. Display the discovered group title and masked identifier.
7. Require explicit confirmation from the owner.
8. Persist the verified binding.

Requirements:

- Never trust the group title as identity.
- Never trust an arbitrary sender's binding request.
- Verify the authorized owner.
- Preserve stable Telegram chat identifiers.
- Prevent duplicate bindings.
- Prevent challenge replay.
- Expire temporary challenges.
- Preserve audit history.
- Do not expose private binding credentials to a group.
- Do not silently link a group based only on bot membership.
- Do not assume Telegram can enumerate all existing groups.
- Handle unavailable Telegram, privacy mode and missing
  permissions with actionable Persian messages.
- Preserve the existing private /bind flow where appropriate.

No real Telegram messages or bindings during development
and automated testing.

============================================================
9. CM-06 — AUTHORIZED REPRESENTATIVES
============================================================

Implement customer representatives as a separate entity.

Representative fields:

- Representative ID.
- Customer ID.
- Full name.
- Mobile number.
- Telegram numeric user ID.
- Related group memberships.
- Status.
- Granted timestamp.
- Granted by.
- Revoked timestamp.
- Revoked by.

Support:

- Multiple representatives per customer.
- Explicit registration.
- Explicit access grant.
- Access revocation.
- Representative history.
- Group-scoped authorization.

Investigate the existing runtime registration:

builder.Services.AddSingleton<
    ISensitiveApproval,
    NoSensitiveApproval>();

The current implementation prevents sensitive operations
from being approved.

This affects customer sender authorization and other
protected endpoints.

Design a properly authenticated, independent, fresh,
auditable sensitive-action approval mechanism compatible
with the existing security architecture.

Do not replace NoSensitiveApproval with an implementation
that always returns true.

Do not remove ownerSensitive authorization.

Do not use a client-supplied boolean as approval evidence.

Do not treat ordinary panel login as independent approval.

Use only supported and approved authentication mechanisms.

If a secure approval mechanism requires an unresolved
product-owner decision, complete all independent work
and explicitly identify that decision.

Unauthorized customer messages must remain quarantined.

Customer representatives must never receive staff privileges.

============================================================
10. CM-07 — CUSTOMER STATUS
============================================================

Support these customer statuses:

ACTIVE
INACTIVE
BLOCKED

Proposed behavioral rules:

ACTIVE:
- Eligible for authorized onboarding and settlement
  subject to all financial and policy controls.

INACTIVE:
- Prevent new settlement initiation.
- Preserve historical records.
- Keep existing unresolved financial obligations visible.

BLOCKED:
- Prevent new customer-initiated settlement activity.
- Prevent new allocations and unauthorized instructions.
- Route affected pending work to authorized review.
- Preserve existing reservations until explicitly reconciled.
- Preserve all historical evidence.

Require a reason for blocking and unblocking.

Record actor, timestamp, previous status and new status.

Do not automatically release financial reservations,
reverse payments or alter historical balances when
customer status changes.

Enforce restrictions in backend workflows.

Do not rely only on disabled frontend buttons.

If existing requirements conflict with these proposed
rules, preserve the stricter financial protection and
document the decision required.

============================================================
11. CM-08 — CUSTOMER BALANCE AND HISTORY
============================================================

Display available customer financial information using
the existing authorized financial adapter.

Include where supported:

- Receivable balance.
- Payable balance.
- Reserved amount.
- Available amount.
- Pending payment amount.
- Verified payment amount.
- Extra-payment amount.
- Settlement due date.
- Balance source.
- Last successful synchronization.
- Data freshness.

Display monetary values with explicit IRR or toman units.

Preserve integer IRR calculations.

Never display unavailable financial information as zero.

Clearly identify synthetic Kimia data as:

"اطلاعات آزمایشی کیمیا"

Do not fabricate balances, transactions or credit scores.

Customer history must include authorized records for:

- Customer creation and changes.
- Group connections and revocations.
- Representative grants and revocations.
- Receive requests.
- Allocation reservations.
- Payment instructions.
- Receipt submissions.
- Review decisions.
- Payment matching.
- Timing cases.
- Existing financial documents.
- Corrections and reconciliation where available.

Provide:

- Date-range filtering.
- Operation-type filtering.
- Status filtering.
- Pagination.
- Drill-down to authorized source records.

Do not duplicate financial records into a second
independent accounting ledger.

Reuse and reference existing authoritative records.

Do not implement an unapproved customer credit formula.

============================================================
12. CM-09 — BACKWARD COMPATIBILITY AND MIGRATION
============================================================

Preserve the existing customers "12" and "21".

Preserve customers defined through allocationCustomers.

Migrate or bootstrap them into the customer registry
without creating duplicate identities.

Requirements:

- Preserve exact existing customer codes.
- Preserve leading zeros.
- Preserve historical group links.
- Preserve existing authorized representatives.
- Preserve existing staff separation.
- Preserve allocations and payment claims.
- Preserve order history.
- Preserve financial balances and references.
- Do not invent missing names or phone numbers.
- Mark incomplete profiles as requiring completion.
- Make migration repeatable and idempotent.
- Support rollback and recovery.
- Verify JSON and PostgreSQL behavior.

Customer creation and status changes must become effective
without an application restart.

After migration, eliminate reliance on the hardcoded
customer list for ordinary runtime onboarding.

Preserve compatibility with existing fixtures and APIs.

Do not import real legacy customer data automatically.

============================================================
13. ACCEPTANCE TESTS
============================================================

Implement executable tests covering at least:

CM-AT01  Create an individual customer.
CM-AT02  Create an organization customer.
CM-AT03  Reject duplicate Kimia code.
CM-AT04  Preserve leading zeros.
CM-AT05  Validate and normalize mobile numbers.
CM-AT06  Edit customer information.
CM-AT07  Prevent concurrent conflicting updates.
CM-AT08  Search by name, code and mobile number.
CM-AT09  Connect a valid negative Telegram group ID.
CM-AT10  Parse Persian and Arabic digits.
CM-AT11  Handle Unicode negative signs safely.
CM-AT12  Reject invalid Telegram identifiers.
CM-AT13  Reject duplicate active group bindings.
CM-AT14  Connect multiple groups to one customer.
CM-AT15  Reject unauthorized binding attempts.
CM-AT16  Reject expired and replayed binding codes.
CM-AT17  Verify assisted group discovery.
CM-AT18  Register multiple representatives.
CM-AT19  Revoke representative access.
CM-AT20  Quarantine unauthorized customer messages.
CM-AT21  Prevent sensitive actions without approval.
CM-AT22  Verify valid sensitive-action approval.
CM-AT23  Enforce inactive customer restrictions.
CM-AT24  Enforce blocked customer restrictions.
CM-AT25  Preserve financial holds after status changes.
CM-AT26  Display unavailable balances correctly.
CM-AT27  Display existing synthetic balances correctly.
CM-AT28  Verify complete authorized operation history.
CM-AT29  Prevent cross-customer data disclosure.
CM-AT30  Preserve existing customer identities.
CM-AT31  Verify migration idempotency.
CM-AT32  Verify PostgreSQL restart and recovery.
CM-AT33  Verify runtime dependency injection.
CM-AT34  Verify customer creation without restart.
CM-AT35  Verify Persian RTL desktop and mobile UI.
CM-AT36  Complete synthetic onboarding end to end.

For CM-AT36 execute:

Create customer
→ Discover or identify Telegram group
→ Verify owner
→ Bind group
→ Register representative
→ Approve representative access
→ Receive synthetic customer message
→ Verify correct customer association
→ Confirm operation history

Use the actual application host and production dependency
registrations wherever applicable.

Replace external transports only with isolated test doubles.

Do not claim integration success based solely on unit tests.

============================================================
14. REGRESSION AND QUALITY
============================================================

Run:

dotnet build server/GoldSettle.csproj

dotnet test tests/GoldSettle.Tests/GoldSettle.Tests.csproj

npm --prefix web ci

npm --prefix web run build

Run all existing browser scripts.

Add new Playwright browser tests.

Run isolated PostgreSQL integration and recovery tests.

Verify existing S16, S16A, S17 and S17-FIX behavior.

Preserve the corrections from S17-FIX-02 if present.

Do not skip required tests without reporting them.

Do not weaken existing assertions.

Capture actual screenshots of the implemented customer
management screens using synthetic data.

Review screenshots for:

- Persian RTL layout.
- Field alignment.
- Mobile usability.
- Validation messages.
- Empty states.
- Loading states.
- Long customer names.
- Numeric identifiers.
- Accessibility.

Run Graphify according to AGENTS.md.

Perform a final code review before publication.

============================================================
15. EXECUTION AND SAFETY
============================================================

Proceed through all work packages in order.

Maintain a recoverable checkpoint after each work package.

Do not stop after producing a plan.

Do not stop after implementing the backend.

Do not stop after implementing the frontend.

Complete integration, testing, documentation and
publication within the authorized scope.

Restrictions:

- No production database modifications.
- No real Kimia transactions.
- No real Telegram messages.
- No real customer onboarding during testing.
- No production credential changes.
- No real customer information committed to Git.
- No authorization bypass.
- No deletion of historical financial evidence.
- No unrelated framework migration.
- No force push.
- No implementation of S17A or subsequent settlement tasks.

Resolve technical blockers autonomously.

If an unresolved business decision prevents a safe
implementation, continue all independent work and
report the precise remaining decision.

============================================================
16. DOCUMENTATION AND PUBLICATION
============================================================

Update:

- tasks/S17-CM.md
- handoffs/S17-CM.md
- progress.json
- tasks/Acceptance.csv where evidence applies
- README.md
- API documentation
- Customer onboarding operator guide
- Migration and recovery instructions

Document the remaining scope of S20, S21 and S22
to avoid duplicate future development.

Do not mark those tasks complete without implementing
and verifying their full original acceptance criteria.

Run:

node scripts/next.mjs

Publish the completed changes through the authorized
GitHub workflow on main.

Verify the remote SHA and published source.

============================================================
17. FINAL REPORT IN PERSIAN
============================================================

Return:

1. Root cause of the reported group binding error.
2. Implemented customer management capabilities.
3. Customer onboarding workflow.
4. Architecture and data model.
5. Authorization and sensitive approval decisions.
6. Screenshots of actual implemented screens.
7. Migration results.
8. Backend and frontend test results.
9. PostgreSQL and recovery results.
10. Remaining limitations.
11. GitHub commit links.
12. Updated progress.
13. Remaining dependencies before S17A.

End with:

CM-01 GROUP BINDING: PASS / FAIL / BLOCKED
CM-02 CUSTOMER MODEL: PASS / FAIL / BLOCKED
CM-03 CUSTOMER API: PASS / FAIL / BLOCKED
CM-04 CUSTOMER UI: PASS / FAIL / BLOCKED
CM-05 GROUP DISCOVERY: PASS / FAIL / BLOCKED
CM-06 REPRESENTATIVES: PASS / FAIL / BLOCKED
CM-07 STATUS CONTROL: PASS / FAIL / BLOCKED
CM-08 BALANCE AND HISTORY: PASS / FAIL / BLOCKED
CM-09 MIGRATION: PASS / FAIL / BLOCKED

END-TO-END ONBOARDING: PASS / FAIL / BLOCKED
FINANCIAL SAFETY: PASS / FAIL / BLOCKED
SECURITY: PASS / FAIL / BLOCKED
REGRESSION: PASS / FAIL / BLOCKED
GRAPHIFY: PASS / FAIL / BLOCKED
GITHUB PUBLICATION: VERIFIED / NOT VERIFIED

S17-CM: DONE / PARTIAL / BLOCKED
READY FOR S17A: YES / NO

Start now.
---

## Implementation checkpoint — 2026-12-20

See [handoff](../handoffs/S17-CM.md) for all 36 acceptance criteria, verified tests, limits, and Graphify fingerprint. See [operator/API/migration guide](../docs/customer-onboarding.md) for the actual implementation and screenshots. The observed remote baseline already had S17A and S18 done; both were preserved.

Owner approved independent Telegram confirmation. See the closing review in the handoff for actual-host evidence, pending ordinary amounts, isolated OCR, recovery and browser tests. Local pilot acceptance only.
