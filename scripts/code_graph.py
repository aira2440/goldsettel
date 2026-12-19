"""Build the GoldSettle code graph from tracked source only."""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / "graphify-out"
CLI = ["uv", "tool", "run", "--from", "graphifyy==0.9.131", "graphify"]


ARTIFACTS = ("graph.json", "graph.html", "GRAPH_REPORT.md")
STAMP = OUT / "manifest.json"


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true", help="Fail if the graph is stale or missing")
    args = parser.parse_args()
    inputs = {}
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
            inputs[name] = digest(dst)
        signature = hashlib.sha256(json.dumps(inputs, sort_keys=True).encode()).hexdigest()
        if args.check:
            if not STAMP.is_file() or not all((OUT / f).is_file() for f in ARTIFACTS):
                raise SystemExit("Graphify output missing. Run python scripts/code_graph.py")
            expected = {"sources": signature, "outputs": {f: digest(OUT / f) for f in ARTIFACTS}}
            if json.loads(STAMP.read_text(encoding="utf-8")) != expected:
                raise SystemExit("Stale Graphify output. Run python scripts/code_graph.py")
            print(f"Graphify current: {len(inputs)} files, source SHA256 {signature}")
            return
        subprocess.run([*CLI, "update", "."], cwd=work, check=True)
        generated = snapshot / "graphify-out"
        data = json.loads((generated / "graph.json").read_text(encoding="utf-8"))
        if not data.get("nodes"):
            raise RuntimeError("Graphify produced an empty graph")
        OUT.mkdir(exist_ok=True)
        manifest = {"sources": signature, "outputs": {f: digest(generated / f) for f in ARTIFACTS}}
        for filename in ARTIFACTS:
            shutil.copyfile(generated / filename, OUT / filename)
        STAMP.write_text(json.dumps(manifest), encoding="utf-8")
        print(f"{len(data['nodes'])} nodes, {len(data.get('links',data.get('edges',[])))} edges in {OUT}")


if __name__ == "__main__":
    main()
