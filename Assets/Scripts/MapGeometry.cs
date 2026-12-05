using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

internal sealed class MapGeometry
{
    private readonly List<Vector3> vertices = new();
    private readonly List<Color> colors = new();
    private readonly List<int> indices = new();

    internal int VertexCount => vertices.Count;

    internal void RotateAbout(int firstVertex, Vector2 center, float degrees)
    {
        Quaternion rotation = Quaternion.AngleAxis(degrees, Vector3.forward);
        Vector3 pivot = center;
        for (int i = firstVertex; i < vertices.Count; i++)
            vertices[i] = pivot + rotation * (vertices[i] - pivot);
    }

    internal void Triangle(Vector3 a, Vector3 b, Vector3 c, Color color)
        => Triangle(a, b, c, color, color, color);

    internal void Triangle(Vector3 a, Vector3 b, Vector3 c, Color colorA, Color colorB, Color colorC)
    {
        int start = vertices.Count;
        vertices.Add(a); vertices.Add(b); vertices.Add(c);
        colors.Add(colorA); colors.Add(colorB); colors.Add(colorC);
        indices.Add(start); indices.Add(start + 1); indices.Add(start + 2);
    }

    internal void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color color)
    {
        int start = vertices.Count;
        vertices.Add(a); vertices.Add(b); vertices.Add(c); vertices.Add(d);
        for (int index = 0; index < 4; index++)
            colors.Add(color);
        indices.Add(start); indices.Add(start + 1); indices.Add(start + 2);
        indices.Add(start); indices.Add(start + 2); indices.Add(start + 3);
    }

    internal void Tile(Rect area, float z, Color color)
        => Quad(new(area.xMin, area.yMin, z), new(area.xMax, area.yMin, z),
            new(area.xMax, area.yMax, z), new(area.xMin, area.yMax, z), color);

    internal void Prism(Rect area, float bottom, float top, Color crown, Color west, Color south)
    {
        float x = area.xMin, y = area.yMin, right = area.xMax, far = area.yMax;
        Quad(new(x, y, -bottom), new(x, far, -bottom), new(x, far, -top), new(x, y, -top), west);
        Quad(new(right, y, -bottom), new(x, y, -bottom), new(x, y, -top), new(right, y, -top), south);
        Quad(new(right, far, -bottom), new(right, y, -bottom), new(right, y, -top), new(right, far, -top), west);
        Quad(new(x, far, -bottom), new(right, far, -bottom), new(right, far, -top), new(x, far, -top), south);
        Tile(area, -top, crown);
    }

    // Project a box onto the floor and fill its convex outline once. Projecting each face
    // separately would stack transparent triangles and produce dark seams.
    internal void PrismShadow(Rect area, float height, float opacity = .30f)
    {
        Vector2 offset = (Vector2)GroundShadow.CastDirection * Mathf.Max(0f, height);
        var points = new List<Vector2>(8)
        {
            area.min, new(area.xMax, area.yMin), area.max, new(area.xMin, area.yMax),
            area.min + offset, new Vector2(area.xMax, area.yMin) + offset,
            area.max + offset, new Vector2(area.xMin, area.yMax) + offset
        };
        points.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y));
        var hull = new List<Vector2>(16);
        foreach (Vector2 point in points)
        {
            while (hull.Count >= 2 && Turn(hull[^2], hull[^1], point) <= 0f)
                hull.RemoveAt(hull.Count - 1);
            hull.Add(point);
        }
        int lower = hull.Count + 1;
        for (int i = points.Count - 2; i >= 0; i--)
        {
            Vector2 point = points[i];
            while (hull.Count >= lower && Turn(hull[^2], hull[^1], point) <= 0f)
                hull.RemoveAt(hull.Count - 1);
            hull.Add(point);
        }
        hull.RemoveAt(hull.Count - 1);
        Vector2 center = Vector2.zero;
        foreach (Vector2 point in hull) center += point;
        center /= hull.Count;
        float near = float.PositiveInfinity, far = float.NegativeInfinity;
        foreach (Vector2 point in hull)
        {
            float along = Vector2.Dot(point, GroundShadow.CastDirection);
            near = Mathf.Min(near, along); far = Mathf.Max(far, along);
        }
        for (int i = 0; i < hull.Count; i++)
        {
            Vector2 a = hull[i], b = hull[(i + 1) % hull.Count];
            Triangle(new(center.x, center.y, -.018f), new(a.x, a.y, -.018f), new(b.x, b.y, -.018f),
                Tint(center), Tint(a), Tint(b));
        }
        Color Tint(Vector2 point) => new Color(8f / 255f, 12f / 255f, 24f / 255f,
            opacity * Mathf.Lerp(1f, .65f, Mathf.InverseLerp(near, far, Vector2.Dot(point, GroundShadow.CastDirection))));
        static float Turn(Vector2 a, Vector2 b, Vector2 c)
            => (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
    }

    internal Mesh Build(string name)
    {
        var mesh = new Mesh { name = name };
        if (vertices.Count > ushort.MaxValue)
            mesh.indexFormat = IndexFormat.UInt32;
        mesh.SetVertices(vertices);
        mesh.SetColors(colors);
        mesh.SetTriangles(indices, 0);
        return mesh;
    }

    internal static Mesh TexturedGround(Rect area, string name, float repeatEvery = 0f, float z = 0f)
    {
        Vector2 uvMin = repeatEvery > 0f ? area.min / repeatEvery : Vector2.zero;
        Vector2 uvMax = repeatEvery > 0f ? area.max / repeatEvery : Vector2.one;
        return new Mesh
        {
            name = name,
            vertices = new Vector3[] { new(area.xMin, area.yMin, z), new(area.xMax, area.yMin, z),
                new(area.xMax, area.yMax, z), new(area.xMin, area.yMax, z) },
            uv = new Vector2[] { uvMin, new(uvMax.x, uvMin.y), uvMax, new(uvMin.x, uvMax.y) },
            colors = new[] { Color.white, Color.white, Color.white, Color.white },
            triangles = new[] { 0, 1, 2, 0, 2, 3 }
        };
    }
}
