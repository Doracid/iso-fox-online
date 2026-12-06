using UnityEngine;

internal static partial class CapitalScenery
{
    private static readonly Color Basalt = new Color32(59, 79, 78, 255);
    private static readonly Color Slate = new Color32(92, 110, 104, 255);
    private static readonly Color Timber = new Color32(84, 54, 39, 255);
    private static readonly Color Bronze = new Color32(167, 124, 68, 255);
    private static readonly Color Amber = new Color32(249, 186, 94, 255);
    private static readonly Color Marble = new Color32(210, 199, 172, 255);
    private static readonly Color Moss = new Color32(77, 102, 69, 255);
    private static readonly Color Water = new Color32(65, 125, 123, 255);
    private const int RoadsideAddressBase = 400, ShopAddressBase = 53;

    private static int DistrictAddress(int district, int plot) => district * (CapitalLayout.PlotsPerAxis * CapitalLayout.PlotsPerAxis) + plot;
    private static int DistrictCandidate(int district, int plot) => plot == 1 && district % 4 == 1 ? 4 : 0;
    private static int RoadsideCandidate(int plot, bool onBoulevard) => onBoulevard && plot % 3 != 0 ? 1 + plot % 4 : 0;
    private static int DistrictBusiness(int district,int plot) => StoreKind(CapitalLayout.Districts[district].Homes[plot],DistrictCandidate(district,plot));
    private static int RoadsideBusiness(int plot,bool onBoulevard) => StoreKind(CapitalLayout.RoadsideHomes[plot].Footprint,RoadsideCandidate(plot,onBoulevard));
    private static int CentralBusiness(int index) => StoreKind(CapitalLayout.Shops[index],index+1);

    internal static void AddColliders(GameObject root, PhysicsMaterial2D material)
    {
        for (int i = 0; i < CapitalLayout.Districts.Length; i++)
        {
            Rect[] homes = CapitalLayout.Districts[i].Homes;
            for (int j = 0; j < homes.Length; j++)
                Home(homes[j], DistrictAddress(i, j), DistrictBusiness(i, j), Vector2.down);
            foreach (var (area, _) in CourtyardFlowerBeds(i)) Box(area);
        }
        for (int i = 0; i < CapitalLayout.RoadsideHomes.Length; i++)
        {
            var home = CapitalLayout.RoadsideHomes[i];
            Home(home.Footprint, RoadsideAddressBase + i, RoadsideBusiness(i, home.OnBoulevard), home.Front);
        }
        for (int i = 0; i < CapitalLayout.Shops.Length; i++)
            Home(CapitalLayout.Shops[i], ShopAddressBase + i, CentralBusiness(i), Vector2.down);
        foreach (var (area, _) in LandmarkFlowerBeds()) Box(area);
        Box(CapitalLayout.Temple);
        Box(CapitalLayout.TempleSteps);
        Box(CapitalLayout.Library);
        Box(CapitalLayout.LibrarySteps);
        CapitalStatues.AddColliders(root, material);
        foreach (Vector2 outward in CapitalLayout.GateDirections)
        {
            Box(CapitalLayout.GatePier(outward, -1));
            Box(CapitalLayout.GatePier(outward, 1));
        }

        Circle(Vector2.zero, CapitalLayout.WellRadius);
        foreach (Vector2 lamp in CityLanterns()) Circle(lamp, LampBaseRadius);
        foreach (Vector2 basin in ParkBasins()) Circle(basin, ParkBasinRadius * ParkBasinRim);
        foreach (var (point, scale, _, _) in CountryTrees()) Circle(point, TrunkRadius * scale);
        foreach (var (point, scale, _, _) in CityTrees())
            if (CapitalLayout.Field.Contains(point)) Circle(point, TrunkRadius * scale);

        void Circle(Vector2 point, float radius)
        {
            var collider = root.AddComponent<CircleCollider2D>();
            collider.offset = point;
            collider.radius = radius;
            collider.sharedMaterial = material;
        }

        void Home(Rect footprint, int index, int business, Vector2 front)
        {
            Box(footprint);
            if (HouseFrontPlanter(HouseFacingDown(footprint, front), index, business) is not Rect planter) return;
            Vector2 offset = planter.center - footprint.center;
            Vector2 center = footprint.center + CapitalLayout.Across(front) * offset.x - front * offset.y;
            Box(front.x == 0f ? CapitalLayout.Centered(center, planter.width, planter.height)
                : CapitalLayout.Centered(center, planter.height, planter.width));
        }

        void Box(Rect area)
        {
            var collider = root.AddComponent<BoxCollider2D>();
            collider.offset = area.center;
            collider.size = area.size;
            collider.sharedMaterial = material;
        }
    }

