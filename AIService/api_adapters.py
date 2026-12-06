"""Multi-provider API adapters and flexible endpoint validation for generation models.

Supports independent configuration for three model roles:
1. Drawing model (image generation / sprite sheet editing)
2. Planner / Vision model (combat design, art direction, anchor detection)
3. Coordinator model (fast dispatch; inherits from Planner when left blank)

Supported protocols:
- openai: Standard OpenAI-compatible /v1/chat/completions and /v1/images/* (relays, proxies, vLLM, DeepSeek, etc.)
- siliconflow: SiliconFlow image-edit/chat endpoints (backward compatible)
- ark: Volcengine Ark (Seedream 5.x and custom endpoint IDs)
- gemini: Google Gemini native :generateContent (both multimodal JSON and native IMAGE output)
- anthropic: Anthropic Messages native /v1/messages (text + vision)
- libtv: Local LibTV CLI canvas bridge
"""
import ipaddress
import json
import re
import urllib.parse

DEFAULT_SILICONFLOW_DRAWING_URL = "https://api.siliconflow.cn/v1/images/generations"
DEFAULT_OPENAI_BASE_URL = "https://api.openai.com/v1"
DEFAULT_ARK_DRAWING_URL = "https://ark.cn-beijing.volces.com/api/v3/images/generations"
DEFAULT_GEMINI_BASE_URL = "https://generativelanguage.googleapis.com/v1beta"
DEFAULT_ANTHROPIC_BASE_URL = "https://api.anthropic.com/v1"

SILICONFLOW_THINKING_MODELS = frozenset({
    "deepseek-ai/DeepSeek-V4.1-Flash",
    "Pro/moonshotai/Kimi-K2.6",
})

CHAT_PROTOCOLS = ("auto", "openai", "anthropic", "gemini")
DRAWING_PROTOCOLS = ("auto", "siliconflow", "ark", "openai", "gemini", "libtv")
SILICONFLOW_HOSTS = {"api.siliconflow.cn", "api.siliconflow.com"}
NATIVE_CHAT_BASES = {"anthropic": DEFAULT_ANTHROPIC_BASE_URL, "gemini": DEFAULT_GEMINI_BASE_URL}
_NAT64 = ipaddress.ip_network("64:ff9b::/96")
_CGNAT = ipaddress.ip_network("100.64.0.0/10")
_TUN_FAKE_IP = ipaddress.ip_network("198.18.0.0/15")
_TUN_FAKE_IPV6 = (
    ipaddress.ip_network("2001:2::/48"),   # RFC 5180 IPv6 Benchmarking (TUN Fake-IPv6)
    ipaddress.ip_network("fc00::/18"),     # Clash/Mihomo/Sing-box Fake-IPv6
    ipaddress.ip_network("fdfe:dcba:9876::/48"),
)
_DNS_LABEL = re.compile(r"[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?")
_IP_NUMBER = re.compile(r"(?:[0-9]+|0x[0-9a-f]+)")
_CREDENTIAL_PARAMS = {"key", "api_key", "apikey", "token", "access_token", "x_api_key", "x_goog_api_key",
                      "auth", "secret", "password", "sig", "signature"}


class AdapterError(ValueError):
    """Raised when an API endpoint, protocol, or provider response is invalid."""


def clean_url(value):
    """Trim whitespace, shell line-continuation markers, and trailing slashes."""
    if not isinstance(value, str):
        return ""
    return value.strip().rstrip("\\").rstrip().rstrip("/")


def _ip_address(host):
    try:
        addr = ipaddress.ip_address(host)
    except ValueError:
        return None
    return getattr(addr, "ipv4_mapped", None) or addr


def _special_ip(addr):
    return addr.is_multicast or addr.is_unspecified or addr.is_reserved or addr in _NAT64 or addr in _CGNAT


def is_public_ip(host):
    addr = _ip_address(host)
    return (addr is not None and addr.is_global and not
            (addr.is_private or addr.is_loopback or addr.is_link_local or _special_ip(addr)))


def is_tun_fake_ip(host):
    """Return True for TUN Fake-IPv4 (198.18.0.0/15) or Fake-IPv6 (fc00::/18, fdfe:dcba:9876::/48)."""
    addr = _ip_address(host)
    if isinstance(addr, ipaddress.IPv4Address):
        return addr in _TUN_FAKE_IP
    if isinstance(addr, ipaddress.IPv6Address):
        return any(addr in net for net in _TUN_FAKE_IPV6)
    return False


