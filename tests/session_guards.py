"""Deterministic input-boundary and capture contract checks, no desktop input emitted."""
import importlib.util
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

