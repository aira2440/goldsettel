# GoldSettle — Sonnet Implementation Spec (Batch A done + Approved UX Development)

- **Date:** 2026-12-21
- **Baseline SHA before this work:** `f076151d05fd09ab30fb3d20f03bd9d144abaeb4`
- **Audience:** Sonnet-class implementer. Follow this file literally; do not widen scope.
- **Companion files:**
  - `docs/review/2026-12-21-code-review-fix-plan.md` — full evidence + recipes for F-01…F-09
  - `docs/review/goldsettle-ux-mockup.html` — visual mockup of the two options per form (open in browser)
  - `docs/review/2026-12-21-panel-member-ux-proposal.md` — original proposal background

---

## Owner decisions (final, 2026-12-21)

| # | Question | Decision |
|---|---|---|
| 1 | Batch A (F-01, F-02) | **Approved** as a dedicated fix task separate from S26 — implementation included in this spec (Part 1, already applied) |
| 2 | F-08 performance | **Keep in backlog** — do not implement |
| 3 | Member leaves a group | **Only flag for review**; no auto-revoke. **Operator sees a notification and sees it in the UI** |
| 4 | Bot must be group admin for join/leave tracking | **No** — must work without admin rights |
| 5 | Roles assignable from the member picker | **Operator and Accountant only** |

---

## PART 1 — S25-FIX Batch A (implemented in this session)

Task id for handoff: `S25-FIX`. Status: **applied**, see `handoffs/S25-FIX.md`.

### 1.1 F-02 — policy window fix (done)

File: `server/ManagerPolicies.cs`, method `EffectivePolicies` (~line 187).

```csharp
private ManagerPolicy[] EffectivePolicies(PolicyScope scope, DateTimeOffset now) =>
    state.Policies.Where(policy => policy.Rule.Scope is { } own &&
        own.Customer == scope.Customer && own.Due == scope.Due &&
        (own.RequestId is null || own.RequestId == scope.RequestId) &&
        policy.Rule.EffectiveFrom <= now && policy.Rule.ExpiresAt > now)
        .GroupBy(policy => (policy.Rule.Scope, policy.Rule.Action))
        .Select(group => group.MaxBy(policy => policy.Version)!).ToArray();
```

Test: `tests/GoldSettle.Tests/ManagerPolicyTests.cs` → `S13NewerShortPolicyDoesNotHideOlderActiveStopPolicy`.

### 1.2 F-01 — split approval through the real Telegram approval adapter (done)

File: `server/SensitiveApproval.cs`:

1. `CustomerApprovalAction` gained `SplitApprove`.
2. `CustomerApprovalReceipt` gained `CustomerApprovalAction Action = CustomerApprovalAction.Panel`.
3. `AuthorizeAsync`: split routes (`CustomerApprovalScope(SplitReport)` + `PanelOperation`) keep their own scope:
   - `action == "approve"` → `SplitApprove`; `action == "report_non_payment"` → `SplitReport`; anything else rejected; `expectedVersion` mandatory (≥ 1); `paymentId` route value parsed as the intent's `CustomerId`. Panel routes without a scope still use `Panel` with `expectedVersion = 0`.
4. `ApprovalStamp`: `SplitApprove` uses the same claim/postings/reports stamp as `SplitReport`.
5. `CheckIntent`: `SplitApprove` requires `CanApproveSplit(actor)` and `Proposals[^1].Version == expectedVersion`; `SplitReport` requires `CanReportNonPayment` as before.
6. `ConfirmCustomerApproval` + `CancelPanelApproval`: `SplitApprove` added to the non-owner allowlist.
7. `ConsumeCustomerApproval` returns the action; `WithCustomerApproval` compares `receipt.Action` to the endpoint's scope action (accepting `SplitApprove` as `SplitReport`'s action) and checks `ApprovalStamp(id, receipt.Action)`.

