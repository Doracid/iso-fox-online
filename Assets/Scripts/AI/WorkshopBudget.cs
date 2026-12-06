using System;
using System.Collections.Generic;

internal static class WorkshopBudget
{
    internal const int DefaultLimit = ArenaCompetitiveLimits.BasePoints;
    internal const float RootLimit = 1f;
    internal const float RootRecovery = .65f;
    internal const float CrippleLimit = 2f;
    internal const float CrippleRecovery = .8f;
    internal const float MovementRecovery = 1.2f;
    internal const float MaxDrainHealPerHit = 30f;
    internal const float MaxRecallHeal = 45f;
    private const double MaxSkillPactFraction = .55;
    private const double MaxTotalPactRefund = 75d;
    private const float MinHealth = 80f, MaxHealth = 400f;
    private const int MinDodgeCount = 1;
    private const float MinDodgeCooldown = 1.2f, MaxDodgeCooldown = 8f;
    private const double BurstWindow = .6;
    private const double ReferenceMeleeCycle = .72;
    private const double WavePeakWeight = .25;
    private static readonly FormAttack PassiveDummySkill = new() { enabled = true, effects = Array.Empty<FormMechanic>() };
    private static double Tune(int index) => WorkshopBalanceTuning.Mult(index);

    internal sealed class Breakdown
    {
        internal double BaseStats, SlotTax, PassiveTotal, PactRefund, SynergyBonus;
        internal readonly double[] SkillTotals = new double[4];
        internal readonly string[] SkillNames = new string[4];
        internal readonly Dictionary<int, double> NodeCosts = new();
        internal readonly Dictionary<int, double> SkillBranchTotals = new();
    }

    private sealed class RuleCache
    {
        private int limit;
        private Result result;
        private readonly Func<int, Result> evaluate;
        internal RuleCache(Func<int, Result> evaluate) { this.evaluate = evaluate; limit = -1; }
        internal Result Get(int requested)
        {
            if (requested != limit) { result = evaluate(requested); limit = requested; }
            return result;
        }
    }

    internal readonly struct Result
    {
        internal readonly double Spent;
        internal readonly Breakdown Details;
        internal readonly string ruleIssue;
        private readonly RuleCache rules;
        private readonly int ruleLimit;
        internal Result ForLimit(int limit) => rules == null || limit == ruleLimit ? this : rules.Get(limit);
        internal double Remaining(int limit) => limit - ForLimit(limit).Spent;
        internal string Issue(int limit)
        {
            Result current = ForLimit(limit);
            return current.ruleIssue ?? (current.Spent > 1000000
                ? "技能强度远超竞技上限，请在魔女小屋调整。"
                : current.Spent > limit ? $"技能点超出 {current.Spent - limit:0.0} 点" : null);
        }

        internal Result(double spent, string issue, Breakdown details = null, Func<int, Result> evaluateRules = null, int ruleLimit = DefaultLimit)
        {
            Spent = Math.Ceiling(spent * 10 - .0001) / 10;
            ruleIssue = issue;
            Details = details;
            this.ruleLimit = ruleLimit;
            rules = evaluateRules == null ? null : new RuleCache(evaluateRules);
        }
    }

    internal static Result Evaluate(WorkshopDesign design, FormAttack[] skills, FormMechanic[] passives = null)
        => EvaluateCore(design, skills, passives, DefaultLimit);

    private const double ProjectileUpgradeWeight = .25;

    private static Result EvaluateCore(WorkshopDesign design, FormAttack[] skills, FormMechanic[] passives, int ruleLimit)
    {
        Result full = EvaluateVersion(design, skills, passives, ruleLimit, true);
        double spent = full.Spent;
        Breakdown details = full.Details;
        if (Array.Exists(skills, skill => skill != null && skill.FlightVisual is FormVisual.@return or FormVisual.ricochet))
        {
            Result original = EvaluateVersion(design, skills, passives, ruleLimit, false);
            double Blend(double before, double after) => before + (after - before) * ProjectileUpgradeWeight;
            spent = Blend(original.Spent, full.Spent);
            // Blend final prices, not damage multipliers: nonlinear damage curves and pact refunds
            // must retain the same configured fraction of the original price increase.
            var before = original.Details;
            details = new Breakdown
            {
                BaseStats = Blend(before.BaseStats, details.BaseStats),
                SlotTax = Blend(before.SlotTax, details.SlotTax),
                PassiveTotal = Blend(before.PassiveTotal, details.PassiveTotal),
                PactRefund = Blend(before.PactRefund, details.PactRefund),
                SynergyBonus = Blend(before.SynergyBonus, details.SynergyBonus)
            };
            for (int i = 0; i < details.SkillTotals.Length; i++)
            {
                details.SkillTotals[i] = Blend(before.SkillTotals[i], full.Details.SkillTotals[i]);
                details.SkillNames[i] = full.Details.SkillNames[i];
            }
            foreach (var node in full.Details.NodeCosts)
                details.NodeCosts[node.Key] = Blend(before.NodeCosts.TryGetValue(node.Key, out double cost) ? cost : 0d, node.Value);
            foreach (var branch in full.Details.SkillBranchTotals)
                details.SkillBranchTotals[branch.Key] = Blend(before.SkillBranchTotals.TryGetValue(branch.Key, out double cost) ? cost : 0d, branch.Value);
        }
        return new Result(spent, full.ruleIssue, details, requested => EvaluateCore(design, skills, passives, requested), ruleLimit);
    }

