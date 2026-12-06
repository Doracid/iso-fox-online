using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

internal enum ArenaGameMode : byte { TeamPvP = 0, FreeForAll = 1, BossRaid = 2 }
internal enum ArenaPhase : byte { Lobby, Countdown, RaidPrep, Playing, Results }
internal enum ArenaPickupKind : byte { Health, MoveSpeed, Damage, AttackSpeed, None }

internal struct ArenaRound : INetworkSerializable, IEquatable<ArenaRound>
{
    public ArenaGameMode GameMode;
    public ArenaPhase Phase;
    public double Until;
    public byte Ready, RaidGathered, Total, Blue, Orange, Winner;
    public ushort Wave;
    public double PoisonStartedAt;
    public float PoisonDuration, PoisonDamageFraction;
    public byte RaidRound, RaidMaxRounds, BossMana, BossManaMax, HeroCount;
    public ushort RaidBlessingMask;
    public byte RaidPendingSpells, RaidReadyCount, RaidExpectedReadyCount;
    public bool BlessingRound, BossMeditating;
    public bool BossIncarnationEnabled, BossIncarnated, RewardSelectionActive;
    public byte BossBattleMana, BossBattleManaMax;
    public ulong BossClientId;
    public FixedString128Bytes RaidAnnouncement;
    public FixedString512Bytes AdmissionNotice;

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref GameMode);
        serializer.SerializeValue(ref Phase);
        serializer.SerializeValue(ref Until);
        serializer.SerializeValue(ref Ready);
        serializer.SerializeValue(ref RaidGathered);
        serializer.SerializeValue(ref Total);
        serializer.SerializeValue(ref Blue);
        serializer.SerializeValue(ref Orange);
        serializer.SerializeValue(ref Winner);
        serializer.SerializeValue(ref Wave);
        serializer.SerializeValue(ref PoisonStartedAt);
        serializer.SerializeValue(ref PoisonDuration);
        serializer.SerializeValue(ref PoisonDamageFraction);
        serializer.SerializeValue(ref RaidRound);
        serializer.SerializeValue(ref RaidMaxRounds);
        serializer.SerializeValue(ref BossMana);
        serializer.SerializeValue(ref BossManaMax);
        serializer.SerializeValue(ref HeroCount);
        serializer.SerializeValue(ref RaidBlessingMask);
        serializer.SerializeValue(ref RaidPendingSpells);
        serializer.SerializeValue(ref RaidReadyCount);
        serializer.SerializeValue(ref RaidExpectedReadyCount);
        serializer.SerializeValue(ref BlessingRound);
        serializer.SerializeValue(ref BossMeditating);
        serializer.SerializeValue(ref BossIncarnationEnabled);
        serializer.SerializeValue(ref BossIncarnated);
        serializer.SerializeValue(ref RewardSelectionActive);
        serializer.SerializeValue(ref BossBattleMana);
        serializer.SerializeValue(ref BossBattleManaMax);
        serializer.SerializeValue(ref BossClientId);
        serializer.SerializeValue(ref RaidAnnouncement);
        serializer.SerializeValue(ref AdmissionNotice);
    }

    public bool Equals(ArenaRound other) => GameMode == other.GameMode && Phase == other.Phase && Until == other.Until
        && Ready == other.Ready && RaidGathered == other.RaidGathered && Total == other.Total && Blue == other.Blue && Orange == other.Orange
        && Winner == other.Winner && Wave == other.Wave && PoisonStartedAt == other.PoisonStartedAt
        && PoisonDuration == other.PoisonDuration && PoisonDamageFraction == other.PoisonDamageFraction
        && RaidRound == other.RaidRound && RaidMaxRounds == other.RaidMaxRounds
        && BossMana == other.BossMana && BossManaMax == other.BossManaMax
        && HeroCount == other.HeroCount && RaidBlessingMask == other.RaidBlessingMask
        && RaidPendingSpells == other.RaidPendingSpells && RaidReadyCount == other.RaidReadyCount
        && RaidExpectedReadyCount == other.RaidExpectedReadyCount
        && BlessingRound == other.BlessingRound && BossMeditating == other.BossMeditating
        && BossIncarnationEnabled == other.BossIncarnationEnabled && BossIncarnated == other.BossIncarnated
        && RewardSelectionActive == other.RewardSelectionActive
        && BossBattleMana == other.BossBattleMana && BossBattleManaMax == other.BossBattleManaMax
        && BossClientId == other.BossClientId && RaidAnnouncement.Equals(other.RaidAnnouncement)
        && AdmissionNotice.Equals(other.AdmissionNotice);
}

internal struct ArenaMonsterSnapshot : INetworkSerializable
{
    public uint Id;
    public Vector2 Position;
    public byte HealthPercent;
    public ArenaPickupKind Reward;

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref Id);
        serializer.SerializeValue(ref Position);
        serializer.SerializeValue(ref HealthPercent);
        serializer.SerializeValue(ref Reward);
    }
}

internal struct ArenaPickup : INetworkSerializable, IEquatable<ArenaPickup>
{
    public Vector2 Position;
    public double ReadyAt;
    public ArenaPickupKind Kind;

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref Position);
        serializer.SerializeValue(ref ReadyAt);
        serializer.SerializeValue(ref Kind);
    }

    public bool Equals(ArenaPickup other) => Position.Equals(other.Position) && ReadyAt == other.ReadyAt && Kind == other.Kind;
}

internal struct ArenaImpact : INetworkSerializable
{
    public Vector2 Point, Target, Direction;
    public TrialAttackStyle Style;
    public ArenaPickupKind MonsterReward;
    public uint Shot, Monster;
    public ulong Attacker, Victim;
    public float Damage;
    public bool StopShot, Lethal;

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref Point);
        serializer.SerializeValue(ref Target);
        serializer.SerializeValue(ref Direction);
        serializer.SerializeValue(ref Style);
        serializer.SerializeValue(ref MonsterReward);
        serializer.SerializeValue(ref Shot);
        serializer.SerializeValue(ref Monster);
        serializer.SerializeValue(ref Attacker);
        serializer.SerializeValue(ref Victim);
        serializer.SerializeValue(ref Damage);
        serializer.SerializeValue(ref StopShot);
        serializer.SerializeValue(ref Lethal);
    }
}

