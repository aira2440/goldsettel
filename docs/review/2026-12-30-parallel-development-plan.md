# GoldSettle — Revised Parallel Execution Plan (revision 4.8, APPROVED WITH CONDITIONS 2026-12-30 — applied)

**Status:** **APPROVED WITH PROPOSED CONDITIONS and APPLIED 2026-12-30** — owner Alireza, 2026-12-30 21:53 Tehran, reply «تأیید با شروط پیشنهادی» (OWNER-DECISIONS §AA). The tracker amendment (`docs/review/2026-12-30-rev4.8-parallel-tracker-amendment.json`) is APPLIED as tracker **revision 4.8** (125 tasks; next eligible **V10**); the old OCR rev-2 amendment remains SUPERSEDED (never applied separately). **Documentation/planning only:** the approval is to reconcile, apply and publish the planning amendment — no implementation, no activation, no private receipt transfer, no paid model call. **Approved conditions (binding):** max 3 development sessions; every development card Claude Sonnet 5.6 Medium, Opus only as planner; **V10 concurrency checker is first and until V10 is merged no parallel development is permitted**; after V10, 2 heavy lanes + an optional third light/OCR lane only when dependencies, exclusive resource locks, isolated worktrees, ports, per-task DBs/evidence and workstation capacity are verified; no unsafe concurrent launch and no weakening of G0–G7; Telegram chain kept through V09/E07 then OCR priority; independent OCR preparatory work only under the approved guards; 26–30 working days is an estimate requiring actual measurement, not guaranteed; **Q-A and P-1..P-8 are evaluation/benchmark targets only** (not authorization for real auto-payment, not replacement of binding acceptance requirements); original S25 capacity waiver for load acceptance kept; no new binding accuracy/latency/coverage/cold-start/resource/queue/calibration threshold inferred; zero critical errors; zero false auto-approvals; 3,000 unique payment locked validation; strict min-calibrated confidence > manager threshold; all hard blockers; feature flag OFF until a separate acceptance/activation decision; derived-only 30-day retention; no paid provider or external receipt transfer unless separately approved; D13 implemented once (D13A/D13B), OCR-12 integration-only.
**Model constraint (owner 2026-12-30, third instruction):** every development card is designed for **Claude Sonnet 5.6 (`claude-sonnet-5-6`), effort `medium`** in one focused session; **no card exceeds 1.5 person-days** — the eight 2.0-day cards were split (D02B1→A/B; D13→A/B; OCR-06, OCR-07, OCR-09, OCR-10, OCR-13, OCR-16→A/B); every card has a self-contained kickoff prompt in `docs/review/2026-12-30-rev4.8-kickoff-prompts.md`; no Opus-assigned development cards (Opus is planner only). **Base at application:** verified commit `ef4a29daa7df777755776eecabc77504d124ca17` (tracker rev 4.7 with C11G done: 46 done, 12 ready, 19 blocked-prereq, 1 blocked-external, 21 deferred). Revision 4.8 applied: **125 tasks — done 46, ready 16 (V10, C11H, C11I, C11J, V09, OCR-01, OCR-02, OCR-03, D05U, D08A1, D02A, D03A1, D06A1, D06B1, D07A, D09B), blocked-prereq 42 (OCR-04 reconciled on OCR-01), blocked-external 1 (D10), deferred 20; next eligible V10**.
**Companion docs:** `docs/review/2026-12-30-ocr-receipt-reading-service-plan.md` (OCR requirements/contract/benchmark), `docs/review/2026-12-30-rev4.8-parallel-tracker-amendment.json` (APPLIED amendment record), `OWNER-DECISIONS.md` §X (OQ-1…OQ-9), §Y (2026-12-30 approvals), §Z (model/sizing instruction) and **§AA (this approval with conditions)**.

---

## 1. Owner decisions incorporated (2026-12-30, second instruction)

| # | Decision | Effect in this plan |
|---|---|---|
| 1 | **OQ-7a APPROVED** — 30-day DB retention applies to **derived OCR artifacts only**; original financial evidence, settlement records, mandatory audit history keep approved retention rules. | OCR-MUST-34/OCR-NO-14, OCR-14 unchanged in scope; conflict closed; §2. |
| 2 | **Auto-approval rule APPROVED** — aggregate confidence = **minimum calibrated confidence across all applicable critical fields**; auto-approval only when confidence is **strictly greater** than manager-configured threshold **and** all mandatory financial/receipt validations pass; equality or any hard blocker → manual review; feature stays disabled for live activation until acceptance. | §1.1; D13 implementation; OCR-13 acceptance; no live activation. |
| 3 | **P-1…P-8** — reconcile each proposed numeric target with original product requirements, name measurement method and acceptance dataset, and present unsupported targets separately for final approval; no invented/silently relaxed requirements. | §2 reconciliation table; remaining unsupported targets → §12. |
| 4 | **OCR-12 / D13 reconciliation** — automatic payment approval implemented **once**; separate implementation, integration, acceptance. | D13 = implementation; OCR-12 = integration/wiring; OCR-13 = acceptance tests; OCR-17 = final integrated acceptance; no duplicate decision logic. |
| 5 | **Full-backlog parallel replan** — every remaining task (not only OCR) analysed for real dependencies/file ownership, split/classified, organized in waves with worktrees/DBs/ports/evidence; serialize conflicting schema/merge/tracker/fixtures; estimates for 1/2/3 lanes; recommend lane count on workstation evidence. | §3–§9; amendment covers all 33 active remaining GoldSettle cards + 17 OCR cards + V10. |
| 6 | **Preserve** Telegram chain through E07, OCR priority immediately after E07, completed tasks, external blockers, deferred scope; preparatory OCR only where independence is demonstrated. | §3–§5 unchanged order/gates; prep OCR-01…04 + V10 are independent. |
| 7 | **Mandatory concurrency safety rule (owner instruction)** — before starting any task, verify concurrency safety against latest dependency state, active sessions, file ownership, DB/schema changes, shared resources and integration gates; refuse to start concurrently if unsafe, record the blocker, wait until conflicting task is done with verified evidence; mark SEQUENTIAL/EXCLUSIVE; enforce at runtime; default sequential; never bypass dependency or weaken tests. | §4.1–§4.3; recorded in `AGENTS.md`, kickoff prompt and amendment; runtime gate card **V10**. |

### 1.0 Model and task-sizing constraint (owner instruction 2026-12-30)
- Every development card across the remaining GoldSettle backlog is designed for **Claude Sonnet 5.6 (`claude-sonnet-5-6`), effort `medium`**; no Opus-assigned card; no card estimated above **1.5 person-days** — split list in §6.3.
- Each card has a self-contained kickoff prompt (common preamble + per-card scope/files/contracts/deps/steps/acceptance/verification/evidence) in `docs/review/2026-12-30-rev4.8-kickoff-prompts.md`; amendment records `recommendedModel=claude-sonnet-5-6`, `effort=medium` on every card.
- Architectural ambiguities are resolved here (D13/OCR-12 split, confidence aggregation/equality/hard blockers, retention scope OQ-7a, P-1…P-8 reconciliation, wave/lock ownership) — cards stop and report on any conflict instead of deciding policy.

### 1.1 Approved confidence/auto-approval rule (exact)
- Critical-field set: amount (IRR) + unit; approved tracking identifier (or approved substitute); bank/method/form/version/template; bank date/time where timing rules require; status; depositor **presence** (value is never auto-filled — missing depositor is a hard blocker requiring human confirmation, S10/AC14).
- `criticalConfidence = min(calibratedConfidence(f) for f in applicable critical fields)` (no averaging/multiplication).
- Auto-approval eligible ⇔ `criticalConfidence > threshold` (strict; equality → manual review) **and** policy explicitly configured by manager (no default) **and** every mandatory validation passes (S17 `CheckPaymentMatch`, S10 guards, duplication, timing/18:00 cutoff, eligibility, release state, positive amount, capacity) **and** no hard blocker.
- Hard blockers regardless of confidence: unreadable mandatory field; any `conflict`/`uncertain`; duplicate; unsupported/invalid receipt or unlisted bank/form/version; unmapped form without approved substitute; missing depositor; failed financial validation; missing rule/policy; OCR service unavailable/timeout; ambiguous multi-receipt segmentation.
- Confidence is calibrated on the tune split and evaluated separately from measured accuracy; OCR confidence is **never** proof of bank collection; posting/read-back/reconciliation/idempotency/audit rules unchanged; feature flag **off**; verification with synthetic/mock flows only.

