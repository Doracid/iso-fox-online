const $ = id => document.getElementById(id);

const STATUS_LABELS = { queued: "排队中", running: "生成中", ready: "已完成", failed: "失败" };
const MODE_LABELS = {
  workshop_demo: "网页 · 离线演示",
  workshop_lab: "网页 · 真实模型",
  workshop_game: "游戏 · 工坊生成",
  workshop_room: "房间 · 队友工坊",
};
const WORKER_LABELS = {
  coordinator: "协调模型",
  base_art: "30帧底图",
  action_director: "动作分镜",
  melee_art: "近战动作",
  ranged_art: "远程动作",
  main: "主流程",
};
const WORKER_ORDER = ["coordinator", "base_art", "action_director", "melee_art", "ranged_art", "main"];
const FACING_NAMES = ["向下", "右下", "向右", "右上", "向上", "左上", "向左", "左下"];
const EFFECT_KEYS = [
  ["blink", "瞬移"],
  ["swap", "换位"],
  ["mark", "破绽印记"],
  ["bomb", "延时爆弹"],
  ["burn", "灼烧"],
  ["poison", "剧毒"],
  ["freeze", "冰冻"],
  ["stun", "眩晕"],
  ["cripple", "减速削弱"],
  ["drain", "吸血"],
  ["shield", "护盾"],
  ["heal", "治疗"],
  ["haste", "疾速"],
  ["power", "增伤"],
  ["quick", "减冷却"],
  ["field", "地面法阵"],
];

let options = null;
let selectedRunId = null;
let currentRun = null;
let selectedStepIdx = 0;
let pollTimer = null;
let submitting = false;
let historyFingerprint = "";
let animRaf = 0;
let animGen = 0;
let animPaused = false;
let userPickedStep = false;
let darkBackdrop = true;
let activeAnimTab = "idle";
let stageSheets = {};
let stageAnchors = {};

const meleeEffects = new Set(["blink", "mark"]);
const rangedEffects = new Set(["poison", "haste"]);

function el(tag, className, text) {
  const node = document.createElement(tag);
  if (className) node.className = className;
  if (text !== undefined) node.textContent = text;
  return node;
}

async function api(path, init) {
  const res = await fetch(path, init);
  const data = await res.json();
  if (!res.ok) throw new Error(data.error || "服务请求失败。");
  return data;
}

function formatTime(iso) {
  if (!iso) return "";
  return new Date(iso).toLocaleString("zh-CN", {
    month: "numeric", day: "numeric", hour: "2-digit", minute: "2-digit"
  });
}

function showError(id, msg) {
  const node = $(id);
  node.hidden = !msg;
  node.textContent = msg || "";
}

function buildEffectChips(containerId, targetSet) {
  const container = $(containerId);
  container.replaceChildren(...EFFECT_KEYS.map(([key, label]) => {
    const btn = el("button", "fx-chip" + (targetSet.has(key) ? " selected" : ""), label);
    btn.type = "button";
    btn.dataset.key = key;
    btn.addEventListener("click", () => {
      if (targetSet.has(key)) targetSet.delete(key);
      else targetSet.add(key);
      btn.classList.toggle("selected", targetSet.has(key));
      updateRoutePreview();
    });
    return btn;
  }));
}

function syncEffectChips(containerId, targetSet) {
  const container = $(containerId);
  for (const btn of container.querySelectorAll(".fx-chip")) {
    btn.classList.toggle("selected", targetSet.has(btn.dataset.key));
  }
}

function bodyArchetype(health, move, dodge) {
  if (health >= 280 && move <= 0.96) return "重装沉稳体型";
  if (move >= 1.12 || dodge >= 3) return "轻盈敏捷体型";
  if (health <= 185) return "精巧高危体型";
  return "均衡战斗体型";
}

