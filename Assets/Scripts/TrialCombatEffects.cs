using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

internal sealed class TrialCombatEffects : IDisposable
{
    private enum Kind { Slash, Shot, Hit, FormShot, FormSwipe, FoxClaw, Heal }
    private const int RibbonColumns = 5;
    private const int SlashSegments = 26;
    private const int ShotSegments = 12;
    private const int ClawSegments = 9;
    private const int ClawMarks = 3;
    private const int SparkVertices = 8 * 3;
    private const int HealVertices = 12 * 3;
    private const int PoolLimit = 24;
    private const MeshUpdateFlags UploadFlags = MeshUpdateFlags.DontRecalculateBounds;
    private static readonly int[] SlashFaces = RibbonFaces(SlashSegments);
    private static readonly int[] ShotFaces = RibbonFaces(ShotSegments);
    private static readonly int[] ClawFaces = RibbonFaces(ClawSegments, ClawMarks);
    private static readonly int[] SparkFaces = SequentialIndices(SparkVertices);
    private static readonly int[] HealFaces = SequentialIndices(HealVertices);
    private static readonly float[] RibbonOffsets = { -1f, -0.43f, 0f, 0.42f, 1f };
    private static readonly Color[] BlueBlade = {
        new(0.14f, 0.42f, 0.92f, 0f), new(0.20f, 0.53f, 1f, 0.56f),
        new(0.70f, 0.97f, 1f, 1f), new(0.30f, 0.76f, 1f, 0.92f), new(0.20f, 0.75f, 1f, 0f)
    };
    private static readonly Color[] RedBlade = {
        new(0.61f, 0.08f, 0.22f, 0f), new(0.85f, 0.15f, 0.26f, 0.66f),
        new(1f, 0.85f, 0.72f, 1f), new(1f, 0.33f, 0.26f, 0.94f), new(1f, 0.29f, 0.27f, 0f)
    };
    private static readonly Color[] ClawStreak = {
        new(0.82f, 0.32f, 0.13f, 0f), new(0.96f, 0.57f, 0.22f, 0.74f),
        new(1f, 0.97f, 0.78f, 1f), new(1f, 0.77f, 0.39f, 0.88f), new(1f, 0.56f, 0.22f, 0f)
    };
    private static readonly Color[] Tracer = {
        new(1f, 0.36f, 0.10f, 0f), new(1f, 0.56f, 0.20f, 0.72f),
        new(1f, 0.99f, 0.78f, 1f), new(1f, 0.64f, 0.24f, 0.72f), new(1f, 0.36f, 0.10f, 0f)
    };

    private sealed class Effect
    {
        public Kind Kind;
        public GameObject Object;
        public Mesh Mesh;
        public Vector3[] Vertices;
        public Color[] Colors;
        public Transform Attacker;
        public Vector2 Direction;
        public double Started;
        public double HeldUntil;
        public float Duration;
        public float Reach;
        public float ForwardLead;
        public float Angle;
        public float Pause;
        public float Speed;
        public float Radius;
        public float BaseScale;
        public float HitScale;
        public TrialAttackStyle Style;
        public uint ShotId;
        public float LastDrawnAge;
        public SpriteRenderer Sprite;
        public LineRenderer ShotTrail;
        public FormAttack Skill;
        public Vector2 Offset;
        public Vector2 GroundOrigin;
        public RangeGuideRenderer.MeleeGuide GroundMeleeGuide;
        public RangeGuideRenderer.ShotGuide GroundShotGuide;
    }

    private readonly Transform parent;
    private readonly MatchArena arena;
    private double Now => arena != null ? arena.VisualClock : Time.unscaledTimeAsDouble;
    private readonly Material material;
    private readonly List<Effect> active = new();
    private readonly Stack<Effect>[] pool = { new(), new(), new(), new(), new(), new(), new() };

    public TrialCombatEffects(Transform parent)
    {
        this.parent = parent;
        arena = parent != null ? parent.GetComponentInParent<MatchArena>() : null;
        material = new Material(Shader.Find("Sprites/Default")) { mainTexture = Texture2D.whiteTexture };
    }

