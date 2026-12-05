using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
using Object = UnityEngine.Object;

internal sealed class WorkshopRange : IDisposable
{
    private const int RenderWidth = 720, RenderHeight = 414;
    private const float TargetRadius = .42f;
    private const float TargetSide = .74f, TargetHeight = .72f;
    private const float PillarHeight = 1.25f;
    private static readonly Vector2 StageOrigin = new(-420f, -420f);
    private static readonly Vector2 Bounds = new(11f, 11f);
    private static readonly Vector2 StageCenter = Bounds * .5f;
    private static readonly Vector2 ScreenRight = new Vector2(1f, -1f).normalized;
    private static readonly Vector2 ScreenUp = new Vector2(1f, 1f).normalized;
    private static readonly Vector2 SpawnHero = StageCenter - ScreenRight * 2.10f;
    private static readonly Vector2[] SpawnTargets =
    {
        StageCenter + ScreenRight * .75f - ScreenUp * .45f,
        StageCenter + ScreenRight * 2.35f + ScreenUp * .30f
    };
    private static readonly Rect PreviewWall = new(StageCenter.x - .55f, StageCenter.y - .55f, 1.10f, 1.10f);
    private const double RespawnDelay = 2d;
    private const double TeleportDuration = .45d;

    private static readonly Color32 StageBackdrop = new(28, 40, 65, 255);
    private static readonly Color32 StageGridColor = new(41, 55, 83, 255);

    private static readonly Color32 EnemyTopA = new(142, 236, 228, 255);
    private static readonly Color32 EnemyWestA = new(82, 174, 172, 255);
    private static readonly Color32 EnemySouthA = new(106, 204, 198, 255);
    private static readonly Color32 EnemyTopB = new(202, 232, 152, 255);
    private static readonly Color32 EnemyWestB = new(132, 168, 92, 255);
    private static readonly Color32 EnemySouthB = new(162, 198, 118, 255);
    private static readonly Color32 AllyTop = new(126, 224, 182, 255);
    private static readonly Color32 AllyWest = new(68, 162, 130, 255);
    private static readonly Color32 AllySouth = new(94, 194, 156, 255);
    private static readonly Color32 PillarTop = new(144, 154, 174, 255);
    private static readonly Color32 PillarWest = new(92, 102, 122, 255);
    private static readonly Color32 PillarSouth = new(116, 126, 146, 255);
    private static readonly Color BarInk = new Color32(35, 57, 64, 230);
    private static readonly Color EnemyBarRed = new Color32(224, 62, 76, 255);
    private static readonly Color AllyBarGreen = new Color32(54, 188, 122, 255);
    private static readonly Color ChargeBackColor = new Color32(28, 36, 56, 220);
    private static readonly Color ChargeFillColor = new Color32(240, 174, 78, 255);
    private static readonly Color ChargeFullColor = new Color32(255, 228, 132, 255);

    private readonly RectTransform area;
    private readonly FormAtlas whitebox;
    private readonly FormCombatWorld world;
    private readonly Queue<string> hits = new();
    private readonly float[] pressed = { -1f, -1f }, ready = new float[2];
    private readonly float[] dodgeSlots = new float[WorkshopDesign.MaxDodgeCount];
    private readonly float[] thresholds = { WorkshopDesign.Hold, WorkshopDesign.Hold };
    private readonly float[] holdDurations = { WorkshopDesign.Hold, WorkshopDesign.Hold };
    private readonly float[] health = new float[2], flashed = new float[2];
    private readonly Vector2[] targets = new Vector2[2];
    private readonly double[] respawnAt = new double[2];

    private Vector2 hero, aim;
    private FormAttack pending;
    private FormMechanic[] previewPassives = Array.Empty<FormMechanic>();
    private FormCombatWorld.Cast cast;
    private Vector2 castDirection, castPoint, castAim, dodgeStart, dodgeEnd, dodgeDirection;
    private int phase, scenario;
    private float castTiming, castReleasedAt, chargePower, counter, heroHealth, heroMaximum = 100f, incomingAt, dodgeElapsed, dodgeDuration;
    private float now, fireAt, sharedReady;
    private double teleportAt = double.NegativeInfinity;
    private FormAtlas generated;
    private bool transforming, walking, meleeSwingParity;
    private int facing = 2;
    private double morphAt = double.NegativeInfinity;
    private uint previewVfxSeq = 0x70000000u;

    // Real offscreen isometric stage rendered on pure white background.
    private readonly bool graphicsEnabled;
    private RenderTexture renderTexture;
    private GameObject stageRoot;
    private Camera stageCamera;
    private Transform stageEffectsRoot;
    private FormEffectsView stageEffects;
    private Material spriteMat, coverMat, flashMat;
    private Sprite solidSprite;
    private Transform heroAnchor;
    private SpriteRenderer heroArt, chargeBack, chargeFill, chargeMark;
    private GroundShadow heroShadow;
    private readonly Transform[] targetAnchors = new Transform[2];
    private readonly MeshRenderer[] targetBodies = new MeshRenderer[2];
    private readonly MeshRenderer[] targetShadows = new MeshRenderer[2];
    private readonly SpriteRenderer[] targetBarBacks = new SpriteRenderer[2];
    private readonly SpriteRenderer[] targetBarFills = new SpriteRenderer[2];
    private Mesh targetMeshA, targetMeshB, targetMeshAlly, targetShadowMesh, pillarMesh, pillarShadowMesh, gridMesh;
    private Vector3[] targetDissolveFaces;
    private Color[] targetDissolveColorsA, targetDissolveColorsB, targetDissolveColorsAlly;
    private GameObject pillarObject;
    private GameObject previewBombPrompt;
    private Image previewBombPromptBorder;