function readFormSpec() {
  const appearanceOnly = $("f-appearance-only").checked;
  const meleeOn = $("f-melee-on").checked;
  const rangedOn = $("f-ranged-on").checked;
  const health = Number($("f-health").value) || 230;
  const move = Number($("f-move").value) || 1.0;
  const dodgeCount = Number($("f-dodge").value) || 2;

  const slots = [];
  if (meleeOn) {
    slots.push({
      binding: $("f-melee-action").value === "charge" ? "left_hold" : "left_tap",
      kind: "melee",
      action: $("f-melee-action").value || "normal",
      shape: $("f-melee-shape").value || "sector",
      reach: Number($("f-melee-reach").value) || 1.9,
      angle: 100,
      radius: 0.42,
      damage: Number($("f-melee-damage").value) || 35,
      effects: [...meleeEffects],
      pacts: [],
      triggers: ["hit"],
    });
  }
  if (rangedOn) {
    const trackingTarget = $("f-ranged-tracking").value || "";
    slots.push({
      binding: "right_tap",
      kind: "ranged",
      flight: $("f-ranged-flight").value || "straight",
      tracking: Boolean(trackingTarget),
      trackingTarget,
      burstCount: Number($("f-ranged-burst").value) || 1,
      aimedImpact: false,
      fieldOnly: $("f-ranged-fieldonly").checked,
      damage: 26,
      speed: 24,
      distance: 12,
      effects: [...rangedEffects],
      pacts: [],
      triggers: ["hit"],
    });
  }

  return {
    name: $("f-name").value.trim() || "工坊角色",
    appearance: $("f-appearance").value.trim(),
    health,
    move,
    dodgeCount,
    dodgeCooldown: 2.5,
    appearanceOnly,
    slots,
    passives: [],
  };
}

function updateSlotDisabling() {
  const appOnly = $("f-appearance-only").checked;
  const meleeOn = !appOnly && $("f-melee-on").checked;
  const rangedOn = !appOnly && $("f-ranged-on").checked;
  $("melee-box").classList.toggle("disabled", !meleeOn);
  $("ranged-box").classList.toggle("disabled", !rangedOn);
  $("melee-fields").hidden = !meleeOn;
  $("ranged-fields").hidden = !rangedOn;
}

function updateRoutePreview() {
  updateSlotDisabling();
  const spec = readFormSpec();
  $("archetype-badge").textContent = bodyArchetype(spec.health, spec.move, spec.dodgeCount);

  const needsMelee = !spec.appearanceOnly && spec.slots.some(s => s.kind === "melee");
  const needsRanged = !spec.appearanceOnly && spec.slots.some(s => s.kind === "ranged");

  let routeName, costText, steps, note;
  if (!needsMelee && !needsRanged) {
    routeName = "纯外观极速路线";
    costText = "1 次绘图 · 1 次总监 LLM";
    steps = ["1. AI 美术总监", "2. 30帧底图", "3. 封装 PNG"];
    note = "跳过全部攻击动作图与释放点定位，速度最快、额度最省。";
  } else if (needsMelee && needsRanged) {
    routeName = "近战 + 远程并行路线";
    costText = "3 次绘图 · 3 次视觉/总监（近远并行）";
    steps = ["1. AI 美术总监", "2. 30帧底图", "3. 近战图 ∥ 远程图（并行）", "4. 封装 PNG"];
    note = "省去旧版数值设计、平衡验收与 4 帧叠加特效，近战与远程动作同步绘制。";
  } else if (needsMelee) {
    const meleeSlot = spec.slots.find(s => s.kind === "melee");
    const groundSave = meleeSlot && meleeSlot.shape === "circle" ? "（圆形贴地免视觉定位）" : "";
    routeName = "仅近战精简路线";
    costText = meleeSlot && meleeSlot.shape === "circle" ? "2 次绘图 · 1 次总监 LLM" : "2 次绘图 · 2 次视觉/总监";
    steps = ["1. AI 美术总监", "2. 30帧底图", `3. 近战动作图${groundSave}`, "4. 封装 PNG"];
    note = "未启用远程槽，直接裁剪掉远程动作图与定位流程。";
  } else {
    routeName = "仅远程精简路线";
    costText = "2 次绘图 · 2 次视觉/总监";
    steps = ["1. AI 美术总监", "2. 30帧底图", "3. 远程动作图 + 定位", "4. 封装 PNG"];
    note = "未启用近战槽，直接裁剪掉近战动作图与定位流程。";
  }

  $("route-name").textContent = routeName;
  $("route-cost").textContent = costText;
  $("route-steps").replaceChildren(...steps.map(s => el("li", "", s)));
  $("route-note").textContent = note;
}

