# Session handoff — Q-17 UI/UX design pack & Sonnet-ready implementation plan (2026-12-24)

- **Session type:** design & planning only. **No application source, test, migration, schema or selector was changed. No implementation was started.**
- **Status:** deliverables complete for owner review. **Q-17 approvals remain pending** — every `*U` card (including the new `D01U`/`D01DU`) stays `blocked-owner` until the owner explicitly approves its screen code.
- **Baseline at start of tracker integration:** `main` / `origin/main` at `188c93647c36841d962773ccadeb7c0a9bb33f99` (F01 SHA record, done by a concurrent session during this design session; U02 `98295e9`/`de2a755`, Q-02 `2949d7b`, ambiguity docs `3ad50ba`/`d073057` also landed concurrently and were preserved).

## Deliverables

| Deliverable | Path | Content |
|---|---|---|
| Design pack (open `index.html` first) | `docs/review/ui-design-2026-12-24/` | `index.html` cover + screen→task→spec map + owner review checklist; `prototype.html` clickable high-fidelity prototype (synthetic data, role/theme/variant selection); `boards.html` four-up desktop 1440×900 + mobile 390×844 light/dark; `design-system.html` tokens/components/Q-17 rules; `prototype.css` tokens verbatim from approved Mockup B + new screen components; `README.md` |
| Screen specification book (rev 1.0) | `docs/review/2026-12-23-ui-specs.md` | §0 approval recording; §1 global design-system/nav contract; §2 screen index; §3–§15 exact per-screen specs S-01…S-13 (labels, controls/selectors, permissions, validation, states, data contracts); §16 journeys J-01…J-05; §17 missing screens resolved; §18 ALL PENDING owner approval register |
| Sonnet-ready implementation plan | `docs/review/2026-12-24-q17-ui-implementation-plan.md` | Common conventions; gating table; per-card sections §2–§14 (design refs, existing implementation & gaps, exact files/components, data contracts, step-by-step instructions, L3-real E2E scenario IDs and script paths, visual acceptance, commands/regression, rollback, DoD, stop conditions, kickoff prompt); §15 tracker integration record; §16 gate checklist |
| Tracker integration | `docs/review/2026-12-23-task-tracker.json` (rev 3.5) | New `D01U`, `D01DU`; `designRef` + pending-Q-17 notes on existing `*U` cards; `E02.dependsOn` += `D08AU`, `D01U`; `uiDesignPack` object; correction entry; `tasks` order aligned to `order` |
| Companion planning docs (rev 3.5) | `docs/review/2026-12-23-consolidated-development-replan.md`, `2026-12-23-task-breakdown.md`, `2026-12-23-decision-list.md`, `2026-12-23-kickoff-prompt.md`, `2026-12-23-requirements-traceability.md`, `AGENTS.md` | Pointer updates, rev 3.5 notes, D01U/D01DU cards, Q-17 row updated (delivered, pending), readiness counts, kickoff prompt next-eligible F02 |

## Screens and cards (no duplication)

| Screen | Spec | Card | Status after this session |
|---|---|---|---|
| S-01 / S-01b member picker + leave notification | ui-specs §3 | `C10U` | blocked-owner (Q-17) |
| S-02 trade registry/approval/valuation/obligation/mock posting | §4 | **`D01U` (new)** | blocked-owner (Q-17; depends `D01C`, `E01`) |
| S-03 credit dossier | §5 | `D08AU` | blocked-owner (Q-17) |
| S-04 netting | §6 | `D08BU` | blocked-owner (Q-17) |
| S-05 multi-obligation shares | §7 | `D05U` | blocked-owner (Q-17) |
| S-06 allocation preview/edit | §8 | `D02BU` | blocked-owner (Q-17) |
| S-07 carry-over | §9 | `D03U` | blocked-owner (Q-17) |
| S-08 reallocation | §10 | `D04U` | blocked-owner (Q-17) |
| S-09 collection | §11 | `D06AU` | blocked-owner (Q-17) |
| S-10 surplus disposition | §12 | `D06BU` | blocked-owner (Q-17) |
| S-11 masking policy | §13 | `D07U` | blocked-owner (Q-17) |
| S-12 authority & queue | §14 | `D09U` | blocked-owner (Q-17) |
| S-13 post-approval trade amendment/cancel | §15 | **`D01DU` (new)** | blocked-owner (Q-05 + Q-17; depends `D01D`, `E01`) |

