using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

internal sealed partial class CharacterWorkshop
{
    private const float CanvasX = 146, CanvasY = 60, CanvasHeight = 696, WithPreview = 1014, FullCanvas = 1286;
    private const float NodeWidth = 166, Header = 32, RootHeight = 268;
    private const float MinZoom = .32f, MaxZoom = 2.2f;
    private RectTransform graph, viewport, wires, palette;
    private RawImage dots;
    private CanvasGroup paletteFade;
    private Texture2D grid;
    private WorkshopNode selectedNode, wireSource;
    private WorkshopWire temporaryWire;
    private RectTransform wireMenu, wireMenuItems;
    private CanvasGroup wireMenuFade;
    private int wireMenuCategory = 1, paletteCategory = 1;
    private Vector2 wireDrop, wireMenuOffset;
    private float wireMenuSlide;
    private bool wireArmed;
    private int wireEvent;
    private int ArmedPort => wireSource?.id ?? 0;
    private Vector2 viewTarget;
    private float zoomTarget;
    private bool canvasPanning;
    private CanvasCursor canvasCursor;
    private Texture2D palmCursor, grabCursor, pinchCursor;
    private EventSystem canvasCursorEvents;
    private PointerEventData canvasCursorPointer;
    private readonly List<RaycastResult> canvasCursorHits = new();
    private readonly Dictionary<int, RectTransform> nodeRects = new();
    private readonly Dictionary<int, (RectTransform Box, Outline Border, Text Label)> nodeBadges = new();
    private readonly Dictionary<int, float> nodeArrival = new();
    private readonly Dictionary<int, WorkshopWire> links = new();
    private readonly List<RectTransform> paletteItems = new();
    private readonly HashSet<int> expanded = new();
    private static readonly Color InputColor = new Color32(157, 190, 245, 255);
    private static readonly Color GestureColor = new Color32(171, 163, 229, 255);
    private static readonly Color ActionColor = new Color32(242, 183, 124, 255);
    private static readonly Color TriggerColor = new Color32(114, 214, 198, 255);
    private static readonly Color EffectColor = new Color32(204, 166, 241, 255);
    private static readonly Color PactColor = new Color32(226, 98, 122, 255);
    private static readonly Color NodeSurface = new Color32(36, 50, 80, 255);

    private void BuildGraph()
    {
        viewport = Box("技能画布", graphPanel, CanvasX, CanvasY, showPreview ? WithPreview : FullCanvas, CanvasHeight, Wood);
        Frame(viewport, Edge);
        viewport.gameObject.AddComponent<RectMask2D>();
        viewport.GetComponent<Image>().raycastTarget = true;
        var navigation = viewport.gameObject.AddComponent<EventTrigger>();
        AddEvent(navigation, EventTriggerType.Scroll, data => ZoomAt(data.position, data.scrollDelta.y));
        AddEvent(navigation, EventTriggerType.BeginDrag, BeginCanvasPan);
        AddEvent(navigation, EventTriggerType.Drag, data =>
        {
            if (data.button == PointerEventData.InputButton.Middle ||
                data.button == PointerEventData.InputButton.Left && canvasPanning)
                Pan(data);
        });
        AddEvent(navigation, EventTriggerType.EndDrag, data =>
        {
            if (data.button == PointerEventData.InputButton.Left)
                canvasPanning = false;
        });
        AddEvent(navigation, EventTriggerType.PointerClick, data =>
        {
            if (data.button == PointerEventData.InputButton.Right)
            {
                CancelWire();
                SelectNode(selectedNode);
            }
        });

        grid = new Texture2D(16, 16, TextureFormat.RGBA32, false)
            { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Repeat };
        grid.SetPixels32(new Color32[16 * 16]);
        grid.SetPixel(8, 8, new Color32(48, 64, 97, 230));
        grid.Apply(false, true);
        var background = Box("画布网格", viewport, 0, 0, 0, 0);
        background.anchorMin = Vector2.zero;
        background.anchorMax = Vector2.one;
        background.offsetMin = background.offsetMax = Vector2.zero;
        dots = background.gameObject.AddComponent<RawImage>();
        dots.texture = grid;
        dots.raycastTarget = false;

        graph = Box("画布内容", viewport, 0, 0, 0, 0);
        wires = Box("技能连线", graph, 0, 0, 0, 0);
        palette = Box("模块", graphPanel, 17, 115, 112, 620);
        paletteFade = palette.gameObject.AddComponent<CanvasGroup>();
        BuildRoot();
        foreach (WorkshopNode node in design.nodes) BuildNode(node);
        SelectNode(null);
        FitGraph();
        graph.anchoredPosition = viewTarget;
        graph.localScale = Vector3.one * zoomTarget;
        RefreshWires();
    }

    private void BuildRoot()
    {
        var card = Card(0, "角色", design.rootX, design.rootY, RootHeight, Gold);
        CardHeader(card, null, "角色");
        var nameField = Field(card, 9, 37, NodeWidth - 18, 26, 32, design.name, "角色名");
        tutorialName = (RectTransform)nameField.transform;
        nameField.onValueChanged.AddListener(value => { design.name = value; Changed(false); });
        Number(card, "生命", 68, .001f, float.MaxValue, () => design.health, value => design.health = value);
        Number(card, "移速 ×", 93, 0, float.MaxValue, () => design.move, value => design.move = value);
        Number(card, "闪避次数", 118, 0, WorkshopDesign.MaxDodgeCount, () => design.DodgeCount,
            value => { design.dodgeCount = Mathf.RoundToInt(value); design.dodgeConfigured = true; });
        Number(card, "闪避 CD", 143, .4f, 20f, () => design.DodgeCooldown, value => design.dodgeCooldown = value);
        TextAt(card, "外观描述", 10, 169, NodeWidth - 20, 21, 13, Muted);
        var appearance = Field(card, 9, 192, NodeWidth - 18, RootHeight - 201,
            200, design.appearance, "外形、配色、材质", true);
        tutorialAppearance = (RectTransform)appearance.transform;
        appearance.onValueChanged.AddListener(value => { design.appearance = value; Changed(false); });
        Port(card, null, true, 0);
        Port(card, null, true, 1);
        BindCanvasCard(card, null);
    }

    private RectTransform Card(int id, string name, float x, float y, float height, Color accent)
    {
        var card = Box(name, graph, x, y, NodeWidth, height, NodeSurface);
        card.GetComponent<Image>().raycastTarget = true;
        var shadow = Box("阴影", card, 2, 5, 0, 0, new Color32(8, 12, 25, 205));
        shadow.anchorMin = Vector2.zero;
        shadow.anchorMax = Vector2.one;
        shadow.offsetMin = new Vector2(2, -5);
        shadow.offsetMax = new Vector2(3, -3);
        // Fill covers the shadow's overlap so the edge reads as a small offset.
        var fill = Box("卡片", card, 0, 0, 0, 0, NodeSurface);
        fill.anchorMin = Vector2.zero;
        fill.anchorMax = Vector2.one;
        fill.offsetMin = fill.offsetMax = Vector2.zero;
        Box("色条", card, 0, 0, NodeWidth, 2, accent);
        float badgeW = id == 0 ? 72f : 56f;
        var badgeBox = Box("点数徽章", card, NodeWidth - badgeW, -18, badgeW, 16, BadgeBgColor);
        var badgeOutline = badgeBox.gameObject.AddComponent<Outline>();
        badgeOutline.effectDistance = new Vector2(1, -1);
        badgeOutline.effectColor = Edge;
        var badgeLabel = TextAt(badgeBox, "", 2, 0, badgeW - 4, 16, 11, BadgeNormalColor);
        badgeLabel.alignment = TextAnchor.MiddleCenter;
        badgeLabel.fontStyle = FontStyle.Bold;
        badgeBox.gameObject.SetActive(false);
        nodeBadges[id] = (badgeBox, badgeOutline, badgeLabel);
        card.gameObject.AddComponent<CanvasGroup>();
        Frame(card, Edge);
        nodeRects[id] = card;
        return card;
    }

    private void RefreshNodeBadges()
    {
        var details = budget.Details;
        foreach (var pair in nodeBadges)
        {
            var (box, border, label) = pair.Value;
            if (box == null) continue;
            if (details == null || !details.NodeCosts.TryGetValue(pair.Key, out double cost) || Math.Abs(cost) < .05)
            {
                box.gameObject.SetActive(false);
                continue;
            }
            box.gameObject.SetActive(true);
            string formatted = Math.Abs(cost) >= 1000d
                ? cost.ToString("0.#e+0", CultureInfo.InvariantCulture)
                : cost.ToString("0.0", CultureInfo.InvariantCulture);
            if (cost < 0)
            {
                label.text = formatted + "点";
                label.color = BadgeRefundColor;
                border.effectColor = Color.Lerp(Edge, BadgeRefundColor, .65f);
            }
            else if (pair.Key == 0)
            {
                label.text = "基础 " + formatted;
                label.color = BadgeNormalColor;
                border.effectColor = Color.Lerp(Edge, Gold, .55f);
            }
            else if (cost >= 55d)
            {
                label.text = formatted + "点";
                label.color = BadgeHighColor;
                border.effectColor = Color.Lerp(Edge, BadgeHighColor, .75f);
            }
            else
            {
                label.text = formatted + "点";
                label.color = BadgeNormalColor;
                border.effectColor = Color.Lerp(Edge, Gold, .5f);
            }
        }
    }

