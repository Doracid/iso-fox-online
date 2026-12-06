"""3.2 Direct-Chat Character Generation Pipeline ("Ask the Witch" / 黑米粥).

Replaces the legacy 3.1 multi-stage v3 pipeline with a unified 3.2 native pipeline:
1. Single AI Blueprint Designer call producing semantic character + skill + passive JSON.
2. Deterministic Python compiler translating the blueprint into a 100% Unity-valid
   version-4 WorkshopDesign node graph (editable in Witch's Cottage, full 3.2 mechanics,
   4 bindings, 30 effects, 12 triggers, passives, pacts, custom dodge).
3. Base 5x6 pixel atlas + slot-aware parallel attack sheet generation (prunes unused sheets).
4. Native FormCombat v4 fcMb PNG packing (fully compatible with FormAtlas, FormCombat.Load,
   WorkshopBudget, Character Library, Share Workshop, and Copy-to-Workshop).
"""
import base64
import io
import json
import math
import re
import threading

from PIL import Image

import combat_design
import combat_form
import combat_trace
import fox_sheet
import gen_coordinator
import gen_scheduler
import gen_workers
import workshop_budget
from drawn_animation import ArtError, json_object

CHAT_PIPELINE_VERSION = 2

FLOAT_MAX = combat_design.FLOAT_MAX
MIN_INTERVAL = combat_design.MIN_INTERVAL
MAX_NODES = 42

BINDINGS = {
    "left_tap": (0, 0, "左键短按"),
    "left_hold": (0, 1, "左键长按"),
    "right_tap": (1, 0, "右键短按"),
    "right_hold": (1, 1, "右键长按"),
}

ACTION_TYPES = {
    "melee": 1,
    "ranged": 3,
    "field": 4,
    "utility": 5,
}

MELEE_ACTIONS = ("normal", "dash", "multi", "delayed", "parry", "charge")
SHAPES = ("sector", "circle", "thrust")
FLIGHTS = ("straight", "pierce", "ricochet", "split", "return")
TRACKING_TARGETS = ("enemy", "ally", "self")

TRIGGER_TO_ID = {
    "hit": 0,
    "impact": 1,
    "release": 2,
    "ally": 3,
    "catch": 4,
    "everyN": 5,
    "lowTargetHp": 6,
    "onKill": 7,
    "onDodge": 8,
    "onShieldBreak": 9,
    "lowSelfHp": 10,
    "onHurtN": 11,
}

EFFECT_TO_ID = {
    "poison": 1,
    "burn": 2,
    "slow": 3,
    "blast": 4,
    "self_blink": 5,
    "target_blink": 6,
    "swap": 7,
    "self_shield": 8,
    "ally_shield": 9,
    "cleanse": 10,
    "ground": 11,
    "pulse": 12,
    "moving": 13,
    "wave": 14,
    "trap": 15,
    "pull": 16,
    "heal": 17,
    "haste": 18,
    "power": 19,
    "quick": 20,
    "root": 21,
    "mark": 22,
    "cripple": 23,
    "bomb": 24,
    "drain": 25,
    "recall": 26,
    "bloodpact": 27,
    "whiffbacklash": 28,
    "vulnerable": 29,
    "friendlyfire": 30,
    "taunt": 31,
    "silence": 32,
    "chill": 33,
    "freeze": 34,
    "tether": 35,
    "purge": 36,
    "reflect": 37,
    "blind": 38,
    "fear": 39,
    "stealth": 40,
    "conductive": 41,
    "oiled": 42,
    "thorns": 43,
    "soul_link": 44,
    "stasis": 45,
    "magnetize": 46,
    "contagion": 47,
}

EFFECT_ALIASES = {
    "blink": "self_blink",
    "shield": "self_shield",
    "stun": "freeze",
    "wet": "conductive",
    "oil": "oiled",
    "soullink": "soul_link",
}

FIELD_EFFECT_IDS = {4, 11, 12, 13, 14, 15, 16}
SELF_UTILITY_IDS = {5, 8, 10, 17, 18, 19, 20, 24, 26, 31, 37, 40, 43, 44, 45, 46}
PACT_IDS = {27, 28, 29, 30}
PASSIVE_TRIGGERS = {7, 8, 9, 10, 11}


def _clean_text(value, limit=180):
    if not isinstance(value, str):
        return ""
    return " ".join(value.replace("\r", " ").replace("\n", " ").split()).strip()[:limit]


def _clamp_float(value, low, high, default):
    try:
        num = float(value)
    except (TypeError, ValueError):
        return float(default)
    if not math.isfinite(num):
        return float(default)
    return max(float(low), min(float(high), num))


def _clamp_int(value, low, high, default):
    try:
        num = int(round(float(value)))
    except (TypeError, ValueError):
        return int(default)
    return max(int(low), min(int(high), num))


def _as_percent(value, low, high, default):
    """Accept either 0..1 ratio (e.g. 0.3 -> 30) or 1..100 percent (e.g. 30 -> 30)."""
    try:
        num = float(value)
    except (TypeError, ValueError):
        return float(default)
    if not math.isfinite(num) or num <= 0:
        return float(default)
    if 0 < num <= 1.0 and low >= 1.0:
        num *= 100.0
    return max(float(low), min(float(high), num))


def _allows_trigger(parent_kind, action_type, tracking, tracking_target, trigger_id):
    if parent_kind == 0:
        return trigger_id in PASSIVE_TRIGGERS
    if parent_kind != 3:
        return False
    if action_type in (4, 5):
        return trigger_id == 2
    if trigger_id in (0, 2, 3, 5, 6, 7):
        return True
    if action_type == 3 and trigger_id == 1:
        return True
    if action_type == 3 and trigger_id == 4 and tracking and tracking_target == 2:
        return True
    return False


def _allows_effect(trigger_id, is_passive, action_type, effect_id):
    is_field = effect_id in FIELD_EFFECT_IDS
    is_self_util = effect_id in SELF_UTILITY_IDS
    if is_passive:
        if trigger_id == 9 and effect_id == 8:
            return False
        return is_field or is_self_util
    if trigger_id == 2:  # release
        if action_type == 4:
            return is_field or effect_id in (27, 29, 30)
        if action_type == 5:
            return is_self_util or effect_id in (27, 29)
        return is_field or is_self_util or effect_id in (27, 28, 29, 30)
    if trigger_id in (0, 5, 6):  # hit / everyN / lowTargetHp
        return is_field or effect_id in {
            1, 2, 3, 5, 6, 7, 21, 22, 23, 24, 25,
            31, 32, 33, 34, 35, 36, 38, 39, 41, 42, 44, 45, 46, 47,
        }
    if trigger_id == 1:  # impact
        return is_field or effect_id == 5
    if trigger_id == 3:  # ally
        return effect_id in {5, 6, 7, 24, 44, 45} or (action_type == 3 and effect_id == 9)
    if trigger_id == 4:  # catch
        return effect_id in {5, 8, 10, 24, 26, 37, 40, 43}
    if trigger_id == 7:  # onKill
        return is_field or is_self_util
    return False


def _default_move():
    """Exact field defaults matching Unity WorkshopMove (Assets/Scripts/AI/WorkshopDesign.cs)."""
    return {
        "skillName": "",
        "damage": 8.0,
        "cooldown": 0.65,
        "range": 1.7,
        "speed": 12.0,
        "radius": 0.2,
        "angle": 94.0,
        "windup": 0.11,
        "recovery": 0.17,
        "knockback": 0.0,
        "tickDamage": 2.0,
        "interval": 1.0,
        "effectSeconds": 2.0,
        "slow": 25.0,
        "holdSeconds": 0.35,
        "terminal": False,
        "onRelease": False,
        "tracking": False,
        "aimedImpact": False,
        "fieldAtAim": False,
        "trapDefaultsUpdated": False,
        "extraPort": 0,
        "moveDirection": 0,
        "trackingTarget": 0,
        "meleeAction": 0,
        "shape": 0,
        "flight": 0,
        "rounds": 0,
        "trackingTurnSpeed": 0.0,
        "moveDistance": 0.0,
        "dashDistance": 0.0,
        "activeSeconds": 0.0,
        "roundInterval": 0.0,
        "supportPercent": 0.0,
        "supportSeconds": 0.0,
        "healAmount": 0.0,
        "healRadius": 0.0,
        "buffRadius": 0.0,
        "drainPercent": 0.0,
        "markPercent": 0.0,
        "recallHealPercent": 0.0,
        "pactPercent": 0.0,
        "triggerCount": 0,
        "triggerParam": 0.0,
        "triggerCooldown": 0.0,
    }


