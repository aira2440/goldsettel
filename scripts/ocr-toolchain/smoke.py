#!/usr/bin/env python3
"""Synthetic local OCR toolchain smoke for GoldSettle card OCR-03 (prep card).

Mirrors the exact child-process invocations of server/ReceiptTools.cs (LocalReceiptTools)
against synthetic data only: a generated receipt PNG and a generated one-page PDF. No private
receipts, no network, no database, no product code.

Expects the isolated toolchain to be active in the environment: PATH resolves magick, pdfinfo,
pdftoppm, tesseract and zbarimg, and TESSDATA_PREFIX points at a tessdata dir with fas + eng.
Activate with `scripts/ocr-toolchain/env.ps1` (see setup.ps1).

Exit codes: 0 = all steps passed; 1 = at least one step failed.
"""
import argparse
import json
import os
import shutil
import subprocess
import sys
import tempfile
import time
from pathlib import Path

SCHEMA = "goldsettle-ocr-toolchain-smoke-v1"

# Arguments mirrored from server/ReceiptTools.cs.
MAGICK_ARGS = [
    "-limit", "thread", "1", "-limit", "memory", "128MiB", "-limit", "map", "0",
    "-limit", "disk", "0", "-limit", "width", "6000", "-limit", "height", "6000",
    "png:-[0]", "-background", "white", "-alpha", "remove", "-colorspace", "sRGB",
    "-resize", "2400x2400>", "-depth", "8", "ppm:-",
]
PDFINFO_ARGS = ["-"]
PDFTOPPM_ARGS = ["-f", "1", "-l", "1", "-singlefile", "-hide-annotations", "-scale-to", "2000", "-"]
ZBARIMG_ARGS = ["--quiet", "--xml", "--nodbus", "-Sdisable", "-Sqrcode.enable", "-"]


def tesseract_args(psm):
    return ["stdin", "stdout", "-l", "fas+eng", "--psm", psm, "tsv"]


def child_env():
    env = dict(os.environ)
    env["LC_ALL"] = "C"
    env["OMP_THREAD_LIMIT"] = "1"
    return env


def resolve(name, env):
    """Resolve a bare tool name via the active PATH (what LocalReceiptTools does implicitly)."""
    found = shutil.which(name, path=env.get("PATH"))
    return found


def run_tool(tool_name, exe, args, input_bytes, env, timeout=120):
    if not exe:
        return {"tool": tool_name, "exe": None, "exitCode": None, "stdout": b"", "stderr": b"", "error": "not found on PATH"}
    try:
        proc = subprocess.run([exe] + list(args), input=input_bytes, stdout=subprocess.PIPE,
                              stderr=subprocess.PIPE, env=env, timeout=timeout)
        return {"tool": tool_name, "exe": exe, "exitCode": proc.returncode, "stdout": proc.stdout,
                "stderr": proc.stderr, "error": None}
    except subprocess.TimeoutExpired:
        return {"tool": tool_name, "exe": exe, "exitCode": None, "stdout": b"", "stderr": b"", "error": "timeout"}
    except OSError as exc:
        return {"tool": tool_name, "exe": exe, "exitCode": None, "stdout": b"", "stderr": b"", "error": str(exc)}


def make_receipt_png(path):
    from PIL import Image, ImageDraw, ImageFont

    image = Image.new("RGB", (900, 260), "white")
    draw = ImageDraw.Draw(image)
    font = None
    for candidate in ("C:/Windows/Fonts/arial.ttf", "C:/Windows/Fonts/segoeui.ttf", "C:/Windows/Fonts/tahoma.ttf"):
        if os.path.exists(candidate):
            font = ImageFont.truetype(candidate, 34)
            break
    if font is None:
        font = ImageFont.load_default(size=34)
    for index, line in enumerate(["amount: 800000 IRR", "fee: 200 IRR", "tracking: 00123456"]):
        draw.text((30, 30 + index * 70), line, fill="black", font=font)
    image.save(path, "PNG")


def make_receipt_pdf():
    """Minimal synthetic one-page PDF (same Helvetica lines as ReceiptTests.MakePdf)."""
    text = ("BT /F1 23 Tf 40 280 Td (amount: 800000 IRR) Tj 0 -45 Td (fee: 200 IRR) Tj "
            "0 -45 Td (tracking: 00123456) Tj ET")
    page = ("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 450 330] "
            "/Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>")
    objects = [
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        page,
        "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        f"<< /Length {len(text)} >>\nstream\n{text}\nendstream",
    ]
    out = "%PDF-1.4\n"
    offsets = []
    for number, body in enumerate(objects, start=1):
        offsets.append(len(out))
        out += f"{number} 0 obj\n{body}\nendobj\n"
    xref = len(out)
    out += f"xref\n0 {len(objects) + 1}\n0000000000 65535 f \n"
    for offset in offsets:
        out += f"{offset:010d} 00000 n \n"
    out += f"trailer << /Size {len(objects) + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n"
    return out.encode("ascii")


def tsv_words(tsv_bytes):
    words = []
    for record in tsv_bytes.decode("utf-8", "replace").split("\n")[1:]:
        columns = record.split("\t", 12)
        if len(columns) == 12 and columns[0] == "5" and columns[11].strip():
            words.append(columns[11].strip())
    return words


