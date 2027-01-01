# GoldSettle — AUTH / in-panel approval contract prep (AUTH-00, docs-only draft)

- **Task:** `AUTH-00` — AUTH + in-panel approval contract prep (docs only; approved decisions only; `Q-AUTH-10..13` / `Q-APR-V` pending).
- **Revision:** tracker revision 4.13 (2027-01-01), approved in `docs/review/2027-01-01-rev4.13-auth-inpanel-approval-registration-plan.md`; owner direction recorded in `docs/review/discovery-v0.9/OWNER-DECISIONS.md` §AF.
- **Base:** verified `origin/main` `d33521f8b40ff8a9ffe1c9e280db423329c4a1f0` (`plan/rev4.13/AUTH-00` worktree). Documentation-only: no product, test, config, credential, database, network or live-service change; no implementation is authorized by this document.
- **Purpose:** freeze the approved decisions and draft HTTP/JSON boundaries for the future `AUTH-*` and `APR-*` cards, while keeping every unanswered owner question visibly unanswered. This is **not** a policy decision and does not answer any pending gate.

## 1. Authority and scope

This document preserves and restates the owner-approved direction from `OWNER-DECISIONS.md` §AF and the revision 4.13 registration plan. The approved direction is:

1. **Panel-only management:** all administrative management and approvals are to be performable inside the panel. Independent **Manager** approval is in-panel; no Telegram requirement for the new approval channel; no self-approval; no privilege elevation; **Owner role is never grantable**.
2. **Independent panel accounts:** panel accounts are independent of Telegram numeric IDs. No Telegram numeric ID is required or stored for a panel account. Telegram remains a separate business/group plane (business receipts, notifications and customer-group messaging are preserved). Non-panel service authentication (`CustomerAppIdentity` / `/api/customer-app`) is preserved.
3. **Username/password, including Owner:** Owner logs in with username/password. The old 64-character panel access-key login is **not retained** for Owner or any panel account, and the new authentication path has **no legacy key fallback**. There is **no migration/revocation workflow** for existing panel users (none). Existing authentication remains safe and unchanged until a separately approved safe replacement (`AUTH-08`).
4. **One server-authorized role from the first screen:** one server-authorized role per session, no role union. The role is selected on the first login screen; no extra roles and no unnecessary second role-picker UI; logout/re-login is required to switch roles. All five roles (Owner, Manager, Operator, Accountant, Support) are shown as single-select on the first login screen; the server authorizes the selected role and rejects an unauthorized selection. The Owner account holds the Owner role only. Additional roles are non-Owner only.
5. **Session and credential behaviour:** a server-generated one-time temporary password is shown once and forces a password change on first login. Sessions are absolute 12-hour, non-sliding, in-memory sessions; no sliding refresh; immediate revocation; server restart invalidates sessions. In-product password reset requires independent Manager approval. No default credentials or secrets.
6. **Visual and scope history:** the existing S-17/S-16 visuals are approved with the deltas listed in §6. The S-18 re-scope remains an explicit pending visual gate (`Q-APR-V`): the old S-18 Passkey visual is design history only and is not claimed as approved.
7. **Preservation:** business Telegram (receipts/notifications/customer-group messaging), non-panel service authentication (`CustomerAppIdentity` / `/api/customer-app`), existing authentication until safe replacement, existing role/scope checks, and audit history are preserved. No security weakening.
8. **No external admin:** there is no external administrator, external identity provider or separate external admin console in scope. Panel management is performed in-panel.

### 1.1 Non-goals of AUTH-00

- No product source, tests, fixtures, configuration, credentials, schema/database, network, Telegram or Kimia operation is changed or performed.
- No login/session/admin/approval route is implemented by this card.
- No approval authority matrix, expiry duration, approval factor, group/customer scope model, Owner bootstrap/recovery design, password policy/lockout policy, legacy fallback or provisional approval UI is decided here.
- `AUTH-01` is additive storage/validation only; `AUTH-02` and later cards remain blocked until their gates/dependencies clear (see §3).

## 2. Approved behaviour — normative checklist

