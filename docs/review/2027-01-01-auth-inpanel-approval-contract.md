# GoldSettle — AUTH / in-panel approval contract prep (AUTH-00, docs-only draft)

- **Task:** `AUTH-00` — AUTH + in-panel approval contract prep (docs only; updated by revision 4.14 with owner approval 2027-01-01 11:20 Tehran).
- **Revision:** tracker revision 4.13 (2027-01-01), approved in `docs/review/2027-01-01-rev4.13-auth-inpanel-approval-registration-plan.md`; owner approval 2027-01-01 11:20 Tehran (`Sentinel_809e23cdb6e481919d33371864e07f3b` selecting option 0, «تایید هر ۵ مورد», replying to `Sentinel_8829c6e208e881918bd966b8807af5f5`) recorded in `OWNER-DECISIONS.md` §AG and revision 4.14 plan; this contract document was updated docs-only by revision 4.14.
- **Base:** AUTH-00 publication on `origin/main` `f7b8b66c979f6f70c983831a5e822646e56c0ae4` (original AUTH-00 base `d33521f8b40ff8a9ffe1c9e280db423329c4a1f0`; `plan/rev4.13/AUTH-00` worktree). Documentation-only: no product, test, config, credential, database, network or live-service change; no implementation is authorized by this document.
- **Purpose:** freeze the approved decisions and draft HTTP/JSON boundaries for the future `AUTH-*` and `APR-*` cards. The five pending AUTH/APR questions were answered by the owner at 11:20 Tehran (recorded in §3 and `OWNER-DECISIONS.md` §AG); no material scope beyond those answers is invented.

## 1. Authority and scope

This document preserves and restates the owner-approved direction from `OWNER-DECISIONS.md` §AF and the revision 4.13 registration plan. The approved direction is:

1. **Panel-only management:** all administrative management and approvals are to be performable inside the panel. Independent **Manager** approval is in-panel; no Telegram requirement for the new approval channel; no self-approval; no privilege elevation; **Owner role is never grantable**.
2. **Independent panel accounts:** panel accounts are independent of Telegram numeric IDs. No Telegram numeric ID is required or stored for a panel account. Telegram remains a separate business/group plane (business receipts, notifications and customer-group messaging are preserved). Non-panel service authentication (`CustomerAppIdentity` / `/api/customer-app`) is preserved.
3. **Username/password, including Owner:** Owner logs in with username/password. The old 64-character panel access-key login is **not retained** for Owner or any panel account, and the new authentication path has **no legacy key fallback**. There is **no migration/revocation workflow** for existing panel users (none). Existing authentication remains safe and unchanged until a separately approved safe replacement (`AUTH-08`).
4. **One server-authorized role from the first screen:** one server-authorized role per session, no role union. The role is selected on the first login screen; no extra roles and no unnecessary second role-picker UI; logout/re-login is required to switch roles. All five roles (Owner, Manager, Operator, Accountant, Support) are shown as single-select on the first login screen; the server authorizes the selected role and rejects an unauthorized selection. The Owner account holds the Owner role only. Additional roles are non-Owner only.
5. **Session and credential behaviour:** a server-generated one-time temporary password is shown once and forces a password change on first login. Sessions are absolute 12-hour, non-sliding, in-memory sessions; no sliding refresh; immediate revocation; server restart invalidates sessions. In-product password reset requires independent Manager approval. No default credentials or secrets.
6. **Visual and scope history:** the existing S-17/S-16 visuals are approved with the deltas listed in §6. Owner approval 2027-01-01 11:20 Tehran also approves the in-panel waiting screen/request inbox/approve/reject in prior approved style (`Q-APR-V` answered); the old S-18 Passkey visual is design history only.
7. **Preservation:** business Telegram (receipts/notifications/customer-group messaging), non-panel service authentication (`CustomerAppIdentity` / `/api/customer-app`), existing authentication until safe replacement, existing role/scope checks, and audit history are preserved. No security weakening.
8. **No external admin:** there is no external administrator, external identity provider or separate external admin console in scope. Panel management is performed in-panel.
9. **Owner answers 2027-01-01 11:20 Tehran (exact approved scope; not arbitrary authority broadening):** (1) secure initial Owner provisioning at installation + one-time recovery codes; Manager cannot reset Owner; initial installation exception is not external daily management; (2) authorized independent Manager approval inside panel, retain existing scope/authority and no self-approval; (3) explicit customer/group scope per panel account independent of Telegram; (4) valid second actor session approval without Passkey this phase, preserve existing financial controls; (5) in-panel waiting screen/request inbox/approve/reject in prior approved style. These supersede `Q-AUTH-10`, `Q-AUTH-11`, `Q-AUTH-12`, `Q-AUTH-13` and `Q-APR-V` as stated.

