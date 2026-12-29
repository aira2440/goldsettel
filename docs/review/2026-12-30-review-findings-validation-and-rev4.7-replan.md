# GoldSettle — Independent review-finding validation & revision 4.7 replan (PROPOSED — pending owner approval)

- **Date:** 2026-12-30
- **Type:** Technical-lead validation + planning **only**; no application or test source changed; no database touched; no production / real Telegram / real Kimia / real customer data used.
- **Status:** **APPROVED 2026-12-30 as revision 4.7** with owner decisions Q-37, Q-38, Q-39 (`OWNER-DECISIONS.md` §W) and reconciled into the tracker and planning documents after `C11U4` was completed and pushed.
- **Review baseline:** `bff891b4b072669c932ff6a5b64889993a678c21` (`origin/main`), tracker revision **4.6** (90 tasks), schema 21.
- **Concurrent session / reconciliation:** `C11U4` was in progress when this validation was written (staged working-tree changes + untracked `handoffs/C11U4.md`) and was not interrupted. The revision 4.7 change set was held separately in `docs/review/2026-12-30-rev4.7-tracker-amendment.json` and, after `C11U4` was completed and pushed, was reconciled into the tracker and planning documents (`OWNER-DECISIONS.md` §W records the approval). See §6 for the applied mechanics.
- **Inputs read:** `AGENTS.md`; `docs/review/2026-12-23-task-tracker.json` (4.6); `docs/review/2026-12-26-group-staff-access-replan.md` (rev 4.4 §8–§10); `docs/review/2026-12-28-verification-workflow-replan.md` (rev 4.6); `docs/review/2026-12-23-task-breakdown.md` (C10A/C10B/C11M/C11D/C11E/C11U3/C11U4/E07/E08); `docs/review/discovery-v0.9/OWNER-DECISIONS.md` (§L, §P, §Q, §U, §V); handoffs `C11B`, `C11C`, `C11D`, `C11E`, `C11M`, `V01`–`V04`; committed source `server/*.cs`, `web/src/main.jsx`, `tests/GoldSettle.Tests/*.cs`, `tests/e2e-real/*.cjs`, `scripts/*.mjs`.
- **Live evidence used (read-only):** the C11U4 session's first G3 L3-real round summary `%TEMP%/gs-c11u4/e2e-round-final/round-20261229t220321ze4f7.json` (13/14 passed; `42-staff-users` failed: `customer picker lists existing customers ()`, API tail shows `/api/staff` 200 but no `/api/customers` yet) — confirms T02 on the current code.

## 0. خلاصهٔ فارسی

- از ۱۲ یافتهٔ بازبینی، **۱۱ مورد تأیید شد** (A01، A03، A04، A05، A06، A07، T01، T02، T03، T04 و T05 به‌عنوان علامت فرایندی)، **A02 نیازمند شفاف‌سازی مالک** است (هیچ دورزدن مجوز در صفحهٔ وب یافت نشد)، و **هیچ یافته‌ای کاملاً رد نشد**.
- **نتیجه:** ویرایش ۴٫۷ در ۲۰۲۶-۱۲-۳۰ با هر ۹ کارت **تأیید و اعمال شد** و پرسش‌های مالک Q-37، Q-38 و Q-39 پاسخ گرفتند (`OWNER-DECISIONS.md` §W). ۹ کارت Sonnet 5.6 Medium (V06، V07، V08 پیش از `C11U3`؛ C11F، C11G، C11H، C11I، C11J، V09 پیش از `E07`) اکنون `ready` هستند و ترتیب: `C11U4` (انجام‌شده) → V06 (انتخاب بعدی) → V07 → V08 → `C11U3` → C11F → C11G → C11H → C11I → C11J → V09 → `E07`؛ سپس ارزیابی و بهبود دقت OCR؛ `D13` معوق. `A07` معوق؛ `T05` کارت جدا ندارد (با V06–V08 رفع می‌شود)؛ `A02` با Q-37 بسته شد.
- ترتیب: `C11U4` (فعال) → `V06` → `V07` → `V08` → `C11U3` → `C11F` → `C11G` → `C11H` → `C11I` → `C11J` → `V09` → `E07`. اولویت OCR (ارزیابی و بهبود دقت) پس از E07 و بدون پذیرش خودکار فیش (D13 معوق) حفظ می‌شود.
- سه پرسش مالک ثبت شده است: Q-37 (A02)، Q-38 (تأیید سیاست A06)، Q-39 (اصلاح جملهٔ قرارداد C10A برای `is_member`).

## 1. Validation results (summary)

| ID | Finding | Status | Severity | Confidence | Action |
|---|---|---|---|---|---|
| A01 | Archive history loss after bind → revoke → rebind → revoke | **confirmed** | Medium | High | Card `C11F` (before E07) |
| A02 | Directory role versus retained group privileges | **requires business clarification** (no panel-plane bypass found; owner Q-37) | Low–Medium | Medium | No code until Q-37 |
| A03 | Conflict version fails to detect membership/role changes with unchanged counts | **confirmed** | Medium | High | Card `C11G` (before E07) |
| A04 | Restricted Telegram membership ignores `is_member` | **confirmed** | Medium | High | Card `C11H` (before E07) + Q-39 |
| A05 | Manager deactivation and authorization race | **confirmed** (narrow in-flight window; missing `Active` check in `ManagerScopeFor`) | Low | Medium–High | Card `C11J` (before E07) |
| A06 | Identity transitions may introduce new conflicts | **confirmed** | Medium | High | Card `C11I` (before E07) + Q-38 |
| A07 | Duplicated member classification lookups | **confirmed** (duplication/perf only) | Low | High | Deferred (no measurable impact) |
| T01 | Transient active sessions cause V03 template cloning failures | **confirmed** | Medium | High | Card `V06` (before C11U3) |
| T02 | Asynchronous customer-picker race in `42-staff-users` | **confirmed** | Medium | High | Card `V07` (before C11U3) |
| T03 | Inconsistent disposable PostgreSQL cleanup timeouts | **confirmed** | Medium | High | Card `V08` (before C11U3) |
| T04 | Missing early environment preflight checks | **confirmed** (partial; `run-backend-suite` warning is by design) | Low–Medium | High | Card `V09` (before E07) |
| T05 | Unnecessary repeated full regression rounds | **confirmed** (symptom/process) | Low–Medium | High | No separate card — addressed by `V06`–`V08`; re-measure in handoffs |

## 2. Per-finding validation (source evidence, expected vs actual)

### A01 — Archive history loss after bind → revoke → rebind → revoke — CONFIRMED (Medium, High)

