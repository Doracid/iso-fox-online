using System;
using UnityEngine;
using UnityEngine.UI;

// A counter is local to its visitor; neither browsing nor shopping changes room combat state.
internal sealed partial class MarketCounter
{
    static readonly string[][] Art = { null, new[]{"Bakery","Thomas","Amy","Clara"}, new[]{"Smithy","Galen","Ron"}, new[]{"Herbalist","Livia","Helda"}, new[]{"Goods","Mathis","Alice"} };
    readonly Font font;
    readonly RectTransform hud;
    readonly Text hint;
    readonly ValleyMarket.Purse purse;
    GameObject veil;
    RectTransform sheet, ledger;
    Text receipt, balance, detail;
    Button buy;
    ValleyMarket.Shop shop;
    ValleyMarket.Keeper keeper;
    int selected;
    static readonly Color32 Wood=new(80,59,49,255), Paper=new(244,231,197,255), Ink=new(51,47,43,255), Slate=new(55,67,64,255);
    internal bool Open => veil != null && veil.activeSelf;
    internal MarketCounter(Canvas canvas, ValleyMarket.Purse purse=null)
    {
        this.purse=purse??ValleyMarket.Purse.Load(); hud=(RectTransform)canvas.transform;
        font=canvas.GetComponent<HudLanguage>()?.ChineseFont ?? Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        var backing=ImageBox(hud,"店门提示",Slate,0,0,280,36);
        backing.anchorMin=backing.anchorMax=new Vector2(.5f,0);backing.anchoredPosition=new Vector2(-140,108);
        hint=Label(backing,"",0,0,280,36,18,Paper,TextAnchor.MiddleCenter); backing.gameObject.SetActive(false);
    }
    readonly ValleyMarket.ShiftClock shiftClock = new();
    string lastPayment;
    double receiptUntil;
    internal void Work(Vector2 feet, bool available, bool start, double now)
    {
        ValleyMarket.Worksite site = null;
        if (available)
            foreach (var candidate in ValleyMarket.Worksites)
                if (candidate.Nearby(feet)) { site = candidate; break; }
        int pay = shiftClock.Step(site, start, now);
        if (site == null) return; // Hint() already restored the shop prompt this frame.
        if (pay > 0)
        {
            int earned = Math.Min(pay, int.MaxValue - purse.coins);
            purse.coins += earned;
            purse.Save();
            lastPayment = $"工钱 +{earned} 铜　荷包 {purse.coins} 铜";
            receiptUntil = now + 2.5d;
        }
        hint.transform.parent.gameObject.SetActive(true);
        hint.text = shiftClock.Active != null ? $"{site.Name} · 还需 {Math.Ceiling(shiftClock.Due - now)} 秒　离开中止"
            : now < receiptUntil ? lastPayment : $"F  {site.Name}开工 · {site.Seconds} 秒 / {site.Pay} 铜";
    }

