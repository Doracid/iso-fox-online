using System.Collections.Generic;
using UnityEngine;

internal static partial class CapitalScenery
{
    private const float PlazaWaterHeight = .93f;
    internal const float PlazaWellInnerRadius = CapitalLayout.WellRadius - .45f;
    private const float LampBaseRadius = .21f, TrunkRadius = .14f;
    private const float ParkBasinRadius = .66f, ParkBasinRim = 1.015f;

    private static IEnumerable<(Vector2 Point, Vector2 Along, Vector2 Side, int Seed, int Index)> BoulevardTrees()
    {
        for (int direction = 0; direction < CapitalLayout.GateDirections.Length; direction++)
        {
            Vector2 outward = CapitalLayout.GateDirections[direction];
            Vector2 across = CapitalLayout.Across(outward);
            for (int side = -1; side <= 1; side += 2)
            {
                int i = 0;
                for (float along = BoulevardStart(outward) + 2.05f; along < CapitalLayout.CityHalfWidth - 1.4f; along += 4.8f, i++)
                {
                    Vector2 point = outward * along + across * side * 4.21f;
                    if (!CapitalLayout.NeedsEntranceClearance(CapitalLayout.Centered(point, 2.4f, 2.4f)))
                        yield return (point, outward, across * side, direction * 29 + side * 7 + i, i);
                }
            }
        }
    }

    private static IEnumerable<(Vector2 Point, float Scale, int Seed, bool Perimeter)> CityTrees()
    {
        foreach (var (point, _, _, seed, _) in BoulevardTrees())
            yield return (point, .83f + Pattern(seed) * .30f, seed, false);

        for (int park = 0; park < CapitalLayout.Parks.Length; park++)
        for (int corner = 0; corner < 4; corner++)
        {
            if (corner >= 2 && park % 2 == 0) continue;
            int seed = park * 4 + corner;
            yield return (ParkCorner(CapitalLayout.Parks[park], ParkCornerSide(corner)), .75f + Pattern(seed) * .37f, seed, false);
        }

    }

    internal static IEnumerable<(Vector2 Point, float Scale, int Seed, bool Perimeter)> CountryTrees()
    {
        const float step = 8f;
        int reach = Mathf.CeilToInt(CapitalLayout.BoundaryDistance / step);
        for (int y = -reach; y <= reach; y++)
        for (int x = -reach; x <= reach; x++)
        {
            int seed = (x + reach) * 137 + y + reach;
            Vector2 p = new((x + Pattern(seed) * .8f) * step, (y + Pattern(seed + 97) * .8f) * step);
            if (!CapitalLayout.Field.Contains(p) || Mathf.Max(Mathf.Abs(p.x), Mathf.Abs(p.y)) < CapitalLayout.CityHalfWidth + 4f
                || Mathf.Min(Mathf.Abs(p.x), Mathf.Abs(p.y)) < 7f) continue;
            bool clearing = false;
            foreach (var site in ValleyMarket.Worksites)
                if ((p - site.Position).sqrMagnitude < 15f * 15f) clearing = true;
            if (clearing || Mathf.PerlinNoise(p.x * .029f + 32f, p.y * .029f + 32f) < (p.x < 0 ? .47f : .60f)) continue;
            yield return (p, 1.12f + Pattern(seed + 5) * .85f, seed, true);
        }
    }

    private static IEnumerable<Vector2> CityLanterns()
    {
        foreach (var (point, along, side, _, index) in BoulevardTrees())
            if (index % 3 == 1) yield return point + along * .95f - side * .63f;
        for (int side = -1; side <= 1; side += 2)
        {
            yield return new Vector2(side * 2.95f, -10.1f);
            yield return new Vector2(side * 2.95f, 10.1f);
            yield return new Vector2(side * 2.9f, CapitalLayout.Temple.yMin - 2.55f);
            foreach (Vector2 outward in CapitalLayout.GateDirections)
                yield return CapitalLayout.GatePier(outward, side).center + outward * 1.32f;
        }
    }

    private static IEnumerable<Vector2> ParkBasins()
    {
        for (int park = 0; park < CapitalLayout.Parks.Length; park += 2)
            yield return CapitalLayout.Parks[park].center;
    }

