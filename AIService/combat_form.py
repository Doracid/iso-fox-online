"""Generate the executable two-slot combat profile embedded in a form PNG."""
import base64
import io
import json
import math
import re
from pathlib import Path
import struct
import zlib

from PIL import Image

import combat_acceptance
import combat_design
import fox_sheet
from drawn_animation import ArtError, components, json_object


FLOAT_MAX = combat_design.FLOAT_MAX
MIN_INTERVAL = combat_design.MIN_INTERVAL
MELEE = {"reach": (MIN_INTERVAL, FLOAT_MAX), "angle": (0, 360), "radius": (MIN_INTERVAL, FLOAT_MAX)}
RANGED = {"speed": (MIN_INTERVAL, FLOAT_MAX), "radius": (MIN_INTERVAL, FLOAT_MAX)}
LIMITED_DISTANCE = (MIN_INTERVAL, FLOAT_MAX)
DEFAULT_EVENT_FRAME = 2
DEFAULT_MELEE_RADIUS = 0.2
BALANCE_REASON_LIMIT = 240
BALANCE = json.loads((Path(__file__).resolve().parents[1] / "Assets/Resources/FormCombatBalance.json").read_text("utf-8"))
RANGED_BURST = BALANCE["rangedBurst"]
DASH_DISTANCE = BALANCE["dashDistance"]
FOX_DPS = BALANCE["foxDamage"] / max(BALANCE["foxCooldown"], sum(
    BALANCE[key] for key in ("foxWindup", "foxActive", "foxRecovery")
))

COMMON = {field: (0, FLOAT_MAX) for field in ("windup", "recovery", "damage", "knockback")}
COMMON.update(active=(MIN_INTERVAL, FLOAT_MAX), cooldown=(MIN_INTERVAL, FLOAT_MAX), eventFrame=(1, 3))
number = combat_design.number
short_text = combat_design.text


GROUND_CONTACTS = ("壶底", "地面", "落点", "脚底", "足底", "着地", "落地")


def melee_placement(skill):
    return "ground" if (skill["shape"] == "circle" or skill.get("placement") == "ground"
                        or any(word in skill["origin"] for word in GROUND_CONTACTS)) else "body"


def ground_review(atlas, sheet, skill):
    # Match the character-atlas pivot calculation used by FormAtlas for each source direction.
    alpha = Image.open(io.BytesIO(atlas)).convert("RGBA").getchannel("A")
    action_alpha = Image.open(io.BytesIO(sheet)).convert("RGBA").getchannel("A")
    spans, bottoms, changes = [], [], []
    for row in range(5):
        idle = []
        for col in range(6):
            tile = alpha.crop((col * 52, row * 52, (col + 1) * 52, (row + 1) * 52))
            left, top, right, bottom = tile.point(lambda a: 255 if a >= 32 else 0).getbbox()
            spans.append(max(right - left, bottom - top))
            if col < 2:
                idle.append(52 - bottom)
        col = skill["eventFrame"]
        tile = action_alpha.crop((col * 52, row * 52, (col + 1) * 52, (row + 1) * 52))
        box = tile.point(lambda a: 255 if a >= 32 else 0).getbbox()
        if box is None:
            raise ArtError(f"第 {row + 1} 个朝向缺少落地动作帧。")
        bottom = 52 - box[3]
        bottoms.append(bottom)
        changes.append(bottom - sum(idle) / 2)
    spans.sort()
    ppu = max((spans[14] + spans[15]) / 2 / (38 / 27), spans[-1] / (46 / 27))
    return {"eventFrame":skill["eventFrame"], "shape":skill["shape"], "reach":skill["reach"],
            "pivots":[round(min(52, y + (4 / 27) * ppu), 3) for y in bottoms], "pixelsPerUnit":round(ppu, 3),
            "pivotAdjustments":changes}


RAPID_FIRE = re.compile(r"机关枪|机枪|高速连射|快速连射|高速连发|快速连发|自动连射|自动射击|持续连射|突{3,}")
NO_RAPID_FIRE = re.compile(r"不要|不用|不需要|不使用|不做|不是|不带|禁止|取消|去掉|关闭")


def requests_ranged_burst(description):
    button = ""
    for part in re.split(r"[，,。；;！？!？?\n]|(?=左键|右键)", description):
        part = part.strip()
        if part.startswith(("左键", "右键")):
            button = part[:2]
        match = RAPID_FIRE.search(part)
        if button != "左键" and match and not NO_RAPID_FIRE.search(part[:match.start()]):
            return True
    return False


def apply_ranged_burst(skill, slot, requested):
    count = slot.get("burstCount", 0)
    if type(count) is not int:
        raise ArtError("ranged.burstCount 必须为整数。")
    if not count and not requested:
        return
    count = number(count or RANGED_BURST["defaultCount"], 2, 2147483647, "ranged.burstCount")
    interval = number(slot.get("burstInterval", RANGED_BURST["defaultInterval"]), MIN_INTERVAL, FLOAT_MAX,
                      "ranged.burstInterval")
    skill.update(burstCount=count, burstInterval=interval)


def normalize_melee_dash(slot, notes):
    entries = slot.get("effects")
    if not isinstance(entries, list):
        return slot
    dash = [entry for entry in entries if isinstance(entry, dict) and entry.get("kind") == "dash"]
    if not dash:
        return slot
    if (len(dash) != 1 or dash[0].get("trigger") != "release"
            or dash[0].keys() - {"kind", "trigger", "distance"}
            or slot.get("action", "normal") not in ("normal", "dash")):
        raise ArtError("突进请填写 melee.action=dash。它在近战出招时生效，不能作为命中效果或与另一种出招方式叠加。")
    notes.append("已把近战 effects 中的突进移到 melee.action，突进距离使用游戏规则。")
    return {**slot, "action": "dash", "effects": [entry for entry in entries if entry is not dash[0]]}


