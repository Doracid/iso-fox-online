using System;
using System.Collections.Generic;
using UnityEngine;

internal sealed class FormEffectsView : IDisposable
{
    internal const float FriendlyTrapOpacity = .55f;
    private const int AreaSegments = 48;
    private const int SlowArrowCount = 7;
    private const int DamageSparkCount = 10;
    private const int BurnFlameCount = 3;
    private const float ShieldDiameter = 2.12f;
    private const int GroundEffectOrder = 1; // Above the terrain (0), beneath player sprites (2).
    private static readonly Color DamageFlashColor = new(.88f, .82f, 1f);
    private static Sprite damageSpark;
    private static Sprite whiteboxSlash;
    private static Sprite[] whiteboxBoltFrames, whiteboxReturnFrames;
    private sealed class Playback
    {
        public FormVfxEvent Event;
        public GameObject Object;
        public SpriteRenderer Icon, Artwork;
        public SpriteRenderer[] BuffArrows;
        public LineRenderer Ring, DamageRipple, WaveRim, WaveTrail, ShotTrail;
        public LineRenderer[] MovementLines;
        public LineRenderer[] GlyphLines;
        public SpriteRenderer[] DamageSparks, BurnFlames;
        public Transform Fill;
        public Mesh ClippedFillMesh;
        public Vector3[] ClippedFillVerts;
        public SpriteRenderer[] Arrows;
        public FormExplosionView Explosion;
        public FormAttack Skill;
        public float ShotSpeed;
        public bool ShotFallback;
        public bool WhiteboxAttack;
        public bool FriendlyTrap;
        public float TrapOpacity;
        public Vector2 ShotCorrection, ShotVelocityCorrection;
        public double ShotCorrectedAt;
        public SpriteRenderer ProjectileArtwork;
        public FormAttack ProjectileSkill;
        public NetworkFox ProjectileOwner;
        public SpriteRenderer PixelSlash;
        public Texture2D SlashTexture;
        public Sprite SlashSprite;
        public Color32[] SlashPixels;
        public int SlashResolution, SlashFrame = -1;
        public RangeGuideRenderer.MeleeGuide GroundMeleeGuide;
        public RangeGuideRenderer.ShotGuide GroundShotGuide;
        public bool EnemyTint;
        public Color? TrailTint;
        public readonly List<(double Time, Vector2 Point)> ShotHistory = new();
    }

    private static readonly Dictionary<FormVisual, Sprite> icons = new();
    private readonly Dictionary<uint, Playback> active = new();
    private readonly BuffArrowView buffArrowView = new();
    private readonly Func<ulong, (Transform Follow, NetworkFox Player)> find;
    private readonly Transform root;
    private readonly bool previewMode;
    private readonly List<uint> removed = new();
    private Material lineMaterial, fillMaterial, slowAreaMaterial;
    private Mesh fillMesh;

    internal FormEffectsView(Transform root, Func<ulong, (Transform Follow, NetworkFox Player)> find, bool previewMode = false)
    {
        this.root = root;
        this.find = find;
        this.previewMode = previewMode;
    }

    internal static float LifeLeft(FormVfxEvent evt, double clock)
        => Mathf.Max(0f, evt.Duration - Mathf.Max(0f, (float)(clock - evt.Started)));

    internal bool HasActiveBomb(ulong targetId, double now)
    {
        foreach (Playback pb in active.Values)
            if (pb.Event.Kind == FormVisual.bomb && pb.Event.Target == targetId && LifeLeft(pb.Event, now) > .02f)
                return true;
        return false;
    }

    internal bool TryGetActiveBomb(ulong targetId, double now, out float radius)
    {
        radius = 0f;
        foreach (Playback pb in active.Values)
        {
            if (pb.Event.Kind != FormVisual.bomb || pb.Event.Target != targetId) continue;
            if (LifeLeft(pb.Event, now) <= .02f) continue;
            if (now - pb.Event.Started < FormCombatWorld.BombPassCooldown) continue;
            radius = pb.Event.Radius;
            return true;
        }
        return false;
    }

    internal static Vector2 ShotPoint(FormVfxEvent evt, double clock, float speed)
        => evt.Point + FormCombatGeometry.CurveOffset(evt.Direction, speed, evt.AngularSpeed,
            Mathf.Clamp((float)(clock - evt.Started), 0f, evt.Duration));

    private static Vector2 DisplayShot(Playback playback, double now, out Vector2 velocity)
    {
        var evt = playback.Event;
        float age = Mathf.Clamp((float)(now - evt.Started), 0f, evt.Duration);
        Vector2 correction = FormCombatGeometry.SmoothCorrection(playback.ShotCorrection, playback.ShotVelocityCorrection,
            (float)(now - playback.ShotCorrectedAt), .08f, out Vector2 velocityCorrection);
        velocity = FormCombatGeometry.CurveVelocity(evt.Direction, playback.ShotSpeed, evt.AngularSpeed, age) + velocityCorrection;
        return ShotPoint(evt, now, playback.ShotSpeed) + correction;
    }

    private static bool ShowsAreaBoundary(FormVisual kind) => kind is >= FormVisual.ground and <= FormVisual.pull || kind == FormVisual.delayed;

    private static Color Tint(FormVisual kind) => kind switch
    {
        FormVisual.poison => new(.07f, .52f, .22f, 1f),
        FormVisual.burn => new(.90f, .28f, .08f, 1f),
        FormVisual.ground or FormVisual.slow => new(.17f, .46f, .62f, 1f),
        FormVisual.trap or FormVisual.delayed => new(.65f, .27f, .08f, 1f),
        FormVisual.moving or FormVisual.pull => new(.36f, .23f, .67f, 1f),
        FormVisual.wave => new(.31f, .60f, .59f, 1f),
        FormVisual.cleanse => new(.37f, .77f, 1f),
        FormVisual.blink => new(.48f, .92f, 1f),
        FormVisual.swap => new(.91f, .57f, 1f),
        FormVisual.heal => (Color)new Color32(78, 198, 106, 255),
        FormVisual.cripple => new(.42f, .54f, .78f, 1f),
        FormVisual.bomb => new(.96f, .34f, .18f, 1f),
        FormVisual.drain => new(.90f, .20f, .42f, 1f),
        FormVisual.recall => new(.96f, .82f, .38f, 1f),
        FormVisual.charge => new(.95f, .78f, .44f, 1f),
        FormVisual.bloodpact => new(.84f, .14f, .28f, 1f),
        FormVisual.whiffbacklash => new(.76f, .28f, .92f, 1f),
        FormVisual.vulnerable => new(.95f, .28f, .58f, 1f),
        FormVisual.friendlyfire => new(1f, .64f, .18f, 1f),
        FormVisual.taunt => new(.95f, .22f, .22f, 1f),
        FormVisual.silence => new(.88f, .18f, .46f, 1f),
        FormVisual.chill => new(.42f, .82f, 1f, 1f),
        FormVisual.freeze => new(.56f, .92f, 1f, 1f),
        FormVisual.tether => new(.54f, .36f, .96f, 1f),
        FormVisual.purge => new(1f, .92f, .46f, 1f),
        FormVisual.reflect => new(.62f, .96f, .92f, 1f),
        FormVisual.blind => new(.26f, .22f, .36f, 1f),
        FormVisual.fear => new(.66f, .18f, .74f, 1f),
        FormVisual.stealth => new(.48f, .56f, .72f, .65f),
        FormVisual.conductive => new(.24f, .68f, .98f, 1f),
        FormVisual.oiled => new(.28f, .22f, .18f, 1f),
        FormVisual.thorns => new(.34f, .76f, .38f, 1f),
        FormVisual.soul_link => new(.86f, .44f, .94f, 1f),
        FormVisual.stasis => new(.96f, .84f, .36f, 1f),
        FormVisual.magnetize => new(.40f, .58f, .98f, 1f),
        FormVisual.contagion => new(.48f, .84f, .24f, 1f),
        _ => new(.41f, .41f, .68f, 1f)
    };

