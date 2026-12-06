"""Cooperative cancellation and joined waves for the character pipelines."""
from collections.abc import Callable
from concurrent.futures import ThreadPoolExecutor, wait
from functools import partial
import inspect
import threading
from typing import Any

from gen_scheduler import JobCancelledError


def check_cancelled(cancel_event: threading.Event | None) -> None:
    if cancel_event is not None and cancel_event.is_set():
        raise JobCancelledError("生成任务已取消。")


class ProgressAggregator:
    def __init__(self, emit):
        self._emit = emit
        self._lock = threading.Lock()
        self._active = {}

    def _snapshot(self):
        labels = [self._active[key] for key in sorted(self._active)]
        if len(labels) == 1:
            return labels[0]
        if labels:
            return "并行生成中：" + " + ".join(label.rstrip("…") for label in labels) + "…"
        return None

    def update(self, worker, label):
        with self._lock:
            self._active[worker] = label
            message = self._snapshot()
        if message is not None:
            self._emit(message)

    start = update

    def finish(self, worker):
        with self._lock:
            self._active.pop(worker, None)
            message = self._snapshot()
        if message is not None:
            self._emit(message)

    def task(self, worker, label, fn, *args):
        """Wrap a wave task, passing its scoped progress callback to fn."""
        def run():
            self.start(worker, label)
            failed = False
            try:
                return fn(partial(self.update, worker), *args)
            except BaseException:
                failed = True
                raise
            finally:
                try:
                    self.finish(worker)
                except Exception:
                    if not failed:
                        raise
        return run


def run_parallel_wave(tasks: dict[str, Callable[[], Any]], *, cancel_event: threading.Event | None = None,
                      fail_fast: bool = True) -> dict[str, Any]:
    check_cancelled(cancel_event)
    errors = []
    error_lock = threading.Lock()
    state = {"external_cancel": False, "wave_set_cancel": False}

    def run(fn):
        try:
            check_cancelled(cancel_event)
            result = fn()
            check_cancelled(cancel_event)
            return result
        except BaseException as error:
            with error_lock:
                errors.append(error)
                if cancel_event is not None and cancel_event.is_set() and not state["wave_set_cancel"]:
                    state["external_cancel"] = True
                elif fail_fast and cancel_event is not None:
                    state["wave_set_cancel"] = True
                    cancel_event.set()
            raise

    if len(tasks) <= 1:
        return {name: run(fn) for name, fn in tasks.items()}
    with ThreadPoolExecutor(max_workers=len(tasks)) as pool:
        futures = {name: pool.submit(run, fn) for name, fn in tasks.items()}
        wait(futures.values())
    if errors:
        if state["external_cancel"]:
            cancelled = next((error for error in errors if isinstance(error, JobCancelledError)), None)
            if cancelled is not None:
                raise cancelled
        raise next((error for error in errors if not isinstance(error, JobCancelledError)), errors[0])
    return {name: future.result() for name, future in futures.items()}


def call_with_supported_kwargs(fn, *args, **kwargs):
    """Filter optional keywords before invoking legacy fixed-signature callbacks."""
    try:
        params = inspect.signature(fn).parameters
    except (TypeError, ValueError):
        return fn(*args)
    if not any(p.kind == inspect.Parameter.VAR_KEYWORD for p in params.values()):
        kwargs = {key: value for key, value in kwargs.items() if key in params and
                  params[key].kind in (inspect.Parameter.POSITIONAL_OR_KEYWORD, inspect.Parameter.KEYWORD_ONLY)}
    return fn(*args, **kwargs)


def bind_worker(fn, worker, cancel_event, **defaults):
    def call(*args, **options):
        check_cancelled(cancel_event)
        merged = {**defaults, **options, "worker": worker, "cancel_event": cancel_event}
        result = call_with_supported_kwargs(fn, *args, **merged)
        check_cancelled(cancel_event)
        return result
    return call


class WorkerTrace:
    """Tag and check each new step, including steps created by legacy validators."""
    def __init__(self, trace, worker, cancel_event):
        self._trace = trace
        self.step = bind_worker(trace.step, worker, cancel_event)
        self.image = trace.image

    def __getattr__(self, name):
        return getattr(self._trace, name)
