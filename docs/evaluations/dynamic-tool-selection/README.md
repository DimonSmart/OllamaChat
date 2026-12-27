# Real MCP catalog retrieval check

The input contains the 141 standalone tools returned by FigVam Hosted's public `list_commands` discovery on 2026-12-27 (some descriptions are compact summaries), plus 158 unique public tool definitions from GitHub's official MIT-licensed [github-mcp-server tool snapshots](https://github.com/github/github-mcp-server/tree/abadc771cdadacb4de16dc59dd8faf748ee82ab6/pkg/github/__toolsnaps__) (duplicate alternate tool variants and output-only snapshots excluded). The GitHub project license is linked [here](https://github.com/github/github-mcp-server/blob/abadc771cdadacb4de16dc59dd8faf748ee82ab6/LICENSE). No documents, repository contents, accounts, credentials or invocation arguments were collected. The tools are never invoked by this retrieval test. The test runs the production selector on real E5 embeddings, measuring top-1/top-6 on 24 English and Russian paraphrases. Exact names are used only as scoring labels, not inserted into the embedding text. See the prior [experimental PR #300](https://github.com/DimonSmart/OllamaChat/pull/300) for the actual small-model inference evidence and controlled representation experiment.

## Actual catalog results

| Embedded model | top 1 | top 6 | English top 6 | Russian top 6 |
|---|---:|---:|---:|---:|
| Multilingual E5-small | 10/24 | 14/24 | 11/12 | 3/12 |
| BGE-M3 | 10/24 | 17/24 | 12/12 | 5/12 |

E5's initial native test ran in six seconds; BGE reported 11.39 seconds for model setup/probe and 45.09 seconds for catalog indexing and selection. These are observed CPU runner timings, not universal benchmarks. Both models vectorize only purpose descriptions. All 299 descriptions are nonempty and English. The English paired paraphrases recover most misses in Russian; a model can request additional typed tools with a concise English query when the initially visible tool set does not fit, without a separate translation stage. Preserve E5 as the fast default and BGE as an optional embedded model. Full traces: [catalog comparison](catalog-comparison.json), [E5 run](https://github.com/DimonSmart/OllamaChat/actions/runs/52093253832), [BGE run](https://github.com/DimonSmart/OllamaChat/actions/runs/52093578621). E5 failed the predeclared 60% retrieval gate. These are retrieval-only checks, not external MCP invocation scores.
