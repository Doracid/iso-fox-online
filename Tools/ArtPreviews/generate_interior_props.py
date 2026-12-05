"""Generate four standalone timber counters and two floor-seated residents. Cache each request."""
from pathlib import Path
import sys,io
from PIL import Image,ImageDraw,ImageOps
ROOT=Path(__file__).resolve().parents[2];sys.path.insert(0,str(ROOT/'AIService'))
import server
OUT=ROOT/'Assets/Resources/Market'; CACHE=ROOT/'AIService/generated/interior-props-v2';CACHE.mkdir(parents=True,exist_ok=True)
styles={'BakeryTimber':'烘焙店，蜂蜜色榉木厚面板、柜面边缘一小撮面粉、抽屉圆木拉手','SmithyTimber':'铁匠铺，烟熏深橡木，厚梁、黑铁箍和铆钉','HerbalistTimber':'药草店，黄杨色木板，细窄药格抽屉，低调的黄铜拉手','GoodsTimber':'杂货店，旧胡桃木货运板拼接，燕尾榫、铜包角','FloorWitch':'年轻女巫黑米粥，银色长发，深蓝宽檐尖顶帽、蓝紫袍，双腿盘在自己身前，双膝分开，袍摆贴地，魔法书摊在腿上，朝右下','FloorEdmund':'年老历史学家埃德蒙·维萨尔，灰发短须、铜框眼镜、深绿长袍，双腿盘在身前，双膝分开，坐骨和袍摆直接贴地，正读放在膝上的旧书，朝左下'}
settings=server.configuration();model=settings['model']
for name,desc in styles.items():
    dst=OUT/(name+'.png');src=CACHE/(name+'.image')
    if dst.exists():continue
    counter=name.endswith('Timber')
    prompt=('单件横长实木柜台游戏道具，宽约为高的4.5倍。俯视角约25度，柜面横向水平，能清楚看到厚柜面、木纹端面、正面板、右侧短侧面。木匠榫卯和细小磨损，侧光形成清楚的立体明暗。无货架，无人物，无店景，无脚下投影。' if counter else '单个人物全身坐姿游戏精灵，直接盘腿坐在平地上的姿势。绝对没有椅子、凳子、桌子、沙发、台座、坐垫、地砖或背景。不要垂腿坐姿。')+desc+'。手绘像素RPG风格，清晰块面，留出完整外轮廓，一张图只画一个物体，纯透明背景，无字无边框。'
    if not src.exists():src.write_bytes(server.request_drawing(settings,server.drawing_endpoint(settings,has_references=False),server.drawing_payload(model,prompt,[])))
    im=Image.open(io.BytesIO(src.read_bytes())).convert('RGBA')
    if im.getchannel('A').getextrema()[0]>240:
        for p in ((0,0),(0,im.height-1),(im.width-1,0),(im.width-1,im.height-1)):ImageDraw.floodfill(im,p,(0,0,0,0),thresh=85)
    box=im.getchannel('A').point(lambda a:255 if a>=35 else 0).getbbox()
    if not box or box==(0,0,*im.size):raise ValueError('Background not isolated: '+name)
    im=im.crop(box); im=ImageOps.contain(im,(440,115) if counter else (106,106),Image.Resampling.LANCZOS);im.save(dst);print(name,im.size,flush=True)

# The original dioramas include black space outside their walls. Take a wholly painted
# viewport from each source. Keep the originals intact and do not request new drawings.
windows={'Bakery':(15,14,809,346),'Smithy':(18,16,805,343),'Goods':(94,15,728,341),'Herbalist':(49,42,775,343),'Library':(78,45,746,310),'Chapel':(152,86,671,280)}
for name,window in windows.items():
    with Image.open(OUT/(name+'Interior.png')) as interior:
        interior.crop(window).resize((824,360),Image.Resampling.NEAREST).save(OUT/(name+'FullRoom.png'))
