"""Live HWND, overlay, submitted JPEG and SendInput integration on an unlocked desktop.

Run with the Lumine client Python. Only the generated arena is targeted. A local
deterministic HTTP fixture returns W/A so model nondeterminism cannot drive an
unrelated application. Real GPU inference is covered separately by model_session.py.
"""
import argparse
import base64
import contextlib
import ctypes
from ctypes import wintypes
import hashlib
import http.server
import importlib.util
import json
import os
from pathlib import Path
import queue
import subprocess
import sys
import tempfile
import threading
import time

import cv2
import numpy as np
import win32api
import win32con
import win32gui
import win32process

ROOT=Path(__file__).resolve().parents[1]

def active_desktop():
    u=ctypes.WinDLL("user32",use_last_error=True)
    u.OpenInputDesktop.restype=wintypes.HANDLE
    desktop=u.OpenInputDesktop(0,False,1)
    if not desktop:return False
    u.CloseDesktop(wintypes.HANDLE(desktop))
    return bool(u.GetForegroundWindow())

def desktop_idle_seconds():
    class LastInput(ctypes.Structure):
        _fields_=[("size",wintypes.UINT),("tick",wintypes.DWORD)]
    stamp=LastInput(ctypes.sizeof(LastInput),0)
    if not ctypes.windll.user32.GetLastInputInfo(ctypes.byref(stamp)):return 0
    return ((ctypes.windll.kernel32.GetTickCount()-stamp.tick)&0xffffffff)/1000

def send(child,msg):
    child.stdin.write(json.dumps(msg,ensure_ascii=True)+"\n");child.stdin.flush()

def close_child(child, command):
    if child.poll() is not None:return
    try:
        send(child,dict(cmd=command))
        child.wait(5)
    except (OSError,subprocess.TimeoutExpired):
        child.terminate()
        child.wait(5)

def read_events(child):
    events=queue.Queue()
    def pump():
        for line in child.stdout:
            if line.startswith("{"):events.put(json.loads(line))
        events.put({"event":"EOF","kind":"EOF"})
    threading.Thread(target=pump,daemon=True).start()
    return events

def wait_event(events,key,value,timeout=15):
    deadline=time.monotonic()+timeout
    while time.monotonic()<deadline:
        try:row=events.get(timeout=min(.5,max(.01,deadline-time.monotonic())))
        except queue.Empty:continue
        if row.get(key)==value:return row
        if row.get(key) in ("error","EOF"):raise AssertionError(row)
    raise AssertionError(f"Timeout waiting for {key}={value}")

class Endpoint(http.server.BaseHTTPRequestHandler):
    samples={}
    goals=[]
    def log_message(self,*a):pass
    def respond(self,body):
        raw=json.dumps(body).encode();self.send_response(200);self.send_header("Content-Type","application/json")
        self.send_header("Content-Length",str(len(raw)));self.end_headers();self.wfile.write(raw)
    def do_GET(self):
        self.respond({"status":"ok","reasoning":False})
    def do_POST(self):
        body=self.rfile.read(int(self.headers.get("Content-Length",0)))
        if self.path=="/reset":self.respond({});return
        packet=json.loads(body)
        source=packet["messages"][-1]["content"][0]["image_url"]
        if isinstance(source,dict):source=source["url"]
        raw=base64.b64decode(source.split(",",1)[1])
        frame=cv2.imdecode(np.frombuffer(raw,np.uint8),cv2.IMREAD_COLOR)
        assert frame.shape==(720,1280,3)
        # The test arena has a large navy background. The separately visible
        # magenta occluder would cover thousands of pixels in monitor capture.
        b,g,r=cv2.split(frame)
        magenta=np.count_nonzero((b>225)&(r>225)&(g<30))
        navy=np.count_nonzero((b>60)&(b<86)&(g>36)&(g<62)&(r>10)&(r<37))
        # The HUD overlaps this empty part of the arena. Even its translucent
        # background would shift the decoded color beyond JPEG rounding.
        under_hud=frame[240:280,810:900].astype(np.int16)
        plain=np.max(np.abs(under_hud-np.array([72,48,23])),axis=2)<=3
        assert magenta<40 and plain.mean()>.99 and navy>frame.shape[0]*frame.shape[1]*.28,(magenta,plain.mean(),navy)
        Endpoint.samples[hashlib.sha256(raw).hexdigest()]=len(raw)
        # Use the final instruction, independent of prompt-template language.
        changed=packet["messages"][0]["content"].strip().endswith("向左")
        Endpoint.goals.append(changed)
        k=" A" if changed else " W"
        action="<|action_start|>0 0 0"+"<|action_sep|>".join(["",k,k,k,"","",""])+"<|action_end|>"
        self.respond({"choices":[{"message":{"content":action}}]})