    private static Result EvaluateVersion(WorkshopDesign design, FormAttack[] skills, FormMechanic[] passives, int ruleLimit, bool enhancedFlightPricing)
    {
        var limits = new ArenaCompetitiveLimits(ruleLimit);
        var details = new Breakdown();
        int activeSkills = 0;
        for (int slot = 0; slot < skills.Length; slot++)
            if (skills[slot] != null) activeSkills++;
        double baseStats = 40 + HealthCost(design.health) * Tune(WorkshopBalanceTuning.BaseHealth)
            + 92 * Adjust(Math.Max(.82, design.move)) * Tune(WorkshopBalanceTuning.BaseMove)
            + DodgeCost(design.DodgeCount, design.DodgeCooldown) * Tune(WorkshopBalanceTuning.BaseDodge);
        double slotTax = SlotCountTax(activeSkills) * Tune(WorkshopBalanceTuning.SlotTax);
        details.BaseStats = baseStats;
        details.SlotTax = slotTax;
        details.NodeCosts[0] = baseStats;
        double spent = baseStats + slotTax;
        string issue = design.health < MinHealth || design.health > limits.Health ? $"竞技生命需要在 {MinHealth:0}–{limits.Health:0.#} HP 之间"
            : design.move < .82f || design.move > limits.Move ? $"竞技移速需要在 0.82–{limits.Move:0.##} 倍之间"
            : design.DodgeCount < MinDodgeCount || design.DodgeCount > limits.Dodges ? $"竞技闪避次数需要在 {MinDodgeCount}–{limits.Dodges} 次之间"
            : design.DodgeCooldown < limits.MinDodgeCooldown - .0001f || design.DodgeCooldown > limits.MaxDodgeCooldown + .0001f
                ? $"竞技闪避冷却需要在 {limits.MinDodgeCooldown:0.##}–{limits.MaxDodgeCooldown:0.##} 秒之间" : null;
        double peak = 0, power = 0, quick = 0, pricedPower = 0, pricedQuick = 0, expectedMarkFlat = 0, expectedMarkRatio = 0;
        double combinedBurst = 0, rawTotalPactRefund = 0;
        var pactRefundEntries = new List<(int NodeId, double EffectiveRefund)>();
        bool hasAnySustain = false;
        double shortestSelfShieldCycle = double.PositiveInfinity;
        double markTriggerRef = MarkTeamReferenceHit;
        for (int slot = 0; slot < skills.Length; slot++)
        {
            if (skills[slot] is not FormAttack sk) continue;
            markTriggerRef = Math.Max(markTriggerRef, SingleHitDamage(sk));
            if (sk.effects == null) continue;
            double skCycle = Cycle(sk) + ((slot & 1) == 0 ? 0f : design.HoldFor(slot / 2));
            foreach (FormMechanic eff in sk.effects)
            {
                if (eff == null) continue;
                if (eff.Visual is FormVisual.drain or FormVisual.heal) hasAnySustain = true;
                if (eff.Visual == FormVisual.shield && !eff.IsAllyShield)
                    shortestSelfShieldCycle = Math.Min(shortestSelfShieldCycle, skCycle);
            }
        }
        if (passives != null)
            foreach (FormMechanic passive in passives)
            {
                if (passive == null) continue;
                if (passive.Visual is FormVisual.drain or FormVisual.heal) hasAnySustain = true;
                if (passive.Visual == FormVisual.shield && !passive.IsAllyShield && passive.trigger != "onShieldBreak")
                    shortestSelfShieldCycle = Math.Min(shortestSelfShieldCycle, PassiveCycle(passive, design, double.PositiveInfinity));
            }
        // Keep burst ceilings conservative, but price damage/attack-speed synergy by actual uptime.
        void BuffStrength(FormMechanic effect, double effectCycle)
        {
            double uptime = Math.Clamp(effect.duration / Math.Max(.01, effectCycle), 0d, 1d);
            if (effect.trigger == "everyN") uptime /= Math.Max(2, effect.triggerCount);
            if (effect.Visual == FormVisual.power)
            { power = Math.Max(power, effect.strength); pricedPower = Math.Max(pricedPower, effect.strength * uptime); }
            else if (effect.Visual == FormVisual.quick)
            { quick = Math.Max(quick, effect.strength); pricedQuick = Math.Max(pricedQuick, effect.strength * uptime); }
        }
        for (int slot = 0; slot < skills.Length; slot++)
        {
            if (skills[slot] is not FormAttack source) continue;
            double sourceCycle = Cycle(source) + ((slot & 1) == 0 ? 0f : design.HoldFor(slot / 2));
            foreach (FormMechanic effect in source.effects ?? Array.Empty<FormMechanic>())
            {
                if (effect == null) continue;
                BuffStrength(effect, sourceCycle);
                if (effect.Visual == FormVisual.mark)
                {
                    double availability = ConditionalHitDiscount(effect);
                    if (effect.trigger == "lowTargetHp") availability *= .25 + .95 * Math.Clamp(effect.triggerParam, .1, .65);
                    double weight = availability * MarkReliability(source, effect, sourceCycle);
                    expectedMarkFlat = Math.Max(expectedMarkFlat, effect.damage * weight);
                    expectedMarkRatio = Math.Max(expectedMarkRatio, effect.strength * weight);
                }
            }
        }
        foreach (FormMechanic passive in passives ?? Array.Empty<FormMechanic>())
            if (passive != null) BuffStrength(passive, PassiveCycle(passive, design, shortestSelfShieldCycle));
        for (int slot = 0; slot < skills.Length; slot++)
        {
            if (skills[slot] is not FormAttack skill) continue;
            double cycle = Cycle(skill);
            double direct = Direct(skill);
            double pricedDirect = enhancedFlightPricing ? PricedDirect(skill) : direct;
            double castPeak = pricedDirect;
            if (direct > limits.DirectDamage + .0001) issue ??= $"{WorkshopDesign.Bindings[slot]}单次直接伤害超过 {limits.DirectDamage:0.#}";
            float minimumHold = (slot & 1) == 0 ? 0f : design.HoldFor(slot / 2);
            double holdAdjustment = (slot & 1) == 0 ? 0 : 3.7 * Adjust(WorkshopDesign.Hold / minimumHold);
            double effectCycle = cycle + minimumHold;
            double attackDamageCost = AttackDamageCost(skill, pricedDirect, cycle, minimumHold)
                * Tune(skill.flight == null ? WorkshopBalanceTuning.MeleeDamage : WorkshopBalanceTuning.RangedDamage);
            double actionAndDamage = ActionCost(skill, cycle, holdAdjustment, enhancedFlightPricing) + attackDamageCost;
            double skillCost = actionAndDamage;
            if (skill.WorkshopNodeId > 0) details.NodeCosts[skill.WorkshopNodeId] = actionAndDamage;

            int pactCount = 0;
            bool hasAoeDamage = skill.flight == null && !skill.WorkshopUtility && skill.shape == "circle" && skill.damage > 0f;
            double friendlyFireBaseCost = attackDamageCost;
            foreach (FormMechanic effect in skill.effects ?? Array.Empty<FormMechanic>())
            {
                if (effect == null) continue;
                if (effect.IsPact) { pactCount++; continue; }
                double condMult = ConditionalHitDiscount(effect);
                double effectCost = EffectCost(skill, effect, effectCycle, ref issue, limits: limits,
                    expectedMarkFlat: expectedMarkFlat, expectedMarkRatio: expectedMarkRatio, markTriggerRef: markTriggerRef,
                    damageBonus: pricedPower, enhancedFlightPricing: enhancedFlightPricing) * condMult;
                skillCost += effectCost;
                if (effect.WorkshopNodeId > 0) details.NodeCosts[effect.WorkshopNodeId] = effectCost;
                if (effect.damage > 0f && effect.Visual is FormVisual.blast or FormVisual.pulse
                    or FormVisual.moving or FormVisual.wave or FormVisual.trap or FormVisual.bomb)
                {
                    hasAoeDamage = true;
                    friendlyFireBaseCost += effectCost;
                }
                switch (effect.Visual)
                {
                    case FormVisual.power: power = Math.Max(power, effect.strength); break;
                    case FormVisual.quick: quick = Math.Max(quick, effect.strength); break;
                    case FormVisual.blast or FormVisual.mark:
                        if (effect.trigger == "onKill") break;
                        double peakProcs = effect.trigger == "everyN"
                            ? (effect.triggerCount <= Procs(skill, effect) ? 1d : .6d)
                            : effect.trigger == "lowTargetHp"
                                ? Procs(skill, effect) * (.35 + .75 * Math.Clamp(effect.triggerParam, .1, .65))
                                : Procs(skill, effect);
                        double peakPayload = effect.Visual == FormVisual.mark
                            ? MarkEffectiveDamage(effect, markTriggerRef) : effect.damage;
                        castPeak += peakPayload * peakProcs;
                        break;
                    case FormVisual.poison or FormVisual.burn:
                        if (effect.trigger == "onKill") break;
                        double dotLayers = Math.Min(effect.Visual == FormVisual.poison ? 3d : 1d,
                            effect.duration * Procs(skill, effect) / Math.Max(.01, effectCycle));
                        castPeak += effect.damage / Math.Max(.001, effect.interval) * dotLayers * ReferenceMeleeCycle * .55 * condMult;
                        break;
                    case FormVisual.bomb or FormVisual.trap or FormVisual.wave:
                        if (effect.trigger == "onKill") break;
                        castPeak += effect.damage * .55 * condMult;
                        break;
                    case FormVisual.pulse or FormVisual.moving:
                        if (effect.trigger == "onKill") break;
                        castPeak += effect.damage * Math.Min(4d, TickCount(effect)) * .35 * condMult;
                        break;
                }
            }
            if (pactCount > limits.Pacts)
                issue ??= $"{WorkshopDesign.Bindings[slot]}最多绑定 {limits.Pacts} 条魔女契约";
            double rawRefund = 0;
            var skillPacts = new List<(int NodeId, double Raw)>();
            foreach (FormMechanic effect in skill.effects ?? Array.Empty<FormMechanic>())
                if (effect != null && effect.IsPact)
                {
                    double pactValue = PactRefund(skill, effect, skillCost, friendlyFireBaseCost, effectCycle, hasAnySustain, hasAoeDamage)
                        * WorkshopBalanceTuning.PactMult(effect.Visual) * Tune(WorkshopBalanceTuning.PactRefundTotal);
                    rawRefund += pactValue;
                    if (effect.WorkshopNodeId > 0) skillPacts.Add((effect.WorkshopNodeId, pactValue));
                }
            double skillRefund = SoftCap(rawRefund, skillCost * MaxSkillPactFraction);
            if (rawRefund > .0001)
            {
                double scale = skillRefund / rawRefund;
                foreach (var entry in skillPacts)
                    pactRefundEntries.Add((entry.NodeId, entry.Raw * scale));
            }
            rawTotalPactRefund += skillRefund;
            details.SkillTotals[slot] = skillCost;
            details.SkillNames[slot] = skill.name;
            if (skill.WorkshopNodeId > 0) details.SkillBranchTotals[skill.WorkshopNodeId] = skillCost - skillRefund;
            spent += skillCost;
            peak = Math.Max(peak, castPeak);
        }
        if (passives != null && passives.Length > 0)
        {
            var passiveTriggers = new HashSet<string>();
            double passiveEffectsTotal = 0d;
            double passiveTriggerSurcharge = 0d;
            foreach (FormMechanic passive in passives)
            {
                if (passive == null) continue;
                string key = passive.trigger ?? "";
                if (passiveTriggers.Add(key))
                {
                    int index = passiveTriggers.Count;
                    double extraFee = key == "onDodge" ? OnDodgeTriggerSurcharge(design) : 0d;
                    passiveTriggerSurcharge += extraFee;
                    if (passive.WorkshopTriggerNodeId > 0)
                    {
                        double triggerFee = PassiveCountTax(index) - PassiveCountTax(index - 1) + extraFee;
                        details.NodeCosts[passive.WorkshopTriggerNodeId] = triggerFee;
                    }
                }
                double effectCost = EffectCost(PassiveDummySkill, passive,
                    PassiveCycle(passive, design, shortestSelfShieldCycle), ref issue, isPassive: true, limits: limits, enhancedFlightPricing: enhancedFlightPricing);
                passiveEffectsTotal += effectCost;
                if (passive.WorkshopNodeId > 0) details.NodeCosts[passive.WorkshopNodeId] = effectCost;
                if (passive.Visual == FormVisual.power) power = Math.Max(power, passive.strength);
                else if (passive.Visual == FormVisual.quick) quick = Math.Max(quick, passive.strength);
                combinedBurst += PassiveWindowDamage(passive, design);
            }
            double passiveTax = (PassiveCountTax(passiveTriggers.Count) + passiveTriggerSurcharge)
                * Tune(WorkshopBalanceTuning.PassiveTax);
            details.PassiveTotal = passiveEffectsTotal + passiveTax;
            spent += details.PassiveTotal;
            if (passiveTriggers.Count > limits.Passives)
                issue ??= $"竞技模式最多配置 {limits.Passives} 个角色被动触发器";
        }
        double appliedPactRefund = SoftCap(rawTotalPactRefund, MaxTotalPactRefund);
        details.PactRefund = appliedPactRefund;
        if (rawTotalPactRefund > .0001)
        {
            double globalScale = appliedPactRefund / rawTotalPactRefund;
            foreach (var entry in pactRefundEntries)
                details.NodeCosts[entry.NodeId] = -(entry.EffectiveRefund * globalScale);
        }
        spent -= appliedPactRefund;
        double synergy = peak * (.45 * pricedPower + .82 * pricedQuick + .45 * pricedPower * pricedQuick)
            * Tune(WorkshopBalanceTuning.Synergy);
        details.SynergyBonus = synergy;
        spent += synergy;
        for (int slot = 0; slot < skills.Length; slot++)
            if (skills[slot] is FormAttack skill)
                combinedBurst += WindowDamage(skill, 1 / (1 + quick), (slot & 1) == 0 ? 0f : design.HoldFor(slot / 2), markTriggerRef);
        if (combinedBurst * (1 + power) > limits.BurstDamage + .0001)
            issue ??= $"0.6 秒爆发预计 {combinedBurst * (1 + power):0.#}，竞技上限 {limits.BurstDamage:0.#}";
        return new Result(spent, issue, details, ruleLimit: ruleLimit);
    }

