"""Local image-generation bridge for Iso Fox Online."""
import base64
import api_adapters
from collections import deque
from concurrent.futures import ThreadPoolExecutor
import errno
import hashlib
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
import urllib.error as url_error
import urllib.parse as url_parse
import urllib.request as url_request
from types import SimpleNamespace
from uuid import NAMESPACE_URL, uuid4, uuid5

from PIL import Image
from drawn_animation import ArtError
import fox_sheet
import chat_form
import challenge_form
import combat_form
import combat_trace
import gen_scheduler
import gen_workers
import gen_coordinator
import libtv_drawing
import raid_ai
import td_card_form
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
GAME_MODELS = {**IMAGE_MODELS, libtv_drawing.MODEL_ID: libtv_drawing.OPTIONS,
               "custom": {"label": "自定义绘图模型", "min_references": 0, "max_references": 3}}
ROLE_NAMES = ("drawing", "planner", "coordinator")
KEY_ENV = {"api_key": "AI_PROVIDER_API_KEY", "openai_api_key": "FOX_OPENAI_API_KEY", "ark_api_key": "ARK_API_KEY",
           **{role + "_api_key": role.upper() + "_API_KEY" for role in ROLE_NAMES}}
LIBTV_DIRECTORY = Path(os.environ.get("SPRITE_LAB_HISTORY", ROOT / "lab_runs")) / ".libtv"
MAX_IMAGE_BYTES = 24 * 1024 * 1024
PIPELINE_VERSION = 25
VISION_TIMEOUT = 120
ANCHOR_TIMEOUT = 45
VISION_ATTEMPTS = 3
TRANSIENT_HTTP = (408, 429, 500, 502, 503, 504, 520, 521, 522, 523, 524)
JOBS = {}
LOCK = threading.Lock()
TD_RECEIPT_LOCK = threading.Lock()
MAX_QUEUED_JOBS = 32  # Running plus waiting, shared by all pipelines.

class ServiceError(Exception):
    def __init__(self, message, *, retryable=False, diagnostics=None):
        super().__init__(message)
        self.retryable = retryable
        self.diagnostics = diagnostics or {}


def transport_failure(action, error):
    reason = error.reason if isinstance(error, url_error.URLError) else error
    if isinstance(reason, http.client.RemoteDisconnected):
        message = f"{action}时连接被对端关闭，未收到 HTTP 响应。"
    elif isinstance(reason, TimeoutError):
        message = f"{action}超时。"
    elif isinstance(reason, http.client.IncompleteRead):
        message = f"{action}时连接中断，响应未接收完整。"
    else:
        message = f"{action}时连接失败。"
    return ServiceError(message, retryable=isinstance(reason, (
        TimeoutError, ConnectionError, http.client.RemoteDisconnected, http.client.IncompleteRead))
        or isinstance(reason, socket.gaierror) and reason.errno == socket.EAI_AGAIN,
        diagnostics={"exception": type(reason if isinstance(reason, Exception) else error).__name__})


def clean_api_url(value):
    return api_adapters.clean_url(value)


def validated_api_url(value):
    try:
        return api_adapters.validate_endpoint_url(value, label="图像 API 地址")
    except api_adapters.AdapterError as error:
        raise ServiceError(str(error)) from error


def stored_configuration():
    path = ROOT / "config.json"
    data = json.loads(path.read_text(encoding="utf-8-sig")) if path.exists() else {}
    return data if isinstance(data, dict) else {}


EXECUTOR = ThreadPoolExecutor(max_workers=gen_scheduler.normalize_concurrency(
    stored_configuration().get("max_concurrent_jobs")))


def configuration(data=None):
    if data is None:
        data = stored_configuration()
    data = {key: value for key, value in data.items() if value is not None}
    url = clean_api_url(data.get("api_url")) or DEFAULT_URL
    model = data.get("model", DEFAULT_MODEL)
    # Map earlier SiliconFlow presets to the image-conditioned model.
    if url in DRAWING_URLS and model in (
        "OpenMOSS-Team/MOSS-Image", "Qwen/Qwen-Image", "Qwen/Qwen-Image-Edit"
    ):
        model = DEFAULT_MODEL
    settings = {
        "api_url": url,
        "model": model,
        **{field: (os.getenv(env) or data.get(field, "")).strip() for field, env in KEY_ENV.items()},
        **{role + "_api_url": data.get(role + "_api_url", "") for role in ROLE_NAMES},
        **{role + "_protocol": data.get(role + "_protocol", "auto") for role in ROLE_NAMES},
        "drawing_model": data.get("drawing_model", ""),
        "service_token": os.getenv("AI_SERVICE_TOKEN", data.get("service_token", "")),
        "image_result_path": data.get("image_result_path", ""),
        "review_model": data.get("review_model", ""),
        "max_concurrent_jobs": gen_scheduler.normalize_concurrency(data.get("max_concurrent_jobs")),
        "td_fast_single_sheet": data.get("td_fast_single_sheet") is True,
        "coordinator_model": data.get("coordinator_model", ""),
        "fast_local_anchors": bool(data.get("fast_local_anchors", False)),
    }
    settings["review_model"] = resolved_roles(settings)["planner"]["model"]
    return settings


def resolved_roles(settings):
    return api_adapters.resolve_role_configs(settings, default_drawing_url=DEFAULT_URL, default_review_model=DEFAULT_REVIEW_MODEL,
                                           ark_models=ARK_MODELS, ark_api=ARK_API, openai_model=OPENAI_MODEL,
                                           openai_api=OPENAI_API, openai_vision_model=OPENAI_VISION_MODEL,
                                           libtv_model=libtv_drawing.MODEL_ID)


def model_options(settings):
    roles = resolved_roles(settings)
    return {**{name: role["model"] for name, role in roles.items()},
            "configured": drawing_configured(settings) and bool(roles["planner"]["api_key"])}


def _demo_settings(settings):
    return {**settings, "model": ARK_MODEL, "drawing_protocol": "auto", "drawing_model": "", "drawing_api_url": ""}


PUBLIC_CONFIG_FIELDS = ("model", "api_url", "drawing_model", "image_result_path", "review_model", "coordinator_model",
                        "max_concurrent_jobs", "fast_local_anchors",
                        *(role + suffix for role in ROLE_NAMES for suffix in ("_protocol", "_api_url")))


def public_configuration(settings):
    roles = resolved_roles(settings)
    return {**{field: settings[field] for field in PUBLIC_CONFIG_FIELDS},
            **{role + "_key_configured": bool(roles[role]["api_key"]) for role in ROLE_NAMES},
            **{role + "_key_independent": bool(settings[role + "_api_key"]) for role in ROLE_NAMES},
            **{role + "_key_readonly": bool(os.getenv(KEY_ENV[role + "_api_key"])) for role in ROLE_NAMES},
            "openai_configured": bool(settings["openai_api_key"]), "ark_configured": bool(settings["ark_api_key"]),
            "libtv_configured": libtv_drawing.configured(LIBTV_DIRECTORY), "models": list(GAME_MODELS),
            "chat_protocols": api_adapters.CHAT_PROTOCOLS, "drawing_protocols": api_adapters.DRAWING_PROTOCOLS}


def save_configuration(body):
    changes = {}
    for name in (*PUBLIC_CONFIG_FIELDS, *KEY_ENV):
        if name not in body:
            continue
        value = body[name]
        if name == "max_concurrent_jobs":
            changes[name] = gen_scheduler.normalize_concurrency(value)
            continue
        if name == "fast_local_anchors":
            if type(value) is not bool:
                raise ServiceError("极速本地释放点开关需要布尔值。")
            changes[name] = value
            continue
        if not isinstance(value, str):
            raise ServiceError("配置字段需要填写文本。")
        value = value.strip()
        if name in KEY_ENV and (not value or os.getenv(KEY_ENV[name])):
            continue
        if name.endswith("_protocol"):
            value = value or "auto"
            protocols = api_adapters.DRAWING_PROTOCOLS if name == "drawing_protocol" else api_adapters.CHAT_PROTOCOLS
            if value not in protocols:
                raise ServiceError("请选择受支持的 API 协议。")
        if name.endswith("_url") and value:
            try:
                value = api_adapters.validate_endpoint_url(value)
            except api_adapters.AdapterError as error:
                raise ServiceError(str(error)) from error
        changes[name] = value

    for role in ROLE_NAMES:
        key = role + "_api_key"
        clear = body.get("clear_" + key, False)
        if type(clear) is not bool:
            raise ServiceError("清除独立 Key 开关需要布尔值。")
        if clear:
            if os.getenv(KEY_ENV[key]):
                raise ServiceError("请先移除环境变量中的独立 Key。")
            if changes.get(key):
                raise ServiceError("请在填写新 Key 和清除独立 Key 中选择一项。")
            changes[key] = ""

    with LOCK:
        stored = stored_configuration()
        current = configuration(stored)
        updated = configuration({**stored, **changes})
        if updated["model"] not in GAME_MODELS:
            raise ServiceError("请选择受支持的绘图模型。")
        if updated["model"] == "custom" and not updated["drawing_model"]:
            raise ServiceError("请填写自定义绘图模型名。")
        if (current["api_key"] and api_adapters.url_origin(current["api_url"]) != api_adapters.url_origin(updated["api_url"])
                and "api_key" not in changes):
            raise ServiceError("切换原有 API 平台时，请填写该平台的 API Key。")
        previous_roles, next_roles = resolved_roles(current), resolved_roles(updated)
        for role, label in (("drawing", "绘图"), ("planner", "设计"), ("coordinator", "协调")):
            key = role + "_api_key"
            if current[key] and key not in changes and (
                    api_adapters.url_origin(previous_roles[role]["api_url"]) != api_adapters.url_origin(next_roles[role]["api_url"])):
                if os.getenv(KEY_ENV[key]):
                    raise ServiceError(f"{label}模型将切换到其他源，请先移除环境变量中的独立 Key。")
                raise ServiceError(f"{label}模型将切换到其他源，请填写新平台的 Key 或勾选清除独立 Key。")
        temporary = ROOT / "config.tmp"
        temporary.write_text(json.dumps({**stored, **changes}, ensure_ascii=False, indent=2), encoding="utf-8")
        temporary.replace(ROOT / "config.json")
        restart = updated["max_concurrent_jobs"] != current["max_concurrent_jobs"]
    return {"status": "saved", "restart_required": restart}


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