def _effect_parameters(effect_id, raw):
    p = _default_move()
    if effect_id == 1:  # poison
        p["tickDamage"] = _clamp_float(raw.get("damage", raw.get("tickDamage")), 0, FLOAT_MAX, 3.5)
        p["effectSeconds"] = _clamp_float(raw.get("duration", raw.get("effectSeconds")), 0.1, FLOAT_MAX, 3.2)
        p["interval"] = _clamp_float(raw.get("interval"), 0.05, p["effectSeconds"], min(0.8, p["effectSeconds"]))
    elif effect_id == 2:  # burn
        p["tickDamage"] = _clamp_float(raw.get("damage", raw.get("tickDamage")), 0, FLOAT_MAX, 4.0)
        p["effectSeconds"] = _clamp_float(raw.get("duration", raw.get("effectSeconds")), 0.1, FLOAT_MAX, 1.5)
        p["interval"] = _clamp_float(raw.get("interval"), 0.05, p["effectSeconds"], min(0.5, p["effectSeconds"]))
    elif effect_id == 3:  # slow
        p["slow"] = _as_percent(raw.get("strength", raw.get("slow")), 5, 95, 25)
        p["effectSeconds"] = _clamp_float(raw.get("duration", raw.get("effectSeconds")), 0.1, FLOAT_MAX, 1.5)
    elif effect_id == 4:  # blast
        p["tickDamage"] = _clamp_float(raw.get("damage", raw.get("tickDamage")), 0, FLOAT_MAX, 16.0)
        p["radius"] = _clamp_float(raw.get("radius"), 0.2, FLOAT_MAX, 1.6)
    elif effect_id == 5:  # self_blink
        p["moveDirection"] = _clamp_int(raw.get("moveDirection"), 0, 1, 0)
        p["moveDistance"] = _clamp_float(raw.get("distance", raw.get("strength", raw.get("moveDistance"))), 0.2, 12.0, 3.0)
    elif effect_id == 6:  # target_blink
        p["moveDirection"] = _clamp_int(raw.get("moveDirection"), 0, 3, 0)
        p["moveDistance"] = _clamp_float(raw.get("distance", raw.get("strength", raw.get("moveDistance"))), 0.2, 12.0, 2.0)
    elif effect_id == 7:  # swap
        pass
    elif effect_id in (8, 9):  # self_shield / ally_shield
        p["tickDamage"] = _clamp_float(raw.get("strength", raw.get("shield", raw.get("tickDamage"))), 1, FLOAT_MAX, 28.0)
        p["effectSeconds"] = _clamp_float(raw.get("duration", raw.get("effectSeconds")), 0.2, FLOAT_MAX, 3.0)
    elif effect_id == 10:  # cleanse
        pass
    elif effect_id == 11:  # ground
        p["slow"] = _as_percent(raw.get("strength", raw.get("slow")), 5, 95, 30)
        p["radius"] = _clamp_float(raw.get("radius"), 0.3, FLOAT_MAX, 2.1)
        p["effectSeconds"] = _clamp_float(raw.get("duration", raw.get("effectSeconds")), 0.2, FLOAT_MAX, 3.0)
    elif effect_id == 12:  # pulse
        p["tickDamage"] = _clamp_float(raw.get("damage", raw.get("tickDamage")), 0, FLOAT_MAX, 7.0)
        p["radius"] = _clamp_float(raw.get("radius"), 0.3, FLOAT_MAX, 1.8)
        p["effectSeconds"] = _clamp_float(raw.get("duration", raw.get("effectSeconds")), 0.2, FLOAT_MAX, 2.4)
        p["interval"] = _clamp_float(raw.get("interval"), 0.05, p["effectSeconds"], min(0.5, p["effectSeconds"]))
    elif effect_id == 13:  # moving
        p["tickDamage"] = _clamp_float(raw.get("damage", raw.get("tickDamage")), 0, FLOAT_MAX, 6.0)
        p["radius"] = _clamp_float(raw.get("radius"), 0.3, FLOAT_MAX, 1.5)
        p["effectSeconds"] = _clamp_float(raw.get("duration", raw.get("effectSeconds")), 0.2, FLOAT_MAX, 2.5)
        p["interval"] = _clamp_float(raw.get("interval"), 0.05, p["effectSeconds"], min(0.5, p["effectSeconds"]))
    elif effect_id == 14:  # wave (WorkshopMove.radius is OUTER radius; C# divides by 3)
        p["tickDamage"] = _clamp_float(raw.get("damage", raw.get("tickDamage")), 0, FLOAT_MAX, 24.0)
        p["radius"] = _clamp_float(raw.get("radius"), 0.6, FLOAT_MAX, 4.2)
        p["effectSeconds"] = _clamp_float(raw.get("duration", raw.get("effectSeconds")), 0.2, FLOAT_MAX, 0.7)
    elif effect_id == 15:  # trap
        p["tickDamage"] = _clamp_float(raw.get("damage", raw.get("tickDamage")), 0, FLOAT_MAX, 28.0)
        p["radius"] = _clamp_float(raw.get("radius"), 0.3, FLOAT_MAX, 1.4)
        p["effectSeconds"] = _clamp_float(raw.get("duration", raw.get("effectSeconds")), 1.0, FLOAT_MAX, 18.0)
        p["trapDefaultsUpdated"] = True
    elif effect_id == 16:  # pull
        p["moveDistance"] = _clamp_float(raw.get("strength", raw.get("moveDistance")), 0.1, FLOAT_MAX, 0.65)
        p["radius"] = _clamp_float(raw.get("radius"), 0.4, FLOAT_MAX, 2.3)
        p["effectSeconds"] = _clamp_float(raw.get("duration", raw.get("effectSeconds")), 0.2, FLOAT_MAX, 1.8)
        p["interval"] = _clamp_float(raw.get("interval"), 0.05, p["effectSeconds"], min(0.4, p["effectSeconds"]))
    elif effect_id == 17:  # heal
        p["healAmount"] = _clamp_float(raw.get("healAmount", raw.get("amount", raw.get("strength"))), 1.0, FLOAT_MAX, 36.0)
        p["healRadius"] = _clamp_float(raw.get("radius", raw.get("healRadius")), 0.2, 30.0, 4.0)
    elif effect_id in (18, 19, 20):  # haste / power / quick
        high_pct = 85 if effect_id == 20 else 100
        default_pct = 30 if effect_id == 18 else 25 if effect_id == 19 else 20
        p["supportPercent"] = _as_percent(raw.get("percent", raw.get("strength", raw.get("supportPercent"))), 1, high_pct, default_pct)
        p["supportSeconds"] = _clamp_float(raw.get("duration", raw.get("supportSeconds")), 0.2, 30.0, 5.0)
        p["buffRadius"] = _clamp_float(raw.get("radius", raw.get("buffRadius")), 0.2, 30.0, 4.0)
    elif effect_id == 21:  # root
        p["effectSeconds"] = _clamp_float(raw.get("duration", raw.get("effectSeconds")), 0.1, 30.0, 0.65)
    elif effect_id == 22:  # mark
        p["tickDamage"] = _clamp_float(raw.get("damage", raw.get("tickDamage")), 0, FLOAT_MAX, 8.0)
        p["markPercent"] = _as_percent(raw.get("percent", raw.get("strength", raw.get("markPercent"))), 0, 100, 22)
        p["effectSeconds"] = _clamp_float(raw.get("duration", raw.get("effectSeconds")), 0.2, FLOAT_MAX, 3.2)
    elif effect_id == 23:  # cripple
        p["effectSeconds"] = _clamp_float(raw.get("duration", raw.get("effectSeconds")), 0.1, 30.0, 1.5)
    elif effect_id == 24:  # bomb
        p["tickDamage"] = _clamp_float(raw.get("damage", raw.get("tickDamage")), 0, FLOAT_MAX, 26.0)
        p["radius"] = _clamp_float(raw.get("radius"), 0.3, 30.0, 2.0)
        p["effectSeconds"] = _clamp_float(raw.get("duration", raw.get("effectSeconds")), 0.3, 10.0, 2.0)
    elif effect_id == 25:  # drain
        p["drainPercent"] = _as_percent(raw.get("percent", raw.get("strength", raw.get("drainPercent"))), 1, 100, 30)
    elif effect_id == 26:  # recall
        p["effectSeconds"] = _clamp_float(raw.get("duration", raw.get("effectSeconds")), 0.5, 6.0, 2.5)
        p["recallHealPercent"] = _as_percent(raw.get("percent", raw.get("strength", raw.get("recallHealPercent"))), 0, 100, 25)
    elif effect_id == 27:  # bloodpact
        p["pactPercent"] = _as_percent(raw.get("percent", raw.get("strength", raw.get("pactPercent"))), 5, 25, 10)
    elif effect_id == 28:  # whiffbacklash
        p["effectSeconds"] = _clamp_float(raw.get("duration", raw.get("effectSeconds")), 0.8, 3.0, 1.4)
    elif effect_id == 29:  # vulnerable
        p["pactPercent"] = _as_percent(raw.get("percent", raw.get("strength", raw.get("pactPercent"))), 15, 60, 32)
        p["effectSeconds"] = _clamp_float(raw.get("duration", raw.get("effectSeconds")), 1.2, 6.0, 2.4)
    elif effect_id == 30:  # friendlyfire
        pass
    elif effect_id == 31:  # taunt
        p["effectSeconds"] = _clamp_float(raw.get("duration", raw.get("effectSeconds")), 0.5, 5.0, 2.2)
        p["radius"] = _clamp_float(raw.get("radius"), 0.5, 12.0, 4.5)
    elif effect_id == 32:  # silence
        p["effectSeconds"] = _clamp_float(raw.get("duration", raw.get("effectSeconds")), 0.4, 4.0, 1.4)
    elif effect_id == 33:  # chill
        p["slow"] = _as_percent(raw.get("strength", raw.get("slow")), 5, 65, 30)
        p["effectSeconds"] = _clamp_float(raw.get("duration", raw.get("effectSeconds")), 0.5, 8.0, 2.4)
    elif effect_id == 34:  # freeze
        p["effectSeconds"] = _clamp_float(raw.get("duration", raw.get("effectSeconds")), 0.3, 3.5, 1.0)
    elif effect_id == 35:  # tether
        p["effectSeconds"] = _clamp_float(raw.get("duration", raw.get("effectSeconds")), 1.5, 6.0, 3.0)
        p["radius"] = _clamp_float(raw.get("radius"), 2.0, 6.0, 3.2)
    elif effect_id == 36:  # purge
        pass
    elif effect_id == 37:  # reflect
        p["effectSeconds"] = _clamp_float(raw.get("duration", raw.get("effectSeconds")), 0.4, 2.5, 1.2)
    elif effect_id == 38:  # blind
        p["effectSeconds"] = _clamp_float(raw.get("duration", raw.get("effectSeconds")), 0.8, 5.0, 2.0)
    elif effect_id == 39:  # fear
        p["effectSeconds"] = _clamp_float(raw.get("duration", raw.get("effectSeconds")), 0.4, 3.0, 1.1)
    elif effect_id == 40:  # stealth
        p["effectSeconds"] = _clamp_float(raw.get("duration", raw.get("effectSeconds")), 0.8, 5.0, 2.5)
        p["supportPercent"] = _as_percent(raw.get("strength", raw.get("supportPercent")), 0, 50, 20)
    elif effect_id == 41:  # conductive
        p["effectSeconds"] = _clamp_float(raw.get("duration", raw.get("effectSeconds")), 1.5, 8.0, 4.0)
    elif effect_id == 42:  # oiled
        p["effectSeconds"] = _clamp_float(raw.get("duration", raw.get("effectSeconds")), 1.5, 8.0, 4.0)
    elif effect_id == 43:  # thorns
        p["effectSeconds"] = _clamp_float(raw.get("duration", raw.get("effectSeconds")), 1.0, 6.0, 3.0)
        p["supportPercent"] = _as_percent(raw.get("strength", raw.get("supportPercent")), 10, 65, 35)
    elif effect_id == 44:  # soul_link
        p["effectSeconds"] = _clamp_float(raw.get("duration", raw.get("effectSeconds")), 1.5, 8.0, 4.0)
        p["supportPercent"] = _as_percent(raw.get("strength", raw.get("supportPercent")), 15, 60, 50)
    elif effect_id == 45:  # stasis
        p["effectSeconds"] = _clamp_float(raw.get("duration", raw.get("effectSeconds")), 0.6, 4.0, 2.0)
    elif effect_id == 46:  # magnetize
        p["effectSeconds"] = _clamp_float(raw.get("duration", raw.get("effectSeconds")), 1.0, 6.0, 3.0)
        p["radius"] = _clamp_float(raw.get("radius"), 1.5, 6.0, 3.5)
    elif effect_id == 47:  # contagion
        p["effectSeconds"] = _clamp_float(raw.get("duration", raw.get("effectSeconds")), 2.0, 8.0, 4.5)
        p["radius"] = _clamp_float(raw.get("radius"), 1.5, 4.5, 2.5)
    return p