    private static double SlotCountTax(int count) => count <= 2 ? 0 : count == 3 ? 18 : 80;
    private static double PassiveCountTax(int count) => count <= 0 ? 0d : count == 1 ? 4d : count == 2 ? 20d : 20d + 36d * (count - 2);

    private static double DodgeCost(int count, double cooldown)
    {
        double countCost = count >= 3
            ? 9d * (count - 3) + 2.5d * (count - 3) * (count - 3)
            : -8.5d * (3 - count) + .5d * (3 - count) * (3 - count);
        if (count <= 0) return countCost;
        double cdFactor = .65 + .35 * (count / 3d);
        double cd = Math.Max(.4, cooldown);
        double cdCost = cd <= 3d
            ? 22d * Adjust(3d / cd)
            : -14d * (1d - Math.Pow(3d / cd, .75));
        return countCost + cdFactor * cdCost;
    }

    private static double OnDodgeEffectiveCycle(WorkshopDesign design) => design.DodgeCount <= 0 ? 30d
        : Math.Max(.65, design.DodgeCooldown / Math.Pow(Math.Max(1, design.DodgeCount) / 2d, .30));

    private static double OnDodgeTriggerSurcharge(WorkshopDesign design)
    {
        if (design.DodgeCount <= 0) return 0d;
        double effCycle = OnDodgeEffectiveCycle(design);
        // On-demand, zero-lock active cast bundled with an invulnerable dash and multi-charge burst.
        return 18d + 16d * Math.Max(0d, Adjust(3.5 / effCycle)) + 4d * Math.Max(0, design.DodgeCount - 1);
    }

