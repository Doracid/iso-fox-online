"""Species-specific drawn poses. Never invent legs by splitting source pixels."""
from collections import deque
import colorsys
import io
import json
import re

from PIL import Image, ImageOps

CELL = 52
SIZE = CELL * 8
STYLE = ("Authentic tiny 16-bit RPG animal PIXEL ART, crisp hard square pixel clusters, cute natural animal proportions "
         "like a small isometric pixel fox, thin warm dark-brown outlines, 18-color carefully shaded palette, "
         "soft top-left highlights, no vector curves, no painterly strokes, no 3D render. Side/three-quarter "
         "view facing RIGHT. All eight frames have identical face, proportions and palette.")
SPECS = {
    "slime": ("a friendly light leaf-green jelly SLIME: one smooth domed blob with two dark oval eyes and a tiny smile; "
              "no ears, tail, nose, fur, whiskers, limbs, feet, horns or wings", "挤压跳跃", [
        "idle rounded jelly on ground", "idle breathing, slightly wider, same face",
        "squashed WIDE and SHORT on ground before jumping", "stretched TALL and NARROW at takeoff",
        "round jelly flying HIGH above ground", "round jelly falling, still above ground",
        "landing WIDE and FLATTENED on ground", "recovering the normal dome on ground"]),
    "chick": ("a natural GOLDEN YELLOW baby CHICK with cream highlights, tiny dark eye, short orange beak pointing RIGHT, "
              "small folded wings and exactly TWO orange bird legs; no mammal ears, clothes or pink lighting", "双足步态", [
        "idle standing on BOTH feet", "idle breathing standing on BOTH feet",
        "walking: NEAR foot far FORWARD on ground, FAR foot far BACKWARD",
        "walking: NEAR foot vertical under body, FAR foot lifting behind",
        "walking: FAR foot swinging FORWARD, NEAR foot behind on ground",
        "walking: FAR foot far FORWARD on ground, NEAR foot far BACKWARD",
        "walking: FAR foot vertical under body, NEAR foot lifting behind",
        "walking: NEAR foot swinging FORWARD, FAR foot behind on ground"]),
    "cat": ("a friendly natural BLACK KITTEN with charcoal fur, neutral gray highlights, amber eyes, short muzzle, "
            "triangular ears and a slim curved tail, standing on FOUR paws; never sit, never stand like a human, no clothes or neon", "四足步态", [
        "idle STANDING with four paws resting naturally on ground, NOT sitting",
        "idle breathing, STANDING on four paws, NOT sitting",
        "FOUR-legged walk: NEAR FRONT leg reaches far FORWARD; FAR FRONT leg points BACKWARD under belly; opposite hind pair",
        "FOUR-legged walk: NEAR FRONT leg is VERTICAL under shoulder; FAR FRONT leg swings forward in air; opposite hind pair",
        "FOUR-legged walk: NEAR FRONT paw is lifted BEHIND shoulder; FAR FRONT paw reaches FORWARD; opposite hind pair",
        "FOUR-legged walk: NEAR FRONT leg points far BACKWARD under belly; FAR FRONT leg reaches far FORWARD; opposite hind pair",
        "FOUR-legged walk: FAR FRONT leg is VERTICAL under shoulder; NEAR FRONT leg swings forward in air; opposite hind pair",
        "FOUR-legged walk: FAR FRONT paw lifted BEHIND shoulder; NEAR FRONT paw reaches FORWARD; opposite hind pair"]),
}


class ArtError(ValueError):
    pass


class MultipleSprites(ArtError):
    pass


MOVEMENT_LABELS = {
    "quadruped": "四足步态", "biped": "双足步态", "hop": "跳跃",
    "fly": "飞行", "swim": "游动", "crawl": "爬行",
    "slither": "蜿蜒前行", "other": "物种专属动作",
}