def sentinel(x,y,ready,stop):
    cls=win32gui.WNDCLASS();cls.lpszClassName="LumineQAOccluder"+str(os.getpid())
    cls.hInstance=win32api.GetModuleHandle(None);cls.lpfnWndProc=win32gui.DefWindowProc
    brush=win32gui.CreateSolidBrush(win32api.RGB(255,0,255));cls.hbrBackground=brush
    win32gui.RegisterClass(cls)
    hwnd=win32gui.CreateWindowEx(0x08000000|0x80|0x8,cls.lpszClassName,"Lumine QA occluder",win32con.WS_POPUP,
                                 x,y,180,120,None,0,cls.hInstance,None)
    try:
        win32gui.ShowWindow(hwnd,win32con.SW_SHOWNOACTIVATE)
        win32gui.SetWindowPos(hwnd,win32con.HWND_TOPMOST,x,y,180,120,win32con.SWP_NOACTIVATE|win32con.SWP_SHOWWINDOW)
        win32gui.UpdateWindow(hwnd);ready.set()
        while not stop.wait(.02):win32gui.PumpWaitingMessages()
    finally:
        win32gui.DestroyWindow(hwnd);win32gui.UnregisterClass(cls.lpszClassName,cls.hInstance)

def protocol_only():
    spec=importlib.util.spec_from_file_location("session",ROOT/"runtime/session.py")
    worker=importlib.util.module_from_spec(spec);spec.loader.exec_module(worker)
    endpoint=http.server.ThreadingHTTPServer(("127.0.0.1",0),Endpoint)
    threading.Thread(target=endpoint.serve_forever,daemon=True).start()
    try:
        image=np.full((540,860,3),(72,48,23),dtype=np.uint8)
        with worker.ModelClient(f"http://127.0.0.1:{endpoint.server_port}/v1/chat/completions","Lumine2") as client:
            client.server_reasoning=False
            controls=worker.Controls("QA-OLD")
            template=worker.session_template({"preset":"genshin_impact_cn"},"instant")
            for version,goal,key in [(1,"QA-OLD","w"),(2,"向左","a")]:
                controls.version=version
                text=worker.build_system_prompt(template,goal)
                result=worker.infer(client,text,image,version,version,controls)
                assert len(result[2])==6 and any(key in held for _,held in result[2])
                assert controls.last_frame[0]==version
                assert hashlib.sha256(base64.b64decode(controls.last_frame[1])).hexdigest() in Endpoint.samples
            assert Endpoint.goals==[False,True]
        print("PASS real client sends JPEG over loopback, responds to changed prompt, preview matches request bytes",file=worker.wire)
    finally:
        endpoint.shutdown();endpoint.server_close()
    return 0

