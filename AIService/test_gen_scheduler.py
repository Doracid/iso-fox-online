from concurrent.futures import ThreadPoolExecutor
from contextlib import contextmanager, ExitStack
from email.message import Message
import http.client
import io
import json
from pathlib import Path
import tempfile
import threading
import time
import unittest
from unittest.mock import Mock, patch

from PIL import Image

import combat_trace
import gen_scheduler as scheduler
import server


@contextmanager
def job_pool(capacity):
    pool = ThreadPoolExecutor(capacity)
    with patch.object(server, "JOBS", {}), patch.object(server, "EXECUTOR", pool), pool:
        yield pool


def small_png():
    output = io.BytesIO()
    Image.new("RGB", (3, 2), "green").save(output, "PNG")
    return output.getvalue()


class SchedulerTests(unittest.TestCase):
    def test_default_td_drawing_capacity(self):
        self.assertEqual(scheduler.DEFAULT_PROVIDER_LIMITS, {"drawing": 8, "llm": 8, "libtv": 1})
        self.assertEqual(scheduler.DEFAULT_MAX_CONCURRENT_JOBS, 4)

    def test_four_simultaneous_workers_and_fifo_promotion(self):
        barrier = threading.Barrier(4, timeout=3)
        started = [threading.Event() for _ in range(6)]
        gates = [threading.Event() for _ in range(6)]

        def run(job_id, i):
            if i < 4:
                barrier.wait()
            started[i].set()
            if not gates[i].wait(8):
                raise AssertionError("worker timed out")
            return {"status": "ready"}

        with job_pool(4):
            try:
                with ThreadPoolExecutor(4) as clients:
                    first = list(clients.map(lambda i: server.enqueue_job("绘图", run, (i,)), range(4)))
                self.assertEqual([(a["status"], a["queue_position"]) for a in first], [("running", 0)] * 4)
                self.assertTrue(all(event.wait(3) for event in started[:4]))
                fifth, sixth = [server.enqueue_job("绘图", run, (i,)) for i in (4, 5)]
                self.assertEqual([(a["status"], a["queue_position"]) for a in (fifth, sixth)],
                                 [("queued", 1), ("queued", 2)])
                gates[2].set()
                self.assertTrue(started[4].wait(3))
                with server.LOCK:
                    jobs = server.JOBS
                    self.assertEqual(jobs[first[2]["job_id"]]["status"], "ready")
                    self.assertEqual((jobs[fifth["job_id"]]["status"], jobs[fifth["job_id"]]["queue_position"]),
                                     ("running", 0))
                    last = jobs[sixth["job_id"]]
                    self.assertEqual((last["status"], last["queue_position"], last["stage"]),
                                     ("queued", 1, "排队中（前方还有 1 项）"))
                    self.assertEqual(scheduler.active_counts(jobs), (4, 1))
                self.assertFalse(started[5].is_set())
            finally:
                for gate in gates:
                    gate.set()

    def test_single_worker_recovers_from_cancellation_in_fifo_order(self):
        gate = threading.Event()
        order = []

        def run(job_id, i):
            order.append(job_id)
            if i == 0:
                gate.wait(5)
                raise scheduler.JobCancelledError("生成任务已取消。")
            return {"status": "ready"}

        with job_pool(1) as pool, patch.object(server, "MAX_QUEUED_JOBS", 3):
            try:
                acks = [server.enqueue_job("开始", run, (i,)) for i in range(3)]
                self.assertEqual([ack["queue_position"] for ack in acks], [0, 1, 2])
                self.assertIsNone(server.enqueue_job("溢出", run, (3,)))
            finally:
                gate.set()
            pool.submit(lambda: None).result(timeout=3)
            self.assertEqual(order, [ack["job_id"] for ack in acks])
            with server.LOCK:
                self.assertEqual([server.JOBS[k]["status"] for k in order], ["failed", "ready", "ready"])
                self.assertEqual(server.JOBS[order[0]]["error"], "生成任务已取消。")
                self.assertEqual(server._queue_depth(), 0)

    def test_configuration_defaults_and_bounds(self):
        for raw, expected in ((None, 4), ("bad", 4), (0, 1), ("6", 6), (99, 8), (float("inf"), 4)):
            with self.subTest(raw=raw):
                self.assertEqual(scheduler.normalize_concurrency(raw), expected)
        self.assertEqual(scheduler.normalize_concurrency(None, default=3), 3)
        with patch.object(server, "stored_configuration", return_value={}):
            config = server.configuration()
            self.assertEqual((config["max_concurrent_jobs"], config["coordinator_model"], config["fast_local_anchors"]),
                             (4, "", False))
        with patch.object(server, "stored_configuration", return_value=dict(
                max_concurrent_jobs="10", coordinator_model="planner", fast_local_anchors=True)):
            config = server.configuration()
            self.assertEqual((config["max_concurrent_jobs"], config["coordinator_model"], config["fast_local_anchors"]),
                             (8, "planner", True))

    def test_terminal_retention_and_submit_rollback(self):
        now = time.time()
        jobs = {str(i): {"status": "ready", "created": now} for i in range(35)}
        jobs.update(stale={"status": "failed", "created": now - 3601},
                    running={"status": "running", "created": now - 4000})
        executor = Mock(_max_workers=1)
        lock = threading.Lock()
        ack = scheduler.enqueue(jobs, lock, executor, 5, "开始", None, (), start_fn=None)
        self.assertEqual(set(jobs), {str(i) for i in range(3, 35)} | {"running", ack["job_id"]})
        self.assertEqual(ack["queue_position"], 1)
        with lock:
            before = jobs.copy()
        error = RuntimeError("closed")
        executor.submit.side_effect = error
        with self.assertRaises(RuntimeError) as raised:
            scheduler.enqueue(jobs, lock, executor, 5, "开始", None, (), start_fn=None)
        self.assertIs(raised.exception, error)
        self.assertEqual(jobs, before)


