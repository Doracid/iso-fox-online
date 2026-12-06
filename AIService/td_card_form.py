"""Five-direction tower-defense unit cards, with a basic attack and a manual ultimate."""
import base64
import copy
import io
import json
import math
from pathlib import Path
import re
import struct
import threading
import time
from tempfile import NamedTemporaryFile, TemporaryDirectory

from PIL import Image, ImageOps

import chat_form
import combat_design
import combat_form
import combat_trace
import fox_sheet
import gen_coordinator
import gen_scheduler
import gen_workers
import workshop_budget as budget
from drawn_animation import ArtError, json_object


TD_PIPELINE_VERSION = 1
# Card schema v1 covers the original 30 effect IDs. Raid adds effects to the
# shared combat compiler without extending the card schema.
TD_EFFECT_TO_ID = {kind: effect_id for kind, effect_id in chat_form.EFFECT_TO_ID.items() if 1 <= effect_id <= 30}
TD_EFFECT_IDS = frozenset(TD_EFFECT_TO_ID.values())
ROLES = ("vanguard", "guard", "sniper", "caster", "defender", "medic", "specialist")
STYLES = ("balanced", "burst", "control", "sustain", "swarm", "siege")
TARGETS = ("nearest_any", "buildings_only", "ally_support")
SP_RATE = {"auto": "spPerSecond", "offensive": "spPerAttack", "defensive": "spPerHit"}
MAX_FLOAT = combat_design.FLOAT_MAX
MIN_TIME = combat_design.MIN_INTERVAL
MAX_INT = 2**31 - 1
ATTACK = {
    "enabled": True, "name": "突击", "isRanged": False, "shape": "sector", "action": "normal",
    "flight": "straight", "windup": .14, "active": .10, "recovery": .20, "cooldown": .85,
    "damage": 28., "knockback": .25, "reach": 2.2, "angle": 100., "speed": 22., "radius": .22,
    "distance": 2.2, "pierce": 0, "limitedRange": True, "burstCount": 1, "burstInterval": .12,
    "strikes": 1, "dashDistance": 0., "tracking": False, "trackingTarget": "enemy",
    "trackingTurnSpeed": 120., "aimedImpact": False, "fieldOnly": False, "fieldAtAim": False,
    "effects": [], "eventFrame": 2,
}
MULTIPLIERS = ("damageMultiplier", "attackSpeedMultiplier", "moveMultiplier")
MECHANIC_FIELDS = ("duration", "radius", "interval", "damage", "strength", "healAmount",
                   "triggerCount", "triggerParam", "triggerCooldown")
QUICK_FLOAT32_MAX = 8.999


def _f32(value):
    try:
        return struct.unpack(">f", struct.pack(">f", float(value)))[0]
    except OverflowError:
        return math.inf if value > 0 else -math.inf


def _has_duration_buff(u):
    return (any(_f32(u[k]) > 1.0 for k in MULTIPLIERS)
            or _f32(u["rangeBonus"]) > 0.0
            or u["extraTargets"] > 0
            or bool(u["durationEffects"]))


def _object(value, field):
    if not isinstance(value, dict):
        raise ArtError(f"{field} 需要 JSON 对象。")
    return value


def _choice(raw, key, choices, default):
    value = raw.get(key, default)
    if value not in choices:
        raise ArtError(f"{key} 应为 {' / '.join(choices)}。")
    return value


def _num(raw, key, default, lo=0., hi=MAX_FLOAT, *, clamp=False):
    value = raw.get(key, default)
    if type(value) not in (float, int) or not -MAX_FLOAT <= value <= MAX_FLOAT:
        raise ArtError(f"{key} 需要有限的 Unity 数值。")
    if clamp:
        return float(max(lo, min(hi, value)))
    return float(combat_design.number(value, lo, hi, key))


def _int(raw, key, default, lo, hi, *, clamp=False):
    if type(raw.get(key, default)) is not int:
        raise ArtError(f"{key} 需要整数。")
    return int(_num(raw, key, default, lo, hi, clamp=clamp))


def room_rules_for_td(raw):
    raw = _object({} if raw is None else raw, "room_rules")
    if type(raw.get("free_mode", False)) is not bool or not isinstance(raw.get("balance_tuning", ""), str):
        raise ArtError("free_mode 需要布尔值，balance_tuning 需要字符串。")
    free_mode = raw.get("free_mode", False)
    limit_raw = raw.get("skill_point_limit", 200)
    if free_mode and limit_raw == 0:
        limit = 200
    else:
        limit = _int(raw, "skill_point_limit", 200, 1, MAX_INT)
    fast = raw.get("fast_single_sheet", False)
    if type(fast) is not bool:
        raise ArtError("fast_single_sheet 需要布尔值。")
    rules = {"free_mode": free_mode, "skill_point_limit": limit, "balance_tuning": raw.get("balance_tuning", "")}
    if fast:
        rules["fast_single_sheet"] = True
    return rules


def _effects(entries, *, ranged=False, passive=False, tracks_self=False):
    if not isinstance(entries, list):
        raise ArtError("效果需要 FormMechanic 数组。")
    result = []
    for raw in entries:
        _object(raw, "effect")
        if raw.get("condition") is not None:
            raise ArtError("请使用已支持的 trigger 字段描述条件。")
        trigger = _choice(raw, "trigger", chat_form.TRIGGER_TO_ID, "onKill" if passive else "hit")
        tid = chat_form.TRIGGER_TO_ID[trigger]
        raw_kind = raw.get("kind")
        kind = chat_form._clean_text(raw_kind, 32)
        eid = chat_form._resolve_effect_id(kind, tid, raw.get("target"))
        if eid not in TD_EFFECT_IDS:
            raise ArtError(f"未知的效果 kind={raw_kind!r}。")
        # Workshop's ally port compiles to a hit on the allied shield recipient.
        port = chat_form.TRIGGER_TO_ID["ally"] if eid == 9 and trigger == "hit" else tid
        action_type = 3 if ranged else 1
        if not (chat_form._allows_trigger(0 if passive else 3, action_type, tracks_self,
                                          2 if tracks_self else 0, port)
                and chat_form._allows_effect(port, passive, action_type, eid)):
            raise ArtError(f"效果 {kind} 无法使用触发器 {trigger}。")
        if eid in (5, 6, 8, 9):
            kind = "blink" if eid in (5, 6) else "shield"
            target = {5: "self", 6: "hit", 8: "self", 9: "ally"}[eid]
            if raw.get("target") not in (None, "", target):
                raise ArtError(f"{raw['kind']} 的目标必须为 {target}。")
            raw = dict(raw, target=target)
        if eid == 9:
            trigger = "hit"
        # Validate passive/ally ports above, then reuse the engine's numeric rules
        # for the corresponding self or hit mechanic without changing its wire trigger.
        numeric_trigger = "release" if passive else "hit" if trigger == "ally" else trigger
        entry = {k: v for k, v in raw.items() if k != "target" or v}
        if eid in chat_form.PACT_IDS:
            if entry.get("target", "self") != "self":
                raise ArtError("契约作用目标必须是自己。")
            checked = {"target": "self"}
            if eid in (27, 29):
                lo, hi = (.05, .25) if eid == 27 else (.15, .60)
                checked["strength"] = _num(raw, "strength", lo, lo, hi)
            if eid in (28, 29):
                lo, hi = (.8, 3.) if eid == 28 else (1.2, 6.)
                checked["duration"] = _num(raw, "duration", lo, lo, hi)
        elif kind == "bomb" and trigger == "ally":
            checked = combat_design.validate_effect(dict(entry, target="self"), kind, "release",
                                                    ranged, kind, [])
            checked["target"] = "ally"
        else:
            checked = combat_design.validate_effect(entry, kind, numeric_trigger, ranged, kind, [],
                                                    tracks_self=tracks_self)
        effect = {key: checked.get(key, 0) for key in MECHANIC_FIELDS}
        effect.update(kind=kind, trigger=trigger, target=checked.get("target", ""))
        if kind == "quick" and effect["strength"] > QUICK_FLOAT32_MAX:
            effect["strength"] = QUICK_FLOAT32_MAX
        if kind == "blink":
            effect["moveDirection"] = checked.get("moveDirection", 0)
        if trigger in ("everyN", "onHurtN"):
            effect["triggerCount"] = _int(raw, "triggerCount", 3, 2, 8)
        if trigger == "lowSelfHp":
            effect["triggerParam"] = _num(raw, "triggerParam", .4, .15, .65)
            effect["triggerCooldown"] = _num(raw, "triggerCooldown", 12., 6., 25.)
        result.append(effect)
    return result


