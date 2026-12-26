# Dot: a persistent personal coordinator

Choose the shipped **Dot** Saved Agent when starting a chat. Use a tool-capable model with configured context-window and output limits, and keep Saved Chats auto-save enabled.

Ask Dot about a subject, for example:

1. "For project Cedar, remember the deployment color COBALT-37."
2. While Cedar is working, ask "For project Nimbus, remember release label ORCHID-52."
3. Later, ask "Returning to Cedar, what deployment color did we choose?"

Dot derives its topic catalog from its actual children in the Chats tree. It creates a new topic when necessary and reopens existing saved topics on demand. Topic agents use the standard model, tools, approval policies and native File Memory. They can update the routing description and maintain Markdown knowledge chapters. Inspect or clear their memory using the existing Session Inspector. A topic can schedule external checks and report a meaningful update back to its Dot.

Dot's root chat remains available while topics work independently. Task acceptance and results are stored locally with original IDs; the host delivers them through the ordinary chat runtime when the root becomes idle. The app must remain running for background work. On restart queued tasks resume; uncertain interrupted work is reported rather than repeated. Completed topic answers and user-visible chat history are retained.

The agent manages note consolidation; this is not a guarantee of perfect recall. A sufficiently capable tool-calling model matters. Native compaction, not the UI transcript, determines the model history. No separate topic registry or vector index is required. Optional [Dreaming](dreaming.md) adds background episode archiving and local vector search to saved direct-agent chats, including Dot and its topics.

## Local-model experiment

Opt-in test using the real runtime (not a mock LLM):

```bash
export OLLAMACHAT_DOT_TEST_URL=http://localhost:11434/v1
export OLLAMACHAT_DOT_TEST_MODEL=qwen3:4b
dotnet build ChatClient.Tests
dotnet ChatClient.Tests/bin/Debug/net10.0/ChatClient.Tests.dll -class "*DotLiveTests"
```

The test creates isolated temporary application storage, delegates two distinct facts, closes/reopens a topic and the root, checks that the original topic is reused, and verifies a native memory file contains the remembered fact. It requires a local OpenAI-compatible endpoint and runs independently of the user's normal settings. Standard deterministic tests cover concurrent tasks and durable folder identity.

For a worked request journey and the distinction between the original transcript, UI and model context, see [Dot and Dreaming: developer notes (Russian)](dot-and-dreaming-article.md).
