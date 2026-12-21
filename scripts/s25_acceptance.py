"""Summarize fresh GoldSettle functional regression TRX into an S25 evidence report."""

import argparse
from datetime import datetime, timezone
from hashlib import sha256
import json
from pathlib import Path
import platform
import uuid
import xml.etree.ElementTree as ET


# Match exact test method names and require all expected theory rows.
# The matrix records which assertions establish each acceptance claim.
CASES = {
    "AC01": {"S20RoutesShareClaimsPaymentAndSummary": 4, "S17ExactAppAndTelegramCopiesShareOneDurableClaim": 2},
    "AC02": {"S14PageThreeAtomicallyPersistsThreeBilateralHoldsAndReplaysAfterRestart": 1},
    "AC03": {"S14PostgresRaceForSamePayerAllowsExactlyOneLastShare": 1},
    "AC04": {"S18PageThreeOutstandingAndPageTwelveTurnover": 1},
    "AC05": {"S12RequestsSeparateDayIdentityApprovalAndIdempotentIncrease": 1,
             "S18AppTelegramDuplicateAndLaterBankSuccessCountOnePair": 2},
    "AC06": {"S17IncompleteIdentifiersAndIneligibleStatusNeverClaim": 6,
             "S17LegacyReviewEndpointUsesTheSameMatchGuard": 1, "S19TwoGroupDemo": 5},
    "AC07": {"S16V6UpgradeCloseSnapshotsNoticesAndBoundarySurviveRestartAndRecovery": 1,
             "S16SeparatesBankSentIngestedAndActualClose": 8, "S17FixOnTimeReceiptAfterClosureMustRemainEligible": 1},
    "AC08": {"S12VersionChangesFreezeQueuedOrdersAndTrackPreviousRecipients": 1,
             "S15DestinationChangePreservesOriginalRecipientAndBlocksOldQueuedInstruction": 1},
    "AC09": {"S18CrashRecoversOnlyMissingExternalReferences": 3},
    "AC10": {"S06BindingConcurrencyExpiryRenameAndExplicitDestination": 1,
             "S06PrivateBindingRejectsGroupCommandAndRequiresFreshSecondFactor": 1, "S19TwoGroupDemo": 5},
    "AC11": {"S19TwoGroupDemo": 5},
    "AC12": {"S13EmergencyStopSurvivesRestartAndResumeRerunsTimeDuplicateAndBalance": 1,
             "S18PartialRecoveryRevalidatesStopBalanceAndEvidence": 3,
             "S24EncryptedColdBackupRestoresPendingBoundaryPartialPairAndUnknownSend": 1},
    "AC13": {"S08UnprefixedProposalContractAndNoSideEffects": 1},
    "AC14": {"S17ManualNameAndConflictingAccountOwnerRerunAllChecks": 1,
             "S17FixRuntimeActualApplicationDiAndReviewApi": 1},
    "AC15": {"S16AV7UpgradePersistsNextDayWorkflowAndAllowsOneConcurrentDecision": 1,
             "S16AEndpointsRequireApprovalAndRejectStaleDispositionAfterEvidenceChanges": 1},
    "AC16": {"S18AppTelegramDuplicateAndLaterBankSuccessCountOnePair": 2},
    "AC17": {"S18AppTelegramDuplicateAndLaterBankSuccessCountOnePair": 2,
             "S17LaterBankSuccessAndExhaustedShareStillReturnOriginalPaymentId": 1},
    "AC18": {"S18BReportLifecycle": 5, "S18V11UpgradeAtomicCorrectionAndRollbackPreserveNetAndHistory": 1,
             "S18BPrivateApprovalBindsOperatorAndExactReport": 1},
    "AC19": {"SplitOnlyApprovedOrdinarySupportsOneMockPairAndExactReplay": 1,
             "S18OnlyApprovedOrdinaryPostsAndSplitReportStartsCorrection": 1},
    "AC20": {"S18LargeAmountNeedsNoGeneralCeilingAndStopRetainsClaim": 1},
    "AC21": {"S13LargeAmountAndNullableCreditUseFreshIndependentSnapshot": 1,
             "S22DashboardCountsCashOnceSeparatesDelaysAndScopesDrillDown": 1},
    "AC22": {"S19TwoGroupDemo": 5, "S20RoutesShareClaimsPaymentAndSummary": 4},
    "AC23": {"S18CrashRecoversOnlyMissingExternalReferences": 3,
             "S18FailedLocalCommitRecoversVerifiedExternalPairWithoutNewWriteEvenWhileStopped": 1},
    "AC24": {"S17OnlyApprovedCompleteSubstituteOnThisSlipAndRevisionIsAccepted": 1,
             "S17SubstituteDoesNotRequireOtherMappingsForThatBank": 1},
    "AC25": {"SplitTimingPrecedesApprovalAndBothPortionsAreFlagged": 2,
             "S18OnlyApprovedOrdinaryPostsAndSplitReportStartsCorrection": 1},
}


