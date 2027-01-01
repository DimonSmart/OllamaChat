# LLM Context Timeline

The single **Context** tab in Session Inspector shows individual model-client calls, input usage, compaction, and session resources (workspace, file memory and sandbox) in one place. **Trace** is a separate sibling tab for execution spans; linked calls can navigate directly between the two without a nested tab bar.

## Capture and accuracy

- **Metadata** (default) stores invocation metadata, content kinds, category totals, tool names and provider usage, but not prompt text, tool arguments/results, schemas or their fingerprints.
- **Full context** is explicit and prospective. It may contain private prompts, secrets and tool outputs. It is stored only in memory and can be removed with **Clear captured content**. A new/reset conversation clears the store and returns capture to Metadata.
- **Off** stops capturing future calls without affecting Trace.
- The capture boundary is `Microsoft.Extensions.AI.IChatClient`. The OpenAI-compatible adapter may serialize or transform the request after this boundary. The inspector does **not** claim to show wire-exact HTTP JSON.
- Segment sizes are **rough character-count / 4 estimates**, not model-specific tokenizer results. Provider-reported input/output/cached/reasoning counts describe a **whole invocation** and are never distributed artificially over segments.
- Unknown-size typed contents (image, audio, binary or opaque content) are recorded as Unknown/Partial; binary data is not embedded in the inspector. Tool definitions come only from the observed `ChatOptions.Tools`.
- Categories are mutually exclusive. A tool result in conversation history is classified as **ToolResults**, not counted a second time in Conversation.
- A smaller next input is not proof of compaction. The inspector does not infer a compaction event merely from bar sizes. Confirmed compaction event markers remain dependent on an observable Harness signal.
- Linkage to a Trace chat span requires the exact trace/span ID to be present in the recorded run; otherwise the link remains Pending/Unavailable and navigation is disabled.

## Operational behavior

The store is scoped to the Blazor circuit. Defaults: 20 runs, 250 calls per run, 2000 segments per call, 64 MiB total retained content, 256 KiB maximum per blob. Duplicate full-content blobs are shared using SHA-256 and reference counts. Hitting a limit marks a truncated snapshot instead of failing the model request.

Background agents and separately instantiated summarizer clients are attributed to the agent that created them. Summarization using a separate model client is marked `compaction`. When summarization shares the original primary model client, the boundary alone cannot prove whether an invocation belongs to summarization and it keeps the primary purpose. No tool-calling or history logic is replaced. Workflows using the same factory are captured; routes without a direct Trace run show their calls under **Unlinked calls**. The tool does not reconstruct old content from saved chats.

## Testing

The `ContextCaptureChatClientTests` suite uses deterministic `IChatClient` fakes to check streaming and non-streaming transparency, prospective privacy, token usage, concurrent scope isolation, truncation and failure. Use:

```sh
dotnet build OllamaChat.sln
dotnet test ChatClient.Tests/ChatClient.Tests.csproj --filter FullyQualifiedName~ContextCaptureChatClientTests
```

No external Ollama server is required for these tests.

## Current limitations

HTTP transport interception, provider-specific tokenizer accuracy, automatic context attribution to RAG/memory origins without metadata, and A/B invocation comparison are deliberately not included. Some hosted workflow routes do not expose a directly correlatable Trace run. Screenshots and real-model smoke tests require a running OllamaChat session and were not captured by the headless unit-test runner.

## Known baseline test failures

At original `main` commit `a3416075fefd990b77db06a12ecec436e44cb666`, three parameterized cases of `UnifiedAgentRuntimeChatSessionServiceTests.SendAsync_CompletedMessageReplacesStreamWithSameRuntimeMessageId` fail because the final assistant content retains a partial/whitespace stream. These failures were reproduced on the untouched source in GitHub Actions run [41655067632](https://github.com/DimonSmart/OllamaChat/actions/runs/41655067632). The new CI workflow runs these cases separately as visible non-blocking failures; all other project tests remain blocking. No legacy streaming runtime behavior was changed to conceal this unrelated problem.
