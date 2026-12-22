# Owner Decisions — Settlement Discovery v0.9 alignment (Gate D00)

Fill this sheet after reviewing `Settlement_Discovery_v0.9_FA.docx` (draft v0.9) and `docs/review/2026-12-22-discovery-v0.9-gap-analysis.md`. A card in `docs/review/discovery-v0.9/progress.json` that lists an item under `ownerDependencies` stays blocked until the matching **Owner decision** cell is filled with a concrete answer.

- **How to fill:** write the decision in the cell (or “keep current”), add the date and your name/initials. Do not leave an item blank if you want its card unblocked.
- **Rule:** current owner-approved behavior remains the default until a row below changes it. Discovery «پیشنهاد» is not approval.

## A. Conflicts (must be resolved or explicitly kept)

| Ref | Topic | Current approved behavior | Discovery v0.9 position | Owner decision | Date |
|---|---|---|---|---|---|
| C-01 | Creditor summary content | 6-field allowlist only: instruction ID, amount+unit, bank time, status, bank, validated tracking (S19/AGENTS) | Ch 11/BR-20: also cumulative received and remaining | | |
| C-02 | Non-collection reversal | Operator report (PAYA/SATNA) → Kimia correction pair; dashboard nets original to 0 (same order outstanding again) | Ch 11/BR-18: after proof + reversal document, apply as **new current debt** referencing prior operation; historical obligation not reopened/deleted; any accepted receipt | | |
| C-03 | Payment deadline / calendar | Fixed 18:00 Tehran cutoff; explicit close-days list; holiday = operator review | OI-01: configurable deadline (18/19/20 examples), introduction deadline, reminders; Ganjineh working calendar | | |
| C-04 | Manager commands | Strict structured text template preview → policy preview/approval; voice transcription is evidence only (no policy creation) | Ch 3/14/18: v1 financial commands only as structured panel settings; smart text/voice later/out; voice command out of v1 | | |
| C-05 | Credit & creditworthiness score | No credit ceiling; credit stays unknown/null; no invented formula or score (S22/AGENTS) | Ch 12/14: max-debt credit model (separate/shared), score+risk model with approved formula as optional criterion (OI-13/OI-22 open) | | |
| C-06 | Users, roles, calendar source | Local `settings.staff` (telegramId/role/tokenSha); Asia/Tehran clock; Ganjineh integration BLOCKED (S04) | Ch 4/15: six staff are existing Ganjineh users; permissions attach to Ganjineh users; calendar comes from Ganjineh | | |
| C-07 | WhatsApp | Still listed in `docs/capabilities.md`/S04 as external BLOCKED route | Ch 18: WhatsApp removed; do not list even as future planned | | |
| C-08 | Pending PAYA/SATNA effect timing | Counts as paid if all other controls pass; bank collection independent (owner decision 2026-12-21) | Ch 10/OI-05: accepted document, but exact financial-effect timing needs owner confirmation | | |
| C-09 | Role tiers & authority ceilings | Roles Owner/Operator/Accountant/Manager/Support + independent Telegram approval; assignable roles Operator/Accountant only | Ch 4 proposal: کارشناس/سرپرست/مدیر with sample ceilings (trade 5/20B, receipt 2/10B) and second approval (OI-10) | | |
| C-10 | Customer group members | Leave = flag + operator notification; no auto-revoke; bot admin not required; representatives model | Ch 4/OI-11 proposal: only owner controls adding authorized members; members can register/comment with permissions | | |
| C-11 | Capacity/performance targets | Deferred and unverified (owner S25 waiver) | Ch 17 proposed targets: 1,000 groups, 5,000 receipts/day, ≥20 parallel, <10 s/<60 s, ≥80% auto-post, zero critical errors | | |
| C-12 | Onboarding data migration | Legacy JSON/Postgres migration only; no Ganjineh/Kimia master data | Ch 19/OI-23: migrate base data, groups, credit, balances, open obligations before go-live | | |

## B. Open items OI-01…OI-27

