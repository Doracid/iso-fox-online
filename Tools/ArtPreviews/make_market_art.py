"""Offline pixel art for the four shop counters. No fonts, models or downloads needed."""
from pathlib import Path
from PIL import Image, ImageDraw
import random
OUT = Path(__file__).resolve().parents[2] / 'Assets/Resources/Market'
OUT.mkdir(exist_ok=True)
ink='#293040'; skin='#e9b18c'; light='#ffdbad'; blush='#ca8068'; wood='#76503b'; gold='#d6ad69'; flour='#eee1bc'
people=[('Thomas','#81492f','#bc7553','#ead5a5'),('Amy','#ad6942','#b96772','#ecc996'),('Clara','#66483f','#607a88','#ddc5a3'),('Galen','#828080','#647484','#875641'),('Ron','#9c593d','#719299','#916748'),('Livia','#50463d','#819774','#c1b58a'),('Helda','#abaaa0','#726683','#ae946f'),('Mathis','#74503b','#738373','#bd9359'),('Alice','#5b4541','#596c87','#b1a295'),('Elena','#775747','#98747a','#e1bb8f')]
def person(i,name,hair,coat,apron):
    im=Image.new('RGBA',(40,40)); d=ImageDraw.Draw(im); poly=d.polygon; box=d.rectangle; line=d.line; oval=d.ellipse
    wide=i in (0,3,7); slim=i in (1,4,8); w=7 if wide else 5 if slim else 6
    def shape(pts,c): poly(pts,fill=c,outline=ink)
    def rect(x,y,X,Y,c): box((x,y,X,Y),fill=c)
    # Three-quarter stance, small boots below a long coat, a turned face lit from the left.
    for x,y in [(16,31),(22,32)]:
        rect(x-1,y,x+2,36,ink); rect(x,y,x+1,34,'#646574');rect(x-2,36,x+2,37,ink);rect(x-2,36,x,36,wood)
    shape([(18,16),(23,16),(21+w,20),(22+w,32),(19,34),(17-w,32),(18-w,20)],coat)
    poly([(20,19),(22+w,23),(22+w,31),(21,33)],fill='#454652');shape([(16,20),(21,20),(24,31),(14,31)],apron);line((16,23,22,23),fill=wood)
    shape([(17-w,19),(18-w,22),(16-w,27),(13-w,27),(14-w,23)],coat);rect(14-w,26,16-w,28,skin)
    shape([(20+w,19),(22+w,20),(23+w,25),(21+w,27),(19+w,24)],coat);rect(21+w,25,23+w,27,skin)
    # Hair extends in distinct silhouettes behind face.
    if i in (1,2,5,8,9):
        shape([(19,6),(25,9),(26,14),(26+(i==5)*2,22),(22,21),(21,15)],hair)
    shape([(15,7),(20,5),(24,7),(25,10),(24,15),(21,18),(16,17),(14,14),(12,13),(14,10)],skin)
    line((15,10,15,13),fill=light);rect(16,12,16,13,ink);rect(21,12,21,12,ink);rect(13,14,15,14,blush);rect(17,15,18,15,blush)
    shape([(13,10),(14,7),(17,5),(22,5),(25,7),(26,11),(23,14),(22,10),(20,9),(17,10),(16,9)],hair)
    line((16,7,20,6),fill='#bd9176' if i!=6 else flour)
    if i==0:
        shape([(12,8),(11,5),(13,3),(16,3),(18,1),(21,2),(24,2),(26,4),(24,8)],flour);rect(14,8,23,9,'#d7bd9a');line((15,15,19,15),fill=hair); oval((5,23,14,27),fill='#c8884b',outline=ink);line((7,24,9,25),fill=flour)
    elif i==1:
        shape([(12,8),(15,4),(21,3),(25,5),(24,8),(20,6),(16,7)],'#e5a0a1');rect(24,7,27,9,'#bf6873');oval((6,25,15,28),fill='#dca45f',outline=ink);rect(9,25,12,25,'#b65667')
    elif i==2:
        oval((23,4,29,10),fill=hair,outline=ink);rect(24,7,26,8,gold);shape([(8,23),(14,22),(15,29),(9,30)],'#484e58');line((10,24,13,23),fill=flour)
    elif i==3:
        shape([(14,14),(17,15),(21,14),(24,13),(22,18),(18,20),(15,18)],hair);rect(16,15,18,15,ink);line((8,21,13,30),fill=wood,width=2);shape([(4,20),(11,17),(14,21),(7,24)],'#808e98')
    elif i==4:
        shape([(13,9),(12,6),(16,7),(17,3),(20,5),(24,4),(26,8)],hair);rect(14,8,23,9,'#68979b');shape([(9,24),(15,22),(17,27),(11,29)],'#d7c7a3');line((11,25,14,24),fill='#5b7991')
    elif i==5:
        line((22,7,27,4),fill='#94ab70',width=2);line((9,27,6,19),fill='#73865b');oval((4,19,8,22),fill='#a4b984');oval((7,16,10,21),fill='#779565');rect(16,26,18,28,'#658b86')
    elif i==6:
        oval((22,4,28,10),fill=hair,outline=ink);line((13,11,22,11),fill='#8c795c');box((14,11,17,14),outline='#806b54');shape([(14,18),(22,17),(26,20),(19,25),(13,20)],'#9c8ba5');line((9,21,8,37),fill=wood,width=2)
    elif i==7:
        shape([(12,8),(14,4),(19,3),(23,4),(25,8),(22,9)],'#8b7150');rect(11,8,24,9,wood);rect(15,14,18,15,hair);rect(13,25,20,27,wood);rect(16,25,17,26,gold);shape([(24,24),(29,23),(30,29),(25,29)],'#b18752')
    elif i==8:
        shape([(13,11),(14,7),(18,4),(23,5),(25,8),(24,15),(21,12),(21,8),(18,11)],hair);shape([(8,23),(14,22),(17,28),(10,29)],'#697d87');line((10,24,13,24),fill=flour);line((23,25,28,20),fill=gold)
    else:
        shape([(13,8),(17,4),(21,4),(25,7),(27,13),(22,10),(20,7)],'#cab2a0');line((6,25,8,21,12,21,15,25),fill=gold);shape([(5,25),(16,25),(14,30),(7,30)],'#bc915c');rect(7,25,14,26,'#d9b09c')
    # Give each person a different garment silhouette, not just an accessory/palette.
    if i==0: # broad, flour-dusted double-breasted jacket and tied baker's apron
        shape([(14,18),(23,19),(25,29),(17,31),(12,28)],flour)
        for yy in (21,24,27):rect(16,yy,16,yy,wood);rect(20,yy,20,yy,wood)
    elif i==1: # flared scalloped festival skirt and long ribbon tails
        shape([(16,25),(21,25),(28,31),(26,33),(23,32),(20,34),(17,32),(13,33),(11,31)],'#bd727a');line((24,8,28,13,29,17),fill='#e7acaa',width=2)
    elif i==2: # fitted long gown with books tucked against it
        shape([(17,22),(22,23),(26,34),(12,34)],coat);line((17,24,15,32),fill='#97a8a8');rect(9,25,14,29,'#526479');line((9,28,14,28),fill=flour)
    elif i==3: # blocky bare shoulder and heavy riveted smith's bib
        shape([(17,17),(23,18),(25,30),(21,33),(14,31)],'#6e4940');rect(16,21,22,22,'#b28362');rect(21,28,22,29,gold);rect(25,20,27,23,skin)
    elif i==4: # asymmetric tool sling and pockets, rolled sleeve
        line((15,18,22,29),fill=wood,width=3);rect(20,27,25,31,'#996748');rect(22,26,23,29,'#bcc8c2');rect(24,21,26,23,flour)
    elif i==5: # long split leaf mantle
        shape([(14,17),(20,19),(24,16),(27,26),(23,24),(22,29),(18,24),(13,26)],'#526e58');line((15,19,20,23,24,19),fill='#b4bd81')
    elif i==6: # hunched shawl over a full skirt
        shape([(15,24),(22,24),(26,34),(12,34)],'#6c627c');shape([(13,17),(22,16),(27,22),(22,26),(16,23),(11,22)],'#a49aac');line((13,21,21,24,25,21),fill='#dfcba9')
    elif i==7: # merchant's short waistcoat wraps around a round waist
        shape([(15,17),(19,20),(23,17),(26,26),(23,30),(13,29),(11,25)],'#776548');rect(13,26,24,27,wood);rect(19,26,21,27,gold)
    elif i==8: # diagonal sketch satchel, oversized navy travelling coat
        shape([(16,18),(23,18),(26,32),(21,30),(16,33),(12,31)],'#58677e');line((23,18,15,29),fill='#af9369',width=2);rect(12,27,17,31,'#896f55')
    else: # wrap dress tied at the hip, embroidered hem
        shape([(16,19),(22,18),(27,33),(13,33)],'#996f79');line((16,20,22,24,16,28),fill=flour);line((14,31,25,31),fill='#dab296')
    im.save(OUT/(name+'.png'))
    # Alternating footfalls, kept on a common foot pivot for walking/turning.
    strip=Image.new('RGBA',(120,40));strip.paste(im,(0,0))
    for frame in (1,2):
        step=im.copy();step.paste((0,0,0,0),(13,34,26,40));direction=1 if frame==1 else -1
        # Shift only the lifted foot; the planted sole stays on row 37 in every frame.
        for x0,x1,dx in ((13,19,-direction),(19,26,direction)):
            step.paste(im.crop((x0,34,x1,39)),(x0+dx,34+min(0,dx)))
        strip.paste(step,(frame*40,0))
    strip.save(OUT/(name+'Walk.png'))