def validate_plan(plan, tags, original="", split_mode=None):
    split_mode = split_mode or combat_design.ranged_split_request(original) or "available"
    if not isinstance(plan, dict):
        raise ArtError("技能方案必须是 JSON 对象。")
    result = {"version": 3, **tags}
    for field in ("health", "move"):
        result[field] = number(plan.get(field), MIN_INTERVAL if field == "health" else 0, FLOAT_MAX, field)
    reason = plan.get("balanceReason")
    if not isinstance(reason, str) or not reason.strip():
        raise ArtError("战斗设计的 balanceReason 必须是非空文本。")
    reason = reason.strip()
    # The original is kept in the model trace; only the audit summary is shortened.
    result["balanceReason"] = (reason if len(reason) <= BALANCE_REASON_LIMIT
                               else reason[:BALANCE_REASON_LIMIT - 1].rstrip() + "…")
    notes = []
    requested_burst = requests_ranged_burst(original)
    for key, bounds in (("melee", MELEE), ("ranged", RANGED)):
        slot = plan.get(key)
        if not isinstance(slot, dict) or type(slot.get("enabled")) is not bool:
            raise ArtError(f"{key} 必须明确启用或关闭。")
        skill = result[key] = {"enabled": slot["enabled"]}
        if not slot["enabled"]:
            continue
        for field in ("name", "motion", "effect", "origin"):
            skill[field] = short_text(slot.get(field), f"{key}.{field}")
        defaults = {"eventFrame": DEFAULT_EVENT_FRAME, "knockback": 0}
        if key == "melee":
            defaults["radius"] = DEFAULT_MELEE_RADIUS
            defaults["angle"] = {"circle":360, "sector":95, "thrust":15}.get(slot.get("shape"), 95)
        for field, (low, high) in (COMMON | bounds).items():
            skill[field] = number(slot.get(field, defaults.get(field)), low, high, f"{key}.{field}")
        if type(skill["eventFrame"]) is not int:
            raise ArtError("eventFrame 必须是整数 1、2、3。")
        ranged = key == "ranged"
        if ranged:
            flight = slot.get("flight", "pierce" if slot.get("pierce") is True else "straight")
            entries = slot.get("effects")
            if isinstance(entries, list) and (flight == "split" or ("flight" not in slot and flight == "straight")):
                trimmed = [entry for entry in entries if not (isinstance(entry, dict) and entry.get("kind") == "split"
                           and entry.get("trigger") in ("hit", "impact"))]
                if len(trimmed) != len(entries):
                    flight = "split"
                    slot = {**slot, "effects": trimmed}
                    notes.append("远程分裂已归入弹道配置。分裂数量、角度与子弹倍率使用游戏规则。")
            combat_design.check_flight(flight, split_mode, skill["name"], skill["motion"], skill["effect"])
            skill.update(flight=flight, pierce=flight == "pierce")
            for flag in ("limitedRange", "aimedImpact", "fieldOnly", "fieldAtAim"):
                value = slot.get(flag, False)
                if type(value) is not bool:
                    raise ArtError(f"{flag} 必须为布尔值。")
                if flag in ("limitedRange", "aimedImpact") or value:
                    skill[flag] = value
            if skill.get("fieldAtAim") and not skill.get("fieldOnly"):
                raise ArtError("fieldAtAim 只能用于 fieldOnly=true 的纯地面释放技能。")
            if skill["aimedImpact"] and flight == "split":
                skill["aimedImpact"] = False
                notes.append("分裂弹在命中目标时分裂，已关闭鼠标落点模式。")
            if skill["aimedImpact"] and flight not in ("straight", "pierce"):
                raise ArtError(f"ranged.aimedImpact 与 ranged.flight={flight} 不兼容。指定落点只支持 straight 或 pierce。")
            skill["distance"] = number(slot.get("distance"), *LIMITED_DISTANCE, "ranged.distance") if skill["limitedRange"] else 20
            apply_ranged_burst(skill, slot, requested_burst)
        else:
            slot = normalize_melee_dash(slot, notes)
            shape = slot.get("shape")
            action = slot.get("action", "normal")
            if shape not in ("sector", "thrust", "circle") or action not in combat_design.ATTACKS:
                raise ArtError("近战判定形状或出招方式无效。")
            skill.update(shape=shape, action=action, placement=slot.get("placement"))
            skill["placement"] = melee_placement(skill)
            if action == "dash" and "dashDistance" in slot:
                skill["dashDistance"] = number(slot["dashDistance"], *LIMITED_DISTANCE, "melee.dashDistance")
            if action == "multi":
                strikes = slot.get("strikes", 2)
                if type(strikes) is not int or not 2 <= strikes <= 2147483647:
                    raise ArtError("strikes 应为至少 2 的整数。")
                skill["strikes"] = strikes
        skill["effects"] = combat_design.validate_effects(slot, ranged, notes=notes)
        if ranged:
            ally_shield = any(e["kind"] == "shield" and e.get("target") == "ally" for e in skill["effects"])
            skill.update(combat_design.tracking_config(slot, ally_shield))
            if skill.get("fieldOnly"):
                if (skill["damage"] != 0 or skill.get("burstCount", 0) >= 2 or skill["limitedRange"]
                        or skill["aimedImpact"] or skill["flight"] != "straight" or not skill["effects"]
                        or any(e["kind"] not in combat_design.FIELDS or e["trigger"] != "release" for e in skill["effects"])):
                    raise ArtError("ranged.fieldOnly=true 时须满足 damage=0、flight=straight、无连射/射程限制/aimedImpact，且 effects 仅含 release 触发的区域效果。")
        art = slot.get("art")
        if isinstance(art, dict) and art.get("kind") == "slow" and any(
                isinstance(entry, dict) and entry.get("kind") == "slow"
                and (entry.get("trigger") == "impact" or entry.get("trigger") == "release" and "radius" in entry)
                for entry in slot.get("effects", [])):
            art = {**art, "kind": "ground"}
        if not ranged:
            combat_design.check_melee_effects({**skill, "art": art})
        elif isinstance(art, dict):
            combat_design.check_flight(flight, split_mode, art.get("description"))
        # Shape art belongs to the existing multi-direction attack sheet.
        if isinstance(art, dict) and art.get("kind") in ("sector", "thrust", "circle", "projectile"):
            art = None
        if art:
            allowed = {effect["kind"] for effect in skill["effects"]} | {skill.get("action"), skill.get("flight")}
            kind = art.get("kind") if isinstance(art, dict) else None
            if isinstance(kind, str) and kind in allowed and kind in combat_design.VISUAL:
                try:
                    skill["art"] = {"kind":kind, "description":short_text(art.get("description"), "art.description")}
                except ArtError:
                    notes.append(f"{key} 个性特效缺少描述，采用共享素材。")
            else:
                notes.append(f"{key} 个性特效与所用机制不匹配，保留主攻击素材和共享表现。")
    if split_mode == "requested" and not result["ranged"]["enabled"]:
        raise ArtError("玩家要求命中分裂，请启用右键。")
    check_requested_numbers(result, original)
    if notes:
        result["validationNotes"] = notes
    return result


