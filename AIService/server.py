"""Local image-generation bridge for Iso Fox Online."""
import base64
from collections import deque
from concurrent.futures import ThreadPoolExecutor
import errno
import http.client
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import io
import ipaddress
import json
import os
from pathlib import Path
import re
import secrets
import socket
import threading
from tempfile import TemporaryDirectory
import time
import urllib.error
import urllib.parse
import urllib.request
from uuid import uuid4

from PIL import Image
from drawn_animation import ArtError
import fox_sheet
import chat_form
import combat_form
import combat_trace
import libtv_drawing
import workshop_form

ROOT = Path(__file__).resolve().parent
COMBAT_WEB = ROOT / "combat_lab"
COMBAT_ROUTES = {
    "/combat": ("index.html", "text/html; charset=utf-8"),
    "/combat.css": ("combat.css", "text/css; charset=utf-8"),
    "/combat.js": ("combat.js", "text/javascript; charset=utf-8"),
}
WORKSHOP_WEB = ROOT / "workshop_lab"
WORKSHOP_DIR = ROOT / "workshop_generated"
WORKSHOP_ROUTES = {
    "/workshop": ("index.html", "text/html; charset=utf-8"),
    "/workshop.css": ("workshop.css", "text/css; charset=utf-8"),
    "/workshop.js": ("workshop.js", "text/javascript; charset=utf-8"),
}
DEFAULT_URL = "https://api.siliconflow.cn/v1/images/generations"
DEFAULT_MODEL = "Qwen/Qwen-Image-Edit-2509"
KOLORS_MODEL = "Kwai-Kolors/Kolors"
OPENAI_MODEL = "gpt-image-2.5-sunburst"
OPENAI_API = "https://api.openai.com/v1"
OPENAI_IMAGE_SIZE = "1248x1040"
OPENAI_VISION_MODEL = "gpt-5.4-mini"
DEFAULT_REVIEW_MODEL = "deepseek-ai/DeepSeek-V4.1-Flash"
ARK_MODEL = "doubao-seedream-5-5-261028"
ARK_FLASH_MODEL = "doubao-seedream-5-0-flash-260915"
ARK_PRO_MODEL = "doubao-seedream-5-0-pro-260628"
ARK_MODELS = (ARK_MODEL, ARK_FLASH_MODEL, ARK_PRO_MODEL)
ARK_API = "https://ark.cn-beijing.volces.com/api/v3/images/generations"
DRAWING_URLS = (DEFAULT_URL, "https://api.siliconflow.com/v1/images/generations")
IMAGE_MODELS = {
    DEFAULT_MODEL: {"label": "Qwen-Image-Edit-2509", "min_references": 1, "max_references": 3},
    KOLORS_MODEL: {"label": "Kolors", "min_references": 0, "max_references": 1, "image_size": "1024x1024"},
    OPENAI_MODEL: {"label": "OpenAI GPT Image", "min_references": 0, "max_references": 3, "supports_seed": False},
    ARK_MODEL: {"label": "火山方舟 · Seedream 5.5", "min_references": 0, "max_references": 3, "supports_seed": False},
    ARK_FLASH_MODEL: {"label": "火山方舟 · Seedream 5.0 Flash（测试省费）", "min_references": 0, "max_references": 3, "supports_seed": False},
    ARK_PRO_MODEL: {"label": "火山方舟 · Seedream 5.0 Pro", "min_references": 0, "max_references": 3, "supports_seed": False},
}
GAME_MODELS = {**IMAGE_MODELS, libtv_drawing.MODEL_ID: libtv_drawing.OPTIONS}
LIBTV_DIRECTORY = Path(os.environ.get("SPRITE_LAB_HISTORY", ROOT / "lab_runs")) / ".libtv"
MAX_IMAGE_BYTES = 24 * 1024 * 1024
PIPELINE_VERSION = 25
VISION_TIMEOUT = 120
ANCHOR_TIMEOUT = 45
VISION_ATTEMPTS = 3
TRANSIENT_HTTP = (408, 429, 500, 502, 503, 504)
JOBS = {}
LOCK = threading.Lock()
EXECUTOR = ThreadPoolExecutor(max_workers=1)

class ServiceError(Exception):
    def __init__(self, message, *, retryable=False, diagnostics=None):
        super().__init__(message)
        self.retryable = retryable
        self.diagnostics = diagnostics or {}


def transport_failure(action, error):
    reason = error.reason if isinstance(error, urllib.error.URLError) else error
    if isinstance(reason, http.client.RemoteDisconnected):
        message = f"{action}时连接被对端关闭，未收到 HTTP 响应。"
    elif isinstance(reason, TimeoutError):
        message = f"{action}超时。"
    elif isinstance(reason, http.client.IncompleteRead):
        message = f"{action}时连接中断，响应未接收完整。"
    else:
        message = f"{action}时连接失败。"
    return ServiceError(message, retryable=isinstance(reason, (
        TimeoutError, ConnectionError, http.client.RemoteDisconnected, http.client.IncompleteRead)),
        diagnostics={"exception": type(reason if isinstance(reason, Exception) else error).__name__})


def clean_api_url(value):
    # Accept an endpoint copied out of a curl line ending in a continuation marker.
    return value.strip().rstrip("\\").rstrip().rstrip("/") if isinstance(value, str) else ""


def validated_api_url(value):
    url = clean_api_url(value)
    if url not in DRAWING_URLS:
        raise ServiceError("请填写硅基流动的图像生成地址，例如 https://api.siliconflow.cn/v1/images/generations。")
    return url


def stored_configuration():
    path = ROOT / "config.json"
    return json.loads(path.read_text(encoding="utf-8-sig")) if path.exists() else {}


def configuration():
    data = stored_configuration()
    url = clean_api_url(data.get("api_url", DEFAULT_URL))
    model = data.get("model", DEFAULT_MODEL)
    # Map earlier SiliconFlow presets to the image-conditioned model.
    if url in DRAWING_URLS and model in (
        "OpenMOSS-Team/MOSS-Image", "Qwen/Qwen-Image", "Qwen/Qwen-Image-Edit"
    ):
        model = DEFAULT_MODEL
    return {
        "api_url": url,
        "model": model,
        "api_key": os.getenv("AI_PROVIDER_API_KEY", data.get("api_key", "")),
        "openai_api_key": os.getenv("FOX_OPENAI_API_KEY") or data.get("openai_api_key", ""),
        "ark_api_key": os.getenv("ARK_API_KEY") or data.get("ark_api_key", ""),
        "service_token": os.getenv("AI_SERVICE_TOKEN", data.get("service_token", "")),
        "image_result_path": data.get("image_result_path", ""),
        "review_model": data.get("review_model", DEFAULT_REVIEW_MODEL),
    }


def read_limited(response, maximum):
    data = response.read(maximum + 1)
    if len(data) > maximum:
        raise ServiceError("API 返回的图片过大，请调整生成设置。")
    return data


def image_value(response, result_path=""):
    """Accept common OpenAI and MiniMax image response envelopes."""
    if result_path:
        value = response
        try:
            for part in result_path.split("."):
                value = value[int(part)] if isinstance(value, list) else value[part]
        except (KeyError, IndexError, ValueError, TypeError) as error:
            raise ServiceError("image_result_path 无法定位图片字段，请核对 API 返回格式。") from error
        if isinstance(value, str) and value:
            return value
        raise ServiceError("配置的图片字段没有返回图片。")
    if isinstance(response, str):
        return response
    if isinstance(response, list):
        for item in response:
            try:
                return image_value(item)
            except ServiceError:
                continue
    if isinstance(response, dict):
        for key in ("b64_json", "image_base64", "image_url", "image_urls", "image_base64s",
                    "url", "images", "data", "output", "result", "body"):
            if key in response:
                try:
                    return image_value(response[key])
                except ServiceError:
                    continue
    raise ServiceError("API 已返回，但没有识别到图片。请在 config.json 设置 image_result_path。")


class SafeImageRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, request, fp, code, msg, headers, newurl):
        validate_image_url(newurl)
        return super().redirect_request(request, fp, code, msg, headers, newurl)


def validate_image_url(url):
    parsed = urllib.parse.urlparse(url)
    if parsed.scheme != "https" or not parsed.hostname or parsed.username or parsed.password:
        raise ServiceError("图片下载地址需要使用 HTTPS。")
    host = parsed.hostname.lower()
    if host == "localhost" or host.endswith(".local"):
        raise ServiceError("图片地址无效。")
    try:
        if not ipaddress.ip_address(host).is_global:
            raise ServiceError("图片地址无效。")
    except ValueError:
        pass


