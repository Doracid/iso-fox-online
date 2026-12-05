using System.Collections.Generic;
using UnityEngine;

internal struct AiThreat
{
    internal readonly Vector2 Position, Velocity;
    internal readonly float Reach;
    internal readonly bool Monster;
    internal double AttackReadyAt;
    internal float Health;
    internal uint Id;
    internal bool DropsHealthPack;
    internal AiThreat(Vector2 position, Vector2 velocity, float reach, bool monster)
    { Position = position; Velocity = velocity; Reach = reach; Monster = monster; AttackReadyAt = 0d; Health = float.PositiveInfinity; Id = 0; DropsHealthPack = false; }
}

internal readonly struct AiProjectile
{
    internal readonly Vector2 Position, Direction;
    internal readonly float Speed, Radius, Remaining, Shield, ShieldDuration;
    internal readonly uint Id;
    internal AiProjectile(Vector2 position, Vector2 direction, float speed, float radius, float remaining)
        : this(position, direction, speed, radius, remaining, 0, 0f, 0f) { }
    internal AiProjectile(Vector2 position, Vector2 direction, float speed, float radius, float remaining,
        uint id, float shield, float shieldDuration)
    { Position = position; Direction = direction; Speed = speed; Radius = radius; Remaining = remaining;
        Id = id; Shield = shield; ShieldDuration = shieldDuration; }
}

// Tactical choices use public combat state and the same eight movement directions as a human.
internal static class AiPlayerTactics
{
    // Shields do not stack. A strong active shield must not be overwritten by a weaker one.
    internal static float ShieldValue(float health, float current, float potency, float remaining,
        float offered, float duration, float pressure)
    {
        if (offered <= 0f || duration <= 0f || potency > offered + .01f && remaining > 0f) return 0f;
        float useful = remaining > Mathf.Min(1.2f, duration * .45f) ? 1f - Mathf.Clamp01(current / offered) : 1f;
        if (useful < .35f || pressure < .1f && health >= .65f) return 0f;
        return useful * Mathf.Clamp01(.25f + Mathf.Clamp01(pressure) * .5f + (1f - Mathf.Clamp01(health)) * .25f);
    }

    // Only small, reachable adjustments toward an approaching support projectile; never chase it away.
    internal static bool ShieldIntercept(Vector2 position, float moveSpeed, AiProjectile shot,
        out Vector2 destination, out float arrival)
    {
        destination = position; arrival = 0f;
        if (shot.Shield <= 0f || shot.Speed <= .01f || moveSpeed <= .01f
            || Vector2.Dot(position - shot.Position, shot.Direction) < -.2f) return false;
        float limit = Mathf.Min(1.1f, shot.Remaining / shot.Speed);
        for (float time = .06f; time <= limit; time += .04f)
        {
            Vector2 crossing = shot.Position + shot.Direction * (shot.Speed * time);
            Vector2 delta = crossing - position;
            float walk = Mathf.Max(0f, delta.magnitude - (ArenaMap.PlayerRadius + shot.Radius) * .7f);
            if (walk > 2.2f || walk > moveSpeed * time * .85f) continue;
            Vector2 point = position + delta.normalized * walk;
            if (!ArenaMap.CanStand(point, ArenaMap.PlayerRadius) || !ArenaMap.Clear(position, point, ArenaMap.PlayerRadius)
                || !ArenaMap.Clear(shot.Position, crossing, shot.Radius)) continue;
            destination = point; arrival = time; return true;
        }
        return false;
    }

    internal static float PackDenial(float enemyHealth, float ownDistance, float enemyDistance,
        float ownSpeed, float enemySpeed, bool approaching)
    {
        if (!approaching || enemyHealth > .55f || enemyDistance > 7f || ownSpeed <= .1f) return 0f;
        float ours = Mathf.Max(0f, ownDistance - .8f) / ownSpeed;
        float theirs = Mathf.Max(0f, enemyDistance - .8f) / Mathf.Max(2f, enemySpeed);
        if (ours + .12f >= theirs) return 0f;
        return Mathf.Clamp01(.45f + (1f - enemyHealth) * .35f + Mathf.Clamp01(theirs - ours) * .2f);
    }

    // Public map landmarks, independent of hidden players. These lanes skirt the central cover.
    internal static Vector2 SearchWaypoint(byte team, ulong actor, int step)
    {
        float forward = team == 1 ? 1f : -1f;
        float lane = (actor & 1UL) == 0 ? 4.5f : -4.5f;
        Vector2 offset = (step % 6) switch
        {
            0 => new Vector2(-6f * forward, lane),
            1 => new Vector2(0f, lane),
            2 => new Vector2(12f * forward, lane),
            3 => new Vector2(12f * forward, -lane),
            4 => new Vector2(0f, -lane),
            _ => new Vector2(-6f * forward, -lane)
        };
        return ArenaMap.Center + offset;
    }

