using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

internal enum FormVisual : byte
{
    none, poison, burn, slow, root, mark, shield, cleanse,
    ground, pulse, wave, trap, moving, pull, blast,
    dash, multi, delayed, parry, charge, pierce, ricochet, split, @return, homing,
    blink, swap, heal, haste, power, quick,
    cripple, bomb, drain, recall,
    bloodpact, whiffbacklash, vulnerable, friendlyfire,
    taunt, silence, chill, freeze, tether, purge, reflect,
    blind, fear, stealth, conductive, oiled, thorns, soul_link, stasis, magnetize, contagion
}

internal static class ArenaSupportRules
{
    internal const float PoisonHealingReduction = .30f;
    internal const float DefaultHealAmount = 36f, HealthPackHealAmount = 36f, HealRadius = 4f;
    internal const float ArenaHealCap = 63f, MaxHealAmount = 180f;
    internal const float LegacyHealReferenceHealth = 180f;
    internal const float BuffSeconds = 6f, MoveBonus = .30f, DamageBonus = .25f, AttackTimeReduction = .20f;
    internal const float BuffRadius = 4f, PickupRadius = 4f;
    internal const int PickupStackLimit = 4;
    internal const float PickupMoveCap = .40f, PickupDamageCap = .50f, PickupAttackTimeReductionCap = .40f;
    internal const float MaxAttackTimeReduction = .90f;

    internal static float DefaultFraction(FormVisual visual) => visual switch
    {
        FormVisual.haste => MoveBonus,
        FormVisual.power => DamageBonus,
        FormVisual.quick => AttackTimeReduction,
        _ => 0
    };

    internal static float AttackRateBonus(float timeReduction) => timeReduction / (1f - timeReduction);

    internal static float TimeReduction(float attackRateBonus) => attackRateBonus / (1f + attackRateBonus);

    internal static float TimeScale(float attackRateBonus) => 1f / (1f + attackRateBonus);
}

[Serializable]
internal sealed class FormMechanic
{
    public string kind, trigger, target;
    public int moveDirection, triggerCount;
    public float duration, radius, interval, damage, strength, healAmount, triggerParam, triggerCooldown;
    internal int WorkshopNodeId { get; set; }
    internal int WorkshopTriggerNodeId { get; set; }
    internal FormVisual Visual => FormVisuals.Kind(kind);
    internal bool IsAllyShield => Visual == FormVisual.shield && target == "ally";
    internal bool IsField => Visual is >= FormVisual.ground and <= FormVisual.blast;
    internal bool IsPositionEffect => Visual is FormVisual.blink or FormVisual.swap;
    internal bool IsPact => Visual is >= FormVisual.bloodpact and <= FormVisual.friendlyfire;
    internal bool IsPassiveTrigger => trigger is "onDodge" or "onShieldBreak" or "lowSelfHp" or "onHurtN";
    internal bool IsConditionalHitTrigger => trigger is "everyN" or "lowTargetHp";
    internal bool HitsAlly => IsAllyShield || trigger == "ally";
    internal float HealAmount => healAmount != 0f ? healAmount : strength * ArenaSupportRules.LegacyHealReferenceHealth;