def _resolve_effect_id(raw_kind, trigger_id, raw_target):
    kind = _clean_text(raw_kind, 32)
    if kind == "blink":
        return 6 if raw_target == "hit" else 5
    if kind == "shield":
        return 9 if (raw_target == "ally" or trigger_id == 3) else 8
    kind = EFFECT_ALIASES.get(kind, kind)
    return EFFECT_TO_ID.get(kind, 0)


def normalize_room_rules(room_rules=None):
    rules = room_rules if isinstance(room_rules, dict) else {}
    free_mode = bool(rules.get("free_mode", False))
    raw_limit = rules.get("skill_point_limit", workshop_budget.DEFAULT_LIMIT)
    try:
        limit = int(raw_limit)
    except (TypeError, ValueError):
        limit = workshop_budget.DEFAULT_LIMIT
    if limit <= 0:
        limit = workshop_budget.DEFAULT_LIMIT
    limit = max(50, limit)
    tuning = rules.get("balance_tuning", "")
    if not isinstance(tuning, str):
        tuning = ""
    normalized = {"skill_point_limit": limit, "free_mode": free_mode, "balance_tuning": tuning.strip()}
    if rules.get("puzzle_modules") is True:
        normalized["puzzle_modules"] = True
    return normalized


PUZZLE_BODIES = ("fly", "glide", "run", "sneak", "climb", "dive", "small", "carry",
                 "tether", "anchor", "insulate", "reflect", "shield", "conduct")
PUZZLE_ELEMENTS = ("", "fire", "water", "ice", "wind", "electric", "light", "sound", "plant", "force")


def _puzzle_choices(raw, choices):
    if not isinstance(raw, list):
        return []
    return list(dict.fromkeys(choices.index(value.strip().lower()) for value in raw
                              if isinstance(value, str) and value.strip() and value.strip().lower() in choices))


def _puzzle_body_choice(raw):
    if isinstance(raw, str):
        raw = [raw]
    choices = _puzzle_choices(raw, PUZZLE_BODIES)
    if not choices:
        return []
    if 0 in choices:  # fly inherently includes glide
        return [0]
    return [choices[0]]


