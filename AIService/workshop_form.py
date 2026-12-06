"""Dedicated Workshop character art-direction and slot-aware parallel sprite pipeline.

Independent from the legacy "Ask the Witch" (combat_form.py) pipeline:
- The player has already authored exact gameplay stats, skills, triggers, and pacts in the Workshop.
- Replaces legacy gameplay-design + balance-acceptance LLM loops with a single AI Art Director call.
- Prunes unused attack sheets (appearance_only / melee_only / ranged_only) and runs dual sheets in parallel.
- Packs a clean Unity FormCombat v3 fcMb chunk carrying only the generated melee/ranged artwork sheets and anchors,
  fully compatible with WorkshopAtlas.Make(draft, art) and standalone FormAtlas loading.
"""
import base64
import io
import json
import re
import threading
from PIL import Image

import combat_form
import combat_trace
import chat_form
import drawn_animation
import fox_sheet
import gen_coordinator
import gen_scheduler
import gen_workers
from drawn_animation import ArtError

WORKSHOP_PIPELINE_VERSION = 1

ACTION_LABELS = {
    "normal": "常规挥击",
    "charge": "蓄力重击",
    "dash": "突进位移攻击",
    "multi": "连续多段斩击",
    "delayed": "延时蓄势爆发",
    "parry": "架势格挡反击",
}

SHAPE_LABELS = {
    "sector": "扇形弧光挥斩",
    "thrust": "窄长锐利直刺",
    "circle": "自身周围圆形震荡",
}

FLIGHT_LABELS = {
    "straight": "直线飞弹",
    "pierce": "穿透光矢",
    "ricochet": "折射弹跳晶球",
    "split": "命中分裂星弹",
    "return": "旋转折返飞刃",
    "homing": "追踪引导星灵",
}

TRACKING_LABELS = {
    "enemy": "追踪敌人",
    "ally": "追踪友方（护盾/支援）",
    "self": "折返追踪自身",
}

EFFECT_LABELS = {
    "blink": "瞬移闪现（青蓝星光残影）",
    "swap": "换位折跃（双环时空涟漪）",
    "mark": "破绽印记（金色裂盾符纹）",
    "bomb": "延时爆弹（炽热核心符球）",
    "cripple": "减速削弱（暗紫蚀力锁链）",
    "drain": "生命汲取（绯红吸灵光流）",
    "recall": "位置回溯（星蓝回溯锚影）",
    "heal": "生命治疗（翠绿生机微光）",
    "haste": "疾速增幅（青色流风尾迹）",
    "power": "强击增伤（暖金聚能辉光）",
    "quick": "冷却加速（银白迅捷光环）",
    "shield": "护盾守护（月白晶壁护罩）",
    "burn": "灼烧余烬（赤橙火星烈焰）",
    "poison": "剧毒侵蚀（翠紫毒雾液滴）",
    "freeze": "冰霜冻结（冰蓝棱晶霜花）",
    "stun": "震荡眩晕（金星冲击波纹）",
    "field": "地面法阵（圆形贴地符纹领域）",
    "pull": "引力牵引（螺旋聚拢风涡）",
    "push": "冲击击退（气浪推斥波）",
    "friendlyfire": "友伤契约（危险赤金纹路）",
}

PACT_LABELS = {
    "delay": "魔女契约·延迟生效（蓄势倒计时符文感）",
    "bloodpact": "魔女契约·血契自损（暗红祭仪微光）",
    "self_hurt": "魔女契约·血契自损（暗红祭仪微光）",
    "whiffbacklash": "魔女契约·落空反噬（危险脉冲余波）",
    "vulnerable": "魔女契约·脆甲易伤（锋利高危气场）",
    "glass_cannon": "魔女契约·脆甲狂攻（锋利高危气场）",
    "friendlyfire": "魔女契约·无差别友伤（失控赤金烈焰）",
    "friendly_fire": "魔女契约·无差别余波（失控烈焰感）",
}

BINDING_LABELS = {
    "left_tap": "左键轻按",
    "left_hold": "左键长按",
    "right_tap": "右键轻按",
    "right_hold": "右键长按",
}

PASSIVE_TRIGGER_LABELS = {
    "on_kill": "击败敌人时",
    "after_dodge": "闪避后",
    "shield_break": "护盾破碎时",
    "low_health": "自身低血时",
    "damage_taken": "受击累计时",
}

VALID_ACTIONS = tuple(ACTION_LABELS)
VALID_SHAPES = tuple(SHAPE_LABELS)
VALID_FLIGHTS = tuple(FLIGHT_LABELS)
VALID_TRACKING = ("", "enemy", "ally", "self")

PRESETS = [
    {
        "id": "blink-blade",
        "title": "瞬移重斩剑姬（仅近战）",
        "badge": "仅近战 · 省去远程",
        "spec": {
            "name": "月影剑姬",
            "appearance": "身穿暗夜深蓝轻甲、披着星辉短斗篷、手持细长月光太刀的黑发少女剑士，腰间悬着金色弯月吊坠",
            "health": 215,
            "move": 1.12,
            "dodgeCount": 3,
            "dodgeCooldown": 2.4,
            "appearanceOnly": False,
            "slots": [
                {
                    "binding": "left_hold",
                    "kind": "melee",
                    "action": "charge",
                    "shape": "circle",
                    "reach": 2.3,
                    "angle": 110,
                    "radius": 0.48,
                    "damage": 85,
                    "effects": ["blink", "mark"],
                    "pacts": ["delay"],
                    "triggers": ["release", "hit"],
                }
            ],
            "passives": [
                {"trigger": "after_dodge", "effects": ["haste"]},
            ],
        },
    },
    {
        "id": "boomerang-ranger",
        "title": "毒刃回旋游侠（仅远程）",
        "badge": "仅远程 · 省去近战",
        "spec": {
            "name": "翠影回旋狐",
            "appearance": "披着墨绿林地兜帽斗篷、戴着金色护目镜、手持翠光双翼回旋飞刃的灵巧游侠，尾端有荧绿发光饰带",
            "health": 195,
            "move": 1.16,
            "dodgeCount": 3,
            "dodgeCooldown": 2.2,
            "appearanceOnly": False,
            "slots": [
                {
                    "binding": "right_tap",
                    "kind": "ranged",
                    "flight": "return",
                    "tracking": True,
                    "trackingTarget": "self",
                    "burstCount": 1,
                    "aimedImpact": False,
                    "fieldOnly": False,
                    "damage": 38,
                    "speed": 22,
                    "distance": 11,
                    "effects": ["poison", "haste"],
                    "pacts": [],
                    "triggers": ["hit"],
                }
            ],
            "passives": [],
        },
    },
    {
        "id": "astral-witch",
        "title": "星辉双修魔女（近远并行）",
        "badge": "近远双槽 · 并行加速",
        "spec": {
            "name": "星烛小魔女",
            "appearance": "戴着宽檐午夜蓝尖顶巫师帽、帽檐缀有暖金小星星、穿着星空百褶长袍、手持浮空星晶短杖的小魔女",
            "health": 230,
            "move": 1.02,
            "dodgeCount": 2,
            "dodgeCooldown": 2.6,
            "appearanceOnly": False,
            "slots": [
                {
                    "binding": "left_tap",
                    "kind": "melee",
                    "action": "normal",
                    "shape": "sector",
                    "reach": 1.9,
                    "angle": 105,
                    "radius": 0.42,
                    "damage": 32,
                    "effects": ["power", "burn"],
                    "pacts": [],
                    "triggers": ["hit"],
                },
                {
                    "binding": "right_tap",
                    "kind": "ranged",
                    "flight": "split",
                    "tracking": False,
                    "trackingTarget": "",
                    "burstCount": 2,
                    "aimedImpact": False,
                    "fieldOnly": False,
                    "damage": 24,
                    "speed": 24,
                    "distance": 13,
                    "effects": ["mark", "bomb"],
                    "pacts": [],
                    "triggers": ["hit"],
                },
            ],
            "passives": [
                {"trigger": "shield_break", "effects": ["shield"]},
            ],
        },
    },
    {
        "id": "moon-cat",
        "title": "月夜小黑猫（纯外观极速）",
        "badge": "仅画底图 · 极速省费",
        "spec": {
            "name": "月夜绒猫",
            "appearance": "圆润毛茸茸的午夜黑小猫，脖子系着暖金色铃铛红丝带，双眼是明亮的琥珀金色，尾巴尖端泛着淡青星尘",
            "health": 240,
            "move": 1.05,
            "dodgeCount": 2,
            "dodgeCooldown": 2.5,
            "appearanceOnly": True,
            "slots": [],
            "passives": [],
        },
    },
]


