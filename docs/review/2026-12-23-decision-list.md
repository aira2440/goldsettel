# GoldSettle — Owner Decision List (Revision 3.4, 2026-12-24 Q-02 remediation approval + Q-03/OI-14 source + Q-04/OI-25 rounding + UI audit)

This revision applies the owner clarification pass **B-01…B-19** (recorded in `docs/review/discovery-v0.9/OWNER-DECISIONS.md` §D) against `Settlement_Discovery_v0.9_FA.docx`. It replaces the earlier Revision 3 list: answered questions are removed, and the remaining questions are narrowed to the specific unresolved detail.

**Revision 3.4 (2026-12-24, docs only):** owner **Q-02 approved** verbatim in `OWNER-DECISIONS.md` §E: remediation batches B and C (`F01`–`F05`: F-03 GET/RecoveryHeld, F-04 contiguous IDs, F-05 Telegram throttle, F-06 constant-time owner code, F-07 injected clock), preserving all business rules and security controls; F-08 stays deferred/backlog and real Kimia integration remains P01 pending. `F01`–`F05` set `ready` (dependency `T00` done); Q-02 removed from §4 and recorded in §2/§5. No other decision/card changed.

**Revision 3.3 (2026-12-24, docs only):** two owner decisions recorded verbatim in `OWNER-DECISIONS.md` §E: (1) **Q-03/OI-14** — Kimia is the authoritative source of customer balances when Kimia, Ganjineh and the settlement system disagree; the reconciliation owner and exact as-of rule remain explicitly open (no policy invented). (2) **Q-04/OI-25** — decimal **Half-up** rounding to two decimal places for all gold-weight calculations regardless of buy/sell direction (10.124 → 10.12 g; 10.125 → 10.13 g; 10.126 → 10.13 g), preserving full calculation precision until the final rounding step; supersedes the earlier customer-favoring wording; `D01B` acceptance criteria updated and `D01B` ready. Also adds the 2026-12-24 Mockup-B implementation audit corrective cards `UXC1`–`UXC5` (`docs/review/2026-12-24-mockup-b-implementation-audit.md`, `docs/review/2026-12-24-mockup-b-ui-corrective-plan.md`) — no policy/screen change; approved design baseline only. **Addendum 2026-12-24:** owner login-screen visual-quality instruction recorded in `OWNER-DECISIONS.md` §E — `UXC1` revised to implement the full login composition vs approved Mockup B, adapt demo-only content to production-safe content without fake role selection or auth change, and require side-by-side desktop/mobile light/dark screenshots + **explicit owner visual acceptance before done** (audit gap `G-13`); no approved decision changed.

**Revision 3.2 planning correction (2026-12-23, docs only):** no owner decision changed. `C10A`, `C10B`, `C10U` now implement the already-approved 2026-12-21 C-10/OI-11 member-discovery baseline (leave flag + operator notification, no auto-revoke, bot admin not required, Operator/Accountant-only assignable roles). Q-15 remains open only for the additional permissions/member-management details and does not block those cards; Q-17 applies to `C10U` as to every `*U` card. `E01` (real browser→API→PostgreSQL harness) is ordered before `U01`–`U03` and is a prerequisite of every `*U` card and `E02`–`E06`; no fixture-intercepted test may count as `G3`.

Rules: write the answer in `docs/review/discovery-v0.9/OWNER-DECISIONS.md` (or append to the decision sheet) with date and initials; do not implement a blocked card until then. Recommendations are **proposals**, not policy.

- **Section 1** = rules documented in the discovery document (source text, not an owner approval unless recorded in §2).
- **Section 2** = approved owner decisions already recorded (do not re-ask).
- **Section 3** = proposals (explicitly NOT approved; do not implement).
- **Section 4** = genuinely unresolved owner decisions that gate cards on the critical path.
- **Section 5** = answered questions removed from this list.
- **Section 6** = deferred decisions (out of the critical path; do not block unrelated work).

## 1. Documented rules in `Settlement_Discovery_v0.9_FA.docx`

