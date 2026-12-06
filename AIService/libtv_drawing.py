"""Draw sprite sheets on a dedicated canvas using the official LibTV CLI."""
import json
import os
from pathlib import Path
import re
import subprocess
from tempfile import TemporaryDirectory
from threading import Thread
from urllib.parse import parse_qs, urlsplit


MODEL_ID = "libtv-seedream-5.5"
MODEL_NAME = "Seedream 5.5"
CANVAS_NAME = "AI 精灵测试台"
OPTIONS = {"label": "LibTV · Seedream 5.5", "min_references": 0, "max_references": 3, "supports_seed": False}
IMAGE_EXTENSIONS = {".png", ".jpg", ".jpeg", ".webp"}


class LibTVError(ValueError):
    pass


class LibTVTemporaryError(LibTVError):
    """The CLI lost contact with the provider or the provider is temporarily busy."""


class LibTVPreparationError(LibTVTemporaryError):
    """No paid generation has been submitted yet."""


def configured(directory):
    return (directory / "libtv.exe").is_file() and (directory / "credentials.json").is_file()


def cli_options(directory):
    binary = directory / "libtv.exe"
    if not binary.is_file():
        raise LibTVError("测试台找不到 LibTV CLI。")
    environment = dict(os.environ, LIBTV_CONFIG_DIR=str(directory.resolve()))
    environment.pop("LIBTV_TOKEN", None)
    return str(binary.resolve()), environment


class Login:
    def __init__(self, directory):
        binary, environment = cli_options(directory)
        try:
            self.process = subprocess.Popen(
                [binary, "login", "web"], cwd=directory, env=environment,
                stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.PIPE,
                encoding="utf-8", errors="replace", creationflags=subprocess.CREATE_NO_WINDOW,
            )
        except OSError as error:
            raise LibTVError("无法启动 LibTV 登录。") from error
        self.url = None
        Thread(target=self.read_login_url, daemon=True).start()

    def read_login_url(self):
        with self.process.stderr as lines:
            for line in lines:
                candidate = line.strip()
                if not candidate.startswith("https://www.liblib.tv/"):
                    continue
                query = parse_qs(urlsplit(candidate).query)
                if set(query) == {"callback_url"} and query["callback_url"][0].startswith("http://127.0.0.1:"):
                    self.url = candidate

    def poll(self):
        return self.process.poll()


def command(directory, arguments, step, timeout=60):
    binary, environment = cli_options(directory)
    try:
        completed = subprocess.run(
            [binary, *arguments], cwd=directory, env=environment, stdin=subprocess.DEVNULL,
            capture_output=True, encoding="utf-8", errors="replace", timeout=timeout,
            creationflags=subprocess.CREATE_NO_WINDOW,
        )
    except subprocess.TimeoutExpired as error:
        raise LibTVTemporaryError(f"LibTV {step}超时，请在画布查看进度。") from error
    except OSError as error:
        raise LibTVError(f"无法启动 LibTV CLI 完成{step}。") from error
    if completed.returncode:
        log = (completed.stderr + completed.stdout).lower()
        if any(word in log for word in ("401", "unauthorized", "未登录", "重新登录")):
            raise LibTVError("LibTV 登录已失效，请在测试台重新连接。")
        if any(word in log for word in ("积分不足", "余额不足", "insufficient credit", "insufficient balance")):
            raise LibTVError("LibTV 当前账户积分不足。")
        if "403" in log or "forbidden" in log:
            raise LibTVError("LibTV 拒绝访问，请检查画布或模型权限。")
        if re.search(r"\b(408|429|500|502|503|504|52[0-4])\b", log) or any(word in log for word in
                ("timed out", "connection reset", "connection refused", "rate limit", "断开连接")):
            raise LibTVTemporaryError(f"LibTV {step}暂时不可用。")
        if "入边组合校验失败" in log:
            raise LibTVError("LibTV 拒绝了参考图连线，请检查模型的图生图设置。")
        raise LibTVError(f"LibTV {step}失败，请检查 LibTV 画布或账户状态。")
    return completed.stdout