- **Evidence:**
  - `server/Pilot.cs:616-647` `Revoke`: `var archived = state.ArchivedGroups.Any(a => a.Group.ChatId == chat && a.Group.Customer == binding.Customer);` and later `if (!archived) { var snapshot = new ArchivedGroup(..., "revoke"); state.ArchivedGroups.Add(snapshot); ... }`. The flag is keyed on `(ChatId, Customer)` only, not on the live `Group` row or binding version.
  - `server/CustomerGroups.cs:354-368` `CreateBinding` allows the same chat to be bound again to the same customer after a revoke (`EnsureFreeGroup` passes; a fresh `Group(customer, chat, title, [], [])` is created; binding `version = max+1`).
  - `server/CustomerGroups.cs:416-424` `ResolveGroupConflict`: `state.Groups.RemoveAll(...)` then `if (state.ArchivedGroups.Any(a => a.Group.ChatId == group.ChatId && a.Group.Customer == group.Customer && a.Group.Title == group.Title)) continue;` — same identity-keyed dedupe; a later live row with the same chat/customer/title (different members/roles) is removed without a snapshot.
  - `server/RuntimeStore.cs:212,294` `UpsertChannels` / `ValidateBeforeWrite` only require *any* snapshot for `(chat, customer)`, so the second removal passes the save guard silently.
  - Contract: `AGENTS.md`/C11M: “explicit disconnect archives the full Group snapshot … History is never deleted” (`server/Authorization.cs:17-19`); `GroupSingleActiveTests.C11M_RevokeArchivesSnapshotAndFreesSlot` covers only a single revoke.
- **Expected:** every removed live `Group` row is archived in full (title, members, roles, reason, actor, time) — append-only; `ArchivedGroups` retains both lifecycles.
- **Actual:** after bind → revoke → rebind (same chat) → revoke, the second group's snapshot is not appended; its members/roles are lost from `ArchivedGroups`. Same suppression in conflict resolution when chat+customer+title already archived.
- **Action:** `C11F`.

### A02 — Directory role versus retained group privileges — REQUIRES BUSINESS CLARIFICATION (Low–Medium, Medium)

- **Evidence:**
  - `server/Pilot.cs:447-457` `HasRole`: Owner true; else `actor.Role is not (Operator or Accountant) → false`; then `group.Roles[actor.TelegramId] == required`. So a directory Manager/Support cannot exercise a retained `Group.Roles` entry, and a deactivated directory entry cannot authenticate at all (`server/StaffDirectory.cs:60-75` `AuthenticatePanel` requires `entry.Active && entry.TokenSha256`; `DeactivateStaff` sets `Active=false` and `TokenSha256=null` at `server/StaffDirectory.cs:397-401`). **No panel-plane privilege bypass was found — this part of the finding is rejected.**
  - Retained state: `UpdateStaff`/`DeactivateStaff` never touch `Group.Roles`, `Group.Members`, `CustomerRepresentative` or sender access (by design: “no Telegram group role changes”, task-breakdown C11B line 342; and the approved S-16 note «نقش گروه تلگرام و دسترسی اپ مشتری جداگانه‌اند و از این صفحه تغییر نمی‌شوند»). `ReactivateStaff` + new key restores the retained group role if the directory role is Operator/Accountant. `staff` identity set (`server/StaffDirectory.cs:27-35`) includes inactive directory entries on purpose (identity-separation guards, task-breakdown line 341).
  - No approved rule states whether deactivation/role change of a staff entry must clear Telegram-plane privileges (group role, sender access, representative status).
- **Expected (if policy says revoke):** deactivating/changing a staff entry would also revoke (or suspend) retained `Group.Roles`/sender/representative grants. **Actual:** retained until explicitly changed in S-15; panel access fails closed immediately; Manager/Support directory roles cannot use group roles.
- **Action:** record **owner question Q-37** (below). No code card until answered; do not invent cross-plane revocation.

### A03 — Conflict version fails to detect membership/role changes with unchanged counts — CONFIRMED (Medium, High)

- **Evidence:** `server/CustomerGroups.cs:174-186` `GroupRules.ConflictVersion`: rows are hashed as `$"{x.ChatId}:{x.Title}:{x.Members.Count}:{x.Roles?.Count ?? 0}"` — counts only, not member IDs or role values (`server/CustomerGroups.cs:181`). Active bindings hash chat/version/actor/validFrom; archives hash id/chat/reason.
- **Expected (C11M contract):** `conflictVersion` is a stale-state token; any change to the conflicting state between `GET /api/groups/conflicts` and `POST /api/groups/conflicts/{customerCode}/resolve` must yield `409` («نسخهٔ تعارض تغییر کرده است…»). Note the independent-approval stamp (`server/SensitiveApproval.cs:189-195`, `ApprovalStamp` for `Panel`) covers the full `Groups` state and closes the approval→consume window, but `ResolveGroupConflict` (`server/CustomerGroups.cs:382`) relies on `ConflictVersion` as the documented token.
- **Actual:** swapping a member (same count) or changing a role value (e.g. Operator→Accountant, same count) leaves `ConflictVersion` unchanged; a stale resolve request is accepted and archives/removes the changed group.
- **Action:** `C11G` (hash exact sorted member ids and sorted `user:role` pairs).

### A04 — Restricted Telegram membership ignores `is_member` — CONFIRMED (Medium, High)

- **Evidence:** `server/GroupMembers.cs:107-113` `RecordChatMember`: `"member" or "administrator" or "creator" or "restricted" => "present"`; `"left" or "kicked" => "left"`. The `new_chat_member` object is never inspected for Telegram's `ChatMemberRestricted.is_member` boolean (`is_member=false` means the restricted user is **not** currently a member). Same in `my_chat_member` at `server/GroupMembers.cs:84-90` (`"restricted" => true` for `ObserveChat(... currentlyMember)`).
- **Expected (Telegram Bot API semantics):** `restricted` + `is_member=false` → treat as left (`Status="left"`, `LeftAt`/`FlaggedAt`, one `left` event; `CurrentlyMember=false`); `restricted` + `is_member=true` → present. Observation still grants nothing.
- **Actual:** any `restricted` update marks the member present / currently member.
- **Contract note:** the C10A task-breakdown sentence (line 160) lists `restricted → present` without the `is_member` condition — amend that sentence (Q-39). Existing tests do not send `is_member` (verified: none). **Q-39 APPROVED 2026-12-30:** missing or malformed `is_member` on a `restricted` update is handled conservatively as not currently a member (never fabricated present).
- **Action:** `C11H`.

### A05 — Manager deactivation and authorization race — CONFIRMED (Low, Medium–High)

- **Evidence:**
  - `server/StaffDirectory.cs:79-87` `ManagerScopeFor(telegramId)`: when a directory entry exists, returns `new ManagerScope(entry.ManagerCustomers ?? [], entry.ManagerGlobalEmergency)` if `entry.Role == Manager` — **without checking `entry.Active`**. A deactivated Manager entry therefore still resolves a scope.
  - Authentication is live per request (`server/Program.cs:213` → `server/Authorization.cs:51-59` → `AuthenticatePanel`, which rejects inactive entries → 401 for new requests). But the middleware authenticates once and passes the `StaffAccount` snapshot to the handler; a request authenticated just before `DeactivateStaff` commits, or an approval check that awaits (`AuthorizeAsync`), continues after deactivation. `ManagerPolicies.CanManage`/`RequireManagerCommands` use `actor.Role == Manager && ManagerScopeFor(actor.TelegramId)` → still true; `HasRole`-based Operator/Accountant actions have the same in-flight window.
  - Approved rule (rev 4.4 / C11B): “revoked/deactivated directory entries … must fail closed (401 immediately)” and “role change immediate without restart”.
