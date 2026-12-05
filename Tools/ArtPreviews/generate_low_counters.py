"""Bake low, level merchant counters. Reuse the raw generation on subsequent runs."""
from pathlib import Path
import io,sys
from PIL import Image,ImageDraw
root=Path(__file__).resolve().parents[2]; sys.path.insert(0,str(root/'AIService')); import server
out=root/'Assets/Resources/Market'; cache=root/'AIService/generated/low-front-counters'; cache.mkdir(parents=True,exist_ok=True)
s=server.configuration(); model=s['model']
for name,style in {'Bakery':'蜂蜜色榉木，一排浅抽屉，圆木拉手','Smithy':'烟熏橡木、黑铁包边和铆钉','Herbalist':'浅黄杨木，一排小药格，黄铜拉手','Goods':'旧胡桃木宽板、铜包角、宽抽屉'}.items():
    raw=cache/(name+'.image'); guide=Image.new('RGB',(640,400),'white'); d=ImageDraw.Draw(guide); d.rectangle((65,137,575,260),fill='#8d6748');d.rectangle((59,129,581,144),fill='#c59a71');d.rectangle((74,249,566,261),fill='#684d37');
    if not raw.exists():
        buf=io.BytesIO(); guide.save(buf,'PNG'); prompt='横向矮柜台，游戏像素家具道具。严格遵照参考轮廓比例，宽是高的四倍，没有高背、上柜和长腿，只绘一层腰低木柜。严格正视图，顶边与底边水平、两端同高、看不到侧面，整齐朴实。'+style+'。细木纹、厚实台沿和分层光影。完整单件物体，透明背景，不要地面或投影。'; payload=server.drawing_payload(model,prompt,[server.image_reference(buf.getvalue())]); raw.write_bytes(server.request_drawing(s,server.drawing_endpoint(s),payload))
    im=Image.open(io.BytesIO(raw.read_bytes())).convert('RGBA');
    if im.getchannel('A').getextrema()[0]>240:
        for p in ((0,0),(im.width-1,0),(0,im.height-1),(im.width-1,im.height-1)): ImageDraw.floodfill(im,p,(0,0,0,0),thresh=85)
    box=im.getchannel('A').point(lambda a:255 if a>=40 else 0).getbbox(); assert box and box!=(0,0,*im.size)
    im=im.crop(box).resize((400,108),Image.Resampling.LANCZOS);im.save(out/(name+'Timber.png'));print(name,flush=True)