    private void CardHeader(RectTransform card, WorkshopNode node, string title)
    {
        var label = MakeButton(card, title, 8, 4, NodeWidth - 16, 25, () =>
        {
            CancelWire();
            SelectNode(node);
        }, out var button);
        label.fontSize = 15;
        label.fontStyle = FontStyle.Bold;
        var drag = button.gameObject.AddComponent<EventTrigger>();
        Vector2 offset = default;
        AddEvent(drag, EventTriggerType.PointerEnter, _ => ShowModuleTooltip(card, node?.kind ?? 0, node?.type ?? 0, node));
        AddEvent(drag, EventTriggerType.PointerExit, _ => HideTooltip());
        AddEvent(drag, EventTriggerType.BeginDrag, data =>
        {
            if (data.button != PointerEventData.InputButton.Left) return;
            HideTooltip();
            offset = GraphPoint(data.position) - new Vector2(card.anchoredPosition.x, -card.anchoredPosition.y);
            CancelWire();
            SelectNode(node);
        });
        AddEvent(drag, EventTriggerType.Drag, data =>
        {
            if (data.button != PointerEventData.InputButton.Left) return;
            Vector2 value = ClampPosition(GraphPoint(data.position) - offset);
            if (node == null) { design.rootX = value.x; design.rootY = value.y; }
            else { node.x = value.x; node.y = value.y; }
        });
        AddEvent(drag, EventTriggerType.EndDrag, data =>
        {
            if (data.button == PointerEventData.InputButton.Left) Changed(false);
        });
    }

    private void SelectNode(WorkshopNode node)
    {
        selectedNode = node;
        HideTooltip();
        foreach (RectTransform item in paletteItems)
            RemoveGraphElement(item);
        paletteItems.Clear();
        paletteFade.alpha = .64f;

        float y = 0f;
        void SectionHeader(string title, Color color)
        {
            var header = TextAt(palette, title, 2, y, 108, 17, 11, color);
            header.fontStyle = FontStyle.Bold;
            paletteItems.Add(header.rectTransform);
            y += 19f;
        }
        void AddPaletteButton(int kind, int type, float height, float gap)
        {
            string name = NodeName(kind, type);
            MakeButton(palette, name, 0, y, 112, height,
                () => AddNode(kind, type, DefaultPosition(kind, type, node, kind == 5 && node == null), node?.id ?? 0), out var button);
            RectTransform rect = (RectTransform)button.transform;
            paletteItems.Add(rect);
            rect.GetComponent<Image>().color = Color.Lerp(NodeSurface, NodeColor(kind, type), .34f);
            var events = button.gameObject.AddComponent<EventTrigger>();
            AddEvent(events, EventTriggerType.PointerEnter, _ => ShowModuleTooltip(rect, kind, type));
            AddEvent(events, EventTriggerType.PointerExit, _ => HideTooltip());
            AddEvent(events, EventTriggerType.BeginDrag, data =>
            {
                if (data.button != PointerEventData.InputButton.Left) return;
                HideTooltip();
                dragging = true;
                ghost.text = name;
                dragFade.alpha = .65f;
                dragCard.gameObject.SetActive(true);
                PositionDragCard(data.position);
            });
            AddEvent(events, EventTriggerType.Drag, data =>
            {
                if (dragging) PositionDragCard(data.position);
            });
            AddEvent(events, EventTriggerType.EndDrag, data =>
            {
                if (!dragging) return;
                dragging = false;
                PositionDragCard(data.position);
                if (Contains(viewport, data.position))
                    AddNode(kind, type, GraphPoint(data.position) - new Vector2(NodeWidth / 2, Header / 2));
            });
            y += height + gap;
        }

        if (node == null && !wireArmed)
        {
            SectionHeader("主动按键", Gold);
            foreach (int type in NodeTypes(1, null)) AddPaletteButton(1, type, 32f, 5f);
            y += 8f;
            SectionHeader("角色被动", TriggerColor);
            foreach (int type in NodeTypes(5, null)) AddPaletteButton(5, type, 31f, 5f);
            return;
        }

        int childKind = ChildKind(node, wireArmed ? wireEvent : 0);
        int[] values = NodeTypes(childKind, node);
        if (childKind == 5 && node != null)
        {
            int[] basic = values.Where(t => t < WorkshopDesign.EveryN).ToArray();
            int[] conditional = values.Where(t => t >= WorkshopDesign.EveryN).ToArray();
            if (basic.Length > 0)
            {
                SectionHeader("基础触发", TriggerColor);
                foreach (int t in basic) AddPaletteButton(5, t, 31f, 5f);
            }
            if (conditional.Length > 0)
            {
                if (basic.Length > 0) y += 6f;
                SectionHeader("条件触发", ModuleAccent(5, WorkshopDesign.EveryN));
                foreach (int t in conditional) AddPaletteButton(5, t, 31f, 5f);
            }
            return;
        }

        if (childKind == 4 && values.Length > 0)
        {
            var categories = new List<int>();
            for (int cat = 1; cat < EffectCategoryNames.Length; cat++)
                if (Array.Exists(values, t => EffectCategory(t) == cat)) categories.Add(cat);
            if (categories.Count >= 2)
            {
                if (!categories.Contains(paletteCategory)) paletteCategory = categories[0];
                const float tabW = 35f, tabH = 22f, gap = 3f;
                for (int i = 0; i < categories.Count; i++)
                {
                    int cat = categories[i];
                    int col = i % 3, row = i / 3;
                    bool active = cat == paletteCategory;
                    var tabLabel = MakeButton(palette, EffectCategoryNames[cat], col * (tabW + gap), y + row * (tabH + gap),
                        tabW, tabH, () => { paletteCategory = cat; SelectNode(node); }, out var tabBtn);
                    tabLabel.fontSize = 11;
                    tabLabel.fontStyle = active ? FontStyle.Bold : FontStyle.Normal;
                    Color catColor = EffectCategoryColor(cat);
                    tabBtn.GetComponent<Image>().color = active ? Color.Lerp(NodeSurface, catColor, .62f) : Color.Lerp(Wood, catColor, .16f);
                    tabLabel.color = active ? Ink : Muted;
                    paletteItems.Add((RectTransform)tabBtn.transform);
                }
                int tabRows = (categories.Count + 2) / 3;
                y += tabRows * (tabH + gap) + 7f;
                values = values.Where(t => EffectCategory(t) == paletteCategory).ToArray();
            }
            foreach (int t in values) AddPaletteButton(4, t, 32f, 5f);
            return;
        }

        foreach (int t in values) AddPaletteButton(childKind, t, 33f, 6f);
    }

    private static int ChildKind(WorkshopNode source, int port) => (source?.kind ?? 0) switch
    {
        0 => port == 1 ? 5 : 1,
        1 => 2,
        2 => 3,
        3 => 5,
        5 => 4,
        _ => 0
    };

    private static Color NodeColor(int kind, int type = 0) => ModuleAccent(kind, type);

    private int[] NodeTypes(int kind, WorkshopNode source) => kind switch
    {
        1 or 2 => new[] { 0, 1 },
        3 => new[] { 1, 3, 4, 5 },
        5 => Enumerable.Range(0, WorkshopMove.Triggers.Length)
            .Where(type => WorkshopDesign.AllowsTrigger(source?.kind ?? 0, source, type)).ToArray(),
        4 => Enumerable.Range(1, WorkshopMove.Effects.Length - 1)
            .Where(type => WorkshopDesign.AllowsEffect(source, source?.parent > 0 ? design.FindNode(source.parent) : null, type)).ToArray(),
        _ => Array.Empty<int>()
    };

    private static string NodeName(int kind, int type) => kind switch
    {
        1 => type == 0 ? "左键" : "右键",
        2 => type == 0 ? "短按" : "长按",
        3 => type switch { 3 => "远程攻击", 4 => "地面施法", 5 => "辅助施法", _ => "近战攻击" },
        5 => WorkshopMove.Triggers[type],
        _ => WorkshopMove.Effects[type]
    };

