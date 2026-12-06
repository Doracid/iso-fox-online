using System.Collections.Generic;
using UnityEngine;
using Random = System.Random;

internal static class MoonlitForestScenery
{
    private static readonly Color Bark = new Color32(53, 48, 67, 255);
    private static readonly Color Stone = new Color32(65, 78, 99, 255);
    private static readonly Color FernLeaf = new Color32(48, 103, 101, 255);
    private static readonly Color Mint = new Color32(115, 235, 194, 255);
    private static readonly Color Lilac = new Color32(164, 153, 242, 255);
    private static readonly Color Amber = new Color32(255, 222, 138, 255);

    private static readonly Color[] Canopies =
    {
        new Color32(44, 94, 94, 255), new Color32(40, 79, 98, 255),
        new Color32(64, 76, 111, 255), new Color32(48, 104, 101, 255)
    };

    internal static void Build(MapGeometry grove, MapGeometry shadows, MoonlitForestMotes motes)
    {
        var random = new Random(72064);
        Rect field = MoonlitForestLayout.Field;
        int treeIndex = 0;
        for (float y = field.yMin - 12f; y < field.yMax + 13f; y += 4.25f)
        for (float x = field.xMin - 12f; x < field.xMax + 13f; x += 4.25f)
        {
            Vector2 point = new Vector2(x, y) + Offset(random, 1.15f);
            float shore = MoonlitForestLayout.ShoreDistance(point);
            if (shore < 1.9f || MoonlitForestLayout.OpenGround(point, 2.25f))
                continue;
            float chance = field.Contains(point) ? .63f : .82f;
            if (random.NextDouble() < chance)
                Tree(grove, shadows, point, Range(random, .76f, 1.27f), treeIndex++, random);
        }

        for (int i = 0; i < 260; i++)
        {
            Vector2 point = new(Range(random, -43f, 43f), Range(random, -39f, 39f));
            if (MoonlitForestLayout.OpenGround(point, .8f) || MoonlitForestLayout.ShoreDistance(point) < .55f)
                continue;
            if (i % 8 == 0)
                CrystalCluster(grove, shadows, motes, point, i % 3 == 0 ? Mint : Lilac, Range(random, .68f, 1.04f), random);
            else if (i % 5 == 0)
                MushroomCluster(grove, shadows, motes, point, i % 2 == 0 ? Amber : Mint, random);
            else
                Fern(grove, point, Range(random, .42f, .85f), random);
        }

        for (int y = -8; y <= 8; y++)
        for (int x = -9; x <= 9; x++)
        {
            Vector2 point = new Vector2(x, y) * 4.35f + Offset(random, 1.65f);
            float shore = MoonlitForestLayout.ShoreDistance(point);
            if (shore > -.8f && (!MoonlitForestLayout.OpenGround(point, -.2f) || (x + y) % 3 == 0))
                Firefly(motes, point, random, shore < 2f ? 1f : .8f);
        }

        for (int side = -1; side <= 1; side += 2)
        {
            Lantern(grove, shadows, motes, new Vector2(side * 16.65f, -11.6f), Mint);
            Lantern(grove, shadows, motes, new Vector2(side * 16.65f, 11.6f), Mint);
            Lantern(grove, shadows, motes, new Vector2(side * 9.2f, 16.6f), Mint);
            Lantern(grove, shadows, motes, new Vector2(side * 9.2f, -16.6f), Mint);
            Lantern(grove, shadows, motes, MoonlitForestLayout.Spawn + new Vector2(side * 5.25f, 2.8f), Amber);
            Rect practice = MoonlitForestLayout.Practice;
            Lantern(grove, shadows, motes, new Vector2(side * (practice.width * .5f - 1.2f), practice.yMin + 1.1f), Mint);
        }
        Lantern(grove, shadows, motes, new Vector2(24f, -3.35f), Amber);
        Lantern(grove, shadows, motes, new Vector2(24f, 3.35f), Amber);
        Lantern(grove, shadows, motes, new Vector2(21.6f, 21.4f), Mint);
        Lantern(grove, shadows, motes, new Vector2(23.8f, 27.2f), Amber);
        Lantern(grove, shadows, motes, MoonlitForestLayout.Portal + new Vector2(-4.4f, -2.8f), Lilac);
        Lantern(grove, shadows, motes, MoonlitForestLayout.Portal + new Vector2(4.4f, 2.8f), Lilac);
        PortalArch(grove, shadows, motes, MoonlitForestLayout.Portal, random);

        foreach (Rect area in MoonlitForestLayout.Reserves)
        {
            Vector2 corner = new(area.xMin + .55f, area.yMin + .55f);
            for (int i = 0; i < 4; i++)
            {
                Vector2 point = corner + new Vector2((i % 2) * (area.width - 1.1f), (i / 2) * (area.height - 1.1f));
                grove.Prism(new Rect(point - Vector2.one * .18f, Vector2.one * .36f), 0f, .28f,
                    Color.Lerp(Stone, Lilac, .46f), Stone, Stone * .82f);
                motes.Add(AtHeight(point, .32f), Lilac, .36f, i, 0f, .6f);
            }
        }
    }

