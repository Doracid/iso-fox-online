"use strict";

const element = (id) => document.getElementById(id);
const promptInput = element("prompt");
const descriptionInput = element("character-description");
const modelInput = element("model");
const seedInput = element("seed");
const filesInput = element("reference-files");
const sheetInput = element("sheet-file");
const importButton = element("import-sheet");
const generate = element("generate");
const viewButtons = [...document.querySelectorAll("[data-view]")];
const modeButtons = [...document.querySelectorAll("[data-moving]")];
const formatDate = new Intl.DateTimeFormat("zh-CN", {
  month: "2-digit", day: "2-digit", hour: "2-digit", minute: "2-digit"
});
const directionLabels = [
  ["↓", "向下"], ["↘", "右下"], ["→", "向右"], ["↗", "右上"],
  ["↑", "向上"], ["↖", "左上"], ["←", "向左"], ["↙", "左下"]
];

const state = {
  options: null, references: [], record: null, runs: [], active: null, submitting: false,
  view: "raw", facing: 0, moving: false, animationStarted: performance.now(),
};

const preview = element("preview");
const context = preview.getContext("2d");
const atlas = new Image();
let previewFrame = null;
let polling = false;
let frameScheduler;

function runPath(id, file = "") {
  return `/api/runs/${id}${file ? "/" + encodeURIComponent(file) : ""}`;
}

async function api(path, options) {
  const response = await fetch(path, options);
  const result = await response.json();
  if (!response.ok) {
    const error = new Error(result.error || "测试台请求失败。");
    error.active = result.active;
    throw error;
  }
  return result;
}

function message(text = "") {
  const node = element("form-message");
  node.textContent = text;
  node.hidden = !text;
}

function selectedModel() {
  return state.options?.models.find((model) => model.id === modelInput.value);
}

function renderSubmit() {
  const model = selectedModel();
  const libtv = model?.login === "libtv";
  if (model) element("connection").textContent = model.configured ? "本地已配置" : libtv ? "等待 LibTV 登录" : "需要配置 API Key";
  element("libtv-settings").hidden = !libtv;
  element("libtv-login").textContent = model?.configured ? "重新连接 LibTV" : "连接 LibTV";
  element("billing").textContent = libtv ? "参考图会上传到 LibTV。每次点击生成一张图，使用当前 LibTV 账户积分。"
    : "每次点击提交一次绘图，使用所选平台的 API 额度。";
  const usesSeed = model?.supports_seed !== false;
  element("seed-field").hidden = !usesSeed;
  seedInput.disabled = !usesSeed;
  const marker = state.options?.role_marker;
  const needsDescription = Boolean(marker && promptInput.value.includes(marker));
  descriptionInput.disabled = !needsDescription;
  descriptionInput.required = needsDescription;
  generate.disabled = !model?.configured || state.submitting || Boolean(state.active)
    || !promptInput.value.trim() || !model || state.references.length < model.min_references
    || state.references.length > model.max_references || (needsDescription && !descriptionInput.value.trim());
  generate.textContent = state.active || state.submitting ? "正在生成…" : "开始生成";
}

function restoreFox() {
  state.references = [{ builtin: "fox", name: "原版狐狸图", url: "/assets/fox-reference.png" }];
  message();
  renderReferences();
}

function restoreNeutral() {
  state.references = [{ builtin: "neutral", name: "30 格中性占位图", url: "/assets/neutral-reference.png" }];
  message();
  renderReferences();
}