### 1.1 Non-goals of AUTH-00

- No product source, tests, fixtures, configuration, credentials, schema/database, network, Telegram or Kimia operation is changed or performed.
- No login/session/admin/approval route is implemented by this card.
- Owner answers for `Q-AUTH-10..13`/`Q-APR-V` are recorded in §3; no password policy/lockout policy, no new expiry duration, no authority broadening beyond those answers, no legacy fallback and no material scope beyond the approved answers is decided here.
- `AUTH-01` is additive storage/validation only and its frozen scope is preserved (scope/approval fields are added only in a later appropriate card); `AUTH-02` and later cards remain blocked-prereq until their dependencies actually complete (see §3).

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
| A11 | S-17/S-16 approved visual deltas; in-panel waiting screen/request inbox/approve/reject approved in prior approved style (`Q-APR-V` answered 2027-01-01 11:20); old S-18 Passkey visual is design history | §AF; §AG; rev 4.14 plan; §6 below |
| A12 | Owner provisioning/recovery: secure initial Owner provisioning at installation + one-time recovery codes; Manager cannot reset Owner; initial installation exception is not external daily management | `OWNER-DECISIONS` §AG; rev 4.14 plan |
| A13 | Authorized independent Manager approval inside panel; retain existing scope/authority and no self-approval; no arbitrary authority broadening | §AG; rev 4.14 plan |
| A14 | Explicit customer/group scope per panel account independent of Telegram; scope fields added only in the later appropriate card (AUTH-01 frozen scope untouched) | §AG; rev 4.14 plan |
| A15 | Valid second actor session approval without Passkey this phase; preserve existing financial controls | §AG; rev 4.14 plan |
| A16 | In-panel waiting screen/request inbox/approve/reject in prior approved style | §AG; rev 4.14 plan |

## 3. Owner answers 2027-01-01 11:20 Tehran — resolved pending gates

Owner approval `Sentinel_809e23cdb6e481919d33371864e07f3b` (selected option 0, «تایید هر ۵ مورد», replying to `Sentinel_8829c6e208e881918bd966b8807af5f5`) answered `Q-AUTH-10`, `Q-AUTH-11`, `Q-AUTH-12`, `Q-AUTH-13` and `Q-APR-V` exactly as stated below; this is not arbitrary authority broadening. Tracker revision 4.14 removes these from `openOwnerGates`/`pendingOwnerQuestions`; no policy beyond the exact answers is invented.

| Gate | Exact owner-approved answer | Applies to | No material broadening |
|---|---|---|---|
| `Q-AUTH-10` | Secure initial Owner provisioning at installation + one-time recovery codes; Manager cannot reset Owner; initial installation exception is not external daily management | `AUTH-03` (Owner provisioning/recovery; depends AUTH-02), `AUTH-04` | No external daily management, no default credentials, no network/Telegram bootstrap, no extra recovery policy |
| `Q-AUTH-11` | Authorized independent Manager approval inside panel; retain existing scope/authority and no self-approval | `AUTH-04`, `APR-01`, `APR-02`, `APR-03` | No new authority matrix or privilege broadening; existing scope/authority retained |
| `Q-AUTH-12` | Explicit customer/group scope per panel account independent of Telegram | `AUTH-04`/`AUTH-06`/`AUTH-07`/`APR-03`; added only in later appropriate card, not AUTH-01 | No implicit all-groups scope, no optional Telegram link, no Telegram id requirement |
| `Q-AUTH-13` | Valid second actor session approval without Passkey this phase; preserve existing financial controls | `AUTH-04`, `APR-01`, `APR-02`, `APR-03` | No Passkey/WebAuthn in this phase; no weakening of existing financial controls |
| `Q-APR-V` | In-panel waiting screen/request inbox/approve/reject in prior approved style | `APR-02` UI | No new visual dialect; no Passkey/Telegram requirement for the in-panel approval UI |