class WorkshopError(RuntimeError):
    pass


def _clean_text(value, limit=400):
    if not isinstance(value, str):
        return ""
    return " ".join(value.split()).strip()[:limit]


def _clamp_float(value, low, high, default):
    try:
        num = float(value)
    except (TypeError, ValueError):
        return default
    if num != num:  # NaN
        return default
    return max(low, min(high, num))


def _clamp_int(value, low, high, default):
    try:
        num = int(round(float(value)))
    except (TypeError, ValueError):
        return default
    return max(low, min(high, num))


def _clean_list(values, allowed=None, limit=8):
    if not isinstance(values, list):
        return []
    out = []
    for item in values:
        text = _clean_text(str(item), 48).lower()
        if not text:
            continue
        if allowed is not None and text not in allowed:
            continue
        if text not in out:
            out.append(text)
        if len(out) >= limit:
            break
    return out


def _body_archetype(health, move, dodge_count):
    if health >= 280 and move <= 0.96:
        return "重装沉稳体型（护甲厚实、轮廓扎实稳重、重心偏低）"
    if move >= 1.12 or dodge_count >= 3:
        return "轻盈敏捷体型（线条修长利落、披风或饰带富有动态飘逸感）"
    if health <= 185:
        return "精巧脆皮体型（身形纤细灵巧、突出武器/法器与视觉焦点）"
    return "均衡标准战斗体型（比例协调、轮廓清晰好辨认）"


def _infer_role_style(spec):
    health = spec["health"]
    move = spec["move"]
    has_melee = spec["needs_melee"]
    has_ranged = spec["needs_ranged"]
    if health >= 275:
        role = "vanguard"
    elif has_ranged and not has_melee:
        role = "ranger"
    elif move >= 1.12:
        role = "skirmisher"
    elif any("shield" in s["effects"] or "heal" in s["effects"] for s in spec["slots"]):
        role = "warden"
    else:
        role = "fighter"

    all_effects = {e for s in spec["slots"] for e in s["effects"]}
    if "blink" in all_effects or "swap" in all_effects or move >= 1.12:
        style = "mobile"
    elif "mark" in all_effects or "bomb" in all_effects or any(s.get("action") == "charge" for s in spec["melee_slots"]):
        style = "burst"
    elif "freeze" in all_effects or "stun" in all_effects or "cripple" in all_effects or "field" in all_effects:
        style = "control"
    elif "drain" in all_effects or "heal" in all_effects or "shield" in all_effects:
        style = "sustain"
    else:
        style = "balanced"
    return role, style


def _pick_primary_melee(melee_slots):
    if not melee_slots:
        return None
    action_priority = {"charge": 5, "dash": 4, "multi": 3, "delayed": 3, "parry": 2, "normal": 1}
    best = max(
        melee_slots,
        key=lambda s: (action_priority.get(s["action"], 0), s["damage"], len(s["effects"])),
    )
    placement = "ground" if (best["shape"] == "circle" or "field" in best["effects"]) else "body"
    return {**best, "placement": placement}


def _pick_primary_ranged(ranged_slots):
    if not ranged_slots:
        return None
    flight_priority = {"return": 5, "split": 4, "ricochet": 4, "homing": 3, "pierce": 2, "straight": 1}
    return max(
        ranged_slots,
        key=lambda s: (flight_priority.get(s["flight"], 0), s["burstCount"], s["damage"], len(s["effects"])),
    )


def describe_route(spec):
    if spec["appearance_only"]:
        return {
            "route": "appearance_only",
            "route_label": "纯外观极速路线",
            "steps_plan": ["AI 美术总监", "30帧待机/移动底图", "封装工坊 PNG"],
            "drawing_calls": 1,
            "vision_calls": 1,
            "savings_note": "跳过全部攻击动作与释放点定位，仅生成 30 帧基础图集（省去 2–4 次生图与多次视觉调用）",
        }
    if spec["needs_melee"] and spec["needs_ranged"]:
        return {
            "route": "dual_parallel",
            "route_label": "近战 + 远程并行路线",
            "steps_plan": ["AI 美术总监", "30帧待机/移动底图", "近战动作 ∥ 远程动作（并行）", "封装工坊 PNG"],
            "drawing_calls": 3,
            "vision_calls": 3,
            "savings_note": "省略旧版技能数值设计与平衡验收，且近战与远程动作图并行绘制与定位，总耗时大幅缩短",
        }
    if spec["needs_melee"]:
        return {
            "route": "melee_only",
            "route_label": "仅近战精简路线",
            "steps_plan": ["AI 美术总监", "30帧待机/移动底图", "近战动作图 + 释放点", "封装工坊 PNG"],
            "drawing_calls": 2,
            "vision_calls": 2,
            "savings_note": "工坊未配置远程技能，直接跳过远程动作图与定位，同时省略旧版数值设计阶段",
        }
    if spec["needs_ranged"]:
        return {
            "route": "ranged_only",
            "route_label": "仅远程精简路线",
            "steps_plan": ["AI 美术总监", "30帧待机/移动底图", "远程动作图 + 释放点", "封装工坊 PNG"],
            "drawing_calls": 2,
            "vision_calls": 2,
            "savings_note": "工坊未配置近战技能，直接跳过近战动作图与定位，同时省略旧版数值设计阶段",
        }
    return {
        "route": "appearance_only",
        "route_label": "纯外观极速路线（无攻击槽）",
        "steps_plan": ["AI 美术总监", "30帧待机/移动底图", "封装工坊 PNG"],
        "drawing_calls": 1,
        "vision_calls": 1,
        "savings_note": "工坊未启用近战/远程攻击槽，自动走纯外观路线，仅绘制 30 帧基础图集",
    }