def _attack(raw, *, support=False, instant=False):
    _object(raw, "attack")
    attack = dict(ATTACK)
    for key, default in ATTACK.items():
        if key == "enabled":
            continue
        if type(default) is bool:
            if type(raw.get(key, default)) is not bool:
                raise ArtError(f"{key} 必须是布尔值。")
            attack[key] = raw.get(key, default)
        elif type(default) is float:
            lo = MIN_TIME if key in ("active", "cooldown", "reach", "speed", "radius", "distance",
                                     "burstInterval") else 0.
            if key == "damage" and not (support or instant):
                lo = MIN_TIME
            attack[key] = _num(raw, key, default, lo, 360. if key == "angle" else MAX_FLOAT)
    for key, values in (("action", chat_form.MELEE_ACTIONS), ("shape", chat_form.SHAPES),
                        ("flight", chat_form.FLIGHTS), ("trackingTarget", chat_form.TRACKING_TARGETS)):
        attack[key] = _choice(raw, key, values, ATTACK[key])
    for key in ("pierce", "burstCount", "strikes"):
        attack[key] = _int(raw, key, ATTACK[key], 0 if key == "pierce" else 1, MAX_INT)
    attack["name"] = combat_design.text(raw.get("name", ATTACK["name"]), "attack.name", 32)
    attack["eventFrame"] = _int(raw, "eventFrame", 2, 1, 3)
    attack["effects"] = _effects(raw.get("effects", []), ranged=attack["isRanged"],
                                 tracks_self=attack["tracking"] and attack["trackingTarget"] == "self"
                                 and attack["flight"] == "return")
    if attack["damage"] == 0:
        helpful = any(e["kind"] == "heal" or (e["kind"], e["target"]) == ("shield", "ally")
                      for e in attack["effects"])
        if not (helpful or instant and attack["effects"]):
            raise ArtError("零伤害支援普攻需要治疗或队友护盾，零直接伤害的大招需要有效机制。")
    rounds = attack["burstCount"] if attack["isRanged"] else 1
    duration_total = (attack["windup"] + attack["active"] + attack["recovery"]
                      + (rounds - 1) * attack["burstInterval"])
    if not (MIN_TIME <= _f32(duration_total) <= MAX_FLOAT):
        raise ArtError("攻击动作总时长超出 Unity 有限浮点范围。")
    if not attack["isRanged"]:
        if attack["burstCount"] >= 2:
            raise ArtError("近战攻击不支持连发 burstCount >= 2。")
        if attack["action"] == "multi" and attack["strikes"] < 2:
            raise ArtError("近战多段攻击 action=multi 需要 strikes >= 2。")
        if attack["dashDistance"] != 0 and (attack["action"] != "dash" or attack["dashDistance"] < MIN_TIME):
            raise ArtError("近战 dashDistance 仅在 action=dash 时允许且须 >= 0.001。")
        if attack["tracking"]:
            raise ArtError("近战攻击不支持追踪 tracking。")
        if attack["fieldOnly"] or attack["fieldAtAim"]:
            raise ArtError("近战攻击不支持仅地面法阵 fieldOnly/fieldAtAim。")
        art = {**raw, **attack, "effect": raw.get("effect", raw.get("effectVisual"))}
        combat_design.check_melee_effects(art)
    else:
        if attack["dashDistance"] != 0:
            raise ArtError("远程攻击不支持 dashDistance。")
        if attack["aimedImpact"] and attack["flight"] in ("ricochet", "split", "return"):
            raise ArtError("远程 aimedImpact 不支持 ricochet/split/return 弹道。")
        if attack["fieldAtAim"] and not attack["fieldOnly"]:
            raise ArtError("fieldAtAim 仅在 fieldOnly=true 时可用。")
        if attack["fieldOnly"]:
            if (attack["damage"] != 0 or attack["burstCount"] >= 2 or attack["aimedImpact"]
                    or attack["flight"] != "straight" or not attack["effects"]
                    or any(e["kind"] not in budget.FIELD_KINDS or e["trigger"] != "release"
                           for e in attack["effects"])):
                raise ArtError("远程 fieldOnly 需满足 damage=0、burstCount=1、flight=straight 且仅包含 release 地面机制。")
        if attack["tracking"]:
            ally_support = any((e["kind"], e["target"]) == ("shield", "ally") or support and e["kind"] == "heal"
                              for e in attack["effects"])
            combat_design.tracking_config(attack, ally_support)
    return attack


