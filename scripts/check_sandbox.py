"""Offline conformance check of redacted observations. Never calls a vendor."""
import json
import sys
from datetime import date, datetime
from pathlib import Path


PAIR_FIELDS = ("key", "payer", "receiver", "amount_irr")
INT64_MAX = (1 << 63) - 1


def text(value):
    return isinstance(value, str) and bool(value.strip())


def check(record):
    if not isinstance(record, dict):
        return "INVALID"
    if record.get("environment") != "sandbox" or not text(record.get("evidence_id")):
        return "BLOCKED"

    try:
        snapshot, request, lookup = (record[k] for k in ("snapshot", "request", "lookup"))
        if any(not isinstance(obj, dict) for obj in (snapshot, request, lookup)):
            return "INVALID"
        if not all(text(request[k]) for k in (*PAIR_FIELDS, "due")):
            return "INVALID"
        if date.fromisoformat(request["due"]).isoformat() != request["due"]:
            return "INVALID"
        amount = request["amount_irr"]
        if (len(amount) > 19 or not amount.isascii() or not amount.isdigit()
                or not 0 < int(amount) <= INT64_MAX):
            return "INVALID"
        if (request["payer"] == request["receiver"] or snapshot["customer"] != request["payer"]
                or snapshot["asset"] != "Cash" or snapshot["due"] != request["due"]):
            return "MISMATCH"
        balance = snapshot["cash_irr"]
        if balance is None:
            return "BLOCKED"
        if type(balance) is not int or not -(1 << 63) <= balance <= INT64_MAX:
            return "INVALID"
        if datetime.fromisoformat(snapshot["as_of"]).utcoffset() is None:
            return "INVALID"
        if lookup["outcome"] != "VerifiedPair":
            return "BLOCKED"
        if any(type(obj["version"]) is not int or not 0 <= obj["version"] <= INT64_MAX
               for obj in (snapshot, lookup)):
            return "INVALID"
        if any(request[k] != lookup[k] for k in PAIR_FIELDS):
            return "MISMATCH"
        refs = lookup["references"]
        if (not isinstance(refs, list) or len(refs) != 2 or not all(text(ref) for ref in refs)
                or refs[0] == refs[1]):
            return "INVALID"
        documents = record.get("reference_lookups")
        if documents is None:
            return "BLOCKED"
        if (not isinstance(documents, list) or len(documents) != 2
                or not all(isinstance(doc, dict) and text(doc.get("reference")) for doc in documents)):
            return "INVALID"
        if set(doc["reference"] for doc in documents) != set(refs):
            return "MISMATCH"
        for doc in documents:
            if doc["outcome"] != "VerifiedPair":
                return "BLOCKED"
            if any(doc[k] != lookup[k] for k in PAIR_FIELDS):
                return "MISMATCH"
        return "CONSISTENT_REQUIRES_EXTERNAL_REVIEW"
    except (ValueError, TypeError, KeyError):
        return "INVALID"


def main(args):
    result = "BLOCKED"
    if len(args) == 1:
        try:
            result = check(json.loads(Path(args[0]).read_text(encoding="utf-8")))
        except FileNotFoundError:
            result = "BLOCKED"
        except (OSError, ValueError, RecursionError):
            result = "INVALID"
    elif args:
        result = "INVALID"
    print(json.dumps({"kimia": result, "live_calls": 0, "whatsapp": "BLOCKED",
                      "app_identity": "BLOCKED"}))
    return 0 if result == "CONSISTENT_REQUIRES_EXTERNAL_REVIEW" else 2


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