    private static void PlazaWell(MapGeometry mesh, MapGeometry shadows)
    {
        const int sides = 72, blocks = 24;
        const float lip = 1.44f;
        const float blockAngle = Mathf.PI * 2f / blocks;
        float outer = CapitalLayout.WellRadius, interior = PlazaWellInnerRadius;
        Vector2 center = Vector2.zero;
        Color stone = Color.Lerp(Slate, Marble, .49f);
        Color edge = Color.Lerp(stone, Marble, .55f);
        Color mortar = Color.Lerp(Basalt, Slate, .17f);

        Band(mesh, center, 0f, outer + .32f, .041f, mortar, sides);
        Band(mesh, center, outer + .075f, outer + .265f, .048f, stone, sides);
        Band(mesh, center, outer + .196f, outer + .218f, .052f, Bronze * .88f, sides);
        Surface(outer, .041f, outer, .135f, Slate);
        Surface(outer, .135f, outer - .18f, .255f, stone);
        Surface(outer - .18f, .251f, outer - .18f, 1.25f, mortar);

        for (int row = 0; row < 3; row++)
        for (int block = 0; block < blocks; block++)
        {
            float a = (block + (row % 2) * .5f) * blockAngle + .012f;
            float b = a + blockAngle - .024f;
            float height = .26f + row * .312f;
            float face = outer - .103f + .029f * Pattern(block + row * 23);
            Color tint = Color.Lerp(stone, Slate, Pattern(block + row * 31) * .34f);
            Segment(outer - .184f, height, face, height + .044f, a, b, tint * .90f);
            Segment(face, height + .044f, face, height + .261f, a, b, tint);
            Segment(face, height + .261f, outer - .180f, height + .297f, a, b, tint * 1.12f);
        }

        Surface(outer - .185f, 1.18f, outer - .035f, 1.24f, edge);
        Surface(outer - .035f, 1.24f, outer - .035f, 1.32f, Slate);
        Surface(outer - .035f, 1.32f, outer - .065f, lip, edge);
        Band(mesh, center, interior + .073f, outer - .065f, lip, mortar, sides);
        Surface(interior + .073f, lip, interior, lip - .075f, stone);
        Surface(interior, lip - .075f, interior, PlazaWaterHeight - .026f, Basalt * .82f);
        for (int block = 0; block < blocks; block++)
        {
            float a = block * blockAngle + .007f;
            Color tint = Color.Lerp(edge, stone, .12f + Pattern(block + 32) * .47f);
            Segment(interior + .073f, lip + .006f, outer - .065f, lip + .006f, a, a + blockAngle - .014f, tint);
        }
        Band(mesh, center, outer - .209f, outer - .185f, lip + .011f, Bronze, sides);
        Band(mesh, center, interior + .092f, interior + .116f, lip + .010f, Slate, sides);
        for (int i = 0; i < 8; i++)
        {
            float angle = (i + .5f) * Mathf.PI / 4f;
            float radius = outer - .063f;
            mesh.Quad(Polar(center, radius - .016f, angle - .052f, .748f), Polar(center, radius, angle, .863f),
                Polar(center, radius - .016f, angle + .052f, .748f), Polar(center, radius, angle, .633f), edge);
            mesh.Quad(Polar(center, radius + .005f, angle - .024f, .748f), Polar(center, radius + .005f, angle, .808f),
                Polar(center, radius + .005f, angle + .024f, .748f), Polar(center, radius + .005f, angle, .688f), Bronze);
        }

        shadows.PrismShadow(CapitalLayout.Centered(center, outer * 1.46f, outer * 1.46f), lip, .33f);

        void Surface(float lowRadius, float low, float highRadius, float high, Color color)
        {
            for (int i = 0; i < sides; i++)
            {
                float a = i * Mathf.PI * 2f / sides;
                Segment(lowRadius, low, highRadius, high, a, a + Mathf.PI * 2f / sides, color);
            }
        }

        void Segment(float lowRadius, float low, float highRadius, float high, float a, float b, Color color)
        {
            float light = .89f + .11f * Mathf.Cos((a + b) * .5f + 2.15f);
            mesh.Quad(Polar(center, lowRadius, a, low), Polar(center, lowRadius, b, low),
                Polar(center, highRadius, b, high), Polar(center, highRadius, a, high), color * light);
        }
    }

    internal static Mesh PlazaWellWater()
    {
        const int sides = 72;
        const float radius = PlazaWellInnerRadius + .012f;
        var water = new MapGeometry();
        Vector2 center = Vector2.zero;
        Color deepWater = new Color32(36, 89, 87, 255);
        Color waterLight = new Color32(80, 147, 132, 255);
        for (int i = 0; i < sides; i++)
        {
            float a = i * Mathf.PI * 2f / sides, b = (i + 1) * Mathf.PI * 2f / sides;
            water.Triangle(At(center, PlazaWaterHeight), Polar(center, radius, a, PlazaWaterHeight),
                Polar(center, radius, b, PlazaWaterHeight), waterLight, deepWater, deepWater);
        }
        return water.Build("水井水面");
    }