def normalize_workshop_spec(raw_spec=None, description=""):
    """Normalize structured Workshop blueprint from Unity or Web Workbench."""
    raw = raw_spec if isinstance(raw_spec, dict) else {}
    fallback_desc = _clean_text(description, 600)
    name = _clean_text(raw.get("name"), 40)
    appearance = _clean_text(raw.get("appearance"), 500)
    if not name and fallback_desc:
        name = fallback_desc.split(" ", 1)[0][:16]
    if not appearance and fallback_desc:
        appearance = fallback_desc
    if not name:
        name = "工坊角色"
    if not appearance:
        appearance = name

    health = round(_clamp_float(raw.get("health"), 80, 600, 230), 1)
    move = round(_clamp_float(raw.get("move"), 0.7, 1.5, 1.0), 2)
    dodge_count = _clamp_int(raw.get("dodgeCount"), 1, 5, 2)
    dodge_cooldown = round(_clamp_float(raw.get("dodgeCooldown"), 0.8, 8.0, 2.5), 2)
    appearance_only = bool(raw.get("appearanceOnly", False))

    slots = []
    raw_slots = raw.get("slots") if isinstance(raw.get("slots"), list) else []
    for item in raw_slots[:8]:
        if not isinstance(item, dict):
            continue
        kind = _clean_text(item.get("kind"), 16).lower()
        if kind not in ("melee", "ranged"):
            continue
        binding = _clean_text(item.get("binding"), 24).lower()
        effects = _clean_list(item.get("effects"), limit=8)
        pacts = _clean_list(item.get("pacts"), limit=4)
        triggers = _clean_list(item.get("triggers"), limit=6)
        if kind == "melee":
            action = _clean_text(item.get("action"), 24).lower()
            if action not in VALID_ACTIONS:
                action = "normal"
            shape = _clean_text(item.get("shape"), 24).lower()
            if shape not in VALID_SHAPES:
                shape = "sector"
            slots.append({
                "binding": binding or "left_tap",
                "kind": "melee",
                "action": action,
                "shape": shape,
                "reach": round(_clamp_float(item.get("reach"), 0.6, 5.0, 1.85), 2),
                "angle": round(_clamp_float(item.get("angle"), 20, 360, 100), 1),
                "radius": round(_clamp_float(item.get("radius"), 0.12, 2.0, 0.42), 2),
                "damage": round(_clamp_float(item.get("damage"), 0, 200, 32), 1),
                "effects": effects,
                "pacts": pacts,
                "triggers": triggers,
            })
        else:
            flight = _clean_text(item.get("flight"), 24).lower()
            if flight not in VALID_FLIGHTS:
                flight = "straight"
            tracking = bool(item.get("tracking", False))
            tracking_target = _clean_text(item.get("trackingTarget"), 16).lower()
            if tracking_target not in VALID_TRACKING:
                tracking_target = ""
            if tracking and not tracking_target:
                tracking_target = "enemy"
            slots.append({
                "binding": binding or "right_tap",
                "kind": "ranged",
                "flight": flight,
                "tracking": tracking,
                "trackingTarget": tracking_target,
                "burstCount": _clamp_int(item.get("burstCount"), 1, 6, 1),
                "aimedImpact": bool(item.get("aimedImpact", False)),
                "fieldOnly": bool(item.get("fieldOnly", False)),
                "damage": round(_clamp_float(item.get("damage"), 0, 200, 24), 1),
                "speed": round(_clamp_float(item.get("speed"), 6, 40, 24), 1),
                "distance": round(_clamp_float(item.get("distance"), 3, 24, 12), 1),
                "effects": effects,
                "pacts": pacts,
                "triggers": triggers,
            })

    passives = []
    raw_passives = raw.get("passives") if isinstance(raw.get("passives"), list) else []
    for item in raw_passives[:6]:
        if not isinstance(item, dict):
            continue
        trigger = _clean_text(item.get("trigger"), 32).lower()
        effects = _clean_list(item.get("effects"), limit=6)
        if trigger or effects:
            passives.append({"trigger": trigger, "effects": effects})

    melee_slots = [s for s in slots if s["kind"] == "melee"]
    ranged_slots = [s for s in slots if s["kind"] == "ranged"]
    needs_melee = (not appearance_only) and len(melee_slots) > 0
    needs_ranged = (not appearance_only) and len(ranged_slots) > 0
    if not needs_melee and not needs_ranged:
        appearance_only = True

    spec = {
        "name": name,
        "appearance": appearance,
        "description": f"{name} · {appearance}" if appearance != name else name,
        "health": health,
        "move": move,
        "dodgeCount": dodge_count,
        "dodgeCooldown": dodge_cooldown,
        "appearanceOnly": appearance_only,
        "appearance_only": appearance_only,
        "bodyArchetype": _body_archetype(health, move, dodge_count),
        "slots": slots,
        "melee_slots": melee_slots,
        "ranged_slots": ranged_slots,
        "passives": passives,
        "needs_melee": needs_melee,
        "needs_ranged": needs_ranged,
        "primary_melee": _pick_primary_melee(melee_slots) if needs_melee else None,
        "primary_ranged": _pick_primary_ranged(ranged_slots) if needs_ranged else None,
    }
    role, style = _infer_role_style(spec)
    spec["role"] = role
    spec["style"] = style
    spec.update(describe_route(spec))
    return spec


def _format_effects(effects):
    if not effects:
        return "无附加机制"
    return "、".join(EFFECT_LABELS.get(e, e) for e in effects)


def _format_pacts(pacts):
    if not pacts:
        return "无"
    return "、".join(PACT_LABELS.get(p, p) for p in pacts)


