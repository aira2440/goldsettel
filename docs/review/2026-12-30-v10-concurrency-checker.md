# V10 — Concurrency safety gate: runtime checker CLI and exclusive lease registry

- **Card / approval:** `V10` (preparatory, tooling only) — revision 4.8 APPROVED with conditions 2026-12-30 (`OWNER-DECISIONS.md` §AA): V10 is first; no parallel development is permitted until V10 is merged and verified. No product code, no schema/application DB change, no network, no private data.
- **Files:** `scripts/concurrency-check.mjs` (new, CLI + exported module), `tests/test_concurrency_check.mjs` (new, `node:test`, temp dirs only), this note.
- **Lease registry:** outside the repository — `--leases-dir`, else `GOLDSETTLE_LANE_LOCKS_DIR`, else `<OS temp>/gs-lane-locks` (`%TEMP%/gs-lane-locks/<resource>.json`). A lease directory inside the repository is refused.

## Preflight (mandatory before any task edit)

```sh
node scripts/concurrency-check.mjs --task <ID> [--json]
```

Exit `0` = `ALLOW`; exit `2` = `REFUSE` (every blocker is printed as ` - <reason>`). Usage/configuration errors also exit `2`; `--help` exits `0`. Record the output in the handoff `concurrencyPreflight` section.

`check` evaluates, in order (all fail-closed):

1. **Tracker and approval** — tracker readable/valid (`tasks`/`order`), `planApproved === true`, `revisionApproval.approved` when the task is in `requiredFor`, task exists, `status === 'ready'` (a `done`, `blocked-*` or `deferred` task is refused).
2. **Dependencies** — every `dependsOn` exists, is `done`, has complete gate evidence (`G0`…`G7` each `pass` or `n/a` with non-empty evidence) and a non-empty `commitSha`.
3. **Required integration checkpoints** — `V10-MERGED`: required for every task except `V10`; reached only when `V10` is `done` with complete gate evidence (owner condition §AA). `E07-MERGED`: required for wave `W3`/`W4` non-preparatory tasks; reached when `E07` is `done` with complete gate evidence (plan §5.2 W3).
4. **Required locks** — declared `resources` plus implicit locks derived from `ownedFiles`: tracker file (`docs/review/2026-12-23-task-tracker.json`, progress trackers) → `tracker`; `server/RuntimeStore.cs`, `TransactionalStore.cs`, `Authorization.cs`, `Pilot.cs`, `Program.cs`, `Allocations.cs` → `core-schema`; `web/src/main.jsx`, `web/src/style.css` → `ui`; `RealE2EFixture.cs`, `tests/e2e-real/lib/harness.cjs`, `run-round.cjs`, `manifest.cjs`, `fixtures.cjs`, `tests/e2e/lib/**` → `fixture`; `ocr-service/**` → `ocr-service`. Aliases `ocr-project` → `ocr-service` and `tracker-merge` → `tracker` normalize the names used in plan §4.2/§4.3.
5. **Lease registry** — for each `*.json` lease file:
   - corrupt/malformed lease → blocker (explicit recovery required);
   - same task, same lane/branch (or plain `--task` without filters) → own lease (warning only; a stale own lease is a warning because the owner must refresh/release/recover it);
   - same task, other lane/branch → `duplicate task` blocker;
   - stale lease (expiry passed **or** recorded PID not alive) of another task → blocker naming holder and the explicit `recover-stale` remedy (stale leases are never auto-stolen);
   - active lease whose resource matches a required lock → `exclusive resource conflict` blocker (with an additional `schema migration in flight` blocker for a `core-schema` lease);
   - active lease whose holder's `ownedFiles` overlap the task's `ownedFiles` (exact path, directory prefix, or `*`/`**` glob) → `file ownership overlap` blocker;
   - lease holder task unknown in the tracker → blocker (file ownership cannot be verified);
   - active leases held by other tasks reach `parallelPlan.maxLanes` (default 3, `--max-lanes <n>` override) → `lane limit reached` blocker.