def fetch_image(value):
    if value.startswith("https://"):
        validate_image_url(value)
        opener = urllib.request.build_opener(SafeImageRedirect())
        with opener.open(value, timeout=90) as response:
            return read_limited(response, MAX_IMAGE_BYTES)
    if value.startswith("data:"):
        value = value.split(",", 1)[-1]
    try:
        result = base64.b64decode(value, validate=True)
    except (ValueError, base64.binascii.Error) as error:
        raise ServiceError("API 图片内容无法解码。", retryable=True,
                           diagnostics={"reply_kind": "invalid_base64"}) from error
    if len(result) > MAX_IMAGE_BYTES:
        raise ServiceError("API 返回的图片过大。")
    return result


def validate_atlas(image, directions=5):
    """Reject empty fragments and grid/background edges before publishing animation frames."""
    columns = fox_sheet.COLUMNS if image.size == fox_sheet.SIZE else 8
    if image.size not in ((256, 256), (416, 416), fox_sheet.SIZE):
        raise ServiceError("处理后的图集尺寸无效。")
    cell = image.width // columns
    for row in range(directions):
        for column in range(columns):
            alpha = image.crop((column * cell, row * cell, (column + 1) * cell, (row + 1) * cell)).getchannel("A")
            mask = alpha.point(lambda value: 255 if value >= 32 else 0)
            bounds = mask.getbbox()
            count = mask.histogram()[255]
            if (bounds is None or count < 16 or bounds[0] < 1 or bounds[1] < 1
                    or bounds[2] >= cell or bounds[3] >= cell or bounds[2] - bounds[0] < 4 or bounds[3] - bounds[1] < 4):
                raise ServiceError(
                    f"AI 图集第 {row + 1} 行第 {column + 1} 格缺少完整角色或超出边界。"
                    "本次生成未通过动画检查，当前形态继续保留。"
                )


def normalize_atlas(data):
    try:
        with Image.open(io.BytesIO(data)) as original:
            if original.width != original.height or not 256 <= original.width <= 4096:
                raise ServiceError("AI 图集需要是 256 至 4096 像素的正方形图片。")
            image = original.convert("RGBA")
    except (OSError, Image.DecompressionBombError) as error:
        raise ServiceError("API 没有返回可读取的图片。") from error
    # Remove only border-connected magenta so enclosed pink details survive.
    width = image.width
    cell_size = width // 8
    if width % 8:
        raise ServiceError("AI 图集尺寸无法分成 8 × 8 格。")
    result = Image.new("RGBA", (256, 256))
    for row in range(5):
        for column in range(8):
            tile = image.crop((column * cell_size, row * cell_size,
                               (column + 1) * cell_size, (row + 1) * cell_size))
            pixels = tile.load()
            border = deque()
            for index in range(cell_size):
                border.extend(((index, 0), (index, cell_size - 1), (0, index), (cell_size - 1, index)))
            visited = set()
            while border:
                x, y = border.popleft()
                if (x, y) in visited or not (0 <= x < cell_size and 0 <= y < cell_size):
                    continue
                visited.add((x, y))
                red, green, blue, alpha = pixels[x, y]
                if alpha == 0 or (red >= 155 and blue >= 145 and green <= 130 and min(red, blue) - green >= 65):
                    pixels[x, y] = (0, 0, 0, 0)
                    border.extend(((x - 1, y), (x + 1, y), (x, y - 1), (x, y + 1)))
            tile = tile.resize((32, 32), Image.Resampling.NEAREST)
            result.paste(tile, (column * 32, row * 32))
    validate_atlas(result)
    output = io.BytesIO()
    result.save(output, format="PNG", optimize=True)
    png = output.getvalue()
    if len(png) > 128 * 1024:
        raise ServiceError("生成的形态图集过大。")
    return png


def provider_http_message(error, api_key, diagnostics=None):
    messages = {
        401: "图像 API Key 验证失败，请重新配置。",
        403: "图像 API 拒绝访问，请核对模型权限和访问要求。",
        429: "图像 API 的额度或频率受限，请稍后再试。",
        400: "图像 API 拒绝了请求，请核对模型、额度及请求格式。",
        402: "图像 API 提示余额不足，请检查充值余额和代金券适用范围。",
    }
    if diagnostics is not None:
        diagnostics["http_status"] = error.code
    try:
        body = json.loads(error.read(16384).decode("utf-8", "replace"))
        detail = body.get("error", body) if isinstance(body, dict) else None
        provider_code = detail.get("code", "") if isinstance(detail, dict) else ""
        if diagnostics is not None and isinstance(provider_code, str) and provider_code and len(provider_code) <= 120:
            diagnostics["provider_code"] = provider_code.replace(api_key, "[已隐藏]") if api_key else provider_code
        if isinstance(detail, dict):
            detail = detail.get("message", detail.get("msg"))
        wording = detail.casefold() if isinstance(detail, str) else ""
        if error.code == 400 and (
            provider_code in ("InputTextSensitiveContentDetected.PolicyViolation",
                              "InputImageSensitiveContentDetected.PolicyViolation",
                              "OutputImageSensitiveContentDetected.PolicyViolation")
            or "copyright restrictions" in wording
        ):
            return "绘图模型拦截了可能涉及版权的内容。请改用原创外观再试。"
        if isinstance(detail, str) and detail.strip():
            detail = detail.replace(api_key, "[已隐藏]") if api_key else detail
            detail = " ".join(detail.split())[:240]
            if error.code == 403 and "网络环境" in detail:
                return f"学校 API 返回 HTTP 403，{detail}。请接入学校允许的网络后重试。"
            return f"图像 API 返回 HTTP {error.code}，{detail}"
    except (ValueError, AttributeError, OSError, http.client.HTTPException):
        pass
    return messages.get(error.code, f"图像 API 返回 HTTP {error.code}。")


def drawing_key(settings):
    field = "ark_api_key" if settings["model"] in ARK_MODELS else "openai_api_key" if settings["model"] == OPENAI_MODEL else "api_key"
    return settings.get(field, "")


def drawing_configured(settings):
    if settings["model"] == libtv_drawing.MODEL_ID:
        return libtv_drawing.configured(LIBTV_DIRECTORY)
    return bool(drawing_key(settings))


def drawing_endpoint(settings, *, has_references=True):
    if settings["model"] not in IMAGE_MODELS:
        raise ServiceError("请选择受支持的绘图模型。")
    if settings["model"] in ARK_MODELS:
        if not drawing_key(settings):
            raise ServiceError("请在本机生成服务页面保存火山方舟 API Key。")
        return ARK_API
    if settings["model"] == OPENAI_MODEL:
        if not drawing_key(settings):
            raise ServiceError("请在本机服务设置填写 OpenAI API Key。")
        return OPENAI_API + ("/images/edits" if has_references else "/images/generations")
    if not drawing_key(settings):
        raise ServiceError("请先在本机生成服务页面保存硅基流动 API Key。")
    return validated_api_url(settings["api_url"])


def drawing_payload(model, prompt, references=()):
    payload = {"model": model, "prompt": prompt}
    if model in ARK_MODELS:
        white_background = model in (ARK_FLASH_MODEL, ARK_PRO_MODEL)
        payload.update(size="1536x1280", background="opaque" if white_background else "transparent", output_format="png",
                       response_format="url", watermark=False)
        if white_background:
            # Seedream 5.0 only accepts native transparency with one transparent PNG input. Our
            # layout and attack references have white backgrounds; cut them out locally instead.
            for old, new in (("背景透明", "背景纯白"), ("透明背景", "纯白背景"),
                             ("透明间隔", "纯白间隔"), ("四周透明分隔", "四周纯白分隔"),
                             ("透明像素特效", "像素特效")):
                prompt = prompt.replace(old, new)
            payload["prompt"] = prompt + "\n输出纯白色背景（#FFFFFF），格间留白；不要棋盘格、灰底、地面阴影或渐变底。透明通道由程序在切图时处理。"
        if references:
            payload["image"] = references[0] if len(references) == 1 else list(references)
        return payload
    if model == OPENAI_MODEL:
        payload.update(size=OPENAI_IMAGE_SIZE, background="transparent", output_format="png", quality="high")
        if references:
            payload["images"] = [{"image_url": reference} for reference in references]
        return payload
    size = IMAGE_MODELS[model].get("image_size")
    if size:
        payload["image_size"] = size
    for index, reference in enumerate(references, 1):
        payload["image" if index == 1 else f"image{index}"] = reference
    return payload


