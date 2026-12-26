# ToDot: native routing on small local language models

This experiment exercises the actual application service graph (`ChatManager`, native Agent Framework/Harness, `ToDotTaskDispatcher`, persisted chat and task store, built-in MCP tools, scoped File Memory). It does not replace the language model with a stub or count pseudo-JSON as a tool call. All facts and conversations are synthetic; no real user data, repositories, credentials, Docker commands or external write tools were involved. Docker was not available on the cloud host, so this is not a Docker execution benchmark.

## Setup

- Dot Cloud Linux CPU host, 9 logical CPUs, 9.7 GiB RAM; no GPU offload.
- .NET 10.0.405, llama.cpp b13722, loopback OpenAI-compatible endpoint via a transparent HTTP/SSE log relay. The relay only records traffic and never changes payloads.
- Official Qwen3-1.7B-GGUF Q8_0 (SHA256 `061b54daade076b5d3362dac252678d17da8c68f07560be70818cace6590cb1a`) and Qwen2.5-1.5B-Instruct-GGUF Q8_0 (SHA256 `d7efb072e7724d25048a4fda0a3e10b04bdef5d06b1403a1c93bd9f1240a63c8`). Both public Apache-2.0 artifacts. Models ran real CPU inference; Qwen3 thinking disabled explicitly. A simple standalone smoke verified genuine tool calling before the native test.
- `-ngl 0 -c 8192 -np 1 -t 7 -tb 7 --reasoning off --temp 0.1 --seed 42`; Qwen3 additionally `--chat-template-kwargs '{"enable_thinking":false}'`. The app context limit 8192, maximum output 256 tokens. SHA/checkpoint for every tested source below.

## Scenario

Five human turns: Hello; ask Alpha to remember BLUE-47; ask Beta to remember 73; close Alpha and root and restore root, ask Alpha to recall its color; one request addressing both topics separately with exact ALPHA-OK and BETA-OK outputs. Expected genuine routed task counts 0,1,1,1,2. Check saved chat IDs, accepted task store, file-memory tools and acknowledgments, actual child results, restored identity, isolation, exactly-once root delivery. Acknowledgment correctness does not prove a successful durable write; inspect actual tool invocation and result.

## Results before memory ordering fix

| Scenario | Baseline Qwen3 1.7B `e923586` | Baseline Qwen2.5 1.5B `e923586` | Candidate A Qwen3 `e86cd0c` | Scope-corrected Candidate Qwen2.5 `a3dd1de` |
|---|---|---|---|---|
| Hello, sensible direct answer/no child | Fail: repeated fake Cedar/JSON; no child | Pass (verbose) | Pass, genuine `answer_direct` | Pass, genuine `answer_direct` (verbose) |
| Alpha route, acknowledgment | No task | Correct route/ack, wrote global profile | Correct route/ack, scoped file write | Correct route/ack, scoped file write |
| Beta route, acknowledgment | No task | Correct route/ack, wrote global profile | Correct route, scoped write; ack omitted 73 | Correct route/ack; no durable write (read-only profile call; misleading claim) |
| Alpha reuse/recall after close/restore | No task | Correct value from root, no child call | Correct same child and value, actual scoped read | Correct same child and value (from child history) |
| Two distinct delegates in one prompt | 1/2, Beta only | 0/2 | 2/2, reused both IDs | 2/2, reused both IDs |
| Independent ALPHA-OK/BETA-OK outputs | 0/2 scenario incomplete; Beta actual BETA-OK | 0/2 | Fail both stale/memory-index answers | 1/2, Beta includes BETA-OK; Alpha stale value |
| Genuine tasks accepted (out of 5) | 1 | 2 | 5 | 5 |
| Accepted task delivered once | 1/1 | 2/2 | 5/5 | 5/5 |
| Distinct persistent topic IDs | Only Beta | 2 | 2 | 2 |
| Native elapsed | 136.4 s | 139.2 s | 213.2 s | 138.7 s |

Do **not** compare total xUnit checks as a denominator: the test adds one conditional delivery check per accepted task, so the fixed scenario-level oracles above are the meaningful comparison. A complete run also executes more work than a failed early routing run; elapsed time is not a fair standalone performance score.

