"""A deterministic local model for live registry and connection smoke tests."""
import json
import sys
import uuid
from http.server import ThreadingHTTPServer
from pathlib import Path
import importlib.util
spec = importlib.util.spec_from_file_location("design_fixture", Path(__file__).with_name("fixture.py"))
fixture = importlib.util.module_from_spec(spec)
spec.loader.exec_module(fixture)
Handler, seed, MODEL = fixture.Handler, fixture.seed, fixture.MODEL

def seed_registry(root):
    seed(root)
    data = Path(root) / "UserData"
    (data / "agent_templates.json").write_text(json.dumps([{
        "Id": "8ded8ce4-944a-4db7-9da4-96fd3ab17638",
        "AgentName": "Default Assistant",
        "Summary": "Registry fixture",
        "Content": "Respond to the registry test using the supplied tools.",
        "McpServerBindings": [
            {"ServerId": "47ff0a04-8aaf-4e8d-a23c-221c0409e11f", "ServerName": "Built-in MCP Manager", "Enabled": True, "SelectAllTools": True}
        ]
    }]), encoding="utf-8")

class Registry(Handler):
    def do_POST(self):
        if self.path != "/v1/chat/completions":
            return super().do_POST()
        request = json.loads(self.rfile.read(int(self.headers.get("Content-Length", "0"))))
        messages = request.get("messages", [])
        last_user_index = max((i for i, m in enumerate(messages) if m.get("role") == "user"), default=-1)
        prompt = json.dumps(messages[last_user_index]) if last_user_index >= 0 else ""
        called = [c.get("function", {}).get("name") for m in messages[last_user_index+1:] for c in m.get("tool_calls", [])]
        tool_results = json.dumps([m.get("content") for m in messages[last_user_index+1:] if m.get("role") == "tool"])
        names = [t.get("function", {}).get("name") for t in request.get("tools", [])]
        print("MODEL", prompt, "called", called, "tools", names, flush=True)
        tool, args, response = None, None, "Registry fixture answer"
        if "connect github fixture" in prompt or "connect learn fixture" in prompt:
            github = "connect github fixture" in prompt
            ident = "io.github.github/github-mcp-server" if github else "com.microsoft/microsoft-learn-mcp"
            if "search_mcp_servers" in names and "search_mcp_servers" not in called:
                tool, args = "search_mcp_servers", {"query": ident}
            elif "connect_mcp_server" in names and "connect_mcp_server" not in called and ident in tool_results:
                tool, args = "connect_mcp_server", {"serverId": ident}
            else:
                response = "Connect turn finished"
        elif "query learn fixture" in prompt:
            if "microsoft_docs_search" in names and "microsoft_docs_search" not in called:
                tool, args = "microsoft_docs_search", {"query": "C# Task.WhenAll"}
            else:
                response = "Documentation tool called" if "microsoft_docs_search" in called and "Task.WhenAll" in tool_results else "Missing documentation result"
        common = dict(id="chatcmpl-" + uuid.uuid4().hex, created=1767225600, model=request.get("model", MODEL))
        if tool:
            call = dict(id="call_" + uuid.uuid4().hex, type="function", function=dict(name=tool, arguments=json.dumps(args)))
            delta = dict(role="assistant", tool_calls=[dict(index=0, **call)])
            message = dict(role="assistant", tool_calls=[call])
            reason = "tool_calls"
        else:
            delta = dict(role="assistant", content=response)
            message = delta
            reason = "stop"
        if request.get("stream"):
            self.send_response(200)
            self.send_header("Content-Type", "text/event-stream")
            self.end_headers()
            for item, finish in [(delta, None), ({}, reason)]:
                body = dict(common, object="chat.completion.chunk", choices=[dict(index=0, delta=item, finish_reason=finish)])
                self.wfile.write(("data: " + json.dumps(body) + "\n\n").encode())
                self.wfile.flush()
            self.wfile.write(b"data: [DONE]\n\n")
        else:
            self.json_response(dict(common, object="chat.completion", choices=[dict(index=0, message=message, finish_reason=reason)]))

if __name__ == "__main__":
    if sys.argv[1] == "seed":
        seed_registry(sys.argv[2])
    elif sys.argv[1] == "serve":
        ThreadingHTTPServer(("127.0.0.1", 11435), Registry).serve_forever()
