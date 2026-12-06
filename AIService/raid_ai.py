"""Fast JSON-only in-match AI blueprint endpoints for 1vN Boss Raid mode.

Strictly bypasses the single-threaded image drawing EXECUTOR in server.py:
- POST /v1/raid/hero-evolve   (Hero initial build & Witch Blessing upgrades)
- POST /v1/raid/boss-summon   (Boss custom minion / elite monster blueprints)
- POST /v1/raid/boss-calamity (Boss custom natural-language calamity parameters)
"""
import copy
import json
import re

import chat_form
import workshop_budget
from drawn_animation import json_object

ALL_BINDINGS = ("left_tap", "right_tap", "left_hold", "right_hold")
MAX_HEROES = 8
RAID_MONSTER_LIMIT = 30
BINDING_TO_SLOT = {
    "left_tap": (0, 0),
    "left_hold": (0, 1),
    "right_tap": (1, 0),
    "right_hold": (1, 1),
}
SLOT_TO_BINDING = {v: k for k, v in BINDING_TO_SLOT.items()}

CALAMITY_FIELDS = ("pulse", "moving", "wave", "pull", "ground", "blast")
CALAMITY_STATUSES = (
    "chill", "freeze", "burn", "poison", "slow", "conductive", "oiled",
    "blind", "fear", "silence", "tether", "contagion", "none",
)
_HEAVY_CALAMITY_STATUSES = {"freeze", "silence", "tether", "fear", "contagion"}
_MID_CALAMITY_STATUSES = {"burn", "poison", "chill", "conductive", "oiled", "blind"}

# Keyword -> (effect_kind, trigger, default_params) for fast deterministic synthesis & fallback
_KEYWORD_EFFECTS = (
    (("嘲讽", "拉仇恨", "吸引火力", "挑衅", "taunt"), "taunt", "release", {"duration": 2.4, "radius": 4.8}),
    (("沉默", "禁魔", "封技能", "封口", "silence"), "silence", "hit", {"duration": 1.5}),
    (("锁链", "栓住", "捆绑", "栓系", "铁链", "tether"), "tether", "hit", {"duration": 3.0, "radius": 3.2}),
    (("破魔", "驱散", "碎盾", "破盾", "消魔", "purge"), "purge", "hit", {}),
    (("反弹", "折光", "反射", "镜面", "reflect"), "reflect", "release", {"duration": 1.5}),
    (("冰封", "冻结", "冰冻", "眩晕", "击晕", "麻痹", "石化", "freeze", "stun"), "freeze", "hit", {"duration": 1.1}),
    (("霜寒", "冰霜", "寒冰", "寒霜", "冰气", "凛冬", "chill"), "chill", "hit", {"duration": 2.6, "strength": 30}),
    (("致盲", "闪光", "失明", "黑雾", "烟雾", "目盲", "blind"), "blind", "hit", {"duration": 2.2}),
    (("恐惧", "尖啸", "惊吓", "骇人", "恐吓", "fear"), "fear", "hit", {"duration": 1.2}),
    (("隐身", "潜行", "刺客", "暗影", "匿踪", "伪装", "stealth"), "stealth", "release", {"duration": 2.6, "percent": 22}),
    (("潮湿", "导电", "雷水", "水流", "浸湿", "海浪", "水弹", "雷电", "闪电", "落雷", "conductive"), "conductive", "hit", {"duration": 4.0}),
    (("浸油", "汽油", "燃油", "油污", "泼油", "火油", "oiled"), "oiled", "hit", {"duration": 4.0}),
    (("荆棘", "反伤", "尖刺", "刺甲", "反甲", "thorns"), "thorns", "release", {"duration": 3.2, "percent": 35}),
    (("灵魂链接", "连坐", "分担", "同命", "共担", "soul_link"), "soul_link", "hit", {"duration": 4.0, "strength": 50}),
    (("金身", "凝滞", "无敌雕像", "时停", "无敌", "stasis"), "stasis", "release", {"duration": 2.0}),
    (("磁化", "吸弹", "磁场", "电磁", "引弹", "magnetize"), "magnetize", "release", {"duration": 3.2, "radius": 3.6}),
    (("疫病", "传染", "瘟疫", "扩散", "病毒", "contagion"), "contagion", "hit", {"duration": 4.5, "radius": 2.6}),
    (("中毒", "剧毒", "毒刃", "毒液", "流血", "割裂", "腐蚀", "毒", "poison"), "poison", "hit", {"damage": 3.5, "interval": 0.8, "duration": 3.2}),
    (("燃烧", "灼烧", "火焰", "烈焰", "炎", "火", "burn"), "burn", "hit", {"damage": 4.0, "interval": 0.5, "duration": 1.6}),
    (("减速", "泥沼", "迟缓", "缓慢", "粘液", "slow"), "slow", "hit", {"slow": 32, "duration": 1.8}),
    (("爆炸", "爆破", "爆燃", "炸裂", "轰炸", "blast"), "blast", "hit", {"damage": 16.0, "radius": 1.8}),
    (("定身", "束缚", "缠绕", "禁锢", "藤蔓", "root"), "root", "hit", {"duration": 0.8}),
    (("护盾", "屏障", "石甲", "铁壁", "金钟", "护体", "格挡盾", "shield"), "self_shield", "release", {"strength": 32.0, "duration": 3.2}),
    (("治疗", "回血", "治愈", "圣光", "恢复", "奶", "加血", "复苏", "heal"), "heal", "release", {"healAmount": 34.0, "radius": 4.0}),
    (("吸血", "嗜血", "汲取", "饮血", "生命偷取", "drain"), "drain", "hit", {"percent": 28}),
    (("净化", "解控", "驱邪", "免控", "清负面", "cleanse"), "cleanse", "release", {}),
    (("加速", "神速", "疾跑", "疾风", "移速", "haste"), "haste", "release", {"percent": 30, "duration": 3.5, "radius": 4.0}),
    (("增伤", "狂暴", "加攻", "战吼", "强化攻击", "power"), "power", "release", {"percent": 26, "duration": 3.5, "radius": 4.0}),
    (("攻速", "急速", "狂热", "连射强化", "quick"), "quick", "release", {"percent": 25, "duration": 3.5, "radius": 4.0}),
    (("换位", "移形换影", "互换位置", "swap"), "swap", "hit", {}),
    (("钩子", "拉过来", "拽过来", "抓钩"), "target_blink", "hit", {"distance": 3.2, "moveDirection": 1}),
    (("击飞", "推开", "震退", "弹开"), "target_blink", "hit", {"distance": 2.6, "moveDirection": 0}),
    (("瞬移", "闪现", "闪烁", "瞬步", "跃迁", "blink"), "self_blink", "release", {"distance": 2.8, "moveDirection": 0}),
    (("回溯", "时光倒流", "残影回归", "recall"), "recall", "release", {"duration": 2.5, "percent": 30}),
    (("引力", "聚怪", "黑洞", "牵引", "漩涡", "pull"), "pull", "release", {"strength": 0.65, "radius": 2.4, "duration": 1.8, "interval": 0.45}),
    (("脉冲", "法阵", "结界", "雷池", "持续伤害区", "pulse"), "pulse", "release", {"damage": 7.0, "radius": 2.2, "interval": 0.5, "duration": 2.5}),
    (("风墙", "龙卷", "推进波", "移动法阵", "moving"), "moving", "release", {"damage": 6.5, "radius": 1.8, "interval": 0.5, "duration": 2.5}),
    (("焦土", "沼泽", "冰面", "减速区", "ground"), "ground", "release", {"slow": 38, "radius": 2.5, "duration": 3.2}),
    (("冲击波", "震波", "震地", "踏地", "wave"), "wave", "release", {"damage": 18.0, "radius": 3.8, "duration": 0.65}),
    (("陷阱", "地雷", "捕兽夹", "暗雷", "trap"), "trap", "release", {"damage": 24.0, "radius": 1.4, "duration": 16.0}),
    (("炸弹", "定时", "粘性炸弹", "bomb"), "bomb", "hit", {"damage": 22.0, "radius": 1.9, "duration": 1.8}),
    (("标记", "易伤", "破甲", "弱点", "印记", "mark"), "mark", "hit", {"damage": 7.0, "percent": 22, "duration": 3.0}),
)


def _normalize_bindings(allowed_bindings, max_slots=None):
    valid = [b for b in (allowed_bindings or []) if b in BINDING_TO_SLOT]
    if not valid:
        valid = ["left_tap"]
    if max_slots is not None:
        valid = valid[: max(1, int(max_slots))]
    return valid


