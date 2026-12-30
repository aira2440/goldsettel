"""Build an opaque, private manifest of the local OCR receipt corpus.

Reads the local private corpus root and optional WhatsApp chat export without
modifying them. Writes only opaque identifiers, content hashes, image
dimensions, perceptual dHash values, message timestamps and aggregate counts
to the caller-selected derived directory. Raw paths, raw filenames, chat text
and sender names are never written to the manifest or summary.

Usage:
  python scripts/ocr-corpus/manifest.py build --sample-root DIR --derived DIR [--chat FILE]
  python scripts/ocr-corpus/manifest.py summary --manifest FILE

The derived directory must live outside the repository or at a git-ignored
path (for example sample/derived/); the script refuses otherwise and refuses a
derived directory inside the corpus root so original files stay untouched.
"""
import argparse
import hashlib
import json
import os
import re
import subprocess
from collections import Counter, defaultdict
from pathlib import Path

SCHEMA = "goldsettle-ocr-corpus-manifest-v1"
SUMMARY_SCHEMA = "goldsettle-ocr-corpus-summary-v1"
MANIFEST_NAME = "ocr-corpus-manifest.json"
SUMMARY_NAME = "ocr-corpus-summary.json"

IMAGE_SUFFIXES = {".jpg", ".jpeg", ".png", ".webp"}
MEDIA_ATTACHMENT_EXTENSIONS = {"jpg", "jpeg", "png", "webp", "pdf", "opus"}
DHASH_WIDTH = 9
DHASH_HEIGHT = 8
DHASH_BITS = (DHASH_WIDTH - 1) * DHASH_HEIGHT
DEFAULT_DHASH_THRESHOLD = 6

_TS_LINE = re.compile(
    r"^(\d{1,2})/(\d{1,2})/(\d{2,4}), (\d{1,2}):(\d{2}) - (.*)$"
)
_SENDER_BODY = re.compile(r"^([^:]{1,120}?): (.*)$", re.S)
_ATTACHMENT = re.compile(
    r"^(?P<name>.+\.(?P<ext>[A-Za-z0-9]+))\s+\(file attached\)\s*$"
)
_OMITTED = re.compile(r"<(?P<kind>[^<>]+) omitted>", re.I)
_PDF_TOKEN = re.compile(r"([^\s()]+?\.pdf)(?![A-Za-z0-9])", re.I)


class GuardError(Exception):
    """Raised when the requested output path could leak private artifacts."""


def _sha256_bytes(data):
    return hashlib.sha256(data).hexdigest()


def _sha256_text(text):
    return hashlib.sha256(text.encode("utf-8")).hexdigest()


def opaque_id(prefix, text, length=16):
    """Return a stable opaque identifier derived from text (never reversible)."""
    return f"{prefix}-{_sha256_text(text)[:length]}"


def _repo_root():
    return Path(__file__).resolve().parents[2]


def ensure_private_output(path, repo_root=None):
    """Refuse to write private corpus artifacts to a tracked repository path.

    Paths outside the repository are allowed. Paths inside the repository are
    allowed only when ``git check-ignore`` reports them ignored (for example
    the locally excluded ``sample/derived/`` directory). Git errors fail closed.
    """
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
            "refusing to write private corpus artifacts to a non-ignored "
            f"repository path: {relative.as_posix()}; use an ignored path such "
            "as sample/derived/"
        )
    return target


def _ensure_derived_outside_corpus(derived, sample_root):
    derived_resolved = Path(derived).resolve()
    root_resolved = Path(sample_root).resolve()
    if derived_resolved == root_resolved or root_resolved in derived_resolved.parents:
        raise GuardError("refusing to write derived artifacts inside the corpus root")
    return derived_resolved


def dhash64(image):
    """64-bit difference hash (9x8 grayscale, default PIL resize, adjacent diff)."""
    gray = image.convert("L").resize((DHASH_WIDTH, DHASH_HEIGHT))
    if hasattr(gray, "get_flattened_data"):
        pixels = list(gray.get_flattened_data())
    else:  # pragma: no cover - older Pillow
        pixels = list(gray.getdata())
    bits = 0
    for y in range(DHASH_HEIGHT):
        row = pixels[y * DHASH_WIDTH:(y + 1) * DHASH_WIDTH]
        for x in range(DHASH_WIDTH - 1):
            bits = (bits << 1) | (1 if row[x] > row[x + 1] else 0)
    return bits