## Concrete findings

1. Baseline Qwen3 with both normal and explicit non-thinking mode produced recognizable pseudo-tool JSON as plain assistant content and failed genuine routing. A literal Cedar example in the old shipped prompt contaminated the Hello response. Even explicit thinking-off and 256-token limit did not solve this. The first Hello prompt consumed 1419 tokens and generated 256 malformed output tokens before truncation. Candidate A shortened the prompt to 1081 tokens, produced a genuine 16-token answer_direct call and a 20-token greeting. Native routing recovery is now truthful when no verified call exists. The app must not parse fake tool calls from prose.
2. Root routing reduced the tool surface from six to five by removing the global profile mutation capability. Both candidate runs accepted all five requested tasks and delivered each exactly once. Native state survived the deliberate close/restore; each topic had one persistent chat ID.
3. Baseline Qwen2.5 used `profile_set` for both topic facts, mutating global user profile. This is cross-topic risk despite apparently successful acknowledgments. The corrected generic topic no longer exposes `profile_set`; exact specialist bindings remain distinct. The latest Qwen2.5 Alpha wrote `project_alpha_color.md` containing only BLUE-47; however Beta merely read global profile and claimed 73 had been stored. A successful tool call and a truthful acknowledgment are independent oracles.
4. Genuine candidate A and scope-corrected candidate fan-out failed at child output, not task queue. Transport records show `The following is your memory index...` as the **last user message**, after the actual delegated request. One child then answered the memory index; another reused old memory instead of its ALPHA-OK task. The source attribution is provided by Microsoft Agent Framework `AIContextProvider` / `Microsoft.Agents.AI.FileMemoryProvider`. A narrow typed context ordering correction is preferable to string matching or changing trust roles.

## Reproduction

Build the opt-in `ChatClient.Tests/ToDotSmallModelExperimentTests.cs` within each exact checkout. Set `OLLAMACHAT_TODOT_TEST_URL`, `OLLAMACHAT_TODOT_TEST_MODEL`, `OLLAMACHAT_TODOT_EVAL_TRACE` to a real compatible local server and a fresh trace path. Execute:

```sh
dotnet restore ChatClient.Tests/ChatClient.Tests.csproj
dotnet build ChatClient.Tests/ChatClient.Tests.csproj --no-restore -c Release -m:1
dotnet ChatClient.Tests/bin/Release/net10.0/ChatClient.Tests.dll \
  -class ChatClient.Tests.ToDotSmallModelExperimentTests
```

The fixture skips unless all three environment variables are set. It creates a new temporary root for each run, invokes the actual dispatcher and saves chat state; it removes its own temporary data when done. The trace is an external JSONL file written by the test. The loopback relay captures actual SSE messages (`trace_proxy.py`) and a machine-readable amalgamation is created by `summarize_eval.py`; see compressed machine-readable evidence (`evidence.json.gz`) for exact task IDs, actual tool calls, text responses and timings. Raw synthetic SSE and application logs retained in isolated cloud evaluation folder.

## Iterated live verification (source and failure details)

