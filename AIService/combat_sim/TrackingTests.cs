using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// Exercises the same projectile world as the server, without model calls or artwork.
internal static class TrackingTests
{
    private sealed class Scene
    {
        internal double Now;
        internal readonly NetworkFox Owner = new() { OwnerClientId = 1, ArenaTeam = 1 };
        internal readonly List<FormCombatWorld.Actor> Actors = new();
        internal readonly List<FormVfxEvent> Events = new();
        internal readonly List<ulong> Hits = new();
        internal readonly List<(ulong Actor, float Amount)> Damage = new();
        internal readonly List<float> Backlash = new(), Sacrifices = new();
        internal readonly List<(ulong Actor, float Amount)> Heals = new();
        internal readonly FormCombatWorld World;

        internal Scene(bool wall = false, Func<int> pointLimit = null)
        {
            World = new FormCombatWorld(2, () => Now, () => Actors,
                (owner, actor, at, direction, damage, push, direct, shot, periodic) => { Hits.Add(actor.Id); Damage.Add((actor.Id, damage)); return true; },
                (point, direction, distance, radius) => wall && direction.x > 0f
                    ? Mathf.Min(distance, Mathf.Max(0f, (2f - point.x) / direction.x)) : distance,
                (from, to) => !wall || from.x < 2f && to.x < 2f,
                Events.Add, selfSacrifice: (actor, ratio) => Sacrifices.Add(ratio), backlashPenalty: (owner, ranged, delay) => Backlash.Add(delay), healActor: (actor, amount) => { Heals.Add((actor.Id, amount)); return true; }, skillPointLimit: pointLimit);
        }

        internal void Actor(ulong id, byte team, Vector2 position, bool player = false)
        {
            Actors.RemoveAll(actor => actor.Id == id);
            var fox = player ? new NetworkFox { OwnerClientId = id, ArenaTeam = team, TrialPosition = position } : null;
            Actors.Add(new FormCombatWorld.Actor(id, team, position, .2f, player: fox));
        }

        internal void Tick(int frames = 1)
        {
            for (int i = 0; i < frames; i++)
            {
                Now += .01;
                World.Tick(.01f);
            }
        }

        internal void Fire(FormAttack skill)
        {
            // Production sets this cached flag when loading validated artwork; these fixtures have no artwork.
            typeof(FormAttack).GetProperty("HasAllyEffects", System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic).SetValue(skill,
                    Array.Exists(skill.effects, effect => effect.HitsAlly));
            World.Fire(Owner, skill, Vector2.zero, Vector2.right * 30f, Vector2.right);
        }
    }

    private static FormAttack Bullet(bool shield = false, bool tracking = true, string flight = "straight") => new()
    {
        enabled = true, tracking = tracking, flight = flight, speed = 8f, radius = .08f,
        damage = shield ? 0f : 1000f, trackingTurnSpeed = 720f,
        effects = shield ? new[] { new FormMechanic { kind = "shield", trigger = "hit", target = "ally", duration = 10f, strength = 100f } }
            : Array.Empty<FormMechanic>()
    };

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    internal static int Run()
    {
        StackingPacts();
        StackingFriendlyFire();
        DrainIncludesMarksAndPower();
        RoomLimitsChangeAtRuntime();
        ConditionalHitsCountPerTarget();
        PoisonReducesHealing();
        InstantAimedBlast();
        MovingTargetBenchmark();
        PredictiveAim();
        MovingEnemy();
        FriendlyShield();
        StableLockAndReacquisition();
        NoTargetAndWall();
        DisabledAndLegacy();
        EnemyCanBreakLock();
        GuidanceExpires();
        InvulnerabilityBreaksLock();
        SmoothCurvesAndCorrections();
        WalkingCanEvade();
        Console.WriteLine("Tracking runtime: 19 scenarios passed.");
        return 0;
    }

    private static FormAttack PactSkill(params FormMechanic[] effects) => new()
    {
        enabled = true, damage = 10, reach = 2, angle = 180, shape = "sector", effects = effects
    };