### 1.2 OCR-12 / D13 responsibility split (single implementation)
| Card | Responsibility | Depends on | Files owned |
|---|---|---|---|
| **D13A + D13B** (D13 replaced; both `blocked-prereq`; implementation once) | **Implementation**: auto-approval policy + decision engine (threshold application, min aggregation, strict `>`, hard blockers, system-actor transition through existing `ReviewQueue`/`PaymentMatching` claim path, audit with actor/policy/reading versions, feature flag default off). No OCR-service internals. | D13A: `D05A2`, `D02B2`, `OCR-06B`, `OCR-11`; D13B: `D13A` | `server/ReviewQueue.cs`, `server/PaymentMatching.cs`, `server/ManagerPolicies.cs`, `server/Program.cs`, `server/Authorization.cs` (+ store projections), `tests/GoldSettle.Tests/AutoApprovalTests.cs` |
| **OCR-12** | **Integration/wiring**: OCR-service client → GoldSettle reading ingestion → policy evaluation call → manual fallback; configuration/feature flag plumbing; integration tests with fake OCR service. **No decision logic** (calls D13B). | `D13B`, `OCR-06B`, `OCR-11` | `server/OcrClient.cs` (new), `server/Program.cs` wiring diff (coordination), `tests/GoldSettle.Tests/OcrIntegrationTests.cs`, `tests/e2e-real/` seed additive |
| **OCR-13A + OCR-13B** | **Acceptance**: safety matrix + L3-real E2E with synthetic/mock financial flows (hard blockers, equality-at-threshold, min aggregation, threshold change mid-flight, duplicates, pending PAYA/SATNA semantics, read-back/reconciliation, no proof-of-collection claim, flag off = manual only). | OCR-13A: `OCR-12`; OCR-13B: `OCR-13A` | `tests/e2e-real/46-auto-approval-safety.cjs` (new), `tests/GoldSettle.Tests/AutoApprovalSafetyTests.cs` (acceptance-only; no production code) |
| **OCR-17** | **Final integrated acceptance** + 3,000-unique-payment evaluation readiness + collection-gap report + D13 activation checklist (owner gate). | `OCR-08`, `OCR-09B`, `OCR-10B`, `OCR-11`, `OCR-12`, `OCR-13B`, `OCR-14`, `OCR-15`, `OCR-16B` | `tests/e2e-real/47-ocr-integrated.cjs`, report (local/aggregate) |

---

## 2. P-1…P-8 reconciliation (owner decision #3)

Method: each proposal compared with the original product requirement text; "Documented" = explicit product/owner-approved source; "Mapping/unsupported" = not stated in product docs → remains a **separate final-approval item** (§12), not binding. Measurement method and acceptance dataset are stated for every row. Acceptance dataset for accuracy/coverage metrics = independently double-labeled, payment-group-split locked test set (final: ≥3,000 unique payments, OQ-1; early: existing corpus tune/test with the same protocol). No requirement is relaxed.

| ID | Proposal (rev 2) | Original requirement (source) | Reconciles? | Measurement method | Acceptance dataset | Status after reconciliation |
|---|---|---|---|---|---|---|
| P-1 | Critical-field exact accuracy ≥99.5 % (95 % CI ≥99.0 %), 0 false auto-approvals | S11 §5: exact tracking-string match, value/unit errors, false acceptance, low-quality strata, no synthetic as field performance; C-11/S25 §5.6: zero critical errors / critical financial error blocks release; **no numeric accuracy % anywhere** | Zero-false-accept gate = documented; percentage & CI = **unsupported extra** | S11-style exact match per field/stratum on locked test split (wrong digit = failure); false auto-approval count via D13/OCR-13 replay on labeled readings; Wilson 95 % CI reported | Locked test split; final ≥3,000 unique payments (OQ-1); early corpus as exploratory only | Split: **0 false auto-approvals** binding (documented); **99.5 %/CI** → unsupported proposal, final approval §12 |
| P-2 | Fast-path p95 ≤10 s/slip; end-to-end p95 (queue+read+≤1 second pass) ≤60 s | S11 §3: p95 **including queue** with denominator; S25 §5.5 / C-11: “p95 targets of 10s/60s”/“<10 s/<60 s” — **deferred/unverified**, and which applies to which stage is unspecified | Latency targets documented but waived + mapping ambiguous | p50/p95 of measured timings (`queuedMs+readMs` included; second pass included; denominator n recorded); separate read-only fast-path p95 | Benchmark run on target hardware; corpus test split + concurrency burst simulation | Mapping **10 s fast path / 60 s end-to-end** = proposed interpretation → final approval §12; targets remain deferred/unverified until owner reactivates (D14) |
| P-3 | Usable coverage ≥80 % on clear digital receipts; auto-approval rate ≥80 % above threshold with zero blockers | C-11/Ch 17: “≥80 % auto-post”; S25 §5.5 historical; **usable-coverage 80 % on clear digital** not stated | Auto-post 80 % documented (deferred); usable-coverage figure **unsupported** | Auto-approval rate = auto-approved payments / eligible receipts under configured policy; usable coverage = slips with all critical fields exact & no conflict / slips labeled; stratified by quality/bank | Final ≥3,000 payment test set; early corpus exploratory | Auto-post 80 % → documented but **deferred** (needs owner reactivation); clear-digital coverage 80 % → unsupported proposal §12 |
| P-4 | Cold start ≤60 s after service/model restart | None in product docs (only S11 p95 incl. queue + S25 resource-cost note) | **Unsupported** | Stop service/unload model → first receipt read wall time, repeated ≥5 times, median/max | Hardware benchmark on target workstation | Separate final approval §12 |
| P-5 | Peak RSS ≤1 GB/worker; VRAM within 4 GB GPU | S25 §5.5: “resource-cost estimates” documented as deferred; no numeric bounds | **Unsupported numeric** | OS/process RSS, GPU VRAM sampling during benchmark + concurrency burst; report per engine/pass | Target hardware benchmark (identical locked data) | Separate final approval §12 |
| P-6 | External/paid provider per-receipt budget requires owner approval | S11 §3: cost recorded; OQ-6: costs documented + approval before paid usage; **no numeric cap** | Governance requirement documented; numeric cap unsupported | Cost accounting from provider pricing (when approved) + local wall-time cost proxy; recorded per run | Only after provider governance gate approved; otherwise excluded | Governance binding; numeric cap §12 |
| P-7 | Bounded queue (example 500 jobs), 1 in-flight job/attachment, 1 second-pass | OQ-3/OQ-5: bounded queue/backpressure & hard blockers are design requirements; **numbers not stated** | Design intention documented; numbers **unsupported** | Backpressure tests at configured limit; queue depth/job age under burst; saturation latency | Resilience benchmark harness (OCR-15) + synthetic burst | Numbers §12 |
| P-8 | Calibration ECE ≤5 % per confidence bin (n ≥50), report-only | OQ-5: calibrated confidence ≠ measured accuracy; no tolerance stated | **Unsupported** | Reliability diagram, ECE/Brier per engine/config/stratum on tune split; evaluated on test split | Tune split calibration + locked test evaluation | Report-only; tolerance §12 |

Documented targets retained with their existing status: zero critical errors (binding); volume 1,000 groups / 5,000 receipts/day; concurrency ≥20 parallel; pre-close burst; baseline 100+/500+ daily; 18:00 Tehran cutoff; 3,000 unique payments final acceptance; 30-day derived-artifact retention (OQ-7a). The S25 waiver/deferral status of C-11 targets is preserved per owner decision #6 (no silent reactivation meant to invent a requirement; reactivation is an explicit owner question Q-A).

---

## 3. Full-project dependency DAG (active remaining work)

Scope at approval (2026-12-30, after C11G done): **59 active cards** = 31 existing active GoldSettle cards unchanged + `D02B1A`/`D02B1B` (replacing D02B1) + `D13A`/`D13B` (replacing D13) + 23 OCR cards (OCR-01…17 with six 2.0-day cards split A/B: OCR-06, 07, 09, 10, 13, 16) + new **V10** concurrency gate. Total person-days 62.5 (unchanged by splits) — estimates requiring actual measurement. Excluded: 20 remaining deferred cards (incl. retired D04A/B/U, D09A, auth redesign, PA1–3, S26B, D14, D12 …) and 1 blocked-external `D10` (unchanged). Completed MVP cards S09/S11/S17/S25 remain frozen. **Owner condition (2026-12-30 §AA): V10 is first; until V10 is merged no parallel development (single sequential session only).**

### 3.1 Dependency edges (technical/business/data only)
- **Telegram/access:** `C11G`, `C11H`, `C11I`, `C11J`, `V09` → `E07` (existing deps C11U3, C11U4, E01, C11F done).
- **Credit:** `D08A1` → `D08A2` → {`D08AU`, `E02`, `E03`}; `D08A1` → `D08B1` → `D08BU`; `D08AU` → `E02`.
- **Allocation/carry-over:** `D02A` → `D02B1A` → `D02B1B` → `D02B2` → {`D02BU`, `D03A2`}; `D03A1` → `D03A2` (needs `D02B1B`) → `D03U`; `D02B2`+`D03A2`+`D02BU`+`D03U` → `E04`.
- **Collection/summary/queue:** `D06A1` → `D06AU`; `D06B1` → `D06BU`; `D07A` → `D07U`; `D09B` → `D09U`; `D05U` (no deps); {`D05U`,`D06AU`,`D06BU`,`D07U`} → `E05`; {`D09B`,`D09U`} → `E06`.
- **OCR prep:** `OCR-01` → `OCR-04` (OCR-04 blocked-prereq on OCR-01); `OCR-03` (independent); `OCR-02` (independent); `OCR-01/02/03` → `OCR-16A`; `OCR-03`+`OCR-04` → `OCR-05`/`OCR-09A`.
- **OCR service:** `E07`+`OCR-03`+`OCR-04` → `OCR-05`; `OCR-05` → `OCR-06A`, `OCR-08`, `OCR-09A`; `OCR-06A`→`OCR-06B`→{`OCR-07A`,`OCR-08`,`OCR-09A`,`OCR-15`}; `OCR-07A`→`OCR-07B`→{`OCR-14`,`OCR-15`}; `OCR-09A`→`OCR-09B`→`OCR-10A`→`OCR-10B`; `OCR-10B`+`OCR-02` → `OCR-11`; `OCR-16A` after `E07`+prep → `OCR-16B`.
- **Auto-approval:** `D13A` ← {`D05A2` done, `D02B2`, `OCR-06B`, `OCR-11`}; `D13B` ← `D13A`; `OCR-12` ← {`D13B`, `OCR-06B`, `OCR-11`}; `OCR-13A` ← `OCR-12`; `OCR-13B` ← `OCR-13A`; `OCR-17` ← {`OCR-08`,`OCR-09B`,`OCR-10B`,`OCR-11`,`OCR-12`,`OCR-13B`,`OCR-14`,`OCR-15`,`OCR-16B`}.
- **Concurrency gate:** `V10` (prep; no product deps) → required before any parallel start of any card (runtime gate, not a code dependency).

