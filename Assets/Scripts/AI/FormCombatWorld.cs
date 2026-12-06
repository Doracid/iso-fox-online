using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

internal struct FormVfxEvent : INetworkSerializable
{
    public uint Id;
    public byte Scope, Channel, Facing;
    public FormVisual Kind;
    public Vector2 Point, Direction;
    public float Radius, Duration, Speed, AngularSpeed;
    public double Started;
    public ulong Target, Owner;
    public bool Ranged;
    // Local dispatch metadata, carried separately by the TD RPC.
    internal byte TdTeam;
    internal bool TdUltimate;
    public FixedString128Bytes Form;

    // Area events reuse the projectile-speed slot for their visual tick interval.
    internal float DamageTickInterval { readonly get => Speed; set => Speed = value; }
    // Trap events use the facing byte to carry the caster's team at placement.
    internal byte TrapTeam { readonly get => Facing; set => Facing = value; }

    internal readonly bool IsFriendlyTrap(ulong viewer, byte team)
        => Owner == viewer && viewer != FormCombatWorld.NoActor || team != 0 && team == TrapTeam;

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref Id);
        serializer.SerializeValue(ref Scope);
        serializer.SerializeValue(ref Channel);
        serializer.SerializeValue(ref Facing);
        serializer.SerializeValue(ref Kind);
        serializer.SerializeValue(ref Point);
        serializer.SerializeValue(ref Direction);
        serializer.SerializeValue(ref Radius);
        serializer.SerializeValue(ref Duration);
        serializer.SerializeValue(ref Speed);
        serializer.SerializeValue(ref AngularSpeed);
        serializer.SerializeValue(ref Started);
        serializer.SerializeValue(ref Target);
        serializer.SerializeValue(ref Owner);
        serializer.SerializeValue(ref Ranged);
        serializer.SerializeValue(ref Form);
    }
}

internal sealed class FormCombatWorld
{
    internal const float ExplosionLifetime = .56f;
    internal const int TrapLimit = 4;
    internal const float TrapArmSeconds = 1.0f;
    internal const float TrapWarningSeconds = 1.8f;
    internal const double BombPassCooldown = .22d;
    internal const float BombFriendlyDamageRatio = .35f;
    private const float ReturnCatchRadius = .1f;
    private const double ReturnVisualInterval = .06d;
    private const double EnemyTrackingDelay = .12d;
    private const double EnemyTrackingDuration = .65d;
    private const float EnemyAcquireHalfAngle = 30f;
    private const float EnemyKeepHalfAngle = 60f;
    internal const uint ProjectileIdFlag = 0x80000000;
    internal const ulong NoActor = ulong.MaxValue;
    internal const ulong Dummy = ulong.MaxValue - 1;
    internal const ulong PreviewCaster = 0;
    internal static ulong Monster(uint id) => (1UL << 63) | id;

    internal const byte TdScope = 4;
    internal static ulong TdUnitActorId(uint unitId) => (3UL << 62) | unitId;
    internal static ulong TdBaseActorId(int slot) => (3UL << 62) | (1UL << 32) | (uint)slot;
    internal static bool IsTdBase(ulong id) => id >> 32 == ((3UL << 30) | 1UL);

    internal readonly struct Caster
    {
        internal readonly ulong Id;
        internal readonly byte Team;
        internal readonly float DamageMultiplier;
        internal readonly FixedString128Bytes FormId;
        internal readonly bool CompetitiveLimits, TdUltimate;
        internal readonly NetworkFox Player;

        internal Caster(ulong id, byte team, float damageMultiplier = 1f, FixedString128Bytes formId = default,
            bool competitiveLimits = false, NetworkFox player = null, bool tdUltimate = false)
        {
            Id = id;
            Team = team;
            DamageMultiplier = damageMultiplier;
            FormId = formId;
            CompetitiveLimits = competitiveLimits;
            TdUltimate = tdUltimate;
            Player = player;
        }
    }

    internal readonly struct Actor
    {
        internal readonly ulong Id;
        internal readonly int Team;
        internal readonly Vector2 Position;
        internal readonly float Radius;
        internal readonly bool Immune;
        internal readonly NetworkFox Player;
        internal readonly float Health;
        internal readonly float MaxHealth;

        internal Actor(ulong id, int team, Vector2 position, float radius, bool immune = false, NetworkFox player = null,
            float health = 0f, float maxHealth = 0f)
        {
            Id = id;
            Team = team;
            Position = position;
            Radius = radius;
            Immune = immune;
            Player = player;
            Health = health;
            MaxHealth = maxHealth > 0f ? maxHealth : health > 0f ? health : 100f;
        }
    }

    internal delegate bool DamageActor(NetworkFox owner, Actor actor, Vector2 at, Vector2 direction,
        float amount, float push, bool direct, uint shot, bool damageTick);

    internal sealed class Cast
    {
        internal bool Swapped, HitEnemy, BacklashArmed, BacklashResolved, AllShotsFired;
        internal int ActiveShots;
        internal Caster Owner;
        internal FormAttack Skill;
        internal bool Ranged;
        internal float BacklashDuration;
    }

    private sealed class Projectile
    {
        internal uint Id;
        internal int Stage;
        internal float Remaining, Scale, AngularSpeed;
        internal Vector2 Point, Direction;
        internal Caster Owner;
        internal byte ForcedTeam;
        internal ulong ForcedCasterId;
        internal FormAttack Skill;
        internal FormMechanic AllyShield;
        internal FixedString128Bytes Form;
        internal double DisplayAt;
        internal ulong TrackingTarget = NoActor;
        internal double ReleasedAt;
        internal bool TrackingEnded;
        internal ulong MotionTarget = NoActor;
        internal Vector2 TargetSample, TargetVelocity;
        internal double TargetSampleAt;
        internal Cast Cast;
        internal float ReturnBudget;
        internal readonly HashSet<ulong> Hit = new();
    }

    private readonly byte scope;
    private readonly Func<int> skillPointLimit;
    private ArenaCompetitiveLimits CompetitiveLimits => new(skillPointLimit?.Invoke() ?? WorkshopBudget.DefaultLimit);
    private readonly Func<double> clock;
    private readonly Func<List<Actor>> actors;
    internal delegate bool DamageActorEx(Caster owner, Actor actor, Vector2 at, Vector2 direction,
        float amount, float push, bool direct, uint shot, bool damageTick, bool positiveHit);
    private readonly DamageActorEx damage;
    private readonly Func<ulong, FormMechanic[]> tdPassives;
    private readonly Action<Caster, float> tdBacklash;
    private readonly Func<ulong, bool> tdSourceActive, tdTargetActive;
    private readonly Func<Vector2, Vector2, float, float, float> travel;
    private readonly Func<Vector2, Vector2, bool> clear;
    private readonly Action<FormVfxEvent> emit;
    private readonly Func<Vector2, float, bool> canStand;
    private readonly Action<Actor, Vector2> moveActor;
    private readonly Func<Vector2, Vector2, float, float, float> moveTravel;
    private readonly Func<Actor, float, bool> healActor;
    private readonly Action<NetworkFox, Actor, FormMechanic> arenaBuff;
    private readonly Func<Rect> areaBounds;
    private static readonly FormAttack PassiveHostSkill = new() { enabled = true, name = "被动", effects = Array.Empty<FormMechanic>() };
    private readonly Action<Actor, float> selfSacrifice;
    private readonly Action<NetworkFox, bool, float> backlashPenalty;
    private readonly Func<FormMechanic[]> previewPassives;
    private readonly Action<string> onTrigger;
    private readonly Dictionary<ulong, FormStatusSet> statuses = new();
    private readonly Dictionary<(ulong, ulong), double> rootRecovery = new(), crippleRecovery = new(), displacementRecovery = new();
    private readonly Dictionary<(ulong Caster, ulong Target, int Effect), int> hitCounters = new();
    private readonly Dictionary<(ulong, int), int> hurtCounters = new();
    private readonly Dictionary<(ulong, int), double> passiveCooldowns = new();
    private readonly List<FormField> fields = new();
    private readonly List<Projectile> projectiles = new();
    private readonly List<FormStatusSet.Entry> contagionScratch = new();
    private double nextContagionTick;
    private bool inReaction;
    private uint ids;
    private double now => clock();

    internal FormCombatWorld(byte scope, Func<double> clock, Func<List<Actor>> actors, DamageActor damage,
        Func<Vector2, Vector2, float, float, float> travel, Func<Vector2, Vector2, bool> clear, Action<FormVfxEvent> emit,
        Func<Vector2, float, bool> canStand = null, Action<Actor, Vector2> moveActor = null,
        Func<Actor, float, bool> healActor = null, Func<Vector2, Vector2, float, float, float> moveTravel = null,
        Action<NetworkFox, Actor, FormMechanic> arenaBuff = null, Func<Rect> areaBounds = null,
        Action<Actor, float> selfSacrifice = null, Action<NetworkFox, bool, float> backlashPenalty = null,
        Func<FormMechanic[]> previewPassives = null, Action<string> onTrigger = null, Func<int> skillPointLimit = null,
        DamageActorEx damageActorEx = null, Func<ulong, FormMechanic[]> tdPassives = null,
        Action<Caster, float> tdBacklash = null, Func<ulong, bool> tdSourceActive = null, Func<ulong, bool> tdTargetActive = null)
    {
        this.scope = scope;
        this.skillPointLimit = skillPointLimit;
        this.clock = clock;
        this.actors = actors;
        this.damage = damageActorEx ?? ((owner, actor, at, dir, amount, push, direct, shot, tick, positiveHit) =>
            damage(owner.Player, actor, at, dir, amount, push, direct, shot, tick));
        this.tdPassives = tdPassives;
        this.tdBacklash = tdBacklash;
        this.tdSourceActive = tdSourceActive;
        this.tdTargetActive = tdTargetActive;
        this.travel = travel;
        this.clear = clear;
        this.emit = emit;
        this.canStand = canStand;
        this.moveActor = moveActor;
        this.moveTravel = moveTravel ?? travel;
        // Apply recipient debuffs once for all healing sources, including pickups, drain and recall.
        this.healActor = healActor == null ? null : (actor, amount) =>
            healActor(actor, amount * HealingMultiplier(actor.Id));
        this.arenaBuff = arenaBuff;
        this.areaBounds = areaBounds;
        this.selfSacrifice = selfSacrifice;
        this.backlashPenalty = backlashPenalty;
        this.previewPassives = previewPassives;
        this.onTrigger = onTrigger;
    }

    internal void Reset()
    {
        foreach (Projectile shot in projectiles)
            shot.Skill.Release();
        projectiles.Clear();
        fields.Clear();
        statuses.Clear();
        rootRecovery.Clear();
        crippleRecovery.Clear();
        displacementRecovery.Clear();
        hitCounters.Clear();
        hurtCounters.Clear();
        passiveCooldowns.Clear();
    }

    // Run between ticks so projectile/field sweeps can finish simultaneous impacts.
    internal void RemoveEliminatedSources()
    {
        for (int i = projectiles.Count - 1; i >= 0; i--)
        {
            var shot = projectiles[i];
            if (SourceActive(shot.Owner)) continue;
            Stop(shot.Id, 3);
            shot.Skill.Release();
            projectiles.RemoveAt(i);
        }
        for (int i = fields.Count - 1; i >= 0; i--)
        {
            if (SourceActive(fields[i].Owner)) continue;
            Stop(fields[i].VisualId, 1);
            fields.RemoveAt(i);
        }
        foreach (var set in statuses.Values) set.RemoveSources(tdSourceActive, StopStatus);
    }

    internal void Forget(ulong id)
    {
        if (statuses.Remove(id, out FormStatusSet set))
            set.Clear(StopStatus);
        RemoveHitCounterKeys(id);
        RemoveActorKeys(hurtCounters, id);
        RemoveActorKeys(passiveCooldowns, id);
    }

    private void RemoveHitCounterKeys(ulong id)
    {
        List<(ulong, ulong, int)> stale = null;
        foreach (var key in hitCounters.Keys)
            if (key.Caster == id || key.Target == id) (stale ??= new()).Add(key);
        if (stale == null) return;
        foreach (var key in stale) hitCounters.Remove(key);
    }

    private static void RemoveActorKeys<T>(Dictionary<(ulong, int), T> map, ulong id)
    {
        List<(ulong, int)> stale = null;
        foreach (var key in map.Keys)
            if (key.Item1 == id) (stale ??= new()).Add(key);
        if (stale == null) return;
        foreach (var key in stale) map.Remove(key);
    }

