using System;
using System.Collections.Generic;
using UnityEngine;

// Shared scoring and perception code is independent of NetworkFox and can be batch tested.
[Serializable]
internal sealed class AiBalance
{
    [Header("普通难度：感知与反应")]
    [Range(.15f, .5f)] public float thinkMin = .18f;
    [Range(.15f, .6f)] public float thinkMax = .26f;
    [Range(.2f, .7f)] public float reactionDelay = .32f;
    [Range(4f, 14f)] public float vision = 12f;
    [Range(4f, 10f)] public float projectileVision = 8f;
    [Range(.1f, .3f)] public float projectilePrediction = .22f;
    [Range(.2f, .8f)] public float movementHold = .42f;
    [Header("普通难度：有限闪避")]
    [Range(0f, .75f)] public float projectileDodgeChance = .45f;
    [Range(1.5f, 4f)] public float dodgeInterval = 2.2f;
    [Range(4.5f, 9f)] public float mobilityInterval = 5.5f;
    [Header("目标稳定性")]
    [Range(.3f, 1.5f)] public float goalCommitment = .75f;
    [Range(.03f, .25f)] public float switchAdvantage = .10f;
}

internal enum AiGoal { Fight, Retreat, Heal, Recover, Support, Search, Contest, Zone, ReceiveShield }
internal enum AiTaskStage { Approach, Strike, Reposition, Collect, Wait }

internal struct AiSituation
{
    internal float Health, Danger, PackDistance, MonsterDistance, MonsterHealth, Damage;
    internal float EnemyHealth, AllyDistance, AllyHealth;
    internal float TeamHealValue, ContestValue, ShieldSupportValue, ReceiveShieldValue;
    internal bool HasEnemy, HasEnemyMemory, HasPack, CanRecover, HasAlly, AllyPressured, Crowded, UnderFire, Hurt, Retreating;
    internal bool HasContestPack;
    internal bool NeedsZoneEscape;
}

internal struct AiDecision
{
    internal AiGoal Goal;
    internal float Fight, Retreat, Heal, Recover, Support, Search, Contest, Zone, ReceiveShield;
    internal bool Urgent, ShieldSupport;
    internal float Score(AiGoal goal) => goal switch
    {
        AiGoal.Fight => Fight, AiGoal.Retreat => Retreat, AiGoal.Heal => Heal,
        AiGoal.Recover => Recover, AiGoal.Support => Support, AiGoal.Search => Search, AiGoal.Contest => Contest, AiGoal.Zone => Zone, _ => ReceiveShield
    };
    internal string Reason => Goal switch
    {
        AiGoal.Heal => "安全血包的回血收益最高",
        AiGoal.Recover => "打怪获取回血机会，保持当前目标",
        AiGoal.Retreat => "生存风险超过当前进攻收益",
        AiGoal.Support when ShieldSupport => "队友受到威胁且缺少护盾，优先提供保护",
        AiGoal.Support => "靠近队友以支援或寻求保护",
        AiGoal.Search => "没有可见目标，沿地图通道推进搜索",
        AiGoal.Contest => "可见残血敌人正在接近血包，争取先手拾取",
        AiGoal.ReceiveShield => "友方护盾弹可安全接住，小幅调整位置获取保护",
        AiGoal.Zone => "毒区正在逼近，优先进入可站立的安全区域",
        _ => "维持进攻，寻找有效攻击窗口"
    };
}