    private static void StackingPacts()
    {
        var scene = new Scene();
        scene.Actor(1, 1, Vector2.zero);
        var first = new FormMechanic { kind = "vulnerable", trigger = "release", target = "self", strength = .35f, duration = 2.4f };
        var second = new FormMechanic { kind = "vulnerable", trigger = "release", target = "self", strength = .35f, duration = 2.4f };
        var skill = PactSkill(first, second);
        void Release(FormAttack value, FormCombatWorld.Cast cast = null) => scene.World.Trigger(scene.Owner, value, false,
            "release", Vector2.zero, Vector2.right, cast: cast);
        Release(skill);
        Require(Mathf.Abs(scene.World.AdjustDamage(1, 100, false) - 170) < .001f, "Two 35% vulnerability contracts must add up to 70%.");
        Release(skill);
        Require(Mathf.Abs(scene.World.AdjustDamage(1, 100, false) - 170) < .001f, "Recasting the same contracts refreshes them without adding permanent layers.");
        Release(PactSkill(new FormMechanic { kind = "bloodpact", trigger = "release", strength = .1f },
            new FormMechanic { kind = "bloodpact", trigger = "release", strength = .1f }));
        Require(scene.Sacrifices.Count == 2 && Mathf.Abs(scene.Sacrifices.Sum() - .2f) < .001f, "Duplicate blood pacts must sacrifice twice.");
        var cast = new FormCombatWorld.Cast();
        Release(PactSkill(new FormMechanic { kind = "whiffbacklash", trigger = "release", duration = 1.2f },
            new FormMechanic { kind = "whiffbacklash", trigger = "release", duration = 1.8f }), cast);
        scene.World.FinishCast(cast);
        scene.World.FinishCast(cast);
        Require(scene.Backlash.Count == 1 && Mathf.Abs(scene.Backlash[0] - 2.25f) < .001f, "Whiff durations and added cooldown must sum once per failed cast.");
        scene.Tick(250);
        Require(Mathf.Abs(scene.World.AdjustDamage(1, 100, false) - 100) < .001f, "Vulnerability layers must expire.");
        scene.World.Reset();
    }

    private static void StackingFriendlyFire()
    {
        var scene = new Scene();
        scene.Actor(1, 1, Vector2.zero);
        scene.Actor(2, 2, Vector2.right);
        scene.Actor(3, 1, new Vector2(1f, .1f), player: true);
        var pact = new FormMechanic { kind = "friendlyfire", trigger = "release", target = "self" };
        var skill = PactSkill(pact, new FormMechanic { kind = "friendlyfire", trigger = "release", target = "self" });
        scene.World.Strike(scene.Owner, skill, Vector2.zero, Vector2.right, 2, 1);
        Require(scene.Damage.Any(hit => hit.Actor == 3 && Mathf.Abs(hit.Amount - 20) < .001f), "Two friendly-fire contracts double direct harm to allies.");
        Require(scene.Damage.Any(hit => hit.Actor == 2 && Mathf.Abs(hit.Amount - 10) < .001f), "Friendly-fire contracts must not multiply damage against enemies.");
        scene.Damage.Clear();
        skill.effects = new[] { pact, pact, new FormMechanic { kind = "blast", trigger = "release", damage = 10, radius = 2 } };
        scene.World.Trigger(scene.Owner, skill, false, "release", Vector2.zero, Vector2.right);
        Require(scene.Damage.Any(hit => hit.Actor == 1 && Mathf.Abs(hit.Amount - 20) < .001f), "Duplicate friendly fire doubles explosion damage to the caster.");
        Require(scene.Damage.Any(hit => hit.Actor == 2 && Mathf.Abs(hit.Amount - 10) < .001f), "Enemy explosion damage remains unchanged.");
        scene.World.Reset();
    }

