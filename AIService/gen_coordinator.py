"""Fast Coordinator Model for parallel character-generation sub-agent dispatch.

Quickly parses a player's chat prompt or Workshop spec into a compact, locked
DispatchManifest (subject, weapon/organ, palette, clean base appearance, route,
and preserved skill directives) so Wave 1 can execute Base Atlas Drawing and
Blueprint/Action Direction in parallel without visual/mechanical drift.
"""
import chat_form
import combat_design
import gen_scheduler
import gen_workers
import workshop_form
from drawn_animation import ArtError, json_object

COORDINATOR_MAX_TOKENS = 900
VALID_ROUTES = ("dual", "melee_only", "ranged_only", "appearance_only")
_NO_WEAPON_WORDS = frozenset({"无", "没有", "无武器", "none", "n/a", "null", "无额外武器（纯外观形态）"})


def _clean(value, limit=200):
    if not isinstance(value, str):
        return ""
    return " ".join(value.replace("\r", " ").replace("\n", " ").split()).strip()[:limit]


def _as_bool(value, default=True):
    if isinstance(value, bool):
        return value
    if isinstance(value, (int, float)):
        return bool(value)
    if isinstance(value, str):
        lower = value.strip().lower()
        if lower in ("false", "0", "no", "off", "否", "关闭"):
            return False
        if lower in ("true", "1", "yes", "on", "是", "开启"):
            return True
    return default


def _normalize_weapon(value):
    cleaned = _clean(value, 80)
    return "" if cleaned.lower() in _NO_WEAPON_WORDS else cleaned


def coordinator_model_override(settings):
    """Return optional dedicated coordinator_model, or '' to reuse review_model."""
    if not isinstance(settings, dict):
        return ""
    value = settings.get("coordinator_model", "")
    return value.strip() if isinstance(value, str) else ""


def _call_ask(ask, system, user, label, reference=None, **options):
    """Invoke ask(...) safely without ever replaying a live call on caller errors."""
    cancel_event = options.get("cancel_event")
    gen_workers.check_cancelled(cancel_event)
    filtered = {k: v for k, v in options.items() if v is not None}
    result = gen_workers.call_with_supported_kwargs(ask, system, user, label, reference, **filtered)
    gen_workers.check_cancelled(cancel_event)
    return result


def _route_from_flags(needs_melee, needs_ranged):
    if needs_melee and needs_ranged:
        return "dual"
    if needs_melee:
        return "melee_only"
    if needs_ranged:
        return "ranged_only"
    return "appearance_only"


def _compose_base_prompt(name, appearance, weapon_or_organ, palette, *, body_archetype=""):
    parts = [appearance.rstrip("。；; ")]
    if body_archetype and body_archetype not in appearance:
        parts.append(f"体型气质：{body_archetype}")
    if weapon_or_organ and weapon_or_organ not in appearance:
        parts.append(f"固定随身武器/发力部位：{weapon_or_organ}（待机与移动时均可见）")
    if palette and palette not in appearance:
        parts.append(f"视觉配色：{palette}")
    parts.append("清晰深色像素外描边，高对比亮色细节")
    return "。".join(p for p in parts if p) + "。"


def _build_locked_constraints(name, subject, weapon_or_organ, palette, appearance, route, skill_directives):
    subject_note = combat_design.subject_contract(subject)
    route_hint = {
        "dual": "包含近战/辅助槽与远程/区域槽",
        "melee_only": "仅保留近战/辅助技能（不生成远程/区域槽）",
        "ranged_only": "仅保留远程/区域技能（不生成近战/辅助槽）",
        "appearance_only": "纯外观形态（skills 与 passives 均为空数组）",
    }.get(route, "按玩家要求决定技能槽")
    lines = [
        "【协调器锁定契约（底图子 Agent 正在同步绘制，必须严格保持一致）】",
        f"- 锁定角色名：{name}",
        f"- 锁定主体词：{subject['name']}（subjectKind={subject['kind']}）。{subject_note}",
        f"- 锁定武器/施法器官：{weapon_or_organ}（所有招式动作与释放点必须基于此部位或角色本体，禁止凭空更换武器）",
        f"- 锁定配色方案：{palette}",
        f"- 锁定外观定稿：{appearance}（请将此描述原样或等价保留在 appearance 字段）",
        f"- 建议路线：{route_hint}",
    ]
    if skill_directives:
        lines.append(f"- 玩家核心玩法与数值指令：{skill_directives}")
    return "\n".join(lines)