def main(argv=None):
    parser = argparse.ArgumentParser(description="Synthetic OCR toolchain smoke (OCR-03).")
    parser.add_argument("--json-out", help="write the JSON report to this path")
    parser.add_argument("--keep", action="store_true", help="keep the synthetic temp directory")
    options = parser.parse_args(argv)

    env = child_env()
    started = time.time()
    temp_dir = Path(tempfile.mkdtemp(prefix="gs-ocr-smoke-"))
    steps = []
    texts = {}

    def add_step(name, tool, result, ok, detail, extra=None):
        record = {
            "name": name,
            "tool": tool,
            "exe": result.get("exe") if result else None,
            "exitCode": result.get("exitCode") if result else None,
            "ok": bool(ok),
            "detail": detail,
        }
        if extra:
            record.update(extra)
        steps.append(record)
        print(f"{'PASS' if ok else 'FAIL'} {name}: {detail}")

    def failed_language(result):
        err = (result.get("stderr") or b"").decode("utf-8", "replace")
        return "Failed loading language" in err

    def step_detail(result):
        if result.get("error"):
            return f"error: {result['error']}"
        err = (result.get("stderr") or b"").decode("utf-8", "replace").strip().splitlines()
        suffix = f" stderr={err[0][:160]}" if err else ""
        return f"exit={result.get('exitCode')}{suffix}"

    tools = {name: resolve(name, env) for name in ("magick", "pdfinfo", "pdftoppm", "tesseract", "zbarimg")}
    for name in ("magick", "tesseract"):
        if not tools[name]:
            add_step(f"resolve.{name}", name, None, False, "not found on active PATH")

    png_path = temp_dir / "synthetic-receipt.png"
    make_receipt_png(str(png_path))
    png_bytes = png_path.read_bytes()
    pdf_bytes = make_receipt_pdf()

    # 1. PNG -> magick (exact LocalReceiptTools arguments) -> PPM
    magick_png = run_tool("magick", tools["magick"], MAGICK_ARGS, png_bytes, env)
    magick_ok = magick_png["exitCode"] == 0 and magick_png["stdout"][:2] == b"P6"
    add_step("magick_png_to_ppm", "magick", magick_png, magick_ok, step_detail(magick_png) + f" ppmBytes={len(magick_png['stdout'])}")

    # 2. Tesseract on the magick PPM with fas+eng (psm 6 and psm 11)
    for psm in ("6", "11"):
        result = run_tool("tesseract", tools["tesseract"], tesseract_args(psm), magick_png["stdout"], env)
        words = tsv_words(result["stdout"])
        text = " ".join(words)
        texts[f"png_psm{psm}"] = text
        ok = (result["exitCode"] == 0 and not failed_language(result)
              and "00123456" in text and (psm == "11" or "800000" in text))
        add_step(f"tesseract_png_psm{psm}", "tesseract", result, ok, step_detail(result) + f" text={text!r}")

    # 3. PDF -> pdfinfo -> page count
    info = run_tool("pdfinfo", tools["pdfinfo"], PDFINFO_ARGS, pdf_bytes, env)
    info_text = info["stdout"].decode("utf-8", "replace")
    pages_value = [line.split(":", 1)[1].strip() for line in info_text.splitlines() if line.startswith("Pages:")]
    add_step("pdfinfo_page_count", "pdfinfo", info, info["exitCode"] == 0 and pages_value == ["1"], step_detail(info) + f" pages={pages_value}")

    # 4. PDF -> pdftoppm (exact LocalReceiptTools arguments) -> PPM
    poppler_ppm = run_tool("pdftoppm", tools["pdftoppm"], PDFTOPPM_ARGS, pdf_bytes, env)
    poppler_ok = poppler_ppm["exitCode"] == 0 and poppler_ppm["stdout"][:2] == b"P6"
    add_step("pdftoppm_pdf_to_ppm", "pdftoppm", poppler_ppm, poppler_ok, step_detail(poppler_ppm) + f" ppmBytes={len(poppler_ppm['stdout'])}")

    # 5. Tesseract on the pdftoppm PPM with fas+eng (psm 6 and psm 11)
    for psm in ("6", "11"):
        result = run_tool("tesseract", tools["tesseract"], tesseract_args(psm), poppler_ppm["stdout"], env)
        words = tsv_words(result["stdout"])
        text = " ".join(words)
        texts[f"pdf_psm{psm}"] = text
        ok = (result["exitCode"] == 0 and not failed_language(result)
              and "00123456" in text and (psm == "11" or "800000" in text))
        add_step(f"tesseract_pdf_psm{psm}", "tesseract", result, ok, step_detail(result) + f" text={text!r}")

    # 6. zbarimg on the PNG (no QR present -> exit 4 = "no barcode found"; 0 would also run)
    zbar = run_tool("zbarimg", tools["zbarimg"], ZBARIMG_ARGS, png_bytes, env)
    zbar_ok = zbar["exitCode"] in (0, 4)
    add_step("zbarimg_executes_no_qr", "zbarimg", zbar, zbar_ok, step_detail(zbar) + " (4 = no barcode found, expected)")

    all_ok = all(step["ok"] for step in steps) and bool(tools["magick"]) and bool(tools["tesseract"])
    report = {
        "schema": SCHEMA,
        "card": "OCR-03",
        "synthetic": True,
        "ok": all_ok,
        "generatedAt": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()),
        "durationMs": int((time.time() - started) * 1000),
        "tools": tools,
        "tessdataPrefix": env.get("TESSDATA_PREFIX"),
        "steps": steps,
        "ocrText": texts,
    }
    if options.json_out:
        Path(options.json_out).write_text(json.dumps(report, indent=2, ensure_ascii=True) + "\n", encoding="utf-8")
    if not options.keep:
        shutil.rmtree(temp_dir, ignore_errors=True)
    else:
        print(f"synthetic temp dir kept: {temp_dir}")
    passed = sum(1 for step in steps if step["ok"])
    print(f"Smoke: {'PASS' if all_ok else 'FAIL'} ({passed}/{len(steps)} steps)")
    return 0 if all_ok else 1


if __name__ == "__main__":
    sys.exit(main())