def _extract_design_slots(design):
    """Return dict mapping binding_key -> list of nodes belonging to that binding branch."""
    if not isinstance(design, dict):
        return {}, []
    nodes = design.get("nodes") or []
    by_id = {n["id"]: n for n in nodes if isinstance(n, dict) and "id" in n}
    slot_branches = {}
    passive_nodes = []

    def descendants(root_id):
        out = []
        stack = [root_id]
        seen = {root_id}
        while stack:
            cur = stack.pop()
            for n in nodes:
                nid = n.get("id")
                if n.get("parent") == cur and nid not in seen:
                    seen.add(nid)
                    out.append(n)
                    stack.append(nid)
        return out

    for atk in nodes:
        if atk.get("kind") != 3:
            continue
        gest = by_id.get(atk.get("parent"))
        btn = by_id.get(gest.get("parent")) if gest else None
        if not btn or btn.get("parent") != 0:
            continue
        bkey = SLOT_TO_BINDING.get((btn.get("type"), gest.get("type")))
        if not bkey:
            continue
        branch = [btn, gest, atk] + descendants(atk["id"])
        slot_branches[bkey] = copy.deepcopy(branch)

    for trig in nodes:
        if trig.get("kind") == 5 and trig.get("parent") == 0:
            passive_nodes.extend(copy.deepcopy([trig] + descendants(trig["id"])))

    return slot_branches, passive_nodes


def _summarize_design(design):
    if not isinstance(design, dict):
        return "无（初始生成）"
    skills, passives = workshop_budget._resolve_design(design)
    parts = [f"名称:{design.get('name', '勇者')} HP:{design.get('health', 180)} 移速:{design.get('move', 1.0)}"]
    for idx, sk in enumerate(skills):
        if sk is None:
            continue
        bkey = ("left_tap", "left_hold", "right_tap", "right_hold")[idx]
        fx = ",".join(e["kind"] for e in sk["effects"]) or "无"
        kind_s = "地面" if sk["field_only"] else "辅助" if sk["utility"] else ("远程" if sk["flight"] else "近战")
        parts.append(f"[{bkey}] {sk['name']}({kind_s}, 伤{sk['damage']}, CD{sk['cooldown']}s, 效果:{fx})")
    if passives:
        parts.append("被动:" + ",".join(f"{p['trigger']}->{p['kind']}" for p in passives))
    return " | ".join(parts)


def _prune_design_constraints(design, allowed_bindings, allow_passive):
    """Remove any active skill outside allowed_bindings and strip passives if disallowed."""
    allowed_set = set(allowed_bindings)
    nodes = design.get("nodes") or []
    by_id = {n["id"]: n for n in nodes}
    remove_ids = set()

    def mark_subtree(root_id):
        stack = [root_id]
        while stack:
            cur = stack.pop()
            if cur in remove_ids:
                continue
            remove_ids.add(cur)
            for n in nodes:
                if n.get("parent") == cur:
                    stack.append(n["id"])

    for atk in nodes:
        if atk.get("kind") != 3:
            continue
        gest = by_id.get(atk.get("parent"))
        btn = by_id.get(gest.get("parent")) if gest else None
        bkey = SLOT_TO_BINDING.get((btn.get("type"), gest.get("type"))) if (btn and gest) else None
        if bkey not in allowed_set:
            mark_subtree(atk["id"])

    if not allow_passive:
        for trig in nodes:
            if trig.get("kind") == 5 and trig.get("parent") == 0:
                mark_subtree(trig["id"])

    if remove_ids:
        design["nodes"] = [n for n in nodes if n["id"] not in remove_ids]
        workshop_budget._prune_orphan_nodes(design)
    return design


def _merge_preserving_slots(base_design, new_design, allowed_bindings, allow_passive):
    """Keep unmodified existing slots from base_design while grafting new/updated slots from new_design."""
    if not isinstance(base_design, dict) or not base_design.get("nodes"):
        return _prune_design_constraints(new_design, allowed_bindings, allow_passive)

    old_slots, old_passives = _extract_design_slots(base_design)
    new_slots, new_passives = _extract_design_slots(new_design)

    merged_slots = {}
    for bkey in allowed_bindings:
        if bkey in new_slots:
            merged_slots[bkey] = new_slots[bkey]
        elif bkey in old_slots:
            merged_slots[bkey] = old_slots[bkey]

    merged = copy.deepcopy(base_design)
    merged["name"] = base_design.get("name") or new_design.get("name") or "勇者"
    merged["appearance"] = base_design.get("appearance") or new_design.get("appearance") or ""
    merged["health"] = new_design.get("health", base_design.get("health", 180.0))
    merged["move"] = new_design.get("move", base_design.get("move", 1.0))
    merged["dodgeCount"] = new_design.get("dodgeCount", base_design.get("dodgeCount", 3))
    merged["dodgeCooldown"] = new_design.get("dodgeCooldown", base_design.get("dodgeCooldown", 3.0))
    merged["dodgeConfigured"] = True

    rebuilt = []
    next_id = 0
    button_ids = {}

    for bkey in ALL_BINDINGS:
        if bkey not in merged_slots:
            continue
        branch = merged_slots[bkey]
        id_map = {}
        # Ensure parent nodes come before children (btn -> gest -> atk -> trig -> eff)
        branch_sorted = sorted(branch, key=lambda n: {1: 0, 2: 1, 3: 2, 5: 3, 4: 4}.get(n.get("kind", 9), 9))
        for node in branch_sorted:
            old_id = node["id"]
            if node["kind"] == 1:
                btype = node["type"]
                if btype in button_ids:
                    id_map[old_id] = button_ids[btype]
                    continue
                next_id += 1
                button_ids[btype] = next_id
                clone = copy.deepcopy(node)
                clone["id"] = next_id
                clone["parent"] = 0
                id_map[old_id] = next_id
                rebuilt.append(clone)
            else:
                parent_new = id_map.get(node.get("parent"))
                if parent_new is None:
                    continue
                next_id += 1
                clone = copy.deepcopy(node)
                clone["id"] = next_id
                clone["parent"] = parent_new
                id_map[old_id] = next_id
                rebuilt.append(clone)

    chosen_passives = new_passives if (allow_passive and new_passives) else (old_passives if allow_passive else [])
    if chosen_passives:
        id_map = {0: 0}
        for node in sorted(chosen_passives, key=lambda n: 0 if n.get("kind") == 5 else 1):
            parent_new = id_map.get(node.get("parent"))
            if parent_new is None:
                continue
            next_id += 1
            clone = copy.deepcopy(node)
            clone["id"] = next_id
            clone["parent"] = parent_new
            id_map[node["id"]] = next_id
            rebuilt.append(clone)

    merged["nodes"] = rebuilt[: chat_form.MAX_NODES]
    merged["nextNodeId"] = next_id
    merged["appearanceOnly"] = len(merged["nodes"]) == 0
    return _prune_design_constraints(merged, allowed_bindings, allow_passive)


_MELEE_EXPLOSION_RE = re.compile(r"爆炸|爆破|引爆|爆裂|炸开|炸裂|电爆|雷爆|爆燃|\b(?:explosions?|explodes?|explosive)\b", re.IGNORECASE)
_KIND_ALIASES = {
    "melee": "melee", "slash": "melee", "strike": "melee", "sword": "melee", "dash": "melee", "close": "melee",
    "ranged": "ranged", "projectile": "ranged", "shoot": "ranged", "shot": "ranged", "bow": "ranged", "gun": "ranged", "magic": "ranged", "missile": "ranged",
    "field": "field", "aoe": "field", "zone": "field", "area": "field", "ground": "field",
    "utility": "utility", "buff": "utility", "heal": "utility", "support": "utility", "shield": "utility", "defense": "utility",
}
_PURE_UTILITY_EFFECTS = {
    "self_shield", "shield", "heal", "cleanse", "haste", "power", "quick",
    "reflect", "thorns", "stealth", "stasis", "magnetize", "taunt", "self_blink", "blink", "recall",
}
_PURE_FIELD_EFFECTS = {"pulse", "moving", "wave", "pull", "ground", "trap"}