    private Vector2 DefaultPosition(int kind, int type, WorkshopNode parent, bool passive = false)
    {
        Vector2 point = parent == null
            ? new Vector2(design.nodes.Count == 0 ? 240 : design.rootX + NodeWidth + 42, design.rootY)
            : new Vector2(parent.x + NodeWidth + 42, parent.y);
        float height = HeightFor(kind, type, false, passive);
        for (int attempt = 0; attempt <= nodeRects.Count; attempt++)
        {
            bool collision = false;
            foreach (RectTransform card in nodeRects.Values)
            {
                var bounds = new Rect(card.anchoredPosition.x - 13, -card.anchoredPosition.y - 13,
                    NodeWidth + 26, card.rect.height + 26);
                if (!bounds.Overlaps(new Rect(point.x, point.y, NodeWidth, height))) continue;
                collision = true;
                point.y = bounds.yMax + 13;
                break;
            }
            if (!collision) break;
        }
        return point;
    }

    private WorkshopNode NewNode(int kind, int type)
    {
        return new WorkshopNode
        {
            id = design.nextNodeId + 1, kind = kind, type = type, parent = -1,
            parameters = WorkshopMove.Defaults(kind, type)
        };
    }

    private void AddNode(int kind, int type, Vector2 position, int parent = -1)
    {
        if (design.nodes.Count >= WorkshopDesign.MaxNodes) { SetMessage("节点已达上限"); return; }
        WorkshopNode node = NewNode(kind, type);
        if (parent >= 0 && design.Connect(parent, node) is string issue) { SetMessage(issue); return; }
        if (design.nodes.Count == 0 && parent == 0) design.rootX = 30;
        CancelWire();
        position = ClampPosition(position);
        node.x = position.x;
        node.y = position.y;
        design.nextNodeId = node.id;
        design.nodes.Add(node);
        BuildNode(node);
        var card = nodeRects[node.id];
        if (parent >= 0) RevealNode(node, card.rect.height);
        card.GetComponent<CanvasGroup>().alpha = .35f;
        card.anchoredPosition += Vector2.down * 6f;
        nodeArrival[node.id] = Time.unscaledTime;
        SelectNode(node);
        RefreshWires();
        Changed();
    }

    private static float HeightFor(int kind, int type, bool open, bool passive = false)
    {
        if (kind == 1) return 65;
        if (kind == 2) return Header + 2;
        if (kind == 5) return type == WorkshopDesign.EveryN ? 102 : type == WorkshopDesign.LowSelfHp ? 108
            : type is WorkshopDesign.EveryN or WorkshopDesign.LowTargetHp or WorkshopDesign.OnHurtN ? 82
            : type is WorkshopDesign.OnDodge or WorkshopDesign.OnShieldBreak || type == WorkshopDesign.OnKill && passive ? 58 : 38;
        if (kind == 4) return type switch { 7 or 10 => 38, 30 => 56, 21 or 23 or 25 => 65, 27 or 28 => 82, 17 or 26 => 90,
            29 => 108, 18 or 19 or 20 or 11 or 14 or 22 or 24 => 115, 15 => 140,
            12 or 13 or 16 => 142, _ => type is 1 or 2 ? 115 : 90 };
        if (type == 3) return open ? 481 : 194;
        if (type == 1) return open ? 420 : 140;
        return open ? 220 : 130;
    }

    private void BuildNode(WorkshopNode node)
    {
        bool open = expanded.Contains(node.id);
        string name = NodeName(node.kind, node.type);
        var card = Card(node.id, name, node.x, node.y, HeightFor(node.kind, node.type, open, node.parent == 0), NodeColor(node.kind, node.type));
        CardHeader(card, node, name);
        Port(card, node, false);
        if (node.kind < 3 || node.kind == 5) Port(card, node, true);
        WorkshopMove p = node.parameters;
        if (node.kind == 1) Number(card, "长按阈值 s", 36, .08f, 3f, () => p.holdSeconds, v => p.holdSeconds = v);
        if (node.kind == 3)
        {
            Port(card, node, true, 0);
            if (node.type <= 3) Number(card, "伤害", 35, 0, float.MaxValue, () => p.damage, v => p.damage = v);
            else if (node.type == 4) Choice(card, 35, p.fieldAtAim ? "落点：瞄准处" : "落点：脚下", () =>
            {
                p.fieldAtAim = !p.fieldAtAim;
                RefreshCard(node);
            });
            else TextAt(card, "辅助范围见效果节点", 9, 35, 145, 24, 12, Muted);
            Number(card, "冷却 s", 60, .001f, float.MaxValue, () => p.cooldown, v => p.cooldown = v);
            if (node.type != 5) Number(card, node.type is 3 or 4 ? "射程 格" : "距离 格", 85,
                .001f, float.MaxValue, () => p.range, v => p.range = v);
            if (node.type == 3)
            {
                TrackingToggle(card, node);
                if (p.tracking) Choice(card, 140, "追踪：" + new[] { "敌方", "队友", "自己" }[p.trackingTarget], () =>
                {
                    if (p.trackingTarget == 2 && !CanHideCatch(node)) return;
                    p.ChangeProjectileMode(p.flight, true, (p.trackingTarget + 1) % 3, p.rounds);
                    RefreshCard(node);
                });
            }
            float moreY = node.type == 3 ? 166 : node.type == 1 ? 112 : 109;
            MakeButton(card, open ? "收起  −" : "更多  +", 9, moreY, NodeWidth - 18, 21, () => ToggleDetails(node), out _);
            if (open)
            {
                float start = moreY + 28;
                var details = Box("进阶参数", card, 0, start, NodeWidth, card.rect.height - start);
                details.anchorMin = Vector2.zero;
                details.offsetMin = new Vector2(0f, 5f);
                details.offsetMax = new Vector2(NodeWidth, -start);
                details.gameObject.AddComponent<RectMask2D>();
                var skillName = Field(details, 9, 0, NodeWidth - 18, 24, 32, p.skillName ?? "", "技能名");
                skillName.onValueChanged.AddListener(value => { p.skillName = value; Changed(false); });
                Number(details, "前摇 s", 27, 0, float.MaxValue, () => p.windup, v => p.windup = v);
                Number(details, "后摇 s", 52, 0, float.MaxValue, () => p.recovery, v => p.recovery = v);
                if (node.type <= 3) Number(details, "击退 格", 77, 0, float.MaxValue, () => p.knockback, v => p.knockback = v);
                if (node.type == 3)
                {
                    Number(details, "弹速 格/s", 102, .001f, float.MaxValue, () => p.speed, v => p.speed = v);
                    Number(details, "弹体半径", 127, .001f, float.MaxValue, () => p.radius, v => p.radius = v);
                    if (p.tracking && p.trackingTarget != 2)
                        Number(details, "转向 °/s", 152, 0, 1080f, () => p.trackingTurnSpeed, v => p.trackingTurnSpeed = v);
                    else if (!p.tracking)
                        Cycle(details, 152, new[] { "直线", "穿透", "弹射", "分裂", "回旋" }, p.flight,
                            value => p.ChangeProjectileMode(value, false, p.trackingTarget, p.rounds), node);
                    if (!p.tracking && p.flight is 0 or 1)
                        Choice(details, 177, p.aimedImpact ? "指定落点：开" : "指定落点：关", () =>
                        {
                            p.aimedImpact = !p.aimedImpact;
                            RefreshCard(node);
                        });
                    bool burst = p.rounds >= 2;
                    Choice(details, 202, burst ? "连射：开" : "连射：关", () =>
                    {
                        p.ChangeProjectileMode(p.flight, p.tracking, p.trackingTarget, burst ? 0 : 3);
                        RefreshCard(node);
                    });
                    if (burst)
                    {
                        Number(details, "连射数量", 227, 2, 12, () => p.rounds, v => p.rounds = Mathf.RoundToInt(v));
                        Number(details, "连射间隔 s", 252, .04f, 1f,
                            () => p.roundInterval > 0 ? p.roundInterval : .12f, v => p.roundInterval = v);
                    }
                }
                else if (node.type == 1)
                {
                    Number(details, "角度 °", 102, 0, 360, () => p.angle, v => p.angle = v);
                    Cycle(details, 127, new[] { "普通攻击", "冲刺攻击", "多段连击", "延迟打击", "招架反击", "蓄力攻击" },
                        p.meleeAction, p.ChangeMeleeAction, node);
                    Cycle(details, 152, new[] { "扇形判定", "圆形判定", "直刺判定" }, p.shape, v => p.shape = v, node);
                    Number(details, "生效时间 s", 177, 0, 1.2f, () => p.activeSeconds, v => p.activeSeconds = v);
                    if (p.shape == 2) Number(details, "直刺半宽", 202, .05f, 3, () => p.radius, v => p.radius = v);
                    if (p.meleeAction == 1) Number(details, "冲刺距离", 228, 0, 1.8f, () => p.dashDistance, v => p.dashDistance = v);
                    if (p.meleeAction == 2) Number(details, "连击段数", 228, 2, 12, () => Mathf.Max(2, p.rounds), v => p.rounds = Mathf.RoundToInt(v));
                }
            }
        }
        if (node.kind == 4) BuildEffectFields(card, node);
        if (node.kind == 5) BuildTriggerFields(card, node);
        BindCanvasCard(card, node);
    }

