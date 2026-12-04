"""Verify automatic capture and manual finalization with a moving, audible test window.

Usage: python tests/recording_media.py path/to/Checks.exe path/to/Lumine2
Requires an unlocked Windows desktop and ffmpeg, ffplay and ffprobe on PATH.
"""
import array
import base64
import ctypes
import http.server
import json
import math
import re
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import threading
import time
import uuid


class Model(http.server.BaseHTTPRequestHandler):
    frames = 0
    jpeg = b""

    def log_message(self, *args):
        pass

    def reply(self, body):
        data = json.dumps(body).encode()
        self.send_response(200)
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def do_GET(self):
        self.reply({"status": "ok", "reasoning": False})

    def do_POST(self):
        body=self.rfile.read(int(self.headers.get("Content-Length", 0)))
        if self.path == "/reset":
            self.reply({})
        else:
            Model.frames += 1
            url=json.loads(body)["messages"][-1]["content"][0]["image_url"]
            if isinstance(url,dict):url=url["url"]
            Model.jpeg=base64.b64decode(url.split(",",1)[1])
            time.sleep(.1)
            action = "<|action_start|>0 0 0" + "<|action_sep|>" * 6 + "<|action_end|>"
            self.reply({"choices": [{"message": {"content": action}}]})


def run(*args):
    return subprocess.check_output([str(a) for a in args])


def tone_level(samples, hz):
    omega = 2 * math.pi * hz / 8000
    re = sum(v * math.cos(omega*i) for i,v in enumerate(samples))
    im = sum(v * math.sin(omega*i) for i,v in enumerate(samples))
    return math.hypot(re, im) / len(samples)