    private static void DrainIncludesMarksAndPower()
    {
        var scene = new Scene();
        scene.Owner.EquippedCombat = new SimulationCombat { WorkshopSkills = Array.Empty<FormAttack>() };
        scene.Actor(1, 1, Vector2.zero);
        scene.Actor(2, 2, Vector2.right);
        var skill = PactSkill(new FormMechanic { kind = "mark", trigger = "hit", damage = 20, duration = 2.5f },
            new FormMechanic { kind = "drain", trigger = "hit", strength = .5f });
        void Strike() => scene.World.Strike(scene.Owner, skill, Vector2.zero, Vector2.right, 2, 1);
        Strike();
        Require(Mathf.Abs(scene.Heals.Last().Amount - 5) < .001f, "First hit drains from base damage.");
        Strike();
        Require(Mathf.Abs(scene.Heals.Last().Amount - 15) < .001f, "Drain includes the mark consumed by a direct hit.");
        scene.World.Trigger(scene.Owner, PactSkill(new FormMechanic { kind = "power", trigger = "release", strength = .25f, duration = 6, radius = 4 }),
            false, "release", Vector2.zero, Vector2.right);
        Strike();
        Require(Mathf.Abs(scene.Heals.Last().Amount - 18.75f) < .001f, "Drain includes the actual damage bonus exactly once.");
        scene.World.Reset();
    }

    private static void RoomLimitsChangeAtRuntime()
    {
        int limit = 200;
        var scene = new Scene(pointLimit: () => limit);
        scene.Owner.EquippedCombat = new SimulationCombat { WorkshopSkills = Array.Empty<FormAttack>() };
        scene.Actor(1, 1, Vector2.zero);
        scene.Actor(2, 2, Vector2.right);
        var drain = Bullet();
        drain.effects = new[] { new FormMechanic { kind = "drain", trigger = "hit", strength = 1f } };
        foreach (var sample in new[] { (200, 30f), (400, 60f), (100, 15f), (800, 120f) })
        {
            limit = sample.Item1;
            scene.World.Trigger(scene.Owner, drain, true, "hit", Vector2.right, Vector2.right, 2, hitDamage: 200f);
            Require(Mathf.Abs(scene.Heals.Last().Amount - sample.Item2) < .001f,
                "Drain cap must follow room points immediately without rebuilding the combat world.");
        }
        scene.World.Reset();
    }

    private static void ConditionalHitsCountPerTarget()
    {
        var scene = new Scene();
        scene.Actor(2, 2, new Vector2(4f, 0f));
        scene.Actor(3, 2, new Vector2(4f, 1f));
        var skill = Bullet();
        skill.effects = new[] { new FormMechanic { kind = "poison", trigger = "everyN", triggerCount = 3,
            damage = 2f, interval = .5f, duration = 4f } };
        void Hit(ulong id) => scene.World.Trigger(scene.Owner, skill, true, "hit", new Vector2(4f, 0f), Vector2.right, id);
        Hit(2); Hit(2); Hit(3);
        Require(scene.World.HealingMultiplier(2) == 1f && scene.World.HealingMultiplier(3) == 1f,
            "Cumulative hits must not trigger before the same target receives three hits.");
        Hit(2);
        Require(scene.World.HealingMultiplier(2) < 1f && scene.World.HealingMultiplier(3) == 1f,
            "The third same-target hit must apply the payload only to that target.");
        Require(scene.Events.Count(evt => evt.Kind == FormVisual.poison) == 1, "Three hits must trigger only once.");
        Hit(2); Hit(2);
        Require(scene.Events.Count(evt => evt.Kind == FormVisual.poison) == 1, "Hits four and five must not retrigger.");
        Hit(2);
        Require(scene.Events.Count(evt => evt.Kind == FormVisual.poison) == 2, "The sixth hit must retrigger.");
        scene.World.Reset();
    }

