using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Pure-logic rules, pricing, scaling, tiering, and timeouts for 1vN Boss Raid mode.
/// Kept completely free of Unity.Netcode dependencies so AIService/combat_sim can compile and test it directly.
/// </summary>
internal static class RaidRules
{
    internal const byte DefaultMaxRounds = 6;
    internal const byte MinRounds = 1;
    internal const byte MaxRoundsLimit = 12;
    // Default Hero Blessing rounds: 1, 2, 4, 6
    internal const ushort DefaultBlessingMask = (1 << 0) | (1 << 1) | (1 << 3) | (1 << 5);

    internal const int MaxHeroes = 8;
    internal const int RaidMonsterLimit = 30;
    internal const byte BossManaMeditateBonus = 2;

    // P0-1 timeouts
    internal const ushort DefaultPrepTimeoutSeconds = 90;
    internal const double BossIdleAutoCastSeconds = 15d;
    internal const double CombatAutoCastHardSeconds = 150d;
    internal const double CombatHardTimeoutSeconds = 240d;

    // P1-1 Boss Incarnation
    internal const float BossIncarnationScale = 1.6f;

    // P1-2 Hero Revive & Rescue
    internal const float RoundReviveHpFraction = 0.35f;
    internal const float RescueRange = 1.5f;
    internal const double RescueDurationSeconds = 5.0d;
    internal const float RescueHpFraction = 0.30f;

    // P1-5 Calamity telegraph
    internal const float CalamityTelegraphSeconds = 0.8f;

    // P2-1 Battlefield mana
    internal const double BattlefieldManaIntervalSeconds = 10d;
    internal const byte BattlefieldManaCap = 3;

    internal static readonly ushort[] PrepTimeoutPresets = { 60, 90, 180, 0 };

    internal static readonly string[] CalamityFields = { "pulse", "moving", "wave", "pull", "ground", "blast" };
    internal static readonly string[] CalamityStatuses =
    {
        "chill", "freeze", "burn", "poison", "slow", "conductive", "oiled",
        "blind", "fear", "silence", "tether", "contagion", "none"
    };
    internal static readonly string[] CurseStatuses =
    {
        "cripple", "slow", "silence", "blind", "fear", "freeze", "chill", "tether",
        "poison", "burn", "bomb", "vulnerable", "soul_link", "stasis", "contagion",
        "conductive", "oiled", "none"
    };

    private static readonly HashSet<string> HeavyCalamityStatuses = new(StringComparer.Ordinal)
    {
        "freeze", "silence", "tether", "fear", "contagion"
    };
    private static readonly HashSet<string> MidCalamityStatuses = new(StringComparer.Ordinal)
    {
        "burn", "poison", "chill", "conductive", "oiled", "blind"
    };
    private static readonly HashSet<string> HeavyCurseStatuses = new(StringComparer.Ordinal)
    {
        "freeze", "silence", "tether", "fear", "bomb", "soul_link", "stasis", "contagion"
    };

    internal static int ClampHeroCount(int heroCount) => Math.Clamp(heroCount, 1, MaxHeroes);

    internal static byte BossManaGainPerRound(int heroCount)
    {
        int n = ClampHeroCount(heroCount);
        return (byte)(4 + (n - 1) / 2);
    }

    internal static byte BossManaCap(int heroCount)
    {
        int n = ClampHeroCount(heroCount);
        return (byte)Math.Min(20, 12 + 2 * (n - 1));
    }

    internal static int WhiteboxWaveCount(int heroCount, int currentMonsters, int monsterLimit = RaidMonsterLimit)
    {
        int n = ClampHeroCount(heroCount);
        return Math.Max(0, Math.Min(3 * n, monsterLimit - currentMonsters));
    }

    internal static int MinionSpawnCount(bool elite, int heroCount)
    {
        int n = ClampHeroCount(heroCount);
        return elite ? 1 : Math.Min(n, 4);
    }

    internal static float MinionHealthMultiplier(int heroCount)
    {
        int n = ClampHeroCount(heroCount);
        return n > 4 ? 1f + 0.15f * (n - 4) : 1f;
    }

    internal static int SummonPointLimit(bool elite, int heroCount)
    {
        int n = ClampHeroCount(heroCount);
        return elite ? Math.Min(600, 360 + 60 * n) : 130;
    }

    internal static float BossIncarnationHealth(int heroCount)
    {
        int n = ClampHeroCount(heroCount);
        return 600f + 350f * n;
    }

    internal static bool IsBlessingRound(byte round, ushort mask)
        => round >= 1 && round <= MaxRoundsLimit && ((mask >> (round - 1)) & 1) != 0;

    internal static int BlessingsUpToRound(byte round, ushort mask)
    {
        int count = 0;
        int limit = Math.Clamp((int)round, 1, MaxRoundsLimit);
        for (int r = 1; r <= limit; r++)
            if (((mask >> (r - 1)) & 1) != 0) count++;
        return count;
    }

    internal static (int BudgetLimit, string[] AllowedBindings, bool AllowPassive, int TierIndex) HeroTierForRound(byte round, ushort mask)
    {
        int tier = Math.Max(1, BlessingsUpToRound(round, mask));
        return tier switch
        {
            <= 1 => (115, new[] { "left_tap" }, false, 1),
            2 => (160, new[] { "left_tap", "right_tap" }, false, 2),
            3 => (215, new[] { "left_tap", "right_tap", "left_hold" }, true, 3),
            _ => (275, new[] { "left_tap", "right_tap", "left_hold", "right_hold" }, true, 4)
        };
    }

