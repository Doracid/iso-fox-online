using UnityEngine;
using UnityEngine.UI;

internal sealed partial class MarketCounter
{
    // Room coordinates are in display pixels, measured down from the back wall.
    const float HallW=824, HallH=360;
    static readonly Rect Bench=new(224,178,376,40);
    // Hall art starts its painted floor at source row 73 (2 UI units per pixel).
    // Reserve the whole contact patch, not just its center, on the correct side of the bench.
    const float FloorStart = 146f, ContactDepth = 5f;
    internal static Vector2 StaffFloor(Vector2 p) => new(Mathf.Clamp(p.x,20,HallW-20), Mathf.Clamp(p.y,FloorStart+ContactDepth+1,Bench.yMin-ContactDepth-1));
    static readonly Rect Doormat=new(337,309,150,51);
    Rect activeBench;
    internal float StaffOffset { get; private set; }
    internal float CounterFront => activeBench.yMax;
    RectTransform hall;
    GameObject trade;
    RawImage guest;
    RectTransform guestShadow;
    Texture2D foxMotion;
    int guestFacing=1;
    double guestPhase;
    bool guestMoving;
    Text instructions;
    Vector2 feet;
    FoxAnimator guestSource;
    Clerk clerk, visitor;
    internal int GuestFacing => guestFacing;
    internal Rect GuestFrame => guest.uvRect;
    internal bool Trading=>Open && trade != null && trade.activeSelf;
    internal Vector2 Feet=>feet;
    internal Vector2 ClerkFeet=>clerk.Feet;
    internal void SetGuest(FoxAnimator source)=>guestSource=source;
    static Rect FoxUv(int direction,bool moving,double time)
    {
        bool flip=direction>4; int row=flip?8-direction:direction;
        int frame=moving?2+(int)(time*11)%4:(int)(time*2.5)%2;
        return new Rect((frame+(flip?1:0))/6f,(4-row)/5f,(flip?-1:1)/6f,.2f);
    }
    static void Place(RectTransform t,Vector2 p,float sole){t.pivot=new Vector2(.5f,sole);t.anchoredPosition=new(Mathf.Round(p.x),-Mathf.Round(p.y));}
    RectTransform Shadow(float w){Picture(hall,"FootShadow",0,0,w,10);return (RectTransform)hall.GetChild(hall.childCount-1);}

