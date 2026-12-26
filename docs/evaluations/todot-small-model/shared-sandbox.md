# Design proposal: one Docker environment per ToDot

Status: proposed, based on repository and Microsoft Agent Framework 1.29.0 source review. No application changes. No real Docker experiment was run in the current cloud environment (Docker not installed/available); the smoke-test plan below is the implementation gate. The apparent behavior of another product is inspiration, not evidence of its private implementation.

## Recommendation

Separate **environment ownership** from **agent specialization**. For a personal ToDot, use one lazily started Docker container as the default execution environment belonging to the persistent ToDot identity. Each shell-enabled topic receives its own stable project directory and **its own shell process** in that same container. Keep the saved specialist templates, their LLM, instructions, skill/MCP configuration and access policy. The root coordinator does not need its own shell tool; a topic without shell capabilities has no reason to launch a shell.

```text
ToDot (persistent identity, approved workspace and Docker profile)
  └── Shared container (one lifecycle)
      ├── /workspace/topics/<figvam-id>    ← FigVam shell session
      ├── /workspace/topics/<dslkit-id>    ← DslKit shell session
      ├── /workspace/topics/<other-id>     ← other shell-enabled topic
      └── /workspace/cache                ← optional shared package cache

Each topic: separate chat history, File Memory, Dreaming, model and task IDs.
```

A container is not a VM; it shares the host kernel. Use the same intended trust boundary, not the same implementation assumption.

## Current implementation and why it matters

As of #296, [ToDotRoutingPolicy](https://github.com/DimonSmart/OllamaChat/blob/c52ab9854c997b9afff2807244a58b30d43bf302/ChatClient.Api/Services/ToDot/ToDotRoutingPolicy.cs) chooses a permitted saved agent, takes its default sandbox profile and allocates a unique per-topic directory under the approved base workspace. [ChatSessionRuntimeBuilder](https://github.com/DimonSmart/OllamaChat/blob/c52ab9854c997b9afff2807244a58b30d43bf302/ChatClient.Api/Client/Services/Agentic/ChatSessionRuntimeBuilder.cs) starts a separate sandbox through the existing factory. [DockerSandboxProvider](https://github.com/DimonSmart/OllamaChat/blob/c52ab9854c997b9afff2807244a58b30d43bf302/ChatClient.Api/Services/Sandbox/DockerSandboxProvider.cs) mounts only that topic directory at /workspace, starts a named persistent container, and sets NuGet cache and home beneath that mount. [DockerSandbox](https://github.com/DimonSmart/OllamaChat/blob/c52ab9854c997b9afff2807244a58b30d43bf302/ChatClient.Api/Services/Sandbox/DockerSandbox.cs) serializes commands with a per-instance gate. Disposing a topic's SandboxSessionHandle disposes the physical sandbox.

This gives project-level filesystem separation and supports different images, resource budgets and network policies. It also makes every topic a separate computer-like environment: container lifecycle, package cache and coordination repeat. A topic that produces a file another topic needs cannot see the other topic's directory by default.

## Alternatives

| Design | Advantages | Costs |
|---|---|---|
| Current: a container per shell-enabled topic | Separate mounts, resources, images, failure domains | More lifecycle operations; duplicated caches; transferring files between topics |
| **Shared ToDot container, separate shell sessions and folders** | Simple product concept; warm SDK/tools/cache; easier shared artifacts; no container per chat | Shared filesystem/process/network trust boundary, image and total resource budget; failure/restart impacts all topics |
| Pool by image/profile | Supports several toolchains and shares compatible environments | Resource-pool identity and compatibility rules, scheduling and teardown complexity; avoid for now |

Do not share a single DockerSandbox or single persistent shell instance among topics. Its semaphore would serialize all their commands and its working directory and exported variables would leak across conversations. Separate sessions are essential even in a shared container.

## A small implementation using existing SDK primitives

The version-specific finding: MAF's [DockerShellExecutor](https://github.com/microsoft/agent-framework/blob/dotnet-1.29.0/dotnet/src/Microsoft.Agents.AI.Tools.Shell/DockerShellExecutor.cs) couples container startup/removal and persistent shell ownership. Calling InitializeAsync on a second executor with the same container name attempts to start a second container, and disposing an executor removes its container.

