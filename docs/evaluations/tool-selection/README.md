# Tool surface experiment (isolated branch)

This is not a product change. All endpoints, tool results and side effects are synthetic, but actual OllamaChat `AppToolDescriptor` and `AgenticToolSetBuilder` policy wrappers and the current Microsoft Agent Framework Harness/function loop are used. The real model talks through the same OpenAI-compatible client path used by OllamaChat. No local user data, actual repositories, external permissions, or real writes are involved.

Five strategies: direct all 48 + `ask_user`, automatic BM25 top six before the run through `AIContextProvider`, model-driven search + universal call with exact schema validation, model-driven search + native typed load via `FunctionInvokingChatClient.CurrentContext.Options.Tools`, and hybrid automatic top six + typed fallback search. `ask_user` is pinned in every strategy. Scoped exposure is per scenario, not shared across agents. Each case starts a fresh native session. Both Qwen models use Q8 CPU inference, pinned hashes, temperature 0, same prompts, 8192 context and a nine-model-call limit. Seven scenarios: read, CI chain, document cover chain (synthetic), nested position, Russian object search, direct greeting, pinned blocking question then export.

Oracles: exact underlying calls, arguments, order, and final token; rejected universal calls and search miss/retry remain separately measurable. Successful execution alone cannot be inferred from assistant prose. All actual model calls record visible tool names, serialized schema bytes and token count through the real llama.cpp tokenizer (schema serialization, not the full chat template), provider prompt/output tokens when reported, and elapsed time. The scripted native test proves the real function loop invokes newly loaded functions and rejects out-of-scope universal calls. It does not measure model quality.

The load prototype does not establish approval preservation for every production capability: real `ApprovalRequiredAIFunction`, interactive scopes, background agent providers and cancellation/recovery need separate integration tests before any product change. Universal calls must dispatch through existing wrapped definitions and never bypass approval. The search implementation is an intentionally modest lexical baseline, not a trained semantic oracle. English catalog and Russian prompt test the cross-language limit; no answer keys are used in ranking.

Sources: [MAF #3083](https://github.com/microsoft/agent-framework/issues/3083) was closed when Microsoft.Extensions.AI fixed updating the invocation map; [progressive tool API documentation](https://learn.microsoft.com/agent-framework/agents/tools/controlling-tool-availability) explicitly describes the Python API only; [Foundry Toolbox Tool Search](https://learn.microsoft.com/azure/foundry/agents/how-to/tools/tool-search) is a hosted two-meta-tool technique, not required for local inference. Current OllamaChat pins MAF 1.29.0 and MEAI 11.0.1.

Results pending. See workflow artifacts for raw JSONL.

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
