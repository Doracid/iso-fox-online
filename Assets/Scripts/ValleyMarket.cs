using System;
using UnityEngine;

internal static class ValleyMarket
{
    internal sealed class Goods
    {
        internal readonly string Id, Name, Note; internal readonly int Price;
        internal Goods(string id, string name, int price, string note) => (Id,Name,Price,Note)=(id,name,price,note);
    }
    internal sealed class Keeper
    {
        internal readonly string Name, Hello, Topic, Answer, Topic2, Answer2;
        internal Keeper(string name,string hello,string topic,string answer,string topic2,string answer2)
            => (Name,Hello,Topic,Answer,Topic2,Answer2)=(name,hello,topic,answer,topic2,answer2);
    }
    internal sealed class Shop
    {
        internal readonly string Name; internal readonly Color32 Accent; internal readonly Goods[] Stock; internal readonly Keeper[] Staff;
        internal Shop(string name,Color32 accent,Goods[] stock,Keeper[] staff) => (Name,Accent,Stock,Staff)=(name,accent,stock,staff);
    }

    internal static readonly Shop[] Shops =
    {
        null,
        new("贝尔烘焙坊", new(183,111,78,255), new Goods[] {
            new("rye","黑麦面包",4,"炉底慢烤，切开能闻到麦香。"),new("croissant","牛角面包",6,"艾米把两端向内卷，正好能挂在指尖。"),new("applepie","苹果派",9,"派皮留了三道口，让山苹果的热气散出去。") },
            new Keeper[] { new("托马斯·贝尔","尝尝这炉黑麦？底下那层脆皮最香。","聊发酵","山里夜凉。天冷的时候，我就让面团多睡一会儿。","问新配方","新方子只试一小盘，可不能拿街坊的早餐冒险。"),new("艾米·贝尔","苹果派在这边。花瓣形的那个……还得再试一炉！","问花形蛋糕","第三片花瓣总是先塌。我在纸上画了个新样子。","聊旅行","你在别的城里吃过什么点心？下回给我画一个吧。"),new("克拉拉·贝尔","慢慢挑。窗边那盘刚凉好，可以装进纸袋了。","问窗台的花","清早浇一小勺就好。厨房暖，花总比街上早开几天。","看订单","这两盘是街坊订的；留在架子上的，你尽管挑。") }),
        new("安维铁匠铺",new(103,130,145,255),new Goods[] {new("blade","素面铁剑",24,"剑柄缠麻，不饰宝石。"),new("shield","包铁木盾",18,"盾面保留了木纹。"),new("hammer","短柄工锤",12,"握把被师傅磨得顺手。")},
            new Keeper[] {new("加伦·安维","墙上是成品。先握握看，合手比漂亮要紧。","问修理","送来的旧货先挂木牌认领，这张工作台专留给它们。","聊儿子","他以前坐那张矮凳。出城这么久，不知道走到哪儿了。"),new("罗恩·米勒","师傅把成品摆好了。我那张图还不算成品啊。","看学徒图纸","这是我画的第一稿。师傅在旁边写了四个字：先做好柄。","问起梦想","想有一天把自己做的第一件好东西挂在这面墙上。") }),
        new("莫恩药草店",new(120,151,108,255),new Goods[] {new("oak","橡木之力",12,"药签：为自己或队友补充体力。"),new("dew","生命甘露",14,"药签：为自己或队友恢复生命。"),new("wind","风语赐福",12,"药签：为自己或队友提升速度。"),new("vine","枯藤诅咒",10,"灰签：削弱对手体力。"),new("thorn","荆棘之泪",14,"灰签：损伤对手生命。"),new("frost","寒霜冻结",12,"灰签：使对手迟缓。")},
            new Keeper[] {new("莉薇娅·莫恩","先看瓶签。麻绳系的是给同伴的，灰线系的可别拿错。","翻植物图鉴","昨夜下了雨。石缝里的小花只开一晚，我得趁早把它画下来。","问植物园","要是有块朝东的地，我想把耐阴的那些也种齐。"),new("赫尔达·莫恩","莉薇娅进林子去了。来，告诉我你找哪一瓶。","问古帝国","祖母留下过一张蓝花图谱。我找了大半辈子，还没碰上真的。","聊城里的井","你看过井边的四座神像吗？小时候我就爱坐在那里数它们。") }),
        new("格林杂货店",new(185,154,94,255),new Goods[] {new("tools","建造工具套装",18,"帆布包里是几件常用工具。"),new("timber","成捆木材",6,"用旧商队的麻绳扎好。"),new("stone","方整石料",7,"边角修齐，便于码放。"),new("chest","铜扣木箱",16,"留着放家当的木箱。"),new("map","山道地图",8,"岔路旁留有商队的铅笔记号。")},
            new Keeper[] {new("马蒂斯·格林","要木料还是地图？地图得收好，我可是走错过两天路的人。","问建房备料","木材、石料，还有一包工具。先算好用量，就不用多跑一趟。","看柜上的旧物","这只铜盒跟我走过三座城。上面的字没人认得，所以不卖。"),new("艾莉丝·格林","……你好。价格写在木牌上了。","看风景速写","是城西的山口。我照着地图画的，还没去过。","问喜欢的东西","书。旅行方面的书……还有地图。") })
    };
    internal static int Shift(Shop shop, double roomSeconds) => (int)(Math.Max(0d, roomSeconds) / 600d) % shop.Staff.Length;

    internal sealed class Worksite
    {
        internal readonly string Name, Art;
        internal readonly Vector2 Position;
        internal readonly int Seconds, Pay;
        internal Worksite(string name, string art, Vector2 position, int seconds, int pay)
            => (Name, Art, Position, Seconds, Pay) = (name, art, position, seconds, pay);
        internal bool Nearby(Vector2 feet) => (feet - Position).sqrMagnitude <= 3f * 3f;
    }

    internal static readonly Worksite[] Worksites = {
        new("砍伐场", "TimberYard", new(-104f, 10f), 12, 4),
        new("采石场", "StoneQuarry", new(110f, -11f), 15, 5)
    };

    // One deliberate start per shift. Dropping the site (walking away, changing mode or
    // losing focus) forfeits the shift; a completed shift cannot be collected twice.
    internal sealed class ShiftClock
    {
        internal Worksite Active { get; private set; }
        internal double Due { get; private set; }
        internal int Step(Worksite site, bool start, double now)
        {
            if (Active != site) Active = null;
            if (site == null) return 0;
            if (Active != null && now >= Due) { Active = null; return site.Pay; }
            if (Active == null && start) { Active = site; Due = now + site.Seconds; }
            return 0;
        }
    }

    [Serializable] internal sealed class Purse
    {
        public int coins = 80;
        public System.Collections.Generic.List<string> bag = new();
        internal int Count(string id) => bag.FindAll(x => x == id).Count;
        internal bool Buy(Goods item) { if (coins < item.Price) return false; coins -= item.Price; bag.Add(item.Id); return true; }
        const string Key = "valley-market.purse.1";
        internal static Purse Load() { try { var p = JsonUtility.FromJson<Purse>(PlayerPrefs.GetString(Key,"")); if (p?.bag != null && p.coins >= 0) return p; } catch (ArgumentException) {} return new(); }
        internal void Save() { PlayerPrefs.SetString(Key, JsonUtility.ToJson(this)); PlayerPrefs.Save(); }
    }
}
