# ToDot: a persistent personal coordinator

Choose the shipped **ToDot** Saved Agent when starting a chat. Use a tool-capable model with configured context-window and output limits, and keep Saved Chats auto-save enabled.

Ask ToDot about a subject, for example:

1. "For project Cedar, remember the deployment color COBALT-37."
2. While Cedar is working, ask "For project Nimbus, remember release label ORCHID-52."
3. Later, ask "Returning to Cedar, what deployment color did we choose?"

ToDot derives its topic catalog from its actual children in the Chats tree. It creates a new topic when necessary and reopens existing saved topics on demand. Topic agents use the standard model, tools, approval policies and native File Memory. They can update the routing description and maintain Markdown knowledge chapters. Inspect or clear their memory using the existing Session Inspector. A topic can schedule external checks and report a meaningful update back to its ToDot.

ToDot's root chat remains available while topics work independently. Task acceptance and results are stored locally with original IDs; the host delivers them through the ordinary chat runtime when the root becomes idle. The app must remain running for background work. On restart queued tasks resume; uncertain interrupted work is reported rather than repeated. Completed topic answers and user-visible chat history are retained.

Existing saved Dot conversations are recognized by their stable IDs and keep their original history, archives and queued work after the name change. The agent manages note consolidation; this is not a guarantee of perfect recall. A sufficiently capable tool-calling model matters. Native compaction, not the UI transcript, determines the model history. No separate topic registry or vector index is required. Optional [Dreaming](dreaming.md) adds background episode archiving and local vector search to saved direct-agent chats, including ToDot and its topics.

## Delegate repository work to a configured agent

The default Topic Agent uses native file memory, `describe_topic` and `ask_user` for genuinely blocking questions; ordinary replies go to the coordinator automatically, without a reporting tool. Existing configured topic templates and sessions keep their capabilities. The default Topic Agent works with its own notes; it cannot clone or inspect a repository unless it has suitable tools. To give ToDot a coding specialist:

1. In **Agents**, prepare a saved coding template with **Enable shell in sandbox** and its own **Default sandbox profile**, or the necessary repository MCP tools. Manual launch can override the default.
2. In **Application Settings → ToDot**, add that template to the allowed topic agents. Workspace-enabled topics automatically use the existing **Application Settings → Workspaces → Workspaces root**; no separate ToDot path is needed. For a public `git clone`, configure that agent with a Docker profile with network `bridge` and a compatible container user; the base directory permissions must allow the sandbox user to write.
3. Save settings, then ask ToDot to inspect a repository. It sees the allowed agent names and capabilities and uses `delegate_topic(topic, request, agentId)` for a new specialized topic. The request should carry the exact repository owner/name or URL even when it was identified in an earlier turn.

New topics receive distinct generated subdirectories of the application Workspaces root. ToDot cannot supply an arbitrary path or sandbox profile. Different templates can use different default profiles. A shell-enabled agent without a configured default profile cannot be delegated to until it is configured. Existing topics retain their template, model, tools and launch resources; if the same subject now needs another template, use a distinct topic title. A specialized topic also receives the standard topic memory and routing tools. Shell and other sensitive operations still require the normal approvals in the topic chat; the parent does not grant them automatically.

## Local-model experiment

Opt-in test using the real runtime (not a mock LLM):

```bash
export OLLAMACHAT_TODOT_TEST_URL=http://localhost:11434/v1
export OLLAMACHAT_TODOT_TEST_MODEL=qwen3:4b
dotnet build ChatClient.Tests
dotnet ChatClient.Tests/bin/Debug/net10.0/ChatClient.Tests.dll -class "*ToDotLiveTests"
```

The test creates isolated temporary application storage, delegates two distinct facts, closes/reopens a topic and the root, checks that the original topic is reused, and verifies a native memory file contains the remembered fact. It requires a local OpenAI-compatible endpoint and runs independently of the user's normal settings. Standard deterministic tests cover concurrent tasks and durable folder identity.

To exercise an actual public repository clone, also set `OLLAMACHAT_TODOT_DOCKER_TEST=1` with a running Docker engine and a tool-capable local model. The opt-in `ToDotDelegatesRepositoryCloneToASavedCodingTemplate` test uses fresh temporary storage, verifies the physical cloned repository and README, and approves shell only in the isolated test.

For a worked request journey and the distinction between the original transcript, UI and model context, see [ToDot and Dreaming: developer notes (Russian)](todot-and-dreaming-article.md).

### Shared Docker workspace

In Application Settings → ToDot, select a shared Docker profile to let shell-enabled topics of the same ToDot use one container. Each topic has a stable generated subdirectory and its own persistent Bash session; shell working directory and environment changes do not affect sibling shells. Channels can run concurrently. Files are shared intentionally between these topics, not isolated from each other. Only the dedicated ToDot root is mounted, never the entire base or other ToDots. The container is started on demand and released after the last open topic closes; host-backed files survive reopening. Existing isolated topics retain their paths; choose new topic titles to enter shared mode rather than silently moving repositories. Profile conflicts are rejected. The former ToDot-specific workspace selection is no longer used. Existing topic files and saved paths are not moved: if the previous base differs from the application Workspaces root, restore that root in Workspaces settings to reuse those topics, or create a new topic. Shared command auto-approval is a separate explicit opt-in.

The shared root also contains new File Access-only topics. The Shell tool and the native File Access tools address the same files, without an extra workspace setting. The runtime supplies the assigned directory to the model and starts Bash there. Shell variables `OLLAMACHAT_WORKSPACE_ROOT` and `OLLAMACHAT_WORKING_DIRECTORY` identify the mounted root (`/workspace`) and the stable topic directory. `file_access_ls` with no directory lists the topic's own folder; `file_access_read("notes.md")` reads its own file, and `file_access_ls("@workspace")` lists the shared root. For a sibling, use `@workspace/<topic-folder>/notes.md`. File Access's default does not change when the persistent shell runs `cd`. Explicit `@workspace` paths are still limited to this ToDot root; the native provider rejects absolute paths and parent segments. File Access policies and session approvals remain separate from shell auto-approval.
