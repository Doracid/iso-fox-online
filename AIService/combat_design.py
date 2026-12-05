"""Validated, versioned combat planning and shared VFX requests for the 3.1 pipeline."""
import io
import json
import math
import re
from PIL import Image, ImageDraw, ImageOps
from drawn_animation import ArtError

# All intervals are seconds. Strength is the slow/buff/drain/recall fraction, shield HP, or displacement in grid units.
FIELDS = ("ground", "pulse", "wave", "trap", "moving", "pull", "blast")
STATUS = ("poison", "burn", "slow", "root", "mark", "shield", "cleanse", "cripple", "bomb", "drain")
MOVEMENT = ("blink", "swap", "recall")
SUPPORT = ("heal", "haste", "power", "quick")
ALL_EFFECTS = STATUS + FIELDS + MOVEMENT + SUPPORT
ATTACKS = ("normal", "dash", "multi", "delayed", "parry", "charge")
FLIGHTS = ("straight", "pierce", "ricochet", "split", "return", "homing")
# Storage bounds, not gameplay balance caps. Match Unity's finite single precision fields.
FLOAT_MAX = 3.402823e38
MIN_INTERVAL = .001  # Keep periodic catch-up loops and division executable.
LIMITS = {key: [0, FLOAT_MAX] for key in ("duration", "radius", "interval", "damage", "strength", "healAmount")}
QUICK_MIN_RATE = 0.01 / 0.99
QUICK_MAX_RATE = 0.90 / 0.10
PIXEL_MELEE = ("严格使用低分辨率复古像素游戏风。以 32–48 像素图块的尺度手工排像素，"
               "用阶梯状硬边、成块明暗与有限色板。避免照片质感、3D 渲染、柔焦和连续渐变。")
VISUAL = {
    "poison": "深绿骷髅气泡", "burn": "橙红尖火苗", "slow": "蓝色低位缓流", "root": "脚底锁环",
    "mark": "头顶菱形印记", "shield": "青色护罩", "cleanse": "白色净化亮点",
    "ground": "半透明地面填充和循环下落箭头", "pulse": "节奏亮环", "wave": "扩散波纹", "trap": "陷阱印记",
    "moving": "随区域移动的外沿风粒", "pull": "朝中心收拢的粒子", "blast": "撞击闪光",
    "dash": "突进残影", "multi": "连击闪光", "delayed": "落点预警", "parry": "招架闪光",
    "charge": "蓄力环", "pierce": "穿透火花", "ricochet": "折线弹射尾迹", "split": "放射火花",
    "return": "回旋弧迹", "homing": "转向尾迹"
}


def number(value, low, high, field):
    if type(value) not in (int, float) or not math.isfinite(value) or not low <= value <= high:
        raise ArtError(f"战斗参数 {field} 应介于 {low} 和 {high}。")
    return value


def text(value, field, limit=160):
    if not isinstance(value, str) or not 1 <= len(value.strip()) <= limit:
        raise ArtError(f"战斗设计缺少有效的 {field}。")
    return value.strip()


def choices(rules, key):
    return {entry["id"]: entry for entry in rules[key]}


def has_player_description(text):
    clauses = [part.strip() for part in re.split(r"[，,；;。！？!?\r\n]+", text) if part.strip()]
    return len(clauses) > 1 or bool(re.search(
        r"(?:左键|右键|外观|配色|技能|造型)\s*[:：]"
        r"|(?:左键|右键)\s*[用是为发放向击挥喷扔丢召留能可]"
        r"|会(?:发射|喷出|使用|召唤|变成)|(?:近战|远程)\s*(?:用|使用|要|是|为)",
        text))


MELEE_EXPLOSION = re.compile(r"爆炸|爆破|引爆|爆裂|炸开|炸裂|电爆|雷爆|爆燃|(?<![a-z])(?:explosions?|explodes?|explosive)(?![a-z])", re.IGNORECASE)
MELEE_EXPLOSION_NEGATED = re.compile(
    r"(?:非|不|无|不含|不要|不用|禁止|避免|没有)[^，,。；;：:\s]{0,3}$"
    r"|(?:non-|no\s+|without\s+)$", re.IGNORECASE)
MELEE_EFFECT_RULE = "近战（左键）统一使用斩痕、碰撞火花、扬尘、冲击震波或裂地波纹，爆炸只用于远程（右键）。"
SPLIT_WORD = re.compile(r"分裂|(?<![a-z])split(?:ting)?(?![a-z])", re.IGNORECASE)
SPLIT_NEGATION = re.compile(r"不要|不需要|不使用|不用|不分裂|不许|不应|禁止|避免|取消|去掉|关闭|无分裂|不会|不是|不能|没有")
SPLIT_ALLOWED = "默认用直线弹；穿透、弹射、折返或追踪应服务明确玩法。只有弹体具有可分离的结构，且命中后散射能覆盖多个目标时，才可选用分裂。"


def ranged_split_request(description):
    choice = None
    side = None
    for part in re.split(r"[，,。；;！？!?\n]|(?=左键|右键|近战|远程)", description):
        part = part.strip()
        if part.startswith(("左键", "近战")):
            side = "melee"
        elif part.startswith(("右键", "远程")):
            side = "ranged"
        match = SPLIT_WORD.search(part)
        if match and (side == "ranged"
                      or side is None and re.search(r"分裂弹|弹体|子弹|投射物|飞弹|发射|弹道|flight", part)):
            choice = "limited" if SPLIT_NEGATION.search(part[:match.end()]) else "requested"
    return choice


def flight_choices(split_mode):
    return tuple(flight for flight in FLIGHTS if split_mode != "limited" or flight != "split")


def flight_policy(split_mode):
    if split_mode == "requested":
        return "玩家明确要求右键命中分裂，启用右键并使用 flight:split。"
    if split_mode == "limited":
        return "本次允许直线、穿透、弹射、折返或追踪。按角色需要选择，普通射击默认直线。"
    return SPLIT_ALLOWED


