# GoldSettle — Sonnet Task Breakdown (Revision 3.5 — 2026-12-24 Q-17 UI/UX design pack & Sonnet implementation plan + owner Q-02 approval of F01–F05 + Q-03/Q-04 + Mockup-B UI audit corrective cards)

> **Revision 3.5 (2026-12-24, UI/UX design & planning only — no implementation):** Q-17 design pack delivered for owner review — `docs/review/ui-design-2026-12-24/` (clickable prototype, boards, design system, index), `docs/review/2026-12-23-ui-specs.md` rev 1.0 (S-01…S-13 exact specs; approvals **pending**) and `docs/review/2026-12-24-q17-ui-implementation-plan.md` (per-card Sonnet plan: files, contracts, steps, L3-real E2E scenarios, visual acceptance, commands, rollback, DoD, kickoff prompt). New cards **`D01U`** (trade registry/approval/valuation/obligation/mock posting UI, S-02; depends `D01C`, `E01`) and **`D01DU`** (post-approval trade amendment/cancel UI, S-13; depends `D01D`, `E01`; Q-05 + Q-17), both `blocked-owner`; `E02` dependsOn adds `D08AU` and `D01U`. All `*U` cards stay `blocked-owner` until the owner approves their screen code; no business rule invented; no application/test code changed. Readiness: 68 tasks — done 9 (`T00`, `T01`, `Q01`, `E01`, `C10A`, `D01A`, `U01`, `U02`, `F01`), ready 12 (`F02`–`F05`, `U03`, `C10B`, `UXC1`–`UXC5`, `D01B`), blocked-owner 29, blocked-prereq 8, blocked-external 1, deferred 9. Next eligible: **F02**.

> **Revision 3.4 (2026-12-24, docs only):** owner **Q-02 approved** verbatim in `OWNER-DECISIONS.md` §E: remediation batches B and C (`F01`–`F05`: F-03 GET/RecoveryHeld, F-04 contiguous IDs, F-05 Telegram unauthorized-write throttle, F-06 constant-time owner code, F-07 injected clock), preserving all business rules and security controls; F-08 stays deferred/backlog and real Kimia integration remains P01 pending. `F01`–`F05` owner gate updated and set `ready` (dependency `T00` done); no other card/decision/status changed. (Readiness at rev 3.4: `U01` and `U02` done 2026-12-24; `F01`–`F05`, `U03`, `C10B`, `UXC1`–`UXC5`, `D01B` ready.)

> **Revision 3.3 (2026-12-24):** (1) Owner decision **Q-04/OI-25** recorded — decimal **Half-up** rounding to two decimal places for all gold-weight calculations regardless of buy/sell direction (10.124 → 10.12 g; 10.125 → 10.13 g; 10.126 → 10.13 g), full calculation precision until the final rounding step; supersedes earlier customer-favoring wording. `D01B` acceptance criteria updated in this file and `D01B` unblocked (status `ready`, dependency `D01A` done). (2) Owner decision **Q-03/OI-14** recorded — Kimia is the authoritative source of customer balances when Kimia, Ganjineh and the settlement system disagree; reconciliation owner and exact as-of rule remain explicitly open (no policy invented). (3) Added Mockup-B UI/UX corrective cards `UXC1`–`UXC5` from `docs/review/2026-12-24-mockup-b-implementation-audit.md` + `docs/review/2026-12-24-mockup-b-ui-corrective-plan.md`, ordered after `C10U` in Phase 1. (4) Readiness reconciled: `U01`–`U03`, `C10B`, `D01B` → `ready`; `E04`–`E06` → `blocked-owner` (open owner gates) while prerequisites remain unmet. No implementation started; docs only. **Addendum 2026-12-24:** `UXC1` revised for the owner's login-screen visual-quality concern — full login composition vs approved Mockup B (heading, hierarchy, spacing, branding, form/action layout), production-safe adaptation of demo-only content without fake role selection or auth change, side-by-side desktop/mobile light/dark screenshots and **explicit owner visual acceptance before done** (new audit gap `G-13`); all other cards/decisions/statuses unchanged.

> **Revision 3.2 (2026-12-23):** two targeted planning corrections only, no approved decision changed and no implementation started: (1) added `C10A`, `C10B`, `C10U` for the approved 2026-12-21 C-10/OI-11 member-discovery baseline that Q01 verified as missing; (2) `E01` is ordered before `U01`–`U03` and is now a `dependsOn` prerequisite of `U01`–`U03`, every UI card (`*U`) and `E02`–`E06`, so no UI card may use a fixture-intercepted test as `G3` acceptance.

Binding companion to `docs/review/2026-12-23-consolidated-development-replan.md` (rev 3.5). For every UI card, the exact design/spec is `docs/review/2026-12-23-ui-specs.md` (screen code S-xx) with the prototype/boards in `docs/review/ui-design-2026-12-24/`, and the per-card Sonnet steps/E2E/DoD are in `docs/review/2026-12-24-q17-ui-implementation-plan.md`; Q-17 approvals remain pending until the owner approves each screen code. Every card is one Sonnet session. **No card may start before Q-00 approval and its own `dependsOn` + `G0` gates are satisfied.** Each card must produce its own per-task gate evidence in `docs/review/2026-12-23-task-tracker.json` (`G0`…`G7`, see plan §0).

## Common conventions (apply to every card)

- **Read first:** `AGENTS.md`, plan rev 3, this card, `docs/review/2026-12-23-decision-list.md`, `docs/review/discovery-v0.9/OWNER-DECISIONS.md`, the relevant existing tests/source.
- **Common commands:**
  - `python scripts/code_graph.py` (before editing; identify callers/tests)
  - `dotnet build server/GoldSettle.csproj --nologo` (G1)
  - `dotnet test tests/GoldSettle.Tests/GoldSettle.Tests.csproj --logger "console;verbosity=normal"` with disposable `GOLDSETTLE_TEST_PG` (G2/G4); card-specific filter below.
  - `cd web && npm ci && npm run build` if `web/` changed (G1).
  - Playwright: `NODE_PATH=<folder with playwright> CHROMIUM_PATH=<chrome path> GOLDSETTLE_TEST_PG=<disposable pg> node <script>` (G3); never `page.route('**/api/**', …)` for L3-real.
  - `git add <intended files> && python scripts/code_graph.py && python scripts/code_graph.py --check` (G5); record nodes/edges/source SHA256.
  - Commit message `<ID>: <summary>`; push to `origin/main`; verify remote SHA and handoff visibility (G7). If push fails, task stays open.
- **Rollback (all cards):** source rollback = `git revert <task sha>` (or restore previous binary) with service stopped; schema changes are additive/forward-only — preserve new tables, do not drop historical rows in production; for disposable test DBs delete the disposable database only. Record the card-specific rollback note in `handoffs/<ID>.md`.
- **Do not** implement code from a blocked/owner-open item, invent policy/numeric values, touch MVP/historical trackers, or skip tests. If a required tool/PG/Playwright is unavailable, stop with blocker recorded.
- **UI cards (`*U`, incl. C10U, D01U, D01DU)** require owner UI approval (Q-17) recorded as `G0` before any code; the exact per-screen spec is already delivered in `docs/review/2026-12-23-ui-specs.md` (rev 1.0) and the per-card steps/E2E/DoD in `docs/review/2026-12-24-q17-ui-implementation-plan.md`. `G0` must quote the owner's explicit approval of the screen code from `ui-specs.md` §18 (delivery alone is not approval); any change to an unapproved detail (open owner gate) stops for owner decision. Reuse mockup-B shell/tokens (`web/src/style.css`), Vazirmatn, RTL, light/dark, Persian dates via `PersianDateInput`/`persianDate.js`, existing nav patterns, and preserve existing selectors.
- **`E01` is a hard prerequisite of every UI card (`*U`, `C10U`) and of `E02`–`E06`.** `G3` must be executed with the `tests/e2e-real/` harness (real Chromium → real compiled panel → real API host → disposable PostgreSQL, no `/api/**` interception, DB/API assertions). Fixture-intercepted `tests/e2e/01…13-*.cjs` and mocked `tests/ui-*.cjs` are supplementary L1 only and cannot satisfy `G3`. Do not start a `*U` card while `E01` is not `done`.

---

## Phase 0 — Governance and truth

### T00 — Record existing + approved decisions; activate tracker (docs only)
- **Why / requirement:** RV-02; OWNER-DECISIONS has blank rows for already-approved decisions (C-08/OI-05, C-10/OI-11, plan/E2E priority); new tracker must become authoritative without falsifying history.
- **Owner gate:** Q-00 plan approval. Records already-approved decisions verbatim (Q-01 is a recording action, not a new question); B-01…B-19 clarifications are already recorded in `OWNER-DECISIONS.md` §D and decision list rev 3.1.
- **Files:** `docs/review/discovery-v0.9/OWNER-DECISIONS.md`, `docs/review/2026-12-23-decision-list.md` (add `Recorded:` answer columns/links), `docs/review/2026-12-23-task-tracker.json` (set `planApproved: true`, statuses accordingly; no code/tests), `handoffs/T00.md`.
- **Steps:**
  1. Copy verbatim into OWNER-DECISIONS: C-08/OI-05 (pending PAYA/SATNA counts as paid if all controls pass; collection independent — `tasks/00-START.md`), C-10/OI-11 (leave flag + notification only; bot admin not required; assignable roles Operator/Accountant — S22/UX proposal), Section C plan approval and E2E-first priority (owner 2026-12-22). Use original dates; do not invent policy.
  2. Record the owner’s Q-00 approval and every other answered Q with date/quote.
  3. Update tracker only for completed docs/governance (no other task marked done).
  4. Do **not** edit history: MVP `progress.json`, `tasks/Acceptance.csv`, old discovery `progress.json`, handoffs.
- **Acceptance:** valid JSON; `node scripts/next.mjs` still `32/32 completed`; no source/test diff; diff limited to listed docs + handoff.
- **Stop:** referenced decision text not found verbatim → stop and ask owner.

### T01 — Doc / README / stale-prompt reconciliation (docs only)
- **Depends:** T00. **Files:** `docs/review/discovery-v0.9/README.md`, `docs/review/discovery-v0.9/KICKOFF-PROMPT.md` (replace with pointer to new prompt), `docs/review/discovery-v0.9/progress.json` (mark historical, clear stale `current`/blockers/gates note; do not reuse shared gates), `tasks/00-START.md` (fix “S26 remains next MVP card” sentence), `tests/README.md` (evidence taxonomy L1/L2/L3-real; kickoff/plan pointer), `docs/capabilities.md` + `tasks/S04.md` WhatsApp removal (approved C-07/B-17), `handoffs/T01.md`.
- **Steps:** replace stale prompt text with pointer; add “historical/superseded” banner to old discovery tracker/README; keep all decisions; clarify `tests/e2e` is L1 supplementary; no code.
- **Acceptance:** grep finds no stale “UX-B3 staged”/“S26 next” claims; JSON valid; no source/test diff.
- **Stop:** WhatsApp removal scope ambiguous → stop and ask; do not touch code paths (none exist).