def _fallback_blueprint(prompt, allowed_bindings, allow_passive, skill_point_limit, *, tier="hero", mode="initial"):
    """Rich deterministic blueprint generator when no LLM is configured or LLM fails."""
    text = (prompt or "").strip()
    ranged_words = (
        "远程", "箭", "火球", "法球", "子弹", "飞弹", "射线", "弹幕", "冰锥", "弓", "枪", "炮",
        "投射", "投掷", "飞刀", "手里剑", "飞轮", "回旋", "法杖", "魔弹", "激光", "弹射", "分裂", "穿透", "追踪",
    )
    melee_words = (
        "斩", "剑", "刀", "锤", "斧", "拳", "爪", "枪刺", "突刺", "近战", "冲刺", "突进", "旋风", "重击", "猛击", "居合", "弹反", "招架",
    )
    field_words = ("法阵", "结界", "领域", "陷阱", "地雷", "黑洞", "漩涡", "泥沼", "焦土", "脉冲场", "脉冲")
    support_words = ("治疗", "治愈", "回血", "圣光", "奶", "护盾", "屏障", "铁壁", "净化", "解控", "战吼", "加速", "折光", "金身")

    has_ranged_kw = any(w in text for w in ranged_words)
    has_melee_kw = any(w in text for w in melee_words)
    has_field_kw = any(w in text for w in field_words)
    has_support_kw = any(w in text for w in support_words)

    is_dash = any(w in text for w in ("冲刺", "突进", "冲锋", "突袭", "闪击", "dash"))
    is_multi = any(w in text for w in ("连斩", "乱舞", "连击", "多段", "疾风斩"))
    is_parry = any(w in text for w in ("弹反", "格挡", "招架", "架势", "反击"))
    is_charge = any(w in text for w in ("蓄力", "重斩", "重击", "猛击", "居合", "巨锤"))
    is_circle = any(w in text for w in ("旋风", "周围", "全场", "环形", "范围", "横扫"))
    is_thrust = any(w in text for w in ("突刺", "刺剑", "长枪", "穿刺", "枪出如龙"))

    matched_effects = []
    seen_kinds = set()
    for keywords, kind, trig, params in _KEYWORD_EFFECTS:
        if any(kw in text for kw in keywords) and kind not in seen_kinds:
            seen_kinds.add(kind)
            matched_effects.append({"kind": kind, "trigger": trig, **params})
        if len(matched_effects) >= 3:
            break

    # If zero keywords matched, vary archetype deterministically by prompt hash so different prompts don't collapse into one skill!
    seed = sum(ord(c) * (i + 3) for i, c in enumerate(text or "default"))
    if not matched_effects:
        varied = (
            {"kind": "burn", "trigger": "hit", "damage": 4.0, "interval": 0.5, "duration": 1.6},
            {"kind": "chill", "trigger": "hit", "duration": 2.6, "strength": 30},
            {"kind": "mark", "trigger": "hit", "damage": 7.0, "percent": 22, "duration": 3.0},
            {"kind": "poison", "trigger": "hit", "damage": 3.5, "interval": 0.8, "duration": 3.0},
            {"kind": "drain", "trigger": "hit", "percent": 26},
        )
        matched_effects.append(dict(varied[seed % len(varied)]))
        if not has_ranged_kw and not has_melee_kw:
            has_ranged_kw = (seed % 2 == 1)

    target_bindings = list(allowed_bindings)
    if mode == "unlock_slot" and len(target_bindings) >= 2:
        target_bindings = [target_bindings[-1]]
    elif mode == "upgrade_existing" and len(target_bindings) >= 1:
        if any(w in text for w in ("右键", "副技能", "右短")):
            target_bindings = ["right_tap"] if "right_tap" in target_bindings else [target_bindings[0]]
        elif any(w in text for w in ("长按", "蓄力", "大招")):
            holds = [b for b in target_bindings if b.endswith("_hold")]
            target_bindings = [holds[0]] if holds else [target_bindings[0]]
        else:
            target_bindings = [target_bindings[0]]

    skills = []
    for idx, bkey in enumerate(target_bindings):
        slot_effects = copy.deepcopy(matched_effects if idx == 0 else matched_effects[idx:idx + 1])
        eff_kinds = {e["kind"] for e in slot_effects}

        # Decide skill kind: utility / field / ranged / melee
        util_only = [e for e in slot_effects if e["kind"] in _PURE_UTILITY_EFFECTS]
        if idx == 0 and has_support_kw and not has_melee_kw and not has_ranged_kw and util_only:
            slot_effects = util_only
            skill_kind = "utility"
        elif idx == 0 and has_field_kw and not has_melee_kw and not has_ranged_kw and (eff_kinds & _PURE_FIELD_EFFECTS):
            skill_kind = "field"
        elif (has_ranged_kw and not has_melee_kw) if idx == 0 else (not has_ranged_kw):
            skill_kind = "ranged"
        else:
            skill_kind = "melee"

        short_label = re.sub(r"[，,。！!？?\s]+", "", text)[:6]
        if skill_kind == "utility":
            for e in slot_effects:
                e["trigger"] = "release"
            skills.append({
                "binding": bkey,
                "name": short_label or "圣光赐福",
                "kind": "utility",
                "cooldown": 3.4,
                "effects": slot_effects,
            })
        elif skill_kind == "field":
            field_effs = [e for e in slot_effects if e["kind"] in _PURE_FIELD_EFFECTS]
            if not field_effs:
                field_effs = [{"kind": "pulse", "trigger": "release", "damage": 7.5, "radius": 2.4, "interval": 0.5, "duration": 2.5}]
            for e in slot_effects:
                e["trigger"] = "release"
            skills.append({
                "binding": bkey,
                "name": short_label or "秘法结界",
                "kind": "field",
                "fieldAtAim": True,
                "range": 9.0,
                "cooldown": 3.2,
                "effects": field_effs + [e for e in slot_effects if e not in field_effs],
            })
        elif skill_kind == "ranged":
            if any(w in text for w in ("回旋", "飞轮")):
                flight = "return"
            elif any(w in text for w in ("弹射", "跳弹", "闪电链")):
                flight = "ricochet"
            elif any(w in text for w in ("分裂", "散射", "散弹")):
                flight = "split"
            elif any(w in text for w in ("穿透", "贯穿", "射线", "激光")):
                flight = "pierce"
            else:
                flight = "straight"
            tracking = any(w in text for w in ("追踪", "制导", "锁定", "自动寻敌")) and flight != "return"
            burst = 3 if any(w in text for w in ("三连", "连发", "连射", "弹幕")) else 0
            skills.append({
                "binding": bkey,
                "name": short_label or ("魔导飞弹" if idx == 0 else "奥术追击"),
                "kind": "ranged",
                "damage": (11.0 if burst else 15.0) if tier != "elite" else 22.0,
                "cooldown": 1.05,
                "range": 14.0,
                "speed": 22.0,
                "radius": 0.22,
                "flight": flight,
                "tracking": tracking,
                "rounds": burst,
                "effects": slot_effects,
            })
        else:
            # Never emit melee explosion words or blast on melee
            safe_name = _MELEE_EXPLOSION_RE.sub("烈震", short_label) or ("重装猛击" if tier == "elite" else "魔导斩击")
            for e in slot_effects:
                if e["kind"] == "blast":
                    e["kind"] = "wave"
                    e["trigger"] = "release"
                    e["radius"] = 3.4
                    e["duration"] = 0.65
            if bkey.endswith("_hold") and is_charge:
                melee_act = "charge"
            elif is_charge:
                melee_act = "delayed"
            elif is_parry:
                melee_act = "parry"
            elif is_multi:
                melee_act = "multi"
            elif is_dash:
                melee_act = "dash"
            else:
                melee_act = "normal"
            shape = "circle" if is_circle else ("thrust" if is_thrust else "sector")
            skills.append({
                "binding": bkey,
                "name": safe_name,
                "kind": "melee",
                "action": melee_act,
                "shape": shape,
                "damage": (9.0 if melee_act == "multi" else 19.0) if tier != "elite" else 28.0,
                "cooldown": 0.85 if melee_act == "normal" else 1.15,
                "range": 2.3 if shape == "thrust" else 1.9,
                "angle": 360.0 if shape == "circle" else (26.0 if shape == "thrust" else 100.0),
                "knockback": 0.28,
                "strikes": 3 if melee_act == "multi" else 1,
                "dashDistance": 1.35 if melee_act == "dash" else 0.0,
                "effects": slot_effects,
            })

    passives = []
    if allow_passive:
        if any(w in text for w in ("反伤", "荆棘", "护甲", "重装", "石像鬼")):
            passives.append({"trigger": "onHurtN", "triggerCount": 3, "effects": [{"kind": "thorns", "duration": 3.0, "percent": 35}]})
        elif any(w in text for w in ("闪避", "瞬步", "刺客", "灵巧")):
            passives.append({"trigger": "onDodge", "effects": [{"kind": "haste", "percent": 30, "duration": 2.5, "radius": 3.5}]})
        elif any(w in text for w in ("收割", "击败", "击杀", "嗜血")):
            passives.append({"trigger": "onKill", "effects": [{"kind": "heal", "healAmount": 28, "radius": 3.5}]})
        else:
            passives.append({"trigger": "lowSelfHp", "triggerParam": 35, "triggerCooldown": 12, "effects": [{"kind": "self_shield", "strength": 28, "duration": 3.0}]})

    hp = 180.0
    if tier == "elite":
        hp = min(360.0, 220.0 + (skill_point_limit - 300) * 0.4)
    elif tier == "minion":
        hp = 140.0

    title = "灾厄处刑官" if tier == "elite" else ("深渊魔仆" if tier == "minion" else "魔导勇者")
    if "石像鬼" in text:
        title = "缄默荆棘石像鬼"
    elif "刺客" in text or "小鬼" in text:
        title = "暗影毒刃小鬼"
    elif "弓" in text or "箭" in text:
        title = "寒霜魔弓手"
    elif "冰" in text or "霜" in text:
        title = "霜链魔剑士"

    return {
        "name": title,
        "appearance": f"{(text[:80] or title)}，轮廓鲜明的等距像素魔导战斗形态",
        "health": hp,
        "move": 1.02,
        "dodgeCount": 3 if tier != "minion" else 2,
        "dodgeCooldown": 3.0,
        "skills": skills,
        "passives": passives,
        "witch_reply": f"如你所愿，魔女已将「{text[:24] or '秘法之力'}」铭刻于你的武装之中。",
        "monster_title": title,
        "tint_hex": "#8B5CF6" if tier == "elite" else ("#38BDF8" if "冰" in text else "#EF4444"),
        "spawn_bark": "凡人的咒语，在深渊威压面前毫无意义！" if tier == "elite" else "奉魔王之命，阻截闯入者！",
    }