def check_requested_numbers(profile, original):
    """Catch common explicit numeric requests instead of trusting prompt compliance alone.

    Complex total/area/status damage remains the planner's responsibility. Never infer a
    direct-damage requirement from those phrases.
    """
    quantity = r"(\d+(?:\.\d+)?(?:[eE][+-]?\d+)?)\s*([万亿]?)"

    def value(match):
        return float(match[1]) * {"": 1, "万": 10000, "亿": 100000000}[match[2]]

    health_patterns = (quantity + r"\s*(?:点)?(?:血量|血|生命值|生命|HP(?![a-z]))",
                       r"(?:最大生命值|最大生命|血量|生命值|health(?![a-z])|HP(?![a-z]))\s*(?:为|是|有|=|：|:)?\s*" + quantity)

    def character_health(match):
        # A shield's capacity is not the character's maximum HP. Match the local
        # noun phrase, not every mention of shields in the surrounding sentence:
        # "2000血量的护盾创造者" still describes the character.
        before, after = original[:match.start()], original[match.end():]
        if re.search(r"(?:恢复|治疗|回复|扣除|造成|不要|不是|而非)\s*$", before):
            return False
        shield = r"(?:护盾|屏障|保护罩|盾牌)"
        if re.search(shield + r"\s*(?:的)?\s*(?:(?:血量|生命值|生命|血|health|HP)\s*)?"
                     r"(?:为|是|有|=|：|:)?\s*$", before, re.I):
            return False
        return not re.match(r"\s*(?:的)?\s*" + shield
                            + r"(?=$|[\s，,。；;！？!?、）)]|持续|吸收|抵挡|抵消|并|且|可以|能够)", after)

    matches = [match for pattern in health_patterns for match in re.finditer(pattern, original, re.I)
               if character_health(match)]
    if matches:
        requested = value(max(matches, key=lambda match: match.end()))
        if not math.isclose(profile["health"], requested, rel_tol=1e-6):
            raise ArtError(f"自由房必须保留玩家指定的生命值 {requested:g}，请修正 health。")

    for part in re.split(r"(?=左键|右键)", original):
        key = "melee" if part.startswith("左键") else "ranged" if part.startswith("右键") else None
        if key is None or re.search(r"总伤|每跳|附加|额外|毒|燃烧|爆炸|震波|区域", part):
            continue
        match = re.search(r"(?:伤害|damage\b)\s*(?:为|是|=|：|:)?\s*" + quantity, part, re.I)
        if match and (not profile[key]["enabled"]
                      or not math.isclose(profile[key]["damage"], value(match), rel_tol=1e-6)):
            raise ArtError(f"自由房必须保留玩家指定的{part[:2]}伤害 {value(match):g}。")