Tests:
- New: `tests/GoldSettle.Tests/PaymentSplitTests.cs` → `S17SplitApprovalThroughTelegramProviderAppliesExactlyOnce` (403 challenge start, operator private `/approve`, changed body 403, exact body 200 `split_approved`, replay 403, owner report 403, missing `expectedVersion` 400).
- Changed: `tests/GoldSettle.Tests/PanelApprovalTests.cs` — removed the `payment-splits/{id}` row from the generic `PanelWaitCancelAndExpiry` theory (that route no longer falls back to a generic panel challenge; the dedicated test above covers it).

### 1.3 Verification record

- `dotnet build server/GoldSettle.csproj --nologo` → 0 warnings, 0 errors.
- `dotnet build tests/GoldSettle.Tests/GoldSettle.Tests.csproj` → 1 pre-existing warning (`BaselineTests.cs:152` xUnit2031), 0 errors.
- `dotnet test --filter "FullyQualifiedName~S13|FullyQualifiedName~Split|FullyQualifiedName~CM_Approval|FullyQualifiedName~PanelForms|FullyQualifiedName~PanelWaitCancel|FullyQualifiedName~S18BPrivateApproval"` → **39 passed, 0 failed, 2 skipped** (PostgreSQL-only tests skipped without `GOLDSETTLE_TEST_PG`).
- Full-suite result: see `handoffs/S25-FIX.md`.

### 1.4 Remaining Batches (approved but NOT yet implemented — separate commits)

Follow `docs/review/2026-12-21-code-review-fix-plan.md` sections:
- **Batch B:** F-03 (append-only dossier audit + skip while `RecoveryHeld`), F-04 (contiguous ID validation on JSON load and `LegacyStage.Import`).
- **Batch C:** F-05 (60 s per-(chat,sender) denial/quarantine throttle), F-06 (constant-time `TryOwn`), F-07 (`AddOfflineSample` uses `clock`), F-09 (`deploy/settings.example.json` `mockPostingEnabled: false` + README note).
- **F-08:** backlog, out of scope.

---

## PART 2 — Member discovery and role assignment (approved UX, to implement)

Split into three cards; one commit/handoff each. `S26` stays next in `progress.json`; these cards are added to the backlog only when the owner places them.

### 2.1 T-MEM-1 — Observation model, `chat_member` intake, schema v14

**Files:** `server/Authorization.cs` (SecurityProjection), `server/Pilot.cs`, `server/Telegram.cs`, `server/RuntimeStore.cs`, `server/TransactionalStore.cs` (LegacyStage), `deploy/README.md` (schema note), tests.

#### Records (append to `server/Authorization.cs` or a new partial file `server/GroupMembers.cs`)

```csharp
sealed record GroupMemberObservation(
    long ChatId, long UserId, string? FirstName, string? LastName, string? Username, bool IsBot,
    string Source,                     // "message" | "chat_member" | "admin" | "enrollment" | "legacy_grant"
    DateTimeOffset FirstSeen, DateTimeOffset LastSeen,
    DateTimeOffset? JoinedAt, DateTimeOffset? LeftAt,
    int MessageCount,
    string Status,                     // "present" | "left" | "unknown"
    DateTimeOffset? FlaggedAt = null, DateTimeOffset? AcknowledgedBy = null, DateTimeOffset? AcknowledgedAt = null);

sealed record GroupMemberEvent(
    Guid Id, long ChatId, long UserId, string Kind,   // "joined" | "left"
    DateTimeOffset At, long? AcknowledgedBy = null, DateTimeOffset? AcknowledgedAt = null);
```

`SecurityProjection` (positional record, `server/Authorization.cs:12-18`) gets two trailing optional parameters:
```csharp
List<GroupMemberObservation>? GroupMembers = null, List<GroupMemberEvent>? GroupMemberEvents = null
```
(append at the very end so existing JSON deserializes). `PilotState` gets `public List<GroupMemberObservation> GroupMembers { get; init; } = []; public List<GroupMemberEvent> GroupMemberEvents { get; init; } = [];`.

#### Persistence