Other pending gates retained by the tracker (`Q-15`, `Q-26`, `Q-KIM-1`, `Q-KIM-2`, `KG-12`, `KG-13`, `KG-15`) are outside AUTH-00 scope and are not addressed here.

## 4. Draft HTTP/JSON contract (proposed for future cards — NOT implemented)

> **Status of this section:** the wire shapes below are a **draft implementation boundary for future `AUTH-02` / `AUTH-04` / `APR-01` work**, written to keep future cards consistent with the approved decisions and the owner answers in §3. They are not implemented by this documentation update; no card becomes ready until its actual prerequisites complete. No shape adds authority or policy beyond the approved answers.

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
- Password strength/composition and lockout rules are **not fixed by revisions 4.13/4.14**; no speculative numeric policy is recorded here. No plaintext password is logged, audited or returned.
- Failure `401`/`403` uses the common error envelope; wrong current password does not reveal account state.

`POST /api/auth/logout` — authenticated; body `{}`; success `204`. Revokes the current session immediately. Logout/re-login is the approved way to switch role.

### 4.4 Admin account boundaries (draft; dependency- and gate-blocked)

**Approved behaviour:** panel-only management of independent panel accounts (no Telegram numeric ID, no access-key/config-source fields); username accounts; primary role plus additional non-Owner roles; Owner role never grantable; Owner account has Owner only; one-time temporary password shown once; in-product reset with independent Manager approval; immediate revocation; only credential hashes persisted. **Owner answers (`Q-AUTH-11`, `Q-AUTH-12`, `Q-AUTH-13`) are recorded in §3: authorized independent Manager approval inside panel, retain existing scope/authority and no self-approval; explicit customer/group scope per panel account independent of Telegram; valid second actor session approval without Passkey this phase, preserving existing financial controls. These endpoints remain unimplemented and blocked-prereq on `AUTH-04`/`APR-01`; no scope/approval fields are added to frozen `AUTH-01`.** Every mutation below is a sensitive operation subject to independent approval (§4.5).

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

`GET /api/panel-accounts` — authenticated read; `200` `{ "items": [ AccountView, ... ] }`. No secret or legacy credential state is listed. Owner answer `Q-AUTH-12`: explicit customer/group scope per panel account independent of Telegram; scope controls/fields belong only to the later appropriate card (`AUTH-04`/`AUTH-06`/`APR-03`), not frozen `AUTH-01`; no implicit all-groups scope or Telegram link is invented.

`POST /api/panel-accounts` — create account (sensitive; independent Manager approval inside panel per owner answer `Q-AUTH-11`, retaining existing scope/authority and no self-approval; implementation blocked-prereq on AUTH-04/APR-01). Request:

```json
{
  "username": "operator.demo",
  "displayName": "<display name>",
  "primaryRole": "operator"
}
```

- `primaryRole` must not be `owner` (Owner role is never grantable by this route); Owner accounts are not created through this admin route (secure initial Owner provisioning at installation + one-time recovery codes is the approved `Q-AUTH-10` scope of `AUTH-03`; Manager cannot reset Owner; initial installation exception is not external daily management). `username` is normalized/unique. No `telegramUserId`/Telegram id field is accepted.
- Success `201`:

```json
{
  "account": { "...": "AccountView" },
  "temporaryPassword": "<server-generated, shown once>"
}
```

- The temporary password is shown once in this response only; only its salted slow hash is persisted; it is never returned by a later GET, logged, audited or placed in state. `mustChangePassword` is `true`.

