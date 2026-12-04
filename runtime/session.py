"""Window-scoped Lumine 2 inference worker. UTF-8 JSON lines over anonymous pipes."""
import argparse
import base64
import contextlib
from datetime import datetime, timezone
import hashlib
from concurrent.futures import ThreadPoolExecutor
import json
from pathlib import Path
import queue
import sys
import threading
import time
from urllib.parse import urlsplit

import requests
import win32gui
import win32process
from windows_capture import WindowsCapture, Frame, InternalCaptureControl

from lumine2_client.cli import build_system_prompt, load_prompt
from lumine2_client.env.game_env import GeneralGameEnv
from lumine2_client.model.action_protocol import parse_output
from lumine2_client.model.client import ModelClient
from lumine2_client.model.inference import process_frame

wire = sys.stdout
sys.stdout = sys.stderr
write_lock = threading.Lock()
SLOW_REPLY_SECONDS = 2.0


def emit(event, **data):
    with write_lock:
        wire.write(json.dumps(dict(event=event, **data), ensure_ascii=True) + "\n")
        wire.flush()


class EndSession(Exception):
    pass


class InterruptedBatch(Exception):
    pass


def model_exchange(request, reply=None):
    """A single API exchange. Image URLs are relative to the session folder."""
    row = dict(step=request["step"], version=request["version"], input=request["payload"],
               output=None, started_at=request["time"], finished_at=None,
               status=None, duration_ms=None, outcome="interrupted")
    if reply is not None:
        row.update(finished_at=reply["time"], duration_ms=reply.get("ms"))
        if reply["event"] == "model_response":
            row.update(output=reply["body"], status=reply["status"],
                       outcome="completed" if 200 <= reply["status"] < 300 else "http_error")
        else:
            row.update(outcome="request_error", error=reply["detail"])
    return row


class SessionJournal:
    def __init__(self, folder=None):
        self.folder = folder
        self.lock = threading.RLock()
        self.turn = threading.local()
        self.out = None
        self.model_out = None
        self.pending = {}

    def write_exchange(self, request, reply=None):
        if self.model_out is None:
            self.model_out = (self.folder / "model-io.jsonl").open("a", encoding="utf-8", buffering=1)
        row = model_exchange(request, reply)
        self.model_out.write(json.dumps(row, ensure_ascii=False, separators=(",", ":")) + "\n")

    def close(self):
        with self.lock:
            try:
                for request in self.pending.values():
                    self.write_exchange(request)
            except OSError as exc:
                emit("journalError", detail=str(exc))
            finally:
                self.pending.clear()
                self.folder = None
                for stream in (self.out, self.model_out):
                    if stream is not None:
                        with contextlib.suppress(OSError):
                            stream.close()
                self.out = self.model_out = None

    def failed(self, exc):
        with self.lock:
            if self.folder is not None:
                self.close()
                emit("journalError", detail=str(exc))

    def write(self, event, **data):
        with self.lock:
            if self.folder is None:
                return
            try:
                if self.out is None:
                    self.folder.mkdir(parents=True, exist_ok=True)
                    self.out = (self.folder/"session.jsonl").open("a", encoding="utf-8", buffering=1)
                row = dict(time=datetime.now(timezone.utc).isoformat(timespec="milliseconds"), event=event, **data)
                self.out.write(json.dumps(row, ensure_ascii=False, separators=(",",":"))+"\n")
                if event == "model_request":
                    self.pending[(row["version"], row["step"])] = row
                elif event in ("model_response", "request_error"):
                    request = self.pending.pop((row["version"], row["step"]), None)
                    if request is not None:
                        self.write_exchange(request, row)
            except (OSError, TypeError, ValueError) as exc:
                self.failed(exc)

    def request(self, encoded, turn):
        if self.folder is None:
            return
        try:
            payload = json.loads(encoded)
            for message in payload["messages"]:
                if not isinstance(message["content"], list):
                    continue
                for item in message["content"]:
                    if item.get("type") != "image_url":
                        continue
                    holder = item["image_url"] if isinstance(item["image_url"],dict) else item
                    key = "url" if holder is not item else "image_url"
                    image = base64.b64decode(holder[key].split(",",1)[1],validate=True)
                    relative = "frames/"+hashlib.sha256(image).hexdigest()+".jpg"
                    target = self.folder/relative
                    if not target.exists():
                        target.parent.mkdir(parents=True,exist_ok=True)
                        temp = target.with_suffix(".tmp")
                        temp.write_bytes(image)
                        temp.replace(target)
                    holder[key] = relative
            self.write("model_request", **turn, payload=payload)
        except (OSError, ValueError, KeyError, TypeError) as exc:
            self.failed(exc)