6. **Active branches/worktrees** — local branches `plan/rev4.8/*` and `worktree-*` not merged into `origin/main` (else `main`): unmerged diff overlapping the task's owned files → blocker; if the task locks/owns `core-schema` and an unmerged branch changes `server/RuntimeStore.cs`, `TransactionalStore.cs` or `Authorization.cs` → `schema migration in flight` blocker. The task's own `plan/rev4.8/<ID>` branch is skipped. A `--repo` path that is not a git repository skips this check with a warning (tests use temp dirs); a git failure inside a real repository is a blocker.

One holder per resource: any shared resource serializes cards, even when both are `PARALLEL-SAFE` (plan §5.2: "any shared resource forces SEQUENTIAL"; fail-closed default).

## Lease commands

| Command | Behaviour |
|---|---|
| `acquire --task <ID> --lane <lane> --branch <branch> --pid <session-pid> [--ttl-seconds N] [--now ISO]` | Runs the full check first; refuses (exit 2) without creating anything on any blocker. Creates one lease file per required resource (or `task:<ID>` for cards with no resources) with `O_CREAT|O_EXCL` (`wx`), rolling back newly created files on a race. Same task/lane/branch is an idempotent owner refresh. `--pid` is required and must be alive: it must be the long-lived lane/session process, never the short-lived CLI process. |
| `heartbeat --task <ID> [--lane] [--branch] [--pid] [--ttl-seconds N]` | Extends `heartbeatAt`/`expiresAt` on own leases; explicit owner refresh of a stale own lease is allowed and warned; refuses when no own lease exists, a corrupt lease file exists, or `--pid` (if given) is not alive. |
| `release --task <ID> [--lane] [--branch]` | Removes only leases whose `task` matches (and optional filters); never deletes another task's or corrupt lease; idempotent (`released: []`, exit 0). |
| `recover-stale --resource <resource> --actor <who> --reason <why> [--allow-corrupt]` | Explicit owner/integration-lane recovery of a stale lease only (expired or dead PID); refuses active leases. Appends a `goldsettle-lane-lease-recovery-v1` record to `<leases-dir>/recoveries.jsonl`, then removes the lease file. Corrupt lease files require `--allow-corrupt`. |
| `status` | Lists lease files as `active`, `stale` or `corrupt` with holder metadata (diagnostic, exit 0). |

Lease schema (`goldsettle-lane-lease-v1`): `schema, resource, task, lane, branch, pid, acquiredAt, heartbeatAt, expiresAt, ttlSeconds`.

## Examples

```sh
# Preflight a candidate card (read-only; no lease written)
node scripts/concurrency-check.mjs --task C11H --json

# Acquire leases in a lane (pass the long-lived session PID, not this CLI's PID)
node scripts/concurrency-check.mjs acquire --task C11H --lane telegram --branch plan/rev4.8/C11H \
  --pid <lane-session-pid> --ttl-seconds 3600

# Keep the lease alive, then release at completion
node scripts/concurrency-check.mjs heartbeat --task C11H --lane telegram --ttl-seconds 3600
node scripts/concurrency-check.mjs release --task C11H --lane telegram

# Explicit recovery of a stale lease by the integration lane
node scripts/concurrency-check.mjs recover-stale --resource telegram-owners \
  --actor integration-steward --reason "previous lane crashed; lease expired"
```

## Verification

- `node --test tests/test_concurrency_check.mjs` — 20 cases, temp dirs and synthetic trackers/leases only (ALLOW/REFUSE, dependency evidence, checkpoints, revision approval, exclusive locks, tracker lock, file overlap exact/directory/glob, duplicate task, stale expiry, stale dead PID, corrupt lease, recovery, heartbeat/release lifecycle, lane limit, active-branch overlap, schema migration in flight, usage/PID validation, lease dir inside repo refusal, real-tracker `C11G` REFUSE).
- `node scripts/concurrency-check.mjs --task C11G` — expected `REFUSE` (exit 2): `C11G` is already `done` and `V10-MERGED` is not reached; recorded in `handoffs/V10.md`.
