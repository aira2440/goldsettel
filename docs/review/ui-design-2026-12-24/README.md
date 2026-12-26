# GoldSettle — Q-17 UI/UX Design Pack (2026-12-24)

Review-only design deliverables for every screen / component / journey that requires owner UI/UX approval under **Q-17**. Nothing in this folder is product code; no application source or test was modified.

## Open locally

| File | Purpose |
|---|---|
| `index.html` | Cover: screen → task → spec mapping and the owner review checklist |
| `prototype.html` | Clickable high-fidelity prototype (synthetic data, real shell, role/theme/state selector) |
| `boards.html` | Four-up design board per screen: desktop 1440×900 light/dark + mobile 390×844 light/dark |
| `design-system.html` | Shared tokens/components + Q-17 rules (live samples) |

Font: `prototype.css` references `../mockup/src/fonts/vazirmatn-var.woff2` (bundled Vazirmatn from the approved Mockup B reference). Keep this folder next to `docs/review/mockup/`.

## URL parameters (prototype.html)

`?screen=<id>&role=owner|operator|accountant|manager&theme=light|dark&variant=default|form|loading|empty|error|validation|success|confirm|permission|pending&embed=1`

Screens: `trades`, `credit`, `netting`, `shares`, `allocation`, `carryover`, `reallocation`, `collection`, `surplus`, `masking`, `authority`, `members`, `members-customer`.

## Rules of this pack

- Built strictly on the approved Mockup B design system (Royal Navy & Gold, Vazirmatn, Persian RTL, grouped rail, sticky topbar, ribbon, mobile drawer, light/dark tokens verbatim from `docs/review/mockup-b/tokens.css`).
- All data is synthetic. No secrets, real customer data, production writes, receipts or external network calls.
- **Revision 3.9 (2026-12-25):** owner decisions Q-03, Q-07, Q-08, Q-09, Q-10, Q-11, Q-12, Q-14, Q-22, Q-24, Q-25 applied; no open owner gates remain on active screens (only Q-15/Q-26 remain for external `D10`). The earlier pending-gate placeholders were replaced by the approved policy texts in `prototype.js` and `index.html`: `S-03` Kimia-authoritative balance/unknown never 0 or unlimited; `S-04` payment-slip reference as agreement evidence; `S-05` closest-amount allocation; `S-06` three approved criteria/no score/no new limits; `S-07` original overdue/due/history preserved; `S-09` non-collection report/reconciliation; `S-10` Accountant-approved creditor balance; `S-11` fixed six-field creditor copy preview; `S-12` queue inactivity warning settings/audit.
- **Q-17 approved 2026-12-24 for S-01–S-13** (owner: «I have already approved all 13 Q-17 UI/UX designs (S-01–S-13).»; see `../2026-12-23-ui-specs.md` §18). **Q-05 approved 2026-12-24:** approved trades are final and immutable; no post-approval amendment or cancellation; screen `S-13`/card `D01DU` are **retired/deferred** and removed from the active prototype/boards (design history retained in `ui-specs.md` §15). **Q-08 approved 2026-12-25:** reallocation is out of scope; screen `S-08`/card `D04U` are **retired/deferred** and must not be implemented. **Q-14 approved 2026-12-25:** `S-12` is re-scoped to queue inactivity warning only; no authority ceilings/value-based second approval. `S-02` (`D01U`) shows the final/immutable notice with no edit/amend/cancel/delete controls.

## Companion documents

- `../2026-12-23-ui-specs.md` — authoritative per-screen specification (the file referenced by Q-17 in the decision list).
- `../2026-12-24-q17-ui-implementation-plan.md` — Sonnet-ready implementation plan, task cards, E2E scenarios, commands, rollback, DoD and kickoff prompts.
- `../2026-12-24-q17-ui-design-session-handoff.md` — session record, files changed, verification, next step (owner approval).

- **Revision 4.0 (2026-12-26, design proposals pending owner approval):** new screens `group-access` (S-14/C11U3), `member-access` (S-15/C11U4), `staff` (S-16/C11U2), `login` (S-17/C11U1) and the in-panel approval modal (S-18/C11U5) added to `prototype.js`/`boards.html`; see `../2026-12-26-group-staff-access-replan.md` §8. These are **not approved** and not product code. Existing S-01…S-13 screens unchanged.

