"""Exact Python mirror of Unity's ArenaCompetitiveLimits, WorkshopBalanceTuning, and WorkshopBudget.

Used by the 3.2 direct-chat pipeline (chat_form.py) to:
1. Read the Host's exact room skill-point limit, competitive/free mode, and live balance tuning multipliers.
2. Compute exact itemized skill-point cost and competitive legality issues in <1 ms.
3. Provide exact budget feedback to the LLM on retry AND deterministically auto-fit designs
   within the Host's configured limit so Competitive Mode characters are 100% arena-ready.
"""
import copy
import math

DEFAULT_LIMIT = 200
FULL_HEALTH = 180.0
MIN_HEALTH = 80.0
MAX_HEALTH = 400.0
MIN_DODGE_COUNT = 1
BURST_WINDOW = 0.6
REFERENCE_MELEE_CYCLE = 0.72
WAVE_PEAK_WEIGHT = 0.25
WAVE_CORE_FRACTION = 0.25
WAVE_MIN_STRENGTH = 0.35
WAVE_AVERAGE_STRENGTH = WAVE_MIN_STRENGTH + (1.0 - WAVE_MIN_STRENGTH) * (
    1.0 + WAVE_CORE_FRACTION + WAVE_CORE_FRACTION * WAVE_CORE_FRACTION
) / 3.0
PROJECTILE_UPGRADE_WEIGHT = 0.25
MAX_SKILL_PACT_FRACTION = 0.55
MAX_TOTAL_PACT_REFUND = 75.0
ROOT_RECOVERY = 0.65
CRIPPLE_RECOVERY = 0.8
MOVEMENT_RECOVERY = 1.2
POISON_HEALING_REDUCTION = 0.30
DEFAULT_HEAL_AMOUNT = 36.0
LEGACY_HEAL_REF_HEALTH = 180.0
TRAP_LIFETIME = 18.0
DEFAULT_HOLD = 0.35
FULL_CHARGE_TIME = 1.2
DASH_LOCK = 0.12
MARK_TEAM_REF_HIT = 22.0
DEFAULT_DASH_DISTANCE = 1.2
ENTRY_COUNT = 57

# Stable wire indices matching WorkshopBalanceTuning.cs (0..56)
T_BASE_HEALTH = 0
T_BASE_MOVE = 1
T_BASE_DODGE = 2
T_SLOT_TAX = 3
T_PASSIVE_TAX = 4
T_SYNERGY = 5
T_PACT_REFUND_TOTAL = 6
T_MELEE_DAMAGE = 7
T_MELEE_REACH = 8
T_MELEE_CIRCLE = 9
T_MELEE_THRUST_DISCOUNT = 10
T_ACTION_DASH = 11
T_ACTION_MULTI = 12
T_ACTION_DELAYED = 13
T_ACTION_PARRY = 14
T_ACTION_CHARGE = 15
T_RANGED_DAMAGE = 16
T_PROJECTILE_SPEED = 17
T_PROJECTILE_RADIUS = 18
T_PROJECTILE_BURST = 19
T_PROJECTILE_TRACKING = 20
T_FLIGHT_PIERCE = 21
T_FLIGHT_RICOCHET = 22
T_FLIGHT_SPLIT = 23
T_FLIGHT_RETURN = 24
T_FIELD_ACTION = 25
T_UTILITY_ACTION = 26
T_FX_POISON = 27
T_FX_BURN = 28
T_FX_BLAST = 29
T_FX_MARK = 30
T_FX_BOMB = 31
T_FX_SLOW = 32
T_FX_PULL = 33
T_FX_ROOT = 34
T_FX_CRIPPLE = 35
T_FX_SELF_BLINK = 36
T_FX_TARGET_BLINK = 37
T_FX_SWAP = 38
T_FX_RECALL = 39
T_FX_GROUND = 40
T_FX_PULSE = 41
T_FX_MOVING = 42
T_FX_WAVE = 43
T_FX_TRAP = 44
T_FX_SELF_SHIELD = 45
T_FX_ALLY_SHIELD = 46
T_FX_CLEANSE = 47
T_FX_HEAL = 48
T_FX_HASTE = 49
T_FX_POWER = 50
T_FX_QUICK = 51
T_FX_DRAIN = 52
T_PACT_BLOOD = 53
T_PACT_WHIFF = 54
T_PACT_VULNERABLE = 55
T_PACT_FRIENDLY_FIRE = 56

TRIGGER_KINDS = (
    "hit", "impact", "release", "ally", "catch",
    "everyN", "lowTargetHp", "onKill", "onDodge", "onShieldBreak", "lowSelfHp", "onHurtN",
)
MELEE_ACTIONS = ("normal", "dash", "multi", "delayed", "parry", "charge")
SHAPES = ("sector", "circle", "thrust")
FLIGHTS = ("straight", "pierce", "ricochet", "split", "return")
TRACKING_TARGETS = ("enemy", "ally", "self")
BINDING_NAMES = ("左键短按", "左键长按", "右键短按", "右键长按")
FIELD_KINDS = {"ground", "pulse", "wave", "trap", "moving", "pull", "blast"}
PACT_KINDS = {"bloodpact", "whiffbacklash", "vulnerable", "friendlyfire"}
PASSIVE_TRIGGERS = {"onDodge", "onShieldBreak", "lowSelfHp", "onHurtN"}


def attack_rate_bonus(time_reduction):
    return time_reduction / (1.0 - time_reduction)


def parse_tuning_wire(wire):
    mults = [1.0] * ENTRY_COUNT
    if not isinstance(wire, str) or not wire.strip():
        return mults
    for part in wire.split(";"):
        if "=" not in part:
            continue
        k, v = part.split("=", 1)
        try:
            idx = int(k.strip())
            val = float(v.strip())
        except ValueError:
            continue
        if 0 <= idx < ENTRY_COUNT and math.isfinite(val):
            mults[idx] = round(max(0.0, min(4.0, val)) * 100.0) / 100.0
    return mults


class CompetitiveLimits:
    """Exact mirror of Assets/Scripts/AI/ArenaCompetitiveLimits.cs."""

    def __init__(self, points=DEFAULT_LIMIT):
        self.points = max(0, int(points))
        self.scale = max(0.25, self.points / float(DEFAULT_LIMIT))
        self.spatial_scale = math.sqrt(self.scale)
        self.health = 400.0 * self.scale
        self.move = 1.0 + 0.25 * self.spatial_scale
        self.dodges = max(1, min(6, int(min(6.0, math.floor(5.0 * self.spatial_scale)))))
        self.min_dodge_cooldown = max(0.4, 1.2 / self.spatial_scale)
        self.max_dodge_cooldown = min(20.0, 8.0 * self.spatial_scale)
        self.passives = max(1, int(min(40.0, math.floor(2.0 * self.spatial_scale))))
        self.pacts = max(1, int(min(40.0, math.floor(2.0 * self.spatial_scale))))
        self.direct_damage = 180.0 * self.scale
        self.burst_damage = 216.0 * self.scale
        self.blast_damage = 120.0 * self.scale
        self.blast_radius = 3.0 * self.spatial_scale
        self.trap_damage = 60.0 * self.scale
        self.trap_radius = 2.4 * self.spatial_scale
        self.aimed_range = 12.0 * self.spatial_scale
        self.heal = 63.0 * self.scale
        self.support_radius = min(30.0, 6.0 * self.spatial_scale)
        self.haste = min(1.0, 0.45 * self.spatial_scale)
        self.power = min(1.0, 0.35 * self.spatial_scale)
        self.attack_time_reduction = min(0.9, 0.35 * self.spatial_scale)
        self.root_seconds = self.spatial_scale
        self.cripple_seconds = min(30.0, 2.0 * self.spatial_scale)
        self.shield_seconds = 30.0 * self.spatial_scale
        self.drain_ratio = min(1.0, 0.5 * self.spatial_scale)
        self.mark_ratio = min(1.0, 0.5 * self.spatial_scale)
        self.recall_ratio = min(1.0, 0.35 * self.spatial_scale)
        self.drain_heal = 30.0 * self.scale
        self.recall_heal = 45.0 * self.scale


def _clamp(v, lo, hi):
    return max(lo, min(hi, v))


def _curve(ratio):
    above = max(0.0, ratio - 1.0)
    return ratio + 0.5 * above * above


def _adjust(ratio):
    return _curve(ratio) - 1.0


def _soft_curve(ratio):
    above = max(0.0, ratio - 1.0)
    return ratio + 0.25 * above * above


def _soft_adjust(ratio):
    return _soft_curve(ratio) - 1.0


def _soft_cap(value, cap):
    if value <= 0 or cap <= 0:
        return 0.0
    knee = cap * 0.6
    return value if value <= knee else knee + (cap - knee) * (1.0 - math.exp(-(value - knee) / (cap - knee)))


def _floor_rate(raw, floor=0.35):
    return raw if raw >= floor else floor * (0.5 + 0.5 * raw / floor)


def _damage_cost(damage):
    return (
        0.92 * min(damage, 16.0)
        + 1.58 * _clamp(damage - 16.0, 0.0, 14.0)
        + 2.05 * _clamp(damage - 30.0, 0.0, 15.0)
        + 2.6 * max(0.0, damage - 45.0)
    )


def _health_cost(health):
    extra = health - FULL_HEALTH
    if extra <= 0:
        return 32.0 * max(-1.0, extra / (FULL_HEALTH - MIN_HEALTH))
    frac = extra / (MAX_HEALTH - FULL_HEALTH)
    return 74.0 * frac + 44.0 * frac * frac