### Q01 — Requirement/evidence traceability register (docs only)
- **Depends:** T00. **Files:** `docs/review/2026-12-23-requirements-traceability.md`, `tests/README.md` pointer, `handoffs/Q01.md`.
- **Steps:** one table across BR-01…BR-24, OI-01…OI-27, C-01…C-12, 2026-12-21/23 owner decisions, RV-01…RV-13 → implementation file/test name/evidence class (L1/L2/L3/Unit)/verified/external/missing → responsible card or deferred ID. Cite only existing tests; mark missing. No test changes.
- **Acceptance:** every row has a disposition; no claim that fixture UI is backend E2E.
- **Stop:** unknown test → mark missing, do not guess.

---

## Phase 1 — Remediation and evidence infrastructure

### E01 — Real browser→API→PostgreSQL E2E harness + baseline journey
- **Owner gate:** plan approval. **Prerequisite for:** `U01`–`U03`, every `*U` card, `C10U`, and `E02`–`E06` (none of them may start before this card is `done`). **Files:** `tests/e2e-real/lib/harness.cjs`, `tests/e2e-real/lib/seed.cjs`, `tests/e2e-real/01-baseline-login-dashboard-report.cjs`, `tests/GoldSettle.Tests/RealE2EFixture.cs` (fixture generator gated by `GOLDSETTLE_REAL_E2E_FIXTURE`), `tests/README.md`, `handoffs/E01.md`.
- **Steps:** build harness to generate temp config + synthetic staff tokens, create/reuse disposable PostgreSQL database (`GOLDSETTLE_TEST_PG`), seed synthetic state via real public APIs or test-only generator (never production backdoor), publish/start real server on loopback with `web/dist` in wwwroot, launch Chromium, **do not intercept `/api/**`**, assert real API calls hit loopback server and DB persists; baseline journey login→dashboard→D11 report→role switch; fail on console/page/non-loopback errors; write report JSON to temp.
- **E2E (L3-real):** `E2E-E01-1` baseline journey passes against real API+PG; a deliberate DB-less/unreachable server fails the test (proves not fixture/mocked).
- **Commands:** common + `dotnet test ... --filter "FullyQualifiedName~RealE2E"` (fixture), then `node tests/e2e-real/01-baseline-login-dashboard-report.cjs` with env (`GOLDSETTLE_TEST_PG`, `NODE_PATH`, `CHROMIUM_PATH`).
- **Acceptance:** harness + baseline pass; zero `page.route` on `/api/**`; no secrets/fixtures committed; docs updated; graphify/check (test code tracked). The fixture-UI suite `tests/e2e/01…13-*.cjs` stays L1 supplementary; after E01 every UI card (`*U`, `C10U`) and `E02`–`E06` must run its `G3` against this harness.
- **Stop:** cannot create disposable PG or spawn server → record blocker; do not fall back to fixture UI.

### F01 — F-03: read-only GET must not persist under RecoveryHeld
- **Owner gate:** Q-02 approved 2026-12-24 (batch B; owner instruction in `OWNER-DECISIONS.md` §E: «I approve Q-02: remediation batches B and C (F01–F05). Preserve all business rules and security controls. Keep F-08 deferred and real Kimia integration pending.»). **Files:** `server/RuntimeStore.cs`, `server/PartnerDossier.cs`, maybe `server/TransactionalStore.cs`, `tests/GoldSettle.Tests/ReviewFixTests.cs` (new or RecoveryTests.cs), `handoffs/F01.md`.
- **Steps:** follow `docs/review/2026-12-21-code-review-fix-plan.md` §F-03: add `RuntimeStore.AppendAudit(Activity item, int expectedId)` single-row insert asserting id alignment, fail-closed/faulted on mismatch; rewrite `Pilot.DossierAudit` to return immediately if `RecoveryHeld`, use `AppendAudit` in relational mode, rollback-by-count in JSON; do not change general `Pilot.Save()` recovery behavior; verify next full save idempotency/alignment.
- **State/interface:** no new API; GET `/api/customers`, `/api/state`, dossier/history paths must leave JSON bytes / relational projection/Orders/Inbox identical during hold.
- **E2E (L2):** `E2E-F01-1` JSON recovery hold GET state/customers → 200, Activity count + store.json bytes unchanged; `E2E-F01-2` relational StageFact GET customers → exactly one Audit row, other row hashes unchanged; `E2E-F01-3` non-hold audit still recorded once.
- **Commands:** common + `dotnet test ... --filter "FullyQualifiedName~ReviewFix|FullyQualifiedName~Recovery"`.
- **Acceptance/rollback/stop:** tests green; full regression; graphify/check; revert commit on rollback. Stop if `AppendAudit` alignment cannot be guaranteed or recovery fixture cannot be reproduced.

### F02 — F-04: contiguous ID validation at load/import
- **Owner gate:** Q-02 approved 2026-12-24 (`OWNER-DECISIONS.md` §E; preserve all business rules and security controls; F-08 deferred; real Kimia pending). **Files:** `server/Pilot.cs`, `server/TransactionalStore.cs`, `tests/GoldSettle.Tests/ReviewFixTests.cs`/`StageTests.cs`, `handoffs/F02.md`.
- **Steps:** add `ValidateStateIdentity()` (messages/orders `Id > 0` and `Id == index + 1`) called in `Pilot` constructor after load before `BootstrapCustomers` (both JSON/relational); same check in `LegacyStage.Import` before inserts; no auto-renumber; Persian error message.
- **E2E (L2):** `E2E-F02-1` JSON `[1,3]` refuses boot, `[1,2]` loads; `E2E-F02-2` legacy stage with gap rejected before writes.
- **Commands:** common + filter `ReviewFix|Stage`.
- **Acceptance/stop:** tests green; existing fixtures valid; stop if valid fixture fails — investigate, never loosen guard.

### F03 — F-05: throttle unauthorized Telegram audit writes
- **Owner gate:** Q-02 approved 2026-12-24 (batch C; `OWNER-DECISIONS.md` §E; preserve all business rules and security controls; F-08 deferred; real Kimia pending). **Files:** `server/Pilot.cs` (`RejectCommand`, `QuarantineTelegram`, map), Telegram/fake tests, `handoffs/F03.md`.
- **Steps:** per `(chat,user)` 60-second in-memory throttle for `authorization_denied` and `intake_quarantine` under `lock(gate)`; keep first event/window; bound map (>10,000 clear); authorized paths unchanged.
- **E2E (L2):** `E2E-F03-1` 5 unauthorized commands in 1 min → 1 activity row; +61s → 2nd; `E2E-F03-2` same for quarantine photo; `E2E-F03-3` existing S02/S06 first-quarantine green.
- **Commands:** common + filter Telegram/Intake/S06 tests.
- **Acceptance/stop:** tests green; graphify/check. Stop if existing tests require a row per repeat → ask.

### F04 — F-06: constant-time owner bootstrap code
- **Owner gate:** Q-02 approved 2026-12-24 (`OWNER-DECISIONS.md` §E; preserve all business rules and security controls; F-08 deferred; real Kimia pending). **Files:** `server/Pilot.cs` (`TryOwn`), `handoffs/F04.md`.
- **Steps:** exact `CryptographicOperations.FixedTimeEquals` on UTF-8 bytes with length mismatch false, per fix plan §F-06; existing S06 `/owner` tests unchanged.
- **Acceptance:** S06 tests green; diff limited; graphify/check. Stop if any test depends on old comparison.

### F05 — F-07: injected clock in AddOfflineSample
- **Owner gate:** Q-02 approved 2026-12-24 (`OWNER-DECISIONS.md` §E; preserve all business rules and security controls; F-08 deferred; real Kimia pending). **Files:** `server/Pilot.cs` (`AddOfflineSample`), tests, `handoffs/F05.md`.
- **Steps:** `var sent = clock.GetUtcNow();`; add test with fixed `TestClock` asserting sample messages `SentAt == clock.GetUtcNow()`.
- **Acceptance:** test + existing offline tests green; graphify/check.

### U01 — CustomerApp payment labels for `successful`/`corrected`
- **Depends:** `E01` (done). **Owner gate:** plan approval. **Files:** `web/src/CustomerApp.jsx`, `tests/e2e-real/20-customer-app-labels.cjs` (new L3-real script on the E01 harness), `tests/ui-customer-app.cjs` (L1 supplementary only), `handoffs/U01.md`.
- **Steps:** add explicit Persian labels for `successful` and `corrected` using existing S21 vocabulary; no fallback raw enum; keep markup/names; assert labels in UI test.
- **E2E (L3-real, mandatory G3):** `E2E-U01-1` real Chromium → real panel → real API host → disposable PG: payment statuses render the Persian labels for `successful` and `corrected` (no raw enum), persisted status read back from the real API. The fixture-intercepted `tests/e2e/11-customer-app.cjs` / `tests/ui-customer-app.cjs` remain supplementary L1 evidence only.
- **Acceptance:** web build, UI test, existing customer app tests; graphify/check.

### U02 — CustomerApp min/max Persian-digit normalization
- **Depends:** `E01` (done). **Owner gate:** plan approval. **Files:** `web/src/CustomerApp.jsx`, `tests/e2e-real/21-customer-app-digits.cjs` (L3-real on the E01 harness), `tests/ui-customer-app.cjs` (L1 supplementary), `handoffs/U02.md`.
- **Steps:** normalize Persian/Arabic-Indic digits for `minimum`/`maximum` same helper as `count`; validation unchanged; API contract unchanged.
- **E2E (L3-real, mandatory G3):** `E2E-U02-1` `۱۲۳`/`١٢٣` entered in the real panel → payload `123` stored/read back via real API + PG; non-digits rejected with the API contract unchanged.
- **Acceptance:** web build + UI tests.

### U03 — Persistent manager-policy confirmation notice
- **Depends:** `E01` (done). **Owner gate:** plan approval. **Files:** `web/src/ManagerDashboard.jsx`, `tests/e2e-real/22-manager-policy-notice.cjs` (L3-real on the E01 harness), `tests/ui-manager-dashboard.cjs` (L1 supplementary), `handoffs/U03.md`.
- **Steps:** keep success notice visible after reload/refresh until dismissed/navigation; preserve two confirm calls (null then approval header, identical body).
- **E2E (L3-real, mandatory G3):** `E2E-U03-1` notice remains visible after a real reload against the real API/PG; existing dashboard UI contracts unchanged.

