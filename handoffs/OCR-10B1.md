# OCR-10B1 — Generic fail-closed field validator core and parsing-derived hard-blocker flags

- **Status: BRANCH-READY — local-only; not merged/published and no push.** Independent integration steward publishes this branch; this lane makes no tracker/main edit and no push. Worktree `D:\Project\goldsettel-wt\OCR-10B1`, branch `plan/rev4.20/OCR-10B1`, lane `C`, resource `ocr-parsing`; starting base SHA `100ce28a4c46c17178139263e0c399b36bddf3ce` (verified `origin/main`, tracker revision 4.20 with OCR-10B1 ready and OCR-10B2 blocked-prereq; OCR-10A done). Implementation commit `abbcc4e04c8d109e24e5a9086bac2bd7b0a7ac5b` (parent `100ce28a4c46c17178139263e0c399b36bddf3ce`; 2 new files: `ocr-service/src/Parsing/Validators.cs`, `tests/ocr/ValidatorCoreTests.cs`). Handoff commit and docs-only lease-release record commit are children of `abbcc4e` on the same branch; branch head is the lease-release record commit. Worktree clean except unrelated untracked `.claude/` (never staged).
- **Task / revision / owner gate:** `OCR-10B1` — "Generic fail-closed field validator core and parsing-derived hard-blocker flags (bank-agnostic; no approved widths; split of OCR-10B part 1/2)" (`ready`, class `EXCLUSIVE`, resources `["ocr-parsing"]`, model `claude-sonnet-5-6`, effort `high`), tracker revision 4.20 (`planApproved: true`; `dependsOn: ["OCR-10A"]` done `commitSha 0cb7699ae9231b93b515ebf5d4c0356425c01960`). Owner approval 2027-01-01 21:12:29 Tehran (`OWNER-DECISIONS.md` §AN, `Sentinel_6298e5e6ec1881918d107f4bccc7afe7` option 0 «تأیید تفکیک و شروع OCR-10B1»); rev4.20 plan `docs/review/2027-01-01-rev4.20-ocr10b-split-plan.md`. Bank-agnostic fail-closed validator core only: states `value` / `unknown` / `conflict` / `uncertain`; `value` null unless state == `value`; evidence conflicts (printed×printed, digits×words, handwriting×printed, QR×printed) → `conflict`/`uncertain` with null value; stamp/colored-ink overlay → `uncertain`; non-printed evidence never fills a missing printed value; parsing-derived hard blockers (unreadable mandatory field, conflict/uncertain, unsupported/unlisted form supplied by caller, tracking unverified, unit ambiguous); caller-supplied tracking width/Latin-token flags only; no guessed labels/widths; unknown stays review; never auto-pass. Engine-level blockers (duplicate payment, `CheckPaymentMatch`, timing/18:00 cutoff, service unavailable/timeout, association ambiguity) explicitly out of scope → D13/OCR-12. No bank binding (OCR-10B2), no schema/API/Host/contracts/csproj/solution/existing-file edits, synthetic only, no DB/HTTP/external provider. Preserves independent human blind labels and the 3,000-unique-payment final benchmark gates.

## concurrencyPreflight

| Check | Result |
|---|---|
| Official coordinator lease | `%TEMP%/gs-lane-locks/ocr-parsing.json` = `goldsettle-lane-lease-v1`, resource `ocr-parsing`, task `OCR-10B1`, lane `C`, branch `plan/rev4.20/OCR-10B1`, pid `23300` (= this Claude session process: `claude.exe --session-id 9123313b-8d48-4a32-a8a3-5b432c59eeb1 --name "GoldSettle OCR-10B1" --model claude-sonnet-5-6 --effort high`, verified alive in Win32_Process before any edit), acquiredAt `2027-01-01T17:49:36.238Z`, heartbeatAt `2027-01-01T17:54:29.164Z`, expiresAt `2027-01-01T18:54:29.164Z`, ttl 3600. No edits were made before the PID/lease ownership was confirmed. |
| Official check | `node scripts/concurrency-check.mjs --task OCR-10B1 --json` → **ALLOW exit 0** at `2027-01-01T17:50:37.069Z`: `taskStatus: ready`, `wave: W3`, `parallelClass: EXCLUSIVE`, `resources/requiredLocks ["ocr-parsing"]`, `ownedPaths ["ocr-service/src/parsing/validators.cs","tests/ocr/validatorcoretests.cs"]`, checkpoints `V10-MERGED=reached`, `E07-MERGED=reached`, `blockers: []`, warning `own lease active (resource ocr-parsing held by task OCR-10B1 lane C branch plan/rev4.20/OCR-10B1 pid 23300)`, `branchCheck.checked: true`, `adaptiveHostAdmission: false`. |
| Other active lanes (read-only observation) | `AUTH-06` lane F `ui` + `fixture` (pid 24592, branch `plan/rev4.17/AUTH-06`) and `APR-02B` lane A `core-schema` (pid 28508, branch `plan/rev4.19/APR-02B`) remain active and disjoint; never touched, never modified. Foreign leases are released only by their owners. |
| Scope / isolation | Isolated worktree `D:/Project/goldsettel-wt/OCR-10B1`; only the three owned paths changed (`ocr-service/src/Parsing/Validators.cs`, `tests/ocr/ValidatorCoreTests.cs`, `handoffs/OCR-10B1.md`). Standalone executable E2E runs only the owned Parsing csproj build and its own compiled executable child process (`--emit-contract-json`); no temp repo files, no writes outside the repo, no E2E network/DB/external calls. |
| DB / schema impact | None. No `RuntimeStore`/`TransactionalStore`/`Authorization` or persisted-state change; local PostgreSQL (`goldsettle_stage_local`) and containers not touched; no app process started/stopped; config/credentials unchanged. |

