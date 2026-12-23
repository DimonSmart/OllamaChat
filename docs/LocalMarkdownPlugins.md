# Agent Plugins and local Markdown plugins

OllamaChat installs portable [Agent Plugins 1.0.0/1.1.0](https://agent-plugins.org/)
Skills packages from public GitHub repositories. It also connects existing local
portable or Codex plugin directories without copying them. Only Skills and
passive resources are supported; hooks and bundled MCP connections are not
activated, and package scripts are not executed by the installer.

## Install from GitHub

1. Open **Plugins**. Enter a repository (`owner/name` or its HTTPS GitHub URL)
   and optionally a Git ref, or paste a direct GitHub package tree link.
2. Select **Find plugins**. The app downloads and validates the repository archive,
   lists portable packages (root `plugin.json`, schema 1.0.0 or 1.1.0) and their Skills.
3. Choose **Install** for the package you want, then select it in a Skills Provider
   Profile and assign that profile to a Saved Agent.
4. Start a new session. The installed package is loaded by the native Agent
   Framework Skills provider, not copied into the system prompt. Its resource scan
   supports nested text templates up to 16 directory levels; package script calls
   are not exposed.

Example: `https://github.com/DimonSmart/Intent-Driven-Development/tree/marketplace/plugins/agent-plugins/idd-intent`.
Use the branch `marketplace` if entering the repository root instead. Factory
can also be installed, but installing its Skills does not add native nested
agent orchestration, nor enforce IDD-specific invocation/exposure metadata.

The registry stores the source repository, Git ref, package path, and content
hash. Update a managed plugin explicitly using its refresh action; updates
retain its ID and current enabled state. Older snapshots remain available to
active sessions; the installer does not clean them automatically. Removing a
registration disables it for new sessions without deleting its files. Managed
packages are stored under `UserData/plugin-packages` (configurable via
`LocalMarkdownPlugins:PackagesDirectory`). Downloaded files are not executed.

## Connect an existing folder

The legacy Codex Markdown plugin format remains supported:

Expected tree:

    idd-intent/
      .codex-plugin/plugin.json
      skills/idd-help/SKILL.md
      skills/idd-help/references/methodology.md
      idd-plugin.json

The Codex manifest contains name, version, description, and skills string
properties (skills normally points to ./skills/). Additional fields are ignored.
The skills directory must remain inside the registered plugin root.
The extra idd-plugin.json file is ignored. Native Agent Framework Skill
sources resolve passive references on demand without copying files.

## Setup for a local Codex package

1. In the Intent-Driven-Development checkout, generate the Codex package:

       dotnet run --project tools/generate/Generate.csproj -- --version 0.0.0

2. Open Plugins in OllamaChat and register the absolute directory
   artifacts/marketplace/plugins/codex/idd-intent (not the marketplace root).
3. Open Skills Profiles and select idd-intent in Local Markdown plugins.
   Existing directory sources can remain selected.
4. Attach the profile to a Saved Agent using a function-calling-capable model.
   Start a new chat to load the selected set of Skills.

Registrations are persisted in UserData/local_markdown_plugins.json (override
with LocalMarkdownPlugins:FilePath); profiles retain their existing data file.
Disabled or removed registrations do not contribute Skills to new sessions.
Already-running sessions retain their stable cached source. Missing directories,
bad manifests, invalid Skills, and conflicts are session diagnostics, not
fatal errors for other Skills.

Existing direct sources take precedence over plugin Skills. When selected
plugins have the same manifest name, the first selected one wins. Duplicate
Skill names use the same first-wins discovery behavior as existing sources.
Plugin Markdown is not concatenated into the system prompt.

## Live local LLM smoke test

Requires local Ollama, a Saved Agent configured with a function-calling-capable
local model, and an enabled idd-intent plugin selected in its Skills Profile.

Run from the OllamaChat checkout:

    pwsh ./scripts/Smoke-IddMarkdownPlugin.ps1 -Agent "YOUR_SAVED_AGENT" -Workspace "/path/to/workspace"

This invokes the real OllamaChat headless CLI. Additionally run the same prompt
in the GUI and inspect the Harness trace. Confirm that idd-help is loaded and
references/methodology.md is read by native Skills tools. A plausible answer
alone does not prove skill/resource loading, so trace inspection is mandatory.

Disable idd-intent, start a fresh session and verify idd-help is absent.
Re-enable, start another fresh session and verify it returns. A profile
containing only existing file sources must continue working unchanged.
No new File Access or Shell permissions are necessary for passive skill reads.
