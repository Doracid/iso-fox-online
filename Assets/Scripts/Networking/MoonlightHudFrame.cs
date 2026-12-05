using UnityEngine;
using UnityEngine.UI;

[DisallowMultipleComponent]
internal sealed class MoonlightHudFrame : BaseMeshEffect
{
    private const int Sides = 8;
    private const float BorderWidth = 1.2f;
    private float cornerCut;
    private bool highlightTop;

    internal void Initialize(float cut, bool highlight)
    {
        cornerCut = cut;
        highlightTop = highlight;
        graphic.SetVerticesDirty();
    }

    public override void ModifyMesh(VertexHelper mesh)
    {
        if (!IsActive() || mesh.currentVertCount == 0) return;

        Rect outer = graphic.GetPixelAdjustedRect();
        if (outer.width <= 0f || outer.height <= 0f) return;
        UIVertex vertex = default;
        mesh.PopulateUIVertex(ref vertex, 0);
        mesh.Clear();
        Draw(mesh, outer, cornerCut, vertex.color, highlightTop);
    }

    internal static void Draw(VertexHelper mesh, Rect outer, float cornerCut, Color32 fill, bool highlightTop)
    {
        float halfSide = Mathf.Min(outer.width, outer.height) * .5f;
        float border = Mathf.Min(BorderWidth, halfSide * .25f);
        Rect inner = Rect.MinMaxRect(outer.xMin + border, outer.yMin + border,
            outer.xMax - border, outer.yMax - border);
        float outerCut = Mathf.Min(cornerCut, halfSide);
        // Inset the diagonal by the same perpendicular distance as the straight edges.
        float innerCut = Mathf.Clamp(outerCut - (2f - Mathf.Sqrt(2f)) * border, 0f, halfSide - border);
        Color32 edge = MoonlightHudStyle.Edge;
        edge.a = fill.a;

        int start = mesh.currentVertCount;
        AddRing(outer, outerCut, edge, highlightTop);
        AddRing(inner, innerCut, edge, highlightTop);
        AddRing(inner, innerCut, fill, false);
        for (int i = 0; i < Sides; i++)
        {
            int next = (i + 1) % Sides;
            mesh.AddTriangle(start + i, start + next, start + next + Sides);
            mesh.AddTriangle(start + i, start + next + Sides, start + i + Sides);
        }
        int centerStart = start + Sides * 2;
        for (int i = 1; i < Sides - 1; i++)
            mesh.AddTriangle(centerStart, centerStart + i, centerStart + i + 1);

        void AddRing(Rect rect, float cut, Color32 tint, bool top)
        {
            for (int i = 0; i < Sides; i++)
            {
                Color32 color = top && (i == 2 || i == 3) ? MoonlightHudStyle.Accent : tint;
                color.a = tint.a;
                mesh.AddVert(Corner(rect, cut, i), color, Vector2.zero);
            }
        }
    }

    private static Vector2 Corner(Rect rect, float cut, int i) => i switch
    {
        0 => new(rect.xMin, rect.yMin + cut),
        1 => new(rect.xMin, rect.yMax - cut),
        2 => new(rect.xMin + cut, rect.yMax),
        3 => new(rect.xMax - cut, rect.yMax),
        4 => new(rect.xMax, rect.yMax - cut),
        5 => new(rect.xMax, rect.yMin + cut),
        6 => new(rect.xMax - cut, rect.yMin),
        _ => new(rect.xMin + cut, rect.yMin)
    };
}