    internal static void Build(MapGeometry floor, MapGeometry structures, MapGeometry shadows)
    {
        float half = CapitalLayout.CityHalfWidth + 2f;
        float backdrop = CapitalLayout.Field.width + 200f;
        Color countryGrass = new Color32(57, 81, 66, 255);
        floor.Tile(CapitalLayout.Centered(Vector2.zero, backdrop, backdrop), .12f, countryGrass);
        Pave(floor, CapitalLayout.Centered(Vector2.zero, half * 2f, half * 2f), .095f, Slate, 1.34f);
        for (int i = 0; i < CapitalLayout.GateDirections.Length; i++)
        {
            Vector2 outward = CapitalLayout.GateDirections[i];
            Vector2 along = CapitalLayout.Across(outward);
            // Keep the main gate approaches continuous.
            float length = half - 4.1f;
            for (int side = -1; side <= 1; side += 2)
                GrassPavingEdge(floor, outward * half + along * (side * (half + 4.1f) * .5f),
                    outward, length, 1.28f, .089f, 1.28f, i * 2003 + side * 137, countryGrass);
        }

        foreach (Rect track in CapitalLayout.CountryRoads)
        {
            floor.Tile(track, .083f, new Color32(114, 103, 75, 255));
            bool alongX = track.width > track.height;
            Vector2 axis = alongX ? Vector2.right : Vector2.up;
            Vector2 side = CapitalLayout.Across(axis);
            for (int i = -1; i <= 1; i += 2)
                floor.Tile(CapitalLayout.Centered(track.center + side * (.92f * i), alongX ? track.width : .26f,
                    alongX ? .26f : track.height), .079f, new Color32(133, 119, 87, 255));
        }
        foreach (var site in ValleyMarket.Worksites)
            floor.Tile(CapitalLayout.Centered(site.Position, 12f, 9f), .073f, site == ValleyMarket.Worksites[0]
                ? new Color32(123, 104, 75, 255) : new Color32(119, 121, 110, 255));

        foreach (Rect road in CapitalLayout.Avenues)
            Pave(floor, road, road.width > road.height ? .069f : .058f, Slate, 1.08f);
        foreach (Rect road in CapitalLayout.Boulevards)
            Pave(floor, road, road.width > road.height ? .044f : .039f, Color.Lerp(Slate, Marble, .21f), 1.17f);

        for (int i = 0; i < CapitalLayout.RoadsideHomes.Length; i++)
        {
            var home = CapitalLayout.RoadsideHomes[i];
            Pave(floor, home.Walkway, .054f, Slate, .73f);
            int shop = RoadsideBusiness(i, home.OnBoulevard);
            House(structures, shadows, home.Footprint, RoadsideAddressBase + i, shop, home.Front, home.OnBoulevard);
            if (i > 0 && home.OnBoulevard == CapitalLayout.RoadsideHomes[i - 1].OnBoulevard)
                PaveRoadsideAlley(floor, CapitalLayout.RoadsideHomes[i - 1].Footprint, home.Footprint);
        }

        for (int i = 0; i < CapitalLayout.Shops.Length; i++)
        {
            Rect shop = CapitalLayout.Shops[i];
            Pave(floor, CapitalLayout.Centered(shop.center + Vector2.down * .55f, shop.width + 2.2f, shop.height + 2.6f),
                .05f, Slate, .84f);
            House(structures, shadows, shop, ShopAddressBase + i, CentralBusiness(i));
        }

        CityLibrary(floor, structures, shadows);
        Plaza(floor, structures, shadows);
        Sanctuary(floor, structures, shadows);
        for (int i = 0; i < CapitalLayout.GateDirections.Length; i++)
            OuterGate(structures, shadows, CapitalLayout.GateDirections[i], i);

        for (int i = 0; i < CapitalLayout.Parks.Length; i++)
            Park(floor, structures, CapitalLayout.Parks[i], i);
        foreach (var (area, seed) in LandmarkFlowerBeds()) FlowerBed(structures, area, seed);
        BoulevardVerges(floor);
        foreach (var entrance in CapitalLayout.Entrances)
            EntrancePlaza(floor, entrance.Center, entrance.Mode);
        foreach (var (point, scale, seed, perimeter) in CityTrees())
        {
            Rect lawn = CapitalLayout.Centered(point, 2f, 2f);
            floor.Tile(lawn, .012f, Slate);
            Color grass = Color.Lerp(Moss, new Color32(69, 98, 72, 255), Pattern(seed));
            floor.Tile(lawn, .008f, grass);
            for (int side = 0; side < CapitalLayout.GateDirections.Length; side++)
            {
                Vector2 outward = CapitalLayout.GateDirections[side];
                GrassPavingEdge(floor, point + outward, -outward, 1.82f, .29f, .004f, .25f, seed * 53 + side * 9, grass);
            }
            Tree(structures, shadows, point, scale, seed, perimeter);
        }
        foreach (Vector2 lamp in CityLanterns()) Lantern(structures, shadows, lamp);
        foreach (Vector2 basin in ParkBasins()) Well(structures, shadows, basin, ParkBasinRadius, .42f);
    }