function applySpecToForm(spec, presetId = null) {
  $("f-name").value = spec.name || "";
  $("f-appearance").value = spec.appearance || "";
  $("f-health").value = spec.health ?? 230;
  $("f-move").value = spec.move ?? 1.0;
  $("f-dodge").value = spec.dodgeCount ?? 2;
  $("f-appearance-only").checked = Boolean(spec.appearanceOnly);

  const melee = (spec.slots || []).find(s => s.kind === "melee");
  const ranged = (spec.slots || []).find(s => s.kind === "ranged");

  $("f-melee-on").checked = Boolean(melee);
  if (melee) {
    $("f-melee-action").value = melee.action || "normal";
    $("f-melee-shape").value = melee.shape || "sector";
    $("f-melee-reach").value = melee.reach ?? 1.9;
    $("f-melee-damage").value = melee.damage ?? 35;
    meleeEffects.clear();
    (melee.effects || []).forEach(e => meleeEffects.add(e));
    syncEffectChips("melee-effects", meleeEffects);
  }

  $("f-ranged-on").checked = Boolean(ranged);
  if (ranged) {
    $("f-ranged-flight").value = ranged.flight || "straight";
    $("f-ranged-tracking").value = ranged.trackingTarget || (ranged.tracking ? "enemy" : "");
    $("f-ranged-burst").value = ranged.burstCount ?? 1;
    $("f-ranged-fieldonly").checked = Boolean(ranged.fieldOnly);
    rangedEffects.clear();
    (ranged.effects || []).forEach(e => rangedEffects.add(e));
    syncEffectChips("ranged-effects", rangedEffects);
  }

  for (const btn of $("preset-list").querySelectorAll(".preset-btn")) {
    btn.classList.toggle("active", btn.dataset.presetId === presetId);
  }
  updateRoutePreview();
}

function importUnityOrWorkshopJson() {
  const notice = $("import-notice");
  notice.hidden = true;
  const rawText = $("f-import-json").value.trim();
  if (!rawText) return;
  try {
    const parsed = JSON.parse(rawText);
    if (Array.isArray(parsed.slots)) {
      applySpecToForm(parsed);
      notice.textContent = "已导入工坊蓝图 JSON。";
      notice.hidden = false;
      return;
    }
    // Support raw Unity WorkshopDesign draft JSON (nodes array)
    if (Array.isArray(parsed.nodes)) {
      const slots = [];
      for (const n of parsed.nodes) {
        if (!n || typeof n !== "object") continue;
        if (n.kind === "melee") {
          slots.push({
            kind: "melee",
            action: n.action || "normal",
            shape: n.shape || "sector",
            reach: n.reach || 1.9,
            damage: n.damage || 35,
            effects: [],
          });
        } else if (n.kind === "ranged") {
          slots.push({
            kind: "ranged",
            flight: n.flight || "straight",
            tracking: Boolean(n.tracking),
            trackingTarget: n.trackingTarget || "",
            burstCount: n.burstCount || 1,
            fieldOnly: Boolean(n.fieldOnly),
            effects: [],
          });
        }
      }
      const effectKinds = parsed.nodes
        .filter(n => n && n.kind === "effect" && n.effect)
        .map(n => n.effect);
      for (const slot of slots) slot.effects = [...new Set(effectKinds)].slice(0, 5);
      applySpecToForm({
        name: parsed.name || "工坊草稿",
        appearance: parsed.appearance || parsed.name || "",
        health: parsed.health || 230,
        move: parsed.move || 1.0,
        dodgeCount: parsed.dodgeCount || 2,
        appearanceOnly: slots.length === 0,
        slots,
      });
      notice.textContent = `已解析 Unity 工坊草稿（提取 ${slots.length} 个攻击节点，${effectKinds.length} 个效果节点）。`;
      notice.hidden = false;
      return;
    }
    throw new Error("未识别到 slots 或 nodes 字段。");
  } catch (err) {
    notice.textContent = "解析失败：" + err.message;
    notice.hidden = false;
  }
}

