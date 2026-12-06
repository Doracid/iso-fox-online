using System;
using System.IO;
using UnityEngine;

[Serializable]
internal sealed class TdCardData
{
    public string name, theme, targetRule;
    public int cost, unitCount;
    public float skillPoints, unitRadius, attackRange, aggroRange, deploySeconds;
    public TdCardAttack basicAttack;
    public TdUltimateData ultimate;
    public FormMechanic[] passives;

    internal bool BuiltIn => basicAttack?.BuiltIn == true;
    internal string BuiltInCardId { get; private set; }

    internal void Validate()
    {
        var u = ultimate;
        if (string.IsNullOrWhiteSpace(name) || cost < 1 || cost > 10 || unitCount < 1 || unitCount > 6 ||
            !FormMechanic.Within(skillPoints, 0, float.MaxValue) || !FormMechanic.Within(unitRadius, .35f, .80f) ||
            !FormMechanic.Within(deploySeconds, .4f, 2f) ||
            targetRule is not("nearest_any" or "ally_support" or "buildings_only") || basicAttack?.enabled != true ||
            !FormMechanic.Within(attackRange, .001f, float.MaxValue) ||
            attackRange != (basicAttack.isRanged ? basicAttack.distance : basicAttack.reach) ||
            !FormMechanic.Within(aggroRange, Mathf.Max(4.5f, attackRange), float.MaxValue) || u == null ||
            !FormMechanic.Within(u.spCost, .001f, float.MaxValue) || !(u.spInitial >= 0 && u.spInitial < u.spCost) ||
            u.instantAttack == null || !FormMechanic.Within(u.spPerSecond, 0, float.MaxValue) ||
            !FormMechanic.Within(u.spPerAttack, 0, float.MaxValue) || !FormMechanic.Within(u.spPerHit, 0, float.MaxValue) ||
            !FormMechanic.Within(u.duration, 0, float.MaxValue) || !FormMechanic.Within(u.rangeBonus, 0, float.MaxValue) ||
            u.extraTargets < 0 || !FormMechanic.Within(u.damageMultiplier, .001f, float.MaxValue) ||
            !FormMechanic.Within(u.attackSpeedMultiplier, .001f, float.MaxValue) ||
            !FormMechanic.Within(u.moveMultiplier, .001f, float.MaxValue) ||
            !(u.spRecovery switch { "auto" => u.spPerSecond > 0 && u.spPerAttack == 0 && u.spPerHit == 0,
                                    "offensive" => u.spPerAttack > 0 && u.spPerHit == 0 && u.spPerSecond == 0,
                                    "defensive" => u.spPerHit > 0 && u.spPerAttack == 0 && u.spPerSecond == 0,
                                    _ => false }) ||
            !(u.ultimateType switch { "instant" => u.instantAttack.enabled,
                                      "duration" =>
                                          !u.instantAttack.enabled && u.duration >= 2f &&
                                          (u.damageMultiplier > 1 || u.attackSpeedMultiplier > 1 || u.moveMultiplier > 1 ||
                                           u.rangeBonus > 0 || u.extraTargets > 0 || u.durationEffects?.Length > 0),
                                      _ => false }))
            throw new InvalidDataException("塔防卡牌参数无效。");
        foreach (var effect in passives ?? Array.Empty<FormMechanic>())
            (effect ?? throw new InvalidDataException("塔防被动效果为空。")).Validate(false, true);
        foreach (var effect in u.durationEffects ?? Array.Empty<FormMechanic>())
        {
            if (effect == null || effect.IsPassiveTrigger) throw new InvalidDataException("持续强化效果无效。");
            effect.Validate(true, tdAttack: true);
        }
    }

    private static TdCardAttack BuiltInAttack(string title, float damage, float reach, float angle, float cooldown,
                                               bool ranged = false) =>
        new() { enabled = true, BuiltIn = true, name = title, isRanged = ranged,
                shape = "sector", action = "normal", flight = "straight", windup = .14f, active = .1f,
                recovery = .2f, cooldown = cooldown, damage = damage, reach = reach, angle = angle,
                speed = 22, radius = .22f, distance = ranged ? reach : 2.2f, limitedRange = true,
                strikes = 1, burstCount = 1, burstInterval = .12f, trackingTarget = "enemy",
                trackingTurnSpeed = 120, eventFrame = 2, effects = Array.Empty<FormMechanic>(),
                anchors = new[] { Vector2.one * .5f, Vector2.one * .5f, Vector2.one * .5f,
                                  Vector2.one * .5f, Vector2.one * .5f } };