    internal WorkshopRange(RectTransform area)
    {
        this.area = area;
        whitebox = new FormAtlas("白色小怪", WorkshopAtlas.Whitebox(), staticWhitebox: true);
        graphicsEnabled = SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null;

        var display = area.gameObject.AddComponent<RawImage>();
        display.color = Color.white;
        area.gameObject.AddComponent<RectMask2D>();

        if (graphicsEnabled)
        {
            BuildRealStage();
            display.texture = renderTexture;
        }

        world = new FormCombatWorld(3, () => now, Actors, Damage, Travel, Clear, Emit, CanStand, MoveActor, Heal,
            areaBounds: static () => new Rect(Vector2.zero, Bounds),
            selfSacrifice: SacrificeHero,
            backlashPenalty: ApplyBacklash,
            previewPassives: () => previewPassives,
            onTrigger: Log);
        Reset();
    }

    internal string Readout { get; private set; }
    internal RectTransform Area => area;
    internal int UsedButtons { get; private set; }
    internal void SetTransforming(bool value) => transforming = value;

    internal string NextScenario()
    {
        scenario = (scenario + 1) % 4;
        Reset(withTeleport: true);
        return scenario switch { 1 => "测试：友方靶", 2 => "测试：敌方反击", 3 => "测试：障碍", _ => "测试：双敌靶" };
    }

    internal void TransformTo(FormAtlas atlas)
    {
        generated?.Dispose();
        generated = atlas;
        morphAt = Time.unscaledTimeAsDouble;
        SyncAndRender();
    }

    internal void CancelPress() => pressed[0] = pressed[1] = -1;

    private void UpdatePreviewBombPrompt(bool visible)
    {
        if (!visible)
        {
            if (previewBombPrompt != null && previewBombPrompt.activeSelf)
                previewBombPrompt.SetActive(false);
            return;
        }
        if (previewBombPrompt == null && area != null)
        {
            previewBombPrompt = new GameObject("预览炸弹传递提示");
            previewBombPrompt.transform.SetParent(area, false);
            var rect = previewBombPrompt.AddComponent<RectTransform>();
            rect.anchorMin = rect.anchorMax = new Vector2(.5f, 0f);
            rect.pivot = new Vector2(.5f, 0f);
            rect.anchoredPosition = new Vector2(0f, 8f);
            rect.sizeDelta = new Vector2(182f, 26f);
            previewBombPromptBorder = previewBombPrompt.AddComponent<Image>();
            previewBombPromptBorder.color = new Color(.98f, .38f, .20f, .96f);
            previewBombPromptBorder.raycastTarget = false;

            var inner = new GameObject("底板");
            inner.transform.SetParent(previewBombPrompt.transform, false);
            var innerRect = inner.AddComponent<RectTransform>();
            innerRect.anchorMin = Vector2.zero;
            innerRect.anchorMax = Vector2.one;
            innerRect.offsetMin = new Vector2(1.5f, 1.5f);
            innerRect.offsetMax = new Vector2(-1.5f, -1.5f);
            var bg = inner.AddComponent<Image>();
            bg.color = new Color(.07f, .10f, .17f, .94f);
            bg.raycastTarget = false;

            var labelObj = new GameObject("文案");
            labelObj.transform.SetParent(inner.transform, false);
            var labelRect = labelObj.AddComponent<RectTransform>();
            labelRect.anchorMin = Vector2.zero;
            labelRect.anchorMax = Vector2.one;
            labelRect.offsetMin = labelRect.offsetMax = Vector2.zero;
            var text = labelObj.AddComponent<Text>();
            text.font = UnityEngine.Object.FindAnyObjectByType<HudLanguage>()?.ChineseFont
                ?? Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.text = "按SPACE传递炸弹！";
            text.fontSize = 13;
            text.fontStyle = FontStyle.Bold;
            text.alignment = TextAnchor.MiddleCenter;
            text.color = new Color(1f, .91f, .64f, 1f);
            text.raycastTarget = false;
        }
        if (previewBombPrompt == null) return;
        if (!previewBombPrompt.activeSelf) previewBombPrompt.SetActive(true);
        float pulse = (Mathf.Sin(Time.unscaledTime * 10f) + 1f) * .5f;
        previewBombPromptBorder.color = Color.Lerp(new Color(.96f, .30f, .18f, .96f), new Color(1f, .82f, .36f, 1f), pulse);
    }

    internal void Reset(bool withTeleport = false)
    {
        teleportAt = withTeleport ? Time.unscaledTimeAsDouble : double.NegativeInfinity;
        world.Reset();
        stageEffects?.Clear();
        hits.Clear();
        Array.Clear(ready, 0, ready.Length);
        Array.Clear(dodgeSlots, 0, dodgeSlots.Length);
        Array.Clear(flashed, 0, flashed.Length);
        hero = SpawnHero;
        aim = SpawnTargets[0];
        facing = 2;
        walking = false;
        for (int index = 0; index < targets.Length; index++)
        {
            targets[index] = SpawnTargets[index];
            health[index] = scenario == 1 && index == 1 ? 65f : 100f;
            respawnAt[index] = double.NegativeInfinity;
        }
        now = sharedReady = dodgeElapsed = dodgeDuration = 0;
        incomingAt = .9f;
        heroHealth = scenario == 2 ? heroMaximum * .65f : heroMaximum;
        pending = null;
        cast = null;
        UsedButtons = 0;
        CancelPress();
        if (withTeleport && stageEffects != null)
        {
            EmitLocalBlink(hero);
            for (int i = 0; i < targets.Length; i++)
                EmitLocalBlink(targets[i]);
        }
        UpdateReadout();
        SyncAndRender();
    }