def _ultimate(raw, free_mode):
    _object(raw, "ultimate")
    recovery = _choice(raw, "spRecovery", SP_RATE, "auto")
    kind = _choice(raw, "ultimateType", ("instant", "duration"), "instant")
    default_cost = 8. if recovery == "auto" else 2.
    if free_mode:
        cost = _num(raw, "spCost", default_cost, -MAX_FLOAT)
        if _f32(cost) < MIN_TIME:
            cost = default_cost
    else:
        cost = _num(raw, "spCost", default_cost, 6 if recovery == "auto" else 2, 40 if recovery == "auto" else 15, clamp=True)
    initial = _num(raw, "spInitial", 2., clamp=True)
    # Adjacent Python doubles can round to the same Unity float. If already
    # full after conversion, choose the preceding representable float32.
    cost32 = _f32(cost)
    initial32 = _f32(initial)
    if initial32 >= cost32:
        cost_bits, = struct.unpack(">I", struct.pack(">f", cost32))
        initial, = struct.unpack(">f", struct.pack(">I", cost_bits - 1))
    u = {"name": combat_design.text(raw.get("name", "决胜一击"), "ultimate.name", 32),
         "description": combat_design.text(raw.get("description", "主动发动决胜技能"), "ultimate.description"),
         "spRecovery": recovery, "spCost": cost, "ultimateType": kind,
         "spInitial": initial,
         "duration": 0., "rangeBonus": 0., "extraTargets": 0, "instantAttack": {"enabled": False},
         "durationEffects": [], **dict.fromkeys(MULTIPLIERS, 1.)}
    for field in SP_RATE.values():
        u[field] = 0.
    field = SP_RATE[recovery]
    rate = _num(raw, field, 1., -MAX_FLOAT)
    u[field] = rate if _f32(rate) >= MIN_TIME else 1.
    if kind == "instant":
        u["instantAttack"] = _attack(_object(raw.get("instantAttack"), "instantAttack"), instant=True)
        return u
    u["duration"] = _num(raw, "duration", 6., 2., MAX_FLOAT if free_mode else 15., clamp=True)
    for key in MULTIPLIERS:
        u[key] = _num(raw, key, 1., MIN_TIME)
    u["rangeBonus"] = _num(raw, "rangeBonus", 0.)
    u["extraTargets"] = _int(raw, "extraTargets", 0, 0, MAX_INT)
    u["durationEffects"] = _effects(raw.get("durationEffects", []), ranged=True)
    if not _has_duration_buff(u):
        u["damageMultiplier"] = 1.25
    return u


def td_cost(points):
    return max(1, min(10, int(round(1 + 3 * (max(points, 1.) / 200.) ** .65))))


def td_tier_budget(target_cost, base_limit=200):
    """Fair skill-point budget for target_cost (2..8) scaled to the room's 4-cost base_limit."""
    tier = max(2, min(8, int(target_cost)))
    return max(1.0, float(base_limit) * ((tier - 1.0) / 3.0) ** (1.0 / .65))


def _priced_effect(effect):
    kind, target = effect["kind"], effect["target"]
    ally = kind == "shield" and target == "ally"
    heal = effect["healAmount"]
    if kind == "heal" and not heal:
        heal = effect["strength"] * budget.LEGACY_HEAL_REF_HEALTH
    return dict(effect, is_ally_shield=ally, is_field=kind in budget.FIELD_KINDS,
                is_pact=kind in budget.PACT_KINDS, hits_ally=ally or effect["trigger"] == "ally", healAmount=heal)


def _workshop_price(payload, attack, passives, limits, tuning, *, single_cast=False):
    ranged = attack["isRanged"]
    rounds = attack["burstCount"] if ranged else 1
    cycle = 1.0 if single_cast else max(attack["cooldown"], attack["windup"] + attack["active"] + attack["recovery"]
                                       + (rounds - 1) * attack["burstInterval"])
    tracking = attack["tracking"]
    tracks_allies = tracking and attack["trackingTarget"] == "ally"
    eff_dash = attack["dashDistance"] or (1.2 if not ranged and attack["action"] == "dash" else 0.)
    eff_turn = attack["trackingTurnSpeed"] or ((720. if tracks_allies else 120.) if tracking else 0.)
    skill = dict(attack, flight=attack["flight"] if ranged else None, slot_lock=cycle, min_hold=0.,
                 burst_count=rounds, burst_interval=attack["burstInterval"], dash_distance=eff_dash,
                 field_at_aim=attack["fieldAtAim"], field_only=attack["fieldOnly"], utility=False,
                 aimed_impact=attack["aimedImpact"], tracking_turn_speed=eff_turn,
                 tracks_self=tracking and attack["trackingTarget"] == "self",
                 tracks_targets=tracking and attack["trackingTarget"] != "self",
                 tracks_allies=tracks_allies,
                 effects=[_priced_effect(e) for e in attack["effects"]])
    return budget._evaluate_version(payload, [skill], [_priced_effect(p) for p in passives], limits, tuning, True)


def _melee_coverage(attack):
    if attack["isRanged"]:
        return 1.
    if attack["shape"] == "circle":
        return 1.12
    return 1.06 if attack["shape"] == "sector" and attack["angle"] >= 100 else 1.


def evaluate_td_card_budget(card_payload, skill_point_limit=200, balance_tuning=""):
    """Price the compiled v5 payload. The SP recurrence weights manual activations."""
    card = card_payload["tdCard"]
    basic, u = card["basicAttack"], card["ultimate"]
    limits = budget.CompetitiveLimits(skill_point_limit)
    tuning = budget.parse_tuning_wire(balance_tuning)
    ev = _workshop_price(card_payload, basic, card["passives"], limits, tuning)
    base = max(0., ev["base_stats"] - 40. * max(0., 1. - card_payload["health"] / budget.MIN_HEALTH))
    cycle = max(basic["cooldown"], basic["windup"] + basic["active"] + basic["recovery"]
                + (basic["burstCount"] - 1 if basic["isRanged"] else 0) * basic["burstInterval"])
    basic_points = max(0., ev["skill_totals"][0] + ev["synergy"] - ev["pact_refund"]) * min(1., 2. / cycle)
    coverage = _melee_coverage(basic)
    basic_points *= coverage
    # Defensive SP assumes one incoming hit per second. Price the first charge
    # over a 30-second deployment, followed by the ordinary recovery cycle.
    rate = u["spPerSecond"] + u["spPerAttack"] / cycle + u["spPerHit"]
    casts_per_second = (rate + u["spInitial"] / 30.) / u["spCost"]
    if u["ultimateType"] == "instant":
        cast = _workshop_price(card_payload, u["instantAttack"], [], limits, tuning, single_cast=True)
        ultimate = (cast["skill_totals"][0] + cast["synergy"] - cast["pact_refund"]) * casts_per_second
        ultimate *= _melee_coverage(u["instantAttack"])
    else:
        uptime = min(1., u["duration"] * casts_per_second)
        enhanced = dict(basic, effects=basic["effects"] + u["durationEffects"])
        enhanced["damage"] = min(MAX_FLOAT, enhanced["damage"] * u["damageMultiplier"])
        for key in ("cooldown", "windup", "active", "recovery", "burstInterval"):
            enhanced[key] /= u["attackSpeedMultiplier"]
        enhanced["distance" if basic["isRanged"] else "reach"] += u["rangeBonus"]
        enhanced_payload = dict(card_payload, move=min(MAX_FLOAT, card_payload["move"] * u["moveMultiplier"]))
        buff = _workshop_price(enhanced_payload, enhanced, card["passives"], limits, tuning)
        # Apply reach coverage to attack value only; movement and health keep their base prices.
        attack_gain = (1 + u["extraTargets"]) * buff["skill_totals"][0] - ev["skill_totals"][0]
        ultimate = uptime * max(0., buff["spent"] - ev["spent"] + u["extraTargets"] * buff["skill_totals"][0]
                                + (coverage - 1) * attack_gain)
    group = 1 + .78 * (card["unitCount"] - 1)
    points = max(0., (base + basic_points + ev["passive_total"] + ultimate) * group)
    if not math.isfinite(points) or points > MAX_FLOAT:
        raise ArtError("技能点超出可表示的数值范围。")
    points = math.ceil(points * 10) / 10
    return {"skillPoints": points, "cost": td_cost(points), "base": base, "basicAttack": basic_points,
            "ultimate": ultimate, "passives": ev["passive_total"], "groupMultiplier": group}


