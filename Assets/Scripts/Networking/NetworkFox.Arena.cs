using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;

internal struct ArenaVitals : INetworkSerializable, IEquatable<ArenaVitals>
{
    public byte Team;
    public float Health, Maximum;

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref Team);
        serializer.SerializeValue(ref Health);
        serializer.SerializeValue(ref Maximum);
    }

    public bool Equals(ArenaVitals other) => Team == other.Team && Health == other.Health && Maximum == other.Maximum;
}

internal struct ArenaMonsterBuffs : INetworkSerializable, IEquatable<ArenaMonsterBuffs>
{
    public double MoveUntil, DamageUntil, AttackUntil;
    public float MoveStrength, DamageStrength, AttackStrength;
    private byte movePickups, damagePickups, attackPickups;

    internal bool TryAddPickup(ArenaPickupKind kind) => kind switch
    {
        ArenaPickupKind.MoveSpeed => AddPickup(ref movePickups),
        ArenaPickupKind.Damage => AddPickup(ref damagePickups),
        ArenaPickupKind.AttackSpeed => AddPickup(ref attackPickups),
        _ => false
    };

    private static bool AddPickup(ref byte count)
    {
        if (count >= ArenaSupportRules.PickupStackLimit) return false;
        count++;
        return true;
    }

    internal byte PickupLayers(ArenaPickupKind kind) => kind switch
    {
        ArenaPickupKind.MoveSpeed => movePickups,
        ArenaPickupKind.Damage => damagePickups,
        ArenaPickupKind.AttackSpeed => attackPickups,
        _ => 0
    };

    internal float PermanentStrength(ArenaPickupKind kind) => kind switch
    {
        ArenaPickupKind.MoveSpeed => movePickups * (ArenaSupportRules.PickupMoveCap / ArenaSupportRules.PickupStackLimit),
        ArenaPickupKind.Damage => damagePickups * (ArenaSupportRules.PickupDamageCap / ArenaSupportRules.PickupStackLimit),
        ArenaPickupKind.AttackSpeed => ArenaSupportRules.AttackRateBonus(
            attackPickups * (ArenaSupportRules.PickupAttackTimeReductionCap / ArenaSupportRules.PickupStackLimit)),
        _ => 0f
    };

    internal float CombinedStrength(ArenaPickupKind kind, double now)
    {
        float permanent = PermanentStrength(kind);
        float timed = ExpiresAt(kind) > now ? Strength(kind) : 0f;
        if (kind != ArenaPickupKind.AttackSpeed || permanent == 0f || timed == 0f)
            return permanent + timed;

        float timeReduction = ArenaSupportRules.TimeReduction(permanent) + ArenaSupportRules.TimeReduction(timed);
        return ArenaSupportRules.AttackRateBonus(Mathf.Min(timeReduction, ArenaSupportRules.MaxAttackTimeReduction));
    }

    internal void ClearTimed()
    {
        MoveUntil = DamageUntil = AttackUntil = 0d;
        MoveStrength = DamageStrength = AttackStrength = 0f;
    }

    internal void IncludeTimed(ArenaPickupKind kind, double until, float strength)
    {
        if (strength < Strength(kind) || strength == Strength(kind) && until <= ExpiresAt(kind)) return;
        switch (kind)
        {
            case ArenaPickupKind.MoveSpeed: MoveUntil = until; MoveStrength = strength; break;
            case ArenaPickupKind.Damage: DamageUntil = until; DamageStrength = strength; break;
            case ArenaPickupKind.AttackSpeed: AttackUntil = until; AttackStrength = strength; break;
        }
    }

    internal double ExpiresAt(ArenaPickupKind kind) => kind switch
    {
        ArenaPickupKind.MoveSpeed => MoveUntil,
        ArenaPickupKind.Damage => DamageUntil,
        ArenaPickupKind.AttackSpeed => AttackUntil,
        _ => 0d
    };

    internal float Strength(ArenaPickupKind kind) => kind switch
    {
        ArenaPickupKind.MoveSpeed => MoveStrength,
        ArenaPickupKind.Damage => DamageStrength,
        ArenaPickupKind.AttackSpeed => AttackStrength,
        _ => 0f
    };

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref MoveUntil);
        serializer.SerializeValue(ref DamageUntil);
        serializer.SerializeValue(ref AttackUntil);
        serializer.SerializeValue(ref MoveStrength);
        serializer.SerializeValue(ref DamageStrength);
        serializer.SerializeValue(ref AttackStrength);
        serializer.SerializeValue(ref movePickups);
        serializer.SerializeValue(ref damagePickups);
        serializer.SerializeValue(ref attackPickups);
    }

    public bool Equals(ArenaMonsterBuffs other) => MoveUntil == other.MoveUntil && DamageUntil == other.DamageUntil
        && AttackUntil == other.AttackUntil && MoveStrength == other.MoveStrength
        && DamageStrength == other.DamageStrength && AttackStrength == other.AttackStrength
        && movePickups == other.movePickups && damagePickups == other.damagePickups && attackPickups == other.attackPickups;
}

internal struct DodgeAvailability : INetworkSerializable, IEquatable<DodgeAvailability>
{
    private double slot0, slot1, slot2, slot3, slot4, slot5;
    private float rechargeTime;

    private double ReadyAt(int slot) => slot switch
    {
        0 => slot0,
        1 => slot1,
        2 => slot2,
        3 => slot3,
        4 => slot4,
        5 => slot5,
        _ => throw new ArgumentOutOfRangeException(nameof(slot))
    };

