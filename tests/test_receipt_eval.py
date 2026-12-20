import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

from scripts.receipt_eval import evaluate, synthetic


SCRIPT = Path(__file__).resolve().parents[1] / "scripts" / "receipt_eval.py"


class ReceiptEvaluation(unittest.TestCase):
    def test_denominators(self):
        report = evaluate(synthetic())
        overall = report["overall"]
        self.assertEqual(report["input"], dict(tune=1, test=3, unsupported_auto=0))
        self.assertEqual((overall["n"], overall["payments"], overall["exact_tracking"]), (3, 2, 2))
        self.assertEqual((overall["p95_ms"], overall["p95_n"]), (390, 3))
        self.assertEqual((overall["referrals"], overall["staff_seconds"]), (1, 30))
        strata = {item["quality"]: item for item in report["strata"]}
        self.assertEqual(set(strata), {"clear", "poor", "photo"})
        self.assertEqual((strata["poor"]["n"], strata["poor"]["exact_tracking"]), (1, 0))

    def test_strata_keep_bank_form_channel_and_quality_separate(self):
        row = synthetic()[0]
        rows = [row, dict(row, sample="s2", bank="another-bank"),
                dict(row, sample="s3", form="another-form"),
                dict(row, sample="s4", channel="another-channel"),
                dict(row, sample="s5", quality="poor")]
        report = evaluate(rows)
        keys = ("bank", "form", "channel", "quality")
        expected = {tuple(sample[key] for key in keys) for sample in rows}
        self.assertEqual(len(report["strata"]), 5)
        self.assertEqual({tuple(group[key] for key in keys) for group in report["strata"]}, expected)
        self.assertTrue(all(group["p95_n"] == 1 for group in report["strata"]))

    def test_no_held_out_data(self):
        for rows in ([], [synthetic()[-1]]):
            with self.subTest(rows=len(rows)):
                report = evaluate(rows)
                self.assertEqual(report["status"], "N/A")
                self.assertEqual(report["strata"], [])
                self.assertEqual(report["overall"]["p95_n"], 0)
                for key in ("exact_rate", "p95_ms", "cost_irr"):
                    self.assertIsNone(report["overall"][key])

    def test_leakage_and_duplicate_sample_ids(self):
        rows = synthetic()
        for change in (dict(split="tune"), dict(sample=rows[0]["sample"]), dict(payment="p1 ")):
            with self.subTest(change=change):
                with self.assertRaisesRegex(ValueError, "row 3"):
                    evaluate([rows[0], rows[1], dict(rows[2], **change), rows[3]])

    def test_critical(self):
        row = synthetic()[0]
        for update in (dict(supported=False), dict(prediction=dict(row["truth"], tracking="001235")),
                       dict(prediction=dict(row["truth"], tracking=1234)), dict(duplicate=True)):
            with self.subTest(update=update):
                report = evaluate([dict(row, **update)])
                self.assertEqual(report["status"], "BLOCKED")
                self.assertEqual(report["overall"]["false_accept"], 1)

    def test_unsupported_automatic_decision_blocks_in_both_splits(self):
        row = synthetic()[0]
        for split in ("tune", "test"):
            with self.subTest(split=split):
                report = evaluate([dict(row, supported=False, split=split)])
                self.assertEqual(report["status"], "BLOCKED")
                self.assertEqual(report["input"]["unsupported_auto"], 1)
        report = evaluate([dict(row, supported=False, decision="review")])
        self.assertEqual(report["overall"]["false_accept"], 0)
        self.assertEqual(report["overall"]["referrals"], 1)

    def test_missing_fields_and_confusion_counts(self):
        row = synthetic()[0]
        rows = [row,
                dict(row, sample="s2", prediction={"amount": "80000"}, decision="review"),
                dict(row, sample="s3", decision="duplicate", cost_irr=7)]
        result = evaluate(rows)["overall"]
        self.assertEqual(result["missing_predictions"], dict(tracking=1, amount=0, unit=1))
        self.assertEqual((result["amount_errors"], result["unit_errors"]), (1, 1))
        self.assertEqual((result["true_accept"], result["false_accept"]), (1, 0))
        self.assertEqual((result["true_reject"], result["false_reject"]), (1, 1))
        self.assertEqual((result["false_duplicate"], result["cost_irr"]), (1, 7))

    def test_input_integrity(self):
        row = synthetic()[0]
        for bad in ({}, "[]", None):
            with self.subTest(root=bad), self.assertRaises(ValueError):
                evaluate(bad)
        for change in (dict(checker=row["reviewer"]), dict(truth=[]), dict(decision="pending"),
                       dict(queue_ms=True), dict(read_ms=float("nan")), dict(cost_irr=-1),
                       dict(queue_ms=1e308, read_ms=1e308)):
            with self.subTest(change=change), self.assertRaisesRegex(ValueError, "row 1"):
                evaluate([dict(row, **change)])

    def test_cli_contract_for_s25(self):
        smoke = subprocess.run([sys.executable, "-B", SCRIPT], capture_output=True, text=True, check=True)
        report = json.loads(smoke.stdout)
        self.assertEqual(report["source"], "synthetic")
        self.assertEqual(report["overall"]["p95_n"], 3)
        with tempfile.TemporaryDirectory() as work:
            path = Path(work) / "samples.json"
            row = dict(synthetic()[0], supported=False)
            fixture = json.dumps([row])
            path.write_text(fixture, encoding="utf-8")
            blocked = subprocess.run([sys.executable, "-B", SCRIPT, path], cwd=work,
                                     capture_output=True, text=True)
            self.assertEqual(path.read_text(encoding="utf-8"), fixture)
            self.assertEqual(list(Path(work).iterdir()), [path])
            self.assertEqual(blocked.returncode, 2)
            result = json.loads(blocked.stdout)
            self.assertEqual((result["source"], result["status"]), ("local", "BLOCKED"))
            path.write_text('[{"sample": "opaque-fixture", "sample": "duplicate-key"}]', encoding="utf-8")
            malformed = subprocess.run([sys.executable, "-B", SCRIPT, path],
                                       capture_output=True, text=True)
            self.assertEqual(malformed.returncode, 1)
            self.assertEqual(malformed.stdout, "")
            self.assertIn("duplicate JSON key", malformed.stderr)
            self.assertNotIn("opaque-fixture", malformed.stderr)
