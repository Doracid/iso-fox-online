using UnityEngine;

internal static class ArenaScenery
{
    private static readonly Color Stone = new Color32(102, 119, 135, 255);
    private static readonly Color StoneDark = new Color32(67, 83, 104, 255);
    private static readonly Color StoneSide = new Color32(88, 102, 123, 255);
    private static readonly Color Cap = new Color32(143, 158, 174, 255);
    private static readonly Color Moss = new Color32(70, 111, 107, 255);

    internal static void Build(MapGeometry masonry, MapGeometry shadows = null)
    {
        foreach (Rect bounds in ArenaMap.Buildings)
            Cover(masonry, bounds, shadows);

        Rect field = ArenaMap.Field;
        for (int x = 0; x < ArenaMap.Width; x += 2)
        {
            float left = field.xMin + x + .06f;
            LowWall(masonry, new Rect(left, field.yMin - .63f, 1.87f, .56f), x, shadows);
            LowWall(masonry, new Rect(left, field.yMax + .08f, 1.87f, .56f), x + 4, shadows);
        }
        for (int y = 0; y < ArenaMap.Height; y += 2)
        {
            float bottom = field.yMin + y + .06f;
            LowWall(masonry, new Rect(field.xMin - .63f, bottom, .56f, 1.87f), y + 2, shadows);
            LowWall(masonry, new Rect(field.xMax + .08f, bottom, .56f, 1.87f), y, shadows);
        }
        Corner(masonry, new Vector2(field.xMin - .78f, field.yMin - .78f), false, shadows);
        Corner(masonry, new Vector2(field.xMax + .78f, field.yMin - .78f), true, shadows);
        Corner(masonry, new Vector2(field.xMin - .78f, field.yMax + .78f), true, shadows);
        Corner(masonry, new Vector2(field.xMax + .78f, field.yMax + .78f), false, shadows);
    }

    private static void Cover(MapGeometry mesh, Rect bounds, MapGeometry shadows)
    {
        shadows?.PrismShadow(bounds, 1.861f);
        Rect core = Inset(bounds, .105f);
        mesh.Prism(bounds, 0f, .25f, Stone, StoneDark, StoneSide);
        mesh.Prism(core, .25f, .91f, Stone, StoneDark, StoneSide);
        mesh.Prism(Inset(bounds, .069f), .91f, .98f, Stone, Color.Lerp(StoneDark, StoneSide, .5f), StoneSide);
        mesh.Prism(core, .98f, 1.60f, Stone, StoneDark, StoneSide);
        mesh.Prism(bounds, 1.60f, 1.85f, Cap, Stone, Color.Lerp(StoneSide, Cap, .55f));

        Rect inset = Inset(bounds, .24f);
        mesh.Tile(inset, -1.853f, Color.Lerp(Stone, Cap, .55f));
        const float joints = .042f;
        Color seam = Stone;
        mesh.Tile(new Rect(inset.xMin, inset.center.y, inset.width, joints), -1.856f, seam);
        mesh.Tile(new Rect(inset.center.x, inset.yMin, joints, inset.height), -1.856f, seam);
        mesh.Tile(new Rect(inset.xMin, inset.yMax - .29f, .42f, .29f), -1.859f, Moss);
        mesh.Tile(new Rect(inset.xMin + .42f, inset.yMax - .15f, .38f, .15f), -1.859f, Moss);
        mesh.Tile(new Rect(inset.xMax - .37f, inset.yMin, .37f, .19f), -1.859f, Moss);
        if (bounds.width > 3.5f)
        {
            Vector2 center = bounds.center;
            const float z = -1.861f;
            mesh.Quad(new(center.x, center.y - .75f, z), new(center.x + .75f, center.y, z),
                new(center.x, center.y + .75f, z), new(center.x - .75f, center.y, z), Cap);
            mesh.Quad(new(center.x, center.y - .51f, z - .002f), new(center.x + .51f, center.y, z - .002f),
                new(center.x, center.y + .51f, z - .002f), new(center.x - .51f, center.y, z - .002f), StoneSide);
        }
    }

    private static void LowWall(MapGeometry mesh, Rect rect, int index, MapGeometry shadows)
    {
        float height = index % 6 == 0 ? .29f : .50f;
        shadows?.PrismShadow(rect, height, .25f);
        mesh.Prism(rect, 0f, height, index % 4 == 0 ? Stone : Cap, StoneDark, StoneSide);
        if (index % 8 == 0)
        {
            Rect patch = new(rect.center - new Vector2(rect.width, rect.height) * .3f,
                new Vector2(rect.width, rect.height) * .46f);
            mesh.Tile(patch, -height - .003f, Moss);
        }
    }

    private static void Corner(MapGeometry mesh, Vector2 point, bool broken, MapGeometry shadows)
    {
        var plinth = new Rect(point - Vector2.one * .51f, Vector2.one * 1.02f);
        mesh.Prism(plinth, 0f, .32f, Stone, StoneDark, StoneSide);
        float height = broken ? .91f : 1.51f;
        shadows?.PrismShadow(plinth, height + .16f);
        mesh.Prism(Inset(plinth, .15f), .32f, height, Stone, StoneDark, StoneSide);
        mesh.Prism(Inset(plinth, .065f), height, height + .16f, Cap, StoneDark, StoneSide);
        mesh.Tile(Inset(plinth, .24f), -height - .164f, Moss);
    }

    private static Rect Inset(Rect area, float margin)
        => new(area.min + Vector2.one * margin, area.size - Vector2.one * (2f * margin));
}