def plan_prompt(tags, split_mode="available"):
    role = combat_design.choices(BALANCE, "roles")[tags["role"]]
    style = combat_design.choices(BALANCE, "styles")[tags["style"]]
    return (
        "严格输出一个 JSON 对象，health、move、balanceReason、melee、ranged 五个字段。"
        "balanceReason 用一句非空中文简述数值取舍，建议 100 字以内。"
        "结合玩家原话、定稿角色和标签选择左右键技能。按角色独有的结构、移动方式或主题设计招牌机制。"
        "当前是自由房。玩家描述优先，角色标签仅供参考，不限制数值或技能组合。禁止为了平衡削弱或补偿玩家的要求。"
        "例如1000血必须输出health:1000；伤害极其高的老鹰应有远超普通狐狸的伤害（未给具体值时可采用1000或更高），而非仅改文案。"
        f"定位 {role['label']}（生命建议 {role['health']}，移速倍率建议 {role['move']}），"
        f"风格 {style['label']}（单槽理论 DPS 参考 {style['dps']}）。标签依据：{tags['tagReason']}。"
        "health 是角色本体的最大生命，move 是移速倍率。护盾血量属于 shield.strength，不是 health。"
        "例如‘2000血量的角色，创造100血量的护盾’须填 health:2000 和 shield.strength:100。"
        "标准形态约 180–220 血（竞技场默认预算 200 点；自由房仍以玩家要求为准），参考范围可按设计取舍。"
        "保留玩家明确指定的攻击频率和伤害。玩家指定总伤害时，计入全部直接及附加伤害，避免重复结算。"
        "按当前角色确定两招的用途、触发时机与对手的应对机会。玩家要求关闭或角色缺少合理出招方式时可关闭该槽。"
        "始终沿用定稿图已有结构，不凭空加新武器或身体部件。动作由现有部位完成，特效由独立图层表达。"
        "health 为正数，move 为非负数，无游戏平衡上限，仅要求有限数值。计时间隔至少0.001秒；windup和recovery可为0。"
        "关闭槽只写 enabled:false。开启槽写 enabled:true、name（中文招式名）、motion（蓄力→释放→收招）、"
        "effect（主特效形状、色彩、材质）、origin（释放部位）。这些描述为字符串，effects 另用数组填写机制。"
        "开启槽必填 windup、active、recovery、cooldown、damage。近战还须填 shape 与 reach，远程须填 speed 与 radius。"
        "秒、格、格/秒、度。damage 为基础直伤，状态与区域伤害额外独立填。"
        "cooldown 指同一按钮两次起手间隔，动作期间两按钮不能重叠出手。"
        "eventFrame 整数 1–3（第 2–4 张动作帧），省略默认 2。"
        f"近战突进可填正数 dashDistance，省略采用 {BALANCE['dashDistance'][1]} 格。"
        f"共同数值允许域 {json.dumps(COMMON)}。近战数值 {json.dumps(MELEE)}，shape = sector/thrust/circle。"
        "近战 placement 为 ground 或 body，分别对应接地释放和由角色部位释放。接地释放的 origin 写接地部位，"
        "eventFrame 是该部位接地的帧，附加的落地效果使用 trigger:release。主攻击轮廓写入 effect，并与 shape 一致。"
        f"远程数值 {json.dumps(RANGED)}。附加效果填写在 effects，远程仍须填写弹速和半径。默认飞过场地。"
        "指定射程时设置 limitedRange:true 和 distance（正数格数，无平衡上限）。"
        "明确的高速连射用远程 burstCount（至少2的整数）和 burstInterval（至少0.001秒）。每轮发射多发，"
        "damage 是单发伤害，cooldown 是整轮间隔下限。单发低伤时按单发填低值，玩家给出的具体数值优先。普通远程省略这两个字段。"
        "追踪是独立属性：远程可填 tracking:true、trackingTarget:enemy/ally/self、trackingTurnSpeed（度/秒，对敌默认120，对友默认720）。"
        "对敌子弹不会自动对准出膛方向，只锁定前方60度内的敌人，延迟0.12秒后仅引导0.65秒；偏离朝向60度或失去视线后永久脱锁。"
        "未指定转向速度时采用默认值，不自行增加至720或更高；保留玩家明确指定的参数。不要描述成必中或无法躲避。"
        "追踪队友的护盾弹必须有 shield/trigger:hit/target:ally；普通追踪狙击弹追踪 enemy；追踪自己（trackingTarget:self）仅配合 flight:return 回旋弹，并可配合 trigger:catch 触发自身效果。"
        "有队友护盾时省略追踪目标默认 ally，否则默认 enemy。追踪敌友可与 straight、pierce、ricochet、split 组合；"
        "旧 flight:homing 也会追踪。追踪不能与 aimedImpact 或 fieldOnly 组合。玩家未要求时不默认给所有角色开启追踪。"
        + combat_design.effect_prompt(split_mode)
        + "逐个检查左右键。玩家指定某一槽只有直伤和视觉表现时，该槽 effects 填空数组，视觉描述写入 effect。"
    )


def effect_shape(skill, slot):
    if slot == "ranged":
        return ("一枚清晰完整的飞行弹体，弹体主轮廓位于格子中心，使用饱满的色块和高对比边缘。"
                "头部朝该格指定的方向。只在反方向保留紧贴弹体的短余迹，飞行拖尾由游戏绘制。")
    if skill.get("placement") == "ground" and skill["shape"] == "circle":
        return "垂直俯视、贴地平铺的圆形冲击，以格子正中心为接地锚点。游戏会将它投影为等距椭圆。"
    return {
        "sector": "明显弯折的宽新月横扫痕，弧形凸边朝该格指定的方向，凹口朝反方向。",
        "thrust": "短促的近身刺击或撞击痕，尖端或碰撞端朝该格指定的方向，根部和余迹朝反方向。",
        "circle": "由释放点向外扩散的等距椭圆轮廓，按该格视角表现，主体居中。",
    }[skill["shape"]]


def effect_instruction(skill, slot):
    style = combat_design.PIXEL_MELEE + combat_design.MELEE_EFFECT_RULE if slot == "melee" else ""
    plane = ("贴地素材采用垂直俯视平面，锚点严格位于格子中心，游戏负责等距透视。"
             if skill.get("placement") == "ground" else "")
    return (style + plane + f"颜色与材质为{skill['effect'].rstrip('。；. ')}。实际轮廓以这条为准：{effect_shape(skill, slot)}"
            "每格只画一张完整的像素特效，居中，占所在格约六成，四周透明。无角色、武器、箭头、文字或方位标记。")


def draw_prompt(skill, slot):
    release = ("为接地释放帧，动作指定的接地部位对齐待机时的地面基线。"
               "按动作描述画释放前的准备和释放后的收招。"
               if skill.get("placement") == "ground" else "释放，前面蓄力，后面收招。")
    body = ("前五列只用身体姿势表现攻击。释放帧要看出哪个部位朝攻击方向发力；同一行的身体和动作朝向始终一致。"
            if slot == "melee" else "")
    return (
        "输出一张 5 行 × 6 列的透明像素图集。前五列各画一帧角色动作。"
        "第 6 列五个紫色占位格各画一张独立特效，必须填满五格。"
        "按参考图从上到下沿用下、右下、右、右上、上的角色造型、配色和朝向。"
        "第 1–5 列只画角色本体，保持脚底基线和比例，无攻击光痕或粒子，严禁在脚下画地板、地砖、底座或地面阴影。"
        f"动作是{skill['motion'].rstrip('。；. ')}。第 {skill['eventFrame'] + 1} 列{release}{body}"
        "第 6 列从上到下的攻击方向依次为正下、右下、正右、右上、正上，分别画出五个方向。"
        f"{effect_instruction(skill, slot)}"
        "角色本体及已有配件完整留在各自的格内。"
        "各格居中，四周透明留空。成图无文字、占位块和格线。"
    )