    internal static Mesh PlazaWellMotes()
    {
        var particles = new MoonlitForestMotes();
        Color silver = new Color32(168, 255, 226, 217);
        Color gold = new Color32(255, 221, 151, 239);
        for (int i = 0; i < 26; i++)
        {
            float angle = i * 2.399963f;
            float radius = .24f + Pattern(i * 43 + 17) * .83f;
            float height = PlazaWaterHeight + .24f + Pattern(i * 83 + 49) * 1.53f;
            particles.Add(Polar(Vector2.zero, radius, angle, height), i % 3 == 0 ? gold : silver,
                .095f + Pattern(i * 59 + 33) * .080f, angle, .48f + Pattern(i * 31 + 9) * .44f,
                .38f + Pattern(i * 71 + 27) * .49f);
        }
        return particles.Build("水井流光");
    }

    private static void Well(MapGeometry mesh, MapGeometry shadows, Vector2 center, float size, float height)
    {
        Band(mesh, center, 0f, size * 1.13f, .076f, Slate, 48);
        Band(mesh, center, 0f, size * .79f, height * .38f, Water, 48);
        Band(mesh, center, size * .79f, size * .92f, height, Basalt, 48);
        for (int row = 0; row < 4; row++)
        {
            float bottom = height * row * .25f, top = height * (row + 1) * .25f - .016f;
            float outer = size * (row == 3 ? ParkBasinRim : .926f);
            for (int i = 0; i < 24; i++)
            {
                float a = (i + (row % 2) * .5f) * Mathf.PI / 12f + .008f;
                float b = a + Mathf.PI / 12f - .016f;
                Color stone = Color.Lerp(Slate, Marble, .14f + Pattern(i + row * 41) * .42f);
                float light = .84f + .16f * Mathf.Cos(a + 2.15f);
                mesh.Quad(Polar(center, outer, a, bottom), Polar(center, outer, b, bottom),
                    Polar(center, outer, b, top), Polar(center, outer, a, top), stone * light);
                mesh.Quad(Polar(center, size * .785f, a, height * .28f), Polar(center, size * .785f, b, height * .28f),
                    Polar(center, size * .785f, b, top), Polar(center, size * .785f, a, top), Basalt * .75f);
                if (row == 3)
                    mesh.Quad(Polar(center, outer, a, top), Polar(center, outer, b, top),
                        Polar(center, size * .785f, b, top), Polar(center, size * .785f, a, top), stone);
            }
        }
        for (int ring = 1; ring < 4; ring++)
        {
            float radius = size * ring * .18f;
            Band(mesh, center + new Vector2(.11f, -.12f) * size, radius, radius + size * .014f,
                height * .38f + .003f, Color.Lerp(Water, Marble, .21f - ring * .03f), 36);
        }
        shadows.PrismShadow(CapitalLayout.Centered(center, size * 1.4f, size * 1.4f), height, .33f);
    }

    private static void Lantern(MapGeometry mesh, MapGeometry shadows, Vector2 p)
    {
        Column(mesh, p, LampBaseRadius, 0f, .19f, Slate, 8);
        Column(mesh, p, .061f, .18f, 1.33f, Timber, 8);
        Color glass = Amber;
        glass.a = .125f;
        Column(mesh, p, .139f, 1.26f, 1.61f, glass, 8);
        Facet(mesh, p, .22f, 1.61f, 1.83f, Basalt, 8, .046f);
        shadows.PrismShadow(CapitalLayout.Centered(p, .33f, .33f), 1.43f, .23f);
    }

    private static Rect FlowerBedFootprint(Vector2 center) => CapitalLayout.Centered(center, 1.12f, .50f);

    private static IEnumerable<(Rect Area, int Seed)> LandmarkFlowerBeds()
    {
        for (int side = -1; side <= 1; side += 2)
            yield return (FlowerBedFootprint(new(side * 4.66f, CapitalLayout.Temple.yMin - .49f)), side + 3);

        for (int index = 0; index < CapitalLayout.Parks.Length; index++)
        for (int corner = 0; corner < 4; corner++)
        {
            Rect park = CapitalLayout.Parks[index];
            Vector2 side = ParkCornerSide(corner);
            Vector2 tree = ParkCorner(park, side);
            // A low planter should leave a fox-sized opening across the park's central path.
            float row = Mathf.Max(.82f, Mathf.Abs(tree.y - park.center.y) - .64f);
            yield return (FlowerBedFootprint(new(tree.x + side.x * .22f, park.center.y + side.y * row)), corner + index);
        }
    }

