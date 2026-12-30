"""Double-label / adjudication JSONL CLI and bank x form x version inventory template.

Local/private OCR annotation tooling (preparatory card OCR-01). Label records
are independent ground-truth annotations by two distinct reviewers; disagreeing
samples require an adjudication record from a third distinct adjudicator (the
S11 "double review + tie-break" rule). Label and inventory files are private
derived artifacts and are written only outside the repository or to a
git-ignored path such as sample/derived/.

Commands:
  template --manifest MANIFEST --out TASKS.jsonl
  label --jsonl FILE --sample ID --reviewer R --tracking T --amount A --unit U
        --bank B --form F --version V --quality Q --channel C
        [--supported/--no-supported] [--duplicate/--no-duplicate]
        [--eligible/--no-eligible] [--notes TEXT] [--tasks TASKS.jsonl]
  resolve --jsonl FILE --sample ID --adjudicator A --tracking T --amount A --unit U
        --bank B --form F --version V --quality Q --channel C
        [--supported/--no-supported] [--duplicate/--no-duplicate]
        [--eligible/--no-eligible] --reason TEXT
  adjudicate --jsonl FILE --out FILE [--allow-incomplete]
  validate --jsonl FILE
  roundtrip --jsonl FILE --out FILE
  inventory-template --out FILE
  inventory-validate --file FILE
"""
import argparse
import json
import re
import subprocess
from pathlib import Path

SCHEMA = "goldsettle-ocr-label-v1"
INVENTORY_SCHEMA = "goldsettle-ocr-inventory-v1"
LABEL_FIELDS = ("truth", "bank", "form", "version", "quality", "channel",
                "supported", "duplicate", "eligible")
TRUTH_FIELDS = ("tracking", "amount", "unit")
_LABEL_KEYS = {"schema", "kind", "sample", "reviewer", "notes", *LABEL_FIELDS}
_ADJUDICATION_KEYS = {"schema", "kind", "sample", "adjudicator", "resolved", "reason"}
_TOKEN = re.compile(r"^[A-Za-z0-9][A-Za-z0-9_.:@-]{0,127}$")
_CONTROL = re.compile(r"[\r\n\t\x00-\x1f\x7f]")


class ValidationError(ValueError):
    """Raised when a private annotation/inventory record is malformed."""


class GuardError(Exception):
    """Raised when the requested output path could leak private artifacts."""


def _repo_root():
    return Path(__file__).resolve().parents[2]


def ensure_private_output(path, repo_root=None):
    repo = Path(repo_root) if repo_root is not None else _repo_root()
    target = Path(path).resolve()
    try:
        relative = target.relative_to(repo.resolve())
    except ValueError:
        return target
    if relative == Path("."):
        raise GuardError("refusing to write private artifacts to the repository root")
    proc = subprocess.run(
        ["git", "-C", str(repo), "check-ignore", "-q", "--", relative.as_posix()],
        capture_output=True,
    )
    if proc.returncode != 0:
        raise GuardError(
            "refusing to write private annotation artifacts to a non-ignored "
            f"repository path: {relative.as_posix()}; use an ignored path such "
            "as sample/derived/"
        )
    return target


def _token(value, name):
    if not isinstance(value, str) or not _TOKEN.match(value):
        raise ValidationError(f"{name} must be a non-empty opaque token")
    return value


def _text(value, name):
    if (not isinstance(value, str) or not value or value != value.strip()
            or _CONTROL.search(value)):
        raise ValidationError(f"{name} must be a non-empty trimmed string")
    return value


def _truth(value):
    if not isinstance(value, dict) or set(value) != set(TRUTH_FIELDS):
        raise ValidationError("truth must contain exactly tracking, amount and unit")
    return {key: _text(value[key], f"truth.{key}") for key in TRUTH_FIELDS}


def _content(obj, where):
    """Validate the shared label/adjudication content fields."""
    if not isinstance(obj, dict):
        raise ValidationError(f"{where} must be an object")
    result = {
        "truth": _truth(obj.get("truth")),
        "bank": _text(obj.get("bank"), f"{where}.bank"),
        "form": _text(obj.get("form"), f"{where}.form"),
        "version": _text(obj.get("version"), f"{where}.version"),
        "quality": _text(obj.get("quality"), f"{where}.quality"),
        "channel": _text(obj.get("channel"), f"{where}.channel"),
    }
    for key in ("supported", "duplicate", "eligible"):
        if not isinstance(obj.get(key), bool):
            raise ValidationError(f"{where}.{key} must be a boolean")
        result[key] = obj[key]
    return result