def _hamming(a, b):
    return (a ^ b).bit_count()


def _item_timestamp(first, second, year, hour, minute):
    """Normalize a WhatsApp export timestamp; return ISO or None when invalid.

    The export uses ``M/D/YY, HH:MM`` ordering, so the first field is the
    month and the second is the day (verified against the header date).
    """
    year_value = int(year)
    if len(year) == 2:
        year_value += 2000
    month_value, day_value, hour_value, minute_value = (
        int(first), int(second), int(hour), int(minute)
    )
    if not (1 <= month_value <= 12 and 1 <= day_value <= 31):
        return None
    if not (0 <= hour_value <= 23 and 0 <= minute_value <= 59):
        return None
    return (
        f"{year_value:04d}-{month_value:02d}-{day_value:02d}"
        f"T{hour_value:02d}:{minute_value:02d}"
    )


def parse_chat(path):
    """Parse a WhatsApp TXT export into structured, in-memory message records.

    Message bodies, raw filenames and senders stay in memory only; callers
    serialize opaque identifiers and aggregate counts.
    """
    raw = Path(path).read_bytes()
    text = raw.decode("utf-8-sig", errors="replace")
    messages = []
    current = None
    preamble = 0
    for line in text.splitlines():
        match = _TS_LINE.match(line)
        if match:
            if current is not None:
                messages.append(current)
            current = {
                "timestamp": _item_timestamp(*match.groups()[:5]),
                "body": [match.group(6)],
            }
        elif line.strip():
            if current is None:
                preamble += 1
            else:
                current["body"].append(line)
        else:
            if current is not None and line == "":
                # Empty lines inside a message are separators, not caption text.
                continue
    if current is not None:
        messages.append(current)
    return {"messages": messages, "preamble_lines": preamble}


def _split_sender(rest):
    match = _SENDER_BODY.match(rest)
    if match:
        return match.group(1), match.group(2)
    return None, rest


def _caption_lines(message):
    return sum(1 for line in message["body"][1:] if line.strip())


def _pdf_tokens_from_text(lines):
    tokens = set()
    for line in lines:
        for match in _PDF_TOKEN.finditer(line):
            token = match.group(1).strip("\"'.,،:*_()[]")
            if token.lower().endswith(".pdf") and len(token) > 4:
                tokens.add(token.casefold())
    return tokens


def summarize_chat(parsed):
    """Classify parsed messages and build opaque attachment refs + aggregates."""
    messages = parsed["messages"]
    attachments = []
    omitted = []
    text_messages = []
    text_lines = []
    attributed = 0
    for message in messages:
        sender, body = _split_sender(message["body"][0])
        if sender is not None:
            attributed += 1
        attachment = _ATTACHMENT.match(body.strip())
        if attachment:
            name = attachment.group("name").strip()
            ext = attachment.group("ext").lower()
            attachments.append({
                "name": name,
                "ext": ext,
                "timestamp": message["timestamp"],
                "caption_lines": _caption_lines(message),
            })
            text_lines.extend(message["body"][1:])
        else:
            omitted_match = _OMITTED.search(body)
            if omitted_match:
                omitted.append({
                    "kind": omitted_match.group("kind").strip().lower(),
                    "timestamp": message["timestamp"],
                    "caption_lines": _caption_lines(message),
                })
                text_lines.extend(message["body"][1:])
            else:
                text_messages.append(1)
                text_lines.extend(message["body"])

    refs = {}
    for item in attachments:
        key = item["name"].casefold()
        entry = refs.get(key)
        if entry is None:
            entry = {
                "name": item["name"],
                "filename_hash": _sha256_text(f"name:{key}"),
                "ref_id": opaque_id("r", f"name:{key}"),
                "extension": item["ext"],
                "messages": [],
            }
            refs[key] = entry
        entry["messages"].append({
            "timestamp": item["timestamp"],
            "caption_present": item["caption_lines"] > 0,
            "caption_lines": item["caption_lines"],
        })

    text_pdf_tokens = _pdf_tokens_from_text(text_lines)
    return {
        "messages_total": len(messages),
        "attributed": attributed,
        "unattributed": len(messages) - attributed,
        "preamble_lines": parsed["preamble_lines"],
        "attachment_messages_total": len(attachments),
        "media_attachments": Counter(a["ext"] for a in attachments if a["ext"] in MEDIA_ATTACHMENT_EXTENSIONS),
        "other_attachments": Counter(a["ext"] for a in attachments if a["ext"] not in MEDIA_ATTACHMENT_EXTENSIONS),
        "omitted_messages": len(omitted),
        "omitted_with_caption": sum(1 for o in omitted if o["caption_lines"] > 0),
        "text_messages": len(text_messages),
        "refs": refs,
        "text_pdf_tokens": text_pdf_tokens,
    }


