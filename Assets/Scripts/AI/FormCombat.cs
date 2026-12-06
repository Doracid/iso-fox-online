using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

[Serializable]
internal sealed class FormCombat
{
    public int version;
    public string role, style;
    public float health, move;
    public FormAttack melee;
    public TdCardData tdCard;
    internal bool IsTdCard => version == 5 && tdCard != null;

    internal float MaxHealth => version >= 3 ? health : MatchArena.FullHealth;
    internal float MoveMultiplier => version >= 3 ? move : 1f;
    internal int DodgeCount =>
#if !COMBAT_SIMULATION
        version == 4 && workshop != null ? workshop.DodgeCount :
#endif
        WorkshopDesign.DefaultDodgeCount;
    internal float DodgeCooldown =>
#if !COMBAT_SIMULATION
        version == 4 && workshop != null ? workshop.DodgeCooldown :
#endif
        WorkshopDesign.DefaultDodgeCooldown;
    internal string Tags => version == 3 ? $"{FormCombatBalance.Rules.Label(role, false)} · {FormCombatBalance.Rules.Label(style, true)}" : "";
    public FormAttack ranged;
#if !COMBAT_SIMULATION
    public WorkshopDesign workshop;
    public bool workshopWhitebox;
    public FormAttack workshopMeleeArt, workshopRangedArt;
    internal FormAttack[] WorkshopSkills { get; private set; }
    internal FormMechanic[] WorkshopPassives { get; private set; }
    internal double? DefaultSkillPoints { get; private set; }
    internal double? SkillPointsFor(int limit) => DefaultSkillPoints.HasValue || workshop != null
        ? CurrentBudget(limit).Spent : null;
    private WorkshopBudget.Result workshopBudget;
    private int workshopBudgetVersion;

    private WorkshopBudget.Result CurrentBudget(int limit)
    {
        if (workshopBudgetVersion != WorkshopBalanceTuning.Version)
        {
            if (version == 4 && workshop != null && WorkshopSkills != null)
                workshopBudget = WorkshopBudget.Evaluate(workshop, WorkshopSkills, WorkshopPassives);
            else if (DefaultSkillPoints.HasValue)
                EvaluateLegacyBudget();
            workshopBudgetVersion = WorkshopBalanceTuning.Version;
        }
        return workshopBudget.ForLimit(limit);
    }

    internal string WorkshopCompetitiveIssue(int limit, bool showPointOverage = false)
    {
        WorkshopBudget.Result roomBudget = CurrentBudget(limit);
        if (!double.IsFinite(roomBudget.Spent)) return "角色技能点无法完整评估，请复制到魔女小屋后重新保存。";
        double overage = roomBudget.Spent - limit;
        if (showPointOverage && overage > 0d)
        {
            string amount = overage.ToString(overage <= 1000000d ? "0.0" : "0.0e+0",
                System.Globalization.CultureInfo.InvariantCulture);
            return $"技能点超出 {amount} 点";
        }
        return roomBudget.Issue(limit);
    }

    private void EvaluateLegacyBudget()
    {
        // Evaluate the actual loaded attacks; graph conversion may clamp or drop legacy effects.
        var design = new WorkshopDesign { health = MaxHealth, move = MoveMultiplier };
        var skills = new FormAttack[WorkshopDesign.Bindings.Length];
        if (melee?.enabled == true) skills[melee.ActionVisual == FormVisual.charge ? 1 : 0] = melee;
        if (ranged?.enabled == true) skills[ranged.ActionVisual == FormVisual.charge ? 3 : 2] = ranged;
        workshopBudget = WorkshopBudget.Evaluate(design, skills);
        workshopBudgetVersion = WorkshopBalanceTuning.Version;
        DefaultSkillPoints = workshopBudget.Spent;
    }
    internal FormAttack VisualAttack(bool isRanged) => version == 4
        ? (isRanged ? workshopRangedArt : workshopMeleeArt)
        : (isRanged ? ranged : melee);
#endif

    private static FormCombat originalFox;
    internal static FormCombat OriginalFox => originalFox ??= CreateOriginalFox();