def game_color_fraction(path,skip=()):
    pixels=run("ffmpeg","-v","error",*skip,"-i",path,"-frames:v","1","-vf",
               "scale=1280:720,crop=320:82:930:74","-pix_fmt","rgb24","-f","rawvideo","-")
    return sum(abs(r-17)<9 and abs(g-68)<9 and abs(b-136)<9
               for r,g,b in zip(pixels[::3],pixels[1::3],pixels[2::3]))/(len(pixels)//3)


def check_movie(path, fps):
    data = json.loads(run("ffprobe", "-v", "error", "-show_streams", "-of", "json", path))
    video, audio = [next(t for t in data["streams"] if t["codec_type"] == k) for k in ("video", "audio")]
    assert video["codec_name"] == "h264" and video["r_frame_rate"] == f"{fps}/1", video
    assert audio["codec_name"] == "aac" and audio["channels"] == 2 and audio["sample_rate"] == "48000", audio
    assert abs(float(audio["duration"])-float(video["duration"])) < .25
    assert 1 < float(video["duration"]) < 20
    samples = array.array("h", run("ffmpeg","-v","error","-ss","1","-i",path,"-t","0.5","-vn","-ar","8000","-ac","1","-f","s16le","-"))
    signal, other = tone_level(samples,523), tone_level(samples,1009)
    assert signal > 10 and other < signal*.04, (signal, other)
    mbps = int(video["bit_rate"])/1e6
    if fps == 30:
        trace = subprocess.run(["ffmpeg","-i",str(path),"-map","0:v","-c","copy","-bsf:v","trace_headers",
                                "-f","null","-"],capture_output=True,check=True).stderr
        base = None
        quantizers = []
        for field, value in re.findall(rb"(pic_init_qp_minus26|slice_qp_delta)\s+\S+ = (-?\d+)", trace):
            if field == b"pic_init_qp_minus26":
                base = 26 + int(value)
            else:
                quantizers.append(base + int(value))
        assert len(quantizers) >= 30 and set(quantizers) == {23}, set(quantizers)
    else:
        assert 7 < mbps < 24, mbps
    print(f'{path.name}: {video["width"]}x{video["height"]}, {fps} fps, {mbps:.2f} Mbps, AAC {int(audio["bit_rate"])/1000:.0f} kbps',flush=True)


with tempfile.TemporaryDirectory(prefix="lumine-record-") as temp, http.server.ThreadingHTTPServer(("127.0.0.1",0), Model) as model:
    root = Path(temp)
    checks = Path(shutil.copy2(sys.argv[1],root))
    subprocess.run([str(checks),"record-settings"],check=True)
    runtime = Path(sys.argv[2]).resolve()
    title = "Lumine recording QA " + uuid.uuid4().hex
    media = root/"motion.mkv"
    run("ffmpeg","-v","error","-f","lavfi","-i","testsrc2=size=1280x720:rate=60,noise=alls=22:allf=t,drawbox=x=iw-490:y=0:w=490:h=240:color=0x114488:t=fill",
        "-f","lavfi","-i","sine=frequency=523","-t","4","-c:v","libx264","-threads","4","-preset","ultrafast","-c:a","pcm_s16le",media)
    run("ffmpeg","-v","error","-f","lavfi","-i","sine=frequency=1009:duration=2",root/"other.wav")
    playback = subprocess.Popen(["ffplay","-v","error","-loop","0","-window_title",title,str(media)])
    distractor = subprocess.Popen([sys.executable,"-c","import sys,winsound,time;winsound.PlaySound(sys.argv[1],winsound.SND_FILENAME|winsound.SND_LOOP|winsound.SND_ASYNC);time.sleep(45)",str(root/"other.wav")])
    threading.Thread(target=model.serve_forever,daemon=True).start()
    try:
        hwnd = 0
        for _ in range(100):
            hwnd = ctypes.windll.user32.FindWindowW(None,title)
            if hwnd:break
            time.sleep(.1)
        assert hwnd, "test window did not open"
        subprocess.run([str(checks),"record-flow",str(hwnd),str(model.server_port),str(runtime)],check=True,timeout=55)
        movies = sorted((root/"LumineData"/"recordings").glob("*.mp4"))
        assert Model.frames and len(movies)==2 and not any("recording.mp4" in f.name for f in movies), (Model.frames,movies)
        for movie, fps in zip(movies,(30,60)):check_movie(movie,fps)
        jpeg=root/"model.jpg";jpeg.write_bytes(Model.jpeg)
        logs=list((root/"LumineData"/"logs"/"sessions").glob("*/session.jsonl"))
        assert len(logs)==1,logs
        records=[json.loads(line) for line in logs[0].read_text(encoding="utf-8").splitlines()]
        requests_by_step={r["step"]:r for r in records if r["event"]=="model_request"}
        responses={r["step"] for r in records if r["event"]=="model_response"}
        assert any(r["event"]=="batch_end" and r["step"] in responses for r in records)
        def frame_file(row):
            image=row["payload"]["messages"][-1]["content"][0]["image_url"]
            return logs[0].parent/(image["url"] if isinstance(image,dict) else image)
        assert any(frame_file(r).read_bytes()==Model.jpeg for r in requests_by_step.values())
        fractions=[game_color_fraction(jpeg)]+[game_color_fraction(movie,("-ss","2")) for movie in movies]
        assert fractions[0]>.98 and fractions[1]<.3,fractions
        # Standalone recording has a compact badge above the larger session HUD region.
        crop=run("ffmpeg","-v","error","-ss","2","-i",movies[1],"-frames:v","1","-vf",
                 "scale=1280:720,crop=170:36:1070:25","-pix_fmt","rgb24","-f","rawvideo","-")
        assert sum(abs(r-17)<9 and abs(g-68)<9 and abs(b-136)<9
                   for r,g,b in zip(crop[::3],crop[1::3],crop[2::3])) < len(crop)//6, "standalone badge missing"
        print("PASS both recordings include HUD, model sees game pixels, separate process audio excluded")
    finally:
        model.shutdown()
        for proc in (playback,distractor):
            proc.terminate()
            proc.wait(5)