class SessionClient(ModelClient):
    """Log model exchanges locally and publish separate request timing metrics."""

    def __init__(self, url, controls):
        super().__init__(url + "/v1/chat/completions", "Lumine2", timeout=120)
        self.stop = controls.stop
        self.journal = controls.journal
        self.metrics = queue.Queue(maxsize=256)
        self.metrics_done = threading.Event()
        threading.Thread(target=self._publish_metrics, daemon=True).start()

    def _publish_metrics(self):
        while not self.metrics_done.is_set() or not self.metrics.empty():
            try:
                fields = self.metrics.get(timeout=0.2)
            except queue.Empty:
                continue
            try:
                emit("api", **fields)
            except (OSError, ValueError):
                return

    def close(self):
        try:
            super().close()
        finally:
            self.metrics_done.set()

    def _request(self, method, url, **kwargs):
        start = time.monotonic()
        status = 0
        log_turn = urlsplit(url).path == "/v1/chat/completions" and self.journal.folder is not None
        turn = getattr(self.journal.turn,"context",{})
        if log_turn:
            self.journal.request(kwargs["data"], turn)
        try:
            response = super()._request(method, url, **kwargs)
            status = response.status_code
            if log_turn:
                try:
                    body = response.json()
                except ValueError:
                    body = response.text
                self.journal.write("model_response", **turn, status=status, ms=round((time.monotonic()-start)*1000), body=body)
            return response
        except requests.RequestException as exc:
            if log_turn:
                self.journal.write("request_error", **turn, detail=str(exc), ms=round((time.monotonic()-start)*1000))
            raise
        finally:
            if not self.stop.is_set():
                path = urlsplit(url).path
                if path in ("/health", "/reset", "/v1/chat/completions"):
                    with contextlib.suppress(queue.Full):
                        self.metrics.put_nowait(dict(method=method.upper(), path=path, status=status,
                                                     duration=int((time.monotonic() - start) * 1000)))

    def health(self):
        response = self._request("get", self.api_url.replace("/v1/chat/completions", "/health"), timeout=10)
        response.raise_for_status()
        return response.json()


class Controls:
    def __init__(self, goal, journal=None):
        self.journal = journal or SessionJournal()
        self.lock = threading.RLock()
        self.stop = threading.Event()
        self.editing = threading.Event()
        self.paused = threading.Event()
        self.pause_version = 0
        self.edit_request = 0
        self.goal = goal
        self.version = 1
        self.last_frame = None

    def snapshot(self):
        with self.lock:
            return self.version, self.goal

    def read(self):
        try:
            for line in sys.stdin:
                command = json.loads(line)
                if command.get("cmd") in ("stop","pause","editing","goal","recording"):
                    self.journal.write("operator", command=command)
                if command.get("cmd") == "stop":
                    break
                if command.get("cmd") == "pause":
                    with self.lock:
                        if command["active"] and not self.paused.is_set():
                            self.version += 1  # Invalidate both the in-flight reply and any retained input batch.
                            self.pause_version = self.version
                            self.last_frame = None
                            self.paused.set()
                        elif not command["active"]:
                            self.paused.clear()
                if command.get("cmd") == "editing":
                    with self.lock:
                        if command["active"]:
                            self.edit_request = command["request"]
                            self.editing.set()
                        else:
                            self.editing.clear()
                if command.get("cmd") == "preview":
                    with self.lock:
                        frame = self.last_frame
                    if frame is not None:
                        emit("preview", step=frame[0], jpeg=frame[1])
                if command.get("cmd") == "goal":
                    goal = command.get("text", "").strip()
                    if goal:
                        with self.lock:
                            self.version += 1
                            self.goal = goal
                            self.last_frame = None
                            version = self.version
                        emit("accepted", version=version, goal=goal)
        finally:
            self.stop.set()


