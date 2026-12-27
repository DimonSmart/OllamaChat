"""Summarize independent retrieval queries; no LLM output is used."""
import json
import sys
from collections import defaultdict

groups = defaultdict(list)
for line in open(sys.argv[1], encoding="utf-8"):
    row = json.loads(line)
    for strategy in ("vector", "hybrid", "lexical"):
        names = row[strategy]
        rank = names.index(row["expected"]) + 1 if row["expected"] in names else 0
        for language in ("all", row["language"]):
            groups[row["representation"], strategy, language].append(rank)

print("representation strategy language N top1 top3 top6 MRR@12")
for key, ranks in sorted(groups.items()):
    print(*key, len(ranks), *(sum(0 < r <= k for r in ranks) for k in (1, 3, 6)),
          f"{sum(1/r for r in ranks if 0 < r <= 12) / len(ranks):.3f}")
