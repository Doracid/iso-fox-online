using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Networking;

internal enum BossCalamityKind : byte
{
    CustomAi = 5
}

internal enum BossCurseKind : byte
{
    GravityMire = 1,     // Cost 2: cripple + 25% slow (12s)
    CorruptAntiHeal = 2, // Cost 3: anti-heal poison + forbid health pack drops
    JealousBomb = 3,     // Cost 4: bomb on min(N, 2) heroes
    WitchBloodTax = 4,   // Cost 6: bloodpact (7% HP per cast) whole round
    StasisOrLink = 5     // Cost 5: stasis 3s or soul_link 2 heroes
}

internal struct BossTacticalSlot : INetworkSerializable
{
    public int Id;
    public byte Kind; // 0 = Summon, 1 = Calamity
    public FixedString64Bytes Name;
    public byte Remaining;
    public float Radius;
    public double CooldownUntil;
    public bool IsMoving;

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref Id);
        serializer.SerializeValue(ref Kind);
        serializer.SerializeValue(ref Name);
        serializer.SerializeValue(ref Remaining);
        serializer.SerializeValue(ref Radius);
        serializer.SerializeValue(ref CooldownUntil);
        serializer.SerializeValue(ref IsMoving);
    }
}

internal struct BossQueuedItem : INetworkSerializable
{
    public int Id;
    public byte Kind; // 0 = Summon, 1 = Calamity, 2 = Curse
    public FixedString64Bytes Name;
    public byte ManaCost;
    public bool CanCancel;

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref Id);
        serializer.SerializeValue(ref Kind);
        serializer.SerializeValue(ref Name);
        serializer.SerializeValue(ref ManaCost);
        serializer.SerializeValue(ref CanCancel);
    }
}

internal struct RaidDownedMarker : INetworkSerializable
{
    public ulong ClientId;
    public Vector2 Position;
    public float Progress; // 0..1
    public bool AlreadyRescued;

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref ClientId);
        serializer.SerializeValue(ref Position);
        serializer.SerializeValue(ref Progress);
        serializer.SerializeValue(ref AlreadyRescued);
    }
}

internal struct RaidTelegraphMarker : INetworkSerializable
{
    public Vector2 Position;
    public Vector2 Direction;
    public float Radius;
    public float Duration;
    public bool IsMoving;
    public FixedString64Bytes Label;

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref Position);
        serializer.SerializeValue(ref Direction);
        serializer.SerializeValue(ref Radius);
        serializer.SerializeValue(ref Duration);
        serializer.SerializeValue(ref IsMoving);
        serializer.SerializeValue(ref Label);
    }
}

internal struct RaidReportEntry : INetworkSerializable
{
    public FixedString64Bytes Name;
    public bool IsBoss;
    public bool IsMvp;
    public float DamageDealt;
    public float DamageTaken;
    public ushort Rescues;
    public ushort Deaths;
    public ushort SpellHits;
    public ushort SummonKills;

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref Name);
        serializer.SerializeValue(ref IsBoss);
        serializer.SerializeValue(ref IsMvp);
        serializer.SerializeValue(ref DamageDealt);
        serializer.SerializeValue(ref DamageTaken);
        serializer.SerializeValue(ref Rescues);
        serializer.SerializeValue(ref Deaths);
        serializer.SerializeValue(ref SpellHits);
        serializer.SerializeValue(ref SummonKills);
    }
}

internal sealed partial class MatchArena
{
    internal const byte DefaultRaidMaxRounds = RaidRules.DefaultMaxRounds;
    internal const byte MinRaidRounds = RaidRules.MinRounds;
    internal const byte MaxRaidRoundsLimit = RaidRules.MaxRoundsLimit;
    internal const ushort DefaultRaidBlessingMask = RaidRules.DefaultBlessingMask;

    internal const byte BossManaMeditateBonus = RaidRules.BossManaMeditateBonus;

    private static readonly string[] AiHeroEvolvePrompts =
    {
        "冲刺寒冰重斩，附带霜寒与护盾",
        "圣光治愈脉冲，为队友恢复生命并提供净化",
        "高速穿透火焰飞弹，附带灼烧与爆破",
        "重装旋风嘲讽斩击，附带荆棘反伤与定身",
        "暗影突袭毒刃，附带中毒与减速"
    };

    [Serializable]
    private sealed class AiHeroEvolveReply
    {
        public string status;
        public WorkshopDesign workshop_design;
    }

    [Serializable]
    private sealed class AiBossPlanSpell
    {
        public string spell_type;
        public string spell_name;
        public int mana_cost;
        public bool whitebox_wave;
        public bool elite;
        public string monster_title;
        public string tint_hex;
        public float body_scale;
        public string spawn_bark;
        public WorkshopDesign workshop_design;
        public CustomCalamitySpec calamity;
        public CustomCurseSpec curse;
    }

    [Serializable]
    private sealed class AiBossPlanReply
    {
        public string status;
        public AiBossPlanSpell[] spells;
    }

    private sealed class DownedHeroState
    {
        public NetworkFox Hero;
        public ulong CombatId;
        public Vector2 Position;
        public double RescueElapsed;
        public NetworkFox Rescuer;
        public float RescuerHpSnapshot;
        public bool RescuedThisRound;
    }

    private sealed class RaidStatRecord
    {
        public string Name;
        public bool IsBoss;
        public float DamageDealt;
        public float DamageTaken;
        public ushort Rescues;
        public ushort Deaths;
        public ushort SpellHits;
        public ushort SummonKills;
    }

    private static byte[] cachedStarterHeroPng;
    private static byte[] cachedDefaultBossPng;

    private readonly HashSet<ulong> raidReadyClients = new();
    private readonly HashSet<ulong> raidRewardPickedClients = new();
    private readonly HashSet<ulong> raidHeroCcShieldClients = new();
    private readonly Dictionary<ulong, DownedHeroState> downedHeroes = new();
    private readonly Dictionary<ulong, RaidStatRecord> raidStats = new();
    private readonly List<AiBossPlanSpell> aiBossPlannedSpells = new();

    private NetworkFox raidBossPlayer;
    private NetworkFox raidAiBossIncarnation;
    private byte raidCurrentRound;
    private byte raidMaxRounds = DefaultRaidMaxRounds;
    private ushort raidBlessingMask = DefaultRaidBlessingMask;
    private byte raidBossMana;
    private byte raidBossSpentThisPrep;
    private byte raidHeroCount;
    private byte raidBossBattleMana;
    private bool raidBossMeditatedLastRound;
    private bool raidForbidHealthDrops;
    private bool raidBloodTaxActive;
    private bool raidBossAutoCast;
    private bool raidBossIncarnationEnabled;
    private bool raidBossIncarnatedThisRound;
    private bool raidBossRewardPicked;
    private float raidBossMinionHpBonus;
    private float raidBossCalamityRadiusBonus;
    private byte[] raidBossIncarnationPng;
    private string raidBossIncarnationTitle;
    private string raidBossIncarnationTint;
    private string raidBossIncarnationBark;
    private int nextBossSlotId;
    private int raidPrepToken;
    private bool aiBossPlanReady;
    private double raidPlayStartedAt;
    private double raidLastSpellAt;
    private double raidBossLastActionAt;
    private double nextBattleManaAt;
    private double nextDownedSyncAt;

    private NetworkFox BossSource => raidBossPlayer != null ? raidBossPlayer : carrier;
    private byte CurrentBossManaCap => RaidRules.BossManaCap(raidHeroCount);

