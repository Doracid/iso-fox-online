"""Author the bundled pixel-art forms from local drawings and the existing fox atlas."""
import base64
import io
import json
import math
from pathlib import Path
import struct
import uuid
import zlib

from PIL import Image, ImageDraw


ROOT = Path(__file__).resolve().parents[2]
OUTPUT = ROOT / "Assets" / "Resources" / "DefaultForms"
CELL = 52
FACINGS = ((0, 1), (0.71, 0.71), (1, 0), (0.71, -0.71), (0, -1))
INK = "#253138"


class Pixels:
    def __init__(self, x, y):
        self.image = Image.new("RGBA", (CELL, CELL))
        self.draw = ImageDraw.Draw(self.image)
        self.x, self.y = x, y

    def point(self, x, y):
        return self.x + round(x), self.y + round(y)

    def poly(self, points, color, outline=None):
        self.draw.polygon([self.point(x, y) for x, y in points], fill=color, outline=outline)

    def rect(self, x, y, w, h, color):
        self.draw.rectangle((self.point(x, y), self.point(x + w - 1, y + h - 1)), fill=color)

    def oval(self, x, y, w, h, color, outline=None):
        self.draw.ellipse((self.point(x, y), self.point(x + w - 1, y + h - 1)), fill=color, outline=outline)

    def line(self, points, color, width=1):
        self.draw.line([self.point(x, y) for x, y in points], fill=color, width=width)


def celadon(p, face, step, action, beat):
    side = face in (1, 2, 3)
    shadow, shade, jade, gloss = "#224751", "#408481", "#85c8aa", "#e3f4ce"
    if side:
        p.oval(-21, -25, 15, 16, shade, INK)
        p.oval(-18, -22, 9, 10, (0, 0, 0, 0), shadow)
        p.line([(-19, -21), (-18, -23), (-13, -24)], jade, 2)
    else:
        p.oval(-12, -34, 24, 20, shade, INK)
        p.oval(-8, -31, 16, 16, (0, 0, 0, 0), shadow)
        p.line([(-8, -30), (-4, -33), (4, -33), (8, -30)], jade, 2)
    if side:
        lift = -2 if action == "ranged" and beat == 2 else 0
        p.poly([(6, -22), (14, -22 + lift), (20, -26 + lift), (22, -25 + lift),
                (21, -21 + lift), (16, -15), (8, -13)], jade, INK)
        p.line([(11, -21), (15, -20), (20, -24 + lift)], gloss, 2)
        p.rect(19, -25 + lift, 3, 2, shadow)
    p.oval(-15, -24, 31, 24, shade, INK)
    p.oval(-13, -23, 24, 18, jade)
    p.poly([(-12, -16), (-9, -20), (-1, -22), (3, -20), (-3, -18), (-8, -15)], "#bce8c2")
    p.line([(-12, -9), (-8, -5), (1, -4), (9, -6), (12, -10)], "#356a70", 2)
    p.line([(-8, -8), (-4, -7), (0, -9), (4, -7), (9, -9)], "#d4eabc")
    if face < 4:
        dx = 6 if side else 0
        p.rect(dx - 5, -15, 3, 3, INK)
        if face < 2:
            p.rect(dx + 2, -15, 3, 3, INK)
        p.rect(dx - 4, -15, 1, 1, gloss)
        p.rect(dx, -11, 2, 1, shadow)
    if not side and face == 0:
        p.oval(-5, -11, 10, 8, "#5eafa0", INK)
        p.oval(-3, -10, 6, 3, jade)
        p.rect(-2, -5, 4, 1, shadow)
    elif face == 4:
        p.oval(-5, -29, 10, 9, jade, INK)
        p.rect(-2, -28, 4, 2, shadow)
    p.oval(-12, -28, 25, 9, shadow, INK)
    p.oval(-11, -28, 23, 6, jade, INK)
    p.line([(-8, -25), (-3, -27), (6, -26)], gloss)
    p.oval(-3, -32, 7, 5, jade, INK)
    p.rect(-1, -31, 3, 1, gloss)