function updateButtons() {
  $("btn-generate").disabled = submitting || !options?.configured;
  $("btn-demo").disabled = submitting || !options;
  $("btn-reuse-atlas").disabled = submitting || !options?.configured;
}

async function submitWorkshopRun(mode, resumeAtlasId = null) {
  showError("form-error", "");
  const spec = readFormSpec();
  if (!spec.name || !spec.appearance) {
    showError("form-error", "请填写角色名和外观描述。");
    return;
  }
  submitting = true;
  updateButtons();
  try {
    const payload = { mode, workshop: spec, description: `${spec.name} ${spec.appearance}` };
    if (resumeAtlasId) payload.resume_atlas = resumeAtlasId;
    const reply = await api("/api/workshop/runs", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(payload),
    });
    await refreshHistory();
    await selectRun(reply.job_id, true);
  } catch (err) {
    showError("form-error", err.message);
  } finally {
    submitting = false;
    updateButtons();
  }
}

async function refreshHistory() {
  const { runs } = await api("/api/workshop/runs");
  const fp = JSON.stringify([runs, selectedRunId]);
  if (fp === historyFingerprint) return runs;
  historyFingerprint = fp;
  $("history-empty").hidden = runs.length > 0;
  $("history-list").replaceChildren(...runs.map(run => {
    const li = el("li");
    const btn = el("button", "history-btn");
    btn.type = "button";
    if (run.id === selectedRunId) btn.setAttribute("aria-current", "true");
    const top = el("div", "history-top");
    top.append(el("strong", "", run.name || run.description));
    top.append(el("span", `status-pill ${run.status}`, STATUS_LABELS[run.status] || run.status));
    const meta = el("div", "history-meta",
      `${run.route_label || "工坊"} · ${MODE_LABELS[run.mode] || run.mode} · ${formatTime(run.created)}`);
    btn.append(top, meta);
    btn.addEventListener("click", () => selectRun(run.id, run.status === "running"));
    li.append(btn);
    return li;
  }));
  return runs;
}

function artifactUrl(runId, file) {
  return `/api/workshop/runs/${runId}/${file}`;
}

function collectStageMedia(run) {
  stageSheets = {};
  stageAnchors = {};
  for (const step of run.steps || []) {
    if (step.preview && step.images && step.images.length) {
      const url = artifactUrl(run.id, step.images[0].file);
      if (step.preview === "movement") stageSheets.movement = url;
      if (step.preview === "melee") stageSheets.melee = url;
      if (step.preview === "ranged") stageSheets.ranged = url;
    }
    if (step.result && Array.isArray(step.result.anchors)) {
      if (step.title.includes("近战")) stageAnchors.melee = step.result;
      if (step.title.includes("远程")) stageAnchors.ranged = step.result;
    }
  }
}