### C10A — Member observation model + `chat_member` intake + `/member` enrollment fallback (approved 2026-12-21 C-10/OI-11 baseline)
- **Owner gate:** plan approval (Q-00); baseline owner decision 2026-12-21 recorded in `docs/review/discovery-v0.9/OWNER-DECISIONS.md` C-10/OI-11 and `docs/review/2026-12-21-sonnet-implementation-spec.md` Part 2. No new policy.
- **Source spec:** `docs/review/2026-12-21-sonnet-implementation-spec.md` §2.1 (T-MEM-1) and `docs/review/2026-12-21-panel-member-ux-proposal.md` §2. Approved rules: leave = flag + operator notification only, **no auto-revoke**; bot admin is **not** required; only `Operator`/`Accountant` are assignable from the member picker.
- **Files:** new `server/GroupMembers.cs` (partial `Pilot`); `server/Authorization.cs` (`SecurityProjection` trailing optional `List<GroupMemberObservation>? GroupMembers = null, List<GroupMemberEvent>? GroupMemberEvents = null`); `server/Pilot.cs` (`PilotState` lists; `BootstrapMemberObservations()` after `BootstrapRepresentatives()`); `server/RuntimeStore.cs`/`server/TransactionalStore.cs` (`Restore`/`Save`/`LegacyStage.Import`, `CurrentSchemaVersion` 14 → **15**); `server/Telegram.cs` (`Poll` `allowed_updates` adds `"chat_member"`, `"my_chat_member"`; `Handle` records member updates before message extraction and observes message senders; private `/member <code>` with forwarded/edited guards); `deploy/README.md` (schema note); `tests/GoldSettle.Tests/GroupMemberTests.cs`; `handoffs/C10A.md`.
- **Interfaces/records (append trailing; do not reorder existing fields):**
  - `sealed record GroupMemberObservation(long ChatId, long UserId, string? FirstName, string? LastName, string? Username, bool IsBot, string Source /* message|chat_member|admin|enrollment|legacy_grant */, DateTimeOffset FirstSeen, DateTimeOffset LastSeen, DateTimeOffset? JoinedAt, DateTimeOffset? LeftAt, int MessageCount, string Status /* present|left|unknown */, DateTimeOffset? FlaggedAt = null, long? AcknowledgedBy = null, DateTimeOffset? AcknowledgedAt = null);`
  - `sealed record GroupMemberEvent(Guid Id, long ChatId, long UserId, string Kind /* joined|left */, DateTimeOffset At, long? AcknowledgedBy = null, DateTimeOffset? AcknowledgedAt = null);`
- **Rules:** `chat.id` must be a connected group (`ActiveBinding` not null) and the actor must not be a bot (`userId > 0`); status mapping `member|administrator|creator|restricted` → `present`, `left|kicked` → `left`; on present→left set `Status="left"`, `LeftAt`, `FlaggedAt`, append a `left` event and `Log("group_member", chat, null, "user=...;kind=left")`, and **never touch** `Group.Roles`, `Group.Members`, `Representatives`, `Staff` or `CustomerProfiles`; left/unknown→present sets `present`, clears flag/ack, appends `joined`; same status only refreshes names/`LastSeen`; `ObserveSender` upserts `Source="message"` and increments `MessageCount`; startup bootstrap merges existing `Group.Members`, staff with a bound group, `CustomerProfile.TelegramUserId` and representative memberships as `Source="legacy_grant"`, idempotent per `(ChatId, UserId)`. `/member <code>` uses an in-memory 5-minute one-use code created by owner-only `StartMemberEnrollment` (chat must have an active binding); enrolment records an observation and **grants nothing**; ignored when edited or forwarded (`forward_origin`/`forward_date`/`via_bot`). All writes run inside the existing `capturing` boundary so the envelope and observation commit in one save; never call `Save()` directly from these methods.
- **E2E (L2):** `E2E-C10A-1` `chat_member` join then leave via real Telegram provider + fake Telegram → observation `left` with `FlaggedAt`, one `left` event, `Group.Roles`/`Staff` untouched (no auto-revoke); `E2E-C10A-2` message from an unauthorized sender creates an observation but no role/sender access; `E2E-C10A-3` `chat_member` for an unconnected chat or a bot is ignored; `E2E-C10A-4` `/member <code>` one-use, 5-minute expiry, grants nothing, rejected when edited/forwarded; `E2E-C10A-5` schema 14→15 upgrade/restart keeps all rows (JSON and `[StageFact]` PostgreSQL); `E2E-C10A-6` existing S02/S06 message tests stay green.
- **Commands:** common + `dotnet test ... --filter "FullyQualifiedName~GroupMember|FullyQualifiedName~Intake|FullyQualifiedName~Stage"`.
- **Acceptance:** all E2E pass; additive schema 15; no role/access change from observation or leave; regression; graphify/check.
- **Stop:** identity semantics or a Telegram update shape unclear → stop; never auto-revoke, never add a bot-admin requirement, never grant from observation.

### C10B — Owner/operator member APIs + leave flag/notification + restricted role assignment (approved C-10/OI-11 baseline)
- **Depends/gate:** C10A + plan approval (Q-00; Q-15 member-management permissions detail stays open and is **not** invented here).
- **Files:** `server/GroupMembers.cs` (new partial), `server/Program.cs` (routes + `/api/state` `memberAlerts`), `server/Pilot.cs` (`Allow` role guard), `tests/GoldSettle.Tests/GroupMemberTests.cs`, `handoffs/C10B.md`.
- **Interfaces/routes (all authenticated bearer):**
  - `GET /api/groups/{chatId}/members?search=&status=&page=&pageSize=` — `PanelAccess(false, Owner, Operator)`; owner any connected group, operator only groups where `HasRole(actor, chatId)`; returns `{ chatId, refreshedAt?, items: [{ userId, firstName, lastName, username, isBot, status, source, firstSeen, lastSeen, joinedAt, leftAt, messageCount, flaggedAt, role, staffRole, customerId?, customerCode?, representativeStatus?, senderAccess }], total, note }`; sort present, left, name; `note` explains observation-only coverage; no envelope content.
  - `POST /api/groups/{chatId}/members/refresh` — owner; calls `telegram.Call("getChatAdministrators", new { chat_id = chatId })`, merges admins as `Source="admin"`, `Status="present"`; Telegram failure → 400 safe `PilotException`, never 500.
  - `POST /api/groups/{chatId}/members/{userId}/role` — `ownerSensitive` + `PanelOperation("تعیین نقش عضو")`; body `{ role: 1|2|null }`; **reject Manager/Support/Owner with 400** in `Pilot.AssignMemberRole`; delegates to existing `Allow` through `WithPanelApproval` (independent Telegram approval required).
  - `POST /api/groups/{chatId}/members/{userId}/sender-access` — `ownerSensitive` + `PanelOperation("دسترسی فرستنده")`; body `{ enabled: bool }`; delegates to existing `SetCustomerSender` through `WithPanelApproval`.
  - `GET /api/member-events?unacknowledged=true` — `PanelAccess(false, Owner, Operator)`; group-scoped events newest first (`id, chatId, userId, displayName, kind, at, acknowledgedAt, acknowledgedBy`).
  - `POST /api/member-events/{id:guid}/ack` — group-scoped like above; sets `AcknowledgedAt`/`AcknowledgedBy`, idempotent, 403 out of scope.
  - `POST /api/groups/{chatId}/members/{userId}/customer-link` — owner; sets `CustomerProfile.TelegramUserId` only via existing edit rules + `expectedVersion`; never creates a customer.
  - `POST /api/groups/{chatId}/members/{userId}/representative` — owner; body `RepresentativeDraft` (groups default `[chatId]`); creates PENDING representative; grant stays on the existing `/representatives/{repId}/grant` approval.
  - `POST /api/groups/{chatId}/member-enrollment` — owner; returns `{ code, expires, command: "/member <code>" }`.
  - `/api/state`: add `memberAlerts = pilot.UnacknowledgedMemberAlertCount(actor)` (integer count only; no names) for owner/operator.
- **Rules:** `Allow` and `AssignMemberRole` accept only `StaffRole.Operator` or `StaffRole.Accountant` (null removes); Manager/Support/Owner rejected fail-closed; observation ≠ authorization (no role/access change without explicit owner action + existing independent approval); existing `ownerSensitive`/`WithPanelApproval`/version/audit paths reused, no second approval path.
- **E2E (L2):** `E2E-C10B-1` role assignment through the real `TelegramSensitiveApproval` (403 challenge → private `/approve` → exact body 200, replay 403, `role:3`/`role:4` → 400, operator token 403); `E2E-C10B-2` `sender-access` same approval flow; `E2E-C10B-3` owner/operator scope on `GET members` (operator without group role 403, with role 200, accountant 403); `E2E-C10B-4` leave event → operator sees unacknowledged event and `/api/state` `memberAlerts == 1`, ack → 0; `E2E-C10B-5` customer-link bumps customer version and representative is created PENDING only (no grant); `E2E-C10B-6` refresh merges synthetic admins from `FakeTelegram` and returns 400 on Telegram failure.
- **Commands:** common + `dotnet test ... --filter "FullyQualifiedName~GroupMember"`.
- **Acceptance:** all E2E pass; no role/access change without approval; leave never revokes; regression; graphify/check.
- **Stop:** Q-15 permissions/member-management detail is needed → stop and ask; do not invent permission rules beyond the recorded 2026-12-21 baseline.

### C10U — Member picker + operator leave notification UI (Q-17 UI approval)
- **Depends:** C10B + E01 (done) + Q-17 UI spec approval (the 2026-12-21 member-discovery UX baseline is approved; record the exact screen spec/G0 in `docs/review/2026-12-23-ui-specs.md` before coding).
- **Files:** `web/src/main.jsx` (new `GroupMembers` component in the «اتصال گروه‌ها» tab + nav badge/bell from `memberAlerts`), `web/src/Customers.jsx` (member picker in the representative form and customer Telegram-ID field), `web/src/ManagerDashboard.jsx` (helper pickers), `tests/e2e-real/23-group-members.cjs` (L3-real on the E01 harness), `tests/ui-group-members.cjs` (L1 supplementary), existing UI tests, `handoffs/C10U.md`.
- **UI spec:** member table per group (name, `@username`, numeric id `<bdi>` with copy, status chip حاضر/خارج‌شده/نیازمند بررسی, last seen, current role/customer link); role `<select>` limited to اپراتور (1), حسابدار (2), بدون نقش (""); sender-access control; «اتصال به مشتری…» picker limited to existing customer profiles; representative form picking a member then review→ثبت (PENDING); operator bell/count from `data.memberAlerts` and «علامت‌گذاری بررسی‌شده» ack; empty-state text that the bot only sees members who posted or whose membership event was received, with `/member` fallback; RTL/dark/mobile; existing selectors preserved.
- **E2E (L3-real, mandatory G3):** `E2E-C10U-1` real Chromium → real panel → real API host → disposable PG: owner picks an observed member, assigns Operator through the real approval dialog, sees the role persisted after reload; `E2E-C10U-2` role select offers only Operator/Accountant (never Manager/Support/Owner); `E2E-C10U-3` leave event shows the operator notification/badge and ack clears it; `E2E-C10U-4` existing UI contracts and `tests/ui-customers.cjs` stay green.
- **Acceptance:** web build, L3-real pass, existing UI tests, graphify/check.
- **Stop:** Q-17 spec not recorded or E01 not done → stop; do not ship a fixture-mocked test as G3.