- **Expected:** deactivated directory entry fails closed for every authorization path, including in-flight mutations; `ManagerScopeFor` returns null for inactive entries.
- **Actual:** new requests 401; in-flight request with a stale `StaffAccount` (authenticated before deactivation) can still pass `ManagerScopeFor`/`HasRole` and complete a mutation.
- **Action:** `C11J` (tiny: `Active` check in `ManagerScopeFor`, `IsCurrentActor` revalidation inside `WithPanelApproval`/`WithCustomerApproval` under `gate`).

### A06 — Identity transitions may introduce new conflicts — CONFIRMED (Medium, High)

- **Evidence:** Identity classification/conflict: `server/GroupMembers.cs:322-340` (`conflict` = more than one of effective staff / non-revoked representative / customer profile). The C11E guard blocks mutations on members that are **already** conflicting (`server/GroupMembers.cs:527-541`) and `CreateStaff` checks the post-state (`server/StaffDirectory.cs:284-297`), but the customer/representative routes check only the **pre-state** or only staff/group roles:
  - `server/Customers.cs:90-109` `ValidProfile`: rejects only `staff.Contains(identity)` — a customer profile's `TelegramUserId` may be set to a non-staff representative's Telegram id (via `CreateCustomer`/`EditCustomer`, including `LinkMemberCustomer` at `server/GroupMembers.cs:492-505`) → customer+representative conflict.
  - `server/CustomerRepresentatives.cs:83-102` `ValidRepresentative`: rejects only `staff.Contains(user) || any Group.Roles.ContainsKey(user)` — no check against `CustomerProfile.TelegramUserId` → registering/editing a representative for a customer-profile Telegram id → customer+representative conflict.
  - `server/CustomerRepresentatives.cs:164-201` `ChangeRepresentativeAccess` grant: same omission (checks staff and group roles only).
  - `server/Pilot.cs:369-397` `SetCustomerSender` → `RecordLegacyRepresentative` creates a GRANTED representative with no customer-profile check.
  - C11E's `LinkMemberCustomer`/`RegisterMemberRepresentative` call `GuardMemberIdentityConflict` on the pre-state; a transition that *creates* a new conflict passes the guard (pre-state count ≤ 1) and lands in a conflict state where every member mutation then fails closed with no in-panel resolution path.
- **Expected (Q-31 approved: “conflict blocks new grants”; C11E guard message «تعارض هویت؛ ابتدا یکی از هویت‌ها را رفع کنید.»):** a transition that would create a second identity for the same Telegram user is rejected fail-closed; existing persisted conflicts stay readable/flagged (no auto-resolution).
- **Actual:** the listed transitions create new conflicts silently.
- **Action:** `C11I` + owner confirmation **Q-38** (recommended: reject post-state conflict; keep existing specific messages for staff collisions).

### A07 — Duplicated member classification lookups — CONFIRMED (Low, High) — DEFERRED

- **Evidence:** `server/GroupMembers.cs:284-312` `MemberObservationView` computes `reviewStaff.FirstOrDefault(...)` (the `reviewStaff` property at `server/StaffDirectory.cs:39-56` rebuilds the full array under lock on every access), `state.CustomerProfiles.FirstOrDefault(...)` and `state.Representatives.LastOrDefault(...)`, then calls `ClassifyMember` (`server/GroupMembers.cs:322-340`) which repeats the directory lookup, `settings.Staff.FirstOrDefault`, `CustomerProfiles.FirstOrDefault` and `Representatives.LastOrDefault`; `ListMembers` runs this per page row (up to 100) and `SenderDisposition` scans again. `MemberAccess` (`server/GroupMembers.cs:369-445`) duplicates the profile lookup again.
- **Expected/actual:** pure duplication and O(page × collections) scans; correctness unaffected (same lock).
- **Action:** **Deferred** (no measurable impact at current data volume; nonessential refactor). Revisit only with a measured regression.

### T01 — Transient active sessions cause V03 template cloning failures — CONFIRMED (Medium, High)

- **Evidence:**
  - `tests/GoldSettle.Tests/RealE2EFixture.cs:468-479` clone op: `var active = ActiveSessionCount(connection, from!); if (active != 0) throw new InvalidOperationException($"Template database {from} has {active} active session(s); refusing to clone.");` — no wait/retry.
  - `tests/GoldSettle.Tests/RealE2EFixture.cs:568-573` `ActiveSessionCount`: `SELECT count(*) FROM pg_stat_activity WHERE datname = @name AND pid <> pg_backend_pid()` — counts every session (pooled/idle/terminating client backends and background workers) with no `backend_type` filter and no retry.
  - Observed failures on the same code: C11E handoff/memory rounds `20261229t195258zb990` (`t_def_l2`) and `20261229t200730z7841` (`t_uxc5_l1`) — “has 1 active session(s); refusing to clone”; retry on the same code passed. Each failure forces a full 13–14-script round rerun (~8–11 min).
- **Expected:** template clone tolerates a transient session that drains within a bounded window; refuses only when a session persists (never terminates foreign sessions).
- **Actual:** any transient session fails the clone and the whole round.
- **Action:** `V06`.

### T02 — Asynchronous customer-picker race in `42-staff-users` — CONFIRMED (Medium, High)

- **Evidence:**
  - `web/src/main.jsx:1404-1418` `Staff` loads `/api/customers?page=1&pageSize=100` in a mount `useEffect`; the create dialog renders `StaffScopeFields` options from that state.
  - `tests/e2e-real/42-staff-users.cjs:165-171` `openCreate` waits only for the dialog; `:359-361` reads `scope.locator('option')` immediately and asserts `['12','21']` — no wait for the `/api/customers` response or for options.
  - Live evidence 2026-12-30: C11U4 G3 round `20261229t220321ze4f7` failed only on 42: `customer picker lists existing customers ()`; API tail had `/api/state` 200 and `/api/staff` 200, no `/api/customers` yet. C11E recorded the same failure in rounds `20261229t195955z1868` and `20261229t201820z6934`; 42 passed on other attempts.
- **Expected:** deterministic wait for the picker options before asserting; no assertion removed.
- **Actual:** flaky failure whenever `/api/customers` lands after the immediate `evaluateAll`.
- **Action:** `V07` (test-only; same wait pattern may be reused by `41-member-access` if it shows the race — `41` passed in the observed round).

### T03 — Inconsistent disposable PostgreSQL cleanup timeouts — CONFIRMED (Medium, High)