def is_ip_literal(host):
    return _ip_address(host) is not None


def _dns_host(host):
    try:
        labels = host.encode("idna").decode("ascii").lower().split(".")
    except UnicodeError:
        return False
    return (len(".".join(labels)) <= 253 and all(_DNS_LABEL.fullmatch(label) for label in labels)
            and not all(_IP_NUMBER.fullmatch(label) for label in labels))


def is_local_or_private_host(host):
    host = (host or "").lower().strip("[]").removesuffix(".")
    addr = _ip_address(host)
    if addr is not None:
        return addr.is_loopback or (not _special_ip(addr) and (addr.is_private or addr.is_link_local))
    return _dns_host(host) and (("." not in host and any(c.isalpha() for c in host)) or host == "localhost.localdomain"
                                or host.endswith((".local", ".localhost")))


def _http_parts(url, label):
    try:
        parsed = urllib.parse.urlsplit(url)
        parsed.port  # Reject malformed ports before handing the URL to a transport.
    except ValueError:
        raise AdapterError(f"{label}格式无效。") from None
    if (parsed.scheme not in ("https", "http") or not parsed.hostname or parsed.username is not None
            or parsed.password is not None or "\\" in url or any(ord(c) <= 32 or ord(c) == 127 for c in url)):
        raise AdapterError(f"{label}需要有效的 HTTP 或 HTTPS 地址，不能包含账号或密码。")
    host = parsed.hostname.removesuffix(".")
    addr = _ip_address(host)
    if addr is None and not _dns_host(host):
        raise AdapterError(f"{label}的主机名或 IP 格式无效。")
    if addr is not None and not (is_public_ip(host) or is_local_or_private_host(host)):
        raise AdapterError(f"{label}不能使用特殊用途 IP 地址。")
    return parsed


def validate_endpoint_url(value, *, label="API 地址", allow_empty=False):
    """Allow any valid HTTPS endpoint as well as local/LAN HTTP proxy gateways."""
    url = clean_url(value)
    if not url:
        if allow_empty:
            return ""
        raise AdapterError(f"请填写有效的{label}。")
    parsed = _http_parts(url, label)
    if parsed.fragment or any(k.lower().replace("-", "_") in _CREDENTIAL_PARAMS
                              for k, _ in urllib.parse.parse_qsl(parsed.query, keep_blank_values=True)):
        raise AdapterError(f"请移除{label}中的片段或密钥参数，并在密钥栏填写。")
    if parsed.scheme == "http" and not is_local_or_private_host(parsed.hostname):
        raise AdapterError(f"公网{label}请使用 HTTPS；HTTP 仅允许本机或局域网代理网关。")
    return url


def validate_download_url(url, *, allowed_local_hosts=()):
    """Validate an image download URL returned by a drawing API."""
    parsed = _http_parts(url, "图片下载地址")
    host = parsed.hostname.lower()
    normalized_allowed = {h.lower() for h in allowed_local_hosts if h}
    # Server callers pass an origin, including scheme and effective port.
    # Bare names remain supported for callers of the original adapter API.
    if host in normalized_allowed or url_origin(url) in normalized_allowed:
        return url
    if parsed.scheme != "https":
        raise AdapterError("公网图片下载地址需要使用 HTTPS。")
    if is_local_or_private_host(host) or (_ip_address(host) is not None and not is_public_ip(host)):
        raise AdapterError("图片地址无效。")
    return url


def url_origin(url):
    parsed = urllib.parse.urlsplit(url)
    host = url_hostname(url)
    if ":" in host:
        host = f"[{host}]"
    port = parsed.port if parsed.port is not None else (443 if parsed.scheme == "https" else 80)
    return f"{parsed.scheme}://{host}:{port}"


def url_hostname(url):
    try:
        return (urllib.parse.urlparse(clean_url(url)).hostname or "").lower()
    except ValueError:
        return ""


def detect_chat_protocol(url, configured="auto"):
    """Detect chat/vision protocol from explicit choice or endpoint URL (safe for OpenAI relays)."""
    proto = (configured or "auto").strip().lower()
    if proto in ("openai", "anthropic", "gemini"):
        return proto
    parsed = urllib.parse.urlparse(clean_url(url))
    host = (parsed.hostname or "").lower().removesuffix(".")
    path = (parsed.path or "").lower()
    if host == "generativelanguage.googleapis.com" or ":generatecontent" in path:
        return "gemini"
    if host == "anthropic.com" or host.endswith(".anthropic.com") or path.endswith("/messages"):
        return "anthropic"
    return "openai"


