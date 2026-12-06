using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;
using Geometry = MapGeometry;

internal sealed class ArenaView
{
    private sealed class MonsterView
    {
        public GameObject Object;
        public MeshRenderer Body;
        public SpriteRenderer Bar, Fill;
        public Vector2 Target;
        public float Health;
        public double FlashUntil;
        public bool Seen;
    }

    private sealed class PlayerView
    {
        public SpriteRenderer Bar, Trail, Fill, Silhouette;
        public Material Material;
        public Transform Root;
        public bool WasAlive;
        public Image BotIcon;
        public SpriteRenderer[][] BuffArrows;
        public HealthDamageTrail DamageTrail;
    }

    private struct HealthDamageTrail
    {
        private float previous, displayed, maximum;
        private double holdUntil;

        public float Update(float hp, float maxHealth, bool active)
        {
            double now = Time.unscaledTimeAsDouble;
            if (!active || maximum != maxHealth || hp > previous)
            {
                displayed = hp;
                holdUntil = 0d;
            }
            else if (hp < previous)
                holdUntil = now + .16d;
            else if (now >= holdUntil)
                displayed = Mathf.MoveTowards(displayed, hp, Time.unscaledDeltaTime * 2.5f);
            previous = hp;
            maximum = active ? maxHealth : 0f;
            return displayed;
        }
    }

    private sealed class DodgeTrail
    {
        public Vector2 Last, Direction;
        public double Until;
        public float Remaining;
    }

    private struct Afterimage
    {
        public SpriteRenderer Sprite;
        public double Start;
    }

    private struct DodgeParticle
    {
        public SpriteRenderer Sprite;
        public Vector3 Origin, Velocity;
        public Vector2 BaseScale;
        public Color Tint;
        public double Start;
        public float Duration, Drag, Angle;
        public bool Streak;
    }

    private struct FloatingDamage
    {
        public Text Text;
        public Vector2 Position;
        public float Height;
        public double Start;
        public Color Tint;
    }

    private static readonly Color Blue = new Color32(61, 142, 195, 255);
    private static readonly Color HealthRed = new Color32(221, 57, 72, 255);
    private static readonly Color HealthTrailOrange = new Color32(249, 153, 72, 255);
    private static readonly Color Orange = new Color32(230, 129, 65, 255);
    private static readonly Color Ink = new Color32(35, 57, 64, 255);
    private static readonly Color DamageRed = new Color32(201, 43, 49, 255);
    private static readonly Color HealGreen = new Color32(32, 161, 76, 255);
    private const float TrailSpacing = .42f;
    internal const float MonsterSide = .72f, MonsterHeight = .69f;
    internal static readonly Color32 MonsterTop = new(247, 242, 233, 255);
    internal static readonly Color32 MonsterWest = new(166, 150, 173, 255);
    internal static readonly Color32 MonsterSouth = new(202, 189, 205, 255);
    // Top-to-bottom rows in Maps/ArenaBuffPickups.
    private static readonly (ArenaPickupKind Kind, string Label)[] BuffIcons =
    {
        (ArenaPickupKind.MoveSpeed, "移速"),
        (ArenaPickupKind.Damage, "伤害"),
        (ArenaPickupKind.AttackSpeed, "攻速")
    };
    private static readonly string[] BuffLayerNumerals = { "", "Ⅰ", "Ⅱ", "Ⅲ", "Ⅳ" };
    private static readonly string[] RobotHeadPixels =
    {
        "......+++......",
        "......+#+......",
        ".......+.......",
        "...+++++++++...",
        "..+#########+..",
        ".++#########++.",
        ".+##++###++##+.",
        ".+##++###++##+.",
        ".+###########+.",
        "..+###+++###+..",
        "..+#########+..",
        "...+++++++++..."
    };
    // Design A, rasterized on a native 24-pixel grid for a clean HUD silhouette.
    private static readonly string[] DeathSkullPixels =
    {
        "........................",
        "........BBBBBBBB........",
        "......BBBBBBBBBBBB......",
        "....BBBBBBBBBBBBBBBB....",
        "...BBBBBBBBBBBBBBBBBB...",
        "..BBBBBBBBBBBBBBBBBBBB..",
        ".BBBBBBBBBBBBBBBBBBBBBB.",
        ".BBBBBBBBBBBBBBBBBBBBBB.",
        ".BBBBEEEBBBBBBBBEEEBBBB.",
        ".BBBEEEEEBBBBBBEEEEEBBB.",
        ".BBEEEEEEEBBBBEEEEEEEBB.",
        ".BBEEEEEEEBBBBEEEEEEEBS.",
        ".BBEEEEEEEBBBBEEEEEEEBS.",
        ".BBBEEEEEBBBBBBEEEEEBBS.",
        ".BBBBEEEBBBBBBBBEEEBBBS.",
        "..BBBBBBBBEEEEBBBBBBSS..",
        "...BBBBBBBBEEBBBBBBSS...",
        "....BBBBBBBEEBBBBBSS....",
        ".....BBBBBBBBBBBBBSS....",
        "......BBB..BBB..BBS.....",
        "......BBB..BBB..BBS.....",
        "......SSS..SSS..SSS.....",
        "........................",
        "........................",
    };
    private static readonly string[] HealthPackPixels =
    {
        ".............",
        ".....###.....",
        ".....#H#.....",
        ".....#L#.....",
        ".#####L#####.",
        ".#HLLLHLLLH#.",
        ".#LLLLHLLLL#.",
        ".#GGGLLLGGG#.",
        ".#####G#####.",
        ".....#G#.....",
        ".....#G#.....",
        ".....###.....",
        "............."
    };
    private readonly Transform root;
    private readonly Transform fieldVisuals;
    private GameObject portalVisual;
    private Transform deathEffects;
    private RectTransform hud;
    private readonly Dictionary<uint, MonsterView> monsters = new();
    private readonly HashSet<uint> deadMonsters = new();
    private readonly Dictionary<uint, double> monsterFlashes = new();
    private readonly List<uint> removed = new();
    private readonly Stack<MonsterView> monsterPool = new();
    private readonly List<SpriteRenderer> pickups = new();
    private readonly List<Transform> pickupAnchors = new();
    private readonly List<GroundShadow> pickupShadows = new();
    private Mesh monsterShadowMesh;
    private readonly Dictionary<ArenaPickupKind, Sprite[]> buffSprites = new();
    private readonly Dictionary<NetworkFox, PlayerView> players = new();
    private readonly Dictionary<NetworkFox, DodgeTrail> dodgeTrails = new();
    private readonly List<NetworkFox> finishedTrails = new();
    private readonly List<Afterimage> afterimages = new();
    private readonly Stack<SpriteRenderer> afterimagePool = new();
    private readonly List<DodgeParticle> dodgeParticles = new();
    private readonly Stack<SpriteRenderer> dodgeParticlePool = new();
    private readonly List<FloatingDamage> damageNumbers = new();
    private readonly Stack<Text> damagePool = new();
    private readonly List<Mesh> meshes = new();
    private Material material, floorMaterial, flashMaterial, coverMaterial, silhouetteMaterial;
    private readonly Dictionary<ArenaPickupKind, (Mesh Mesh, Color[] Colors)> monsterLooks = new();
    private Vector3[] monsterFaces;
    private Sprite solid, deathSkull, robotHead, dodgeStar;
    private readonly BuffArrowView buffArrowView = new();
    private Sprite[] healthPackFrames;
    private Texture2D healthPackTexture;
    private TrialCombatEffects effects;
    private Canvas canvas;
    private Font hudFont;
    private Text portal, practiceLink, waveLabel, buffLabel, result;
    private RectTransform roundHud;
    private TeamHealthDisplay blueTeam, redTeam;
    private RawImage lowHealthVignette;
    private Texture2D lowHealthMask;
    private float lowHealthOpacity;
    private int renderedWave = -1, renderedResultSeconds = -1;
    private bool renderedSpawningStopped, buffLabelInitialized;
    private byte renderedWinner, renderedResultTeam;
    private readonly (byte Layers, int Seconds)[] renderedBuffs = new (byte, int)[BuffIcons.Length];
    private RectTransform spectatorControls;
    private Text spectatorNotice;
    private Button previousSpectator, nextSpectator;
    private readonly List<NetworkFox> spectatorCandidates = new();
    private NetworkFox spectatedPlayer, spectatorOwner;
    private DodgeChargeDisplay dodgeDisplay;
    private PlayfieldCamera camera;
    private bool disposed;
    private ArenaPoisonEffects poisonEffects;
    private Mesh poisonMesh;
    private MeshRenderer poisonRenderer;
    private Rect renderedPoisonSafe;
    private bool poisonGeometryReady;
    private readonly List<Vector3> poisonVertices = new(32);
    private readonly List<Color> poisonColors = new(32);
    private readonly List<int> poisonTriangles = new(48);

    internal ArenaView(Transform parent)
    {
        root = new GameObject("竞技场与传送阵").transform;
        root.SetParent(parent, false);
        BuildCollision();
        if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
            return;
        fieldVisuals = new GameObject("竞技场场内模型").transform;
        fieldVisuals.SetParent(root, false);
        fieldVisuals.gameObject.SetActive(false);
        material = new Material(Shader.Find("Sprites/Default")) { mainTexture = Texture2D.whiteTexture };
        Shader hitShader = Resources.Load<Shader>("TrialHitFlash");
        if (hitShader != null)
            flashMaterial = new Material(hitShader) { mainTexture = Texture2D.whiteTexture };
        Shader coverShader = Resources.Load<Shader>("ArenaCoverDepth");
        Shader silhouetteShader = Resources.Load<Shader>("ArenaOccludedSprite");
        if (coverShader != null && coverShader.isSupported)
        {
            coverMaterial = new Material(coverShader);
            if (silhouetteShader != null && silhouetteShader.isSupported)
                silhouetteMaterial = new Material(silhouetteShader);
        }
        Texture2D white = Texture2D.whiteTexture;
        solid = Sprite.Create(white, new Rect(0, 0, white.width, white.height), Vector2.one * .5f, white.width,
            0, SpriteMeshType.FullRect);
        BuildMap();
        LoadBuffSprites();
        BuildPortal();
    }

    private void BuildCollision()
    {
        Rect field = ArenaMap.Field;
        float width = ArenaMap.Width, height = ArenaMap.Height;
        AddCollider(new Rect(field.xMin - 1f, field.yMin - 1f, 1f, height + 2f));
        AddCollider(new Rect(field.xMax, field.yMin - 1f, 1f, height + 2f));
        AddCollider(new Rect(field.xMin, field.yMin - 1f, width, 1f));
        AddCollider(new Rect(field.xMin, field.yMax, width, 1f));
        foreach (Rect wall in ArenaMap.Buildings)
            AddCollider(wall);
    }

    private void AddCollider(Rect bounds)
    {
        var wall = new GameObject("竞技场阻挡", typeof(BoxCollider2D));
        wall.transform.SetParent(root, false);
        wall.transform.position = bounds.center;
        wall.GetComponent<BoxCollider2D>().size = bounds.size;
    }

    private Mesh Keep(Mesh mesh)
    {
        meshes.Add(mesh);
        return mesh;
    }

    private void RenderMesh(GameObject item, Mesh mesh, int order)
    {
        item.GetComponent<MeshFilter>().sharedMesh = mesh;
        var renderer = item.GetComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        renderer.sortingOrder = order;
    }

    private GameObject DrawMesh(string name, Mesh mesh, int order, Transform parent = null)
    {
        var item = new GameObject(name, typeof(MeshFilter), typeof(MeshRenderer));
        item.transform.SetParent(parent != null ? parent : fieldVisuals, false);
        RenderMesh(item, mesh, order);
        return item;
    }