class WindowGame(GeneralGameEnv):
    """Capture a single HWND. Never fall back to desktop or monitor capture."""
    def __init__(self, hwnd, pid, controls):
        self.target = hwnd
        self.pid = pid
        self.controls = controls
        self.batch_version = None
        self.batch_step = None
        self.scrolling = False
        self.request_frame = threading.Event()
        self.request_frame.set()
        super().__init__(stop_event=controls.stop)
        self.game_hwnd = hwnd
        self.game_pid = pid

    def _init_capture(self):
        capture = WindowsCapture(window_hwnd=self.target, cursor_capture=True)
        self.window_capture = capture

        @capture.event
        def on_frame_arrived(frame: Frame, capture_control: InternalCaptureControl):
            # Static windows may produce only one frame. Keep the most recent
            # image at the model observation rate, including the initial frame.
            previous = self.frame_captured_monotonic
            if not self.request_frame.is_set() and previous is not None and time.monotonic() - previous < 0.18:
                return
            self.request_frame.clear()
            try:
                self._store_frame(frame.convert_to_bgr().frame_buffer)
            except Exception as exc:
                self._capture_failed(exc)

        @capture.event
        def on_closed():
            self.capture_closed.set()

        self.capture_control = capture.start_free_threaded()

    def valid(self):
        return (win32gui.IsWindow(self.target)
                and win32process.GetWindowThreadProcessId(self.target)[1] == self.pid)

    def focused(self):
        if not self.valid():
            raise EndSession("目标窗口已关闭")
        return (not self.controls.paused.is_set() and not self.controls.editing.is_set() and not win32gui.IsIconic(self.target)
                and win32gui.GetForegroundWindow() == self.target)

    def _assert_game_focus(self):
        if not self.focused() or self.controls.snapshot()[0] != self.batch_version:
            raise InterruptedBatch()
        if self.scrolling and not self.cursor_over_target():
            raise InterruptedBatch()

    def cursor_over_target(self):
        hit = win32gui.WindowFromPoint(win32gui.GetCursorPos())
        return hit == self.target or win32gui.IsChild(self.target, hit)

    def _set_key(self, key, pressed):
        if pressed and key in {"LMB", "RMB", "MMB"}:
            if not self.cursor_over_target():
                # GeneralGameEnv records a pending press before calling us.
                # This press never reached Windows and needs no matching release.
                self.active_keys.discard(key)
                raise InterruptedBatch()
        super()._set_key(key, pressed)
        self.controls.journal.write("key", step=getattr(self,"batch_step",None), key=key, down=pressed)

    def _execute_one_step(self, action):
        # Publish a new goal between input slices. Once "accepted" is emitted,
        # no press or movement from the previous goal can race past that event.
        with self.controls.lock:
            mouse, keys = action
            if any(key.lower() in {"ctrl", "ctrlleft", "ctrlright"} for key in keys):
                action = mouse, [key for key in keys if key.lower() != "f11"]
            self.scrolling = bool(action[0][2])
            try:
                self._assert_game_focus()
                super()._execute_one_step(action)
                self.controls.journal.write("input_slice", step=self.batch_step, mouse=action[0], held=action[1])
            finally:
                self.scrolling = False

    def observation(self):
        self.request_frame.set()
        return self._read_observation(check_age=False)[0]


def summarize(actions):
    keys = list(dict.fromkeys(key for _, held in actions for key in held))
    dx, dy, wheel = map(sum, zip(*(mouse for mouse, _ in actions)))
    parts = [" + ".join(keys).upper()] if keys else []
    if dx or dy:
        parts.append(f"鼠标 {dx:+d}, {dy:+d}")
    if wheel:
        parts.append(f"滚轮 {wheel:+d}")
    return " · ".join(parts) or "等待"