internal static class AiDecisionModel
{
    internal static AiDecision Select(AiSituation s, AiGoal current, double now, double heldSince, AiBalance balance)
    {
        float need = 1f - Mathf.Clamp01(s.Health);
        float pressure = Mathf.Clamp01(s.Danger);
        if (s.UnderFire) pressure = Mathf.Max(pressure, .75f);
        if (s.Crowded) pressure = 1f;
        float efficiency = 1f / (1f + Mathf.Ceil(s.MonsterHealth / Mathf.Max(1f, s.Damage)) * .3f + s.MonsterDistance * .06f);
        var decision = new AiDecision
        {
            Fight = s.HasEnemy ? Mathf.Clamp01(.28f + s.Health * .30f + (1f - s.EnemyHealth) * .12f - need * .18f - pressure * .3f)
                : s.HasEnemyMemory ? .2f : 0f,
            Retreat = s.Health < .65f || pressure > .05f ? Mathf.Clamp01(.10f + need * .32f + pressure * .5f + (s.Crowded ? .25f : 0f)
                + (s.Hurt ? pressure * .1f : 0f) + (s.Retreating ? .06f : 0f)) : -1f,
            Heal = s.HasPack && (s.Health < .70f || s.TeamHealValue > 0f)
                ? Mathf.Clamp01(.59f + need * .4f + s.TeamHealValue * .2f - Mathf.Clamp01(s.PackDistance / 22f) * .18f - pressure * .1f) : -1f,
            Recover = s.CanRecover && s.Health < .65f && !s.Crowded && !s.UnderFire
                ? Mathf.Clamp01(.24f + need * .62f + efficiency * .10f - pressure * .3f) : -1f,
            Support = s.ShieldSupportValue > 0f && !s.Crowded && !s.UnderFire
                ? Mathf.Clamp01(.48f + s.ShieldSupportValue * .42f - pressure * .16f)
                : s.HasAlly && (s.Health < .4f || s.AllyHealth < .55f && s.AllyPressured)
                ? Mathf.Clamp01(.35f + need * .15f + (s.Health < .4f ? s.AllyHealth * .25f : (1f - s.AllyHealth) * .35f)
                    + (s.AllyPressured && s.Health >= .4f ? .15f : 0f) - s.AllyDistance / 10f * .12f - pressure * .1f) : -1f,
            Search = !s.HasEnemy && !s.HasEnemyMemory && !s.Crowded && !s.UnderFire ? .12f + Mathf.Clamp01(s.Health) * .22f : -1f,
            Contest = s.HasContestPack && !s.Crowded && !s.UnderFire
                ? Mathf.Clamp01(.38f + s.ContestValue * .55f - s.PackDistance / 22f * .1f - pressure * .3f) : -1f,
            ReceiveShield = s.ReceiveShieldValue > 0f && !s.Crowded && !s.UnderFire
                ? Mathf.Clamp01(.60f + s.ReceiveShieldValue * .28f - pressure * .15f) : -1f,
            Zone = s.NeedsZoneEscape ? 1f : -1f,
            ShieldSupport = s.ShieldSupportValue > 0f,
            Goal = AiGoal.Fight,
            Urgent = s.Crowded || pressure >= .9f
        };
        for (int index = 1; index < 9; index++)
        {
            AiGoal candidate = (AiGoal)index;
            if (decision.Score(candidate) > decision.Score(decision.Goal)) decision.Goal = candidate;
        }
        if (s.NeedsZoneEscape) { decision.Goal = AiGoal.Zone; decision.Urgent = true; return decision; }
        float currentScore = decision.Score(current);
        bool emergencySwitch = decision.Urgent && current is AiGoal.Fight or AiGoal.Recover or AiGoal.Support or AiGoal.Search or AiGoal.Contest;
        // Invalid goals end immediately. A newly available pack can interrupt a monster recovery task.
        bool packInterrupt = decision.Goal == AiGoal.Heal && (current == AiGoal.Recover || s.Health < .30f);
        bool contestInterrupt = decision.Goal is AiGoal.Contest or AiGoal.ReceiveShield;
        if (currentScore >= 0f && !emergencySwitch && !packInterrupt && !contestInterrupt
            && (now - heldSince < balance.goalCommitment || decision.Score(decision.Goal) < currentScore + balance.switchAdvantage))
            decision.Goal = current;
        return decision;
    }
}

// Delayed snapshots, finite visibility, and attention to at most two shots. No current-shot data leaks
// into steering while the player is still inside the reaction window.
internal sealed class AiProjectilePerception
{
    private sealed class Frame
    {
        internal double At = double.NegativeInfinity;
        internal readonly List<AiProjectile> Shots = new();
    }
    private readonly Frame[] frames = { new(), new(), new(), new(), new(), new(), new(), new() };
    private int cursor;

    internal void Clear()
    {
        foreach (Frame frame in frames) { frame.At = double.NegativeInfinity; frame.Shots.Clear(); }
    }

    internal void Observe(double now, Vector2 position, IReadOnlyList<AiProjectile> raw, List<AiProjectile> perceived, AiBalance balance)
    {
        Frame recorded = frames[cursor];
        cursor = (cursor + 1) % frames.Length;
        recorded.At = now; recorded.Shots.Clear();
        foreach (AiProjectile shot in raw)
            if (Vector2.Distance(position, shot.Position) <= balance.projectileVision && ArenaMap.Clear(position, shot.Position))
                recorded.Shots.Add(shot);
        Frame delayed = null;
        foreach (Frame frame in frames)
            if (frame.At <= now - balance.reactionDelay && (delayed == null || frame.At > delayed.At)) delayed = frame;
        perceived.Clear();
        if (delayed == null || double.IsNegativeInfinity(delayed.At)) return;
        float age = (float)(now - delayed.At);
        foreach (AiProjectile shot in delayed.Shots)
        {
            float travel = shot.Speed * age;
            if (travel >= shot.Remaining) continue;
            Vector2 point = shot.Position + shot.Direction * travel;
            if (!ArenaMap.Clear(position, point)) continue;
            perceived.Add(new AiProjectile(point, shot.Direction, shot.Speed, shot.Radius, shot.Remaining - travel,
                shot.Id, shot.Shield, shot.ShieldDuration));
            if (perceived.Count <= 2) continue;
            int farthest = 0;
            for (int index = 1; index < perceived.Count; index++)
                if ((perceived[index].Position - position).sqrMagnitude > (perceived[farthest].Position - position).sqrMagnitude) farthest = index;
            perceived.RemoveAt(farthest);
        }
    }
}
