using System;
using UnityEngine;

internal static class AiTacticsTests
{
    private static int checks;
    private static void Require(bool condition, string message)
    { if (!condition) throw new Exception(message); checks++; }
    public static int Main()
    {
        checks += AiDecisionTests.Run();
        Require(AiPlayerTactics.Retreat(false, .25f, false), "Low health must retreat without a health pack");
        Require(AiPlayerTactics.Retreat(false, .48f, true), "Pressure triggers an earlier retreat");
        Require(!AiPlayerTactics.Retreat(false, .48f, false), "Unpressured half-health AI can still fight");
        Require(AiPlayerTactics.Retreat(true, .55f, false), "Retreat has recovery hysteresis");
        Require(!AiPlayerTactics.Retreat(true, .70f, true), "A healthy AI can resume combat");
        var noThreats = Array.Empty<AiThreat>(); var noShots = Array.Empty<AiProjectile>();
        Vector2 position = new(108, 120);
        Require(AiPlayerTactics.MobilityDodge(false, true, 3, 6f, false), "Healthy melee pursuit uses spare dodge charges");
        Require(!AiPlayerTactics.MobilityDodge(false, true, 1, 6f, false), "Pursuit reserves the last escape charge");
        Require(!AiPlayerTactics.MobilityDodge(false, true, 2, 6f, false), "Pursuit waits for full charges rather than repeatedly spending recharges");
        Require(!AiPlayerTactics.MobilityDodge(true, false, 2, 6f, false), "Safe travel preserves two charges for danger");
        Require(!AiPlayerTactics.MobilityDodge(false, true, 3, 4f, false), "A modest pursuit gap is covered by walking");
        Require(AiPlayerTactics.MobilityDodge(true, false, 1, 6f, true), "A pressured retreat can spend its last charge");
        Require(!AiPlayerTactics.MobilityDodge(true, false, 1, 6f, false), "Safe travel preserves an emergency charge");
        Require(!AiPlayerTactics.MobilityDodge(false, true, 3, 2f, false), "Do not dash past a target already in striking distance");
        Require(!AiPlayerTactics.MobilityDodge(false, false, 3, 6f, false), "No pursuit dash without pursuit intent");
        Require(AiPlayerTactics.RecoveryCounter(.1f, 36f, 18f, 2f, 1.6f, 1), "Critical health can select an isolated full-health monster and time safe attacks");
        Require(AiPlayerTactics.RecoveryCounter(.1f, 12f, 18f, 1.5f, 1.6f, 1), "Critical health may finish a safe one-hit monster");
        Require(AiPlayerTactics.RecoveryCounter(.1f, 12f, 18f, 2.5f, 1.6f, 1), "Critical health may approach a safe recovery target outside immediate melee range");
        Require(AiPlayerTactics.RecoveryCounter(.15f, 36f, 18f, 6f, 1.6f, 1), "Recovery proactively finds a nearby monster rather than waiting for contact");
        Require(!AiPlayerTactics.RecoveryCounter(.7f, 36f, 18f, 2f, 1.6f, 1), "Recovered AI stops farming health packs");
        Require(!AiPlayerTactics.RecoveryCounter(.15f, 36f, 0f, 2f, 1.6f, 1), "Recovery requires an attack capable of damaging the monster");
        Require(!AiPlayerTactics.RecoveryCounter(.25f, 36f, 18f, 1.5f, 1.6f, 2), "Multiple close monsters require escape before farming");
        Require(AiPlayerTactics.RecoveryCounter(.25f, 36f, 18f, 2.1f, 1.6f, 1), "Wounded melee fighters can still clear one isolated pursuer");
        Require(AiPlayerTactics.RecoveryCounter(.25f, 18f, 18f, 3.2f, 1.6f, 1), "Keep an isolated one-hit monster as a recovery target after backing out during cooldown");
        var pursuit = new[] { new AiThreat(position + Vector2.right * 6f, Vector2.zero, 1.6f, false) };
        Vector2 dash = AiPlayerTactics.DashToward(position, pursuit[0].Position, Vector2.right, 1.2f, pursuit, noShots);
        Require(dash.x > .5f, "Dash closes a safe pursuit gap even with zero current danger");
        dash = AiPlayerTactics.DashToward(position, position + Vector2.left * 6.5f, Vector2.left, .8f, pursuit, noShots);
        Require(dash.x < -.5f, "Retreat creates space before an enemy is already in melee range");
        dash = AiPlayerTactics.DashToward(new Vector2(109.5f, 108), new Vector2(115, 108), Vector2.right, 1f, noThreats, noShots);
        Require(dash == Vector2.zero, "A movement dash cannot cross a solid building");
        var landingMonster = new[] { new AiThreat(position + Vector2.right * 2.65f, Vector2.zero, 1.25f, true) };
        Require(AiPlayerTactics.DashToward(position, position + Vector2.right * 6, Vector2.right, 1.2f, landingMonster, noShots) == Vector2.zero,
            "Do not pursue into a monster's bite zone");
        var landingShot = new[] { new AiProjectile(position + Vector2.right * 2.65f - Vector2.up, Vector2.up, 5f, .1f, 10f) };
        Require(AiPlayerTactics.DashToward(position, position + Vector2.right * 6, Vector2.right, 1.2f, noThreats, landingShot) == Vector2.zero,
            "Reject a dash landing in the path of a projectile");
        var counter = new AiThreat(position + Vector2.right * 1.75f, Vector2.left, 1.25f, true);
        Require(AiPlayerTactics.CounterWindow(position, counter, 1.6f, .12f, 10d, new[] { counter }),
            "A short melee swing can hit a close pursuer before choosing an emergency dodge");
        Require(!AiPlayerTactics.CounterWindow(position, counter, 1.6f, .8f, 10d, new[] { counter }),
            "Do not stand still for a slow attack while a monster closes to bite");
        var biting = new AiThreat(position + Vector2.right * .9f, Vector2.zero, 1.25f, true);
        Require(!AiPlayerTactics.CounterWindow(position, biting, 1.6f, .12f, 10d, new[] { biting }),
            "An immediately available bite takes priority over a counterattack");
        var recovering = new AiThreat(biting.Position, Vector2.zero, 1.25f, true) { AttackReadyAt = 10.8d };
        Require(AiPlayerTactics.CounterWindow(position, recovering, 1.6f, .12f, 10d, new[] { recovering }),
            "A monster recovering from its bite provides a point-blank attack window");
        Require(!AiPlayerTactics.CounterWindow(position, counter, 1.6f, .12f, 10d, new[] { counter, biting }),
            "Another monster ready to bite prevents a stationary counterattack");
        var distant = new AiThreat(position + Vector2.up * 5f, Vector2.down, 1.25f, true);
        Require(AiPlayerTactics.CounterWindow(position, counter, 1.6f, .12f, 10d, new[] { counter, distant }),
            "A distant second monster does not forbid safe close-range self-defense");
        Require(!AiPlayerTactics.CounterWindow(position, distant, 1.6f, .12f, 10d, new[] { distant }),
            "A counterattack never grants permission to strike a monster outside melee range");
        var covered = new AiThreat(new Vector2(114.5f, 108), Vector2.zero, 1.25f, true);
        Require(!AiPlayerTactics.CounterWindow(new Vector2(109.5f, 108), covered, 8f, .12f, 10d, new[] { covered }),
            "Do not commit to a counterattack through solid cover");
        var monsters = new[] { new AiThreat(position + Vector2.right * 1.4f, Vector2.left, 1.25f, true) };
        Vector2 walk = AiPlayerTactics.Move(position, Vector2.left, Vector2.zero, 4.5f, true, monsters, noShots);
        Require(walk.x < -.5f, "Retreat movement increases monster distance");
        Vector2 dodge = AiPlayerTactics.Dodge(position, Vector2.left, monsters, noShots);
        Require(dodge.x < -.5f, "Monster dodge lands away from the bite");
        var swarm = new[] { monsters[0], new AiThreat(position + Vector2.up, Vector2.down, 1.25f, true) };
        dodge = AiPlayerTactics.Dodge(position, Vector2.right, swarm, noShots);
        Require(Vector2.Dot(dodge, new Vector2(-1, -1)) > .5f
            && AiPlayerTactics.Danger(position + dodge * 2.65f, swarm) < .05f,
            "Dodge avoids both monsters even when the old objective points at them");
        Vector2 corner = new(88.6f, 126.4f);
        walk = AiPlayerTactics.Move(corner, new Vector2(-1, 1), Vector2.zero, 4.5f, true, noThreats, noShots);
        Require(walk.sqrMagnitude > .5f && ArenaMap.CanStand(corner + walk * 1.7f, ArenaMap.PlayerRadius),
            "Corner retreat selects a usable exit");
        var obstructed = new[] { new AiThreat(new Vector2(114.5f, 108), Vector2.zero, 7f, true) };
        Require(AiPlayerTactics.Danger(new Vector2(109.5f, 108), obstructed) == 0f, "Solid cover blocks monster pressure");
        var shot = new[] { new AiProjectile(position - Vector2.right * 3, Vector2.right, 10, .1f, 10) };
        Require(AiPlayerTactics.ProjectileDanger(position, shot, .3f) > .9f, "Predict an incoming shot before contact");
        var fastShot = new[] { new AiProjectile(position - Vector2.right * 2, Vector2.right, 40f, .1f, 20f) };
        Require(AiPlayerTactics.ProjectileDanger(position, fastShot, .25f) > .9f,
            "Detect a fast projectile crossing the player between prediction samples");
        var expiringShot = new[] { new AiProjectile(position - Vector2.right * 2, Vector2.right, 40f, .1f, 3f) };
        Require(AiPlayerTactics.ProjectileDanger(position, expiringShot, .25f) > .9f,
            "A projectile can hit before expiring inside the prediction window");
        Require(AiPlayerTactics.ProjectileDanger(position + Vector2.up * 3, shot, .3f) == 0f, "Ignore shots missing by several meters");
        walk = AiPlayerTactics.Move(position, Vector2.right, Vector2.zero, 4.5f, false, noThreats, shot);
        Require(Math.Abs(walk.y) > .5f, "Sidestep a predicted projectile rather than continuing along its path");
        dodge = AiPlayerTactics.Dodge(position, Vector2.right, noThreats, shot);
        Require(dodge.sqrMagnitude > .5f && AiPlayerTactics.ProjectileDanger(position + dodge * 2.65f, shot, .3f) < .1f,
            "Dodge recognizes threats arriving after the immediate frame");
        var outgoing = new[] { new AiProjectile(position - Vector2.right * 3, Vector2.left, 10, .1f, 10) };
        Require(AiPlayerTactics.Dodge(position, Vector2.right, noThreats, outgoing) == Vector2.zero,
            "Do not waste a dodge on a projectile flying away");
        Console.WriteLine("PASS " + checks + " tactical survival decisions"); return 0;
    }
}