function renderSpriteStage(run) {
  collectStageMedia(run);
  const available = [];
  if (stageSheets.movement) {
    available.push(["idle", "待机", stageSheets.movement]);
    available.push(["move", "移动", stageSheets.movement]);
  }
  if (stageSheets.melee) available.push(["melee", "近战动作", stageSheets.melee]);
  if (stageSheets.ranged) available.push(["ranged", "远程动作", stageSheets.ranged]);

  const stageEl = $("sprite-stage");
  if (!available.length) {
    stageEl.hidden = true;
    cancelAnimationFrame(animRaf);
    return;
  }
  stageEl.hidden = false;
  if (!available.some(item => item[0] === activeAnimTab)) {
    activeAnimTab = available[0][0];
  }

  $("anim-tabs").replaceChildren(...available.map(([key, label]) => {
    const b = el("button", "tab-btn" + (key === activeAnimTab ? " active" : ""), label);
    b.type = "button";
    b.addEventListener("click", () => {
      activeAnimTab = key;
      renderSpriteStage(run);
    });
    return b;
  }));

  const currentItem = available.find(item => item[0] === activeAnimTab);
  const imgUrl = currentItem[2];
  const isAttack = activeAnimTab === "melee" || activeAnimTab === "ranged";
  $("effect-wrap").hidden = !isAttack;

  const metaLines = [
    `当前视图：${currentItem[1]}（5 源朝向 + 3 镜像朝向，52×52 像素帧 3× 放大）`,
    darkBackdrop ? "背景：月夜深蓝石砖网格（检验夜战轮廓清晰度）" : "背景：浅色画布（检验边缘去底干净度）",
  ];
  const anchorInfo = isAttack ? stageAnchors[activeAnimTab] : null;
  if (anchorInfo && typeof anchorInfo.eventFrame === "number") {
    metaLines.push(`释放峰值帧：第 ${anchorInfo.eventFrame + 1} 帧（十字准星为 AI 定位释放点）`);
  }
  $("stage-meta").replaceChildren(...metaLines.map(line => el("div", "", line)));

  cancelAnimationFrame(animRaf);
  const myGen = ++animGen;
  const atlas = new Image();
  const mainCtx = $("stage-canvas").getContext("2d");
  const fxCtx = $("effect-canvas").getContext("2d");
  mainCtx.imageSmoothingEnabled = false;
  fxCtx.imageSmoothingEnabled = false;

  atlas.onload = () => {
    if (myGen !== animGen) return;
    let lastTick = -1;
    const draw = now => {
      if (myGen !== animGen) return;
      const dir = Number($("stage-facing").value) || 0;
      const flip = dir > 4;
      const row = flip ? 8 - dir : dir;
      const tick = animPaused ? Math.max(0, lastTick) : Math.floor(now / 170);
      lastTick = tick;
      const col = isAttack ? (tick % 7) % 5 : (activeAnimTab === "move" ? 2 + (tick % 4) : tick % 2);

      mainCtx.clearRect(0, 0, 156, 156);
      mainCtx.save();
      if (flip) {
        mainCtx.translate(156, 0);
        mainCtx.scale(-1, 1);
      }
      mainCtx.drawImage(atlas, col * 52, row * 52, 52, 52, 0, 0, 156, 156);
      if (anchorInfo && col === anchorInfo.eventFrame && anchorInfo.anchors[row]) {
        const pt = anchorInfo.anchors[row];
        const ax = pt.x * 156;
        const ay = (1 - pt.y) * 156;
        mainCtx.strokeStyle = "#7af2fa";
        mainCtx.lineWidth = 2;
        mainCtx.beginPath();
        mainCtx.moveTo(ax - 8, ay); mainCtx.lineTo(ax + 8, ay);
        mainCtx.moveTo(ax, ay - 8); mainCtx.lineTo(ax, ay + 8);
        mainCtx.stroke();
      }
      mainCtx.restore();

      if (isAttack) {
        fxCtx.clearRect(0, 0, 104, 104);
        fxCtx.save();
        if (flip) {
          fxCtx.translate(104, 0);
          fxCtx.scale(-1, 1);
        }
        fxCtx.drawImage(atlas, 5 * 52, row * 52, 52, 52, 0, 0, 104, 104);
        fxCtx.restore();
      }
      animRaf = requestAnimationFrame(draw);
    };
    animRaf = requestAnimationFrame(draw);
  };
  atlas.src = imgUrl;
}

function makeCodeBlock(title, content) {
  const sec = el("section", "block");
  const head = el("div", "block-head");
  head.append(el("h4", "", title));
  const text = typeof content === "string" ? content : JSON.stringify(content, null, 2);
  const copy = el("button", "btn-ghost", "复制");
  copy.type = "button";
  copy.addEventListener("click", async () => {
    try {
      await navigator.clipboard.writeText(text);
      copy.textContent = "已复制";
    } catch {
      copy.textContent = "请手动复制";
    }
  });
  head.append(copy);
  sec.append(head, el("pre", "", text));
  return sec;
}