class BudgetFitError(ArtError):
    pass


def _fit(payload, rules):
    """Interpolate toward a low-power version, retaining the archetype and art."""
    limit, tuning = rules["skill_point_limit"], rules["balance_tuning"]
    def candidate(scale, simplify):
        p = copy.deepcopy(payload)
        c = p["tdCard"]
        u = c["ultimate"]

        def toward(obj, key, floor):
            # Never increase a stat that already lies below the reference.
            start = min(floor, obj[key])
            obj[key] = start + (obj[key] - start) * scale

        toward(p, "health", 1.)
        toward(p, "move", .5)
        attacks = [c["basicAttack"]]
        if u["instantAttack"]["enabled"]:
            attacks.append(u["instantAttack"])
        for attack in attacks:
            for key, floor in (("damage", MIN_TIME), ("distance", .5), ("reach", .5),
                               ("speed", 12.), ("knockback", 0.), ("radius", .1),
                               ("trackingTurnSpeed", 60.), ("dashDistance", .1)):
                toward(attack, key, floor)
            toward(attack, "active", .1)
            for key in ("strikes", "burstCount"):
                floor = 2 if key == "strikes" and not attack["isRanged"] and attack["action"] == "multi" else 1
                toward(attack, key, floor)
                attack[key] = max(floor, round(attack[key]))
            if attack is c["basicAttack"]:
                attack["cooldown"] += (1. - scale) * (2. if not simplify else 90.)
        for e in c["passives"] + u["durationEffects"] + [e for a in attacks for e in a["effects"]]:
            toward(e, "damage", 0.)
            toward(e, "healAmount", 1.)
            if e["kind"] in ("shield", "pull", "slow", "ground", "mark", "haste", "power", "drain", "recall"):
                toward(e, "strength", .01)
            elif e["kind"] == "quick":
                toward(e, "strength", .015)
            elif e["kind"] == "heal":
                if not e["healAmount"] and e["strength"] > 0:
                    toward(e, "strength", .01)
                toward(e, "radius", .1)
            if e["kind"] in ("root", "cripple", "slow", "haste", "power", "quick", "shield", "mark"):
                toward(e, "duration", .1)
        for key in MULTIPLIERS:
            toward(u, key, 1.)
        toward(u, "rangeBonus", 0.)
        u["extraTargets"] = round(u["extraTargets"] * scale)
        if simplify:
            # Discrete costs (extra units and trigger taxes) can exceed a tiny
            # room limit even after reducing every continuous attack parameter.
            c["unitCount"] = 1 + round((c["unitCount"] - 1) * scale)
            c["passives"] = c["passives"][:round(len(c["passives"]) * scale)]
            u["durationEffects"] = u["durationEffects"][:round(len(u["durationEffects"]) * scale)]
            for attack in attacks:
                effects = attack["effects"]
                keep = round(len(effects) * scale)
                reduced = effects[:keep]
                if attack["damage"] == 0 or attack["tracking"] and attack["trackingTarget"] == "ally":
                    support = next((e for e in effects if e["kind"] == "heal"
                                    or (e["kind"], e["target"]) == ("shield", "ally")), None)
                    if support and support not in reduced:
                        reduced.append(support)
                if attack["damage"] == 0 and not reduced:
                    reduced = effects[:1]
                attack["effects"] = reduced
            rate = SP_RATE[u["spRecovery"]]
            toward(u, rate, .001)
            toward(u, "spInitial", 0.)
        if u["ultimateType"] == "duration" and not _has_duration_buff(u):
            u["damageMultiplier"] = 1.01
        basic = c["basicAttack"]
        c["attackRange"] = basic["distance" if basic["isRanged"] else "reach"]
        return p, evaluate_td_card_budget(p, limit, tuning)

    for simplify in (False, True):
        best, ev = candidate(0., simplify)
        if ev["skillPoints"] <= limit:
            break
    else:
        raise BudgetFitError(f"最小可用设计仍超过 {limit} 点，请调整技能组合。")
    low, high = 0., 1.
    for _ in range(32):
        mid = (low + high) / 2
        adjusted, price = candidate(mid, simplify)
        if price["skillPoints"] <= limit:
            low, best, ev = mid, adjusted, price
        else:
            high = mid
    return best, ev


def _requested_stats(description):
    """Unambiguous TD stat literals. HP parsing shares the shield/health exclusions."""
    stats = {}
    health = combat_form.requested_health(description)
    if health is not None:
        stats["health"] = health
    q = combat_form.QUANTITY
    # Keep ultimate and periodic damage out of the basic-attack shorthand.
    for part in re.split(r"[，,。；;\n]", description):
        for section in re.split(r"(?=大招|普攻|终结技|左键|右键)", part):
            if not section or re.search(r"每跳|每秒伤害|额外|附加|总伤|流血|中毒|燃烧|爆炸|震波|区域", section):
                continue
            damage_key = "instantDamage" if section.startswith(("大招", "终结技", "右键")) else "damage"
            patterns = (q + r"\s*(?:点)?(?:攻击力|攻(?!速|击速度)|伤害)",
                        r"(?:攻击力|伤害|普攻)\s*(?:为|是|=|：|:)?\s*" + q)
            for pattern in patterns:
                match = re.search(pattern, section)
                if match:
                    stats[damage_key] = combat_form.quantity_value(match)
                    break
    for key, label in (("move", "移速"), ("attackRange", "普攻射程|射程|攻击距离|普攻距离"),
                       ("spCost", "技力消耗|消耗技力"), ("spInitial", "初始技力"),
                       ("unitCount", "单位数量"), ("cooldown", "普攻冷却"),
                       ("duration", "大招持续时间|大招持续"), ("unitRadius", "单位半径"),
                       ("aggroRange", "索敌范围|警戒范围"), ("deploySeconds", "部署时间")):
        match = re.search(r"(?:" + label + r")\s*(?:为|是|=|：|:)?\s*" + q, description)
        if match:
            stats[key] = combat_form.quantity_value(match)
    return stats


