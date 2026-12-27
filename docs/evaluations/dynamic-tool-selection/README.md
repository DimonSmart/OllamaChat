# Real MCP catalog retrieval check

The input contains the 141 standalone tools returned by FigVam Hosted's public `list_commands` discovery on 2026-12-27 (some descriptions are compact summaries), plus 158 unique public tool definitions from GitHub's official MIT-licensed [github-mcp-server tool snapshots](https://github.com/github/github-mcp-server/tree/abadc771cdadacb4de16dc59dd8faf748ee82ab6/pkg/github/__toolsnaps__) (duplicate alternate tool variants and output-only snapshots excluded). The GitHub project license is linked [here](https://github.com/github/github-mcp-server/blob/abadc771cdadacb4de16dc59dd8faf748ee82ab6/LICENSE). No documents, repository contents, accounts, credentials or invocation arguments were collected. The tools are never invoked by this retrieval test. The test runs the production selector on real E5 embeddings, measuring top-1/top-6 on 24 English and Russian paraphrases. Exact names are used only as scoring labels, not inserted into the embedding text. See the prior [experimental PR #300](https://github.com/DimonSmart/OllamaChat/pull/300) for the actual small-model inference evidence and controlled representation experiment.

## Actual catalog results

| Embedded model | top 1 | top 6 | English top 6 | Russian top 6 |
|---|---:|---:|---:|---:|
| Multilingual E5-small | 10/24 | 14/24 | 11/12 | 3/12 |
| BGE-M3 | 10/24 | 17/24 | 12/12 | 5/12 |

E5's initial native test ran in six seconds; BGE reported 11.39 seconds for model setup/probe and 45.09 seconds for catalog indexing and selection. These are observed CPU runner timings, not universal benchmarks. Both models vectorize only purpose descriptions. All 299 descriptions are nonempty and English. The English paired paraphrases recover most misses in Russian; a model can request additional typed tools with a concise English query when the initially visible tool set does not fit, without a separate translation stage. Preserve E5 as the fast default and BGE as an optional embedded model. Full traces: [catalog comparison](catalog-comparison.json), [E5 run](https://github.com/DimonSmart/OllamaChat/actions/runs/52093253832), [BGE run](https://github.com/DimonSmart/OllamaChat/actions/runs/52093578621). E5 failed the predeclared 60% retrieval gate. These are retrieval-only checks, not external MCP invocation scores.

## Production-path model discovery check

[Run 52094461539](https://github.com/DimonSmart/OllamaChat/actions/runs/52094461539), code revision `2db793ebc908fd3729b738a20fb8b948833627da`. Two real pinned CPU Qwen models used the production `DynamicToolContextProvider` and E5 selector over all 299 real catalog descriptions with deliberately no-argument synthetic functions. No external MCP operations took place. Six Russian tasks per model (four with target initially missing, two with target visible). Exact function invocation and exact returned confirmation token were independently checked:

| Model | Correct execution | Strict response | Missing targets recovered |
|---|---:|---:|---:|
| Qwen3 1.7B Q8 | 2/6 | 1/6 | 0/4 |
| Qwen2.5 1.5B Q8 | 2/6 | 0/6 | 0/4 |

Qwen3 did translate several search queries to English; `get_job_logs` became available but the model stopped after announcing it would call the function. Qwen2.5 never invoked discovery in these six tasks. Both executed the two initially visible correct tools, but usually omitted or distorted the synthetic confirmation token. The production selector itself passed deterministic native tests for loading and invoking a previously hidden typed function, preserving pinned built-ins, rejecting unbound tools, and resetting the tool surface between runs. This real-model experiment is a **negative result** for the weak models at this catalog scale, not a demonstration of Qwen4 capability. Keep direct mode the default and label dynamic selection experimental; it is available for stronger models or to reduce context on larger catalogs, but not a proven replacement for direct mode with tiny models. Reassess after Qwen4 testing. [Complete model traces](english-discovery.json). The opt-in model workflow is retained in the tested revision's history, not part of routine CI. To repeat against an existing local Ollama endpoint, set `OLLAMACHAT_TOOL_CATALOG_TEST_FILE` to the catalog JSON, `OLLAMACHAT_TOOL_EVAL_URL=http://localhost:11434/v1/`, `OLLAMACHAT_TOOL_EVAL_MODEL=qwen4:35b-a3b`, `OLLAMACHAT_TOOL_EVAL_OUTPUT` to a new JSONL output file, and run `dotnet test ChatClient.Tests/ChatClient.Tests.csproj --configuration Release --filter FullyQualifiedName~DynamicToolSelectionTests.RealModelEnglishDiscovery`. Qwen4 has not been run: the local Ollama connection was unavailable and the cloud host had insufficient RAM/disk for the 37 GB Q4 model.

## Name representation and explicit search limit (2026-12-27)

A live ToDot run motivated a retrieval-only experiment: `list_commits` was missed when searching for recent commit SHAs, despite the correct `get_file_contents` tool being discoverable for a Russian paraphrase. We ran the production `DynamicToolSelector` with the same catalog and actual `DimonSmart.LocalVectorSearch` 0.1.8 embedded CPU ONNX providers (E5-small, 384 dimensions; BGE-M3, 1024 dimensions), not a keyword-only mock. Model assets match the pinned package SHA-256 checksums. No GitHub/FigVam tools were invoked. The 299-tool catalog is the existing public snapshot, not an assertion that the descriptions or exact ranks on the live MCP servers are identical.

Each embedding contains either the original trimmed purpose text (baseline), the original MCP `ToolName` normalized into readable words followed by `. ` and that purpose (production candidate), or the purpose followed by the name (exploratory suffix). For example, `list_commits` becomes `list commits. Get list of commits of a branch in a GitHub repository. …`. Input schemas, their parameter descriptions, qualified runtime names and binding metadata are not appended. Any mention of arguments that is already part of the server's own description remains unchanged. Exact name priority, lexical fallback, authorized candidates and invocation behavior are the same in all three variants. The exploratory suffix run used distinct name words; the final prefix retains every word and its order (including `request pull request reviewers`). Only one of the 299 tool names has a repeated word; the prefix results below were rerun with the exact production normalization.

The full catalog uses the 24 existing English/Russian queries plus three paraphrases observed in the live test. The additional test restricts the catalog to the 12 read-only GitHub tools selected in that test: `get_file_contents`, `get_commit`, `get_latest_release`, `get_release_by_tag`, `get_tag`, `list_branches`, `list_commits`, `list_issues`, `list_pull_requests`, `list_releases`, `list_tags`, `search_repositories`. It checks those same three queries using the actual selector. Top-K counts report whether the expected tool is included, not whether a language model selected or successfully executed it. MRR is the mean reciprocal rank over all queries.

| Model (299 tools, 27 queries) | Representation | Top 1 | Top 4 | Top 6 | Top 8 | MRR |
|---|---|---:|---:|---:|---:|---:|
| E5-small | purpose | 10 | 16 | 16 | 16 | 0.480 |
| E5-small | name + purpose | 11 | 16 | 17 | 18 | 0.501 |
| E5-small | purpose + name | 13 | 16 | 17 | 18 | 0.547 |
| BGE-M3 | purpose | 12 | 18 | 19 | 19 | 0.553 |
| BGE-M3 | name + purpose | 14 | 21 | 21 | 21 | 0.660 |
| BGE-M3 | purpose + name | 14 | 20 | 21 | 21 | 0.624 |

| Catalog and query | E5 purpose / prefix / suffix | BGE purpose / prefix / suffix |
|---|---:|---:|
| 12 tools: English recent commit SHA | 3 / 4 / 5 | 8 / 4 / 6 |
| 12 tools: English README | 1 / 1 / 1 | 1 / 1 / 1 |
| 12 tools: Russian file contents | 1 / 1 / 1 | 1 / 1 / 1 |
| 299 tools: English recent commit SHA | 10 / 6 / 6 | 35 / 12 / 16 |
| 299 tools: English README | 3 / 1 / 1 | 1 / 1 / 1 |
| 299 tools: Russian file contents | 3 / 9 / 1 | 1 / 2 / 1 |

Lower ranks are better. The name prefix does not improve every query: E5's full-catalog Russian file query regresses 3→9, the Russian design cover query regresses 4→46, and the English project-thumbnail query regresses 1→8. The suffix helps E5's aggregate MRR and some of these live-query ranks, but loses to the prefix for BGE aggregate MRR and for the 12-tool recent-commit query. More importantly, the package models have a 512-token input budget: placing the name first ensures it is not truncated after a lengthy description. We therefore use one common prefix representation, not model-specific heuristics, and retain E5-small as the fast default.

The explicit `tool_search` limit is raised from four to six, while the initial six tools and existing 24-tool per-run cap are unchanged. In the 299-tool name-prefix experiment, top-6 finds one more target than top-4 on E5 and ties on BGE; top-8 finds only one more on E5 and ties on BGE. The six-result cap is a small context-cost trade-off, not evidence that eight is unsafe or that all misses disappear. On the 12-tool subset both models' prefix retrieves all three targets in the first four; with the broader catalog, BGE still ranks `list_commits` 12th, so the agent may need a narrower follow-up query. This is a retrieval-quality improvement only, not a local-LLM or live MCP execution benchmark.

Full ranked traces and timings: [E5-small](name-representation-e5.json), [BGE-M3](name-representation-bge.json). Reproduce on a machine with .NET 10 and either cached model assets or network access (the pinned download is allowed by this opt-in experiment):

```bash
dotnet build ChatClient.Tests/ChatClient.Tests.csproj --configuration Release
export OLLAMACHAT_TOOL_CATALOG_TEST_FILE="$PWD/docs/evaluations/dynamic-tool-selection/catalog.json"
export OLLAMACHAT_TOOL_CATALOG_EMBEDDING_MODEL=multilingual-e5-small # or bge-m3
export OLLAMACHAT_TOOL_CATALOG_TEST_OUTPUT="$PWD/name-representation-results.json"
# Optional: OLLAMA_TEST_EMBEDDED_MODEL_CACHE=/path/to/model-specific/cache
# Optional: OLLAMACHAT_TOOL_CATALOG_TEXT_VARIANT=name+purpose (run only one variant)
dotnet ChatClient.Tests/bin/Release/net10.0/ChatClient.Tests.dll -method '*RealCatalogNameAndPurposeComparison'
```

The deterministic `DynamicToolSelectionTests` additionally verify name and purpose inputs, exclusion of schemas/binding labels, empty/null descriptions, exact name discovery with unavailable embeddings, the original typed function loading through Harness, unbound-tool isolation, and run-local reset. The Release build completed with zero warnings and errors; the focused suite passed eight deterministic cases (three opt-in experiments skipped in the regular test run), and each actual ONNX comparison run passed.
