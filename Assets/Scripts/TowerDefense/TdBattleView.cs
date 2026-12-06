using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
using Object = UnityEngine.Object;

internal sealed partial class TdBattleView : IDisposable
{
    internal readonly ITdBoardMap Map;
    private readonly FormAtlas Fox;
    private readonly Dictionary<string, FormAtlas> starterArt = new();
    internal static readonly Color Gold = new Color32(255, 211, 88, 255);
    private static readonly Color[] Teams = { new Color32(94, 204, 226, 255), new Color32(249, 137, 100, 255),
                                              new Color32(164, 222, 121, 255), new Color32(196, 152, 247, 255) };
    internal static Color TeamColor(int team) => Teams[Mathf.Clamp(team - 1, 0, 3)];

    private readonly TdMatchManager match;
    private readonly Camera camera;
    private readonly Color originalBackground;
    private readonly CameraClearFlags originalClearFlags;
    private readonly PlayfieldCamera framing;
    private readonly Transform root;
    private readonly Font font;
    private readonly Canvas canvas;
    private readonly RectTransform towerLabels;
    private readonly Material material, flash, territory;
    private readonly Sprite solid;
    private readonly List<Mesh> meshes = new();
    private readonly FormEffectsView effects;
    private readonly Base[] bases;
    private readonly Dictionary<uint, Unit> units = new();
    private readonly List<uint> removed = new();
    private readonly List<(TextMesh Label, Vector3 Origin, float Start)> numbers = new();
    private readonly Dictionary<uint, double> deaths = new();
    private readonly LineRenderer hover, range;
    private const float UnitSpY = .98f, UnitHpY = 1.24f, ReadyBadgeY = 1.83f;
    private bool disposed;
    private TdBattleFrame frame;
    private double sampled;
    private double Now => (frame?.Time ?? 0) + Math.Min(match.Round.Phase == TdMatchPhase.Results ? TdMatchManager.ResultSeconds : .15,
                                                        Time.unscaledTimeAsDouble - sampled);

    private sealed class Base
    {
        internal Transform Root;
        internal MeshRenderer Tower, Altar;
        internal int RuneStart, RuneCount;
        internal SpriteRenderer Core;
        internal RectTransform Label;
        internal Text Name, Health;
        internal Image Fill;
        internal float LastMax;
        internal string LastName;
        internal Color Tint;
        internal float LastHp = -1, Flash;
        internal bool Ruined;
    }

    private sealed class Unit
    {
        internal Transform Root;
        internal SpriteRenderer Body, Hp, Sp;
        internal LineRenderer Ring;
        internal TextMesh Badge;
        internal GroundShadow Shadow;
        internal Material Normal;
        internal Vector2 From, To;
        internal TdUnitNetState Row;
        internal FormAttack Attack;
        internal double AttackTime = -10, Burst = -10;
        internal int AttackFacing;
        internal float Flash;
        internal bool Moving;
        internal double Seen;
    }

    private uint hoveredReady;

    internal void SetHoveredReady(uint unitId) => hoveredReady = unitId;

    internal TdBattleView(TdMatchManager match, ITdBoardMap map, Camera camera, Canvas canvas)
    {
        this.match = match;
        Map = map;
        this.camera = camera;
        this.canvas = canvas;
        if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            return;
        font = canvas.GetComponent<HudLanguage>()?.ChineseFont ?? Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        towerLabels = FormBrowser.Rect("塔顶耐久", canvas.transform, Vector2.zero, Vector2.zero);
        towerLabels.anchorMin = Vector2.zero;
        towerLabels.anchorMax = Vector2.one;
        towerLabels.offsetMin = towerLabels.offsetMax = Vector2.zero;
        // Keep chat, the design shelf and the battle controls in front of world markers.
        towerLabels.SetAsFirstSibling();
        originalBackground = camera.backgroundColor;
        originalClearFlags = camera.clearFlags;
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.backgroundColor = new Color32(22, 34, 46, 255);
        root = new GameObject("塔防战场").transform;
        root.SetParent(match.transform, false);
        material = new Material(Shader.Find("Sprites/Default")) { mainTexture = Texture2D.whiteTexture };
        var flashShader = Resources.Load<Shader>("TrialHitFlash");
        flash = flashShader != null ? new Material(flashShader) : material;
        territory = new Material(material);
        var white = Texture2D.whiteTexture;
        solid = Sprite.Create(white, new Rect(0, 0, white.width, white.height), Vector2.one * .5f, white.width);
        Fox = new FormAtlas("基础小狐狸", Resources.Load<TextAsset>("DefaultForms/Fox").bytes);
        BuildBoard();
        bases = new Base[Map.PlayerCount];
        var runes = new MapGeometry();
        for (int slot = 0; slot < bases.Length; slot++)
            bases[slot] = BuildBase(slot, runes);
        runeMaterial = new Material(material);
        var ringRenderer = MeshPart(root, "祭坛符环", runes, -40, runeMaterial);
        runeMesh = ringRenderer.GetComponent<MeshFilter>().sharedMesh;
        runeColors = runeMesh.colors32;
        hover = Line(root, "部署位置", .075f, 4);
        range = Line(root, "攻击范围", .045f, 3);
        effects = new FormEffectsView(root, FindActor);
        framing = camera.GetComponent<PlayfieldCamera>();
        framing?.SetStaticBounds(Map.WorldBounds, .88f, .65f, Map.Boundary);
        if (framing != null) framing.FramingUpdated += ProjectTowerLabels;
        ProjectTowerLabels();
    }

