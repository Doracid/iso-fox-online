using UnityEngine;

internal static class FieldScenery
{
    private static readonly Color Leaf = new Color32(87, 139, 70, 255);
    private static readonly Color LimeLeaf = new Color32(115, 151, 66, 255);
    private static readonly Color Pine = new Color32(66, 112, 79, 255);
    private static readonly Color Rock = new Color32(138, 145, 112, 255);
    private static readonly Color Wood = new Color32(111, 85, 58, 255);

    private static readonly Vector2[] Trees =
    {
        new(-11.2f, 1.3f), new(-10.4f, 3.7f), new(-12.7f, 4.4f), new(-11.7f, 6.9f),
        new(-10.25f, 8.35f), new(-8.45f, 9.95f), new(-6.35f, 10.7f), new(-3.95f, 9.35f),
        new(-2.1f, 11.25f), new(.25f, 9.4f), new(1.8f, 11.8f), new(4.15f, 9.65f),
        new(5.75f, 12.2f), new(8.15f, 11.2f), new(9.3f, 8.6f), new(8.86f, 5.5f),
        new(9.25f, 1.8f), new(13.1f, 1.15f), new(14f, 3.9f), new(14.75f, 6.3f),
        new(9.1f, -3.85f), new(9.55f, -6.2f), new(13.3f, -8.65f), new(14.2f, -11.5f),
        new(6.45f, -9.25f), new(4.35f, -10.7f), new(2.5f, -9.65f),
        new(-9.5f, -1.5f), new(-10.6f, -4.15f), new(-11.1f, -6.65f)
    };

    private static readonly Vector2[] Boulders =
    {
        new(-8.68f, -4.7f), new(-8.73f, -1.4f), new(-8.75f, 1.4f), new(-8.4f, 6.7f),
        new(-6.7f, 8.55f), new(-.7f, 8.55f), new(3.6f, 8.55f), new(9.15f, 7.1f),
        new(9.1f, 3.4f), new(9.45f, -1.1f), new(9.55f, -4.65f), new(8.5f, -7.2f),
        new(6.65f, -8.5f), new(4.4f, -8.6f), new(-2.35f, -8.6f), new(-6.0f, -8.73f)
    };

    internal static void Build(MapGeometry grove, MapGeometry shadows)
    {
        for (int index = 0; index < Trees.Length; index++)
        {
            Vector2 point = Trees[index] * 1.61f;
            float scale = 0.81f + .4f * Variant(index);
            Shadow(shadows, point + new Vector2(.28f, .18f), 1.18f * scale, .77f * scale, .21f);
            grove.Prism(new Rect(point - Vector2.one * (.16f * scale), Vector2.one * (.32f * scale)),
                0f, 1.55f * scale, Wood, Shade(Wood, .81f), Shade(Wood, 1.06f));
            if (index % 4 == 1 || index % 4 == 2)
            {
                for (int tier = 0; tier < 3; tier++)
                {
                    float radius = (1.02f - tier * .23f) * scale;
                    Crown(grove, point, radius, (.79f + tier * .54f) * scale,
                        (.96f - tier * .055f) * scale, Shade(Pine, 1f + tier * .09f), index * 3 + tier, .07f);
                }
            }
            else
            {
                Color leaves = index % 3 == 0 ? LimeLeaf : Leaf;
                Crown(grove, point + new Vector2(.33f, -.22f) * scale, 1.03f * scale,
                    1.07f * scale, 1.26f * scale, Shade(leaves, .94f), index, .46f);
                Crown(grove, point + new Vector2(-.49f, .15f) * scale, .81f * scale,
                    1.18f * scale, 1.24f * scale, leaves, 90 + index, .48f);
                Crown(grove, point + new Vector2(.12f, .28f) * scale, .93f * scale,
                    1.46f * scale, 1.22f * scale, Shade(leaves, 1.08f), 200 + index, .42f);
            }

            Vector2 undergrowth = point + new Vector2(Variant(index + 80) - .5f, -.95f);
            if (Mathf.Abs(undergrowth.x) > 13.4f || Mathf.Abs(undergrowth.y) > 13.4f)
                Crown(grove, undergrowth, .39f, .02f, .43f, Shade(Leaf, .83f + .18f * Variant(index + 171)), index + 75, .64f);
        }

        for (int index = 0; index < Boulders.Length; index++)
        {
            Vector2 point = Boulders[index] * 1.53f;
            float size = .31f + Variant(70 + index) * .37f;
            Shadow(shadows, point + new Vector2(.11f, .08f), size, size * .76f, .18f);
            Crown(grove, point, size, 0f, size * .71f, Shade(Rock, .90f + .18f * Variant(index)), 50 + index, .67f);
            Crown(grove, point + new Vector2(.37f, -.27f), size * .51f, 0f, size * .38f,
                Shade(Rock, .89f), 80 + index, .67f);
        }
    }

