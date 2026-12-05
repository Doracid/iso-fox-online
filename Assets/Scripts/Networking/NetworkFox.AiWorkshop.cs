using System;
using UnityEngine;

public sealed partial class NetworkFox
{
    private int aiWorkshopSlot = -1;
    private double aiWorkshopReleaseAt;
    private Vector2 aiWorkshopAim;
    private FormAttack aiWorkshopSkill;
    private bool aiWorkshopFixedAim;
    private static bool AiUsesRange(FormAttack skill) => skill != null && (skill.flight != null || skill.fieldAtAim);

    // Movement and threat assessment also need a representative skill for graph-based roles.
    private static FormAttack AiRoleSkill(FormCombat combat, bool ranged)
    {
        if (combat?.WorkshopSkills == null) return ranged ? combat?.ranged : combat?.melee;
        FormAttack best = null;
        float score = float.NegativeInfinity;
        foreach (FormAttack skill in combat.WorkshopSkills)
        {
            if (skill?.enabled != true || skill.WorkshopUtility || AiUsesRange(skill) != ranged) continue;
            float value = AiAttackValue(skill) / Mathf.Max(.2f, skill.Cycle);
            if (value > score) { best = skill; score = value; }
        }
        return best ?? (ranged ? combat.ranged : combat.melee);
    }

    private static float AiAttackValue(FormAttack skill)
    {
        float value = Mathf.Max(0f, skill.damage) * Mathf.Max(1, skill.burstCount);
        if (skill.effects != null)
        foreach (FormMechanic effect in skill.effects)
        {
            if (effect == null) continue;
            float frequency = effect.trigger == "everyN" ? 1f / Mathf.Max(1, effect.triggerCount) : 1f;
            float ticks = effect.Visual is FormVisual.poison or FormVisual.burn or FormVisual.pulse or FormVisual.moving
                ? Mathf.Min(12f, effect.duration / Mathf.Max(.1f, effect.interval)) : 1f;
            value += (Mathf.Max(0f, effect.damage) * ticks + (effect.Visual is FormVisual.root or FormVisual.slow or FormVisual.mark ? 8f : 0f)) * frequency;
        }
        return Mathf.Max(1f, value);
    }

    private bool AiWorkshopReady(int slot, double now)
        => aiWorkshopSlot < 0 && now >= nextAttackAt && now >= trialHitStopUntil
            && now >= (slot >= 2 ? nextRangedAt : nextMeleeAt) && workshopPressed[slot / 2] < 0d;

    private FormAttack ChooseAiWorkshopAttack(bool preferRanged, float range, bool protecting, double now)
    {
        FormAttack[] skills = EquippedCombat?.WorkshopSkills;
        FormAttack best = null;
        float score = float.NegativeInfinity;
        if (skills == null) return null;
        for (int slot = 0; slot < skills.Length; slot++)
        {
            FormAttack skill = skills[slot];
            if (skill?.enabled != true || skill.WorkshopUtility || !AiWorkshopReady(slot, now)) continue;
            bool ranged = AiUsesRange(skill);
            float reach = ranged ? skill.distance : skill.reach + .25f;
            if ((!ranged || skill.limitedRange || skill.fieldAtAim) && range > reach) continue;
            if (protecting && !ranged) continue;
            float hold = (slot & 1) == 0 ? 0f : EquippedCombat.workshop.HoldFor(slot / 2);
            float value = AiAttackValue(skill) / Mathf.Max(.25f, skill.Cycle + hold);
            value *= ranged == preferRanged ? 1.15f : 1f;
            if (value > score) { score = value; best = skill; }
        }
        return best;
    }

    // Use the player's authoritative press/release path: shared button cooldowns,
    // hold thresholds, charging, effects, VFX and passives stay identical.
    private bool CastAiSkill(FormAttack skill, bool ranged, Vector2 aim, double now, bool fixedAim = false)
    {
        FormAttack[] skills = EquippedCombat?.WorkshopSkills;
        if (skills == null)
        {
            double before = nextAttackAt;
            FormAttackRpc(ranged, aim, formId.Value);
            return nextAttackAt != before;
        }
        int slot = Array.IndexOf(skills, skill);
        if (slot < 0 || !AiWorkshopReady(slot, now)) return false;
        byte button = (byte)(slot / 2);
        double beforeAttack = nextAttackAt;
        WorkshopInputRpc(button, 0, aim, formId.Value);
        if (workshopPressed[button] < 0d) return nextAttackAt != beforeAttack;
        if ((slot & 1) == 0)
        {
            WorkshopInputRpc(button, 1, aim, formId.Value);
            return nextAttackAt != beforeAttack;
        }
        aiWorkshopSlot = slot;
        aiWorkshopSkill = skill;
        aiWorkshopAim = aim;
        aiWorkshopFixedAim = fixedAim;
        float hold = EquippedCombat.workshop.HoldFor(button);
        if (skill.ActionVisual == FormVisual.charge) hold = Mathf.Max(hold, FormAttack.FullChargeTime * .75f);
        aiWorkshopReleaseAt = now + hold + .02d;
        aiAttackWindupUntil = aiWorkshopReleaseAt + skill.windup * ArenaAttackTimeScale;
        return true;
    }

