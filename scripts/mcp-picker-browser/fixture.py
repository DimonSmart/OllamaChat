"""Isolated test registry and a deterministic stdio MCP server."""
import json
import sys
import uuid
from pathlib import Path


def seed(root):
    root = Path(root).resolve()
    data = root / "UserData"
    data.mkdir(parents=True, exist_ok=True)
    fixture = str(Path(__file__).resolve())
    log = str(root / "discovery.log")
    servers = []
    for i in range(1, 21):
        name = f"Demo MCP {i:02}"
        servers.append({
            "Id": str(uuid.uuid5(uuid.NAMESPACE_URL, name)),
            "Name": name,
            "Description": "Browser test fixture",
            "Command": sys.executable,
            "Arguments": [fixture, "server", str(i), log],
            "OverrideDefinitions": [
                {"Key": "document", "Label": "Document", "Required": True, "Kind": "string"}
            ] if i == 3 else [],
        })
    (data / "mcp_servers.json").write_text(json.dumps(servers), encoding="utf-8")
    (data / "llm_servers.json").write_text(json.dumps([{
        "Id": str(uuid.uuid5(uuid.NAMESPACE_URL, "Demo Ollama")),
        "Name": "Demo Ollama",
        "ServerType": 0,
        "BaseUrl": "http://127.0.0.1:11435",
        "HttpTimeoutSeconds": 2
    }]), encoding="utf-8")


def server(index, log):
    for line in sys.stdin:
        request = json.loads(line)
        if "id" not in request:
            continue
        method = request.get("method")
        response = {"jsonrpc": "2.0", "id": request["id"]}
        if method == "initialize":
            with open(log, "a", encoding="utf-8") as file:
                file.write(f"initialize {index}\n")
            response["result"] = {
                "protocolVersion": request["params"]["protocolVersion"],
                "capabilities": {"tools": {}},
                "serverInfo": {"name": f"Demo MCP {index:02}", "version": "1.0"}
            }
        elif method == "tools/list":
            if index == 20:
                response["error"] = {"code": -32603, "message": "Test discovery failure"}
            else:
                response["result"] = {"tools": [
                    {
                        "name": f"tool_{i:02}",
                        "description": f"Demo tool description {index:02}/{i:02}",
                        "inputSchema": {"type": "object", "properties": {}}
                    }
                    for i in range(1, (50 if index == 1 else 3) + 1)
                ]}
        elif method == "tools/call":
            response["result"] = {"content": [{"type": "text", "text": "Deterministic MCP response for visual verification."}]}
        elif method == "ping":
            response["result"] = {}
        else:
            response["error"] = {"code": -32601, "message": "Method not found"}
        print(json.dumps(response), flush=True)


if __name__ == "__main__":
    if sys.argv[1] == "seed":
        seed(sys.argv[2])
    elif sys.argv[1] == "server":
        server(int(sys.argv[2]), sys.argv[3])
