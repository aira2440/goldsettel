# OCR-03 — Windows OCR toolchain preflight and reproducible local setup (prep) (revision 4.8, owner approval 2026-12-30 §AA)

- **Task / revision / owner gate:** `OCR-03` — preparatory card, status `ready`, `preparatory: true`, wave W0, `parallelClass: PARALLEL-SAFE`, resource `ocr-prep-toolchain`, `dependsOn: []`. Revision 4.8 APPROVED WITH CONDITIONS 2026-12-30 (`OWNER-DECISIONS.md` §AA; tracker rev 4.8 `revisionApproval` approved, `requiredFor` includes `OCR-03`). Owner gate: local/private tooling only; no product code, no tracker or application DB edit, no private data committed; parallel start only with runtime concurrency preflight ALLOW after V10 merged (V10-MERGED checkpoint reached). Model/effort: `claude-sonnet-5-6` / **high** (owner latest instruction 2026-12-31: Sonnet 5.6 HIGH supersedes the card's Medium). Mock-only; P01 real Kimia blocked; 18:00 Tehran cutoff unchanged; no real receipts, no paid provider, no receipt transmission, no network at test time (setup downloads only pinned tool binaries from upstream release/source and hash-verifies them).
- **Checkout / starting point:** isolated worktree `D:/Project/goldsettel-wt/OCR-03`, branch `plan/rev4.8/OCR-03`, starting SHA `7b37fb200813bc9e0813c440e30bfb35b0492203` (= HEAD at session start; `origin/main`). Implementation commit `85616e909a6f5ee9fa35db182f01294f8834f785` (parent `7b37fb2`; only 8 new files under `scripts/ocr-toolchain/`). Handoff commit follows this line (only `handoffs/OCR-03.md`); a docs-only SHA-record commit follows. Unrelated untracked `.claude/` (local memory) preserved, never staged. No tracker edit, no merge, no push in this lane (steward role not assigned; branch left local for steward integration).

## concurrencyPreflight

Run first, read-only, before any edit/build/test (bootstrap-only rule). Orchestrator acquired the genuine PID lease via V10; own lease verified active against this Claude process and decision ALLOW before work began.

- **Own process/lease:** `%TEMP%/gs-lane-locks/ocr-prep-toolchain.json` → `schema goldsettle-lane-lease-v1`, `resource ocr-prep-toolchain`, `task OCR-03`, `lane B`, `branch plan/rev4.8/OCR-03`, `pid 21864`, `acquiredAt 2026-12-30T23:39:52.264Z`. PID 21864 verified as this session's actual Claude process (`Win32_Process` CommandLine: `claude.exe --session-id 3ee65be0-592e-4cfd-870e-f139c86c3355 --name "GoldSettle OCR-03" --model claude-sonnet-5-6 --effort high ...`).
- **Runtime check:** `node scripts/concurrency-check.mjs --task OCR-03 --lane B --branch plan/rev4.8/OCR-03 --json` → **ALLOW**, exit 0 (`now` 2026-12-30T23:40:37Z): `taskStatus ready`, `wave W0`, `parallelClass PARALLEL-SAFE`, `resources ["ocr-prep-toolchain"]`, `requiredLocks ["ocr-prep-toolchain"]`, `ownedPaths ["scripts/ocr-toolchain/**"]`, `checkpoints [{V10-MERGED: reached true}]`, `blockers []`, `branchCheck.checked true`, warning `own lease active (resource ocr-prep-toolchain held by task OCR-03 lane B branch plan/rev4.8/OCR-03 pid 21864)`.
- **Other active leases (disjoint):** `C11I` lane A branch `plan/rev4.8/C11I` pid 7584 — `core-schema` + `telegram-owners`; `OCR-04` lane C branch `plan/rev4.8/OCR-04` pid 3036 — `ocr-prep-rules`. No shared resource with `ocr-prep-toolchain`; owned files disjoint (`scripts/ocr-toolchain/**` vs `server/*`/`docs/review/ocr-bank-inventory.md`/`scripts/ocr-corpus/*`); branch overlap check `checked: true`, no blockers. Lane count 2 other active tasks < max 3.
- **Heartbeats (explicit owner refresh):** `node scripts/concurrency-check.mjs heartbeat --task OCR-03 --lane B --branch plan/rev4.8/OCR-03 --pid 21864 --ttl-seconds 3600 --json` → ALLOW before setup stage (`heartbeatAt 2026-12-30T23:56:56.172Z`, `expiresAt 2026-12-31T00:56:56.172Z`) and before S09/final gates (`heartbeatAt 2026-12-31T00:01:22.836Z`, `expiresAt 2026-12-31T01:01:22.836Z`). Lease retained for the steward handover; not released by this lane.
- **Final preflight on frozen revision:** `node scripts/concurrency-check.mjs --task OCR-03 --lane B --branch plan/rev4.8/OCR-03 --json` at `2026-12-31T00:05:10.764Z` → **ALLOW** exit 0 (`taskStatus ready`, own lease active). Evidence `%TEMP%/gs-evidence/B/OCR-03/ocr03-prep-20261231/preflight-concurrency-final.json`.
- **File ownership:** only owned paths `scripts/ocr-toolchain/**` (8 new files) and this handoff touched; no overlap with C11I/OCR-04. No product code, tracker, existing test, config, progress.json or app DB changed.
- **DB / schema / ports / services:** no PostgreSQL connection, no schema change, `goldsettle_stage_local` untouched; no app/server/UI process started/stopped; no port bound; no Docker container touched; no GPU lock; no full backend suite or L3-real round (card verification is the single filtered S09 real-tool test only).
- **Decision: ALLOW — work performed only after active own lease and ALLOW were confirmed.**

## Scope and changed files

| File | Change |
|---|---|
| `scripts/ocr-toolchain/manifest.json` (new) | Pinned source manifest (`goldsettle-ocr-toolchain-manifest-v1`): Tesseract binary path/expected version; tessdata_best commit `62367fe704461011109aafb29855b0ebb74b6f3d`; 5 downloads with URL, source tag, byte size, SHA-256, extraction layout, required paths and version expectations (Poppler 26.09.0, ImageMagick 7.1.2-39 portable Q16 x64, ZBar 0.23.95 CLI, `fas` + `eng` traineddata). |
| `scripts/ocr-toolchain/setup.ps1` (new) | Reproducible per-user isolated install (default `%LOCALAPPDATA%\GoldSettle\ocr-toolchain`; `-ToolsDir`/`GOLDSETTLE_OCR_TOOLS_DIR` override; refuses a dir inside the git worktree). Verifies system Tesseract 5.4.0 (never modifies it), copies `configs/`+`tessconfigs/` into isolated tessdata, downloads/caches with fail-closed size+SHA-256 check before extraction (Windows bsdtar), extracts via staging dir, rejects missing required paths, writes `toolchain.lock.json` (versions, exe SHA-256, paths). Idempotent. No admin, no system-wide changes. |
| `scripts/ocr-toolchain/env.ps1` (new) | Dot-sourced session activation: sets `TESSDATA_PREFIX=<tools>\tessdata`, prepends isolated ImageMagick/Poppler/ZBar dirs to process `PATH`, `-ReceiptTools` sets `GOLDSETTLE_TEST_RECEIPT_TOOLS=1` (process-local only). Fails closed if not installed. |
| `scripts/ocr-toolchain/preflight.ps1` (new) | Read-only verification: lock/manifest consistency, traineddata + cached-archive SHA-256/size, extracted required paths, executable SHA-256 vs lock, version checks (tesseract + fas/eng via isolated `TESSDATA_PREFIX`, ImageMagick, pdfinfo, pdftoppm, zbarimg), PATH resolution to isolated dirs, and the synthetic smoke; JSON report (`goldsettle-ocr-toolchain-preflight-v1`). Exit 0 PASS / 2 FAIL. |
| `scripts/ocr-toolchain/smoke.py` (new) | Synthetic real-tool smoke (`goldsettle-ocr-toolchain-smoke-v1`, Python 3.14 + local Pillow, stdlib otherwise): generated receipt PNG + generated 1-page PDF driven through the exact `LocalReceiptTools` argument lists (magick → PPM → tesseract `-l fas+eng --psm 6/11 tsv`; pdfinfo → pdftoppm → tesseract; zbarimg). Synthetic data only. |
| `scripts/ocr-toolchain/run-s09.ps1` (new) | Activates env + `GOLDSETTLE_TEST_RECEIPT_TOOLS=1`, confirms isolated `fas`+`eng`, runs `dotnet test tests/GoldSettle.Tests --filter "FullyQualifiedName~S09RealPdfAndLocalOcrSmoke" --logger "console;verbosity=normal"`, optional log dir. |
| `scripts/ocr-toolchain/common.ps1` (new) | Shared PS 5.1 helpers (argv quoting + captured process runner, .NET SHA-256 helper, JSON reader, tools path resolver, repository-install refusal guard). |
| `scripts/ocr-toolchain/README.md` (new) | Pinned source table, isolated layout, usage (PowerShell + Git Bash equivalent), recorded observed versions/hashes/S09 result, safety notes. |
| `handoffs/OCR-03.md` (new) | This handoff (redacted, docs only). |

No other file touched. No product code, no tracker, no application DB, no new repo dependency (Windows PowerShell 5.1 + Python 3.14 stdlib/Pillow already present; bsdtar shipped with Windows 11).

## Pinned artifacts installed (outside the repo: `%LOCALAPPDATA%\GoldSettle\ocr-toolchain`)

| Component | Version / source | Pinned SHA-256 (manifest) | Installed exe SHA-256 (lock) |
|---|---|---|---|
| Tesseract binary (system, verified only; not modified) | `tesseract v5.4.0.20240606` (leptonica-1.84.1) at `C:\Program Files\Tesseract-OCR\tesseract.exe` | verified (version match) | `babb405f4366b480d02cd8ff2bac8d497170f6c1711ce6f3d5d8bf0fb7fa6ed9` |
| `fas.traineddata` | `tesseract-ocr/tessdata_best` @ commit `62367fe704461011109aafb29855b0ebb74b6f3d` | `99e420969b5ddd2cb135b416316a7ed417c59c4faf9e0d28941348f6448114df` (3,325,955 B) | same |
| `eng.traineddata` | `tesseract-ocr/tessdata_best` @ commit `62367fe704461011109aafb29855b0ebb74b6f3d` | `8280aed0782fe27257a68ea10fe7ef324ca0f8d85bd2fd145d1c2b560bcb66ba` (15,400,601 B) | same |
| ImageMagick portable Q16 x64 | `7.1.2-39` (`ImageMagick/ImageMagick` release `7.1.2-39`, `.7z`) | `8b84337dbd326ee28c691b53e184c6014c7ec9b977c8001b82d34a0136ffcf4e` (12,372,959 B) | `magick.exe` `99be9db91b086ffe303f97eefe56c4ccff0a1ffe1a8b721591243e5c76b74274` |
| Poppler | `26.09.0` (`oschwartz10612/poppler-windows` release `v26.09.0-0`) | `7a6f256a0ddf7536182246a5733331bf4677cbcc34f4663774947ad34556c8d0` (43,709,956 B) | `pdfinfo.exe` `0824a83354a331469be7d0c2ab3691af46bef6ed89799cbdc5fb532dc4886c72`; `pdftoppm.exe` `0c7853d56bc7a0679417b2f84d58608c1c381c4ec712b07c8e4e29d36582f67e` |
| ZBar CLI (`zbarimg`) | `0.23.95` (`mchehab/zbar` release `0.23.95`, `zbar-win_x86_64-VfW.zip`) | `40e01fb14cd8b02c99934a76a801ebd535c0a7f55d644a9d8fede0b71253ae09` (8,121,985 B) | `zbarimg.exe` `8f7f7cba718180de559f7863bbf97ea5fb72a0863150b49c921f1ce26ef9a551` |

Installed layout: `tessdata/{fas.traineddata,eng.traineddata,configs/,tessconfigs/}`, `imagemagick/magick.exe`, `poppler/poppler-26.09.0/Library/bin/{pdfinfo.exe,pdftoppm.exe}`, `zbar/bin/zbarimg.exe` (+ `libzbar-0.dll`, `libwinpthread-1.dll`), `downloads/` (verified cache), `toolchain.lock.json`. No file under `C:\Program Files`, no registry/PATH change, no MSI, no admin rights.

Notes/discoveries:

- The workstation `PSModulePath` is shadowed by another runtime's PowerShell modules, so `Get-FileHash` was not autoloaded during setup; `common.ps1` computes SHA-256 directly with `System.Security.Cryptography.SHA256` (no dependency on that cmdlet). No system setting changed.
- An unrelated Poppler 26.11.0 from another runtime is on the machine PATH; it was left untouched and is shadowed only inside an activated session (`env.ps1` prepends the isolated dirs; preflight asserts `path.*` resolution to the isolated dirs).
- ZXing: `zxing-cpp` v3.2.3 upstream publishes source only (no Windows binary), and `server/ReceiptTools.cs` invokes `zbarimg` (not ZXing); zbarimg satisfies the QR path. Recorded as a note, not a gap.
- `pdftoppm` prints `Syntax Error: No display font for 'Symbol'` on the minimal synthetic PDF but exits 0 and renders; `LocalReceiptTools` ignores stderr on exit 0. S09 (real path) passed.
- Optional `GOLDSETTLE_TEST_RECEIPT_QR` / `GOLDSETTLE_TEST_RECEIPT_PERSIAN` fixtures were not set; no private/real sample used. No claim of a real-QR decode test; zbarimg execution is exercised in smoke (exit 4 = no barcode) and in the S09 mixed-PDF comparison path.

## G0–G7 gate evidence

| Gate | Status | Evidence (commands, observed results) |
|---|---|---|
| G0 owner/UI gate | pass (recorded) | Preparatory card authorized by revision 4.8 APPROVED WITH CONDITIONS 2026-12-30 §AA (`OWNER-DECISIONS.md` §AA; tracker `OCR-03.ownerGate`); no separate UI/owner gate; runtime preflight ALLOW + own `ocr-prep-toolchain` lease active before work. |
| G1 build | pass (syntax) | Interpreted tools: PowerShell 5.1 parser on all 5 `.ps1` → `PASS common.ps1, env.ps1, preflight.ps1, run-s09.ps1, setup.ps1` (exit 0); `python -I` `ast.parse` `smoke.py` → `PASS smoke.py ast`; `manifest.json` parsed (5 downloads). Evidence `.../syntax-checks.log`. No compiled artifact/new repo dependency. |
| G2 L2 real-tool focused | pass | `setup.ps1` → exit 0 (5 artifacts downloaded + SHA-256 verified, extracted, lock written; idempotent re-run exit 0 "already installed"; repo-install guard refused exit 1, no dir created). `preflight.ps1` → **PASS (37/37 checks)**, exit 0: tesseract v5.4.0.20240606, `--list-langs` = `eng`,`fas` from isolated tessdata; ImageMagick 7.1.2-39; pdfinfo/pdftoppm 26.09.0; zbarimg 0.23.95; traineddata/cache/exe SHA-256 match; PATH resolves isolated dirs; synthetic smoke 8/8 (magick→PPM→tesseract psm6/11 text `amount: 800000 IRR fee: 200 IRR tracking: 00123456`; pdfinfo `Pages: 1`; pdftoppm→tesseract same text; zbarimg exit 4 no QR). `run-s09.ps1` → `GOLDSETTLE_TEST_RECEIPT_TOOLS=1 dotnet test tests/GoldSettle.Tests --filter "FullyQualifiedName~S09RealPdfAndLocalOcrSmoke"` → **Total 1, Passed 1, Failed 0, Skipped 0** (`BaselineTests.S09RealPdfAndLocalOcrSmoke [15 s]`, total 16.5 s, exit 0) on frozen commit `85616e9`. No host API/PostgreSQL required by this card (`LocalReceiptTools` + `ReceiptReader` only). Evidence `.../setup.log`, `setup-idempotent-and-guard.log`, `preflight-final.log`, `preflight-final.json`, `final-s09/s09-real-tool.log`. |
| G3 real browser→API→PostgreSQL E2E | n/a (recorded) | No screen, user journey, API, app or DB changed; local prep toolchain only. S09 real-tool path exercised in G2. |
| G4 regression | pass (scope-checked) | No existing product/test/harness/fixture file changed (`git diff --stat 7b37fb2..85616e9` = only 8 new files under `scripts/ocr-toolchain/`); existing `S09RealPdfAndLocalOcrSmoke` (previously tool-gated skip) now executed and passed 1/1 unchanged. Full backend suite and L3-real round not run: card verification is the single filtered S09 test, no product/API/DB surface changed (mock-only, feature-flag OFF rules untouched). No test removed/skipped/weakened. |
| G5 graphify | pass | Pre-edit `python scripts/code_graph.py`: 3728 nodes, 16207 edges, 122 communities (175 files). After final source edit, staged and rebuilt: `python scripts/code_graph.py` → **3743 nodes, 16244 edges, 130 communities** (+1 indexed file `scripts/ocr-toolchain/smoke.py`; PS1/JSON/MD not indexed); `python scripts/code_graph.py --check` → exit 0, **Graphify current: 176 files, source SHA256 `88bca2a6e85947e5d7d4ceb101e3740b0ac29433fc07a7d7664121b3dae70bd1`**. Impact: new standalone prep scripts, no runtime caller in `server/`/`web/` (not imported by product code); `graphify-out/` ignored, never committed. Evidence `.../graphify-final.log`, `graphify-check-final.log`. |
| G6 synthetic/mock safety | pass | Synthetic fixtures only (generated PNG/PDF in `%TEMP%`, cleaned up); no private receipts/labels/customer data, no secret values in diff; no paid provider; no receipt transmitted; no DB/API/Telegram/Kimia traffic; no production writes; tools installed per-user outside the repo (worktree install refused); no admin/system-wide change; unrelated untracked `.claude/` never staged; evidencing run id `ocr03-prep-20261231` under `%TEMP%/gs-evidence/B/OCR-03/`. |
| G7 handoff + commit + push | partial (local commit done; push deferred by role) | Implementation committed locally `85616e909a6f5ee9fa35db182f01294f8834f785` on `plan/rev4.8/OCR-03`; handoff commit follows (docs only). Tracker NOT edited, NOT pushed, NOT merged on this instruction (serialized integration steward not yet assigned). Remaining for steward: rebase/merge branch, update tracker `OCR-03` status/gates/commitSha, push to `origin/main`, verify remote SHA; until then branch/handoff remain local. |

## Commands and observed outputs (final Phase B, frozen commit `85616e9`)

- `node scripts/concurrency-check.mjs --task OCR-03 --lane B --branch plan/rev4.8/OCR-03 --json` → exit 0, `decision: ALLOW`.
- `node scripts/concurrency-check.mjs heartbeat ...` → ALLOW (expiry `2026-12-31T01:01:22.836Z`, ttl 3600).
- PowerShell parser (5 `.ps1`) → PASS ×5; `python -I` ast `smoke.py` → PASS; `manifest.json` → PASS (5 downloads).
- `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/ocr-toolchain/setup.ps1` → exit 0; re-run → exit 0 idempotent; `-ToolsDir <inside repo>` → refused exit 1, no dir created.
- `powershell ... preflight.ps1 -JsonOut %TEMP%/gs-evidence/B/OCR-03/ocr03-prep-20261231/preflight-final.json` → exit 0, **PASS (37/37)**; smoke 8/8.
- `powershell ... run-s09.ps1 -LogDir .../final-s09` → exit 0; `Passed BaselineTests.S09RealPdfAndLocalOcrSmoke [15 s]`, `Total tests: 1, Passed: 1, Failed: 0, Skipped: 0`, `Total time: 16.5140 Seconds`.
- `python scripts/code_graph.py` → 3743 nodes, 16244 edges, 130 communities; `--check` → exit 0, 176 files, source SHA256 `88bca2a6e85947e5d7d4ceb101e3740b0ac29433fc07a7d7664121b3dae70bd1`.
- `git status --short` before commits → only `?? .claude/` (untracked local memory) and new `scripts/ocr-toolchain/`.

## Test IDs (smoke steps 8/8 + preflight checks 37/37)

| ID | Setup | Expected | Observed | Status |
|---|---|---|---|---|
| preflight lock/manifest | installed lock + manifest | schema/toolsDir match | PASS | pass |
| preflight tesseract | system binary | v5.4.0.20240606, sha256 matches lock | PASS `babb405f…` | pass |
| preflight tessdata hashes | isolated fas/eng | size+sha256 match manifest | PASS both | pass |
| preflight configs | copied configs | `configs\tsv` exists | PASS | pass |
| preflight cache ×5 | downloads dir | size+sha256 match manifest | PASS ×5 | pass |
| preflight extract ×3 | extracted dirs | required paths exist | PASS ×3 | pass |
| preflight versions ×4 | exes | contains pinned version lines | PASS (magick/pdfinfo/pdftoppm/zbarimg) | pass |
| preflight exe hashes ×4 | exes | sha256 matches lock | PASS ×4 | pass |
| preflight list_langs | isolated `TESSDATA_PREFIX` | fas + eng, isolated dir named | PASS `eng | fas` | pass |
| preflight path ×4 | activated PATH | resolves isolated dirs | PASS ×4 | pass |
| smoke magick_png_to_ppm | synthetic PNG | exit 0, PPM P6 | exit 0, 702,015 B P6 | pass |
| smoke tesseract_png_psm6 / psm11 | magick PPM | exit 0, no failed-language, `00123456` (+`800000`) | text `amount: 800000 IRR fee: 200 IRR tracking: 00123456` | pass ×2 |
| smoke pdfinfo_page_count | synthetic PDF | exit 0, `Pages: 1` | exit 0, pages=['1'] | pass |
| smoke pdftoppm_pdf_to_ppm | synthetic PDF | exit 0, PPM P6 | exit 0, 8,802,017 B P6 | pass |
| smoke tesseract_pdf_psm6 / psm11 | pdftoppm PPM | exit 0, no failed-language, `00123456` (+`800000`) | same text | pass ×2 |
| smoke zbarimg_executes_no_qr | synthetic PNG | exit 0 or 4 | exit 4 (no barcode found) | pass |
| S09 real-tool | isolated toolchain, `GOLDSETTLE_TEST_RECEIPT_TOOLS=1` | test passes | `BaselineTests.S09RealPdfAndLocalOcrSmoke` Passed [15 s] | pass |

## Database / config / rollback

- **DB affected:** No. No schema version change (`CurrentSchemaVersion` untouched), no application DB connection/write (`goldsettle_stage_local` untouched), no migration, no config/credential change. App not started/stopped by this card.
- **Rollback:** revert commit `85616e9` (or drop branch before merge) to remove `scripts/ocr-toolchain/`; installed tools live outside the repo at `%LOCALAPPDATA%\GoldSettle\ocr-toolchain` and can be deleted independently (`downloads/` cache allows offline re-setup). Evidence run `%TEMP%/gs-evidence/B/OCR-03/ocr03-prep-20261231/` stays outside git; never commit `graphify-out` or evidence.

## Unresolved / steward handover

- Tracker `docs/review/2026-12-23-task-tracker.json` NOT modified by this lane (steward only): expected update `OCR-03` gates G0–G7 with this evidence, `commitSha` = implementation SHA `85616e9`, status `ready` → `done` only when verified by steward.
- Branch `plan/rev4.8/OCR-03` is committed locally only (not pushed, not merged); remote push / main integration deferred to the single serialized integration steward as instructed. Lease `ocr-prep-toolchain` (task OCR-03 lane B pid 21864) retained for steward handover; steward to release after integration.
- No next card started; selector/next-card decision is for a fresh orchestrator/steward. Do not start any other card from this session.

## Branch-ready record

- Implementation commit `85616e909a6f5ee9fa35db182f01294f8834f785` (parent `7b37fb200813bc9e0813c440e30bfb35b0492203`; 8 new files under `scripts/ocr-toolchain/`).
- Handoff commit `ca6b98d3319b2c1617cf15ffc2ef0e841d0038a9` (parent `85616e9`; only `handoffs/OCR-03.md`).
- This docs-only SHA-record commit follows `ca6b98d` and is the final branch HEAD reported in the session result. Nothing pushed; tracker/main untouched; lease `ocr-prep-toolchain` (task OCR-03 lane B, pid 21864) retained for the serialized integration steward. Branch is branch-ready for steward integration.