    private static float BoulevardStart(Vector2 outward) => outward == Vector2.up ? 28.2f : 16.8f;

    private static void BoulevardVerges(MapGeometry floor)
    {
        for (int direction = 0; direction < CapitalLayout.GateDirections.Length; direction++)
        {
            Vector2 outward = CapitalLayout.GateDirections[direction];
            Vector2 across = CapitalLayout.Across(outward);
            float start = BoulevardStart(outward);
            float end = CapitalLayout.CityHalfWidth - 1.4f;
            for (int side = -1; side <= 1; side += 2)
            {
                Vector2 sidewalk = outward * ((start + end) * .5f) + across * (side * 5.72f);
                Rect strip = outward.x == 0f ? CapitalLayout.Centered(sidewalk, 1.68f, end - start)
                    : CapitalLayout.Centered(sidewalk, end - start, 1.68f);
                Pave(floor, strip, .053f, Slate, .84f);

                float backEnd = CapitalLayout.CityHalfWidth - 19f;
                float backStart = Mathf.Max(start, 20.5f);
                Vector2 lane = outward * ((backStart + backEnd) * .5f) + across * (side * 11f);
                Rect backLane = outward.x == 0f ? CapitalLayout.Centered(lane, 1.20f, backEnd - backStart)
                    : CapitalLayout.Centered(lane, backEnd - backStart, 1.20f);
                Pave(floor, backLane, .057f, Slate, .72f);
            }
        }
    }

