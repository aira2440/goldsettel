# GoldSettle Panel UX Proposal — Member Discovery, Selection-First Forms, Role Assignment

- **Date:** 2026-12-21
- **Status:** Proposal for owner decision. Not an approved task card. No code changed.
- **Baseline:** `main` @ `f076151`
- **Request addressed:** (1) staff/customer registration currently requires typing a Telegram numeric ID; instead, after a group is connected, list its members and let the owner pick people and assign roles in the panel; subsequent membership changes (leave/join) must be reflected and visible. (2) Screenshot feedback: input fields should be limited to selection + search; defining new entities belongs in the dedicated section. Apply the same approach across the entire panel and propose improvements.

---

## 1. What exists today (verified in code)

| Capability | Code | Limitation for the owner |
|---|---|---|
| Connected groups store a member list | `Group.Members` (`server/Pilot.cs:6-10`), `state.Groups`, persisted in `SecurityProjection` + `StoreMember` | Members are only populated when an owner adds them via `/api/allow` / `/api/customer-sender` or when a representative is granted (`server/CustomerRepresentatives.cs:158-166`). Nothing reads Telegram's own member list. |
| Group discovery | `ObserveDiscovery` / `ConfirmDiscovery` (`server/CustomerGroups.cs:93-133`) | Uses a public `/discover <challenge>` command in the group — discovers the **chat**, not its members. A chat member list never enters the system. |
| Orders / requests / receipts carry `sender` (Telegram numeric ID) | `Incoming.Sender` (`server/Pilot.cs:11`), `AddIncoming` (`server/Pilot.cs:566-609`) | Every real message already stores the sender's Telegram ID. The panel shows messages by group, not senders by name. |
| Staff are configured in the private JSON/credential | `PilotSettings.Staff` (`server/PilotSettings.cs:12`), `ValidateStaff` | Owner must type `telegramId` + generate `tokenSha256` by hand (see `README.md` §S06). No UI path. |
| Customer profiles | `CustomerProfile.TelegramUserId`, `TelegramUsername` (`server/Customers.cs:4-7`) | Free-text input of the numeric ID (`Customers.jsx:167`); username is "info only, not authority". |
| Representative access | `CustomerRepresentatives.cs` | Register with typed numeric ID (`Customers.jsx:181`); PENDING → GRANTED → REVOKED; membership bound to `(chatId, bindingVersion)`. |
| Group role change | `Pilot.Allow` (`server/Pilot.cs:537-564`) | Typed numeric ID + role select (`main.jsx:304-308`). Sensitive (`ownerSensitive`), approved via Telegram private `/approve`. |

Telegram API note: `getChatMember` is available for a single user, while `getChatAdministrators` returns only admins. There is **no Bot API method that lists all members of a group**. So "list members" must be assembled from what the bot actually sees, not from a Telegram endpoint:

- **Source A — observed senders:** every message/update the bot receives in the group carries `from.id`, `from.first_name`, `from.last_name`, `from.username`, `from.is_bot`. Store them as a per-group member observation (first seen, last seen, name, username, message count).
- **Source B — chat member updates:** Telegram sends `chat_member` updates (`new_chat_member` / `left_chat_member`, plus `old_chat_member`) for the bot's groups if `allowed_updates` includes `chat_member` (and `my_chat_member`). The Worker currently calls `getUpdates` with `allowed_updates = ["message","edited_message"]` (`server/Telegram.cs:270-273`). Adding `chat_member` lets the bot track join/leave events going forward. Admins can also be read on demand via `getChatAdministrators`.
- **Source C — `/discover`-like self-enrollment challenge:** owner posts `/member <code>`; the bot records the sender who sent it (authenticated by the update itself, private-or-group) and offers them in the pending list. This covers people who joined before the bot was added or whose join event was missed.

Recommendation: A + B as the primary mechanism, C as a manual fallback. Never auto-assign authority from an observation — the owner explicitly selects the person and the role, and sensitive grants still go through the existing independent approval (the proposal does not weaken `TelegramSensitiveApproval`).

---

## 2. Proposed model and flow

### 2.1 Data (additive, schema v14)

New state slice `List<GroupMemberObservation>` in `SecurityProjection` (no change to existing rows):

```csharp
sealed record GroupMemberObservation(
    long ChatId, long UserId, string? FirstName, string? LastName, string? Username, bool IsBot,
    string Source,              // "message" | "chat_member" | "admin" | "enrollment" | "legacy_grant"
    DateTimeOffset FirstSeen, DateTimeOffset LastSeen,
    DateTimeOffset? JoinedAt, DateTimeOffset? LeftAt,   // from chat_member updates
    int MessageCount,
    string Status);             // "present" | "left" | "unknown"
```

- Updated inside `CaptureTelegram` from the raw update (so it commits in the same transaction as the message/envelope — no extra write path).
- `chat_member` updates: `new_chat_member.status in ("member","administrator","creator","restricted")` → `present`, set `JoinedAt`; `left_chat_member` / `new_chat_member.status in ("left","kicked")` → `left`, set `LeftAt`.
- Also merge existing `Group.Members`, `Staff`, `CustomerProfiles.TelegramUserId`, and `Representatives` into the observation list on migration ("legacy_grant" source) so existing people appear in the picker without re-scanning.
- Store names as received from Telegram (no verification claim). A member is identified **only** by `UserId` (numeric); matching a typed customer code/name is never automatic.