- `RuntimeStore.CurrentSchemaVersion` 13 → **14**. No DDL: both lists live in `Checkpoints.SecurityProjection`. `Restore`/`Save`/`LegacyStage.Import` must pass the new lists (null-safe `projection?.GroupMembers ?? []`).
- Startup migration: `BootstrapMemberObservations()` in `Pilot` constructor after `BootstrapRepresentatives()`: for every `Group` member, `staff` account with a bound group, `CustomerProfile.TelegramUserId`, and `Representative` membership, add/merge an observation with `Source = "legacy_grant"`, `Status = "present"`, `FirstSeen = clock.GetUtcNow()`. Idempotent by `(ChatId, UserId)`. Also ensure every `ActiveBinding` chat has its `Group` row (as today).
- Version test: loading a v13 store with v14 code upgrades the checkpoint to 14 and keeps every row; restart is idempotent.

#### Telegram intake (`server/Telegram.cs`)

1. `Poll()` (`Telegram.cs:270-273`): `allowed_updates = new[] { "message", "edited_message", "chat_member", "my_chat_member" }`.
2. In `Handle()` (`Telegram.cs:327`), **before** the `message/edited_message` extraction:
   ```csharp
   if (update.TryGetProperty("chat_member", out var memberUpdate)) { pilot.RecordChatMember(memberUpdate); return ("member-update", null); }
   if (update.TryGetProperty("my_chat_member", out memberUpdate)) { pilot.RecordChatMember(memberUpdate); return ("member-update", null); }
   ```
   No reply is sent. `CaptureTelegram` still seals the raw envelope and commits once.
3. In the "received" branch of `Handle` (where `AddIncoming` is called): also call `pilot.ObserveSender(chat, user, firstName, lastName, username, isBot)` (source `"message"`). Also call it for senders that get quarantined (the observation itself grants nothing; it only makes them visible in the picker with `Status = "present"`).
4. `Pilot.RecordChatMember(JsonElement chatMember)` (in `server/GroupMembers.cs`):
   - `chat.id` must be a connected group: `ActiveBinding(chatId) is not null` (otherwise ignore — return without changes).
   - `from`/`new_chat_member.user` must not be a bot and `userId > 0`.
   - Status mapping: `status in ("member","administrator","creator","restricted")` → `present`; `("left","kicked")` → `left`.
   - On transition present→left: set `Status="left"`, `LeftAt=now`, `FlaggedAt=now`, **do not touch** `Group.Roles`, `Group.Members`, `Representatives`, `Staff`, or `CustomerProfiles`. Append `GroupMemberEvent(Guid.NewGuid(), chatId, userId, "left", now)`. Log `Log("group_member", chatId, null, $"user={userId};kind=left")`.
   - On transition left/unknown→present: set `Status="present"`, `JoinedAt=now`, `LeftAt=null`, `AcknowledgedAt=null`, `AcknowledgedBy=null`, `FlaggedAt=null`; append event `"joined"`; log.
   - Same status → only update names/`LastSeen`.
   - `ObserveSender(...)`: upsert observation (never change `Status` from `left` on a plain message? If a user posts a message they are present — set `present` and clear `LeftAt` only through a `joined` event when previous Status was `left`; simplest: message from a `left` observation flips to `present` + `"joined"` event). Update `MessageCount++`, `LastSeen=now`, names, `Source` stays first source of creation.
   - Must run inside the `capturing` boundary (it is called from `Handle` only) so the single Save commits observation + event + envelope atomically. Never call `Save()` directly from these methods.
5. No admin requirement: if Telegram never sends `chat_member` (bot not admin), senders are still observed from messages and via `/member` enrollment.

#### `/member <code>` enrollment fallback