def ask_vision_model(settings, messages, trace, label, reference=None, *,
                     reference_label="发给视觉模型的参考图", progress=None):
    if settings["model"] == OPENAI_MODEL:
        url = OPENAI_API + "/chat/completions"
        payload = {"model": OPENAI_VISION_MODEL, "max_completion_tokens": 2700,
                   "response_format": {"type": "json_object"}, "messages": messages}
    else:
        endpoint = urllib.parse.urlparse(settings["api_url"])
        url = urllib.parse.urlunsplit(("https", endpoint.netloc, "/v1/chat/completions", "", ""))
        payload = {"model": settings.get("review_model", DEFAULT_REVIEW_MODEL),
                   "temperature": 0, "max_tokens": 2700, "messages": messages}
        if payload["model"] in (DEFAULT_REVIEW_MODEL, "Pro/moonshotai/Kimi-K2.6"):
            payload.update(enable_thinking=False, response_format={"type": "json_object"})
    prompts = [{"role": item["role"], "text": item["content"] if isinstance(item["content"], str)
                else "\n".join(part["text"] for part in item["content"] if part["type"] == "text")}
               for item in messages]
    options = {key: value for key, value in payload.items() if key not in ("messages", "model")}
    is_anchor = label.endswith("释放点")
    timeout = ANCHOR_TIMEOUT if is_anchor else VISION_TIMEOUT
    max_attempts = 2 if is_anchor else VISION_ATTEMPTS
    for attempt in range(1, max_attempts + 1):
        title = label if attempt == 1 else f"{label} · 接口重试"
        request_options = {**options, "timeout_seconds": timeout, "attempt": attempt}
        try:
            with trace.step(title, model=payload["model"], messages=prompts, options=request_options) as stage:
                if reference is not None:
                    trace.image(stage, reference_label, reference)
                content = (combat_trace.demo_answer(label) if trace.record["mode"] == "demo"
                           else request_vision(url, payload, settings, label, timeout=timeout))
                stage["response"] = content
                return content
        except ServiceError as error:
            if not error.retryable or attempt == max_attempts:
                raise
            if progress is not None:
                progress(f"{label}暂时没有响应，正在自动重试…")
            time.sleep(1.5 * attempt)


def request_vision(url, payload, settings, label, timeout=VISION_TIMEOUT):
    request = urllib.request.Request(url, json.dumps(payload).encode(), {
        "Authorization": "Bearer " + drawing_key(settings), "Content-Type": "application/json"
    }, method="POST")
    try:
        with urllib.request.urlopen(request, timeout=timeout) as response:
            reply = json.loads(read_limited(response, 256 * 1024))
        content = reply["choices"][0]["message"]["content"]
        if not isinstance(content, str):
            raise TypeError("expected model text")
        return content
    except urllib.error.HTTPError as error:
        phase = "视觉检查" if label == "AI 检查角色图集" else "战斗设计或释放点定位"
        retryable = error.code in TRANSIENT_HTTP
        hint = "模型服务暂时无法响应。" if retryable else "请检查模型权限和额度。"
        raise ServiceError(f"{phase}请求失败（HTTP {error.code}），{hint}",
                           retryable=retryable, diagnostics={"http_status": error.code}) from error
    except (OSError, http.client.HTTPException) as error:
        raise transport_failure("调用文字或视觉模型", error) from error
    except (ValueError, TypeError, KeyError, IndexError) as error:
        raise ServiceError("文字或视觉模型的回复无法读取。") from error


def verify_drawing(raw, diagnostics):
    if len(raw) > MAX_IMAGE_BYTES:
        raise ServiceError("API 返回的图片过大，请调整生成设置。", diagnostics=diagnostics)
    try:
        with Image.open(io.BytesIO(raw)) as image:
            image.verify()
    except (OSError, ValueError, SyntaxError, Image.DecompressionBombError) as error:
        raise ServiceError("收到的绘图文件损坏或无法读取。", retryable=True,
                           diagnostics={**diagnostics, "reply_kind": "invalid_image"}) from error
    return raw


def request_drawing(settings, url, payload):
    key = drawing_key(settings)
    request = urllib.request.Request(url, json.dumps(payload).encode(), {
        "Authorization": "Bearer " + key, "Content-Type": "application/json"
    }, method="POST")
    diagnostics = {"phase": "generation"}
    try:
        with urllib.request.urlopen(request, timeout=240) as response:
            diagnostics.update(http_status=response.status, content_type=response.headers.get_content_type())
            request_id = response.headers.get("x-tt-logid") or response.headers.get("x-request-id")
            if request_id and re.fullmatch(r"[A-Za-z0-9_.-]{1,128}", request_id) and key not in request_id:
                diagnostics["request_id"] = request_id
            raw = read_limited(response, MAX_IMAGE_BYTES * 2)
    except urllib.error.HTTPError as error:
        raise ServiceError(provider_http_message(error, key, diagnostics), diagnostics=diagnostics,
                           retryable=error.code in (408, 502, 503, 504)) from error
    except (OSError, http.client.HTTPException) as error:
        failure = transport_failure("调用绘图模型", error)
        failure.diagnostics.update(diagnostics)
        raise failure from error
    except ServiceError as error:
        error.diagnostics.update(diagnostics)
        raise
    diagnostics["response_bytes"] = len(raw)
    if raw.startswith((b"\x89PNG\r\n\x1a\n", b"\xff\xd8\xff")) or raw[:4] == b"RIFF" and raw[8:12] == b"WEBP":
        return verify_drawing(raw, diagnostics)
    try:
        result = json.loads(raw)
    except ValueError as error:
        if not raw.strip():
            kind, message = "empty", "绘图接口返回空白响应。"
        elif raw.lstrip().startswith(b"<"):
            kind, message = "html", "绘图接口返回了网页，详情见测试台。"
        else:
            kind, message = "invalid_json", "绘图接口返回了不完整或无效的 JSON。"
        diagnostics["reply_kind"] = kind
        if isinstance(error, json.JSONDecodeError):
            diagnostics["json_offset"] = error.pos
        raise ServiceError(message, retryable=True, diagnostics=diagnostics) from error
    try:
        result_path = "" if settings["model"] in (OPENAI_MODEL, *ARK_MODELS) else settings["image_result_path"]
        value = image_value(result, result_path)
    except ServiceError as error:
        diagnostics["reply_kind"] = "no_image"
        # Some APIs return an explicit provider error in an HTTP 200 envelope.
        detail = result.get("error") if isinstance(result, dict) else None
        if not detail and isinstance(result, dict) and isinstance(result.get("data"), list):
            detail = next((item["error"] for item in result["data"]
                           if isinstance(item, dict) and item.get("error")), None)
        code = detail.get("code") if isinstance(detail, dict) else None
        if isinstance(code, str) and re.fullmatch(r"[A-Za-z0-9_.-]{1,120}", code) and key not in code:
            diagnostics["provider_code"] = code
        message = (str(error) if result_path else
                   "绘图接口拒绝了请求，详情见测试台。" if detail else "绘图接口返回了数据，但里面没有图片。")
        raise ServiceError(message, retryable=not detail and not result_path, diagnostics=diagnostics) from error
    for attempt in range(2):
        try:
            raw = fetch_image(value)
            if value.startswith("https://"):
                return verify_drawing(raw, {**diagnostics, "phase": "download", "response_bytes": len(raw)})
            return verify_drawing(raw, diagnostics)
        except urllib.error.HTTPError as error:
            failure = ServiceError(f"下载绘图结果失败（HTTP {error.code}）。",
                                   retryable=error.code in (408, 429, 502, 503, 504),
                                   diagnostics={"phase": "download", "http_status": error.code})
        except (OSError, http.client.HTTPException) as error:
            failure = transport_failure("下载模型图片", error)
            failure.diagnostics["phase"] = "download"
        except ServiceError as error:
            failure = error
            if not value.startswith("https://"):
                failure.diagnostics = {**diagnostics, **error.diagnostics}
                raise
        if attempt or not failure.retryable:
            # The provider already created the image. Reuse its URL when retrying a download.
            failure.retryable = False
            raise failure
        time.sleep(.7)


def image_reference(data):
    return "data:image/png;base64," + base64.b64encode(data).decode("ascii")


def original_png_reference(data):
    with Image.open(io.BytesIO(data)) as source:
        if source.format == "PNG" and source.n_frames == 1:
            return data
        output = io.BytesIO()
        source.convert("RGBA").save(output, "PNG")
        return output.getvalue()


def neutral_sheet_reference():
    try:
        return fox_sheet.NEUTRAL_REFERENCE.read_bytes()
    except OSError as error:
        raise ServiceError("找不到生图使用的 30 格参考图。") from error


def draw_libtv(prompt, reference):
    with TemporaryDirectory() as temporary:
        folder = Path(temporary)
        filename = "reference-1.png"
        (folder / filename).write_bytes(reference)
        record = {"id": uuid4().hex, "prompt": prompt,
                  "references": [{"file": filename}]}
        try:
            return libtv_drawing.draw(LIBTV_DIRECTORY, folder, record, maximum_bytes=MAX_IMAGE_BYTES)
        except libtv_drawing.LibTVError as error:
            raise ServiceError(str(error)) from error


