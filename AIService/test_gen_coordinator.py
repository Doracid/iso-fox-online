"""Unit tests for the fast Coordinator Model (gen_coordinator.py)."""
import json
from pathlib import Path
import tempfile
import threading
import unittest

import combat_trace
import gen_coordinator as coordinator
import gen_scheduler
import workshop_form
from drawn_animation import ArtError


class ChatCoordinatorTests(unittest.TestCase):
    def test_demo_chat_manifest_has_locked_contract(self):
        with tempfile.TemporaryDirectory() as tmp:
            trace = combat_trace.Trace(Path(tmp) / ("a" * 32), "星焰狐灵", "demo")
            manifest = coordinator.coordinate_chat("星焰狐灵", None, trace, demo=True)
            self.assertEqual(manifest["pipeline"], "chat")
            self.assertEqual(manifest["source"], "demo")
            self.assertEqual(manifest["route"], "dual")
            self.assertTrue(manifest["weaponOrOrgan"])
            self.assertIn(manifest["weaponOrOrgan"], manifest["locked_constraints"])
            self.assertEqual(trace.record["steps"][0]["worker"], "coordinator")

    def test_live_chat_manifest_validates_subject_sanitizes_ground_and_passes_model_override(self):
        captured = {}

        def fake_ask(system, user, label, reference, *, worker=None, max_tokens=None, model_override=None, cancel_event=None):
            captured.update(worker=worker, max_tokens=max_tokens, model_override=model_override)
            return json.dumps({
                "name": "冰晶列车",
                "subject": "冰晶列车",
                "subjectKind": "object",
                "weaponOrOrgan": "车头寒冰撞角与蒸汽炮口",
                "palette": "冰蓝车体 + 银白描边 + 亮青蒸汽高光",
                "silhouette": "低重心流线装甲机车轮廓",
                "appearance": "在深靛蓝月夜地砖上的迷你冰晶列车，深色清晰外描边，车头带寒冰撞角与蒸汽炮口",
                "needsMelee": True,
                "needsRanged": False,
                "skillDirectives": "左键突进撞击，关闭右键",
            }, ensure_ascii=False)

        with tempfile.TemporaryDirectory() as tmp:
            trace = combat_trace.Trace(Path(tmp) / ("b" * 32), "一辆冰晶列车，不要右键", "game")
            manifest = coordinator.coordinate_chat(
                "一辆冰晶列车，不要右键", fake_ask, trace,
                room_rules={"free_mode": True},
                settings={"coordinator_model": "fast-coord-v1"},
            )
            self.assertEqual(captured, {"worker": "coordinator", "max_tokens": 900, "model_override": "fast-coord-v1"})
            self.assertEqual(manifest["route"], "melee_only")
            self.assertTrue(manifest["subject"]["standalone"])
            self.assertNotIn("地砖", manifest["appearance"])
            self.assertIn("车头寒冰撞角", manifest["base_prompt"])

    def test_chat_coordinator_rejects_invented_driver_then_retries_and_succeeds(self):
        replies = iter([
            json.dumps({
                "name": "装甲战车",
                "subject": "装甲战车",
                "subjectKind": "object",
                "weaponOrOrgan": "主炮",
                "palette": "铁灰与亮橙",
                "silhouette": "重装履带车",
                "appearance": "装甲战车，里面坐着一名勇敢的驾驶员操纵炮塔",
                "needsMelee": False,
                "needsRanged": True,
                "skillDirectives": "右键开炮",
            }, ensure_ascii=False),
            json.dumps({
                "name": "装甲战车",
                "subject": "装甲战车",
                "subjectKind": "object",
                "weaponOrOrgan": "车顶双联主炮与前部冲撞铲",
                "palette": "深铁灰配暖橙能量纹",
                "silhouette": "重装履带自主战车轮廓",
                "appearance": "厚重铁灰履带装甲战车本体，车顶装有发光暖橙主炮与前部冲撞铲，清晰深色外描边",
                "needsMelee": False,
                "needsRanged": True,
                "skillDirectives": "右键开炮",
            }, ensure_ascii=False),
        ])

        def fake_ask(system, user, label, reference):
            return next(replies)

        with tempfile.TemporaryDirectory() as tmp:
            trace = combat_trace.Trace(Path(tmp) / ("c" * 32), "一辆装甲战车，右键开炮", "game")
            manifest = coordinator.coordinate_chat("一辆装甲战车，右键开炮", fake_ask, trace)
            self.assertIsNotNone(manifest)
            self.assertEqual(manifest["route"], "ranged_only")
            self.assertNotIn("驾驶员", manifest["appearance"])

    def test_chat_coordinator_gracefully_falls_back_on_error_but_propagates_cancellation(self):
        with tempfile.TemporaryDirectory() as tmp:
            trace = combat_trace.Trace(Path(tmp) / ("d" * 32), "星辰法师", "game")
            manifest = coordinator.coordinate_chat(
                "星辰法师", lambda *a, **kw: (_ for _ in ()).throw(RuntimeError("upstream timeout")), trace
            )
            self.assertIsNone(manifest)
            self.assertTrue(any("降级" in s["title"] for s in trace.record["steps"]))

            cancelled = threading.Event()
            cancelled.set()
            with self.assertRaises(gen_scheduler.JobCancelledError):
                coordinator.coordinate_chat("星辰法师", lambda *a, **kw: "{}", trace, cancel_event=cancelled)

    def test_constrained_blueprint_prompt_includes_locked_contract(self):
        manifest = coordinator.demo_chat_manifest("星焰狐灵")
        prompt = coordinator.build_constrained_chat_blueprint_prompt("星焰狐灵", {"skill_point_limit": 200}, manifest)
        self.assertIn("协调器锁定契约", prompt)
        self.assertIn(manifest["weaponOrOrgan"], prompt)


