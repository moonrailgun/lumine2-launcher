"""Local UI fixture for live-input checks, deliberately isolated from any game account."""
import argparse
import ctypes
from ctypes import wintypes
import json
import os
from pathlib import Path
import time
import tkinter as tk

p=argparse.ArgumentParser()
p.add_argument("--events", required=True, type=Path)
a=p.parse_args()
root=tk.Tk()
root.title("Lumine Launcher QA Arena "+str(os.getpid()))
root.geometry("860x540+60+65")
pad=tk.Canvas(root, bg="#173048", highlightthickness=0)
pad.pack(fill="both",expand=True)
# This canvas handles game keys. On a Chinese input layout, Tk otherwise
# receives VK_PROCESSKEY (229) while the IME consumes the letter for composition.
root.update_idletasks()
ime=ctypes.windll.imm32.ImmAssociateContextEx
ime.argtypes=[wintypes.HWND,wintypes.HANDLE,wintypes.DWORD]
for widget in (root,pad):
    ime(widget.winfo_id(),None,1)
pad.focus_set()
pad.create_text(45,48,anchor="w",text="TRAINING ROOM",fill="#b9eee0",font=("Segoe UI",28,"bold"))
pad.create_text(46,100,anchor="w",text="Walk to the green beacon on your right. Use WASD.",fill="white",font=("Segoe UI",18))
pad.create_rectangle(720,270,810,370,fill="#42dd99",outline="")
player=pad.create_oval(210,300,240,330,fill="#ffcc78",outline="")
stamp=pad.create_text(46,602,anchor="w",fill="#aac6cf",font=("Consolas",12))
def record(e):
    entry=dict(t=time.time(),kind=str(e.type),key=e.keysym,vk=e.keycode,num=str(e.num))
    with a.events.open("a",encoding="utf-8") as f:f.write(json.dumps(entry)+"\n")
    if e.type==tk.EventType.KeyPress:
        dx,dy={"w":(0,-3),"a":(-3,0),"s":(0,3),"d":(3,0)}.get(e.keysym.lower(),(0,0))
        pad.move(player,dx,dy)
for evt in ("<KeyPress>","<KeyRelease>","<ButtonPress>","<ButtonRelease>"):
    root.bind(evt,record)
def tick():
    pad.itemconfigure(stamp,text=f"Local test window   {time.monotonic():.1f}")
    root.after(100,tick)
tick()
root.mainloop()