    private static double PassiveCycle(FormMechanic effect, WorkshopDesign design, double shortestSelfShieldCycle) => effect.trigger switch
    {
        "onDodge" => OnDodgeEffectiveCycle(design),
        "onShieldBreak" => double.IsFinite(shortestSelfShieldCycle)
            ? Math.Max(1.8, Math.Min(4.2, shortestSelfShieldCycle * 1.15)) : 4.2,
        "lowSelfHp" => Math.Max(2.5, effect.triggerCooldown) / (.50 + 1.15 * Math.Clamp(effect.triggerParam, .15, .65)),
        "onHurtN" => Math.Max(1.4, 1.05 * Math.Max(2, effect.triggerCount)),
        "onKill" => 6.0,
        _ => 6.0
    };

    private static double PassiveWindowDamage(FormMechanic passive, WorkshopDesign design)
    {
        if (passive == null || passive.damage <= 0f || passive.trigger == "onKill") return 0d;
        double activations = passive.trigger == "onDodge" ? Math.Min(Math.Max(1, design.DodgeCount), 2) : 1d;
        double count = passive.Visual switch
        {
            FormVisual.blast or FormVisual.wave or FormVisual.trap => activations,
            FormVisual.bomb => passive.duration <= BurstWindow + .05 ? 1d : .5d,
            FormVisual.pulse or FormVisual.moving => Math.Min(TickCount(passive), 1 + Math.Floor(BurstWindow / passive.interval)) * activations,
            _ => 0d
        };
        return passive.damage * count;
    }

    private static double SoftCap(double value, double cap)
    {
        if (value <= 0 || cap <= 0) return 0;
        double knee = cap * .6;
        return value <= knee ? value : knee + (cap - knee) * (1d - Math.Exp(-(value - knee) / (cap - knee)));
    }

    private static double FloorRate(double raw, double floor = .35)
        => raw >= floor ? raw : floor * (.5 + .5 * raw / floor);

    private static double PactRefund(FormAttack skill, FormMechanic effect, double skillCost, double friendlyFireBaseCost,
        double cycle, bool hasAnySustain, bool hasAoeDamage)
    {
        return effect.Visual switch
        {
            FormVisual.bloodpact => SoftCap(skillCost * (.16 + 1.15 * effect.strength) * (hasAnySustain ? .7 : 1d), 44d),
            FormVisual.whiffbacklash => SoftCap(skillCost * (.20 + .12 * Math.Max(0, effect.duration - .8))
                * (skill.TracksTargets && !skill.TracksAllies ? .55 : 1d), 42d),
            FormVisual.vulnerable => SoftCap(skillCost * (.14 + .52 * effect.strength)
                * (.35 + .35 * Math.Min(1d, effect.duration / Math.Max(.8, cycle))
                    + .30 * Math.Pow(effect.duration / 2.4, .65)), 44d),
            FormVisual.friendlyfire => SoftCap(friendlyFireBaseCost * (hasAoeDamage ? .16 : .10), hasAoeDamage ? 18d : 12d),
            _ => 0d
        };
    }

    private static double HealthCost(double health)
    {
        double extra = health - MatchArena.FullHealth;
        if (extra <= 0)
            // Losing maximum health is a permanent combat cost, including against burst damage.
            return 32 * Math.Max(-1, extra / (MatchArena.FullHealth - MinHealth));
        double fraction = extra / (MaxHealth - MatchArena.FullHealth);
        return 74 * fraction + 44 * fraction * fraction;
    }

    private static double Adjust(double ratio) => Curve(ratio) - 1;
    private static double Curve(double ratio)
    {
        double above = Math.Max(0, ratio - 1);
        return ratio + .5 * above * above;
    }

    private static double SoftAdjust(double ratio) => SoftCurve(ratio) - 1;
    private static double SoftCurve(double ratio)
    {
        double above = Math.Max(0, ratio - 1);
        return ratio + .25 * above * above;
    }

    private static double Cycle(FormAttack skill) => skill.SlotLock(false);
    private static int Rounds(FormAttack skill) => skill.HasBurst ? skill.burstCount : 1;

    private static double Direct(FormAttack skill)
        => (double)skill.damage * Rounds(skill)
            * (skill.FlightVisual == FormVisual.@return ? 1.6 : skill.ActionVisual == FormVisual.parry ? 1.25 : 1);

    private static double PricedDirect(FormAttack skill)
        => Direct(skill) * (skill.FlightVisual switch
        {
            // Return can hit four enemies on each leg; Direct already includes the 60% return leg.
            FormVisual.@return => 4d,
            // Two bounces retain 72% damage each, across three different victims.
            FormVisual.ricochet => 1d + .72d + .72d * .72d,
            _ => 1d
        });

    private static double ProjectileEffectTargets(FormAttack skill, FormMechanic effect)
    {
        // Area effects already pay per contact in Procs; drain counts real per-hit caps separately.
        if (effect.trigger is not ("hit" or "everyN" or "lowTargetHp") || effect.IsField
            || effect.Visual is FormVisual.swap or FormVisual.drain || effect.HitsAlly) return 1d;
        return skill.FlightVisual switch { FormVisual.@return => 4d, FormVisual.ricochet => 3d, _ => 1d };
    }

    private static double DamageCost(double damage)
        => .92 * Math.Min(damage, 16) + 1.58 * Math.Clamp(damage - 16, 0, 14)
            + 2.05 * Math.Clamp(damage - 30, 0, 15) + 2.6 * Math.Max(0, damage - 45);

    private static double AttackDamageCost(FormAttack skill, double peakDamage, double cycle, float minimumHold)
    {
        double peakCost = DamageCost(peakDamage);
        if (skill.ActionVisual != FormVisual.charge)
        {
            // Price both immediate impact and sustained output; fast casts must not buy cheap DPS.
            double sustained = peakDamage * ReferenceMeleeCycle / Math.Max(.01, cycle + minimumHold);
            return .35d * peakCost + .65d * DamageCost(sustained);
        }

        // Charge grows linearly and starts after the cooldown, so the best sustained rate is at either endpoint.
        double earlyRate = skill.ChargePower(minimumHold) / (cycle + minimumHold);
        double fullRate = 1d / (cycle + Math.Max(minimumHold, FormAttack.FullChargeTime));
        double sustainedDamage = peakDamage * Math.Min(1d, ReferenceMeleeCycle * Math.Max(earlyRate, fullRate));
        return .5d * (peakCost + DamageCost(sustainedDamage));
    }