    internal static void BuildDistrict(MapGeometry floor, MapGeometry structures, MapGeometry shadows, int index)
    {
        var district = CapitalLayout.Districts[index];
        Color earth = Color.Lerp(Slate, Marble, .09f + Pattern(index + 43) * .12f);
        float halfBlock = CapitalLayout.HouseSpacing * .5f;
        for (int side = -1; side <= 1; side += 2)
        {
            Vector2 center = district.Area.center;
            Pave(floor, CapitalLayout.Centered(center + Vector2.right * (halfBlock * side), CapitalLayout.AlleyWidth, district.Area.height),
                .066f, earth, .69f);
            Pave(floor, CapitalLayout.Centered(center + Vector2.up * (halfBlock * side), district.Area.width, CapitalLayout.AlleyWidth),
                .061f, earth, .69f);
        }

        for (int i = 0; i < district.Homes.Length; i++)
        {
            int address = DistrictAddress(index, i);
            Rect home = district.Homes[i];
            Rect threshold = CapitalLayout.Centered(home.center + Vector2.down * .92f, home.width + .32f, home.height + .7f);
            Pave(floor, threshold, .077f, earth, .72f);
            House(structures, shadows, home, address, DistrictBusiness(index, i));
        }

        if (district.Commons.width > 0f)
        {
            Rect commons = district.Commons;
            Vector2 center = commons.center;
            float connection = CapitalLayout.HouseSpacing + CapitalLayout.AlleyWidth;
            Pave(floor, CapitalLayout.Centered(center, connection, CapitalLayout.AlleyWidth), .056f, Slate, .66f);
            Pave(floor, CapitalLayout.Centered(center, CapitalLayout.AlleyWidth, connection), .052f, Slate, .66f);
            Color stone = Color.Lerp(Slate, Marble, .26f);
            if (district.Green)
            {
                Pave(floor, commons, .047f, stone, .62f);
                Pave(floor, CapitalLayout.Centered(center, commons.width, CapitalLayout.AlleyWidth), .041f, stone, .65f);
                Pave(floor, CapitalLayout.Centered(center, CapitalLayout.AlleyWidth, commons.height), .036f, stone, .65f);
                foreach (var (area, seed) in CourtyardFlowerBeds(index)) FlowerBed(structures, area, seed);
            }
            else
            {
                floor.Tile(commons, .047f, Marble * .82f);
                Rect slab = CapitalLayout.Centered(center, commons.width - .29f, commons.height - .29f);
                Pave(floor, slab, .042f, stone, .57f);
            }
        }
    }

    private static void PaveRoadsideAlley(MapGeometry floor, Rect first, Rect second)
    {
        Vector2 delta = second.center - first.center;
        bool alongX = Mathf.Abs(second.center.x) > Mathf.Abs(second.center.y);
        float along = alongX ? Mathf.Abs(delta.x) : Mathf.Abs(delta.y);
        float across = alongX ? Mathf.Abs(delta.y) : Mathf.Abs(delta.x);
        if (along > 7.4f || along < 4f || across > .4f) return;

        Vector2 between = (first.center + second.center) * .5f;
        float depth = Mathf.Abs(alongX ? between.y : between.x) < 10f ? 5.6f : 5.44f;
        Rect alley = alongX ? CapitalLayout.Centered(between, 1.09f, depth)
            : CapitalLayout.Centered(between, depth, 1.09f);
        Pave(floor, alley, .051f, Slate, .72f);
    }