    private static void PoisonReducesHealing()
    {
        var scene = new Scene();
        var recipient = new NetworkFox { OwnerClientId = 2, ArenaTeam = 2 };
        scene.Actor(2, 2, new Vector2(4f, 0f));
        scene.Actor(1, 1, Vector2.zero);
        var poison = Bullet();
        poison.effects = new[] { new FormMechanic { kind = "poison", trigger = "hit", damage = 1, interval = .5f, duration = 1f } };
        Require(scene.World.HealingMultiplier(2) == 1f, "Healthy actors must receive full healing.");
        scene.World.Trigger(scene.Owner, poison, true, "hit", new Vector2(4f, 0f), Vector2.right, 2);
        scene.World.HealArea(recipient, new Vector2(4f, 0f), 1f, 100f);
        Require(Mathf.Abs(scene.Heals.Last().Amount - 70f) < .001f, "Poison must reduce healing by 30 percent exactly once.");
        for (int layer = 0; layer < 2; layer++)
            scene.World.Trigger(scene.Owner, poison, true, "hit", new Vector2(4f, 0f), Vector2.right, 2);
        Require(Mathf.Abs(scene.World.HealingMultiplier(2) - .7f) < .001f, "Three poison layers must not multiply healing reduction.");
        var drain = Bullet();
        drain.effects = new[] { new FormMechanic { kind = "drain", trigger = "hit", strength = .5f } };
        scene.World.Trigger(recipient, drain, true, "hit", Vector2.zero, Vector2.right, 1, hitDamage: 40f);
        Require(Mathf.Abs(scene.Heals.Last().Amount - 14f) < .001f, "Life-steal must use the same recipient reduction.");
        var cleanse = Bullet();
        cleanse.effects = new[] { new FormMechanic { kind = "cleanse", trigger = "release" } };
        scene.World.Trigger(recipient, cleanse, true, "release", new Vector2(4f, 0f), Vector2.right);
        Require(scene.World.HealingMultiplier(2) == 1f, "Cleanse must immediately restore full healing.");
        scene.World.Trigger(scene.Owner, poison, true, "hit", new Vector2(4f, 0f), Vector2.right, 2);
        scene.Now = 1.01;
        Require(scene.World.HealingMultiplier(2) == 1f, "Expired poison must stop reducing healing even before status cleanup.");
        scene.World.Reset();
    }

    private static void InstantAimedBlast()
    {
        foreach (bool atAim in new[] { false, true })
        {
            var scene = new Scene();
            Vector2 point = atAim ? new Vector2(4f, 0f) : Vector2.zero;
            scene.Actor(2, 2, point);
            var skill = Bullet(tracking: false);
            skill.fieldOnly = true;
            skill.fieldAtAim = atAim;
            skill.distance = 10f;
            skill.effects = new[] { new FormMechanic { kind = "blast", trigger = "release", damage = 10f, radius = 2f } };
            Require(scene.World.TryReleaseField(scene.Owner, skill, point, Vector2.right), "Field must release.");
            Require(scene.Hits.Count == 1, "Blast must damage immediately when released, without a hidden warning delay.");
            Require(!scene.Events.Any(evt => evt.Kind == FormVisual.delayed), "Instant blast must not emit a delayed warning.");
            scene.Tick(70);
            Require(scene.Hits.Count == 1, "Instant blast must not damage again after the visual expires.");
            scene.World.Reset();
        }
    }

    private static void MovingTargetBenchmark()
    {
        int hits = 0, total = 0;
        foreach (float distance in new[] { 4f, 6f, 8f, 10f })
        foreach (float sideways in new[] { .5f, 1f, 1.5f, 2f, 2.5f })
        {
            var scene = new Scene();
            var skill = Bullet();
            skill.trackingTurnSpeed = 0f;
            scene.Actor(2, 2, new Vector2(distance, .5f));
            scene.Fire(skill);
            for (int frame = 0; frame < 180; frame++)
            {
                scene.Actor(2, 2, new Vector2(distance, .5f + (float)scene.Now * sideways));
                scene.Tick();
            }
            if (scene.Hits.Contains(2)) hits++;
            total++;
            scene.World.Reset();
        }
        Console.WriteLine($"Moving-target benchmark: {hits}/{total} hits.");
    }