    private static FormCombat CreateOriginalFox()
    {
        var combat = new FormCombat
        {
            melee = new FormAttack
            {
                enabled = true,
                name = "爪击",
                shape = "sector",
                damage = FormCombatBalance.Rules.foxDamage,
                reach = 1.6f,
                angle = 94f,
                knockback = .55f,
                windup = FormCombatBalance.Rules.foxWindup,
                active = FormCombatBalance.Rules.foxActive,
                recovery = FormCombatBalance.Rules.foxRecovery,
                cooldown = FormCombatBalance.Rules.foxCooldown,
                effects = Array.Empty<FormMechanic>()
            },
            ranged = new FormAttack { enabled = false }
        };
#if !COMBAT_SIMULATION
        combat.ApplyDefaultBalance("Fox");
#endif
        return combat;
    }

#if !COMBAT_SIMULATION
    internal void ApplyDefaultBalance(string asset)
    {
        switch (asset)
        {
            case "Fox":
                version = 3;
                role = "fighter";
                style = "balanced";
                (health, move) = (298f, 1.10f);
                (melee.damage, melee.reach, melee.angle) = (29f, 2.16f, 105f);
                (melee.windup, melee.active, melee.recovery, melee.cooldown) = (.10f, .10f, .16f, .50f);
                break;
            case "Celadon":
                (health, move) = (235f, .94f);
                (melee.damage, melee.reach, melee.knockback) = (20f, 1.75f, .35f);
                (melee.windup, melee.recovery, melee.cooldown) = (.19f, .22f, 1.40f);
                (melee.effects[0].duration, melee.effects[0].strength) = (1.30f, 18f);
                (ranged.damage, ranged.speed, ranged.radius, ranged.distance) = (20f, 26f, .22f, 15f);
                (ranged.windup, ranged.recovery, ranged.cooldown) = (.16f, .22f, 1.50f);
                ranged.limitedRange = true;
                ranged.effects[0].radius = 1.42f;
                break;
            case "Firefly":
                (health, move) = (214f, 1.04f);
                (melee.damage, melee.reach, melee.knockback, melee.cooldown) = (17f, 1.55f, .56f, .70f);
                (ranged.damage, ranged.speed, ranged.radius, ranged.distance) = (19f, 27f, .20f, 16f);
                (ranged.windup, ranged.recovery, ranged.cooldown) = (.11f, .16f, .68f);
                ranged.limitedRange = true;
                ranged.effects[0].damage = 4f;
                break;
            case "RockDrum":
                (health, move) = (197f, .98f);
                (melee.damage, melee.reach, melee.knockback) = (49f, 2f, .40f);
                (melee.windup, melee.active, melee.recovery, melee.cooldown) = (.19f, .12f, .24f, 1.05f);
                (ranged.windup, ranged.recovery, ranged.cooldown) = (.24f, .26f, 2.80f);
                (ranged.effects[0].damage, ranged.effects[0].radius, ranged.effects[0].duration) = (20f, 1.50f, .60f);
                break;
            case "WheelMouse":
                (health, move) = (187f, 1.18f);
                (melee.damage, melee.reach) = (20f, 1.45f);
                (melee.windup, melee.recovery, melee.cooldown) = (.10f, .17f, .67f);
                (ranged.damage, ranged.speed, ranged.radius, ranged.distance) = (19f, 26f, .21f, 8f);
                (ranged.windup, ranged.recovery, ranged.cooldown) = (.13f, .19f, .97f);
                break;
            default:
                return;
        }

        EvaluateLegacyBudget();
    }
#endif

    internal static FormCombat Read(byte[] png)
    {
        FormCombat result = null;
        for (int pos = 8; pos <= png.Length - 12;)
        {
            int size = FormAtlas.PngDimension(png, pos);
            if (size < 0 || size > png.Length - pos - 12)
                throw new InvalidDataException("PNG 数据块长度无效。");
            int tag = FormAtlas.PngDimension(png, pos + 4);
            if (tag == 0x66634D62) // Private ancillary PNG chunk fcMb.
            {
                if (result != null || size == 0)
                    throw new InvalidDataException("战斗配置重复或为空。");
                string json = Encoding.UTF8.GetString(png, pos + 8, size);
#if COMBAT_SIMULATION
                result = System.Text.Json.JsonSerializer.Deserialize<FormCombat>(json, new System.Text.Json.JsonSerializerOptions { IncludeFields = true });
#else
                result = JsonUtility.FromJson<FormCombat>(json);
#endif
                if (result == null || result.version is not (1 or 2 or 3 or 4 or 5) || result.melee == null || result.ranged == null
                    || result.version == 5 && (result.tdCard?.basicAttack == null || result.tdCard.ultimate == null))
                    throw new InvalidDataException("形态战斗配置版本或技能槽无效。");
            }
            pos += size + 12;
            if (tag == 0x49454E44 && size == 0 && pos == png.Length)
            {
#if !COMBAT_SIMULATION
                result?.workshop?.UpgradeDraft();
#endif
                return result;
            }
        }
        throw new InvalidDataException("形态图片不完整。");
    }