### 3.2 DAG diagram (Mermaid)
```mermaid
flowchart LR
  subgraph TG[Telegram chain — preserved]
    C11G --> E07; C11H --> E07; C11I --> E07; C11J --> E07; V09 --> E07
  end
  subgraph CORE[GoldSettle core backend — single exclusive lane]
    D07A --> D07U
    D09B --> D09U
    D08A1 --> D08A2; D08A2 --> D08AU; D08A2 --> E02; D08A2 --> E03
    D08A1 --> D08B1 --> D08BU
    D02A --> D02B1A --> D02B1B --> D02B2; D02B2 --> D02BU; D02B2 --> D03A2; D02B2 --> D13A
    D03A1 --> D03A2 --> D03U
    D06A1 --> D06AU; D06B1 --> D06BU
    D08AU --> E02; D05U --> E05; D06AU --> E05; D06BU --> E05; D07U --> E05
    D09U --> E06
    D02B2 --> E04; D03A2 --> E04; D02BU --> E04; D03U --> E04
  end
  subgraph PREP[V10 first, then prep under guards]
    V10
    OCR-01 --> OCR-04; OCR-01 --> OCR-16A; OCR-02 --> OCR-16A; OCR-03 --> OCR-16A; OCR-01 --> OCR-02
  end
  subgraph OCR[OCR service — after E07]
    E07 --> OCR-05; OCR-03 --> OCR-05; OCR-04 --> OCR-05
    OCR-05 --> OCR-06A --> OCR-06B --> OCR-07A --> OCR-07B --> OCR-14
    OCR-06B --> OCR-15; OCR-07B --> OCR-15; OCR-05 --> OCR-08
    OCR-05 --> OCR-09A --> OCR-09B --> OCR-10A --> OCR-10B --> OCR-11
    OCR-02 --> OCR-11
    D02B2 --> D13A; OCR-06B --> D13A; OCR-11 --> D13A; D13A --> D13B
    D13B --> OCR-12; OCR-06B --> OCR-12; OCR-11 --> OCR-12
    OCR-12 --> OCR-13A --> OCR-13B
    OCR-08 --> OCR-17; OCR-09B --> OCR-17; OCR-10B --> OCR-17; OCR-11 --> OCR-17
    OCR-13B --> OCR-17; OCR-14 --> OCR-17; OCR-15 --> OCR-17; OCR-16B --> OCR-17
  end
```

---

## 4. Concurrency safety gate (owner instruction — mandatory, runtime-enforced)

### 4.1 The rule (added to `AGENTS.md`, kickoff prompt, amendment)
Before starting any task, the executing model **MUST** verify whether concurrent execution is safe against (a) the latest dependency state (tracker + verified evidence), (b) active sessions/leases, (c) file ownership, (d) database/schema changes, (e) shared resources (GPU/Ollama, Docker PG, ports, fixtures, tracker), and (f) integration gates. If a task cannot safely run in parallel, the model **MUST refuse to start it concurrently**, record the specific blocker, and wait until the conflicting task has completed and its required evidence is verified. Tasks are marked **SEQUENTIAL** or **EXCLUSIVE**; when safe concurrency cannot be established → default **sequential**. Never bypass a dependency or weaken tests to achieve parallelism.

### 4.2 Runtime enforcement (not just a DAG)
- **Card V10 (new, prep):** build `scripts/concurrency-check.mjs` + lock registry + tests. The checker reads the tracker (`status`, `dependsOn`, `gates` evidence), an active-lease directory outside the repo (`%TEMP%/gs-lane-locks/<resource>.json` or `git rev-parse --git-common-dir`-relative path), and the task's declared resources/files; it exits `ALLOW` only if: all deps `done` with evidence; required integration checkpoint reached; no lease held on any exclusive resource (core-schema, ui, fixture, ocr-project, gpu-model, tracker, tracker-merge); no other session/branch editing same files; no schema migration in flight. Otherwise it prints `REFUSE` + specific blocker(s) and exit code ≠ 0. A task is not allowed to start in a lane unless the checker passed and the lane acquired its leases (lease has task id, lane, branch, PID, expiry, heartbeat; released at merge/completion; stale lease requires explicit owner/integration-lane recovery).
- The model must run the checker **before** any edit and record the output in the handoff's "concurrency preflight" section; if the checker is missing (pre-V10), the same checks are performed manually and recorded; **default = sequential**. **Until V10 is merged and verified no parallel development is permitted at all (owner condition 2026-12-30 §AA; the selector prioritizes V10); after V10, 2 heavy lanes and an optional third light/OCR lane only when dependencies, exclusive resource locks, isolated worktrees, ports, per-task DBs/evidence and workstation capacity are verified.**
- Tracker field per task: `parallelClass: PARALLEL-SAFE | SEQUENTIAL | EXCLUSIVE`, `resources: [...]`, `ownedFiles: [...]`, `wave`, `lane`; checker enforces these.

### 4.3 Resource locks (global, one holder at a time)
| Lock | Covers | Why |
|---|---|---|
| `core-schema` | `server/Program.cs`, `server/Pilot.cs`, `server/RuntimeStore.cs`, `server/TransactionalStore.cs`, `server/Authorization.cs`, `server/Allocations.cs`, schema version bump, migrations | monolithic shared engine files; schema versions must be monotonic |
| `ui` | `web/src/main.jsx`, `web/src/style.css`, UI tests/scripts | every UI card edits the same component file |
| `fixture` | `tests/GoldSettle.Tests/RealE2EFixture.cs`, `tests/e2e-real/lib/harness.cjs`, `run-round.cjs`, `manifest.cjs`, `fixtures.cjs`, `tests/e2e/` fixtures | shared test harness/fixtures |
| `telegram-owners` | `server/CustomerGroups.cs`, `server/GroupMembers.cs`, `server/StaffDirectory.cs`, `server/Customers.cs`, `server/CustomerRepresentatives.cs`, `server/SensitiveApproval.cs` (C11G/H/I/J) | overlapping files between C11I/C11J; C11G/C11H are disjoint → may run parallel with each other but C11I/C11J serialize on `StaffDirectory.cs` |
| `ocr-service` | new `ocr-service/` project folders + `ocr` schema/migrations | OCR service branches share project/schema |
| `gpu-model` | Ollama/model runs (single 4 GB GPU; local model lock) | benchmark/concurrency measurements must not overlap |
| `tracker` | `docs/review/2026-12-23-task-tracker.json`, `AGENTS.md`? (no; only tracker/progress) | tracker edits serialized through integration steward |
| `e2e-real-run` | running L3-real rounds/publish (`scripts/run-backend-suite.mjs` lanes / `run-round.cjs`) | shared publish/template/DB templates; one round at a time per machine |

### 4.4 Classification summary
- **EXCLUSIVE (lock-holding, serialized):** every `core-schema` task (D09B, D08A1, D08A2, D08B1, D02A, D02B1A, D02B1B, D02B2, D03A1, D03A2, D06A1, D06B1, D13A, D13B, OCR-12), every `ui` task (D05U, D07U, D09U, D08AU, D08BU, D02BU, D03U, D06AU, D06BU), every `fixture` task (V09, E07, E02–E06, OCR-13A, OCR-13B, OCR-17), `telegram-owners` C11I/C11J (C11G/C11H PARALLEL-SAFE to each other and to other locks), `ocr-service` OCR-05, OCR-06A/B, OCR-07A/B, OCR-08, OCR-09A/B, OCR-10A/B, OCR-11, OCR-14, OCR-15, OCR-16A/B (one branch per lock; contract frozen first).
- **PARALLEL-SAFE (no conflicting owner):** OCR-01, OCR-02, OCR-03 (prep); V10; D07A (SettlementSummary.cs only); C11G, C11H (disjoint files). OCR-04 is SEQUENTIAL after OCR-01; OCR-16A/B run only when the `gpu-model` lock is free.
- **SEQUENTIAL:** tasks in the same resource lane (UI queue order, core-schema queue order, fixture queue order, OCR-service queue order) and any dependency edge.

---

## 5. Parallel workstreams and execution waves

