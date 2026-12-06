"""Local records of prompts, references and outputs for the combat workbench."""
from contextlib import contextmanager
from datetime import datetime, timezone
import io
import json
from pathlib import Path
import re
from threading import Lock, RLock
import time
from weakref import WeakValueDictionary

from PIL import Image, ImageDraw


RUN_ID = re.compile(r"[a-f0-9]{32}\Z")
IMAGE_FILE = re.compile(r"step-[0-9]+-[0-9]+\.(?:png|jpe?g|webp)\Z")
IMAGE_TYPES = {"PNG": "png", "JPEG": "jpg", "WEBP": "webp"}
FILE_LOCK = RLock()  # Kept for callers that import the old symbol.
_LOCKS_GUARD = Lock()
_FOLDER_LOCKS = WeakValueDictionary()
MELEE_REVIEW_STEP = "AI 检查近战动作画面"
MELEE_ART_GATE = "验收近战动作画面"


def folder_lock(folder):
    key = Path(folder).resolve()
    with _LOCKS_GUARD:
        lock = _FOLDER_LOCKS.get(key)
        if lock is None:
            lock = _FOLDER_LOCKS[key] = RLock()
        return lock


class _LockedStage(dict):
    """Dict subclass synchronizing mutations against Trace.save() json.dumps()."""
    def __init__(self, lock, *args, **kwargs):
        self._lock = lock
        super().__init__(*args, **kwargs)

    def __setitem__(self, key, value):
        with self._lock:
            super().__setitem__(key, value)

    def __delitem__(self, key):
        with self._lock:
            super().__delitem__(key)

    def update(self, *args, **kwargs):
        with self._lock:
            super().update(*args, **kwargs)

    def setdefault(self, key, default=None):
        with self._lock:
            return super().setdefault(key, default)

    def pop(self, *args):
        with self._lock:
            return super().pop(*args)


class Trace:
    def __init__(self, folder, description, mode, *, existing=None):
        self.folder = Path(folder)
        self.folder.mkdir(parents=True, exist_ok=True)
        self._lock = folder_lock(self.folder)
        self._started = time.monotonic()
        self.record = existing if existing is not None else {"id": self.folder.name, "description": description, "mode": mode, "status": "running",
                       "created": datetime.now(timezone.utc).isoformat(), "steps": []}
        self.save()

    def save(self):
        temporary = self.folder / "trace.tmp"
        destination = self.folder / "trace.json"
        with self._lock:
            payload = json.dumps(self.record, ensure_ascii=False)
            for delay in (.02, .05, .1, .2):
                try:
                    temporary.write_text(payload, encoding="utf-8")
                    temporary.replace(destination)
                    return
                except PermissionError:
                    time.sleep(delay)
            temporary.write_text(payload, encoding="utf-8")
            temporary.replace(destination)

    def finish(self, status, error=None):
        with self._lock:
            self.record.update(status=status, error=error)
            self.save()

    @contextmanager
    def step(self, title, *, model=None, messages=None, options=None, worker=None):
        with self._lock:
            started = time.monotonic()
            stage = _LockedStage(
                self._lock,
                index=len(self.record["steps"]), title=title, status="running",
                started_offset=round(started - self._started, 2),
                model=model, messages=messages, options=options, images=[],
            )
            if worker is not None:
                stage["worker"] = worker
            self.record["steps"].append(stage)
            self.save()
        outcome = {}
        failed = False
        try:
            yield stage
        except BaseException as error:
            failed = True
            outcome.update(status="failed", error=str(error) if type(error).__module__ in
                           ("drawn_animation", "server", "__main__", "workshop_form", "gen_scheduler", "api_adapters")
                           else "处理失败，请查看本机服务日志。")
            if getattr(error, "diagnostics", None):
                outcome["diagnostics"] = error.diagnostics
            if getattr(error, "retryable", False):
                outcome["retryable"] = True
            raise
        else:
            outcome["status"] = "ready"
        finally:
            with self._lock:
                stage.update(outcome, elapsed=round(time.monotonic() - started, 2))
                try:
                    self.save()
                except OSError:
                    if not failed:
                        raise

    def image(self, stage, name, raw):
        try:
            with Image.open(io.BytesIO(raw)) as image:
                extension = IMAGE_TYPES.get(image.format)
                if not extension:
                    return
                size = list(image.size)
        except (OSError, Image.DecompressionBombError):
            return
        with self._lock:
            file = f"step-{stage['index']}-{len(stage['images'])}.{extension}"
            (self.folder / file).write_bytes(raw)
            stage["images"].append({"name": name, "file": file, "size": size})
            self.save()