| OI | Question (short) | Discovery team proposal | Current implementation | Unblocks | Owner decision | Date |
|---|---|---|---|---|---|---|
| OI-01 | Exact day-end time; next-day deadline (18/19/20 or configurable); account-introduction deadline/reminders; who may extend? | Ganjineh calendar; configurable deadline/reminders; late after deadline goes to review; expiry never auto-cancels | Fixed 18:00; reminder/close-days config; manager `Extension` policy | D03 | | |
| OI-02 | If a customer introduces an account without declaring an amount, base = today's obligations or total open obligations? | Free balance related to due date/account at introduction time | Amount mandatory | D03 | | |
| OI-03 | Evidence for third-party/unidentified payer receipt; who decides when several instructions have same amount/destination? | Reply to instruction, identifiers, destination, amount, time, evidence; stop posting until clarified | Reply/ID/app order + destination/amount checks; ambiguous → review | — (already reviewed) | | |
| OI-04 | Who may reallocate unpaid remainder to another debtor? How to know about in-flight payment? What about receipts before/after deadline or after replacement? | Extend/reallocate only after review & decision; keep history; late receipts reviewed; no automatic ordinary posting after replacement | Only full cancellation after no-payment confirmation + notice; no partial reallocation | D04 | | |
| OI-05 | Is creditor claim in app/group enough to confirm collection or is bank/accountant evidence required? Who records collection, objection/non-collection window? When do PAYA/SATNA have financial effect? | Transfer-request receipt acceptable; acceptance ≠ collection; collection separate; posting-effect timing approved by owner | Pending PAYA/SATNA counts as paid; collection unknown/reported_unpaid/corrected | D06 | | |
| OI-06 | Authority/steps for overpayment disposition (assign to another obligation, transfer, return)? Can ordinary + excess split be approved separately? | Stop whole case until authorized decision; record reason/document; no auto-netting of shortage/excess | Split proposal + approval; `SurplusCase` recorded; no disposition flow | D06 | | |
| OI-07 | Missing tracking/name/account-owner evidence; substitute reference per form; who approves? | Preserve original, human reading, only approved substitutes; stop ordinary posting until policy set | Incomplete → review; per-slip substitute with source/label/approver/version | — (already reviewed) | | |
| OI-08 | Receipt confidentiality: original, mask, or manager-configured policy? | Keep original unchanged in system; build sendable copy per confidentiality policy; no direct debtor disclosure | Summary allowlist, no original media; no redaction copy policy | D07 | | |
| OI-09 | Real staff roles/tasks, customer split, queue owner, who releases cases, stale-warning duration? | Shared queue, no fixed assignment, review lock, return, authorized release, long-stop warning | Claim lease/transfer/return/escalate/follow-up; lease config; no warning threshold | D09 | | |
| OI-10 | Who can approve trade/receipt/posting/reallocation/edit/cancel/reversal/overpayment/credit? Limits, second approval, exceptions? | Ch 4 sample table (trade 5/20B; receipt 2/10B); second approval in sensitive cases | Sensitive panel actions need independent Telegram approval; no amount tiers | D09 | | |
| OI-11 | Who may add/remove customer-side group members and set permissions? Can all authorized people register trades and comment? | Only owner controls adding members; added members can register/comment; permissions approved by owner | Representatives with group memberships + owner 2026-12-21 leave-flag decision | D10 | | |
| OI-12 | Which roles for settlement financial ops on Ganjineh users, who manages them, long-stop warning duration? | Use Ganjineh user management; attach settlement permissions to same user; audit role changes | Local `settings.staff`; no Ganjineh integration | D09, D10 | | |
| OI-13 | Credit meaning: max debt, max daily trade, cap without confirmed collection? Shared credit for mixed customer? | Option max debt; pure-bazaar separate credit; Ganjineh/shared customer one shared ceiling with consumption in both routes | Credit undefined/unknown | D08 | | |
| OI-14 | If Kimia, Ganjineh and settlement balances differ, which is authoritative? How split rial/gold balances and due dates? | Kimia is document/balance reference per proposal; final authority & reconciliation with accountant | Allocation uses fresh Kimia cash snapshot; conflict/stale → review | D10/P01 | | |
| OI-15 | After staff approval and Kimia posting, can a trade be edited/cancelled? Who, and what if allocation/payment active? | Draft editable; final posting via independent operation with history; active allocations settled first | No trade domain; instruction cancellation exists only | D01 | | |
| OI-16 | Are a customer's receivable and payable netted automatically, left independent, or authorized-user decision? Agreement needed? | Authorized-user decision; only free amount with agreement, not the amount introduced to an account; keep each obligation row | No netting | D08 | | |
| OI-17 | Kimia document type, direction, detail account, unit, two-document process between customers, direct company-account posting? | Match real document samples with accountant; verify both documents before settlement; independent error ledger | Mock Kimia opaque pair Submit/Lookup/LookupReference/Correct; no company-account docs | D01/D06/P01 | | |
| OI-18 | May staff/accountant still post directly in Kimia after go-live? Who decides on conflict with reservations? | Detect external changes; stop new allocation on conflict; keep prior instruction until decided | Snapshot freshness/version; S23 GetChanges contract | P01/D00 | | |
| OI-19 | During Kimia/Telegram/Ganjineh outage, which operations remain allowed? Fallback and recovery owner? | Continue intake/review on available channel; stop operations needing uncertain balance; recover with duplicate control | Recovery hold, emergency stop, queue/unknown states, lookup-before-retry | D00/D12 | | |
| OI-20 | Should manager stop trade posting, allocation, account sending, receipt posting, receipt sending, one customer, or all financial ops separately? Who resumes? | Independent controls per section; keep inputs/reserves/records; stop ≠ cancel obligation | Global EmergencyStop + per-customer StopAllocation/StopPosting; partial mapping | D09/D03 | | |
| OI-21 | Besides 5 dashboard sections and daily panel/private-Telegram summary, what other reports/indicators/periods? | Page/daily reports with drill-down to detail; extra reports as needed | Dashboard periods/metrics/drill-down; no scheduled report | D11 | | |
| OI-22 | Creditworthiness score formula, weights, minimum history, period, effect in algorithm? | Transparent score as optional engine criterion; never auto-change credit ceiling | None | D08 | | |
| OI-23 | Migrate only new operations, full history, or base data/groups/credit/balances/open obligations? Start date & data owner? | Option 3; reconcile balances/open obligations before activation; add history if needed | Legacy S05 migration only | D10 | | |
| OI-24 | Receipt/message/audit retention, financial export permission, sending receipts to external AI, using samples for model training? | Minimum necessary access; keep history; no external use without permission; normal staff cannot permanently delete | Append-only audit, scoped export, local Ollama; no retention schedule | D00 | | |
| OI-25 | Moznea weight rounding rule for half-hundredth gram? If internal trade announced in group or two similar reports, how decide identity? | Two decimals, keep full precision through calculation; primary ID and human review for ambiguous duplicates | No moznea/weight code | D01 | | |
| OI-26 | Minimum amount, maximum payers, auto-post ceiling, OCR confidence threshold, old-balance priority, re-run limits? | Manager-selectable criteria + order; re-run only on free balances, keep prior orders; start receipt acceptance with human approval | Per-request limits; no global auto-post ceiling; no auto-accept; manager priority policy | D02, D13 | | |
| OI-27 | Will sample documents, test access/docs for Kimia/Ganjineh, permitted receipt samples, real volume data be provided? Acceptance criteria? | Auto trade posting after approval subject to API; 1,000 groups/5,000 receipts targets and financial correctness in pilot | P01 blocked; S04 blocked; no field OCR samples; load waived | D00/P01 | | |

## C. Plan approval

| Question | Owner answer | Date |
|---|---|---|
| Approve this re-plan and the separate D-workstream tracker (MVP `progress.json` unchanged, S26 remains next MVP card)? | | |
| Priority order: (1) MVP S26, (2) commit UX-B3 + finish UX-B4..B6, (3) review fix Batches B/C, (4) discovery D11/D-cards? | | |
| May Sonnet start the one ready card **D11** (manager daily private report + dashboard gap metrics, E2E-first) before the remaining OIs are answered? | | |
| Confirm testing priority: automated E2E > unit tests (E2E through real host/API + disposable PG + Playwright UI as primary acceptance)? | | |

Owner name / signature: ____________________   Date: ______________