    private static Sprite Shared(FormVisual visual)
    {
        var kind = visual == FormVisual.none ? FormVisual.pierce : visual;
        if (icons.TryGetValue(kind, out Sprite sprite) && sprite != null)
            return sprite;
        if (kind == FormVisual.shield)
            return icons[kind] = CreateShieldSprite();
        if (kind == FormVisual.mark)
            return icons[kind] = CreateBrokenShieldSprite();
        Texture2D texture = Resources.Load<Texture2D>("FormVfx/" + kind);
        if (texture == null)
            return icons[kind] = CreateProceduralMechanicSprite(kind);
        texture.filterMode = FilterMode.Point;
        sprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), Vector2.one * .5f, texture.width);
        icons[kind] = sprite;
        return sprite;
    }

    private static Sprite CreateProceduralMechanicSprite(FormVisual kind)
    {
        string[] rows = kind switch
        {
            FormVisual.taunt => new[]
            {
                "......OOOO......", ".....OCCCCO.....", "....OCWWWWCO....", "....OCWWWWCO....",
                "....OCCCCCCo....", ".....OCCCCC.....", ".....OCCCCO.....", ".....OCCCCO.....",
                "......OCCO......", "......OCCO......", ".......OO.......", "......OOOO......",
                ".....OCWWCO.....", ".....OCCCCO.....", "......OOOO......", "................"
            },
            FormVisual.silence => new[]
            {
                "....OOOOOOOO....", "..OOCWWWWWWCOO..", ".OCWWCCCCCCWWCO.", ".OCWOOCCCCOOWCO.",
                "OCWCOOCCCCOOCWCO", "OCWCCOOCCOOCCWCO", "OCWCCCOOOOCCEWCO", "OCWCCCCOOCCCCWCO",
                "OCWCCCOOOOCCEWCO", "OCWCCOOCCOOCCWCO", "OCWCOOCCCCOOCWCO", ".OCWOOCCCCOOWCO.",
                ".OCWWCCCCCCWWCO.", "..OOCWWWWWWCOO..", "....OOOOOOOO....", "................"
            },
            FormVisual.chill or FormVisual.freeze => new[]
            {
                ".......OO.......", "......OCWO......", "..OO..OCWO..OO..", "..OCW.OCWO.WCO..",
                "...OCWOCWOCWO...", "....OOCWWCOO....", ".OOOOOCWWCOOOOO.", "OCCCCWWWWWWCCCCO",
                ".OOOOOCWWCOOOOO.", "....OOCWWCOO....", "...OCWOCWOCWO...", "..OCW.OCWO.WCO..",
                "..OO..OCWO..OO..", "......OCWO......", ".......OO.......", "................"
            },
            FormVisual.tether => new[]
            {
                "....OOOO........", "...OCWWCO.......", "..OCW..WCO......", "..OCW..WCO......",
                "...OCWWCO.......", "....OOCCOOOO....", "......OOCWWCO...", ".......OCW.WCO..",
                "......OCW..WCO..", ".....OCWWCOOO...", "....OOOOCCOO....", "...OCWWCO.......",
                "..OCW..WCO......", "...OCWWCO.......", "....OOOO........", "................"
            },
            FormVisual.purge => new[]
            {
                ".......OO.......", "......OCWO......", "......OCWO......", "...OO.OCWO.OO...",
                "...OCWOCWOCWO...", "....OOCWWCOO....", ".OOOOOWWWWOOOOO.", "OCCCWWWWWWWWCCCO",
                ".OOOOOWWWWOOOOO.", "....OOCWWCOO....", "...OCWOCWOCWO...", "...OO.OCWO.OO...",
                "......OCWO......", "......OCWO......", ".......OO.......", "................"
            },
            FormVisual.reflect => new[]
            {
                "....OOOOOOOO....", "...OCWWWWWWCO...", "..OCWCCCCCCWCO..", "..OCWCCWWCCWCO..",
                "..OCWCWWWWCWCO..", "..OCWCWWWWCWCO..", "..OCWCCWWCCWCO..", "...OCWCCCCWCO...",
                "...OCWCCCCWCO...", "....OCWCCWCO....", ".....OCWWCO.....", "......OCCO......",
                ".......OO.......", "................", "................", "................"
            },
            FormVisual.blind => new[]
            {
                "................", "....OOOOOOOO....", "..OOCWWWWWWCOO..", ".OCWCCCCCCCCWCO.",
                "OCWCCOOCCOOCCWCO", "OCWCO..OO..OCWCO", "OCWCO.O..O.OCWCO", "OCWCCOOOOOOCCWCO",
                ".OCWCCCCCCCCWCO.", "..OOCWWWWWWCOO..", "....OOOOOOOO....", "..OOO......OOO..",
                "...OOO....OOO...", "....OOOOOOOO....", "................", "................"
            },
            FormVisual.fear => new[]
            {
                "....OOOOOOOO....", "...OCWWWWWWCO...", "..OCWCCCCCCWCO..", "..OCWOOWWOOWCO..",
                "..OCWOOWWOOWCO..", "..OCWCCCCCCWCO..", "...OCWCCCCWCO...", "...OCWOOOWWCO...",
                "....OCWWWWCO....", "....OCWOOOWO....", ".....OOOOOO.....", "................",
                "................", "................", "................", "................"
            },
            FormVisual.stealth => new[]
            {
                "......OOOO......", "....OOCWWCOO....", "...OCWCCCCWCO...", "..OCWCCCCCCWCO..",
                "..OCWOCCCCOWCO..", "..OCWCCCCCCWCO..", "..OCWCCCCCCWCO..", "...OCWCCCCWCO...",
                "...OC.OC.OC.O...", "...O..O..O..O...", "................", "................",
                "................", "................", "................", "................"
            },
            FormVisual.conductive => new[]
            {
                "........OOOO....", ".......OCWCO....", "......OCWCO.....", ".....OCWCO......",
                "....OCWCO.......", "...OCWWWOOOO....", "...OCWWWWWWCO...", "......OOOCWCO...",
                "........OCWCO...", ".......OCWCO....", "......OCWCO.....", ".....OCWCO......",
                "....OCWCO.......", "....OOOO........", "................", "................"
            },
            FormVisual.oiled => new[]
            {
                ".......OO.......", "......OCCO......", ".....OCWWCO.....", "....OCWCCWCO....",
                "...OCWCCCCWCO...", "..OCWWCCCCCWCO..", "..OCWCCCCCCWCO..", "..OCWCCCCCCWCO..",
                "..OCWCCCCCCWCO..", "...OCWCCCCWCO...", "....OCCCCCCo....", ".....OOOOOO.....",
                "................", "................", "................", "................"
            },
            FormVisual.thorns => new[]
            {
                ".......OO.......", "..OO..OCWO..OO..", "..OCW.OCWO.WCO..", "...OCWOCWOCWO...",
                "....OCCCCCCo....", ".OOOCCCCCCCCOOO.", "OCCCWWCCCCWWCCCO", ".OOOCCCCCCCCOOO.",
                "....OCCCCCCo....", "...OCWOCWOCWO...", "..OCW.OCWO.WCO..", "..OO..OCWO..OO..",
                ".......OO.......", "................", "................", "................"
            },
            FormVisual.soul_link => new[]
            {
                "................", "..OOOO....OOOO..", ".OCWWCO..OCWWCO.", "OCW..WCOOCW..WCO",
                "OCW..WCCCCW..WCO", "OCW..WCCCCW..WCO", "OCW..WCOOCW..WCO", ".OCWWCO..OCWWCO.",
                "..OOOO....OOOO..", "................", "................", "................",
                "................", "................", "................", "................"
            },
            FormVisual.stasis => new[]
            {
                "..OOOOOOOOOOOO..", "..OCWWWWWWWWCO..", "...OCCCCCCCCO...", "....OCWWWWCO....",
                ".....OCWWCO.....", "......OCCO......", ".......OO.......", "......OCCO......",
                ".....OCWWCO.....", "....OCWWWWCO....", "...OCCCCCCCCO...", "..OCWWWWWWWWCO..",
                "..OOOOOOOOOOOO..", "................", "................", "................"
            },
            FormVisual.magnetize => new[]
            {
                "..OOOO....OOOO..", "..OCWO....OWCO..", "..OCWO....OWCO..", "..OCWO....OWCO..",
                "..OCWO....OWCO..", "..OCWO....OWCO..", "..OCWO....OWCO..", "..OCWO....OWCO..",
                "...OCWO..OWCO...", "...OCWWCCWWCO...", "....OCWWWWCO....", ".....OOOOOO.....",
                "................", "................", "................", "................"
            },
            FormVisual.contagion => new[]
            {
                ".....OOOOOO.....", "....OCWWWWCO....", "....OCWCCWCO....", ".....OCCCCO.....",
                "..OOO.OCCO.OOO..", ".OCWCO.OO.OCWCO.", ".OCWCCOOOOCCWCO.", "..OOOOCWWCOOOO..",
                ".....OCWWCO.....", ".....OCCCCO.....", "....OCW..WCO....", "....OOO..OOO....",
                "................", "................", "................", "................"
            },
            _ => new[]
            {
                ".......OO.......", "......OCWO......", ".....OCWWCO.....", "....OCWWWWCO....",
                "...OCWWCCWWCO...", "..OCWWCCCCWWCO..", "...OCWWCCWWCO...", "....OCWWWWCO....",
                ".....OCWWCO.....", "......OCWO......", ".......OO.......", "................",
                "................", "................", "................", "................"
            }
        };

        const int size = 16;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            name = "MechanicVfx_" + kind,
            filterMode = FilterMode.Point,
            wrapMode = TextureWrapMode.Clamp
        };
        Color tint = Tint(kind);
        Color32 outline = new(18, 16, 28, 255);
        Color32 core = tint;
        core.a = 255;
        Color32 bright = Color.Lerp(tint, Color.white, .62f);
        bright.a = 255;
        var pixels = new Color32[size * size];
        for (int y = 0; y < size && y < rows.Length; y++)
        {
            string row = rows[y];
            int py = (size - 1 - y) * size;
            for (int x = 0; x < size && x < row.Length; x++)
            {
                pixels[py + x] = row[x] switch
                {
                    'O' or 'o' => outline,
                    'C' or 'E' => core,
                    'W' => bright,
                    _ => default
                };
            }
        }
        tex.SetPixels32(pixels);
        tex.Apply(false, true);
        return Sprite.Create(tex, new Rect(0, 0, size, size), Vector2.one * .5f, size, 0, SpriteMeshType.FullRect);
    }

    private static Sprite CreateShieldSprite()
    {
        const int size = 128;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            name = "Shield bubble",
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp
        };
        var pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
                pixels[y * size + x] = ShieldSurface(
                    (x + .5f) * (2f / size) - 1f, (y + .5f) * (2f / size) - 1f, 2f / size);
        texture.SetPixels32(pixels);
        texture.Apply(false, true);
        return Sprite.Create(texture, new Rect(0, 0, size, size), Vector2.one * .5f, size, 0, SpriteMeshType.FullRect);
    }

    private static readonly string[] BrokenShieldRows =
    {
        "........................",
        "....OOOOOOO.............",
        "..OOYYYYYYYO............",
        ".OYYGGGGGGWOO.OOOOOO....",
        ".OYGMMMMMMWOO.OWYYYYOO..",
        ".OYGMMMMMWO..OWGGGGYYYO.",
        ".OYGMMMMWO..OWMMMMMMGYO.",
        ".OYGMMMMWO.OWMMMMMMMGYO.",
        ".OYGMMMMMWO.OWMMMMMDGYO.",
        ".OYGMMMMMWO..OWMMMMDGYO.",
        ".OYGMMMMWO..OWMMMMMDGYO.",
        ".OYGMMMDWO.OWMMMMMMDGYO.",
        "..OYGMMWO..OWMMMMMDGYO..",
        "..OYGMDWO.OWMMMMMDGYO...",
        "...OYMDWO.OWMMMMMDGYO...",
        "...OYMDWO..OWMMDDGYO....",
        "....OYDDWO..OWMDDGYO....",
        ".....OYDWO.OWMDDGYO.....",
        "......OYWO..OWDGYO......",
        ".......OOO..OWGYO.......",
        "............OGYO........",
        ".............OO.........",
        "........................",
        "........................"
    };

    private static Sprite CreateBrokenShieldSprite()
    {
        const int size = 24;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            name = "Broken shield mark",
            filterMode = FilterMode.Point,
            wrapMode = TextureWrapMode.Clamp
        };
        var pixels = new Color32[size * size];
        Color32 outline = new(26, 16, 36, 255);
        Color32 goldBright = new(255, 233, 166, 255);
        Color32 goldRim = new(230, 182, 104, 255);
        Color32 bodyMain = new(217, 62, 72, 255);
        Color32 bodyDark = new(158, 36, 54, 255);
        Color32 crackHot = new(255, 246, 204, 255);
        for (int y = 0; y < size; y++)
        {
            string row = BrokenShieldRows[y];
            int py = (size - 1 - y) * size;
            for (int x = 0; x < size && x < row.Length; x++)
            {
                pixels[py + x] = row[x] switch
                {
                    'O' => outline,
                    'Y' => goldBright,
                    'G' => goldRim,
                    'M' => bodyMain,
                    'D' => bodyDark,
                    'W' => crackHot,
                    _ => default
                };
            }
        }
        texture.SetPixels32(pixels);
        texture.Apply(false, true);
        return Sprite.Create(texture, new Rect(0, 0, size, size), Vector2.one * .5f, size, 0, SpriteMeshType.FullRect);
    }

    private static Color ShieldSurface(float x, float y, float pixelWidth)
    {
        float distance = Mathf.Sqrt(x * x + y * y);
        if (distance >= 1f)
            return Color.clear;

        // Project the front of a sphere. The center stays clear and the curved rim catches the light.
        float normalZ = Mathf.Sqrt(1f - distance * distance);
        float fresnel = 1f - normalZ;
        float rim = 1f - Mathf.InverseLerp(.015f, .09f, Mathf.Abs(distance - .91f));
        float shine = Mathf.Pow(Mathf.Clamp01(-.32f * x + .53f * y + .785f * normalZ), 24f);
        float rimLight = Mathf.Clamp01(.55f + (y - x) * .45f);
        var color = Color.Lerp(new Color(.06f, .36f, .94f), new Color(.69f, .96f, 1f),
            Mathf.Clamp01(.72f * rim * rimLight + .88f * shine));
        color.a = (.055f + .27f * fresnel + .52f * rim + .14f * shine)
            * Mathf.Clamp01((1f - distance) / pixelWidth);
        return color;
    }

    private static SpriteRenderer CreateSprite(Transform parent, string name, int order)
    {
        var part = new GameObject(name);
        part.transform.SetParent(parent, false);
        part.transform.localScale = Vector3.one;
        var sprite = part.AddComponent<SpriteRenderer>();
        sprite.sortingOrder = order;
        return sprite;
    }

    internal void Show(FormVfxEvent evt, double now, float speed = 25f, bool shotFallback = false,
        Color? trailTint = null, bool friendlyTrap = true, FormAttack tdSkill = null, bool? enemyOverride = null)
    {
        if (evt.Kind == FormVisual.trap && evt.Channel == 0 && !friendlyTrap)
            evt.Duration = Mathf.Min(evt.Duration, FormCombatWorld.TrapWarningSeconds);
        bool support = evt.Kind is >= FormVisual.haste and <= FormVisual.quick;
        NetworkFox shotOwner = evt.Channel == 2 ? find(evt.Owner).Player : null;
        NetworkFox whiteboxOwner = shotOwner ?? (evt.Kind == FormVisual.multi && evt.Direction != Vector2.zero
            ? find(evt.Owner).Player : null);
        bool whiteboxAttack = previewMode || (whiteboxOwner != null && whiteboxOwner.CurrentFormId == evt.Form.ToString()
            && whiteboxOwner.EquippedCombat?.workshopWhitebox == true);
        FormAttack shotSkill = shotOwner != null && shotOwner.CurrentFormId == evt.Form.ToString()
            ? shotOwner.EquippedCombat?.VisualAttack(true) : null;
        if (evt.Channel == 2 && tdSkill != null) shotSkill = tdSkill;
        if (evt.Scope == FormCombatWorld.TdScope && tdSkill?.HasArtwork != true) shotFallback = true;
        bool hasProjectileArt = shotSkill?.HasArtwork == true;
        bool drawTrail = evt.Channel == 2 && (whiteboxAttack || ProjectileTrail.IsFast(speed));
        bool trailOnly = evt.Channel == 2 && evt.Kind == FormVisual.none && !shotFallback && !hasProjectileArt && !whiteboxAttack;
        if (evt.Channel is 1 or 3 || LifeLeft(evt, now) <= 0f)
        {
            if (evt.Channel == 1 && active.TryGetValue(evt.Id, out Playback removed) && removed.Event.Kind == FormVisual.shield && LifeLeft(removed.Event, now) > .15f)
                GameAudio.Play("Player/Shield_Break", removed.Event.Point, previewMode, removed.Event.Owner);
            Remove(evt.Id, dissipate: true, now: now);
            return;
        }
        if (evt.Channel == 2 && active.TryGetValue(evt.Id, out Playback current)
            && current.Event.Kind == evt.Kind && current.ShotFallback == shotFallback)
        {
            if (evt.Started < current.Event.Started)
                return;
            Vector2 oldPoint = DisplayShot(current, now, out Vector2 oldVelocity);
            current.Event = evt;
            current.ShotSpeed = speed;
            current.ShotCorrection = oldPoint - ShotPoint(evt, now, speed);
            current.ShotVelocityCorrection = oldVelocity - FormCombatGeometry.CurveVelocity(evt.Direction, speed, evt.AngularSpeed,
                Mathf.Clamp((float)(now - evt.Started), 0f, evt.Duration));
            current.ShotCorrectedAt = now;
            Draw(current, now);
            return;
        }
        if (support && active.TryGetValue(evt.Id, out Playback buff) && evt.Kind == buff.Event.Kind)
        {
            if (evt.Started < buff.Event.Started) return;
            if (evt.Started > buff.Event.Started) GameAudio.Visual(evt, now, local: previewMode);
            buff.Event = evt;
            Draw(buff, now);
            return;
        }

        if (!active.ContainsKey(evt.Id)) GameAudio.Visual(evt, now, local: previewMode);
        Remove(evt.Id);
        var part = new GameObject("技能特效 " + evt.Kind);
        part.transform.SetParent(root, true);
        var playback = new Playback { Event = evt, Object = part, ShotSpeed = speed, ShotFallback = shotFallback,
            WhiteboxAttack = whiteboxAttack, TrailTint = trailTint, FriendlyTrap = friendlyTrap,
            TrapOpacity = friendlyTrap ? FriendlyTrapOpacity : 1f };
        if (hasProjectileArt)
        {
            playback.ProjectileSkill = shotSkill;
            playback.ProjectileOwner = shotOwner;
            shotSkill.Retain();
            playback.ProjectileArtwork = CreateSprite(part.transform, "角色弹体", 10);
            if (shotOwner != null)
            {
                playback.ProjectileArtwork.sortingLayerID = shotOwner.CombatAnimator.Artwork.sortingLayerID;
                playback.ProjectileArtwork.sortingOrder = shotOwner.CombatAnimator.Artwork.sortingOrder + 2;
            }
        }
        if (drawTrail)
        {
            lineMaterial ??= new Material(Shader.Find("Sprites/Default"));
            playback.ShotTrail = ProjectileTrail.Create(part.transform, lineMaterial, GroundEffectOrder);
            ProjectileTrail.Tint(playback.ShotTrail, whiteboxAttack ? new Color(.52f, .94f, .96f) : trailTint);
            if (whiteboxAttack)
                playback.ShotTrail.widthMultiplier = Mathf.Clamp(evt.Radius * .95f, .10f, .42f);
        }
        bool damageField = FormVisuals.IsDamageField(evt.Kind);
        bool wave = evt.Kind == FormVisual.wave && evt.Radius > 0f;
        bool shield = evt.Kind == FormVisual.shield;
        bool burn = evt.Kind == FormVisual.burn;
        bool movement = evt.Kind is FormVisual.blink or FormVisual.swap;
        bool pixelSlash = evt.Kind == FormVisual.multi && evt.Channel == 0 && evt.Radius > 0f && evt.Direction != Vector2.zero;
        bool glyph = evt.Kind is FormVisual.trap or FormVisual.pull or FormVisual.cleanse or FormVisual.heal
            or FormVisual.cripple or FormVisual.bomb or FormVisual.drain or FormVisual.recall or FormVisual.charge
            or >= FormVisual.bloodpact and <= FormVisual.friendlyfire;
        NetworkFox owner = trailOnly ? null : find(evt.Owner).Player;
        bool enemy = enemyOverride ?? RangeGuideRenderer.IsEnemy(owner ?? shotOwner);
        playback.EnemyTint = enemy;
        if (evt.Channel == 2)
        {
            lineMaterial ??= new Material(Shader.Find("Sprites/Default"));
            fillMaterial ??= new Material(Shader.Find("Sprites/Default")) { mainTexture = Texture2D.whiteTexture };
            playback.GroundShotGuide = new RangeGuideRenderer.ShotGuide(part.transform, lineMaterial, fillMaterial, GroundEffectOrder, enemy);
        }
        if (evt.Kind == FormVisual.blast)
        {
            playback.Explosion = new FormExplosionView(part.transform, Shared(FormVisual.blast), evt.Id);
            if (!previewMode && now - evt.Started < .24 && Camera.main is Camera camera
                && camera.TryGetComponent(out PlayfieldCamera shake))
                shake.ShakeExplosion(evt.Point, evt.Radius, owner != null && owner.IsLocalHuman);
        }
        if (!support && evt.Kind != FormVisual.trap && !damageField && !shield && !burn &&
            (tdSkill != null || owner != null && owner.CurrentFormId == evt.Form.ToString()))
        {
            var skill = tdSkill ?? owner.EquippedCombat?.VisualAttack(evt.Ranged);
            if (skill != null && skill.Overlay != null && FormVisuals.Kind(skill.artKind) == evt.Kind)
            {
                skill.Retain();
                playback.Skill = skill;
                playback.Artwork = CreateSprite(part.transform, "角色个性帧",
                    evt.Kind is FormVisual.ground or FormVisual.wave ? GroundEffectOrder : ShowsAreaBoundary(evt.Kind) ? -1 : 9);
            }
        }

        if (support)
            playback.BuffArrows = buffArrowView.Create(part.transform);
        else if (pixelSlash)
        {
            CreatePixelSlash(playback, evt.Radius);
            lineMaterial ??= new Material(Shader.Find("Sprites/Default"));
            fillMaterial ??= new Material(Shader.Find("Sprites/Default")) { mainTexture = Texture2D.whiteTexture };
            int shape = evt.Facing & 3;
            playback.GroundMeleeGuide = new RangeGuideRenderer.MeleeGuide(part.transform, lineMaterial, fillMaterial,
                GroundEffectOrder, shape, evt.Radius, evt.Speed, enemy);
        }
        else if (glyph)
        {
            int count = evt.Kind switch
            {
                FormVisual.trap => 14, FormVisual.charge => 14, FormVisual.pull => 9, FormVisual.cleanse => 21,
                FormVisual.cripple => 10, FormVisual.bomb => 10, FormVisual.drain => 9, FormVisual.recall => 12,
                FormVisual.bloodpact => 8, FormVisual.whiffbacklash => 8, FormVisual.vulnerable => 7, FormVisual.friendlyfire => 6,
                _ => 2
            };
            playback.GlyphLines = new LineRenderer[count];
            for (int i = 0; i < count; i++)
            {
                var piece = new GameObject("法术纹样");
                piece.transform.SetParent(part.transform, false);
                int order = evt.Kind == FormVisual.cleanse ? 12
                    : evt.Kind == FormVisual.charge ? (i < 6 ? GroundEffectOrder : i < 12 ? 10 : 11)
                    : evt.Kind == FormVisual.trap ? (i <= 1 || i >= 11 ? GroundEffectOrder : 4)
                    : evt.Kind is FormVisual.cripple or FormVisual.bomb or FormVisual.drain or FormVisual.recall
                        or >= FormVisual.bloodpact and <= FormVisual.friendlyfire
                        ? (i < 2 ? GroundEffectOrder : 11)
                    : i == 0 ? GroundEffectOrder : 4;
                playback.GlyphLines[i] = CreateRing(piece, order);
            }
        }
        else if (movement)
        {
            playback.MovementLines = new LineRenderer[15];
            for (int i = 0; i < playback.MovementLines.Length; i++)
            {
                Transform segment = new GameObject("魔法轨迹").transform;
                segment.SetParent(part.transform, false);
                playback.MovementLines[i] = CreateRing(segment.gameObject, i <= 1 ? GroundEffectOrder : 7);
            }
        }
        else if (damageField)
            CreateDamageField(playback);
        else if (evt.Kind == FormVisual.ground)
            CreateSlowArea(playback);
        else if (burn)
        {
            Sprite flame = Shared(FormVisual.burn);
            playback.BurnFlames = new SpriteRenderer[BurnFlameCount];
            for (int i = 0; i < playback.BurnFlames.Length; i++)
            {
                var renderer = CreateSprite(part.transform, "燃烧火苗", 10);
                renderer.sprite = flame;
                playback.BurnFlames[i] = renderer;
            }
        }
        else if (!wave && playback.Explosion == null && !trailOnly && playback.ProjectileArtwork == null && !pixelSlash)
        {
            playback.Icon = CreateSprite(part.transform, shield ? "Shield bubble" : "共享像素素材", ShowsAreaBoundary(evt.Kind) ? 0 : 10);
            playback.Icon.sprite = whiteboxAttack ? (evt.Channel == 2 ? WhiteboxProjectileSprite(evt.Kind, 0) : WhiteboxEffect(false))
                : Shared(evt.Kind == FormVisual.slow ? FormVisual.ground : evt.Kind);
        }

        if (wave)
            CreateWave(playback);
        else if (!glyph && (ShowsAreaBoundary(evt.Kind) || evt.Kind == FormVisual.blast
            || evt.Kind >= FormVisual.taunt) && (evt.Radius > 0f || evt.Kind >= FormVisual.taunt))
            playback.Ring = CreateRing(part, evt.Kind is FormVisual.ground or FormVisual.blast || damageField ? GroundEffectOrder : 0);

        active.Add(evt.Id, playback);
        Draw(playback, now);
    }

    private static void DrawCurvedTrail(Playback playback, Vector2 point, double now)
    {
        var history = playback.ShotHistory;
        if (history.Count == 0 || now > history[history.Count - 1].Time)
            history.Add((now, point));
        else
            history[history.Count - 1] = (now, point);
        while (history.Count > 64 || history.Count > 1 && now - history[0].Time > .075d)
            history.RemoveAt(0);
        var line = playback.ShotTrail;
        line.enabled = history.Count > 1;
        if (!line.enabled)
            return;
        line.positionCount = history.Count;
        Vector2 previous = point;
        float length = 0f;
        int count = 0;
        for (int i = history.Count - 1; i >= 0; i--)
        {
            Vector2 next = history[i].Point;
            float segment = Vector2.Distance(previous, next);
            if (length + segment > 2.05f)
                next = Vector2.Lerp(previous, next, (2.05f - length) / segment);
            line.SetPosition(count++, (Vector3)next + Vector3.back * .34f);
            length += segment;
            previous = next;
            if (length >= 2.05f)
                break;
        }
        line.positionCount = count;
    }

    private void Draw(Playback playback, double now)
    {
        var evt = playback.Event;
        float age = Mathf.Clamp((float)(now - evt.Started), 0f, evt.Duration);
        float progress = age / evt.Duration;
        Vector2 point = evt.Point;
        Vector2 shotDirection = evt.Direction;
        Quaternion billboard = Camera.main != null ? Camera.main.transform.rotation : Quaternion.identity;
        if (playback.BuffArrows != null)
        {
            var (recipient, player) = find(evt.Target);
            if (recipient == null)
            {
                foreach (SpriteRenderer arrow in playback.BuffArrows) arrow.enabled = false;
                return;
            }
            ArenaPickupKind kind = evt.Kind switch
            {
                FormVisual.haste => ArenaPickupKind.MoveSpeed,
                FormVisual.power => ArenaPickupKind.Damage,
                _ => ArenaPickupKind.AttackSpeed
            };
            BuffArrowView.Draw(playback.BuffArrows, recipient.position, billboard, now, kind, player?.NetworkObjectId ?? evt.Target);
            return;
        }
        if (evt.Channel == 2)
        {
            point = DisplayShot(playback, now, out Vector2 velocity);
            if (velocity.sqrMagnitude > .000001f)
                shotDirection = velocity.normalized;
            if (playback.ProjectileArtwork != null)
            {
                Vector2 screen = FoxAnimator.ProjectAttackDirection(shotDirection, billboard);
                int facing = playback.ProjectileOwner != null ? playback.ProjectileOwner.CombatFacing(shotDirection)
                    : FoxAnimator.ScreenDirection(screen.x, screen.y);
                playback.ProjectileArtwork.sprite = playback.ProjectileSkill.EffectFrame(facing);
                playback.ProjectileArtwork.flipX = facing > 4;
                var art = playback.ProjectileArtwork.transform;
                art.SetPositionAndRotation((Vector3)point + Vector3.back * .34f,
                    playback.ProjectileOwner != null ? playback.ProjectileOwner.CombatAnimator.ArtRotation : billboard);
                art.localScale = Vector3.one * TrialCombatEffects.ProjectileVisualSize(evt.Radius) * (52f / 48f);
            }
            if (playback.GroundShotGuide != null)
                playback.GroundShotGuide.Update(point, Mathf.Max(.05f, evt.Radius));
            if (playback.ShotTrail != null)
                DrawCurvedTrail(playback, point, now);
        }
        else if (evt.Target != FormCombatWorld.NoActor && find(evt.Target).Follow is Transform follow && follow != null)
            point = follow.position;
        else if (evt.Kind == FormVisual.moving)
            point += evt.Direction * age;

        if (playback.PixelSlash != null)
        {
            DrawPixelSlash(playback, point, progress);
            playback.GroundMeleeGuide?.Update(point, evt.Direction, progress);
            return;
        }
        if (playback.GlyphLines != null)
        {
            DrawGlyph(playback, point, age, progress, billboard);
            return;
        }
        if (playback.MovementLines != null)
        {
            DrawMovement(playback, point, progress);
            return;
        }

        if (playback.BurnFlames != null)
        {
            DrawBurn(playback.BurnFlames, point, billboard, age, LifeLeft(evt, now));
            return;
        }

        if (playback.DamageRipple != null)
        {
            DrawDamageField(playback, point, now, billboard);
            return;
        }

        playback.Explosion?.Draw(point, evt.Radius, progress, billboard);
        bool area = ShowsAreaBoundary(evt.Kind);
        float radius = playback.WaveRim != null
            ? FormField.WaveRadius(evt.Radius, evt.Duration, now - evt.Started) : evt.Radius;
        float waveStrength = playback.WaveRim != null ? FormField.WaveStrength(evt.Radius, radius) : 1f;
        if (playback.WaveRim != null)
            DrawWave(playback, point, radius, waveStrength);
        else if (playback.Ring != null)
        {
            if (evt.Kind == FormVisual.blast)
            {
                Color blastColor = RangeGuideRenderer.RimColor(playback.EnemyTint);
                float ease = 1f - (1f - progress) * (1f - progress);
                blastColor.a = Mathf.Clamp01((1f - progress) * 1.45f) * .80f;
                DrawRing(playback.Ring, point, radius * Mathf.Lerp(.82f, 1f, ease), .06f, blastColor, Mathf.Lerp(.055f, .024f, progress));
            }
            else
            {
                Color color = Tint(evt.Kind);
                float drawRadius = radius > .05f ? radius : .62f;
                float pulse = evt.Kind is FormVisual.pull or FormVisual.trap or >= FormVisual.taunt
                    ? (Mathf.Cos(age * 10f) + 1f) * .5f : 1f;
                color.a = Mathf.Lerp(.62f, .98f, pulse);
                DrawRing(playback.Ring, evt.Kind == FormVisual.tether ? evt.Point : point, drawRadius, .09f, color, Mathf.Lerp(.028f, .058f, pulse));
            }
        }

        if (playback.Fill != null)
            DrawSlowArea(playback, point, radius, age, billboard);

        if (playback.Artwork != null)
        {
            bool explosion = playback.Explosion != null;
            int frame = explosion ? Mathf.Min(3, (int)(progress * 4f)) : Mathf.FloorToInt(age * 9f) % 4;
            playback.Artwork.sprite = playback.Skill.Overlay[frame];
            float size = explosion ? Mathf.Clamp(radius, .48f, 5f) * Mathf.Lerp(1.05f, 2f, progress)
                : area ? radius * 2f : evt.Channel == 2 ? Mathf.Max(.25f, evt.Radius * 1.6f) : .62f;
            Vector3 position = (Vector3)point + Vector3.back * (area ? .06f : .43f);
            if (explosion)
                position += billboard * Vector3.up * (size * .17f);
            playback.Artwork.transform.SetPositionAndRotation(position, area ? Quaternion.identity : billboard);
            playback.Artwork.transform.localScale = Vector3.one * size;
            float alpha = explosion ? .7f * (1f - progress) : evt.Kind == FormVisual.ground ? .38f : area ? .9f : .94f;
            playback.Artwork.color = new Color(1f, 1f, 1f, alpha * waveStrength);
        }

        if (playback.Icon == null)
            return;
        if (playback.WhiteboxAttack)
        {
            Vector3 screen = Quaternion.Inverse(billboard) * (Vector3)shotDirection;
            float angle = Mathf.Atan2(screen.y, screen.x) * Mathf.Rad2Deg;
            bool shot = evt.Channel == 2;
            if (shot)
            {
                bool boomerang = evt.Kind == FormVisual.@return;
                int frame = Mathf.FloorToInt(age * 16f) & 3;
                playback.Icon.sprite = WhiteboxProjectileSprite(evt.Kind, frame);
                float pop = age < .06f ? Mathf.Lerp(1.18f, 1f, age / .06f) : 1f;
                float size = (boomerang ? Mathf.Clamp(evt.Radius * 2.55f, .68f, 4.2f)
                    : Mathf.Clamp(evt.Radius * 5.6f, .98f, 5.2f)) * pop;
                float spin = boomerang ? age * 820f : angle;
                float tailEmerge = boomerang ? 1f : Mathf.Lerp(.42f, 1f, Mathf.Clamp01(age / .06f));
                playback.Icon.transform.SetPositionAndRotation((Vector3)point + Vector3.back * .34f,
                    billboard * Quaternion.Euler(0f, 0f, spin));
                playback.Icon.transform.localScale = new Vector3(size * tailEmerge, size, size);
                playback.Icon.color = Color.white;
                return;
            }
            float slashSize = Mathf.Lerp(.70f, 1.35f, Mathf.Sqrt(progress));
            float alpha = Mathf.Clamp01((1f - progress) * 2.8f);
            playback.Icon.transform.SetPositionAndRotation((Vector3)point + Vector3.back * .52f,
                billboard * Quaternion.Euler(0f, 0f, angle));
            playback.Icon.transform.localScale = Vector3.one * slashSize;
            playback.Icon.color = new Color(1f, 1f, 1f, alpha);
            return;
        }
        if (evt.Kind == FormVisual.shield)
        {
            DrawShield(playback.Icon, point, billboard, age, LifeLeft(evt, now));
            return;
        }
        Vector3 offset = Vector3.back * (area ? .11f : .51f);
        float sizeIcon = area ? Mathf.Clamp(radius * .62f, .12f, .57f) : .44f;
        float alphaIcon = evt.Channel == 2 || area ? .88f : Mathf.Min(1f, (1f - progress) * 8f);
        if (evt.Kind == FormVisual.slow)
        {
            float phase = Mathf.Repeat(age / .7f, 1f);
            offset += billboard * Vector3.up * Mathf.Lerp(.68f, .18f, phase);
            alphaIcon *= Mathf.Clamp01(6f * Mathf.Min(phase, 1f - phase));
            sizeIcon = .52f;
        }
        else if (evt.Kind == FormVisual.poison)
        {
            offset += billboard * new Vector3(-.27f + Mathf.Sin(age * 8f) * .07f, .65f + Mathf.Sin(age * 6f) * .10f, 0f);
        }
        else if (evt.Kind == FormVisual.mark)
        {
            float pop = age < .12f ? Mathf.Lerp(1.30f, 1f, age / .12f) : 1f;
            offset += billboard * new Vector3(0f, .72f + Mathf.Sin(age * 5.2f) * .06f, 0f);
            sizeIcon = .56f * pop;
            alphaIcon = Mathf.Min(1f, (1f - progress) * 9f);
        }
        else if (evt.Kind == FormVisual.parry)
            sizeIcon = Mathf.Lerp(.52f, 1.15f, progress);
        else if (evt.Kind >= FormVisual.taunt)
        {
            float pop = age < .16f ? Mathf.Lerp(1.38f, 1f, age / .16f) : 1f;
            float bob = Mathf.Sin(age * 6.5f) * .06f;
            offset += billboard * new Vector3(0f, .82f + bob, 0f);
            sizeIcon = .56f * pop;
            alphaIcon = Mathf.Min(1f, (1f - progress) * 8f);
        }
        if (evt.Channel == 2)
        {
            if (!playback.ShotFallback)
            {
                offset -= (Vector3)shotDirection * Mathf.Max(.16f, evt.Radius * .85f);
                sizeIcon = Mathf.Max(.20f, evt.Radius * 1.1f);
            }
            else
                sizeIcon = TrialCombatEffects.ProjectileVisualSize(evt.Radius);
        }
        playback.Icon.transform.SetPositionAndRotation((Vector3)point + offset, area ? Quaternion.identity : billboard);
        playback.Icon.transform.localScale = Vector3.one * sizeIcon;
        var iconTint = evt.Scope == FormCombatWorld.TdScope && evt.Channel == 2
            ? RangeGuideRenderer.RimColor(playback.EnemyTint) : Color.white;
        iconTint.a = alphaIcon;
        playback.Icon.color = iconTint;
    }

    private static void DrawGlyph(Playback playback, Vector2 point, float age, float progress, Quaternion billboard)
    {
        FormVfxEvent evt = playback.Event;
        LineRenderer[] lines = playback.GlyphLines;
        float radius = evt.Radius;
        if (evt.Kind == FormVisual.charge)
        {
            float chargeTime = FormAttack.FullChargeTime;
            float t = Mathf.Clamp01(age / chargeTime);
            bool full = age >= chargeTime;
            float overAge = Mathf.Max(0f, age - chargeTime);
            float snapT = full ? Mathf.Clamp01(overAge / .24f) : 0f;
            float pulse = (Mathf.Sin((full ? overAge : age) * (full ? 12f : 7f)) + 1f) * .5f;
            float alpha = Mathf.Clamp01(age / .09f) * Mathf.Clamp01((1f - progress) * 8f);

            Color warmGold = new(.93f, .76f, .47f);
            Color hotGold = new(1f, .95f, .72f);
            Color astralCyan = new(.72f, .94f, 1f);
            Color ringCol = Color.Lerp(warmGold, hotGold, full ? .68f + .32f * pulse : t * .75f);
            ringCol.a = alpha * (full ? .92f : Mathf.Lerp(.48f, .86f, t));

            // 1) Ground base rune ring (subtle, crisp, never obscures character sprite).
            lines[0].enabled = true;
            lines[0].loop = true;
            lines[0].positionCount = AreaSegments;
            float baseR = full ? .56f + pulse * .03f : Mathf.Lerp(.66f, .54f, t);
            DrawRing(lines[0], point, baseR, .09f, ringCol, full ? .044f : Mathf.Lerp(.024f, .038f, t));

            // 2) Contracting focus ring (gathers energy inward) -> crisp full-charge snap ring at 100%.
            lines[1].enabled = true;
            lines[1].loop = true;
            lines[1].positionCount = AreaSegments;
            if (!full)
            {
                float focusR = Mathf.Lerp(1.04f, .42f, Mathf.Pow(t, 1.25f));
                Color focusCol = Color.Lerp(astralCyan, hotGold, t);
                focusCol.a = alpha * Mathf.Lerp(.35f, .90f, t);
                DrawRing(lines[1], point, focusR, .11f, focusCol, Mathf.Lerp(.022f, .046f, t));
            }
            else if (snapT < 1f)
            {
                float ease = 1f - (1f - snapT) * (1f - snapT);
                Color snapCol = new(1f, .97f, .82f, alpha * (1f - snapT));
                DrawRing(lines[1], point, Mathf.Lerp(.44f, 1.06f, ease), .13f, snapCol, Mathf.Lerp(.068f, .016f, snapT));
            }
            else
            {
                Color haloCol = new(hotGold.r, hotGold.g, hotGold.b, alpha * (.42f + .30f * pulse));
                DrawRing(lines[1], point, .72f + pulse * .05f, .10f, haloCol, .026f);
            }

            // 3) 4 orbiting golden-astral rune arcs accelerating and tightening inward.
            float orbitAngle = age * (1.5f + 1.8f * t) + (full ? overAge * 1.4f : 0f);
            float arcRadius = full ? .68f + pulse * .03f : Mathf.Lerp(.88f, .64f, t);
            float arcSpan = full ? Mathf.PI * .28f : Mathf.Lerp(Mathf.PI * .18f, Mathf.PI * .26f, t);
            Color arcCol = Color.Lerp(warmGold, hotGold, full ? .75f : t * .6f);
            arcCol.a = alpha * (full ? .92f : Mathf.Lerp(.50f, .88f, t));
            for (int i = 0; i < 4; i++)
            {
                lines[2 + i].enabled = true;
                float a0 = orbitAngle + i * (Mathf.PI * .5f);
                DrawArc(lines[2 + i], point, arcRadius, a0, a0 + arcSpan, .11f, arcCol, full ? .040f : .032f, false);
            }

            // 4) 6 inward-converging astral energy streaks drawn into the caster.
            Vector3 core = (Vector3)point + Vector3.back * .46f;
            float streakRate = full ? 2.4f : Mathf.Lerp(1.35f, 2.2f, t);
            for (int i = 0; i < 6; i++)
            {
                lines[6 + i].enabled = true;
                float phase = Mathf.Repeat(age * streakRate + i / 6f, 1f);
                float ang = i * (Mathf.PI / 3f) + age * .95f + (1f - phase) * .45f;
                float rOuter = Mathf.Lerp(full ? .88f : 1.02f, .18f, phase * phase);
                float rInner = Mathf.Max(.10f, rOuter - Mathf.Lerp(.22f, .12f, phase));
                float yLift0 = Mathf.Lerp(.08f, .36f, phase);
                float yLift1 = Mathf.Lerp(.14f, .42f, phase);
                Vector3 p0 = core + billboard * new Vector3(Mathf.Cos(ang) * rOuter, Mathf.Sin(ang) * rOuter * .58f + yLift0, 0f);
                Vector3 p1 = core + billboard * new Vector3(Mathf.Cos(ang) * rInner, Mathf.Sin(ang) * rInner * .58f + yLift1, 0f);
                Color sCol = i % 3 == 0 ? Color.Lerp(astralCyan, hotGold, full ? .7f : .35f) : Color.Lerp(warmGold, hotGold, phase);
                sCol.a = alpha * Mathf.Sin(phase * Mathf.PI) * (full ? .95f : Mathf.Lerp(.55f, .92f, t));
                Line(lines[6 + i], p0, p1, sCol, i % 2 == 0 ? .036f : .026f);
            }

            // 5) 4-point starlight glint blooming at full charge (unmistakable "full power ready" cue).
            float glintStrength = full
                ? Mathf.Lerp(1.25f, .72f + .24f * pulse, snapT)
                : Mathf.InverseLerp(.78f, 1f, t) * .65f;
            bool showGlint = glintStrength > .02f;
            lines[12].enabled = lines[13].enabled = showGlint;
            if (showGlint)
            {
                Vector3 starCenter = (Vector3)point + Vector3.back * .56f + billboard * Vector3.up * (.64f + Mathf.Sin(age * 6f) * .03f);
                float hLen = .24f * glintStrength;
                float vLen = .30f * glintStrength;
                Color starCol = new(1f, .97f, .80f, alpha * Mathf.Clamp01(glintStrength));
                Line(lines[12], starCenter - billboard * Vector3.right * hLen, starCenter + billboard * Vector3.right * hLen, starCol, .036f);
                Line(lines[13], starCenter - billboard * Vector3.up * vLen, starCenter + billboard * Vector3.up * vLen, starCol, .036f);
            }
            return;
        }
        if (evt.Kind == FormVisual.cleanse)
        {
            Vector3 origin = (Vector3)point + Vector3.back * .56f;
            Color blue = Tint(FormVisual.cleanse);
            for (int i = 0; i < lines.Length; i++)
            {
                float phase = Mathf.Clamp01(progress * 1.26f - (i % 5) * .06f);
                Color color = Color.Lerp(blue, new Color(.80f, .96f, 1f), i % 3 * .28f);
                color.a = Mathf.SmoothStep(0, 1, phase * 9f) * (1f - phase);
                float sweep = i * 2.39996f + phase * 3.4f;
                float height = .12f + (i % 7) * .23f + phase * .28f;
                float x = Mathf.Cos(sweep) * (.33f + (i % 4) * .065f);
                Vector3 spark = origin + billboard * new Vector3(x, height, 0);
                Vector3 glint = billboard * new Vector3(i % 2 == 0 ? .08f : -.08f, .17f, 0f);
                Line(lines[i], spark, spark + glint, color, i % 4 == 0 ? .044f : .026f);
            }
            return;
        }
        if (evt.Kind == FormVisual.heal)
        {
            Color green = Tint(evt.Kind);
            green.a = 1f - progress;
            float size = radius > 0f ? radius : .56f;
            DrawRing(lines[0], point, size, .11f, green, .035f);
            DrawRing(lines[1], point, size * Mathf.Lerp(.22f, 1f, progress), .14f, green, .075f);
            return;
        }
        if (evt.Kind == FormVisual.cripple)
        {
            float fade = Mathf.Clamp01((1f - progress) * 6f);
            var steel = new Color(.46f, .60f, .86f, .88f * fade);
            var bright = new Color(.78f, .86f, 1f, .92f * fade);
            float pulse = .52f + Mathf.Sin(age * 6f) * .04f;
            DrawRing(lines[0], point, pulse, .08f, steel, .048f);
            DrawRing(lines[1], point, pulse * .68f, .10f, bright, .032f);
            Vector3 origin = (Vector3)point + Vector3.back * .52f;
            for (int i = 0; i < 4; i++)
            {
                float phase = Mathf.Repeat(age * 1.65f + i * .25f, 1f);
                float alpha = Mathf.Clamp01(5f * Mathf.Min(phase, 1f - phase)) * fade;
                Color c = Color.Lerp(steel, bright, .45f);
                c.a = alpha;
                float x = (i - 1.5f) * .24f;
                float topY = Mathf.Lerp(.92f, .24f, phase);
                Vector3 top = origin + billboard * new Vector3(x, topY, 0f);
                Vector3 tip = origin + billboard * new Vector3(x, topY - .22f, 0f);
                Line(lines[2 + i], top, tip, c, .046f);
                Vector3 barL = origin + billboard * new Vector3(x - .09f, topY - .15f, 0f);
                Vector3 barR = origin + billboard * new Vector3(x + .09f, topY - .15f, 0f);
                Line(lines[6 + i], barL, barR, c, .042f);
            }
            return;
        }
        if (evt.Kind == FormVisual.bomb)
        {
            float freq = Mathf.Lerp(9f, 44f, progress * progress);
            float blink = (Mathf.Sin(age * freq) + 1f) * .5f;
            Color crimson = new(.92f, .22f, .14f, Mathf.Lerp(.55f, .96f, blink));
            Color hot = Color.Lerp(new Color(1f, .44f, .16f), new Color(1f, .92f, .48f), blink * (.35f + .65f * progress));
            hot.a = Mathf.Lerp(.68f, 1f, blink);
            float blastRadius = radius > 0f ? radius : 1.9f;
            DrawRing(lines[0], point, blastRadius, .10f, crimson, Mathf.Lerp(.034f, .062f, progress));
            DrawRing(lines[1], point, blastRadius * Mathf.Lerp(.96f, .14f, progress), .12f, hot, .042f);
            Vector3 center = (Vector3)point + Vector3.back * .58f + billboard * Vector3.up * (.72f + Mathf.Sin(age * 8f) * .04f);
            float s = Mathf.Lerp(.17f, .25f, progress * blink);
            Vector3 u = billboard * Vector3.up * s, r = billboard * Vector3.right * s;
            Line(lines[2], center + u, center + r, hot, .052f);
            Line(lines[3], center + r, center - u, hot, .052f);
            Line(lines[4], center - u, center - r, hot, .052f);
            Line(lines[5], center - r, center + u, hot, .052f);
            float glint = s * Mathf.Lerp(.55f, 1.35f, blink);
            Line(lines[6], center + billboard * new Vector3(-glint, -glint, 0), center + billboard * new Vector3(glint, glint, 0), hot, .036f);
            Line(lines[7], center + billboard * new Vector3(-glint, glint, 0), center + billboard * new Vector3(glint, -glint, 0), hot, .036f);
            Line(lines[8], center + u, center + u * 1.6f + r * .35f, new Color(1f, .95f, .65f, hot.a), .040f);
            Line(lines[9], center + u * 1.6f + r * .35f, center + u * (1.8f + blink * .3f) + r * (.55f - blink * .2f),
                new Color(1f, .68f, .24f, blink), .055f);
            return;
        }
        if (evt.Kind == FormVisual.drain)
        {
            Vector2 from = evt.Point;
            Vector2 to = evt.Target != FormCombatWorld.NoActor ? point : evt.Point + evt.Direction;
            Vector2 delta = to - from;
            Vector2 dir = delta.sqrMagnitude > .0001f ? delta.normalized : Vector2.right;
            Vector2 side = new(-dir.y, dir.x);
            float opacity = 1f - progress;
            var ruby = new Color(.90f, .16f, .38f, opacity);
            var rose = new Color(1f, .52f, .68f, opacity);
            DrawRing(lines[0], to, Mathf.Lerp(.20f, .68f, progress), .11f, ruby, .048f * opacity);
            DrawRing(lines[1], to, Mathf.Lerp(.55f, .18f, progress), .14f, rose, .034f * opacity);
            for (int i = 0; i < 7; i++)
            {
                float head = Mathf.Clamp01(progress * 1.38f - (i % 4) * .08f);
                float tail = Mathf.Max(0f, head - .26f);
                float arch = (i == 0 ? 0f : (i % 2 == 0 ? 1f : -1f) * (.18f + (i / 2) * .12f));
                Vector2 a = Vector2.Lerp(from, to, tail) + side * (Mathf.Sin(tail * Mathf.PI) * arch);
                Vector2 b = Vector2.Lerp(from, to, head) + side * (Mathf.Sin(head * Mathf.PI) * arch);
                Color c = i % 2 == 0 ? ruby : rose;
                c.a = Mathf.Clamp01(Mathf.Sin(head * Mathf.PI) * 1.4f) * (1f - progress * .5f);
                Line(lines[2 + i], (Vector3)a + Vector3.back * .42f, (Vector3)b + Vector3.back * .42f, c, i == 0 ? .060f : .042f);
            }
            return;
        }
        if (evt.Kind == FormVisual.recall)
        {
            var gold = new Color(.98f, .84f, .38f, 1f);
            var cyan = new Color(.44f, .90f, 1f, 1f);
            if (radius > 0f)
            {
                float urgency = .68f + .32f * Mathf.Sin(age * Mathf.Lerp(5f, 22f, progress));
                gold.a = .88f * urgency;
                cyan.a = .90f;
                DrawRing(lines[0], point, radius, .10f, gold, .046f);
                DrawRing(lines[1], point, radius * Mathf.Lerp(.82f, .34f, progress), .12f, cyan, .038f);
                Vector2 handA = Direction(Mathf.PI * .5f - progress * Mathf.PI * 2f) * (radius * .78f);
                Vector2 handB = Direction(Mathf.PI * .5f - progress * Mathf.PI * 6f) * (radius * .52f);
                Line(lines[2], Ground(point), Ground(point + handA), gold, .050f);
                Line(lines[3], Ground(point), Ground(point + handB), cyan, .036f);
                for (int i = 0; i < 4; i++)
                {
                    float a = i * (Mathf.PI * .5f) + age * 1.1f;
                    Vector2 rim = point + Direction(a) * (radius * .65f);
                    float rise = Mathf.Repeat(age * 1.4f + i * .25f, 1f);
                    Vector3 baseP = (Vector3)rim + Vector3.back * .18f + billboard * Vector3.up * (rise * .65f);
                    Color pc = i % 2 == 0 ? cyan : gold;
                    pc.a = Mathf.Sin(rise * Mathf.PI) * .92f;
                    Line(lines[4 + i], baseP, baseP + billboard * Vector3.up * .24f, pc, .040f);
                    Vector2 tickA = point + Direction(i * (Mathf.PI * .5f)) * (radius * .85f);
                    Vector2 tickB = point + Direction(i * (Mathf.PI * .5f)) * (radius * 1.06f);
                    Line(lines[8 + i], Ground(tickA), Ground(tickB), gold, .036f);
                }
                return;
            }
            float fade = 1f - progress;
            gold.a = cyan.a = fade;
            Vector2 dest = point + evt.Direction;
            DrawRing(lines[0], point, Mathf.Lerp(.22f, .78f, progress), .08f, cyan, .044f * fade);
            DrawRing(lines[1], dest, Mathf.Lerp(.86f, .20f, progress), .08f, gold, .056f * fade);
            Vector2 d = evt.Direction.sqrMagnitude > .0001f ? evt.Direction.normalized : Vector2.right;
            Vector2 perp = new(-d.y, d.x);
            for (int i = 0; i < 6; i++)
            {
                float t0 = Mathf.Clamp01(progress * 1.25f - i * .07f);
                float t1 = Mathf.Min(1f, t0 + .22f);
                float wave = Mathf.Sin((t0 + t1) * Mathf.PI + i) * .16f;
                Vector2 a = point + evt.Direction * t0 + perp * wave;
                Vector2 b = point + evt.Direction * t1 - perp * wave;
                Line(lines[2 + i], (Vector3)a + Vector3.back * .34f, (Vector3)b + Vector3.back * .34f,
                    i % 2 == 0 ? gold : cyan, .052f * fade);
            }
            for (int i = 0; i < 4; i++)
            {
                float ang = i * (Mathf.PI * .5f) + progress * 3.2f;
                Vector2 ray = Direction(ang);
                Vector2 s0 = dest + ray * Mathf.Lerp(.16f, .76f, progress);
                Line(lines[8 + i], (Vector3)s0 + Vector3.back * .32f, (Vector3)(s0 + ray * .22f) + Vector3.back * .32f,
                    i % 2 == 0 ? gold : cyan, .044f * fade);
            }
            return;
        }
        if (evt.Kind == FormVisual.bloodpact)
        {
            float fade = 1f - progress;
            var crimson = new Color(.88f, .14f, .28f, fade);
            var bright = new Color(1f, .44f, .54f, fade);
            DrawRing(lines[0], point, Mathf.Lerp(.78f, .18f, progress), .08f, crimson, .055f * fade);
            DrawRing(lines[1], point, Mathf.Lerp(.22f, .64f, progress), .11f, bright, .036f * fade);
            for (int i = 0; i < 6; i++)
            {
                float ang = i * (Mathf.PI / 3f) + progress * 2.4f;
                Vector2 ray = Direction(ang);
                float dist = Mathf.Lerp(.72f, .12f, progress);
                Vector3 a = (Vector3)(point + ray * dist) + Vector3.back * .28f + billboard * Vector3.up * (.15f + progress * .42f);
                Vector3 b = a + billboard * Vector3.up * .22f;
                Line(lines[2 + i], a, b, i % 2 == 0 ? crimson : bright, .048f * fade);
            }
            return;
        }
        if (evt.Kind == FormVisual.whiffbacklash)
        {
            float fade = Mathf.Clamp01((1f - progress) * 5f);
            var backlashColor = new Color(.74f, .24f, .92f, .90f * fade);
            var spark = new Color(.98f, .54f, 1f, .95f * fade);
            DrawRing(lines[0], point, .55f + Mathf.Sin(age * 16f) * .04f, .09f, backlashColor, .050f);
            DrawRing(lines[1], point, .36f, .11f, spark, .032f);
            Vector3 origin = (Vector3)point + Vector3.back * .52f;
            for (int i = 0; i < 6; i++)
            {
                float a = i * (Mathf.PI / 3f) + age * 2.8f;
                float zig = Mathf.Sin(age * 28f + i * 1.9f) * .09f;
                Vector3 p0 = origin + billboard * new Vector3(Mathf.Cos(a) * .36f, .76f, 0f);
                Vector3 p1 = origin + billboard * new Vector3(Mathf.Cos(a) * .22f + zig, .32f, 0f);
                Line(lines[2 + i], p0, p1, i % 2 == 0 ? backlashColor : spark, .044f);
            }
            return;
        }
        if (evt.Kind == FormVisual.vulnerable)
        {
            float fade = Mathf.Clamp01((1f - progress) * 6f);
            float blink = (Mathf.Sin(age * 13f) + 1f) * .5f;
            Color magenta = Color.Lerp(new Color(.92f, .18f, .48f), new Color(1f, .78f, .42f), blink * .45f);
            magenta.a = Mathf.Lerp(.65f, 1f, blink) * fade;
            DrawRing(lines[0], point, .58f + blink * .05f, .09f, magenta, .044f);
            DrawRing(lines[1], point, .44f, .11f, new Color(1f, .42f, .66f, .65f * fade), .028f);
            Vector3 center = (Vector3)point + Vector3.back * .58f + billboard * Vector3.up * (.78f + Mathf.Sin(age * 7f) * .05f);
            float s = .22f + blink * .04f;
            Vector3 topL = center + billboard * new Vector3(-s, s * .75f, 0f);
            Vector3 topR = center + billboard * new Vector3(s, s * .75f, 0f);
            Vector3 bot = center + billboard * new Vector3(0f, -s * .95f, 0f);
            Line(lines[2], topL, topR, magenta, .052f);
            Line(lines[3], topR, bot, magenta, .052f);
            Line(lines[4], bot, topL, magenta, .052f);
            Line(lines[5], center + billboard * Vector3.up * (s * .42f), center - billboard * Vector3.up * (s * .25f),
                new Color(1f, .94f, .72f, magenta.a), .046f);
            Line(lines[6], center - billboard * Vector3.up * (s * .45f), center - billboard * Vector3.up * (s * .62f),
                new Color(1f, .94f, .72f, magenta.a), .050f);
            return;
        }
        if (evt.Kind == FormVisual.friendlyfire)
        {
            float fade = 1f - progress;
            var amber = new Color(1f, .66f, .18f, fade);
            var red = new Color(1f, .30f, .20f, fade);
            DrawRing(lines[0], point, Mathf.Lerp(.28f, .86f, progress), .09f, amber, .052f * fade);
            DrawRing(lines[1], point, Mathf.Lerp(.18f, .62f, progress), .11f, red, .036f * fade);
            for (int i = 0; i < 4; i++)
            {
                float ang = i * (Mathf.PI * .5f) + Mathf.PI * .25f;
                Vector2 ray = Direction(ang);
                Vector2 p0 = point + ray * Mathf.Lerp(.24f, .70f, progress);
                Line(lines[2 + i], Ground(p0), Ground(p0 + ray * .22f), i % 2 == 0 ? amber : red, .050f * fade);
            }
            return;
        }
        if (evt.Kind == FormVisual.trap)
        {
            const float armTime = FormCombatWorld.TrapArmSeconds;
            bool friendly = playback.FriendlyTrap;
            bool armed = age >= armTime;
            bool clip = ArenaWallClip.ActiveAt(point);
            float size = Mathf.Clamp(radius * .52f, .14f, .58f);

            if (!armed)
            {
                // Stage 1 (0..1s): Burying / Arming — safe to cross, amber -> urgent orange with live 0..100% fill arc.
                float t = Mathf.Clamp01(age / armTime);
                float urgency = Mathf.Clamp01((t - .62f) / .38f);
                float flicker = .86f + Mathf.Sin(age * Mathf.Lerp(7f, 26f, urgency)) * (.08f + .10f * urgency);
                float alpha = (friendly ? .84f : 1f) * flicker;
                Color primary = Color.Lerp(new Color(.96f, .80f, .36f), new Color(1f, .44f, .14f), urgency * urgency);
                Color bright = Color.Lerp(new Color(1f, .95f, .68f), new Color(1f, .78f, .42f), urgency);
                primary.a = alpha;
                bright.a = alpha;

                // 4 rotating dashed outer arcs (visually unfinished / not locked yet).
                float spin = age * .85f;
                int[] dashSlots = { 0, 11, 12, 13 };
                for (int d = 0; d < 4; d++)
                {
                    lines[dashSlots[d]].enabled = true;
                    float a0 = spin + d * (Mathf.PI * .5f);
                    DrawArc(lines[dashSlots[d]], point, radius, a0, a0 + Mathf.PI * .34f, .11f,
                        new Color(primary.r, primary.g, primary.b, alpha * .78f), .042f, clip);
                }

                // Live clockwise arming progress ring (0% -> 100%).
                lines[1].enabled = t > .02f;
                if (lines[1].enabled)
                    DrawArc(lines[1], point, radius * .90f, Mathf.PI * .5f,
                        Mathf.PI * .5f - Mathf.PI * 2f * t, .13f, bright, Mathf.Lerp(.048f, .072f, urgency), clip);

                // 4 converging jaws closing inward from perimeter toward center as it buries.
                float jawOuter = Mathf.Lerp(radius * .84f, size * 1.12f, t * t);
                float jawInner = Mathf.Lerp(radius * .62f, size * .56f, t * t);
                for (int i = 0; i < 4; i++)
                {
                    lines[2 + i].enabled = true;
                    float ang = i * (Mathf.PI * .5f) + Mathf.PI * .25f;
                    Vector2 dir = Direction(ang);
                    Vector2 side = new(-dir.y, dir.x);
                    Line(lines[2 + i],
                        Ground(point + dir * jawOuter + side * .12f),
                        Ground(point + dir * jawInner), primary, .054f);
                }

                // 4 inward burying dust/spark ticks converging to center.
                for (int i = 0; i < 4; i++)
                {
                    lines[6 + i].enabled = true;
                    float phase = Mathf.Repeat(age * 2.1f + i * .25f, 1f);
                    float ang = i * (Mathf.PI * .5f);
                    Vector2 dir = Direction(ang);
                    float p0 = Mathf.Lerp(radius * .74f, size * .22f, phase);
                    float p1 = Mathf.Max(0f, p0 - .18f);
                    Color dust = new(bright.r, bright.g, bright.b, Mathf.Sin(phase * Mathf.PI) * alpha * .85f);
                    Line(lines[6 + i], Ground(point + dir * p0), Ground(point + dir * p1), dust, .036f);
                }

                // Center pulsing core ring growing toward lock-in.
                lines[10].enabled = true;
                DrawRing(lines[10], point, size * Mathf.Lerp(.18f, .44f, t), .14f, bright, .038f);
                return;
            }

            // Stage 2 & 3 (age >= 1.0s): Armed & Lethal! Snap flash -> pulsing danger warning -> stealth fade for enemies.
            float armedAge = age - armTime;
            float snapT = Mathf.Clamp01(armedAge / .24f);
            float stealthWindow = Mathf.Max(.2f, FormCombatWorld.TrapWarningSeconds - armTime);
            float enemyFade = friendly ? 1f
                : 1f - Mathf.Clamp01((armedAge - stealthWindow * .55f) / (stealthWindow * .45f));
            float sinkScale = friendly ? 1f : Mathf.Lerp(1f, .88f, 1f - enemyFade);
            float baseOpacity = friendly
                ? Mathf.Lerp(.95f, playback.TrapOpacity, Mathf.Clamp01(armedAge / .35f))
                : enemyFade;
            float pulse = (Mathf.Sin(armedAge * (friendly ? 5f : 15f)) + 1f) * .5f;
            float alphaArmed = baseOpacity * (friendly ? (.84f + .16f * pulse) : (.78f + .22f * pulse));

            Color danger = friendly
                ? Color.Lerp(new Color(1f, .64f, .24f), new Color(.96f, .78f, .36f), Mathf.Clamp01(armedAge / .35f))
                : Color.Lerp(new Color(1f, .20f, .18f), new Color(1f, .42f, .22f), pulse);
            Color hotCore = friendly
                ? new Color(1f, .92f, .60f, alphaArmed)
                : Color.Lerp(new Color(1f, .94f, .74f), new Color(1f, .32f, .22f), 1f - pulse);
            danger.a = alphaArmed;
            hotCore.a = alphaArmed;

            // Hide construction dashes once solid ring snaps closed.
            lines[11].enabled = false;
            lines[12].enabled = false;
            lines[13].enabled = false;

            // Solid closed lethal perimeter ring.
            lines[0].enabled = true;
            lines[0].loop = true;
            lines[0].positionCount = AreaSegments;
            DrawRing(lines[0], point, radius * sinkScale, .13f, danger,
                (friendly ? .046f : Mathf.Lerp(.060f, .082f, pulse)) * Mathf.Lerp(1.35f, 1f, snapT));

            // Lock-in snap shockwave (1.00..1.24s), then inner armed pulse ring.
            lines[1].enabled = true;
            lines[1].loop = true;
            lines[1].positionCount = AreaSegments;
            if (snapT < 1f)
            {
                Color snapCol = new(1f, .94f, .72f, (1f - snapT) * (friendly ? .85f : 1f));
                DrawRing(lines[1], point, radius * Mathf.Lerp(.42f, 1.12f, 1f - (1f - snapT) * (1f - snapT)),
                    .15f, snapCol, Mathf.Lerp(.10f, .022f, snapT));
            }
            else
            {
                Color innerDanger = new(danger.r, danger.g, danger.b, alphaArmed * (friendly ? .38f : .62f));
                DrawRing(lines[1], point, radius * sinkScale * (.68f + .06f * pulse), .12f, innerDanger, .034f);
            }

            // Locked diamond trap frame.
            float armedSize = size * sinkScale;
            for (int i = 0; i < 4; i++)
            {
                lines[2 + i].enabled = true;
                Line(lines[2 + i], Ground(point + Direction(i * Mathf.PI * .5f) * armedSize),
                    Ground(point + Direction((i + 1) * Mathf.PI * .5f) * armedSize), danger, friendly ? .054f : .068f);
            }

            // Sharp crimson danger X-blades (unmistakable lethal hazard cue).
            float bladeOuter = armedSize * .78f;
            float bladeInner = armedSize * .24f;
            for (int i = 0; i < 4; i++)
            {
                lines[6 + i].enabled = true;
                Vector2 dir = Direction(i * (Mathf.PI * .5f) + Mathf.PI * .25f);
                Line(lines[6 + i], Ground(point + dir * bladeOuter), Ground(point + dir * bladeInner),
                    hotCore, friendly ? .040f : .060f);
            }

            // Blazing center lethal core.
            lines[10].enabled = true;
            lines[10].loop = true;
            lines[10].positionCount = AreaSegments;
            DrawRing(lines[10], point, armedSize * (.34f + .06f * pulse), .15f, hotCore, friendly ? .042f : .058f);
            return;
        }
        var violet = new Color(.78f, .51f, 1f, .85f);
        if (radius <= 0f)
        {
            Vector2 delta = evt.Direction;
            Vector2 side = new(-delta.normalized.y, delta.normalized.x);
            violet.a = 1f - progress;
            for (int i = 0; i < lines.Length; i++)
            {
                float t = (i + progress) / lines.Length;
                float wave = Mathf.Sin(t * Mathf.PI) * .12f;
                Line(lines[i], Ground(point + delta * t + side * wave),
                    Ground(point + delta * Mathf.Min(1f, t + .075f) - side * wave), violet, .065f);
            }
            return;
        }
        float interval = evt.DamageTickInterval > 0 ? evt.DamageTickInterval : .5f;
        DrawRing(lines[0], point, radius, .12f, new Color(.72f, .44f, 1f, .60f), .045f);
        for (int i = 1; i < lines.Length; i++)
        {
            float phase = Mathf.Repeat(age / interval + (i % 3) * .33f, 1f);
            float angle = i * .7854f - phase * 1.3f;
            violet.a = Mathf.Sin(phase * Mathf.PI) * .98f;
            Vector2 start = point + Direction(angle) * radius * Mathf.Lerp(.93f, .17f, phase);
            Vector2 end = point + Direction(angle - .21f) * radius * Mathf.Lerp(.78f, .08f, phase);
            Line(lines[i], Ground(start), Ground(end), violet, .065f);
        }

        static Vector2 Direction(float angle) => new(Mathf.Cos(angle), Mathf.Sin(angle));
        static Vector3 Ground(Vector2 position) => (Vector3)position + Vector3.back * .20f;
        static void Line(LineRenderer line, Vector3 a, Vector3 b, Color color, float width)
        {
            line.loop = false;
            line.positionCount = 2;
            line.SetPosition(0, a);
            line.SetPosition(1, b);
            line.startColor = line.endColor = color;
            line.widthMultiplier = width;
        }
        static void DrawArc(LineRenderer line, Vector2 center, float arcRadius, float startAngle, float endAngle,
            float height, Color color, float width, bool clip)
        {
            const int segs = 20;
            line.loop = false;
            line.positionCount = segs + 1;
            line.startColor = line.endColor = color;
            line.widthMultiplier = width;
            for (int s = 0; s <= segs; s++)
            {
                float a = Mathf.Lerp(startAngle, endAngle, (float)s / segs);
                Vector2 ray = new(Mathf.Cos(a), Mathf.Sin(a));
                float d = clip ? ArenaWallClip.RayDistance(center, ray, arcRadius) : arcRadius;
                line.SetPosition(s, (Vector3)(center + ray * d) + Vector3.back * height);
            }
        }
    }

    private static readonly byte[] Bayer4x4 =
    {
         0,  8,  2, 10,
        12,  4, 14,  6,
         3, 11,  1,  9,
        15,  7, 13,  5
    };

    private static void CreatePixelSlash(Playback playback, float reach)
    {
        int res = Mathf.Clamp(((Mathf.RoundToInt(Mathf.Max(.5f, reach) * 24f) + 7) / 8) * 8, 64, 144);
        var tex = new Texture2D(res, res, TextureFormat.RGBA32, false)
        {
            name = "像素斩击",
            filterMode = FilterMode.Point,
            wrapMode = TextureWrapMode.Clamp
        };
        var pixels = new Color32[res * res];
        var sprite = Sprite.Create(tex, new Rect(0f, 0f, res, res), new Vector2(.5f, .5f), res, 0, SpriteMeshType.FullRect);
        var renderer = CreateSprite(playback.Object.transform, "像素刀光", 10);
        renderer.sprite = sprite;
        playback.PixelSlash = renderer;
        playback.SlashTexture = tex;
        playback.SlashSprite = sprite;
        playback.SlashPixels = pixels;
        playback.SlashResolution = res;
        playback.SlashFrame = -1;
    }

    private static void DrawPixelSlash(Playback playback, Vector2 origin, float progress)
    {
        FormVfxEvent evt = playback.Event;
        float reach = Mathf.Max(.4f, evt.Radius);
        Vector2 dir = evt.Direction.sqrMagnitude > .0001f ? evt.Direction.normalized : Vector2.right;
        float centerRad = Mathf.Atan2(dir.y, dir.x);
        float centerDeg = centerRad * Mathf.Rad2Deg;
        Transform tf = playback.PixelSlash.transform;
        tf.SetPositionAndRotation(new Vector3(origin.x, origin.y, -.34f), Quaternion.Euler(0f, 0f, centerDeg));
        tf.localScale = Vector3.one * (reach / .44f);

        int frameStep = Mathf.Min(11, Mathf.FloorToInt(progress * 12f));
        if (frameStep == playback.SlashFrame) return;
        playback.SlashFrame = frameStep;

        float t = (frameStep + .35f) / 12f;
        int res = playback.SlashResolution;
        Color32[] pixels = playback.SlashPixels;
        Array.Clear(pixels, 0, pixels.Length);

        float[] wallLut = ArenaWallClip.ActiveAt(origin)
            ? ArenaWallClip.BuildPolarLut(origin, centerRad, reach)
            : null;

        float half = (res - 1) * .5f;
        float maxR = res * .44f;
        int shape = evt.Facing & 3;
        bool reverse = (evt.Facing & 4) != 0;

        Color32 whiteHot = new(255, 253, 232, 255);
        Color32 cream = new(255, 244, 184, 255);
        Color32 mint = new(146, 255, 222, 255);
        Color32 teal = new(56, 192, 198, 255);
        Color32 echo1Edge = new(118, 238, 246, 235);
        Color32 echo1Body = new(62, 196, 228, 215);
        Color32 echo2Body = new(82, 126, 234, 175);

        if (shape == 2)
        {
            float halfW = Mathf.Max(Mathf.Clamp(evt.Speed > 0f ? evt.Speed : .2f, .08f, 3f) / reach, 3.5f / maxR);
            int yMin = Mathf.Max(0, Mathf.FloorToInt(half - (halfW * 1.45f) * maxR));
            int yMax = Mathf.Min(res - 1, Mathf.CeilToInt(half + (halfW * 1.45f) * maxR));
            int xMin = Mathf.Max(0, Mathf.FloorToInt(half - 2f));
            for (int layer = 2; layer >= 0; layer--)
            {
                float lt = t - layer * .15f;
                if (lt <= 0f || lt >= .98f) continue;
                float head = EaseOutCubic(Mathf.Clamp01(lt * 2.5f));
                float tail = EaseInQuad(Mathf.Clamp01((lt - .14f) * 1.25f));
                if (head <= tail + .02f) continue;
                float fade = Mathf.Clamp01((1f - lt) * 1.7f);
                float tipX = head + layer * .03f;
                float widthScale = 1f + layer * .14f;
                for (int y = yMin; y <= yMax; y++)
                {
                    float nySigned = (y - half) / maxR;
                    float ny = Mathf.Abs(nySigned);
                    int bRow = (y & 3) * 4;
                    for (int x = xMin; x < res; x++)
                    {
                        float nx = (x - half) / maxR;
                        if (nx < tail || nx > tipX) continue;
                        float s = (nx - tail) / (tipX - tail);
                        float tipTaper = s > .72f ? 1f - (s - .72f) / .28f : Mathf.Lerp(.35f, 1f, s / .72f);
                        float localW = halfW * widthScale * Mathf.Max(.06f, tipTaper);
                        if (ny > localW) continue;
                        if (wallLut != null)
                        {
                            float rNorm = Mathf.Sqrt(nx * nx + nySigned * nySigned);
                            if (rNorm > ArenaWallClip.SamplePolarLut(wallLut, Mathf.Atan2(nySigned, nx)))
                                continue;
                        }
                        float v = 1f - ny / localW;
                        float bayer = (Bayer4x4[bRow + (x & 3)] + .5f) / 16f;
                        int idx = y * res + x;
                        if (layer == 0)
                        {
                            float edgeSoft = Mathf.Min(1f, s / .28f) * Mathf.Min(1f, v / .22f) * fade;
                            if (edgeSoft < .98f && edgeSoft <= bayer) continue;
                            Color32 col = v > .74f || s > .86f ? whiteHot : v > .48f ? cream : v > .22f ? mint : teal;
                            pixels[idx] = col;
                        }
                        else if (layer == 1)
                        {
                            if (fade * .72f * Mathf.Sqrt(s * (.35f + .65f * v)) <= bayer) continue;
                            pixels[idx] = v > .65f ? echo1Edge : echo1Body;
                        }
                        else
                        {
                            if (fade * .45f * Mathf.Sqrt(s * (.30f + .70f * v)) <= bayer) continue;
                            pixels[idx] = echo2Body;
                        }
                    }
                }
            }
            PaintThrustSparks(pixels, res, half, maxR, t, halfW, evt.Id, whiteHot, mint, echo1Edge, wallLut);
        }
        else
        {
            bool circle = shape == 1;
            float spanRad = circle ? Mathf.PI * 2f : Mathf.Clamp(evt.Speed > 0f ? evt.Speed : 90f, 16f, 360f) * Mathf.Deg2Rad;
            float halfSpan = spanRad * .5f;
            float invMaxR = 1f / maxR;
            for (int y = 0; y < res; y++)
            {
                float dy = y - half;
                int bRow = (y & 3) * 4;
                for (int x = 0; x < res; x++)
                {
                    float dx = x - half;
                    float distSq = dx * dx + dy * dy;
                    if (distSq < 1f || distSq > (maxR * 1.12f) * (maxR * 1.12f)) continue;
                    float rNorm = Mathf.Sqrt(distSq) * invMaxR;
                    float ang = Mathf.Atan2(dy, dx);
                    if (wallLut != null && rNorm > ArenaWallClip.SamplePolarLut(wallLut, ang)) continue;
                    float u = circle ? Mathf.Repeat(ang / (Mathf.PI * 2f), 1f) : (ang + halfSpan) / spanRad;
                    if (!circle && (u < 0f || u > 1f)) continue;
                    if (reverse) u = 1f - u;
                    float bayer = (Bayer4x4[bRow + (x & 3)] + .5f) / 16f;
                    int idx = y * res + x;

                    for (int layer = 2; layer >= 0; layer--)
                    {
                        float lt = t - layer * .15f;
                        if (lt <= 0f || lt >= .98f) continue;
                        float head = EaseOutCubic(Mathf.Clamp01(lt * 2.5f)) * (circle ? 1.12f : 1f);
                        float tail = EaseInQuad(Mathf.Clamp01((lt - .13f) * 1.24f));
                        float uu = u;
                        if (circle && head > 1f && uu < head - 1f) uu += 1f;
                        if (uu < tail || uu > head) continue;
                        float s = (uu - tail) / Mathf.Max(.02f, head - tail);
                        float outerR = 1.0f + layer * .038f - (1f - Mathf.Min(1f, head)) * .05f;
                        float tipBevel = s > .88f ? 1f - .28f * ((s - .88f) / .12f) * ((s - .88f) / .12f) : 1f;
                        float thickness = Mathf.Lerp(.09f, circle ? .44f : .54f, Mathf.Pow(s, .62f)) * tipBevel;
                        float innerR = Mathf.Max(.14f, outerR - thickness);
                        if (rNorm < innerR || rNorm > outerR) continue;
                        float v = (rNorm - innerR) / (outerR - innerR);
                        float fade = Mathf.Clamp01((1f - lt) * 1.72f);

                        if (layer == 0)
                        {
                            float edgeSoft = Mathf.Min(1f, v / .26f) * Mathf.Min(1f, s / .24f) * fade;
                            if (edgeSoft < .98f && edgeSoft <= bayer) continue;
                            Color32 col = (v > .86f || s > .93f && v > .52f) ? whiteHot
                                : v > .64f ? cream : v > .34f ? mint : teal;
                            pixels[idx] = col;
                        }
                        else if (layer == 1)
                        {
                            float density = fade * .72f * Mathf.Sqrt(s * (.25f + .75f * v));
                            if (density <= bayer) continue;
                            pixels[idx] = v > .78f ? echo1Edge : echo1Body;
                        }
                        else
                        {
                            float density = fade * .44f * Mathf.Sqrt(s * (.20f + .80f * v));
                            if (density <= bayer) continue;
                            pixels[idx] = echo2Body;
                        }
                    }
                }
            }
            PaintArcSparks(pixels, res, half, maxR, t, spanRad, circle, reverse, evt.Id, whiteHot, mint, echo1Edge, wallLut);
        }

        playback.SlashTexture.SetPixels32(pixels);
        playback.SlashTexture.Apply(false, false);

        static float EaseOutCubic(float v) { float inv = 1f - v; return 1f - inv * inv * inv; }
        static float EaseInQuad(float v) => v * v;
    }

    private static void PaintArcSparks(Color32[] pixels, int res, float half, float maxR, float t,
        float spanRad, bool circle, bool reverse, uint seed, Color32 hot, Color32 mint, Color32 cyan, float[] wallLut)
    {
        float halfSpan = spanRad * .5f;
        const int sparkCount = 12;
        for (int i = 0; i < sparkCount; i++)
        {
            uint h = (seed * 2654435761u) ^ ((uint)(i + 1) * 2246822519u);
            float f0 = (h & 255u) / 255f;
            float f1 = ((h >> 8) & 255u) / 255f;
            float f2 = ((h >> 16) & 255u) / 255f;
            float spawnAt = .06f + f0 * .42f;
            float age = t - spawnAt;
            if (age <= 0f || age > .52f) continue;
            float u = Mathf.Lerp(.12f, .96f, f0);
            if (reverse) u = 1f - u;
            float ang = (circle ? u * Mathf.PI * 2f : u * spanRad - halfSpan) + (reverse ? -.14f : .14f) * age;
            float rNorm = .72f + f1 * .32f + age * (.24f + f2 * .18f);
            if (wallLut != null && rNorm > ArenaWallClip.SamplePolarLut(wallLut, ang)) continue;
            float r = rNorm * maxR;
            int px = Mathf.RoundToInt(half + Mathf.Cos(ang) * r);
            int py = Mathf.RoundToInt(half + Mathf.Sin(ang) * r);
            Color32 col = age < .18f ? hot : i % 2 == 0 ? mint : cyan;
            StampPixel(pixels, res, px, py, age < .22f && i % 3 == 0 ? 2 : 1, col);
        }
    }

    private static void PaintThrustSparks(Color32[] pixels, int res, float half, float maxR, float t,
        float halfW, uint seed, Color32 hot, Color32 mint, Color32 cyan, float[] wallLut)
    {
        const int sparkCount = 10;
        for (int i = 0; i < sparkCount; i++)
        {
            uint h = (seed * 2654435761u) ^ ((uint)(i + 1) * 3266489917u);
            float f0 = (h & 255u) / 255f;
            float f1 = ((h >> 8) & 255u) / 255f;
            float spawnAt = .06f + f0 * .36f;
            float age = t - spawnAt;
            if (age <= 0f || age > .50f) continue;
            float nxNorm = .32f + f0 * .68f + age * .26f;
            float sideNorm = (i % 2 == 0 ? 1f : -1f) * (halfW * (.6f + f1 * .8f) + age * .18f);
            if (wallLut != null)
            {
                float rNorm = Mathf.Sqrt(nxNorm * nxNorm + sideNorm * sideNorm);
                if (rNorm > ArenaWallClip.SamplePolarLut(wallLut, Mathf.Atan2(sideNorm, nxNorm))) continue;
            }
            int px = Mathf.RoundToInt(half + nxNorm * maxR);
            int py = Mathf.RoundToInt(half + sideNorm * maxR);
            Color32 col = age < .18f ? hot : i % 2 == 0 ? mint : cyan;
            StampPixel(pixels, res, px, py, age < .22f && i % 3 == 0 ? 2 : 1, col);
        }
    }

    private static void StampPixel(Color32[] pixels, int res, int x0, int y0, int size, Color32 color)
    {
        for (int dy = 0; dy < size; dy++)
        for (int dx = 0; dx < size; dx++)
        {
            int x = x0 + dx, y = y0 + dy;
            if ((uint)x < (uint)res && (uint)y < (uint)res)
                pixels[y * res + x] = color;
        }
    }

    private static Sprite WhiteboxProjectileSprite(FormVisual kind, int frame)
    {
        if (kind == FormVisual.@return)
            return (whiteboxReturnFrames ??= BuildWhiteboxReturnFrames())[frame & 3];
        return (whiteboxBoltFrames ??= BuildWhiteboxBoltFrames())[frame & 3];
    }

    private static Sprite[] BuildWhiteboxBoltFrames()
    {
        const int w = 48, h = 32;
        const float cx = 33.5f, cy = 15.5f;
        Color32 whiteHot = new(255, 254, 240, 255);
        Color32 goldCore = new(255, 238, 168, 255);
        Color32 mintShell = new(146, 255, 224, 255);
        Color32 cyanHalo = new(66, 206, 228, 235);
        Color32 indigoTail = new(86, 128, 236, 195);
        var frames = new Sprite[4];

        for (int f = 0; f < 4; f++)
        {
            var pixels = new Color32[w * h];
            float phase = f * (Mathf.PI * .5f);
            for (int y = 0; y < h; y++)
            {
                int bRow = (y & 3) * 4;
                for (int x = 0; x < w; x++)
                {
                    float dx = x - cx, dy = y - cy;
                    float dist = Mathf.Sqrt(dx * dx + dy * dy);
                    float bayer = (Bayer4x4[bRow + (x & 3)] + .5f) / 16f;
                    int idx = y * w + x;

                    // Swept comet plume trailing behind the glowing star-orb.
                    if (x <= cx + 2f && x >= 2)
                    {
                        float t = Mathf.Clamp01((x - 2f) / (cx - 2f));
                        float wave = Mathf.Sin(x * .38f - phase) * (1.25f * (1f - t * .75f));
                        float halfW = Mathf.Lerp(.9f, 5.8f, Mathf.Pow(t, .72f));
                        float ady = Mathf.Abs(dy - wave);
                        if (ady <= halfW)
                        {
                            float v = 1f - ady / halfW;
                            float density = Mathf.Pow(t, .62f) * (.35f + .65f * v);
                            if (density > bayer * .88f)
                            {
                                pixels[idx] = t > .68f && v > .56f ? goldCore
                                    : t > .45f && v > .34f ? mintShell
                                    : t > .24f && v > .20f ? cyanHalo
                                    : indigoTail;
                            }
                        }
                    }

                    // Radiant crystalline orb centered on the hitbox.
                    if (dist <= 8.2f)
                    {
                        if (dist <= 2.9f) pixels[idx] = whiteHot;
                        else if (dist <= 4.5f) pixels[idx] = goldCore;
                        else if (dist <= 6.2f) pixels[idx] = mintShell;
                        else
                        {
                            float edgeFade = 1f - (dist - 6.2f) / 2.0f;
                            if (edgeFade > bayer * .85f) pixels[idx] = cyanHalo;
                        }
                    }

                    // Animated 4-point starlight flare on the orb.
                    float ax = Mathf.Abs(dx), ay = Mathf.Abs(dy);
                    bool even = (f & 1) == 0;
                    float armLen = even ? 9.5f : 7.5f;
                    if ((ay < .9f && ax <= armLen) || (ax < .9f && ay <= armLen - .5f))
                    {
                        float along = Mathf.Max(ax, ay);
                        if (along <= 5.5f) pixels[idx] = whiteHot;
                        else if (along <= 7.8f) pixels[idx] = goldCore;
                        else pixels[idx] = mintShell;
                    }
                    else if (!even && Mathf.Abs(ax - ay) < .85f && ax <= 6.2f && ax >= 2.2f)
                    {
                        pixels[idx] = ax <= 4.5f ? goldCore : mintShell;
                    }
                }
            }

            // Drifting pixel star-sparks detaching off the comet tail.
            int[] sx = { 25, 20, 14, 9, 17, 11 };
            int[] sy = { 9, 22, 11, 19, 16, 13 };
            for (int i = 0; i < sx.Length; i++)
            {
                int px = sx[i] - ((f * 2 + i) % 6);
                int py = sy[i] + ((i % 2 == 0 ? 1 : -1) * ((f + i) & 1));
                if (px >= 1 && px < w - 1 && py >= 1 && py < h - 1)
                    pixels[py * w + px] = i < 2 ? whiteHot : i < 4 ? mintShell : indigoTail;
            }

            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
            {
                name = "白盒星光彗弹_" + f,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            frames[f] = Sprite.Create(tex, new Rect(0f, 0f, w, h), new Vector2(cx / w, .5f), w, 0, SpriteMeshType.FullRect);
        }
        return frames;
    }

    private static Sprite[] BuildWhiteboxReturnFrames()
    {
        const int size = 48;
        const float half = 23.5f;
        Color32 whiteHot = new(255, 254, 240, 255);
        Color32 goldCore = new(255, 228, 138, 255);
        Color32 mintEdge = new(156, 255, 232, 255);
        Color32 cyanBody = new(64, 206, 232, 245);
        Color32 deepIndigo = new(46, 86, 168, 225);
        Color32 slateShadow = new(24, 38, 72, 235);
        Color32 trailGlow = new(82, 148, 238, 175);
        var frames = new Sprite[4];

        for (int f = 0; f < 4; f++)
        {
            var pixels = new Color32[size * size];
            bool starPulse = (f & 1) == 0;
            for (int y = 0; y < size; y++)
            {
                int bRow = (y & 3) * 4;
                for (int x = 0; x < size; x++)
                {
                    float dx = x - half, dy = y - half;
                    float dist = Mathf.Sqrt(dx * dx + dy * dy);
                    if (dist > 22.5f) continue;
                    float bayer = (Bayer4x4[bRow + (x & 3)] + .5f) / 16f;
                    int idx = y * size + x;
                    float ang = Mathf.Atan2(dy, dx);
                    if (ang < 0f) ang += Mathf.PI * 2f;

                    // 2-fold rotational symmetry (twin opposing swept crescent blades, cutting CCW).
                    float sector = Mathf.Repeat(ang, Mathf.PI); // [0, pi)
                    // Normalized progress from trailing tail (0.0) -> razor leading tip (1.0) in CCW spin.
                    float bladeSpan = Mathf.PI * .76f;
                    if (sector <= bladeSpan)
                    {
                        float u = sector / bladeSpan; // 0 = trailing root, 1 = forward cutting tip
                        // Outer cutting profile arcs smoothly outward toward the tip.
                        float outerR = Mathf.Lerp(11.5f, 21.4f, Mathf.Pow(u, .48f));
                        // Inner hollow carves a sharp crescent moon thickness that tapers to a razor point at u=1.
                        float thickness = Mathf.Sin(u * Mathf.PI) * 6.4f * Mathf.Lerp(.68f, 1.05f, u);
                        float innerR = outerR - thickness;

                        if (dist >= innerR && dist <= outerR && thickness > .55f)
                        {
                            float edgeRatio = (dist - innerR) / Mathf.Max(.001f, thickness);
                            bool leadingEdge = edgeRatio > .74f || u > .84f;
                            bool midBand = edgeRatio > .42f && u > .28f;
                            bool shadowBack = edgeRatio < .22f && u < .78f;

                            if (leadingEdge && u > .52f)
                                pixels[idx] = u > .78f || edgeRatio > .86f ? whiteHot : mintEdge;
                            else if (leadingEdge)
                                pixels[idx] = mintEdge;
                            else if (midBand)
                                pixels[idx] = u > .62f ? mintEdge : cyanBody;
                            else if (shadowBack)
                                pixels[idx] = slateShadow;
                            else
                                pixels[idx] = u > .35f ? cyanBody : deepIndigo;
                        }
                        // Crisp dithered aerodynamic slipstream trailing behind the inner/outer blade arc.
                        else if (dist >= 13.0f && dist <= outerR + 1.1f && u < .72f)
                        {
                            float wake = (1f - u / .72f) * (1f - Mathf.Abs(dist - (outerR - 1.2f)) / 4.2f);
                            if (wake > bayer * .95f + .18f)
                                pixels[idx] = wake > .55f ? cyanBody : trailGlow;
                        }
                    }
                    else
                    {
                        // Faint wind-ring arc bridging the gap behind the tip to convey high-speed spin.
                        float gapT = (sector - bladeSpan) / (Mathf.PI - bladeSpan);
                        float ringDist = Mathf.Abs(dist - 18.2f);
                        if (ringDist < 1.35f)
                        {
                            float density = (1f - gapT * .7f) * (1f - ringDist / 1.35f) * .68f;
                            if (density > bayer)
                                pixels[idx] = gapT < .35f ? mintEdge : trailGlow;
                        }
                    }

                    // Structural dark-slate inner chakram ring with thin gold-cyan inlay.
                    if (dist >= 5.2f && dist <= 8.2f)
                    {
                        if (dist >= 6.2f && dist <= 7.2f)
                            pixels[idx] = ((Mathf.FloorToInt(ang * 4f / Mathf.PI) + f) & 1) == 0 ? goldCore : cyanBody;
                        else
                            pixels[idx] = slateShadow;
                    }

                    // Crisp 4-point astral star hub at center.
                    if (dist <= 4.4f)
                    {
                        float ax = Mathf.Abs(dx), ay = Mathf.Abs(dy);
                        float arm = starPulse ? 4.4f : 3.4f;
                        if (dist <= 1.8f) pixels[idx] = whiteHot;
                        else if ((ax < .95f && ay <= arm) || (ay < .95f && ax <= arm))
                            pixels[idx] = dist <= 3.0f ? goldCore : mintEdge;
                        else if (dist <= 3.0f) pixels[idx] = goldCore;
                        else if (dist <= 4.0f) pixels[idx] = deepIndigo;
                    }
                }
            }

            // Two orbiting pixel sparks flying off the blade tips.
            for (int s = 0; s < 2; s++)
            {
                float sparkAng = s * Mathf.PI + Mathf.PI * (.78f + f * .045f);
                float sparkR = 20.6f + (f & 1) * .9f;
                int px = Mathf.RoundToInt(half + Mathf.Cos(sparkAng) * sparkR);
                int py = Mathf.RoundToInt(half + Mathf.Sin(sparkAng) * sparkR);
                if (px >= 1 && px < size - 1 && py >= 1 && py < size - 1)
                    pixels[py * size + px] = f % 2 == 0 ? whiteHot : goldCore;
            }

            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "白盒回旋月轮_" + f,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            frames[f] = Sprite.Create(tex, new Rect(0f, 0f, size, size), Vector2.one * .5f, size, 0, SpriteMeshType.FullRect);
        }
        return frames;
    }

    private static Sprite WhiteboxEffect(bool projectile)
    {
        if (projectile) return WhiteboxProjectileSprite(FormVisual.none, 0);
        if (whiteboxSlash != null) return whiteboxSlash;
        const int size = 32;
        var pixels = new Color32[size * size];
        Color32 edge = new(83, 177, 180, 210), mint = new(153, 255, 218, 255);
        Color32 cream = new(255, 246, 191, 255);
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float u = x - 15.5f, v = y - 15.5f;
            float outer = Mathf.Sqrt((u + 4f) * (u + 4f) + v * v);
            float inner = Mathf.Sqrt((u + 7f) * (u + 7f) + v * v);
            if (u > -.68f * Mathf.Abs(v) - 6f && outer <= 14f && inner >= 14f)
                pixels[y * size + x] = outer > 13f ? edge : inner > 15f ? cream : mint;
        }
        pixels[24 * size + 24] = cream;
        pixels[7 * size + 26] = mint;
        pixels[18 * size + 28] = mint;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            name = "白盒弧光",
            filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp
        };
        texture.SetPixels32(pixels);
        texture.Apply(false, true);
        whiteboxSlash = Sprite.Create(texture, new Rect(0f, 0f, size, size), Vector2.one * .5f, size,
            0, SpriteMeshType.FullRect);
        return whiteboxSlash;
    }

    private static Vector2 BurnFlameOffset(int index)
    {
        // Place the three flames at equal distances across the visible body.
        const float spread = .30f;
        return new Vector2((index - 1) * spread, index == 1 ? .29f + spread * 1.73205f : .29f);
    }

    private static void DrawBurn(SpriteRenderer[] flames, Vector2 point, Quaternion billboard, float age, float remaining)
    {
        float fade = Mathf.Clamp01(remaining / .15f);
        for (int i = 0; i < flames.Length; i++)
        {
            Vector2 offset = BurnFlameOffset(i);
            float flicker = Mathf.Sin(age * 13f + i * (2f * Mathf.PI / BurnFlameCount));
            var flame = flames[i];
            var position = (Vector3)point + billboard * new Vector3(offset.x, offset.y, -.51f);
            flame.transform.SetPositionAndRotation(position, billboard);
            flame.transform.localScale = Vector3.one * (.34f + .035f * flicker);
            flame.color = new Color(1f, 1f, 1f, fade);
        }
    }

    private static void DrawShield(SpriteRenderer sphere, Vector2 point, Quaternion billboard, float age, float remaining)
    {
        float opening = Mathf.Clamp01(age / .14f);
        float fade = Mathf.Clamp01(remaining / .16f);
        float diameter = ShieldDiameter * Mathf.SmoothStep(.92f, 1f, opening);
        float shimmer = .91f + .09f * Mathf.Cos(age * 3.2f);
        var center = (Vector3)point + billboard * new Vector3(0f, .57f, -.51f);
        sphere.transform.SetPositionAndRotation(center, billboard);
        sphere.transform.localScale = Vector3.one * diameter;
        sphere.color = new Color(1f, 1f, 1f, Mathf.Lerp(.35f, 1f, opening) * fade * shimmer);
    }

    private static void DrawMovement(Playback playback, Vector2 point, float progress)
    {
        var evt = playback.Event;
        var lines = playback.MovementLines;
        Color color = Tint(evt.Kind);
        bool swap = evt.Kind == FormVisual.swap;
        float opacity = 1f - progress;
        color.a = opacity;
        DrawRing(lines[0], point, Mathf.Lerp(.23f, .85f, progress), .06f, color, .025f + .035f * opacity);
        Vector2 far = point + evt.Direction;
        DrawRing(lines[1], far, Mathf.Lerp(.78f, .24f, progress), .06f, color, .032f + .04f * opacity);
        Vector2 reverse = evt.Direction.normalized;
        Vector2 side = new(-reverse.y, reverse.x);
        Segment(lines[2], point + evt.Direction * progress * .4f + side * .055f,
            far - evt.Direction * progress * .42f + side * .055f, .20f, color, .045f * opacity);
        if (swap)
            Segment(lines[3], far - evt.Direction * progress * .4f - side * .055f,
                point + evt.Direction * progress * .42f - side * .055f, .20f, color, .045f * opacity);
        else lines[3].enabled = false;
        for (int i = 4; i < lines.Length; i++)
        {
            bool arriving = i % 2 == 0;
            Vector2 center = arriving ? point + evt.Direction : point;
            float angle = 2.39996f * i + progress * 2.8f;
            Vector2 outwards = new(Mathf.Cos(angle), Mathf.Sin(angle));
            float spread = arriving ? Mathf.Lerp(.78f, .18f, progress) : Mathf.Lerp(.16f, .74f, progress);
            Vector2 spark = center + spread * outwards;
            Segment(lines[i], spark, spark + outwards * (.09f + .14f * opacity),
                .17f + (i % 4) * .14f, color, .038f * opacity);
        }

        static void Segment(LineRenderer line, Vector2 a, Vector2 b, float height, Color color, float width)
        {
            line.loop = false;
            line.positionCount = 2;
            line.SetPosition(0, (Vector3)a + Vector3.back * height);
            line.SetPosition(1, (Vector3)b + Vector3.back * height);
            line.startColor = line.endColor = color;
            line.startWidth = line.endWidth = width;
        }
    }

    private LineRenderer CreateRing(GameObject part, int order)
    {
        lineMaterial ??= new Material(Shader.Find("Sprites/Default"));
        var line = part.AddComponent<LineRenderer>();
        line.sharedMaterial = lineMaterial;
        line.positionCount = AreaSegments;
        line.loop = true;
        line.useWorldSpace = true;
        line.sortingOrder = order;
        return line;
    }

    private static void DrawRing(LineRenderer line, Vector2 point, float radius, float height, Color color, float width)
    {
        line.startColor = line.endColor = color;
        line.widthMultiplier = width;
        bool clip = ArenaWallClip.ActiveAt(point);
        for (int i = 0; i < AreaSegments; i++)
        {
            float angle = i * Mathf.PI * 2f / AreaSegments;
            Vector2 ray = new(Mathf.Cos(angle), Mathf.Sin(angle));
            float dist = clip ? ArenaWallClip.RayDistance(point, ray, radius) : radius;
            line.SetPosition(i, (Vector3)(point + ray * dist) + Vector3.back * height);
        }
    }

    private void CreateWave(Playback playback)
    {
        // Ground order keeps the entire wave above the terrain and below characters.
        playback.Ring = CreateRing(playback.Object, GroundEffectOrder);
        var rim = new GameObject("冲击波亮边");
        rim.transform.SetParent(playback.Object.transform, false);
        playback.WaveRim = CreateRing(rim, GroundEffectOrder);
        var trail = new GameObject("冲击波余纹");
        trail.transform.SetParent(playback.Object.transform, false);
        playback.WaveTrail = CreateRing(trail, GroundEffectOrder);
    }

    private static void DrawWave(Playback playback, Vector2 center, float radius, float fade)
    {
        DrawRing(playback.Ring, center, radius, .085f, new Color(.29f, .20f, .11f, .94f * fade), .16f);
        DrawRing(playback.WaveRim, center, radius, .10f, new Color(1f, .88f, .61f, fade), .086f);

        // The trailing ring stays inside the actual damage front.
        float trailRadius = radius - Mathf.Min(.34f, playback.Event.Radius * .15f);
        playback.WaveTrail.enabled = trailRadius > 0f;
        if (playback.WaveTrail.enabled)
            DrawRing(playback.WaveTrail, center, trailRadius, .085f,
                new Color(1f, .76f, .39f, .50f * fade), .042f);
    }

    private void CreateDamageField(Playback playback)
    {
        var ripple = new GameObject("跳伤波纹");
        ripple.transform.SetParent(playback.Object.transform, false);
        playback.DamageRipple = CreateRing(ripple, GroundEffectOrder);
        playback.DamageSparks = new SpriteRenderer[DamageSparkCount];
        damageSpark ??= Sprite.Create(Texture2D.whiteTexture,
            new Rect(0, 0, Texture2D.whiteTexture.width, Texture2D.whiteTexture.height),
            Vector2.one * .5f, Texture2D.whiteTexture.width);
        for (int i = 0; i < playback.DamageSparks.Length; i++)
        {
            var spark = CreateSprite(playback.Object.transform, "持续伤害火花", GroundEffectOrder);
            spark.sprite = damageSpark;
            playback.DamageSparks[i] = spark;
        }
    }

    internal static float DamagePulseProgress(FormVfxEvent evt, double now)
    {
        double age = now - evt.Started;
        float interval = evt.DamageTickInterval;
        if (interval <= 0f || age + .00001 < interval || age >= evt.Duration)
            return 1f;
        double latestTick = Math.Floor((age + .00001) / interval) * interval;
        return Mathf.Clamp01((float)(age - latestTick) / Mathf.Min(.23f, interval * .85f));
    }

    private static void DrawDamageField(Playback playback, Vector2 point, double now, Quaternion billboard)
    {
        var evt = playback.Event;
        float radius = evt.Radius;
        float age = Mathf.Max(0f, (float)(now - evt.Started));
        float fade = Mathf.Clamp01(LifeLeft(evt, now) / .16f);
        float pulse = DamagePulseProgress(evt, now);
        float flash = (1f - pulse) * (1f - pulse);
        Color tint = Tint(evt.Kind);
        Color edge = Color.Lerp(tint, DamageFlashColor, flash * .62f);
        edge.a = Mathf.Lerp(.82f, 1f, flash) * fade;
        DrawRing(playback.Ring, point, radius, .09f, edge, Mathf.Lerp(.027f, .051f, flash));

        playback.DamageRipple.enabled = pulse < 1f;
        if (playback.DamageRipple.enabled)
        {
            Color ripple = DamageFlashColor;
            ripple.a = flash * .9f * fade;
            DrawRing(playback.DamageRipple, point, radius * Mathf.Lerp(.38f, 1f, pulse), .10f,
                ripple, Mathf.Lerp(.016f, .046f, flash));
        }

        float sparkSize = Mathf.Clamp(radius * .08f, .028f, .14f);
        Quaternion rotation = billboard * Quaternion.Euler(0f, 0f, 45f);
        bool clip = ArenaWallClip.ActiveAt(point);
        for (int i = 0; i < playback.DamageSparks.Length; i++)
        {
            float angle = (evt.Id % 19) * .33f + i * 2.39996f;
            float spread = ((i * 7 % 10) + .5f) / 10f;
            float distance = radius * Mathf.Lerp(.38f, .85f, spread) * Mathf.Lerp(1f, .9f + pulse * .1f, flash);
            Vector2 location = point + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * distance;
            var spark = playback.DamageSparks[i];
            if (clip && !ArenaMap.Clear(point, location))
            {
                spark.enabled = false;
                continue;
            }
            spark.enabled = true;
            float glint = .5f + .5f * Mathf.Sin(age * 7f + i * 2.3f);
            spark.transform.SetPositionAndRotation((Vector3)location + Vector3.back * (.10f + flash * .18f), rotation);
            spark.transform.localScale = Vector3.one * sparkSize * Mathf.Lerp(.55f + glint * .28f, 1.35f, flash);
            Color color = Color.Lerp(tint, DamageFlashColor, .55f + .45f * flash);
            color.a = Mathf.Lerp(.40f + glint * .28f, 1f, flash) * fade;
            spark.color = color;
        }
    }

    private void CreateSlowArea(Playback playback)
    {
        if (slowAreaMaterial == null)
        {
            slowAreaMaterial = new Material(Shader.Find("Sprites/Default"))
            {
                mainTexture = Texture2D.whiteTexture,
                color = new Color(.07f, .51f, .64f, .36f)
            };
        }
        if (fillMesh == null)
        {
            fillMesh = new Mesh { name = "减速区圆形填充" };
            var vertices = new Vector3[AreaSegments + 1];
            var triangles = new int[AreaSegments * 3];
            var colors = new Color[vertices.Length];
            Array.Fill(colors, Color.white);
            for (int i = 0; i < AreaSegments; i++)
            {
                float angle = i * Mathf.PI * 2f / AreaSegments;
                vertices[i + 1] = new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0f);
                triangles[i * 3 + 1] = i + 1;
                triangles[i * 3 + 2] = (i + 1) % AreaSegments + 1;
            }
            fillMesh.vertices = vertices;
            fillMesh.colors = colors;
            fillMesh.triangles = triangles;
        }
        var fill = new GameObject("减速区填充", typeof(MeshFilter), typeof(MeshRenderer));
        fill.transform.SetParent(playback.Object.transform, false);
        fill.GetComponent<MeshFilter>().sharedMesh = fillMesh;
        var renderer = fill.GetComponent<MeshRenderer>();
        renderer.sharedMaterial = slowAreaMaterial;
        renderer.sortingOrder = GroundEffectOrder;
        playback.Fill = fill.transform;

        playback.Arrows = new SpriteRenderer[SlowArrowCount];
        Sprite arrow = Shared(FormVisual.ground);
        for (int i = 0; i < playback.Arrows.Length; i++)
        {
            var sprite = CreateSprite(playback.Object.transform, "下落的减速箭头", GroundEffectOrder);
            sprite.sprite = arrow;
            playback.Arrows[i] = sprite;
        }
    }

    private static void DrawSlowArea(Playback playback, Vector2 point, float radius, float age, Quaternion billboard)
    {
        bool clip = ArenaWallClip.ActiveAt(point);
        if (clip)
        {
            if (playback.ClippedFillMesh == null)
            {
                var mesh = new Mesh { name = "减速区裁剪填充" };
                var verts = new Vector3[AreaSegments + 1];
                var tris = new int[AreaSegments * 3];
                var cols = new Color[verts.Length];
                Array.Fill(cols, Color.white);
                for (int i = 0; i < AreaSegments; i++)
                {
                    tris[i * 3 + 1] = i + 1;
                    tris[i * 3 + 2] = (i + 1) % AreaSegments + 1;
                }
                mesh.vertices = verts;
                mesh.colors = cols;
                mesh.triangles = tris;
                playback.ClippedFillMesh = mesh;
                playback.ClippedFillVerts = verts;
                playback.Fill.GetComponent<MeshFilter>().sharedMesh = mesh;
            }
            playback.ClippedFillVerts[0] = Vector3.zero;
            for (int i = 0; i < AreaSegments; i++)
            {
                float angle = i * Mathf.PI * 2f / AreaSegments;
                Vector2 ray = new(Mathf.Cos(angle), Mathf.Sin(angle));
                float d = ArenaWallClip.RayDistance(point, ray, radius);
                playback.ClippedFillVerts[i + 1] = new Vector3(ray.x * d, ray.y * d, 0f);
            }
            playback.ClippedFillMesh.vertices = playback.ClippedFillVerts;
            playback.ClippedFillMesh.RecalculateBounds();
            playback.Fill.SetPositionAndRotation((Vector3)point + Vector3.back * .04f, Quaternion.identity);
            playback.Fill.localScale = Vector3.one;
        }
        else
        {
            playback.Fill.SetPositionAndRotation((Vector3)point + Vector3.back * .04f, Quaternion.identity);
            playback.Fill.localScale = new Vector3(radius, radius, 1f);
        }
        Vector2 right = (Vector2)(billboard * Vector3.right);
        Vector2 up = (Vector2)(billboard * Vector3.up);
        Vector2 down = new Vector2(right.y, -right.x).normalized;
        if (Vector2.Dot(down, up) > 0f)
            down = -down;
        for (int i = 0; i < playback.Arrows.Length; i++)
        {
            float angle = (i + .37f) * Mathf.PI * 2f / playback.Arrows.Length;
            Vector2 offset = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * (radius * .57f);
            float phase = Mathf.Repeat(age / .9f + i * .369f, 1f);
            Vector2 location = point + offset + down * ((phase - .5f) * radius * .42f);
            SpriteRenderer arrow = playback.Arrows[i];
            if (clip && !ArenaMap.Clear(point, location))
            {
                arrow.enabled = false;
                continue;
            }
            arrow.enabled = true;
            arrow.transform.SetPositionAndRotation((Vector3)location + Vector3.back * .11f, billboard);
            arrow.transform.localScale = Vector3.one * Mathf.Min(radius * .34f, .42f);
            arrow.color = new Color(1f, 1f, 1f, Mathf.Min(1f, 5f * Mathf.Min(phase, 1f - phase)));
        }
    }

    internal void Tick(double now)
    {
        removed.Clear();
        foreach (var pair in active)
        {
            var playback = pair.Value;
            if (LifeLeft(playback.Event, now) <= 0f)
                removed.Add(pair.Key);
            else
                Draw(playback, now);
        }
        foreach (uint id in removed)
            Remove(id, dissipate: true, now: now);
    }

    private void Remove(uint id, bool dissipate = false, double now = 0d)
    {
        if (!active.Remove(id, out Playback playback))
            return;
        if (dissipate && playback.Event.Channel == 2)
            DissipateProjectile(playback, now);
        playback.Skill?.Release();
        playback.ProjectileSkill?.Release();
        playback.GroundMeleeGuide?.Dispose();
        playback.GroundShotGuide?.Dispose();
        if (playback.ClippedFillMesh != null) FormAtlas.DestroyOwned(playback.ClippedFillMesh);
        if (playback.SlashSprite != null) FormAtlas.DestroyOwned(playback.SlashSprite);
        if (playback.SlashTexture != null) FormAtlas.DestroyOwned(playback.SlashTexture);
        FormAtlas.DestroyOwned(playback.Object);
    }

    private void DissipateProjectile(Playback playback, double now)
    {
        var evt = playback.Event;
        double sampleTime = now > 0d ? now : Time.unscaledTimeAsDouble;
        if (evt.Duration > 0f)
            sampleTime = Math.Min(sampleTime, evt.Started + evt.Duration);
        Vector2 pos = DisplayShot(playback, sampleTime, out Vector2 velocity);
        if (velocity.sqrMagnitude < .0001f)
            velocity = evt.Direction * playback.ShotSpeed;

        SpriteRenderer body = playback.ProjectileArtwork != null ? playback.ProjectileArtwork
            : (playback.Icon != null ? playback.Icon : playback.Artwork);
        if (body != null && body.sprite != null)
        {
            Vector3 p = body.transform.position;
            body.transform.position = new Vector3(pos.x, pos.y, p.z);
        }

        Color tint = playback.WhiteboxAttack
            ? (evt.Kind == FormVisual.@return ? new Color(.70f, .96f, 1f) : new Color(.56f, .94f, 1f))
            : playback.ProjectileSkill?.ProjectileTint
                ?? playback.TrailTint
                ?? (evt.Kind != FormVisual.none ? Tint(evt.Kind) : new Color(.52f, .92f, 1f));
        ProjectileDissolveEffect.Spawn(pos, velocity, Mathf.Max(.12f, evt.Radius), tint, body, root);
    }

    internal void Clear(bool finishExplosions = false)
    {
        removed.Clear();
        foreach (var effect in active)
            if (!finishExplosions || effect.Value.Explosion == null)
                removed.Add(effect.Key);
        foreach (uint id in removed)
            Remove(id);
    }

    public void Dispose()
    {
        Clear();
        buffArrowView.Dispose();
        if (lineMaterial != null)
            FormAtlas.DestroyOwned(lineMaterial);
        if (fillMaterial != null)
            FormAtlas.DestroyOwned(fillMaterial);
        if (slowAreaMaterial != null)
            FormAtlas.DestroyOwned(slowAreaMaterial);
        if (fillMesh != null)
            FormAtlas.DestroyOwned(fillMesh);
    }
}