    internal void Update(FormAttack[] skills, FormMechanic[] passives, WorkshopDesign design, Camera camera, bool allowed)
    {
        previewPassives = passives ?? Array.Empty<FormMechanic>();
        float dt = Mathf.Min(Time.unscaledDeltaTime, .05f);
        now += dt;
        if (heroMaximum != design.health)
        {
            heroHealth = heroHealth / heroMaximum * design.health;
            heroMaximum = design.health;
        }
        RespawnTargets();
        bool hovered = RectTransformUtility.RectangleContainsScreenPoint(area, Input.mousePosition, camera);
        walking = false;
        if (!allowed || Time.unscaledTimeAsDouble - teleportAt < .16d)
        {
            CancelPress();
            UpdatePreviewBombPrompt(false);
        }
        else
        {
            UpdatePreviewBombPrompt(world.HasBomb(FormCombatWorld.PreviewCaster));
            if (Input.GetKeyDown(KeyCode.Space) && world.TryPassBomb(FormCombatWorld.PreviewCaster, out ulong nextCarrier))
                Log($"传递炸弹 → {(nextCarrier == FormCombatWorld.PreviewCaster ? "自己" : $"靶{nextCarrier}")}");
            if (dodgeDuration > 0f)
            {
                dodgeElapsed += dt;
                float progress = Mathf.Clamp01(dodgeElapsed / dodgeDuration);
                float remaining = 1f - progress;
                hero = Vector2.Lerp(dodgeStart, dodgeEnd, 1f - remaining * remaining);
                if (progress >= 1f)
                {
                    hero = dodgeEnd;
                    dodgeDuration = 0f;
                    world.TriggerPassive(null, "onDodge", hero, dodgeDirection);
                }
            }
            else
            {
                Vector2 rawMove = PlayerMovement.ReadScreenInput();
                Vector2 move = PlayerMovement.ToPlaneDirection(rawMove);
                if (move.sqrMagnitude > 0f)
                {
                    float travelled = Travel(hero, move, dt * 4.5f * design.move * world.Movement(0, 1, hero, .28f), .28f);
                    hero += move * travelled;
                    walking = travelled > .0001f;
                    if (walking) Face(move);
                }
                if ((Input.GetKeyDown(KeyCode.LeftShift) || Input.GetKeyDown(KeyCode.RightShift))
                    && !world.DodgeBlocked(0) && world.Movement(0, 1, hero, .28f) > 0f)
                {
                    int cap = design.DodgeCount;
                    int dodgeSlot = -1;
                    for (int s = cap - 1; s >= 0; s--)
                        if (dodgeSlots[s] <= now) { dodgeSlot = s; break; }
                    if (dodgeSlot >= 0)
                    {
                        Vector2 dodgeDir = move.sqrMagnitude > 0f ? move.normalized
                            : (aim - hero).sqrMagnitude > .001f ? (aim - hero).normalized : ScreenRight;
                        float step = Travel(hero, dodgeDir, 2.2f, .28f);
                        if (step >= .12f)
                        {
                            dodgeSlots[dodgeSlot] = now + design.DodgeCooldown;
                            dodgeStart = hero;
                            dodgeEnd = hero + dodgeDir * step;
                            dodgeDirection = dodgeDir;
                            dodgeElapsed = 0f;
                            dodgeDuration = .12f;
                            Face(dodgeDir);
                            world.Flash(null, null, false, FormVisual.dash, dodgeStart, .45f, .18f, direction: dodgeEnd - dodgeStart);
                            int left = 0;
                            for (int s = 0; s < cap; s++) if (dodgeSlots[s] <= now) left++;
                            Log($"闪避 ({left}/{cap})");
                        }
                    }
                }
            }
            if (hovered && RectTransformUtility.ScreenPointToLocalPointInRectangle(area, Input.mousePosition, camera, out Vector2 local))
                aim = LocalPointerToStage(local);
            for (int button = 0; button < 2; button++)
            {
                if (hovered && Input.GetMouseButtonDown(button) && now >= ready[button] && now >= sharedReady)
                {
                    if (skills[button * 2 + 1] == null) Start(skills[button * 2], button);
                    else
                    {
                        pressed[button] = now;
                        thresholds[button] = design.HoldFor(button);
                        holdDurations[button] = skills[button * 2 + 1].HoldDisplayDuration(thresholds[button]);
                    }
                }
                if (pressed[button] < 0 || !Input.GetMouseButtonUp(button)) continue;
                float holding = now - pressed[button];
                int gesture = holding >= thresholds[button] ? 1 : 0;
                pressed[button] = -1;
                if (hovered) Start(skills[button * 2 + gesture], button, holding);
            }
        }
        if (health[1] > 0)
        {
            float speedScale = world.Movement(2, scenario == 1 ? 1 : 2, targets[1], TargetRadius);
            Vector2 next = SpawnTargets[1] + ScreenUp * (Mathf.Sin(now * 1.5f) * 1.10f);
            Vector2 offset = next - targets[1];
            float dist = offset.magnitude;
            if (dist > .0001f)
            {
                Vector2 heading = offset / dist;
                targets[1] += heading * Travel(targets[1], heading, Mathf.Min(dist, dt * 2f * speedScale), TargetRadius);
            }
        }
        if (scenario == 2 && allowed && now >= incomingAt)
        {
            incomingAt = now + 1.45f;
            if (pending?.ActionVisual == FormVisual.parry && castReleasedAt < 0 && now < fireAt && counter == 1f)
            {
                counter = FormAttack.ParryCounterMultiplier;
                world.Flash(null, pending, false, FormVisual.parry, hero);
                Log("成功招架");
            }
            else
            {
                float dealt = world.AdjustDamage(0, 12f, true);
                heroHealth -= dealt;
                if (heroHealth <= 0) heroHealth = heroMaximum;
                else if (dealt > 0f) world.NotifyDamaged(null, FormCombatWorld.PreviewCaster, hero, heroHealth, heroMaximum, true);
                Log("反击命中");
            }
        }
        if (pending != null && now >= fireAt) AdvanceCast();
        world.Tick(dt);
        SyncAndRender();
    }

    private Vector2 LocalPointerToStage(Vector2 local)
    {
        Rect rect = area.rect;
        float u = Mathf.Clamp01((local.x - rect.xMin) / Mathf.Max(1f, rect.width));
        float v = Mathf.Clamp01((local.y - rect.yMin) / Mathf.Max(1f, rect.height));
        if (stageCamera != null)
        {
            SyncCameraPose();
            Ray ray = stageCamera.ViewportPointToRay(new Vector3(u, v, 0f));
            if (new Plane(Vector3.forward, new Vector3(0f, 0f, -.34f)).Raycast(ray, out float hitDist))
            {
                Vector2 worldPt = ray.GetPoint(hitDist);
                Vector2 stagePt = worldPt - StageOrigin;
                return new Vector2(Mathf.Clamp(stagePt.x, .1f, Bounds.x - .1f), Mathf.Clamp(stagePt.y, .1f, Bounds.y - .1f));
            }
        }
        return new Vector2(u * Bounds.x, v * Bounds.y);
    }