def _art_spec(raw, attack, subject):
    art = {key: attack[key] for key in ("name", "damage", "reach", "shape", "action", "flight", "eventFrame")}
    for key, default in (("motion", "主体向前发力后回到待机姿态"), ("origin", "主体前端"),
                         ("effect", "明亮的像素光弹" if attack["isRanged"] else "弧形像素斩痕")):
        art[key] = combat_design.text(raw.get(key, default), key)
    art["placement"] = _choice(raw, "placement", ("body", "ground"), "body")
    combat_design.check_subject_text(subject, *[art[k] for k in ("name", "motion", "origin", "effect")])
    if not attack["isRanged"]:
        combat_design.check_melee_effects(art)
    return art


def normalize_generated_attacks(raw, description):
    """Repair only model defaults. The compiler remains strict for caller-supplied blueprints."""
    card = _object(raw.get("tdCard"), "tdCard")
    ultimate = _object(card.get("ultimate"), "ultimate")
    # Be conservative about both wire field names and natural-language numeric instructions.
    labels = {"eventFrame": "帧", "cooldown": "冷却|攻击间隔", "strikes": "段|连击|连斩",
              "burstCount": "连发|连射", "dashDistance": "突进|冲刺|位移"}
    number = r"[-+]?\d|[零一二两三四五六七八九十百]"
    def specified(key):
        term = "(?:" + labels[key] + ")"
        return (key.lower() in description.lower()
                or re.search(term + r"[^，。；,;\n]{0,7}(?:" + number + ")", description)
                or re.search("(?:" + number + r")[.\d秒米格次发下第\s]{0,7}" + term, description))

    for attack in (card.get("basicAttack"), ultimate.get("instantAttack")):
        if not isinstance(attack, dict):
            continue
        frame = attack.get("eventFrame")
        if type(frame) is int and not 1 <= frame <= 3 and not specified("eventFrame"):
            attack["eventFrame"] = max(1, min(3, frame))
        cooldown = attack.get("cooldown")
        if type(cooldown) in (float, int) and -MAX_FLOAT <= cooldown < MIN_TIME and not specified("cooldown"):
            attack["cooldown"] = ATTACK["cooldown"]
        if attack.get("isRanged", False) is False:
            strikes, burst = attack.get("strikes", 1), attack.get("burstCount", 1)
            if attack.get("action") == "multi" and type(strikes) is int and strikes < 2 and not specified("strikes"):
                attack["strikes"] = 2
            if type(burst) is int and burst >= 2 and not specified("burstCount"):
                attack["burstCount"] = 1
        elif attack.get("isRanged") is True:
            dash = attack.get("dashDistance", 0)
            if type(dash) in (int, float) and -MAX_FLOAT <= dash <= MAX_FLOAT and dash != 0 and not specified("dashDistance"):
                attack["dashDistance"] = 0.
    effect_lists = [card.get("passives"), ultimate.get("durationEffects")]
    for attack in (card.get("basicAttack"), ultimate.get("instantAttack")):
        if isinstance(attack, dict):
            effect_lists.append(attack.get("effects"))
    for effects in effect_lists:
        if not isinstance(effects, list):
            continue
        for effect in effects:
            if not isinstance(effect, dict):
                continue
            kind = chat_form._clean_text(effect.get("kind"), 32)
            trigger = effect.get("trigger")
            if kind in ("heal", "haste", "power", "quick") and trigger in ("ally", "hit", "impact"):
                effect["trigger"] = "release"
                effect.pop("target", None)
            elif kind in ("self_shield", "cleanse", "recall") and trigger in ("ally", "hit", "impact"):
                effect["trigger"] = "release"
            elif (kind == "ally_shield" or (kind == "shield" and effect.get("target") == "ally")) and trigger == "release":
                effect["trigger"] = "hit"
                effect["target"] = "ally"
            radius = effect.get("radius")
            if kind == "heal" and (radius is None or (type(radius) in (int, float) and 0 <= radius < .1)):
                effect["radius"] = 4.0
            elif kind in ("ground", "pulse", "wave", "trap", "moving", "pull", "blast", "bomb") and (
                    radius is None or (type(radius) in (int, float) and 0 <= radius < .1)):
                effect["radius"] = 2.0


def compile_blueprint(raw, description, room_rules=None, *, first_attempt=False):
    rules = room_rules_for_td(room_rules)
    _object(raw, "blueprint")
    subject = combat_design.validate_subject(raw, description)
    appearance = chat_form._sanitize_appearance(combat_design.text(raw.get("appearance"), "appearance", 240))
    c = _object(raw.get("tdCard"), "tdCard")
    name = combat_design.text(c.get("name"), "tdCard.name", 10)
    if not re.fullmatch(r"[\u3400-\u9fff]{2,10}", name):
        raise ArtError("卡名应为 2–10 个汉字。")
    theme = combat_design.text(c.get("theme"), "tdCard.theme")
    combat_design.check_subject_text(subject, appearance, name, theme)
    if not appearance:
        raise ArtError("appearance 需要描述主体外观。")
    target = _choice(c, "targetRule", TARGETS, TARGETS[0])
    basic = _attack(c.get("basicAttack"), support=target == "ally_support")
    u = _ultimate(c.get("ultimate"), rules["free_mode"])
    combat_design.check_subject_text(subject, u["description"], u["name"])
    if u["instantAttack"]["enabled"] and not u["instantAttack"]["isRanged"]:
        combat_design.check_melee_effects({"name": u["name"], "description": u["description"]})
    reach = basic["distance" if basic["isRanged"] else "reach"]
    card = {"name": name, "theme": theme, "targetRule": target, "attackRange": reach,
            "aggroRange": max(4.5, reach, _num(c, "aggroRange", 6., clamp=True)),
            "unitCount": _int(c, "unitCount", 1, 1, 6, clamp=True),
            "unitRadius": _num(c, "unitRadius", .44, .35, .80, clamp=True),
            "deploySeconds": _num(c, "deploySeconds", .9, .4, 2., clamp=True),
            "basicAttack": basic, "ultimate": u, "passives": _effects(c.get("passives", []), passive=True)}
    payload = {"version": 5, "role": _choice(raw, "role", ROLES, "guard"),
               "style": _choice(raw, "style", STYLES, "balanced"),
               "health": _num(raw, "health", 240., MIN_TIME), "move": _num(raw, "move", 1.),
               "melee": {"enabled": False}, "ranged": {"enabled": False}, "tdCard": card}
    arts = [_art_spec(c["basicAttack"], basic, subject)]
    if u["instantAttack"]["enabled"]:
        arts.append(_art_spec(c["ultimate"]["instantAttack"], u["instantAttack"], subject))
    if rules["free_mode"]:
        combat_form.check_requested_numbers({**payload, "melee": basic, "ranged": u["instantAttack"]}, description)
        actual = {**payload, **card, **basic, **u, "instantDamage": u["instantAttack"].get("damage", 0.)}
        for key, value in _requested_stats(description).items():
            if not math.isclose(actual[key], value, rel_tol=1e-6):
                raise ArtError(f"自由房必须保留玩家指定的 {key}={value:g}。")
    limit = rules["skill_point_limit"]
    raw_tier = c.get("targetCost")
    if not rules["free_mode"] and type(raw_tier) is int and 2 <= raw_tier <= 8:
        effective_limit = td_tier_budget(raw_tier, limit)
    else:
        effective_limit = limit
    fit_rules = rules if effective_limit == limit else {**rules, "skill_point_limit": effective_limit}
    ev = evaluate_td_card_budget(payload, effective_limit, rules["balance_tuning"])
    if not rules["free_mode"] and ev["skillPoints"] > effective_limit:
        payload, ev = _fit(payload, fit_rules)
    if ev["skillPoints"] > MAX_FLOAT:
        raise ArtError("此设计的技能点超过 Unity 可读取的有限浮点范围。")
    payload["tdCard"].update(cost=ev["cost"], skillPoints=ev["skillPoints"])
    return payload, subject, appearance, arts