internal static class RangeGuideRenderer
{
    private static readonly Color FriendlyRim = new(.52f, .94f, .96f, 1f);
    private static readonly Color FriendlyFill = new(.32f, .84f, .90f, 1f);
    private static readonly Color EnemyRim = new(1f, .48f, .39f, 1f);
    private static readonly Color EnemyFill = new(1f, .34f, .28f, 1f);

    internal static bool IsEnemy(NetworkFox owner)
    {
        if (owner == null || !owner.InMatchArena) return false;
        var local = Unity.Netcode.NetworkManager.Singleton?.LocalClient?.PlayerObject?.GetComponent<NetworkFox>();
        return local != null && local.InMatchArena && local.ArenaTeam != owner.ArenaTeam;
    }

    internal static Color RimColor(bool enemy) => enemy ? EnemyRim : FriendlyRim;
    internal static Color FillColor(bool enemy) => enemy ? EnemyFill : FriendlyFill;

    internal sealed class MeleeGuide : IDisposable
    {
        private const int ArcSteps = 56;
        private readonly GameObject root;
        private readonly Mesh fillMesh;
        private readonly MeshRenderer fillRenderer;
        private readonly LineRenderer rimLine;
        private readonly Color rimBase, fillBase;
        private readonly Color[] fillColors;
        private readonly Color[] scaledColors;
        private Vector2[] basePerimeter;
        private Vector3[] meshVerts;
        private bool rimStartsAtOrigin;
        private bool wasClipped;