class SafeImageRedirect(url_request.HTTPRedirectHandler):
    def __init__(self, allowed_local_hosts=()):
        self.allowed_local_hosts = allowed_local_hosts

    def redirect_request(self, request, fp, code, msg, headers, newurl):
        validate_image_url(newurl, allowed_local_hosts=self.allowed_local_hosts)
        return super().redirect_request(request, fp, code, msg, headers, newurl)


def validate_image_url(url, *, allowed_local_hosts=()):
    try:
        return api_adapters.validate_download_url(url, allowed_local_hosts=allowed_local_hosts)
    except api_adapters.AdapterError as error:
        raise ServiceError(str(error)) from error


class _ImageHTTPSHandler(url_request.HTTPSHandler):
    """Connect to the checked IP while TLS still authenticates the original hostname."""
    def __init__(self, allowed_local_hosts):
        super().__init__()
        self.allowed_local_hosts = {h.lower() for h in allowed_local_hosts if h}

    def https_open(self, request):
        if (api_adapters.url_origin(request.full_url) in self.allowed_local_hosts or
                api_adapters.url_hostname(request.full_url) in self.allowed_local_hosts):
            return super().https_open(request)

        def connect_public(address, timeout, source_address):
            host_is_literal = api_adapters.is_ip_literal(address[0])
            addresses = socket.getaddrinfo(*address, type=socket.SOCK_STREAM)
            if not addresses or any(
                not (api_adapters.is_public_ip(entry[4][0])
                     or (not host_is_literal and api_adapters.is_tun_fake_ip(entry[4][0])))
                for entry in addresses
            ):
                raise ServiceError("图片下载地址必须解析到公网。",
                                   diagnostics={"resolved": [entry[4][0] for entry in addresses[:4]]})
            last_error = None
            for entry in addresses:
                ip, port = entry[4][:2]
                try:
                    return socket.create_connection((ip, port), timeout, source_address)
                except OSError as error:
                    last_error = error
            raise last_error

        def connection(host, **kwargs):
            conn = http.client.HTTPSConnection(host, **kwargs)
            conn._create_connection = connect_public
            return conn

        return self.do_open(connection, request, context=self._context)


def _image_url(value):
    return value[:8].lower().startswith(("https://", "http://"))


HTTP_USER_AGENT = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36"


def _uses_https_proxy(url):
    host = api_adapters.url_hostname(url)
    if not host or url_request.proxy_bypass(host):
        return False
    proxies = url_request.getproxies()
    return bool(proxies.get("https") or proxies.get("all"))


def fetch_image(value, *, allowed_local_hosts=()):
    if _image_url(value):
        validate_image_url(value, allowed_local_hosts=allowed_local_hosts)
        normalized_allowed = {h.lower() for h in allowed_local_hosts if h}
        is_allowed_local = (
            api_adapters.url_origin(value) in normalized_allowed
            or api_adapters.url_hostname(value) in normalized_allowed
        )
        if not is_allowed_local and value[:8].lower().startswith("https://") and _uses_https_proxy(value):
            opener = url_request.build_opener(SafeImageRedirect(allowed_local_hosts))
        else:
            opener = url_request.build_opener(url_request.ProxyHandler({}), SafeImageRedirect(allowed_local_hosts),
                                              _ImageHTTPSHandler(allowed_local_hosts))
        req = url_request.Request(value, headers={"User-Agent": HTTP_USER_AGENT})
        with opener.open(req, timeout=90) as response:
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
    return resolved_roles(settings)["drawing"]["api_key"]


def drawing_configured(settings):
    drawing = resolved_roles(settings)["drawing"]
    if drawing["protocol"] == "libtv":
        return libtv_drawing.configured(LIBTV_DIRECTORY)
    return bool(drawing["api_key"] and drawing["model"])


def drawing_endpoint(settings, *, has_references=True):
    if settings["model"] not in GAME_MODELS:
        raise ServiceError("请选择受支持的绘图模型。")
    drawing = resolved_roles(settings)["drawing"]
    if not drawing["model"]:
        raise ServiceError("请填写自定义绘图模型名。")
    if not drawing["api_key"]:
        raise ServiceError("请先在本机生成服务设置中填写绘图 API Key。")
    return api_adapters.resolve_drawing_url(validated_api_url(drawing["api_url"]), drawing["protocol"],
                                            drawing["model"], has_references=has_references)


def drawing_payload(model, prompt, references=(), *, protocol=None, api_url=None):
    payload = {"model": model, "prompt": prompt}
    if protocol is None:
        if model in ARK_MODELS:
            protocol = "ark"
        elif model in (DEFAULT_MODEL, KOLORS_MODEL):
            protocol = "siliconflow"
        else:
            protocol = "openai"
    if protocol == "ark":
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
    if protocol != "siliconflow":
        official_openai = api_adapters.url_hostname(api_url) == "api.openai.com" if api_url else model == OPENAI_MODEL
        if protocol == "openai" and official_openai:
            payload.update(size=OPENAI_IMAGE_SIZE, background="transparent", output_format="png", quality="high")
        if references:
            payload["images"] = [{"image_url": reference} for reference in references]
        return payload
    size = IMAGE_MODELS.get(model, {}).get("image_size")
    if size:
        payload["image_size"] = size
    for index, reference in enumerate(references, 1):
        payload["image" if index == 1 else f"image{index}"] = reference
    return payload


def _retry_wait(delay, cancel_event):
    if cancel_event is None:
        time.sleep(delay)
    elif cancel_event.wait(delay):
        raise gen_scheduler.JobCancelledError("生成任务已取消。")


def ask_vision_model(settings, messages, trace, label, reference=None, *,
                     reference_label="发给视觉模型的参考图", progress=None, worker=None,
                     max_tokens=None, model_override=None, cancel_event=None):
    override = model_override.strip() if isinstance(model_override, str) else ""
    tokens = max_tokens if type(max_tokens) is int and max_tokens > 0 else 2700
    role = resolved_roles(settings)["coordinator" if worker == "coordinator" else "planner"]
    model = override or role["model"]
    try:
        base_url = api_adapters.validate_endpoint_url(role["api_url"], label="模型 API 地址")
        url, headers, payload = api_adapters.build_chat_request(
            protocol=role["protocol"], base_url=base_url, api_key=role["api_key"], model=model,
            messages=messages, max_tokens=tokens)
    except api_adapters.AdapterError as error:
        raise ServiceError(str(error)) from error
    prompts = [{"role": item["role"], "text": item["content"] if isinstance(item["content"], str)
                else "\n".join(part["text"] for part in item["content"] if part["type"] == "text")}
               for item in messages]
    options = {key: value for key, value in payload.items()
               if key not in ("messages", "model", "contents", "system", "systemInstruction")}
    is_anchor = label.endswith("释放点")
    timeout = ANCHOR_TIMEOUT if is_anchor else VISION_TIMEOUT
    max_attempts = 2 if is_anchor else VISION_ATTEMPTS
    for attempt in range(1, max_attempts + 1):
        gen_workers.check_cancelled(cancel_event)
        title = label if attempt == 1 else f"{label} · 接口重试"
        request_options = {**options, "timeout_seconds": timeout, "attempt": attempt}
        try:
            with trace.step(title, model=model, messages=prompts, options=request_options, worker=worker) as stage:
                if reference is not None:
                    trace.image(stage, reference_label, reference)
                if trace.record["mode"] == "demo":
                    content = combat_trace.demo_answer(label)
                else:
                    with gen_scheduler.GOVERNOR.acquire("llm", cancel_event=cancel_event):
                        transport = {} if role["protocol"] == "openai" else {"headers": headers, "protocol": role["protocol"]}
                        content = request_vision(url, payload, role, label, timeout=timeout, **transport)
                gen_workers.check_cancelled(cancel_event)
                stage["response"] = content
                return content
        except ServiceError as error:
            if not error.retryable or attempt == max_attempts:
                raise
            if progress is not None:
                progress(f"{label}暂时没有响应，自动重试 {attempt}/{max_attempts - 1}…")
            _retry_wait(1.5 * attempt, cancel_event)


class _NoProviderRedirect(url_request.HTTPRedirectHandler):
    def http_error_302(self, req, fp, code, msg, headers):
        fp.close()
        raise ServiceError("上游 API 返回了不受支持的重定向。")

    http_error_301 = http_error_303 = http_error_307 = http_error_308 = http_error_302


# Keep the existing server.urllib.request.urlopen transport hook local to this
# service. Installing an opener globally would change unrelated clients.
urllib = SimpleNamespace(request=SimpleNamespace(urlopen=url_request.build_opener(_NoProviderRedirect()).open))


def _vision_http_detail(error, api_key, diagnostics):
    try:
        raw = error.read(16384).decode("utf-8", "replace")
    except (OSError, http.client.HTTPException, AttributeError):
        return ""
    if not raw or not raw.strip():
        return ""
    try:
        body = json.loads(raw)
        detail = body.get("error", body) if isinstance(body, dict) else (
            body[0].get("error", body[0]) if isinstance(body, list) and body and isinstance(body[0], dict) else None
        )
        code = detail.get("code", "") if isinstance(detail, dict) else ""
        if isinstance(code, str) and code and len(code) <= 120:
            diagnostics["provider_code"] = code.replace(api_key, "[已隐藏]") if api_key else code
        msg = detail.get("message", detail.get("msg")) if isinstance(detail, dict) else (detail if isinstance(detail, str) else "")
        if isinstance(msg, str) and msg.strip():
            text = msg.replace(api_key, "[已隐藏]") if api_key else msg
            return " ".join(text.split())[:220]
    except ValueError:
        snippet = raw.replace(api_key, "[已隐藏]") if api_key else raw
        snippet = " ".join(snippet.split())[:160]
        if "1010" in snippet or "cloudflare" in snippet.lower():
            return "上游网关拦截了请求（Cloudflare/WAF 403）。"
        if snippet and not snippet.lstrip().startswith("<"):
            return snippet
    return ""