def _raid_system_prompt(allowed_bindings, allow_passive, skill_point_limit, role_hint, current_summary=""):
    bindings_str = ", ".join(allowed_bindings)
    effects_list = ", ".join(chat_form.EFFECT_TO_ID.keys())
    return (
        f"你是《林间的魔女小屋》1vN魔王讨伐模式的战斗蓝图编译器（{role_hint}）。\n"
        "你必须精确理解玩家的自然语言意图，将其转化为贴合描述的差异化技能机制，严禁千篇一律地输出普通斩击或单一减速！\n"
        "请只输出一个合法 JSON 对象，不要输出任何 Markdown 代码块或额外解释。\n"
        f"严格约束：\n"
        f"1. skills 中每个技能的 binding 必须且只能从 [{bindings_str}] 中选择！（例如若列表只有 left_tap，即使玩家要求远程/治疗/法阵技能，也必须绑定在 left_tap 上！）\n"
        f"2. 技能 kind 必须准确四选一：\n"
        f"   - melee：近战武器/冲刺/连击/重击/弹反（action 可选 normal|dash|multi|delayed|parry|charge，注意 charge 仅限 *_hold 槽，短按槽重击请用 delayed；shape 可选 sector|circle|thrust；近战严禁使用 blast 或含“爆”字的招式名，范围震击请用 wave）。\n"
        f"   - ranged：远程投射物/箭矢/火球/飞轮/激光（flight 可选 straight|pierce|ricochet|split|return，追踪设 tracking:true）。\n"
        f"   - field：地面法阵/脉冲/引力黑洞/陷阱/冲击波/移动风场（设 fieldAtAim:true，effects 含 pulse|pull|wave|ground|moving|trap 且 trigger:\"release\"）。\n"
        f"   - utility：纯治疗/护盾/净化/加速/增伤/折光反弹/荆棘反伤/潜行/凝滞金身/磁化（effects 设 trigger:\"release\"）。\n"
        f"3. 是否允许角色被动(passives): {'允许（0~2条，trigger 可选 onKill|onDodge|onShieldBreak|lowSelfHp|onHurtN）' if allow_passive else '禁止（passives 必须为空数组 []）'}。\n"
        f"4. 技能点数上限: {skill_point_limit} 点。当前已有构筑摘要: {current_summary or '无'}。\n"
        f"5. 可用 effect kind 列表: {effects_list}。\n"
        f"   参数约定：slow 填 slow(15~65) 与 duration；heal 填 healAmount(20~60) 与 radius；self_shield 填 strength(20~60) 与 duration；"
        f"drain/mark/vulnerable/haste/power/quick/thorns/stealth 填 percent(15~45) 与 duration；burn/poison 填 damage(2~8), interval(0.5~0.9), duration。\n"
        "输出 JSON 字段: name, appearance(15~80字外观描述), health, move, dodgeCount, dodgeCooldown, skills, passives, witch_reply(一句话中文台词), monster_title, tint_hex(#RRGGBB), spawn_bark。"
    )


def _call_llm_blueprint(ask_llm, system_prompt, user_prompt):
    if ask_llm is None:
        return None
    try:
        raw_text = ask_llm([
            {"role": "system", "content": system_prompt},
            {"role": "user", "content": user_prompt},
        ])
        if isinstance(raw_text, str):
            raw_text = re.sub(r"<think>.*?</think>", "", raw_text, flags=re.DOTALL | re.IGNORECASE).strip()
        data = json_object(raw_text)
        return data if isinstance(data, dict) else None
    except Exception:
        return None


def _sanitize_blueprint_for_raid(raw_bp, original, allowed_bindings, allow_passive, mode="initial"):
    """Repair common LLM schema quirks BEFORE chat_form.compile_blueprint so valid intents are never dropped or 400'd."""
    orig = (original or "勇者").strip()
    subj = raw_bp.get("subject")
    if not isinstance(subj, str) or not subj.strip() or subj.strip() not in orig:
        raw_bp["subject"] = orig[: min(len(orig), 8)]
    # Use creature in Raid mode so standalone_vehicle / operator strictness never 400s combat prompts
    if raw_bp.get("subjectKind") not in ("creature", "person", "composite"):
        raw_bp["subjectKind"] = "creature"
    app = str(raw_bp.get("appearance") or "").strip()
    if len(app) < 12:
        raw_bp["appearance"] = f"{app or orig}，轮廓清晰的等距像素魔导武装战斗形态"

    if not allow_passive or not isinstance(raw_bp.get("passives"), list):
        raw_bp["passives"] = []

    raw_skills = raw_bp.get("skills")
    if not isinstance(raw_skills, list):
        raw_skills = []

    # Determine preferred slot ordering strictly inside allowed_bindings
    preferred_slots = list(allowed_bindings)
    if mode == "unlock_slot" and len(preferred_slots) >= 2:
        preferred_slots = [preferred_slots[-1]] + preferred_slots[:-1]

    used = set()
    cleaned_skills = []
    for sk in raw_skills[: len(allowed_bindings)]:
        if not isinstance(sk, dict):
            continue
        sk = copy.deepcopy(sk)
        raw_kind = str(sk.get("kind") or sk.get("type") or "").strip().lower()
        kind = _KIND_ALIASES.get(raw_kind, "")
        effs = [e for e in (sk.get("effects") or []) if isinstance(e, dict)]

        if not kind:
            eff_names = {str(e.get("kind") or "").strip().lower() for e in effs}
            if eff_names and eff_names <= _PURE_UTILITY_EFFECTS and float(sk.get("damage") or 0) <= 0:
                kind = "utility"
            elif eff_names & _PURE_FIELD_EFFECTS and float(sk.get("damage") or 0) <= 0:
                kind = "field"
            elif sk.get("flight") or sk.get("speed"):
                kind = "ranged"
            else:
                kind = "melee"
        sk["kind"] = kind

        if "action" not in sk and "meleeAction" in sk:
            sk["action"] = sk["meleeAction"]

        # Force binding into allowed_bindings so compile_blueprint NEVER puts ranged on right_tap when right_tap is locked!
        bkey = str(sk.get("binding") or "").strip()
        if mode == "unlock_slot" and len(raw_skills) == 1 and len(allowed_bindings) >= 2:
            bkey = allowed_bindings[-1]
        if bkey not in allowed_bindings or bkey in used:
            bkey = next((b for b in preferred_slots if b not in used), None)
        if not bkey:
            continue
        used.add(bkey)
        sk["binding"] = bkey

        # Prevent charge on _tap slot from jumping to a locked _hold slot
        if kind == "melee":
            act = str(sk.get("action") or "normal").strip().lower()
            if act == "charge" and not bkey.endswith("_hold"):
                hold_alt = "left_hold" if bkey.startswith("left") else "right_hold"
                if hold_alt in allowed_bindings and hold_alt not in used:
                    used.remove(bkey)
                    bkey = hold_alt
                    used.add(bkey)
                    sk["binding"] = bkey
                else:
                    sk["action"] = "delayed"
            # Strip melee explosion words that trigger combat_design.check_melee_effects ArtError
            for text_key in ("name", "motion", "effectVisual", "effect", "description"):
                if isinstance(sk.get(text_key), str):
                    sk[text_key] = _MELEE_EXPLOSION_RE.sub("震烈", sk[text_key])

        if kind == "ranged" and str(sk.get("flight") or "").strip().lower() == "homing":
            sk["flight"] = "straight"
            sk["tracking"] = True

        # Normalize effect parameters (convert 0..1 floats to 1..100 percentages where chat_form expects percentages)
        fixed_effs = []
        for eff in effs:
            ek = str(eff.get("kind") or "").strip().lower()
            if kind == "melee" and ek == "blast":
                eff["kind"] = "wave"
                eff["trigger"] = "release"
                eff.setdefault("radius", 3.4)
                eff.setdefault("duration", 0.65)
                ek = "wave"
            if ek in _PURE_UTILITY_EFFECTS or (kind in ("field", "utility") and ek in _PURE_FIELD_EFFECTS):
                eff["trigger"] = "release"
            if ek == "slow" and "slow" not in eff:
                val = eff.get("percent", eff.get("strength", 30))
                try:
                    fval = float(val)
                    eff["slow"] = fval * 100.0 if 0.0 < fval <= 1.0 else fval
                except (TypeError, ValueError):
                    eff["slow"] = 30
            if ek in ("drain", "mark", "vulnerable", "haste", "power", "quick", "thorns", "stealth") and "percent" not in eff and "strength" in eff:
                try:
                    fval = float(eff["strength"])
                    eff["percent"] = fval * 100.0 if 0.0 < fval <= 1.0 else fval
                except (TypeError, ValueError):
                    pass
            if ek == "heal" and "healAmount" not in eff:
                eff["healAmount"] = eff.get("damage") or eff.get("strength") or 32.0
            fixed_effs.append(eff)
        sk["effects"] = fixed_effs
        cleaned_skills.append(sk)

    raw_bp["skills"] = cleaned_skills
    return orig