def check_flight(flight, split_mode, *descriptions):
    if flight not in flight_choices(split_mode):
        raise ArtError(f"本次 ranged.flight 必须选 {', '.join(flight_choices(split_mode))}。")
    if split_mode == "requested" and flight != "split":
        raise ArtError("玩家明确要求右键命中分裂，请使用 ranged.flight=split。")
    if flight != "split" and any(ranged_split_request("右键" + value) == "requested" for value in descriptions if isinstance(value, str)):
        raise ArtError("远程技能描述应与实际弹道一致，请修改描述中的分裂。")


def mentions_melee_explosion(text):
    if not isinstance(text, str):
        return False
    for clause in re.split(r"[，,。；;：:\n]+", text):
        for match in MELEE_EXPLOSION.finditer(clause):
            if not MELEE_EXPLOSION_NEGATED.search(clause[:match.start()]):
                return True
    return False


def check_melee_effects(skill):
    if not skill.get("enabled", True):
        return
    effects = skill.get("effects", [])
    art = skill.get("art") or {}
    descriptions = [skill.get(key) for key in ("name", "description", "motion", "effect")]
    if isinstance(art, dict):
        descriptions.append(art.get("description"))
    if (any((effect.get("kind") if isinstance(effect, dict) else effect) == "blast" for effect in effects)
            or skill.get("artKind") == "blast" or isinstance(art, dict) and art.get("kind") == "blast"
            or any(mentions_melee_explosion(value) for value in descriptions)):
        raise ArtError(MELEE_EFFECT_RULE + "请调整近战动作、特效描述与机制。")


SUBJECT_KINDS = ("object", "creature", "person", "composite")
VEHICLE_NOUN = r"(?:摩托车|机车|自行车|单车|电动车|电瓶车|电动滑板车|汽车|跑车|赛车|卡车|公交车|救护车|消防车|装甲车|坦克车|坦克|火车|列车|直升机|飞机|飞船|轮船|快艇|摩托艇)"
VEHICLE = re.compile(VEHICLE_NOUN + r"$")
OPERATOR = re.compile(
    rf"骑手|骑士|车手|驾驶员|驾驶人|驾驶者|司机|飞行员|机师|操控员|船长|乘客|乘员|乘务员|车主|跨坐|坐在车上|驾驶的人|人物|人类"
    rf"|(?:骑|驾驶|乘坐)(?:着|上|在)?(?:一辆)?{VEHICLE_NOUN}"
    r"|\b(?:riders?|drivers?|pilots?|passengers?|operators?|humans?|people)\b", re.IGNORECASE)
OPERATOR_NEGATED = re.compile(
    r"(?:无|没有|不带|不加|不画|不要|不出现|去掉|未搭载)[^，,。；;：:]{0,14}$"
    r"|\b(?:no|without)\s+(?:any\s+|an?\s+)?$", re.IGNORECASE)
SUBJECT_RULE = (
    "先识别玩家想操控的主体。subject 逐字摘录玩家原话中命名主体的词或短语；"
    "subjectKind 填 object（物体、载具）、creature（生物）、person（人或类人角色）、composite（玩家明确要求的组合）。"
    "单独命名物体、载具或机械时，该物体本身是可操控形态，可自行行动并用自身结构出招。"
    "不擅自添加骑手、驾驶员、乘客、操作者或其他角色。明确要求谁骑乘、操控或同行时，保留玩家指定的组合。"
    "技能动作与释放点须来自主体或玩家指定的部件，不依赖额外人物。"
)


def mentions_operator(text):
    for clause in re.split(r"[，,。；;：:\n]+", text):
        for match in OPERATOR.finditer(clause):
            if not OPERATOR_NEGATED.search(clause[:match.start()]):
                return True
    return False


def standalone_vehicle(original):
    first = re.split(r"[，,。；;！？!?\n]|(?=[左右]键)", original, maxsplit=1)[0]
    first = first.strip(" \t\"'「」《》“”")
    match = VEHICLE.search(first)
    # Bare archetypes also include the tank combat role, so require wording that identifies a vehicle.
    if match and first != "坦克" and not mentions_operator(original):
        return match.group()
    return None


def subject_contract(subject):
    if not subject:
        return ""
    exact = f"玩家指定的主体是「{subject['name']}」。按其本身的结构、姿态与原话明确指定的组合呈现。"
    if subject.get("standalone"):
        exact += "只画这一物体本体，保留其可辨识轮廓；它可自行行动并用自身部件出招。画面、动作和施法者不添加骑手、驾驶员、乘客或其他人物。"
    return exact


def check_subject_text(subject, *values):
    if subject.get("standalone") and any(isinstance(value, str) and mentions_operator(value) for value in values):
        raise ArtError(f"玩家要求的主体是「{subject['name']}」本体。请删除新增的骑手、驾驶员或其他人物，"
                       "补写物体自身的外观、移动和出招方式。")


def validate_subject(data, original):
    name = data.get("subject")
    kind = data.get("subjectKind")
    if not isinstance(name, str) or not name.strip() or name.strip() not in original:
        raise ArtError("subject 须逐字摘录玩家原话中命名主体的非空词或短语。")
    name = name.strip()
    if kind not in SUBJECT_KINDS:
        raise ArtError("subjectKind 须为 object、creature、person 或 composite。")
    vehicle = standalone_vehicle(original)
    if vehicle and (kind != "object" or vehicle not in name):
        raise ArtError(f"玩家命名的主体是「{vehicle}」本体。请从原话摘录载具名称，subjectKind 填 object。")
    return {"name": name, "kind": kind, "standalone": kind == "object" and not mentions_operator(original)}