def _walk_corpus(sample_root):
    root = Path(sample_root)
    if not root.is_dir():
        raise GuardError("corpus root is not a directory")
    files = []
    for directory, dirnames, filenames in os.walk(root):
        dirnames.sort()
        for name in sorted(filenames):
            if Path(name).suffix.lower() in IMAGE_SUFFIXES:
                full = Path(directory) / name
                files.append((full, name))
    return files


def _read_image(full, Image):
    try:
        with Image.open(full) as image:
            width, height = image.size
            fmt = image.format or "UNKNOWN"
            hash_value = dhash64(image)
        return {"width": width, "height": height, "format": fmt, "dhash": hash_value, "error": None}
    except Exception as error:  # corrupt/unreadable image stays flagged, not fatal
        return {"width": None, "height": None, "format": None, "dhash": None,
                "error": type(error).__name__}


def _cluster_dhash(unique_hashes, threshold):
    keys = sorted(unique_hashes)
    parent = {key: key for key in keys}

    def find(key):
        while parent[key] != key:
            parent[key] = parent[parent[key]]
            key = parent[key]
        return key

    for i, left in enumerate(keys):
        for right in keys[i + 1:]:
            if _hamming(unique_hashes[left], unique_hashes[right]) <= threshold:
                parent[find(left)] = find(right)
    components = defaultdict(list)
    for key in keys:
        components[find(key)].append(key)
    clusters = []
    for members in components.values():
        if len(members) < 2:
            continue
        members.sort()
        diameter = 0
        for i in range(len(members)):
            for j in range(i + 1, len(members)):
                diameter = max(diameter, _hamming(unique_hashes[members[i]], unique_hashes[members[j]]))
        cluster_id = "d-" + _sha256_text("|".join(members))[:12]
        clusters.append({
            "id": cluster_id,
            "unique_sha256": members,
            "unique_sha256_count": len(members),
            "max_hamming": diameter,
        })
    clusters.sort(key=lambda c: c["id"])
    return clusters