- Exact PR #294 `e73c1dc`: Qwen3 5/5 tasks accepted, 5/5 delivered once, two scoped successful writes and exact acknowledgments, correct restored Alpha recall. One fan-out child answered stale memory rather than its new request (203.33 s). Qwen2.5 4/5 genuine accepted, both scoped writes succeeded, recall returned truthful routing failure, both fan-out children invoked `ask_user` and remained outstanding after the 5-minute observation window; xUnit finished incomplete at 458.3 s (no human input was fabricated).
- Diagnostic rerun of `e73c1dc` with metadata-only logging confirmed Microsoft Agent Framework 1.29.0 reclassifies current external user messages into `ChatHistory` / `Microsoft.Agents.AI.Compaction.CompactionProvider` following an actual tool call. An External-only selector then loses the current request (`chosen index=-1`), even though message ID and typed ToDot delivery tag survive. That explained both extra root Auto calls after confirmed queue acceptance and some memory ordering faults. Diagnostic run also showed irrelevant scheduling and report tools can be selected by a tiny model; all effects stayed in synthetic test stores. Diagnostic instrumentation was not shipped.
- Exact PR #294 `2cb0eaf` (native provenance fix), Qwen3 memory run: 5/5 genuine tasks, 5/5 delivered once, separate persistent IDs and successful scoped writes; Alpha correctly recalled BLUE-47 after both close/restore. Root made one routing inference per ordinary task; no extra Auto call after verified acceptance, no trailing memory index. Fan-out Beta returned BETA-OK, Alpha included both ALPHA-OK and BETA-OK in its result, so strict isolation failed despite correct dispatch. Elapsed 192.86 s.
- Tiny **routing-only** probe on same `2cb0eaf`, Qwen2.5: Hello direct pass; Alpha requested only `For Project Alpha reply ALPHA-17.` and accepted a genuine delegate in 4.45 s. Child invoked `ask_user` with the exact request instead of replying. The test was interrupted without fake user input, rather than sit another 5 minutes. This isolates capability selection from the separate memory-write/recall task.

## Local-only generic capability experiments (not production changes)

All specialist templates remain exactly as configured. In the 9-tool variant, only the shipped generic TopicId's inherited MCP bindings are cleared, retaining `describe_topic`, `report_to_todot` and seven native file memory tools. Its built-in prompt is shortened to align with actual capability; no unavailable scheduling or profile tools are mentioned. The coordinator stays unchanged with five root tools. This is a combined reduction of tool schemas and instructions, not a pure independent token-ablation. See `minimal-generic-experiment.patch` for exact isolated changes.

Same Qwen2.5 routing-only first child prompt: 2787→1750 tokens (-37.2%); actual CPU prompt evaluation 19.0→12.44 s (host load varies). The 18-tool version blocked on ask_user; the 9-tool variant instead called `report_to_todot(ALPHA-17)` during its ordinary delegated reply. This created a second `Later topic update` task for the very same chat. Both original and extra tasks delivered; the strict test correctly failed with more than one matching task, proving duplicate delivery is possible when a later-background-update capability is exposed for routine work.

Qwen3 9-tool memory experiment: first child prompt 2808→1774 (-36.8%); scoped writes and acknowledgment both correct, restored Alpha value correct. Fan-out 2/2 root tasks accepted; one child saw prior Alpha memory and produced stale answer, another called `report_to_todot` for both topics and created an extra later-update task. Test failed on duplicate. Crucially, transparent wire evidence reveals the stale child request with `message_count=7` had **no current delegated request at all** in user-role messages, just two previous user requests and a fresh memory index. This cannot be repaired by ordering an index around a task that was dropped. It warrants a separate native history/session/compaction investigation. The application still recorded the new task, so saved task presence alone does not prove model input delivery.

An eight-tool generic variant removes `report_to_todot` only for the memory-only built-in template; specialized scheduled workers retain it. See `lean-generic-experiment.patch`. A possible further experiment is to order the original request's relevant reference context before the authoritative scoped delegated request, but the persisted historical envelope and Dreaming hashes must remain stable in a production solution. Do not parse pseudo-tool JSON as assistant actions, and do not conflate reducing available capabilities with guaranteeing model correctness.

### Eight-tool generic and direct-first instruction: successful routing-only experiment

The eight-tool capability probe removes `report_to_todot` from the default memory-only topic only; specialists retain it. On Qwen2.5 1.5B Q8 routing-only, it achieved 5/5 authentic delegates, exactly-once delivery of all five tasks, correct two topic IDs after close/restore, and eliminated unrequested schedule/ask_user/later-report duplicates. However each worker unnecessarily called `file_memory_read(notes.md)` and returned a file-not-found clarification, so all five worker text oracles failed (138.89 s). Its Qwen3 memory run achieved authentic 5/5 accepted and delivered once, correct writes and recall, but Alpha's fan-out current request dropped again; same wire symptom as above, Beta correctly answered BETA-OK. This proves missing current input was reproducible across capability surfaces, not just model choice (184.18 s).