def request_vision(url, payload, settings, label, timeout=VISION_TIMEOUT, *, headers=None, protocol="openai"):
    if headers is None:
        headers = {"Authorization": "Bearer " + settings.get("api_key", ""), "Content-Type": "application/json"}
    api_key = settings.get("api_key", "")
    request = _provider_request(url, payload, headers, configured_url=settings.get("api_url"))
    try:
        with urllib.request.urlopen(request, timeout=timeout) as response:
            reply = json.loads(read_limited(response, 256 * 1024))
        if isinstance(reply, dict) and reply.get("error"):
            raise provider_envelope_error(reply["error"], api_key)
        return api_adapters.parse_chat_response(protocol, reply)
    except url_error.HTTPError as error:
        phase = "视觉检查" if label == "AI 检查角色图集" else "战斗设计或释放点定位"
        diagnostics = {"http_status": error.code}
        detail = _vision_http_detail(error, api_key, diagnostics)
        retryable = transient_provider_error(error.code, diagnostics, detail)
        hint = detail or ("模型服务暂时无法响应。" if retryable else "请检查模型权限和额度。")
        raise ServiceError(f"{phase}请求失败（HTTP {error.code}），{hint}",
                           retryable=retryable, diagnostics=diagnostics) from error
    except (OSError, http.client.HTTPException) as error:
        raise transport_failure("调用文字或视觉模型", error) from error
    except (ValueError, TypeError, KeyError, IndexError, AttributeError) as error:
        raise ServiceError("文字或视觉模型的回复无法读取。") from error


def _provider_request(url, payload, headers, *, configured_url):
    try:
        url = api_adapters.validate_endpoint_url(url)
    except api_adapters.AdapterError as error:
        raise ServiceError(str(error)) from error
    if configured_url and api_adapters.url_origin(url) != api_adapters.url_origin(configured_url):
        raise ServiceError("上游请求与配置的 API 地址不同源。")
    request = url_request.Request(url, json.dumps(payload).encode(), method="POST")
    request.add_header("User-Agent", HTTP_USER_AGENT)
    request.add_header("Accept", "application/json")
    for name, value in headers.items():
        if name.lower() in ("authorization", "x-api-key", "x-goog-api-key"):
            # urllib must never copy provider credentials onto a redirected request.
            if any(ord(c) < 32 or ord(c) >= 127 for c in value):
                raise ServiceError("API Key 格式无效，请检查后重新填写。")
            request.add_unredirected_header(name, value)
        else:
            request.add_header(name, value)
    return request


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


class _RetryImageDownload(Exception):
    """Continue a generated image's download without submitting another drawing."""
    def __init__(self, value, diagnostics, allowed_local_hosts=()):
        self.value = value
        self.diagnostics = diagnostics
        self.allowed_local_hosts = allowed_local_hosts


def transient_provider_error(status, diagnostics, message):
    detail = (str(diagnostics.get("provider_code", "")) + " " + message).lower().replace("_", " ")
    return status in TRANSIENT_HTTP and not any(term in detail for term in
        ("insufficient quota", "insufficient balance", "insufficient funds", "insufficient credit",
         "billing hard limit", "unauthorized", "permission denied", "invalid api key", "余额不足", "欠费"))


def provider_envelope_error(detail, api_key):
    """Some gateways return provider errors inside a successful HTTP response."""
    info = detail if isinstance(detail, dict) else {}
    code = str(info.get("code", info.get("type", "")))
    message = str(info.get("message") or code or (detail if isinstance(detail, str) else "请检查上游服务配置。"))
    if api_key:
        message = message.replace(api_key, "[已隐藏]")
    status = str(info.get("status", code))
    temporary = status.isascii() and status.isdigit() and len(status) == 3 and int(status) in TRANSIENT_HTTP
    if code.lower() in ("rate_limit_exceeded", "server_error", "service_unavailable", "overloaded_error"):
        temporary = True
    return ServiceError("上游服务返回错误：" + " ".join(message.split())[:220],
                        retryable=temporary and transient_provider_error(503, {"provider_code": code}, message))


def request_drawing(settings, url, payload, *, defer_download_retry=False):
    url = validated_api_url(url)
    routing = settings
    if not any(settings.get(name) for name in ("api_url", "drawing_api_url", "model", "drawing_protocol")):
        # Compact direct callers supply their only endpoint as an argument.
        routing = {**settings, "drawing_api_url": url}
    drawing = resolved_roles(routing)["drawing"]
    key = drawing["api_key"]
    if drawing["protocol"] == "gemini":
        references = [item["image_url"] for item in payload.get("images", [])]
        for name in ("image", "image2", "image3"):
            if name in payload:
                ref = payload[name]
                references.extend(ref if isinstance(ref, list) else [ref])
        url, headers, payload = api_adapters.build_gemini_drawing_request(
            base_url=url, api_key=key, model=drawing["model"] or payload.get("model", ""), prompt=payload["prompt"], references=references)
    else:
        headers = {"Authorization": "Bearer " + key, "Content-Type": "application/json"}
        if drawing["model"]:
            payload = {**payload, "model": drawing["model"]}
    request = _provider_request(url, payload, headers, configured_url=drawing["api_url"])
    diagnostics = {"phase": "generation"}
    try:
        with urllib.request.urlopen(request, timeout=240) as response:
            diagnostics.update(http_status=response.status, content_type=response.headers.get_content_type())
            request_id = response.headers.get("x-tt-logid") or response.headers.get("x-request-id")
            if request_id and re.fullmatch(r"[A-Za-z0-9_.-]{1,128}", request_id) and key not in request_id:
                diagnostics["request_id"] = request_id
            raw = read_limited(response, MAX_IMAGE_BYTES * 2)
    except url_error.HTTPError as error:
        detail = provider_http_message(error, key, diagnostics)
        raise ServiceError(detail, diagnostics=diagnostics,
                           retryable=transient_provider_error(error.code, diagnostics, detail)) from error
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
        legacy_path = settings.get("model") in (OPENAI_MODEL, *ARK_MODELS) and not settings.get("drawing_api_url")
        result_path = "" if legacy_path else drawing["image_result_path"]
        value = api_adapters.extract_gemini_image(result) if drawing["protocol"] == "gemini" else None
        value = value or image_value(result, result_path)
    except ServiceError as error:
        diagnostics["reply_kind"] = "no_image"
        # Some APIs return an explicit provider error in an HTTP 200 envelope.
        detail = result.get("error") if isinstance(result, dict) else None
        if not detail and isinstance(result, dict) and isinstance(result.get("data"), list):
            detail = next((item["error"] for item in result["data"]
                           if isinstance(item, dict) and item.get("error")), None)
        if detail:
            failure = provider_envelope_error(detail, key)
            failure.diagnostics.update(diagnostics)
            code = detail.get("code") if isinstance(detail, dict) else None
            if isinstance(code, str) and re.fullmatch(r"[A-Za-z0-9_.-]{1,120}", code) and key not in code:
                failure.diagnostics["provider_code"] = code
            raise failure from error
        message = str(error) if result_path else "绘图接口返回了数据，但里面没有图片。"
        raise ServiceError(message, retryable=not result_path, diagnostics=diagnostics) from error
    # Only the exact configured origin may return an otherwise restricted image URL.
    configured_origin = api_adapters.url_origin(drawing["api_url"])
    custom_gateway = settings.get("drawing_api_url") or (settings.get("api_url") not in (None, "", *DRAWING_URLS))
    allowed = (configured_origin,) if custom_gateway and api_adapters.url_origin(url) == configured_origin else ()
    try:
        return download_drawing(value, diagnostics, retry=False, allowed_local_hosts=allowed)
    except _RetryImageDownload:
        if defer_download_retry:
            raise
    time.sleep(.7)
    return download_drawing(value, diagnostics, retry=True, allowed_local_hosts=allowed)


def download_drawing(value, diagnostics, *, retry, allowed_local_hosts=()):
    try:
        is_url = _image_url(value)
        if is_url:
            raw = fetch_image(value, allowed_local_hosts=allowed_local_hosts) if allowed_local_hosts else fetch_image(value)
            return verify_drawing(raw, {**diagnostics, "phase": "download", "response_bytes": len(raw)})
        raw = fetch_image(value)
        return verify_drawing(raw, diagnostics)
    except url_error.HTTPError as error:
        failure = ServiceError(f"下载绘图结果失败（HTTP {error.code}）。",
                               retryable=error.code in TRANSIENT_HTTP,
                               diagnostics={"phase": "download", "http_status": error.code})
    except (OSError, http.client.HTTPException) as error:
        failure = transport_failure("下载模型图片", error)
        failure.diagnostics["phase"] = "download"
    except ServiceError as error:
        failure = error
        if not _image_url(value):
            failure.diagnostics = {**diagnostics, **error.diagnostics}
            raise
    if retry or not failure.retryable:
        failure.retryable = False
        raise failure
    raise _RetryImageDownload(value, diagnostics, allowed_local_hosts) from failure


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


def draw_libtv(prompt, reference, *, cancel_event=None, progress=None):
    def retry_wait(step):
        if progress:
            progress(f"LibTV {step}，重试 1/1…")
        _retry_wait(.7, cancel_event)

    with TemporaryDirectory() as temporary:
        folder = Path(temporary)
        filename = "reference-1.png"
        (folder / filename).write_bytes(reference)
        record = {"id": uuid4().hex, "prompt": prompt,
                  "references": [{"file": filename}]}
        try:
            return libtv_drawing.draw(LIBTV_DIRECTORY, folder, record, maximum_bytes=MAX_IMAGE_BYTES,
                                      retry_wait=retry_wait)
        except libtv_drawing.LibTVError as error:
            raise ServiceError(str(error), retryable=isinstance(error, libtv_drawing.LibTVPreparationError)) from error