    private void BuildMap()
    {
        Rect field = ArenaMap.Field;
        Texture2D paving = Resources.Load<Texture2D>("Maps/ArenaPaving");
        if (paving != null)
        {
            // Keep the stone inset in its original world position and leave the painted grass off the mesh.
            const float textureMargin = 6f;
            const float stoneBorder = .64f;
            Rect grounds = new(field.min - Vector2.one * stoneBorder, field.size + Vector2.one * (2f * stoneBorder));
            float u = (textureMargin - stoneBorder) / (field.width + 2f * textureMargin);
            float v = (textureMargin - stoneBorder) / (field.height + 2f * textureMargin);
            Mesh floorMesh = Geometry.TexturedGround(grounds, "竞技场石砖");
            floorMesh.uv = new Vector2[] { new(u, v), new(1f - u, v), new(1f - u, 1f - v), new(u, 1f - v) };
            var floor = DrawMesh("竞技场石砖地面", Keep(floorMesh), 0);
            floorMaterial = new Material(material) { mainTexture = paving, color = new Color(.69f, .80f, .99f) };
            floor.GetComponent<MeshRenderer>().sharedMaterial = floorMaterial;
        }
        else
        {
            var floor = new Geometry();
            floor.Tile(field, 0f, new Color32(125, 139, 149, 255));
            DrawMesh("竞技场地面", Keep(floor.Build("竞技场地面")), 0);
        }

        var spawns = new Geometry();
        SpawnMark(spawns, new Rect(field.xMin + .45f, ArenaMap.Center.y - 6f, 5.6f, 12f), Blue, 1f);
        SpawnMark(spawns, new Rect(field.xMax - 6.05f, ArenaMap.Center.y - 6f, 5.6f, 12f), Orange, -1f);
        DrawMesh("队伍出生区", Keep(spawns.Build("队伍出生区")), 1);

        var buildings = new Geometry();
        var buildingShadows = new Geometry();
        ArenaScenery.Build(buildings, buildingShadows);
        DrawMesh("建筑与围墙投影", Keep(buildingShadows.Build("建筑贴地投影")), 1);
        var cover = DrawMesh("方形掩体", Keep(buildings.Build("方形掩体")), 2).GetComponent<MeshRenderer>();
        if (coverMaterial != null)
            cover.sharedMaterial = coverMaterial;

        var monsterFootprint = new Rect(-MonsterSide * .5f, -MonsterSide * .5f, MonsterSide, MonsterSide);
        var monsterShadow = new Geometry();
        monsterShadow.PrismShadow(monsterFootprint, MonsterHeight, .33f);
        monsterShadowMesh = Keep(monsterShadow.Build("野怪共享投影"));
        for (int index = 0; index <= (int)ArenaPickupKind.None; index++)
        {
            var kind = (ArenaPickupKind)index;
            Color tint = RewardColor(kind);
            bool ordinary = kind == ArenaPickupKind.None;
            var monster = new Geometry();
            Block(monster, monsterFootprint, MonsterHeight,
                ordinary ? tint : Color.Lerp(tint, Color.white, .34f),
                ordinary ? (Color)MonsterWest : Color.Lerp(tint, Ink, .28f),
                ordinary ? (Color)MonsterSouth : tint);
            Mesh mesh = Keep(monster.Build("竞技场野怪"));
            monsterLooks.Add(kind, (mesh, mesh.colors));
            if (ordinary) monsterFaces = mesh.vertices;
        }
    }

    private static void SpawnMark(Geometry geo, Rect area, Color tint, float forward)
    {
        geo.Tile(area, -.022f, WithAlpha(tint, .25f));
        Outline(geo, area, .085f, -.028f, WithAlpha(tint, .72f));
        Ring(geo, area.center, 1.16f, 1.25f, WithAlpha(tint, .70f), -.03f);
        Ring(geo, area.center, 1.35f, 1.39f, WithAlpha(tint, .48f), -.031f);
        for (int index = -1; index <= 1; index++)
        {
            Vector2 center = area.center + new Vector2(forward * index * .37f, 0f);
            geo.Triangle(At(center + new Vector2(-forward * .12f, -.45f), -.035f),
                At(center + new Vector2(-forward * .12f, .45f), -.035f),
                At(center + new Vector2(forward * .13f, 0f), -.035f), WithAlpha(tint, .66f));
        }
    }

    private static void Block(Geometry geo, Rect rect, float height, Color top, Color west, Color south)
    {
        float x = rect.xMin, y = rect.yMin, right = rect.xMax, far = rect.yMax;
        float z = -height;
        geo.Quad(new Vector3(x, y, 0), new Vector3(x, far, 0), new Vector3(x, far, z), new Vector3(x, y, z), west);
        geo.Quad(new Vector3(right, y, 0), new Vector3(x, y, 0), new Vector3(x, y, z), new Vector3(right, y, z), south);
        geo.Tile(rect, z, top);
    }

    private static void Outline(Geometry geo, Rect rect, float width, float z, Color color)
    {
        geo.Tile(new Rect(rect.xMin, rect.yMin, rect.width, width), z, color);
        geo.Tile(new Rect(rect.xMin, rect.yMax - width, rect.width, width), z, color);
        geo.Tile(new Rect(rect.xMin, rect.yMin, width, rect.height), z, color);
        geo.Tile(new Rect(rect.xMax - width, rect.yMin, width, rect.height), z, color);
    }

    private void BuildPortal()
    {
        var geo = new Geometry();
        float radius = CapitalLayout.EntranceRadius;
        Ring(geo, ArenaMap.Portal, radius - .08f, radius, WithAlpha(Blue, .72f), -.04f);
        Ring(geo, ArenaMap.Portal, 1.48f, 1.60f, WithAlpha(Blue, .9f), -.07f);
        Ring(geo, ArenaMap.Portal, 1.06f, 1.12f, WithAlpha(Blue, .65f), -.08f);
        for (int index = 0; index < 8; index++)
        {
            Vector2 radial = FormCombatGeometry.Rotate(Vector2.right, index * Mathf.PI / 4f);
            Vector2 tangent = new(-radial.y, radial.x);
            Vector2 center = ArenaMap.Portal + radial * 1.66f;
            float z = -.085f;
            geo.Quad(At(center - radial * .25f, z), At(center + tangent * .12f, z),
                At(center + radial * .18f, z), At(center - tangent * .12f, z), Blue);
        }
        portalVisual = DrawMesh("竞技场传送阵", Keep(geo.Build("竞技场传送阵")), 2, root);
    }

    private static void Ring(Geometry geo, Vector2 center, float inside, float outside, Color color, float z)
    {
        for (int index = 0; index < 48; index++)
        {
            Vector2 first = FormCombatGeometry.Rotate(Vector2.right, index * Mathf.PI / 24f);
            Vector2 second = FormCombatGeometry.Rotate(Vector2.right, (index + 1) * Mathf.PI / 24f);
            geo.Quad(At(center + first * inside, z), At(center + first * outside, z),
                At(center + second * outside, z), At(center + second * inside, z), color);
        }
    }

    private static Vector3 At(Vector2 point, float z) => new(point.x, point.y, z);
    private static Color WithAlpha(Color color, float alpha) => new(color.r, color.g, color.b, alpha);

    private MatchArena presentation;
    private double finishUntil;
    private bool finishSoundPlayed;
    private double VisualNow => presentation != null ? presentation.VisualClock : Time.unscaledTimeAsDouble;

    internal void Tick(MatchArena arena)
    {
        if (material == null || disposed)
            return;
        presentation = arena;
        effects?.Tick();
        Camera activeCamera = Camera.main;
        if (activeCamera == null)
            return;
        if (camera == null)
            activeCamera.TryGetComponent(out camera);
        NetworkFox owner = null;
        foreach (NetworkFox player in arena.Players)
        {
            if (!player.IsLocalHuman || !player.IsClient) continue;
            owner = player;
            break;
        }
        UpdateSpectating(arena, owner);
        NetworkFox followed = spectatedPlayer != null ? spectatedPlayer : owner;
        byte friendlyTeam = followed != null && followed.InMatchArena ? followed.ArenaTeam : (byte)1;
        foreach (NetworkFox player in arena.Players)
            UpdatePlayer(player, activeCamera, friendlyTeam);
        bool inArena = followed != null && followed.InMatchArena && ArenaMap.Field.Contains(followed.transform.position);
        bool bossOverview = owner != null && owner.InMatchArena && owner.IsRaidBoss && !owner.IsRaidBossIncarnated
            && arena.Round.GameMode == ArenaGameMode.BossRaid
            && arena.Round.Phase is ArenaPhase.RaidPrep or ArenaPhase.Playing or ArenaPhase.Results;
        if (bossOverview)
        {
            Rect field = ArenaMap.Field;
            var bounds = new Bounds(field.center, new Vector3(field.width, field.height, 1f));
            camera?.SetBossOverview(bounds, BossRaidHud.BossCameraPan, BossRaidHud.BossCameraZoom);
        }
        else
            camera?.FollowPlayer(followed != null ? followed.transform : null, inArena);
        inArena |= bossOverview;
        if (fieldVisuals.gameObject.activeSelf != inArena) fieldVisuals.gameObject.SetActive(inArena);
        if (portalVisual.activeSelf == inArena) portalVisual.SetActive(!inArena);
        if (owner != null && owner.InMatchArena && arena.Round.Phase == ArenaPhase.Results)
        {
            if (finishUntil != arena.Round.Until)
            {
                finishUntil = arena.Round.Until;
                finishSoundPlayed = false;
                if (arena.FinishAge < ArenaFinishPresentation.RevealAt)
                    camera?.Shake(.20f, .22f);
            }
            if (!finishSoundPlayed && arena.FinishAge >= ArenaFinishPresentation.RevealAt)
            {
                finishSoundPlayed = true;
                GameAudio.Result(arena.Round, owner.ArenaTeam);
            }
        }
        UpdateHud(activeCamera, owner, arena);
        UpdateSpectatorControls(arena);
        UpdateDamageNumbers(activeCamera);
        UpdateBuffArrows(activeCamera, arena.Playing);
        UpdateDodgeTrails();
        UpdatePickups(arena, activeCamera);
        UpdatePoison(arena);
        foreach (MonsterView monster in monsters.Values)
        {
            Vector2 position = Vector2.Lerp(monster.Object.transform.position, monster.Target,
                1f - Mathf.Exp(-19f * Time.unscaledDeltaTime * arena.VisualSpeed));
            monster.Object.transform.position = position;
            monster.Body.sharedMaterial = flashMaterial != null && VisualNow < monster.FlashUntil
                ? flashMaterial : material;
            float hp = monster.Health;
            SetBar(monster.Bar, activeCamera, 0f, .96f, .85f, .115f);
            SetBar(monster.Fill, activeCamera, (hp - 1f) * .405f, .96f, hp * .81f, .075f);
        }
    }

