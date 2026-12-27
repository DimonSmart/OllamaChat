# Tool surface experiment (isolated branch)

This is not a product change. All endpoints, tool results and side effects are synthetic, but actual OllamaChat `AppToolDescriptor` and `AgenticToolSetBuilder` policy wrappers and the current Microsoft Agent Framework Harness/function loop are used. The real model talks through the same OpenAI-compatible client path used by OllamaChat. No local user data, actual repositories, external permissions, or real writes are involved.

Five strategies: direct all 48 + `ask_user`, automatic BM25 top six before the run through `AIContextProvider`, model-driven search + universal call with exact schema validation, model-driven search + native typed load via `FunctionInvokingChatClient.CurrentContext.Options.Tools`, and hybrid automatic top six + typed fallback search. `ask_user` is pinned in every strategy. Scoped exposure is per scenario, not shared across agents. Each case starts a fresh native session. Both Qwen models use Q8 CPU inference, pinned hashes, temperature 0, same prompts, 8192 context and a nine-model-call limit. Seven scenarios: read, CI chain, document cover chain (synthetic), nested position, Russian object search, direct greeting, pinned blocking question then export.

Oracles: exact underlying calls, arguments, order, and final token; rejected universal calls and search miss/retry remain separately measurable. Successful execution alone cannot be inferred from assistant prose. All actual model calls record visible tool names, serialized schema bytes and token count through the real llama.cpp tokenizer (schema serialization, not the full chat template), provider prompt/output tokens when reported, and elapsed time. The scripted native test proves the real function loop invokes newly loaded functions and rejects out-of-scope universal calls. It does not measure model quality.

The load prototype does not establish approval preservation for every production capability: real `ApprovalRequiredAIFunction`, interactive scopes, background agent providers and cancellation/recovery need separate integration tests before any product change. Universal calls must dispatch through existing wrapped definitions and never bypass approval. The search implementation is an intentionally modest lexical baseline, not a trained semantic oracle. English catalog and Russian prompt test the cross-language limit; no answer keys are used in ranking.

