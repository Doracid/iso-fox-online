using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

[RequireComponent(typeof(CanvasRenderer))]
internal sealed class CityMinimap : MaskableGraphic
{
    private const float Width = 224f, Height = 122f;
    private const float MarkerSpacing = 9f;
    private static readonly Vector2 MapCenter = new(Width * .5f, -Height * .5f);
    private static readonly Rect MarkerBounds = Rect.MinMaxRect(8f, 8f - Height, Width - 8f, -8f);
    private static readonly Color32 Surface = new(20, 37, 58, 184);
    private static readonly Color32 Land = new(69, 81, 66, 255);
    private static readonly Color32 LandEdge = new(108, 119, 106, 255);
    private static readonly Color32 LandSide = new(25, 43, 60, 255);
    private static readonly Color32 Water = new(83, 159, 149, 255);
    private static readonly Color32 Path = new(152, 153, 129, 255);
    private static readonly Color32 Stone = new(127, 138, 135, 255);
    private static readonly Color32 Park = new(94, 117, 80, 255);
    private static readonly Color32 Roof = new(60, 68, 69, 255);
    private static readonly Color32 PortalInk = new(199, 187, 238, 255);
    private static readonly Color32 Leader = new(165, 217, 222, 160);

    private static readonly (Vector2 World, Vector2 Label, Color32 Ink, string Chinese, string English)[] Landmarks =
    {
        (CapitalLayout.Library.center, new(51f, -36f), MoonlightHudStyle.Ink, "图书馆", "Library"),
        (CapitalLayout.Entrances[CapitalLayout.TrialEntrance].Center, new(48f, -90f), Water, "练习场", "Practice"),
        (ArenaMap.Portal, new(174f, -90f), PortalInk, "竞技场", "Arena"),
        (CapitalScenery.CivicDoor(CapitalLayout.TempleSteps), new(170f, -32f), MoonlightHudStyle.Gold, "教堂", "Chapel")
    };

    private static readonly Vector2[] Octagon =
    {
        new(1, 0), new(.7071f, .7071f), new(0, 1), new(-.7071f, .7071f),
        new(-1, 0), new(-.7071f, -.7071f), new(0, -1), new(.7071f, -.7071f)
    };

    private readonly List<(ulong Id, Vector2 Point)> teammates = new(FoxRoom.Capacity - 1);
    private readonly List<Vector2> occupied = new(FoxRoom.Capacity);
    private readonly List<Vector2> displayed = new(FoxRoom.Capacity - 1);
    private Vector2 screenRight, screenUp;
    private float nextDraw;

    internal static CityMinimap Create(Transform parent, Font font, bool chinese)
    {
        var map = new GameObject("主城小地图", typeof(RectTransform)).AddComponent<CityMinimap>();
        var rect = map.rectTransform;
        rect.SetParent(parent, false);
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
        rect.anchoredPosition = new Vector2(42f, -32f);
        rect.sizeDelta = new Vector2(Width, Height);
        map.raycastTarget = false;
        map.SetProjection(Camera.main);
        foreach (var entry in Landmarks)
            map.Landmark(entry.Label, chinese ? entry.Chinese : entry.English, font, entry.Ink);
        map.gameObject.SetActive(false);
        return map;
    }

    private void SetProjection(Camera camera)
    {
        // The world is on the XY plane. Camera translation has no effect on the minimap.
        Vector2 right = camera != null ? (Vector2)camera.transform.right : new(.707107f, -.707107f);
        Vector2 up = camera != null ? (Vector2)camera.transform.up : new(.353553f, .353553f);
        Vector2 field = CapitalLayout.Field.size;
        float width = Vector2.Dot(new Vector2(Mathf.Abs(right.x), Mathf.Abs(right.y)), field);
        float height = Vector2.Dot(new Vector2(Mathf.Abs(up.x), Mathf.Abs(up.y)), field);
        float scale = Mathf.Min((Width - 28f) / Mathf.Max(width, .001f), (Height - 24f) / Mathf.Max(height, .001f));
        screenRight = right * scale;
        screenUp = up * scale;
    }

    private Vector2 Map(Vector2 point)
    {
        point -= CapitalLayout.Field.center;
        return MapCenter + new Vector2(Vector2.Dot(screenRight, point), Vector2.Dot(screenUp, point));
    }

    private void Landmark(Vector2 location, string name, Font font, Color32 tint)
    {
        var label = new GameObject(name, typeof(Text)).GetComponent<Text>();
        var rect = label.rectTransform;
        rect.SetParent(transform, false);
        rect.anchorMin = rect.anchorMax = Vector2.up;
        rect.pivot = new Vector2(.5f, .5f);
        rect.anchoredPosition = location;
        rect.sizeDelta = new Vector2(64f, 15f);
        label.font = font;
        label.fontSize = 12;
        label.fontStyle = FontStyle.Bold;
        label.color = tint;
        label.text = name;
        label.alignment = TextAnchor.MiddleCenter;
        label.raycastTarget = false;
        var outline = label.gameObject.AddComponent<Outline>();
        outline.effectColor = MoonlightHudStyle.Shadow;
        outline.effectDistance = new Vector2(.65f, -.65f);
    }