    internal static bool Retreat(bool retreating, float healthFraction, bool pressured)
        => healthFraction < (retreating ? .65f : pressured ? .52f : .34f);

    internal static bool RecoveryCounter(float healthFraction, float monsterHealth, float damage,
        float distance, float reach, int nearbyMonsters)
        => healthFraction > 0f && healthFraction < .65f && monsterHealth > 0f && damage > 0f
            && nearbyMonsters == 1 && distance <= 8f;

    internal static bool MobilityDodge(bool retreating, bool chasing, int charges, float distance, bool pressured)
        => distance >= 4.5f && (retreating ? charges > (pressured ? 0 : 2) : chasing && charges == 3);

    // Movement dashes value progress toward a goal, while leaving a safe landing and an escape charge.
    internal static Vector2 DashToward(Vector2 position, Vector2 goal, Vector2 desired, float stopDistance,
        IReadOnlyList<AiThreat> threats, IReadOnlyList<AiProjectile> shots)
    {
        float distance = Vector2.Distance(position, goal);
        Vector2 best = Vector2.zero;
        float bestScore = 0f;
        float currentRisk = Danger(position, threats, .3f);
        for (int index = 0; index < 8; index++)
        {
            Vector2 direction = Direction(index);
            if (Vector2.Dot(direction, desired.normalized) < .7f) continue;
            float travel = ArenaMap.Travel(position, direction, 2.65f, ArenaMap.PlayerRadius);
            if (travel < 2f) continue;
            Vector2 end = position + direction * travel;
            float remaining = Vector2.Distance(end, goal);
            float risk = Mathf.Max(Danger(end, threats, .18f), Danger(end, threats, .4f));
            if (remaining < stopDistance || distance - remaining < 1.5f
                || risk > .25f || risk > currentRisk + .08f) continue;
            if (Mathf.Max(ProjectileDanger(end, shots, .18f), ProjectileDanger(end, shots, .35f)) > .15f) continue;
            float score = distance - remaining - risk * 8f + Openness(end) * .25f;
            if (score > bestScore) { bestScore = score; best = direction; }
        }
        return best;
    }

    internal static bool CounterWindow(Vector2 position, AiThreat monster, float reach, float windup,
        double now, IReadOnlyList<AiThreat> threats)
    {
        if (Vector2.Distance(position, monster.Position) > reach + .25f
            || !ArenaMap.Clear(position, monster.Position)) return false;
        // Include a reaction margin, and check every pursuer before committing to a swing.
        float horizon = windup + .08f;
        foreach (AiThreat threat in threats)
        {
            if (!threat.Monster || !ArenaMap.Clear(position, threat.Position)) continue;
            float distance = Vector2.Distance(position, threat.Position + threat.Velocity * horizon);
            float biteRange = threat.Reach - .3f + .13f;
            if (distance <= biteRange && threat.AttackReadyAt <= now + horizon) return false;
        }
        return true;
    }

    internal static float Danger(Vector2 point, IReadOnlyList<AiThreat> threats, float prediction = 0f)
    {
        float danger = 0f;
        foreach (AiThreat threat in threats)
        {
            Vector2 at = threat.Position + threat.Velocity * prediction;
            if (!ArenaMap.Clear(point, at)) continue;
            float reach = threat.Reach + (threat.Monster ? 1.25f : .7f);
            float proximity = Mathf.Clamp01((reach - Vector2.Distance(point, at)) / reach);
            danger += proximity * proximity * (threat.Monster ? 3f : 1f);
        }
        return danger;
    }

    internal static float ProjectileDanger(Vector2 point, IReadOnlyList<AiProjectile> shots, float prediction)
    {
        float danger = 0f;
        foreach (AiProjectile shot in shots)
        {
            // Test the swept path: fast shots can cross the player between prediction samples,
            // or hit before expiring even when they cannot survive the whole prediction interval.
            float travel = Mathf.Min(shot.Speed * prediction, shot.Remaining);
            float closest = Mathf.Clamp(Vector2.Dot(point - shot.Position, shot.Direction), 0f, travel);
            Vector2 at = shot.Position + shot.Direction * closest;
            float radius = shot.Radius + ArenaMap.PlayerRadius;
            float proximity = Mathf.Clamp01(1f - (Vector2.Distance(point, at) - radius) / .9f);
            danger += proximity * proximity;
        }
        return danger;
    }

    internal static Vector2 Escape(Vector2 position, IReadOnlyList<AiThreat> threats)
    {
        Vector2 escape = Vector2.zero;
        foreach (AiThreat threat in threats)
        {
            Vector2 apart = position - threat.Position;
            float distance = apart.magnitude;
            if (distance > 9f || !ArenaMap.Clear(position, threat.Position)) continue;
            escape += apart / Mathf.Max(.25f, distance) * ((threat.Monster ? 1.5f : 1f) / Mathf.Max(1f, distance));
        }
        return escape.normalized;
    }