class GovernorTests(unittest.TestCase):
    def test_provider_isolation_and_waiting_cancellation(self):
        governor = scheduler.ProviderGovernor({"drawing": 1, "llm": 1})
        cancel = threading.Event()
        waiting = threading.Event()

        def wait_for_drawing():
            waiting.set()
            with governor.acquire("drawing", cancel, poll_interval=.01):
                self.fail("unexpected drawing permit")

        def use_llm():
            with governor.acquire("llm"):
                return governor.stats()

        with ThreadPoolExecutor(2) as pool, governor.acquire("drawing"):
            waiter = pool.submit(wait_for_drawing)
            try:
                self.assertTrue(waiting.wait(2))
                stats = pool.submit(use_llm).result(timeout=2)
                self.assertEqual([stats[key] for key in ("drawing", "llm")], [{"limit": 1, "active": 1}] * 2)
                self.assertFalse(waiter.done())
            finally:
                cancel.set()
            with self.assertRaisesRegex(scheduler.JobCancelledError, "生成任务已取消。"):
                waiter.result(timeout=2)
            self.assertEqual(governor.active_count("drawing"), 1)
        self.assertEqual(governor.active_count("drawing"), 0)
        with self.assertRaises(scheduler.JobCancelledError), governor.acquire("drawing", cancel):
            self.fail("pre-cancelled request entered")
        with governor.acquire("drawing"):
            self.assertEqual(governor.active_count("drawing"), 1)

    def test_live_resize_counts_inflight_requests(self):
        governor = scheduler.ProviderGovernor({"drawing": 2})
        entered = threading.Event()
        release = threading.Event()

        def waiter():
            with governor.acquire("drawing"):
                entered.set()
                release.wait(5)

        with ThreadPoolExecutor(1) as pool, ExitStack() as first, ExitStack() as second:
            first.enter_context(governor.acquire("drawing"))
            second.enter_context(governor.acquire("drawing"))
            governor.configure({"drawing": 1})
            self.assertEqual(governor.stats()["drawing"], {"limit": 1, "active": 2})
            future = pool.submit(waiter)
            first.close()
            self.assertFalse(entered.wait(.1))
            governor.configure({"drawing": 2})
            try:
                self.assertTrue(entered.wait(2))
                self.assertEqual(governor.active_count("drawing"), 2)
            finally:
                release.set()
            future.result(timeout=2)
        self.assertEqual(governor.active_count("drawing"), 0)
        with governor.acquire("drawing"), governor.acquire("drawing"), governor.acquire("other"):
            self.assertEqual(governor.stats()["other"], {"limit": scheduler.DEFAULT_PROVIDER_LIMITS["drawing"], "active": 1})

    def test_cancel_as_semaphore_wakes_returns_the_permit(self):
        governor = scheduler.ProviderGovernor({"drawing": 1})
        cancel = threading.Event()
        acquire = threading.BoundedSemaphore.acquire

        def wake_and_cancel(semaphore, timeout):
            acquired = acquire(semaphore, timeout=timeout)
            cancel.set()
            return acquired

        with patch.object(threading.BoundedSemaphore, "acquire", wake_and_cancel):
            with self.assertRaises(scheduler.JobCancelledError), governor.acquire("drawing", cancel):
                self.fail("cancelled request entered")
        self.assertEqual(governor.active_count("drawing"), 0)
        with governor.acquire("drawing"):
            self.assertEqual(governor.active_count("drawing"), 1)