    public void Slash(FoxAnimator attacker, Vector2 direction, float reach, float angle, float duration, float pause, TrialAttackStyle style)
    {
        if (attacker == null)
            return;

        Effect e = Rent(Kind.Slash, attacker.transform.position, direction, reach * 1.3f);
        e.Attacker = attacker.transform;
        SortAttack(e.Object.GetComponent<MeshRenderer>(), attacker.Artwork, Vector3.Dot(direction, attacker.Artwork.transform.up));
        e.Style = style;
        e.Reach = reach;
        e.Angle = angle * Mathf.Deg2Rad;
        e.Duration = duration;
        e.Pause = pause;
        Draw(e, 0f);
    }

    internal void FoxClaw(FoxAnimator attacker, Vector2 direction, float reach, float angle)
    {
        Effect e = Rent(Kind.FoxClaw, attacker.transform.position, direction, reach * 1.3f);
        e.Attacker = attacker.transform;
        SortAttack(e.Object.GetComponent<MeshRenderer>(), attacker.Artwork, Vector3.Dot(direction, attacker.Artwork.transform.up));
        e.Reach = reach;
        e.Angle = angle * Mathf.Deg2Rad;
        e.Duration = 0.20f;
        NetworkFox fox = attacker != null ? attacker.GetComponent<NetworkFox>() : null;
        e.GroundMeleeGuide?.Dispose();
        e.GroundMeleeGuide = new RangeGuideRenderer.MeleeGuide(parent, material, material, 1, 0, reach, angle, RangeGuideRenderer.IsEnemy(fox));
        Draw(e, 0f);
    }

    internal void Heal(Transform player, Quaternion rotation)
    {
        var effect = Rent(Kind.Heal, player.position, Vector2.zero, 2.15f);
        effect.Attacker = player;
        effect.Duration = .78f;
        effect.Object.transform.rotation = rotation;
        Draw(effect, 0f);
    }

    public void Shot(uint id, Vector2 origin, Vector2 direction, float speed, float distance, float radius)
    {
        Effect e = Rent(Kind.Shot, origin, direction, distance + radius * 2f);
        e.ShotId = id;
        e.Speed = speed;
        e.Reach = distance;
        e.Radius = radius;
        e.Duration = distance / speed;
        e.GroundOrigin = origin;
        AttachShotGuide(e, false);
        Draw(e, 0f);
    }

    private void AttachShotGuide(Effect e, bool enemy)
    {
        e.GroundShotGuide?.Dispose();
        e.GroundShotGuide = new RangeGuideRenderer.ShotGuide(parent, material, material, 1, enemy);
    }

    // At 18 damage the camera keeps its original strength; stronger hits taper into a ceiling.
    internal static float HitIntensity(float damage) => Mathf.Clamp(Mathf.Sqrt(Mathf.Max(0f, damage) / 18f), .6f, 1.75f);

    internal static float HitShake(TrialAttackStyle style, float damage, float baseline)
        => style == TrialAttackStyle.DamageTick || damage <= 0f ? 0f : baseline * HitIntensity(damage);

    public void Hit(Vector2 point, Vector2 direction, TrialAttackStyle style, uint shotId, bool stopShot, float damage)
    {
        if (stopShot)
        {
            double now = Now;
            for (int index = active.Count - 1; index >= 0; index--)
            {
                if (active[index].Kind is not (Kind.Shot or Kind.FormShot) || active[index].ShotId != shotId)
                    continue;
                Recycle(index, dissipate: true, now: now);
                break;
            }
        }

        if (damage <= 0f)
            return;

        float intensity = HitIntensity(damage);
        bool tick = style == TrialAttackStyle.DamageTick;
        float scale = tick ? .48f : 1.15f * intensity;
        Effect e = Rent(Kind.Hit, point, direction.sqrMagnitude > .001f ? direction : Vector2.right, 1.35f * scale);
        e.HitScale = scale;
        e.Duration = tick ? .12f : Mathf.Lerp(.16f, .28f, Mathf.InverseLerp(.6f, 1.75f, intensity));
        e.Style = style;
        Draw(e, 0f);
    }