[DefaultExecutionOrder(90)]
internal sealed partial class MatchArena : MonoBehaviour
{
    internal const float FullHealth = 180f;
    internal const float MonsterHealth = 36f;
    internal const float DirectHitStop = .05f;
    private const float WaveInterval = 15f;
    private const int MonsterLimit = 20;
    private const float MonsterTouch = .95f;
    private const float MonsterBiteInterval = .85f;
    private const float PickupRadius = .80f;
    internal const float HealthPackTeamRadius = ArenaSupportRules.HealRadius;
    internal const double PickupDropDelay = .34d;
    // Every third successful spawn has a reward. Health alternates with the three buffs.
    private const int MonstersPerSpecialReward = 3;
    private static readonly ArenaPickupKind[] SpecialMonsterRewards =
    {
        ArenaPickupKind.Health, ArenaPickupKind.MoveSpeed,
        ArenaPickupKind.Health, ArenaPickupKind.Damage,
        ArenaPickupKind.Health, ArenaPickupKind.AttackSpeed
    };
    [SerializeField, Min(1f)] private float poisonDuration = 90f;
    [SerializeField, Range(.01f, .25f)] private float poisonDamageFraction = .05f;

    private sealed class Monster
    {
        public uint Id;
        public ArenaPickupKind Reward = ArenaPickupKind.None;
        public Vector2 Position;
        public Vector2 Destination;
        public float Health = MonsterHealth;
        public float MaxHealth = MonsterHealth;
        public Vector2 Push;
        public float PushTime;
        public double HoldUntil;
        public double NextBite;
        public NetworkFox Target;
        public Vector2 ForcedOrderTarget;
        public double ForcedOrderUntil;
    }

    private sealed class Projectile
    {
        public uint Id;
        public NetworkFox Owner;
        public Vector2 Position, Direction;
        public float Remaining;
        public FormAttack Skill;
        public readonly HashSet<NetworkFox> PlayersHit = new();
        public readonly HashSet<uint> MonstersHit = new();
    }

    private struct Contact
    {
        public NetworkFox Player;
        public Monster Monster;
        public float Distance;
    }

    internal static MatchArena Active { get; private set; }
    internal ArenaRound Round { get; private set; }
    internal const int RaidCapacity = RaidRules.MaxHeroes + 1;
    internal bool InRaidPrep => Round.Phase == ArenaPhase.RaidPrep;
    internal byte RaidMaxRoundsConfig => carrier != null && carrier.RoomRaidMaxRounds >= 1
        ? (byte)Mathf.Clamp(carrier.RoomRaidMaxRounds, MinRaidRounds, MaxRaidRoundsLimit) : DefaultRaidMaxRounds;
    internal ushort RaidBlessingMaskConfig => carrier != null ? carrier.RoomRaidBlessingMask : DefaultRaidBlessingMask;
    internal ushort RaidPrepTimeoutConfig => carrier != null ? carrier.RoomRaidPrepTimeout : RaidRules.DefaultPrepTimeoutSeconds;
    internal bool RaidBossIncarnationConfig => carrier == null || carrier.RoomRaidBossIncarnation;
    internal byte RaidAiPersonalityConfig => carrier != null ? carrier.RoomRaidAiPersonality : (byte)0;
    internal byte RaidAiHeroCountConfig => carrier != null ? carrier.RoomRaidAiHeroCount : (byte)0;
    internal int SkillPointLimit => carrier != null ? carrier.RoomSkillPointLimit : WorkshopBudget.DefaultLimit;
    internal bool FreeMode => carrier != null && carrier.RoomArenaFreeMode;
    internal bool CanSetRoomRules => carrier != null && carrier.IsSpawned && carrier.IsServer && carrier.IsOwner
        && Round.Phase is ArenaPhase.Lobby or ArenaPhase.Countdown;
    internal string AdmissionIssue(FormCombat combat) => FreeMode ? null : combat?.WorkshopCompetitiveIssue(SkillPointLimit);
    internal bool Playing => Round.Phase == ArenaPhase.Playing;
    internal bool PoisonActive => Playing && Round.PoisonStartedAt > 0d;
    internal double ArenaClock => carrier != null ? carrier.ArenaTime : 0d;
    private readonly ArenaFinishPresentation finish = new();
    internal double FinishAge => ArenaFinishPresentation.Age(Round.Until, ArenaClock);
    internal double VisualTime(double clock) => clock - finish.Offset(Time.unscaledTimeAsDouble);
    internal double VisualClock => VisualTime(Time.unscaledTimeAsDouble);
    internal float VisualSpeed => finish.Scale(Time.unscaledTimeAsDouble);
    internal float PoisonProgress => ArenaPoison.Progress(Round.Phase == ArenaPhase.Results ? Round.Until - ArenaFinishPresentation.Duration : ArenaClock,
        Round.PoisonStartedAt, Round.PoisonDuration);
    internal Rect PoisonSafeBounds => ArenaPoison.SafeBounds(PoisonProgress);
    internal bool PoisonThreatens(Vector2 point, float ahead = 0f)
        => PoisonActive && !ArenaPoison.Contains(ArenaPoison.SafeBounds(ArenaPoison.Progress(ArenaClock + ahead,
            Round.PoisonStartedAt, Round.PoisonDuration)), point);
    internal bool TryPoisonSafePoint(Vector2 from, out Vector2 destination)
        => ArenaPoison.TrySafePoint(ArenaPoison.SafeBounds(ArenaPoison.Progress(ArenaClock + 2d,
            Round.PoisonStartedAt, Round.PoisonDuration)), from, out destination);
    internal bool PoisonAllowsObjective(Vector2 point)
        => !PoisonThreatens(point, 2f) || !TryPoisonSafePoint(point, out _);
    internal IReadOnlyList<NetworkFox> Players => players;
    internal NetworkList<ArenaPickup> Pickups => carrier?.ArenaPickups;
    private readonly List<NetworkFox> players = new();
    private readonly List<Monster> monsters = new();
    private readonly List<Projectile> shots = new();
    private readonly List<Contact> contacts = new();
    private readonly ArenaPaths paths = new();
    private NetworkFox carrier;
    internal FormCombatWorld CombatWorld { get; private set; }
    private FormEffectsView formEffects;
    private ArenaView view;
    private double nextWave, nextPath, nextSnapshot;
    private double nextPoisonTick;
    private uint nextShotId, nextMonsterId;
    private int nextMonsterSlot;

    private void Awake()
    {
        Active = this;
        if (GetComponent<BossRaidHud>() == null)
            gameObject.AddComponent<BossRaidHud>();
        view = new ArenaView(transform);
        formEffects = new FormEffectsView(transform, FindVisualActor);
        CombatWorld = new FormCombatWorld(2, () => carrier != null ? carrier.ArenaTime : 0d,
            LiveCombatActors, ApplyFormDamage, ArenaMap.Travel, static (from, to) => ArenaMap.Clear(from, to),
            evt => carrier?.FormVisualRpc(evt), ArenaMap.CanStand, MoveFormActor,
            static (actor, amount) => actor.Player is NetworkFox player && player.HealInArena(amount),
            arenaBuff: ApplyWorkshopBuff, areaBounds: static () => ArenaMap.Field,
            selfSacrifice: ApplyBloodPact,
            backlashPenalty: static (owner, ranged, extra) => owner?.AddBacklashCooldown(ranged, extra),
            skillPointLimit: () => SkillPointLimit);
    }