    private void UpdatePoison(MatchArena arena)
    {
        bool show = arena.Round.PoisonStartedAt > 0d && arena.Round.Phase is ArenaPhase.Playing or ArenaPhase.Results;
        if (!show)
        {
            if (poisonRenderer != null) poisonRenderer.gameObject.SetActive(false);
            poisonEffects?.Hide();
            return;
        }
        if (poisonMesh == null)
        {
            poisonMesh = Keep(new Mesh { name = "毒区与安全区边界" });
            poisonMesh.MarkDynamic();
            poisonRenderer = DrawMesh("竞技场毒圈", poisonMesh, 1).GetComponent<MeshRenderer>();
        }
        poisonRenderer.gameObject.SetActive(true);
        Rect safe = arena.PoisonSafeBounds;
        // Results freeze the safe zone, but the cosmetic clouds keep animating.
        if (poisonGeometryReady && renderedPoisonSafe == safe)
        {
            poisonEffects?.Tick(safe, Camera.main, VisualNow);
            return;
        }
        poisonVertices.Clear(); poisonColors.Clear(); poisonTriangles.Clear();
        Rect field = ArenaMap.Field;
        Color poison = new Color32(131, 52, 173, 100);
        Color border = new Color32(210, 242, 88, 235);
        AddPoisonQuad(new Rect(field.xMin, safe.yMax, field.width, field.yMax - safe.yMax), poison);
        AddPoisonQuad(new Rect(field.xMin, field.yMin, field.width, safe.yMin - field.yMin), poison);
        AddPoisonQuad(new Rect(field.xMin, safe.yMin, safe.xMin - field.xMin, safe.height), poison);
        AddPoisonQuad(new Rect(safe.xMax, safe.yMin, field.xMax - safe.xMax, safe.height), poison);
        if (safe.width > .1f && safe.height > .1f)
        {
            const float edge = .09f;
            AddPoisonQuad(new Rect(safe.xMin, safe.yMin, safe.width, edge), border);
            AddPoisonQuad(new Rect(safe.xMin, safe.yMax - edge, safe.width, edge), border);
            AddPoisonQuad(new Rect(safe.xMin, safe.yMin, edge, safe.height), border);
            AddPoisonQuad(new Rect(safe.xMax - edge, safe.yMin, edge, safe.height), border);
        }
        poisonMesh.Clear();
        poisonMesh.SetVertices(poisonVertices); poisonMesh.SetColors(poisonColors);
        poisonMesh.SetTriangles(poisonTriangles, 0, false); poisonMesh.RecalculateBounds();
        renderedPoisonSafe = safe;
        poisonGeometryReady = true;
        poisonEffects ??= new ArenaPoisonEffects(fieldVisuals);
        poisonEffects.Tick(safe, Camera.main, VisualNow);
    }

    private void AddPoisonQuad(Rect area, Color tint)
    {
        if (area.width <= 0f || area.height <= 0f) return;
        int index = poisonVertices.Count;
        poisonVertices.Add(new Vector3(area.xMin, area.yMin, -.04f));
        poisonVertices.Add(new Vector3(area.xMin, area.yMax, -.04f));
        poisonVertices.Add(new Vector3(area.xMax, area.yMax, -.04f));
        poisonVertices.Add(new Vector3(area.xMax, area.yMin, -.04f));
        for (int vertex = 0; vertex < 4; vertex++) poisonColors.Add(tint);
        poisonTriangles.Add(index); poisonTriangles.Add(index + 1); poisonTriangles.Add(index + 2);
        poisonTriangles.Add(index); poisonTriangles.Add(index + 2); poisonTriangles.Add(index + 3);
    }

    private void UpdateSpectating(MatchArena arena, NetworkFox owner)
    {
        int previousIndex = spectatorCandidates.IndexOf(spectatedPlayer);
        spectatorCandidates.Clear();
        if (spectatorOwner != owner) spectatedPlayer = null;
        spectatorOwner = owner;
        if (arena == null || arena.Round.Phase is not (ArenaPhase.Playing or ArenaPhase.Results)
            || owner == null || !owner.InMatchArena || owner.ArenaAlive || (owner.IsRaidBoss && !owner.IsRaidBossIncarnated))
        {
            spectatedPlayer = null;
            return;
        }
        if (spectatedPlayer != null && (!spectatedPlayer.IsSpawned || !spectatedPlayer.InMatchArena
            || spectatedPlayer.ArenaTeam != owner.ArenaTeam))
            spectatedPlayer = null;
        // Keep the final viewpoint throughout the victory/defeat announcement, even if the teammate died.
        if (arena.Round.Phase == ArenaPhase.Results)
            return;
        foreach (NetworkFox player in arena.Players)
            if (player != owner && player.IsSpawned && player.ArenaAlive && player.ArenaTeam == owner.ArenaTeam)
                spectatorCandidates.Add(player);
        // The last teammate's death can arrive before the round result on clients.
        if (spectatorCandidates.Count > 0 && !spectatorCandidates.Contains(spectatedPlayer))
            spectatedPlayer = spectatorCandidates[Mathf.Clamp(previousIndex, 0, spectatorCandidates.Count - 1)];
    }

    private void ChangeSpectatedPlayer(int direction)
    {
        UpdateSpectating(MatchArena.Active, spectatorOwner);
        int count = spectatorCandidates.Count;
        if (count < 2) return;
        int index = spectatorCandidates.IndexOf(spectatedPlayer);
        spectatedPlayer = spectatorCandidates[(index + direction + count) % count];
    }

    private void BuildSpectatorControls()
    {
        spectatorControls = new GameObject("队友观战", typeof(RectTransform)).GetComponent<RectTransform>();
        spectatorControls.SetParent(hud, false);
        spectatorControls.anchorMin = spectatorControls.anchorMax = new Vector2(.5f, 0f);
        spectatorControls.anchoredPosition = new Vector2(0f, 38f);
        spectatorControls.sizeDelta = new Vector2(430f, 42f);
        var background = spectatorControls.gameObject.AddComponent<Image>();
        background.color = new Color32(247, 249, 245, 235);
        background.raycastTarget = false;
        spectatorNotice = Label("观战队友", 15, new Vector2(250f, 40f), TextAnchor.MiddleCenter, Vector2.one * .5f, Vector2.zero);
        spectatorNotice.transform.SetParent(spectatorControls, false);
        previousSpectator = SpectatorButton("上一个", -170f, -1);
        nextSpectator = SpectatorButton("下一个", 170f, 1);
        spectatorControls.gameObject.SetActive(false);
    }

    private Button SpectatorButton(string title, float x, int direction)
    {
        var button = new GameObject(title, typeof(RectTransform), typeof(Image), typeof(Button)).GetComponent<Button>();
        var rect = (RectTransform)button.transform;
        rect.SetParent(spectatorControls, false);
        rect.sizeDelta = new Vector2(80f, 36f);
        rect.anchoredPosition = new Vector2(x, 0f);
        button.targetGraphic = button.GetComponent<Image>();
        button.targetGraphic.color = new Color32(216, 230, 229, 255);
        var label = Label(title + "文字", 14, rect.sizeDelta, TextAnchor.MiddleCenter, Vector2.one * .5f, Vector2.zero);
        label.text = title;
        label.transform.SetParent(rect, false);
        button.onClick.AddListener(() => ChangeSpectatedPlayer(direction));
        return button;
    }

    private void UpdateSpectatorControls(MatchArena arena)
    {
        if (spectatorControls == null) return;
        bool show = arena.Playing && spectatorOwner != null && spectatorOwner.InMatchArena
            && !spectatorOwner.ArenaAlive && !(spectatorOwner.IsRaidBoss && !spectatorOwner.IsRaidBossIncarnated);
        spectatorControls.gameObject.SetActive(show);
        if (!show) return;
        previousSpectator.interactable = nextSpectator.interactable = spectatorCandidates.Count > 1;
        if (spectatedPlayer == null)
        {
            spectatorNotice.text = "暂无存活队友可观战";
            return;
        }
        int number = 0;
        foreach (NetworkFox player in arena.Players)
        {
            if (player == spectatorOwner || player.ArenaTeam != spectatorOwner.ArenaTeam) continue;
            number++;
            if (player == spectatedPlayer) break;
        }
        string name = spectatedPlayer.IsAiPlayer ? "AI 队友" : "队友";
        spectatorNotice.text = $"观战：{name} {number}  ·  生命 {Mathf.CeilToInt(spectatedPlayer.ArenaHealth / spectatedPlayer.ArenaMaxHealth * 100f)}%";
    }

    private void UpdatePlayer(NetworkFox player, Camera activeCamera, byte friendlyTeam)
    {
        if (!player.IsClient)
            return;
        if (!player.InMatchArena)
        {
            RemovePlayer(player);
            return;
        }
        SpriteRenderer art = player.CombatAnimator.Artwork;
        if (!players.TryGetValue(player, out PlayerView item))
        {
            var pivot = new GameObject("竞技场状态").transform;
            pivot.SetParent(player.transform, false);
            item = new PlayerView { Root = pivot, Material = art.sharedMaterial, WasAlive = player.ArenaAlive,
                Bar = Bar(pivot, "生命值底", 8),
                Trail = Bar(pivot, "掉血缓冲", 9),
                Fill = Bar(pivot, "生命值", 10), Silhouette = CreateSilhouette(art) };
            item.Trail.color = HealthTrailOrange;
            players.Add(player, item);
        }
        bool enemy = player.ArenaTeam != friendlyTeam;
        Color tint = enemy ? HealthRed : Blue;
        bool alive = player.ArenaAlive;
        item.Bar.enabled = item.Fill.enabled = alive;
        float hp = Mathf.Clamp01(player.ArenaHealth / player.ArenaMaxHealth);
        float trail = item.DamageTrail.Update(hp, player.ArenaMaxHealth, enemy && alive);
        item.Trail.enabled = enemy && alive && trail > hp;
        item.Bar.color = Ink;
        item.Fill.color = tint;
        SetBar(item.Bar, activeCamera, 0f, player.OverheadHealthBarHeight, 1.13f, NetworkFox.OverheadHealthBarThickness);
        if (item.Trail.enabled)
            SetBar(item.Trail, activeCamera, (trail - 1f) * .54f, player.OverheadHealthBarHeight, trail * 1.08f, .095f);
        SetBar(item.Fill, activeCamera, (hp - 1f) * .54f, player.OverheadHealthBarHeight, hp * 1.08f, .095f);
        if (player.IsAiPlayer && hud != null)
        {
            if (item.BotIcon == null)
                item.BotIcon = CreateBotIcon();
            item.BotIcon.enabled = alive;
            if (alive)
            {
                item.BotIcon.color = Color.Lerp(tint, Color.white, .35f);
                PlaceHudMarker(item.BotIcon, activeCamera, player.TrialPosition, player.OverheadHealthBarHeight + .70f);
            }
        }
        if (!alive && item.WasAlive && !(player.IsRaidBoss && !player.IsRaidBossIncarnated))
            SpriteDeathEffect.Play(art, parent: DeathEffects());
        if (art.enabled != alive)
            player.SetArenaBodyVisible(alive);
        art.sharedMaterial = alive && player.ArenaFlashing && flashMaterial != null ? flashMaterial : item.Material;
        if (item.Silhouette != null)
        {
            item.Silhouette.enabled = alive;
            item.Silhouette.sprite = art.sprite;
            item.Silhouette.flipX = art.flipX;
            item.Silhouette.flipY = art.flipY;
        }
        item.WasAlive = alive;
    }

