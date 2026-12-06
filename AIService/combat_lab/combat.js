const $ = id => document.getElementById(id);
const labels = { queued: "排队中", running: "进行中", ready: "完成", failed: "失败" };
const modes = { demo: "离线演示", lab: "网页 · 真实模型", game: "游戏 · 真实模型", live: "3.1 · 真实模型测试" };
const roles = { system: "系统提示词", user: "用户提示词" };
const workerLabels = {
  coordinator: "协调模型",
  base_art: "30帧底图",
  blueprint: "技能蓝图",
  melee_art: "近战动作",
  ranged_art: "远程动作",
  main: "主流程",
};
const workerOrder = ["coordinator", "base_art", "blueprint", "melee_art", "ranged_art", "main"];
const facingNames = ["向下", "右下", "向右", "右上", "向上", "左上", "向左", "左下"];
let options;
let current;
let selectedStep;
let selectedRun;
let stageShown = "";
let historyShown = "";
let animationFrame = 0;
let submitting = false;
let pollTimer;

function element(tag, className, text) {
  const node = document.createElement(tag);
  if (className) node.className = className;
  if (text !== undefined) node.textContent = text;
  return node;
}

async function api(path, init) {
  const response = await fetch(path, init);
  const body = await response.json();
  if (!response.ok) throw Object.assign(new Error(body.error || "服务暂不可用。"), { status: response.status });
  return body;
}

function errorNotice(id, text) {
  const node = $(id);
  node.hidden = !text;
  node.textContent = text || "";
}

function updateButtons() {
  $("generate").disabled = submitting || !options?.configured;
  $("demo").disabled = submitting || !options;
  $("resume-design").disabled = submitting || !options?.configured;
}

function dateTime(value) {
  return new Date(value).toLocaleString("zh-CN", {
    month: "numeric", day: "numeric", hour: "2-digit", minute: "2-digit"
  });
}

async function historyList() {
  const { runs } = await api("/api/combat/runs");
  const fingerprint = JSON.stringify([runs, selectedRun]);
  if (fingerprint === historyShown) return runs;
  historyShown = fingerprint;
  $("history-empty").hidden = runs.length > 0;
  $("history").replaceChildren(...runs.map(run => {
    const row = element("li");
    const button = element("button");
    button.type = "button";
    if (run.id === selectedRun) button.setAttribute("aria-current", "true");
    button.append(element("strong", "", run.description),
      element("span", "hint", `${modes[run.mode]} · ${labels[run.status]} · ${dateTime(run.created)}`));
    button.addEventListener("click", () => selectRun(run.id, run.status === "running"));
    row.append(button);
    return row;
  }));
  return runs;
}

function block(title) {
  const section = element("section", "block");
  const heading = element("div", "block-head");
  heading.append(element("h4", "", title));
  section.append(heading);
  return section;
}

function codeBlock(title, input) {
  const section = block(title);
  const text = typeof input === "string" ? input : JSON.stringify(input, null, 2);
  const copy = element("button", "quiet", "复制");
  copy.type = "button";
  copy.setAttribute("aria-label", `复制${title}`);
  copy.addEventListener("click", async () => {
    try {
      await navigator.clipboard.writeText(text);
      copy.textContent = "已复制";
    } catch {
      copy.textContent = "请选中文字复制";
    }
  });
  section.firstChild.append(copy);
  section.append(element("pre", "", text));
  return section;
}

function artifactPath(run, file) {
  return `/api/combat/runs/${run.id}/${file}`;
}

function renderArtifacts(run, images) {
  const section = block("参考图与结果图");
  const parent = element("div", "artifacts");
  for (const image of images) {
    const figure = element("figure", "artifact");
    const link = element("a");
    link.href = artifactPath(run, image.file);
    link.target = "_blank";
    link.rel = "noopener";
    const picture = element("img");
    picture.src = link.href;
    picture.alt = image.name;
    link.append(picture);
    figure.append(link, element("figcaption", "", `${image.name} · ${image.size.join(" × ")}`));
    parent.append(figure);
  }
  section.append(parent);
  return section;
}