def find_canvas(directory):
    result = command(directory, ["project", "list", "--name", CANVAS_NAME, "--page-size", "20"], "查找画布")
    try:
        projects = json.loads(result)["projectMetaList"]
        return next((item["uuid"] for item in projects if item.get("name") == CANVAS_NAME
                     and isinstance(item.get("uuid"), str) and item["uuid"]), None)
    except (ValueError, KeyError, TypeError, AttributeError) as error:
        raise LibTVError("无法读取 LibTV 画布列表。") from error


def canvas_id(directory):
    saved = directory / "sprite-lab-canvas.txt"
    if saved.is_file():
        return saved.read_text(encoding="utf-8").strip()
    project = find_canvas(directory)
    if project is None:
        command(directory, ["project", "create", CANVAS_NAME], "创建画布")
        project = find_canvas(directory)
    if project is None:
        raise LibTVError("LibTV 画布已创建，但列表暂未显示。请稍后重试。")
    temporary = saved.with_suffix(".tmp")
    temporary.write_text(project, encoding="utf-8")
    temporary.replace(saved)
    return project


def draw(directory, folder, record, *, maximum_bytes, on_canvas=None, retry_wait=None):
    import msvcrt

    # The game and lab run in different Python processes and share this canvas.
    with (directory / "canvas-drawing.lock").open("a+b") as lock:
        lock.seek(0)
        try:
            msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
        except OSError as error:
            raise LibTVPreparationError("LibTV 正在生成另一个精灵，请等它完成后重试。") from error
        return draw_on_canvas(directory, folder, record, maximum_bytes, on_canvas, retry_wait)


def prepare_node(directory, folder, record, on_canvas):
    project = canvas_id(directory)
    if on_canvas:
        on_canvas(project)
    section = ["--project", project]
    run_id = record["id"][:12]
    links = []
    for index, reference in enumerate(record["references"], 1):
        title = f"{run_id} 参考图 {index}"
        command(directory, ["upload", title, *section, "--type", "image",
                            "--resource", str((folder / reference["file"]).resolve())], "上传参考图")
        links.extend(["--left", title])
    node = f"{run_id} 精灵表"
    input_mode = ["--set", "modeType=image2image"] if links else []
    # Pass the prompt as one argument, including when it begins with a hyphen.
    command(directory, ["node", "create", node, *section, "--type", "image",
                        "--prompt=" + record["prompt"], "--set", "model=" + MODEL_NAME,
                        "--set", "ratio=4:3", "--set", "quality=2K", "--set", "count=1",
                        "--set", "background=transparent", *input_mode, *links], "创建生成节点")
    return node, section


def draw_on_canvas(directory, folder, record, maximum_bytes, on_canvas, retry_wait=None):
    try:
        node, section = prepare_node(directory, folder, record, on_canvas)
    except LibTVTemporaryError as error:
        raise LibTVPreparationError(str(error)) from error
    try:
        command(directory, ["node", node, *section, "--run"], "生成精灵表", timeout=300)
    except LibTVTemporaryError:
        if retry_wait is None:
            raise
        # The provider may already have billed this node. Retrieve its existing output.
        retry_wait("查询原生成节点")
    with TemporaryDirectory(dir=folder) as output:
        args = ["download", "--node", node, *section, "--out", output, "--without-ai-watermark"]
        try:
            command(directory, args, "下载精灵表")
        except LibTVTemporaryError:
            if retry_wait is None:
                raise
            retry_wait("下载原节点图片")
            command(directory, args, "下载精灵表")
        files = [file for file in Path(output).iterdir() if file.is_file() and file.suffix.lower() in IMAGE_EXTENSIONS]
        if len(files) != 1:
            raise LibTVError("LibTV 没有返回单张图片，请在画布查看结果。")
        if files[0].stat().st_size > maximum_bytes:
            raise LibTVError("LibTV 返回的图片过大。")
        return files[0].read_bytes()
