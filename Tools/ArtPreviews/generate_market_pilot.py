"""Generate missing merchant motion sheets. Each accepted sheet is reusable offline."""
import argparse
import io
from pathlib import Path
import sys

from PIL import Image

BASE = Path(__file__).resolve().parents[2]
OUT = BASE / 'Assets/Resources/Market'
sys.path.insert(0, str(BASE / 'AIService'))
import server
import fox_sheet

LOOKS = {
    'Thomas': '托马斯·贝尔，中年壮实的面包师，高白厨帽、栗色卷发和八字胡、面粉白双排扣短外套、陶红色厚围裙。',
    'Amy': '艾米·贝尔，年轻轻快的糕点学徒，红棕高马尾和长莓红发带，麦黄色短上衣、莓果色扇贝边裙式围裙、棕短靴。轻快迈步，不戴厨师高帽。',
    'Clara': '克拉拉·贝尔，沉稳的中年糕点师兼账房，深棕低发髻别铜簪，灰蓝收腰长裙配奶油色短围裙，账本插在腰侧小袋。步伐匀而稳。',
    'Galen': '加伦·安维，五十二岁的铁匠，宽肩厚臂，盐灰短发和方胡须，炭蓝卷袖工作衫、带铜铆钉的深褐厚革围裙、厚靴。沉稳有分量的步伐。',
    'Ron': '罗恩·米勒，年轻高瘦的铁匠学徒，赤褐翘短发，系短蓝头带，青蓝卷袖衫、斜跨单肩工具带，腰挂折叠草图、窄腿裤和工靴，步幅长。',
    'Livia': '莉薇娅·莫恩，成年女性植物学者，深褐长辫别小叶发簪，短款鼠尾草绿叶形披肩、亚麻裙裤、腰间浅色标本袋、软皮靴。轻柔但看得清的步伐。',
    'Helda': '赫尔达·莫恩，年长草药师，个子矮、微驼，银白盘发、圆眼镜、宽大的灰紫色三角披肩和深紫厚裙、两只低跟靴。小步慢走，不画手杖以免遮挡脚底。',
    'Mathis': '马蒂斯·格林，健谈的中年杂货商，圆润体型、栗色小胡子、棕褐软檐旅行帽，苔绿衬衣加赭金马甲，粗皮带有方铜扣、随身钱袋。走路时双臂自然摆动。',
    'Alice': '艾莉丝·格林，安静的少女店员，墨棕齐耳直发、藏蓝宽大旅行外套、斜背驱灰色速写袋配琥珀色背带、窄裤和短靴。身形纤细，步子轻。',
    'Elena': '艾琳娜·格林，中年布料店出身的杂货店帮手，栗色头发系浅杏色头巾、覆盆子灰红色交领长裙和绣浅色花边的裙摆。臂弯提一个小午餐篮，另一臂随步伐摆动。',
}


def make(name, settings):
    dest = OUT / (name + 'Motion.png')
    if dest.exists():
        print(name + ': keeping existing sheet', flush=True)
        return
    cache = BASE / 'AIService/generated' / ('market-thomas-pilot' if name == 'Thomas' else 'market-' + name.lower())
    cache.mkdir(parents=True, exist_ok=True)
    raw = cache / 'source.image'
    model = settings['model']
    if not raw.exists():
        look = LOOKS[name] + ' 普通山城人类居民。经典等距像素 RPG、略俯视，暗轮廓，小色块；鞋底、手臂摆动、左右脚交替清晰。'
        prompt = fox_sheet.GENERIC_PROMPT.replace(fox_sheet.ROLE_MARKER, look) + '\n不要绘制地面、阴影、文字或网格线。全部30帧保持相同服饰与身高。'
        ref = server.neutral_sheet_reference()
        payload = server.drawing_payload(model, prompt, [server.image_reference(ref)])
        raw.write_bytes(server.request_drawing(settings, server.drawing_endpoint(settings), payload))
    png = fox_sheet.normalize_sheet(raw.read_bytes(), square_canvas=model == server.KOLORS_MODEL, fit_canvas=model in server.ARK_MODELS)
    source = Image.open(io.BytesIO(png)).convert('RGBA')
    assert source.size == (312, 260)
    result = Image.new('RGBA', source.size)
    for row in range(5):
        poses = set()
        for col in range(6):
            tile = source.crop((col*52, row*52, col*52+52, row*52+52))
            bbox = tile.getchannel('A').getbbox()
            if not bbox or bbox[3]-bbox[1] > 50:
                raise ValueError(f'Invalid footprint at {row},{col}')
            cell = Image.new('RGBA', (52, 52)); cell.paste(tile, (0, 50-bbox[3]))
            assert cell.getchannel('A').getbbox()[3] == 50
            result.paste(cell, (col*52, row*52))
            if col >= 2: poses.add(cell.tobytes())
        if len(poses) < 2: raise ValueError(f'No motion in row {row}')
    result.save(dest)
    print(name + ': saved 30 frames', flush=True)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('names', nargs='*', help='Specific cast names, or all; default Thomas')
    names = parser.parse_args().names or ['Thomas']
    if names == ['all']: names = list(LOOKS)
    if any(n not in LOOKS for n in names): parser.error('Unknown cast member')
    settings = server.configuration()
    failed = []
    for name in names:
        try: make(name, settings)
        except Exception as exc:
            print(f'{name}: {type(exc).__name__}: {exc}', flush=True); failed.append(name)
    if failed: sys.exit('Incomplete: ' + ', '.join(failed))