- **Evidence:** `tests/GoldSettle.Tests/TaskTestDatabase.cs:46-48` documents the Docker Desktop `DROP DATABASE` stall (observed 30–38 s) and sets `DropDatabaseTimeoutSeconds = 240` (used at `:643`, `:716`); `tests/GoldSettle.Tests/RealE2EFixture.cs:411,475-479,491-495` uses `DatabaseOperationTimeoutSeconds = 240` for round clone/drop. **But** `tests/GoldSettle.Tests/RealE2EFixture.cs:239` `RealE2EFixtureDropsDisposableDatabase` (`DROP DATABASE IF EXISTS {database} WITH (FORCE)`, used by `seed.cleanupFixture`/`harness.cleanup` for standalone script runs) and `:131` (`CREATE DATABASE {database}` in fixture generation) have **no `CommandTimeout`** → Npgsql default 30 s, shorter than the documented 30–38 s stall. Related recorded flake: V02 final G4 run 386 pass / 1 teardown-only failure (docker DROP timeout) — V02 G4 still pending; C11B/C11M recorded same class.
- **Expected:** every test-scoped `CREATE/DROP DATABASE` uses the same 240 s timeout constant.
- **Actual:** inconsistent — cleanup paths use 30 s default.
- **Action:** `V08`.

### T04 — Missing early environment preflight checks — CONFIRMED (Low–Medium, High)

- **Evidence:** `tests/e2e-real/run-round.cjs:142-149` validates only that `GOLDSETTLE_TEST_PG` is set and not `goldsettle_stage_local`; it does not check `dotnet`, `web/dist/index.html`, `NODE_PATH`/`playwright`, `CHROMIUM_PATH` existence, or PG reachability/privilege before `publishPanel` (`:560-562`) and `dotnet build` (`:566-577`) and template generation (`:625-643`). `tests/e2e-real/lib/harness.cjs:208-250` `createEnvironment()` checks `ensureDist()` first but `launch()` (`:266-273`) only then does `require('playwright')` — so a missing `NODE_PATH` fails after the fixture generator (`dotnet test`, DB creation) already ran. C11D/C11E memory: scripts need `NODE_PATH=%TEMP%/gs-e2e-deps/node_modules` + `CHROMIUM_PATH`.
- **Expected:** a fast preflight before any publish/build/template/fixture work; refuse with exit 2 and a clear message; no DB/fixture left behind.
- **Actual:** failures surface late and after expensive setup; partial fixtures/DBs possible.
- **Note:** `scripts/run-backend-suite.mjs:356-365` warns (does not refuse) when `GOLDSETTLE_TEST_PG` is unset (StageFact tests skip). Changing that is **not** in scope of `V09` (V04 behaviour preserved); recorded as an observation only.
- **Action:** `V09`.

### T05 — Unnecessary repeated full regression rounds — CONFIRMED (symptom/process; Low–Medium, High)

- **Evidence:** C11E handoff/memory: L3-real full round needed 5 attempts (4 failed on the same code: 2× template-clone transient session (T01), 2× 42 picker race (T02)); C11U4 G3 attempt 1 failed only on 42 (T02) and the full round is being repeated; each round ~8–11 min. Root causes are T01/T02/T03.
- **Expected/actual:** no separate code defect; the cost is repeated full rounds caused by the infrastructure flakes. After `V06`–`V08`, rerun only the failed script in isolation to classify, then one full round; no assertion may be converted to pass by retry without record.
- **Action:** no separate card; re-measure per-card round attempts after `V06`–`V08` and record in handoffs.

## 3. Approved revision 4.7 — Sonnet-ready task cards (APPROVED 2026-12-30 §W)

All cards: **recommended model `claude-sonnet-5-6` (Sonnet 5.6), Medium effort**; every card keeps G0–G7, the three-phase protocol (rev 4.5/4.6), all existing assertions, security invariants and V01–V05 tooling; no test/assertion/scenario removed, skipped or weakened; disposable `GOLDSETTLE_TEST_PG` only; never `goldsettle_stage_local`; mock-only (P01 blocked); no real Telegram/Kimia. Each card's `commands` include the Phase A focused filter/script and the Phase B final overlay of its tracker `implementation.commands` (full backend suite via `scripts/run-backend-suite.mjs`, full L3-real round via `tests/e2e-real/run-round.cjs --all`, affected L1/`tests/ui-*.cjs`, graphify fresh + `--check`). Rollback for every card: `git revert <commit>` (no schema change; no data migration).

### V06 — V03 template clone: tolerate transient active template sessions (T01)
- **Depends:** `V03` (done). **Estimate:** 1–1.5 h. **Files:** `tests/GoldSettle.Tests/RealE2EFixture.cs` (only; test-only helper). Optional additive fields in `tests/e2e-real/run-round.cjs` summary (`activeTemplateWaitMs` read from result entry — already passes through `clones[].activeTemplateSessions`; keep summary schema `goldsettle-e2e-real-round-v1` and existing fields).
- **Contracts:**
  1. In `RealE2ERoundDatabases` clone op: after computing `ActiveSessionCount(from)`, if `> 0`, poll every 250 ms up to a bounded **30 s** window (injectable `TimeProvider`/delay for tests) until it reaches 0; record `activeTemplateWaitMs` (additive) in the result entry; only if still `> 0` after the window refuse with the **unchanged** message `Template database {from} has {n} active session(s); refusing to clone.` Never terminate or reset sessions; never touch databases not matching the validated round prefix.
  2. Wrap the check+`CREATE DATABASE ... TEMPLATE` in a retry (max 3 attempts within the same bounded window, short backoff) **only** for PostgreSQL SQLSTATE `55006` (`object_in_use`, “source database is being accessed by other users”) and `42P04`? — `42P04` is duplicate_database (target exists) which must still fail as before; retry only `55006`. Other errors fail immediately as today.
  3. `ActiveSessionCount` keeps counting all sessions for the template database (no filter that could hide a genuine blocker) but the wait/drain makes transient sessions harmless.
  4. In `RealE2EFixtureGeneratesSyntheticPanelStateAndDisposableDatabase`, call `NpgsqlConnection.ClearAllPools()` at the end of the test (after the final `using`), so the generator process leaves no idle pooled connection to the template database.
- **Reproduction/acceptance (additive `E2E-V03-8`, env-gated in the helper class):** (a) with a second session opened against a round-owned template DB and closed after ~1 s, the clone succeeds and reports `activeTemplateWaitMs > 0` with the new DB present; (b) with a session held open beyond the window, the clone still fails with the unchanged refusal message and no target DB created; (c) SQLSTATE-agnostic negative: existing name guards and “target exists / source missing” behaviour unchanged. Existing V03 checks (E2E-V03-1…7) unchanged.
- **Phase A:** `dotnet build tests/GoldSettle.Tests/GoldSettle.Tests.csproj --nologo`; run the env-gated `RealE2ERoundDatabases` test with a disposable `GOLDSETTLE_TEST_PG`; `node tests/e2e-real/run-round.cjs --scripts 01,20 --lanes 2` (pass with identical counts).
- **Phase B final gates:** build; focused helper tests; full backend suite (`scripts/run-backend-suite.mjs`, disposable PG, task `v06`); `node tests/e2e-real/run-round.cjs --all --lanes 1`; graphify fresh + `--check`; G6 safety review.
- **Stop:** any change to existing refusal message when sessions persist; any session termination; any clone without the prefix/name guard; failure when a template genuinely has an active client.