def effect_repair_prompt(skill, slot, missing, columns, rows):
    directions = "、".join(fox_sheet.LABELS[row] for row in sorted(missing))
    return (f"制作纯特效像素图，使用参考图 {rows} 行 × {columns} 列的布局。"
            f"按从左到右、从上到下的顺序，将 {len(missing)} 个紫色占位格分别画成这些方向的特效：{directions}。"
            f"{effect_instruction(skill, slot)} 其余格留空。")


def anchors_prompt(skill, *, melee=False):
    extra = ("近战锚点应靠着真正发力的部位。第三行是正右侧面，点必须在身体前方这一侧。"
             "以角色本体像素定位，忽略独立特效、光痕和背景。" if melee else "")
    return (f"这是一列五行，均为释放帧。逐行定位该帧角色的"
            f"「{skill['origin']}」，用于游戏攻击的出生点。仅返回 JSON 对象 anchors 数组，五个元素依次对应"
            "下、右下、右、右上、上，每个元素是含 x 和 y 两个数值字段的对象。"
            f"坐标相对该帧整格，左下角为 (0,0)，右上角为 (1,1)，遮挡时推断位置。{extra}")


def checked_anchors(data):
    points = data.get("anchors") if isinstance(data, dict) else None
    if not isinstance(points, list) or len(points) != 5 or not all(isinstance(p, dict) for p in points):
        raise ArtError("攻击图集需要五个方向的释放点。")
    return [{k: number(p.get(k), 0, 1, k) for k in ("x", "y")} for p in points]


