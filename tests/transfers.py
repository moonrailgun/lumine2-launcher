"""Exercise interrupted downloads and HTTP range contracts against a local origin."""
import hashlib
import http.server
from pathlib import Path
import re
import socket
import subprocess
import sys
import tempfile
import threading
import time

binary=Path(sys.argv[1]).resolve()
payload=bytes(range(256))*131072
digest=hashlib.sha256(payload).hexdigest()
class Origin(http.server.BaseHTTPRequestHandler):
    mode="ok"
    dropped=False
    ranges=[]
    delay=0
    def log_message(self,*args):pass
    def do_GET(self):
        cls=type(self)
        start,end=map(int,re.fullmatch(r"bytes=(\d+)-(\d+)",self.headers["Range"]).groups())
        cls.ranges.append(start)
        if cls.mode=="whole":
            start,end=0,len(payload)-1
            self.send_response(200)
        else:
            self.send_response(206)
            self.send_header("Content-Range",f"bytes {start}-{end}/{len(payload)}")
        self.send_header("Content-Length",str(end-start+1));self.end_headers()
        try:
            for pos in range(start,end+1,65536):
                self.wfile.write(payload[pos:min(end+1,pos+65536)])
                if cls.mode=="stall" and not cls.dropped and pos>=1024*1024:
                    cls.dropped=True
                    time.sleep(1.5)
                if cls.mode=="drop" and not cls.dropped and pos>=1024*1024:
                    cls.dropped=True
                    self.connection.shutdown(socket.SHUT_RDWR);return
                if cls.delay:time.sleep(cls.delay)
        except (ConnectionError,OSError):pass

srv=http.server.ThreadingHTTPServer(("127.0.0.1",0),Origin)
threading.Thread(target=srv.serve_forever,daemon=True).start()
url=f"http://127.0.0.1:{srv.server_port}/"
def run(folder,*args,sha=digest):
    return subprocess.run([str(binary),"transfer",str(folder),url,str(len(payload)),sha,*args],capture_output=True,timeout=60)
def need(ok,msg):
    if not ok:raise AssertionError(msg)
with tempfile.TemporaryDirectory(prefix="lumine-transfer-") as staging:
    root=Path(staging)
    case=root/"interrupt";Origin.delay=.005
    need(run(case,"700").returncode!=0,"cancelled download reported success")
    partial=next(case.glob("*.partial"))
    need(0<partial.stat().st_size<len(payload),"missing resumable bytes")
    previous=partial.stat().st_size;Origin.delay=0;Origin.ranges.clear()
    need(run(case).returncode==0,"resume failed")
    need(Origin.ranges[0]==previous,"incorrect resume offset")
    need(hashlib.sha256((case/"fixture.bin").read_bytes()).hexdigest()==digest,"resumed checkpoint corrupted")
    print("PASS cancel, preserve partial, resume at exact offset",previous)
    Origin.mode="drop";case=root/"drop"
    need(run(case).returncode==0 and Origin.dropped and any(0<x<16*1024*1024 for x in Origin.ranges),"dropped connection was not recovered")
    print("PASS truncated connection and offset retry")
    Origin.mode="stall";Origin.dropped=False;Origin.ranges.clear()
    need(run(root/"stalled","-1","350").returncode==0 and Origin.dropped and any(0<x<16*1024*1024 for x in Origin.ranges),"stalled read did not resume")
    print("PASS stalled response body resumes at saved offset")
    Origin.mode="whole";case=root/"range-ignored";case.mkdir()
    (case/"fixture.bin.12345678.partial").write_bytes(payload[:557])
    need(run(case).returncode==0 and (case/"fixture.bin").read_bytes()==payload,"200 fallback did not replace partial")
    print("PASS server ignoring range")
    Origin.mode="ok";case=root/"bad-checksum"
    need(run(case,sha="0"*64).returncode!=0,"accepted invalid SHA")
    need(not (case/"fixture.bin").exists(),"published invalid bytes")
    print("PASS rejects bad SHA before publishing")
    case=root/"user-file";case.mkdir();(case/"fixture.bin").write_bytes(b"keep")
    need(run(case).returncode!=0 and (case/"fixture.bin").read_bytes()==b"keep","overwrote existing unrelated file")
    print("PASS existing files preserved")
srv.shutdown()