    private Image CreateBotIcon()
    {
        if (robotHead == null)
            robotHead = CreatePixelIcon("像素机器人头像", RobotHeadPixels);
        var image = new GameObject("机器人标记", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
        RectTransform rect = image.rectTransform;
        rect.SetParent(hud, false);
        rect.anchorMin = rect.anchorMax = Vector2.one * .5f;
        rect.sizeDelta = new Vector2(20f, 16f);
        image.sprite = robotHead;
        image.raycastTarget = false;
        return image;
    }

    private SpriteRenderer CreateSilhouette(SpriteRenderer art)
    {
        if (silhouetteMaterial == null)
            return null;
        var silhouette = new GameObject("掩体后的角色剪影", typeof(SpriteRenderer)).GetComponent<SpriteRenderer>();
        silhouette.transform.SetParent(art.transform, false);
        silhouette.sharedMaterial = silhouetteMaterial;
        silhouette.sortingLayerID = art.sortingLayerID;
        silhouette.sortingOrder = art.sortingOrder - 1;
        silhouette.color = new Color32(40, 67, 83, 108);
        return silhouette;
    }

    private SpriteRenderer Bar(Transform parent, string name, int order)
    {
        var renderer = new GameObject(name, typeof(SpriteRenderer)).GetComponent<SpriteRenderer>();
        renderer.transform.SetParent(parent, false);
        renderer.sprite = solid;
        renderer.sortingOrder = order;
        return renderer;
    }

    private static void SetBar(SpriteRenderer bar, Camera camera, float x, float y, float w, float h)
    {
        bar.transform.localPosition = camera.transform.right * x + camera.transform.up * y - camera.transform.forward * .19f;
        bar.transform.rotation = camera.transform.rotation;
        bar.transform.localScale = new Vector3(w, h, 1f);
    }

    internal void RemovePlayer(NetworkFox player)
    {
        if (players.Remove(player, out PlayerView item))
        {
            SpriteRenderer art = player != null ? player.CombatAnimator.Artwork : null;
            if (art != null)
            {
                player.SetArenaBodyVisible(true);
                art.sharedMaterial = item.Material;
            }
            if (item.Root != null)
                Object.Destroy(item.Root.gameObject);
            if (item.Silhouette != null)
                Object.Destroy(item.Silhouette.gameObject);
            if (item.BotIcon != null)
                Object.Destroy(item.BotIcon.gameObject);
        }
    }

    private void UpdateHud(Camera activeCamera, NetworkFox player, MatchArena arena)
    {
        if (canvas == null)
        {
            canvas = GameObject.Find("HUD")?.GetComponent<Canvas>();
            if (canvas == null)
                return;
            hudFont = canvas.GetComponent<HudLanguage>()?.ChineseFont ?? Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            hud = new GameObject("竞技场 HUD", typeof(RectTransform)).GetComponent<RectTransform>();
            hud.SetParent(canvas.transform, false);
            hud.anchorMin = Vector2.zero;
            hud.anchorMax = Vector2.one;
            hud.offsetMin = hud.offsetMax = Vector2.zero;
            BuildLowHealthVignette();
            portal = Label("竞技场入口", 18, new Vector2(490, 69), TextAnchor.MiddleCenter, Vector2.one * .5f, Vector2.zero);
            portal.supportRichText = false;
            practiceLink = Label("试炼场通行", 18, new Vector2(240, 40), TextAnchor.MiddleCenter, Vector2.one * .5f, Vector2.zero);
            result = Label("竞技场结果", 38, new Vector2(300, 105), TextAnchor.MiddleCenter, new Vector2(.5f, .64f), Vector2.zero);
            var title = canvas.transform.Find("Title") as RectTransform;
            float leftInset = title != null ? hud.InverseTransformPoint(title.TransformPoint(title.rect.min)).x - hud.rect.xMin : 42f;
            BuildRoundHud(leftInset);
            dodgeDisplay?.Dispose();
            dodgeDisplay = new DodgeChargeDisplay(hud, leftInset);
            BuildSpectatorControls();
        }
        ArenaRound state = arena.Round;
        bool connected = player != null;
        bool inside = connected && player.InMatchArena;
        bool nearRaid = connected && !inside && Vector2.Distance(player.TrialPosition, ArenaMap.RaidPortal) <= ArenaMap.PortalNoticeRadius;
        bool near = nearRaid || (connected && !inside && Vector2.Distance(player.TrialPosition, ArenaMap.Portal) <= ArenaMap.PortalNoticeRadius);
        Vector2 trialPortal = CapitalLayout.Entrances[CapitalLayout.TrialEntrance].Center;
        bool inSurvival = connected && player.IsInSurvivalTrial;
        bool nearTrial = connected && !inside && !inSurvival && !player.InTdMatch && !player.IsInChallenge
            && Vector2.Distance(player.TrialPosition, trialPortal) <= ArenaMap.PortalNoticeRadius;
        practiceLink.gameObject.SetActive(inSurvival || nearTrial);
        if (inSurvival)
        {
            practiceLink.text = $"试炼场　生命 {Mathf.CeilToInt(player.SurvivalHealth)} / {Mathf.CeilToInt(player.SurvivalMaxHealth)}　Esc 退出";
            PlaceHudMarker(practiceLink, activeCamera, player.TrialPosition, 2.05f);
        }
        else if (nearTrial)
        {
            double until = player.SurvivalEntranceAt;
            practiceLink.text = until > 0d ? $"试炼场 · {Mathf.Clamp(Mathf.CeilToInt((float)(until - player.ArenaTime)), 1, 3)} 秒"
                : "试炼场 · 进圈停留 3 秒";
            PlaceHudMarker(practiceLink, activeCamera, trialPortal, 2.35f);
        }
        UpdateLowHealthVignette(player, arena.Playing);
        UpdateBuffLabel(player, arena.Playing);
        portal.gameObject.SetActive(near);
        if (inside != roundHud.gameObject.activeSelf)
        {
            roundHud.gameObject.SetActive(inside);
            if (!inside)
            {
                blueTeam.Reset();
                redTeam.Reset();
            }
        }
        bool showResult = inside && state.Phase == ArenaPhase.Results && arena.FinishAge >= ArenaFinishPresentation.RevealAt;
        result.gameObject.SetActive(showResult);
        if (near)
        {
            bool matchingCountdown = (state.GameMode == ArenaGameMode.BossRaid) == nearRaid;
            int gathered = nearRaid ? state.RaidGathered : state.Ready;
            string status = state.Phase switch
            {
                ArenaPhase.Countdown when matchingCountdown => Mathf.Clamp(Mathf.CeilToInt((float)(state.Until - player.ArenaTime)), 1, 3).ToString(),
                ArenaPhase.RaidPrep or ArenaPhase.Playing or ArenaPhase.Results => "对局进行中",
                _ => state.Total <= 1 ? string.Empty : $"集合 {gathered} / {state.Total}"
            };
            if (nearRaid && state.Phase == ArenaPhase.Lobby && state.Total > MatchArena.RaidCapacity)
                status = $"讨伐最多 {MatchArena.RaidCapacity} 名玩家";
            if (!nearRaid && state.Phase == ArenaPhase.Lobby && state.AdmissionNotice.Length != 0)
                status = state.AdmissionNotice.ToString();
            string heading = nearRaid ? "魔王讨伐 (1vN)"
                : arena.FreeMode ? "竞技场 · 自由模式" : "竞技场 · 竞技模式";
            portal.text = status.Length == 0 ? heading : heading + "\n" + status;
            PlaceHudMarker(portal, activeCamera, nearRaid ? ArenaMap.RaidPortal : ArenaMap.Portal, 2.35f);
        }
        if (inside)
        {
            waveLabel.enabled = state.GameMode != ArenaGameMode.BossRaid;
            bool spawningStopped = state.PoisonStartedAt > 0d;
            if (renderedWave != state.Wave || renderedSpawningStopped != spawningStopped)
            {
                renderedWave = state.Wave;
                renderedSpawningStopped = spawningStopped;
                waveLabel.text = state.Wave == 0 ? "野怪待刷新"
                    : spawningStopped ? $"野怪第 {state.Wave} 波 · 刷怪已停止" : $"野怪第 {state.Wave} 波";
            }
            blueTeam.Update(arena.Players, player.ArenaTeam);
            redTeam.Update(arena.Players, (byte)(3 - player.ArenaTeam));
            if (showResult)
            {
                float reveal = Mathf.Clamp01((float)(arena.FinishAge - ArenaFinishPresentation.RevealAt) / .22f);
                Color tint = state.Winner == 0 ? Ink : state.Winner == 1 ? Blue : Orange;
                result.color = WithAlpha(tint, Mathf.SmoothStep(0f, 1f, reveal));
                result.rectTransform.localScale = Vector3.one * Mathf.Lerp(1.10f, 1f, Mathf.SmoothStep(0f, 1f, reveal));
                int seconds = Mathf.Clamp(Mathf.CeilToInt((float)(state.Until - player.ArenaTime)), 1, 3);
                if (renderedResultSeconds != seconds || renderedWinner != state.Winner || renderedResultTeam != player.ArenaTeam)
                {
                    renderedResultSeconds = seconds;
                    renderedWinner = state.Winner;
                    renderedResultTeam = player.ArenaTeam;
                    string outcome = state.Winner == 0 ? "平局" : state.Winner == player.ArenaTeam ? "胜利" : "失败";
                    result.text = $"{outcome}\n<size=17>{seconds} 秒后返回原场地</size>";
                }
            }
        }
        bool down = inside && !player.ArenaAlive;
        int dodgeCap = player != null ? player.DodgeCount : NetworkFox.DodgeCapacity;
        bool showCharges = connected && !player.InTdMatch && !down && dodgeCap > 0;
        dodgeDisplay.Root.gameObject.SetActive(showCharges);
        if (showCharges)
            dodgeDisplay.Update(player.DodgeStatus, dodgeCap, player.ArenaTime, inside);
    }

    private void BuildLowHealthVignette()
    {
        if (lowHealthMask == null)
        {
            const int size = 128;
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                Vector2 point = new(Mathf.Abs((x + .5f) * 2f / size - 1f), Mathf.Abs((y + .5f) * 2f / size - 1f));
                float edge = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.74f, 1f, Mathf.Max(point.x, point.y)));
                float falloff = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.67f, 1.26f, point.magnitude));
                byte alpha = (byte)Mathf.RoundToInt((.44f * edge + .56f * falloff) * 255f);
                pixels[y * size + x] = new Color32(255, 255, 255, alpha);
            }

            lowHealthMask = new Texture2D(size, size, TextureFormat.RGBA32, false)
                { name = "残血渐变遮罩", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            lowHealthMask.SetPixels32(pixels);
            lowHealthMask.Apply(false, true);
        }

        lowHealthVignette = new GameObject("残血红边", typeof(RectTransform), typeof(RawImage)).GetComponent<RawImage>();
        RectTransform rect = lowHealthVignette.rectTransform;
        rect.SetParent(hud, false);
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
        lowHealthVignette.texture = lowHealthMask;
        lowHealthVignette.raycastTarget = false;
        lowHealthVignette.enabled = false;
    }

    private void UpdateLowHealthVignette(NetworkFox player, bool playing)
    {
        if (!playing || player == null || !player.ArenaAlive)
        {
            lowHealthOpacity = 0f;
            lowHealthVignette.enabled = false;
            return;
        }

        const float lowHealthThreshold = .30f;
        float healthFraction = Mathf.Clamp01(player.ArenaHealth / player.ArenaMaxHealth);
        float intensity = Mathf.Sqrt(Mathf.InverseLerp(lowHealthThreshold, .04f, healthFraction));
        float pulse = .93f + .07f * Mathf.Sin(Time.unscaledTime * 4.2f);
        lowHealthOpacity = Mathf.MoveTowards(lowHealthOpacity, intensity * pulse * .65f, Time.unscaledDeltaTime * 2.6f);
        lowHealthVignette.enabled = lowHealthOpacity > 0f;
        if (lowHealthVignette.enabled)
            lowHealthVignette.color = new Color(.85f, .055f, .12f, lowHealthOpacity);
    }

    private void BuildRoundHud(float inset)
    {
        renderedWave = -1;
        renderedResultSeconds = -1;
        buffLabelInitialized = false;
        roundHud = new GameObject("比赛顶部状态", typeof(RectTransform)).GetComponent<RectTransform>();
        roundHud.SetParent(hud, false);
        roundHud.anchorMin = Vector2.zero;
        roundHud.anchorMax = Vector2.one;
        roundHud.offsetMin = roundHud.offsetMax = Vector2.zero;
        roundHud.gameObject.SetActive(false);

        waveLabel = RoundLabel("野怪波次", 20, TextAnchor.MiddleCenter, .5f, 0f, 284f, new Color32(246, 234, 213, 255));
        buffLabel = RoundLabel("野怪增益", 16, TextAnchor.MiddleCenter, .5f, 0f, 360f, Color.white);
        buffLabel.rectTransform.anchoredPosition -= new Vector2(0f, 29f);
        if (deathSkull == null)
            deathSkull = CreatePixelIcon("队员死亡骷髅头 A", DeathSkullPixels);
        float rowCenter = waveLabel.rectTransform.anchoredPosition.y - waveLabel.rectTransform.sizeDelta.y * .5f;
        for (byte team = 1; team <= 2; team++)
        {
            bool left = team == 1;
            var teamRoot = new GameObject(left ? "蓝队状态" : "红队状态", typeof(RectTransform)).GetComponent<RectTransform>();
            teamRoot.SetParent(roundHud, false);
            teamRoot.anchorMin = teamRoot.anchorMax = new Vector2(left ? 0f : 1f, 1f);
            teamRoot.pivot = new Vector2(left ? 0f : 1f, .5f);
            teamRoot.anchoredPosition = new Vector2(left ? inset : -inset, rowCenter);
            teamRoot.sizeDelta = new Vector2(100f, waveLabel.rectTransform.sizeDelta.y);
            var display = new TeamHealthDisplay(teamRoot, solid, deathSkull, left,
                left ? new Color32(100, 165, 218, 255) : new Color32(217, 112, 126, 255));
            if (left) blueTeam = display;
            else redTeam = display;
        }
    }

    private void UpdateBuffLabel(NetworkFox player, bool playing)
    {
        bool show = playing && player != null && player.ArenaAlive;
        bool changed = !buffLabelInitialized;
        double now = show ? player.ArenaTime : 0d;
        for (int index = 0; index < BuffIcons.Length; index++)
        {
            ArenaPickupKind kind = BuffIcons[index].Kind;
            byte layers = show ? player.MonsterBuffLayers(kind) : (byte)0;
            double remaining = show ? player.MonsterBuffRemaining(kind, now) : 0d;
            int seconds = double.IsPositiveInfinity(remaining) ? 0 : (int)System.Math.Ceiling(remaining);
            if (renderedBuffs[index] != (layers, seconds)) changed = true;
            renderedBuffs[index] = (layers, seconds);
        }
        if (!changed) return;
        buffLabelInitialized = true;
        string caption = string.Empty;
        for (int index = 0; index < BuffIcons.Length; index++)
        {
            var (layers, seconds) = renderedBuffs[index];
            if (layers == 0 && seconds == 0) continue;
            var icon = BuffIcons[index];
            if (caption.Length != 0) caption += "    ";
            string duration = seconds > 0 ? $" {seconds}s" : "";
            caption += $"<color=#{ColorUtility.ToHtmlStringRGB(RewardColor(icon.Kind))}>{icon.Label}{BuffLayerNumerals[layers]}{duration}</color>";
        }
        buffLabel.enabled = caption.Length != 0;
        buffLabel.text = caption;
    }

    internal static Color RewardColor(ArenaPickupKind kind) => kind switch
    {
        ArenaPickupKind.Health => new Color32(78, 198, 106, 255),
        ArenaPickupKind.MoveSpeed => new Color32(74, 198, 233, 255),
        ArenaPickupKind.Damage => new Color32(242, 138, 69, 255),
        ArenaPickupKind.AttackSpeed => new Color32(189, 126, 246, 255),
        _ => MonsterTop
    };

    private Text RoundLabel(string name, int size, TextAnchor alignment, float anchor, float x, float width, Color color)
    {
        Vector2 top = new(anchor, 1f);
        Text text = Label(name, size, new Vector2(width, 27f), alignment, top, new Vector2(x, -28f));
        text.rectTransform.SetParent(roundHud, false);
        text.rectTransform.pivot = top;
        text.fontStyle = FontStyle.Bold;
        text.color = color;
        text.GetComponent<UnityEngine.UI.Outline>().effectColor = new Color32(16, 26, 36, 235);
        return text;
    }

    private sealed class TeamHealthDisplay
    {
        private const float BlockSize = 24f;
        private const float BlockGap = 6f;
        private static readonly Color32 TrackColor = new(31, 41, 51, 255);

        private sealed class Block
        {
            internal readonly Image Frame, Track, Trail, Fill, Skull;
            internal HealthDamageTrail DamageTrail;

            internal Block(Image frame, Image track, Image trail, Image fill, Image skull)
            {
                Frame = frame;
                Track = track;
                Trail = trail;
                Fill = fill;
                Skull = skull;
            }
        }

        private readonly RectTransform root;
        private readonly Sprite solid;
        private readonly Sprite skull;
        private readonly bool left;
        private readonly Color borderColor;
        private byte renderedTeam;
        private readonly List<NetworkFox> members = new(FoxRoom.Capacity / 2);
        private readonly List<Block> blocks = new(FoxRoom.Capacity / 2);

        internal TeamHealthDisplay(RectTransform root, Sprite solid, Sprite skull, bool left, Color borderColor)
        {
            this.root = root;
            this.solid = solid;
            this.skull = skull;
            this.left = left;
            this.borderColor = borderColor;
        }

        internal void Update(IReadOnlyList<NetworkFox> roster, byte team)
        {
            if (renderedTeam != team)
            {
                Reset();
                renderedTeam = team;
            }
            for (int i = members.Count - 1; i >= 0; i--)
            {
                if (members[i] != null && members[i].IsRaidBoss && !members[i].IsRaidBossIncarnated)
                {
                    Reset();
                    break;
                }
            }
            // Keep each member's block in place for the round, including after death or disconnect.
            foreach (NetworkFox player in roster)
            {
                if (player == null || !player.IsSpawned || (player.IsRaidBoss && !player.IsRaidBossIncarnated) || player.ArenaTeam != team || members.Contains(player))
                    continue;
                int index = members.Count;
                if (index == blocks.Count)
                    blocks.Add(CreateBlock(index));
                members.Add(player);
                blocks[index].Frame.gameObject.SetActive(true);
            }

            for (int index = 0; index < members.Count; index++)
            {
                NetworkFox player = members[index];
                Block block = blocks[index];
                bool alive = player != null && player.IsSpawned && player.ArenaTeam == team && player.ArenaAlive;
                block.Frame.color = alive ? borderColor : Color.clear;
                block.Track.color = alive ? (Color)TrackColor : Color.clear;
                float hp = alive ? Mathf.Clamp01(player.ArenaHealth / player.ArenaMaxHealth) : 0f;
                block.Fill.fillAmount = hp;
                float trail = block.DamageTrail.Update(hp, alive ? player.ArenaMaxHealth : 0f, !left && alive);
                block.Trail.enabled = !left && alive && trail > hp;
                block.Trail.fillAmount = trail;
                block.Skull.enabled = !alive;
            }
        }

        internal void Reset()
        {
            members.Clear();
            foreach (Block block in blocks)
            {
                block.DamageTrail = default;
                block.Frame.gameObject.SetActive(false);
            }
        }

        private Block CreateBlock(int index)
        {
            Image frame = AddImage("队员状态", root);
            RectTransform frameRect = frame.rectTransform;
            frameRect.anchorMin = frameRect.anchorMax = frameRect.pivot = new Vector2(left ? 0f : 1f, .5f);
            frameRect.anchoredPosition = new Vector2((left ? 1f : -1f) * index * (BlockSize + BlockGap), 0f);
            frameRect.sizeDelta = Vector2.one * BlockSize;

            Image track = AddImage("生命值底", frameRect);
            track.rectTransform.anchorMin = Vector2.zero;
            track.rectTransform.anchorMax = Vector2.one;
            track.rectTransform.offsetMin = Vector2.one * 2f;
            track.rectTransform.offsetMax = -Vector2.one * 2f;
            Image trail = AddFill("掉血缓冲", track.rectTransform, HealthTrailOrange);
            Image fill = AddFill("生命值", track.rectTransform, left ? Blue : HealthRed);
            Image death = AddImage("死亡骷髅头", track.rectTransform);
            death.sprite = skull;
            death.color = Color.white;
            death.rectTransform.anchorMin = death.rectTransform.anchorMax = Vector2.one * .5f;
            death.rectTransform.sizeDelta = Vector2.one * 24f;
            death.enabled = false;
            return new Block(frame, track, trail, fill, death);
        }

        private Image AddFill(string name, RectTransform parent, Color color)
        {
            Image fill = AddImage(name, parent);
            fill.rectTransform.anchorMin = Vector2.zero;
            fill.rectTransform.anchorMax = Vector2.one;
            fill.rectTransform.offsetMin = fill.rectTransform.offsetMax = Vector2.zero;
            fill.color = color;
            fill.type = Image.Type.Filled;
            fill.fillMethod = Image.FillMethod.Vertical;
            fill.fillOrigin = (int)Image.OriginVertical.Bottom;
            return fill;
        }

        private Image AddImage(string name, RectTransform parent)
        {
            var image = new GameObject(name, typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            image.rectTransform.SetParent(parent, false);
            image.sprite = solid;
            image.raycastTarget = false;
            return image;
        }
    }

    private sealed class DodgeChargeDisplay
    {
        private const float ReadyFlashTime = .14f;
        private const float IconWidth = 21f;
        private const float OutlineWidth = 1.25f;
        private const float IconSpacing = 31f;
        private static readonly Color32 EmptyColor = new(38, 53, 48, 215);
        private static readonly Color32 ChargeColor = new(255, 204, 66, 255);
        private static readonly Color32 FlashColor = new(255, 253, 212, 255);
        private static readonly Color32 ArenaOutline = new(238, 244, 212, 230);
        private static readonly Color32 TrailOutline = new(234, 198, 138, 240);
        private static readonly string[] LightningPixels =
        {
            "........####...",
            ".......#####...",
            "......#####....",
            ".....#####.....",
            "....#####......",
            "...#####.......",
            "..#####........",
            ".############..",
            "#############..",
            "..##########...",
            ".....######....",
            "....######.....",
            "....#####......",
            "...#####.......",
            "...####........",
            "..####.........",
            "..###..........",
            ".###...........",
            ".##............",
            ".#............."
        };

        internal readonly RectTransform Root;
        private readonly Image[] backgrounds = new Image[NetworkFox.MaxDodgeCapacity];
        private readonly Image[] fills = new Image[NetworkFox.MaxDodgeCapacity];
        private readonly Outline[] outlines = new Outline[NetworkFox.MaxDodgeCapacity];
        private readonly Sprite lightning;
        private bool arenaPalette;

        internal DodgeChargeDisplay(Transform parent, float leftInset)
        {
            Root = new GameObject("闪避充能", typeof(RectTransform)).GetComponent<RectTransform>();
            Root.SetParent(parent, false);
            Root.anchorMin = Root.anchorMax = Vector2.zero;
            Root.anchoredPosition = new Vector2(leftInset + IconWidth * .5f + OutlineWidth, 34f);
            lightning = CreatePixelIcon("闪避闪电", LightningPixels);

            for (int index = 0; index < fills.Length; index++)
            {
                Vector2 position = new(index * IconSpacing, 0f);
                Image empty = CreateImage($"闪电槽 {index + 1}", position, EmptyColor);
                var outline = empty.gameObject.AddComponent<UnityEngine.UI.Outline>();
                outline.effectColor = TrailOutline;
                outline.effectDistance = new Vector2(OutlineWidth, -OutlineWidth);
                outline.useGraphicAlpha = false;
                backgrounds[index] = empty;
                outlines[index] = outline;

                Image fill = CreateImage("充能", position, ChargeColor);
                fill.type = Image.Type.Filled;
                fill.fillMethod = Image.FillMethod.Vertical;
                fill.fillOrigin = (int)Image.OriginVertical.Bottom;
                fills[index] = fill;
            }
        }

        internal void Update(DodgeAvailability status, int capacity, double now, bool inArena)
        {
            if (arenaPalette != inArena)
            {
                arenaPalette = inArena;
                foreach (Outline outline in outlines)
                    outline.effectColor = inArena ? ArenaOutline : TrailOutline;
            }
            int limit = Mathf.Clamp(capacity, 0, fills.Length);
            Color charged = inArena ? ChargeColor : MoonlightHudStyle.Gold;
            for (int index = 0; index < fills.Length; index++)
            {
                bool active = index < limit;
                if (backgrounds[index].gameObject.activeSelf != active)
                {
                    backgrounds[index].gameObject.SetActive(active);
                    fills[index].gameObject.SetActive(active);
                }
                if (!active) continue;
                Image fill = fills[index];
                SkillCooldown cooldown = status.Cooldown(index);
                float progress = cooldown.Progress(now);
                float readyAge = (float)(now - (cooldown.StartedAt + cooldown.Duration));
                float flash = cooldown.Duration > 0f && readyAge >= 0f
                    ? 1f - Mathf.Clamp01(readyAge / ReadyFlashTime) : 0f;
                fill.fillAmount = progress;
                fill.color = Color.Lerp(charged, FlashColor, flash);
            }
        }

        private Image CreateImage(string name, Vector2 position, Color color)
        {
            var image = new GameObject(name, typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            RectTransform rect = image.rectTransform;
            rect.SetParent(Root, false);
            rect.anchoredPosition = position;
            rect.sizeDelta = new Vector2(IconWidth, 28f);
            image.sprite = lightning;
            image.color = color;
            image.raycastTarget = false;
            return image;
        }

        internal void Dispose()
        {
            Object.Destroy(lightning.texture);
            Object.Destroy(lightning);
        }
    }

    internal static Sprite CreatePixelIcon(string name, IReadOnlyList<string> shape)
    {
        int width = shape[0].Length, height = shape.Count;
        var pixels = new Color32[width * height];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
            pixels[y * width + x] = shape[height - 1 - y][x] switch
            {
                '#' => new Color32(255, 255, 255, 255),
                '+' => new Color32(54, 59, 72, 255),
                'B' => new Color32(255, 246, 222, 255),
                'S' => new Color32(233, 202, 166, 255),
                'E' => new Color32(38, 26, 48, 255),
                _ => default
            };

        var texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
            { name = name, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
        texture.SetPixels32(pixels);
        texture.Apply(false, true);
        return Sprite.Create(texture, new Rect(0, 0, width, height), Vector2.one * .5f, width, 0, SpriteMeshType.FullRect);
    }

    private Text Label(string name, int size, Vector2 bounds, TextAnchor alignment, Vector2 anchor, Vector2 position)
    {
        var text = new GameObject(name, typeof(RectTransform), typeof(Text), typeof(UnityEngine.UI.Outline)).GetComponent<Text>();
        var rect = text.rectTransform;
        rect.SetParent(hud, false);
        rect.anchorMin = rect.anchorMax = anchor;
        rect.anchoredPosition = position;
        rect.sizeDelta = bounds;
        text.font = hudFont;
        text.fontSize = size;
        text.color = Ink;
        text.alignment = alignment;
        text.raycastTarget = false;
        var outline = text.GetComponent<UnityEngine.UI.Outline>();
        outline.effectColor = new Color32(247, 249, 245, 195);
        outline.effectDistance = new Vector2(1f, -1f);
        return text;
    }

    private void PlaceHudMarker(Graphic marker, Camera activeCamera, Vector2 point, float height)
    {
        Vector3 screen = activeCamera.WorldToScreenPoint((Vector3)point + activeCamera.transform.up * height);
        if (RectTransformUtility.ScreenPointToLocalPointInRectangle(hud, screen,
            canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera, out Vector2 position))
            marker.rectTransform.anchoredPosition = position;
    }

    internal void ReceiveMonsters(ArenaMonsterSnapshot[] state)
    {
        if (material == null)
            return;
        foreach (MonsterView display in monsters.Values)
            display.Seen = false;
        foreach (ArenaMonsterSnapshot update in state)
        {
            if (deadMonsters.Contains(update.Id))
                continue;
            if (!monsters.TryGetValue(update.Id, out MonsterView display))
            {
                Mesh mesh = monsterLooks[update.Reward].Mesh;
                display = monsterPool.Count != 0 ? monsterPool.Pop() : BuildMonsterView(mesh);
                display.Object.GetComponent<MeshFilter>().sharedMesh = mesh;
                display.Object.transform.position = update.Position;
                display.FlashUntil = monsterFlashes.Remove(update.Id, out double flash) ? flash : 0d;
                display.Object.SetActive(true);
                monsters.Add(update.Id, display);
            }
            display.Target = update.Position;
            display.Health = update.HealthPercent * .01f;
            display.Seen = true;
        }
        removed.Clear();
        foreach (var item in monsters)
            if (!item.Value.Seen)
            {
                removed.Add(item.Key);
            }
        foreach (uint id in removed)
            RemoveMonster(id);
    }

    private MonsterView BuildMonsterView(Mesh mesh)
    {
        GameObject item = DrawMesh("竞技场野怪", mesh, 4);
        var shadow = new GameObject("野怪贴地投影", typeof(MeshFilter), typeof(MeshRenderer));
        shadow.transform.SetParent(item.transform, false);
        RenderMesh(shadow, monsterShadowMesh, 3);
        var bar = Bar(item.transform, "怪物血条底", 8);
        var fill = Bar(item.transform, "怪物血条", 9);
        bar.color = Ink;
        fill.color = DamageRed;
        return new MonsterView { Object = item, Body = item.GetComponent<MeshRenderer>(), Bar = bar, Fill = fill };
    }

    private void RemoveMonster(uint id)
    {
        if (!monsters.Remove(id, out MonsterView display))
            return;
        if (display.Object == null)
            return;
        display.Object.SetActive(false);
        monsterPool.Push(display);
    }

    private void UpdatePickups(MatchArena arena, Camera activeCamera)
    {
        NetworkList<ArenaPickup> packs = arena.Round.Phase is ArenaPhase.Playing or ArenaPhase.Results
            ? arena.Pickups : null;
        int count = packs?.Count ?? 0;
        if (count > 0)
        {
            while (pickups.Count < count)
            {
                var anchor = new GameObject("掉落物地面落点").transform;
                anchor.SetParent(fieldVisuals, false);
                var art = Bar(anchor, "野怪掉落", 5);
                pickups.Add(art);
                pickupAnchors.Add(anchor);
                pickupShadows.Add(new GroundShadow(anchor, art, .62f));
            }

            double now = NetworkManager.Singleton.ServerTime.Time;
            for (int index = 0; index < count; index++)
            {
                ArenaPickup pack = packs[index];
                double age = System.Math.Max(0d, now - (pack.ReadyAt - MatchArena.PickupDropDelay));
                int frame = (int)(age / .16) % 2;
                SpriteRenderer renderer = pickups[index];
                if (pack.Kind == ArenaPickupKind.Health)
                {
                    if (healthPackFrames == null) BuildHealthPackFrames();
                    renderer.sprite = healthPackFrames[frame];
                    renderer.color = Color.white;
                    renderer.transform.localScale = Vector3.one;
                }
                else
                {
                    bool hasFrames = buffSprites.TryGetValue(pack.Kind, out Sprite[] frames);
                    renderer.sprite = hasFrames ? frames[frame] : solid;
                    renderer.color = hasFrames ? Color.white : RewardColor(pack.Kind);
                    renderer.transform.localScale = Vector3.one * .76f;
                }
                float lift = pack.Kind == ArenaPickupKind.Health ? frame * .06f : (1f + Mathf.Sin((float)age * 6f)) * .06f;
                // Move the ground parent before placing the floating child in world space.
                pickupAnchors[index].position = pack.Position;
                renderer.transform.SetPositionAndRotation((Vector3)pack.Position + activeCamera.transform.up * (.57f + lift),
                    activeCamera.transform.rotation);
                renderer.enabled = true;
                GroundShadow shadow = pickupShadows[index];
                shadow.SetFrame(renderer.sprite, renderer.flipX, renderer.flipY);
                shadow.SetProjection(renderer.transform.localScale.x, .57f + lift);
                shadow.SetVisible(true);
            }
        }
        for (int index = count; index < pickups.Count; index++)
        {
            pickups[index].enabled = false;
            pickupShadows[index].SetVisible(false);
        }
    }

    private void LoadBuffSprites()
    {
        const int size = 24;
        const int frameCount = 2;
        Texture2D texture = Resources.Load<Texture2D>("Maps/ArenaBuffPickups");
        if (texture == null || texture.width != size * frameCount || texture.height != size * BuffIcons.Length)
            return;

        for (int row = 0; row < BuffIcons.Length; row++)
        {
            var icon = BuffIcons[row];
            int y = (BuffIcons.Length - 1 - row) * size;
            var frames = new Sprite[frameCount];
            for (int frame = 0; frame < frames.Length; frame++)
            {
                frames[frame] = Sprite.Create(texture, new Rect(frame * size, y, size, size), Vector2.one * .5f,
                    size, 0, SpriteMeshType.FullRect);
                frames[frame].name = $"{icon.Label}掉落 {frame + 1}";
            }
            buffSprites.Add(icon.Kind, frames);
        }
    }

    private void BuildHealthPackFrames()
    {
        int size = HealthPackPixels.Length;
        healthPackTexture = new Texture2D(size * 2, size, TextureFormat.RGBA32, false)
        {
            filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp
        };
        healthPackFrames = new Sprite[2];
        var pixels = new Color32[size * size * healthPackFrames.Length];
        for (int frame = 0; frame < healthPackFrames.Length; frame++)
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            char shade = HealthPackPixels[size - 1 - y][x];
            Color32 color = shade switch
            {
                '#' => new(13, 75, 47, 255),
                'G' => frame == 0 ? new(35, 156, 78, 255) : new(49, 182, 89, 255),
                'L' => frame == 0 ? new(86, 227, 117, 255) : new(143, 247, 124, 255),
                'H' => new(209, 255, 169, 255),
                _ => default
            };
            if (frame == 1 && ((x == 2 && y is 10 or 11) || (x is 1 or 3 && y == 10) || (x == 10 && y == 2)))
                color = new Color32(137, 218, 58, 255);
            pixels[y * healthPackTexture.width + frame * size + x] = color;
        }
        healthPackTexture.SetPixels32(pixels);
        healthPackTexture.Apply(false, true);
        for (int frame = 0; frame < healthPackFrames.Length; frame++)
            healthPackFrames[frame] = Sprite.Create(healthPackTexture, new Rect(frame * size, 0, size, size),
                Vector2.one * .5f, 17f, 0, SpriteMeshType.FullRect);
    }

    internal Transform MonsterAnchor(uint id) => monsters.TryGetValue(id, out var actor) ? actor.Object.transform : null;

    internal float ClipBlinkAgainstMonsters(Vector2 origin, Vector2 heading, float limit, float moverRadius)
    {
        foreach (MonsterView actor in monsters.Values)
        {
            if (actor.Object == null || !actor.Object.activeSelf || actor.Health <= 0f) continue;
            Vector2 offset = (Vector2)actor.Object.transform.position - origin;
            if (Vector2.Dot(offset, heading) <= 0f) continue;
            if (FormCombatGeometry.TryBulletContact(offset, heading, limit, moverRadius + ArenaMap.MonsterRadius, out float hit))
                limit = Mathf.Min(limit, Mathf.Max(0f, hit - .015f));
        }
        return limit;
    }

    internal bool HasPassableMonster(Vector2 origin, float bombRadius, FormEffectsView effects, double now)
    {
        float reach = bombRadius + ArenaMap.MonsterRadius;
        float reachSq = reach * reach;
        foreach (var pair in monsters)
        {
            MonsterView actor = pair.Value;
            if (actor == null || actor.Health <= 0f || actor.Object == null || !actor.Object.activeSelf) continue;
            if (effects != null && effects.HasActiveBomb(FormCombatWorld.Monster(pair.Key), now)) continue;
            Vector2 pos = actor.Object.transform.position;
            if ((pos - origin).sqrMagnitude > reachSq) continue;
            if (ArenaMap.Clear(origin, pos)) return true;
        }
        return false;
    }
    internal void StopFormShot(uint id) => effects?.StopShot(id);
    internal void ClearFormShots() => effects?.ClearModernShots();

    internal void ShowAttack(FoxAnimator attacker, FormAttack skill, bool ranged, byte facing, uint id,
        Vector2 origin, Vector2 direction, float duration)
    {
        if (material == null)
            return;
        effects ??= new TrialCombatEffects(root);
        if (skill == FormCombat.OriginalFox.melee)
        {
            float reach = skill.MeleePlacement(FoxAnimator.ProjectAttackDirection(direction, attacker.ArtRotation)).EffectReach;
            effects.FoxClaw(attacker, direction, reach, skill.angle);
        }
        else
            effects.FormEffect(skill, ranged, facing, id, origin, direction, duration, attacker);
    }

    internal void ShowImpact(ArenaImpact hit, ulong localClient)
    {
        if (material == null)
            return;
        effects ??= new TrialCombatEffects(root);
        effects.Hit(hit.Point, hit.Direction, hit.Style, hit.Shot, hit.StopShot, hit.Damage);
        bool impact = hit.Style != TrialAttackStyle.DamageTick;
        if (impact)
        {
            foreach (NetworkFox player in players.Keys)
            {
                if (player.CombatId == hit.Victim && !hit.Lethal)
                    player.FlashArenaHit();
                if (player.CombatId == hit.Attacker)
                {
                    player.HoldArenaAttack(MatchArena.DirectHitStop);
                    effects.HoldMelee(player.transform, MatchArena.DirectHitStop);
                }
            }
        }
        if (hit.Attacker == localClient || hit.Victim == localClient)
            camera?.Shake(TrialCombatEffects.HitShake(hit.Style, hit.Damage, .065f), .11f);

        double now = VisualNow;
        if (hit.Monster != 0)
        {
            if (hit.Lethal && deadMonsters.Add(hit.Monster))
            {
                Vector2 position = monsters.TryGetValue(hit.Monster, out MonsterView monster)
                    ? (Vector2)monster.Object.transform.position : hit.Target;
                DissolveMonster(position, hit.Direction, hit.MonsterReward);
                monsterFlashes.Remove(hit.Monster);
                RemoveMonster(hit.Monster);
            }
            else if (impact && monsters.TryGetValue(hit.Monster, out MonsterView monster))
                monster.FlashUntil = now + .105d;
            else if (impact && !deadMonsters.Contains(hit.Monster))
                monsterFlashes[hit.Monster] = now + .105d;
        }

        ShowDamage(hit.Target, hit.Damage, hit.Monster == 0 ? 1.65f : 1.12f, wholeNumber: true);
    }

    internal void ShowDamage(Vector2 position, float damage, float height, bool wholeNumber)
    {
        if (hud == null || damage <= 0f)
            return;
        Text label = damagePool.Count > 0 ? damagePool.Pop()
            : Label("伤害数值", 23, new Vector2(100, 34), TextAnchor.MiddleCenter, Vector2.one * .5f, Vector2.zero);
        label.text = wholeNumber
            ? $"-{System.Math.Round(damage, System.MidpointRounding.AwayFromZero):0}"
            : $"-{damage:0.##}";
        label.color = DamageRed;
        label.fontStyle = FontStyle.Bold;
        label.gameObject.SetActive(false);
        damageNumbers.Add(new FloatingDamage { Text = label, Position = position,
            Height = height, Start = VisualNow, Tint = DamageRed });
    }

    private void UpdateBuffArrows(Camera camera, bool playing)
    {
        Quaternion rotation = camera.transform.rotation;
        foreach (var entry in players)
        {
            NetworkFox player = entry.Key;
            PlayerView display = entry.Value;
            bool show = playing && player != null && player.IsSpawned && player.ArenaAlive;
            double now = show ? player.ArenaTime : 0d;
            for (int index = 0; index < BuffIcons.Length; index++)
            {
                ArenaPickupKind kind = BuffIcons[index].Kind;
                SpriteRenderer[] trail = display.BuffArrows?[index];
                if (!show || player.MonsterBuffRemaining(kind, now) <= 0d)
                {
                    if (trail != null)
                        foreach (SpriteRenderer arrow in trail) arrow.enabled = false;
                    continue;
                }

                display.BuffArrows ??= new SpriteRenderer[BuffIcons.Length][];
                trail ??= display.BuffArrows[index] = buffArrowView.Create(display.Root);
                BuffArrowView.Draw(trail, player.transform.position, rotation, now, kind, player.NetworkObjectId);
            }
        }
    }

    private void UpdateDamageNumbers(Camera activeCamera)
    {
        double now = VisualNow;
        for (int index = damageNumbers.Count - 1; index >= 0; index--)
        {
            FloatingDamage number = damageNumbers[index];
            float age = (float)(now - number.Start) / .70f;
            if (age >= 1f)
            {
                number.Text.gameObject.SetActive(false);
                damagePool.Push(number.Text);
                damageNumbers.RemoveAt(index);
                continue;
            }
            PlaceHudMarker(number.Text, activeCamera, number.Position, number.Height + Mathf.Sqrt(age) * 1.15f);
            number.Text.color = WithAlpha(number.Tint, 1f - Mathf.InverseLerp(.46f, 1f, age));
            number.Text.gameObject.SetActive(true);
        }
    }

    internal void ShowDodgeAfterimages(NetworkFox player, Vector2 start, Vector2 end)
    {
        if (material == null)
            return;
        Vector2 delta = end - start;
        Vector2 dir = delta.sqrMagnitude > .0001f ? delta.normalized : Vector2.right;
        double now = VisualNow;
        dodgeTrails[player] = new DodgeTrail
        {
            Last = start, Direction = dir, Remaining = delta.magnitude,
            Until = now + .45d
        };
        EmitDodgeLaunchParticles(start, dir, now);
    }

    internal void ShowHeal(NetworkFox player, float amount)
    {
        if (material == null || !player.InMatchArena || Camera.main == null)
            return;
        effects ??= new TrialCombatEffects(root);
        effects.Heal(player.transform, Camera.main.transform.rotation);
        if (hud == null || amount <= 0f) return;
        Text label = damagePool.Count > 0 ? damagePool.Pop()
            : Label("回复数值", 23, new Vector2(100, 34), TextAnchor.MiddleCenter, Vector2.one * .5f, Vector2.zero);
        label.text = $"+{amount:0.##}";
        label.color = HealGreen;
        label.fontStyle = FontStyle.Bold;
        label.gameObject.SetActive(false);
        damageNumbers.Add(new FloatingDamage { Text = label, Position = player.transform.position,
            Height = 1.65f, Start = VisualNow, Tint = HealGreen });
    }

    private void UpdateDodgeTrails()
    {
        double now = VisualNow;
        finishedTrails.Clear();
        foreach (var entry in dodgeTrails)
        {
            NetworkFox player = entry.Key;
            DodgeTrail trail = entry.Value;
            if (player == null || !player.IsSpawned || (player.InMatchArena && !player.ArenaAlive) || now >= trail.Until)
            {
                finishedTrails.Add(player);
                continue;
            }

            Vector2 position = player.transform.position;
            Vector2 step = position - trail.Last;
            SpriteRenderer art = player.CombatAnimator.Artwork;
            if (Vector2.Dot(step, trail.Direction) < TrailSpacing || step.sqrMagnitude > 16f || art.sprite == null)
                continue;
            while (Vector2.Dot(position - trail.Last, trail.Direction) >= TrailSpacing && trail.Remaining >= TrailSpacing)
            {
                AddAfterimage(art, (Vector3)(trail.Last - position), now);
                EmitDodgeTrailParticles(trail.Last, trail.Direction, now);
                trail.Last += trail.Direction * TrailSpacing;
                trail.Remaining -= TrailSpacing;
            }
            if (trail.Remaining < TrailSpacing)
            {
                EmitDodgeLandingParticles(position, trail.Direction, now);
                finishedTrails.Add(player);
            }
        }
        foreach (NetworkFox player in finishedTrails)
            dodgeTrails.Remove(player);

        for (int index = afterimages.Count - 1; index >= 0; index--)
        {
            Afterimage ghost = afterimages[index];
            float age = (float)(now - ghost.Start) / .23f;
            if (age >= 1f || ghost.Sprite.sprite == null)
            {
                ghost.Sprite.gameObject.SetActive(false);
                ghost.Sprite.sprite = null;
                afterimagePool.Push(ghost.Sprite);
                afterimages.RemoveAt(index);
            }
            else
                ghost.Sprite.color = new Color(.64f, .88f, 1f, .32f * (1f - age) * (1f - age));
        }

        UpdateDodgeParticles(now);
    }

    private Sprite DodgeStarSprite()
    {
        if (dodgeStar != null) return dodgeStar;
        const int size = 5;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            name = "闪避星粒",
            filterMode = FilterMode.Point,
            wrapMode = TextureWrapMode.Clamp
        };
        Color32 full = new(255, 255, 255, 255);
        Color32 soft = new(255, 255, 255, 165);
        var pixels = new Color32[size * size];
        pixels[2 * size + 2] = full;
        pixels[1 * size + 2] = pixels[3 * size + 2] = pixels[2 * size + 1] = pixels[2 * size + 3] = full;
        pixels[0 * size + 2] = pixels[4 * size + 2] = pixels[2 * size + 0] = pixels[2 * size + 4] = soft;
        tex.SetPixels32(pixels);
        tex.Apply(false, true);
        dodgeStar = Sprite.Create(tex, new Rect(0, 0, size, size), Vector2.one * .5f, size, 0, SpriteMeshType.FullRect);
        return dodgeStar;
    }

    private static Color DodgeParticleTint(float roll) => roll switch
    {
        < .38f => new Color(.88f, .97f, 1f, .92f),     // pale starlight white
        < .70f => new Color(.48f, .91f, .98f, .88f),   // moonlit cyan (matches afterimage)
        < .86f => new Color(.68f, .96f, .86f, .84f),   // forest mint mist
        _ => new Color(.98f, .86f, .56f, .90f)         // subtle warm gold sparkle
    };

    private void SpawnDodgeParticle(Vector3 origin, Vector3 velocity, Vector2 scale, Color tint,
        float duration, float drag, double now, bool star = false, bool streak = false, Vector2 streakDir = default)
    {
        if (dodgeParticles.Count >= 96 || solid == null) return;
        SpriteRenderer renderer = dodgeParticlePool.Count > 0 ? dodgeParticlePool.Pop() : Bar(root, "闪避粒子", 4);
        renderer.sprite = star ? DodgeStarSprite() : solid;
        renderer.sortingOrder = streak ? 3 : 4;
        renderer.gameObject.SetActive(true);
        float angle = 0f;
        if (streak)
        {
            Quaternion camRot = Camera.main != null ? Camera.main.transform.rotation : Quaternion.identity;
            Vector3 screenDir = Quaternion.Inverse(camRot) * (Vector3)streakDir;
            angle = Mathf.Atan2(screenDir.y, screenDir.x) * Mathf.Rad2Deg;
        }
        dodgeParticles.Add(new DodgeParticle
        {
            Sprite = renderer,
            Origin = origin,
            Velocity = velocity,
            BaseScale = scale,
            Tint = tint,
            Start = now,
            Duration = duration,
            Drag = drag,
            Angle = angle,
            Streak = streak
        });
    }

    private void EmitDodgeLaunchParticles(Vector2 start, Vector2 dir, double now)
    {
        Vector2 side = new(-dir.y, dir.x);
        // Kick-off mist & spark fan opposite to dash direction
        for (int i = 0; i < 6; i++)
        {
            float spread = Random.Range(-1.15f, 1.15f);
            float backSpeed = Random.Range(1.2f, 2.7f);
            Vector2 velXY = (-dir * backSpeed + side * spread) * .85f;
            Vector3 pos = new(start.x + side.x * Random.Range(-.22f, .22f),
                start.y + side.y * Random.Range(-.22f, .22f), -Random.Range(.08f, .26f));
            float sz = Random.Range(.065f, .115f);
            SpawnDodgeParticle(pos, new Vector3(velXY.x, velXY.y, -Random.Range(.35f, .95f)),
                new Vector2(sz, sz), DodgeParticleTint(Random.value), Random.Range(.24f, .38f), 5.5f, now);
        }
        // 3 crisp pixel star glints lifting from launch spot
        for (int i = 0; i < 3; i++)
        {
            Vector3 pos = new(start.x + Random.Range(-.26f, .26f), start.y + Random.Range(-.26f, .26f), -Random.Range(.20f, .46f));
            Vector2 drift = -dir * Random.Range(.4f, 1.1f) + side * Random.Range(-.6f, .6f);
            float sz = Random.Range(.16f, .24f);
            SpawnDodgeParticle(pos, new Vector3(drift.x, drift.y, -Random.Range(.55f, 1.15f)),
                new Vector2(sz, sz), DodgeParticleTint(Random.value), Random.Range(.30f, .44f), 3.6f, now, star: true);
        }
        // One crisp launch wind-streak
        SpawnDodgeParticle(new Vector3(start.x, start.y, -.24f), new Vector3(dir.x * 1.4f, dir.y * 1.4f, 0f),
            new Vector2(.48f, .042f), new Color(.78f, .96f, 1f, .78f), .18f, 6f, now, streak: true, streakDir: dir);
    }

    private void EmitDodgeTrailParticles(Vector2 at, Vector2 dir, double now)
    {
        Vector2 side = new(-dir.y, dir.x);
        // Sleek slipstream streak along dash vector
        float sideOff = Random.Range(-.24f, .24f);
        SpawnDodgeParticle(new Vector3(at.x + side.x * sideOff, at.y + side.y * sideOff, -Random.Range(.18f, .42f)),
            new Vector3(-dir.x * .65f, -dir.y * .65f, -.12f),
            new Vector2(Random.Range(.32f, .52f), .034f),
            new Color(.66f, .93f, 1f, .66f), .19f, 5.2f, now, streak: true, streakDir: dir);

        // 2 airy sparkles peeling off the silhouette
        for (int i = 0; i < 2; i++)
        {
            float sign = i == 0 ? 1f : -1f;
            float offset = sign * Random.Range(.12f, .30f);
            Vector3 pos = new(at.x + side.x * offset, at.y + side.y * offset, -Random.Range(.14f, .46f));
            Vector2 velXY = -dir * Random.Range(.45f, 1.25f) + side * (sign * Random.Range(.35f, .95f));
            bool star = i == 0 && Random.value < .65f;
            float sz = star ? Random.Range(.14f, .21f) : Random.Range(.055f, .095f);
            SpawnDodgeParticle(pos, new Vector3(velXY.x, velXY.y, -Random.Range(.30f, .85f)),
                new Vector2(sz, sz), DodgeParticleTint(Random.value), Random.Range(.24f, .40f), 4.2f, now, star: star);
        }
    }

    private void EmitDodgeLandingParticles(Vector2 end, Vector2 dir, double now)
    {
        Vector2 side = new(-dir.y, dir.x);
        for (int i = 0; i < 4; i++)
        {
            float sign = (i & 1) == 0 ? 1f : -1f;
            Vector2 velXY = side * (sign * Random.Range(.75f, 1.55f)) + dir * Random.Range(.25f, .75f);
            Vector3 pos = new(end.x + side.x * (sign * .12f), end.y + side.y * (sign * .12f), -.10f);
            bool star = i >= 2;
            float sz = star ? Random.Range(.13f, .18f) : Random.Range(.06f, .095f);
            SpawnDodgeParticle(pos, new Vector3(velXY.x, velXY.y, -Random.Range(.25f, .65f)),
                new Vector2(sz, sz), DodgeParticleTint(Random.value), Random.Range(.22f, .34f), 6.2f, now, star: star);
        }
    }

    private void UpdateDodgeParticles(double now)
    {
        if (dodgeParticles.Count == 0) return;
        Quaternion billboard = Camera.main != null ? Camera.main.transform.rotation : Quaternion.identity;
        for (int index = dodgeParticles.Count - 1; index >= 0; index--)
        {
            DodgeParticle p = dodgeParticles[index];
            float elapsed = (float)(now - p.Start);
            float t = elapsed / p.Duration;
            if (t >= 1f || p.Sprite == null)
            {
                if (p.Sprite != null)
                {
                    p.Sprite.gameObject.SetActive(false);
                    dodgeParticlePool.Push(p.Sprite);
                }
                dodgeParticles.RemoveAt(index);
                continue;
            }
            float travel = p.Drag > .01f ? (1f - Mathf.Exp(-p.Drag * elapsed)) / p.Drag : elapsed;
            Vector3 pos = p.Origin + p.Velocity * travel;
            float fade = (1f - t) * (1f - t);
            p.Sprite.color = new Color(p.Tint.r, p.Tint.g, p.Tint.b, p.Tint.a * fade);
            if (p.Streak)
            {
                p.Sprite.transform.SetPositionAndRotation(pos, billboard * Quaternion.Euler(0f, 0f, p.Angle));
                p.Sprite.transform.localScale = new Vector3(p.BaseScale.x * Mathf.Lerp(1.1f, .45f, t),
                    p.BaseScale.y * (1f - t * .75f), 1f);
            }
            else
            {
                float scaleFactor = t < .16f ? Mathf.Lerp(.55f, 1.12f, t / .16f) : Mathf.Lerp(1.12f, .18f, (t - .16f) / .84f);
                p.Sprite.transform.SetPositionAndRotation(pos, billboard);
                p.Sprite.transform.localScale = new Vector3(p.BaseScale.x * scaleFactor, p.BaseScale.y * scaleFactor, 1f);
            }
        }
    }

    private void AddAfterimage(SpriteRenderer art, Vector3 offset, double now)
    {
        SpriteRenderer ghost = afterimagePool.Count > 0 ? afterimagePool.Pop() : Bar(root, "闪避残影", 3);
        ghost.sprite = art.sprite;
        ghost.flipX = art.flipX;
        ghost.flipY = art.flipY;
        ghost.sortingLayerID = art.sortingLayerID;
        ghost.transform.SetPositionAndRotation(art.transform.position + offset, art.transform.rotation);
        ghost.transform.localScale = art.transform.lossyScale;
        ghost.gameObject.SetActive(true);
        afterimages.Add(new Afterimage { Sprite = ghost, Start = now });
    }

    private Transform DeathEffects()
    {
        if (deathEffects == null)
        {
            deathEffects = new GameObject("竞技场消散特效").transform;
            deathEffects.SetParent(fieldVisuals, false);
        }
        return deathEffects;
    }

    private void DissolveMonster(Vector2 position, Vector2 direction, ArenaPickupKind reward)
    {
        SpriteDeathEffect.PlayQuads(position, monsterFaces, monsterLooks[reward].Colors, DeathEffects(), direction * .25f);
    }

    internal void ClearFight()
    {
        finishUntil = 0d;
        finishSoundPlayed = false;
        renderedResultSeconds = -1;
        if (result != null) result.gameObject.SetActive(false);
        poisonEffects?.Hide();
        if (poisonRenderer != null) poisonRenderer.gameObject.SetActive(false);
        ReceiveMonsters(System.Array.Empty<ArenaMonsterSnapshot>());
        deadMonsters.Clear();
        monsterFlashes.Clear();
        foreach (SpriteRenderer pack in pickups)
            pack.enabled = false;
        foreach (GroundShadow shadow in pickupShadows)
            shadow.SetVisible(false);
        dodgeTrails.Clear();
        foreach (Afterimage ghost in afterimages)
        {
            if (ghost.Sprite == null)
                continue;
            ghost.Sprite.gameObject.SetActive(false);
            ghost.Sprite.sprite = null;
            afterimagePool.Push(ghost.Sprite);
        }
        afterimages.Clear();
        foreach (DodgeParticle particle in dodgeParticles)
        {
            if (particle.Sprite == null)
                continue;
            particle.Sprite.gameObject.SetActive(false);
            dodgeParticlePool.Push(particle.Sprite);
        }
        dodgeParticles.Clear();
        foreach (FloatingDamage number in damageNumbers)
        {
            if (number.Text == null)
                continue;
            number.Text.gameObject.SetActive(false);
            damagePool.Push(number.Text);
        }
        damageNumbers.Clear();
        if (deathEffects != null)
            Object.Destroy(deathEffects.gameObject);
        deathEffects = null;
        effects?.Dispose();
        effects = null;
    }

    internal void Dispose()
    {
        disposed = true;
        ClearFight();
        poisonEffects?.Dispose();
        poisonEffects = null;
        foreach (NetworkFox player in new List<NetworkFox>(players.Keys))
            RemovePlayer(player);
        if (hud != null)
            Object.Destroy(hud.gameObject);
        dodgeDisplay?.Dispose();
        if (deathSkull != null)
        {
            Object.Destroy(deathSkull.texture);
            Object.Destroy(deathSkull);
        }
        buffArrowView.Dispose();
        if (robotHead != null)
        {
            Object.Destroy(robotHead.texture);
            Object.Destroy(robotHead);
        }
        if (dodgeStar != null)
        {
            Object.Destroy(dodgeStar.texture);
            Object.Destroy(dodgeStar);
        }
        if (lowHealthMask != null)
            Object.Destroy(lowHealthMask);
        foreach (GroundShadow shadow in pickupShadows)
            shadow.Dispose();
        pickupShadows.Clear();
        foreach (Sprite[] frames in buffSprites.Values)
            foreach (Sprite frame in frames)
                Object.Destroy(frame);
        foreach (Mesh mesh in meshes)
            Object.Destroy(mesh);
        if (solid != null)
            Object.Destroy(solid);
        if (healthPackFrames != null)
        {
            foreach (Sprite frame in healthPackFrames)
                Object.Destroy(frame);
            Object.Destroy(healthPackTexture);
        }
        if (material != null)
            Object.Destroy(material);
        if (floorMaterial != null)
            Object.Destroy(floorMaterial);
        if (flashMaterial != null)
            Object.Destroy(flashMaterial);
        if (coverMaterial != null)
            Object.Destroy(coverMaterial);
        if (silhouetteMaterial != null)
            Object.Destroy(silhouetteMaterial);
        if (root != null)
            Object.Destroy(root.gameObject);
        camera?.FollowPlayer(null);
    }
}