    private void BuildTriggerFields(RectTransform card, WorkshopNode node)
    {
        WorkshopMove p = node.parameters;
        switch (node.type)
        {
            case WorkshopDesign.EveryN:
                Text costMultiplier = null;
                Number(card, "次数 N", 35, 2f, 8f, () => p.TriggerCount, v =>
                {
                    p.triggerCount = Mathf.RoundToInt(v);
                    if (costMultiplier != null)
                        costMultiplier.text = $"后续效果费用 ×{WorkshopBudget.ConditionalHitCostMultiplier(p.TriggerCount):0.###}";
                });
                TextAt(card, "命中同一目标 N 次触发", 11, 60, NodeWidth - 20, 18, 11, Muted);
                costMultiplier = TextAt(card, $"后续效果费用 ×{WorkshopBudget.ConditionalHitCostMultiplier(p.TriggerCount):0.###}",
                    11, 80, NodeWidth - 20, 18, 11, TriggerColor);
                break;
            case WorkshopDesign.LowTargetHp:
                Number(card, "血量 ≤ %", 35, 10f, 60f, () => p.TriggerHpPercent(WorkshopDesign.LowTargetHp), v => p.triggerParam = v);
                TextAt(card, "目标低于此血量触发", 11, 60, NodeWidth - 20, 18, 11, Muted);
                break;
            case WorkshopDesign.OnHurtN:
                Number(card, "受击 N 次", 35, 2f, 8f, () => p.TriggerCount, v => p.triggerCount = Mathf.RoundToInt(v));
                TextAt(card, "角色被动 · 受击触发", 11, 60, NodeWidth - 20, 18, 11, TriggerColor);
                break;
            case WorkshopDesign.LowSelfHp:
                Number(card, "血量 ≤ %", 35, 15f, 65f, () => p.TriggerHpPercent(WorkshopDesign.LowSelfHp), v => p.triggerParam = v);
                Number(card, "冷却 s", 60, 6f, 25f, () => p.TriggerCooldown, v => p.triggerCooldown = v);
                TextAt(card, "角色被动 · 危急触发", 11, 86, NodeWidth - 20, 18, 11, TriggerColor);
                break;
            case WorkshopDesign.OnDodge:
                TextAt(card, "角色被动 · 闪避后触发", 11, 35, NodeWidth - 20, 18, 11, TriggerColor);
                break;
            case WorkshopDesign.OnShieldBreak:
                TextAt(card, "角色被动 · 破盾触发", 11, 35, NodeWidth - 20, 18, 11, TriggerColor);
                break;
            case WorkshopDesign.OnKill when node.parent == 0:
                TextAt(card, "角色被动 · 击败触发", 11, 35, NodeWidth - 20, 18, 11, TriggerColor);
                break;
        }
    }

    private void ToggleDetails(WorkshopNode node)
    {
        bool open = expanded.Add(node.id);
        if (!open) expanded.Remove(node.id);
        RebuildCard(node);
        if (open)
        {
            float height = HeightFor(node.kind, node.type, true);
            zoomTarget = Mathf.Min(zoomTarget, (CanvasHeight - 96f) / height);
            RevealNode(node, height);
        }
    }

    private void RefreshCard(WorkshopNode node)
    {
        CancelWire();
        RebuildCard(node);
        Changed();
    }

