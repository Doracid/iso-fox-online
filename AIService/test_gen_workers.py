import base64
from concurrent.futures import ThreadPoolExecutor
import io
import json
from pathlib import Path
import tempfile
import threading
import unittest
from unittest.mock import Mock, patch

from PIL import Image

import chat_form
import combat_trace
from drawn_animation import ArtError
import gen_scheduler
import gen_workers
import server
import workshop_form


NAME = "星焰狐灵"
DUAL = workshop_form.PRESETS[2]["spec"]
APPEARANCE = workshop_form.PRESETS[3]["spec"]


def chat_contract():
    return json.dumps(dict(name=NAME, subject=NAME, subjectKind="creature", weaponOrOrgan="月光短刃",
                           appearance="深靛蓝配暖金星纹护甲，手持月光短刃的星焰狐灵"))


def payload(png):
    with Image.open(io.BytesIO(png)) as image:
        image.verify()
    with Image.open(io.BytesIO(png)) as image:
        image.load()
        chunk, = [data for kind, data, _ in image.private_chunks if kind == b"fcMb"]
        return json.loads(chunk)


class WaveTests(unittest.TestCase):
    def test_fast_fail_keeps_root_error_and_joins_sibling(self):
        cancel = threading.Event()
        governor = gen_scheduler.ProviderGovernor({"drawing": 1})
        waiting = threading.Event()
        exited = threading.Event()
        threads = []
        cause = ArtError("蓝图失败")

        def base():
            threads.append(threading.current_thread())
            waiting.set()
            try:
                with governor.acquire("drawing", cancel):
                    self.fail("cancelled drawing started")
            finally:
                exited.set()

        def blueprint():
            threads.append(threading.current_thread())
            self.assertTrue(waiting.wait(3))
            raise cause

        with governor.acquire("drawing"):
            with self.assertRaises(ArtError) as error:
                gen_workers.run_parallel_wave({"base_art": base, "blueprint": blueprint}, cancel_event=cancel)
        self.assertIs(error.exception, cause)
        self.assertTrue(cancel.is_set() and exited.is_set())
        self.assertTrue(all(not t.is_alive() for t in threads))

    def test_failure_priority_when_cancelled_future_finishes_first(self):
        cancel = threading.Event()
        barrier = threading.Barrier(2, timeout=3)

        def cancelled():
            barrier.wait()
            raise gen_scheduler.JobCancelledError("已取消")

        def failing():
            barrier.wait()
            self.assertTrue(cancel.wait(3))
            raise ArtError("根因")

        with self.assertRaisesRegex(ArtError, "根因"):
            gen_workers.run_parallel_wave({"cancelled": cancelled, "failing": failing}, cancel_event=cancel)

    def test_empty_single_task_and_non_fast_fail(self):
        cancel = threading.Event()
        self.assertEqual(gen_workers.run_parallel_wave({}), {})
        result = gen_workers.run_parallel_wave({"single": threading.get_ident})
        self.assertEqual(result["single"], threading.get_ident())
        def fail():
            raise ArtError("失败")
        done = threading.Event()
        with self.assertRaises(ArtError):
            gen_workers.run_parallel_wave({"bad": fail, "ok": done.set}, cancel_event=cancel, fail_fast=False)
        self.assertTrue(done.is_set())
        self.assertFalse(cancel.is_set())
        with self.assertRaises(ArtError):
            gen_workers.run_parallel_wave({"bad": fail}, cancel_event=cancel)
        with self.assertRaises(gen_scheduler.JobCancelledError):
            gen_workers.run_parallel_wave({}, cancel_event=cancel)

    def test_progress_is_stable_and_kwargs_never_replay_callback_errors(self):
        labels = []
        progress = gen_workers.ProgressAggregator(labels.append)
        progress.start("ranged", "远程")
        progress.start("melee", "近战")
        progress.update("ranged", "定位")
        progress.finish("melee")
        progress.finish("ranged")
        self.assertEqual(labels, ["远程", "并行生成中：近战 + 远程…", "并行生成中：近战 + 定位…", "定位"])
        calls = []
        def legacy(x):
            calls.append(x)
            raise TypeError("callback failed")
        with self.assertRaisesRegex(TypeError, "callback failed"):
            gen_workers.call_with_supported_kwargs(legacy, 7, worker="base_art")
        self.assertEqual(calls, [7])