MOVEMENT_CYCLES = {
    "quadruped": (
        "Walk naturally on four feet, with a horizontal body and alternating weight-bearing limbs. "
        "Use paws or hooves appropriate to the exact species.",
        ["near forefoot reaches forward and contacts ground; far hind foot follows",
         "weight moves over near forefoot; far forefoot lifts",
         "far forefoot swings forward while near forefoot supports",
         "far forefoot lands; near hind foot advances",
         "weight transfers to far forefoot; near forefoot lifts",
         "near forefoot swings forward to repeat the first contact"]),
    "biped": ("Walk on two feet with alternating weight and steps.", SPECS["chick"][2][2:]),
    "hop": (
        "Hop with the species' natural anatomy. A rabbit pushes off with both hind legs and lands on its forepaws first.",
        ["low crouch before takeoff", "extend naturally at takeoff", "airborne at the top of the hop",
         "descend and prepare to land", "make ground contact with natural anatomy", "settle back into a ready crouch"]),
    "fly": (
        "Fly using both wings, with no ground contact. Keep wings physically attached to the body.",
        ["wings lifted", "start downstroke", "wings extended through the downstroke", "lowest wing position",
         "start recovery upstroke", "wings rise toward the starting position"]),
    "swim": (
        "Swim with the correct fins, tail or flippers for the species. Preserve the body's anatomy and draw no water.",
        ["tail or flippers begin the power stroke", "power stroke through mid-position", "power stroke at full extension",
         "reverse motion smoothly", "recovery stroke through mid-position", "return to the start of the stroke"]),
    "crawl": (
        "Crawl close to the ground using the animal's real anatomy.",
        ["reach forward", "make contact", "shift weight forward", "pass under the body",
         "release the trailing support", "recover toward the next reach"]),
    "slither": (
        "Slither without legs, shifting a smooth wave from head toward tail while the head leads.",
        ["curve begins behind head", "curve travels into front body", "curve travels through mid-body",
         "curve travels toward rear body", "tail follows the curve", "rear curve relaxes as the next wave begins"]),
    "other": (
        "Choose the exact species' normal locomotion or the explicitly requested action if it fits its anatomy. "
        "Use the correct limbs or body motion throughout all six phases.",
        ["begin the movement with a recognizable contact or propulsion pose", "initiate weight transfer or propulsion",
         "advance through the middle of the first motion", "reach the opposite contact or propulsion extreme",
         "continue the recovery motion", "return toward the initial pose to close the loop"]),
}

ANIMAL_MOVEMENTS = (
    ("swim", r"游泳|游动|金鱼|鱼|海豚|鲸|海豹|章鱼|水母|\b(?:fish|goldfish|dolphin|whale|jellyfish|octopus)\b"),
    ("fly", r"飞行|飞翔|飞舞|蝴蝶|蝙蝠|蜜蜂|鹰|猫头鹰|鹦鹉|\b(?:flying|butterfly|bat|eagle|owl|parrot)\b"),
    ("hop", r"兔|青蛙|袋鼠|\b(?:rabbit|bunny|frog|kangaroo|hopping)\b"),
    ("slither", r"蛇|蟒|蚯蚓|\b(?:snake|python|worm)\b"),
    ("quadruped", r"狗|犬|柯基|金毛|羊|鹿|马|熊|豹|牛|猪|大象|狮|虎|狼|狐狸|浣熊|\b(?:dog|puppy|corgi|sheep|lamb|goat|deer|horse|bear|cow|pig|elephant|lion|tiger|wolf|fox)\b"),
    ("biped", r"鸭|鹅|企鹅|火鸡|鸵鸟|\b(?:duck|goose|penguin|turkey|ostrich)\b"),
    ("crawl", r"乌龟|鳄鱼|蜥蜴|螃蟹|\b(?:turtle|crocodile|lizard|crab)\b"),
)


