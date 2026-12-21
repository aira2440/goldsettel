# GoldSettle — Code Review Findings and Fix Plan (for a Sonnet-class implementer)

- **Review date:** 2026-12-21
- **Baseline:** `main` @ `f076151` ("S25: verify final mock MVP functional acceptance"), clean tree except untracked `.claude/` and `GoldSettle-Latest/`
- **Scope read:** `server/*.cs` (~10.6k lines), `web/src/*.jsx` (~1.9k lines), `deploy/*`, `scripts/*`, `tests/GoldSettle.Tests/*` (sampled), `docs/*`, `tasks/S25.md`, `tasks/S26.md`, `handoffs/S25.md`
- **Build status at review time:** `dotnet build server/GoldSettle.csproj --nologo` → succeeded, 0 warnings, 0 errors (.NET SDK 10.0.400)
- **Test status at review time:** not re-run in this review (requires disposable PostgreSQL, local OCR tools, Chromium/Playwright — see `tests/README.md`). Every fix below states the tests the implementer must run.

This file is written to be handed to a **Sonnet-class coding model**. Follow it literally. Do not widen the scope.

> **Status update 2026-12-21:** Batch A (F-02, F-01) is **implemented and tested** — see `handoffs/S25-FIX.md` and `docs/review/2026-12-21-sonnet-implementation-spec.md` Part 1. Batches B and C remain open. F-08 stays in the backlog per owner decision. The owner approved the member-discovery UX with these decisions: leaving a group only flags the member (no auto-revoke) with an operator notification visible in the UI; no bot-admin requirement; only Operator and Accountant roles assignable from the member picker. See the spec Part 2.

---

## 0. Rules for the implementer (read first)

1. Follow `AGENTS.md` of this repository:
   - Run `python scripts/code_graph.py` **before** editing code, and again after the final edit + `python scripts/code_graph.py --check`. Record the fingerprint and node/edge counts in the handoff.
   - One AGENTS task per session. These fixes are **not** S26. If you must record them, open a dedicated handoff (e.g. `handoffs/S25-FIX.md`) or attach them to the current fix task; do not start S26 inside the same session.
   - Commit only implementation + handoff + progress; never commit `graphify-out/`, `app/`, `pilot-data/`, `goldsettle.local.json`, TRX files or fixtures.
2. Do **not** change any of these while fixing F-01…F-09:
   - approval challenge semantics (3 min expiry, one in-flight per actor, restart invalidation, exact body digest, `X-GoldSettle-Approval` header);
   - the allowlist of summary fields (`SettlementSummary.Render`);
   - the fail-closed default of non-CM sensitive routes;
   - the manager command text grammar;
   - the integer-IRR / toman-display contract.
3. Minimal diff. No refactors, no renames, no framework changes.
4. Every fix ships with a regression test that fails before the fix and passes after.
5. Use the existing test helpers (`Sandbox`, `Host(telegram, model, approve:false, clock)`, `FakeTelegram`, `TestClock`, `CMApprovalStart/Confirm/Request` in `tests/GoldSettle.Tests/CustomerApprovalTests.cs`, `MatchSandbox`, `PostingSettings`, `InstructionBalances`). Synthetic data only.

### Verification commands (run from repository root)

```sh
dotnet build server/GoldSettle.csproj --nologo
dotnet test tests/GoldSettle.Tests/GoldSettle.Tests.csproj --nologo --filter "FullyQualifiedName~<ChangedTests>"
(cd web && npm ci --offline && npm run build)     # only if web/src changed
python scripts/code_graph.py && python scripts/code_graph.py --check
```

PostgreSQL tests (`StageTests`, relational recovery/posting tests) need `GOLDSETTLE_TEST_PG` pointing at a disposable server with CREATE DATABASE rights; they are *skipped* without it, and a skip is not a pass.

### Finding index

| ID | Severity | Area | One-line summary |
|---|---|---|---|
| F-01 | **High** | Sensitive approval / payment splits | `POST /api/payment-splits/{paymentId}` with `action:"approve"` always returns 409 when the real `TelegramSensitiveApproval` is active |
| F-02 | **High** | Manager policies | A newer short-lived policy hides an older still-active policy of the same scope + action |
| F-03 | Medium | Recovery / audit | Read-only GET endpoints write the whole state (`DossierAudit → Save`) and do so while `RecoveryHeld` |
| F-04 | Medium | Data integrity | Message/Order IDs are assumed contiguous (`Id == index + 1`) everywhere; legacy import and JSON load do not enforce it |
| F-05 | Medium | Anti-abuse | Any stranger's `/command` or private message causes a durable full-state write (`RejectCommand` / `QuarantineTelegram`) with no throttle |
| F-06 | Low | Secrets hygiene | `TryOwn` compares the owner bootstrap code with `!=` (not constant-time) |
| F-07 | Low | Determinism | `AddOfflineSample` uses `DateTimeOffset.UtcNow` instead of the injected `clock` |
| F-08 | Low (backlog) | Performance | Every save upserts every table and re-serializes the whole projection; fake-Kimia journal is re-read + re-validated per lookup; posting loop touches all claims every 2 s |
| F-09 | Low | Deploy example | `deploy/settings.example.json` enables `mockPostingEnabled: true` in the managed example |