    private void Update()
    {
        float now = Time.unscaledTime;
        if (now < nextDraw) return;
        nextDraw = now + .08f;
        SetVerticesDirty();
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        DrawFrame(mesh);

        Rect field = CapitalLayout.Field;
        MapRect(mesh, field, LandSide, Vector2.down * 4f);
        MapRect(mesh, field, Land);
        OutlineRect(mesh, field, LandEdge);
        DrawRoads(mesh, field, CapitalLayout.Avenues, Path);
        DrawRoads(mesh, field, CapitalLayout.Boulevards, new Color32(188, 179, 142, 255));
        foreach (Rect park in CapitalLayout.Parks) MapRect(mesh, park, Park);
        foreach (var district in CapitalLayout.Districts)
        {
            foreach (Rect home in district.Homes) MapRect(mesh, home, Roof);
            if (district.Commons.width > 0f)
            {
                MapRect(mesh, district.Commons, district.Green ? Park : Stone);
                Diamond(mesh, Map(district.Commons.center), 1.4f, 1.1f, Path);
            }
        }
        foreach (var home in CapitalLayout.RoadsideHomes) MapRect(mesh, home.Footprint, Roof);
        foreach (Rect shop in CapitalLayout.Shops) MapRect(mesh, shop, Roof);
        MapRect(mesh, CapitalLayout.LibrarySteps, Stone);
        MapRect(mesh, CapitalLayout.Library, MoonlightHudStyle.Ink);
        MapRect(mesh, CapitalLayout.Temple, MoonlightHudStyle.Ink);
        MapDisc(mesh, CapitalLayout.PlazaRadius, Path);
        MapDisc(mesh, CapitalLayout.PlazaRadius - 1f, Stone);
        MapDisc(mesh, CapitalLayout.WellRadius + .7f, MoonlightHudStyle.Shadow);
        MapDisc(mesh, CapitalLayout.WellRadius, Water);
        foreach (Vector2 statue in CapitalLayout.Statues)
            Diamond(mesh, Map(statue), 1.2f, 1.3f, MoonlightHudStyle.Ink);
        foreach (Vector2 outward in CapitalLayout.GateDirections)
            Diamond(mesh, Map(CapitalLayout.GateCenter(outward)), 2.8f, 2f, MoonlightHudStyle.Gold);
        foreach (var entrance in CapitalLayout.Entrances)
        {
            MapDisc(mesh, CapitalLayout.EntranceRadius, Path, entrance.Center);
            MapDisc(mesh, CapitalLayout.EntranceRadius * .65f, entrance.Mode == CapitalLayout.Activity.None ? Stone : PortalInk, entrance.Center);
        }
        DrawLandmarks(mesh);
        DrawPlayers(mesh);
    }

    private void DrawRoads(VertexHelper mesh, Rect field, Rect[] roads, Color32 tint)
    {
        foreach (Rect road in roads)
            MapRect(mesh, Rect.MinMaxRect(Mathf.Max(road.xMin, field.xMin), Mathf.Max(road.yMin, field.yMin),
                Mathf.Min(road.xMax, field.xMax), Mathf.Min(road.yMax, field.yMax)), tint);
    }

    private static void DrawFrame(VertexHelper mesh)
    {
        const float cut = 3f;
        const float bottom = -Height;
        var shadow = MoonlightHudStyle.Shadow;
        shadow.a = 125;
        Quad(mesh, new Vector2(1f, bottom), new Vector2(Width - 1f, bottom),
            new Vector2(Width - cut, bottom - cut), new Vector2(cut, bottom - cut), shadow);
        MoonlightHudFrame.Draw(mesh, new Rect(0f, bottom, Width, Height), cut, Surface, highlightTop: true);
    }

    private void DrawLandmarks(VertexHelper mesh)
    {
        foreach (var landmark in Landmarks)
        {
            Vector2 point = Map(landmark.World);
            Vector2 end = landmark.Label + new Vector2(landmark.Label.x < MapCenter.x ? 21f : -21f, 0f);
            Line(mesh, point, end, .8f, Leader);
            Diamond(mesh, point, 3.5f, 3f, MoonlightHudStyle.Shadow);
            Diamond(mesh, point, 2.4f, 2.1f, landmark.Ink);
        }
    }