    internal static FormCombat[] CreateStarterDeck()
    {
        var wolves = BuiltInAttack("快咬", 11, 1.45f, 75, .72f);
        var sniper = BuiltInAttack("冷箭", 26, 6.2f, 0, .90f, ranged: true);
        sniper.speed = 26;
        var heal = BuiltInAttack("微光疗愈", 0, 5.2f, 0, 1.05f, ranged: true);
        heal.effects = new[] { new FormMechanic { kind = "heal", trigger = "release", radius = 4.5f, healAmount = 22 } };
        var shield = BuiltInAttack("圣辉护盾", 0, 6f, 0, 1, ranged: true);
        shield.tracking = true;
        shield.trackingTarget = "ally";
        shield.trackingTurnSpeed = 720;
        shield.effects = new[] { new FormMechanic { kind = "shield", trigger = "hit", target = "ally", duration = 6, strength = 75 } };
        var sweep = BuiltInAttack("岩拳横扫", 32, 1.8f, 100, 1.15f);
        sweep.knockback = .3f;
        var quake = BuiltInAttack("震地重击", 65, 2.6f, 360, 1);
        quake.shape = "circle";
        quake.effects = new[] { new FormMechanic { kind = "slow", trigger = "hit", duration = 3.5f, strength = .45f } };

        return new[] {
            Starter("疾风狼群", "vanguard", "swarm", 3, 85, 1.22f, 3, .38f, 6f, wolves,
                new TdUltimateData { name = "狂风突袭", description = "狼群加速突袭，提升移动速度与伤害",
                    spRecovery = "offensive", spCost = 5, spPerAttack = 1, ultimateType = "duration",
                    duration = 5, moveMultiplier = 1.25f, damageMultiplier = 1.35f }),
            Starter("霜翎狙击手", "sniper", "sustain", 4, 170, 1f, 1, .42f, 7.2f, sniper,
                new TdUltimateData { name = "鹰眼齐射", description = "提升射程与攻击速度",
                    spRecovery = "auto", spCost = 10, spInitial = 2, spPerSecond = 1, ultimateType = "duration",
                    duration = 6, attackSpeedMultiplier = 1.45f, rangeBonus = 1.8f }),
            Starter("辉光精灵", "medic", "sustain", 4, 175, .98f, 1, .42f, 6.5f, heal,
                new TdUltimateData { name = "圣辉护盾", description = "以追踪光弹为友军施加护盾",
                    spRecovery = "auto", spCost = 12, spInitial = 3, spPerSecond = 1, ultimateType = "instant",
                    instantAttack = shield }, "ally_support"),
            Starter("石像鬼重装", "defender", "control", 6, 520, .82f, 1, .56f, 5.8f, sweep,
                new TdUltimateData { name = "震地重击", description = "重击周围敌人并令其减速",
                    spRecovery = "offensive", spCost = 5, spPerAttack = 1, ultimateType = "instant", instantAttack = quake })
        };
    }

    private static FormCombat Starter(string name, string role, string style, int cost, float health, float move,
        int count, float radius, float aggro, TdCardAttack basic, TdUltimateData ult, string target = "nearest_any")
    {
        if (ult.damageMultiplier == 0) ult.damageMultiplier = 1;
        if (ult.attackSpeedMultiplier == 0) ult.attackSpeedMultiplier = 1;
        if (ult.moveMultiplier == 0) ult.moveMultiplier = 1;
        ult.instantAttack ??= new TdCardAttack();
        ult.durationEffects = Array.Empty<FormMechanic>();
        return new FormCombat { version = 5, role = role, style = style, health = health, move = move,
            melee = new FormAttack(), ranged = new FormAttack(),
            tdCard = new TdCardData { BuiltInCardId = "td-starter-" + role, name = name, theme = ult.description,
                cost = cost, skillPoints = (float)(200 * Math.Pow((cost - 1) / 3d, 1 / .65)), unitCount = count,
                unitRadius = radius, aggroRange = aggro, deploySeconds = .9f, targetRule = target,
                attackRange = basic.isRanged ? basic.distance : basic.reach, basicAttack = basic, ultimate = ult,
                passives = Array.Empty<FormMechanic>() } };
    }

    internal static FormCombat CreateFallbackFoxCard()
    {
        return new FormCombat {
            version = 5,
            health = 120,
            move = 1,
            role = "guard",
            style = "balanced",
            melee = new FormAttack(),
            ranged = new FormAttack(),
            tdCard = new TdCardData { name = "基础小狐狸", theme = "以连续爪击积攒技力", targetRule = "nearest_any",
                                      cost = 3, skillPoints = 120, unitCount = 1, unitRadius = .44f, deploySeconds = .9f,
                                      attackRange = 1.55f, aggroRange = 6, basicAttack = BuiltInAttack("爪击", 14, 1.55f, 75, .95f),
                                      passives = Array.Empty<FormMechanic>(),
                                      ultimate = new TdUltimateData { name = "强力爪击", description = "向前使出强力爪击",
                                                                      spRecovery = "offensive", spCost = 6, spPerAttack = 1,
                                                                      ultimateType = "instant", damageMultiplier = 1,
                                                                      attackSpeedMultiplier = 1, moveMultiplier = 1,
                                                                      instantAttack = BuiltInAttack("强力爪击", 36, 1.75f, 85, .85f),
                                                                      durationEffects = Array.Empty<FormMechanic>() } }
        };
    }
}