def td_blueprint_prompt(description, room_rules):
    rules = room_rules_for_td(room_rules)
    rule = ("自由房，逐项保留玩家明确指定的数值。"
            if rules["free_mode"] else f"竞技房，4费基准 {rules['skill_point_limit']} 点，按 targetCost 自动缩放公平预算。")
    vehicle = combat_design.standalone_vehicle(description)
    return (
        f"设计方舟式塔防单位卡牌，自动普攻，玩家手动触发大招。{rule}只输出 JSON。"
        + combat_design.SUBJECT_RULE + combat_design.MELEE_EFFECT_RULE
        + "appearance 仅描述单位透明像素本体，去除地面、地板、地砖、底座和阴影。"
        f"职业 role 从 {', '.join(ROLES)} 选择，以4费为基准，以下为参考而非硬限制："
        "先锋低费快移（约1.2），可成小群；近卫均衡近战（约240血、射程2）；狙击高单点（约170血、射程6）；"
        "术师范围或机制爆发（约160血、射程5）；重装高费慢速（约350血起、移速0.8）；"
        "医疗治疗护盾（约175血、射程5）；特种以控制、位移或奇效换取基础输出。"
        f"style 可选 {', '.join(STYLES)}。按玩家意图选择，不必凑齐机制。"
        "输出顶层 subject、subjectKind、appearance、role、style、health、move、tdCard。"
        "tdCard 必填 name（2–10 个汉字）、theme、targetCost（2–8 整数费档）、unitCount(1–6)、unitRadius(0.35–0.80)、"
        "deploySeconds(0.4–2)、aggroRange、targetRule(nearest_any/buildings_only/ally_support)、"
        "basicAttack、ultimate 和 passives。cost、skillPoints、sheet、anchors 由服务端生成。"
        "targetCost 分档：2–3 费轻量先锋/杂兵，4–5 费常规主力/医疗，6–8 费重装/巨像/高爆发。瞬发按单次价值和施法频率计价。"
        "攻击填 name、isRanged、damage、cooldown、motion、origin、effect；近战 reach/angle，远程 distance/speed。"
        f"可选 shape={chat_form.SHAPES}、action={chat_form.MELEE_ACTIONS}、flight={chat_form.FLIGHTS}；"
        "近战 multi 用 strikes≥2；远程可选 burstCount、tracking 或 fieldOnly，dashDistance 为0。eventFrame 为1–3整数。零伤害需治疗/护盾等有效支援。省略未使用的可选字段。"
        "ultimate 填 name、description、ultimateType、spRecovery、spCost、spInitial（小于消耗）。"
        "auto 用 spPerSecond（消耗6–40），offensive/defensive 分别用 spPerAttack/spPerHit（消耗2–15），其他速率为0。"
        "instant 填独立 instantAttack；duration 填 duration（至少2秒，竞技最多15秒）和至少一项强化："
        "damageMultiplier/attackSpeedMultiplier/moveMultiplier/rangeBonus/extraTargets/durationEffects。"
        f"effects/durationEffects/passives 是平坦数组，每项 kind 取 {', '.join(TD_EFFECT_TO_ID)}，"
        f"trigger 取 {', '.join(chat_form.TRIGGER_TO_ID)}，按需填 {', '.join(MECHANIC_FIELDS)}。"
        "普通命中省略 target，强度和阈值用比例。被动触发限 onKill/onDodge/onShieldBreak/lowSelfHp/onHurtN。"
        + combat_design.subject_contract({"name": vehicle, "standalone": True} if vehicle else None)
    )


def _demo_blueprint(description):
    subject = combat_design.standalone_vehicle(description)
    first = re.split(r"[，,。；;\s]", description)[0]
    noun = subject or re.sub(r"^.*?的(?=[\u3400-\u9fff])", "", first) or description[:10]
    names = re.findall(r"[\u3400-\u9fff]{2,10}", noun)
    name = names[0] if names else "巡星卫士"
    stats = _requested_stats(description)
    recovery = ("defensive" if re.search("受击|受击回复|防御回复|defensive", description, re.I) else
                "offensive" if re.search("攻击回复|攻击回|攻回|offensive", description, re.I) else "auto")
    duration = bool(re.search("持续|强化|duration", description, re.I))
    support = bool(re.search("医疗|治疗|medic", description, re.I))
    ranged = support or bool(re.search("狙击|远程|射手", description))
    attack = {"name": "援护" if support else "穿锋", "isRanged": ranged,
              "damage": stats.get("damage", 0. if support else 28.), "cooldown": stats.get("cooldown", .85),
              "distance" if ranged else "reach": stats.get("attackRange", 5. if ranged else 2.2)}
    if support:
        attack["effects"] = [{"kind": "heal", "trigger": "release", "radius": 2., "healAmount": 18.}]
    u = {"name": "战意昂扬" if duration else "贯星一击",
         "description": "短时间强化普攻" if duration else "向目标释放一次强化攻击",
         "spRecovery": recovery, "spInitial": stats.get("spInitial", 2.), "spCost": stats.get("spCost", 8.),
         "ultimateType": "duration" if duration else "instant", "duration": 5., "damageMultiplier": 1.6,
         "instantAttack": {"name": "贯星", "isRanged": not ranged, "damage": stats.get("instantDamage", 58.)}}
    card = {"name": name, "theme": u["description"], "unitCount": int(stats.get("unitCount", 1)),
            "targetRule": "ally_support" if support else "nearest_any", "basicAttack": attack, "ultimate": u}
    for key in ("unitRadius", "aggroRange", "deploySeconds"):
        if key in stats:
            card[key] = stats[key]
    if "duration" in stats:
        u["duration"] = stats["duration"]
    return {"subject": noun, "subjectKind": "object" if subject else "creature",
            "appearance": f"{noun}，深紫色轮廓与金色纹饰，主体清晰。",
            "health": stats.get("health", 240.), "move": stats.get("move", 1.),
            "role": "medic" if support else "sniper" if ranged else "guard", "style": "sustain" if duration else "burst",
            "tdCard": card}


