---
name: graphify
description: Map GoldSettle code dependencies locally and assess the impact of a change.
---
From the repository root, run `python scripts/code_graph.py` with Python 3.12 and uv.
Read graphify-out/GRAPH_REPORT.md and inspect relevant paths with
`uv tool run --from graphifyy==0.9.131 graphify query "Pilot"` (replace Pilot with the symbol).
Use graphify-out/graph.html for interactive inspection. Check relationships against code
and tests, especially inferred links and files with no extracted symbols.
Never index local data, configs, messages or receipts. Do not run full-folder semantic extraction.
Refresh after changes. Keep generated files local.
After staging final source edits rerun the build and verify with `python scripts/code_graph.py --check`. Record the result in the task handoff.