### 5.1 Workstreams
| WS | Cards | Lane type |
|---|---|---|
| WS1 Dataset & annotation (prep) | OCR-01 → OCR-04; OCR-02 | prep lane, parallel now |
| WS2 OCR/vision benchmarking | OCR-03 (toolchain prep) → OCR-16A → OCR-16B | benchmark lane (GPU lock), after E07 |
| WS3 Independent service infrastructure | OCR-05 → OCR-06A → OCR-06B → OCR-07A → OCR-07B → OCR-14, OCR-15 | ocr-service lane |
| WS4 Preprocessing & bank-specific extraction | OCR-08, OCR-09A → OCR-09B → OCR-10A → OCR-10B | ocr-service lane (disjoint folders; sequential inside) |
| WS5 Validation & confidence | OCR-11 (+OCR-02) | ocr-service lane |
| WS6 Retention | OCR-14 | ocr-service lane |
| WS7 GoldSettle integration & auto approval | D13A → D13B → OCR-12 → OCR-13A → OCR-13B → OCR-17 | core-schema lane then fixture lane |
| WS8 Telegram chain (preserved) | C11G, C11H ‖ C11I → C11J; V09 → E07 | telegram-owners / fixture |
| WS9 GoldSettle core backend | D07A; D09B; D08A1→D08A2→D08B1; D02A→D02B1A→D02B1B→D02B2; D03A1→D03A2; D06A1; D06B1 | core-schema lane (serial) |
| WS10 UI lane | D05U, D07U, D09U, D08AU, D08BU, D02BU, D03U, D06AU, D06BU | ui lane (serial) |
| WS11 E2E integration lane | E02–E06, E07 | fixture lane (serial) |
| WS12 Concurrency gate | V10 (new) | prep lane |

### 5.2 Execution waves (what can run concurrently vs must serialize)
| Wave | Concurrent-safe cards (different locks/files) | Serialized / prerequisites | Merge checkpoint |
|---|---|---|---|
| **W0 (first: V10 only; then prep under guards)** | **V10 first and alone** (selector next eligible); **no parallel development until V10 is merged and verified.** Then prep lane `OCR-01 ‖ OCR-02 ‖ OCR-03` and `OCR-04` (after OCR-01; status blocked-prereq) — no product-code files, approved guards only. | None in chain; prep cards placed after E07 in `order`, flagged `preparatory:true`; V10 placed first before C11H. | CP0: V10 merged first, then prep merged; tracker update serialized by steward. |
| **W1 (Telegram chain)** | Lane T1: C11G → C11H (disjoint files); Lane T2: C11I → C11J (serial on StaffDirectory.cs); fixture lane V09 (after harness lease free); core schema lane may start D09B/D08A1 if a lane is free (3-lane scenario only). | E07 strictly after C11G,C11H,C11I,C11J,V09 all done + evidence verified; no other card edits `tests/e2e-real/` while E07 runs (`fixture` lock). | CP1: W1 tasks + E07 merged; G2/G3 evidence per card. |
| **W2 (core backend, serialized)** | core-schema queue: `D07A` (outside lock, PARALLEL-SAFE) ‖ `D09B → D08A1 → D08A2 → D08B1 → D02A → D02B1A → D02B1B → D02B2 → D03A1 → D03A2 → D06A1 → D06B1` (one at a time). Only one schema version bump in flight; each branch rebased before merge. | Every card depends on predecessor in queue for merge order only (dependency graph allowed other orders; queue order chosen to unblock UI/E2E earliest). | CP2a after D08A1, CP2b after D02B2, CP2c after D06B1; steward merges core queue one-by-one. |
| **W2 (UI lane, parallel with core)** | `D05U` (ready) → `D07U` (after D07A) → `D09U` (after D09B) → `D08AU` (after D08A2) → `D08BU` (after D08B1) → `D02BU` (after D02B2) → `D03U` (after D03A2) → `D06AU` (after D06A1) → `D06BU` (after D06B1). One UI card at a time (`ui` lock). | Each UI card starts only after its backend is merged on `main` (not merely merged on another branch) and evidence verified. | CP2 includes UI queue merges. |
| **W2 (E2E lane, parallel)** | `E03` (after D08A2) → `E02` (after D08AU) → `E06` (after D09U) → `E04` (after D03U/D02BU) → `E05` (after D05U/D06AU/D06BU/D07U); one at a time (`fixture` lock). | No two E2E cards edit fixture/harness concurrently; each E2E script is a new file. | CP2d: all E2E merged before final gate. |
| **W3 (after E07 merged & evidence verified; OCR priority)** | OCR service lane: `OCR-05` (contract freeze, EXCLUSIVE first) → then `OCR-06A → OCR-06B → OCR-07A → OCR-07B → OCR-14/OCR-15` and disjoint folder extraction `OCR-08 → OCR-09A → OCR-09B → OCR-10A → OCR-10B → OCR-11`; benchmark `OCR-16A → OCR-16B` (GPU lock) when tune data ready; implementation `D13A → D13B` (core-schema lock) after OCR-06B+OCR-11+D02B2; integration `OCR-12`; acceptance `OCR-13A → OCR-13B` and `OCR-17`. | OCR-05 freezes API/schema/skeleton before any dependent branch; only one OCR schema migration branch at a time (`ocr-service` lock); `gpu-model` lock for any Ollama/model run; D13/OCR-12 require core-schema lock (serialized with any remaining W2 core card). | CP3 after OCR-05; CP4 after OCR-11 + D13 + OCR-12; CP5 after OCR-13 + OCR-17. |
| **W4 (final integrated gate)** | Final full regression on merged `main`: full backend suite, full L3-real round, UI run-all, graphify `--check`, retention/deletion checks, D13 activation checklist (owner gate; feature flag off until acceptance). | Must be last; no source/test edits after (Phase C invalidation rule). | CP6 final. |

Wave concurrency rules: within a wave, two cards may run concurrently only if their `resources` sets are disjoint and the runtime checker allows it; any shared resource forces SEQUENTIAL.

---

## 6. Per-task estimates, ownership, verification (59 active cards)

> Rows for split parents (D02B1, D13, OCR-06, OCR-07, OCR-09, OCR-10, OCR-13, OCR-16) are superseded by the split pairs in §6.3 and the kickoff prompts doc; total person-days are unchanged.

Estimates are person-days including Phase A–C gates for a Sonnet 5.6 Medium session; approved as estimates requiring actual measurement (owner condition §AA; 26–30 working days not guaranteed). "Verify" = minimum required (all cards also require G1–G7 per tracker; full commands in tracker `implementation.commands` where present; L3-real E2E mandatory for changed screens/e2e cards).