    private static void PredictiveAim()
    {
        Vector2 target = new(6f, 0f), velocity = new(0f, 2f);
        Vector2 aim = FormCombatWorld.PredictTrackingPoint(Vector2.zero, target, velocity, 10f, 2f);
        float arrival = aim.magnitude / 10f;
        Require(Vector2.Distance(aim, target + velocity * arrival) < .001f,
            "Predictive aim must intersect a lateral moving target.");
        Require(Vector2.Distance(aim, target) < 2f && aim.y > 0f, "Lead must stay ahead of the target.");
        Vector2 capped = FormCombatWorld.PredictTrackingPoint(Vector2.zero, target, velocity, 10f, .2f);
        Require(Mathf.Abs(capped.y - .4f) < .001f, "Lead must respect its prediction horizon.");
        Vector2 fleeing = FormCombatWorld.PredictTrackingPoint(Vector2.zero, target, new Vector2(20f, 0f), 10f, 2f);
        Require(fleeing == target, "Unreachable targets must not produce invalid lead points.");
    }

    private static void MovingEnemy()
    {
        var scene = new Scene();
        scene.Actor(2, 2, new Vector2(12f, 1f)); // Beyond the old seven-grid acquisition radius.
        scene.Actor(3, 1, new Vector2(1f, -1f), player: true);
        scene.Fire(Bullet(flight: "pierce"));
        Require(scene.Events[0].Target == 2, "Sniper must acquire an enemy beyond seven grids, ignoring allies.");
        for (int frame = 0; frame < 210; frame++)
        {
            scene.Actor(2, 2, new Vector2(12f, 1f + (float)scene.Now * .2f));
            scene.Tick();
        }
        Require(scene.Hits.Contains(2) && !scene.Hits.Contains(3), "Tracking sniper must hit the moving enemy.");
        scene.World.Reset();
    }

    private static void FriendlyShield()
    {
        var scene = new Scene();
        scene.Actor(2, 1, new Vector2(5f, 2f), player: true);
        scene.Actor(3, 2, new Vector2(1f, -1f));
        scene.Actor(1, 1, Vector2.zero, player: true);
        scene.Fire(Bullet(shield: true));
        Require(scene.Events[0].Target == 2, "Shield must track another ally rather than the nearer enemy or caster.");
        for (int frame = 0; frame < 130; frame++)
        {
            scene.Actor(2, 1, new Vector2(5f, 2f + (float)scene.Now * .5f), player: true);
            scene.Tick();
        }
        Require(scene.Events.Any(evt => evt.Kind == FormVisual.shield && evt.Target == 2), "Moving ally must receive shield.");
        Require(scene.World.AdjustDamage(2, 50f, true) == 0f && !scene.Hits.Contains(2), "Shield must absorb damage without hurting ally.");
        scene.World.Reset();
    }

    private static void StableLockAndReacquisition()
    {
        var scene = new Scene();
        scene.Actor(2, 1, new Vector2(10f, 3f), player: true);
        scene.Fire(Bullet(shield: true));
        scene.Actor(3, 1, new Vector2(2f, -2f), player: true);
        scene.Tick(12);
        Require(scene.Events.Where(evt => evt.Channel == 2).All(evt => evt.Target == 2), "Valid lock must not jump to nearer enemies.");
        scene.Actors.RemoveAll(actor => actor.Id == 2);
        scene.Tick(12);
        Require(scene.Events.Last(evt => evt.Channel == 2).Target == 3, "Lost target must be reacquired.");
        scene.World.Reset();
    }