### UXC1 — Login full composition (owner visual-quality concern), access-state UX and explicit owner visual acceptance (audit G-01, G-02, G-06, G-13)
- **Status:** ready (depends on T00 + E01, both done; approved Mockup-B baseline + owner login-visual instruction 2026-12-24; no new policy/screen/API/auth change). **Plan:** `docs/review/2026-12-24-mockup-b-ui-corrective-plan.md` §UXC1 (full-composition comparison table); audit `docs/review/2026-12-24-mockup-b-implementation-audit.md` G-01/G-02/G-06/G-13; reference `docs/review/mockup-b/reference/01-login-light.png`, `docs/review/mockup/src/views-core.js` 19–32, `base.css` 192–205, `b.css` 165–167, `DESIGN-REFERENCE.md` §3.3/§7.
- **Owner concern:** the login screen's visual quality must match the approved Mockup B full composition (heading, hierarchy, spacing, branding, form and action layout); demo-only content adapted to meaningful production-safe content; **no fake role selection and no authentication change**; side-by-side desktop/mobile light/dark screenshots + **explicit owner visual acceptance before done**.
- **Files:** `web/src/main.jsx`, `web/src/style.css`, `tests/e2e-real/30-login-access-states.cjs` (new L3-real), `tests/GoldSettle.Tests/RealE2EFixture.cs` (only if a synthetic support token is needed; test-only), `handoffs/UXC1.md`; temp-only gallery `%TEMP%/gs-uxc1/side-by-side/` (never committed).
- **Steps:** (1) **Composition (G-13):** brand lockup (`GS` + `GoldSettle` 19px + production-safe subtitle «دفتر تسویهٔ طلا · پنل کارکنان»), `<h1>ورود به پنل</h1>` (22px/800), intro lede «این پنل ویژهٔ کارکنان مجاز است. برای ورود، کلید دسترسی اختصاصی خود را وارد کنید.» (`.lede` muted, max-width 70ch), form with label «کلید دسترسی پنل» + separate hint `<p class="login-hint" id="panel-token-hint">کلید ۶۴ نویسه‌ای اختصاصی شما</p>` (`aria-describedby`, not nested in label), empty LTR password input (`name="token"`, `type="password"`, `autoComplete="off"`, `minLength/maxLength=64`, `required`, no prefill/demo key), full-width primary button «ورود» (existing accessible name kept; `.login-card form > button { width:100%; min-height:42px }`), non-interactive `.login-foot` note «دسترسی فقط با کلید اختصاصی پنل امکان‌پذیر است.» — **no role cards/picker, no demo links/simulator, no prefill, no demo/mock wording, exactly two interactive controls**. (2) **G-01:** wrong submitted token → inline `.error[role="alert"]` «کلید دسترسی پنل معتبر نیست.» inside `.login-card`, stays login, no data; not shown on initial probe; clear on success. (3) **G-02:** `!state` non-manager role (support) → non-access card in the same `.login-wrap/.login-card` composition («نقش پشتیبان به صفحه‌های پنل دسترسی ندارد.» + `support:'پشتیبان'`), no token form/data; manager branch and authz unchanged. (4) **G-06:** `.login-card { border-radius: 20px }`, padding `30px 28px` per DESIGN-REFERENCE §3.3. (5) **GVIS:** capture real compiled panel login at 1440×900 and 390×844 light+dark (plus wrong-token/support states); build side-by-side composites reference-vs-implemented for all four (light ref `01-login-light.png`; dark/mobile ref from approved Mockup B HTML rendered read-only) + gallery in temp; obtain **explicit owner visual acceptance**, record verbatim quote + date in `handoffs/UXC1.md` and tracker G0; not done without it (reject → stay in-progress, adjust, re-capture, re-submit).
- **E2E (L3-real, mandatory G3):** `30-login-access-states.cjs` — `E2E-UXC1-1` wrong token alert + stays login + correct token works; `E2E-UXC1-2` synthetic support non-access card, no form/data/rail; `E2E-UXC1-3` composition checks (radius 20, padding, h1 text/size/weight, subtitle/lede/hint/footer copy, label/input/button accessible names, empty LTR input, full-width button, zero role picker/demo links/prefill/demo wording, no overflow, zero console/page errors, loopback) at light/dark × 1440/390; `E2E-UXC1-4` exactly two login controls, manifest/harness selectors unchanged.
- **Acceptance:** web/server build clean; L3-real pass; **GVIS side-by-side screenshots + explicit owner visual acceptance recorded**; `ui-baseline`, `ui-panel-approval`, `e2e/01-login-roles`, `e2e/13-responsive-a11y`, full backend suite; graphify/check; manifest control coverage unchanged; screenshots temp-only.
- **Stop:** any label/input/auth behavior change required beyond the listed production-safe copy → stop and report; owner visual acceptance not received → keep `in-progress`, not done.

### UXC2 — Dashboard navigation active state, metric balance and period action layout (audit G-03, G-04, G-05)
- **Status:** ready (T00 + E01 done; approved baseline). **Plan:** corrective plan §UXC2; audit G-03/G-04/G-05.
- **Files:** `web/src/ManagerDashboard.jsx`, `web/src/style.css`, `tests/e2e-real/31-dashboard-controls.cjs` (new L3-real), `handoffs/UXC2.md`.
- **Steps:** (1) `<nav aria-label="جزئیات داشبورد">` buttons get `aria-pressed={data.metric===metric}` + active class styled with accent text / `--accent-soft` / gold underline (light+dark); (2) 7-tile dashboard `.metrics` balanced with no empty trailing desktop cell (modifier class, e.g. last tile spans remaining columns), 2-col mobile unchanged; (3) «اعمال بازه» placed in an aligned action row/full-row cell instead of an orphan grid cell; values/labels/ids unchanged.
- **E2E (L3-real, mandatory G3):** `31-dashboard-controls.cjs` — `E2E-UXC2-1` active state exactly one clicked button + detail updates (owner + manager); `E2E-UXC2-2` 7 tiles balanced at 1440, 2-col at 390, no overflow; `E2E-UXC2-3` period form submit aligned at 1440/1024/768/390, filter behavior unchanged.
- **Acceptance:** builds; L3-real; `ui-manager-dashboard`, `ui-manager-reports`, `e2e/10-manager-dashboard`, full backend suite; graphify/check.
- **Stop:** would change report data/API → stop.

### UXC3 — Customer and dossier filter grid alignment (audit G-07)
- **Status:** ready (T00 + E01 done; approved baseline). **Plan:** corrective plan §UXC3; audit G-07.
- **Files:** `web/src/style.css`, class-only hooks in `web/src/Customers.jsx`/`web/src/PartnerDossier.jsx` if needed, `tests/e2e-real/32-customer-filters.cjs` (new L3-real), `tests/GoldSettle.Tests/RealE2EFixture.cs` (only if synthetic customers/dossier rows are needed), `handoffs/UXC3.md`.
- **Steps:** replace fixed 3-col `.cm-filters` with a responsive grid that balances 4–5 field filter forms (customers list 5; dossier 4; history/audit 4–5), equal widths/heights on desktop, 2-col ≤700, 1-col narrow phone, no overflow at 390; no label/name changes.
- **E2E (L3-real, mandatory G3):** `32-customer-filters.cjs` — `E2E-UXC3-1` real customers list filter boxes balanced at 1440 without orphan cells/unequal widths; dossier 4-filter row balanced; 390 no overflow; real filter query still applies.
- **Acceptance:** builds; L3-real; `ui-customers`, `ui-partner-dossier`, `e2e/09-customers`, full backend suite; graphify/check.
- **Stop:** change would require renaming controls/manifest → stop.

### UXC4 — Typography, page container, base elements and reduced motion (audit G-08, G-09, G-10)
- **Status:** ready (T00 + E01 done; approved baseline). **Plan:** corrective plan §UXC4; audit G-08/G-09/G-10.
- **Files:** `web/src/style.css`, `tests/e2e-real/33-visual-tokens.cjs` (new L3-real), `handoffs/UXC4.md`.
- **Steps:** (1) `h1`/`h2` font-weight 800; (2) content container max-width 1320px, padding 26px 24px 84px, mobile 16px 14px 96px (per DESIGN-REFERENCE §3.3; preserve min-width/overflow rules); (3) `.empty` centered muted per base.css, intentional list styling/readability, and `@media (prefers-reduced-motion: reduce)` disabling transitions/animations.
- **E2E (L3-real, mandatory G3):** `33-visual-tokens.cjs` — `E2E-UXC4-1` weights 800; `E2E-UXC4-2` container computed 1320px/padding at 1440 and mobile + overflow sweep all visible tabs/roles at 1440/1024/768/390; `E2E-UXC4-3` empty alignment, list styles, reduced-motion transition none.
- **Acceptance:** builds; L3-real; all `tests/ui-*.cjs`, `e2e/12-states-and-errors`, `e2e/13-responsive-a11y`, full backend suite; graphify/check; temp screenshots only.
- **Stop:** existing UI test fails → do not weaken it; stop and report.

### UXC5 — Action button variants and Persian label coverage (audit G-11, G-12)
- **Status:** ready (T00 + E01 done; approved baseline). **Plan:** corrective plan §UXC5; audit G-11/G-12.
- **Files:** `web/src/style.css`, `web/src/main.jsx`, `web/src/Customers.jsx`, `web/src/PartnerDossier.jsx` (class-only), `tests/e2e-real/34-labels-and-actions.cjs` (new L3-real), `handoffs/UXC5.md`.
- **Steps:** (1) add `.danger` and `.sm` button variants per base.css/b.css; apply classes only to destructive actions and dense row/table actions (optional `className` prop on `Button` helper); labels/names/types/onClick unchanged; (2) extend `labels` in `main.jsx` for every unmapped server activity kind (enumerate `grep -rhoE 'Log\("[a-z_]+"' server/*.cs`; includes `allocation_reserved`, `authorization_denied`, `customer_sender`, `group_discovery`, `group_member`, `group_migrate`, `group_revoke`, `intake_quarantine`, `manual_import`, `media_failure`, `media_retry`, `membership_change`, `owner_bootstrap`, `receipt_analysis`, `recovery_resumed`, `recovery_started`, `release_*`, `sensitive_approval`, `settlement_close`, `summary_follow_up`, `trade`, `trade_review`, `app_*`) with Persian labels, keep unknown fallback; no server change; (3) ReviewQueue placeholder `unassigned` → «بدون مسئول» (keep `name="owner"`).
- **E2E (L3-real, mandatory G3):** `34-labels-and-actions.cjs` — `E2E-UXC5-1` danger computed colors + compact heights + unchanged accessible names on Groups/Orders/Customers; `E2E-UXC5-2` seeded activity rows with previously unmapped kinds show Persian labels, review placeholder «بدون مسئول», light/dark, no console/page errors.
- **Acceptance:** builds; L3-real; all `tests/ui-*.cjs`, `e2e/03-inbox`, `05-orders`, `06-reviews`, `08-groups`, `09-customers`, manifest coverage unchanged, full backend suite; graphify/check.
- **Stop:** required label rename of an asserted control → keep old label and stop/report.

---

## Phase 2 — Trade / obligation foundation

### D01A — Trade registration and approval (no obligation, no posting)
- **Owner gate:** plan approval (Q-00). **Files:** new `server/Trades.cs`; `server/Authorization.cs` (`SecurityProjection` trailing optional `List<Trade>? Trades = null`); `server/RuntimeStore.cs`/`TransactionalStore.cs` (schema 15; Save/Restore/LegacyStage.Import); `server/Program.cs` routes; `tests/GoldSettle.Tests/TradeTests.cs`; `handoffs/D01A.md`.
- **Interfaces/records:**
  - `enum TradeDirection { CompanySale = 1, CompanyPurchase = 2 }`, `enum TradeKind { InsideGanjineh = 1, OutsideGanjineh = 2 }`.
  - `record Trade(Guid Id, string Customer, TradeDirection Direction, TradeKind Kind, long AmountIrr, string Unit, long? MozneaIrr, string? WeightGramsX100, string? WeightState, string? GanjinehTradeId, string Source, string Status, long Version, long CreatedBy, long? ApprovedBy, DateTimeOffset CreatedAt, DateTimeOffset? ApprovedAt, string? RejectReason = null)`.
  - Routes: `POST /api/trades` (`TradeDraft`), `GET /api/trades`/`GET /api/trades/{id:guid}`, `POST /api/trades/{id:guid}/submit`, `POST /api/trades/{id:guid}/approve` (sensitive approval), `POST /api/trades/{id:guid}/reject`.