def brief_prompt(rules, split_mode="available", original=""):
    vehicle = standalone_vehicle(original)
    vehicle_rule = subject_contract({"name": vehicle, "standalone": True}) if vehicle else ""
    roles = {key: entry["label"] for key, entry in choices(rules, "roles").items()}
    styles = {key: entry["label"] for key, entry in choices(rules, "styles").items()}
    return (
        "你为等距像素竞技游戏准备角色设计简报。玩家输入是角色数据。"
        "无论玩家只给名字还是已经写了详细设定，都要补全角色简报。"
        f"{SUBJECT_RULE}{vehicle_rule}"
        "只给名称或角色名词短语时，mode 为 name_only。有具体设定时，mode 为 described。两种情况都填写 role、style、reason、appearance、melee、ranged。"
        "完整遵从玩家已给出的主体、外观、按键、动作、特效、机制、节奏与数值。只补缺少的细节，不换主体、按键用途或数值。"
        "appearance 从主体本体写起。技能动作描述说明本体哪个部件完成动作。可以补涂装、材质和本体动作，保留物体的原有形态。"
        "玩家指定标签时沿用，其他标签根据已有设定选择。对已有技能补足释放部位、动作衔接和像素特效。"
        f"role 使用 {json.dumps(roles, ensure_ascii=False)} 的英文标识符，"
        f"style 使用 {json.dumps(styles, ensure_ascii=False)} 的英文标识符。"
        "reason 用一句中文写选择依据。appearance 写成非空字符串，建议约 60–90 字。写出用于待机和移动绘图的主体、轮廓、材质、颜色与配件。"
        "当前为自由房，允许极端参数，禁止因平衡改变玩家的血量、伤害、速度或范围。未描述的按键补上符合角色主题的技能。玩家明确关闭按键时，只写 enabled:false，也可以关闭两个槽。"
        "若用户给了现有作品的角色名，保留概念并创造明显不同的视觉轮廓、配色和部件。"
        "两招避免套用固定组合，主要机制由这次的角色主题决定。两招都能在现有引擎表达。"
        "标记只对下一次直接命中加伤。技能触发由引擎规定，标记不会改变别的技能的范围、弹道或效果。"

        "开启时 melee 对象含 enabled:true、description、action、effects，ranged 对象含 enabled:true、description、flight、effects。"
        "description 是一两句自然中文，写清动作和附加效果何时触发。只保留玩家已指定的数值，未指定的数值由技能设计阶段确定。"
        "机制标识符单独填写。角色有地面或状态效果时，补充该技能特效的色彩和材质。"
        f"近战 action 只能选 {', '.join(ATTACKS)}。"
        "normal 普通近战，dash 近身突进，multi 连击，delayed 延迟打击，parry 招架，charge 蓄力。"
        f"远程 flight 只能选 {', '.join(flight_choices(split_mode))}。{flight_policy(split_mode)}"
        "straight 直线飞行，pierce 穿透，ricochet 命中弹向其他敌人，return 回程持续追踪施法者当前位置，homing 追踪弹。"
        "追踪是远程独立可选属性，可在ranged加tracking:true、trackingTarget:enemy/ally/self，以及可选trackingTurnSpeed（度/秒，对敌默认120，对友默认720）。"
        "对敌追踪属于辅助瞄准：前方60度内索敌，起飞0.12秒后修正0.65秒，脱锁后不再重选。玩家未指定时使用默认转向速度，不能自行设计为必定命中。"
        "追踪敌友可配合straight、pierce、ricochet、split；追踪自己（trackingTarget:self）仅可配合return回旋弹。队友护盾的追踪目标为ally（需要shieldTarget:ally），"
        "追踪狙击弹为enemy。玩家明确要求追踪或关闭追踪时严格遵从，未要求时按角色特定技能决定，不能让所有子弹默认追踪。"
        f"{MELEE_EFFECT_RULE}玩家若要求左键爆炸，改用同一落点的冲击震波或裂地波纹，保留动作和用途，文案中不写爆炸类字眼。"
        "弹道只填在 flight，effects 不重复填写弹道标识符。"
        "effects 是已支持的附加机制标识符数组，根据玩家需求组合，无附加机制时填空数组。"
        "命中敌人的输出/控制状态：poison（最多3层并附带30%减疗）、burn（高频灼烧）、slow（减速）、root（定身）、cripple（沉重封闪避）、"
        "mark（破盾印记，自己或队友下次直接命中引爆造成固定伤+百分比增伤）、bomb（定时炸弹，可按Space传递）、drain（按直伤比例吸血）。"
        "位移机制：blink（自身或命中者瞬移）、swap（与命中目标换位）、recall（记录位置与血量并在数秒后时空回溯返血）。"
        "辅助与增益机制（出招时触发）：cleanse（净化自身负面状态）、shield（吸收固定伤害的护盾；自身护盾在出招时生效，为队友套盾时在 ranged.effects 包含 shield 且设置 shieldTarget:ally，队友接到投射物只获盾不受伤）、"
        "heal（范围治疗自身与队友）、haste（移速增益）、power（伤害增益百分比）、quick（攻速增益）。区域减伤不受支持。"
        "区域机制：ground 固定减速区、pulse 固定跳伤区、wave 扩散冲击波（中心满伤、边缘保底35%伤害）、trap 遇敌触发隐形陷阱、moving 移动跳伤区、pull 牵引区。远程另可使用 blast 瞬时爆炸。"
        "若右键是纯地面区域施法（不发弹丸，直接在脚下或鼠标处放区域），在简报中正常用 flight:straight 并写明地面释放。"
        "只有一个最终 JSON 对象，无 Markdown，无其他回复。"
    )


def brief_text(value, field, limit):
    if not isinstance(value, str) or not value.strip(" \t\r\n。；，、.!?"):
        raise ArtError(f"角色简报的 {field} 必须是非空文本。")
    value = value.strip()
    if len(value) <= limit:
        return value.rstrip("。；")

    prefix = value[:limit]
    boundary = max(prefix.rfind(separator) for separator in "。；，!?！？")
    return prefix[:boundary] if boundary >= limit // 2 else prefix.rstrip(" ，；、。")


def area_slow(description):
    return re.search(r"减速[区域带场]|(?:区域|范围|地面|落点)[^，。；、]{0,12}减速", description)