function renderStepInspector(run, step) {
  const panel = $("step-inspector");
  if (!step) {
    panel.hidden = true;
    return;
  }
  panel.hidden = false;
  $("step-title").textContent = `${step.index + 1}. ${step.title}`;
  const meta = [];
  if (step.worker) meta.push(`子 Agent：${WORKER_LABELS[step.worker] || step.worker}`);
  if (step.model) meta.push(`模型：${step.model}`);
  if (typeof step.started_offset === "number") meta.push(`起点：+${step.started_offset.toFixed(2)}s`);
  if (typeof step.elapsed === "number") meta.push(`耗时：${step.elapsed.toFixed(2)}s`);
  $("step-meta").textContent = meta.join(" · ");
  const badge = $("step-badge");
  badge.className = `status-pill ${step.status}`;
  badge.textContent = STATUS_LABELS[step.status] || step.status;

  const body = $("step-content");
  const blocks = [];

  if (step.error) {
    blocks.push(el("p", "error-box", step.error));
  }
  if (step.warning) {
    blocks.push(el("p", "notice", step.warning));
  }
  if (step.images && step.images.length) {
    const imgBlock = el("section", "block");
    const head = el("div", "block-head");
    head.append(el("h4", "", "参考图与生成图"));
    const grid = el("div", "artifacts-grid");
    for (const img of step.images) {
      const fig = el("figure", "artifact-card");
      const a = el("a");
      a.href = artifactUrl(run.id, img.file);
      a.target = "_blank";
      a.rel = "noopener";
      const picture = el("img");
      picture.src = a.href;
      picture.alt = img.name;
      a.append(picture);
      fig.append(a, el("figcaption", "", `${img.name} · ${(img.size || []).join(" × ")}`));
      grid.append(fig);
    }
    imgBlock.append(head, grid);
    blocks.push(imgBlock);
  }
  if (step.result) {
    blocks.push(makeCodeBlock("结构化结果", step.result));
  }
  if (step.raw) {
    blocks.push(makeCodeBlock("模型原始输出", step.raw));
  }
  if (step.messages && step.messages.length) {
    for (const m of step.messages) {
      const roleLabel = m.role === "system" ? "系统提示词 (System)" : "用户提示词 (User)";
      const content = typeof m.content === "string" ? m.content : JSON.stringify(m.content, null, 2);
      blocks.push(makeCodeBlock(roleLabel, content));
    }
  }
  body.replaceChildren(...blocks);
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

function renderRun(run) {
  currentRun = run;
  $("stage-empty").hidden = true;
  $("run-view").hidden = false;

  const spec = run.workshop_spec || {};
  $("run-title").textContent = spec.name || run.description;
  $("run-sub").textContent = `${spec.appearance || run.description} · 创建于 ${formatTime(run.created)}`;

  const st = $("run-status");
  st.className = `status-pill ${run.status}`;
  st.textContent = STATUS_LABELS[run.status] || run.status;
  $("run-route").textContent = run.route_label || spec.route_label || "工坊路线";
  $("run-mode").textContent = MODE_LABELS[run.mode] || run.mode;

  const reuseBtn = $("btn-reuse-atlas");
  reuseBtn.hidden = !run.can_reuse_atlas || run.status === "running";

  const dl = $("btn-download");
  if (run.status === "ready") {
    dl.hidden = false;
    dl.href = artifactUrl(run.id, "workshop-form.png");
    dl.download = `${spec.name || "workshop-form"}.png`;
  } else {
    dl.hidden = true;
  }

  showError("run-error", run.error || "");

  const steps = run.steps || [];
  let wallMax = 0;
  let totalSec = 0;
  for (const s of steps) {
    const start = safeNum(s.started_offset);
    const dur = safeNum(s.elapsed);
    wallMax = Math.max(wallMax, start + dur);
    totalSec += dur;
  }
  $("run-elapsed").textContent = steps.length
    ? (wallMax > 0 ? `共 ${steps.length} 步 · 总耗时 ${wallMax.toFixed(1)}s（各路累计 ${totalSec.toFixed(1)}s）`
                   : `共 ${steps.length} 步 · 累计 ${totalSec.toFixed(1)}s`)
    : "";

  if (selectedStepIdx >= steps.length) selectedStepIdx = Math.max(0, steps.length - 1);
  const lanesHost = $("worker-lanes");
  if (lanesHost) {
    const hasWorkers = steps.some(s => s.worker || (typeof s.started_offset === "number" && Number.isFinite(s.started_offset)));
    lanesHost.hidden = !steps.length || !hasWorkers;
    if (lanesHost.hidden) {
      lanesHost.replaceChildren();
    } else {
      const grouped = new Map();
      steps.forEach((step, idx) => {
        const key = step.worker || "main";
        if (!grouped.has(key)) grouped.set(key, []);
        grouped.get(key).push({ step, idx, start: safeNum(step.started_offset), dur: safeNum(step.elapsed) });
      });
      const scale = Math.max(wallMax, 0.05);
      const keys = [...grouped.keys()].sort((a, b) => {
        const ia = WORKER_ORDER.indexOf(a);
        const ib = WORKER_ORDER.indexOf(b);
        return (ia === -1 ? 99 : ia) - (ib === -1 ? 99 : ib);
      });
      lanesHost.replaceChildren(...keys.map(key => {
        const row = el("div", "lane-row");
        row.append(el("span", "lane-name", WORKER_LABELS[key] || key));
        const track = el("div", "lane-track");
        const packed = packLaneIntervals(grouped.get(key), scale);
        const rowCount = packed.reduce((m, e) => Math.max(m, e.row + 1), 1);
        track.style.height = `${rowCount * 22}px`;
        for (const { step, idx, start, dur, row: subRow } of packed) {
          const bar = el("button", "lane-bar" + (idx === selectedStepIdx ? " active" : ""), step.title);
          bar.type = "button";
          bar.dataset.worker = key;
          bar.dataset.status = step.status;
          if (idx === selectedStepIdx) bar.setAttribute("aria-current", "step");
          const rawWidth = ((dur || scale * 0.03) / scale) * 100;
          const widthPct = Math.max(2.5, Math.min(100, rawWidth));
          const leftPct = Math.max(0, Math.min(100 - widthPct, (start / scale) * 100));
          bar.style.top = `${2 + subRow * 22}px`;
          bar.style.left = `${leftPct.toFixed(2)}%`;
          bar.style.width = `${widthPct.toFixed(2)}%`;
          bar.title = `${WORKER_LABELS[key] || key} · ${step.title}（+${start.toFixed(2)}s, ${dur.toFixed(2)}s）`;
          bar.addEventListener("click", () => {
            userPickedStep = true;
            selectedStepIdx = idx;
            renderRun(currentRun);
          });
          track.append(bar);
        }
        row.append(track);
        return row;
      }));
    }
  }
  $("step-tabs").replaceChildren(...steps.map((step, idx) => {
    const li = el("li");
    const btn = el("button", "step-btn" + (idx === selectedStepIdx ? " active" : ""));
    btn.type = "button";
    btn.append(
      el("span", `step-dot ${step.status}`),
      el("span", "step-idx", `#${idx + 1}`),
      el("span", "step-name", step.title),
      ...(step.worker ? [el("span", "step-worker", WORKER_LABELS[step.worker] || step.worker)] : []),
      el("span", "step-time", typeof step.elapsed === "number" ? `${step.elapsed.toFixed(1)}s` : "…")
    );
    btn.addEventListener("click", () => {
      userPickedStep = true;
      selectedStepIdx = idx;
      renderRun(currentRun);
    });
    li.append(btn);
    return li;
  }));

  renderSpriteStage(run);
  renderStepInspector(run, steps[selectedStepIdx]);
}

async function selectRun(runId, shouldPoll = false) {
  clearTimeout(pollTimer);
  const switching = selectedRunId !== runId;
  selectedRunId = runId;
  if (switching) userPickedStep = false;
  try {
    const run = await api(`/api/workshop/runs/${encodeURIComponent(runId)}`);
    if (runId !== selectedRunId) return;
    const active = run.status === "running" || run.status === "queued";
    if (active && !userPickedStep && run.steps && run.steps.length) {
      selectedStepIdx = run.steps.length - 1;
    }
    renderRun(run);
    await refreshHistory();
    if (runId !== selectedRunId) return;
    if (active) {
      pollTimer = setTimeout(() => selectRun(runId, true), 1500);
    }
  } catch (err) {
    if (runId === selectedRunId) showError("run-error", err.message);
  }
}

function populateSelect(id, map) {
  const sel = $(id);
  sel.replaceChildren(...Object.entries(map).map(([k, v]) => new Option(v, k)));
}

async function init() {
  buildEffectChips("melee-effects", meleeEffects);
  buildEffectChips("ranged-effects", rangedEffects);

  const facingSel = $("stage-facing");
  FACING_NAMES.forEach((label, idx) => facingSel.add(new Option(label, idx, idx === 2, idx === 2)));

  if (location.protocol === "file:") {
    const badge = $("service-badge");
    badge.className = "status-pill warn";
    badge.textContent = "请通过本地服务打开";
    showError("form-error", "当前是直接双击打开的 HTML 文件，无法调用本机 AI 服务。请双击 AIService/StartWorkshopLab.cmd，或先运行 StartAI.cmd 再访问 http://127.0.0.1:8768/workshop");
    updateRoutePreview();
    return;
  }

  try {
    options = await api("/api/workshop/options");
    if ($("model-coordinator")) $("model-coordinator").textContent = options.coordinator || options.planner || "未配置";
    $("model-planner").textContent = options.planner || "未配置";
    $("model-drawing").textContent = options.drawing_label || options.drawing || "未配置";
    const badge = $("service-badge");
    badge.className = "status-pill " + (options.configured ? "ok" : "warn");
    badge.textContent = options.configured ? "模型已就绪" : "请先配置 API Key（可用离线演示）";

    populateSelect("f-melee-action", options.catalog.actions);
    populateSelect("f-melee-shape", options.catalog.shapes);
    populateSelect("f-ranged-flight", options.catalog.flights);

    $("preset-list").replaceChildren(...options.presets.map(preset => {
      const btn = el("button", "preset-btn");
      btn.type = "button";
      btn.dataset.presetId = preset.id;
      btn.append(el("strong", "", preset.title), el("span", "", preset.badge));
      btn.addEventListener("click", () => applySpecToForm(preset.spec, preset.id));
      return btn;
    }));
    if (options.presets.length) {
      applySpecToForm(options.presets[0].spec, options.presets[0].id);
    }
  } catch (err) {
    const badge = $("service-badge");
    badge.className = "status-pill failed";
    badge.textContent = "服务连接失败";
    showError("form-error", err.message);
  }

  for (const id of [
    "f-name", "f-appearance", "f-health", "f-move", "f-dodge",
    "f-appearance-only", "f-melee-on", "f-melee-action", "f-melee-shape",
    "f-melee-reach", "f-melee-damage", "f-ranged-on", "f-ranged-flight",
    "f-ranged-tracking", "f-ranged-burst", "f-ranged-fieldonly",
  ]) {
    $(id).addEventListener("input", updateRoutePreview);
    $(id).addEventListener("change", updateRoutePreview);
  }

  $("workshop-form").addEventListener("submit", e => {
    e.preventDefault();
    submitWorkshopRun("workshop_lab");
  });
  $("btn-demo").addEventListener("click", () => submitWorkshopRun("workshop_demo"));
  $("btn-import").addEventListener("click", importUnityOrWorkshopJson);
  $("btn-reuse-atlas").addEventListener("click", () => {
    if (currentRun) submitWorkshopRun("workshop_lab", currentRun.id);
  });
  $("btn-backdrop").addEventListener("click", () => {
    darkBackdrop = !darkBackdrop;
    $("canvas-frame").className = "canvas-frame " + (darkBackdrop ? "dark-arena" : "light-paper");
    if (currentRun) renderSpriteStage(currentRun);
  });
  $("btn-pause").addEventListener("click", () => {
    animPaused = !animPaused;
    $("btn-pause").textContent = animPaused ? "继续播放" : "暂停";
  });

  updateButtons();
  try {
    const runs = await refreshHistory();
    if (runs.length) selectRun(runs[0].id, runs[0].status === "running" || runs[0].status === "queued");
  } catch (err) {
    showError("form-error", err.message);
  }
}

init();
