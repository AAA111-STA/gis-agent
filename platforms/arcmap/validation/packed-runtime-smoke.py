"""Validate installed portable Node/Pi/npm with a deterministic model and real MCP subprocess."""
import hashlib
import json
from pathlib import Path
import queue
import shutil
import subprocess
import sys
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

root = Path(sys.argv[1]).resolve()
product = root / "profile/GISAgent"
node = product / "node/node.exe"
npm = product / "node/node_modules/npm/bin/npm-cli.js"
entry = product / "runtime/index.mjs"
platform = Path(__file__).resolve().parents[1]
fixture = root / "fixture-package"
fixture.mkdir(exist_ok=True)
(fixture / "package.json").write_text(json.dumps(dict(name="gis-packed-fixture", version="1.0.0", type="module", bin="server.mjs")), encoding="utf-8")
shutil.copyfile(platform.parents[1] / "runtime/fixtures/mcp-server.mjs", fixture / "server.mjs")
subprocess.run([str(node), str(npm), "pack", "--offline", "--ignore-scripts"], cwd=fixture, check=True, capture_output=True, timeout=30)
requests = []


class Model(BaseHTTPRequestHandler):
    def log_message(self, *_):
        pass

    def do_POST(self):
        body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        requests.append(body)
        if body["messages"][-1]["role"] == "tool":
            assert "MCP: payload" in body["messages"][-1]["content"]
            delta, reason = dict(content="payload passed"), "stop"
        else:
            delta = dict(tool_calls=[dict(index=0, id="packed-call", type="function", function=dict(name="mcp__packed__echo", arguments='{"value":"payload"}'))])
            reason = "tool_calls"
        self.send_response(200)
        self.send_header("Content-Type", "text/event-stream")
        self.end_headers()
        base = dict(id="fixture", object="chat.completion.chunk", created=1, model="fixture")
        for value in [dict(base, choices=[dict(index=0, delta=delta, finish_reason=None)]),
                      dict(base, choices=[dict(index=0, delta={}, finish_reason=reason)])]:
            self.wfile.write(("data: " + json.dumps(value) + "\n\n").encode())
        self.wfile.write(b"data: [DONE]\n\n")


server = ThreadingHTTPServer(("127.0.0.1", 0), Model)
threading.Thread(target=server.serve_forever, daemon=True).start()
process = subprocess.Popen([str(node), str(entry)], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                           stderr=subprocess.PIPE, creationflags=subprocess.CREATE_NO_WINDOW)
incoming = queue.Queue()


def receive():
    for line in iter(process.stdout.readline, b""):
        incoming.put(json.loads(line))


threading.Thread(target=receive, daemon=True).start()
events = []
counter = 0


def read_until(predicate):
    while True:
        value = incoming.get(timeout=45)
        events.append(value)
        if predicate(value):
            return value


def request(kind, **data):
    global counter
    counter += 1
    key = "packed-" + str(counter)
    process.stdin.write((json.dumps(dict(id=key, type=kind, **data)) + "\n").encode())
    process.stdin.flush()
    result = read_until(lambda item: item.get("type") == "response" and item.get("id") == key)
    assert result["success"], result
    return result["result"]


try:
    ready = read_until(lambda item: item.get("event") == "ready")
    request("initialize", host=dict(application="arcmap-packed-test"), project={}, tools=[],
            storage=dict(directory=str(root / "sessions")), extensions=dict(directory=str(root / "agent")))
    installed = request("install_mcp", package=dict(name="packed", package=str(fixture / "gis-packed-fixture-1.0.0.tgz")))
    assert installed["server"]["status"] == "connected", installed
    request("configure_model", model=dict(provider="fixture", modelId="fixture", baseUrl="http://127.0.0.1:%s/v1" % server.server_port))
    request("prompt", text="Use the installed test MCP tool.")
    end = read_until(lambda item: item.get("event") == "run_end")
    assert end["success"], end
    assert any(item.get("event") == "message_complete" and item.get("text") == "payload passed" for item in events)
    assert any(item.get("event") == "tool_end" and item.get("name") == "mcp__packed__echo" and not item["isError"] for item in events)
    request("remove_mcp", name="packed")
    request("shutdown")
    process.stdin.close()
    assert process.wait(timeout=10) == 0
    report = dict(passed=True, ready=ready, model="deterministic local endpoint",
                  realMcpSubprocess=True, bundledNpmInstallAndRemove=True, portableNode=str(node),
                  entry=str(entry), requests=len(requests),
                  sourceHash=ready["gisSourceHash"])
    (root / "packed-runtime-report.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(report, indent=2))
finally:
    server.shutdown()
    if process.poll() is None:
        process.kill()