    internal void Load(FormAtlas form)
    {
        if (version == 5)
        {
            if (form != null && !form.IsFoxSheet || !FormMechanic.Within(health, .001f, float.MaxValue)
                || !FormMechanic.Within(move, 0, float.MaxValue))
                throw new InvalidDataException("塔防形态基础数据无效。");
            tdCard.Validate();
            try
            {
                tdCard.basicAttack.ResolveAttack(form);
                if (tdCard.ultimate.ultimateType == "instant") tdCard.ultimate.instantAttack.ResolveAttack(form);
            }
            catch { Release(); throw; }
            return;
        }
        if (!form.IsFoxSheet)
            throw new InvalidDataException("战斗形态需要五个源朝向。");
#if !COMBAT_SIMULATION
        if (version == 4)
        {
            if (workshop?.ValidName != true) throw new InvalidDataException("工坊角色名称无效。");
            workshop.UpgradeDraft();
            WorkshopSkills = workshop.Resolve(out string issue, out FormMechanic[] passives);
            WorkshopPassives = passives;
            if (issue != null) throw new InvalidDataException(issue);
            workshopBudget = WorkshopBudget.Evaluate(workshop, WorkshopSkills, WorkshopPassives);
            workshopBudgetVersion = WorkshopBalanceTuning.Version;
            melee = new FormAttack();
            ranged = new FormAttack();
            workshopMeleeArt?.Load(form, false, 3);
            workshopRangedArt?.Load(form, true, 3);
            foreach (FormAttack skill in WorkshopSkills)
                skill?.AttachWorkshopArtwork(VisualAttack(skill.flight != null));
            health = workshop.health;
            move = workshop.move;
            return;
        }
#endif
        if (version == 3 && (!FormCombatBalance.Rules.HasTag(role, false)
            || !FormCombatBalance.Rules.HasTag(style, true)
            || !FormMechanic.Within(health, .001f, float.MaxValue) || !FormMechanic.Within(move, 0f, float.MaxValue)))
            throw new InvalidDataException("角色标签或基础数值无效。");
        melee.Load(form, false, version);
        ranged.Load(form, true, version);
        if (version < 3)
        {
            FormCombatBalance.Rules.Apply(melee, false);
            FormCombatBalance.Rules.Apply(ranged, true);
        }
#if !COMBAT_SIMULATION
        EvaluateLegacyBudget();
#endif
    }

    internal void Release()
    {
        if (IsTdCard)
        {
            tdCard.basicAttack?.Release();
            tdCard.ultimate?.instantAttack?.Release();
            return;
        }
        melee?.Release();
        ranged?.Release();
#if !COMBAT_SIMULATION
        if (WorkshopSkills != null)
            foreach (var skill in WorkshopSkills) skill?.Release();
        workshopMeleeArt?.Release();
        workshopRangedArt?.Release();
#endif
    }
}

[Serializable]
internal sealed class FormCombatBalance
{
    public float foxDamage, foxWindup, foxActive, foxRecovery, foxCooldown;
    public float[] meleeWindup, rangedWindup, active, recovery, meleeCycle, rangedCycle, projectileSpeed;

    [Serializable]
    public sealed class Tag
    {
        public string id, label;
    }

    [Serializable]
    public sealed class RangedBurstLimits
    {
        public int[] count;
        public float[] interval;
    }