| Ref | Documented rule | Source |
|---|---|---|
| B-01 | Kimia (proposal) is the reference for document numbers and balances. | p.22 |
| B-03 | External trade registration by explicit statement; staff approval by a different staff member; Ganjineh trade enters with primary ID; re-announcement must not create a new obligation; two similar announcements without proof of identity go to human review; moznea example: amount/moznea ratio × coefficient **4.331802** → 750 gold weight; full precision, two decimals (example 866.36 g); draft may be edited or rejected before approval. | p.9 |
| B-05 | Allocation engine is shared across channels; manager selects criteria; re-run on free balances only, preserving earlier instructions; preview and manual disposition; two capacities (debtor free balance, destination account capacity) never double-counted. | pp.11–12 |
| B-06 | Unpaid remainder after the deadline; handoff to another debtor only after an authorized decision; late receipt after closed/replaced instruction must not auto-post to normal balance; over-collection is an independent exception. | p.14 |
| B-07 | OCR readability, acceptance/posting and bank collection are independent; collection confirmation does not change the balance again. | pp.15–16 |
| B-08 | Accepted partial receipt reduces the actual amount; overpayment stops the whole case until an authorized decision; surplus is not automatically netted against another shortage; surplus record contains evidence/reason/responsible/result/final document. | p.17 |
| B-09 | Each receipt is sent separately; debtor identity, group name, phone and internal chat must not be disclosed to the creditor; original evidence is preserved. | p.18 |
| B-10 | Introduced account amount is outside netting; manual netting of the free portion requires both parties' agreement and an authorized decision; Ganjineh credit rules remain independent. | p.10, p.24 |
| B-11 | Shared review queue; no fixed assignment; review lock, return, authorized release, long-stop warning, audit of before/after values. | pp.6–7, p.20 |
| B-12 | If no amount is declared on account introduction, all open obligations are the base in the document, but the relevant obligations and due dates are unresolved. | p.10 |
| B-13 | Existing six Ganjineh users are the staff users; identity and user management come from Ganjineh; working calendar comes from Ganjineh (target architecture). | pp.6, 23 |
| B-14 | Proposed migration scope: base data, groups, credit, current balances and open obligations; historical records if needed; owner decision open. | p.28 |
| B-15 | Only authorized users access customer data; financial/audit events record actor/time/before-after/evidence; normal staff cannot permanently delete records; retention, export and external AI use require owner approval. | p.26 |
| B-16 | Credit dossier shows ceiling, consumption, remaining, history, creditworthiness and risk; score is proposed as optional. | p.19, p.21 |
| B-17 | WhatsApp is removed; it must not be listed even as a planned future capability. | p.27 |
| B-18 | Proposed outage behavior table (Kimia/Telegram outage): intake/review allowed, new allocation stopped until reliable balance, posting queued without claiming final success, messages queued with reservation held, post-recovery balance/duplicate/credit review. | p.23 |
| B-19 | Kimia integration requires real access, test environment, read/write capability, duplicate and external-change controls; not yet tested. | pp.22, 28 |

## 2. Approved owner decisions (recorded; do not re-ask)

Verbatim owner entries, quotes, original dates and sources: `docs/review/discovery-v0.9/OWNER-DECISIONS.md` §A–§D (C-01…C-12, OI-01…OI-27, §C plan approval / Q-00, §D B-01…B-19); `Recorded:` links below point there.