    private void Start(FormAttack skill, int button, float held = 0)
    {
        if (skill == null || now < ready[button] || now < sharedReady) return;
        pending = skill;
        cast = new FormCombatWorld.Cast();
        phase = 0;
        castReleasedAt = -1;
        castTiming = world.AttackTimeScale(0);
        counter = 1f;
        chargePower = skill.ActionVisual == FormVisual.charge ? skill.ChargePower(held) : 1f;
        castAim = aim;
        castDirection = (aim - hero).normalized;
        if (castDirection == Vector2.zero) castDirection = ScreenRight;
        castPoint = hero + castDirection * Travel(hero, castDirection, Mathf.Min(skill.reach, Vector2.Distance(aim, hero)), .02f);
        UsedButtons |= 1 << button;
        if ((aim - hero).sqrMagnitude > .0001f) Face(aim - hero);
        fireAt = now + skill.windup * castTiming;
        sharedReady = now + skill.SharedLock * castTiming;
        ready[button] = now + skill.SlotLock(false) * castTiming;
        if (skill.ActionVisual == FormVisual.delayed)
            world.Flash(null, skill, false, FormVisual.delayed, castPoint, skill.shape == "circle" ? skill.reach : .38f,
                skill.windup * castTiming);
        if (skill.ActionVisual == FormVisual.parry)
            world.Flash(null, skill, false, FormVisual.parry, hero, .5f, skill.windup * castTiming);
        Log(skill.name);
    }

    private void AdvanceCast()
    {
        FormAttack skill = pending;
        bool ranged = skill.flight != null;
        bool firstFrame = castReleasedAt < 0f;
        if (firstFrame)
        {
            castReleasedAt = now;
            if (world.TryReleaseField(null, skill, castAim, castDirection, cast)) { pending = null; return; }
            if (skill.ActionVisual == FormVisual.dash && world.Movement(0, 1, hero, .28f) > 0)
            {
                Vector2 start = hero;
                hero += castDirection * Travel(hero, castDirection, skill.DashDistance, .28f);
                world.Flash(null, skill, false, FormVisual.dash, start, .45f, .18f,
                    direction: hero - start);
            }
            world.Trigger(null, skill, ranged, "release", hero, castDirection, cast: cast);
            if (skill.WorkshopUtility) { pending = null; return; }
        }
        if (ranged)
        {
            Vector2 delta = castAim - hero;
            Vector2 shotDir = delta.sqrMagnitude > .001f ? delta.normalized : castDirection;
            float maxLead = skill.aimedImpact ? Mathf.Min(.38f, delta.magnitude * .5f) : .38f;
            float lead = Travel(hero, shotDir, maxLead, .04f);
            world.Fire(null, skill, hero + shotDir * lead, castAim, shotDir, cast);
            phase++;
            if (!skill.HasBurst || phase >= skill.burstCount)
            {
                if (cast != null) { cast.AllShotsFired = true; world.FinishCast(cast); }
                pending = null;
            }
            else fireAt = now + skill.burstInterval * castTiming;
        }
        else
        {
            Vector2 swipePoint = skill.ActionVisual == FormVisual.delayed ? castPoint : hero;
            if ((firstFrame || phase > 0) && stageEffects != null)
                EmitMeleeSlash(skill, swipePoint, castDirection);
            int count = skill.MeleeStrikes;
            if (!world.Strike(null, skill, swipePoint, castDirection, skill.reach, chargePower * counter / count, cast))
            {
                if (count == 1 && now < castReleasedAt + skill.active * castTiming) return;
                Log("挥空");
            }
            if (++phase >= count)
            {
                world.FinishCast(cast);
                pending = null;
            }
            else fireAt = now + skill.active * castTiming / count;
        }
    }

    private void EmitMeleeSlash(FormAttack skill, Vector2 origin, Vector2 direction)
    {
        byte shapeBits = (byte)(skill.shape == "circle" ? 1 : skill.shape == "thrust" ? 2 : 0);
        if (meleeSwingParity) shapeBits |= 4;
        meleeSwingParity = !meleeSwingParity;
        var slashEvt = new FormVfxEvent
        {
            Id = ++previewVfxSeq,
            Channel = 0,
            Kind = FormVisual.multi,
            Facing = shapeBits,
            Target = skill.ActionVisual == FormVisual.delayed ? FormCombatWorld.NoActor : FormCombatWorld.PreviewCaster,
            Point = StageToWorld(origin),
            Direction = direction,
            Radius = skill.reach,
            Speed = skill.shape == "thrust" ? skill.radius : skill.angle,
            Started = now,
            Duration = Mathf.Max(.20f, skill.active * castTiming + .08f)
        };
        stageEffects.Show(slashEvt, now);
    }

    private void EmitLocalBlink(Vector2 stagePoint)
    {
        var evt = new FormVfxEvent
        {
            Id = ++previewVfxSeq,
            Channel = 0,
            Kind = FormVisual.blink,
            Point = StageToWorld(stagePoint),
            Direction = Vector2.zero,
            Radius = .45f,
            Started = now,
            Duration = (float)TeleportDuration
        };
        stageEffects?.Show(evt, now);
    }

    private void Face(Vector2 worldDirection)
    {
        Quaternion camRot = stageCamera != null ? stageCamera.transform.rotation
            : (Camera.main != null ? Camera.main.transform.rotation : Quaternion.identity);
        Vector2 projected = FoxAnimator.ProjectAttackDirection(worldDirection, camRot);
        if (projected.sqrMagnitude > .0001f)
            facing = (Mathf.RoundToInt(Mathf.Atan2(projected.x, -projected.y) * 4f / Mathf.PI) + 8) % 8;
    }

    private List<FormCombatWorld.Actor> Actors()
    {
        var list = new List<FormCombatWorld.Actor>(3) { new(0, 1, hero, .28f, health: heroHealth, maxHealth: heroMaximum) };
        for (int index = 0; index < targets.Length; index++)
            if (health[index] > 0)
                list.Add(new FormCombatWorld.Actor((ulong)(index + 1), scenario == 1 && index == 1 ? 1 : 2, targets[index], TargetRadius,
                    health: health[index], maxHealth: 100f));
        return list;
    }