def draw_game_sheet(settings, prompt, reference, trace, label, attack=None, *, reference_label=None):
    model = settings["model"]
    libtv = model == libtv_drawing.MODEL_ID
    payload = None if libtv else drawing_payload(model, prompt, [image_reference(reference)])
    options = {} if libtv else {key: value for key, value in payload.items()
                                 if key == "image_size" or (key not in ("model", "prompt") and not key.startswith("image"))}
    if reference_label is None:
        reference_label = "五向角色定稿与特效列参考" if attack else "发送给绘图模型的排版参考图"
    for attempt in range(2):
        step_title = label if not attempt else label + " · 接口重试"
        try:
            with trace.step(step_title, model=model, messages=[{"role": "user", "text": prompt}], options=options) as stage:
                trace.image(stage, reference_label, reference)
                if trace.record["mode"] == "demo":
                    raw = combat_trace.demo_sheet(attack)
                elif libtv:
                    raw = draw_libtv(prompt, reference)
                else:
                    raw = request_drawing(settings, drawing_endpoint(settings), payload)
                trace.image(stage, "绘图返回的原图", raw)
                return raw
        except ServiceError as error:
            if attempt or not error.retryable:
                raise
            time.sleep(.7)


def generate_atlas(description, settings, progress, cache_folder, trace, correction="", *, subject=None, reviewer=None):
    libtv = settings["model"] == libtv_drawing.MODEL_ID
    ark = settings["model"] in ARK_MODELS
    appearance = fox_sheet.appearance_description(description)
    if libtv or ark:
        prompt = fox_sheet.GENERIC_PROMPT.replace(fox_sheet.ROLE_MARKER, appearance)
        reference = neutral_sheet_reference()
        progress(f"{GAME_MODELS[settings['model']]['label']} 正在绘制 30 帧…")
    else:
        try:
            reference = (ROOT / "reference/fox-sprite-sheet.png").read_bytes()
        except OSError as error:
            raise ServiceError("找不到 AIService/reference/fox-sprite-sheet.png。") from error
        prompt = fox_sheet.drawing_prompt(appearance)
        progress("正在按狐狸参考图绘制 30 帧…")
    prompt += "\n\n只画纯透明背景上的角色本体（待机和普通移动），严禁在角色脚下画任何地板、地砖、底座、台座、草块、方格或地面阴影。若提到已有作品或角色，设计明显不同的原创剪影、配色和配件。"
    prompt += "\n" + combat_form.combat_design.subject_contract(subject)
    if correction:
        prompt += f"\n修正上一张图的问题（{correction}）。角色完整居中，各格之间留明显透明间隔。"
    raw = draw_game_sheet(settings, prompt, reference, trace, "绘制角色待机与移动")
    (cache_folder / "source.image").write_bytes(raw)
    try:
        with trace.step("切图并检查角色图集") as stage:
            png = fox_sheet.normalize_sheet(raw, square_canvas=settings["model"] == KOLORS_MODEL, fit_canvas=libtv or ark)
            if len(png) > 128 * 1024:
                raise ArtError("图集超出联机大小限制。")
            with Image.open(io.BytesIO(png)) as sheet:
                image = sheet.convert("RGBA")
            validate_atlas(image)
            trace.image(stage, "游戏角色图集", png)
            stage["preview"] = "movement"
        if not (libtv or ark):
            progress("正在检查 30 格的朝向和动作顺序…")
            review_atlas(appearance, settings, image, cache_folder, trace)
        else:
            with trace.step("角色图集检查方式") as stage:
                stage["result"] = "当前绘图配置使用本地切图和布局校验。"
        if subject and subject.get("standalone"):
            progress("正在核对图集是否保留物体本体…")
            review_atlas(appearance, reviewer or settings, image, cache_folder, trace, subject=subject)
    except ArtError as error:
        raise ServiceError(str(error)) from error
    except (ValueError, KeyError, IndexError, TypeError) as error:
        raise ServiceError("图集或视觉检查结果无法读取。") from error
    if cache_folder:
        (cache_folder / "atlas.png").write_bytes(png)
    return png, original_png_reference(raw)


def review_atlas(description, settings, image, cache_folder, trace, *, subject=None):
    sprites = image.resize((936, 780), Image.Resampling.NEAREST)
    paper = Image.new("RGB", sprites.size, "white")
    paper.paste(sprites, mask=sprites.getchannel("A"))
    review_image = io.BytesIO()
    paper.save(review_image, "PNG")
    prompt = (fox_sheet.subject_review_prompt(subject["name"]) if subject else
              fox_sheet.review_prompt(description) + "\n原话仅用于判断角色外观和普通移动。")
    title = "AI 核对主体与额外人物" if subject else "AI 检查角色图集"
    content = [
        {"type": "text", "text": prompt},
        {"type": "image_url", "image_url": {"url": image_reference(review_image.getvalue())}},
    ]
    reviewed = ask_vision_model(settings, [{"role": "user", "content": content}], trace,
                                title, review_image.getvalue())
    if subject:
        with trace.step("检查主体一致性") as stage:
            report = fox_sheet.validate_subject_review(reviewed, subject["name"])
            stage["result"] = report
        return
    if cache_folder:
        (cache_folder / "review.txt").write_text(reviewed, encoding="utf-8")
    with trace.step("检查视觉报告") as stage:
        fox_sheet.validate_review(reviewed)
        stage["result"] = "五行朝向、两格待机和四格移动均通过。"


def combat_planner_config(settings):
    # The text/vision call has its own credentials even when Ark or LibTV draws.
    if settings.get("api_key"):
        return {**settings, "model": DEFAULT_MODEL, "api_url": validated_api_url(settings["api_url"])}
    if settings.get("openai_api_key"):
        return {**settings, "model": OPENAI_MODEL}
    raise ServiceError("请在生成服务设置填写战斗设计用的硅基流动 API Key。")


def can_resume_design(record):
    if record and combat_form.combat_design.standalone_vehicle(record["description"]):
        prepared = record.get("prepared_input") or {}
        if not (prepared.get("subject") or {}).get("standalone"):
            return False
    if combat_trace.can_resume_design(record):
        return True
    if not record or record.get("status") != "ready" or record.get("mode") == "demo":
        return False
    profile = combat_trace.final_profile(record)
    if not profile.get("melee") or not profile.get("ranged"):
        return False
    try:
        prepared = record.get("prepared_input") or {"description": record["description"]}
        combat_form.combat_design.check_melee_effects(profile["melee"])
        combat_form.check_requested_mechanics(profile, record["description"])
        combat_form.combat_design.check_brief_skills(profile, prepared)
    except ArtError:
        return combat_trace.recorded_tags(record) is not None
    return False


def design_checkpoint(run_id):
    if not isinstance(run_id, str) or not combat_trace.RUN_ID.fullmatch(run_id):
        return None
    folder = ROOT / "generated" / run_id
    record = combat_trace.read(folder)
    if not can_resume_design(record):
        return None

    tags = combat_trace.recorded_tags(record)
    try:
        tags = combat_form.combat_design.validate_tags(
            {"role": tags.get("role"), "style": tags.get("style"), "reason": tags.get("tagReason")},
            combat_form.BALANCE)
        with (folder / "atlas.png").open("rb") as file:
            atlas = read_limited(file, 128 * 1024)
        with Image.open(io.BytesIO(atlas)) as image:
            if image.format != "PNG" or image.size != fox_sheet.SIZE:
                return None
            validate_atlas(image.convert("RGBA"))
        with (folder / "source.image").open("rb") as file:
            reference = original_png_reference(read_limited(file, MAX_IMAGE_BYTES))
    except (OSError, ValueError, ServiceError, Image.DecompressionBombError):
        return None
    saved_plan = None
    steps = record.get("steps", [])
    if steps and steps[-1]["title"] == combat_form.combat_acceptance.REVIEW_STEP:
        saved_plan = next((step["result"] for step in reversed(steps)
                           if step["status"] == "ready" and step["title"] in (
                               "复用已校验的技能方案", "AI 修正实战技能方案 · 校验", "AI 设计攻击动作与技能 · 校验")), None)
    return (run_id, record["description"], tags, atlas, reference, record.get("prepared_input"), saved_plan)


def recent_design_checkpoint(description):
    for record in combat_trace.recent(ROOT / "generated"):
        if record["mode"] != "demo" and record["description"] == description:
            # Reuse the newest matching attempt only if it still needs correction.
            return design_checkpoint(record["id"])
    return None


def allow_automatic_split(history):
    automatic = 0
    for record in combat_trace.recent_records(history):
        if record["mode"] == "demo" or record["status"] != "ready":
            continue
        if combat_form.combat_design.ranged_split_request(record["description"]) == "requested":
            continue
        ranged = combat_trace.final_profile(record).get("ranged", {})
        if not ranged.get("enabled"):
            continue
        if ranged.get("flight") == "split":
            return False
        automatic += 1
        if automatic == 7:
            break
    return True