| Ref | Recorded decision | Date / source |
|---|---|---|
| C-01 | Keep current: six-field creditor summary allowlist; cumulative/remaining not adopted. | 2026-12-22 |
| C-02 | Keep current: Kimia correction-pair non-collection until real Kimia contract; new-debt reversal deferred. | 2026-12-23 |
| C-03 | Keep current: fixed 18:00 Tehran cutoff + explicit close-days list; configurable deadline/reminders/calendar not adopted. | 2026-12-23 |
| C-04 | Keep current: strict structured text templates + policy preview/approval; voice transcription evidence only. | 2026-12-23 |
| C-05 / OI-13 | Maximum-outstanding-debt model: manager-approved ceiling per customer shared across Ganjineh/market under same verified identity; consumption = valid outstanding debt across channels without double-counting; reservations/account introductions do not reduce debt by themselves; unknown = null, never zero/unlimited. Clarified by B-02: new debt increases consumption; repayment reduces it; already-applied payment must not reduce balance again on collection confirmation (pp.9,10,16,19). | 2026-12-23 |
| C-08 / OI-05 | Pending PAYA/SATNA counts as paid if all other controls pass; bank collection independent; readability/acceptance/posting/bank collection independent; collection confirmation must not re-apply financial effect (B-07). | 2026-12-21 + 2026-12-23 |
| C-10 / OI-11 | Leave = flag + operator notification; bot admin not required; assignable roles Operator/Accountant; existing representatives model. Shared queue, exclusive case handling, return, authorized release/audit defined (B-11). | 2026-12-21 + 2026-12-23 |
| C-06 / B-13 | Ganjineh existing users and calendar are target architecture; keep current local implementation and fixed 18:00 Tehran cutoff until authorized integration. | 2026-12-23 |
| C-07 / B-17 | WhatsApp removed from product scope, including future planned capabilities; do not ask again unless owner changes scope. | 2026-12-23 |
| C-09 / B-11 | Existing roles + independent Telegram approval remain; discovery sample authority table (trade 5/20B, receipt 2/10B) is NOT approved. | 2026-12-23 |
| C-11 | Load/performance targets waived and unverified. | S25 waiver |
| C-12 / B-14 | Migration scope deferred until integration and reconciliation requirements are confirmed; current legacy migration only meanwhile. | 2026-12-23 |
| OI-13 / B-02 | Credit classification for enforcement: new debt increases consumption; repayment/debt-reducing operations always allowed and reduce consumption; reservations and account introductions are neutral; collection confirmation does not re-apply financial effect; unknown credit is not zero or unlimited (fail-closed, never auto-approve a debt increase). | 2026-12-23 |
| OI-14 / B-01 | Kimia is the authoritative source of customer balances when Kimia, Ganjineh and the settlement system disagree (owner 2026-12-24); Kimia is the documented financial reference for documents and balances (p.22); do not assume a new internal ledger is authoritative. | 2026-12-24 (B-01: 2026-12-23) |
| OI-15 / B-04 | Draft trades may be edited or rejected before approval (p.9); preserve financial history. | 2026-12-23 |
| OI-16 / B-10 | Manual netting of free portions only, both parties' agreement + authorized approval; introduced amounts excluded; individual obligations preserved (p.10). | 2026-12-23 |
| OI-22 / B-16 | Creditworthiness score governance: optional, transparent, never automatically changes credit ceiling; insufficient history must not create negative score; formula/weights/sample deferred. | 2026-12-23 |
| OI-23 / B-14 | Deferred until integration and reconciliation confirmed. | 2026-12-23 |
| OI-24 / B-15 | Preserve original evidence + append-only financial/audit history; restrict access; no external AI/training without permission (p.26). | 2026-12-23 |
| OI-25 / B-03 | Use documented coefficient 4.331802, full calculation precision, two decimals for 750 gold weight (p.9); preserve original Ganjineh trade ID; similar announcements without identity proof → human review. **Decimal Half-up rounding to two decimal places is approved for all gold-weight calculations regardless of buy/sell direction** (10.124 → 10.12 g; 10.125 → 10.13 g; 10.126 → 10.13 g); preserve full calculation precision until the final rounding step; supersedes the earlier customer-favoring wording. | 2026-12-24 (B-03: 2026-12-23) |
| OI-26 / B-05 | Managers select criteria and order; maximize coverage while minimizing payment count within approved criteria; preview, manual adjustment and reruns on free balances only; preserve previous instructions (pp.11–12). | 2026-12-23 |
| OI-02 / B-12 | Preserve current mandatory-amount behavior until a different rule is approved; do not block unrelated work. | 2026-12-23 |
| OI-04 / B-06 | Deadline expiry never automatically cancels an instruction or releases reservations; reallocation requires authorized decision + in-flight payment check; link original/replacement instructions; late receipts and excess collection go to review (p.14). | 2026-12-23 |
| OI-05 / B-07 | Readability, acceptance/posting and bank collection independent; collection confirmation must not apply financial effect again (p.16). | 2026-12-23 |
| OI-06 / B-08 | Partial payments reduce balance by accepted amount; overpayments require independent authorized disposition; do not automatically offset surplus against shortage (p.17). | 2026-12-23 |
| OI-08 / B-09 | Preserve original receipts; prevent disclosure of debtor identity and internal information; preserve six-field summary; use existing confidentiality controls until precise redaction policy approved (p.18). | 2026-12-23 |
| OI-09/OI-10/OI-12 | Shared queue, exclusive case handling, return, authorized release and audit defined (pp.6–7,20); actual staff roles, numerical ceilings and warning duration remain open. | 2026-12-23 |
| OI-19/OI-20/OI-21 | Preserve existing emergency-stop/recovery rules and D11 reports; outage scenarios described on p.23; additional switches/recovery responsibilities/reports later only if required. | 2026-12-23 |
| OI-17/OI-18/OI-27 / B-19 | Real Kimia integration remains pending under P01; preserve mock integration; do not ask for immediate access or implement real financial operations. | 2026-12-23 |
| Prior decisions | Leave flags/bot admin not required/assignable roles Operator/Accountant; sensitive panel actions require independent Telegram approval; S25 scope without load testing; E2E-first testing priority 2026-12-22; 18:00 cutoff preserved. | 2026-12-21/22 |
| Recording step | Q-01 is not an open policy question: T00 records the already-approved decisions verbatim in the ledger. | 2026-12-23 |
| Q-02 / remediation batches B and C | Owner approved implementing review remediation batches B and C — F-03 (GET/RecoveryHeld), F-04 (contiguous IDs), F-05 (Telegram unauthorized-write throttle), F-06 (constant-time owner code), F-07 (injected clock) — as cards `F01`–`F05`; preserve all business rules and security controls; F-08 stays deferred/backlog; real Kimia remains P01 pending. | 2026-12-24 |