    internal void StopShot(uint shotId, bool dissipate = true)
    {
        double now = dissipate ? Now : 0d;
        for (int index = active.Count - 1; index >= 0; index--)
            if (active[index].Kind is (Kind.Shot or Kind.FormShot) && active[index].ShotId == shotId)
                Recycle(index, dissipate: dissipate, now: now);
    }

    internal void ClearModernShots()
    {
        for (int index = active.Count - 1; index >= 0; index--)
            if (active[index].Kind == Kind.FormShot && (active[index].ShotId & FormCombatWorld.ProjectileIdFlag) != 0)
                Recycle(index);
    }

    internal static float ProjectileVisualSize(float radius) => Mathf.Max(.68f, 2f * radius);

    internal void FormEffect(FormAttack skill, bool ranged, byte facing, uint shotId, Vector2 origin,
        Vector2 direction, float duration, FoxAnimator attacker)
    {
        if (ranged)
            StopShot(shotId, dissipate: false);
        if (duration <= 0f || !ranged && skill.HasExplosionArtwork)
            return;
        Sprite sprite = skill.EffectFrame(facing);
        if (sprite == null)
            return;
        var e = Rent(ranged ? Kind.FormShot : Kind.FormSwipe, origin, direction, 0f);
        e.Skill = skill;
        skill.Retain();
        e.ShotId = shotId;
        e.Attacker = ranged ? null : attacker.transform;
        e.Offset = ranged || skill.FixedMeleeOrigin ? origin : origin - (Vector2)attacker.transform.position;
        e.Duration = duration;
        e.Sprite.sprite = sprite;
        e.Sprite.flipX = facing > 4;
        e.Sprite.color = Color.white;
        Quaternion artRotation = attacker.ArtRotation;
        Vector2 projectedAim = FoxAnimator.ProjectAttackDirection(direction, artRotation);
        bool grounded = !ranged && skill.GroundedMelee;
        Vector3 artRight = artRotation * Vector3.right;
        e.Object.transform.rotation = grounded && skill.GroundAtlas
            ? Quaternion.Euler(0f, 0f, Mathf.Atan2(artRight.y, artRight.x) * Mathf.Rad2Deg) : artRotation;
        SortAttack(e.Sprite, attacker.Artwork, grounded ? 1f : projectedAim.y);
        // New projectile events already draw their own trail, including when the sprite is unavailable.
        if (ranged && (shotId & FormCombatWorld.ProjectileIdFlag) == 0 && ProjectileTrail.IsFast(skill.speed))
        {
            e.ShotTrail ??= ProjectileTrail.Create(e.Object.transform, material, e.Sprite.sortingOrder - 1);
            e.ShotTrail.sortingLayerID = e.Sprite.sortingLayerID;
            e.ShotTrail.sortingOrder = e.Sprite.sortingOrder - 1;
            ProjectileTrail.Tint(e.ShotTrail, skill.ProjectileTint);
        }
        if (!ranged)
            (_, e.Reach, e.ForwardLead) = skill.MeleePlacement(projectedAim);
        float size = ranged ? ProjectileVisualSize(skill.radius) : skill.shape == "circle" ? 2f * skill.reach : skill.reach;
        e.BaseScale = size * (52f / 48f);
        e.Object.transform.localScale = Vector3.one * e.BaseScale;
        e.Sprite.enabled = true;
        NetworkFox fox = attacker != null ? attacker.GetComponent<NetworkFox>() : null;
        bool enemy = RangeGuideRenderer.IsEnemy(fox);
        e.GroundOrigin = origin;
        if (ranged)
        {
            e.Speed = skill.speed;
            e.Radius = skill.radius;
            e.Reach = skill.speed * duration;
            AttachShotGuide(e, enemy);
        }
        else
        {
            bool isWorkshop = fox?.EquippedCombat?.WorkshopSkills != null;
            float hitReach = isWorkshop ? skill.reach : skill.MeleePlacement(projectedAim).HitReach;
            int shape = skill.shape == "circle" ? 1 : skill.shape == "thrust" ? 2 : 0;
            float param = shape == 2 ? skill.radius : skill.angle;
            e.GroundMeleeGuide?.Dispose();
            e.GroundMeleeGuide = new RangeGuideRenderer.MeleeGuide(parent, material, material, 1, shape, hitReach, param, enemy);
        }
        Draw(e, 0f);
    }