def _spec_brief_text(spec):
    lines = [
        f"角色名：{spec['name']}",
        f"玩家外观描述：{spec['appearance']}",
        f"基础体质与体型气质：生命 {spec['health']}、移速倍率 {spec['move']}、闪避 {spec['dodgeCount']} 次 → {spec['bodyArchetype']}",
        f"当前生成路线：{spec['route_label']}（需要近战图：{'是' if spec['needs_melee'] else '否'}，需要远程图：{'是' if spec['needs_ranged'] else '否'}）",
    ]
    if spec["primary_melee"]:
        m = spec["primary_melee"]
        lines.append(
            "工坊主近战技能："
            f"[{BINDING_LABELS.get(m['binding'], m['binding'])}] "
            f"动作={ACTION_LABELS.get(m['action'], m['action'])}({m['action']})，"
            f"判定形状={SHAPE_LABELS.get(m['shape'], m['shape'])}({m['shape']})，"
            f"距离={m['reach']}格，伤害={m['damage']}，"
            f"推荐贴地方式={'贴地地面爆发(ground)' if m['placement'] == 'ground' else '随角色身体挥击(body)'}，"
            f"附带机制={_format_effects(m['effects'])}，"
            f"契约={_format_pacts(m['pacts'])}。"
        )
    if spec["primary_ranged"]:
        r = spec["primary_ranged"]
        track_desc = TRACKING_LABELS.get(r["trackingTarget"], "无追踪") if (r["tracking"] or r["trackingTarget"]) else "无追踪"
        burst_desc = f"{r['burstCount']}连射" if r["burstCount"] >= 2 else "单发"
        mode_desc = "纯地面法阵施法" if r["fieldOnly"] else ("瞄准点引爆" if r["aimedImpact"] else "弹道飞行")
        lines.append(
            "工坊主远程技能："
            f"[{BINDING_LABELS.get(r['binding'], r['binding'])}] "
            f"弹道={FLIGHT_LABELS.get(r['flight'], r['flight'])}({r['flight']})，"
            f"{burst_desc}，{track_desc}，形态={mode_desc}，"
            f"附带机制={_format_effects(r['effects'])}，"
            f"契约={_format_pacts(r['pacts'])}。"
        )
    if spec["passives"]:
        p_texts = [
            f"{PASSIVE_TRIGGER_LABELS.get(p['trigger'], p['trigger'])}触发{_format_effects(p['effects'])}"
            for p in spec["passives"]
        ]
        lines.append("角色被动气质：" + "；".join(p_texts))
    return "\n".join(lines)


def director_prompt(spec):
    """Build the single AI Art Director prompt tailored to Workshop builds."""
    schema_parts = [
        '  "subject": {',
        '    "name": "简短角色名",',
        '    "category": "生物/人形/魔物/机偶/器物之一",',
        '    "silhouette": "15-35字轮廓特征，强调深色月夜竞技场上的高辨识度剪影",',
        '    "weaponOrOrgan": "武器或施法器官，必须在待机/走路姿势里就清晰手持或长在身上，不可攻击时凭空出现",',
        '    "palette": "2-4种主辅配色与高光色，确保在深靛蓝月夜地板(#182438)上明暗对比清晰"',
        '  },',
        '  "basePrompt": "60-140字中文外观定稿描述：融合玩家原话、体质体型、固定穿戴、配色、已手持/附着的武器或器官，并强调粗细干净的深色外描边与清晰剪影；只写角色静态与行走外观，不写攻击动作。",',
    ]
    if spec["needs_melee"]:
        schema_parts.extend([
            '  "meleeArt": {',
            '    "title": "2-6字近战招式名",',
            '    "motion": "25-60字：精准贴合工坊近战动作类型与判定形状的5帧挥击/蓄力/突进/砸地肢体动作描述",',
            '    "origin": "6-16字：攻击释放点位于角色身体或武器何处（如太刀刀锋、右爪、脚下法阵中心）",',
            '    "effect": "25-55字：第6列纯独立近战特效画面（不含角色身体），严格匹配扇形弧光/窄长直刺/圆形贴地震波及附带元素机制",',
            f'    "placement": "{spec["primary_melee"]["placement"]}（ground 表示以地面落点为中心的圆环/震波，body 表示随角色前方释放）"',
            '  },',
        ])
    if spec["needs_ranged"]:
        schema_parts.extend([
            '  "rangedArt": {',
            '    "title": "2-6字远程招式名",',
            '    "motion": "25-60字：精准贴合工坊远程弹道/连射/法阵引导的5帧施法或投掷肢体动作描述",',
            '    "origin": "6-16字：弹体发出点位于角色武器/手部/口部何处",',
            '    "effect": "25-55字：第6列纯独立远程弹体或法阵核心画面（不含角色身体），色彩饱和明亮以便引擎提取主色调；若是回旋(return)须呈中心对称旋转刃/轮造型"',
            '  },',
        ])
    schema = "{\n" + "\n".join(schema_parts).rstrip(",") + "\n}"

    system = (
        "你是 2.5D 等距像素动作游戏《魔女小屋》的资深 AI 美术总监。\n"
        "玩家已经在工坊里亲手决定了角色的全部数值与技能机制，你**不需要**发明或修改任何数值、冷却或平衡规则。\n"
        "你的唯一职责是：把玩家的「外观描述 + 体质体型 + 精确工坊技能」翻译成高度统一、可直接交给绘图模型的视觉与动作分镜。\n"
        "严格遵循以下美术准则：\n"
        "1. 忠实保留玩家描述中的外貌、服装、物种和核心武器；若玩家没写武器，请根据工坊技能为其补全最贴切且自然的武器或发力器官。\n"
        "2. 武器/法器必须在 basePrompt（待机/移动图集）中就自然手持或附着在身上，确保攻击图集与底图外观高度一致。\n"
        "3. 游戏战场是深靛蓝月夜地砖，请主动为角色设计深色清晰外描边 + 亮色视觉焦点（如暖金、青蓝、赤橙或月白高光），避免整身糊成暗灰。\n"
        "4. 只输出合法 JSON，不要 markdown 代码块，不要解释文字。"
    )
    user = (
        f"请根据以下工坊角色蓝图，输出视觉与动作分镜 JSON：\n\n"
        f"{_spec_brief_text(spec)}\n\n"
        f"必须严格按以下 JSON 结构输出（只输出纯 JSON）：\n{schema}"
    )
    return system, user


def _extract_json(text):
    cleaned = (text or "").strip()
    if cleaned.startswith("```"):
        cleaned = re.sub(r"^```(?:json)?\s*", "", cleaned)
        cleaned = re.sub(r"\s*```$", "", cleaned)
    try:
        return json.loads(cleaned)
    except ValueError:
        match = re.search(r"\{.*\}", cleaned, re.S)
        if not match:
            raise WorkshopError("美术总监未返回有效 JSON，请重试。")
        try:
            return json.loads(match.group(0))
        except ValueError as error:
            raise WorkshopError("美术总监返回的 JSON 格式损坏，请重试。") from error


