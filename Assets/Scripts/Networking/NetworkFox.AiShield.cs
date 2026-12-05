using System;
using UnityEngine;

public sealed partial class NetworkFox
{
    private static FormMechanic AiShieldEffect(FormAttack skill, bool ally)
        => skill?.enabled == true && skill.effects != null
            ? Array.Find(skill.effects, e => e != null && e.Visual == FormVisual.shield
                && (ally ? e.IsAllyShield : !e.IsAllyShield && e.trigger == "release")) : null;

    private float AiShieldValue(NetworkFox recipient, FormMechanic effect, float pressure)
    {
        if (effect == null || MatchArena.Active == null) return 0f;
        float amount = MatchArena.Active.CombatWorld.ShieldState(recipient.CombatId, out float potency, out float remaining);
        return AiPlayerTactics.ShieldValue(recipient.ArenaHealth / recipient.ArenaMaxHealth,
            amount, potency, remaining, effect.strength, effect.duration, pressure);
    }

    private float FindAiShieldAlly(MatchArena arena, FormCombat combat, double now, bool immediateDanger)
    {
        aiShieldAlly = null;
        FormMechanic effect = AiShieldEffect(combat?.ranged, true);
        if (combat?.WorkshopSkills != null || effect == null || immediateDanger || now < aiNextShieldSupport || now < nextRangedAt) return 0f;
        float best = 0f;
        foreach (NetworkFox ally in arena.Players)
        {
            if (ally == this || !ally.ArenaAlive || ally.ArenaTeam != ArenaTeam) continue;
            float distance = Vector2.Distance(TrialPosition, ally.TrialPosition);
            if (distance > Mathf.Min(aiBalance.vision, combat.ranged.distance - .5f)
                || !ArenaMap.Clear(TrialPosition, ally.TrialPosition, combat.ranged.radius)
                || !arena.PoisonAllowsObjective(ally.TrialPosition)) continue;
            float pressure = 0f;
            foreach (AiThreat threat in aiThreats)
                if (Vector2.Distance(ally.TrialPosition, threat.Position) < (threat.Monster ? 5f : 9f))
                    pressure = Mathf.Max(pressure, threat.Monster ? .65f : .8f);
            // Only locally visible threats justify spending a skill; no remote enemy information.
            if (pressure <= 0f) continue;
            if (!AiShieldLineClear(ally, combat.ranged)) continue;
            float value = AiShieldValue(ally, effect, pressure) - distance * .012f;
            if (value <= best) continue;
            best = value; aiShieldAlly = ally;
        }
        return best;
    }

    private bool AiShieldLineClear(NetworkFox target, FormAttack skill)
    {
        Vector2 from = TrialPosition, delta = target.TrialPosition - from;
        float length = delta.magnitude;
        if (length < .01f) return false;
        Vector2 direction = delta / length;
        bool Blocks(Vector2 point, float radius)
        {
            Vector2 offset = point - from;
            float along = Vector2.Dot(offset, direction);
            return along > .3f && along < length - .35f
                && (offset - direction * along).sqrMagnitude < (radius + skill.radius) * (radius + skill.radius);
        }
        foreach (NetworkFox player in MatchArena.Active.Players)
            if (player != this && player != target && player.ArenaAlive && Blocks(player.TrialPosition, ArenaMap.PlayerRadius)) return false;
        foreach (AiThreat threat in aiThreats)
            if (threat.Monster && Blocks(threat.Position, ArenaMap.MonsterRadius)) return false;
        return true;
    }