def build_manifest(sample_root, chat_path=None, dhash_threshold=DEFAULT_DHASH_THRESHOLD, image_module=None):
    """Build the opaque manifest dictionary from the corpus root."""
    if image_module is None:
        from PIL import Image as image_module  # imported lazily; Pillow is local tooling

    root = Path(sample_root)
    chat_file = Path(chat_path) if chat_path else None
    if chat_file is None:
        candidates = sorted(p for p in root.rglob("*.txt") if p.is_file())
        if len(candidates) == 1:
            chat_file = candidates[0]
        elif len(candidates) > 1:
            raise GuardError("multiple chat TXT files found; pass --chat explicitly")

    chat = None
    if chat_file is not None:
        chat = summarize_chat(parse_chat(chat_file))

    records = []
    for full, name in _walk_corpus(sample_root):
        relative = full.relative_to(root).as_posix()
        data = full.read_bytes()
        sha = _sha256_bytes(data)
        info = _read_image(full, image_module)
        records.append({
            "id": opaque_id("f", f"file:{relative}"),
            "sha256": sha,
            "bytes": len(data),
            "width": info["width"],
            "height": info["height"],
            "format": info["format"],
            "image_error": info["error"],
            "dhash": None if info["dhash"] is None else f"{info['dhash']:016x}",
            "dhash_value": info["dhash"],
            "bucket": "root" if "/" not in relative else "nested",
            "_basename": name,
            "exact_group": None,
            "dhash_cluster": None,
            "chat_links": [],
        })

    # Exact-duplicate groups (same SHA-256).
    by_sha = defaultdict(list)
    for record in records:
        by_sha[record["sha256"]].append(record)
    exact_groups = []
    for sha in sorted(by_sha):
        members = sorted(by_sha[sha], key=lambda r: r["id"])
        if len(members) < 2:
            continue
        group_id = "x-" + sha[:12]
        for member in members:
            member["exact_group"] = group_id
        exact_groups.append({
            "id": group_id,
            "sha256": sha,
            "file_ids": [m["id"] for m in members],
            "count": len(members),
        })

    # Perceptual dHash clusters over unique SHA-256 representatives.
    unique_hashes = {}
    for sha, members in by_sha.items():
        values = {m["dhash_value"] for m in members if m["dhash_value"] is not None}
        if len(values) == 1:
            unique_hashes[sha] = next(iter(values))
    dhash_clusters = _cluster_dhash(unique_hashes, dhash_threshold)
    cluster_by_sha = {}
    for cluster in dhash_clusters:
        for sha in cluster["unique_sha256"]:
            cluster_by_sha[sha] = cluster
        member_sha = set(cluster["unique_sha256"])
        cluster["file_ids"] = sorted(
            r["id"] for r in records if r["sha256"] in member_sha
        )
        cluster["files_count"] = len(cluster["file_ids"])
    for record in records:
        cluster = cluster_by_sha.get(record["sha256"])
        if cluster is not None:
            record["dhash_cluster"] = cluster["id"]

    # Chat linkage map: exact/casefold basename matches, opaque refs only.
    by_basename = defaultdict(list)
    for record in records:
        by_basename[record["_basename"].casefold()].append(record)

    chat_refs = []
    chat_summary = None
    if chat is not None:
        for key in sorted(chat["refs"]):
            ref = chat["refs"][key]
            candidates = by_basename.get(key, [])
            exact = [r for r in candidates if r["_basename"] == ref["name"]]
            if not candidates:
                provenance, confidence = "chat-missing", "none"
            elif len(candidates) > 1:
                provenance, confidence = "chat-attached-ambiguous", "basename-ambiguous"
            elif exact:
                provenance, confidence = "chat-attached", "exact-basename"
            else:
                provenance, confidence = "chat-attached", "casefold-basename"
            linked_ids = sorted(r["id"] for r in candidates)
            timestamps = sorted({m["timestamp"] for m in ref["messages"] if m["timestamp"]})
            for message in ref["messages"]:
                for record in candidates:
                    record["chat_links"].append({
                        "ref": ref["ref_id"],
                        "timestamp": message["timestamp"],
                        "caption_present": message["caption_present"],
                        "provenance": provenance,
                        "confidence": confidence,
                    })
            chat_refs.append({
                "ref": ref["ref_id"],
                "filename_hash": ref["filename_hash"],
                "extension": ref["extension"],
                "message_count": len(ref["messages"]),
                "timestamps": timestamps,
                "caption_present": any(m["caption_present"] for m in ref["messages"]),
                "caption_message_count": sum(1 for m in ref["messages"] if m["caption_present"]),
                "caption_lines": sum(m["caption_lines"] for m in ref["messages"]),
                "provenance": provenance,
                "confidence": confidence,
                "linked_file_ids": linked_ids,
            })

        media_attachments = chat["media_attachments"]
        media_total = sum(media_attachments.values())
        media_refs = [r for r in chat_refs if r["extension"] in MEDIA_ATTACHMENT_EXTENSIONS]
        media_messages_dh = Counter()
        media_captioned_messages = 0
        media_caption_lines = 0
        for ref_key, ref in chat["refs"].items():
            if ref["extension"] not in MEDIA_ATTACHMENT_EXTENSIONS:
                continue
            for message in ref["messages"]:
                if message["timestamp"]:
                    media_messages_dh[message["timestamp"][:13]] += 1
                if message["caption_present"]:
                    media_captioned_messages += 1
                    media_caption_lines += message["caption_lines"]
        top_bucket = media_messages_dh.most_common(1)
        attached_pdf = {k.casefold() for k, r in chat["refs"].items() if r["extension"] == "pdf"}
        all_pdf_refs = attached_pdf | chat["text_pdf_tokens"]
        file_basenames = set(by_basename)
        missing_media = [r for r in media_refs if r["provenance"] == "chat-missing"]
        missing_by_ext = Counter(r["extension"] for r in missing_media)
        chat_summary = {
            "present": True,
            "messages_total": chat["messages_total"],
            "attributed": chat["attributed"],
            "unattributed": chat["unattributed"],
            "preamble_lines": chat["preamble_lines"],
            "attachment_messages_total": chat["attachment_messages_total"],
            "media_attachment_messages": {
                "total": media_total,
                **{ext: media_attachments.get(ext, 0) for ext in ("jpg", "jpeg", "png", "webp", "pdf", "opus")},
            },
            "other_attachment_messages": dict(sorted(chat["other_attachments"].items())),
            "omitted_messages": chat["omitted_messages"],
            "omitted_with_caption": chat["omitted_with_caption"],
            "text_messages": chat["text_messages"],
            "media_unique_refs": len(media_refs),
            "media_repeated_ref_names": sum(1 for r in media_refs if r["message_count"] > 1),
            "media_extra_occurrences": sum(r["message_count"] - 1 for r in media_refs),
            "captioned_media_messages": media_captioned_messages,
            "caption_lines_media": media_caption_lines,
            "top_date_hour_media_attachments": top_bucket[0][1] if top_bucket else 0,
            "top_date_hour_media_denominator": media_total,
            "missing_media_refs_total": len(missing_media),
            "missing_media_refs_by_ext": dict(sorted(missing_by_ext.items())),
            "pdf_attached_refs_unique": len(attached_pdf),
            "pdf_text_mentions_unique": len(chat["text_pdf_tokens"]),
            "pdf_refs_unique_all": len(all_pdf_refs),
            "pdf_refs_missing_unique": sum(1 for name in all_pdf_refs if name not in file_basenames),
            "matched_files": sum(1 for r in records if r["chat_links"]),
        }
    else:
        chat_summary = {"present": False}

    for record in records:
        if record["chat_links"]:
            record["provenance"] = "chat-attached"
        elif record["bucket"] == "root":
            record["provenance"] = "root-unlinked"
        else:
            record["provenance"] = "nested-unlinked"

    dimensions = [r for r in records if r["width"] is not None and r["height"] is not None]
    orientation = Counter(
        "portrait" if r["height"] > r["width"] else "landscape" if r["width"] > r["height"] else "square"
        for r in dimensions
    )
    extension_counts = Counter(Path(r["_basename"]).suffix.lower().lstrip(".") for r in records)
    unique_sha = len(by_sha)
    summary = {
        "schema": SUMMARY_SCHEMA,
        "privacy": {
            "opaque_ids": True,
            "raw_paths": False,
            "raw_filenames": False,
            "raw_chat_text": False,
            "raw_senders": False,
        },
        "files": {
            "total": len(records),
            "root_bucket": sum(1 for r in records if r["bucket"] == "root"),
            "nested_bucket": sum(1 for r in records if r["bucket"] == "nested"),
            "extensions": dict(sorted(extension_counts.items())),
            "total_bytes": sum(r["bytes"] for r in records),
        },
        "dimensions": {
            "with_dimensions": len(dimensions),
            "image_errors": len(records) - len(dimensions),
            "unique_dimensions": len({(r["width"], r["height"]) for r in dimensions}),
            "portrait": orientation.get("portrait", 0),
            "landscape": orientation.get("landscape", 0),
            "square": orientation.get("square", 0),
            "min_width": min((r["width"] for r in dimensions), default=None),
            "max_width": max((r["width"] for r in dimensions), default=None),
            "min_height": min((r["height"] for r in dimensions), default=None),
            "max_height": max((r["height"] for r in dimensions), default=None),
        },
        "sha256": {
            "unique": unique_sha,
            "duplicate_extra_occurrences": len(records) - unique_sha,
        },
        "exact_duplicates": {
            "groups": len(exact_groups),
            "files_in_groups": sum(g["count"] for g in exact_groups),
            "cross_bucket_groups": sum(
                1 for g in exact_groups
                if {"root", "nested"} <= {r["bucket"] for r in records if r["id"] in set(g["file_ids"])}
            ),
        },
        "dhash": {
            "algorithm": "dhash64-9x8-adjacent-default-resize",
            "threshold": dhash_threshold,
            "input_unique_sha256": len(unique_hashes),
            "clusters": len(dhash_clusters),
            "unique_sha256_in_clusters": sum(c["unique_sha256_count"] for c in dhash_clusters),
            "files_in_clusters": sum(c["files_count"] for c in dhash_clusters),
            "largest_cluster_unique_sha256": max((c["unique_sha256_count"] for c in dhash_clusters), default=0),
        },
        "chat": chat_summary,
    }

    for record in records:
        del record["_basename"]
        del record["dhash_value"]

    manifest = {
        "schema": SCHEMA,
        "privacy": summary["privacy"],
        "dhash": {
            "algorithm": summary["dhash"]["algorithm"],
            "threshold": dhash_threshold,
            "cluster_method": "single-linkage union-find over unique SHA-256",
        },
        "files": sorted(records, key=lambda r: r["id"]),
        "exact_duplicate_groups": exact_groups,
        "dhash_clusters": dhash_clusters,
        "chat": {"refs": chat_refs},
        "summary": summary,
    }
    return manifest


