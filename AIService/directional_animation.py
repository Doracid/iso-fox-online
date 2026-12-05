"""Row order shared with FormAtlas and FoxAnimator. No view is synthesized by mirroring."""
import io
import json

from PIL import Image, ImageChops, ImageOps

from drawn_animation import (
    ArtError, CELL, SIZE, MultipleSprites, cutout, cutout_pair, layout_prompt, read_source_image, source_tiles, validate_color,
)


VIEWS = {
    "down": ("向下", "direct front view, facing the viewer; show the face"),
    "down_right": ("右下", "front three-quarter view moving toward the lower right; show front and side"),
    "right": ("向右", "side profile, head points horizontally right"),
    "up_right": ("右上", "rear three-quarter view moving toward the upper right; show back and side"),
    "up": ("向上", "direct rear view moving away from the viewer; show the back, no visible eyes or muzzle"),
    "up_left": ("左上", "rear three-quarter view moving toward the upper left; show back and side"),
    "left": ("向左", "side profile, head points horizontally left"),
    "down_left": ("左下", "front three-quarter view moving toward the lower left; show front and side"),
}
REFERENCE_VIEW = "down_right"


def drawing_prompt(spec, view, use_reference):
    # Preserve the existing per-species poses and layout, replacing its default camera angle.
    layout = json.loads(layout_prompt(spec))
    facing = VIEWS[view][1]
    for item in [layout["summary"], *layout["items"]]:
        caption = item["caption"].replace("Side/three-quarter view facing RIGHT.", "Slightly elevated orthographic camera.")
        caption = caption.replace(", face right", "").replace("pointing RIGHT", "pointing in the required direction")
        item["caption"] = f"Required view for every sprite: {facing}. {caption}"
    layout["summary"]["caption"] += (
        " Exactly eight characters total: four per row, one complete character and one frozen pose in each cell. "
        "The gait alternates across successive cells. Never put two poses, duplicates, or a comparison pair inside one cell."
    )
    for item in layout["items"]:
        item["caption"] += " Single complete sprite, single pose, centered in this box."
    if not use_reference:
        return json.dumps(layout, ensure_ascii=False)
    # The edit model expects natural language and a real character reference.
    poses = "\n".join(f"{i + 1}. {pose.replace(', face right', '')}" for i, pose in enumerate(spec["poses"]))
    return (layout["summary"]["caption"] + " Redraw the attached character in the requested view. "
            "Keep its markings, body proportions, clothing and accessories on the same anatomical side. "
            "The attached sheet gives identity and pixel style. Draw eight new poses for the requested facing, "
            "never retain the reference camera angle or mirror its accessories. Retain the 4-column 2-row grid. "
            f"Only draw {facing} in all eight cells. Pose order, left to right then top to bottom:\n{poses}")


def review_prompt(spec, view, has_reference):
    reference = (
        "Image 1 is the candidate. Image 2 is the original identity sheet. matches_reference is true only if "
        "species, shape, color, markings and anatomical placement of accessories agree across views."
        if has_reference else "Image 1 is the initial character sheet. matches_reference is true if its identity is consistent."
    )
    return (
        f"Inspect the actual candidate pixel art. Exact player description: {json.dumps(spec['description'], ensure_ascii=False)}. "
        f"Expected movement: {spec['motion']} Required screen facing: {view} ({VIEWS[view][1]}). "
        "Count all character instances in the candidate, even if multiple sprites share a cell. "
        "Check each sprite independently. For frame_facings report the direction you actually see using "
        f"{', '.join(VIEWS)}, or unclear. Distinguish profile, rear three-quarter, front three-quarter, and direct views. "
        "Check natural anatomy, readable poses, desired color and accessories. Treat detached image debris as a defect, "
        "but faint gray removable outlines around cells or a ground shadow are not part of the character. "
        "Select two idle poses and six movement poses in cycle order, each source index used exactly once. "
        + reference + " Return only JSON with sprite_count (integer); boolean fields layout_4x2, species_correct, "
        "requested_color_correct, natural_anatomy, movement_poses_correct, character_consistent, cohesive_pixel_style, "
        "no_detached_debris, matches_reference; frame_facings (8 strings); idle_indices (2 zero-based integers); "
        "cycle_indices (6 zero-based integers); problems (short Chinese strings)."
    )