def custom_spec(description):
    movement = next((choice for choice, pattern in ANIMAL_MOVEMENTS if re.search(pattern, description, re.I)), "other")
    motion, cycle = MOVEMENT_CYCLES[movement]
    appearance = (
        f"One full-body character from this description: {json.dumps(description, ensure_ascii=False)}. "
        "Preserve the requested species, body color, markings and accessories. "
        "Use familiar natural colors if unspecified and show the actual animal anatomy."
    )
    poses = ["natural resting pose for the exact species, face right",
             "same resting position with a subtle breath or natural idle motion, face right", *cycle]
    return {"description": description, "species": "custom", "appearance": appearance,
            "gait": MOVEMENT_LABELS[movement], "movement": movement, "motion": motion,
            "color": None, "poses": poses}


def character_spec(description):
    """Build all eight poses locally while retaining any freeform animal description."""
    lower = description.lower()
    # Match simple subjects only. Compounds such as 熊猫 and 火鸡 need their own plan.
    subject = re.match(r"^(?:(?:淡|浅|深|小|幼|黑|白|蓝|紫|粉|红|黄|绿|橙|橘|色)*"
                       r"(史莱姆|史莱母|果冻|小鸡|鸡|猫)|"
                       r"(?:(?:little|baby|black|white|purple|lavender|blue|pink|red|yellow|green|orange|ginger)\s+)*"
                       r"(slime|chicken|chick|kitten|cat)\b)(?=$|[\s，,。]|戴|围|穿|长着)", lower)
    if not subject:
        return custom_spec(description)
    noun = next(group for group in (1, 2) if subject.group(group) is not None)
    if subject.group(noun) in ("史莱姆", "史莱母", "slime", "果冻"):
        species = "slime"
    elif subject.group(noun) in ("鸡", "小鸡", "chick", "chicken"):
        species = "chick"
    else:
        species = "cat"
    appearance, gait, poses = SPECS[species]
    # Colors of a scarf/hat/eyes must not override the animal's body color.
    prefix = lower[:subject.start(noun)]
    color = "orange" if species == "cat" else "green" if species == "slime" else "yellow"
    for key, words in (("lavender", ("紫", "purple", "lavender")), ("black", ("黑", "black")),
                       ("white", ("白", "white")), ("blue", ("蓝", "blue")), ("pink", ("粉", "pink")),
                       ("red", ("红", "red")), ("yellow", ("黄", "yellow")), ("green", ("绿", "green")),
                       ("orange", ("橙", "橘", "orange", "ginger"))):
        if any(word in prefix for word in words):
            color = key
            break
    color_words = {"lavender": "soft muted LAVENDER", "white": "ivory WHITE", "black": "charcoal BLACK",
                   "orange": "warm ORANGE", "green": "leaf GREEN", "yellow": "GOLDEN YELLOW",
                   "blue": "soft sky BLUE", "pink": "soft pastel PINK", "red": "warm muted RED"}
    if species == "slime":
        appearance = SPECS[species][0].replace("light leaf-green", color_words[color])
    elif species == "chick":
        appearance = SPECS[species][0].replace("GOLDEN YELLOW", color_words[color])
    else:
        details = {"black": "BLACK KITTEN with charcoal fur, neutral gray highlights",
                   "lavender": "LAVENDER KITTEN with muted lavender fur, cream muzzle",
                   "white": "WHITE KITTEN with ivory fur, soft warm-gray shadows",
                   "orange": "ORANGE TABBY KITTEN with warm orange fur, cream muzzle and subtle brown stripes"}
        appearance = SPECS[species][0].replace("BLACK KITTEN with charcoal fur, neutral gray highlights",
            details.get(color, color_words[color] + " KITTEN with cream muzzle and gentle natural highlights"))
    movement = {"slime": "hop", "chick": "biped", "cat": "quadruped"}[species]
    motion = {"slime": "Hop as one connected legless jelly body: compress, stretch, leave the ground and land.",
              "chick": "Walk on two bird feet with alternating steps.",
              "cat": "Walk on four paws with a natural horizontal body and alternating paw steps."}[species]
    return {"description": description, "species": species, "appearance": appearance, "gait": gait,
            "color": color, "poses": poses, "movement": movement, "motion": motion}