    private float FindAiShieldPickup(MatchArena arena, double now, float pressure, bool immediateDanger)
    {
        arena.CombatWorld.ObserveAiShieldProjectiles(this, aiRawShields);
        aiShieldPerception.Observe(now, TrialPosition, aiRawShields, aiShieldShots, aiBalance);
        float amount = arena.CombatWorld.ShieldState(CombatId, out float potency, out float remaining);
        float best = 0f;
        uint selected = 0;
        if (!immediateDanger)
        foreach (AiProjectile shot in aiShieldShots)
        {
            // Discard stale perception after another ally has already consumed the shot.
            if (!aiRawShields.Exists(live => live.Id == shot.Id)) continue;
            float value = AiPlayerTactics.ShieldValue(ArenaHealth / ArenaMaxHealth, amount, potency, remaining,
                shot.Shield, shot.ShieldDuration, pressure);
            if (value <= 0f || !AiPlayerTactics.ShieldIntercept(TrialPosition,
                speed * (EquippedCombat?.MoveMultiplier ?? 1f) * FormMovement, shot, out Vector2 point, out float time)) continue;
            float currentDanger = AiPlayerTactics.Danger(TrialPosition, aiThreats, .3f);
            if (AiPlayerTactics.Danger(point, aiThreats, time) > Mathf.Min(.2f, currentDanger + .04f)
                || AiPlayerTactics.ProjectileDanger(point, aiProjectiles, time) > .1f
                || arena.PoisonThreatens(point, time + .5f)) continue;
            value -= Vector2.Distance(TrialPosition, point) * .08f;
            if (shot.Id == aiReceivingShield) value += .06f;
            if (value <= best) continue;
            best = value; selected = shot.Id; aiShieldDestination = point;
        }
        aiReceivingShield = selected;
        return best;
    }

    private bool TryAiShieldAction(MatchArena arena, FormCombat combat, double now, float pressure, bool leavingPoison, float supportValue)
    {
        aiShieldAction = null;
        if (combat == null || combat.WorkshopSkills != null || now < aiNextAttack || now < nextAttackAt || now < aiAttackWindupUntil
            || motionDuration > 0f || now < trialHitStopUntil || chargeStartedAt > 0d) return false;
        FormAttack selfSkill = null;
        bool selfRanged = false;
        float selfValue = 0f;
        for (int slot = 0; slot < 2; slot++)
        {
            FormAttack skill = slot == 0 ? combat.melee : combat.ranged;
            if (skill?.enabled != true || skill.ActionVisual is FormVisual.dash or FormVisual.charge
                || now < (slot == 0 ? nextMeleeAt : nextRangedAt) || pressure < .1f) continue;
            float value = AiShieldValue(this, AiShieldEffect(skill, false), pressure);
            if (value > selfValue) { selfValue = value; selfSkill = skill; selfRanged = slot == 1; }
        }
        bool ally = aiGoal == AiGoal.Support && supportValue > 0f && aiShieldAlly != null && !leavingPoison;
        if (selfSkill != null && (!ally || selfValue > .55f || ArenaHealth / ArenaMaxHealth < .4f))
            return CastAiShield(selfSkill, selfRanged, aiTarget != null ? aiTarget.TrialPosition : TrialPosition + Vector2.right,
                now, "自保：使用释放时生效的护盾技能");
        if (ally && now >= aiNextShieldSupport && now >= nextRangedAt && AiShieldLineClear(aiShieldAlly, combat.ranged))
        {
            float flight = combat.ranged.windup * ArenaAttackTimeScale
                + Vector2.Distance(TrialPosition, aiShieldAlly.TrialPosition) / Mathf.Max(.01f, combat.ranged.speed);
            Vector2 aim = aiShieldAlly.TrialPosition + aiShieldAlly.body.linearVelocity * Mathf.Min(.65f, flight) + UnityEngine.Random.insideUnitCircle * .10f;
            if (ArenaMap.Clear(TrialPosition, aim, combat.ranged.radius)
                && CastAiShield(combat.ranged, true, aim, now, "支援：瞄准可见队友发射护盾弹"))
            { aiNextShieldSupport = now + Mathf.Max(.9f, flight + .3f); return true; }
        }
        return selfSkill != null && CastAiShield(selfSkill, selfRanged,
            aiTarget != null ? aiTarget.TrialPosition : TrialPosition + Vector2.right, now, "自保：使用释放时生效的护盾技能");
    }

    private bool CastAiShield(FormAttack skill, bool ranged, Vector2 aim, double now, string reason)
    {
        if (skill.fieldAtAim && !ArenaMap.CanStand(aim, 0f)) aim = TrialPosition;
        double before = nextAttackAt;
        FormAttackRpc(ranged, aim, formId.Value);
        if (nextAttackAt == before) return false;
        aiAim = aim; aiShieldAction = reason; aiCounterSwing = false;
        aiTaskStage = AiTaskStage.Strike;
        float timing = ArenaAttackTimeScale;
        aiAttackWindupUntil = now + (skill.windup + Mathf.Min(skill.active, .1f)) * timing;
        aiNextAttack = now + UnityEngine.Random.Range(.65f, 1.15f) * timing;
        return true;
    }
}