    private static double ActionCost(FormAttack skill, double cycle, double holdAdjustment, bool enhancedFlightPricing = true)
    {
        bool projectile = skill.flight != null && !skill.fieldOnly;
        bool melee = skill.flight == null && !skill.WorkshopUtility;
        var (referenceCycle, windup, recovery) = skill.WorkshopUtility ? (6d, .18, .22)
            : skill.fieldOnly ? (3.2, .25, .27) : projectile ? (.9, .15, .20) : (ReferenceMeleeCycle, .12, .18);
        bool releaseShell = false;
        if (!skill.WorkshopUtility && !skill.fieldOnly && skill.damage < 4f && skill.effects != null)
        {
            bool hasReleaseSupport = false, hasReleaseField = false;
            foreach (FormMechanic eff in skill.effects)
            {
                if (eff == null || eff.trigger != "release") continue;
                if (eff.Visual is FormVisual.heal or FormVisual.haste or FormVisual.power or FormVisual.quick
                    or FormVisual.shield or FormVisual.cleanse or FormVisual.recall)
                    hasReleaseSupport = true;
                else if (eff.IsField || eff.Visual == FormVisual.bomb && eff.target == "self")
                    hasReleaseField = true;
            }
            if (hasReleaseSupport) { referenceCycle = Math.Max(referenceCycle, 5.5); releaseShell = true; }
            else if (hasReleaseField) { referenceCycle = Math.Max(referenceCycle, 2.8); releaseShell = true; }
        }
        double handling = 15 + holdAdjustment + 15 * Adjust(referenceCycle / cycle)
            + 7.5 * Adjust(windup / Math.Max(.01, skill.windup)) + 3.7 * Adjust(recovery / Math.Max(.01, skill.recovery));
        double modes = 0, projectileSpeedPremium = 0;
        if (melee)
        {
            bool thrust = skill.shape == "thrust";
            double reachCost = (thrust ? 6.5 * Adjust(skill.reach / 1.95) : 11 * Adjust(skill.reach / 1.7))
                * Tune(WorkshopBalanceTuning.MeleeReach);
            handling += 3.7 * Adjust(skill.active / .10) + reachCost + 3.7 * Adjust(skill.knockback / .28);
            double thrustDiscount = releaseShell ? 0d : -7.5d * Math.Min(1d, skill.damage / 8d) * Tune(WorkshopBalanceTuning.MeleeThrustDiscount);
            modes += skill.shape switch { "circle" => 7.5 * Tune(WorkshopBalanceTuning.MeleeCircle), "thrust" => thrustDiscount, _ => 0d };
            handling += skill.shape switch
            {
                "circle" => 0d, "thrust" => 6.0 * Adjust(skill.radius / .22) * Tune(WorkshopBalanceTuning.MeleeReach), _ => 5.5 * Adjust(skill.angle / 90) * Tune(WorkshopBalanceTuning.MeleeReach)
            };
            modes += skill.ActionVisual switch
            {
                FormVisual.dash => 4d * Tune(WorkshopBalanceTuning.ActionDash),
                FormVisual.multi => (5.5 + 2.8 * (skill.MeleeStrikes - 2)) * Tune(WorkshopBalanceTuning.ActionMulti),
                FormVisual.delayed => 3.5 * Tune(WorkshopBalanceTuning.ActionDelayed),
                FormVisual.parry => 11d * Tune(WorkshopBalanceTuning.ActionParry),
                FormVisual.charge => 3.5 * Tune(WorkshopBalanceTuning.ActionCharge),
                _ => 0d
            };
            if (skill.ActionVisual == FormVisual.dash) handling += 3.5 * SoftAdjust(skill.DashDistance / 1.2) * Tune(WorkshopBalanceTuning.ActionDash);
        }
        if (projectile)
        {
            handling += 7.5 * Adjust(skill.distance / 15d) + 5.5 * Adjust(Math.Min(1d, skill.speed / 22d))
                + 7.5 * Adjust(skill.radius / .18) * Tune(WorkshopBalanceTuning.ProjectileRadius) + 3.7 * Adjust(skill.knockback / .16);
            projectileSpeedPremium = ProjectileSpeedPremium(skill.speed) * Tune(WorkshopBalanceTuning.ProjectileSpeed);
            // Preserve the old price as one endpoint when applying the partial price adjustment.
            if (enhancedFlightPricing && skill.FlightVisual == FormVisual.ricochet) modes += 18d * Tune(WorkshopBalanceTuning.FlightRicochet);
            else if (enhancedFlightPricing && skill.FlightVisual == FormVisual.@return) modes += 18d * Tune(WorkshopBalanceTuning.FlightReturn);
            modes += skill.TracksSelf ? 9d * Tune(WorkshopBalanceTuning.ProjectileTracking)
                : skill.TracksTargets ? (skill.TracksAllies ? 7.5 : 11d) * Tune(WorkshopBalanceTuning.ProjectileTracking)
                : skill.FlightVisual switch
            {
                FormVisual.pierce => 7.5 * Tune(WorkshopBalanceTuning.FlightPierce),
                FormVisual.split => 11d * Tune(WorkshopBalanceTuning.FlightSplit),
                FormVisual.ricochet when !enhancedFlightPricing => 9d * Tune(WorkshopBalanceTuning.FlightRicochet),
                FormVisual.@return when !enhancedFlightPricing => 7.5 * Tune(WorkshopBalanceTuning.FlightReturn),
                _ => 0d
            };
            if (skill.TracksTargets)
                handling += (skill.TracksAllies ? 3.7 * Adjust(skill.TrackingTurnSpeed / 540d)
                    : 5.5 * Adjust(skill.TrackingTurnSpeed / 120d)) * Tune(WorkshopBalanceTuning.ProjectileTracking);
            if (skill.HasBurst)
            {
                modes += 1.85 * (skill.burstCount - 1) * Tune(WorkshopBalanceTuning.ProjectileBurst);
                handling += 3.7 * Adjust(.10 / skill.burstInterval) * Tune(WorkshopBalanceTuning.ProjectileBurst);
            }
            if (skill.aimedImpact) modes += 3.5;
        }
        if (skill.fieldAtAim)
        {
            modes += 5.5;
            handling += 9 * Adjust(skill.distance / 6.5);
        }
        double handlingCost = handling >= 0 ? handling : releaseShell ? 0d : -4d * (1d - Math.Exp(handling / 4d));
        double totalAction = Math.Max(6d, (melee ? 11 : 14.5) + modes + handlingCost) + projectileSpeedPremium;
        if (skill.fieldOnly) totalAction *= Tune(WorkshopBalanceTuning.FieldAction);
        else if (skill.WorkshopUtility) totalAction *= Tune(WorkshopBalanceTuning.UtilityAction);
        return totalAction;
    }

    private static double ProjectileSpeedPremium(double speed)
    {
        // 22 grids/s is the baseline. Faster, harder-to-dodge shots pay an accelerating premium.
        double extra = Math.Max(0d, speed / 22d - 1d);
        return 18d * extra + 12d * extra * extra;
    }

    private static double Procs(FormAttack skill, FormMechanic effect)
    {
        if (effect.trigger is "release" or "onKill" || effect.IsPassiveTrigger || effect.Visual == FormVisual.swap) return 1;
        if (skill.flight == null) return Math.Max(1, skill.MeleeStrikes);
        bool hitLike = effect.trigger is "hit" or "everyN" or "lowTargetHp";
        int contacts = effect.IsField && hitLike ? skill.FlightVisual switch
        {
            FormVisual.pierce or FormVisual.split => 4, FormVisual.ricochet => 3, FormVisual.@return => 8, _ => 1
        } : skill.FlightVisual == FormVisual.@return && hitLike ? 2 : 1;
        return Rounds(skill) * contacts;
    }

    internal static double ConditionalHitCostMultiplier(int count) => 1d / Math.Max(2, count);

    private static double ConditionalHitDiscount(FormMechanic effect)
        => effect.trigger == "everyN" ? ConditionalHitCostMultiplier(effect.triggerCount) : 1d;

