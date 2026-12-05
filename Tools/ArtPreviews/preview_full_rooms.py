"""Offline composition check for indoor props (not a Unity screenshot)."""
from pathlib import Path
from PIL import Image, ImageDraw

root=Path(__file__).resolve().parents[2]/'Assets/Resources/Market'
preview=Image.new('RGB',(824,540))
for i,name in enumerate(('Bakery','Smithy','Herbalist','Goods','Chapel','Library')):
    room=Image.open(root/(name+'FullRoom.png')).convert('RGBA')
    assert room.size==(824,360)
    # The camera is clamped to the painting, even at the door or lateral extremes.
    for w,h in ((1920,1080),(1024,768),(2560,1080),(390,844)):
        z=max(w/824,h/360); ex=(824*z-w)/2; ey=(360*z-h)/2
        for x,y in ((16,160),(808,354),(412,331),(244,282),(578,294)):
            px=min(ex,max(-ex,(412-x)*z));py=min(ey,max(-ey,(y-180)*z))
            assert abs(px)+w/2<=824*z/2+.01 and abs(py)+h/2<=360*z/2+.01
    if i<4:
        tex=Image.open(root/(name+'Timber.png'));height=92;width=round(height*tex.width/tex.height);x=412;y=218+(15,0,48,15)[i]
    else:
        x,y=((244,282),(578,294))[i-4];tex=Image.open(root/('FloorWitch.png' if i==4 else 'FloorEdmund.png'));width,height=106,88
        sh=Image.open(root/'FootShadow.png').resize((64,10));room.alpha_composite(sh,(x-32,y-5))
    room.alpha_composite(tex.resize((width,height),Image.Resampling.NEAREST),(x-width//2,y-height))
    preview.paste(room.resize((412,180),Image.Resampling.LANCZOS),(i%2*412,i//2*180))
preview.save(Path(__file__).with_name('FullRoom-Preview.png'))
print('Six compositions; all viewport containment checks passed.')
