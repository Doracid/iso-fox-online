"""The 30 source frames used by the game's native fox animation."""
import io
import json
from pathlib import Path
import re

from PIL import Image, ImageChops, ImageDraw, ImageOps

from drawn_animation import ArtError, CELL, cutout, foreground, json_object, read_source_image


COLUMNS = 6
ROWS = 5
SIZE = (COLUMNS * CELL, ROWS * CELL)
MODE = "drawn-fox-sheet"
NEUTRAL_REFERENCE = Path(__file__).resolve().parent / "sprite_lab/neutral-reference.png"
ROLE_MARKER = "{{角色描述}}"
GENERIC_PROMPT = (
    "将参考图的 30 个灰块逐一替换成「{{角色描述}}」的 ISO 像素精灵。保持 5 行 6 列，"
    "每格一个完整角色，居中，四周留空。各帧保持同样的原创外观、比例和略俯视的机位。\n\n"
    "从上到下，五行分别画同一个角色的五个朝向。每行的整只角色在六帧里保持朝向一致。\n"
    "第 1 行向下，正面直朝镜头。\n"
    "第 2 行向右下，从斜前方看见正面和侧面。\n"
    "第 3 行向右，正侧面，角色的正前方指向画面右边。\n"
    "第 4 行向右上，从斜后方看见背面和侧面。\n"
    "第 5 行向上，正背对镜头，只看见背面。\n\n"
    "每行前 2 帧待机，后 4 帧画出适合该角色的连续移动。移动姿势逐帧变化，第 6 帧自然接回第 3 帧。"
    "成图只保留 30 个精灵，背景透明。"
)
RULE = (
    "根据玩家描述设计原创角色的像素精灵表。严格填满 5 行 6 列，每格一个完整角色、一个动作瞬间。"
    "五行从上到下依次为正面向下、斜向右下、侧面向右、斜向右上、背面向上。"
    "同一行里，头和身体始终保持该行朝向。每行第 1、2 格是待机，第 3 至 6 格依次组成一个连续的移动循环。"
    "输出透明背景，格外留空。"
)
FACINGS = ("down", "down_right", "right", "up_right", "up")
LABELS = ("正面向下", "斜向右下", "侧面向右", "斜向右上", "背面向上")
COMBAT_CLAUSE = r"(?:[左右]键|近战|远程|技能|攻击|伤害|攻速|射程|弹速|发射|喷射|冷却)"


def appearance_description(description):
    # Keep the player's wording for the subject and appearance. Remove clearly separated combat clauses.
    clauses = re.split(rf"\s*(?:[，,；;。\n]+|\s+(?={COMBAT_CLAUSE}))\s*", description.strip())
    return "，".join(part for part in clauses if part and not re.match(COMBAT_CLAUSE, part)) or description


def drawing_prompt(description):
    return "玩家描述：" + json.dumps(description, ensure_ascii=False) + "\n" + RULE


def gutter_cuts(projection, cells):
    length = projection.width * projection.height
    coverage = projection.tobytes()
    span = length / cells
    cuts = [0]
    for index in range(1, cells):
        center = round(index * span)
        radius = round(span * 0.20)
        # Allow the gutters of the reference sheet to fall slightly off an ideal grid.
        cut = min(range(center - radius, center + radius + 1),
                  key=lambda x: (max(coverage[x - 2:x + 2]), abs(x - center)))
        cuts.append(cut)
    return [*cuts, length]