### 2.2 API (all owner-only, `/api/customers`-style scope)

| Method / path | Purpose |
|---|---|
| `GET /api/groups/{chatId}/members?filter=&page=` | List observed members for a connected group: `userId`, display name, username, `status` (present/left/unknown), `lastSeen`, `role` (if any staff/group role), `customerId` (if linked as customer/representative), `canAssign`, `messageCount`. Includes a `refreshedAt` and `observationGap: true` note explaining the bot cannot list silent members. |
| `POST /api/groups/{chatId}/members/refresh` | On-demand `getChatAdministrators` (admins) + re-scan of recent envelopes; merges into observations. Not a Telegram "all members" call. |
| `POST /api/groups/{chatId}/members/{userId}/role` | Existing `Pilot.Allow` behind the same `ownerSensitive` + independent approval. Body `{role: 1..4|null, expectedVersion}`. |
| `POST /api/groups/{chatId}/members/{userId}/sender-access` | Existing `SetCustomerSender` (`ownerSensitive`). |
| `POST /api/groups/{chatId}/members/{userId}/customer-link` | Sets `CustomerProfile.TelegramUserId` for a chosen customer profile (creates no profile; customer must exist). |
| `POST /api/groups/{chatId}/members/{userId}/representative` | Creates or updates a representative for the customer bound to the group, membership = this group's current binding version. Still PENDING until independently approved (grant route unchanged). |
| `POST /api/groups/{chatId}/member-enrollment` | Starts the `/member <code>` fallback (5-minute, one-use, same as link/discovery pattern). |

All of the above reuse existing domain rules: `ActiveBinding`, `staff.Contains`, `HasRole`, `RecordLegacyRepresentative`, `RequireActive(customer)`, version checks, audit through `DossierAudit`/`Log`. New writes must not add a second approval path — they wrap the existing methods with `WithPanelApproval(context, …)` / `WithCustomerApproval` exactly as today.

### 2.3 Telegram intake changes

- `Worker.Poll` (`server/Telegram.cs:270-273`): add `"chat_member"`, `"my_chat_member"` to `allowed_updates`. Verify Bot API accepts them for the configured bot permissions; if the bot is not an admin in the group, Telegram simply never sends them — UI must say "join/leave tracking requires the bot to be a group admin".
- `Telegram.Handle` (`server/Telegram.cs:327-413`): a `chat_member` update has no `message` — handle before the "unsupported" branch: record the observation (present/left) and return disposition `"member-update"`. Persist inside `CaptureTelegram` (its envelope is sealed like others). No reply sent.
- Private command `/member <code>` (optional fallback): in the private branch, validate the code against the enrollment challenge, record the sender as an observation with source `enrollment`, return a confirmation reply. Must not grant anything.
- Any normal message in a connected group already records the sender via `AddIncoming`; add the observation there too (so message senders show up even without `chat_member`).

### 2.4 Panel UI (owner)