def read(folder):
    folder = Path(folder)
    try:
        with folder_lock(folder):
            return json.loads((folder / "trace.json").read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return None


def recorded_tags(record):
    for step in reversed(record.get("steps", [])):
        result = step.get("result")
        if step["status"] != "ready" or not isinstance(result, dict):
            continue
        if step["title"] in ("AI 选择角色标签 · 校验", "采用补全描述的战斗标签"):
            return result
        if step["title"] == "复用已校验的标签和角色图集" and isinstance(result.get("标签"), dict):
            return result["标签"]
    return None


def can_resume_design(record):
    if not record or record.get("status") != "failed" or record.get("mode") == "demo":
        return False
    steps = record.get("steps", [])
    atlas_ready = any(step["status"] == "ready" and step["title"] in (
        "切图并检查角色图集", "复用已校验的标签和角色图集") for step in steps)
    last = steps[-1] if steps else {}
    if not atlas_ready or recorded_tags(record) is None or last.get("status") != "failed":
        return False
    title = last.get("title")
    if title in ("AI 设计攻击动作与技能 · 校验", "AI 修正实战技能方案 · 校验", "实战输出验收",
                 MELEE_ART_GATE, MELEE_REVIEW_STEP + " · 校验", "AI 定位近战释放点 · 校验"):
        return True
    return (title in ("AI 设计攻击动作与技能", "AI 设计攻击动作与技能 · 接口重试",
                      "AI 修正实战技能方案", "AI 修正实战技能方案 · 接口重试",
                      MELEE_REVIEW_STEP, MELEE_REVIEW_STEP + " · 接口重试")
            and (last.get("retryable") or (last.get("diagnostics") or {}).get("exception") == "TimeoutError"))


def recent_records(folder):
    entries = []
    for file in Path(folder).glob("*/trace.json"):
        try:
            entries.append((file.stat().st_mtime, file))
        except OSError:
            continue
    for _, file in sorted(entries, key=lambda item: item[0], reverse=True):
        record = read(file.parent)
        if record:
            yield record


def recent(folder):
    history = []
    for record in recent_records(folder):
        history.append({key: record[key] for key in ("id", "description", "created", "mode", "status")})
        if len(history) == 30:
            break
    return history


def final_profile(record):
    return next((step.get("result", {}) for step in reversed(record.get("steps", []))
                 if step["title"] == "打包形态并检查联机大小" and step["status"] == "ready"), {})


DEMO_DESCRIPTION = "深紫色豆荚射手"
DEMO_COMMON = {"enabled": True, "windup": .18, "active": .1, "recovery": .2, "cooldown": .5,
               "damage": 22, "knockback": .2, "eventFrame": 2}


def demo_answer(label):
    if label == "AI 补全角色描述":
        return json.dumps({"mode":"name_only", "subject":DEMO_DESCRIPTION, "subjectKind":"creature",
                           "role":"shooter", "style":"damageOverTime",
                           "reason":"远程种子能持续压制", "appearance":"深紫色弯豆荚、短橙根和两片肩叶",
                           "melee":{"enabled":True,"description":"用肩叶横扫前方","action":"normal","effects":[]},
                           "ranged":{"enabled":True,"description":"喷出浅绿种子，命中时使目标中毒","flight":"straight","effects":["poison"]}},
                          ensure_ascii=False)
    if label == "AI 选择角色标签":
        return json.dumps({"role":"shooter","style":"damageOverTime","reason":"豆荚射手用种子持续压制"}, ensure_ascii=False)
    if label == "AI 核对主体与额外人物":
        return json.dumps({"matches_subject": True, "has_extra_characters": False})
    if label == "AI 检查角色图集":
        return json.dumps({"sprite_count": 30, "matches_description": True, "same_character": True,
                           "idle_then_move": [True] * 5, "frame_facings": [[direction] * 6 for direction in
                                       ("down", "down_right", "right", "up_right", "up")]})
    if label.endswith("释放点"):
        return json.dumps({"anchors": [{"x": x, "y": .56} for x in (.48, .62, .74, .62, .48)]})
    return json.dumps({
        "health":94, "move":1.0, "balanceReason":"近战防身，毒种维持远程压力。",
        "melee": {**DEMO_COMMON, "name": "扫叶", "motion": "前倾并向外扫动肩叶，然后回到直立姿势",
                  "origin": "肩叶根部", "effect": "淡紫色扇形叶光", "shape": "sector",
                  "reach": 2, "angle": 100, "radius": .2},
        "ranged": {**DEMO_COMMON, "name": "吐豌豆", "motion": "豆荚收缩再张开，喷出种子后回弹",
                   "origin": "腹侧黄铜种孔", "effect": "一粒浅绿圆形豌豆", "speed": 24,
                   "effects":[{"kind":"poison","trigger":"hit","damage":2,"interval":.5,"duration":2.5}],
                   "art":{"kind":"poison","description":"浅绿色孢子气泡"},
                   "radius": .24, "distance": 8, "pierce": False},
    }, ensure_ascii=False, indent=2)


def demo_effect(ink, attack, x, y, row):
    if attack == "ranged":
        head_x, head_y = ((26, 31), (31, 31), (33, 26), (31, 21), (26, 19))[row]
        head = (x + head_x, y + head_y)
        tail = (x + 26 - (head_x - 26) * 2, y + 26 - (head_y - 26) * 2)
        ink.line((tail, head), "#83c363", width=6)
        ink.ellipse((head[0] - 9, head[1] - 9, head[0] + 9, head[1] + 9), "#76ac54", "#234b39", width=2)
        ink.rectangle((head[0], head[1] - 5, head[0] + 3, head[1] - 3), "#cee990")
    else:
        swipe = (
            ((7, 13), (12, 34), (26, 43), (40, 34), (45, 13), (36, 25), (26, 30), (16, 25)),
            ((6, 34), (18, 43), (34, 42), (43, 33), (44, 17), (38, 7), (34, 25), (24, 35)),
            ((13, 7), (34, 12), (43, 26), (34, 40), (13, 45), (25, 36), (30, 26), (25, 16)),
            ((6, 18), (18, 9), (34, 10), (43, 19), (44, 35), (38, 45), (34, 27), (24, 17)),
            ((7, 39), (12, 18), (26, 9), (40, 18), (45, 39), (36, 27), (26, 22), (16, 27)),
        )[row]
        ink.polygon([(x + dx, y + dy) for dx, dy in swipe],
                    "#ceaddb", "#774d89", width=2)


def demo_sheet(attack=None):
    if attack == "overlay":
        layer = Image.new("RGBA", (192, 48))
        ink = ImageDraw.Draw(layer)
        for col in range(4):
            x = col * 48
            ink.ellipse((x + 12, 14 + col, x + 34, 34 + col), outline="#3bdc8a", width=4)
            ink.rectangle((x + 22, 23, x + 25, 27), "#195545")
        buffer = io.BytesIO()
        layer.save(buffer, "PNG")
        return buffer.getvalue()
    pixels = Image.new("RGBA", (312, 260))
    ink = ImageDraw.Draw(pixels)
    for row in range(5):
        for col in range(6):
            x, y = col * 52, row * 52
            if attack and col == 5:
                demo_effect(ink, attack, x, y, row)
                continue
            rise = (0, -2, 3, 1, -3, 2)[col]
            for offset in (16, 23, 31):
                ink.rectangle((x + offset, y + 33 + rise, x + offset + 3, y + 41 + rise), "#c58048")
            ink.ellipse((x + 12, y + 10 + rise, x + 37, y + 36 + rise), "#705391", "#3a254e", width=2)
            ink.polygon([(x+13, y+22+rise), (x+7+(col % 2)*3, y+11+rise),
                         (x+23, y+16+rise)], "#9681b2", "#3a254e", width=2)
            if row < 4:
                front = (20, 26, 32, 30)[row]
                ink.rectangle((x + front, y + 23 + rise, x + front + 6, y + 28 + rise), "#bc9d64")
                ink.point((x + front + 2, y + 24 + rise), "#352f31")
    output = io.BytesIO()
    pixels.resize((624, 520), Image.Resampling.NEAREST).save(output, "PNG")
    return output.getvalue()