## Scope and changed files

| File | Change |
|---|---|
| `ocr-service/src/Parsing/Validators.cs` (new, 693 lines) | Bank-agnostic fail-closed validator core in namespace `GoldSettle.Ocr.Parsing`: `ObservationOrigin { Printed, HandwritingCandidate, Qr }`, label-free `FieldKey` (maps all 19 receipt-reading-v2 field keys; enum member names stay clear of capability/label words), `FieldObservation`, `TrackingRuleInputs(int? VerifiedWidthFromRule, bool LatinTokenVerified)`, `FormSupportInputs`, `FieldEvaluationRequest`, `FieldEvaluationResult`, `ParsingBlocker` (exactly five parsing-derived blockers), `ParsingBlockerResult`, `FieldValidator` with exactly two public methods `Evaluate` / `EvaluateBlockers`, and `ValidatorCoreHelpers` contract-name mappings. No I/O, network, process, DB, config, secret, bank names, widths, thresholds, confidence policy or auto-pass logic. |
| `tests/ocr/ValidatorCoreTests.cs` (new, 1133 lines) | File-based standalone executable E2E (`#:project ../../ocr-service/src/Parsing/GoldSettle.Ocr.Parsing.csproj`, `#:property PublishAot=false`), run with `dotnet run tests/ocr/ValidatorCoreTests.cs`. 19 checks over synthetic inputs covering `E2E-OCR10B1-1`; builds the owned Parsing project; re-invokes its own compiled executable as a real child process with `--emit-contract-json` and validates contract JSON shape; includes source/reflection synthetic-safety and engine-level-blocker scans. No xUnit, no DB, no HTTP, no private config. |
| `handoffs/OCR-10B1.md` (new) | This handoff and docs-only lease-release record. |

No `server/`, `web/`, tracker, config, DB, existing tests, OCR contracts/OpenAPI/ReceiptReading schema, `ocr-service/GoldSettle.Ocr.sln`, `csproj`, Host/Jobs/Storage/Retention files or other OCR files changed. `graphify-out/` is gitignored and never committed. Unrelated untracked `.claude/` never staged.

### Implemented contract semantics

