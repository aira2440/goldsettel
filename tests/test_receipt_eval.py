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


class ReceiptEvaluationV2(unittest.TestCase):
    def test_field_accuracy_precision_and_coverage(self):
        base = synthetic()[0]
        rows = [base,
                dict(base, sample="s2", payment="p2", decision="review",
                     prediction={"tracking": "001234", "amount": "80000"}),
                dict(base, sample="s3", payment="p3", decision="review",
                     prediction={"tracking": "001235", "amount": "800000", "unit": "IRR"})]
        result = evaluate(rows)["overall"]
        self.assertEqual(result["field_exact"], dict(tracking=2, amount=2, unit=2))
        self.assertEqual(result["field_non_abstained"], dict(tracking=3, amount=3, unit=2))
        for key in ("tracking", "amount"):
            self.assertAlmostEqual(result["field_exact_rate"][key], 2 / 3)
            self.assertAlmostEqual(result["field_precision"][key], 2 / 3)
            self.assertAlmostEqual(result["field_coverage"][key], 1.0)
        self.assertAlmostEqual(result["field_exact_rate"]["unit"], 2 / 3)
        self.assertEqual(result["field_precision"]["unit"], 1.0)
        self.assertAlmostEqual(result["field_coverage"]["unit"], 2 / 3)
        self.assertEqual(result["receipt_fields_exact"], 1)
        self.assertAlmostEqual(result["receipt_fields_exact_rate"], 1 / 3)
        self.assertEqual(result["receipt_correct"], 1)
        self.assertAlmostEqual(result["receipt_correct_rate"], 1 / 3)
        self.assertEqual(result["receipt_coverage"], 2)
        self.assertAlmostEqual(result["receipt_coverage_rate"], 2 / 3)

    def test_abstention_denominator_is_recorded(self):
        row = synthetic()[0]
        result = evaluate([dict(row, prediction={"tracking": "001234"}, decision="review")])["overall"]
        self.assertEqual(result["field_non_abstained"], dict(tracking=1, amount=0, unit=0))
        self.assertEqual(result["field_precision"], dict(tracking=1.0, amount=None, unit=None))
        self.assertEqual(result["field_coverage"], dict(tracking=1.0, amount=0.0, unit=0.0))
        self.assertEqual((result["receipt_coverage"], result["receipt_coverage_rate"]), (0, 0.0))

    def test_v2_denominators_on_empty_and_held_out_only(self):
        for rows in ([], synthetic()[-1:]):
            with self.subTest(rows=len(rows)):
                report = evaluate(rows)
                overall = report["overall"]
                self.assertEqual(report["bank_form_quality"], [])
                for key in ("manual_review_rate", "receipt_fields_exact_rate",
                            "receipt_correct_rate", "receipt_coverage_rate",
                            "p50_ms", "receipt_ece"):
                    self.assertIsNone(overall[key])
                self.assertEqual((overall["p50_n"], overall["confidence_n"]), (0, 0))
                for key in ("tracking", "amount", "unit"):
                    self.assertIsNone(overall["field_exact_rate"][key])
                    self.assertIsNone(overall["field_precision"][key])
                    self.assertIsNone(overall["field_coverage"][key])
                    self.assertIsNone(overall["field_ece"][key])
                    self.assertEqual(overall["field_confidence_bins"][key], [])
                self.assertEqual(overall["receipt_confidence_bins"], [])

    def test_manual_review_rate_and_p50_denominators(self):
        overall = evaluate(synthetic())["overall"]
        self.assertEqual((overall["n"], overall["referrals"], overall["manual_review"]), (3, 1, 2))
        self.assertAlmostEqual(overall["referral_rate"], 1 / 3)
        self.assertAlmostEqual(overall["manual_review_rate"], 2 / 3)
        self.assertEqual((overall["p50_ms"], overall["p50_n"]), (180, 3))
        self.assertEqual((overall["p95_ms"], overall["p95_n"]), (390, 3))

    def test_confidence_bins_and_ece(self):
        base = synthetic()[0]
        rows = [base,
                dict(base, sample="s2", payment="p2", decision="review",
                     prediction=dict(base["truth"], tracking="001235"),
                     confidence=dict(tracking=0.4, amount=0.9, unit=0.9)),
                dict(base, sample="s3", payment="p3")]
        overall = evaluate(rows)["overall"]
        self.assertEqual(overall["confidence_n"], 3)
        self.assertAlmostEqual(overall["field_ece"]["tracking"], 0.2)
        self.assertAlmostEqual(overall["field_ece"]["amount"], 0.1)
        self.assertAlmostEqual(overall["field_ece"]["unit"], 0.1)
        self.assertAlmostEqual(overall["receipt_ece"], 0.2)
        tracking_bins = overall["field_confidence_bins"]["tracking"]
        self.assertEqual([b["bin"] for b in tracking_bins], [4, 9])
        self.assertEqual((tracking_bins[0]["n"], tracking_bins[0]["lower"],
                          tracking_bins[0]["upper"], tracking_bins[0]["accuracy"]),
                         (1, 0.4, 0.5, 0.0))
        self.assertAlmostEqual(tracking_bins[0]["mean_confidence"], 0.4)
        self.assertAlmostEqual(tracking_bins[0]["gap"], 0.4)
        self.assertEqual((tracking_bins[1]["n"], tracking_bins[1]["accuracy"]), (2, 1.0))
        self.assertAlmostEqual(tracking_bins[1]["mean_confidence"], 0.9)
        receipt_bins = overall["receipt_confidence_bins"]
        self.assertEqual([(b["bin"], b["n"]) for b in receipt_bins], [(4, 1), (9, 2)])
        self.assertAlmostEqual(receipt_bins[0]["mean_confidence"], 0.4)
        self.assertAlmostEqual(receipt_bins[0]["accuracy"], 0.0)
        self.assertAlmostEqual(receipt_bins[1]["mean_confidence"], 0.9)
        self.assertAlmostEqual(receipt_bins[1]["accuracy"], 1.0)

    def test_confidence_boundaries_and_missing_confidence_denominator(self):
        base = synthetic()[0]
        present = dict(base, confidence=dict(tracking=1.0, amount=0.0, unit=1.0))
        absent = {k: v for k, v in dict(base, sample="s2", payment="p2").items()
                  if k != "confidence"}
        absent = dict(absent, prediction=dict(absent["truth"], unit="USD"))
        overall = evaluate([present, absent])["overall"]
        self.assertEqual(overall["confidence_n"], 1)
        self.assertAlmostEqual(overall["field_ece"]["tracking"], 0.0)
        self.assertAlmostEqual(overall["field_ece"]["amount"], 1.0)
        self.assertAlmostEqual(overall["field_ece"]["unit"], 0.0)
        self.assertAlmostEqual(overall["receipt_ece"], 1.0)
        tracking_bin = overall["field_confidence_bins"]["tracking"][0]
        self.assertEqual((tracking_bin["bin"], tracking_bin["lower"], tracking_bin["upper"],
                          tracking_bin["n"], tracking_bin["accuracy"]), (9, 0.9, 1.0, 1, 1.0))
        amount_bin = overall["field_confidence_bins"]["amount"][0]
        self.assertEqual((amount_bin["bin"], amount_bin["lower"], amount_bin["upper"],
                          amount_bin["n"], amount_bin["accuracy"]), (0, 0.0, 0.1, 1, 1.0))
        self.assertAlmostEqual(amount_bin["gap"], 1.0)
        self.assertEqual(overall["field_exact_rate"]["unit"], 0.5)

    def test_confidence_validation(self):
        base = synthetic()[0]
        bad = [dict(base, confidence=None),
               dict(base, confidence=0.9),
               dict(base, confidence={"tracking": 0.9, "amount": 0.9}),
               dict(base, confidence={"tracking": 0.9, "amount": 0.9, "unit": 0.9, "extra": 0.1}),
               dict(base, confidence={"tracking": 0.9, "amount": True, "unit": 0.9}),
               dict(base, confidence={"tracking": 0.9, "amount": float("nan"), "unit": 0.9}),
               dict(base, confidence={"tracking": 0.9, "amount": -0.1, "unit": 0.9}),
               dict(base, confidence={"tracking": 0.9, "amount": 1.01, "unit": 0.9}),
               dict(base, confidence={"tracking": 0.9, "amount": "0.9", "unit": 0.9})]
        for change in bad:
            with self.subTest(confidence=change["confidence"]), \
                    self.assertRaisesRegex(ValueError, "row 1"):
                evaluate([change])

    def test_blocked_rule_unchanged_with_confidence(self):
        base = synthetic()[0]
        blocked = evaluate([dict(base, supported=False),
                            dict(base, sample="s2", payment="p2", decision="review",
                                 confidence=dict(tracking=0.4, amount=0.4, unit=0.4))])
        self.assertEqual(blocked["status"], "BLOCKED")
        self.assertEqual(blocked["input"], dict(tune=0, test=2, unsupported_auto=1))
        measured = evaluate([dict(base, decision="review",
                                  confidence=dict(tracking=0.4, amount=0.4, unit=0.4))])
        self.assertEqual(measured["status"], "MEASURED")
        self.assertEqual(measured["overall"]["false_accept"], 0)
        self.assertEqual(measured["overall"]["referrals"], 1)

    def test_duplication_group_leakage_still_rejected(self):
        base = synthetic()[0]
        leaked = dict(base, sample="s2", split="tune",
                      confidence=dict(tracking=0.5, amount=0.5, unit=0.5))
        with self.assertRaisesRegex(ValueError, "row 2"):
            evaluate([base, leaked])

    def test_bank_form_quality_rollup_and_per_stratum_metrics(self):
        base = synthetic()[0]
        rows = [base,
                dict(base, sample="s2", payment="p2", channel="panel"),
                dict(base, sample="s3", payment="p3", quality="poor", decision="review",
                     prediction=dict(base["truth"], amount="1"))]
        report = evaluate(rows)
        self.assertEqual(len(report["strata"]), 3)
        self.assertEqual(len(report["bank_form_quality"]), 2)
        rollup = {item["quality"]: item for item in report["bank_form_quality"]}
        self.assertEqual(set(rollup), {"clear", "poor"})
        self.assertEqual((rollup["clear"]["n"], rollup["clear"]["field_exact"]["amount"]), (2, 2))
        self.assertEqual(rollup["clear"]["field_precision"]["tracking"], 1.0)
        self.assertEqual(rollup["clear"]["p50_n"], 2)
        self.assertEqual(rollup["poor"]["n"], 1)
        self.assertEqual(rollup["poor"]["field_exact"]["amount"], 0)
        self.assertAlmostEqual(rollup["poor"]["field_exact_rate"]["amount"], 0.0)
        self.assertEqual(rollup["poor"]["manual_review"], 1)

    def test_cli_synthetic_smoke_reports_v2_metrics(self):
        smoke = subprocess.run([sys.executable, "-B", SCRIPT],
                               capture_output=True, text=True, check=True)
        report = json.loads(smoke.stdout)
        self.assertEqual((report["source"], report["status"]), ("synthetic", "MEASURED"))
        self.assertEqual(report["input"], {"tune": 1, "test": 3, "unsupported_auto": 0})
        self.assertIn("bank_form_quality", report)
        self.assertEqual({item["quality"] for item in report["bank_form_quality"]},
                         {"clear", "poor", "photo"})
        overall = report["overall"]
        self.assertEqual((overall["p50_ms"], overall["receipt_correct"], overall["manual_review"]),
                         (180, 1, 2))
        self.assertEqual(overall["confidence_n"], 3)
        self.assertAlmostEqual(overall["field_ece"]["tracking"], 0.2)
        self.assertAlmostEqual(overall["receipt_ece"], 0.2)
        self.assertEqual(overall["field_exact"], dict(tracking=2, amount=3, unit=3))