def draw_game_sheet(settings, prompt, reference, trace, label, attack=None, *, reference_label=None,
                    worker=None, cancel_event=None, progress=None):
    drawing = resolved_roles(settings)["drawing"]
    model = drawing["model"]
    libtv = drawing["protocol"] == "libtv"
    payload = None if libtv else drawing_payload(model, prompt, [image_reference(reference)],
                                                 protocol=drawing["protocol"], api_url=drawing["api_url"])
    options = {} if libtv else {key: value for key, value in payload.items()
                                 if key == "image_size" or (key not in ("model", "prompt") and not key.startswith("image"))}
    if reference_label is None:
        reference_label = "五向角色定稿与特效列参考" if attack else "发送给绘图模型的排版参考图"
    for attempt in range(2):
        gen_workers.check_cancelled(cancel_event)
        step_title = label if not attempt else label + " · 接口重试"
        try:
            with trace.step(step_title, model=model, messages=[{"role": "user", "text": prompt}],
                            options=options, worker=worker) as stage:
                trace.image(stage, reference_label, reference)
                if trace.record["mode"] == "demo":
                    raw = combat_trace.demo_sheet(attack)
                else:
                    provider = "libtv" if libtv else "drawing"
                    try:
                        with gen_scheduler.GOVERNOR.acquire(provider, cancel_event=cancel_event):
                            if libtv:
                                raw = draw_libtv(prompt, reference, cancel_event=cancel_event, progress=progress)
                            else:
                                raw = request_drawing(settings, drawing_endpoint(settings), payload,
                                                      defer_download_retry=True)
                    except _RetryImageDownload as retry:
                        if progress:
                            progress(f"{label}下载中断，重试原图地址 1/1…")
                        _retry_wait(.7, cancel_event)
                        with gen_scheduler.GOVERNOR.acquire(provider, cancel_event=cancel_event):
                            raw = download_drawing(retry.value, retry.diagnostics, retry=True,
                                                   allowed_local_hosts=retry.allowed_local_hosts)
                gen_workers.check_cancelled(cancel_event)
                trace.image(stage, "绘图返回的原图", raw)
                return raw
        except ServiceError as error:
            if attempt or not error.retryable:
                raise
            if progress:
                progress(f"{label}暂时失败，自动重试 1/1…")
            _retry_wait(.7, cancel_event)


def generate_atlas(description, settings, progress, cache_folder, trace, correction="", *, subject=None, reviewer=None,
                   worker=None, cancel_event=None, local_review=False, review_subject=True, max_tokens=None, model_override=None):
    gen_workers.check_cancelled(cancel_event)
    drawing = resolved_roles(settings)["drawing"]
    fit_canvas = (drawing["protocol"] in ("libtv", "ark", "gemini") or settings["model"] == "custom"
                  or drawing["model"] not in (DEFAULT_MODEL, KOLORS_MODEL))
    appearance = fox_sheet.appearance_description(description)
    if fit_canvas:
        prompt = fox_sheet.GENERIC_PROMPT.replace(fox_sheet.ROLE_MARKER, appearance)
        reference = neutral_sheet_reference()
        progress(f"{drawing['model']} 正在绘制 30 帧…")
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
    raw = draw_game_sheet(settings, prompt, reference, trace, "绘制角色待机与移动", worker=worker,
                          cancel_event=cancel_event, progress=progress)
    (cache_folder / "source.image").write_bytes(raw)
    try:
        with trace.step("切图并检查角色图集", worker=worker) as stage:
            png = fox_sheet.normalize_sheet(raw, square_canvas=drawing["model"] == KOLORS_MODEL, fit_canvas=fit_canvas)
            if len(png) > 128 * 1024:
                raise ArtError("图集超出联机大小限制。")
            with Image.open(io.BytesIO(png)) as sheet:
                image = sheet.convert("RGBA")
            validate_atlas(image)
            trace.image(stage, "游戏角色图集", png)
            stage["preview"] = "movement"
        review_options = dict(worker=worker, cancel_event=cancel_event, model_override=model_override, max_tokens=max_tokens)
        if not (fit_canvas or local_review):
            progress("正在检查 30 格的朝向和动作顺序…")
            review_atlas(appearance, settings, image, cache_folder, trace, **review_options)
        else:
            with trace.step("角色图集检查方式", worker=worker) as stage:
                stage["result"] = "当前绘图配置使用本地切图和布局校验。"
        if review_subject and subject and subject.get("standalone"):
            progress("正在核对图集是否保留物体本体…")
            review_atlas(appearance, reviewer or settings, image, cache_folder, trace, subject=subject, **review_options)
    except ArtError as error:
        raise ServiceError(str(error)) from error
    except (ValueError, KeyError, IndexError, TypeError) as error:
        raise ServiceError("图集或视觉检查结果无法读取。") from error
    if cache_folder:
        (cache_folder / "atlas.png").write_bytes(png)
    return png, original_png_reference(raw)


def review_atlas(description, settings, image, cache_folder, trace, *, subject=None, worker=None, cancel_event=None,
                 max_tokens=None, model_override=None):
    gen_workers.check_cancelled(cancel_event)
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
                                title, review_image.getvalue(), worker=worker, cancel_event=cancel_event,
                                max_tokens=max_tokens, model_override=model_override)
    if subject:
        with trace.step("检查主体一致性", worker=worker) as stage:
            report = fox_sheet.validate_subject_review(reviewed, subject["name"])
            stage["result"] = report
        return
    if cache_folder:
        (cache_folder / "review.txt").write_text(reviewed, encoding="utf-8")
    with trace.step("检查视觉报告", worker=worker) as stage:
        fox_sheet.validate_review(reviewed)
        stage["result"] = "五行朝向、两格待机和四格移动均通过。"


def combat_planner_config(settings):
    if not resolved_roles(settings)["planner"]["api_key"]:
        raise ServiceError("请在生成服务设置填写战斗设计 / 视觉模型的 API Key。")
    return settings


def _raid_llm_role(settings):
    roles = resolved_roles(settings)
    if roles["planner"]["api_key"]:
        return roles["planner"]
    if roles["coordinator"]["api_key"]:
        return roles["coordinator"]
    raise ServiceError("未配置战斗设计模型(planner)的 API Key")


def _strip_reasoning_tags(text):
    if not isinstance(text, str):
        return ""
    return re.sub(r"<think>.*?</think>", "", text, flags=re.DOTALL | re.IGNORECASE).strip()


def _raid_text_completion(settings, messages, *, timeout=18):
    """Lightweight synchronous JSON-only LLM completion for in-match Raid endpoints (bypasses EXECUTOR)."""
    role = _raid_llm_role(settings)
    base_url = api_adapters.validate_endpoint_url(role["api_url"], label="模型 API 地址")
    for use_json_mode in (True, False):
        url, headers, payload = api_adapters.build_chat_request(
            protocol=role["protocol"],
            base_url=base_url,
            api_key=role["api_key"],
            model=role["model"],
            messages=messages,
            max_tokens=1800,
            json_mode=use_json_mode,
        )
        req = _provider_request(url, payload, headers, configured_url=role["api_url"])
        try:
            with urllib.request.urlopen(req, timeout=timeout) as resp:
                reply = json.loads(read_limited(resp, 256 * 1024))
            return _strip_reasoning_tags(api_adapters.parse_chat_response(role["protocol"], reply))
        except url_error.HTTPError as err:
            # Many OpenAI-compatible relays reject response_format={"type": "json_object"} with HTTP 400.
            if use_json_mode and err.code == 400:
                continue
            raise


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


def generation_services(settings, progress, folder, trace, *, cancel_event=None):
    job_event = cancel_event
    report = progress
    def planner():
        if trace.record["mode"] in ("demo", "workshop_demo"):
            return {**settings, "model": DEFAULT_MODEL}
        return combat_planner_config(settings)

    def ask(system, user, label, reference, *, worker=None, max_tokens=None, model_override=None,
            cancel_event=None, progress=None):
        cancel_event = job_event if cancel_event is None else cancel_event
        gen_workers.check_cancelled(cancel_event)
        content = user if reference is None else [{"type": "image_url", "image_url": {"url": image_reference(reference)}},
                                                 {"type": "text", "text": user}]
        reference_label = "五个方向的释放帧" if label.endswith("释放点") else "定稿角色五向待机（设计参考）"
        return ask_vision_model(planner(), [{"role": "system", "content": system}, {"role": "user", "content": content}],
                                trace, label, reference, reference_label=reference_label, progress=progress or report,
                                worker=worker, max_tokens=max_tokens, model_override=model_override, cancel_event=cancel_event)

    def draw(prompt, reference, attack, label, *, worker=None, cancel_event=None, max_tokens=None,
             model_override=None, reference_label=None, progress=None):
        return draw_game_sheet(settings, prompt, reference, trace, label, attack, worker=worker,
                               cancel_event=job_event if cancel_event is None else cancel_event,
                               reference_label=reference_label, progress=progress or report)

    def base(player_input, subject, *, worker=None, cancel_event=None, progress=None, local_review=False,
             review_subject=True, max_tokens=None, model_override=None):
        cancel_event = job_event if cancel_event is None else cancel_event
        correction = ""
        for attempt in range(2):
            gen_workers.check_cancelled(cancel_event)
            try:
                return generate_atlas(player_input, settings, progress or report, folder, trace, correction,
                                      subject=subject, reviewer=planner() if review_subject and subject and subject.get("standalone") else None,
                                      worker=worker, cancel_event=cancel_event, local_review=local_review,
                                      review_subject=review_subject, max_tokens=max_tokens, model_override=model_override)
            except ServiceError as error:
                if attempt or not isinstance(error.__cause__, ArtError):
                    raise
                correction = str(error)

    return {"ask": ask, "draw": draw, "base": base, "trace": trace, "cancel_event": job_event}


def generate_combat_form(description, settings, progress, folder, trace, checkpoint=None, room_rules=None, *, cancel_event=None):
    services = generation_services(settings, progress, folder, trace, cancel_event=cancel_event)
    ask, draw, base = services["ask"], services["draw"], services["base"]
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
            room_rules=room_rules, settings=settings, cancel_event=cancel_event,
        )

    allow_auto_split = trace.record["mode"] != "demo" and allow_automatic_split(ROOT / "generated")
    return combat_form.generate(description, ask, draw, base, progress, trace, ServiceError, tags=tags,
                                saved_input=saved_input, allow_auto_split=allow_auto_split, saved_plan=saved_plan)