    private Transform Child(Transform parent, string name)
    {
        var t = new GameObject(name).transform;
        t.SetParent(parent, false);
        return t;
    }

    private MeshRenderer MeshPart(Transform parent, string name, MapGeometry geometry, int order, Material paint = null)
    {
        return MeshPart(parent, name, geometry.Build(name), order, paint);
    }

    private MeshRenderer MeshPart(Transform parent, string name, Mesh mesh, int order, Material paint)
    {
        var obj = Child(parent, name).gameObject;
        meshes.Add(mesh);
        obj.AddComponent<MeshFilter>().sharedMesh = mesh;
        var renderer = obj.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = paint ?? material;
        renderer.sortingOrder = order;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        return renderer;
    }

    internal FormAtlas CardArt(int slot, int index)
    {
        var custom = match.DeckAtlas(slot, index);
        if (custom != null) return custom;
        var starter = match.StarterAt(slot, index);
        if (starter == null) return Fox;
        if (starterArt.TryGetValue(starter.role, out var atlas)) return atlas;
        if (Fox == null) return null;
        atlas = CreateStarterArt(starter, Fox);
        starterArt.Add(starter.role, atlas);
        return atlas;
    }

    internal static FormAtlas CreateStarterArt(FormCombat starter, FormAtlas fox)
    {
        Color accent = starter.role switch {
            "vanguard" => new Color32(123, 204, 111, 255), "sniper" => new Color32(112, 195, 239, 255),
            "medic" => new Color32(254, 206, 92, 255), _ => new Color32(175, 152, 201, 255)
        };
        var pixels = fox.Texture.GetPixels32();
        for (int i = 0; i < pixels.Length; i++)
        {
            Color original = pixels[i];
            if (pixels[i].a == 0) continue;
            float light = original.grayscale;
            Color tinted = light < .5f ? Color.Lerp(Color.black, accent, light * 2)
                                       : Color.Lerp(accent, Color.white, (light - .5f) * 1.5f);
            tinted.a = original.a;
            pixels[i] = tinted;
        }
        // Keep the atlas PNG and its content ID consistent with the rendered pixels.
        var texture = new Texture2D(fox.Texture.width, fox.Texture.height, TextureFormat.RGBA32, false);
        try
        {
            texture.SetPixels32(pixels);
            texture.Apply(false, false);
            return new FormAtlas(starter.tdCard.name, texture.EncodeToPNG());
        }
        finally { FormAtlas.DestroyOwned(texture); }
    }

    private static void Face(MapGeometry g, ReadOnlySpan<Vector2> p, float height, Color color)
    {
        var z = Vector3.back * height;
        for (int i = 1; i < p.Length - 1; i++)
            g.Triangle((Vector3)p[0] + z, (Vector3)p[i] + z, (Vector3)p[i + 1] + z, color);
    }

    private static void Edge(MapGeometry g, Vector2 a, Vector2 b, float width, float height, Color color)
    {
        Vector3 n = Vector2.Perpendicular(b - a).normalized * (width * .5f);
        Vector3 p = (Vector3)a + Vector3.back * height, q = (Vector3)b + Vector3.back * height;
        g.Quad(p - n, p + n, q + n, q - n, color);
    }