class TraceTests(unittest.TestCase):
    def test_independent_folders_can_write_while_another_is_locked(self):
        raw = small_png()
        barrier = threading.Barrier(4, timeout=3)

        def write(trace):
            barrier.wait()
            for i in range(4):
                with trace.step(str(i)) as stage:
                    trace.image(stage, "图", raw)
            trace.finish("ready")
            return combat_trace.read(trace.folder)

        with tempfile.TemporaryDirectory() as tmp, ThreadPoolExecutor(4) as pool:
            traces = [combat_trace.Trace(Path(tmp) / str(i), "示例", "test") for i in range(4)]
            with traces[0]._lock:
                runs = [pool.submit(write, trace) for trace in traces]
                for future in runs[1:]:
                    self.assertEqual(future.result(timeout=3)["status"], "ready")
                self.assertFalse(runs[0].done())
            for trace, future in zip(traces, runs):
                record = future.result(timeout=3)
                self.assertEqual([step["index"] for step in record["steps"]], list(range(4)))
                for i, step in enumerate(record["steps"]):
                    self.assertNotIn("worker", step)
                    filename = step["images"][0]["file"]
                    self.assertEqual(filename, f"step-{i}-0.png")
                    self.assertEqual((trace.folder / filename).read_bytes(), raw)

    def test_shared_trace_parallel_workers_and_images(self):
        raw = small_png()
        barrier = threading.Barrier(4, timeout=3)
        workers = ["base_art", "blueprint", "melee_art", "ranged_art"]
        with tempfile.TemporaryDirectory() as tmp, ThreadPoolExecutor(4) as pool:
            trace = combat_trace.Trace(Path(tmp), "示例", "test")
            with trace.step("并行生成", worker="coordinator") as parent:
                def write(worker):
                    for i in range(5):
                        with trace.step(str(i), worker=worker) as stage:
                            barrier.wait()
                            trace.image(parent, worker, raw)
                            trace.image(stage, worker, raw)
                            self.assertIsNotNone(combat_trace.read(trace.folder))
                list(pool.map(write, workers))
            trace.finish("ready")
            steps = combat_trace.read(trace.folder)["steps"]
            self.assertEqual([stage["index"] for stage in steps], list(range(21)))
            self.assertCountEqual([stage["worker"] for stage in steps], ["coordinator"] + workers * 5)
            offsets = [stage["started_offset"] for stage in steps]
            self.assertEqual(offsets, sorted(offsets))
            self.assertGreaterEqual(offsets[0], 0)
            self.assertTrue(all(s["status"] == "ready" and s["elapsed"] >= 0 for s in steps))
            self.assertEqual(len(steps[0]["images"]), 20)
            for stage in steps:
                for i, image in enumerate(stage["images"]):
                    self.assertEqual(image["file"], f"step-{stage['index']}-{i}.png")
                    self.assertEqual((trace.folder / image["file"]).read_bytes(), raw)
            self.assertEqual(len(list(trace.folder.glob("step-*.png"))), 40)
            self.assertFalse((trace.folder / "trace.tmp").exists())

    def test_cancelled_step_exposes_only_the_expected_error(self):
        with tempfile.TemporaryDirectory() as tmp:
            trace = combat_trace.Trace(Path(tmp), "示例", "test")
            for error in (scheduler.JobCancelledError("生成任务已取消。"), ValueError("private")):
                with self.assertRaises(type(error)), trace.step("生成"):
                    raise error
            steps = combat_trace.read(trace.folder)["steps"]
            self.assertEqual([s["error"] for s in steps], ["生成任务已取消。", "处理失败，请查看本机服务日志。"])