    internal static float Openness(Vector2 position)
    {
        float total = 0f;
        for (int index = 0; index < 8; index++)
            total += ArenaMap.Travel(position, Direction(index), 2.5f, ArenaMap.PlayerRadius) / 2.5f;
        return total / 8f;
    }

    internal static Vector2 Direction(int index)
    {
        float angle = index * Mathf.PI / 4f;
        return new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
    }

    internal static Vector2 Move(Vector2 position, Vector2 desired, Vector2 previous, float speed,
        bool retreating, IReadOnlyList<AiThreat> threats, IReadOnlyList<AiProjectile> shots)
    {
        Vector2 best = Vector2.zero;
        float bestScore = float.NegativeInfinity;
        float travel = Mathf.Max(.5f, speed * .38f);
        bool blocked = desired.sqrMagnitude > .01f
            && ArenaMap.Travel(position, desired.normalized, travel, ArenaMap.PlayerRadius) < travel * .5f;
        for (int index = -1; index < 8; index++)
        {
            Vector2 direction = index < 0 ? Vector2.zero : Direction(index);
            if (index >= 0 && ArenaMap.Travel(position, direction, travel, ArenaMap.PlayerRadius) < travel * .85f) continue;
            Vector2 point = position + direction * travel;
            float score = Vector2.Dot(direction, desired.normalized) * 2.1f
                + Vector2.Dot(direction, previous) * .18f;
            if (desired.sqrMagnitude < .01f && index < 0) score += .3f;
            if (blocked && index < 0) score -= 1.5f;
            score -= Danger(point, threats, .38f) * (retreating ? 11f : 2.5f);
            score -= Danger(Vector2.Lerp(position, point, .5f), threats, .19f) * 3f;
            for (int sample = 1; sample <= 3; sample++)
                score -= ProjectileDanger(position + direction * speed * (.15f * sample), shots, .15f * sample) * 5f;
            score += Openness(point) * (retreating ? 1.5f : .4f);
            if (score > bestScore) { bestScore = score; best = direction; }
        }
        return best;
    }

    internal static Vector2 MoveBalanced(Vector2 position, Vector2 desired, Vector2 previous, float speed,
        bool retreating, IReadOnlyList<AiThreat> threats, IReadOnlyList<AiProjectile> shots, AiBalance balance)
    {
        Vector2 best = Vector2.zero;
        float bestScore = float.NegativeInfinity;
        float travel = Mathf.Max(.4f, speed * .28f);
        for (int index = -1; index < 8; index++)
        {
            Vector2 direction = index < 0 ? Vector2.zero : Direction(index);
            if (index >= 0 && ArenaMap.Travel(position, direction, travel, ArenaMap.PlayerRadius) < travel * .85f) continue;
            Vector2 point = position + direction * travel;
            float score = Vector2.Dot(direction, desired.normalized) * 2.5f + Vector2.Dot(direction, previous) * .65f;
            if (desired.sqrMagnitude < .01f && index < 0) score += .55f;
            score -= Danger(point, threats, .28f) * (retreating ? 9f : 2.5f);
            score -= Danger(Vector2.Lerp(position, point, .5f), threats, .14f) * 2.5f;
            // Limited prediction and a modest penalty allow aimed shots to remain hittable.
            score -= ProjectileDanger(position + direction * speed * balance.projectilePrediction,
                shots, balance.projectilePrediction) * 1.25f;
            score += Openness(point) * (retreating ? .8f : .3f);
            if (score > bestScore) { bestScore = score; best = direction; }
        }
        return best;
    }

    internal static Vector2 Dodge(Vector2 position, Vector2 desired, IReadOnlyList<AiThreat> threats,
        IReadOnlyList<AiProjectile> shots)
    {
        Vector2 best = Vector2.zero;
        float current = Mathf.Max(Danger(position, threats), Danger(position, threats, .3f)) * 7f + Mathf.Max(ProjectileDanger(position, shots, .15f),
            ProjectileDanger(position, shots, .3f), ProjectileDanger(position, shots, .45f)) * 6f;
        float bestScore = -current;
        for (int index = 0; index < 8; index++)
        {
            Vector2 direction = Direction(index);
            float travel = ArenaMap.Travel(position, direction, 2.65f, ArenaMap.PlayerRadius);
            if (travel < 1.6f) continue;
            Vector2 end = position + direction * travel;
            float risk = Danger(end, threats, .18f) * 7f + Mathf.Max(ProjectileDanger(end, shots, .15f),
                ProjectileDanger(end, shots, .3f), ProjectileDanger(end, shots, .45f)) * 6f;
            float score = -risk + Vector2.Dot(direction, desired.normalized) * .5f + Openness(end) * .35f;
            // Do not spend a charge on a dash that merely goes sideways into another threat.
            if (risk > current - .15f) continue;
            if (score > bestScore) { bestScore = score; best = direction; }
        }
        return best;
    }
}