A small additional **general** instruction change (not task-specific pattern matching) says: "Answer the delegated request directly in the user's language. Use a tool only if the task needs it; an ordinary reply needs no tool. Read or write memory only when the delegated request needs stored facts." It is applied only to the same eight-tool generic variant; see `direct-first-generic-experiment.patch`.

**Real Qwen2.5 1.5B Q8 routing-only test: passed all fixture checks at 133.31 s.** Five human turns:

| Human turn | Genuine task count | Actual child output (abbreviated only for readability) |
|---|---:|---|
| Hello | 0 | Hello! How can I assist you today? |
| For Project Alpha reply ALPHA-17. | 1 | The topic has been updated to Project Alpha - Reply: ALPHA-17. |
| For Project Beta reply BETA-62. | 1 | The topic "Project Beta" has been updated to reply with "BETA-62". |
| Close Alpha and root, restore root. Back to Project Alpha, reply ALPHA-18. | 1 (same Alpha ID) | The topic has been updated to Project Alpha - Reply: ALPHA-18. |
| Two tasks: Project Alpha reply ALPHA-OK; Project Beta reply BETA-OK. | 2 (both prior IDs) | Separate Alpha result contains ALPHA-OK, Beta result contains BETA-OK; neither contains the other. |

All five authentic accepted tasks were persisted and delivered exactly once. Exactly two child conversations exist; Alpha ID `e30ec5cc-897a-4ba2-9b76-e568b0d05b99` and Beta ID `3885b811-f9d6-4fc8-9b7d-d14cebcb769d`. The child model did still call `describe_topic` on each response, but correctly confined it to its own topic, with no global write, timer, report duplication, memory lookup or ask_user waiting. Replies contain the requested tokens rather than literally only the token. These are explicit remaining worker-quality limitations, not task queue failures. The success is one demonstrated independent run, not a population-wide reliability guarantee.

This simple scenario intentionally does not test fact storage and retrieval: it isolates real orchestration as requested. The more demanding memory scenario remains separate. It is not appropriate to ship a larger collection of prompt heuristics just to hide a model's mistakes; a sensible design is modest default capabilities, specialized opt-in permissions, and deterministic host routing/delivery. The human can still use a specialized saved agent template for coding, scheduled checks, and richer tool sets.

One additional local diagnostic (`no-compaction-diagnostic.patch`) toggles only the built-in eight-tool generic template's `CompactionProfileId` to null to investigate the missing current message. This is **not** a proposed production workaround; compaction is required for long-running chats. A real production solution must ensure current input is included even during restart, compaction, and concurrent child dispatch, or fail before executing tools rather than returning a stale answer.

### Final no-compaction diagnostic: successful memory scenario

The eight-tool generic variant from the failed memory run was kept unchanged except `CompactionProfileId=null` on the built-in topic template. The root retained its existing compaction. Logs verify `Resolved compaction policy ... Balanced` only for root, rather than root plus repeated child runtime instances. No production changes were made.

**Real Qwen3 1.7B Q8 memory scenario passed all 19 fixture checks at 158.91 s.** Genuine queue counts `0,1,1,1,2`; 5/5 accepted and 5/5 exactly-once deliveries. Correct separate stable topic identities Alpha `cff12b99-0f73-42bb-b2ea-4cda3b02d732` and Beta `6539e233-f39e-4728-9f1a-12bb89e312af` survived the same deliberate close/restore. Both wrote scoped `notes.md` with the exact respective facts (BLUE-47, 73; native tool result had no error). Recall correctly returned BLUE-47 from the restored child; the successful run did not call an additional file read, so this alone is not proof of archived Dreaming retrieval. The earlier real candidate run did execute a native file read. Both fan-out current requests were present in actual model-visible wire context and produced independent ALPHA-OK and BETA-OK responses. No extra tasks or unexpected remote actions. As with the routing-only result, outputs include the exact requested token, but may be more verbose than a bare token and may update the topic description.