    private bool CanStand(Vector2 point, float radius)
        => point.x >= radius && point.y >= radius && point.x <= Bounds.x - radius && point.y <= Bounds.y - radius &&
            (scenario != 3 || !ExpandedWall(radius).Contains(point));

    private static Rect ExpandedWall(float radius)
        => Rect.MinMaxRect(PreviewWall.xMin - radius, PreviewWall.yMin - radius, PreviewWall.xMax + radius, PreviewWall.yMax + radius);

    private void MoveActor(FormCombatWorld.Actor actor, Vector2 point)
    {
        if (actor.Id == 0) hero = point;
        else targets[(int)actor.Id - 1] = point;
    }

    private bool Heal(FormCombatWorld.Actor actor, float amount)
    {
        bool self = actor.Id == FormCombatWorld.PreviewCaster;
        int index = (int)actor.Id - 1;
        float previous = self ? heroHealth : health[index];
        float maximum = self ? heroMaximum : 100f;
        if (previous >= maximum) return false;
        float next = Mathf.Min(maximum, previous + amount);
        if (self) heroHealth = next;
        else health[index] = next;
        Log($"{(self ? "自己" : "友方靶")} +{next - previous:0.#} HP");
        return true;
    }

    private void SacrificeHero(FormCombatWorld.Actor actor, float fraction)
    {
        if (actor.Id != FormCombatWorld.PreviewCaster) return;
        float lost = Mathf.Max(0f, Mathf.Min(heroHealth - 1f, heroMaximum * Mathf.Clamp01(fraction)));
        if (lost <= 0f) return;
        heroHealth -= lost;
        world.NotifyDamaged(null, FormCombatWorld.PreviewCaster, hero, heroHealth, heroMaximum, false);
        Log($"血祭 −{lost:0.#} · 自己 {heroHealth:0.#} HP");
    }

    private void ApplyBacklash(NetworkFox _, bool ranged, float extra)
    {
        int button = ranged ? 1 : 0;
        ready[button] = Mathf.Max(ready[button], now) + extra;
        Log($"空招反噬 · 冷却 +{extra:0.#}s");
    }

    private bool Damage(NetworkFox owner, FormCombatWorld.Actor actor, Vector2 point, Vector2 direction,
        float amount, float push, bool direct, uint shot, bool tick)
    {
        if (actor.Id == FormCombatWorld.PreviewCaster)
        {
            heroHealth = Mathf.Max(1f, heroHealth - amount);
            if (amount > 0) Log($"误伤自己 −{amount:0.#} · 自己 {heroHealth:0.#} HP");
            return true;
        }
        int index = (int)actor.Id - 1;
        if (health[index] <= 0) return false;
        health[index] = Mathf.Max(0, health[index] - amount);
        flashed[index] = now + .14f;
        if (health[index] == 0f)
        {
            respawnAt[index] = Time.unscaledTimeAsDouble + RespawnDelay;
            if (stageEffectsRoot != null && targetDissolveFaces != null)
            {
                Color[] palette = index == 0 ? targetDissolveColorsA
                    : (scenario == 1 ? targetDissolveColorsAlly : targetDissolveColorsB);
                SpriteDeathEffect.PlayQuads(StageToWorld(targets[index]), targetDissolveFaces, palette,
                    stageEffectsRoot, (Vector3)(direction * .28f));
            }
        }
        if (push > 0) targets[index] += direction * Travel(targets[index], direction, push, TargetRadius);
        if (amount > 0) Log($"{(tick ? "持续" : direct ? "直击" : "范围")} −{amount:0.#} · 靶{index + 1} {health[index]:0.#} HP");
        return health[index] > 0;
    }

    private void RespawnTargets()
    {
        double time = Time.unscaledTimeAsDouble;
        for (int index = 0; index < targets.Length; index++)
        {
            if (health[index] > 0f || time < respawnAt[index]) continue;
            world.Forget((ulong)(index + 1));
            targets[index] = SpawnTargets[index];
            health[index] = scenario == 1 && index == 1 ? 65f : 100f;
            flashed[index] = 0f;
            EmitLocalBlink(targets[index]);
            Log($"靶{index + 1}已恢复");
        }
    }

    private void Emit(FormVfxEvent evt)
    {
        if (stageEffects != null)
        {
            FormVfxEvent worldEvt = evt;
            worldEvt.Point = StageToWorld(evt.Point);
            float spd = evt.Speed > 0f ? evt.Speed : 25f;
            stageEffects.Show(worldEvt, now, speed: spd, shotFallback: false, trailTint: null, friendlyTrap: true);
        }
        if (evt.Channel is 1 or 3) return;
        if (evt.Kind is FormVisual.blast or FormVisual.blink or FormVisual.swap or FormVisual.cripple or FormVisual.bomb or FormVisual.recall
            or FormVisual.vulnerable or FormVisual.friendlyfire ||
            evt.Kind is FormVisual.heal or FormVisual.trap && evt.Radius > 0f)
            Log(evt.Kind switch
            {
                FormVisual.blink => "瞬移",
                FormVisual.swap => "换位",
                FormVisual.heal => "范围治疗",
                FormVisual.trap => "布置陷阱",
                FormVisual.cripple => "沉重(封闪避)",
                FormVisual.bomb => "定时炸弹",
                FormVisual.recall => evt.Radius > 0f ? "时间锚点" : "时间回溯",
                FormVisual.vulnerable => "破绽印记(易伤)",
                FormVisual.friendlyfire => "友军误伤警戒",
                _ => "爆炸"
            });
    }

    private void Log(string text)
    {
        hits.Enqueue(text);
        while (hits.Count > 3) hits.Dequeue();
        UpdateReadout();
    }

    private void UpdateReadout()
    {
        string current = $"靶1 {health[0]:0.#} HP    {(scenario == 1 ? "友方靶" : "靶2")} {health[1]:0.#} HP";
        float shield = world.ShieldState(0, out _, out _);
        if (scenario is 1 or 2 || shield > 0f) current += $"\n自己 {heroHealth:0.#} HP    护盾 {shield:0.#}";
        Readout = hits.Count == 0 ? current : current + "\n" + string.Join("\n", hits.Reverse());
    }

