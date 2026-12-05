using UnityEngine;

internal static class MoonlitForestLayout
{
    internal enum Surface : byte { Forest, Trail, Arrival, Portal, Cottage, Practice, Reserve }

    internal static readonly Rect Field = new(-36f, -32f, 72f, 64f);
    internal static readonly Vector2 Spawn = new(0f, -26f);
    internal static readonly Vector2 Portal = new(-27f, 0f);
    internal static readonly Vector2 Cottage = new(30f, 0f);
    internal static readonly Vector2 Witch = new(23.35f, -.1f);
    internal static readonly Vector2 ShareWorkshop = new(27.0f, 24.5f);
    internal static readonly Vector2 ShareDoor = new(25.35f, 23.6f);
    internal static readonly Vector2 ShareSignpost = new(23.15f, 22.75f);
    internal static readonly Rect Practice = Centered(new Vector2(0f, 25f), 20f, 12f);

    internal static readonly Vector2[] Shore =
    {
        new(-12f, -11f), new(-6f, -12f), new(7f, -12f), new(12f, -9f),
        new(13f, -5f), new(14f, 2f), new(12f, 8f), new(8f, 11f),
        new(3f, 13f), new(-4f, 13f), new(-11f, 10f), new(-13f, 5f),
        new(-14f, 0f), new(-13f, -6f)
    };

    internal static readonly Vector2[] LilyBeds =
    {
        new(-10.5f, -5.8f), new(-7.4f, 7.3f), new(5.6f, 8.4f),
        new(9.8f, -1.9f), new(4.5f, -8.7f)
    };

    internal static readonly Rect[] Reserves =
    {
        Centered(new Vector2(-26f, 24f), 12f, 10f),
        Centered(new Vector2(-26f, -24f), 12f, 10f), Centered(new Vector2(26f, -24f), 12f, 10f)
    };

    private const float RingOuterEdge = 21f, RingInnerEdge = 17f, RingCornerCut = 2.5f;

    internal static readonly Vector2[] RingOuter =
    {
        new(-RingOuterEdge + RingCornerCut, RingOuterEdge), new(RingOuterEdge - RingCornerCut, RingOuterEdge),
        new(RingOuterEdge, RingOuterEdge - RingCornerCut), new(RingOuterEdge, -RingOuterEdge + RingCornerCut),
        new(RingOuterEdge - RingCornerCut, -RingOuterEdge), new(-RingOuterEdge + RingCornerCut, -RingOuterEdge),
        new(-RingOuterEdge, -RingOuterEdge + RingCornerCut), new(-RingOuterEdge, RingOuterEdge - RingCornerCut)
    };

    internal static readonly Vector2[] RingInner =
    {
        new(-RingInnerEdge, RingInnerEdge), new(RingInnerEdge, RingInnerEdge),
        new(RingInnerEdge, -RingInnerEdge), new(-RingInnerEdge, -RingInnerEdge)
    };

    internal static readonly Rect[] Paths =
    {
        Rect.MinMaxRect(-1.5f, Spawn.y - 1.5f, 1.5f, -RingInnerEdge),
        Road(0, 19, 0, 25, 3), Road(-27, 0, -19, 0, 3), Road(19, 0, 27, 0, 3),
        Road(19, 19, 19, 24, 3), Road(19, 24, 24, 24, 3)
    };

    private static readonly (Rect Area, Surface Finish)[] Clearings =
    {
        (Centered(Spawn, 12f, 8f), Surface.Arrival),
        (Centered(Portal, 14f, 12f), Surface.Portal),
        (Centered(new Vector2(27f, 0f), 12f, 12f), Surface.Cottage),
        (Centered(new Vector2(26f, 24f), 12f, 10f), Surface.Cottage),
        (Practice, Surface.Practice)
    };

    internal static Vector2 SpawnSlot(int index)
    {
        // Visit the inner four positions first, with enough separation for sixteen fox colliders.
        return Spawn + new Vector2(SlotOffset(index % 4) * 1.2f, SlotOffset(index / 4) * .95f);

        static int SlotOffset(int slot) => slot switch { 0 => -1, 1 => 1, 2 => -3, _ => 3 };
    }

    internal static bool OpenGround(Vector2 point, float margin)
    {
        if (RingDistance(point) <= margin) return true;
        foreach (Rect road in Paths)
            if (Contains(road, point, margin)) return true;
        foreach (var clearing in Clearings)
            if (Contains(clearing.Area, point, margin)) return true;
        foreach (Rect reserve in Reserves)
            if (Contains(reserve, point, margin)) return true;
        return false;
    }

    internal static float ShoreDistance(Vector2 point)
    {
        float nearest = float.PositiveInfinity;
        bool inLake = false;
        for (int i = 0; i < Shore.Length; i++)
        {
            Vector2 a = Shore[i], b = Shore[(i + 1) % Shore.Length];
            Vector2 edge = b - a, delta = point - a;
            float along = Mathf.Clamp01(Vector2.Dot(delta, edge) / edge.sqrMagnitude);
            nearest = Mathf.Min(nearest, (delta - edge * along).sqrMagnitude);
            if ((a.y > point.y) != (b.y > point.y) && point.x < a.x + edge.x * (delta.y / edge.y))
                inLake = !inLake;
        }
        return Mathf.Sqrt(nearest) * (inLake ? -1f : 1f);
    }

