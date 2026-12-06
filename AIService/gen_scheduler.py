"""Job admission and upstream concurrency limits for the generation service."""
from contextlib import contextmanager
import threading
import time
from uuid import uuid4


DEFAULT_MAX_CONCURRENT_JOBS = 4
MIN_CONCURRENT_JOBS = 1
MAX_CONCURRENT_JOBS = 8
DEFAULT_PROVIDER_LIMITS = {"drawing": 8, "libtv": 1, "llm": 8}
INTERNAL_JOB_FIELDS = ("created", "finished", "description", "mode", "cancel_event")


class JobCancelledError(RuntimeError):
    pass


def normalize_concurrency(value, default=DEFAULT_MAX_CONCURRENT_JOBS) -> int:
    for candidate in (value, default):
        if isinstance(candidate, bool):
            continue
        try:
            return max(MIN_CONCURRENT_JOBS, min(MAX_CONCURRENT_JOBS, int(candidate)))
        except (TypeError, ValueError, OverflowError):
            continue
    return DEFAULT_MAX_CONCURRENT_JOBS


def provider_for_drawing(model_id: str) -> str:
    return "libtv" if model_id == "libtv-seedream-5.5" else "drawing"


class _ProviderSlots:
    def __init__(self, limit):
        self.limit = limit
        self.active = 0
        self.semaphore = threading.BoundedSemaphore(limit)

    def resize(self, limit):
        if self.limit != limit:
            self.limit = limit
            self.semaphore = threading.BoundedSemaphore(limit)
            # Existing requests keep running and count towards the new limit.
            for _ in range(min(self.active, limit)):
                self.semaphore.acquire(blocking=False)


class ProviderGovernor:
    def __init__(self, limits=None):
        self._lock = threading.Lock()
        self._providers = {}
        self.configure({**DEFAULT_PROVIDER_LIMITS, **(limits or {})})

    def configure(self, limits: dict[str, int]):
        parsed = {}
        for name, limit in limits.items():
            if isinstance(limit, bool):
                continue
            parsed[name] = max(1, int(limit))
        with self._lock:
            for name, limit in parsed.items():
                if name in self._providers:
                    self._providers[name].resize(limit)
                else:
                    self._providers[name] = _ProviderSlots(limit)

    @contextmanager
    def acquire(self, provider: str, cancel_event: threading.Event | None = None, poll_interval: float = 0.05):
        interval = 0.05 if poll_interval is None or poll_interval <= 0 else float(poll_interval)
        while True:
            if cancel_event is not None and cancel_event.is_set():
                raise JobCancelledError("生成任务已取消。")
            with self._lock:
                if provider not in self._providers:
                    self._providers[provider] = _ProviderSlots(DEFAULT_PROVIDER_LIMITS["drawing"])
                slots = self._providers[provider]
                semaphore = slots.semaphore
            if semaphore.acquire(timeout=interval):
                acquired = False
                try:
                    with self._lock:
                        if cancel_event is not None and cancel_event.is_set():
                            semaphore.release()
                            raise JobCancelledError("生成任务已取消。")
                        if semaphore is slots.semaphore:
                            slots.active += 1
                            acquired = True
                            break
                        # Resized while waiting. Retry against the current semaphore.
                        semaphore.release()
                except BaseException:
                    if not acquired:
                        # Release only if not already released above.
                        pass
                    raise
        try:
            yield
        finally:
            with self._lock:
                slots.active -= 1
                semaphore.release()
                if semaphore is not slots.semaphore and slots.active < slots.limit:
                    # Also release the reservation made by resize for this active call.
                    slots.semaphore.release()

    def active_count(self, provider: str) -> int:
        with self._lock:
            slots = self._providers.get(provider)
            return slots.active if slots else 0

    def stats(self) -> dict[str, dict[str, int]]:
        with self._lock:
            return {name: {"limit": slots.limit, "active": slots.active}
                    for name, slots in self._providers.items()}


GOVERNOR = ProviderGovernor()


def executor_capacity(executor) -> int:
    raw = getattr(executor, "_max_workers", None)
    if raw is None or isinstance(raw, bool):
        return 1
    try:
        return max(1, int(raw))
    except (TypeError, ValueError):
        return 1


def active_counts(jobs) -> tuple[int, int]:
    """Count admitted jobs while the caller holds the jobs lock."""
    running = sum(job["status"] == "running" for job in jobs.values())
    queued = sum(job["status"] == "queued" for job in jobs.values())
    return running, queued


def queue_depth(jobs) -> int:
    """Count running plus queued jobs while the caller holds the jobs lock."""
    return sum(active_counts(jobs))


def enqueue(jobs, lock, executor, max_queued, stage, run, args, *, start_fn, job_id=None,
            before_dispatch=None, replace_failed=False, **fields) -> dict | None:
    with lock:
        running, queued = active_counts(jobs)
        if running + queued >= max_queued:
            return None
        now = time.time()
        retained = 0
        for key in reversed(list(jobs)):
            job = jobs[key]
            if job["status"] in ("running", "queued"):
                continue
            completed_at = job.get("finished", job["created"])
            if retained >= 32 or now - completed_at > 3600:
                del jobs[key]
            else:
                retained += 1

        position = 0 if queued == 0 and running < executor_capacity(executor) else queued + 1
        status = "queued" if position else "running"
        job_id = job_id or uuid4().hex
        previous = jobs.get(job_id)
        if previous and not (replace_failed and previous["status"] == "failed"):
            raise ValueError("任务编号已存在。")
        ack = {"job_id": job_id, "status": status, "queue_position": position}
        if before_dispatch is not None:
            before_dispatch(ack)
        jobs[job_id] = {**fields, "created": now, "status": status, "queue_position": position,
                        "stage": f"排队中（前方还有 {position} 项）" if position else stage,
                        "cancel_event": threading.Event()}
        try:
            # The insertion order and the executor's submission order must agree.
            executor.submit(start_fn, job_id, stage, run, args)
        except BaseException:
            jobs.pop(job_id, None)
            if previous:
                jobs[job_id] = previous
            raise
        return ack


def complete_and_promote(jobs, lock, job_id, result, executor) -> None:
    with lock:
        if job_id in jobs:
            entry = jobs.pop(job_id)
            # A deadline request may have published a TD card while its drawing worker was unwinding.
            if not entry.get("degraded"):
                entry.update(result)
            entry.pop("_trace", None)
            entry["finished"] = time.time()
            # Keep terminal jobs ordered by completion time so slow jobs aren't evicted immediately.
            jobs[job_id] = entry
        running, _ = active_counts(jobs)
        slots = max(0, executor_capacity(executor) - running)
        position = 0
        for job in jobs.values():
            if job["status"] != "queued":
                continue
            if slots:
                job.update(status="running", queue_position=0, stage="正在准备生成…")
                slots -= 1
            else:
                position += 1
                job.update(queue_position=position, stage=f"排队中（前方还有 {position} 项）")


def strip_internal_fields(job: dict) -> dict:
    return {key: value for key, value in job.items() if key not in INTERNAL_JOB_FIELDS}