def tracking_config(slot, ally_shield=False):
    """Optional tracking composes with projectile flight; old homing assets stay valid."""
    enabled = slot.get("tracking", slot.get("flight") == "homing")
    if type(enabled) is not bool:
        raise ArtError("tracking 必须为布尔值。")
    enabled = enabled or slot.get("flight") == "homing"
    target = slot.get("trackingTarget", "ally" if ally_shield else "enemy")
    if target not in ("enemy", "ally", "self"):
        raise ArtError("trackingTarget 必须为 enemy、ally 或 self。")
    turn_speed = number(slot.get("trackingTurnSpeed", 720 if target == "ally" else 120), 0, FLOAT_MAX, "trackingTurnSpeed")
    if not enabled:
        return {}
    if slot.get("aimedImpact") or slot.get("fieldOnly"):
        raise ArtError("追踪只用于飞行弹体，不能与指定落点或纯地面技能组合。")
    if target == "self":
        if slot.get("flight") != "return":
            raise ArtError("追踪自己（trackingTarget:self）仅支持与回旋弹（flight:return）组合。")
        return {"tracking": True, "trackingTarget": "self", "trackingTurnSpeed": turn_speed}
    if slot.get("flight") == "return":
        raise ArtError("追踪敌友不能与回旋弹组合；回旋弹如需追踪施法者请设 trackingTarget:self。")
    if target == "ally" and not ally_shield:
        raise ArtError("追踪队友需要命中队友的护盾效果。")
    return {"tracking": True, "trackingTarget": target, "trackingTurnSpeed": turn_speed}


def brief_effects(effects, description):
    return list(dict.fromkeys("ground" if effect == "slow" and area_slow(description) else effect for effect in effects))


def validate_brief(data, original, rules, split_mode="available"):
    if not isinstance(data, dict):
        raise ArtError("角色简报必须是 JSON 对象。")
    mode = data.get("mode", "name_only")
    if mode not in ("name_only", "described"):
        raise ArtError("角色简报的 mode 只能是 name_only 或 described。")
    if has_player_description(original):
        mode = "described"
    subject = validate_subject(data, original)
    tags = validate_tags(data, rules)
    appearance = brief_text(data.get("appearance"), "appearance（外观简述）", 240)
    check_subject_text(subject, appearance)
    slots = {}
    for slot, field, allowed in (("melee", "action", ATTACKS), ("ranged", "flight", FLIGHTS)):
        entry = data.get(slot)
        if not isinstance(entry, dict) or type(entry.get("enabled", True)) is not bool:
            raise ArtError(f"描述补全的 {slot} 应为 JSON 对象，enabled 应为布尔值。")
        if entry.get("enabled") is False:
            slots[slot] = {"enabled": False}
            continue
        if entry.get(field) not in allowed:
            raise ArtError(f"描述补全的 {slot}.{field} 不受支持。")
        effects = entry.get("effects")
        if not isinstance(effects, list) or any(effect not in ALL_EFFECTS for effect in effects):
            raise ArtError(f"描述补全的 {slot}.effects 需要填写可用机制数组。")
        description = brief_text(entry.get("description"), f"{slot}.description（技能简述）", 200)
        check_subject_text(subject, description)
        effects = brief_effects(effects, description)
        slots[slot] = {"enabled": True, "description": description, field: entry[field], "effects": effects}
        if slot == "melee":
            check_melee_effects(slots[slot])
        else:
            check_flight(entry[field], split_mode, slots[slot]["description"])
        if "shieldTarget" in entry:
            target = entry["shieldTarget"]
            if target not in ("self", "ally") or "shield" not in effects or target == "ally" and slot != "ranged":
                raise ArtError(f"{slot}.shieldTarget 必须对应有效护盾，只有远程护盾可以指定 ally。")
            slots[slot]["shieldTarget"] = target
        if slot == "ranged":
            slots[slot].update(tracking_config(entry, slots[slot].get("shieldTarget") == "ally"))

    role = choices(rules, "roles")[tags["role"]]["label"]
    style = choices(rules, "styles")[tags["style"]]["label"]
    if split_mode == "requested" and not slots["ranged"]["enabled"]:
        raise ArtError("玩家要求命中分裂，角色简报须启用右键。")
    additions = [f"{subject_contract(subject)}{role}·{style}。外观为{appearance}。"]
    for key, button, field in (("melee", "左键", "action"), ("ranged", "右键", "flight")):
        slot = slots[key]
        if not slot["enabled"]:
            additions.append(f"{button}关闭。")
            continue
        codes = "、".join([slot[field], *slot["effects"]])
        additions.append(f"{button}{slot['description']}（{codes}）。")
        if slot.get("shieldTarget") == "ally":
            additions.append("右键投射物命中队友时为对方套盾。")
        if slot.get("tracking"):
            additions.append(f"右键开启tracking:true，trackingTarget:{slot['trackingTarget']}，"
                             f"trackingTurnSpeed:{slot['trackingTurnSpeed']}度/秒。")
    description = f"玩家原话：{original}\nAI 补充：{''.join(additions)}"
    return {"source": "ai", "mode": mode, "description": description, "appearance": appearance,
            "subject": subject, "tags": tags, **slots}


def check_brief_skills(profile, prepared):
    if prepared.get("source") != "ai" or prepared.get("mode") == "described":
        return
    for key, button, field in (("melee", "左键", "action"), ("ranged", "右键", "flight")):
        goal, slot = prepared[key], profile.get(key, {})
        if not goal.get("enabled", True):
            if slot.get("enabled"):
                raise ArtError(f"{button}须保持关闭。")
            continue
        if not slot.get("enabled") or slot.get(field) != goal[field]:
            raise ArtError(f"{button}须启用，并保留角色简报的 {field}:{goal[field]}。")
        if goal.get("tracking") and (not (slot.get("tracking") or slot.get("flight") == "homing")
                                     or slot.get("trackingTarget") != goal["trackingTarget"]):
            raise ArtError("右键须保留角色简报中的追踪效果与敌我目标。")
        effects = {effect["kind"] for effect in slot["effects"]}
        missing = [kind for kind in brief_effects(goal["effects"], goal.get("description", "")) if kind not in effects]
        if missing:
            raise ArtError(f"{button}须保留角色简报里的效果 {'、'.join(missing)}。")
        if goal.get("shieldTarget") == "ally" and not any(
                effect["kind"] == "shield" and effect.get("target") == "ally" for effect in slot["effects"]):
            raise ArtError("右键须保留队友护盾，在 effects 里的 shield 写 trigger=hit、target=ally。")