    private static void EntrancePlaza(MapGeometry floor, Vector2 point, CapitalLayout.Activity activity)
    {
        const float radius = CapitalLayout.EntranceRadius;
        Band(floor, point, 0f, radius, -.035f, Basalt, 72);
        Band(floor, point, 0f, .94f, -.025f, Color.Lerp(Slate, Marble, .50f), 48);
        for (int row = 0; row < 3; row++)
        {
            int count = 12 + 6 * row;
            float inner = row == 0 ? .98f : row == 1 ? 1.82f : 2.84f;
            float outer = row == 0 ? 1.78f : row == 1 ? 2.80f : radius - .035f;
            float step = 2f * Mathf.PI / count;
            for (int i = 0; i < count; i++)
            {
                float a = (i + .5f * (row % 2)) * step + .012f, b = a + step - .024f;
                Color stone = Color.Lerp(Slate, Marble, (row == 2 ? .52f : .30f) + .19f * Pattern(i + 47 * row));
                for (int j = 0; j < 3; j++)
                {
                    float u = Mathf.Lerp(a, b, j / 3f), v = Mathf.Lerp(a, b, (j + 1) / 3f);
                    floor.Quad(Polar(point, inner, u, -.025f), Polar(point, outer, u, -.025f),
                        Polar(point, outer, v, -.025f), Polar(point, inner, v, -.025f), stone);
                }
            }
        }
        if (activity == CapitalLayout.Activity.Trial) PracticeMarker(floor, point);
        if (activity == CapitalLayout.Activity.Challenge)
        {
            Color inlay = new Color32(98, 165, 195, 255);
            Band(floor, point, 2.89f, 3.02f, -.01f, inlay, 64);
            Band(floor, point, .65f, .81f, -.013f, inlay, 8);
        }
        if (activity == CapitalLayout.Activity.BossRaid)
        {
            Color inlay = Color.Lerp(new Color32(157, 86, 124, 255), Marble, .3f);
            Band(floor, point, 2.89f, 3.02f, -.01f, inlay, 64);
            Band(floor, point, .52f, .7f, -.013f, inlay, 6);
        }
    }

    private static void PracticeMarker(MapGeometry floor, Vector2 point)
    {
        Color stone = Color.Lerp(Slate, Basalt, .38f);
        Color inlay = Color.Lerp(Water, Marble, .37f);
        Band(floor, point, 0f, 1.02f, -.013f, stone, 32);
        Band(floor, point, .84f, 1f, -.01f, inlay, 32);
        Band(floor, point, .44f, .49f, -.009f, inlay, 32);
        floor.Quad(At(point + Vector2.left * .34f, -.007f), At(point + Vector2.up * .34f, -.007f),
            At(point + Vector2.right * .34f, -.007f), At(point + Vector2.down * .34f, -.007f), Marble);
    }

    private static void Plaza(MapGeometry floor, MapGeometry structures, MapGeometry shadows)
    {
        float outer = CapitalLayout.PlazaRadius;
        // Render the circle above the square while keeping both behind the player plane at z = 0.
        // Pave and Tile take depth. Band and Polar take elevation.
        const float squareDepth = .037f, frameDepth = .032f;
        const float circleBase = -.029f, circleStones = -.025f;
        const float circleRim = -.022f, circleBands = -.020f, circleSpokes = -.018f;
        Pave(floor, CapitalLayout.Centered(Vector2.zero, 2f * outer, 2f * outer),
            squareDepth, Color.Lerp(Slate, Marble, .46f), .91f);
        const float border = .15f;
        Color frame = Color.Lerp(Marble, Bronze, .24f);
        floor.Tile(new Rect(-outer, -outer, 2f * outer, border), frameDepth, frame);
        floor.Tile(new Rect(-outer, outer - border, 2f * outer, border), frameDepth, frame);
        floor.Tile(new Rect(-outer, -outer + border, border, 2f * (outer - border)), frameDepth, frame);
        floor.Tile(new Rect(outer - border, -outer + border, border, 2f * (outer - border)), frameDepth, frame);
        Band(floor, Vector2.zero, 0f, outer, circleBase, Basalt, 96);
        for (int row = 0; row < 15; row++)
        {
            float inner = row * .785f;
            int pieces = Mathf.Max(12, (row + 1) * 6);
            for (int i = 0; i < pieces; i++)
            {
                float start = (i + (row % 2) * .5f) * Mathf.PI * 2f / pieces;
                float end = start + Mathf.PI * 2f / pieces;
                float gap = .014f / Mathf.Max(.45f, inner);
                Color stone = Color.Lerp(Slate, Marble, .13f + Pattern(i + row * 113) * .28f);
                floor.Quad(Polar(Vector2.zero, inner + .017f, start + gap, circleStones),
                    Polar(Vector2.zero, inner + .017f, end - gap, circleStones),
                    Polar(Vector2.zero, inner + .769f, end - gap, circleStones),
                    Polar(Vector2.zero, inner + .769f, start + gap, circleStones), stone);
            }
        }
        Band(floor, Vector2.zero, 11.59f, 11.94f, circleRim, Marble, 96);
        Band(floor, Vector2.zero, 10.91f, 10.99f, circleBands, Bronze, 96);
        Band(floor, Vector2.zero, 6.18f, 6.32f, circleBands, Marble, 80);
        Band(floor, Vector2.zero, 2.65f, 2.75f, circleBands, Bronze, 64);
        for (int i = 0; i < 8; i++)
        {
            float angle = i * Mathf.PI / 4f;
            floor.Quad(Polar(Vector2.zero, 2.75f, angle - .043f, circleSpokes),
                Polar(Vector2.zero, 11.54f, angle - .012f, circleSpokes),
                Polar(Vector2.zero, 11.54f, angle + .012f, circleSpokes),
                Polar(Vector2.zero, 2.75f, angle + .043f, circleSpokes), Color.Lerp(Bronze, Marble, .38f));
        }

        PlazaWell(structures, shadows);
        CapitalStatues.CastShadows(shadows);
    }