function preview(run, stage) {
  const section = block("动作循环预览");
  const row = element("div", "playback");
  const canvas = element("canvas");
  canvas.width = canvas.height = 104;
  canvas.setAttribute("aria-label", "精灵动画预览");
  const facing = element("select");
  facingNames.forEach((text, index) => facing.add(new Option(text, index, index === 2, index === 2)));
  const facingLabel = element("label", "", "朝向");
  facingLabel.append(facing);
  row.append(canvas, facingLabel);
  const action = element("select");
  action.add(new Option("待机", "idle"));
  action.add(new Option("移动", "move"));
  if (stage.preview === "movement") {
    const actionLabel = element("label", "", "动作");
    actionLabel.append(action);
    row.append(actionLabel);
  }
  const context = canvas.getContext("2d");
  context.imageSmoothingEnabled = false;
  const atlas = new Image();
  atlas.onload = () => {
    if (!canvas.isConnected) return;
    const draw = time => {
      const index = Number(facing.value);
      const flip = index > 4;
      const sourceRow = flip ? 8 - index : index;
      const tick = Math.floor(time / 175);
      const attack = stage.preview !== "movement";
      const column = attack ? tick % 7 % 5 : action.value === "move" ? 2 + tick % 4 : tick % 2;
      context.clearRect(0, 0, 104, 104);
      context.save();
      if (flip) {
        context.translate(104, 0);
        context.scale(-1, 1);
      }
      context.drawImage(atlas, column * 52, sourceRow * 52, 52, 52, 0, 0, 104, 104);
      context.restore();
      animationFrame = requestAnimationFrame(draw);
    };
    animationFrame = requestAnimationFrame(draw);
  };
  atlas.src = artifactPath(run, stage.images[0].file);
  section.append(row);
  return section;
}

function groundImpactPreview(run, stage) {
  const section = block("落地帧对齐预览");
  const row = element("div", "playback ground-playback");
  const canvas = element("canvas");
  canvas.width = 244;
  canvas.height = 152;
  canvas.setAttribute("aria-label", "角色落地帧、贴地特效和共同命中中心");
  const facing = element("select");
  facingNames.forEach((name, index) => facing.add(new Option(name, index)));
  const label = element("label", "", "朝向");
  label.append(facing);
  row.append(canvas, label);
  section.append(row, element("p", "hint", "十字标记角色地面落点，命中和贴地特效共用该点。"));
  const atlas = new Image();
  const ctx = canvas.getContext("2d");
  const info = stage.groundImpact;
  const draw = () => {
    if (!atlas.naturalWidth) return;
    const direction = Number(facing.value);
    const flipped = direction > 4;
    const col = flipped ? 8 - direction : direction;
    const layoutScale = Math.min(1.42, 106 / (info.pixelsPerUnit * Math.max(info.reach, 1)));
    const size = 52 * layoutScale;
    const radius = info.pixelsPerUnit * info.reach * layoutScale;
    const x = 122, y = 93;
    ctx.clearRect(0, 0, 244, 152);
    ctx.imageSmoothingEnabled = false;
    ctx.save();
    ctx.translate(x, y);
    if (flipped) ctx.scale(-1, 1);
    const effectSize = info.shape === "circle" ? radius * 2 : radius;
    ctx.drawImage(atlas, 5 * 52, col * 52, 52, 52, -effectSize / 2, -effectSize * .275, effectSize, effectSize * .55);
    if (info.shape === "circle") {
      ctx.beginPath();
      ctx.ellipse(0, 0, radius, radius * .55, 0, 0, Math.PI * 2);
      ctx.setLineDash([4, 4]);
      ctx.strokeStyle = "#287282";
      ctx.stroke();
      ctx.setLineDash([]);
    }
    ctx.drawImage(atlas, info.eventFrame * 52, col * 52, 52, 52,
      -size / 2, -(52 - info.pivots[col]) * layoutScale, size, size);
    ctx.strokeStyle = "#193c3c";
    ctx.lineWidth = 2;
    ctx.beginPath();
    ctx.moveTo(-6, 0); ctx.lineTo(6, 0);
    ctx.moveTo(0, -6); ctx.lineTo(0, 6);
    ctx.stroke();
    ctx.restore();
  };
  facing.addEventListener("change", draw);
  atlas.onload = draw;
  atlas.src = artifactPath(run, stage.images[0].file);
  return section;
}