class ServerContractTests(unittest.TestCase):
    def test_health_and_all_job_snapshots(self):
        def get(path):
            conn = http.client.HTTPConnection("127.0.0.1", httpd.server_port, timeout=3)
            try:
                conn.request("GET", path)
                response = conn.getresponse()
                self.assertEqual(response.status, 200)
                return json.loads(response.read())
            finally:
                conn.close()

        gates = [threading.Event() for _ in range(3)]

        def run(job_id, i):
            gates[i].wait(8)
            return {"status": "ready", "name": "生成结果"}

        with job_pool(2) as pool, patch.object(server, "stored_configuration", return_value={}), \
                patch.dict(server.os.environ, {"AI_SERVICE_TOKEN": ""}), \
                server.GenerationHTTPServer(("127.0.0.1", 0), server.Handler) as httpd:
            thread = threading.Thread(target=httpd.serve_forever, args=(.02,))
            thread.start()
            try:
                paths = []
                for i, (kind, prefix) in enumerate((("combat", "/v1/jobs/"), ("workshop", "/v1/workshop/jobs/"),
                                                    ("td", "/v1/td/jobs/"))):
                    ack = server.enqueue_job("开始", run, (i,), pipeline=kind, mode="test", description="描述")
                    paths.append(prefix + ack["job_id"])
                health = get("/health")
                self.assertEqual((health["active_jobs"], health["max_concurrent_jobs"], health["queue_depth"]),
                                 (2, 2, 3))
                self.assertIs(health["generation_running"], True)
                for i, path in enumerate(paths):
                    job = get(path)
                    self.assertEqual(job["status"], "running" if i < 2 else "queued")
                    self.assertTrue(set(job).isdisjoint(scheduler.INTERNAL_JOB_FIELDS))
                for gate in gates:
                    gate.set()
                pool.shutdown()
                for path in paths:
                    job = get(path)
                    self.assertEqual(job["name"], "生成结果")
                    self.assertTrue(set(job).isdisjoint(scheduler.INTERNAL_JOB_FIELDS))
                self.assertEqual(get("/health")["active_jobs"], 0)
            finally:
                for gate in gates:
                    gate.set()
                httpd.shutdown()
                thread.join()

    def test_upstream_calls_release_permits_before_retry(self):
        raw = small_png()
        governor = scheduler.ProviderGovernor()
        settings = dict(model=server.DEFAULT_MODEL, api_url=server.DEFAULT_URL, api_key="test")
        cases = (("llm", "request_vision"), ("drawing", "request_drawing"), ("libtv", "draw_libtv"))
        with tempfile.TemporaryDirectory() as tmp, patch.object(scheduler, "GOVERNOR", governor):
            trace = combat_trace.Trace(Path(tmp), "示例", "test")
            for provider, name in cases:
                with self.subTest(provider=provider):
                    result = "ok" if provider == "llm" else raw
                    counts = []

                    def request(*args, **kwargs):
                        counts.append(governor.active_count(provider))
                        if len(counts) == 1:
                            raise server.ServiceError("retry", retryable=True)
                        return result

                    with patch.object(server, name, side_effect=request), patch.object(server.time, "sleep") as sleep:
                        sleep.side_effect = lambda _: self.assertEqual(governor.active_count(provider), 0)
                        if provider == "llm":
                            output = server.ask_vision_model(settings, [], trace, "文字")
                        else:
                            model = server.libtv_drawing.MODEL_ID if provider == "libtv" else server.DEFAULT_MODEL
                            output = server.draw_game_sheet(dict(settings, model=model), "生成", raw, trace, "绘图")
                        self.assertEqual(output, result)
                        self.assertEqual(counts, [1, 1])
                        sleep.assert_called_once()
                    self.assertEqual(governor.active_count(provider), 0)

    def test_download_retry_reuses_url_and_releases_permit(self):
        raw = small_png()
        url = "https://example.com/result.png"
        response = io.BytesIO(json.dumps({"url": url}).encode())
        response.status = 200
        response.headers = Message()
        governor = scheduler.ProviderGovernor()
        settings = dict(model=server.ARK_FLASH_MODEL, ark_api_key="test")
        attempts = []

        def fetch(value):
            self.assertEqual(governor.active_count("drawing"), 1)
            attempts.append(value)
            if len(attempts) == 1:
                raise TimeoutError()
            return raw

        with tempfile.TemporaryDirectory() as tmp, patch.object(scheduler, "GOVERNOR", governor), \
                patch.object(server.urllib.request, "urlopen", return_value=response) as generate, \
                patch.object(server, "fetch_image", side_effect=fetch), patch.object(server.time, "sleep") as sleep:
            trace = combat_trace.Trace(Path(tmp), "示例", "test")
            sleep.side_effect = lambda _: self.assertEqual(governor.active_count("drawing"), 0)
            self.assertEqual(server.draw_game_sheet(settings, "生成", raw, trace, "绘图"), raw)
            self.assertEqual(attempts, [url, url])
            generate.assert_called_once()
            sleep.assert_called_once_with(.7)