def generate_combat_form(description, settings, progress, folder, trace, checkpoint=None, room_rules=None):
    planner = {**settings, "model": DEFAULT_MODEL} if trace.record["mode"] == "demo" else combat_planner_config(settings)

    def ask(system, user, label, reference):
        content = user if reference is None else [{"type": "image_url", "image_url": {"url": image_reference(reference)}},
                                                 {"type": "text", "text": user}]
        reference_label = "五个方向的释放帧" if label.endswith("释放点") else "定稿角色五向待机（设计参考）"
        return ask_vision_model(planner, [{"role": "system", "content": system}, {"role": "user", "content": content}],
                                trace, label, reference, reference_label=reference_label, progress=progress)

    def draw(prompt, reference, attack, label, **options):
        return draw_game_sheet(settings, prompt, reference, trace, label, attack, **options)

    def base(player_input, subject):
        correction = ""
        for attempt in range(2):
            try:
                return generate_atlas(player_input, settings, progress, folder, trace, correction,
                                      subject=subject, reviewer=planner)
            except ServiceError as error:
                if attempt or not isinstance(error.__cause__, ArtError):
                    raise
                correction = str(error)

    tags, saved_input, saved_plan = None, None, None
    if checkpoint is not None:
        run_id, _, tags, atlas, reference, saved_input, saved_plan = checkpoint

        def base(_, subject):
            progress("已复用角色定稿和技能方案，继续实战验收…" if saved_plan is not None else "已复用角色定稿，继续设计技能…")
            with trace.step("复用已校验的标签和角色图集") as stage:
                stage["result"] = {"来源记录": run_id, "标签": tags}
                trace.image(stage, "已校验的角色图集", atlas)
                stage["preview"] = "movement"
            (folder / "atlas.png").write_bytes(atlas)
            (folder / "source.image").write_bytes(reference)
            return atlas, reference

    if checkpoint is None:
        return chat_form.generate(
            description, ask, draw, base, progress, trace, ServiceError,
            demo=(trace.record["mode"] == "demo"),
            room_rules=room_rules,
        )

    allow_auto_split = trace.record["mode"] != "demo" and allow_automatic_split(ROOT / "generated")
    return combat_form.generate(description, ask, draw, base, progress, trace, ServiceError, tags=tags,
                                saved_input=saved_input, allow_auto_split=allow_auto_split, saved_plan=saved_plan)


def run_job(job_id, description, settings, mode, checkpoint=None, room_rules=None):
    def progress(stage):
        with LOCK:
            if job_id in JOBS:
                JOBS[job_id]["stage"] = stage

    trace = None
    try:
        folder = ROOT / "generated" / job_id
        trace = combat_trace.Trace(folder, description, mode)
        png = generate_combat_form(description, settings, progress, folder, trace, checkpoint, room_rules=room_rules)
        (folder / "combat-form.png").write_bytes(png)
        result = {"status": "ready", "name": description, "animation_mode": fox_sheet.MODE,
                  "pipeline_version": PIPELINE_VERSION,
                  "png_base64": base64.b64encode(png).decode()}
    except (ServiceError, ArtError) as error:
        result = {"status": "failed", "error": str(error)}
    except Exception as error:
        print("Generation failed:", type(error).__name__, flush=True)
        result = {"status": "failed", "error": "生成服务处理失败，请检查本机服务窗口。"}
    if trace is not None:
        try:
            trace.finish(result["status"], result.get("error"))
        except OSError:
            print("Could not persist the combat trace.", flush=True)
    with LOCK:
        if job_id in JOBS:
            JOBS[job_id].update(result)


def completed_workshop_jobs():
    """Read durable Workshop game results saved under workshop_generated/."""
    if not WORKSHOP_DIR.exists():
        return []
    results = []
    for child in WORKSHOP_DIR.iterdir():
        if not child.is_dir() or not combat_trace.RUN_ID.fullmatch(child.name):
            continue
        record = combat_trace.read(child)
        image = child / "workshop-form.png"
        if not record or record.get("mode") != "workshop_game" or not image.is_file():
            continue
        if record.get("status") != "ready":
            continue
        spec = record.get("workshop_spec") or {}
        results.append({"job_id": child.name, "name": spec.get("name") or record.get("description", "工坊角色")})
    return sorted(results, key=lambda item: item["job_id"])


def completed_game_jobs():
    """Read durable game results, including jobs finished while Unity was closed."""
    folder = ROOT / "generated"
    results = []
    if folder.exists():
        for child in folder.iterdir():
            if not child.is_dir() or not combat_trace.RUN_ID.fullmatch(child.name):
                continue
            record = combat_trace.read(child)
            image = child / "combat-form.png"
            if not record or record.get("mode") != "game" or not image.is_file():
                continue
            # The final PNG is published before trace.finish; never expose partial files.
            if record.get("status") != "ready":
                continue
            results.append({"job_id": child.name, "name": record.get("description", "生成角色")})
    results.extend(completed_workshop_jobs())
    return sorted(results, key=lambda item: item["job_id"])


def durable_workshop_job(job_id):
    if not combat_trace.RUN_ID.fullmatch(job_id):
        return None
    folder = WORKSHOP_DIR / job_id
    record = combat_trace.read(folder)
    image = folder / "workshop-form.png"
    if not record or record.get("mode") not in ("workshop_game", "workshop_room", "workshop_lab", "workshop_demo") or record.get("status") != "ready" or not image.is_file():
        return None
    spec = record.get("workshop_spec") or {}
    return {"status": "ready", "name": spec.get("name") or record.get("description", "工坊角色"),
            "animation_mode": fox_sheet.MODE, "pipeline_version": PIPELINE_VERSION,
            "route": record.get("route"), "route_label": record.get("route_label"),
            "png_base64": base64.b64encode(image.read_bytes()).decode()}


def durable_game_job(job_id):
    if not combat_trace.RUN_ID.fullmatch(job_id):
        return None
    folder = ROOT / "generated" / job_id
    record = combat_trace.read(folder)
    image = folder / "combat-form.png"
    if not record or record.get("mode") not in ("game", "room_workshop") or record.get("status") != "ready" or not image.is_file():
        return durable_workshop_job(job_id)
    return {"status": "ready", "name": record.get("description", "生成角色"),
            "animation_mode": fox_sheet.MODE, "pipeline_version": PIPELINE_VERSION,
            "png_base64": base64.b64encode(image.read_bytes()).decode()}


def workshop_atlas_checkpoint(run_id):
    if not isinstance(run_id, str) or not combat_trace.RUN_ID.fullmatch(run_id):
        return None
    folder = WORKSHOP_DIR / run_id
    if not (folder / "atlas.png").is_file() or not (folder / "source.image").is_file():
        return None
    try:
        with (folder / "atlas.png").open("rb") as file:
            atlas = read_limited(file, 128 * 1024)
        with Image.open(io.BytesIO(atlas)) as image:
            if image.format != "PNG" or image.size != fox_sheet.SIZE:
                return None
            validate_atlas(image.convert("RGBA"))
        with (folder / "source.image").open("rb") as file:
            reference = original_png_reference(read_limited(file, MAX_IMAGE_BYTES))
    except (OSError, ValueError, ServiceError, Image.DecompressionBombError):
        return None
    return (run_id, atlas, reference)


def generate_workshop_form(raw_spec, description, settings, progress, folder, trace, checkpoint=None):
    demo = trace.record["mode"] == "workshop_demo"
    planner = {**settings, "model": DEFAULT_MODEL} if demo else combat_planner_config(settings)

    def ask(system, user, label, reference):
        content = user if reference is None else [{"type": "image_url", "image_url": {"url": image_reference(reference)}},
                                                 {"type": "text", "text": user}]
        reference_label = "五个方向的释放帧" if label.endswith("释放点") else "参考图"
        return ask_vision_model(planner, [{"role": "system", "content": system}, {"role": "user", "content": content}],
                                trace, label, reference, reference_label=reference_label, progress=progress)

    def draw(prompt, reference, attack, label, **options):
        return draw_game_sheet(settings, prompt, reference, trace, label, attack, **options)

    if checkpoint is not None:
        source_run_id, cached_atlas, cached_ref = checkpoint

        def base(_, subject):
            progress("已复用 30 帧角色底图，直接进入工坊动作绘制…")
            with trace.step("复用已校验的 30 帧角色底图") as stage:
                stage["result"] = {"来源记录": source_run_id}
                trace.image(stage, "复用的 30 帧角色底图", cached_atlas)
                stage["preview"] = "movement"
            (folder / "atlas.png").write_bytes(cached_atlas)
            (folder / "source.image").write_bytes(cached_ref)
            return cached_atlas, cached_ref
    else:
        def base(player_input, subject):
            correction = ""
            for attempt in range(2):
                try:
                    return generate_atlas(player_input, settings, progress, folder, trace, correction,
                                          subject=subject, reviewer=planner)
                except ServiceError as error:
                    if attempt or not isinstance(error.__cause__, ArtError):
                        raise
                    correction = str(error)

    return workshop_form.generate(raw_spec, description, ask, draw, base, progress, trace, ServiceError, demo=demo)