Suggested execution order and batching (each batch = one commit, tests inside):
1. **Batch A (bug fix, highest value):** F-02, F-01 — both are small, testable, and in the financial-control path.
2. **Batch B (state safety):** F-03, F-04.
3. **Batch C (hardening):** F-05, F-06, F-07, F-09.
4. F-08 stays in the backlog unless the owner asks for it.

---

## F-01 — Split approval fails with 409 under the real Telegram approval adapter

**Severity:** High (the approve-split action cannot complete through the production adapter; only the unit-level `Pilot.ChangeSplit` tests pass because they bypass HTTP + adapter).

### Evidence (verify before editing)

- `server/Program.cs:457-458` — the split route registers **both** a `PanelOperation` and a `CustomerApprovalScope(SplitReport)`:
  ```csharp
  app.MapPost("/api/payment-splits/{paymentId:guid}", (Guid paymentId, SplitCommand command, ...) =>
      pilot.WithCustomerApproval(context, paymentId, () => pilot.ChangeSplit(Actor(context), paymentId, command)))
      .WithMetadata(queueSensitive, new CustomerApprovalScope(CustomerApprovalAction.SplitReport), new PanelOperation("تأیید یا گزارش تقسیم"));
  ```
- `server/SensitiveApproval.cs:33-45, 76-81` — for a route that has `PanelOperation` and a body action other than `report_non_payment` (i.e. `"approve"`), the adapter **rewrites** the scope to `CustomerApprovalAction.Panel` and forces `expectedVersion = 0`:
  ```csharp
  if (panel is not null && !(report && body.GetProperty("action").GetString() == "report_non_payment"))
  {
      if (report && body.GetProperty("action").GetString() != "approve") return false;
      scope = new CustomerApprovalScope(CustomerApprovalAction.Panel);
      expectedVersion = 0;
  }
  ```
  The challenge is issued with `ApprovalStamp(paymentId, Panel)` — a hash over `Bindings/Groups/Representatives/profiles` (`SensitiveApproval.cs:153-159`).
- `server/SensitiveApproval.cs:329-341` — `WithCustomerApproval` then compares the receipt stamp against
  `ApprovalStamp(id, context.GetEndpoint()?.Metadata.GetMetadata<CustomerApprovalScope>()?.Action)`
  i.e. `ApprovalStamp(paymentId, SplitReport)` — a hash over the claim/postings/reports (`SensitiveApproval.cs:160-165`). The two hashes differ → `throw new CustomerConflict()` → HTTP 409 with the "duplicate customer code / version changed" message.
- Nothing in the tests exercises a *successful* approve over HTTP. `tests/GoldSettle.Tests/PanelApprovalTests.cs:69` only checks start/pending/cancel for `payment-splits/…` with `{"action":"approve"}`; `tests/GoldSettle.Tests/PaymentSplitTests.cs` calls `pilot.ChangeSplit(...)` directly; `SettlementMvpTests.S18BPrivateApprovalBindsOperatorAndExactReport` (`tests/GoldSettle.Tests/SettlementMvpTests.cs:138-171`) covers only `/api/payments/{id}/non-payment`; `tests/ui-payment-split.cjs` mocks the HTTP responses.

### Required change

Add a distinct approval action for approve-split and stop rewriting the scope to `Panel`.

1. `server/SensitiveApproval.cs:5` — extend the enum:
   ```csharp
   internal enum CustomerApprovalAction { Status, GroupRevoke, RepresentativeEdit, RepresentativeGrant, RepresentativeRevoke, NonPayment, SplitReport, SplitApprove, Panel }
   ```
