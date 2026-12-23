"""Isolated UI fixtures: real app, deterministic local Ollama/OpenAI and MCP transports."""
import json
import sys
import time
import uuid
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "mcp-picker-browser"))
from fixture import seed as seed_mcp

MODEL = "visual-model-with-a-long-technical-name-for-responsive-layout:latest"
MARKDOWN = """# Design system sample

A paragraph with **bold text**, `inline_code` and [a link](https://example.com).

- First item
  - Nested item
- Another item

1. Ordered item
2. Second item

> A quotation with readable contrast.

| Tool | State |
| --- | --- |
| demo | Success |

```csharp
var longIdentifierForVisualVerification = "a long line of source code that can scroll within the code block without widening the page";
```

- [x] Completed
- [ ] Pending
"""

def seed(root):
    seed_mcp(root)
    data = Path(root) / "UserData"
    server_id = str(uuid.uuid5(uuid.NAMESPACE_URL, "Demo Ollama"))
    (data / "user_settings.json").write_text(json.dumps({
        "defaultModel": {"ServerId": server_id, "ModelName": MODEL},
        "userName": "Developer", "agentName": "Assistant",
        "voiceInput": {"IsEnabled": False},
        "savedChats": {"autoSaveEnabled": True, "storageRoot": str(Path(root).resolve() / "Chats")},
        "workspacesRoot": str(Path(root).resolve() / "Workspaces")
    }), encoding="utf-8")
    # Match the persisted domain contract (nested record fields are PascalCase).
    # Streaming exercises deliberately take longer than the MCP-only fixture timeout.
    llm_file = data / "llm_servers.json"
    llm_servers = json.loads(llm_file.read_text(encoding="utf-8"))
    for server in llm_servers:
        server["HttpTimeoutSeconds"] = 60
    llm_file.write_text(json.dumps(llm_servers), encoding="utf-8")
    servers_file = data / "mcp_servers.json"
    servers = json.loads(servers_file.read_text(encoding="utf-8"))
    long_server = dict(servers[0])
    long_server.update({
        "Id": str(uuid.uuid5(uuid.NAMESPACE_URL, "Long MCP visual fixture")),
        "Name": "A very long MCP server name for testing truncation and responsive controls " * 2,
        "Arguments": [servers[0]["Arguments"][0], "server", "21", servers[0]["Arguments"][3]]
    })
    servers.append(long_server)
    servers_file.write_text(json.dumps(servers), encoding="utf-8")

class Handler(BaseHTTPRequestHandler):
    def json_response(self, value, status=200):
        body = json.dumps(value).encode()
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        if self.path == "/api/tags":
            self.json_response({"models": [{
                "name": MODEL, "model": MODEL, "modified_at": "2026-01-01T00:00:00Z",
                "size": 123456, "digest": "fixture",
                "details": {"family": "tools", "families": ["tools"], "parameter_size": "1B", "quantization_level": "Q4"}
            }]})
        elif self.path == "/api/version":
            self.json_response({"version": "0.15.0"})
        elif self.path == "/v1/models":
            self.json_response({"object": "list", "data": [{"id": MODEL, "object": "model", "created": 1, "owned_by": "fixture"}]})
        else:
            self.json_response({"error": "Unsupported fixture GET"}, 404)

    def do_POST(self):
        request = json.loads(self.rfile.read(int(self.headers.get("Content-Length", "0"))) or b"{}")
        if self.path == "/api/show":
            self.json_response({"capabilities": ["completion", "tools"], "model_info": {"general.architecture": "llama", "llama.context_length": 32768}})
        elif self.path == "/v1/chat/completions":
            common = {"id": "chatcmpl-visual-fixture", "created": 1767225600, "model": request.get("model", MODEL)}
            usage = {"prompt_tokens": 30, "completion_tokens": 100, "total_tokens": 130}
            if request.get("stream"):
                self.send_response(200)
                self.send_header("Content-Type", "text/event-stream")
                self.end_headers()
                last_user = next((message for message in reversed(request.get("messages", []))
                                  if message.get("role") == "user"), {})
                slow_stream = "workspace streaming fixture" in json.dumps(last_user)
                if slow_stream:
                    parts = [
                        "Workspace stream part 01\n\n" + "\n\n".join(f"Initial paragraph {i} " + "test text " * 12 for i in range(40)) + "\n\n"
                    ] + [
                        f"Workspace stream part {n:02d}\n\n" + "\n\n".join(f"Continued paragraph {i} " + "test text " * 12 for i in range(6)) + "\n\n"
                        for n in range(2, 9)
                    ]
                    chunks = [({"role": "assistant", "content": parts[0]}, None)] + [
                        ({"content": part}, None) for part in parts[1:]
                    ]
                else:
                    chunks = [({"role": "assistant", "content": MARKDOWN}, None)]
                for index, (delta, reason) in enumerate(chunks + [({}, "stop")]):
                    if slow_stream and index > 0:
                        time.sleep(0.7)
                    chunk = dict(common, object="chat.completion.chunk", choices=[{"index": 0, "delta": delta, "finish_reason": reason}])
                    self.wfile.write(("data: " + json.dumps(chunk) + "\n\n").encode())
                    self.wfile.flush()
                if request.get("stream_options", {}).get("include_usage"):
                    self.wfile.write(("data: " + json.dumps(dict(common, object="chat.completion.chunk", choices=[], usage=usage)) + "\n\n").encode())
                self.wfile.write(b"data: [DONE]\n\n")
            else:
                self.json_response(dict(common, object="chat.completion", choices=[{
                    "index": 0, "message": {"role": "assistant", "content": MARKDOWN}, "finish_reason": "stop"
                }], usage=usage))
        else:
            self.json_response({"error": "Unsupported fixture POST"}, 404)

if __name__ == "__main__":
    if sys.argv[1] == "seed":
        seed(sys.argv[2])
    elif sys.argv[1] == "serve":
        ThreadingHTTPServer(("127.0.0.1", 11435), Handler).serve_forever()