    private void DrawPlayers(VertexHelper mesh)
    {
        NetworkManager session = NetworkManager.Singleton;
        if (session == null || !session.IsListening || session.SpawnManager == null) return;

        Vector2? self = null;
        teammates.Clear();
        foreach (NetworkObject item in session.SpawnManager.SpawnedObjectsList)
        {
            if (!item.IsPlayerObject || !item.TryGetComponent(out NetworkFox fox) || fox.InMatchArena)
                continue;
            Vector2 world = fox.TrialPosition;
            if (!CapitalLayout.Field.Contains(world)) continue;
            Vector2 point = Map(world);
            if (fox.IsLocalHuman) self = point;
            else teammates.Add((item.OwnerClientId, point));
        }

        teammates.Sort(static (a, b) => a.Id.CompareTo(b.Id));
        occupied.Clear();
        displayed.Clear();
        if (self.HasValue) occupied.Add(self.Value);
        foreach (var teammate in teammates)
        {
            Vector2 point = Separate(teammate.Point);
            occupied.Add(point);
            displayed.Add(point);
            if (point != teammate.Point)
                Line(mesh, teammate.Point, point, 1f, Leader);
        }
        foreach (Vector2 point in displayed)
        {
            Box(mesh, new Rect(point - Vector2.one * 3.5f, Vector2.one * 7f), MoonlightHudStyle.Shadow);
            Box(mesh, new Rect(point - Vector2.one * 2.2f, Vector2.one * 4.4f), MoonlightHudStyle.Mint);
        }
        if (self.HasValue)
        {
            Diamond(mesh, self.Value, 6f, 6f, MoonlightHudStyle.Shadow);
            Diamond(mesh, self.Value, 4.7f, 4.7f, MoonlightHudStyle.Gold);
        }
    }

    private Vector2 Separate(Vector2 point)
    {
        if (Free(point)) return point;

        // Space out a cluster in screen pixels and keep its leaders tied to the actual positions.
        for (int ring = 1; ring <= 3; ring++)
        {
            foreach (Vector2 direction in Octagon)
            {
                Vector2 candidate = point + direction * (MarkerSpacing * ring);
                if (MarkerBounds.Contains(candidate) && Free(candidate)) return candidate;
            }
        }
        return point;
    }

    private bool Free(Vector2 point)
    {
        foreach (Vector2 other in occupied)
            if ((other - point).sqrMagnitude < MarkerSpacing * MarkerSpacing - .02f) return false;
        return true;
    }

    private void MapRect(VertexHelper mesh, Rect rect, Color32 tint, Vector2 offset = default)
    {
        Quad(mesh, Map(rect.min) + offset, Map(new Vector2(rect.xMin, rect.yMax)) + offset,
            Map(rect.max) + offset, Map(new Vector2(rect.xMax, rect.yMin)) + offset, tint);
    }

    private void OutlineRect(VertexHelper mesh, Rect rect, Color32 tint)
    {
        Vector2 a = Map(rect.min), b = Map(new Vector2(rect.xMin, rect.yMax));
        Vector2 c = Map(rect.max), d = Map(new Vector2(rect.xMax, rect.yMin));
        Line(mesh, a, b, 1f, tint);
        Line(mesh, b, c, 1f, tint);
        Line(mesh, c, d, 1f, tint);
        Line(mesh, d, a, 1f, tint);
    }

    private void MapDisc(VertexHelper mesh, float radius, Color32 tint, Vector2 world = default)
    {
        Vector2 center = Map(world);
        for (int i = 0; i < Octagon.Length; i++)
            Triangle(mesh, center, Map(world + Octagon[i] * radius), Map(world + Octagon[(i + 1) % Octagon.Length] * radius), tint);
    }

    private static void Diamond(VertexHelper mesh, Vector2 point, float halfWidth, float halfHeight, Color32 tint)
        => Quad(mesh, point + Vector2.left * halfWidth, point + Vector2.up * halfHeight,
            point + Vector2.right * halfWidth, point + Vector2.down * halfHeight, tint);

    private static void Line(VertexHelper mesh, Vector2 from, Vector2 to, float width, Color32 tint)
    {
        Vector2 delta = to - from;
        Vector2 edge = new Vector2(-delta.y, delta.x).normalized * (width * .5f);
        Quad(mesh, from - edge, from + edge, to + edge, to - edge, tint);
    }

    private static void Box(VertexHelper mesh, Rect rect, Color32 tint)
        => Quad(mesh, rect.min, new Vector2(rect.xMin, rect.yMax), rect.max, new Vector2(rect.xMax, rect.yMin), tint);

    private static void Quad(VertexHelper mesh, Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color32 tint)
    {
        int start = mesh.currentVertCount;
        mesh.AddVert(a, tint, Vector2.zero);
        mesh.AddVert(b, tint, Vector2.zero);
        mesh.AddVert(c, tint, Vector2.zero);
        mesh.AddVert(d, tint, Vector2.zero);
        mesh.AddTriangle(start, start + 1, start + 2);
        mesh.AddTriangle(start, start + 2, start + 3);
    }

    private static void Triangle(VertexHelper mesh, Vector2 a, Vector2 b, Vector2 c, Color32 tint)
    {
        int start = mesh.currentVertCount;
        mesh.AddVert(a, tint, Vector2.zero);
        mesh.AddVert(b, tint, Vector2.zero);
        mesh.AddVert(c, tint, Vector2.zero);
        mesh.AddTriangle(start, start + 1, start + 2);
    }
}