Sources: [MAF #3083](https://github.com/microsoft/agent-framework/issues/3083) was closed when Microsoft.Extensions.AI fixed updating the invocation map; [progressive tool API documentation](https://learn.microsoft.com/agent-framework/agents/tools/controlling-tool-availability) explicitly describes the Python API only; [Foundry Toolbox Tool Search](https://learn.microsoft.com/azure/foundry/agents/how-to/tools/tool-search) is a hosted two-meta-tool technique, not required for local inference. Current OllamaChat pins MAF 1.29.0 and MEAI 11.0.1.

Results and raw evidence are recorded below.

## Baseline results (two exact replicates)

Both [push run 52084734956](https://github.com/DimonSmart/OllamaChat/actions/runs/52084734956) and [PR run 52084740949](https://github.com/DimonSmart/OllamaChat/actions/runs/52084740949) completed on commit `1ae335cf3f4d9d6463c237eabd737da9cd000bff`. Each ran 35 trials per model, 140 total. At seed 42, both replicates had identical pass/fail, tool decisions, and token counts; wall time differed slightly. Thus there are 14 distinct model-case observations per strategy, repeated twice, not 28 independent random seeds.

| Strategy | Qwen2.5 1.5B | Qwen3 1.7B | Combined | Initial median tool schemas (tokens) | All prompt tokens (one run of both models) | Model calls (both) |
|---|---:|---:|---:|---:|---:|---:|
| Direct | 3/7 | 5/7 | 8/14 | 2292 (49 tools) | 115908 | 30 |
| Automatic lexical | 4/7 | 4/7 | 8/14 | 341 (7) | 27928 | 32 |
| Search + call | 1/7 | 1/7 | 2/14 | 150 (3) | 27565 | 27 |
| Search + typed load | 3/7 | 1/7 | 4/14 | 98 (2) | 22157 | 27 |
| Hybrid lexical + typed fallback | 4/7 | 5/7 | 9/14 | 391 (8) | 31460 | 32 |

Initial hybrid tool serialization was 82.9% smaller; aggregate prompt tokens 72.9% lower than direct, while one additional model-case completed. Low usage in search-only modes often reflects **premature stopping**, not efficient completion. Cold-start direct timing is biased: the first direct read consumed 59–103 s; use token counts and success rather than claiming a precise speedup from raw wall time. See [baseline-summary.txt](baseline-summary.txt) and `evidence-baseline.json.gz` (gzip JSON array with source workflow run IDs and all 140 trial records).

Observed failure mechanisms:
- Qwen3 often announced that it would search and ended the response without making the actual call. Qwen2.5 sometimes called the universal dispatcher with a fabricated tool name or tried to invoke the search meta-tool inside `call_tool`. The allowlist correctly rejected such calls.
- Qwen2.5 batched dependent calls with guessed run/job IDs. Both models guessed IDs or placeholders in the cover chain, occasionally confusing asset usage with assets listing. The synthetic expected-step oracle is deliberately strict; once a wrong executed call is made the trial is not considered exact. This is not a real service edit.
- Automatic lexical ranking of the Russian query provided only `scene_add_object`; Qwen2.5 even attempted that mutating operation for a read request. Qwen3 hybrid recovered through a targeted additional search. A small function tool surface does not guarantee safe or correct tool choice.
- The pinned human question succeeded end-to-end for Qwen3 in direct mode, but Qwen2.5 sometimes stopped after receiving PDF, saying it would export instead of calling the export tool. A pinned tool is necessary but not sufficient.

Six deterministic tests demonstrated the exact current Harness does load and execute original typed function objects in-run. That resolves the SDK uncertainty in the article. Native session isolation, tool approvals, and safety for production are separate gates; the synthetic execution deliberately has no real side effects.

## Follow-up design

Keep identical catalog, cases and strict oracles. Compare direct sequential, lexical hybrid sequential, multilingual semantic hybrid, and multilingual semantic hybrid sequential. Sequential variants set native `AllowMultipleToolCalls=false` and give one general instruction to await results before dependent calls, finish actual work, and use `ask_user` when blocked. Semantic variants reuse actual embedded multilingual E5-small from the project's LocalVectorSearch package: cache 48 real 384-dimensional document vectors and fuse cosine rank with lexical rank. No LLM selector, no answer labels, no hard-coded Russian translation. This is a separate ablation, not a retroactive change to baseline evidence. A short same warm-up before the follow-up mitigates initial cold-start timing.

## Follow-up results

[Workflow 52086890890](https://github.com/DimonSmart/OllamaChat/actions/runs/52086890890), exact commit `c96d0064af8526b9ec4e54bbd498f72d2be854fb`: six native tests passed and both real CPU model jobs completed. There are 56 additional trials (196 including the repeated baseline). See [followup-summary.txt](followup-summary.txt) and `evidence-followup.json.gz` (all 56 trace records).

| Strategy | Qwen2.5 1.5B | Qwen3 1.7B | Combined | Initial median tool schemas (tokens) | Both-model prompt tokens | Model calls |
|---|---:|---:|---:|---:|---:|---:|
| Direct + sequential | 3/7 | 5/7 | 8/14 | 2292 (49 tools) | 130287 | 33 |
| Lexical hybrid + sequential | 3/7 | 5/7 | 8/14 | 391 (8) | 33646 | 32 |
| Semantic hybrid | 4/7 | 3/7 | 7/14 | 380 (8) | 32244 | 32 |
| Semantic hybrid + sequential | 4/7 | 3/7 | 7/14 | 380 (8) | 29334 | 28 |

Real embedded E5 returned 48 vectors, each 384-dimensional; cold setup was 4.06–5.56 s, median rank query 10–20 ms. Lexical retrieval median approximately 1–1.4 ms. This was the actual existing embedded provider, not an imitation. Including a multilingual embedding does **not** solve tool selection by itself. In this precise catalog the relevant `scene_find_objects` was absent from the first six results for the Russian request for both models even with semantic rank fusion; `scene_list_catalog`, `scene_add_object`, and other irrelevant tools were ranked instead. The Russian request in the baseline Qwen3 hybrid succeeded after an explicit second search, but Qwen2.5 did not. The semantic approach also introduced confusing near-neighbours: e.g. Qwen3 selected `kb_read` over `fs_read_file` when both were exposed and the prompt requested a workspace file.

For the twelve non-greeting model-cases, both automatic lexical and semantic hybrid exposed every necessary tool at the first call in 10/12 cases, versus full direct exposure 12/12. Actual correct first tool calls: direct 10/12, lexical hybrid 10/12, semantic hybrid 7/12, semantic sequential 8/12. Thus improving catalog coverage alone does not ensure the model chooses the right function. The native `AllowMultipleToolCalls=false` and general sequential prompt did not reliably enforce one call per model response: Qwen2.5 still emitted dependent batches in two model calls. This option is provider guidance, not an application-level guarantee. A host must validate dependencies/arguments and authorization, never trust a placeholder ID or a claimed action. Do not silently drop valid independent calls or fake outputs.

## Original recommendation for OllamaChat (before the representation experiment)

The retrieval recommendation below predates the schema-removal experiment; see the new section at the end for the updated conclusion.

Ship nothing from the experiment without review. Prefer **automatic lexical preselection + native typed on-demand fallback** as an optional mode for a large configured catalog. It was the best bounded variant (9/14 vs 8/14 direct and 2/14 universal call) and reduced initial serialized tool schemas by 83% and total prompt tokens by 73% across the two models. These numbers demonstrate a direction, not general reliability; all methods failed the synthetic cover chain, and the task set is small and deliberately challenging. Keep existing direct mode for small sets, and a user/template switch for larger catalogs. Start with approximately six relevant MCP functions plus always-visible coordination/interaction tools; tune based on actual projects rather than treating six as a universal threshold.

Implementation should be small and reuse the native path: `AppToolCatalog` and existing bindings define the authorized catalog, `AgenticToolSetBuilder` creates original policy-wrapped functions, a run-scoped `AIContextProvider` preselects only authorized functions, and `tool_search` loads using `FunctionInvokingChatClient.CurrentContext.Options.Tools`, preserving the native typed schemas and original function objects. Keep a single authorized tool registry per runtime/session, not a second catalog or dispatcher; keep pinned tools such as `ask_user`, shell and ToDot coordination tools available where configured, and don't hide the minimum ToDot root toolset. Catalog entries should use clear action-specific names, parameter semantics, and source descriptions. Exposed sets must be per run, bounded, and independent across parallel agents; never allow a model to search globally or invoke an unbound MCP tool. Real `ApprovalRequiredAIFunction` propagation, permission changes during a run, session restoration, native file memory, root/child orchestration and logging all need explicit production integration tests. Restrict destructive tools via existing policy; a ranking score is not authority. If locale-aware descriptions/tags or embeddings are added, compare them on a larger multilingual fixture first; the tested E5 version did not improve overall quality, so don't require embeddings or Azure for v1. Avoid `call_tool` as the default since it adds another schema/argument interpretation stage, undermines the native approval pathway unless carefully integrated, and performed worst here. Avoid adding another LLM to choose tools by default.

The raw fixture and both evidence bundles are versioned on this experimental branch. [MAF #3083](https://github.com/microsoft/agent-framework/issues/3083) and [Microsoft guide on controlling tool availability](https://learn.microsoft.com/agent-framework/agents/tools/controlling-tool-availability) explain the API distinction; actual native tests, not the documentation alone, establish the working in-run C# mechanism in our pinned stack. All model calls used llama.cpp's local OpenAI-compatible endpoint, CPU Q8 models, not the currently unreachable user Ollama server; no real user data or external writes were used.


## Embedding document representation: remove schema noise (2026-12-27)

[Exact workflow run 52090085613](https://github.com/DimonSmart/OllamaChat/actions/runs/52090085613), code commit `a4cf9201a66876f861471442df627b27be10f49f`. Native contract tests and both CPU model jobs succeeded. Same 48 synthetic tool descriptors, pinned Qwen models, multilingual E5-small (384-dimensional vectors) and seven task fixtures per model. The lexical ranker, rank fusion, tool descriptions supplied to the model, native function objects and schemas, prompts, temperatures, and validation are unchanged. Only the text used to compute tool document embeddings differs:

- **Schema:** server/group + normalized function name + purpose description + full compact JSON input schema (exact control).
- **Capability:** server/group + normalized function name + purpose description.
- **Description:** purpose description alone. No parameter schema, identifier or server prefix.

A separate retrieval-only check uses 18 English and 18 Russian paraphrases spanning all six tool groups, each paired with an expected tool name strictly for evaluation, not ranking. No LLM is used for these queries. The same query set ran on both runners; counts are not added together as independent samples. Slight rank differences across CPU runners occurred in the schema and capability control; the description results were identical.

| Representation | Vector top1 | Vector top3 | Vector top6 | Vector MRR@12 | Fused top1 | Fused top3 | Fused top6 | Fused MRR@12 |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Full schema | 10–11/36 | 20–21/36 | 23/36 | .431–.461 | 14/36 | 23/36 | 27/36 | .520–.529 |
| Capability | 17/36 | 28/36 | 29/36 | .613 | 19/36 | 29/36 | 31/36 | .652–.653 |
| **Purpose description only** | **25/36** | **33/36** | **35/36** | **.799** | **25/36** | **32/36** | **35/36** | **.785** |
| Lexical only (unchanged) | 11/36 | 16/36 | 17/36 | .367 | — | — | — | — |

Russian vector-only top6: full schema 10/18, capability 12/18, description 17/18; lexical-only 3/18. The one description-only top6 miss was a Russian source-file read paraphrase, confused with knowledge-base read. These results strongly support removing the schema and machine identifiers from the embedding text; they are not a claim that the fixture represents all MCP tools or languages.

### Real end-to-end trials with the existing lexical + vector fusion and native tool loading

| Embedding representation | Qwen2.5 1.5B | Qwen3 1.7B | Strict success | Model calls | Total prompt tokens |
|---|---:|---:|---:|---:|---:|
| Full schema | 4/7 | 3/7 | 7/14 | 32 | 32,244 |
| Capability | 3/7 | 5/7 | 8/14 | 31 | 31,919 |
| **Purpose description only** | 4/7 | 4/7 | 8/14 | 29 | 28,883 |

All 42 trials executed actual inference; success requires the exact sequence and arguments plus the final returned token. Both models found the iron with `scene_find_objects` directly in the description-only variant; the schema control had not even exposed this tool in its first six, and both called `scene_list_catalog` instead. However, all modes still failed the dependent FigVam cover chain. Qwen2.5 chose the correct three CI functions with clean text but invented IDs 12345/67890 rather than waiting for the actual outputs. Qwen3 chose `kb_read` instead of `fs_read_file` even when the correct tool was exposed. Question/answer success regressed for Qwen2.5 in both stripped variants. Thus improved retrieval does not automatically give robust function calling.

### Updated recommendation

For a large, multilingual catalog, embed **only concise natural-language purpose descriptions**. Keep function names and server identities as separate matching fields (exact/lexical technical lookup), and keep all argument schemas solely for native invocation. The E5 experiment no longer justifies rejecting vector retrieval: the main defect was noisy document representation. Preserve the existing direct mode and pinned/core tools. If adopting a hybrid ranker, choose a vector-first approach with lexical support for exact names, and validate on real MCP catalogs including close read/write neighbours before making a default. In this fixture, pure description vectors slightly outperformed the tested fixed reciprocal fusion on retrieval; pure-vector-only end-to-end inference was not tested, so do not equate retrieval scores with full task success. The previous lexical hybrid remains one task ahead (9/14) on this small end-to-end suite. No product code is changed or approved by these results.

[Full evidence](evidence-representations.json.gz) includes 42 trials and both 108-record ranking traces; [retrieval summary script](summarize-ranking.py) calculates top-k/MRR. Original CI artifacts: [Qwen2.5](https://github.com/DimonSmart/OllamaChat/actions/runs/52090085613/artifacts/17968381947), [Qwen3](https://github.com/DimonSmart/OllamaChat/actions/runs/52090085613/artifacts/17968827733). To reproduce, enable `OLLAMACHAT_TOOL_EVAL_REPRESENTATIONS=1` in the opt-in experiment workflow or run `RealModelComparison` with the same model endpoint and output variables. Baseline results remain intact in the prior evidence bundles.