    private void RebuildCard(WorkshopNode node)
    {
        RectTransform old = nodeRects[node.id];
        float previousHeight = old.rect.height;
        Vector2 position = old.anchoredPosition;
        RemoveGraphElement(old);
        BuildNode(node);
        RectTransform card = nodeRects[node.id];
        card.anchoredPosition = position;
        card.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, previousHeight);
        card.GetComponent<CanvasGroup>().alpha = .85f;
        SelectNode(node);
        RefreshNodeBadges();
        RefreshWires();
    }

    private void Choice(RectTransform card, float y, string text, Action change)
        => MakeButton(card, text, 9, y, NodeWidth - 18, 22, () => change(), out _);

    private void Cycle(RectTransform card, float y, string[] labels, int index, Action<int> set, WorkshopNode node)
        => Choice(card, y, labels[index], () => { set((index + 1) % labels.Length); RefreshCard(node); });

    private bool CanHideCatch(WorkshopNode node)
    {
        if (!design.nodes.Exists(child => child.parent == node.id && child.kind == 5 && child.type == WorkshopDesign.Catch)) return true;
        SetMessage("请先断开「回到自己」的连线。");
        return false;
    }

    private void TrackingToggle(RectTransform card, WorkshopNode node)
    {
        var row = Box("追踪", card, 9, 112, NodeWidth - 18, 23, Moss);
        Image box = Box("复选框", row, 7, 4, 16, 16, Edge).GetComponent<Image>();
        Image check = Box("勾选状态", box.transform, 3, 3, 10, 10, Gold).GetComponent<Image>();
        TextAt(row, "追踪", 31, 0, 96, 23, 14, Ink);
        var toggle = row.gameObject.AddComponent<Toggle>();
        toggle.targetGraphic = row.GetComponent<Image>();
        toggle.graphic = check;
        toggle.SetIsOnWithoutNotify(node.parameters.tracking);
        row.GetComponent<Image>().raycastTarget = true;
        toggle.onValueChanged.AddListener(value =>
        {
            if (value == node.parameters.tracking) return;
            if (!value && !CanHideCatch(node)) { toggle.SetIsOnWithoutNotify(true); return; }
            WorkshopMove p = node.parameters;
            p.ChangeProjectileMode(p.flight, value, p.trackingTarget, p.rounds);
            RefreshCard(node);
        });
    }

    private void BuildEffectFields(RectTransform card, WorkshopNode node)
    {
        WorkshopMove p = node.parameters;
        int type = node.type;
        if (type is 7 or 10) return;
        if (type == 17)
        {
            Number(card, "回复 HP", 35, 1f, float.MaxValue,
                () => p.HealAmount, value => p.healAmount = value);
            Number(card, "半径 格", 60, .1f, 30f, () => p.HealRadius, value => p.healRadius = value);
            return;
        }
        if (type is >= 18 and <= 20)
        {
            string parameter = type switch
            {
                18 => "移速提高 %",
                19 => "伤害提高 %",
                _ => "用时缩短 %"
            };
            Number(card, parameter, 35, 1f, type == 20 ? ArenaSupportRules.MaxAttackTimeReduction * 100f : 100f,
                () => p.SupportPercent(type), value => p.supportPercent = value);
            Number(card, "时长 s", 60, .1f, 30f, () => p.SupportSeconds, value => p.supportSeconds = value);
            Number(card, "半径 格", 85, .1f, 30f, () => p.BuffRadius, value => p.buffRadius = value);
            return;
        }
        if (type is 5 or 6)
        {
            Cycle(card, 35, type == 5 ? new[] { "沿触发方向", "反向瞬移" } :
                new[] { "沿命中方向", "反向瞬移", "朝向施法者", "远离施法者" },
                p.moveDirection, v => p.moveDirection = v, node);
            Number(card, "距离 格", 60, .1f, 12f, () => p.moveDistance, v => p.moveDistance = v);
            return;
        }
        if (type == 22)
        {
            Number(card, "固定伤害", 35, 0f, float.MaxValue, () => p.tickDamage, v => p.tickDamage = v);
            Number(card, "攻击增伤 %", 60, 0f, 100f, () => p.markPercent, v => p.markPercent = v);
            Number(card, "时长 s", 85, .001f, 30f, () => p.effectSeconds, v => p.effectSeconds = v);
            return;
        }
        if (type == 25)
        {
            Number(card, "吸血 %", 35, 1f, 100f, () => p.DrainPercent, v => p.drainPercent = v);
            return;
        }
        if (type == 26)
        {
            Number(card, "延迟 s", 35, .5f, 6f, () => p.effectSeconds, v => p.effectSeconds = v);
            Number(card, "返血 %", 60, 0f, 100f, () => p.recallHealPercent, v => p.recallHealPercent = v);
            return;
        }
        if (type == 27)
        {
            Number(card, "血祭 %", 35, 5f, 25f, () => p.PactPercent(27), v => p.pactPercent = v);
            TextAt(card, "魔女契约 · 扣血返点", 11, 60, NodeWidth - 20, 18, 11, PactColor);
            return;
        }
        if (type == 28)
        {
            Number(card, "反噬 s", 35, .8f, 3f, () => p.effectSeconds, v => p.effectSeconds = v);
            TextAt(card, "魔女契约 · 空招受罚", 11, 60, NodeWidth - 20, 18, 11, PactColor);
            return;
        }
        if (type == 29)
        {
            Number(card, "易伤 %", 35, 15f, 60f, () => p.PactPercent(29), v => p.pactPercent = v);
            Number(card, "时长 s", 60, 1.2f, 6f, () => p.effectSeconds, v => p.effectSeconds = v);
            TextAt(card, "魔女契约 · 亮破绽返点", 11, 86, NodeWidth - 20, 18, 11, PactColor);
            return;
        }
        if (type == 30)
        {
            TextAt(card, "魔女契约 · 伤友伤己返点", 11, 34, NodeWidth - 20, 18, 11, PactColor);
            return;
        }
        float y = 35;
        if (type == 16) Add("牵引 格", 0, 12f, () => p.moveDistance, v => p.moveDistance = v);
        else if (type is 3 or 11)
            Add("减速 %", 0, 100f, () => p.slow, v => p.slow = v);
        else if (type is not (21 or 23))
            Add(type switch { 8 or 9 => "护盾量", 1 or 2 or 12 or 13 => "每跳伤害", _ => "伤害" },
                0f, float.MaxValue, () => p.tickDamage, v => p.tickDamage = v);
        if (type is 4 or 24 or >= 11 and <= 16) Add("半径 格", type == 24 ? .1f : .001f, 30f, () => p.radius, v => p.radius = v);
        if (type != 4) Add(type == 24 ? "引爆 s" : "时长 s", type == 24 ? .3f : .001f, type == 24 ? 10f : 30f,
            () => p.effectSeconds, v => p.effectSeconds = v);
        if (type is 1 or 2 or 12 or 13 or 16)
            Add("间隔 s", .001f, 30f, () => p.interval, v => p.interval = v);
        if (type == 15) TextAt(card, $"埋藏 {FormCombatWorld.TrapArmSeconds:0.#}s · 最多 {FormCombatWorld.TrapLimit} 个 · 敌见 {FormCombatWorld.TrapWarningSeconds:0.#}s",
            11, y, NodeWidth - 20, 20, 11, Muted);

        void Add(string title, float min, float max, Func<float> get, Action<float> set)
        {
            Number(card, title, y, min, max, get, set);
            y += 25;
        }
    }

    private void BindCanvasCard(RectTransform card, WorkshopNode node)
    {
        BindCanvasEvents(card.gameObject, node);
        foreach (Selectable control in card.GetComponentsInChildren<Selectable>())
            BindCanvasEvents(control.gameObject, node);
    }

    private void BindCanvasEvents(GameObject target, WorkshopNode node)
    {
        if (!target.TryGetComponent(out EventTrigger events)) events = target.AddComponent<EventTrigger>();
        AddEvent(events, EventTriggerType.Scroll, data => ZoomAt(data.position, data.scrollDelta.y));
        AddEvent(events, EventTriggerType.Drag, data =>
        {
            if (data.button == PointerEventData.InputButton.Middle)
                Pan(data);
        });
        AddEvent(events, EventTriggerType.PointerClick, data =>
        {
            if (node != null && data.button == PointerEventData.InputButton.Right) RemoveNode(node);
        });
    }

    private void Number(RectTransform card, string label, float y, float min, float max, Func<float> get, Action<float> set)
    {
        TextAt(card, label, 10, y, 82, 22, 12, Muted);
        string Format() => get().ToString("0.####", CultureInfo.InvariantCulture);
        InputField field = Field(card, 94, y, 62, 22, 14, Format(), "");
        field.gameObject.name = label + "输入";
        field.contentType = InputField.ContentType.DecimalNumber;
        field.textComponent.alignment = TextAnchor.MiddleCenter;
        field.textComponent.fontSize = 13;
        field.onValueChanged.AddListener(raw =>
        {
            if (!float.TryParse(raw, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out float value)
                || float.IsNaN(value) || float.IsInfinity(value)) return;
            set(Mathf.Clamp(value, min, max));
            Changed();
        });
        field.onEndEdit.AddListener(_ => field.SetTextWithoutNotify(Format()));
    }

    private bool LocalPoint(RectTransform rect, Vector2 screen, out Vector2 local) =>
        RectTransformUtility.ScreenPointToLocalPointInRectangle(rect, screen, UiCamera, out local);

    private Vector2 GraphPoint(Vector2 screen)
    {
        LocalPoint(graph, screen, out Vector2 local);
        return new Vector2(local.x, -local.y);
    }

    private bool Contains(RectTransform rect, Vector2 screen) =>
        RectTransformUtility.RectangleContainsScreenPoint(rect, screen, UiCamera);

    private static Vector2 ClampPosition(Vector2 value) => new(
        Mathf.Clamp(value.x, -WorkshopDesign.CanvasLimit, WorkshopDesign.CanvasLimit),
        Mathf.Clamp(value.y, -WorkshopDesign.CanvasLimit, WorkshopDesign.CanvasLimit));

    private void ZoomAt(Vector2 screen, float scroll)
    {
        if (!LocalPoint(viewport, screen, out Vector2 point)) return;
        float nextZoom = Mathf.Clamp(zoomTarget * Mathf.Pow(1.13f, scroll), MinZoom, MaxZoom);
        if (Teaching && tutorialStep == Lesson.Zoom && !Mathf.Approximately(nextZoom, zoomTarget))
            tutorialZoomed = true;
        viewTarget = point - (point - viewTarget) * (nextZoom / zoomTarget);
        zoomTarget = nextZoom;
    }

    private void BeginCanvasPan(PointerEventData data)
    {
        if (data.button != PointerEventData.InputButton.Left || wireArmed ||
            data.pointerPressRaycast.gameObject != viewport.gameObject)
            return;

        canvasPanning = true;
        viewTarget = graph.anchoredPosition;
    }

    private void Pan(PointerEventData data)
    {
        if (LocalPoint(viewport, data.position, out Vector2 to)
            && LocalPoint(viewport, data.position - data.delta, out Vector2 from))
        {
            Vector2 delta = to - from;
            viewTarget += delta;
            if (Teaching && tutorialStep == Lesson.Pan)
                tutorialPanDistance += delta.magnitude;
        }
    }

    private enum CanvasCursor { Default, Palm, Grab, Pinch }

    private void UpdateCanvasCursor()
    {
        if (!Application.isFocused || GameAudio.SettingsOpen)
        {
            ResetCanvasPan();
            return;
        }
        if (canvasPanning)
        {
            SetCanvasCursor(CanvasCursor.Grab);
            return;
        }

        Vector2 screen = Input.mousePosition;
        GameObject hit = !dragging && Contains(viewport, screen) ? WorkshopHitAt(screen) : null;
        SetCanvasCursor(IsInteractivePort(hit) ? CanvasCursor.Pinch
            : !wireArmed && hit == viewport.gameObject ? CanvasCursor.Palm : CanvasCursor.Default);
    }

    private static bool IsInteractivePort(GameObject hit)
        => hit != null && (hit.name == "输入端口" || hit.name.StartsWith("输出端口", StringComparison.Ordinal))
        && hit.TryGetComponent(out Button button) && button.IsInteractable();

    private GameObject WorkshopHitAt(Vector2 screen)
    {
        var events = EventSystem.current;
        if (events == null) return null;

        if (canvasCursorEvents != events)
        {
            canvasCursorEvents = events;
            canvasCursorPointer = new PointerEventData(events);
        }
        canvasCursorPointer.position = screen;
        events.RaycastAll(canvasCursorPointer, canvasCursorHits);
        GameObject hit = canvasCursorHits.Count > 0 ? canvasCursorHits[0].gameObject : null;
        canvasCursorHits.Clear();
        return hit;
    }

    private void ResetCanvasPan()
    {
        canvasPanning = false;
        SetCanvasCursor(CanvasCursor.Default);
    }

    private void SetCanvasCursor(CanvasCursor next)
    {
        if (canvasCursor == next)
            return;

        canvasCursor = next;
        Texture2D texture = next switch
        {
            CanvasCursor.Palm => palmCursor ??= MakeCursor("Canvas palm", PalmShape),
            CanvasCursor.Grab => grabCursor ??= MakeCursor("Canvas grab", GrabShape),
            CanvasCursor.Pinch => pinchCursor ??= MakeCursor("Port pinch", PinchShape),
            _ => null
        };
        Vector2 hotspot = next == CanvasCursor.Pinch ? new Vector2(9, 14)
            : texture != null ? new Vector2(15, 15) : Vector2.zero;
        Cursor.SetCursor(texture, hotspot, CursorMode.Auto);
    }

    private static readonly string[] PalmShape =
    {
        ".........##",
        "......##.##.##",
        "......##.##.##",
        "......##.##.##.##",
        "......##.##.##.##",
        "......##.##.##.##",
        "......##.##.##.##",
        "......###########",
        "..##..###########",
        ".####.###########",
        "..###############",
        "...##############",
        "....############",
        ".....###########",
        "......#########",
        ".......########",
        ".......#######",
        ".......#######"
    };

    private static readonly string[] GrabShape =
    {
        ".......##.##",
        "....##.##.##.##",
        "....###########",
        "....###########",
        "....############",
        "..##############",
        ".#####..########",
        ".####....#######",
        "..##############",
        "...#############",
        "....###########",
        ".....##########",
        "......########",
        "......########",
        "......########"
    };

    private static readonly string[] PinchShape =
    {
        "...........###",
        ".......###.####",
        "..#####.########",
        ".########.######",
        "..####.....######",
        "..........#######",
        "...##....########",
        "..####..#########",
        "...##############",
        "....#############",
        ".....###########",
        "......##########",
        ".......########",
        ".......########"
    };

    private static Texture2D MakeCursor(string label, string[] shape)
    {
        const int size = 32;
        const int left = 6;
        int top = (size - shape.Length) / 2;
        var pixels = new Color32[size * size];
        var ink = new Color32(18, 26, 45, 255);
        var paper = new Color32(238, 244, 255, 255);
        bool Filled(int x, int y) => (uint)y < (uint)shape.Length && (uint)x < (uint)shape[y].Length && shape[y][x] == '#';

        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            int column = x - left, row = y - top;
            int index = (size - 1 - y) * size + x;
            if (Filled(column, row))
                pixels[index] = paper;
            else if (Filled(column - 1, row) || Filled(column + 1, row) ||
                Filled(column, row - 1) || Filled(column, row + 1))
                pixels[index] = ink;
        }

        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            name = label,
            filterMode = FilterMode.Point
        };
        texture.SetPixels32(pixels);
        texture.Apply();
        return texture;
    }

    private void FitGraph()
    {
        if (nodeRects.Count == 0) return;
        float width = showPreview ? WithPreview : FullCanvas;
        Vector2 min = new(design.rootX, design.rootY), max = min + new Vector2(NodeWidth, RootHeight);
        foreach (WorkshopNode node in design.nodes)
        {
            Vector2 position = new(node.x, node.y);
            min = Vector2.Min(min, position);
            max = Vector2.Max(max, position + new Vector2(NodeWidth + 34, nodeRects[node.id].rect.height));
        }
        Vector2 span = max - min, center = (min + max) * .5f;
        zoomTarget = Mathf.Clamp(Mathf.Min((width - 68) / span.x, (CanvasHeight - 62) / span.y), MinZoom, 1.15f);
        viewTarget = new Vector2(width / 2 - center.x * zoomTarget, -CanvasHeight / 2 + center.y * zoomTarget);
    }

    private void RevealNode(WorkshopNode node, float height)
    {
        const float inset = 48;
        float width = showPreview ? WithPreview : FullCanvas;
        Vector2 origin = viewTarget + new Vector2(node.x, -node.y) * zoomTarget;
        float right = origin.x + NodeWidth * zoomTarget, bottom = origin.y - height * zoomTarget;
        if (right > width - inset) viewTarget.x -= right - (width - inset);
        if (origin.x < inset) viewTarget.x += inset - origin.x;
        if (bottom < -CanvasHeight + inset) viewTarget.y += -CanvasHeight + inset - bottom;
        if (origin.y > -inset) viewTarget.y -= origin.y + inset;
    }

    private void AnimateGraph()
    {
        float ease = Ease(20);
        paletteFade.alpha = Mathf.Lerp(paletteFade.alpha, 1, ease);
        viewport.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal,
            Mathf.Lerp(viewport.rect.width, showPreview ? WithPreview : FullCanvas, ease));
        previewFade.alpha = Mathf.Lerp(previewFade.alpha, showPreview ? 1f : 0f, ease);
        previewPanel.anchoredPosition = new Vector2(Width - 272 + (1 - previewFade.alpha) * 28, -CanvasY);
        if (!showPreview && previewFade.alpha < .015f) previewPanel.gameObject.SetActive(false);
        graph.anchoredPosition = canvasPanning ? viewTarget : Vector2.Lerp(graph.anchoredPosition, viewTarget, ease);
        graph.localScale = Vector3.one * Mathf.Lerp(graph.localScale.x, zoomTarget, ease);
        float step = 16 * graph.localScale.x;
        Vector2 offset = graph.anchoredPosition;
        dots.uvRect = new Rect(Mathf.Repeat(-offset.x / step, 1), Mathf.Repeat((offset.y - CanvasHeight) / step, 1),
            viewport.rect.width / step, CanvasHeight / step);
        AnimateCard(0, design.rootX, design.rootY, RootHeight, Gold, ease);
        foreach (WorkshopNode node in design.nodes)
            AnimateCard(node.id, node.x, node.y, HeightFor(node.kind, node.type, expanded.Contains(node.id), node.parent == 0), NodeColor(node.kind, node.type), ease);
        RefreshWires();
    }

    private void AnimateCard(int id, float x, float y, float height, Color accent, float ease)
    {
        RectTransform card = nodeRects[id];
        card.anchoredPosition = Vector2.Lerp(card.anchoredPosition, new Vector2(x, -y), Mathf.Min(1, ease * 1.55f));
        if (Mathf.Abs(card.rect.height - height) > .03f)
        {
            float animatedHeight = Mathf.Lerp(card.rect.height, height, ease);
            card.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, animatedHeight);
        }
        var opacity = card.GetComponent<CanvasGroup>();
        opacity.alpha = Mathf.Lerp(opacity.alpha, 1, ease);
        var outline = card.GetComponent<Outline>();
        accent = id == (selectedNode?.id ?? 0) ? Color.Lerp(Edge, accent, .72f) : Edge;
        if (nodeArrival.TryGetValue(id, out float arrived))
        {
            float age = Time.unscaledTime - arrived;
            if (age > .42f) nodeArrival.Remove(id);
            else accent = Color.Lerp(accent, Gold, Mathf.Clamp01(1 - age / .42f));
        }
        outline.effectColor = Color.Lerp(outline.effectColor, accent, ease);
    }

    private static float PortY(int trigger) => trigger == 1 ? 44 : 16;

    private void Port(RectTransform card, WorkshopNode node, bool output, int trigger = 0)
    {
        int id = node?.id ?? 0;
        float x = output ? NodeWidth - 5 : -5;
        float y = PortY(trigger);
        MakeButton(card, "", x, y - 5, 10, 10, () =>
        {
            if (output) ArmWire(node, trigger);
            else if (wireArmed) Connect(ArmedPort, node);
            else SelectNode(node);
        }, out var port);
        port.gameObject.name = output ? "输出端口" + trigger : "输入端口";
        Color portColor = output && node == null && trigger == 1 ? TriggerColor : NodeColor(node?.kind ?? 0, node?.type ?? 0);
        port.GetComponent<Image>().color = output ? portColor : Color.Lerp(portColor, Ink, .30f);
        if (!output) return;
        if (node == null)
            TextAt(card, trigger == 1 ? "被动触发" : "主动按键", x + 13, y - 8, 60, 16, 11, trigger == 1 ? TriggerColor : Muted);
        else if (node.kind == 3)
            TextAt(card, "效果条件", x + 13, y - 8, 60, 16, 11, TriggerColor);
        else if (node.kind == 5)
            TextAt(card, "效果", x + 13, y - 8, 48, 16, 11, EffectColor);
        var events = port.gameObject.AddComponent<EventTrigger>();
        AddEvent(events, EventTriggerType.BeginDrag, data =>
        {
            if (data.button == PointerEventData.InputButton.Left) ArmWire(node, trigger);
        });
        // Handle Drag to keep the port as the UGUI drag target.
        AddEvent(events, EventTriggerType.Drag, _ => { });
        AddEvent(events, EventTriggerType.EndDrag, data =>
        {
            if (!wireArmed || data.button != PointerEventData.InputButton.Left) return;
            FinishWireDrop(id, data.position);
        });
    }

    private void FinishWireDrop(int source, Vector2 screen)
    {
        if (!Contains(viewport, screen)) { DismissWire(); return; }
        int hit = -1, front = -1;
        foreach (var pair in nodeRects)
        {
            int order = pair.Value.GetSiblingIndex();
            if (order <= front || !Contains(pair.Value, screen)) continue;
            hit = pair.Key;
            front = order;
        }
        if (hit > 0 && hit != source)
            Connect(source, design.FindNode(hit));
        else if (hit >= 0)
            DismissWire();
        else
            ShowWireMenu(source, screen);
    }

    private void ShowWireMenu(int source, Vector2 screen)
    {
        int port = wireEvent;
        int kind = ChildKind(wireSource, port);
        var types = new List<int>();
        foreach (int type in NodeTypes(kind, wireSource))
            if (design.ConnectionIssue(source, NewNode(kind, type)) == null) types.Add(type);
        if (design.nodes.Count >= WorkshopDesign.MaxNodes || types.Count == 0)
        {
            DismissWire();
            SetMessage(design.nodes.Count >= WorkshopDesign.MaxNodes ? "节点已达上限" : "这个端口没有可添加的节点");
            return;
        }

        wireDrop = GraphPoint(screen);
        LocalPoint(viewport, screen, out Vector2 point);
        const float colWidth = 140f, row = 31f, padding = 6f;

        if (kind == 4 && types.Count > 6)
        {
            var categories = new List<int> { EffectCategoryAll };
            for (int cat = 1; cat < EffectCategoryNames.Length; cat++)
                if (types.Exists(t => EffectCategory(t) == cat)) categories.Add(cat);
            wireMenuCategory = categories.Count > 1 ? categories[1] : EffectCategoryAll;
            float width = 2f * colWidth + 4f + padding * 2f;
            const float headerHeight = 64f;
            float initialHeight = headerHeight + 5f * row + padding;
            float x = point.x + 8 + width <= viewport.rect.width ? point.x + 8 : point.x - width - 8;
            x = Mathf.Clamp(x, 2, viewport.rect.width - width - 2);
            float y = Mathf.Clamp(-point.y + 3, 2, viewport.rect.height - initialHeight - 2);
            wireMenuOffset = new Vector2(x, -y) - point;
            wireMenuSlide = 4f;
            wireMenu = Box("连接新节点", viewport, x + wireMenuSlide, y, width, initialHeight, Panel);
            Frame(wireMenu, Edge);
            wireMenu.GetComponent<Image>().raycastTarget = true;
            wireMenuFade = wireMenu.gameObject.AddComponent<CanvasGroup>();
            wireMenuFade.alpha = .55f;
            Box("节点分类色", wireMenu, 0, 0, width, 2, EffectColor);

            var searchField = Field(wireMenu, padding, 7, width - padding * 2f, 23, 16, "", "搜索模块（如 炸/盾/控）");
            searchField.textComponent.fontSize = 12;
            ((Text)searchField.placeholder).fontSize = 12;

            var tabButtons = new List<(int Cat, Image Bg, Text Label)>();
            float tabGap = 3f;
            float tabW = (width - padding * 2f - tabGap * (categories.Count - 1)) / categories.Count;
            void RefreshWireEffectList()
            {
                HideTooltip();
                string query = searchField.text;
                bool searching = !string.IsNullOrWhiteSpace(query);
                foreach (var tab in tabButtons)
                {
                    bool active = searching ? tab.Cat == EffectCategoryAll : tab.Cat == wireMenuCategory;
                    Color catColor = EffectCategoryColor(tab.Cat);
                    tab.Bg.color = active ? Color.Lerp(NodeSurface, catColor, .62f) : Color.Lerp(Wood, catColor, .16f);
                    tab.Label.color = active ? Ink : Muted;
                    tab.Label.fontStyle = active ? FontStyle.Bold : FontStyle.Normal;
                }
                if (wireMenuItems != null) RemoveGraphElement(wireMenuItems);
                var filtered = types.Where(t => searching
                    ? MatchesSearch(4, t, query)
                    : wireMenuCategory == EffectCategoryAll || EffectCategory(t) == wireMenuCategory).ToList();
                int cols = filtered.Count > 6 ? 2 : 1;
                int rowsCount = Math.Max(1, (filtered.Count + cols - 1) / cols);
                float bodyH = rowsCount * row + padding;
                wireMenuItems = Box("模块列表", wireMenu, 0, headerHeight, width, bodyH);
                float totalH = headerHeight + bodyH;
                wireMenu.sizeDelta = new Vector2(width, totalH);
                float menuY = Mathf.Clamp(-point.y + 3, 2, Math.Max(2f, viewport.rect.height - totalH - 2));
                wireMenuOffset = new Vector2(x, -menuY) - point;
                if (filtered.Count == 0)
                {
                    var empty = TextAt(wireMenuItems, "没有匹配的模块", padding, 4, width - padding * 2f, 24, 12, Muted);
                    empty.alignment = TextAnchor.MiddleCenter;
                    return;
                }
                float btnW = cols == 1 ? width - padding * 2f : colWidth;
                for (int i = 0; i < filtered.Count; i++)
                {
                    int type = filtered[i];
                    int col = cols == 1 ? 0 : i / rowsCount;
                    int r = cols == 1 ? i : i % rowsCount;
                    MakeButton(wireMenuItems, NodeName(4, type), padding + col * (colWidth + 4f), r * row, btnW, row - 3f,
                        () => AddNode(4, type, wireDrop - new Vector2(0, PortY(0)), source), out var menuButton);
                    menuButton.GetComponent<Image>().color = Color.Lerp(NodeSurface, NodeColor(4, type), .34f);
                    AttachModuleTooltip(menuButton.gameObject, (RectTransform)menuButton.transform, 4, type);
                }
            }

            for (int i = 0; i < categories.Count; i++)
            {
                int cat = categories[i];
                var tabLabel = MakeButton(wireMenu, EffectCategoryNames[cat], padding + i * (tabW + tabGap), 35, tabW, 22, () =>
                {
                    wireMenuCategory = cat;
                    if (!string.IsNullOrEmpty(searchField.text)) searchField.SetTextWithoutNotify("");
                    RefreshWireEffectList();
                }, out var tabBtn);
                tabLabel.fontSize = 11;
                tabButtons.Add((cat, tabBtn.GetComponent<Image>(), tabLabel));
            }
            searchField.onValueChanged.AddListener(_ => RefreshWireEffectList());
            RefreshWireEffectList();
            return;
        }

        if (kind == 5 && wireSource != null)
        {
            var basic = types.Where(t => t < WorkshopDesign.EveryN).ToList();
            var conditional = types.Where(t => t >= WorkshopDesign.EveryN).ToList();
            if (basic.Count > 0 && conditional.Count > 0)
            {
                int rowsCount = Math.Max(basic.Count, conditional.Count);
                float width = 2f * colWidth + 4f + padding * 2f;
                float height = 22f + rowsCount * row + padding * 2f;
                float x = point.x + 8 + width <= viewport.rect.width ? point.x + 8 : point.x - width - 8;
                x = Mathf.Clamp(x, 2, viewport.rect.width - width - 2);
                float y = Mathf.Clamp(-point.y + 3, 2, viewport.rect.height - height - 2);
                wireMenuOffset = new Vector2(x, -y) - point;
                wireMenuSlide = 4f;
                wireMenu = Box("连接新节点", viewport, x + wireMenuSlide, y, width, height, Panel);
                Frame(wireMenu, Edge);
                wireMenu.GetComponent<Image>().raycastTarget = true;
                wireMenuFade = wireMenu.gameObject.AddComponent<CanvasGroup>();
                wireMenuFade.alpha = .55f;
                Box("节点分类色", wireMenu, 0, 0, width, 2, TriggerColor);
                var h1 = TextAt(wireMenu, "基础触发", padding + 2, 5, colWidth, 18, 11, TriggerColor);
                h1.fontStyle = FontStyle.Bold;
                var h2 = TextAt(wireMenu, "条件触发", padding + colWidth + 6, 5, colWidth, 18, 11, ModuleAccent(5, WorkshopDesign.EveryN));
                h2.fontStyle = FontStyle.Bold;
                wireMenuItems = Box("模块列表", wireMenu, 0, 24, width, rowsCount * row + padding);
                for (int i = 0; i < basic.Count; i++)
                {
                    int type = basic[i];
                    MakeButton(wireMenuItems, NodeName(5, type), padding, i * row, colWidth, row - 3f,
                        () => AddNode(5, type, wireDrop - new Vector2(0, PortY(0)), source), out var menuButton);
                    menuButton.GetComponent<Image>().color = Color.Lerp(NodeSurface, NodeColor(5, type), .28f);
                    AttachModuleTooltip(menuButton.gameObject, (RectTransform)menuButton.transform, 5, type);
                }
                for (int i = 0; i < conditional.Count; i++)
                {
                    int type = conditional[i];
                    MakeButton(wireMenuItems, NodeName(5, type), padding + colWidth + 4f, i * row, colWidth, row - 3f,
                        () => AddNode(5, type, wireDrop - new Vector2(0, PortY(0)), source), out var menuButton);
                    menuButton.GetComponent<Image>().color = Color.Lerp(NodeSurface, NodeColor(5, type), .34f);
                    AttachModuleTooltip(menuButton.gameObject, (RectTransform)menuButton.transform, 5, type);
                }
                return;
            }
        }

        int columns = types.Count > 10 ? 2 : 1;
        int rows = (types.Count + columns - 1) / columns;
        float defaultWidth = columns * colWidth + (columns - 1) * 4f + padding * 2f;
        float defaultHeight = rows * row + padding * 2f;
        float dx = point.x + 8 + defaultWidth <= viewport.rect.width ? point.x + 8 : point.x - defaultWidth - 8;
        dx = Mathf.Clamp(dx, 2, viewport.rect.width - defaultWidth - 2);
        float dy = Mathf.Clamp(-point.y + 3, 2, viewport.rect.height - defaultHeight - 2);
        wireMenuOffset = new Vector2(dx, -dy) - point;
        wireMenuSlide = 4f;
        wireMenu = Box("连接新节点", viewport, dx + wireMenuSlide, dy, defaultWidth, defaultHeight, Panel);
        Frame(wireMenu, Edge);
        wireMenu.GetComponent<Image>().raycastTarget = true;
        wireMenuFade = wireMenu.gameObject.AddComponent<CanvasGroup>();
        wireMenuFade.alpha = .55f;
        Box("节点分类色", wireMenu, 0, 0, defaultWidth, 2, NodeColor(kind));
        wireMenuItems = Box("模块列表", wireMenu, 0, 0, defaultWidth, defaultHeight);
        for (int i = 0; i < types.Count; i++)
        {
            int type = types[i];
            int col = i / rows, r = i % rows;
            MakeButton(wireMenuItems, NodeName(kind, type), padding + col * (colWidth + 4f), padding + r * row, colWidth, row - 3f,
                () => AddNode(kind, type, wireDrop - new Vector2(0, PortY(0)), source), out var menuButton);
            menuButton.GetComponent<Image>().color = Color.Lerp(NodeSurface, NodeColor(kind, type), .32f);
            AttachModuleTooltip(menuButton.gameObject, (RectTransform)menuButton.transform, kind, type);
        }
    }

    private void UpdateWirePreview()
    {
        if (!wireArmed || temporaryWire == null) return;
        if (wireMenu != null)
        {
            if (Input.GetMouseButtonDown(1) || Input.GetMouseButtonDown(0) && !Contains(wireMenu, Input.mousePosition))
            {
                DismissWire();
                return;
            }
            float ease = Ease(24);
            wireMenuSlide = Mathf.Lerp(wireMenuSlide, 0f, ease);
            Vector2 endpoint = graph.anchoredPosition + new Vector2(wireDrop.x, -wireDrop.y) * graph.localScale.x;
            wireMenu.anchoredPosition = endpoint + wireMenuOffset + Vector2.right * wireMenuSlide;
            wireMenuFade.alpha = Mathf.Lerp(wireMenuFade.alpha, 1, ease);
        }
        DrawWire(temporaryWire, PortPoint(ArmedPort, true, wireEvent), wireMenu != null ? wireDrop : GraphPoint(Input.mousePosition));
    }

    internal bool DismissWireMenu()
    {
        if (wireMenu == null) return false;
        DismissWire();
        return true;
    }

    private void DismissWire()
    {
        WorkshopNode source = wireSource;
        CancelWire();
        SelectNode(source);
    }

    private void ArmWire(WorkshopNode node, int trigger)
    {
        CancelWire();
        wireArmed = true;
        wireSource = node;
        wireEvent = trigger;
        SelectNode(node);
        temporaryWire = CreateWire("预接线");
        temporaryWire.Pulse();
    }

    private void Connect(int source, WorkshopNode target)
    {
        CancelWire();
        string issue = design.Connect(source, target);
        if (issue != null)
        {
            SetMessage(issue);
            return;
        }
        if (target.kind == 5) RebuildCard(target);
        else SelectNode(target);
        RefreshWires();
        links[target.id].Pulse();
        Changed();
    }

    private void CancelWire()
    {
        wireArmed = false;
        wireSource = null;
        HideTooltip();
        if (wireMenu != null)
        {
            RemoveGraphElement(wireMenu);
            wireMenu = null;
            wireMenuItems = null;
        }
        if (temporaryWire == null) return;
        temporaryWire.gameObject.SetActive(false);
        Destroy(temporaryWire.gameObject);
        temporaryWire = null;
    }

    private void RemoveNode(WorkshopNode node)
    {
        if (!design.nodes.Remove(node)) return;
        if (Teaching && tutorialStep == Lesson.DeletePoison && node.id == tutorialPoisonTarget)
            tutorialPoisonDeleted = true;
        foreach (WorkshopNode child in design.nodes)
            if (child.parent == node.id) child.parent = -1;
        RectTransform card = nodeRects[node.id];
        nodeRects.Remove(node.id);
        nodeBadges.Remove(node.id);
        if (links.Remove(node.id, out WorkshopWire incoming)) DismissWire(incoming);
        nodeArrival.Remove(node.id);
        expanded.Remove(node.id);
        var fragments = Box("节点消散", graph, card.anchoredPosition.x, -card.anchoredPosition.y,
            card.rect.width, card.rect.height).gameObject.AddComponent<WorkshopNodeFragments>();
        fragments.Play(card.rect.size, NodeSurface, NodeColor(node.kind, node.type), node.id);
        RemoveGraphElement(card);
        CancelWire();
        SelectNode(null);
        RefreshWires();
        Changed();
    }

    private void RemoveGraphElement(RectTransform element)
    {
        EventSystem events = EventSystem.current;
        GameObject selected = events != null ? events.currentSelectedGameObject : null;
        if (selected != null && (selected == element.gameObject || selected.transform.IsChildOf(element)))
            events.SetSelectedGameObject(null);
        element.gameObject.SetActive(false);
        Destroy(element.gameObject);
    }

    private void DisconnectNode()
    {
        if (selectedNode == null || selectedNode.parent < 0) return;
        selectedNode.parent = -1;
        CancelWire();
        RefreshWires();
        Changed();
    }

    private void DismissWire(WorkshopWire wire)
    {
        if (wire != null) StartCoroutine(FadeRemoval(wire.rectTransform, wire.gameObject.AddComponent<CanvasGroup>()));
    }

    private System.Collections.IEnumerator FadeRemoval(RectTransform card, CanvasGroup opacity)
    {
        float started = Time.unscaledTime;
        Vector2 origin = card.anchoredPosition;
        while (card != null && Time.unscaledTime - started < .16f)
        {
            float progress = (Time.unscaledTime - started) / .16f;
            opacity.alpha = 1 - Mathf.SmoothStep(0, 1, progress);
            card.anchoredPosition = origin + Vector2.up * (1 - opacity.alpha) * 10;
            yield return null;
        }
        if (card != null) Destroy(card.gameObject);
    }

    private Vector2 PortPoint(int id, bool output, int trigger = 0)
    {
        RectTransform card = nodeRects[id];
        return new Vector2(card.anchoredPosition.x + (output ? NodeWidth : 0), -card.anchoredPosition.y + PortY(trigger));
    }

    private WorkshopWire CreateWire(string name)
    {
        var wire = Box(name, wires, 0, 0, 0, 0).gameObject.AddComponent<WorkshopWire>();
        wire.raycastTarget = false;
        return wire;
    }

    private void RefreshWires()
    {
        foreach (WorkshopNode node in design.nodes)
        {
            if (node.parent < 0)
            {
                if (links.Remove(node.id, out WorkshopWire obsolete)) DismissWire(obsolete);
                continue;
            }
            if (!links.TryGetValue(node.id, out WorkshopWire wire))
            {
                links[node.id] = wire = CreateWire("连线");
                wire.Pulse();
            }
            int trigger = node.parent == 0 && node.kind == 5 ? 1 : 0;
            bool selected = selectedNode?.id == node.id || (selectedNode?.id ?? 0) == node.parent;
            Color tint = NodeColor(node.kind, node.type);
            wire.Set(PortPoint(node.parent, true, trigger), PortPoint(node.id, false),
                selected ? tint : Color.Lerp(Edge, tint, .70f), selected);
        }
    }

    private static void DrawWire(WorkshopWire wire, Vector2 start, Vector2 end) => wire.Set(start, end, Gold, true);

    private static void AddEvent(EventTrigger events, EventTriggerType type, Action<PointerEventData> callback)
    {
        var entry = new EventTrigger.Entry { eventID = type };
        entry.callback.AddListener(data => callback((PointerEventData)data));
        events.triggers.Add(entry);
    }
}