function drawSlowPreview(ctx, now) {
  for (let i = 0; i < 7; i++) {
    const theta = (i + .37) * Math.PI * 2 / 7;
    const t = (now / 900 + i * .369) % 1;
    const x = Math.round(80 + Math.cos(theta) * 65 * .57);
    const y = Math.round(52 + Math.sin(theta) * 36 * .57 + (t - .5) * 36 * .42);
    ctx.globalAlpha = Math.min(1, 5 * Math.min(t, 1 - t));
    ctx.fillStyle = "#124453";
    ctx.fillRect(x - 3, y - 6, 6, 7);
    ctx.fillRect(x - 6, y, 12, 3);
    ctx.fillRect(x - 4, y + 3, 8, 2);
    ctx.fillRect(x - 2, y + 5, 4, 2);
    ctx.fillStyle = "#c4f5f5";
    ctx.fillRect(x - 1, y - 4, 2, 7);
    ctx.fillRect(x - 3, y, 6, 2);
    ctx.fillRect(x - 2, y + 2, 4, 2);
  }
  ctx.globalAlpha = 1;
}

function overlayPreview(run, stage) {
  const section = block("实战特效预览");
  const row = element("div", "playback overlay-playback");
  const base = new Image();
  const art = new Image();
  base.src = artifactPath(run, stage.images[0].file);
  art.src = artifactPath(run, stage.images[1].file);
  const boundary = element("input");
  boundary.type = "checkbox";
  boundary.checked = stage.overlay.kind !== "blast";
  const label = element("label");
  label.append(boundary, document.createTextNode("显示判定范围"));
  const panels = ["共享素材", "叠加角色帧图"].map(title => {
    const group = element("figure");
    const canvas = element("canvas");
    canvas.width = 160;
    canvas.height = 104;
    canvas.setAttribute("aria-label", title);
    group.append(canvas, element("figcaption", "hint", title));
    row.append(group);
    return canvas.getContext("2d");
  });
  if (stage.overlay.radius) row.append(label);
  section.append(row);
  if (stage.overlay.radius) section.append(element("p", "hint",
    `半径 ${stage.overlay.radius} 格 · 持续 ${stage.overlay.duration} 秒 · ${stage.overlay.label}`));
  const area = Boolean(stage.overlay.radius);
  const slow = stage.overlay.kind === "ground";
  const draw = now => {
    if (!section.isConnected) return;
    panels.forEach((ctx, index) => {
      ctx.clearRect(0, 0, 160, 104);
      ctx.imageSmoothingEnabled = false;
      const time = stage.overlay.duration ? (now / 1000) % stage.overlay.duration : 0;
      const fraction = stage.overlay.kind === "wave" ? time / stage.overlay.duration : 1;
      const x = Math.max(2, 65 * fraction);
      const y = Math.max(1, 36 * fraction);
      if (slow) {
        ctx.beginPath();
        ctx.ellipse(80, 52, x, y, 0, 0, Math.PI * 2);
        ctx.fillStyle = "rgba(18, 130, 163, .36)";
        ctx.fill();
      }
      if (index && art.complete && art.naturalWidth) {
        const frame = Math.floor(now / 112) % 4;
        if (area) {
          ctx.save();
          ctx.beginPath();
          ctx.ellipse(80, 52, x, y, 0, 0, Math.PI * 2);
          ctx.clip();
          if (slow) ctx.globalAlpha = .38;
          ctx.drawImage(art, frame * 48, 0, 48, 48, 80 - x, 52 - y, x * 2, y * 2);
          ctx.restore();
        } else ctx.drawImage(art, frame * 48, 0, 48, 48, 47, 31, 66, 66);
      }
      if (slow) drawSlowPreview(ctx, now);
      else if (base.complete && base.naturalWidth) ctx.drawImage(base, 61, area ? 39 : 25, 38, 38);
      if (area && boundary.checked) {
        ctx.beginPath();
        ctx.ellipse(80, 52, x, y, 0, 0, Math.PI * 2);
        ctx.lineWidth = 2;
        ctx.strokeStyle = "#327583";
        ctx.stroke();
      }
    });
    animationFrame = requestAnimationFrame(draw);
  };
  animationFrame = requestAnimationFrame(draw);
  return section;
}