def detect_drawing_protocol(url, model, configured="auto", *, ark_models=(), openai_model="", libtv_model=""):
    """Detect drawing API protocol from explicit choice, model preset, or URL."""
    proto = (configured or "auto").strip().lower()
    if proto in ("siliconflow", "ark", "openai", "gemini", "libtv"):
        return proto
    cleaned = clean_url(url)
    parsed = urllib.parse.urlparse(cleaned)
    host = (parsed.hostname or "").lower().removesuffix(".")
    path = (parsed.path or "").lower()
    if host == "generativelanguage.googleapis.com" or ":generatecontent" in path:
        return "gemini"
    if host == "volces.com" or host.endswith(".volces.com"):
        return "ark"
    if host in ("siliconflow.cn", "siliconflow.com") or host.endswith((".siliconflow.cn", ".siliconflow.com")):
        return "siliconflow"
    if cleaned:
        return "openai"
    if libtv_model and model == libtv_model:
        return "libtv"
    if model in ark_models:
        return "ark"
    if openai_model and model == openai_model:
        return "openai"
    return "siliconflow"


def resolve_chat_url(base_or_full_url, protocol, model):
    """Normalize a user-supplied base URL or full endpoint into the final chat/vision URL."""
    url = clean_url(base_or_full_url)
    path, separator, query = url.partition("?")
    if separator:
        return resolve_chat_url(path, protocol, model) + "?" + query
    if protocol == "gemini":
        base = url or DEFAULT_GEMINI_BASE_URL
        encoded = urllib.parse.quote(model.removeprefix("models/"), safe="-_.")
        if "/models/" in base and encoded:
            return f"{base.split('/models/', 1)[0]}/models/{encoded}:generateContent"
        if ":generatecontent" in base.lower():
            return base
        if base.endswith("/v1beta") or base.endswith("/v1"):
            return f"{base}/models/{encoded}:generateContent"
        if "/models/" in base:
            return f"{base}:generateContent"
        return f"{base}/v1beta/models/{encoded}:generateContent"

    if protocol == "anthropic":
        base = url or DEFAULT_ANTHROPIC_BASE_URL
        if base.endswith("/messages"):
            return base
        if base.endswith("/v1"):
            return f"{base}/messages"
        return f"{base}/v1/messages"

    # Standard OpenAI-compatible
    base = url or DEFAULT_OPENAI_BASE_URL
    if base.endswith("/chat/completions"):
        return base
    # Legacy SiliconFlow config stores /v1/images/generations as api_url.
    for suffix in ("/images/generations", "/images/edits"):
        if base.endswith(suffix):
            return base[: -len(suffix)] + "/chat/completions"
    parsed = urllib.parse.urlparse(base)
    path = parsed.path.rstrip("/")
    if not path:
        return f"{base}/v1/chat/completions"
    if path.endswith("/v1") or path.endswith("/v3") or path.endswith("/v4") or "/v1/" in path + "/":
        return f"{base}/chat/completions"
    return f"{base}/chat/completions"


def resolve_drawing_url(base_or_full_url, protocol, model, *, has_references=True):
    """Normalize a user-supplied base URL or full endpoint into the final drawing URL."""
    url = clean_url(base_or_full_url)
    path, separator, query = url.partition("?")
    if separator:
        return resolve_drawing_url(path, protocol, model, has_references=has_references) + "?" + query
    if protocol == "gemini":
        return resolve_chat_url(url or DEFAULT_GEMINI_BASE_URL, "gemini", model)
    if protocol == "ark":
        base = url or DEFAULT_ARK_DRAWING_URL
        if base.endswith("/images/generations"):
            return base
        if base.endswith("/v3") or base.endswith("/v1"):
            return f"{base}/images/generations"
        parsed = urllib.parse.urlparse(base)
        if not parsed.path.rstrip("/"):
            return f"{base}/api/v3/images/generations"
        return f"{base}/images/generations"
    if protocol == "siliconflow":
        base = url or DEFAULT_SILICONFLOW_DRAWING_URL
        if base.endswith("/images/generations"):
            return base
        if base.endswith("/v1"):
            return f"{base}/images/generations"
        parsed = urllib.parse.urlparse(base)
        if not parsed.path.rstrip("/"):
            return f"{base}/v1/images/generations"
        return f"{base}/images/generations"

    # OpenAI-compatible drawing endpoint
    base = url or DEFAULT_OPENAI_BASE_URL
    if base.endswith("/images/edits") or base.endswith("/images/generations"):
        # Only auto-switch /generations <-> /edits for official OpenAI host.
        if url_hostname(base) == "api.openai.com":
            root = base.rsplit("/images/", 1)[0]
            return root + ("/images/edits" if has_references else "/images/generations")
        return base
    parsed = urllib.parse.urlparse(base)
    path = parsed.path.rstrip("/")
    leaf = "/images/edits" if (has_references and url_hostname(base) == "api.openai.com") else "/images/generations"
    if not path:
        return f"{base}/v1{leaf}"
    return f"{base}{leaf}"


