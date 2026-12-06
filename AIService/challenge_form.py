"""Character mechanics for the bridge challenge. Combat slots are never compiled here."""
import json
import math

from drawn_animation import json_object

MECHANISMS = ("none", "fireball", "fly", "glide", "jump", "dash", "bridge", "ice_bridge",
              "vine_bridge", "light", "shield", "shrink", "teleport", "float", "speed")
CONTINUOUS = {2, 3, 9, 10, 11, 13, 14}
SYSTEM = """You design transformations for a cooperative exploration puzzle game.
Return one JSON object with name (Chinese, <=32 chars), appearance (Chinese visual description, <=700 chars),
left, right (mechanism names below), speed (2..8), range (2..12), duration (1..8).
Mechanisms: none, fireball, fly, glide, jump, dash, bridge, ice_bridge, vine_bridge, light,
shield, shrink, teleport, float, speed.
Left and right are independent character mechanisms. Continuous mechanisms activate while that mouse
button is held and stop when released. Every mechanism must be bound to left or right, including flight,
gliding, light, shields, shrinking, floating and speed boosts. Never attach mechanisms to the character
itself or its base stats. Do not output a passive field or any always-active mechanism.
Never bind Space. There are no damage, attack, melee, or ranged slots.
The first level is a broken bridge with a 7 meter gap. Decide from the requested object's physical
properties, without giving every object flight. Fire dragon defaults to left fireball, right fly.
After the bridge is a tall wooden stockade. It is higher than the maximum flight height and must be
burned open by a fireball; flight, jumping, dashing and teleporting cannot bypass the closed stockade.
Birds use right fly; a plank can use left bridge; ice or plant magic can grow temporary bridges.
Respect explicit requested bindings. Do not invent mechanisms outside this executable list."""


def mechanism_number(value):
    if isinstance(value, str) and value in MECHANISMS:
        return MECHANISMS.index(value)
    if type(value) is int and 0 <= value < len(MECHANISMS):
        return value
    raise ValueError("魔女选择了暂不支持的角色机制。")


def normalize(raw):
    if not isinstance(raw, dict):
        raise ValueError("魔女返回的机制设计不是对象。")
    name = raw.get("name")
    appearance = raw.get("appearance")
    if not isinstance(name, str) or not name.strip() or not isinstance(appearance, str):
        raise ValueError("机制设计缺少角色名称或外观。")
    result = {"name": name.strip()[:32], "appearance": appearance.strip()[:700]}
    for binding in ("left", "right"):
        result[binding] = mechanism_number(raw.get(binding, "none"))
    # Recover old plans into mouse slots; the returned design never has a body binding.
    legacy = mechanism_number(raw["passive"]) if raw.get("passive") is not None else 0
    if legacy and legacy not in CONTINUOUS:
        raise ValueError("旧角色的自身技能配置无效。")
    if legacy and legacy not in (result["left"], result["right"]):
        if result["right"] == 0:
            result["right"] = legacy
        elif result["left"] == 0:
            result["left"] = legacy
        elif legacy == MECHANISMS.index("fly"):
            if result["left"] == MECHANISMS.index("glide"):
                result["left"] = result["right"]
            result["right"] = legacy
    for key, low, high, default in (("speed", 2, 8, 4.5), ("range", 2, 12, 9), ("duration", 1, 8, 3)):
        value = raw.get(key, default)
        if isinstance(value, bool) or not isinstance(value, (int, float)) or not math.isfinite(value):
            raise ValueError("机制参数需要有限数值。")
        result[key] = max(low, min(high, value))
    return result


def plan(description, ask):
    return normalize(json_object(ask(SYSTEM, description)))


def appearance_spec(design):
    return {"name": design["name"], "appearance": design["appearance"], "appearanceOnly": True,
            "health": 100, "move": 1, "dodgeCount": 0, "slots": [], "passives": []}


