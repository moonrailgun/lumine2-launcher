"""Check Tianji's application HTTP contract using a private loopback receiver."""
import argparse
import http.server
import json
from pathlib import Path
import subprocess
import sys
import threading
import tempfile

args = argparse.ArgumentParser()
args.add_argument("checks", type=Path)
args.add_argument("--ui", action="store_true")
args.add_argument("--model-cycle", nargs=3, metavar=("ENGINE", "WEIGHTS", "FRAME"), type=Path)
options = args.parse_args()
root = Path(__file__).resolve().parents[1]

def build_fixture(directory, url):
    exe = Path(directory)/"Lumine2Launcher.exe"
    subprocess.run(["powershell", "-NoProfile", "-File", str(root/"build.ps1"), "-Output", str(exe),
                    "-TianjiUrl", url, "-TianjiApplicationId", "local-fixture"], check=True, timeout=30)
    return exe

events = []
class Receiver(http.server.BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass
    def do_POST(self):
        assert self.path == "/api/application/batch"
        assert self.headers.get_content_type() == "application/json"
        assert self.headers["User-Agent"] == "Lumine2Launcher/1.0.0"
        raw = self.rfile.read(int(self.headers["Content-Length"]))
        assert b"test-secret" not in raw
        batch = json.loads(raw)["events"]
        assert 1 <= len(batch) <= 100
        events.extend(batch)
        self.send_response(200)
        self.send_header("Content-Length","0")
        self.end_headers()

with http.server.ThreadingHTTPServer(("127.0.0.1",0), Receiver) as server:
    thread = threading.Thread(target=server.serve_forever,daemon=True)
    thread.start()
    try:
        url = f"http://127.0.0.1:{server.server_port}"
        subprocess.run([str(options.checks.resolve()), "events", url], check=True, timeout=15)
        protocol_events=events.copy()
        if options.ui:
            with tempfile.TemporaryDirectory(prefix="lumine-telemetry-ui-") as directory:
                events.clear()
                exe=build_fixture(directory,url)
                subprocess.run(["powershell","-NoProfile","-File",str(root/"tests/release_smoke.ps1"),
                                "-LauncherPath",str(exe),"-CheckTrackingChoice"],check=True,timeout=90)
                screens=[e["payload"]["screen"] for e in events if "screen" in e["payload"]]
                assert screens==["/console","/history","/library","/credits","/library","/console","/library","/settings"],screens
                assert sum(e["type"]=="identify" for e in events)==1
                assert all(set(e["payload"])<={"application","os","name","screen","data"} for e in events)
                print("PASS configured WPF build sends three screen views and honors opt-out after restart")
        if options.model_cycle:
            engine, weights, frame = (p.resolve() for p in options.model_cycle)
            with tempfile.TemporaryDirectory(prefix="lumine-gpu-telemetry-") as directory:
                events.clear()
                exe = build_fixture(directory, url)
                data = exe.parent/"LumineData"
                data.mkdir()
                (data/"settings.json").write_text(json.dumps(dict(runtime=str(engine), model=str(weights),
                                                                   preset="genshin_impact_cn")), encoding="utf-8")
                subprocess.run(["powershell", "-NoProfile", "-File", str(root/"tests/model_cycle.ps1"),
                                "-LauncherPath", str(exe), "-ClientPython", str(engine/"server/.venv-windows/Scripts/python.exe"),
                                "-Frame", str(frame), "-ArenaPython", sys.executable], check=True, timeout=1500)
                named = [e["payload"] for e in events if e["payload"].get("name")]
                business = [p for p in named if p["name"] != "API Request"]
                assert [p["name"] for p in business] == ["ModelVerified","ModelLoaded","GameStarted","GameStopped"], business
                assert all(p["data"] == {"version":"1.0.0"} for p in business)
                paths = {p["data"]["path"] for p in named if p["name"] == "API Request" and p["data"]["status"]==200}
                assert {"/health","/reset","/v1/chat/completions"} <= paths, paths
                assert "/preview" in [e["payload"].get("screen") for e in events]
                print("PASS four approved events from real UI operations and all three successful local model API routes")
    finally:
        server.shutdown()
events=protocol_events
assert [e["type"] for e in events] == ["identify"]+["event"]*7
assert [e["payload"].get("name") for e in events] == [None,None,"ModelVerified","ModelLoaded","GameStarted","GameStopped","API Request","App Error"]
assert events[1]["payload"]["screen"] == "/console"
for event in events:
    p=event["payload"]
    assert p["application"]=="local-fixture" and p["os"]=="Windows"
    assert set(p)<={"application","os","name","screen","data"}
    if p.get("name") in ("ModelVerified","ModelLoaded","GameStarted","GameStopped"):
        assert p["data"]=={"version":"1.0.0"}
assert events[-2]["payload"]["data"]=={"method":"POST","path":"/v1/chat/completions","status":200,"duration":32}
assert events[-1]["payload"]["data"]=={"name":"InvalidOperationException","isFatal":True}
assert events[0]["payload"]["data"] == {"os":"Windows","version":"1.0.0"}
print("PASS batch contract, initialization order, screen deduplication, four business events, sanitized API/errors, cancellation and opt-out")