def cutout_effect(tile, keep_opaque):
    try:
        tile, pixels, groups = foreground(tile, keep_opaque=keep_opaque)
    except ArtError as error:
        raise ArtError("缺少独立攻击特效，请只画清晰可见的特效。") from error
    largest = max(len(points) for points, _ in groups)
    if largest < 64:
        raise ArtError("特效轮廓太小或太淡，请加粗并扩大可见部分。")
    # Several separated claws or dust puffs can belong to the same effect.
    kept = {index for points, _ in groups if len(points) >= max(8, largest // 100) for index in points}
    tile.putdata([pixel if index in kept else (0, 0, 0, 0) for index, pixel in enumerate(pixels)])
    x0, y0, x1, y1 = tile.getbbox()
    if x0 < 2 or y0 < 2 or x1 > tile.width - 2 or y1 > tile.height - 2:
        raise ArtError("特效碰到了格子边界，请在四周留空。")
    return tile.crop((x0, y0, x1, y1))


def grid_cells(image, columns, rows):
    alpha = image.getchannel("A")
    keep_opaque = alpha.getextrema()[0] < 128
    if keep_opaque:
        mask = alpha.point(lambda value: 255 if value >= 128 else 0)
    else:
        red, green, blue = image.convert("RGB").split()
        light = ImageChops.lighter(ImageChops.lighter(red, green), blue)
        dark = ImageChops.darker(ImageChops.darker(red, green), blue)
        chroma = ImageChops.subtract(light, dark).point(lambda value: 255 if value > 14 else 0)
        mask = ImageChops.lighter(chroma, dark.point(lambda value: 255 if value < 120 else 0))
    row_cuts = gutter_cuts(mask.resize((1, image.height), Image.Resampling.BOX), rows)
    for row in range(rows):
        top, bottom = row_cuts[row:row + 2]
        strip = mask.crop((0, top, image.width, bottom))
        column_cuts = gutter_cuts(strip.resize((image.width, 1), Image.Resampling.BOX), columns)
        yield [image.crop((left, top, right, bottom)) for left, right in zip(column_cuts, column_cuts[1:])], keep_opaque


def effect_tile(crop, keep_opaque):
    tile = cutout_effect(crop, keep_opaque)
    return ImageOps.expand(ImageOps.pad(tile, (CELL - 4, CELL - 4), Image.Resampling.NEAREST,
                                        color=(0, 0, 0, 0)), border=1)


def slice_sheet(raw, *, square_canvas=False, fit_canvas=False, attack=False, recover_effects=False):
    image = read_source_image(raw)
    ratio = image.width / image.height
    square = square_canvas and abs(ratio - 1) <= 0.025
    if not fit_canvas and not square and abs(ratio - COLUMNS / ROWS) > 0.025:
        if square_canvas:
            raise ArtError("原图需要是正方形或接近 6∶5，才能切成 5 行 6 列。")
        raise ArtError("原图比例需要接近 6∶5，才能按狐狸图切成 5 行 6 列。")
    cells, effect_errors = [], {}
    for row, (crops, keep_opaque) in enumerate(grid_cells(image, COLUMNS, ROWS)):
        movement = set()
        tiles = []
        for column, crop in enumerate(crops):
            effect_cell = attack and column == COLUMNS - 1
            try:
                if effect_cell:
                    tile = effect_tile(crop, keep_opaque)
                else:
                    tile = cutout(crop, require_single=True, keep_opaque=keep_opaque)
                    if square or fit_canvas:
                        tile = ImageOps.pad(tile, (CELL - 2, CELL - 2), Image.Resampling.NEAREST, color=(0, 0, 0, 0))
                    else:
                        tile = tile.resize((CELL - 2, CELL - 2), Image.Resampling.NEAREST)
            except ArtError as error:
                detail = f"第 {row + 1} 行第 {column + 1} 格：{error}"
                if not effect_cell or not recover_effects:
                    raise ArtError(detail) from error
                effect_errors[row] = detail
                tile = None
            tiles.append(tile)
            if not effect_cell and (attack or column >= 2):
                movement.add(tile.tobytes())
        if len(movement) < 2:
            raise ArtError(f"第 {row + 1} 行的动作帧完全相同。")
        cells.append(tiles)
    return cells, effect_errors


def pack_sheet(cells):
    sheet = Image.new("RGBA", SIZE)
    for row, tiles in enumerate(cells):
        for column, tile in enumerate(tiles):
            if tile is not None:
                sheet.alpha_composite(tile, (column * CELL + 1, row * CELL + 1))
    colors = 64
    palette = sheet.convert("RGB").quantize(colors=colors, method=Image.Quantize.MEDIANCUT, dither=Image.Dither.NONE)
    table = palette.getpalette()[:colors * 3]
    palette.putpalette(table + [0] * ((colors + 1) * 3 - len(table)))
    transparent = sheet.getchannel("A").point(lambda value: 255 if value < 128 else 0)
    palette.paste(colors, mask=transparent)
    output = io.BytesIO()
    palette.save(output, "PNG", transparency=colors, optimize=True, bits=8)
    return output.getvalue()


def normalize_sheet(raw, **options):
    cells, _ = slice_sheet(raw, **options)
    return pack_sheet(cells)


def png_bytes(image):
    output = io.BytesIO()
    image.save(output, "PNG")
    return output.getvalue()


def attack_reference(raw):
    # Use one original pose per direction so the drawing reference doesn't imply six body frames.
    image = read_source_image(raw)
    size = 208
    reference = Image.new("RGBA", (size * COLUMNS, size * ROWS), "white")
    ink = ImageDraw.Draw(reference)
    for row, (crops, _) in enumerate(grid_cells(image, COLUMNS, ROWS)):
        pose = ImageOps.contain(crops[0], (size - 18, size - 18), Image.Resampling.LANCZOS)
        for column in range(COLUMNS - 1):
            reference.alpha_composite(pose, (column * size + (size - pose.width) // 2,
                                             row * size + (size - pose.height) // 2))
        x, y = (COLUMNS - 1) * size, row * size
        ink.rounded_rectangle((x + 50, y + 50, x + size - 50, y + size - 50), radius=12, fill="#ddd0e8")
    return png_bytes(reference)


def effect_reference(missing):
    columns = 1 if len(missing) == 1 else 2
    rows = (len(missing) + columns - 1) // columns
    size = 480
    reference = Image.new("RGBA", (columns * size, rows * size), "white")
    ink = ImageDraw.Draw(reference)
    for index in range(len(missing)):
        x, y = index % columns * size, index // columns * size
        ink.rounded_rectangle((x + 104, y + 104, x + size - 104, y + size - 104), radius=20, fill="#ddd0e8")
    return png_bytes(reference), columns, rows


def fill_effect_cells(cells, missing, raw, columns, rows):
    tiles = [(crop, opaque) for crops, opaque in grid_cells(read_source_image(raw), columns, rows) for crop in crops]
    for row, (crop, opaque) in zip(sorted(missing), tiles):
        try:
            cells[row][-1] = effect_tile(crop, opaque)
        except ArtError as error:
            raise ArtError(f"{LABELS[row]}补绘特效未通过：{error}") from error


def review_prompt(description):
    return (
        f"核对这张角色精灵表是否符合玩家描述 {json.dumps(description, ensure_ascii=False)}。"
        "报告实际角色数量和每格实际朝向，先从左到右再从上到下。只按头和身体判断，朝向不清楚填 unclear。"
        "命名 down 正面、down_right 前侧向右、right 右侧、up_right 后侧向右、up 正背、"
        "down_left 前侧向左、left 左侧、up_left 后侧向左。判断前两格是否待机、后四格是否构成符合该角色的移动循环。"
        "只返回 JSON，字段 sprite_count 为整数，frame_facings 为按行分组的字符串数组，"
        "matches_description、same_character 为布尔值，idle_then_move 为逐行的布尔数组。"
    )


def subject_review_prompt(subject):
    return (
        f"逐格检查这张像素图集。玩家要操控的唯一主体是 {json.dumps(subject, ensure_ascii=False)} 本体。"
        "检查本体轮廓是否符合该词，以及任何一格里是否出现了额外的人、骑手、驾驶员、乘客或其他独立角色。"
        "把车座、车灯、车把等本体部件按部件判断。观察图片里的实际内容。"
        "仅返回 JSON，字段 matches_subject、has_extra_characters 均为布尔值。"
    )


def validate_subject_review(text, subject):
    try:
        report = json_object(text)
    except (TypeError, ValueError) as error:
        raise ArtError("主体视觉检查未返回可读取的结果。") from error
    if type(report.get("matches_subject")) is not bool or type(report.get("has_extra_characters")) is not bool:
        raise ArtError("主体视觉检查需要明确的主体匹配和额外角色结论。")
    if not report["matches_subject"] or report["has_extra_characters"]:
        raise ArtError(f"图集未保持「{subject}」本体。每格只画物体自身，去掉额外角色。")
    return {"主体": subject, "matches_subject": True, "has_extra_characters": False}


def validate_review(text):
    try:
        review = json_object(text)
    except (TypeError, ValueError) as error:
        raise ArtError("视觉检查未返回可读取的结果。") from error
    if review.get("sprite_count") != ROWS * COLUMNS:
        raise ArtError("视觉检查未确认 30 个完整精灵。")
    if review.get("matches_description") is not True or review.get("same_character") is not True:
        raise ArtError("图集中的角色与玩家描述不符，或不同帧的角色不一致。")
    rows = review.get("frame_facings")
    if not isinstance(rows, list) or len(rows) != ROWS:
        raise ArtError("视觉检查未给出五行朝向。")
    phases = review.get("idle_then_move")
    if not isinstance(phases, list) or len(phases) != ROWS:
        raise ArtError("视觉检查未给出五行动作结论。")
    for index, (row, expected, phase) in enumerate(zip(rows, FACINGS, phases)):
        if row != [expected] * COLUMNS:
            raise ArtError(f"第 {index + 1} 行应为{LABELS[index]}，有帧朝向不符或不清楚。")
        if phase is not True:
            raise ArtError(f"第 {index + 1} 行缺少两帧待机或完整的四帧移动。")