    internal static bool IsBlessingRound(byte round, ushort mask) => RaidRules.IsBlessingRound(round, mask);
    internal static int BlessingsUpToRound(byte round, ushort mask) => RaidRules.BlessingsUpToRound(round, mask);
    internal static (int BudgetLimit, string[] AllowedBindings, bool AllowPassive, int TierIndex) HeroTierForRound(byte round, ushort mask)
        => RaidRules.HeroTierForRound(round, mask);
    internal static byte CurseCost(BossCurseKind kind) => RaidRules.CursePresetCost((byte)kind);

    private void ClearBossRaid()
    {
        raidPrepToken++;
        activeCalamities.Clear();
        pendingCalamities.Clear();
        queuedSummons.Clear();
        queuedCurses.Clear();
        queuedCustomCurses.Clear();
        raidReadyClients.Clear();
        raidRewardPickedClients.Clear();
        raidHeroCcShieldClients.Clear();
        downedHeroes.Clear();
        raidStats.Clear();
        aiBossPlannedSpells.Clear();
        raidBossPlayer = null;
        raidAiBossIncarnation = null;
        raidCurrentRound = 0;
        raidMaxRounds = DefaultRaidMaxRounds;
        raidBlessingMask = DefaultRaidBlessingMask;
        raidBossMana = 0;
        raidBossSpentThisPrep = 0;
        raidHeroCount = 0;
        raidBossBattleMana = 0;
        raidBossMeditatedLastRound = false;
        raidForbidHealthDrops = false;
        raidBloodTaxActive = false;
        raidBossAutoCast = false;
        raidBossIncarnationEnabled = false;
        raidBossIncarnatedThisRound = false;
        raidBossRewardPicked = false;
        raidBossMinionHpBonus = 0f;
        raidBossCalamityRadiusBonus = 0f;
        raidBossIncarnationPng = null;
        raidBossIncarnationTitle = null;
        raidBossIncarnationTint = null;
        raidBossIncarnationBark = null;
        nextBossSlotId = 0;
        aiBossPlanReady = false;
        raidPlayStartedAt = 0d;
        raidLastSpellAt = 0d;
        raidBossLastActionAt = 0d;
        nextBattleManaAt = 0d;
        nextDownedSyncAt = 0d;
    }

    internal bool IsBossPlayer(NetworkFox player)
        => player != null && Round.GameMode == ArenaGameMode.BossRaid
        && Round.BossClientId != ulong.MaxValue && player.OwnerClientId == Round.BossClientId && !player.IsAiPlayer;

    internal bool IsClientRaidReady(ulong clientId) => raidReadyClients.Contains(clientId);

    private void StartBossRaid(double now)
    {
        ClearFight();
        raidMaxRounds = RaidMaxRoundsConfig;
        raidBlessingMask = RaidBlessingMaskConfig;
        raidBossIncarnationEnabled = RaidBossIncarnationConfig;

        ulong preferredBoss = carrier != null ? carrier.RoomBossClientId : ulong.MaxValue;
        var humans = new List<NetworkFox>();
        foreach (NetworkFox p in players)
            if (p != null && p.IsSpawned && !p.IsAiPlayer)
            {
                humans.Add(p);
                p.SaveRaidEntryForm();
            }

        raidBossPlayer = null;
        if (preferredBoss != ulong.MaxValue)
            raidBossPlayer = humans.Find(p => p.OwnerClientId == preferredBoss);
        else if (humans.Count >= 2)
            raidBossPlayer = humans[UnityEngine.Random.Range(0, humans.Count)];

        var heroes = new List<NetworkFox>();
        foreach (NetworkFox p in humans)
            if (p != raidBossPlayer) heroes.Add(p);

        // P2-5: AI Hero auto-fill (0 = auto-spawn 1 when 0 human heroes; 1..3 = ensure at least that many total heroes)
        byte aiHeroConfig = RaidAiHeroCountConfig;
        int desiredMinHeroes = aiHeroConfig > 0 ? Mathf.Clamp(aiHeroConfig, 1, 3) : (heroes.Count == 0 ? 1 : 0);
        int botsToSpawn = Mathf.Max(0, desiredMinHeroes - heroes.Count);
        botsToSpawn = Mathf.Min(botsToSpawn, Math.Max(0, RaidRules.MaxHeroes - heroes.Count));
        if (botsToSpawn > 0 && carrier != null)
        {
            byte[] starterPng = GetRaidStarterHeroPng();
            for (int i = 0; i < botsToSpawn; i++)
            {
                Vector2 pt = FindStandableNear(ArenaMap.Spawn(1, heroes.Count), ArenaMap.PlayerRadius);
                var instance = Instantiate(carrier.NetworkManager.NetworkConfig.PlayerPrefab, (Vector3)pt, Quaternion.identity);
                NetworkFox heroBot = instance.GetComponent<NetworkFox>();
                instance.GetComponent<NetworkObject>().Spawn();
                if (starterPng != null)
                    heroBot.EquipAiForm(starterPng);
                heroes.Add(heroBot);
            }
        }

        // Clamp hero count to RaidRules.MaxHeroes (P1-3)
        int heroIdx = 0;
        var (r1Limit, r1Bindings, r1AllowPassive, _) = RaidRules.HeroTierForRound(1, raidBlessingMask);
        byte r1SlotMask = RaidRules.AllowedSlotMask(r1Bindings);
        byte[] compliantStarterPng = GetRaidStarterHeroPng();

        foreach (NetworkFox hero in heroes)
        {
            if (heroIdx >= RaidRules.MaxHeroes) break;
            // P0-3: Enforce Round-1 hero tier on entry (non-compliant heroes are switched to compliant starter form)
            if (!IsCombatCompliant(hero.EquippedCombat, r1Limit, r1SlotMask, r1AllowPassive) && compliantStarterPng != null)
            {
                hero.InstallForm(compliantStarterPng, new FixedString128Bytes(FormAtlas.Hash(compliantStarterPng)), animate: false);
                if (!hero.IsAiPlayer)
                    hero.HeroEvolveFeedbackRpc(false, new FixedString128Bytes("已为你换上初始形态，请在赐福期向魔女祈愿"));
            }
            Vector2 spawn = FindStandableNear(ArenaMap.Spawn(1, heroIdx), ArenaMap.PlayerRadius);
            hero.EnterArena(1, spawn);
            EnsureRaidStat(hero.CombatId, hero.IsAiPlayer ? $"AI勇者#{heroIdx + 1}" : hero.ArenaDisplayName, isBoss: false);
            heroIdx++;
        }
        raidHeroCount = (byte)RaidRules.ClampHeroCount(heroIdx);

        if (raidBossPlayer != null)
        {
            raidBossPlayer.EnterArena(2, ArenaMap.Center, isRaidBoss: true);
            EnsureRaidStat(raidBossPlayer.CombatId, raidBossPlayer.ArenaDisplayName, isBoss: true);
        }
        else
        {
            EnsureRaidStat(0, "深渊意志 (AI)", isBoss: true);
        }

        raidCurrentRound = 1;
        raidBossMana = 0;
        raidBossMeditatedLastRound = false;
        bool firstBlessing = RaidRules.IsBlessingRound(1, raidBlessingMask);
        EnterRaidPrep(now, firstBlessing
            ? $"魔王讨伐开始（共 {raidMaxRounds} 轮）！双方构筑完提示词并点击「准备就绪」后开战。"
            : $"魔王讨伐开始（共 {raidMaxRounds} 轮）！等待双方准备就绪后开战。");
    }

    private int CountExpectedHumanReady()
    {
        int expected = 0;
        foreach (NetworkFox p in players)
            if (p != null && p.IsSpawned && !p.IsAiPlayer && p.InMatchArena && (p.ArenaAlive || IsBossPlayer(p)))
                expected++;
        return expected;
    }