| # | Approved decision | Source |
|---|---|---|
| A1 | Panel-only administrative management and approvals; no external admin | `OWNER-DECISIONS.md` §AF; rev 4.13 plan §"Owner-approved direction" |
| A2 | Independent panel accounts; no Telegram numeric ID required or stored; Telegram is a separate business/group plane | §AF; rev 4.13 plan §1 |
| A3 | Username/password login, including Owner; old 64-character panel access-key login not retained; **no legacy key fallback** in the new auth path; no migration/revocation workflow; existing auth remains safe until replacement | §AF; rev 4.13 plan §1; `AUTH-00` acceptance |
| A4 | One server-authorized role per session selected on the first login screen; no role union; no second role-picker; logout/re-login to switch; five roles shown single-select; unauthorized role rejected | §AF; rev 4.13 plan §1; `AUTH-05` acceptance |
| A5 | Owner role is never grantable; Owner account has Owner only; additional roles are non-Owner only | §AF; `AUTH-01`/`AUTH-02`/`APR-01` tracker scope |
| A6 | Independent in-panel Manager approval; no self-approval; no privilege elevation | §AF; rev 4.13 plan §1 |
| A7 | Server-generated one-time temporary password shown once; forced change on first login; only hash persisted; no plaintext in state/logs/audit | §AF; rev 4.13 plan §1; `AUTH-01`/`AUTH-02` acceptance |
| A8 | Absolute 12-hour non-sliding in-memory sessions; no sliding refresh; immediate revocation; restart invalidates sessions; password reset/deactivation/role removal immediate | §AF; rev 4.13 plan §1 |
| A9 | In-product password reset with independent Manager approval; no default credentials/secrets | §AF; rev 4.13 plan §1 |
| A10 | Preserve business Telegram (receipts/notifications/customer-group messaging), `CustomerAppIdentity` / `/api/customer-app`, existing authentication until safe replacement, existing role/scope/audit | §AF; rev 4.13 plan §1; `AUTH-08` scope |
| A11 | S-17/S-16 approved visual deltas; S-18 re-scope pending `Q-APR-V` (old Passkey visual is design history) | §AF; rev 4.13 plan §1; §6 below |

## 3. Pending owner gates — unanswered, not assumed

These questions remain open in tracker revision 4.13 (`openOwnerGates` / `pendingOwnerQuestions`). **None is answered by AUTH-00 or by this contract.** No policy, matrix, expiry, factor, scope, bootstrap/recovery design or legacy fallback may be inferred from the draft wire shapes below.

| Gate | Exact unanswered question | Blocks | Explicitly not decided here |
|---|---|---|---|
| `Q-AUTH-10` | Owner bootstrap/recovery: confirm host-local one-time CLI bootstrap and/or one-time recovery codes, no default credentials/network/Telegram bootstrap, and that Manager approval/reset never applies to Owner? | `AUTH-03` (blocked-owner); `AUTH-04` depends on it | No Owner bootstrap route/code/CLI, no recovery codes, no Owner reset flow, no assumption that Manager reset applies or does not apply to Owner |
| `Q-AUTH-11` | In-panel approver authority matrix: who may approve each operation class (Owner-initiated actions with a single Owner, Manager reset boundaries, role grants, split/release approvals, privilege-elevation boundary)? | `AUTH-04`, `APR-01`, `APR-02`, `APR-03` (blocked-owner) | No operation-class matrix, approver eligibility rule, role-grant authority or privilege-boundary rule; `GET /api/approvals/inbox` eligibility is intentionally unspecified |
| `Q-AUTH-12` | Operator/Accountant group-scoped access without a Telegram id: explicit panel-side customer/group scope per account, role grants all bound groups, or optional Telegram link? | `AUTH-02` (blocked-owner), `AUTH-04`/`APR-01` notes, `AUTH-07` upstream | No group-scope/customer-scope fields, no identity mapping or optional Telegram-link model |
| `Q-AUTH-13` | Approval factor for financial/secret-adjacent in-panel approvals: session-authenticated different active account sufficient, or WebAuthn/Passkey required before any in-panel approval? | `AUTH-04`, `APR-01`, `APR-02`, `APR-03` (blocked-owner) | No decision that session auth is sufficient; no WebAuthn/Passkey endpoint or payload claimed approved; no factor field in the draft approve request |
| `Q-APR-V` | Owner visual approval of S-18 re-scoped in-panel approval UI (inbox/waiting/approve/reject without Passkey or Telegram; old S-18 Passkey visual is design history)? | `APR-02` (blocked-owner); `APR-04` upstream | No S-18 visual approval, no provisional approval modal design, no inbox/waiting UI claim |

Other pending gates retained by the tracker (`Q-15`, `Q-26`, `Q-KIM-1`, `Q-KIM-2`, `KG-12`, `KG-13`, `KG-15`) are outside AUTH-00 scope and are not addressed here.

## 4. Draft HTTP/JSON contract (proposed for future cards — NOT implemented)

> **Status of this section:** the wire shapes below are a **draft implementation boundary for future `AUTH-02` / `AUTH-04` / `APR-01` work**, written to keep future cards consistent with approved decisions. They are **not** owner-approved policy details and must not be represented as answering §3. Any shape that depends on a pending gate is explicitly marked **PENDING**.

