using System;
using System.Collections.Generic;
using UnityEngine;
using Random = System.Random;

internal sealed partial class TdBattleView
{
    private static readonly Color Stone = new Color32(87, 108, 125, 255);
    private static readonly Color Mint = new Color32(115, 235, 194, 255);
    private static readonly Color Lilac = new Color32(164, 153, 242, 255);
    private static readonly Color Amber = new Color32(255, 222, 138, 255);
    private readonly Material runeMaterial;
    private Material moteMaterial;
    private readonly Mesh runeMesh;
    private readonly Color32[] runeColors;

    private static Vector2 Radial(float angle) => new(Mathf.Cos(angle), Mathf.Sin(angle));

    private static void RegularPolygon(Span<Vector2> points, Vector2 center, float radius)
    {
        for (int i = 0; i < points.Length; i++)
            points[i] = center + Radial(i * (2 * Mathf.PI / points.Length)) * radius;
    }

    private void Prism(MapGeometry g, ReadOnlySpan<Vector2> points, float bottom, float top, Color stone, bool cap = true)
    {
        Vector2 forward = camera.transform.forward;
        for (int i = 0; i < points.Length; i++)
        {
            Vector3 a = points[i], b = points[(i + 1) % points.Length];
            Vector2 outward = -Vector2.Perpendicular(b - a).normalized;
            if (Vector2.Dot(outward, forward) >= 0) continue;
            float light = .65f + .17f * Vector2.Dot(outward, new Vector2(-.6f, -.8f));
            g.Quad(a + Vector3.back * bottom, b + Vector3.back * bottom, b + Vector3.back * top,
                a + Vector3.back * top, Color.Lerp(Color.black, stone, light));
        }
        if (cap) Face(g, points, top, stone);
    }

    private static void Ring(MapGeometry g, Vector2 at, float radius, float width, float height, Color color, int sides)
    {
        Vector3 center = (Vector3)at + Vector3.back * height;
        for (int i = 0; i < sides; i++)
        {
            Vector3 a = Radial(i * (2 * Mathf.PI / sides)), b = Radial((i + 1) * (2 * Mathf.PI / sides));
            g.Quad(center + a * radius, center + b * radius, center + b * (radius - width),
                center + a * (radius - width), color);
        }
    }

    private static void AltarRunes(MapGeometry runes, Vector2 at, Color tint)
    {
        tint.a = .58f;
        Ring(runes, at, 1.68f, .075f, .027f, tint, 36);
        Ring(runes, at, 1.34f, .036f, .027f, tint, 36);
        for (int i = 0; i < 6; i++)
        {
            var axis = Radial(i * Mathf.PI / 3);
            var side = Vector2.Perpendicular(axis) * .11f;
            Vector3 tip = (Vector3)(at + axis * 1.88f) + Vector3.back * .027f;
            var foot = (Vector3)(at + axis * 1.55f) + Vector3.back * .027f;
            runes.Triangle(foot - (Vector3)side, tip, foot + (Vector3)side, tint);
        }
    }