2. `server/SensitiveApproval.cs:33-93` (`AuthorizeAsync`) — for the split route (`panel is not null && scope?.Action == SplitReport`), keep the scope action and read `expectedVersion` from the body for **both** `"approve"` and `"report_non_payment"`:
   - `var operation = body.GetProperty("action").GetString();`
   - `"report_non_payment"` → stay `SplitReport`; `"approve"` → `scope = new CustomerApprovalScope(CustomerApprovalAction.SplitApprove)`.
   - Any other operation → `return false`.
   - Then fall through to the existing `expectedVersion` parsing (the current `else` branch, lines 82-90). Remove the branch that sets `Panel` + `expectedVersion = 0` when `report` is true. Keep the `Panel` path for routes that have **no** `CustomerApprovalScope` (e.g. `/api/allow`, `/api/intake/manual`, `/api/file/{id}`, `/api/question`, `/api/review/queue/…`).
   - Keep the role guard for `SplitReport` (only `Operator` can report) and add for `SplitApprove`: no role filter here — `CheckIntent` enforces `CanApproveSplit(actor)`. Remember `PanelAccess` on this route already restricts to Owner/Operator.
3. `SensitiveApproval.cs:153-175` (`ApprovalStamp`) — treat `SplitApprove` like `SplitReport`: `if (action is CustomerApprovalAction.NonPayment or CustomerApprovalAction.SplitReport or CustomerApprovalAction.SplitApprove)` → stamp over `{ claim, postings, reports }`. (This binds the approval to the split state, which is the reason `SplitReport` is stamped that way.)
4. `SensitiveApproval.cs:177-207` (`CheckIntent`) —
   ```csharp
   if (intent.Action is CustomerApprovalAction.NonPayment or CustomerApprovalAction.SplitReport or CustomerApprovalAction.SplitApprove)
   {
       var claim = state.PaymentClaims.SingleOrDefault(x => x.Id == intent.CustomerId);
       if (claim is null || state.Messages.SingleOrDefault(x => x.Id == claim.Evidence.MessageId) is not { } row ||
           !CanReadSplit(actor, row, claim)) throw new ScopeDenied();
       if (intent.Action == CustomerApprovalAction.SplitApprove)
       {
           if (claim.Split is null || !CanApproveSplit(actor) ||
               claim.Split.Proposals[^1].Version != intent.ExpectedVersion) throw new ReviewConflict();
           return;
       }
       if (!CanReportNonPayment(actor, row, claim)) throw new ScopeDenied();
       if (intent.Action == CustomerApprovalAction.SplitReport != (claim.Split is not null) ||
           (claim.Split?.Proposals[^1].Version ?? claim.ReviewVersion) != intent.ExpectedVersion) throw new ReviewConflict();
       return;
   }
   ```
   (`CanApproveSplit` is at `server/PaymentSplits.cs:69`; `CanReadSplit` is private in the same partial class — both are reachable from `SensitiveApproval.cs` because it is `sealed partial class Pilot`.)
5. `SensitiveApproval.cs:252` (`ConfirmCustomerApproval`) — add `SplitApprove` to the non-owner allowlist:
   `challenge.Intent.Action is not (Panel or NonPayment or SplitReport or SplitApprove)`.
6. `SensitiveApproval.cs:297` (`CancelPanelApproval`) — add `SplitApprove` to the allowlist so an operator can cancel a pending split approval.
7. `SensitiveApproval.cs:13` + `329-341` — carry the action in the receipt and compare against the receipt's own action:
   ```csharp
   sealed record CustomerApprovalReceipt(Guid CustomerId, string Stamp, CustomerApprovalAction Action = CustomerApprovalAction.Panel);
   ```
   `ConsumeCustomerApproval` returns `new(intent.CustomerId, challenge.Stamp, intent.Action)`. In `WithCustomerApproval`:
   ```csharp
   var expected = context.GetEndpoint()?.Metadata.GetMetadata<CustomerApprovalScope>()?.Action;
   var scopeMatches = receipt.Action == expected ||
       expected == CustomerApprovalAction.SplitReport && receipt.Action == CustomerApprovalAction.SplitApprove;
   if (value is not CustomerApprovalReceipt receipt ||
       (receipt.CustomerId == Guid.Empty
           ? receipt.Stamp != ApprovalStamp(Guid.Empty, CustomerApprovalAction.Panel)
           : receipt.CustomerId != id || !scopeMatches || receipt.Stamp != ApprovalStamp(id, receipt.Action)))
       throw new CustomerConflict();
   ```
   This keeps the "recheck bound state immediately before mutation" property for every action and removes the metadata/action mismatch class of bug.
8. Leave `Pilot.ChangeSplit` (`server/PaymentSplits.cs:206-244`) unchanged — its own guards (`CanApproveSplit`, `expectedVersion`, `CurrentSplitForRow`) stay as the last line of defence.