class PipelineTests(unittest.TestCase):
    def build(self, workshop=False, *, fast=False, fallback=False, pruned=False):
        event = threading.Event()
        design_name = "action_director" if workshop else "blueprint"
        design_overlap = threading.Barrier(2, timeout=3)
        anchor_overlap = threading.Barrier(2, timeout=3)
        spec = workshop_form.normalize_workshop_spec(DUAL)
        calls = []
        raw = combat_trace.demo_sheet()

        def ask(system, user, label, reference, *, worker, cancel_event, **kwargs):
            self.assertIs(cancel_event, event)
            calls.append(worker)
            if worker == "coordinator":
                if fallback:
                    raise server.ServiceError("临时不可用")
                return json.dumps({"basePrompt": DUAL["appearance"]}) if workshop else chat_contract()
            if worker == design_name:
                if not fallback:
                    design_overlap.wait()
                    self.assertIn("锁定", system + user)
                if workshop:
                    return workshop_form.demo_director_answer(spec)
                blueprint = chat_form.demo_blueprint(NAME)
                if pruned:
                    blueprint["skills"] = blueprint["skills"][:1]
                return json.dumps(blueprint)
            self.assertIn(worker, ("melee_art", "ranged_art"))
            anchor_overlap.wait()
            return combat_trace.demo_answer(label)

        def base(prompt, subject, *, worker, cancel_event):
            self.assertIs(cancel_event, event)
            self.assertEqual(worker, "base_art")
            if not fallback:
                design_overlap.wait()
            else:
                self.assertIn(design_name, calls)
            return raw, raw

        def draw(prompt, reference, slot, label):  # Legacy four-argument drawing callback.
            calls.append("draw_" + slot)
            return combat_trace.demo_sheet(slot)

        with tempfile.TemporaryDirectory() as tmp:
            trace = combat_trace.Trace(Path(tmp), NAME, "game")
            options = dict(settings={"fast_local_anchors": fast}, cancel_event=event)
            updates = []
            if workshop:
                png = workshop_form.generate(DUAL, "", ask, draw, base, updates.append, trace, ArtError, **options)
            else:
                png = chat_form.generate(NAME, ask, draw, base, updates.append, trace, **options)
            record = combat_trace.read(trace.folder)
        self.assertEqual(record["coordinator_source"], "fallback" if fallback else "coordinator")
        self.assertFalse(event.is_set())
        self.assertTrue(all(s["status"] == "ready" for s in record["steps"]))
        data = payload(png)
        self.assertEqual(data["version"], 3 if workshop else 4)
        self.assertEqual(calls.count("coordinator"), 1)
        for slot in ("melee", "ranged"):
            art = data[slot if workshop else "workshop" + slot.title() + "Art"]
            enabled = not (pruned and slot == "ranged")
            self.assertEqual(art["enabled"], enabled)
            self.assertEqual(calls.count("draw_" + slot), int(enabled))
            if enabled:
                points = art["anchors"]
                self.assertEqual(len(points), 5)
                self.assertTrue(all(0 <= p[k] <= 1 for p in points for k in ("x", "y")))
                self.assertEqual(calls.count(slot + "_art"), 0 if fast else 1)
        workers = {s.get("worker") for s in record["steps"]}
        self.assertTrue({"coordinator", "base_art", design_name, "melee_art"}.issubset(workers))
        self.assertEqual("ranged_art" in workers, not pruned)
        self.assertEqual(sum("极速本地轮廓" in s["title"] for s in record["steps"]),
                         (1 if pruned else 2) if fast else 0)
        self.assertFalse(any("本地轮廓回退" in s["title"] for s in record["steps"]))
        if not fallback:
            self.assertTrue(any("并行生成中" in text for text in updates))

    def test_chat_base_and_blueprint_overlap_and_both_visual_anchors_overlap(self):
        self.build()

    def test_workshop_base_and_action_director_overlap(self):
        self.build(workshop=True)

    def test_fast_anchors_in_both_pipelines(self):
        for workshop in (False, True):
            with self.subTest(workshop=workshop):
                self.build(workshop, fast=True)

    def test_compiled_blueprint_prunes_the_unneeded_slot(self):
        self.build(fast=True, pruned=True)

    def test_both_coordinators_fall_back_to_sequential_planning(self):
        for workshop in (False, True):
            with self.subTest(workshop=workshop):
                self.build(workshop, fast=True, fallback=True)

    def test_workshop_appearance_only_uses_one_drawing_and_zero_llm(self):
        settings = dict(model=server.DEFAULT_MODEL, api_key="test", api_url=server.DEFAULT_URL)
        with tempfile.TemporaryDirectory() as tmp:
            trace = combat_trace.Trace(Path(tmp), NAME, "workshop_game")
            with patch.object(server, "request_drawing", return_value=combat_trace.demo_sheet()) as drawing, \
                    patch.object(server, "request_vision", side_effect=AssertionError("unexpected LLM call")) as ask:
                png = server.generate_workshop_form(APPEARANCE, "", settings, lambda s: None, trace.folder, trace)
            drawing.assert_called_once()
            ask.assert_not_called()
            self.assertEqual(trace.record["coordinator_source"], "fast_path")
            self.assertFalse(any(step.get("worker") == "action_director" for step in trace.record["steps"]))
        data = payload(png)
        self.assertEqual((data["version"], data["melee"]["enabled"], data["ranged"]["enabled"]), (3, False, False))

    def test_workshop_anchor_timeout_and_invalid_json_use_silhouette_and_cancel_propagates(self):
        sheet = combat_trace.demo_sheet("ranged")
        spec = workshop_form.normalize_workshop_spec(DUAL)
        art = json.loads(workshop_form.demo_director_answer(spec))["rangedArt"]
        with tempfile.TemporaryDirectory() as tmp:
            trace = combat_trace.Trace(Path(tmp), NAME, "game")
            for ask in (Mock(side_effect=TimeoutError()), Mock(return_value="{}")):
                frame, points = workshop_form._locate_slot_anchors("ranged", sheet, sheet, art, spec, ask, trace, False)
                self.assertEqual(points, chat_form._fallback_anchors(sheet, frame))
            cancel = gen_scheduler.JobCancelledError("取消")
            with self.assertRaises(gen_scheduler.JobCancelledError) as raised:
                workshop_form._locate_slot_anchors("ranged", sheet, sheet, art, spec, Mock(side_effect=cancel), trace, False)
            self.assertIs(raised.exception, cancel)