    sealed class Clerk
    {
        internal Vector2 Feet;
        readonly RawImage image;
        readonly Vector2[] stops;
        readonly float speed, pause;
        readonly RectTransform shadow;
        readonly bool directional;
        int target, facing; float wait, step, phase; bool flipped, moved;
        float yOffset;
        internal Clerk(RawImage image,RectTransform shadow,Vector2[] stops,int seed,bool directional,float offset)
        {
            this.image=image; this.shadow=shadow; this.directional=directional;
            this.stops=stops; speed=42+seed%5*6; pause=.85f+seed%4*.42f;
            yOffset=offset;
            for(int i=0;i<stops.Length;i++) stops[i]=StaffFloor(stops[i])+Vector2.up*yOffset;
            Feet=stops[0]; target=1; Draw(false);
        }
        internal void Tick(float dt,bool serving,Vector2 servicePoint)
        {
            Vector2 goal=serving?StaffFloor(servicePoint)+Vector2.up*yOffset:stops[target];
            phase+=dt;
            if(!serving && wait>0){wait-=dt;Draw(false);return;}
            Vector2 before=Feet; Feet=Vector2.MoveTowards(Feet,goal,speed*dt);
            if(Mathf.Abs(Feet.x-before.x)>.01f)flipped=Feet.x>before.x;
            bool walking=(before-Feet).sqrMagnitude>.0001f;
            if(walking){step+=Vector2.Distance(before,Feet);facing=FoxAnimator.ScreenDirection(Feet.x-before.x,before.y-Feet.y);}else if(serving) facing=0;
            if(Feet==goal && !serving){target=(target+1)%stops.Length;wait=pause;}
            Draw(walking);
        }
        void Draw(bool walking){int frame=walking?1+((int)(step/8f)%2):0;
            if(moved!=walking){phase=0;moved=walking;}
            image.uvRect=directional?FoxUv(facing,walking,phase):new Rect((frame+(flipped?1:0))/3f,0,(flipped?-1:1)/3f,1);
            Place(image.rectTransform,Feet,directional?2f/52:2f/40);Place(shadow,Feet,.5f);}
    }
    void BuildHall(int kind,int shift,double roomTime)
    {
        BuildViewport();
        string room=Art[kind][0];Picture(hall,room+"FullRoom",0,0,HallW,HallH);
        // Stations are deliberately in the aisle between the back-wall fixtures and the counter.
        // The herb cabinet reaches farther onto the floor than the other back walls.
        float floorOffset=kind==3?48f:kind==1||kind==4?15f:0f;
        var bench=Bench;bench.y+=floorOffset;
        activeBench=bench; StaffOffset=floorOffset;
        float workX=kind switch{1=>155,2=>663,3=>605,_=>171};
        float checkX=kind switch{1=>620,2=>213,3=>210,_=>650};
        float offset=(shift-1)*21;
        clerk=Actor(Art[kind][shift+1],new[]{new Vector2(400+offset,166),new Vector2(workX+offset,130),new Vector2(workX+offset,154),new Vector2(410,172),new Vector2(checkX-offset,135)},kind*3+shift);
        visitor=null;
        if(kind==4 && (int)(roomTime/600d)%3==1)visitor=Actor("Elena",new[]{new Vector2(702,155),new Vector2(678,132),new Vector2(656,151)},13);
        // The raised counter projects above its floor footprint, hiding boots, not faces.
        // Preserve the generated woodwork's depth: size from the real sprite aspect,
        // not the width of the retired flat counter strip. Set the same span for interaction.
        var timber=Resources.Load<Texture2D>("Market/"+room+"Timber");
        const float timberHeight=54f;
        float timberWidth=Mathf.Max(150f,timberHeight*timber.width/timber.height);
        activeBench=new Rect(Bench.center.x-timberWidth*.5f,bench.y,timberWidth,bench.height);
        Picture(hall,room+"Timber",activeBench.x,CounterFront-timberHeight,timberWidth,timberHeight);
        SetUpGuest();
    }
    void SetUpGuest()
    {
        guestShadow=Shadow(48);
        guest=Node(hall,"玩家",0,0,104,104).gameObject.AddComponent<RawImage>();guest.raycastTarget=false;
        foxMotion=Resources.Load<Texture2D>("Market/FoxMotion");
        feet=new(412,331);guestFacing=1;guestPhase=0;guestMoving=false;
        instructions=Label(sheet,"",16,425,824,36,18,Paper,TextAnchor.MiddleCenter);DrawGuest(false);Guide();
    }
    Clerk Actor(string name,Vector2[] path,int seed)
    {
        var shadow=Shadow(47);
        bool directional=Resources.Load<Texture2D>("Market/"+name+"Motion")!=null;
        Picture(hall,name+(directional?"Motion":"Walk"),0,0,120,120);
        var image=hall.GetChild(hall.childCount-1).GetComponent<RawImage>();
        return new Clerk(image,shadow,path,seed,directional,StaffOffset);
    }
    void DrawGuest(bool walking)
    {
        if(guestMoving!=walking){guestPhase=0;guestMoving=walking;}
        var form=guestSource!=null?guestSource.ShopForm:null;
        float sole;
        if(form==null){guest.texture=foxMotion;guest.uvRect=FoxUv(guestFacing,walking,guestPhase);sole=2f/52;}
        else
        {
            var sprite=form.Frame(guestFacing,walking,guestPhase);
            var r=sprite.rect;var t=sprite.texture;bool flip=form.FlipForDirection(guestFacing);
            guest.texture=t;guest.uvRect=new Rect((flip?r.xMax:r.xMin)/t.width,r.y/t.height,(flip?-r.width:r.width)/t.width,r.height/t.height);
            sole=form.SoleFraction(guestFacing,walking,guestPhase);
        }
        Place(guest.rectTransform,feet,sole);Place(guestShadow,feet,.5f);
    }
    bool Allowed(Vector2 p)
    {
        if(IsCivic)return p.x>=24 && p.x<=HallW-24 && p.y>=190 && p.y<=HallH-7 && (roomKind==5 || Vector2.Distance(p,Seat)>24);
        if(p.x<16 || p.x>HallW-16 || p.y<CounterFront+5 || p.y>HallH-6)return false;
        return true;
    }
    bool AtCounter=>feet.y<=CounterFront+30 && feet.x>=activeBench.xMin+8 && feet.x<=activeBench.xMax-8;
    void Guide()
    {
        if (IsCivic)
        {
            instructions.text = roomKind == 6 && NearSeat ? "Enter  与" + Resident + "交谈"
                : Doormat.Contains(feet) ? "WASD / 方向键  走动      Enter  离开"
                : roomKind == 6 ? "去右侧角落找" + Resident : "WASD / 方向键  走动      Esc  离开";
            return;
        }
        instructions.text=AtCounter?"Enter  与"+keeper.Name+"交谈":Doormat.Contains(feet)?"WASD / 方向键  走进店堂      Enter  离店":"WASD / 方向键  走动      到柜台前按 Enter";}
    internal void Walk(Vector2 input,float dt)
    {
        if(!Open)return;
        dt=Mathf.Clamp(dt,0,.08f);Vector2 previous=feet;
        if(!Trading){Vector2 d=Vector2.ClampMagnitude(input,1)*dt*152;Vector2 x=new(feet.x+d.x,feet.y);if(Allowed(x))feet=x;Vector2 y=new(feet.x,feet.y-d.y);if(Allowed(y))feet=y;}
        Vector2 travel=feet-previous;
        if(travel.sqrMagnitude>.00001f)guestFacing=FoxAnimator.ScreenDirection(travel.x,-travel.y);
        guestPhase+=dt;DrawGuest(travel.sqrMagnitude>.00001f);
        clerk?.Tick(dt,Trading,new(Mathf.Clamp(feet.x,258,565),171));visitor?.Tick(dt,false,default);Guide();
    }
    internal void Interact(){if(!Open||Trading)return;if(IsCivic){if(roomKind==6 && NearSeat)OpenDialogue();else if(Doormat.Contains(feet))Close();return;}if(AtCounter){trade.SetActive(true);Stock();receipt.text=keeper.Hello;}else if(Doormat.Contains(feet))Close();}
    internal void Back(){if(Trading){EndDialogue();trade.SetActive(false);UnityEngine.EventSystems.EventSystem.current?.SetSelectedGameObject(null);}else Close();}
}
