import unittest
from scripts.check_sandbox import check


class SandboxEvidence(unittest.TestCase):
    def test_incomplete_or_wrong_pair(self):
        req=dict(key='op1',payer='01',receiver='02',amount_irr='10',due='2026-01-15')
        result=dict(req,outcome='VerifiedPair',references=['A','B'])
        record=dict(environment='sandbox',evidence_id='synthetic-schema-test',request=req,lookup=result,
                    snapshot=dict(customer='01',due=req['due'],asset='Cash',cash_irr=50))
        self.assertEqual(check({}),'BLOCKED')
        self.assertEqual(check(dict(record,environment='fake')),'BLOCKED')
        self.assertEqual(check(record),'CONSISTENT_REQUIRES_EXTERNAL_REVIEW')
        for change in (dict(outcome='Partial'),dict(amount_irr='11'),dict(references=['A','A']),dict(receiver='04')):
            self.assertFalse(check(dict(record,lookup=dict(result,**change))).startswith('CONSISTENT'))
