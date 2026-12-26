#!/usr/bin/env python3
"""Loopback-only transparent logging relay for synthetic native test data."""
import http.server, urllib.request, json, os, sys, threading, time, itertools
from urllib.error import HTTPError
base = "http://127.0.0.1:19281"
out = sys.argv[1]
seq = itertools.count(1)
lock = threading.Lock()
opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
def append(name, value):
    with lock, open(os.path.join(out, name), "a", encoding="utf-8") as f:
        f.write(json.dumps(value, ensure_ascii=False) + "\n")

class Relay(http.server.BaseHTTPRequestHandler):
    protocol_version = 'HTTP/1.0'
    def do_GET(self):
        self.relay(b"")
    def do_POST(self):
        self.relay(self.rfile.read(int(self.headers.get("Content-Length", 0))))
    def relay(self, body):
        index = next(seq)
        if body:
            try: 
                obj=json.loads(body)
                messages=obj.get("messages",[])
                append("requests.jsonl", {"id":index, "path":self.path, "time":time.time(), "tools":[t.get("function",{}).get("name") for t in obj.get("tools",[])], "tool_choice":obj.get("tool_choice"), "stream":obj.get("stream"), "max_tokens":obj.get("max_tokens"), "max_completion_tokens":obj.get("max_completion_tokens"), "temperature":obj.get("temperature"), "reasoning_effort":obj.get("reasoning_effort"), "last_user":next((m.get("content") for m in reversed(messages) if m.get("role")=="user"), None), "message_count":len(messages), "recent_tool_messages":[{"role":m.get("role"), "tool_call_id":m.get("tool_call_id"), "content":m.get("content")} for m in messages[-8:] if m.get("role")=="tool"], "recent_user_messages":[m.get("content") for m in messages[-12:] if m.get("role")=="user"]})
            except Exception:
                append("requests.jsonl", {"id":index, "path":self.path, "time":time.time(), "bytes":len(body)})
        req=urllib.request.Request(base+self.path, data=body if self.command=="POST" else None, method=self.command)
        for k in ("Content-Type", "Accept"):
            if self.headers.get(k): req.add_header(k, self.headers[k])
        try:
            try: response=opener.open(req, timeout=600)
            except HTTPError as e: response=e
            with response:
                self.send_response(response.status)
                self.send_header("Content-Type", response.headers.get("Content-Type","application/json"))
                self.send_header("Connection","close")
                self.end_headers()
                with open(os.path.join(out,f"response-{index:03d}.raw"),"wb") as file:
                    if "text/event-stream" in response.headers.get("Content-Type",""):
                        for line in response:
                            file.write(line); file.flush()
                            self.wfile.write(line); self.wfile.flush()
                    else:
                        data=response.read();file.write(data);self.wfile.write(data)
                append("responses.jsonl", {"id":index,"status":response.status,"time":time.time()})
        except (BrokenPipeError, ConnectionResetError) as e:
            append("responses.jsonl", {"id":index,"error":str(e),"time":time.time()})
        except Exception as e:
            append("responses.jsonl", {"id":index,"error":str(e),"time":time.time()})
            if not self.wfile.closed:
                try: self.send_error(502, str(e))
                except OSError: pass
    def log_message(self, fmt, *args):
        return

if __name__=="__main__":
    os.makedirs(out, exist_ok=True)
    http.server.ThreadingHTTPServer(("127.0.0.1",19282),Relay).serve_forever()
