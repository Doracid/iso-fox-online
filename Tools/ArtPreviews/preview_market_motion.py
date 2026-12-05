"""Preview the exact motion atlases used in Unity, including the mirrored directions."""
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont

folder = Path(__file__).resolve().parents[2] / 'Assets/Resources/Market'
actors = [('Thomas','托马斯'),('Amy','艾米'),('Clara','克拉拉'),('Galen','加伦'),('Ron','罗恩'),('Livia','莉薇娅'),('Helda','赫尔达'),('Mathis','马蒂斯'),('Alice','艾莉丝'),('Elena','艾琳娜')]
sheets = [Image.open(folder / (key+'Motion.png')).convert('RGBA') for key, _ in actors]
try: font = ImageFont.truetype('msyh.ttc',16)
except OSError: font = ImageFont.load_default()
frames = []
for direction in range(8):
    for step in (0,1,2,3,4,5):
        canvas=Image.new('RGB',(600,274),'#424e50'); draw=ImageDraw.Draw(canvas)
        for i, ((key,name), sheet) in enumerate(zip(actors,sheets)):
            row=min(direction,8-direction); x=(i%5)*120; y=(i//5)*137
            tile=sheet.crop((step*52,row*52,(step+1)*52,(row+1)*52)); assert tile.getchannel('A').getbbox()[3]==50
            if direction>4: tile=tile.transpose(Image.Transpose.FLIP_LEFT_RIGHT)
            sprite=tile.resize((104,104),Image.Resampling.NEAREST); canvas.paste(sprite,(x+8,y+3),sprite)
            draw.text((x+60,y+118),name,font=font,fill='#f4e7c5',anchor='mm')
        frames.append(canvas)
frames[0].save(Path(__file__).with_name('Market-Motion-Cast.gif'),save_all=True,append_images=frames[1:],loop=0,duration=150,disposal=2)