    private static void NoTargetAndWall()
    {
        var empty = new Scene();
        empty.Fire(Bullet());
        empty.Actor(2, 2, new Vector2(5f, 1f));
        empty.Tick(100);
        Require(empty.Hits.Contains(2), "A shot with no initial target must acquire an appearing target.");
        empty.World.Reset();
        var wall = new Scene(wall: true);
        wall.Actor(2, 2, new Vector2(5f, 0f));
        wall.Fire(Bullet());
        wall.Tick(100);
        Require(wall.Hits.Count == 0 && wall.Events.Any(evt => evt.Channel == 3), "Tracking bullets must stop at walls.");
        wall.World.Reset();
        var curvedWall = new Scene(wall: true);
        curvedWall.Actor(2, 2, new Vector2(1.8f, .8f));
        curvedWall.Fire(Bullet());
        curvedWall.Tick(17);
        curvedWall.Actor(2, 2, new Vector2(5f, 2f));
        curvedWall.Tick(100);
        Require(curvedWall.Hits.Count == 0 && curvedWall.Events.Any(evt => evt.Channel == 2 && evt.AngularSpeed > 0f)
            && curvedWall.Events.Any(evt => evt.Channel == 3), "A curving projectile must still collide with walls after losing sight.");
        curvedWall.World.Reset();
    }

    private static void DisabledAndLegacy()
    {
        var straight = new Scene();
        straight.Actor(2, 2, new Vector2(5f, 2f));
        straight.Fire(Bullet(tracking: false));
        straight.Tick(100);
        Require(straight.Hits.Count == 0, "Ordinary bullets must remain straight.");
        straight.World.Reset();
        var legacy = new Scene();
        legacy.Actor(2, 2, new Vector2(5f, 2f));
        legacy.Fire(Bullet(tracking: false, flight: "homing"));
        legacy.Tick(100);
        Require(legacy.Hits.Contains(2), "Saved homing forms must still track.");
        legacy.World.Reset();
    }

    private static void EnemyCanBreakLock()
    {
        var scene = new Scene();
        var skill = Bullet();
        skill.trackingTurnSpeed = 0f;
        Require(skill.TrackingTurnSpeed == 120f && Bullet(shield: true).TrackingTurnSpeed == 720f,
            "Enemy guidance must default to a slower turn rate than ally support.");
        scene.Actor(2, 2, new Vector2(4f, 4f));
        scene.Fire(skill);
        Require(scene.Events[0].Target == FormCombatWorld.NoActor, "Targets outside the aiming cone must not be acquired.");
        scene.World.Reset();
        scene.Events.Clear();
        scene.Actor(2, 2, new Vector2(5f, 2f));
        scene.Fire(skill);
        Require(scene.Events[0].Direction == Vector2.right, "Enemy tracking must not snap the launch direction.");
        scene.Tick(10);
        Require(scene.Events.Last(evt => evt.Channel == 2).Direction == Vector2.right, "Guidance delay must provide a reaction window.");
        scene.Actor(2, 2, new Vector2(-1f, 3f)); // A lateral dodge past the projectile.
        scene.Tick(12);
        Require(scene.Events.Last(evt => evt.Channel == 2).Target == FormCombatWorld.NoActor, "A dodge outside the keep cone must break lock.");
        scene.Actor(2, 2, new Vector2(8f, 2f));
        scene.Tick(100);
        Require(!scene.Hits.Contains(2), "An escaped shot must not reacquire and chase the same player again.");
        scene.World.Reset();
    }

    private static void GuidanceExpires()
    {
        var scene = new Scene();
        scene.Actor(2, 2, new Vector2(20f, 2f));
        scene.Fire(Bullet()); // Saved high-turn-rate rounds still have a finite guidance window.
        scene.Tick(80);
        Require(scene.Events.Last(evt => evt.Channel == 2).Target == FormCombatWorld.NoActor, "Enemy guidance must end after its short window.");
        scene.Actor(2, 2, new Vector2(20f, 10f));
        scene.Tick(300);
        Require(!scene.Hits.Contains(2), "A late sidestep must evade the unguided projectile.");
        scene.World.Reset();
    }