    private SpriteRenderer SpritePart(Transform parent, string name, int order, Color color)
    {
        var s = Child(parent, name).gameObject.AddComponent<SpriteRenderer>();
        s.sprite = solid;
        s.sortingOrder = order;
        s.color = color;
        return s;
    }

    private LineRenderer Line(Transform parent, string name, float width, int order)
    {
        var l = Child(parent, name).gameObject.AddComponent<LineRenderer>();
        l.sharedMaterial = material;
        l.loop = true;
        l.useWorldSpace = false;
        l.widthMultiplier = width;
        l.sortingOrder = order;
        l.enabled = false;
        return l;
    }

    private static void Circle(LineRenderer line, float radius, Color tint)
    {
        line.enabled = true;
        line.startColor = line.endColor = tint;
        line.positionCount = 48;
        for (int i = 0; i < 48; i++)
        {
            float a = i * Mathf.PI / 24;
            line.SetPosition(i, new Vector3(Mathf.Cos(a) * radius, Mathf.Sin(a) * radius, -.04f));
        }
    }

    private TextMesh Label(Transform parent, string name, float size, Color color)
    {
        var t = Child(parent, name).gameObject.AddComponent<TextMesh>();
        t.font = font;
        t.fontSize = 48;
        t.characterSize = size;
        t.anchor = TextAnchor.MiddleCenter;
        t.color = color;
        var renderer = t.GetComponent<MeshRenderer>();
        renderer.sharedMaterial = font.material;
        renderer.sortingOrder = 14;
        return t;
    }

    private Base BuildBase(int slot, MapGeometry runes)
    {
        var b = new Base { Root = Child(root, "基地 " + slot) };
        b.Root.position = Map.BaseWorldPosition(slot);
        Color tint = TeamColor(Map.TeamForSlot(slot));
        var stone = new MapGeometry();
        Span<Vector2> footprint = stackalloc Vector2[8];
        RegularPolygon(footprint, Vector2.zero, 1.12f);
        Prism(stone, footprint, 0, .24f, Stone);
        RegularPolygon(footprint, Vector2.zero, .84f);
        Prism(stone, footprint, .24f, .50f, new Color32(125, 146, 155, 255));
        b.Altar = MeshPart(b.Root, "八角祭坛", stone, -1);
        b.RuneStart = runes.VertexCount;
        AltarRunes(runes, b.Root.position, tint);
        b.RuneCount = runes.VertexCount - b.RuneStart;
        var geo = new MapGeometry();
        var polygon = new Vector2[6];
        for (int i = 0; i < 6; i++)
            polygon[i] = new Vector2(Mathf.Cos(i * Mathf.PI / 3), Mathf.Sin(i * Mathf.PI / 3)) * .68f;
        Prism(geo, polygon, .50f, 1.25f, tint, cap: false);
        Vector3 tip = Vector3.back * 2.05f;
        for (int i = 0; i < 6; i++)
        {
            Vector3 a = (Vector3)polygon[i] + Vector3.back * 1.25f;
            Vector3 next = (Vector3)polygon[(i + 1) % 6] + Vector3.back * 1.25f;
            Vector3 outward = Vector3.Cross(tip - a, next - a);
            if (Vector3.Dot(outward, camera.transform.forward) < 0)
                geo.Triangle(a, tip, next, Color.Lerp(tint, Color.white, .25f + i * .055f));
        }
        b.Tower = MeshPart(b.Root, "水晶塔冠", geo, 1);
        b.Core = SpritePart(b.Root, "防反光核", 4, Color.Lerp(tint, Color.white, .75f));
        b.Core.transform.localPosition = Vector3.back * 1.62f;
        b.Core.transform.rotation = camera.transform.rotation * Quaternion.Euler(0, 0, 45);
        b.Core.transform.localScale = Vector3.one * .30f;
        b.Tint = tint;
        b.Label = FormBrowser.Rect("塔顶 " + slot, towerLabels, new(132, 42), Vector2.zero);
        b.Label.pivot = new Vector2(.5f, 0);
        var bg = b.Label.gameObject.AddComponent<Image>();
        bg.raycastTarget = false;
        MoonlightHudStyle.Frame(bg, 6, new Color32(13, 24, 34, 222));
        b.Name = FormBrowser.Label(b.Label, font, "", new(120, 17), new(0, 12), 13, TextAnchor.MiddleCenter);
        b.Name.color = Color.Lerp(tint, Color.white, .55f);
        b.Name.resizeTextForBestFit = true;
        b.Name.resizeTextMinSize = 10;
        b.Name.resizeTextMaxSize = 13;
        b.Health = FormBrowser.Label(b.Label, font, "", new(128, 17), new(0, -3), 14, TextAnchor.MiddleCenter);
        b.Health.fontStyle = FontStyle.Bold;
        var track = FormBrowser.PanelBox("耐久", b.Label, new(122, 8), new(0, -14), new Color32(4, 10, 16, 255), null);
        b.Fill = FormBrowser.BoxLine("剩余耐久", track, new(118, 5), new(2, 0), tint);
        b.Fill.rectTransform.anchorMin = b.Fill.rectTransform.anchorMax = b.Fill.rectTransform.pivot = new(0, .5f);
        return b;
    }