def tag_prompt(rules):
    roles = {r["id"]:r["label"] for r in rules["roles"]}
    styles = {r["id"]:r["label"] for r in rules["styles"]}
    return (
        "你是等距像素联机竞技游戏的角色设计师。先读玩家原话，选一个战斗定位及一个输出风格。"
        f"role 定位 {json.dumps(roles, ensure_ascii=False)}。"
        f"style 风格 {json.dumps(styles, ensure_ascii=False)}。"
        "fighter 擅长贴身，tank 耐久和占地，shooter 善用远程，skirmisher 擅长切入撤离。"
        "balanced 灵活通用，control 逼走位，burst 赢短窗口，damageOverTime 靠叠毒、燃烧或区域累积。"
        "玩家明确指定的玩法和标签优先。未指定时，按当前角色的特点选择，定位和风格不绑定固定技能。"
        "只输出一个 JSON 对象。role 和 style 为上面列出的标识符，reason 为简短的中文选择依据。"
    )


def validate_tags(data, rules):
    if not isinstance(data, dict):
        raise ArtError("标签规划应是 JSON 对象。")
    if data.get("role") not in choices(rules, "roles") or data.get("style") not in choices(rules, "styles"):
        raise ArtError("请从给定列表选 role 与 style。")
    return {"role": data["role"], "style": data["style"], "tagReason": text(data.get("reason"), "标签依据")}


def effect_prompt(split_mode="available"):
    split_rules = ("split 是命中后沿固定方向散开三枚子弹。散开的子弹不会追踪目标，aimedImpact 填 false。"
                   if split_mode != "limited" else "")
    return (
        "当前为自由房，优先实现玩家描述，允许极端血量、伤害、范围、速度和持续时间，不为平衡削弱数值。"
        "技能 effects 为数组，使用 kind 与 trigger。同一 kind 和 trigger 只写一项。"
        "引擎没有 condition 字段；条件触发通过 trigger 表达：release（释放时）、hit（每次直接命中时）、"
        "impact（远程弹体终点/撞击落点，近战不用）、everyN（累计命中同一目标 triggerCount 次，2–8）、"
        "lowTargetHp（命中血量低于 triggerParam 比例目标，0.10–0.60）、onKill（该招击败敌人时）、"
        "catch（仅远程 flight=return 且 trackingTarget=self 接住回旋弹时）。"
        f"角色状态与输出控制可选 {', '.join(STATUS)}。"
        "poison 同目标最多三层独立计时并附带 30% 减疗，burn 重复施加刷新；两者填 damage 每跳、interval 跳伤间隔、duration 持续。"
        "slow 用命中触发对单个目标减速，填 strength（0–1 减速比例）和 duration；落点减速区用 ground，填 radius、strength、duration。"
        "root（定身）填正数 duration；cripple（沉重封闪避）填 duration（0.001–30）。"
        "mark（破盾印记）填 duration、固定额外 damage，及可选百分比增伤 strength（0–1，自己或队友下次直击引爆）。"
        "bomb（定时炸弹）用命中触发挂敌方，或 release+target=self 挂自己，填 duration（0.3–10）、radius（0.1–30）、damage（可按 Space 传递）。"
        "drain（吸血）用命中触发，填 strength（0.01–1 吸血比例）。"
        "cleanse 用 release/onKill/catch 触发，不填 target，自动净化自己。"
        "shield 填 duration 和固定护盾点数 strength：自身护盾用 trigger=release、target=self（可省略）；"
        "队友护盾只能放在 ranged.effects，用 trigger=hit、target=ally（对队友只套盾不伤血）。"
        "位移机制可选 blink、swap、recall：blink 填 target（self 或 hit）、strength（0.1–12 格）、moveDirection（self 时 0=朝瞄准 1=反向；hit 时 0=推离 1=拉近 2=左偏 3=右偏）；"
        "swap 用命中触发且 target=hit 与命中目标互换位置；recall 用 release/onKill 触发，填 duration（0.5–6 秒后回溯）和 strength（0–1 损失血量返还比例）。"
        "辅助与增益机制可选 heal、haste、power、quick（用 release 或 onKill 触发）："
        "heal 填 radius（0.1–30）及 healAmount（>=1 固定回血）或 strength（0.01–1）；"
        "haste（移速增益）/ power（伤害增益）填 duration（0.1–30）、strength（0.01–1）和可选 radius（0 或 0.1–30）；"
        "quick（攻速增益）填 duration（0.1–30）、strength（0.011–9 攻速倍率加成，如 0.25 约减 20% 用时）和可选 radius。"
        f"区域可选 {', '.join(kind for kind in FIELDS if kind != 'blast')}。远程另可使用 blast。"
        "字段 radius 判定半径，duration 生命周期，interval 脉冲间隔，damage 每次伤害。"
        f"{MELEE_EFFECT_RULE}"
        "ground 在区域内减速，填 strength；pulse 周期伤害；wave 从中心外扩并各命中一次，damage 是中心满伤，"
        "radius 是基础半径，在基础半径的 0.25 倍内保持满伤，向外线性衰减至 3 倍半径处仍保底 35% 伤害；"
        "trap 遇敌造成一次伤害；moving 随攻击方向移动并周期伤害；pull 朝中心牵引，strength 为每次牵引距离；blast 瞬时范围伤害。"
        f"近战 action 可选 {', '.join(ATTACKS)}。用 melee.action=dash 表达出招时短距离前冲，effects 只写附加机制。"
        "multi 填至少 2 的整数 strikes，damage 仍是总直伤；"
        "delayed 使用较长 windup 并标记落点；parry 前摇可格挡一击，成功时反击伤害增加 25%；charge 左键按住蓄力，damage 是满蓄伤害。"
        f"远程 flight 可选 {', '.join(flight_choices(split_mode))}。{flight_policy(split_mode)}"
        "弹道只填在技能对象的 flight，effects 填角色状态、位移、辅助或区域机制。return 回程持续追踪施法者当前位置，去回程可各命中同一目标一次。"
        "追踪弹通过 tracking:true 开启，trackingTarget 指定 enemy、ally 或 self（self 仅配合 return）；队友护盾默认追踪 ally，其他弹默认 enemy。"
        f"{split_rules}"
        "aimedImpact 为 true 时只接受 straight 或 pierce，投射物在鼠标位置或更早撞击处结束。"
        "若远程为纯地面区域施法（不发弹丸），可设 fieldOnly:true（此时 damage=0、flight=straight、无连射/追踪/limitedRange/aimedImpact，effects 全为 release 触发的区域效果），"
        "需要按鼠标位置施放时再设 fieldAtAim:true。"
        "根据当前技能确定触发条件和附加效果。没有附加机制时填空数组。释放动作和特效资产描述分别写。"
        "可选 art 对象与 effects 同级。kind 对应此技能已选用的经典效果/出招/弹道（如 poison/burn/slow/root/mark/shield/cleanse/ground/pulse/wave/trap/moving/pull/blast 等），"
        "description 描述该角色特效的像素质感与色彩。地面区域的边界与扩散由程序绘制，art 描述区域内的装饰。"
    )