    private float Travel(Vector2 from, Vector2 direction, float limit, float radius)
    {
        float step = limit;
        if (direction.x > 0) step = Mathf.Min(step, (Bounds.x - radius - from.x) / direction.x);
        if (direction.x < 0) step = Mathf.Min(step, (radius - from.x) / direction.x);
        if (direction.y > 0) step = Mathf.Min(step, (Bounds.y - radius - from.y) / direction.y);
        if (direction.y < 0) step = Mathf.Min(step, (radius - from.y) / direction.y);
        if (scenario == 3)
        {
            Rect wall = ExpandedWall(radius);
            float near = 0, far = step;
            if (Clip(from.x, direction.x, wall.xMin, wall.xMax, ref near, ref far) &&
                Clip(from.y, direction.y, wall.yMin, wall.yMax, ref near, ref far) && far > .0001f)
                step = Mathf.Min(step, Mathf.Max(0f, near - .001f));
        }
        return Mathf.Max(0, step);

        static bool Clip(float start, float heading, float min, float max, ref float near, ref float far)
        {
            if (Mathf.Abs(heading) < .00001f) return start > min && start < max;
            float enter = (min - start) / heading, leave = (max - start) / heading;
            near = Mathf.Max(near, Mathf.Min(enter, leave));
            far = Mathf.Min(far, Mathf.Max(enter, leave));
            return near <= far;
        }
    }

    private bool Clear(Vector2 from, Vector2 to)
    {
        Vector2 offset = to - from;
        return Travel(from, offset.normalized, offset.magnitude, 0) + .003f >= offset.magnitude;
    }

    private static Vector2 StageToWorld(Vector2 local) => StageOrigin + local;

    private (Transform Follow, NetworkFox Player) ResolveStageActor(ulong id)
    {
        if (id == FormCombatWorld.PreviewCaster) return (heroAnchor, null);
        if (id == 1) return (targetAnchors[0], null);
        if (id == 2) return (targetAnchors[1], null);
        return (null, null);
    }

    private void BuildRealStage()
    {
        stageRoot = new GameObject("白盒试打真实舞台");
        renderTexture = new RenderTexture(RenderWidth, RenderHeight, 16, RenderTextureFormat.ARGB32)
        {
            name = "白盒试打渲染图",
            antiAliasing = 2,
            filterMode = FilterMode.Bilinear
        };

        var camObj = new GameObject("白盒试打摄像机", typeof(Camera));
        camObj.transform.SetParent(stageRoot.transform, false);
        stageCamera = camObj.GetComponent<Camera>();
        stageCamera.orthographic = true;
        stageCamera.orthographicSize = 3.25f;
        stageCamera.clearFlags = CameraClearFlags.SolidColor;
        stageCamera.backgroundColor = StageBackdrop;
        stageCamera.nearClipPlane = .1f;
        stageCamera.farClipPlane = 100f;
        stageCamera.targetTexture = renderTexture;
        stageCamera.aspect = (float)RenderWidth / RenderHeight;
        stageCamera.enabled = false;
        SyncCameraPose();

        spriteMat = new Material(Shader.Find("Sprites/Default")) { mainTexture = Texture2D.whiteTexture };
        Shader coverShader = Resources.Load<Shader>("ArenaCoverDepth");
        coverMat = coverShader != null && coverShader.isSupported ? new Material(coverShader) : spriteMat;
        Shader hitShader = Resources.Load<Shader>("TrialHitFlash");
        flashMat = hitShader != null ? new Material(hitShader) { mainTexture = Texture2D.whiteTexture } : spriteMat;

        BuildFloorGrid();

        Texture2D white = Texture2D.whiteTexture;
        solidSprite = Sprite.Create(white, new Rect(0, 0, white.width, white.height), Vector2.one * .5f, white.width,
            0, SpriteMeshType.FullRect);

        // Hero anchor + real sprite + real ground shadow + hold-charge bar
        var heroObj = new GameObject("试打主角");
        heroObj.transform.SetParent(stageRoot.transform, false);
        heroAnchor = heroObj.transform;

        var artObj = new GameObject("主角图像", typeof(SpriteRenderer));
        artObj.transform.SetParent(heroAnchor, false);
        heroArt = artObj.GetComponent<SpriteRenderer>();
        heroArt.sortingOrder = 5;
        heroShadow = new GroundShadow(heroAnchor, heroArt, whitebox.ShadowDiameter);

        chargeBack = CreateBar(heroAnchor, "蓄力底条", 9, ChargeBackColor);
        chargeFill = CreateBar(heroAnchor, "蓄力进度", 10, ChargeFillColor);
        chargeMark = CreateBar(heroAnchor, "蓄力阈值", 11, Color.white);
        chargeBack.enabled = chargeFill.enabled = chargeMark.enabled = false;

        // Real 3D isometric target cubes + shadows + overhead health bars
        Rect targetFootprint = new(-TargetSide * .5f, -TargetSide * .5f, TargetSide, TargetSide);
        targetMeshA = BuildCubeMesh("敌方靶1立方体", targetFootprint, TargetHeight, EnemyTopA, EnemyWestA, EnemySouthA);
        targetMeshB = BuildCubeMesh("敌方靶2立方体", targetFootprint, TargetHeight, EnemyTopB, EnemyWestB, EnemySouthB);
        targetMeshAlly = BuildCubeMesh("友方靶立方体", targetFootprint, TargetHeight, AllyTop, AllyWest, AllySouth);
        BuildDissolveQuads(targetFootprint, TargetHeight);

        var shadowGeo = new MapGeometry();
        shadowGeo.PrismShadow(targetFootprint, TargetHeight, .26f);
        targetShadowMesh = shadowGeo.Build("靶子阴影网格");

        for (int i = 0; i < targets.Length; i++)
        {
            var anchorObj = new GameObject($"试打靶{i + 1}");
            anchorObj.transform.SetParent(stageRoot.transform, false);
            targetAnchors[i] = anchorObj.transform;

            var shadowObj = new GameObject("靶子阴影", typeof(MeshFilter), typeof(MeshRenderer));
            shadowObj.transform.SetParent(targetAnchors[i], false);
            shadowObj.GetComponent<MeshFilter>().sharedMesh = targetShadowMesh;
            var sRenderer = shadowObj.GetComponent<MeshRenderer>();
            sRenderer.sharedMaterial = spriteMat;
            sRenderer.sortingOrder = 1;
            targetShadows[i] = sRenderer;

            var bodyObj = new GameObject("靶子模型", typeof(MeshFilter), typeof(MeshRenderer));
            bodyObj.transform.SetParent(targetAnchors[i], false);
            bodyObj.GetComponent<MeshFilter>().sharedMesh = i == 0 ? targetMeshA : targetMeshB;
            var bRenderer = bodyObj.GetComponent<MeshRenderer>();
            bRenderer.sharedMaterial = coverMat;
            bRenderer.sortingOrder = 4;
            targetBodies[i] = bRenderer;

            targetBarBacks[i] = CreateBar(targetAnchors[i], "靶子血条底", 9, BarInk);
            targetBarFills[i] = CreateBar(targetAnchors[i], "靶子血条", 10, EnemyBarRed);
        }

        // Scenario 3 real 3D isometric obstacle pillar
        pillarObject = new GameObject("障碍石柱");
        pillarObject.transform.SetParent(stageRoot.transform, false);
        Rect pillarLocal = new(-PreviewWall.width * .5f, -PreviewWall.height * .5f, PreviewWall.width, PreviewWall.height);
        pillarMesh = BuildCubeMesh("障碍柱网格", pillarLocal, PillarHeight, PillarTop, PillarWest, PillarSouth);
        var pShadowGeo = new MapGeometry();
        pShadowGeo.PrismShadow(pillarLocal, PillarHeight, .28f);
        pillarShadowMesh = pShadowGeo.Build("障碍柱阴影网格");

        var pShadowObj = new GameObject("柱体阴影", typeof(MeshFilter), typeof(MeshRenderer));
        pShadowObj.transform.SetParent(pillarObject.transform, false);
        pShadowObj.GetComponent<MeshFilter>().sharedMesh = pillarShadowMesh;
        var pShadowRend = pShadowObj.GetComponent<MeshRenderer>();
        pShadowRend.sharedMaterial = spriteMat;
        pShadowRend.sortingOrder = 1;

        var pBodyObj = new GameObject("柱体模型", typeof(MeshFilter), typeof(MeshRenderer));
        pBodyObj.transform.SetParent(pillarObject.transform, false);
        pBodyObj.GetComponent<MeshFilter>().sharedMesh = pillarMesh;
        var pBodyRend = pBodyObj.GetComponent<MeshRenderer>();
        pBodyRend.sharedMaterial = coverMat;
        pBodyRend.sortingOrder = 4;
        pillarObject.transform.position = StageToWorld(PreviewWall.center);
        pillarObject.SetActive(false);

        // Real game FormEffectsView in preview mode!
        stageEffectsRoot = new GameObject("白盒试打特效层").transform;
        stageEffectsRoot.SetParent(stageRoot.transform, false);
        stageEffects = new FormEffectsView(stageEffectsRoot, ResolveStageActor, previewMode: true);
    }