def validate_director_plan(raw_text, spec):
    data = _extract_json(raw_text) if isinstance(raw_text, str) else raw_text
    if not isinstance(data, dict):
        raise WorkshopError("美术总监返回的数据结构无效。")
    subj = data.get("subject") if isinstance(data.get("subject"), dict) else {}
    subject = {
        "name": _clean_text(subj.get("name"), 32) or spec["name"],
        "category": _clean_text(subj.get("category"), 24) or "角色",
        "silhouette": _clean_text(subj.get("silhouette"), 120) or spec["bodyArchetype"],
        "weaponOrOrgan": _clean_text(subj.get("weaponOrOrgan"), 80) or "随身武器",
        "palette": _clean_text(subj.get("palette"), 100) or "深色清晰描边配高对比亮色点缀",
    }
    base_prompt = _clean_text(data.get("basePrompt"), 360)
    if len(base_prompt) < 12:
        base_prompt = f"{spec['name']}，{spec['appearance']}，{subject['weaponOrOrgan']}，{subject['palette']}，深色清晰外描边"

    plan = {
        "subject": subject,
        "basePrompt": base_prompt,
        "meleeArt": None,
        "rangedArt": None,
    }
    if spec["needs_melee"]:
        m = data.get("meleeArt") if isinstance(data.get("meleeArt"), dict) else {}
        pm = spec["primary_melee"]
        placement = _clean_text(m.get("placement"), 16).lower()
        if placement not in ("ground", "body"):
            placement = pm["placement"]
        if pm["shape"] == "circle":
            placement = "ground"
        plan["meleeArt"] = {
            "title": _clean_text(m.get("title"), 24) or f"{spec['name']}近战",
            "motion": _clean_text(m.get("motion"), 180)
                      or f"使用{subject['weaponOrOrgan']}施展{ACTION_LABELS.get(pm['action'], '近战')}攻击",
            "origin": _clean_text(m.get("origin"), 48) or ("地面落点中心" if placement == "ground" else subject["weaponOrOrgan"]),
            "effect": _clean_text(m.get("effect"), 180)
                      or f"{SHAPE_LABELS.get(pm['shape'], '弧形')}斩击光效，带有{_format_effects(pm['effects'])}质感",
            "placement": placement,
        }
    if spec["needs_ranged"]:
        r = data.get("rangedArt") if isinstance(data.get("rangedArt"), dict) else {}
        pr = spec["primary_ranged"]
        plan["rangedArt"] = {
            "title": _clean_text(r.get("title"), 24) or f"{spec['name']}远程",
            "motion": _clean_text(r.get("motion"), 180)
                      or f"举起{subject['weaponOrOrgan']}向前释放{FLIGHT_LABELS.get(pr['flight'], '飞弹')}",
            "origin": _clean_text(r.get("origin"), 48) or subject["weaponOrOrgan"],
            "effect": _clean_text(r.get("effect"), 180)
                      or f"明亮饱满的{FLIGHT_LABELS.get(pr['flight'], '能量弹')}，带有{_format_effects(pr['effects'])}光效",
        }
    return plan


def build_base_sheet_description(spec, plan):
    """Compose an enriched description for the 30-frame idle/walk base sheet generator."""
    subj = plan["subject"]
    return (
        f"{plan['basePrompt']}。"
        f"体型气质：{spec['bodyArchetype']}；"
        f"固定随身武器/器官：{subj['weaponOrOrgan']}（待机和行走时都保持可见）；"
        f"视觉配色：{subj['palette']}；"
        f"轮廓清晰带深色外描边，在深靛蓝月夜地板上清晰醒目。"
    )


def build_attack_prompt(slot_kind, spec, plan):
    """Build a crisp, mechanics-faithful 5x6 attack sprite-sheet prompt for the configured drawing model."""
    subj = plan["subject"]
    if slot_kind == "melee":
        art = plan["meleeArt"]
        pm = spec["primary_melee"]
        shape_guide = {
            "sector": "第6列独立特效绘制清晰宽阔的扇形月牙斩击弧光，弧口朝向该行角色面朝方向，边缘锐利发光。",
            "thrust": "第6列独立特效绘制锐利窄长的直刺枪芒/突刺光束，顺着该行角色面朝方向拉长爆发，不要画成大圆圈。",
            "circle": "第6列独立特效绘制俯视透视的圆形贴地震荡波/符文冲击环（椭圆压扁感适配 2.5D 地面），完整居中不裁边。",
        }[pm["shape"]]
        action_guide = {
            "charge": "第1-2帧明显后拉蓄力聚光，第3帧全力爆发斩出（峰值打击帧），第4-5帧收势回稳。",
            "dash": "第1-2帧压低重心蓄势前倾，第3帧高速突进/瞬移挥击（峰值打击帧），第4-5帧惯性刹停收招。",
            "multi": "第1-2帧迅捷起手连挥，第3帧交叉连斩爆发（峰值帧），第4-5帧连段收尾。",
            "delayed": "第1-2帧高举武器/聚能蓄势，第3帧重击落点引爆（峰值帧），第4-5帧震荡收势。",
            "parry": "第1-2帧摆出护身架势格挡，第3帧顺势反击挥出（峰值帧），第4-5帧回防收势。",
            "normal": "第1-2帧自然起手后摆，第3帧利落挥出命中（峰值帧），第4-5帧平稳收招。",
        }[pm["action"]]
        effect_tags = _format_effects(pm["effects"])
        return (
            f"请严格参照参考图中角色「{spec['name']}」的画风、比例、配色与细节（{plan['basePrompt']}），"
            f"绘制一张 5 行 × 6 列整齐网格的 2.5D 像素近战攻击精灵图集（纯白背景，无文字，无网格线，角色不越出各自格子）。\n"
            f"{fox_sheet.FACING_CONTRACT}\n"
            f"每行前 5 列（第1-5列）为「{art['title']}」的连续 5 帧角色动作：{art['motion']}。{action_guide}\n"
            f"每行第 6 列只画该方向的独立近战攻击特效（绝对不要画角色身体，只留纯特效本体）：{art['effect']}。\n"
            f"{shape_guide}\n"
            f"视觉融合工坊机制元素：{effect_tags}。保持高对比发光主体与干净深色轮廓，适配暗色月夜战场。"
        )

    art = plan["rangedArt"]
    pr = spec["primary_ranged"]
    flight_guide = {
        "return": "第6列独立特效绘制中心对称、富有旋转动感的回旋飞刃/回旋星轮（上下左右平衡，适合原地高速旋转飞行）。",
        "pierce": "第6列独立特效绘制细长流线型穿透光矢/激光矛，箭头清晰指向该行面朝方向。",
        "ricochet": "第6列独立特效绘制饱满晶莹的弹性高能光球/星弹，边缘带跃动电弧或光晕。",
        "split": "第6列独立特效绘制内部含多枚小晶核的菱形分裂星弹，明亮醒目。",
        "homing": "第6列独立特效绘制灵动尾焰引导星灵/追踪光弹，前端饱满、后端带轻盈光尾。",
        "straight": "第6列独立特效绘制轮廓清晰、色彩饱和的远程能量弹/投掷物，居中不裁边。",
    }[pr["flight"]]
    if pr["fieldOnly"]:
        flight_guide = "第6列独立特效绘制精致的 2.5D 贴地法阵/领域符纹核心，色彩鲜明居中完整。"
    burst_guide = (
        f"第1-2帧瞄准蓄势，第3帧连续发射（{pr['burstCount']}连射姿态），第4帧后坐力衔接，第5帧收势。"
        if pr["burstCount"] >= 2
        else "第1-2帧举起武器/法器瞄准蓄势，第3帧清晰出手释放（峰值发射帧），第4-5帧自然收势。"
    )
    effect_tags = _format_effects(pr["effects"])
    return (
        f"请严格参照参考图中角色「{spec['name']}」的画风、比例、配色与细节（{plan['basePrompt']}），"
        f"绘制一张 5 行 × 6 列整齐网格的 2.5D 像素远程技能精灵图集（纯白背景，无文字，无网格线，角色不越出各自格子）。\n"
        f"{fox_sheet.FACING_CONTRACT}\n"
        f"每行前 5 列（第1-5列）为「{art['title']}」的连续 5 帧施法/射击动作：{art['motion']}。{burst_guide}\n"
        f"每行第 6 列只画该方向的独立弹体/技能特效（绝对不要画角色身体，只留纯弹体或法阵核心）：{art['effect']}。\n"
        f"{flight_guide}\n"
        f"视觉融合工坊机制元素：{effect_tags}。弹体高饱和、清晰明亮，方便在深色夜战场景中一眼识别。"
    )