    private void BuildBoard()
    {
        BuildSurrounds();
        var floor = new MapGeometry();
        var walls = new MapGeometry();
        var turf = new MapGeometry();
        var obstacles = new List<int>();
        var border = new List<(Vector2 a, Vector2 b)>();
        Span<Vector2> polygon = stackalloc Vector2[4];
        for (int cell = 0; cell < Map.CellCount; cell++)
        {
            int n = Map.GetCellPolygon(cell, polygon);
            var p = polygon.Slice(0, n);
            var center = Map.CellToWorld(cell);
            Face(floor, p, 0, TileColor(cell, n, center));
            bool deploy = Map.IsDeployable(match.LocalPlayer.TdSlot, cell);
            if (deploy) Face(turf, p, .018f, new Color32(115, 235, 194, 32));
            for (int i = 0; i < n; i++)
            {
                var a = p[i];
                var b = p[(i + 1) % n];
                // Only draw one seam per shared edge (polygons are counterclockwise).
                if (a.y < b.y || a.y == b.y && a.x < b.x)
                    Edge(floor, a, b, .020f, .006f, new Color32(143, 169, 171, 74));
                if (!deploy) continue;
                var across = (a + b) * .5f - Vector2.Perpendicular(b - a).normalized * .04f;
                if (!Map.TryWorldToCell(across, out int neighbor) || !Map.IsDeployable(match.LocalPlayer.TdSlot, neighbor))
                    border.Add((a, b));
            }
            if (Map.IsObstacle(cell)) obstacles.Add(cell);
        }
        foreach (var edge in border)
            Edge(turf, edge.a, edge.b, .08f, .028f, new Color32(126, 240, 200, 206));

        BuildInlay(floor);
        foreach (var a in Map.Boundary)
        {
            // Corners have the same capped finish on the square and triangular dais.
            RegularPolygon(polygon, a, .18f);
            Face(floor, polygon, .054f, new Color32(173, 198, 191, 255));
        }
        for (int i = 0; i < Map.Boundary.Count; i++)
            Edge(floor, Map.Boundary[i], Map.Boundary[(i + 1) % Map.Boundary.Count], .26f, .05f,
                new Color32(144, 172, 173, 255));

        Vector2 forward = camera.transform.forward;
        obstacles.Sort((a, b) => Vector2.Dot(Map.CellToWorld(b) - Map.CellToWorld(a), forward).CompareTo(0f));
        Span<Vector2> shadow = stackalloc Vector2[4];
        foreach (int cell in obstacles)
        {
            int n = Map.GetCellPolygon(cell, polygon);
            for (int i = 0; i < n; i++) shadow[i] = polygon[i] + (Vector2)GroundShadow.CastDirection * .90f;
            Face(floor, shadow.Slice(0, n), .016f, new Color32(25, 36, 49, 132));
            BuildStele(walls, polygon.Slice(0, n), Map.CellToWorld(cell), cell);
        }
        MeshPart(root, "棋盘与边界", floor, -45);
        MeshPart(root, "部署领地", turf, -41, territory);
        MeshPart(root, "雕刻石碑", walls, -2);
    }

    private Color TileColor(int cell, int sides, Vector2 center)
    {
        int row = (int)Math.Sqrt(cell);
        bool light = sides == 3 ? ((cell - row * row) & 1) == 0 :
            (cell % SquareBoardMap.GridSize + cell / SquareBoardMap.GridSize) % 2 == 0;
        float d = Vector2.Distance(center, TdBoardMap.TdArenaCenter);
        for (int slot = 0; slot < Map.PlayerCount; slot++)
            d = Mathf.Min(d, Vector2.Distance(center, Map.BaseWorldPosition(slot)));
        uint hash = unchecked((uint)(cell + 1) * 2654435761u);
        hash ^= hash >> 16;
        float noise = (hash % 1001 / 1000f - .5f) * .05f;
        float shade = 1 + .12f * (1 - Mathf.SmoothStep(0, 1, d / 11f)) + noise;
        Color stone = light ? new Color32(78, 99, 104, 255) : new Color32(70, 90, 97, 255);
        return new Color(stone.r * shade, stone.g * shade, stone.b * shade, 1);
    }

    private void BuildInlay(MapGeometry floor)
    {
        Vector2 center = TdBoardMap.TdArenaCenter;
        Color seam = new Color32(171, 195, 184, 90);
        for (int i = 0; i < Map.PlayerCount; i++)
        {
            Vector2 tower = Map.BaseWorldPosition(i), inward = (center - tower).normalized;
            var side = Vector2.Perpendicular(inward) * .57f;
            var a = tower + inward * 1.55f;
            var b = center - inward * 2.55f;
            Edge(floor, a, b, 1.14f, .009f, new Color32(183, 191, 176, 24));
            Edge(floor, a + side, b + side, .045f, .011f, seam);
            Edge(floor, a - side, b - side, .045f, .011f, seam);
            for (float d = 1.25f; d < Vector2.Distance(a, b); d += 1.7f)
                Edge(floor, a + inward * d - side, a + inward * d + side, .036f, .011f, seam);
        }
        var moon = new Color32(185, 222, 203, 104);
        Ring(floor, center, 2.55f, .09f, .012f, moon, 48);
        Ring(floor, center, 1.68f, .06f, .012f, moon, 48);
        for (int i = 0; i < 24; i++)
        {
            var r = Radial(i * Mathf.PI / 12);
            Edge(floor, center + r * (i % 3 == 0 ? 1.88f : 2.18f), center + r * 2.40f,
                i % 3 == 0 ? .09f : .05f, .012f, moon);
        }
        for (int i = 0; i < 4; i++)
        {
            var r = Radial(i * Mathf.PI / 2);
            var side = Vector2.Perpendicular(r) * .2f;
            var at = (Vector3)center + Vector3.back * .012f;
            floor.Triangle(at + (Vector3)side, at + (Vector3)(r * 1.06f), at - (Vector3)side, moon);
        }
    }