    static string RoomName(int kind)=>kind==5?"教堂":kind==6?"图书馆":ValleyMarket.Shops[kind].Name;
    internal void Hint(int kind) { hint.transform.parent.gameObject.SetActive(kind!=0 && !Open); if(kind!=0) hint.text="Enter  进入"+RoomName(kind); }
    internal void Show(int kind,double roomTime)
    {
        if(Open)return;
        Hint(0);roomKind=kind;shop=IsCivic?null:ValleyMarket.Shops[kind];int shift=IsCivic?0:ValleyMarket.Shift(shop,roomTime);keeper=shop?.Staff[shift];
        var root=ImageBox(hud,"商铺柜台",new Color32(22,27,30,225),0,0,0,0);veil=root.gameObject;
        root.anchorMin=Vector2.zero;root.anchorMax=Vector2.one;root.offsetMin=root.offsetMax=Vector2.zero;root.SetAsLastSibling();
        sheet=Node(root,"室内操作",0,0,856,472);sheet.anchorMin=sheet.anchorMax=sheet.pivot=new Vector2(.5f,.5f);sheet.anchoredPosition=Vector2.zero;
        Label(sheet,RoomName(kind),20,9,350,48,29,Paper).fontStyle=FontStyle.Bold;
        balance=Label(sheet,"",440,13,268,35,19,Paper,TextAnchor.MiddleRight); UpdateBalance();
        Action(sheet,"离店  Esc",725,12,112,35,Slate,Close);
        if(IsCivic){BuildCivicHall();return;}
        BuildHall(kind, shift, roomTime);
        trade = Node(sheet,"柜台交互",0,0,856,472).gameObject;
        var note=ImageBox(trade.transform,"当班留言",Slate,16,326,422,130);
        Label(note,"当班  "+keeper.Name,14,4,390,30,18,Paper).fontStyle=FontStyle.Bold;
        receipt=Label(note,keeper.Hello,14,37,394,78,17,Paper,TextAnchor.UpperLeft);
        ledger=ImageBox(trade.transform,"柜台账页",Paper,452,61,388,395);
        Action(ledger,"看货单",12,10,112,32,Slate,Stock);Action(ledger,"聊两句",130,10,112,32,Wood,Talk);
        var body=Node(ledger,"内容",0,49,388,346); ledger=body; Stock(); trade.SetActive(false);
    }
    void BuildViewport()
    {
        hall=Node(veil.transform,"全屏室内",0,0,HallW,HallH);
        hall.SetAsFirstSibling(); // scenery behind the transparent, separately fitted UI layer
        hall.anchorMin=hall.anchorMax=hall.pivot=new Vector2(.5f,.5f);
        feet=new Vector2(412,331); Resize();
    }
    internal void Resize()
    {
        if(!Open || hall==null || sheet==null)return;
        Vector2 view=hud.rect.size;
        if(view.x<=0 || view.y<=0)return;
        float zoom=Mathf.Max(view.x/HallW,view.y/HallH);
        hall.localScale=Vector3.one*zoom;
        Vector2 excess=Vector2.Max(Vector2.zero,(new Vector2(HallW,HallH)*zoom-view)*.5f);
        // On narrow screens pan within the painting; neither door nor residents are lost to cropping.
        hall.anchoredPosition=new Vector2(Mathf.Clamp((HallW*.5f-feet.x)*zoom,-excess.x,excess.x),
            Mathf.Clamp((feet.y-HallH*.5f)*zoom,-excess.y,excess.y));
        sheet.localScale=Vector3.one*Mathf.Min(view.x/856f,view.y/472f);
    }
    static void Remove(GameObject target)
    {
        if (Application.isPlaying) UnityEngine.Object.Destroy(target);
        else UnityEngine.Object.DestroyImmediate(target);
    }
    void Clear(){for(int i=ledger.childCount-1;i>=0;i--){var g=ledger.GetChild(i).gameObject;g.SetActive(false);Remove(g);} }
    void UpdateBalance()=>balance.text="荷包  "+purse.coins+" 铜币";
    void Stock()
    {
        Clear(); selected=0;
        for(int i=0;i<shop.Stock.Length;i++) {int index=i; var item=shop.Stock[i]; var b=Action(ledger,item.Name,12,3+i*29,364,27,new Color32(229,213,176,255),()=>Select(index),Ink);var t=b.GetComponentInChildren<Text>();t.alignment=TextAnchor.MiddleLeft;t.rectTransform.offsetMin=new Vector2(9,0);Label((RectTransform)b.transform,item.Price+" 铜",280,0,74,27,15,Ink,TextAnchor.MiddleRight);}
        detail=Label(ledger,"",14,179,360,69,16,Ink,TextAnchor.UpperLeft);
        buy=Action(ledger,"买一件",12,252,364,35,Slate,Purchase);
        Label(ledger,"商品存入本机购物袋，暂不用于战斗或建造。",12,296,364,40,14,Ink); Select(0);
    }
    void Select(int index){selected=index;var g=shop.Stock[index]; detail.text=$"{g.Name}　袋中 {purse.Count(g.Id)} 件\n{g.Note}"; buy.GetComponentInChildren<Text>().text=$"买一件{g.Name}　{g.Price} 铜币";}
    void Purchase(){var g=shop.Stock[selected]; if(!purse.Buy(g)){receipt.text=$"还差 {g.Price-purse.coins} 枚铜币，未扣款。";return;}purse.Save();UpdateBalance();Select(selected);receipt.text=$"已收好{g.Name}一件，付了 {g.Price} 枚铜币。";}
    void Talk(){Clear();Label(ledger,keeper.Name,15,7,356,40,23,Ink).fontStyle=FontStyle.Bold;Label(ledger,"想问些什么？",15,48,356,32,17,Ink);Action(ledger,keeper.Topic,14,92,360,42,Slate,()=>receipt.text=keeper.Answer);Action(ledger,keeper.Topic2,14,145,360,42,Slate,()=>receipt.text=keeper.Answer2);}
    internal void Close(){EndDialogue();if(veil!=null){veil.SetActive(false);Remove(veil);veil=null;}}
    internal void Dispose(){Close();if(hint!=null)Remove(hint.transform.parent.gameObject);}
    static RectTransform Node(Transform parent,string name,float x,float y,float w,float h){var r=(RectTransform)new GameObject(name,typeof(RectTransform)).transform;r.SetParent(parent,false);r.anchorMin=r.anchorMax=r.pivot=new Vector2(0,1);r.anchoredPosition=new(x,-y);r.sizeDelta=new(w,h);return r;}
    static RectTransform ImageBox(Transform p,string name,Color c,float x,float y,float w,float h){var r=Node(p,name,x,y,w,h);r.gameObject.AddComponent<Image>().color=c;return r;}
    static void Picture(Transform p,string name,float x,float y,float w,float h){var tex=Resources.Load<Texture2D>("Market/"+name);if(tex==null)return;tex.filterMode=FilterMode.Point;var pic=Node(p,name,x,y,w,h).gameObject.AddComponent<RawImage>();pic.texture=tex;pic.raycastTarget=false;}
    Text Label(Transform p,string s,float x,float y,float w,float h,int size,Color col,TextAnchor align=TextAnchor.MiddleLeft){var t=Node(p,"字牌",x,y,w,h).gameObject.AddComponent<Text>();t.font=font;t.fontSize=size;t.color=col;t.alignment=align;t.raycastTarget=false;t.text=s;return t;}
    Button Action(Transform p,string s,float x,float y,float w,float h,Color fill,Action click,Color? ink=null){var r=ImageBox(p,s,fill,x,y,w,h);var b=r.gameObject.AddComponent<Button>();b.targetGraphic=r.GetComponent<Image>();b.onClick.AddListener(()=>click());Label(r,s,0,0,w,h,17,ink??Paper,TextAnchor.MiddleCenter);return b;}
}