    public Tag[] roles, styles;
    public float[] dashDistance;
    public RangedBurstLimits rangedBurst;
    internal bool HasTag(string id, bool fightingStyle) => Array.Exists(fightingStyle ? styles : roles, t => t.id == id);
    internal string Label(string id, bool fightingStyle) => Array.Find(fightingStyle ? styles : roles, t => t.id == id)?.label ?? "";

    private static FormCombatBalance rules;
#if COMBAT_SIMULATION
    internal static void SetSimulationRules(FormCombatBalance value) => rules = value;
#endif
    internal static FormCombatBalance Rules => rules ??= JsonUtility.FromJson<FormCombatBalance>(
        Resources.Load<TextAsset>("FormCombatBalance").text);
    internal float FoxDps => foxDamage / Mathf.Max(foxCooldown, foxWindup + foxActive + foxRecovery);

    private static float Clamp(float value, float[] limits) => Mathf.Clamp(value, limits[0], limits[1]);
    internal float BalancedCycle(float cooldown, bool ranged) => Clamp(cooldown, ranged ? rangedCycle : meleeCycle);
    internal float BalancedSpeed(float speed) => Clamp(speed, projectileSpeed);

    internal void Apply(FormAttack skill, bool ranged)
    {
        if (!skill.enabled)
            return;

        skill.windup = Clamp(skill.windup, ranged ? rangedWindup : meleeWindup);
        skill.active = Clamp(skill.active, active);
        skill.recovery = Clamp(skill.recovery, recovery);
        skill.cooldown = Mathf.Max(skill.Duration, BalancedCycle(skill.cooldown, ranged));
        skill.damage = FoxDps * skill.cooldown;
        if (ranged)
            skill.speed = BalancedSpeed(skill.speed);
    }
}

[Serializable]
internal sealed class FormAttack
{
    private const int EffectColumn = 5;
    private static readonly Regex ExplosionArtwork = new(
        @"爆炸|爆破|引爆|爆裂|炸开|炸裂|电爆|雷爆|爆燃|\b(?:explosions?|explodes?|explosive)\b", RegexOptions.IgnoreCase);
    private static readonly Regex ExplosionArtworkNegated = new(
        @"(?:非|不|无|不含|不要|不用|禁止|避免|没有)[^，,。；;：:\s]{0,3}$|(?:non-|no\s+|without\s+)$", RegexOptions.IgnoreCase);
    public bool enabled, pierce, limitedRange;
    public string name, motion, origin, effect, shape, sheet;
    public float windup, active, recovery, cooldown, damage, knockback, reach, angle, speed, radius, distance;
    public int eventFrame;
    public Vector2[] anchors;
    public string action, flight, artKind, artSheet, placement;
    public FormMechanic[] effects;
    public int strikes, burstCount;
    public float burstInterval, dashDistance;
    public bool aimedImpact, fieldOnly, fieldAtAim;
    public bool tracking;
    public string trackingTarget;
    public float trackingTurnSpeed;
    internal bool TracksSelf => tracking && trackingTarget == "self";
    internal bool TracksTargets => !TracksSelf && (tracking || FlightVisual == FormVisual.homing);
    internal bool TracksAllies => trackingTarget == "ally" || string.IsNullOrEmpty(trackingTarget)
        && effects != null && Array.Exists(effects, e => e != null && e.IsAllyShield);
    internal float TrackingTurnSpeed => trackingTurnSpeed == 0f ? (TracksAllies ? 720f : 120f) : trackingTurnSpeed;
    internal bool IsTrackedHeal(FormMechanic e) => TdAttack && TracksTargets && TracksAllies && e.kind == "heal"
        && e.trigger is "hit" or "ally" or "release";
    private bool HitsAlly(FormMechanic e) => e.HitsAlly || IsTrackedHeal(e);
    internal bool HasAllyEffects { get; private set; }
    internal bool WorkshopUtility { get; set; }
    internal int WorkshopNodeId { get; set; }
    internal bool Modern { get; private set; }
    internal bool TdAttack { get; set; }
    // Per-cast parameters may outlive the buff that created the projectile.
    // Artwork remains owned by the deck's resolved attack for the match.
    internal FormAttack TdCastVariant(float rangeBonus, FormMechanic[] additional)
    {
        var copy = (FormAttack)MemberwiseClone();
        copy.reach += rangeBonus;
        copy.distance += rangeBonus;
        if (additional != null && additional.Length > 0)
        {
            var combined = new System.Collections.Generic.List<FormMechanic>(effects);
            foreach (var effect in additional)
                if (effect.trigger != "release") combined.Add(effect);
            copy.effects = combined.ToArray();
            copy.HasAllyEffects = Array.Exists(copy.effects, copy.HitsAlly);
        }
        copy.sprites = null;
        copy.texture = null;
        copy.overlayTexture = null;
        copy.ownedOverlay = null;
        copy.artworkSource = this;
        Retain();
        copy.references = 1;
        return copy;
    }
    internal void PrepareWorkshop(bool? validateRanged = null)
    {
        if (validateRanged.HasValue) ValidateMechanics(validateRanged.Value);
        Modern = true;
        HasAllyEffects = Array.Exists(effects, HitsAlly);
        references = 1;
    }
    private FormAttack artworkSource;
    internal bool HasArtwork => sprites != null || artworkSource?.HasArtwork == true;
    internal void AttachWorkshopArtwork(FormAttack source)
    {
        if (source?.HasArtwork != true) return;
        artworkSource = source;
        source.Retain();
        eventFrame = source.eventFrame;
    }
    private Sprite[] ownedOverlay;
    internal Sprite[] Overlay => ownedOverlay ?? (TdAttack ? artworkSource?.Overlay : null);
    internal Color? ProjectileTint { get; private set; }
    private Texture2D overlayTexture;