# ---------------------------------------------------------------------------
# Chat ("Ask the Witch") Fast Coordinator
# ---------------------------------------------------------------------------

def chat_coordinator_prompt(original, room_rules=None):
    """Compact prompt for 1-2s fast intent parsing and visual/weapon locking."""
    rules = chat_form.normalize_room_rules(room_rules)
    vehicle = combat_design.standalone_vehicle(original)
    vehicle_rule = combat_design.subject_contract({"name": vehicle, "standalone": True}) if vehicle else ""
    mode_line = (
        "当前为自由模式：必须完整保留玩家原话中的所有具体数值（血量/伤害/冷却/射程/连射/护盾等）与特殊机制，不要改写。"
        if rules["free_mode"]
        else f"当前为竞技模式（技能点上限 {rules['skill_point_limit']} 点）：保留核心玩法意图，交由技能子 Agent 做精确数值控点。"
    )
    return (
        "你是 2.5D 等距像素动作游戏《魔女小屋》的【快速协调模型】。\n"
        "你的唯一职责是：在极短时间内解析玩家描述，锁定「外观/主体/武器契约」并把任务拆发给「底图绘图子 Agent」与「技能蓝图子 Agent」并行执行。\n"
        "注意：你不需要计算技能数值、冷却或节点图，只需要快速、精准地输出共享契约 JSON！\n\n"
        f"【主体忠实规则】\n{combat_design.SUBJECT_RULE}{vehicle_rule}\n\n"
        f"【房间规则提示】\n{mode_line}\n\n"
        "【硬性约束】\n"
        "1. subject 必须逐字摘录玩家原话中命名主体的词或短语；若主体是独立载具/器物且未提驾驶员，subjectKind 填 object，严禁凭空加骑手/驾驶员。\n"
        "2. weaponOrOrgan 必须明确角色用于攻击/施法的武器或身体器官（若纯外观无攻击填「无」），底图和技能将严格共享它。\n"
        "3. appearance（60–120 字）只写角色本体、体型轮廓、深色清晰像素外描边、高对比配色与已手持/附着的 weaponOrOrgan；"
        "严禁出现任何地板、地砖、底座、台座、草地、阴影或背景词。\n"
        "4. 若玩家明确只要外观不要攻击，needsMelee=false 且 needsRanged=false；若明确关闭某一键，对应设为 false。\n"
        "5. skillDirectives（40–140 字）忠实转述玩家指定的左右键玩法、硬性数值与机制关键词，供技能子 Agent 直接执行。\n\n"
        "【严格只输出一个纯 JSON 对象，不要 Markdown】\n"
        "{\n"
        '  "name": "2-10字中文角色名",\n'
        '  "subject": "逐字摘录的主体词",\n'
        '  "subjectKind": "object|creature|person|composite",\n'
        '  "weaponOrOrgan": "固定武器或施法器官（如月光短刃与星晶法球）",\n'
        '  "palette": "2-4种高对比配色（适配深靛蓝月夜战场）",\n'
        '  "silhouette": "12-30字轮廓与体型特征",\n'
        '  "appearance": "60-120字纯净像素外观定稿描述",\n'
        '  "needsMelee": true,\n'
        '  "needsRanged": true,\n'
        '  "skillDirectives": "保留玩家原话数值与机制意图的技能派发指令"\n'
        "}"
    )