def demo_director_answer(spec):
    """Deterministic offline Art Director plan for zero-cost workbench testing."""
    plan = {
        "subject": {
            "name": spec["name"],
            "category": "工坊自定义形态",
            "silhouette": f"{spec['bodyArchetype']}，高对比月夜轮廓",
            "weaponOrOrgan": "星辉专属武器",
            "palette": "午夜深蓝底色 + 暖金主高光 + 星青技能点缀",
        },
        "basePrompt": f"{spec['name']}，{spec['appearance']}，深色清晰外描边，在月夜石砖地面轮廓鲜明",
    }
    if spec["needs_melee"]:
        pm = spec["primary_melee"]
        plan["meleeArt"] = {
            "title": f"{ACTION_LABELS.get(pm['action'], '近战')}·{SHAPE_LABELS.get(pm['shape'], '斩击')[:2]}",
            "motion": f"起手蓄势后沿目标方向施展{ACTION_LABELS.get(pm['action'], '近战')}，第3帧全力爆发并收招",
            "origin": "角色脚下地面中心" if pm["placement"] == "ground" else "武器前端锋刃",
            "effect": f"{SHAPE_LABELS.get(pm['shape'], '弧光')}特效，融合{_format_effects(pm['effects'])}",
            "placement": pm["placement"],
        }
    if spec["needs_ranged"]:
        pr = spec["primary_ranged"]
        plan["rangedArt"] = {
            "title": f"{FLIGHT_LABELS.get(pr['flight'], '远程')[:4]}释放",
            "motion": f"抬手瞄准并在第3帧向前发射{FLIGHT_LABELS.get(pr['flight'], '飞弹')}",
            "origin": "武器末端释放口",
            "effect": f"高饱和{FLIGHT_LABELS.get(pr['flight'], '飞弹')}本体，融合{_format_effects(pr['effects'])}",
        }
    return json.dumps(plan, ensure_ascii=False, indent=2)


def _locate_slot_anchors(slot_kind, atlas_png, sheet_bytes, skill_art, spec, ask, trace, demo, *,
                         fast_local_anchors=False, worker=None, cancel_event=None, progress=None):
    gen_workers.check_cancelled(cancel_event)
    trace = gen_workers.WorkerTrace(trace, worker, cancel_event)
    is_melee = slot_kind == "melee"
    label = "AI 定位近战释放点" if is_melee else "AI 定位远程释放点"
    event_frame = 2  # 0-based index 2 == column 3 (peak strike/release frame)

    if is_melee and skill_art.get("placement") == "ground":
        anchors = [{"x": 0.5, "y": 0.0}] * 5
        pm = spec["primary_melee"]
        stub = {
            "eventFrame": event_frame,
            "shape": pm["shape"],
            "reach": max(0.5, pm["reach"]),
            "placement": "ground",
        }
        with trace.step("核对近战落地帧与地面中心") as stage:
            try:
                stage["groundImpact"] = combat_form.ground_review(atlas_png, sheet_bytes, stub)
            except gen_scheduler.JobCancelledError:
                raise
            except Exception:
                pass
            stage["result"] = {
                "锚点来源": "地面落点中心（免额外视觉定位调用）",
                "eventFrame": event_frame,
                "anchors": anchors,
            }
            trace.image(stage, "近战五向落地动作图集", sheet_bytes)
        return event_frame, anchors

    if demo:
        anchors = [{"x": 0.5, "y": 0.38}, {"x": 0.64, "y": 0.42}, {"x": 0.72, "y": 0.48},
                   {"x": 0.64, "y": 0.56}, {"x": 0.5, "y": 0.62}]
        with trace.step(f"{label}（离线演示）") as stage:
            stage["result"] = {"eventFrame": event_frame, "anchors": anchors}
        return event_frame, anchors

    if fast_local_anchors:
        with trace.step(f"{label}（极速本地轮廓）") as stage:
            anchors = chat_form._fallback_anchors(sheet_bytes, event_frame, melee=is_melee)
            stage["result"] = {"eventFrame": event_frame, "anchors": anchors}
        return event_frame, anchors

    strip = combat_form.release_reference(sheet_bytes, event_frame)
    system = (
        "你是 2.5D 精灵动画技术美术。给你一张 1 列 5 行的透明图，从上到下分别是角色向下、右下、向右、右上、向上 5 个朝向的攻击释放峰值帧。"
        "请指出每个朝向中攻击/弹体从武器或身体发出的归一化坐标 x, y（0.0 到 1.0，左下角为 0,0，右上角为 1,1）。"
        "只输出合法 JSON：{\"anchors\": [{\"x\": 0.5, \"y\": 0.48}, ...]}（严格 5 个点）。"
    )
    user = (
        f"技能：{skill_art['title']}\n"
        f"释放点描述：{skill_art['origin']}\n"
        f"动作描述：{skill_art['motion']}\n"
        "请给出这 5 个朝向帧的精确释放点坐标 JSON。"
    )
    try:
        raw = gen_workers.bind_worker(ask, worker, cancel_event, progress=progress)(system, user, label, strip)
        with trace.step(f"{label} · 校验") as stage:
            parsed = _extract_json(raw)
            if is_melee:
                anchors = combat_form.resolve_melee_anchors(parsed, sheet_bytes, event_frame)
            else:
                anchors = combat_form.checked_anchors(parsed)
            stage["result"] = {"eventFrame": event_frame, "anchors": anchors}
    except gen_scheduler.JobCancelledError:
        raise
    except Exception:
        with trace.step(f"{label}（本地轮廓回退）") as stage:
            anchors = chat_form._fallback_anchors(sheet_bytes, event_frame, melee=is_melee)
            stage["result"] = {"eventFrame": event_frame, "anchors": anchors}
    return event_frame, anchors