    internal bool HasExplosionArtwork
    {
        get
        {
            if (string.IsNullOrEmpty(effect)) return false;
            foreach (Match match in ExplosionArtwork.Matches(effect))
                if (!ExplosionArtworkNegated.IsMatch(effect.Substring(0, match.Index)))
                    return true;
            return false;
        }
    }
    internal FormVisual ActionVisual => FormVisuals.Kind(action);
    internal FormVisual FlightVisual => FormVisuals.Kind(flight);
    internal bool GroundedMelee => Modern && (placement == "ground"
        || string.IsNullOrEmpty(placement) && (shape == "circle" || IsGroundContact(origin)));
    internal bool FixedMeleeOrigin => GroundedMelee || Modern && ActionVisual == FormVisual.delayed;
    internal bool GroundAtlas => GroundedMelee && placement == "ground";

    private static bool IsGroundContact(string text) => text != null
        && (text.Contains("壶底") || text.Contains("地面") || text.Contains("落点") || text.Contains("脚底")
            || text.Contains("足底") || text.Contains("着地") || text.Contains("落地"));
    private Texture2D texture;
    private Sprite[] sprites;
    private int references;

    internal bool HasBurst => burstCount >= 2;
    internal int FriendlyFireCount
    {
        get
        {
            int count = 0;
            foreach (FormMechanic effect in effects ?? Array.Empty<FormMechanic>())
                if (effect?.Visual == FormVisual.friendlyfire) count++;
            return count;
        }
    }
    internal bool FriendlyFire => FriendlyFireCount > 0;
    internal float BurstSpan => HasBurst ? (burstCount - 1) * burstInterval : 0f;
    internal float Duration => windup + active + recovery + BurstSpan;
    internal float Cycle => Mathf.Max(cooldown, Duration);
    internal float DashDistance => dashDistance == 0f ? FormCombatBalance.Rules.dashDistance[1] : dashDistance;
    internal const float DashMovementTime = .10f;
    internal const float DashLock = .12f;
    internal const float FullChargeTime = 1.2f;
    internal const float ParryCounterMultiplier = 1.25f;
    internal float DashTime => ActionVisual == FormVisual.dash ? DashLock : 0f;
    internal float SharedLock => Modern ? Duration + DashTime : Cycle;
    internal float SlotLock(bool ranged) => Cycle + (ranged ? 0f : DashTime);
    internal int MeleeStrikes => ActionVisual == FormVisual.multi ? strikes : 1;
    internal float ChargePower(float seconds) => Mathf.Lerp(.42f, 1f, Mathf.Clamp01(seconds / FullChargeTime));
    internal float HoldDisplayDuration(float threshold)
        => ActionVisual == FormVisual.charge ? Mathf.Max(FullChargeTime, threshold) : threshold;
    internal static int Row(int facing) => facing > 4 ? 8 - facing : facing;
    internal Sprite Frame(int facing, int frame) => artworkSource != null
        ? artworkSource.Frame(facing, frame) : sprites[Row(facing) * 6 + frame];
    internal Sprite EffectFrame(int facing) => Frame(facing, EffectColumn);