def validate_chat_manifest(raw_data, original):
    """Validate and normalize Coordinator JSON into a frozen DispatchManifest."""
    if not isinstance(raw_data, dict):
        raise ArtError("协调器输出必须是 JSON 对象。")
    subject = combat_design.validate_subject(raw_data, original)
    name = chat_form._trim_name(raw_data.get("name") or subject["name"])
    needs_melee = _as_bool(raw_data.get("needsMelee"), True)
    needs_ranged = _as_bool(raw_data.get("needsRanged"), True)
    route = _route_from_flags(needs_melee, needs_ranged)
    raw_weapon = _normalize_weapon(raw_data.get("weaponOrOrgan"))
    weapon = raw_weapon or ("" if route == "appearance_only" else "自身结构与随身武器")
    palette = chat_form._sanitize_appearance(_clean(raw_data.get("palette"), 100)) or "深色清晰像素外描边配高对比亮色焦点"
    silhouette = _clean(raw_data.get("silhouette"), 80) or "辨识度清晰的紧凑像素轮廓"
    appearance = chat_form._sanitize_appearance(_clean(raw_data.get("appearance"), 200))
    if len(appearance) < 8:
        raise ArtError("协调器缺少有效的外观描述 appearance。")
    directives = _clean(raw_data.get("skillDirectives"), 240)
    combat_design.check_subject_text(subject, name, appearance, weapon, silhouette, directives)

    base_prompt = _compose_base_prompt(name, appearance, "" if route == "appearance_only" else weapon, palette)
    locked_constraints = _build_locked_constraints(
        name, subject, weapon or "无", palette, appearance, route, directives
    )
    return {
        "pipeline": "chat",
        "source": "coordinator",
        "name": name,
        "subject": subject,
        "weaponOrOrgan": weapon or "无",
        "palette": palette,
        "silhouette": silhouette,
        "appearance": appearance,
        "base_prompt": base_prompt,
        "route": route,
        "needs_melee": needs_melee,
        "needs_ranged": needs_ranged,
        "skill_directives": directives,
        "locked_constraints": locked_constraints,
    }


def demo_chat_manifest(original):
    """Deterministic zero-latency DispatchManifest for offline chat demos."""
    bp = chat_form.demo_blueprint(original)
    subj_name = bp["subject"]
    subject = {
        "name": subj_name,
        "kind": bp["subjectKind"],
        "standalone": False,
    }
    weapon = "月光短刃与浮空星晶法球"
    palette = "深靛蓝护甲 + 暖金星纹 + 翠金星焰高光"
    appearance = chat_form._sanitize_appearance(bp["appearance"])
    directives = "左键短按近战星弧斩（命中破盾印记+落空反噬）；右键短按追踪分裂毒弹（每3次命中中毒+易伤契约）；击败敌人加速被动。"
    return {
        "pipeline": "chat",
        "source": "demo",
        "name": bp["name"],
        "subject": subject,
        "weaponOrOrgan": weapon,
        "palette": palette,
        "silhouette": "灵巧星焰魔导剪影，轮廓清晰锐利",
        "appearance": appearance,
        "base_prompt": _compose_base_prompt(bp["name"], appearance, weapon, palette),
        "route": "dual",
        "needs_melee": True,
        "needs_ranged": True,
        "skill_directives": directives,
        "locked_constraints": _build_locked_constraints(
            bp["name"], subject, weapon, palette, appearance, "dual", directives
        ),
    }


def build_constrained_chat_blueprint_prompt(original, room_rules, manifest):
    """Augment chat_form.blueprint_prompt with the Coordinator's locked visual/weapon contract."""
    base_system = chat_form.blueprint_prompt(original, room_rules)
    if not manifest or not manifest.get("locked_constraints"):
        return base_system
    return base_system + "\n\n" + manifest["locked_constraints"]


def coordinate_chat(original, ask, trace, *, room_rules=None, demo=False, settings=None, cancel_event=None,
                    system=None):
    """Run the fast chat Coordinator and return a validated DispatchManifest (or None on graceful fallback)."""
    if cancel_event is not None and cancel_event.is_set():
        raise gen_scheduler.JobCancelledError("生成任务已取消。")

    system = system or chat_coordinator_prompt(original, room_rules)
    if demo:
        manifest = demo_chat_manifest(original)
        with trace.step("协调模型 · 极速派发（离线演示）",
                        messages=[{"role": "system", "content": system}, {"role": "user", "content": original}],
                        worker="coordinator") as stage:
            stage["result"] = {
                "角色名": manifest["name"],
                "锁定主体": manifest["subject"]["name"],
                "锁定武器/器官": manifest["weaponOrOrgan"],
                "预判路线": manifest["route"],
                "并行派发": ["底图绘图员 (base_art)", "3.2 技能蓝图师 (blueprint)"],
            }
        return manifest

    model_override = coordinator_model_override(settings) or None
    prompt = system
    for attempt in range(2):
        if cancel_event is not None and cancel_event.is_set():
            raise gen_scheduler.JobCancelledError("生成任务已取消。")
        try:
            raw = _call_ask(
                ask, prompt, original, "协调模型 · 极速派发", None,
                worker="coordinator", max_tokens=COORDINATOR_MAX_TOKENS,
                model_override=model_override, cancel_event=cancel_event,
            )
        except gen_scheduler.JobCancelledError:
            raise
        except Exception as error:
            with trace.step("协调模型降级（回退至单步蓝图流程）", worker="coordinator") as stage:
                stage["result"] = {"原因": str(error)}
            return None

        try:
            with trace.step("协调模型 · 派发契约校验", worker="coordinator") as stage:
                manifest = validate_chat_manifest(json_object(raw), original)
                stage["result"] = {
                    "角色名": manifest["name"],
                    "锁定主体": manifest["subject"]["name"],
                    "锁定武器/器官": manifest["weaponOrOrgan"],
                    "配色方案": manifest["palette"],
                    "预判路线": manifest["route"],
                    "并行派发": ["底图绘图员 (base_art)", "3.2 技能蓝图师 (blueprint)"],
                }
                return manifest
        except (ValueError, TypeError, ArtError) as error:
            if attempt:
                with trace.step("协调模型降级（回退至单步蓝图流程）", worker="coordinator") as stage:
                    stage["result"] = {"原因": f"契约校验未通过：{error}"}
                return None
            prompt = system + f"\n上次输出未通过校验：{error}\n请严格修正后重新输出纯 JSON。"
    return None