### Regression tests to add

In `tests/GoldSettle.Tests/PaymentSplitTests.cs` or `SettlementMvpTests.cs`, following the existing setup (the `Pilot` must have `SplitApprovers` containing the acting operator and `SplitsEnabled = true`; copy the settings used by the existing split tests):

- `S17SplitApprovalThroughTelegramProviderAppliesExactlyOnce`
  1. Seed a proposed split (same helper path as `PaymentSplitTests`).
  2. Boot `sandbox.Host(telegram, new FakeModel(), approve:false, clock:clock)` (real `TelegramSensitiveApproval`) and act as the operator (`OperatorAccount`/`Client(host)` with operator token).
  3. `POST /api/payment-splits/{paymentId}` body `{"action":"approve","key":"<guid>","expectedVersion":<proposalVersion>,"reason":"synthetic"}` → expect **403** with `approvalRequired:true` and `approval.command` starting with `/approve `.
  4. Confirm via private Telegram update from the operator (`CMApprovalConfirm`), retry the same request with `X-GoldSettle-Approval: <id>` → expect **200**, response `status:"split_approved"`.
  5. Retry the same header again → **403** (consumed once).
  6. A different `expectedVersion` with a fresh challenge → **403**.
  7. A body with `action:"report_non_payment"` as an Owner → **403** (only Operator may report).
- Re-run `S18BPrivateApprovalBindsOperatorAndExactReport` (non-payment path must stay green).
- Re-run `PanelApprovalTests.PanelWaitCancelAndExpiry` / `PanelFormsRequirePrivateApprovalForEachExactCommand` (they exercise `Panel` routes; no change expected).

### Done when

- New test passes; the tests listed above pass; `dotnet build` has 0 warnings.
- `grep -n "SplitApprove" server/SensitiveApproval.cs` shows all 7 touch points.
- No other route's approval flow changed (`git diff --stat` shows only `SensitiveApproval.cs` + one test file).

---

## F-02 — A newer short-lived policy hides an older still-active policy

**Severity:** High (a `StopPosting` / `StopAllocation` / `Emergency*` policy can be silently ignored after a later, shorter policy for the same scope+action expires).

### Evidence

`server/ManagerPolicies.cs:187-192`:
```csharp
private ManagerPolicy[] EffectivePolicies(PolicyScope scope, DateTimeOffset now) =>
    state.Policies.Where(policy => policy.Rule.Scope is { } own &&
        own.Customer == scope.Customer && own.Due == scope.Due &&
        (own.RequestId is null || own.RequestId == scope.RequestId) && policy.Rule.EffectiveFrom <= now)
        .GroupBy(policy => (policy.Rule.Scope, policy.Rule.Action))
        .Select(group => group.Last()).Where(policy => policy.Rule.ExpiresAt > now).ToArray();
```
`ValidatePolicy` (`ManagerPolicies.cs:99-118`) only requires a new policy's `EffectiveFrom` to be `>=` the previous one of the same scope+action; it does not require the new `ExpiresAt` to be at least as late. So:

- Policy A: scope (12, 2026-01-15), `StopPosting`, effective t0 … t0+10d.
- Policy B: same scope+action, effective t0+1d … t0+2d (accepted).
- At t0+3d: the group `Last()` is B, which is expired → filtered out → **no policy returned**, although A is still active.

All policy consumers go through this method: `EffectiveRequestPolicies` → `CheckCandidate` (allocation + posting guards), `PostingGuard`, `AllocationStoppedFor`, `AffectedBy` is unaffected, `PolicyStatus.activeVersions`.

### Required change

`server/ManagerPolicies.cs:187-192` — filter the active window **before** choosing the latest policy:
```csharp
private ManagerPolicy[] EffectivePolicies(PolicyScope scope, DateTimeOffset now) =>
    state.Policies.Where(policy => policy.Rule.Scope is { } own &&
        own.Customer == scope.Customer && own.Due == scope.Due &&
        (own.RequestId is null || own.RequestId == scope.RequestId) &&
        policy.Rule.EffectiveFrom <= now && policy.Rule.ExpiresAt > now)
        .GroupBy(policy => (policy.Rule.Scope, policy.Rule.Action))
        .Select(group => group.MaxBy(policy => policy.Version)!).ToArray();
```
(`MaxBy(Version)` is explicit and independent of list order. If two same-action policies overlap while both are active, the newer one wins — same as before.)

Do **not** change `ValidatePolicy`'s overlap rules in this batch; that is a policy question for the owner.

### Regression tests to add