Journeys J-01…J-05 (ui-specs §16) cover: member discovery→picker; trade register→approve→value→obligate→mock post; credit dossier→set ceiling; multi-obligation receipt→allocation→carry-over→reallocation; collection→surplus→masking→authority.

## Design decisions recorded

- Tokens/shell copied verbatim from approved Mockup B (`docs/review/mockup-b/tokens.css`); Royal Navy & Gold, bundled Vazirmatn, RTL, light/dark (`data-theme` + prefers-dark), 1440×900 desktop and 390×844 mobile.
- Global nav additions proposed in ui-specs §1: `trades` «معاملات و ارزش‌گذاری» (after `inbox`; owner/operator/accountant), `netting` «تهاتر مطالبات» (after `customers`), `authority` «اختیارات و صف» (after `dashboard`, + manager branch). Existing labels/selectors unchanged; existing pickers (`select[name=pickMember]`, `select[name=pickSender]`, `repGroup`, `repMember`, `customerTelegramPicker`) fill existing inputs rather than replacing them.
- Existing role select `select[name=role]` offers only `""`, «اپراتور» (1), «حسابدار» (2) per the approved 2026-12-21 C-10/OI-11 baseline; Groups actions keep existing button labels.
- `GET /api/customers` is owner-only while trade writers include operator/accountant; `D01U` therefore requires a permitted additive read (e.g. `TradeWriter`-gated customer lookup, code+displayName only) — the owner-only Customers authz is **not** weakened. Same principle for manager access on credit/authority screens.
- Open owner gates Q-03 remainder, Q-05, Q-07…Q-12, Q-14 appear only as clearly labelled placeholders (`در انتظار تصمیم مالک`) — **no numbers, roles, options, thresholds, deadlines or rules were invented**. Documented content only: valuation sample 20e9 IRR @ 100e6 IRR = 866.3604 g (B-03; Q-04 Half-up was withdrawn by the later 2026-12-24 owner direction — Q-21 customer-favorable rounding definition pending; the design/prototype text now states pending Q-21), 18:00 Tehran cutoff unchanged, 6-field allowlist, etc.
- D01U posted state shows a disabled Q-05 subpanel (no active control) until Q-05 is answered; D01DU prototype shows a labelled pending state only.

## Tracker integration & readiness (rev 3.5)

- `revision: "3.5"`, `updated: "2026-12-24"`, 68 tasks, `order` == `tasks` order, statuses reconciled on the committed baseline incl. `F01` done.
- Counts: **done 9** (`T00`, `T01`, `Q01`, `E01`, `C10A`, `D01A`, `U01`, `U02`, `F01`), **ready 12** (`F02`–`F05`, `U03`, `C10B`, `UXC1`–`UXC5`, `D01B`), **blocked-owner 29**, **blocked-prereq 8**, **blocked-external 1** (`D10`), **deferred 9**. Next eligible in tracker order: **F02**.
- No task was marked done, ready or in-progress by this session; no existing card duplicated; `tasks/Acceptance.csv` untouched; historical/MVP/discovery/mockup trackers untouched.

## Verification performed

- Prototype smoke with headless Chromium (Playwright from the temp deps folder): 196 checks across all 14 screens × roles × states × light/dark, desktop 1440 and mobile 390 — 195 passed; 1 false-positive failure is a test-script strict-mode `locator('h1')` error on `design-system.html` (two `h1` elements because the page includes an `<h1>` specimen) — not a rendering defect; 0 horizontal overflow at 390 px; 0 page errors; `boards.html` loads its 4 iframes with 0 errors. Synthetic data only; no network calls to external hosts (font is the local bundled `vazirmatn-var.woff2`).
- No build/test suite was run because no code/test changed; no test success is claimed for anything else.
- Graphify: documentation-only change — regeneration not required per AGENTS.md; no `graphify-out/` committed.
- Tracker JSON parsed and validated: 68 tasks, `order` == task id sequence, counts as above.

## Concurrent-session handling

- While this session ran, another session completed and pushed `U02` (`98295e9`, `de2a755`), `Q-02` approval (`2949d7b`, `f770671`), ambiguity docs (`3ad50ba`, `d073057`) and `F01` (`8315206`, `188c936`). Those commits were preserved.
- The tracker's committed `tasks` array did not match `order` (UXC cards at the end); rev 3.5 aligns `tasks` to `order` and adds `D01U`/`D01DU` at the positions recorded in `order`.
- Untracked non-deliverable items (`.claude/`, `GoldSettle-Latest/`, `docs/review.rar`, older untracked review notes, `server/Properties/`) were **not** added or modified.