### 4.1 Common conventions

- Base path `/api`; JSON request/response bodies (UTF-8); all panel API responses keep `Cache-Control: no-store` (existing middleware behaviour in `server/Program.cs`).
- Error envelope follows the current API shape: `{ "error": "<server-owned message>" }`. Clients branch on HTTP status and documented flags, never on message text.
- `401` is generic for invalid login credentials or selected role, and for a missing/invalid/expired/revoked session. The same status and body shape are used for unknown username, wrong password, and unauthorized role (no account/role enumeration). No lockout threshold or rate-limit policy is fixed here.
- `400` is used for malformed JSON or invalid/unknown fields; `403` for unauthorized role/scope, forced-password-change gate, or independent approval requirement; `409` for version/state conflicts (`{ "error": "...", "conflict": { ... } }` where applicable); `204` for successful no-content actions; `404` for unknown admin target/approval id.
- Authenticated session transport: `Authorization: Bearer <sessionToken>`. The session token is server-generated, opaque, stored only in server memory, and is **not** the legacy 64-character access key. The new auth path resolves only in-memory sessions and never resolves a legacy key. Existing panel key authentication remains unchanged until `AUTH-08`; the two paths must not be composed into a fallback.
- Role enum (wire values): `"owner"`, `"manager"`, `"operator"`, `"accountant"`, `"support"` — matching existing `StaffRole` serialization (`server/Authorization.cs`; `web/src/main.jsx` labels: مالک، مدیر، اپراتور، حسابدار، پشتیبان).
- Timestamps are ISO-8601 UTC strings (`2027-01-01T00:00:00Z`). Record mutations carry `expectedVersion`/`version` as in existing staff routes.
- No response, log, audit entry, state projection or DOM may contain a plaintext password, temporary password, session token, key hash or other secret.

### 4.2 Login / role-on-first-screen

**Approved behaviour:** username/password including Owner; role is selected on the first login screen only from the five roles; only server-authorized roles are accepted; one role per session; no role union; no second role-picker endpoint; unauthorized role and invalid credentials return generic `401`; no legacy key field or fallback; Owner account has Owner only; additional roles are non-Owner only.

`POST /api/auth/login` — unauthenticated.

Request (exact draft shape; unknown fields, including any `accessKey`, `key`, `token` or legacy credential field, are rejected with `400` and never fall back):

```json
{
  "username": "operator.demo",
  "password": "<string>",
  "role": "operator"
}
```

`role` must be one of `owner | manager | operator | accountant | support`. `username` is normalized by the server; `password` is verified against the stored salted slow hash. The server checks that the selected role is authorized for that account (primary role, or an additional non-Owner role; Owner only for the Owner account).

Success — `200`:

```json
{
  "sessionToken": "<opaque server-generated in-memory token>",
  "role": "operator",
  "mustChangePassword": false,
  "expiresAt": "2027-01-01T19:35:00Z",
  "account": {
    "id": "<uuid>",
    "username": "operator.demo",
    "displayName": "<display name>"
  }
}
```

- `expiresAt` is the absolute 12-hour deadline from session creation; there is no refresh endpoint and no sliding extension.
- If the credential is a one-time temporary password, `mustChangePassword` is `true` and the forced-change gate below applies before normal panel use.
- Failure — `401` with the same generic body for invalid username, invalid password, or role not authorized for that account:

```json
{ "error": "<generic invalid-credentials message>" }
```

- No endpoint exists for a second role selection/role-challenge flow. Changing role requires `POST /api/auth/logout` and a new `POST /api/auth/login`.
- The login route must not accept the legacy 64-character key; it must not be wired as a fallback or migration path.

### 4.3 Session, password change and logout

**Approved behaviour:** absolute 12-hour non-sliding in-memory sessions; immediate revocation; restart invalidates sessions; forced one-time temporary password change; password change revokes other sessions and continues the current session only if the selected role remains authorized; logout returns to login and is the only way to switch roles.

`GET /api/auth/session` — authenticated. Returns the current session view; never returns the token or a secret.

```json
{
  "account": {
    "id": "<uuid>",
    "username": "operator.demo",
    "displayName": "<display name>"
  },
  "role": "operator",
  "mustChangePassword": false,
  "issuedAt": "2027-01-01T07:35:00Z",
  "expiresAt": "2027-01-01T19:35:00Z"
}
```