    private uint Next() => (++ids) | ProjectileIdFlag;
    private Caster FromPlayer(NetworkFox player) => new(player != null ? player.CombatId : scope == 3 ? PreviewCaster : NoActor,
        scope == 2 && player != null ? player.ArenaTeam : (byte)1, player: player);
    private Caster FromActor(Actor actor) => scope == TdScope ? new Caster(actor.Id, (byte)actor.Team) : FromPlayer(actor.Player);
    private byte FieldTeam(FormField field) => field.ForcedTeam != 0 ? field.ForcedTeam : Team(field.Owner);
    private byte Team(Caster owner) => scope == 2 && owner.Player != null ? owner.Player.ArenaTeam : owner.Team;
    private bool Eligible(Actor actor, Caster owner) => actor.Team != Team(owner) && !actor.Immune;
    private bool IsAlly(Actor actor, Caster owner) => (scope == TdScope ? !actor.Immune && !IsTdBase(actor.Id) : actor.Player != null || scope == 3)
        && actor.Id != owner.Id && actor.Team == Team(owner);
    private bool UsesCompetitiveLimits(Caster owner) => scope == TdScope ? owner.CompetitiveLimits
        : scope == 2 && owner.Player != null && owner.Player.EquippedCombat?.WorkshopSkills != null;
    private ulong OwnerId(Caster owner) => scope == TdScope || owner.Player != null ? owner.Id : NoActor;
    private static FixedString128Bytes FormId(Caster owner) => owner.Player != null ? new(owner.Player.CurrentFormId) : owner.FormId;
    private bool SourceActive(Caster owner) => owner.Player != null ? owner.Player.IsSpawned
        : scope == 3 || scope == TdScope && (tdSourceActive?.Invoke(owner.Id) ?? true);
    private FormMechanic[] Passives(Caster owner) => scope == TdScope ? tdPassives?.Invoke(owner.Id)
        : owner.Player != null ? owner.Player.EquippedCombat?.WorkshopPassives : scope == 3 ? previewPassives?.Invoke() : null;
    internal bool Disarmed(ulong id) => statuses.TryGetValue(id, out var set) && set.Has(FormVisual.cripple, now);

    private byte ShotTeam(Projectile shot) => shot.ForcedTeam != 0 ? shot.ForcedTeam : Team(shot.Owner);
    private ulong ShotCasterId(Projectile shot) => shot.ForcedCasterId != 0 ? shot.ForcedCasterId : shot.Owner.Id;
    private bool ShotEligible(Actor actor, Projectile shot) => actor.Team != ShotTeam(shot) && !actor.Immune;
    private bool ShotIsAlly(Actor actor, Projectile shot)
        => shot.ForcedTeam != 0 ? !actor.Immune && actor.Id != ShotCasterId(shot) && actor.Team == ShotTeam(shot) : IsAlly(actor, shot.Owner);
    private void Send(FormVfxEvent v)
    {
        v.Scope = scope;
        v.Started = now;
        emit(v);
    }

    private void Stop(uint id, byte channel)
    {
        if (id != 0)
            Send(new FormVfxEvent { Id = id, Channel = channel });
    }

    internal void CancelVisual(uint id) => Stop(id, 1);

    internal bool ProjectileThreat(byte team, Vector2 position)
    {
        foreach (Projectile shot in projectiles)
            if (shot.Owner.Player != null && Team(shot.Owner) != team
                && (shot.Point - position).sqrMagnitude < 16f
                && Vector2.Dot(position - shot.Point, shot.Direction) > 0f)
                return true;
        return false;
    }

    internal void ObserveAiProjectiles(byte team, Vector2 position, List<AiProjectile> result)
    {
        foreach (Projectile shot in projectiles)
            if (shot.Owner.Player != null && Team(shot.Owner) != team
                && (shot.Point - position).sqrMagnitude < 144f && clear(position, shot.Point))
                result.Add(new AiProjectile(shot.Point, shot.Direction, shot.Skill.speed, shot.Skill.radius, shot.Remaining));
    }

    internal void ObserveAiShieldProjectiles(NetworkFox bot, List<AiProjectile> result)
    {
        result.Clear();
        foreach (Projectile shot in projectiles)
            if (shot.Owner.Player != null && shot.Owner.Player != bot && Team(shot.Owner) == bot.ArenaTeam
                && shot.AllyShield != null && (shot.TrackingTarget == NoActor || shot.TrackingTarget == bot.CombatId)
                && (shot.Point - bot.TrialPosition).sqrMagnitude <= 64f && clear(bot.TrialPosition, shot.Point))
                result.Add(new AiProjectile(shot.Point, shot.Direction, shot.Skill.speed, shot.Skill.radius, shot.Remaining,
                    shot.Id, shot.AllyShield.strength, shot.AllyShield.duration));
    }

    internal float ShieldState(ulong actor, out float potency, out float remaining)
    {
        potency = remaining = 0f;
        return statuses.TryGetValue(actor, out FormStatusSet set) ? set.ShieldState(now, out potency, out remaining) : 0f;
    }

    internal bool DodgeBlocked(ulong actor)
        => statuses.TryGetValue(actor, out FormStatusSet set) && set.DodgeBlocked(now);

    internal bool CastBlocked(ulong actor)
        => statuses.TryGetValue(actor, out FormStatusSet set) && set.CastBlocked(now);

    internal bool IsStasis(ulong actor)
        => statuses.TryGetValue(actor, out FormStatusSet set) && set.IsStasis(now);

    internal bool IsStealthed(ulong actor)
        => statuses.TryGetValue(actor, out FormStatusSet set) && set.IsStealthed(now);

    internal bool IsBlinded(ulong actor)
        => statuses.TryGetValue(actor, out FormStatusSet set) && set.IsBlinded(now);

    internal bool IsOiled(ulong actor)
        => statuses.TryGetValue(actor, out FormStatusSet set) && set.HasVisual(FormVisual.oiled, now);

    internal bool TryGetTauntSource(ulong actor, out NetworkFox taunter)
    {
        taunter = null;
        if (!statuses.TryGetValue(actor, out FormStatusSet set) || !set.TryGetTauntSource(now, out NetworkFox candidate))
            return false;
        if (IsStealthed(candidate.CombatId) || IsStasis(candidate.CombatId))
            return false;
        taunter = candidate;
        return true;
    }

    internal bool TryGetFearDirection(ulong actor, Vector2 position, out Vector2 fleeDirection)
    {
        fleeDirection = default;
        if (!statuses.TryGetValue(actor, out FormStatusSet set) || !set.TryGetFearAnchor(now, out Vector2 anchor))
            return false;
        Vector2 away = position - anchor;
        fleeDirection = away.sqrMagnitude > .0001f ? away.normalized : Vector2.right;
        return true;
    }

    internal float ConsumeStealthBonus(ulong actor)
    {
        if (!statuses.TryGetValue(actor, out FormStatusSet set)) return 0f;
        return set.ConsumeStealth(now, StopStatus);
    }

    internal void ClearProjectiles()
    {
        foreach (Projectile shot in projectiles)
        {
            Stop(shot.Id, 3);
            shot.Skill.Release();
        }
        projectiles.Clear();
    }

    internal void DescribeStatuses(ulong actor, List<string> output)
    {
        if (output == null) return;
        if (statuses.TryGetValue(actor, out FormStatusSet set))
            set.DescribeActive(now, output);
    }

    internal bool HasStatus(ulong actor, FormVisual visual)
        => statuses.TryGetValue(actor, out FormStatusSet set) && set.HasVisual(visual, now);

    internal void ClearActorStatuses(ulong actor)
    {
        if (statuses.TryGetValue(actor, out FormStatusSet set))
        {
            set.Clear(StopStatus);
            statuses.Remove(actor);
        }
    }

    internal void ApplyExternalStatus(NetworkFox source, ulong targetId, Vector2 targetPos, FormMechanic effect, ulong linkedActorId = NoActor)
    {
        if (effect == null) return;
        Status(FromPlayer(source), PassiveHostSkill, false, effect, targetId, targetPos);
        if (linkedActorId != NoActor && statuses.TryGetValue(targetId, out FormStatusSet set)
            && set.TryGetSoulLink(now, out FormStatusSet.Entry link))
            link.LinkedActorId = linkedActorId;
    }

    internal void SpawnExternalField(NetworkFox source, FormMechanic effect, Vector2 point, Vector2 direction, byte forcedTeam = 2)
    {
        if (effect == null) return;
        var hostSkill = new FormAttack { enabled = true, name = "魔王天灾", fieldOnly = true, effects = Array.Empty<FormMechanic>() };
        CreateField(FromPlayer(source), hostSkill, true, effect, point, direction, isExternalSpell: true, forcedTeam: forcedTeam);
    }

    internal int ActiveRaidSpellCount()
    {
        double at = now;
        int count = 0;
        for (int i = 0; i < fields.Count; i++)
        {
            FormField f = fields[i];
            if (f.Ends > at && (f.IsExternalSpell || f.ForcedTeam == 2 || (f.Owner.Player != null && Team(f.Owner) == 2)))
                count++;
        }
        for (int i = 0; i < projectiles.Count; i++)
        {
            Projectile p = projectiles[i];
            if (p.Owner.Player != null && Team(p.Owner) == 2)
                count++;
        }
        foreach (FormStatusSet set in statuses.Values)
            if (set.HasBomb(at)) count++;
        return count;
    }

    internal void ClearRaidRoundEffects()
    {
        ClearProjectiles();
        for (int i = 0; i < fields.Count; i++)
            Stop(fields[i].VisualId, 1);
        fields.Clear();
        foreach (FormStatusSet set in statuses.Values)
            set.Clear(StopStatus);
        statuses.Clear();
        rootRecovery.Clear();
        crippleRecovery.Clear();
        displacementRecovery.Clear();
    }

    internal bool CanPassBomb(ulong carrierId)
    {
        double at = now;
        if (!statuses.TryGetValue(carrierId, out FormStatusSet fromSet) || !fromSet.HasBomb(at))
            return false;
        if (!fromSet.TryPeekPassableBomb(at, BombPassCooldown, out FormStatusSet.Entry bomb))
            return false;
        List<Actor> roster = actors();
        if (!FindActor(roster, carrierId, out Actor carrier))
            return false;
        return FindBombPassTarget(roster, carrier, bomb.Effect.radius, at) != null;
    }

    internal bool HasBomb(ulong actorId)
        => statuses.TryGetValue(actorId, out FormStatusSet set) && set.HasBomb(now);