def blueprint_prompt(original="", room_rules=None):
    """Single-call 3.2 Witch's Cottage character + art-direction blueprint prompt."""
    rules = normalize_room_rules(room_rules)
    limit = rules["skill_point_limit"]
    free_mode = rules["free_mode"]
    vehicle = combat_design.standalone_vehicle(original)
    vehicle_rule = combat_design.subject_contract({"name": vehicle, "standalone": True}) if vehicle else ""

    if free_mode:
        budget_section = (
            "【房间规则：自由模式（不限技能点与竞技上限）】\n"
            "1. 若玩家明确指定了血量、移速、伤害、冷却、范围、弹速、连发数、护盾值或特殊机制，必须严格原样保留，禁止因平衡擅自削弱。\n"
            "2. 若玩家只给名字或简短概念（未给极端数值），请设计一套好玩、特色鲜明且接近 200 点强度的 3.2 构筑："
            "通常 health 175–240、move 0.94–1.14、dodgeCount 2–3、dodgeCooldown 2.6–3.4s，精选 1–2 个招牌主动技能 + 0–1 个被动。\n"
            "3. 若玩家只要求外观不要技能，可返回 skills:[]、passives:[]。\n\n"
        )
    else:
        caps = workshop_budget.CompetitiveLimits(limit)
        target_low = max(40, int(limit * 0.82))
        target_high = max(target_low, int(limit * 0.98))
        base_low = int(limit * 0.20)
        base_high = int(limit * 0.30)
        rec_hp_lo = int(max(85, min(caps.health - 10, 150 + (limit - 200) * 0.25)))
        rec_hp_hi = int(max(rec_hp_lo + 10, min(caps.health, 225 + (limit - 200) * 0.35)))
        tuning_note = (
            "注意：房主在「数值控制台」自定义了部分模块倍率，请保守留出 5–10% 余量，避免超点。\n"
            if rules["balance_tuning"] else ""
        )
        budget_section = (
            f"【房间规则：竞技模式 · 房主技能点上限 = {limit} 点（必须严格控制在 {limit} 点以内）】\n"
            f"1. 总技能点消耗必须 ≤ {limit} 点（理想落在 {target_low}–{target_high} 点），禁止超点！\n"
            f"2. 硬性竞技上限（由 {limit} 点实时换算，超过任意一项都会禁赛）：\n"
            f"   - 生命：80–{caps.health:.0f} HP（建议 {rec_hp_lo}–{rec_hp_hi}）；移速：0.82–{caps.move:.2f} 倍（建议 0.94–1.12）；"
            f"闪避：1–{caps.dodges} 次，冷却 {caps.min_dodge_cooldown:.2f}–{caps.max_dodge_cooldown:.2f} 秒（建议 2–3 次 / 2.8–3.5s）。\n"
            f"   - 单次直接伤害 ≤ {caps.direct_damage:.0f}；0.6 秒综合爆发 ≤ {caps.burst_damage:.0f}。\n"
            f"   - 爆炸/定时炸弹 ≤ {caps.blast_damage:.0f} 伤 / {caps.blast_radius:.2f} 格半径；陷阱 ≤ {caps.trap_damage:.0f} 伤 / {caps.trap_radius:.2f} 格；瞄准爆炸距离 ≤ {caps.aimed_range:.1f} 格。\n"
            f"   - 治疗 ≤ {caps.heal:.0f} HP；辅助半径 ≤ {caps.support_radius:.2f} 格；移速增益 ≤ {caps.haste*100:.0f}%；伤害增益 ≤ {caps.power*100:.0f}%；攻速减时 ≤ {caps.attack_time_reduction*100:.0f}%。\n"
            f"   - 定身 ≤ {caps.root_seconds:.2f}s；沉重 ≤ {caps.cripple_seconds:.2f}s；护盾持续 ≤ {caps.shield_seconds:.0f}s；"
            f"吸血 ≤ {caps.drain_ratio*100:.0f}%；标记增伤 ≤ {caps.mark_ratio*100:.0f}%；回溯返血 ≤ {caps.recall_ratio*100:.0f}%。\n"
            f"   - 每招最多 {caps.pacts} 条魔女契约，全角色最多 {caps.passives} 个角色被动。\n"
            f"3. 控点经验（极其重要）：\n"
            f"   - 基础属性控制在 {base_low}–{base_high} 点；1–2 个主动技能不收槽税（3 招 +18 税，4 招 +80 税，请优先只做 1–2 个招牌技能）。\n"
            f"   - 200 点下参考：双技能时每招常规伤害 12–20、冷却 0.95–1.5s；单核大招可配 1 条契约（vulnerable/whiffbacklash/bloodpact）返还 15–40 点；"
            f"控制/持续效果可挂在 everyN（累计命中 2–3 次）享 1/N 折扣；闪避后被动（onDodge）附加税很高，预算紧时改用 onKill 或省去被动。\n"
            f"   - 若玩家显式要求某技能机制，优先保留其核心玩法，通过调冷却/伤害/契约把总点压进 {limit} 点以内。\n"
            f"{tuning_note}"
            "4. 若玩家只要求外观不要技能，可返回 skills:[]、passives:[]。\n\n"
        )

    puzzle_modules = rules.get("puzzle_modules", False)
    puzzle_instructions = (
        "- 解谜属性：weight 为相对重量（0.25–8，普通形态为 1）；puzzleBody 数组按身体描述最多选 1 项（也可为空 []），"
        "可选 fly/glide/run/sneak/climb/dive/small/carry/tether/anchor/insulate/reflect/shield/conduct。"
        "每个角色最多携带 1 个解谜模式效果，其中 fly 已自带滑翔效果，可飞形态只需填 [\"fly\"]；"
        "技能元素填 puzzleElements 数组，可用 fire/water/ice/wind/electric/light/sound/plant/force。"
        "仅在外形或玩家描述支持时选择，解谜元素也可以独立构成区域或辅助技能。\n"
    ) if puzzle_modules else ""
    puzzle_body_example = '  "weight": 1, "puzzleBody": [],\n' if puzzle_modules else ""
    puzzle_skill_example = ', "puzzleElements": []' if puzzle_modules else ""

    return (
        "你是 2.5D 等距像素动作游戏《魔女小屋（3.2版）》的首席角色与美术设计师。\n"
        "玩家在聊天中向女巫描述想变成的角色。请一次输出一份完整、可直接编译为 3.2 魔女小屋节点图与像素动作图集的 JSON 蓝图。\n\n"
        f"【主体忠实规则】\n{combat_design.SUBJECT_RULE}{vehicle_rule}\n\n"
        f"{budget_section}"
        "【美术与动画规则】\n"
        "1. appearance（60–120 字）：只描写角色本体（待机/行走造型、体型轮廓、深色清晰像素外描边、高对比亮色细节，以及已手持或长在身上的武器/施法器官）；"
        "严禁出现任何场景、背景、地板、地砖、地面、草地、底座、台座、影子或脚下光圈等环境词。\n"
        "2. 近战（kind=melee）的特效描写统一使用斩痕、碰撞火花、扬尘、冲击震波或裂地波纹，不写爆炸类字眼；爆炸效果仅用于远程/区域。\n"
        "3. 每个技能附带简短清晰的 motion（5帧动作）、origin（释放部位）、effectVisual（第6列独立像素特效的形状与色彩）。\n\n"
        "【3.2 技能槽位与机制规范】\n"
        f"{puzzle_instructions}"
        "- binding 槽位：left_tap（左键短按）、left_hold（左键长按）、right_tap（右键短按）、right_hold（右键长按），每个 binding 最多出现一次。\n"
        "- kind 行动类型：\n"
        "  * melee（近战）：action 可选 normal/dash/multi/delayed/parry/charge（charge 必须放在 left_hold 或 right_hold）；"
        "shape 可选 sector/circle/thrust；placement 可选 body/ground（circle 填 ground）；"
        "必填 damage, cooldown, reach, angle(sector约90-120/circle填360/thrust填15-25), windup, recovery, knockback；"
        "multi 可填 strikes(2-12)，dash 可填 dashDistance(0.4-1.8)。\n"
        "  * ranged（远程弹丸）：flight 可选 straight/pierce/ricochet/split/return；"
        "tracking(bool)、trackingTarget(enemy/ally/self，仅 return 可配 self，ally 须配 ally_shield)、trackingTurnSpeed(对敌默认120/对友默认540)；"
        "rounds(1 或 2-12 连射)、roundInterval(0.08-0.25)、aimedImpact(bool，仅非追踪 straight/pierce)；"
        "必填 damage, cooldown, range(6-18), speed(14-36), radius(0.16-0.38), windup, recovery。\n"
        "  * field（区域施法，不发弹丸直接在脚下或鼠标处放区域）：fieldAtAim(bool，true=鼠标瞄准处)、range(4-15)、cooldown、windup、recovery；"
        "effects 须含至少 1 个 trigger=release 的区域效果（ground/pulse/moving/wave/trap/pull/blast）。\n"
        "  * utility（辅助施法，自身/团队增益、治疗、护盾、净化、瞬移、回溯）：cooldown、windup、recovery；"
        "effects 须含至少 1 个 trigger=release 的非契约辅助/位移效果。\n"
        "- effects 数组中每项含 kind、trigger 及对应参数：\n"
        "  * trigger：hit（命中敌方）、impact（仅 ranged 弹丸末端）、release（释放时）、ally（命中队友）、"
        "catch（仅 ranged flight=return 且 trackingTarget=self 回到自己）、"
        "everyN（累计命中 triggerCount:2-8 次）、lowTargetHp（目标血量低于 triggerParam:10-60 %）、onKill（击败敌人时）。\n"
        "  * 输出/控制效果（hit/everyN/lowTargetHp）：poison(damage,interval,duration，附带30%减疗)、burn(damage,interval,duration)、"
        "slow(slow:10-70,duration)、root(duration:0.3-1.5)、cripple(duration:0.8-3 封闪避)、"
        "mark(damage,percent:10-40,duration 破盾印记)、bomb(damage,radius,duration:0.8-4 定时炸弹)、drain(percent:10-50 吸血)。\n"
        "  * 位移效果：self_blink(moveDirection:0朝向/1反向,distance:1-8，可接release/hit/impact/catch/onKill)、"
        "target_blink(moveDirection:0推离/1拉近/2左/3右,distance:1-6，接hit/ally)、swap(接hit/ally换位)、"
        "recall(duration:1-5,percent:10-50，接release/onKill/catch时空回溯)。\n"
        "  * 区域效果（release/hit/impact/onKill）：ground(slow,radius,duration)、pulse(damage,radius,interval,duration)、"
        "moving(damage,radius,interval,duration)、wave(damage,radius外半径2.5-7,duration:0.5-1.2 中心满伤边缘保底35%)、"
        "trap(damage,radius,duration:10-25)、pull(strength:0.3-1.2,radius,interval,duration)、blast(damage,radius，仅非近战)。\n"
        "  * 辅助效果（release/onKill；ally_shield接ally）：self_shield(strength,duration)、ally_shield(strength,duration)、"
        "cleanse、heal(healAmount,radius)、haste(percent:10-50,duration,radius)、power(percent:10-40,duration,radius)、quick(percent:10-40,duration,radius)。\n"
        "  * 魔女契约（仅 trigger=release，每招最多2条，用于换取点数预算）：bloodpact(percent:5-25)、whiffbacklash(duration:0.8-3)、"
        "vulnerable(percent:15-55,duration:1.5-5)、friendlyfire（仅可用于有伤害技能）。\n"
        "- passives 角色被动数组（0–2 项）：每项含 trigger（onKill/onDodge/onShieldBreak/lowSelfHp/onHurtN）、"
        "可选 triggerCount(onHurtN:2-8) / triggerParam(lowSelfHp:15-65) / triggerCooldown(lowSelfHp:6-25)，以及 effects 数组（区域或自身辅助/位移效果；onShieldBreak 仅当角色有 self_shield 时可用）。\n\n"
        "【输出 JSON 格式（严格只输出一个纯 JSON 对象，不要 Markdown）】\n"
        "{\n"
        '  "name": "2-10字中文角色名",\n'
        '  "subject": "逐字摘录玩家原话中的主体词",\n'
        '  "subjectKind": "object|creature|person|composite",\n'
        '  "theme": "一句简短的设计思路与玩法定位",\n'
        '  "appearance": "60-120字像素外观定稿描述（含武器/器官、配色与清晰轮廓）",\n'
        '  "health": 210,\n'
        '  "move": 1.05,\n'
        f"{puzzle_body_example}"
        '  "dodgeCount": 3,\n'
        '  "dodgeCooldown": 2.8,\n'
        '  "skills": [\n'
        "    {\n"
        '      "binding": "left_tap",\n'
        '      "name": "招式名",\n'
        '      "kind": "melee",\n'
        '      "action": "normal",\n'
        '      "shape": "sector",\n'
        '      "placement": "body",\n'
        '      "damage": 24, "cooldown": 0.78, "reach": 1.9, "angle": 100, "windup": 0.12, "recovery": 0.18, "knockback": 0.3,\n'
        '      "motion": "蓄力→释放→收招的5帧身体动作",\n'
        '      "origin": "释放部位",\n'
        '      "effectVisual": "第6列独立像素特效形状与色彩",\n'
        f'      "effects": []{puzzle_skill_example}\n'
        "    }\n"
        "  ],\n"
        '  "passives": []\n'
        "}"
    )


def _trim_name(text, fallback="无名形态"):
    clean = _clean_text(text, 32) or fallback
    return clean[:16]


def _check_requested_blueprint_numbers(design, skills_meta, original):
    """Ensure explicit player HP and left/right direct damage requests are never silently nerfed."""
    profile_stub = {
        "health": design["health"],
        "melee": {"enabled": False, "damage": 0.0},
        "ranged": {"enabled": False, "damage": 0.0},
    }
    for meta in skills_meta:
        key = "melee" if meta["button"] == 0 else "ranged"
        if not profile_stub[key]["enabled"] or meta["gesture"] == 0:
            profile_stub[key] = {"enabled": True, "damage": meta["damage"]}
    combat_form.check_requested_numbers(profile_stub, original)


_GROUND_CLAUSE = re.compile(
    r"(?:在)?(?:深靛蓝|靛蓝|深蓝|蓝灰|月夜|夜晚|暗色|青石|石质|脚下|地面|地上)?(?:月夜)?(?:地砖|地板|石砖|底座|台座|草地|地毯)(?:上|之上|衬托下|背景下|中)?(?:，|,|、|\s)*"
)


def _sanitize_appearance(text):
    cleaned = _GROUND_CLAUSE.sub("", text or "")
    cleaned = re.sub(r"^[，,、；;。\s]+", "", cleaned)
    cleaned = re.sub(r"[，,]{2,}", "，", cleaned)
    return cleaned.strip()