    private void OnDestroy()
    {
        CombatWorld?.Reset();
        formEffects?.Dispose();
        view?.Dispose();
        if (Active == this)
            Active = null;
    }

    internal void Join(NetworkFox player, bool carries)
    {
        players.Add(player);
        if (carries)
        {
            carrier = player;
            if (carrier.IsServer)
            {
                WorkshopBalanceTuning.EnsureHostSavedLoaded();
                carrier.PublishBalanceTuning(WorkshopBalanceTuning.WireString);
            }
            else
                WorkshopBalanceTuning.ApplyWireString(carrier.RoomBalanceTuning);
        }
    }

    internal void Leave(NetworkFox player)
    {
        players.Remove(player);
        view?.RemovePlayer(player);
        if (player != carrier)
        {
            if (carrier != null && carrier.IsServer && Playing) RefreshTeamCompensation();
            return;
        }
        bool wasClient = carrier != null && !carrier.IsServer;
        carrier = null;
        Round = default;
        ClearFight();
        if (wasClient)
            WorkshopBalanceTuning.ApplyWireString(string.Empty);
    }

    internal void ReceiveRound(ArenaRound state)
    {
        if (state.Phase == ArenaPhase.Lobby && Round.Phase != ArenaPhase.Lobby)
        {
            view?.ClearFight();
            formEffects?.Clear();
        }
        if (state.Phase == ArenaPhase.Results && Round.Phase == ArenaPhase.Playing)
        {
            NetworkFox viewer = NetworkManager.Singleton?.LocalClient?.PlayerObject?.GetComponent<NetworkFox>();
            if (viewer != null && viewer.InMatchArena)
                finish.Begin(ArenaFinishPresentation.Age(state.Until, ArenaClock), Time.unscaledTimeAsDouble);
        }
        else if (state.Phase != ArenaPhase.Results)
            finish.Reset();
        GameAudio.Round(Round, state);
        Round = state;
    }

    private void Publish(ArenaRound state)
    {
        ReceiveRound(state);
        carrier.PublishArenaRound(state);
    }

    internal bool TrySetSkillPointLimit(int limit)
    {
        if (!CanSetRoomRules || FreeMode || limit < 0) return false;
        if (limit == SkillPointLimit) return true;
        carrier.PublishSkillPointLimit(limit);
        ResetRulesCountdown();
        return true;
    }

    internal bool TrySetFreeMode(bool free)
    {
        if (!CanSetRoomRules) return false;
        if (free == FreeMode) return true;
        carrier.PublishArenaFreeMode(free);
        ResetRulesCountdown();
        return true;
    }

    internal bool TrySetBossClient(ulong clientId)
    {
        if (!CanSetRoomRules) return false;
        carrier.PublishBossClient(clientId);
        return true;
    }

    internal bool TrySetRaidMaxRounds(byte rounds)
    {
        if (!CanSetRoomRules) return false;
        byte clamped = (byte)Mathf.Clamp(rounds, MinRaidRounds, MaxRaidRoundsLimit);
        carrier.PublishRaidMaxRounds(clamped);
        ResetRulesCountdown();
        return true;
    }

    internal bool TrySetRaidBlessingMask(ushort mask)
    {
        if (!CanSetRoomRules) return false;
        carrier.PublishRaidBlessingMask(mask);
        ResetRulesCountdown();
        return true;
    }

    internal bool TrySetRaidPrepTimeout(ushort seconds)
    {
        if (!CanSetRoomRules) return false;
        carrier.PublishRaidPrepTimeout(seconds);
        ResetRulesCountdown();
        return true;
    }

    internal bool TrySetRaidBossIncarnation(bool enabled)
    {
        if (!CanSetRoomRules) return false;
        carrier.PublishRaidBossIncarnation(enabled);
        ResetRulesCountdown();
        return true;
    }

    internal bool TrySetRaidAiPersonality(byte personality)
    {
        if (!CanSetRoomRules) return false;
        carrier.PublishRaidAiPersonality((byte)Mathf.Clamp(personality, 0, 2));
        return true;
    }

    internal bool TrySetRaidAiHeroCount(byte count)
    {
        if (!CanSetRoomRules) return false;
        carrier.PublishRaidAiHeroCount((byte)Mathf.Clamp(count, 0, 3));
        ResetRulesCountdown();
        return true;
    }

    internal bool TryPublishBalanceTuning(string wire)
    {
        if (carrier == null || !carrier.IsSpawned || !carrier.IsServer) return false;
        carrier.PublishBalanceTuning(wire);
        ResetRulesCountdown();
        return true;
    }

    private void ResetRulesCountdown()
    {
        if (Round.Phase != ArenaPhase.Countdown) return;
        var state = Round;
        state.Phase = ArenaPhase.Lobby;
        state.Until = 0;
        Publish(state);
    }

    private void LateUpdate()
    {
        if (carrier != null && carrier.IsSpawned)
        {
            if (carrier.IsServer)
            {
                double now = carrier.ArenaTime;
                if (Round.Phase is ArenaPhase.Lobby or ArenaPhase.Countdown)
                    UpdateGathering(now);
                else if (Round.Phase == ArenaPhase.RaidPrep)
                    UpdateRaidPrep(now);
                else if (Round.Phase == ArenaPhase.Results && now >= Round.Until)
                    ReturnToLobby();
            }
            else
            {
                string synced = carrier.RoomBalanceTuning;
                if (synced != WorkshopBalanceTuning.WireString)
                    WorkshopBalanceTuning.ApplyWireString(synced);
            }
        }

        view?.Tick(this);
        if (carrier != null)
            formEffects.Tick(VisualTime(carrier.ArenaTime));
    }