    internal static void Lantern(MapGeometry grove, MapGeometry shadows, MoonlitForestMotes motes, Vector2 point, Color light)
    {
        var baseArea = new Rect(point - Vector2.one * .23f, Vector2.one * .46f);
        grove.Prism(baseArea, 0f, .15f, Stone, Stone * .75f, Stone * .63f);
        grove.Prism(new Rect(point - Vector2.one * .065f, Vector2.one * .13f), .15f, 1.1f, Bark, Bark, Bark * .8f);
        var glass = new Rect(point - Vector2.one * .12f, Vector2.one * .24f);
        grove.Prism(glass, 1.03f, 1.36f, light, Color.Lerp(Bark, light, .77f), Color.Lerp(Bark, light, .65f));
        grove.Prism(baseArea, 1.36f, 1.45f, Stone, Stone * .75f, Stone * .63f);
        GroundTint(shadows, point, 1.66f, 1.48f, GlowTint(light, .19f));
        motes.Add(AtHeight(point, 1.18f), light, .80f, point.x, 0f, .49f);
    }

    internal static void PortalArch(MapGeometry grove, MapGeometry shadows, MoonlitForestMotes motes, Vector2 portal, Random random)
    {
        Vector2 center = portal + new Vector2(.78f, .78f);
        Vector2 across = new(.7071f, -.7071f);
        Vector2 depth = new(.7071f, .7071f);
        Color rim = Color.Lerp(Stone, Lilac, .56f);
        for (int side = -1; side <= 1; side += 2)
        {
            Vector2 foot = center + across * (side * 1.62f);
            grove.Prism(new Rect(foot - Vector2.one * .31f, Vector2.one * .62f), 0f, 1.34f,
                rim, Stone, rim * .59f);
            GroundTint(shadows, foot, .7f, .6f, GlowTint(Lilac, .32f));
        }
        const int segments = 12;
        for (int i = 0; i < segments; i++)
        {
            float a = i * Mathf.PI / segments, b = (i + 1) * Mathf.PI / segments;
            Vector3 innerA = Arc(a, 1.36f, -.18f), innerB = Arc(b, 1.36f, -.18f);
            Vector3 outerA = Arc(a, 1.88f, -.18f), outerB = Arc(b, 1.88f, -.18f);
            grove.Quad(innerA, outerA, outerB, innerB, Color.Lerp(rim, Stone, i % 2 == 0 ? .09f : .31f));
            grove.Quad(outerA, Arc(a, 1.88f, .27f), Arc(b, 1.88f, .27f), outerB, Stone);
            grove.Quad(innerB, Arc(b, 1.36f, .27f), Arc(a, 1.36f, .27f), innerA, rim * .68f);
            motes.Add(Arc((a + b) * .5f, 1.3f, -.27f), Lilac, Range(random, .25f, .47f),
                i * .73f, .34f, .75f);
        }
        for (int i = 0; i < 14; i++)
            Firefly(motes, center + Offset(random, 1.35f), random, .95f);

        Vector3 Arc(float angle, float radius, float thickness) =>
            AtHeight(center + across * (Mathf.Cos(angle) * radius) + depth * thickness,
                1.28f + Mathf.Sin(angle) * radius);
    }