    internal int FindReadySlot(double now, int capacity)
    {
        int limit = Mathf.Clamp(capacity, 0, NetworkFox.MaxDodgeCapacity);
        for (int slot = limit - 1; slot >= 0; slot--)
            if (ReadyAt(slot) <= now)
                return slot;
        return -1;
    }

    internal void Spend(int slot, double now, float cooldown)
    {
        float duration = cooldown > 0f ? cooldown : WorkshopDesign.DefaultDodgeCooldown;
        rechargeTime = duration;
        double readyAt = now + duration;
        switch (slot)
        {
            case 0: slot0 = readyAt; break;
            case 1: slot1 = readyAt; break;
            case 2: slot2 = readyAt; break;
            case 3: slot3 = readyAt; break;
            case 4: slot4 = readyAt; break;
            case 5: slot5 = readyAt; break;
            default: throw new ArgumentOutOfRangeException(nameof(slot));
        }
    }

    internal SkillCooldown Cooldown(int slot)
    {
        double readyAt = ReadyAt(slot);
        float duration = rechargeTime > 0f ? rechargeTime : WorkshopDesign.DefaultDodgeCooldown;
        return readyAt > 0d ? new SkillCooldown { StartedAt = readyAt - duration, Duration = duration } : default;
    }

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref slot0);
        serializer.SerializeValue(ref slot1);
        serializer.SerializeValue(ref slot2);
        serializer.SerializeValue(ref slot3);
        serializer.SerializeValue(ref slot4);
        serializer.SerializeValue(ref slot5);
        serializer.SerializeValue(ref rechargeTime);
    }

    public bool Equals(DodgeAvailability other)
        => slot0 == other.slot0 && slot1 == other.slot1 && slot2 == other.slot2
        && slot3 == other.slot3 && slot4 == other.slot4 && slot5 == other.slot5
        && rechargeTime == other.rechargeTime;
}

public sealed partial class NetworkFox
{
    internal const int MaxDodgeCapacity = WorkshopDesign.MaxDodgeCount;
    internal const int DodgeCapacity = WorkshopDesign.DefaultDodgeCount;
    private const float DodgeDistance = 2.65f;
    private const float DodgeDuration = .12f;
    private const float KnockbackDuration = .18f;

    private readonly NetworkVariable<ArenaRound> arenaRound = new();
    private readonly NetworkVariable<int> roomSkillPointLimit = new(WorkshopBudget.DefaultLimit);
    private readonly NetworkVariable<bool> roomArenaFreeMode = new();
    private readonly NetworkVariable<ulong> roomBossClientId = new(ulong.MaxValue);
    private readonly NetworkVariable<byte> roomRaidMaxRounds = new(MatchArena.DefaultRaidMaxRounds);
    private readonly NetworkVariable<ushort> roomRaidBlessingMask = new(MatchArena.DefaultRaidBlessingMask);
    private readonly NetworkVariable<ushort> roomRaidPrepTimeout = new(RaidRules.DefaultPrepTimeoutSeconds);
    private readonly NetworkVariable<bool> roomRaidBossIncarnation = new(true);
    private readonly NetworkVariable<byte> roomRaidAiPersonality = new();
    private readonly NetworkVariable<byte> roomRaidAiHeroCount = new();
    private readonly NetworkVariable<bool> isRaidBoss = new();
    private readonly NetworkVariable<bool> raidBossIncarnated = new();
    private readonly NetworkVariable<bool> raidReady = new();
    private readonly NetworkVariable<bool> raidRewardPicked = new();
    private readonly NetworkVariable<FixedString512Bytes> roomBalanceTuning = new();
    private readonly NetworkVariable<ArenaVitals> arenaVitals = new();
    private readonly NetworkVariable<ArenaMonsterBuffs> arenaMonsterBuffs = new();
    private readonly Dictionary<(ulong Caster, FormMechanic Effect), (ArenaPickupKind Kind, double Until)> timedArenaBuffs = new();
    private readonly List<(ulong Caster, FormMechanic Effect)> expiredArenaBuffs = new();
    private double nextArenaBuffExpiry = double.PositiveInfinity;
    private NetworkList<ArenaPickup> arenaPickups;
    private readonly NetworkVariable<DodgeAvailability> dodgeAvailability =
        new(readPerm: NetworkVariableReadPermission.Owner);
    private readonly RaycastHit2D[] motionHits = new RaycastHit2D[24];
    private Vector2 motionStart, motionEnd, dodgeDirection;
    private float motionElapsed, motionDuration;
    private bool dodging;
    private float arenaFlashUntil;
    private NetworkTransform networkTransform;
    private BoxCollider2D playerCollider;
    private double invulnerableUntil;
    private DodgeTap dodgeTap;
    private uint combatEpoch;

    internal byte ArenaTeam => arenaVitals.Value.Team;
    private float arenaBaseHealth, arenaDamageMultiplier = 1f;
    internal float ArenaDamageMultiplier => InMatchArena
        ? arenaDamageMultiplier * (1f + MonsterBuffStrength(ArenaPickupKind.Damage)) : 1f;
    private float ArenaMoveMultiplier => 1f + MonsterBuffStrength(ArenaPickupKind.MoveSpeed);
    private float ArenaAttackTimeScale => ArenaSupportRules.TimeScale(MonsterBuffStrength(ArenaPickupKind.AttackSpeed))
        * (FormWorld?.AttackTimeScale(CombatId) ?? 1f);