    private void UpdateGathering(double now)
    {
        int connected = carrier.NetworkManager.ConnectedClientsList.Count;
        int ready = 0, raidGathered = 0;
        NetworkFox blockedPlayer = null;
        bool blockedInGathering = false;
        foreach (NetworkFox player in players)
        {
            if (!player.IsSpawned || player.InTdMatch || player.IsInChallenge || player.IsInSurvivalTrial) continue;
            Vector2 position = player.TrialPosition;
            if (CapitalLayout.InsideEntrance(CapitalLayout.RaidEntrance, position))
            {
                raidGathered++;
                continue;
            }
            bool gathering = CapitalLayout.InsideEntrance(CapitalLayout.ArenaEntrance, position);
            if (!gathering && (position - ArenaMap.Portal).sqrMagnitude > ArenaMap.PortalNoticeRadius * ArenaMap.PortalNoticeRadius)
                continue;
            if (AdmissionIssue(player.EquippedCombat) == null)
            {
                if (gathering) ready++;
            }
            else if (blockedPlayer == null || (gathering != blockedInGathering ? gathering
                : player.OwnerClientId < blockedPlayer.OwnerClientId))
            {
                blockedPlayer = player;
                blockedInGathering = gathering;
            }
        }
        var state = Round;
        state.Total = (byte)connected;
        state.Ready = (byte)ready;
        state.RaidGathered = (byte)raidGathered;
        state.GameMode = raidGathered == connected && connected is > 0 and <= RaidCapacity ? ArenaGameMode.BossRaid : ArenaGameMode.TeamPvP;
        state.AdmissionNotice = blockedPlayer != null
            ? new FixedString512Bytes($"{blockedPlayer.ArenaDisplayName} " +
                blockedPlayer.EquippedCombat.WorkshopCompetitiveIssue(SkillPointLimit, showPointOverage: true)) : default;
        if (connected < 1 || (ready != connected && state.GameMode != ArenaGameMode.BossRaid) || players.Count != connected)
        {
            state.Phase = ArenaPhase.Lobby;
            state.Until = 0;
        }
        else if (state.Phase == ArenaPhase.Lobby || Round.Total != state.Total || Round.GameMode != state.GameMode)
        {
            state.Phase = ArenaPhase.Countdown;
            state.Until = now + CapitalLayout.EntranceSeconds;
        }
        else if (now >= state.Until)
        {
            StartRound(now, state.GameMode);
            return;
        }
        if (!state.Equals(Round))
            Publish(state);
    }

    private void StartRound(double now, ArenaGameMode mode)
    {
        if (mode == ArenaGameMode.BossRaid)
        {
            StartBossRaid(now);
            return;
        }
        ClearFight();
        var shuffled = new List<NetworkFox>(players);
        for (int index = shuffled.Count - 1; index > 0; index--)
        {
            int other = UnityEngine.Random.Range(0, index + 1);
            (shuffled[index], shuffled[other]) = (shuffled[other], shuffled[index]);
        }
        int blue = 0, orange = 0;
        for (int index = 0; index < shuffled.Count; index++)
        {
            byte team = (byte)(1 + index % 2);
            int teamIndex = team == 1 ? blue++ : orange++;
            shuffled[index].EnterArena(team, ArenaMap.Spawn(team, teamIndex));
        }
        FoxRoom room = GetComponent<FoxRoom>();
        int aiCount = FoxRoom.AiCountForRound(shuffled.Count, room.AiSlots.Count);
        for (int index = 0; index < aiCount; index++)
        {
            byte team = blue <= orange ? (byte)1 : (byte)2;
            int teamIndex = team == 1 ? blue : orange;
            FoxRoom.AiSlot slot = index < room.AiSlots.Count ? room.AiSlots[index] : room.AutomaticAi;
            var instance = Instantiate(carrier.NetworkManager.NetworkConfig.PlayerPrefab,
                (Vector3)ArenaMap.Spawn(team, teamIndex), Quaternion.identity);
            NetworkFox bot = instance.GetComponent<NetworkFox>();
            instance.GetComponent<NetworkObject>().Spawn();
            if (!bot.EquipAiForm(slot.Png))
                Debug.LogWarning("AI 角色加载失败，本局使用小狐狸。");
            bot.EnterArena(team, ArenaMap.Spawn(team, teamIndex));
            if (team == 1) blue++; else orange++;
        }
        RefreshTeamCompensation();
        nextWave = now + 8f;
        nextPath = nextSnapshot = now;
        Publish(new ArenaRound { Phase = ArenaPhase.Playing, Blue = (byte)blue, Orange = (byte)orange });
    }

    private void RefreshTeamCompensation()
    {
        if (Round.GameMode == ArenaGameMode.BossRaid) return;
        int blue = 0, orange = 0;
        foreach (var p in players)
        {
            if (!p.InMatchArena) continue;
            if (p.ArenaTeam == 1) blue++; else orange++;
        }
        foreach (var p in players)
            if (p.InMatchArena) p.ApplyTeamCompensation(p.ArenaTeam == 1 ? blue : orange, p.ArenaTeam == 1 ? orange : blue);
    }

    private void ReturnToLobby()
    {
        // Despawn a snapshot: OnNetworkDespawn removes each AI from players.
        foreach (NetworkFox bot in players.ToArray())
            if (bot.IsAiPlayer && bot.IsSpawned) bot.NetworkObject.Despawn();
        FoxRoom room = GetComponent<FoxRoom>();
        int index = 0;
        foreach (NetworkFox player in players)
        {
            if (!player.InMatchArena)
                continue;
            if (Round.GameMode == ArenaGameMode.BossRaid)
                player.ExitArena(CapitalLayout.RaidReturn(index));
            else
                player.ExitArena(room.TrySpawn(out Vector2 landing) ? landing : CapitalLayout.SpawnSlot(index));
            index++;
        }
        ClearFight();
        Publish(default);
    }

    internal bool AiProjectileThreat(NetworkFox bot)
    {
        foreach (Projectile shot in shots)
            if (shot.Owner != null && shot.Owner.ArenaTeam != bot.ArenaTeam
                && (shot.Position - bot.TrialPosition).sqrMagnitude < 16f
                && Vector2.Dot(bot.TrialPosition - shot.Position, shot.Direction) > 0f)
                return true;
        return CombatWorld.ProjectileThreat(bot.ArenaTeam, bot.TrialPosition);
    }

    internal void ObserveAiMonsters(Vector2 position, List<AiThreat> threats)
    {
        float speed = Mathf.Min(.9f + Mathf.Max(0, Round.Wave - 1) * .38f, 6.8f);
        foreach (Monster monster in monsters)
        {
            if (monster.Health <= 0f || (monster.Position - position).sqrMagnitude > 196f
                || !ArenaMap.Clear(position, monster.Position)) continue;
            Vector2 velocity = monster.HoldUntil > carrier.ArenaTime ? Vector2.zero
                : (monster.Destination - monster.Position).normalized * speed;
            threats.Add(new AiThreat(monster.Position, velocity, MonsterTouch + .3f, true)
                { AttackReadyAt = monster.NextBite, Health = monster.Health, Id = monster.Id,
                    DropsHealthPack = monster.Reward == ArenaPickupKind.Health });
        }
    }

    internal void ObserveAiProjectiles(NetworkFox bot, List<AiProjectile> result)
    {
        result.Clear();
        foreach (Projectile shot in shots)
            if (shot.Owner != null && shot.Owner.ArenaTeam != bot.ArenaTeam
                && (shot.Position - bot.TrialPosition).sqrMagnitude < 144f
                && ArenaMap.Clear(bot.TrialPosition, shot.Position))
                result.Add(new AiProjectile(shot.Position, shot.Direction, shot.Skill.speed, shot.Skill.radius, shot.Remaining));
        CombatWorld.ObserveAiProjectiles(bot.ArenaTeam, bot.TrialPosition, result);
    }