def infer(client, system, obs, index, version, controls):
    started = time.monotonic()
    controls.journal.turn.context = dict(step=index,version=version)
    jpeg = process_frame(obs)
    content = [{"type": "image_url", "image_url": "data:image/jpeg;base64," + jpeg}]
    reply = client.complete([{"role": "system", "content": system},
                             {"role": "user", "content": content}], observation_index=index)
    try:
        thought, actions = parse_output(reply)
    except (ValueError,RuntimeError) as exc:
        controls.journal.write("parse_error",step=index,version=version,detail=str(exc))
        raise
    controls.journal.write("decision",step=index,version=version,thought=thought,actions=actions)
    with controls.lock:
        if controls.version == version:
            controls.last_frame = (index, jpeg)
    return version, thought, actions, round((time.monotonic() - started) * 1000)


def reset_when_idle(client, controls):
    """A stopped client's last request may still be finishing on the GPU."""
    deadline = time.monotonic() + 120
    while not controls.stop.is_set():
        try:
            client.reset()
            return
        except RuntimeError as exc:
            cause = exc.__cause__
            response = getattr(cause, "response", None)
            if response is None or response.status_code != 409 or time.monotonic() >= deadline:
                raise
            emit("stage", value="等待上次推理结束")
            controls.stop.wait(0.2)
    raise EndSession("会话已停止")


def session_template(initial, mode):
    if initial.get("template"):
        template = Path(initial["template"]).read_text(encoding="utf-8-sig")
        if "<instruction>" not in template:
            # Keep the action grammar, leave the game's controls to the user's prompt.
            base = load_prompt("genshin_impact_cn", mode)
            prefix = base.split("**当前进行的游戏**", 1)[0]
            ending = base.rsplit("**运行模式**", 1)[1]
            template = prefix + "\n" + template + "\n\n**运行模式**" + ending
        template = template.replace("<thinking_mode>", "Adaptive Thinking" if mode == "reasoning" else "Instant")
    else:
        template = load_prompt(initial["preset"], mode)
    return template