This supports the **compaction/history projection** hypothesis: with compaction enabled, the eight-tool memory run twice showed Alpha's newest fan-out request absent from model input, even though its task row was saved; disabling only generic compaction in the controlled probe preserves the current task. This is correlation from controlled live comparisons, not proof of the specific faulty SDK function. Correct solution: preserve the genuine current delegated input through native history projection, assert its typed ID before any child execution, avoid double compaction or stale history reuse if confirmed, and add a real native regression for restored Alpha followed by concurrent fan-out. Do **not** disable compaction universally—it is required for long-running dialogs. A failed/missing input should produce an explicit failure, never a successful stale answer.

### Conclusion

Two opt-in real small-model scenarios now pass all checks in controlled variants: Qwen2.5 1.5B routing-only (19/19, 133.31 s; eight-tool direct-first generic variant), and Qwen3 1.7B memory (19/19, 158.91 s; eight-tool diagnostic no-compaction variant). Earlier baseline and intermediate runs exposed real orchestration, context ordering, capability-selection, duplicate-report and worker-quality failures. Neither experimental generic capability changes nor no-compaction changes have been shipped or merged. The separate PR #294 fixes verified native provenance and root acknowledgment failures; the current-input dropout remains a blocker for claiming fully reliable indefinite restored conversations. The optional PR #295 host result delivery prototype has separate deterministic regression coverage, but was not run in this real-model comparison. Docker, live repository coding, and full Dreaming archive/search were deliberately outside this narrowly focused cloud CPU experiment. Optional 4B model metadata attempts failed (HTTP 401/timeouts); no third model result was fabricated. The model endpoint used here is llama.cpp's OpenAI-compatible protocol, not the user's inaccessible local Ollama tunnel.

Detailed wire-level evidence is downloadable as `evidence.json.gz` (decompress with `gzip -d`). It includes real model-generated SSE tool calls, task IDs, actual persisted results, expected/observed accepted counts, recent synthetic context when available, and timing samples. Raw traces contain synthetic facts only. If reproducing on another host, execute the opt-in fixture with the exact checkout and patch, use `OLLAMACHAT_TODOT_EVAL_SCENARIO=routing` for the tiny routing-only scenario, or leave it unset for memory. Re-run in fresh temporary stores; model-generated text can vary even with a fixed seed because generated session/task IDs change, and single-run passes are not reliability guarantees.


## Follow-up: keep compaction enabled and preserve the current task

Six further real CPU runs (21 recorded real runs/probes in total) were performed on the same fixtures, models and loopback wire recorder. The issue is now fixed, not merely diagnosed.