    private void EnterRaidPrep(double now, string announcement)
    {
        raidPrepToken++;
        shots.Clear();
        CombatWorld.ClearRaidRoundEffects();
        queuedSummons.Clear();
        queuedCurses.Clear();
        queuedCustomCurses.Clear();
        pendingCalamities.Clear();
        downedHeroes.Clear();
        raidReadyClients.Clear();
        raidRewardPickedClients.Clear();
        raidHeroCcShieldClients.Clear();
        aiBossPlannedSpells.Clear();
        aiBossPlanReady = false;

        raidBossSpentThisPrep = 0;
        raidBossBattleMana = 0;
        raidForbidHealthDrops = false;
        raidBloodTaxActive = false;
        raidBossAutoCast = false;
        raidBossIncarnatedThisRound = false;
        raidBossRewardPicked = false;
        raidBossMinionHpBonus = 0f;
        raidBossCalamityRadiusBonus = 0f;

        // Clear ready/reward flags & reset per-round damage multiplier
        foreach (NetworkFox p in players)
        {
            if (p == null || !p.IsSpawned || !p.InMatchArena) continue;
            p.SetRaidReadyFlag(false);
            p.SetRaidRewardPickedFlag(false);
            if (p.ArenaTeam == 1) p.SetRaidDamageMultiplier(1f);
        }

        // P1-2: Revive downed heroes between rounds at 35% HP; grant Boss +1 bonus mana per revived hero
        int revivedCount = 0;
        if (raidCurrentRound > 1)
        {
            int spawnIdx = 0;
            foreach (NetworkFox p in players)
            {
                if (p == null || !p.IsSpawned || !p.InMatchArena || p.ArenaTeam != 1) continue;
                if (!p.ArenaAlive)
                {
                    Vector2 spawn = FindStandableNear(ArenaMap.Spawn(1, spawnIdx), ArenaMap.PlayerRadius);
                    p.ReviveInArena(spawn, RaidRules.RoundReviveHpFraction, invulnerableSeconds: 0.5f);
                    revivedCount++;
                }
                spawnIdx++;
            }
        }

        byte manaCap = CurrentBossManaCap;
        int gain = RaidRules.BossManaGainPerRound(raidHeroCount)
            + (raidBossMeditatedLastRound ? RaidRules.BossManaMeditateBonus : 0)
            + revivedCount;
        raidBossMana = (byte)Mathf.Min(manaCap, raidBossMana + gain);

        if (revivedCount > 0)
            announcement = $"{announcement}（{revivedCount} 名阵亡勇者以35%血量复活，魔王额外+{revivedCount}蓝）";

        bool blessing = RaidRules.IsBlessingRound(raidCurrentRound, raidBlessingMask);
        bool rewardsActive = raidCurrentRound >= 2;
        int expectedReady = CountExpectedHumanReady();
        ushort prepTimeout = RaidPrepTimeoutConfig;
        double until = prepTimeout > 0 ? now + prepTimeout : 0d;

        var state = new ArenaRound
        {
            GameMode = ArenaGameMode.BossRaid,
            Phase = ArenaPhase.RaidPrep,
            Until = until,
            RaidRound = raidCurrentRound,
            RaidMaxRounds = raidMaxRounds,
            RaidBlessingMask = raidBlessingMask,
            BossMana = raidBossMana,
            BossManaMax = manaCap,
            HeroCount = raidHeroCount,
            RaidPendingSpells = 0,
            RaidReadyCount = 0,
            RaidExpectedReadyCount = (byte)Mathf.Clamp(expectedReady, 0, 255),
            BlessingRound = blessing,
            BossMeditating = false,
            BossIncarnationEnabled = raidBossIncarnationEnabled,
            BossIncarnated = false,
            RewardSelectionActive = rewardsActive,
            BossBattleMana = 0,
            BossBattleManaMax = RaidRules.BattlefieldManaCap,
            BossClientId = raidBossPlayer != null ? raidBossPlayer.OwnerClientId : ulong.MaxValue,
            RaidAnnouncement = new FixedString128Bytes(announcement ?? ""),
            Blue = CountAliveHeroes(),
            Orange = 0
        };
        Publish(state);
        SyncBossTacticalSlots();
        SyncBossQueuedItems();
        if (carrier != null)
            carrier.SyncRaidDownedMarkersRpc(Array.Empty<RaidDownedMarker>());

        // P2-4: Kick off async AI Boss planner if AI Boss is active (non-blocking!)
        if (raidBossPlayer == null)
            StartCoroutine(RequestAiBossPlanAsync(raidPrepToken));

        // P2-5: Kick off async AI Hero evolution on Blessing rounds (non-blocking!)
        if (blessing)
            StartCoroutine(RequestAiHeroesEvolveAsync(raidPrepToken));
    }

    private void UpdateRaidPrep(double now)
    {
        if (Round.GameMode != ArenaGameMode.BossRaid) return;
        CheckRaidBossDisconnect(now, inPlaying: false);

        if (CountAliveHeroes() == 0)
        {
            ArenaRound st = Round;
            FinishBossRaid(now, ref st, winner: 2, "勇者全员已离线或阵亡，魔王获胜！");
            Publish(st);
            return;
        }

        // Refresh expected human ready count in case a player disconnected during prep
        int expected = CountExpectedHumanReady();
        if (expected != Round.RaidExpectedReadyCount)
        {
            var st = Round;
            st.RaidExpectedReadyCount = (byte)Mathf.Clamp(expected, 0, 255);
            st.RaidReadyCount = (byte)Mathf.Clamp(raidReadyClients.Count, 0, 255);
            Publish(st);
        }

        // P0-1: Prep soft timeout
        bool timedOut = Round.Until > 0d && now >= Round.Until;
        if (AllRaidParticipantsReady() || timedOut)
        {
            if (timedOut)
            {
                foreach (NetworkFox p in players)
                    if (p != null && p.IsSpawned && !p.IsAiPlayer && p.InMatchArena && (p.ArenaAlive || IsBossPlayer(p)))
                    {
                        raidReadyClients.Add(p.OwnerClientId);
                        p.SetRaidReadyFlag(true);
                    }
            }
            BeginRaidCombatRound(now, timedOut);
        }
    }

    private bool AllRaidParticipantsReady()
    {
        int expected = CountExpectedHumanReady();
        return expected > 0 && raidReadyClients.Count >= expected;
    }

