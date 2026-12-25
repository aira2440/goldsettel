# GoldSettle — Q-17 UI/UX Sonnet Implementation Plan (2026-12-24)

- **Status:** planning only — **Q-17 APPROVED 2026-12-24 (S-01–S-13; Q-17 closed)**. Owner: «I have already approved all 13 Q-17 UI/UX designs (S-01–S-13).» (`OWNER-DECISIONS.md` §G; `ui-specs.md` §18). No application code or test was changed. This plan turns the Q-17 spec book (`docs/review/2026-12-23-ui-specs.md`, rev 1.0 + amendments 2026-12-24b/c and 2026-12-25a Q-23 approved) and design pack (`docs/review/ui-design-2026-12-24/`) into small, independently executable Sonnet tasks. **Amendment 2026-12-24 (Q-21):** owner approved **Q-21 Definition B** — customer-favorable gold-weight rounding for every transaction: `CompanySale` (customer buys gold) round **up/ceiling** to 2 decimals; `CompanyPurchase` (customer sells gold) round **down/floor** to 2 decimals; exact 2dp unchanged; agreed monetary amount unchanged (weight-only); full precision until the single final rounding step; label `moznea-v2`. Former Q-04/OI-25 Half-up is withdrawn and must not be implemented (`OWNER-DECISIONS.md` §F). `D01B` done 2026-12-25. **Amendment 2026-12-24c (Q-05 APPROVED — approved trades final and immutable):** once a trade is approved it is final and immutable; no post-approval amendment or cancellation is permitted; draft edit/reject (B-04) and pending_approval approve/reject are preserved (`OWNER-DECISIONS.md` §H). `D01DU`/screen `S-13` are **RETIRED/deferred** by Q-05 (do not implement; S-13 approval retained as history); `D01U`/S-02 shows a final/immutable notice with no edit/amend/cancel/delete controls and adds mandatory L3-real **`E2E-D01U-7`**; `D01D` is re-scoped to API immutability enforcement (`E2E-D01D-1…6`). **Amendment 2026-12-25a (Q-23/AMB-05 APPROVED — initial obligation due date):** initial obligation is due on the same Tehran day as trade approval at 18:00 Asia/Tehran; preserve existing approved cutoff, holiday and after-cutoff rules; do not invent missing edge-case policy (`OWNER-DECISIONS.md` §I). `D01C` status `ready`; `D01U` and `D01D` remain `blocked-prereq` on `D01C` only; `D01DU` `deferred`.
- **Q-21 note (approved Definition B):** `D01U` valuation preview note/values must follow Q-21 Definition B only — `CompanySale` customer buys → ceiling, `CompanyPurchase` customer sells → floor, exact two-decimal values unchanged, agreed monetary amount unchanged, full precision until final rounding; documented sample 20e9/100e6 = 866.3604 → **866.37 g customer buys / 866.36 g customer sells**; **no Half-up wording or values**. `D01B` is done; **Q-23 note (approved 2026-12-25):** `D01U`/S-02 displays the server-returned obligation `due` as the approval Tehran date + «۱۸:۰۰ تهران», with **no due-date input/selector/override** and no rollover; helper copy explains the Q-23 rule and preserved C-03 cutoff/holiday/after-cutoff rules; `E2E-D01U-4` asserts the Q-23 due rule. `D01U` requires `D01C` done + Q-17 approval (Q-17 approved 2026-12-24).
- **One card per fresh Sonnet session.** A card may start only when: (1) its tracker `status` is `ready`/`in-progress` for that card, (2) every `dependsOn` is `done`, (3) its owner/UI gate (`G0`) is recorded in the tracker — for UI cards this means the owner's explicit Q-17 approval of the exact screen code(s) in `ui-specs.md` §18 and the owner answers to every open rule listed on the card, (4) the owner answer requirements in the card's **Stop** section are satisfied.
- **Design pack references (open locally):** `docs/review/ui-design-2026-12-24/index.html`, `prototype.html?screen=<id>&role=<role>&variant=<state>`, `boards.html?screen=<id>`, `design-system.html`.
- **Spec book screens:** `S-01`/`S-01b` C10U · `S-02` D01U · `S-03` D08AU · `S-04` D08BU · `S-05` D05U · `S-06` D02BU · `S-07` D03U · `S-08` D04U · `S-09` D06AU · `S-10` D06BU · `S-11` D07U · `S-12` D09U · `S-13` D01DU — **RETIRED/deferred by Q-05 approved 2026-12-24; do not implement**.

## 0. Common conventions (apply to every card)

**Read first:** `AGENTS.md`; `docs/review/2026-12-23-consolidated-development-replan.md` (rev 3.7); `docs/review/2026-12-23-decision-list.md` (rev 3.7); `docs/review/2026-12-23-task-breakdown.md` (card section); `docs/review/2026-12-23-ui-specs.md` (card screen section; amendments 2026-12-24b and 2026-12-24c); `docs/review/2026-12-24-q17-ui-implementation-plan.md` (this card); `docs/review/mockup-b/DESIGN-REFERENCE.md`; `docs/review/2026-12-24-mockup-b-ui-corrective-plan.md` (common rules for `web/` changes); `AGENTS` graphify rules; relevant existing source/tests.

**Hard rules:**
- No server/API/authz/business-rule changes unless the card explicitly lists a **permitted additive read** with an L2 test. No new policy, numbers, roles, options, or defaults for open owner rules (Q-03 remainder, Q-07, Q-08, Q-09, Q-10, Q-11, Q-12, Q-14). Q-05 is approved 2026-12-24: approved trades are final and immutable — no post-approval amendment/cancel/delete behavior or UI; `D01DU`/S-13 retired. Real Kimia remains P01 blocked; mock only; 18:00 Tehran cutoff unchanged; synthetic data only; no secrets/customer data/production writes; no new npm dependency.
- Reuse Mockup B shell/tokens (`web/src/style.css`), bundled Vazirmatn, RTL, light/dark, `PersianDateInput`/`persianDate.js`, existing nav patterns, existing approval mechanism (`panelRequest` prompt on `main.jsx`; Customers `.cm-approval` modal; new screens use the `.cm-approval` modal pattern via a shared in-panel helper). Preserve existing accessible names, labels, `name=` attributes and selectors unless the card explicitly changes them and updates the manifest/L1 tests.
- New UI controls must be added to `tests/e2e/manifest.cjs` (and a supporting L1 test) in the same card; existing assertions are never weakened. New rail tabs: update `OWNER_TABS`/`OPERATOR_TABS`/`ACCOUNTANT_TABS` and the tab-enumerating L1 scripts only to add the new tab (see §1.2 of `ui-specs.md`).
- `E01` (`tests/e2e-real/`) is a hard prerequisite for `G3`; no `page.route('**/api/**', …)`; assert real API/PG state; extend `tests/GoldSettle.Tests/RealE2EFixture.cs` only for synthetic seed needed by the L3-real script (test-only, never a production backdoor). Fixtures/screenshots/report stay in temp.
- Each new/changed screen must pass visual acceptance at 1440/1024/768/390 in light and dark: zero horizontal overflow, zero console/page errors, loopback-only requests, Royal Navy & Gold tokens/Vazirmatn/RTL, all states from the card's state checklist, Persian copy exactly as in `ui-specs.md`.