    /// <summary>
    /// Slot indices match WorkshopDesign: 0=left_tap, 1=left_hold, 2=right_tap, 3=right_hold.
    /// </summary>
    internal static byte AllowedSlotMask(string[] allowedBindings)
    {
        byte mask = 0;
        if (allowedBindings == null) return 1;
        for (int i = 0; i < allowedBindings.Length; i++)
        {
            switch (allowedBindings[i])
            {
                case "left_tap": mask |= 1 << 0; break;
                case "left_hold": mask |= 1 << 1; break;
                case "right_tap": mask |= 1 << 2; break;
                case "right_hold": mask |= 1 << 3; break;
            }
        }
        return mask;
    }

    internal static string NormalizeCalamityField(string fieldKind)
    {
        string fk = (fieldKind ?? string.Empty).Trim().ToLowerInvariant();
        for (int i = 0; i < CalamityFields.Length; i++)
            if (CalamityFields[i] == fk) return fk;
        return "pulse";
    }

    internal static string NormalizeCalamityStatus(string statusKind)
    {
        string sk = (statusKind ?? string.Empty).Trim().ToLowerInvariant();
        for (int i = 0; i < CalamityStatuses.Length; i++)
            if (CalamityStatuses[i] == sk) return sk;
        return "none";
    }

    internal static string NormalizeCurseStatus(string statusKind, bool allowNone)
    {
        string sk = (statusKind ?? string.Empty).Trim().ToLowerInvariant();
        for (int i = 0; i < CurseStatuses.Length; i++)
        {
            if (CurseStatuses[i] == sk)
            {
                if (!allowNone && sk == "none") return "slow";
                return sk;
            }
        }
        return allowNone ? "none" : "slow";
    }

    internal static void ClampCalamityParameters(
        ref string fieldKind,
        ref string statusKind,
        ref int durationRounds,
        ref int castsPerRound,
        ref float interval,
        ref float radius,
        ref float damage)
    {
        fieldKind = NormalizeCalamityField(fieldKind);
        statusKind = NormalizeCalamityStatus(statusKind);
        durationRounds = Math.Clamp(durationRounds > 0 ? durationRounds : 2, 1, 3);
        castsPerRound = Math.Clamp(castsPerRound > 0 ? castsPerRound : 3, 1, 6);
        interval = Mathf.Clamp(interval > 0f ? interval : 2.8f, 1.6f, 4.5f);
        radius = Mathf.Clamp(radius > 0f ? radius : 2.6f, 1.5f, 5.0f);
        damage = Mathf.Clamp(damage > 0f ? damage : 20f, 8f, 36f);
    }

    internal static int PriceCalamity(
        string fieldKind,
        string statusKind,
        int durationRounds,
        int castsPerRound,
        float radius,
        float damage)
    {
        float dummyInterval = 2.8f;
        ClampCalamityParameters(ref fieldKind, ref statusKind, ref durationRounds, ref castsPerRound, ref dummyInterval, ref radius, ref damage);

        double score = 0.7;
        score += Math.Max(0.0, (damage - 12.0) / 14.0) * 1.4;
        score += Math.Max(0.0, (radius - 1.8) / 1.6) * 1.1;
        score += Math.Max(0, castsPerRound - 1) * 0.55;
        score += Math.Max(0, durationRounds - 1) * 1.15;
        if (fieldKind is "pull" or "moving")
            score += 0.55;
        else if (fieldKind is "blast" or "wave")
            score += 0.35;

        if (HeavyCalamityStatuses.Contains(statusKind))
            score += 1.35;
        else if (MidCalamityStatuses.Contains(statusKind))
            score += 0.65;
        else if (statusKind == "slow")
            score += 0.30;

        return Math.Clamp((int)Math.Round(score, MidpointRounding.ToEven), 2, 10);
    }

    internal static int PriceCurse(
        string primary,
        string secondary,
        float duration,
        bool forbidHealth,
        bool bloodTax)
    {
        string p = NormalizeCurseStatus(primary, allowNone: false);
        string s = NormalizeCurseStatus(secondary, allowNone: true);
        if (s == p) s = "none";
        double dur = Math.Clamp(duration > 0f ? duration : 6f, 1.5, 14.0);

        double cost = 2.0;
        cost += HeavyCurseStatuses.Contains(p) ? 2.0 : 0.8;
        if (s != "none")
            cost += HeavyCurseStatuses.Contains(s) ? 1.6 : 0.9;
        if (forbidHealth)
            cost += 1.2;
        if (bloodTax)
            cost += 2.6;
        if (dur >= 8.0 && HeavyCurseStatuses.Contains(p))
            cost += 0.8;

        return Math.Clamp((int)Math.Round(cost, MidpointRounding.ToEven), 2, 8);
    }

    internal static int PriceSummon(bool elite, float spentPoints)
    {
        if (elite)
            return spentPoints <= 340f ? 7 : 8;
        return spentPoints <= 105f ? 3 : 4;
    }

    internal static byte CursePresetCost(byte curseKind) => curseKind switch
    {
        1 => 2, // GravityMire
        2 => 3, // CorruptAntiHeal
        3 => 4, // JealousBomb
        4 => 6, // WitchBloodTax
        5 => 5, // StasisOrLink
        _ => 99
    };

    internal static ushort NextPrepTimeoutPreset(ushort current)
    {
        for (int i = 0; i < PrepTimeoutPresets.Length; i++)
            if (PrepTimeoutPresets[i] == current)
                return PrepTimeoutPresets[(i + 1) % PrepTimeoutPresets.Length];
        return DefaultPrepTimeoutSeconds;
    }
}