### V07 — `42-staff-users` customer-picker wait (T02)
- **Depends:** `E01` (done). **Estimate:** 0.5–1 h. **Files:** `tests/e2e-real/42-staff-users.cjs` (only).
- **Contracts:**
  1. After `openCreate(page)` and before reading `scopeValues` (`:359-361`), wait with the existing `waitFor` helper until `scope.locator('option')` values include the fixture customers `'12'` and `'21'` (e.g. `await waitFor(async () => { const v = await scope.locator('option').evaluateAll(o => o.map(x => x.value)); return v.includes('12') && v.includes('21'); }, 'customer picker options loaded')`), then keep the existing assertion verbatim (`assert.ok(scopeValues.includes('12') && scopeValues.includes('21'), ...)`).
  2. Same wait before any other immediate `option` read of the manager scope select in this script (edit dialog already uses `selectOption`, which auto-waits — leave unchanged unless it flakes).
  3. No application code change; no assertion removed/weakened; no timeout inflation of the global step budget.
- **Acceptance:** `42-staff-users` passes standalone (repeat ≥3 times) with counts unchanged (`11/11`); full L3-real round 14/14 (or current set) on frozen code.
- **Phase A:** `node tests/e2e-real/42-staff-users.cjs` (disposable `GOLDSETTLE_TEST_PG`, `NODE_PATH`, `CHROMIUM_PATH`). **Phase B:** full backend suite; `run-round.cjs --all --lanes 1`; affected L1 `tests/e2e/run-all.cjs` if manifest unchanged (no web change; still run affected UI scripts per overlay); graphify `--check` (docs/test only — graphify includes tests; regenerate + check).
- **Stop:** any changed assertion; any app change; flake persists (then capture the `/api/customers` timing and report — do not mask).

### V08 — Consistent disposable PostgreSQL cleanup timeouts (T03)
- **Depends:** `V01`, `V03` (done). **Estimate:** 0.5 h. **Files:** `tests/GoldSettle.Tests/RealE2EFixture.cs`.
- **Contracts:**
  1. Define one shared constant (e.g. `internal const int DatabaseOperationTimeoutSeconds = 240;` in `RealE2EFixture` or reuse the existing one) and set `CommandTimeout = <constant>` on `RealE2EFixture.cs:131` (`CREATE DATABASE {database}`) and `:239` (`DROP DATABASE IF EXISTS {database} WITH (FORCE)`).
  2. Grep the test tree for any remaining `DROP DATABASE` / `CREATE DATABASE` Npgsql commands without an explicit `CommandTimeout`; set the same constant (do not alter SQL strings, names, guards or retry semantics).
  3. No schema/application change.
- **Acceptance:** grep evidence shows every test `DROP/CREATE DATABASE` command has the 240 s timeout; `GOLDSETTLE_REAL_E2E_CLEANUP=1` fixture cleanup still drops the recorded DB and refuses non-`goldsettle_stage_*` names (existing guard unchanged); an isolated run + full backend suite green.
- **Phase A:** targeted `RealE2EFixture` cleanup test; `dotnet build tests/GoldSettle.Tests`. **Phase B:** full backend suite; one L3-real script (standalone cleanup path) + `run-round.cjs --all --lanes 1`; graphify `--check`.
- **Stop:** any SQL/guard change; any timeout shorter than 240 s; cleanup of a non-disposable name.

### C11F — Archive integrity for repeated bind/revoke and conflict resolution (A01)
- **Depends:** `C11M` (done). **Estimate:** 2–3 h. **Files:** `server/Pilot.cs` (`Revoke` :616-647), `server/CustomerGroups.cs` (`ResolveGroupConflict` :412-427), `tests/GoldSettle.Tests/GroupSingleActiveTests.cs`. No schema change (`ArchivedGroups` already projected).
- **Contracts:**
  1. `Revoke`: whenever a live `Group` row exists for the bound chat (`groupIndex >= 0`), **always** append `new ArchivedGroup(Guid.NewGuid(), group, now, actor.TelegramId, "revoke")` and `Log("group_archived", ...)`; delete the `if (!archived)` suppression. Idempotency applies only to the already-missing-row case: `groupIndex < 0` and a prior archive exists → proceed without a new snapshot; `groupIndex < 0` and no archive → keep the existing 400 message. Keep binding revocation, `group_revoke` audit text, and the `RuntimeStore` Channels-removal guard (`any` archive for chat+customer) unchanged.
  2. `ResolveGroupConflict`: for every live row in `toArchive`, **always** append its `ArchivedGroup(..., "conflict_resolution")` after removing the row; delete the `if (state.ArchivedGroups.Any(a => ... Title == group.Title)) continue;` skip. Keep exact revoke/archive sets, stale `conflictVersion` 409, overlap rejection, acknowledgement, audit `group_conflict_resolved`/`group_archived` unchanged.
  3. Archived snapshots remain append-only; existing archived rows unaffected; `UnsafeState` unchanged.