    private void BeginRaidCombatRound(double now, bool timedOut = false)
    {
        raidPrepToken++; // Invalidate any in-flight prep AI HTTP coroutines

        // AI-hosted Boss decision (use async plan if arrived, otherwise deterministic fallback)
        if (raidBossPlayer == null)
            RunAiBossPrepDecision();

        bool isFinalIncarnation = raidBossIncarnationEnabled && raidCurrentRound >= raidMaxRounds;
        bool meditated = raidBossSpentThisPrep == 0 && activeCalamities.Count == 0 && !isFinalIncarnation;
        raidBossMeditatedLastRound = raidBossSpentThisPrep == 0;
        bool manualBoss = raidBossPlayer != null && !raidBossAutoCast;

        // P1-1: Final round Boss Incarnation
        raidBossIncarnatedThisRound = false;
        raidAiBossIncarnation = null;
        if (isFinalIncarnation)
        {
            byte[] bossPng = raidBossIncarnationPng ?? GetRaidDefaultBossPng();
            float bossHp = RaidRules.BossIncarnationHealth(raidHeroCount);
            Vector2 bossSpawn = FindStandableNear(ArenaMap.Spawn(2, 0), ArenaMap.PlayerRadius);
            string bossTitle = !string.IsNullOrWhiteSpace(raidBossIncarnationTitle) ? raidBossIncarnationTitle : "深渊魔王真身";
            string bossTint = !string.IsNullOrWhiteSpace(raidBossIncarnationTint) ? raidBossIncarnationTint : "#A855F7";
            string bossBark = !string.IsNullOrWhiteSpace(raidBossIncarnationBark) ? raidBossIncarnationBark : "最终轮！直面深渊魔王真身吧！";

            if (raidBossPlayer != null)
            {
                raidBossPlayer.IncarnateBossInArena(bossSpawn, bossHp, bossPng, bossTitle, bossTint, bossBark);
                raidBossIncarnatedThisRound = true;
            }
            else if (carrier != null)
            {
                // AI Boss also incarnates as a huge final Boss entity!
                var instance = Instantiate(carrier.NetworkManager.NetworkConfig.PlayerPrefab, (Vector3)bossSpawn, Quaternion.identity);
                NetworkFox aiBoss = instance.GetComponent<NetworkFox>();
                instance.GetComponent<NetworkObject>().Spawn();
                if (bossPng != null) aiBoss.EquipAiForm(bossPng);
                float baseHp = aiBoss.EquippedCombat?.MaxHealth ?? FullHealth;
                aiBoss.EnterArena(2, bossSpawn, isRaidBoss: false, healthMultiplier: bossHp / Mathf.Max(1f, baseHp));
                aiBoss.ApplyRaidSummonVisualsRpc(
                    new FixedString64Bytes(bossTitle),
                    new FixedString32Bytes(bossTint),
                    RaidRules.BossIncarnationScale,
                    new FixedString128Bytes(bossBark));
                raidAiBossIncarnation = aiBoss;
                raidBossIncarnatedThisRound = true;
            }
        }

        string notice = raidBossIncarnatedThisRound
            ? $"最终轮决战！魔王真身降临战场——击杀魔王真身即可获胜！"
            : raidBossSpentThisPrep == 0
                ? (timedOut ? "战备超时，魔王转入冥想蓄魔！消灭残余魔物并撑过法术即可进入下一轮！"
                            : "魔王正在积蓄深渊法力……消灭残余魔物并撑过法术即可进入下一轮！")
                : manualBoss
                    ? $"第 {raidCurrentRound} / {raidMaxRounds} 轮交战开始！魔王可在上帝视角点击战场部署小怪与天灾。"
                    : $"第 {raidCurrentRound} / {raidMaxRounds} 轮交战开始！消灭所有敌人并等待法术释放完毕。";

        // P2-3: Apply Hero CC-Shield reward at start of combat
        foreach (NetworkFox h in players)
        {
            if (h == null || !h.IsSpawned || !h.ArenaAlive || h.ArenaTeam != 1) continue;
            if (raidHeroCcShieldClients.Contains(h.CombatId))
            {
                CombatWorld.ApplyExternalStatus(h, h.CombatId, h.TrialPosition,
                    new FormMechanic { kind = "shield", trigger = "release", target = "self", strength = 60f, duration = 60f });
            }
        }

        if (meditated)
        {
            SpawnRaidWhiteboxMinions(raidHeroCount);
        }
        else
        {
            ExecuteQueuedBossCurses(now);
            if (!manualBoss)
                ExecuteQueuedBossSummons();
        }

        foreach (ActiveBossCalamity cal in activeCalamities)
        {
            cal.RemainingCastsThisRound = Mathf.Clamp(cal.CastsPerRound, 1, 6);
            cal.NextTick = manualBoss ? now : now + 1.0d;
        }

        raidPlayStartedAt = now;
        raidLastSpellAt = now;
        raidBossLastActionAt = now;
        raidBossBattleMana = 0;
        nextBattleManaAt = now + RaidRules.BattlefieldManaIntervalSeconds;
        nextDownedSyncAt = now;
        nextPath = nextSnapshot = now;

        int enemies = CountActiveRaidEnemies();
        int pendingSpells = CountPendingBossSpells();

        var state = Round;
        state.Phase = ArenaPhase.Playing;
        state.Until = now + RaidRules.CombatHardTimeoutSeconds;
        state.BossMana = raidBossMana;
        state.BossManaMax = CurrentBossManaCap;
        state.BossMeditating = raidBossSpentThisPrep == 0;
        state.BossIncarnationEnabled = raidBossIncarnationEnabled;
        state.BossIncarnated = raidBossIncarnatedThisRound;
        state.RewardSelectionActive = false;
        state.BossBattleMana = 0;
        state.BossBattleManaMax = RaidRules.BattlefieldManaCap;
        state.RaidAnnouncement = new FixedString128Bytes(notice);
        state.Blue = CountAliveHeroes();
        state.Orange = (byte)Mathf.Clamp(enemies, 0, 255);
        state.RaidPendingSpells = (byte)Mathf.Clamp(pendingSpells, 0, 255);
        state.PoisonStartedAt = 0d;
        Publish(state);
        SyncBossTacticalSlots();
        SyncBossQueuedItems();
    }

    private void CheckRaidBossDisconnect(double now, bool inPlaying)
    {
        if (Round.BossClientId != ulong.MaxValue && raidBossPlayer == null)
        {
            raidBossPlayer = null;
            var st = Round;
            st.BossClientId = ulong.MaxValue;
            st.RaidAnnouncement = new FixedString128Bytes("魔王已离线，由深渊意志（AI）接管");
            if (inPlaying)
            {
                raidBossAutoCast = true;
                if (queuedSummons.Count > 0) ExecuteQueuedBossSummons();
            }
            Publish(st);
        }
    }

    private int CountPendingBossSpells()
        => CountPendingCalamityCasts() + pendingCalamities.Count + queuedSummons.Count + CombatWorld.ActiveRaidSpellCount();