- In-memory dictionary `memberEnrollments` (like `links`): `code → (ChatId, Expires)`; one-use; 5 minutes; created by `Pilot.StartMemberEnrollment(ownerActor, chatId)` (owner-only, chat must have `ActiveBinding`). Store the code only as it is short-lived in memory, same pattern as `LinkChallenge`.
- `Telegram.Handle` private branch (next to `/bind`):
  ```csharp
  if (command.Length == 2 && command[0] == "/member" && pilot.EnrollMember(user, command[1].Trim(), firstName, lastName, username))
      return ("command", "عضویت شما برای بررسی مالک ثبت شد.");
  ```
  `Pilot.EnrollMember` checks the code exists, not expired, chat bound, then records observation `Source="enrollment"`, `Status="present"` (inside `capturing`), removes the code; **grants nothing**.
- Privacy/robustness: ignore `edited_message` for `/member`; ignore forwarded messages (`forward_origin`/`forward_date`/`via_bot` present) like `/approve`.

#### Regression tests (T-MEM-1)

In a new `tests/GoldSettle.Tests/GroupMemberTests.cs` (partial `BaselineTests`, reuse `Sandbox`, `FakeTelegram`, `Update`):

1. `TMEM_ChatMemberJoinLeaveObservesFlagsWithoutRevokingAccess`
   - Setup: operator `op` already has `Allow(OwnerAccount, Group21, op.TelegramId, StaffRole.Operator)`; enqueue a `chat_member` update (present→ member) for a new synthetic user `777001`; assert observation created with `present`, event `joined`; then enqueue `left` update; assert `Status="left"`, `FlaggedAt` set, one `left` event; assert `Group.Roles` and `Staff` untouched (role still assigned).
2. `TMEM_SenderObservationDoesNotGrantRoleOrSenderAccess` — message from non-member inside Group21 in the allowed sender flow → observation exists, `SenderDisposition` unchanged for unauthorized sender, no `group.Roles` entry.
3. `TMEM_UnconnectedChatAndBotSenderIgnored` — `chat_member` for chat `-999999` (no binding) and for a bot user produce no observation/event.
4. `TMEM_EnrollmentChallengeOneUseAndGrantsNothing` — code from `StartMemberEnrollment`; `/member code` in private → observation + reply; repeat → rejected; no role changed; expired clock → rejected.
5. `TMEM_V13UpgradeAddsEmptyObservationsAndKeepsData` (JSON mode) and with `GOLDSETTLE_TEST_PG` (`[StageFact]`) for the relational path.
6. Existing `S02` / `S06` tests must stay green — `chat_member` updates do not break `message` handling.

### 2.2 T-MEM-2 — Owner/operator APIs (plaintext endpoints)

**Files:** `server/GroupMembers.cs` (new partial), `server/Program.cs` (routes), tests.

#### Endpoints (all under `/api`, authenticated via existing bearer)