    internal float ArenaHealth => arenaVitals.Value.Health;
    internal float ArenaMaxHealth => arenaVitals.Value.Maximum > 0f ? arenaVitals.Value.Maximum : MatchArena.FullHealth;
    internal NetworkList<ArenaPickup> ArenaPickups => arenaPickups;
    internal int RoomSkillPointLimit => roomSkillPointLimit.Value;
    internal void PublishSkillPointLimit(int limit) => roomSkillPointLimit.Value = limit;
    internal bool RoomArenaFreeMode => roomArenaFreeMode.Value;
    internal void PublishArenaFreeMode(bool free) => roomArenaFreeMode.Value = free;
    internal ulong RoomBossClientId => roomBossClientId.Value;
    internal void PublishBossClient(ulong clientId) => roomBossClientId.Value = clientId;
    internal byte RoomRaidMaxRounds => roomRaidMaxRounds.Value;
    internal void PublishRaidMaxRounds(byte rounds) => roomRaidMaxRounds.Value = rounds;
    internal ushort RoomRaidBlessingMask => roomRaidBlessingMask.Value;
    internal void PublishRaidBlessingMask(ushort mask) => roomRaidBlessingMask.Value = mask;
    internal ushort RoomRaidPrepTimeout => roomRaidPrepTimeout.Value;
    internal void PublishRaidPrepTimeout(ushort seconds) => roomRaidPrepTimeout.Value = seconds;
    internal bool RoomRaidBossIncarnation => roomRaidBossIncarnation.Value;
    internal void PublishRaidBossIncarnation(bool enabled) => roomRaidBossIncarnation.Value = enabled;
    internal byte RoomRaidAiPersonality => roomRaidAiPersonality.Value;
    internal void PublishRaidAiPersonality(byte personality) => roomRaidAiPersonality.Value = personality;
    internal byte RoomRaidAiHeroCount => roomRaidAiHeroCount.Value;
    internal void PublishRaidAiHeroCount(byte count) => roomRaidAiHeroCount.Value = count;
    internal bool IsRaidBoss => isRaidBoss.Value;
    internal bool IsRaidBossIncarnated => isRaidBoss.Value && raidBossIncarnated.Value;
    internal bool IsRaidReadySynced => raidReady.Value;
    internal bool IsRaidRewardPickedSynced => raidRewardPicked.Value;
    internal Vector2 ArenaVelocity => body != null ? body.linearVelocity : Vector2.zero;
    internal void SetRaidReadyFlag(bool ready) { if (IsServer) raidReady.Value = ready; }
    internal void SetRaidRewardPickedFlag(bool picked) { if (IsServer) raidRewardPicked.Value = picked; }
    internal void SetRaidDamageMultiplier(float multiplier) { if (IsServer) arenaDamageMultiplier = Mathf.Clamp(multiplier, 0.5f, 3f); }
    internal string RoomBalanceTuning => roomBalanceTuning.Value.ToString();
    internal void PublishBalanceTuning(string wire) => roomBalanceTuning.Value = new FixedString512Bytes(wire ?? string.Empty);
    internal bool InMatchArena => ArenaTeam != 0;
    internal bool ArenaAlive => InMatchArena && (!isRaidBoss.Value || raidBossIncarnated.Value) && ArenaHealth > 0f;
    internal bool ArenaInvulnerable => (isRaidBoss.Value && !raidBossIncarnated.Value) || ArenaTime < invulnerableUntil || DashAttackInvulnerable;
    internal bool ArenaFlashing => Time.unscaledTime < arenaFlashUntil;
    internal double ArenaTime => NetworkManager.ServerTime.Time;
    internal DodgeAvailability DodgeStatus => dodgeAvailability.Value;
    internal int DodgeCount => IsInChallenge ? DodgeCapacity : EquippedCombat?.DodgeCount ?? WorkshopDesign.DefaultDodgeCount;
    internal float DodgeRecharge => IsInChallenge ? WorkshopDesign.DefaultDodgeCooldown : EquippedCombat?.DodgeCooldown ?? WorkshopDesign.DefaultDodgeCooldown;
    internal bool FormsLocked => IsInTrialZone || IsInSurvivalTrial || InMatchArena || InTdMatch;
    internal string FormLockNotice => InMatchArena || InTdMatch ? "对局期间无法切换形态。" : WhiteboxTrialZone.FormsUnavailable;
    private bool MayFight => !IsRisingToTrial && !InTdMatch
        && (!InMatchArena || (ArenaAlive && (!isRaidBoss.Value || raidBossIncarnated.Value) && MatchArena.Active?.Playing == true));

    private float MonsterBuffStrength(ArenaPickupKind kind)
    {
        return ArenaAlive ? arenaMonsterBuffs.Value.CombinedStrength(kind, ArenaTime) : 0f;
    }

    internal byte MonsterBuffLayers(ArenaPickupKind kind) => arenaMonsterBuffs.Value.PickupLayers(kind);

    internal double MonsterBuffRemaining(ArenaPickupKind kind, double now)
    {
        if (!ArenaAlive) return 0d;
        ArenaMonsterBuffs buffs = arenaMonsterBuffs.Value;
        double timed = Math.Max(0d, buffs.ExpiresAt(kind) - now);
        if (timed > 0d) return timed;
        return buffs.PermanentStrength(kind) > 0f ? double.PositiveInfinity : 0d;
    }

