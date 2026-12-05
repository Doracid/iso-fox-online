"""Local prompt and image workbench for the game's sprite service."""
import base64
import binascii
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timezone
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import io
import json
import os
from pathlib import Path
import re
from threading import Lock
from urllib.parse import parse_qs, urlsplit
from uuid import uuid4

from PIL import Image

from drawn_animation import ArtError
import fox_sheet
import libtv_drawing
import server


ROOT = Path(__file__).resolve().parent
STATIC = ROOT / "sprite_lab"
HISTORY = Path(os.environ.get("SPRITE_LAB_HISTORY", ROOT / "lab_runs"))
PORT = int(os.environ.get("SPRITE_LAB_PORT", "8766"))
FOX_REFERENCE = ROOT / "reference/fox-sprite-sheet.png"
FOX_ATLAS = ROOT.parent / "Assets/Art/Fox/FoxAtlas.png"
NEUTRAL_REFERENCE = fox_sheet.NEUTRAL_REFERENCE
ROLE_MARKER = fox_sheet.ROLE_MARKER
GENERIC_PROMPT = fox_sheet.GENERIC_PROMPT
MAX_REFERENCE_BYTES = 5 * 1024 * 1024
MAX_IMPORT_BYTES = 15 * 1024 * 1024
MAX_BODY = 22 * 1024 * 1024
MAX_PROMPT = 8000
IMAGE_TYPES = {"PNG": ("png", "image/png"), "JPEG": ("jpg", "image/jpeg"), "WEBP": ("webp", "image/webp")}
MIME = {ext: content_type for ext, content_type in IMAGE_TYPES.values()}
RUN_ID = re.compile(r"[a-f0-9]{32}\Z")
ARTIFACT = re.compile(r"(?:source|atlas|reference-[1-3])\.(?:png|jpg|webp)\Z")
LOCK = Lock()
WORKER = ThreadPoolExecutor(max_workers=1)
ACTIVE = None
LIBTV_LOGIN = None
LAB_MODELS = server.GAME_MODELS


class InputError(ValueError):
    pass


def inspect_image(data, *, label="模型返回的图片"):
    try:
        with Image.open(io.BytesIO(data)) as image:
            if image.format not in IMAGE_TYPES or getattr(image, "n_frames", 1) != 1:
                raise InputError("请选择单张 PNG、JPG 或 WebP 图片。")
            if min(image.size) < 16 or max(image.size) > 4096:
                raise InputError("图片每边需要在 16 到 4096 像素之间。")
            extension, media_type = IMAGE_TYPES[image.format]
            dimensions = image.size
            image.verify()
    except (OSError, Image.DecompressionBombError, SyntaxError) as error:
        raise InputError(f"{label}无法读取。") from error
    return extension, media_type, dimensions


def load_reference(item):
    if not isinstance(item, dict):
        raise InputError("参考图格式有误。")
    if item.get("builtin") == "fox":
        try:
            return "原版狐狸图", FOX_REFERENCE.read_bytes()
        except OSError as error:
            raise InputError("找不到项目中的原版狐狸参考图。") from error
    if item.get("builtin") == "neutral":
        try:
            return "30 格中性占位图", NEUTRAL_REFERENCE.read_bytes()
        except OSError as error:
            raise InputError("找不到默认占位图。") from error
    data_url = item.get("data")
    if not isinstance(data_url, str) or not data_url.startswith("data:image/"):
        raise InputError("请选择 PNG、JPG 或 WebP 参考图。")
    encoded = data_url.partition(",")[2]
    if len(encoded) > (MAX_REFERENCE_BYTES + 2) // 3 * 4:
        raise InputError("每张参考图最多 5 MB。")
    try:
        data = base64.b64decode(encoded, validate=True)
    except (binascii.Error, ValueError) as error:
        raise InputError("参考图无法解码。") from error
    if len(data) > MAX_REFERENCE_BYTES:
        raise InputError("每张参考图最多 5 MB。")
    name = item.get("name")
    return name[:100] if isinstance(name, str) and name else "参考图", data