| Route | Access | Behaviour |
|---|---|---|
| `GET /api/groups/{chatId}/members?search=&status=&page=1&pageSize=25` | `PanelAccess(false, Owner, Operator)` | Owner: any connected group; Operator: only if `HasRole(actor, chatId)`; else 403. Returns `{ chatId, refreshedAt?, items: [{ userId, firstName, lastName, username, isBot, status, source, firstSeen, lastSeen, joinedAt, leftAt, messageCount, flaggedAt, role (group role name/null), staffRole (global role/null), customerId?, customerCode?, representativeStatus?, senderAccess: bool }], total, note }`. `note` explains the observation-only coverage. Sort: present first, then left, then name. `chatId` is `long` (negative). |
| `POST /api/groups/{chatId}/members/refresh` | Owner | Calls `telegram.Call("getChatAdministrators", new { chat_id = chatId }, ct)` and merges returned admins as observations `Source="admin"`, `Status="present"`, `IsBot=false`. Telegram failure → `PilotException` (400) with a safe message; never throws 500. Also re-scans `TelegramEnvelopes` for senders already stored. |
| `POST /api/groups/{chatId}/members/{userId}/role` | `ownerSensitive` + `PanelOperation("تعیین نقش عضو")` | Body `{ role: 1|2|null }` (`StaffRole.Operator=1`, `Accountant=2`; `null` = remove). **Reject Manager/Support/Owner with 400** (`PilotException`), enforce in `Pilot.AssignMemberRole`. Calls `Allow(Actor(ctx), chatId, userId, role)` through `WithPanelApproval(context, …)`. |
| `POST /api/groups/{chatId}/members/{userId}/sender-access` | `ownerSensitive` + `PanelOperation("دسترسی فرستنده")` | Body `{ enabled: bool }`. Calls `SetCustomerSender` through `WithPanelApproval(context, …)`. |
| `GET /api/member-events?unacknowledged=true` | `PanelAccess(false, Owner, Operator)` | Events for groups the actor can read (owner: all; operator: groups where `HasRole(operator, chatId)`), newest first, each with `id, chatId, userId, displayName, kind, at, acknowledgedAt, acknowledgedBy`. |
| `POST /api/member-events/{id:guid}/ack` | `PanelAccess(false, Owner, Operator)` | Group-scoped like above; sets `AcknowledgedAt`/`AcknowledgedBy` to actor; idempotent; 403 if out of scope. |
| `POST /api/groups/{chatId}/members/{userId}/customer-link` | Owner | Body `{ customerId: guid, expectedVersion? }` — calls existing `EditCustomer` logic to set `TelegramUserId` only (keeps other fields; requires `expectedVersion == profile.Version`). Return the updated `CustomerView`. No new customer is created here. |
| `POST /api/groups/{chatId}/members/{userId}/representative` | Owner | Body `RepresentativeDraft` (reuses existing record; `Groups` defaults to `[chatId]`). Calls `CreateRepresentative` (status PENDING). Grant stays on `/representatives/{repId}/grant` with its existing independent approval. |
| `POST /api/groups/{chatId}/member-enrollment` | Owner | Calls `StartMemberEnrollment` → `{ code, expires, command: "/member <code>" }`. |

**Scope rule (one helper):**
```csharp
private bool CanViewMembers(StaffAccount actor, long chat) =>
    AppAccount.IsChannel(chat) is false && ActiveBinding(chat) is not null &&
    (IsOwner(actor.TelegramId) && actor.Role == StaffRole.Owner || actor.Role == StaffRole.Operator && HasRole(actor, chat, StaffRole.Operator));
```
Owner is already restricted to `IsOwner` by the Program middleware (`Program.cs:189`).

**Snapshot for operators:** add to `/api/state` (`Program.cs:262-288`), for owner and operator roles only:
`memberAlerts = pilot.UnacknowledgedMemberAlertCount(actor)` — integer count of unacknowledged `GroupMemberEvent`s in the actor's groups. Do not expose names in `/api/state`.

#### Regression tests (T-MEM-2)

- `TMEM_RoleAssignmentRequiresApprovalAndAllowsOnlyOperatorOrAccountant` (HTTP, real `TelegramSensitiveApproval`):
  - owner POST `role` body `{"role":1}` → 403 with `approvalRequired`; confirm via private Telegram `/approve`; retry exact body + header → 200; `Group.Roles[777001] == Operator`.
  - body `{"role":3}` (Manager) → 400; `{"role":4}` → 400.
  - operator token → 403 on the same route.
  - same flow for `sender-access` with `{"enabled":true}` → 200, sender allowed.
  - replay of the approved request → 403 (consumed).
- `TMEM_MemberEndpointsScopeOwnerAndGroupOperatorOnly`: operator without role in the group → 403 on `GET members`; operator with role → 200; accountant → 403.
- `TMEM_MemberLeaveCreatesOperatorNotificationAndAckClearsIt`: leave event → operator `GET /api/member-events?unacknowledged=true` sees it, `memberAlerts` in `/api/state` = 1; `POST ack` → 0; owner call to `/api/state` still works.
- `TMEM_CustomerLinkAndRepresentativeRegistrationUseExistingProfiles`: customer-link updates `TelegramUserId` and bumps version; representative created PENDING with membership of the current binding version; no grant without the existing grant approval.
- `TMEM_RefreshMergesAdminsFromFakeTelegram`: extend `FakeTelegram` to answer `getChatAdministrators` with a synthetic admin; assert observation `Source="admin"`; Telegram error → 400.