    private void ClearFight()
    {
        ClearBossRaid();
        finish.Reset();
        nextPoisonTick = 0d;
        nextMonsterSlot = 0;
        monsters.Clear();
        shots.Clear();
        CombatWorld.Reset();
        formEffects.Clear();
        if (carrier != null && carrier.IsServer && Pickups.Count > 0)
            Pickups.Clear();
        paths.Refresh();
        view?.ClearFight();
    }

    private void FixedUpdate()
    {
        if (!Playing || carrier == null || !carrier.IsSpawned || !carrier.IsServer)
            return;

        double now = carrier.ArenaTime;
        AdvanceShots();
        CombatWorld.Tick(Time.fixedDeltaTime);
        var state = Round;
        if (state.GameMode == ArenaGameMode.BossRaid)
        {
            FixedUpdateBossRaid(now, ref state);
            if (!state.Equals(Round))
                Publish(state);
            SendMonsterSnapshotIfDue(now);
            return;
        }
        CountAlive(ref state);
        if (state.Blue != 0 && state.Orange != 0)
        {
            if (state.Wave < ArenaPoison.FinalWave && now >= nextWave)
            {
                state.Wave++;
                SpawnWave(state.Wave);
                nextWave = now + WaveInterval;
            }
            if (state.Wave >= ArenaPoison.FinalWave && state.PoisonStartedAt <= 0d)
            {
                state.PoisonStartedAt = now;
                state.PoisonDuration = Mathf.Max(1f, poisonDuration);
                state.PoisonDamageFraction = Mathf.Clamp(poisonDamageFraction, .001f, 1f);
                nextPoisonTick = now + ArenaPoison.TickInterval;
                nextWave = double.PositiveInfinity;
            }
            AdvanceMonsters(now, state.Wave);
            CollectPickups(now);
            AdvancePoison(now, state);
            CountAlive(ref state);
        }
        if (state.Blue == 0 || state.Orange == 0)
        {
            state.Phase = ArenaPhase.Results;
            state.Winner = state.Blue == 0 ? (byte)(state.Orange > 0 ? 2 : 0) : (byte)1;
            state.Until = now + ArenaFinishPresentation.Duration;
            shots.Clear();
            CombatWorld.Reset();
            // Leave the cosmetic impact/shot/death animations alive during the ending.
            // Authoritative combat is already stopped by Results; ClearFight removes them on return.
        }
        if (!state.Equals(Round))
            Publish(state);
        SendMonsterSnapshotIfDue(now);
    }

    private void SendMonsterSnapshotIfDue(double now)
    {
        if (now >= nextSnapshot || !Playing)
        {
            nextSnapshot = now + .10;
            var snapshot = new ArenaMonsterSnapshot[monsters.Count];
            for (int index = 0; index < monsters.Count; index++)
            {
                Monster monster = monsters[index];
                float maxHp = monster.MaxHealth > 0f ? monster.MaxHealth : MonsterHealth;
                snapshot[index] = new ArenaMonsterSnapshot { Id = monster.Id, Position = monster.Position,
                    HealthPercent = (byte)Mathf.CeilToInt(100f * monster.Health / maxHp), Reward = monster.Reward };
            }
            carrier.SendArenaMonstersRpc(snapshot);
        }
    }

    private void CountAlive(ref ArenaRound state)
    {
        state.Blue = state.Orange = 0;
        foreach (NetworkFox player in players)
            if (player.ArenaAlive)
            {
                if (player.ArenaTeam == 1)
                    state.Blue++;
                else
                    state.Orange++;
            }
    }

    private void AdvancePoison(double now, ArenaRound state)
    {
        if (state.Phase != ArenaPhase.Playing || state.PoisonStartedAt <= 0d || now < nextPoisonTick) return;
        nextPoisonTick = now + ArenaPoison.TickInterval;
        Rect safe = ArenaPoison.SafeBounds(ArenaPoison.Progress(now, state.PoisonStartedAt, state.PoisonDuration));
        foreach (NetworkFox player in players)
        {
            if (!player.ArenaAlive || ArenaPoison.Contains(safe, player.TrialPosition)) continue;
            float damage = player.TakePoisonDamage(state.PoisonDamageFraction);
            ReportHit(null, player, null, player.TrialPosition, player.TrialPosition, Vector2.zero, TrialAttackStyle.DamageTick, damage);
        }
    }

    internal void ReceiveMonsters(ArenaMonsterSnapshot[] state) => view?.ReceiveMonsters(state);

    private void CollectPickups(double now)
    {
        NetworkList<ArenaPickup> pickups = Pickups;
        for (int index = pickups.Count - 1; index >= 0; index--)
        {
            ArenaPickup pickup = pickups[index];
            if (now < pickup.ReadyAt)
                continue;

            NetworkFox closest = null;
            float bestDistance = PickupRadius * PickupRadius;
            foreach (NetworkFox player in players)
            {
                if (!player.ArenaAlive)
                    continue;
                Vector2 position = player.TrialPosition;
                float distance = (position - pickup.Position).sqrMagnitude;
                if (distance >= bestDistance || !ArenaMap.Clear(position, pickup.Position))
                    continue;
                closest = player;
                bestDistance = distance;
            }
            if (closest == null) continue;
            pickups.RemoveAt(index);
            closest.ArenaPickupAudioRpc(pickup.Kind);
            if (pickup.Kind != ArenaPickupKind.Health)
            {
                foreach (var ally in CombatWorld.AlliesInArea(closest, closest.TrialPosition, ArenaSupportRules.PickupRadius))
                    ally.Player?.GrantMonsterBuff(pickup.Kind);
                continue;
            }

            // Full-health players can deny a pack or use it to heal their nearby team.
            CombatWorld.HealArea(closest, closest.TrialPosition, HealthPackTeamRadius, ArenaSupportRules.HealthPackHealAmount);
        }
    }

    private static void ApplyWorkshopBuff(NetworkFox caster, FormCombatWorld.Actor actor, FormMechanic effect)
    {
        if (actor.Player is not NetworkFox player) return;
        var kind = effect.Visual switch
        {
            FormVisual.haste => ArenaPickupKind.MoveSpeed,
            FormVisual.power => ArenaPickupKind.Damage,
            FormVisual.quick => ArenaPickupKind.AttackSpeed,
            _ => ArenaPickupKind.None
        };
        player.GrantTimedArenaBuff(kind, caster.CombatId, effect);
        if (player == caster) player.ArenaPickupAudioRpc(kind);
    }