for i,args in enumerate(people): person(i,*args)

# Reuse the world fox's exact 5 rows and 2 idle + 4 walk frames, aligned by sole.
fox=Image.open(OUT.parents[1]/'Art/Fox/FoxAtlas.png').convert('RGBA'); assert fox.size==(312,260)
aligned=Image.new('RGBA',fox.size)
for row in range(5):
    for col in range(6):
        tile=fox.crop((col*52,row*52,(col+1)*52,(row+1)*52)); bounds=tile.getchannel('A').point(lambda a:255 if a>=32 else 0).getbbox()
        cell=Image.new('RGBA',(52,52));cell.paste(tile,(0,50-bounds[3]));aligned.paste(cell,(col*52,row*52))
aligned.save(OUT/'FoxMotion.png')
shadow=Image.new('RGBA',(32,10));ImageDraw.Draw(shadow).ellipse((1,1,30,8),fill=(40,35,36,105));shadow.save(OUT/'FootShadow.png')

def room(k):
    rng=random.Random(k); im=Image.new('RGB',(192,120),'#3d4044');d=ImageDraw.Draw(im);r=lambda x,y,X,Y,c:d.rectangle((x,y,X,Y),fill=c); p=lambda pts,c:d.polygon(pts,fill=c);e=lambda x,y,X,Y,c:d.ellipse((x,y,X,Y),fill=c);l=lambda pts,c,w=1:d.line(pts,fill=c,width=w)
    wall=['#98775d','#66686b','#858a71','#85755d'][k];trim=['#995d43','#485563','#5d715d','#886740'][k];r(0,0,191,119,wall)
    for y in range(7,90,10):
        for x in range(-20+(y%3)*7,193,20):l((x,y,x+18,y),'#736858');l((x+18,y,x+18,y+8),'#736858')
    for x in [0,75,139,186]:r(x,0,x+4,100,wood);l((x+1,0,x+1,100),'#987253')
    r(0,0,191,5,'#513f39');r(0,5,191,7,wood)
    def shelf(x,y,w):r(x,y,x+w,y+3,wood);r(x,y,x+w,y,'#ae8a64');r(x+2,y+4,x+5,y+6,'#544a41')
    def book(x,y):p([(x,y+1),(x+9,y-1),(x+13,y+2),(x+23,y),(x+22,y+8),(x+13,y+10),(x,y+8)],flour);l((x+12,y+2,x+13,y+9),'#b09b78')
    def herb(x,y):l((x,y,x+2,y+13),'#b69e70');
    def loaf(x,y):e(x,y,x+15,y+8,'#714e3a');e(x+1,y,x+14,y+6,'#d9a15e');l((x+3,y+2,x+5,y+4),flour);l((x+8,y+1,x+10,y+3),flour)
    def crate(x,y,w,h):r(x,y,x+w,y+h,'#594638');r(x+1,y+1,x+w-1,y+h-1,'#ac8359');l((x+1,y+h-2,x+w-1,y+2),'#77543e',2);l((x+3,y+2,x+3,y+h-2),wood);r(x+w-4,y+3,x+w-3,y+4,gold)
    if k<2:
        brick=['#b37553','#64636a'][k];e(4,20,65,73,brick);r(4,45,65,84,brick);e(13,31,56,66,'#40383a');r(13,49,56,66,'#40383a');r(14,61,55,65,'#9e5442')
        for x in range(17,53,5):p([(x,63),(x+2,56-rng.randrange(7)),(x+5,63)],'#dc9351');r(x,63,x+2,64,'#ffd383')
        shelf(3,67,64)
    if k==0:
        for y in [34,54,73]:
            shelf(135,y,51)
            for x in [137,154,171]:loaf(x,y-8)
        r(15,72,52,83,'#573f35');r(16,73,51,74,'#815b43')
    if k==1:
        for x in (145,157,171):l((x,23,x-3,49),wood,3);r(x-5,22,x+4,26,'#9caaae')
        p([(132,66),(151,66),(156,62),(181,62),(176,68),(162,72),(161,76),(170,80),(145,80),(152,75),(151,71)],'#414952');l((133,66,153,66,157,62,180,62),'#b4c0be',2);shelf(134,81,47)
    if k==2:
        l((2,19,68,17),'#584d40',2)
        for x in range(7,67,10):
            herb(x,18);l((x,21,x-2,37),'#6e713f');
            for j in range(5): e(x-5+j%2*4,28+j*2,x-1+j%2*4,34+j*2,['#72865b','#a9ad78'][j%2])
        for j,col in enumerate(['#83865b','#7fa7a0','#a2b8ab','#776780','#a56e77','#89aabc']):
            x=142+j%3*14;y=31+j//3*22;r(x+2,y-10,x+5,y-6,wood);r(x+2,y-7,x+5,y-4,col);e(x,y-5,x+8,y+2,col);r(x+2,y-2,x+4,y,flour);shelf(x-2,y+3,13)
    if k==3:
        for x,y,w,h in [(3,60,28,20),(29,61,29,19),(14,43,32,17),(144,55,36,23),(153,38,26,16)]:crate(x,y,w,h)
        r(6,13,50,38,flour);l((10,32,17,25,25,27,38,18,47,19),'#909875');l((9,17,18,20,29,17,43,31),'#ad8463');shelf(137,35,46)
    # Foreground counter; the UI places the active clerk just behind this lip.
    r(0,88,191,119,'#554338');r(0,88,191,92,'#c29870');r(0,93,191,96,wood);r(0,98,191,117,trim)
    for x in (4,64,124,185):r(x,98,x+2,117,wood)
    if k==0:loaf(12,81);loaf(26,83)
    if k in (2,3):book(13,84)
    if k==1:r(16,82,32,86,'#818b92');l((29,84,45,88),wood,3)
    name=['Bakery','Smithy','Herbalist','Goods'][k]; im.save(OUT/(name+'.png'))
    # Separate the room, counter and actors so they can overlap while moving.
    # At the reference canvas each texel is exactly 2 x 2 display pixels. Keep ovens,
    # bottles and tools at their drawn proportions instead of flattening the whole wall.
    hall=Image.new('RGB',(412,180),wall); hd=ImageDraw.Draw(hall)
    for yy in range(4,71,10):
        for xx in range(-18+(yy//10%2)*13,412,28):
            hd.line((xx,yy,xx+26,yy),fill='#756d60');hd.line((xx,yy,xx,yy+8),fill='#837968')
    for xx in (3,102,303,405):
        hd.rectangle((xx,0,xx+4,69),fill=wood);hd.line((xx+1,1,xx+1,67),fill='#ab875e')
    # The quiet recess silhouettes the moving keeper; brighter goods flank the counter.
    hd.rectangle((116,12,294,63),fill=['#796355','#605c5e','#647361','#756858'][k]);hd.rectangle((114,9,296,12),fill=wood)
    hall.paste(im.crop((2,13,73,82)),(21,0));hall.paste(im.crop((132,15,186,82)),(329,2))
    hd.rectangle((0,69,411,72),fill='#4f4840');tones=[('#96775d','#9b7b61'),('#747777','#787c7a'),('#827e68','#87826d'),('#947759','#9a7d60')][k]
    for row,yy in enumerate(range(73,180,12)):
        hd.rectangle((0,yy,411,yy+11),fill=tones[row%2]);hd.line((0,yy,411,yy),fill='#6b6256')
        for xx in range(-44+(row%3)*26,412,82):
            hd.line((xx,yy,xx,yy+11),fill='#665e52');hd.line((xx+5,yy+8,xx+14,yy+8),fill=tones[(row+1)%2])
    hd.rectangle((169,156,242,179),fill=trim);hd.rectangle((172,159,239,179),outline=flour)
    for x in range(178,236,8):hd.line((x,162,x-4,169),fill='#c2a785')
    hall.save(OUT/(name+'Hall.png'))
    im.crop((2,88,190,116)).save(OUT/(name+'Counter.png'))
    # Side display viewed from the guest aisle, with full silhouettes, not a wall thumbnail.
    display=Image.new('RGB',(35,32),wood);sd=ImageDraw.Draw(display);sd.rectangle((1,1,33,26),fill='#604c40');sd.rectangle((1,23,33,26),fill='#bd9669')
    region=[(135,25,167,34),(135,62,167,79),(140,15,172,35),(145,54,177,76)][k]
    cut=im.crop(region);display.paste(cut,((35-cut.width)//2,23-cut.height));sd.line((2,29,32,29),fill=gold);display.save(OUT/(name+'Shelf.png'))
for k in range(4):room(k)

# Contact sheet for review outside Unity. All production PNGs remain independent.
from PIL import ImageFont
sheet=Image.new('RGB',(960,552),'#363e41'); pen=ImageDraw.Draw(sheet)
try: font=ImageFont.truetype('msyh.ttc',19)
except OSError: font=ImageFont.load_default()
labels=['托马斯','艾米','克拉拉','加伦','罗恩','莉薇娅','赫尔达','马蒂斯','艾莉丝','艾琳娜']
groups=[[0,1,2],[3,4],[5,6],[7,8,9]]
for k,group in enumerate(groups):
    x=(k%2)*480;y=(k//2)*276
    with Image.open(OUT/(['Bakery','Smithy','Herbalist','Goods'][k]+'.png')) as scene:
        sheet.paste(scene.resize((224,140),Image.Resampling.NEAREST),(x+12,y+65))
    pen.text((x+14,y+24),['贝尔烘焙坊','安维铁匠铺','莫恩药草店','格林杂货店'][k],font=font,fill=flour)
    for j,i in enumerate(group):
        px=x+245+j*75
        with Image.open(OUT/(people[i][0]+'.png')) as pic:
            sprite=pic.resize((80,80),Image.Resampling.NEAREST);sheet.paste(sprite,(px,y+86),sprite)
        pen.text((px+5,y+175),labels[i],font=font,fill=flour)
sheet.save(Path(__file__).with_name('Market-Cast.png'))