# ---------------------------------------------------------------------------
# Workshop Fast Coordinator + Constrained Action Director
# ---------------------------------------------------------------------------

def can_workshop_fast_path(spec):
    """Appearance-only workshop builds with clear descriptions skip the LLM coordinator completely."""
    return bool(spec.get("appearance_only")) and len(_clean(spec.get("appearance"), 500)) >= 12


def workshop_fast_manifest(spec, *, source="fast_path"):
    """Build a deterministic DispatchManifest for workshop fast-path or offline demo."""
    appearance = chat_form._sanitize_appearance(_clean(spec.get("appearance"), 260)) or spec["name"]
    if spec.get("appearance_only"):
        weapon = "无额外武器（纯外观形态）"
    elif spec.get("needs_melee") and spec.get("needs_ranged"):
        weapon = "与外观匹配的近战主武器及远程施法器官"
    elif spec.get("needs_melee"):
        weapon = "与外观匹配的近战主武器或发力肢体"
    else:
        weapon = "与外观匹配的远程武器或施法器官"
    palette = "深色清晰像素外描边 + 高对比亮色视觉焦点"
    silhouette = f"{spec['bodyArchetype']}，剪影利落易辨认"
    subject = {
        "name": spec["name"],
        "kind": "工坊自定义形态",
        "category": "工坊自定义形态",
        "appearance": appearance,
        "standalone": False,
    }
    route = _route_from_flags(spec["needs_melee"], spec["needs_ranged"])
    base_prompt = _compose_base_prompt(
        spec["name"], appearance, "" if spec["appearance_only"] else weapon, palette,
        body_archetype=spec["bodyArchetype"],
    )
    return {
        "pipeline": "workshop",
        "source": source,
        "name": spec["name"],
        "subject": subject,
        "weaponOrOrgan": weapon,
        "palette": palette,
        "silhouette": silhouette,
        "appearance": appearance,
        "base_prompt": base_prompt,
        "route": route,
        "needs_melee": spec["needs_melee"],
        "needs_ranged": spec["needs_ranged"],
        "skill_directives": workshop_form._spec_brief_text(spec),
        "locked_constraints": _build_locked_constraints(
            spec["name"], subject, weapon, palette, appearance, route, ""
        ),
    }