    private Actor? FindBombPassTarget(List<Actor> roster, Actor carrier, float radius, double at)
    {
        Actor? best = null;
        float bestDistSq = float.MaxValue;
        foreach (Actor other in roster)
        {
            if (other.Id == carrier.Id || other.Immune || scope == TdScope && IsTdBase(other.Id)) continue;
            if (statuses.TryGetValue(other.Id, out FormStatusSet otherSet) && otherSet.HasBomb(at)) continue;
            if (!InArea(carrier.Position, radius, other.Position, other.Radius)) continue;
            if (!clear(carrier.Position, other.Position)) continue;
            float distSq = (other.Position - carrier.Position).sqrMagnitude;
            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                best = other;
            }
        }
        return best;
    }

    internal bool TryPassBomb(ulong carrierId, out ulong recipientId)
    {
        recipientId = NoActor;
        double at = now;
        if (!statuses.TryGetValue(carrierId, out FormStatusSet fromSet) || !fromSet.HasBomb(at))
            return false;
        List<Actor> roster = actors();
        if (!FindActor(roster, carrierId, out Actor carrier))
            return false;
        if (!fromSet.TryExtractBomb(at, BombPassCooldown, out FormStatusSet.Entry bomb))
            return false;
        if (FindBombPassTarget(roster, carrier, bomb.Effect.radius, at) is not Actor target)
        {
            fromSet.ReceiveBomb(bomb);
            return false;
        }
        StopStatus(bomb);
        if (target.Team != carrier.Team && (scope == TdScope || carrier.Player != null))
            bomb.Source = FromActor(carrier);
        bomb.PassedAt = at;
        bomb.FriendlyToCarrier = target.Team == Team(bomb.Source);
        bomb.VisualId = Next();
        if (!statuses.TryGetValue(target.Id, out FormStatusSet toSet))
        {
            toSet = new FormStatusSet();
            statuses.Add(target.Id, toSet);
        }
        toSet.ReceiveBomb(bomb);
        Vector2 delta = target.Position - carrier.Position;
        Flash(bomb.Source, bomb.Skill, bomb.Ranged, FormVisual.blink, carrier.Position,
            duration: .24f, direction: delta);
        Send(new FormVfxEvent
        {
            TdTeam = bomb.Source.Team, TdUltimate = bomb.Source.TdUltimate, Id = bomb.VisualId,
            Kind = FormVisual.bomb,
            Point = target.Position,
            Radius = bomb.Effect.radius,
            Duration = Mathf.Max(.05f, (float)(bomb.Until - at)),
            Target = target.Id,
            Owner = OwnerId(bomb.Source),
            Form = FormId(bomb.Source),
            Ranged = bomb.Ranged
        });
        recipientId = target.Id;
        onTrigger?.Invoke("传递炸弹");
        return true;
    }

    private void StopStatus(FormStatusSet.Entry entry) => Stop(entry.VisualId, 1);

    internal uint Flash(NetworkFox owner, FormAttack skill, bool ranged, FormVisual kind, Vector2 point,
        float radius = 0f, float duration = .3f, ulong target = NoActor, Vector2 direction = default, byte facing = 0, float speed = 0f)
        => Flash(FromPlayer(owner), skill, ranged, kind, point, radius, duration, target, direction, facing, speed);

    internal uint Flash(Caster owner, FormAttack skill, bool ranged, FormVisual kind, Vector2 point,
        float radius = 0f, float duration = .3f, ulong target = NoActor, Vector2 direction = default, byte facing = 0, float speed = 0f)
    {
        uint id = Next();
        Send(new FormVfxEvent { TdTeam = owner.Team, TdUltimate = owner.TdUltimate, Id = id, Kind = kind, Point = point, Radius = radius, Direction = direction,
            Duration = duration, Speed = speed, Target = target, Owner = OwnerId(owner), Ranged = ranged, Form = FormId(owner), Facing = facing });
        return id;
    }

    private void Status(Caster owner, FormAttack skill, bool ranged, FormMechanic effect, ulong target, Vector2 at, float actorHealth = 0f)
    {
        if (effect.Visual != FormVisual.stasis && IsStasis(target))
            return;
        if (scope == TdScope && IsTdBase(target))
            return;
        if (effect.Visual == FormVisual.root && UsesCompetitiveLimits(owner))
        {
            var pair = (owner.Id, target);
            if (rootRecovery.TryGetValue(pair, out double ready) && ready > now) return;
            rootRecovery[pair] = now + effect.duration + WorkshopBudget.RootRecovery;
        }
        if (effect.Visual == FormVisual.cripple && UsesCompetitiveLimits(owner))
        {
            var pair = (owner.Id, target);
            if (crippleRecovery.TryGetValue(pair, out double ready) && ready > now) return;
            crippleRecovery[pair] = now + effect.duration + WorkshopBudget.CrippleRecovery;
        }
        if (!statuses.TryGetValue(target, out FormStatusSet set))
        {
            set = new FormStatusSet();
            statuses.Add(target, set);
        }
        if (effect.Visual == FormVisual.cleanse)
        {
            set.Clear(StopStatus, true);
            Flash(owner, skill, ranged, FormVisual.cleanse, at, duration: .78f, target: target);
            return;
        }
        if (effect.Visual == FormVisual.purge)
        {
            // Purge strips shields and buffs WITHOUT triggering onShieldBreak.
            int purged = set.PurgePositive(now, StopStatus);
            Flash(owner, skill, ranged, FormVisual.purge, at, duration: .55f, target: target);
            if (purged > 0)
            {
                var purgeSlow = new FormMechanic { kind = "slow", trigger = "hit", duration = Mathf.Min(2.4f, .7f * purged), strength = .25f };
                Status(owner, skill, ranged, purgeSlow, target, at);
                onTrigger?.Invoke($"破魔驱散({purged})");
            }
            return;
        }
        // Cross-mechanic elemental & status reactions:
        if (effect.Visual == FormVisual.slow && set.HasVisual(FormVisual.conductive, now))
        {
            effect = new FormMechanic { kind = "chill", trigger = effect.trigger, duration = Mathf.Max(2f, effect.duration), strength = .30f };
        }
        if (effect.Visual == FormVisual.chill && set.HasVisual(FormVisual.conductive, now))
        {
            set.RemoveVisual(FormVisual.conductive, StopStatus);
            set.RemoveVisual(FormVisual.chill, StopStatus);
            var instantFreeze = new FormMechanic { kind = "freeze", trigger = effect.trigger, duration = 1.4f };
            onTrigger?.Invoke("水冰瞬冻");
            Status(owner, skill, ranged, instantFreeze, target, at);
            return;
        }
        if (effect.Visual == FormVisual.burn && (set.HasVisual(FormVisual.conductive, now) || set.HasVisual(FormVisual.freeze, now)))
        {
            set.RemoveVisual(FormVisual.conductive, StopStatus);
            set.RemoveVisual(FormVisual.freeze, StopStatus);
            Flash(owner, skill, ranged, FormVisual.cleanse, at, duration: .35f, target: target);
            onTrigger?.Invoke("冰火互消");
            return;
        }
        if (effect.Visual == FormVisual.conductive)
        {
            set.RemoveVisual(FormVisual.oiled, StopStatus);
            if (set.RemoveVisual(FormVisual.burn, StopStatus) > 0)
            {
                Flash(owner, skill, ranged, FormVisual.cleanse, at, duration: .35f, target: target);
                onTrigger?.Invoke("水火扑灭");
                return;
            }
        }
        if (effect.Visual == FormVisual.burn && set.HasVisual(FormVisual.oiled, now) && !inReaction)
        {
            set.RemoveVisual(FormVisual.oiled, StopStatus);
            DetonateOil(owner, skill, ranged, at);
        }
        var entry = set.Apply(effect, owner, now, Team(owner));
        if (effect.Visual == FormVisual.chill && entry.Stacks >= 3)
        {
            set.RemoveVisual(FormVisual.chill, StopStatus);
            var stackFreeze = new FormMechanic { kind = "freeze", trigger = effect.trigger, duration = 1.4f };
            onTrigger?.Invoke("霜寒冰封");
            Status(owner, skill, ranged, stackFreeze, target, at);
            return;
        }
        if (effect.Visual is FormVisual.bomb or FormVisual.recall && entry.VisualId != 0)
            return;
        entry.Skill = skill;
        entry.Ranged = ranged;
        if (entry.VisualId == 0)
            entry.VisualId = Next();
        if (effect.Visual is FormVisual.silence or FormVisual.freeze or FormVisual.stasis)
        {
            if (FindActor(actors(), target, out Actor silencedActor) && silencedActor.Player != null)
                silencedActor.Player.InterruptWorkshopCast();
        }
        if (effect.Visual == FormVisual.tether)
        {
            entry.Anchor = at;
            float tetherRadius = effect.radius > 0f ? effect.radius : 3.2f;
            Send(new FormVfxEvent { Id = entry.VisualId, Kind = FormVisual.tether, Point = at, Radius = tetherRadius,
                Duration = (float)(entry.Until - now), Target = target, Owner = OwnerId(owner), Form = FormId(owner), Ranged = ranged });
            return;
        }
        if (effect.Visual == FormVisual.fear)
        {
            entry.Anchor = owner.Player != null && owner.Player.IsSpawned ? owner.Player.TrialPosition : at;
        }
        if (effect.Visual == FormVisual.soul_link && entry.LinkedActorId == 0)
        {
            entry.LinkedActorId = owner.Id;
        }
        if (effect.Visual == FormVisual.recall)
        {
            entry.Anchor = at;
            entry.AnchorHealth = actorHealth;
            Send(new FormVfxEvent { TdTeam = owner.Team, TdUltimate = owner.TdUltimate, Id = entry.VisualId, Kind = FormVisual.recall, Point = at, Radius = .55f,
                Duration = (float)(entry.Until - now), Target = NoActor, Owner = OwnerId(owner), Form = FormId(owner), Ranged = ranged });
            return;
        }
        Send(new FormVfxEvent { TdTeam = owner.Team, TdUltimate = owner.TdUltimate, Id = entry.VisualId, Kind = effect.Visual, Point = at,
            Radius = effect.Visual is FormVisual.bomb or FormVisual.magnetize or FormVisual.contagion ? effect.radius : 0f,
            Duration = (float)(entry.Until - now), Target = target, Owner = OwnerId(owner), Form = FormId(owner), Ranged = ranged });
    }

    private void DetonateOil(Caster owner, FormAttack skill, bool ranged, Vector2 center)
    {
        if (inReaction) return;
        inReaction = true;
        try
        {
            onTrigger?.Invoke("油火爆燃");
            var fireBlast = new FormMechanic { kind = "blast", trigger = "hit", radius = 2.4f, damage = 22f };
            CreateField(owner, skill ?? PassiveHostSkill, ranged, fireBlast, center, Vector2.right);
            var fireZone = new FormMechanic { kind = "pulse", trigger = "hit", radius = 2.1f, damage = 5f, interval = .5f, duration = 2.5f };
            CreateField(owner, skill ?? PassiveHostSkill, ranged, fireZone, center, Vector2.right);
        }
        finally { inReaction = false; }
    }

    internal void Trigger(NetworkFox owner, FormAttack skill, bool ranged, string trigger,
        Vector2 point, Vector2 direction, ulong target = NoActor, Cast cast = null, float hitDamage = 0f,
        float targetHpRatio = -1f, ulong hitActorId = NoActor)
        => Trigger(FromPlayer(owner), skill, ranged, trigger, point, direction, target, cast, hitDamage, targetHpRatio, hitActorId);

    internal void Trigger(Caster owner, FormAttack skill, bool ranged, string trigger,
        Vector2 point, Vector2 direction, ulong target = NoActor, Cast cast = null, float hitDamage = 0f,
        float targetHpRatio = -1f, ulong hitActorId = NoActor)
    {
        if (skill?.effects == null) return;
        ulong casterId = owner.Id;
        foreach (FormMechanic effect in skill.effects)
        {
            if (effect == null || effect.IsAllyShield)
                continue;
            if (skill.IsTrackedHeal(effect))
            {
                if (trigger == "ally") ExecuteEffect(owner, skill, ranged, effect, point, direction, target, cast, hitDamage);
                continue;
            }
            bool matches = effect.trigger == trigger;
            if (!matches && trigger == "hit")
            {
                if (effect.trigger == "everyN")
                {
                    ulong counterTarget = hitActorId != NoActor ? hitActorId : target;
                    if (counterTarget != NoActor)
                    {
                        var key = (casterId, counterTarget, RuntimeHelpers.GetHashCode(effect));
                        int count = (hitCounters.TryGetValue(key, out int prev) ? prev : 0) + 1;
                        hitCounters[key] = count;
                        int required = Math.Max(2, effect.triggerCount);
                        matches = count % required == 0;
                        if (matches) onTrigger?.Invoke($"同目标命中({required})");
                    }
                }
                else if (effect.trigger == "lowTargetHp")
                {
                    float ratio = targetHpRatio;
                    if (ratio < 0f && target != NoActor && FindActor(actors(), target, out Actor targetActor) && targetActor.MaxHealth > 0f)
                        ratio = targetActor.Health / targetActor.MaxHealth;
                    matches = ratio >= 0f && ratio <= effect.triggerParam + .0001f;
                    if (matches) onTrigger?.Invoke($"目标低血(≤{Mathf.RoundToInt(effect.triggerParam * 100f)}%)");
                }
            }
            if (!matches) continue;
            if (trigger == "onKill") onTrigger?.Invoke("击败敌人");
            ExecuteEffect(owner, skill, ranged, effect, point, direction, target, cast, hitDamage);
        }
    }

    internal void TriggerPassive(NetworkFox owner, string triggerKind, Vector2 point, Vector2 direction, ulong casterIdOverride = NoActor)
        => TriggerPassive(FromPlayer(owner), triggerKind, point, direction, casterIdOverride);

    internal void TriggerPassive(Caster owner, string triggerKind, Vector2 point, Vector2 direction, ulong casterIdOverride = NoActor)
    {
        FormMechanic[] passives = Passives(owner);
        if (passives == null || passives.Length == 0) return;
        ulong casterId = casterIdOverride != NoActor ? casterIdOverride : owner.Id;
        double at = now;
        bool announced = false;
        Vector2 heading = direction.sqrMagnitude > .0001f ? direction.normalized : Vector2.right;
        foreach (FormMechanic effect in passives)
        {
            if (effect == null || effect.trigger != triggerKind) continue;
            var key = (casterId, RuntimeHelpers.GetHashCode(effect));
            if (passiveCooldowns.TryGetValue(key, out double readyAt) && readyAt > at) continue;
            float icd = triggerKind switch
            {
                "onDodge" => .05f,
                "onShieldBreak" => 1.5f,
                "lowSelfHp" => Mathf.Max(2f, effect.triggerCooldown),
                "onHurtN" => 1.2f,
                "onKill" => .5f,
                _ => 1f
            };
            passiveCooldowns[key] = at + icd;
            if (!announced)
            {
                announced = true;
                onTrigger?.Invoke("被动 · " + PassiveLabel(triggerKind));
            }
            ExecuteEffect(owner, PassiveHostSkill, false, effect, point, heading, NoActor, null, 0f);
        }
    }

    internal void NotifyDamaged(NetworkFox victim, ulong victimId, Vector2 position, float health, float maxHealth, bool enemyHit)
        => NotifyDamaged(FromPlayer(victim), victimId, position, health, maxHealth, enemyHit);

    internal void NotifyDamaged(Caster victim, ulong victimId, Vector2 position, float health, float maxHealth, bool enemyHit)
    {
        FormMechanic[] passives = Passives(victim);
        if (passives == null || passives.Length == 0 || health <= 0f) return;
        double at = now;
        float hpRatio = maxHealth > 0f ? health / maxHealth : 1f;
        foreach (FormMechanic effect in passives)
        {
            if (effect == null) continue;
            var key = (victimId, RuntimeHelpers.GetHashCode(effect));
            if (effect.trigger == "lowSelfHp")
            {
                if (hpRatio > effect.triggerParam + .0001f) continue;
                if (passiveCooldowns.TryGetValue(key, out double readyAt) && readyAt > at) continue;
                passiveCooldowns[key] = at + Mathf.Max(2f, effect.triggerCooldown);
                onTrigger?.Invoke($"被动 · 自身低血(≤{Mathf.RoundToInt(effect.triggerParam * 100f)}%)");
                ExecuteEffect(victim, PassiveHostSkill, false, effect, position, Vector2.right, NoActor, null, 0f);
            }
            else if (effect.trigger == "onHurtN" && enemyHit)
            {
                int count = (hurtCounters.TryGetValue(key, out int prev) ? prev : 0) + 1;
                hurtCounters[key] = count;
                int targetCount = Math.Max(2, effect.triggerCount);
                if (count % targetCount != 0) continue;
                if (passiveCooldowns.TryGetValue(key, out double readyAt) && readyAt > at) continue;
                passiveCooldowns[key] = at + 1.2d;
                onTrigger?.Invoke($"被动 · 受击累计({targetCount})");
                ExecuteEffect(victim, PassiveHostSkill, false, effect, position, Vector2.right, NoActor, null, 0f);
            }
        }
    }

    private static string PassiveLabel(string triggerKind) => triggerKind switch
    {
        "onDodge" => "闪避后",
        "onShieldBreak" => "护盾破碎",
        "lowSelfHp" => "自身低血",
        "onHurtN" => "受击累计",
        "onKill" => "击败敌人",
        _ => triggerKind
    };

    private void ExecuteEffect(Caster owner, FormAttack skill, bool ranged, FormMechanic effect,
        Vector2 point, Vector2 direction, ulong target, Cast cast, float hitDamage)
    {
        if (effect.IsPact)
        {
            if (effect.Visual == FormVisual.bloodpact)
            {
                if (FindActor(actors(), owner.Id, out Actor caster))
                {
                    selfSacrifice?.Invoke(caster, effect.strength);
                    Flash(owner, skill, ranged, FormVisual.bloodpact, caster.Position, duration: .46f, target: caster.Id);
                }
            }
            else if (effect.Visual == FormVisual.whiffbacklash)
            {
                if (cast != null)
                {
                    cast.BacklashArmed = true;
                    cast.Owner = owner;
                    cast.Skill = skill;
                    cast.Ranged = ranged;
                    cast.BacklashDuration += effect.duration;
                }
            }
            else if (effect.Visual == FormVisual.vulnerable)
            {
                if (FindActor(actors(), owner.Id, out Actor caster))
                    Status(owner, skill, ranged, effect, caster.Id, caster.Position);
            }
            else if (effect.Visual == FormVisual.friendlyfire)
            {
                if (FindActor(actors(), owner.Id, out Actor caster))
                    Flash(owner, skill, ranged, FormVisual.friendlyfire, caster.Position, duration: .36f, target: caster.Id);
            }
            return;
        }
        if (effect.Visual == FormVisual.drain)
        {
            if (hitDamage > 0f && FindActor(actors(), owner.Id, out Actor caster))
            {
                float heal = hitDamage * effect.strength;
                if (UsesCompetitiveLimits(owner)) heal = Mathf.Min(heal, CompetitiveLimits.DrainHeal);
                if (heal > .05f) healActor?.Invoke(caster, heal);
                Flash(owner, skill, ranged, FormVisual.drain, point, duration: .42f, target: caster.Id,
                    direction: caster.Position - point);
            }
            return;
        }
        if (effect.Visual == FormVisual.recall)
        {
            if (FindActor(actors(), owner.Id, out Actor caster))
                Status(owner, skill, ranged, effect, caster.Id, caster.Position, caster.Health);
            return;
        }
        if (effect.Visual == FormVisual.bomb && effect.target == "self")
        {
            if (FindActor(actors(), owner.Id, out Actor caster))
                Status(owner, skill, ranged, effect, caster.Id, caster.Position);
            return;
        }
        if (effect.Visual is FormVisual.reflect or FormVisual.stealth or FormVisual.thorns
            || (effect.Visual is FormVisual.stasis or FormVisual.magnetize or FormVisual.soul_link && effect.target == "self"))
        {
            if (FindActor(actors(), owner.Id, out Actor caster))
                Status(owner, skill, ranged, effect, caster.Id, caster.Position);
            return;
        }
        if (effect.Visual == FormVisual.taunt && (target == NoActor || effect.trigger is "release" or "onDodge" or "onShieldBreak" or "lowSelfHp" or "onHurtN" or "onKill"))
        {
            if (FindActor(actors(), owner.Id, out Actor caster))
            {
                float radius = effect.radius > 0f ? effect.radius : 4.5f;
                foreach (Actor enemy in actors())
                    if (Eligible(enemy, owner) && InArea(caster.Position, radius, enemy.Position, enemy.Radius))
                        Status(owner, skill, ranged, effect, enemy.Id, enemy.Position);
                Flash(owner, skill, ranged, FormVisual.taunt, caster.Position, radius, .45f, caster.Id);
            }
            return;
        }
        if (effect.IsPositionEffect)
            Move(owner, skill, ranged, effect, target, direction, cast);
        else if (effect.IsField)
            CreateField(owner, skill, ranged, effect, point, direction);
        else if (effect.Visual == FormVisual.heal && scope == TdScope &&
                 (target != NoActor || skill.IsTrackedHeal(effect) || effect.trigger is "impact" or "hit" or "onKill" or "everyN" or "lowTargetHp"))
        {
            HealArea(owner, point, effect.radius, effect.HealAmount);
            Flash(owner, skill, ranged, FormVisual.heal, point, effect.radius, .65f);
        }
        else if (effect.Visual is FormVisual.shield or FormVisual.cleanse or >= FormVisual.heal and <= FormVisual.quick)
        {
            if (!FindActor(actors(), owner.Id, out Actor caster)) return;
            if (effect.Visual == FormVisual.heal)
            {
                HealArea(owner, caster.Position, effect.radius, effect.HealAmount);
                Flash(owner, skill, ranged, FormVisual.heal, caster.Position, effect.radius, .65f);
            }
            else if (effect.Visual is >= FormVisual.haste and <= FormVisual.quick)
            {
                float radius = effect.radius > 0f ? effect.radius : ArenaSupportRules.BuffRadius;
                foreach (Actor ally in AlliesInArea(owner, caster.Position, radius))
                {
                    if (arenaBuff != null) arenaBuff(owner.Player, ally, effect);
                    else Status(owner, skill, ranged, effect, ally.Id, ally.Position);
                }
            }
            else Status(owner, skill, ranged, effect, caster.Id, caster.Position);
        }
        else if (target != NoActor)
            Status(owner, skill, ranged, effect, target, point);
    }

    internal void HealArea(NetworkFox owner, Vector2 center, float radius, float amount)
        => HealArea(FromPlayer(owner), center, radius, amount);

    internal void HealArea(Caster owner, Vector2 center, float radius, float amount)
    {
        foreach (Actor actor in AlliesInArea(owner, center, radius))
        {
            if (actor.Id != owner.Id && !clear(center, actor.Position)) continue;
            healActor?.Invoke(actor, amount);
            if (scope == 3)
                Flash(owner, null, false, FormVisual.heal, actor.Position, duration: .65f, target: actor.Id);
        }
    }

    internal IEnumerable<Actor> AlliesInArea(NetworkFox owner, Vector2 center, float radius)
        => AlliesInArea(FromPlayer(owner), center, radius);

    internal IEnumerable<Actor> AlliesInArea(Caster owner, Vector2 center, float radius)
    {
        int team = Team(owner);
        float radiusSquared = radius * radius;
        foreach (Actor actor in actors())
            if (actor.Team == team && (scope != TdScope || !IsTdBase(actor.Id) && !actor.Immune) && (actor.Position - center).sqrMagnitude <= radiusSquared)
                yield return actor;
    }

    private static bool FindActor(List<Actor> roster, ulong id, out Actor actor)
    {
        foreach (Actor member in roster)
            if (member.Id == id) { actor = member; return true; }
        actor = default;
        return false;
    }

    private void Move(Caster owner, FormAttack skill, bool ranged, FormMechanic effect, ulong target,
        Vector2 direction, Cast cast)
    {
        if (canStand == null || moveActor == null) return;
        List<Actor> roster = actors();
        if (!FindActor(roster, owner.Id, out Actor caster)) return;
        Actor moved = caster;
        if (effect.target == "hit" && (!FindActor(roster, target, out moved) || moved.Immune || moved.Id == caster.Id))
            return;
        if (IsStasis(moved.Id)) return;
        if (scope == TdScope && IsTdBase(moved.Id)) return;
        bool limited = moved.Team != caster.Team && UsesCompetitiveLimits(owner);
        var pair = (caster.Id, moved.Id);
        if (limited && displacementRecovery.TryGetValue(pair, out double ready) && ready > now) return;
        if (effect.Visual == FormVisual.swap)
        {
            if (cast == null || cast.Swapped || IsStasis(caster.Id)) return;
            Vector2 offset = moved.Position - caster.Position;
            float distance = offset.magnitude;
            if (distance < moved.Radius + caster.Radius ||
                moveTravel(caster.Position, offset / distance, distance, caster.Radius) < distance - .001f ||
                moveTravel(moved.Position, -offset / distance, distance, moved.Radius) < distance - .001f ||
                !Free(roster, caster, moved.Position, moved.Id) || !Free(roster, moved, caster.Position, caster.Id))
                return;
            cast.Swapped = true;
            moveActor(caster, moved.Position);
            moveActor(moved, caster.Position);
            EnforceTether(caster, moved.Position);
            EnforceTether(moved, caster.Position);
            if (limited) displacementRecovery[pair] = now + WorkshopBudget.MovementRecovery;
            Flash(owner, skill, ranged, FormVisual.swap, caster.Position, duration: .48f, direction: offset);
            return;
        }
        Vector2 heading = effect.moveDirection switch
        {
            1 => -direction,
            2 => caster.Position - moved.Position,
            3 => moved.Position - caster.Position,
            _ => direction
        };
        heading.Normalize();
        if (heading == Vector2.zero) return;
        float ledge = moveTravel(moved.Position, heading, effect.strength, moved.Radius);
        if (ledge < effect.strength) ledge = Mathf.Max(0, ledge - .001f);
        foreach (Actor other in roster)
        {
            if (other.Id == moved.Id) continue;
            Vector2 offset = other.Position - moved.Position;
            if (Vector2.Dot(offset, heading) <= 0f) continue;
            if (FormCombatGeometry.TryBulletContact(offset, heading, ledge, moved.Radius + other.Radius, out float hit))
                ledge = Mathf.Min(ledge, Mathf.Max(0f, hit - .015f));
        }
        Vector2 destination = moved.Position + heading * ledge;
        if (ledge <= .025f || !Free(roster, moved, destination)) return;
        moveActor(moved, destination);
        EnforceTether(moved, destination);
        if (limited) displacementRecovery[pair] = now + WorkshopBudget.MovementRecovery;
        Flash(owner, skill, ranged, FormVisual.blink, moved.Position, duration: .38f,
            direction: destination - moved.Position);
    }

    private bool EnforceTether(Actor actor, Vector2 position)
    {
        if (moveActor == null || !statuses.TryGetValue(actor.Id, out FormStatusSet set)) return false;
        if (!set.TryGetTether(now, out FormStatusSet.Entry tether)) return false;
        float radius = tether.Effect.radius > 0f ? tether.Effect.radius : 3.2f;
        if ((position - tether.Anchor).sqrMagnitude <= radius * radius) return false;
        Vector2 anchor = tether.Anchor;
        moveActor(actor, anchor);
        set.RemoveVisual(FormVisual.tether, StopStatus);
        var punishRoot = new FormMechanic { kind = "root", trigger = "hit", duration = 1.0f };
        Status(tether.Source, tether.Skill ?? PassiveHostSkill, tether.Ranged, punishRoot, actor.Id, anchor);
        Flash(tether.Source, tether.Skill, tether.Ranged, FormVisual.tether, anchor, radius: .6f, duration: .45f, target: actor.Id, direction: anchor - position);
        onTrigger?.Invoke("锁链拉回定身");
        return true;
    }

    private bool Free(List<Actor> roster, Actor mover, Vector2 point, ulong ignore = NoActor)
    {
        if (!canStand(point, mover.Radius)) return false;
        foreach (Actor other in roster)
        {
            if (other.Id == mover.Id || other.Id == ignore) continue;
            float radius = mover.Radius + other.Radius;
            if ((point - other.Position).sqrMagnitude < radius * radius) return false;
        }
        return true;
    }

    internal Vector2 CastPosition(NetworkFox owner, Vector2 fallback)
        => CastPosition(FromPlayer(owner), fallback);

    internal Vector2 CastPosition(Caster owner, Vector2 fallback)
        => FindActor(actors(), owner.Id, out Actor caster) ? caster.Position : fallback;

    internal float AttackTimeScale(ulong actor)
    {
        float quickScale = ArenaSupportRules.TimeScale(Bonus(actor, FormVisual.quick));
        float chill = statuses.TryGetValue(actor, out FormStatusSet set) ? set.ChillFactor(now) : 0f;
        return quickScale * (1f + chill);
    }
    internal float Power(ulong actor) => 1f + Bonus(actor, FormVisual.power);

    private float Bonus(ulong actor, FormVisual kind)
        => statuses.TryGetValue(actor, out FormStatusSet set) ? set.Bonus(kind, now) : 0f;

    private void CreateField(Caster owner, FormAttack skill, bool ranged, FormMechanic effect,
        Vector2 point, Vector2 direction, bool isExternalSpell = false, byte forcedTeam = 0)
    {
        if (effect.Visual == FormVisual.trap)
        {
            int oldest = -1, owned = 0;
            for (int i = 0; i < fields.Count; i++)
            {
                FormField existing = fields[i];
                if (existing.Effect.Visual != FormVisual.trap || existing.Owner.Id != owner.Id || existing.Ends <= now) continue;
                if (oldest < 0) oldest = i;
                owned++;
            }
            if (owned >= TrapLimit)
            {
                Stop(fields[oldest].VisualId, 1);
                fields.RemoveAt(oldest);
            }
        }
        bool blast = effect.Visual == FormVisual.blast;
        float life = blast ? ExplosionLifetime : effect.duration;
        var field = new FormField { Owner = owner, Effect = effect, Skill = skill, Origin = point, Direction = direction,
            Started = now, Ends = now + life, VisualId = Next(), Ranged = ranged,
            IsExternalSpell = isExternalSpell, ForcedTeam = forcedTeam };
        if (effect.Visual == FormVisual.moving)
        {
            float distance = skill.fieldOnly ? AreaTravel(point, direction, effect.duration)
                : travel(point, direction, effect.duration, .04f);
            field.Direction = direction * (distance / effect.duration);
        }
        field.Next = now + (effect.Visual is FormVisual.moving or FormVisual.pulse or FormVisual.pull ? effect.interval : 0f);
        Send(new FormVfxEvent { TdTeam = owner.Team, TdUltimate = owner.TdUltimate, Id = field.VisualId, Kind = effect.Visual,
            Point = point, Direction = field.Direction, Radius = field.OuterRadius,
            Duration = life, Target = NoActor, Owner = OwnerId(owner), Ranged = ranged,
            TrapTeam = effect.Visual == FormVisual.trap ? Team(owner) : (byte)0,
            Form = FormId(owner), DamageTickInterval = FormVisuals.IsDamageField(effect.Visual) || effect.Visual == FormVisual.pull
                ? effect.interval : 0f });
        if (blast)
            FieldHit(field, now, actors());
        else if (fields.Count < 96)
            fields.Add(field);
        else
            Stop(field.VisualId, 1);
    }

    internal float HealingMultiplier(ulong actor)
        => statuses.TryGetValue(actor, out FormStatusSet set) ? set.HealingMultiplier(now) : 1f;

    internal float AdjustDamage(ulong victim, float value, bool direct, float multiplier = 1f, byte attackerTeam = 0, bool isBlast = false)
    {
        if (!statuses.TryGetValue(victim, out FormStatusSet set))
            return value * multiplier;
        float result = set.Damage(value, now, direct, StopStatus, out bool shieldBroken, multiplier, attackerTeam, isBlast);
        if (shieldBroken && FindActor(actors(), victim, out Actor actor))
            TriggerPassive(FromActor(actor), "onShieldBreak", actor.Position, Vector2.right, actor.Id);
        return result;
    }

    internal float Movement(ulong actor, int team, Vector2 point, float radius)
    {
        double at = now;
        float factor = statuses.TryGetValue(actor, out FormStatusSet set) ? set.Movement(at) : 1f;
        foreach (FormField field in fields)
            if (field.Effect.Visual == FormVisual.ground && field.Ends > at && (field.Owner.Player != null || field.IsExternalSpell || scope is 3 or TdScope)
                && FieldTeam(field) != team && InArea(field.Origin, field.Effect.radius, point, radius)
                && (field.Skill.fieldOnly || clear(field.Origin, point)))
                factor = Mathf.Min(factor, 1f - field.Effect.strength);
        return factor * (1f + (set?.Bonus(FormVisual.haste, at) ?? 0f));
    }

    private static bool InArea(Vector2 origin, float radius, Vector2 target, float targetRadius)
        => (target - origin).sqrMagnitude <= (radius + targetRadius) * (radius + targetRadius);

    private bool Hit(Caster owner, Actor actor, Vector2 point, Vector2 direction, float amount, float push,
        bool direct, uint shot = 0, bool damageTick = false)
        => Hit(owner, actor, point, direction, amount, push, direct, out _, out _, shot, damageTick);

    private bool Hit(Caster owner, Actor actor, Vector2 point, Vector2 direction, float amount, float push,
        bool direct, out float dealt, out bool landed, uint shot = 0, bool damageTick = false, bool isBlast = false)
    {
        dealt = 0f;
        landed = false;
        if (IsStasis(actor.Id))
            return true;
        // A hit earlier in this area or projectile sweep can eliminate an entire slot.
        if (scope == TdScope && (!SourceActive(owner) || tdTargetActive?.Invoke(actor.Id) == false)) return false;
        if (direct && actor.Player != null && actor.Player.TryFormParry())
            return false;
        ulong attackerId = owner.Id;
        float mult = (scope == TdScope ? owner.DamageMultiplier : scope == 2 && owner.Player != null ? owner.Player.ArenaDamageMultiplier : 1f) * Power(attackerId);
        // Human attackers under taunt deal 50% damage to non-taunter targets.
        if (owner.Player != null && !owner.Player.IsAiPlayer && TryGetTauntSource(attackerId, out NetworkFox taunter)
            && actor.Id != taunter.CombatId)
            mult *= .5f;
        // Reveal stealthed attacker on first hit (with bonus) and reveal stealthed victim on taking damage.
        if (direct && attackerId != NoActor && IsStealthed(attackerId))
            mult *= 1f + ConsumeStealthBonus(attackerId);
        if (amount > 0f && IsStealthed(actor.Id))
            ConsumeStealthBonus(actor.Id);
        float scaled = AdjustDamage(actor.Id, amount, direct, mult, Team(owner), isBlast);
        bool survived = damage(owner, actor, point, direction, scaled, push, direct, shot, damageTick, amount > 0f);
        landed = survived || (scaled > 0f && !actor.Immune);
        if (landed) dealt = scaled;
        // Thorns reflection (non-recursive indirect damage back to attacker).
        if (direct && landed && dealt > 0f && !inReaction && owner.Player != null && actor.Id != attackerId
            && statuses.TryGetValue(actor.Id, out FormStatusSet victimSet))
        {
            float thornsRatio = victimSet.ThornsRatio(now);
            if (thornsRatio > 0f && FindActor(actors(), attackerId, out Actor attackerActor) && !attackerActor.Immune && !IsStasis(attackerActor.Id))
            {
                inReaction = true;
                try
                {
                    float reflectDmg = AdjustDamage(attackerActor.Id, dealt * thornsRatio, false, 1f, (byte)actor.Team);
                    if (reflectDmg > .1f)
                    {
                        damage(FromActor(actor), attackerActor, attackerActor.Position, (attackerActor.Position - actor.Position).normalized,
                            reflectDmg, 0f, false, 0, true, true);
                        Flash(actor.Player, null, false, FormVisual.thorns, actor.Position, duration: .32f, target: attackerActor.Id);
                    }
                }
                finally { inReaction = false; }
            }
        }
        // Soul Link damage sharing (non-recursive).
        if (landed && dealt > 0f && !inReaction && statuses.TryGetValue(actor.Id, out FormStatusSet linkSet)
            && linkSet.TryGetSoulLink(now, out FormStatusSet.Entry link) && link.LinkedActorId != NoActor && link.LinkedActorId != actor.Id)
        {
            if (FindActor(actors(), link.LinkedActorId, out Actor partner) && !partner.Immune && !IsStasis(partner.Id))
            {
                float shareRatio = link.Effect.strength > 0f ? link.Effect.strength : .5f;
                inReaction = true;
                try
                {
                    float shared = AdjustDamage(partner.Id, dealt * shareRatio, false, 1f, Team(owner));
                    if (shared > .1f)
                    {
                        damage(owner, partner, partner.Position, Vector2.zero, shared, 0f, false, 0, true, true);
                        Flash(owner, null, false, FormVisual.soul_link, actor.Position, duration: .35f, target: partner.Id,
                            direction: partner.Position - actor.Position);
                    }
                }
                finally { inReaction = false; }
            }
        }
        // Contagion on-death spread.
        if (landed && !survived && !inReaction)
            SpreadContagion(actor);
        return survived;
    }

    internal void FinishCast(Cast cast)
    {
        if (cast == null || !cast.BacklashArmed || cast.BacklashResolved || cast.HitEnemy)
            return;
        if (cast.Ranged && (!cast.AllShotsFired || cast.ActiveShots > 0))
            return;
        cast.BacklashResolved = true;
        if (!FindActor(actors(), cast.Owner.Id, out Actor caster))
            return;
        var penalty = new FormMechanic { kind = "whiffbacklash", trigger = "release", target = "self", duration = cast.BacklashDuration };
        Status(cast.Owner, cast.Skill, cast.Ranged, penalty, caster.Id, caster.Position);
        backlashPenalty?.Invoke(cast.Owner.Player, cast.Ranged, cast.BacklashDuration * .75f);
        tdBacklash?.Invoke(cast.Owner, cast.BacklashDuration * .75f);
    }

    internal bool Strike(NetworkFox owner, FormAttack skill, Vector2 point, Vector2 direction, float reach, float scale, Cast cast = null)
        => Strike(FromPlayer(owner), skill, point, direction, reach, scale, cast);

    internal bool Strike(Caster owner, FormAttack skill, Vector2 point, Vector2 direction, float reach, float scale,
        Cast cast = null, HashSet<ulong> struck = null, ulong onlyTarget = NoActor)
    {
        if (owner.Player != null && !clear(owner.Player.TrialPosition, point))
            return false;
        bool touched = false;
        ulong casterId = owner.Id;
        foreach (Actor actor in actors())
        {
            bool ally = IsAlly(actor, owner);
            bool allySupport = skill.HasAllyEffects && ally;
            bool friendlyHurt = !allySupport && skill.FriendlyFire && ally && !actor.Immune && actor.Id != casterId;
            if ((!allySupport && !friendlyHurt && !Eligible(actor, owner)) || !clear(point, actor.Position)
                || !FormCombatGeometry.HitsFormMelee(actor.Position - point, direction, skill, reach, actor.Radius))
                continue;
            if (onlyTarget != NoActor && actor.Id != onlyTarget || struck != null && !struck.Add(actor.Id)) continue;
            touched = true;
            if (allySupport)
                Trigger(owner, skill, false, "ally", actor.Position, direction, actor.Id, cast);
            else if (friendlyHurt)
                Hit(owner, actor, actor.Position, direction, skill.damage * scale * skill.FriendlyFireCount, skill.knockback, true);
            else
            {
                bool survived = Hit(owner, actor, actor.Position, direction, skill.damage * scale, skill.knockback, true, out float dealt, out bool landed);
                if (landed)
                {
                    if (cast != null) cast.HitEnemy = true;
                    float hpRatio = survived && FindActor(actors(), actor.Id, out Actor after) && after.MaxHealth > 0f
                        ? after.Health / after.MaxHealth
                        : actor.MaxHealth > 0f ? actor.Health / actor.MaxHealth : 1f;
                    Trigger(owner, skill, false, "hit", actor.Position, direction, survived ? actor.Id : NoActor, cast, dealt, hpRatio, actor.Id);
                    if (!survived)
                    {
                        RemoveHitCounterKeys(actor.Id);
                        Trigger(owner, skill, false, "onKill", actor.Position, direction, NoActor, cast);
                        TriggerPassive(owner, "onKill", actor.Position, direction);
                    }
                }
            }
        }
        return touched;
    }

    private bool FieldHit(FormField field, double time, List<Actor> inWorld)
    {
        FormMechanic e = field.Effect;
        FormVisual kind = e.Visual;
        Vector2 center = field.Center(time);
        float radius = field.Radius(time);
        float inner = field.PreviousWaveRadius;
        float outer = field.OuterRadius;
        bool wave = kind == FormVisual.wave;
        bool needsClearPath = !field.Skill.fieldOnly || kind == FormVisual.blast && field.Skill.fieldAtAim;
        if (wave)
            field.PreviousWaveRadius = radius;

        bool friendlyFire = field.Skill?.FriendlyFire == true && kind != FormVisual.pull && kind != FormVisual.ground;
        byte fieldTeam = FieldTeam(field);
        ulong ownerId = field.Owner.Id;
        bool touched = false;
        foreach (Actor actor in inWorld)
        {
            bool canHit = friendlyFire
                ? !actor.Immune && !(kind == FormVisual.trap && actor.Id == ownerId && time - field.Started < .6d)
                : (actor.Team != fieldTeam && !actor.Immune);
            if (!canHit || !InArea(center, radius, actor.Position, actor.Radius)
                || needsClearPath && !clear(center, actor.Position))
                continue;
            Vector2 offset = actor.Position - center;
            float distance = offset.magnitude;
            float amount = e.damage;
            if (friendlyFire && actor.Team == fieldTeam) amount *= field.Skill.FriendlyFireCount;
            if (wave)
            {
                if (distance + actor.Radius < inner || distance >= outer || !field.Hit.Add(actor.Id))
                    continue;
                amount *= FormField.WaveStrength(outer, distance);
            }

            if (kind == FormVisual.pull)
            {
                if (IsStasis(actor.Id)) continue;
                if (IsStealthed(actor.Id)) ConsumeStealthBonus(actor.Id);
                if (scope == TdScope && IsTdBase(actor.Id)) continue;
                float force = Mathf.Min(e.strength, distance);
                bool limited = UsesCompetitiveLimits(field.Owner);
                var pair = (field.Owner.Id, actor.Id);
                if (limited && displacementRecovery.TryGetValue(pair, out double ready) && ready > now) continue;
                if (force > .025f && Hit(field.Owner, actor, actor.Position, -offset.normalized, 0f, force, false))
                {
                    if (limited) displacementRecovery[pair] = now + WorkshopBudget.MovementRecovery;
                    Flash(field.Owner, field.Skill, field.Ranged, FormVisual.pull, actor.Position,
                        duration: .26f, direction: -offset.normalized * force);
                }
            }
            else
            {
                bool isBlast = kind == FormVisual.blast;
                bool survived = Hit(field.Owner, actor, actor.Position, offset.normalized, amount, 0f, false, out float dealt, out bool landed,
                    damageTick: FormVisuals.IsDamageField(kind), isBlast: isBlast);
                // Oiled + Blast -> Oil detonation!
                if (isBlast && landed && !inReaction && statuses.TryGetValue(actor.Id, out FormStatusSet oilSet) && oilSet.HasVisual(FormVisual.oiled, now))
                {
                    oilSet.RemoveVisual(FormVisual.oiled, StopStatus);
                    DetonateOil(field.Owner, field.Skill, field.Ranged, actor.Position);
                }
                // Conductive + Pulse -> Chain lightning bounce (60% damage to nearby conductive actors within 4 grids).
                if (kind == FormVisual.pulse && landed && dealt > 0f && !inReaction && statuses.TryGetValue(actor.Id, out FormStatusSet condSet) && condSet.HasVisual(FormVisual.conductive, now))
                {
                    inReaction = true;
                    try
                    {
                        foreach (Actor other in inWorld)
                        {
                            if (other.Id == actor.Id || !Eligible(other, field.Owner) || !statuses.TryGetValue(other.Id, out FormStatusSet oSet) || !oSet.HasVisual(FormVisual.conductive, now))
                                continue;
                            if ((other.Position - actor.Position).sqrMagnitude > 16f) continue;
                            Hit(field.Owner, other, other.Position, (other.Position - actor.Position).normalized, dealt * .6f, 0f, false, damageTick: true);
                            Flash(field.Owner, field.Skill, field.Ranged, FormVisual.conductive, actor.Position, duration: .28f, target: other.Id, direction: other.Position - actor.Position);
                        }
                    }
                    finally { inReaction = false; }
                }
                if (landed && !survived && actor.Team != Team(field.Owner) && field.Effect.trigger != "onKill")
                {
                    if (field.Skill != null && field.Skill != PassiveHostSkill)
                        Trigger(field.Owner, field.Skill, field.Ranged, "onKill", actor.Position, Vector2.right);
                    TriggerPassive(field.Owner, "onKill", actor.Position, Vector2.right);
                }
            }
            touched = true;
        }
        return touched;
    }

    internal bool TryReleaseField(NetworkFox owner, FormAttack skill, Vector2 aim, Vector2 direction, Cast cast = null)
        => TryReleaseField(FromPlayer(owner), skill, aim, direction, cast);

    internal bool TryReleaseField(Caster owner, FormAttack skill, Vector2 aim, Vector2 direction, Cast cast = null)
    {
        if (!skill.fieldOnly)
            return false;

        Vector2 from = owner.Player != null ? owner.Player.TrialPosition : CastPosition(owner, aim);
        Vector2 origin = from;
        if (skill.fieldAtAim)
        {
            Vector2 offset = aim - from;
            float distance = offset.magnitude;
            if (cast != null || owner.Player == null) distance = Mathf.Min(skill.distance, distance);
            Vector2 heading = offset.normalized;
            origin += heading * AreaTravel(from, heading, distance);
        }
        Trigger(owner, skill, true, "release", origin, direction, cast: cast);
        return true;
    }

    private float AreaTravel(Vector2 from, Vector2 direction, float distance)
    {
        if (scope == TdScope) return travel(from, direction, distance, 0f);
        if (areaBounds == null) return distance;
        Rect field = areaBounds();
        if (Mathf.Abs(direction.x) > .00001f)
            distance = Mathf.Min(distance, ((direction.x > 0 ? field.xMax : field.xMin) - from.x) / direction.x);
        if (Mathf.Abs(direction.y) > .00001f)
            distance = Mathf.Min(distance, ((direction.y > 0 ? field.yMax : field.yMin) - from.y) / direction.y);
        return Mathf.Max(0f, distance);
    }

    internal void FireAsActor(ulong casterId, byte team, FormAttack skill, Vector2 origin, Vector2 aim, Vector2 direction)
    {
        if (skill == null || skill.fieldOnly) return;
        float limit = skill.limitedRange ? skill.distance : 100f;
        if (skill.aimedImpact) limit = Mathf.Min(limit, Vector2.Distance(origin, aim));
        bool blinded = casterId != NoActor && IsBlinded(casterId);
        if (blinded)
        {
#if COMBAT_SIMULATION
            float spread = (float)(System.Random.Shared.NextDouble() * 36.0 - 18.0);
#else
            float spread = UnityEngine.Random.Range(-18f, 18f);
#endif
            direction = FormCombatGeometry.Rotate(direction, spread);
        }
        if (Spawn(new Caster(casterId, team), skill, origin, direction, limit, 1f, 0, default, disableTracking: blinded, forcedTeam: team, forcedCasterId: casterId))
            return;
        Trigger(new Caster(casterId, team), skill, true, "impact", origin, direction);
    }

    internal void Fire(NetworkFox owner, FormAttack skill, Vector2 origin, Vector2 aim, Vector2 direction, Cast cast = null)
        => Fire(FromPlayer(owner), skill, origin, aim, direction, cast);

    internal void Fire(Caster owner, FormAttack skill, Vector2 origin, Vector2 aim, Vector2 direction, Cast cast = null)
    {
        if (skill.fieldOnly)
            return;
        float limit = skill.limitedRange ? skill.distance : 100f;
        if (skill.aimedImpact)
            limit = Mathf.Min(limit, Vector2.Distance(origin, aim));
        if (owner.Player != null && !clear(owner.Player.TrialPosition, origin))
        {
            origin = owner.Player.TrialPosition;
            direction = (aim - origin).sqrMagnitude > .001f ? (aim - origin).normalized : direction;
        }
        bool blinded = owner.Id != NoActor && IsBlinded(owner.Id);
        if (blinded)
        {
#if COMBAT_SIMULATION
            float spread = (float)(System.Random.Shared.NextDouble() * 36.0 - 18.0);
#else
            float spread = UnityEngine.Random.Range(-18f, 18f);
#endif
            direction = FormCombatGeometry.Rotate(direction, spread);
        }
        if (!Spawn(owner, skill, origin, direction, limit, 1, 0, FormId(owner), cast: cast, disableTracking: blinded))
            Trigger(owner, skill, true, "impact", origin, direction, cast: cast);
    }

    private bool Spawn(Caster owner, FormAttack skill, Vector2 point, Vector2 direction, float limit,
        float scale, int stage, FixedString128Bytes form, HashSet<ulong> inherited = null, Cast cast = null,
        bool disableTracking = false, byte forcedTeam = 0, ulong forcedCasterId = 0)
    {
        float distance = travel(point, direction, limit, skill.radius);
        if (distance <= .01f && (!skill.TracksTargets || disableTracking))
            return false;
        var shot = new Projectile { Owner = owner, ForcedTeam = forcedTeam, ForcedCasterId = forcedCasterId,
            Form = form, Skill = skill, Id = Next(), Point = point,
            Direction = direction, Remaining = distance, Scale = scale, Stage = stage,
            ReleasedAt = now, Cast = cast, ReturnBudget = Mathf.Clamp(skill.distance * 2f, 2f, 30f),
            TrackingEnded = disableTracking,
            AllyShield = Array.Find(skill.effects, static effect => effect.IsAllyShield) };
        if (inherited != null)
            shot.Hit.UnionWith(inherited);
        if (skill.TracksTargets && !disableTracking)
        {
            // Enemy rounds keep the shooter's aim; only friendly support snaps toward its recipient.
            shot.Remaining = limit;
            AimTrackingShot(shot, actors(), 0f, true);
            if (travel(point, shot.Direction, limit, skill.radius) <= .01f)
                return false;
        }
        skill.Retain();
        if (cast != null) cast.ActiveShots++;
        projectiles.Add(shot);
        ShowShot(shot);
        return true;
    }

    private void ShowShot(Projectile shot)
    {
        float duration = shot.Remaining / shot.Skill.speed;
        Send(new FormVfxEvent { TdTeam = shot.Owner.Team, TdUltimate = shot.Owner.TdUltimate, Id = shot.Id, Channel = 2, Kind = shot.Skill.FlightVisual, Point = shot.Point, Direction = shot.Direction,
            Radius = shot.Skill.radius, Duration = duration, Speed = shot.Skill.speed, AngularSpeed = shot.AngularSpeed,
            Facing = shot.Owner.Player != null ? shot.Owner.Player.CombatFacing(shot.Direction) : (byte)0,
            Target = shot.TrackingTarget, Owner = OwnerId(shot.Owner), Ranged = true, Form = shot.Form });
        shot.DisplayAt = now + (shot.Skill.FlightVisual == FormVisual.@return && shot.Stage != 0
            ? ReturnVisualInterval : .09d);
    }

    private static Actor? Nearest(List<Actor> inWorld, Caster owner, Vector2 point,
        HashSet<ulong> excluded, Func<Actor, Caster, bool> eligible, Func<Vector2,Vector2,bool> line)
    {
        Actor? best = null;
        float distance = 7f * 7f;
        foreach (Actor actor in inWorld)
        {
            float d = (actor.Position - point).sqrMagnitude;
            if (d >= distance || excluded.Contains(actor.Id) || !eligible(actor, owner) || !line(point, actor.Position))
                continue;
            distance = d;
            best = actor;
        }
        return best;
    }

    private void Finish(Projectile shot, bool impact = true)
    {
        Stop(shot.Id, 3);
        if (impact && (shot.Skill.FlightVisual != FormVisual.split || shot.Stage == 0))
            Trigger(shot.Owner, shot.Skill, true, "impact", shot.Point, shot.Direction, cast: shot.Cast);
        if (shot.Cast != null)
        {
            shot.Cast.ActiveShots--;
            if (shot.Cast.AllShotsFired && shot.Cast.ActiveShots <= 0)
                FinishCast(shot.Cast);
        }
    }

    private bool AimReturn(Projectile shot)
    {
        Vector2 casterPosition;
        if (!shot.Skill.TracksSelf && shot.Owner.Player != null) casterPosition = shot.Owner.Player.TrialPosition;
        else if (FindActor(actors(), shot.Owner.Id, out Actor caster)) casterPosition = caster.Position;
        else return false;
        Vector2 back = casterPosition - shot.Point;
        float distance = back.magnitude;
        if (distance <= ReturnCatchRadius)
        {
            if (shot.Skill.TracksSelf)
                Trigger(shot.Owner, shot.Skill, true, "catch", shot.Point, shot.Direction, cast: shot.Cast);
            return false;
        }

        shot.Direction = back / distance;
        if (shot.Skill.TracksSelf) distance = Mathf.Min(distance, shot.ReturnBudget);
        shot.Remaining = travel(shot.Point, shot.Direction, distance, shot.Skill.radius);
        return shot.Remaining > .001f;
    }

    private bool TrackingEligible(Projectile shot, Actor actor)
        => !shot.Hit.Contains(actor.Id) && !IsStealthed(actor.Id) && (shot.Skill.TracksAllies
            ? IsAlly(actor, shot.Owner) : Eligible(actor, shot.Owner)) && clear(shot.Point, actor.Position);

    private void AimTrackingShot(Projectile shot, List<Actor> inWorld, float dt, bool released = false)
    {
        bool friendly = shot.Skill.TracksAllies;
        double age = now - shot.ReleasedAt;
        float previousAngularSpeed = shot.AngularSpeed;
        // Ease steering in and out; heading is integrated by the movement step below.
        shot.AngularSpeed = Mathf.MoveTowards(shot.AngularSpeed, 0f, shot.Skill.TrackingTurnSpeed * 4f * dt);
        if (!friendly && (shot.TrackingEnded || age >= EnemyTrackingDelay + EnemyTrackingDuration))
        {
            shot.TrackingEnded = true;
            shot.TrackingTarget = NoActor;
            return;
        }
        Actor? target = null;
        foreach (Actor actor in inWorld)
            if (actor.Id == shot.TrackingTarget && TrackingEligible(shot, actor)
                && (friendly || Vector2.Angle(shot.Direction, actor.Position - shot.Point) <= EnemyKeepHalfAngle))
            {
                target = actor;
                break;
            }
        if (target == null)
        {
            // Dodging out of the cone, invulnerability or breaking sight ends enemy guidance permanently.
            if (!friendly && shot.TrackingTarget != NoActor)
            {
                shot.TrackingTarget = NoActor;
                shot.TrackingEnded = true;
                return;
            }
            // Use the shot's range rather than the ricochet mechanic's seven-grid search cap.
            float nearest = shot.Remaining;
            foreach (Actor actor in inWorld)
            {
                float distance = Vector2.Distance(actor.Position, shot.Point);
                if (distance > nearest || !TrackingEligible(shot, actor)
                    || !friendly && Vector2.Angle(shot.Direction, actor.Position - shot.Point) > EnemyAcquireHalfAngle)
                    continue;
                nearest = distance;
                target = actor;
            }
        }
        shot.TrackingTarget = target?.Id ?? NoActor;
        if (target is not Actor locked)
            return; // No eligible target: keep flying; retry acquisition next tick.
        Vector2 velocity = SampleTrackingVelocity(shot, locked);
        if (!friendly && age < EnemyTrackingDelay)
            return;
        Vector2 aim = PredictTrackingPoint(shot.Point, locked.Position, velocity, shot.Skill.speed,
            Mathf.Min(.45f, shot.Remaining / Mathf.Max(.01f, shot.Skill.speed)));
        // A prediction behind an obstacle should never bend the shot toward the wall.
        if (!clear(shot.Point, aim)) aim = locked.Position;
        Vector2 offset = aim - shot.Point;
        if (offset.sqrMagnitude <= .000001f)
            return;
        float angle = Vector2.SignedAngle(shot.Direction, offset.normalized);
        if (released && friendly)
            shot.Direction = offset.normalized;
        else
        {
            float response = Mathf.Clamp(offset.magnitude / Mathf.Max(.01f, shot.Skill.speed) * .25f, .08f, .16f);
            float desired = Mathf.Clamp(angle / response, -shot.Skill.TrackingTurnSpeed, shot.Skill.TrackingTurnSpeed);
            shot.AngularSpeed = Mathf.MoveTowards(previousAngularSpeed, desired, shot.Skill.TrackingTurnSpeed * 4f * dt);
        }
    }

    private Vector2 SampleTrackingVelocity(Projectile shot, Actor target)
    {
        double at = now;
        if (shot.MotionTarget != target.Id)
        {
            shot.MotionTarget = target.Id;
            shot.TargetSample = target.Position;
            shot.TargetSampleAt = at;
            shot.TargetVelocity = Vector2.zero;
        }
        double elapsed = at - shot.TargetSampleAt;
        if (elapsed > .00001)
        {
            Vector2 measured = (target.Position - shot.TargetSample) / (float)elapsed;
            // Teleports, stale samples and extreme dodge movement must not create giant lead offsets.
            if (elapsed > .2 || measured.sqrMagnitude > 400f)
                shot.TargetVelocity = Vector2.zero;
            else
                shot.TargetVelocity = Vector2.Lerp(shot.TargetVelocity, measured,
                    1f - Mathf.Exp(-24f * (float)elapsed));
            shot.TargetSample = target.Position;
            shot.TargetSampleAt = at;
        }
        return shot.TargetVelocity;
    }

    internal static Vector2 PredictTrackingPoint(Vector2 origin, Vector2 target, Vector2 velocity,
        float speed, float horizon)
    {
        Vector2 offset = target - origin;
        float a = Vector2.Dot(velocity, velocity) - speed * speed;
        float b = 2f * Vector2.Dot(offset, velocity);
        float c = offset.sqrMagnitude;
        float time = 0f;
        if (Mathf.Abs(a) < .00001f)
        {
            if (b < -.00001f) time = -c / b;
        }
        else
        {
            float discriminant = b * b - 4f * a * c;
            if (discriminant >= 0f)
            {
                float root = Mathf.Sqrt(discriminant);
                float first = (-b - root) / (2f * a), second = (-b + root) / (2f * a);
                time = first > 0f ? first : second > 0f ? second : 0f;
                if (second > 0f && second < time) time = second;
            }
        }
        return target + velocity * Mathf.Clamp(time, 0f, Mathf.Max(0f, horizon));
    }

    private bool StepShot(Projectile shot, float dt)
    {
        if (shot.Skill.TracksTargets && dt > 1f / 120f + .000001f)
        {
            int slices = Mathf.CeilToInt(dt * 120f);
            for (int i = 0; i < slices; i++)
                if (!StepShot(shot, dt / slices))
                    return false;
            return true;
        }
        if (shot.ForcedTeam == 0 && !SourceActive(shot.Owner))
        {
            Stop(shot.Id, 3);
            return false;
        }
        var inWorld = actors();
        FormVisual flight = shot.Skill.FlightVisual;
        bool returning = flight == FormVisual.@return && shot.Stage != 0;
        if (returning)
        {
            if (!AimReturn(shot))
            {
                Finish(shot);
                return false;
            }
            if (now >= shot.DisplayAt)
                ShowShot(shot);
        }
        if (shot.Skill.TracksTargets)
        {
            ulong previousTarget = shot.TrackingTarget;
            AimTrackingShot(shot, inWorld, dt);
            if (shot.TrackingTarget != previousTarget || now >= shot.DisplayAt)
                ShowShot(shot);
        }
        // Magnetize: bend nearby enemy projectiles toward any magnetized actor.
        ulong shotCasterId = ShotCasterId(shot);
        foreach (Actor mag in inWorld)
        {
            if (mag.Immune || !statuses.TryGetValue(mag.Id, out FormStatusSet mSet) || !mSet.IsMagnetized(now, out float magRadius))
                continue;
            if (!ShotEligible(mag, shot) && mag.Id != shotCasterId) continue;
            if (mag.Id == shotCasterId) continue;
            Vector2 toMag = mag.Position - shot.Point;
            float distSq = toMag.sqrMagnitude;
            if (distSq <= .04f || distSq > magRadius * magRadius) continue;
            float angle = Vector2.SignedAngle(shot.Direction, toMag.normalized);
            float maxTurn = 260f * dt;
            shot.Direction = FormCombatGeometry.Rotate(shot.Direction, Mathf.Clamp(angle, -maxTurn, maxTurn));
        }
        float pathStep = Mathf.Min(shot.Remaining, shot.Skill.speed * dt);
        Vector2 startDirection = shot.Direction;
        float motionTime = pathStep / shot.Skill.speed;
        Vector2 offset = FormCombatGeometry.CurveOffset(startDirection, shot.Skill.speed, shot.AngularSpeed, motionTime);
        float step = offset.magnitude;
        if (step > 0f)
            shot.Direction = offset / step; // Sweep each small arc chord for collisions, including at high speed.
        float unobstructed = shot.Skill.TracksTargets ? travel(shot.Point, shot.Direction, step, shot.Skill.radius) : step;
        bool blocked = unobstructed < step;
        step = unobstructed;
        var contacts = new List<(Actor Actor, float Distance)>();
        foreach (Actor actor in inWorld)
            if ((flight != FormVisual.@return || shot.Hit.Count < 4)
                && (ShotEligible(actor, shot)
                    || (shot.Skill.HasAllyEffects || shot.Skill.FriendlyFire && !actor.Immune) && ShotIsAlly(actor, shot))
                && !shot.Hit.Contains(actor.Id)
                && FormCombatGeometry.TryBulletContact(actor.Position - shot.Point, shot.Direction, step,
                    actor.Radius + shot.Skill.radius, out float distance) && clear(shot.Point, actor.Position))
                contacts.Add((actor, distance));
        if (scope == TdScope)
            contacts.Sort(static (a, b) => a.Distance == b.Distance ? a.Actor.Id.CompareTo(b.Actor.Id) : a.Distance.CompareTo(b.Distance));
        else
            contacts.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));
        foreach (var contact in contacts)
        {
            Actor actor = contact.Actor;
            if (shot.Skill.HasAllyEffects && ShotIsAlly(actor, shot))
            {
                shot.Point += shot.Direction * contact.Distance;
                if (shot.AllyShield != null) Status(shot.Owner, shot.Skill, true, shot.AllyShield, actor.Id, actor.Position);
                Trigger(shot.Owner, shot.Skill, true, "ally", actor.Position, shot.Direction, actor.Id, shot.Cast);
                Finish(shot, shot.Cast != null);
                return false;
            }
            // Reflect: flip projectile owner/team & direction without dealing damage.
            if (!ShotIsAlly(actor, shot)
                && statuses.TryGetValue(actor.Id, out FormStatusSet rSet) && rSet.IsReflectActive(now))
            {
                Vector2 bouncePoint = shot.Point + shot.Direction * contact.Distance;
                shot.Point = bouncePoint;
                shot.Owner = FromActor(actor);
                shot.ForcedTeam = (byte)actor.Team;
                shot.ForcedCasterId = actor.Id;
                shot.Direction = -shot.Direction;
                shot.Hit.Clear();
                shot.Hit.Add(actor.Id);
                shot.TrackingTarget = NoActor;
                shot.TrackingEnded = true;
                shot.AngularSpeed = 0f;
                shot.Remaining = Mathf.Max(shot.Remaining, shot.Skill.distance * .75f);
                Flash(actor.Player, shot.Skill, true, FormVisual.reflect, bouncePoint, radius: .9f, duration: .35f, target: actor.Id);
                ShowShot(shot);
                onTrigger?.Invoke("折光反弹");
                return true;
            }
            Vector2 point = shot.Point + shot.Direction * contact.Distance;
            shot.Hit.Add(actor.Id);
            if (ShotIsAlly(actor, shot))
            {
                Hit(shot.Owner, actor, point, shot.Direction, shot.Skill.damage * shot.Scale * shot.Skill.FriendlyFireCount, shot.Skill.knockback, true, shot.Id);
            }
            else
            {
                bool survived = Hit(shot.Owner, actor, point, shot.Direction, shot.Skill.damage * shot.Scale, shot.Skill.knockback, true, out float dealt, out bool landed, shot.Id);
                if (landed)
                {
                    if (shot.Cast != null) shot.Cast.HitEnemy = true;
                    float hpRatio = survived && FindActor(actors(), actor.Id, out Actor after) && after.MaxHealth > 0f
                        ? after.Health / after.MaxHealth
                        : actor.MaxHealth > 0f ? actor.Health / actor.MaxHealth : 1f;
                    Trigger(shot.Owner, shot.Skill, true, "hit", actor.Position, shot.Direction, survived ? actor.Id : NoActor, shot.Cast, dealt, hpRatio, actor.Id);
                    if (!survived)
                    {
                        RemoveHitCounterKeys(actor.Id);
                        Trigger(shot.Owner, shot.Skill, true, "onKill", actor.Position, shot.Direction, NoActor, shot.Cast);
                        TriggerPassive(shot.Owner, "onKill", actor.Position, shot.Direction);
                    }
                }
            }
            if (flight == FormVisual.@return)
            {
                if (shot.Hit.Count >= 4)
                    break;
                continue;
            }
            if (flight == FormVisual.pierce || shot.Skill.TdAttack && shot.Skill.pierce)
            {
                Flash(shot.Owner, shot.Skill, true, flight, point);
                if (shot.Hit.Count < 4)
                    continue;
            }
            shot.Point = point;
            if (flight == FormVisual.ricochet && shot.Stage < 2
                && Nearest(inWorld, shot.Owner, point, shot.Hit, Eligible, clear) is Actor bounce)
            {
                Vector2 aim = (bounce.Position - point).normalized;
                Flash(shot.Owner, shot.Skill, true, FormVisual.ricochet, point);
                if (Spawn(shot.Owner, shot.Skill, point, aim, 7f, shot.Scale * .72f, shot.Stage + 1, shot.Form, shot.Hit, shot.Cast))
                {
                    Finish(shot, false);
                    return false;
                }
            }
            else if (flight == FormVisual.split && shot.Stage == 0)
            {
                Flash(shot.Owner, shot.Skill, true, FormVisual.split, point);
                for (int i = -1; i <= 1; i++)
                    Spawn(shot.Owner, shot.Skill, point, FormCombatGeometry.Rotate(shot.Direction, i * 23f),
                        4f, .25f, 1, shot.Form, shot.Hit, shot.Cast);
            }
            Finish(shot);
            return false;
        }
        shot.Point += shot.Direction * step;
        shot.Remaining -= pathStep;
        if (returning) shot.ReturnBudget -= pathStep;
        shot.Direction = FormCombatGeometry.Rotate(startDirection, shot.AngularSpeed * Mathf.Deg2Rad * motionTime);
        if (blocked)
        {
            Finish(shot);
            return false;
        }
        if (shot.Remaining > .001f)
            return true;
        if (returning && shot.Skill.TracksSelf)
            AimReturn(shot); // Emit the catch even when this physics step lands exactly at the caster.
        if (flight == FormVisual.@return && !returning && AimReturn(shot))
        {
            shot.Stage = 1;
            shot.Scale *= .6f;
            shot.Hit.Clear();
            Flash(shot.Owner, shot.Skill, true, FormVisual.@return, shot.Point);
            ShowShot(shot);
            return true;
        }
        Finish(shot);
        return false;
    }

    internal void Tick(float step)
    {
        double at = now;
        for (int i = projectiles.Count - 1; i >= 0; i--)
        {
            Projectile shot = projectiles[i];
            if (StepShot(shot, step))
                continue;
            projectiles.RemoveAt(i);
            shot.Skill.Release();
        }
        var alive = new Dictionary<ulong, Actor>();
        foreach (Actor actor in actors())
            alive[actor.Id] = actor;
        foreach (ulong key in new List<ulong>(statuses.Keys))
        {
            if (!alive.TryGetValue(key, out Actor actor))
            {
                Forget(key);
                continue;
            }
            if (!statuses.TryGetValue(key, out var state)) continue;
            state.Tick(at, entry =>
            {
                if (!actor.Immune)
                {
                    bool survived = Hit(entry.Source, actor, actor.Position, Vector2.zero, entry.Effect.damage, 0f, false, out _, out bool landed, damageTick: true);
                    if (landed && !survived && actor.Team != Team(entry.Source) && entry.Effect.trigger != "onKill")
                    {
                        if (entry.Skill != null && entry.Skill != PassiveHostSkill)
                            Trigger(entry.Source, entry.Skill, entry.Ranged, "onKill", actor.Position, Vector2.right);
                        TriggerPassive(entry.Source, "onKill", actor.Position, Vector2.right);
                    }
                }
            }, StopStatus, entry => ExpireStatus(entry, actor));
            EnforceTether(actor, actor.Position);
        }
        if (at >= nextContagionTick)
        {
            nextContagionTick = at + .6d;
            foreach (Actor actor in alive.Values)
                SpreadContagion(actor);
        }
        for (int i = fields.Count - 1; i >= 0; i--)
        {
            FormField field = fields[i];
            if (!field.IsExternalSpell && !SourceActive(field.Owner))
            {
                Stop(field.VisualId, 1);
                fields.RemoveAt(i);
                continue;
            }
            FormVisual kind = field.Effect.Visual;
            double sample = Math.Min(at, field.Ends);
            bool triggered = false;
            if (kind is FormVisual.wave or FormVisual.trap)
            {
                bool ready = kind != FormVisual.trap || sample - field.Started >= TrapArmSeconds;
                bool hit = ready && FieldHit(field, sample, actors());
                triggered = kind == FormVisual.trap && hit;
                if (triggered)
                    Flash(field.Owner, field.Skill, field.Ranged, FormVisual.blast,
                        field.Origin, field.Effect.radius, ExplosionLifetime);
            }
            else if (kind is FormVisual.pulse or FormVisual.moving or FormVisual.pull)
            {
                while (field.Next <= sample + .00001)
                {
                    FieldHit(field, field.Next, actors());
                    field.Next += field.Effect.interval;
                }
            }
            if (triggered || at >= field.Ends)
            {
                Stop(field.VisualId, 1);
                fields.RemoveAt(i);
            }
        }
    }

    private void ExpireStatus(FormStatusSet.Entry entry, Actor actor)
    {
        if (entry.Effect.Visual == FormVisual.bomb)
        {
            if (!SourceActive(entry.Source)) return;
            bool friendlyFire = entry.Skill?.FriendlyFire == true;
            int sourceTeam = Team(entry.Source);
            foreach (Actor other in actors())
            {
                if (other.Immune
                    || !InArea(actor.Position, entry.Effect.radius, other.Position, other.Radius)
                    || !clear(actor.Position, other.Position))
                    continue;
                bool isEnemy = other.Team != sourceTeam;
                float bombDamage = isEnemy || friendlyFire ? entry.Effect.damage : entry.Effect.damage * BombFriendlyDamageRatio;
                if (friendlyFire && !isEnemy) bombDamage *= entry.Skill.FriendlyFireCount;
                if (bombDamage <= 0f) continue;
                Vector2 delta = other.Position - actor.Position;
                bool survived = Hit(entry.Source, other, other.Position, delta.sqrMagnitude > .0001f ? delta.normalized : Vector2.zero,
                    bombDamage, 0f, false, out _, out bool landed);
                if (landed && !survived && isEnemy && entry.Effect.trigger != "onKill")
                {
                    if (entry.Skill != null && entry.Skill != PassiveHostSkill)
                        Trigger(entry.Source, entry.Skill, entry.Ranged, "onKill", other.Position, Vector2.right);
                    TriggerPassive(entry.Source, "onKill", other.Position, Vector2.right);
                }
            }
            Flash(entry.Source, entry.Skill, entry.Ranged, FormVisual.blast, actor.Position,
                entry.Effect.radius, ExplosionLifetime, facing: 1);
            return;
        }
        if (entry.Effect.Visual == FormVisual.recall)
        {
            if (canStand == null || moveActor == null || actor.Immune) return;
            List<Actor> roster = actors();
            Vector2 destination = entry.Anchor;
            bool ok = Free(roster, actor, destination);
            if (!ok)
            {
                float step = actor.Radius * 2.15f;
                for (int i = 0; i < 8 && !ok; i++)
                {
                    float angle = i * (Mathf.PI * .25f);
                    Vector2 candidate = entry.Anchor + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * step;
                    if (!Free(roster, actor, candidate)) continue;
                    destination = candidate;
                    ok = true;
                }
            }
            if (!ok && canStand(entry.Anchor, actor.Radius))
            {
                destination = entry.Anchor;
                ok = true;
            }
            if (!ok) return;
            Vector2 start = actor.Position;
            moveActor(actor, destination);
            EnforceTether(actor, destination);
            if (entry.Effect.strength > 0f && entry.AnchorHealth > actor.Health)
            {
                float restore = (entry.AnchorHealth - actor.Health) * entry.Effect.strength;
                if (UsesCompetitiveLimits(entry.Source)) restore = Mathf.Min(restore, CompetitiveLimits.RecallHeal);
                if (restore > .1f) healActor?.Invoke(actor, restore);
            }
            Flash(entry.Source, entry.Skill, entry.Ranged, FormVisual.recall, start,
                radius: 0f, duration: .46f, direction: destination - start);
        }
    }

    private void SpreadContagion(Actor carrier)
    {
        if (inReaction || !statuses.TryGetValue(carrier.Id, out FormStatusSet set)) return;
        if (!set.TryGetContagion(now, out FormStatusSet.Entry contagion)) return;
        set.CollectContagiousDebuffs(now, contagionScratch);
        if (contagionScratch.Count == 0) return;
        float radius = contagion.Effect.radius > 0f ? contagion.Effect.radius : 2.5f;
        inReaction = true;
        try
        {
            foreach (Actor other in actors())
            {
                if (other.Id == carrier.Id || other.Team != carrier.Team || other.Immune || IsStasis(other.Id)) continue;
                if (!InArea(carrier.Position, radius, other.Position, other.Radius)) continue;
                foreach (FormStatusSet.Entry debuff in contagionScratch)
                {
                    if (statuses.TryGetValue(other.Id, out FormStatusSet oSet) && oSet.HasVisual(debuff.Effect.Visual, now))
                        continue;
                    Status(debuff.Source, debuff.Skill ?? PassiveHostSkill, debuff.Ranged, debuff.Effect, other.Id, other.Position);
                }
                Flash(contagion.Source, contagion.Skill, contagion.Ranged, FormVisual.contagion, carrier.Position, duration: .32f,
                    target: other.Id, direction: other.Position - carrier.Position);
            }
        }
        finally { inReaction = false; }
    }
}