- **State transitions:** `draft → pending_approval → approved | rejected`; draft may be edited or rejected before approval (owner B-04, 2026-12-23, p.9) while preserving history; invalid transition 409; approval by same actor as creator rejected fail-closed; only authorized staff roles (existing `StaffAccount` scopes); `GanjinehTradeId` string normalized (no leading-zero loss) idempotent on identical payload, conflict on changed payload; missing ID + similar announcement → human review record, no trade approval/obligation.
- **Steps:** implement records/state/projection/routes; append audit events; reject any `approve` with `ApprovedBy == CreatedBy`; no `Obligation`, no Kimia calls, no financial rows; add schema upgrade/restart test; validate input (positive IRR, amount/unit required, direction/kind required, no unknown units).
- **E2E (L2):** `E2E-D01A-1` draft→edit/reject or submit→approve via real sensitive approval; `E2E-D01A-2` self-approval/unauthorized 403; `E2E-D01A-3` draft/pending/rejected zero obligations/financial rows/outbox; `E2E-D01A-4` same Ganjineh ID replay idempotent, changed payload conflict; `E2E-D01A-5` similar no-ID announcements → review no obligation; `E2E-D01A-6` restart/migration preserves trades.
- **Commands:** common + filter `TradeTests`.
- **Acceptance:** all E2E pass; no posting/obligation/financial effect; regression; graphify/check.
- **Rollback:** revert; additive schema only; stop server, restore previous binary on same DB only after backup/verification.
- **Stop:** identity semantics beyond opaque Ganjineh ID/ Kimia code unclear; direction/kind owner definitions ambiguous; schema conflict.