def _job_cancel_event(job_id):
    with LOCK:
        job = JOBS.get(job_id)
        if job is None:
            return threading.Event()
        if job.get("cancel_event") is None:
            job["cancel_event"] = threading.Event()
        return job["cancel_event"]


def run_job(job_id, description, settings, mode, checkpoint=None, room_rules=None):
    def progress(stage):
        with LOCK:
            if job_id in JOBS:
                JOBS[job_id]["stage"] = stage

    trace = None
    try:
        folder = ROOT / "generated" / job_id
        trace = combat_trace.Trace(folder, description, mode)
        event = _job_cancel_event(job_id)
        gen_workers.check_cancelled(event)
        png = generate_combat_form(description, settings, progress, folder, trace, checkpoint,
                                   room_rules=room_rules, cancel_event=event)
        gen_workers.check_cancelled(event)
        (folder / "combat-form.png").write_bytes(png)
        result = {"status": "ready", "name": description, "animation_mode": fox_sheet.MODE,
                  "pipeline_version": PIPELINE_VERSION,
                  "png_base64": base64.b64encode(png).decode()}
    except (ServiceError, ArtError, gen_scheduler.JobCancelledError) as error:
        result = {"status": "failed", "error": str(error)}
    except Exception as error:
        print("Generation failed:", type(error).__name__, flush=True)
        result = {"status": "failed", "error": "生成服务处理失败，请检查本机服务窗口。"}
    if trace is not None:
        try:
            trace.finish(result["status"], result.get("error"))
        except OSError:
            print("Could not persist the combat trace.", flush=True)
    return result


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
    if record and record.get("mode") == "challenge":
        image = folder / "challenge-form.png"
        try:
            raw = record.get("challenge_design")
            if raw is None:
                step = next(item for item in record.get("steps", [])
                            if item.get("title") == "设计闯关角色机制" and item.get("status") == "ready")
                raw = json.loads(step["response"])
            design = challenge_form.normalize(raw)
        except (ValueError, TypeError, KeyError, StopIteration):
            return None
        result = {"animation_mode": fox_sheet.MODE, "challenge_design": json.dumps(design, ensure_ascii=False)}
        try:
            if record.get("status") == "ready" and image.is_file():
                return {**result, "status": "ready", "png_base64": base64.b64encode(image.read_bytes()).decode()}
            playable = folder / "challenge-playable.png"
            if playable.is_file():
                return {**result, "status": "failed", "playable_ready": True,
                        "playable_png_base64": base64.b64encode(playable.read_bytes()).decode(),
                        "error": record.get("error") or "外观绘制已中断，已完成的机制仍可使用。"}
        except OSError:
            pass
        return None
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


def generate_workshop_form(raw_spec, description, settings, progress, folder, trace, checkpoint=None, *, cancel_event=None):
    demo = trace.record["mode"] == "workshop_demo"
    services = generation_services(settings, progress, folder, trace, cancel_event=cancel_event)
    ask, draw, base = services["ask"], services["draw"], services["base"]

    if checkpoint is not None:
        source_run_id, cached_atlas, cached_ref = checkpoint

        def base(_, subject, *, worker=None, cancel_event=None, progress=progress):
            gen_workers.check_cancelled(cancel_event)
            progress("已复用 30 帧角色底图，直接进入工坊动作绘制…")
            with trace.step("复用已校验的 30 帧角色底图", worker=worker) as stage:
                stage["result"] = {"来源记录": source_run_id}
                trace.image(stage, "复用的 30 帧角色底图", cached_atlas)
                stage["preview"] = "movement"
            (folder / "atlas.png").write_bytes(cached_atlas)
            (folder / "source.image").write_bytes(cached_ref)
            return cached_atlas, cached_ref
    return workshop_form.generate(raw_spec, description, ask, draw, base, progress, trace, ServiceError,
                                  demo=demo, settings=settings, cancel_event=cancel_event)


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
        event = _job_cancel_event(job_id)
        gen_workers.check_cancelled(event)
        png = generate_workshop_form(raw_spec, description, settings, progress, folder, trace, checkpoint,
                                     cancel_event=event)
        gen_workers.check_cancelled(event)
        (folder / "workshop-form.png").write_bytes(png)
        result = {"status": "ready", "name": spec["name"], "animation_mode": fox_sheet.MODE,
                  "pipeline_version": PIPELINE_VERSION, "route": spec["route"], "route_label": spec["route_label"],
                  "png_base64": base64.b64encode(png).decode()}
    except (ServiceError, ArtError, workshop_form.WorkshopError, gen_scheduler.JobCancelledError) as error:
        result = {"status": "failed", "error": str(error)}
    except Exception as error:
        print("Workshop generation failed:", type(error).__name__, flush=True)
        result = {"status": "failed", "error": "工坊生成服务处理失败，请检查本机服务窗口。"}
    if trace is not None:
        try:
            trace.finish(result["status"], result.get("error"))
        except OSError:
            print("Could not persist the workshop trace.", flush=True)
    return result


def td_job_folder(job_id):
    if not isinstance(job_id, str) or not combat_trace.RUN_ID.fullmatch(job_id):
        return None
    # Resolve ROOT first so non-canonical workspace paths (e.g. macOS /var, Windows 8.3/subst)
    # remain valid while symlinks/junctions inside td_generated are still rejected.
    try:
        base = ROOT.resolve() / "td_generated"
        folder = base / job_id
        for path in (base, folder, folder / "request.json", folder / "trace.json", folder / "trace.tmp", folder / "td-card.png",
                     folder / "checkpoint.json", folder / "base-atlas.png", folder / "td-card-playable.png", folder / "td-card-base.png"):
            if path.is_symlink() or (path.exists() and path.resolve() != path):
                return None
        return folder
    except (OSError, RuntimeError):
        return None


def durable_td_job(job_id):
    folder = td_job_folder(job_id)
    if folder is None:
        return None
    try:
        record = combat_trace.read(folder)
        if record is None and (folder / "request.json").is_file():
            with LOCK:
                if job_id in JOBS:
                    return td_job_snapshot(JOBS[job_id])
            return {"status": "failed", "can_resume": False, "error": "生成服务已中断此任务，请重新提交卡牌。"}
        if not isinstance(record, dict) or record.get("id") != job_id or record.get("mode") not in ("td_demo", "td_card"):
            return None
        playable = {"playable_ready": True} if (folder / "td-card-playable.png").is_file() else {}
        if (folder / "td-card-base.png").is_file():
            playable["base_ready"] = True
        if record.get("status") == "failed":
            return {**playable, "status": "failed", "can_resume": td_card_form.load_checkpoint(folder) is not None,
                    "error": record.get("error") or "卡牌生成失败。"}
        if record.get("status") == "running":
            # A live job may have started between the HTTP memory and disk reads.
            with LOCK:
                if job_id in JOBS:
                    return td_job_snapshot(JOBS[job_id])
            return {**playable, "status": "failed", "can_resume": td_card_form.load_checkpoint(folder) is not None,
                    "error": "生成服务已重启，请重新提交卡牌。"}
        if record.get("status") != "ready" or not isinstance(record.get("td_result"), dict):
            return None
        with (folder / "td-card.png").open("rb") as file:
            png = read_limited(file, 384 * 1024)
        return {**record["td_result"], "status": "ready", "pipeline_version": record.get("pipeline_version", PIPELINE_VERSION),
                "png_base64": base64.b64encode(png).decode("ascii")}
    except (OSError, ServiceError, RuntimeError):
        return None


def td_job_snapshot(job):
    if job["status"] == "failed":
        return {"status": "failed", "error": job["error"], "can_resume": job.get("can_resume", False),
                **{k: True for k in ("playable_ready", "base_ready") if job.get(k)}}
    if job["status"] == "ready":
        return {k: v for k, v in gen_scheduler.strip_internal_fields(job).items()
                if k not in ("pipeline", "stage", "queue_position", "_trace", "blueprint_preview", "can_resume", "playable_ready", "base_ready")}
    return {k: job[k] for k in ("status", "stage", "queue_position", "blueprint_preview", "playable_ready", "base_ready") if k in job}


def run_td_job(job_id, description, settings, rules, demo, context, resume=False):
    folder = ROOT / "td_generated" / job_id
    cancel_event = _job_cancel_event(job_id)
    def progress(stage):
        with LOCK:
            if job_id in JOBS:
                JOBS[job_id]["stage"] = stage

    def preview(value):
        with LOCK:
            if job_id in JOBS and JOBS[job_id]["status"] == "running":
                JOBS[job_id].update(blueprint_preview=value, playable_ready=True)

    def base_ready():
        with LOCK:
            if job_id in JOBS and JOBS[job_id]["status"] == "running":
                JOBS[job_id]["base_ready"] = True

    trace = None
    try:
        with combat_trace.folder_lock(folder):
            gen_workers.check_cancelled(cancel_event)
            previous = combat_trace.read(folder) if resume else None
            trace = combat_trace.Trace(folder, description, "td_demo" if demo else "td_card", existing=previous)
            trace.record.update(context, pipeline_version=PIPELINE_VERSION, status="running", error=None)
            trace.save()
            with LOCK:
                JOBS[job_id]["_trace"] = trace
        services = {} if demo else generation_services(settings, progress, folder, trace, cancel_event=cancel_event)
        services.update(trace=trace, preview=preview, base_ready=base_ready)
        options = dict(room_rules={**rules, **context}, trace_dir=folder, services=services,
                       cancel_event=cancel_event, resume=resume)
        if demo:
            td_card_form.generate_td_card_demo(description, **options)
        else:
            td_card_form.generate_td_card(description, progress=progress, settings=settings, **options)
        result = durable_td_job(job_id)
        if result is None or result["status"] != "ready":
            raise ServiceError("无法读取已生成的塔防卡牌。")
    except Exception as error:
        result = {"status": "failed", "error": str(error) if isinstance(error, (ArtError, ServiceError, gen_scheduler.JobCancelledError))
                  else "塔防生成服务处理失败，请检查本机服务窗口。"}
        if trace is not None:
            try:
                with combat_trace.folder_lock(folder):
                    if trace.record.get("status") == "ready":
                        return durable_td_job(job_id)
                    trace.finish("failed", result["error"])
                    result["can_resume"] = td_card_form.load_checkpoint(folder) is not None
            except OSError:
                pass
    return result