    private static IEnumerable<(Rect Area, int Seed)> CourtyardFlowerBeds(int index)
    {
        var district = CapitalLayout.Districts[index];
        if (!district.Green || district.Commons.width <= 0f) yield break;
        for (int x = -1; x <= 1; x += 2)
        for (int y = -1; y <= 1; y += 2)
            yield return (FlowerBedFootprint(district.Commons.center + new Vector2(x, y) * 1.29f), index + x + 2 * y);
    }

    private static Vector2 ParkCornerSide(int corner) => new(corner % 2 == 0 ? -1f : 1f, corner < 2 ? -1f : 1f);

    private static Vector2 ParkCorner(Rect park, Vector2 side)
        => park.center + Vector2.Scale(side, (park.size - new Vector2(.64f, .6f)) * .30f);

    private static void FlowerBed(MapGeometry mesh, Rect area, int index)
    {
        Vector2 p = area.center;
        Block(mesh, p, area.width, area.height, 0f, .18f, Slate);
        Block(mesh, p, area.width - .12f, area.height - .12f, .18f, .23f, Timber);
        for (int bloom = 0; bloom < 7; bloom++)
        {
            var point = p + new Vector2((bloom % 4 - 1.5f) * .23f, (bloom / 4 - .5f) * .18f);
            float height = .32f + .13f * Pattern(index * 7 + bloom);
            Column(mesh, point, .034f, .23f, height, Moss, 5);
            Facet(mesh, point, .077f, height - .02f, height + .054f,
                bloom % 3 == 0 ? Marble : Color.Lerp(Amber, new Color32(151, 75, 75, 255), Pattern(bloom + index)), 6, .021f);
        }
    }

    internal static void Tree(MapGeometry mesh, MapGeometry shadows, Vector2 p, float scale, int index, bool evergreen)
    {
        Color foliage = evergreen
            ? Color.Lerp(new Color32(36, 66, 63, 255), new Color32(66, 102, 78, 255), Pattern(index))
            : Color.Lerp(Moss, new Color32(144, 136, 66, 255), Pattern(index));
        Column(mesh, p, TrunkRadius * scale, 0f, 2.35f * scale, Timber, 7);
        int tiers = evergreen ? 4 : 3;
        int sides = evergreen ? 7 : 9;
        Vector2 bend = new Vector2(Pattern(index * 5 + 12) - .5f, Pattern(index * 7 - 9) - .5f) * scale;
        for (int tier = 0; tier < tiers; tier++)
        {
            float radius = scale * (evergreen ? 1.38f - tier * .245f : 1.10f - tier * .23f);
            float bottom = scale * (1.02f + tier * (evergreen ? .57f : .68f));
            Vector2 canopy = p + bend * (tier * .10f);
            Vector3 tip = At(canopy + bend * .15f, bottom + scale * (evergreen ? 1.52f : 1.48f));
            Vector3 underside = At(canopy, bottom + .06f * scale);
            float twist = Pattern(index + 19) + tier * .19f;
            Color tierTint = foliage * (.81f + tier * .12f);
            for (int side = 0; side < sides; side++)
            {
                int next = (side + 1) % sides;
                float a = side * Mathf.PI * 2f / sides + twist, b = next * Mathf.PI * 2f / sides + twist;
                float r0 = Radius(side), r1 = Radius(next);
                Vector3 lowA = Polar(canopy, r0, a, SkirtHeight(side)), lowB = Polar(canopy, r1, b, SkirtHeight(next));
                Vector3 highA = Polar(canopy, r0 * .73f, a, bottom + scale * .43f);
                Vector3 highB = Polar(canopy, r1 * .73f, b, bottom + scale * .43f);
                Color face = tierTint * (.91f + .16f * Mathf.Cos(a + Mathf.PI / sides + 2.15f));
                mesh.Triangle(underside, lowB, lowA, face * .73f);
                mesh.Quad(lowA, lowB, highB, highA, face * .91f);
                mesh.Triangle(highA, highB, tip, face);
            }

            float Radius(int side) => radius * (.93f + Pattern(index + tier * 31 + side * 17) * .14f);
            float SkirtHeight(int side) => bottom + scale * (Pattern(index + tier * 29 - side * 13) - .5f) * .14f;
        }
        shadows.PrismShadow(CapitalLayout.Centered(p, scale * .88f, scale * .82f), scale * 2.1f, .32f);
    }
}