def compile_blueprint(raw_data, original, room_rules=None, *, strict_budget=False, auto_fit=True):
    """Validate an LLM blueprint JSON, compile it into a v4 WorkshopDesign, and enforce Host room budget."""
    rules = normalize_room_rules(room_rules)
    limit = rules["skill_point_limit"]
    free_mode = rules["free_mode"]
    tuning_wire = rules["balance_tuning"]

    if not isinstance(raw_data, dict):
        raise ArtError("角色蓝图必须是 JSON 对象。")

    subject = combat_design.validate_subject(raw_data, original)
    name = _trim_name(raw_data.get("name") or subject["name"])
    appearance = _sanitize_appearance(_clean_text(raw_data.get("appearance"), 200))
    if len(appearance) < 8:
        raise ArtError("角色蓝图缺少有效的外观描述 appearance。")
    combat_design.check_subject_text(subject, appearance)

    health = _clamp_float(raw_data.get("health"), MIN_INTERVAL, FLOAT_MAX, 210.0)
    move = _clamp_float(raw_data.get("move"), 0.0, FLOAT_MAX, 1.02)
    puzzle_modules = rules.get("puzzle_modules", False)
    weight = _clamp_float(raw_data.get("weight"), 0.25, 8.0, 1.0) if puzzle_modules else 1.0
    puzzle_body = _puzzle_body_choice(raw_data.get("puzzleBody")) if puzzle_modules else []
    dodge_count = _clamp_int(raw_data.get("dodgeCount"), 0, 6, 3)
    dodge_cooldown = _clamp_float(raw_data.get("dodgeCooldown"), 0.4, 20.0, 2.8)
    theme = _clean_text(raw_data.get("theme"), 160) or f"{name}的3.2魔女小屋构筑"

    raw_skills = raw_data.get("skills")
    if raw_skills is None:
        raw_skills = []
    if not isinstance(raw_skills, list):
        raise ArtError("skills 必须是数组。")

    raw_passives = raw_data.get("passives")
    if raw_passives is None:
        raw_passives = []
    if not isinstance(raw_passives, list):
        raise ArtError("passives 必须是数组。")

    nodes = []
    next_id = 0

    def add_node(kind, ntype, parent, x, y, params):
        nonlocal next_id
        if len(nodes) >= MAX_NODES:
            return None
        next_id += 1
        node = {
            "id": next_id,
            "kind": kind,
            "type": ntype,
            "parent": parent,
            "x": round(float(x), 1),
            "y": round(float(y), 1),
            "parameters": params,
        }
        nodes.append(node)
        return node

    button_nodes = {}
    used_bindings = set()
    skills_meta = []
    has_self_shield = False
    cursor_y = 65.0
    for index, body in enumerate(puzzle_body):
        add_node(6, body, 0, 240 + index // 5 * 190, -50 - index % 5 * 48, _default_move())

    for item in raw_skills[:4]:
        if not isinstance(item, dict):
            continue
        binding = _clean_text(item.get("binding"), 24)
        if binding not in BINDINGS:
            # Fallback to first unused binding matching melee/ranged intuition
            pref = ("left_tap", "right_tap", "left_hold", "right_hold") if item.get("kind") in ("melee", "utility") else ("right_tap", "left_tap", "right_hold", "left_hold")
            binding = next((b for b in pref if b not in used_bindings), None)
        if not binding or binding in used_bindings:
            continue

        kind_str = _clean_text(item.get("kind"), 24).lower()
        if kind_str not in ACTION_TYPES:
            continue
        action_type = ACTION_TYPES[kind_str]
        button_idx, gesture_idx, binding_label = BINDINGS[binding]

        # Melee charge MUST be on a hold gesture in Unity WorkshopDesign.Resolve.
        melee_action_str = _clean_text(item.get("action"), 24).lower() if action_type == 1 else "normal"
        if melee_action_str not in MELEE_ACTIONS:
            melee_action_str = "normal"
        if action_type == 1 and melee_action_str == "charge" and gesture_idx == 0:
            alt = "left_hold" if button_idx == 0 else "right_hold"
            if alt not in used_bindings:
                binding = alt
                button_idx, gesture_idx, binding_label = BINDINGS[binding]
            else:
                melee_action_str = "delayed"

        skill_name = _clean_text(item.get("name"), 32) or binding_label
        motion = _clean_text(item.get("motion"), 180)
        origin = _clean_text(item.get("origin"), 48)
        effect_visual = _clean_text(item.get("effectVisual", item.get("effect")), 180)
        combat_design.check_subject_text(subject, skill_name, motion, origin, effect_visual)

        if action_type == 1:
            combat_design.check_melee_effects({
                "enabled": True,
                "name": skill_name,
                "motion": motion,
                "effect": effect_visual,
                "effects": [],
            })

        params = _default_move()
        params["skillName"] = skill_name
        params["windup"] = _clamp_float(item.get("windup"), 0.0, FLOAT_MAX, 0.14 if action_type != 4 else 0.22)
        params["recovery"] = _clamp_float(item.get("recovery"), 0.0, FLOAT_MAX, 0.18 if action_type != 4 else 0.24)
        params["activeSeconds"] = _clamp_float(item.get("active", item.get("activeSeconds")), 0.04, 1.2, 0.34 if melee_action_str == "multi" else 0.10)
        params["cooldown"] = _clamp_float(item.get("cooldown"), MIN_INTERVAL, FLOAT_MAX, 0.85 if action_type in (1, 3) else 4.0)
        params["knockback"] = _clamp_float(item.get("knockback"), 0.0, FLOAT_MAX, 0.28 if action_type == 1 else 0.15 if action_type == 3 else 0.0)

        if action_type == 1:  # melee
            shape_str = _clean_text(item.get("shape"), 16).lower()
            if shape_str not in SHAPES:
                shape_str = "sector"
            params["meleeAction"] = MELEE_ACTIONS.index(melee_action_str)
            params["shape"] = SHAPES.index(shape_str)
            params["damage"] = _clamp_float(item.get("damage"), 0.0, FLOAT_MAX, 24.0)
            params["range"] = _clamp_float(item.get("reach", item.get("range")), MIN_INTERVAL, FLOAT_MAX, 1.9)
            default_angle = 360.0 if shape_str == "circle" else 22.0 if shape_str == "thrust" else 100.0
            params["angle"] = _clamp_float(item.get("angle"), 0.0, 360.0, default_angle)
            params["radius"] = _clamp_float(item.get("radius"), MIN_INTERVAL, FLOAT_MAX, 0.24)
            if melee_action_str == "multi":
                params["rounds"] = _clamp_int(item.get("strikes", item.get("rounds")), 2, 12, 3)
            elif melee_action_str == "dash":
                params["dashDistance"] = _clamp_float(item.get("dashDistance"), 0.2, 1.8, 1.35)
            placement = _clean_text(item.get("placement"), 16).lower()
            if placement not in ("ground", "body"):
                placement = "ground" if shape_str == "circle" else "body"
            if shape_str == "circle":
                placement = "ground"
        elif action_type == 3:  # ranged
            flight_str = _clean_text(item.get("flight"), 16).lower()
            tracking = bool(item.get("tracking", flight_str == "homing"))
            if flight_str == "homing":
                flight_str = "straight"
            if flight_str not in FLIGHTS:
                flight_str = "straight"
            target_str = _clean_text(item.get("trackingTarget"), 16).lower()
            if target_str not in TRACKING_TARGETS:
                target_str = "self" if (tracking and flight_str == "return") else "enemy"
            if tracking and target_str == "self":
                flight_str = "return"
            elif tracking and flight_str == "return" and target_str != "self":
                # Return boomerangs inherently return to caster; disable incompatible enemy/ally tracking.
                tracking = False
            params["flight"] = FLIGHTS.index(flight_str)
            params["tracking"] = tracking
            params["trackingTarget"] = TRACKING_TARGETS.index(target_str) if tracking else 0
            default_turn = 540.0 if target_str == "ally" else 0.0 if target_str == "self" else 120.0
            params["trackingTurnSpeed"] = _clamp_float(item.get("trackingTurnSpeed"), 0.0, 1080.0, default_turn if tracking else 0.0)
            rounds = _clamp_int(item.get("rounds", item.get("burstCount")), 0, 12, 0)
            params["rounds"] = rounds if rounds >= 2 else 0
            params["roundInterval"] = _clamp_float(item.get("roundInterval", item.get("burstInterval")), 0.01, 1.0, 0.12) if params["rounds"] >= 2 else 0.0
            params["aimedImpact"] = bool(item.get("aimedImpact", False)) and not tracking and flight_str in ("straight", "pierce")
            params["damage"] = _clamp_float(item.get("damage"), 0.0, FLOAT_MAX, 18.0)
            params["range"] = _clamp_float(item.get("range", item.get("distance")), MIN_INTERVAL, FLOAT_MAX, 15.0)
            params["speed"] = _clamp_float(item.get("speed"), MIN_INTERVAL, FLOAT_MAX, 24.0)
            params["radius"] = _clamp_float(item.get("radius"), MIN_INTERVAL, FLOAT_MAX, 0.22)
            placement = "body"
        elif action_type == 4:  # field
            params["damage"] = 0.0
            params["fieldAtAim"] = bool(item.get("fieldAtAim", True))
            params["range"] = _clamp_float(item.get("range", item.get("distance")), MIN_INTERVAL, FLOAT_MAX, 9.0)
            placement = "ground"
        else:  # utility (5)
            params["damage"] = 0.0
            placement = "body"

        # Pre-validate effects so we never emit broken skills (e.g. empty field/utility or orphan ally tracking)
        raw_effects = item.get("effects") if isinstance(item.get("effects"), list) else []
        parsed_effects = []
        pact_count = 0
        seen_pairs = set()
        for raw_eff in raw_effects:
            if not isinstance(raw_eff, dict):
                continue
            trig_str = _clean_text(raw_eff.get("trigger"), 24)
            if trig_str not in TRIGGER_TO_ID:
                trig_str = "release" if action_type in (4, 5) else "hit"
            trig_id = TRIGGER_TO_ID[trig_str]
            eff_id = _resolve_effect_id(raw_eff.get("kind"), trig_id, _clean_text(raw_eff.get("target"), 16))
            if eff_id == 0:
                continue
            if action_type == 1 and eff_id == 4:
                # Never allow blast on melee; convert cleanly to wave on release.
                eff_id = 14
                trig_id = 2
            if eff_id == 9 and action_type == 3:
                trig_id = 3  # ally_shield attaches to Ally port
            if eff_id in PACT_IDS:
                trig_id = 2
                if pact_count >= 2:
                    continue
            if not _allows_trigger(3, action_type, params["tracking"], params["trackingTarget"], trig_id):
                # Remap obvious self effects to release
                if trig_id != 2 and _allows_trigger(3, action_type, params["tracking"], params["trackingTarget"], 2) and _allows_effect(2, False, action_type, eff_id):
                    trig_id = 2
                else:
                    continue
            if not _allows_effect(trig_id, False, action_type, eff_id):
                continue
            if (trig_id, eff_id) in seen_pairs:
                continue
            seen_pairs.add((trig_id, eff_id))
            if eff_id in PACT_IDS:
                pact_count += 1
            parsed_effects.append((trig_id, eff_id, raw_eff))

        # Guarantee field / utility / ally-tracking / friendlyfire Unity Resolve invariants!
        elements = _puzzle_choices(item.get("puzzleElements"), PUZZLE_ELEMENTS) if puzzle_modules else []
        if action_type == 4 and not elements and not any(eid in FIELD_EFFECT_IDS for _, eid, _ in parsed_effects):
            parsed_effects.insert(0, (2, 14, {"damage": 24, "radius": 4.2, "duration": 0.7}))
        if action_type == 5 and not elements and not any(eid not in PACT_IDS for _, eid, _ in parsed_effects):
            parsed_effects.insert(0, (2, 8, {"strength": 30, "duration": 3.0}))
        if action_type == 3 and params["tracking"] and params["trackingTarget"] == 1:
            if not any(tid == 3 or eid == 9 for tid, eid, _ in parsed_effects):
                params["trackingTarget"] = 0
                params["trackingTurnSpeed"] = 120.0
        has_damage = (action_type in (1, 3) and params["damage"] > 0) or any(
            eid in {1, 2, 4, 12, 13, 14, 15, 22, 24} for _, eid, _ in parsed_effects
        )
        if not has_damage:
            parsed_effects = [(tid, eid, r) for tid, eid, r in parsed_effects if eid != 30]

        # Estimate required nodes (button? + gesture + attack + unique triggers + effects)
        unique_trigs = list(dict.fromkeys(tid for tid, _, _ in parsed_effects))
        needed = (0 if button_idx in button_nodes else 1) + 2 + len(unique_trigs) + len(parsed_effects) + len(elements)
        if len(nodes) + needed > MAX_NODES:
            continue

        used_bindings.add(binding)
        if button_idx not in button_nodes:
            b_params = _default_move()
            b_params["holdSeconds"] = _clamp_float(item.get("holdSeconds"), 0.15, 1.5, 0.35)
            button_nodes[button_idx] = add_node(1, button_idx, 0, 240, cursor_y, b_params)
        b_node = button_nodes[button_idx]
        g_node = add_node(2, gesture_idx, b_node["id"], 430, cursor_y, _default_move())
        a_node = add_node(3, action_type, g_node["id"], 620, cursor_y, params)

        for index, element in enumerate(elements):
            add_node(7, element, a_node["id"], 830 + index // 3 * 190, cursor_y + (index % 3 + 1) * 53, _default_move())
        trig_nodes = {}
        eff_y = cursor_y
        for tid, eid, raw_eff in parsed_effects:
            if tid not in trig_nodes:
                tp = _default_move()
                if tid == 5:
                    tp["triggerCount"] = _clamp_int(raw_eff.get("triggerCount"), 2, 8, 3)
                elif tid == 6:
                    tp["triggerParam"] = _as_percent(raw_eff.get("triggerParam"), 10, 60, 35)
                trig_nodes[tid] = add_node(5, tid, a_node["id"], 830, eff_y, tp)
            ep = _effect_parameters(eid, raw_eff)
            add_node(4, eid, trig_nodes[tid]["id"], 1040, eff_y, ep)
            if eid == 8:
                has_self_shield = True
            eff_y += 96.0

        cursor_y = max(cursor_y + (230.0 if elements else 145.0), eff_y + 42.0)
        skills_meta.append({
            "nodeId": a_node["id"],
            "binding": binding,
            "button": button_idx,
            "gesture": gesture_idx,
            "kind": kind_str,
            "actionType": action_type,
            "name": skill_name,
            "damage": params["damage"],
            "shape": SHAPES[params["shape"]] if action_type == 1 else "sector",
            "action": MELEE_ACTIONS[params["meleeAction"]] if action_type == 1 else "normal",
            "flight": FLIGHTS[params["flight"]] if action_type == 3 else "straight",
            "placement": placement,
            "motion": motion or f"使用自身武器或器官释放「{skill_name}」",
            "origin": origin or ("地面落点中心" if placement == "ground" else "武器或施法部位"),
            "effect": effect_visual or f"与「{skill_name}」匹配的清晰高对比像素特效",
            "reach": params["range"],
            "usesMeleeArt": action_type in (1, 5),
            "usesRangedArt": action_type in (3, 4),
        })

    # Compile character-level passives (0..2)
    seen_passive_trigs = set()
    for raw_p in raw_passives[:2]:
        if not isinstance(raw_p, dict):
            continue
        trig_str = _clean_text(raw_p.get("trigger"), 24)
        trig_id = TRIGGER_TO_ID.get(trig_str, -1)
        if trig_id not in PASSIVE_TRIGGERS or trig_id in seen_passive_trigs:
            continue
        if trig_id == 9 and not has_self_shield:
            continue
        if trig_id == 8 and dodge_count <= 0:
            continue
        raw_peffs = raw_p.get("effects") if isinstance(raw_p.get("effects"), list) else []
        valid_peffs = []
        seen_pe = set()
        for raw_eff in raw_peffs[:2]:
            if not isinstance(raw_eff, dict):
                continue
            eid = _resolve_effect_id(raw_eff.get("kind"), trig_id, _clean_text(raw_eff.get("target"), 16))
            if eid == 0 or eid in seen_pe or not _allows_effect(trig_id, True, 0, eid):
                continue
            seen_pe.add(eid)
            valid_peffs.append((eid, raw_eff))
        if not valid_peffs or len(nodes) + 1 + len(valid_peffs) > MAX_NODES:
            continue
        seen_passive_trigs.add(trig_id)
        tp = _default_move()
        if trig_id == 11:
            tp["triggerCount"] = _clamp_int(raw_p.get("triggerCount"), 2, 8, 3)
        elif trig_id == 10:
            tp["triggerParam"] = _as_percent(raw_p.get("triggerParam"), 15, 65, 40)
            tp["triggerCooldown"] = _clamp_float(raw_p.get("triggerCooldown"), 6.0, 25.0, 12.0)
        p_node = add_node(5, trig_id, 0, 240, cursor_y, tp)
        for eid, raw_eff in valid_peffs:
            add_node(4, eid, p_node["id"], 450, cursor_y, _effect_parameters(eid, raw_eff))
            cursor_y += 96.0
        cursor_y += 28.0

    design = {
        "name": name,
        "appearance": appearance,
        "appearanceOnly": not any(node["kind"] != 6 for node in nodes),
        "health": health,
        "move": move,
        "weight": weight,
        "dodgeCount": dodge_count,
        "dodgeCooldown": dodge_cooldown,
        "dodgeConfigured": True,
        "nodes": nodes,
        "nextNodeId": next_id,
        "rootX": 36.0,
        "rootY": 180.0,
    }

    if free_mode:
        _check_requested_blueprint_numbers(design, skills_meta, original)
        budget_before = workshop_budget.evaluate_design(design, limit, tuning_wire)
        budget_after = budget_before
        budget_notes = []
    else:
        budget_before = workshop_budget.evaluate_design(design, limit, tuning_wire)
        budget_after = budget_before
        budget_notes = []
        if strict_budget and (budget_before["spent"] > limit * 1.15 or budget_before["rule_issue"] is not None):
            raise ArtError(
                f"构筑超出房主 {limit} 点竞技规则：{workshop_budget.format_budget_feedback(budget_before)}。"
                f"请严格按 {limit} 点上限调低伤害/拉长冷却/收紧范围或精简效果/加契约返点后重试。"
            )
        if auto_fit and (budget_before["spent"] > limit or budget_before["issue"] is not None):
            design, budget_before, budget_after, budget_notes = workshop_budget.fit_design_to_budget(
                design, limit, tuning_wire
            )
            # Sync fitted damages/reaches back into skills_meta by node ID for artwork stub consistency
            atk_by_id = {n["id"]: n for n in design["nodes"] if n["kind"] == 3}
            kept_meta = []
            for meta in skills_meta:
                atk_node = atk_by_id.get(meta.get("nodeId"))
                if atk_node is None:
                    continue
                meta["damage"] = atk_node["parameters"]["damage"]
                meta["reach"] = atk_node["parameters"]["range"]
                kept_meta.append(meta)
            skills_meta = kept_meta
            design["appearanceOnly"] = len(design["nodes"]) == 0

    melee_primary = next((s for s in skills_meta if s["actionType"] == 1), None) or next((s for s in skills_meta if s["usesMeleeArt"]), None)
    ranged_primary = next((s for s in skills_meta if s["actionType"] == 3), None) or next((s for s in skills_meta if s["usesRangedArt"]), None)
    if melee_primary and ranged_primary:
        route, route_label = "dual", "近远双槽（并行加速）"
    elif melee_primary:
        route, route_label = "melee_only", "仅近战/辅助（省去远程图）"
    elif ranged_primary:
        route, route_label = "ranged_only", "仅远程/区域（省去近战图）"
    else:
        route, route_label = "appearance_only", "纯外观（跳过攻击图）"

    return {
        "name": name,
        "theme": theme,
        "subject": subject,
        "appearance": appearance,
        "design": design,
        "skills": skills_meta,
        "melee_primary": melee_primary,
        "ranged_primary": ranged_primary,
        "route": route,
        "route_label": route_label,
        "room_rules": rules,
        "budget": budget_after,
        "budget_before": budget_before,
        "budget_notes": budget_notes,
    }


def demo_blueprint(description):
    """Offline demo blueprint showcasing full 3.2 v4 Witch's Cottage features."""
    subj = _clean_text(description, 16) or "星焰狐灵"
    return {
        "name": subj[:10],
        "subject": subj,
        "subjectKind": "creature",
        "theme": "3.2 演示角色：近战瞬步破盾 + 远程追踪分裂毒弹 + 闪避埋雷被动",
        "appearance": f"{subj}，通体深靛蓝配暖金星纹护甲，手持月光短刃与浮空星晶法球，轮廓硬朗且外描边清晰。",
        "health": 195,
        "move": 1.04,
        "dodgeCount": 3,
        "dodgeCooldown": 2.9,
        "skills": [
            {
                "binding": "left_tap",
                "name": "星弧斩",
                "kind": "melee",
                "action": "normal",
                "shape": "sector",
                "placement": "body",
                "damage": 18,
                "cooldown": 0.92,
                "reach": 1.85,
                "angle": 96,
                "windup": 0.12,
                "recovery": 0.18,
                "knockback": 0.25,
                "motion": "举起月光短刃向侧后蓄势，随后向前横扫出弧光，收刃稳住身形",
                "origin": "月光短刃刃尖",
                "effectVisual": "暖金与星蓝交织的新月形像素斩痕",
                "effects": [
                    {"kind": "mark", "trigger": "hit", "damage": 6, "percent": 18, "duration": 3.0},
                    {"kind": "whiffbacklash", "trigger": "release", "duration": 1.2},
                ],
            },
            {
                "binding": "right_tap",
                "name": "萤星裂弹",
                "kind": "ranged",
                "flight": "split",
                "tracking": True,
                "trackingTarget": "enemy",
                "trackingTurnSpeed": 120,
                "damage": 13,
                "cooldown": 1.35,
                "range": 15,
                "speed": 22,
                "radius": 0.20,
                "windup": 0.14,
                "recovery": 0.20,
                "motion": "托起浮空星晶向前推送，发射星焰弹丸后收回手掌",
                "origin": "浮空星晶中心",
                "effectVisual": "明亮的翠金星焰像素光弹，尾端带星尘余迹",
                "effects": [
                    {"kind": "poison", "trigger": "everyN", "triggerCount": 3, "damage": 4, "interval": 0.8, "duration": 3.2},
                    {"kind": "vulnerable", "trigger": "release", "percent": 28, "duration": 2.2},
                ],
            },
        ],
        "passives": [
            {"trigger": "onKill", "effects": [{"kind": "haste", "percent": 25, "duration": 4.0, "radius": 4.0}]}
        ],
    }


def _fallback_anchors(sheet, column, *, melee=False):
    """Compute reliable 5-direction normalized release anchors locally from the sprite silhouette.

    Used as a zero-latency fallback when the upstream vision API times out or returns 503 after all
    expensive sprite sheets have already been drawn, preventing a full generation failure.
    Rows follow fox_sheet order: 0=下, 1=右下, 2=右, 3=右上, 4=上; origin (0,0) is bottom-left.
    """
    cell = fox_sheet.CELL
    defaults = [
        {"x": 0.50, "y": 0.34},
        {"x": 0.66, "y": 0.38},
        {"x": 0.72, "y": 0.45},
        {"x": 0.66, "y": 0.54},
        {"x": 0.50, "y": 0.62},
    ]
    try:
        with Image.open(io.BytesIO(sheet)) as image:
            alpha = image.convert("RGBA").getchannel("A")
        points = []
        for row in range(5):
            mask = alpha.crop((column * cell, row * cell, (column + 1) * cell, (row + 1) * cell))
            bbox = mask.getbbox()
            if not bbox:
                points.append(dict(defaults[row]))
                continue
            left, top, right, bottom = bbox
            cx = (left + right) * 0.5 / cell
            # Convert image top-down y into Unity bottom-up y
            y_bot = 1.0 - bottom / cell
            y_top = 1.0 - top / cell
            cy = (y_bot + y_top) * 0.5
            h = max(0.05, y_top - y_bot)
            rx = right / cell
            if row == 0:      # 下
                px, py = cx, y_bot + h * 0.28
            elif row == 1:    # 右下
                px, py = min(0.95, rx - 0.03), cy - h * 0.10
            elif row == 2:    # 右
                px, py = min(0.95, rx - 0.02), cy
            elif row == 3:    # 右上
                px, py = min(0.95, rx - 0.03), cy + h * 0.10
            else:             # 上
                px, py = cx, min(0.95, y_top - h * 0.18)
            points.append({
                "x": round(_clamp_float(px, 0.05, 0.95, defaults[row]["x"]), 3),
                "y": round(_clamp_float(py, 0.05, 0.95, defaults[row]["y"]), 3),
            })
        if melee:
            return combat_form.resolve_melee_anchors({"anchors": points}, sheet, column)
        return points
    except Exception:
        return defaults


def _generate_art_slot(slot_key, primary, subject, atlas_png, action_reference, ask, draw, progress, trace, *,
                       demo=False, fast_local_anchors=False, worker=None, cancel_event=None, reuse_nearby_effects=False):
    gen_workers.check_cancelled(cancel_event)
    trace = gen_workers.WorkerTrace(trace, worker, cancel_event)
    ask = gen_workers.bind_worker(ask, worker, cancel_event, progress=progress)
    draw = gen_workers.bind_worker(draw, worker, cancel_event, progress=progress)
    melee = slot_key == "melee"
    label = "近战" if melee else "远程"
    skill_stub = {
        "name": primary["name"],
        "motion": primary["motion"],
        "effect": primary["effect"],
        "origin": primary["origin"],
        "shape": primary["shape"],
        "placement": primary["placement"],
        "reach": primary["reach"],
        "eventFrame": primary.get("eventFrame", combat_form.DEFAULT_EVENT_FRAME),
    }
    if demo:
        sheet = combat_trace.demo_sheet()
        with trace.step(f"生成{label}动作图集（离线演示）") as stage:
            trace.image(stage, f"演示{label}五向动作与特效", sheet)
            stage["preview"] = slot_key
        anchors = [{"x": 0.5, "y": 0.5}] * 5
    else:
        prompt = combat_form.draw_prompt(skill_stub, slot_key) + "\n" + combat_design.subject_contract(subject)
        cells, missing = None, {}
        for attempt in range(2):
            gen_workers.check_cancelled(cancel_event)
            progress(f"正在绘制{label}「{primary['name']}」的动作和特效…")
            raw = draw(prompt, action_reference, slot_key, f"绘制{label}动作与特效")
            try:
                with trace.step(f"切图并检查{label}动作") as stage:
                    cells, missing = fox_sheet.slice_sheet(raw, fit_canvas=True, attack=True, recover_effects=True,
                                                           reuse_nearby_effects=reuse_nearby_effects)
                    if missing:
                        stage["result"] = {"保留": "已通过的动作帧和特效", "待补绘": list(missing.values())}
                        trace.image(stage, "已通过的动作与特效（待补绘格留空）", fox_sheet.pack_sheet(cells))
                break
            except fox_sheet.NoUsableEffectCells:
                raise
            except ArtError as error:
                if attempt:
                    raise
                prompt += f"\n修正上一张图的问题（{error}）。缩小过于靠边的角色和配件，格与格之间留明显空隙。"
        if missing:
            progress(f"正在补绘{label}「{primary['name']}」缺少的特效…")
            ref, columns, rows = fox_sheet.effect_reference(missing)
            repair = draw(combat_form.effect_repair_prompt(skill_stub, slot_key, missing, columns, rows),
                          ref, slot_key, f"补绘{label}特效", reference_label="待补绘的特效占位图")
            with trace.step(f"合并补绘的{label}特效"):
                fox_sheet.fill_effect_cells(cells, missing, repair, columns, rows)
        with trace.step(f"打包{label}五向动作与特效") as stage:
            sheet = fox_sheet.pack_sheet(cells)
            if len(sheet) > 128 * 1024:
                raise ArtError("技能图集超过联机传输上限。")
            trace.image(stage, "五向动作与特效", sheet)
            stage["preview"] = slot_key
        if melee and primary["placement"] == "ground":
            with trace.step("核对近战落地帧锚点") as stage:
                anchors = [{"x": 0.5, "y": 0.0}] * 5
                stage["groundImpact"] = combat_form.ground_review(atlas_png, sheet, skill_stub)
                trace.image(stage, "落地动作与五向贴地图集", sheet)
        elif fast_local_anchors:
            with trace.step(f"定位{label}释放点（极速本地轮廓）") as stage:
                anchors = _fallback_anchors(sheet, skill_stub["eventFrame"], melee=melee)
                stage["result"] = {"anchors": anchors}
        else:
            progress(f"正在定位{label}「{primary['name']}」的释放点…")
            ref = combat_form.release_reference(sheet, skill_stub["eventFrame"])
            validate_anchor = (lambda data: combat_form.resolve_melee_anchors(data, sheet, skill_stub["eventFrame"])) if melee else combat_form.checked_anchors
            try:
                anchors = combat_form.validated_text(
                    ask, combat_form.anchors_prompt(skill_stub, melee=melee), "请定位这五帧的攻击起点。",
                    validate_anchor, trace, f"AI 定位{label}释放点", ref
                )
            except gen_scheduler.JobCancelledError:
                raise
            except Exception as error:
                with trace.step(f"定位{label}释放点（本地轮廓回退）") as stage:
                    anchors = _fallback_anchors(sheet, skill_stub["eventFrame"], melee=melee)
                    stage["result"] = {
                        "原因": f"视觉模型未在时限内响应（{error}），已根据角色像素轮廓自动定位 5 向释放点。",
                        "anchors": anchors,
                    }

    if melee:
        return {
            "enabled": True,
            "name": primary["name"],
            "motion": primary["motion"],
            "origin": primary["origin"],
            "effect": primary["effect"],
            "shape": primary["shape"],
            "action": primary["action"],
            "placement": primary["placement"],
            "windup": 0.14,
            "active": 0.10,
            "recovery": 0.18,
            "cooldown": 0.80,
            "damage": max(1.0, primary["damage"]),
            "knockback": 0.25,
            "reach": max(0.5, primary["reach"]),
            "angle": 360.0 if primary["shape"] == "circle" else 95.0,
            "radius": 0.22,
            "strikes": 2 if primary["action"] == "multi" else 0,
            "dashDistance": 1.2 if primary["action"] == "dash" else 0.0,
            "eventFrame": skill_stub["eventFrame"],
            "anchors": anchors,
            "effects": [],
            "sheet": base64.b64encode(sheet).decode("ascii"),
        }
    flight = primary["flight"]
    return {
        "enabled": True,
        "name": primary["name"],
        "motion": primary["motion"],
        "origin": primary["origin"],
        "effect": primary["effect"],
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
        "recovery": 0.18,
        "cooldown": 0.90,
        "damage": max(1.0, primary["damage"]),
        "knockback": 0.15,
        "speed": 22.0,
        "radius": 0.22,
        "distance": 15.0,
        "burstCount": 0,
        "burstInterval": 0.0,
        "eventFrame": skill_stub["eventFrame"],
        "anchors": anchors,
        "effects": [],
        "sheet": base64.b64encode(sheet).decode("ascii"),
    }


def pack_v4_form(atlas_png, compiled, melee_art, ranged_art):
    """Pack a native Unity FormCombat v4 fcMb chunk into the character PNG."""
    design = compiled["design"]
    payload = {
        "version": 4,
        "health": design["health"],
        "move": design["move"],
        "melee": {"enabled": False},
        "ranged": {"enabled": False},
        "workshop": design,
        "workshopWhitebox": False,
        "workshopMeleeArt": melee_art or {"enabled": False},
        "workshopRangedArt": ranged_art or {"enabled": False},
    }
    return combat_form.embed(atlas_png, payload)


def _validated_blueprint(ask, system, original, rules, trace, *, worker=None, cancel_event=None, progress=None):
    """Run LLM blueprint call with real-time itemized budget feedback on attempt 1 + guaranteed auto-fit on attempt 2."""
    prompt = system
    ask = gen_workers.bind_worker(ask, worker, cancel_event, progress=progress)
    trace = gen_workers.WorkerTrace(trace, worker, cancel_event)
    for attempt in range(2):
        raw = ask(prompt, original, "AI 设计 3.2 角色蓝图", None)
        try:
            with trace.step("AI 设计 3.2 角色蓝图 · 校验") as stage:
                strict = (attempt == 0) and (not rules["free_mode"])
                compiled = compile_blueprint(
                    json_object(raw), original, rules,
                    strict_budget=strict,
                    auto_fit=(not rules["free_mode"]),
                )
                ev = compiled["budget"]
                stage["result"] = {
                    "角色名": compiled["name"],
                    "主题": compiled["theme"],
                    "路线": compiled["route_label"],
                    "房主房间规则": "自由模式（不限点）" if rules["free_mode"] else f"竞技模式 · 上限 {rules['skill_point_limit']} 点",
                    "技能点评估": f"{ev['spent']:.1f} / {ev['limit']} 点（{ev['issue'] or '竞技可用'}）",
                    "自动校准": compiled["budget_notes"],
                    "基础属性": {
                        "生命": compiled["design"]["health"],
                        "移速": compiled["design"]["move"],
                        "闪避": f"{compiled['design']['dodgeCount']}次/{compiled['design']['dodgeCooldown']:.2f}s",
                    },
                    "节点数": len(compiled["design"]["nodes"]),
                }
                return compiled
        except (ValueError, TypeError) as error:
            if attempt:
                raise ArtError(str(error)) from error
            prompt = system + f"\n上次输出未通过校验：{error}\n请修正并重新输出完整 JSON。"


def _demo_compiled_blueprint(original, system, rules, rule_desc, trace):
    with trace.step("AI 设计 3.2 角色蓝图（离线演示）",
                    messages=[{"role": "system", "content": system}, {"role": "user", "content": original}]) as stage:
        raw_blueprint = demo_blueprint(original)
        stage["raw"] = json.dumps(raw_blueprint, ensure_ascii=False, indent=2)
    with trace.step("编译魔女小屋蓝图") as stage:
        compiled = compile_blueprint(raw_blueprint, original, rules, strict_budget=False, auto_fit=True)
        ev = compiled["budget"]
        stage["result"] = {
            "角色名": compiled["name"], "主题": compiled["theme"], "路线": compiled["route_label"],
            "房主房间规则": rule_desc, "技能点评估": f"{ev['spent']:.1f} / {ev['limit']} 点（{ev['issue'] or '竞技可用'}）",
            "自动校准": compiled["budget_notes"], "节点数": len(compiled["design"]["nodes"]),
            "基础属性": {"生命": compiled["design"]["health"], "移速": compiled["design"]["move"],
                       "闪避": f"{compiled['design']['dodgeCount']}次/{compiled['design']['dodgeCooldown']:.2f}s"},
            "技能概览": [{k: s[k] for k in ("binding", "name", "kind", "damage")} for s in compiled["skills"]],
        }
    return compiled


def generate(description, ask, draw, base, progress, trace, draw_error=ArtError, *, demo=False, room_rules=None,
             settings=None, cancel_event=None, use_coordinator=True):
    original = description.strip()
    rules = normalize_room_rules(room_rules)
    rule_desc = "自由模式" if rules["free_mode"] else f"竞技上限 {rules['skill_point_limit']} 点"
    cancel_event = cancel_event if cancel_event is not None else threading.Event()
    gen_workers.check_cancelled(cancel_event)
    workers = gen_workers.ProgressAggregator(progress)
    fast_local = bool((settings or {}).get("fast_local_anchors", False))
    manifest = None
    if use_coordinator:
        progress("正在协调角色外观与技能…")
        manifest = gen_coordinator.coordinate_chat(original, ask, trace, room_rules=rules, demo=demo,
                                                   settings=settings, cancel_event=cancel_event)

    def blueprint(report):
        system = gen_coordinator.build_constrained_chat_blueprint_prompt(original, rules, manifest)
        if demo:
            return _demo_compiled_blueprint(original, system, rules, rule_desc,
                                            gen_workers.WorkerTrace(trace, "blueprint", cancel_event))
        return _validated_blueprint(ask, system, original, rules, trace, worker="blueprint",
                                    cancel_event=cancel_event, progress=report)

    def base_art(report, prompt, subject):
        with trace.step("生成 30 帧角色底图", worker="base_art") as stage:
            if not demo:
                return gen_workers.bind_worker(base, "base_art", cancel_event, progress=report)(prompt, subject)
            atlas = combat_trace.demo_sheet()
            trace.image(stage, "演示角色图集", atlas)
            stage["preview"] = "movement"
            return atlas, atlas

    design_task = workers.task("blueprint", "3.2 技能蓝图", blueprint)
    if manifest is not None:
        wave = gen_workers.run_parallel_wave({
            "base_art": workers.task("base_art", "30 帧底图", base_art, manifest["base_prompt"], manifest["subject"]),
            "blueprint": design_task,
        }, cancel_event=cancel_event)
        compiled, (atlas_png, reference) = wave["blueprint"], wave["base_art"]
        # Keep subject consistent with the drawn Wave 1 base atlas for Wave 2 attack sheets.
        compiled["subject"] = manifest["subject"]
    else:
        compiled = design_task()
        gen_workers.check_cancelled(cancel_event)
        atlas_png, reference = workers.task("base_art", "30 帧底图", base_art, compiled["appearance"], compiled["subject"])()
    trace.record.update(chat_pipeline=CHAT_PIPELINE_VERSION, room_rules=rules, route=compiled["route"],
                        route_label=compiled["route_label"],
                        coordinator_source=manifest["source"] if manifest else ("fallback" if use_coordinator else "disabled"))
    trace.save()

    melee_primary = compiled["melee_primary"]
    ranged_primary = compiled["ranged_primary"]
    action_reference = (
        fox_sheet.attack_reference(reference)
        if (not demo and (melee_primary or ranged_primary))
        else reference
    )

    def slot_art(report, slot, primary):
        return _generate_art_slot(slot, primary, compiled["subject"], atlas_png, action_reference, ask, draw,
                                  report, trace, demo=demo, fast_local_anchors=fast_local,
                                  worker=slot + "_art", cancel_event=cancel_event)

    tasks = {slot + "_art": workers.task(slot + "_art", label, slot_art, slot, primary)
             for slot, label, primary in (("melee", "近战动作", melee_primary), ("ranged", "远程动作", ranged_primary))
             if primary}
    art = gen_workers.run_parallel_wave(tasks, cancel_event=cancel_event)

    progress("正在封装 3.2 魔女小屋形态 PNG…")
    with trace.step("打包 3.2 魔女小屋形态") as stage:
        gen_workers.check_cancelled(cancel_event)
        png = pack_v4_form(atlas_png, compiled, art.get("melee_art"), art.get("ranged_art"))
        trace.image(stage, "成品角色底图（原生 v4 魔女小屋格式）", png)
        stage["preview"] = "movement"
        ev = compiled["budget"]
        stage["result"] = {
            "格式版本": 4,
            "角色名": compiled["name"],
            "路线": compiled["route_label"],
            "房主房间规则": rule_desc,
            "技能点评估": f"{ev['spent']:.1f} / {ev['limit']} 点（{ev['issue'] or '竞技可用'}）",
            "节点数": len(compiled["design"]["nodes"]),
            "角色数值": {
                "health": compiled["design"]["health"],
                "move": compiled["design"]["move"],
                "dodgeCount": compiled["design"]["dodgeCount"],
                "dodgeCooldown": compiled["design"]["dodgeCooldown"],
            },
            "技能": [{k: s[k] for k in ("binding", "name", "kind", "damage")} for s in compiled["skills"]],
            "bytes": len(png),
        }
        return png
