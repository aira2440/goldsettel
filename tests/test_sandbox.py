import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

from scripts.check_sandbox import check


# S23 example of the normalized S03 contract. All values are synthetic.
def pair_fixture():
    request = dict(key="sample-operation", payer="001", receiver="002",
                   amount_irr="10", due="2026-01-15")
    lookup = dict(request, outcome="VerifiedPair", references=["sample-A", "sample-B"], version=2)
    return dict(
        environment="sandbox", evidence_id="synthetic-schema-test",
        request=request, lookup=lookup,
        snapshot=dict(customer="001", due=request["due"], asset="Cash",
                      cash_irr=50, as_of="2026-01-15T12:00:00+03:30", version=1),
        reference_lookups=[
            dict(request, outcome="VerifiedPair", reference=ref)
            for ref in lookup["references"]
        ],
    )


class SandboxEvidence(unittest.TestCase):
    def test_absence_and_fake_are_blocked(self):
        record = pair_fixture()
        for candidate in ({}, dict(record, environment="fake"), dict(record, evidence_id="  "),
                          dict(record, reference_lookups=None)):
            self.assertEqual(check(candidate), "BLOCKED")

    def test_consistent_shape_still_requires_external_review(self):
        self.assertEqual(check(pair_fixture()), "CONSISTENT_REQUIRES_EXTERNAL_REVIEW")

    def test_incomplete_or_wrong_pair(self):
        for change, expected in (
            (dict(outcome="Partial"), "BLOCKED"),
            (dict(outcome="Unknown"), "BLOCKED"),
            (dict(outcome="NotFound"), "BLOCKED"),
            (dict(outcome="Conflict"), "BLOCKED"),
            (dict(amount_irr="11"), "MISMATCH"),
            (dict(references=["sample-A", "sample-A"]), "INVALID"),
            (dict(receiver="004"), "MISMATCH"),
        ):
            with self.subTest(change=change):
                record = pair_fixture()
                record["lookup"].update(change)
                self.assertEqual(check(record), expected)

    def test_independent_reference_lookups_must_match(self):
        for change, expected in (
            (dict(reference="sample-A"), "MISMATCH"),
            (dict(payer="1"), "MISMATCH"),
            (dict(outcome="Partial"), "BLOCKED"),
        ):
            record = pair_fixture()
            record["reference_lookups"][1].update(change)
            self.assertEqual(check(record), expected)

    def test_snapshot_matches_customer_due_asset_and_has_provenance(self):
        for change, expected in (
            (dict(customer="1"), "MISMATCH"),
            (dict(due="2026-01-16"), "MISMATCH"),
            (dict(asset="Gold"), "MISMATCH"),
            (dict(cash_irr=None), "BLOCKED"),
            (dict(cash_irr=True), "INVALID"),
            (dict(cash_irr=0), "CONSISTENT_REQUIRES_EXTERNAL_REVIEW"),
            (dict(as_of="2026-01-15T12:00:00"), "INVALID"),
            (dict(version="1"), "INVALID"),
        ):
            record = pair_fixture()
            record["snapshot"].update(change)
            self.assertEqual(check(record), expected)

    def test_malformed_record_is_invalid(self):
        self.assertEqual(check([]), "INVALID")
        record = pair_fixture()
        record["request"]["amount_irr"] = str(1 << 63)
        self.assertEqual(check(record), "INVALID")
        record["request"] = []
        self.assertEqual(check(record), "INVALID")

    def test_cli_is_opt_in_and_does_not_echo_input(self):
        script = Path(__file__).resolve().parents[1] / "scripts" / "check_sandbox.py"
        with tempfile.TemporaryDirectory() as work:
            path = Path(work) / "redacted.json"
            cases = [
                ([], None, "BLOCKED", 2),
                ([path], None, "BLOCKED", 2),
                ([path], "private-test-value", "INVALID", 2),
                ([path], json.dumps(pair_fixture()), "CONSISTENT_REQUIRES_EXTERNAL_REVIEW", 0),
            ]
            for args, content, status, code in cases:
                if content is not None:
                    path.write_text(content, encoding="utf-8")
                result = subprocess.run([sys.executable, script, *args], cwd=work,
                                        capture_output=True, text=True)
                self.assertEqual(result.returncode, code)
                self.assertEqual(json.loads(result.stdout), dict(
                    kimia=status, live_calls=0, whatsapp="BLOCKED", app_identity="BLOCKED"))
                self.assertEqual(result.stderr, "")
