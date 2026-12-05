using System;
using System.Collections.Generic;
using UnityEngine;

internal static class AiDecisionTests
{
    internal static int Run()
    {
        int checks = 0;
        void Check(bool condition, string message) { if (!condition) throw new Exception(message); checks++; }
        Check(AiPlayerTactics.ShieldValue(.5f, 0, 0, 0, 30, 5, .8f) > .6f, "An unprotected pressured ally benefits from a shield");
        Check(AiPlayerTactics.ShieldValue(.5f, 28, 30, 4, 30, 5, .8f) == 0f, "Do not waste a shield on a healthy active shield");
        Check(AiPlayerTactics.ShieldValue(.5f, 5, 50, 4, 30, 5, 1f) == 0f, "Weaker shields cannot replace a stronger active status");
        Check(AiPlayerTactics.ShieldValue(.5f, 4, 30, 4, 30, 5, .8f) > .5f, "A depleted equal-strength shield is worth replenishing");
        Check(AiPlayerTactics.ShieldValue(1, 0, 0, 0, 30, 5, 0) == 0f, "Healthy idle AI does not chase temporary shields");
        var supportShot = new AiProjectile(new Vector2(103, 120), Vector2.right, 5, .2f, 12, 77, 30, 5);
        Check(AiPlayerTactics.ShieldIntercept(new Vector2(108, 121), 4.5f, supportShot, out Vector2 catchAt, out float catchTime)
            && catchTime > 0f && Vector2.Distance(new Vector2(108, 121), catchAt) <= 2.2f, "A nearby incoming shield admits a reachable small adjustment");
        Check(!AiPlayerTactics.ShieldIntercept(new Vector2(102, 120), 4.5f, supportShot, out _, out _), "Do not chase a shield already moving away");
        Check(!AiPlayerTactics.ShieldIntercept(new Vector2(108, 124), 4.5f, supportShot, out _, out _), "Do not make a large detour for a shield");
        var shieldSituation = new AiSituation { Health = .8f, HasEnemy = true, ShieldSupportValue = .7f };
        Check(AiDecisionModel.Select(shieldSituation, AiGoal.Fight, 10, 0, new AiBalance()).Goal == AiGoal.Support, "Protecting a pressured ally can take precedence over shooting enemies");
        shieldSituation.ReceiveShieldValue = .8f; shieldSituation.ShieldSupportValue = 0;
        Check(AiDecisionModel.Select(shieldSituation, AiGoal.Fight, 10, 9.9, new AiBalance()).Goal == AiGoal.ReceiveShield, "An expiring safe support shot interrupts ordinary goal commitment");
        shieldSituation.NeedsZoneEscape = true;
        Check(AiDecisionModel.Select(shieldSituation, AiGoal.ReceiveShield, 10, 9.9, new AiBalance()).Goal == AiGoal.Zone, "A shield pickup cannot override escaping poison");
        shieldSituation.NeedsZoneEscape = false; shieldSituation.UnderFire = true;
        Check(AiDecisionModel.Select(shieldSituation, AiGoal.ReceiveShield, 10, 9.9, new AiBalance()).Goal != AiGoal.ReceiveShield, "Enemy fire interrupts a shield pickup");
        Check(AiPlayerTactics.ShieldValue(.5f, 5, 50, .1f, 30, 5, 1f) == 0f, "Even nearly expired stronger shields reject weaker refreshes until expiration");
        Check(!AiPlayerTactics.ShieldIntercept(new Vector2(108, 115), 4.5f,
            new AiProjectile(new Vector2(100, 115), Vector2.right, 5, .2f, 12, 78, 30, 5), out _, out _),
            "AI cannot intercept a shield through solid cover");
        var balance = new AiBalance();
        var s = new AiSituation { Health = .15f, HasEnemy = true, EnemyHealth = 1f,
            CanRecover = true, MonsterDistance = 4.5f, MonsterHealth = 36f, Damage = 18f };
        Check(AiDecisionModel.Select(s, AiGoal.Fight, 10, 0, balance).Goal == AiGoal.Recover,
            "Critical AI values a safe monster recovery opportunity above pursuit");
        s.HasPack = true; s.PackDistance = 4f;
        Check(AiDecisionModel.Select(s, AiGoal.Recover, 10, 9.9, balance).Goal == AiGoal.Heal,
            "A newly dropped safe pack interrupts farming immediately");
        s.HasPack = false; s.Crowded = true;
        Check(AiDecisionModel.Select(s, AiGoal.Recover, 10, 9.9, balance).Goal == AiGoal.Retreat,
            "A swarm interrupts commitment to farming");
        s = new AiSituation { Health = 1f, HasEnemy = true, EnemyHealth = .4f };
        Check(AiDecisionModel.Select(s, AiGoal.Fight, 10, 0, balance).Goal == AiGoal.Fight,
            "Healthy AI attacks an available enemy");
        s.Health = .5f; s.HasPack = true; s.PackDistance = 4;
        Check(AiDecisionModel.Select(s, AiGoal.Fight, 10, 9.8, balance).Goal == AiGoal.Fight,
            "A nonurgent goal change waits for its commitment window");
        Check(AiDecisionModel.Select(s, AiGoal.Fight, 10, 8, balance).Goal == AiGoal.Heal,
            "The better healing goal is selected after commitment ends");
        s = new AiSituation { Health = .9f, HasEnemy = true, EnemyHealth = 1f,
            HasAlly = true, AllyHealth = .15f, AllyDistance = 4f, AllyPressured = true };
        Check(AiDecisionModel.Select(s, AiGoal.Fight, 10, 0, balance).Goal == AiGoal.Support,
            "A wounded pressured teammate can outweigh routine pursuit");
        s.Health = .15f; s.CanRecover = true; s.MonsterHealth = 36; s.Damage = 18; s.MonsterDistance = 4;
        Check(AiDecisionModel.Select(s, AiGoal.Fight, 10, 0, balance).Goal == AiGoal.Recover,
            "A critical AI heals itself instead of abandoning safe recovery to rescue a dying ally");
        s = new AiSituation { Health = 1f };
        Check(AiDecisionModel.Select(s, AiGoal.Heal, 10, 9.9, balance).Goal == AiGoal.Search,
            "An invalid completed goal ends without waiting for a timer");
        Check(AiDecisionModel.Select(s, AiGoal.Fight, 10, 0, balance).Goal == AiGoal.Search,
            "Healthy opening AI searches when enemy spawns are outside vision");
        s.HasEnemyMemory = true;
        Check(AiDecisionModel.Select(s, AiGoal.Search, 10, 9.9, balance).Goal == AiGoal.Fight,
            "Last-known enemy memory takes priority over blind patrol");
        s.HasEnemyMemory = false; s.HasEnemy = true; s.EnemyHealth = 1f;
        Check(AiDecisionModel.Select(s, AiGoal.Search, 10, 9.9, balance).Goal == AiGoal.Fight,
            "A newly visible enemy immediately invalidates the search goal");
        s = new AiSituation { Health = 1f, HasEnemy = true, EnemyHealth = .3f,
            HasContestPack = true, ContestValue = .8f, PackDistance = 2f };
        Check(AiDecisionModel.Select(s, AiGoal.Fight, 10, 9.9, balance).Goal == AiGoal.Contest,
            "A visible weak enemy approaching a winnable pack race interrupts routine pursuit even at full health");
        s.UnderFire = true;
        Check(AiDecisionModel.Select(s, AiGoal.Contest, 10, 9.9, balance).Goal != AiGoal.Contest,
            "Projectile danger invalidates risky pack denial");
        s = new AiSituation { Health = 1f, HasPack = true, TeamHealValue = .5f, PackDistance = 3f };
        Check(AiDecisionModel.Select(s, AiGoal.Search, 10, 0, balance).Goal == AiGoal.Heal,
            "Full-health AI can deliberately collect a pack to heal nearby teammates");
        Check(AiPlayerTactics.PackDenial(.3f, 2f, 4f, 4.5f, 4.5f, true) > .5f,
            "A clear arrival advantage creates a pack denial opportunity");
        Check(AiPlayerTactics.PackDenial(.3f, 5f, 1f, 4.5f, 4.5f, true) == 0f,
            "Do not race for a pack the opponent will already have collected");
        Check(AiPlayerTactics.PackDenial(.3f, 2f, 4f, 4.5f, 4.5f, false) == 0f,
            "Enemy movement away from a pack is not interpreted as an attempt to heal");
        Check(AiPlayerTactics.PackDenial(.9f, 2f, 4f, 4.5f, 4.5f, true) == 0f,
            "Healthy opponents do not cause automatic pack hoarding");
        Check(AiPlayerTactics.PackDenial(.3f, 2f, 4f, 0f, 4.5f, true) == 0f,
            "An immobilized AI cannot win an arrival race");
        s = new AiSituation { Health = .15f, HasPack = true, CanRecover = true, HasContestPack = true,
            ContestValue = 1f, NeedsZoneEscape = true, MonsterHealth = 36, Damage = 18, Crowded = true };
        Check(AiDecisionModel.Select(s, AiGoal.Recover, 10, 9.9, balance).Goal == AiGoal.Zone,
            "An approaching poison boundary interrupts even committed farming, pack contests, and crowded retreat");
        s.NeedsZoneEscape = false; s.Crowded = false;
        Check(AiDecisionModel.Select(s, AiGoal.Zone, 10, 9.9, balance).Goal != AiGoal.Zone,
            "AI resumes normal decisions immediately after reaching safety");
        Check(ArenaPoison.Progress(1, 0, 90) == 0f && ArenaPoison.Progress(9, 10, 90) == 0f,
            "Inactive and not-yet-started poison have zero progress");
        Check(ArenaPoison.Progress(55, 10, 90) == .5f && ArenaPoison.Progress(100, 10, 90) == 1f,
            "Poison reaches halfway after 45 seconds and full coverage after 90 seconds");
        Rect halfSafe = ArenaPoison.SafeBounds(.5f);
        Check(halfSafe.width == ArenaMap.Width * .5f && halfSafe.height == ArenaMap.Height * .5f,
            "All four map edges advance symmetrically toward the center");
        Check(!ArenaPoison.Contains(halfSafe, ArenaMap.Field.min + Vector2.one)
            && ArenaPoison.Contains(halfSafe, ArenaMap.Center + Vector2.up * 5f), "Outside and safe positions use the same rectangle test");
        Check(!ArenaPoison.Contains(ArenaPoison.SafeBounds(1), ArenaMap.Center),
            "Full coverage includes the exact center rather than leaving a zero-size safe point");
        Check(ArenaPoison.TrySafePoint(halfSafe, ArenaMap.Field.min + Vector2.one, out Vector2 safePoint)
            && ArenaMap.CanStand(safePoint, ArenaMap.PlayerRadius) && ArenaPoison.Contains(halfSafe, safePoint),
            "AI escape targets are both safe and physically standable");
        Check(ArenaPoison.TrySafePoint(halfSafe, ArenaMap.Center, out safePoint)
            && ArenaMap.CanStand(safePoint, ArenaMap.PlayerRadius), "AI does not path into the solid building at the map center");
        Check(!ArenaPoison.TrySafePoint(ArenaPoison.SafeBounds(1), ArenaMap.Center, out _),
            "There is no fictitious escape target after the map is fully covered");
        for (byte team = 1; team <= 2; team++)
        for (ulong actor = 0; actor < 2; actor++)
        for (int step = 0; step < 6; step++)
            Check(ArenaMap.CanStand(AiPlayerTactics.SearchWaypoint(team, actor, step), ArenaMap.PlayerRadius),
                "Every mirrored search waypoint is a standable public map location");
        Check(Vector2.Distance(AiPlayerTactics.SearchWaypoint(1, 0, 2), ArenaMap.Spawn(2, 0)) <= balance.vision,
            "Search enters the enemy half instead of endlessly circling the center outside detection range");
        for (int hp = 1; hp <= 10; hp++)
        for (int mask = 0; mask < 16; mask++)
        {
            s = new AiSituation { Health = hp / 10f, HasEnemy = true, EnemyHealth = .5f,
                HasPack = (mask & 1) != 0, PackDistance = 6, CanRecover = (mask & 2) != 0,
                MonsterDistance = 4, MonsterHealth = 36, Damage = 18, Danger = (mask % 4) * .2f,
                Retreating = hp < 5, Hurt = (mask & 2) != 0,
                Crowded = (mask & 4) != 0, UnderFire = (mask & 8) != 0 };
            AiDecision d = AiDecisionModel.Select(s, AiGoal.Fight, 10, 0, balance);
            Check(d.Score(d.Goal) >= 0 && d.Score(d.Goal) <= 1, "Decision matrix always selects a valid normalized goal");
            Check(!(s.Crowded && d.Goal == AiGoal.Recover), "The matrix never farms inside a swarm");
        }
        Vector2 at = new(108, 120);
        var raw = new List<AiProjectile> { new(at - Vector2.right * 6, Vector2.right, 20f, .1f, 10f) };
        var perceived = new List<AiProjectile>();
        var perception = new AiProjectilePerception();
        perception.Observe(0, at, raw, perceived, balance);
        Check(perceived.Count == 0, "A newly fired bullet cannot trigger an instantaneous dodge or sidestep");
        perception.Observe(.2, at, raw, perceived, balance);
        Check(perceived.Count == 0, "No projectile information is available during the human reaction window");
        perception.Observe(.34, at, raw, perceived, balance);
        Check(perceived.Count == 1, "A sufficiently old observation becomes available after reaction delay");
        Check(perceived[0].Position.x > at.x, "A fast aimed shot can pass the AI before it reacts");
        perception.Clear(); raw.Clear();
        raw.Add(new AiProjectile(at - Vector2.right * 9, Vector2.right, 5, .1f, 20));
        perception.Observe(1, at, raw, perceived, balance); perception.Observe(1.4, at, raw, perceived, balance);
        Check(perceived.Count == 0, "Projectile awareness cannot extend beyond the finite attention radius");
        perception.Clear(); raw.Clear();
        for (int i = 0; i < 5; i++) raw.Add(new AiProjectile(at + Vector2.right * (3 + i), Vector2.left, 2f, .1f, 10));
        perception.Observe(2, at, raw, perceived, balance); perception.Observe(2.4, at, raw, perceived, balance);
        Check(perceived.Count == 2, "Attention is bounded instead of tracking every bullet in a barrage");
        Check(balance.dodgeInterval >= 2f && balance.mobilityInterval >= 5f && balance.projectileDodgeChance < .5f,
            "Default difficulty has deliberate gaps in projectile evasion");
        return checks;
    }
}