    internal void GrantMonsterBuff(ArenaPickupKind kind)
    {
        if (!IsServer || !ArenaAlive) return;
        ArenaMonsterBuffs buffs = arenaMonsterBuffs.Value;
        if (buffs.TryAddPickup(kind))
            arenaMonsterBuffs.Value = buffs;
    }

    internal void GrantTimedArenaBuff(ArenaPickupKind kind, ulong caster, FormMechanic effect)
    {
        if (!IsServer || !ArenaAlive || kind is not (ArenaPickupKind.MoveSpeed or ArenaPickupKind.Damage or ArenaPickupKind.AttackSpeed))
            return;
        double now = ArenaTime;
        timedArenaBuffs[(caster, effect)] = (kind, now + effect.duration);
        RefreshArenaBuffs(now);
    }

    private void UpdateArenaTimedBuffs()
    {
        if (timedArenaBuffs.Count == 0) return;
        double now = ArenaTime;
        if (now >= nextArenaBuffExpiry) RefreshArenaBuffs(now);
    }

    private void RefreshArenaBuffs(double now)
    {
        var buffs = arenaMonsterBuffs.Value;
        buffs.ClearTimed();
        nextArenaBuffExpiry = double.PositiveInfinity;
        foreach (var entry in timedArenaBuffs)
        {
            if (entry.Value.Until <= now)
                expiredArenaBuffs.Add(entry.Key);
            else
            {
                nextArenaBuffExpiry = Math.Min(nextArenaBuffExpiry, entry.Value.Until);
                buffs.IncludeTimed(entry.Value.Kind, entry.Value.Until, entry.Key.Effect.strength);
            }
        }
        foreach (var key in expiredArenaBuffs)
            timedArenaBuffs.Remove(key);
        expiredArenaBuffs.Clear();
        arenaMonsterBuffs.Value = buffs;
    }

    internal void HoldArenaAttack(float seconds) => foxAnimator.HoldAttack(seconds);
    internal void FlashArenaHit() => arenaFlashUntil = Time.unscaledTime + .12f;

    internal void SetArenaBodyVisible(bool visible)
    {
        foxAnimator.SetBodyVisible(visible);
        ownerMarker.SetActive(IsLocalHuman && visible);
    }

    private void OpenMatchArena()
    {
        networkTransform = GetComponent<NetworkTransform>();
        playerCollider = GetComponent<BoxCollider2D>();
        MatchArena.Active?.Join(this, CarriesTrialState);
        if (CarriesTrialState && IsClient)
        {
            arenaRound.OnValueChanged += RoundChanged;
            MatchArena.Active?.ReceiveRound(arenaRound.Value);
        }
        arenaVitals.OnValueChanged += VitalsChanged;
        isRaidBoss.OnValueChanged += RaidBossChanged;
        raidBossIncarnated.OnValueChanged += RaidBossChanged;
        VitalsChanged(default, arenaVitals.Value);
    }

    private void CloseMatchArena()
    {
        RestoreRaidVisuals();
        arenaRound.OnValueChanged -= RoundChanged;
        arenaVitals.OnValueChanged -= VitalsChanged;
        isRaidBoss.OnValueChanged -= RaidBossChanged;
        raidBossIncarnated.OnValueChanged -= RaidBossChanged;
        MatchArena.Active?.Leave(this);
    }

    private void RoundChanged(ArenaRound previous, ArenaRound next) => MatchArena.Active?.ReceiveRound(next);

    private void RaidBossChanged(bool previous, bool next) => RefreshArenaCollider();

    private void RefreshArenaCollider()
    {
        if (playerCollider != null)
            playerCollider.enabled = (!isRaidBoss.Value || raidBossIncarnated.Value) && (arenaVitals.Value.Team == 0 || arenaVitals.Value.Health > 0f);
    }

    private void VitalsChanged(ArenaVitals previous, ArenaVitals next)
    {
        bool disembodiedBoss = isRaidBoss.Value && !raidBossIncarnated.Value;
        if (IsClient && !disembodiedBoss && previous.Team == next.Team && next.Team != 0 && previous.Health > next.Health
            && Mathf.Approximately(previous.Maximum, next.Maximum))
        {
            if (IsLocalHuman) GameAudio.Play("Player/Player_Hurt", transform.position, true, CombatId, .12f);
            if (next.Health <= 0) GameAudio.Play("Player/Death", transform.position, IsLocalHuman, CombatId);
        }
        RefreshArenaCollider();
        if (previous.Team != 0 && next.Team == 0) RestoreRaidVisuals();
        if (next.Team == 0 || previous.Team != next.Team)
        {
            arenaFlashUntil = 0f;
            foxAnimator.CancelAttack();
        }
        else if (next.Health <= 0f && previous.Health > 0f)
            foxAnimator.CancelAttack();
    }

    internal void PublishArenaRound(ArenaRound state)
    {
        if (!arenaRound.Value.Equals(state))
            arenaRound.Value = state;
    }

    internal void EnterArena(byte team, Vector2 position, bool isRaidBoss = false, float healthMultiplier = 1f)
    {
        float maximum = (EquippedCombat?.MaxHealth ?? MatchArena.FullHealth) * Mathf.Max(.2f, healthMultiplier);
        arenaBaseHealth = maximum;
        arenaDamageMultiplier = 1f;
        this.isRaidBoss.Value = isRaidBoss;
        raidBossIncarnated.Value = false;
        raidReady.Value = false;
        raidRewardPicked.Value = false;
        arenaVitals.Value = new ArenaVitals { Team = team, Health = maximum, Maximum = maximum };
        CancelLockedFormUpload();
        ResetArenaActions();
        Warp(position);
    }

