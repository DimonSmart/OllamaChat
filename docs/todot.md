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

1. In **Agents**, prepare a saved coding template with **Enable shell in sandbox**, or the necessary repository MCP tools. Its standalone Docker profile remains available for an ordinary chat.
2. In **Application Settings → ToDot**, configure defaults for allowed templates and Docker. At ToDot launch, expand **ToDot execution** to select the actual allowed specialists and Docker profile. Workspace base comes from **Application Settings → Workspaces → Workspaces root**. Use a Docker profile with network `bridge` for a public clone, and a container user that can write the base directory.
3. Ask ToDot to inspect a repository. It sees the permitted agent names and capabilities and calls `delegate_topic(topic, request, agentId)`. The host acknowledgement names the specialist and assigned workspace. The request should carry the exact repository owner/name or URL.

Each new ToDot owns a generated root with a shared folder and a different subfolder for each workspace-enabled topic. Its launch configuration is persisted with the chat; changing defaults does not retarget an existing ToDot. Standalone template workspace and Docker defaults are overridden inside ToDot. Without a ToDot Docker profile, shell-enabled specialists cannot start. Existing isolated topic files are not moved; choose a fresh topic in the owned root. Existing topics retain their template, model and tools. Shell and sensitive operations retain their normal approvals. Use `cancel_todot_task(taskId)` for an outstanding request: this does not close the topic or undo effects.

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

Each ToDot with a selected Docker profile owns one container on demand. Only the dedicated ToDot root is mounted, never the entire base or other ToDots. Each topic has its own persistent Bash session; shell cwd and environment changes are independent, and files are shared intentionally. The last open shell topic releases the container without losing host-backed files. Existing isolated topics can be inspected without moving them, but new delegated work uses the owned root. Shared command auto-approval remains a separate explicit application setting. The root coordinator does not need its own shell process.

The shared root also contains new File Access-only topics. The Shell tool and the native File Access tools address the same files, without an extra workspace setting. The runtime supplies the assigned directory to the model and starts Bash there. Shell variables `OLLAMACHAT_WORKSPACE_ROOT` and `OLLAMACHAT_WORKING_DIRECTORY` identify the mounted root (`/workspace`) and the stable topic directory. `file_access_ls` with no directory lists the topic's own folder; `file_access_read("notes.md")` reads its own file, and `file_access_ls("@workspace")` lists the shared root. For a sibling, use `@workspace/<topic-folder>/notes.md`. File Access's default does not change when the persistent shell runs `cd`. Explicit `@workspace` paths are still limited to this ToDot root; the native provider rejects absolute paths and parent segments. File Access policies and session approvals remain separate from shell auto-approval.