    private static void SortAttack(Renderer effect, SpriteRenderer artwork, float screenUp)
    {
        effect.sortingLayerID = artwork.sortingLayerID;
        effect.sortingOrder = artwork.sortingOrder + (screenUp > .001f ? -1 : 2);
    }

    public void Tick()
    {
        double now = Now;
        for (int index = active.Count - 1; index >= 0; index--)
        {
            Effect e = active[index];
            float age = (float)(System.Math.Max(now, e.HeldUntil) - e.Started);
            if (age >= e.Duration + e.Pause || ((e.Kind is Kind.Slash or Kind.FormSwipe or Kind.FoxClaw or Kind.Heal) && e.Attacker == null))
            {
                Recycle(index, dissipate: e.Kind is Kind.Shot or Kind.FormShot, now: now);
                continue;
            }
            if (e.Kind == Kind.Slash)
                e.Object.transform.position = e.Attacker.position + Vector3.back * 0.16f;
            else if (e.Kind == Kind.FoxClaw)
                e.Object.transform.position = e.Attacker.position + Vector3.back * 0.34f;
            Draw(e, age);
        }
    }

    internal void HoldMelee(Transform attacker, float seconds)
    {
        double now = Now;
        for (int index = active.Count - 1; index >= 0; index--)
        {
            Effect effect = active[index];
            if (effect.Attacker != attacker || effect.Kind is not (Kind.FoxClaw or Kind.FormSwipe))
                continue;
            double until = System.Math.Max(effect.HeldUntil, now + seconds);
            effect.Started += until - System.Math.Max(now, effect.HeldUntil);
            effect.HeldUntil = until;
            return;
        }
    }

    public void Dispose()
    {
        foreach (Effect e in active)
            Destroy(e);
        foreach (Stack<Effect> available in pool)
        {
            foreach (Effect e in available)
                Destroy(e);
            available.Clear();
        }
        active.Clear();
        Object.Destroy(material);
    }

    private void Recycle(int index, bool dissipate = false, double now = 0d)
    {
        Effect e = active[index];
        if (dissipate && e.Kind is Kind.Shot or Kind.FormShot)
        {
            double sampleTime = now > 0d ? now : Now;
            float age = Mathf.Clamp((float)(System.Math.Max(sampleTime, e.HeldUntil) - e.Started), 0f, e.Duration);
            float dist = Mathf.Min(e.Reach, age * e.Speed);
            Vector2 pos = e.GroundOrigin + e.Direction * dist;
            Vector2 vel = e.Direction * e.Speed;
            if (e.Kind == Kind.FormShot && e.Sprite != null && e.Sprite.sprite != null)
            {
                e.Object.transform.position = (Vector3)pos + Vector3.back * .34f;
                Color tint = e.Skill?.ProjectileTint ?? new Color(.52f, .92f, 1f);
                ProjectileDissolveEffect.Spawn(pos, vel, Mathf.Max(.12f, e.Radius), tint, e.Sprite, parent);
            }
            else
                ProjectileDissolveEffect.Spawn(pos, vel, Mathf.Max(.14f, e.Radius), new Color(1f, .64f, .24f), null, parent);
        }
        int last = active.Count - 1;
        active[index] = active[last];
        active.RemoveAt(last);
        e.Object.SetActive(false);
        if (e.ShotTrail != null)
            e.ShotTrail.enabled = false;
        e.Attacker = null;
        e.GroundMeleeGuide?.Dispose();
        e.GroundMeleeGuide = null;
        e.GroundShotGuide?.Dispose();
        e.GroundShotGuide = null;
        ReleaseSprite(e);
        Stack<Effect> available = pool[(int)e.Kind];
        if (available.Count < PoolLimit)
            available.Push(e);
        else
            Destroy(e);
    }

    private static void Destroy(Effect e)
    {
        ReleaseSprite(e);
        e.GroundMeleeGuide?.Dispose();
        e.GroundMeleeGuide = null;
        e.GroundShotGuide?.Dispose();
        e.GroundShotGuide = null;
        e.Object.SetActive(false);
        Object.Destroy(e.Object);
        if (e.Mesh != null)
            Object.Destroy(e.Mesh);
    }