    private void UpdateBases(TdBattleFrame snapshot)
    {
        float pulse = .5f + .5f * Mathf.Sin(Time.unscaledTime * 1.7f);
        runeMaterial.color = new Color(1, 1, 1, .71f + .29f * pulse);
        for (int i = 0; i < bases.Length; i++)
        {
            var b = bases[i];
            float max = snapshot?.BaseMaxHealth ?? TdSimulation.DefaultBaseHealth;
            float hp = snapshot == null ? max : snapshot.Players[i].BaseHealth;
            string name = match.SeatName(i);
            if (b.LastName != name)
            {
                b.LastName = name;
                b.Name.text = name;
            }
            if (b.LastHp != hp || b.LastMax != max)
            {
                if (b.LastHp > hp)
                {
                    DamageNumber(b.Root.position, b.LastHp - hp, 2);
                    b.Flash = Time.unscaledTime + .22f;
                }
                b.LastHp = hp;
                b.LastMax = max;
                b.Health.text = hp > 0 ? $"{Mathf.CeilToInt(hp)} / {Mathf.CeilToInt(max)}" : "已摧毁";
                b.Fill.rectTransform.localScale = new Vector3(Mathf.Clamp01(hp / max), 1, 1);
                if (hp <= 0) Ruin(b);
            }
            bool hit = Time.unscaledTime < b.Flash;
            b.Fill.color = hit ? Color.white : b.Tint;
            b.Tower.sharedMaterial = hit ? flash : material;
            b.Core.color = hit ? Color.white : Color.Lerp(b.Tint, Color.white, .47f + .32f * pulse);
            b.Core.transform.localScale = Vector3.one * (.28f + .06f * pulse);
        }
        if (framing == null) ProjectTowerLabels();
    }

    private void ProjectTowerLabels()
    {
        if (towerLabels == null || camera == null) return;
        foreach (var b in bases)
        {
            Vector3 crown = b.Root.position + Vector3.back * 2.05f;
            var screen = camera.WorldToScreenPoint(crown);
            RectTransformUtility.ScreenPointToLocalPointInRectangle(towerLabels, screen,
                canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera, out var point);
            b.Label.anchoredPosition = point + Vector2.up * 5f;
        }
    }

    private void Billboard(Transform t, float x, float y)
    {
        t.localPosition = camera.transform.right * x + camera.transform.up * y - camera.transform.forward * .12f;
        t.rotation = camera.transform.rotation;
    }

    private SpriteRenderer Bar(Transform parent, float y, float w, float h, float ratio, Color color)
    {
        var bar = SpritePart(parent, "状态条", color == Color.black ? 11 : 12, color);
        Fill(bar, y, w, h, ratio);
        return bar;
    }

    private void Fill(SpriteRenderer bar, float y, float w, float h, float ratio)
    {
        ratio = Mathf.Clamp01(ratio);
        Billboard(bar.transform, (ratio - 1) * w * .5f, y);
        bar.transform.localScale = new Vector3(w * ratio, h, 1);
    }