def workshop_coordinator_prompt(spec):
    """Lightweight coordinator prompt for Workshop: lock visual/weapon contract in 1-2s."""
    system = (
        "你是 2.5D 等距像素动作游戏《魔女小屋》的【工坊快速协调模型】。\n"
        "玩家已在工坊配置好全部精确数值与技能机制。你的唯一任务是快速锁定「角色外观与固定武器/器官契约」，"
        "让「30帧底图绘图员」与「攻击动作分镜师」可以立即并行工作，且保证画风、配色与武器 100% 统一。\n"
        "硬性规则：\n"
        "1. 忠实保留玩家外观描述；若玩家未指定武器，根据工坊近战/远程技能补全最自然的随身武器或发力器官。\n"
        "2. basePrompt（60-130字）只写角色静态与行走外观及已手持/附着的武器，严禁出现地板、地砖、底座、草地或阴影词。\n"
        "3. 只输出纯 JSON，不要 Markdown，不要多余解释。"
    )
    user = (
        f"工坊角色简报：\n{workshop_form._spec_brief_text(spec)}\n\n"
        "严格输出以下 JSON 结构：\n"
        "{\n"
        '  "category": "生物/人形/魔物/机偶/器物之一",\n'
        '  "silhouette": "15-35字高辨识度剪影特征",\n'
        '  "weaponOrOrgan": "待机与攻击严格共享的武器或施法器官",\n'
        '  "palette": "2-4种高对比主辅配色与高光色",\n'
        '  "basePrompt": "60-130字纯净像素外观定稿描述（含固定武器与深色外描边）"\n'
        "}"
    )
    return system, user


def validate_workshop_manifest(raw_text, spec):
    """Validate Coordinator JSON for Workshop builds."""
    data = workshop_form._extract_json(raw_text) if isinstance(raw_text, str) else raw_text
    if not isinstance(data, dict):
        raise workshop_form.WorkshopError("工坊协调器返回的数据结构无效。")
    category = _clean(data.get("category"), 24) or "角色"
    silhouette = _clean(data.get("silhouette"), 120) or spec["bodyArchetype"]
    weapon = _normalize_weapon(data.get("weaponOrOrgan")) or ("" if spec["appearance_only"] else "随身武器")
    palette = chat_form._sanitize_appearance(_clean(data.get("palette"), 100)) or "深色清晰像素外描边配高对比亮色点缀"
    appearance = chat_form._sanitize_appearance(_clean(data.get("basePrompt"), 320))
    if len(appearance) < 12:
        appearance = chat_form._sanitize_appearance(spec["appearance"]) or spec["name"]
    subject = {
        "name": spec["name"],
        "kind": category,
        "category": category,
        "appearance": appearance,
        "standalone": False,
    }
    route = _route_from_flags(spec["needs_melee"], spec["needs_ranged"])
    base_prompt = _compose_base_prompt(
        spec["name"], appearance, "" if spec["appearance_only"] else weapon, palette,
        body_archetype=spec["bodyArchetype"],
    )
    return {
        "pipeline": "workshop",
        "source": "coordinator",
        "name": spec["name"],
        "subject": subject,
        "weaponOrOrgan": weapon,
        "palette": palette,
        "silhouette": silhouette,
        "appearance": appearance,
        "base_prompt": base_prompt,
        "route": route,
        "needs_melee": spec["needs_melee"],
        "needs_ranged": spec["needs_ranged"],
        "skill_directives": workshop_form._spec_brief_text(spec),
        "locked_constraints": _build_locked_constraints(
            spec["name"], subject, weapon, palette, appearance, route, ""
        ),
    }


def coordinate_workshop(spec, ask, trace, *, demo=False, settings=None, cancel_event=None):
    """Coordinate a Workshop build: 0ms fast-path for appearance-only, or fast LLM lock for combat builds."""
    if cancel_event is not None and cancel_event.is_set():
        raise gen_scheduler.JobCancelledError("生成任务已取消。")

    if demo:
        manifest = workshop_fast_manifest(spec, source="demo")
        with trace.step("工坊协调模型 · 极速派发（离线演示）", worker="coordinator") as stage:
            stage["result"] = {
                "角色名": manifest["name"],
                "派发方式": "离线演示契约",
                "锁定武器/器官": manifest["weaponOrOrgan"],
                "路线": spec["route_label"],
            }
        return manifest

    if can_workshop_fast_path(spec):
        manifest = workshop_fast_manifest(spec, source="fast_path")
        with trace.step("工坊协调器 · 纯外观极速直通（0ms 免调用）", worker="coordinator") as stage:
            stage["result"] = {
                "角色名": manifest["name"],
                "派发方式": "纯外观规则直通（跳过协调模型与动作分镜）",
                "外观定稿": manifest["appearance"],
            }
        return manifest

    system, user = workshop_coordinator_prompt(spec)
    model_override = coordinator_model_override(settings) or None
    try:
        raw = _call_ask(
            ask, system, user, "工坊协调模型 · 锁定视觉与武器契约", None,
            worker="coordinator", max_tokens=COORDINATOR_MAX_TOKENS,
            model_override=model_override, cancel_event=cancel_event,
        )
        with trace.step("校验工坊协调契约", worker="coordinator") as stage:
            manifest = validate_workshop_manifest(raw, spec)
            stage["result"] = {
                "角色名": manifest["name"],
                "锁定武器/器官": manifest["weaponOrOrgan"],
                "配色方案": manifest["palette"],
                "并行派发": (
                    ["30帧底图绘图员 (base_art)"]
                    if spec["appearance_only"]
                    else ["30帧底图绘图员 (base_art)", "工坊动作分镜师 (action_director)"]
                ),
            }
            return manifest
    except gen_scheduler.JobCancelledError:
        raise
    except Exception as error:
        with trace.step("工坊协调模型降级（回退至单步美术总监）", worker="coordinator") as stage:
            stage["result"] = {"原因": str(error)}
        return None