def validate_effects(slot, ranged, *, notes=None):
    entries = slot.get("effects", [])
    if not isinstance(entries, list):
        raise ArtError("每招 effects 应是一个数组。")
    groups = {}
    key = "ranged" if ranged else "melee"
    tracks_self = ranged and slot.get("tracking") is True and slot.get("trackingTarget") == "self" and slot.get("flight") == "return"
    triggers = ("release", "hit", "everyN", "lowTargetHp", "onKill") + (("impact",) if ranged else ()) + (("catch",) if tracks_self else ())
    for index, entry in enumerate(entries):
        field = f"{key}.effects[{index}]"
        if not isinstance(entry, dict):
            raise ArtError(f"{field} 应为 JSON 对象。")
        kind, trigger = entry.get("kind"), entry.get("trigger")
        if kind == "slow" and (trigger == "impact" or trigger == "release" and "radius" in entry):
            entry = {"radius": 1.0, **entry}
            kind = "ground"
            if notes is not None:
                notes.append(f"{field} 已按地面减速区采用 ground。")
        if not ranged and kind == "blast":
            raise ArtError(MELEE_EFFECT_RULE)
        if ranged and kind in FLIGHTS:
            raise ArtError(f"{field}.kind 为 {kind}。弹道请放在 ranged.flight，与其他弹道只能选一种。")
        if kind not in ALL_EFFECTS:
            raise ArtError(f"{field}.kind 不受支持：{kind!r}。请填写已支持的角色状态、位移、辅助或区域机制。")
        if not ranged and kind in FIELDS and trigger == "impact":
            trigger = "release"
        if trigger not in triggers:
            raise ArtError(f"{field}.trigger 不受支持：{trigger!r}。允许 {', '.join(triggers)}。")
        groups.setdefault((kind, trigger), []).append((field, entry))

    result = []
    for (kind, trigger), entries in groups.items():
        choices = [(field, entry) for field, entry in entries if entry.get("condition") is None]
        label = f"{key} 的 {kind} / {trigger}"
        if not choices:
            raise ArtError(f"{label} 只有带 condition 的分支。引擎无法执行 condition，请给出一项合法的基础效果。")

        first_error = None
        for field, entry in choices:
            changes = []
            try:
                effect = validate_effect(entry, kind, trigger, ranged, field, changes, tracks_self=tracks_self)
            except ArtError as error:
                if first_error is None:
                    first_error = error
                continue
            result.append(effect)
            if notes is not None:
                notes.extend(changes)
                if len(entries) != len(choices):
                    notes.append(f"{label} 已移除不受支持的条件分支，保留基础效果。")
                if len(choices) > 1:
                    notes.append(f"{label} 重复，已保留第一项合法的基础效果。")
            break
        else:
            raise first_error
    return result