def run_workshop_job(job_id, raw_spec, description, settings, mode, checkpoint=None):
    def progress(stage):
        with LOCK:
            if job_id in JOBS:
                JOBS[job_id]["stage"] = stage

    trace = None
    try:
        folder = WORKSHOP_DIR / job_id
        spec = workshop_form.normalize_workshop_spec(raw_spec, description)
        trace = combat_trace.Trace(folder, spec["description"], mode)
        png = generate_workshop_form(raw_spec, description, settings, progress, folder, trace, checkpoint)
        (folder / "workshop-form.png").write_bytes(png)
        result = {"status": "ready", "name": spec["name"], "animation_mode": fox_sheet.MODE,
                  "pipeline_version": PIPELINE_VERSION, "route": spec["route"], "route_label": spec["route_label"],
                  "png_base64": base64.b64encode(png).decode()}
    except (ServiceError, ArtError, workshop_form.WorkshopError) as error:
        result = {"status": "failed", "error": str(error)}
    except Exception as error:
        print("Workshop generation failed:", type(error).__name__, flush=True)
        result = {"status": "failed", "error": "工坊生成服务处理失败，请检查本机服务窗口。"}
    if trace is not None:
        try:
            trace.finish(result["status"], result.get("error"))
        except OSError:
            print("Could not persist the workshop trace.", flush=True)
    with LOCK:
        if job_id in JOBS:
            JOBS[job_id].update(result)


def enqueue_workshop(raw_spec, description, settings, mode, checkpoint=None):
    spec = workshop_form.normalize_workshop_spec(raw_spec, description)
    with LOCK:
        now = time.time()
        if any(job["status"] == "running" for job in JOBS.values()):
            return None, spec
        for key in list(JOBS):
            if now - JOBS[key]["created"] > 3600:
                del JOBS[key]
        while len(JOBS) >= 32:
            del JOBS[min(JOBS, key=lambda key: JOBS[key]["created"])]
        job_id = uuid4().hex
        JOBS[job_id] = {"status": "running", "created": now, "stage": f"已进入{spec['route_label']}…",
                        "route": spec["route"], "route_label": spec["route_label"], "pipeline": "workshop"}
    EXECUTOR.submit(run_workshop_job, job_id, raw_spec, description, settings, mode, checkpoint)
    return job_id, spec


def enqueue_combat(description, settings, mode, checkpoint=None, room_rules=None):
    with LOCK:
        now = time.time()
        if any(job["status"] == "running" for job in JOBS.values()):
            return None
        for key in list(JOBS):
            if now - JOBS[key]["created"] > 3600:
                del JOBS[key]
        while len(JOBS) >= 32:
            del JOBS[min(JOBS, key=lambda key: JOBS[key]["created"])]
        job_id = uuid4().hex
        JOBS[job_id] = {"status": "running", "created": now, "stage": "正在准备逐帧动画…"}
    EXECUTOR.submit(run_job, job_id, description, settings, mode, checkpoint, room_rules)
    return job_id


SETUP_HTML = """<!doctype html><html lang="zh-CN"><meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>狐狸游戏 AI 服务</title><style>
body{font-family:system-ui;background:#eaf0eb;color:#21392e;max-width:600px;margin:60px auto;padding:24px}
label,input,button,select{display:block;width:100%;box-sizing:border-box;margin:12px 0}
input,button,select{font:inherit;padding:12px;border:1px solid #afc5b7;border-radius:6px}
button{background:#245c47;color:white;cursor:pointer}p{line-height:1.7}
</style><h1>狐狸游戏 AI 形态</h1>
<p>只输入角色名时先补全描述，再绘制待机与移动。技能设计和绘图会沿用这份描述。</p>
<form id="settings">
<label>游戏绘图模型<select id="model">
<option value="Qwen/Qwen-Image-Edit-2509">Qwen-Image-Edit-2509</option>
<option value="Kwai-Kolors/Kolors">Kolors</option>
<option value="gpt-image-2.5-sunburst">OpenAI GPT Image</option>
<option value="doubao-seedream-5-0-pro-260628">火山方舟 · Seedream 5.0 Pro</option>
<option value="doubao-seedream-5-0-flash-260915">火山方舟 · Seedream 5.0 Flash（测试省费）</option>
<option value="doubao-seedream-5-5-261028">火山方舟 · Seedream 5.5</option>
<option value="libtv-seedream-5.5">LibTV · Seedream 5.5</option></select></label>
<p id="libtv-status" hidden><span id="libtv-state"></span> <a href="http://127.0.0.1:8766/?provider=libtv">在测试台连接 LibTV</a></p>
<div id="ark-settings" hidden>
<label>火山方舟 API Key<input id="ark_api_key" type="password" autocomplete="off"></label>
<p>请在火山方舟北京区域开通所选的 Seedream 模型。5.0 Pro / Flash 使用纯白底，程序自动切成透明图集。</p>
</div>
<div id="legacy-settings">
<label>图像 API 地址<input id="api_url" required
value="https://api.siliconflow.cn/v1/images/generations"></label>
<label>OpenAI API Key<input id="openai_api_key" type="password" autocomplete="off"
placeholder="可单独配置，留空使用已有设置"></label>
<p><a href="https://platform.openai.com/api-keys" target="_blank" rel="noopener noreferrer">在 OpenAI 平台创建 API Key</a></p>
</div>
<label>战斗设计 · 硅基流动 API Key<input id="api_key" type="password" autocomplete="off"
placeholder="留空使用已有设置，也可使用已配置的 OpenAI"></label>
<button>保存配置</button></form><p id="result"></p>
<p>开房的电脑运行此服务。房间玩家在游戏中直接生成，使用所选平台的额度。</p>
<p><a href="http://127.0.0.1:8766/">去测试台对比模型</a></p>
<p><a href="/workshop">打开工坊角色生成工作台（魔女小屋专用）</a></p>
<p><a href="/combat">打开旧版问女巫战斗形态测试台</a></p>
<script>
const field=(id)=>document.getElementById(id);
const model=field('model');
const isArk=()=>['doubao-seedream-5-5-261028','doubao-seedream-5-0-flash-260915','doubao-seedream-5-0-pro-260628'].includes(model.value);
const showSettings=()=>{
field('libtv-status').hidden=model.value!=='libtv-seedream-5.5';
field('ark-settings').hidden=!isArk();
field('legacy-settings').hidden=isArk();
field('api_url').disabled=isArk();
};
model.addEventListener('change',showSettings);
fetch('/v1/config').then(r=>r.json()).then(data=>{
field('api_url').value=data.api_url;
if([...model.options].some(option=>option.value===data.model))model.value=data.model;
field('libtv-state').textContent=data.libtv_configured?'LibTV 已连接，生图使用该账户积分。':'请先授权 LibTV。';
showSettings();
field('ark_api_key').placeholder=data.ark_configured?'已配置，留空保留':'输入火山方舟 API Key';
field('openai_api_key').placeholder=data.openai_configured?'已配置，留空保留':'在 OpenAI API 平台创建';
}).catch(()=>{field('result').textContent='当前配置读取失败，请检查生成服务。'});
document.getElementById('settings').onsubmit=async(e)=>{
e.preventDefault();const result=document.getElementById('result');
try{const data={model:model.value};
for(const key of isArk()?['ark_api_key','api_key']:['api_url','api_key','openai_api_key']) data[key]=field(key).value;
const r=await fetch('/v1/config',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(data)});
const reply=await r.json();result.textContent=reply.error||'配置已保存，可以回到游戏生成形态。';
if(r.ok){
for(const key of ['openai_api_key','ark_api_key']){
if(data[key])field(key).placeholder='已配置，留空保留';
field(key).value='';
}
field('api_key').value='';
}
}catch(e){result.textContent='保存失败，请确认服务仍在运行。'}};
</script></html>"""