    internal static void BuildChallengeGroves(MapGeometry grove, MapGeometry shadows, MoonlitForestMotes motes)
    {
        var random = new Random(48219);
        Vector2[] trees = { new(-15, 5), new(-11.5f, 5.5f), new(-15.5f, -4.8f),
            new(-9, -5.4f), new(10.8f, 5.3f), new(15.1f, 4.2f), new(14.8f, -4.9f), new(9, -5.8f),
            new(25.8f, 4.3f), new(31.8f, 4.1f), new(31.5f, -4.4f), new(25.8f, -4.3f) };
        for (int i = 0; i < trees.Length; i++)
            Tree(grove, shadows, trees[i], .85f + i % 3 * .13f, i, random);
        for (int i = 0; i < 38; i++)
        {
            float x = i % 2 == 0 ? Range(random, -16, -7.1f) : Range(random, 8, 16);
            float y = Range(random, -6, 6);
            Vector2 point = new(x, y);
            if (Mathf.Abs(y) < 2.2f) continue;
            if (i % 7 == 0) CrystalCluster(grove, shadows, motes, point, i % 2 == 0 ? Lilac : Mint, .65f, random);
            else if (i % 5 == 0) MushroomCluster(grove, shadows, motes, point, Mint, random);
            else Fern(grove, point, .5f, random);
            Firefly(motes, point, random, .7f);
        }
    }

    internal static void CottageShadow(MapGeometry shadows, Bounds footprint)
    {
        GroundTint(shadows, footprint.center, footprint.extents.x * 1.45f, footprint.extents.y * 1.4f,
            new Color(.023f, .045f, .082f, .44f));
        shadows.PrismShadow(new Rect(footprint.min, footprint.size), 2.35f, .34f);
    }

    internal static void BuildArenaSurrounds(MapGeometry grove, MapGeometry shadows, MoonlitForestMotes motes, Rect field)
    {
        var random = new Random(59107);
        for (int side = 0; side < 4; side++)
        {
            int slots = side % 2 == 0 ? 7 : 6;
            // Leave a sightline over the front walls and keep southern roots behind the creek.
            float treeLine = side switch { 0 => 11.2f, 3 => 7.6f, _ => 4.8f };
            for (int i = 0; i < slots; i++)
            {
                float along = (i + Range(random, .28f, .72f)) / slots;
                float outerAlong = (i + Range(random, .10f, .90f)) / slots;
                int index = i + side * 7;
                Vector2 tree = ArenaEdge(field, side, along, treeLine + Range(random, 0f, 2.9f));
                Tree(grove, shadows, tree, Range(random, .85f, 1.15f), index, random);
                Vector2 deeperTree = ArenaEdge(field, side, outerAlong, Range(random, 15.4f, 21f));
                Tree(grove, shadows, deeperTree, Range(random, .82f, 1.23f), index + 29, random);
                Fern(grove, tree + Offset(random, 1.7f), Range(random, .46f, .88f), random);

                Vector2 verge = ArenaEdge(field, side, along, Range(random, 2.7f, 3.8f));
                if (index % 3 == 0)
                    CrystalCluster(grove, shadows, motes, verge, index % 2 == 0 ? Lilac : Mint,
                        Range(random, .88f, 1.12f), random);
                else
                    MushroomCluster(grove, shadows, motes, verge, index % 4 == 1 ? Amber : Mint, random);
                Fern(grove, verge + Offset(random, 1.35f), Range(random, .43f, .73f), random);
                Firefly(motes, ArenaEdge(field, side, along, Range(random, 5f, 7.5f)), random, .75f);
                Firefly(motes, ArenaEdge(field, side, outerAlong, Range(random, 9f, 14f)), random, .88f);
                Firefly(motes, deeperTree + Offset(random, 2.7f), random, 1f);
            }
        }
    }

    private static Vector2 ArenaEdge(Rect field, int side, float along, float distance) => side switch
    {
        0 => new(Mathf.Lerp(field.xMin, field.xMax, along), field.yMin - distance),
        1 => new(field.xMax + distance, Mathf.Lerp(field.yMin, field.yMax, along)),
        2 => new(Mathf.Lerp(field.xMin, field.xMax, along), field.yMax + distance),
        _ => new(field.xMin - distance, Mathf.Lerp(field.yMin, field.yMax, along))
    };