COORDINATOR_SYSTEM = SYSTEM + """
This is the complete lightweight blueprint; no combat or action director will follow.
Keep appearance to 40-100 Chinese characters: subject, silhouette, material, palette and fixed accessories.
Appearance describes only the controllable body, never spell effects, platforms or a scene.
Also return subject (the exact subject phrase from the request), subjectKind
(object/creature/person/composite), and palette. Objects remain the playable object itself,
without an invented rider, driver or humanoid operator. Output JSON only, no reasoning."""


def pack_atlas(atlas, design, *, preview_token=None):
    import combat_form
    import workshop_form
    spec = workshop_form.normalize_workshop_spec(appearance_spec(design))
    # Abilities live in challenge_design, never in combat slots or body passives.
    payload = {"version": 3, "role": spec["role"], "style": spec["style"], "health": 100, "move": 1,
               "melee": {"enabled": False}, "ranged": {"enabled": False}}
    if preview_token is not None:
        payload["challengePreview"] = preview_token
    return combat_form.embed(atlas, payload)


def playable_atlas(design, token):
    import io
    from pathlib import Path
    from PIL import Image
    template = Path(__file__).resolve().parents[1] / "Assets/Resources/DefaultForms/Fox.bytes"
    with Image.open(template) as fox:
        buffer = io.BytesIO()
        fox.save(buffer, format="PNG")
    return pack_atlas(buffer.getvalue(), design, preview_token=token)


def generate(description, services, trace, *, settings=None, cancel_event=None, preview=None):
    """One compact blueprint, immediately playable, then one locally validated movement atlas."""
    import combat_design
    import gen_coordinator
    import gen_scheduler
    import gen_workers

    workers = gen_workers.ProgressAggregator(services.get("progress", lambda _: None))

    def blueprint(report):
        error = None
        for attempt in range(2):
            gen_workers.check_cancelled(cancel_event)
            worker = "blueprint" if attempt else "coordinator"
            ask = gen_workers.bind_worker(services["ask"], worker, cancel_event, progress=report)
            prompt = COORDINATOR_SYSTEM
            if error is not None:
                prompt += "\nCorrect the previous invalid response: " + str(error)[:200]
            try:
                raw = ask(prompt, description, "闯关协调器 · 外观与左右键机制", None, max_tokens=900,
                          model_override=None if attempt else gen_coordinator.coordinator_model_override(settings) or None)
                data = json_object(raw)
                design = normalize(data)
                subject = combat_design.validate_subject(data, description)
                subject["appearance"] = design["appearance"]
                with trace.step("校验闯关外观与机制", worker=worker) as step:
                    step["result"] = design
                return design, subject
            except gen_scheduler.JobCancelledError:
                raise
            except Exception as failed:
                if attempt:
                    raise
                error = failed
                report("正在重新整理变身描述…")

    design, subject = workers.task("coordinator", "魔女正在确定外观和左右键机制…", blueprint)()
    trace.record.update(challenge_design=design, challenge_pipeline_version=1, coordinator_source="challenge_compact")
    trace.save()
    gen_workers.check_cancelled(cancel_event)
    if preview is not None:
        preview(design)

    def base_art(report):
        base = gen_workers.bind_worker(services["base"], "base_art", cancel_event, progress=report)
        # The common base generator keeps the five-direction contract, slicing and atlas checks.
        # Challenge forms have no attack sheets, art director or remote visual-review pass.
        return base(design["appearance"], subject, local_review=True, review_subject=False)

    atlas, _ = workers.task("base_art", "机制已就绪，魔女正在绘制外观…", base_art)()
    gen_workers.check_cancelled(cancel_event)
    png = pack_atlas(atlas, design)
    with trace.step("闯关底图直接发布", worker="base_art") as step:
        trace.image(step, "闯关角色成品", png)
        step.update(preview="movement", result={"跳过": ["二次协调", "美术分镜", "攻击图集", "远程视觉复核"]})
    return design, png