- Missing, invalid, expired, revoked or post-restart token → `401`. There is no refresh or renewal route.
- **Forced-change gate (draft wire detail for `AUTH-02`):** while `mustChangePassword` is `true`, only `GET /api/auth/session`, `POST /api/auth/password/change` and `POST /api/auth/logout` are permitted. Any other authenticated panel endpoint returns `403`:

```json
{ "passwordChangeRequired": true, "error": "<message>" }
```

`POST /api/auth/password/change` — authenticated (also used for the forced first-login change).

```json
{
  "currentPassword": "<string>",
  "newPassword": "<string>"
}
```

- Success `200`:

```json
{ "mustChangePassword": false }
```

- The server verifies `currentPassword` against the stored hash, stores only a salted slow hash of `newPassword`, clears `MustChangePassword`, revokes all other sessions of that account immediately, and keeps the current session only if the selected role is still authorized for the account. A removed role/deactivated account fails `403`/`401` immediately with no fallback.
- Password strength/composition and lockout rules are **not fixed by revision 4.13**; no speculative numeric policy is recorded here. No plaintext password is logged, audited or returned.
- Failure `401`/`403` uses the common error envelope; wrong current password does not reveal account state.

`POST /api/auth/logout` — authenticated; body `{}`; success `204`. Revokes the current session immediately. Logout/re-login is the approved way to switch role.

### 4.4 Admin account boundaries (draft; dependency- and gate-blocked)

**Approved behaviour:** panel-only management of independent panel accounts (no Telegram numeric ID, no access-key/config-source fields); username accounts; primary role plus additional non-Owner roles; Owner role never grantable; Owner account has Owner only; one-time temporary password shown once; in-product reset with independent Manager approval; immediate revocation; only credential hashes persisted. **Authority matrix (`Q-AUTH-11`), group scope (`Q-AUTH-12`) and approval factor (`Q-AUTH-13`) are pending; these endpoints remain unimplemented until those gates and `AUTH-04`/`APR-01` clear.** Every mutation below is a sensitive operation subject to independent approval (§4.5). Approval eligibility is **PENDING `Q-AUTH-11`**.

Account view (exact draft shape; never contains a password, hash, session token, Telegram id, access key or config source):

```json
{
  "id": "<uuid>",
  "username": "operator.demo",
  "displayName": "<display name>",
  "primaryRole": "operator",
  "additionalRoles": ["accountant"],
  "active": true,
  "hasCredential": true,
  "mustChangePassword": false,
  "version": 1,
  "createdAt": "2027-01-01T07:35:00Z",
  "updatedAt": "2027-01-01T07:35:00Z"
}
```

`GET /api/panel-accounts` — authenticated read; `200` `{ "items": [ AccountView, ... ] }`. No secret or legacy credential state is listed. Manager/scope visibility beyond the current role/scope rules is **PENDING `Q-AUTH-12`**; do not add customer/group scope fields.

`POST /api/panel-accounts` — create account (sensitive; blocked by `Q-AUTH-11`). Request:

```json
{
  "username": "operator.demo",
  "displayName": "<display name>",
  "primaryRole": "operator"
}
```

- `primaryRole` must not be `owner` (Owner role is never grantable by this route); Owner accounts are not created through this admin route (bootstrap is `Q-AUTH-10` pending). `username` is normalized/unique. No `telegramUserId`/Telegram id field is accepted.
- Success `201`:

```json
{
  "account": { "...": "AccountView" },
  "temporaryPassword": "<server-generated, shown once>"
}
```

- The temporary password is shown once in this response only; only its salted slow hash is persisted; it is never returned by a later GET, logged, audited or placed in state. `mustChangePassword` is `true`.

`PUT /api/panel-accounts/{id}` — update display name, primary role, additional non-Owner roles and/or active flag (sensitive; blocked by `Q-AUTH-11`/`Q-AUTH-12`). Request (at least one mutable field plus `expectedVersion`):

```json
{
  "displayName": "<optional display name>",
  "primaryRole": "operator",
  "additionalRoles": ["accountant"],
  "active": true,
  "expectedVersion": 1
}
```

- Validation: `primaryRole` and every `additionalRoles` entry must be a valid role; no `owner` grant is accepted; `additionalRoles` must be unique, non-Owner and not the primary role; the Owner account remains Owner-only; no Telegram id/access-key fields. Version conflict → `409`. Success `200` `{ "account": AccountView }`. Deactivation/role changes revoke affected sessions immediately.
- Owner-specific credential/additional-role controls are absent from the S-16 Owner row (approved visual delta §6); `Q-AUTH-10` remains pending for Owner bootstrap/recovery.