### 6.1 Existing active GoldSettle cards (33)
| ID | Est (d) | Deps | Class / resource | Owned files (from tracker `implementation.files`) | Verification / evidence |
|---|---|---|---|---|---|
| C11G | 0.5 | C11M✓ | PARALLEL-SAFE (telegram-owners) | `server/CustomerGroups.cs`; `tests/GoldSettle.Tests/GroupSingleActiveTests.cs` | focused C11M_/C11G_ tests; full suite G4; graphify; no schema |
| C11H | 0.5 | C10A✓ C10B✓ | PARALLEL-SAFE (telegram-owners; disjoint from C11G) | `server/GroupMembers.cs`; `GroupMemberTests.cs`; docs amendment | focused TMEM_; full suite; graphify |
| C11I | 1.0 | C11D✓ C11E✓ | EXCLUSIVE (telegram-owners + Pilot.cs) | `server/Customers.cs`, `server/CustomerRepresentatives.cs`, `server/Pilot.cs`, `server/StaffDirectory.cs`; `MemberAccessTests.cs` | focused MemberAccess/CustomerManagement/CustomerApproval; full suite; graphify |
| C11J | 0.5 | C11B✓ C11D✓ C11E✓ | SEQUENTIAL after C11I (StaffDirectory.cs) | `server/StaffDirectory.cs`, `server/SensitiveApproval.cs`; `StaffManagementTests.cs` | focused StaffManagement/ManagerPolicy; full suite; graphify |
| V09 | 0.5 | V03✓ | EXCLUSIVE (fixture) | `tests/e2e-real/lib/harness.cjs`, `tests/e2e-real/run-round.cjs` | L3-real round preflight; G4; graphify |
| E07 | 1.5 | C11G,C11H,C11I,C11J,V09 | EXCLUSIVE (fixture); SEQUENTIAL after all | `tests/e2e-real/45-cross-access-planes.cjs`; fixture/harness additive; `handoffs/E07.md` | new L3-real E2E 45; full L3 round; full suite; graphify |
| D07A | 0.5 | — | PARALLEL-SAFE (no lock; SettlementSummary.cs) | `server/SettlementSummary.cs`; `SummaryMaskingTests.cs` | focused summary tests; full suite; graphify |
| D09B | 1.0 | — | EXCLUSIVE (core-schema) | `server/ReviewQueue.cs`, settings schema, `server/Program.cs`; `ReviewQueueTests.cs` | focused review tests; full suite; graphify |
| D08A1 | 1.5 | D01C✓ | EXCLUSIVE (core-schema) | new `server/Credit.cs`; `server/ManagerPolicies.cs`; `server/Authorization.cs` + stores trailing lists; `server/Program.cs`; `CreditTests.cs` | focused Credit tests; full suite; schema assertions; graphify |
| D08A2 | 1.5 | D08A1 | SEQUENTIAL (core-schema) | `server/Credit.cs`, `server/Allocations.cs`, `server/Trades.cs` hooks, `PaymentPosting.cs` hooks; `CreditTests.cs` | focused CreditTests; full suite; graphify |
| D08B1 | 1.5 | D08A1 | EXCLUSIVE (core-schema) | new `server/Netting.cs`; schema trailing list; `server/Program.cs`; `NettingTests.cs` | focused NettingTests; full suite; graphify |
| D02A | 1.5 | D01C✓ | EXCLUSIVE (core-schema) | new `server/AllocationSettings.cs`; `server/Allocations.cs`; `Program.cs`; schema; `AllocationCriteriaTests.cs` | focused AllocationCriteria; full suite; graphify |
| D02B2 | 1.5 | D02B1B | EXCLUSIVE (core-schema) | `server/Allocations.cs`, `Program.cs`; tests | focused planner/edit tests; full suite; graphify |
| D03A1 | 1.0 | D01C✓ | EXCLUSIVE (core-schema) | new `server/CarryOver.cs`; schema trailing lists; `Program.cs`; `CarryOverTests.cs` | focused CarryOver tests; full suite; graphify |
| D03A2 | 1.5 | D03A1, D02B1B | SEQUENTIAL (core-schema) | `server/CarryOver.cs`/`Allocations.cs`, `Program.cs`; tests | focused carry-over tests; full suite; graphify |
| D06A1 | 1.5 | D01C✓ D05A2✓ | EXCLUSIVE (core-schema) | `server/PaymentPosting.cs`, `server/Program.cs`, `server/Authorization.cs` if needed; `CollectionTests.cs` | focused Collection tests; full suite; graphify |
| D06B1 | 1.5 | D01C✓ D05A2✓ | EXCLUSIVE (core-schema) | `server/PaymentSplits.cs`, new `server/CreditorBalance.cs`; schema; `Program.cs`; `CreditorBalanceTests.cs` | focused CreditorBalance; full suite; graphify |
| D05U | 1.0 | D05A2✓ E01✓ | EXCLUSIVE (ui) | `web/src/main.jsx` (shares screen components), `web/src/style.css`; `tests/e2e-real/04-multi-obligation.cjs`; UI tests | L3-real 04; full L3 round; full suite; graphify |
| D08AU | 1.0 | D08A2 | EXCLUSIVE (ui) | `web/src/PartnerDossier.jsx` (or approved credit screen), `tests/e2e-real/02-credit-dossier.cjs` | L3-real 02; full run; graphify |
| D08BU | 1.0 | D08B1 | EXCLUSIVE (ui) | `web/src/Netting.jsx` + nav, `tests/e2e-real/03-netting.cjs` | L3-real 03; full run; graphify |
| D02BU | 1.5 | D02B2 | EXCLUSIVE (ui) | allocation UI components in `web/src/`, `tests/e2e-real/05-allocation-preview.cjs`, `tests/ui-allocations.cjs` | L3-real 05; full run; graphify |
| D03U | 1.0 | D03A2 | EXCLUSIVE (ui) | settlement-day component, `tests/e2e-real/06-carry-over.cjs`, `ui-settlement-day.cjs` | L3-real 06; full run; graphify |
| D06AU | 1.0 | D06A1 | EXCLUSIVE (ui) | non-collection screen, `tests/e2e-real/08-non-collection.cjs` | L3-real 08; full run; graphify |
| D06BU | 1.0 | D06B1 | EXCLUSIVE (ui) | surplus/creditor screen, `tests/e2e-real/09-creditor-balance.cjs` | L3-real 09; full run; graphify |
| D07U | 0.5 | D07A | EXCLUSIVE (ui) | preview/settings screen, `tests/e2e-real/15-creditor-copy-preview.cjs` | L3-real 15; full run; graphify |
| D09U | 0.5 | D09B | EXCLUSIVE (ui) | settings/queue screens, real-browser E2E script | L3-real E2E; full run; graphify |
| E02 | 1.0 | D08A2, D08AU | EXCLUSIVE (fixture) | `tests/e2e-real/10-cross-trade-credit-settlement.cjs` | L3-real 10; full suite; graphify |
| E03 | 0.5 | D08A2 | EXCLUSIVE (fixture) | `tests/e2e-real/11-cross-over-ceiling-repayment.cjs` | L3-real 11; full suite; graphify |
| E04 | 1.0 | D02B2, D03A2, D02BU, D03U | EXCLUSIVE (fixture) | `tests/e2e-real/12-cross-allocation-carry.cjs` | L3-real 12; full suite; graphify |
| E05 | 1.0 | D05U, D06AU, D06BU, D07U | EXCLUSIVE (fixture) | `tests/e2e-real/13-cross-receipt-collection-surplus-masking.cjs` | L3-real 13; full suite; graphify |
| E06 | 0.5 | D09B, D09U | EXCLUSIVE (fixture) | `tests/e2e-real/14-cross-queue-release.cjs` | L3-real 14; full suite; graphify |
| **D13A** + **D13B** (split of D13, §6.3) | 1.0 + 1.0 | D13A: D05A2✓ D02B2, OCR-06B, OCR-11; D13B: D13A | EXCLUSIVE (core-schema); status blocked-prereq | auto-approval implementation files (§1.2) | focused AutoApprovalTests; full suite; graphify; mock-only |
| **V10** (new, prep) | 1.0 | — | PARALLEL-SAFE (prep; scripts/tests only) | `scripts/concurrency-check.mjs` (new), `tests/test_concurrency_check.mjs` (or existing node test convention), docs | synthetic tests: ALLOW/REFUSE matrix, stale lease, tracker lease; no product code; graphify not needed if docs/script only? run graphify for script; evidence JSON |

### 6.2 OCR cards (17) — detailed ownership, inputs/outputs, verification
| ID | Est | Deps | Class / resource | Owned files | Inputs | Outputs | Verify / evidence |
|---|---|---|---|---|---|---|---|
| OCR-01 | 1.0 | — | PARALLEL-SAFE (prep) | `scripts/ocr-corpus/manifest.mjs|py`, `scripts/ocr-corpus/label.mjs|py`, `tests/test_ocr_manifest.py` (new); gitignored data dir `sample/derived/**` | local corpus `sample/`, chat TXT | manifest (hashes, dup groups, chat links w/ provenance/confidence), double-label/adjudication JSONL | synthetic fixture tests; aggregate counts reproduce plan §1; `git ls-files` clean; graphify |
| OCR-02 | 1.0 | — | PARALLEL-SAFE (prep) | `scripts/receipt_eval.py` (additive), `tests/test_receipt_eval.py` | existing evaluator + synthetic rows | v2 metrics (per-field exact, precision, coverage, receipt-level, calibration, p50/p95, strata) | `python -m unittest tests.test_receipt_eval`; synthetic CLI smoke; existing tests unchanged |
| OCR-03 | 1.0 | — | PARALLEL-SAFE (prep) | `scripts/ocr-toolchain/*` (new), docs only | Windows workstation | installed tools + hashes + real-tool test result | version outputs; `GOLDSETTLE_TEST_RECEIPT_TOOLS=1` S09 test result; no secrets |
| OCR-04 | 1.0 | OCR-01 | SEQUENTIAL after OCR-01 (prep) | `docs/review/ocr-bank-inventory.md` (no private values), `scripts/ocr-corpus/rules-proposal.json` | manifest, visual inventory | complete bank×form×version inventory + TrackingRule proposals (SMS in, FX out) | schema-valid rule fixtures; owner approval gate G0 |
| OCR-05 | 1.5 | E07, OCR-03, OCR-04 | EXCLUSIVE (ocr-service; contract freeze first) | `ocr-service/contracts/**` (OpenAPI/JSON schema), `ocr-service/` skeleton solution/projects/folders, `docs/review/ocr-service-contract.md` | OCR plan §3, inventory | frozen v1 API + ReceiptReadingV2 schema + auth/idempotency/error contract + project skeleton with ownership folders | contract tests; schema validation synthetic fixtures; graphify |
| OCR-06A/B (§6.3) | 2.0 | OCR-05 | EXCLUSIVE (ocr-service) | `ocr-service/src/Host/**`, `Auth/**`, health/metrics, config; `ocr` schema migration 1 | frozen contract | independently deployable host, service-key auth, `/health/*`, `/metrics`, `ocr` schema | L2 auth/health/limits; service start/stop independently; graphify |
| OCR-07A/B (§6.3) | 2.0 | OCR-06B | SEQUENTIAL (ocr-service) | `ocr-service/src/Jobs/**`, `ocr` migration for jobs | contract, host | durable jobs, states, lease/heartbeat, retries, idempotency, restart recovery, backpressure, cancel | L2 jobs tests (fake clock, crash/restart, dup, backpressure); graphify |
| OCR-08 | 1.5 | OCR-05 | EXCLUSIVE (ocr-service; disjoint folder `Segmentation/**`) | `ocr-service/src/Segmentation/**`, tests | contract; multi-slip fixtures | detection/segmentation, parent→child provenance, per-slip identity, ambiguous→review | L2 multi-slip synthetic; S09 tests green; graphify |
| OCR-09A/B (§6.3) | 2.0 | OCR-05, OCR-03, OCR-04 | EXCLUSIVE (ocr-service) | `ocr-service/src/Extraction/**`, `Templates/**`, tests | inventory, approved rules, toolchain | preprocessing variants, template classification, tracking-rule integration (SMS in, FX out) | L2 synthetic image fixtures; tune delta; graphify |
| OCR-10A/B (§6.3) | 2.0 | OCR-09B | SEQUENTIAL (ocr-service) | `ocr-service/src/Parsing/**`, tests | extraction outputs | field parsing/validation, fail-closed states, hard-blocker flags, S09 semantics | L2 unit tests incl. S09 cases; graphify |
| OCR-11 | 1.5 | OCR-10B, OCR-02 | SEQUENTIAL after OCR-10B (ocr-service) | `ocr-service/src/Confidence/**`, policy snapshot store; tests | evaluator v2, tune calibration split | calibration pipeline (ECE/Brier), per-field calibrated confidence, min aggregation, strict `>` equality, manager-configurable policy (no default), versioned audit | L2 policy tests; calibration report; graphify |
| OCR-12 | 1.0 | D13B, OCR-06B, OCR-11 | EXCLUSIVE (core-schema; integration only) | `server/OcrClient.cs` (new), `server/Program.cs` wiring, `tests/GoldSettle.Tests/OcrIntegrationTests.cs` | D13 engine, OCR-06 API, OCR-11 policy | wiring: reading ingestion → policy call → D13 decision → manual fallback; flag/config plumbing; fake-OCR integration tests | L2 with fake OCR service; no duplicate decision logic; full suite; graphify |
| OCR-13A/B (§6.3) | 2.0 | OCR-12 | EXCLUSIVE (fixture; acceptance only) | `tests/e2e-real/46-auto-approval-safety.cjs` (new), `tests/GoldSettle.Tests/AutoApprovalSafetyTests.cs` | merged D13/OCR-12 | acceptance matrix: hard blockers, equality, min aggregation, threshold change, duplicates, collection-proof negative, flag-off manual | L3-real E2E synthetic/mock; full suite; graphify |
| OCR-14 | 1.5 | OCR-07B | SEQUENTIAL after OCR-07B (ocr-service) | `ocr-service/src/Retention/**`, cleanup job + ledger; tests | OQ-7/OQ-7a scope | 30-day lifecycle (start/expiry), cleanup, ledger, backup note, access control, sizing, conflict guard | fake-clock deletion tests before/at/after expiry; idempotent reruns; graphify |
| OCR-15 | 1.5 | OCR-06B, OCR-07B | SEQUENTIAL after OCR-07B (ocr-service) | `ocr-service/src/Observability/**`, resilience tests | contract, jobs | PII-free metrics/logs, readiness, isolation, outage/restart, cold/warm, concurrency harness | L2 resilience tests; burst report; graphify |
| OCR-16A/B (§6.3) | 2.0 | OCR-01, OCR-02, OCR-03, E07 | EXCLUSIVE (gpu-model) benchmark | `scripts/ocr-bench/**` (new), local report dir (gitignored) | locked labeled split, manifest, tools | benchmark harness + actual candidate evaluation (local OCR, templates, local vision, training/fine-tuning experiments, cascades, approved external only) with manifest; selection gate | reproducible manifest; aggregate report (no private values); leakage checks; G0 owner selection |
| OCR-17 | 1.5 | OCR-08, OCR-09B, OCR-10B, OCR-11, OCR-12, OCR-13B, OCR-14, OCR-15, OCR-16B | EXCLUSIVE (fixture) final gate | `tests/e2e-real/47-ocr-integrated.cjs`; acceptance report (aggregate) | all merged OCR/D13 cards | integrated E2E acceptance, 3,000-payment readiness/gap report, D13 activation checklist (owner gate) | final integrated E2E; full regression; graphify; owner sign-off |