    private Unit CreateUnit(TdUnitNetState row)
    {
        var u = new Unit { Root = Child(root, "单位 " + row.Id), From = row.Position, To = row.Position };
        u.Root.position = row.Position;
        u.Body = SpritePart(u.Root, "角色", 5, Color.white);
        u.Body.transform.rotation = camera.transform.rotation;
        u.Normal = u.Body.sharedMaterial;
        u.Shadow = new GroundShadow(u.Root, u.Body, .86f);
        Bar(u.Root, UnitHpY, 1.02f, .13f, 1, Color.black);
        Bar(u.Root, UnitSpY, 1.02f, .11f, 1, Color.black);
        u.Hp = Bar(u.Root, UnitHpY, .96f, .075f, 1, TeamColor(row.Team));
        u.Sp = Bar(u.Root, UnitSpY, .96f, .065f, 1, Color.cyan);
        u.Badge = Label(u.Root, "就绪徽章", .12f, Gold);
        u.Badge.text = "⚡大招";
        Billboard(u.Badge.transform, 0, ReadyBadgeY);
        u.Ring = Line(u.Root, "单位光环", .055f, 2);
        Circle(u.Ring, .65f, Gold);
        return u;
    }

    internal void Tick(TdBattleFrame next)
    {
        if (root == null) return;
        UpdateBases(next);
        if (next == null) return;
        if (frame != next)
        {
            frame = next;
            sampled = Time.unscaledTimeAsDouble;
            foreach (var row in next.Units)
            {
                if (deaths.TryGetValue(row.Id, out var died) && next.Time <= died)
                    continue;
                if (!units.TryGetValue(row.Id, out var u))
                    units.Add(row.Id, u = CreateUnit(row));
                if (u.Row.Health > row.Health)
                {
                    u.Flash = Time.unscaledTime + .12f;
                    DamageNumber(u.Root.position, u.Row.Health - row.Health, 1.4f);
                }
                u.From = u.Root.position;
                u.Moving = (u.To - row.Position).sqrMagnitude > .00002f;
                u.To = row.Position;
                u.Row = row;
                u.Seen = next.Time;
            }
            removed.Clear();
            foreach (var pair in units)
                if (pair.Value.Seen != next.Time)
                    removed.Add(pair.Key);
            foreach (uint id in removed)
                RemoveUnit(id, true);
        }
        foreach (var u in units.Values)
            DrawUnit(u);
        for (int i = numbers.Count - 1; i >= 0; i--)
        {
            var n = numbers[i];
            float age = Time.unscaledTime - n.Start;
            if (age > .65f)
            {
                Object.Destroy(n.Label.gameObject);
                numbers.RemoveAt(i);
            }
            else
                n.Label.transform.position = n.Origin + camera.transform.up * age;
        }
        effects.Tick(Now);
    }

    private void DrawUnit(Unit u)
    {
        var row = u.Row;
        u.Root.position = Vector2.Lerp(u.From, u.To, (float)(Time.unscaledTimeAsDouble - sampled) * 20f);
        var atlas = CardArt(row.Slot, row.DeckIndex);
        var direction = FoxAnimator.ProjectAttackDirection(row.Facing, camera.transform.rotation);
        int facing = FoxAnimator.ScreenDirection(direction.x, direction.y);
        var idle = atlas.Frame(facing, u.Moving, Now);
        float age = (float)(Now - u.AttackTime);
        bool attack = u.Attack != null && age >= 0 && age < u.Attack.Duration;
        u.Body.sprite = attack && u.Attack.HasArtwork ? u.Attack.Frame(u.AttackFacing, u.Attack.PoseAt(age)) : idle;
        u.Body.flipX = attack && u.Attack.HasArtwork ? u.AttackFacing > 4 : atlas.FlipForDirection(facing);
        float lunge = attack && !u.Attack.HasArtwork ? Mathf.Sin(Mathf.PI * age / u.Attack.Duration) : 0;
        u.Body.transform.localPosition = (Vector3)row.Facing * (.25f * lunge);
        var card = match.Card(row.Slot, row.DeckIndex);
        bool active = row.UltState == TdUltState.Active,
             ready = row.UltState == TdUltState.Ready && row.Slot == match.LocalPlayer.TdSlot;
        bool hovered = ready && hoveredReady == row.Id;
        float pulse = ready ? .5f + .5f * Mathf.Sin(Time.unscaledTime * 7.5f) : 0;
        u.Body.transform.localScale = Vector3.one * (1 + .13f * lunge + (hovered ? .08f : .04f * pulse));
        if (Time.unscaledTime < u.Flash)
        {
            u.Body.sharedMaterial = flash;
            u.Body.color = Color.white;
        }
        else if (ready)
        {
            bool glow = hovered || pulse > .68f;
            u.Body.sharedMaterial = glow ? flash : u.Normal;
            u.Body.color = glow ? (hovered ? Color.white : Color.Lerp(Gold, Color.white, .45f))
                                : Color.Lerp(Color.white, new Color(1, .92f, .52f), pulse);
        }
        else
        {
            u.Body.sharedMaterial = u.Normal;
            u.Body.color = Color.white;
        }
        u.Shadow.SetFrame(idle, atlas.FlipForDirection(facing));
        Fill(u.Hp, UnitHpY, .96f, .075f, row.Health / row.MaxHealth);
        Color tint = active  ? new Color(1, .55f, .12f)
                     : ready ? Color.Lerp(Gold, Color.white, pulse)
                             : Color.cyan;
        Fill(u.Sp, UnitSpY, .96f, .065f,
             active ? row.UltRemaining / Mathf.Max(.01f, card.ultimate.duration) : row.Sp / row.MaxSp);
        u.Sp.color = tint;
        u.Badge.gameObject.SetActive(false);
        bool burst = Now - u.Burst < .34;
        u.Ring.enabled = ready || active || row.DeployRemaining > 0 || burst;
        u.Ring.startColor = u.Ring.endColor = burst || hovered ? Color.white : tint;
        float scale = burst                     ? 1 + (float)(Now - u.Burst) * 3
                      : row.DeployRemaining > 0 ? 1 + row.DeployRemaining * .4f
                      : hovered                 ? 1.18f
                                                : 1 + .06f * pulse;
        u.Ring.transform.localScale = Vector3.one * scale;
    }