def run(args, initial, controls):
    url = f"http://127.0.0.1:{args.port}"
    if not win32gui.IsWindow(args.hwnd) or win32process.GetWindowThreadProcessId(args.hwnd)[1] != args.pid:
        raise ValueError("选定的目标窗口已失效，请重新选择。")

    with SessionClient(url, controls) as client:
        health = client.health()
        controls.journal.write("model_ready",health=health)
        mode = "reasoning" if health["reasoning"] else "instant"
        template = session_template(initial, mode)
        client.server_reasoning = health["reasoning"]
        with contextlib.closing(WindowGame(args.hwnd, args.pid, controls)) as game:
            with ThreadPoolExecutor(max_workers=1, thread_name_prefix="model") as pool, contextlib.ExitStack() as release:
                release.callback(game._execute_no_op_action)
                current = 0
                seq = 0
                future = None
                ready_action = None
                had_focus = None
                released_request = None
                released_pause = 0
                errors = 0
                last_stage = None
                def stage(value):
                    nonlocal last_stage
                    if value != last_stage:
                        emit("stage", value=value)
                        last_stage = value

                while not controls.stop.is_set():
                    focused = game.focused()
                    if not focused:
                        game._execute_no_op_action()
                        with controls.lock:
                            paused = controls.paused.is_set()
                            if paused and released_pause != controls.pause_version:
                                released_pause = controls.pause_version
                                controls.journal.write("inputs_released",version=released_pause,reason="takeover")
                                emit("paused", version=released_pause)
                            if controls.editing.is_set() and released_request != controls.edit_request:
                                released_request = controls.edit_request
                                emit("inputsReleased", request=released_request)
                        if not paused:
                            stage("编辑目标，操作已暂停" if controls.editing.is_set() else "等待目标窗口获得焦点")
                        else:
                            last_stage = None
                        if had_focus is not False:
                            ready_action = None
                        had_focus = False
                        # A pre-switch observation can no longer drive input.
                        if future is not None and future.done():
                            controls.journal.write("discarded",step=seq,reason="paused_or_unfocused")
                            with contextlib.suppress(Exception):
                                future.result()
                            future = None
                        controls.stop.wait(0.05)
                        continue
                    if had_focus is False and future is not None:
                        if not future.done():
                            controls.stop.wait(0.02)
                            continue
                        with contextlib.suppress(Exception):
                            future.result()
                        controls.journal.write("discarded",step=seq,reason="focus_changed")
                        future = None
                    if had_focus is False:
                        stage("正在处理目标画面")
                    had_focus = True
                    version, goal = controls.snapshot()
                    if current != version:
                        ready_action = None
                        game._execute_no_op_action()
                        if future is not None:
                            if not future.done():
                                controls.stop.wait(0.02)
                                continue
                            with contextlib.suppress(Exception):
                                future.result()
                            controls.journal.write("discarded",step=seq,reason="goal_or_control_changed")
                            future = None
                        reset_when_idle(client, controls)
                        system = build_system_prompt(template, goal, health.get("reasoning_history_rounds"))
                        current = version
                        errors = 0
                        emit("applied", goal=goal, version=current)
                        stage("正在处理目标画面")
                    if future is not None:
                        if not future.done():
                            if time.monotonic() - sent_at >= SLOW_REPLY_SECONDS:
                                stage("等待模型回复")
                            controls.stop.wait(0.008)
                            continue
                        try:
                            result_version, thought, actions, ms = future.result()
                        except (requests.RequestException, ValueError, RuntimeError) as exc:
                            errors += 1
                            if errors >= 3:
                                raise
                            stage(f"重试推理（{errors}/3） · {exc}")
                            future = None
                            controls.stop.wait(0.3 * errors)
                            continue
                        future = None
                        if result_version != controls.snapshot()[0]:
                            controls.journal.write("discarded",step=seq,reason="stale_version")
                            continue
                        errors = 0
                        ready_action = actions
                        stage("运行中")
                        emit("result", thought=thought, action=summarize(actions), ms=ms,
                             step=seq, version=result_version)
                    frame = game.observation()
                    if not game.focused() or current != controls.snapshot()[0]:
                        if ready_action is not None:
                            controls.journal.write("discarded",step=seq,reason="focus_or_version_changed")
                        ready_action = None
                        continue
                    seq += 1
                    sent_at = time.monotonic()
                    future = pool.submit(infer, client, system, frame, seq, current, controls)
                    if ready_action is not None:
                        game.batch_version = current
                        game.batch_step = seq-1
                        try:
                            def keep_inputs():
                                if (not future.done() or future.exception() is not None or
                                        controls.stop.is_set() or controls.snapshot()[0] != current or not game.focused()):
                                    return False
                                return future.result()[0] == current
                            game.step(ready_action, keep_inputs=keep_inputs)
                            controls.journal.write("batch_end",step=game.batch_step,status="executed")
                        except InterruptedBatch:
                            controls.journal.write("batch_end",step=game.batch_step,status="interrupted")
                            had_focus = False
                        finally:
                            ready_action = None


def main():
    p = argparse.ArgumentParser()
    for name in ("port", "hwnd", "pid"):
        p.add_argument("--" + name, required=True, type=int)
    args = p.parse_args()
    first = json.loads(sys.stdin.readline())
    journal = SessionJournal(Path(first["journal"]) if first.get("journal") else None)
    journal.write("session_start", schema=1, target_pid=args.pid, target_hwnd=args.hwnd,
                  **{k:v for k,v in first.items() if k!="journal"})
    controls = Controls(first["goal"],journal)
    threading.Thread(target=controls.read, daemon=True, name="launcher-control").start()
    try:
        run(args, first, controls)
    except (KeyboardInterrupt, EndSession) as exc:
        journal.write("stopped",detail=str(exc))
        emit("stopped", detail=str(exc))
    except Exception as exc:
        journal.write("error",detail=str(exc),type=type(exc).__name__)
        emit("error", detail=f"{type(exc).__name__}: {exc}")
        return 1
    finally:
        controls.stop.set()
        journal.write("session_end")
        journal.close()
    return 0


if __name__ == "__main__":
    sys.exit(main())