### 6.3 Split cards (Sonnet 5.6 Medium cap: no card > 1.5 person-days)
| Parent (est) | Split cards (1.0 d each) | Dependency change |
|---|---|---|
| D02B1 (2.0) | D02B1A pure planner algorithm (new `AllocationPlanner.cs` + pure tests); D02B1B proposal-path integration (`Allocations.cs`/`Program.cs` wiring + regression) | D02B1 removed; D02B2 and D03A2 depend on D02B1B |
| D13 (2.0) | D13A policy model + threshold evaluation (min aggregation, strict `>`, equality→review, no default, versioned); D13B decision integration (system actor via `ReviewQueue`/`PaymentMatching` claim path, hard blockers wiring, audit, flag off) | D13 removed; D13B after D13A; OCR-12 depends on D13B |
| OCR-06 (2.0) | OCR-06A host/auth/health/metrics; OCR-06B `ocr` schema migration 1 + store readiness + config limits | OCR-06 removed; OCR-07A/OCR-15 after OCR-06B; D13A/OCR-12 depend OCR-06B |
| OCR-07 (2.0) | OCR-07A durable job store + state machine; OCR-07B worker loop/retries/cancel/backpressure/restart recovery | OCR-07 removed; OCR-14/OCR-15 after OCR-07B |
| OCR-09 (2.0) | OCR-09A preprocessing variants; OCR-09B template classification + approved tracking-rule integration | OCR-09 removed; OCR-10A after OCR-09B; OCR-17 uses OCR-09B |
| OCR-10 (2.0) | OCR-10A field parsers/normalization; OCR-10B validators/fail-closed states/hard-blocker flags | OCR-10 removed; OCR-11 after OCR-10B; OCR-17 uses OCR-10B |
| OCR-13 (2.0) | OCR-13A L2 acceptance safety matrix; OCR-13B L3-real E2E synthetic/mock flow | OCR-13 removed; OCR-13B after OCR-13A |
| OCR-16 (2.0) | OCR-16A benchmark harness + leakage checks; OCR-16B actual candidate run + aggregate report + owner selection gate | OCR-16 removed; OCR-16B after OCR-16A |
Full per-card kickoff prompts (common preamble + per-card scope/files/contracts/deps/steps/acceptance/verification/evidence): **`docs/review/2026-12-30-rev4.8-kickoff-prompts.md`**.

---

## 7. Lane isolation protocol