In `tests/GoldSettle.Tests/ManagerPolicyTests.cs` (reuse `SetPolicy`, `PolicyClock`/clock helpers, the preview+confirm helper if present):

- `S13NewerShortPolicyDoesNotHideOlderActiveStopPolicy`
  1. At `clock.Now = t0`: preview + confirm `StopPosting` for scope (customer 12, due D), `EffectiveFrom = t0`, `ExpiresAt = t0 + 10d` → version v1.
  2. At `t0 + 1d`: preview + confirm a second `StopPosting`, same scope, `EffectiveFrom = t0 + 1d`, `ExpiresAt = t0 + 2d` → version v2.
  3. At `t0 + 1d + 1h`: assert the active policy is v2 (e.g. `PolicyStatus(...).activeVersions` contains v2 and not v1; or `CheckCandidate` returns `policy_stop`).
  4. At `t0 + 3d`: assert `PolicyStatus(...).activeVersions` contains **v1** (and not v2), and that a `CheckCandidate(PolicyStage.Posting, …)` / posting guard result is `Stopped("policy_stop")`.
  5. At `t0 + 11d`: assert no active policy and no `policy_stop`.

### Done when

- The new test fails on the old code (step 4) and passes after the change.
- Existing `ManagerPolicyTests` and `S22` dashboard tests pass unchanged.

---

## F-03 — GET endpoints write the whole state, also during `RecoveryHeld`

**Severity:** Medium (recovery-hold integrity + availability: every panel read mutates the store; a slow/full-save in relational mode makes reads fail or block all writers).

### Evidence

- `server/PartnerDossier.cs:72-82` — `DossierAudit` appends to `state.Activity` and calls `Save()`.
- It is called from GET handlers:
  - `Pilot.ListCustomers` (`server/Customers.cs:149`), `GetCustomer` (`Customers.cs:161`),
  - `Pilot.CustomerGroups` (`server/CustomerGroups.cs:11`), `RepresentativesFor` (`server/CustomerRepresentatives.cs:74`),
  - `Pilot.CustomerHistory` with `audit: true` (`server/Program.cs:357-358` → `server/CustomerHistory.cs:194`),
  - `Pilot.CustomerBalancesFor` for staff (`server/CustomerHistory.cs:23`),
  - `Pilot.ReadDossier` (`server/PartnerDossier.cs:209`), `ExportDossier` (`PartnerDossier.cs:228`), `ReadDossierEvidence` (`PartnerDossier.cs:257,262`),
  - `Pilot.Dashboard` (`server/ManagerDashboard.cs:246`).
- `server/Program.cs:193-196` blocks only `access.Sensitive || non-GET` while `RecoveryHeld`, so every GET above still executes `Save()` during a recovery hold.
- `Pilot.Save()` (`server/Pilot.cs:208-224`) has no recovery check; in relational mode `RuntimeStore.Save` (`server/RuntimeStore.cs:172-224`) loads and upserts **every** table and rewrites `Checkpoint.SecurityProjection`, `MediaProjection`, `OwnerId`, `Cursor`. All of this runs inside `lock (gate)` (`Pilot.cs:78`) — a blocked or slow save stalls all writers.
- `Pilot.DossierAudit`'s rollback `if (ReferenceEquals(state.Activity, audit))` never matches in relational mode because a failed `RuntimeStore.Save` replaces `state` with `Clone(committed!)` (`Pilot.cs:214`).

### Required change (recommended: append-only audit + hold guard)

1. `server/RuntimeStore.cs` — add a small append-only method that inserts one `Audit` row without touching any other table:
   ```csharp
   internal int AppendAudit(Activity item)
   {
       if (faulted || session.State != ConnectionState.Open) throw new IOException("Transactional writer requires restart.");
       try
       {
           using var db = Db(); using var tx = db.Database.BeginTransaction();
           var next = (db.Audit.Max(x => (int?)x.Id) ?? 0) + 1;
           db.Audit.Add(new StoreAudit { Id = next, AtUtc = item.At.ToUniversalTime(), OffsetMinutes = (int)item.At.Offset.TotalMinutes, Evidence = Encode(item) });
           db.SaveChanges(); tx.Commit();
           return next;
       }
       catch (Exception) { faulted = true; throw new IOException("Audit append failed."); }
   }
   ```
   (`Encode<T>` is private static in `RuntimeStore` — moving the method there gives access. Use the same `Json` options.)