`POST /api/panel-accounts/{id}/credential/reset` — issue/reset a one-time temporary password (sensitive; independent Manager approval direction, exact eligibility/factor **PENDING `Q-AUTH-11`/`Q-AUTH-13`**). Request `{ "expectedVersion": 1 }`. Success `200`:

```json
{
  "account": { "...": "AccountView" },
  "temporaryPassword": "<server-generated, shown once>"
}
```

- Sets `mustChangePassword: true`, invalidates the prior credential, revokes all sessions for that account immediately, and returns the temporary password once. Never logs/audits/lists the secret. Owner boundary is **PENDING `Q-AUTH-10`/`Q-AUTH-11`**; no Owner reset flow is defined here.

`POST /api/panel-accounts/{id}/disable` and `POST /api/panel-accounts/{id}/enable` — deactivate/reactivate an account (sensitive; blocked by `Q-AUTH-11`). Request `{ "expectedVersion": 1 }`; success `200` `{ "account": AccountView }`. Disable revokes all sessions immediately; reactivation does not bypass `mustChangePassword` or recreate a credential. No credential is returned by these routes.

No self-service forgot-password route, Owner recovery route, bootstrap route, default credential or legacy key route is defined by this contract. Existing legacy `/api/staff` key-issue/revoke routes remain unchanged until `AUTH-08` removal; new auth must never call or fall back to them.

### 4.5 Independent approval boundaries (draft; policy gates pending)

**Approved behaviour:** independent in-panel approval; no self-approval; no privilege elevation; Owner role never grantable; current role/scope/audit preserved; existing Telegram-based approval remains in force until a separately approved safe replacement (`APR-04`), and business Telegram is preserved. **Approver authority matrix (`Q-AUTH-11`), approval factor (`Q-AUTH-13`), approval expiry duration and S-18 visual (`Q-APR-V`) are pending.** No matrix, default expiry, password/WebAuthn factor or UI treatment is decided here.

#### 4.5.1 Existing challenge boundary preserved

The current panel middleware uses `WithPanelApproval` / `ISensitiveApproval` (`server/SensitiveApproval.cs`) with the `X-GoldSettle-Approval` header, exact operation intent bound to method/path/body digest/expected version, a single-use challenge, and an audit record. A sensitive mutation without an approval starts/returns a challenge; while the challenge is pending, the response is `403` `{ "approvalPending": true }`; retrying with a valid confirmed approval id executes the mutation once and consumes the challenge. A failed mutation never restores an approval. Existing Telegram behaviour and messages remain unchanged until safe replacement; no security weakening.

Draft channel-neutral challenge response when a sensitive operation needs approval (current Telegram adapter keeps its existing `command` field while active; in-panel approval does not require Telegram):

```json
{
  "error": "<message>",
  "approvalRequired": true,
  "approval": {
    "id": "<uuid>",
    "action": "<server operation label>",
    "expires": "2027-01-01T07:45:00Z",
    "command": "<legacy Telegram command, present only while that adapter is active>"
  }
}
```

`expires` is server-supplied; its duration is **not fixed by revision 4.13** and must not be treated as an approved expiry policy. The requester retries the original sensitive request with `X-GoldSettle-Approval: <approval id>`; the original method/path/body/version must be unchanged; the approval is consumed once on success.

#### 4.5.2 In-panel inbox / approve / reject draft endpoints (blocked by `Q-AUTH-11`/`Q-AUTH-13`/`Q-APR-V`)

These are **boundary drafts only**; no implementation is authorized until the pending questions are answered and `APR-01` is approved. Eligibility filtering is intentionally unspecified (**PENDING `Q-AUTH-11`**). No self-approval is allowed (approved). No password or WebAuthn/Passkey field is defined in this draft because the factor is **PENDING `Q-AUTH-13`**; the old S-18 Passkey visual is design history only.

`GET /api/approvals/inbox` — authenticated different active account; returns pending approval requests that the server determines are eligible for this session. The eligibility rule is **PENDING `Q-AUTH-11`**; do not implement a guessed matrix.

```json
{
  "items": [
    {
      "id": "<uuid>",
      "operation": "<server operation label>",
      "requestedBy": {
        "accountId": "<uuid>",
        "displayName": "<display name>",
        "role": "operator"
      },
      "requestedAt": "2027-01-01T07:35:00Z",
      "expiresAt": "2027-01-01T07:45:00Z",
      "status": "pending"
    }
  ]
}
```

- No Telegram command is required in the in-panel item. Expiry duration is not fixed here.
- The requester's own request is never approvable by the same account/session (approved no self-approval); no privilege-elevation path is allowed.