        internal MeleeGuide(Transform parent, Material lineMat, Material fillMat, int order,
            int shape, float reach, float param, bool enemy)
        {
            reach = Mathf.Max(.25f, reach);
            rimBase = RimColor(enemy);
            fillBase = FillColor(enemy);

            root = new GameObject("近战范围边界");
            root.transform.SetParent(parent, false);

            var fillObj = new GameObject("范围底色", typeof(MeshFilter), typeof(MeshRenderer));
            fillObj.transform.SetParent(root.transform, false);
            fillMesh = new Mesh { name = "范围底色网格" };
            fillObj.GetComponent<MeshFilter>().sharedMesh = fillMesh;
            fillRenderer = fillObj.GetComponent<MeshRenderer>();
            fillRenderer.sharedMaterial = fillMat;
            fillRenderer.sortingOrder = order;

            var rimObj = new GameObject("范围描边");
            rimObj.transform.SetParent(root.transform, false);
            rimLine = CreateLine(rimObj, lineMat, order);

            if (shape == 1)
                BuildCircle(reach, out fillColors);
            else if (shape == 2)
                BuildThrust(reach, Mathf.Clamp(param > 0f ? param : .20f, .06f, 3.5f), out fillColors);
            else
                BuildSector(reach, Mathf.Clamp(param > 0f ? param : 90f, 12f, 360f), out fillColors);
            scaledColors = new Color[fillColors.Length];
        }