function renderReferences() {
  const box = element("references");
  const model = selectedModel();
  const maximum = model?.max_references ?? 3;
  box.replaceChildren();
  element("ref-count").textContent = `${state.references.length}/${maximum}`;
  const tooMany = state.references.length > maximum;
  const text = element("reference-hint");
  text.classList.toggle("error", tooMany);
  text.textContent = tooMany ? `${model.label} 最多带 ${maximum} 张，请移除多余参考图。`
    : `${model?.min_references ?? 1}–${maximum} 张 PNG、JPG 或 WebP，每张最多 5 MB。`;
  state.references.forEach((reference, index) => {
    const card = document.createElement("div");
    card.className = "ref";
    const image = document.createElement("img");
    image.src = reference.url || reference.data;
    image.alt = reference.name;
    const caption = document.createElement("div");
    caption.className = "ref-caption";
    const name = document.createElement("span");
    name.textContent = `${index + 1}. ${reference.name}`;
    name.title = reference.name;
    const remove = document.createElement("button");
    remove.type = "button";
    remove.className = "text-button";
    remove.textContent = "移除";
    remove.setAttribute("aria-label", `移除${reference.name}`);
    remove.addEventListener("click", () => {
      state.references.splice(index, 1);
      renderReferences();
    });
    caption.append(name, remove);
    card.append(image, caption);
    box.append(card);
  });
  if (state.references.length < maximum) {
    const upload = document.createElement("button");
    upload.type = "button";
    upload.className = "upload";
    upload.textContent = "+ 添加参考图";
    upload.addEventListener("click", () => filesInput.click());
    box.append(upload);
  }
  renderSubmit();
}

function fileData(file) {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(reader.result);
    reader.onerror = () => reject(new Error("无法读取参考图。"));
    reader.readAsDataURL(file);
  });
}

async function loadFiles() {
  const files = [...filesInput.files];
  filesInput.value = "";
  if (!files.length) return;
  const maximum = selectedModel()?.max_references ?? 3;
  if (state.references.length + files.length > maximum) {
    message(`当前模型最多带 ${maximum} 张参考图。`);
    return;
  }
  const maxBytes = (state.options?.max_reference_mb || 5) * 1024 * 1024;
  if (files.some((file) => file.size > maxBytes || !/^image\/(png|jpeg|webp)$/.test(file.type))) {
    message("请选择 PNG、JPG 或 WebP 图片，每张最多 5 MB。");
    return;
  }
  try {
    const added = await Promise.all(files.map(async (file) => ({ name: file.name, data: await fileData(file) })));
    if (state.references.length + added.length > (selectedModel()?.max_references ?? 3)) {
      throw new Error("参考图数量超出当前模型的上限。");
    }
    state.references.push(...added);
    message();
    renderReferences();
  } catch (error) {
    message(error.message);
  }
}

function setSelected(button, selected) {
  button.classList.toggle("selected", selected);
  button.setAttribute("aria-pressed", String(selected));
}

function selectView(view) {
  state.view = view;
  state.animationStarted = performance.now();
  previewFrame = null;
  renderResult();
}

function statusFor(record) {
  if (record.status === "running") return record.source ? "切图中" : "正在生成";
  if (record.status === "failed") return "生成失败";
  if (record.format_status === "passed") return "30 格格式通过";
  return "已有原图 · 切图未通过";
}