def lantern(p, face, step, action, beat):
    brass, gold, dark, amber = "#a9643d", "#e7b663", "#39394e", "#dd773c"
    shift = 3 if face in (1, 2, 3) else 0
    glow = "#fff3aa" if action == "ranged" and beat == 2 else "#ffe08a"
    p.oval(-5 + shift, -37, 11, 12, brass, INK)
    p.oval(-2 + shift, -34, 5, 6, (0, 0, 0, 0), dark)
    p.poly([(-13, -26), (-10, -29), (shift, -32), (11, -28), (14, -24),
            (7, -21), (-9, -22)], dark, INK)
    p.line([(-10, -26), (-3, -28), (shift + 3, -29), (10, -25)], gold, 2)
    p.poly([(-12, -24), (11, -24), (13, -9), (10, -5), (-9, -5), (-13, -9)], amber, INK)
    p.poly([(-10, -22), (7 + shift, -22), (9 + shift, -10), (6, -7), (-7, -7), (-10, -10)], gold)
    p.poly([(-7, -19), (-1, -21), (4 + shift, -20), (7, -10), (-5, -10)], glow)
    p.line([(-10, -21), (-9, -9)], brass, 2)
    p.line([(8 + shift // 2, -22), (9 + shift // 2, -9)], dark, 2)
    center = 2 if face in (1, 2, 3) else 0
    if face >= 3:
        p.line([(center - 6, -21), (center - 5, -13), (center - 1, -9),
                (center + 4, -14), (center + 5, -21)], dark, 2)
        p.line([(center - 3, -19), (center + 2, -11)], "#f59c4e")
    else:
        p.rect(center - 4, -16, 2, 4, dark)
        if face != 2:
            p.rect(center + 3, -16, 2, 4, dark)
        p.rect(center, -12, 2, 1, "#955233")
    p.poly([(-13, -8), (12, -8), (10, -4), (5, -3), (-7, -3), (-12, -5)], dark, INK)
    p.line([(-10, -6), (8, -6)], gold, 2)
    p.line([(0, -3), (-1 + step, -1), (step, 1)], brass, 2)
    p.rect(step, 1, 2, 2, "#ffd075")


def rock(p, face, step, action, beat):
    stone, light, dark, moss = "#687b80", "#aebcb0", "#455360", "#83a469"
    arm = 0 if not action else (-2, -4, 4, 2, 0)[beat]
    face_x = (0, 4, 5, 5, 0)[face]
    p.poly([(-14, -11 - step), (-3, -13 - step), (-3, -3 - step), (-7, -1 - step), (-15, -1 - step)],
           dark, INK)
    p.poly([(2, -12 + step), (12, -12 + step), (15, -5 + step), (12, -1 + step),
            (4, -1 + step), (1, -5 + step)], stone, INK)
    p.line([(5, -3 + step), (12, -4 + step)], light, 2)
    p.poly([(-13, -26), (-5, -29), (9, -28), (15, -23), (14, -13), (10, -7),
            (-9, -7), (-15, -13)], stone, INK)
    p.poly([(-12, -24), (-6, -27), (8, -25), (11, -21), (-7, -20)], light)
    p.poly([(-16, -25), (-11, -25), (-7, -20), (-8, -11), (-14, -9), (-20, -14), (-20, -20)],
           dark, INK)
    p.poly([(-19, -20), (-16, -23), (-12, -22), (-10, -19), (-15, -16), (-19, -17)], stone)
    p.poly([(12, -25 + arm), (17, -24 + arm), (21, -19 + arm), (20, -12 + arm),
            (15, -9 + arm), (10, -14 + arm)], stone, INK)
    p.line([(14, -23 + arm), (18, -21 + arm), (19, -18 + arm)], light, 2)
    p.poly([(face_x - 10, -32), (face_x - 5, -36), (face_x + 5, -36), (face_x + 9, -32),
            (face_x + 8, -26), (face_x + 2, -23), (face_x - 7, -24), (face_x - 10, -28)],
           stone, INK)
    p.line([(face_x - 7, -32), (face_x - 4, -34), (face_x + 5, -34)], light, 2)
    p.rect(face_x - 3, -34, 7, 2, moss)
    p.rect(face_x - 7, -23, 3, 3, moss)
    if face < 3:
        p.rect(face_x + 2, -29, 5, 3, dark)
        p.rect(face_x + 3, -29, 3, 1, "#ffd187")
        if face < 2:
            p.rect(face_x - 6, -29, 4, 2, "#ffd187")
    else:
        p.line([(face_x + 3, -33), (face_x, -29), (face_x + 2, -25)], dark)
    drum_x = (0, 4, 6, -3, 0)[face]
    if face < 3:
        p.oval(drum_x - 9, -20, 18, 14, "#9c6148", INK)
        p.oval(drum_x - 9, -21, 18, 9, "#edbd80", INK)
        p.line([(drum_x - 5, -12), (drum_x - 2, -8), (drum_x + 2, -13), (drum_x + 5, -9)], "#e6b787")
    else:
        p.poly([(-10, -22), (-7, -24), (6, -23), (10, -20), (8, -10), (-6, -10)],
               dark, INK)
        p.line([(-8, -21), (7, -12)], moss, 2)
        p.line([(-6, -22), (8, -20)], light)
    hammer_x, hammer_y = (18, -24)
    if action:
        hammer_x, hammer_y = ((18, -25), (14, -34), (17 if face in (1, 2, 3) else 8, -5),
                              (16, -15), (18, -24))[beat]
    p.line([(13, -14 + arm), (hammer_x, hammer_y)], INK, 4)
    p.line([(13, -14 + arm), (hammer_x, hammer_y)], "#c69363", 2)
    p.poly([(hammer_x - 5, hammer_y), (hammer_x - 3, hammer_y - 3), (hammer_x + 3, hammer_y - 3),
            (hammer_x + 5, hammer_y), (hammer_x + 4, hammer_y + 3), (hammer_x - 2, hammer_y + 4)], light, INK)
    p.line([(hammer_x - 3, hammer_y + 2), (hammer_x + 3, hammer_y + 2)], stone)


def wheel(p, x, y, radius, phase=0):
    p.oval(x - radius, y - radius, radius * 2 + 1, radius * 2 + 1, "#9c5838", INK)
    p.oval(x - radius + 2, y - radius + 2, radius * 2 - 3, radius * 2 - 3, "#f4be6f", "#713f46")
    p.oval(x - 2, y - 2, 5, 5, "#494857", INK)
    for index in range(4):
        angle = index * math.pi / 2 + phase
        px, py = round(x + math.cos(angle) * (radius - 2)), round(y + math.sin(angle) * (radius - 2))
        p.rect(px, py, 2, 2, "#fce6a4")


def mouse(p, face, step, action, beat):
    tan, fur, pale, cloth = "#b68464", "#dbad88", "#f9d7ac", "#4aa6a1"
    dx = (0, 3, 6, 5, 0)[face]
    tail = [(-7, -6), (-13, -4), (-19, -6 + step), (-22, -10 + step), (-21, -13 + step)]
    p.line(tail, INK, 4)
    p.line(tail, "#d9897d", 2)
    p.oval(-12, -7 - step, 10, 7, tan, INK)
    p.oval(2, -7 + step, 10, 7, tan, INK)
    p.oval(-13, -22, 27, 19, tan, INK)
    p.oval(-9, -19, 18, 14, pale)
    p.oval(dx - 13, -34, 12, 14, tan, INK)
    p.oval(dx - 10, -31, 7, 8, "#e8a199")
    p.oval(dx + 2, -34, 13, 15, tan, INK)
    p.oval(dx + 5, -31, 8, 8, "#e8a199")
    p.oval(dx - 11, -28, 23, 18, fur, INK)
    p.line([(dx - 7, -25), (dx - 3, -27), (dx + 3, -27)], pale, 2)
    if face < 3:
        p.oval(dx + (3 if face == 2 else -6), -21, 9 if face == 2 else 15, 9, pale)
        p.rect(dx + (6 if face == 2 else 4), -21, 2, 3, INK)
        if face < 2:
            p.rect(dx - 5, -21, 2, 3, INK)
        tip = dx + (12 if face == 2 else 1)
        p.rect(tip, -16, 3, 2, "#683e50")
    else:
        p.line([(dx - 5, -23), (dx + 1, -21), (dx + 4, -23)], tan, 2)
    p.poly([(-10, -16), (-4, -13), (5, -13), (11, -17), (13, -14), (7, -10),
            (2, -10), (-6, -10), (-12, -13)], cloth, INK)
    p.poly([(-6, -12), (-12, -7 + step), (-15, -9 + step), (-10, -13)], "#7bc8b1", INK)
    if action == "melee":
        paw = (-2, 1, 8, 4, 0)[beat] * (1 if face in (1, 2, 3) else 0.55)
        p.oval(7 + paw, -15, 8, 6, pale, INK)
    if action != "ranged" or beat < 2:
        wheel(p, 13 if face < 4 else 10, -10 if face < 3 else -14, 8, step * .4)


PAINTERS = {"Celadon": celadon, "Firefly": lantern, "RockDrum": rock, "WheelMouse": mouse}


def character(name, face, frame, action=None):
    dx, dy = FACINGS[face]
    step = (0, 0, -1, 0, 1, 0)[frame]
    x, y = 26, 43
    if not action:
        if name in ("Celadon", "Firefly"):
            y += (0, -1, 0, -2, 0, -1)[frame]
            x += step
    elif name == "Celadon" and action == "melee":
        y += (0, -6, 0, 0, -1)[frame]
    else:
        lean = (0, -2, 3, 2, 0)[frame]
        x += round(lean * dx / 3)
        y += (0, -2, 0, 1, 0)[frame] + round(lean * dy / 2)
    p = Pixels(x, y)
    PAINTERS[name](p, face, step, action, min(frame, 4))
    if name == "Firefly" and action == "melee":
        angle = (0, -12, 20, 10, 0)[frame] * (1 if face in (0, 1, 2) else -1)
        return p.image.rotate(angle, resample=Image.Resampling.NEAREST, center=(26, 31))
    return p.image


def effect_frame(name, face, action):
    p = Pixels(26, 26)
    dx, dy = FACINGS[face]

    def arc(points, color, border=None):
        p.poly([(u * dx - v * dy, u * dy + v * dx) for u, v in points], color, border)

    if name == "RockDrum" or (action == "melee" and name == "Celadon"):
        colors = ("#77ad9b", "#def2bc") if name == "Celadon" else ("#a88962", "#f6daa5")
        p.oval(-17, -17, 35, 35, None, colors[0])
        p.oval(-15, -15, 31, 31, None, colors[1])
        for x, y in ((-14, -13), (14, 13), (-13, 14), (13, -14)):
            p.rect(x, y, 3, 3, colors[0])
    elif action == "melee":
        dark, light = ("#e8924b", "#fff0a5") if name == "Firefly" else ("#4a9290", "#b9f2ce")
        arc([(-9, -16), (3, -17), (10, -12), (14, -5), (14, 6),
             (8, 14), (-4, 17), (2, 9), (6, 1), (5, -8)], dark)
        arc([(-8, -16), (2, -16), (8, -11), (12, -5), (12, 5), (7, 12),
             (-3, 16), (4, 9), (8, 2), (7, -7)], light)
        arc([(0, 16), (5, 16), (7, 18), (1, 19)], dark)
    elif name == "Celadon":
        arc([(-17, 0), (-9, -3), (-5, -7), (3, -9), (11, -5), (17, 0),
             (11, 5), (3, 9), (-5, 7), (-9, 3)], "#42bcdc", "#174b68")
        arc([(-8, 0), (-3, -5), (4, -6), (12, -2), (8, 3), (1, 6)], "#75e3ef")
        arc([(-3, -3), (3, -5), (9, -2), (3, 0)], "#e2ffff")
        arc([(-21, -3), (-18, -5), (-14, -4), (-16, -1)], "#83e4ed")
        arc([(-19, 4), (-15, 2), (-12, 4), (-16, 6)], "#55cde3")
    elif name == "Firefly":
        arc([(-15, 0), (-7, -4), (-3, -2), (4, -7), (5, -3), (11, 0), (5, 3),
             (4, 7), (-3, 3), (-7, 4)], "#e99a44", "#994527")
        arc([(-5, 0), (1, -3), (5, -2), (8, 0), (3, 2)], "#fff3a6")
        arc([(-15, -5), (-12, -6), (-9, -4), (-12, -3)], "#fac263")
    else:
        wheel(p, 0, 0, 13, face * .6)
        arc([(-20, 0), (-15, -4), (-12, -3), (-17, 1)], "#f5d183")
        arc([(11, 7), (15, 5), (16, 8), (12, 10)], "#fce6a4")
    return p.image


def sheet(name, action=None):
    out = Image.new("RGBA", (6 * CELL, 5 * CELL))
    for face in range(5):
        for frame in range(6):
            cell = effect_frame(name, face, action) if action and frame == 5 else character(name, face, frame, action)
            alpha = cell.getchannel("A")
            left, top, right, bottom = alpha.getbbox()
            assert 0 < left < right < CELL and 0 < top < bottom < CELL, (name, action, face, frame)
            out.paste(cell, (frame * CELL, face * CELL))
    return out


def png(image):
    target = io.BytesIO()
    image.save(target, format="PNG", optimize=True)
    return target.getvalue()


def skill(asset, kind, name, origin, motion, effect, timing, **extra):
    windup, active, recovery, cooldown, damage = timing
    anchors = ({
        "Celadon": ((.50, .24), (.86, .41), (.87, .44), (.85, .49), (.50, .55)),
        "Firefly": ((.50, .36), (.69, .46), (.73, .46), (.69, .48), (.50, .49)),
        "RockDrum": ((.50, .16),) * 5,
        "WheelMouse": ((.70, .25), (.78, .26), (.82, .31), (.78, .33), (.68, .29)),
    }[asset] if kind == "ranged" else ((.50, .22), (.58, .29), (.66, .31), (.57, .34), (.50, .35)))
    values = dict(enabled=True, name=name, origin=origin, motion=motion, effect=effect, windup=windup,
                  active=active, recovery=recovery, cooldown=cooldown, damage=damage, eventFrame=2,
                  knockback=0, effects=[], anchors=[dict(x=x, y=y) for x, y in anchors])
    values.update(dict(flight="straight", speed=32, radius=.23, distance=20, limitedRange=False) if kind == "ranged"
                  else dict(action="normal", shape="sector", reach=1.6, angle=105, radius=.2, placement="body"))
    values.update(extra)
    values["sheet"] = base64.b64encode(png(sheet(asset, kind))).decode("ascii")
    return values


def role(asset, role_name, style, health, move, melee, ranged):
    data = dict(version=3, role=role_name, style=style, health=health, move=move, melee=melee, ranged=ranged)
    image = png(sheet(asset))
    payload = b"fcMb" + json.dumps(data, ensure_ascii=False, separators=(",", ":")).encode()
    packed = image[:-12] + struct.pack(">I", len(payload)-4) + payload + struct.pack(">I", zlib.crc32(payload)) + image[-12:]
    assert len(packed) < 384 * 1024
    write(asset, packed)


def write(name, data):
    path = OUTPUT / f"{name}.bytes"
    path.write_bytes(data)
    meta = path.with_suffix(".bytes.meta")
    if not meta.exists():
        meta.write_text(f"fileFormatVersion: 2\nguid: {uuid.uuid4().hex}\nTextScriptImporter:\n  externalObjects: {{}}\n"
                        "  userData: \n  assetBundleName: \n  assetBundleVariant: \n", encoding="ascii")


def main():
    OUTPUT.mkdir(parents=True, exist_ok=True)
    meta = OUTPUT.with_suffix(".meta")
    if not meta.exists():
        meta.write_text(f"fileFormatVersion: 2\nguid: {uuid.uuid4().hex}\nfolderAsset: yes\n", encoding="ascii")
    fox_path = ROOT / "Assets" / "Art" / "Fox" / "FoxAtlas.png"
    with Image.open(fox_path) as fox:
        assert fox.size == (6 * CELL, 5 * CELL)
    write("Fox", fox_path.read_bytes())
    role("Celadon", "tank", "control", 136, .91,
         skill("Celadon", "melee", "壶底砸", "壶底", "轻跳后用壶底砸地", "青瓷碎尘与贴地冲击圈",
               (.19, .12, .19, .90, 17), shape="circle", reach=1.55, angle=360, placement="ground", knockback=.45,
               effects=[dict(kind="shield", trigger="release", duration=1.2, strength=13)]),
         skill("Celadon", "ranged", "水弹", "壶嘴", "壶身前倾，从壶嘴喷出水弹", "亮青蓝水滴弹体、深蓝描边、白色高光和细小水滴尾迹",
               (.12, .10, .15, 1.22, 18), speed=32, radius=.30, aimedImpact=True,
               effects=[dict(kind="ground", trigger="impact", duration=3, radius=1.40, strength=.32)]))
    role("Firefly", "shooter", "damageOverTime", 91, 1.02,
         skill("Firefly", "melee", "灯罩横扫", "灯罩边缘", "左右甩动灯罩", "亮金弧光",
               (.10, .10, .14, .65, 15), reach=1.45, knockback=.80),
         skill("Firefly", "ranged", "飞火", "灯芯窗口", "灯芯收亮后喷出火星", "橘金火星",
               (.09, .08, .13, .58, 13), speed=37,
               effects=[dict(kind="burn", trigger="hit", duration=1.5, interval=.5, damage=3)]))
    role("RockDrum", "fighter", "burst", 114, .88,
         skill("RockDrum", "melee", "重槌", "鼓槌落地处", "举起岩槌蓄力，松手砸地", "沙金像素碎石环",
               (.20, .15, .25, 1.15, 49), action="charge", reach=1.90, shape="circle",
               angle=360, placement="ground", knockback=.70),
         skill("RockDrum", "ranged", "震地波", "脚底", "鼓槌砸出一圈向外扩散的波纹", "环状震地波纹",
               (.19, .11, .21, 1.28, 0), fieldOnly=True,
               effects=[dict(kind="wave", trigger="release", duration=.56, radius=4.5, damage=20)]))
    role("WheelMouse", "skirmisher", "balanced", 85, 1.17,
         skill("WheelMouse", "melee", "双爪快打", "前爪", "前爪交替抓击两次", "青绿色短弧",
               (.08, .14, .13, .50, 16), action="multi", strikes=2, reach=1.35, angle=110),
         skill("WheelMouse", "ranged", "回旋飞轮", "手持飞轮处", "侧身抛出铜飞轮，飞轮飞回当前位置", "铜色齿轮",
               (.12, .10, .14, .77, 16), flight="return", radius=.30, speed=34,
               limitedRange=True, distance=7.5))


if __name__ == "__main__":
    main()