    private const double MarkTeamReferenceHit = 22d;

    private static double SingleHitDamage(FormAttack skill)
    {
        if (skill == null || skill.damage <= 0f) return 0d;
        double strike = skill.MeleeStrikes > 1 ? skill.damage / (double)skill.MeleeStrikes : skill.damage;
        return strike * (skill.ActionVisual == FormVisual.parry ? 1.25 : 1d);
    }

    private static double MarkEffectiveDamage(FormMechanic effect, double triggerHit)
        => effect.damage + triggerHit * effect.strength;

    private static double EffectCost(FormAttack skill, FormMechanic effect, double cycle, ref string issue, bool isPassive = false, ArenaCompetitiveLimits limits = default, double expectedMarkFlat = 0d, double expectedMarkRatio = 0d, double markTriggerRef = MarkTeamReferenceHit, double damageBonus = 0d, bool enhancedFlightPricing = true)
    {
        double duration = effect.duration, strength = effect.strength, damage = effect.damage;
        if (effect.Visual == FormVisual.shield && duration > limits.ShieldSeconds)
        {
            issue ??= duration >= 1e30 ? "永久护盾不允许参加竞技场，请在魔女小屋设置有限时长。"
                : $"竞技护盾持续时间最多 {limits.ShieldSeconds:0.#} 秒。";
            // Legacy permanent duration is float.MaxValue, not a meaningful pricing horizon.
            if (duration >= 1e30) duration = 30;
        }
        double procs = isPassive ? 1d : Procs(skill, effect);
        double effectiveCycle = cycle;
        double lowHpFreq = 1d;
        if (!isPassive)
        {
            // Every-N effects use the same payload price as Hit, then multiply by 1/N once
            // at the call site. Do not charge or discount their trigger frequency a second time.
            if (effect.trigger == "lowTargetHp")
            {
                lowHpFreq = .25 + .95 * Math.Clamp(effect.triggerParam, .1, .65);
                effectiveCycle = cycle / lowHpFreq;
            }
            else if (effect.trigger == "onKill")
            {
                effectiveCycle = Math.Max(cycle * 3d, 5.5);
                procs = 1d;
            }
        }
        if (effect.Visual is FormVisual.poison or FormVisual.burn)
        {
            // A status refresh is not a second full-duration damage payload. Poison has three
            // shared layers; burn refreshes a single layer. Price both sustained DPS and single-hit tail.
            bool isPoison = effect.Visual == FormVisual.poison;
            double layers = Math.Min(isPoison ? 3d : 1d,
                duration * procs / Math.Max(.01, effectiveCycle));
            double tickInterval = Math.Max(.001, effect.interval);
            double sustained = damage / tickInterval * layers * ReferenceMeleeCycle;
            double tail = damage * TickCount(effect);
            double antiHeal = isPoison
                ? 4d * (ArenaSupportRules.PoisonHealingReduction / .30d)
                    * Math.Min(1d, duration * procs / Math.Max(.01, effectiveCycle)) : 0d;
            double sustainedWeight = isPoison ? .88 : .84;
            double tailWeight = isPoison ? .22 : .18;
            double dotCost = 3.5 + sustainedWeight * DamageCost(sustained) + tailWeight * DamageCost(tail) + antiHeal;
            double coverageCost = isPassive || !enhancedFlightPricing ? 1d : ProjectileEffectTargets(skill, effect);
            return (effect.trigger == "lowTargetHp" && !isPassive ? dotCost * Math.Min(1d, lowHpFreq) : dotCost)
                * coverageCost * WorkshopBalanceTuning.EffectMult(effect);
        }
        if (effect.Visual == FormVisual.mark)
        {
            if (strength > limits.MarkRatio + .00001)
                issue ??= $"竞技标记攻击增伤最多 {limits.MarkRatio * 100:0.#}%";
            // Price mark on the marginal DamageCost tier above the carrier/detonator's base damage,
            // preventing "split weapon + mark" builds from dodging progressive DamageCost tiers while
            // avoiding the old quadratic Curve(/6) blowup past 10 damage.
            double effectiveBonus = MarkEffectiveDamage(effect, markTriggerRef);
            double rel = MarkReliability(skill, effect, effectiveCycle);
            double effectiveProcs = 1d + .90 * (procs - 1d);
            double lowScale = effect.trigger == "lowTargetHp" && !isPassive ? Math.Min(1d, lowHpFreq) : 1d;
            double peakMark = effectiveBonus * rel * Math.Min(effectiveProcs, 2.5d) * lowScale;
            double sustainedMark = effectiveBonus * rel * effectiveProcs * ReferenceMeleeCycle / Math.Max(.01, effectiveCycle);
            double basePeak = Math.Max(Direct(skill), markTriggerRef * .75);
            double baseSustained = Math.Max(Direct(skill) * ReferenceMeleeCycle / Math.Max(.01, effectiveCycle), 10d);
            double marginalPeak = DamageCost(basePeak + peakMark) - DamageCost(basePeak);
            double marginalSustained = DamageCost(baseSustained + sustainedMark) - DamageCost(baseSustained);
            double markLifetime = 1d + .12 * (1d - Math.Exp(-Math.Max(0d, duration / 2.5 - 1d)));
            double markCost = 3.5 + (.34 * marginalPeak + .60 * marginalSustained) * markLifetime;
            double coverageCost = isPassive || !enhancedFlightPricing ? 1d : ProjectileEffectTargets(skill, effect);
            return markCost * coverageCost * WorkshopBalanceTuning.EffectMult(effect);
        }
        double Rate(double reference) => FloorRate(reference / effectiveCycle);
        double MoveRate(double reference) => FloorRate(reference / Math.Max(effectiveCycle, MovementRecovery));
        double Area(double radius)
        {
            double ratio = (effect.Visual == FormVisual.wave ? FormField.WaveOuterRadius(effect.radius) : effect.radius) / radius;
            return ratio * ratio;
        }
        double SupportArea() => .65 + .35 * Area(4);
        double Ticks(double count, double time, double interval)
            => .70 * TickCount(effect) / count + .15 * duration / time + .15 * interval / effect.interval;
        double Coverage() => .85 * Math.Min(1, duration / effectiveCycle) / .75 + .15 * duration / 6;
        double EffectivePulls()
            => (.70 * Math.Min(TickCount(effect), 1d + duration / MovementRecovery) + .30 * (duration / 1.6)) / 1.5;
        bool soft = effect.Visual is FormVisual.blink or FormVisual.swap or FormVisual.cleanse
            or FormVisual.pull or FormVisual.cripple or FormVisual.recall;
        double effectiveDrainHeal = DrainHealingPerCast(skill, strength, expectedMarkFlat, expectedMarkRatio, damageBonus, limits.DrainHeal, enhancedFlightPricing);

        double BombPower()
        {
            bool selfBomb = effect.target == "self";
            bool allyBomb = effect.target == "ally" || effect.trigger == "ally";
            double cadence = selfBomb ? Math.Max(effectiveCycle, duration) : Math.Max(effectiveCycle, duration * .65);
            double fuseExp = duration < 1.8 ? .55 : .25;
            double fuse = Math.Pow(1.8 / Math.Max(.3, duration), fuseExp);
            double carrierFactor = selfBomb ? 1.00 : allyBomb ? .92 : 1d;
            double procScale = selfBomb ? 1d : 1 + .20 * (procs - 1);
            return damage / 20 * (.72 + .28 * Area(1.9)) * FloorRate(2.0 / cadence) * fuse * carrierFactor * procScale;
        }
        (double weight, double power) = effect.Visual switch
        {
            FormVisual.slow => (5.5, strength / .20 * duration / 1.25 * Rate(.9) * (1 + .25 * (procs - 1))),
            FormVisual.blast => (11d, damage / 10 * (.75 + .25 * Area(1.4)) * Rate(2) * procs),
            FormVisual.blink when effect.target == "self"
                => (7.5, strength / 2.0 * FloorRate(1.8 / effectiveCycle, .4) * (1 + .25 * (procs - 1))),
            FormVisual.blink => (7d, strength / 1.75 * MoveRate(2.0)),
            FormVisual.swap => (9d, MoveRate(2.2)),
            FormVisual.shield when effect.IsAllyShield => (9.2, strength / 20 * Rate(2.6) * procs),
            FormVisual.shield => (9.2, strength / 18 * Rate(4) * procs),
            FormVisual.cleanse => (6d, Rate(3.5)),
            FormVisual.ground => (9.2, strength / .25 * duration / 3 * Area(2) * Rate(3.2) * procs),
            FormVisual.pulse => (9.2, damage / 4 * Ticks(4, 2, .5) * Area(1.7) * Rate(3.2) * procs),
            FormVisual.moving => (9.2, damage / 3 * Ticks(4, 2, .5) * Area(1.45) * Rate(3.2) * procs * Math.Sqrt(duration / 2)),
            // Retain a light premium for center hits while scaling outer radius fairly.
            FormVisual.wave => (8.8d, damage / 16 * (.45 + .55 * Area(3.6))
                * (WavePeakWeight + (1d - WavePeakWeight) * FormField.WaveAverageStrength)
                * Math.Pow(.6 / duration, .35) * Rate(3.2) * procs),
            FormVisual.trap => (9.5, damage / 20 * (.45 + .55 * Area(1.4)) * FloorRate(3.2 / effectiveCycle, .4)
                * (.55 + .45 * duration / WorkshopMove.TrapLifetime) * (1 + .25 * (procs - 1))),
            FormVisual.pull => (8d, strength / .5 * EffectivePulls() * Area(2.1) * MoveRate(2.6) * Math.Min(1 + .25 * (procs - 1), Math.Max(1d, effectiveCycle / Math.Max(.01, duration)))),
            FormVisual.heal => (16.5, (double)effect.HealAmount / ArenaSupportRules.DefaultHealAmount * SupportArea() * Rate(8)),
            FormVisual.haste => (11d, strength / .30 * Coverage() * SupportArea()),
            FormVisual.power => (13d, strength / .25 * Coverage() * SupportArea()),
            FormVisual.quick => (14.8, strength / .25 * Coverage() * SupportArea()),
            FormVisual.root => (13d, duration / .55 * Rate(1.5) * procs),
            FormVisual.cripple => (9.5, duration / 1.1 * Rate(2.0) * procs),
            FormVisual.bomb => (8.5, BombPower()),
            FormVisual.drain => (8.5, effectiveDrainHeal / 6 * Rate(1.1)),
            FormVisual.recall => (9.0, (1 + 2.2 * strength) * (.75 + .25 * duration / 2.2) * FloorRate(3.6 / effectiveCycle)),
            FormVisual.taunt => (8.5, duration / 2.0 * Rate(2.8) * (1 + .25 * (procs - 1))),
            FormVisual.silence => (11.0, duration / 1.2 * Rate(2.4) * procs),
            FormVisual.chill => (7.2, (strength > 0 ? strength : .30) / .30 * duration / 2.2 * Rate(1.4) * (1 + .25 * (procs - 1))),
            FormVisual.freeze => (15.5, duration / .85 * Rate(2.2) * procs),
            FormVisual.tether => (13.5, duration / 2.5 * (3.5 / Math.Max(1.5, effect.radius > 0 ? effect.radius : 3.2)) * Rate(2.6) * procs),
            FormVisual.purge => (8.4, Rate(3.2) * (1 + .20 * (procs - 1))),
            FormVisual.reflect => (12.5, duration / 1.0 * Rate(4.0)),
            FormVisual.blind => (8.0, duration / 1.8 * Rate(2.2) * (1 + .25 * (procs - 1))),
            FormVisual.fear => (12.0, duration / 1.0 * Rate(2.4) * procs),
            FormVisual.stealth => (11.5, (1 + 1.4 * strength) * duration / 2.2 * Rate(4.2)),
            FormVisual.conductive => (5.5, duration / 3.0 * Rate(1.8) * (1 + .20 * (procs - 1))),
            FormVisual.oiled => (6.0, duration / 3.0 * Rate(1.8) * (1 + .20 * (procs - 1))),
            FormVisual.thorns => (10.5, (strength > 0 ? strength : .35) / .35 * duration / 2.8 * Rate(4.0)),
            FormVisual.soul_link => (9.5, (strength > 0 ? strength : .50) / .50 * duration / 3.5 * Rate(4.5)),
            FormVisual.stasis => (12.0, duration / 1.8 * Rate(4.8)),
            FormVisual.magnetize => (8.8, duration / 2.5 * Area(3.0) * Rate(3.2)),
            FormVisual.contagion => (8.2, duration / 3.5 * (.65 + .35 * Area(2.5)) * Rate(2.8)),
            _ => (0d, 0d)
        };
        issue ??= effect.Visual switch
        {
            FormVisual.blast or FormVisual.bomb when damage > limits.BlastDamage || effect.radius > limits.BlastRadius
                => $"竞技爆炸最多 {limits.BlastDamage:0.#} 伤害、{limits.BlastRadius:0.##} 格半径",
            FormVisual.trap when damage > limits.TrapDamage || effect.radius > limits.TrapRadius
                => $"竞技陷阱最多 {limits.TrapDamage:0.#} 伤害、{limits.TrapRadius:0.##} 格半径",
            FormVisual.blast when skill.fieldAtAim && skill.distance > limits.AimedRange
                => $"竞技瞄准爆炸施法距离最多 {limits.AimedRange:0.##} 格",
            FormVisual.heal when effect.HealAmount > limits.Heal + .00001f || effect.radius > limits.SupportRadius
                => $"竞技治疗上限为 {limits.Heal:0.#} HP 和 {limits.SupportRadius:0.##} 格",
            FormVisual.haste when strength > limits.Haste + .00001 || effect.radius > limits.SupportRadius
                => $"竞技移速增益上限为 {limits.Haste * 100:0.#}% 和 {limits.SupportRadius:0.##} 格",
            FormVisual.power when strength > limits.Power + .00001 || effect.radius > limits.SupportRadius
                => $"竞技伤害增益上限为 {limits.Power * 100:0.#}% 和 {limits.SupportRadius:0.##} 格",
            FormVisual.quick when strength > ArenaSupportRules.AttackRateBonus(limits.AttackTimeReduction) + .00001 || effect.radius > limits.SupportRadius
                => $"竞技攻击用时最多缩短 {limits.AttackTimeReduction * 100:0.#}%，半径最多 {limits.SupportRadius:0.##} 格",
            FormVisual.root when duration > limits.RootSeconds => $"竞技单次定身最多 {limits.RootSeconds:0.##} 秒",
            FormVisual.cripple when duration > limits.CrippleSeconds => $"竞技单次沉重最多 {limits.CrippleSeconds:0.##} 秒",
            FormVisual.drain when strength > limits.DrainRatio + .00001 => $"竞技吸血比例最多 {limits.DrainRatio * 100:0.#}%",
            FormVisual.recall when strength > limits.RecallRatio + .00001 => $"竞技回溯返还生命最多 {limits.RecallRatio * 100:0.#}%",
            _ => null
        };
        double lifetime = effect.Visual == FormVisual.shield
            ? ShieldLifetimeFactor(duration, effect.IsAllyShield ? 3d : 2.5) : 1d;
        double cost = (soft ? 3d : 3.5) + weight * (soft ? SoftCurve(power) : Curve(power)) * lifetime;
        if (effect.Visual is FormVisual.root or FormVisual.cripple)
        {
            double recovery = effect.Visual == FormVisual.root ? RootRecovery : CrippleRecovery;
            double reference = effect.Visual == FormVisual.root ? 1.5 : 2d;
            double durationReference = effect.Visual == FormVisual.root ? .55 : 1.1;
            double protectedPower = duration / durationReference * FloorRate(reference / (duration + recovery));
            double protectedCost = (soft ? 3d : 3.5) + weight * (soft ? SoftCurve(protectedPower) : Curve(protectedPower));
            // Cap the price AFTER conditional discounts: many hits must not pay for blocked controls,
            // and an Every-N gate must not discount the already-capped activation rate a second time.
            cost = Math.Min(cost, protectedCost / ConditionalHitDiscount(effect));
        }
        if (effect.Visual is FormVisual.blast or FormVisual.pulse or FormVisual.moving or FormVisual.wave or FormVisual.trap or FormVisual.bomb)
        {
            // Even a point-sized field overlaps the victim's collision disk. Area may add value,
            // but it must never erase the cost of damaging one target.
            double payload = damage * (effect.Visual is FormVisual.pulse or FormVisual.moving ? TickCount(effect) : 1d);
            double singleTarget = .35 * DamageCost(payload) + .65 * DamageCost(payload * procs * ReferenceMeleeCycle / Math.Max(.01, effectiveCycle));
            cost = Math.Max(cost, 3.5 + singleTarget);
        }
        return cost * (isPassive || !enhancedFlightPricing ? 1d : ProjectileEffectTargets(skill, effect))
            * WorkshopBalanceTuning.EffectMult(effect);
    }

