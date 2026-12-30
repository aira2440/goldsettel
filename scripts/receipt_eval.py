"""Offline evaluation of de-identified S09 predictions and S10 dispositions."""
import argparse
import json
import math
from collections import defaultdict
from pathlib import Path


FIELDS = ("tracking", "amount", "unit")
CONFIDENCE_BINS = 10


def confidence_summary(pairs, bins=CONFIDENCE_BINS):
    """Equal-width reliability bins and expected calibration error (ECE).

    ``pairs`` is a sequence of ``(confidence, correct)`` with confidence in
    ``[0, 1]``.  Returns ``(ece, bin_rows)``; both are empty/``None`` when no
    confidence is available.  ECE is weighted by the per-bin denominator.
    """
    if not pairs:
        return None, []
    buckets = {}
    for confidence, is_correct in pairs:
        index = min(int(confidence * bins), bins - 1)
        bucket = buckets.setdefault(index, [0, 0.0, 0])
        bucket[0] += 1
        bucket[1] += confidence
        bucket[2] += 1 if is_correct else 0
    rows, error = [], 0.0
    for index in sorted(buckets):
        bucket_n, confidence_sum, correct_n = buckets[index]
        mean_confidence = confidence_sum / bucket_n
        accuracy = correct_n / bucket_n
        error += bucket_n * abs(accuracy - mean_confidence)
        rows.append(dict(bin=index, lower=index / bins, upper=(index + 1) / bins,
                         n=bucket_n, mean_confidence=mean_confidence,
                         accuracy=accuracy, gap=abs(accuracy - mean_confidence)))
    return error / len(pairs), rows


def summarize(rows):
    n = len(rows)
    def count(test):
        return sum(bool(test(r)) for r in rows)

    times = sorted(r['queue_ms'] + r['read_ms'] for r in rows)
    def matches(r, key):
        return r['truth'][key] == r['prediction'].get(key)
    def presented(r, key):
        return r['prediction'].get(key) not in (None, '')
    def correct(r):
        return r['supported'] and r['eligible'] and not r['duplicate'] and all(
            r['truth'][k] == r['prediction'].get(k) for k in FIELDS)

    auto = count(lambda r: r['decision'] == 'auto')
    false = count(lambda r: r['decision'] == 'auto' and not correct(r))
    referrals = count(lambda r: r['decision'] == 'review')
    exact = count(lambda r: r['truth']['tracking'] == r['prediction'].get('tracking'))
    missing = {key: count(lambda r: r['prediction'].get(key) in (None, '')) for key in FIELDS}
    staff_seconds = sum(r['staff_seconds'] for r in rows)
    cost_irr = sum(r['cost_irr'] for r in rows)
    if not all(math.isfinite(value) for value in (staff_seconds, cost_irr)):
        raise ValueError('Aggregate staff time or cost exceeds the numeric range')

    field_exact = {key: count(lambda r, key=key: matches(r, key)) for key in FIELDS}
    field_presented = {key: count(lambda r, key=key: presented(r, key)) for key in FIELDS}
    field_exact_rate = {key: field_exact[key] / n if n else None for key in FIELDS}
    field_precision = {key: field_exact[key] / field_presented[key]
                       if field_presented[key] else None for key in FIELDS}
    field_coverage = {key: field_presented[key] / n if n else None for key in FIELDS}
    receipt_fields_exact = count(lambda r: all(matches(r, key) for key in FIELDS))
    receipt_correct = count(correct)
    receipt_coverage = count(lambda r: all(presented(r, key) for key in FIELDS))
    manual_review = count(lambda r: r['decision'] != 'auto')
    confidence_rows = [r for r in rows if 'confidence' in r]
    field_ece, field_bins = {}, {}
    for key in FIELDS:
        field_ece[key], field_bins[key] = confidence_summary(
            [(r['confidence'][key], matches(r, key)) for r in confidence_rows])
    receipt_ece, receipt_bins = confidence_summary(
        [(min(r['confidence'][key] for key in FIELDS),
          all(matches(r, key) for key in FIELDS)) for r in confidence_rows])

    return dict(n=n, payments=len({r['payment'] for r in rows}), exact_tracking=exact,
                exact_rate=exact/n if n else None, missing_predictions=missing,
                amount_errors=count(lambda r:r['truth']['amount'] != r['prediction'].get('amount')),
                unit_errors=count(lambda r:r['truth']['unit'] != r['prediction'].get('unit')),
                auto=auto, false_accept=false, false_accept_rate=false/auto if auto else None,
                true_accept=auto-false, false_reject=count(lambda r:r['decision']!='auto' and correct(r)),
                true_reject=count(lambda r:r['decision']!='auto' and not correct(r)),
                false_duplicate=count(lambda r:r['decision']=='duplicate' and not r['duplicate']),
                referrals=referrals, referral_rate=referrals/n if n else None,
                p95_ms=times[math.ceil(.95*n)-1] if n else None, p95_n=len(times),
                staff_seconds=staff_seconds if n else None,
                cost_irr=cost_irr if n else None,
                field_exact=field_exact, field_exact_rate=field_exact_rate,
                field_non_abstained=field_presented,
                field_precision=field_precision, field_coverage=field_coverage,
                receipt_fields_exact=receipt_fields_exact,
                receipt_fields_exact_rate=receipt_fields_exact/n if n else None,
                receipt_correct=receipt_correct,
                receipt_correct_rate=receipt_correct/n if n else None,
                receipt_coverage=receipt_coverage,
                receipt_coverage_rate=receipt_coverage/n if n else None,
                manual_review=manual_review,
                manual_review_rate=manual_review/n if n else None,
                p50_ms=times[math.ceil(.5*n)-1] if n else None, p50_n=len(times),
                confidence_n=len(confidence_rows),
                field_ece=field_ece, field_confidence_bins=field_bins,
                receipt_ece=receipt_ece, receipt_confidence_bins=receipt_bins)