class Phase1BlindReviewRegressionTests(unittest.TestCase):
    def test_slow_job_finishing_after_32_fast_jobs_is_not_evicted(self):
        jobs = {}
        lock = threading.Lock()
        executor = Mock(_max_workers=4)
        slow = scheduler.enqueue(jobs, lock, executor, 64, "slow", None, (), start_fn=None)
        for i in range(34):
            fast = scheduler.enqueue(jobs, lock, executor, 64, f"fast-{i}", None, (), start_fn=None)
            scheduler.complete_and_promote(jobs, lock, fast["job_id"], {"status": "ready"}, executor)
        scheduler.complete_and_promote(jobs, lock, slow["job_id"], {"status": "ready"}, executor)
        # Next enqueue must keep the freshly completed slow job!
        scheduler.enqueue(jobs, lock, executor, 64, "next", None, (), start_fn=None)
        self.assertIn(slow["job_id"], jobs)
        self.assertNotIn("finished", scheduler.strip_internal_fields(jobs[slow["job_id"]]))

    def test_enqueue_rolls_back_on_arbitrary_submit_error_and_rejects_bool_concurrency(self):
        self.assertEqual(scheduler.normalize_concurrency(True), 4)
        self.assertEqual(scheduler.normalize_concurrency(False), 4)
        jobs = {}
        lock = threading.Lock()
        executor = Mock(_max_workers=2)
        executor.submit.side_effect = OSError("cannot start thread")
        with self.assertRaises(OSError):
            scheduler.enqueue(jobs, lock, executor, 4, "开始", None, (), start_fn=None)
        self.assertEqual(jobs, {})

    def test_locked_stage_prevents_dict_resize_race_under_parallel_mutations(self):
        with tempfile.TemporaryDirectory() as tmp:
            trace = combat_trace.Trace(Path(tmp) / ("7" * 32), "并发写阶段", "test")
            barrier = threading.Barrier(4, timeout=3)

            def worker(idx):
                barrier.wait()
                for n in range(15):
                    with trace.step(f"w{idx}-{n}", worker=f"w{idx}") as stage:
                        for k in range(10):
                            stage[f"k{k}"] = k
                        stage["result"] = {"worker": idx, "n": n}

            with ThreadPoolExecutor(4) as pool:
                for future in [pool.submit(worker, i) for i in range(4)]:
                    future.result(timeout=10)
            saved = combat_trace.read(trace.folder)
            self.assertEqual(len(saved["steps"]), 60)
            self.assertTrue(all(step["status"] == "ready" and "result" in step for step in saved["steps"]))


if __name__ == "__main__":
    unittest.main()