def read_run(run_id):
    if not RUN_ID.fullmatch(run_id):
        return None
    try:
        with LOCK:
            return json.loads((HISTORY / run_id / "run.json").read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return None


def write_run(record):
    folder = HISTORY / record["id"]
    temporary = folder / "run.tmp"
    temporary.write_text(json.dumps(record, ensure_ascii=False), encoding="utf-8")
    temporary.replace(folder / "run.json")


def list_runs():
    if not HISTORY.is_dir():
        return []
    folders = sorted(
        (folder for folder in HISTORY.iterdir() if folder.is_dir() and RUN_ID.fullmatch(folder.name)),
        key=lambda folder: folder.stat().st_mtime,
        reverse=True,
    )
    records = []
    for folder in folders[:40]:
        record = read_run(folder.name)
        if record:
            records.append(record)
    return records


def save_source(record, raw, *, label="模型返回的图片"):
    ext, _, size = inspect_image(raw, label=label)
    folder = HISTORY / record["id"]
    folder.mkdir(parents=True, exist_ok=True)
    source = f"source.{ext}"
    (folder / source).write_bytes(raw)
    record.update(source=source, width=size[0], height=size[1])
    with LOCK:
        write_run(record)


def cut_atlas(record, raw, *, square_canvas=False, fit_canvas=False):
    try:
        png = fox_sheet.normalize_sheet(raw, square_canvas=square_canvas, fit_canvas=fit_canvas)
        with Image.open(io.BytesIO(png)) as atlas:
            server.validate_atlas(atlas.convert("RGBA"))
        (HISTORY / record["id"] / "atlas.png").write_bytes(png)
        record.update(atlas="atlas.png", format_status="passed")
    except (ArtError, server.ServiceError) as error:
        record.update(format_status="failed", format_error=str(error))
    record["status"] = "ready"


def import_sheet(raw, filename):
    record = {
        "id": uuid4().hex, "created": datetime.now(timezone.utc).isoformat(),
        "filename": filename[:100], "status": "running",
    }
    save_source(record, raw, label="导入的图片")
    try:
        cut_atlas(record, raw, fit_canvas=True)
    except OSError:
        record.update(status="ready", format_status="failed", format_error="保存图集失败，原图仍可查看。")
    with LOCK:
        write_run(record)
    return record


def run_drawing(record, settings, endpoint, payload):
    global ACTIVE
    try:
        libtv = record["model"] == libtv_drawing.MODEL_ID
        if libtv:
            def on_canvas(project):
                with LOCK:
                    record["libtv_project"] = project
                    write_run(record)

            raw = libtv_drawing.draw(HISTORY / ".libtv", HISTORY / record["id"], record,
                                     maximum_bytes=server.MAX_IMAGE_BYTES, on_canvas=on_canvas)
        else:
            raw = server.request_drawing(settings, endpoint, payload)
        save_source(record, raw)
        cut_atlas(record, raw, square_canvas=settings["model"] == server.KOLORS_MODEL,
                  fit_canvas=libtv or settings["model"] in server.ARK_MODELS)
    except (InputError, server.ServiceError, libtv_drawing.LibTVError) as error:
        record.update(status="failed", error=str(error))
    except Exception as error:
        print("Sprite lab:", type(error).__name__, flush=True)
        record.update(status="failed", error="测试台无法处理这次结果，请查看服务窗口。")
    finally:
        with LOCK:
            try:
                write_run(record)
            finally:
                ACTIVE = None


def start_run(body):
    global ACTIVE
    template = body.get("prompt")
    if not isinstance(template, str) or not template.strip() or len(template) > MAX_PROMPT:
        raise InputError(f"提示词需要是 1 到 {MAX_PROMPT} 字。")
    prompt = template
    description = None
    if ROLE_MARKER in template:
        value = body.get("character_description")
        if not isinstance(value, str) or not 1 <= len(value.strip()) <= 240 or ROLE_MARKER in value:
            raise InputError("请在「角色描述」填入 1 到 240 字。")
        description = value.strip()
        prompt = template.replace(ROLE_MARKER, description)
        if len(prompt) > MAX_PROMPT:
            raise InputError(f"替换角色后的提示词不能超过 {MAX_PROMPT} 字。")
    seed = body.get("seed")
    if seed is not None and (type(seed) is not int or not 0 <= seed <= 9_999_999_999):
        raise InputError("随机种子需要在 0 到 9999999999 之间。")
    settings = server.configuration()
    model = body.get("model", settings["model"])
    if not isinstance(model, str) or model not in LAB_MODELS:
        raise InputError("请选择受支持的绘图模型。")
    settings["model"] = model
    references = body.get("references")
    model_options = LAB_MODELS[model]
    minimum = model_options["min_references"]
    maximum = model_options["max_references"]
    if not isinstance(references, list) or not minimum <= len(references) <= maximum:
        raise InputError(f'{model_options["label"]} 支持 {minimum} 到 {maximum} 张参考图。')
    if seed is not None and not model_options.get("supports_seed", True):
        raise InputError(f'{model_options["label"]} 不支持固定随机种子，请留空。')
    libtv = model == libtv_drawing.MODEL_ID
    if libtv and not libtv_drawing.configured(HISTORY / ".libtv"):
        raise InputError("请先在测试台连接 LibTV 账号。")
    endpoint = None if libtv else server.drawing_endpoint(settings, has_references=bool(references))
    prepared = []
    encoded = []
    for index, item in enumerate(references, 1):
        name, data = load_reference(item)
        ext, media_type, _ = inspect_image(data, label="参考图")
        filename = f"reference-{index}.{ext}"
        if not libtv:
            encoded.append(f"data:{media_type};base64," + base64.b64encode(data).decode("ascii"))
        prepared.append(({"name": name, "file": filename}, data))
    payload = None if libtv else server.drawing_payload(model, prompt, encoded)
    if seed is not None:
        payload["seed"] = seed
    with LOCK:
        if ACTIVE is not None:
            return None
        run_id = uuid4().hex
        folder = HISTORY / run_id
        folder.mkdir(parents=True)
        record = {
            "id": run_id, "created": datetime.now(timezone.utc).isoformat(),
            "model": settings["model"], "prompt": prompt, "seed": seed,
            "references": [item for item, _ in prepared], "status": "running",
        }
        if description is not None:
            record.update(prompt_template=template, character_description=description)
        for item, data in prepared:
            (folder / item["file"]).write_bytes(data)
        write_run(record)
        ACTIVE = run_id
        response = record.copy()
        WORKER.submit(run_drawing, record, settings, endpoint, payload)
        return response


class Handler(BaseHTTPRequestHandler):
    def log_message(self, fmt, *args):
        pass

    def respond(self, status, content, media_type, *, download=None):
        self.send_response(status)
        self.send_header("Content-Type", media_type)
        self.send_header("Content-Length", str(len(content)))
        self.send_header("Cache-Control", "no-store")
        self.send_header("X-Content-Type-Options", "nosniff")
        self.send_header("X-Frame-Options", "DENY")
        self.send_header("Referrer-Policy", "no-referrer")
        self.send_header("Content-Security-Policy",
                         "default-src 'self'; img-src 'self' data: blob:; frame-ancestors 'none'; base-uri 'none'")
        if download:
            self.send_header("Content-Disposition", f'attachment; filename="{download}"')
        self.end_headers()
        try:
            self.wfile.write(content)
        except (BrokenPipeError, ConnectionResetError):
            pass

    def reply(self, status, value):
        self.respond(status, json.dumps(value, ensure_ascii=False).encode("utf-8"), "application/json; charset=utf-8")

    def local_origin(self, *, post=False):
        host = self.headers.get("Host")
        address = self.server.server_port
        if host not in (f"127.0.0.1:{address}", f"localhost:{address}"):
            self.reply(403, {"error": "测试台仅支持本机访问。"})
            return False
        origin = self.headers.get("Origin")
        if post and origin != f"http://{host}":
            self.reply(403, {"error": "请在测试台页面内提交请求。"})
            return False
        return True

    def file(self, path, media_type, *, download=None):
        try:
            content = path.read_bytes()
        except OSError:
            self.reply(404, {"error": "未找到文件。"})
            return
        self.respond(200, content, media_type, download=download)

    def do_GET(self):
        if not self.local_origin():
            return
        url = urlsplit(self.path)
        routes = {
            "/": (STATIC / "index.html", "text/html; charset=utf-8"),
            "/lab.css": (STATIC / "lab.css", "text/css; charset=utf-8"),
            "/lab.js": (STATIC / "lab.js", "text/javascript; charset=utf-8"),
            "/assets/fox-reference.png": (FOX_REFERENCE, "image/png"),
            "/assets/fox-atlas.png": (FOX_ATLAS, "image/png"),
            "/assets/neutral-reference.png": (NEUTRAL_REFERENCE, "image/png"),
        }
        if url.path in routes:
            self.file(*routes[url.path])
            return
        if url.path == "/api/options":
            settings = server.configuration()
            self.reply(200, {
                "configured": (libtv_drawing.configured(HISTORY / ".libtv") if settings["model"] == libtv_drawing.MODEL_ID
                               else server.drawing_configured(settings)), "model": settings["model"],
                "models": [
                    {"id": model, **options, "configured": bool(server.drawing_key(dict(settings, model=model)))}
                    for model, options in server.IMAGE_MODELS.items()
                ] + [{"id": libtv_drawing.MODEL_ID, **libtv_drawing.OPTIONS, "login": "libtv",
                      "configured": libtv_drawing.configured(HISTORY / ".libtv")}],
                "prompt": GENERIC_PROMPT, "role_marker": ROLE_MARKER, "max_reference_mb": 5,
            })
            return
        if url.path == "/api/runs":
            self.reply(200, {"runs": list_runs(), "active": ACTIVE})
            return
        if url.path == "/api/libtv/login":
            exit_code = LIBTV_LOGIN.poll() if LIBTV_LOGIN is not None else 1
            ready = exit_code == 0 and libtv_drawing.configured(HISTORY / ".libtv")
            self.reply(200, {"status": "ready" if ready else "pending" if exit_code is None else "failed",
                             "url": LIBTV_LOGIN.url if exit_code is None else None})
            return
        parts = url.path.strip("/").split("/")
        if len(parts) in (3, 4) and parts[:2] == ["api", "runs"]:
            record = read_run(parts[2])
            if record and len(parts) == 3:
                self.reply(200, record)
                return
            if record and ARTIFACT.fullmatch(parts[3]):
                file = parts[3]
                self.file(HISTORY / parts[2] / file, MIME[file.rsplit(".", 1)[-1]],
                          download=file if url.query == "download" else None)
                return
        self.reply(404, {"error": "未找到页面。"})

    def do_POST(self):
        if not self.local_origin(post=True):
            return
        url = urlsplit(self.path)
        if url.path == "/api/import":
            self.import_image(url)
            return
        if url.path == "/api/libtv/login":
            self.login_libtv()
            return
        if self.path != "/api/runs":
            self.reply(404, {"error": "未找到接口。"})
            return
        try:
            length = int(self.headers.get("Content-Length", "0"))
            if self.headers.get_content_type() != "application/json" or not 0 < length <= MAX_BODY:
                raise InputError("请求格式无效，或参考图合计过大。")
            body = json.loads(self.rfile.read(length))
            if not isinstance(body, dict):
                raise InputError("请求格式无效。")
            record = start_run(body)
        except (ValueError, server.ServiceError) as error:
            message = str(error) if isinstance(error, (InputError, server.ServiceError)) else "请求格式无法读取。"
            self.reply(400, {"error": message})
            return
        if record is None:
            self.reply(409, {"error": "已有一次绘图在进行。", "active": ACTIVE})
        else:
            self.reply(202, record)

    def import_image(self, url):
        try:
            length = int(self.headers.get("Content-Length", "0"))
            if not 0 < length <= MAX_IMPORT_BYTES:
                raise InputError("请选择一张不超过 15 MB 的精灵图。")
            filename = parse_qs(url.query).get("name", ["导入的精灵图"])[0]
            record = import_sheet(self.rfile.read(length), filename)
        except (ValueError, OSError) as error:
            if isinstance(error, InputError):
                self.reply(400, {"error": str(error)})
            elif isinstance(error, OSError):
                self.reply(500, {"error": "本地精灵图无法保存。"})
            else:
                self.reply(400, {"error": "无法读取导入请求。"})
            return
        self.reply(201, record)

    def login_libtv(self):
        global LIBTV_LOGIN
        try:
            with LOCK:
                if LIBTV_LOGIN is None or LIBTV_LOGIN.poll() is not None:
                    LIBTV_LOGIN = libtv_drawing.Login(HISTORY / ".libtv")
        except libtv_drawing.LibTVError as error:
            self.reply(503, {"error": str(error)})
            return
        self.reply(202, {"status": "pending"})


def main():
    with ThreadingHTTPServer(("127.0.0.1", PORT), Handler) as http:
        HISTORY.mkdir(parents=True, exist_ok=True)
        for path in HISTORY.glob("*/run.json"):
            record = read_run(path.parent.name)
            if record and record.get("status") == "running":
                if record.get("source"):
                    record.update(status="ready", format_status="failed", format_error="上次切图被中断，原图可查看。")
                else:
                    record.update(status="failed", error="上次生成时服务已关闭。")
                write_run(record)
        print(f"AI Sprite Lab: http://127.0.0.1:{http.server_port}/", flush=True)
        try:
            http.serve_forever()
        except KeyboardInterrupt:
            pass


if __name__ == "__main__":
    main()