def execute(args):
    ctypes.windll.user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
    if args.wait_minutes:
        deadline=time.monotonic()+60*args.wait_minutes
        print("Waiting for an accessible input desktop and 90 seconds of inactivity",flush=True)
        while not active_desktop() or desktop_idle_seconds()<90:
            if time.monotonic()>=deadline:return 77
            time.sleep(20)
    if not active_desktop():print("WAIT: Windows input desktop is locked or disconnected");return 77
    with tempfile.TemporaryDirectory(prefix="lumine-live-") as tmp,contextlib.ExitStack() as cleanup:
        events_file=Path(tmp)/"events.jsonl"
        arena=subprocess.Popen([args.ui_python,str(ROOT/"tests/arena.py"),"--events",str(events_file)])
        cleanup.callback(arena.terminate)
        hwnd=None
        for _ in range(80):
            hwnd=win32gui.FindWindow(None,"Lumine Launcher QA Arena "+str(arena.pid))
            if hwnd:break
            time.sleep(.1)
        assert hwnd,"missing test window"
        win32gui.ShowWindow(hwnd,win32con.SW_RESTORE)
        try:win32gui.SetForegroundWindow(hwnd)
        except Exception:pass
        for _ in range(40):
            if win32gui.GetForegroundWindow()==hwnd:break
            time.sleep(.1)
        assert win32gui.GetForegroundWindow()==hwnd,"test window needs foreground"
        x,y=win32gui.ClientToScreen(hwnd,(90,160))
        stop=threading.Event();ready=threading.Event()
        thread=threading.Thread(target=sentinel,args=(x,y,ready,stop),daemon=True);thread.start()
        cleanup.callback(lambda:(stop.set(),thread.join(3)))
        assert ready.wait(4)
        dc=win32gui.GetDC(0)
        try:
            for _ in range(30):
                if win32gui.GetPixel(dc,x+20,y+20)==win32api.RGB(255,0,255):break
                time.sleep(.1)
            else:raise AssertionError("the test occluder was not visibly overlapping the arena")
        finally:win32gui.ReleaseDC(0,dc)
        endpoint=http.server.ThreadingHTTPServer(("127.0.0.1",0),Endpoint)
        threading.Thread(target=endpoint.serve_forever,daemon=True).start()
        cleanup.callback(lambda:(endpoint.shutdown(),endpoint.server_close()))
        kwargs=dict(stdin=subprocess.PIPE,stdout=subprocess.PIPE,text=True,encoding="utf-8",creationflags=subprocess.CREATE_NO_WINDOW)
        hud=subprocess.Popen([args.checks,"hud-fixture",str(hwnd)],**kwargs)
        cleanup.callback(close_child,hud,"close");h_events=read_events(hud)
        hudhwnd=wait_event(h_events,"kind","shown")["hwnd"]
        affinity=wintypes.DWORD()
        assert ctypes.windll.user32.GetWindowDisplayAffinity(wintypes.HWND(hudhwnd),ctypes.byref(affinity)) and affinity.value==0x11
        style=win32gui.GetWindowLong(hudhwnd,win32con.GWL_EXSTYLE)
        assert style&0x08000000 and style&0x20
        hx,hy=win32gui.ClientToScreen(hwnd,(380,100))
        win32gui.SetWindowPos(hudhwnd,win32con.HWND_TOPMOST,hx,hy,0,0,
                              win32con.SWP_NOSIZE|win32con.SWP_NOACTIVATE)
        assert win32gui.GetWindowRect(hudhwnd)[:2]==(hx,hy)
        pid=win32process.GetWindowThreadProcessId(hwnd)[1]
        worker=subprocess.Popen([sys.executable,"-X","utf8","-u",str(ROOT/"runtime/session.py"),"--port",str(endpoint.server_port),"--pid",str(pid),"--hwnd",str(hwnd)],**kwargs)
        cleanup.callback(close_child,worker,"stop");w_events=read_events(worker)
        send(worker,dict(goal="QA-OLD",preset="genshin_impact_cn"))
        def results(count):
            for _ in range(count):
                row=wait_event(w_events,"event","result");send(hud,dict(cmd="result",thought=row["thought"],action=row["action"],ms=row["ms"]))
        results(3)
        observed=[json.loads(l) for l in events_file.read_text().splitlines()] if events_file.exists() else []
        assert any(e["kind"]=="2" and e["vk"]==ord("W") for e in observed),[(e["kind"],e["vk"]) for e in observed[-10:]]
        send(hud,dict(cmd="compose"));pause=wait_event(h_events,"kind","editorFocus")
        assert pause["active"]
        send(worker,dict(cmd="editing",active=True,request=pause["request"]))
        released=wait_event(w_events,"event","inputsReleased")
        assert released["request"]==pause["request"]
        send(hud,dict(cmd="released",request=released["request"]));assert wait_event(h_events,"kind","editing")["on"]
        send(hud,dict(cmd="text",value="向左"))
        assert wait_event(h_events,"kind","draft")["value"]=="向左"
        time.sleep(.30)
        before=len(events_file.read_text().splitlines())
        time.sleep(.65)
        editing_events=[json.loads(l) for l in events_file.read_text().splitlines()[before:]]
        assert not any(e["kind"]=="2" for e in editing_events) and not any(Endpoint.goals)
        foreground=win32gui.GetForegroundWindow()
        assert foreground==hudhwnd,(foreground,win32gui.GetWindowText(foreground),hudhwnd)
        send(hud,dict(cmd="enter"));goal=wait_event(h_events,"kind","goal")["text"]
        assert goal=="向左"
        wait_event(h_events,"kind","editorFocus")
        # Activating a different process is queued on its UI thread.
        for _ in range(40):
            if win32gui.GetForegroundWindow()==hwnd:break
            time.sleep(.025)
        foreground=win32gui.GetForegroundWindow()
        assert foreground==hwnd,(foreground,win32gui.GetWindowText(foreground),hwnd)
        send(worker,dict(cmd="goal",text=goal));send(worker,dict(cmd="editing",active=False))
        assert wait_event(w_events,"event","applied")["version"]==2
        results(4)
        changed_events=[json.loads(l) for l in events_file.read_text().splitlines()[before:]]
        assert Endpoint.goals[-1] and any(e["kind"]=="2" and e["vk"]==ord("A") for e in changed_events)
        send(worker,dict(cmd="preview"));preview=wait_event(w_events,"event","preview")
        assert hashlib.sha256(base64.b64decode(preview["jpeg"])).hexdigest() in Endpoint.samples
        send(worker,dict(cmd="stop"));assert worker.wait(8)==0
        for _ in range(20):
            last_keys={e["vk"]:e["kind"] for e in map(json.loads,events_file.read_text().splitlines())}
            if all(last_keys.get(ord(k))=="3" for k in "WA"):break
            time.sleep(.05)
        else:raise AssertionError("stopping the session left a key pressed in the practice window")
        send(hud,dict(cmd="close"));assert hud.wait(8)==0
        print("PASS real HWND capture, visible occluder excluded, HUD affinity, game input paused during composition, submitted goal changes keys, exact model-frame preview, graceful stop")
    return 0

if __name__=="__main__":
    p=argparse.ArgumentParser();p.add_argument("--checks");p.add_argument("--ui-python",default=sys.executable)
    p.add_argument("--protocol-only",action="store_true")
    p.add_argument("--wait-minutes",type=int,default=0,
                   help="wait for an unlocked, idle desktop before opening the local test arena")
    args=p.parse_args()
    if args.protocol_only:sys.exit(protocol_only())
    if not args.checks:p.error("--checks is required for the live HWND test")
    sys.exit(execute(args))