def _split_data_uri(uri):
    """Return (media_type, base64_data) from a data:...;base64,... URI."""
    if not isinstance(uri, str) or not uri.startswith("data:") or "," not in uri:
        return "image/png", ""
    header, data = uri.split(",", 1)
    media = header[5:].split(";", 1)[0] or "image/png"
    return media, data


def build_chat_request(
    *,
    protocol,
    base_url,
    api_key,
    model,
    messages,
    max_tokens=2700,
    json_mode=True,
):
    """Return (url, headers, payload) for OpenAI / Anthropic / Gemini chat+vision models."""
    url = resolve_chat_url(base_url, protocol, model)
    limit = int(max_tokens) if max_tokens else 2700

    if protocol == "anthropic":
        headers = {
            "x-api-key": api_key,
            "anthropic-version": "2023-06-01",
            "Content-Type": "application/json",
        }
        system_parts = []
        converted = []
        for item in messages:
            role = item.get("role", "user")
            content = item.get("content", "")
            if role == "system":
                if isinstance(content, str) and content.strip():
                    system_parts.append(content)
                continue
            if isinstance(content, str):
                blocks = [{"type": "text", "text": content}]
            else:
                blocks = []
                for part in content:
                    if part.get("type") == "text":
                        blocks.append({"type": "text", "text": part["text"]})
                    elif part.get("type") == "image_url":
                        media, b64 = _split_data_uri(part.get("image_url", {}).get("url", ""))
                        if b64:
                            blocks.append({
                                "type": "image",
                                "source": {"type": "base64", "media_type": media, "data": b64},
                            })
            converted.append({"role": role, "content": blocks})
        payload = {
            "model": model,
            "max_tokens": limit,
            "temperature": 0,
            "messages": converted,
        }
        if system_parts:
            payload["system"] = "\n\n".join(system_parts)
        return url, headers, payload

    if protocol == "gemini":
        headers = {
            "x-goog-api-key": api_key,
            "Content-Type": "application/json",
        }
        system_parts = []
        contents = []
        for item in messages:
            role = item.get("role", "user")
            content = item.get("content", "")
            if role == "system":
                if isinstance(content, str) and content.strip():
                    system_parts.append({"text": content})
                continue
            parts = []
            if isinstance(content, str):
                parts.append({"text": content})
            else:
                for part in content:
                    if part.get("type") == "text":
                        parts.append({"text": part["text"]})
                    elif part.get("type") == "image_url":
                        media, b64 = _split_data_uri(part.get("image_url", {}).get("url", ""))
                        if b64:
                            parts.append({"inlineData": {"mimeType": media, "data": b64}})
            contents.append({"role": "model" if role == "assistant" else "user", "parts": parts})
        gen_cfg = {"temperature": 0, "maxOutputTokens": limit}
        if json_mode:
            gen_cfg["responseMimeType"] = "application/json"
        payload = {"contents": contents, "generationConfig": gen_cfg}
        if system_parts:
            payload["systemInstruction"] = {"parts": system_parts}
        return url, headers, payload

    # OpenAI-compatible default
    headers = {
        "Authorization": "Bearer " + api_key,
        "Content-Type": "application/json",
    }
    is_official_openai = url_hostname(url) == "api.openai.com"
    payload = {"model": model, "messages": messages}
    if is_official_openai:
        payload["max_completion_tokens"] = limit
        if json_mode:
            payload["response_format"] = {"type": "json_object"}
    else:
        payload["temperature"] = 0
        payload["max_tokens"] = limit
        if url_hostname(url) in SILICONFLOW_HOSTS and model in SILICONFLOW_THINKING_MODELS:
            payload["enable_thinking"] = False
            if json_mode:
                payload["response_format"] = {"type": "json_object"}
        elif json_mode and url_hostname(url) not in SILICONFLOW_HOSTS:
            payload["response_format"] = {"type": "json_object"}
    return url, headers, payload