    private static double ShieldLifetimeFactor(double duration, double reference)
        => duration <= reference ? Math.Max(.45, duration / reference)
            : 1d + .35 * (1d - Math.Exp(-(duration / reference - 1d) / 2d));

    private static double MarkReliability(FormAttack skill, FormMechanic effect, double cycle)
    {
        double gap = skill.MeleeStrikes > 1 ? skill.active / skill.MeleeStrikes
            : skill.HasBurst ? skill.burstInterval : cycle;
        // Short marks can still be consumed by another skill or teammate; keep a realistic reliability floor.
        return Math.Clamp(effect.duration / Math.Max(.01, gap), .20, 1d);
    }

    private static double DrainHealingPerCast(FormAttack skill, double ratio, double markFlat, double markRatio, double bonus, double cap, bool enhancedFlightPricing = true)
    {
        int strikes = Math.Max(1, skill.MeleeStrikes), rounds = Rounds(skill);
        double heal = 0d;
        double HitHeal(double hit) => Math.Min(Math.Max(0d, cap), (hit * (1d + markRatio) + markFlat) * (1d + bonus) * ratio);
        if (skill.FlightVisual == FormVisual.@return)
            heal = (enhancedFlightPricing ? 4d : 1d) * rounds * (HitHeal(skill.damage) + HitHeal(skill.damage * .6));
        else if (enhancedFlightPricing && skill.FlightVisual == FormVisual.ricochet)
            heal = rounds * (HitHeal(skill.damage) + HitHeal(skill.damage * .72) + HitHeal(skill.damage * .72 * .72));
        else
            heal = strikes * rounds * HitHeal(skill.damage * (skill.ActionVisual == FormVisual.parry ? 1.25 : 1d) / strikes);
        return heal;
    }