`PUT /api/panel-accounts/{id}` — update display name, primary role, additional non-Owner roles, explicit customer/group scope and/or active flag (sensitive; independent Manager approval inside panel, retain existing scope/authority, no self-approval; scope fields added only in this later appropriate card, never in frozen AUTH-01; implementation blocked-prereq on AUTH-04/APR-01). Request (at least one mutable field plus `expectedVersion`):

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
- Owner-specific credential/additional-role controls are absent from the S-16 Owner row (approved visual delta §6); Owner provisioning/recovery is the approved `Q-AUTH-10` scope: secure initial Owner provisioning at installation + one-time recovery codes; Manager cannot reset Owner; initial installation exception is not external daily management.

`POST /api/panel-accounts/{id}/credential/reset` — issue/reset a one-time temporary password (sensitive; owner answers: authorized independent Manager approval inside panel, retain existing scope/authority and no self-approval; valid second actor session approval without Passkey this phase, preserving existing financial controls; implementation blocked-prereq). Request `{ "expectedVersion": 1 }`. Success `200`:

```json
{
  "account": { "...": "AccountView" },
  "temporaryPassword": "<server-generated, shown once>"
}
```

- Sets `mustChangePassword: true`, invalidates the prior credential, revokes all sessions for that account immediately, and returns the temporary password once. Never logs/audits/lists the secret. Owner boundary is the approved `Q-AUTH-10` scope: Owner provisioning/recovery is initial installation + one-time recovery codes and Manager cannot reset Owner; this card has no Owner reset flow.

`POST /api/panel-accounts/{id}/disable` and `POST /api/panel-accounts/{id}/enable` — deactivate/reactivate an account (sensitive; authorized independent Manager approval inside panel with existing scope/authority and no self-approval; implementation blocked-prereq). Request `{ "expectedVersion": 1 }`; success `200` `{ "account": AccountView }`. Disable revokes all sessions immediately; reactivation does not bypass `mustChangePassword` or recreate a credential. No credential is returned by these routes.

No self-service forgot-password route, Owner recovery route, bootstrap route, default credential or legacy key route is defined by this contract. Existing legacy `/api/staff` key-issue/revoke routes remain unchanged until `AUTH-08` removal; new auth must never call or fall back to them.

### 4.5 Independent approval boundaries (draft; owner answers recorded)

**Approved behaviour:** independent in-panel approval; authorized independent Manager approval inside panel; retain existing scope/authority; no self-approval; no privilege elevation; Owner role never grantable; current role/scope/audit preserved; valid second actor session approval without Passkey this phase; preserve existing financial controls; existing Telegram-based approval remains in force until a separately approved safe replacement (`APR-04`), and business Telegram is preserved. `Q-APR-V` is answered by the owner: in-panel waiting screen/request inbox/approve/reject in prior approved style. No new expiry duration or authority expansion is invented.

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

`expires` is server-supplied; existing challenge expiry/controls are preserved and no new expiry duration is fixed by revisions 4.13/4.14. The requester retries the original sensitive request with `X-GoldSettle-Approval: <approval id>`; the original method/path/body/version must be unchanged; the approval is consumed once on success.

#### 4.5.2 In-panel inbox / approve / reject draft endpoints (owner answers recorded; implementation blocked-prereq on APR-01/APR-02)

These are **boundary drafts only**; owner answers are recorded in §3 and implementation remains blocked-prereq on the relevant cards (`APR-01`/`APR-02`). Eligibility retains existing scope/authority and authorized independent Manager approval; no self-approval is allowed. The approved factor is a valid second actor session approval without Passkey this phase, preserving existing financial controls; no password or WebAuthn/Passkey field is defined. `Q-APR-V` is answered: in-panel waiting screen/request inbox/approve/reject in prior approved style; old S-18 Passkey visual is design history only.

`GET /api/approvals/inbox` — authenticated different active account; returns pending approval requests that the server determines are eligible for this session under the owner answer: authorized independent Manager approval inside panel, retaining existing scope/authority; no self-approval; no guessed new matrix.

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

- No Telegram command is required in the in-panel item. Existing challenge expiry/controls are preserved; no new expiry duration is fixed here.
- The requester's own request is never approvable by the same account/session (approved no self-approval); no privilege-elevation path is allowed.