def td_job_action(job_id, action, body):
    folder = td_job_folder(job_id)
    if folder is None:
        return 404, {"error": "塔防任务不存在。"}
    with combat_trace.folder_lock(folder):
        with LOCK:
            memory = JOBS.get(job_id, {})
            trace = memory.get("_trace")
            event = memory.get("cancel_event")
            job = td_job_snapshot(memory) if memory.get("pipeline") == "td" else None
        job = job or durable_td_job(job_id)
        if job is None:
            if folder.is_dir() and (folder / "checkpoint.json").is_file():
                return 409, {"status": "not_ready", "error": "任务记录缺失"}
            return 404, {"error": "塔防任务不存在。"}
        if action == "cancel":
            if event and job["status"] in ("running", "queued"):
                event.set()
            return 200, {"job_id": job_id, "status": job["status"]}
        cutoff = body.get("deadline_ms")
        if cutoff is not None and (type(cutoff) is not int or cutoff <= 0):
            raise ServiceError("deadline_ms 必须为正整数。")
        if action == "degrade" and job["status"] == "ready" and cutoff is None:
            if not (folder / "trace.json").is_file():
                return 409, {"status": "not_ready", "error": "任务记录缺失，无法降级发布"}
            return 200, dict(job, job_id=job_id)
        saved = td_card_form.load_checkpoint(folder)
        if action == "degrade":
            if not saved or (cutoff is not None and saved[0]["base_ready_ms"] > cutoff):
                if cutoff is not None and event and body.get("keep_drawing") is not True:
                    event.set()
                return 409, {"status": "not_ready", "error": "底图或蓝图尚未完成，无法降级发布"}
            record = combat_trace.read(folder)
            if not isinstance(record, dict):
                return 409, {"status": "not_ready", "error": "任务记录缺失，无法降级发布"}
            if record.get("status") == "ready":
                ready = durable_td_job(job_id)
                if ready is None:
                    raise ServiceError("无法读取已生成的塔防卡牌。")
                return 200, dict(ready, job_id=job_id)
            if event:
                event.set()
            if trace is None:
                if not isinstance(record, dict) or "description" not in record or "mode" not in record:
                    return 409, {"status": "not_ready", "error": "任务记录缺失，无法降级发布"}
                trace = combat_trace.Trace(folder, record["description"], record["mode"], existing=record)
            state, atlas = saved
            td_card_form.publish_card(trace, atlas, state, degraded=True)
            ready = durable_td_job(job_id)
            if ready is None:
                raise ServiceError("无法读取降级发布的塔防卡牌。")
            with LOCK:
                if job_id in JOBS:
                    JOBS[job_id].update(ready, finished=time.time())
            return 200, dict(ready, job_id=job_id)

        if job["status"] != "failed" or not saved:
            return 409, {"error": "只有具有有效断点的失败任务可以续画。"}
        record = combat_trace.read(folder)
        if not isinstance(record, dict) or not all(k in record for k in ("description", "mode", "room_rules")):
            return 409, {"error": "任务记录不完整，无法续画。"}
        context = {k: record[k] for k in ("room_match_id", "owner_slot") if k in record}
        args = (record["description"], configuration(), record["room_rules"], record["mode"] == "td_demo", context, True)
        ack = enqueue_job("补绘缺失图集中…", run_td_job, args, pipeline="td", job_id=job_id,
                          replace_failed=True, blueprint_preview=td_card_form.blueprint_preview(saved[0]["payload"]))
        if ack is None:
            return 429, {"error": "生成队列已满，请稍后再试。"}
        return 202, dict(ack, resumed=True)


def _queue_depth():
    # Caller holds LOCK.
    return gen_scheduler.queue_depth(JOBS)


def _start_job(job_id, stage, run, args):
    try:
        with LOCK:
            JOBS[job_id]["stage"] = stage
        result = run(job_id, *args)
    except gen_scheduler.JobCancelledError as error:
        result = {"status": "failed", "error": str(error)}
    except Exception as error:
        print("Job failed:", type(error).__name__, flush=True)
        result = {"status": "failed", "error": "生成服务处理失败，请检查本机服务窗口。"}
    gen_scheduler.complete_and_promote(JOBS, LOCK, job_id, result, EXECUTOR)


def enqueue_job(stage, run, args, **fields):
    try:
        return gen_scheduler.enqueue(JOBS, LOCK, EXECUTOR, MAX_QUEUED_JOBS, stage, run, args,
                                     start_fn=_start_job, **fields)
    except RuntimeError as error:
        raise ServiceError("生成服务正在关闭。") from error


def enqueue_td_request(request_id, description, settings, rules, demo, context):
    args = (description, settings, rules, demo, context)
    if request_id is None:
        return enqueue_job("正在准备塔防卡牌…", run_td_job, args, pipeline="td")
    if not isinstance(request_id, str) or not combat_trace.RUN_ID.fullmatch(request_id):
        raise ServiceError("request_id 需要 32 位小写十六进制 UUID。")
    signature = hashlib.sha256(json.dumps([description, rules, demo, context], sort_keys=True).encode()).hexdigest()
    job_id = uuid5(NAMESPACE_URL, "td/cards/" + request_id).hex
    folder = td_job_folder(job_id)
    if folder is None:
        raise ServiceError("卡牌任务目录无效。")
    receipt = folder / "request.json"

    def persist(ack):
        # Publish the receipt before a paid worker can start, including for queued jobs.
        folder.mkdir(parents=True, exist_ok=True)
        with receipt.open("x", encoding="utf-8") as file:
            json.dump({"signature": signature, "ack": ack}, file)

    with TD_RECEIPT_LOCK:
        try:
            if receipt.is_file():
                saved = json.loads(receipt.read_text(encoding="utf-8"))
                if saved["signature"] != signature:
                    raise ServiceError("request_id 已用于不同的卡牌请求。")
                return saved["ack"]
            return enqueue_job("正在准备塔防卡牌…", run_td_job, args, pipeline="td",
                               job_id=job_id, before_dispatch=persist)
        except (OSError, KeyError, TypeError, ValueError) as error:
            raise ServiceError("无法读写卡牌接单回执，请检查房主生成服务的存储。") from error


def run_challenge_job(job_id, description, settings):
    event = _job_cancel_event(job_id)
    def progress(stage):
        with LOCK:
            if job_id in JOBS:
                JOBS[job_id]["stage"] = stage

    trace = None
    try:
        gen_workers.check_cancelled(event)
        folder = WORKSHOP_DIR / job_id
        trace = combat_trace.Trace(folder, description, "challenge")

        def publish_preview(design):
            png = challenge_form.playable_atlas(design, job_id)
            td_card_form.atomic_write(folder / "challenge-playable.png", png)
            with LOCK:
                if job_id in JOBS:
                    JOBS[job_id].update(playable_ready=True, challenge_design=json.dumps(design, ensure_ascii=False),
                                        playable_png_base64=base64.b64encode(png).decode())

        services = generation_services(settings, progress, folder, trace, cancel_event=event)
        services["progress"] = progress
        design, png = challenge_form.generate(description, services, trace, settings=settings,
                                              cancel_event=event, preview=publish_preview)
        td_card_form.atomic_write(folder / "challenge-form.png", png)
        result = {"status": "ready", "animation_mode": fox_sheet.MODE,
                  "challenge_design": json.dumps(design, ensure_ascii=False),
                  "png_base64": base64.b64encode(png).decode()}
    except (ServiceError, ArtError, workshop_form.WorkshopError, ValueError, gen_scheduler.JobCancelledError) as error:
        result = {"status": "failed", "error": str(error)}
    except Exception as error:
        print("Challenge generation failed:", type(error).__name__, flush=True)
        result = {"status": "failed", "error": "魔女的变身准备失败，请检查本机服务。"}
    if trace is not None:
        try:
            trace.finish(result["status"], result.get("error"))
        except OSError:
            pass
    return result


def enqueue_challenge(description, settings):
    return enqueue_job("魔女已接听…", run_challenge_job, (description, settings),
                       pipeline="challenge", description=description, mode="challenge")


def enqueue_workshop(raw_spec, description, settings, mode, checkpoint=None):
    spec = workshop_form.normalize_workshop_spec(raw_spec, description)
    ack = enqueue_job(f"已进入{spec['route_label']}…", run_workshop_job,
                      (raw_spec, description, settings, mode, checkpoint), pipeline="workshop",
                      route=spec["route"], route_label=spec["route_label"], description=description, mode=mode)
    return ack, spec


def enqueue_combat(description, settings, mode, checkpoint=None, room_rules=None):
    return enqueue_job("正在准备逐帧动画…", run_job, (description, settings, mode, checkpoint, room_rules),
                       description=description, mode=mode)


