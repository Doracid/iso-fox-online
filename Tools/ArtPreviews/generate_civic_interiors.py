"""Bake six empty interiors and two seated residents using the configured image service."""
import io
from pathlib import Path
import sys
from PIL import Image, ImageDraw, ImageOps
ROOT=Path(__file__).resolve().parents[2];sys.path.insert(0,str(ROOT/'AIService'))
import server
OUT=ROOT/'Assets/Resources/Market'; CACHE=ROOT/'AIService/generated/civic-interiors';CACHE.mkdir(parents=True,exist_ok=True)
rooms={'Bakery':'面包坊，砖拱面包窑，木架上的黑麦面包和苹果派，蜂蜜色窗光','Smithy':'铁匠铺，煤灰石墙、暗红炉膛、挂锤工具墙、淬铁蓝','Herbalist':'药草店，鼠尾草色药柜、六色药瓶、檐下香草束、清晨柔光','Goods':'旅行商人的杂货店，货运箱、卷轴地图、绳索、铜秤、暖褐木板','Chapel':'山城小教堂，月纹彩窗与肋拱石柱，银蓝光落在灰石地面，侧壁烛龛，安静','Library':'古代史研究图书馆，深色高书架、黄铜梯、旧地图和拱窗，温暖阅读灯，核桃木地板'}
actors={'SeatedWitch':'黑米粥，年轻女巫，宽檐深蓝尖顶帽，蓝紫法袍，浅色长发。坐在矮木椅上翻开魔法书，朝右下，完整人物连椅子。','SeatedEdmund':'埃德蒙·维萨尔，年长的前军事史院长，灰发短须、深绿学者长袍、铜边眼镜；坐木椅读手稿，面朝左下，完整人物连椅子。'}
settings=server.configuration();model=settings['model']
for key,subject in {**rooms,**actors}.items():
    prop=key in actors; dst=OUT/(key+('' if prop else 'Interior')+'.png'); src=CACHE/(key+'.image')
    if dst.exists():continue
    if not src.exists():
        hint=Image.new('RGB',(824,360),'#947c61');d=ImageDraw.Draw(hint);d.rectangle((0,0,823,141),fill='#64635c');d.rectangle((0,142,823,148),fill='#4b4946'); stream=io.BytesIO();hint.save(stream,'PNG')
        prompt=('单个原创像素游戏坐姿人物道具贴图，纯白无纹背景，边界留白，无阴影、文字、分格。'+subject if prop else '为2D像素RPG画一张完整室内游戏背景。参考图仅规定布局，宽画幅，正面略俯视，视轴不倾斜。'+subject+'。上面40%是装饰齐全的后墙，下面60%是清楚连续的可行走空地板，家具贴后墙。下方中央留门垫位置。不要柜台、前景家具、人物、剪影、招牌文字、UI或边框。像素边缘清楚，不要摄影质感。')
        refs=[] if prop else [server.image_reference(stream.getvalue())];payload=server.drawing_payload(model,prompt,refs)
        src.write_bytes(server.request_drawing(settings,server.drawing_endpoint(settings,has_references=not prop),payload))
    img=Image.open(io.BytesIO(src.read_bytes())).convert('RGBA')
    if prop:
        if img.getchannel('A').getextrema()[0]>245:
            for pt in [(0,0),(0,img.height-1),(img.width-1,0),(img.width-1,img.height-1)]: ImageDraw.floodfill(img,pt,(0,0,0,0),thresh=85)
        bounds=img.getchannel('A').getbbox(); img=ImageOps.contain(img.crop(bounds),(72,78),Image.Resampling.LANCZOS)
    else:img=img.resize((824,360),Image.Resampling.LANCZOS).convert('RGB').quantize(colors=192,dither=Image.Dither.NONE).convert('RGB')
    img.save(dst); print(key,flush=True)