class WorkshopCoordinatorTests(unittest.TestCase):
    def test_appearance_only_workshop_uses_zero_llm_fast_path(self):
        spec = workshop_form.normalize_workshop_spec(workshop_form.PRESETS[3]["spec"])
        called = False

        def must_not_call(*args, **kwargs):
            nonlocal called
            called = True
            return "{}"

        with tempfile.TemporaryDirectory() as tmp:
            trace = combat_trace.Trace(Path(tmp) / ("e" * 32), spec["description"], "workshop_game")
            manifest = coordinator.coordinate_workshop(spec, must_not_call, trace, demo=False)
            self.assertFalse(called)
            self.assertEqual(manifest["source"], "fast_path")
            self.assertEqual(manifest["route"], "appearance_only")
            self.assertFalse(manifest["needs_melee"])
            self.assertFalse(manifest["needs_ranged"])

    def test_combat_workshop_coordinator_and_action_assembly(self):
        spec = workshop_form.normalize_workshop_spec(workshop_form.PRESETS[2]["spec"])

        def fake_ask(system, user, label, reference, *, worker=None, max_tokens=None):
            return json.dumps({
                "category": "人形",
                "silhouette": "宽檐巫师帽配浮空星晶短杖的灵巧剪影",
                "weaponOrOrgan": "浮空星晶短杖",
                "palette": "午夜深蓝 + 暖金星芒 + 翠青高光",
                "basePrompt": "戴着宽檐午夜蓝尖顶巫师帽、穿着星空长袍、手持浮空星晶短杖的小魔女，深色清晰外描边",
            }, ensure_ascii=False)

        with tempfile.TemporaryDirectory() as tmp:
            trace = combat_trace.Trace(Path(tmp) / ("f" * 32), spec["description"], "workshop_game")
            manifest = coordinator.coordinate_workshop(spec, fake_ask, trace, demo=False)
            self.assertEqual(manifest["source"], "coordinator")
            self.assertEqual(manifest["weaponOrOrgan"], "浮空星晶短杖")

            sys_p, usr_p = coordinator.workshop_action_director_prompt(spec, manifest)
            self.assertIn("浮空星晶短杖", usr_p)
            self.assertIn("meleeArt", usr_p)
            self.assertIn("rangedArt", usr_p)

            action_reply = json.dumps({
                "meleeArt": {
                    "title": "星杖弧扫",
                    "motion": "举起浮空星晶短杖蓄势后向前挥出灼热星弧",
                    "origin": "星晶短杖杖尖",
                    "effect": "暖金赤橙扇形像素斩痕",
                    "placement": "body",
                },
                "rangedArt": {
                    "title": "裂星晶弹",
                    "motion": "前推浮空星晶短杖连续射出两枚菱形星弹",
                    "origin": "星晶短杖核心",
                    "effect": "高饱和翠金菱形分裂星弹",
                },
            }, ensure_ascii=False)
            plan = coordinator.assemble_workshop_plan(manifest, action_reply, spec)
            self.assertEqual(plan["subject"]["weaponOrOrgan"], "浮空星晶短杖")
            self.assertEqual(plan["meleeArt"]["title"], "星杖弧扫")
            self.assertEqual(plan["rangedArt"]["title"], "裂星晶弹")

    def test_blind_review_regressions_phase2(self):
        import gen_workers
        # 1. String booleans & "无" weapon normalization
        manifest = coordinator.validate_chat_manifest({
            "name": "小石像",
            "subject": "小石像",
            "subjectKind": "object",
            "weaponOrOrgan": "无",
            "palette": "青灰石纹配暖金符文",
            "silhouette": "圆润石像",
            "appearance": "表面刻有暖金符文的圆润小石像本体，轮廓清晰",
            "needsMelee": "false",
            "needsRanged": "false",
            "skillDirectives": "纯外观",
        }, "纯外观小石像")
        self.assertEqual(manifest["route"], "appearance_only")
        self.assertNotIn("固定随身武器", manifest["base_prompt"])

        # 2. _call_ask never replays a live call when ask raises TypeError
        calls = 0

        def broken_ask(system, user, label, reference, *, worker=None):
            nonlocal calls
            calls += 1
            raise TypeError("internal bug")

        with self.assertRaises(TypeError):
            coordinator._call_ask(broken_ask, "s", "u", "l", None, worker="coordinator")
        self.assertEqual(calls, 1)

        # 3. bind_worker tolerates explicit worker/cancel_event kwargs & WorkerTrace forwards attributes
        seen = {}
        bound = gen_workers.bind_worker(lambda a, worker=None, cancel_event=None: seen.update(a=a, w=worker), "w1", None)
        bound("ok", worker="override")
        self.assertEqual(seen, {"a": "ok", "w": "w1"})

        with tempfile.TemporaryDirectory() as tmp:
            trace = combat_trace.Trace(Path(tmp) / ("9" * 32), "测试", "demo")
            wt = gen_workers.WorkerTrace(trace, "base_art", None)
            self.assertEqual(wt.record["description"], "测试")
            self.assertEqual(wt.folder, trace.folder)

        # 4. External cancellation beats secondary error in run_parallel_wave
        ext_cancel = threading.Event()
        gate = threading.Event()

        def task_a():
            gate.wait(2)
            gen_workers.check_cancelled(ext_cancel)

        def task_b():
            ext_cancel.set()
            gate.set()
            raise RuntimeError("socket closed after cancel")

        with self.assertRaises(gen_scheduler.JobCancelledError):
            gen_workers.run_parallel_wave({"a": task_a, "b": task_b}, cancel_event=ext_cancel)

        # 5. Workshop demo anchors follow Unity bottom-left Y convention (row 0 down < row 4 up)
        spec = workshop_form.normalize_workshop_spec(workshop_form.PRESETS[0]["spec"])
        with tempfile.TemporaryDirectory() as tmp:
            trace = combat_trace.Trace(Path(tmp) / ("8" * 32), spec["description"], "workshop_demo")
            sheet = combat_trace.demo_sheet("melee")
            _, anchors = workshop_form._locate_slot_anchors(
                "melee", sheet, sheet, {"title": "斩", "origin": "刀尖", "motion": "挥斩", "placement": "body"},
                spec, None, trace, True
            )
            self.assertLess(anchors[0]["y"], anchors[4]["y"])


if __name__ == "__main__":
    unittest.main()