## 3. Proposals (NOT approved; do not implement as policy)

- Discovery team proposals for the open items in §4 (shown there only as recommendations).
- The discovery sample authority table (trade 5/20B, receipt 2/10B, second approval) — explicitly **not approved** (B-11).
- Using the internal settlement obligation/collection ledger as the single credit-consumption source (old Q-03 recommendation) — contradicted by B-01 and the 2026-12-24 Q-03/OI-14 decision (Kimia is the documented financial reference and the authoritative source of customer balances when Kimia, Ganjineh and the settlement system disagree; do not assume a new internal ledger is authoritative; reconciliation owner and exact as-of rule stay open).
- Creditor summary cumulative received/remaining (C-01 kept current), reversal-as-new-debt (C-02 kept current), configurable deadline/reminders/Ganjineh calendar (C-03 kept current), smart/voice manager commands (C-04 kept current).
- Creditworthiness score formula, weights and minimum sample size (deferred, B-16).
- Migration import/reconciliation procedure details (deferred, B-14).
- Any automatic offset of overpayment against shortage, automatic deadline cancellation/reservation release, or automatic duplicate-trade merge without identity proof (all contradicted by B-08/B-06/B-03).

## 4. Genuinely unresolved owner decisions (open; narrowed by B-01…B-19)