def _generate_slot_sheet(slot_kind, spec, plan, atlas_png, action_reference, ask, draw, progress, trace, demo, *,
                         fast_local_anchors=False, worker=None, cancel_event=None):
    gen_workers.check_cancelled(cancel_event)
    worker_trace = gen_workers.WorkerTrace(trace, worker, cancel_event)
    draw = gen_workers.bind_worker(draw, worker, cancel_event)
    is_melee = slot_kind == "melee"
    cn_name = "近战" if is_melee else "远程"
    skill_art = plan["meleeArt"] if is_melee else plan["rangedArt"]
    prompt = build_attack_prompt(slot_kind, spec, plan)

    if demo:
        sheet_png = combat_trace.demo_sheet("melee" if is_melee else "ranged")
        with worker_trace.step(f"绘制{cn_name}动作图集（离线演示）",
                        messages=[{"role": "user", "content": prompt}]) as stage:
            trace.image(stage, f"演示{cn_name}动作图集", sheet_png)
            stage["preview"] = slot_kind
    else:
        cells, missing = None, {}
        attempt_prompt = prompt
        for attempt in range(2):
            gen_workers.check_cancelled(cancel_event)
            raw_sheet = draw(attempt_prompt, action_reference, slot_kind, f"绘制{cn_name}动作与特效")
            try:
                with worker_trace.step(f"切图并校验{cn_name}动作图集") as stage:
                    cells, missing = fox_sheet.slice_sheet(raw_sheet, fit_canvas=True, attack=True, recover_effects=True)
                    if missing:
                        stage["result"] = {"保留": "已通过的动作帧和特效", "待补绘": list(missing.values())}
                        trace.image(stage, "待补绘前的动作图集", fox_sheet.pack_sheet(cells))
                break
            except ArtError as error:
                if attempt:
                    raise WorkshopError(f"{cn_name}动作图集切图失败：{error}") from error
                attempt_prompt = prompt + f"\n修正上一张图的问题（{error}）。缩小过于靠边的角色和配件，格与格之间留明显空隙。"
        if missing:
            progress(f"正在补绘{cn_name}缺少的独立特效格…")
            eff_ref, columns, rows = fox_sheet.effect_reference(missing)
            repair_stub = {"name": skill_art["title"], "effect": skill_art["effect"]}
            repair_raw = draw(
                combat_form.effect_repair_prompt(repair_stub, slot_kind, missing, columns, rows),
                eff_ref, slot_kind, f"补绘{cn_name}特效", reference_label="待补绘的特效占位图"
            )
            with worker_trace.step(f"合并补绘的{cn_name}特效"):
                fox_sheet.fill_effect_cells(cells, missing, repair_raw, columns, rows)
        with worker_trace.step(f"打包{cn_name}五向动作图集") as stage:
            sheet_png = fox_sheet.pack_sheet(cells)
            if len(sheet_png) > 128 * 1024:
                raise WorkshopError(f"{cn_name}动作图集超过 128 KB 联机传输上限。")
            trace.image(stage, f"成品{cn_name}五向动作与特效", sheet_png)
            stage["preview"] = slot_kind

    event_frame, anchors = _locate_slot_anchors(slot_kind, atlas_png, sheet_png, skill_art, spec, ask, trace, demo,
                                                fast_local_anchors=fast_local_anchors, worker=worker,
                                                cancel_event=cancel_event, progress=progress)
    return {
        "sheet_png": sheet_png,
        "eventFrame": event_frame,
        "anchors": anchors,
        "art": skill_art,
    }


def _build_fcmb_payload(spec, plan, melee_result, ranged_result):
    """Build a 100% Unity FormCombat v3 compatible fcMb JSON dict carrying Workshop artwork."""
    if melee_result is not None:
        pm = spec["primary_melee"]
        art = melee_result["art"]
        action = pm["action"]
        melee_obj = {
            "enabled": True,
            "name": art["title"],
            "motion": art["motion"],
            "origin": art["origin"],
            "effect": art["effect"],
            "shape": pm["shape"],
            "action": action,
            "placement": art["placement"],
            "windup": 0.14,
            "active": 0.12,
            "recovery": 0.22,
            "cooldown": 0.85,
            "damage": max(1.0, pm["damage"]),
            "knockback": 0.35,
            "reach": max(0.5, pm["reach"]),
            "angle": max(20.0, pm["angle"]),
            "radius": max(0.15, pm["radius"]),
            "strikes": 2 if action == "multi" else 0,
            "dashDistance": 1.6 if action == "dash" else 0.0,
            "eventFrame": melee_result["eventFrame"],
            "anchors": melee_result["anchors"],
            "effects": [],
            "sheet": base64.b64encode(melee_result["sheet_png"]).decode(),
        }
    else:
        melee_obj = {"enabled": False}

    if ranged_result is not None:
        pr = spec["primary_ranged"]
        art = ranged_result["art"]
        flight = pr["flight"]
        ranged_obj = {
            "enabled": True,
            "name": art["title"],
            "motion": art["motion"],
            "origin": art["origin"],
            "effect": art["effect"],
            "flight": flight,
            "pierce": flight == "pierce",
            "limitedRange": False,
            "tracking": False,
            "trackingTarget": "",
            "trackingTurnSpeed": 0.0,
            "aimedImpact": False,
            "fieldOnly": False,
            "fieldAtAim": False,
            "windup": 0.14,
            "active": 0.10,
            "recovery": 0.20,
            "cooldown": 0.90,
            "damage": max(1.0, pr["damage"]),
            "knockback": 0.15,
            "speed": max(6.0, pr["speed"]),
            "radius": 0.22,
            "distance": max(4.0, pr["distance"]),
            "burstCount": 0,
            "burstInterval": 0.0,
            "eventFrame": ranged_result["eventFrame"],
            "anchors": ranged_result["anchors"],
            "effects": [],
            "sheet": base64.b64encode(ranged_result["sheet_png"]).decode(),
        }
    else:
        ranged_obj = {"enabled": False}

    return {
        "version": 3,
        "role": spec["role"],
        "style": spec["style"],
        "health": spec["health"],
        "move": spec["move"],
        "melee": melee_obj,
        "ranged": ranged_obj,
    }