function combatAcceptance(report) {
  const panel = element("section", "block");
  panel.append(element("h4", "", report["通过"] ? "实战验收通过" : "实战验收未通过"));
  panel.append(element("p", "hint", `小狐狸近身实测 ${report["小狐狸静止近身实测 DPS"]} DPS · ${report["本风格的起始 DPS 参考线"]} DPS 起始参考`));
  for (const issue of report["失败原因"]) panel.append(element("p", "error", issue));

  const slots = { melee: "左键", ranged: "右键", mixed: "双键交替", ally: "队友护盾" };
  const movement = { stationary: "静止", strafe: "横移", retreat: "后退" };
  const headers = ["按键", "距离", "走位", "实测 DPS", "理论 DPS", "兑现率", "命中率", "扣血率", "首伤", "平均跳伤", "控制 / 减伤"];
  const table = element("table", "acceptance-table");
  const head = element("thead");
  const header = element("tr");
  for (const label of headers) {
    const cell = element("th", "", label);
    cell.scope = "col";
    header.append(cell);
  }
  head.append(header);
  const rows = element("tbody");
  for (const row of report["场景明细"]) {
    const tr = element("tr");
    const values = [slots[row.slot], `${row.distance.toFixed(2)} 格`, movement[row.motion], row.dps.toFixed(1),
      row.theoreticalDps?.toFixed(1) ?? "—", row.dpsRatio == null ? "—" : `${Math.round(row.dpsRatio * 100)}%`,
      `${Math.round(row.contactRate * 100)}%`, `${Math.round(row.damageRate * 100)}%`,
      row.firstDamageSeconds == null ? "—" : `${row.firstDamageSeconds.toFixed(2)} 秒`,
      row.ticksPerCast.toFixed(1), `${row.controlSeconds.toFixed(2)} 秒 / ${row.preventedDamage.toFixed(1)}`];
    tr.append(...values.map(value => element("td", "", value)));
    rows.append(tr);
  }
  table.append(head, rows);
  const scroller = element("div", "acceptance-scroller");
  scroller.append(table);
  panel.append(scroller);
  return panel;
}

function safeNum(value) {
  return typeof value === "number" && Number.isFinite(value) && value >= 0 ? value : 0;
}

function packLaneIntervals(entries, scale) {
  const rowEnds = [];
  return entries.map(entry => {
    const start = entry.start;
    const end = start + Math.max(entry.dur, scale * 0.025);
    let row = rowEnds.findIndex(lastEnd => lastEnd <= start + 1e-6);
    if (row === -1) {
      row = rowEnds.length;
      rowEnds.push(end);
    } else {
      rowEnds[row] = end;
    }
    return { ...entry, row };
  });
}

function renderParallelTimeline(run, stage) {
  const host = $("parallel-timeline");
  if (!host) return;
  const steps = run.steps || [];
  const hasParallelData = steps.some(s => s.worker || (typeof s.started_offset === "number" && Number.isFinite(s.started_offset)));
  host.hidden = !steps.length || !hasParallelData;
  if (host.hidden) {
    host.replaceChildren();
    return;
  }

  let wallMax = 0;
  let sumElapsed = 0;
  const grouped = new Map();
  steps.forEach((item, arrIdx) => {
    const start = safeNum(item.started_offset);
    const dur = safeNum(item.elapsed);
    wallMax = Math.max(wallMax, start + dur);
    sumElapsed += dur;
    const key = item.worker || "main";
    if (!grouped.has(key)) grouped.set(key, []);
    grouped.get(key).push({ item, arrIdx, start, dur });
  });
  const scale = Math.max(wallMax, 0.05);
  const head = element("div", "worker-lanes-head");
  const title = element("strong", "", "并行子 Agent 时间线");
  const summaryText = wallMax > 0
    ? `总耗时 ${wallMax.toFixed(2)}s（各路累计 ${sumElapsed.toFixed(2)}s）`
    : `共 ${steps.length} 步`;
  head.append(title, element("span", "", summaryText));

  const keys = [...grouped.keys()].sort((a, b) => {
    const ia = workerOrder.indexOf(a);
    const ib = workerOrder.indexOf(b);
    return (ia === -1 ? 99 : ia) - (ib === -1 ? 99 : ib);
  });

  const rows = keys.map(key => {
    const row = element("div", "lane-row");
    row.append(element("span", "lane-name", workerLabels[key] || key));
    const track = element("div", "lane-track");
    const packed = packLaneIntervals(grouped.get(key), scale);
    const rowCount = packed.reduce((m, e) => Math.max(m, e.row + 1), 1);
    track.style.height = `${rowCount * 22}px`;
    for (const { item, arrIdx, start, dur, row: subRow } of packed) {
      const bar = element("button", "lane-bar", item.title);
      bar.type = "button";
      bar.dataset.worker = key;
      bar.dataset.status = item.status;
      if (item === stage) bar.setAttribute("aria-current", "step");
      const rawWidth = ((dur || scale * 0.03) / scale) * 100;
      const widthPct = Math.max(2.5, Math.min(100, rawWidth));
      const leftPct = Math.max(0, Math.min(100 - widthPct, (start / scale) * 100));
      bar.style.top = `${2 + subRow * 22}px`;
      bar.style.left = `${leftPct.toFixed(2)}%`;
      bar.style.width = `${widthPct.toFixed(2)}%`;
      bar.title = `${workerLabels[key] || key} · ${item.title}（+${start.toFixed(2)}s, ${dur.toFixed(2)}s）`;
      bar.addEventListener("click", () => {
        selectedStep = arrIdx;
        renderRun(current);
      });
      track.append(bar);
    }
    row.append(track);
    return row;
  });
  host.replaceChildren(head, ...rows);
}