### 2.3 T-MEM-3 — Panel UI (selection-first)

**Files:** `web/src/main.jsx` (new `GroupMembers` component + nav), `web/src/Customers.jsx` (use member picker in Representative form and customer Telegram-ID field), `web/src/ManagerDashboard.jsx` (helper pickers), tests `tests/ui-group-members.cjs` + updates to `tests/ui-customers.cjs`, `tests/ui-review.cjs`.

Recommended options (from `goldsettle-ux-mockup.html`; owner may switch per topic before this card starts):
- Topic 1: **Option A** — member table inside the existing «اتصال گروه‌ها» tab (group cards), plus nav badge.
- Topic 2: **Option A** — inline role `<select>` (اپراتور / حسابدار / بدون نقش) + the existing approval dialog (`panelRequest` handles the `/approve` flow automatically).
- Topic 3: **Option A** — sender-access button in the member row.
- Topic 4: **Option A** — «اتصال به مشتری…» typeahead picker in the member row.
- Topic 5: **Option B** — two-step representative form: pick member → review prefilled name/mobile/groups → ثبت (PENDING).
- Topic 6: **Option A** — bell with count in the panel bar + notification list; operator sees unacknowledged leave/join events in the «اعضای گروه» tab; «علامت‌گذاری بررسی‌شده» calls the ack route. Badge count comes from `data.memberAlerts` in `/api/state`, re-fetched every 5 s by the existing refresh loop.
- Topic 7: **Option A** — known-group picker + discovery button (keep the existing link form as fallback).
- Topic 8: **Option A** — inline pickers in «ورود دستی مدرک» (group select + customer select).
- Topic 9: **Option A** — selects for group/bank/owner in the review filter grid, text kept for tracking.
- Topic 10: **Option A** — helper pickers above the manager command textarea that insert the code (parser unchanged).

UI rules:
- All labels Persian; keep RTL. Numeric IDs shown in `<bdi>` with a copy button.
- Member rows display status chips: `حاضر` (green), `خارج‌شده` (red) + `نیازمند بررسی` (amber) until acknowledged; `نامشخص` (neutral).
- Role select options limited to `اپراتور` (1), `حسابدار` (2), `بدون نقش` (""). Never Manager/Support/Owner.
- No new-entity forms inside pickers: «مشتری جدید» links to the Customers tab.
- Empty state message: «ربات فقط اعضایی را می‌بیند که پیام فرستاده‌اند یا رویداد عضویتشان دریافت شده است؛ فهرست کامل نیست. اعضای ساکت از طریق /member ثبت‌نام می‌کنند.»

UI test `tests/ui-group-members.cjs` (static panel + Playwright, same style as `tests/ui-customers.cjs`): intercept `/api/state`, `/api/groups/{id}/members`, `/api/member-events`; assert the table renders 3 synthetic members, the leave flag chip and bell count are visible for an operator, the role select contains only two assignable roles, and assigning a role triggers the approval dialog (`approvalRequired` response mock).

---

## PART 3 — Definition of done (every card)

1. `python scripts/code_graph.py` before edits; after final edits `python scripts/code_graph.py` then `python scripts/code_graph.py --check`.
2. `dotnet build server/GoldSettle.csproj --nologo` → 0 warnings/errors.
3. Changed/new tests pass; no existing test regressions; skipped tests listed with reason (PostgreSQL/OCR env).
4. Handoff in `handoffs/<card>.md` per `tasks/HANDOFF.md` (changed paths, commands, pass/fail/skip counts, rollback, graphify fingerprint/counts).
5. No secrets, real customer data, tokens, or production writes; synthetic fixtures only.
6. Commit implementation + handoff together; never commit `graphify-out/`, `app/`, `pilot-data/`, `goldsettle.local.json`, TRX, fixtures.