def _compile_raid_blueprint_safe(raw_bp, prompt, rules, allowed_bindings, allow_passive, *, tier="hero", mode="initial"):
    """Sanitize and compile raw_bp; if compile_blueprint raises ArtError or produces 0 skills, repair with fallback."""
    try:
        orig = _sanitize_blueprint_for_raid(raw_bp, prompt, allowed_bindings, allow_passive, mode=mode)
        compiled = chat_form.compile_blueprint(raw_bp, orig, room_rules=rules, auto_fit=False)
        design = compiled["design"]
        skills_resolved, _ = workshop_budget._resolve_design(design)
        if any(s is not None for s in skills_resolved):
            return design, True
    except Exception:
        pass

    fb = _fallback_blueprint(prompt, allowed_bindings, allow_passive, rules["skill_point_limit"], tier=tier, mode=mode)
    orig = _sanitize_blueprint_for_raid(fb, prompt, allowed_bindings, allow_passive, mode=mode)
    compiled = chat_form.compile_blueprint(fb, orig, room_rules=rules, auto_fit=False)
    return compiled["design"], False


def hero_evolve(payload, ask_llm=None):
    """Compile initial or incrementally evolved hero WorkshopDesign strictly within budget & allowed slots."""
    prompt = str(payload.get("prompt") or "").strip()
    mode = str(payload.get("mode") or "initial").strip()
    if mode not in ("initial", "unlock_slot", "upgrade_existing"):
        mode = "initial"
    current_design = payload.get("current_design")
    if not isinstance(current_design, dict) or not current_design.get("nodes"):
        current_design = None
    allowed_bindings = _normalize_bindings(payload.get("allowed_bindings"))
    allow_passive = bool(payload.get("allow_passive", False))
    skill_point_limit = max(80, int(payload.get("skill_point_limit", 115)))
    balance_tuning = str(payload.get("balance_tuning") or "")

    summary = _summarize_design(current_design)
    sys_prompt = _raid_system_prompt(
        allowed_bindings, allow_passive, skill_point_limit,
        role_hint=f"勇者赐福进化({mode})", current_summary=summary,
    )
    user_msg = f"模式: {mode}\n允许键位: {', '.join(allowed_bindings)}\n勇者诉求: {prompt or '强化我的战斗能力'}"

    llm_bp = _call_llm_blueprint(ask_llm, sys_prompt, user_msg)
    used_llm = llm_bp is not None
    raw_bp = llm_bp if used_llm else _fallback_blueprint(
        prompt, allowed_bindings, allow_passive, skill_point_limit, tier="hero", mode=mode
    )

    rules = {
        "skill_point_limit": skill_point_limit,
        "free_mode": False,
        "balance_tuning": balance_tuning,
    }
    design, compiled_ok = _compile_raid_blueprint_safe(
        raw_bp, prompt or "勇者", rules, allowed_bindings, allow_passive, tier="hero", mode=mode
    )
    if not compiled_ok:
        used_llm = False

    if current_design is not None and mode in ("upgrade_existing", "unlock_slot"):
        design = _merge_preserving_slots(current_design, design, allowed_bindings, allow_passive)
    else:
        design = _prune_design_constraints(design, allowed_bindings, allow_passive)

    fitted, _, after, _ = workshop_budget.fit_design_to_budget(design, limit=skill_point_limit, tuning_wire=balance_tuning)
    witch_reply = str(raw_bp.get("witch_reply") or "").strip() or "如你所愿，魔女的赐福已融入你的招式之中。"

    return {
        "status": "ok",
        "ai_source": "llm" if used_llm else "fallback",
        "witch_reply": witch_reply[:120],
        "spent_points": round(float(after["spent"]), 1),
        "limit": skill_point_limit,
        "issue": after.get("issue"),
        "workshop_design": fitted,
    }


def boss_summon(payload, ask_llm=None):
    """Compile a Boss custom minion (1 slot) or calamity elite (up to 4 slots + passive) WorkshopDesign."""
    prompt = str(payload.get("prompt") or "").strip()
    tier = str(payload.get("tier") or "minion").strip().lower()
    if tier not in ("minion", "elite"):
        tier = "minion"
    default_limit = 420 if tier == "elite" else 130
    skill_point_limit = max(90, int(payload.get("skill_point_limit", default_limit)))
    max_slots = max(1, min(4, int(payload.get("max_slots", 4 if tier == "elite" else 1))))
    allowed_bindings = list(ALL_BINDINGS[:max_slots])
    allow_passive = tier == "elite"
    balance_tuning = str(payload.get("balance_tuning") or "")

    sys_prompt = _raid_system_prompt(
        allowed_bindings, allow_passive, skill_point_limit,
        role_hint="魔王召唤灾厄精英" if tier == "elite" else "魔王召唤特化小怪",
    )
    user_msg = f"阶位: {tier}\n允许键位: {', '.join(allowed_bindings)}\n魔王召唤词: {prompt or '暗影守卫'}"

    llm_bp = _call_llm_blueprint(ask_llm, sys_prompt, user_msg)
    used_llm = llm_bp is not None
    raw_bp = llm_bp if used_llm else _fallback_blueprint(
        prompt, allowed_bindings, allow_passive, skill_point_limit, tier=tier, mode="initial"
    )

    rules = {
        "skill_point_limit": skill_point_limit,
        "free_mode": False,
        "balance_tuning": balance_tuning,
    }
    design, compiled_ok = _compile_raid_blueprint_safe(
        raw_bp, prompt or "深渊魔仆", rules, allowed_bindings, allow_passive, tier=tier, mode="initial"
    )
    if not compiled_ok:
        used_llm = False
    design = _prune_design_constraints(design, allowed_bindings, allow_passive)
    fitted, _, after, _ = workshop_budget.fit_design_to_budget(design, limit=skill_point_limit, tuning_wire=balance_tuning)

    title = str(raw_bp.get("monster_title") or fitted.get("name") or ("灾厄领主" if tier == "elite" else "深渊魔仆")).strip()[:16]
    fitted["name"] = title
    tint = str(raw_bp.get("tint_hex") or ("#8B5CF6" if tier == "elite" else "#EF4444")).strip()
    if not re.fullmatch(r"#[0-9A-Fa-f]{6}", tint):
        tint = "#8B5CF6" if tier == "elite" else "#EF4444"
    bark = str(raw_bp.get("spawn_bark") or ("感受深渊的支配吧！" if tier == "elite" else "拦住勇者！")).strip()[:64]

    return {
        "status": "ok",
        "ai_source": "llm" if used_llm else "fallback",
        "tier": tier,
        "monster_title": title,
        "tint_hex": tint,
        "body_scale": 1.45 if tier == "elite" else 1.0,
        "spawn_bark": bark,
        "spent_points": round(float(after["spent"]), 1),
        "limit": skill_point_limit,
        "issue": after.get("issue"),
        "workshop_design": fitted,
    }