def view_frames(raw):
    """Recover only a regular sheet with two full sprites in each of its eight slots."""
    image = read_source_image(raw)
    tiles = list(source_tiles(image))
    try:
        return [cutout(tile, require_single=True) for tile in tiles], raw
    except MultipleSprites as error:
        try:
            pairs = [cutout_pair(tile) for tile in tiles]
        except ArtError:
            raise error from None

    for first, second in pairs:
        a, b = first.getbbox(), second.getbbox()
        for axis in range(2):
            size_a, size_b = a[axis + 2] - a[axis], b[axis + 2] - b[axis]
            if min(size_a, size_b) < max(size_a, size_b) * 0.65:
                raise MultipleSprites("动作格里有多个大小不一致的角色，无法提取完整的 8 帧。")

    # Use one consistent lane and prefer the one with more silhouette changes in the movement poses.
    # Keep the original vertical offsets so airborne poses remain airborne.
    def movement_variation(frames):
        masks = [frame.getchannel("A").resize((56, 64), Image.Resampling.NEAREST) for frame in frames[2:]]
        return sum(sum(ImageChops.difference(a, b).histogram()[96:]) for a, b in zip(masks, masks[1:]))

    lanes = []
    for lane in zip(*pairs):
        centered = []
        for frame in lane:
            left, _, right, _ = frame.getbbox()
            translated = Image.new("RGBA", frame.size)
            translated.alpha_composite(frame, ((frame.width - left - right) // 2, 0))
            centered.append(translated)
        lanes.append(centered)
    frames = max(lanes, key=movement_variation)
    width, height = frames[0].size
    sheet = Image.new("RGBA", (width * 4, height * 2), "white")
    for index, frame in enumerate(frames):
        sheet.alpha_composite(frame, (index % 4 * width, index // 4 * height))
    output = io.BytesIO()
    sheet.convert("RGB").save(output, "PNG")
    return frames, output.getvalue()


def pack_atlas(views, spec):
    if set(views) != set(VIEWS):
        raise ArtError("八个方向的动画尚未收齐。")
    normalized = {
        view: [frame.resize((336, 384), Image.Resampling.NEAREST) for frame in views[view]]
        for view in VIEWS
    }
    if any(len(frames) != 8 for frames in normalized.values()):
        raise ArtError("每个方向需要两帧待机和六帧移动。")
    bounds = {view: [frame.getbbox() for frame in frames] for view, frames in normalized.items()}
    if any(box is None for boxes in bounds.values() for box in boxes):
        raise ArtError("有方向缺少完整角色。")
    # Align across views, but retain the height difference between grounded and airborne poses in each view.
    extents = {view: (min(b[0] for b in boxes), min(b[1] for b in boxes),
                      max(b[2] for b in boxes), max(b[3] for b in boxes)) for view, boxes in bounds.items()}
    extent = max(max(r - l, b - t) for l, t, r, b in extents.values())
    scale = 42 / extent
    atlas = Image.new("RGBA", (SIZE, SIZE))
    identities = set()
    for row, view in enumerate(VIEWS):
        left, _, right, bottom = extents[view]
        tiles = []
        for frame, box in zip(normalized[view], bounds[view]):
            crop = frame.crop(box)
            crop = crop.resize((max(1, round(crop.width * scale)), max(1, round(crop.height * scale))),
                               Image.Resampling.NEAREST)
            tile = Image.new("RGBA", (CELL, CELL))
            x = round((CELL - (right - left) * scale) / 2 + (box[0] - left) * scale)
            y = round(CELL - 5 - (bottom - box[1]) * scale)
            tile.alpha_composite(crop, (x, y))
            tiles.append(tile)
        moving = tiles[2:]
        if any(tile.getbbox() is None for tile in tiles):
            raise ArtError(f"{VIEWS[view][0]}有精灵在缩放后不可见。")
        if len({tile.tobytes() for tile in moving}) < 4:
            raise ArtError(f"{VIEWS[view][0]}缺少有效移动帧。")
        if spec["species"] == "slime":
            boxes = [tile.getbbox() for tile in moving]
            ratios = [(b - t) / (r - l) for l, t, r, b in boxes]
            if max(box[3] for box in boxes) - min(box[3] for box in boxes) < 4 or max(ratios) / min(ratios) < 1.3:
                raise ArtError(f"{VIEWS[view][0]}的史莱姆缺少明显腾空或压缩。")
        # Compare each cropped sequence before placement so moving it on the canvas doesn't count as a new view.
        contents = [tile.crop(tile.getbbox()) for tile in tiles]
        signature = tuple((tile.size, tile.tobytes()) for tile in contents)
        mirrored = tuple((tile.size, ImageOps.mirror(tile).tobytes()) for tile in contents)
        if signature in identities or mirrored in identities:
            raise ArtError(f"{VIEWS[view][0]}重复使用了其他方向的图像。")
        identities.add(signature)
        for column, tile in enumerate(tiles):
            atlas.alpha_composite(tile, (column * CELL, row * CELL))
    validate_color(atlas, spec)
    # Store RGB as a common indexed palette, reserving a separate slot for transparency.
    palette = atlas.convert("RGB").quantize(colors=18, method=Image.Quantize.MEDIANCUT, dither=Image.Dither.NONE)
    palette.paste(18, mask=atlas.getchannel("A").point(lambda alpha: 255 if alpha < 128 else 0))
    stream = io.BytesIO()
    palette.save(stream, "PNG", transparency=18, optimize=True, bits=8)
    return stream.getvalue()