    internal void Validate(bool ranged, bool passive = false, bool tdAttack = false)
    {
        FormVisual visual = Visual;
        if (trigger == "everyN" && (triggerCount < 2 || triggerCount > 8))
            throw new InvalidDataException("累计命中次数需要在 2 到 8 之间。");
        if (trigger == "onHurtN" && (triggerCount < 2 || triggerCount > 8))
            throw new InvalidDataException("受击累计次数需要在 2 到 8 之间。");
        if (trigger == "lowTargetHp" && !Within(triggerParam, .10f, .60f))
            throw new InvalidDataException("目标低血阈值需要在 10% 到 60% 之间。");
        if (trigger == "lowSelfHp" && (!Within(triggerParam, .15f, .65f) || !Within(triggerCooldown, 6f, 25f)))
            throw new InvalidDataException("自身低血参数无效。");
        bool hitLike = trigger is "hit" or "everyN" or "lowTargetHp";
        bool selfTrigger = passive || trigger is "release" or "onKill" or "onDodge" or "onShieldBreak" or "lowSelfHp" or "onHurtN"
            || (ranged && trigger == "catch");
        if (IsPositionEffect)
        {
            bool contact = hitLike || trigger == "ally";
            bool supported = visual == FormVisual.swap ? contact && target == "hit"
                : (target == "hit" && contact || target == "self" &&
                    (contact || selfTrigger || ranged && trigger == "impact"))
                  && moveDirection >= 0 && moveDirection <= (target == "hit" ? 3 : 1)
                  && Within(strength, .1f, 12f);
            if (!supported) throw new InvalidDataException("瞬移或换位的端口或参数无效。");
            return;
        }
        if (visual is >= FormVisual.heal and <= FormVisual.quick)
        {
            bool validSupport = visual == FormVisual.heal
                ? (healAmount == 0f ? Within(strength, .01f, 1f)
                    : Within(healAmount, 1f, float.MaxValue)) && Within(radius, .1f, 30f)
                : Within(duration, .1f, 30f) && (radius == 0f || Within(radius, .1f, 30f)) &&
                    (visual == FormVisual.quick
                        ? Within(strength, ArenaSupportRules.AttackRateBonus(.01f),
                            ArenaSupportRules.AttackRateBonus(ArenaSupportRules.MaxAttackTimeReduction))
                        : Within(strength, .01f, 1f));
            if (!(trigger == "release" || trigger == "onKill" || passive ||
                  tdAttack && visual == FormVisual.heal && (hitLike || trigger is "impact" or "ally")) || !validSupport)
                throw new InvalidDataException("辅助效果参数无效。");
            return;
        }
        if (visual is FormVisual.cripple or FormVisual.bomb or FormVisual.drain or FormVisual.recall
            or >= FormVisual.bloodpact and <= FormVisual.friendlyfire)
        {
            bool validNew = visual switch
            {
                FormVisual.cripple => hitLike && string.IsNullOrEmpty(target) && Within(duration, .001f, 30f),
                FormVisual.bomb => (hitLike && string.IsNullOrEmpty(target)
                        || trigger == "ally" && target is null or "" or "ally"
                        || selfTrigger && target == "self")
                    && Within(duration, .3f, 10f) && Within(radius, .1f, 30f) && Within(damage, 0f, float.MaxValue),
                FormVisual.drain => hitLike && string.IsNullOrEmpty(target) && Within(strength, .01f, 1f),
                FormVisual.recall => selfTrigger && target is null or "" or "self"
                    && Within(duration, .5f, 6f) && Within(strength, 0f, 1f),
                FormVisual.bloodpact => !passive && trigger == "release" && target is null or "" or "self" && Within(strength, .05f, .25f),
                FormVisual.whiffbacklash => !passive && trigger == "release" && target is null or "" or "self" && Within(duration, .8f, 3f),
                FormVisual.vulnerable => !passive && trigger == "release" && target is null or "" or "self"
                    && Within(strength, .15f, .60f) && Within(duration, 1.2f, 6f),
                FormVisual.friendlyfire => !passive && trigger == "release" && target is null or "" or "self",
                _ => false
            };
            if (!validNew)
                throw new InvalidDataException("新效果参数无效。");
            return;
        }
        if (visual is >= FormVisual.taunt and <= FormVisual.contagion)
        {
            bool validAtomic = visual switch
            {
                FormVisual.taunt => (hitLike || selfTrigger) && Within(duration, .5f, 5f)
                    && (radius == 0f || Within(radius, .5f, 12f)),
                FormVisual.silence => hitLike && Within(duration, .4f, 4f),
                FormVisual.chill => hitLike && Within(duration, .5f, 8f) && Within(strength, .05f, .65f),
                FormVisual.freeze => hitLike && Within(duration, .3f, 3.5f),
                FormVisual.tether => hitLike && Within(duration, 1.5f, 6f) && Within(radius, 2f, 6f),
                FormVisual.purge => hitLike,
                FormVisual.reflect => selfTrigger && target is null or "" or "self" && Within(duration, .4f, 2.5f),
                FormVisual.blind => hitLike && Within(duration, .8f, 5f),
                FormVisual.fear => hitLike && Within(duration, .4f, 3f),
                FormVisual.stealth => selfTrigger && target is null or "" or "self"
                    && Within(duration, .8f, 5f) && Within(strength, 0f, .5f),
                FormVisual.conductive => hitLike && Within(duration, 1.5f, 8f),
                FormVisual.oiled => hitLike && Within(duration, 1.5f, 8f),
                FormVisual.thorns => selfTrigger && target is null or "" or "self"
                    && Within(duration, 1f, 6f) && Within(strength, .1f, .65f),
                FormVisual.soul_link => (hitLike || trigger == "ally" || selfTrigger)
                    && Within(duration, 1.5f, 8f) && Within(strength, .15f, .6f),
                FormVisual.stasis => (hitLike || trigger == "ally" || selfTrigger) && Within(duration, .6f, 4f),
                FormVisual.magnetize => (hitLike || selfTrigger)
                    && Within(duration, 1f, 6f) && Within(radius, 1.5f, 6f),
                FormVisual.contagion => hitLike && Within(duration, 2f, 8f)
                    && (radius == 0f || Within(radius, 1.5f, 4.5f)),
                _ => false
            };
            if (!validAtomic)
                throw new InvalidDataException("扩展原子机制参数无效。");
            return;
        }
        bool valid = visual is >= FormVisual.poison and <= FormVisual.blast
            && (hitLike || selfTrigger || ranged && trigger == "impact")
            && (visual == FormVisual.shield ? target is null or "" or "self" or "ally" : string.IsNullOrEmpty(target))
            && (IsAllyShield ? ranged && trigger == "hit"
                : visual is FormVisual.shield or FormVisual.cleanse ? selfTrigger
                : IsField ? trigger != "catch" : hitLike)
            && Within(duration, 0f, float.MaxValue) && Within(radius, 0f, float.MaxValue) && Within(interval, 0f, float.MaxValue)
            && Within(damage, 0f, float.MaxValue) && Within(strength, 0f, float.MaxValue);
        if (visual is not (FormVisual.cleanse or FormVisual.blast))
            valid &= Within(duration, .001f, float.MaxValue);
        if (IsField)
            valid &= Within(radius, .001f, float.MaxValue);
        if (visual is FormVisual.poison or FormVisual.burn or FormVisual.pulse or FormVisual.moving or FormVisual.pull)
            valid &= Within(interval, .001f, duration);
        if (visual is FormVisual.poison or FormVisual.burn or FormVisual.mark or FormVisual.blast
            or FormVisual.pulse or FormVisual.wave or FormVisual.trap or FormVisual.moving)
            valid &= Within(damage, 0f, float.MaxValue);
        if (visual is FormVisual.slow or FormVisual.ground or FormVisual.mark)
            valid &= Within(strength, 0f, 1f);
        if (visual is FormVisual.shield or FormVisual.pull)
            valid &= Within(strength, 0f, float.MaxValue);
        if (!valid)
            throw new InvalidDataException("形态效果参数无效。");
    }