    private void SpawnWave(int wave)
    {
        int count = Mathf.Min(3 + wave / 2, MonsterLimit - monsters.Count);
        for (int index = 0; index < count; index++)
        for (int attempt = 0; attempt < 48; attempt++)
        {
            Vector2 point = new(UnityEngine.Random.Range(ArenaMap.Field.xMin + 1f, ArenaMap.Field.xMax - 1f),
                UnityEngine.Random.Range(ArenaMap.Field.yMin + 1f, ArenaMap.Field.yMax - 1f));
            if (!ArenaMap.CanStand(point, ArenaMap.MonsterRadius) || !SpawnSeparated(point))
                continue;
            ArenaPickupKind reward = nextMonsterSlot % MonstersPerSpecialReward == MonstersPerSpecialReward - 1
                ? SpecialMonsterRewards[nextMonsterSlot / MonstersPerSpecialReward] : ArenaPickupKind.None;
            nextMonsterSlot = (nextMonsterSlot + 1) % (SpecialMonsterRewards.Length * MonstersPerSpecialReward);
            monsters.Add(new Monster { Id = ++nextMonsterId, Position = point, Destination = point, Reward = reward });
            break;
        }
        nextPath = 0;
    }

    private bool SpawnSeparated(Vector2 point)
    {
        foreach (NetworkFox player in players)
            if (player.ArenaAlive && (player.TrialPosition - point).sqrMagnitude < 16f)
                return false;
        foreach (Monster monster in monsters)
            if ((monster.Position - point).sqrMagnitude < 1.44f)
                return false;
        return true;
    }

    private void AdvanceMonsters(double now, int wave)
    {
        bool replan = now >= nextPath;
        if (replan)
        {
            paths.Refresh();
            nextPath = now + .20;
        }
        float speed = Mathf.Min(.9f + Mathf.Max(0, wave - 1) * .38f, 6.8f);
        float damage = Mathf.Min(7f + Mathf.Max(0, wave - 1) * 2.5f, 35f);
        foreach (Monster monster in monsters)
        {
            if (now < monster.HoldUntil)
                continue;
            if (monster.PushTime > 0f)
            {
                float previous = monster.PushTime;
                monster.PushTime = Mathf.Max(0f, previous - Time.fixedDeltaTime);
                monster.Position += monster.Push * (previous * previous - monster.PushTime * monster.PushTime);
                continue;
            }
            if (replan)
            {
                monster.Target = NearestPlayer(monster.Position);
                if (now < monster.ForcedOrderUntil)
                    monster.Destination = paths.NextStep(monster.Position, monster.ForcedOrderTarget);
                else if (monster.Target != null)
                    monster.Destination = paths.NextStep(monster.Position, monster.Target.TrialPosition);
            }
            NetworkFox player = monster.Target;
            bool forcedMove = now < monster.ForcedOrderUntil;
            if (!forcedMove && (player == null || !player.ArenaAlive))
                continue;
            if (player != null && player.ArenaAlive)
            {
                Vector2 delta = player.TrialPosition - monster.Position;
                if (delta.sqrMagnitude <= MonsterTouch * MonsterTouch && ArenaMap.Clear(monster.Position, player.TrialPosition))
                {
                    if (now >= monster.NextBite)
                    {
                        monster.NextBite = now + MonsterBiteInterval;
                        Vector2 direction = delta.normalized;
                        Vector2 target = player.TrialPosition;
                        float applied = player.TakeArenaDamage(damage, direction, .18f);
                        ReportHit(null, player, null, target, target, direction, TrialAttackStyle.BlueSlash, applied);
                    }
                    continue;
                }
            }
            float factor = CombatWorld.Movement(FormCombatWorld.Monster(monster.Id), 0, monster.Position, ArenaMap.MonsterRadius);
            Vector2 motion = Vector2.MoveTowards(monster.Position, monster.Destination, speed * factor * Time.fixedDeltaTime) - monster.Position;
            if (motion.sqrMagnitude > .000001f)
            {
                Vector2 direction = motion.normalized;
                float distance = ArenaMap.Travel(monster.Position, direction, motion.magnitude, ArenaMap.MonsterRadius);
                monster.Position += direction * distance;
            }
        }
    }

    private NetworkFox NearestPlayer(Vector2 position)
    {
        NetworkFox nearest = null;
        float best = float.PositiveInfinity;
        foreach (NetworkFox player in players)
        {
            if (!player.ArenaAlive)
                continue;
            if (Round.GameMode == ArenaGameMode.BossRaid && player.ArenaTeam != 1)
                continue;
            float distance = (player.TrialPosition - position).sqrMagnitude;
            if (distance < best)
            {
                nearest = player;
                best = distance;
            }
        }
        return nearest;
    }

    private List<FormCombatWorld.Actor> LiveCombatActors()
    {
        var actors = new List<FormCombatWorld.Actor>(players.Count + monsters.Count);
        foreach (NetworkFox player in players)
            if (player.ArenaAlive)
                actors.Add(new FormCombatWorld.Actor(player.CombatId, player.ArenaTeam,
                    player.TrialPosition, ArenaMap.PlayerRadius, player.ArenaInvulnerable, player, player.ArenaHealth, player.ArenaMaxHealth));
        foreach (Monster monster in monsters)
            actors.Add(new FormCombatWorld.Actor(FormCombatWorld.Monster(monster.Id), 0,
                monster.Position, ArenaMap.MonsterRadius, health: monster.Health,
                maxHealth: monster.MaxHealth > 0f ? monster.MaxHealth : MonsterHealth));
        return actors;
    }

    private void MoveFormActor(FormCombatWorld.Actor actor, Vector2 destination)
    {
        if (actor.Player != null)
        {
            actor.Player.MoveByWorkshop(destination);
            return;
        }
        Monster monster = monsters.Find(item => FormCombatWorld.Monster(item.Id) == actor.Id);
        if (monster == null) return;
        monster.Position = monster.Destination = destination;
        monster.Push = Vector2.zero;
        monster.PushTime = 0;
    }

    private (Transform Follow, NetworkFox Player) FindVisualActor(ulong id)
    {
        foreach (NetworkFox player in players)
            if (player.CombatId == id)
                return (player.ArenaAlive ? player.transform : null, player);
        return id > uint.MaxValue && id != FormCombatWorld.NoActor
            ? (view.MonsterAnchor((uint)id), null) : (null, null);
    }