    internal (float HitReach, float EffectReach, float Lead) MeleePlacement(Vector2 projectedDirection)
    {
        if (shape == "circle")
            return (reach, reach, 0f);

        float projectedLength = Mathf.Max(.5f, projectedDirection.magnitude);
        float vertical = projectedDirection.y / projectedLength;
        float verticalShare = vertical * vertical;
        if (this == FormCombat.OriginalFox.melee)
            return (reach, reach, 0f);
        float hitReach = Modern ? reach : reach * (1f + .25f * verticalShare);

        // Use projection compensation for artwork without applying it to gameplay reach.
        float lead = reach * .20f * verticalShare;
        return (hitReach, (reach + lead) / projectedLength, lead / projectedLength);
    }

    internal int PoseAt(float elapsed)
    {
        if (elapsed < windup)
            return Mathf.Clamp((int)(elapsed / windup * eventFrame), 0, eventFrame - 1);
        float afterWindup = elapsed - windup;
        float burstSpan = BurstSpan;
        if (HasBurst && afterWindup < burstSpan)
            return afterWindup % burstInterval < burstInterval * .5f ? eventFrame : eventFrame + 1;
        if (afterWindup < burstSpan + active)
            return eventFrame;
        return recovery <= 0f ? 4 : Mathf.Clamp(eventFrame + 1 + (int)((afterWindup - burstSpan - active) / recovery * (4 - eventFrame)), eventFrame + 1, 4);
    }

    private static bool Within(float value, float low, float high) => value >= low && value <= high;

    internal void Load(FormAtlas form, bool ranged, int version)
    {
        Modern = version == 3;
        bool singleDirection = version == 2;
        references = 1;
        if (!enabled)
            return;
        if (string.IsNullOrWhiteSpace(name) || name.Length > 160 || !Within(windup, Modern ? 0f : .04f, Modern ? float.MaxValue : 2f)
            || !Within(active, Modern ? .001f : .03f, Modern ? float.MaxValue : 1f)
            || !Within(recovery, Modern ? 0f : .04f, Modern ? float.MaxValue : 2f)
            || !Within(cooldown, Modern ? .001f : .1f, Modern ? float.MaxValue : 5f)
            || !Within(damage, Modern ? 0f : 1f, Modern ? float.MaxValue : 100f)
            || !Within(knockback, 0f, Modern ? float.MaxValue : 3f) || eventFrame < 1 || eventFrame > 3
            || anchors?.Length != 5 || !Within(radius, Modern ? .001f : .04f, Modern ? float.MaxValue : ranged ? .8f : 1f)
            || !Within(Duration, .001f, float.MaxValue))
            throw new InvalidDataException("技能参数超出允许范围。");
        if (ranged ? !Within(speed, Modern ? .001f : 1f, Modern ? float.MaxValue : 40f)
                || !Within(distance, Modern ? .001f : 1f, Modern ? float.MaxValue : 20f)
            : !Within(reach, Modern ? .001f : .25f, Modern ? float.MaxValue : 4f)
                || !Within(angle, Modern ? 0f : 10f, 360f) || shape is not ("sector" or "thrust" or "circle"))
            throw new InvalidDataException("攻击判定参数无效。");
        if (TdAttack ? HasBurst : burstCount != 0 || burstInterval != 0f)
        {
            if (!Modern || !ranged || burstCount < 2 || !Within(burstInterval, .001f, float.MaxValue))
                throw new InvalidDataException("远程连射发数或发射间隔无效。");
        }
        if (Modern)
            ValidateMechanics(ranged);
        foreach (Vector2 point in anchors)
            if (!Within(point.x, 0f, 1f) || !Within(point.y, 0f, 1f))
                throw new InvalidDataException("技能释放点在动作帧之外。");
        byte[] bytes;
        try { bytes = Convert.FromBase64String(sheet ?? ""); }
        catch (FormatException) { throw new InvalidDataException("技能图集编码无效。"); }
        sheet = null;
        if (bytes.Length > 128 * 1024 || !FormAtlas.ValidHeader(bytes) ||
            FormAtlas.PngDimension(bytes, 16) != FormAtlas.FoxWidth || FormAtlas.PngDimension(bytes, 20) != FormAtlas.FoxHeight)
            throw new InvalidDataException("技能图集尺寸无效。");
        texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        if (!texture.LoadImage(bytes, false))
            throw new InvalidDataException("技能图集加载失败。");
        texture.filterMode = FilterMode.Point;
        texture.wrapMode = TextureWrapMode.Clamp;
        const int cell = FormAtlas.Cell;
        sprites = new Sprite[30];
        Color32[] pixels = texture.GetPixels32();
        if (ranged)
            ProjectileTint = ReadProjectileTint(pixels, texture.width);
        var alpha = new byte[cell * cell];
        for (int row = 0; row < 5; row++)
        {
            Sprite idle = form.Frame(row, false, 0);
            for (int frame = 0; frame < 6; frame++)
            {
                bool isEffect = frame == EffectColumn;
                // Format 2 saves have only one effect cell, but all their action frames still load.
                if (isEffect && singleDirection && row != (int)FoxAnimator.Facing.Right)
                    continue;
                int x = frame * cell, y = (4 - row) * cell;
                for (int j = 0; j < cell; j++)
                for (int i = 0; i < cell; i++)
                    alpha[j * cell + i] = pixels[(y + j) * texture.width + x + i].a;
                if (!FormAtlas.TryMeasureFrame(alpha, out RectInt bounds))
                    throw new InvalidDataException($"攻击图集第 {row + 1} 行第 {frame + 1} 格无效。");
                Vector2 pivot = isEffect ? new Vector2(.5f, .5f) : idle.pivot / cell;
                if (GroundedMelee && frame == eventFrame)
                {
                    // Keep the painted contact edge at the same ground depth as the standing pose.
                    pivot.y = Mathf.Clamp01((bounds.yMin + FormAtlas.FoxFootDepth * idle.pixelsPerUnit) / cell);
                }
                sprites[row * 6 + frame] = Sprite.Create(texture, new Rect(x, y, cell, cell), pivot,
                    isEffect ? cell : idle.pixelsPerUnit, 0, SpriteMeshType.FullRect);
            }
        }
    }