function renderResult() {
  const record = state.record;
  const canAnimate = Boolean(record?.atlas);
  const hasRaw = Boolean(record?.source);
  const status = element("result-status");
  const resultDetail = element("result-detail");
  const restore = element("restore-settings");
  const canvasLink = element("libtv-canvas");
  const download = element("download");
  const sheet = element("sheet-wrap");
  const image = element("result-image");
  status.textContent = record ? statusFor(record) : "尚未生成";
  const error = record?.status === "failed" || record?.format_status === "failed";
  status.classList.toggle("error", error);
  resultDetail.classList.toggle("error", error);
  restore.hidden = !record || Boolean(record.filename);
  canvasLink.hidden = !record?.libtv_project;
  if (record?.libtv_project) canvasLink.href = `https://www.liblib.tv/canvas?projectId=${encodeURIComponent(record.libtv_project)}`;
  download.hidden = !hasRaw;
  if (!canAnimate) state.view = "raw";
  for (const button of viewButtons) {
    if (button.dataset.view === "raw") button.textContent = record?.filename ? "导入原图" : "模型原图";
    button.disabled = button.dataset.view !== "raw" && !canAnimate;
    setSelected(button, button.dataset.view === state.view);
  }

  const motion = state.view === "motion";
  const picture = !motion && (state.view === "raw" ? hasRaw : canAnimate);
  element("motion").hidden = !motion;
  sheet.hidden = !picture;
  element("empty").hidden = motion || picture;
  element("grid-label").hidden = motion;
  element("sheet-grid").hidden = !picture || !element("grid").checked;
  if (picture) {
    const file = state.view === "raw" ? record.source : record.atlas;
    const path = runPath(record.id, file);
    if (image.getAttribute("src") !== path) {
      image.src = path;
      image.alt = state.view === "raw" ? "精灵表原图" : "供游戏读取的 30 帧透明图集";
    }
    sheet.href = path;
    download.href = path + "?download";
    download.textContent = state.view === "raw" ? "下载原图" : "下载图集";
    download.hidden = false;
  } else if (motion && canAnimate) {
    download.href = runPath(record.id, record.atlas) + "?download";
    download.textContent = "下载图集";
    download.hidden = false;
    const path = runPath(record.id, record.atlas);
    if (atlas.getAttribute("src") !== path) {
      atlas.src = path;
      previewFrame = null;
    }
  }

  const hasError = record?.error || record?.format_error;
  resultDetail.textContent = hasError || (
    record?.status === "running" ? (record.libtv_project ? "LibTV 正在处理，原图返回后会显示在这里。" : "绘图返回后，原图会先显示在这里。") :
    state.view === "atlas" ? "312 × 260 · 每格 52 × 52" :
    motion ? `朝向${directionLabels[state.facing][1]} · ${state.moving ? "四帧移动" : "两帧待机"}` :
    hasRaw ? `${record.width} × ${record.height} · 点击图片查看原尺寸` :
    "原图可打开查看原尺寸。"
  );
  element("empty-message").textContent = record?.status === "failed" ? "这次请求没有返回可查看的图片"
    : record?.status === "running" ? "等待绘图模型返回" : "模型原图会显示在这里";
}

function animate(time) {
  frameScheduler = requestAnimationFrame(animate);
  if (state.view !== "motion" || !atlas.complete || !atlas.naturalWidth) return;
  const elapsed = (time - state.animationStarted) / 1000;
  const count = state.moving ? 4 : 2;
  const column = Math.floor(elapsed * (state.moving ? 11 : 2.5)) % count + (state.moving ? 2 : 0);
  const flip = state.facing > 4;
  const row = flip ? 8 - state.facing : state.facing;
  const token = `${row}/${column}/${flip}`;
  if (previewFrame === token) return;
  previewFrame = token;
  context.clearRect(0, 0, 208, 208);
  context.imageSmoothingEnabled = false;
  context.save();
  if (flip) {
    context.translate(208, 0);
    context.scale(-1, 1);
  }
  context.drawImage(atlas, 52 * column, 52 * row, 52, 52, 0, 0, 208, 208);
  context.restore();
}

function setAnimation() {
  state.animationStarted = performance.now();
  previewFrame = null;
  for (const [index, button] of [...element("facings").children].entries()) {
    setSelected(button, index === state.facing);
  }
  for (const button of modeButtons) setSelected(button, button.dataset.moving === String(state.moving));
  renderResult();
}

