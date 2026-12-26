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
QUESTION_AGENT_ID = "1a90eda6-3a4d-45cd-b17b-76af055ea381"
MARKDOWN = """# Design system sample

A paragraph with **bold text**, `inline_code` and [a link](https://example.com).

- First item
  - Nested item
- Another item

3. Ordered item
4. Second item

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
    # The shipped ToDot and topic definitions use the Balanced compaction profile.
    (data / "model_runtime_limits.json").write_text(json.dumps([{
        "ServerId": server_id, "ModelName": MODEL,
        "ContextWindowTokens": 32768, "MaxOutputTokens": 2048
    }]), encoding="utf-8")
    # Blocking questions belong to a configured specialist, not the minimal generic topic.
    (data / "agent_templates.json").write_text(json.dumps([{
        "Id": QUESTION_AGENT_ID, "AgentName": "Question fixture specialist",
        "Summary": "A configured specialist for testing blocking human input.",
        "Content": "Ask a blocking question when required and continue after the answer."
    }]), encoding="utf-8")
    (data / "user_settings.json").write_text(json.dumps({
        "toDotRouting": {"agentTemplateIds": [QUESTION_AGENT_ID]},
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
            messages = request.get("messages", [])
            last_user_index = max((i for i, m in enumerate(messages) if m.get("role") == "user"), default=-1)
            user = json.dumps(messages[last_user_index]) if last_user_index >= 0 else ""
            names = [t.get("function", {}).get("name") for t in request.get("tools", []) or []]
            calls = [c.get("function", {}).get("name") for m in messages[last_user_index+1:] for c in m.get("tool_calls", [])]
            # Exercise the actual ToDot dispatcher with deterministic model output.
            # The topic and the returned result get the normal Markdown response.
            is_new_route = ("delegate_topic" in names and "delegate_topic" not in calls
                            and "[ToDot task result " not in user and "[Dot task result " not in user)
            fixture_tool = None
            if "Route the nested Markdown fixture." in user and is_new_route:
                fixture_tool = ("delegate_topic", {"topic": "Markdown fixture", "request": "Return the nested Markdown fixture."})
            elif "Route the pending question fixture." in user and is_new_route:
                fixture_tool = ("delegate_topic", {"topic": "Question fixture", "request": "Ask the blocking question fixture.", "agentId": QUESTION_AGENT_ID})
            elif "Ask the blocking question fixture." in user and "ask_user" in names and "ask_user" not in calls:
                fixture_tool = ("ask_user", {"question": "Which sample value should I use?"})
            if fixture_tool:
                print("ToDot visual fixture: " + fixture_tool[0], flush=True)
                common["id"] = "chatcmpl-" + uuid.uuid4().hex
                call = dict(id="call_" + uuid.uuid4().hex, type="function", function=dict(
                    name=fixture_tool[0], arguments=json.dumps(fixture_tool[1])))
                if request.get("stream"):
                    self.send_response(200)
                    self.send_header("Content-Type", "text/event-stream")
                    self.end_headers()
                    for delta, reason in [(dict(role="assistant", tool_calls=[dict(index=0, **call)]), None), ({}, "tool_calls")]:
                        chunk = dict(common, object="chat.completion.chunk", choices=[dict(index=0, delta=delta, finish_reason=reason)])
                        self.wfile.write(("data: " + json.dumps(chunk) + "\n\n").encode())
                        self.wfile.flush()
                    self.wfile.write(b"data: [DONE]\n\n")
                else:
                    self.json_response(dict(common, object="chat.completion", choices=[dict(
                        index=0, message=dict(role="assistant", tool_calls=[call]), finish_reason="tool_calls")], usage=usage))
                return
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