        private void BuildCircle(float reach, out Color[] colors)
        {
            rimStartsAtOrigin = false;
            basePerimeter = new Vector2[ArcSteps];
            meshVerts = new Vector3[ArcSteps + 1];
            var tris = new int[ArcSteps * 3];
            colors = new Color[meshVerts.Length];
            meshVerts[0] = new Vector3(0f, 0f, -.04f);
            colors[0] = new Color(fillBase.r, fillBase.g, fillBase.b, .02f);
            rimLine.loop = true;
            rimLine.positionCount = ArcSteps;
            for (int i = 0; i < ArcSteps; i++)
            {
                float rad = i * Mathf.PI * 2f / ArcSteps;
                float x = Mathf.Cos(rad) * reach, y = Mathf.Sin(rad) * reach;
                basePerimeter[i] = new Vector2(x, y);
                meshVerts[i + 1] = new Vector3(x, y, -.04f);
                colors[i + 1] = new Color(fillBase.r, fillBase.g, fillBase.b, .13f);
                rimLine.SetPosition(i, new Vector3(x, y, -.06f));
                tris[i * 3] = 0;
                tris[i * 3 + 1] = i + 1;
                tris[i * 3 + 2] = (i + 1) % ArcSteps + 1;
            }
            fillMesh.vertices = meshVerts;
            fillMesh.triangles = tris;
            fillMesh.colors = colors;
        }