    private static void ReleaseSprite(Effect e)
    {
        if (e.Skill == null)
            return;
        e.Sprite.sprite = null;
        e.Skill.Release();
        e.Skill = null;
    }

    private static int[] RibbonFaces(int segments, int ribbons = 1)
    {
        var faces = new int[ribbons * segments * (RibbonColumns - 1) * 6];
        int k = 0;
        for (int ribbon = 0; ribbon < ribbons; ribbon++)
        for (int row = 0; row < segments; row++)
        for (int column = 0; column < RibbonColumns - 1; column++)
        {
            int a = (ribbon * (segments + 1) + row) * RibbonColumns + column;
            int b = a + RibbonColumns;
            faces[k++] = a;
            faces[k++] = b;
            faces[k++] = a + 1;
            faces[k++] = a + 1;
            faces[k++] = b;
            faces[k++] = b + 1;
        }
        return faces;
    }

    private static int[] SequentialIndices(int count)
    {
        var faces = new int[count];
        for (int i = 0; i < faces.Length; i++)
            faces[i] = i;
        return faces;
    }

    private Effect Rent(Kind kind, Vector3 origin, Vector2 direction, float extent)
    {
        Stack<Effect> available = pool[(int)kind];
        Effect e = available.Count > 0 ? available.Pop() : Create(kind);
        e.Object.transform.position = origin + Vector3.back * (kind == Kind.Slash ? 0.16f : 0.34f);
        if (e.Mesh != null)
            e.Mesh.bounds = new Bounds(Vector3.zero, new Vector3(extent * 2f, extent * 2f, 0.1f));
        e.Direction = direction;
        e.Started = Now;
        e.HeldUntil = 0d;
        e.Pause = 0f;
        e.LastDrawnAge = -1f;
        e.Object.SetActive(true);
        active.Add(e);
        return e;
    }

    private Effect Create(Kind kind)
    {
        if (kind is Kind.FormShot or Kind.FormSwipe)
        {
            var art = new GameObject(kind == Kind.FormShot ? "形态弹体" : "形态近战特效", typeof(SpriteRenderer));
            art.transform.SetParent(parent, false);
            var sprite = art.GetComponent<SpriteRenderer>();
            sprite.sortingOrder = 5;
            return new Effect { Kind = kind, Object = art, Sprite = sprite };
        }
        string name = kind switch
        {
            Kind.Slash => "剑气", Kind.Shot => "射击弹道", Kind.FoxClaw => "狐狸爪痕",
            Kind.Heal => "回复粒子", _ => "命中火花"
        };
        int count = kind switch
        {
            Kind.Slash => (SlashSegments + 1) * RibbonColumns,
            Kind.Shot => (ShotSegments + 1) * RibbonColumns,
            Kind.FoxClaw => ClawMarks * (ClawSegments + 1) * RibbonColumns,
            Kind.Heal => HealVertices,
            _ => SparkVertices
        };
        int[] faces = kind switch
        {
            Kind.Slash => SlashFaces, Kind.Shot => ShotFaces, Kind.FoxClaw => ClawFaces,
            Kind.Heal => HealFaces, _ => SparkFaces
        };
        var obj = new GameObject(name, typeof(MeshFilter), typeof(MeshRenderer));
        obj.transform.SetParent(parent, false);
        var mesh = new Mesh { name = name };
        mesh.MarkDynamic();
        var vertices = new Vector3[count];
        mesh.vertices = vertices;
        mesh.triangles = faces;
        obj.GetComponent<MeshFilter>().sharedMesh = mesh;
        var renderer = obj.GetComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        renderer.sortingOrder = kind is Kind.Hit or Kind.Heal ? 6 : 5;
        return new Effect { Kind = kind, Object = obj, Mesh = mesh, Vertices = vertices, Colors = new Color[count] };
    }