## Rollback

- Docs/design only: `git revert <this commit>` (or delete the untracked/committed design pack files and restore tracker/docs from the previous commit). No schema, migration, config or data change; no deploy step; nothing to clean in production.

## Open items / next step (owner action)

1. Owner opens `docs/review/ui-design-2026-12-24/index.html`, reviews prototype/boards per screen against `docs/review/2026-12-23-ui-specs.md` (S-01…S-13, journeys J-01…J-05).
2. Owner records explicit approval per screen code in `docs/review/2026-12-23-ui-specs.md` §18 (or asks for revisions — send screen code + notes; revisions are a design-only follow-up).
3. Only then may a fresh Sonnet session run a UI card: it must see the owner approval quote in `G0`, its `dependsOn` done (e.g. `D01U` needs `D01C` done; `D08AU` needs `D08A2`), and follow `docs/review/2026-12-24-q17-ui-implementation-plan.md` for that card.
4. Separate owner gates still needed before the corresponding cards: Q-05 (also `D01DU`), Q-07, Q-08, Q-09, Q-10, Q-11, Q-12, Q-14, Q-03 remainder. Real Kimia remains P01 blocked; 18:00 Tehran cutoff unchanged.


## Post-handoff update 2026-12-24 (Q-21 Definition B approved; Q-17 approved)

- After this handoff, the owner directed that gold-weight rounding must favor the customer; the Q-04/OI-25 Half-up rule is withdrawn and must not be implemented. The owner approved **Q-21 Definition B**: round gold weight consistently in the customer's favor for every transaction — `CompanySale` (customer buys gold) round **up/ceiling** to 2 decimals; `CompanyPurchase` (customer sells gold) round **down/floor** to 2 decimals; exact two-decimal values unchanged; agreed monetary amount unchanged (weight-only); full precision until the single final rounding step; label `moznea-v2`; documented sample 20e9 @ 100e6 = 866.3604 → 866.37 g buy / 866.36 g sell. See `OWNER-DECISIONS.md` §F and decision-list rev 3.6 §5.
- `prototype.js` (valuation preview note, sample weights 866.37 buy / 866.36 sell, formula label), `2026-12-23-ui-specs.md` §4 (S-02) and `2026-12-24-q17-ui-implementation-plan.md` §3 were updated to approved Q-21 Definition B wording. **Q-17 was approved for all S-01–S-13 on 2026-12-24** («I have already approved all 13 Q-17 UI/UX designs (S-01–S-13).», `OWNER-DECISIONS.md` §G; `ui-specs.md` §18). `D01B` is `ready`; `D01U` remains blocked-prereq on D01C/Q-23. Tracker rev 3.6 reflects this. No application/test code changed.

## Post-handoff update 2026-12-24 (Q-05 approved — approved trades final and immutable)

- **Q-05 approved 2026-12-24** (`OWNER-DECISIONS.md` §H): once a trade is approved it is final and immutable; no post-approval amendment or cancellation is permitted; draft edit/reject (B-04) and pending_approval approve/reject are preserved.
- **Design pack changes:** `S-13`/`D01DU` retired/deferred — the `trade-amendment` screen was removed from `prototype.js` (`SCREEN_META`, `PENDING_TEXT`, `SUCCESS_TEXT`, renderer, `screenTradeAmendment`), `boards.html` (`SCREENS`), `index.html` (row marked retired, open-gate lists), `design-system.html` and `README.md`; `prototype.js` S-02 (`trades`) now shows the final/immutable notice for every post-approval state (`approved`, `valued`, `obligation_created`, `posting_pending`, `posted`, `unknown`, `failed`) with no edit/amend/cancel/delete controls and no S-13 link. Q-21 Definition B stays unchanged.
- **Companions updated:** `ui-specs.md` amendment 2026-12-24c (S-02 notice + `E2E-D01U-7`; §15 S-13 retired; §18 S-13 history), `2026-12-24-q17-ui-implementation-plan.md` §3/§14 (D01U `E2E-D01U-7`; D01DU retired), tracker rev 3.7 (`D01D` blocked-prereq on D01C/Q-23 with API `E2E-D01D-1…6`; `D01DU` deferred), replan/breakdown/decision-list/kickoff/traceability rev 3.7. No application/test code changed; no implementation started.