SETUP_HTML = """<!doctype html>
<html lang="zh-CN"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>生成服务设置 · 魔女小屋</title>
<style>
:root{font:16px/1.55 "Microsoft YaHei",system-ui,sans-serif;color:#203b34;background:#f1f5f1;color-scheme:light}
*{box-sizing:border-box}body{margin:0}main{max-width:870px;margin:auto;padding:42px 22px 64px}
header{border-bottom:1px solid #c8d4cc;margin-bottom:22px;padding-bottom:16px}h1{font-size:2rem;margin:0}
nav{display:flex;flex-wrap:wrap;gap:18px;margin-top:8px}a{color:#245d49}section{background:white;border:1px solid #ccd8cf;
border-radius:12px;padding:22px 24px;margin:16px 0}h2{font-size:1.18rem;margin:0 0 15px;color:#204f3c}
.grid{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:14px 20px}.wide{grid-column:1/-1}
label{display:grid;gap:5px;font-weight:600}input,select,button{font:inherit}
input:not([type=checkbox]),select{border:1px solid #9daea3;border-radius:5px;width:100%;padding:8px 10px;color:inherit;background:white}
input:focus-visible,select:focus-visible,button:focus-visible{outline:3px solid #528572;outline-offset:2px}
.check{display:flex;gap:9px;align-items:center}.check input{width:18px;height:18px;accent-color:#275e48}
.note{font-size:.87rem;color:#52665a;margin:12px 0 0}.actions{display:flex;align-items:center;gap:16px;flex-wrap:wrap}
button{border:0;border-radius:6px;color:white;background:#24573f;padding:10px 23px;font-weight:600;cursor:pointer}
button:disabled{opacity:.55;cursor:wait}#result{margin:0}#result.error{color:#992f2f}
@media(max-width:580px){main{padding:24px 14px}.grid{grid-template-columns:1fr}section{padding:18px}h1{font-size:1.6rem}}
</style></head><body><main>
<header><h1>角色生成服务设置</h1><nav aria-label="工作台"><a href="/workshop">工坊工作台</a>
<a href="/combat">战斗形态工作台</a><a href="http://127.0.0.1:8766/">绘图测试台</a></nav></header>
<form id="settings">
<section><h2>绘图模型 API</h2><div class="grid">
<label>模型预设<select id="model">__MODELS__</select></label>
<label>绘图协议<select id="drawing_protocol">__DRAW_PROTOCOLS__</select></label>
<label class="wide">绘图 API 地址<input id="drawing_api_url" type="url" placeholder="留空使用预设地址" spellcheck="false"></label>
<label>绘图模型名<input id="drawing_model" placeholder="使用自定义预设时必填" spellcheck="false"></label>
<label>绘图 API Key<input id="drawing_api_key" type="password" autocomplete="new-password"></label>
<label class="wide check"><input id="clear_drawing_api_key" type="checkbox">清除已保存的绘图独立 Key</label>
<label class="wide">图片返回字段路径<input id="image_result_path" placeholder="可选，例如 data.0.b64_json" spellcheck="false"></label>
</div><p class="note" id="provider-state"></p><a id="libtv-login" href="http://127.0.0.1:8766/?provider=libtv" hidden>连接 LibTV 账户</a></section>
<section><h2>战斗设计 / 视觉模型 API</h2><div class="grid">
<label>设计协议<select id="planner_protocol">__CHAT_PROTOCOLS__</select></label>
<label>设计 / 视觉模型名<input id="review_model" spellcheck="false"></label>
<label class="wide">设计 API 地址<input id="planner_api_url" type="url" placeholder="HTTPS 或本机、局域网 HTTP 网关" spellcheck="false"></label>
<label class="wide">设计 API Key<input id="planner_api_key" type="password" autocomplete="new-password"></label>
<label class="wide check"><input id="clear_planner_api_key" type="checkbox">清除已保存的设计独立 Key</label>
</div></section>
<section><h2>快速协调模型与并发加速</h2><div class="grid">
<label>协调协议<select id="coordinator_protocol">__CHAT_PROTOCOLS__</select></label>
<label>协调模型名<input id="coordinator_model" placeholder="留空复用设计模型" spellcheck="false"></label>
<label class="wide">协调 API 地址<input id="coordinator_api_url" type="url" placeholder="留空复用设计模型地址" spellcheck="false"></label>
<label>协调 API Key<input id="coordinator_api_key" type="password" autocomplete="new-password"></label>
<label>最大并发生成任务数<input id="max_concurrent_jobs" type="number" min="1" max="8" step="1" required></label>
<label class="wide check"><input id="clear_coordinator_api_key" type="checkbox">清除协调独立 Key，同源时复用设计 Key</label>
<label class="wide check"><input id="fast_local_anchors" type="checkbox">使用极速本地轮廓定位释放点</label>
</div></section><div class="actions"><button id="save" disabled>保存设置</button><p id="result" role="status" aria-live="polite"></p></div>
</form></main><script>
const form=document.getElementById('settings'), get=id=>document.getElementById(id);
const roles=['drawing','planner','coordinator'];
let config;
function message(text,error=false){get('result').textContent=text;get('result').classList.toggle('error',error)}
function presetChanged(){
  const custom=get('model').value==='custom';
  get('drawing_model').required=custom;
  get('libtv-login').hidden=!(get('drawing_protocol').value==='libtv'||get('model').value==='libtv-seedream-5.5');
}
async function loadConfig(){
  const response=await fetch('/v1/config',{cache:'no-store'});
  if(!response.ok)throw Error('读取配置失败。');
  config=await response.json();
  for(const field of form.querySelectorAll('input:not([type=password]),select')){
    if(field.type==='checkbox')field.checked=config[field.id];else field.value=config[field.id]??'';
  }
  for(const role of roles){
    const field=get(role+'_api_key');field.value='';
    field.readOnly=config[role+'_key_readonly'];
    field.placeholder=config[role+'_key_independent']?'已配置独立 Key，留空保留':'输入 API Key';
    if(!config[role+'_key_independent'] && config[role+'_key_configured'])
      field.placeholder=role==='coordinator'?'复用设计模型 Key':'复用同源平台 Key';
    if(field.readOnly)field.placeholder='已通过环境变量配置';
    const clear=get('clear_'+role+'_api_key');
    clear.checked=false;
    clear.disabled=field.readOnly||!config[role+'_key_independent'];
  }
  get('provider-state').textContent='旧版凭据：方舟 '+(config.ark_configured?'已配置':'未配置')+' · OpenAI '+
    (config.openai_configured?'已配置':'未配置')+' · LibTV '+(config.libtv_configured?'已连接':'未连接');
  if(!config.drawing_api_url && config.api_url)get('drawing_api_url').title='原有 API 地址：'+config.api_url;
  presetChanged();
}
get('model').onchange=()=>{
  if(get('model').value!=='custom'){
    get('drawing_model').value='';
    get('drawing_protocol').value='auto';
    get('drawing_api_url').value='';
    get('image_result_path').value='';
  }
  presetChanged();
};
get('drawing_protocol').onchange=presetChanged;
form.onsubmit=async event=>{
  event.preventDefault();get('save').disabled=true;message('正在保存…');
  try{
    const data={};
    for(const field of form.querySelectorAll('input,select')){
      data[field.id]=field.type==='checkbox'?field.checked:field.type==='number'?field.valueAsNumber:field.value;
    }
    const response=await fetch('/v1/config',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(data)});
    const reply=await response.json();if(!response.ok)throw Error(reply.error||'保存失败。');
    for(const role of roles)get(role+'_api_key').value='';
    await loadConfig();message(reply.restart_required?'已保存。重启生成服务后，并发任务数生效。':'设置已保存。');
  }catch(error){message(error.message,true)}finally{get('save').disabled=false}
};
loadConfig().then(()=>{get('save').disabled=false}).catch(()=>message('无法读取设置，请刷新页面重试。',true));
</script></body></html>"""

_PROTOCOL_LABELS = {"auto": "自动", "openai": "OpenAI 兼容", "anthropic": "Anthropic 原生", "gemini": "Gemini 原生",
                    "siliconflow": "硅基流动", "ark": "火山方舟", "libtv": "LibTV"}
def _setup_options(labels):
    return "".join(f'<option value="{key}">{value}</option>' for key, value in labels.items())