class Handler(BaseHTTPRequestHandler):
    def log_message(self, format, *args):
        # Avoid writing provider replies, headers or secrets to the terminal.
        pass

    def reply(self, status, value):
        data = json.dumps(value, ensure_ascii=False).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(data)))
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        self.wfile.write(data)

    def authorized(self):
        token = configuration()["service_token"]
        supplied = self.headers.get("Authorization", "")
        if token and not secrets.compare_digest(supplied, "Bearer " + token):
            self.reply(401, {"error": "生成服务访问令牌不正确。"})
            return False
        return True

    def local_configuration(self):
        if not ipaddress.ip_address(self.client_address[0]).is_loopback:
            self.reply(403, {"error": "请在运行生成服务的电脑上配置图像 API。"})
            return False
        origin = self.headers.get("Origin")
        if origin and origin != "http://" + self.headers.get("Host", ""):
            self.reply(403, {"error": "配置来源无效。"})
            return False
        return True

    def body(self):
        try:
            if self.headers.get_content_type() != "application/json":
                raise ValueError()
            length = int(self.headers.get("Content-Length", "0"))
            if length <= 0 or length > 32768:
                raise ValueError()
            result = json.loads(self.rfile.read(length).decode("utf-8"))
            if not isinstance(result, dict):
                raise ValueError()
            return result
        except (ValueError, UnicodeError) as error:
            raise ServiceError("请求需要是有效的 JSON，最大 32 KB。") from error

    def combat_origin(self, *, post=False):
        host = self.headers.get("Host")
        if host not in (f"127.0.0.1:{self.server.server_port}", f"localhost:{self.server.server_port}") or (
            post and self.headers.get("Origin") != f"http://{host}"
        ):
            self.reply(403, {"error": "请在本机战斗形态测试台访问。"})
            return False
        return self.local_configuration()

    def combat_file(self, file, media, *, download=False):
        try:
            data = file.read_bytes()
        except OSError:
            self.reply(404, {"error": "文件不存在。"})
            return
        self.send_response(200)
        self.send_header("Content-Type", media)
        self.send_header("Content-Length", str(len(data)))
        self.send_header("Cache-Control", "no-store")
        self.send_header("X-Content-Type-Options", "nosniff")
        self.send_header("Content-Security-Policy",
                         "default-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'")
        if download:
            self.send_header("Content-Disposition", f'attachment; filename="{file.name}"')
        self.end_headers()
        self.wfile.write(data)

    def combat_record(self, record):
        if record and record.get("status") == "running":
            with LOCK:
                active = JOBS.get(record["id"], {}).get("status") == "running"
            if not active:
                record.update(status="failed", error="服务已重启。已记录的步骤仍可查看。")
        return record

    def get_combat(self, path):
        if not self.combat_origin():
            return
        if path in COMBAT_ROUTES:
            name, media = COMBAT_ROUTES[path]
            self.combat_file(COMBAT_WEB / name, media)
            return
        if path == "/api/combat/options":
            settings = configuration()
            try:
                planner = combat_planner_config(settings)
                planner_model = OPENAI_VISION_MODEL if planner["model"] == OPENAI_MODEL else planner["review_model"]
            except ServiceError:
                planner_model = None
            self.reply(200, {"drawing": settings["model"], "planner": planner_model,
                             "configured": bool(planner_model) and drawing_configured(settings),
                             "demo_description": combat_trace.DEMO_DESCRIPTION})
            return
        if path == "/api/combat/runs":
            self.reply(200, {"runs": [self.combat_record(run) for run in combat_trace.recent(ROOT / "generated")]})
            return
        parts = path.split("/")
        if len(parts) in (5, 6) and parts[1:4] == ["api", "combat", "runs"] and combat_trace.RUN_ID.fullmatch(parts[4]):
            folder = ROOT / "generated" / parts[4]
            record = self.combat_record(combat_trace.read(folder))
            if record:
                if len(parts) == 5:
                    record["can_resume_design"] = can_resume_design(record)
                    retired_steps = (combat_trace.MELEE_REVIEW_STEP, combat_trace.MELEE_ART_GATE)
                    steps = record["steps"]
                    visible = [step for step in steps if not step["title"].startswith(retired_steps)]
                    if len(visible) != len(steps):
                        if steps[-1]["title"].startswith(retired_steps) and record.get("status") == "failed":
                            record["error"] = None
                        record["steps"] = [{**step, "index": index} for index, step in enumerate(visible)]
                    self.reply(200, record)
                    return
                name = parts[5]
                if combat_trace.IMAGE_FILE.fullmatch(name):
                    suffix = name.rsplit(".", 1)[-1]
                    self.combat_file(folder / name, "image/jpeg" if suffix == "jpg" else f"image/{suffix}")
                    return
                if name == "combat-form.png" and record["status"] == "ready":
                    self.combat_file(folder / name, "image/png", download=True)
                    return
        self.reply(404, {"error": "测试记录不存在。"})

    def get_workshop(self, path):
        if not self.combat_origin():
            return
        if path in WORKSHOP_ROUTES:
            name, media = WORKSHOP_ROUTES[path]
            self.combat_file(WORKSHOP_WEB / name, media)
            return
        if path == "/api/workshop/options":
            settings = configuration()
            try:
                planner = combat_planner_config(settings)
                planner_model = OPENAI_VISION_MODEL if planner["model"] == OPENAI_MODEL else planner["review_model"]
            except ServiceError:
                planner_model = None
            self.reply(200, {
                "drawing": settings["model"],
                "drawing_label": GAME_MODELS.get(settings["model"], {}).get("label", settings["model"]),
                "planner": planner_model,
                "configured": bool(planner_model) and drawing_configured(settings),
                "presets": workshop_form.PRESETS,
                "catalog": {
                    "actions": workshop_form.ACTION_LABELS,
                    "shapes": workshop_form.SHAPE_LABELS,
                    "flights": workshop_form.FLIGHT_LABELS,
                    "tracking": workshop_form.TRACKING_LABELS,
                    "effects": workshop_form.EFFECT_LABELS,
                    "pacts": workshop_form.PACT_LABELS,
                    "passives": workshop_form.PASSIVE_TRIGGER_LABELS,
                },
            })
            return
        if path == "/api/workshop/runs":
            runs = []
            if WORKSHOP_DIR.exists():
                for rec in combat_trace.recent_records(WORKSHOP_DIR):
                    rec = self.combat_record(rec)
                    spec = rec.get("workshop_spec") or {}
                    runs.append({
                        "id": rec["id"],
                        "name": spec.get("name") or rec["description"],
                        "description": rec["description"],
                        "created": rec["created"],
                        "mode": rec["mode"],
                        "status": rec["status"],
                        "route": rec.get("route") or spec.get("route", "appearance_only"),
                        "route_label": rec.get("route_label") or spec.get("route_label", "工坊生成"),
                    })
                    if len(runs) >= 30:
                        break
            self.reply(200, {"runs": runs})
            return
        parts = path.split("/")
        if len(parts) in (5, 6) and parts[1:4] == ["api", "workshop", "runs"] and combat_trace.RUN_ID.fullmatch(parts[4]):
            folder = WORKSHOP_DIR / parts[4]
            record = self.combat_record(combat_trace.read(folder))
            if record:
                if len(parts) == 5:
                    record["can_reuse_atlas"] = (folder / "atlas.png").is_file() and (folder / "source.image").is_file()
                    self.reply(200, record)
                    return
                name = parts[5]
                if combat_trace.IMAGE_FILE.fullmatch(name):
                    suffix = name.rsplit(".", 1)[-1]
                    self.combat_file(folder / name, "image/jpeg" if suffix == "jpg" else f"image/{suffix}")
                    return
                if name == "workshop-form.png" and record["status"] == "ready":
                    self.combat_file(folder / name, "image/png", download=True)
                    return
        self.reply(404, {"error": "工坊记录不存在。"})

    def do_GET(self):
        path = urllib.parse.urlsplit(self.path).path
        if path in WORKSHOP_ROUTES or path.startswith("/api/workshop/"):
            self.get_workshop(path)
            return
        if path in COMBAT_ROUTES or path.startswith("/api/combat/"):
            self.get_combat(path)
            return
        if self.path == "/v1/config":
            if self.local_configuration():
                settings = configuration()
                self.reply(200, {"api_url": settings["api_url"], "model": settings["model"],
                                 "openai_configured": bool(settings["openai_api_key"]),
                                 "ark_configured": bool(settings["ark_api_key"]),
                                 "libtv_configured": libtv_drawing.configured(LIBTV_DIRECTORY),
                                 "models": list(GAME_MODELS)})
            return
        if self.path == "/":
            if not self.local_configuration():
                return
            content = SETUP_HTML.encode("utf-8")
            self.send_response(200)
            self.send_header("Content-Type", "text/html; charset=utf-8")
            self.send_header("Content-Length", str(len(content)))
            self.send_header("X-Frame-Options", "DENY")
            self.end_headers()
            self.wfile.write(content)
            return
        if not self.authorized():
            return
        if self.path == "/health":
            settings = configuration()
            with LOCK:
                running = any(job["status"] == "running" for job in JOBS.values())
            self.reply(200, {"status": "ok", "configured": drawing_configured(settings) and bool(settings["api_key"] or settings["openai_api_key"]), "model": settings["model"],
                             "pipeline_version": PIPELINE_VERSION, "generation_running": running,
                             "room_workshop": True, "workshop_pipeline": True})
            return
        if self.path == "/v1/forms/completed":
            self.reply(200, {"jobs": completed_game_jobs()})
            return
        if self.path == "/v1/workshop/completed":
            self.reply(200, {"jobs": completed_workshop_jobs()})
            return
        if self.path.startswith("/v1/workshop/jobs/"):
            job_id = self.path.removeprefix("/v1/workshop/jobs/")
            with LOCK:
                job = dict(JOBS[job_id]) if job_id in JOBS else None
            if job is None:
                job = durable_workshop_job(job_id)
            if job is None:
                self.reply(404, {"error": "工坊任务已过期或不存在。"})
            else:
                job.pop("created", None)
                self.reply(200, dict(job, job_id=job_id))
            return
        if self.path.startswith("/v1/jobs/"):
            job_id = self.path.removeprefix("/v1/jobs/")
            with LOCK:
                job = dict(JOBS[job_id]) if job_id in JOBS else None
            if job is None:
                job = durable_game_job(job_id)
            if job is None:
                self.reply(404, {"error": "任务已过期或不存在。"})
            else:
                job.pop("created", None)
                self.reply(200, dict(job, job_id=job_id))
            return
        self.reply(404, {"error": "接口不存在。"})

    def do_POST(self):
        try:
            if self.path == "/v1/config":
                if not self.local_configuration():
                    return
                body = self.body()
                current = configuration()
                selected = body.get("model", current["model"])
                if not isinstance(selected, str) or selected not in GAME_MODELS:
                    raise ServiceError("请选择受支持的绘图模型。")
                changed = {"model": selected}
                if selected in ARK_MODELS:
                    key_fields = ("ark_api_key", "api_key")
                else:
                    new_url = validated_api_url(body.get("api_url", current["api_url"]))
                    try:
                        old_host = urllib.parse.urlsplit(current["api_url"]).netloc
                    except ValueError:
                        old_host = ""
                    new_host = urllib.parse.urlsplit(new_url).netloc
                    if new_host != old_host and not str(body.get("api_key", "")).strip():
                        raise ServiceError("切换 API 平台时，请填写该平台的 API Key。")
                    changed["api_url"] = new_url
                    key_fields = ("api_key", "openai_api_key")
                for name in key_fields:
                    value = body.get(name)
                    if isinstance(value, str) and value.strip():
                        changed[name] = value.strip()
                current.update(changed)
                if current["model"] == libtv_drawing.MODEL_ID:
                    if not drawing_configured(current):
                        raise ServiceError("请先在测试台连接 LibTV 账号。")
                else:
                    drawing_endpoint(current)
                with LOCK:
                    data = stored_configuration()
                    data.update(changed)
                    temporary = ROOT / "config.tmp"
                    temporary.write_text(json.dumps(data, indent=2), encoding="utf-8")
                    temporary.replace(ROOT / "config.json")
                self.reply(200, {"status": "saved"})
                return
            workshop_web = self.path == "/api/workshop/runs"
            workshop_game = self.path == "/v1/workshop/forms"
            if workshop_web or workshop_game:
                if workshop_web:
                    if not self.combat_origin(post=True):
                        return
                elif not self.authorized():
                    return
                body = self.body()
                if workshop_web:
                    mode = body.get("mode", "workshop_lab")
                    if mode not in ("workshop_lab", "workshop_demo"):
                        raise ServiceError("工坊工作台仅支持离线演示或真实模型生成。")
                else:
                    mode = "workshop_room" if body.get("room_workshop") is True else "workshop_game"
                raw_spec = body.get("workshop") if isinstance(body.get("workshop"), dict) else {}
                description = body.get("description") if isinstance(body.get("description"), str) else ""
                if not raw_spec and not description.strip():
                    raise ServiceError("请提供工坊角色蓝图或角色外观描述。")
                checkpoint = None
                if workshop_web and mode == "workshop_lab" and body.get("resume_atlas"):
                    checkpoint = workshop_atlas_checkpoint(body["resume_atlas"])
                    if checkpoint is None:
                        raise ServiceError("这条工坊记录没有可复用的 30 帧角色底图。")
                settings = configuration()
                if mode == "workshop_demo":
                    settings["model"] = ARK_MODEL
                else:
                    combat_planner_config(settings)
                    libtv = settings["model"] == libtv_drawing.MODEL_ID
                    if not drawing_configured(settings):
                        message = "请先在测试台连接 LibTV 账号。" if libtv else "请打开本机服务设置配置图像 API Key。"
                        self.reply(503, {"error": message})
                        return
                    if not libtv:
                        drawing_endpoint(settings)
                job_id, spec = enqueue_workshop(raw_spec, description, settings, mode, checkpoint)
                if job_id is None:
                    self.reply(429, {"error": "当前已有角色正在生成中，请稍候或在记录中查看进度。"})
                    return
                self.reply(202, {"job_id": job_id, "status": "running", "route": spec["route"],
                                 "route_label": spec["route_label"]})
                return
            workbench = self.path == "/api/combat/runs"
            if workbench:
                if not self.combat_origin(post=True):
                    return
            elif not self.authorized():
                return
            if not workbench and self.path != "/v1/forms":
                self.reply(404, {"error": "接口不存在。"})
                return
            body = self.body()
            mode = body.get("mode", "lab") if workbench else "game"
            if not workbench and body.get("room_workshop") is True:
                mode = "room_workshop"
            if workbench and mode not in ("lab", "demo"):
                raise ServiceError("请选择离线演示或真实生成。")
            description = combat_trace.DEMO_DESCRIPTION if mode == "demo" else body.get("description")
            checkpoint = None
            if workbench and mode == "lab" and "resume_design" in body:
                checkpoint = design_checkpoint(body["resume_design"])
                if checkpoint is None:
                    raise ServiceError("这条记录没有可复用的角色图集。")
                description = checkpoint[1]
            if not isinstance(description, str) or not 1 <= len(description.strip()) <= 1000:
                raise ServiceError("形态描述需要是 1 至 1000 字。")
            settings = configuration()
            if mode == "demo":
                settings["model"] = ARK_MODEL
            else:
                combat_planner_config(settings)
                libtv = settings["model"] == libtv_drawing.MODEL_ID
                if not drawing_configured(settings):
                    message = "请先在测试台连接 LibTV 账号。" if libtv else "请打开本机服务设置配置图像 API Key。"
                    self.reply(503, {"error": message})
                    return
                if not libtv:
                    drawing_endpoint(settings)
            room_rules = {
                "skill_point_limit": body.get("skill_point_limit", 200),
                "free_mode": bool(body.get("free_mode", False)),
                "balance_tuning": body.get("balance_tuning", ""),
            }
            job_id = enqueue_combat(description.strip(), settings, mode, checkpoint, room_rules=room_rules)
            if job_id is None:
                self.reply(429, {"error": "已有一个形态正在生成。可在测试记录中查看进度。"})
                return
            self.reply(202, {"job_id": job_id, "status": "running"})
        except ServiceError as error:
            self.reply(400, {"error": str(error)})