    internal void ApplyTeamCompensation(int own, int opponents)
    {
        if (!IsServer || !InMatchArena) return;
        var bonus = TeamCompensation.Multipliers(own, opponents);
        arenaDamageMultiplier = bonus.Damage;
        var state = arenaVitals.Value;
        float maximum = arenaBaseHealth * bonus.Health;
        if (Mathf.Approximately(state.Maximum, maximum)) return;
        state.Health = TeamCompensation.PreserveHealthFraction(state.Health, state.Maximum, maximum);
        state.Maximum = maximum;
        arenaVitals.Value = state;
    }

    internal void ReviveInArena(Vector2 position, float healthFraction, float invulnerableSeconds = 1.0f)
    {
        if (!IsServer || !InMatchArena) return;
        float maxHp = ArenaMaxHealth > 0f ? ArenaMaxHealth : (EquippedCombat?.MaxHealth ?? MatchArena.FullHealth);
        float hp = Mathf.Clamp(maxHp * healthFraction, 1f, maxHp);
        arenaVitals.Value = new ArenaVitals { Team = ArenaTeam, Health = hp, Maximum = maxHp };
        ResetArenaActions();
        invulnerableUntil = ArenaTime + invulnerableSeconds;
        MatchArena.Active?.CombatWorld?.Forget(CombatId);
        RefreshArenaCollider();
        Warp(position);
    }

    internal void IncarnateBossInArena(Vector2 position, float maxHealth, byte[] png, string title, string tintHex, string bark)
    {
        if (!IsServer || !InMatchArena || !isRaidBoss.Value) return;
        if (png != null && png.Length > 0)
            InstallForm(png, new FixedString128Bytes(FormAtlas.Hash(png)), animate: false);
        arenaBaseHealth = maxHealth;
        arenaDamageMultiplier = 1f;
        raidBossIncarnated.Value = true;
        arenaVitals.Value = new ArenaVitals { Team = 2, Health = maxHealth, Maximum = maxHealth };
        ResetArenaActions();
        invulnerableUntil = ArenaTime + 1.0d;
        RefreshArenaCollider();
        Warp(position);
        ApplyRaidSummonVisualsRpc(
            new FixedString64Bytes(string.IsNullOrWhiteSpace(title) ? "深渊魔王真身" : title),
            new FixedString32Bytes(string.IsNullOrWhiteSpace(tintHex) ? "#A855F7" : tintHex),
            RaidRules.BossIncarnationScale,
            new FixedString128Bytes(string.IsNullOrWhiteSpace(bark) ? "魔王真身降临！" : bark));
    }

    internal void ExitArena(Vector2 position)
    {
        RestoreRaidEntryForm();
        arenaDamageMultiplier = 1f;
        arenaBaseHealth = 0f;
        isRaidBoss.Value = false;
        raidBossIncarnated.Value = false;
        raidReady.Value = false;
        raidRewardPicked.Value = false;
        arenaVitals.Value = default;
        ResetArenaActions();
        Warp(position);
    }

    private void ResetArenaActions()
    {
        ClearWorkshopPress();
        combatEpoch++;
        arenaMonsterBuffs.Value = default;
        timedArenaBuffs.Clear();
        nextArenaBuffExpiry = double.PositiveInfinity;
        ResetAttackCooldowns();
        dodgeAvailability.Value = default;
        chargeStartedAt = parryUntil = 0d;
        invulnerableUntil = 0;
        dashAttackProtection = null;
        motionDuration = 0f;
        dodging = false;
        pendingInput = Neutral;
        foxAnimator.CancelAttack();
    }

    private void Warp(Vector2 position)
    {
        Vector3 target = new(position.x, position.y, transform.position.z);
        body.linearVelocity = Vector2.zero;
        body.position = position;
        networkTransform.Teleport(target, transform.rotation, transform.localScale);
    }

    internal void MoveByWorkshop(Vector2 position)
    {
        motionDuration = 0;
        dodging = false;
        Warp(position);
    }

    internal float TakeArenaDamage(float damage, Vector2 direction, float knockback, bool direct = true, bool adjusted = false, float damageMultiplier = 1f, byte attackerTeam = 0)
    {
        if (!ArenaAlive || ArenaInvulnerable || MatchArena.Active?.Playing != true)
            return 0f;
        if (!adjusted && direct && TryFormParry())
            return 0f;
        if (!adjusted && MatchArena.Active != null)
            damage = MatchArena.Active.CombatWorld.AdjustDamage(CombatId, damage, direct, damageMultiplier, attackerTeam);
        var state = arenaVitals.Value;
        float applied = Mathf.Min(state.Health, damage);
        state.Health -= applied;
        arenaVitals.Value = state;
        if (state.Health == 0f)
        {
            combatEpoch++;
            body.linearVelocity = Vector2.zero;
        }
        if (knockback > 0f && direction.sqrMagnitude > .5f)
        {
            Vector2 from = body.position;
            float push = MotionDistance(direction, knockback);
            if (push > .025f)
                BeginMotion(from, from + direction * push, KnockbackDuration, false);
        }
        if (direct && (applied > 0f || knockback > 0f))
            StopForTrialHit(.07f);
        return applied;
    }