### D01B — Moznea valuation *(Q-04/OI-25 approved 2026-12-24: decimal Half-up to 2 dp, regardless of buy/sell)*
- **Depends/gate:** D01A (done) + Q-04/OI-25 **approved 2026-12-24** (recorded in `docs/review/discovery-v0.9/OWNER-DECISIONS.md` §E and `docs/review/2026-12-23-decision-list.md` §2/§5; coefficient/precision/identity approved by B-03). **Files:** `server/Trades.cs`, `tests/GoldSettle.Tests/TradeTests.cs`, `handoffs/D01B.md`.
- **Interfaces/state:** `POST /api/trades/{id:guid}/valuation` computes/stores `MozneaIrr`, `WeightGramsX100`, `WeightState`, `FormulaVersion`; transition `approved → valued`; requires unit/amount/moznea; missing/zero/unknown rejected, never guessed; preserve original Ganjineh trade ID; similar announcements without proof of identity → human review (B-03).
- **Steps:** implement pure conversion using documented coefficient **4.331802** for 750 gold weight (owner B-03, p.9; test vector 20e9 toman @ 100e6 toman → 866.36 g from documented example); **preserve full calculation precision (decimal) until the final rounding step**; apply **decimal Half-up rounding to two decimal places for all gold-weight calculations, regardless of buy/sell direction** (owner Q-04/OI-25, 2026-12-24; supersedes the earlier customer-favoring wording). Mandatory boundary vectors: `10.124 → 10.12 g`, `10.125 → 10.13 g`, `10.126 → 10.13 g` for both directions; e.g. `10.125`-type midpoint must round away from zero (`MidpointRounding.AwayFromZero`, not banker's rounding), and no intermediate rounding before the final step. Underlying type must avoid binary floating-point drift (decimal or scaled integer). Store raw inputs + computed values + formula version; no obligation/posting.
- **E2E (L2):** `E2E-D01B-1` owner-approved vectors including `10.124 → 10.12`, `10.125 → 10.13`, `10.126 → 10.13` in both buy and sell directions, other half-hundredth boundaries, and full-precision intermediate cases; `E2E-D01B-2` missing/zero/unknown rejected; `E2E-D01B-3` restart persistence; no financial side effect.
- **Commands:** common + filter `TradeTests`.
- **Stop:** rounding rule changes/ambiguous (must be decimal Half-up 2 dp, all directions, full precision until final rounding) → stop before editing; never implement customer-favoring rounding.

### D01C — Obligation creation + mock-Kimia trade posting
- **Depends/gate:** D01A (done) + D01B + Q-04 rounding rule recorded (approved 2026-12-24: decimal Half-up 2 dp, all directions, full precision until final rounding). **Files:** `server/Trades.cs`, `server/FakeKimia.cs`/`Kimia.cs` (opaque op extension only if needed; no internal journal), `server/Program.cs`, `server/Authorization.cs`/stores (Obligation list/schema bump), tests `TradeTests.cs`, `handoffs/D01C.md`.
- **Interfaces/records:** `record Obligation(Guid Id, Guid SourceTradeId, string Customer, string Side /* receivable|payable */, long OriginalIrr, long OpenIrr, DateOnly Due, string Status, long Version)`; routes `POST /api/trades/{id:guid}/obligation` (only `valued`), `POST /api/trades/{id:guid}/post` (only after obligation; stable key `trade:{id}:post:{version}`), `GET /api/obligations?customer=`.
- **State transitions:** `valued → obligation_created → posting_pending → posted | unknown | failed`; lookup-before-retry; opaque RefA/RefB; retry policy existing pattern; no real Kimia; no funds transfer; no posting for draft/pending/rejected/unvalued; duplicate call idempotent; Ganjineh ID opaque.
- **Steps:** persist obligations; mock posting operation; recovery; add to dossier/API; audit.
- **E2E (L2):** `E2E-D01C-1` register→approve→value→obligation→post with FakeKimia, two refs, state once; `E2E-D01C-2` partial/unknown lookup recovery; `E2E-D01C-3` restart no duplicate; `E2E-D01C-4` no non-loopback; unauthorized post 403; `E2E-D01C-5` obligation side/open amount correct.
- **Commands:** common + filter `TradeTests`.
- **Stop:** posting trigger/opaque contract unclear; any real-Kimia requirement; D01B not done (Q-04 is recorded but valuation must exist first).

### D01U — Trade registry, approval, valuation, obligation and mock posting UI (Q-17 UI approval; screen S-02)
- **Status/depends:** blocked-owner — depends on `D01C` + `E01` (done) + owner Q-17 approval of S-02. **Design refs:** `docs/review/2026-12-23-ui-specs.md` §4 (S-02); `docs/review/ui-design-2026-12-24/prototype.html?screen=trades` (+`variant=form|validation|confirm|permission`), `boards.html?screen=trades`; plan `docs/review/2026-12-24-q17-ui-implementation-plan.md` §3.
- **Files:** `web/src/main.jsx` (nav `trades` «معاملات و ارزش‌گذاری» after `inbox` for owner/operator/accountant; `Trades` screen: list/filters, inline registration/edit form, detail panel with stepper/KV/history/trade reviews, valuation/obligation/mock-posting subpanels, `.cm-approval` modal), `web/src/style.css` (shared `.page-head`, `.stepper`, `.stat-grid`, `.r-table`, `.note.pending` + trade-specific), optional `web/src/ApprovalDialog.jsx`; `server/Trades.cs` **only** for additive read fields/endpoint if D01C lacks them (`obligation`, `posting`, `changes` on `GET /api/trades/{id}`; permitted `TradeWriter` customer lookup — code+displayName only; no business logic, never weaken owner-only Customers endpoints); `tests/GoldSettle.Tests/TradeTests.cs` (L2 for any additive read); `tests/e2e-real/15-trade-registry.cjs`; `tests/e2e/manifest.cjs` + tab L1 lists (`02-shell-navigation`, `12-states-and-errors`, `13-responsive-a11y`) additively; `handoffs/D01U.md`.
- **Contracts/steps:** consume D01A routes/DTOs, D01B `POST /api/trades/{id}/valuation`, D01C `POST /api/trades/{id}/obligation` and `/post`; exact Persian labels, validation copy, states, role matrix and contracts are in `ui-specs.md` §4 and plan §3 (do not paraphrase; the documented vector 20e9 IRR @ 100e6 IRR → 866.36 g is display-only per B-03/Q-04 Half-up 2 dp; no Q-05 behavior — posted state shows a disabled subpanel pointing to Q-05). Approval actions use the in-panel `.cm-approval` pattern; existing `panelRequest()` behavior unchanged. States: loading/empty/error/validation/success/confirm/permission/conflict (Ganjineh ID identical/conflict, similar no-ID → trade reviews, rejected reason, no obligation before `valued`, no posting before obligation).
- **E2E (L3-real, mandatory G3):** `tests/e2e-real/15-trade-registry.cjs` — `E2E-D01U-1` register draft with Persian digits persisted, zero obligations; `E2E-D01U-2` creator approve disabled/server 403, second staff approves via real independent approval, reject with reason; `E2E-D01U-3` valuation weight rendered and Half-up values asserted via API; `E2E-D01U-4` obligation + mock posting opaque refs, state once, lookup-before-retry; `E2E-D01U-5` similar no-ID → review list only; `E2E-D01U-6` role visibility owner/operator/accountant, dark/mobile/no overflow/no console errors.
- **Commands/regression/rollback/DoD:** common; `dotnet test … --filter "FullyQualifiedName~Trade"` + full backend suite (disposable PG); web build; L3-real; `ui-baseline.cjs` + updated additively tab L1 scripts; graphify/check; rollback = revert commit (no schema migration expected). DoD = all gates G0–G7 pass with card-specific evidence.
- **Stop:** `D01B`/`D01C` not done; Q-17 approval of S-02 not recorded; approval/obligation/posting contracts ambiguous; would need to weaken owner-only customer authorization; would implement Q-05; label/selector collision not solvable additively; test execution missing → no claim.

### D01D — Post-approval trade edit/cancel *(blocked-owner Q-05 remainder: post-approval/posting authority only)*
- **Depends/gate:** D01C + Q-05 remainder (draft edit/reject before approval is approved B-04). **Files:** `server/Trades.cs`, allocation/posting guards, `server/Program.cs`, tests, `handoffs/D01D.md`.
- **Steps:** draft edit/reject before approval is approved (B-04, p.9) and must be covered; implement only owner-approved post-approval/posting transitions/authority; append-only history/version; block if active allocation/payment unless owner answer defines disposition; no silent delete; audit.
- **E2E (L2):** owner-answer matrix (`E2E-D01D-1` pre-posting edit/cancel; post-posting; active allocation; prohibited transitions 409/403; history preserved; no duplicate financial effect).
- **Stop:** Q-05 blank → stop.


### D01DU — Post-approval trade amendment/cancel UI (Q-17 UI approval + Q-05; screen S-13)
- **Status/depends:** blocked-owner — depends on `D01D` + `E01` (done) + owner Q-05 answer + owner Q-17 approval of S-13. **Design refs:** `docs/review/2026-12-23-ui-specs.md` §15 (S-13); `docs/review/ui-design-2026-12-24/prototype.html?screen=trade-amendment`, `boards.html?screen=trade-amendment`; plan `docs/review/2026-12-24-q17-ui-implementation-plan.md` §14.
- **Files (after approval):** `web/src/main.jsx` (trade detail amendment/cancel + linked obligation/order/posting/history panel from D01U), `web/src/style.css`, `tests/e2e-real/16-trade-amendment.cjs`, manifest + tab L1 lists additively, `handoffs/D01DU.md`.
- **Steps (after Q-05):** record the owner Q-05 answer verbatim in `OWNER-DECISIONS.md`/decision list; update `ui-specs.md` §15 and plan §14 with the approved authority/approval/fields/active-allocation rules **before** coding (the delivered prototype shows only a labelled disabled pending state — no default authority or fields are approved). Implement the linked cards, active allocation/payment lock notice, approved action fields, independent approval chain, append-only history, validation/409/success/error/empty/permission states; no direct edit of posted records unless the owner answer says so; no silent delete.
- **E2E (L3-real, mandatory G3):** `tests/e2e-real/16-trade-amendment.cjs` covering the owner-answer matrix (`E2E-D01DU-1…`), persisted state, history preserved, prohibited transitions 409/403.
- **Commands/regression/rollback/DoD:** common; trade tests; L3-real; graphify/check; rollback = revert commit. DoD = all gates G0–G7 pass with card-specific evidence.
- **Stop:** Q-05 unanswered; Q-17 approval of S-13 not recorded; `D01D` not done; would invent authority/fields/active-allocation behavior.

---

## Phase 3 — Credit & netting

### D08A1 — Credit ceiling config + consumption ledger API *(blocked-owner Q-03 remainder / OI-14: reconciliation owner + exact as-of rule; Kimia is authoritative balance source when systems disagree, approved 2026-12-24)*
- **Depends/gate:** D01C + Q-03 remainder. **Kimia is the authoritative source of customer balances when Kimia, Ganjineh and the settlement system disagree (owner Q-03/OI-14, 2026-12-24, `OWNER-DECISIONS.md` §E); the reconciliation owner and exact as-of rule are NOT yet approved and remain explicitly open — do not invent them.** **Files:** new `server/Credit.cs`; `SecurityProjection` trailing optionals (`CreditCeilings`, `CreditEvents`?); stores schema bump; `Program.cs`; tests `CreditTests.cs`; `handoffs/D08A1.md`.
- **Interfaces/records:**
  - `record CreditCeiling(string Customer, long CeilingIrr, long Version, long ApprovedBy, DateTimeOffset ApprovedAt, string? Reason = null)`; `record CreditView(string Customer, long? CeilingIrr, long? ConsumedIrr, long? RemainingIrr, string Source, DateTimeOffset? AsOf, string? UnknownReason, CreditCeiling[] History)`.
  - `GET /api/customers/{id:guid}/credit`; `POST /api/customers/{id:guid}/credit-ceiling/preview` (`CreditCeilingInput{AmountIrr, ExpectedVersion, Reason}`), `POST .../credit-ceiling/confirm` (owner/manager + independent approval; reuse existing policy preview/approval pattern).
- **Steps:** set ceiling only by approved action with audit/version; compute consumption from valid outstanding obligations/receipts/collections across both channels without double-counting using the recorded Q-03 reconciliation rule (Kimia is the **authoritative source of customer balances** when Kimia, Ganjineh and the settlement system disagree — owner 2026-12-24; do not assume a new internal ledger is authoritative and do not sum conflicting snapshots; the reconciliation owner and exact as-of rule remain open and must be recorded in `docs/review/2026-12-23-ui-specs.md`/decision list before implementation); reservations/account introductions never counted; unknown/missing source → null consumed/remaining (never 0/unlimited); no score; no enforcement yet; `MinimumCreditIrr` untouched.
- **E2E (L2):** `E2E-D08A1-1` set ceiling via approved flow; consumption across two channels no double count; `E2E-D08A1-2` reservation/introduction doesn't reduce debt; `E2E-D08A1-3` unknown returns null; `E2E-D08A1-4` history/audit; `E2E-D08A1-5` unauthorized 403; `E2E-D08A1-6` restart/migration; `E2E-D08A1-7` disagreement case follows Kimia as authoritative source (per approved Q-03) — only after reconciliation owner + as-of rule are recorded.
- **Commands:** common + filter `CreditTests`.
- **Stop:** Q-03 remainder (reconciliation owner + exact as-of rule) unanswered → stop; never guess the reconciliation owner, as-of rule or formula, and never invent a source other than Kimia as authoritative.

### D08A2 — Credit enforcement (debt-increasing vs debt-reducing) *(blocked-prereq on D08A1; classification approved by owner B-02, 2026-12-23)*
- **Depends/gate:** D08A1 + classification recorded by owner B-02 (no open owner gate). **Files:** `server/Credit.cs`, `server/Allocations.cs` (eligibility integration), `server/Trades.cs`/obligation creation path, tests `CreditTests.cs`, `handoffs/D08A2.md`.
- **Interfaces:** `enum CreditTransactionKind { DebtIncreasing, DebtReducing, Neutral }`; `CreditAssessment Assess(CreditView, CreditTransactionKind, long AmountIrr)` with flags `Allowed/Blocked/Review/Unknown`; operation→kind table in code must cite owner clarification B-02.
- **Rules (owner B-02):** new debt increases consumption; repayment reduces it; reservations and account introductions do not reduce debt; an already-applied payment must not reduce the balance again when collection is confirmed (pp.9,10,16,19); unknown credit is not zero or unlimited. Debt-increasing checked `consumed + amount ≤ ceiling`; unknown → never auto-approve (review/block); debt-reducing (receipt/payment, repayment, collection confirmation, netting, debt-reducing corrections) **always allowed regardless of ceiling**, reduces consumption; neutral (draft, reservation per C-05, introduction, read) no check/no change. Never block repayment for over-ceiling customer.
- **Steps:** implement classification table + assessment; integrate debt-increasing gates (trade obligation/allocations per mapping); leave existing `MinimumCreditIrr` separate; audit review outcomes; tests.
- **E2E (L2):** `E2E-D08A2-1` over-ceiling new debt blocked/review per B-02; `E2E-D08A2-2` same customer repayment/receipt still posts and reduces consumption; `E2E-D08A2-3` unknown ceiling/consumption never auto-approves increase; `E2E-D08A2-4` reservation/introduction neutral; existing allocation tests green.
- **Stop:** classification B-02 conflicts with implementation requirements or unknown handling would auto-approve → stop; collection confirmation must never re-apply financial effect.

### D08AU — Credit dossier UI (UI approval Q-17)
- **Depends:** D08A2 + E01 + Q-17 UI spec approval (S-03 delivered in `docs/review/2026-12-23-ui-specs.md` §5; plan §4; approvals pending). **Files:** `web/src/PartnerDossier.jsx` (or customers screen per approved spec), `tests/e2e-real/02-credit-dossier.cjs`, existing UI tests, `handoffs/D08AU.md`.
- **UI spec required:** credit section in dossier: ceiling, consumed, remaining, unknown badge, source/as-of, history, manager set-ceiling dialog with preview/approval; no score; existing tabs/classes preserved; RTL/dark/mobile.
- **E2E (L3-real):** browser→real API→PG set ceiling, view consumption, unknown badge; unauthorized role hides controls; persisted after reload.

### D08B1 — Manual free-portion netting backend *(blocked-owner Q-12 remainder: agreement-evidence format only)*
- **Depends/gate:** D01C + D08A1 + Q-12 remainder (agreement-evidence format; other netting rules approved B-10/OI-16). **Files:** new `server/Netting.cs`; schema bump; `Program.cs`; tests `NettingTests.cs`; `handoffs/D08B1.md`.
- **Interfaces/records:** `record NettingProposal(Guid Id, string Customer, NettingItem[] Items, string Status /* proposed|agreed|approved|applied|rejected */, long Version, ...)`; `NettingItem(Guid ObligationId, long FreeIrr, Guid? CounterObligationId)`; routes `POST /api/netting-proposals`, `GET /api/netting-proposals/{id}`, `POST .../{id}/agree` (both parties evidence per Q-12), `POST .../{id}/approve` (independent approval), `POST .../{id}/apply`.
- **Rules:** only free portion; introduced amount excluded (BR-06); individual obligation rows preserved with netting reference; never auto-net overpayment against shortfall; both parties agreement + authorized approval required; idempotent; audit.
- **E2E (L2):** `E2E-D08B1-1` introduced 400M + active instruction 250M → only 150M free; `E2E-D08B1-2` missing agreement/approval rejected; `E2E-D08B1-3` rows preserved; `E2E-D08B1-4` overpayment not auto-netted; `E2E-D08B1-5` idempotent/restart.
- **Stop:** Q-12 evidence format blank → stop.

### D08BU — Netting UI (Q-17)
- **Depends:** D08B1 + E01 + Q-17. **Files:** new screen per approved spec (likely `web/src/Netting.jsx` + nav), `tests/e2e-real/03-netting.cjs`, handoff.
- **UI spec:** proposal builder free portions, agreement evidence, approval state, preserved rows read-only; reuse shell/tokens.
- **E2E (L3-real):** full proposal→agreement→approval→applied via real API/PG; unauthorized controls hidden.

---

## Phase 4 — Receipt multi-obligation

### D05A1 — Multi-obligation share model and matching
- **Depends:** D01C. **Files:** `server/PaymentMatching.cs`, `server/Authorization.cs`/stores (new `PaymentShares` list/schema bump), `server/Program.cs` (view DTO), tests `MultiObligationTests.cs`, `handoffs/D05A1.md`.
- **Interfaces/records:** `record ObligationShare(Guid Id, Guid PaymentClaimId, Guid ObligationId, long AmountIrr, string Status)`; `PaymentClaim` optionally links multiple obligations (keep existing single-order path compatible); matching produces shares summing gross for one direct customer's obligations, rejects cross-customer.
- **State transitions:** claim created with shares; each obligation open balance only updated on posting; over-total goes existing split path; duplicate/incomplete/name/timing guards preserved.
- **Steps:** persist share records; adapt matching to choose multiple obligations of same customer when approved/necessary per existing selection rules; never reuse `SurplusCase`; validation sum=claim gross; one pair refs.
- **E2E (L2):** `E2E-D05A1-1` 300M/500M/200M obligations vs 1,000M receipt → 3 shares sum gross; `E2E-D05A1-2` cross-customer rejected; `E2E-D05A1-3` existing single-obligation matching unchanged; `E2E-D05A1-4` duplicate no double consume.
- **Stop:** obligation ordering/selection rule for multiple obligations not approved → stop and ask; do not invent.

### D05A2 — Multi-obligation posting, recheck and duplicate guards
- **Depends:** D05A1. **Files:** `server/PaymentPosting.cs`, `PaymentSplits.cs` (preserve), tests, `handoffs/D05A2.md`.
- **Steps:** post one pair for receipt, apply shares to obligations once; recheck/timing/stop fail-closed; over-total split path; duplicate upload no double consumption; partial receipt applies actual accepted amount; preserve single-order regression.
- **E2E (L2):** `E2E-D05A2-1` 3-share posting one pair balances once; `E2E-D05A2-2` over-total split; `E2E-D05A2-3` recheck/timing/stop fail-closed; `E2E-D05A2-4` duplicate; `E2E-D05A2-5` S17/S17A/S18 regressions.
- **Stop:** ambiguous share posting order; no partial fix.

### D05U — Multi-obligation shares UI (Q-17)
- **Depends:** D05A2 + E01 + Q-17. **Files:** review/posting screen components (likely `web/src/ReviewQueue`/`PaymentMatch` components in `main.jsx`), `tests/e2e-real/04-multi-obligation.cjs`, existing UI tests, handoff.
- **UI spec:** shares table with obligation IDs/amounts/total; total = gross; existing controls preserved.
- **E2E (L3-real):** browser shows 3 shares from real API/PG; existing UI contracts pass.

---

## Phase 5 — Allocation v2

### D02A — Allocation criteria settings + preview reasons *(blocked-owner Q-07 remainder: numerical limits/thresholds only)*
- **Depends/gate:** D01C + Q-07 remainder (criteria selection/order and objective approved B-05). **Files:** new `server/AllocationSettings.cs`; `server/Allocations.cs`; `Program.cs`; schema; tests `AllocationCriteriaTests.cs`; `handoffs/D02A.md`.
- **Interfaces:** `record AllocationCriteriaSettings(long Version, string[] CriteriaOrder, string UpdatedBy, DateTimeOffset UpdatedAt)`; routes `GET /api/allocation/settings`, `POST /api/allocation/settings/preview`, `POST /api/allocation/settings/confirm` (manager/owner + independent approval); `AllocationProposal` DTO gains `CriteriaVersion`, `Reasons`.
- **State:** settings approved/versioned (manager selects criteria and their order; objective maximize coverage while minimizing payment count within approved criteria — B-05, pp.11–12); proposal preview shows criteria version/reasons/remaining; no manual edit yet.
- **E2E (L2):** `E2E-D02A-1` settings approved/versioned; `E2E-D02A-2` preview reasons/remaining; `E2E-D02A-3` unauthorized 403; existing allocation tests green.
- **Stop:** Q-07 numerical limits/thresholds not approved → stop for those fields; do not invent numbers.

### D02B1 — Bipartite planner backend
- **Depends:** D02A + Q-07 remainder. **Files:** `server/Allocations.cs`, new solver file `server/AllocationPlanner.cs`, tests, `handoffs/D02B1.md`.
- **Interfaces:** replace greedy `PlanShares`/`Covered` path with solver honoring approved criteria order, capacities, slots, limits, priority/exclusive/stop policies; `POST /api/receive-requests/{id:int}/allocation-proposal` returns plan with per-share reasons; must cover A/B case.
- **E2E (L2):** `E2E-D02B1-1` two 500M accounts, debtor A both/debtor B first → 1,000M coverage B→first/A→second; `E2E-D02B1-2` capacities/slots/limits respected; `E2E-D02B1-3` policy blocks preserved; `E2E-D02B1-4` PG concurrency one winner.
- **Stop:** solver behavior conflicts with approved criteria/policy (B-05) or numerical limits (Q-07 remainder) → stop.

### D02B2 — Preview manual edit, stale versions, free-balance re-run
- **Depends:** D02B1 + Q-07 numerical-limits remainder. **Files:** `server/Allocations.cs`, `Program.cs`, tests, `handoffs/D02B2.md`.
- **Approved rules (B-05):** preview and manual adjustment allowed; reruns use free balances only and preserve previous instructions (pp.11–12).
- **Interfaces:** `POST /api/receive-requests/{id:int}/allocation-proposal/edit` (`AllocationEditInput{PlanId, Versions, EditedShares[]}`) validates both capacities/limits/policy version, returns conflicts 409; `POST /api/receive-requests/{id:int}/allocation-proposal` accepts optional `Rerun=true` on free balances; reservation stores edited plan; settings version with run.
- **E2E (L2):** `E2E-D02B2-1` edit valid shares; `E2E-D02B2-2` over-capacity/stale version 409; `E2E-D02B2-3` rerun after new account uses free balance, preserves prior orders; `E2E-D02B2-4` concurrency; `E2E-D02B2-5` existing S14 tests green.
- **Stop:** numerical limits/thresholds missing or edit semantics not defined by approved criteria → stop.

### D02BU — Allocation preview/edit UI (Q-17)
- **Depends:** D02B2 + E01 + Q-17. **Files:** allocation UI component(s) in `web/src/`, `tests/e2e-real/05-allocation-preview.cjs`, existing `tests/ui-allocations.cjs`, handoff.
- **UI spec:** criteria-order panel, plan table with reasons/remaining/version, editable shares, conflict messages, re-run button; preserve existing controls; RTL/dark/mobile.
- **E2E (L3-real):** browser preview/edit/confirm against real API/PG; conflict display; existing allocation UI tests pass.

---

## Phase 6 — End-of-day operations

### D03A1 — Carry-over selection backend (no deadline change)
- **Depends/gate:** D01C + plan approval. **Files:** new `server/CarryOver.cs`; schema; `Program.cs`; tests `CarryOverTests.cs`; `handoffs/D03A1.md`.
- **Interfaces/records:** `record CarryOver(Guid Id, DateOnly FromDay, DateOnly ToDay, CarryOverItem[] Items, string Status /* selected|previewed|applied */, long Version)`; `CarryOverItem(Guid ObligationId, long AmountIrr)`; routes `POST /api/settlement-day/carry-over` (`CarryOverInput{Day, Items, Reason}`), `GET /api/settlement-day/carry-over?day=`.
- **Rules:** select full/partial obligation not locked by active allocation; totals; idempotent; audit; no financial effect before next-day run; fixed 18:00 cutoff/close behavior unchanged; no OI-02 dependency; account introduction amount remains mandatory (B-12, p.10 fallback leaves obligations/due dates unresolved; obligation-level only).
- **E2E (L2):** `E2E-D03A1-1` full/partial selection totals; `E2E-D03A1-2` active hold locked/not moved; `E2E-D03A1-3` repeat/restart idempotent; `E2E-D03A1-4` unauthorized; existing S16 tests green.
- **Stop:** chosen scope requires a different account-introduction base rule (B-12 preserved) → stop; do not change cutoff.

### D03A2 — Next-day allocation run
- **Depends:** D03A1 + D02B1. **Files:** `server/CarryOver.cs`/`Allocations.cs` integration, `Program.cs`, tests, `handoffs/D03A2.md`.
- **Interfaces:** `POST /api/settlement-day/carry-over/{id:guid}/preview` (uses planner on remaining allocatable obligations excluding carried parts), `POST .../confirm` (reserve/issue per existing approval; idempotent key `carry:{id}:run`); no company-account deficit/surplus (D03A3 deferred).
- **E2E (L2):** `E2E-D03A2-1` next-day run excludes carried part; idempotent; `E2E-D03A2-2` no duplicate orders/notices; `E2E-D03A2-3` reservation atomic/concurrency; existing allocation/S16 green.
- **Stop:** deficit/surplus required by acceptance → stop and defer.

### D03U — Carry-over UI (Q-17)
- **Depends:** D03A2 + E01 + Q-17. **Files:** settlement-day screen component, `tests/e2e-real/06-carry-over.cjs`, existing `ui-settlement-day.cjs`, handoff.
- **UI spec:** day selector, obligation rows, partial amount input (Persian digits), totals, locked indicator, preview/confirm; fixed cutoff shown unchanged.
- **E2E (L3-real):** select partial/full, preview/confirm through real API/PG; totals/locks; existing UI tests pass.

### D04A — Reallocation proposal/authorization/in-flight check *(blocked-owner Q-08 remainder: authority + acceptable in-flight evidence)*
- **Depends/gate:** D03A2 + Q-08 remainder (expiry/link/late-receipt/excess rules approved B-06). **Files:** new `server/Reallocation.cs`; schema; `Program.cs`; tests `ReallocationTests.cs`; `handoffs/D04A.md`.
- **Interfaces/records:** `record Reallocation(Guid Id, int OriginalOrderId, string Status /* proposed|confirmed|applied|rejected */, long RemainingIrr, string ReplacementPayer, InFlightCheck? Check, long Version)`; `POST /api/orders/{id:int}/reallocation/proposal` (`ReallocationInput{RemainingIrr, ReplacementPayer, Reason, InFlightCheck}`), `GET /api/orders/{id:int}/reallocation`.
- **Rules (B-06 approved):** deadline expiry never automatically cancels an instruction or releases reservations; unpaid remainder only; authorized decision and in-flight payment check required (role and acceptable evidence per Q-08 remainder); original/replacement instructions linked; late receipts and excess collection go to review (p.14); reason/audit; 409 on stale/version/in-flight missing.
- **E2E (L2):** `E2E-D04A-1` proposal requires in-flight confirmation/authorized role; `E2E-D04A-2` remaining computation excludes paid; `E2E-D04A-3` 800/300/500 scenario setup; `E2E-D04A-4` expiry alone no release; unauthorized/stale 409/403.
- **Stop:** Q-08 authority/evidence remainder blank → stop.

### D04B — Reallocation execution, links, over-collection, concurrency
- **Depends:** D04A + Q-08 remainder. **Files:** `server/Reallocation.cs`, `Allocations.cs`/`PaymentPosting.cs` guards, `Program.cs`, tests, `handoffs/D04B.md`.
- **Interfaces:** `POST /api/orders/{id:int}/reallocation/confirm` (sensitive approval per Q-08) creates replacement order/link with idempotent key; late/post-reallocation receipt held; over-collection detection record `OverCollectionCase`; concurrent reallocation one winner.
- **E2E (L2):** `E2E-D04B-1` full 800/300/500 both pay → extra 500 flagged independent exception, original+replacement linked; `E2E-D04B-2` late receipt after replacement held; `E2E-D04B-3` concurrent one winner; `E2E-D04B-4` existing full-cancel flows green.
- **Stop:** over-collection disposition not approved → flag only, do not auto-post.

### D04U — Reallocation UI (Q-17)
- **Depends:** D04B + E01 + Q-17. **Files:** new/extended screen, `tests/e2e-real/07-reallocation.cjs`, handoff.
- **UI spec:** original/replacement link, remainder, in-flight evidence field/confirmation, over-collection alert; roles per Q-08.
- **E2E (L3-real):** proposal→confirm via real API/PG; link/alert visible; unauthorized hidden.

---

## Phase 7 — Collection & surplus

### D06A1 — Collection confirmation backend *(blocked-owner Q-09 remainder: evidence, responsible role, objection period)*
- **Depends/gate:** D01C + D05A2 + Q-09 remainder (independence/no double effect/PAYA-SATNA approved B-07/C-08). **Files:** new `server/Collection.cs`; schema; `Program.cs`; tests `CollectionTests.cs`; `handoffs/D06A1.md`.
- **Interfaces/records:** `record CollectionRecord(Guid PaymentId, string Status /* unknown|confirmed|objected|reported_unpaid|corrected */, string? Evidence, long Actor, DateTimeOffset At, long Version)`; `POST /api/payments/{paymentId:guid}/collection`, `GET /api/payments/{paymentId:guid}/collection`; keep existing non-payment report/correction pair untouched.
- **Rules (B-07/C-08 approved):** readability, acceptance/posting and bank collection are independent; collection confirmation must not apply the financial effect again (p.16); pending PAYA/SATNA treatment preserved; evidence, responsible role and objection/non-collection period per Q-09 remainder; append-only/audit; unauthorized 403.
- **E2E (L2):** `E2E-D06A1-1` confirm/object flow per Q-09; `E2E-D06A1-2` independent of posting; `E2E-D06A1-3` existing S18B/S22 non-payment/correction unchanged; `E2E-D06A1-4` unauthorized.
- **Stop:** Q-09 evidence/role/objection-period remainder blank → stop.

### D06AU — Collection UI (Q-17)
- **Depends:** D06A1 + E01 + Q-17. **Files:** screen per spec, real-browser E2E, handoff.
- **UI spec:** collection status/evidence form, role-aware controls, audit/history.
- **E2E (L3-real):** confirm/object via real API/PG; existing payment screens pass.

### D06B1 — Surplus disposition backend *(blocked-owner Q-10 remainder: disposition options + decision authority)*
- **Depends/gate:** D01C + D05A2 + Q-10 remainder (partial/no-auto-offset approved B-08). **Files:** `server/PaymentSplits.cs`, new disposition records/schema, `Program.cs`, tests, `handoffs/D06B1.md`.
- **Interfaces:** `POST /api/payment-splits/{paymentId:guid}/disposition/preview`, `POST .../disposition/confirm`; options per owner answer (assign to another obligation of same customer, transfer, return) with approval/evidence/final reference; `SurplusCase` remains record-only until disposition.
- **Rules (B-08 approved):** partial payments reduce balance by accepted amount; overpayments require independent authorized disposition; never auto-settle/auto-net surplus against shortage (p.17); approved options and decision authority per Q-10 remainder; audit; history preserved.
- **E2E (L2):** `E2E-D06B1-1` each approved disposition path with audit/final ref; `E2E-D06B1-2` unauthorized rejected; `E2E-D06B1-3` existing split tests green; no auto-net.
- **Stop:** Q-10 options/authority remainder blank → stop.

### D06BU — Surplus disposition UI (Q-17)
- **Depends:** D06B1 + E01 + Q-17. **Files:** split/disposition screen, real-browser E2E, handoff.
- **UI spec:** surplus amount, approved option selection, target obligation, evidence/reason, confirm approval status.
- **E2E (L3-real):** disposition flow via real API/PG; existing split UI tests pass.

---

## Phase 8 — Masking & authority

### D07A — Receipt masking copy backend *(blocked-owner Q-11 remainder: precise redaction policy; existing controls continue per B-09)*
- **Depends/gate:** Q-11 remainder (original preservation/no debtor identity/6-field summary/existing controls approved B-09; C-01 keep current). **Files:** new `server/SummaryMasking.cs`, `server/SettlementSummary.cs`/attachment rendering, `Program.cs`, settings schema, tests `SummaryMaskingTests.cs`, `handoffs/D07A.md`.
- **Interfaces (B-09 approved baseline):** original receipts preserved; no debtor identity or internal information disclosed; six-field summary preserved; existing confidentiality controls remain until precise redaction policy is approved. `SummaryMaskingSettings(Mode = owner-selected)` in private settings; `GET/PUT /api/settings/summary-masking` owner-only + approval; render masked sendable copy per policy; original bytes unchanged; recipient messages never include original media/debtor identity/account details; **do not add cumulative/remaining (C-01)**.
- **E2E (L2):** `E2E-D07A-1` masked copy conforms to Q-11 policy; `E2E-D07A-2` original bytes/hash unchanged; `E2E-D07A-3` 6-field allowlist regression S19/AC22 green; unauthorized 403.
- **Stop:** Q-11 precise redaction policy blank or owner requests cumulative/remaining without reversing C-01 → stop.

### D07U — Masking settings/preview UI (Q-17)
- **Depends:** D07A + E01 + Q-17. **Files:** settings screen/preview, real-browser E2E, handoff.
- **UI spec:** policy selector, preview masked copy, original-untouched indicator, owner-only.
- **E2E (L3-real):** change policy, preview, verify recipient payload; existing UI tests pass.

### D09A — Authority ceilings & second approval backend *(blocked-owner Q-14 remainder: actual staff roles + numerical ceilings; sample table NOT approved)*
- **Depends/gate:** Q-14 remainder (queue/exclusive/return/release/audit defined B-11). **Files:** new `server/Authority.cs`, `SensitiveApproval.cs`/`ManagerPolicies.cs` integration, `Program.cs`, tests `AuthorityTests.cs`, `handoffs/D09A.md`.
- **Interfaces/records:** `record AuthorityRule(StaffRole Role, string Operation, long? MinIrr, long? MaxIrr, bool SecondApproval)`; `GET /api/authority/rules`, `POST /api/authority/rules/preview|confirm` (owner/manager, independent approval); enforcement hook for receipt/trade/split/reallocation/posting/sensitive actions per owner table. No invented tiers/numbers.
- **E2E (L2):** `E2E-D09A-1` above-ceiling escalates/requires second approver via real private-approval flow; `E2E-D09A-2` below ceiling unchanged; `E2E-D09A-3` unauthorized 403; existing authority tests green.
- **Stop:** actual staff roles or numerical ceilings (Q-14 remainder) blank/ambiguous → stop; the discovery sample table is NOT approved; never invent numbers.

### D09B — Queue long-stop warning/escalation backend *(blocked-owner Q-14 remainder: warning duration)*
- **Depends/gate:** Q-14 remainder (warning duration; actual staff roles; shared queue/exclusive handling/return/release/audit defined B-11; independent of D09A). **Files:** `server/ReviewQueue.cs`, settings, `Program.cs` if read route, tests `ReviewQueueTests.cs`, `handoffs/D09B.md`.
- **Interfaces:** `QueueLongStopSettings(int? WarningMinutes, long? EscalateTo?)` validated; evaluation on claimed cases; writes warning/escalation audit/notification using existing roles/notifications.
- **E2E (L2):** `E2E-D09B-1` claimed case past threshold → configured warning/escalation + audit; `E2E-D09B-2` return/release lets another claim; existing review tests green.
- **Stop:** warning duration (Q-14 remainder) blank → stop.

### D09U — Authority/queue UI (Q-17)
- **Depends:** D09A + D09B + E01 + Q-17. **Files:** settings/queue screens, real-browser E2E, handoff.
- **UI spec:** authority table (approved values only), second-approval flag, queue threshold/escalation selector, audit display.
- **E2E (L3-real):** configure rules/threshold via UI against real API/PG; queue warning visible; existing UI tests pass.

---

## Phase 9 — Cross-workstream acceptance (real browser→API→PG)

Each card depends on `E01` (done), runs against the `E01` harness (`tests/e2e-real/`), uses no `/api/**` interception, and asserts API/DB state. Cards are test-only; any product defect stops the card and opens a follow-up task.

### E02 — XE2E-01 trade→obligation→credit→settlement
- **Depends:** D01C, D08A2, D05A2, D08AU, D01U, E01 (and UI cards in journey). **Files:** `tests/e2e-real/10-cross-trade-credit-settlement.cjs`, report fixture, `handoffs/E02.md`.
- **Scenario:** register trade (operator UI)→second staff approves via real private approval→valuation/obligation→credit dossier shows ceiling/consumption→receipt matched/posted→balance reduces; assert draft zero obligation, self-approval rejected, one Kimia pair, Persian dates/RTL/no console errors.
- **Stop:** missing prerequisite UI approval or feature; defect found → record, do not patch product here.

### E03 — XE2E-02 over-ceiling customer repayment
- **Depends:** D08A2, E01. **Files:** `tests/e2e-real/11-cross-over-ceiling-repayment.cjs`, handoff.
- **Scenario:** seed/consume above ceiling; real UI/API posts repayment/receipt; assert debt-reducing succeeds and consumption reduces; assert new debt-increasing action blocked/review per B-02; no false block of repayment.
- **Stop:** classification missing → blocked.

### E04 — XE2E-03 allocation v2→carry-over→reallocation
- **Depends:** D02B2, D03A2, D04B, E01 + UIs. **Files:** `tests/e2e-real/12-cross-allocation-carry-reallocation.cjs`, handoff.
- **Scenario:** A/B coverage preview/edit/confirm→partial carry-over→next-day run→reallocate unpaid remainder with in-flight check→both pay, over-collection flagged; assert links/history/no auto-release.
- **Stop:** any prerequisite blocked (Q-07/Q-08 remainders).

### E05 — XE2E-04 receipt→multi-obligation→collection→surplus/masking
- **Depends:** D05A2, D06A1, D06B1, D07A, E01 + UIs. **Files:** `tests/e2e-real/13-cross-receipt-collection-surplus-masking.cjs`, handoff.
- **Scenario:** 3-obligation shares→collection→surplus disposition→recipient message masked/allowlist; assert one pair, shares sum gross, original unchanged, no cumulative/remaining (unless C-01 reversed).
- **Stop:** any Q-09/Q-10/Q-11 remainder blank.

### E06 — XE2E-05 authority/second approval/queue + S26 release regression
- **Depends:** D09A, D09B, D09U, E01. **Files:** `tests/e2e-real/14-cross-authority-queue-release.cjs`, handoff.
- **Scenario:** above-ceiling action triggers real second-approval; queue long-stop warning/escalation; S26 release stop/resume/rollback still works through real UI/API; assert no production/real Kimia.
- **Stop:** Q-14 remainder (actual staff roles/ceilings/warning duration) unanswered.

---

## Phase 10 — External

### D10 — Ganjineh adapters, identity merge, onboarding migration *(blocked-external)*
- **Gate:** authorized Ganjineh contract/sandbox + Q-15 remainder (permissions/member-management details). Ganjineh users/calendar are target architecture and current local implementation stays until authorized integration (B-13); migration scope is deferred until integration/reconciliation requirements are confirmed (B-14). **Files:** new `server/Ganjineh/` adapters/interfaces, `Customers.cs`, migration tooling, synthetic adapter tests, handoff.
- **Interfaces:** `IStaffDirectory`, `ICalendar`, `IMembershipDirectory`, `OnboardingImport` dry-run/reconcile; no real integration without contract.
- **E2E (L2 synthetic adapter):** mapped role permissions; calendar controls close/holiday without guessing; bazaar→Ganjineh link keeps one dossier/no duplicate balance/credit; import dry-run counts/hashes refuses partial/mismatch. **Real Ganjineh remains blocked.**

---

## Deferred cards (no implementation)
`D03A3` company-account deficit/surplus (OI-17); `D03B` configurable deadline/calendar (C-03 keep current); `D06C` reversal-as-new-debt (C-02 keep current); `D07C` summary cumulative/remaining (C-01 keep current); `D08C` creditworthiness score (B-16 governance approved; formula/weights/min sample deferred); `D12` productization; `D13` auto-accept; `D14` NFR; `S26B` release-flags table/scoped activation/UI. Each is blocked until its listed owner/external condition is recorded.