    private static void Park(MapGeometry floor, MapGeometry structures, Rect area, int index)
    {
        Pave(floor, area, .043f, Slate, .82f);

        if (index % 2 != 0)
        {
            Vector2 bench = area.center + Vector2.up * 1.3f;
            Block(structures, bench + Vector2.left * .58f, .17f, .45f, 0f, .36f, Basalt);
            Block(structures, bench + Vector2.right * .58f, .17f, .45f, 0f, .36f, Basalt);
            Block(structures, bench, 1.46f, .52f, .35f, .46f, Timber);
            Block(structures, bench + Vector2.up * .25f, 1.46f, .12f, .46f, .79f, Timber);
        }
    }

    private static void Pave(MapGeometry mesh, Rect area, float z, Color stone, float size)
    {
        mesh.Tile(area, z, Color.Lerp(Basalt, stone, .36f));
        int row = 0;
        for (float y = area.yMin; y < area.yMax - .031f; y += size * .69f, row++)
        for (float x = area.xMin - (row % 2) * size * .5f; x < area.xMax - .031f; x += size)
        {
            float left = Mathf.Max(x, area.xMin) + .014f, right = Mathf.Min(x + size, area.xMax) - .014f;
            if (right <= left) continue;
            Rect tile = Rect.MinMaxRect(left, y + .014f, right, Mathf.Min(y + size * .69f, area.yMax) - .014f);
            int key = Mathf.FloorToInt(x * 47 + y * 113);
            mesh.Tile(tile, z - .003f, Color.Lerp(stone * .83f, stone * 1.10f, Pattern(key)));
        }
    }

    private static void Band(MapGeometry mesh, Vector2 center, float inner, float outer, float height, Color color, int count)
    {
        for (int i = 0; i < count; i++)
        {
            float a = i * Mathf.PI * 2f / count, b = (i + 1) * Mathf.PI * 2f / count;
            if (inner <= 0f)
                mesh.Triangle(At(center, height), Polar(center, outer, a, height), Polar(center, outer, b, height), color);
            else
                mesh.Quad(Polar(center, inner, a, height), Polar(center, outer, a, height),
                    Polar(center, outer, b, height), Polar(center, inner, b, height), color);
        }
    }

    private static Vector3 At(Vector2 p, float h) => new(p.x, p.y, -h);

    private static Vector3 Polar(Vector2 center, float radius, float angle, float h)
        => At(center + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius, h);

    private static float Pattern(int index) => ((uint)index * 2654435761u >> 24) / 255f;
}