function renderHistory() {
  const box = element("history");
  box.replaceChildren();
  element("history-empty").hidden = Boolean(state.runs.length);
  element("history-count").textContent = state.runs.length ? `最近 ${state.runs.length} 次` : "";
  for (const record of state.runs) {
    const row = document.createElement("button");
    row.type = "button";
    row.className = "history-row";
    if (record.id === state.record?.id) row.classList.add("current");
    const thumb = document.createElement(record.source ? "img" : "span");
    if (record.source) {
      thumb.src = runPath(record.id, record.source);
      thumb.alt = "";
      thumb.loading = "lazy";
    } else {
      thumb.className = "history-thumb";
    }
    const info = document.createElement("span");
    const title = document.createElement("b");
    title.textContent = record.filename || record.prompt.split(/\r?\n/).find((line) => line.trim()) || "未命名测试";
    const details = document.createElement("span");
    details.className = "hint";
    details.textContent = formatDate.format(new Date(record.created)) + " · "
      + (record.filename ? "本地导入" : state.options?.models.find((model) => model.id === record.model)?.label || record.model)
      + (record.seed == null ? "" : ` · 种子 ${record.seed}`);
    info.append(title, details);
    const tag = document.createElement("span");
    tag.className = "tag";
    tag.textContent = statusFor(record);
    row.append(thumb, info, tag);
    row.addEventListener("click", () => {
      state.record = record;
      selectView("raw");
      renderHistory();
    });
    box.append(row);
  }
}

async function refreshHistory() {
  const {runs, active} = await api("/api/runs");
  state.runs = runs;
  state.active = active;
  const selected = state.record?.id || active;
  state.record = runs.find((record) => record.id === selected) || state.record || runs[0] || null;
  renderHistory();
  renderResult();
  renderSubmit();
}

async function importSheet() {
  const file = sheetInput.files[0];
  sheetInput.value = "";
  if (!file) return;
  const feedback = element("import-message");
  feedback.hidden = true;
  importButton.disabled = true;
  importButton.textContent = "正在导入…";
  try {
    const record = await api(`/api/import?name=${encodeURIComponent(file.name)}`, {method: "POST", body: file});
    state.record = record;
    state.runs = [record, ...state.runs.filter((run) => run.id !== record.id)].slice(0, 40);
    selectView("raw");
    renderHistory();
  } catch (error) {
    feedback.textContent = error.message;
    feedback.hidden = false;
  } finally {
    importButton.disabled = false;
    importButton.textContent = "导入已有精灵图";
  }
}

async function watchRun(runId) {
  if (polling) return;
  polling = true;
  while (state.active === runId) {
    await new Promise((resolve) => setTimeout(resolve, 1200));
    try {
      const record = await api(runPath(runId));
      message();
      if (state.record?.id === runId) {
        state.record = record;
        renderResult();
      }
      if (record.status !== "running") {
        state.active = null;
        await refreshHistory();
        break;
      }
    } catch (error) {
      message("暂时无法读取进度，正在重新连接测试台。");
    }
  }
  polling = false;
  renderSubmit();
}

async function submit(event) {
  event.preventDefault();
  if (generate.disabled) return;
  state.submitting = true;
  renderSubmit();
  message();
  try {
    const references = state.references.map(({ builtin, name, data }) => builtin ? {builtin} : {name, data});
    const body = { model: modelInput.value, prompt: promptInput.value, character_description: descriptionInput.value,
      seed: seedInput.disabled || seedInput.value === "" ? null : Number(seedInput.value), references };
    const record = await api("/api/runs", {
      method: "POST", headers: {"Content-Type": "application/json"}, body: JSON.stringify(body),
    });
    state.active = record.id;
    state.record = record;
    state.runs = [record, ...state.runs];
    selectView("raw");
    renderHistory();
    watchRun(record.id);
  } catch (error) {
    message(error.message);
    if (error.active) {
      state.active = error.active;
      watchRun(error.active);
    }
  } finally {
    state.submitting = false;
    renderSubmit();
  }
}

async function restoreSettings() {
  const record = state.record;
  if (!record || record.filename) return;
  const button = element("restore-settings");
  button.disabled = true;
  message();
  try {
    const restored = await Promise.all(record.references.map(async (reference) => {
      const response = await fetch(runPath(record.id, reference.file));
      if (!response.ok) throw new Error("测试记录中的参考图无法读取。");
      return {name: reference.name, data: await fileData(await response.blob())};
    }));
    promptInput.value = record.prompt_template ?? record.prompt;
    descriptionInput.value = record.character_description ?? "";
    seedInput.value = record.seed ?? "";
    if (state.options.models.some((model) => model.id === record.model)) modelInput.value = record.model;
    state.references = restored;
    renderReferences();
    promptInput.focus();
  } catch (error) {
    message(error.message);
  } finally {
    button.disabled = false;
  }
}

