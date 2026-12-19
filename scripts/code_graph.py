"""Build the GoldSettle code graph from tracked source only."""
import json
from pathlib import Path
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / "graphify-out"
CLI = ["uv", "tool", "run", "--from", "graphifyy==0.9.131", "graphify"]


def main():
    tracked = subprocess.check_output(
        ["git", "ls-files", "-z", "--", "server", "web/src", "tests", "scripts"],
        cwd=ROOT,
    ).decode().split("\0")
    with tempfile.TemporaryDirectory(prefix="gs-code-") as work:
        snapshot = Path(work)
        for name in filter(None, tracked):
            src = ROOT / name
            if (src.suffix.lower() not in {".cs", ".js", ".jsx", ".ts", ".tsx", ".mjs", ".cjs", ".py"}
                    or not src.is_file() or src.is_symlink() or not src.resolve().is_relative_to(ROOT)):
                continue
            dst = snapshot / name
            dst.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(src, dst)
        subprocess.run([*CLI, "update", "."], cwd=work, check=True)
        generated = snapshot / "graphify-out"
        data = json.loads((generated / "graph.json").read_text(encoding="utf-8"))
        if not data.get("nodes"):
            raise RuntimeError("Graphify produced an empty graph")
        OUT.mkdir(exist_ok=True)
        for filename in ["graph.json", "graph.html", "GRAPH_REPORT.md"]:
            src = generated / filename
            if src.is_file():
                shutil.copyfile(src, OUT / filename)
        print(f"{len(data['nodes'])} nodes, {len(data.get('links',data.get('edges',[])))} edges in {OUT}")


if __name__ == "__main__":
    main()
