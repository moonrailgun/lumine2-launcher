"""Deterministic input-boundary and capture contract checks, no desktop input emitted."""
import importlib.util
import io
import json
import queue
from pathlib import Path
import threading
import time
import unittest
import tempfile
from unittest import mock
import requests

spec=importlib.util.spec_from_file_location("launcher_session",Path(__file__).resolve().parents[1]/"runtime/session.py")
s=importlib.util.module_from_spec(spec);spec.loader.exec_module(s)

class GuardTests(unittest.TestCase):
    def test_journal_reconstructs_model_input_and_raw_reply(self):
        import base64, hashlib, http.server
        from pathlib import Path
        raw_image=b"exact captured JPEG bytes"
        captured=[]
        class Endpoint(http.server.BaseHTTPRequestHandler):
            def log_message(self,*args): pass
            def do_POST(self):
                captured.append(json.loads(self.rfile.read(int(self.headers["Content-Length"]))))
                self.send_response(200);self.end_headers()
                self.wfile.write(b'{"choices":[{"message":{"content":"raw action"}}]}')
        with tempfile.TemporaryDirectory() as folder, http.server.ThreadingHTTPServer(("127.0.0.1",0),Endpoint) as endpoint:
            self.assertTrue(hasattr(s,"SessionJournal"),"model calls must leave a durable session journal")
            thread=threading.Thread(target=endpoint.serve_forever,daemon=True);thread.start()
            try:
                c=s.Controls("test",s.SessionJournal(Path(folder)))
                with s.SessionClient(f"http://127.0.0.1:{endpoint.server_port}",c) as client:
                    client.server_reasoning=False
                    with mock.patch.object(s,"process_frame",return_value=base64.b64encode(raw_image).decode()), mock.patch.object(s,"parse_output",return_value=("",[])):
                        s.infer(client,"system",None,7,3,c)
                c.journal.close()
                records=[json.loads(l) for l in (Path(folder)/"session.jsonl").read_text(encoding="utf-8").splitlines()]
                req=next(r for r in records if r["event"]=="model_request")
                res=next(r for r in records if r["event"]=="model_response")
                lines=(Path(folder)/"model-io.jsonl").read_text(encoding="utf-8").splitlines()
                self.assertEqual(len(lines),1)
                exchange=json.loads(lines[0])
                self.assertEqual((exchange["step"],exchange["version"],exchange["status"]),(7,3,200))
                self.assertEqual(exchange["input"],req["payload"])
                self.assertEqual(exchange["output"],res["body"])
                self.assertEqual((req["step"],res["step"],res["version"]),(7,7,3))
                item=req["payload"]["messages"][-1]["content"][0]
                self.assertEqual((Path(folder)/item["image_url"]).read_bytes(),raw_image)
                self.assertEqual(Path(item["image_url"]).stem,hashlib.sha256(raw_image).hexdigest())
                item["image_url"]="data:image/jpeg;base64,"+base64.b64encode(raw_image).decode()
                self.assertEqual(req["payload"],captured[0])
                self.assertEqual(res["body"]["choices"][0]["message"]["content"],"raw action")
            finally:
                endpoint.shutdown()

    def test_model_log_preserves_transport_errors_and_interrupted_requests(self):
        with tempfile.TemporaryDirectory() as folder:
            journal=s.SessionJournal(Path(folder))
            for step in (1,2,3):
                journal.write("model_request",step=step,version=4,payload={"messages":[{"role":"user","content":str(step)}]})
            journal.write("request_error",step=2,version=4,detail="connection closed",ms=7)
            journal.write("model_response",step=1,version=4,status=503,ms=9,body={"error":"busy"})
            journal.write("operator",command={"cmd":"pause"})
            journal.close()
            rows={r["step"]:r for r in map(json.loads,(Path(folder)/"model-io.jsonl").read_text(encoding="utf-8").splitlines())}
            self.assertEqual(set(rows),{1,2,3})
            self.assertEqual((rows[1]["output"],rows[1]["status"]),({"error":"busy"},503))
            self.assertEqual((rows[2]["output"],rows[2]["error"],rows[2]["duration_ms"]),(None,"connection closed",7))
            self.assertEqual((rows[3]["output"],rows[3]["outcome"]),(None,"interrupted"))
            for step,row in rows.items():
                self.assertEqual(row["input"]["messages"][0]["content"],str(step))

    def test_running_stage_stays_stable_across_fast_frames_and_reports_a_slow_reply(self):
        controls=s.Controls("test")
        stages=[]; results=[]
        def emit(event,**data):
            if event=="stage": stages.append(data["value"])
            if event=="result":
                results.append(data["step"])
                if len(results)==5: controls.stop.set()
        def reply(client,system,frame,index,version,ctrl):
            time.sleep(.12 if index==3 else .002)
            return version,"",[((0,0,0),[])],2
        with mock.patch.object(s.win32gui,"IsWindow",return_value=True), mock.patch.object(s.win32process,"GetWindowThreadProcessId",return_value=(3,4)), \
             mock.patch.object(s,"SessionClient") as client, mock.patch.object(s,"WindowGame") as game, \
             mock.patch.object(s,"infer",side_effect=reply), mock.patch.object(s,"emit",side_effect=emit), mock.patch.object(s,"SLOW_REPLY_SECONDS",.05,create=True):
            client.return_value.__enter__.return_value.health.return_value={"reasoning":False}
            game.return_value.focused.return_value=True
            s.run(mock.Mock(port=8000,hwnd=3,pid=4),{"preset":"genshin_impact_cn"},controls)
        self.assertEqual(results,[1,2,3,4,5])
        self.assertEqual(stages,["正在处理目标画面","运行中","等待模型回复","运行中"])

    def test_all_six_presets_build_in_both_modes(self):
        presets=("genshin_impact","cyberpunk_2077","spider_man_2")
        for game in presets:
            for lang in ("cn","en"):
                for mode in ("instant","reasoning"):
                    template=s.session_template({"preset":f"{game}_{lang}"},mode)
                    result=s.build_system_prompt(template,"UNIQUE-GOAL",15)
                    self.assertIn("UNIQUE-GOAL",result)
                    self.assertNotIn("<instruction>",result)
                    self.assertNotIn("<history_rounds>",result)

    def test_short_custom_prompt_inherits_only_protocol(self):
        with tempfile.TemporaryDirectory(prefix="荧 资料 ") as folder:
            path=Path(folder)/"自定义玩法.txt"
            path.write_text("向前移动使用 Up。",encoding="utf-8-sig")
            template=s.session_template({"template":str(path)},"reasoning")
            self.assertIn("向前移动使用 Up。",template)
            self.assertIn("<|action_start|>",template)
            self.assertNotIn("向前移动: W",template)
            self.assertIn("测试",s.build_system_prompt(template,"测试",15))
            path.write_text("<thinking_mode> / <instruction>",encoding="utf-8")
            template=s.session_template({"template":str(path)},"instant")
            self.assertEqual(s.build_system_prompt(template,"独立目标"),"Instant / 独立目标")
    def make_game(self):
        c=s.Controls("old")
        with mock.patch.object(s.WindowGame,"_init_capture"):
            g=s.WindowGame(123,456,c)
        g.batch_version=1
        self.addCleanup(g.close)
        return c,g

    def test_capture_selects_exact_hwnd(self):
        c,g=self.make_game()
        with mock.patch.object(s,"WindowsCapture",autospec=True) as capture:
            g._init_capture()
            capture.assert_called_once_with(window_hwnd=123,cursor_capture=True)
            capture.return_value.start_free_threaded.assert_called_once()

    def test_target_closed_or_reused(self):
        c,g=self.make_game()
        with mock.patch.object(s.win32gui,"IsWindow",return_value=True),mock.patch.object(s.win32process,"GetWindowThreadProcessId",return_value=(9,999)):
            with self.assertRaises(s.EndSession):g.focused()

    def test_focus_loss_does_not_emit_a_key(self):
        c,g=self.make_game()
        with mock.patch.object(g,"focused",return_value=False),mock.patch.object(g,"_set_key") as key:
            with self.assertRaises(s.InterruptedBatch):g.step([((0,0,0),["w"])])
            key.assert_not_called()

    def test_edit_pause_blocks_input_while_game_still_has_focus(self):
        controls,game=self.make_game()
        with mock.patch.object(game,"valid",return_value=True),mock.patch.object(s.win32gui,"GetForegroundWindow",return_value=123),mock.patch.object(s.win32gui,"IsIconic",return_value=False):
            self.assertTrue(game.focused())
            controls.editing.set()
            with self.assertRaises(s.InterruptedBatch):game._assert_game_focus()
            controls.editing.clear()
            game._assert_game_focus()

    def test_manual_pause_blocks_model_input_after_editor_closes(self):
        controls, game = self.make_game()
        def command(line):
            with mock.patch.object(s.sys, "stdin", io.StringIO(line + "\n")):
                controls.read()
            controls.stop.clear()  # The single-line fixture closed its pipe.
        with mock.patch.object(game,"valid",return_value=True), mock.patch.object(s.win32gui,"GetForegroundWindow",return_value=123), mock.patch.object(s.win32gui,"IsIconic",return_value=False):
            command('{"cmd":"pause","active":true}')
            command('{"cmd":"editing","active":true,"request":1}')
            command('{"cmd":"editing","active":false}')
            self.assertFalse(game.focused(), "closing the editor must keep manual control")
            command('{"cmd":"pause","active":false}')
            self.assertTrue(game.focused())
            self.assertEqual(controls.goal, "old")
            with self.assertRaises(s.InterruptedBatch):
                game._assert_game_focus()  # A batch computed before takeover is stale even after resume.

    def test_model_cannot_activate_takeover_shortcut(self):
        _, game = self.make_game()
        events=[]
        with mock.patch.object(game,"focused",return_value=True), mock.patch.object(game,"_set_key",side_effect=lambda key,down:events.append((key,down))):
            game.step([((0,0,0),["ctrl","f11"])])
        self.assertIn(("ctrl", True), events)
        self.assertNotIn(("f11", True), events)

    def test_takeover_discards_slow_reply_releases_inputs_and_stops_while_paused(self):
        controls, game = self.make_game()
        commands = queue.Queue()
        paused = queue.Queue()
        started, finish, pressed = (threading.Event() for _ in range(3))
        screen = ["before"]
        observed, keys, failures = [], [], []
        def infer(client, system, frame, index, version, ctrl):
            observed.append(frame)
            if frame == "before":
                started.set()
                if not finish.wait(3):
                    raise AssertionError("old reply timed out")
            held = ["w"] if frame == "before" else ["a", "LMB"]
            return version, "", [((0,0,0), held)] * 6, 1
        def key(name, down):
            keys.append((name, down))
            if all((k, True) in keys for k in ["a","LMB"]):
                pressed.set()
        def emit(event, **data):
            if event == "paused":
                paused.put(set(game.active_keys))
        def run():
            try:
                s.run(mock.Mock(port=8000,hwnd=123,pid=456),{"preset":"genshin_impact_cn"},controls)
            except Exception as exc:
                failures.append(exc)
        def command(kind, **data):
            commands.put(json.dumps(dict(cmd=kind, **data)))
        with mock.patch.object(s.sys,"stdin",iter(commands.get,None)), mock.patch.object(s,"emit",side_effect=emit), \
             mock.patch.object(s,"infer",side_effect=infer), mock.patch.object(s,"SessionClient") as client, \
             mock.patch.object(s,"WindowGame",return_value=game), mock.patch.object(game,"observation",side_effect=lambda:screen[0]), \
             mock.patch.object(game,"_set_key",side_effect=key), mock.patch.object(s.win32gui,"IsIconic",return_value=False), \
             mock.patch.object(s.win32gui,"GetForegroundWindow",return_value=123), mock.patch.object(s.win32gui,"IsWindow",return_value=True), \
             mock.patch.object(s.win32process,"GetWindowThreadProcessId",return_value=(42,456)):
            client.return_value.__enter__.return_value.health.return_value={"reasoning":False}
            reader=threading.Thread(target=controls.read); worker=threading.Thread(target=run)
            reader.start();worker.start()
            try:
                self.assertTrue(started.wait(3))
                command("pause",active=True)
                self.assertEqual(paused.get(timeout=2),set())
                screen[0]="after";finish.set()
                time.sleep(.15)
                self.assertEqual(observed,["before"])
                command("pause",active=False)
                self.assertTrue(pressed.wait(3))
                command("pause",active=True)
                self.assertEqual(paused.get(timeout=2),set())
                self.assertNotIn(("w",True),keys)
                for k in ["a","LMB"]:
                    self.assertIn((k,False),keys)
                command("stop")
                worker.join(2)
                self.assertFalse(worker.is_alive())
                self.assertEqual(failures,[])
            finally:
                finish.set();commands.put(None);controls.stop.set()
                reader.join(3);worker.join(3)

    def test_goal_cutover_and_release(self):
        c,g=self.make_game()
        pressed=threading.Event()
        events=[]
        def key(k,down):
            events.append((c.snapshot()[0],k,down))
            if down:pressed.set()
        def change():
            self.assertTrue(pressed.wait(2))
            with c.lock:c.goal="new";c.version+=1
        t=threading.Thread(target=change);t.start()
        with mock.patch.object(g,"focused",return_value=True),mock.patch.object(g,"_set_key",side_effect=key):
            # Force a scheduling opportunity between slices, at the same point
            # as a real control message arriving from the non-activating HUD.
            orig=g._execute_one_step
            def step(action):
                orig(action);time.sleep(.008)
            with mock.patch.object(g,"_execute_one_step",side_effect=step):
                with self.assertRaises(s.InterruptedBatch):g.step([((0,0,0),["w"])]*6)
        t.join(2)
        self.assertEqual(events[0],(1,"w",True))
        self.assertEqual(events[-1],(2,"w",False))
        self.assertFalse(g.active_keys)
        self.assertFalse(any(v==2 and down for v,k,down in events))

    def test_mouse_press_outside_target_is_rejected(self):
        c,g=self.make_game()
        with mock.patch.object(s.win32gui,"GetCursorPos",return_value=(5,5)),mock.patch.object(s.win32gui,"WindowFromPoint",return_value=888),mock.patch.object(s.win32gui,"IsChild",return_value=False):
            with self.assertRaises(s.InterruptedBatch):g._set_key("LMB",True)

    def test_wheel_is_rechecked_after_cursor_movement(self):
        _,g=self.make_game()
        from lumine2_client.env import windows_input
        within=[True]
        def moved(*args):
            within[0]=False
            return True
        with mock.patch.object(g,"focused",return_value=True),mock.patch.object(g,"cursor_over_target",side_effect=lambda:within[0]),mock.patch.object(windows_input,"move_mouse",side_effect=moved),mock.patch.object(windows_input,"scroll") as wheel:
            with self.assertRaises(s.InterruptedBatch):g.step([((4,3,1),[])])
        wheel.assert_not_called()

    def test_busy_reset_is_retried(self):
        c=s.Controls("a")
        busy=requests.HTTPError()
        busy.response=requests.Response();busy.response.status_code=409
        retry=RuntimeError("busy");retry.__cause__=busy
        client=mock.Mock();client.reset.side_effect=[retry,None]
        with mock.patch.object(s,"emit"):
            s.reset_when_idle(client,c)
        self.assertEqual(client.reset.call_count,2)

    def test_stop_interrupts_reset(self):
        c=s.Controls("a");c.stop.set();client=mock.Mock()
        with self.assertRaises(s.EndSession):s.reset_when_idle(client,c)
        client.reset.assert_not_called()

if __name__=="__main__":unittest.main()