        private void BuildSector(float reach, float angleDeg, out Color[] colors)
        {
            if (angleDeg >= 355f)
            {
                BuildCircle(reach, out colors);
                return;
            }
            rimStartsAtOrigin = true;
            float halfRad = angleDeg * .5f * Mathf.Deg2Rad;
            int steps = Mathf.Clamp(Mathf.CeilToInt(angleDeg / 4f), 20, ArcSteps);
            basePerimeter = new Vector2[steps + 1];
            meshVerts = new Vector3[steps + 2];
            var tris = new int[steps * 3];
            colors = new Color[meshVerts.Length];
            meshVerts[0] = new Vector3(0f, 0f, -.04f);
            colors[0] = new Color(fillBase.r, fillBase.g, fillBase.b, .04f);

            rimLine.loop = true;
            rimLine.positionCount = steps + 2;
            rimLine.SetPosition(0, new Vector3(0f, 0f, -.06f));
            for (int i = 0; i <= steps; i++)
            {
                float rad = Mathf.Lerp(-halfRad, halfRad, i / (float)steps);
                float x = Mathf.Cos(rad) * reach, y = Mathf.Sin(rad) * reach;
                basePerimeter[i] = new Vector2(x, y);
                meshVerts[i + 1] = new Vector3(x, y, -.04f);
                colors[i + 1] = new Color(fillBase.r, fillBase.g, fillBase.b, .14f);
                rimLine.SetPosition(i + 1, new Vector3(x, y, -.06f));
                if (i < steps)
                {
                    tris[i * 3] = 0;
                    tris[i * 3 + 1] = i + 1;
                    tris[i * 3 + 2] = i + 2;
                }
            }
            fillMesh.vertices = meshVerts;
            fillMesh.triangles = tris;
            fillMesh.colors = colors;
        }

        private void BuildThrust(float reach, float halfW, out Color[] colors)
        {
            // Exact stadium/capsule matching FormCombatGeometry.TryBulletContact(offset, dir, reach, skill.radius + targetRadius).
            rimStartsAtOrigin = false;
            const int capSteps = 10;
            const int sideSteps = 6;
            int perimeter = (capSteps + 1) * 2 + sideSteps * 2;
            basePerimeter = new Vector2[perimeter];
            meshVerts = new Vector3[perimeter + 1];
            var tris = new int[perimeter * 3];
            var localColors = new Color[meshVerts.Length];
            meshVerts[0] = new Vector3(0f, 0f, -.04f);
            localColors[0] = new Color(fillBase.r, fillBase.g, fillBase.b, .04f);
            rimLine.loop = true;
            rimLine.positionCount = perimeter;
            int p = 0;
            void AddPoint(float x, float y, float alpha)
            {
                basePerimeter[p] = new Vector2(x, y);
                meshVerts[p + 1] = new Vector3(x, y, -.04f);
                localColors[p + 1] = new Color(fillBase.r, fillBase.g, fillBase.b, alpha);
                rimLine.SetPosition(p, new Vector3(x, y, -.06f));
                p++;
            }
            for (int i = 0; i <= capSteps; i++)
            {
                float rad = Mathf.Lerp(-Mathf.PI * .5f, Mathf.PI * .5f, i / (float)capSteps);
                AddPoint(reach + Mathf.Cos(rad) * halfW, Mathf.Sin(rad) * halfW, .14f);
            }
            for (int i = 1; i <= sideSteps; i++)
                AddPoint(Mathf.Lerp(reach, 0f, i / (float)(sideSteps + 1)), halfW, .13f);
            for (int i = 0; i <= capSteps; i++)
            {
                float rad = Mathf.Lerp(Mathf.PI * .5f, Mathf.PI * 1.5f, i / (float)capSteps);
                AddPoint(Mathf.Cos(rad) * halfW, Mathf.Sin(rad) * halfW, .12f);
            }
            for (int i = 1; i <= sideSteps; i++)
                AddPoint(Mathf.Lerp(0f, reach, i / (float)(sideSteps + 1)), -halfW, .13f);
            for (int i = 0; i < perimeter; i++)
            {
                tris[i * 3] = 0;
                tris[i * 3 + 1] = i + 1;
                tris[i * 3 + 2] = (i + 1) % perimeter + 1;
            }
            colors = localColors;
            fillMesh.vertices = meshVerts;
            fillMesh.triangles = tris;
            fillMesh.colors = colors;
        }

        internal void Update(Vector2 origin, Vector2 direction, float progress)
        {
            if (root == null) return;
            Vector2 dir = direction.sqrMagnitude > .0001f ? direction.normalized : Vector2.right;
            float degRad = Mathf.Atan2(dir.y, dir.x);
            float deg = degRad * Mathf.Rad2Deg;
            float fade = Mathf.Pow(Mathf.Clamp01(1f - progress), 1.3f);
            root.transform.SetPositionAndRotation(new Vector3(origin.x, origin.y, 0f), Quaternion.Euler(0f, 0f, deg));
            root.transform.localScale = Vector3.one;

            int rimOffset = rimStartsAtOrigin ? 1 : 0;
            if (ArenaWallClip.ActiveAt(origin))
            {
                float cosA = Mathf.Cos(degRad), sinA = Mathf.Sin(degRad);
                for (int i = 0; i < basePerimeter.Length; i++)
                {
                    Vector2 bp = basePerimeter[i];
                    float dist = bp.magnitude;
                    Vector2 pt = bp;
                    if (dist > .001f)
                    {
                        Vector2 worldDir = new(
                            (bp.x * cosA - bp.y * sinA) / dist,
                            (bp.x * sinA + bp.y * cosA) / dist);
                        float allowed = ArenaWallClip.RayDistance(origin, worldDir, dist);
                        if (allowed < dist)
                            pt = bp * (allowed / dist);
                    }
                    meshVerts[i + 1] = new Vector3(pt.x, pt.y, -.04f);
                    rimLine.SetPosition(i + rimOffset, new Vector3(pt.x, pt.y, -.06f));
                }
                fillMesh.vertices = meshVerts;
                fillMesh.RecalculateBounds();
                wasClipped = true;
            }
            else if (wasClipped)
            {
                for (int i = 0; i < basePerimeter.Length; i++)
                {
                    Vector2 bp = basePerimeter[i];
                    meshVerts[i + 1] = new Vector3(bp.x, bp.y, -.04f);
                    rimLine.SetPosition(i + rimOffset, new Vector3(bp.x, bp.y, -.06f));
                }
                fillMesh.vertices = meshVerts;
                fillMesh.RecalculateBounds();
                wasClipped = false;
            }

            Color rim = rimBase;
            rim.a = fade * .74f;
            rimLine.startColor = rimLine.endColor = rim;
            rimLine.widthMultiplier = Mathf.Lerp(.044f, .024f, progress);

            for (int i = 0; i < fillColors.Length; i++)
            {
                Color c = fillColors[i];
                c.a *= fade;
                scaledColors[i] = c;
            }
            fillMesh.colors = scaledColors;
        }

        public void Dispose()
        {
            if (fillMesh != null) FormAtlas.DestroyOwned(fillMesh);
            if (root != null) FormAtlas.DestroyOwned(root);
        }
    }

    internal sealed class ShotGuide : IDisposable
    {
        private const int CircleSteps = 24;
        private readonly GameObject root;
        private readonly Mesh fillMesh;
        private readonly LineRenderer footprint;

        internal ShotGuide(Transform parent, Material lineMat, Material fillMat, int order, bool enemy)
        {
            Color rimBase = RimColor(enemy);
            Color fillBase = FillColor(enemy);
            root = new GameObject("弹体碰撞体积");
            root.transform.SetParent(parent, false);

            var fillObj = new GameObject("弹体底色", typeof(MeshFilter), typeof(MeshRenderer));
            fillObj.transform.SetParent(root.transform, false);
            fillMesh = new Mesh { name = "弹体判定网格" };
            var verts = new Vector3[CircleSteps + 1];
            var tris = new int[CircleSteps * 3];
            var colors = new Color[verts.Length];
            verts[0] = new Vector3(0f, 0f, -.04f);
            colors[0] = new Color(fillBase.r, fillBase.g, fillBase.b, .06f);
            for (int i = 0; i < CircleSteps; i++)
            {
                float rad = i * Mathf.PI * 2f / CircleSteps;
                verts[i + 1] = new Vector3(Mathf.Cos(rad), Mathf.Sin(rad), -.04f);
                colors[i + 1] = new Color(fillBase.r, fillBase.g, fillBase.b, .20f);
                tris[i * 3] = 0;
                tris[i * 3 + 1] = i + 1;
                tris[i * 3 + 2] = (i + 1) % CircleSteps + 1;
            }
            fillMesh.vertices = verts;
            fillMesh.triangles = tris;
            fillMesh.colors = colors;
            fillObj.GetComponent<MeshFilter>().sharedMesh = fillMesh;
            var renderer = fillObj.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = fillMat;
            renderer.sortingOrder = order;

            var ringObj = new GameObject("弹体描边");
            ringObj.transform.SetParent(root.transform, false);
            footprint = CreateLine(ringObj, lineMat, order, worldSpace: false);
            footprint.loop = true;
            footprint.positionCount = CircleSteps;
            for (int i = 0; i < CircleSteps; i++)
            {
                float rad = i * Mathf.PI * 2f / CircleSteps;
                footprint.SetPosition(i, new Vector3(Mathf.Cos(rad), Mathf.Sin(rad), -.06f));
            }
            Color ringCol = new(rimBase.r, rimBase.g, rimBase.b, .82f);
            footprint.startColor = footprint.endColor = ringCol;
            footprint.widthMultiplier = .034f;
        }

        internal void Update(Vector2 center, float radius)
        {
            if (root == null) return;
            root.transform.SetPositionAndRotation(new Vector3(center.x, center.y, 0f), Quaternion.identity);
            root.transform.localScale = new Vector3(radius, radius, 1f);
            footprint.widthMultiplier = Mathf.Clamp(.034f, radius * .08f, .05f);
        }

        public void Dispose()
        {
            if (fillMesh != null) FormAtlas.DestroyOwned(fillMesh);
            if (root != null) FormAtlas.DestroyOwned(root);
        }
    }

    private static LineRenderer CreateLine(GameObject host, Material mat, int order, bool worldSpace = false)
    {
        var line = host.AddComponent<LineRenderer>();
        line.useWorldSpace = worldSpace;
        line.sharedMaterial = mat;
        line.sortingOrder = order;
        line.alignment = LineAlignment.TransformZ;
        line.numCornerVertices = 2;
        line.numCapVertices = 2;
        line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        line.receiveShadows = false;
        return line;
    }

    internal enum AimPreviewMode
    {
        Off = 0,
        PathAndArea = 1,
        FullWithRange = 2
    }

    internal sealed class LocalAimPreview : IDisposable
    {
        private const int RingSteps = 36;
        private const int RangeArcCount = 6;
        private const int RangeArcPoints = 7;
        private const int SecondaryRangeArcCount = 8;
        private const int BracketCount = 4;
        private const int BracketPoints = 6;
        private const int ChevronCount = 5;
        private const int CrossTickCount = 4;
        private const int BlinkDashCount = 12;
        private const int MeleeArcSteps = 28;

        private readonly GameObject root;
        private readonly Material lineMat, fillMat;
        private readonly LineRenderer[] rangeArcs = new LineRenderer[RangeArcCount];
        private readonly LineRenderer[] secondaryRangeArcs = new LineRenderer[SecondaryRangeArcCount];
        private readonly LineRenderer[] brackets = new LineRenderer[BracketCount];
        private readonly LineRenderer[] chevrons = new LineRenderer[ChevronCount];
        private readonly LineRenderer[] crossTicks = new LineRenderer[CrossTickCount];
        private readonly LineRenderer[] blinkDashes = new LineRenderer[BlinkDashCount];
        private readonly LineRenderer aimLine, railLeft, railRight, beamPulse;
        private readonly LineRenderer aoeRim, innerRipple, readyWave, cooldownArc;
        private readonly LineRenderer centerDiamond, meleeOutline;
        private readonly Mesh aoeFillMesh, meleeFillMesh;
        private readonly GameObject aoeFillObj, meleeFillObj;
        private readonly Vector3[] aoeFillVerts = new Vector3[RingSteps + 1];
        private readonly Color[] fillColors = new Color[RingSteps + 1];
        private readonly Vector3[] meleeFillVerts = new Vector3[RingSteps + 2];
        private readonly Color[] meleeFillColors = new Color[RingSteps + 2];
        private readonly int[] meleeFillTris = new int[RingSteps * 3];

        private bool visible;
        private bool hasPrevState;
        private bool wasReady = true;
        private float lastFrameTime;
        private float appearElapsed;
        private float flowPhase;
        private float orbitAngle;
        private float rangeOrbitAngle;
        private float spinBoost;
        private float readyPopRemaining;
        private Vector2 prevDir = Vector2.right;

        internal LocalAimPreview()
        {
            root = new GameObject("本地技能瞄准提示");
            lineMat = new Material(Shader.Find("Sprites/Default"));
            fillMat = new Material(Shader.Find("Sprites/Default")) { mainTexture = Texture2D.whiteTexture };

            for (int i = 0; i < RangeArcCount; i++)
            {
                rangeArcs[i] = CreateLine(MakeChild(root.transform, $"射程弧{i}"), lineMat, 1, worldSpace: true);
                rangeArcs[i].positionCount = RangeArcPoints;
            }
            for (int i = 0; i < SecondaryRangeArcCount; i++)
            {
                secondaryRangeArcs[i] = CreateLine(MakeChild(root.transform, $"次要射程弧{i}"), lineMat, 1, worldSpace: true);
                secondaryRangeArcs[i].positionCount = RangeArcPoints;
            }

            aimLine = CreateLine(MakeChild(root.transform, "瞄准主线"), lineMat, 1, worldSpace: true);
            aimLine.positionCount = 2;

            railLeft = CreateLine(MakeChild(root.transform, "弹道左边界"), lineMat, 1, worldSpace: true);
            railRight = CreateLine(MakeChild(root.transform, "弹道右边界"), lineMat, 1, worldSpace: true);
            railLeft.positionCount = railRight.positionCount = 2;

            beamPulse = CreateLine(MakeChild(root.transform, "流动能量束"), lineMat, 2, worldSpace: true);
            beamPulse.positionCount = 2;

            for (int i = 0; i < ChevronCount; i++)
            {
                chevrons[i] = CreateLine(MakeChild(root.transform, $"前进箭头{i}"), lineMat, 2, worldSpace: true);
                chevrons[i].positionCount = 3;
            }

            aoeRim = CreateLine(MakeChild(root.transform, "落点范围环"), lineMat, 1, worldSpace: true);
            aoeRim.loop = true;
            aoeRim.positionCount = RingSteps;

            innerRipple = CreateLine(MakeChild(root.transform, "落点扫描波"), lineMat, 1, worldSpace: true);
            innerRipple.loop = true;
            innerRipple.positionCount = RingSteps;

            readyWave = CreateLine(MakeChild(root.transform, "就绪脉冲环"), lineMat, 2, worldSpace: true);
            readyWave.loop = true;
            readyWave.positionCount = RingSteps;

            cooldownArc = CreateLine(MakeChild(root.transform, "冷却进度弧"), lineMat, 2, worldSpace: true);

            for (int i = 0; i < BracketCount; i++)
            {
                brackets[i] = CreateLine(MakeChild(root.transform, $"旋转魔纹弧{i}"), lineMat, 2, worldSpace: true);
                brackets[i].positionCount = BracketPoints;
            }

            for (int i = 0; i < CrossTickCount; i++)
            {
                crossTicks[i] = CreateLine(MakeChild(root.transform, $"准星刻度{i}"), lineMat, 2, worldSpace: true);
                crossTicks[i].positionCount = 2;
            }

            for (int i = 0; i < BlinkDashCount; i++)
            {
                blinkDashes[i] = CreateLine(MakeChild(root.transform, $"瞬移虚线{i}"), lineMat, 1, worldSpace: true);
                blinkDashes[i].positionCount = 2;
                blinkDashes[i].enabled = false;
            }

            centerDiamond = CreateLine(MakeChild(root.transform, "瞬移落点菱形"), lineMat, 2, worldSpace: true);
            centerDiamond.loop = true;
            centerDiamond.positionCount = 4;
            centerDiamond.enabled = false;

            meleeOutline = CreateLine(MakeChild(root.transform, "瞬移落点攻击轮廓"), lineMat, 1, worldSpace: true);
            meleeOutline.enabled = false;

            meleeFillObj = new GameObject("瞬移落点攻击底色", typeof(MeshFilter), typeof(MeshRenderer));
            meleeFillObj.transform.SetParent(root.transform, false);
            meleeFillMesh = new Mesh { name = "瞬移攻击范围网格" };
            meleeFillMesh.MarkDynamic();
            meleeFillObj.GetComponent<MeshFilter>().sharedMesh = meleeFillMesh;
            var meleeRenderer = meleeFillObj.GetComponent<MeshRenderer>();
            meleeRenderer.sharedMaterial = fillMat;
            meleeRenderer.sortingOrder = 1;
            meleeFillObj.SetActive(false);

            aoeFillObj = new GameObject("落点底色", typeof(MeshFilter), typeof(MeshRenderer));
            aoeFillObj.transform.SetParent(root.transform, false);
            aoeFillMesh = new Mesh { name = "瞄准落点网格" };
            var verts = new Vector3[RingSteps + 1];
            var tris = new int[RingSteps * 3];
            verts[0] = new Vector3(0f, 0f, -.03f);
            for (int i = 0; i < RingSteps; i++)
            {
                float rad = i * Mathf.PI * 2f / RingSteps;
                verts[i + 1] = new Vector3(Mathf.Cos(rad), Mathf.Sin(rad), -.03f);
                tris[i * 3] = 0;
                tris[i * 3 + 1] = i + 1;
                tris[i * 3 + 2] = (i + 1) % RingSteps + 1;
            }
            aoeFillMesh.vertices = verts;
            aoeFillMesh.triangles = tris;
            aoeFillMesh.colors = fillColors;
            aoeFillObj.GetComponent<MeshFilter>().sharedMesh = aoeFillMesh;
            var renderer = aoeFillObj.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = fillMat;
            renderer.sortingOrder = 1;

            Hide();
        }

        internal void Hide()
        {
            hasPrevState = false;
            if (!visible && root != null && !root.activeSelf) return;
            visible = false;
            if (root != null) root.SetActive(false);
        }

        internal void ShowGroundArea(Vector2 caster, Vector2 target, float castRange, float areaRadius,
            bool atAim, float cooldownProgress, bool outOfRange, bool showRangeRing,
            float secondaryRange = 0f, bool secondaryIsArea = false)
        {
            Vector2 delta = target - caster;
            float dist = delta.magnitude;
            Vector2 dir = dist > .001f ? delta / dist : prevDir;
            StepAnimation(dir, cooldownProgress, out float unfold, out float readyPop, out float t);

            bool ready = cooldownProgress >= .999f;
            float dim = Mathf.Lerp(.44f, 1f, ready ? 1f : .25f + .55f * cooldownProgress) * unfold;
            float breathe = .90f + .10f * Mathf.Sin(t * 4.4f);
            Color cyan = new(.48f, .95f, .98f, 1f);
            Color warm = new(1f, .86f, .52f, 1f);
            Color muted = new(.46f, .70f, .82f, 1f);
            Color primary = ready ? Color.Lerp(cyan, warm, .24f) : Color.Lerp(muted, cyan, cooldownProgress * .5f);
            Color highlight = ready ? Color.Lerp(Color.white, warm, .55f) : cyan;

            railLeft.enabled = railRight.enabled = false;
            HideBlinkExtras();

            if (atAim && castRange > .05f)
            {
                if (showRangeRing)
                {
                    Color rangeCol = outOfRange
                        ? Color.Lerp(cyan, warm, .55f + .35f * Mathf.Sin(t * 9f))
                        : Color.Lerp(cyan, warm, .22f);
                    float rangeAlpha = (outOfRange ? .38f : .24f) * dim;
                    DrawDashedRing(rangeArcs, caster, castRange, -.04f, rangeOrbitAngle, .56f,
                        new Color(rangeCol.r, rangeCol.g, rangeCol.b, rangeAlpha), outOfRange ? .032f : .024f);
                }
                else
                    SetLinesEnabled(rangeArcs, false);

                float spanStart = .34f;
                float spanEnd = dist - areaRadius;
                if (spanEnd - spanStart > .30f)
                {
                    Vector2 p0 = caster + dir * spanStart;
                    Vector2 p1 = caster + dir * spanEnd;
                    DrawBeamSpine(p0, p1, cyan, primary, .12f * dim, .38f * dim, .022f);
                    DrawFlowPulse(p0, p1, highlight, .58f * dim, .036f, flowPhase);
                    DrawChevrons(p0, p1, dir, primary, .50f * dim, .11f, .022f, flowPhase);
                }
                else
                    DisableBeamFlow();
            }
            else
            {
                SetLinesEnabled(rangeArcs, false);
                DisableBeamFlow();
            }

            DrawSecondaryRange(caster, showRangeRing ? secondaryRange : 0f, secondaryIsArea, cyan, warm, dim);

            Vector2 center = atAim ? target : caster;
            float r = Mathf.Max(.25f, areaRadius);
            float popScale = 1f + readyPop * .045f;
            DrawCircle(aoeRim, center, r, -.05f, new Color(primary.r, primary.g, primary.b, .68f * breathe * dim),
                .034f + readyPop * .018f);
            UpdateFill(center, r, primary, (.10f + readyPop * .06f) * breathe * dim);
            DrawInnerRipple(center, r, highlight, (.42f * dim) * (ready ? 1f : .5f), t);
            DrawBrackets(center, r * (1.045f + .022f * Mathf.Sin(t * 4.4f)) * popScale, -.055f,
                orbitAngle, .34f, new Color(highlight.r, highlight.g, highlight.b, (.72f + readyPop * .24f) * dim), .030f);
            DrawCrossTicks(center, Mathf.Clamp(r * .18f, .11f, .26f), orbitAngle * -1.35f,
                new Color(highlight.r, highlight.g, highlight.b, .66f * dim), atAim);
            DrawCooldownArc(center, r * .92f, cooldownProgress, cyan, warm, unfold);
            DrawReadyWave(center, r, readyPop, highlight, unfold);
        }