    private void BuildStele(MapGeometry walls, ReadOnlySpan<Vector2> footprint, Vector2 center, int cell)
    {
        Span<Vector2> inset = stackalloc Vector2[footprint.Length];
        Prism(walls, footprint, 0, .24f, Stone);
        for (int i = 0; i < inset.Length; i++) inset[i] = Vector2.Lerp(center, footprint[i], .86f);
        Prism(walls, inset, .24f, .80f, new Color32(119, 138, 144, 255));
        for (int i = 0; i < inset.Length; i++) inset[i] = Vector2.Lerp(center, footprint[i], .76f);
        // Slope the lid from the shoulder to its narrower engraved top.
        for (int i = 0; i < inset.Length; i++)
        {
            int j = (i + 1) % inset.Length;
            Vector3 a = Vector2.Lerp(center, footprint[i], .86f), b = Vector2.Lerp(center, footprint[j], .86f);
            var lower = a + Vector3.back * .80f;
            var upper = (Vector3)inset[i] + Vector3.back * .90f;
            Vector3 normal = Vector3.Cross(upper - lower, b - a).normalized;
            if (Vector3.Dot(normal, camera.transform.forward) >= 0) continue;
            var bevel = Color.Lerp(Stone, new Color32(164, 180, 175, 255), .46f - .30f * normal.z);
            walls.Quad(lower, b + Vector3.back * .80f, (Vector3)inset[j] + Vector3.back * .90f, upper, bevel);
        }
        Face(walls, inset, .90f, new Color32(154, 171, 167, 255));
        for (int i = 0; i < inset.Length; i++)
            Edge(walls, Vector2.Lerp(center, inset[i], .73f), Vector2.Lerp(center, inset[(i + 1) % inset.Length], .73f),
                .033f, .906f, new Color32(89, 114, 122, 210));
        int corner = (int)((uint)cell * 13 % (uint)inset.Length);
        var point = Vector2.Lerp(center, inset[corner], .40f);
        if (cell % 3 == 0)
        {
            Span<Vector2> crystal = stackalloc Vector2[4];
            RegularPolygon(crystal, point, .12f);
            Vector3 tip = (Vector3)point + Vector3.back * 1.12f;
            for (int i = 0; i < 4; i++)
            {
                Vector3 a = (Vector3)crystal[i] + Vector3.back * .90f, b = (Vector3)crystal[(i + 1) % 4] + Vector3.back * .90f;
                if (Vector3.Dot(Vector3.Cross(tip - a, b - a), camera.transform.forward) < 0)
                    walls.Triangle(a, tip, b, Color.Lerp(Stone, Mint, .36f + i * .08f));
            }
        }
        else
        {
            Span<Vector2> moss = stackalloc Vector2[5];
            RegularPolygon(moss, point, .14f);
            Face(walls, moss, .91f, new Color32(102, 137, 119, 255));
        }
    }