    internal void ShowFormVisual(FormVfxEvent evt, double serverTime)
    {
        if (evt.Channel == 3)
            view.StopFormShot(evt.Id);
        if (!Playing && evt.Channel != 1 && evt.Channel != 3
            && !(Round.Phase == ArenaPhase.Results && evt.Kind == FormVisual.blast))
            return;
        // Late cosmetic packets must enter the same time domain as existing effects.
        if (Round.Phase == ArenaPhase.Results && evt.Channel == 0)
            evt.Started = VisualTime(evt.Started);
        serverTime = VisualTime(serverTime);
        if (evt.Kind == FormVisual.trap && evt.Channel == 0)
        {
            NetworkFox viewer = NetworkManager.Singleton?.LocalClient?.PlayerObject?.GetComponent<NetworkFox>();
            bool friendly = viewer != null && evt.IsFriendlyTrap(viewer.CombatId, viewer.ArenaTeam);
            formEffects.Show(evt, serverTime, friendlyTrap: friendly);
        }
        else if (evt.Channel == 2)
        {
            var owner = FindVisualActor(evt.Owner).Player;
            FormAttack skill = owner?.CurrentFormId == evt.Form.ToString() ? owner.EquippedCombat?.VisualAttack(true) : null;
            formEffects.Show(evt, serverTime, evt.Speed, skill?.enabled != true, skill?.ProjectileTint);
        }
        else
            formEffects.Show(evt, serverTime);
    }

    internal void ClearFormVisuals()
    {
        formEffects.Clear(finishExplosions: true);
        view.ClearFormShots();
    }

    internal bool HasLocalBomb(NetworkFox local)
    {
        if (local == null || !local.ArenaAlive) return false;
        if (carrier != null && carrier.IsServer) return CombatWorld != null && CombatWorld.HasBomb(local.CombatId);
        return formEffects != null && formEffects.HasActiveBomb(local.CombatId, local.ArenaTime);
    }

    internal bool CanLocalPassBomb(NetworkFox local)
    {
        if (local == null || !local.ArenaAlive) return false;
        if (carrier != null && carrier.IsServer) return CombatWorld != null && CombatWorld.CanPassBomb(local.CombatId);
        double now = local.ArenaTime;
        if (formEffects == null || !formEffects.TryGetActiveBomb(local.CombatId, now, out float radius)) return false;
        Vector2 origin = local.TrialPosition;
        float playerReach = radius + ArenaMap.PlayerRadius;
        float playerReachSq = playerReach * playerReach;
        foreach (NetworkFox other in players)
        {
            if (other == local || !other.ArenaAlive || other.ArenaInvulnerable) continue;
            if (formEffects.HasActiveBomb(other.CombatId, now)) continue;
            Vector2 pos = other.TrialPosition;
            if ((pos - origin).sqrMagnitude <= playerReachSq && ArenaMap.Clear(origin, pos))
                return true;
        }
        return view != null && view.HasPassableMonster(origin, radius, formEffects, now);
    }

    private bool ApplyFormDamage(NetworkFox owner, FormCombatWorld.Actor actor, Vector2 at, Vector2 direction,
        float amount, float push, bool direct, uint shot, bool damageTick)
    {
        if (!Playing)
            return false;
        NetworkFox victim = players.Find(p => p.CombatId == actor.Id);
        Monster monster = victim == null ? monsters.Find(m => FormCombatWorld.Monster(m.Id) == actor.Id) : null;
        if (victim != null ? !victim.ArenaAlive || victim.ArenaInvulnerable : monster == null)
            return false;
        float applied = victim != null
            ? victim.TakeArenaDamage(amount, direction, push, direct, true)
            : DamageMonster(monster, amount, direction, push);
        if (applied > 0f)
            ReportHit(owner, victim, monster, at, actor.Position, direction,
                damageTick ? TrialAttackStyle.DamageTick : shot != 0 || !direct ? TrialAttackStyle.Shot : TrialAttackStyle.BlueSlash,
                applied, shot);
        return victim != null ? victim.ArenaAlive : monster.Health > 0f;
    }

    private void ApplyBloodPact(FormCombatWorld.Actor actor, float fraction)
    {
        if (!Playing || actor.Player is not NetworkFox player) return;
        float lost = player.TakeBloodPactDamage(fraction);
        if (lost > 0f)
            ReportHit(player, player, null, actor.Position, actor.Position, Vector2.zero,
                TrialAttackStyle.DamageTick, lost, 0);
    }

    internal void Fire(NetworkFox owner, FormAttack attack, byte facing, Vector2 origin, Vector2 direction)
    {
        if (!Playing || !owner.ArenaAlive || !ArenaMap.CanStand(origin, attack.radius)
            || !ArenaMap.Clear(owner.TrialPosition, origin))
            return;
        float distance = ArenaMap.Travel(origin, direction, attack.limitedRange ? attack.distance : ArenaMap.Field.size.magnitude, attack.radius);
        if (distance <= .001f)
            return;
        var shot = new Projectile { Id = ++nextShotId, Owner = owner, Position = origin, Direction = direction,
            Remaining = distance, Skill = attack };
        shots.Add(shot);
        owner.ArenaAttackEffectRpc(owner.CurrentArenaForm, true, facing, shot.Id, origin, direction, distance / attack.speed);
    }

    private void AdvanceShots()
    {
        for (int index = 0; index < shots.Count;)
        {
            Projectile shot = shots[index];
            if (shot.Owner == null || !shot.Owner.IsSpawned)
            {
                shots.RemoveAt(index);
                continue;
            }
            float step = Mathf.Min(shot.Remaining, shot.Skill.speed * Time.fixedDeltaTime);
            if (HitWithProjectile(shot, step))
            {
                shots.RemoveAt(index);
                continue;
            }
            shot.Position += shot.Direction * step;
            shot.Remaining -= step;
            if (shot.Remaining <= .001f)
                shots.RemoveAt(index);
            else
                index++;
        }
    }