    internal static bool Within(float value, float low, float high) => value >= low && value <= high;
}

internal static class FormVisuals
{
    internal static bool IsDamageField(FormVisual kind) => kind is FormVisual.pulse or FormVisual.moving;

    internal static FormVisual Kind(string name)
        => Enum.TryParse(name, out FormVisual value) && value.ToString() == name && value <= FormVisual.contagion
            ? value : FormVisual.none;
}

internal sealed class FormStatusSet
{
    internal sealed class Entry
    {
        internal FormMechanic Effect;
        internal FormCombatWorld.Caster Source;
        internal FormAttack Skill;
        internal bool Ranged;
        internal double Until, Next, PassedAt;
        internal float Shield, AnchorHealth;
        internal Vector2 Anchor;
        internal uint VisualId;
        internal byte SourceTeam;
        internal bool FriendlyToCarrier;
        internal int Stacks;
        internal ulong LinkedActorId;
    }

    private readonly List<Entry> entries = new();

    internal Entry Apply(FormMechanic effect, NetworkFox source, double now, byte sourceTeam = 0)
        => Apply(effect, new FormCombatWorld.Caster(source != null ? source.CombatId : FormCombatWorld.NoActor,
            sourceTeam, player: source), now, sourceTeam);

    internal Entry Apply(FormMechanic effect, FormCombatWorld.Caster source, double now, byte sourceTeam = 0)
    {
        FormVisual kind = effect.Visual;
        // Separate contract nodes stack; recasting the same node refreshes its own duration.
        bool independent = kind is >= FormVisual.haste and <= FormVisual.quick || kind == FormVisual.vulnerable;
        Entry chosen = null;
        int layers = 0;
        foreach (Entry entry in entries)
        {
            if (entry.Effect.Visual != kind || entry.Until <= now ||
                independent && (entry.Source.Id != source.Id || entry.Effect != effect))
                continue;
            layers++;
            if (chosen == null || entry.Until < chosen.Until)
                chosen = entry;
        }
        int limit = kind == FormVisual.poison ? 3 : 1;
        if (layers < limit)
        {
            chosen = new Entry { Next = now + effect.interval, Stacks = 1 };
            entries.Add(chosen);
        }
        else if (kind is FormVisual.bomb or FormVisual.recall)
        {
            // Keep the active countdown so repeated casts do not indefinitely delay detonation or recall.
            return chosen;
        }
        else if (kind == FormVisual.burn)
        {
            chosen.Next = Math.Min(chosen.Next, now + effect.interval);
        }
        else if (kind == FormVisual.chill)
        {
            chosen.Stacks = Math.Min(3, chosen.Stacks + 1);
            chosen.Next = now + effect.interval;
        }
        else if (kind != FormVisual.poison)
        {
            if ((kind is FormVisual.slow or FormVisual.shield) && chosen.Effect.strength > effect.strength)
                return chosen;
            chosen.Next = now + effect.interval;
        }
        else
        {
            chosen.Next = Math.Min(chosen.Next, now + effect.interval);
        }
        chosen.Effect = effect;
        chosen.Source = source;
        chosen.SourceTeam = sourceTeam;
        chosen.Until = now + effect.duration;
        chosen.Shield = effect.strength;
        chosen.PassedAt = -1d;
        chosen.FriendlyToCarrier = kind == FormVisual.bomb && effect.target is "self" or "ally";
        return chosen;
    }