def parse_chat_response(protocol, reply):
    """Extract text string from OpenAI / Anthropic / Gemini JSON response envelope."""
    if not isinstance(reply, dict):
        raise AdapterError("文字或视觉模型的回复不是有效 JSON 对象。")
    if protocol == "anthropic":
        blocks = reply.get("content")
        if isinstance(blocks, list):
            texts = [b.get("text", "") for b in blocks if isinstance(b, dict) and b.get("type") == "text"]
            joined = "".join(texts).strip()
            if joined:
                return joined
        raise AdapterError("Anthropic 接口返回内容中未找到文本。")
    if protocol == "gemini":
        for parts in _gemini_candidates(reply):
            joined = "".join(p["text"] for p in parts if isinstance(p.get("text"), str)).strip()
            if joined:
                return joined
        raise AdapterError("Gemini 接口返回内容中未找到文本。")
    # OpenAI-compatible
    choices = reply.get("choices")
    if isinstance(choices, list) and choices:
        msg = choices[0].get("message", {})
        content = msg.get("content")
        if isinstance(content, str):
            return content
        if isinstance(content, list):
            texts = [p.get("text", "") for p in content if isinstance(p, dict) and isinstance(p.get("text"), str)]
            if texts:
                return "".join(texts)
    raise AdapterError("文字或视觉模型的回复无法读取。")


def build_gemini_drawing_request(*, base_url, api_key, model, prompt, references=()):
    """Build a native Gemini :generateContent image-generation request."""
    url = resolve_drawing_url(base_url, "gemini", model, has_references=bool(references))
    headers = {
        "x-goog-api-key": api_key,
        "Content-Type": "application/json",
    }
    parts = []
    for ref in references:
        media, b64 = _split_data_uri(ref)
        if b64:
            parts.append({"inlineData": {"mimeType": media, "data": b64}})
    parts.append({"text": prompt})
    payload = {
        "contents": [{"role": "user", "parts": parts}],
        "generationConfig": {"responseModalities": ["TEXT", "IMAGE"]},
    }
    return url, headers, payload


def extract_gemini_image(reply):
    """Extract base64 image data from a Gemini generateContent response, or None."""
    for parts in _gemini_candidates(reply):
        for part in parts:
            inline = part.get("inlineData") or part.get("inline_data")
            if isinstance(inline, dict) and isinstance(inline.get("data"), str) and inline["data"]:
                return inline["data"]
    return None


def _gemini_candidates(reply):
    candidates = reply.get("candidates") if isinstance(reply, dict) else None
    for candidate in candidates if isinstance(candidates, list) else ():
        content = candidate.get("content") if isinstance(candidate, dict) else None
        parts = content.get("parts") if isinstance(content, dict) else None
        if isinstance(parts, list):
            yield [p for p in parts if isinstance(p, dict) and not p.get("thought")]