    private void DamageNumber(Vector3 at, float amount, float height)
    {
        var label = Label(root, "伤害", .088f, new Color(1, .74f, .55f));
        label.text = "−" + Mathf.CeilToInt(amount);
        label.transform.rotation = camera.transform.rotation;
        var p = at + camera.transform.up * height;
        label.transform.position = p;
        numbers.Add((label, p, Time.unscaledTime));
    }

    private void Ruin(Base b)
    {
        if (b.Ruined)
            return;
        b.Ruined = true;
        for (int i = b.RuneStart; i < b.RuneStart + b.RuneCount; i++)
            runeColors[i] = new Color32(33, 39, 49, 170);
        runeMesh.colors32 = runeColors;
        var block = new MaterialPropertyBlock();
        block.SetColor("_Color", new Color(.46f, .43f, .49f));
        b.Altar.SetPropertyBlock(block);
        b.Tower.SetPropertyBlock(block);
        SpriteDeathEffect.Play(b.Core, parent: root);
        b.Core.enabled = false;
        b.Tower.transform.localScale = new Vector3(1, 1, .2f);
        b.Name.color = Color.gray;
    }

    private void RemoveUnit(uint id, bool death)
    {
        if (!units.Remove(id, out var u))
            return;
        if (death)
            SpriteDeathEffect.Play(u.Body, parent: root);
        u.Shadow.Dispose();
        Object.Destroy(u.Root.gameObject);
    }

    internal void ShowEvent(TdBattleEvent e)
    {
        if (root == null || disposed) return;
        if (e.Kind == TdEventKind.BaseDestroyed)
        {
            Ruin(bases[e.Slot]);
            return;
        }
        if (e.Kind == TdEventKind.Death)
        {
            deaths[e.UnitId] = e.Time;
            RemoveUnit(e.UnitId, true);
            return;
        }
        if (!units.TryGetValue(e.UnitId, out var u))
            return;
        var card = match.Card(e.Slot, e.DeckIndex);
        if (e.Kind == TdEventKind.Ultimate)
            u.Burst = e.Time;
        var attack = e.IsUltimate ? card.ultimate.instantAttack : card.basicAttack;
        if (!attack.enabled)
            return;
        u.Attack = attack.ResolveAttack();
        u.AttackTime = e.Time;
        var projected = FoxAnimator.ProjectAttackDirection(e.Facing, camera.transform.rotation);
        u.AttackFacing = FoxAnimator.ScreenDirection(projected.x, projected.y);
    }

    private (Transform, NetworkFox) FindActor(ulong id)
    {
        if (FormCombatWorld.IsTdBase(id) && (uint)id < bases.Length)
            return (bases[(int)(uint)id].Root, null);
        return id == FormCombatWorld.TdUnitActorId((uint)id) && units.TryGetValue((uint)id, out var u) ? (u.Root, null)
                                                                                                       : (null, null);
    }

