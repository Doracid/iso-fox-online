using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

internal sealed class CapitalStatueSculpt
{
    internal readonly struct Course
    {
        internal readonly Vector3 Center;
        internal readonly float Width, Depth, Fold;

        internal Course(float height, float width, float depth, float fold = 0f, float x = 0f, float front = 0f)
        {
            Center = new Vector3(x, height, front);
            Width = width;
            Depth = depth;
            Fold = fold;
        }
    }

    private readonly List<Vector3> points = new();
    private readonly List<Color> colors = new();
    private readonly List<int> indices = new();

    internal Mesh Build(string name)
    {
        var mesh = new Mesh { name = name };
        if (points.Count > ushort.MaxValue) mesh.indexFormat = IndexFormat.UInt32;
        mesh.SetVertices(points);
        mesh.SetColors(colors);
        mesh.SetTriangles(indices, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }

    internal void Drapery(Color stone, int pleats, float drift, params Course[] courses)
    {
        const int around = 72, samplesPerCourse = 7;
        int heightSamples = (courses.Length - 1) * samplesPerCourse;
        Surface(heightSamples, around, true, Sample);
        for (int side = 0; side < around; side++)
        {
            int next = (side + 1) % around;
            Triangle(courses[0].Center, Sample(0, next).Point, Sample(0, side).Point, stone);
            Triangle(courses[^1].Center, Sample(heightSamples, side).Point, Sample(heightSamples, next).Point, stone);
        }

        (Vector3 Point, Color Tint) Sample(int row, int side)
        {
            float step = row / (float)samplesPerCourse;
            int band = Mathf.Min((int)step, courses.Length - 2);
            float t = step - band;
            Course previous = courses[Mathf.Max(0, band - 1)];
            Course start = courses[band], end = courses[band + 1];
            Course next = courses[Mathf.Min(band + 2, courses.Length - 1)];
            Vector3 center = Vector3.Lerp(start.Center, end.Center, t);
            float width = Spline(previous.Width, start.Width, end.Width, next.Width, t);
            float depth = Spline(previous.Depth, start.Depth, end.Depth, next.Depth, t);
            float fold = Mathf.Lerp(start.Fold, end.Fold, t);
            float angle = side * Mathf.PI * 2f / around;
            float sway = step / (courses.Length - 1);
            float phase = angle * pleats + drift * sway + Mathf.Sin(angle * 3f + sway * 4f) * .83f;
            float ridge = Mathf.Cos(phase) * .76f + Mathf.Cos(phase * 2f - .37f) * .13f;
            float hangingHem = (.028f * Mathf.Sin(phase + .8f) + .027f * Mathf.Sin(angle * 3f))
                * Mathf.Clamp01(1f - step * 2.3f) * Mathf.Clamp01(fold * 20f);
            var p = center + new Vector3(Mathf.Sin(angle) * (width + ridge * fold), hangingHem,
                Mathf.Cos(angle) * (depth + ridge * fold * .82f));
            return (p, stone * (1f - Mathf.Max(0f, -ridge) * .07f * Mathf.Clamp01(fold * 20f)));
        }
    }

    internal void Ellipsoid(Vector3 center, Vector3 scale, Color stone, float tilt = 0f, int rings = 14, int sides = 24)
    {
        Quaternion rotation = Quaternion.AngleAxis(tilt, Vector3.forward);
        Surface(rings, sides, true, (row, side) =>
        {
            float latitude = Mathf.Lerp(-1.568f, 1.568f, row / (float)rings);
            float longitude = side * Mathf.PI * 2f / sides;
            float radial = Mathf.Cos(latitude);
            var p = new Vector3(scale.x * radial * Mathf.Sin(longitude), scale.y * Mathf.Sin(latitude),
                scale.z * radial * Mathf.Cos(longitude));
            return (center + rotation * p, stone);
        });
    }

    internal void Curve(Color stone, float radius, params Vector3[] path)
    {
        var radii = new float[path.Length];
        Array.Fill(radii, radius);
        Tube(stone, path, radii, radius < .02f ? 7 : 11);
    }

    internal void Tube(Color stone, Vector3[] path, float[] radii, int sides = 16, float flatten = 1f)
    {
        const int perSegment = 5;
        int rows = (path.Length - 1) * perSegment;
        var centers = new Vector3[rows + 1];
        var widths = new float[rows + 1];
        Vector3 primary = (path[^1] - path[0]).normalized;
        Vector3 reference = Mathf.Abs(primary.z) > .84f ? Vector3.right : Vector3.forward;
        for (int i = 0; i <= rows; i++)
        {
            float step = i / (float)perSegment;
            int band = Mathf.Min((int)step, path.Length - 2);
            float t = step - band;
            centers[i] = Spline(path[Mathf.Max(0, band - 1)], path[band], path[band + 1], path[Mathf.Min(path.Length - 1, band + 2)], t);
            widths[i] = Mathf.Lerp(radii[band], radii[band + 1], t);
        }

        Surface(rows, sides, true, (row, side) =>
        {
            Vector3 direction = (centers[Mathf.Min(rows, row + 1)] - centers[Mathf.Max(0, row - 1)]).normalized;
            Vector3 lateral = Vector3.Cross(direction, reference).normalized;
            if (lateral == Vector3.zero) lateral = Vector3.Cross(direction, Vector3.up).normalized;
            Vector3 front = Vector3.Cross(lateral, direction);
            float angle = side * Mathf.PI * 2f / sides;
            Vector3 delta = lateral * (Mathf.Sin(angle) * widths[row]) + front * (Mathf.Cos(angle) * widths[row] * flatten);
            return (centers[row] + delta, stone);
        });
    }

    internal void BeveledBox(Vector3 center, Vector3 size, Color stone, float bevel = .035f)
    {
        float w = size.x * .5f, h = size.y * .5f, d = size.z * .5f;
        float b = Mathf.Min(bevel, w * .46f, d * .46f, h * .65f);
        var outline = new Vector2[8];
        var inner = new Vector2[8];
        MakeOutline(outline, w, d, b);
        MakeOutline(inner, w - b, d - b, b * .56f);
        for (int i = 0; i < outline.Length; i++)
        {
            int next = (i + 1) % outline.Length;
            Vector3 a = At(outline[i], -h + b), b0 = At(outline[next], -h + b);
            Vector3 c = At(outline[next], h - b), d0 = At(outline[i], h - b);
            Quad(a, b0, c, d0, stone);
            Quad(d0, c, At(inner[next], h), At(inner[i], h), stone * 1.04f);
            Quad(At(inner[i], -h), At(inner[next], -h), b0, a, stone * .93f);
            Triangle(center + Vector3.up * h, At(inner[i], h), At(inner[next], h), stone * 1.06f);
            Triangle(center - Vector3.up * h, At(inner[next], -h), At(inner[i], -h), stone * .88f);
        }

        Vector3 At(Vector2 point, float y) => center + new Vector3(point.x, y, point.y);
        static void MakeOutline(Vector2[] result, float x, float z, float trim)
        {
            result[0] = new(-x + trim, z); result[1] = new(x - trim, z);
            result[2] = new(x, z - trim); result[3] = new(x, -z + trim);
            result[4] = new(x - trim, -z); result[5] = new(-x + trim, -z);
            result[6] = new(-x, -z + trim); result[7] = new(-x, z - trim);
        }
    }

    internal void Leaf(Vector3 start, Vector3 end, float width, Color bright, Color vein)
    {
        Vector3 direction = end - start;
        Vector3 side = Vector3.Cross(Vector3.forward, direction).normalized * width;
        Vector3 mid = Vector3.Lerp(start, end, .52f);
        Vector3 raised = mid + Vector3.forward * (width * .48f);
        Triangle(start, mid - side, raised, vein);
        Triangle(mid - side, end, raised, vein);
        Triangle(start, raised, mid + side, bright);
        Triangle(mid + side, raised, end, bright);
    }

    internal void Surface(int rows, int columns, bool wrap, Func<int, int, (Vector3 Point, Color Tint)> sample)
    {
        int first = points.Count;
        int stride = wrap ? columns : columns + 1;
        for (int row = 0; row <= rows; row++)
        for (int col = 0; col < stride; col++)
        {
            var vertex = sample(row, col);
            points.Add(vertex.Point);
            colors.Add(vertex.Tint);
        }
        for (int row = 0; row < rows; row++)
        for (int col = 0; col < columns; col++)
        {
            int offset = first + row * stride;
            int a = offset + col, b = offset + (col + 1) % stride;
            indices.Add(a); indices.Add(b); indices.Add(b + stride);
            indices.Add(a); indices.Add(b + stride); indices.Add(a + stride);
        }
    }

    internal void Triangle(Vector3 a, Vector3 b, Vector3 c, Color stone)
    {
        int start = points.Count;
        points.Add(a); points.Add(b); points.Add(c);
        colors.Add(stone); colors.Add(stone); colors.Add(stone);
        indices.Add(start); indices.Add(start + 1); indices.Add(start + 2);
    }

    internal void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color stone)
    {
        int start = points.Count;
        points.Add(a); points.Add(b); points.Add(c); points.Add(d);
        for (int i = 0; i < 4; i++) colors.Add(stone);
        indices.Add(start); indices.Add(start + 1); indices.Add(start + 2);
        indices.Add(start); indices.Add(start + 2); indices.Add(start + 3);
    }

    private static float Spline(float a, float b, float c, float d, float t)
        => .5f * (2f * b + t * (-a + c + t * (2f * a - 5f * b + 4f * c - d + t * (-a + 3f * b - 3f * c + d))));

    private static Vector3 Spline(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float t)
        => .5f * (2f * b + t * (-a + c + t * (2f * a - 5f * b + 4f * c - d + t * (-a + 3f * b - 3f * c + d))));
}