def _price_calamity(field_kind, status_kind, duration_rounds, casts_per_round, radius, damage):
    """Compute a fair mana cost (2..10) from calamity scale so stronger spells cost more mana."""
    score = 0.7
    score += max(0.0, (damage - 12.0) / 14.0) * 1.4
    score += max(0.0, (radius - 1.8) / 1.6) * 1.1
    score += max(0, casts_per_round - 1) * 0.55
    score += max(0, duration_rounds - 1) * 1.15
    if field_kind in ("pull", "moving"):
        score += 0.55
    elif field_kind in ("blast", "wave"):
        score += 0.35
    if status_kind in _HEAVY_CALAMITY_STATUSES:
        score += 1.35
    elif status_kind in _MID_CALAMITY_STATUSES:
        score += 0.65
    elif status_kind == "slow":
        score += 0.30
    return max(2, min(10, int(round(score))))


def boss_calamity(payload, ask_llm=None):
    """Map Boss natural language into a controlled AI-custom calamity parameter packet with dynamic mana cost."""
    prompt = str(payload.get("prompt") or "").strip()
    sys_prompt = (
        "你是1vN魔王讨伐模式的天灾参数编译器。仅返回一个JSON对象，包含字段："
        "calamity_name (8字以内中文法术名), "
        "field_kind (pulse|moving|wave|pull|ground|blast), "
        "status_kind (chill|freeze|burn|poison|slow|conductive|oiled|blind|fear|silence|tether|contagion|none), "
        "duration_rounds (1~3整数，持续轮数), "
        "casts_per_round (2~5整数，每轮有限释放次数，放完即结束本轮法术), "
        "interval (1.8~4.5浮点，每次释放间隔秒), radius (1.8~5.0浮点), "
        "damage (12~36浮点), mana_cost (2~10整数，越强/越大/越久越贵), "
        "announcement (20字以内中文全屏预警)。"
    )
    llm_cal = _call_llm_blueprint(ask_llm, sys_prompt, prompt or "落雷风暴")
    used_llm = llm_cal is not None
    raw = llm_cal
    if not raw:
        # Deterministic keyword mapping with hash diversity when no keyword matches
        seed = sum(ord(c) * (i + 5) for i, c in enumerate(prompt or "calamity"))
        field_kind = ("blast", "pulse", "wave", "pull", "moving", "ground")[seed % 6]
        status_kind = ("burn", "chill", "conductive", "poison", "slow")[seed % 5]
        if any(w in prompt for w in ("风墙", "飓风", "横扫", "推进", "龙卷")):
            field_kind = "moving"
        elif any(w in prompt for w in ("黑洞", "引力", "漩涡", "拉扯", "吞噬")):
            field_kind = "pull"
        elif any(w in prompt for w in ("震波", "冲击波", "地震", "海啸")):
            field_kind = "wave"
        elif any(w in prompt for w in ("泥沼", "沼泽", "焦土", "地面", "减速", "油")):
            field_kind = "ground"
        elif any(w in prompt for w in ("脉冲", "雷暴", "闪电", "电", "星陨", "天雷")):
            field_kind = "pulse"
        elif any(w in prompt for w in ("陨", "爆", "轰", "炸", "火球")):
            field_kind = "blast"

        if any(w in prompt for w in ("冰封", "冻结", "极寒", "冰冻")):
            status_kind = "freeze"
        elif any(w in prompt for w in ("锁链", "栓", "捆")):
            status_kind = "tether"
        elif any(w in prompt for w in ("沉默", "禁魔", "封")):
            status_kind = "silence"
        elif any(w in prompt for w in ("恐惧", "噩梦", "尖啸")):
            status_kind = "fear"
        elif any(w in prompt for w in ("致盲", "闪光", "黑雾", "失明")):
            status_kind = "blind"
        elif any(w in prompt for w in ("瘟疫", "疫病", "传染")):
            status_kind = "contagion"
        elif any(w in prompt for w in ("火", "焰", "陨", "焚", "熔", "核爆")):
            status_kind = "burn"
        elif any(w in prompt for w in ("毒", "腐")):
            status_kind = "poison"
        elif any(w in prompt for w in ("雷", "电", "水", "潮")):
            status_kind = "conductive"
        elif any(w in prompt for w in ("油", "沥青")):
            status_kind = "oiled"
        elif any(w in prompt for w in ("冰", "霜", "雪")):
            status_kind = "chill"
        elif any(w in prompt for w in ("慢", "泥", "重", "迟")):
            status_kind = "slow"

        heavy_words = ("毁灭", "末日", "全屏", "灭世", "核爆", "巨大", "超强", "极巨", "终焉")
        light_words = ("小型", "微弱", "轻", "单次", "小范围", "简易")
        is_heavy = any(w in prompt for w in heavy_words)
        is_light = any(w in prompt for w in light_words)
        duration_rounds = 3 if ("3轮" in prompt or "三轮" in prompt or is_heavy) else (1 if ("1轮" in prompt or "一轮" in prompt or is_light) else 2)
        casts_per_round = 5 if is_heavy else (2 if is_light else 3)
        radius = 4.4 if is_heavy else (2.0 if is_light else 2.8)
        damage = 32.0 if is_heavy else (14.0 if is_light else 22.0)
        interval = 2.4 if is_heavy else 3.0

        short_name = (prompt[:8] if prompt else "深渊异象").strip()
        raw = {
            "calamity_name": short_name,
            "field_kind": field_kind,
            "status_kind": status_kind,
            "duration_rounds": duration_rounds,
            "casts_per_round": casts_per_round,
            "interval": interval,
            "radius": radius,
            "damage": damage,
            "announcement": f"魔王天灾降临：{prompt[:18] or '深渊异象'}！",
        }

    field_kind = str(raw.get("field_kind") or "pulse").strip().lower()
    if field_kind not in CALAMITY_FIELDS:
        field_kind = "pulse"
    status_kind = str(raw.get("status_kind") or "none").strip().lower()
    if status_kind not in CALAMITY_STATUSES:
        status_kind = "none"
    duration_rounds = max(1, min(3, int(round(float(raw.get("duration_rounds", 2))))))
    casts_per_round = max(1, min(6, int(round(float(raw.get("casts_per_round", 3))))))
    interval = round(max(1.6, min(4.5, float(raw.get("interval", 2.8)))), 2)
    radius = round(max(1.8, min(5.0, float(raw.get("radius", 2.8)))), 2)
    damage = round(max(12.0, min(36.0, float(raw.get("damage", 22.0)))), 1)
    calamity_name = str(raw.get("calamity_name") or prompt[:10] or "自定义天灾").strip()[:16]
    announcement = str(raw.get("announcement") or f"魔王天灾降临：{calamity_name}！").strip()[:48]

    formula_cost = _price_calamity(field_kind, status_kind, duration_rounds, casts_per_round, radius, damage)
    try:
        llm_cost = int(round(float(raw["mana_cost"]))) if "mana_cost" in raw else formula_cost
    except Exception:
        llm_cost = formula_cost
    # Keep LLM pricing anchored within ±2 of formula_cost so prompts cannot cheat 0-cost nukes
    mana_cost = max(2, min(10, max(formula_cost - 2, min(formula_cost + 2, llm_cost))))

    return {
        "status": "ok",
        "ai_source": "llm" if used_llm else "fallback",
        "calamity_name": calamity_name,
        "field_kind": field_kind,
        "status_kind": status_kind,
        "duration_rounds": duration_rounds,
        "casts_per_round": casts_per_round,
        "interval": interval,
        "radius": radius,
        "damage": damage,
        "mana_cost": mana_cost,
        "announcement": announcement,
    }


CURSE_STATUSES = (
    "cripple", "slow", "silence", "blind", "fear", "freeze", "chill", "tether",
    "poison", "burn", "bomb", "vulnerable", "soul_link", "stasis", "contagion",
    "conductive", "oiled", "none",
)

_CURSE_HEAVY = {"freeze", "silence", "tether", "fear", "bomb", "soul_link", "stasis", "contagion"}
_SUMMON_KEYWORDS = (
    "召唤", "魔物", "小怪", "杂兵", "精英", "领主", "刺客", "骑士", "石像鬼", "骷髅",
    "傀儡", "恶魔", "魔仆", "怪物", "士兵", "弓手", "法师", "巨兽", "守卫", "随从", "波次",
)
_ELITE_KEYWORDS = ("精英", "领主", "巨型", "灾厄", "首领", "大魔", "魔王卫队", "巨兽", "Boss", "BOSS", "最强")
_SWARM_KEYWORDS = ("白盒", "杂兵潮", "普通小怪", "杂兵", "炮灰", "基础小兵")
_CURSE_KEYWORDS = (
    "诅咒", "禁咒", "减益", "禁疗", "血税", "炸弹", "定时炸弹", "连坐", "灵魂链接",
    "沉默", "致盲", "封闪", "重力", "泥沼", "金身", "易伤", "恐惧", "疫病", "传染",
)
_CALAMITY_KEYWORDS = (
    "天灾", "风暴", "风墙", "飓风", "龙卷", "落雷", "雷暴", "陨石", "星陨", "流星",
    "黑洞", "引力", "漩涡", "毒障", "毒雾", "火海", "焦土", "冰锥", "暴风雪", "冲击波",
    "震波", "地震", "核爆", "爆破", "区域", "全场", "全屏", "脉冲",
)