    internal bool HealInArena(float amount, bool allowOutsidePlay = false)
    {
        if (!IsServer || !ArenaAlive || amount <= 0f || (!allowOutsidePlay && MatchArena.Active?.Playing != true))
            return false;
        var state = arenaVitals.Value;
        state.Health = Mathf.Min(ArenaMaxHealth, state.Health + amount);
        float recovered = state.Health - ArenaHealth;
        if (recovered > 0f)
            arenaVitals.Value = state;
        // A valid health-pack application always has visual feedback, even at full HP.
        // ShowHeal suppresses the floating number when nothing was actually recovered.
        ArenaHealRpc(recovered);
        return recovered > 0f;
    }

    internal float TakePoisonDamage(float fraction)
    {
        if (!IsServer || !ArenaAlive || MatchArena.Active?.Playing != true) return 0f;
        var state = arenaVitals.Value;
        float damage = Mathf.Min(state.Health, ArenaMaxHealth * Mathf.Clamp01(fraction));
        if (damage <= 0f) return 0f;
        state.Health -= damage;
        arenaVitals.Value = state;
        if (state.Health <= 0f)
        { combatEpoch++; body.linearVelocity = Vector2.zero; motionDuration = 0f; dodging = false; }
        return damage;
    }

    internal float TakeBloodPactDamage(float fraction)
    {
        if (!IsServer || !ArenaAlive || MatchArena.Active?.Playing != true) return 0f;
        var state = arenaVitals.Value;
        float damage = Mathf.Max(0f, Mathf.Min(state.Health - 1f, ArenaMaxHealth * Mathf.Clamp01(fraction)));
        if (damage <= 0f) return 0f;
        state.Health -= damage;
        arenaVitals.Value = state;
        return damage;
    }

    internal void AddBacklashCooldown(bool ranged, float extra)
    {
        if (!IsServer || extra <= 0f) return;
        double now = Time.unscaledTimeAsDouble;
        if (ranged) nextRangedAt = Math.Max(nextRangedAt, now) + extra;
        else nextMeleeAt = Math.Max(nextMeleeAt, now) + extra;
        PublishSkillCooldown(ranged, now);
    }

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
    private void ArenaHealRpc(float amount) { MatchArena.Active?.ShowHeal(this, amount); }

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
    internal void ArenaPickupAudioRpc(ArenaPickupKind kind)
    {
        string cue = kind switch
        {
            ArenaPickupKind.Health => "Player/Heal_Pickup",
            ArenaPickupKind.MoveSpeed => "Player/MoveSpeed_Pickup",
            ArenaPickupKind.Damage => "Player/Damage_Pickup",
            ArenaPickupKind.AttackSpeed => "Player/AttackSpeed_Pickup",
            _ => null
        };
        if (cue != null) GameAudio.Play(cue, transform.position, IsLocalHuman, CombatId);
    }

    private float MotionDistance(Vector2 direction, float distance)
    {
        if (InMatchArena)
            distance = ArenaMap.Travel(body.position, direction, distance, ArenaMap.PlayerRadius);
        if (distance <= 0f || !playerCollider.enabled)
            return distance;

        var filter = new ContactFilter2D { useTriggers = false };
        int hits = body.Cast(direction, filter, motionHits, distance + .025f);
        for (int index = 0; index < hits; index++)
        {
            RaycastHit2D hit = motionHits[index];
            if (Vector2.Dot(hit.normal, direction) < -.01f)
                distance = Mathf.Min(distance, Mathf.Max(0f, hit.distance - .025f));
        }
        return distance;
    }

    private void BeginMotion(Vector2 start, Vector2 end, float duration, bool isDodge, bool immediate = false)
    {
        motionStart = start;
        motionEnd = end;
        motionElapsed = isDodge || immediate ? 0f : -.035f;
        motionDuration = duration;
        dodging = isDodge;
    }

    private bool AdvanceArenaMotion()
    {
        if (InMatchArena && !MayFight)
        {
            motionDuration = 0f;
            dodging = false;
            body.linearVelocity = Vector2.zero;
            return true;
        }
        if (motionDuration <= 0f)
            return false;

        float step = Time.fixedDeltaTime;
        motionElapsed += step;
        float progress = Mathf.Clamp01(motionElapsed / motionDuration);
        float remaining = 1f - progress;
        Vector2 desired = Vector2.LerpUnclamped(motionStart, motionEnd, 1f - remaining * remaining);
        Vector2 delta = desired - body.position;
        float distance = delta.magnitude;
        Vector2 direction = distance > .0001f ? delta / distance : Vector2.zero;
        float allowed = MotionDistance(direction, distance);
        body.linearVelocity = direction * (allowed / step);
        if (progress >= 1f || allowed < distance - .001f)
        {
            bool finishedDodge = dodging;
            motionDuration = 0f;
            dodging = false;
            if (finishedDodge && MayFight)
            {
                body.position += direction * allowed;
                body.linearVelocity = Vector2.zero;
                FormWorld?.TriggerPassive(this, "onDodge", body.position, dodgeDirection);
            }
        }
        return true;
    }

    internal struct DodgeTap
    {
        private const double DoubleTapWindow = .24d;
        private const double ChordWindow = .065d;
        private byte pending, previous;
        private double pressedAt, previousAt;
        private bool held, hasPrevious;

        private static bool IsDiagonal(byte direction) => direction is 0 or 2 or 6 or 8;