def workshop_action_director_prompt(spec, manifest):
    """Build a focused prompt for Sub-Agent B (Workshop Action Director) running parallel to Base Art."""
    schema_parts = []
    if spec["needs_melee"]:
        schema_parts.extend([
            '  "meleeArt": {',
            '    "title": "2-6字近战招式名",',
            '    "motion": "25-60字：严格使用已锁定武器/器官施展的5帧挥击/蓄力/突进/砸地肢体动作描述",',
            '    "origin": "6-16字：攻击释放点位于已锁定武器或身体何处",',
            '    "effect": "25-55字：第6列纯独立近战特效（不含角色身体），匹配判定形状与元素机制",',
            f'    "placement": "{spec["primary_melee"]["placement"]}（ground 表示地面落点中心，body 表示随角色前方释放）"',
            '  },',
        ])
    if spec["needs_ranged"]:
        schema_parts.extend([
            '  "rangedArt": {',
            '    "title": "2-6字远程招式名",',
            '    "motion": "25-60字：严格使用已锁定武器/器官施展的5帧施法或射击肢体动作描述",',
            '    "origin": "6-16字：弹体发出点位于已锁定武器/手部/口部何处",',
            '    "effect": "25-55字：第6列纯独立远程弹体或法阵核心（不含角色身体），高饱和明亮；return须中心对称旋转造型"',
            '  },',
        ])
    schema = "{\n" + "\n".join(schema_parts).rstrip(",") + "\n}"
    system = (
        "你是 2.5D 等距像素动作游戏《魔女小屋》的【动作与特效分镜子 Agent】。\n"
        "角色外观、配色与随身武器已由协调器锁定，底图绘图员正在同步绘制 30 帧底图。\n"
        "请只为工坊已配置的技能槽输出高一致性的 5 帧动作与第 6 列独立像素特效分镜 JSON，严禁更改已锁定的武器或添加未出现的道具。\n"
        "只输出合法 JSON，不要 Markdown 代码块，不要解释文字。"
    )
    user = (
        f"【已锁定视觉契约】\n"
        f"- 角色名：{manifest['name']}\n"
        f"- 外观定稿：{manifest['appearance']}\n"
        f"- 锁定武器/器官：{manifest['weaponOrOrgan']}\n"
        f"- 配色方案：{manifest['palette']}\n\n"
        f"【工坊技能配置】\n{workshop_form._spec_brief_text(spec)}\n\n"
        f"请严格按以下 JSON 结构输出（只输出纯 JSON）：\n{schema}"
    )
    return system, user


def assemble_workshop_plan(manifest, raw_action_text, spec):
    """Merge Coordinator's locked visual contract + Action Director output into a workshop_form director plan."""
    action_data = {}
    if raw_action_text is not None:
        action_data = workshop_form._extract_json(raw_action_text) if isinstance(raw_action_text, str) else raw_action_text
        if not isinstance(action_data, dict):
            action_data = {}
    merged = {
        "subject": {
            "name": manifest["name"],
            "category": manifest["subject"].get("category", "角色"),
            "silhouette": manifest["silhouette"],
            "weaponOrOrgan": manifest["weaponOrOrgan"],
            "palette": manifest["palette"],
        },
        "basePrompt": manifest["appearance"],
        "meleeArt": action_data.get("meleeArt"),
        "rangedArt": action_data.get("rangedArt"),
    }
    return workshop_form.validate_director_plan(merged, spec)