2. `server/PartnerDossier.cs:72-82` — rewrite `DossierAudit`:
   ```csharp
   private void DossierAudit(StaffAccount actor, string kind, Guid? id, string outcome, int? source = null)
   {
       if (RecoveryHeld) return;   // never mutate the store while the recovery hold is active
       var text = $"actor={StoreUnits.Id(actor.TelegramId)};customer={id};{outcome}";
       if (relational is not null)
       {
           var entry = new Activity(clock.GetUtcNow(), kind, null, null, text, source);
           relational.AppendAudit(entry);
           state.Activity.Add(entry);
           return;
       }
       Log(kind, null, null, text, source);
       try { Save(); }
       catch
       {
           if (state.Activity.Count > 0 && state.Activity[^1] == new Activity(clock.GetUtcNow(), kind, null, null, text, source))
               state.Activity.RemoveAt(state.Activity.Count - 1);
           throw;
       }
   }
   ```
   Simpler and safer for the JSON branch: build the `Activity` value first, `Log(...)` via `state.Activity.Add(entry)`, and on failure remove by reference/count:
   ```csharp
   var before = state.Activity.Count;
   state.Activity.Add(entry);
   try { Save(); } catch { if (state.Activity.Count == before + 1) state.Activity.RemoveAt(before); throw; }
   ```
   (For relational: `AppendAudit` happens before `state.Activity.Add`, so a failed append leaves memory untouched.)
3. Check the next relational `RuntimeStore.Save` still upserts the same `Audit` row idempotently: `state.Activity` now contains the appended entry at index `next - 1` because `Load()` orders `Audit` by `Id` and `Save()` enumerates `state.Activity.Select((x, i) => … Id = i + 1)`. **Verify this assumption** before committing: if `state.Activity` and `db.Audit` can diverge in id vs index (e.g. after `DossierAudit` inside the same request as another Save), the next `Upsert` would throw "Historical row removal prohibited" or overwrite. To guarantee alignment, in `RuntimeStore.AppendAudit` assert `state.Activity.Count + 1 == next` (pass the expected next id from `Pilot`: `relational.AppendAudit(entry, state.Activity.Count + 1)`) and fail closed with `IOException` when the database sequence is not exactly `state.Activity.Count + 1`.
4. Do not change `Pilot.Save()`'s recovery behaviour in general (writes are already blocked in the HTTP layer for non-GET and sensitive routes).

### Regression tests to add

- JSON mode (always runs): create a `store.recovery` marker before boot (see `tests/GoldSettle.Tests/RecoveryTests.cs` / `S24` helpers for how the held state is built), boot the host, `GET /api/state` → 200, `GET /api/customers` (owner token) → 200, assert `pilot.Snapshot().Activity` count is unchanged and the `store.json` bytes are unchanged.
- Relational mode (`GOLDSETTLE_TEST_PG`): seed the stage/activate path used by `StageTests`, then as owner `GET /api/customers` → 200; open a `StoreDb` and assert exactly one new `Audit` row was inserted, and `Checkpoints.SecurityProjection` (or a hash of the row) and `Orders`/`Inbox` rows are byte-identical to before the request. Without `GOLDSETTLE_TEST_PG` the test must be `Skip`ped with the existing skip convention (not silently pass).

### Done when

- Reads no longer call `RuntimeStore.Save`; the recovery-hold test passes.
- No `DossierAudit` call path reaches `Save()` while `RecoveryHeld`.

---

## F-04 — Contiguous-ID assumption is not validated at load

**Severity:** Medium (data-integrity guard; a legacy JSON store with non-contiguous message/order IDs silently corrupts the wrong row on the next write).

### Evidence

Many write paths address messages by `state.Messages[row.Id - 1]` instead of by position:
`server/Pilot.cs:191-192, 242, 631, 647, 664, 684, 751 (FindIndex ok), 827`; `server/ReviewQueue.cs:337`; `server/CustomerApp.cs:240, 243`; `server/Recovery.cs:140`; `server/PaymentMatching.cs:383`; `server/Allocations.cs:257` (`OrderId = state.Orders.Count + index + 1`), `Pilot.cs:583, 703, 957` (`Id = Count + 1`).

Guards exist only in `RuntimeStore` activation (`server/RuntimeStore.cs:69-71`, checks `Inbox` and `Orders`) and partially in `LegacyStage.Import` (`server/TransactionalStore.cs:145`, only `Id <= 0`). The JSON load path (`server/Pilot.cs:142`) validates nothing.

### Required change