def blueprint_preview(payload):
    card = payload["tdCard"]
    basic, ult = card["basicAttack"], card["ultimate"]
    return dict(name=card["name"], cost=card["cost"], health=payload["health"], move=payload["move"],
                role=payload["role"], basicName=basic["name"], basicRanged=basic["isRanged"],
                basicDamage=basic["damage"], ultimateName=ult["name"], ultimateType=ult["ultimateType"],
                spRecovery=ult["spRecovery"], spCost=ult["spCost"], summary=ult["description"])


def atomic_write(path, content):
    temporary = NamedTemporaryFile(dir=path.parent, delete=False)
    name = Path(temporary.name)
    try:
        with temporary:
            temporary.write(content)
        name.replace(path)
    finally:
        name.unlink(missing_ok=True)


def validate_base(atlas):
    with Image.open(io.BytesIO(atlas)) as image:
        if (image.format != "PNG" or image.size != fox_sheet.SIZE
                or image.convert("RGBA").getchannel("A").getextrema() != (0, 255)):
            raise ArtError("卡牌底图须为 312×260 透明 PNG。")


def load_checkpoint(folder):
    try:
        state = json.loads((folder / "checkpoint.json").read_text("utf-8"))
        atlas = (folder / "base-atlas.png").read_bytes()
        validate_base(atlas)
        preview = blueprint_preview(state["payload"])
        slot_count = 2 if preview["ultimateType"] == "instant" else 1
        if (state["payload"]["version"] != 5 or not isinstance(state["subject"], dict)
                or not isinstance(state["arts"], list) or len(state["arts"]) != slot_count
                or type(state["base_ready_ms"]) is not int or "manifest" not in state):
            return None
        for drawn in (state["basic_drawn"], state["ultimate_drawn"]):
            if drawn is not None:
                if len(drawn["anchors"]) != 5:
                    return None
                sheet = base64.b64decode(drawn["sheet"], validate=True)
                with Image.open(io.BytesIO(sheet)) as image:
                    if image.format != "PNG" or image.size != fox_sheet.SIZE:
                        return None
                    image.verify()
        return state, atlas
    except (KeyError, TypeError, ValueError, OSError, ArtError):
        return None


def save_checkpoint(folder, state):
    atomic_write(folder / "checkpoint.json", json.dumps(state, ensure_ascii=False).encode("utf-8"))


def pack_card(atlas, state, *, fallback=False):
    payload = copy.deepcopy(state["payload"])
    card = payload["tdCard"]
    for key, attack in (("basic_drawn", card["basicAttack"]), ("ultimate_drawn", card["ultimate"]["instantAttack"])):
        if not attack["enabled"]:
            continue
        if state[key]:
            attack.update(state[key])
        elif fallback:
            attack.update(fallbackArt=True, anchors=[dict(x=x, y=y) for x, y in
                          ((.50, .34), (.66, .38), (.72, .45), (.66, .54), (.50, .62))])
        else:
            raise ArtError("攻击图集尚未完成。")
    return combat_form.embed(atlas, payload)


ROLE_COLORS = dict(vanguard="#4ca682", guard="#bb7350", sniper="#5c93bd", caster="#a176be",
                   defender="#9f9368", medic="#63ac9a", specialist="#9b789a")


def publish_playable(folder, payload):
    template = Path(__file__).resolve().parents[1] / "Assets/Resources/DefaultForms/Fox.bytes"
    with Image.open(template) as fox:
        tinted = ImageOps.colorize(fox.convert("L"), black="#282335", white="#fff6df",
                                   mid=ROLE_COLORS[payload["role"]])
        tinted.putalpha(fox.getchannel("A"))
        buffer = io.BytesIO()
        tinted.save(buffer, format="PNG")
    png = pack_card(buffer.getvalue(), dict(payload=payload, basic_drawn=None, ultimate_drawn=None), fallback=True)
    atomic_write(folder / "td-card-playable.png", png)


def publish_card(trace, atlas, state, *, degraded=False, single_sheet=False):
    card = state["payload"]["tdCard"]
    png = pack_card(atlas, state, fallback=degraded or single_sheet)
    atomic_write(trace.folder / "td-card.png", png)
    u = card["ultimate"]
    trace.record["td_result"] = dict(name=card["name"], skill_points=card["skillPoints"], cost=card["cost"],
                                     ultimate_type=u["ultimateType"], sp_recovery=u["spRecovery"],
                                     animation_mode=fox_sheet.MODE, td_pipeline_version=TD_PIPELINE_VERSION,
                                     summary=card["theme"])
    if single_sheet:
        trace.record["td_result"]["fast_single_sheet"] = True
    if degraded:
        trace.record["td_result"]["degraded"] = True
    trace.finish("ready")
    return png