`POST /api/approvals/{id}/approve` — authenticated different active account with no self-approval; request body is exactly `{}` in this draft (the factor wiring is **PENDING `Q-AUTH-13`**; do not add a password/WebAuthn field or claim session-only sufficiency). Success `204`.

- Marks the exact-intent challenge confirmed for the requesting operation; it does **not** execute the protected mutation itself. The requester must retry the original request with `X-GoldSettle-Approval: <id>`; the server then re-checks the actor, role, credential version, version and exact intent and consumes the approval once. Audit records the approval decision and consumption without secrets.
- `403` when the caller is not eligible (matrix pending), is the requester, has a revoked/inactive session/account, or attempts privilege elevation; `404` for unknown id; `409` if the challenge is no longer pending. No fallback to Telegram or legacy key changes this boundary.

`POST /api/approvals/{id}/reject` — authenticated different active account; request body `{ "reason": "<optional string>" }` (reason optional; stored only in audit, no secrets). Success `204`. Rejecting invalidates the challenge; the requester's later retry fails closed (`403`) and requires a new operation/approval. Audit records the rejection without secrets.

`POST /api/approvals/{id}/cancel` — existing route (`server/Program.cs`); authenticated requester cancels its own pending approval; success `204`; challenge invalidated; audit recorded.

- Existing Telegram approval remains the active production channel until `APR-04` proves safe parity; no route in this draft allows bypassing independent approval by privilege, role union, legacy key or direct mutation.
- The S-18 re-scoped visual (waiting/inbox/approve/reject without Passkey/Telegram) is **PENDING `Q-APR-V`**; no UI approval is claimed.

## 5. Preservation boundaries (must remain true until explicitly replaced)

| Area | Current reference | Required preservation |
|---|---|---|
| Legacy panel auth | `PanelIdentity` / `AuthenticatePanel` in `server/Authorization.cs`, `server/StaffDirectory.cs`; 64-character `Bearer` key with SHA-256 lookup | Unchanged and fail-closed until `AUTH-08`; no new-auth fallback to it; no migration/revocation workflow invented |
| Business Telegram | `server/Telegram.cs`, receipt/notification/customer-group flows | Preserved; Telegram remains the business/group plane; new panel accounts have no Telegram numeric id dependency |
| Non-panel service auth | `CustomerAppIdentity` and `/api/customer-app` group (`server/Program.cs` line 279) | Preserved unchanged; not part of panel login/role/session/admin/approval scope |
| Current role/scope/audit | `PanelAccess`, `StaffAccount`, `IsOwner`/`IsCurrentActor` checks, `SensitiveApproval` audit | Existing role/scope gates and audit history preserved; no security weakening; new flows must not bypass current authorization restrictions |
| Existing approval | `WithPanelApproval`, `WithCustomerApproval`, `X-GoldSettle-Approval`, Telegram `/approve` | Preserved until approved parity (`APR-04`); no speculative approval policy or bypass |
| Legacy staff routes | `/api/staff` and access-key issue/revoke in `server/Program.cs` | Unchanged until safe replacement (`AUTH-06`/`AUTH-08`); not extended by new auth; never used as fallback |
| Mock/external safety | P01/Kimia, D10, real Telegram/Kimia outbound | No real provider, credential, network or customer message; AUTH-00 performs none |

## 6. S-17 / S-16 / S-18 delta checklist

### S-17 — login (approved visual deltas; implementation `AUTH-05`, blocked-prereq)

- [ ] First login screen shows **exactly five roles** (مالک، مدیر، اپراتور، حسابدار، پشتیبان) as a single-select; no extra roles.
- [ ] Role selection occurs on this first login screen only; **no second role picker**, no separate role-challenge endpoint, no role union.
- [ ] Username and password fields (including Owner username/password login); no password re-entry for approval.
- [ ] **No 64-character access-key field and no legacy-key fallback**; the old key hint/foot text is removed from the new login path.
- [ ] Server authorizes the selected role; unauthorized role -> generic `401` (no enumeration).
- [ ] One role per session; logout/re-login to switch.
- [ ] Forced password change on first login using the one-time temporary password; one-time display cleared from state/DOM.
- [ ] Logout action («خروج از حساب») for all roles; no token/password in DOM, `localStorage`, logs or audit.
- [ ] Owner bootstrap/recovery codes and Passkey helper text from old design history are **not** claimed; Owner bootstrap/recovery is `Q-AUTH-10` pending and approval factor is `Q-AUTH-13` pending.

### S-16 — panel users and access (approved visual deltas; implementation `AUTH-06`)