        internal byte Read(byte direction, double now, bool allowed)
        {
            if (!allowed)
            {
                hasPrevious = false;
                pending = Neutral;
                held = direction != Neutral;
                return Neutral;
            }

            if (direction == Neutral)
            {
                if (!held)
                    return Neutral;
                held = false;
                return Commit();
            }

            if (!held)
            {
                held = true;
                pressedAt = now;
                pending = direction;
            }
            if (pending == Neutral)
                return Neutral;

            double age = now - pressedAt;
            // Give the second axis time to join the tap before deciding it's a cardinal direction.
            if (age <= ChordWindow && IsDiagonal(direction))
                pending = direction;
            return IsDiagonal(pending) || age >= ChordWindow ? Commit() : Neutral;
        }

        private byte Commit()
        {
            byte direction = pending;
            pending = Neutral;
            if (direction == Neutral)
                return Neutral;

            bool dodge = hasPrevious && previous == direction && pressedAt - previousAt <= DoubleTapWindow;
            hasPrevious = !dodge;
            previous = direction;
            previousAt = pressedAt;
            return dodge ? direction : Neutral;
        }
    }

    private void UpdateDodgeInput(Vector2 movement, bool allowed)
    {
        byte movementCode = Encode(movement);
        bool shift = allowed && (Input.GetKeyDown(KeyCode.LeftShift) || Input.GetKeyDown(KeyCode.RightShift));
        // A Shift press starts a fresh tap sequence and takes priority over a simultaneous double tap.
        byte code = dodgeTap.Read(movementCode, Time.unscaledTimeAsDouble, allowed && !shift);
        if (shift)
            code = movementCode == Neutral ? (byte)(pose.Value & 15) : movementCode;
        if (code != Neutral)
            DodgeRpc(code);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void DodgeRpc(byte code)
    {
        if (code > 8 || code == Neutral || !MayFight || dodging)
            return;
        double now = ArenaTime;
        int capacity = DodgeCount;
        if (capacity <= 0)
            return;
        DodgeAvailability availability = dodgeAvailability.Value;
        int slot = availability.FindReadySlot(now, capacity);
        if (slot < 0 || FormMovement <= 0f || FormDodgeBlocked)
            return;
        if (IsInChallenge) { StartChallengeDodge(code); return; }
        Vector2 direction = PlayerMovement.ToPlaneDirection(Decode(code));
        Vector2 start = body.position;
        float distance = MotionDistance(direction, DodgeDistance);
        if (distance < .12f)
            return;

        Vector2 end = start + direction * distance;
        availability.Spend(slot, now, DodgeRecharge);
        dodgeAvailability.Value = availability;
        invulnerableUntil = now + .18d;
        facing = code;
        dodgeDirection = direction;
        BeginMotion(start, end, DodgeDuration, true);
        ShowDodgeAfterimagesRpc(start, end);
    }

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
    private void ShowDodgeAfterimagesRpc(Vector2 start, Vector2 end)
    {
        GameAudio.Play("Player/Dash", start, false, CombatId);
        MatchArena.Active?.ShowDodgeAfterimages(this, start, end);
    }

    internal FixedString128Bytes CurrentArenaForm => formId.Value;

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server, Delivery = RpcDelivery.Unreliable)]
    internal void SendArenaMonstersRpc(ArenaMonsterSnapshot[] monsters)
    {
        if (MatchArena.Active?.Round.Phase is ArenaPhase.Playing or ArenaPhase.Results)
            MatchArena.Active.ReceiveMonsters(monsters);
    }

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
    internal void ArenaAttackEffectRpc(FixedString128Bytes id, bool ranged, byte facing, uint shotId,
        Vector2 origin, Vector2 direction, float duration)
    {
        if (id != formId.Value || facing >= FormAtlas.Directions || !InMatchArena)
            return;
        var combat = EquippedCombat;
        FormAttack skill = ranged ? combat?.ranged : combat?.melee;
        if (skill?.enabled == true)
            MatchArena.Active?.ShowAttack(foxAnimator, skill, ranged, facing, shotId, origin, direction, duration);
    }

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
    internal void ArenaImpactRpc(ArenaImpact hit)
    {
        MatchArena arena = MatchArena.Active;
        if (arena?.Round.Phase is ArenaPhase.Playing or ArenaPhase.Results)
        {
            if (hit.Style != TrialAttackStyle.DamageTick) GameAudio.Hit(hit.Damage, hit.Style == TrialAttackStyle.Shot, hit.Point);
            else if (hit.Damage > 0) GameAudio.Play("Skills/DamageOverTime_Tick", hit.Point, false, 0, .35f);
            arena.ShowImpact(hit, NetworkManager.LocalClientId);
        }
    }

    // --- 1vN Boss Raid RPCs ---

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    internal void BossMeditateServerRpc() => MatchArena.Active?.TryBossMeditate(this);

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    internal void BossCastCalamityServerRpc(byte kind, FixedString512Bytes customJson)
        => MatchArena.Active?.TryBossQueueCalamity(this, (BossCalamityKind)kind, customJson.ToString());

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    internal void BossCastCurseServerRpc(byte kind, ulong[] targetClientIds = null)
        => MatchArena.Active?.TryBossQueueCurse(this, (BossCurseKind)kind, targetClientIds);

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    internal void BossCastCustomCurseServerRpc(FixedString512Bytes customJson, ulong[] targetClientIds = null)
        => MatchArena.Active?.TryBossQueueCustomCurse(this, customJson.ToString(), targetClientIds);

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    internal void BossSummonWaveServerRpc() => MatchArena.Active?.TryBossQueueWhiteboxWave(this);

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    internal void BossSummonAiServerRpc(bool elite, byte[] png, FixedString64Bytes title,
        FixedString32Bytes tintHex, float scale, FixedString128Bytes bark, byte manaCost = 0)
        => MatchArena.Active?.TryBossQueueAiSummon(this, elite, png, title.ToString(), tintHex.ToString(), scale, bark.ToString(), manaCost);

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    internal void BossSubmitIncarnationFormServerRpc(byte[] png, FixedString64Bytes title,
        FixedString32Bytes tintHex, FixedString128Bytes bark)
        => MatchArena.Active?.TryBossSetIncarnationForm(this, png, title.ToString(), tintHex.ToString(), bark.ToString());

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    internal void BeginBossIncarnationUploadServerRpc(int totalBytes, FixedString64Bytes title,
        FixedString32Bytes tintHex, FixedString128Bytes bark)
        => MatchArena.Active?.TryBossBeginIncarnationUpload(this, totalBytes, title.ToString(), tintHex.ToString(), bark.ToString());

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    internal void UploadBossIncarnationChunkServerRpc(int offset, byte[] part)
        => MatchArena.Active?.TryBossUploadIncarnationChunk(this, offset, part);

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    internal void BossCancelQueuedServerRpc(int slotId)
        => MatchArena.Active?.TryBossCancelQueued(this, slotId);

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    internal void BossBattleCommandServerRpc(byte command, int slotId, Vector2 worldPos)
        => MatchArena.Active?.TryBossBattleCommand(this, command, slotId, worldPos);

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    internal void HeroSubmitEvolvedFormServerRpc(byte[] png)
        => MatchArena.Active?.TryHeroInstallEvolvedForm(this, png);

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    internal void RaidReadyServerRpc() => MatchArena.Active?.SetRaidReady(this, true);

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    internal void RaidSetReadyServerRpc(bool ready) => MatchArena.Active?.SetRaidReady(this, ready);

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    internal void RaidPickRewardServerRpc(byte choice) => MatchArena.Active?.TryPickRaidReward(this, choice);

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    internal void HeroPingServerRpc(Vector2 worldPos) => MatchArena.Active?.TryHeroPing(this, worldPos);

    [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
    internal void BossCommandFeedbackRpc(bool ok, FixedString128Bytes message)
        => BossRaidHud.ReceiveBossFeedback(ok, message.ToString());

    [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
    internal void HeroEvolveFeedbackRpc(bool ok, FixedString128Bytes message)
        => BossRaidHud.ReceiveHeroFeedback(ok, message.ToString());

    [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
    internal void SyncBossTacticalSlotsRpc(BossTacticalSlot[] slots, bool autoCast)
        => BossRaidHud.ReceiveBossTacticalSlots(slots, autoCast);

    [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
    internal void SyncBossQueuedItemsRpc(BossQueuedItem[] items)
        => BossRaidHud.ReceiveBossQueuedItems(items);

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
    internal void ShowRaidTelegraphRpc(RaidTelegraphMarker marker)
        => BossRaidHud.ReceiveTelegraph(marker);

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server, Delivery = RpcDelivery.Unreliable)]
    internal void SyncRaidDownedMarkersRpc(RaidDownedMarker[] markers)
        => BossRaidHud.ReceiveDownedMarkers(markers);

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
    internal void ShowHeroPingRpc(Vector2 worldPos, FixedString64Bytes senderName)
        => BossRaidHud.ReceiveHeroPing(worldPos, senderName.ToString());

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
    internal void ShowRaidReportRpc(byte winner, FixedString128Bytes headline, RaidReportEntry[] entries)
        => BossRaidHud.ReceiveRaidReport(winner, headline.ToString(), entries);

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    internal void BossDeployAtServerRpc(int slotId, Vector2 worldPos, Vector2 direction)
        => MatchArena.Active?.TryBossDeployAt(this, slotId, worldPos, direction);

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    internal void BossSetAutoCastServerRpc(bool autoCast)
        => MatchArena.Active?.SetBossAutoCast(this, autoCast);

    private Vector3? raidOriginalScale;
    private readonly Dictionary<SpriteRenderer, Color> raidOriginalTints = new();

    private void RestoreRaidVisuals()
    {
        if (raidOriginalScale.HasValue) transform.localScale = raidOriginalScale.Value;
        raidOriginalScale = null;
        foreach (var tint in raidOriginalTints)
            if (tint.Key != null) tint.Key.color = tint.Value;
        raidOriginalTints.Clear();
    }

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
    internal void ApplyRaidSummonVisualsRpc(FixedString64Bytes title, FixedString32Bytes tintHex,
        float scale, FixedString128Bytes bark)
    {
        if (scale > .2f && !Mathf.Approximately(scale, 1f))
        {
            raidOriginalScale ??= transform.localScale;
            transform.localScale = raidOriginalScale.Value * Mathf.Clamp(scale, .6f, 2.2f);
        }
        if (ColorUtility.TryParseHtmlString(tintHex.ToString(), out Color tint))
        {
            foreach (SpriteRenderer sr in GetComponentsInChildren<SpriteRenderer>(true))
            {
                if (sr == null || sr.gameObject.name == "OwnerMarker") continue;
                raidOriginalTints.TryAdd(sr, sr.color);
                sr.color = tint;
            }
        }
        string barkText = bark.ToString();
        if (!string.IsNullOrWhiteSpace(barkText))
            chat?.ShowLine(transform.position, barkText);
    }
}
