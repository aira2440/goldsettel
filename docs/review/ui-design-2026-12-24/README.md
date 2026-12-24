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

Screens: `trades`, `trade-amendment`, `credit`, `netting`, `shares`, `allocation`, `carryover`, `reallocation`, `collection`, `surplus`, `masking`, `authority`, `members`, `members-customer`.

## Rules of this pack

- Built strictly on the approved Mockup B design system (Royal Navy & Gold, Vazirmatn, Persian RTL, grouped rail, sticky topbar, ribbon, mobile drawer, light/dark tokens verbatim from `docs/review/mockup-b/tokens.css`).
- All data is synthetic. No secrets, real customer data, production writes, receipts or external network calls.
- Open owner gates (Q-05, Q-07, Q-08, Q-09, Q-10, Q-11, Q-12, Q-14 and the Q-03 remainder) appear only as clearly-labelled design placeholders (`در انتظار تصمیم مالک`) with no default numbers, roles, options or policy.
- **Q-17 approvals remain pending.** Each screen in `../2026-12-23-ui-specs.md` has an approval row; owner approval is recorded with screen code, date and quote before its UI card may start.

## Companion documents

- `../2026-12-23-ui-specs.md` — authoritative per-screen specification (the file referenced by Q-17 in the decision list).
- `../2026-12-24-q17-ui-implementation-plan.md` — Sonnet-ready implementation plan, task cards, E2E scenarios, commands, rollback, DoD and kickoff prompts.
- `../2026-12-24-q17-ui-design-session-handoff.md` — session record, files changed, verification, next step (owner approval).