    private static void Draw(Effect e, float age)
    {
        if (e.Skill != null)
        {
            Vector2 position = e.Offset;
            if (e.Kind == Kind.FormShot)
            {
                float travelled = e.Skill.speed * age;
                position += e.Direction * travelled;
                e.GroundShotGuide?.Update(position, Mathf.Max(.05f, e.Radius));
                if (e.ShotTrail != null && (e.ShotId & FormCombatWorld.ProjectileIdFlag) == 0)
                    ProjectileTrail.Draw(e.ShotTrail, position, e.Direction, e.Skill.speed, age);
            }
            else
            {
                float t = Mathf.Clamp01(age / e.Duration);
                Vector2 groundOrigin = e.Skill.FixedMeleeOrigin ? e.GroundOrigin
                    : (e.Attacker != null ? e.Offset + (Vector2)e.Attacker.position : e.GroundOrigin);
                e.GroundMeleeGuide?.Update(groundOrigin, e.Direction, t);
                if (!e.Skill.FixedMeleeOrigin)
                    position += (Vector2)e.Attacker.position;
                float effReach = e.Reach;
                float effLead = e.ForwardLead;
                if (!e.Skill.GroundedMelee && e.Skill.shape != "circle" && ArenaWallClip.ActiveAt(groundOrigin))
                {
                    float clear = ArenaWallClip.RayDistance(groundOrigin, e.Direction, e.Reach);
                    if (clear < .25f)
                    {
                        e.Sprite.enabled = false;
                        return;
                    }
                    e.Sprite.enabled = true;
                    float ratio = Mathf.Clamp01(clear / Mathf.Max(.25f, e.Reach));
                    effReach = e.Reach * ratio;
                    effLead = e.ForwardLead * ratio;
                    e.Object.transform.localScale = Vector3.one * (e.BaseScale * Mathf.Max(.30f, ratio));
                }
                else
                    e.Sprite.enabled = true;
                if (!e.Skill.GroundedMelee && e.Skill.shape != "circle")
                    position += e.Direction * (effLead + (effReach - effLead) * Mathf.Lerp(.35f, .65f, t));
                e.Sprite.color = new Color(1f, 1f, 1f, 1f - t * t);
            }
            e.Object.transform.position = (Vector3)position + Vector3.back * (e.Kind == Kind.FormSwipe && e.Skill.GroundedMelee ? .09f : .34f);
            return;
        }
        if (e.Kind == Kind.Slash)
        {
            float freezeAt = e.Duration * 0.34f;
            if (age >= freezeAt && age <= freezeAt + e.Pause)
                age = freezeAt;
            else if (age > freezeAt)
                age -= e.Pause;
        }
        if (age == e.LastDrawnAge)
            return;

        e.LastDrawnAge = age;
        switch (e.Kind)
        {
            case Kind.Slash: DrawSlash(e, age); break;
            case Kind.Shot: DrawShot(e, age); break;
            case Kind.FoxClaw: DrawClaw(e, age / e.Duration); break;
            case Kind.Hit: DrawHit(e, age / e.Duration); break;
            case Kind.Heal: DrawHeal(e, age / e.Duration); break;
        }
        e.Mesh.SetVertices(e.Vertices, 0, e.Vertices.Length, UploadFlags);
        e.Mesh.SetColors(e.Colors, 0, e.Colors.Length, UploadFlags);
    }

    private static void DrawHeal(Effect effect, float time)
    {
        Transform visual = effect.Object.transform;
        visual.position = effect.Attacker.position - visual.forward * .24f;
        for (int index = 0; index < HealVertices; index += 3)
        {
            int particle = index / 3;
            float progress = Mathf.Clamp01(time * 1.25f - (particle % 4) * .075f);
            float opacity = Mathf.Min(progress * 7f, 1f) * (1f - progress);
            float angle = particle * 2.4f + progress * 1.8f;
            float width = (.055f + (particle % 3) * .022f) * (1f - progress * .62f);
            Vector3 center = new(Mathf.Cos(angle) * (.3f + progress * .48f),
                .28f + Mathf.Sin(angle) * .17f + progress * (1.03f + (particle % 3) * .18f), 0f);
            effect.Vertices[index] = center + new Vector3(-width, 0f, 0f);
            effect.Vertices[index + 1] = center + new Vector3(width, 0f, 0f);
            effect.Vertices[index + 2] = center + new Vector3(0f, width * 2f, 0f);
            effect.Colors[index] = effect.Colors[index + 1] = new Color(.12f, .67f, .32f, opacity);
            effect.Colors[index + 2] = new Color(.75f, .99f, .52f, opacity);
        }
    }