    private bool HitWithProjectile(Projectile shot, float step)
    {
        contacts.Clear();
        foreach (NetworkFox player in players)
        {
            if (!IsOpponent(shot.Owner, player) || shot.PlayersHit.Contains(player) || player.ArenaInvulnerable)
                continue;
            if (FormCombatGeometry.TryBulletContact(player.TrialPosition - shot.Position, shot.Direction, step,
                ArenaMap.PlayerRadius + shot.Skill.radius, out float distance)
                && ArenaMap.Clear(shot.Position, player.TrialPosition))
                contacts.Add(new Contact { Player = player, Distance = distance });
        }
        foreach (Monster monster in monsters)
        {
            if (!shot.MonstersHit.Contains(monster.Id) && FormCombatGeometry.TryBulletContact(monster.Position - shot.Position,
                shot.Direction, step, ArenaMap.MonsterRadius + shot.Skill.radius, out float distance)
                && ArenaMap.Clear(shot.Position, monster.Position))
                contacts.Add(new Contact { Monster = monster, Distance = distance });
        }
        contacts.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));
        foreach (Contact contact in contacts)
        {
            Vector2 point = shot.Position + shot.Direction * contact.Distance;
            Vector2 target;
            float damage;
            if (contact.Player != null)
            {
                shot.PlayersHit.Add(contact.Player);
                target = contact.Player.TrialPosition;
                damage = contact.Player.TakeArenaDamage(shot.Skill.damage, shot.Direction, shot.Skill.knockback,
                    damageMultiplier: shot.Owner.ArenaDamageMultiplier * CombatWorld.Power(shot.Owner.CombatId),
                    attackerTeam: shot.Owner.ArenaTeam);
            }
            else
            {
                shot.MonstersHit.Add(contact.Monster.Id);
                target = contact.Monster.Position;
                float adjusted = CombatWorld.AdjustDamage(FormCombatWorld.Monster(contact.Monster.Id), shot.Skill.damage, true,
                    shot.Owner.ArenaDamageMultiplier * CombatWorld.Power(shot.Owner.CombatId), shot.Owner.ArenaTeam);
                damage = DamageMonster(contact.Monster, adjusted, shot.Direction, shot.Skill.knockback);
            }
            ReportHit(shot.Owner, contact.Player, contact.Monster, point, target, shot.Direction,
                TrialAttackStyle.Shot, damage, shot.Id, !shot.Skill.pierce);
            if (!shot.Skill.pierce)
                return true;
        }
        return false;
    }

    internal bool Melee(NetworkFox owner, FormAttack skill, Vector2 origin, Vector2 direction, float reach)
    {
        bool hit = false;
        if (!ArenaMap.Clear(owner.TrialPosition, origin))
            return false;
        TrialAttackStyle style = skill == FormCombat.OriginalFox.melee ? TrialAttackStyle.FoxClaw : TrialAttackStyle.BlueSlash;
        foreach (NetworkFox player in players)
        {
            if (!IsOpponent(owner, player) || player.ArenaInvulnerable
                || !MeleeContact(origin, direction, skill, reach, player.TrialPosition, ArenaMap.PlayerRadius))
                continue;
            Vector2 point = player.TrialPosition;
            float damage = player.TakeArenaDamage(skill.damage, direction, skill.knockback,
                damageMultiplier: owner.ArenaDamageMultiplier * CombatWorld.Power(owner.CombatId),
                attackerTeam: owner.ArenaTeam);
            ReportHit(owner, player, null, point, point, direction, style, damage);
            hit |= damage > 0f;
        }
        for (int index = monsters.Count - 1; index >= 0; index--)
        {
            Monster monster = monsters[index];
            if (!MeleeContact(origin, direction, skill, reach, monster.Position, ArenaMap.MonsterRadius))
                continue;
            Vector2 point = monster.Position;
            float adjusted = CombatWorld.AdjustDamage(FormCombatWorld.Monster(monster.Id), skill.damage, true,
                owner.ArenaDamageMultiplier * CombatWorld.Power(owner.CombatId), owner.ArenaTeam);
            float damage = DamageMonster(monster, adjusted, direction, skill.knockback);
            ReportHit(owner, null, monster, point, point, direction, style, damage);
            hit |= damage > 0f;
        }
        return hit;
    }

    private static bool IsOpponent(NetworkFox owner, NetworkFox other)
        => other.ArenaAlive && other.ArenaTeam != owner.ArenaTeam;

    private static bool MeleeContact(Vector2 origin, Vector2 direction, FormAttack skill, float reach, Vector2 target, float radius)
        => FormCombatGeometry.HitsFormMelee(target - origin, direction, skill, reach, radius) && ArenaMap.Clear(origin, target);

    private float DamageMonster(Monster monster, float damage, Vector2 direction, float push)
    {
        float applied = Mathf.Min(monster.Health, damage);
        monster.Health -= applied;
        if (monster.Health <= 0f)
        {
            if (monsters.Remove(monster) && monster.Reward != ArenaPickupKind.None
                && !(raidForbidHealthDrops && monster.Reward == ArenaPickupKind.Health))
                Pickups.Add(new ArenaPickup { Position = monster.Position, ReadyAt = carrier.ArenaTime + PickupDropDelay,
                    Kind = monster.Reward });
        }
        else if (push > 0f)
        {
            const float duration = .18f;
            float distance = ArenaMap.Travel(monster.Position, direction, push, ArenaMap.MonsterRadius);
            monster.PushTime = duration;
            monster.Push = direction * (distance / (duration * duration));
        }
        return applied;
    }

    private void ReportHit(NetworkFox attacker, NetworkFox victim, Monster monster, Vector2 point, Vector2 target,
        Vector2 direction, TrialAttackStyle style, float damage, uint shot = 0, bool stop = false)
    {
        if (damage <= 0f)
            return;
        if (Round.GameMode == ArenaGameMode.BossRaid)
            RecordRaidHitStats(attacker, victim, monster, damage);
        if (victim != null && victim.ArenaAlive)
            CombatWorld.NotifyDamaged(victim, victim.CombatId, victim.TrialPosition, victim.ArenaHealth, victim.ArenaMaxHealth,
                attacker != victim && style != TrialAttackStyle.DamageTick);
        if (style != TrialAttackStyle.DamageTick)
        {
            attacker?.StopForTrialHit(DirectHitStop);
            victim?.StopForTrialHit(DirectHitStop);
            if (monster != null)
                monster.HoldUntil = carrier.ArenaTime + DirectHitStop;
        }
        carrier.ArenaImpactRpc(new ArenaImpact
        {
            Point = point, Target = target, Direction = direction, Style = style, Shot = shot, StopShot = stop,
            Damage = damage, Attacker = attacker != null ? attacker.CombatId : ulong.MaxValue,
            Victim = victim != null ? victim.CombatId : ulong.MaxValue, Monster = monster?.Id ?? 0,
            MonsterReward = monster?.Reward ?? ArenaPickupKind.None,
            Lethal = monster != null ? monster.Health <= 0f : !victim.ArenaAlive
        });
    }

    internal void ShowAttack(FoxAnimator attacker, FormAttack skill, bool ranged, byte facing, uint id,
        Vector2 origin, Vector2 direction, float duration)
        => view?.ShowAttack(attacker, skill, ranged, facing, id, origin, direction, duration);

    internal void ShowImpact(ArenaImpact hit, ulong localClient) => view?.ShowImpact(hit, localClient);

    internal void ShowTrialDamage(Vector2 position, float amount) => view?.ShowDamage(position, amount, 1.52f, wholeNumber: false);

    internal void ShowHeal(NetworkFox player, float amount) => view?.ShowHeal(player, amount);

    internal void ShowDodgeAfterimages(NetworkFox player, Vector2 start, Vector2 end)
        => view?.ShowDodgeAfterimages(player, start, end);

    internal float ClipBlinkAgainstMonsters(Vector2 origin, Vector2 heading, float limit, float moverRadius)
        => view != null ? view.ClipBlinkAgainstMonsters(origin, heading, limit, moverRadius) : limit;
}