def _dodge_cost(count, cooldown):
    if count >= 3:
        count_cost = 9.0 * (count - 3) + 2.5 * (count - 3) * (count - 3)
    else:
        count_cost = -8.5 * (3 - count) + 0.5 * (3 - count) * (3 - count)
    if count <= 0:
        return count_cost
    cd_factor = 0.65 + 0.35 * (count / 3.0)
    cd = max(0.4, cooldown)
    if cd <= 3.0:
        cd_cost = 22.0 * _adjust(3.0 / cd)
    else:
        cd_cost = -14.0 * (1.0 - math.pow(3.0 / cd, 0.75))
    return count_cost + cd_factor * cd_cost


def _slot_tax(count):
    return 0.0 if count <= 2 else 18.0 if count == 3 else 80.0


def _passive_tax(count):
    return 0.0 if count <= 0 else 4.0 if count == 1 else 20.0 if count == 2 else 20.0 + 36.0 * (count - 2)


def _resolve_mechanic(eff_node, trig_node):
    etype = eff_node["type"]
    p = eff_node["parameters"]
    kind_map = {
        1: "poison", 2: "burn", 3: "slow", 4: "blast", 5: "blink", 6: "blink", 7: "swap",
        8: "shield", 9: "shield", 10: "cleanse", 11: "ground", 12: "pulse", 13: "moving",
        14: "wave", 15: "trap", 16: "pull", 17: "heal", 18: "haste", 19: "power",
        20: "quick", 21: "root", 22: "mark", 23: "cripple", 24: "bomb", 25: "drain",
        26: "recall", 27: "bloodpact", 28: "whiffbacklash", 29: "vulnerable", 30: "friendlyfire",
        31: "taunt", 32: "silence", 33: "chill", 34: "freeze", 35: "tether", 36: "purge",
        37: "reflect", 38: "blind", 39: "fear", 40: "stealth", 41: "conductive", 42: "oiled",
        43: "thorns", 44: "soul_link", 45: "stasis", 46: "magnetize", 47: "contagion",
    }
    kind = kind_map.get(etype, "none")
    ttype = trig_node["type"]
    tparam = trig_node["parameters"]
    t_kind = "hit" if etype == 9 else (TRIGGER_KINDS[ttype] if 0 <= ttype < len(TRIGGER_KINDS) else "hit")
    trig_count = (tparam.get("triggerCount", 3) if tparam.get("triggerCount", 0) >= 2 else 3) if ttype in (5, 11) else 0
    if ttype in (6, 10):
        raw_tp = tparam.get("triggerParam", 0.0)
        trig_hp = (raw_tp if raw_tp != 0.0 else (35.0 if ttype == 6 else 40.0)) / 100.0
    else:
        trig_hp = 0.0
    trig_cd = (tparam.get("triggerCooldown", 0.0) or 12.0) if ttype == 10 else 0.0

    is_self_cast_trigger = t_kind in ("release", "catch", "onKill", "onDodge", "onShieldBreak", "lowSelfHp", "onHurtN")
    if etype in (5, 8, 26, 27, 28, 29, 30, 37, 40, 43):
        target = "self"
    elif etype in (6, 7):
        target = "hit"
    elif etype == 9:
        target = "ally"
    elif etype in (24, 44, 45):
        target = "ally" if t_kind == "ally" else ("self" if is_self_cast_trigger else None)
    elif etype == 46:
        target = "self" if is_self_cast_trigger else None
    else:
        target = None

    def support_pct(t):
        v = p.get("supportPercent", 0.0)
        if v != 0.0:
            return v
        return 30.0 if t == 18 else 25.0 if t == 19 else 20.0

    support_sec = p.get("supportSeconds", 0.0) or 6.0
    heal_amt = p.get("healAmount", 0.0) or (
        (p.get("supportPercent", 0.0) / 100.0 * LEGACY_HEAL_REF_HEALTH)
        if p.get("supportPercent", 0.0) != 0.0 else DEFAULT_HEAL_AMOUNT
    )
    heal_rad = p.get("healRadius", 0.0) or 4.0
    buff_rad = p.get("buffRadius", 0.0) or 4.0
    drain_pct = p.get("drainPercent", 0.0) or 30.0
    pact_pct = p.get("pactPercent", 0.0) or (10.0 if etype == 27 else 35.0)

    duration = 0.0 if etype in (4, 5, 6, 7, 10, 17, 25, 27, 30, 36) else (
        support_sec if etype in (18, 19, 20) else float(p.get("effectSeconds", 2.0))
    )
    interval = float(p.get("interval", 1.0)) if etype in (1, 2, 12, 13, 16) else 0.0
    radius = heal_rad if etype == 17 else (
        buff_rad if etype in (18, 19, 20) else (
            float(p.get("radius", 3.6)) / 3.0 if etype == 14 else (
                (float(p.get("radius", 0.0)) or 3.2) if etype == 35 else (
                    (float(p.get("radius", 0.0)) or 3.5) if etype == 46 else (
                        (float(p.get("radius", 0.0)) or 2.5) if etype == 47 else float(p.get("radius", 1.0))
                    )
                )
            )
        )
    )
    damage = float(p.get("tickDamage", 0.0)) if etype in (1, 2, 4, 12, 13, 14, 15, 22, 24) else 0.0
    if etype in (3, 11):
        strength = float(p.get("slow", 25.0)) / 100.0
    elif etype in (5, 6, 16):
        strength = float(p.get("moveDistance", 0.0))
    elif etype in (8, 9):
        strength = float(p.get("tickDamage", 0.0))
    elif etype in (18, 19):
        strength = support_pct(etype) / 100.0
    elif etype == 20:
        strength = attack_rate_bonus(support_pct(etype) / 100.0)
    elif etype == 22:
        strength = float(p.get("markPercent", 0.0)) / 100.0
    elif etype == 25:
        strength = drain_pct / 100.0
    elif etype == 26:
        strength = float(p.get("recallHealPercent", 0.0)) / 100.0
    elif etype in (27, 29):
        strength = pact_pct / 100.0
    elif etype == 33:
        strength = (float(p.get("slow", 0.0)) or 30.0) / 100.0
    elif etype == 40:
        strength = _clamp(float(p.get("supportPercent", 0.0)), 0.0, 50.0) / 100.0
    elif etype == 43:
        strength = (float(p.get("supportPercent", 0.0)) or 35.0) / 100.0
    elif etype == 44:
        strength = (float(p.get("supportPercent", 0.0)) or 50.0) / 100.0
    else:
        strength = 0.0

    return {
        "kind": kind,
        "trigger": t_kind,
        "target": target,
        "triggerCount": trig_count,
        "triggerParam": trig_hp,
        "triggerCooldown": trig_cd,
        "duration": duration,
        "interval": interval,
        "radius": radius,
        "damage": damage,
        "healAmount": heal_amt if etype == 17 else 0.0,
        "strength": strength,
        "is_ally_shield": kind == "shield" and target == "ally",
        "is_field": kind in FIELD_KINDS,
        "is_pact": kind in PACT_KINDS,
        "hits_ally": (kind == "shield" and target == "ally") or t_kind == "ally",
    }