**Common commands (replace card paths/filters):**
- Before edits: `python scripts/code_graph.py` (identify callers/impact) and read the report/queries per `.codex/skills/graphify/SKILL.md`.
- Web build (G1): `cd web && npm ci && npm run build`.
- Server build (G1): `dotnet build server/GoldSettle.csproj --nologo` (use `-p:ArtifactsPath="$TEMP/<card>-artifacts"` if the user's local panel locks the Debug exe — never kill user processes).
- Backend tests (G2/G4, disposable PG only): `GOLDSETTLE_TEST_PG=<disposable> dotnet test tests/GoldSettle.Tests/GoldSettle.Tests.csproj --nologo --logger "console;verbosity=normal"` (+ card `--filter`).
- L3-real (G3): `NODE_PATH="C:/Users/Zamaneh/AppData/Local/Temp/gs-e2e-deps/node_modules" CHROMIUM_PATH="C:/Program Files/Google/Chrome/Application/chrome.exe" GOLDSETTLE_TEST_PG=<disposable> node tests/e2e-real/<script>.cjs` (harness starts published panel + fixture; see `tests/README.md`; disposable PG container via Docker like previous cards, remove after).
- L1 supplementary (when applicable): `NODE_PATH=… CHROMIUM_PATH=… GOLDSETTLE_TEST_PG=… node tests/ui-<name>.cjs` and/or `tests/e2e/run-all.cjs` with its documented fixture/server setup.
- Graphify (G5): after final edits and staging intended code+tests, `python scripts/code_graph.py`, then `python scripts/code_graph.py --check`; record nodes/edges/source SHA256 in the handoff. Never commit `graphify-out/`.
- Commit/push (G7): `<ID>: <summary>`, push `origin/main`, verify remote SHA and handoff visibility. Keep `progress.json` untouched. Update only the card's tracker entry + `handoffs/<ID>.md`.

**Rollback (all cards):** source rollback = `git revert <task commit sha>` with the service stopped; no database drop in production (additive schema only; preserve history). For disposable test DBs, delete only the disposable database/container. Card-specific rollback notes below.

**Definition of Done (every card):** tracker entry carries per-card `G0`–`G7` evidence (`G1` builds; `G2` L2 if backend touched/test-support; `G3` L3-real script passing with red-check fail-before-fix; `G4` regression full backend suite + affected UI scripts; `G5` graphify fresh + `--check`; `G6` synthetic/loopback safety; `G7` Persian handoff + tracker + commit + push + verified remote SHA); `handoffs/<ID>.md` records commands, exact outputs, test counts, graphify fingerprint, failures/skips, rollback and stop conditions. A test run that did not execute is never claimed as passed.

**Stop conditions (all cards):** any owner gate/rule not approved or ambiguous → stop and ask; existing UI test failure → do not weaken it, report; UI copy change that would rename an asserted control → keep old label and stop/report; missing disposable PG/Playwright/Chromium → stop with blocker; design detail that would require inventing policy → stop and report; if a defect outside the card's scope is found → record as follow-up, do not fix silently.

---

## 1. Task order, dependencies and gating

Authoritative order remains the tracker `order`; this plan adds `D01U` after `D01C` (and historically `D01DU` after `D01D` — now RETIRED/deferred by Q-05 approved 2026-12-24; see §12 tracker integration and §14). UI cards and their gates:

| Order in tracker | Card | Screen | Backend dependsOn | Owner gate | Usable when |
|---|---|---|---|---|---|
| after C10B | C10U | S-01/S-01b | C10B, E01 | Q-17 approved 2026-12-24 (S-01/S-01b); C-10/OI-11 baseline already approved | C10B done |
| after D01C | **D01U (new)** | S-02 | D01C, E01 | Q-17 approved 2026-12-24 (S-02); approved flows D01A/D01B/D01C; Q-21 Definition B approved; **Q-23 approved 2026-12-25 — S-02 displays server-returned due as approval Tehran date + «۱۸:۰۰ تهران», no due input/override/rollover; `E2E-D01U-4` asserts Q-23 due**; **Q-05 approved 2026-12-24 — approved trades final/immutable; final notice, no amendment/cancel/delete controls; draft edit/reject and pending approve/reject preserved; mandatory `E2E-D01U-7`** | D01C done + E01 done |
| — | **D01DU (new) — RETIRED/deferred by Q-05 2026-12-24; do not implement** | S-13 (history) | — | Q-17 approved 2026-12-24 (S-13, historical); **Q-05 approved 2026-12-24 — no post-approval amendment/cancel UI** | never (only a written owner reversal of Q-05) |
| after D08A2 | D08AU | S-03 | D08A2, E01 | Q-17 approved 2026-12-24 (S-03); **Q-03 remainder** (reconciliation owner/as-of) remains open and must not be invented | D08A2 done; any Q-03-remainder-dependent behavior only after answer |
| after D08B1 | D08BU | S-04 | D08B1, E01 | Q-17 approved 2026-12-24 (S-04) + **Q-12** | D08B1 done + Q-12 answered |
| after D05A2 | D05U | S-05 | D05A2, E01 | Q-17 approved 2026-12-24 (S-05) | D05A2 done |
| after D02B2 | D02BU | S-06 | D02B2, E01 | Q-17 approved 2026-12-24 (S-06); **Q-07** numerical limits open (no numbers) | D02B2 done; limits come from server/request |
| after D03A2 | D03U | S-07 | D03A2, E01 | Q-17 approved 2026-12-24 (S-07) | D03A2 done |
| after D04B | D04U | S-08 | D04B, E01 | Q-17 approved 2026-12-24 (S-08) + **Q-08** | D04B done + Q-08 answered |
| after D06A1 | D06AU | S-09 | D06A1, E01 | Q-17 approved 2026-12-24 (S-09) + **Q-09** | D06A1 done + Q-09 answered |
| after D06B1 | D06BU | S-10 | D06B1, E01 | Q-17 approved 2026-12-24 (S-10) + **Q-10** | D06B1 done + Q-10 answered |
| after D07A | D07U | S-11 | D07A, E01 | Q-17 approved 2026-12-24 (S-11) + **Q-11** | D07A done + Q-11 answered |
| after D09B | D09U | S-12 | D09A, D09B, E01 | Q-17 approved 2026-12-24 (S-12) + **Q-14** | D09A/D09B done + Q-14 answered |

**E2E script numbering (no collisions):** `tests/e2e-real/15-trade-registry.cjs`, `16-trade-amendment.cjs`, `23-group-members.cjs`, `02-credit-dossier.cjs`, `03-netting.cjs`, `04-multi-obligation-shares.cjs`, `05-allocation-preview.cjs`, `06-carry-over.cjs`, `07-reallocation.cjs`, `08-collection.cjs`, `09-surplus-disposition.cjs`, `40-masking-policy.cjs`, `41-authority-queue.cjs`. Cross-workstream `E02`–`E06` keep `10`–`14`. `20`–`22` stay U01–U03; `30`–`34` UXC1–5; `01` E01.

**Common web/test notes:**
- Add reusable CSS for new patterns in `web/src/style.css` only as needed and prefixed/scoped (e.g., `.page-head`, `.r-table` mobile cards, `.popover`, `.stat-grid`, `.stepper`, `.note.pending`, `.modal-approval`). Existing global selectors/rules must not change behaviour (UXC cards own fixes to existing tokens/components).
- For new screens using the in-panel approval dialog, add a small shared component/helper (e.g., `web/src/ApprovalDialog.jsx` or a helper inside `main.jsx`) that mirrors `Customers.jsx`'s `api()` challenge loop: first call → 403 `approvalRequired`+`approval` → dialog with `approval.action`, `approval.command`, `approval.expires`; retry with `X-GoldSettle-Approval`; cancel `/api/approvals/{id}/cancel`; refresh state on success. Do not change `panelRequest()` for existing screens.
- Keep all identifiers/amounts formatting consistent with existing helpers (`fa`, `displayIrrInToman`, `tomanToIrr`, `formatPersianDate`, `digit`).

---

## 2. C10U — Member picker + operator leave notification UI (S-01 / S-01b)

- **Design references:** `prototype.html?screen=members` and `?screen=members-customer`; `boards.html?screen=members|members-customer`; spec `ui-specs.md` §3 (exact labels/names/controls); design pack `design-system.html`.
- **Existing implementation & gaps:** Groups tab (`web/src/main.jsx`) has numeric-ID forms (`input[name=userId]`, `select[name=role]` offering 4 roles, «ثبت عضویت»; `input[name=customerSender]`, `select[name=senderAccess]`, «ثبت دسترسی فرستنده»; «لغو اتصال») using `post()`/`panelRequest()`. No member table/search/status/filters, no refresh-admins/enrollment, no bell/popover, no customer-link/representative row actions. `Customers.jsx` rep form/profile edit have free-text `telegramUserId`; no picker. `data.memberAlerts` absent from `/api/state` (C10B adds it).
- **Files:** `web/src/main.jsx` (new `GroupMembers` component + bell/popover in topbar, `NAV_ICONS` unchanged; render inside Groups per connected group; selectors preserved), `web/src/Customers.jsx` (pick subpanels in representatives tab + profile edit; no name/label changes), `web/src/ManagerDashboard.jsx` (optional display-name helper pickers only if trivial; otherwise skip), `web/src/style.css` (member table/popover/bell/`.r-table` basics), `tests/e2e-real/23-group-members.cjs`, `tests/GoldSettle.Tests/RealE2EFixture.cs` (synthetic connected group + `GroupMemberObservation`/events only if fixture lacks them), `tests/ui-group-members.cjs` (new L1 supplementary), `tests/e2e/manifest.cjs` + affected L1 tab/control coverage, `handoffs/C10U.md`.
- **Data contracts:** from C10B as listed in `ui-specs.md` §3 (GET members, refresh, role `{role:1|2|null}`, sender-access `{enabled}`, member-events unacknowledged/ack, customer-link, representative, member-enrollment, `/api/state.memberAlerts`). C10U adds **no server rule**; any UI helpers are client-side only.
- **Steps (exact copy/validation in spec §3):**
  1. Run `python scripts/code_graph.py`; inspect Groups tab, `post()`, `panelRequest()`, Customers representatives/profile, tests `ui-panel-approval.cjs`, `e2e/08-groups.cjs`, `e2e/09-customers.cjs`, `ui-customers.cjs`.
  2. In Groups tab, for each connected group render the member panel: header + owner buttons «به‌روزرسانی فهرست مدیران» / «ساخت کد عضویت (/member)»; observation-gap `.note`; enrollment code card with countdown/copy; search/status filters; member `.r-table` per spec columns and tags; flagged-leave `.note.warn`.
  3. Keep the existing membership form and sender-access form **visible and unchanged in label/name**; add `select[name=pickMember]` / `select[name=pickSender]` pickers that fill `input[name=userId]` / `input[name=customerSender]`; restrict `select[name=role]` to `""`, `1`, `2` (persian labels without role/اپراتور/حسابدار). Existing approval flow (`post()` prompt) stays for these forms and any row actions that mutate; row role assignment posts to `members/{userId}/role` through the same existing approval path (never a second approval mechanism). Add client guard: never send role values other than 1/2/null.
  4. Row actions (owner only): role select + «ثبت نقش», «اتصال به مشتری…» (dialog with existing-customer select/search, posts customer-link), «ثبت به‌عنوان نماینده» (prefilled representative POST). Operator sees member list/events only; no mutation controls; add operator `.note`.
  5. Topbar bell: visible for owner/operator; badge from `data.memberAlerts` (when >0); popover `role="dialog" aria-label="اعلان‌های عضویت"` lists unacknowledged events (GET member-events), each with «علامت‌گذاری بررسی‌شده» → ack → refresh state; empty message; no names in `/api/state`; Escape/close button closes.
  6. Customers: add `select[name=repGroup]` + `select[name=repMember]` + «استفاده از این عضو» filling `fullName`/`mobile`/`telegramUserId` without changing existing input names; add `select[name=customerTelegramPicker]` in edit mode filling `telegramUserId`/`telegramUsername`; create-mode shows the help text; no auto-save; representative stays PENDING → existing grant approval.
  7. States: loading skeleton/«در حال خواندن اعضای گروه…», error + retry, empty, flagged, operator read-only, approval pending/cancel/expired/error, success notices; API 400/403 mapped to Persian per spec.
  8. Update `tests/e2e/manifest.cjs` for new controls + new L1 `tests/ui-group-members.cjs` (supplementary); ensure existing L1 tests (`ui-panel-approval.cjs`, `ui-customers.cjs`, `e2e/08-groups.cjs`, `e2e/09-customers.cjs`) pass with only additive updates if required.
- **E2E (L3-real, mandatory G3):** `tests/e2e-real/23-group-members.cjs`:
  - `E2E-C10U-1`: real Chromium → real panel → real API host → disposable PG: owner picks an observed member from the picker, assigns Operator through the real independent approval flow, sees the role persisted after reload (assert via real API/PG).
  - `E2E-C10U-2`: role select options are exactly «بدون نقش»/«اپراتور»/«حسابدار» (no Manager/Support/Owner); API rejects 3/4.
  - `E2E-C10U-3`: seeded leave event shows operator bell/badge + popover; ack clears count and persists; role/access untouched (no auto-revoke).
  - `E2E-C10U-4`: existing UI contracts (`ui-customers.cjs`, `ui-panel-approval.cjs` where runnable) stay green; operator has no mutation controls; dark/mobile/no overflow.
- **Visual acceptance:** matches approved Mockup B group card/table/popover; Vazirmatn/RTL; labels exactly as spec; zero overflow 1440/1024/768/390; no console/page errors; loopback only.
- **Commands/regression:** common web build; `dotnet test` with filter `FullyQualifiedName~GroupMember` + full backend suite (disposable PG); L3-real above; L1 `tests/ui-group-members.cjs`, `tests/ui-panel-approval.cjs` (with required fixtures), `tests/ui-customers.cjs`; `tests/e2e/08-groups.cjs`, `tests/e2e/09-customers.cjs` as supplementary if harness is available; graphify + `--check`.
- **Rollback:** revert commit; no schema change in C10U (C10B owns schema); no data migration.
- **Stop:** C10U role restriction or observation semantics unclear; changing existing selectors would break existing tests beyond additive manifest updates; Q-15 permissions detail needed (do not invent); C10B not done.
- **Kickoff prompt (fresh Sonnet session):**
```
You are continuing GoldSettle on branch main. Task: C10U — Member picker + operator leave notification UI (screen S-01/S-01b).
Read first: AGENTS.md; docs/review/2026-12-23-task-tracker.json (C10U entry); docs/review/2026-12-23-task-breakdown.md (C10U); docs/review/2026-12-23-ui-specs.md §3 (S-01); docs/review/2026-12-24-q17-ui-implementation-plan.md §2; docs/review/ui-design-2026-12-24/prototype.html?screen=members and ?screen=members-customer (open locally); docs/review/mockup-b/DESIGN-REFERENCE.md; web/src/main.jsx, Customers.jsx, style.css; tests/ui-panel-approval.cjs, tests/e2e/08-groups.cjs, tests/e2e/09-customers.cjs.
Verify before coding: C10B is done; C10U owner gate G0 contains the owner's explicit Q-17 approved 2026-12-24 (S-01/S-01b) recorded in ui-specs.md §18. If not, stop and report blocker.
Run python scripts/code_graph.py first. Implement only per the plan card (preserve existing form labels/names/tests; restrict role options to 1/2/null; add pickers, member panel, bell/popover, Customers pickers; no server/authz changes beyond C10B).
Gates: G1 web+server build; G2 targeted if backend touched; G3 real L3-real tests/e2e-real/23-group-members.cjs (real Chromium→compiled panel→real API→disposable PG, zero /api/** interception, red-check fail-before-fix); regression full backend suite + affected UI scripts; manifest/L1 updated additively; G5 graphify + --check; G6 synthetic/loopback only; G7 handoff handoffs/C10U.md + tracker update + commit `<ID>` + push origin/main + verify remote SHA. Do not commit until done; stop if any gate cannot execute. Report in Persian with evidence.
```

---

## 3. D01U — Trade registry, approval, valuation, obligation and mock posting UI (S-02 · new card)

- **Design references:** `prototype.html?screen=trades` (and `variant=form|validation|confirm|permission`); `boards.html?screen=trades`; spec `ui-specs.md` §4 (exact labels/actions/states/contracts).
- **Existing implementation & gaps:** server D01A (`server/Trades.cs`, routes `/api/trades*`, `reviewSensitive` approval, self-approval 403, Ganjineh ID idempotency/conflict, similar no-ID → `TradeReview`, `TradeChanges`); **no UI/nav**, no valuation (D01B), obligation/posting (D01C) endpoints yet; `GET /api/trades/{id}` lacks obligation/posting/changes; customer list endpoint is owner-only while writers include operator/accountant.
- **Files:** `web/src/main.jsx` (nav `trades` «معاملات و ارزش‌گذاری» after `inbox`, visible owner/operator/accountant; `Trades` screen component + form + detail + valuation/obligation/posting subpanels + approval dialog helper), `web/src/style.css` (trade-specific + shared `.page-head`, `.stepper`, `.stat-grid`, `.r-table`, `.note.pending`, approval dialog classes reuse `.cm-approval`), optional `web/src/ApprovalDialog.jsx` for new screens, `server/Trades.cs` **only** for additive read fields/read endpoint if D01C does not expose them (`obligation`, `posting`, `changes` on `GET /api/trades/{id}`; permitted trade-customer lookup e.g. `GET /api/trades/customers` gated `TradeWriter` — code+displayName only; no business logic), `tests/GoldSettle.Tests/TradeTests.cs` (L2 for additive reads if added), `tests/e2e-real/15-trade-registry.cjs`, `tests/e2e/manifest.cjs` + tab-enumerating L1 scripts (`02-shell-navigation`, `12-states-and-errors`, `13-responsive-a11y`) additively, `handoffs/D01U.md`.
- **Data contracts:** D01A existing routes/DTOs; D01B `POST /api/trades/{id}/valuation`; D01C `POST /api/trades/{id}/obligation`, `POST /api/trades/{id}/post`; additive read `{obligation, posting, changes}`; permitted customer read for selector. **Must not** call owner-only `/api/customers` from trades UI. No real Kimia.
- **Steps:**
  1. `python scripts/code_graph.py`; inspect `server/Trades.cs`, `Program.cs` trade routes/roles, `main.jsx` nav/actions/ribbon/approval, `tests/ui-baseline.cjs`, `tests/e2e/02-shell-navigation.cjs`, manifest.
  2. Nav: add `trades:'معاملات و ارزش‌گذاری'` to `actions` for owner/operator/accountant (ensure accountant keeps it; manager branch untouched); add to `NAV_GROUPS` daily after `inbox`; keep ribbon unchanged; update manifest/tab-test lists additively.
  3. Build `Trades` screen per spec §4: page head, 4 metric tiles, inline registration/edit form (validation messages exact, Persian digit normalization, toman/IRR unit handling via existing helpers), filters, `.workspace` list table + detail panel with stepper/KV/actions/history/trade reviews. States: loading/empty/error/validation/success/confirm/permission/conflict.
  4. Actions by state + role: draft edit/submit/reject; pending approve (creator sees disabled + hint) / reject with reason; approved valuation subpanel with documented preview (documented sample 20e9/100e6 = 866.3604 g; Q-21 Definition B approved: `CompanySale` customer buys → 866.37 g, `CompanyPurchase` customer sells → 866.36 g; 10.1240 → 10.13 buy / 10.12 sell; **no Half-up note or values**; server computes/stores); valued «ایجاد تعهد»; obligation_created «ثبت در کیمیا (ماک)»; unknown/failed «بررسی دوبارهٔ نتیجه»; read-only history; **Q-23 approved 2026-12-25 — obligation confirm summary and created-obligation card display the server-returned `due` as the approval Tehran date + «۱۸:۰۰ تهران» (e.g. «۱۴۰۴/۱۰/۲۳ · ۱۸:۰۰ تهران»), with helper text «سررسید اولیه همان روز تأیید معامله در ساعت ۱۸:۰۰ تهران است (Q-23 مصوب ۲۰۲۶-۱۲-۲۵)؛ مرز ۱۸:۰۰، روزهای تعطیل صریح و قواعد پس از مهلت طبق C-03 بدون تغییر است.»; no due-date input/selector/override; never compute due from browser clock or rollover; preserve C-03 cutoff/holiday/after-cutoff rules**; **Q-05 approved 2026-12-24 — for `approved` and every later state show the final/immutable notice «این معامله تأیید شده و نهایی است؛ اصلاح یا لغو پس از تأیید مجاز نیست.» and no edit/amendment/cancellation/deletion control and no link/panel to S-13; draft edit/reject and pending_approval approve/reject remain unchanged**.
  5. Approval: use the in-panel modal pattern (`.cm-approval`, role dialog, command copy/retry/cancel) for trade approve/reject/obligation/post actions because new screen; do **not** alter existing `panelRequest()` for existing screens.
  6. Handle outputs: identical Ganjineh ID → success note + select existing; conflict 409; similar no-ID → notice + refresh `reviews`; rejected show reason; validation 400 mapped to Persian inline; no obligation before valued; no posting before obligation.
  7. If additive reads are needed, implement the smallest read-only additions in `server/Trades.cs` with L2 tests; never add business logic or weaken owner-only Customers endpoints.
  8. Update manifest/tab L1 scripts; new supporting L1 not required beyond existing; ensure `tests/e2e/02-shell-navigation.cjs`, `12-states-and-errors.cjs`, `13-responsive-a11y.cjs`, `12` hidden-tab lists, and `ui-baseline` remain valid with additive tab list updates.
- **E2E (L3-real):** `tests/e2e-real/15-trade-registry.cjs` — `E2E-D01U-1` register draft with Persian digits → persisted via real API/PG; zero obligations; `E2E-D01U-2` creator approve disabled/server 403; second staff approve via real independent approval; reject with reason; `E2E-D01U-3` valuation weights asserted via API against approved Q-21 Definition B only (`CompanySale`: 10.1210/10.1240/10.1249/10.1250/10.1251/10.1260/10.1290→10.13, 20e9/100e6→866.37; `CompanyPurchase`: same exact inputs→10.12, 20e9/100e6→866.36; exact 10.1200→10.12 both, 10.1300→10.13 both); Half-up values must never appear; at minimum server-returned weight rendered; `E2E-D01U-4` obligation confirm summary/card displays server-returned `due` + «۱۸:۰۰ تهران» per Q-23 (due = approval Tehran date, not creation/late date; no due input/override/rollover; helper text present), obligation creation + mock posting with opaque refs, state once, lookup-before-retry path; `E2E-D01U-5` similar no-ID → review list only; `E2E-D01U-6` role visibility (owner/operator/accountant), dark/mobile/overflow/no console errors; **`E2E-D01U-7` (Q-05 mandatory UI E2E)** approved trade detail shows the final/immutable notice and no edit/amend/cancel/delete control (no S-13 link or panel); a direct API edit and any cancel/DELETE attempt from the browser context is rejected (409, or 404/405 for absent cancel/DELETE routes) and after reload/restart the trade, valuation/obligation/posting data and history are unchanged; a draft can still be edited and rejected with reason and a pending_approval trade can still be approved/rejected from the same UI.
- **Visual acceptance:** stepper/status tags/KV/tables exactly per pack; tokens/Vazirmatn/RTL; light/dark 1440/1024/768/390; approval modal per `.cm-approval`; no demo controls.
- **Commands/regression:** common + `dotnet test … --filter "FullyQualifiedName~Trade"` + full backend suite (disposable PG); web build; L3-real; `ui-baseline.cjs`; e2e L1 scripts updated additively; graphify/check.
- **Rollback:** revert commit; additive read fields only (no schema changes expected; if D01C schema unaffected); no data migration.
- **Stop:** D01B/D01C not done; approval/obligation/posting contracts ambiguous; would need to change owner-only customer authorization; would add any post-approval amendment/cancel/edit/delete control or behavior (Q-05 approved — approved trades final/immutable; S-13/D01DU retired); any label/name collision with existing tests not solvable additively; zero test execution → no claim. (Q-23 is approved 2026-12-25 — do not stop for Q-23; implement the approved due display/rule as specified.)
- **Kickoff prompt:**
```
You are continuing GoldSettle on branch main. Task: D01U — Trade registry, approval, valuation, obligation and mock posting UI (screen S-02; new card).
Read first: AGENTS.md; tracker D01U; task-breakdown D01U/D01A/D01B/D01C; docs/review/2026-12-23-ui-specs.md §4 (S-02); this plan §3; docs/review/ui-design-2026-12-24/prototype.html?screen=trades (+variant=form,validation,confirm); docs/review/mockup-b/DESIGN-REFERENCE.md; server/Trades.cs; web/src/main.jsx (nav/panelRequest/Button); tests/e2e/manifest.cjs and tab L1 tests.
Before coding verify: Q-21 Definition B is approved and recorded (done 2026-12-24), Q-23 (initial obligation due date) is approved and recorded (2026-12-25), and D01B and D01C are done; D01U owner gate G0 quotes owner Q-17 approved 2026-12-24 (S-02) from ui-specs.md §18; no Half-up text/values; Q-23 approved — S-02 displays server-returned due as approval Tehran date + «۱۸:۰۰ تهران» with no due input/override/rollover and `E2E-D01U-4` asserts it; Q-05 approved 2026-12-24 — S-02 shows the final/immutable notice with no edit/amend/cancel/delete controls and includes `E2E-D01U-7` (S-13/D01DU retired, do not implement). If not, stop.
Run python scripts/code_graph.py first. Implement per plan: nav tab «معاملات و ارزش‌گذاری» (owner/operator/accountant), list/filters/register form/detail/stepper/valuation/obligation/mock posting/approval modal/history/reviews, exact Persian validation copy, Persian digit normalization, Q-23 due display + helper copy with no due input, no owner-only /api/customers call from trades UI; only permitted additive read fields/endpoint with L2 tests if D01C lacks them; no real Kimia.
Gates: G1 web+server build; G2 L2 for any additive server read; G3 tests/e2e-real/15-trade-registry.cjs including E2E-D01U-7 (L3-real, real Chromium→compiled panel→real API→disposable PG, no /api/** interception, red-check); G4 full backend suite + affected L1; manifest/tab lists updated additively; G5 graphify+check; G6 synthetic/loopback; G7 handoffs/D01U.md + tracker + commit + push + remote SHA verified. Stop if any gate can't execute. Report in Persian with evidence.
```

---

## 4. D08AU — Credit dossier UI (S-03)

- **Design refs:** `prototype.html?screen=credit` (+ `variant=pending|validation`); `boards.html?screen=credit`; spec §5.
- **Existing implementation & gaps:** Customers detail has 10 tabs with numeric index mapping to `PartnerDossier` (`tab>=6` → `dossierSections[tab-6]`) and a «مانده حساب» tab; no credit tab/ceiling UI/unknown state/history. D08A1 provides credit endpoints (planned). Customers routes are Owner-only.
- **Files:** `web/src/Customers.jsx` (convert tabs to keyed `{key,label}` preserving order/labels; insert `credit` «اعتبار مشتری» after `balances`; new `CreditDossier` component or `web/src/CreditDossier.jsx`; keep dossier section mapping key-based), `web/src/style.css`, `tests/e2e-real/02-credit-dossier.cjs`, `tests/GoldSettle.Tests/RealE2EFixture.cs` (synthetic customer/credit ceiling history only if needed), `tests/e2e/manifest.cjs` + supporting L1, `handoffs/D08AU.md`.
- **Data contract:** D08A1 `GET /api/customers/{id}/credit` (must include `version`; if missing coordinate additive read), `POST …/credit-ceiling/preview` and `/confirm` with `{AmountIrr, ExpectedVersion, Reason}`; toman input ×10 → IRR via BigInt; server authority. No score; null never 0/unlimited. Do not change `CustomerOwner` authz. Manager access note: do not add a manager customer path here.
- **Steps:**
  1. code_graph; inspect Customers tabs/render and `ui-customers.cjs`, `ui-partner-dossier.cjs`, `e2e/09-customers.cjs`.
  2. Keyed tabs refactor with identical labels/order + new «اعتبار مشتری»; verify dossier tabs still render correct sections.
  3. Implement spec §5: stat tiles (ceiling/consumed/remaining/source-as-of; null unknown tags + helper), unknown and over-ceiling banners, policy note (no score, MinimumCreditIrr separate, Kimia authoritative), set-ceiling form (validation, preview, approval via existing Customers `api()` modal flow → confirm), history `.r-table`, empty/loading/error/success/conflict.
  4. Q-03 remainder: display API source/asOf/unknownReason only; no reconciliation/as-of computation; note text allowed as in spec (no invented rule).
  5. Manifest/L1 controls additive; no label renames.
- **E2E (L3-real):** `tests/e2e-real/02-credit-dossier.cjs` — `E2E-D08AU-1` dossier shows ceiling/consumed/remaining/source from real API/PG; `E2E-D08AU-2` set ceiling via preview + real approval, persisted after reload; `E2E-D08AU-3` unknown source renders «نامشخص» never 0; `E2E-D08AU-4` role without access cannot open Customers; dark/mobile/no overflow.
- **Visual acceptance:** tiles/tags/notes per pack; tokens/Vazirmatn/RTL; no score tile; zero overflow; no console errors.
- **Commands/regression:** common; `dotnet test --filter "FullyQualifiedName~Credit"` + full suite if backend touched; L3-real; `ui-customers.cjs`, `ui-partner-dossier.cjs`, `e2e/09-customers.cjs`; graphify/check.
- **Rollback:** revert; no schema change in UI card.
- **Stop:** D08A1 not done; Q-03 remainder required beyond displaying API fields; keyed tab refactor breaks existing tab tests irreparably; adding manager access would require weakening customer authz.
- **Kickoff prompt:**
```
You are continuing GoldSettle on branch main. Task: D08AU — Credit dossier UI (screen S-03).
Read: AGENTS.md; tracker D08AU; task-breakdown D08AU/D08A1; docs/review/2026-12-23-ui-specs.md §5 (S-03); this plan §4; prototype.html?screen=credit (+pending,validation); mockup-b DESIGN-REFERENCE.md; web/src/Customers.jsx, PartnerDossier.jsx, style.css; tests/ui-customers.cjs, ui-partner-dossier.cjs, e2e/09-customers.cjs.
Verify D08A2 done, D08AU G0 quotes owner Q-17 approved 2026-12-24 (S-03), and no Q-03-remainder policy is invented. Run python scripts/code_graph.py first. Implement keyed tabs + «اعتبار مشتری» tab exactly per spec (unknown never 0/unlimited, no score, set ceiling preview+approval, history, states), additive manifest/L1 only. Do not change customer authorization.
Gates G1–G7 per plan; G3 tests/e2e-real/02-credit-dossier.cjs real browser→API→PG; full regression; graphify/check; handoff handoffs/D08AU.md; commit `<ID>` + push origin/main + verify remote SHA. Stop if gates/owner gates unmet. Report in Persian.
```

---

## 5. D08BU — Netting UI (S-04)

- **Design refs:** `prototype.html?screen=netting`; `boards.html?screen=netting`; spec §6.
- **Existing implementation & gaps:** no netting screen/rail item; D08B1 backend (planned) blocked on Q-12.
- **Files:** new `web/src/Netting.jsx`, `web/src/main.jsx` (nav `netting` «تهاتر مطالبات» after `customers`, render tab), `web/src/style.css`, `tests/e2e-real/03-netting.cjs`, `tests/GoldSettle.Tests/RealE2EFixture.cs` (synthetic netting data if needed), manifest/tab L1 updates, `handoffs/D08BU.md`.
- **Data contract:** D08B1 `GET /api/netting-proposals?customer=&status=` (required read shape in spec §6; adapt names if D08B1 differs), `GET /api/netting-proposals/{id}`, `POST /api/netting-proposals`, `POST …/{id}/agree|approve|apply`; agreement evidence fields **per owner Q-12 answer** — fill the pending subpanel in `ui-specs.md` §6 before coding; options/validations from server.
- **Steps:** code_graph; verify Q-12 answered + G0 approval; add nav; implement page head/metrics/proposals table/builder (eligible obligations with free/introduced/active/share inputs, counter select, totals, validation) / detail with status, agreement evidence (per Q-12), preserved obligations read-only table, «ثبت پیشنهاد»، «ثبت توافق»، «اعمال تهاتر» (approval modal, idempotent), states (loading/empty/error/validation/success/confirm/permission/conflict); manifest/L1; no auto-net/overpayment behavior.
- **E2E (L3-real):** `tests/e2e-real/03-netting.cjs` — `E2E-D08BU-1` builder free-portion math display + validation; `E2E-D08BU-2` propose→agree→approve→apply via real API/PG, rows preserved with netting ref; `E2E-D08BU-3` permission/empty/pending; dark/mobile/no overflow.
- **Visual acceptance:** per pack; tokens/RTL/Vazirmatn; no invented options/defaults.
- **Commands/regression:** common; netting backend filter (`NettingTests`) if backend touched; L3-real; affected UI/manifest; graphify/check.
- **Rollback:** revert commit; new file/nav only; no data migration.
- **Stop:** Q-12 unanswered; D08B1 not done; read-model shape ambiguous (coordinate, do not invent rules); approval/second-approval mismatch.
- **Kickoff prompt:**
```
You are continuing GoldSettle on branch main. Task: D08BU — Netting UI (screen S-04).
Read: AGENTS.md; tracker D08BU; task-breakdown D08BU/D08B1; docs/review/2026-12-23-ui-specs.md §6 (S-04); this plan §5; prototype.html?screen=netting; mockup-b DESIGN-REFERENCE.md; server/Netting.cs (if present); web/src/main.jsx nav/tabs; tests/e2e/manifest.cjs.
Verify D08B1 done, Q-12 answered and recorded (update spec §6 evidence fields accordingly) and D08BU G0 quotes owner Q-17 approved 2026-12-24 (S-04). Run python scripts/code_graph.py first. Implement new rail tab «تهاتر مطالبات», Netting.jsx per spec (free-portion only, introduced excluded, both-party agreement evidence per Q-12, independent approval, preserved rows, apply idempotent, states), manifest/L1 additive.
Gates G1–G7; G3 tests/e2e-real/03-netting.cjs real browser→API→PG; regression; graphify/check; handoffs/D08BU.md; commit `<ID>` + push + verify remote SHA. Stop if owner gate/rule missing. Report in Persian.
```

---

## 6. D05U — Multi-obligation shares UI (S-05)

- **Design refs:** `prototype.html?screen=shares` (`variant=validation`); `boards.html?screen=shares`; spec §7.
- **Existing implementation & gaps:** ReviewQueue detail (`main.jsx`) has `PostingReview`/`SplitReview`/fields/history/claim; no shares table/total validation; review item lacks shares.
- **Files:** `web/src/main.jsx` (ReviewQueue detail shares subpanel + styles class), `web/src/style.css`, `tests/e2e-real/04-multi-obligation-shares.cjs`, fixture if needed, manifest/L1, `handoffs/D05U.md`.
- **Data contract (additive read fields on review queue item):** `shares:[{obligationId, side, due, originalIrr, openIrr, shareIrr, status}]`, `sharesTotalIrr`/`sharesSumMatchesGross` (or compute display total; server validates posting). D05A1/D05A2 ownership; D05U adapts; posting action reuses existing posting command path (no second posting path).
- **Steps:** code_graph; inspect ReviewQueue/PostingReview/SplitReview, `tests/ui-payment-match.cjs`, `ui-payment-posting.cjs`, `ui-payment-split.cjs`, `ui-review.cjs`, e2e/06-reviews; add subpanel per spec §7 (4 stats incl. equality tag, mismatch `.error`, read-only shares `.r-table`, note one pair/gross/over-total split, «ثبت جفت سند و اعمال سهم‌ها» delegating existing posting flow, «ارجاع به بررسی» existing workflow), collapse/hide for single obligation; preserve all existing controls/history and names; states loading/empty/error/mismatch/confirm/success; manifest/L1 additive.
- **E2E (L3-real):** `tests/e2e-real/04-multi-obligation-shares.cjs` — `E2E-D05U-1` 3 shares from real API/PG render, total=gross; `E2E-D05U-2` posting once, balances reduce once (assert DB/API); `E2E-D05U-3` mismatch blocked; existing UI tests pass.
- **Visual acceptance:** per pack; tokens/RTL/dark/mobile; existing ReviewQueue layout preserved around subpanel.
- **Commands/regression:** common; L3-real; `ui-review`, `ui-payment-match`, `ui-payment-posting`, `ui-payment-split`; e2e/06-reviews L1; graphify/check.
- **Rollback:** revert commit.
- **Stop:** shares read model not provided by D05A1/D05A2 and would require inventing matching rules; existing review controls would need renaming.
- **Kickoff prompt:**
```
You are continuing GoldSettle on branch main. Task: D05U — Multi-obligation shares UI (screen S-05).
Read: AGENTS.md; tracker D05U; task-breakdown D05U/D05A1/D05A2; docs/review/2026-12-23-ui-specs.md §7 (S-05); this plan §6; prototype.html?screen=shares; mockup-b DESIGN-REFERENCE.md; web/src/main.jsx ReviewQueue/PostingReview/SplitReview; tests/ui-review.cjs, ui-payment-match.cjs, ui-payment-posting.cjs, ui-payment-split.cjs; e2e/06-reviews.cjs.
Verify D05A2 done and D05U G0 quotes owner Q-17 approved 2026-12-24 (S-05). Run python scripts/code_graph.py first. Add the read-only shares subpanel with total=gross validation and existing posting path delegation; preserve all existing controls/names; states per spec; manifest/L1 additive.
Gates G1–G7; G3 tests/e2e-real/04-multi-obligation-shares.cjs real browser→API→PG; regression; graphify/check; handoffs/D05U.md; commit `<ID>` + push + verify remote SHA. Report in Persian.
```

---

## 7. D02BU — Allocation preview/edit UI (S-06)

- **Design refs:** `prototype.html?screen=allocation` (`form` edit, `validation` conflict); `boards.html?screen=allocation`; spec §8.
- **Existing implementation & gaps:** `AllocationProposal` in `main.jsx`: method, «محاسبهٔ پیشنهاد», simple shares table, candidates, «ثبت رزرو»; missing criteria panel/version, editable shares, per-row validations/409, re-run free balances, remaining summary.
- **Files:** `web/src/main.jsx` (AllocationProposal rewrite/extend; preserve existing button names asserted by `tests/ui-allocations.cjs` — read that script first), `web/src/style.css`, `tests/e2e-real/05-allocation-preview.cjs`, manifest, `handoffs/D02BU.md`.
- **Data contract:** D02A/D02B2: settings endpoints `GET/POST /api/allocation/settings(/preview|/confirm)`; proposal `POST /api/receive-requests/{id}/allocation-proposal` (+`Rerun=true`), edit `POST …/allocation-proposal/edit` (`{PlanId, Versions, EditedShares[]}`), reservation existing `…/allocation-reservation`; DTO additions `criteriaVersion`, `reasons`, `planId`, `versions`, editable share fields, remaining/capacities. Use `request.limits` for limits (no Q-07 numbers invented; note pending in help only).
- **Steps:** code_graph; read `AllocationProposal` + `allocationReasons` + `ui-allocations.cjs`; implement criteria panel (view for permitted; manager edit preview/confirm approval per D02A), plan summary KV, conflict 409 banner + refresh, editable shares table with row validation + capacities/remaining + reason tags, actions («ویرایش دستی سهم‌ها/پایان ویرایش»، «ذخیرهٔ ویرایش»، «اجرای مجدد روی مانده‌های آزاد»، «ثبت رزرو»), states (loading/empty with candidate reasons/error/validation/conflict/success/permission), keep existing selectors (`محاسبهٔ پیشنهاد`, `ثبت رزرو`, details summary) where tests assert them; manifest additive.
- **E2E (L3-real):** `tests/e2e-real/05-allocation-preview.cjs` — `E2E-D02BU-1` preview reasons/capacities/version; `E2E-D02BU-2` edit valid + reserve via real API/PG; `E2E-D02BU-3` invalid share/409 blocked; `E2E-D02BU-4` re-run free balance preserves prior orders; `ui-allocations.cjs` passes.
- **Visual acceptance:** per pack; tokens/RTL/dark/mobile.
- **Commands/regression:** common; L3-real; `tests/ui-allocations.cjs`, `tests/ui-receive.cjs`; full backend suite (if backend touched); graphify/check.
- **Rollback:** revert commit.
- **Stop:** Q-07 numbers required (never invent); D02B2 contract missing; existing tests require renaming controls.
- **Kickoff prompt:**
```
You are continuing GoldSettle on branch main. Task: D02BU — Allocation preview/edit UI (screen S-06).
Read: AGENTS.md; tracker D02BU; task-breakdown D02BU/D02A/D02B1/D02B2; docs/review/2026-12-23-ui-specs.md §8 (S-06); this plan §7; prototype.html?screen=allocation (+form,validation); mockup-b DESIGN-REFERENCE.md; web/src/main.jsx AllocationProposal & allocationReasons; tests/ui-allocations.cjs, ui-receive.cjs.
Verify D02B2 done and D02BU G0 quotes owner Q-17 approved 2026-12-24 (S-06). Do not invent Q-07 numbers. Run python scripts/code_graph.py first. Implement per spec §8 preserving existing selectors/button names asserted by ui-allocations.cjs; states and validations; manifest additive.
Gates G1–G7; G3 tests/e2e-real/05-allocation-preview.cjs real browser→API→PG; regression; graphify/check; handoffs/D02BU.md; commit `<ID>` + push + verify remote SHA. Report in Persian.
```

---

## 8. D03U — Carry-over UI (S-07)

- **Design refs:** `prototype.html?screen=carryover`; `boards.html?screen=carryover`; spec §9.
- **Existing implementation & gaps:** `SettlementDay` (`main.jsx`) has close day, closed days, timing cases, extra ledger; no carry-over selection/preview UI.
- **Files:** `web/src/main.jsx` (CarryOver section inside SettlementDay; keep existing close-day UI/tests), `web/src/style.css`, `tests/e2e-real/06-carry-over.cjs`, manifest, `handoffs/D03U.md`.
- **Data contract:** D03A1/D03A2: `GET/POST /api/settlement-day/carry-over`, `POST /api/settlement-day/carry-over/{id}/preview|confirm`; read model day obligations `{obligationId, customer, side, originalIrr, openIrr, locked, lockReason?}`; toman input → IRR. Cutoff 18:00 fixed display unchanged.
- **Steps:** code_graph; read SettlementDay + `ui-settlement-day.cjs`; add section/tab «انتقال به روز بعد» with day selector, «نمایش تعهدات روز», obligations table (locked rows disabled+tokens, partial inputs Persian digits, validation 1..open), totals summary, reason input, «ذخیرهٔ انتخاب انتقال»، «پیش‌نمایش اجرای روز بعد»، «تأیید اجرای روز بعد» (confirm/approval per existing reserve flow), states (loading/empty/error/validation/success/confirm/permission/conflict), idempotent handling from server; preserve existing SettlementDay labels/controls and tests; manifest additive.
- **E2E (L3-real):** `tests/e2e-real/06-carry-over.cjs` — `E2E-D03U-1` full/partial selection totals + locked row; `E2E-D03U-2` save→preview→confirm via real API/PG, idempotent, no duplicate orders; `E2E-D03U-3` `ui-settlement-day.cjs` passes; dark/mobile.
- **Visual acceptance:** per pack; fixed cutoff note; tokens/RTL/dark/mobile.
- **Commands/regression:** common; L3-real; `ui-settlement-day.cjs`; e2e/07-settlement-timing L1; full backend suite if touched; graphify/check.
- **Rollback:** revert commit.
- **Stop:** D03A2 not done; lock semantics unclear (do not assume); cutoff/close behavior would change.
- **Kickoff prompt:**
```
You are continuing GoldSettle on branch main. Task: D03U — Carry-over UI (screen S-07).
Read: AGENTS.md; tracker D03U; task-breakdown D03U/D03A1/D03A2; docs/review/2026-12-23-ui-specs.md §9 (S-07); this plan §8; prototype.html?screen=carryover; mockup-b DESIGN-REFERENCE.md; web/src/main.jsx SettlementDay; tests/ui-settlement-day.cjs, tests/e2e/07-settlement-timing.cjs.
Verify D03A2 done and D03U G0 quotes owner Q-17 approved 2026-12-24 (S-07). Run python scripts/code_graph.py first. Add carry-over section inside SettlementDay per spec §9 (full/partial, locked, totals, preview/confirm, fixed 18:00); preserve existing controls/tests; manifest additive.
Gates G1–G7; G3 tests/e2e-real/06-carry-over.cjs real browser→API→PG; regression; graphify/check; handoffs/D03U.md; commit `<ID>` + push + verify remote SHA. Report in Persian.
```

---

## 9. D04U — Reallocation UI (S-08)

- **Design refs:** `prototype.html?screen=reallocation` (`pending` over-collection); `boards.html?screen=reallocation`; spec §10.
- **Existing implementation & gaps:** Orders tab lists orders with `InstructionActions`; no reallocation panel/links/over-collection display; D04A/D04B planned (Q-08 open).
- **Files:** `web/src/main.jsx` (Orders screen + ReallocationPanel; preserve existing order columns/actions/tests), `web/src/style.css`, `tests/e2e-real/07-reallocation.cjs`, manifest, `handoffs/D04U.md`.
- **Data contract:** D04A/B `GET/POST /api/orders/{id}/reallocation(/proposal|/confirm)`, proposal body `{remainingIrr, replacementPayer, reason, inFlightCheck:{confirmed, evidence}}`, read flags from server, `OverCollectionCase`; Q-08: role/evidence per owner answer — update spec §10 and evidence field label/requiredness before coding.
- **Steps:** code_graph; verify Q-08; read Orders/InstructionActions + `ui-instructions.cjs`, e2e/05-orders; add «جابه‌جایی» row action (server-permitted) opening panel (order header, 4 stats, over-collection alert, proposal form with remaining disabled/replacement select/reason/in-flight checkbox+evidence, «ثبت پیشنهاد»/«ذخیرهٔ پیش‌نویس», links/history timeline + expiry/late note), confirm via existing sensitive approval path, states (loading/empty/error/validation/success/confirm/permission/pending/over-collection/conflict); no auto-post of over-collection; manifest additive.
- **E2E (L3-real):** `tests/e2e-real/07-reallocation.cjs` — `E2E-D04U-1` proposal→confirm real API/PG link shown; `E2E-D04U-2` in-flight required; `E2E-D04U-3` over-collection flagged only; `E2E-D04U-4` unauthorized hidden; dark/mobile.
- **Visual acceptance:** per pack; tokens/RTL/dark/mobile.
- **Commands/regression:** common; L3-real; `ui-instructions.cjs`, e2e/05-orders L1; full suite if touched; graphify/check.
- **Rollback:** revert commit.
- **Stop:** Q-08 unanswered; D04B not done; authority/evidence would be invented.
- **Kickoff prompt:**
```
You are continuing GoldSettle on branch main. Task: D04U — Reallocation UI (screen S-08).
Read: AGENTS.md; tracker D04U; task-breakdown D04U/D04A/D04B; docs/review/2026-12-23-ui-specs.md §10 (S-08); this plan §9; prototype.html?screen=reallocation (+pending); mockup-b DESIGN-REFERENCE.md; web/src/main.jsx Orders/InstructionActions; tests/ui-instructions.cjs, tests/e2e/05-orders.cjs.
Verify D04B done, Q-08 answered/recorded and D04U G0 quotes owner Q-17 approved 2026-12-24 (S-08). Run python scripts/code_graph.py first. Implement reallocation panel per spec §10 using server permission flags and approved Q-08 fields only; preserve existing orders UI/tests; manifest additive.
Gates G1–G7; G3 tests/e2e-real/07-reallocation.cjs real browser→API→PG; regression; graphify/check; handoffs/D04U.md; commit `<ID>` + push + verify remote SHA. Report in Persian.
```

---

## 10. D06AU — Collection UI (S-09)

- **Design refs:** `prototype.html?screen=collection`; `boards.html?screen=collection`; spec §11.
- **Existing implementation & gaps:** `PostingReview` shows collection status + non-payment form; `PartnerDossier` shows collectionStatus; no collection confirmation/object/history panel; D06A1 planned (Q-09 open).
- **Files:** `web/src/main.jsx` (ReviewQueue detail `CollectionPanel`; keep existing PostingReview/non-payment behavior unless D06A1 explicitly supersedes — read `ui-payment-posting.cjs` and payment tests), `web/src/style.css`, `tests/e2e-real/08-collection.cjs`, manifest, `handoffs/D06AU.md`.
- **Data contract:** D06A1 `GET/POST /api/payments/{paymentId}/collection`; `CollectionRecord` statuses; payload per Q-09-approved contract (evidence/role/objection period); append-only; no financial effect re-application. Update spec §11 placeholders with Q-09 answer before coding.
- **Steps:** code_graph; verify Q-09 + D06A1; read ReviewQueue/PostingReview + payment tests; add subpanel `aria-label="وصول بانکی"` with independence note, 4 stats, evidence+note form, role-aware buttons from server flags («ثبت وصول تأییدشده»، «ثبت اعتراض»، «گزارش عدم وصول»، correction if supported), history timeline; states (loading/empty/error/validation/success/confirm/permission/pending/conflict); preserve existing controls/names; no second financial posting path; manifest additive.
- **E2E (L3-real):** `tests/e2e-real/08-collection.cjs` — `E2E-D06AU-1` confirm collection real API/PG; balances/postings unchanged; `E2E-D06AU-2` object/report per Q-09; `E2E-D06AU-3` unauthorized hidden; existing S18B/S22 UI tests pass; dark/mobile.
- **Visual acceptance:** per pack; independence note; tokens/RTL/dark/mobile.
- **Commands/regression:** common; L3-real; `ui-payment-posting.cjs`, `ui-payment-match.cjs`, `ui-payment-split.cjs`, `ui-review.cjs`; e2e/06-reviews L1; full suite if touched; graphify/check.
- **Rollback:** revert commit.
- **Stop:** Q-09 unanswered; D06A1 not done; would require changing existing non-payment/correction behavior beyond D06A1 contract.
- **Kickoff prompt:**
```
You are continuing GoldSettle on branch main. Task: D06AU — Collection UI (screen S-09).
Read: AGENTS.md; tracker D06AU; task-breakdown D06AU/D06A1; docs/review/2026-12-23-ui-specs.md §11 (S-09); this plan §10; prototype.html?screen=collection; mockup-b DESIGN-REFERENCE.md; web/src/main.jsx ReviewQueue/PostingReview; tests/ui-payment-posting.cjs, ui-payment-match.cjs, ui-payment-split.cjs, ui-review.cjs; e2e/06-reviews.cjs.
Verify D06A1 done, Q-09 answered/recorded and D06AU G0 quotes owner Q-17 approved 2026-12-24 (S-09). Run python scripts/code_graph.py first. Add collection panel per spec §11 (independent bank collection, no second financial effect, role-aware controls from server flags, history, states); preserve existing controls; manifest additive.
Gates G1–G7; G3 tests/e2e-real/08-collection.cjs real browser→API→PG; regression; graphify/check; handoffs/D06AU.md; commit `<ID>` + push + verify remote SHA. Report in Persian.
```

---

## 11. D06BU — Surplus disposition UI (S-10)

- **Design refs:** `prototype.html?screen=surplus` (`form`/`validation`); `boards.html?screen=surplus`; spec §12.
- **Existing implementation & gaps:** `SplitReview` shows split proposals and ordinary/extra portions; no disposition options/preview/apply/audit; D06B1 planned (Q-10 open).
- **Files:** `web/src/main.jsx` (Surplus disposition subpanel in ReviewQueue/SplitReview area), `web/src/style.css`, `tests/e2e-real/09-surplus-disposition.cjs`, manifest, `handoffs/D06BU.md`.
- **Data contract:** D06B1 `POST /api/payment-splits/{paymentId}/disposition/preview|confirm` (+ apply per D06B1), read model `surplus:{amountIrr, options:[{key,title,description}], status, version, history}`; options only from server/owner Q-10 answer — update spec §12 before coding; no auto-net/auto-offset.
- **Steps:** code_graph; verify Q-10 + D06B1; read SplitReview + `ui-payment-split.cjs`, `ui-payment-posting.cjs`; add surplus subpanel (summary, no-auto-net note, radio option cards from server, target fields per option, evidence/reason, final ref, preview/confirm/apply, audit timeline), states (loading/empty/error/validation/success/confirm/permission/pending/conflict), preserve existing SplitReview controls/tests; manifest additive.
- **E2E (L3-real):** `tests/e2e-real/09-surplus-disposition.cjs` — `E2E-D06BU-1` preview→confirm→apply real API/PG with audit/final ref; `E2E-D06BU-2` no auto-net (other obligations unchanged); `E2E-D06BU-3` unauthorized hidden; existing split UI tests pass.
- **Visual acceptance:** per pack; tokens/RTL/dark/mobile.
- **Commands/regression:** common; L3-real; `ui-payment-split.cjs`, `ui-payment-posting.cjs`, `ui-payment-match.cjs`; e2e/06-reviews L1; full suite if touched; graphify/check.
- **Rollback:** revert commit.
- **Stop:** Q-10 unanswered; D06B1 not done; options/authority would be invented; auto-offset temptation → never.
- **Kickoff prompt:**
```
You are continuing GoldSettle on branch main. Task: D06BU — Surplus disposition UI (screen S-10).
Read: AGENTS.md; tracker D06BU; task-breakdown D06BU/D06B1; docs/review/2026-12-23-ui-specs.md §12 (S-10); this plan §11; prototype.html?screen=surplus (+form,validation); mockup-b DESIGN-REFERENCE.md; web/src/main.jsx SplitReview; tests/ui-payment-split.cjs, ui-payment-posting.cjs; e2e/06-reviews.cjs.
Verify D06B1 done, Q-10 answered/recorded and D06BU G0 quotes owner Q-17 approved 2026-12-24 (S-10). Run python scripts/code_graph.py first. Add surplus disposition panel per spec §12 (server options only, evidence/reason, preview, independent approval, apply, audit, no auto-net); preserve existing split controls/tests; manifest additive.
Gates G1–G7; G3 tests/e2e-real/09-surplus-disposition.cjs real browser→API→PG; regression; graphify/check; handoffs/D06BU.md; commit `<ID>` + push + verify remote SHA. Report in Persian.
```

---

## 12. D07U — Masking policy UI (S-11)

- **Design refs:** `prototype.html?screen=masking` (`empty`); `boards.html?screen=masking`; spec §13.
- **Existing implementation & gaps:** ManagerDashboard has policy commands + report; no masking panel/preview; D07A planned (Q-11 open).
- **Files:** `web/src/ManagerDashboard.jsx` (owner-only MaskingPolicy panel), `web/src/style.css`, `tests/e2e-real/40-masking-policy.cjs`, manifest, `handoffs/D07U.md`.
- **Data contract:** D07A `GET/PUT /api/settings/summary-masking` (+approval); read `{version, policyKey, policies[], active, preview:{fields[], originalUnchanged}, history}`; preview from server only; six-field allowlist C-01 unchanged; Q-11 answer determines policy options/labels; update spec §13 before coding.
- **Steps:** code_graph; verify Q-11 + D07A; read ManagerDashboard + `ui-manager-dashboard.cjs`, `ui-manager-reports.cjs`; add owner-only panel «سیاست نقاب‌گذاری خلاصه» (policy select from server, approval via existing manager approval pattern for settings (`request`/panelRequest) or `.cm-approval` as appropriate per ManagerDashboard patterns — read how policy confirm works), preview telegram-like message card + original-unchanged tags, history table; states (loading/empty/error/validation/success/confirm/permission/pending); non-owner never renders; manifest additive.
- **E2E (L3-real):** `tests/e2e-real/40-masking-policy.cjs` — `E2E-D07U-1` owner changes policy via real approval, preview server text; `E2E-D07U-2` original evidence unchanged; `E2E-D07U-3` non-owner no panel/action; recipient summary no debtor identity/cumulative.
- **Visual acceptance:** per pack; tokens/RTL/dark/mobile.
- **Commands/regression:** common; L3-real; `ui-manager-dashboard.cjs`, `ui-manager-reports.cjs`, e2e/10-manager-dashboard L1; full suite if touched; graphify/check.
- **Rollback:** revert commit.
- **Stop:** Q-11 unanswered; D07A not done; would add cumulative/remaining (C-01) or debtor identity.
- **Kickoff prompt:**
```
You are continuing GoldSettle on branch main. Task: D07U — Masking policy UI (screen S-11).
Read: AGENTS.md; tracker D07U; task-breakdown D07U/D07A; docs/review/2026-12-23-ui-specs.md §13 (S-11); this plan §12; prototype.html?screen=masking; mockup-b DESIGN-REFERENCE.md; web/src/ManagerDashboard.jsx; tests/ui-manager-dashboard.cjs, ui-manager-reports.cjs.
Verify D07A done, Q-11 answered/recorded and D07U G0 quotes owner Q-17 approved 2026-12-24 (S-11). Run python scripts/code_graph.py first. Add owner-only masking panel + server-provided preview per spec §13 (six fields only, original untouched, approval, history, states); preserve existing manager dashboard; manifest additive.
Gates G1–G7; G3 tests/e2e-real/40-masking-policy.cjs real browser→API→PG; regression; graphify/check; handoffs/D07U.md; commit `<ID>` + push + verify remote SHA. Report in Persian.
```

---

## 13. D09U — Authority & queue UI (S-12)

- **Design refs:** `prototype.html?screen=authority` (`empty`/`form` demo-labelled); `boards.html?screen=authority`; spec §14.
- **Existing implementation & gaps:** ReviewQueue has claim/transfer/release/review actions; no authority settings screen/rail item, no long-stop warning; D09A/D09B planned (Q-14 open; sample table NOT approved).
- **Files:** new `web/src/AuthorityQueue.jsx` (or in `main.jsx`), `web/src/main.jsx` (nav `authority` «اختیارات و صف» after `dashboard` for owner; manager state-null branch renders same component; ReviewQueue long-stop warning tags), `web/src/style.css`, `tests/e2e-real/41-authority-queue.cjs`, manifest/tab L1, `handoffs/D09U.md`.
- **Data contract:** D09A `GET/POST /api/authority/rules` + `preview|confirm`; D09B long-stop settings endpoints; read flags/queue warnings `{longStop:{thresholdMinutes, warned, escalatedTo, claimedAt, ageMinutes}}`; roles limited to existing StaffRole names; no default numbers. Q-14 answer determines fields/options; update spec §14 before coding.
- **Steps:** code_graph; verify Q-14 + D09A/D09B; read ReviewQueue/claim flows + manager shell + `ui-review.cjs`, `e2e/06-reviews`, `e2e/10-manager-dashboard`; add nav tab/owner + manager branch panel; implement sections «سقف‌های اختیار» (empty-first; add/edit rows via owner input, preview, independent approval), «هشدار مهلت صف (Long-stop)» (minutes, escalation target, enable; approval; preview table), ReviewQueue long-stop warning tag/text (no ownership change); states (loading/empty/error/validation/success/confirm/permission/pending/conflict); manifest/tab L1 additive; no invented roles/numbers.
- **E2E (L3-real):** `tests/e2e-real/41-authority-queue.cjs` — `E2E-D09U-1` owner configures rule + long-stop via real approval, persisted; `E2E-D09U-2` queue warning visible past threshold; `E2E-D09U-3` manager access if permitted + non-authorized hidden; empty state; dark/mobile/no overflow.
- **Visual acceptance:** per pack; tokens/RTL/dark/mobile; no hardcoded sample values.
- **Commands/regression:** common; L3-real; `ui-review.cjs`, `e2e/06-reviews`, `e2e/10-manager-dashboard`; full suite if touched; graphify/check.
- **Rollback:** revert commit; new files/nav only.
- **Stop:** Q-14 unanswered; D09A/D09B not done; sample authority table used as default (prohibited); warning would change claim ownership.
- **Kickoff prompt:**
```
You are continuing GoldSettle on branch main. Task: D09U — Authority & queue UI (screen S-12).
Read: AGENTS.md; tracker D09U; task-breakdown D09U/D09A/D09B; docs/review/2026-12-23-ui-specs.md §14 (S-12); this plan §13; prototype.html?screen=authority (+empty,form); mockup-b DESIGN-REFERENCE.md; web/src/main.jsx ReviewQueue & manager branch; tests/ui-review.cjs, e2e/06-reviews.cjs, e2e/10-manager-dashboard.cjs.
Verify D09A/D09B done, Q-14 answered/recorded (never the unapproved sample table) and D09U G0 quotes owner Q-17 approved 2026-12-24 (S-12). Run python scripts/code_graph.py first. Add «اختیارات و صف» (owner rail + manager branch), authority rules & long-stop settings with server/owner-entered values only, ReviewQueue long-stop warning display, states per spec, manifest/tab L1 additive.
Gates G1–G7; G3 tests/e2e-real/41-authority-queue.cjs real browser→API→PG; regression; graphify/check; handoffs/D09U.md; commit `<ID>` + push + verify remote SHA. Report in Persian.
```

---

## 14. D01DU — Post-approval trade amendment/cancel UI (S-13 · new card) — **RETIRED / DEFERRED by Q-05 approved 2026-12-24 (design history only; do not implement)**

- **Design refs (history only):** `prototype.html?screen=trade-amendment` (retired); `boards.html?screen=trade-amendment` (retired); `ui-specs.md` §15. Q-17 S-13 design approval (2026-12-24) is retained as history.
- **Status:** **deferred — retired by Q-05 approved 2026-12-24** (`OWNER-DECISIONS.md` §H): once a trade is approved it is final and immutable; no post-approval amendment or cancellation is permitted. Do not implement this card or screen S-13; do not create `tests/e2e-real/16-trade-amendment.cjs`. The prior draft steps (amendment/cancel panel, linked obligation/order/posting, active-allocation lock, independent approval chain) are permanently withdrawn and retained only as history.
- **Disposition:** UI E2E proving an approved trade cannot be edited or cancelled is folded into `D01U` as `E2E-D01U-7` (S-02 final/immutable notice, no edit/amend/cancel/delete controls, draft edit/reject and pending approve/reject preserved); API enforcement and E2E are `D01D` (`E2E-D01D-1…6`, blocked-prereq on `D01C` only; Q-23 approved 2026-12-25).
- **Re-open condition:** only a written owner reversal of Q-05; then re-plan from scratch.
- **Stop:** Q-05 approved — retired; do not implement.
- **Kickoff prompt:** none — this card must not be selected or started.

## 15. Tracker and roadmap integration (performed in this planning session)

- Added tasks **`D01U`** and **`D01DU`** to `docs/review/2026-12-23-task-tracker.json` (rev 3.4): `D01U` after `D01C` (dependsOn `["D01C","E01"]`, status `blocked-owner` pending Q-17); `D01DU` after `D01D` (dependsOn `["D01D","E01"]`, status `blocked-owner` pending Q-05 + Q-17). `E02.dependsOn` extended with `D01U` and `D08AU` (matches replan table and the UI journey).
- Each UI task entry gets a `designRef` field pointing to its `ui-specs.md` section and prototype screen; existing `dependsOn`, `ownerGate`, statuses and all historical evidence are preserved. Counts after integration: 68 tasks — done 7 / ready 9 / blocked-owner 34 / blocked-prereq 8 / blocked-external 1 / deferred 9. No UI card changes from `blocked-owner` to `ready` in this session: **Q-17 approvals remain pending.** *(Historical rev 3.4 note; Q-17 approved 2026-12-24; Q-05 approved 2026-12-24 — `D01DU`/S-13 retired/deferred, `D01D` re-scoped to API immutability enforcement, tracker rev 3.7.)*
- Updated companion docs: consolidated replan rev 3.4 (new cards, table rows, UI approval section), task-breakdown rev 3.4 (new cards + references to this spec/plan), decision-list Q-17 row (spec delivered; approval still open), kickoff prompt rev 3.4 (new cards + Q-17 pending), requirements traceability note, AGENTS pointer to the design pack/spec/plan. No decision, acceptance evidence, historical tracker or application/test file was changed.

## 16. Session gate checklist before any UI card runs

1. Owner approves screen code(s) in `ui-specs.md` §18 and tracker `G0` quotes it.
2. Backend card(s) for that UI are `done` (see §1 table).
3. Any open owner rule on that screen is answered and copied into `ui-specs.md` (remove placeholders before coding).
4. Fresh session runs `python scripts/code_graph.py`, implements one card, executes all gates (`G1`–`G7`), pushes `origin/main`, verifies remote SHA, updates `handoffs/<ID>.md`, and stops.