    internal void ShowVfx(byte team, bool ultimate, FormVfxEvent e)
    {
        if (root == null || disposed || match.LocalPlayer == null || match.LocalPlayer.TdSlot < 0) return;
        var form = e.Owner == FormCombatWorld.TdUnitActorId((uint)e.Owner) && units.TryGetValue((uint)e.Owner, out var caster)
            ? match.Card(caster.Row.Slot, caster.Row.DeckIndex)
            : match.Atlas(e.Form.ToString())?.Combat?.tdCard ?? match.StarterById(e.Form.ToString());
        var attack = ultimate ? form?.ultimate.instantAttack : form?.basicAttack;
        var skill = attack?.enabled == true ? attack.ResolveAttack() : null;
        bool enemy = team != Map.TeamForSlot(match.LocalPlayer.TdSlot);
        effects.Show(e, Math.Max(e.Started, Now), speed: e.Speed, tdSkill: skill, enemyOverride: enemy,
                     friendlyTrap: !enemy, trailTint: enemy ? new Color(1, .42f, .24f) : new Color(.3f, .9f, .98f));
    }

    internal bool Ground(Vector2 screen, out Vector2 point)
    {
        var ray = camera.ScreenPointToRay(screen);
        if (new Plane(Vector3.forward, Vector3.zero).Raycast(ray, out float distance))
        {
            point = ray.GetPoint(distance);
            return true;
        }
        point = default;
        return false;
    }

    internal bool TryPickOwnReadyUnit(Vector2 screenPos, out uint unitId)
    {
        float radius = Mathf.Max(40f, 48f * Screen.height / 720f);
        float best = radius * radius;
        unitId = 0;
        foreach (var u in units.Values)
        {
            if (u.Row.Slot != match.LocalPlayer.TdSlot || u.Row.UltState != TdUltState.Ready)
                continue;
            Vector2 bodyCenter = camera.WorldToScreenPoint(u.Body.bounds.center);
            Vector2 rootCenter = camera.WorldToScreenPoint(u.Root.position + camera.transform.up * .55f);
            float d = Mathf.Min((screenPos - bodyCenter).sqrMagnitude, (screenPos - rootCenter).sqrMagnitude);
            if (d < best)
            {
                best = d;
                unitId = u.Row.Id;
            }
        }
        return unitId != 0;
    }

    internal bool Preview(bool selected, Vector2 point, float attackRange)
    {
        if (root == null || disposed) return false;
        territory.color = selected ? Color.white : new Color(1, 1, 1, .48f);
        bool onBoard = Map.TryWorldToCell(point, out int cell);
        bool valid = onBoard && Map.IsDeployable(match.LocalPlayer.TdSlot, cell);
        hover.enabled = selected;
        range.enabled = selected && valid;
        if (!selected)
            return false;
        Span<Vector2> polygon = stackalloc Vector2[4];
        int n = onBoard ? Map.GetCellPolygon(cell, polygon) : 4;
        hover.positionCount = n;
        for (int i = 0; i < n; i++)
        {
            Vector2 p = onBoard ? polygon[i] : point + new Vector2(i is 0 or 3 ? -.35f : .35f, i < 2 ? -.35f : .35f);
            hover.SetPosition(i, (Vector3)p + Vector3.back * .07f);
        }
        hover.startColor = hover.endColor = valid ? Color.green : new Color(1, .26f, .2f);
        if (valid)
        {
            range.transform.position = point;
            Circle(range, attackRange, new Color(.6f, 1, .72f, .8f));
        }
        return valid;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (framing != null) framing.FramingUpdated -= ProjectTowerLabels;
        if (material == null) return; // Headless view never allocated graphics.
        if (camera != null)
        {
            camera.backgroundColor = originalBackground;
            camera.clearFlags = originalClearFlags;
        }
        if (framing != null) framing.SetStaticBounds(null);
        foreach (var u in units.Values)
            u.Shadow.Dispose();
        units.Clear();
        effects.Dispose();
        foreach (var atlas in starterArt.Values) atlas.Dispose();
        starterArt.Clear();
        Fox.Dispose();
        if (towerLabels != null) Object.Destroy(towerLabels.gameObject);
        if (root != null) Object.Destroy(root.gameObject);
        foreach (var mesh in meshes)
            Object.Destroy(mesh);
        Object.Destroy(solid);
        Object.Destroy(material);
        if (flash != material) Object.Destroy(flash);
        Object.Destroy(territory);
        Object.Destroy(runeMaterial);
        if (moteMaterial != null) Object.Destroy(moteMaterial);
    }
}