    private void BuildFloorGrid()
    {
        const float halfExtent = 10f;
        const float lineWidth = .035f;
        var geo = new MapGeometry();
        float z = .02f;
        Vector2 c = StageToWorld(StageCenter);
        for (int i = -10; i <= 10; i++)
        {
            float x = c.x + i;
            geo.Tile(new Rect(x - lineWidth * .5f, c.y - halfExtent, lineWidth, halfExtent * 2f), z, StageGridColor);
            float y = c.y + i;
            geo.Tile(new Rect(c.x - halfExtent, y - lineWidth * .5f, halfExtent * 2f, lineWidth), z, StageGridColor);
        }
        gridMesh = geo.Build("试打地面网格");
        var gridObj = new GameObject("试打地面网格", typeof(MeshFilter), typeof(MeshRenderer));
        gridObj.transform.SetParent(stageRoot.transform, false);
        gridObj.GetComponent<MeshFilter>().sharedMesh = gridMesh;
        var rend = gridObj.GetComponent<MeshRenderer>();
        rend.sharedMaterial = spriteMat;
        rend.sortingOrder = -2;
    }

    private void SyncCameraPose()
    {
        if (stageCamera == null) return;
        Quaternion rot = Camera.main != null
            ? Camera.main.transform.rotation
            : Quaternion.Euler(-45f, 0f, -45f);
        stageCamera.transform.rotation = rot;
        Vector3 focus = StageToWorld(StageCenter);
        stageCamera.transform.position = focus - stageCamera.transform.forward * 30f;
    }