- [ ] Username accounts with display name, primary role, additional **non-Owner** roles, status and credential status; no Telegram ID columns, no access-key columns, no config-source rows.
- [ ] One-time temporary-password dialog shows the server-generated password **once** and clears it from state/DOM on close; copy/close behavior preserved.
- [ ] Issue/reset/disable credential controls for authorized rows; one-time secret never listed later.
- [ ] **Owner row lacks credential/additional-role controls** (approved visual delta); Owner bootstrap/recovery (`Q-AUTH-10`) and authority matrix (`Q-AUTH-11`) remain pending and are not invented.
- [ ] In-panel approval direction approved, but approver matrix (`Q-AUTH-11`) and factor (`Q-AUTH-13`) are pending; no speculative controls/labels for them.
- [ ] Existing real-E2E regressions `42-staff-users.cjs` and `46-staff-access-keys.cjs` will be updated/rewritten equivalent-or-stronger only in the later card; no weakening in AUTH-00 (no test change here).

### S-18 — independent approval visual (re-scope pending)

- [ ] **Marked PENDING `Q-APR-V`**: owner visual approval of the re-scoped in-panel approval UI (waiting/inbox/approve/reject without Passkey or Telegram) is not answered.
- [ ] Old S-18 Passkey/WebAuthn visual is design history only; no new Passkey visual or endpoint is claimed approved.
- [ ] No in-panel approval UI implementation is authorized until `Q-APR-V` and the `APR-*` dependencies clear.

### Script numeric ID collisions — flagged, not assigned

| ID | Observed in `tests/e2e-real/` | Disposition |
|---|---|---|
| `48` | `48-queue-warning.cjs` exists | Occupied — do not reuse |
| `49` | `49-creditor-copy-preview.cjs` and `49-host-admission-interop.cjs` both exist | Occupied twice — do not reuse; flag duplicate collision |
| `50` | No `50-*.cjs` observed at AUTH-00 inspection | **Not assigned or reserved** by AUTH-00/rev 4.13; later `AUTH-05`/`AUTH-06`/`AUTH-07` must re-validate occupied IDs at task start and record the selected free ID in their handoff |

No numeric script ID is assigned by AUTH-00. Earlier planner proposals using 48/49/50 are not adopted.

## 7. E2E scenario map and gates

Owner policy for this workstream is **E2E-only**: no unit-only acceptance and no focused/full backend suite as a substitute for acceptance; `G4` is `n/a` / **NOT RUN** for all AUTH/APR cards unless separately authorized. Real browser → compiled panel → real API → disposable PostgreSQL coverage applies wherever a screen or user journey changes; zero `/api/**` interception. Tests use synthetic data only; no real Telegram/Kimia provider and never the application DB.