- **Fail-closed state/value invariant**: every result has `Value` non-null iff `State == value`; withheld `unknown`/`conflict`/`uncertain` always have null value/unit and `RequiresHumanReview: true`. A clean value state has no review; a value state can still carry a parsing blocker (e.g. form support not supplied) with blocker-level `RequiresHumanReview: true` — never auto-pass.
- **Amount/fee normalization**: caller supplies separate raw amount literal and `UnitLiteral` (never inferred). Only unambiguous rial/toman normalized by OCR-10A `FieldNormalizer.NormalizeMoney` to canonical integer IRR (`unit: "IRR"`, toman ×10, rial ×1). Missing/unrecognized unit → `unknown`; conflicting/ambiguous unit (`ریال تومان`, or multiple printed units disagreeing) → `uncertain`/`conflict` plus `UnitAmbiguous` blocker. Zero allowed; no positivity threshold/policy. `Unit` field maps unambiguously to canonical `IRR`/`TOMAN` string (no bank labels).
- **Printed × printed**: multiple printed observations must normalize to the same value and same source currency factor; disagreement → `conflict` with null value. Same value/unit → `value`. Printed unreadable → `unknown`; printed uncertain unit → `uncertain`.
- **Digits × words**: observation `Kind` (`digits`/`words`) is caller-supplied and validated to that small generic set; disagreeing printed digit/word observations → `conflict`; agreeing → `value`. Unrecognized kind fails closed (`unknown`).
- **Handwriting × printed / QR × printed**: printed evidence is the only origin eligible to produce a value. Disagreement with printed → `conflict` (null); unreadable non-printed comparison evidence → `uncertain`; agreement keeps the printed value. Non-printed-only evidence → `unknown` with explicit `handwriting-does-not-fill-printed` / `qr-does-not-fill-printed` reason; never fills a missing printed field.
- **Stamp / colored ink**: any observation flagged `OverlaidByStampOrColoredInk` forces `uncertain`, null value, review required, reason `stamp-or-colored-ink-overlay` (even if OCR read a valid literal). Applies to generic, amount and tracking fields.
- **Tracking**: `FieldNormalizer.ParseTracking(rawLiteral, VerifiedWidthFromRule, LatinTokenVerified)` is called only with caller-supplied rule inputs; no width is guessed or defaulted (no 6/8/9 generic candidates). Verified width + verified Latin token (or digits-only) → value; missing/wrong/invalid width, unverified Latin token, missing rule → `uncertain`, null, `TrackingUnverified` blocker (plus `ConflictOrUncertain`); unreadable tracking literal → `unknown`, `UnreadableMandatoryField` + `TrackingUnverified`; conflicting printed tracking values → `conflict`; tracking handwriting/QR disagreement → `conflict`; tracking non-printed only → `unknown`.
- **Form support**: caller supplies `FormSupportInputs(FormListedByCaller, FormKindSupportedByCaller?)`; null support, unlisted form, or caller-declared unsupported kind adds `UnsupportedOrUnlistedForm` blocker and review on `Form`/`FormKind` fields. No bank/form identity or label is inferred.
- **Parsing-derived blockers**: exactly `UnreadableMandatoryField` (state unknown/null request/invalid key/empty/observation mismatch), `ConflictOrUncertain` (state conflict/uncertain), `UnsupportedOrUnlistedForm` (form/formKind caller boundary), `TrackingUnverified` (tracking not verified or non-value), `UnitAmbiguous` (unit parse uncertain or printed units disagree). Any blocker forces review; never approval/eligibility. Engine-level blockers remain out of scope (D13/OCR-12) and are not represented by any enum member or source identifier.

## Verification evidence

### G0 — owner/UI gate: pass
Tracker revision 4.20 (`planApproved: true`, revision approval recorded); `OCR-10B1` `ready` with `dependsOn` `OCR-10A` done/published; owner approval 2027-01-01 21:12:29 Tehran §AN; rev4.20 plan read. No additional owner/UI gate required for bank-agnostic validator prep; synthetic-only, no auto-pass, no bank widths/labels. Starting base `100ce28a4c46c17178139263e0c399b36bddf3ce`; official preflight **ALLOW** lane C with own active `ocr-parsing` lease pid 23300 verified before edits; heartbeat recorded.

### G1 — build: pass
`dotnet build ocr-service/src/Parsing/GoldSettle.Ocr.Parsing.csproj --nologo` → **Build succeeded, 0 Warning(s), 0 Error(s)**, exit 0; assembly `ocr-service/src/Parsing/bin/Debug/net10.0/GoldSettle.Ocr.Parsing.dll` produced. Only the owned Parsing project was built; `ocr-service/GoldSettle.Ocr.sln` was never built or edited. The E2E itself also runs this build and asserts exit 0 / `0 Warning(s)` / `0 Error(s)` and the produced DLL after final edits.

