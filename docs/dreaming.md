# Dreaming: episodic memory

Enable **Application Settings → Chat History → Dreaming**, with automatic saving enabled. Set **Dreaming inactivity (minutes)** to choose the minimum pause after a conversation (15 minutes by default, from 1 to 1440). Reopen an existing direct-agent chat after enabling. Dreaming uses its selected model in the background, so only enable it for models you trust with the saved conversation. It uses the same pinned local multilingual E5-small model cache as Knowledge Stores, with the same download policy.

After that pause the worker periodically looks for eligible idle chats, identifies completed older discussions, writes Markdown and builds a per-chat index. One memory can include multiple nonconsecutive complete user turns, with exclusive ownership of each archived message. A new turn restarts the inactivity interval; busy chats are not eligible, and a proposal is discarded if a turn arrives before publication. Renaming a chat does not restart the timer. Original chat messages and native session snapshots remain intact. Each contiguous fragment has its own Dreaming row (part number and fragment length); expanding a memory reveals its original fragments in place. Active turns, incomplete tool groups, GOTO histories, and unfinished ToDot work are not collapsed. Ordinary Harness compaction still applies. The two read-only functions `search_memories` and `read_memory` retrieve prior facts and evidence scoped to this chat. ToDot can declare an explicit recall task using `delegate_topic(recallMemory: true)`; the topic then selects `search_memories` on the first model call when the archive is available, before answering. Ordinary new work remains on-demand. No vector service or Ollama embedding model is needed. The first release is for direct saved agents, including ToDot and its topics; workflows are unchanged.

Run the optional real-model experiment:

```bash
export OLLAMACHAT_DREAMING_TEST_URL=http://localhost:11434/v1
export OLLAMACHAT_DREAMING_TEST_MODEL=qwen3:4b
# Optional predownloaded embedded E5 directory:
# export OLLAMACHAT_DREAMING_EMBEDDING_DIR=/path/to/e5

dotnet build ChatClient.Tests
dotnet ChatClient.Tests/bin/Debug/net10.0/ChatClient.Tests.dll -class "*DreamingLiveTests"
```

The opt-in experiments use a one-minute inactivity threshold rather than the production default. The first experiment creates a separate test application and thirty visible messages, runs consolidation, closes and restores the saved agent, and verifies that the first model request lacks the randomly generated answer. The model must call the actual search tool, receive the fact in a tool result, and return it. It also checks chat isolation, persisted index and deletion.

For the detailed episode lifecycle, projection example, and proposed lazy transcript loading, see [ToDot and Dreaming: developer notes (Russian)](todot-and-dreaming-article.md).

The combined experiment exercises the seeded ToDot, real routing and multiple topic histories, with the same embedded E5 index:

```bash
export OLLAMACHAT_TODOT_TEST_URL=http://localhost:11434/v1
export OLLAMACHAT_TODOT_TEST_MODEL=qwen3:4b
dotnet ChatClient.Tests/bin/Debug/net10.0/ChatClient.Tests.dll -class "*ToDotDreamingLiveTests"
```

It uses three topics, adds short interleaved discussions in two of them, waits for the real idle worker, and verifies the isolated indexes and recall routed through the root. The optional test can take minutes on CPU.

To retain the synthetic checkpoint of a multi-topic experiment (even if one topic fails to classify), set `OLLAMACHAT_TODOT_TEST_RECALL_FIXTURE_OUT` to a new/empty directory. Resume it with `OLLAMACHAT_TODOT_TEST_RECALL_FIXTURE` and run `dotnet ChatClient.Tests/bin/Debug/net10.0/ChatClient.Tests.dll -class "*ToDotDreamingRecallResumeTests"`. This copies only the generated fixture into isolated test storage, restores the actual ToDot and FigVam sessions and verifies explicit recall. Use the same local model; `OLLAMACHAT_TODOT_TEST_URL` can override its loopback endpoint. Do not copy real user chats into the fixture. The full multi-topic experiment remains strict; a successful resume is a separate recall result, not a pass of a failed full run.