def write_derived(derived, manifest, repo_root=None, sample_root=None):
    derived_path = Path(derived).resolve()
    if sample_root is not None:
        _ensure_derived_outside_corpus(derived_path, sample_root)
    ensure_private_output(derived_path / MANIFEST_NAME, repo_root=repo_root)
    ensure_private_output(derived_path / SUMMARY_NAME, repo_root=repo_root)
    derived_path.mkdir(parents=True, exist_ok=True)
    (derived_path / MANIFEST_NAME).write_text(
        json.dumps(manifest, ensure_ascii=False, indent=2, allow_nan=False) + "\n",
        encoding="utf-8",
    )
    (derived_path / SUMMARY_NAME).write_text(
        json.dumps(manifest["summary"], ensure_ascii=False, indent=2, allow_nan=False) + "\n",
        encoding="utf-8",
    )
    return derived_path / MANIFEST_NAME, derived_path / SUMMARY_NAME


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    build = commands.add_parser("build", help="build opaque manifest and aggregate summary")
    build.add_argument("--sample-root", required=True, type=Path)
    build.add_argument("--derived", required=True, type=Path)
    build.add_argument("--chat", type=Path)
    build.add_argument("--dhash-threshold", type=int, default=DEFAULT_DHASH_THRESHOLD)
    summary = commands.add_parser("summary", help="print the aggregate summary of a manifest")
    summary.add_argument("--manifest", required=True, type=Path)
    args = parser.parse_args(argv)

    try:
        if args.command == "build":
            ensure_private_output(args.derived / MANIFEST_NAME)
            _ensure_derived_outside_corpus(args.derived, args.sample_root)
            manifest = build_manifest(args.sample_root, args.chat, args.dhash_threshold)
            manifest_path, summary_path = write_derived(args.derived, manifest, sample_root=args.sample_root)
            print(json.dumps({
                "manifest": str(manifest_path),
                "summary": str(summary_path),
                "aggregates": manifest["summary"],
            }, ensure_ascii=False, indent=2, allow_nan=False))
        else:
            manifest = json.loads(args.manifest.read_text(encoding="utf-8"))
            print(json.dumps(manifest["summary"], ensure_ascii=False, indent=2, allow_nan=False))
    except (GuardError, OSError, ValueError) as error:
        parser.exit(2, f"{type(error).__name__}: {error}\n")


if __name__ == "__main__":
    main()