    private void BuildSurrounds()
    {
        var scenery = new MapGeometry();
        var motes = new MoonlitForestMotes();
        var random = new Random(40801);
        var boundary = Map.Boundary;
        var center = TdBoardMap.TdArenaCenter;
        float Range(float lo, float hi) => Mathf.Lerp(lo, hi, (float)random.NextDouble());

        // Expand concentric, similar polygons. Shared endpoints keep the two skirts watertight.
        float apothem = Vector2.Dot(center - boundary[0], Vector2.Perpendicular(boundary[1] - boundary[0]).normalized);
        Vector3 Rim(Vector2 p, float outset, float depth) => (Vector3)(center + (p - center) * (1 + outset / apothem)) + Vector3.forward * depth;
        for (int i = 0; i < boundary.Count; i++)
        {
            var a = boundary[i];
            var b = boundary[(i + 1) % boundary.Count];
            var outward = -Vector2.Perpendicular(b - a).normalized;
            // Feather the contact shadow beyond the lower lip with a vertex-alpha gradient.
            Color dark = new Color32(8, 14, 24, 150), clear = new Color32(8, 14, 24, 0);
            Vector3 p = Rim(a, .52f, 1.35f), q = Rim(b, .52f, 1.35f);
            Vector3 r = Rim(b, 1.48f, 1.52f), s = Rim(a, 1.48f, 1.52f);
            scenery.Triangle(p, q, r, dark, dark, clear);
            scenery.Triangle(p, r, s, dark, clear, clear);
            if (Vector2.Dot(outward, (Vector2)camera.transform.forward) >= 0) continue;
            int blocks = Mathf.RoundToInt(Vector2.Distance(a, b) / 1.9f);
            for (int j = 0; j < blocks; j++)
            {
                var left = Vector2.Lerp(a, b, j / (float)blocks);
                var right = Vector2.Lerp(a, b, (j + 1f) / blocks);
                var mid = Vector2.Lerp(left, right, .40f);
                Color cliff = Color.Lerp(new Color32(47, 55, 73, 255), Stone, Range(.12f, .40f));
                scenery.Quad(Rim(left, .34f, .42f), Rim(right, .34f, .42f), Rim(right, .52f, 1.35f), Rim(left, .52f, 1.35f), cliff);
                scenery.Triangle(Rim(left, .34f, .42f), Rim(mid, .52f, 1.35f), Rim(left, .52f, 1.35f), Color.Lerp(cliff, Color.black, .16f));
                scenery.Quad(Rim(left, .10f, 0), Rim(right, .10f, 0), Rim(right, .34f, .42f), Rim(left, .34f, .42f),
                    Color.Lerp(Stone, new Color32(157, 179, 176, 255), Range(.21f, .44f)));
            }
        }

        Span<Vector2> stump = stackalloc Vector2[7];
        for (int i = 0; i < boundary.Count; i++)
        {
            var a = boundary[i];
            var b = boundary[(i + 1) % boundary.Count];
            var outward = -Vector2.Perpendicular(b - a).normalized;
            Vector2 Outside(float fraction, float distance) => Vector2.Lerp(a, b, fraction) + outward * distance;
            int lamps = boundary.Count == 3 ? 2 : 1;
            for (int j = 0; j < lamps; j++)
            {
                var place = Outside((.5f + j) / lamps, 2.85f);
                RegularPolygon(stump, place, .82f);
                Prism(scenery, stump, -.4f, 0, new Color32(54, 70, 83, 255));
                MoonlitForestScenery.Lantern(scenery, scenery, motes, place,
                    Color.Lerp(Stone, (i + j) % 2 == 0 ? Amber : Mint, .78f));
            }
            for (int j = 0; j < 4; j++)
            {
                var place = Outside((j + Range(.25f, .75f)) / 4, Range(3.3f, 6.3f));
                RegularPolygon(stump, place, Range(.42f, .83f));
                Prism(scenery, stump, -.22f, .08f, new Color32(61, 82, 82, 255));
                if ((i + j) % 2 == 1)
                {
                    for (int k = 0; k < stump.Length; k++)
                        stump[k] = Vector2.Lerp(place, stump[k], Range(.40f, .74f));
                    Prism(scenery, stump, .08f, .20f, new Color32(74, 99, 88, 255));
                }
                else
                    MoonlitForestScenery.CrystalCluster(scenery, scenery, motes, place,
                        Color.Lerp(Stone, j % 2 == 0 ? Lilac : Mint, .54f), Range(.65f, .94f), random);
                motes.Add((Vector3)place + Vector3.back * Range(.38f, 1.2f), new Color(.66f, .91f, .80f, .40f),
                    .15f, Range(0, 6.28f), .15f, Range(.32f, .53f));
            }
        }
        MeshPart(root, "月光石台与外围林地", scenery, -48);
        var shader = Resources.Load<Shader>("Maps/MoonlitForestParticles");
        if (shader != null && shader.isSupported)
        {
            moteMaterial = new Material(shader);
            MeshPart(root, "外围流萤", motes.Build(), -47, moteMaterial);
        }
    }
}
