using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using UnityEngine;

internal static class Program
{
    private static readonly JsonSerializerOptions Json = new()
    {
        IncludeFields = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static int Main(string[] args)
    {
        try
        {
            FormCombatBalance.SetSimulationRules(JsonSerializer.Deserialize<FormCombatBalance>(File.ReadAllText(args[0]), Json));
            if (args.Length > 1 && args[1] == "--test-tracking")
                return TrackingTests.Run();
            FormCombat form = JsonSerializer.Deserialize<FormCombat>(Console.In.ReadToEnd(), Json);
            form.melee.PrepareSimulation(false, form.version);
            form.ranged.PrepareSimulation(true, form.version);
            float near = NearDistance(form.melee);
            float medium = form.ranged.enabled && form.ranged.limitedRange
                ? Mathf.Clamp(form.ranged.distance * .65f, .65f, 4f) : 4f;
            var results = new List<CombatProbe>();
            foreach (float distance in new[] { near, medium, 8f }.Distinct())
                foreach (string motion in new[] { "stationary", "strafe", "retreat" })
                {
                    if (form.melee.enabled)
                        results.Add(Measure("melee", form.melee, EmptySlot, distance, motion));
                    if (form.ranged.enabled)
                        results.Add(Measure("ranged", EmptySlot, form.ranged, distance, motion));
                }

            if (form.melee.enabled && form.ranged.enabled)
                foreach (string motion in new[] { "stationary", "strafe", "retreat" })
                    results.Add(Measure("mixed", form.melee, form.ranged, near, motion));

            if (form.ranged.enabled && form.ranged.effects.Any(effect => effect.IsAllyShield))
                foreach (string motion in new[] { "stationary", "strafe", "retreat" })
                    results.Add(Measure("ally", EmptySlot, form.ranged, medium, motion));

            var fox = FormCombat.OriginalFox;
            fox.melee.effects ??= Array.Empty<FormMechanic>();
            CombatProbe baseline = Measure("melee", fox.melee, EmptySlot, 1.2f, "stationary");
            Console.WriteLine(JsonSerializer.Serialize(new { near, medium, foxDps = baseline.Dps, scenarios = results }, Json));
            return 0;
        }
        catch (Exception failure)
        {
            Console.Error.WriteLine(failure);
            return 1;
        }
    }

    private static readonly FormAttack EmptySlot = new();

    private static float NearDistance(FormAttack melee)
    {
        if (!melee.enabled)
            return 1.2f;
        float reach = melee.reach;
        if (melee.damage <= 0f)
        {
            float fieldRadius = melee.effects.Where(effect => effect.trigger == "release" && effect.IsField)
                .Select(effect => effect.radius).DefaultIfEmpty(reach).Max();
            if (fieldRadius > 0f)
                reach = fieldRadius;
        }
        return Mathf.Clamp(reach * .8f + ArenaMap.PlayerRadius * .45f, .5f, 1.2f);
    }

    private static CombatProbe Measure(string slot, FormAttack melee, FormAttack ranged, float distance, string motion)
    {
        float window = Mathf.Max(32f, Mathf.Max(melee.SlotLock(false), ranged.SlotLock(true)) * 3f + 12f);
        float damage = new Encounter(melee, ranged, distance, motion, phase: 0, ally: slot == "ally").Run(window).Damage;
        const int samples = 5;
        int contacts = 0, damaging = 0, ticks = 0;
        float initialDamage = 0f, first = 0f, control = 0f, mitigation = 0f, singleDamage = 0f;
        for (int sample = 0; sample < samples; sample++)
        {
            var test = new Encounter(melee, ranged, distance, motion, phase: sample, ally: slot == "ally");
            var outcome = test.Run(16f, casts: slot == "mixed" ? 2 : 1);
            singleDamage += outcome.Damage;
            control += outcome.ControlSeconds;
            mitigation += outcome.Prevented;
            if (outcome.Contacts != 0)
                contacts++;
            ticks += outcome.Ticks;
            if (outcome.Damage <= 0f)
                continue;
            damaging++;
            initialDamage += outcome.OpeningDamage;
            first += outcome.FirstDamage;
        }
        return new CombatProbe(slot, distance, motion, window, Round(damage / window),
            Round(contacts / (float)samples), Round(damaging / (float)samples),
            damaging > 0 ? Round(first / damaging) : null, Round(ticks / (float)samples),
            Round(singleDamage / samples), Round(initialDamage / samples),
            Round(control / samples), Round(mitigation / samples));
    }

    private static float Round(float value) => MathF.Round(value, 3);

    private sealed record CombatProbe(string Slot, float Distance, string Motion, float Window, float Dps,
        float ContactRate, float DamageRate, float? FirstDamageSeconds, float TicksPerCast,
        float DamagePerCast, float OpeningDamage, float ControlSeconds, float PreventedDamage);

    private sealed class Encounter
    {
        private const float Step = .02f;
        private const float TargetSpeed = 3.6f;
        private const float RepositionSpeed = 4.5f;
        private static readonly Vector2 Origin = ArenaMap.Center + new Vector2(-8f, 15f);
        private static readonly FormAttack IncomingBurn = new()
        {
            effects = new[] { new FormMechanic { kind = "burn", trigger = "hit", damage = 2, duration = 2, interval = .5f } }
        };
        private readonly NetworkFox player = new() { OwnerClientId = 1, ArenaTeam = 1, TrialPosition = Origin };
        private readonly NetworkFox opponent;
        private readonly bool ally;
        private readonly FormCombatWorld world;
        private readonly FormAttack[] slots;
        private readonly double[] slotReady = new double[2];
        private readonly float distance;
        private readonly string motion;
        private readonly int phase;
        private Vector2 targetPosition, knockback;
        private double now, sharedReady, nextIncoming, dashProtectedUntil, firstAttack = -1, firstDamageAt = -1;
        private bool DashAttackInvulnerable => now < dashProtectedUntil || attack?.IsDashing(now) == true;
        private int prefer, started, contacts, ticks;
        private float damage, openingDamage, controlSeconds, prevented, incomingBurnDamage;
        private Attack attack;

        internal Encounter(FormAttack melee, FormAttack ranged, float distance, string motion, int phase, bool ally)
        {
            slots = new[] { melee, ranged };
            this.distance = distance;
            this.motion = motion;
            this.phase = phase;
            this.ally = ally;
            opponent = new NetworkFox { OwnerClientId = 2, ArenaTeam = (byte)(ally ? 1 : 2) };
            targetPosition = PathAt(0);
            world = new FormCombatWorld(2, () => now, Actors, RecordDamage, ArenaMap.Travel,
                (from, to) => ArenaMap.Clear(from, to), OnVisual);
            if (!ally)
                world.Trigger(opponent, IncomingBurn, true, "hit", player.TrialPosition, Vector2.zero, player.OwnerClientId);
            nextIncoming = melee.enabled && melee.ActionVisual == FormVisual.parry ? melee.windup * .6f : .25d;
        }

        internal Outcome Run(float seconds, int casts = int.MaxValue)
        {
            for (int frame = 0; frame * (double)Step < seconds; frame++)
            {
                now = frame * (double)Step;
                MoveTarget();
                if (attack == null && started < casts && now >= sharedReady)
                {
                    if (player.TrialPosition != Origin)
                        player.TrialPosition = Move(player.TrialPosition, Origin, RepositionSpeed * Step);
                    if (Vector2.Distance(player.TrialPosition, Origin) < .025f)
                        TryStart();
                }
                if (now >= nextIncoming)
                    ReceivePressure();
                attack?.Advance(this);
                world.Tick(Step);
            }
            world.Reset();
            float baselineBurn = IncomingBurn.effects[0].damage * (IncomingBurn.effects[0].duration / IncomingBurn.effects[0].interval);
            return new Outcome(damage, openingDamage, contacts, ticks, controlSeconds,
                prevented + (ally ? 0f : Mathf.Max(0f, baselineBurn - incomingBurnDamage)),
                firstDamageAt < 0 ? 0f : (float)(firstDamageAt - firstAttack));
        }

        private Vector2 PathAt(double time)
        {
            double t = time + phase * .61;
            Vector2 offset = motion switch
            {
                "strafe" => new Vector2(0f, 2.25f * Mathf.Sin((float)t * 1.46f)),
                "retreat" => new Vector2(1.45f * (1f - Mathf.Cos((float)t * 1.9f)), 0f),
                _ => Vector2.zero
            };
            return Origin + new Vector2(distance, 0f) + offset;
        }

        private static Vector2 Move(Vector2 from, Vector2 to, float limit)
        {
            Vector2 delta = to - from;
            Vector2 direction = delta.normalized;
            return from + direction * ArenaMap.Travel(from, direction, Mathf.Min(delta.magnitude, limit), ArenaMap.PlayerRadius);
        }

        private void MoveTarget()
        {
            float movement = world.Movement(opponent.OwnerClientId, opponent.ArenaTeam, targetPosition, ArenaMap.PlayerRadius);
            if (now > 0d)
                controlSeconds += (1f - movement) * Step;
            if (motion != "stationary")
            {
                if (knockback.sqrMagnitude > 0f)
                    targetPosition = Move(targetPosition, targetPosition + knockback, knockback.magnitude);
                targetPosition = Move(targetPosition, PathAt(now), TargetSpeed * movement * Step);
            }
            knockback = Vector2.zero;
        }

        // A hit can request another actor snapshot, for example when it triggers an explosion.
        private List<FormCombatWorld.Actor> Actors() => new(2)
        {
            new FormCombatWorld.Actor(opponent.OwnerClientId, opponent.ArenaTeam, targetPosition, ArenaMap.PlayerRadius,
                player: opponent),
            new FormCombatWorld.Actor(player.OwnerClientId, player.ArenaTeam, player.TrialPosition, ArenaMap.PlayerRadius,
                immune: DashAttackInvulnerable)
        };

        private bool RecordDamage(NetworkFox owner, FormCombatWorld.Actor victim, Vector2 point, Vector2 direction,
            float amount, float push, bool direct, uint shot, bool periodic)
        {
            if (victim.Id != opponent.OwnerClientId)
            {
                if (periodic)
                    incomingBurnDamage += amount;
                return amount > 0f;
            }
            contacts++;
            if (push > 0f)
            {
                knockback += direction * push;
                if (!direct && amount <= 0f)
                    controlSeconds += push / TargetSpeed;
            }
            if (amount > 0f)
            {
                if (firstDamageAt < 0)
                    firstDamageAt = now;
                if (now - firstDamageAt <= .28d)
                    openingDamage += amount;
                damage += amount;
                if (periodic)
                    ticks++;
            }
            return amount > 0f || push > 0f;
        }

        private void OnVisual(FormVfxEvent evt)
        {
            if (ally && evt.Kind == FormVisual.shield && evt.Target == opponent.OwnerClientId)
                contacts++;
        }

        private void ReceivePressure()
        {
            nextIncoming += .62d;
            const float attackDamage = 12f;
            if (!ally && (DashAttackInvulnerable || attack?.TryParry(now) == true))
                prevented += attackDamage;
            else
                prevented += attackDamage - world.AdjustDamage(ally ? opponent.OwnerClientId : player.OwnerClientId, attackDamage, true);
        }

        private void TryStart()
        {
            int index = prefer;
            if (!slots[index].enabled || now < slotReady[index])
                index = 1 - index;
            if (!slots[index].enabled || now < slotReady[index])
                return;

            FormAttack skill = slots[index];
            bool ranged = index == 1;
            float flight = ranged && !skill.fieldOnly ? Vector2.Distance(player.TrialPosition, targetPosition) / skill.speed : 0f;
            float leadFactor = ((started + phase) % 3) switch { 0 => .62f, 1 => .25f, _ => .9f };
            float lead = Mathf.Min(.34f, (skill.windup + flight) * leadFactor);
            Vector2 velocity = (PathAt(now + Step) - PathAt(now)) / Step;
            Vector2 aim = targetPosition + velocity * lead;
            if (firstAttack < 0)
                firstAttack = now;
            attack = new Attack(skill, ranged, now, player.TrialPosition, aim);
            sharedReady = attack.AcceptedAt + skill.SharedLock;
            slotReady[index] = attack.AcceptedAt + skill.SlotLock(ranged);
            prefer = 1 - index;
            started++;
        }

        internal readonly record struct Outcome(float Damage, float OpeningDamage, int Contacts, int Ticks,
            float ControlSeconds, float Prevented, float FirstDamage);

        private sealed class Attack
        {
            private readonly FormAttack skill;
            private readonly bool ranged;
            private readonly Vector2 start, aim, direction;
            private readonly double fireAt, dashAt;
            private readonly int count;
            private bool released, parried;
            private int index;
            private double fired;
            internal double AcceptedAt { get; }

            internal Attack(FormAttack skill, bool ranged, double time, Vector2 start, Vector2 aim)
            {
                this.skill = skill;
                this.ranged = ranged;
                this.start = start;
                this.aim = aim;
                direction = (aim - start).sqrMagnitude > .0001f ? (aim - start).normalized : Vector2.right;
                AcceptedAt = time + (skill.ActionVisual == FormVisual.charge ? FormAttack.FullChargeTime : 0f);
                double windupEnd = AcceptedAt + skill.windup;
                dashAt = skill.GroundedMelee ? Math.Max(AcceptedAt, windupEnd - FormAttack.DashLock) : windupEnd;
                fireAt = skill.DashTime > 0f ? Math.Max(windupEnd, dashAt + FormAttack.DashMovementTime) : windupEnd;
                count = ranged ? Math.Max(skill.burstCount, 1) : skill.MeleeStrikes;
            }

            internal bool IsDashing(double at) => !ranged && skill.DashTime > 0f && at >= dashAt && !released;

            internal bool TryParry(double now)
            {
                if (skill.ActionVisual != FormVisual.parry || parried || now < AcceptedAt || now >= fireAt)
                    return false;
                parried = true;
                return true;
            }

            internal void Advance(Encounter test)
            {
                if (skill.DashTime > 0f && test.now >= dashAt)
                {
                    float fraction = Mathf.Clamp01((float)((test.now - dashAt) / FormAttack.DashMovementTime));
                    float distance = ArenaMap.Travel(start, direction, skill.DashDistance * fraction, ArenaMap.PlayerRadius);
                    test.player.TrialPosition = start + direction * distance;
                }
                if (test.now < fireAt)
                    return;

                Vector2 origin = test.player.TrialPosition;
                if (skill.ActionVisual == FormVisual.delayed)
                {
                    float distance = Mathf.Min(Vector2.Distance(aim, start), skill.reach);
                    origin = start + direction * ArenaMap.Travel(start, direction, distance, .02f);
                }
                if (!released)
                {
                    released = true;
                    fired = test.now;
                    if (!ranged && skill.DashTime > 0f)
                        test.dashProtectedUntil = fired + skill.active;
                    if (ranged && test.world.TryReleaseField(test.player, skill, aim, direction))
                    {
                        test.attack = null;
                        return;
                    }
                    test.world.Trigger(test.player, skill, ranged, "release", origin, direction);
                }

                double at = fired + index * (ranged ? skill.burstInterval : skill.active / count);
                if (test.now < at)
                    return;
                if (ranged)
                {
                    Vector2 delta = aim - origin;
                    test.world.Fire(test.player, skill, origin, aim, delta.sqrMagnitude > .001f ? delta.normalized : direction);
                }
                else
                {
                    float charge = skill.ActionVisual == FormVisual.charge ? skill.ChargePower(FormAttack.FullChargeTime) : 1f;
                    float counter = parried ? FormAttack.ParryCounterMultiplier : 1f;
                    bool hit = test.world.Strike(test.player, skill, origin, direction, skill.MeleePlacement(direction).HitReach,
                        charge * counter / count);
                    if (!hit && count == 1 && test.now < fired + skill.active)
                        return;
                }

                if (++index == count)
                    test.attack = null;
            }
        }
    }
}