    private static void DrawClaw(Effect e, float time)
    {
        Vector2 origin = e.Attacker != null ? (Vector2)e.Attacker.position : e.GroundOrigin;
        if (e.Attacker != null)
            e.GroundMeleeGuide?.Update(origin, e.Direction, time);
        bool clip = ArenaWallClip.ActiveAt(origin);
        for (int mark = 0; mark < ClawMarks; mark++)
        {
            float t = Mathf.Clamp01(time * 1.2f - mark * 0.10f);
            float tip = Mathf.SmoothStep(.30f, 1f, Mathf.Clamp01(t * 2.6f));
            float start = Mathf.SmoothStep(0f, .68f, Mathf.InverseLerp(.42f, 1f, t));
            float opacity = (1f - Mathf.InverseLerp(.38f, .95f, t)) * (1f - .13f * mark);
            for (int row = 0; row <= ClawSegments; row++)
            {
                float u = (float)row / ClawSegments;
                float sweep = Mathf.Lerp(start, tip, u) - .5f + .065f * mark;
                Vector2 ray = FormCombatGeometry.Rotate(e.Direction, sweep * e.Angle * .9f);
                float radius = e.Reach * (.94f - .16f * mark - .17f * u);
                float width = e.Reach * (.065f - .008f * mark) * Mathf.Sin(u * Mathf.PI);
                float rowAlpha = opacity;
                if (clip)
                {
                    float wall = ArenaWallClip.RayDistance(origin, ray, radius + width);
                    if (wall < radius)
                    {
                        radius = wall;
                        rowAlpha = 0f;
                    }
                }
                SetRibbonRow(e, mark * (ClawSegments + 1) + row, ray * radius, ray, width, ClawStreak, rowAlpha);
            }
        }
    }

