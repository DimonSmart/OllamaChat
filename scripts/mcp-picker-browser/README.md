# Browser verification of MCP bindings

The smoke scenario exercises the real agent-template picker with 20 independent stdio MCP registrations, one returning 50 tools and another reporting a discovery error. It uses no real MCP services or model inference. The test registry and user data are isolated from the normal application storage.

Run from repository root (Linux with .NET 10 SDK, Python 3, Node.js):

```bash
export OLLAMACHAT_STORAGE_ROOT="$(mktemp -d)"
python3 scripts/mcp-picker-browser/fixture.py seed "$OLLAMACHAT_STORAGE_ROOT"
dotnet run --project ChatClient.Api --launch-profile backend
```

With the same storage-root environment variable in another terminal:

```bash
cd scripts/mcp-picker-browser
npm install --no-package-lock
npx playwright install chromium
npm test
```

The test saves desktop/dark and narrow/light screenshots under the Playwright test-results directory. The dedicated browser job in the existing regression workflow uploads these artifacts along with the application log. No production registry files or user data are edited.