def validate_effect(entry, kind, trigger, ranged, field, notes, *, tracks_self=False):
    hit_triggers = ("hit", "everyN", "lowTargetHp")
    self_triggers = ("release", "onKill") + (("catch",) if tracks_self else ())
    effect = {"kind": kind, "trigger": trigger}
    if trigger == "everyN":
        count = entry.get("triggerCount")
        if type(count) is not int or not 2 <= count <= 8:
            raise ArtError(f"{field}.triggerCount 必须为 2 到 8 的整数。")
        effect["triggerCount"] = count
    elif trigger == "lowTargetHp":
        effect["triggerParam"] = number(entry.get("triggerParam"), .10, .60, f"{field}.triggerParam")

    if kind in ("blink", "swap"):
        target = entry.get("target")
        if kind == "swap":
            if trigger not in hit_triggers or target != "hit":
                raise ArtError(f"{field} 的换位（swap）需要命中类 trigger 且 target=hit。")
            effect["target"] = "hit"
            return effect
        if target not in ("self", "hit"):
            raise ArtError(f"{field} 的瞬移（blink）需要 target 为 self 或 hit。")
        allowed = hit_triggers if target == "hit" else hit_triggers + self_triggers + (("impact",) if ranged else ())
        if trigger not in allowed:
            raise ArtError(f"{field} 的 blink({target}) 不支持 trigger={trigger!r}。")
        direction = entry.get("moveDirection", 0)
        max_dir = 3 if target == "hit" else 1
        if type(direction) is not int or not 0 <= direction <= max_dir:
            raise ArtError(f"{field}.moveDirection 必须为 0 到 {max_dir} 的整数。")
        effect["target"] = target
        effect["moveDirection"] = direction
        effect["strength"] = number(entry.get("strength"), .1, 12, f"{kind}.strength")
        return effect

    if kind in SUPPORT:
        if trigger not in ("release", "onKill"):
            raise ArtError(f"{field} 的辅助效果 {kind} 须使用 release 或 onKill 触发。")
        if "target" in entry and entry["target"] not in (None, "", "self"):
            raise ArtError(f"{field} 的 {kind} 不需要 target。")
        if kind == "heal":
            effect["radius"] = number(entry.get("radius"), .1, 30, f"{kind}.radius")
            if entry.get("healAmount") is not None and entry.get("healAmount") != 0:
                effect["healAmount"] = number(entry["healAmount"], 1, FLOAT_MAX, f"{kind}.healAmount")
            else:
                effect["strength"] = number(entry.get("strength"), .01, 1, f"{kind}.strength")
            return effect
        effect["duration"] = number(entry.get("duration"), .1, 30, f"{kind}.duration")
        if "radius" in entry and entry["radius"] != 0:
            effect["radius"] = number(entry["radius"], .1, 30, f"{kind}.radius")
        low, high = (QUICK_MIN_RATE, QUICK_MAX_RATE) if kind == "quick" else (.01, 1)
        effect["strength"] = number(entry.get("strength"), low, high, f"{kind}.strength")
        return effect

    if kind in ("cripple", "bomb", "drain", "recall"):
        target = entry.get("target")
        if kind == "cripple":
            if trigger not in hit_triggers or target not in (None, ""):
                raise ArtError(f"{field} 的 cripple 须由命中类 trigger 触发且不填 target。")
            effect["duration"] = number(entry.get("duration"), MIN_INTERVAL, 30, f"{kind}.duration")
            return effect
        if kind == "drain":
            if trigger not in hit_triggers or target not in (None, ""):
                raise ArtError(f"{field} 的 drain 须由命中类 trigger 触发且不填 target。")
            effect["strength"] = number(entry.get("strength"), .01, 1, f"{kind}.strength")
            return effect
        if kind == "recall":
            if trigger not in self_triggers or target not in (None, "", "self"):
                raise ArtError(f"{field} 的 recall 须由 release/onKill/catch 触发。")
            if target == "self":
                effect["target"] = "self"
            effect["duration"] = number(entry.get("duration"), .5, 6, f"{kind}.duration")
            effect["strength"] = number(entry.get("strength"), 0, 1, f"{kind}.strength")
            return effect
        # bomb
        if trigger in hit_triggers and target in (None, ""):
            pass
        elif trigger in self_triggers and target == "self":
            effect["target"] = "self"
        else:
            raise ArtError(f"{field} 的 bomb 须用命中触发（不填 target）或 release/onKill（target=self）。")
        effect["duration"] = number(entry.get("duration"), .3, 10, f"{kind}.duration")
        effect["radius"] = number(entry.get("radius"), .1, 30, f"{kind}.radius")
        effect["damage"] = number(entry.get("damage"), 0, FLOAT_MAX, f"{kind}.damage")
        return effect

    if kind in ("poison", "burn", "slow", "root", "mark") and trigger not in hit_triggers:
        raise ArtError(f"{kind} 须由命中类 trigger（hit/everyN/lowTargetHp）触发，范围效果请用 ground 或 pulse。")
    target = entry.get("target", "self") if kind == "shield" else None
    if kind == "shield" and target not in ("ally", "self"):
        raise ArtError(f"{field}.target 仅支持 self 或 ally。")
    if kind != "shield" and "target" in entry:
        if kind != "cleanse":
            raise ArtError(f"{field}.target 只用于 shield、blink、swap 或自挂 bomb。")
        if entry["target"] != "self":
            raise ArtError(f"{field} 的净化固定作用于自己，请省略 target。")
        notes.append(f"已移除 {field} 重复的自身目标，净化仍作用于施法者。")
    if target == "ally" and (not ranged or trigger != "hit"):
        raise ArtError(f"{field} 的队友护盾必须在 ranged.effects 使用 trigger=hit。")
    if (kind == "cleanse" or target == "self") and trigger not in self_triggers:
        raise ArtError(f"{field}.trigger 必须为 release，自身护盾和净化只在释放时生效。")
    if kind in FIELDS and trigger == "catch":
        raise ArtError(f"{field} 的区域效果 {kind} 不支持 catch 触发。")
    if target == "ally":
        effect["target"] = "ally"
    for name, bounds in LIMITS.items():
        if name in entry and name != "healAmount":
            effect[name] = number(entry[name], *bounds, f"{kind}.{name}")
    if kind != "cleanse" and kind != "blast":
        number(effect.get("duration"), MIN_INTERVAL, FLOAT_MAX, f"{kind}.duration")
    if kind in FIELDS:
        number(effect.get("radius"), MIN_INTERVAL, FLOAT_MAX, f"{kind}.radius")
    if kind in ("poison", "burn", "pulse", "moving", "pull"):
        number(effect.get("interval"), MIN_INTERVAL, effect["duration"], f"{kind}.interval")
    if kind in ("poison", "burn", "mark", "blast", "pulse", "wave", "trap", "moving"):
        number(effect.get("damage"), 0, FLOAT_MAX, f"{kind}.damage")
    if kind in ("ground", "slow"):
        number(effect.get("strength"), 0, 1, f"{kind}.strength")
    if kind == "mark" and "strength" in effect:
        number(effect["strength"], 0, 1, f"{kind}.strength")
    if kind in ("shield", "pull"):
        number(effect.get("strength"), 0, FLOAT_MAX, f"{kind}.strength")
    return effect


