"""Use the real Windows Graphics Capture backend to inspect a specific window."""
import argparse
import threading
import sys
from pathlib import Path
import cv2
from windows_capture import WindowsCapture, Frame, InternalCaptureControl

def grab(hwnd):
    ready=threading.Event()
    result=[]
    capture=WindowsCapture(cursor_capture=False, window_hwnd=hwnd)
    @capture.event
    def on_frame_arrived(frame: Frame, capture_control: InternalCaptureControl):
        if not result:
            result.append(frame.convert_to_bgr().frame_buffer.copy())
            ready.set()
    @capture.event
    def on_closed():
        ready.set()
    control=capture.start_free_threaded()
    try:
        if not ready.wait(10) or not result:raise RuntimeError("No WGC frame")
        return result[0]
    finally:
        control.stop()

if __name__=="__main__":
    p=argparse.ArgumentParser()
    p.add_argument("hwnd",type=int);p.add_argument("png",type=Path)
    args=p.parse_args()
    frame=grab(args.hwnd)
    ok,buf=cv2.imencode(".png",frame);assert ok
    args.png.write_bytes(buf.tobytes())