| Ref | Topic / exact remaining question | Recommendation (proposal only) | Blocks | Recorded |
|---|---|---|---|---|
| **Q-03 / OI-14 (remainder)** | Only reconciliation ownership and the exact as-of rule when Kimia, Ganjineh and the settlement system disagree: who owns reconciliation and what as-of timestamp applies? (Owner 2026-12-24: Kimia is the authoritative source of customer balances; this remainder is explicitly open and must not be invented.) | Kimia is the approved authoritative source of customer balances; disagreements route to human reconciliation with unknown = `null` (never zero/unlimited); owner names the reconciliation owner and exact as-of rule. Do not start D08A1/D08B1 until recorded. | D08A1, D08B1 | open (2026-12-24: source approved; owner/as-of rule open) |
| **Q-05 / OI-15 (remainder)** | Post-approval/posting amendment and cancellation authority: who may amend/cancel an approved or posted trade, with what approval, and what happens if allocation/payment is active? (Draft edit/reject before approval is approved; history is preserved.) | No direct edit of posted records; corrections only via approved reversal/new record; active allocation/payment must be resolved; owner names role/approval. | D01D | open |
| **Q-07 / OI-26 (remainder)** | Unresolved numerical limits and thresholds only: minimum amount, maximum payers, free-balance re-run limits, and any approved numerical thresholds (criteria selection/order, objective, preview/manual adjustment/preserve-prior are approved; auto-accept deferred). | Keep existing per-request limits until owner sets global numbers; auto-accept remains deferred. | D02A, D02B1, D02B2, D02BU, E04 | open |
| **Q-08 / OI-04 (remainder)** | Which role may authorize reallocation, and what in-flight payment evidence/confirmation is acceptable? (Expiry never auto-cancels/releases, original/replacement linking, late-receipt and excess review are approved.) | Authorized Owner/Manager (existing roles) after explicit in-flight confirmation; record evidence reference; no new roles invented. | D04A, D04B, D04U, E04 | open |
| **Q-09 / OI-05 (remainder)** | For collection confirmation: what evidence is required, which responsible role records/confirms it, and what objection/non-collection period applies? (Independence and no double financial effect + PAYA/SATNA treatment are approved.) | Operator records evidence, Accountant/Manager confirms per existing roles; owner sets objection/non-collection period. | D06A1, D06AU, E05 | open |
| **Q-10 / OI-06 (remainder)** | Approved overpayment disposition options (assign to another obligation of same customer, transfer, return, or other) and decision authority/approval (ordinary vs excess split may be approved separately). Partial-payment and no-auto-offset rules are approved. | Support only owner-selected options with recorded reason/evidence/final reference; independent authorized approval; never auto-net. | D06B1, D06BU, E05 | open |
| **Q-11 / OI-08 (remainder)** | Precise redaction/masking policy for the sendable copy (which fields are masked/exactly what the masked copy contains). Original preservation, no debtor identity/internal info, six-field summary and existing controls until approval are already approved. | Original unchanged; masked/redacted copy with no debtor identity/account/phone/internal chat/original media; owner selects masking level. | D07A, D07U, E05 | open |
| **Q-12 / OI-16 (remainder)** | What is the agreement-evidence format for both parties (document/message/electronic confirmation/minutes)? All other netting rules are approved. | Record explicit agreement evidence for both parties (identifier/evidence/date) + independent authorized approval; preserve each obligation row with netting reference. | D08B1, D08BU | open |
| **Q-14 / OI-09, OI-10, OI-12, C-09 (remainder)** | Actual staff roles, numerical authority ceilings and queue long-stop warning duration (the discovery sample table is not approved). Shared queue/exclusive handling/return/release/audit are defined. | Keep existing roles + independent Telegram approval until owner approves a numeric table; make warning duration configurable; no invented numbers. | D09A, D09B, D09U, E06 | open |
| **Q-15 (remainder)** | Only permissions/member-management details (who may add/remove customer-side group members and set permissions). Ganjineh users/calendar target architecture and migration scope are documented/deferred. The recorded 2026-12-21 baseline (leave flag + operator notification, no auto-revoke, bot admin not required, Operator/Accountant roles) is approved and is implemented by `C10A`–`C10U`; only permissions/member-management detail beyond that baseline remains open. | Keep existing representatives model until authorized Ganjineh integration; owner defines member-management permissions. | D10 (external; not on critical path); does not block `C10A`–`C10U` | open |
| **Q-17 / UI approval** | Approve the UI/UX spec for each new screen before coding (trade registry/approval/valuation, credit dossier/set-ceiling, netting workspace, allocation preview/edit, carry-over panel, reallocation panel, collection & surplus screens, masking settings/preview, authority & queue long-stop settings, member picker/notification panel). | Approve each screen spec in `docs/review/2026-12-23-ui-specs.md` before its UI card; reuse mockup-B shell/tokens/Vazirmatn/RTL/dark/mobile; preserve existing selectors. | All `*U` cards (+ E cards with UI); `C10U` has the approved 2026-12-21 member-discovery UX baseline and still records its exact spec as G0 | open |

## 5. Answered questions removed from this list (do not re-ask)