    internal bool HasVisual(FormVisual kind, double now)
    {
        foreach (Entry entry in entries)
            if (entry.Effect.Visual == kind && entry.Until > now)
                return true;
        return false;
    }

    internal int RemoveVisual(FormVisual kind, Action<Entry> stop)
    {
        int removed = 0;
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            if (entries[i].Effect.Visual != kind) continue;
            stop?.Invoke(entries[i]);
            entries.RemoveAt(i);
            removed++;
        }
        return removed;
    }

    internal bool CastBlocked(double now)
    {
        foreach (Entry entry in entries)
            if (entry.Until > now && entry.Effect.Visual is FormVisual.silence or FormVisual.freeze or FormVisual.stasis)
                return true;
        return false;
    }

    internal bool IsStasis(double now) => HasVisual(FormVisual.stasis, now);
    internal bool IsStealthed(double now) => HasVisual(FormVisual.stealth, now);
    internal bool IsBlinded(double now) => HasVisual(FormVisual.blind, now);
    internal bool IsReflectActive(double now) => HasVisual(FormVisual.reflect, now);

    internal bool IsMagnetized(double now, out float radius)
    {
        radius = 0f;
        foreach (Entry entry in entries)
        {
            if (entry.Until > now && entry.Effect.Visual == FormVisual.magnetize)
            {
                radius = Mathf.Max(radius, entry.Effect.radius > 0f ? entry.Effect.radius : 3.5f);
                return true;
            }
        }
        return false;
    }

    internal float ChillFactor(double now)
    {
        float maxChill = 0f;
        foreach (Entry entry in entries)
            if (entry.Until > now && entry.Effect.Visual == FormVisual.chill)
                maxChill = Mathf.Max(maxChill, entry.Effect.strength > 0f ? entry.Effect.strength : .30f);
        return maxChill;
    }

    internal float ThornsRatio(double now)
    {
        float ratio = 0f;
        foreach (Entry entry in entries)
            if (entry.Until > now && entry.Effect.Visual == FormVisual.thorns)
                ratio = Mathf.Max(ratio, entry.Effect.strength > 0f ? entry.Effect.strength : .35f);
        return ratio;
    }

    internal bool TryGetTauntSource(double now, out NetworkFox taunter)
    {
        taunter = null;
        foreach (Entry entry in entries)
        {
            if (entry.Until > now && entry.Effect.Visual == FormVisual.taunt && entry.Source.Player != null && entry.Source.Player.ArenaAlive)
            {
                taunter = entry.Source.Player;
                return true;
            }
        }
        return false;
    }

    internal bool TryGetFearAnchor(double now, out Vector2 anchor)
    {
        anchor = default;
        foreach (Entry entry in entries)
        {
            if (entry.Until > now && entry.Effect.Visual == FormVisual.fear)
            {
                anchor = entry.Source.Player != null && entry.Source.Player.IsSpawned ? entry.Source.Player.TrialPosition : entry.Anchor;
                return true;
            }
        }
        return false;
    }

    internal bool TryGetTether(double now, out Entry tether)
    {
        tether = null;
        foreach (Entry entry in entries)
        {
            if (entry.Until > now && entry.Effect.Visual == FormVisual.tether)
            {
                tether = entry;
                return true;
            }
        }
        return false;
    }

    internal bool TryGetSoulLink(double now, out Entry link)
    {
        link = null;
        foreach (Entry entry in entries)
        {
            if (entry.Until > now && entry.Effect.Visual == FormVisual.soul_link)
            {
                link = entry;
                return true;
            }
        }
        return false;
    }

    internal bool TryGetContagion(double now, out Entry contagion)
    {
        contagion = null;
        foreach (Entry entry in entries)
        {
            if (entry.Until > now && entry.Effect.Visual == FormVisual.contagion)
            {
                contagion = entry;
                return true;
            }
        }
        return false;
    }

    internal void CollectContagiousDebuffs(double now, List<Entry> output)
    {
        output.Clear();
        foreach (Entry entry in entries)
        {
            if (entry.Until <= now) continue;
            if (entry.Effect.Visual is FormVisual.poison or FormVisual.burn or FormVisual.slow or FormVisual.chill or FormVisual.vulnerable)
                output.Add(entry);
        }
    }

    // Removes positive buffs and shields WITHOUT triggering onShieldBreak.
    internal int PurgePositive(double now, Action<Entry> stop)
    {
        int removed = 0;
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            Entry entry = entries[i];
            if (entry.Until <= now) continue;
            if (entry.Effect.Visual is FormVisual.shield or FormVisual.haste or FormVisual.power or FormVisual.quick
                or FormVisual.thorns or FormVisual.stealth or FormVisual.reflect)
            {
                stop?.Invoke(entry);
                entries.RemoveAt(i);
                removed++;
            }
        }
        return removed;
    }

    internal float ConsumeStealth(double now, Action<Entry> stop)
    {
        float bonus = 0f;
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            Entry entry = entries[i];
            if (entry.Effect.Visual != FormVisual.stealth) continue;
            if (entry.Until > now)
                bonus = Mathf.Max(bonus, entry.Effect.strength);
            stop?.Invoke(entry);
            entries.RemoveAt(i);
        }
        return bonus;
    }

    internal bool HasBomb(double now)
    {
        foreach (Entry entry in entries)
            if (entry.Effect.Visual == FormVisual.bomb && entry.Until > now)
                return true;
        return false;
    }

    internal bool TryPeekPassableBomb(double now, double passCooldown, out Entry bomb)
    {
        bomb = null;
        for (int i = 0; i < entries.Count; i++)
        {
            Entry entry = entries[i];
            if (entry.Effect.Visual != FormVisual.bomb || entry.Until <= now) continue;
            if (entry.PassedAt >= 0d && now - entry.PassedAt < passCooldown) continue;
            if (bomb == null || entry.Until < bomb.Until) bomb = entry;
        }
        return bomb != null;
    }

    internal bool TryExtractBomb(double now, double passCooldown, out Entry bomb)
    {
        int best = -1;
        for (int i = 0; i < entries.Count; i++)
        {
            Entry entry = entries[i];
            if (entry.Effect.Visual != FormVisual.bomb || entry.Until <= now) continue;
            if (entry.PassedAt >= 0d && now - entry.PassedAt < passCooldown) continue;
            if (best < 0 || entry.Until < entries[best].Until) best = i;
        }
        if (best < 0) { bomb = null; return false; }
        bomb = entries[best];
        entries.RemoveAt(best);
        return true;
    }

    internal void ReceiveBomb(Entry bomb) => entries.Add(bomb);

    internal void RemoveSources(Func<ulong, bool> active, Action<Entry> stop)
    {
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            if (active(entries[i].Source.Id)) continue;
            stop(entries[i]);
            entries.RemoveAt(i);
        }
    }

    internal void Tick(double now, Action<Entry> tick, Action<Entry> stop, Action<Entry> expire = null)
    {
        foreach (Entry entry in entries.ToArray())
        {
            if (entry.Effect.Visual is FormVisual.poison or FormVisual.burn)
            {
                while (entry.Next <= now && entry.Next <= entry.Until + .00001 && entries.Contains(entry))
                {
                    tick(entry);
                    entry.Next += entry.Effect.interval;
                }
            }
            if (entry.Until <= now && entries.Remove(entry))
            {
                expire?.Invoke(entry);
                stop(entry);
            }
        }
    }

    internal float HealingMultiplier(double now)
    {
        foreach (Entry entry in entries)
            if (entry.Effect.Visual == FormVisual.poison && entry.Until > now)
                return 1f - ArenaSupportRules.PoisonHealingReduction;
        return 1f;
    }

    internal bool DodgeBlocked(double now)
    {
        foreach (Entry entry in entries)
            if (entry.Until > now && entry.Effect.Visual is FormVisual.cripple or FormVisual.whiffbacklash or FormVisual.freeze or FormVisual.stasis)
                return true;
        return false;
    }

    internal float ShieldState(double now, out float potency, out float remaining)
    {
        potency = remaining = 0f;
        foreach (Entry entry in entries)
            if (entry.Until > now && entry.Effect.Visual == FormVisual.shield)
            { potency = entry.Effect.strength; remaining = (float)(entry.Until - now); return entry.Shield; }
        return 0f;
    }

    internal void DescribeActive(double now, List<string> output)
    {
        foreach (Entry entry in entries)
        {
            if (entry.Until <= now) continue;
            float rem = (float)(entry.Until - now);
            string kind = entry.Effect.Visual.ToString();
            if (entry.Effect.Visual == FormVisual.shield)
                output.Add($"shield({entry.Shield:0}HP, {rem:0.0}s)");
            else if (entry.Stacks > 1)
                output.Add($"{kind}x{entry.Stacks}({rem:0.0}s)");
            else
                output.Add($"{kind}({rem:0.0}s)");
        }
    }

    internal bool Has(FormVisual visual, double now) => entries.Exists(entry => entry.Effect.Visual == visual && entry.Until > now);

    internal float Movement(double now)
    {
        float slow = 0f;
        foreach (Entry entry in entries)
        {
            if (entry.Until <= now)
                continue;
            if (entry.Effect.Visual is FormVisual.root or FormVisual.freeze or FormVisual.stasis)
                return 0f;
            if (entry.Effect.Visual == FormVisual.slow)
                slow = Mathf.Max(slow, entry.Effect.strength);
            else if (entry.Effect.Visual == FormVisual.whiffbacklash)
                slow = Mathf.Max(slow, .55f);
        }
        return 1f - slow;
    }

    internal float VulnerableBonus(double now)
    {
        float bonus = 0f;
        foreach (Entry entry in entries)
            if (entry.Until > now && entry.Effect.Visual == FormVisual.vulnerable)
                bonus += entry.Effect.strength;
        return bonus;
    }

    internal float Bonus(FormVisual kind, double now)
    {
        float bonus = 0f;
        foreach (Entry entry in entries)
            if (entry.Effect.Visual == kind && entry.Until > now)
                bonus = Mathf.Max(bonus, entry.Effect.strength);
        return bonus;
    }

    internal float Damage(float damage, double now, bool direct, Action<Entry> stop, float multiplier = 1f, byte attackerTeam = 0)
        => Damage(damage, now, direct, stop, out _, multiplier, attackerTeam);

    internal float Damage(float damage, double now, bool direct, Action<Entry> stop, out bool shieldBroken, float multiplier = 1f, byte attackerTeam = 0, bool isBlast = false)
    {
        shieldBroken = false;
        if (damage <= 0f)
            return 0f;
        if (IsStasis(now))
            return 0f;
        float baseDamage = damage;
        // Freeze shatter: heavy direct hit (>=16) or blast shatters freeze for 1.5x damage.
        bool shattered = false;
        if ((direct && baseDamage >= 16f) || isBlast)
        {
            for (int i = entries.Count - 1; i >= 0; i--)
            {
                if (entries[i].Until > now && entries[i].Effect.Visual == FormVisual.freeze)
                {
                    shattered = true;
                    stop(entries[i]);
                    entries.RemoveAt(i);
                }
            }
        }
        if (shattered)
            damage *= 1.5f;
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            Entry entry = entries[i];
            if (entry.Until <= now || entry.Effect.Visual != FormVisual.mark || !direct)
                continue;
            // Allow the caster and any teammate (same team) to detonate the mark for bonus damage.
            if (entry.SourceTeam != 0 && attackerTeam != entry.SourceTeam)
                continue;
            damage += entry.Effect.damage + baseDamage * entry.Effect.strength;
            entries.RemoveAt(i);
            stop(entry);
        }
        // Apply the attack bonus and any pact vulnerability including consumed marks before shields absorb it.
        damage *= multiplier * (1f + VulnerableBonus(now));
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            Entry entry = entries[i];
            if (entry.Until <= now || entry.Effect.Visual != FormVisual.shield)
                continue;
            float absorbed = Mathf.Min(damage, entry.Shield);
            damage -= absorbed;
            entry.Shield -= absorbed;
            if (entry.Shield <= 0f)
            {
                shieldBroken = true;
                entries.RemoveAt(i);
                stop(entry);
            }
        }
        return damage;
    }

    internal void Clear(Action<Entry> stop, bool negativeOnly = false)
    {
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            if (negativeOnly && (entries[i].Effect.Visual is FormVisual.shield or FormVisual.recall
                or FormVisual.vulnerable or FormVisual.whiffbacklash
                or FormVisual.reflect or FormVisual.stealth or FormVisual.thorns or FormVisual.stasis
                || entries[i].Effect.Visual == FormVisual.bomb && entries[i].FriendlyToCarrier
                || entries[i].Effect.Visual is >= FormVisual.haste and <= FormVisual.quick))
                continue;
            stop(entries[i]);
            entries.RemoveAt(i);
        }
    }
}