1. Add in `server/Pilot.cs`:
   ```csharp
   private void ValidateStateIdentity()
   {
       if (state.Messages.Any(row => row.Id <= 0) || state.Messages.Where((row, index) => row.Id != index + 1).Any() ||
           state.Orders.Where((order, index) => order.Id != index + 1).Any())
           throw new PilotException("شناسه‌های پیام یا دستور پیوسته نیستند؛ پیش از ادامه داده را تطبیق دهید.");
   }
   ```
   Call it inside the constructor right after `state` is loaded (both JSON and relational branches, before `BootstrapCustomers`, `Pilot.cs:163`).
2. In `server/TransactionalStore.cs:145` (`LegacyStage.Import`) add the same contiguity check for `Messages` and `Orders`:
   ```csharp
   if (state.Messages.Where((m, i) => m.Id != i + 1).Any() || state.Orders.Where((o, i) => o.Id != i + 1).Any())
       throw new InvalidDataException("Non-contiguous legacy identifiers; review manually.");
   ```
   (`RuntimeStore` activation already re-checks `Inbox`/`Orders`; keep it.)
3. Do not auto-renumber. A store that fails this check must be reconciled by an operator on a copy.

### Regression tests to add

- JSON mode: write a `store.json` in a temp data dir with messages `[Id=1, Id=3]`, construct `new Pilot(settings)` → `PilotException` with the Persian message; and a contiguous `[1,2]` store loads fine.
- `LegacyStageTests` (or wherever `LegacyStage.Import` is tested, `StageTests.cs`): a snapshot with a gapped `Messages` id list is rejected before `EnsureCreated`/inserts.

### Done when

- Both tests pass; existing stage/activation tests still pass.

---

## F-05 — Unauthorized Telegram input causes a durable write per message

**Severity:** Medium (availability / audit flooding; a member in a connected group, or any stranger in a private chat with the bot, can force a full-state save per message).

### Evidence

- `server/Telegram.cs:377-387` — any message starting with `/` in a connected group (from any sender, including strangers) calls `pilot.RejectCommand(chat, user, id)`; `Pilot.RejectCommand` (`server/Pilot.cs:512-515`) calls `SaveSecurity(() => Log("authorization_denied", ...))` → full `Save()`.
- `server/Telegram.cs:345-362` — private `/bind <code>` from any user calls `RejectCommand` on failure.
- `server/Telegram.cs:388-392` — any non-authorized group message calls `pilot.QuarantineTelegram(chat, id)` (`Pilot.cs:620-623`) → `SaveSecurity(Log("intake_quarantine"))` per message.
- No throttle exists anywhere.

### Required change

Throttle the `authorization_denied` records per `(chat, sender)` and the quarantine record per `(chat, sender)`:

1. In `server/Pilot.cs` add a private in-memory map, e.g.
   ```csharp
   private readonly Dictionary<(long Chat, long User), DateTimeOffset> lastDenied = [];
   ```
2. In `RejectCommand`: under `lock (gate)`, if `lastDenied.TryGetValue((chat, sender), out var at) && clock.GetUtcNow() - at < TimeSpan.FromSeconds(60)` → return without writing; otherwise store the timestamp and write as today.
3. In `QuarantineTelegram`: same map (or a separate one) with the same 60-second window; skip the `SaveSecurity` when throttled.
4. The map is in-memory only (process restart clears it) — acceptable because it only bounds log volume. Bound its size (e.g. clear when `Count > 10_000`).
5. Keep the behaviour for the audit-logged events that matter (the first event per sender per minute is still recorded).

### Regression tests to add

- In `BaselineTests`/`S02`-style test with `FakeTelegram` and a `TestClock`: enqueue 5 group `/foo` messages from the same non-member sender within 1 minute → assert exactly one `authorization_denied` activity row; advance the clock by 61 s and send another → second row appears. Repeat for a non-authorized member's photo message (`intake_quarantine`).

### Done when

- New test passes; `S02`/`S06` tests still pass (they assert one quarantine row per first message).

---

## F-06 — Owner bootstrap code compared with `!=`

**Severity:** Low (96-bit random code, loopback/Telegram-delivered; still, a credential comparison should be constant-time and consistent with `ConfirmCustomerApproval`).

### Evidence

`server/Pilot.cs:350` — `OwnerCode != code` in `TryOwn`. Contrast `server/SensitiveApproval.cs:250-251` which uses `CryptographicOperations.FixedTimeEquals` on hashes.

### Required change

```csharp
if (state.Owner is not null || configuredOwner != user || OwnerCode is not { } expected ||
    expected.Length != code.Length ||
    !CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(expected), System.Text.Encoding.UTF8.GetBytes(code))) return false;
```
(Existing `using System.Security.Cryptography;` is already at the top of `Pilot.cs`.)

### Regression tests

