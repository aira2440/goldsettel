"""Offline conformance check of redacted observations. Never calls a vendor."""
import json
import sys
from pathlib import Path


def check(record):
    if not record or record.get("environment") != "sandbox" or not record.get("evidence_id"):
        return "BLOCKED"
    try:
        snapshot, request, lookup = (record[k] for k in ("snapshot", "request", "lookup"))
        if any(not isinstance(request[k],str) or not request[k].strip()
               for k in ("key","payer","receiver","amount_irr","due")):
            return "INVALID"
        if not request["amount_irr"].isascii() or not request["amount_irr"].isdigit() or int(request["amount_irr"]) <= 0:
            return "INVALID"
        if (request["payer"] == request["receiver"] or snapshot["customer"] != request["payer"] or
            snapshot["asset"] != "Cash" or snapshot["due"] != request["due"] or
            type(snapshot["cash_irr"]) is not int):
            return "MISMATCH"
        if lookup["outcome"] != "VerifiedPair":
            return "BLOCKED"
        if any(request[k]!=lookup[k] for k in ("key","payer","receiver","amount_irr")):
            return "MISMATCH"
        refs=lookup["references"]
        if not isinstance(refs,list) or len(refs)!=2 or not all(isinstance(x,str) and x.strip() for x in refs) or refs[0]==refs[1]:
            return "INVALID"
        return "CONSISTENT_REQUIRES_EXTERNAL_REVIEW"
    except (ValueError,TypeError,KeyError):
        return "INVALID"


if __name__=="__main__":
    result=check(json.loads(Path(sys.argv[1]).read_text(encoding="utf-8")) if len(sys.argv)>1 else {})
    print(json.dumps({"kimia":result,"live_calls":0,"whatsapp":"BLOCKED","app_identity":"BLOCKED"}))
    sys.exit(0 if result.startswith("CONSISTENT") else 2)