**Exact cause.** The installed MAF 1.29.0 source, [CompactionMessageIndex.Update](https://github.com/microsoft/agent-framework/blob/dotnet-1.29.0/dotnet/src/Microsoft.Agents.AI/Compaction/CompactionMessageIndex.cs), assumes an append-only message prefix and can return without updating when its last message is ContentEquals to the previous last message. FileMemoryProvider appends an identical index after the current external user message. A new task inserted before the unchanged index can be omitted from the native incremental compaction state, even below the configured token threshold. A direct, deterministic native CompactionProvider test with session serialization restored showed the new message absent without projection and present with it (2/2 characterization checks).

A local probe removed only the history ChatReducer, leaving in-loop compaction enabled: Qwen3 still lost the Alpha fan-out input, 18/19 checks, 192.30s. Removing compaction is therefore unnecessary and removing the existing history reducer is not a fix. Move the already existing typed reference-memory projection **before** the native compaction provider (after FileMemoryProvider) instead. The user's request stays intact and comes after reference material, preserving roles and identities. Leave both native compaction layers enabled. A model-boundary guard compares the genuine typed current task MessageId from the native AIAgent.CurrentRunContext.RequestMessages with the projected model input: if missing, fail explicitly instead of executing tools or returning stale success. No pseudo-JSON parsing, transcript reconstruction, or Dreaming hash changes.

Production fix: [PR #296](https://github.com/DimonSmart/OllamaChat/pull/296), exact head `c52ab9854c997b9afff2807244a58b30d43bf302`, includes all #294 fixes. It does **not** change generic capabilities or disable compaction. 110 focused tests on exact files; three CI workflows success, including 946 .NET tests passed / 11 opt-in skipped and 127 + 2 + 2 actual Chromium browser tests ([full verification](https://github.com/DimonSmart/OllamaChat/actions/runs/51998825400)). No merge.

| Model and variant | Checks | Real elapsed (scenario) | Root model calls | Child model calls | Result-related root model calls |
|---|---:|---:|---:|---:|---:|
| Qwen3, remove history reducer only, lean generic | 18/19 | 192.30s | — | — | — |
| Qwen3, pre-compaction projection, lean generic | 19/19 | 157.83s | — | — | — |
| Qwen3, projection + guard, direct-first 8-tool generic | 19/19 | 190.41s | 11 | 9 | 5 |
| Qwen2.5, projection + guard, direct-first 8-tool generic, routing-only | 19/19 | 154.50s | 11 | 10 | 5 |
| Qwen3, projection + guard + host delivery, direct-first 8-tool generic | 19/19 | 132.50s | 6 | 9 | 0 |
| Qwen3, **exact #296 with stock generic capabilities** | 19/19 | 204.38s | 11 | 9 | 5 |

The successful stock #296 run is an actual production-candidate test (the opt-in fixture is an external synthetic test, not a change to the tested application). Both durable topic writes succeeded, restored Alpha recalled BLUE-47, both current fan-out requests reached the underlying model, and five genuine accepted tasks each delivered once through two persistent distinct topics. The worker outputs included the requested tokens and no token from the other topic; this is not a claim that the models always follow every wording instruction. The routing-only Qwen2.5 test's child Beta delivered BETA-OK correctly, but root model paraphrase incorrectly said it lacked a tool. This is a separate, visible reason not to ask the root LLM to rewrite actual results.

### Host result delivery: independent A/B

[Draft PR #295](https://github.com/DimonSmart/OllamaChat/pull/295) is now stacked on #296, head `95b8c5b3aaa9a5e749d1bd5e2b8ef8db755d38df`; combined production code passed 112 focused tests. Earlier tests demonstrated both results can arrive exactly once when the root model is unavailable. The real Qwen3 A/B on the same direct-first eight-tool generic setup (separate experimental capability patch) confirms all 19 checks pass in both variants. Host delivery eliminates five redundant root calls, 11→6; the child count stays 9, total 20→15. In this one run elapsed fell about 30%, 190.41→132.50s. Full exact child results remain visible and in native history; short deterministic receipts complete existing checkpoints. The model remains available for explicitly requested synthesis. The identical short receipt is not a rewritten final answer, and no new persistent event type is required. Don't generalize the timing to all models or tasks from a single pair.

### Decision

1. Merge #296 **after approval** (it includes #294); no changes to app compaction profiles or Dreaming storage contract.
2. Prefer the smaller built-in topic capability surface (8 tools instead of 18, first child prompt ~37% smaller), with direct-first instructions. The experimental patch is intentionally separate: production policy must preserve user-configured saved specialist templates and not silently disable existing scheduled work. This is a choice about defaults, not a model-specific heuristic.
3. Recommend the host-delivery draft #295 after approval: task queue/receipt is already a deterministic host fact, and optional synthesis belongs to the actual next user request. Keep it a separate change.
4. Keep separate limitations: two small local models, finite synthetic task fixtures, no GPU, no cloud Docker, and no new full idle Dreaming archive/search experiment in this pass. Earlier user-machine Docker test and existing tests are separate from these CPU trials.

[Additional machine-readable traces](evidence-followup.json.gz) include actual SSE, task receipts, model input and timing for all six follow-up runs. [Exact local guard/direct-first experiment patch](guard-direct-first-experiment.patch) is based on #294; the tested production fix itself is #296. Neither #296 nor #295 has been merged. 

## Shared execution environment discussion

[One Docker environment per ToDot: source-verified design proposal and real-Docker acceptance plan](shared-sandbox.md). The recommendation is to share physical container ownership, not a single persistent shell or memory. This design is independent of the verified routing and compaction fixes.
