# Demonstration agents

The shipped catalog is intentionally small. It demonstrates different runtime capabilities rather than offering dozens of near-identical instruction-only assistants.

| Group | Templates | Demonstrates |
| --- | --- | --- |
| General | Default Assistant | Ordinary chat with persistent User Profile |
| Programming | C# Code Assistant, README Writer | Docker shell, File Access, verification and native Background Agent delegation |
| Philosophers | Immanuel Kant, Friedrich Nietzsche, Diogenes, Socrates, Niccolò Machiavelli | Different conversational voices and a dramatic autonomous debate |
| Demos/Factory | Coordinator, Planner, Worker, Reviewer | Task isolation, shared workspace artifacts, planning, review and correction |

The C# assistant enables shell execution and a C# File Access profile. At launch select a workspace; the default seeded Docker profile is **.NET 10 Small**. The Linux container sees the project at `/workspace`. No machine-specific project path or external executable is required in the template. The README writer has narrower permissions and is a distinct native Background Agent, not a second C# coding assistant.

The Philosopher Battle workflow keeps Kant and Nietzsche (stable agent IDs). Socrates questions assumptions, Diogenes punctures pretension, and Machiavelli tests ideals against incentives. All portrayals are fictional performances, not historical quotations. Ordinary debates no longer instruct the personas to repeatedly hedge or summarize neutrally.

## Built-in MCP servers

Keep the seven distinct in-process capabilities: Web, Time, Math, User Profile, Workflow State, Chat Management, and User Interaction. Workflow State is used by shipped workflows; Chat Management demonstrates inter-chat orchestration; User Interaction demonstrates elicitation. The others demonstrate ordinary retrieval, computation and explicit preferences. They use the same MCP connection mechanism as external tools. The Default Assistant ships with `profile_get_all` and `profile_set` enabled; other agents select tools explicitly. A clean install does not register uninstalled external executables or remote MCP endpoints. Existing external registrations remain user configuration.

The Default Assistant reads the profile once per new conversation. Explicit self-introductions and profile updates persist in the existing local JSON file; the user may remove the binding.

## Existing installations

The catalog refresh upgrades exact prior unmodified C#, philosopher and Factory Demo definitions and removes only exact retired demonstration definitions which do not have a known dependency from a background agent, saved workflow, scheduled task or saved chat. Edited or referenced old templates remain available. Restore Built-ins restores the shipped definitions, not arbitrary custom agents. Existing native saved chat snapshots may reject resumption if their retained agent's configuration changes, as usual.

## From Factory Demo to the real IDD Factory

The four current roles use Microsoft Agent Framework Harness Background Agents and an observable `.factory-demo/` run record. The coordinator asks the Planner for bounded task contracts, issues one task to the Worker, and requests independent review before completion. The demo now explicitly respects current IDD product intents and engineering rules when present, and does not silently rewrite them.

This is not the full [Intent-Driven Development Factory](https://github.com/DimonSmart/Intent-Driven-Development/blob/main/docs/factory-workflow.md). Its current canonical protocol uses a thin Supervisor, fresh Root per batch, fresh Planner and Workers, durable `.idd/factory/current/` checkpoints, owner workflows and final verification. The existing Harness Background Agent capability intentionally does not recursively expose child agents of a child, so embedding the canonical prompts verbatim would imply unsupported orchestration.

A practical next step is a native OllamaChat host adapter for the canonical IDD skills:

1. Load the published IDD canonical skills from a known installed version (the public `idd-factory-run` and internal `idd-internal-factory-root`, `idd-internal-factory-planner`, `idd-internal-factory-worker`) instead of maintaining copied prompt text. Canonical source lives in [src/canonical/factory](https://github.com/DimonSmart/Intent-Driven-Development/tree/main/src/canonical/factory).
2. Use Chat Management MCP for fresh independent sessions (Supervisor → Root → Planner/Worker), explicit workspace/sandbox binding, and correlated run IDs with blocking/event-driven waits. Ordinary chat creation already supports separate sessions, workspace and sandbox; per-role model/effort override and fresh generic skill execution still need a clear contract.
3. Preserve the canonical IDD directory, role contracts and terminal statuses, including owner authorization, checkpoint verification, read-only Planner policy and archive/recovery. Add tests against a real IDD project before replacing the current demo.

Keep the existing demo as a simple Harness laboratory until the adapter is verified. Do not maintain a second divergent production Factory protocol.