def _resolve_design(design):
    nodes = design.get("nodes") or []
    by_id = {n["id"]: n for n in nodes}
    skills = [None, None, None, None]
    passives = []

    def hold_for(btn):
        for n in nodes:
            if n["kind"] == 1 and n["parent"] == 0 and n["type"] == btn:
                return float(n["parameters"].get("holdSeconds", DEFAULT_HOLD))
        return DEFAULT_HOLD

    for atk in nodes:
        if atk["kind"] != 3:
            continue
        gest = by_id.get(atk["parent"])
        btn = by_id.get(gest["parent"]) if gest else None
        if not btn or btn["parent"] != 0:
            continue
        slot = btn["type"] * 2 + gest["type"]
        atype = atk["type"]
        ranged = atype in (3, 4)
        projectile = atype == 3
        p = atk["parameters"]
        action = MELEE_ACTIONS[p.get("meleeAction", 0)] if atype == 1 else "normal"
        tracking = bool(projectile and p.get("tracking", False))
        t_target_idx = int(p.get("trackingTarget", 0))
        flight = None if not ranged else (
            "straight" if not projectile else (
                ("return" if t_target_idx == 2 else "homing") if tracking else FLIGHTS[p.get("flight", 0)]
            )
        )
        effects = []
        for tn in nodes:
            if tn["kind"] != 5 or tn["parent"] != atk["id"]:
                continue
            for en in nodes:
                if en["kind"] == 4 and en["parent"] == tn["id"]:
                    effects.append(_resolve_mechanic(en, tn))
        rounds = int(p.get("rounds", 0))
        burst_count = rounds if (projectile and rounds >= 2) else 0
        burst_interval = float(p.get("roundInterval", 0.0)) if p.get("roundInterval", 0.0) > 0 else 0.12
        active = float(p.get("activeSeconds", 0.0))
        if active <= 0:
            active = 0.32 if action == "multi" else 0.10
        strikes = max(2, min(12, rounds)) if action == "multi" else 1
        t_target = TRACKING_TARGETS[t_target_idx] if tracking else None
        tracks_self = tracking and t_target == "self"
        tracks_targets = (not tracks_self) and (tracking or flight == "homing")
        tracks_allies = t_target == "ally" or ((not t_target) and any(e["is_ally_shield"] for e in effects))
        raw_tts = float(p.get("trackingTurnSpeed", 0.0))
        tts = (720.0 if tracks_allies else 120.0) if raw_tts == 0.0 else raw_tts
        dash_dist = float(p.get("dashDistance", 0.0)) if action == "dash" else 0.0
        if action == "dash" and dash_dist == 0.0:
            dash_dist = DEFAULT_DASH_DISTANCE

        burst_span = (burst_count - 1) * burst_interval if burst_count >= 2 else 0.0
        duration = float(p.get("windup", 0.11)) + active + float(p.get("recovery", 0.17)) + burst_span
        cycle = max(float(p.get("cooldown", 0.65)), duration)
        slot_lock = cycle + (DASH_LOCK if action == "dash" else 0.0)

        skills[slot] = {
            "slot": slot,
            "name": (p.get("skillName") or BINDING_NAMES[slot]).strip(),
            "action": action,
            "flight": flight,
            "shape": SHAPES[p.get("shape", 0)],
            "windup": float(p.get("windup", 0.11)),
            "active": active,
            "recovery": float(p.get("recovery", 0.17)),
            "cooldown": float(p.get("cooldown", 0.65)),
            "damage": 0.0 if atype in (4, 5) else float(p.get("damage", 0.0)),
            "distance": float(p.get("range", 15.0)),
            "reach": float(p.get("range", 1.7)),
            "speed": float(p.get("speed", 12.0)),
            "radius": float(p.get("radius", 0.2)),
            "angle": float(p.get("angle", 94.0)),
            "knockback": float(p.get("knockback", 0.0)),
            "effects": effects,
            "tracks_self": tracks_self,
            "tracks_targets": tracks_targets,
            "tracks_allies": tracks_allies,
            "tracking_turn_speed": tts,
            "aimed_impact": bool(projectile and not tracking and p.get("aimedImpact", False) and flight in ("straight", "pierce")),
            "field_only": atype == 4,
            "field_at_aim": atype == 4 and bool(p.get("fieldAtAim", False)),
            "utility": atype == 5,
            "strikes": strikes,
            "dash_distance": dash_dist,
            "burst_count": burst_count,
            "burst_interval": burst_interval,
            "slot_lock": slot_lock,
            "min_hold": 0.0 if (slot & 1) == 0 else hold_for(slot // 2),
        }

    for tn in nodes:
        if tn["kind"] != 5 or tn["parent"] != 0:
            continue
        for en in nodes:
            if en["kind"] == 4 and en["parent"] == tn["id"]:
                passives.append(_resolve_mechanic(en, tn))

    return skills, passives


def _effect_mult(eff, mults):
    k = eff["kind"]
    table = {
        "poison": T_FX_POISON, "burn": T_FX_BURN, "slow": T_FX_SLOW, "blast": T_FX_BLAST,
        "swap": T_FX_SWAP, "cleanse": T_FX_CLEANSE, "ground": T_FX_GROUND, "pulse": T_FX_PULSE,
        "moving": T_FX_MOVING, "wave": T_FX_WAVE, "trap": T_FX_TRAP, "pull": T_FX_PULL,
        "heal": T_FX_HEAL, "haste": T_FX_HASTE, "power": T_FX_POWER, "quick": T_FX_QUICK,
        "root": T_FX_ROOT, "mark": T_FX_MARK, "cripple": T_FX_CRIPPLE, "bomb": T_FX_BOMB,
        "drain": T_FX_DRAIN, "recall": T_FX_RECALL,
    }
    if k == "blink":
        return mults[T_FX_SELF_BLINK if eff["target"] == "self" else T_FX_TARGET_BLINK]
    if k == "shield":
        return mults[T_FX_ALLY_SHIELD if eff["is_ally_shield"] else T_FX_SELF_SHIELD]
    return mults[table[k]] if k in table else 1.0


def _pact_mult(kind, mults):
    return mults[{
        "bloodpact": T_PACT_BLOOD,
        "whiffbacklash": T_PACT_WHIFF,
        "vulnerable": T_PACT_VULNERABLE,
        "friendlyfire": T_PACT_FRIENDLY_FIRE,
    }[kind]]


def _evaluate_version(design, skills, passives, limits, mults, enhanced_flight):
    dodge_count = int(design.get("dodgeCount", 3)) if design.get("dodgeConfigured", True) else (
        int(design.get("dodgeCount", 3)) or 3
    )
    dodge_count = max(0, min(6, dodge_count))
    dodge_cd = float(design.get("dodgeCooldown", 3.0)) or 3.0
    health = float(design.get("health", FULL_HEALTH))
    move = float(design.get("move", 1.0))

    active_skills = sum(1 for s in skills if s is not None)
    base_stats = (
        40.0
        + _health_cost(health) * mults[T_BASE_HEALTH]
        + 92.0 * _adjust(max(0.82, move)) * mults[T_BASE_MOVE]
        + _dodge_cost(dodge_count, dodge_cd) * mults[T_BASE_DODGE]
    )
    slot_tax = _slot_tax(active_skills) * mults[T_SLOT_TAX]
    spent = base_stats + slot_tax

    issue = None
    if health < MIN_HEALTH or health > limits.health:
        issue = f"竞技生命需要在 {MIN_HEALTH:g}–{limits.health:g} HP 之间"
    elif move < 0.82 or move > limits.move:
        issue = f"竞技移速需要在 0.82–{limits.move:.2f} 倍之间"
    elif dodge_count < MIN_DODGE_COUNT or dodge_count > limits.dodges:
        issue = f"竞技闪避次数需要在 {MIN_DODGE_COUNT}–{limits.dodges} 次之间"
    elif dodge_cd < limits.min_dodge_cooldown - 0.0001 or dodge_cd > limits.max_dodge_cooldown + 0.0001:
        issue = f"竞技闪避冷却需要在 {limits.min_dodge_cooldown:.2f}–{limits.max_dodge_cooldown:.2f} 秒之间"

    def on_dodge_eff_cycle():
        return 30.0 if dodge_count <= 0 else max(0.65, dodge_cd / math.pow(max(1, dodge_count) / 2.0, 0.30))

    def on_dodge_surcharge():
        if dodge_count <= 0:
            return 0.0
        ec = on_dodge_eff_cycle()
        return 18.0 + 16.0 * max(0.0, _adjust(3.5 / ec)) + 4.0 * max(0, dodge_count - 1)

    def passive_cycle(eff, shortest_shield):
        t = eff["trigger"]
        if t == "onDodge":
            return on_dodge_eff_cycle()
        if t == "onShieldBreak":
            return max(1.8, min(4.2, shortest_shield * 1.15)) if math.isfinite(shortest_shield) else 4.2
        if t == "lowSelfHp":
            return max(2.5, eff["triggerCooldown"]) / (0.50 + 1.15 * _clamp(eff["triggerParam"], 0.15, 0.65))
        if t == "onHurtN":
            return max(1.4, 1.05 * max(2, eff["triggerCount"]))
        return 6.0

    def single_hit_damage(sk):
        if sk is None or sk["damage"] <= 0:
            return 0.0
        strike = sk["damage"] / sk["strikes"] if sk["strikes"] > 1 else sk["damage"]
        return strike * (1.25 if sk["action"] == "parry" else 1.0)

    def direct_dmg(sk):
        rounds = sk["burst_count"] if sk["burst_count"] >= 2 else 1
        mult = 1.6 if sk["flight"] == "return" else (1.25 if sk["action"] == "parry" else 1.0)
        return sk["damage"] * rounds * mult

    def priced_direct(sk):
        d = direct_dmg(sk)
        if not enhanced_flight:
            return d
        if sk["flight"] == "return":
            return d * 4.0
        if sk["flight"] == "ricochet":
            return d * (1.0 + 0.72 + 0.72 * 0.72)
        return d

    def tick_count(eff):
        return math.floor(eff["duration"] / max(0.001, eff["interval"]) + 0.00001)

    def cond_discount(eff):
        return (1.0 / max(2, eff["triggerCount"])) if eff["trigger"] == "everyN" else 1.0

    def procs(sk, eff):
        if eff["trigger"] in ("release", "onKill") or eff["trigger"] in PASSIVE_TRIGGERS or eff["kind"] == "swap":
            return 1.0
        if sk["flight"] is None:
            return float(max(1, sk["strikes"]))
        hit_like = eff["trigger"] in ("hit", "everyN", "lowTargetHp")
        rounds = sk["burst_count"] if sk["burst_count"] >= 2 else 1
        if eff["is_field"] and hit_like:
            contacts = {"pierce": 4, "split": 4, "ricochet": 3, "return": 8}.get(sk["flight"], 1)
        elif sk["flight"] == "return" and hit_like:
            contacts = 2
        else:
            contacts = 1
        return float(rounds * contacts)

    def mark_rel(sk, eff, cycle):
        gap = (sk["active"] / sk["strikes"]) if sk["strikes"] > 1 else (
            sk["burst_interval"] if sk["burst_count"] >= 2 else cycle
        )
        return _clamp(eff["duration"] / max(0.01, gap), 0.20, 1.0)

    has_sustain = False
    shortest_shield = math.inf
    mark_ref = MARK_TEAM_REF_HIT
    for sk in skills:
        if sk is None:
            continue
        mark_ref = max(mark_ref, single_hit_damage(sk))
        sk_cycle = sk["slot_lock"] + sk["min_hold"]
        for eff in sk["effects"]:
            if eff["kind"] in ("drain", "heal"):
                has_sustain = True
            if eff["kind"] == "shield" and not eff["is_ally_shield"]:
                shortest_shield = min(shortest_shield, sk_cycle)
    for pas in passives:
        if pas["kind"] in ("drain", "heal"):
            has_sustain = True
        if pas["kind"] == "shield" and not pas["is_ally_shield"] and pas["trigger"] != "onShieldBreak":
            shortest_shield = min(shortest_shield, passive_cycle(pas, math.inf))

    power = quick = priced_power = priced_quick = expected_mark_flat = expected_mark_ratio = 0.0

    def buff_strength(eff, e_cycle):
        nonlocal power, quick, priced_power, priced_quick
        uptime = _clamp(eff["duration"] / max(0.01, e_cycle), 0.0, 1.0)
        if eff["trigger"] == "everyN":
            uptime /= max(2, eff["triggerCount"])
        if eff["kind"] == "power":
            power = max(power, eff["strength"])
            priced_power = max(priced_power, eff["strength"] * uptime)
        elif eff["kind"] == "quick":
            quick = max(quick, eff["strength"])
            priced_quick = max(priced_quick, eff["strength"] * uptime)

    for sk in skills:
        if sk is None:
            continue
        sc = sk["slot_lock"] + sk["min_hold"]
        for eff in sk["effects"]:
            buff_strength(eff, sc)
            if eff["kind"] == "mark":
                avail = cond_discount(eff)
                if eff["trigger"] == "lowTargetHp":
                    avail *= 0.25 + 0.95 * _clamp(eff["triggerParam"], 0.1, 0.65)
                w = avail * mark_rel(sk, eff, sc)
                expected_mark_flat = max(expected_mark_flat, eff["damage"] * w)
                expected_mark_ratio = max(expected_mark_ratio, eff["strength"] * w)
    for pas in passives:
        buff_strength(pas, passive_cycle(pas, shortest_shield))

    def proj_effect_targets(sk, eff):
        if eff["trigger"] not in ("hit", "everyN", "lowTargetHp") or eff["is_field"] or eff["kind"] in ("swap", "drain") or eff["hits_ally"]:
            return 1.0
        return 4.0 if sk["flight"] == "return" else (3.0 if sk["flight"] == "ricochet" else 1.0)

    def drain_heal_per_cast(sk, ratio):
        strikes = max(1, sk["strikes"])
        rounds = sk["burst_count"] if sk["burst_count"] >= 2 else 1

        def hit_heal(hit):
            return min(max(0.0, limits.drain_heal), (hit * (1.0 + expected_mark_ratio) + expected_mark_flat) * (1.0 + priced_power) * ratio)

        if sk["flight"] == "return":
            return (4.0 if enhanced_flight else 1.0) * rounds * (hit_heal(sk["damage"]) + hit_heal(sk["damage"] * 0.6))
        if enhanced_flight and sk["flight"] == "ricochet":
            return rounds * (hit_heal(sk["damage"]) + hit_heal(sk["damage"] * 0.72) + hit_heal(sk["damage"] * 0.72 * 0.72))
        return strikes * rounds * hit_heal(sk["damage"] * (1.25 if sk["action"] == "parry" else 1.0) / strikes)

    def effect_cost(sk, eff, cycle, is_passive=False):
        nonlocal issue
        dur, strength, damage = eff["duration"], eff["strength"], eff["damage"]
        k = eff["kind"]
        if k == "shield" and dur > limits.shield_seconds:
            issue = issue or f"竞技护盾持续时间最多 {limits.shield_seconds:g} 秒。"
            if dur >= 1e30:
                dur = 30.0
        pr = 1.0 if is_passive else procs(sk, eff)
        ec = cycle
        low_freq = 1.0
        if not is_passive:
            if eff["trigger"] == "lowTargetHp":
                low_freq = 0.25 + 0.95 * _clamp(eff["triggerParam"], 0.1, 0.65)
                ec = cycle / low_freq
            elif eff["trigger"] == "onKill":
                ec = max(cycle * 3.0, 5.5)
                pr = 1.0
        if k in ("poison", "burn"):
            is_p = k == "poison"
            layers = min(3.0 if is_p else 1.0, dur * pr / max(0.01, ec))
            ti = max(0.001, eff["interval"])
            sustained = damage / ti * layers * REFERENCE_MELEE_CYCLE
            tail = damage * tick_count(eff)
            anti = (4.0 * (POISON_HEALING_REDUCTION / 0.30) * min(1.0, dur * pr / max(0.01, ec))) if is_p else 0.0
            dot_cost = 3.5 + (0.88 if is_p else 0.84) * _damage_cost(sustained) + (0.22 if is_p else 0.18) * _damage_cost(tail) + anti
            cov = 1.0 if (is_passive or not enhanced_flight) else proj_effect_targets(sk, eff)
            return (dot_cost * min(1.0, low_freq) if (eff["trigger"] == "lowTargetHp" and not is_passive) else dot_cost) * cov * _effect_mult(eff, mults)
        if k == "mark":
            if strength > limits.mark_ratio + 0.00001:
                issue = issue or f"竞技标记攻击增伤最多 {limits.mark_ratio * 100:g}%"
            eb = damage + mark_ref * strength
            rel = mark_rel(sk, eff, ec)
            epr = 1.0 + 0.90 * (pr - 1.0)
            ls = min(1.0, low_freq) if (eff["trigger"] == "lowTargetHp" and not is_passive) else 1.0
            pm = eb * rel * min(epr, 2.5) * ls
            sm = eb * rel * epr * REFERENCE_MELEE_CYCLE / max(0.01, ec)
            bp = max(direct_dmg(sk), mark_ref * 0.75)
            bs = max(direct_dmg(sk) * REFERENCE_MELEE_CYCLE / max(0.01, ec), 10.0)
            mp = _damage_cost(bp + pm) - _damage_cost(bp)
            ms = _damage_cost(bs + sm) - _damage_cost(bs)
            ml = 1.0 + 0.12 * (1.0 - math.exp(-max(0.0, dur / 2.5 - 1.0)))
            mc = 3.5 + (0.34 * mp + 0.60 * ms) * ml
            cov = 1.0 if (is_passive or not enhanced_flight) else proj_effect_targets(sk, eff)
            return mc * cov * _effect_mult(eff, mults)

        def rate(ref):
            return _floor_rate(ref / ec)

        def move_rate(ref):
            return _floor_rate(ref / max(ec, MOVEMENT_RECOVERY))

        def area(rad):
            outer = eff["radius"] * 3.0 if k == "wave" else eff["radius"]
            r = outer / rad
            return r * r

        def sup_area():
            return 0.65 + 0.35 * area(4.0)

        def ticks_f(cnt, tm, itv):
            return 0.70 * tick_count(eff) / cnt + 0.15 * dur / tm + 0.15 * itv / max(0.001, eff["interval"])

        def coverage():
            return 0.85 * min(1.0, dur / ec) / 0.75 + 0.15 * dur / 6.0

        def eff_pulls():
            return (0.70 * min(tick_count(eff), 1.0 + dur / MOVEMENT_RECOVERY) + 0.30 * (dur / 1.6)) / 1.5

        soft = k in ("blink", "swap", "cleanse", "pull", "cripple", "recall")
        w, pw = 0.0, 0.0
        if k == "slow":
            w, pw = 5.5, strength / 0.20 * dur / 1.25 * rate(0.9) * (1.0 + 0.25 * (pr - 1.0))
        elif k == "blast":
            w, pw = 11.0, damage / 10.0 * (0.75 + 0.25 * area(1.4)) * rate(2.0) * pr
        elif k == "blink":
            if eff["target"] == "self":
                w, pw = 7.5, strength / 2.0 * _floor_rate(1.8 / ec, 0.4) * (1.0 + 0.25 * (pr - 1.0))
            else:
                w, pw = 7.0, strength / 1.75 * move_rate(2.0)
        elif k == "swap":
            w, pw = 9.0, move_rate(2.2)
        elif k == "shield":
            w, pw = (9.2, strength / 20.0 * rate(2.6) * pr) if eff["is_ally_shield"] else (9.2, strength / 18.0 * rate(4.0) * pr)
        elif k == "cleanse":
            w, pw = 6.0, rate(3.5)
        elif k == "ground":
            w, pw = 9.2, strength / 0.25 * dur / 3.0 * area(2.0) * rate(3.2) * pr
        elif k == "pulse":
            w, pw = 9.2, damage / 4.0 * ticks_f(4.0, 2.0, 0.5) * area(1.7) * rate(3.2) * pr
        elif k == "moving":
            w, pw = 9.2, damage / 3.0 * ticks_f(4.0, 2.0, 0.5) * area(1.45) * rate(3.2) * pr * math.sqrt(dur / 2.0)
        elif k == "wave":
            w, pw = (
                8.8,
                damage / 16.0 * (0.45 + 0.55 * area(3.6))
                * (WAVE_PEAK_WEIGHT + (1.0 - WAVE_PEAK_WEIGHT) * WAVE_AVERAGE_STRENGTH)
                * math.pow(0.6 / max(0.01, dur), 0.35) * rate(3.2) * pr,
            )
        elif k == "trap":
            w, pw = 9.5, damage / 20.0 * (0.45 + 0.55 * area(1.4)) * _floor_rate(3.2 / ec, 0.4) * (0.55 + 0.45 * dur / TRAP_LIFETIME) * (1.0 + 0.25 * (pr - 1.0))
        elif k == "pull":
            w, pw = 8.0, strength / 0.5 * eff_pulls() * area(2.1) * move_rate(2.6) * min(1.0 + 0.25 * (pr - 1.0), max(1.0, ec / max(0.01, dur)))
        elif k == "heal":
            w, pw = 16.5, eff["healAmount"] / DEFAULT_HEAL_AMOUNT * sup_area() * rate(8.0)
        elif k == "haste":
            w, pw = 11.0, strength / 0.30 * coverage() * sup_area()
        elif k == "power":
            w, pw = 13.0, strength / 0.25 * coverage() * sup_area()
        elif k == "quick":
            w, pw = 14.8, strength / 0.25 * coverage() * sup_area()
        elif k == "root":
            w, pw = 13.0, dur / 0.55 * rate(1.5) * pr
        elif k == "cripple":
            w, pw = 9.5, dur / 1.1 * rate(2.0) * pr
        elif k == "bomb":
            self_b = eff["target"] == "self"
            ally_b = eff["target"] == "ally" or eff["trigger"] == "ally"
            cadence = max(ec, dur) if self_b else max(ec, dur * 0.65)
            fuse = math.pow(1.8 / max(0.3, dur), 0.55 if dur < 1.8 else 0.25)
            cf = 1.0 if self_b else (0.92 if ally_b else 1.0)
            ps = 1.0 if self_b else (1.0 + 0.20 * (pr - 1.0))
            w, pw = 8.5, damage / 20.0 * (0.72 + 0.28 * area(1.9)) * _floor_rate(2.0 / cadence) * fuse * cf * ps
        elif k == "drain":
            w, pw = 8.5, drain_heal_per_cast(sk, strength) / 6.0 * rate(1.1)
        elif k == "recall":
            w, pw = 9.0, (1.0 + 2.2 * strength) * (0.75 + 0.25 * dur / 2.2) * _floor_rate(3.6 / ec)
        elif k == "taunt":
            w, pw = 8.5, dur / 2.0 * rate(2.8) * (1.0 + 0.25 * (pr - 1.0))
        elif k == "silence":
            w, pw = 11.0, dur / 1.2 * rate(2.4) * pr
        elif k == "chill":
            w, pw = 7.2, (strength if strength > 0 else 0.30) / 0.30 * dur / 2.2 * rate(1.4) * (1.0 + 0.25 * (pr - 1.0))
        elif k == "freeze":
            w, pw = 15.5, dur / 0.85 * rate(2.2) * pr
        elif k == "tether":
            w, pw = 13.5, dur / 2.5 * (3.5 / max(1.5, eff["radius"] if eff["radius"] > 0 else 3.2)) * rate(2.6) * pr
        elif k == "purge":
            w, pw = 8.4, rate(3.2) * (1.0 + 0.20 * (pr - 1.0))
        elif k == "reflect":
            w, pw = 12.5, dur / 1.0 * rate(4.0)
        elif k == "blind":
            w, pw = 8.0, dur / 1.8 * rate(2.2) * (1.0 + 0.25 * (pr - 1.0))
        elif k == "fear":
            w, pw = 12.0, dur / 1.0 * rate(2.4) * pr
        elif k == "stealth":
            w, pw = 11.5, (1.0 + 1.4 * strength) * dur / 2.2 * rate(4.2)
        elif k == "conductive":
            w, pw = 5.5, dur / 3.0 * rate(1.8) * (1.0 + 0.20 * (pr - 1.0))
        elif k == "oiled":
            w, pw = 6.0, dur / 3.0 * rate(1.8) * (1.0 + 0.20 * (pr - 1.0))
        elif k == "thorns":
            w, pw = 10.5, (strength if strength > 0 else 0.35) / 0.35 * dur / 2.8 * rate(4.0)
        elif k == "soul_link":
            w, pw = 9.5, (strength if strength > 0 else 0.50) / 0.50 * dur / 3.5 * rate(4.5)
        elif k == "stasis":
            w, pw = 12.0, dur / 1.8 * rate(4.8)
        elif k == "magnetize":
            w, pw = 8.8, dur / 2.5 * area(3.0) * rate(3.2)
        elif k == "contagion":
            w, pw = 8.2, dur / 3.5 * (0.65 + 0.35 * area(2.5)) * rate(2.8)

        if k in ("blast", "bomb") and (damage > limits.blast_damage or eff["radius"] > limits.blast_radius):
            issue = issue or f"竞技爆炸最多 {limits.blast_damage:g} 伤害、{limits.blast_radius:.2f} 格半径"
        elif k == "trap" and (damage > limits.trap_damage or eff["radius"] > limits.trap_radius):
            issue = issue or f"竞技陷阱最多 {limits.trap_damage:g} 伤害、{limits.trap_radius:.2f} 格半径"
        elif k == "blast" and sk["field_at_aim"] and sk["distance"] > limits.aimed_range:
            issue = issue or f"竞技瞄准爆炸施法距离最多 {limits.aimed_range:.2f} 格"
        elif k == "heal" and (eff["healAmount"] > limits.heal + 0.00001 or eff["radius"] > limits.support_radius):
            issue = issue or f"竞技治疗上限为 {limits.heal:g} HP 和 {limits.support_radius:.2f} 格"
        elif k == "haste" and (strength > limits.haste + 0.00001 or eff["radius"] > limits.support_radius):
            issue = issue or f"竞技移速增益上限为 {limits.haste * 100:g}% 和 {limits.support_radius:.2f} 格"
        elif k == "power" and (strength > limits.power + 0.00001 or eff["radius"] > limits.support_radius):
            issue = issue or f"竞技伤害增益上限为 {limits.power * 100:g}% 和 {limits.support_radius:.2f} 格"
        elif k == "quick" and (strength > attack_rate_bonus(limits.attack_time_reduction) + 0.00001 or eff["radius"] > limits.support_radius):
            issue = issue or f"竞技攻速增益上限为缩短 {limits.attack_time_reduction * 100:g}% 用时"
        elif k == "root" and dur > limits.root_seconds:
            issue = issue or f"竞技单次定身最多 {limits.root_seconds:.2f} 秒"
        elif k == "cripple" and dur > limits.cripple_seconds:
            issue = issue or f"竞技单次沉重最多 {limits.cripple_seconds:.2f} 秒"
        elif k == "drain" and strength > limits.drain_ratio + 0.00001:
            issue = issue or f"竞技吸血比例最多 {limits.drain_ratio * 100:g}%"
        elif k == "recall" and strength > limits.recall_ratio + 0.00001:
            issue = issue or f"竞技回溯返还生命最多 {limits.recall_ratio * 100:g}%"

        if k == "shield":
            ref = 3.0 if eff["is_ally_shield"] else 2.5
            lifetime = max(0.45, dur / ref) if dur <= ref else 1.0 + 0.35 * (1.0 - math.exp(-(dur / ref - 1.0) / 2.0))
        else:
            lifetime = 1.0
        cost = (3.0 if soft else 3.5) + w * (_soft_curve(pw) if soft else _curve(pw)) * lifetime
        if k in ("root", "cripple"):
            rec = ROOT_RECOVERY if k == "root" else CRIPPLE_RECOVERY
            ref = 1.5 if k == "root" else 2.0
            dref = 0.55 if k == "root" else 1.1
            pp = dur / dref * _floor_rate(ref / (dur + rec))
            pc = (3.0 if soft else 3.5) + w * (_soft_curve(pp) if soft else _curve(pp))
            cost = min(cost, pc / cond_discount(eff))
        if k in ("blast", "pulse", "moving", "wave", "trap", "bomb"):
            payload = damage * (tick_count(eff) if k in ("pulse", "moving") else 1.0)
            st = 0.35 * _damage_cost(payload) + 0.65 * _damage_cost(payload * pr * REFERENCE_MELEE_CYCLE / max(0.01, ec))
            cost = max(cost, 3.5 + st)
        return cost * (1.0 if (is_passive or not enhanced_flight) else proj_effect_targets(sk, eff)) * _effect_mult(eff, mults)

    def action_cost(sk, cycle, hold_adj):
        projectile = sk["flight"] is not None and not sk["field_only"]
        melee = sk["flight"] is None and not sk["utility"]
        ref_cycle, wu, rc = (6.0, 0.18, 0.22) if sk["utility"] else (
            (3.2, 0.25, 0.27) if sk["field_only"] else ((0.9, 0.15, 0.20) if projectile else (REFERENCE_MELEE_CYCLE, 0.12, 0.18))
        )
        release_shell = False
        if not sk["utility"] and not sk["field_only"] and sk["damage"] < 4.0:
            has_rs = any(e["trigger"] == "release" and e["kind"] in ("heal", "haste", "power", "quick", "shield", "cleanse", "recall") for e in sk["effects"])
            has_rf = any(e["trigger"] == "release" and (e["is_field"] or (e["kind"] == "bomb" and e["target"] == "self")) for e in sk["effects"])
            if has_rs:
                ref_cycle = max(ref_cycle, 5.5)
                release_shell = True
            elif has_rf:
                ref_cycle = max(ref_cycle, 2.8)
                release_shell = True
        handling = (
            15.0 + hold_adj + 15.0 * _adjust(ref_cycle / cycle)
            + 7.5 * _adjust(wu / max(0.01, sk["windup"]))
            + 3.7 * _adjust(rc / max(0.01, sk["recovery"]))
        )
        modes = 0.0
        speed_prem = 0.0
        if melee:
            thrust = sk["shape"] == "thrust"
            reach_c = (6.5 * _adjust(sk["reach"] / 1.95) if thrust else 11.0 * _adjust(sk["reach"] / 1.7)) * mults[T_MELEE_REACH]
            handling += 3.7 * _adjust(sk["active"] / 0.10) + reach_c + 3.7 * _adjust(sk["knockback"] / 0.28)
            td = 0.0 if release_shell else (-7.5 * min(1.0, sk["damage"] / 8.0) * mults[T_MELEE_THRUST_DISCOUNT])
            if sk["shape"] == "circle":
                modes += 7.5 * mults[T_MELEE_CIRCLE]
            elif thrust:
                modes += td
                handling += 6.0 * _adjust(sk["radius"] / 0.22) * mults[T_MELEE_REACH]
            else:
                handling += 5.5 * _adjust(sk["angle"] / 90.0) * mults[T_MELEE_REACH]
            act = sk["action"]
            if act == "dash":
                modes += 4.0 * mults[T_ACTION_DASH]
                handling += 3.5 * _soft_adjust(sk["dash_distance"] / 1.2) * mults[T_ACTION_DASH]
            elif act == "multi":
                modes += (5.5 + 2.8 * (sk["strikes"] - 2)) * mults[T_ACTION_MULTI]
            elif act == "delayed":
                modes += 3.5 * mults[T_ACTION_DELAYED]
            elif act == "parry":
                modes += 11.0 * mults[T_ACTION_PARRY]
            elif act == "charge":
                modes += 3.5 * mults[T_ACTION_CHARGE]
        if projectile:
            handling += (
                7.5 * _adjust(sk["distance"] / 15.0)
                + 5.5 * _adjust(min(1.0, sk["speed"] / 22.0))
                + 7.5 * _adjust(sk["radius"] / 0.18) * mults[T_PROJECTILE_RADIUS]
                + 3.7 * _adjust(sk["knockback"] / 0.16)
            )
            extra_sp = max(0.0, sk["speed"] / 22.0 - 1.0)
            speed_prem = (18.0 * extra_sp + 12.0 * extra_sp * extra_sp) * mults[T_PROJECTILE_SPEED]
            if enhanced_flight and sk["flight"] == "ricochet":
                modes += 18.0 * mults[T_FLIGHT_RICOCHET]
            elif enhanced_flight and sk["flight"] == "return":
                modes += 18.0 * mults[T_FLIGHT_RETURN]
            if sk["tracks_self"]:
                modes += 9.0 * mults[T_PROJECTILE_TRACKING]
            elif sk["tracks_targets"]:
                modes += (7.5 if sk["tracks_allies"] else 11.0) * mults[T_PROJECTILE_TRACKING]
                handling += (3.7 * _adjust(sk["tracking_turn_speed"] / 540.0) if sk["tracks_allies"]
                             else 5.5 * _adjust(sk["tracking_turn_speed"] / 120.0)) * mults[T_PROJECTILE_TRACKING]
            else:
                fl = sk["flight"]
                if fl == "pierce":
                    modes += 7.5 * mults[T_FLIGHT_PIERCE]
                elif fl == "split":
                    modes += 11.0 * mults[T_FLIGHT_SPLIT]
                elif fl == "ricochet" and not enhanced_flight:
                    modes += 9.0 * mults[T_FLIGHT_RICOCHET]
                elif fl == "return" and not enhanced_flight:
                    modes += 7.5 * mults[T_FLIGHT_RETURN]
            if sk["burst_count"] >= 2:
                modes += 1.85 * (sk["burst_count"] - 1) * mults[T_PROJECTILE_BURST]
                handling += 3.7 * _adjust(0.10 / sk["burst_interval"]) * mults[T_PROJECTILE_BURST]
            if sk["aimed_impact"]:
                modes += 3.5
        if sk["field_at_aim"]:
            modes += 5.5
            handling += 9.0 * _adjust(sk["distance"] / 6.5)
        hc = handling if handling >= 0 else (0.0 if release_shell else -4.0 * (1.0 - math.exp(handling / 4.0)))
        total = max(6.0, (11.0 if melee else 14.5) + modes + hc) + speed_prem
        if sk["field_only"]:
            total *= mults[T_FIELD_ACTION]
        elif sk["utility"]:
            total *= mults[T_UTILITY_ACTION]
        return total

    def attack_damage_cost(sk, p_direct, cycle, min_hold):
        pc = _damage_cost(p_direct)
        if sk["action"] != "charge":
            sustained = p_direct * REFERENCE_MELEE_CYCLE / max(0.01, cycle + min_hold)
            return 0.35 * pc + 0.65 * _damage_cost(sustained)
        early_rate = (0.42 + 0.58 * _clamp(min_hold / FULL_CHARGE_TIME, 0.0, 1.0)) / (cycle + min_hold)
        full_rate = 1.0 / (cycle + max(min_hold, FULL_CHARGE_TIME))
        sustained = p_direct * min(1.0, REFERENCE_MELEE_CYCLE * max(early_rate, full_rate))
        return 0.5 * (pc + _damage_cost(sustained))

    peak = 0.0
    combined_burst = 0.0
    raw_total_pact = 0.0
    skill_totals = [0.0, 0.0, 0.0, 0.0]

    for slot, sk in enumerate(skills):
        if sk is None:
            continue
        cycle = sk["slot_lock"]
        d = direct_dmg(sk)
        pd = priced_direct(sk)
        cast_peak = pd
        if d > limits.direct_damage + 0.0001:
            issue = issue or f"{BINDING_NAMES[slot]}单次直接伤害超过 {limits.direct_damage:g}"
        min_hold = sk["min_hold"]
        hold_adj = 0.0 if (slot & 1) == 0 else 3.7 * _adjust(DEFAULT_HOLD / max(0.08, min_hold))
        ec = cycle + min_hold
        adc = attack_damage_cost(sk, pd, cycle, min_hold) * mults[T_MELEE_DAMAGE if sk["flight"] is None else T_RANGED_DAMAGE]
        sk_cost = action_cost(sk, cycle, hold_adj) + adc
        pact_count = 0
        has_aoe = (sk["flight"] is None and not sk["utility"] and sk["shape"] == "circle" and sk["damage"] > 0)
        ff_base = adc
        for eff in sk["effects"]:
            if eff["is_pact"]:
                pact_count += 1
                continue
            cm = cond_discount(eff)
            ec_val = effect_cost(sk, eff, ec) * cm
            sk_cost += ec_val
            if eff["damage"] > 0 and eff["kind"] in ("blast", "pulse", "moving", "wave", "trap", "bomb"):
                has_aoe = True
                ff_base += ec_val
            k = eff["kind"]
            if k == "power":
                power = max(power, eff["strength"])
            elif k == "quick":
                quick = max(quick, eff["strength"])
            elif k in ("blast", "mark") and eff["trigger"] != "onKill":
                p_pr = (1.0 if eff["triggerCount"] <= procs(sk, eff) else 0.6) if eff["trigger"] == "everyN" else (
                    procs(sk, eff) * (0.35 + 0.75 * _clamp(eff["triggerParam"], 0.1, 0.65)) if eff["trigger"] == "lowTargetHp" else procs(sk, eff)
                )
                payload = (eff["damage"] + mark_ref * eff["strength"]) if k == "mark" else eff["damage"]
                cast_peak += payload * p_pr
            elif k in ("poison", "burn") and eff["trigger"] != "onKill":
                dl = min(3.0 if k == "poison" else 1.0, eff["duration"] * procs(sk, eff) / max(0.01, ec))
                cast_peak += eff["damage"] / max(0.001, eff["interval"]) * dl * REFERENCE_MELEE_CYCLE * 0.55 * cm
            elif k in ("bomb", "trap", "wave") and eff["trigger"] != "onKill":
                cast_peak += eff["damage"] * 0.55 * cm
            elif k in ("pulse", "moving") and eff["trigger"] != "onKill":
                cast_peak += eff["damage"] * min(4.0, tick_count(eff)) * 0.35 * cm

        if pact_count > limits.pacts:
            issue = issue or f"{BINDING_NAMES[slot]}最多绑定 {limits.pacts} 条魔女契约"
        raw_refund = 0.0
        for eff in sk["effects"]:
            if not eff["is_pact"]:
                continue
            k = eff["kind"]
            if k == "bloodpact":
                pv = _soft_cap(sk_cost * (0.16 + 1.15 * eff["strength"]) * (0.7 if has_sustain else 1.0), 44.0)
            elif k == "whiffbacklash":
                pv = _soft_cap(sk_cost * (0.20 + 0.12 * max(0.0, eff["duration"] - 0.8)) * (0.55 if (sk["tracks_targets"] and not sk["tracks_allies"]) else 1.0), 42.0)
            elif k == "vulnerable":
                pv = _soft_cap(sk_cost * (0.14 + 0.52 * eff["strength"]) * (0.35 + 0.35 * min(1.0, eff["duration"] / max(0.8, ec)) + 0.30 * math.pow(eff["duration"] / 2.4, 0.65)), 44.0)
            else:
                pv = _soft_cap(ff_base * (0.16 if has_aoe else 0.10), 18.0 if has_aoe else 12.0)
            raw_refund += pv * _pact_mult(k, mults) * mults[T_PACT_REFUND_TOTAL]
        raw_total_pact += _soft_cap(raw_refund, sk_cost * MAX_SKILL_PACT_FRACTION)
        skill_totals[slot] = sk_cost
        spent += sk_cost
        peak = max(peak, cast_peak)

    passive_total = 0.0
    if passives:
        dummy = {"flight": None, "utility": False, "field_only": False, "field_at_aim": False, "damage": 0.0,
                 "strikes": 1, "burst_count": 0, "burst_interval": 0.0, "action": "normal", "active": 0.10, "distance": 0.0}
        pt_seen = set()
        pe_total = 0.0
        pt_surcharge = 0.0
        for pas in passives:
            t = pas["trigger"]
            if t not in pt_seen:
                pt_seen.add(t)
                if t == "onDodge":
                    pt_surcharge += on_dodge_surcharge()
            pe_total += effect_cost(dummy, pas, passive_cycle(pas, shortest_shield), is_passive=True)
            if pas["kind"] == "power":
                power = max(power, pas["strength"])
            elif pas["kind"] == "quick":
                quick = max(quick, pas["strength"])
            if pas["damage"] > 0 and pas["trigger"] != "onKill":
                acts = min(max(1, dodge_count), 2) if pas["trigger"] == "onDodge" else 1.0
                if pas["kind"] in ("blast", "wave", "trap"):
                    cnt = acts
                elif pas["kind"] == "bomb":
                    cnt = 1.0 if pas["duration"] <= BURST_WINDOW + 0.05 else 0.5
                elif pas["kind"] in ("pulse", "moving"):
                    cnt = min(tick_count(pas), 1.0 + math.floor(BURST_WINDOW / max(0.001, pas["interval"]))) * acts
                else:
                    cnt = 0.0
                combined_burst += pas["damage"] * cnt
        passive_total = pe_total + (_passive_tax(len(pt_seen)) + pt_surcharge) * mults[T_PASSIVE_TAX]
        spent += passive_total
        if len(pt_seen) > limits.passives:
            issue = issue or f"竞技模式最多配置 {limits.passives} 个角色被动触发器"

    applied_pact = _soft_cap(raw_total_pact, MAX_TOTAL_PACT_REFUND)
    spent -= applied_pact
    synergy = peak * (0.45 * priced_power + 0.82 * priced_quick + 0.45 * priced_power * priced_quick) * mults[T_SYNERGY]
    spent += synergy

    # 0.6s burst check
    scale = 1.0 / (1.0 + quick)
    for sk in skills:
        if sk is None:
            continue
        cc = sk["slot_lock"] * scale + sk["min_hold"]
        casts = 1.0 + math.floor(BURST_WINDOW / max(0.01, cc) + 0.00001)
        d = direct_dmg(sk)
        if sk["burst_count"] >= 2:
            d *= min(1.0, (1.0 + math.floor(BURST_WINDOW / max(0.001, sk["burst_interval"] * scale))) / sk["burst_count"])
        if sk["strikes"] > 1:
            d *= min(1.0, (1.0 + math.floor(BURST_WINDOW * sk["strikes"] / max(0.001, sk["active"] * scale))) / sk["strikes"])
        burst = d * casts
        for eff in sk["effects"]:
            if eff["trigger"] == "onKill":
                continue
            payload = (eff["damage"] + mark_ref * eff["strength"]) if eff["kind"] == "mark" else eff["damage"]
            if payload <= 0:
                continue
            pr = procs(sk, eff)
            k = eff["kind"]
            if k == "trap":
                cnt = 1.0
            elif k == "bomb":
                cnt = 1.0 if eff["duration"] <= BURST_WINDOW + 0.05 else 0.5
            elif k == "poison":
                cnt = min(tick_count(eff), 1.0 + math.floor(BURST_WINDOW / max(0.001, eff["interval"]))) * _clamp(math.ceil(eff["duration"] * pr / max(0.01, cc)), 1, 3)
            elif k == "burn":
                cnt = min(tick_count(eff), 1.0 + math.floor(BURST_WINDOW / max(0.001, eff["interval"])))
            elif k in ("pulse", "moving"):
                cnt = min(tick_count(eff), 1.0 + math.floor(BURST_WINDOW / max(0.001, eff["interval"]))) * max(casts, math.ceil(eff["duration"] / max(0.01, cc))) * pr
            elif k == "wave":
                cnt = max(casts, math.ceil(eff["duration"] / max(0.01, cc))) * pr
            elif k == "mark":
                cnt = max(1.0, min(pr, 2.0)) * casts
            else:
                cnt = pr * casts
            if eff["trigger"] == "everyN":
                cnt *= min(1.0, max(0.5, casts * pr / max(2, eff["triggerCount"])) / max(1.0, casts * pr))
            elif eff["trigger"] == "lowTargetHp":
                cnt *= 0.35 + 0.75 * _clamp(eff["triggerParam"], 0.1, 0.65)
            burst += payload * cnt
        combined_burst += burst

    burst_total = combined_burst * (1.0 + power)
    if burst_total > limits.burst_damage + 0.0001:
        issue = issue or f"0.6 秒爆发预计 {burst_total:.1f}，竞技上限 {limits.burst_damage:g}"

    return {
        "spent": spent,
        "issue": issue,
        "base_stats": base_stats,
        "slot_tax": slot_tax,
        "skill_totals": skill_totals,
        "passive_total": passive_total,
        "pact_refund": applied_pact,
        "synergy": synergy,
        "burst": burst_total,
    }


def evaluate_design(design, limit=DEFAULT_LIMIT, tuning_wire=""):
    """Evaluate exact WorkshopBudget cost and legality of a compiled WorkshopDesign dict."""
    limit = max(0, int(limit))
    limits = CompetitiveLimits(limit)
    mults = parse_tuning_wire(tuning_wire)
    skills, passives = _resolve_design(design)
    full = _evaluate_version(design, skills, passives, limits, mults, True)
    if any(s is not None and s["flight"] in ("return", "ricochet") for s in skills):
        orig = _evaluate_version(design, skills, passives, limits, mults, False)

        def blend(a, b):
            return a + (b - a) * PROJECTILE_UPGRADE_WEIGHT

        full = {
            "spent": blend(orig["spent"], full["spent"]),
            "issue": full["issue"],
            "base_stats": blend(orig["base_stats"], full["base_stats"]),
            "slot_tax": blend(orig["slot_tax"], full["slot_tax"]),
            "skill_totals": [blend(orig["skill_totals"][i], full["skill_totals"][i]) for i in range(4)],
            "passive_total": blend(orig["passive_total"], full["passive_total"]),
            "pact_refund": blend(orig["pact_refund"], full["pact_refund"]),
            "synergy": blend(orig["synergy"], full["synergy"]),
            "burst": full["burst"],
        }

    spent = math.ceil(full["spent"] * 10.0 - 0.0001) / 10.0
    issue = full["issue"] or (f"技能点超出 {spent - limit:.1f} 点" if spent > limit else None)
    return {
        "spent": spent,
        "limit": limit,
        "issue": issue,
        "rule_issue": full["issue"],
        "base_stats": round(full["base_stats"], 1),
        "slot_tax": round(full["slot_tax"], 1),
        "skill_totals": [round(v, 1) for v in full["skill_totals"]],
        "passive_total": round(full["passive_total"], 1),
        "pact_refund": round(full["pact_refund"], 1),
        "synergy": round(full["synergy"], 1),
        "burst": round(full["burst"], 1),
    }


def format_budget_feedback(ev):
    parts = [f"基础属性 {ev['base_stats']:.1f}"]
    if ev["slot_tax"] > 0:
        parts.append(f"多槽税 {ev['slot_tax']:.1f}")
    for i, val in enumerate(ev["skill_totals"]):
        if val > 0:
            parts.append(f"{BINDING_NAMES[i]} {val:.1f}")
    if ev["passive_total"] > 0:
        parts.append(f"被动 {ev['passive_total']:.1f}")
    if ev["pact_refund"] > 0:
        parts.append(f"契约返点 -{ev['pact_refund']:.1f}")
    if ev["synergy"] > 0:
        parts.append(f"协同 {ev['synergy']:.1f}")
    return f"总消耗 {ev['spent']:.1f} / {ev['limit']} 点（{'，'.join(parts)}）；问题：{ev['issue']}"


def _clamp_competitive_caps(design, limits):
    design["health"] = round(_clamp(float(design["health"]), MIN_HEALTH, limits.health), 1)
    design["move"] = round(_clamp(float(design["move"]), 0.82, limits.move), 2)
    design["dodgeCount"] = int(_clamp(int(design.get("dodgeCount", 3)), MIN_DODGE_COUNT, limits.dodges))
    design["dodgeCooldown"] = round(_clamp(float(design.get("dodgeCooldown", 3.0)), limits.min_dodge_cooldown, limits.max_dodge_cooldown), 2)
    design["dodgeConfigured"] = True

    nodes = design.get("nodes") or []
    by_id = {n["id"]: n for n in nodes}

    # Prune excess passives beyond limits.passives
    passive_trigs = [n for n in nodes if n["kind"] == 5 and n["parent"] == 0]
    if len(passive_trigs) > limits.passives:
        drop_ids = {n["id"] for n in passive_trigs[limits.passives:]}
        nodes[:] = [n for n in nodes if n["id"] not in drop_ids and n["parent"] not in drop_ids]

    for n in nodes:
        p = n["parameters"]
        if n["kind"] == 3:
            if n["type"] == 1:
                mult = 1.25 if p.get("meleeAction") == 4 else 1.0
                p["damage"] = round(min(float(p["damage"]), limits.direct_damage / mult), 1)
            elif n["type"] == 3:
                rounds = max(1, int(p.get("rounds", 0)) if int(p.get("rounds", 0)) >= 2 else 1)
                is_ret = p.get("flight") == 4 or (p.get("tracking") and p.get("trackingTarget") == 2)
                mult = rounds * (1.6 if is_ret else 1.0)
                p["damage"] = round(min(float(p["damage"]), limits.direct_damage / mult), 1)
        elif n["kind"] == 4:
            et = n["type"]
            if et in (4, 24):
                p["tickDamage"] = round(min(float(p["tickDamage"]), limits.blast_damage), 1)
                p["radius"] = round(min(float(p["radius"]), limits.blast_radius), 2)
                if et == 4:
                    trig = by_id.get(n["parent"])
                    atk = by_id.get(trig["parent"]) if trig else None
                    if atk and atk["type"] == 4 and atk["parameters"].get("fieldAtAim"):
                        atk["parameters"]["range"] = round(min(float(atk["parameters"]["range"]), limits.aimed_range), 2)
            elif et == 15:
                p["tickDamage"] = round(min(float(p["tickDamage"]), limits.trap_damage), 1)
                p["radius"] = round(min(float(p["radius"]), limits.trap_radius), 2)
            elif et == 17:
                p["healAmount"] = round(min(float(p["healAmount"] or DEFAULT_HEAL_AMOUNT), limits.heal), 1)
                p["healRadius"] = round(min(float(p["healRadius"] or 4.0), limits.support_radius), 2)
            elif et == 18:
                p["supportPercent"] = round(min(float(p["supportPercent"] or 30.0), limits.haste * 100.0), 1)
                p["buffRadius"] = round(min(float(p["buffRadius"] or 4.0), limits.support_radius), 2)
            elif et == 19:
                p["supportPercent"] = round(min(float(p["supportPercent"] or 25.0), limits.power * 100.0), 1)
                p["buffRadius"] = round(min(float(p["buffRadius"] or 4.0), limits.support_radius), 2)
            elif et == 20:
                p["supportPercent"] = round(min(float(p["supportPercent"] or 20.0), limits.attack_time_reduction * 100.0), 1)
                p["buffRadius"] = round(min(float(p["buffRadius"] or 4.0), limits.support_radius), 2)
            elif et == 21:
                p["effectSeconds"] = round(min(float(p["effectSeconds"]), limits.root_seconds), 2)
            elif et == 23:
                p["effectSeconds"] = round(min(float(p["effectSeconds"]), limits.cripple_seconds), 2)
            elif et in (8, 9):
                p["effectSeconds"] = round(min(float(p["effectSeconds"]), limits.shield_seconds), 2)
            elif et == 25:
                p["drainPercent"] = round(min(float(p["drainPercent"] or 30.0), limits.drain_ratio * 100.0), 1)
            elif et == 22:
                p["markPercent"] = round(min(float(p["markPercent"]), limits.mark_ratio * 100.0), 1)
            elif et == 26:
                p["recallHealPercent"] = round(min(float(p["recallHealPercent"]), limits.recall_ratio * 100.0), 1)


def _prune_orphan_nodes(design):
    """Remove trigger/gesture/button nodes that no longer lead to any valid leaf."""
    nodes = design["nodes"]
    changed = True
    while changed:
        changed = False
        children = {}
        for n in nodes:
            children.setdefault(n["parent"], []).append(n)
        drop = set()
        for n in nodes:
            if n["kind"] in (1, 2, 5) and not children.get(n["id"]):
                drop.add(n["id"])
        if drop:
            nodes[:] = [n for n in nodes if n["id"] not in drop]
            changed = True
    design["appearanceOnly"] = not any(node["kind"] != 6 for node in nodes)


def fit_design_to_budget(design, limit=DEFAULT_LIMIT, tuning_wire=""):
    """Deterministically scale/clamp a WorkshopDesign so Spent <= limit and Issue == None."""
    fitted = copy.deepcopy(design)
    limit = max(50, int(limit))
    limits = CompetitiveLimits(limit)
    before = evaluate_design(fitted, limit, tuning_wire)
    if before["issue"] is None and before["spent"] <= limit:
        return fitted, before, before, []

    notes = []
    _clamp_competitive_caps(fitted, limits)

    for _ in range(48):
        ev = evaluate_design(fitted, limit, tuning_wire)
        if ev["issue"] is None and ev["spent"] <= limit:
            notes.insert(0, f"预算自动校准：{before['spent']:.1f} → {ev['spent']:.1f} / {limit} 点")
            return fitted, before, ev, notes

        # 1. If 0.6s burst exceeds cap, specifically trim damage / burst counts / increase cooldown
        burst_over = ev["burst"] > limits.burst_damage + 0.0001
        over_ratio = max(1.04, ev["spent"] / max(1.0, float(limit)))
        # Smooth step factor (3% to 12% per pass) so we land right near limit without gutting the build
        step = min(0.12, max(0.035, (over_ratio - 1.0) * 0.45))

        nodes = fitted["nodes"]
        # Trim base stats gently if they consume too much of the room limit
        if ev["base_stats"] > limit * 0.30 and not burst_over:
            if fitted["health"] > 165.0:
                fitted["health"] = round(max(MIN_HEALTH, fitted["health"] * (1.0 - step * 0.6)), 1)
            if fitted["move"] > 0.96:
                fitted["move"] = round(max(0.85, fitted["move"] - 0.02), 2)
            if fitted["dodgeCount"] > 2 and ev["base_stats"] > limit * 0.36:
                fitted["dodgeCount"] -= 1
            elif fitted["dodgeCooldown"] < min(limits.max_dodge_cooldown, 3.6):
                fitted["dodgeCooldown"] = round(min(limits.max_dodge_cooldown, fitted["dodgeCooldown"] + 0.15), 2)

        # Gently trim attack costs (cooldown ↑, damage ↓, speed/range ↓)
        for n in nodes:
            p = n["parameters"]
            if n["kind"] == 3:
                p["cooldown"] = round(float(p["cooldown"]) * (1.0 + step * 0.9), 2)
                if n["type"] in (1, 3) and float(p["damage"]) > 4.0:
                    p["damage"] = round(max(4.0, float(p["damage"]) * (1.0 - step * (1.3 if burst_over else 0.85))), 1)
                if n["type"] == 3 and float(p["speed"]) > 22.0:
                    p["speed"] = round(max(22.0, float(p["speed"]) * (1.0 - step * 0.6)), 1)
                if n["type"] == 1 and float(p["range"]) > 1.75:
                    p["range"] = round(max(1.75, float(p["range"]) * (1.0 - step * 0.4)), 2)
                if n["type"] == 3 and float(p["radius"]) > 0.20:
                    p["radius"] = round(max(0.20, float(p["radius"]) * (1.0 - step * 0.4)), 2)
                if n["type"] == 4 and p.get("fieldAtAim") and float(p["range"]) > 6.5:
                    p["range"] = round(max(6.5, float(p["range"]) * (1.0 - step * 0.4)), 2)
            elif n["kind"] == 4 and n["type"] not in (27, 28, 29, 30):
                et = n["type"]
                if et in (1, 2, 4, 8, 9, 12, 13, 14, 15, 22, 24) and float(p["tickDamage"]) > 2.0:
                    p["tickDamage"] = round(max(2.0, float(p["tickDamage"]) * (1.0 - step * (1.25 if burst_over else 0.85))), 1)
                if et == 16 and float(p["moveDistance"]) > 0.5:
                    p["moveDistance"] = round(max(0.5, float(p["moveDistance"]) * (1.0 - step * 0.8)), 2)
                if et == 17 and float(p["healAmount"]) > 12.0:
                    p["healAmount"] = round(max(12.0, float(p["healAmount"]) * (1.0 - step * 0.8)), 1)
                if et in (18, 19, 20) and float(p["supportPercent"]) > 10.0:
                    p["supportPercent"] = round(max(10.0, float(p["supportPercent"]) * (1.0 - step * 0.7)), 1)
                if et in (4, 11, 12, 13, 14, 15, 16, 24) and float(p["radius"]) > 1.2:
                    min_r = 2.4 if et == 14 else 1.2
                    p["radius"] = round(max(min_r, float(p["radius"]) * (1.0 - step * 0.45)), 2)
                if et in (21, 23) and float(p["effectSeconds"]) > 0.35:
                    p["effectSeconds"] = round(max(0.35, float(p["effectSeconds"]) * (1.0 - step * 0.7)), 2)
                if et >= 31 and et != 36 and float(p["effectSeconds"]) > 0.5:
                    p["effectSeconds"] = round(max(0.5, float(p["effectSeconds"]) * (1.0 - step * 0.65)), 2)
                if et == 5 and float(p["moveDistance"]) > 2.0:
                    p["moveDistance"] = round(max(2.0, float(p["moveDistance"]) * (1.0 - step * 0.5)), 2)
        _clamp_competitive_caps(fitted, limits)

    # Fallback for extreme tight limits (e.g. 50-100 pts with 3+ skills or expensive passives): prune lowest-priority extras
    ev = evaluate_design(fitted, limit, tuning_wire)
    while (ev["issue"] is not None or ev["spent"] > limit) and fitted["nodes"]:
        nodes = fitted["nodes"]
        passive_trigs = [n for n in nodes if n["kind"] == 5 and n["parent"] == 0]
        if passive_trigs:
            tid = passive_trigs[-1]["id"]
            nodes[:] = [n for n in nodes if n["id"] != tid and n["parent"] != tid]
            _prune_orphan_nodes(fitted)
            notes.append("点数紧张，已精简 1 个角色被动")
        else:
            # Drop last non-essential non-pact effect on a melee/ranged skill
            by_id = {n["id"]: n for n in nodes}
            dropped = False
            for n in reversed(nodes):
                if n["kind"] == 4 and n["type"] not in (27, 28, 29, 30):
                    trig = by_id.get(n["parent"])
                    atk = by_id.get(trig["parent"]) if trig else None
                    if atk and atk["type"] in (1, 3):
                        nodes.remove(n)
                        _prune_orphan_nodes(fitted)
                        notes.append("点数紧张，已精简 1 个次要附加效果")
                        dropped = True
                        break
            if not dropped:
                # Trim base HP / dodge down to minimum
                if fitted["health"] > MIN_HEALTH:
                    fitted["health"] = round(max(MIN_HEALTH, fitted["health"] - 20.0), 1)
                elif fitted["move"] > 0.82:
                    fitted["move"] = round(max(0.82, fitted["move"] - 0.04), 2)
                elif fitted["dodgeCount"] > MIN_DODGE_COUNT:
                    fitted["dodgeCount"] -= 1
                else:
                    break
        ev = evaluate_design(fitted, limit, tuning_wire)

    after = evaluate_design(fitted, limit, tuning_wire)
    notes.insert(0, f"预算自动校准：{before['spent']:.1f} → {after['spent']:.1f} / {limit} 点")
    return fitted, before, after, notes
