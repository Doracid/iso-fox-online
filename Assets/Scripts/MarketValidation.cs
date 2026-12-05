#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

internal static class MarketValidation
{
    [MenuItem("等距联机/验证商铺柜台")]
    public static void Run()
    {
        var root=new GameObject("商铺验证",typeof(RectTransform),typeof(Canvas));
        var walls=new GameObject("主城阻挡");
        var purse=new ValleyMarket.Purse();
        var ui=new MarketCounter(root.GetComponent<Canvas>(),purse);
        try
        {
            CapitalScenery.AddColliders(walls,null);Physics2D.SyncTransforms();
            bool[] found=new bool[7];var colliders=walls.GetComponents<Collider2D>();
            foreach(var shop in CapitalScenery.MarketDoors){if(CapitalScenery.NearShop(shop.Door)!=shop.Kind)continue;bool free=true;foreach(var c in colliders)if(Vector2.Distance(c.ClosestPoint(shop.Door),shop.Door)<ArenaMap.PlayerRadius){free=false;break;}found[shop.Kind]|=free;}
            for(int kind=1;kind<=4;kind++)if(CapitalScenery.MarketDoors.FindAll(d=>d.Kind==kind).Count!=1)throw new Exception("Expected one shop of kind "+kind);
            if(CapitalScenery.NearShop(Vector2.zero)!=0)throw new Exception("Shop triggered away from a door");
            for(int k=1;k<=4;k++)
            {
                if(!found[k])throw new Exception("No accessible door: "+k);
                var shop=ValleyMarket.Shops[k];for(int i=0;i<shop.Staff.Length;i++){
                    double now=i*600+1;ui.Show(k,now);if(!ui.Open || ValleyMarket.Shift(shop,now+200)!=i)throw new Exception("Opening/shift failed");
                    foreach(var img in root.GetComponentsInChildren<RawImage>())if(img.texture==null)throw new Exception("Missing counter art");
                    if(root.GetComponentsInChildren<RawImage>().Length<2)throw new Exception("Missing keeper or backdrop: "+k);
                    string[] actors = {"Thomas","Amy","Clara","Galen","Ron","Livia","Helda","Mathis","Alice"};
                    int[] shopOffsets = {0,0,3,5,7};
                    void VerifyMotion(string name){
                        var path="Market/"+name+"Motion"; var atlas=Resources.Load<Texture2D>(path);
                        if(atlas==null || atlas.width!=312 || atlas.height!=260 || atlas.filterMode!=FilterMode.Point)
                            throw new Exception("Invalid directional atlas: "+path);
                        if(!Array.Exists(root.GetComponentsInChildren<RawImage>(),img=>img.texture==atlas))
                            throw new Exception("Keeper used fallback instead of "+path);
                    }
                    VerifyMotion(actors[shopOffsets[k]+i]); if(k==4 && i==1)VerifyMotion("Elena");
                    if(ui.Trading)throw new Exception("Guest skipped the shop floor");
                    for(int dir=0;dir<8;dir++){
                        float a=dir*Mathf.PI/4f;var move=new Vector2(Mathf.Sin(a),-Mathf.Cos(a));
                        ui.Walk(move,.04f);if(ui.GuestFacing!=dir)throw new Exception("Incorrect indoor direction: "+dir);
                        Rect before=ui.GuestFrame;ui.Walk(move,.06f);ui.Walk(move,.06f);
                        if(ui.GuestFrame==before)throw new Exception("Frozen walking frame: "+dir);
                    }
                    for(int tick=0;tick<520;tick++){
                        ui.Walk(Vector2.zero,.08f);
                        if(ui.ClerkFeet!=MarketCounter.StaffFloor(ui.ClerkFeet-Vector2.up*ui.StaffOffset)+Vector2.up*ui.StaffOffset)throw new Exception("Keeper left the staff floor");
                    }
                    Vector2 startClerk=ui.ClerkFeet;
                    for(int tick=0;tick<36;tick++)ui.Walk(Vector2.up,.04f);
                    if(Vector2.Distance(startClerk,ui.ClerkFeet)<8 || ui.Feet.y<ui.CounterFront+5 || ui.Feet.y>ui.CounterFront+15)throw new Exception("Clerk did not walk or counter did not stop guest");
                    ui.Interact(); if(!ui.Trading)throw new Exception("Counter not reachable");
                    ui.Back(); if(!ui.Open||ui.Trading)throw new Exception("Ledger swallowed shop exit");
                    for(int tick=0;tick<26;tick++)ui.Walk(Vector2.down,.04f);
                    ui.Interact();if(ui.Open)throw new Exception("Door exit failed");
                }
            }
            for(int kind=5;kind<=6;kind++)
            {
                if(!found[kind])throw new Exception("Blocked civic doorway: "+kind);
                ui.Show(kind,0);
                var target=kind==5?new Vector2(244,316):new Vector2(578,328);
                for(int tick=0;tick<110 && Vector2.Distance(ui.Feet,target)>4;tick++)ui.Walk((target-ui.Feet)*new Vector2(1,-1),.02f);
                ui.Interact();
                if(!ui.Trading)throw new Exception("Seated resident unreachable: "+kind);
                var field=root.GetComponentInChildren<CompositionInputField>(); field.text="你好";
                Button FindButton(string title)=>Array.Find(root.GetComponentsInChildren<Button>(),b=>b.gameObject.name==title);
                int commissions=0;ui.Commission=s=>{commissions++;return true;};
                FindButton("发送私聊").onClick.Invoke();
                if(commissions!=0 || field.text!="你好" || !Array.Exists(root.GetComponentsInChildren<Text>(),t=>t.text.Contains("消息未发送"))) throw new Exception("Offline dialogue route failed");
                var commission=FindButton("用此描述委托 AI 变身");if(kind==5){commission.onClick.Invoke();if(commissions!=1)throw new Exception("Commission not submitted");}else if(commission!=null)throw new Exception("Historian offered transformation");
                ui.Back();ui.Close();
            }
            var item=ValleyMarket.Shops[1].Stock[0];int start=purse.coins;
            if(!purse.Buy(item)||purse.coins!=start-item.Price||purse.Count(item.Id)!=1)throw new Exception("Purchase failed");
            var copy=JsonUtility.FromJson<ValleyMarket.Purse>(JsonUtility.ToJson(purse));copy.coins=0;
            if(copy.Buy(item)||copy.Count(item.Id)!=1||copy.coins!=0)throw new Exception("Insufficient funds changed purse");
            Debug.Log("Market verified: all four shop doors, counters, keeper shifts, art, purchase and insufficient funds.");
        }finally{ui.Dispose();UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(walls);}
    }
}
#endif
