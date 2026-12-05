using UnityEngine;

internal static partial class CapitalScenery
{
    private static void MarketRoof(MapGeometry mesh, Rect area, float h, int kind, ref Color stone)
    {
        Vector2 c = area.center;
        float w = area.width, d = area.height;
        switch (kind)
        {
            case 1: // Barrel-vault bakery, masonry courses and paired terracotta flues.
                stone = Color.Lerp(Marble, Bronze, .48f);
                Color brick = new Color32(174, 96, 67, 255);
                for (int i = 0; i < 12; i++)
                {
                    float a = Mathf.PI*i/12f, b = Mathf.PI*(i+1)/12f;
                    Vector3 A(float t,float y) => new(c.x+(w*.5f+.13f)*Mathf.Cos(t),y,-h-1.10f*Mathf.Sin(t));
                    float f=area.yMin-.13f, back=area.yMax+.13f;
                    mesh.Quad(A(a,f),A(a,back),A(b,back),A(b,f),Color.Lerp(brick,Marble,.12f*(i%3)));
                    mesh.Triangle(new(c.x,f,-h),A(a,f),A(b,f),brick);mesh.Triangle(new(c.x,back,-h),A(b,back),A(a,back),brick);
                }
                for(int i=0;i<2;i++) { Vector2 p=c+new Vector2((i-.5f)*w*.44f,d*.22f);float top=h+1.68f+i*.36f;Column(mesh,p,.24f,h+.6f,top,brick,8);Column(mesh,p,.31f,top,top+.13f,Bronze,8);Column(mesh,p,.18f,top+.13f,top+.14f,Basalt,8); } break;
            case 2: // Stepped sheet-metal shed, pierced by a tall square furnace stack.
                stone = Color.Lerp(Basalt,Slate,.56f);
                for(int i=0;i<5;i++) {
                    float y0=area.yMin+d*i/5f, y1=area.yMin+d*(i+1)/5f;
                    float l=area.xMin-.125f,r=area.xMax+.125f,top=h+.20f+i*.14f;
                    Color iron=Color.Lerp(Basalt,Slate,.32f+.12f*(i%2));
                    mesh.Tile(Rect.MinMaxRect(l,y0,r,y1),-top,iron);
                    float low=i==0?h:top-.14f;
                    mesh.Quad(new(l,y0,-low),new(r,y0,-low),new(r,y0,-top),new(l,y0,-top),iron*.83f);
                    foreach(float edge in new[]{l,r}) mesh.Quad(new(edge,y0,-h),new(edge,y1,-h),new(edge,y1,-top),new(edge,y0,-top),iron*.88f);
                    if(i==4)mesh.Quad(new(l,y1,-h),new(r,y1,-h),new(r,y1,-top),new(l,y1,-top),iron*.83f);
                }
                var stack=c+new Vector2(-w*.24f,d*.18f);Block(mesh,stack,.82f,.82f,h,h+2.2f,Basalt);for(int i=0;i<3;i++)Block(mesh,stack,.94f,.94f,h+.8f+i*.68f,h+.92f+i*.68f,Slate);
                Block(mesh,stack,.60f,.60f,h+2.28f,h+2.30f,Timber*.45f);break;
            case 3: // Clerestory of sage glass. The thin ribs are visible from either street face.
                stone = Color.Lerp(Moss,Marble,.43f);
                for(int side=-1;side<=1;side+=2)for(int j=0;j<5;j++){
                    float y=area.yMin+j*d/5f, end=y+d/5f;
                    Vector3 V(float x,float yy)=>new(c.x+side*w*x,yy,-h-.2f-(.52f-x)*2f);
                    float split=y+.045f;
                    mesh.Quad(V(.52f,split),V(.52f,end),V(0,end),V(0,split),new Color32((byte)(132+j%2*11),185,164,255));
                    mesh.Quad(V(.52f,y),V(.52f,split),V(0,split),V(0,y),Timber);
                    if(j==0||j==4){float e=j==0?y:end;mesh.Triangle(new(c.x,e,-h),V(.52f,e),V(0,e),Moss);}
                }
                Block(mesh,c,.13f,d+.21f,h+1.22f,h+1.36f,Timber);break;
            default: // Trading post with a western-style false front and strapped rooftop freight.
                stone=Color.Lerp(Timber,Marble,.32f);Block(mesh,c,w+.22f,d+.22f,h,h+.23f,Timber);
                for(int i=0;i<3;i++)Block(mesh,new(c.x,area.yMin),w*(1f-i*.24f),.27f,h+.23f+i*.26f,h+.23f+(i+1)*.26f,i==2?Bronze:Timber);
                for(int i=0;i<3;i++){Vector2 p=c+new Vector2((i%2-.5f)*.82f,d*.12f);float b=h+.23f+(i/2)*.58f;Block(mesh,p,.78f,.68f,b,b+.57f,Bronze);Block(mesh,p,.11f,.70f,b,b+.59f,Timber);}break;
        }
    }
}