    private static void MushroomCluster(MapGeometry grove, MapGeometry shadows, MoonlitForestMotes motes,
        Vector2 point, Color glow, Random random)
    {
        GroundTint(shadows, point, .78f, .63f, GlowTint(glow, .25f));
        for (int i = 0; i < 5; i++)
        {
            Vector2 offset = i == 0 ? Vector2.zero : Offset(random, .70f);
            Mushroom(grove, motes, point + offset, Range(random, .24f, .64f), glow, random);
        }
        Fern(grove, point + new Vector2(-.54f, .40f), .73f, random);
        motes.Add(AtHeight(point, .85f), glow, .26f, Range(random, 0f, 6.28f), .66f, .54f);
    }

    private static void Firefly(MoonlitForestMotes motes, Vector2 point, Random random, float brightness)
    {
        float roll = Range(random, 0f, 1f);
        Color color = roll < .24f ? Amber : roll < .44f ? Lilac : Mint;
        color.a = Range(random, .54f, 1f) * brightness;
        motes.Add(AtHeight(point, Range(random, .28f, 2.65f)), color, Range(random, .16f, .40f),
            Range(random, 0f, 6.28f), Range(random, .45f, 1.85f), Range(random, .36f, .80f));
    }

    private static void Tree(MapGeometry mesh, MapGeometry shadows, Vector2 point, float scale, int index, Random random)
    {
        bool pine = index % 5 < 2;
        Color leaves = Canopies[index % Canopies.Length] * Range(random, .83f, 1.16f);
        Vector2 lean = Offset(random, .58f) * scale;
        Vector3 root = AtHeight(point, 0f);
        Vector3 fork = AtHeight(point + lean * .32f, .95f * scale);
        Vector3 crown = AtHeight(point + lean, (pine ? 2.65f : 2.08f) * scale);
        GroundTint(shadows, point + new Vector2(.58f, .38f) * scale, 2.26f * scale, 1.65f * scale,
            new Color(.023f, .045f, .082f, .67f));
        Trunk(mesh, root, fork, .30f * scale, .17f * scale, Bark, 7);
        Trunk(mesh, fork, crown, .17f * scale, .070f * scale, Bark, 7);
        for (int i = 0; i < 4; i++)
        {
            float angle = (i + Range(random, -.26f, .26f)) * 1.57f;
            Vector2 direction = new(Mathf.Cos(angle), Mathf.Sin(angle));
            Trunk(mesh, AtHeight(point, .19f * scale), AtHeight(point + direction * (.77f * scale), .03f),
                .15f * scale, .024f * scale, Bark * .88f, 5);
        }

        if (pine)
        {
            for (int tier = 0; tier < 4; tier++)
            {
                float radius = (1.60f - tier * .29f) * scale;
                Vector2 basePoint = point + lean * (.35f + tier * .23f);
                float height = (.98f + tier * .56f) * scale;
                Canopy(mesh, basePoint, height, radius, (1.12f - tier * .08f) * scale,
                    leaves * (.85f + tier * .13f), tier * .35f + index, true);
            }
            return;
        }

        for (int i = 0; i < 4; i++)
        {
            float angle = index + i * 1.57f;
            Vector2 direction = new(Mathf.Cos(angle), Mathf.Sin(angle));
            Vector2 bough = point + lean * .53f + direction * (scale * Range(random, .85f, 1.28f));
            float height = Range(random, 1.31f, 1.95f) * scale;
            Trunk(mesh, fork, AtHeight(bough, height + .20f), .12f * scale, .047f * scale, Bark, 6);
            Canopy(mesh, bough, height, Range(random, .80f, 1.19f) * scale, Range(random, .80f, 1.13f) * scale,
                leaves * Range(random, .79f, 1.09f), angle, false);
        }
        Canopy(mesh, point + lean, 1.91f * scale, 1.36f * scale, 1.12f * scale, leaves * 1.14f, index, false);
    }