    private static void DrawSlash(Effect e, float age)
    {
        Vector2 origin = e.Attacker != null ? (Vector2)e.Attacker.position : e.GroundOrigin;
        bool clip = ArenaWallClip.ActiveAt(origin);
        float time = age / e.Duration;
        float lead = Mathf.SmoothStep(0.36f, 1f, Mathf.Clamp01(time * 2.2f));
        float tail = Mathf.SmoothStep(0f, 0.64f, Mathf.Clamp01((time - 0.37f) / 0.63f));
        float fade = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.43f, 1f, time));
        bool reverse = e.Style == TrialAttackStyle.RedSlash;
        float sweep = reverse ? -e.Angle : e.Angle;
        Color[] blade = reverse ? RedBlade : BlueBlade;
        int rows = e.Vertices.Length / RibbonColumns;
        for (int row = 0; row < rows; row++)
        {
            float u = (float)row / (rows - 1);
            float angle = Mathf.Lerp(tail, lead, u) - 0.5f;
            Vector2 ray = FormCombatGeometry.Rotate(e.Direction, angle * sweep);
            float radius = e.Reach * (0.77f + 0.16f * u);
            float width = Mathf.Sin(u * Mathf.PI) * e.Reach * 0.25f;
            if (reverse)
                width *= Mathf.Lerp(0.67f, 1.16f, u);
            float rowAlpha = fade * Mathf.Lerp(0.28f, 1f, u);
            if (clip)
            {
                float wall = ArenaWallClip.RayDistance(origin, ray, radius + width * .5f);
                if (wall < radius)
                {
                    radius = wall;
                    rowAlpha = 0f;
                }
            }
            SetRibbonRow(e, row, ray * radius, ray, width, blade, rowAlpha);
        }
    }

    private static void DrawShot(Effect e, float age)
    {
        float head = Mathf.Min(e.Reach, age * e.Speed + e.Radius);
        float tail = Mathf.Max(0f, head - Mathf.Max(0.70f, e.Radius * 7.4f));
        e.GroundShotGuide?.Update(e.GroundOrigin + e.Direction * (age * e.Speed), Mathf.Max(.05f, e.Radius));
        Vector2 normal = new(-e.Direction.y, e.Direction.x);
        int rows = e.Vertices.Length / RibbonColumns;
        for (int row = 0; row < rows; row++)
        {
            float u = (float)row / (rows - 1);
            float width = e.Radius * Mathf.Sin(Mathf.PI * Mathf.Pow(u, 2.4f));
            SetRibbonRow(e, row, e.Direction * Mathf.Lerp(tail, head, u), normal, width, Tracer, Mathf.SmoothStep(0.12f, 1f, u));
        }
    }

    private static void SetRibbonRow(Effect e, int row, Vector2 center, Vector2 normal, float width, Color[] colors, float alpha)
    {
        int start = row * RibbonColumns;
        for (int column = 0; column < RibbonColumns; column++)
        {
            e.Vertices[start + column] = center + normal * (width * RibbonOffsets[column]);
            Color tint = colors[column];
            tint.a *= alpha;
            e.Colors[start + column] = tint;
        }
    }

    private static void DrawHit(Effect e, float time)
    {
        float distance = .85f * (1f - (1f - time) * (1f - time));
        Color glow = e.Style switch
        {
            TrialAttackStyle.Shot => new Color(1f, 0.64f, 0.22f, 1f - time),
            TrialAttackStyle.DamageTick => new Color(.77f, .64f, .91f, (1f - time) * .6f),
            TrialAttackStyle.RedSlash => new Color(1f, 0.32f, 0.27f, 1f - time),
            TrialAttackStyle.FoxClaw => new Color(1f, 0.78f, 0.42f, 1f - time),
            _ => new Color(0.37f, 0.74f, 1f, 1f - time)
        };
        for (int i = 0; i < e.Vertices.Length; i += 3)
        {
            float offset = i * 0.77f - 0.46f;
            Vector2 ray = FormCombatGeometry.Rotate(e.Direction, offset);
            Vector2 normal = new(-ray.y, ray.x);
            float scale = i % 9 == 0 ? 1.16f : 0.72f;
            Vector2 center = ray * (distance * scale + 0.12f);
            e.Vertices[i] = (center + normal * 0.048f) * e.HitScale;
            e.Vertices[i + 1] = (center - normal * 0.048f) * e.HitScale;
            e.Vertices[i + 2] = (center + ray * (0.20f * scale * (1f - time))) * e.HitScale;
            e.Colors[i] = e.Colors[i + 1] = glow;
            e.Colors[i + 2] = new Color(1f, 1f, 0.94f, glow.a);
        }
    }
}

internal static class ProjectileTrail
{
    private const float MinimumSpeed = 20f;
    private const float TrailTime = .075f;
    private const float MaxLength = 2.05f;
    private static readonly Color DefaultTint = new(.32f, .78f, .98f);

    internal static bool IsFast(float speed) => speed >= MinimumSpeed;

    internal static LineRenderer Create(Transform parent, Material material, int sortingOrder)
    {
        var line = new GameObject("高速弹体尾迹", typeof(LineRenderer)).GetComponent<LineRenderer>();
        line.transform.SetParent(parent, false);
        line.sharedMaterial = material;
        line.useWorldSpace = true;
        line.positionCount = 2;
        line.sortingOrder = sortingOrder;
        line.startWidth = .15f;
        line.endWidth = 0f;
        line.enabled = false;
        return line;
    }

    internal static void Tint(LineRenderer line, Color? artwork)
    {
        Color tint = artwork ?? DefaultTint;
        Color head = Color.Lerp(tint, Color.white, .22f);
        line.startColor = new Color(head.r, head.g, head.b, 1f);
        line.endColor = new Color(tint.r, tint.g, tint.b, 0f);
    }

    internal static void Draw(LineRenderer line, Vector2 point, Vector2 direction, float speed, float age)
    {
        float length = IsFast(speed) ? Mathf.Min(MaxLength, speed * Mathf.Clamp(age, 0f, TrailTime)) : 0f;
        line.enabled = length > .001f;
        if (!line.enabled)
            return;

        Vector3 head = (Vector3)point + Vector3.back * .34f;
        line.SetPosition(0, head);
        line.SetPosition(1, head - (Vector3)direction * length);
    }
}