    private void FixedUpdateBossRaid(double now, ref ArenaRound state)
    {
        // P0-4: Boss disconnect takeover
        if (state.BossClientId != ulong.MaxValue && raidBossPlayer == null)
        {
            raidBossPlayer = null;
            raidBossAutoCast = true;
            state.BossClientId = ulong.MaxValue;
            state.RaidAnnouncement = new FixedString128Bytes("魔王已离线，由深渊意志（AI）接管");
            if (queuedSummons.Count > 0) ExecuteQueuedBossSummons();
        }

        // P0-1: Boss idle auto-cast safety (15s idle with pending spells, or 150s combat hard auto-cast)
        if (raidBossPlayer != null && !raidBossAutoCast)
        {
            bool hasPendingDeploy = queuedSummons.Count > 0 || CountPendingCalamityCasts() > 0;
            bool idleTimeout = hasPendingDeploy && now - raidBossLastActionAt >= RaidRules.BossIdleAutoCastSeconds;
            bool combatHardAuto = now - raidPlayStartedAt >= RaidRules.CombatAutoCastHardSeconds;
            if (idleTimeout || combatHardAuto)
            {
                raidBossAutoCast = true;
                state.RaidAnnouncement = new FixedString128Bytes("魔王迟疑过久，深渊自动降下法术！");
                SyncBossTacticalSlots();
            }
        }

        // P2-1: Battlefield mana regeneration during Playing (+1 every 10s, cap 3)
        if (now >= nextBattleManaAt)
        {
            nextBattleManaAt = now + RaidRules.BattlefieldManaIntervalSeconds;
            if (raidBossBattleMana < RaidRules.BattlefieldManaCap)
            {
                raidBossBattleMana++;
                state.BossBattleMana = raidBossBattleMana;
            }
        }

        if (raidBossPlayer == null || raidBossAutoCast)
        {
            if (queuedSummons.Count > 0)
            {
                ExecuteQueuedBossSummons();
                SyncBossTacticalSlots();
            }
            AdvanceBossCalamities(now);
        }

        // P1-5: Resolve telegraphed calamities when their 0.8s warning expires
        AdvancePendingCalamities(now);

        AdvanceMonsters(now, raidCurrentRound);
        CollectPickups(now);
        AdvancePoison(now, state);

        // P1-2: Track downed heroes & teammate rescue progress
        AdvanceHeroRescues(now);

        byte aliveHeroes = CountAliveHeroes();
        int enemiesRemaining = CountActiveRaidEnemies();
        int pendingSpells = CountPendingBossSpells();
        state.Blue = aliveHeroes;
        state.Orange = (byte)Mathf.Clamp(enemiesRemaining, 0, 255);
        state.RaidPendingSpells = (byte)Mathf.Clamp(pendingSpells, 0, 255);
        state.BossBattleMana = raidBossBattleMana;

        // Boss victory: all N heroes dead.
        if (aliveHeroes == 0)
        {
            FinishBossRaid(now, ref state, winner: 2, "勇者全员阵亡，魔王获胜！");
            return;
        }

        // P1-1: Final round with Boss Incarnation -> ends when Boss Incarnation dies!
        if (raidBossIncarnatedThisRound)
        {
            bool bossAlive = (raidBossPlayer != null && raidBossPlayer.ArenaAlive)
                || (raidAiBossIncarnation != null && raidAiBossIncarnation.ArenaAlive);
            if (!bossAlive)
            {
                FinishBossRaid(now, ref state, winner: 1, "魔王真身已被讨伐！");
                return;
            }
            // P0-1: Combat hard timeout (240s) prevents infinite stall
            if (now - raidPlayStartedAt >= RaidRules.CombatHardTimeoutSeconds)
            {
                ForceClearRoundSpellsAndEntities();
                FinishBossRaid(now, ref state, winner: 1, "交战达到时限，勇者坚持到了最后！");
                return;
            }
            return;
        }

        // P0-1: Combat hard timeout (240s) forces round completion without penalizing heroes
        bool hardTimedOut = now - raidPlayStartedAt >= RaidRules.CombatHardTimeoutSeconds;
        bool roundCleared = hardTimedOut
            || (now - raidPlayStartedAt >= 1.5d && now - raidLastSpellAt >= .8d
                && enemiesRemaining == 0 && pendingSpells == 0);

        if (roundCleared)
        {
            if (hardTimedOut)
                ForceClearRoundSpellsAndEntities();

            if (raidCurrentRound >= raidMaxRounds)
            {
                FinishBossRaid(now, ref state, winner: 1, $"成功撑过 {raidMaxRounds} 轮讨伐，勇者胜利！");
                return;
            }
            // Surviving heroes recover 20% missing HP between rounds.
            foreach (NetworkFox p in players)
            {
                if (p != null && p.ArenaAlive && p.ArenaTeam == 1)
                {
                    float missing = Mathf.Max(0f, p.ArenaMaxHealth - p.ArenaHealth);
                    if (missing > 1f) p.HealInArena(missing * .20f, allowOutsidePlay: true);
                }
            }
            // Tick down multi-round calamities and remove expired ones.
            for (int i = activeCalamities.Count - 1; i >= 0; i--)
            {
                activeCalamities[i].RemainingRounds--;
                if (activeCalamities[i].RemainingRounds <= 0)
                    activeCalamities.RemoveAt(i);
            }
            ForceClearRoundSpellsAndEntities();

            raidCurrentRound++;
            bool nextBlessing = RaidRules.IsBlessingRound(raidCurrentRound, raidBlessingMask);
            EnterRaidPrep(now, nextBlessing
                ? $"第 {raidCurrentRound}/{raidMaxRounds} 轮战备 · 魔女赐福开启！双方准备就绪后开战。"
                : $"第 {raidCurrentRound}/{raidMaxRounds} 轮战备 · 魔王酝酿攻势中，全员就绪后开战。");
            state = Round;
        }
    }

    private void ForceClearRoundSpellsAndEntities()
    {
        queuedSummons.Clear();
        pendingCalamities.Clear();
        for (int i = 0; i < activeCalamities.Count; i++)
            activeCalamities[i].RemainingCastsThisRound = 0;
        monsters.Clear();
        foreach (NetworkFox bot in players.ToArray())
            if (bot != null && bot.IsAiPlayer && bot.ArenaTeam == 2 && bot.IsSpawned)
                bot.NetworkObject.Despawn();
    }

    private void FinishBossRaid(double now, ref ArenaRound state, byte winner, string message)
    {
        state.Phase = ArenaPhase.Results;
        state.Winner = winner;
        state.Until = now + ArenaFinishPresentation.Duration;
        state.RaidAnnouncement = new FixedString128Bytes(message);
        shots.Clear();
        pendingCalamities.Clear();
        downedHeroes.Clear();
        CombatWorld.Reset();
        if (carrier != null)
        {
            carrier.SyncRaidDownedMarkersRpc(Array.Empty<RaidDownedMarker>());
            BroadcastRaidReport(winner, message);
        }
    }

    // --- P1-2: In-combat Teammate Rescue ---

    private void AdvanceHeroRescues(double now)
    {
        // Detect newly downed Team-1 heroes
        foreach (NetworkFox p in players)
        {
            if (p == null || !p.IsSpawned || !p.InMatchArena || p.ArenaTeam != 1) continue;
            if (!p.ArenaAlive)
            {
                if (!downedHeroes.TryGetValue(p.CombatId, out DownedHeroState st))
                {
                    st = new DownedHeroState
                    {
                        Hero = p,
                        CombatId = p.CombatId,
                        Position = p.TrialPosition,
                        RescueElapsed = 0d,
                        RescuedThisRound = false
                    };
                    downedHeroes[p.CombatId] = st;
                    RecordRaidDeath(p);
                }
            }
            else if (downedHeroes.TryGetValue(p.CombatId, out DownedHeroState existing) && existing.Hero != null && existing.Hero.ArenaAlive)
            {
                // Hero is alive again; keep entry only if RescuedThisRound so we enforce max 1 rescue/round
                existing.RescueElapsed = 0d;
                existing.Rescuer = null;
            }
        }

        // Advance rescue timers for currently dead heroes who haven't been rescued this round
        float rangeSq = RaidRules.RescueRange * RaidRules.RescueRange;
        var markers = new List<RaidDownedMarker>();
        foreach (DownedHeroState st in downedHeroes.Values)
        {
            if (st.Hero == null || !st.Hero.IsSpawned || st.Hero.ArenaAlive) continue;

            if (!st.RescuedThisRound)
            {
                NetworkFox candidate = null;
                if (st.Rescuer != null && st.Rescuer.IsSpawned && st.Rescuer.ArenaAlive && st.Rescuer.ArenaTeam == 1
                    && (st.Rescuer.TrialPosition - st.Position).sqrMagnitude <= rangeSq
                    && st.Rescuer.ArenaVelocity.sqrMagnitude <= 0.08f
                    && st.Rescuer.ArenaHealth >= st.RescuerHpSnapshot - 0.1f)
                {
                    candidate = st.Rescuer;
                }
                else
                {
                    st.RescueElapsed = 0d;
                    st.Rescuer = null;
                    foreach (NetworkFox ally in players)
                    {
                        if (ally == null || !ally.IsSpawned || !ally.ArenaAlive || ally.ArenaTeam != 1 || ally == st.Hero)
                            continue;
                        if ((ally.TrialPosition - st.Position).sqrMagnitude <= rangeSq
                            && ally.ArenaVelocity.sqrMagnitude <= 0.08f)
                        {
                            candidate = ally;
                            st.Rescuer = ally;
                            st.RescuerHpSnapshot = ally.ArenaHealth;
                            break;
                        }
                    }
                }

                if (candidate != null)
                {
                    st.RescueElapsed += Time.fixedDeltaTime;
                    st.RescuerHpSnapshot = Mathf.Max(st.RescuerHpSnapshot, candidate.ArenaHealth);
                    if (st.RescueElapsed >= RaidRules.RescueDurationSeconds)
                    {
                        st.RescuedThisRound = true;
                        st.RescueElapsed = 0d;
                        st.Rescuer = null;
                        Vector2 revivePt = FindStandableNear(st.Position, ArenaMap.PlayerRadius);
                        st.Hero.ReviveInArena(revivePt, RaidRules.RescueHpFraction, invulnerableSeconds: 1.5f);
                        EnsureRaidStat(candidate.CombatId, candidate.ArenaDisplayName, isBoss: false).Rescues++;
                        var announcementState = Round;
                        announcementState.RaidAnnouncement = new FixedString128Bytes(
                            $"{candidate.ArenaDisplayName} 成功救起 {st.Hero.ArenaDisplayName}！");
                        Publish(announcementState);
                        continue;
                    }
                }
                else
                {
                    st.RescueElapsed = 0d;
                }
            }

            markers.Add(new RaidDownedMarker
            {
                ClientId = st.Hero.OwnerClientId,
                Position = st.Position,
                Progress = st.RescuedThisRound ? 0f : Mathf.Clamp01((float)(st.RescueElapsed / RaidRules.RescueDurationSeconds)),
                AlreadyRescued = st.RescuedThisRound
            });
        }

        if (now >= nextDownedSyncAt && carrier != null)
        {
            nextDownedSyncAt = now + 0.12d;
            carrier.SyncRaidDownedMarkersRpc(markers.ToArray());
        }
    }