        internal void ShowProjectile(Vector2 caster, Vector2 direction, float maxDistance, float bulletRadius,
            Vector2? aimedImpactPoint, float impactRadius, float cooldownProgress,
            bool showRangeRing, float attackRangeRadius, bool outOfRange,
            float secondaryRange = 0f, bool secondaryIsArea = false, bool isEndpoint = true)
        {
            Vector2 dir = direction.sqrMagnitude > .0001f ? direction.normalized : Vector2.right;
            StepAnimation(dir, cooldownProgress, out float unfold, out float readyPop, out float t);

            bool ready = cooldownProgress >= .999f;
            float dim = Mathf.Lerp(.42f, 1f, ready ? 1f : .25f + .55f * cooldownProgress) * unfold;
            float breathe = .92f + .08f * Mathf.Sin(t * 4.8f);
            Color cyan = new(.48f, .95f, .98f, 1f);
            Color warm = new(1f, .86f, .52f, 1f);
            Color muted = new(.46f, .70f, .82f, 1f);
            Color primary = ready ? cyan : Color.Lerp(muted, cyan, cooldownProgress * .5f);
            Color highlight = ready ? new Color(.84f, .99f, 1f, 1f) : cyan;
            HideBlinkExtras();

            float length = Mathf.Max(0f, maxDistance);
            if (showRangeRing && attackRangeRadius > .25f)
            {
                Color rangeCol = outOfRange
                    ? Color.Lerp(cyan, warm, .55f + .35f * Mathf.Sin(t * 9f))
                    : primary;
                float rangeAlpha = (outOfRange ? .36f : .22f) * dim;
                DrawDashedRing(rangeArcs, caster, attackRangeRadius, -.04f, rangeOrbitAngle, .56f,
                    new Color(rangeCol.r, rangeCol.g, rangeCol.b, rangeAlpha), outOfRange ? .030f : .022f);
            }
            else
                SetLinesEnabled(rangeArcs, false);

            DrawSecondaryRange(caster, showRangeRing ? secondaryRange : 0f, secondaryIsArea, cyan, warm, dim);

            float actualRadius = Mathf.Max(.02f, bulletRadius);
            bool forwardArrow = !aimedImpactPoint.HasValue && !isEndpoint;
            const float startOffset = .32f;
            Vector2 start = caster + dir * startOffset;
            Vector2 end = caster + dir * length;
            float wingHalf = Mathf.Max(actualRadius * 1.24f, actualRadius + .08f);
            float headLength = Mathf.Clamp(wingHalf * 1.15f, .24f, 1.35f);
            float tipClearance = aimedImpactPoint.HasValue ? Mathf.Max(.04f, impactRadius)
                : forwardArrow ? headLength : actualRadius;
            float beamEndDist = length - tipClearance * (forwardArrow ? .72f : .92f);
            Vector2 beamEnd = caster + dir * beamEndDist;

            if (beamEndDist > startOffset + .12f)
            {
                DrawBeamSpine(start, beamEnd, primary, primary, .30f * dim, .14f * dim,
                    Mathf.Clamp(actualRadius * .18f, .020f, .048f));
            }
            else
                aimLine.enabled = false;

            // Parallel width rails at the exact actual bullet radius (tangent to the endpoint circle or flush with arrow shoulders).
            float railEndDist = aimedImpactPoint.HasValue ? Mathf.Max(startOffset, beamEndDist)
                : forwardArrow ? Mathf.Max(startOffset, length - headLength) : length;
            if (railEndDist > startOffset + .08f)
            {
                Vector2 side = new(-dir.y, dir.x);
                Vector2 railEnd = caster + dir * railEndDist;
                float railAlpha = .46f * breathe * dim;
                railLeft.enabled = railRight.enabled = true;
                railLeft.SetPosition(0, new Vector3(start.x + side.x * actualRadius, start.y + side.y * actualRadius, -.045f));
                railLeft.SetPosition(1, new Vector3(railEnd.x + side.x * actualRadius, railEnd.y + side.y * actualRadius, -.045f));
                railRight.SetPosition(0, new Vector3(start.x - side.x * actualRadius, start.y - side.y * actualRadius, -.045f));
                railRight.SetPosition(1, new Vector3(railEnd.x - side.x * actualRadius, railEnd.y - side.y * actualRadius, -.045f));
                railLeft.startColor = railRight.startColor = new Color(primary.r, primary.g, primary.b, railAlpha);
                railLeft.endColor = railRight.endColor = new Color(primary.r, primary.g, primary.b, railAlpha * .62f);
                railLeft.widthMultiplier = railRight.widthMultiplier = .024f;
            }
            else
                railLeft.enabled = railRight.enabled = false;

            if (beamEndDist > startOffset + .42f)
            {
                DrawFlowPulse(start, beamEnd, highlight, (.62f + readyPop * .25f) * dim,
                    Mathf.Clamp(actualRadius * .24f, .030f, .064f), flowPhase);
                DrawChevrons(start, beamEnd, dir, highlight, .52f * dim,
                    Mathf.Clamp(actualRadius * .72f, .05f, actualRadius * .85f), .022f, flowPhase);
            }
            else
            {
                beamPulse.enabled = false;
                SetLinesEnabled(chevrons, false);
            }

            if (aimedImpactPoint.HasValue)
            {
                Vector2 spot = aimedImpactPoint.Value;
                float r = Mathf.Max(.04f, impactRadius);
                Color rimCol = ready ? Color.Lerp(cyan, warm, .18f) : primary;
                DrawCircle(aoeRim, spot, r, -.05f, new Color(rimCol.r, rimCol.g, rimCol.b, .64f * breathe * dim),
                    .032f + readyPop * .016f);
                UpdateFill(spot, r, rimCol, (.095f + readyPop * .05f) * breathe * dim);
                DrawInnerRipple(spot, r, highlight, (.38f * dim) * (ready ? 1f : .5f), t);
                DrawBrackets(spot, r * (1.055f + .022f * Mathf.Sin(t * 4.8f)), -.055f,
                    orbitAngle, .34f, new Color(highlight.r, highlight.g, highlight.b, (.72f + readyPop * .22f) * dim), .028f);
                DrawCrossTicks(spot, Mathf.Clamp(r * .20f, .10f, .24f), orbitAngle * -1.4f,
                    new Color(highlight.r, highlight.g, highlight.b, .64f * dim), true);
                DrawCooldownArc(spot, r * .90f, cooldownProgress, cyan, warm, unfold);
                DrawReadyWave(spot, r, readyPop, highlight, unfold);
            }
            else if (forwardArrow)
            {
                DrawForwardArrowhead(end, dir, actualRadius, wingHalf, headLength, primary, highlight,
                    cyan, warm, breathe, dim, unfold, cooldownProgress, readyPop, t);
            }
            else
            {
                float tipRadius = actualRadius;
                DrawCircle(aoeRim, end, tipRadius, -.05f, new Color(primary.r, primary.g, primary.b, .52f * breathe * dim),
                    .024f + readyPop * .012f);
                aoeFillObj.SetActive(false);
                innerRipple.enabled = false;
                DrawBrackets(end, tipRadius * (1.14f + .035f * Mathf.Sin(t * 5.2f)), -.055f,
                    orbitAngle, .38f, new Color(highlight.r, highlight.g, highlight.b, (.62f + readyPop * .28f) * dim), .026f);
                DrawCrossTicks(end, Mathf.Clamp(tipRadius * .55f, .06f, .22f), orbitAngle * -1.4f,
                    new Color(highlight.r, highlight.g, highlight.b, .58f * dim), true);
                DrawCooldownArc(end, tipRadius * .86f, cooldownProgress, cyan, warm, unfold);
                DrawReadyWave(end, tipRadius * 1.15f, readyPop, highlight, unfold);
            }
        }

        internal void ShowRangeOnly(Vector2 caster, float radius, float cooldownProgress)
        {
            StepAnimation(prevDir, cooldownProgress, out float unfold, out float readyPop, out float t);
            bool ready = cooldownProgress >= .999f;
            float dim = Mathf.Lerp(.44f, 1f, ready ? 1f : .25f + .55f * cooldownProgress) * unfold;
            float breathe = .90f + .10f * Mathf.Sin(t * 4.4f);
            Color cyan = new(.48f, .95f, .98f, 1f);
            Color warm = new(1f, .86f, .52f, 1f);
            Color ringCol = ready ? Color.Lerp(cyan, warm, .26f) : new Color(.46f, .70f, .82f, 1f);

            DisableBeamFlow();
            HideBlinkExtras();
            railLeft.enabled = railRight.enabled = false;
            aoeRim.enabled = innerRipple.enabled = false;
            aoeFillObj.SetActive(false);
            SetLinesEnabled(brackets, false);
            SetLinesEnabled(crossTicks, false);
            SetLinesEnabled(secondaryRangeArcs, false);

            float r = Mathf.Max(.25f, radius);
            DrawDashedRing(rangeArcs, caster, r, -.045f, rangeOrbitAngle, .58f,
                new Color(ringCol.r, ringCol.g, ringCol.b, .42f * breathe * dim), .028f + readyPop * .014f);
            DrawCooldownArc(caster, r * .92f, cooldownProgress, cyan, warm, unfold);
            DrawReadyWave(caster, r, readyPop, ringCol, unfold);
        }

        internal void ShowSelfBlink(Vector2 caster, Vector2 blinkDir, Vector2 attackDir, float rawDistance,
            float actualDistance, bool blocked, float cooldownProgress, bool showRangeRing,
            int postAttackShape, float postAttackReach, float postAttackAngleDeg, float postAttackHalfWidth,
            float secondaryRange = 0f, bool secondaryIsArea = false)
        {
            Vector2 dir = blinkDir.sqrMagnitude > .0001f ? blinkDir.normalized : Vector2.right;
            Vector2 atkDir = attackDir.sqrMagnitude > .0001f ? attackDir.normalized : dir;
            StepAnimation(dir, cooldownProgress, out float unfold, out float readyPop, out float t);

            bool ready = cooldownProgress >= .999f;
            float dim = Mathf.Lerp(.44f, 1f, ready ? 1f : .25f + .55f * cooldownProgress) * unfold;
            float breathe = .91f + .09f * Mathf.Sin(t * 4.8f);
            Color cyan = new(.48f, .95f, .98f, 1f);
            Color warm = new(.93f, .76f, .47f, 1f);
            Color danger = new(.95f, .35f, .38f, 1f);
            Color muted = new(.46f, .70f, .82f, 1f);
            Color primary = blocked ? danger : (ready ? cyan : Color.Lerp(muted, cyan, cooldownProgress * .55f));
            Color highlight = blocked ? new Color(1f, .72f, .72f, 1f) : (ready ? new Color(.85f, .99f, 1f, 1f) : cyan);

            railLeft.enabled = railRight.enabled = false;
            aimLine.enabled = false;

            if (showRangeRing && rawDistance > .25f)
            {
                bool clipped = actualDistance < rawDistance - .08f;
                Color rangeCol = clipped ? Color.Lerp(cyan, warm, .45f) : primary;
                DrawDashedRing(rangeArcs, caster, rawDistance, -.04f, rangeOrbitAngle, .52f,
                    new Color(rangeCol.r, rangeCol.g, rangeCol.b, (clipped ? .30f : .20f) * dim), .022f);
            }
            else
                SetLinesEnabled(rangeArcs, false);

            DrawSecondaryRange(caster, showRangeRing ? secondaryRange : 0f, secondaryIsArea, cyan, warm, dim);

            const float anchorRadius = .28f;
            float dist = blocked ? 0f : Mathf.Max(0f, actualDistance);
            Vector2 landing = caster + dir * dist;

            // 1) Dashed cyan blink trajectory + flowing chevrons + starlight pulse.
            const float startOffset = .32f;
            float spanEnd = dist - anchorRadius * 1.25f;
            if (!blocked && spanEnd > startOffset + .22f)
            {
                Vector2 p0 = caster + dir * startOffset;
                Vector2 p1 = caster + dir * spanEnd;
                DrawBlinkDashes(p0, p1, primary, .48f * breathe * dim, .024f, flowPhase);
                DrawFlowPulse(p0, p1, highlight, (.60f + readyPop * .24f) * dim, .034f, flowPhase);
                DrawChevrons(p0, p1, dir, highlight, .56f * dim, .105f, .022f, flowPhase);
            }
            else
            {
                SetLinesEnabled(blinkDashes, false);
                DisableBeamFlow();
            }

            // 2) Astral cyan footprint landing anchor (exact player collision radius) + rotating brackets + center diamond.
            DrawCircle(aoeRim, landing, anchorRadius, -.05f,
                new Color(primary.r, primary.g, primary.b, .78f * breathe * dim), .030f + readyPop * .014f);
            UpdateFill(landing, anchorRadius, primary, (blocked ? .18f : .13f + readyPop * .05f) * breathe * dim);

            bool wallClipped = !blocked && actualDistance < rawDistance - .08f;
            DrawInnerRipple(landing, anchorRadius * (wallClipped ? 1.25f : 1.05f), highlight,
                (wallClipped ? .48f : .30f) * dim * (ready ? 1f : .5f), t);

            DrawBrackets(landing, anchorRadius * (1.34f + .05f * Mathf.Sin(t * 5.2f)), -.055f,
                orbitAngle, .36f, new Color(highlight.r, highlight.g, highlight.b, (.74f + readyPop * .22f) * dim), .026f);

            if (blocked)
            {
                centerDiamond.enabled = false;
                DrawCrossTicks(landing, anchorRadius * .62f, 45f,
                    new Color(highlight.r, highlight.g, highlight.b, .84f * dim), true);
            }
            else
            {
                SetLinesEnabled(crossTicks, false);
                DrawCenterDiamond(landing, .105f * (1f + .08f * Mathf.Sin(t * 6f)), -.056f,
                    new Color(highlight.r, highlight.g, highlight.b, .82f * dim), .022f);
            }

            DrawCooldownArc(landing, anchorRadius * 1.12f, cooldownProgress, cyan, warm, unfold);
            DrawReadyWave(landing, anchorRadius * 1.25f, readyPop, highlight, unfold);

            // 3) Warm-gold post-blink melee / area outline anchored at the blink landing spot.
            if (postAttackShape >= 0 && postAttackReach > .15f)
            {
                DrawLandingAttackOutline(landing, atkDir, postAttackShape, postAttackReach,
                    postAttackAngleDeg, postAttackHalfWidth, warm, breathe * dim, readyPop);
            }
            else
            {
                meleeOutline.enabled = false;
                meleeFillObj.SetActive(false);
            }
        }

        private void HideBlinkExtras()
        {
            SetLinesEnabled(blinkDashes, false);
            centerDiamond.enabled = false;
            meleeOutline.enabled = false;
            meleeFillObj.SetActive(false);
        }

        private void DrawBlinkDashes(Vector2 p0, Vector2 p1, Color color, float alpha, float width, float phase)
        {
            float span = Vector2.Distance(p0, p1);
            int count = Mathf.Clamp(Mathf.FloorToInt(span / .52f), 2, BlinkDashCount);
            float step = 1f / count;
            float dashFrac = .56f;
            for (int i = 0; i < BlinkDashCount; i++)
            {
                LineRenderer seg = blinkDashes[i];
                if (i >= count)
                {
                    seg.enabled = false;
                    continue;
                }
                float t0 = i * step + step * .10f;
                float t1 = Mathf.Min(1f, t0 + step * dashFrac);
                Vector2 a = Vector2.Lerp(p0, p1, t0);
                Vector2 b = Vector2.Lerp(p0, p1, t1);
                float wave = .72f + .28f * Mathf.Sin((t0 - phase) * Mathf.PI * 2f);
                float endFade = Mathf.SmoothStep(.45f, 1f, t1);
                seg.enabled = true;
                seg.SetPosition(0, new Vector3(a.x, a.y, -.044f));
                seg.SetPosition(1, new Vector3(b.x, b.y, -.044f));
                Color c = new(color.r, color.g, color.b, alpha * wave * endFade);
                seg.startColor = seg.endColor = c;
                seg.widthMultiplier = width;
            }
        }

        private void DrawCenterDiamond(Vector2 center, float size, float z, Color color, float width)
        {
            centerDiamond.enabled = true;
            centerDiamond.SetPosition(0, new Vector3(center.x, center.y + size, z));
            centerDiamond.SetPosition(1, new Vector3(center.x + size, center.y, z));
            centerDiamond.SetPosition(2, new Vector3(center.x, center.y - size, z));
            centerDiamond.SetPosition(3, new Vector3(center.x - size, center.y, z));
            centerDiamond.startColor = centerDiamond.endColor = color;
            centerDiamond.widthMultiplier = width;
        }

        private void DrawLandingAttackOutline(Vector2 center, Vector2 dir, int shape, float reach,
            float angleDeg, float halfWidth, Color gold, float alphaScale, float readyPop)
        {
            bool clip = ArenaWallClip.ActiveAt(center);
            Color rimCol = new(gold.r, gold.g, gold.b, .58f * alphaScale);
            float rimWidth = .026f + readyPop * .010f;
            float fillAlpha = (.075f + readyPop * .035f) * alphaScale;

            meleeOutline.enabled = true;
            meleeOutline.loop = true;
            meleeOutline.startColor = meleeOutline.endColor = rimCol;
            meleeOutline.widthMultiplier = rimWidth;

            if (shape == 1) // Circle
            {
                meleeOutline.positionCount = RingSteps;
                meleeFillVerts[0] = new Vector3(0f, 0f, -.032f);
                meleeFillColors[0] = new Color(gold.r, gold.g, gold.b, fillAlpha * .22f);
                for (int i = 0; i < RingSteps; i++)
                {
                    float rad = i * Mathf.PI * 2f / RingSteps;
                    Vector2 ray = new(Mathf.Cos(rad), Mathf.Sin(rad));
                    float d = clip ? ArenaWallClip.RayDistance(center, ray, reach) : reach;
                    meleeOutline.SetPosition(i, new Vector3(center.x + ray.x * d, center.y + ray.y * d, -.046f));
                    meleeFillVerts[i + 1] = new Vector3(ray.x * d, ray.y * d, -.032f);
                    meleeFillColors[i + 1] = new Color(gold.r, gold.g, gold.b, fillAlpha);
                    meleeFillTris[i * 3] = 0;
                    meleeFillTris[i * 3 + 1] = i + 1;
                    meleeFillTris[i * 3 + 2] = (i + 1) % RingSteps + 1;
                }
                CommitMeleeFill(center, RingSteps + 1, RingSteps * 3);
                return;
            }

            if (shape == 2) // Thrust rectangle
            {
                Vector2 side = new(-dir.y, dir.x);
                float hw = Mathf.Clamp(halfWidth, .08f, 3f);
                float dist = clip ? ArenaWallClip.RayDistance(center, dir, reach) : reach;
                Vector2 p0 = side * hw;
                Vector2 p1 = dir * dist + side * hw;
                Vector2 p2 = dir * dist - side * hw;
                Vector2 p3 = -side * hw;
                meleeOutline.positionCount = 4;
                meleeOutline.SetPosition(0, new Vector3(center.x + p0.x, center.y + p0.y, -.046f));
                meleeOutline.SetPosition(1, new Vector3(center.x + p1.x, center.y + p1.y, -.046f));
                meleeOutline.SetPosition(2, new Vector3(center.x + p2.x, center.y + p2.y, -.046f));
                meleeOutline.SetPosition(3, new Vector3(center.x + p3.x, center.y + p3.y, -.046f));

                meleeFillVerts[0] = new Vector3(p0.x, p0.y, -.032f);
                meleeFillVerts[1] = new Vector3(p1.x, p1.y, -.032f);
                meleeFillVerts[2] = new Vector3(p2.x, p2.y, -.032f);
                meleeFillVerts[3] = new Vector3(p3.x, p3.y, -.032f);
                Color nearCol = new(gold.r, gold.g, gold.b, fillAlpha * .35f);
                Color farCol = new(gold.r, gold.g, gold.b, fillAlpha);
                meleeFillColors[0] = meleeFillColors[3] = nearCol;
                meleeFillColors[1] = meleeFillColors[2] = farCol;
                meleeFillTris[0] = 0; meleeFillTris[1] = 1; meleeFillTris[2] = 2;
                meleeFillTris[3] = 0; meleeFillTris[4] = 2; meleeFillTris[5] = 3;
                CommitMeleeFill(center, 4, 6);
                return;
            }

            // Default shape == 0: Sector fan
            float spanRad = Mathf.Clamp(angleDeg > 0f ? angleDeg : 90f, 12f, 360f) * Mathf.Deg2Rad;
            float baseRad = Mathf.Atan2(dir.y, dir.x) - spanRad * .5f;
            int steps = MeleeArcSteps;
            meleeOutline.positionCount = steps + 2;
            meleeOutline.SetPosition(0, new Vector3(center.x, center.y, -.046f));
            meleeFillVerts[0] = new Vector3(0f, 0f, -.032f);
            meleeFillColors[0] = new Color(gold.r, gold.g, gold.b, fillAlpha * .25f);
            for (int i = 0; i <= steps; i++)
            {
                float rad = baseRad + spanRad * (i / (float)steps);
                Vector2 ray = new(Mathf.Cos(rad), Mathf.Sin(rad));
                float d = clip ? ArenaWallClip.RayDistance(center, ray, reach) : reach;
                meleeOutline.SetPosition(i + 1, new Vector3(center.x + ray.x * d, center.y + ray.y * d, -.046f));
                meleeFillVerts[i + 1] = new Vector3(ray.x * d, ray.y * d, -.032f);
                meleeFillColors[i + 1] = new Color(gold.r, gold.g, gold.b, fillAlpha);
                if (i < steps)
                {
                    meleeFillTris[i * 3] = 0;
                    meleeFillTris[i * 3 + 1] = i + 1;
                    meleeFillTris[i * 3 + 2] = i + 2;
                }
            }
            CommitMeleeFill(center, steps + 2, steps * 3);
        }

        private void CommitMeleeFill(Vector2 center, int vertCount, int triIndexCount)
        {
            meleeFillObj.SetActive(true);
            meleeFillObj.transform.SetPositionAndRotation(new Vector3(center.x, center.y, 0f), Quaternion.identity);
            meleeFillMesh.Clear();
            var v = new Vector3[vertCount];
            var c = new Color[vertCount];
            var t = new int[triIndexCount];
            Array.Copy(meleeFillVerts, v, vertCount);
            Array.Copy(meleeFillColors, c, vertCount);
            Array.Copy(meleeFillTris, t, triIndexCount);
            meleeFillMesh.vertices = v;
            meleeFillMesh.colors = c;
            meleeFillMesh.triangles = t;
            meleeFillMesh.RecalculateBounds();
        }

        private void DrawSecondaryRange(Vector2 caster, float radius, bool isArea, Color cyan, Color warm, float dim)
        {
            if (radius <= .25f)
            {
                SetLinesEnabled(secondaryRangeArcs, false);
                return;
            }
            Color c = isArea ? Color.Lerp(cyan, warm, .55f) : cyan;
            DrawDashedRing(secondaryRangeArcs, caster, radius, -.038f, -rangeOrbitAngle * .8f + 22.5f, .44f,
                new Color(c.r, c.g, c.b, .18f * dim), .020f);
        }

        private void StepAnimation(Vector2 dir, float cooldownProgress, out float unfold, out float readyPop, out float now)
        {
            now = Time.unscaledTime;
            bool justShown = !visible;
            EnsureShown();
            float dt = !hasPrevState ? 0f : Mathf.Clamp(now - lastFrameTime, 0f, .05f);
            lastFrameTime = now;

            if (justShown || !hasPrevState)
            {
                appearElapsed = 0f;
                spinBoost = 0f;
                prevDir = dir;
                wasReady = cooldownProgress >= .999f;
                hasPrevState = true;
            }
            else
            {
                appearElapsed = Mathf.Min(.16f, appearElapsed + dt);
                float turnDeg = Vector2.SignedAngle(prevDir, dir);
                if (Mathf.Abs(turnDeg) > .05f)
                    spinBoost = Mathf.Clamp(spinBoost + turnDeg * 1.1f, -260f, 260f);
                spinBoost *= Mathf.Exp(-dt * 6.5f);
                prevDir = dir;

                bool readyNow = cooldownProgress >= .999f;
                if (readyNow && !wasReady)
                    readyPopRemaining = .28f;
                wasReady = readyNow;
            }

            if (readyPopRemaining > 0f)
                readyPopRemaining = Mathf.Max(0f, readyPopRemaining - dt);

            float flowSpeed = cooldownProgress >= .999f ? 1.55f : .55f;
            flowPhase = Mathf.Repeat(flowPhase + dt * flowSpeed, 1f);
            float baseSpin = cooldownProgress >= .999f ? 42f : 18f;
            orbitAngle = Mathf.Repeat(orbitAngle + (baseSpin + spinBoost) * dt, 360f);
            rangeOrbitAngle = Mathf.Repeat(rangeOrbitAngle - 16f * dt, 360f);

            float u = Mathf.Clamp01(appearElapsed / .14f);
            unfold = 1f - (1f - u) * (1f - u) * (1f - u);
            readyPop = readyPopRemaining > 0f ? readyPopRemaining / .28f : 0f;
        }

        private void DrawBeamSpine(Vector2 p0, Vector2 p1, Color c0, Color c1, float a0, float a1, float width)
        {
            aimLine.enabled = true;
            aimLine.SetPosition(0, new Vector3(p0.x, p0.y, -.04f));
            aimLine.SetPosition(1, new Vector3(p1.x, p1.y, -.04f));
            aimLine.startColor = new Color(c0.r, c0.g, c0.b, a0);
            aimLine.endColor = new Color(c1.r, c1.g, c1.b, a1);
            aimLine.widthMultiplier = width;
        }

        private void DrawFlowPulse(Vector2 p0, Vector2 p1, Color color, float maxAlpha, float width, float phase)
        {
            float head = Mathf.Clamp01(phase * 1.24f);
            float tail = Mathf.Clamp01(head - .24f);
            if (head - tail < .02f)
            {
                beamPulse.enabled = false;
                return;
            }
            float env = Mathf.Sin(phase * Mathf.PI);
            Vector2 a = Vector2.Lerp(p0, p1, tail);
            Vector2 b = Vector2.Lerp(p0, p1, head);
            beamPulse.enabled = true;
            beamPulse.SetPosition(0, new Vector3(a.x, a.y, -.052f));
            beamPulse.SetPosition(1, new Vector3(b.x, b.y, -.052f));
            beamPulse.startColor = new Color(color.r, color.g, color.b, 0f);
            beamPulse.endColor = new Color(color.r, color.g, color.b, maxAlpha * env);
            beamPulse.widthMultiplier = width;
        }

        private void DrawChevrons(Vector2 p0, Vector2 p1, Vector2 dir, Color color, float maxAlpha, float wing, float width, float phase)
        {
            float span = Vector2.Distance(p0, p1);
            int activeCount = Mathf.Clamp(Mathf.FloorToInt(span / 1.1f) + 1, 1, ChevronCount);
            Vector2 side = new(-dir.y, dir.x);
            float back = wing * .95f;
            for (int i = 0; i < ChevronCount; i++)
            {
                LineRenderer chevron = chevrons[i];
                if (i >= activeCount)
                {
                    chevron.enabled = false;
                    continue;
                }
                float t = Mathf.Repeat((i + phase) / activeCount, 1f);
                float env = Mathf.SmoothStep(0f, 1f, Mathf.Min(t * 5f, (1f - t) * 4.5f));
                Vector2 tip = Vector2.Lerp(p0, p1, t);
                Vector2 left = tip - dir * back + side * wing;
                Vector2 right = tip - dir * back - side * wing;
                chevron.enabled = true;
                chevron.SetPosition(0, new Vector3(left.x, left.y, -.054f));
                chevron.SetPosition(1, new Vector3(tip.x, tip.y, -.054f));
                chevron.SetPosition(2, new Vector3(right.x, right.y, -.054f));
                Color c = new(color.r, color.g, color.b, maxAlpha * env);
                chevron.startColor = chevron.endColor = c;
                chevron.widthMultiplier = width;
            }
        }

        private void DrawInnerRipple(Vector2 center, float radius, Color color, float maxAlpha, float time)
        {
            float p = Mathf.Repeat(time * .82f, 1f);
            float ease = 1f - (1f - p) * (1f - p);
            float r = radius * Mathf.Lerp(.18f, .98f, ease);
            float alpha = Mathf.Sin(p * Mathf.PI) * (1f - p * .35f) * maxAlpha;
            DrawCircle(innerRipple, center, r, -.045f, new Color(color.r, color.g, color.b, alpha),
                Mathf.Lerp(.028f, .014f, ease));
        }