def generate(raw_spec, description, ask, draw, base, progress, trace, error_type, *, demo=False,
             settings=None, cancel_event=None, use_coordinator=True):
    """Execute the dedicated Workshop art-generation pipeline and return final PNG bytes."""
    spec = normalize_workshop_spec(raw_spec, description)
    cancel_event = cancel_event if cancel_event is not None else threading.Event()
    gen_workers.check_cancelled(cancel_event)
    workers = gen_workers.ProgressAggregator(progress)
    fast_local = bool((settings or {}).get("fast_local_anchors", False))
    trace.record["workshop_spec"] = spec
    trace.record["route"] = spec["route"]
    trace.record["route_label"] = spec["route_label"]
    trace.save()

    with trace.step("解析工坊角色蓝图与生成路线") as stage:
        stage["result"] = {
            "角色名": spec["name"],
            "生成路线": spec["route_label"],
            "路线说明": spec["savings_note"],
            "体质体型": spec["bodyArchetype"],
            "需要近战图": spec["needs_melee"],
            "需要远程图": spec["needs_ranged"],
            "预计绘图次数": spec["drawing_calls"],
            "预计视觉调用": spec["vision_calls"],
            "主近战槽": spec["primary_melee"],
            "主远程槽": spec["primary_ranged"],
        }

    manifest = None
    if use_coordinator:
        progress("正在协调工坊外观与分镜…")
        manifest = gen_coordinator.coordinate_workshop(spec, ask, trace, demo=demo, settings=settings,
                                                       cancel_event=cancel_event)
    trace.record["coordinator_source"] = manifest["source"] if manifest else ("fallback" if use_coordinator else "disabled")
    trace.save()

    def action_director(report):
        if manifest is None:
            system, user = director_prompt(spec)
            label = "AI 美术总监 · 视觉与动作分镜"
        else:
            system, user = gen_coordinator.workshop_action_director_prompt(spec, manifest)
            label = "工坊动作分镜子 Agent"
        if demo:
            raw = demo_director_answer(spec)
            with trace.step(label + "（离线演示）", worker="action_director",
                            messages=[{"role": "system", "content": system}, {"role": "user", "content": user}]) as stage:
                stage["raw"] = raw
        else:
            raw = gen_workers.bind_worker(ask, "action_director", cancel_event, progress=report)(system, user, label, None)
        with trace.step("校验美术总监分镜", worker="action_director") as stage:
            try:
                result = (gen_coordinator.assemble_workshop_plan(manifest, raw, spec) if manifest is not None
                          else validate_director_plan(raw, spec))
            except WorkshopError as error:
                raise error_type(str(error)) from error
            stage["result"] = result
            return result

    def base_art(report, prompt, subject):
        with trace.step("生成 30 帧角色底图", worker="base_art",
                        messages=[{"role": "user", "content": prompt}]) as stage:
            if not demo:
                return gen_workers.bind_worker(base, "base_art", cancel_event, progress=report)(
                    prompt, subject, local_review=spec["appearance_only"] and manifest is not None)
            atlas = combat_trace.demo_sheet()
            trace.image(stage, "演示 30 帧角色图集", atlas)
            stage["preview"] = "movement"
            return atlas, atlas

    director_task = workers.task("action_director", "工坊动作分镜", action_director)
    if manifest is None:
        plan = director_task()
        gen_workers.check_cancelled(cancel_event)
        subject = {"name": plan["subject"]["name"], "kind": plan["subject"]["category"],
                   "appearance": plan["basePrompt"], "standalone": False}
        atlas_png, reference = workers.task("base_art", "30 帧底图", base_art, build_base_sheet_description(spec, plan), subject)()
    else:
        tasks = {"base_art": workers.task("base_art", "30 帧底图", base_art, manifest["base_prompt"], manifest["subject"])}
        if not spec["appearance_only"]:
            tasks["action_director"] = director_task
        wave = gen_workers.run_parallel_wave(tasks, cancel_event=cancel_event)
        atlas_png, reference = wave["base_art"]
        plan = wave["action_director"] if "action_director" in wave else gen_coordinator.assemble_workshop_plan(manifest, None, spec)

    action_reference = (
        fox_sheet.attack_reference(reference)
        if (not demo and (spec["needs_melee"] or spec["needs_ranged"]))
        else reference
    )

    def slot_art(report, slot):
        return _generate_slot_sheet(slot, spec, plan, atlas_png, action_reference, ask, draw, report, trace, demo,
                                    fast_local_anchors=fast_local, worker=slot + "_art", cancel_event=cancel_event)

    tasks = {slot + "_art": workers.task(slot + "_art", label, slot_art, slot)
             for slot, label in (("melee", "近战动作"), ("ranged", "远程动作")) if spec["needs_" + slot]}
    art = gen_workers.run_parallel_wave(tasks, cancel_event=cancel_event)
    melee_result, ranged_result = art.get("melee_art"), art.get("ranged_art")

    # Step 5: Pack Unity-compatible PNG with fcMb chunk
    progress("正在封装工坊角色 PNG 图集…")
    gen_workers.check_cancelled(cancel_event)
    payload = _build_fcmb_payload(spec, plan, melee_result, ranged_result)
    try:
        final_png = combat_form.embed(atlas_png, payload)
    except Exception as error:
        raise error_type(f"封装角色图集失败：{error}") from error

    with trace.step("封装工坊角色 PNG 完成") as stage:
        trace.image(stage, "成品角色底图（已内嵌工坊动作资源）", final_png)
        stage["preview"] = "movement"
        stage["result"] = {
            "角色名": spec["name"],
            "路线": spec["route_label"],
            "成品大小KB": round(len(final_png) / 1024.0, 1),
            "包含近战图": melee_result is not None,
            "包含远程图": ranged_result is not None,
            "省去步骤": spec["savings_note"],
        }
    return final_png