def _classify_boss_spell_heuristic(prompt):
    text = (prompt or "").strip()
    s_score = sum(2 for w in _SUMMON_KEYWORDS if w in text)
    c_score = sum(2 for w in _CALAMITY_KEYWORDS if w in text)
    u_score = sum(2 for w in _CURSE_KEYWORDS if w in text)
    if "召唤" in text:
        s_score += 3
    if "诅咒" in text or "禁咒" in text or "血税" in text or "禁疗" in text:
        u_score += 3
    if "天灾" in text or "风暴" in text or "陨" in text or "黑洞" in text or "风墙" in text:
        c_score += 3
    if s_score >= c_score and s_score >= u_score and s_score > 0:
        return "summon"
    if u_score > c_score and u_score > 0:
        return "curse"
    return "calamity"


def _price_curse(primary, secondary, duration, forbid_health, blood_tax):
    """Server/Python mirrored curse formula cost (2..8), without LLM +/-2 jitter."""
    primary = str(primary or "slow").strip().lower()
    if primary not in CURSE_STATUSES or primary == "none":
        primary = "slow"
    secondary = str(secondary or "none").strip().lower()
    if secondary not in CURSE_STATUSES or secondary == primary:
        secondary = "none"
    dur = max(1.5, min(14.0, float(duration if duration else 6.0)))

    cost = 2.0
    cost += 2.0 if primary in _CURSE_HEAVY else 0.8
    if secondary != "none":
        cost += 1.6 if secondary in _CURSE_HEAVY else 0.9
    if forbid_health:
        cost += 1.2
    if blood_tax:
        cost += 2.6
    if dur >= 8.0 and primary in _CURSE_HEAVY:
        cost += 0.8
    return max(2, min(8, int(round(cost))))


def _price_summon(elite, spent_points):
    if elite:
        return 7 if float(spent_points) <= 340.0 else 8
    return 3 if float(spent_points) <= 105.0 else 4


def summon_point_limit(elite, hero_count):
    n = max(1, min(MAX_HEROES, int(hero_count)))
    return min(600, 360 + 60 * n) if elite else 130


def _compile_boss_curse(prompt, ask_llm=None):
    sys_prompt = (
        "你是1vN魔王讨伐模式的魔王诅咒编译器。仅返回一个JSON对象，包含字段："
        "curse_name (8字以内中文诅咒名), "
        "primary_status (cripple|slow|silence|blind|fear|freeze|chill|tether|poison|burn|bomb|vulnerable|soul_link|stasis|contagion|conductive|oiled), "
        "secondary_status (同上列表或none), "
        "duration (2.0~14.0浮点), strength (0.15~0.55浮点), damage (0~38浮点), radius (1.8~4.0浮点), "
        "forbid_health_drops (bool，是否禁止掉落血包), blood_tax (bool，是否勇者施法扣7%血), "
        "mana_cost (2~8整数，越强越贵), announcement (20字以内中文预警)。"
    )
    llm_curse = _call_llm_blueprint(ask_llm, sys_prompt, prompt or "重力泥沼诅咒")
    used_llm = llm_curse is not None
    raw = llm_curse
    if not raw:
        p = prompt or ""
        primary = "slow"
        secondary = "none"
        forbid_heal = any(w in p for w in ("禁疗", "腐败", "无回血", "禁止治疗"))
        blood_tax = any(w in p for w in ("血税", "施法扣血", "献祭", "血契"))
        if blood_tax:
            primary, secondary = "vulnerable", "none"
        elif forbid_heal:
            primary, secondary = "poison", "slow"
        elif any(w in p for w in ("炸弹", "猜忌", "定时")):
            primary = "bomb"
        elif any(w in p for w in ("连坐", "灵魂链接", "分担")):
            primary = "soul_link"
        elif any(w in p for w in ("金身", "凝滞", "孤立")):
            primary = "stasis"
        elif any(w in p for w in ("沉默", "禁魔", "封技")):
            primary = "silence"
        elif any(w in p for w in ("冰封", "冻结", "冰冻")):
            primary = "freeze"
        elif any(w in p for w in ("锁链", "栓", "捆")):
            primary = "tether"
        elif any(w in p for w in ("恐惧", "噩梦", "惊吓")):
            primary = "fear"
        elif any(w in p for w in ("致盲", "黑雾", "失明")):
            primary = "blind"
        elif any(w in p for w in ("疫病", "传染", "瘟疫")):
            primary, secondary = "contagion", "poison"
        elif any(w in p for w in ("封闪", "重力", "泥沼")):
            primary, secondary = "cripple", "slow"
        elif any(w in p for w in ("易伤", "破甲")):
            primary = "vulnerable"
        elif any(w in p for w in ("火", "灼烧", "燃烧")):
            primary = "burn"
        elif any(w in p for w in ("毒",)):
            primary = "poison"
        elif any(w in p for w in ("冰", "霜")):
            primary = "chill"
        if secondary == "none":
            if primary != "slow" and any(w in p for w in ("减速", "迟缓", "泥沼")):
                secondary = "slow"
            elif primary != "silence" and any(w in p for w in ("沉默", "禁魔")):
                secondary = "silence"
            elif primary != "blind" and any(w in p for w in ("致盲", "失明")):
                secondary = "blind"
            elif primary != "vulnerable" and any(w in p for w in ("易伤", "破甲")):
                secondary = "vulnerable"
        raw = {
            "curse_name": (p[:10] if p else "深渊诅咒").strip(),
            "primary_status": primary,
            "secondary_status": secondary,
            "duration": 10.0 if primary in ("cripple", "slow", "soul_link", "vulnerable", "poison") else (6.0 if primary == "bomb" else 3.2),
            "strength": 0.35 if primary in ("slow", "chill") else 0.50,
            "damage": 34.0 if primary == "bomb" else (4.0 if primary in ("poison", "burn") else 0.0),
            "radius": 2.8,
            "forbid_health_drops": forbid_heal,
            "blood_tax": blood_tax,
            "announcement": f"魔王施加诅咒：{p[:18] or '深渊禁咒'}！",
        }

    primary = str(raw.get("primary_status") or "slow").strip().lower()
    if primary not in CURSE_STATUSES or primary == "none":
        primary = "slow"
    secondary = str(raw.get("secondary_status") or "none").strip().lower()
    if secondary not in CURSE_STATUSES or secondary == primary:
        secondary = "none"
    duration = round(max(1.5, min(14.0, float(raw.get("duration", 6.0)))), 1)
    strength = round(max(0.15, min(0.60, float(raw.get("strength", 0.30)))), 2)
    damage = round(max(0.0, min(40.0, float(raw.get("damage", 0.0)))), 1)
    radius = round(max(1.8, min(4.5, float(raw.get("radius", 2.6)))), 2)
    forbid_health = bool(raw.get("forbid_health_drops", False))
    blood_tax = bool(raw.get("blood_tax", False))
    curse_name = str(raw.get("curse_name") or (prompt or "深渊诅咒")[:10]).strip()[:16]
    announcement = str(raw.get("announcement") or f"魔王诅咒降临：{curse_name}！").strip()[:48]

    formula_cost = _price_curse(primary, secondary, duration, forbid_health, blood_tax)
    try:
        llm_cost = int(round(float(raw["mana_cost"]))) if "mana_cost" in raw else formula_cost
    except Exception:
        llm_cost = formula_cost
    mana_cost = max(2, min(8, max(formula_cost - 2, min(formula_cost + 2, llm_cost))))

    return {
        "ai_source": "llm" if used_llm else "fallback",
        "curse_name": curse_name,
        "primary_status": primary,
        "secondary_status": secondary,
        "duration": duration,
        "strength": strength,
        "damage": damage,
        "radius": radius,
        "forbid_health_drops": forbid_health,
        "blood_tax": blood_tax,
        "mana_cost": mana_cost,
        "announcement": announcement,
    }


