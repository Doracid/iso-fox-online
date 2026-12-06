import unittest
from unittest.mock import Mock, patch
import base64
import json
import threading
import urllib.request
import urllib.error

import challenge_form
import combat_trace

BIRD = json.dumps({"name": "小鸟", "appearance": "圆润的小鸟本体，米白胸腹、棕色翅膀与金色喙，深色像素描边。",
                   "subject": "小鸟", "subjectKind": "creature", "right": "fly"}, ensure_ascii=False)


def fake_services():
    atlas = combat_trace.demo_sheet()
    return {"ask": Mock(return_value=BIRD), "base": Mock(return_value=(atlas, atlas))}


class ChallengeFormTests(unittest.TestCase):
    def test_dragon_has_mechanisms_without_attack_slots(self):
        design = challenge_form.plan("火龙，左键火球右键飞行", lambda system, user:
                                     '{"name":"火龙","appearance":"双翼火龙","left":"fireball","right":"fly"}')
        self.assertEqual((design["left"], design["right"]), (1, 2))
        self.assertNotIn("passive", design)
        art = challenge_form.appearance_spec(design)
        self.assertTrue(art["appearanceOnly"])
        self.assertEqual((art["slots"], art["passives"]), ([], []))

    def test_unsupported_mechanisms_and_invalid_legacy_bindings_are_rejected(self):
        for binding in ({"left": "attack"}, {"passive": "fireball"}, {"right": True}, {"passive": 99}):
            with self.subTest(binding=binding), self.assertRaises(ValueError):
                challenge_form.normalize({"name": "测试", "appearance": "", **binding})
        with self.assertRaises(ValueError):
            challenge_form.normalize({"name": "测试", "appearance": "", "speed": float("nan")})

    def test_old_bird_flight_moves_to_right_mouse_without_automatic_effects(self):
        design = challenge_form.normalize({"name": "云雀", "appearance": "小鸟", "left": "glide", "right": "dash", "passive": "fly"})
        self.assertEqual((design["left"], design["right"]), (5, 2))
        self.assertNotIn("passive", design)
        existing_flight = challenge_form.normalize({"name": "云雀", "appearance": "小鸟", "left": "dash", "right": "fly", "passive": "glide"})
        self.assertEqual((existing_flight["left"], existing_flight["right"]), (5, 2))

    def test_old_continuous_skill_moves_into_an_empty_mouse_slot(self):
        for mechanism in challenge_form.CONTINUOUS:
            design = challenge_form.normalize({"name": "旧角色", "appearance": "", "left": 0, "right": 5, "passive": mechanism})
            self.assertEqual((design["left"], design["right"]), (mechanism, 5))
            self.assertNotIn("passive", design)

    def test_legacy_empty_passive_is_discarded_and_continuous_skills_use_mouse_slots(self):
        for mechanism in ("fly", "glide", "light", "shield", "shrink", "float", "speed"):
            for binding in ("left", "right"):
                with self.subTest(mechanism=mechanism, binding=binding):
                    design = challenge_form.normalize({"name": "测试", "appearance": "", "passive": "none", binding: mechanism})
                    self.assertNotIn("passive", design)
                    self.assertEqual(design[binding], challenge_form.MECHANISMS.index(mechanism))

    def test_challenge_job_publishes_design_and_appearance(self):
        import server
        from tempfile import TemporaryDirectory
        from pathlib import Path
        with TemporaryDirectory() as directory:
            with patch.object(server, "WORKSHOP_DIR", Path(directory)), \
                 patch.object(server, "generation_services", return_value=fake_services()), \
                 patch.object(server, "generate_workshop_form") as workshop:
                server.JOBS["challenge-test"] = {"status": "running"}
                try:
                    reply = server.run_challenge_job("challenge-test", "小鸟", {})
                    self.assertEqual(reply["status"], "ready")
                    self.assertIn('"right": 2', reply["challenge_design"])
                    self.assertNotIn("passive", json.loads(reply["challenge_design"]))
                    self.assertTrue(base64.b64decode(reply["png_base64"]).startswith(b"\x89PNG"))
                    self.assertTrue(server.JOBS["challenge-test"]["playable_ready"])
                    workshop.assert_not_called()
                    record = json.loads((Path(directory) / "challenge-test" / "trace.json").read_text(encoding="utf-8"))
                    self.assertEqual(record["challenge_design"]["right"], 2)
                finally:
                    server.JOBS.pop("challenge-test", None)

    def test_challenge_result_survives_service_restart_and_repairs_old_bird(self):
        import server
        from tempfile import TemporaryDirectory
        from pathlib import Path
        with TemporaryDirectory() as directory, patch.object(server, "WORKSHOP_DIR", Path(directory)):
            folder = Path(directory) / ("b" * 32)
            folder.mkdir()
            (folder / "challenge-form.png").write_bytes(b"bird-png")
            record = {"mode": "challenge", "status": "ready", "steps": [{"title": "设计闯关角色机制", "status": "ready",
                "response": json.dumps({"name": "云雀", "appearance": "小鸟", "left": "glide", "right": "dash", "passive": "fly"})}]}
            (folder / "trace.json").write_text(json.dumps(record), encoding="utf-8")
            restored = server.durable_game_job(folder.name)
            self.assertEqual(json.loads(restored["challenge_design"])["right"], 2)
            self.assertNotIn("passive", json.loads(restored["challenge_design"]))
            record["challenge_design"] = {"name": "小鸟", "appearance": "小鸟", "left": 5, "right": 2}
            (folder / "trace.json").write_text(json.dumps(record), encoding="utf-8")
            self.assertEqual(json.loads(server.durable_game_job(folder.name)["challenge_design"])["left"], 5)
            self.assertEqual(restored["png_base64"], "YmlyZC1wbmc=")

    def test_phone_http_submit_poll_and_errors(self):
        import server
        settings = {"service_token": "", "model": server.ARK_MODEL}
        with patch.object(server, "configuration", return_value=settings), \
             patch.object(server, "combat_planner_config", return_value={}), \
             patch.object(server, "drawing_configured", return_value=True), \
             patch.object(server, "enqueue_challenge", return_value={"job_id": "a" * 32, "status": "queued", "queue_position": 1}) as enqueue:
            httpd = server.GenerationHTTPServer(("127.0.0.1", 0), server.Handler)
            thread = threading.Thread(target=httpd.serve_forever, daemon=True)
            thread.start()
            url = "http://127.0.0.1:" + str(httpd.server_address[1])
            try:
                request = urllib.request.Request(url + "/v1/challenge/forms",
                    data=json.dumps({"description": "火龙"}).encode(),
                    headers={"Content-Type": "application/json"})
                with urllib.request.urlopen(request) as reply:
                    self.assertEqual(reply.status, 202)
                    accepted = json.load(reply)
                    self.assertEqual(accepted["job_id"], "a" * 32)
                    self.assertEqual(accepted["status"], "queued")
                enqueue.assert_called_once_with("火龙", settings)
                server.JOBS["a" * 32] = {"status": "ready", "challenge_design": "{}"}
                with urllib.request.urlopen(url + "/v1/jobs/" + "a" * 32) as reply:
                    self.assertEqual(json.load(reply)["status"], "ready")
                blank = urllib.request.Request(url + "/v1/challenge/forms", data=b'{"description":""}',
                    headers={"Content-Type": "application/json"})
                with self.assertRaises(urllib.error.HTTPError) as error:
                    urllib.request.urlopen(blank)
                self.assertEqual(error.exception.code, 400)
            finally:
                server.JOBS.pop("a" * 32, None)
                httpd.shutdown()
                httpd.server_close()

    def test_phone_shares_generation_queue_and_publishes_terminal_result(self):
        import server
        from concurrent.futures import ThreadPoolExecutor
        from tempfile import TemporaryDirectory
        from pathlib import Path
        gate = threading.Event()

        def other_pipeline(job_id):
            if not gate.wait(5):
                raise AssertionError("queue test timed out")
            return {"status": "ready"}

        with TemporaryDirectory() as directory, ThreadPoolExecutor(1) as pool, \
             patch.object(server, "JOBS", {}), patch.object(server, "EXECUTOR", pool), \
             patch.object(server, "WORKSHOP_DIR", Path(directory)), \
             patch.object(server, "generation_services", return_value=fake_services()):
            try:
                other = server.enqueue_job("塔防生成", other_pipeline, (), pipeline="td")
                ack = server.enqueue_challenge("小鸟", {})
                self.assertEqual(ack["status"], "queued")
                self.assertEqual(ack["queue_position"], 1)
            finally:
                gate.set()
                pool.shutdown(wait=True)
            self.assertEqual(server.JOBS[other["job_id"]]["status"], "ready")
            reply = server.JOBS[ack["job_id"]]
            self.assertEqual(reply["status"], "ready")
            self.assertEqual(json.loads(reply["challenge_design"])["right"], 2)
            self.assertEqual(server.gen_scheduler.active_counts(server.JOBS), (0, 0))

    def test_compact_pipeline_calls_one_coordinator_and_one_drawing_even_for_short_appearance(self):
        from tempfile import TemporaryDirectory
        from pathlib import Path
        services = fake_services()
        services["ask"].return_value = BIRD.replace(json.loads(BIRD)["appearance"], "小鸟")
        with TemporaryDirectory() as directory:
            trace = combat_trace.Trace(Path(directory) / ("c" * 32), "小鸟", "challenge")
            order = []
            services["base"].side_effect = lambda *_a, **_kw: (order.append("drawing") or combat_trace.demo_sheet(), b"")
            design, png = challenge_form.generate("小鸟", services, trace, settings={"coordinator_model": "fast-model"},
                                                 preview=lambda _design: order.append("playable"))
            self.assertEqual(order, ["playable", "drawing"])
            self.assertEqual(design["right"], 2)
            self.assertTrue(png.startswith(b"\x89PNG"))
            self.assertEqual(services["ask"].call_count, 1)
            self.assertEqual(services["ask"].call_args.kwargs["worker"], "coordinator")
            self.assertEqual(services["ask"].call_args.kwargs["model_override"], "fast-model")
            self.assertEqual(services["ask"].call_args.kwargs["max_tokens"], 900)
            self.assertEqual(services["base"].call_count, 1)
            self.assertTrue(services["base"].call_args.kwargs["local_review"])
            self.assertFalse(services["base"].call_args.kwargs["review_subject"])

    def test_playable_result_is_pollable_before_the_image_finishes_and_survives_art_failure(self):
        import server
        from concurrent.futures import ThreadPoolExecutor
        from tempfile import TemporaryDirectory
        from pathlib import Path
        from drawn_animation import ArtError
        drawing = threading.Event()
        release = threading.Event()
        services = fake_services()

        def slow_image(*args, **kwargs):
            drawing.set()
            if not release.wait(5):
                raise AssertionError("drawing test timed out")
            raise ArtError("mock image provider failure")

        services["base"].side_effect = slow_image
        job = "d" * 32
        with TemporaryDirectory() as directory, patch.object(server, "WORKSHOP_DIR", Path(directory)), \
             patch.object(server, "generation_services", return_value=services), patch.object(server, "JOBS", {job: {"status": "running"}}), \
             ThreadPoolExecutor(1) as pool:
            future = pool.submit(server.run_challenge_job, job, "小鸟", {})
            try:
                self.assertTrue(drawing.wait(3))
                self.assertFalse(future.done())
                early = server.JOBS[job]
                self.assertEqual(early["status"], "running")
                self.assertEqual(json.loads(early["challenge_design"])["right"], 2)
                self.assertTrue(base64.b64decode(early["playable_png_base64"]).startswith(b"\x89PNG"))
            finally:
                release.set()
            self.assertEqual(future.result(timeout=3)["status"], "failed")
            restored = server.durable_workshop_job(job)
            self.assertEqual(restored["status"], "failed")
            self.assertTrue(restored["playable_ready"])
            self.assertEqual(json.loads(restored["challenge_design"])["right"], 2)

    def test_fast_coordinator_failure_falls_back_once_and_cancellation_never_draws(self):
        from tempfile import TemporaryDirectory
        from pathlib import Path
        import gen_scheduler
        services = fake_services()
        services["ask"].side_effect = [ValueError("bad fast reply"), BIRD]
        with TemporaryDirectory() as directory:
            trace = combat_trace.Trace(Path(directory) / ("e" * 32), "小鸟", "challenge")
            challenge_form.generate("小鸟", services, trace)
            self.assertEqual([call.kwargs["worker"] for call in services["ask"].call_args_list], ["coordinator", "blueprint"])
            cancel = threading.Event()
            cancel.set()
            services["base"].reset_mock()
            with self.assertRaises(gen_scheduler.JobCancelledError):
                challenge_form.generate("小鸟", services, trace, cancel_event=cancel)
            services["base"].assert_not_called()


if __name__ == "__main__":
    unittest.main()