SETUP_HTML = (SETUP_HTML.replace("__MODELS__", _setup_options({k: v["label"] for k, v in GAME_MODELS.items()}))
              .replace("__DRAW_PROTOCOLS__", _setup_options({k: _PROTOCOL_LABELS[k] for k in api_adapters.DRAWING_PROTOCOLS}))
              .replace("__CHAT_PROTOCOLS__", _setup_options({k: _PROTOCOL_LABELS[k] for k in api_adapters.CHAT_PROTOCOLS})))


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
        port = self.server.server_port
        local_hosts = {f"127.0.0.1:{port}", f"localhost:{port}", f"[::1]:{port}"}
        if port == 80:
            local_hosts.update(("127.0.0.1", "localhost", "[::1]"))
        if not ipaddress.ip_address(self.client_address[0]).is_loopback or self.headers.get("Host", "").lower() not in local_hosts:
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

    def pending_lab_record(self, job_id, pipeline):
        with LOCK:
            job = JOBS.get(job_id)
            if not job or job.get("pipeline", "combat") != pipeline or job["status"] not in ("queued", "running"):
                return None
            return {"id": job_id, "mode": job["mode"], "description": job["description"], "status": job["status"],
                    "created": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime(job["created"])), "steps": [],
                    "stage": job["stage"], "queue_position": job["queue_position"], "route_label": job.get("route_label")}

    def get_combat(self, path):
        if not self.combat_origin():
            return
        if path in COMBAT_ROUTES:
            name, media = COMBAT_ROUTES[path]
            self.combat_file(COMBAT_WEB / name, media)
            return
        if path == "/api/combat/options":
            settings = configuration()
            self.reply(200, {**model_options(settings), "demo_description": combat_trace.DEMO_DESCRIPTION})
            return
        if path == "/api/combat/runs":
            self.reply(200, {"runs": [self.combat_record(run) for run in combat_trace.recent(ROOT / "generated")]})
            return
        parts = path.split("/")
        if len(parts) in (5, 6) and parts[1:4] == ["api", "combat", "runs"] and combat_trace.RUN_ID.fullmatch(parts[4]):
            folder = ROOT / "generated" / parts[4]
            record = self.combat_record(combat_trace.read(folder)) or self.pending_lab_record(parts[4], "combat")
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
            options = model_options(settings)
            self.reply(200, {
                **options,
                "drawing_label": GAME_MODELS.get(options["drawing"], {}).get("label", options["drawing"]),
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
            record = self.combat_record(combat_trace.read(folder)) or self.pending_lab_record(parts[4], "workshop")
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
        path = url_parse.urlsplit(self.path).path
        if path in WORKSHOP_ROUTES or path.startswith("/api/workshop/"):
            self.get_workshop(path)
            return
        if path in COMBAT_ROUTES or path.startswith("/api/combat/"):
            self.get_combat(path)
            return
        if self.path == "/v1/config":
            if self.local_configuration():
                self.reply(200, public_configuration(configuration()))
            return
        if self.path == "/":
            if not self.local_configuration():
                return
            content = SETUP_HTML.encode("utf-8")
            self.send_response(200)
            self.send_header("Content-Type", "text/html; charset=utf-8")
            self.send_header("Content-Length", str(len(content)))
            self.send_header("X-Frame-Options", "DENY")
            self.send_header("Cache-Control", "no-store")
            self.send_header("X-Content-Type-Options", "nosniff")
            self.end_headers()
            self.wfile.write(content)
            return
        if not self.authorized():
            return
        if self.path == "/health":
            settings = configuration()
            with LOCK:
                running, queued = gen_scheduler.active_counts(JOBS)
            options = model_options(settings)
            self.reply(200, {"status": "ok", "configured": options["configured"], "model": options["drawing"],
                             "pipeline_version": PIPELINE_VERSION, "generation_running": bool(running),
                             "challenge_binding_version": 2, "challenge_pipeline": True,
                             "challenge_pipeline_version": 1, "challenge_playable": True,
                             "active_jobs": running, "max_concurrent_jobs": gen_scheduler.executor_capacity(EXECUTOR),
                             "room_workshop": True, "workshop_pipeline": True, "queue_depth": running + queued,
                             "td_pipeline": True, "td_playable": True, "td_fast_single_sheet": True, "td_idempotent_submit": True, "td_degrade_and_resume": True,
                             "td_pipeline_version": td_card_form.TD_PIPELINE_VERSION})
            return
        if self.path == "/v1/forms/completed":
            self.reply(200, {"jobs": completed_game_jobs()})
            return
        if self.path == "/v1/workshop/completed":
            self.reply(200, {"jobs": completed_workshop_jobs()})
            return
        partial = re.fullmatch(r"/v1/td/jobs/([a-f0-9]{32})/(playable|base)", path)
        if partial:
            job_id, kind = partial.groups()
            folder = td_job_folder(job_id)
            if folder is None or not folder.is_dir():
                self.reply(404, {"error": "塔防任务不存在。"})
                return
            try:
                with combat_trace.folder_lock(folder), (folder / f"td-card-{kind}.png").open("rb") as f:
                    png = read_limited(f, 384 * 1024)
            except (OSError, ServiceError):
                self.reply(409, {"status": "not_ready", "error": "底图尚未就绪。" if kind == "base" else "即玩版尚未就绪。"})
                return
            self.reply(200, dict(job_id=job_id, status="base_ready" if kind == "base" else "playable", animation_mode=fox_sheet.MODE,
                                 png_base64=base64.b64encode(png).decode("ascii")))
            return
        if path.startswith("/v1/td/jobs/"):
            job_id = path.removeprefix("/v1/td/jobs/")
            if not combat_trace.RUN_ID.fullmatch(job_id):
                self.reply(404, {"error": "塔防任务不存在。"})
                return
            with LOCK:
                memory = JOBS.get(job_id)
                job = td_job_snapshot(memory) if memory and memory.get("pipeline") == "td" else None
            job = job or durable_td_job(job_id)
            if job is None:
                self.reply(404, {"error": "塔防任务不存在。"})
            else:
                self.reply(200, dict(job, job_id=job_id))
            return
        if self.path.startswith("/v1/workshop/jobs/"):
            job_id = self.path.removeprefix("/v1/workshop/jobs/")
            with LOCK:
                job = dict(JOBS[job_id]) if job_id in JOBS else None
            if job is None or job.get("pipeline") == "td":
                job = durable_workshop_job(job_id)
            if job is None:
                self.reply(404, {"error": "工坊任务已过期或不存在。"})
            else:
                self.reply(200, dict(gen_scheduler.strip_internal_fields(job), job_id=job_id))
            return
        if self.path.startswith("/v1/jobs/"):
            job_id = self.path.removeprefix("/v1/jobs/")
            with LOCK:
                job = dict(JOBS[job_id]) if job_id in JOBS else None
            if job is None or job.get("pipeline") == "td":
                job = durable_game_job(job_id)
            if job is None:
                self.reply(404, {"error": "任务已过期或不存在。"})
            else:
                self.reply(200, dict(gen_scheduler.strip_internal_fields(job), job_id=job_id))
            return
        self.reply(404, {"error": "接口不存在。"})

    def do_POST(self):
        try:
            if self.path == "/v1/config":
                if not self.local_configuration():
                    return
                self.reply(200, save_configuration(self.body()))
                return
            if self.path in ("/v1/raid/hero-evolve", "/v1/raid/boss-summon", "/v1/raid/boss-calamity", "/v1/raid/boss-spell", "/v1/raid/boss-plan"):
                if not self.authorized():
                    return
                body = self.body()
                settings = configuration()
                ask_llm = None
                llm_diag = []
                try:
                    _raid_llm_role(settings)

                    def _ask_raid(messages):
                        try:
                            return _raid_text_completion(settings, messages, timeout=26)
                        except Exception as exc:
                            note = f"{type(exc).__name__}: {exc}"[:120]
                            llm_diag.append(note)
                            sys.stderr.write(f"[RaidAI] LLM request failed, falling back to local rules: {note}\n")
                            raise

                    ask_llm = _ask_raid
                except ServiceError as exc:
                    llm_diag.append(str(exc)[:120])
                    ask_llm = None

                if self.path == "/v1/raid/hero-evolve":
                    result = raid_ai.hero_evolve(body, ask_llm=ask_llm)
                elif self.path == "/v1/raid/boss-summon":
                    result = raid_ai.boss_summon(body, ask_llm=ask_llm)
                elif self.path == "/v1/raid/boss-calamity":
                    result = raid_ai.boss_calamity(body, ask_llm=ask_llm)
                elif self.path == "/v1/raid/boss-plan":
                    result = raid_ai.boss_plan(body, ask_llm=ask_llm)
                else:
                    result = raid_ai.boss_spell(body, ask_llm=ask_llm)
                if isinstance(result, dict) and result.get("ai_source") == "fallback" and llm_diag:
                    result["ai_warning"] = llm_diag[-1]
                self.reply(200, result)
                return
            if self.path == "/v1/challenge/forms":
                if not self.authorized():
                    return
                body = self.body()
                description = body.get("description")
                if not isinstance(description, str) or not 1 <= len(description.strip()) <= 1000:
                    raise ServiceError("请输入 1 至 1000 字的闯关角色描述。")
                settings = configuration()
                combat_planner_config(settings)
                if not drawing_configured(settings):
                    self.reply(503, {"error": "魔女电话需要房主先配置角色绘图服务。"})
                    return
                ack = enqueue_challenge(description.strip(), settings)
                if ack is None:
                    self.reply(429, {"error": "魔女正在处理另一通电话，请稍等。"})
                    return
                self.reply(202, ack)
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
                    settings = _demo_settings(settings)
                else:
                    if not gen_coordinator.can_workshop_fast_path(workshop_form.normalize_workshop_spec(raw_spec, description)):
                        combat_planner_config(settings)
                    libtv = resolved_roles(settings)["drawing"]["protocol"] == "libtv"
                    if not drawing_configured(settings):
                        message = "请先在测试台连接 LibTV 账号。" if libtv else "请打开本机服务设置配置图像 API Key。"
                        self.reply(503, {"error": message})
                        return
                    if not libtv:
                        drawing_endpoint(settings)
                ack, spec = enqueue_workshop(raw_spec, description, settings, mode, checkpoint)
                if ack is None:
                    self.reply(429, {"error": "生成队列已满，请稍后再试。"})
                    return
                self.reply(202, {**ack, "route": spec["route"], "route_label": spec["route_label"]})
                return
            workbench = self.path == "/api/combat/runs"
            if workbench:
                if not self.combat_origin(post=True):
                    return
            elif not self.authorized():
                return
            action = re.fullmatch(r"/v1/td/jobs/([a-f0-9]{32})/(degrade|resume|cancel)", self.path)
            if action:
                body = self.body() if self.headers.get("Content-Length", "0") != "0" else {}
                self.reply(*td_job_action(*action.groups(), body))
                return
            td = self.path == "/v1/td/cards"
            if not workbench and not td and self.path != "/v1/forms":
                self.reply(404, {"error": "接口不存在。"})
                return
            body = self.body()
            if td:
                description = body.get("description")
                if not isinstance(description, str) or not 1 <= len(description.strip()) <= 1000:
                    raise ServiceError("卡牌描述需要是 1 至 1000 字。")
                demo = body.get("demo", False)
                if type(demo) is not bool:
                    raise ServiceError("demo 需要布尔值。")
                rules = td_card_form.room_rules_for_td(body)
                settings = configuration()
                if settings.get("td_fast_single_sheet"):
                    rules["fast_single_sheet"] = True
                if not demo:
                    if not drawing_configured(settings):
                        self.reply(503, {"error": "请打开本机服务设置配置绘图服务。"})
                        return
                    combat_planner_config(settings)
                    if resolved_roles(settings)["drawing"]["protocol"] != "libtv":
                        drawing_endpoint(settings)
                context = {k: body[k] for k in ("room_match_id", "owner_slot") if k in body}
                ack = enqueue_td_request(body.get("request_id"), description.strip(), settings, rules, demo, context)
                if ack is None:
                    self.reply(429, {"error": "生成队列已满，请稍后再试。"})
                else:
                    self.reply(202, ack)
                return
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
                settings = _demo_settings(settings)
            else:
                combat_planner_config(settings)
                libtv = resolved_roles(settings)["drawing"]["protocol"] == "libtv"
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
                "puzzle_modules": body.get("puzzle_modules") is True,
            }
            ack = enqueue_combat(description.strip(), settings, mode, checkpoint, room_rules=room_rules)
            if ack is None:
                self.reply(429, {"error": "生成队列已满，请稍后再试。"})
                return
            self.reply(202, ack)
        except (ServiceError, ArtError) as error:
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
    if os.getenv("AI_SERVICE_PARENT_STDIN") == "1":
        # Only a launcher-owned process has this private pipe. EOF also covers a crashed game.
        def watch_owner():
            import sys
            sys.stdin.buffer.read()
            with LOCK:
                for job in JOBS.values():
                    if job.get("cancel_event"):
                        job["cancel_event"].set()
            server.shutdown()
            # An upstream HTTP call can outlive normal executor shutdown.
            time.sleep(2)
            os._exit(0)
        threading.Thread(target=watch_owner, daemon=True).start()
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
