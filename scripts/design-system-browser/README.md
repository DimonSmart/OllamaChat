# Design system browser verification

The PR workflow builds the exact PR base and head independently, seeds identical isolated data and runs the same Playwright scenarios on the real application. It captures dark/light screenshots at 1920×1080, 1280×800, 768×1024 and 390×844, along with viewport and computed-style metrics. The mock HTTP server implements the local Ollama discovery and OpenAI-compatible chat endpoints; the stdio MCP fixture provides deterministic tools, discovery errors and tool results. No real LLM inference or user storage is required.

The workflow publishes `visual-before`, `visual-after`, and `visual-comparison` artifacts. The comparison reports changed pixel percentages and difference images; inspect the original pairs to determine whether differences are intended. There is no automatic baseline update. The baseline records metrics; the new revision enforces viewport, picker and focus contracts. Existing MCP interaction tests remain a separate required check.

For local verification from the repository root:

```bash
export OLLAMACHAT_STORAGE_ROOT="$(mktemp -d)"
python3 scripts/design-system-browser/fixture.py seed "$OLLAMACHAT_STORAGE_ROOT"
python3 scripts/design-system-browser/fixture.py serve &
dotnet run --project ChatClient.Api --launch-profile backend
```

In a second terminal:

```bash
cd scripts/design-system-browser
npm install --no-package-lock
npx playwright install chromium
VISUAL_REVISION=after npm test
```

Set `VISUAL_EVIDENCE_DIR` to an absolute output directory and run against a checkout of the baseline with `VISUAL_REVISION=before` to record baseline metrics without asserting the new CSS tokens. Inspect screenshots and JSON metrics. The fixture data is disposable.

Navigation evidence includes matching `navigation-default` and `navigation-expanded` images at the four standard sizes in both themes. The flat baseline has no expansion controls, so both baseline images intentionally show the old menu. The head additionally verifies all twenty destinations, independent groups, keyboard activation, browser-local state, history, chat aliases, and session continuity. The offline test exercises the actual navigation links with the LLM fixture stopped.

## Autonomous chat verification

The autonomy fixture exposes only a local deterministic model and enables Chat Context and Scheduled Tasks MCP in an isolated Default Assistant. It drives actual `mark`, `schedule` and `rewind` calls, then verifies a manual wakeup and a subsequent real one-minute Quartz firing on the same saved chat. The run is not a real LLM benchmark.

Use the same isolated host setup above, replacing both fixture commands with:

```bash
python3 scripts/design-system-browser/autonomy-fixture.py seed "$OLLAMACHAT_STORAGE_ROOT"
python3 scripts/design-system-browser/autonomy-fixture.py serve &
```

With the application running, execute `npm run test:autonomy` in this directory.

### Live MCP Registry smoke

Seed an isolated storage root with `python registry-fixture.py seed <root>` and run the fixture model with `python registry-fixture.py serve`. Start the app using that storage root, then run `npm run test:registry`. The test uses the real public MCP Registry and Microsoft Learn MCP with a deterministic local model. It declines the GitHub token dialog (no actual credential is needed), confirms the Microsoft Learn connection, and calls its documentation tool from the same chat.

## Memory browser evidence

Use an isolated generated `ToDotDreamingLiveTests` checkpoint exported with
`OLLAMACHAT_TODOT_TEST_RECALL_FIXTURE_OUT`. Start the actual backend with a separate
empty `Chats` directory and the fixture's test `UserData` (adjust
`savedChats.storageRoot` and the loopback model port to that isolated root).
The following script replays the **real** pre-sleep transcript and the actual
published Markdown/SQLite archive into that separate app root:

```bash
MEMORY_VISUAL_FIXTURE=/path/to/generated-fixture \
MEMORY_VISUAL_STORAGE=/path/to/isolated-app-root \
MEMORY_LLAMA_SERVER=/path/to/llama-server \
MEMORY_LLAMA_MODEL=/path/to/qwen3-1.7b-q4_k_m.gguf \
VISUAL_EVIDENCE_DIR=/path/to/screenshots \
node scripts/design-system-browser/memory-evidence.cjs
```

The optional model server is started on loopback port 18120 after the memory
view is verified; adjust the fixture copy's local LLM server to that port.
The script refuses to run on non-synthetic fixtures or an existing chat
directory. It exercises empty, original, archived map, linked timeline,
responsive width, jump-to-original, and collapsed/expanded routing metadata states. It also checks the common 40px height for Memory controls at desktop, tablet and phone widths, all 13 CRUD toolbars and the Knowledge action rows.