        private void DrawForwardArrowhead(Vector2 tip, Vector2 dir, float railRadius, float wingHalf, float headLength,
            Color primary, Color highlight, Color cyan, Color warm, float breathe, float dim, float unfold,
            float cooldownProgress, float readyPop, float t)
        {
            Vector2 side = new(-dir.y, dir.x);
            Vector2 baseCenter = tip - dir * headLength;
            float slide = Mathf.Sin(t * 5.2f) * Mathf.Min(.032f, headLength * .08f);

            aoeFillObj.SetActive(false);
            innerRipple.enabled = false;

            // Main notched arrowhead connecting flush to the left & right bullet-radius rails.
            aoeRim.enabled = true;
            aoeRim.loop = false;
            aoeRim.positionCount = 5;
            aoeRim.SetPosition(0, new Vector3(baseCenter.x + side.x * railRadius, baseCenter.y + side.y * railRadius, -.05f));
            aoeRim.SetPosition(1, new Vector3(baseCenter.x + side.x * wingHalf, baseCenter.y + side.y * wingHalf, -.05f));
            aoeRim.SetPosition(2, new Vector3(tip.x, tip.y, -.05f));
            aoeRim.SetPosition(3, new Vector3(baseCenter.x - side.x * wingHalf, baseCenter.y - side.y * wingHalf, -.05f));
            aoeRim.SetPosition(4, new Vector3(baseCenter.x - side.x * railRadius, baseCenter.y - side.y * railRadius, -.05f));
            aoeRim.startColor = aoeRim.endColor = new Color(primary.r, primary.g, primary.b, .62f * breathe * dim);
            aoeRim.widthMultiplier = .026f + readyPop * .014f;

            // Inner bright rune chevron nested inside the arrowhead (matches bracket glow language).
            Vector2 innerTip = tip - dir * (headLength * .18f - slide);
            Vector2 innerBase = innerTip - dir * (headLength * .54f);
            float innerWing = wingHalf * .62f;
            LineRenderer innerChevron = brackets[0];
            innerChevron.enabled = true;
            innerChevron.loop = false;
            innerChevron.positionCount = 3;
            innerChevron.SetPosition(0, new Vector3(innerBase.x + side.x * innerWing, innerBase.y + side.y * innerWing, -.055f));
            innerChevron.SetPosition(1, new Vector3(innerTip.x, innerTip.y, -.055f));
            innerChevron.SetPosition(2, new Vector3(innerBase.x - side.x * innerWing, innerBase.y - side.y * innerWing, -.055f));
            Color hiCol = new(highlight.r, highlight.g, highlight.b, (.72f + readyPop * .24f) * dim);
            innerChevron.startColor = innerChevron.endColor = hiCol;
            innerChevron.widthMultiplier = .024f;

            // Floating flank accents echoing the detached rune-brackets of the circular reticle.
            float flankGap = Mathf.Clamp(wingHalf * .14f, .04f, .10f);
            Vector2 leftEdge = (tip - (baseCenter + side * wingHalf)).normalized;
            Vector2 rightEdge = (tip - (baseCenter - side * wingHalf)).normalized;
            Vector2 leftOut = new(-leftEdge.y, leftEdge.x);
            if (Vector2.Dot(leftOut, side) < 0f) leftOut = -leftOut;
            Vector2 rightOut = new(-rightEdge.y, rightEdge.x);
            if (Vector2.Dot(rightOut, -side) < 0f) rightOut = -rightOut;
            float flankSpan = headLength * .44f;
            Vector2 leftStart = Vector2.Lerp(baseCenter + side * wingHalf, tip, .22f) + leftOut * (flankGap + slide * .4f);
            Vector2 rightStart = Vector2.Lerp(baseCenter - side * wingHalf, tip, .22f) + rightOut * (flankGap + slide * .4f);
            Color flankCol = new(highlight.r, highlight.g, highlight.b, (.48f + readyPop * .24f) * breathe * dim);
            for (int f = 0; f < 2; f++)
            {
                LineRenderer flank = brackets[1 + f];
                flank.enabled = true;
                flank.loop = false;
                flank.positionCount = 2;
                Vector2 p0 = f == 0 ? leftStart : rightStart;
                Vector2 p1 = p0 + (f == 0 ? leftEdge : rightEdge) * flankSpan;
                flank.SetPosition(0, new Vector3(p0.x, p0.y, -.055f));
                flank.SetPosition(1, new Vector3(p1.x, p1.y, -.055f));
                flank.startColor = flank.endColor = flankCol;
                flank.widthMultiplier = .020f;
            }
            for (int i = 3; i < BracketCount; i++) brackets[i].enabled = false;

            // Subtle forward center glint tick inside the spearhead.
            SetLinesEnabled(crossTicks, false);
            LineRenderer nose = crossTicks[0];
            nose.enabled = true;
            Vector2 noseA = tip - dir * (headLength * .58f);
            Vector2 noseB = tip - dir * (headLength * .24f);
            nose.SetPosition(0, new Vector3(noseA.x, noseA.y, -.056f));
            nose.SetPosition(1, new Vector3(noseB.x, noseB.y, -.056f));
            nose.startColor = new Color(highlight.r, highlight.g, highlight.b, .20f * dim);
            nose.endColor = new Color(highlight.r, highlight.g, highlight.b, .72f * dim);
            nose.widthMultiplier = .024f;

            // Cooldown progress sweeps symmetrically along the arrowhead flanks toward the tip.
            if (cooldownProgress > .01f && cooldownProgress < .999f)
            {
                cooldownArc.enabled = true;
                cooldownArc.loop = false;
                cooldownArc.positionCount = 3;
                Vector2 progL = Vector2.Lerp(baseCenter + side * wingHalf, tip, cooldownProgress);
                Vector2 progR = Vector2.Lerp(baseCenter - side * wingHalf, tip, cooldownProgress);
                Vector2 progTip = Vector2.Lerp(baseCenter, tip, cooldownProgress);
                cooldownArc.SetPosition(0, new Vector3(progL.x, progL.y, -.058f));
                cooldownArc.SetPosition(1, new Vector3(progTip.x, progTip.y, -.058f));
                cooldownArc.SetPosition(2, new Vector3(progR.x, progR.y, -.058f));
                Color c = Color.Lerp(cyan, warm, cooldownProgress);
                cooldownArc.startColor = cooldownArc.endColor = new Color(c.r, c.g, c.b, .84f * unfold);
                cooldownArc.widthMultiplier = .030f;
            }
            else
                cooldownArc.enabled = false;

            // Ready-pop pulse shoots a crisp chevron wave forward off the tip.
            if (readyPop > .001f)
            {
                float progress = 1f - readyPop;
                float ease = 1f - readyPop * readyPop;
                float push = headLength * Mathf.Lerp(.04f, .42f, ease);
                float w = wingHalf * Mathf.Lerp(1.02f, 1.24f, ease);
                Vector2 waveTip = tip + dir * push;
                Vector2 waveBase = waveTip - dir * (headLength * .82f);
                readyWave.enabled = true;
                readyWave.loop = false;
                readyWave.positionCount = 3;
                readyWave.SetPosition(0, new Vector3(waveBase.x + side.x * w, waveBase.y + side.y * w, -.06f));
                readyWave.SetPosition(1, new Vector3(waveTip.x, waveTip.y, -.06f));
                readyWave.SetPosition(2, new Vector3(waveBase.x - side.x * w, waveBase.y - side.y * w, -.06f));
                readyWave.startColor = readyWave.endColor = new Color(highlight.r, highlight.g, highlight.b, readyPop * .88f * unfold);
                readyWave.widthMultiplier = Mathf.Lerp(.044f, .014f, progress);
            }
            else
                readyWave.enabled = false;
        }

        private void DrawBrackets(Vector2 center, float radius, float z, float angleDeg, float fillRatio, Color color, float width)
        {
            for (int i = 0; i < brackets.Length; i++)
            {
                brackets[i].loop = false;
                brackets[i].positionCount = BracketPoints;
            }
            DrawDashedRing(brackets, center, radius, z, angleDeg, fillRatio, color, width);
        }

        private void DrawCrossTicks(Vector2 center, float size, float angleDeg, Color color, bool show)
        {
            if (!show)
            {
                SetLinesEnabled(crossTicks, false);
                return;
            }
            float baseRad = angleDeg * Mathf.Deg2Rad;
            float inner = size * .46f;
            float outer = size * 1.18f;
            for (int i = 0; i < CrossTickCount; i++)
            {
                float rad = baseRad + i * (Mathf.PI * .5f);
                Vector2 u = new(Mathf.Cos(rad), Mathf.Sin(rad));
                LineRenderer tick = crossTicks[i];
                tick.enabled = true;
                tick.SetPosition(0, new Vector3(center.x + u.x * inner, center.y + u.y * inner, -.056f));
                tick.SetPosition(1, new Vector3(center.x + u.x * outer, center.y + u.y * outer, -.056f));
                tick.startColor = tick.endColor = color;
                tick.widthMultiplier = .024f;
            }
        }

        private void DrawCooldownArc(Vector2 center, float radius, float progress, Color cyan, Color warm, float unfold)
        {
            if (progress >= .999f || progress <= .01f)
            {
                cooldownArc.enabled = false;
                return;
            }
            int steps = Mathf.Clamp(Mathf.CeilToInt(progress * RingSteps), 2, RingSteps);
            cooldownArc.enabled = true;
            cooldownArc.positionCount = steps + 1;
            float totalRad = progress * Mathf.PI * 2f;
            for (int i = 0; i <= steps; i++)
            {
                float rad = Mathf.PI * .5f - totalRad * (i / (float)steps);
                cooldownArc.SetPosition(i, new Vector3(center.x + Mathf.Cos(rad) * radius, center.y + Mathf.Sin(rad) * radius, -.058f));
            }
            Color c = Color.Lerp(cyan, warm, progress);
            cooldownArc.startColor = new Color(cyan.r, cyan.g, cyan.b, .35f * unfold);
            cooldownArc.endColor = new Color(c.r, c.g, c.b, .88f * unfold);
            cooldownArc.widthMultiplier = .032f;
        }

        private void DrawReadyWave(Vector2 center, float baseRadius, float readyPop, Color color, float unfold)
        {
            if (readyPop <= .001f)
            {
                readyWave.enabled = false;
                return;
            }
            float progress = 1f - readyPop;
            float ease = 1f - readyPop * readyPop;
            float r = baseRadius * Mathf.Lerp(.94f, 1.28f, ease);
            DrawCircle(readyWave, center, r, -.06f, new Color(color.r, color.g, color.b, readyPop * .88f * unfold),
                Mathf.Lerp(.048f, .016f, progress));
        }

        private void DisableBeamFlow()
        {
            aimLine.enabled = false;
            beamPulse.enabled = false;
            SetLinesEnabled(chevrons, false);
        }

        private static void DrawDashedRing(LineRenderer[] arcs, Vector2 center, float radius, float z,
            float startDeg, float fillRatio, Color color, float width)
        {
            int count = arcs.Length;
            float sector = Mathf.PI * 2f / count;
            float span = sector * fillRatio;
            float baseRad = startDeg * Mathf.Deg2Rad;
            for (int i = 0; i < count; i++)
            {
                LineRenderer arc = arcs[i];
                arc.enabled = true;
                int pts = arc.positionCount;
                float a0 = baseRad + i * sector - span * .5f;
                for (int p = 0; p < pts; p++)
                {
                    float rad = a0 + span * (p / (float)(pts - 1));
                    arc.SetPosition(p, new Vector3(center.x + Mathf.Cos(rad) * radius, center.y + Mathf.Sin(rad) * radius, z));
                }
                arc.startColor = arc.endColor = color;
                arc.widthMultiplier = width;
            }
        }

        private static void SetLinesEnabled(LineRenderer[] lines, bool enabled)
        {
            for (int i = 0; i < lines.Length; i++)
                lines[i].enabled = enabled;
        }

        private void EnsureShown()
        {
            if (visible) return;
            visible = true;
            if (root != null) root.SetActive(true);
        }

        private void UpdateFill(Vector2 center, float radius, Color baseColor, float edgeAlpha)
        {
            aoeFillObj.SetActive(true);
            aoeFillObj.transform.SetPositionAndRotation(new Vector3(center.x, center.y, 0f), Quaternion.identity);
            bool clip = ArenaWallClip.ActiveAt(center);
            if (clip)
            {
                aoeFillObj.transform.localScale = Vector3.one;
                aoeFillVerts[0] = new Vector3(0f, 0f, -.03f);
                for (int i = 0; i < RingSteps; i++)
                {
                    float rad = i * Mathf.PI * 2f / RingSteps;
                    Vector2 ray = new(Mathf.Cos(rad), Mathf.Sin(rad));
                    float d = ArenaWallClip.RayDistance(center, ray, radius);
                    aoeFillVerts[i + 1] = new Vector3(ray.x * d, ray.y * d, -.03f);
                }
                aoeFillMesh.vertices = aoeFillVerts;
                aoeFillMesh.RecalculateBounds();
            }
            else
            {
                aoeFillObj.transform.localScale = new Vector3(radius, radius, 1f);
                aoeFillVerts[0] = new Vector3(0f, 0f, -.03f);
                for (int i = 0; i < RingSteps; i++)
                {
                    float rad = i * Mathf.PI * 2f / RingSteps;
                    aoeFillVerts[i + 1] = new Vector3(Mathf.Cos(rad), Mathf.Sin(rad), -.03f);
                }
                aoeFillMesh.vertices = aoeFillVerts;
            }
            fillColors[0] = new Color(baseColor.r, baseColor.g, baseColor.b, edgeAlpha * .18f);
            for (int i = 1; i < fillColors.Length; i++)
                fillColors[i] = new Color(baseColor.r, baseColor.g, baseColor.b, edgeAlpha);
            aoeFillMesh.colors = fillColors;
        }

        private static void DrawCircle(LineRenderer line, Vector2 center, float radius, float z, Color color, float width)
        {
            line.enabled = true;
            line.loop = true;
            line.positionCount = RingSteps;
            bool clip = ArenaWallClip.ActiveAt(center);
            for (int i = 0; i < RingSteps; i++)
            {
                float rad = i * Mathf.PI * 2f / RingSteps;
                Vector2 ray = new(Mathf.Cos(rad), Mathf.Sin(rad));
                float d = clip ? ArenaWallClip.RayDistance(center, ray, radius) : radius;
                line.SetPosition(i, new Vector3(center.x + ray.x * d, center.y + ray.y * d, z));
            }
            line.startColor = line.endColor = color;
            line.widthMultiplier = width;
        }

        private static GameObject MakeChild(Transform parent, string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            return go;
        }

        public void Dispose()
        {
            if (aoeFillMesh != null) FormAtlas.DestroyOwned(aoeFillMesh);
            if (meleeFillMesh != null) FormAtlas.DestroyOwned(meleeFillMesh);
            if (lineMat != null) FormAtlas.DestroyOwned(lineMat);
            if (fillMat != null) FormAtlas.DestroyOwned(fillMat);
            if (root != null) FormAtlas.DestroyOwned(root);
        }
    }
}

internal static class ArenaWallClip
{
    private const int LutBins = 256;
    private static readonly float[] lut = new float[LutBins];

    internal static bool ActiveAt(Vector2 origin)
    {
        if (!ArenaMap.Field.Contains(origin)) return false;
        foreach (Rect wall in ArenaMap.Buildings)
            if (wall.Contains(origin)) return false;
        return true;
    }

    internal static float RayDistance(Vector2 origin, Vector2 unitDir, float maxDistance)
        => ArenaMap.Travel(origin, unitDir, maxDistance, 0f);

    internal static float[] BuildPolarLut(Vector2 origin, float centerRad, float reach)
    {
        float maxDist = reach * 1.18f;
        float invReach = 1f / Mathf.Max(.001f, reach);
        for (int i = 0; i < LutBins; i++)
        {
            float localRad = -Mathf.PI + (i + .5f) * (Mathf.PI * 2f / LutBins);
            float worldRad = centerRad + localRad;
            Vector2 dir = new(Mathf.Cos(worldRad), Mathf.Sin(worldRad));
            lut[i] = ArenaMap.Travel(origin, dir, maxDist, 0f) * invReach;
        }
        return lut;
    }

    internal static float SamplePolarLut(float[] table, float localRad)
    {
        float u = (localRad + Mathf.PI) * (LutBins / (Mathf.PI * 2f));
        int idx = Mathf.FloorToInt(u) & (LutBins - 1);
        return table[idx];
    }
}

internal sealed class ProjectileDissolveEffect : MonoBehaviour
{
    private const int MaxSpriteShatters = 14;
    private const float TotalDuration = .38f;
    private static Material sharedMaterial;
    private static uint seedCounter = 1;

    private struct Particle
    {
        public Vector2 OriginOffset;
        public Vector2 Velocity;
        public float Lift;
        public float Size;
        public float Life;
        public float Delay;
        public float Spin;
        public Color BaseColor;
        public Color FlashColor;
    }

    private Mesh mesh;
    private Vector3[] vertices;
    private Color[] colors;
    private Particle[] particles;
    private double started;
    private MatchArena arena;
    private double Now => arena != null ? arena.VisualClock : Time.unscaledTimeAsDouble;
    private Vector3 anchor;

    internal static void Spawn(Vector2 point, Vector2 velocity, float radius, Color tint,
        SpriteRenderer sprite = null, Transform parent = null)
    {
        if (!Application.isPlaying || SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
            return;

        float speed = velocity.magnitude;
        Vector2 dir = speed > .001f ? velocity / speed : Vector2.right;
        float carryLen = Mathf.Clamp(speed * .022f, .14f, .48f);

        if (sprite != null && sprite.sprite != null && SpriteDeathEffect.ActiveCount < MaxSpriteShatters)
            SpriteDeathEffect.Play(sprite, duration: .26f, spread: .92f, parent: parent,
                worldKnockback: new Vector3(dir.x * carryLen, dir.y * carryLen, 0f));

        var obj = new GameObject("弹体消散粒子", typeof(MeshFilter), typeof(MeshRenderer), typeof(ProjectileDissolveEffect));
        if (parent != null)
            obj.transform.SetParent(parent, false);
        var fx = obj.GetComponent<ProjectileDissolveEffect>();
        int sortingLayer = sprite != null ? sprite.sortingLayerID : 0;
        int sortingOrder = sprite != null ? sprite.sortingOrder + 2 : 12;
        fx.Initialize(point, dir, speed, radius, tint, sortingLayer, sortingOrder);
    }

    private void Initialize(Vector2 point, Vector2 dir, float speed, float radius, Color tint, int sortingLayer, int sortingOrder)
    {
        anchor = new Vector3(point.x, point.y, -.44f);
        transform.position = anchor;

        int moteCount = Mathf.Clamp(Mathf.RoundToInt(14 + radius * 14f), 14, 24);
        int coreCount = 4;
        int total = moteCount + coreCount;
        particles = new Particle[total];
        vertices = new Vector3[total * 4];
        colors = new Color[total * 4];
        var triangles = new int[total * 6];
        for (int i = 0; i < total; i++)
        {
            int v = i * 4, t = i * 6;
            triangles[t] = v;
            triangles[t + 1] = v + 1;
            triangles[t + 2] = v + 2;
            triangles[t + 3] = v;
            triangles[t + 4] = v + 2;
            triangles[t + 5] = v + 3;
        }

        float baseSize = Mathf.Clamp(radius * .20f, .048f, .135f);
        float forwardScale = Mathf.Clamp(speed * .065f, .45f, 1.85f);
        float radialScale = Mathf.Clamp(.42f + radius * 1.1f, .48f, 1.55f);
        Color bright = Color.Lerp(tint, Color.white, .72f);
        Color rich = Color.Lerp(tint, Color.white, .16f);
        Color deep = Color.Lerp(tint, new Color(.14f, .22f, .38f), .22f);

        uint state = unchecked(++seedCounter * 2654435761u ^ (uint)Mathf.RoundToInt(point.x * 131f + point.y * 257f));
        float Next01()
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            return (state & 0x00FFFFFFu) / 16777215f;
        }

        for (int i = 0; i < coreCount; i++)
        {
            float ang = (i + Next01() * .4f) * (Mathf.PI * .5f);
            Vector2 ray = new(Mathf.Cos(ang), Mathf.Sin(ang));
            particles[i] = new Particle
            {
                OriginOffset = ray * (radius * .12f),
                Velocity = ray * (radialScale * (.55f + Next01() * .35f)) + dir * (forwardScale * .28f),
                Lift = .14f + Next01() * .16f,
                Size = baseSize * (1.35f + Next01() * .45f),
                Life = .14f + Next01() * .05f,
                Delay = 0f,
                Spin = (Next01() - .5f) * 8f,
                BaseColor = bright,
                FlashColor = Color.white
            };
        }

        for (int i = 0; i < moteCount; i++)
        {
            bool forwardMote = i < (moteCount * 2) / 3;
            float spawnAng = Next01() * Mathf.PI * 2f;
            float spawnDist = Mathf.Sqrt(Next01()) * radius * .72f;
            Vector2 vel;
            if (forwardMote)
            {
                float cone = (Next01() - .5f) * 1.95f;
                Vector2 ray = FormCombatGeometry.Rotate(dir, cone);
                vel = ray * (forwardScale * (.55f + Next01() * .95f));
            }
            else
            {
                float ang = (i * 2.39996f) + Next01() * .45f;
                Vector2 ray = new(Mathf.Cos(ang), Mathf.Sin(ang));
                vel = ray * (radialScale * (.50f + Next01() * .95f)) + dir * (forwardScale * .18f);
            }

            float tone = Next01();
            particles[coreCount + i] = new Particle
            {
                OriginOffset = new Vector2(Mathf.Cos(spawnAng) * spawnDist, Mathf.Sin(spawnAng) * spawnDist),
                Velocity = vel,
                Lift = .22f + Next01() * .44f,
                Size = baseSize * (.58f + Next01() * .82f),
                Life = .22f + Next01() * .16f,
                Delay = Next01() * .035f,
                Spin = (Next01() - .5f) * 10f,
                BaseColor = tone > .68f ? bright : (tone > .25f ? rich : deep),
                FlashColor = bright
            };
        }

        mesh = new Mesh { name = "弹体消散网格" };
        mesh.MarkDynamic();
        mesh.vertices = vertices;
        mesh.triangles = triangles;
        mesh.colors = colors;
        mesh.bounds = new Bounds(Vector3.zero, Vector3.one * Mathf.Max(3.5f, radius * 5f + 2.5f));

        if (sharedMaterial == null)
            sharedMaterial = new Material(Shader.Find("Sprites/Default")) { mainTexture = Texture2D.whiteTexture };

        GetComponent<MeshFilter>().sharedMesh = mesh;
        var renderer = GetComponent<MeshRenderer>();
        renderer.sharedMaterial = sharedMaterial;
        renderer.sortingLayerID = sortingLayer;
        renderer.sortingOrder = sortingOrder;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;

        arena = GetComponentInParent<MatchArena>();
        started = Now;
        Draw(0f);
    }

    private void LateUpdate()
    {
        float age = (float)(Now - started);
        if (age >= TotalDuration)
        {
            Destroy(gameObject);
            return;
        }
        Draw(age);
    }

    private void Draw(float age)
    {
        Quaternion billboard = Camera.main != null ? Camera.main.transform.rotation : Quaternion.identity;
        Vector3 camRight = billboard * Vector3.right;
        Vector3 camUp = billboard * Vector3.up;

        for (int i = 0; i < particles.Length; i++)
        {
            Particle p = particles[i];
            int v = i * 4;
            float localAge = age - p.Delay;
            if (localAge < 0f || localAge >= p.Life)
            {
                vertices[v] = vertices[v + 1] = vertices[v + 2] = vertices[v + 3] = Vector3.zero;
                colors[v] = colors[v + 1] = colors[v + 2] = colors[v + 3] = Color.clear;
                continue;
            }

            float u = localAge / p.Life;
            float drag = 1f - Mathf.Exp(-u * 3.8f);
            Vector2 xy = p.OriginOffset + p.Velocity * (drag * .46f);
            Vector3 center = new Vector3(xy.x, xy.y, 0f) + camUp * (p.Lift * (1f - (1f - u) * (1f - u)));

            float half = p.Size * .5f * Mathf.Lerp(1.05f, .18f, u * u);
            float rot = p.Spin * localAge;
            float c = Mathf.Cos(rot), s = Mathf.Sin(rot);
            Vector3 rx = (camRight * c + camUp * s) * half;
            Vector3 ry = (-camRight * s + camUp * c) * half;

            vertices[v] = center - rx - ry;
            vertices[v + 1] = center + rx - ry;
            vertices[v + 2] = center + rx + ry;
            vertices[v + 3] = center - rx + ry;

            float flash = 1f - Mathf.SmoothStep(0f, .24f, u);
            float alpha = (1f - Mathf.SmoothStep(.22f, 1f, u)) * Mathf.Clamp01(localAge * 45f + .55f);
            Color col = Color.Lerp(p.BaseColor, p.FlashColor, flash);
            col.a = alpha;
            colors[v] = colors[v + 1] = colors[v + 2] = colors[v + 3] = col;
        }

        mesh.SetVertices(vertices, 0, vertices.Length, UnityEngine.Rendering.MeshUpdateFlags.DontRecalculateBounds);
        mesh.SetColors(colors, 0, colors.Length, UnityEngine.Rendering.MeshUpdateFlags.DontRecalculateBounds);
    }

    private void OnDestroy()
    {
        if (mesh != null)
            Destroy(mesh);
    }
}