    private static Color? ReadProjectileTint(Color32[] pixels, int textureWidth)
    {
        const int cell = FormAtlas.Cell;
        int x = EffectColumn * cell, y = (4 - (int)FoxAnimator.Facing.Right) * cell;
        Color sum = default;
        float totalWeight = 0f;
        for (int row = 0; row < cell; row++)
        for (int col = 0; col < cell; col++)
        {
            Color32 pixel = pixels[(y + row) * textureWidth + x + col];
            int chroma = Mathf.Max(pixel.r, Mathf.Max(pixel.g, pixel.b)) - Mathf.Min(pixel.r, Mathf.Min(pixel.g, pixel.b));
            if (pixel.a < 128 || chroma < 24)
                continue;
            float weight = pixel.a * chroma;
            sum += (Color)pixel * weight;
            totalWeight += weight;
        }
        return totalWeight > 0f ? sum / totalWeight : null;
    }

#if COMBAT_SIMULATION
    internal void PrepareSimulation(bool ranged, int version)
    {
        references = 1;
        Modern = version == 3;
        if (enabled && Modern)
            ValidateMechanics(ranged);
    }
#endif

    private void ValidateMechanics(bool ranged)
    {
        if (trackingTarget is not (null or "" or "enemy" or "ally" or "self")
            || !Within(trackingTurnSpeed, 0f, float.MaxValue)
            || TracksSelf && (!ranged || flight != "return" || fieldOnly || aimedImpact)
            || TracksTargets && (!ranged || fieldOnly || aimedImpact || flight == "return")
            || TracksTargets && TracksAllies && (effects == null || !Array.Exists(effects, e => e != null && (e.IsAllyShield || TdAttack && e.kind == "heal"))))
            throw new InvalidDataException("追踪弹参数无效，追踪队友需要命中队友的护盾效果。");
        if (effects == null
            || dashDistance != 0f && (ranged || action != "dash"
                || !Within(dashDistance, .001f, float.MaxValue))
            || !ranged && !string.IsNullOrEmpty(placement) && placement is not ("ground" or "body")
            || (ranged
                ? flight is not ("straight" or "pierce" or "ricochet" or "split" or "return" or "homing")
                    || aimedImpact && flight is not ("straight" or "pierce") || !TdAttack && pierce != (flight == "pierce")
                : action is not ("normal" or "dash" or "multi" or "delayed" or "parry" or "charge")
                    || action == "multi" && strikes < 2))
            throw new InvalidDataException("形态攻击方式无效。");
        // v5 stores an ordered list of effect nodes. Two nodes can share a trigger and kind.
        var seen = TdAttack ? null : new System.Collections.Generic.HashSet<(string, string)>();
        foreach (FormMechanic mechanic in effects)
        {
            if (mechanic == null || seen != null && !seen.Add((mechanic.kind, mechanic.trigger)))
                throw new InvalidDataException("形态效果重复或为空。");
            mechanic.Validate(ranged, tdAttack: TdAttack);
        }
        HasAllyEffects = Array.Exists(effects, HitsAlly);
        if (fieldAtAim && !fieldOnly)
            throw new InvalidDataException("指定落点只能用于地面释放技能。");
        if (fieldOnly && (!ranged || damage != 0f || HasBurst || !TdAttack && limitedRange || aimedImpact || flight != "straight"
            || effects.Length == 0 || Array.Exists(effects, effect => !effect.IsField || effect.trigger != "release")))
            throw new InvalidDataException("地面释放技能只能在出招时创建区域效果。");
        if (string.IsNullOrEmpty(artSheet))
            return;
        if (FormVisuals.Kind(artKind) == FormVisual.none || artKind != flight && artKind != action
            && !Array.Exists(effects, e => e.kind == artKind))
            throw new InvalidDataException("个性素材与技能效果不匹配。");
        byte[] data;
        try { data = Convert.FromBase64String(artSheet); }
        catch (FormatException) { throw new InvalidDataException("个性特效格式无效。"); }
        artSheet = null;
        if (data.Length > 24 * 1024 || !FormAtlas.HasPngHeader(data)
            || FormAtlas.PngDimension(data, 16) != 192 || FormAtlas.PngDimension(data, 20) != 48)
            throw new InvalidDataException("个性特效需要四帧 48 像素透明图像。");
        overlayTexture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        if (!overlayTexture.LoadImage(data, false))
            throw new InvalidDataException("个性特效图像无法加载。");
        Color32[] pixels = overlayTexture.GetPixels32();
        for (int y = 0; y < 48; y++)
        for (int x = 0; x < 48; x++)
        {
            float dx = x - 23.5f, dy = y - 23.5f;
            if (dx * dx + dy * dy <= 23.5f * 23.5f)
                continue;
            for (int frame = 0; frame < 4; frame++)
                pixels[y * 192 + frame * 48 + x] = default;
        }
        overlayTexture.SetPixels32(pixels);
        overlayTexture.Apply(false, true);
        overlayTexture.filterMode = FilterMode.Point;
        overlayTexture.wrapMode = TextureWrapMode.Clamp;
        ownedOverlay = new Sprite[4];
        for (int i = 0; i < Overlay.Length; i++)
            Overlay[i] = Sprite.Create(overlayTexture, new Rect(i * 48, 0, 48, 48), Vector2.one * .5f,
                48f, 0, SpriteMeshType.FullRect);
    }

    // A projectile can outlive a form switch or the attacking player.
    internal void Retain() => references++;
    internal void Release()
    {
        if (references == 0 || --references != 0)
            return;
        artworkSource?.Release();
        artworkSource = null;
        if (sprites != null)
            foreach (Sprite sprite in sprites)
                if (sprite != null)
                    FormAtlas.DestroyOwned(sprite);
        if (texture != null)
            FormAtlas.DestroyOwned(texture);
        if (ownedOverlay != null)
            foreach (Sprite sprite in ownedOverlay)
                if (sprite != null)
                    FormAtlas.DestroyOwned(sprite);
        if (overlayTexture != null)
            FormAtlas.DestroyOwned(overlayTexture);
    }
}