| Old ref | Resolution | Date |
|---|---|---|
| Q-00 | **Answered 2026-12-23:** owner approved the consolidated development replan revision 3.1, the authoritative task order/tracker, and the real browser→API→PostgreSQL E2E requirement. Recorded verbatim in `docs/review/discovery-v0.9/OWNER-DECISIONS.md` §C; `planApproved: true` in `docs/review/2026-12-23-task-tracker.json`; T00 started. | 2026-12-23 |
| Q-01 | Recording already-approved decisions in the ledger is a T00 action, not a new policy question. | 2026-12-23 |
| Q-06 / credit classification | Answered by B-02: new debt = debt-increasing (checked); repayment/collection/netting = debt-reducing (never blocked); drafts/reservations/account introductions/reads = neutral; collection confirmation does not re-apply effect; unknown credit is not zero/unlimited (fail-closed). | 2026-12-23 |
| Q-13 / OI-02 | Answered by B-12: keep current mandatory amount; fallback full-amount rule has unresolved obligations/due dates; deferred, does not block unrelated work. | 2026-12-23 |
| Q-16 / OI-22 formula | Governance answered (optional/transparent/no auto ceiling/no negative with insufficient history); formula/weights/sample deferred, D08C deferred. | 2026-12-23 |
| Q-18 / OI-24 | B-15: preserve originals/append-only/restrict access/no external AI or training without permission; retention duration and additional export permissions deferred (no active card). | 2026-12-23 |
| Q-19 / C-07 | B-17: WhatsApp removed from product scope including planned future capabilities; T01 docs-only removal. | 2026-12-23 |
| Q-20 / OI-20, OI-21, OI-03, OI-07 | B-18: preserve current verified behavior; additional stop switches/reports/recovery responsibilities later only if required. | 2026-12-23 |
| **Q-04 / OI-25** | **Answered 2026-12-24:** owner explicitly approved decimal **Half-up** rounding to two decimal places for all gold-weight calculations regardless of buy/sell direction (10.124 → 10.12 g; 10.125 → 10.13 g; 10.126 → 10.13 g), full precision until the final rounding step; supersedes earlier customer-favoring wording. `OWNER-DECISIONS.md` §E; `D01B` acceptance criteria updated and ready. | 2026-12-24 |
| **Q-02** | **Answered 2026-12-24:** owner approved remediation batches B and C (`F01`–`F05`: F-03…F-07), preserving all business rules and security controls; F-08 stays deferred/backlog; real Kimia integration remains pending. `OWNER-DECISIONS.md` §E; `F01`–`F05` set `ready` (dependency `T00` done). | 2026-12-24 |
| **Q-03 / OI-14 (partial)** | **Partially closed 2026-12-24:** Kimia is the authoritative source of customer balances when Kimia, Ganjineh and the settlement system disagree. Reconciliation owner and exact as-of rule remain explicitly open in §4 (no policy invented). `OWNER-DECISIONS.md` §E. | 2026-12-24 |
| Partial closures | B-01 (OI-14), B-03 (OI-25), B-04 (OI-15), B-05 (OI-26), B-06 (OI-04), B-07 (OI-05), B-08 (OI-06), B-09 (OI-08), B-10 (OI-16), B-11 (OI-09/10/12), B-13 (C-06/OI-11), B-14 (C-12/OI-23), B-18, B-19 (P01 pending; no immediate access ask). | 2026-12-23 |

## 6. Deferred decisions (out of the critical path; do not block unrelated work)

| Ref | Deferred item | Why deferred / condition |
|---|---|---|
| OI-02 alternative basis | Default base for account introduction without amount (today's obligations vs total open obligations vs free balance at introduction) | B-12 keeps mandatory amount; reopen only if owner approves a different rule |
| OI-01 / C-03 | Configurable deadline (18/19/20), reminders, Ganjineh working calendar | C-03 keep current fixed 18:00 |
| OI-22 formula | Score formula, weights, minimum sample size, period, optional-criterion effect | B-16 governance approved; D08C deferred until approved |
| OI-24 retention/export | Retention schedule for receipts/messages/audit and additional export permissions | B-15 keep current controls; no active card |
| OI-23 / C-12 migration details | Start date, data owner, dry-run/reconciliation details | B-14 defer until integration/reconciliation confirmed; D10 external |
| OI-19/20/21 additions | Additional stop switches, recovery responsibilities, extra reports | B-18 later only if required |
| OI-17/OI-18/OI-27 / P01 | Real Kimia contract, direct manual posting conflict, samples/access/acceptance | B-19 pending external P01; mock preserved |
| C-06 Ganjineh users/calendar | Ganjineh identity/calendar integration implementation | B-13 target architecture; keep local until authorized integration |
| C-01, C-02, C-03, C-04, C-11 | Cumulative summary, new-debt reversal, deadline/calendar, smart/voice commands, capacity targets | Kept current / waived as recorded; reopen only if owner changes scope |
| D03A3, D03B, D06C, D07C, D08C, D12, D13, D14, S26B | Deferred cards in replan §8 | See replan §8 |