    // --- P2-6: Battle Report & Stats ---

    private RaidStatRecord EnsureRaidStat(ulong combatId, string name, bool isBoss)
    {
        if (!raidStats.TryGetValue(combatId, out RaidStatRecord rec))
        {
            rec = new RaidStatRecord { Name = string.IsNullOrWhiteSpace(name) ? (isBoss ? "魔王" : "勇者") : name, IsBoss = isBoss };
            raidStats[combatId] = rec;
        }
        return rec;
    }

    private RaidStatRecord BossStatRecord()
    {
        ulong id = raidBossPlayer != null ? raidBossPlayer.CombatId : 0;
        string name = raidBossPlayer != null ? raidBossPlayer.ArenaDisplayName : "深渊意志 (AI)";
        return EnsureRaidStat(id, name, isBoss: true);
    }

    private void RecordRaidDeath(NetworkFox hero)
    {
        if (hero == null || hero.ArenaTeam != 1) return;
        EnsureRaidStat(hero.CombatId, hero.IsAiPlayer ? "AI勇者" : hero.ArenaDisplayName, isBoss: false).Deaths++;
    }

    private void RecordRaidHitStats(NetworkFox attacker, NetworkFox victim, Monster monster, float damage)
    {
        if (damage <= 0f) return;
        if (victim != null && victim.ArenaTeam == 1)
        {
            EnsureRaidStat(victim.CombatId, victim.IsAiPlayer ? "AI勇者" : victim.ArenaDisplayName, isBoss: false).DamageTaken += damage;
            bool killedHero = !victim.ArenaAlive;
            if (attacker == null || attacker.IsAiPlayer && attacker.ArenaTeam == 2)
            {
                if (killedHero) BossStatRecord().SummonKills++;
            }
            else if (IsBossPlayer(attacker))
            {
                BossStatRecord().DamageDealt += damage;
                if (killedHero) BossStatRecord().SummonKills++;
            }
        }
        if (attacker != null && attacker.ArenaTeam == 1)
        {
            bool hitEnemy = monster != null || (victim != null && victim.ArenaTeam == 2);
            if (hitEnemy)
                EnsureRaidStat(attacker.CombatId, attacker.IsAiPlayer ? "AI勇者" : attacker.ArenaDisplayName, isBoss: false).DamageDealt += damage;
        }
    }

