"""Bake the two original pixel-art landmarks for the capital outskirts (Pillow)."""
from pathlib import Path
import random
import uuid
from PIL import Image, ImageDraw

OUT = Path(__file__).resolve().parents[2] / 'Assets/Resources/Market'
INK = '#3d4038'


def paint(name, quarry):
    rng = random.Random(819 if quarry else 410)
    im = Image.new('RGBA', (192, 112))
    d = ImageDraw.Draw(im)
    def poly(points, fill):
        d.polygon(points, fill, outline=INK)
    def beam(a, b, width=4, wood='#936a48'):
        d.line([a,b], INK, width+2); d.line([a,b], wood, width)
        d.line([(a[0]-1,a[1]),(b[0]-1,b[1])], '#bd9564')
    def block(x,y,w,h,rise):
        poly([(x-w,y),(x,y+h),(x,y+h+rise),(x-w,y+rise)], '#79827d')
        poly([(x,y+h),(x+w,y),(x+w,y+rise),(x,y+h+rise)], '#565e60')
        poly([(x-w,y),(x,y-h),(x+w,y),(x,y+h)], '#b9baac')
        d.line([(x-w+2,y),(x,y+h-1),(x+w-4,y+1)], '#d9cfb8')
        for _ in range(w//2):
            k=rng.randrange(-w+3,w-2); j=int(h*(1-abs(k)/w)); t=rng.randint(-j,j)
            d.point((x+k,y+t), '#929c93')
    def log(x,y,length):
        poly([(x-5,y-5),(x+length-4,y-length//3-5),(x+length+4,y-length//3-3),(x+length+4,y-length//3+3),(x+3,y+6)], '#78583f')
        d.line([(x+2,y-4),(x+length,y-length//3-4)], '#bb9164',2)
        d.line([(x+4,y+1),(x+length+2,y-length//3)], '#503f34')
        d.ellipse((x-6,y-5,x+5,y+6), '#cfab79', outline=INK)
        d.arc((x-4,y-3,x+3,y+4), 30,320, '#855e41'); d.point((x,y),INK)
    # Broken, irregular edge lets the terrain show through around the work pad.
    poly([(7,77),(47,53),(87,45),(115,49),(178,68),(183,80),(156,94),(123,101),(93,100),(74,105),(35,94)], '#898775' if quarry else '#967c58')
    for _ in range(170):
        x,y=rng.randrange(15,179),rng.randrange(55,104)
        if im.getpixel((x,y))[3]: d.line([(x,y),(x+rng.randint(0,2),y)],rng.choice(('#aaa68d','#797760','#746b56')))
    if quarry:
        # Stepped extraction face with exposed seams, drill marks and split slabs.
        for x,y,w,h,t in [(68,33,34,13,34),(106,29,30,12,31),(141,43,25,10,25),(90,53,30,12,18),(131,61,20,8,14)]:
            block(x,y,w,h,t)
            for j in (6,12):
                if j<t: d.line([(x-w+2,y+j),(x-2,y+h+j-1)], '#66726e')
        for x,y in [(40,69),(55,76),(72,72),(56,65)]: block(x,y,11,4,7)
        # Rail cart on a short narrow-gauge siding.
        for k in range(7): beam((92+k*8,93-k*3),(103+k*8,97-k*3),2)
        for k in (0,7): d.line([(91+k,95+k//3),(153+k,72+k//3)], '#434b4d',2)
        for x,y in [(107,90),(124,83)]: d.ellipse((x-4,y-4,x+4,y+4),'#394247',outline=INK);d.point((x,y),'#c1ae90')
        poly([(98,77),(121,68),(134,73),(132,82),(108,90),(101,86)], '#736852');block(116,73,12,4,3)
        beam((28,77),(38,58),2);d.line([(32,56),(40,58),(44,64)], '#687779',3)
    else:
        # Open-sided saw shed: back posts and benches precede the shingled roof.
        for x,y in [(45,53),(88,38),(112,49),(66,64)]: beam((x,y-20),(x,y+22),4)
        beam((44,65),(89,49),4);beam((65,76),(111,59),4)
        poly([(33,37),(78,20),(94,25),(49,43)], '#687667')
        poly([(49,43),(94,25),(120,43),(73,62)], '#66746f')
        for j in range(1,5):
            a,b=49+j*5,43+j*4;d.line([(a,b),(a+44,b-17)], '#95a091')
            for i in range(4):
                x=a+4+i*11+(j%2)*3;y=b-2-i*4-(j%2);d.line([(x,y),(x+3,y+2)], '#46574f')
        beam((72,62),(120,43),3)
        for x,y in [(109,82),(119,87),(114,76),(124,80),(118,71)]:log(x,y,37)
        for x,y in [(36,87),(56,80)]:
            beam((x-4,y+4),(x+4,y-8),3);beam((x+6,y+2),(x-3,y-8),3)
        log(37,78,26)
        poly([(35,67),(54,59),(52,65),(36,73)], '#b0bbb5');beam((32,68),(36,70),2)
        for _ in range(34):
            x,y=rng.randrange(48,94),rng.randrange(89,97);d.line([(x,y),(x+1,y-1)], '#d9b87d')
    path = OUT/(name+'.png'); im.save(path)
    meta = path.with_suffix('.png.meta')
    if not meta.exists():
        template = (OUT/'GoodsTimber.png.meta').read_text(encoding='utf-8')
        meta.write_text(template.replace('a39ce92e963063a45a776483ead61847', uuid.uuid5(uuid.NAMESPACE_URL, 'valley/worksites/'+name).hex), encoding='utf-8')


if __name__ == '__main__':
    paint('TimberYard', False)
    paint('StoneQuarry', True)