    private static void InvulnerabilityBreaksLock()
    {
        var scene = new Scene();
        scene.Actor(2, 2, new Vector2(8f, 1f));
        scene.Fire(Bullet());
        scene.Tick(20);
        scene.Actors.Clear();
        scene.Actors.Add(new FormCombatWorld.Actor(2, 2, new Vector2(8f, 1f), .2f, immune: true));
        scene.Tick();
        Require(scene.Events.Last(evt => evt.Channel == 2).Target == FormCombatWorld.NoActor,
            "Dodge invulnerability must immediately break enemy lock.");
        scene.Actor(2, 2, new Vector2(8f, 5f));
        scene.Tick(150);
        Require(!scene.Hits.Contains(2), "A dodging player must not be reacquired after invulnerability ends.");
        scene.World.Reset();
    }

    private static void SmoothCurvesAndCorrections()
    {
        Vector2 arc = FormCombatGeometry.CurveOffset(Vector2.right, 10f, 90f, 1f);
        Require(Vector2.Distance(arc, Vector2.one * (20f / Mathf.PI)) < .0001f,
            "Curved prediction must integrate the circular arc rather than extrapolate a straight segment.");
        Vector2 tangent = FormCombatGeometry.CurveVelocity(Vector2.right, 10f, 90f, 1f);
        Require(Vector2.Distance(tangent, Vector2.up * 10f) < .0001f, "Curve velocity must follow the tangent.");
        Vector2 tiny = FormCombatGeometry.CurveOffset(Vector2.right, 10f, .00001f, .1f);
        Require(Vector2.Distance(tiny, Vector2.right) < .0001f, "Near-straight curves must remain numerically stable.");
        Vector2 error = new(1f, 2f), velocityError = new(-3f, 4f);
        Vector2 start = FormCombatGeometry.SmoothCorrection(error, velocityError, 0f, .08f, out Vector2 startVelocity);
        Vector2 end = FormCombatGeometry.SmoothCorrection(error, velocityError, .08f, .08f, out Vector2 endVelocity);
        Require(Vector2.Distance(start, error) < .0001f && Vector2.Distance(startVelocity, velocityError) < .0001f
            && end.magnitude < .0001f && endVelocity.magnitude < .0001f,
            "Snapshot correction must preserve position and velocity continuity at both ends.");
        var scene = new Scene();
        var skill = Bullet();
        skill.trackingTurnSpeed = 0f;
        scene.Actor(2, 2, new Vector2(12f, 3f));
        scene.Fire(skill);
        scene.Tick(60);
        var samples = scene.Events.Where(evt => evt.Channel == 2).ToArray();
        Require(samples.Any(evt => evt.AngularSpeed > 0f) && samples.All(evt => Mathf.Abs(evt.AngularSpeed) <= 120f + .001f),
            "Smooth steering must curve without exceeding the existing turn-speed limit.");
        for (int i = 1; i < samples.Length; i++)
            Require(Mathf.Abs(samples[i].AngularSpeed - samples[i-1].AngularSpeed)
                    <= 480f * (float)(samples[i].Started - samples[i-1].Started) + 5f,
                "Steering must ramp gradually instead of jumping to the maximum turn rate.");
        scene.World.Reset();
    }

    private static void WalkingCanEvade()
    {
        foreach (bool dodge in new[] { false, true })
        {
            var scene = new Scene();
            var skill = Bullet();
            skill.trackingTurnSpeed = 0f;
            scene.Actor(2, 2, new Vector2(12f, 1f));
            scene.Fire(skill);
            for (int frame = 0; frame < 220; frame++)
            {
                float sideways = dodge ? Mathf.Max(0f, (float)scene.Now - .25f) * 4.5f : 0f;
                scene.Actor(2, 2, new Vector2(12f, 1f + sideways));
                scene.Tick();
            }
            Require(scene.Hits.Contains(2) != dodge,
                "The same curved shot must hit a stationary target and miss a target that walks sideways after reacting.");
            scene.World.Reset();
        }
    }
}
