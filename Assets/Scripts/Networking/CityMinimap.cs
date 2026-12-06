using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;

[RequireComponent(typeof(CanvasRenderer))]
internal sealed class CityMinimap : MaskableGraphic, IPointerClickHandler
{
    private const float Width = 224f, Height = 122f;
    private const float MarkerSpacing = 9f;
    private static readonly Vector2 ExpandedSize = new(880f, 572f);
    private static readonly Rect CityBounds = CapitalLayout.Centered(Vector2.zero,
        2f * CapitalLayout.CityRoadEnd, 2f * CapitalLayout.CityRoadEnd);
    private Vector2 mapSize = new(Width, Height);
    private Vector2 MapCenter => new(mapSize.x * .5f, -mapSize.y * .5f);
    private Rect MarkerBounds => Rect.MinMaxRect(8f, 8f - mapSize.y, mapSize.x - 8f, -8f);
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

    private static readonly (Vector2 World, Color32 Ink, string Chinese, string English)[] Landmarks =
    {
        (Vector2.zero, Water, "水井广场", "Well Plaza"),
        (CapitalLayout.Library.center, MoonlightHudStyle.Ink, "图书馆", "Library"),
        (CapitalLayout.Entrances[CapitalLayout.TrialEntrance].Center, Water, "试炼场", "Trial Ground"),
        (ChallengeLayout.Entrance, Water, "月雾断桥", "Moonmist Bridge"),
        (CapitalLayout.TdPortal, MoonlightHudStyle.Gold, "卡牌塔防", "Card Defense"),
        (ArenaMap.RaidPortal, PortalInk, "魔王讨伐", "Boss Raid"),
        (ArenaMap.Portal, PortalInk, "竞技场", "Arena"),
        (CapitalScenery.CivicDoor(CapitalLayout.TempleSteps), MoonlightHudStyle.Gold, "教堂", "Chapel")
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
    private Font mapFont;
    private bool chinese;
    private RectTransform expandedOverlay;
    private CityMinimap expandedMap;
    private readonly List<(Vector2 Point, Vector2 Label, Color32 Ink)> annotations = new();

    internal static CityMinimap Create(Transform parent, Font font, bool chinese)
    {
        var map = new GameObject("主城小地图", typeof(RectTransform)).AddComponent<CityMinimap>();
        var rect = map.rectTransform;
        rect.SetParent(parent, false);
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
        rect.anchoredPosition = new Vector2(42f, -32f);
        rect.sizeDelta = new Vector2(Width, Height);
        map.raycastTarget = true;
        map.mapFont = font;
        map.chinese = chinese;
        map.SetProjection(Camera.main);
        map.gameObject.SetActive(false);
        return map;
    }

    private void SetProjection(Camera camera)
    {
        // The world is on the XY plane. Camera translation has no effect on the minimap.
        Vector2 right = camera != null ? (Vector2)camera.transform.right : new(.707107f, -.707107f);
        Vector2 up = camera != null ? (Vector2)camera.transform.up : new(.353553f, .353553f);
        Vector2 field = CityBounds.size;
        float width = Vector2.Dot(new Vector2(Mathf.Abs(right.x), Mathf.Abs(right.y)), field);
        float height = Vector2.Dot(new Vector2(Mathf.Abs(up.x), Mathf.Abs(up.y)), field);
        Vector2 padding = mapSize.x > Width ? new(116f, 96f) : new(28f, 24f);
        float scale = Mathf.Min((mapSize.x - padding.x) / Mathf.Max(width, .001f),
            (mapSize.y - padding.y) / Mathf.Max(height, .001f));
        screenRight = right * scale;
        screenUp = up * scale;
    }

    private Vector2 Map(Vector2 point)
    {
        point -= CityBounds.center;
        return MapCenter + new Vector2(Vector2.Dot(screenRight, point), Vector2.Dot(screenUp, point));
    }

    public void OnPointerClick(PointerEventData eventData)
    {
        if (mapSize.x > Width || eventData.button != PointerEventData.InputButton.Left) return;
        if (expandedOverlay == null) CreateExpandedMap();
        expandedOverlay.SetAsLastSibling();
        expandedOverlay.gameObject.SetActive(true);
        FitExpandedMap();
    }

    private void CreateExpandedMap()
    {
        expandedOverlay = FormBrowser.Rect("主城地图遮罩", transform.parent, Vector2.zero, Vector2.zero);
        expandedOverlay.anchorMin = Vector2.zero;
        expandedOverlay.anchorMax = Vector2.one;
        expandedOverlay.offsetMin = expandedOverlay.offsetMax = Vector2.zero;
        var shade = expandedOverlay.gameObject.AddComponent<Image>();
        shade.color = new Color32(8, 14, 24, 192);
        var backdrop = expandedOverlay.gameObject.AddComponent<Button>();
        backdrop.transition = Selectable.Transition.None;
        backdrop.navigation = new Navigation { mode = Navigation.Mode.None };
        backdrop.onClick.AddListener(CloseMap);

        expandedMap = new GameObject("主城大地图", typeof(RectTransform)).AddComponent<CityMinimap>();
        expandedMap.mapSize = ExpandedSize;
        var rect = expandedMap.rectTransform;
        rect.SetParent(expandedOverlay, false);
        rect.anchorMin = rect.anchorMax = new Vector2(.5f, .5f);
        rect.pivot = Vector2.up;
        rect.anchoredPosition = new Vector2(-ExpandedSize.x * .5f, ExpandedSize.y * .5f);
        rect.sizeDelta = ExpandedSize;
        expandedMap.raycastTarget = true;
        expandedMap.SetProjection(Camera.main);
        expandedMap.BuildAnnotations(mapFont, chinese);
        var close = FormBrowser.Button(expandedMap.transform, mapFont, "×", new(46f, 42f),
            new(ExpandedSize.x * .5f - 34f, ExpandedSize.y * .5f - 34f), CloseMap, fontSize: 25);
        close.navigation = new Navigation { mode = Navigation.Mode.None };
    }

    private void FitExpandedMap()
    {
        float scale = Mathf.Min(1f, (expandedOverlay.rect.width - 32f) / ExpandedSize.x,
            (expandedOverlay.rect.height - 32f) / ExpandedSize.y);
        scale = Mathf.Max(.01f, scale);
        expandedMap.rectTransform.localScale = Vector3.one * scale;
        expandedMap.rectTransform.anchoredPosition = new Vector2(-ExpandedSize.x, ExpandedSize.y) * (.5f * scale);
    }

    private void CloseMap()
    {
        if (expandedOverlay != null) expandedOverlay.gameObject.SetActive(false);
    }

    protected override void OnDisable()
    {
        CloseMap();
        base.OnDisable();
    }

    protected override void OnDestroy()
    {
        if (expandedOverlay != null) Destroy(expandedOverlay.gameObject);
        base.OnDestroy();
    }

    private void BuildAnnotations(Font font, bool localized)
    {
        var sorted = new List<(Vector2 Point, string Text, Color32 Ink)>();
        foreach (var landmark in Landmarks)
            sorted.Add((Map(landmark.World), localized ? landmark.Chinese : landmark.English, landmark.Ink));
        sorted.Sort(static (a, b) => a.Point.y.CompareTo(b.Point.y));
        var bounds = new List<Rect>(sorted.Count);
        foreach (var item in sorted)
        {
            var center = item.Point + Vector2.up * 26f;
            var box = new Rect(center - new Vector2(65f, 11f), new Vector2(130f, 22f));
            foreach (Rect placed in bounds)
                if (box.Overlaps(placed))
                {
                    box.y = placed.yMax + 3f;
                    center.y = box.center.y;
                }
            bounds.Add(box);
            annotations.Add((item.Point, center, item.Ink));
            Landmark(center, item.Text, font, item.Ink);
        }
    }

    private void Landmark(Vector2 location, string name, Font font, Color32 tint)
    {
        var label = new GameObject(name, typeof(Text)).GetComponent<Text>();
        var rect = label.rectTransform;
        rect.SetParent(transform, false);
        rect.anchorMin = rect.anchorMax = Vector2.up;
        rect.pivot = new Vector2(.5f, .5f);
        rect.anchoredPosition = location;
        rect.sizeDelta = new Vector2(130f, 22f);
        label.font = font;
        label.fontSize = 16;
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
        if (expandedOverlay != null && expandedOverlay.gameObject.activeSelf)
        {
            if (Input.GetKeyDown(KeyCode.Escape)) CloseMap();
            else FitExpandedMap();
        }
        float now = Time.unscaledTime;
        if (now < nextDraw) return;
        nextDraw = now + .08f;
        SetVerticesDirty();
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        DrawFrame(mesh);

        Rect field = CityBounds;
        MapRect(mesh, field, LandSide, Vector2.down * 4f);
        MapRect(mesh, field, Land);
        OutlineRect(mesh, field, LandEdge);
        DrawRoads(mesh, field, CapitalLayout.Boulevards, new Color32(173, 164, 128, 255));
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

    private void DrawFrame(VertexHelper mesh)
    {
        const float cut = 3f;
        float bottom = -mapSize.y;
        var shadow = MoonlightHudStyle.Shadow;
        shadow.a = 125;
        Quad(mesh, new Vector2(1f, bottom), new Vector2(mapSize.x - 1f, bottom),
            new Vector2(mapSize.x - cut, bottom - cut), new Vector2(cut, bottom - cut), shadow);
        MoonlightHudFrame.Draw(mesh, new Rect(0f, bottom, mapSize.x, mapSize.y), cut, Surface, highlightTop: true);
    }

    private void DrawLandmarks(VertexHelper mesh)
    {
        foreach (var marker in annotations)
        {
            Vector2 arrowTip = marker.Point + Vector2.up * 4f;
            Line(mesh, marker.Label - Vector2.up * 11f, arrowTip + Vector2.up * 6f, 1.4f, marker.Ink);
            Triangle(mesh, arrowTip, arrowTip + new Vector2(-4f, 6f), arrowTip + new Vector2(4f, 6f), marker.Ink);
            Diamond(mesh, marker.Point, 3.3f, 3.3f, marker.Ink);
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
            if (!item.IsPlayerObject || !item.TryGetComponent(out NetworkFox fox) || fox.InMatchArena || fox.InTdMatch || fox.IsInChallenge || fox.IsInSurvivalTrial)
                continue;
            Vector2 world = fox.TrialPosition;
            if (!CityBounds.Contains(world)) continue;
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