def layout_prompt(spec):
    width, height = 1344, 768
    caption = ("Production eight-frame game SPRITE SHEET: four columns and two rows, white background. "
               "No text, grid lines, borders, scene, ground, shadow, particles or extra objects. " + STYLE +
               " Character: " + spec["appearance"] + ". User visual details to retain: " + json.dumps(spec["description"], ensure_ascii=False) +
               ". Movement: " + spec["motion"] + " Frames 1-2 idle, frames 3-8 one coherent locomotion loop. "
               "Each item below is one DIFFERENT pose of the SAME character, not repeated identical illustrations.")
    items = []
    for index, pose in enumerate(spec["poses"]):
        x, y = index % 4 * 336, index // 4 * 384
        if spec["species"] == "slime":
            w, h, bottom = [(210, 200, 326), (218, 192, 326), (288, 104, 326), (150, 270, 298),
                            (206, 200, 236), (212, 206, 282), (288, 108, 326), (210, 200, 326)][index]
        elif spec["movement"] == "hop":
            w, h, bottom = 256, 250, (326, 326, 326, 301, 245, 280, 326, 326)[index]
        else:
            w, h, bottom = 256, 250, 326
        left, top = x + (336 - w) // 2, y + bottom - h
        items.append({"label": "character", "caption": "Pose: " + pose + ". " + spec["appearance"] + ". " + STYLE,
                      "bbox": [top - height // 2, left - width // 2, top + h - height // 2, left + w - width // 2]})
    return json.dumps({"summary": {"meta": ["pixel art", "game sprite sheet"], "canvas": "multi_panel", "caption": caption},
                       "items": items, "bbox_coord_space": "abs_centralized", "bbox_format": "yxyx"}, ensure_ascii=False)


def components(alpha, width, height):
    seen = bytearray(width * height)
    result = []
    for seed, value in enumerate(alpha):
        if value < 128 or seen[seed]:
            continue
        seen[seed] = 1
        queue, points = [seed], []
        left, top, right, bottom = width, height, -1, -1
        while queue:
            index = queue.pop()
            points.append(index)
            x, y = index % width, index // width
            left, top, right, bottom = min(left, x), min(top, y), max(right, x), max(bottom, y)
            for neighbor in ((index - 1 if x else -1), (index + 1 if x + 1 < width else -1),
                             (index - width if y else -1), (index + width if y + 1 < height else -1)):
                if neighbor >= 0 and not seen[neighbor] and alpha[neighbor] >= 128:
                    seen[neighbor] = 1
                    queue.append(neighbor)
        result.append((points, (left, top, right + 1, bottom + 1)))
    return result


def foreground(tile, *, keep_opaque=False):
    """Remove exterior white/neutral light gray, not pink or purple fur."""
    tile = tile.convert("RGBA")
    width, height = tile.size
    pixels = list(tile.getdata())
    visited = bytearray(width * height)
    queue = deque()
    for x in range(width):
        queue.extend((x, (height - 1) * width + x))
    for y in range(height):
        queue.extend((y * width, y * width + width - 1))
    while queue:
        index = queue.popleft()
        if visited[index]:
            continue
        visited[index] = 1
        red, green, blue, alpha = pixels[index]
        if alpha >= 128 and (keep_opaque or not (
            min(red, green, blue) >= 120 and max(red, green, blue) - min(red, green, blue) <= 14
        )):
            continue
        pixels[index] = (0, 0, 0, 0)
        x, y = index % width, index // width
        if x: queue.append(index - 1)
        if x + 1 < width: queue.append(index + 1)
        if y: queue.append(index - width)
        if y + 1 < height: queue.append(index + width)
    tile.putdata(pixels)
    groups = components(tile.getchannel("A").tobytes(), width, height)
    if not groups:
        raise ArtError("动画帧中没有找到完整角色。")
    return tile, pixels, groups


def comparable_sprites(groups, size_ratio):
    main, bounds = max(groups, key=lambda entry: len(entry[0]))
    return [
        (points, (x0, y0, x1, y1))
        for points, (x0, y0, x1, y1) in groups
        if len(points) >= len(main) / 3
        and x1 - x0 >= (bounds[2] - bounds[0]) * size_ratio
        and y1 - y0 >= (bounds[3] - bounds[1]) * size_ratio
    ]


def isolate_sprite(tile, pixels, groups, subject):
    main, bounds = subject
    width, height = tile.size
    if len(main) < 64 or bounds[0] < 2 or bounds[1] < 2 or bounds[2] > width - 2 or bounds[3] > height - 2:
        raise ArtError("角色被切到格子边界，未保存到形态库。")
    kept = set(main)
    for points, (x0, y0, x1, y1) in groups:
        if (len(points) >= max(8, len(main) // 500) and x0 >= bounds[0] - 10 and y0 >= bounds[1] - 10
                and x1 <= bounds[2] + 10 and y1 <= bounds[3] + 10):
            kept.update(points)
    result = Image.new("RGBA", tile.size)
    result.putdata([pixel if index in kept else (0, 0, 0, 0) for index, pixel in enumerate(pixels)])
    return result


def cutout(tile, *, require_single=False, keep_opaque=False):
    if keep_opaque:
        # Alpha already supplies the foreground mask. Exterior flood-fill changes only
        # pixels below 128 alpha, all of which isolate_sprite discards anyway.
        tile = tile.convert("RGBA")
        pixels = list(tile.getdata())
        groups = components(tile.getchannel("A").tobytes(), *tile.size)
        if not groups:
            raise ArtError("动画帧中没有找到完整角色。")
    else:
        tile, pixels, groups = foreground(tile, keep_opaque=False)
    subject = max(groups, key=lambda entry: len(entry[0]))
    _, bounds = subject
    if require_single and any(
        x1 <= bounds[0] or x0 >= bounds[2] or y1 <= bounds[1] or y0 >= bounds[3]
        for _, (x0, y0, x1, y1) in comparable_sprites(groups, 0.55)
    ):
        raise MultipleSprites("动作格里有多个角色，每格需要一个完整精灵。")
    return isolate_sprite(tile, pixels, groups, subject)


def cutout_pair(tile):
    tile, pixels, groups = foreground(tile)
    candidates = sorted(comparable_sprites(groups, 0.55), key=lambda entry: entry[1][0])
    if len(candidates) != 2:
        raise MultipleSprites("动作格里未找到两个完整、独立的精灵。")
    left, right = (bounds for _, bounds in candidates)
    if left[2] + 10 > right[0]:
        raise MultipleSprites("同格精灵距离太近，无法可靠分开。")
    return tuple(isolate_sprite(tile, pixels, groups, subject) for subject in candidates)


def read_source_image(data):
    try:
        with Image.open(io.BytesIO(data)) as original:
            if not 256 <= min(original.size) or max(original.size) > 4096:
                raise ArtError("动画原图尺寸无效。")
            return original.convert("RGBA")
    except (OSError, Image.DecompressionBombError) as error:
        raise ArtError("API 返回的动画原图无法读取。") from error


def source_tiles(image):
    for y in range(2):
        for x in range(4):
            yield image.crop((x * image.width // 4, y * image.height // 2,
                              (x + 1) * image.width // 4, (y + 1) * image.height // 2))


def source_frames(data):
    return [cutout(tile) for tile in source_tiles(read_source_image(data))]


def json_object(text):
    if not isinstance(text, str):
        raise ValueError("expected JSON text")
    cleaned = text.strip()
    if cleaned.startswith("```"):
        cleaned = cleaned.partition("\n")[2].rsplit("```", 1)[0]
    value = json.loads(cleaned)
    if not isinstance(value, dict):
        raise ValueError("expected JSON object")
    return value


def parse_review(text, spec, direction=None):
    try:
        review = json_object(text)
    except (ValueError, TypeError) as error:
        raise ArtError("视觉检查没有返回有效结果，未发布此形态。") from error
    count = review.get("sprite_count")
    if type(count) is int and count != 8:
        raise ArtError(f"视觉检查数到 {count} 个精灵，每个方向需 8 个（2 帧待机、6 帧移动）。")
    if type(count) is not int:
        raise ArtError("视觉检查未返回有效的精灵数量。")
    for key in ("layout_4x2", "species_correct", "requested_color_correct", "natural_anatomy",
                "movement_poses_correct", "character_consistent", "cohesive_pixel_style", "no_detached_debris"):
        if review.get(key) is not True:
            problems = review.get("problems", [])
            reason = "；".join(str(problem) for problem in problems[:3]) if isinstance(problems, list) else ""
            raise ArtError("动画未通过物种/颜色/步态检查：" + (reason or key) + "。原图已缓存，不自动付费重试。")
    idle, cycle = review.get("idle_indices"), review.get("cycle_indices")
    if not isinstance(idle, list) or not isinstance(cycle, list) or any(type(index) is not int for index in idle + cycle):
        raise ArtError("动画帧顺序不是有效索引。")
    order = idle + cycle
    facings = review.get("frame_facings", [])
    if len(idle) != 2 or len(cycle) != 6 or sorted(order) != list(range(8)):
        raise ArtError("视觉检查未给出完整的 2 帧待机和 6 帧移动顺序。")
    if not isinstance(facings, list) or len(facings) != 8:
        raise ArtError("视觉检查未给出全部 8 帧的朝向。")
    permitted = ("left", "right", "front") if spec["species"] == "slime" else ("left", "right")
    if direction is not None:
        if review.get("matches_reference") is not True or any(facing != direction for facing in facings):
            raise ArtError("有帧朝向不符，或角色外观与参考图不一致。")
    elif any(facing not in permitted for facing in facings):
        raise ArtError("动画含有无法确认左右朝向的帧，未发布此形态。")
    return review


def pack_frames(frames, review, spec):
    normalized = [ImageOps.mirror(frame) if facing == "left" else frame
                  for frame, facing in zip(frames, review["frame_facings"])]
    bounds = [frame.getbbox() for frame in normalized]
    left, top = min(box[0] for box in bounds), min(box[1] for box in bounds)
    right, bottom = max(box[2] for box in bounds), max(box[3] for box in bounds)
    scale = min(42 / (right - left), 42 / (bottom - top))
    sheet = Image.new("RGBA", (SIZE, SIZE))
    order = review["idle_indices"] + review["cycle_indices"]
    # Slime needs a mild idle pair; reserve the compressed frames for its jump.
    if spec["species"] == "slime":
        regular = [index for index, box in enumerate(bounds) if (box[3] - box[1]) / (box[2] - box[0]) > .8]
        if 0 in regular and 7 in regular:
            order = [0, 7, 1, 2, 3, 4, 5, 6]
    for column, index in enumerate(order):
        frame = normalized[index]
        box = bounds[index]
        crop = frame.crop(box)
        crop = crop.resize((max(4, round(crop.width * scale)), max(4, round(crop.height * scale))), Image.Resampling.NEAREST)
        x = round((CELL - (right - left) * scale) / 2 + (box[0] - left) * scale)
        y = round(CELL - 5 - (bottom - box[1]) * scale)
        for row in range(5):
            sheet.alpha_composite(crop, (column * CELL + x, row * CELL + y))
    alpha = sheet.getchannel("A").point(lambda a: 255 if a >= 128 else 0)
    rgb = sheet.convert("RGB").quantize(colors=18, method=Image.Quantize.MEDIANCUT, dither=Image.Dither.NONE).convert("RGB")
    result = rgb.convert("RGBA")
    result.putalpha(alpha)
    validate_color(result, spec)
    # Actual frames must visibly animate, not be the same still copied 6 times.
    raw = [result.crop((c * CELL, 0, (c + 1) * CELL, CELL)).tobytes() for c in range(2, 8)]
    if len(set(raw)) < 4:
        raise ArtError("移动动作重复，尚未形成有效动画，未发布此形态。")
    if spec["species"] == "slime":
        boxes = [result.crop((c * CELL, 0, (c + 1) * CELL, CELL)).getbbox() for c in range(2, 8)]
        if max(box[3] for box in boxes) - min(box[3] for box in boxes) < 4:
            raise ArtError("史莱姆没有明显腾空，不能作为跳跃动画保存。")
        ratios = [(box[3]-box[1]) / (box[2]-box[0]) for box in boxes]
        if max(ratios) / min(ratios) < 1.3:
            raise ArtError("史莱姆缺少压缩和拉伸动作，未保存。")
    stream = io.BytesIO()
    result.save(stream, "PNG", optimize=True)
    return stream.getvalue()


def validate_color(sheet, spec):
    """Independently reject hue mistakes; never hide them by recoloring the model."""
    if spec["color"] is None:
        # Custom species may have multicolored markings. Their full palette is reviewed visually.
        return
    pixels = [pixel for pixel in sheet.crop((0, 0, SIZE, CELL)).getdata() if pixel[3] >= 128]
    hits = 0
    for red, green, blue, _ in pixels:
        hue, saturation, value = colorsys.rgb_to_hsv(red/255, green/255, blue/255)
        color = spec["color"]
        if ((color == "yellow" and .08 <= hue <= .20 and saturation >= .25)
                or (color == "green" and .18 <= hue <= .48 and saturation >= .2)
                or (color == "lavender" and .65 <= hue <= .88 and .1 <= saturation <= .65)
                or (color == "black" and value <= .45)
                or (color == "white" and value >= .65 and saturation < .25)
                or (color == "orange" and .03 <= hue <= .15 and saturation > .25)):
            hits += 1
        elif ((color == "blue" and .50 <= hue <= .70 and saturation >= .2)
              or (color == "pink" and (.80 <= hue <= .98) and saturation >= .1)
              or (color == "red" and (hue <= .05 or hue >= .96) and saturation >= .25)):
            hits += 1
    minimum = .35 if spec["color"] == "black" else .20
    if not pixels or hits / len(pixels) < minimum:
        raise ArtError("角色主色与描述不符，未发布此形态。原图已缓存，不自动付费重试。")


def review_prompt(spec):
    return ("Strictly inspect this ONE candidate sprite-sheet image, not its intended prompt. Expected character: "
            + spec["appearance"] + ". User-specific visual details: " + json.dumps(spec["description"], ensure_ascii=False)
            + ". Required movement: " + spec["motion"] +
            " Check species-specific features such as hooves, paws, wings or fins. "
            "Check eight complete same-character sprites in 4 columns and 2 rows. "
            "All animal profiles must point RIGHT or LEFT; we can mirror left-facing frames. Round slimes may face front. "
            "Choose two mild idle poses and six coherent locomotion poses, using every source frame once. "
            "Reject sitting/bipedal cats, pink yellow chicks, rodent-like slime, detached debris, dismemberment, "
            "inconsistent colors, missing legs or a mostly static movement cycle. Light gray borders/shadows can be removed. "
            "Return JSON only: sprite_count(int), layout_4x2(bool), species_correct(bool), requested_color_correct(bool), "
            "natural_anatomy(bool), movement_poses_correct(bool), character_consistent(bool), cohesive_pixel_style(bool), "
            "no_detached_debris(bool), frame_facings(8 strings right/left/front/back/unclear), idle_indices(2 unique "
            "ZERO-based indices), cycle_indices(6 unique ZERO-based indices in movement order), problems(short Chinese strings).")