def boss_spell(payload, ask_llm=None):
    """Unified single-prompt Boss Spell compiler: auto-routes to summon / calamity / curse with dynamic mana cost."""
    prompt = str(payload.get("prompt") or "").strip()
    hero_count = max(1, min(MAX_HEROES, int(payload.get("hero_count", 1))))
    balance_tuning = str(payload.get("balance_tuning") or "")

    spell_type = None
    summon_tier = None
    if ask_llm is not None:
        route_prompt = (
            "你是1vN魔王讨伐模式的法术路由器。根据魔王的一句话指令，判断法术类型，仅返回JSON："
            "{\"spell_type\": \"summon|calamity|curse\", \"summon_tier\": \"swarm|minion|elite\"}。"
            "说明：提到召唤怪物/小兵/刺客/精英/魔仆选 summon（杂兵选swarm，普通特化怪选minion，精英/领主/巨兽选elite）；"
            "提到给勇者施加debuff/禁疗/血税/炸弹/沉默/连坐/诅咒选 curse；"
            "提到风暴/陨石/风墙/黑洞/雷暴/火海/冲击波/地形区域攻击选 calamity。"
        )
        routed = _call_llm_blueprint(ask_llm, route_prompt, prompt or "召唤暗影小怪")
        if isinstance(routed, dict):
            st = str(routed.get("spell_type") or "").strip().lower()
            if st in ("summon", "calamity", "curse"):
                spell_type = st
            tier_cand = str(routed.get("summon_tier") or "").strip().lower()
            if tier_cand in ("swarm", "minion", "elite"):
                summon_tier = tier_cand

    if spell_type is None:
        spell_type = _classify_boss_spell_heuristic(prompt)

    if spell_type == "summon":
        if summon_tier is None:
            if any(w in prompt for w in _ELITE_KEYWORDS):
                summon_tier = "elite"
            elif any(w in prompt for w in _SWARM_KEYWORDS):
                summon_tier = "swarm"
            else:
                summon_tier = "minion"

        if summon_tier == "swarm":
            count = min(3 * hero_count, RAID_MONSTER_LIMIT)
            return {
                "status": "ok",
                "spell_type": "summon",
                "spell_name": "深渊杂兵潮",
                "mana_cost": 2,
                "summary": f"召唤 {count} 只白盒杂兵冲锋",
                "summon_tier": "swarm",
                "whitebox_wave": True,
                "elite": False,
                "monster_title": "深渊杂兵潮",
                "tint_hex": "#EF4444",
                "body_scale": 1.0,
                "spawn_bark": "碾碎勇者！",
                "spent_points": 0.0,
                "workshop_design": None,
            }

        elite = summon_tier == "elite"
        limit = summon_point_limit(elite, hero_count)
        max_slots = 4 if elite else 1
        res = boss_summon({
            "prompt": prompt,
            "tier": "elite" if elite else "minion",
            "skill_point_limit": limit,
            "max_slots": max_slots,
            "balance_tuning": balance_tuning,
        }, ask_llm=ask_llm)
        mana_cost = _price_summon(elite, res["spent_points"])
        return {
            "status": "ok",
            "ai_source": res.get("ai_source", "fallback"),
            "spell_type": "summon",
            "spell_name": res["monster_title"],
            "mana_cost": mana_cost,
            "summary": f"{'灾厄精英' if elite else '特化魔仆'} · {res['spent_points']:g}点构筑",
            "summon_tier": summon_tier,
            "whitebox_wave": False,
            "elite": elite,
            "monster_title": res["monster_title"],
            "tint_hex": res["tint_hex"],
            "body_scale": res["body_scale"],
            "spawn_bark": res["spawn_bark"],
            "spent_points": res["spent_points"],
            "limit": limit,
            "workshop_design": res["workshop_design"],
        }

    if spell_type == "curse":
        curse = _compile_boss_curse(prompt, ask_llm=ask_llm)
        parts = [curse["primary_status"]]
        if curse["secondary_status"] != "none":
            parts.append(curse["secondary_status"])
        if curse["forbid_health_drops"]:
            parts.append("禁掉血包")
        if curse["blood_tax"]:
            parts.append("施法血税")
        return {
            "status": "ok",
            "ai_source": curse.get("ai_source", "fallback"),
            "spell_type": "curse",
            "spell_name": curse["curse_name"],
            "mana_cost": curse["mana_cost"],
            "summary": f"诅咒效果: {'+'.join(parts)} · 持续 {curse['duration']:g}s",
            "curse": curse,
        }

    cal = boss_calamity({"prompt": prompt}, ask_llm=ask_llm)
    return {
        "status": "ok",
        "ai_source": cal.get("ai_source", "fallback"),
        "spell_type": "calamity",
        "spell_name": cal["calamity_name"],
        "mana_cost": cal["mana_cost"],
        "summary": f"天灾({cal['field_kind']}/{cal['status_kind']}) · 持续{cal['duration_rounds']}轮 · 每轮{cal['casts_per_round']}次",
        "calamity": cal,
    }


def boss_plan(payload, ask_llm=None):
    """AI Boss strategic planner (/v1/raid/boss-plan): outputs 1..3 spells tailored to hero builds & mana budget."""
    hero_summaries = payload.get("hero_summaries") or []
    if not isinstance(hero_summaries, list):
        hero_summaries = [str(hero_summaries)]
    hero_blob = " | ".join(str(x) for x in hero_summaries)
    boss_mana = max(0, int(payload.get("boss_mana", 4)))
    hero_count = max(1, min(MAX_HEROES, int(payload.get("hero_count", max(1, len(hero_summaries))))))
    round_num = max(1, int(payload.get("round", 1)))
    personality = str(payload.get("personality") or "berserk").strip().lower()
    if personality not in ("berserk", "control", "attrition"):
        personality = "berserk"
    balance_tuning = str(payload.get("balance_tuning") or "")

    if boss_mana < 2:
        return {"status": "ok", "personality": personality, "spells": [], "total_mana": 0}

    prompts = []
    if ask_llm is not None:
        sys_p = (
            "你是1vN魔王讨伐模式的AI魔王战术大脑。根据勇者构筑摘要、当前法力与性格，输出1~3句中文施法指令。"
            "仅返回JSON：{\"prompts\": [\"指令1\", \"指令2\"]}。"
            "注意每条指令应清晰指向召唤/诅咒/天灾之一，并针对勇者弱点反制。"
        )
        user_p = (
            f"性格:{personality} | 第{round_num}轮 | 勇者人数:{hero_count} | 当前法力:{boss_mana}\n"
            f"勇者构筑:{hero_blob or '未知'}"
        )
        plan_json = _call_llm_blueprint(ask_llm, sys_p, user_p)
        if isinstance(plan_json, dict) and isinstance(plan_json.get("prompts"), list):
            prompts = [str(p).strip() for p in plan_json["prompts"] if str(p).strip()][:3]

    if not prompts:
        has_heal = any(w in hero_blob for w in ("治疗", "圣光", "回血", "吸血"))
        has_shield = any(w in hero_blob for w in ("护盾", "荆棘", "嘲讽"))
        is_melee_heavy = ("近战" in hero_blob or "斩" in hero_blob) and "飞弹" not in hero_blob

        if has_heal and boss_mana >= 3:
            prompts.append("诅咒勇者禁止治疗并附带剧毒减速")
        if personality == "control":
            prompts.append("降下持续1轮的冰霜封锁脉冲天灾")
            prompts.append("诅咒勇者重力泥沼封闪减速")
            prompts.append("召唤白盒杂兵潮")
        elif personality == "attrition":
            prompts.append("诅咒勇者疫病传染与剧毒" if not has_heal else "降下持续1轮的剧毒焦土天灾")
            prompts.append("召唤会隐身挂毒刃的暗影刺客小怪" if boss_mana >= 4 else "召唤白盒杂兵潮")
            prompts.append("召唤白盒杂兵潮")
        else:  # berserk
            if boss_mana >= 8 and round_num >= 2:
                prompts.append("召唤带破魔驱散与重击的灾厄精英领主" if has_shield else "召唤带火焰冲击波的灾厄精英巨兽")
            elif is_melee_heavy and boss_mana >= 4:
                prompts.append("召唤高速远程冰霜减速魔导弓手小怪")
            else:
                prompts.append("降下持续1轮的星陨烈焰爆破天灾")
            prompts.append("召唤白盒杂兵潮")

    chosen = []
    remaining = boss_mana
    for p in prompts:
        if len(chosen) >= 3 or remaining < 2:
            break
        # Compile without extra nested LLM round-trips when boss_plan already planned prompts
        sp = boss_spell({
            "prompt": p,
            "hero_count": hero_count,
            "balance_tuning": balance_tuning,
        }, ask_llm=None)
        cost = int(sp.get("mana_cost", 4))
        if cost <= remaining:
            chosen.append(sp)
            remaining -= cost

    if not chosen and remaining >= 2:
        chosen.append(boss_spell({
            "prompt": "召唤白盒杂兵潮",
            "hero_count": hero_count,
            "balance_tuning": balance_tuning,
        }, ask_llm=None))
        remaining -= 2

    return {
        "status": "ok",
        "personality": personality,
        "spells": chosen,
        "total_mana": boss_mana - remaining,
    }
