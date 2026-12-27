"""Summarize real synthetic-fixture trials; don't confuse tool choice with task success."""
import collections, json, statistics, sys
from pathlib import Path

rows = [json.loads(x) for x in Path(sys.argv[1]).read_text().splitlines() if x]
groups = collections.defaultdict(list)
for row in rows:
    groups[row['mode']].append(row)
print(f"Model: {rows[0]['model'] if rows else 'unknown'}, trials: {len(rows)}")
for mode, rs in groups.items():
    calls = [c for r in rs for c in r['modelCalls']]
    first = [r['modelCalls'][0] for r in rs if r['modelCalls']]
    def sum_tokens(key):
        values = [c[key] for c in calls if c[key] is not None]
        return sum(values) if len(values) == len(calls) else f"partial({len(values)}/{len(calls)})"
    def med(key):
        values = [c[key] for c in first if c[key] is not None]
        return round(statistics.median(values), 1) if values else None
    print(f"{mode:12} success={sum(r['success'] for r in rs)}/{len(rs)} exact_calls={sum(r['callsCorrect'] for r in rs)} final={sum(r['answerCorrect'] for r in rs)} calls={len(calls)} first_tools_med={med('tools')} first_schema_tokens_med={med('schemaTokens')} input_tokens={sum_tokens('inputTokens')} output_tokens={sum_tokens('outputTokens')} seconds={sum(r['seconds'] for r in rs):.1f} rejected={sum(len(r['rejected']) for r in rs)}")
    for r in rs:
        print(f"  {r['scenario']:12} {'PASS' if r['success'] else 'FAIL'} {r['seconds']:.1f}s {len(r['modelCalls'])} model calls | executed={[c['name'] for c in r['calls']]} | search={[s['query'] for s in r['searches']]} | error={r['error']}")