`POST /api/approvals/{id}/approve` — authenticated different active account with no self-approval; approved factor is a valid second actor session approval without Passkey this phase, preserving existing financial controls; request body is exactly `{}` in this draft (do not add a password/WebAuthn field). Success `204`.

- Marks the exact-intent challenge confirmed for the requesting operation; it does **not** execute the protected mutation itself. The requester must retry the original request with `X-GoldSettle-Approval: <id>`; the server then re-checks the actor, role, credential version, version and exact intent and consumes the approval once. Audit records the approval decision and consumption without secrets.
- `403` when the caller is not eligible under existing scope/authority or approved independent Manager approval, is the requester, has a revoked/inactive session/account, or attempts privilege elevation; `404` for unknown id; `409` if the challenge is no longer pending. No fallback to Telegram or legacy key changes this boundary.

`POST /api/approvals/{id}/reject` — authenticated different active account; request body `{ "reason": "<optional string>" }` (reason optional; stored only in audit, no secrets). Success `204`. Rejecting invalidates the challenge; the requester's later retry fails closed (`403`) and requires a new operation/approval. Audit records the rejection without secrets.

`POST /api/approvals/{id}/cancel` — existing route (`server/Program.cs`); authenticated requester cancels its own pending approval; success `204`; challenge invalidated; audit recorded.

- Existing Telegram approval remains the active production channel until `APR-04` proves safe parity; no route in this draft allows bypassing independent approval by privilege, role union, legacy key or direct mutation.
- The S-18 re-scoped visual (in-panel waiting screen/request inbox/approve/reject in prior approved style) is approved by the owner (`Q-APR-V` answered); UI implementation remains blocked-prereq on `APR-02`.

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
- [ ] Owner initial provisioning/recovery (secure initial Owner provisioning at installation + one-time recovery codes; Manager cannot reset Owner; initial installation exception not external daily management) follows approved `Q-AUTH-10`; no Passkey helper text is claimed because `Q-AUTH-13` approved valid second actor session approval without Passkey this phase.

### S-16 — panel users and access (approved visual deltas; implementation `AUTH-06`)

- [ ] Username accounts with display name, primary role, additional **non-Owner** roles, status and credential status; no Telegram ID columns, no access-key columns, no config-source rows.
- [ ] One-time temporary-password dialog shows the server-generated password **once** and clears it from state/DOM on close; copy/close behavior preserved.
- [ ] Issue/reset/disable credential controls for authorized rows; one-time secret never listed later.
- [ ] **Owner row lacks credential/additional-role controls** (approved visual delta); Owner provisioning/recovery is approved `Q-AUTH-10` scope (initial installation + one-time recovery codes; Manager cannot reset Owner) and independent Manager approval inside panel retains existing scope/authority (`Q-AUTH-11`); no authority broadening.
- [ ] In-panel approval direction approved; authorized independent Manager approval inside panel, retain existing scope/authority and no self-approval; valid second actor session approval without Passkey this phase, preserve existing financial controls (`Q-AUTH-11`/`Q-AUTH-13`). Explicit customer/group scope per panel account is included in S-16 scope (`Q-AUTH-12`).
- [ ] Existing real-E2E regressions `42-staff-users.cjs` and `46-staff-access-keys.cjs` will be updated/rewritten equivalent-or-stronger only in the later card; no weakening in AUTH-00 (no test change here).

### S-18 — independent approval visual (owner-approved prior style)

- [x] **Owner approved (`Q-APR-V` answered 2027-01-01 11:20)**: in-panel waiting screen/request inbox/approve/reject in prior approved style.
- [ ] Old S-18 Passkey/WebAuthn visual is design history only; no Passkey visual or endpoint is approved this phase.
- [ ] In-panel approval UI implementation remains blocked-prereq on `APR-02`; no false DONE.

### Script numeric ID collisions — flagged, not assigned