async function connect() {
  restoreNeutral();
  try {
    state.options = await api("/api/options");
    element("connection").textContent = state.options.configured ? "本地已配置" : "需要配置 API Key";
    modelInput.replaceChildren(...state.options.models.map((model) => new Option(model.label, model.id)));
    if (state.options.models.some((model) => model.id === state.options.model)) modelInput.value = state.options.model;
    if (new URLSearchParams(location.search).get("provider") === "libtv") {
      const libtv = state.options.models.find((model) => model.login === "libtv");
      if (libtv) modelInput.value = libtv.id;
    }
    renderReferences();
    promptInput.value = state.options.prompt;
    await refreshHistory();
    if (state.active) watchRun(state.active);
  } catch (error) {
    element("connection").textContent = "连接失败";
    message(error.message || "无法连接本地测试台。");
  } finally {
    renderSubmit();
  }
}

async function loginLibTV() {
  const button = element("libtv-login");
  const notice = element("libtv-notice");
  const authorize = element("libtv-authorize");
  button.disabled = true;
  notice.textContent = "正在准备 LibTV 授权…";
  try {
    await api("/api/libtv/login", {method: "POST"});
    const deadline = Date.now() + 180000;
    while (Date.now() < deadline) {
      const {status, url} = await api("/api/libtv/login");
      if (status === "pending") {
        if (url && authorize.hidden) {
          authorize.href = url;
          authorize.hidden = false;
          notice.textContent = "等待授权";
        }
        await new Promise((resolve) => setTimeout(resolve, 2000));
        continue;
      }
      if (status !== "ready") throw new Error("LibTV 登录未完成，请重新连接。");
      state.options = await api("/api/options");
      notice.textContent = "LibTV 已连接。";
      renderSubmit();
      return;
    }
    notice.textContent = "等待授权超时。完成授权后可刷新测试台。";
  } catch (error) {
    notice.textContent = error.message;
  } finally {
    authorize.hidden = true;
    button.disabled = false;
  }
}

element("studio").addEventListener("submit", submit);
element("libtv-login").addEventListener("click", loginLibTV);
promptInput.addEventListener("input", renderSubmit);
descriptionInput.addEventListener("input", renderSubmit);
modelInput.addEventListener("change", () => {
  message();
  renderReferences();
});
filesInput.addEventListener("change", loadFiles);
importButton.addEventListener("click", () => sheetInput.click());
sheetInput.addEventListener("change", importSheet);
element("reset-refs").addEventListener("click", restoreNeutral);
element("fox-ref").addEventListener("click", restoreFox);
element("reset-prompt").addEventListener("click", () => {
  if (state.options) promptInput.value = state.options.prompt;
  renderSubmit();
});
element("grid").addEventListener("change", renderResult);
element("restore-settings").addEventListener("click", restoreSettings);
viewButtons.forEach((button) => button.addEventListener("click", () => selectView(button.dataset.view)));
modeButtons.forEach((button) => button.addEventListener("click", () => {
  state.moving = button.dataset.moving === "true";
  setAnimation();
}));
directionLabels.forEach(([symbol, label], index) => {
  const button = document.createElement("button");
  button.type = "button";
  button.textContent = symbol;
  button.title = label;
  button.setAttribute("aria-label", label);
  button.addEventListener("click", () => {
    state.facing = index;
    setAnimation();
  });
  element("facings").append(button);
});
setAnimation();
frameScheduler = requestAnimationFrame(animate);
window.addEventListener("pagehide", () => cancelAnimationFrame(frameScheduler));
window.addEventListener("pageshow", (event) => {
  if (event.persisted) frameScheduler = requestAnimationFrame(animate);
});
connect();
