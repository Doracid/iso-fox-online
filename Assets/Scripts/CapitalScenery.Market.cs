using System.Collections.Generic;
using UnityEngine;

internal static partial class CapitalScenery
{
    // Compare building centers to the central well (world origin). All city systems
    // consult these same four lots, so a retired shop cannot keep a sign or a door.
    private static readonly Rect[] StoreLots = SelectStoreLots();
    private static Rect[] SelectStoreLots()
    {
        var lots = new Rect[5];
        void Consider(Rect lot, int kind)
        {
            if (kind != 0 && (lots[kind].width == 0 || lot.center.sqrMagnitude < lots[kind].center.sqrMagnitude)) lots[kind] = lot;
        }
        for (int i=0;i<CapitalLayout.Shops.Length;i++) Consider(CapitalLayout.Shops[i],i+1);
        for (int i=0;i<CapitalLayout.RoadsideHomes.Length;i++)
        {
            var h=CapitalLayout.RoadsideHomes[i]; Consider(h.Footprint,RoadsideCandidate(i,h.OnBoulevard));
        }
        for (int i=0;i<CapitalLayout.Districts.Length;i++)
        {
            var homes=CapitalLayout.Districts[i].Homes;
            for(int j=0;j<homes.Length;j++) Consider(homes[j],DistrictCandidate(i,j));
        }
        return lots;
    }
    private static int StoreKind(Rect lot,int candidate) => candidate!=0 && StoreLots[candidate].Equals(lot) ? candidate : 0;
    internal static readonly List<(Vector2 Door, Vector2 Front, int Kind)> MarketDoors = BuildMarketDoors();
    private static List<(Vector2,Vector2,int)> BuildMarketDoors()
    {
        var doors = new List<(Vector2,Vector2,int)>();
        for (int i=0;i<CapitalLayout.Shops.Length;i++) Add(CapitalLayout.Shops[i],Vector2.down,CentralBusiness(i));
        for (int i=0;i<CapitalLayout.RoadsideHomes.Length;i++) { var h=CapitalLayout.RoadsideHomes[i]; Add(h.Footprint,h.Front,RoadsideBusiness(i,h.OnBoulevard)); }
        for (int i=0;i<CapitalLayout.Districts.Length;i++) { var homes=CapitalLayout.Districts[i].Homes; for(int j=0;j<homes.Length;j++) Add(homes[j],Vector2.down,DistrictBusiness(i,j)); }
        doors.Add((CivicDoor(CapitalLayout.TempleSteps),Vector2.down,5));
        doors.Add((CivicDoor(CapitalLayout.LibrarySteps),Vector2.down,6));
        return doors;
        void Add(Rect r,Vector2 front,int kind) { if(kind!=0) doors.Add((r.center+front*((front.x==0?r.height:r.width)*.5f+.92f),front,kind)); }
    }
    internal static Vector2 CivicDoor(Rect steps) => new(steps.center.x, steps.yMin-.86f);
    internal static int NearShop(Vector2 p)
    {
        int kind=0; float nearest=1.15f*1.15f;
        foreach(var shop in MarketDoors) { Vector2 d=p-shop.Door; float depth=Vector2.Dot(d,shop.Front); if(depth<-.48f || d.sqrMagnitude>=nearest) continue; nearest=d.sqrMagnitude;kind=shop.Kind; }
        return kind;
    }
}