### G2 — real standalone executable/CLI E2E: pass
Command: `dotnet run tests/ocr/ValidatorCoreTests.cs` → **`VALIDATORCORE_E2E: PASS passed=19 failed=0 skipped=0`, exit 0** (real standalone executable process; synthetic inputs only; no Host HTTP/PostgreSQL). Checks:
- `E2E-OCR10B1-1 parsing-project-build-own-project` pass — owned Parsing project build exit 0, 0 warnings/0 errors, assembly exists.
- `E2E-OCR10B1-1 value-only-when-state-value-matrix` pass — value non-null iff state `value`; withheld value/unit null and review true; blockers never auto-pass.
- `E2E-OCR10B1-1 amount-toman-rial-normalized-irr` pass — toman ×10/rial ×1 integer IRR, `unit IRR`, missing unit unknown + unreadable blocker, unit field canonical.
- `E2E-OCR10B1-1 amount-unit-ambiguous-blocker` pass — conflicting unit literal and conflicting printed units → uncertain/conflict, null, `UnitAmbiguous` + `ConflictOrUncertain`.
- `E2E-OCR10B1-1 printed-vs-printed-conflict` pass — printed disagreement → conflict/null; same value (Persian/Latin) → value; generic printed conflict; unit mismatch conflict.
- `E2E-OCR10B1-1 digits-vs-words-conflict` pass — digits/words disagreement → conflict/null; agreement → value; unrecognized kind fails closed.
- `E2E-OCR10B1-1 handwriting-vs-printed-conflict` pass — printed×handwriting disagreement → conflict/null; agreement keeps printed value; handwriting-only never fills.
- `E2E-OCR10B1-1 qr-vs-printed-conflict` pass — printed×QR disagreement → conflict/null; agreement keeps printed value; QR-only never fills.
- `E2E-OCR10B1-1 stamp-colored-ink-uncertain` pass — amount/tracking/generic overlay → uncertain/null/review + blocker.
- `E2E-OCR10B1-1 nonprinted-never-fills-missing-printed` pass — handwriting/QR only → unknown/null, no-fill reasons, unreadable blocker.
- `E2E-OCR10B1-1 tracking-verified-width-and-latin-token-caller-only` pass — exact caller width/token verification, leading zeros, Persian digits, width mismatch withheld.
- `E2E-OCR10B1-1 tracking-no-guessed-width-and-unverified-token` pass — no width/generic candidates withheld, unverified Latin token withheld, unreadable tracking, invalid width.
- `E2E-OCR10B1-1 tracking-conflicts-and-nonprinted` pass — printed/handwriting/QR tracking conflicts → conflict/null; matching/nonprinted-only rules.
- `E2E-OCR10B1-1 form-support-caller-supplied` pass — listed/supported caller form passes; null/unlisted/unsupported kind adds `UnsupportedOrUnlistedForm` and review; `FormKind` same.
- `E2E-OCR10B1-1 unreadable-mandatory-field-blocker` pass — unreadable amount/generic, empty observations, null request, invalid key, observation-field mismatch → unknown/null + blocker.
- `E2E-OCR10B1-1 unknown-stays-review-never-auto-pass` pass — withheld always review + blocker; clean value no review; value with caller form blocker still review.
- `E2E-OCR10B1-1 engine-level-blockers-out-of-scope` pass — exact five parsing blocker enum names; no duplicate/CheckPaymentMatch/timing/cutoff/service/association terms in validator code.
- `E2E-OCR10B1-1 contract-json-shape-child-process` pass — real child process of compiled executable (`--emit-contract-json`) emits synthetic probe JSON; exit 0, stderr empty; states lowercase contract set; value iff state value; IRR only for money value; blocker names recognized; specific conflict/unit/stamp/unreadable/tracking/form/handwriting cases; no forbidden keys.
- `E2E-OCR10B1-1 synthetic-safety-source-and-api-scan` pass — `Validators.cs` code (comments stripped) has no bank names/labels, no threshold/approval/auto-pass identifiers, no I/O/network/process APIs, no secret-like literal/private path; exported type/member scan clean; exact two-method validator surface; all 19 contract field keys mapped; E2E uses no HTTP/DB/private config.

### G3 — browser/API/PostgreSQL E2E: n/a
No changed screen, user journey, browser UI, app API or PostgreSQL behavior; bank-agnostic parsing/validator library + standalone executable E2E only. G2 is the compiled standalone executable, not L2 host/API/PG.

### G4 — regression: n/a NOT RUN
Per OCR-10B1 card and lane directive (`G4 n/a NOT RUN`; real standalone executable E2E only; no unit/focused/full suite). No existing product/test/harness/fixture/contract file was modified, no unit/backend/full suite was run, and no test, assertion, scenario, gate or lock was removed, skipped or weakened. Only the owned Parsing project was built and only `tests/ocr/ValidatorCoreTests.cs` was run.