function renderRun(run) {
  current = run;
  $("run-title").textContent = run.description;
  $("run-meta").textContent = `${modes[run.mode] || run.mode} · ${labels[run.status] || run.status} · ${dateTime(run.created)}`;
  errorNotice("run-error", run.error);
  $("resume-design").hidden = !run.can_resume_design;
  $("download").hidden = run.status !== "ready" || !run.steps.some(step => step.result?.bytes);
  $("download").href = artifactPath(run, "combat-form.png");
  $("empty-view").hidden = run.steps.length > 0;
  $("trace").hidden = !run.steps.length;
  if (!run.steps.length) {
    if ($("parallel-timeline")) {
      $("parallel-timeline").hidden = true;
      $("parallel-timeline").replaceChildren();
    }
    return;
  }

  const stage = run.steps[selectedStep ?? run.steps.length - 1] || run.steps[0];
  const fingerprint = JSON.stringify([
    run.id, run.status, selectedStep, stage,
    run.steps.map(item => [item.index, item.title, item.worker, item.started_offset, item.status, item.elapsed]),
  ]);
  if (fingerprint === stageShown) return;
  stageShown = fingerprint;
  renderParallelTimeline(run, stage);
  $("steps").replaceChildren(...run.steps.map((item, arrIdx) => {
    const li = element("li");
    const button = element("button");
    button.type = "button";
    if (item === stage) button.setAttribute("aria-current", "step");
    const own = element("span");
    const revise = item.title === "实战输出验收" && item.status === "ready" && item.result?.["通过"] === false;
    const workerPrefix = item.worker ? `${workerLabels[item.worker] || item.worker} · ` : "";
    const status = element("span", "hint step-status", `${workerPrefix}${revise ? "待修正" : (labels[item.status] || item.status)}${item.elapsed === undefined ? "" : ` · ${item.elapsed} 秒`}`);
    status.dataset.status = revise ? "failed" : item.status;
    own.append(element("span", "step-label", item.title), status);
    button.append(element("span", "step-index", String(arrIdx + 1).padStart(2, "0")), own);
    button.addEventListener("click", () => {
      selectedStep = arrIdx;
      renderRun(current);
      $("steps").querySelector("[aria-current]")?.focus({ preventScroll: true });
    });
    li.append(button);
    return li;
  }));
  const heading = element("header", "detail-heading");
  const name = element("div");
  const from = stage.model ? (run.mode === "demo" ? "演示模型" : "实际调用") + ` · ${stage.model}` : "本地处理";
  const detailMeta = element("p", "hint", from);
  if (stage.worker) detailMeta.append(element("span", "worker-tag", workerLabels[stage.worker] || stage.worker));
  name.append(element("h3", "", stage.title), detailMeta);
  heading.append(name);
  if (run.status === "running" && selectedStep != null) {
    const follow = element("button", "quiet", "跟随当前步骤");
    follow.type = "button";
    follow.addEventListener("click", () => { selectedStep = undefined; renderRun(current); });
    heading.append(follow);
  }
  cancelAnimationFrame(animationFrame);
  const details = [heading];
  if (stage.error) details.push(element("p", "error", stage.error));
  if (stage.diagnostics) details.push(codeBlock("接口错误详情", stage.diagnostics));
  for (const entry of stage.messages || []) details.push(codeBlock(roles[entry.role] || entry.role, entry.text));
  if (stage.options && Object.keys(stage.options).length) {
    const disclosure = element("details", "block");
    disclosure.append(element("summary", "", "请求参数"), codeBlock("参数", stage.options));
    details.push(disclosure);
  }
  const stageImages = stage.images || [];
  if (stageImages.length) details.push(renderArtifacts(run, stageImages));
  if (stage.preview && stageImages.length) details.push(preview(run, stage));
  if (stage.overlay && stageImages.length >= 2) details.push(overlayPreview(run, stage));
  if (stage.groundImpact && stageImages.length) details.push(groundImpactPreview(run, stage));
  if (stage.response !== undefined) details.push(codeBlock("模型原始回复", stage.response));
  if (stage.title === "实战输出验收" && stage.result) details.push(combatAcceptance(stage.result));
  else if (stage.result !== undefined) details.push(codeBlock("处理结果", stage.result));
  const briefStep = stage.title === "准备角色描述" || stage.title.startsWith("AI 补全角色描述");
  if (briefStep && stage.status === "ready" && run.prepared_input?.source === "ai") {
    details.push(codeBlock("后续工序使用的完整描述", run.prepared_input.description));
  }
  $("inspector").replaceChildren(...details);
}