| ID | Observed in `tests/e2e-real/` | Disposition |
|---|---|---|
| `48` | `48-queue-warning.cjs` exists | Occupied — do not reuse |
| `49` | `49-creditor-copy-preview.cjs` and `49-host-admission-interop.cjs` both exist | Occupied twice — do not reuse; flag duplicate collision |
| `50` | No `50-*.cjs` observed at AUTH-00 inspection | **Not assigned or reserved** by AUTH-00/rev 4.13; later `AUTH-05`/`AUTH-06`/`AUTH-07` must re-validate occupied IDs at task start and record the selected free ID in their handoff |

No numeric script ID is assigned by AUTH-00. Earlier planner proposals using 48/49/50 are not adopted.

## 7. E2E scenario map and gates

Owner policy for this workstream is **E2E-only**: no unit-only acceptance and no focused/full backend suite as a substitute for acceptance; `G4` is `n/a` / **NOT RUN** for all AUTH/APR cards unless separately authorized. Real browser → compiled panel → real API → disposable PostgreSQL coverage applies wherever a screen or user journey changes; zero `/api/**` interception. Tests use synthetic data only; no real Telegram/Kimia provider and never the application DB.

| Card (status at rev 4.14) | Required E2E / evidence layer | Real browser→API→PG? | G4 | Script ID |
|---|---|---|---|---|
| `AUTH-00` (done, docs-only) | Documentation-only structural/safety validation; no product/test/DB execution. G1/G2/G3/G4/G5 `n/a`; G6/G7 apply. | No | `n/a` NOT RUN | none |
| `AUTH-01` (ready; storage only) | Genuine executable disposable-PostgreSQL storage E2E (old v23 projection load, save/restart roundtrip, `LegacyStage`, invalid-data fail-closed, no plaintext); build; graphify fresh + `--check`; V02 record. No routes/UI. | No API/browser layer (DB E2E) | `n/a` NOT RUN | `tests/GoldSettle.Tests/PanelCredentialStoreTests.cs` (later card; disposable PG) |
| `AUTH-02` (blocked-prereq: AUTH-01) | Real HTTP API + disposable PG E2E: login/role-on-first-screen, session/restart/expiry/revocation, forced change, logout, negative/generic-401/no-fallback; build/graphify. | API + PG (no new screen yet) | `n/a` NOT RUN | `tests/GoldSettle.Tests/PanelAuthLoginTests.cs` (later card) |
| `AUTH-03` (blocked-prereq: AUTH-02; owner Q-AUTH-10 answered) | Real HTTP API + disposable PG E2E for approved Owner initial provisioning at installation + one-time recovery codes, Manager cannot reset Owner, initial installation exception not external daily management; build/graphify. | API + PG | `n/a` NOT RUN | approved Q-AUTH-10 scope; owned `server/PanelAuth.cs`, `server/Program.cs`, `tests/GoldSettle.Tests/PanelOwnerRecoveryTests.cs` (later card) |
| `AUTH-04` (blocked-prereq: AUTH-02/AUTH-03/APR-01; owner answers recorded) | Real HTTP API + disposable PG E2E: session role authorization, immediate revocation, forced-change gate, additional non-Owner roles admin, explicit customer/group scope per panel account independent of Telegram, authorized independent Manager approval inside panel retaining existing scope/authority/no self-approval, valid second actor session approval without Passkey this phase preserving existing financial controls; build/graphify. | API + PG | `n/a` NOT RUN | later card |
| `AUTH-05` (blocked-prereq) | **Real browser→compiled panel→real API→disposable PG** S-17 login/role/forced-change/logout E2E (zero `/api/**` interception), five roles single-select, unauthorized role rejected, no key field/fallback, no secrets in DOM/storage/logs, dark/mobile/RTL/no console errors; additive harness/fixture/manifest; update `01-baseline-login-dashboard-report.cjs` / `30-login-access-states.cjs` without weakening. | **Yes** | `n/a` NOT RUN | Next validated free ID, **not 48/49/50** (recorded in handoff) |
| `AUTH-06` (blocked-prereq) | **Real browser→API→disposable PG** S-16 username accounts/credential status/additional roles/explicit customer-group scope independent of Telegram/one-time temp-password dialog; Owner row lacks credential/additional-role controls; no Telegram-id/access-key/config-source controls; unauthorized 403; audit/DOM no secrets; rewrite `42-staff-users.cjs` and `46-staff-access-keys.cjs` equivalent-or-stronger. | **Yes** | `n/a` NOT RUN | Next validated free ID, **not 49** (recorded in handoff) |
| `AUTH-07` (blocked-prereq) | **Real browser→compiled panel→real API→disposable PG** positive/negative auth matrix (role non-elevation/no union/no self-approval/privilege elevation/Owner never grantable, immediate revocation, restart invalidation, no secret in DOM/logs/audit); zero `/api/**` interception; additive synthetic fixtures; targeted regressions. | **Yes** | `n/a` NOT RUN | Next validated free ID, **not 50** (recorded in handoff) |
| `AUTH-08` (blocked-prereq) | Remove legacy panel 64-char key auth only after safe replacement; prove `CustomerAppIdentity` / `/api/customer-app` and business Telegram unchanged; targeted real browser/L3-real regressions; no weakening. | **Yes** (targeted browser/L3-real regressions) | `n/a` NOT RUN | existing affected scripts updated additively; no new collision |
| `APR-01` (blocked-prereq: AUTH-02; owner answers recorded) | In-panel independent approval channel backend: real HTTP API + disposable PG E2E for exact-intent challenge, different-actor/no-self-approval, approve/reject/cancel, single-use consumption, audit; no matrix/factor/expiry invented. | API + PG | `n/a` NOT RUN | later card |
| `APR-02` (blocked-prereq: APR-01; owner answers + Q-APR-V recorded) | Owner/admin approval gate migration; **real browser→API→PG** for approved in-panel waiting screen/request inbox/approve/reject in prior approved style, valid second actor session approval without Passkey, preserve financial controls (old Passkey visual design history). | **Yes** | `n/a` NOT RUN | later card |
| `APR-03` (blocked-prereq: APR-01; owner answers recorded) | Operator/Accountant/Manager approval gate migration; **real browser→API→PG** for approved journeys with explicit customer/group scope per panel account independent of Telegram, second actor session approval without Passkey, existing scope/authority/financial controls/audit preserved. | **Yes** | `n/a` NOT RUN | later card |
| `APR-04` (blocked-prereq) | Retire Telegram admin dependency only after approved parity; targeted real browser/L3-real regressions proving no administrative action requires Telegram while business Telegram and non-panel service auth remain preserved. | **Yes** (targeted regressions) | `n/a` NOT RUN | later card |