- **Revision 4.1 (2026-12-26, owner reconciliation — screens S-14…S-18 still pending visual approval):** Q-27/Q-31/Q-32/Q-33 approved; Q-28/Q-30 conditionally approved (Q-34 recovery/legacy-key condition, Q-36 multi-group migration card C11M); Q-29 password re-entry **rejected** — the approval modal in `prototype.js` is now channel-agnostic and shows the existing Telegram flow until the owner selects a Q-35 alternative (different-actor inbox / WebAuthn / TOTP); S-16 adds legacy access keys and Owner recovery-code status; S-17 adds Owner recovery and one-time recovery codes; S-14 shows multiple groups per customer. Review-only prototype; not approved, not product code.

- **Revision 4.2 (2026-12-26, revised design proposals — S-14…S-18 APPROVED by the owner 2026-12-26: «new prototypes are approved»; OWNER-DECISIONS §N; ui-specs §18):** **Q-34 approved** (Owner recovery codes + fail-closed legacy access key policy); **Q-35 approved Options B — WebAuthn/Passkey**: the approval modal in `prototype.js` is now the approved WebAuthn/Passkey dialog (button «تأیید با کلید امنیتی یا اثر انگشت دستگاه», passkey enrollment prompt, different-actor requester-waiting state and eligible-approver «صف تأیید» with their own passkey + «رد کردن», Telegram only as an optional collapsed compatibility alternative when the server returns `approval.command`, **no password field**; Q-29 password re-entry remains rejected). **Q-36 approved as revised:** each customer has only **one active connected Telegram group**; PostgreSQL `IX_Channels_CustomerId` UNIQUE is preserved; S-14 shows one connected row per customer, disables already-connected customers in the bind select, adds the conflict panel «تعارض اتصال گروه» with explicit resolution «رفع تعارض با تأیید مستقل» and archive wording on disconnect (no silent deletion); S-16 adds passkey status/enrollment column and approved WebAuthn wording; S-15/S-17 wording updated. `D05A1` is done and `D05A2` is next eligible; Phase 1B starts only after owner approval of revision 4.2 (C11A first) and each screen's visual approval. Review-only prototype; not approved, not product code.

- **Owner visual approval (2026-12-26):** the revised revision 4.2 prototypes `S-14` (C11U3), `S-15` (C11U4), `S-16` (C11U2), `S-17` (C11U1), `S-18` (C11U5) were approved by the owner: «new prototypes are approved». Design-only visual approval (no app/test code); UI cards C11U1/C11U5/C11U2/C11U3/C11U4 are now `blocked-prereq` on backend dependencies; revision 4.2 approval itself remains pending. Review-only prototype; not product code.

- **Revision 4.3 (2026-12-26, review-only — not product code):** owner decision (`OWNER-DECISIONS.md` §O; `../2026-12-23-decision-list.md` rev 4.3): the new authentication model, username/password login, Owner recovery redesign and WebAuthn/Passkey implementation are **PENDING/DEFERRED** for a future authentication workstream (not done, not cancelled); existing login (static access key), authorization and Telegram-based independent approval are preserved. `S-14` and `S-15` remain visually approved (2026-12-26; layout unchanged) and are active with rev 4.3 wording = existing Telegram-based independent approval and existing config staff only (`S-15` create-panel-account action deferred, AUTH-DEP-1). `S-16`, `S-17`, `S-18` (`prototype.html?screen=staff|login` and the WebAuthn approval modal) are **PENDING/DEFERRED** design history — do not implement; `C11B`/`C11U2` stay active requirements but flagged AUTH-DEP-1 for owner review. Future Product Analytics workstream (`PA1` Funnel / `PA2` Path / `PA3` Session Replay) is PENDING/DEFERRED with scope/privacy requirements in the plan/tracker. **`index.html` now has a dedicated Development Plan Review section (`#development-plan-review`)** showing the revised plan version, objectives, active tasks with execution order/dependencies, deferred workstreams and remaining approval status; plan approval is separate from visual approval and nothing in the prototype records an owner decision.