    private void BroadcastRaidReport(byte winner, string headline)
    {
        var entries = new List<RaidReportEntry>();
        int bestHeroIdx = -1;
        float bestHeroScore = -1f;

        foreach (RaidStatRecord rec in raidStats.Values)
        {
            entries.Add(new RaidReportEntry
            {
                Name = new FixedString64Bytes(rec.Name ?? ""),
                IsBoss = rec.IsBoss,
                IsMvp = false,
                DamageDealt = rec.DamageDealt,
                DamageTaken = rec.DamageTaken,
                Rescues = rec.Rescues,
                Deaths = rec.Deaths,
                SpellHits = rec.SpellHits,
                SummonKills = rec.SummonKills
            });
            if (!rec.IsBoss)
            {
                float score = rec.DamageDealt + rec.Rescues * 250f - rec.Deaths * 60f;
                if (score > bestHeroScore)
                {
                    bestHeroScore = score;
                    bestHeroIdx = entries.Count - 1;
                }
            }
        }

        if (winner == 1 && bestHeroIdx >= 0)
        {
            var mvp = entries[bestHeroIdx];
            mvp.IsMvp = true;
            entries[bestHeroIdx] = mvp;
        }
        else if (winner == 2)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                if (!entries[i].IsBoss) continue;
                var mvp = entries[i];
                mvp.IsMvp = true;
                entries[i] = mvp;
                break;
            }
        }

        carrier.ShowRaidReportRpc(winner, new FixedString128Bytes(headline ?? ""), entries.ToArray());
    }

    // --- P2-2: Hero Ping & P2-3: Between-Round Rewards ---

    internal void TryHeroPing(NetworkFox sender, Vector2 worldPos)
    {
        if (sender == null || !sender.IsSpawned || Round.GameMode != ArenaGameMode.BossRaid || Round.Phase != ArenaPhase.Playing)
            return;
        if (sender.ArenaTeam != 1 || carrier == null) return;
        Rect field = ArenaMap.Field;
        Vector2 clamped = new(
            Mathf.Clamp(worldPos.x, field.xMin + .5f, field.xMax - .5f),
            Mathf.Clamp(worldPos.y, field.yMin + .5f, field.yMax - .5f));
        carrier.ShowHeroPingRpc(clamped, new FixedString64Bytes(sender.ArenaDisplayName));
    }

    internal void TryPickRaidReward(NetworkFox sender, byte choice)
    {
        if (sender == null || !sender.IsSpawned || Round.GameMode != ArenaGameMode.BossRaid || Round.Phase != ArenaPhase.RaidPrep)
            return;
        if (!Round.RewardSelectionActive || choice < 1 || choice > 3) return;

        if (IsBossPlayer(sender))
        {
            if (raidBossRewardPicked) return;
            raidBossRewardPicked = true;
            sender.SetRaidRewardPickedFlag(true);
            switch (choice)
            {
                case 1:
                    raidBossMinionHpBonus += 0.20f;
                    sender.BossCommandFeedbackRpc(true, new FixedString128Bytes("深渊契约生效：本轮所有召唤物与小怪血量 +20%！"));
                    break;
                case 2:
                    raidBossMana = (byte)Mathf.Min(CurrentBossManaCap, raidBossMana + 2);
                    var st = Round;
                    st.BossMana = raidBossMana;
                    Publish(st);
                    sender.BossCommandFeedbackRpc(true, new FixedString128Bytes("深渊契约生效：立即获得 +2 点法力！"));
                    break;
                case 3:
                    raidBossCalamityRadiusBonus += 0.15f;
                    sender.BossCommandFeedbackRpc(true, new FixedString128Bytes("深渊契约生效：本轮所有天灾范围 +15%！"));
                    break;
            }
            return;
        }

        if (sender.ArenaTeam != 1 || !sender.ArenaAlive) return;
        if (!raidRewardPickedClients.Add(sender.CombatId)) return;
        sender.SetRaidRewardPickedFlag(true);
        switch (choice)
        {
            case 1:
                sender.HealInArena(sender.ArenaMaxHealth * 0.40f, allowOutsidePlay: true);
                sender.HeroEvolveFeedbackRpc(true, new FixedString128Bytes("战备补给：已恢复 40% 最大生命值！"));
                break;
            case 2:
                sender.SetRaidDamageMultiplier(1.10f);
                sender.HeroEvolveFeedbackRpc(true, new FixedString128Bytes("战备补给：本轮伤害提升 10%！"));
                break;
            case 3:
                raidHeroCcShieldClients.Add(sender.CombatId);
                sender.HeroEvolveFeedbackRpc(true, new FixedString128Bytes("战备补给：开战时获得 60 护盾并抵挡一次控制！"));
                break;
        }
    }

    // --- P2-4 & P2-5: Async AI Boss Planner & AI Hero Evolution ---

    private IEnumerator RequestAiBossPlanAsync(int token)
    {
        var heroSummaries = new List<string>();
        foreach (NetworkFox p in players)
        {
            if (p == null || !p.IsSpawned || p.ArenaTeam != 1 || !p.ArenaAlive) continue;
            heroSummaries.Add(BossRaidHud.BuildCombatSummary(p.EquippedCombat));
        }

        string personality = RaidAiPersonalityConfig switch { 1 => "control", 2 => "attrition", _ => "berserk" };
        var sb = new StringBuilder();
        sb.Append("{\"hero_summaries\":[");
        for (int i = 0; i < heroSummaries.Count; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append(EscapeRaidJson(heroSummaries[i]));
        }
        sb.Append("],\"boss_mana\":").Append(raidBossMana)
          .Append(",\"hero_count\":").Append(raidHeroCount)
          .Append(",\"round\":").Append(raidCurrentRound)
          .Append(",\"max_rounds\":").Append(raidMaxRounds)
          .Append(",\"personality\":").Append(EscapeRaidJson(personality))
          .Append(",\"balance_tuning\":").Append(EscapeRaidJson(WorkshopBalanceTuning.WireString))
          .Append('}');

        using var req = new UnityWebRequest(NetworkFox.LocalGenerationService + "/v1/raid/boss-plan", "POST");
        req.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(sb.ToString()));
        req.downloadHandler = new DownloadHandlerBuffer();
        req.SetRequestHeader("Content-Type", "application/json; charset=utf-8");
        req.timeout = 8;

        yield return req.SendWebRequest();
        if (token != raidPrepToken || Round.Phase != ArenaPhase.RaidPrep || raidBossPlayer != null)
            yield break;
        if (req.result != UnityWebRequest.Result.Success)
            yield break;

        try
        {
            AiBossPlanReply reply = JsonUtility.FromJson<AiBossPlanReply>(req.downloadHandler.text);
            if (reply?.spells != null && reply.spells.Length > 0)
            {
                aiBossPlannedSpells.Clear();
                aiBossPlannedSpells.AddRange(reply.spells);
                aiBossPlanReady = true;
            }
        }
        catch { }
    }

    private IEnumerator RequestAiHeroesEvolveAsync(int token)
    {
        var aiHeroes = new List<NetworkFox>();
        foreach (NetworkFox p in players)
            if (p != null && p.IsSpawned && p.IsAiPlayer && p.ArenaTeam == 1 && p.ArenaAlive)
                aiHeroes.Add(p);
        if (aiHeroes.Count == 0) yield break;

        var (limit, bindings, allowPassive, tierIndex) = RaidRules.HeroTierForRound(raidCurrentRound, raidBlessingMask);
        string mode = tierIndex <= 1 ? "initial" : "unlock_slot";

        foreach (NetworkFox bot in aiHeroes)
        {
            if (token != raidPrepToken || Round.Phase != ArenaPhase.RaidPrep) yield break;
            if (bot == null || !bot.IsSpawned || !bot.ArenaAlive) continue;

            string prompt = AiHeroEvolvePrompts[UnityEngine.Random.Range(0, AiHeroEvolvePrompts.Length)];
            string currentJson = bot.EquippedCombat?.workshop != null ? JsonUtility.ToJson(bot.EquippedCombat.workshop) : "null";
            var sb = new StringBuilder();
            sb.Append("{\"prompt\":").Append(EscapeRaidJson(prompt))
              .Append(",\"mode\":").Append(EscapeRaidJson(mode))
              .Append(",\"current_design\":").Append(currentJson)
              .Append(",\"allowed_bindings\":[");
            for (int i = 0; i < bindings.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(EscapeRaidJson(bindings[i]));
            }
            sb.Append("],\"allow_passive\":").Append(allowPassive ? "true" : "false")
              .Append(",\"skill_point_limit\":").Append(limit)
              .Append(",\"balance_tuning\":").Append(EscapeRaidJson(WorkshopBalanceTuning.WireString))
              .Append('}');

            using var req = new UnityWebRequest(NetworkFox.LocalGenerationService + "/v1/raid/hero-evolve", "POST");
            req.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(sb.ToString()));
            req.downloadHandler = new DownloadHandlerBuffer();
            req.SetRequestHeader("Content-Type", "application/json; charset=utf-8");
            req.timeout = 8;

            yield return req.SendWebRequest();
            if (token != raidPrepToken || Round.Phase != ArenaPhase.RaidPrep) yield break;
            if (req.result != UnityWebRequest.Result.Success || bot == null || !bot.IsSpawned) continue;

            try
            {
                AiHeroEvolveReply reply = JsonUtility.FromJson<AiHeroEvolveReply>(req.downloadHandler.text);
                if (reply?.workshop_design != null)
                {
                    reply.workshop_design.UpgradeDraft();
                    byte[] png = WorkshopAtlas.Make(reply.workshop_design, art: null);
                    TryHeroInstallEvolvedForm(bot, png);
                }
            }
            catch { }
        }
    }

    private void RunAiBossPrepDecision()
    {
        // Prefer async /v1/raid/boss-plan result when available
        if (aiBossPlanReady && aiBossPlannedSpells.Count > 0)
        {
            bool anyQueued = false;
            foreach (AiBossPlanSpell sp in aiBossPlannedSpells)
            {
                if (sp == null || string.IsNullOrEmpty(sp.spell_type)) continue;
                if (sp.spell_type == "summon")
                {
                    if (sp.whitebox_wave || sp.workshop_design == null || sp.workshop_design.nodes == null || sp.workshop_design.nodes.Count == 0)
                    {
                        anyQueued |= TryBossQueueWhiteboxWave(null);
                    }
                    else
                    {
                        try
                        {
                            sp.workshop_design.UpgradeDraft();
                            byte[] png = WorkshopAtlas.Make(sp.workshop_design, art: null);
                            anyQueued |= TryBossQueueAiSummon(null, sp.elite, png,
                                sp.monster_title ?? sp.spell_name ?? "深渊魔仆",
                                sp.tint_hex ?? (sp.elite ? "#8B5CF6" : "#EF4444"),
                                sp.body_scale > .2f ? sp.body_scale : (sp.elite ? 1.45f : 1f),
                                sp.spawn_bark ?? "",
                                (byte)Mathf.Clamp(sp.mana_cost, 0, 10));
                        }
                        catch { }
                    }
                }
                else if (sp.spell_type == "curse")
                {
                    CustomCurseSpec c = sp.curse;
                    if (string.IsNullOrWhiteSpace(c.curse_name)) c.curse_name = sp.spell_name ?? "深渊诅咒";
                    c.mana_cost = sp.mana_cost;
                    anyQueued |= TryBossQueueCustomCurse(null, JsonUtility.ToJson(c), null);
                }
                else if (sp.spell_type == "calamity")
                {
                    CustomCalamitySpec cal = sp.calamity;
                    if (string.IsNullOrWhiteSpace(cal.calamity_name)) cal.calamity_name = sp.spell_name ?? "深渊天灾";
                    cal.mana_cost = sp.mana_cost;
                    anyQueued |= TryBossQueueCalamity(null, BossCalamityKind.CustomAi, JsonUtility.ToJson(cal));
                }
            }
            if (anyQueued) return;
        }

        // Deterministic fallback influenced by personality (0=berserk, 1=control, 2=attrition)
        byte personality = RaidAiPersonalityConfig;
        if (personality == 1 && raidBossMana >= 3)
        {
            TryBossQueueCurse(null, raidBossMana >= 5 && raidCurrentRound >= 2 ? BossCurseKind.StasisOrLink : BossCurseKind.GravityMire, null);
            if (raidBossMana >= 2) TryBossQueueWhiteboxWave(null);
            return;
        }
        if (personality == 2 && raidBossMana >= 3)
        {
            TryBossQueueCurse(null, raidBossMana >= 6 && raidCurrentRound >= 3 ? BossCurseKind.WitchBloodTax : BossCurseKind.CorruptAntiHeal, null);
            if (raidBossMana >= 2) TryBossQueueWhiteboxWave(null);
            return;
        }

        if (raidBossMana >= 5 && raidCurrentRound >= 2 && UnityEngine.Random.value < .60f)
        {
            var spec = (raidCurrentRound % 3) switch
            {
                0 => new CustomCalamitySpec
                {
                    calamity_name = "星陨焦土",
                    field_kind = "blast",
                    status_kind = "burn",
                    duration_rounds = 1,
                    casts_per_round = 3,
                    interval = 2.6f,
                    radius = 2.4f,
                    damage = 20f,
                    mana_cost = 4,
                    announcement = "AI魔王释放定制天灾：星陨焦土！"
                },
                1 => new CustomCalamitySpec
                {
                    calamity_name = "寒霜脉冲",
                    field_kind = "pulse",
                    status_kind = "chill",
                    duration_rounds = 1,
                    casts_per_round = 3,
                    interval = 2.5f,
                    radius = 2.8f,
                    damage = 16f,
                    mana_cost = 3,
                    announcement = "AI魔王释放定制天灾：寒霜脉冲！"
                },
                _ => new CustomCalamitySpec
                {
                    calamity_name = "深渊牵引波",
                    field_kind = "pull",
                    status_kind = "conductive",
                    duration_rounds = 1,
                    casts_per_round = 2,
                    interval = 3.0f,
                    radius = 4.0f,
                    damage = 14f,
                    mana_cost = 4,
                    announcement = "AI魔王释放定制天灾：深渊牵引波！"
                }
            };
            TryBossQueueCalamity(null, BossCalamityKind.CustomAi, JsonUtility.ToJson(spec));
            if (raidBossMana >= 2) TryBossQueueWhiteboxWave(null);
        }
        else if (raidBossMana >= 2)
        {
            TryBossQueueWhiteboxWave(null);
            if (raidBossMana >= 2 && UnityEngine.Random.value < .5f)
                TryBossQueueCurse(null, BossCurseKind.GravityMire, null);
        }
    }

    // --- Hero Tier Validation & Default Compliant PNG Builders ---

    private static bool IsCombatCompliant(FormCombat combat, int limit, byte allowedSlotMask, bool allowPassive)
    {
        if (combat == null || combat.version != 4 || combat.workshop == null) return false;
        if (combat.WorkshopCompetitiveIssue(limit) != null) return false;
        if (combat.WorkshopSkills != null)
        {
            for (int i = 0; i < combat.WorkshopSkills.Length && i < 4; i++)
            {
                if (combat.WorkshopSkills[i]?.enabled == true && ((allowedSlotMask >> i) & 1) == 0)
                    return false;
            }
        }
        if (!allowPassive && combat.WorkshopPassives != null && combat.WorkshopPassives.Length > 0)
            return false;
        return true;
    }

    private static byte[] GetRaidStarterHeroPng()
    {
        if (cachedStarterHeroPng != null) return cachedStarterHeroPng;
        try
        {
            var d = new WorkshopDesign
            {
                name = "初阶勇者",
                appearance = "手持铁剑的讨伐勇者",
                health = 180f,
                move = 1.0f,
                dodgeCount = 3,
                dodgeCooldown = 3.0f,
                dodgeConfigured = true,
                rootX = 36f,
                rootY = 180f
            };
            var btn = new WorkshopNode { id = ++d.nextNodeId, kind = 1, type = 0, parent = 0, x = 220f, y = 180f, parameters = WorkshopMove.Defaults(1, 0) };
            var gest = new WorkshopNode { id = ++d.nextNodeId, kind = 2, type = 0, parent = btn.id, x = 400f, y = 180f, parameters = WorkshopMove.Defaults(2, 0) };
            var atkParam = WorkshopMove.Defaults(3, 1);
            atkParam.skillName = "勇者斩击";
            atkParam.damage = 20f;
            atkParam.cooldown = 0.85f;
            atkParam.range = 1.8f;
            atkParam.angle = 100f;
            atkParam.windup = 0.12f;
            atkParam.activeSeconds = 0.10f;
            atkParam.recovery = 0.18f;
            atkParam.knockback = 0.25f;
            var atk = new WorkshopNode { id = ++d.nextNodeId, kind = 3, type = 1, parent = gest.id, x = 600f, y = 180f, parameters = atkParam };
            d.nodes.Add(btn);
            d.nodes.Add(gest);
            d.nodes.Add(atk);
            cachedStarterHeroPng = WorkshopAtlas.Make(d, art: null);
        }
        catch { cachedStarterHeroPng = null; }
        return cachedStarterHeroPng;
    }

    private static byte[] GetRaidDefaultBossPng()
    {
        if (cachedDefaultBossPng != null) return cachedDefaultBossPng;
        try
        {
            WorkshopDesign d = DefaultWorkshopForms.Build("Samurai");
            if (d != null)
            {
                d.name = "深渊魔王真身";
                cachedDefaultBossPng = WorkshopAtlas.Make(d, art: null);
            }
        }
        catch { cachedDefaultBossPng = null; }
        return cachedDefaultBossPng ?? GetRaidStarterHeroPng();
    }

    private static string EscapeRaidJson(string s)
    {
        if (string.IsNullOrEmpty(s)) return "\"\"";
        return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", " ").Replace("\r", " ") + "\"";
    }

    private byte CountAliveHeroes()
    {
        byte count = 0;
        foreach (NetworkFox p in players)
            if (p != null && p.ArenaAlive && p.ArenaTeam == 1) count++;
        return count;
    }

    private int CountActiveRaidEnemies()
    {
        int count = monsters.Count;
        foreach (NetworkFox p in players)
            if (p != null && p.ArenaTeam == 2 && p.ArenaAlive) count++;
        return count;
    }
}