    internal static void BuildArenaSurrounds(MapGeometry scenery, Rect field)
    {
        for (int index = 0; index < 12; index++)
        {
            float along = Variant(index + 21);
            float offset = 2.25f + 4.9f * Variant(index + 90);
            float x = Mathf.Lerp(field.xMin - 1.5f, field.xMax + 1.5f, along);
            float y = Mathf.Lerp(field.yMin - 1.5f, field.yMax + 1.5f, along);
            Vector2 point = (index % 4) switch
            {
                0 => new(x, field.yMax + offset),
                1 => new(field.xMax + offset, y),
                2 => new(x, field.yMin - offset),
                _ => new(field.xMin - offset, y)
            };
            float radius = .33f + Variant(index) * .59f;
            Crown(scenery, point, radius, 0f, radius * .58f, Shade(Rock, .83f), index + 210, .64f);
            Crown(scenery, point + new Vector2(.54f, -.45f), radius * .65f, 0f, .31f,
                Shade(Pine, .94f), index + 241, .53f);
        }
    }

    private static void Crown(MapGeometry mesh, Vector2 center, float radius, float bottom, float height, Color color,
        int seed, float capRadius)
    {
        const int sides = 8;
        const float angleStep = 2f * Mathf.PI / sides;
        Vector3 peak = new(center.x - radius * .17f, center.y + radius * .10f, -(bottom + height));
        Vector3 baseCenter = new(center.x, center.y, -bottom);
        float rotation = Variant(seed + 19) * angleStep;
        for (int face = 0; face < sides; face++)
        {
            float angle = rotation + face * angleStep;
            Vector2 a = new(Mathf.Cos(angle), Mathf.Sin(angle));
            Vector2 b = new(Mathf.Cos(angle + angleStep), Mathf.Sin(angle + angleStep));
            float r1 = radius * (.88f + .25f * Variant(seed * 9 + face));
            float r2 = radius * (.88f + .25f * Variant(seed * 9 + (face + 1) % sides));
            Vector3 left = new(center.x + a.x * r1, center.y + a.y * r1, -(bottom + height * .28f));
            Vector3 right = new(center.x + b.x * r2, center.y + b.y * r2, left.z);
            Vector3 near = Vector3.Lerp(peak, left, capRadius);
            Vector3 far = Vector3.Lerp(peak, right, capRadius);
            float light = Vector2.Dot((a + b) * .5f, new Vector2(-.82f, .56f));
            float tone = .95f + light * .19f + .06f * Variant(seed * 3 + face);
            mesh.Triangle(baseCenter, right, left, Shade(color, tone * .72f));
            mesh.Quad(left, right, far, near, Shade(color, tone));
            mesh.Triangle(near, far, peak, Shade(color, tone * 1.14f));
        }
    }

    private static void Shadow(MapGeometry mesh, Vector2 point, float x, float y, float alpha)
    {
        Color tint = new Color(.19f, .27f, .16f, alpha);
        const int sides = 12;
        Vector3 center = new(point.x, point.y, -.014f);
        for (int index = 0; index < sides; index++)
        {
            float a = index * 2f * Mathf.PI / sides, b = (index + 1) * 2f * Mathf.PI / sides;
            mesh.Triangle(center, center + new Vector3(Mathf.Cos(a) * x, Mathf.Sin(a) * y, 0f),
                center + new Vector3(Mathf.Cos(b) * x, Mathf.Sin(b) * y, 0f), tint);
        }
    }

    private static Color Shade(Color color, float value)
        => new(Mathf.Min(1f, color.r * value), Mathf.Min(1f, color.g * value), Mathf.Min(1f, color.b * value), color.a);

    private static float Variant(int seed) => ((seed * 3571 + 7919) % 997) / 997f;
}