    private static double TickCount(FormMechanic effect) => Math.Floor(effect.duration / (double)effect.interval + .00001);

    private static double WindowDamage(FormAttack skill, double scale, double minimumHold = 0d, double markTriggerRef = MarkTeamReferenceHit)
    {
        // Count pre-positioned fields, both legs of a returning shot, and adjacent casts conservatively.
        double castCycle = Cycle(skill) * scale + minimumHold;
        double casts = 1 + Math.Floor(BurstWindow / castCycle + .00001);
        double direct = Direct(skill);
        if (skill.HasBurst)
            direct *= Math.Min(1, (1 + Math.Floor(BurstWindow / (skill.burstInterval * scale))) / Rounds(skill));
        if (skill.MeleeStrikes > 1)
            direct *= Math.Min(1, (1 + Math.Floor(BurstWindow * skill.MeleeStrikes / (skill.active * scale))) / skill.MeleeStrikes);
        double burst = direct * casts;
        foreach (FormMechanic effect in skill.effects ?? Array.Empty<FormMechanic>())
        {
            if (effect == null || effect.trigger == "onKill") continue;
            double payload = effect.Visual == FormVisual.mark ? MarkEffectiveDamage(effect, markTriggerRef) : effect.damage;
            if (payload <= 0d) continue;
            double procs = Procs(skill, effect);
            double count = effect.Visual switch
            {
                FormVisual.trap => 1d,
                FormVisual.bomb => effect.duration <= BurstWindow + .05 ? 1d : .5d,
                FormVisual.poison => Math.Min(TickCount(effect), 1 + Math.Floor(BurstWindow / effect.interval)) *
                    Math.Clamp(Math.Ceiling(effect.duration * procs / castCycle), 1, 3),
                FormVisual.burn => Math.Min(TickCount(effect), 1 + Math.Floor(BurstWindow / effect.interval)),
                FormVisual.pulse or FormVisual.moving => Math.Min(TickCount(effect), 1 + Math.Floor(BurstWindow / effect.interval))
                    * Math.Max(casts, Math.Ceiling(effect.duration / castCycle)) * procs,
                FormVisual.wave => Math.Max(casts, Math.Ceiling(effect.duration / castCycle)) * procs,
                FormVisual.mark => Math.Max(1, Math.Min(procs, 2)) * casts,
                _ => procs * casts
            };
            if (effect.trigger == "everyN")
                count *= Math.Min(1d, Math.Max(.5d, casts * procs / Math.Max(2, effect.triggerCount)) / Math.Max(1d, casts * procs));
            else if (effect.trigger == "lowTargetHp")
                count *= .35 + .75 * Math.Clamp(effect.triggerParam, .1, .65);
            burst += payload * count;
        }
        return burst;
    }
}
