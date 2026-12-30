"""Synthetic tests for the private OCR-01 corpus manifest and annotation CLI.

All fixtures are generated in temporary directories; no private corpus, chat
export, image or label value is read, committed or required. Guard tests check
that the repository tracks no path under the private ``sample/`` area and that
the tooling contains no absolute drive-path literals.
"""
import importlib.util
import json
import re
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

REPO = Path(__file__).resolve().parents[1]
CORPUS_DIR = REPO / "scripts" / "ocr-corpus"
MANIFEST_SCRIPT = CORPUS_DIR / "manifest.py"
LABEL_SCRIPT = CORPUS_DIR / "label.py"


def _load(name, path):
    spec = importlib.util.spec_from_file_location(name, path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


manifest = _load("ocr_corpus_manifest", MANIFEST_SCRIPT)
label = _load("ocr_corpus_label", LABEL_SCRIPT)


def _run(script, *args, cwd=None):
    return subprocess.run(
        [sys.executable, "-I", str(script), *[str(arg) for arg in args]],
        capture_output=True, text=True, encoding="utf-8", cwd=cwd or REPO,
    )


def _pattern_image(kind, size=(32, 24)):
    from PIL import Image
    image = Image.new("RGB", size)
    pixels = image.load()
    for y in range(size[1]):
        for x in range(size[0]):
            if kind == "white":
                value = 255
            elif kind == "black":
                value = 0
            elif kind == "ramp_down":
                value = 255 - (x * 255) // (size[0] - 1)
            elif kind == "ramp_down2":
                value = 200 - (x * 200) // (size[0] - 1)
            elif kind == "checker":
                value = 255 if (x // 4 + y // 4) % 2 == 0 else 0
            elif kind == "vert":
                value = 255 if (x // 8) % 2 == 0 else 0
            else:
                raise ValueError(kind)
            pixels[x, y] = (value, value, value)
    return image


def make_synthetic_corpus(root):
    """Create a small synthetic corpus: images, duplicates, chat export."""
    root.mkdir(parents=True, exist_ok=True)
    export = root / "export"
    export.mkdir()
    for name, kind in (("white.png", "white"), ("black.png", "black"),
                       ("ramp_down.png", "ramp_down"), ("ramp_down2.png", "ramp_down2")):
        _pattern_image(kind).save(root / name)
    checker = root / "dup1.jpg"
    _pattern_image("checker").save(checker, quality=95)
    shutil.copyfile(checker, root / "dup2.jpg")
    (root / "corrupt.jpg").write_bytes(b"\xff\xd8\xff\xe0 not an image")
    _pattern_image("vert").save(export / "IMG-20260101-WA0001.jpg", quality=95)
    _pattern_image("checker").save(export / "pic.PNG")
    chat = "\n".join([
        "12/27/25, 13:52 - Messages and calls are end-to-end encrypted. Learn more",
        "1/2/26, 10:00 - SECRETSENDER: IMG-20260101-WA0001.jpg (file attached)",
        "1/2/26, 10:01 - SECRETSENDER: IMG-20260101-WA0001.jpg (file attached)",
        "SECRETCAPTION one",
        "SECRETCAPTION two",
        "1/2/26, 10:02 - SECRETSENDER: pic.png (file attached)",
        "1/3/26, 09:00 - SECRETSENDER: doc-1.pdf (file attached)",
        "1/3/26, 09:05 - SECRETSENDER: رسید-۱۲.pdf (file attached)",
        "1/3/26, 09:06 - SECRETSENDER: <Media omitted>",
        "caption mentions ref-9.pdf",
        "1/3/26, 09:07 - SECRETSENDER: hello SECRETBODY",
    ]) + "\n"
    (export / "chat-synthetic.txt").write_text(chat, encoding="utf-8")
    return export


def _file_id(relative):
    return manifest.opaque_id("f", f"file:{relative}")


class ManifestUnitTests(unittest.TestCase):
    def test_opaque_id_and_timestamps(self):
        self.assertEqual(manifest.opaque_id("f", "file:a"), manifest.opaque_id("f", "file:a"))
        self.assertTrue(manifest.opaque_id("f", "file:a").startswith("f-"))
        self.assertRegex(manifest.opaque_id("f", "file:a"), r"^f-[0-9a-f]{16}$")
        self.assertEqual(manifest._item_timestamp("12", "30", "26", "13", "38"),
                         "2026-12-30T13:38")
        self.assertEqual(manifest._item_timestamp("1", "2", "2025", "9", "5"),
                         "2025-01-02T09:05")
        self.assertIsNone(manifest._item_timestamp("12", "32", "26", "13", "38"))
        self.assertIsNone(manifest._item_timestamp("1", "2", "26", "24", "00"))

    def test_dhash_patterns_are_known(self):
        expected = {
            "white": 0,
            "black": 0,
            "ramp_down": (1 << 64) - 1,
            "ramp_down2": (1 << 64) - 1,
            "checker": 0xA55A5AA55AA5A55A,
            "vert": 0x6666666666666666,
        }
        for kind, value in expected.items():
            with self.subTest(kind=kind):
                self.assertEqual(manifest.dhash64(_pattern_image(kind)), value)

    def test_dhash_threshold_clustering(self):
        hashes = {
            "a": 0,
            "b": 0b111,                             # distance 3 from a -> same cluster
            "c": 0b1111111 << 40,                   # distance 7 from a -> separate
            "d": (0b1111111 << 40) | 1,             # distance 1 from c (8 from a) -> joins c
        }
        clusters = manifest._cluster_dhash(hashes, 6)
        members = [c["unique_sha256"] for c in clusters]
        self.assertEqual(sorted(members), [["a", "b"], ["c", "d"]])
        self.assertEqual([c["max_hamming"] for c in clusters], [3, 1])
        self.assertTrue(all(c["id"].startswith("d-") for c in clusters))
        # At threshold 0 nothing joins.
        self.assertEqual(manifest._cluster_dhash(hashes, 0), [])
        # Single-linkage: a-b (3) and b-e (3) merge even though a-e distance is 6? <=6 anyway;
        # use a non-transitive case: a=0, b=bits 0..2, e=b | bits 16..18 -> a-e=6 <=6 merges.
        transitive = {"a": 0, "b": 0b111, "e": 0b111 | (0b111 << 20)}
        self.assertEqual(manifest._cluster_dhash(transitive, 6)[0]["unique_sha256"], ["a", "b", "e"])

    def test_ensure_private_output_refuses_non_ignored_repository_path(self):
        with tempfile.TemporaryDirectory() as work:
            work_path = Path(work)
            outside = work_path / "derived" / "file.json"
            self.assertEqual(manifest.ensure_private_output(outside, repo_root=REPO), outside.resolve())
            fake_repo = work_path / "not-a-repo"
            fake_repo.mkdir()
            # Not a git repository -> git check-ignore fails -> fail closed.
            with self.assertRaises(manifest.GuardError):
                manifest.ensure_private_output(fake_repo / "x.json", repo_root=fake_repo)


class ManifestCliTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name) / "corpus"
        self.derived = Path(self.temp.name) / "derived"
        self.export = make_synthetic_corpus(self.root)

    def build(self, *extra):
        return _run(MANIFEST_SCRIPT, "build", "--sample-root", self.root,
                    "--derived", self.derived, *extra)

    def test_build_manifest_aggregates_and_linkage(self):
        result = self.build()
        self.assertEqual(result.returncode, 0, result.stderr)
        manifest_path = self.derived / manifest.MANIFEST_NAME
        summary_path = self.derived / manifest.SUMMARY_NAME
        self.assertTrue(manifest_path.is_file() and summary_path.is_file())
        data = json.loads(manifest_path.read_text(encoding="utf-8"))
        summary = json.loads(summary_path.read_text(encoding="utf-8"))
        self.assertEqual(data["schema"], manifest.SCHEMA)
        self.assertEqual(data["summary"], summary)

        files = summary["files"]
        self.assertEqual((files["total"], files["root_bucket"], files["nested_bucket"]), (9, 7, 2))
        self.assertEqual(files["extensions"], {"jpg": 4, "png": 5})
        self.assertEqual((summary["dimensions"]["with_dimensions"],
                          summary["dimensions"]["image_errors"]), (8, 1))
        self.assertEqual((summary["dimensions"]["landscape"], summary["dimensions"]["portrait"],
                          summary["dimensions"]["unique_dimensions"]), (8, 0, 1))
        self.assertEqual(summary["sha256"], {"unique": 8, "duplicate_extra_occurrences": 1})
        self.assertEqual(summary["exact_duplicates"],
                         {"groups": 1, "files_in_groups": 2, "cross_bucket_groups": 0})
        self.assertEqual(summary["dhash"]["input_unique_sha256"], 7)
        self.assertEqual((summary["dhash"]["clusters"],
                          summary["dhash"]["unique_sha256_in_clusters"],
                          summary["dhash"]["files_in_clusters"]), (3, 6, 7))
        self.assertEqual(summary["dhash"]["threshold"], 6)

        chat = summary["chat"]
        self.assertTrue(chat["present"])
        self.assertEqual((chat["messages_total"], chat["attributed"], chat["unattributed"]), (8, 7, 1))
        self.assertEqual(chat["attachment_messages_total"], 5)
        self.assertEqual(chat["media_attachment_messages"]["total"], 5)
        self.assertEqual((chat["media_attachment_messages"]["jpg"],
                          chat["media_attachment_messages"]["png"],
                          chat["media_attachment_messages"]["pdf"]), (2, 1, 2))
        self.assertEqual((chat["omitted_messages"], chat["omitted_with_caption"]), (1, 1))
        self.assertEqual(chat["text_messages"], 2)
        self.assertEqual((chat["media_unique_refs"], chat["media_repeated_ref_names"],
                          chat["media_extra_occurrences"]), (4, 1, 1))
        self.assertEqual((chat["captioned_media_messages"], chat["caption_lines_media"]), (1, 2))
        self.assertEqual((chat["top_date_hour_media_attachments"],
                          chat["top_date_hour_media_denominator"]), (3, 5))
        self.assertEqual((chat["missing_media_refs_total"], chat["missing_media_refs_by_ext"]),
                         (2, {"pdf": 2}))
        self.assertEqual((chat["pdf_attached_refs_unique"], chat["pdf_text_mentions_unique"],
                          chat["pdf_refs_unique_all"], chat["pdf_refs_missing_unique"]), (2, 1, 3, 3))
        self.assertEqual(chat["matched_files"], 2)

        by_id = {f["id"]: f for f in data["files"]}
        self.assertEqual(len(by_id), 9)
        image_id = _file_id("export/IMG-20260101-WA0001.jpg")
        pic_id = _file_id("export/pic.PNG")
        dup1_id = _file_id("dup1.jpg")
        dup2_id = _file_id("dup2.jpg")
        corrupt_id = _file_id("corrupt.jpg")
        self.assertEqual(by_id[image_id]["provenance"], "chat-attached")
        self.assertEqual(by_id[pic_id]["provenance"], "chat-attached")
        self.assertEqual(by_id[_file_id("white.png")]["provenance"], "root-unlinked")
        self.assertEqual(len(by_id[image_id]["chat_links"]), 2)
        links = sorted(by_id[image_id]["chat_links"], key=lambda item: item["timestamp"])
        self.assertEqual([link["timestamp"] for link in links],
                         ["2026-01-02T10:00", "2026-01-02T10:01"])
        self.assertEqual([link["caption_present"] for link in links], [False, True])
        self.assertTrue(all(link["confidence"] == "exact-basename" for link in links))
        self.assertEqual(by_id[pic_id]["chat_links"][0]["confidence"], "casefold-basename")
        self.assertEqual(by_id[dup1_id]["sha256"], by_id[dup2_id]["sha256"])
        self.assertEqual(by_id[dup1_id]["exact_group"], by_id[dup2_id]["exact_group"])
        self.assertIsNotNone(by_id[dup1_id]["dhash_cluster"])
        self.assertEqual(by_id[dup1_id]["dhash_cluster"], by_id[pic_id]["dhash_cluster"])
        self.assertEqual(by_id[_file_id("white.png")]["dhash_cluster"],
                         by_id[_file_id("black.png")]["dhash_cluster"])
        self.assertIsNone(by_id[corrupt_id]["dhash"])
        self.assertIsNone(by_id[corrupt_id]["dhash_cluster"])
        self.assertIsNotNone(by_id[corrupt_id]["image_error"])
        self.assertIsNone(by_id[corrupt_id]["width"])

        refs = data["chat"]["refs"]
        self.assertEqual(len(refs), 4)
        by_ext = {}
        for ref in refs:
            by_ext.setdefault(ref["extension"], []).append(ref)
        self.assertEqual(by_ext["jpg"][0]["provenance"], "chat-attached")
        self.assertEqual(by_ext["jpg"][0]["confidence"], "exact-basename")
        self.assertEqual(by_ext["jpg"][0]["message_count"], 2)
        self.assertEqual(by_ext["jpg"][0]["linked_file_ids"], [image_id])
        self.assertEqual(by_ext["png"][0]["confidence"], "casefold-basename")
        self.assertEqual(by_ext["png"][0]["linked_file_ids"], [pic_id])
        for ref in by_ext["pdf"]:
            self.assertEqual((ref["provenance"], ref["confidence"], ref["linked_file_ids"]),
                             ("chat-missing", "none", []))
        self.assertEqual(sorted(r["extension"] for r in refs), ["jpg", "pdf", "pdf", "png"])

        # Privacy: no raw filename, sender, caption, text or path fragments.
        manifest_text = manifest_path.read_text(encoding="utf-8")
        summary_text = summary_path.read_text(encoding="utf-8")
        for marker in ("SECRETSENDER", "SECRETCAPTION", "SECRETBODY", "IMG-2026", "pic.",
                       "doc-1", "ref-9", "رسید", "chat-synthetic", "export"):
            with self.subTest(marker=marker):
                self.assertNotIn(marker, manifest_text)
                self.assertNotIn(marker, summary_text)
        self.assertTrue(all(ord(ch) < 128 for ch in manifest_text))
        self.assertTrue(all(ord(ch) < 128 for ch in summary_text))

    def test_summary_command_and_explicit_chat(self):
        result = self.build("--chat", self.export / "chat-synthetic.txt")
        self.assertEqual(result.returncode, 0, result.stderr)
        printed = json.loads(result.stdout)
        self.assertEqual(printed["aggregates"]["files"]["total"], 9)
        summary_cmd = _run(MANIFEST_SCRIPT, "summary", "--manifest",
                           self.derived / manifest.MANIFEST_NAME)
        self.assertEqual(summary_cmd.returncode, 0, summary_cmd.stderr)
        self.assertEqual(json.loads(summary_cmd.stdout), printed["aggregates"])

    def test_build_refuses_derived_inside_corpus_root(self):
        before = {p.relative_to(self.root).as_posix(): p.read_bytes()
                  for p in self.root.rglob("*") if p.is_file()}
        inside = self.root / "derived"
        result = _run(MANIFEST_SCRIPT, "build", "--sample-root", self.root, "--derived", inside)
        self.assertEqual(result.returncode, 2)
        self.assertIn("corpus root", result.stderr)
        self.assertFalse(inside.exists())
        after = {p.relative_to(self.root).as_posix(): p.read_bytes()
                 for p in self.root.rglob("*") if p.is_file()}
        self.assertEqual(before, after)

    def test_build_refuses_non_ignored_repository_derived_path(self):
        probe = REPO / "docs" / "review" / "ocr01-derived-probe"
        self.assertFalse(probe.exists())
        result = _run(MANIFEST_SCRIPT, "build", "--sample-root", self.root,
                      "--derived", probe)
        self.assertEqual(result.returncode, 2)
        self.assertIn("non-ignored", result.stderr)
        self.assertFalse(probe.exists())

    def test_build_without_chat_still_works(self):
        (self.export / "chat-synthetic.txt").unlink()
        result = self.build()
        self.assertEqual(result.returncode, 0, result.stderr)
        summary = json.loads(result.stdout)["aggregates"]
        self.assertEqual(summary["chat"], {"present": False})
        self.assertEqual(summary["files"]["total"], 9)


class LabelUnitTests(unittest.TestCase):
    def _label_kwargs(self, **overrides):
        values = dict(
            sample="f-abc", reviewer="R1", tracking="001234", amount="800000",
            unit="IRR", bank="bank-a", form="app", version="v1", quality="clear",
            channel="telegram",
        )
        values.update(overrides)
        return values

    def test_make_and_validate_label(self):
        record = label.make_label(**self._label_kwargs())
        self.assertEqual(record["schema"], label.SCHEMA)
        self.assertEqual(record["truth"], {"tracking": "001234", "amount": "800000", "unit": "IRR"})
        self.assertEqual(label.validate_label_record(record), record)
        for change in (
            dict(sample=" bad"), dict(reviewer="R 1"), dict(version=""),
            dict(bank=" bank"), dict(tracking=""), dict(supported=1),
        ):
            with self.subTest(change=change):
                with self.assertRaises(label.ValidationError):
                    label.make_label(**self._label_kwargs(**change))

    def test_rejects_extra_missing_and_truth_shape(self):
        record = label.make_label(**self._label_kwargs())
        bad_extra = dict(record, extra=1)
        with self.assertRaises(label.ValidationError):
            label.validate_label_record(bad_extra)
        missing = {k: v for k, v in record.items() if k != "version"}
        with self.assertRaises(label.ValidationError):
            label.validate_label_record(missing)
        bad_truth = dict(record, truth={"tracking": "1", "amount": "2"})
        with self.assertRaises(label.ValidationError):
            label.validate_label_record(bad_truth)

    def test_adjudicate_records_rules(self):
        agree_a = label.make_label(**self._label_kwargs())
        agree_b = label.make_label(**self._label_kwargs(reviewer="R2"))
        finals, pending = label.adjudicate_records([agree_a, agree_b])
        self.assertEqual(pending, [])
        self.assertEqual(len(finals), 1)
        self.assertEqual((finals[0]["resolution"], finals[0]["reviewer"], finals[0]["checker"]),
                         ("agree", "R1", "R2"))
        self.assertIsNone(finals[0]["adjudicator"])

        single = label.make_label(**self._label_kwargs(sample="f-single"))
        _, pending = label.adjudicate_records([single])
        self.assertEqual(pending, [{"sample": "f-single", "reason": "needs-second-distinct-reviewer"}])

        differ_a = label.make_label(**self._label_kwargs(sample="f-diff"))
        differ_b = label.make_label(**self._label_kwargs(sample="f-diff", reviewer="R2",
                                                        tracking="009999"))
        _, pending = label.adjudicate_records([differ_a, differ_b])
        self.assertEqual(pending[0]["reason"], "disagreement-needs-adjudication")
        resolved = {"truth": {"tracking": "001234", "amount": "800000", "unit": "IRR"},
                    "bank": "bank-a", "form": "app", "version": "v1", "quality": "clear",
                    "channel": "telegram", "supported": True, "duplicate": False,
                    "eligible": True}
        same_reviewer = label.make_adjudication("f-diff", "R1", resolved, "tie")
        _, pending = label.adjudicate_records([differ_a, differ_b, same_reviewer])
        self.assertEqual(pending[0]["reason"], "adjudicator-must-differ-from-reviewers")
        third = label.make_adjudication("f-diff", "R3", resolved, "tie")
        finals, pending = label.adjudicate_records([differ_a, differ_b, third])
        self.assertEqual(pending, [])
        self.assertEqual((finals[0]["resolution"], finals[0]["adjudicator"], finals[0]["reason"]),
                         ("adjudicated", "R3", "tie"))
        self.assertEqual(finals[0]["truth"]["tracking"], "001234")

    def test_parse_jsonl_rejects_duplicates_and_duplicate_keys(self):
        record = label.make_label(**self._label_kwargs())
        line = label.canonical_line(record)
        with self.assertRaises(label.ValidationError):
            label.parse_jsonl_text(line + "\n" + line + "\n")
        duplicate_key = '{"schema":"goldsettle-ocr-label-v1","schema":"x"}\n'
        with self.assertRaises(label.ValidationError):
            label.parse_jsonl_text(duplicate_key)
        with self.assertRaises(label.ValidationError):
            label.parse_jsonl_text("not json\n")


class LabelCliTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        work = Path(self.temp.name)
        self.work = work
        self.root = work / "corpus"
        self.derived = work / "derived"
        self.export = make_synthetic_corpus(self.root)
        build = _run(MANIFEST_SCRIPT, "build", "--sample-root", self.root, "--derived", self.derived)
        self.assertEqual(build.returncode, 0, build.stderr)
        self.manifest_path = self.derived / manifest.MANIFEST_NAME
        self.manifest_data = json.loads(self.manifest_path.read_text(encoding="utf-8"))
        self.samples = [row["id"] for row in self.manifest_data["files"]]
        self.sample_a, self.sample_b = self.samples[0], self.samples[1]
        self.tasks = work / "tasks.jsonl"
        self.labels = work / "labels.jsonl"
        self.finals = work / "finals.jsonl"

    def _label(self, jsonl, sample, reviewer, tracking="001234", **extra):
        args = ["label", "--jsonl", jsonl, "--sample", sample, "--reviewer", reviewer,
                "--tracking", tracking, "--amount", "800000", "--unit", "IRR",
                "--bank", "bank-a", "--form", "app", "--version", "v1",
                "--quality", "clear", "--channel", "telegram"]
        for key, value in extra.items():
            if isinstance(value, bool):
                args.append(f"--{key}" if value else f"--no-{key}")
            else:
                args.extend([f"--{key}", value])
        return _run(LABEL_SCRIPT, *args)

    def _resolve(self, jsonl, sample, adjudicator, tracking="001234", reason="tie-break"):
        args = ["resolve", "--jsonl", jsonl, "--sample", sample, "--adjudicator", adjudicator,
                "--tracking", tracking, "--amount", "800000", "--unit", "IRR",
                "--bank", "bank-a", "--form", "app", "--version", "v1",
                "--quality", "clear", "--channel", "telegram", "--reason", reason]
        return _run(LABEL_SCRIPT, *args)

    def test_template_and_double_label_roundtrip_and_adjudication(self):
        result = _run(LABEL_SCRIPT, "template", "--manifest", self.manifest_path, "--out", self.tasks)
        self.assertEqual(result.returncode, 0, result.stderr)
        tasks = [json.loads(line) for line in self.tasks.read_text(encoding="utf-8").splitlines()]
        self.assertEqual(len(tasks), 9)
        self.assertEqual([t["sample"] for t in tasks], sorted(self.samples))
        self.assertTrue(all(t["kind"] == "task" for t in tasks))

        first = self._label(self.labels, self.sample_a, "R1", tasks=self.tasks)
        self.assertEqual(first.returncode, 0, first.stderr)
        duplicate = self._label(self.labels, self.sample_a, "R1")
        self.assertEqual(duplicate.returncode, 2)
        self.assertIn("duplicate", duplicate.stderr)
        unknown = self._label(self.labels, "f-unknown", "R1", tasks=self.tasks)
        self.assertEqual(unknown.returncode, 2)
        self.assertIn("not present", unknown.stderr)

        self.assertEqual(self._label(self.labels, self.sample_a, "R2").returncode, 0)
        self.assertEqual(self._label(self.labels, self.sample_b, "R1").returncode, 0)
        self.assertEqual(self._label(self.labels, self.sample_b, "R2", tracking="009999").returncode, 0)
        validate = _run(LABEL_SCRIPT, "validate", "--jsonl", self.labels)
        self.assertEqual(validate.returncode, 0, validate.stderr)
        self.assertEqual(json.loads(validate.stdout),
                         {"records": 4, "labels": 4, "adjudications": 0, "samples": 2, "reviewers": 2})

        roundtrip_out = self.work / "roundtrip.jsonl"
        roundtrip = _run(LABEL_SCRIPT, "roundtrip", "--jsonl", self.labels, "--out", roundtrip_out)
        self.assertEqual(roundtrip.returncode, 0, roundtrip.stderr)
        self.assertEqual(json.loads(roundtrip.stdout)["roundtrip"], True)
        self.assertEqual(roundtrip_out.read_text(encoding="utf-8"),
                         self.labels.read_text(encoding="utf-8"))

        pending = _run(LABEL_SCRIPT, "adjudicate", "--jsonl", self.labels, "--out", self.finals)
        self.assertEqual(pending.returncode, 2)
        pending_summary = json.loads(pending.stdout)
        self.assertEqual((pending_summary["resolved"], pending_summary["pending"]), (1, 1))
        self.assertEqual(pending_summary["pending_samples"],
                         [{"sample": self.sample_b, "reason": "disagreement-needs-adjudication"}])
        finals = [json.loads(line) for line in self.finals.read_text(encoding="utf-8").splitlines()]
        self.assertEqual([(f["sample"], f["resolution"]) for f in finals],
                         [(self.sample_a, "agree")])

        same_reviewer = self._resolve(self.labels, self.sample_b, "R1", tracking="001234")
        self.assertEqual(same_reviewer.returncode, 2)
        self.assertIn("adjudicator must differ", same_reviewer.stderr)
        resolved = self._resolve(self.labels, self.sample_b, "R3", tracking="001234")
        self.assertEqual(resolved.returncode, 0, resolved.stderr)
        done = _run(LABEL_SCRIPT, "adjudicate", "--jsonl", self.labels, "--out", self.finals)
        self.assertEqual(done.returncode, 0, done.stderr)
        summary = json.loads(done.stdout)
        self.assertEqual((summary["resolved"], summary["resolved_agree"],
                          summary["resolved_adjudicated"], summary["pending"]), (2, 1, 1, 0))
        finals = [json.loads(line) for line in self.finals.read_text(encoding="utf-8").splitlines()]
        by_sample = {f["sample"]: f for f in finals}
        self.assertEqual(by_sample[self.sample_a]["resolution"], "agree")
        diff = by_sample[self.sample_b]
        self.assertEqual((diff["resolution"], diff["reviewer"], diff["checker"],
                          diff["adjudicator"], diff["reason"], diff["truth"]["tracking"]),
                         ("adjudicated", "R1", "R2", "R3", "tie-break", "001234"))

    def test_roundtrip_canonicalizes_messy_input(self):
        record = label.make_label(sample="f-x", reviewer="R1", tracking="1", amount="2", unit="IRR",
                                  bank="b", form="f", version="v", quality="q", channel="c")
        messy = self.work / "messy.jsonl"
        messy.write_text(json.dumps(record, ensure_ascii=False, indent=None) + "\n", encoding="utf-8")
        out = self.work / "clean.jsonl"
        result = _run(LABEL_SCRIPT, "roundtrip", "--jsonl", messy, "--out", out)
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(out.read_text(encoding="utf-8"),
                         label.canonical_line(record) + "\n")
        again = self.work / "clean2.jsonl"
        self.assertEqual(_run(LABEL_SCRIPT, "roundtrip", "--jsonl", out, "--out", again).returncode, 0)
        self.assertEqual(again.read_text(encoding="utf-8"), out.read_text(encoding="utf-8"))

    def test_validate_rejects_bad_files(self):
        bad = self.work / "bad.jsonl"
        bad.write_text('{"schema":"goldsettle-ocr-label-v1","kind":"label","sample":"s"}\n',
                       encoding="utf-8")
        result = _run(LABEL_SCRIPT, "validate", "--jsonl", bad)
        self.assertEqual(result.returncode, 2)
        self.assertIn("missing", result.stderr)
        bad.write_text("{not json}\n", encoding="utf-8")
        self.assertEqual(_run(LABEL_SCRIPT, "validate", "--jsonl", bad).returncode, 2)

    def test_allow_incomplete_adjudication(self):
        self.assertEqual(self._label(self.labels, self.sample_a, "R1").returncode, 0)
        result = _run(LABEL_SCRIPT, "adjudicate", "--jsonl", self.labels,
                      "--out", self.finals, "--allow-incomplete")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(json.loads(result.stdout)["pending"], 1)
        self.assertEqual(self.finals.read_text(encoding="utf-8"), "")

    def test_inventory_template_and_validation(self):
        template_path = self.work / "inventory.json"
        result = _run(LABEL_SCRIPT, "inventory-template", "--out", template_path)
        self.assertEqual(result.returncode, 0, result.stderr)
        template = json.loads(template_path.read_text(encoding="utf-8"))
        self.assertEqual((template["schema"], template["rows"]), (label.INVENTORY_SCHEMA, []))
        valid = _run(LABEL_SCRIPT, "inventory-validate", "--file", template_path)
        self.assertEqual(valid.returncode, 0, valid.stderr)
        self.assertEqual(json.loads(valid.stdout),
                         {"rows": 0, "banks": 0, "forms": 0, "versions": 0})

        template["rows"] = [
            {"bank": "bank-a", "form": "app", "version": "v1", "sample_ids": ["f-1"],
             "tracking_rule_id": "rule-1", "notes": "synthetic"},
            {"bank": "bank-b", "form": "paper", "version": "v2", "sample_ids": []},
        ]
        template_path.write_text(json.dumps(template), encoding="utf-8")
        valid = _run(LABEL_SCRIPT, "inventory-validate", "--file", template_path)
        self.assertEqual(valid.returncode, 0, valid.stderr)
        self.assertEqual(json.loads(valid.stdout),
                         {"rows": 2, "banks": 2, "forms": 2, "versions": 2})

        template["rows"].append(dict(template["rows"][0], sample_ids=[]))
        template_path.write_text(json.dumps(template), encoding="utf-8")
        duplicate = _run(LABEL_SCRIPT, "inventory-validate", "--file", template_path)
        self.assertEqual(duplicate.returncode, 2)
        self.assertIn("duplicates", duplicate.stderr)

        template["rows"] = [{"bank": "bank-a", "form": "app"}]
        template_path.write_text(json.dumps(template), encoding="utf-8")
        missing = _run(LABEL_SCRIPT, "inventory-validate", "--file", template_path)
        self.assertEqual(missing.returncode, 2)

    def test_cli_refuses_non_ignored_repository_output(self):
        probe_labels = REPO / "docs" / "review" / "ocr01-probe-labels.jsonl"
        probe_inventory = REPO / "docs" / "review" / "ocr01-probe-inventory.json"
        for path in (probe_labels, probe_inventory):
            self.assertFalse(path.exists())
        result = self._label(probe_labels, self.sample_a, "R1")
        self.assertEqual(result.returncode, 2)
        self.assertIn("non-ignored", result.stderr)
        self.assertFalse(probe_labels.exists())
        result = _run(LABEL_SCRIPT, "inventory-template", "--out", probe_inventory)
        self.assertEqual(result.returncode, 2)
        self.assertFalse(probe_inventory.exists())


class PrivacyGuardTests(unittest.TestCase):
    def test_no_private_paths_tracked(self):
        tracked = subprocess.run(["git", "-C", str(REPO), "ls-files", "-z", "--", "sample"],
                                 capture_output=True, check=True).stdout
        self.assertEqual(tracked, b"")
        everything = subprocess.run(["git", "-C", str(REPO), "ls-files", "-z"],
                                    capture_output=True, check=True).stdout.decode("utf-8").split("\0")
        self.assertFalse([p for p in everything if p.startswith("sample/")])
        self.assertFalse([p for p in everything if p.startswith("sample/derived/")])

    def test_ocr_corpus_scripts_have_no_drive_path_literals(self):
        drive_path = re.compile(r"[A-Za-z]:[\\/]")
        for path in sorted(CORPUS_DIR.glob("*.py")):
            text = path.read_text(encoding="utf-8")
            with self.subTest(path=path.name):
                self.assertIsNone(drive_path.search(text),
                                  "tooling must take corpus paths as arguments, not literals")
                self.assertNotIn("goldsettle.local.json", text)
        self.assertIsNone(drive_path.search(Path(__file__).read_text(encoding="utf-8")))


if __name__ == "__main__":
    unittest.main()