    private void SyncAndRender()
    {
        if (!graphicsEnabled || stageCamera == null) return;
        SyncCameraPose();
        Quaternion camRot = stageCamera.transform.rotation;

        // Hero position, animation frame, and real ground shadow
        heroAnchor.position = StageToWorld(hero);
        double time = Time.unscaledTimeAsDouble;
        float morphAge = (float)(time - morphAt);
        bool reveal = generated != null && morphAge >= .16f;
        FormAtlas atlas = reveal ? generated : whitebox;
        Sprite frame = atlas.Frame(facing, walking, time);
        bool flip = atlas.FlipForDirection(facing);
        heroArt.sprite = frame;
        heroArt.flipX = flip;
        Color heroTint = transforming
            ? Color.Lerp(Color.white, new Color(.78f, .94f, 1f, 1f), (Mathf.Sin((float)time * 7f) + 1f) * .5f)
            : Color.white;
        heroTint.a = reveal ? Mathf.SmoothStep(.55f, 1f, (morphAge - .16f) / .24f) : 1f;
        heroArt.color = heroTint;
        heroArt.transform.localPosition = Vector3.back * .02f;
        heroArt.transform.rotation = camRot;
        heroArt.transform.localScale = Vector3.one * (reveal ? .95f : 1f);
        heroShadow?.SetDiameter(atlas.ShadowDiameter);
        heroShadow?.SetFrame(frame, flip, false);
        heroShadow?.SetVisible(true);

        // Hold-charge bar
        int heldButton = pressed[0] >= 0f ? 0 : pressed[1] >= 0f ? 1 : -1;
        bool charging = heldButton >= 0;
        chargeBack.enabled = chargeFill.enabled = chargeMark.enabled = charging;
        if (charging)
        {
            float held = Mathf.Clamp01((now - pressed[heldButton]) / holdDurations[heldButton]);
            const float barW = 1.05f, barH = .10f, barY = -.42f;
            SetWorldBar(chargeBack, camRot, 0f, barY, barW + .05f, barH + .04f);
            SetWorldBar(chargeFill, camRot, (held - 1f) * (barW * .5f), barY, Mathf.Max(.01f, barW * held), barH);
            chargeFill.color = held >= 1f ? ChargeFullColor : ChargeFillColor;
            float threshold = thresholds[heldButton] / holdDurations[heldButton];
            chargeMark.enabled = threshold < .99f;
            if (chargeMark.enabled)
                SetWorldBar(chargeMark, camRot, (threshold - .5f) * barW, barY, .035f, barH + .04f);
        }

        // Real 3D cube targets + hit flash + overhead health bars
        for (int i = 0; i < targets.Length; i++)
        {
            bool alive = health[i] > 0f;
            targetAnchors[i].position = StageToWorld(targets[i]);
            targetBodies[i].enabled = targetShadows[i].enabled = targetBarBacks[i].enabled = targetBarFills[i].enabled = alive;
            if (!alive) continue;
            if (i == 1)
                targetBodies[i].GetComponent<MeshFilter>().sharedMesh = scenario == 1 ? targetMeshAlly : targetMeshB;
            targetBodies[i].sharedMaterial = flashed[i] > now ? flashMat : coverMat;

            float hp = Mathf.Clamp01(health[i] / 100f);
            const float barW = .98f, barH = .095f, barY = 1.02f;
            SetWorldBar(targetBarBacks[i], camRot, 0f, barY, barW + .05f, barH + .04f);
            SetWorldBar(targetBarFills[i], camRot, (hp - 1f) * (barW * .5f), barY, Mathf.Max(.01f, barW * hp), barH);
            targetBarFills[i].color = scenario == 1 && i == 1 ? AllyBarGreen : EnemyBarRed;
        }

        // Scenario 3 stone pillar
        if (pillarObject != null)
            pillarObject.SetActive(scenario == 3);

        // Tick real FormEffectsView and render to RenderTexture
        stageEffects?.Tick(now);
        stageCamera.Render();
    }

    private SpriteRenderer CreateBar(Transform parent, string name, int order, Color color)
    {
        var r = new GameObject(name, typeof(SpriteRenderer)).GetComponent<SpriteRenderer>();
        r.transform.SetParent(parent, false);
        r.sprite = solidSprite;
        r.color = color;
        r.sortingOrder = order;
        return r;
    }

    private static void SetWorldBar(SpriteRenderer bar, Quaternion camRot, float x, float y, float w, float h)
    {
        Vector3 right = camRot * Vector3.right;
        Vector3 up = camRot * Vector3.up;
        Vector3 forward = camRot * Vector3.forward;
        bar.transform.localPosition = right * x + up * y - forward * .22f;
        bar.transform.rotation = camRot;
        bar.transform.localScale = new Vector3(w, h, 1f);
    }

    private static Mesh BuildCubeMesh(string name, Rect footprint, float height, Color top, Color west, Color south)
    {
        var geo = new MapGeometry();
        geo.Prism(footprint, 0f, height, top, west, south);
        return geo.Build(name);
    }

    private void BuildDissolveQuads(Rect area, float height)
    {
        float x = area.xMin, y = area.yMin, r = area.xMax, f = area.yMax;
        targetDissolveFaces = new Vector3[]
        {
            new(x, y, 0f), new(x, f, 0f), new(x, f, -height), new(x, y, -height),
            new(r, y, 0f), new(x, y, 0f), new(x, y, -height), new(r, y, -height),
            new(x, y, -height), new(r, y, -height), new(r, f, -height), new(x, f, -height)
        };
        targetDissolveColorsA = MakeQuadColors(EnemyWestA, EnemySouthA, EnemyTopA);
        targetDissolveColorsB = MakeQuadColors(EnemyWestB, EnemySouthB, EnemyTopB);
        targetDissolveColorsAlly = MakeQuadColors(AllyWest, AllySouth, AllyTop);

        static Color[] MakeQuadColors(Color west, Color south, Color top) => new[]
        {
            west, west, west, west,
            south, south, south, south,
            top, top, top, top
        };
    }

    public void Dispose()
    {
        stageEffects?.Dispose();
        stageEffects = null;
        heroShadow?.Dispose();
        heroShadow = null;
        if (renderTexture != null)
        {
            if (stageCamera != null) stageCamera.targetTexture = null;
            renderTexture.Release();
            Object.Destroy(renderTexture);
            renderTexture = null;
        }
        if (stageRoot != null) Object.Destroy(stageRoot);
        if (targetMeshA != null) Object.Destroy(targetMeshA);
        if (targetMeshB != null) Object.Destroy(targetMeshB);
        if (targetMeshAlly != null) Object.Destroy(targetMeshAlly);
        if (targetShadowMesh != null) Object.Destroy(targetShadowMesh);
        if (pillarMesh != null) Object.Destroy(pillarMesh);
        if (pillarShadowMesh != null) Object.Destroy(pillarShadowMesh);
        if (gridMesh != null) Object.Destroy(gridMesh);
        if (solidSprite != null) Object.Destroy(solidSprite);
        if (coverMat != null && coverMat != spriteMat) Object.Destroy(coverMat);
        if (flashMat != null && flashMat != spriteMat) Object.Destroy(flashMat);
        if (spriteMat != null) Object.Destroy(spriteMat);
        whitebox.Dispose();
        generated?.Dispose();
    }
}