def evaluate(rows):
    if not isinstance(rows, list):
        raise ValueError('Expected a JSON array of samples')
    seen, groups, bfq_groups, samples = {}, defaultdict(list), defaultdict(list), set()
    counts = dict(tune=0, test=0, unsupported_auto=0)
    for i,r in enumerate(rows,1):
        try:
            if not isinstance(r, dict) or not all(
                    isinstance(r[k], str) and r[k] and r[k] == r[k].strip() for k in
                       ('sample','payment','bank','quality','form','channel','reviewer','checker')):
                raise ValueError
            if r['reviewer']==r['checker'] or r['sample'] in samples:
                raise ValueError
            samples.add(r['sample'])
            if r['split'] not in ('tune','test') or seen.setdefault(r['payment'],r['split']) != r['split']:
                raise ValueError
            if r['decision'] not in ('auto','review','duplicate','reject') or not all(
                    isinstance(r[k],bool) for k in ('supported','duplicate','eligible')):
                raise ValueError
            for key in ('queue_ms','read_ms','staff_seconds','cost_irr'):
                x=r[key]
                if type(x) not in (float,int) or not math.isfinite(x) or x<0:
                    raise ValueError
            if not math.isfinite(r['queue_ms'] + r['read_ms']):
                raise ValueError
            if not isinstance(r['prediction'], dict) or not isinstance(r['truth'], dict):
                raise ValueError
            if not all(isinstance(r['truth'][k], str) and r['truth'][k]
                       and r['truth'][k] == r['truth'][k].strip() for k in FIELDS):
                raise ValueError
            if 'confidence' in r:
                confidence = r['confidence']
                if not isinstance(confidence, dict) or set(confidence) != set(FIELDS):
                    raise ValueError
                for key in FIELDS:
                    x = confidence[key]
                    if type(x) not in (float, int) or not math.isfinite(x) or not 0 <= x <= 1:
                        raise ValueError
            counts[r['split']] += 1
            if r['decision'] == 'auto' and not r['supported']:
                counts['unsupported_auto'] += 1
            if r['split']=='test':
                groups[r['bank'],r['form'],r['quality'],r['channel']].append(r)
                bfq_groups[r['bank'],r['form'],r['quality']].append(r)
        except (ValueError,TypeError,KeyError,OverflowError):
            raise ValueError(f'Invalid row, duplicate sample or split leakage at row {i}') from None
    totals=summarize([r for group in groups.values() for r in group])
    blocked = counts['unsupported_auto'] or totals['false_accept']
    status = 'BLOCKED' if blocked else 'MEASURED' if totals['n'] else 'N/A'
    return dict(status=status, input=counts, overall=totals,
                strata=[dict(bank=k[0],form=k[1],quality=k[2],channel=k[3],**summarize(v))
                                       for k,v in sorted(groups.items())],
                bank_form_quality=[dict(bank=k[0],form=k[1],quality=k[2],**summarize(v))
                                   for k,v in sorted(bfq_groups.items())])


def synthetic():
    truth=dict(tracking='001234',amount='800000',unit='IRR')
    confidence=dict(tracking=0.9,amount=0.9,unit=0.9)
    base=dict(payment='p1',sample='s1',split='test',bank='synthetic',quality='clear',form='fixture',
              channel='telegram',reviewer='A',checker='B',truth=truth,prediction=truth,
              confidence=confidence,
              queue_ms=50,read_ms=130,staff_seconds=0,cost_irr=0,eligible=True,duplicate=False,
              supported=True,decision='auto')
    return [base,dict(base,sample='s2',payment='p2',quality='poor',decision='review',
                      prediction=dict(truth,tracking='001235'),confidence=dict(confidence,tracking=0.4),
                      staff_seconds=30,read_ms=340),
            dict(base,sample='s3',quality='photo',duplicate=True,decision='duplicate'),
            dict(base,sample='s4',payment='p3',split='tune')]


def unique_keys(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError('Input contains a duplicate JSON key')
        result[key] = value
    return result


if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('input',type=Path,nargs='?',help='local anonymized JSON array')
    path=parser.parse_args().input
    try:
        rows = json.loads(path.read_text(encoding='utf-8'), object_pairs_hook=unique_keys) if path else synthetic()
        result = evaluate(rows)
    except (OSError, UnicodeError, json.JSONDecodeError):
        parser.exit(1, 'Unable to read a UTF-8 JSON input array\n')
    except (ValueError, OverflowError) as error:
        parser.exit(1, f'{error}\n')
    print(json.dumps(dict(source='local' if path else 'synthetic', **result),
                     ensure_ascii=False, indent=2, allow_nan=False))
    if result['status']=='BLOCKED':
        raise SystemExit(2)