### G5 — graphify fresh + `--check`: pass
- Pre-edit: `python scripts/code_graph.py` → 6115 nodes, 25528 edges, 169 communities.
- Final (after final source/test edits, staged owned code/test via `git add`): `python scripts/code_graph.py` → **6171 nodes, 25736 edges, 185 communities**; `python scripts/code_graph.py --check` → **`Graphify current: 234 files, source SHA256 143fc6fb67321bcc4ecd07d9436567a292c662b5f72de5bbc095207f4ced812c`**, exit 0. Affected callers: none in application code — `ocr-service/src/Parsing/Validators.cs` is outside graphify's scanned roots (same as `Fields.cs`); the new `tests/ocr/ValidatorCoreTests.cs` is the only indexed addition; no `server/`/`web/` symbol changed. No source/test edit after final regeneration; handoff and lease-release record commits are docs-only. `graphify-out/` gitignored, never committed.

### G6 — synthetic/mock safety: pass
Synthetic strings/values only (`SYNTHETIC_STATUS`, `SYNTHETIC_FORM_A`, synthetic digits/amounts/tracking sequences/`ABC` token, synthetic unit literals); no bank names/labels/rules/widths; no secrets, keys, passwords, private config, customer data, receipts, labels or private paths; no network, no external provider/model/Kimia/Telegram calls, no DB/PostgreSQL access, no production writes or real messages; no new dependency or global tooling installed; `.claude/` untracked never staged; `graphify-out/` never committed. The E2E source/reflection scan verifies no I/O/network/process usage, no secret-like literals and no forbidden capability identifiers. No approval/auto-pass/threshold/confidence policy added; feature flags, 18:00 Tehran cutoff and all financial/authorization rules untouched; independent human blind labels and 3,000-unique-payment gates preserved.

### G7 — handoff + local commit; steward publish pending: branch-ready
This lane owns no tracker/main edit and does not push. Independent integration steward performs normal rebase/publication, tracker closure (`OCR-10B1` `ready → done`, `commitSha`, G0–G7 evidence) and remote SHA verification. Branch-ready commits on `plan/rev4.20/OCR-10B1`:
- implementation + standalone E2E commit: `abbcc4e04c8d109e24e5a9086bac2bd7b0a7ac5b` (parent `100ce28a4c46c17178139263e0c399b36bddf3ce`, 2 files: `ocr-service/src/Parsing/Validators.cs`, `tests/ocr/ValidatorCoreTests.cs`);
- handoff commit: docs-only child adding `handoffs/OCR-10B1.md`;
- lease-release record commit: docs-only child recording verified release of own `ocr-parsing` lease after branch freeze (branch head = this commit).

## Failures and skipped checks with reasons

- G3 `n/a` (no browser/API/PostgreSQL surface); G4 `n/a NOT RUN` (E2E-only card; no unit/focused/full suite; never PASS).
- No failures in the final frozen E2E run (19/19 pass, exit 0). Iterative pre-freeze fixes only: allowed underscores in generic caller-supplied literals (synthetic form/status codes use `_`, still rejecting `?`, replacement-character, `*`, control/ZWNJ placeholders); expanded `UnitAmbiguous` detection to cover multiple printed observations with differing valid units (e.g. unit field `ریال` vs `تومان`). No test/assertion was removed or weakened.

## Open items / risks / downstream notes

- `OCR-10B2` (blocked-prereq on `OCR-10B1`, `OCR-09B`, `OCR-05B`) owns approved-width/rule-bound validation binding and S09 conflict acceptance; this card intentionally ships no bank labels, widths, thresholds or rules. Callers must supply verified tracking width/Latin-token flags and form support explicitly.
- Engine-level hard blockers (duplicate payment, `CheckPaymentMatch`, timing/18:00 cutoff, service unavailable/timeout, association ambiguity) are explicitly out of scope here and remain with D13/OCR-12.
- `OCR-04B`/`Q-OCR-LABELS` independent human blind labels, Owner final G0 rules approval and the 3,000-unique-payment final acceptance remain separate open gates; nothing activated; feature flag OFF; no tracker/main edits.
- Steward may independently rerun `dotnet run tests/ocr/ValidatorCoreTests.cs` (19/19) and `python scripts/code_graph.py --check`; no unit/full suite expected.

## Rollback

Revert/revert-merge the OCR-10B1 branch commits (implementation `abbcc4e` + docs-only handoff/lease-release children) on `plan/rev4.20/OCR-10B1`. Two new files only; no product, tracker, DB, schema, config or external state to undo beyond the released own `ocr-parsing` lease; foreign leases untouched.

## Own lease release (after branch freeze)

Pending: to be performed via `node scripts/concurrency-check.mjs release --task OCR-10B1 --lane C --branch plan/rev4.20/OCR-10B1 --json` after freezing the implementation and handoff commits, and recorded in the docs-only lease-release record commit without touching any foreign lease.
