import unittest
from scripts.receipt_eval import synthetic, evaluate

class ReceiptEvaluation(unittest.TestCase):
    def test_denominators(self):
        r=evaluate(synthetic())
        self.assertEqual(len(r['strata']),3)
        self.assertEqual(r['overall']['n'],3)
        self.assertEqual(r['overall']['payments'],2)
        self.assertEqual(r['overall']['exact_tracking'],2)
        self.assertEqual(r['overall']['p95_ms'],390)
        self.assertEqual(evaluate([])['status'],'N/A')
        self.assertIsNone(evaluate([])['overall']['exact_rate'])

    def test_leakage(self):
        rows=synthetic()
        rows[2]['split']='tune'
        with self.assertRaises(ValueError):
            evaluate(rows)

    def test_critical(self):
        row=synthetic()[0]
        for update in [dict(supported=False),dict(prediction=dict(row['truth'],tracking='001235')),
                       dict(prediction=dict(row['truth'],tracking=1234)),dict(duplicate=True)]:
            self.assertEqual(evaluate([dict(row,**update)])['status'],'BLOCKED')