| Card (later; status at rev 4.13) | Required E2E / evidence layer | Real browser→API→PG? | G4 | Script ID |
|---|---|---|---|---|
| `AUTH-00` (this card; ready) | Documentation-only structural/safety validation; no product/test/DB execution. G1/G2/G3/G4/G5 `n/a`; G6/G7 apply. | No | `n/a` NOT RUN | none |
| `AUTH-01` (ready; storage only) | Genuine executable disposable-PostgreSQL storage E2E (old v23 projection load, save/restart roundtrip, `LegacyStage`, invalid-data fail-closed, no plaintext); build; graphify fresh + `--check`; V02 record. No routes/UI. | No API/browser layer (DB E2E) | `n/a` NOT RUN | `tests/GoldSettle.Tests/PanelCredentialStoreTests.cs` (later card; disposable PG) |
| `AUTH-02` (blocked-owner: `Q-AUTH-12`) | Real HTTP API + disposable PG E2E: login/role-on-first-screen, session/restart/expiry/revocation, forced change, logout, negative/generic-401/no-fallback; build/graphify. | API + PG (no new screen yet) | `n/a` NOT RUN | `tests/GoldSettle.Tests/PanelAuthLoginTests.cs` (later card) |
| `AUTH-03` (blocked-owner: `Q-AUTH-10`) | Real HTTP API + disposable PG E2E for approved Owner provisioning/recovery only (no design invented); build/graphify. | API + PG | `n/a` NOT RUN | later card; owner design required |
| `AUTH-04` (blocked-owner: `Q-AUTH-11`/`13`) | Real HTTP API + disposable PG E2E: session role authorization, immediate revocation, forced-change gate, additional non-Owner roles admin with approved in-panel independent approval; build/graphify. | API + PG | `n/a` NOT RUN | later card |
| `AUTH-05` (blocked-prereq) | **Real browser→compiled panel→real API→disposable PG** S-17 login/role/forced-change/logout E2E (zero `/api/**` interception), five roles single-select, unauthorized role rejected, no key field/fallback, no secrets in DOM/storage/logs, dark/mobile/RTL/no console errors; additive harness/fixture/manifest; update `01-baseline-login-dashboard-report.cjs` / `30-login-access-states.cjs` without weakening. | **Yes** | `n/a` NOT RUN | Next validated free ID, **not 48/49/50** (recorded in handoff) |
| `AUTH-06` (blocked-prereq) | **Real browser→API→disposable PG** S-16 username accounts/credential status/additional roles/one-time temp-password dialog; Owner row lacks credential/additional-role controls; no Telegram-id/access-key/config-source controls; unauthorized 403; audit/DOM no secrets; rewrite `42-staff-users.cjs` and `46-staff-access-keys.cjs` equivalent-or-stronger. | **Yes** | `n/a` NOT RUN | Next validated free ID, **not 49** (recorded in handoff) |
| `AUTH-07` (blocked-prereq) | **Real browser→compiled panel→real API→disposable PG** positive/negative auth matrix (role non-elevation/no union/no self-approval/privilege elevation/Owner never grantable, immediate revocation, restart invalidation, no secret in DOM/logs/audit); zero `/api/**` interception; additive synthetic fixtures; targeted regressions. | **Yes** | `n/a` NOT RUN | Next validated free ID, **not 50** (recorded in handoff) |
| `AUTH-08` (blocked-prereq) | Remove legacy panel 64-char key auth only after safe replacement; prove `CustomerAppIdentity` / `/api/customer-app` and business Telegram unchanged; targeted real browser/L3-real regressions; no weakening. | **Yes** (targeted browser/L3-real regressions) | `n/a` NOT RUN | existing affected scripts updated additively; no new collision |
| `APR-01` (blocked-owner: `Q-AUTH-11`/`13`) | In-panel independent approval channel backend: real HTTP API + disposable PG E2E for exact-intent challenge, different-actor/no-self-approval, approve/reject/cancel, single-use consumption, audit; no matrix/factor/expiry invented. | API + PG | `n/a` NOT RUN | later card |
| `APR-02` (blocked-owner: `Q-AUTH-11`/`13`/`Q-APR-V`) | Owner/admin approval gate migration after owner approval; **real browser→API→PG** for approved S-18 re-scope UI (old Passkey visual design history). | **Yes**, after `Q-APR-V` | `n/a` NOT RUN | later card |
| `APR-03` (blocked-owner: `Q-AUTH-11`/`13`/`12`) | Operator/Accountant/Manager approval gate migration after answers; **real browser→API→PG** for approved journeys; preserve current role/scope/audit. | **Yes**, after owner answers | `n/a` NOT RUN | later card |
| `APR-04` (blocked-prereq) | Retire Telegram admin dependency only after approved parity; targeted real browser/L3-real regressions proving no administrative action requires Telegram while business Telegram and non-panel service auth remain preserved. | **Yes** (targeted regressions) | `n/a` NOT RUN | later card |

**AUTH-00 itself:** no test command is run (documentation-only); `G1`, `G2`, `G3`, `G4`, `G5` are `n/a` (no product build, API, browser, regression suite or graphify required); structural/safety review and handoff are recorded in `handoffs/AUTH-00.md`; `G7` publication is performed by the independent Opus steward, not by AUTH-00.

## 8. AUTH-00 acceptance checklist

- [x] New `docs/review/2027-01-01-auth-inpanel-approval-contract.md` exists and records approved decisions only (§1–§2).
- [x] Pending `Q-AUTH-10`, `Q-AUTH-11`, `Q-AUTH-12`, `Q-AUTH-13`, `Q-APR-V` are explicitly listed as unanswered with their blocking cards and prohibited assumptions (§3).
- [x] Draft HTTP/JSON boundary for login/role-on-first-screen, session, password change, logout, admin panel accounts and approval inbox/approve/reject/cancel is recorded separately from approved behaviour, with no speculative approval matrix, expiry duration, factor, group scope, bootstrap/recovery policy or legacy fallback (§4).
- [x] Preservation boundaries for business Telegram, `CustomerAppIdentity` / `/api/customer-app`, legacy auth until safe replacement, role/scope/audit and existing Telegram approval are recorded (§5).
- [x] S-17/S-16/S-18 delta checklist and script numeric-ID collision flags (48/49/50 not assigned) are recorded (§6).
- [x] E2E scenario map identifies real browser→API→PG coverage and `G4` `n/a` NOT RUN for each card (§7).
- [x] Documentation-only: no product/test/config/DB/network/live change; no secrets/private data.