def read_results(path):
    data = path.read_bytes()
    root = ET.fromstring(data)
    namespace = {"t": root.tag.partition("}")[0].removeprefix("{")}
    methods = {
        row.attrib["id"]: row.find("t:TestMethod", namespace).attrib["name"]
        for row in root.findall("t:TestDefinitions/t:UnitTest", namespace)
    }
    rows = {}
    seen = set()
    for item in root.findall("t:Results/t:UnitTestResult", namespace):
        method = methods[item.attrib["testId"]]
        name = item.attrib["testName"]
        identity = (method, name)
        if identity in seen:
            raise ValueError(f"duplicate result for {method}")
        seen.add(identity)
        stdout = item.findtext("t:Output/t:StdOut", "", namespace)
        checkpoints = [
            json.loads(line.removeprefix("S25_EVIDENCE "))
            for line in stdout.splitlines() if line.startswith("S25_EVIDENCE ")
        ]
        rows.setdefault(method, []).append({
            "name": name,
            "outcome": item.attrib["outcome"],
            "elapsed": item.get("duration"),
            "failure_kind": "test_failed" if item.attrib["outcome"] == "Failed" else None,
            "checkpoints": checkpoints,
        })
    return rows, sha256(data).hexdigest()


def summarize_cases(rows):
    for case, methods in CASES.items():
        results = [row for method in methods for row in rows.get(method, [])]
        missing = [method for method, count in methods.items() if len(rows.get(method, [])) != count]
        failed = any(row["outcome"] == "Failed" for row in results)
        verified = not missing and all(row["outcome"] == "Passed" for row in results)
        status = "failed" if failed else "passed" if verified else "unverified"
        yield case, {
            "status": status, "missing_or_unexpected_row_counts": missing, "assertion_results": results,
        }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("trx", type=Path, help="fresh TRX from the isolated functional regression run")
    parser.add_argument("report", type=Path, help="new report file outside the repository")
    parser.add_argument("--environment", required=True, help="non-sensitive runtime/version description")
    parser.add_argument("--recheck", action="append", default=[], type=Path,
                        help="additional TRX of passing regression rows rerun after an assertion-only edit")
    args = parser.parse_args()
    rows, digest = read_results(args.trx)
    recorded = {row["name"]: row for tests in rows.values() for row in tests}
    recheck_digests = []
    for path in args.recheck:
        rerun, rerun_digest = read_results(path)
        recheck_digests.append(rerun_digest)
        for method, tests in rerun.items():
            for row in tests:
                original = recorded.get(row["name"])
                if original is None or original["outcome"] != "Passed" or row["outcome"] != "Passed":
                    raise ValueError(f"{method} must pass in both the regression and its recheck")
                original.update(row)
    cases = dict(summarize_cases(rows))
    acceptance_results = {}
    for case in cases.values():
        case_rows = sorted(case["assertion_results"], key=lambda row: row["name"])
        acceptance_results.update((row["name"], row) for row in case_rows)
        case["assertion_results"] = [row["name"] for row in case_rows]
    results = list(recorded.values())
    counts = {outcome: sum(row["outcome"] == outcome for row in results)
              for outcome in ("Passed", "Failed", "NotExecuted")}
    report = {
        "run_id": str(uuid.uuid4()),
        "reported_at_utc": datetime.now(timezone.utc).isoformat(),
        "environment": args.environment,
        "report_platform": platform.system(),
        "mode": "synthetic_mock_kimia",
        "trx_sha256": digest,
        "recheck_trx_sha256": recheck_digests,
        "regression_outcomes": counts,
        "cases": cases,
        "assertion_results": list(acceptance_results.values()),
        "load_and_performance": "deferred_unverified",
        "external_kimia_p01": "deferred_unverified",
        "production_approval": "outside_s25",
    }
    with args.report.open("x", encoding="utf-8") as file:
        json.dump(report, file, ensure_ascii=False, indent=2)
        file.write("\n")
    for case, evidence in cases.items():
        print(case, evidence["status"])
    return int(any(case["status"] != "passed" for case in cases.values()) or counts["Passed"] != len(results))


if __name__ == "__main__":
    raise SystemExit(main())