    private static void Canopy(MapGeometry mesh, Vector2 point, float baseHeight, float radius, float height,
        Color color, float phase, bool pine)
    {
        const int sides = 9;
        Vector3 peak = AtHeight(point + new Vector2(-.14f, .09f) * radius, baseHeight + height);
        Vector3 bottom = AtHeight(point, baseHeight + .10f * height);
        for (int i = 0; i < sides; i++)
        {
            Vector3 a = CanopyEdge(i);
            Vector3 b = CanopyEdge((i + 1) % sides);
            Vector3 nearA = Vector3.Lerp(peak, a, pine ? .40f : .68f);
            Vector3 nearB = Vector3.Lerp(peak, b, pine ? .40f : .68f);
            float light = .99f + .22f * Mathf.Cos(phase + (i + .5f) * 6.283185f / sides + 2.10f);
            mesh.Triangle(bottom, b, a, color * (light * .63f));
            mesh.Triangle(a, b, nearA, color * (light * .90f));
            mesh.Triangle(nearA, b, nearB, color * (light * 1.06f));
            mesh.Triangle(nearA, nearB, peak, color * (light * 1.15f));
        }

        Vector3 CanopyEdge(int i)
        {
            float angle = phase + i * 6.283185f / sides;
            float width = radius * (.94f + .13f * Mathf.Sin(i * 13.71f + phase));
            Vector2 offset = new(Mathf.Cos(angle) * width, Mathf.Sin(angle) * width);
            return AtHeight(point + offset, baseHeight + height * (.24f + .12f * Mathf.Sin(i * 7.36f + phase)));
        }
    }

    private static void Trunk(MapGeometry mesh, Vector3 start, Vector3 end, float bottom, float top,
        Color color, int faces)
    {
        Vector3 forward = (end - start).normalized;
        Vector3 side = Vector3.Cross(forward, Vector3.up).normalized;
        Vector3 up = Vector3.Cross(side, forward);
        for (int i = 0; i < faces; i++)
        {
            float step = 6.283185f / faces;
            Vector3 a = side * Mathf.Cos(i * step) + up * Mathf.Sin(i * step);
            Vector3 b = side * Mathf.Cos((i + 1) * step) + up * Mathf.Sin((i + 1) * step);
            float light = .94f + .28f * Vector3.Dot((a + b) * .5f, new Vector3(-.72f, -.58f, -.25f));
            mesh.Quad(start + a * bottom, start + b * bottom, end + b * top, end + a * top, color * light);
        }
    }

    private static void Mushroom(MapGeometry mesh, MoonlitForestMotes motes, Vector2 point, float size,
        Color glow, Random random)
    {
        Vector2 bent = point + Offset(random, .12f);
        float height = size * .78f;
        Trunk(mesh, AtHeight(point, 0f), AtHeight(bent, height + .035f), size * .12f, size * .077f,
            Color.Lerp(Bark, glow, .50f), 6);
        Vector3 rim = AtHeight(bent, height);
        Vector3 top = AtHeight(bent - Vector2.one * size * .07f, height + size * .38f);
        Color cap = Color.Lerp(FernLeaf, glow, .69f);
        for (int i = 0; i < 8; i++)
        {
            Vector3 a = rim + Radial(i * .7853982f, size * .54f);
            Vector3 b = rim + Radial((i + 1) * .7853982f, size * .54f);
            mesh.Triangle(rim, b, a, cap * .55f);
            mesh.Triangle(a, b, top, cap * (.76f + .29f * Mathf.Sin(i * .7853982f)));
        }
        motes.Add(top, glow, size * 1.19f, Range(random, 0f, 6.28f), 0f, .48f);
    }

    internal static void CrystalCluster(MapGeometry mesh, MapGeometry shadows, MoonlitForestMotes motes,
        Vector2 point, Color glow, float scale, Random random)
    {
        GroundTint(shadows, point, 1.32f * scale, .98f * scale, GlowTint(glow, .27f));
        Canopy(mesh, point, 0f, .69f * scale, .35f * scale, Stone, Range(random, 0f, 6.28f), false);
        for (int j = 0; j < 4; j++)
        {
            Vector2 basePoint = point + (j == 0 ? Vector2.zero : Offset(random, .52f) * scale);
            float height = (j == 0 ? 1.06f : Range(random, .39f, .71f)) * scale;
            float radius = height * .226f;
            Vector2 lean = Offset(random, .33f) * scale;
            Vector3 root = AtHeight(basePoint, .09f * scale);
            Vector3 rim = AtHeight(basePoint + lean * .68f, height * .72f);
            Vector3 tip = AtHeight(basePoint + lean, height);
            float angle = Range(random, 0f, 6.28f);
            for (int i = 0; i < 5; i++)
            {
                Vector3 a = Radial(angle + i * 1.256637f, radius);
                Vector3 b = Radial(angle + (i + 1) * 1.256637f, radius);
                float light = .69f + .27f * Mathf.Sin(i * 1.256637f + angle);
                mesh.Quad(root + a * .66f, root + b * .66f, rim + b, rim + a, Color.Lerp(Stone, glow, light));
                mesh.Triangle(rim + a, rim + b, tip, Color.Lerp(glow, Color.white, light * .36f));
            }
            if (j == 0)
                motes.Add(tip, glow, .90f * scale, Range(random, 0f, 6.28f), 0f, .54f);
        }
    }