- **Reproduction tests (`GroupSingleActiveTests`):** `C11M_RevokeArchivesEveryBindingLifecycleSnapshot` — link/bind chat `-1201` to customer 12 → `Allow(102, Operator)` → revoke (archive #1) → rebind the same chat to customer 12 via the existing panel/link path (re-observed as member) → `Allow(103, Accountant)`/sender change → revoke → assert `ArchivedGroups.Count == 2`, both snapshots with distinct `Id` and their own members/roles/title, binding versions 1 and 2 both revoked, two `group_archived` audit rows, survives restart on PG. `C11M_ResolveConflictArchivesRepeatedLifecycleSnapshot` — prior archive for same chat+customer+title exists → conflict resolution archives the live row again (count +1).
- **Phase A:** `FullyQualifiedName~C11M_|FullyQualifiedName~GroupSingleActive`. **Phase B:** full backend suite (task `c11f`); `run-round.cjs --all --lanes 1`; graphify fresh + `--check`.
- **Stop:** any snapshot still skipped when a live row is removed; any change to binding history or `RuntimeStore` “Historical row removal prohibited.” guard; schema change needed.

### C11G — Conflict version fingerprint includes exact members and roles (A03)
- **Depends:** `C11M` (done). **Estimate:** 1–2 h. **Files:** `server/CustomerGroups.cs` (`GroupRules.ConflictVersion` :174-186), `tests/GoldSettle.Tests/GroupSingleActiveTests.cs`.
- **Contracts:**
  1. In `ConflictVersion`, replace `{Members.Count}` and `{Roles?.Count ?? 0}` with deterministic exact content: `string.Join(",", x.Members.Order())` and `string.Join(",", (x.Roles ?? new()).OrderBy(p => p.Key).Select(p => $"{p.Key}={(int)p.Value}"))`; keep `ChatId`, `Title` ordering/fields, active-binding fields, archive fields and the `types` ordering; keep SHA-256 hex return and function signature.
  2. Identical state → identical hash; member swap with same count, or role value change with same count → different hash → `ResolveGroupConflict` returns the existing 409 «نسخهٔ تعارض تغییر کرده است؛ فهرست تعارض‌ها را دوباره بخوانید.»
- **Reproduction tests:** extend `GroupSingleActiveTests`: with a conflict for customer 12, read `conflictVersion` from `/api/groups/conflicts`; mutate the conflicted state so counts stay equal (replace a member id; then change a role Operator↔Accountant) → resolve with the old version → `409` and no state change; unchanged state → same version and resolve succeeds as before.
- **Phase A:** `FullyQualifiedName~C11M_|FullyQualifiedName~GroupSingleActive`. **Phase B:** full backend suite; `run-round.cjs --all --lanes 1`; graphify fresh + `--check`.
- **Stop:** any weakening of the 409 check; any hash ambiguity (e.g. delimiter collisions) — use unambiguous separators (e.g. member/role lists wrapped with `[ ]`); schema change.

### C11H — Restricted Telegram membership respects `is_member` (A04)
- **Depends:** `C10A`, `C10B` (done). **Estimate:** 1–1.5 h. **Files:** `server/GroupMembers.cs` (`RecordChatMember` :74-117), `tests/GoldSettle.Tests/GroupMemberTests.cs`, docs sentence amend in revision 4.7 reconciliation (C10A contract text). No schema change.
- **Contracts:**
  1. In `RecordChatMember`, for `status == "restricted"` read `is_member` (boolean) on the `new_chat_member` object: `true` → mapped `"present"`; `false` → mapped `"left"`. **Q-39 APPROVED 2026-12-30:** missing or malformed `is_member` → conservative, treated as not currently a member (mapped `"left"`), never as present; no membership fabricated.
  2. For `my_chat_member` (`ObserveChat` `currentlyMember` at :84-90): `"restricted"` → `is_member` is exactly boolean `true`; `false`, missing or malformed → `false` (Q-39); other statuses unchanged.
  3. `"present"` → `"left"` transition keeps existing semantics (`Status="left"`, `LeftAt`, `FlaggedAt`, clear ack, one `left` event, `Log("group_member", ...)`); `left` → `present` keeps joined semantics; `Group.Roles`/`Members`/staff/representatives/customer profiles never touched (observation grants nothing).
- **Reproduction tests (`GroupMemberTests`/`TMEM_`):** restricted with `is_member:false` for a present member → `left` + flag + event; restricted with `is_member:true` → `present`; restricted with missing or malformed `is_member` → conservative `left` (never present, Q-39); `my_chat_member` restricted with false/missing/malformed → `ObservedChat.CurrentlyMember=false`; the same via the real Telegram provider `FakeTelegram` update path.
- **Phase A:** `FullyQualifiedName~TMEM|FullyQualifiedName~GroupMember`. **Phase B:** full backend suite; `run-round.cjs --all --lanes 1` (23-group-members); graphify fresh + `--check`.
- **Stop:** any change to non-restricted status mappings; any access change; Q-39 not confirmed (card stays `blocked-owner`).

### C11I — Identity-transition conflict guard on non-member routes (A06)
- **Depends:** `C11D`, `C11E` (done). **Estimate:** 2–3 h. **Files:** `server/Customers.cs` (`ValidProfile` :90-110), `server/CustomerRepresentatives.cs` (`ValidRepresentative` :83-102, `ChangeRepresentativeAccess` :164-201), `server/Pilot.cs` (`SetCustomerSender`/`RecordLegacyRepresentative` :369-397, :32-51), `server/StaffDirectory.cs` (shared helper next to `StaffIdentityConflict` :284-297), tests `tests/GoldSettle.Tests/MemberAccessTests.cs` (+ regression `CustomerManagementTests`, `CustomerApprovalTests`, `CustomerRepresentative` tests). No schema change.
- **Contracts:**
  1. Add one shared helper (e.g. `Pilot.IdentityConflictFor(long telegramUserId, Guid? excludeProfileId = null, Guid? excludeRepresentativeId = null)`) counting: (a) effective staff (`staff.Contains(user)`), (b) any `CustomerProfile.TelegramUserId == user` except `excludeProfileId`, (c) any `CustomerRepresentative.TelegramUserId == user && Status != "REVOKED"` except `excludeRepresentativeId`; conflict when count > 1.
  2. **Validate the proposed final identity state (post-state) before mutation** (Q-38 APPROVED 2026-12-30; never silently remove or merge identities): `ValidProfile` (exclude `basis.Id`; same call covers `CreateCustomer`, `EditCustomer`, and `LinkMemberCustomer`), `ValidRepresentative` (exclude `basis.Id`; same call covers create/edit), `ChangeRepresentativeAccess` grant path (exclude `old.Id`), and `SetCustomerSender`/`RecordLegacyRepresentative` when enabling (exclude none). In `LinkMemberCustomer`/`RegisterMemberRepresentative`, the post-state check in `ValidProfile`/`ValidRepresentative` is sufficient; keep the existing pre-state `GuardMemberIdentityConflict` unchanged.
  3. Messages: preserve existing specific messages for staff/group-role collisions (`«شناسه تلگرام مشتری باید از هویت کارکنان مستقل باشد.»`, `«نماینده مشتری نمی‌تواند از هویت کارکنان استفاده کند.»`, `«فرستندهٔ مشتری باید شناسهٔ مستقل از کارکنان داشته باشد.»`); for **new cross-identity** collisions (customer↔representative, staff↔customer/representative not already covered) reject with the existing `Pilot.MemberIdentityConflictMessage` «تعارض هویت؛ ابتدا یکی از هویت‌ها را رفع کنید.».
  4. Existing persisted conflict state (legacy seeds) stays readable/flagged and unmodified (C11D read-only; no auto-resolution). `CreateStaff` guard unchanged. No new access/grant; no financial effect.
- **Reproduction tests (`C11E_IdentityTransitionsRejectNewConflicts`, StageFact):** (1) unclassified member registered as PENDING representative via member route → owner customer-link on the same member → 400 conflict message, profile unchanged; (2) customer-scoped `POST /api/customers/{id}/representatives` with a `telegramUserId` equal to a customer profile's `TelegramUserId` → 400 conflict message, no rep created; (3) `PUT` PENDING representative changing `telegramUserId` to a customer profile's `TelegramUserId` → 400; (4) grant a PENDING rep whose `TelegramUserId` equals a customer profile's `TelegramUserId` → 400; (5) legacy `/api/customer-sender` enable for a customer profile's `TelegramUserId` → 400; (6) editing the same profile/rep without crossing identities still succeeds (no false positive) and the existing C11D/C11E conflict tests stay green.
- **Phase A:** `FullyQualifiedName~C11D_|FullyQualifiedName~C11E_|FullyQualifiedName~TMEM_|FullyQualifiedName~C11B_|FullyQualifiedName~CustomerManagement|FullyQualifiedName~CustomerApproval`. **Phase B:** full backend suite; `run-round.cjs --all --lanes 1` (23, 41, 42, 46); graphify fresh + `--check`.
- **Stop:** Q-38 not confirmed; any existing test message changed; any change to `CreateStaff`/C11D read model; any auto-resolution of legacy conflicts.

### C11J — Deactivated staff actor fails closed for Manager scope and in-flight mutations (A05)
- **Depends:** `C11B`, `C11D`, `C11E` (done). **Estimate:** 1.5–2 h. **Files:** `server/StaffDirectory.cs` (`ManagerScopeFor` :79-87; new `IsCurrentActor`), `server/SensitiveApproval.cs` (`WithPanelApproval`/`WithCustomerApproval` :362-386), tests `tests/GoldSettle.Tests/StaffManagementTests.cs` (+ `ManagerPolicyTests` regression). No schema change.
- **Contracts:**
  1. `ManagerScopeFor(telegramId)`: when a directory entry exists, return the scope only if `entry.Role == StaffRole.Manager && entry.Active`; otherwise `null` (a directory entry still supersedes legacy config scope when inactive — no fallback to `managerSettings.Scopes` for ids that have a directory entry). Legacy config scope only when no directory entry exists (unchanged).
  2. Add `Pilot.IsCurrentActor(StaffAccount actor)`: if a directory entry exists for `actor.TelegramId` → `entry.Active && entry.Role == actor.Role && entry.TokenSha256 == actor.TokenSha256`; else a legacy config account with the same `TelegramId`/`Role`/`TokenSha256` exists and no directory entry supersedes it.
  3. In `WithPanelApproval`/`WithCustomerApproval` (both already hold `lock (gate)`), resolve `context.Items[typeof(StaffAccount)] as StaffAccount`; if null or `!IsCurrentActor(actor)` → `throw new ScopeDenied()` **before** `mutate()`. No behaviour change for active actors (config staff and active directory entries).
  4. `RequireManagerCommands`/`CanManage` need no new call (inactive entry now yields null scope); role change mid-flight already yields null scope for non-Manager.
- **Reproduction tests (`C11B_DeactivatedActorFailsClosedForManagerScopeAndInFlightMutation`, StageFact):** create Manager 601 scope `["12"]`, issue key; capture the `StaffAccount` via `pilot.AuthenticatePanel(hash)`; deactivate 601 (existing approval flow); assert `pilot.ManagerScopeFor(601) is null`, `pilot.IsCurrentActor(stale) == false`, `pilot.PreviewPolicy(stale, validRule)` and `pilot.ConfirmPolicy(stale, id)` throw `ScopeDenied`, fresh HTTP request with the old key → 401 (existing), and an active Manager still works (positive control).
- **Phase A:** `FullyQualifiedName~C11B_|FullyQualifiedName~C11D_|FullyQualifiedName~C11E_|FullyQualifiedName~ManagerPolicy`. **Phase B:** full backend suite; `run-round.cjs --all --lanes 1` (42, 46); graphify fresh + `--check`.
- **Stop:** any change to active-actor behaviour; any change to legacy config staff acceptance; a deactivated manager still getting a scope.

### V09 — Early environment preflight checks (T04)
- **Depends:** `V03` (done). **Estimate:** 1–1.5 h. **Files:** `tests/e2e-real/lib/harness.cjs` (new exported `preflight()`), `tests/e2e-real/run-round.cjs` (call at start of `runRound` before `publishPanel`; map failure to `CliError` exit 2), optional additive call in `createEnvironment()` so standalone scripts fail before fixture generation. No application change.
- **Contracts:**
  1. `preflight()` checks: `GOLDSETTLE_TEST_PG` set and DB name is not `goldsettle_stage_local`; `require.resolve('playwright')` succeeds; `CHROMIUM_PATH` (if set) exists as a file; `web/dist/index.html` exists; `dotnet --version` exits 0. Returns/throws one explicit message listing every missing item (never prints `GOLDSETTLE_TEST_PG` value or secrets).
  2. `run-round.cjs` runs preflight first (before `mkdtemp`/publish/build/templates) and exits 2 on failure with the clear message; existing CLI guards unchanged (`--scripts`, `--lanes`, `--cleanup-round`, report-dir, name guards).
  3. `createEnvironment()` calls `preflight()` before `generateFixture` so a missing `NODE_PATH` does not leave a fixture DB behind; existing script behaviour with a complete environment unchanged.
  4. Do not change `scripts/run-backend-suite.mjs` (its GOLDSETTLE_TEST_PG warning stays as V04 delivered).
- **Acceptance:** with `NODE_PATH` unset (or `web/dist/index.html` temporarily absent in an isolated copy), `node tests/e2e-real/run-round.cjs --scripts 01 --lanes 1` exits 2 with the message **before** `dotnet publish`/template generation; `node tests/e2e-real/01-baseline-login-dashboard-report.cjs` fails fast on missing `NODE_PATH` without creating a fixture; valid env passes unchanged.
- **Phase A:** `node -e "require('./tests/e2e-real/lib/harness.cjs').preflight()"` with valid/invalid env; round CLI guard checks. **Phase B:** full backend suite; `run-round.cjs --all --lanes 1`; affected L1 `tests/e2e/run-all.cjs`; graphify fresh + `--check`.
- **Stop:** any change to round summary schema, script selection or test behaviour; preflight printing the PG connection string; skipping checks by default.

## 4. Proposed order and rationale

Proposed tracker `order` insertion (after C11U4 is committed; `C11U3` stays in place):

`… C11C → V06 → V07 → V08 → C11U3 → C11D → C11E → C11U4 → C11F → C11G → C11H → C11I → C11J → V09 → E07 → …`

- **C11U4 first:** already in progress in its own session; untouched by this amendment.
- **V06, V07, V08 before C11U3:** the smallest high-impact reliability fixes. V06 removes the template-clone flake that caused 2 of 4 failed C11E rounds; V07 removes the `42-staff-users` picker race that failed the C11U4 G3 round (live log above) and 2 C11E rounds; V08 aligns the fixture cleanup/create DROP/CREATE timeouts with the 240 s constant, directly tied to the still-pending V02 G4 (teardown-only Docker DROP failure). Each is test-only, a few lines, sonnet-sized, and directly shrinks the cost of every remaining card's Phase B L3-real round.
- **Then C11U3** (S-14 Groups UI — the next ready business card; unaffected by these fixes).
- **C11F, C11G, C11H before E07:** confirmed data/contract defects in the group/member/access workstream (archive history loss; stale conflict version; restricted membership mapping). E07's journey explicitly exercises disconnect/archive/conflict resolution and member observation/leave, so these must be fixed and covered before E07 acceptance. They touch disjoint files (`Pilot.cs`/`CustomerGroups.cs`/`GroupMembers.cs`) and are independent cards.
- **C11I (A06) and C11J (A05) before E07:** small, confirmed, rule-aligned fixes (`Q-31` “conflict blocks new grants”, “deactivated accounts fail closed immediately”); they protect the same E07 journey (conflict member blocked; deactivation → 401). Kept as separate cards because they touch different files (Customers/CustomerRepresentatives vs StaffDirectory/SensitiveApproval) and different tests.
- **V09 before E07:** small preflight improvement (lower evidence than V06–V08, so placed after the business cards; still reduces wasted setup on misconfigured environments for E07's large journey).
- **E07 after all of the above:** E07's `dependsOn` becomes `["C11U3","C11U4","E01","C11F","C11G","C11H","C11I","C11J"]` so the selector enforces the “before E07” rule.
- **After E07 acceptance:** the owner's established priority is **OCR evaluation and accuracy improvement** (immediately after Telegram group/member/access management and its required defect fixes and E07 acceptance), **without** expanding OCR into automatic receipt acceptance — **D13 remains deferred**. No OCR evaluation card is created in this amendment (it needs its own owner-approved workstream definition; recorded here as the owner-stated priority to preserve).
- **Deferred:** A07 (duplication/perf; no measurable impact), T05 (symptom; re-measure), A02 (owner question Q-37).

## 5. Owner questions / pending confirmations — RESOLVED 2026-12-30 (`OWNER-DECISIONS.md` §W)

| ID | Question | Current code fact | Recommended default |
|---|---|---|---|
| **Q-37** (A02) | On deactivation or panel-role change of a staff directory entry, should the retained Telegram-plane grants (`Group.Roles`, sender access, representative status) be revoked automatically, or stay independent until explicitly changed in S-15? | Panel access fails closed immediately (401). `Group.Roles`/sender/representative are never changed by staff update/deactivate; Manager/Support directory roles cannot exercise group roles (`HasRole` requires Operator/Accountant); reactivation + new key restores a retained group role. | Leave planes independent (current design: S-16 note «نقش گروه تلگرام و دسترسی اپ مشتری جداگانه‌اند و از این صفحه تغییر نمی‌شوند»); if the owner wants automatic revocation, open a separate card. |
| **Q-38** (A06) | Confirm that a transition that would create a new identity conflict (customer↔representative overlap, customer link to a representative, representative for a customer-profile Telegram id, legacy sender for a customer) must be rejected fail-closed with «تعارض هویت؛ ابتدا یکی از هویت‌ها را رفع کنید.» (existing persisted conflicts stay flagged, no auto-resolution)? | Transitions currently create new conflicts silently (see A06 evidence). | **Yes — reject** (aligns with Q-31 “conflict blocks new grants” and C11E conflict guard). |
| **Q-39** (A04) | Confirm amending the C10A mapping contract so `restricted` maps to present only when Telegram `is_member` is true (`false` → left; absent → current present), for both `chat_member` and `my_chat_member`? | `restricted` always maps to present / currently member (`server/GroupMembers.cs:84-113`). | **Yes** — Telegram Bot API `ChatMemberRestricted.is_member` semantics; no other mapping change. |

**Resolved 2026-12-30 (OWNER-DECISIONS.md §W):** **Q-37** answered — three access planes independent; deactivation revokes panel access immediately; directory role change enforced immediately; retained Telegram-plane assignments never silently deleted, managed explicitly with audit; an old assignment never bypasses a current authorization restriction; role-matrix reconciliation and flagged ambiguities recorded in §W (no policy invented). **Q-38** APPROVED — reject operations that would create a new prohibited identity conflict; validate the proposed final identity state; preserve existing explicit resolution paths; no silent removal/merge (C11I). **Q-39** APPROVED — normalize restricted membership by `is_member`; false = not currently a member; missing/malformed handled conservatively without fabricating membership (C11H; C10A sentence amended).

## 6. Revision 4.7 tracker amendment mechanics — APPLIED 2026-12-30 (after C11U4 completed and pushed)

- Machine-readable amendment: `docs/review/2026-12-30-rev4.7-tracker-amendment.json` (schema `goldsettle-tracker-amendment-v1`). It contains the 9 new task objects (same shape as tracker tasks: `id,title,dependsOn,ownerGate,status,handoff,commitSha,gates,designRef,implementation,e2eScenarios`), `order` insertions, `taskUpdates` (E07 `dependsOn`), `revisionApproval` (revision 4.7, `approved: false`, `requiredFor` = the 9 new ids), `ownerQuestions`, `corrections`, `countsAfterApply`, and the apply recipe.
- **APPLIED 2026-12-30:** after `C11U4` was completed and pushed as `done` and the owner approved revision 4.7 (OWNER-DECISIONS §W), the nine cards were appended to `docs/review/2026-12-23-task-tracker.json` as `ready`, the order insertions and `E07` `dependsOn` additions were applied, `revisionApproval` rev 4.7 set `approved: true` (rev 4.6 approval preserved in `revisionApprovalHistory`), and the planning documents were reconciled. `handoffs/C11U4.md` and the C11U4 commits were not modified.
- **After approval:** set `revisionApproval.approved = true`, flip the 9 new tasks from `blocked-owner` to `ready`, append the order insertions, add E07 `dependsOn` entries, append the `corrections` entry, set `revision: "4.7"`, `updated` date; document the approval verbatim in `docs/review/discovery-v0.9/OWNER-DECISIONS.md` (new section §W) and update `docs/review/2026-12-23-task-breakdown.md` (new cards + C10A mapping sentence), `docs/review/2026-12-23-decision-list.md`, `docs/review/2026-12-23-kickoff-prompt.md`, `docs/review/2026-12-23-consolidated-development-replan.md` (§2 order/§3.8/§5.4), `AGENTS.md` review section, and `tests/README.md` only as needed; run `node scripts/next-review.mjs` to validate (expected next eligible while pending: `C11U3` if C11U4 is done and 4.7 is not yet approved; after approval and C11U4 done: **`V06`**).
- **Counts (applied, rev 4.7 APPROVED 2026-12-30):** **99 tasks** — done 40 (incl. C11U4), ready 18 (`V06`, `V07`, `V08`, `C11U3`, `C11F`, `C11G`, `C11H`, `C11I`, `C11J`, `V09`, `D05U`, `D08A1`, `D02A`, `D03A1`, `D06A1`, `D06B1`, `D07A`, `D09B`), blocked-owner 0, blocked-prereq 19 (incl. `E07`), blocked-external 1 (`D10`), deferred 21; `node scripts/next-review.mjs` → **next eligible `V06`**.

## 7. Preserved constraints

- Completed tasks, handoffs, `tasks/Acceptance.csv` history, `docs/review/mockup-b/progress.json`, `docs/review/discovery-v0.9/progress.json`, MVP `progress.json` and all approved decisions (§L, §P, §Q, §R, §S, §T, §U, §V) are unchanged.
- G0–G7 gates, three-phase verification (rev 4.5/4.6), V01–V05 tooling, 64-char access-key auth, Telegram independent approval, mock-only safety, 18:00 Tehran cutoff, P01 blocked, D13 deferred, retired scope, open gates Q-15/Q-26 (D10 only), edge flags `EDGE-Q03-1`/`EDGE-Q09-1`/`EDGE-Q09-2` are preserved.
- No production writes, no real Telegram/Kimia, no application database access, no committed private data.