New tab/panel **«اعضای گروه»** under group settings (or a new «اعضا و دسترسی» section inside the customer's group tab):

1. Group picker = dropdown of connected groups (title + short chat id), not a text box.
2. Member table: name, `@username`, numeric id (copy button, `<bdi>`), status badge (حاضر / خارج‌شده / نامشخص), last seen, current role + customer link, and a single action menu per row:
   - «نقش کارکنان» → role select (اپراتور/حسابدار/مدیر/پشتیبان) → sensitive approval dialog (existing `panelRequest` flow).
   - «دسترسی فرستندهٔ مشتری» → toggle (existing `customer-sender`).
   - «اتصال به مشتری» → searchable customer picker (existing customer profiles only; no new customer form here).
   - «ثبت به‌عنوان نماینده» → creates PENDING representative for the group's bound customer; grant remains a separate approved step.
   - «حذف/لغو دسترسی» → existing revoke/allow paths.
3. Membership changes (join/leave) are visible as status changes + an activity entry (kind `group_member`), filterable in the activity tab; no auto-action on leave (existing grants are not revoked automatically — leave that to the owner, matching AC08-style explicit-change rules).
4. Empty/partial state: explain that the bot only sees members who posted since it was added or for whom Telegram delivered a `chat_member` update, and offer «به‌روزرسانی فهرست (مدیران)» and the `/member` enrollment option. Never present the list as complete when it is not.

---

## 3. Selection-first forms across the panel (screenshot feedback)

Principle: **fields that reference existing entities become searchable pickers; creating a new entity happens only in its dedicated section.** Free-text typing stays only for data that has no registry (amounts, dates, reasons, evidence references, command grammar).

| Screen | Current text input | Proposed |
|---|---|---|
| Groups tab (`main.jsx:304-316`) | numeric `userId` typed for role/sender | member picker from the group's observed members (this proposal) |
| Groups tab (`main.jsx:318-320`) | numeric `chatId` typed for link code | picker of known chats + «اتصال با شناسایی گروه» flow; typing kept only as fallback (`/api/link` still accepts it) |
| Customers → Representatives (`Customers.jsx:181`) | `telegramUserId` typed; groups via `<select multiple>` | member picker (from the selected group's members) + group checkbox list of the customer's connected groups; mobile/name prefilled from the observation when available; still editable |
| Customers → create/edit → `telegramUserId` (`Customers.jsx:167`) | typed numeric ID | optional «انتخاب از اعضای گروه‌های متصل» picker that sets both `telegramUserId` and username; manual entry kept as secondary |
| Review → order link (`main.jsx:1055-1061`) | `<select>` of orders (OK, already selection) | unchanged; keep |
| Review → `field`/`value` (`main.jsx:1029-1038`) | field picker OK; value free (correct — it is evidence text) | unchanged |
| Settlement day → assignment (`main.jsx:650`) | target select OK | show display names (from staff/observations) next to numeric ids |
| Review filter → owner (`main.jsx:974`) | typed owner id | staff picker (select of review staff) |
| Manager dashboard → customer (`ManagerDashboard.jsx:140`) | select OK | unchanged |
| Manager command text (`ManagerDashboard.jsx:84`) | free text per command grammar | keep (command recorder); add customer/payer pickers that **insert** the code into the command text (suggestion, not a new authority) |
| Manual intake (`main.jsx:266-272`) | `chatId` and `customer` typed | group picker + customer picker; source/time/text stay free |
| Receive request → destination (`main.jsx:531-535`) | free account number (evidence) | correct to stay free; kind picker OK |
| Customer app request (`CustomerApp.jsx:209-223`) | account/owner/bank free (customer-entered evidence) | correct to stay free; kind/unit pickers OK |
| Lists/filters (`Customers.jsx:159`, `main.jsx:959-978`) | group/tracking/bank text search | add typeahead dropdowns for group (connected groups), bank (from `receiveBanks`/used banks), customer (profiles); keep free text for tracking |

Implementation rule for all pickers: the picker produces the same payload the typed field produced today (no API contract change), except where this proposal adds new read-only list endpoints. Dedicated "new entity" buttons open the existing dedicated section/tab (e.g. «مشتری جدید» → Customers create flow; «گروه جدید» → discovery/link flow) instead of inline creation.

---

## 4. Security and invariants to keep

- Observation ≠ authorization. Being in a group or sending a message creates an observation row only; no `staff`, `Roles`, `Members`, `Representatives`, or `CustomerProfile` change happens without the owner's explicit action.
- All existing mutations keep their independent approval (`ownerSensitive`/`WithPanelApproval`/`WithCustomerApproval`), version checks, and audit entries.
- Staff identity stays distinct from customer/representative identity (`ValidateStaff`, `SetCustomerSender` reject staff as senders).
- `chat_member` updates are untrusted Telegram input: validate `chat.id` is a connected group, `from` is not a bot, and store only the fields listed; the sealed envelope keeps the proof (redaction rules unchanged).
- No new external dependency; no outbound call except `getChatAdministrators` on explicit refresh (same Telegram client, same token).

## 5. Migration and tests

- Schema: v13 → v14, additive `SecurityProjection.GroupMembers` only (no table/column change; existing `SecurityProjection` JSON is tolerant of the new property via default `[]`). Existing activation/backup/restore paths unchanged.
- Tests: (a) `chat_member` join/leave updates observation status and is committed in the same transaction as the envelope; (b) a message from a non-member records an observation but no role; (c) owner role assignment via the new member route still requires independent approval and is version-checked; (d) `/member` enrollment is one-use/5-min and grants nothing; (e) `GET /api/groups/{chatId}/members` is owner-only (403 for operator/manager) and never returns redacted envelope content; (f) UI test with synthetic members: pick a member, assign operator role, confirm approval dialog, see role update.
- Rollback: turn off by not exposing the new tab; observation rows are additive and ignored by older code if the projection property is unknown (verify `SecurityProjection` deserialization tolerance before release — it is a positional record in `Authorization.cs:12-18`, so adding a property at the end with a default is backward-compatible for JSON deserialization; confirm in a test).

## 6. Open questions for the owner

1. Should join/leave events automatically revoke a previously granted role/representative membership when the person leaves, or only flag it for review? (Proposal: flag only; explicit revocation stays with the owner.)
2. Should the bot's admin requirement be mandatory for the member list, or is the "observed senders only" list acceptable for non-admin setups?
3. Which roles may be assigned from the group member picker (all 4 staff roles, or only Operator/Accountant)?

## 7. Proposed task split (do not start without an approved card)

- `T-MEM-1`: observation model + `chat_member` intake + migration (backend).
- `T-MEM-2`: owner-only member endpoints + `/member` fallback.
- `T-MEM-3`: panel member picker + selection-first form replacements.
Each as a separate card following `tasks/HANDOFF.md`; S26 stays next in `progress.json`.