    private void AdvanceAiWorkshopCast(double now)
    {
        if (aiWorkshopSlot < 0) return;
        int slot = aiWorkshopSlot;
        if (!MayFight || EquippedCombat?.WorkshopSkills is not FormAttack[] skills
            || slot >= skills.Length || skills[slot] != aiWorkshopSkill || workshopPressed[slot / 2] < 0d)
        { CancelAiWorkshopCast(); return; }
        if (now < aiWorkshopReleaseAt) return;
        // Track a visible target while holding an offensive attack; support keeps its recipient aim.
        Vector2 aim = aiWorkshopAim;
        if (!aiWorkshopFixedAim && !aiWorkshopSkill.WorkshopUtility && aiTarget != null && aiTarget.ArenaAlive
            && ArenaMap.Clear(TrialPosition, aiTarget.TrialPosition)) aim = aiTarget.TrialPosition;
        FormAttack skill = aiWorkshopSkill;
        aiWorkshopSlot = -1;
        aiWorkshopSkill = null;
        WorkshopInputRpc((byte)(slot / 2), 1, aim, formId.Value);
        aiAttackWindupUntil = now + (skill.windup + Mathf.Min(skill.active, .1f)) * ArenaAttackTimeScale;
        aiNextAttack = now + .15f * ArenaAttackTimeScale;
    }

    private void CancelAiWorkshopCast()
    {
        if (aiWorkshopSlot >= 0 && IsServer)
            WorkshopInputRpc((byte)(aiWorkshopSlot / 2), 2, default, formId.Value);
        aiWorkshopSlot = -1;
        aiWorkshopSkill = null;
    }

    private bool TryAiWorkshopSupport(MatchArena arena, FormCombat combat, double now, float pressure)
    {
        if (combat?.WorkshopSkills is not FormAttack[] skills || now < aiNextAttack || motionDuration > 0f) return false;
        FormAttack best = null;
        Vector2 bestAim = TrialPosition;
        float bestValue = 0f;
        for (int slot = 0; slot < skills.Length; slot++)
        {
            FormAttack skill = skills[slot];
            if (skill?.enabled != true || !AiWorkshopReady(slot, now) || skill.effects == null) continue;
            // Hit/kill/catch support triggers belong to attacks, not standalone self casts.
            foreach (FormMechanic effect in skill.effects)
            {
                if (effect == null || (effect.trigger != "release" && !effect.IsAllyShield)) continue;
                float value = 0f;
                Vector2 aim = !skill.WorkshopUtility && aiTarget != null ? aiTarget.TrialPosition : TrialPosition;
                if (effect.IsAllyShield && AiUsesRange(skill))
                {
                    foreach (NetworkFox ally in arena.Players)
                    {
                        if (ally == this || !ally.ArenaAlive || ally.ArenaTeam != ArenaTeam
                            || Vector2.Distance(TrialPosition, ally.TrialPosition) > skill.distance
                            || !AiShieldLineClear(ally, skill)) continue;
                        float allyPressure = 0f;
                        foreach (AiThreat threat in aiThreats)
                            if (Vector2.Distance(ally.TrialPosition, threat.Position) < 7f) allyPressure = .6f;
                        if (allyPressure == 0f) continue;
                        float shieldValue = AiShieldValue(ally, effect, allyPressure);
                        if (shieldValue > value) { value = shieldValue; aim = ally.TrialPosition; }
                    }
                }
                else if (effect.Visual == FormVisual.shield && !effect.IsAllyShield && pressure >= .1f)
                    value = AiShieldValue(this, effect, pressure);
                else if (effect.Visual == FormVisual.heal)
                {
                    float missing = ArenaMaxHealth - ArenaHealth;
                    float amount = effect.HealAmount;
                    value = Mathf.Min(missing, amount) / Mathf.Max(1f, ArenaMaxHealth);
                    foreach (NetworkFox ally in arena.Players)
                    {
                        if (!ally.ArenaAlive || ally.ArenaTeam != ArenaTeam) continue;
                        if (Vector2.Distance(TrialPosition, ally.TrialPosition) > effect.radius) continue;
                        value = Mathf.Max(value, Mathf.Min(ally.ArenaMaxHealth - ally.ArenaHealth, amount) / ally.ArenaMaxHealth);
                    }
                    if (value < .12f) value = 0f;
                }
                else if (effect.Visual is FormVisual.haste or FormVisual.power or FormVisual.quick && pressure >= .1f)
                    value = .25f;
                else if (effect.Visual == FormVisual.cleanse && FormMovement < .9f)
                    value = .5f;
                float hold = (slot & 1) == 0 ? 0f : combat.workshop.HoldFor(slot / 2);
                value /= 1f + hold;
                if (value > bestValue) { bestValue = value; best = skill; bestAim = aim; }
            }
        }
        if (best == null || !CastAiSkill(best, AiUsesRange(best), bestAim, now, fixedAim: true)) return false;
        aiAim = bestAim;
        aiShieldAction = "工坊：按当前战况使用治疗、护盾或增益";
        aiNextAttack = now + .2f;
        return true;
    }
}