[Serializable]
internal sealed class TdUltimateData
{
    public string name, description, spRecovery, ultimateType;
    public float spInitial, spCost, spPerSecond, spPerAttack, spPerHit, duration;
    public float damageMultiplier, attackSpeedMultiplier, rangeBonus, moveMultiplier;
    public int extraTargets;
    public TdCardAttack instantAttack;
    public FormMechanic[] durationEffects;
}

[Serializable]
internal sealed class TdCardAttack
{
    public bool fallbackArt;
    public bool enabled, isRanged, limitedRange, tracking, aimedImpact, fieldOnly, fieldAtAim;
    public string name, shape, action, flight, trackingTarget, sheet;
    public int pierce, burstCount, strikes, eventFrame;
    public float windup, active, recovery, cooldown, damage, knockback, reach, angle;
    public float speed, radius, distance, burstInterval, dashDistance, trackingTurnSpeed;
    public Vector2[] anchors;
    public FormMechanic[] effects;
    [NonSerialized]
    internal bool BuiltIn;
    private FormAttack resolved;

    internal FormAttack ResolveAttack(FormAtlas form = null)
    {
        if (resolved != null) return resolved;
        if (!enabled || string.IsNullOrWhiteSpace(name) || name.Length > 160 || shape is not ("sector" or "thrust" or "circle") ||
            !isRanged && burstCount >= 2 || pierce < 0 || eventFrame is < 1 or > 3 ||
            !FormMechanic.Within(damage, 0, float.MaxValue) || !FormMechanic.Within(knockback, 0, float.MaxValue) ||
            !FormMechanic.Within(windup, 0, float.MaxValue) || !FormMechanic.Within(recovery, 0, float.MaxValue) ||
            !FormMechanic.Within(active, .001f, float.MaxValue) || !FormMechanic.Within(cooldown, .001f, float.MaxValue) ||
            !FormMechanic.Within(radius, .001f, float.MaxValue) || !FormMechanic.Within(speed, .001f, float.MaxValue) ||
            !FormMechanic.Within(reach, .001f, float.MaxValue) || !FormMechanic.Within(distance, .001f, float.MaxValue) ||
            !FormMechanic.Within(angle, 0, 360) || burstCount < 1 || strikes < 1 ||
            !FormMechanic.Within(burstInterval, .001f, float.MaxValue) || anchors?.Length != 5 ||
            Array.Exists(anchors, p => !FormMechanic.Within(p.x, 0, 1) || !FormMechanic.Within(p.y, 0, 1)))
            throw new InvalidDataException("塔防攻击参数无效。");
        var skill = new FormAttack { enabled = enabled,
                                     name = name,
                                     shape = shape,
                                     action = action,
                                     flight = flight,
                                     pierce = pierce > 0 || flight == "pierce",
                                     limitedRange = limitedRange,
                                     windup = windup,
                                     active = active,
                                     recovery = recovery,
                                     cooldown = cooldown,
                                     damage = damage,
                                     knockback = knockback,
                                     reach = reach,
                                     angle = angle,
                                     speed = speed,
                                     radius = radius,
                                     distance = distance,
                                     burstCount = burstCount,
                                     burstInterval = burstInterval,
                                     strikes = strikes,
                                     dashDistance = dashDistance,
                                     tracking = tracking,
                                     trackingTarget = trackingTarget,
                                     trackingTurnSpeed = trackingTurnSpeed,
                                     aimedImpact = aimedImpact,
                                     fieldOnly = fieldOnly,
                                     fieldAtAim = fieldAtAim,
                                     effects = effects,
                                     eventFrame = eventFrame,
                                     anchors = anchors,
                                     sheet = sheet,
                                     TdAttack = true };
        try
        {
#if COMBAT_SIMULATION
            skill.PrepareSimulation(isRanged, 3);
#else
            if (BuiltIn || fallbackArt)
                skill.PrepareWorkshop(isRanged);
            else if (form != null)
                skill.Load(form, isRanged, 3);
            else
                throw new InvalidOperationException("塔防卡图集须先通过 FormCombat.Load 加载。");
#endif
            sheet = skill.sheet = null;
            return resolved = skill;
        }
        catch
        {
            skill.Release();
            throw;
        }
    }

    internal void Release()
    {
        resolved?.Release();
        resolved = null;
    }
}