**AUTH-00 itself:** no test command is run (documentation-only); `G1`, `G2`, `G3`, `G4`, `G5` are `n/a` (no product build, API, browser, regression suite or graphify required); structural/safety review and handoff are recorded in `handoffs/AUTH-00.md`; `G7` publication is performed by the independent Opus steward, not by AUTH-00.

## 8. AUTH-00 acceptance checklist

- [x] New `docs/review/2027-01-01-auth-inpanel-approval-contract.md` exists and records approved decisions only (§1–§2).
- [x] At AUTH-00 publication (rev4.13), pending `Q-AUTH-10`, `Q-AUTH-11`, `Q-AUTH-12`, `Q-AUTH-13`, `Q-APR-V` were explicitly listed as unanswered with their blocking cards and prohibited assumptions; they are now answered by the owner 2027-01-01 11:20 Tehran and recorded in §3 (rev4.14).
- [x] Draft HTTP/JSON boundary for login/role-on-first-screen, session, password change, logout, admin panel accounts and approval inbox/approve/reject/cancel is recorded separately from approved behaviour, with no speculative approval matrix, expiry duration, factor, group scope, bootstrap/recovery policy or legacy fallback (§4).
- [x] Preservation boundaries for business Telegram, `CustomerAppIdentity` / `/api/customer-app`, legacy auth until safe replacement, role/scope/audit and existing Telegram approval are recorded (§5).
- [x] S-17/S-16/S-18 delta checklist and script numeric-ID collision flags (48/49/50 not assigned) are recorded (§6).
- [x] E2E scenario map identifies real browser→API→PG coverage and `G4` `n/a` NOT RUN for each card (§7).
- [x] Documentation-only: no product/test/config/DB/network/live change; no secrets/private data.