class ServiceTests(unittest.TestCase):
    def test_job_uses_coordinator_override_only_for_dispatch(self):
        settings = dict(model=server.ARK_MODEL, ark_api_key="test", api_key="test", api_url=server.DEFAULT_URL,
                        review_model="review", coordinator_model="fast", fast_local_anchors=True)
        event = threading.Event()
        payloads = []
        def vision(url, body, settings, label, timeout):
            payloads.append((body["model"], body["max_tokens"]))
            if "协调" in label:
                return chat_contract()
            return json.dumps(dict(chat_form.demo_blueprint(NAME), skills=[], passives=[]))
        with tempfile.TemporaryDirectory() as tmp, patch.object(server, "ROOT", Path(tmp)), \
                patch.object(server, "JOBS", {"j": {"cancel_event": event}}), \
                patch.object(server, "request_vision", side_effect=vision), \
                patch.object(server, "request_drawing", return_value=combat_trace.demo_sheet()):
            result = server.run_job("j", NAME, settings, "game")
            self.assertEqual(result["status"], "ready", result.get("error"))
            self.assertEqual(payloads, [("fast", 900), ("review", 2700)])
            self.assertEqual(payload(base64.b64decode(result["png_base64"]))["version"], 4)

    def test_job_cancel_interrupts_vision_waiting_for_provider(self):
        settings = dict(model=server.DEFAULT_MODEL, api_key="test", api_url=server.DEFAULT_URL)
        governor = gen_scheduler.ProviderGovernor({"llm": 1})
        event = threading.Event()
        waiting = threading.Event()
        acquire = governor.acquire

        def observe(provider, *, cancel_event):
            self.assertIs(cancel_event, event)
            waiting.set()
            return acquire(provider, cancel_event)

        for workshop in (False, True):
            with self.subTest(workshop=workshop), tempfile.TemporaryDirectory() as tmp, \
                    patch.object(server, "ROOT", Path(tmp)), patch.object(server, "WORKSHOP_DIR", Path(tmp)), \
                    patch.object(server, "JOBS", {"j": {"cancel_event": event}}), \
                    patch.object(gen_scheduler, "GOVERNOR", governor), patch.object(server, "request_vision") as request, \
                    ThreadPoolExecutor(1) as pool, acquire("llm"), patch.object(governor, "acquire", observe):
                event.clear()
                waiting.clear()
                if workshop:
                    job = pool.submit(server.run_workshop_job, "j", DUAL, NAME, settings, "workshop_game")
                else:
                    job = pool.submit(server.run_job, "j", NAME, settings, "game")
                try:
                    self.assertTrue(waiting.wait(3))
                finally:
                    event.set()
                result = job.result(timeout=2)
                self.assertEqual(result, {"status": "failed", "error": "生成任务已取消。"})
                request.assert_not_called()
                self.assertEqual(governor.active_count("llm"), 1)

    def test_retry_waits_use_job_event_and_never_reissue_after_cancel(self):
        settings = dict(model=server.OPENAI_MODEL, openai_api_key="test")
        raw = combat_trace.demo_sheet()
        for kind in ("llm", "drawing", "download"):
            with self.subTest(kind=kind), tempfile.TemporaryDirectory() as tmp:
                trace = combat_trace.Trace(Path(tmp), NAME, "game")
                event = threading.Event()
                def cancel_at_backoff(delay):
                    event.set()
                    return True
                failure = server.ServiceError("临时不可用", retryable=True)
                if kind == "download":
                    failure = server._RetryImageDownload("https://example.com/image", {})
                with patch.object(event, "wait", side_effect=cancel_at_backoff) as wait, \
                        patch.object(server, "request_vision" if kind == "llm" else "request_drawing",
                                     side_effect=failure) as attempt, patch.object(server, "download_drawing") as download:
                    with self.assertRaises(gen_scheduler.JobCancelledError):
                        if kind == "llm":
                            server.ask_vision_model(settings, [], trace, "协调", worker="coordinator",
                                                    model_override="fast", max_tokens=31, cancel_event=event)
                        else:
                            server.draw_game_sheet(settings, "图", raw, trace, "绘图", cancel_event=event)
                    wait.assert_called_once_with(1.5 if kind == "llm" else .7)
                    attempt.assert_called_once()
                    download.assert_not_called()
                    if kind == "llm":
                        body = attempt.call_args.args[1]
                        self.assertEqual((body["model"], body["max_completion_tokens"]), ("fast", 31))
                        self.assertNotIn("max_tokens", body)


if __name__ == "__main__":
    unittest.main()