def resolve_melee_anchors(data, sheet, column):
    points = checked_anchors(data)
    cell = fox_sheet.CELL
    with Image.open(io.BytesIO(sheet)) as image:
        alpha = image.convert("RGBA").getchannel("A")
    for row, anchor in enumerate(points):
        mask = alpha.crop((column * cell, row * cell, (column + 1) * cell, (row + 1) * cell))
        groups = components(mask.tobytes(), cell, cell)
        if not groups:
            raise ArtError(f"{fox_sheet.LABELS[row]}缺少有效的近战释放帧。")
        body, (left, _, right, _) = max(groups, key=lambda group: len(group[0]))
        min_x = (left + right) * .5 - 2 if row == 2 else left
        x, y = anchor["x"] * cell - .5, (1 - anchor["y"]) * cell - .5
        # Keep good estimates and snap misplaced ones without asking the model to guess again.
        candidates = ((index % cell, index // cell) for index in body if index % cell >= min_x)
        px, py = min(candidates, key=lambda point: (point[0] - x) ** 2 + (point[1] - y) ** 2)
        if (row == 2 and x < min_x) or (px - x) ** 2 + (py - y) ** 2 > 4 ** 2:
            anchor.update(x=(px + .5) / cell, y=1 - (py + .5) / cell)
    return points


def validated_text(ask, prompt, user, validate, trace, label, reference):
    for attempt in range(2):
        raw = ask(prompt, user, label, reference)
        try:
            with trace.step(label + " · 校验") as stage:
                result = validate(json_object(raw))
                stage["result"] = result
                return result
        except (ValueError, TypeError) as error:
            if attempt:
                raise ArtError(str(error)) from error
            prompt += f"\n上次输出未通过校验：{error} 请按当前任务的字段要求修正并重新输出完整 JSON。"


def release_reference(sheet, column):
    # Show only the five event poses, individually enlarged. The model sees the
    # same transparent padding and coordinates that the Unity renderer uses.
    image = Image.open(io.BytesIO(sheet)).convert("RGBA")
    frames = image.crop((column * 52, 0, (column + 1) * 52, 260))
    frames = frames.resize((260, 1300), Image.Resampling.NEAREST)
    paper = Image.new("RGB", frames.size, "white")
    paper.paste(frames, mask=frames.getchannel("A"))
    output = io.BytesIO()
    paper.save(output, "PNG")
    return output.getvalue()


def embed(atlas, profile):
    payload = json.dumps(profile, ensure_ascii=False, separators=(",", ":"), allow_nan=False).encode()
    chunk = b"fcMb" + payload
    if atlas[-8:-4] != b"IEND":
        raise ArtError("基础图集缺少 PNG 结束标记。")
    result = atlas[:-12] + struct.pack(">I", len(payload)) + chunk + struct.pack(">I", zlib.crc32(chunk)) + atlas[-12:]
    if len(result) > 384 * 1024:
        raise ArtError("完整形态超过联机传输上限。")
    return result


EFFECT_REQUEST = re.compile(r"[（(](burn|pulse|moving|split)[）)]", re.IGNORECASE)


def requests_ally_shield(description):
    for clause in re.split(r"[。；;！？!?\n]|(?=左键|右键)", description):
        for phrase in re.split(r"[，,]", clause):
            if (re.search(r"(?:队友|友方|友军|同队).{0,16}(?:护盾|套盾|加盾)", phrase)
                    and not re.search(r"不要|不需要|不使用|不用|不能|不给|取消|关闭|去掉|没有", phrase)):
                return True
    return False


def requests_tracking(description):
    requested = None
    button = ""
    for part in re.split(r"[，,。；;！？!?\n]|(?=左键|右键)", description):
        if part.startswith(("左键", "右键")):
            button = part[:2]
        if button == "左键" or re.search(r"追踪(?:施法者|自己|自身|主人|发射者)", part):
            continue
        match = re.search(r"追踪|跟踪|制导|\bhoming\b|\btracking\b", part, re.I)
        if match:
            requested = not bool(re.search(r"不要|不用|无需|不需要|不带|不追|关闭|取消|去掉|禁止|不能|不使用", part[:match.start()] + part[match.start():match.start()+1]))
    return requested


def check_requested_mechanics(profile, description):
    ranged = profile["ranged"]
    tracking_request = requests_tracking(description)
    if tracking_request is True and (not ranged.get("enabled") or not ranged.get("tracking")):
        raise ArtError("玩家要求追踪子弹，请启用右键并设置 tracking:true。")
    if tracking_request is False and (ranged.get("tracking") or ranged.get("flight") == "homing"):
        raise ArtError("玩家要求关闭追踪，请关闭 tracking 并使用其他弹道。")
    if tracking_request is True:
        target = re.search(r"(?:追踪|跟踪)\s*(?:最近的|附近的|移动的)?(队友|友军|友方|敌人|敌方|敌军)", description)
        if target:
            expected = "ally" if target[1] in ("队友", "友军", "友方") else "enemy"
            if ranged.get("trackingTarget") != expected:
                raise ArtError(f"玩家指定了追踪目标，请设置 trackingTarget:{expected}。")
    if requests_ally_shield(description) and not any(
            effect["kind"] == "shield" and effect.get("target") == "ally"
            for effect in ranged.get("effects", [])):
        raise ArtError("玩家要求队友护盾。右键须启用，并在 ranged.effects 为 shield 设置 trigger=hit、target=ally。")
    if requests_ranged_burst(description) and (not profile["ranged"].get("enabled")
            or profile["ranged"].get("burstCount", 0) < RANGED_BURST["count"][0]):
        raise ArtError("玩家要求高速连射。请启用右键并使用远程连射参数。")
    for part in re.split(r"[。；;！？\n]|(?=左键|右键)", description):
        if part.startswith("左键"):
            key = "melee"
        elif part.startswith("右键"):
            key = "ranged"
        else:
            continue
        slot = profile.get(key, {})
        effects = {effect["kind"]: effect for effect in slot.get("effects", [])}
        for token in EFFECT_REQUEST.finditer(part):
            kind = token.group(1).lower()
            clause = re.split(r"[，,]", part[:token.start()])[-1]
            if re.search(r"不要|不需要|不使用|取消|关闭|去掉|没有", clause):
                continue
            if kind == "split":
                if key == "ranged" and (not slot.get("enabled") or slot.get("flight") != "split"):
                    raise ArtError("右键须启用，并使用 ranged.flight=split 保留玩家指定的命中分裂。")
                continue
            if not slot.get("enabled") or kind not in effects:
                raise ArtError(f"{part[:2]}须启用，并在 effects 保留玩家明确指定的 {kind}。")
            if kind == "burn":
                continue
            period = re.search(r"每\s*(\d+(?:\.\d+)?)\s*秒", clause)
            if period is not None and not math.isclose(effects[kind].get("interval", 0), float(period.group(1)), abs_tol=.001):
                raise ArtError(f"{part[:2]}的 {kind} 需要使用玩家指定的 {period.group(1)} 秒结算间隔。")


def planner_reference(atlas):
    with Image.open(io.BytesIO(atlas)) as source:
        image = source.convert("RGBA")
    cell = fox_sheet.CELL
    size, gap = cell * 2, 10
    paper = Image.new("RGB", (size * 5 + gap * 6, size + gap * 2), (246, 246, 240))
    for row in range(5):
        idle = image.crop((0, row * cell, cell, (row + 1) * cell))
        idle = idle.resize((size, size), Image.Resampling.NEAREST)
        paper.paste(idle, (gap + row * (size + gap), gap), idle.getchannel("A"))
    output = io.BytesIO()
    paper.save(output, "PNG", optimize=True)
    return output.getvalue()


def prepare_input(original, ask, progress, trace, *, resuming=False, saved=None, split_mode="available"):
    if resuming and saved and saved.get("source") == "ai":
        try:
            combat_design.check_melee_effects(saved.get("melee", {}))
            ranged = saved.get("ranged", {})
            if ranged.get("enabled"):
                combat_design.check_flight(ranged.get("flight"), split_mode, ranged.get("description"))
            elif split_mode == "requested":
                resuming = False
        except ArtError:
            resuming = False
    if resuming:
        prepared = saved or {"source": "player", "description": original}
        with trace.step("准备角色描述") as stage:
            stage["result"] = {"处理方式": "复用上次输入",
                               "后续使用的描述": prepared["description"]}
    else:
        progress("正在检查角色输入并补全描述…")
        prepared = validated_text(ask, combat_design.brief_prompt(BALANCE, split_mode, original), original,
                                  lambda data: combat_design.validate_brief(data, original, BALANCE, split_mode),
                                  trace, "AI 补全角色描述", None)
    trace.record["prepared_input"] = prepared
    trace.save()
    return prepared


# Preserve numbers literally supplied by the player while allowing other parameters to be tuned.
FIXED_PARAMETER_WORDS = {
    "dashDistance": r"dashDistance|(?:突进|冲锋|冲刺|前冲|弹射)(?:距离|[^，,。；;\d]{0,8}\d+(?:\.\d+)?\s*格)",
    "reach": r"射程|范围|距离|半径",
    "radius": r"半径|范围|宽度",
    "angle": r"角度|扇形",
    "speed": r"弹速|速度|飞行",
    "windup": r"前摇|蓄力|起手",
    "recovery": r"后摇|收招|硬直",
    "cooldown": r"冷却|间隔|频率|攻速|射速|每[隔过]?\s*[0-9]",
}


def tune_skill_values(profile, report, original):
    edits = {}
    for slot in report["失败槽位"]:
        skill = profile[slot]
        target = report["主场景"][slot]["stationary"]
        miss = target["contactRate"] < 1 or slot == "ranged" and any(
            row["contactRate"] < .6 for row in report["主场景"][slot].values())
        if slot == "melee" and skill["action"] == "dash" and target["contactRate"] == 0:
            distance = skill.get("dashDistance", DASH_DISTANCE[-1])
            candidates = {"dashDistance": (min(target["distance"] * .5, distance * .7), DASH_DISTANCE)}
        elif slot == "melee" and miss:
            candidates = {"reach": (skill["reach"] * 1.2, MELEE["reach"])}
            if skill["shape"] == "sector":
                candidates["angle"] = (skill["angle"] + 15, MELEE["angle"])
            elif skill["shape"] == "thrust":
                candidates["radius"] = (skill["radius"] * 1.2, MELEE["radius"])
        elif slot == "ranged" and miss:
            candidates = {"radius": (skill["radius"] * 1.25, RANGED["radius"]),
                          "speed": (skill["speed"] * 1.1, RANGED["speed"])}
        else:
            duration = sum(skill[k] for k in ("windup", "active", "recovery"))
            duration += max(0, skill.get("burstCount", 1) - 1) * skill.get("burstInterval", 0)
            timing = ("cooldown",) if skill["cooldown"] > duration else ("windup", "recovery")
            candidates = {name: (skill[name] * .85, COMMON[name]) for name in timing}
        changes = {}
        for name, (value, (low, high)) in candidates.items():
            words = FIXED_PARAMETER_WORDS[name]
            if name == "dashDistance" and re.search(r"(?:突进|冲锋|冲刺|前冲|弹射)[^，,。；;\d]{0,8}\d+(?:\.\d+)?\s*格", original):
                continue
            if re.search(rf"(?:{words})[^，,。；;\d]{{0,12}}\d|\d[^，,。；;]{{0,10}}(?:{words})", original, re.IGNORECASE):
                continue
            value = round(min(high, max(low, value)), 3)
            if value != skill.get(name, DASH_DISTANCE[-1]):
                changes[name] = value
        if changes:
            edits[slot] = changes
    return edits


def generate(description, ask, draw, base, progress, trace, draw_error=ArtError, *, tags=None, saved_input=None,
             allow_auto_split=True, saved_plan=None):
    original = description
    allow_saved_split = saved_plan is not None and saved_plan["ranged"].get("flight") == "split"
    split_mode = combat_design.ranged_split_request(original) or ("available" if allow_auto_split or allow_saved_split else "limited")
    prepared = prepare_input(original, ask, progress, trace, resuming=tags is not None,
                             saved=saved_input, split_mode=split_mode)
    description = prepared["description"]
    if tags is None:
        progress("正在确定角色战斗定位与输出风格…")
        if prepared.get("tags"):
            tags = prepared["tags"]
            with trace.step("采用补全描述的战斗标签") as stage:
                stage["result"] = tags
        else:
            tags = validated_text(ask, combat_design.tag_prompt(BALANCE), description,
                                  lambda reply: combat_design.validate_tags(reply, BALANCE), trace, "AI 选择角色标签", None)
    subject = prepared.get("subject") or {}
    atlas, character_reference = base(prepared.get("appearance", description), subject)
    progress("正在按角色图设计攻击动作与数值…")
    skill_prompt = (plan_prompt(tags, split_mode) + "\n参考图从左至右为同一角色的下、右下、右、右上、上五向待机姿态。"
                    "玩家指定 burn、pulse 或 moving 时，放入对应按键的 effects。")
    skill_prompt += "\n" + combat_design.subject_contract(subject)
    if requests_ally_shield(original) or prepared.get("ranged", {}).get("shieldTarget") == "ally":
        skill_prompt += "\n右键须命中队友时套盾。ranged.effects 中的 shield 必须使用 trigger=hit、target=ally。"
    if prepared["source"] == "ai":
        if prepared.get("mode") == "described" or requests_ranged_burst(original):
            skill_prompt += ("\n玩家原话优先于 AI 补充。严格保留原话指定的按键开关、攻击动作、机制、节奏和数值。"
                             "AI 补充只用于玩家未指定的细节，以定稿角色图为准。")
        else:
            skill_prompt += ("\n当前使用已校验的角色简报。按简报启用或关闭左右键，并保留指定的出招、弹道及附加机制。")
        skill_prompt += "将简报中的个性区域或状态特效质感整理到对应技能的 art 字段。"

    if requests_ranged_burst(original):
        skill_prompt += ("\n玩家明确要求高速连射，右键需要实际发射多枚投射物。使用 burstCount 和 burstInterval，"
                         "用连续发射与短促后坐描述动作。玩家要求单发低伤时，降低每发 damage。")

    skill_prompt += "\n" + combat_design.MELEE_EFFECT_RULE + "若原话要求近战爆炸，保留动作和伤害范围，改用冲击震波或裂地波纹，且文案中不出现爆炸类字眼。"
    def validate_skills(reply):
        profile = validate_plan(reply, tags, original, split_mode)
        check_requested_mechanics(profile, original)
        combat_design.check_brief_skills(profile, prepared)
        for slot in ("melee", "ranged"):
            skill = profile[slot]
            combat_design.check_subject_text(subject, *(skill.get(field) for field in ("name", "origin", "motion", "effect")),
                                             skill.get("art", {}).get("description"))
        return profile

    if saved_plan is not None:
        with trace.step("复用已校验的技能方案") as stage:
            profile = validate_skills(saved_plan)
            stage["result"] = profile
    else:
        profile = validated_text(ask, skill_prompt, description, validate_skills, trace,
                                 "AI 设计攻击动作与技能", planner_reference(atlas))

    # Free rooms retain requested values without balance rejection or automatic tuning.
    with trace.step("标签建议与实战采用值") as stage:
        stage["result"] = combat_design.audit(profile, BALANCE, FOX_DPS)
        stage["result"]["方案校验调整"] = profile.pop("validationNotes", [])
    action_reference = fox_sheet.attack_reference(character_reference) if any(
        profile[slot]["enabled"] for slot in ("melee", "ranged")) else None
    for key, label in (("melee", "近战"), ("ranged", "远程")):
        skill = profile[key]
        if not skill["enabled"]:
            with trace.step(f"停用{label}") as stage:
                stage["result"] = {"enabled": False}
            continue
        prompt = draw_prompt(skill, key) + "\n" + combat_design.subject_contract(subject)
        melee = key == "melee"
        for attempt in range(2):
            progress(f"正在绘制{label}「{skill['name']}」的动作和特效…")
            raw = draw(prompt, action_reference, key, f"绘制{label}动作与特效")
            try:
                with trace.step(f"切图并检查{label}动作") as stage:
                    cells, missing = fox_sheet.slice_sheet(raw, fit_canvas=True, attack=True, recover_effects=True)
                    if missing:
                        stage["result"] = {"保留": "已通过的动作帧和特效", "待补绘": list(missing.values())}
                        trace.image(stage, "已通过的动作与特效（待补绘格留空）", fox_sheet.pack_sheet(cells))
                break
            except ArtError as error:
                if attempt:
                    raise
                prompt += f"\n修正上一张图的问题（{error}）。缩小过于靠边的角色和配件，格与格之间留明显空隙。"
        if missing:
            progress(f"正在补绘{label}「{skill['name']}」缺少的特效…")
            reference, columns, rows = fox_sheet.effect_reference(missing)
            repair = draw(effect_repair_prompt(skill, key, missing, columns, rows), reference, key,
                          f"补绘{label}特效", reference_label="待补绘的特效占位图")
            with trace.step(f"合并补绘的{label}特效"):
                fox_sheet.fill_effect_cells(cells, missing, repair, columns, rows)
        with trace.step(f"打包{label}五向动作与特效") as stage:
            sheet = fox_sheet.pack_sheet(cells)
            if len(sheet) > 128 * 1024:
                raise ArtError("技能图集超过联机传输上限。")
            trace.image(stage, "五向动作与特效", sheet)
            stage["preview"] = key
        if skill.get("placement") == "ground":
            progress(f"正在核对「{skill['name']}」的地面锚点…")
            with trace.step("对照落地帧、命中中心与特效中心") as stage:
                # Older readers expect five anchors. Ground releases use the physics position.
                skill["anchors"] = [{"x":.5, "y":0}] * 5
                stage["groundImpact"] = ground_review(atlas, sheet, skill)
                stage["result"] = {"锚点来源":"房主确认的地面位置，突进结束后采样",
                                   "对齐项":["落地帧基线", "命中判定中心", "主特效及释放区域中心"],
                                   "释放列":skill["eventFrame"] + 1, "朝向":"五向源图、三向镜像",
                                   "落地帧相对待机的基线校准（像素）":stage["groundImpact"]["pivotAdjustments"]}
                trace.image(stage, "落地动作与五向贴地图集", sheet)
        else:
            progress(f"正在定位「{skill['name']}」的释放点…")
            reference = release_reference(sheet, skill["eventFrame"])
            validate_anchor = (lambda data: resolve_melee_anchors(data, sheet, skill["eventFrame"])) if melee else checked_anchors
            skill["anchors"] = validated_text(ask, anchors_prompt(skill, melee=melee), "请定位这五帧的攻击起点。",
                                               validate_anchor, trace, f"AI 定位{label}释放点", reference)
        skill["sheet"] = base64.b64encode(sheet).decode("ascii")
        if skill.get("art"):
            art = skill.pop("art")
            progress(f"正在绘制{label}的个性特效…")
            try:
                raw = draw(combat_design.art_prompt(art, melee=key == "melee"),
                           combat_design.art_reference(melee=key == "melee"), "overlay",
                           f"绘制{label}的四帧个性特效", reference_label="四格特效参考")
                with trace.step(f"切图并检查{label}的四帧个性特效") as stage:
                    packed = combat_design.normalize_art(raw, melee=key == "melee")
                    if len(packed) > 24 * 1024:
                        raise ArtError("个性特效图集超过大小上限。")
                    if len(packed) * 2 + len(atlas) + 2 * sum(len(profile[k].get("sheet", ""))
                            for k in ("melee", "ranged")) > 380 * 1024:
                        raise ArtError("形态传输空间不足，采用共享特效。")
                    icon = Path(__file__).resolve().parents[1] / "Assets" / "Resources" / "FormVfx" / (art["kind"] + ".png")
                    trace.image(stage, "共享识别素材", icon.read_bytes())
                    trace.image(stage, "可用的四帧透明特效", packed)
                    area = next((item for item in skill["effects"] if item["kind"] == art["kind"]), {})
                    stage["overlay"] = {"kind":art["kind"], "label":combat_design.VISUAL[art["kind"]],
                                        "radius":area.get("radius", 0), "duration":area.get("duration", 0)}
                    skill["artKind"] = art["kind"]
                    skill["artSheet"] = base64.b64encode(packed).decode("ascii")
            except (ArtError, OSError, ValueError, draw_error) as error:
                with trace.step(f"{label}采用共享特效") as stage:
                    stage["result"] = {"原因":str(error), "共享素材":combat_design.VISUAL[art["kind"]]}

    with trace.step("打包形态并检查联机大小") as stage:
        try:
            png = embed(atlas, profile)
        except ArtError:
            # Primary gameplay artwork takes precedence over optional overlay images in the room transfer.
            omitted = []
            for slot in ("melee", "ranged"):
                if profile[slot].pop("artSheet", None):
                    omitted.append(profile[slot].pop("artKind"))
            if not omitted:
                raise
            png = embed(atlas, profile)
            stage["result"] = {"超出联机体积时采用共享素材":omitted}
        stage.setdefault("result", {}).update({key: {field: value for field, value in profile[key].items()
                                                             if field not in ("sheet", "artSheet")}
                                             for key in ("melee", "ranged")})
        for slot in ("melee", "ranged"):
            stage["result"][slot].pop("artSheet", None)
        stage["result"]["标签"] = tags
        stage["result"]["角色数值"] = {key: profile[key] for key in ("health", "move")}
        stage["result"]["bytes"] = len(png)
        return png