def resolve_role_configs(
    settings,
    *,
    default_drawing_url=DEFAULT_SILICONFLOW_DRAWING_URL,
    default_review_model="deepseek-ai/DeepSeek-V4.1-Flash",
    ark_models=(),
    ark_api=DEFAULT_ARK_DRAWING_URL,
    openai_model="gpt-image-2.5-sunburst",
    openai_api=DEFAULT_OPENAI_BASE_URL,
    openai_vision_model="gpt-5.4-mini",
    libtv_model="libtv-seedream-5.5",
):
    """Resolve effective (drawing, planner, coordinator) endpoint/key/model/protocol triples.

    100% backward compatible with legacy config.json containing only api_url/model/api_key/ark_api_key/openai_api_key.
    """
    data = settings if isinstance(settings, dict) else {}
    legacy_url = clean_url(data.get("api_url")) or default_drawing_url

    def legacy_key(url, sources):
        origin = url_origin(url)
        for source, field in sources:
            if origin == url_origin(source) and data.get(field):
                return data[field].strip()
        return ""

    # 1. Drawing role
    selected_model = (data.get("model") or "").strip()
    custom_drawing_model = (data.get("drawing_model") or "").strip()
    effective_drawing_model = custom_drawing_model or ("" if selected_model == "custom" else selected_model)
    drawing_url = clean_url(data.get("drawing_api_url") or "")
    preset_endpoint = selected_model in (*ark_models, openai_model, libtv_model)
    drawing_proto = detect_drawing_protocol(
        drawing_url or ("" if preset_endpoint else legacy_url),
        effective_drawing_model if selected_model == "custom" else selected_model,
        data.get("drawing_protocol", "auto"),
        ark_models=ark_models,
        openai_model=openai_model,
        libtv_model=libtv_model,
    )
    if not drawing_url:
        if drawing_proto == "ark":
            drawing_url = ark_api
        elif drawing_proto == "openai":
            drawing_url = (legacy_url if selected_model != openai_model and legacy_url and
                           detect_drawing_protocol(legacy_url, "") == "openai" else openai_api)
        elif drawing_proto == "gemini":
            drawing_url = DEFAULT_GEMINI_BASE_URL
        else:
            drawing_url = legacy_url

    drawing_key = (data.get("drawing_api_key") or "").strip()
    if not drawing_key:
        drawing_key = legacy_key(drawing_url, ((ark_api, "ark_api_key"), (openai_api, "openai_api_key"),
                                              (legacy_url, "api_key")))

    drawing = {
        "protocol": drawing_proto,
        "api_url": drawing_url,
        "api_key": drawing_key,
        "model": effective_drawing_model,
        "image_result_path": (data.get("image_result_path") or "").strip(),
    }

    # 2. Planner / Vision role
    planner_url = clean_url(data.get("planner_api_url") or "")
    planner_key = (data.get("planner_api_key") or "").strip()
    planner_protocol = (data.get("planner_protocol") or "auto").strip().lower()
    if not planner_url:
        if planner_protocol in NATIVE_CHAT_BASES:
            planner_url = NATIVE_CHAT_BASES[planner_protocol]
        elif planner_key and planner_protocol == "openai" and url_hostname(legacy_url).removesuffix(".") in SILICONFLOW_HOSTS:
            planner_url = openai_api
        elif not planner_key and not data.get("api_key") and data.get("openai_api_key"):
            planner_url = openai_api
        else:
            planner_url = legacy_url
    planner_proto = detect_chat_protocol(planner_url, planner_protocol)
    planner_key = planner_key or legacy_key(planner_url, ((legacy_url, "api_key"), (openai_api, "openai_api_key")))
    planner_model = (data.get("review_model") or "").strip() or (
        openai_vision_model if url_origin(planner_url) == url_origin(openai_api) else default_review_model)

    planner = {
        "protocol": planner_proto,
        "api_url": planner_url,
        "api_key": planner_key,
        "model": planner_model,
    }

    # 3. Coordinator role. Only same-origin dispatch may inherit planner credentials.
    coord_proto_cfg = (data.get("coordinator_protocol") or "auto").strip().lower()
    coord_key = (data.get("coordinator_api_key") or "").strip()
    coord_url = clean_url(data.get("coordinator_api_url"))
    if not coord_url:
        if coord_proto_cfg in NATIVE_CHAT_BASES:
            coord_url = NATIVE_CHAT_BASES[coord_proto_cfg]
        elif (coord_key and coord_proto_cfg == "openai" and (
                planner_proto != "openai" or url_hostname(planner_url).removesuffix(".") in SILICONFLOW_HOSTS)):
            coord_url = openai_api
        else:
            coord_url = planner_url
    if not coord_key and url_origin(coord_url) == url_origin(planner_url):
        coord_key = planner_key
    coord_model = (data.get("coordinator_model") or "").strip() or planner["model"]
    if coord_proto_cfg == "auto" and not (data.get("coordinator_api_url") or "").strip():
        coord_proto = planner["protocol"]
    else:
        coord_proto = detect_chat_protocol(coord_url, coord_proto_cfg)

    coordinator = {
        "protocol": coord_proto,
        "api_url": coord_url,
        "api_key": coord_key,
        "model": coord_model,
        "inherited": not any((
            (data.get("coordinator_model") or "").strip(),
            (data.get("coordinator_api_url") or "").strip(),
            (data.get("coordinator_api_key") or "").strip(),
            coord_proto_cfg not in ("", "auto"),
        )),
    }

    return {"drawing": drawing, "planner": planner, "coordinator": coordinator}
