"""A deterministic local model which actually calls the Chat Context and Scheduled Tasks MCPs."""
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

def seed_autonomy(root):
    seed(root)
    data = Path(root) / "UserData"
    (data / "agent_templates.json").write_text(json.dumps([{
        "Id": "8ded8ce4-944a-4db7-9da4-96fd3ab17638",
        "AgentName": "Default Assistant",
        "Summary": "Autonomy fixture",
        "Content": "Respond to the autonomy test using the supplied tools.",
        "McpServerBindings": [
            {"ServerId": "47d229a5-43bc-4f41-9f60-de3093659a19", "ServerName": "Built-in Chat Context MCP Server", "Enabled": True, "SelectAllTools": True},
            {"ServerId": "da57c2ce-a0e3-48ae-bb47-fbf7adae66ba", "ServerName": "Built-in Scheduled Tasks MCP Server", "Enabled": True, "SelectAllTools": True}
        ]
    }]), encoding="utf-8")

class Autonomy(Handler):
    def do_POST(self):
        if self.path != "/v1/chat/completions":
            return super().do_POST()
        request = json.loads(self.rfile.read(int(self.headers.get("Content-Length", "0"))))
        messages = request.get("messages", [])
        last_user_index = max((i for i, m in enumerate(messages) if m.get("role") == "user"), default=-1)
        prompt = json.dumps(messages[last_user_index]) if last_user_index >= 0 else ""
        called = [c.get("function", {}).get("name") for m in messages[last_user_index+1:] for c in m.get("tool_calls", [])]
        names = [t.get("function", {}).get("name") for t in request.get("tools", [])]
        print("MODEL", prompt, "called", called, "tools", names, flush=True)
        tool, args, response = None, None, "Autonomy fixture answer"
        if "autonomy setup" in prompt:
            if "mark" in names and "mark" not in called:
                tool, args = "mark", {"name": "watch"}
            elif "schedule" in names and "schedule" not in called:
                tool, args = "schedule", {"name": "Build watch", "message": "autonomy poll — Проверь сборку", "delayMinutes": 1, "repeat": True}
            else:
                response = "Monitoring configured" if "mark" in called and "schedule" in called else "Missing autonomy tools"
        elif "autonomy poll" in prompt:
            if "list_marks" in names:
                raise AssertionError("Obsolete list_marks tool is exposed")
            tags = [json.dumps(m.get("content", ""), ensure_ascii=False) for m in messages if m.get("role") == "assistant" and "[Context mark " in json.dumps(m.get("content", ""))]
            if len(tags) != 1:
                raise AssertionError(f"Expected a single mark tag on a native assistant message; found {len(tags)}")
            print("MODEL MARK", tags[0], flush=True)
            if "rewind" in names and "rewind" not in called:
                tool, args = "rewind", {"name": "watch"}
            else:
                response = "No build change"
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
        seed_autonomy(sys.argv[2])
    elif sys.argv[1] == "serve":
        ThreadingHTTPServer(("127.0.0.1", 11435), Autonomy).serve_forever()