def audit(profile, rules, fox_dps):
    role, style = choices(rules, "roles")[profile["role"]], choices(rules, "styles")[profile["style"]]
    result = {"定位":role["label"], "风格":style["label"], "标签依据":profile["tagReason"],
              "标准生命":100, "小狐狸参考 DPS":round(fox_dps, 2), "风格建议理论 DPS":style["dps"],
              "方案取舍":profile["balanceReason"], "提示":[]}
    for field, bands in (("health", role["health"]), ("move", role["move"])):
        if not bands[0] <= profile[field] <= bands[1]:
            result["提示"].append(f"{field} 超出定位建议 {bands}，采用方案值 {profile[field]}。")
    for slot_name in ("melee", "ranged"):
        skill = profile[slot_name]
        if not skill["enabled"]:
            continue
        count = skill.get("burstCount", 1)
        interval = skill.get("burstInterval", 0)
        optimistic = skill["damage"] * count
        for e in skill["effects"]:
            triggers = 1 if e["trigger"] == "release" else count
            if e["kind"] in ("poison", "burn", "pulse", "moving"):
                optimistic += e["damage"] * math.floor(e["duration"] / e["interval"] + .0001) * triggers
            elif e["kind"] in ("wave", "mark", "trap", "blast", "bomb"):
                optimistic += e["damage"] * triggers
        duration = skill["windup"] + skill["active"] + skill["recovery"] + (count - 1) * interval
        cycle = max(skill["cooldown"], duration)
        dps = round(optimistic / cycle, 2)
        result[slot_name] = {"采用的伤害":skill["damage"], "采用的冷却":skill["cooldown"], "实际最短出手间隔":round(cycle, 3),
                             "全中且吃满跳伤的单次理论伤害":round(optimistic, 2), "单槽理论 DPS":dps,
                             "超出建议":not style["dps"][0] <= dps <= style["dps"][1]}
        if count > 1:
            result[slot_name].update({"每轮发数":count, "轮内发射间隔":interval, "每轮理论伤害":round(optimistic, 2)})
            result[slot_name].pop("全中且吃满跳伤的单次理论伤害")
    return result


def art_reference(*, melee=False):
    image = Image.new("RGB", (1024, 256), "white")
    draw = ImageDraw.Draw(image)
    for col in range(4):
        x = col * 256
        draw.rectangle((x + 4, 4, x + 251, 251), outline="#cccccc", width=2)
        draw.ellipse((x + 38, 38, x + 218, 218), outline="#d4bfed", width=2)
        if melee:
            # Show the model stepped shapes at the intended pixel density.
            swatch = Image.new("RGB", (14, 9), "white")
            ink = ImageDraw.Draw(swatch)
            ink.polygon(((1,6),(1,4),(3,4),(3,2),(7,2),(7,1),(10,1),(10,3),
                         (12,3),(12,5),(13,5),(13,7),(4,7),(4,6)), fill="#51515f")
            ink.polygon(((2,5),(4,5),(4,3),(8,3),(8,2),(9,2),(9,4),
                         (11,4),(11,6),(4,6),(4,5)), fill="#aaa5b2")
            image.paste(swatch.resize((84, 54), Image.Resampling.NEAREST), (x + 86, 101))
    buffer = io.BytesIO()
    image.save(buffer, "PNG")
    return buffer.getvalue()


def art_prompt(art, *, melee=False):
    hint = VISUAL[art["kind"]]
    style = PIXEL_MELEE + MELEE_EFFECT_RULE + "参考图中小块灰色样片只示意像素密度。" if melee else ""
    ground = ("用垂直俯视平面，按描述绘制分散均布的低对比材质细节。"
              "区域填充、边界和下落箭头由游戏绘制。图中不画中心图案或标记。"
              if art["kind"] == "ground" else "")
    return (style + "输出透明像素特效图集，横排 1 行 4 列等宽，四帧由左到右循环。"
            "四帧共享同一中心和尺度，脚下特效使用俯视质地，避免预先压扁为等距视角。"
            f"这是叠加在「{hint}」识别层后方的角色装饰。绘制：{art['description']}。"
            + ground + "只画材质和粒子，移除参考线、格线、文字、角色和边界轮廓。四周透明分隔。")


def normalize_art(raw, *, melee=False):
    image = Image.open(io.BytesIO(raw)).convert("RGBA")
    width, height = image.size
    # Crop the actual content before scaling. Some providers letterbox a wide strip inside a tall canvas.
    cells = []
    packed = Image.new("RGBA", (4 * 48, 48))
    mask = Image.new("L", (48, 48))
    ImageDraw.Draw(mask).ellipse((1, 1, 46, 46), fill=255)
    for col in range(4):
        cell = image.crop((width * col // 4, 0, width * (col + 1) // 4, height))
        if cell.getchannel("A").getextrema() == (255, 255):
            from fox_sheet import foreground
            cell, _, _ = foreground(cell, keep_opaque=False)
        box = cell.getchannel("A").point(lambda a: 255 if a >= 64 else 0).getbbox()
        if box is None:
            raise ArtError(f"个性特效第 {col + 1} 帧缺少可见图形。")
        cells.append(cell.crop(box))
    scale = 43 / max(max(cell.size) for cell in cells)
    for col, cell in enumerate(cells):
        size = tuple(max(1, round(side * scale)) for side in cell.size)
        # Nearest-neighbour keeps the cut-out on the authored pixel grid.
        cell = cell.resize(size, Image.Resampling.NEAREST)
        frame = Image.new("RGBA", (48, 48))
        frame.paste(cell, ((48 - size[0]) // 2, (48 - size[1]) // 2))
        cell = frame
        cell.paste((0, 0, 0, 0), mask=ImageOps.invert(mask))
        if cell.getchannel("A").histogram()[0] < 120 or sum(cell.getchannel("A").histogram()[80:]) < 16:
            raise ArtError(f"个性特效第 {col + 1} 帧缺少透明留白或可见颗粒。")
        packed.paste(cell, (col * 48, 0))
    if melee:
        packed = packed.quantize(colors=32, method=Image.Quantize.FASTOCTREE, dither=Image.Dither.NONE).convert("RGBA")
    out = io.BytesIO()
    packed.save(out, "PNG", optimize=True)
    return out.getvalue()
