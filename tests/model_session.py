"""GPU integration test. Only display and keyboard are replaced by a recorded game fixture."""
import argparse
import importlib.util
import json
import os
from pathlib import Path
import sys
import threading
import time

import cv2
import numpy as np
import win32gui
import win32process

p=argparse.ArgumentParser()
p.add_argument("port",type=int);p.add_argument("hwnd",type=int);p.add_argument("frame",type=Path)
args=p.parse_args()
spec=importlib.util.spec_from_file_location("session",Path(__file__).resolve().parents[1]/"runtime/session.py")
worker=importlib.util.module_from_spec(spec);spec.loader.exec_module(worker)
frame=cv2.imdecode(np.fromfile(args.frame,dtype=np.uint8),cv2.IMREAD_COLOR)
assert frame is not None and win32gui.IsWindow(args.hwnd)
args.pid=win32process.GetWindowThreadProcessId(args.hwnd)[1]
controls=worker.Controls("观察当前房间，看向前方并继续探索。")
goal2="新的目标：停在原地，观察当前画面。"
timeline=[]
executed=[]
actual_infer=worker.infer

def infer(client,system,obs,index,version,controls):
    assert (goal2 in system)==(version==2)
    result=actual_infer(client,system,obs,index,version,controls)
    assert len(result[2])==6
    return result

def receive(event,**message):
    timeline.append(dict(event=event,**message))
    if event=="result":
        print(json.dumps(dict(event=event,**message),ensure_ascii=True),file=worker.wire,flush=True)
    if event=="applied":
        print("Applied version",message["version"],file=worker.wire,flush=True)

class RecordedWindow:
    def __init__(self,*args):self.batch_version=None
    def focused(self):return True
    def _execute_no_op_action(self):pass
    def observation(self):return frame
    def close(self):pass
    def step(self,actions,**kwargs):
        assert self.batch_version==controls.snapshot()[0]
        executed.append(self.batch_version)
        if len(executed)==2:
            with controls.lock:
                controls.version+=1
                controls.goal=goal2
        if executed.count(2)>=3:controls.stop.set()
        time.sleep(.035)

worker.infer=infer;worker.WindowGame=RecordedWindow;worker.emit=receive
worker.run(args,dict(preset="cyberpunk_2077_cn"),controls)
assert [e["version"] for e in timeline if e["event"]=="applied"]==[1,2]
assert executed==[1,1,2,2,2]
assert any(e.get("ms",0)>0 and e.get("action") for e in timeline)
if os.environ.get("FORCE_THINKING_STEPS")=="1":
    assert any(e.get("thought","").strip() for e in timeline), "server returned no requested thought"
print("PASS real GPU / actual prompt switch / stale response discarded / simulated input batches:",executed,file=worker.wire)