internal sealed class FormField
{
    private const float WaveRangeMultiplier = 3f;
    private const float WaveCoreFraction = .25f;
    private const float WaveMinStrength = .35f;
    // Area-weighted mean of the flat center (1.0) and linear falloff (1.0 -> WaveMinStrength) used by WaveStrength.
    internal const double WaveAverageStrength = WaveMinStrength
        + (1d - WaveMinStrength) * (1d + WaveCoreFraction + (double)WaveCoreFraction * WaveCoreFraction) / 3d;

    internal FormCombatWorld.Caster Owner;
    internal FormMechanic Effect;
    internal FormAttack Skill;
    internal bool Ranged;
    internal bool IsExternalSpell;
    internal byte ForcedTeam;
    internal Vector2 Origin, Direction;
    internal double Started, Ends, Next;
    internal uint VisualId;
    internal float PreviousWaveRadius;
    internal readonly HashSet<ulong> Hit = new();

    internal Vector2 Center(double at) => Effect.Visual == FormVisual.moving
        ? Origin + Direction * Mathf.Clamp((float)(at - Started), 0f, Effect.duration) : Origin;

    internal static float WaveRadius(float radius, float duration, double elapsed)
        => radius * Mathf.Clamp01((float)(elapsed / duration));

    internal static float WaveStrength(float outerRadius, float distance)
        => Mathf.Lerp(1f, WaveMinStrength, Mathf.InverseLerp(outerRadius * WaveCoreFraction, outerRadius, distance));

    internal static float WaveOuterRadius(float baseRadius) => baseRadius * WaveRangeMultiplier;

    internal float OuterRadius => Effect.Visual == FormVisual.wave ? WaveOuterRadius(Effect.radius) : Effect.radius;

    internal float Radius(double at) => Effect.Visual == FormVisual.wave
        ? WaveRadius(OuterRadius, Effect.duration, at - Started) : Effect.radius;
}