However, its own implementation launches a persistent shell with docker exec. The public [LocalShellExecutorOptions.ShellArgv](https://github.com/microsoft/agent-framework/blob/dotnet-1.29.0/dotnet/src/Microsoft.Agents.AI.Tools.Shell/LocalShellExecutorOptions.cs) provides a fixed executable and launch-time argument prefix; [ShellResolver](https://github.com/microsoft/agent-framework/blob/dotnet-1.29.0/dotnet/src/Microsoft.Agents.AI.Tools.Shell/ShellResolver.cs) treats an executable such as docker as a generic POSIX shell and passes the prefix through. Docker supports per-process working directory and environment via [docker exec](https://docs.docker.com/reference/cli/docker/container/exec/). This provides a plausible straightforward reuse with **no reflection and no custom persistent-shell protocol**:

```csharp
// Design sketch; validate this exact construction with real Docker.
var topicShell = new LocalShellExecutor(new LocalShellExecutorOptions
{
    ShellArgv = [approvedDockerBinary, "exec", "-i", "-w",
        topicContainerPath, ownedContainerName, "bash", "--noprofile", "--norc"],
    Mode = ShellMode.Persistent,
    DisableWorkingDirectoryResetOnEachCall = true,
    Timeout = approvedTimeout,
    MaxOutputBytes = approvedOutputLimit
});
```

All prefix values are derived from validated host configuration and persistent topic identity, never from model-supplied paths or shell launch arguments. Each agent receives the existing run_shell interface with its existing approval enforcement; do not expose a host-local executor or Docker management command to models. Test SDK timeout and cancellation semantics before treating this as production-ready. Per-command stateless docker exec is a possible fallback but changes the established cd/export behavior. Prefer the native persistent executor per conversation.

1. Add a scoped ToDot environment manager, keyed by saved root identity and its storage root. Reuse DockerSandboxProvider/factory for one owner container with a ToDot-only workspace mount; a topic acquires a shell lease, not ownership of the container. Continue using the per-topic ISandbox/session abstraction as a lightweight adapter for that lease and its workspace identity. Serialize container starting/stopping with one lifecycle lock, but retain independent per-topic command gates. This is a resource ownership refactor, not a new task system.
2. Move the ToDot execution profile selection to Application Settings → ToDot, together with its approved workspace. The saved agent template still determines shell enablement, MCP tools, model and instructions. Ordinary standalone agent chats retain their configured per-agent sandbox. Show inherited environment in the topic UI. If an explicitly required specialist environment is incompatible, report configuration conflict or have the user choose a separate ordinary sandbox; no silent profile escalation and no automatic pool.
3. Create a stable dot-specific subdirectory under the configured host base; bind-mount only that subtree. Per-topic project directories and an optional common package cache live beneath it. Reuse topic identity on restore, keep original files on the host. Existing topic workspaces require an explicit migration plan with validated paths/IDs; do not mount the entire historical base or silently move dirty working copies to achieve sharing.
4. Start once on the first relevant use. Closing/canceling a child releases that child's shell only. Stop/recreate the owner only when no active work remains, on explicit ToDot stop/profile change or configured inactivity; persist the workspace and recreate a shell at its topic directory after restart. Recover the shared environment explicitly if it fails. Never automatically replay uncertain external shell operations.

## Trust boundary and controls

A working directory is **not** a filesystem sandbox. A shell in a shared container may access sibling project directories when permissions allow; shared home/cache can also be modified by another topic. The container is a single trust domain for the owner and selected agents. This is useful for deliberate collaboration, but unlike the current mutually isolated mounts it must be made explicit. Do not mount the Docker socket, host home, host credentials or unrelated workspace directories. Do not place specialist MCP tokens into the common container environment. Retain the approved non-root user, read-only root and resource/network limits, and keep scoped File Memory outside this mechanism. Resource limits apply to the **whole container** ([Docker resource constraints](https://docs.docker.com/engine/containers/resource_constraints/)); set appropriate total CPU/memory, and test two concurrent builds. Shared bind mounts directly affect approved host files ([Docker bind mounts](https://docs.docker.com/engine/storage/bind-mounts/)).

Existing auto-approval for an isolated project sandbox must not silently authorize the broader shared filesystem. Make the shared scope and auto-approval visible in ToDot settings; untrusted or isolated work uses an explicitly separate environment. Avoid parallel writes to the same checkout; separate folders by default and use deliberate artifact sharing. Do not build fake per-directory security with string matching or shell command filters.

## Acceptance experiment before implementation decision

Run locally on a real Docker host with a disposable ToDot workspace; two shell-enabled saved agents and an ordinary no-shell topic. Use simple harmless tasks to test the orchestration rather than model coding skills.

- Two agents create separate files in different project folders and run commands concurrently: same physical container ID, different initial pwd, distinct shell exports. Change directory in A; B unaffected. Ask B to read a deliberately shared report from A using the explicit shared directory. Record elapsed command/startup time and container count vs the current design.
- Cancel or time out A during its own task, and verify B continues and persists its output. Close and reopen A while B runs. Verify its shell begins in its own folder and the files remain. Verify no leftover detached task survives unaccounted; do not use docker rm -f to cancel an individual topic. Recreate owner after controlled failure/idle stop and verify persisted folders and unchanged task IDs.
- Compare cold and warm package restore/builds with the same configured resources; measure shared cache hits, total CPU/RAM limits, total container startup time. These benefits are hypotheses until measured.
- Confirm a distinct ToDot cannot read this one's directory, no access to unrelated host directories or credentials, no network/privilege widening when choosing a specialist. Test wrong profile, wrong folder, symlink, simultaneous first acquisition, and dispose/restart failures.
- Verify ordinary agent chats still use their own configured sandbox and generic non-shell topics do not start a container.

**Verdict:** this is a good next simplification for the personal ToDot. Prefer one shared execution environment and distinct shell sessions, with a clear trust boundary. It is not a one-line change because lifecycle ownership and per-topic mounts are coupled today. Scope is moderate and concentrated (settings, routing/startup, sandbox owner/leases, restore/dispose and tests); no changes to the task queue, memory, Dreaming or LLM tools are required. First validate the SDK-based two-shell prototype on real Docker, then implement the small lifecycle refactor if the measured behavior is sound. Keep the previous routing/compaction fixes independent; no code changes or merge were requested for this proposal.