class GenerationHTTPServer(ThreadingHTTPServer):
    allow_reuse_address = os.name != "nt"

    def server_bind(self):
        if os.name == "nt":
            # Windows SO_REUSEADDR lets two servers bind the same address and port.
            self.socket.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
        super().server_bind()


def main():
    bind = os.getenv("AI_SERVICE_BIND", "127.0.0.1")
    port = int(os.getenv("AI_SERVICE_PORT", "8768"))
    if bind not in ("127.0.0.1", "::1", "localhost") and not configuration()["service_token"]:
        raise SystemExit("远程生成服务需要设置 AI_SERVICE_TOKEN。")
    try:
        server = GenerationHTTPServer((bind, port), Handler)
    except OSError as error:
        if error.errno == errno.EADDRINUSE or getattr(error, "winerror", None) in (10013, 10048):
            raise SystemExit(f"无法监听端口 {port}。请关闭已经使用该端口的 AI 服务，再重新启动。") from None
        raise
    with server:
        print(f"AI Forms service v{PIPELINE_VERSION} started. Open http://127.0.0.1:{port}", flush=True)
        print("Keep this window open while generating forms. Ctrl+C stops the service.", flush=True)
        try:
            server.serve_forever()
        except KeyboardInterrupt:
            pass
        finally:
            EXECUTOR.shutdown(wait=False, cancel_futures=True)


if __name__ == "__main__":
    main()