Existing `/owner` bootstrap tests (S06) must stay green; no new test required beyond that (a timing test is not meaningful).

---

## F-07 — `AddOfflineSample` bypasses the injected clock

**Severity:** Low (test determinism; the sample timestamp ignores `TestClock`).

### Evidence

`server/Pilot.cs:958` — `var sent = DateTimeOffset.UtcNow;` while the rest of `Pilot` uses `clock.GetUtcNow()`.

### Required change

`var sent = clock.GetUtcNow();`

### Regression tests

In the offline-sample test (or add one): construct `Pilot` with a fixed `TestClock`, call `AddOfflineSample()`, assert the three sample messages' `SentAt == clock.GetUtcNow()`.

---

## F-08 — Performance observations (backlog, do not implement in this batch)

Owner deferred load/performance acceptance for S25. Record these in the handoff as known risks; implement only if the owner asks:

1. `RuntimeStore.Save` (`server/RuntimeStore.cs:162-224`) loads every table into dictionaries and upserts every row on every save; `Upsert` on `Audit`, `Inbox`, `Orders`, `Entries`, `Outbox`, `Members`, `Revisions` is O(history) per write. With F-03 fixed, at least GETs stop doing it.
2. `Pilot.Clone`/`Snapshot` serialize the whole state to JSON (`Pilot.cs:206, 228`); `CaptureTelegram` clones the whole state twice per Telegram update (`Pilot.cs:266, 476` inside `SaveSecurity`).
3. `PolicyFakeBalances` (`server/ManagerPolicies.cs:359-400`) opens a new `FakeKimia` per lookup and re-reads + fully validates `journal.json` (O(journal) per call); called per claim every `PaymentPostingWorker` tick (`server/PaymentPosting.cs:396-409`, 2 s) for every non-verified claim, and per `AdvancePosting` lookup ×2.
4. `ProcessPostingQueue` iterates all payment claims every 2 s; `DispatchSummary`/`DispatchNextInstruction` scan all rows per tick.
5. `CheckPaymentMatch` scans every previous message's `ReceiptReadings` (`server/PaymentMatching.cs:288-302`) — already noted in `docs/corrective-review.md` R06.

---

## F-09 — Managed deployment example enables mock posting

**Severity:** Low (configuration default vs S26 requirement "No automatic production activation").

### Evidence

`deploy/settings.example.json` sets `"mockPostingEnabled": true` while `"operations": { "managed": true, … }`. Copying the example as-is starts the posting worker (fake Kimia) without an explicit enable step. `deploy/README.md` and the S26 card both say activation must be explicit.

### Required change

- Set `"mockPostingEnabled": false` in `deploy/settings.example.json`; add a comment in `deploy/README.md` (step 2) stating the enable flag and that the worker only talks to the mock Kimia journal (`pilot-data/FAKEKIMIA-S13`, via `PolicyFakeBalances`).
- No code change.

---

## Checked and found NOT to be defects (do not "fix" these)

- `web/src/main.jsx:57` `digit()` (`charCodeAt(0) % 16`): works because U+06F0 and U+0660 are multiples of 16 and the digit blocks are contiguous.
- JSON strings for `long` fields in minimal-API DTOs (`chatId`, `userId`): ASP.NET Core minimal-API JSON options use `JsonNumberHandling.AllowReadingFromString`; existing tests (`PanelApprovalTests`) already rely on it.
- `deploy/Caddyfile.example` sets `header_up Host 127.0.0.1:5182`, which satisfies the `Host is "127.0.0.1" or "localhost"` gate in `Program.cs:90-95`.
- `Order.Amount` truncation for non-multiple-of-10 allocation amounts: `Order.StoredAmountIrr` reads `AllocationAmountIrr` (`Pilot.cs:27`), so the full IRR amount is preserved; only the legacy toman `Amount` display is truncated to whole toman.
- `CustomerHistory(audit:true)` on GET is intentional audit; the defect is how it persists (F-03), not that it audits.

---

## Handoff template (for the implementer)

```markdown
# S25-FIX — code review fixes F-01..F-09
Baseline SHA: f076151
Commits: <sha> batch A (F-02, F-01); <sha> batch B (F-03, F-04); <sha> batch C (F-05, F-06, F-07, F-09)
Tests: dotnet test --filter "..." -> N passed / 0 failed / K skipped (list skipped reasons: PG/OCR env)
New tests: <method names>
Graphify: nodes/edges before -> after; fingerprint sha256; `python scripts/code_graph.py --check` OK
Rollback: revert commits; no schema change; no data migration
Risks: F-08 items unchanged
```