def validate_label_record(obj):
    """Validate one JSONL record and return its canonical form."""
    if not isinstance(obj, dict) or obj.get("schema") != SCHEMA:
        raise ValidationError("record must be an object with the label schema")
    kind = obj.get("kind")
    if kind == "label":
        if set(obj) - _LABEL_KEYS:
            raise ValidationError("label record has unexpected keys")
        required = _LABEL_KEYS - {"notes"}
        if not required <= set(obj):
            raise ValidationError("label record is missing required keys")
        content = _content(obj, "label")
        record = {
            "schema": SCHEMA,
            "kind": "label",
            "sample": _token(obj["sample"], "sample"),
            "reviewer": _token(obj["reviewer"], "reviewer"),
            **content,
        }
        if "notes" in obj:
            if not isinstance(obj["notes"], str) or _CONTROL.search(obj["notes"]):
                raise ValidationError("notes must be a single-line string")
            record["notes"] = obj["notes"]
        return record
    if kind == "adjudication":
        if set(obj) != _ADJUDICATION_KEYS:
            raise ValidationError("adjudication record must have exactly the required keys")
        resolved = _content(obj["resolved"], "resolved")
        return {
            "schema": SCHEMA,
            "kind": "adjudication",
            "sample": _token(obj["sample"], "sample"),
            "adjudicator": _token(obj["adjudicator"], "adjudicator"),
            "resolved": resolved,
            "reason": _text(obj["reason"], "reason"),
        }
    raise ValidationError("record kind must be label or adjudication")