    private static void Fern(MapGeometry mesh, Vector2 point, float scale, Random random)
    {
        Color leaf = FernLeaf * Range(random, .64f, 1.03f);
        Vector3 root = AtHeight(point, .02f);
        float rotation = Range(random, 0f, 6.28f);
        for (int i = 0; i < 6; i++)
        {
            float angle = rotation + i * 1.047198f;
            Vector3 spread = Radial(angle, scale * Range(random, .48f, .93f));
            Vector3 side = Radial(angle + 1.570796f, scale * .13f);
            Vector3 crest = root + spread * .56f + Vector3.back * (scale * .44f);
            Vector3 tip = root + spread + Vector3.back * (scale * .22f);
            mesh.Triangle(root, crest - side, crest, leaf * .72f);
            mesh.Triangle(root, crest, crest + side, leaf);
            mesh.Triangle(crest - side, tip, crest, leaf * .82f);
            mesh.Triangle(crest, tip, crest + side, leaf * 1.20f);
        }
    }

    private static void GroundTint(MapGeometry mesh, Vector2 point, float x, float y, Color tint)
    {
        Vector3 center = AtHeight(point, .013f);
        const int sides = 16;
        Color edge = new(tint.r, tint.g, tint.b, 0f);
        for (int i = 0; i < sides; i++)
        {
            Vector3 a = EllipseEdge(i);
            Vector3 b = EllipseEdge(i + 1);
            mesh.Triangle(center, a, b, tint, edge, edge);
        }

        Vector3 EllipseEdge(int i)
        {
            float angle = i * 6.283185f / sides;
            return center + new Vector3(Mathf.Cos(angle) * x, Mathf.Sin(angle) * y, 0f);
        }
    }

    private static Color GlowTint(Color color, float opacity) => new(color.r, color.g, color.b, opacity);

    private static Vector3 AtHeight(Vector2 point, float height) => new(point.x, point.y, -height);

    private static Vector3 Radial(float angle, float length) => new(Mathf.Cos(angle) * length, Mathf.Sin(angle) * length, 0f);

    private static float Range(Random random, float min, float max) => Mathf.Lerp(min, max, (float)random.NextDouble());

    private static Vector2 Offset(Random random, float radius) => new(Range(random, -radius, radius), Range(random, -radius, radius));
}

internal sealed class MoonlitForestMotes
{
    private static readonly Vector2[] Corners = { new(-1, -1), new(1, -1), new(1, 1), new(-1, 1) };
    private readonly List<Vector3> centers = new();
    private readonly List<Color> colors = new();
    private readonly List<Vector2> corners = new();
    private readonly List<Vector4> motion = new();
    private readonly List<int> indices = new();

    internal void Add(Vector3 center, Color color, float radius, float phase, float drift, float speed)
    {
        int first = centers.Count;
        foreach (Vector2 corner in Corners)
        {
            centers.Add(center);
            colors.Add(color);
            corners.Add(corner);
            motion.Add(new Vector4(radius, phase, drift, speed));
        }
        indices.Add(first); indices.Add(first + 1); indices.Add(first + 2);
        indices.Add(first); indices.Add(first + 2); indices.Add(first + 3);
    }

    internal Mesh Build(string name = "流萤与魔法微光")
    {
        var mesh = new Mesh { name = name };
        mesh.SetVertices(centers);
        mesh.SetColors(colors);
        mesh.SetUVs(0, corners);
        mesh.SetUVs(1, motion);
        mesh.SetTriangles(indices, 0);
        Bounds bounds = mesh.bounds;
        bounds.Expand(5f); // The shader expands and moves the billboards around these centers.
        mesh.bounds = bounds;
        return mesh;
    }
}