- **Worktree/branch per card:** each card runs in its own Git worktree outside the main checkout (e.g. `D:\Project\goldsettel-wt\<card>`), branch `plan/rev4.8/<card>` created from the approved `main` SHA; never share a worktree between cards; branch is rebased/merged by the integration steward only. No two concurrent cards on the same branch or the same lock.
- **Disposable test databases:** existing V01 tooling — `goldsettle_stage_task_<task>_<lane>` with isolated slots (`_s2`, …), exclusive ownership identifier/lease before any reset, verified clean baseline (`DROP SCHEMA goldsettle CASCADE`, schema created by code under test), per-test disposable fallback infrastructure-only; never reset `goldsettle_stage_local` or another lane's DB. OCR service uses its own `ocr` schema inside its own test DB name (`goldsettle_ocr_test_<task>`), recreated from `ocr` migrations only.
- **Unique ports:** main app remains 5182. Lane-specific dev host ports: lane A `5192–5201`, lane B `5212–5221`, lane C `5232–5241` (offset per slot); test harness keeps dynamic free-port allocation where it already exists; PostgreSQL 15441 (shared Docker, distinct DBs); Ollama 12434 guarded by `gpu-model` lock; no lane may start a second app against `goldsettle_stage_local`.
- **Evidence directory:** per lane/card/run: `%TEMP%\gs-evidence\<lane>\<card>\<runId>\` (never committed; redacted JSON/logs only; handoffs reference run ids and commands). Aggregate-only OCR reports stay local/gitignored; docs may record only non-private aggregate figures.
- **Lease/lock files:** `%TEMP%\gs-lane-locks\<resource>.json` (task, lane, branch, PID, expiry, heartbeat) written/removed by V10 checker; integration steward holds `tracker`/`e2e-real-run` locks during merge/round.
- **Runtime preflight:** every card session starts with `node scripts/concurrency-check.mjs --task <ID>` (after V10); record output in handoff (`concurrencyPreflight`). Without V10, manual check recorded. `REFUSE` → wait, do not edit.

---

## 8. Merge strategy, checkpoints, final gate

1. **Steward = single integration lane:** only the steward merges into `main` (rebase branch onto latest `main`, resolve trivial test conflicts, never auto-resolve code/schema conflicts), applies tracker status/gate updates and handoff, pushes and verifies remote SHA. Tracker edits serialized (`tracker` lock).
2. **Order:** waves W0→W1→W2→W3→W4; within core-schema/UI/fixture/OCR queues the queue order defines merge order; a dependent card starts only after its prerequisite is **merged on main with verified evidence** (not merely done on a branch) — prevents evidence attribution errors (V01/V02 lesson).
3. **Merge checkpoints:**
   - CP0: prep cards (OCR-01..04, V10) merged; tracker updated; no product code.
   - CP1: C11G/H/I/J, V09, E07 merged; full L3-real round + backend suite on integration HEAD.
   - CP2a/b/c/d: core-schema milestone merges (after D08A1; after D02B2; after D06B1); UI queue merges; E2E queue merges; run backend suite + affected UI + full L3 round at CP2 final.
   - CP3: OCR-05 contract freeze merged.
   - CP4: OCR service cards + D13A/D13B + OCR-12 merged.
   - CP5: OCR-13A/13B + OCR-17 merged (D13 activation checklist complete but flag off until owner activation).
   - CP6: **final integrated E2E regression gate** on merged `main`: full backend suite (all pass, expected skip count unchanged), full L3-real round, UI run-all, graphify fresh + `--check`, retention/deletion tests, no private data tracked; record verified remote SHA.
4. **Conflict policy:** two branches touching the same lock never merge blindly — rebase the later branch on merged main, re-run its focused tests + G2/G3; Phase C invalidation applies. Schema conflicts: only the later core-schema branch bumps `CurrentSchemaVersion` after rebase; tests/SQL assertions updated in the same branch.
5. **Final gate evidence:** `docs/review`/handoff records commit SHAs, counts, run IDs; no test weakened/removed.

---

## 9. Totals, critical path, elapsed (1/2/3 lanes) and recommendation

**Totals (person-days, estimates incl. gates; Sonnet 5.6 Medium basis):** active remaining **59 cards = 62.5 person-days** — Telegram 4.5; core backend incl. D02B1A/B and D13A/B 18.5; UI 8.5; E2E 4.0; V10 1.0; OCR prep 4.0; OCR service/integration/acceptance (with splits) 22.0. Splits preserve the totals (2.0 → 1.0+1.0).

**Critical path (dependency-only):** `C11I (1.0) → E07 (1.5) → OCR-05 (1.5) → OCR-09A (1.0) → OCR-09B (1.0) → OCR-10A (1.0) → OCR-10B (1.0) → OCR-11 (1.5) → D13A (1.0) → D13B (1.0) → OCR-12 (1.0) → OCR-13A (1.0) → OCR-13B (1.0) → OCR-17 (1.5)` = **16.0 working days** (excludes lock-queue waiting/core-lane serialization; includes E07 prerequisite chain).

**Resource-constrained schedule (list scheduling with the locks of §4.3; includes core-schema/UI/fixture/ocr lanes; prep allowed from day 0):**
| Scenario | Model A — conservative (OCR service = one serial lane; all OCR cards one after another) | Model B — contracts frozen (OCR-05 first; then OCR-infra sub-lane and OCR-extraction sub-lane run concurrently in disjoint folders; GPU serialized) |
|---|---|---|
| 1 lane | **62.5 working days** ≈ 12.5 weeks | same **62.5** ≈ 12.5 weeks |
| 2 lanes | **42.5 working days** ≈ 8.5 weeks (+~10 % overhead → ~47 wd) | **35.5 working days** ≈ 7 weeks (+~10 % → ~39 wd) |
| 3 lanes | **27.5 working days** ≈ 5.5 weeks (+~10 % → ~30 wd) | **23.5 working days** ≈ 4.7 weeks (+~10 % → ~26 wd) |
(Person-day totals include prep 4 d + V10 1 d; 1-lane equals sum by definition; 2/3-lane values are from the simulator with the actual lock set and split cards: core-schema cap 1, ui cap 1, fixture cap 1, telegram-owners cap 1, ocr lanes as stated, prep pool from day 0.)

**Recommendation based on workstation/test evidence — owner-approved conditions (2026-12-30 §AA): V10 first (no parallel development until merged); then 2 heavy lanes + at most 1 light/OCR lane, the third lane only when dependencies, exclusive resource locks, isolated worktrees, ports, per-task DBs/evidence and workstation capacity are verified.** **Estimates (26–30 working days for the 3-lane Model B path with overhead; 2-lane ≈ 6.5–8 weeks) are estimates requiring actual measurement, not guaranteed.**
- Bottlenecks are file ownership, not agent capacity: core-schema queue is ~19.5 d serial, UI queue 8.5 d serial, fixture/E2E queue ~7 d serial; a third heavy lane before E07 mostly idles or contends.
- Measured evidence: V03/V04 two-lane test rounds cut L3-real round from ≈491 s (1-lane) to ≈317 s (2-lane, ~1.55× not 2×); backend suite lanes saved 120–127 s/run; Docker `DROP/CREATE DATABASE` flakiness under contention required V06/V08 timeouts; the workstation has one 4 GB GPU (one model at a time) and runs a single Docker PostgreSQL instance — 3 simultaneous Phase-B full suites/rounds would contend and risk timing flakes in an evidence-critical process.
- Therefore: **default 2 lanes** (Lane 1 = Telegram/core-schema queue; Lane 2 = UI/fixture/E2E or OCR extraction as phases allow); **add Lane 3 only after E07** when the OCR service exists as a separate project with disjoint folders (Model B), with `gpu-model`, `ocr-service` locks and the runtime checker enforced; never 3 lanes on overlapping locks. Prep tasks (OCR-01..04, V10) may run in a light lane at any time (no product files).
- Overhead not in simulator: merge checkpoints, rebases, steward updates, Phase B reruns after rebase (~10–15 %); include in owner expectation (2-lane ≈ 6.5–8 weeks depending on Model B adoption; 3-lane OCR phase ≈ 5–5.5 weeks).

---

## 10. Applied tracker amendment (rev 4.8 — parallel; APPROVED with conditions and APPLIED 2026-12-30)

Exact JSON: `docs/review/2026-12-30-rev4.8-parallel-tracker-amendment.json` (status **APPLIED**; tracker revision **4.8**). The amendment was applied on top of the current tracker (revision 4.7 with C11G done, 46 done). Summary of every change as applied — with two apply-time reconciliations (V10 placed first; OCR-04 set blocked-prereq on OCR-01):
1. **New tasks (28):** `OCR-01`…`OCR-17` with six splits (23 OCR cards: OCR-01..03 prep `ready`; OCR-04 `blocked-prereq` on OCR-01; OCR-05, 06A/B, 07A/B, 08, 09A/B, 10A/B, 11, 12, 13A/B, 14, 15, 16A/B, 17 `blocked-prereq` with `E07` in `dependsOn`) + `V10` (`ready`, prep, **first in order**) + `D02B1A`, `D02B1B`, `D13A`, `D13B` (splits of existing D02B1 / D13). `order`: replace D02B1 in place by `D02B1A, D02B1B`; remove `D13`; insert `V10` immediately after done `C11G` (before `C11H`) so the selector prioritizes V10 before any parallel work; insert after `E07`: `OCR-01, OCR-02, OCR-03, OCR-04, OCR-05, OCR-06A, OCR-06B, OCR-07A, OCR-07B, OCR-08, OCR-09A, OCR-09B, OCR-10A, OCR-10B, OCR-11, D13A, D13B, OCR-12, OCR-13A, OCR-13B, OCR-14, OCR-15, OCR-16A, OCR-16B, OCR-17`; selector next eligible = **`V10`**.
2. **D13 update:** `deferred` → replaced by `D13A` + `D13B` (both `blocked-prereq`; `D13A` dependsOn `[D05A2, D02B2, OCR-06B, OCR-11]`, `D13B` dependsOn `[D13A]`; no cycle; implementation once); `D13A` title "Automatic payment approval policy & threshold evaluation (D13 split part 1/2 — implementation)"; ownerGate records OQ-5 + approved min/strict-`>` rule + OQ-7a + no live activation; `OCR-12` = integration only (depends `D13B`, `OCR-06B`, `OCR-11`), `OCR-13A/13B` = acceptance (depends OCR-12), `OCR-17` final integrated acceptance.
3. **OCR-12 re-scoped** from "Auto-approval integration (D13 core)" to **integration-only wiring** (no decision logic) — removes duplicated implementation; **OCR-13A/13B** acceptance tests; **OCR-17** final acceptance.
4. **Per-existing-task metadata** (`taskParallelization` map): for all 31 unchanged active remaining GoldSettle tasks (+ split cards in `tasks`): `wave`, `lane`, `parallelClass`, `resources`, `ownedFiles`, `estimatedDays`, `verification` — reflected in §6.1. Also for OCR tasks and V10.
5. **Top-level `concurrencySafetyRule`** (verbatim owner rule), `concurrencyEnforcement`, `parallelPlan` metadata (docs path, lane table, port ranges, evidence dir convention, merge checkpoints, final gate, owner conditions), `ownerDecisionsRecorded: OWNER-DECISIONS §Y`, `revisionApproval`: rev 4.8 **`approved: true`** (date 2026-12-30 21:53 Tehran, owner quote with conditions; rev 4.7 approval preserved in `revisionApprovalHistory`).
6. **Counts after apply (relative to current rev 4.7 with C11G done, 46 done):** total **125** tasks = done **46**, ready **16** (existing 12 + OCR-01, OCR-02, OCR-03 + V10; OCR-04 reconciled to blocked-prereq on OCR-01), blocked-prereq **42** (18 existing after removing D02B1 + 2 D02B1A/B + 20 OCR blocked incl. OCR-04 + 2 D13A/B), blocked-external **1** (D10), deferred **20** (D13 removed from deferred). Next eligible **`V10`**.
7. **No changes** to completed tasks, MVP scope, deferred/retired scope, D10, existing dependency edges, gates G0–G7, three-phase protocol or verification invariants.
8. **Supersedes** `docs/review/2026-12-30-ocr-rev2-tracker-amendment.json` (rev 4.8 OCR-only — retained as history, marked SUPERSEDED).

---

## 11. Risk register (parallel-execution additions)

| Risk | Likelihood | Impact | Mitigation |
|---|---|---|---|
| Two lanes edit same shared file (Program.cs, main.jsx, fixtures) → merge conflict/regression | High if unmanaged | High | Exclusive resource locks + V10 runtime checker; steward-only merges; queue order |
| Schema version collision on parallel branches | High if unmanaged | High | Single `core-schema` lock; serialize migration branches; rebase + bump latest version only; schema tests rerun |
| Tracker/handoff merge conflict | Medium | Medium | `tracker` lock; steward applies tracker edits after merge |
| Evidence stale after rebase (Phase C) | Medium | High | Re-run focused + G2/G3 after rebase; final gate on merged HEAD |
| Test DB/port collision or resetting another lane's DB | Medium | High | V01 task DBs + slots, unique lease, lane port ranges, never local app DB |
| GPU/Ollama contention (4 GB) | Medium | Medium | `gpu-model` lock; single model call; benchmark serialized |
| Docker/PG DDL flakes under concurrent suites (V06/V08 history) | Medium | Medium | Cap heavy lanes at 2; fixture/e2e round lock; prefer Model B only when OCR separate folders |
| V10 checker missing/bypassed before implementation | Medium | High | Until V10 merged: manual check recorded in handoff; AGENTS rule mandatory default sequential; V10 first in W0 |
| Stale lease blocks progress after crash | Low | Medium | Lease expiry + heartbeat; steward recovery with audit |
| Concurrent sessions on same task | Low | High | Branch/task lease keyed by task ID; checker refuses duplicate |
| Scope creep/duplicate implementation (D13/OCR-12) | Medium | Medium | Single implementation in D13A/D13B; OCR-12 integration-only; acceptance OCR-13A/13B/17 |
| Retention conflict deleting evidence | Low | High | OQ-7a scope: derived OCR artifacts only; OCR-14 conflict guard + tests |
| External provider/paid usage without gate | Low | High | OQ-6 governance gate; default local; no transfer in planning |
| Workstation resource exhaustion (RAM/CPU during 3 Phase-B runs) | Medium | High | Recommend 2 heavy lanes; third lane only OCR service/light; measure before enabling |

Other existing risks: see OCR plan §13 (toolchain missing, corpus bias, hallucinated digits, false accepts, 3,000 collection gap, multi-receipt segmentation) — unchanged.

---

## 12. Owner approvals — status after 2026-12-30 §AA

**Q-G (parallel plan rev 4.8) — APPROVED WITH PROPOSED CONDITIONS 2026-12-30 21:53 Tehran (§AA) and amendment APPLIED.** **Q-A and P-1…P-8 (Q-B…Q-F):** recorded by the owner as **evaluation/benchmark targets only** — not authorization for real auto-payment and not replacement of binding acceptance requirements (binding requirements unchanged: zero critical errors, zero false auto-approvals, 3,000 unique payment locked validation, strict min-calibrated confidence > manager threshold, all hard blockers, feature flag OFF until a separate acceptance/activation decision, derived-only 30-day retention, S25 capacity waiver for load acceptance kept, no paid provider/external receipt transfer unless separately approved). No new binding numeric threshold is inferred.

| Ref | Item | Disposition after §AA |
|---|---|---|
| Q-A | Reactivate deferred C-11 capacity/latency targets for OCR/D14 measurement | Recorded as **evaluation/benchmark targets only**; S25 load-acceptance waiver stays; not binding acceptance |
| Q-B | P-1 exact accuracy numeric (99.5 % / CI 99.0 %) | Recorded as evaluation/benchmark target only; zero false auto-approvals and zero critical errors remain the binding requirements |
| Q-C | P-2 mapping (fast-path p95 ≤10 s; end-to-end p95 ≤60 s) | Recorded as evaluation/benchmark target only; deferred/unverified for load acceptance |
| Q-D | P-3 usable coverage ≥80 % (clear digital) | Recorded as evaluation/benchmark target only; not binding |
| Q-E | P-4 cold start ≤60 s; P-5 resource bounds; P-7 queue numbers; P-8 ECE tolerance | Recorded as evaluation/benchmark targets only; not binding |
| Q-F | P-6 external/paid provider budget cap + governance gate record | No paid provider or external receipt transfer unless separately approved; numeric cap is benchmark-target only |
| Q-G | Final approval of this parallel plan (revision 4.8) incl. V10 card, OCR-12/D13 split, wave/lane assignments, 2-lane default / 3-lane OCR phase | **APPROVED WITH CONDITIONS (§AA); APPLIED.** Conditions: V10 first/no parallel until merged; max 3 sessions; Sonnet 5.6 Medium cards, Opus planner only; 2 heavy + optional 3rd light/OCR lane only when verified; Telegram chain through V09/E07 then OCR; 26–30 working days estimate requiring measurement |

Pre-existing owner gates remain **Q-15** and **Q-26** (external `D10`); real Kimia P01 remains blocked. No open planning question remains from the parallel plan review.

---

## 13. Files updated in this planning turn (2026-12-30 approval reconciliation — documentation only)
- `docs/review/2026-12-23-task-tracker.json` (revision 4.8 applied: 125 tasks; done 46, ready 16, blocked-prereq 42, blocked-external 1, deferred 20; next eligible V10)
- `docs/review/2026-12-30-parallel-development-plan.md` (this document — approval with conditions recorded)
- `docs/review/2026-12-30-rev4.8-parallel-tracker-amendment.json` (status APPLIED; revisionApproval approved true; counts/order corrected)
- `docs/review/2026-12-30-ocr-rev2-tracker-amendment.json` (SUPERSEDED by the applied parallel amendment)
- `docs/review/2026-12-30-rev4.8-kickoff-prompts.md` (status APPROVED; statuses/deps corrected)
- `docs/review/2026-12-30-ocr-receipt-reading-service-plan.md` (approved status/targets recorded as evaluation/benchmark only)
- `docs/review/discovery-v0.9/OWNER-DECISIONS.md` §AA (exact approval 2026-12-30 21:53 Tehran «تأیید با شروط پیشنهادی» + binding conditions)
- `AGENTS.md` (review section + concurrency rule updated to rev 4.8 applied), `docs/review/2026-12-23-kickoff-prompt.md`, `docs/review/2026-12-23-decision-list.md`, `docs/review/2026-12-23-consolidated-development-replan.md`, `docs/review/2026-12-23-task-breakdown.md` (rev 4.8 notes)
- No application/test source, no DB change, no paid call, no private sample committed, no real transaction activated.

---

## 14. Revision 4.9 amendment (2026-12-31, APPROVED §AB and APPLIED — documentation only)

Revision 4.9 supersedes the affected OCR-05/dependency/order entries for planning purposes while preserving the revision 4.8 plan and all historical evidence. Sanitized authoritative spec: `docs/review/2026-12-31-rev4.9-kimia-mock-auth-plan.md`; applied amendment: `docs/review/2026-12-31-rev4.9-kimia-mock-auth-tracker-amendment.json`; tracker rev 4.9: **137 tasks = done 55, ready 11, blocked-owner 11, blocked-prereq 39, blocked-external 1, deferred 20; next eligible OCR-04**.

- `OCR-05` replaced in place by `OCR-05A` (bank-agnostic contract/skeleton; deps `E07`, `OCR-03`; ready after E07 published done) and `OCR-05B` (bank-specific inventory/rules acceptance; deps `OCR-04`, `OCR-05A`; blocked-prereq; owner G0 for registry/rules still required). `OCR-06A`/`OCR-08`/`OCR-10A`→`OCR-05A`; `OCR-09A`→`OCR-05B` (keeps `OCR-03`, `OCR-04`). `OCR-04` remains only `OCR-01`; `OCR-16A` remains `OCR-01`, `OCR-02`, `OCR-03`, `E07` only.
- Added `AUTH-01..AUTH-07` (future username/password + role selection; blocked-owner pending Q-AUTH-1..9 and visual gates) and `KIM-01..KIM-04` (mock-only; blocked-owner pending Q-KIM-1/2); order after `OCR-17`: AUTH first, KIM after. KIM uses existing `core-schema` lock; no new lock names; `e2e-real-run` remains manual/steward serial. All active development cards recorded Sonnet 5.6 High.
- KG-12/KG-13/KG-15 planning direction approved without business values (Q-21/C-03 retained); 13 KG questions + 9 AUTH + 2 KIM questions remain open. P01/D10 blocked; no real activation; all security/safety/3,000-unique-payment/zero-false-auto-approval/flag-OFF gates unchanged. E07 published done on origin/main 2d765e5 and status/evidence preserved; OCR-05A/16A ready; OCR-04 human-label gate and OCR-05B remain.

---

## 15. Revision 4.10 amendment (2027-01-01, APPROVED §AC and APPLIED — documentation only; pending activation)

Owner directions 2026-12-31 19:45 Tehran (`Sentinel_e68664e581888191bc95401cbfdc1511`) and direct authorization (`Sentinel_f63d2c6d75dc8191a93ac20c55cccca6`; §AC) approved the adaptive concurrency redesign: admission limits are only relevant measured host hardware utilization **≤75%** (CPU/RAM/GPU-when-needed/VRAM/disk throughput where applicable) plus genuine concurrency risk; no arbitrary fixed session/lane/worker count, no 60% rule, no fixed core/GiB floor; measured active load is not double-counted (only defensible incremental/pending unreflected reservations are added); storage occupancy is not workload load — check projected write capacity against free bytes; unknown fails closed; cross-project atomic observation/admission via the single shared `D:/PMCopilot-Parallel/host-admission/` contract (DTO `pmcopilot-host-admission/1.0`: `admission.lock`, `registry/<project>/<sessionId>.json`, `profiles/<project>/<class>.json`, `telemetry/<project>/*.jsonl`; no separate mutexes); no arbitrary fixed disk floor — actual free bytes vs defensible projected writes. All business gates, true resource locks, single tracker, runtime/financial isolation and existing approvals are preserved.

Sanitized spec: `docs/review/2027-01-01-rev4.10-adaptive-host-admission-plan.md`; amendment: `docs/review/2027-01-01-rev4.10-adaptive-host-admission-tracker-amendment.json`; tracker rev 4.10 **138 tasks = done 58, ready 11, blocked-owner 11, blocked-prereq 37, blocked-external 1, deferred 20; next eligible V11**. Added only `V11` ready prep card (dep V10; Sonnet 5.6 High; resource `prep-tooling`; owns `scripts/concurrency-check.mjs`, new `tests/e2e-real/47-adaptive-host-admission.cjs`, `handoffs/V11.md`; explicit tooling/ownership only). **Current live guard and `parallelPlan.maxLanes = 3` are unchanged until V11 code is tested and published (pending activation).** Existing 3 lanes/leases untouched; `OCR-04` remains evidence-blocked (zero independent human labels, no duplicate prep); no `OCR-08` partition until actual code paths/runtime independence and migration proven. No product/test/config/DB/live change.