def _unique_keys(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValidationError("duplicate JSON key in record")
        result[key] = value
    return result


def parse_jsonl_text(text, source="<input>"):
    records = []
    seen_labels = set()
    seen_adjudications = set()
    for number, line in enumerate(text.splitlines(), 1):
        if not line.strip():
            continue
        try:
            raw = json.loads(line, object_pairs_hook=_unique_keys)
        except json.JSONDecodeError as error:
            raise ValidationError(f"{source}:{number}: invalid JSON ({error.msg})") from None
        try:
            record = validate_label_record(raw)
        except ValidationError as error:
            raise ValidationError(f"{source}:{number}: {error}") from None
        if record["kind"] == "label":
            key = (record["sample"], record["reviewer"])
            if key in seen_labels:
                raise ValidationError(f"{source}:{number}: duplicate label for sample/reviewer")
            seen_labels.add(key)
        else:
            if record["sample"] in seen_adjudications:
                raise ValidationError(f"{source}:{number}: duplicate adjudication for sample")
            seen_adjudications.add(record["sample"])
        records.append(record)
    return records


def load_jsonl(path):
    try:
        text = Path(path).read_text(encoding="utf-8")
    except (OSError, UnicodeError) as error:
        raise ValidationError(f"unable to read UTF-8 JSONL input: {type(error).__name__}") from None
    return parse_jsonl_text(text, Path(path).name)


def canonical_line(record):
    return json.dumps(record, ensure_ascii=False, sort_keys=True,
                      separators=(",", ":"), allow_nan=False)


def write_jsonl(path, records):
    ensure_private_output(path)
    target = Path(path)
    target.parent.mkdir(parents=True, exist_ok=True)
    target.write_text("".join(canonical_line(r) + "\n" for r in records), encoding="utf-8")


def summarize_records(records):
    labels = [r for r in records if r["kind"] == "label"]
    adjudications = [r for r in records if r["kind"] == "adjudication"]
    samples = {r["sample"] for r in records}
    reviewers = {r["reviewer"] for r in labels}
    return {
        "records": len(records),
        "labels": len(labels),
        "adjudications": len(adjudications),
        "samples": len(samples),
        "reviewers": len(reviewers),
    }


def make_label(sample, reviewer, tracking, amount, unit, bank, form, version,
               quality, channel, supported=True, duplicate=False, eligible=True,
               notes=None):
    record = {
        "schema": SCHEMA,
        "kind": "label",
        "sample": sample,
        "reviewer": reviewer,
        "truth": {"tracking": tracking, "amount": amount, "unit": unit},
        "bank": bank,
        "form": form,
        "version": version,
        "quality": quality,
        "channel": channel,
        "supported": supported,
        "duplicate": duplicate,
        "eligible": eligible,
    }
    if notes is not None:
        record["notes"] = notes
    return validate_label_record(record)


def make_adjudication(sample, adjudicator, resolved, reason):
    return validate_label_record({
        "schema": SCHEMA,
        "kind": "adjudication",
        "sample": sample,
        "adjudicator": adjudicator,
        "resolved": resolved,
        "reason": reason,
    })


def _content_key(content):
    return json.dumps(content, ensure_ascii=False, sort_keys=True, separators=(",", ":"))


def adjudicate_records(records):
    """Resolve double labels; return (final_records, pending_entries)."""
    labels = {}
    adjudications = {}
    for record in records:
        if record["kind"] == "label":
            labels.setdefault(record["sample"], []).append(record)
        else:
            adjudications[record["sample"]] = record

    finals = []
    pending = []
    for sample in sorted(labels):
        sample_labels = labels[sample]
        reviewers = sorted({r["reviewer"] for r in sample_labels})
        if len(reviewers) < 2:
            pending.append({"sample": sample, "reason": "needs-second-distinct-reviewer"})
            continue
        contents = [{key: r[key] for key in LABEL_FIELDS} for r in sample_labels]
        keys = {_content_key(content) for content in contents}
        if len(keys) == 1:
            content = contents[0]
            finals.append({
                "schema": SCHEMA,
                "kind": "final",
                "sample": sample,
                "resolution": "agree",
                "reviewer": reviewers[0],
                "checker": reviewers[1],
                "adjudicator": None,
                "reason": None,
                **content,
            })
            continue
        adjudication = adjudications.get(sample)
        if adjudication is None:
            pending.append({"sample": sample, "reason": "disagreement-needs-adjudication"})
            continue
        if adjudication["adjudicator"] in reviewers:
            pending.append({"sample": sample, "reason": "adjudicator-must-differ-from-reviewers"})
            continue
        finals.append({
            "schema": SCHEMA,
            "kind": "final",
            "sample": sample,
            "resolution": "adjudicated",
            "reviewer": reviewers[0],
            "checker": reviewers[1],
            "adjudicator": adjudication["adjudicator"],
            "reason": adjudication["reason"],
            **adjudication["resolved"],
        })
    return finals, pending


def build_tasks(manifest):
    """Build opaque annotation task rows from a corpus manifest."""
    tasks = []
    for record in sorted(manifest.get("files", []), key=lambda item: item["id"]):
        tasks.append({
            "schema": SCHEMA,
            "kind": "task",
            "sample": record["id"],
            "sha256": record["sha256"],
            "bucket": record["bucket"],
            "width": record["width"],
            "height": record["height"],
            "exact_group": record["exact_group"],
            "dhash_cluster": record["dhash_cluster"],
            "chat_linked": bool(record.get("chat_links")),
        })
    return tasks


def load_tasks(path):
    try:
        text = Path(path).read_text(encoding="utf-8")
    except (OSError, UnicodeError) as error:
        raise ValidationError(f"unable to read UTF-8 task template: {type(error).__name__}") from None
    known = set()
    for number, line in enumerate(text.splitlines(), 1):
        if not line.strip():
            continue
        try:
            row = json.loads(line, object_pairs_hook=_unique_keys)
        except json.JSONDecodeError:
            raise ValidationError(f"task template line {number}: invalid JSON") from None
        if (not isinstance(row, dict) or row.get("kind") != "task"
                or not isinstance(row.get("sample"), str)):
            raise ValidationError(f"task template line {number}: invalid task row")
        known.add(row["sample"])
    return known


def inventory_template():
    return {
        "schema": INVENTORY_SCHEMA,
        "version": 1,
        "description": (
            "Bank x form x version inventory template for OCR-04. Fill rows with "
            "one entry per distinct bank/form/version family; keep private sample "
            "identifiers opaque; do not add receipt images or personal data."
        ),
        "row_schema": {
            "bank": "non-empty bank/brand family name",
            "form": "non-empty receipt form (app, web print, paper slip, SMS, ...)",
            "version": "non-empty layout/version label",
            "sample_ids": ["opaque manifest sample ids"],
            "tracking_rule_id": "optional proposed TrackingRule reference",
            "notes": "optional single-line note",
        },
        "rows": [],
    }


def validate_inventory(obj):
    if not isinstance(obj, dict) or obj.get("schema") != INVENTORY_SCHEMA:
        raise ValidationError("inventory must be an object with the inventory schema")
    rows = obj.get("rows")
    if not isinstance(rows, list):
        raise ValidationError("inventory rows must be a list")
    seen = set()
    banks, forms, versions = set(), set(), set()
    for index, row in enumerate(rows, 1):
        if not isinstance(row, dict):
            raise ValidationError(f"inventory row {index} must be an object")
        bank = _text(row.get("bank"), f"row {index}.bank")
        form = _text(row.get("form"), f"row {index}.form")
        version = _text(row.get("version"), f"row {index}.version")
        key = (bank.casefold(), form.casefold(), version.casefold())
        if key in seen:
            raise ValidationError(f"row {index} duplicates an existing bank/form/version")
        seen.add(key)
        samples = row.get("sample_ids", [])
        if not isinstance(samples, list):
            raise ValidationError(f"row {index}.sample_ids must be a list")
        for sample in samples:
            _token(sample, f"row {index}.sample_ids[]")
        if "tracking_rule_id" in row and not isinstance(row["tracking_rule_id"], str):
            raise ValidationError(f"row {index}.tracking_rule_id must be a string")
        if "notes" in row and (not isinstance(row["notes"], str) or _CONTROL.search(row["notes"])):
            raise ValidationError(f"row {index}.notes must be a single-line string")
        extra = set(row) - {"bank", "form", "version", "sample_ids", "tracking_rule_id", "notes"}
        if extra:
            raise ValidationError(f"row {index} has unexpected keys")
        banks.add(bank.casefold())
        forms.add(form.casefold())
        versions.add(version.casefold())
    return {"rows": len(rows), "banks": len(banks), "forms": len(forms), "versions": len(versions)}


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)

    template = commands.add_parser("template", help="write opaque annotation task JSONL from a manifest")
    template.add_argument("--manifest", required=True, type=Path)
    template.add_argument("--out", required=True, type=Path)

    label = commands.add_parser("label", help="append one reviewer label to a JSONL file")
    label.add_argument("--jsonl", required=True, type=Path)
    label.add_argument("--tasks", type=Path)
    label.add_argument("--sample", required=True)
    label.add_argument("--reviewer", required=True)
    label.add_argument("--tracking", required=True)
    label.add_argument("--amount", required=True)
    label.add_argument("--unit", required=True)
    label.add_argument("--bank", required=True)
    label.add_argument("--form", required=True)
    label.add_argument("--version", required=True)
    label.add_argument("--quality", required=True)
    label.add_argument("--channel", required=True)
    label.add_argument("--supported", action=argparse.BooleanOptionalAction, default=True)
    label.add_argument("--duplicate", action=argparse.BooleanOptionalAction, default=False)
    label.add_argument("--eligible", action=argparse.BooleanOptionalAction, default=True)
    label.add_argument("--notes")

    resolve = commands.add_parser("resolve", help="append one adjudication record to a JSONL file")
    resolve.add_argument("--jsonl", required=True, type=Path)
    resolve.add_argument("--sample", required=True)
    resolve.add_argument("--adjudicator", required=True)
    resolve.add_argument("--tracking", required=True)
    resolve.add_argument("--amount", required=True)
    resolve.add_argument("--unit", required=True)
    resolve.add_argument("--bank", required=True)
    resolve.add_argument("--form", required=True)
    resolve.add_argument("--version", required=True)
    resolve.add_argument("--quality", required=True)
    resolve.add_argument("--channel", required=True)
    resolve.add_argument("--supported", action=argparse.BooleanOptionalAction, default=True)
    resolve.add_argument("--duplicate", action=argparse.BooleanOptionalAction, default=False)
    resolve.add_argument("--eligible", action=argparse.BooleanOptionalAction, default=True)
    resolve.add_argument("--reason", required=True)

    adjudicate = commands.add_parser("adjudicate", help="resolve double labels into final JSONL")
    adjudicate.add_argument("--jsonl", required=True, type=Path)
    adjudicate.add_argument("--out", required=True, type=Path)
    adjudicate.add_argument("--allow-incomplete", action="store_true")

    validate = commands.add_parser("validate", help="validate a labels JSONL file")
    validate.add_argument("--jsonl", required=True, type=Path)

    roundtrip = commands.add_parser("roundtrip", help="canonicalize JSONL and verify a lossless round-trip")
    roundtrip.add_argument("--jsonl", required=True, type=Path)
    roundtrip.add_argument("--out", required=True, type=Path)

    inventory_template_cmd = commands.add_parser("inventory-template", help="write the bank x form x version template")
    inventory_template_cmd.add_argument("--out", required=True, type=Path)

    inventory_validate = commands.add_parser("inventory-validate", help="validate a filled inventory file")
    inventory_validate.add_argument("--file", required=True, type=Path)

    args = parser.parse_args(argv)
    try:
        if args.command == "template":
            manifest = json.loads(args.manifest.read_text(encoding="utf-8"))
            tasks = build_tasks(manifest)
            write_jsonl(args.out, tasks)
            print(json.dumps({"tasks": len(tasks), "out": str(args.out)}, ensure_ascii=False))
        elif args.command == "label":
            records = load_jsonl(args.jsonl) if args.jsonl.exists() else []
            if args.tasks is not None:
                known = load_tasks(args.tasks)
                if args.sample not in known:
                    raise ValidationError("sample is not present in the task template")
            record = make_label(
                args.sample, args.reviewer, args.tracking, args.amount, args.unit,
                args.bank, args.form, args.version, args.quality, args.channel,
                args.supported, args.duplicate, args.eligible, args.notes,
            )
            records.append(record)
            parse_jsonl_text("".join(canonical_line(r) + "\n" for r in records), "updated")
            write_jsonl(args.jsonl, records)
            print(json.dumps(summarize_records(records), ensure_ascii=False))
        elif args.command == "resolve":
            records = load_jsonl(args.jsonl) if args.jsonl.exists() else []
            reviewers = {r["reviewer"] for r in records
                         if r["kind"] == "label" and r["sample"] == args.sample}
            if not reviewers:
                raise ValidationError("sample has no existing labels to adjudicate")
            if args.adjudicator in reviewers:
                raise ValidationError("adjudicator must differ from reviewers")
            resolved = {
                "truth": {"tracking": args.tracking, "amount": args.amount, "unit": args.unit},
                "bank": args.bank,
                "form": args.form,
                "version": args.version,
                "quality": args.quality,
                "channel": args.channel,
                "supported": args.supported,
                "duplicate": args.duplicate,
                "eligible": args.eligible,
            }
            record = make_adjudication(args.sample, args.adjudicator, resolved, args.reason)
            records.append(record)
            parse_jsonl_text("".join(canonical_line(r) + "\n" for r in records), "updated")
            write_jsonl(args.jsonl, records)
            print(json.dumps(summarize_records(records), ensure_ascii=False))
        elif args.command == "adjudicate":
            records = load_jsonl(args.jsonl)
            finals, pending = adjudicate_records(records)
            write_jsonl(args.out, finals)
            summary = {
                "resolved": len(finals),
                "resolved_agree": sum(1 for f in finals if f["resolution"] == "agree"),
                "resolved_adjudicated": sum(1 for f in finals if f["resolution"] == "adjudicated"),
                "pending": len(pending),
                "pending_samples": pending,
            }
            print(json.dumps(summary, ensure_ascii=False))
            if pending and not args.allow_incomplete:
                raise SystemExit(2)
        elif args.command == "validate":
            records = load_jsonl(args.jsonl)
            print(json.dumps(summarize_records(records), ensure_ascii=False))
        elif args.command == "roundtrip":
            records = load_jsonl(args.jsonl)
            write_jsonl(args.out, records)
            reloaded = load_jsonl(args.out)
            if reloaded != records:
                raise ValidationError("round-trip changed record semantics")
            print(json.dumps({"roundtrip": True, **summarize_records(records)}, ensure_ascii=False))
        elif args.command == "inventory-template":
            template_obj = inventory_template()
            validate_inventory(template_obj)
            ensure_private_output(args.out)
            args.out.parent.mkdir(parents=True, exist_ok=True)
            args.out.write_text(json.dumps(template_obj, ensure_ascii=False, indent=2) + "\n",
                                encoding="utf-8")
            print(json.dumps({"inventory_template": str(args.out), "rows": 0}, ensure_ascii=False))
        elif args.command == "inventory-validate":
            data = json.loads(args.file.read_text(encoding="utf-8"))
            print(json.dumps(validate_inventory(data), ensure_ascii=False))
    except (GuardError, ValidationError, OSError, UnicodeError, json.JSONDecodeError) as error:
        parser.exit(2, f"{type(error).__name__}: {error}\n")


if __name__ == "__main__":
    main()
