"""Offline evaluation of de-identified S09 predictions and S10 dispositions."""
import argparse
import json
import math
from collections import defaultdict
from pathlib import Path


FIELDS = ("tracking", "amount", "unit")


def summarize(rows):
    n = len(rows)
    def count(test):
        return sum(bool(test(r)) for r in rows)

    times = sorted(r['queue_ms'] + r['read_ms'] for r in rows)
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
                cost_irr=cost_irr if n else None)


def evaluate(rows):
    if not isinstance(rows, list):
        raise ValueError('Expected a JSON array of samples')
    seen, groups, samples = {}, defaultdict(list), set()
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
            counts[r['split']] += 1
            if r['decision'] == 'auto' and not r['supported']:
                counts['unsupported_auto'] += 1
            if r['split']=='test':
                groups[r['bank'],r['form'],r['quality'],r['channel']].append(r)
        except (ValueError,TypeError,KeyError,OverflowError):
            raise ValueError(f'Invalid row, duplicate sample or split leakage at row {i}') from None
    totals=summarize([r for group in groups.values() for r in group])
    blocked = counts['unsupported_auto'] or totals['false_accept']
    status = 'BLOCKED' if blocked else 'MEASURED' if totals['n'] else 'N/A'
    return dict(status=status, input=counts, overall=totals,
                strata=[dict(bank=k[0],form=k[1],quality=k[2],channel=k[3],**summarize(v))
                                       for k,v in sorted(groups.items())])


def synthetic():
    truth=dict(tracking='001234',amount='800000',unit='IRR')
    base=dict(payment='p1',sample='s1',split='test',bank='synthetic',quality='clear',form='fixture',
              channel='telegram',reviewer='A',checker='B',truth=truth,prediction=truth,
              queue_ms=50,read_ms=130,staff_seconds=0,cost_irr=0,eligible=True,duplicate=False,
              supported=True,decision='auto')
    return [base,dict(base,sample='s2',payment='p2',quality='poor',decision='review',
                      prediction=dict(truth,tracking='001235'),staff_seconds=30,read_ms=340),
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