    internal static Texture2D CreateSurfaceMask()
    {
        const int pixelsPerUnit = 16;
        const float lakeBand = 3f;
        int width = (int)Field.width * pixelsPerUnit, height = (int)Field.height * pixelsPerUnit;
        var pixels = new Color32[width * height];
        System.Array.Fill(pixels, new Color32(0, 0, 255, 255));
        for (int y = (int)((-12f - lakeBand - Field.yMin) * pixelsPerUnit);
             y < (13f + lakeBand - Field.yMin) * pixelsPerUnit; y++)
        for (int x = (int)((-14f - lakeBand - Field.xMin) * pixelsPerUnit);
             x < (14f + lakeBand - Field.xMin) * pixelsPerUnit; x++)
        {
            Vector2 point = new(Field.xMin + (x + .5f) / pixelsPerUnit, Field.yMin + (y + .5f) / pixelsPerUnit);
            pixels[y * width + x].b = (byte)Mathf.RoundToInt(Mathf.InverseLerp(-lakeBand, lakeBand, ShoreDistance(point)) * 255f);
        }

        Paint(Centered(Vector2.zero, 2f * RingOuterEdge, 2f * RingOuterEdge), Surface.Trail, 0f, ring: true);
        foreach (Rect road in Paths) Paint(road, Surface.Trail, 0f);
        foreach (var clearing in Clearings)
            Paint(clearing.Area, clearing.Finish, clearing.Finish == Surface.Arrival ? 1.1f : .46f);
        foreach (Rect reserve in Reserves)
            Paint(reserve, Surface.Reserve, .38f);

        var mask = new Texture2D(width, height, TextureFormat.RGBA32, false, true)
        {
            name = "环湖林道路面与湖岸",
            filterMode = FilterMode.Point,
            wrapMode = TextureWrapMode.Clamp
        };
        mask.SetPixels32(pixels);
        mask.Apply(false, true);
        return mask;

        void Paint(Rect area, Surface surface, float radius, bool ring = false)
        {
            const float feather = .23f;
            int x0 = Mathf.Max(0, Mathf.FloorToInt((area.xMin - feather - Field.xMin) * pixelsPerUnit));
            int x1 = Mathf.Min(width, Mathf.CeilToInt((area.xMax + feather - Field.xMin) * pixelsPerUnit));
            int y0 = Mathf.Max(0, Mathf.FloorToInt((area.yMin - feather - Field.yMin) * pixelsPerUnit));
            int y1 = Mathf.Min(height, Mathf.CeilToInt((area.yMax + feather - Field.yMin) * pixelsPerUnit));
            Vector2 center = area.center, half = area.size * .5f;
            for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                Vector2 point = new(Field.xMin + (x + .5f) / pixelsPerUnit, Field.yMin + (y + .5f) / pixelsPerUnit);
                float distance = ring ? RingDistance(point) : BoxDistance(point - center, half, radius);
                byte strength = (byte)Mathf.RoundToInt(Mathf.InverseLerp(feather, -feather, distance) * 255f);
                ref Color32 pixel = ref pixels[y * width + x];
                if (strength == 0) continue;
                // A boundary can blend straight into an adjoining road without cutting a dark seam.
                if (pixel.g > strength) continue;
                pixel.r = (byte)((int)surface * 32);
                pixel.g = strength;
            }
        }
    }

    private static float RingDistance(Vector2 point)
    {
        float outer = BoxDistance(point, Vector2.one * RingOuterEdge, 0f);
        float bevel = (Mathf.Abs(point.x) + Mathf.Abs(point.y) - (2f * RingOuterEdge - RingCornerCut)) * .70710678f;
        float inner = BoxDistance(point, Vector2.one * RingInnerEdge, 0f);
        return Mathf.Max(Mathf.Max(outer, bevel), -inner);
    }

    private static float BoxDistance(Vector2 point, Vector2 half, float radius)
    {
        var edge = new Vector2(Mathf.Abs(point.x) - half.x + radius, Mathf.Abs(point.y) - half.y + radius);
        return Vector2.Max(edge, Vector2.zero).magnitude + Mathf.Min(Mathf.Max(edge.x, edge.y), 0f) - radius;
    }

    private static bool Contains(Rect rect, Vector2 point, float margin)
        => point.x >= rect.xMin - margin && point.x <= rect.xMax + margin
            && point.y >= rect.yMin - margin && point.y <= rect.yMax + margin;

    private static Rect Centered(Vector2 center, float width, float height)
        => new(center.x - width * .5f, center.y - height * .5f, width, height);

    private static Rect Road(float x0, float y0, float x1, float y1, float width)
    {
        float half = width * .5f;
        return Rect.MinMaxRect(Mathf.Min(x0, x1) - half, Mathf.Min(y0, y1) - half,
            Mathf.Max(x0, x1) + half, Mathf.Max(y0, y1) + half);
    }
}