def _generate(description, room_rules, services, folder, progress, demo, settings=None, cancel_event=None, resume=False):
    rules = room_rules_for_td(room_rules)
    if not isinstance(description, str) or not 1 <= len(description.strip()) <= 1000:
        raise ArtError("卡牌描述需要是 1 至 1000 字。")
    description = description.strip()
    trace = services.get("trace") or combat_trace.Trace(folder, description, "td_demo" if demo else "td_card")
    cancel_event = cancel_event or threading.Event()
    lock = combat_trace.folder_lock(folder)
    workers = gen_workers.ProgressAggregator(progress)
    manifest = None
    fast_anchors = (settings or {}).get("td_fast_local_anchors", True)

    def blueprint(report):
        ask = None if demo else gen_workers.bind_worker(services["ask"], "blueprint", cancel_event, progress=report)
        prompt = td_blueprint_prompt(description, rules)
        if manifest:
            prompt += ("\n底图正在同步绘制，严格沿用定稿主体、外观、武器和色板：" +
                       json.dumps({k: manifest[k] for k in ("subject", "appearance", "weaponOrOrgan", "palette")},
                                  ensure_ascii=False))
        for attempt in range(2):
            gen_workers.check_cancelled(cancel_event)
            reply = None if demo else ask(prompt, description, "AI 设计塔防单位卡牌", None, max_tokens=1500)
            with trace.step("校验塔防卡牌蓝图", worker="blueprint") as stage:
                try:
                    raw = _demo_blueprint(description) if demo else json_object(reply)
                    if manifest:
                        raw.update(subject=manifest["subject"]["name"], subjectKind=manifest["subject"]["kind"],
                                   appearance=manifest["appearance"])
                    if not demo and not rules["free_mode"]:
                        normalize_generated_attacks(raw, description)
                    compiled = compile_blueprint(raw, description, rules)
                except BudgetFitError:
                    raise
                except (ValueError, TypeError) as error:
                    if demo or attempt:
                        raise ArtError(str(error)) from error
                    stage["validation_error"] = str(error)
                    report("正在修正塔防蓝图（1/1）…")
                    prompt += f"\n上次校验反馈：{error} 请重新输出完整 JSON。"
                    continue
                card = compiled[0]["tdCard"]
                stage["result"] = {"name": card["name"], "cost": card["cost"], "skillPoints": card["skillPoints"]}
                preview = blueprint_preview(compiled[0])
                with lock:
                    gen_workers.check_cancelled(cancel_event)
                    publish_playable(folder, compiled[0])
                    trace.record.update(blueprint_preview=preview, playable_ready=True)
                    trace.save()
                if services.get("preview"):
                    services["preview"](preview)
                return compiled

    def base_art(report, appearance, subject):
        if demo:
            return fox_sheet.normalize_sheet(combat_trace.demo_sheet(), fit_canvas=True), None
        return gen_workers.bind_worker(services["base"], "base_art", cancel_event, local_review=True,
                                       progress=report)(appearance, subject)

    try:
        trace.record.update(room_rules=rules, td_pipeline_version=TD_PIPELINE_VERSION)
        trace.record.update({k: room_rules[k] for k in ("room_match_id", "owner_slot") if k in (room_rules or {})})
        if resume:
            saved = load_checkpoint(folder)
            if saved is None:
                raise ArtError("找不到有效的底图和蓝图断点。")
            state, atlas = saved
            payload, subject, arts = state["payload"], state["subject"], state["arts"]
            raw_reference = atlas
            with lock:
                if not (folder / "td-card-playable.png").is_file():
                    publish_playable(folder, payload)
            if services.get("preview"):
                services["preview"](blueprint_preview(payload))
        else:
            if not demo:
                progress("正在协调塔防单位外观…")
                system = ("你是塔防卡牌的快速美术协调器。根据玩家原文锁定主体、武器和色板，不设计数值。"
                          "只返回 JSON：name（中文卡名）、subject（原文主体词）、subjectKind（object/creature/person/composite）、"
                          "appearance（仅描述角色本体）、palette、weaponOrOrgan、silhouette。" + combat_design.SUBJECT_RULE)
                manifest = gen_coordinator.coordinate_chat(description, services["ask"], trace, system=system,
                                                           room_rules=rules, settings=settings, cancel_event=cancel_event)
            design = workers.task("blueprint", "塔防蓝图", blueprint)
            if manifest:
                wave = gen_workers.run_parallel_wave({
                    "base_art": workers.task("base_art", "单位底图", base_art, manifest["base_prompt"], manifest["subject"]),
                    "blueprint": design}, cancel_event=cancel_event)
                payload, subject, _, arts = wave["blueprint"]
                atlas, raw_reference = wave["base_art"]
            else:
                payload, subject, appearance, arts = design()
                atlas, raw_reference = workers.task("base_art", "单位底图", base_art, appearance, subject)()
            validate_base(atlas)
            with lock:
                gen_workers.check_cancelled(cancel_event)
                atomic_write(folder / "base-atlas.png", atlas)
                state = dict(payload=payload, subject=subject, arts=arts, manifest=manifest,
                             basic_drawn=None, ultimate_drawn=None, base_ready_ms=time.time_ns() // 1_000_000)
                save_checkpoint(folder, state)
        with lock:
            gen_workers.check_cancelled(cancel_event)
            base_path = folder / "td-card-base.png"
            if not resume or not base_path.is_file():
                base_png = pack_card(atlas, dict(payload=payload, basic_drawn=None, ultimate_drawn=None), fallback=True)
                atomic_write(base_path, base_png)
            if services.get("base_ready"):
                services["base_ready"]()
            if rules.get("fast_single_sheet") or (settings or {}).get("td_fast_single_sheet"):
                return publish_card(trace, atlas, state, single_sheet=True)
        reference = None if demo else fox_sheet.attack_reference(raw_reference)
        card = payload["tdCard"]

        def draw_art(report, key, attack, art):
            slot = "ranged" if attack["isRanged"] else "melee"
            if demo:
                sheet = fox_sheet.normalize_sheet(combat_trace.demo_sheet(slot), fit_canvas=True, attack=True)
                return {"sheet": base64.b64encode(sheet).decode("ascii"),
                        "anchors": chat_form._fallback_anchors(sheet, attack["eventFrame"], melee=slot == "melee")}
            return chat_form._generate_art_slot(slot, art, subject, atlas, reference, services["ask"], services["draw"],
                                                report, trace, fast_local_anchors=fast_anchors, reuse_nearby_effects=True, worker=key,
                                                cancel_event=cancel_event)
        attacks = {"basic_art": (card["basicAttack"], arts[0])}
        if card["ultimate"]["ultimateType"] == "instant":
            attacks["ultimate_art"] = (card["ultimate"]["instantAttack"], arts[1])
        def draw_and_save(report, key, attack, art):
            drawn = draw_art(report, key, attack, art)
            with lock:
                gen_workers.check_cancelled(cancel_event)
                state[key.replace("_art", "_drawn")] = {"sheet": drawn["sheet"], "anchors": drawn["anchors"]}
                save_checkpoint(folder, state)

        for attempt in range(2):
            tasks = {key: workers.task(key, "普攻图集" if key == "basic_art" else "大招图集",
                                       draw_and_save, key, attack, art)
                     for key, (attack, art) in attacks.items() if not state[key.replace("_art", "_drawn")]}
            try:
                gen_workers.run_parallel_wave(tasks, cancel_event=cancel_event, fail_fast=False)
                break
            except gen_scheduler.JobCancelledError:
                raise
            except Exception:
                gen_workers.check_cancelled(cancel_event)
                if attempt:
                    raise
                progress("正在从断点补绘缺失图集（1/1）…")
        progress("正在封装塔防卡牌…")
        with lock:
            gen_workers.check_cancelled(cancel_event)
            return publish_card(trace, atlas, state)
    except Exception as error:
        message = str(error) if isinstance(error, (ArtError, gen_scheduler.JobCancelledError)) else "塔防卡牌生成失败。"
        try:
            with lock:
                if trace.record.get("status") != "ready":
                    trace.finish("failed", message)
        except OSError:
            pass
        raise


def generate_td_card(description, *, room_rules, services, trace_dir, progress=None, settings=None, cancel_event=None, resume=False):
    """Return PNG bytes and publish trace.json and td-card.png in trace_dir.

    services supplies ask(system, user, label, reference), base(appearance, subject)
    and draw(prompt, reference, slot, label, **options), as in the chat pipeline.
    """
    return _generate(description, room_rules, services, Path(trace_dir), progress or (lambda _: None), False,
                     settings, cancel_event, resume)


def generate_td_card_demo(description, *, room_rules=None, trace_dir=None, services=None, cancel_event=None, resume=False):
    """Generate a deterministic offline PNG. 持续/强化 selects duration; otherwise instant."""
    if trace_dir is None:
        with TemporaryDirectory() as folder:
            return generate_td_card_demo(description, room_rules=room_rules, trace_dir=folder, services=services,
                                         cancel_event=cancel_event, resume=resume)
    return _generate(description, room_rules, services or {}, Path(trace_dir), lambda _: None, True,
                     cancel_event=cancel_event, resume=resume)