async function updateRun() {
  const id = selectedRun;
  if (!id) return;
  try {
    const data = await api(`/api/combat/runs/${id}`);
    if (id === selectedRun) renderRun(data);
  } catch (failure) {
    if (failure.status !== 404 || !submitting) throw failure;
  }
}

async function selectRun(id, follow = false) {
  selectedRun = id;
  selectedStep = follow ? undefined : 0;
  stageShown = "";
  window.history.replaceState(null, "", `#${id}`);
  try {
    await Promise.all([historyList(), updateRun()]);
  } catch (failure) {
    errorNotice("run-error", failure.message);
  }
}

async function submit(mode, resumeDesign = null) {
  if (submitting) return;
  submitting = true;
  updateButtons();
  errorNotice("form-error", "");
  try {
    const limitInput = $("skill-point-limit");
    const limitVal = limitInput ? Math.max(0, parseInt(limitInput.value, 10) || 200) : 200;
    const freeMode = $("free-mode")?.checked === true;
    const result = await api("/api/combat/runs", {
      method: "POST", headers: { "Content-Type": "application/json" },
      body: JSON.stringify(resumeDesign ? { mode, resume_design: resumeDesign }
        : { description: $("description").value.trim(), mode, skill_point_limit: limitVal, free_mode: freeMode })
    });
    $("run-title").textContent = "正在准备生成";
    $("run-meta").textContent = modes[mode];
    $("resume-design").hidden = $("download").hidden = $("trace").hidden = true;
    if ($("parallel-timeline")) {
      $("parallel-timeline").hidden = true;
      $("parallel-timeline").replaceChildren();
    }
    $("empty-view").hidden = false;
    errorNotice("run-error", "");
    await selectRun(result.job_id, true);
  } catch (failure) {
    errorNotice("form-error", failure.message);
  } finally {
    submitting = false;
    updateButtons();
  }
}

async function poll() {
  clearTimeout(pollTimer);
  try {
    const runs = await historyList();
    if (!selectedRun && runs.length) {
      const requested = location.hash.slice(1);
      const match = runs.find(run => run.id === requested) || runs[0];
      await selectRun(match.id, match.status === "running");
    } else {
      await updateRun();
    }
  } catch (failure) {
    errorNotice("run-error", failure.message);
  } finally {
    pollTimer = setTimeout(poll, current?.status === "running" ? 700 : 2400);
  }
}

$("generate-form").addEventListener("submit", event => {
  event.preventDefault();
  submit("lab");
});
$("demo").addEventListener("click", () => submit("demo"));
$("resume-design").addEventListener("click", () => submit("lab", current?.id));
$("refresh").addEventListener("click", refreshWorkbench);

async function refreshWorkbench() {
  await api("/api/combat/options").then(value => {
    options = value;
    if ($("coordinator")) $("coordinator").textContent = value.coordinator || value.planner || "待配置";
    $("planner").textContent = value.planner || "待配置";
    $("drawing").textContent = value.drawing || "待配置";
    $("service-status").textContent = value.configured ? "服务已连接" : "待配置模型";
    updateButtons();
    return poll();
  }).catch(failure => {
    $("service-status").textContent = "服务无法访问";
    errorNotice("form-error", failure.message);
  });
}

refreshWorkbench();
