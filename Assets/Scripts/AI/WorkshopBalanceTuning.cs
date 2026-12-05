using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

/// <summary>
/// Live host-controlled cost multiplier table for every Witch's Cottage module and mechanic.
/// Synced from Host to all room clients via compact sparse wire string (index=value;...).
/// Defaults to 1.00x everywhere so unmodified rooms match baseline pricing bit-for-bit.
/// </summary>
internal static class WorkshopBalanceTuning
{
    internal const float MinMultiplier = 0f;
    internal const float MaxMultiplier = 4f;

    internal readonly struct Entry
    {
        internal readonly int Index;
        internal readonly string Key;
        internal readonly string Label;
        internal readonly int Category;
        internal readonly string CategoryLabel;

        internal Entry(int index, string key, string label, int category, string categoryLabel)
        {
            Index = index;
            Key = key;
            Label = label;
            Category = category;
            CategoryLabel = categoryLabel;
        }
    }

    internal static readonly string[] CategoryNames =
    {
        "全部", "基础", "行动", "输出", "控制", "位移", "区域", "辅助", "契约", "已调"
    };

    // Indices are stable wire IDs for FixedString512Bytes sync.
    internal const int
        // 1: 基础与全局
        BaseHealth = 0,
        BaseMove = 1,
        BaseDodge = 2,
        SlotTax = 3,
        PassiveTax = 4,
        Synergy = 5,
        PactRefundTotal = 6,
        // 2: 行动与弹道
        MeleeDamage = 7,
        MeleeReach = 8,
        MeleeCircle = 9,
        MeleeThrustDiscount = 10,
        ActionDash = 11,
        ActionMulti = 12,
        ActionDelayed = 13,
        ActionParry = 14,
        ActionCharge = 15,
        RangedDamage = 16,
        ProjectileSpeed = 17,
        ProjectileRadius = 18,
        ProjectileBurst = 19,
        ProjectileTracking = 20,
        FlightPierce = 21,
        FlightRicochet = 22,
        FlightSplit = 23,
        FlightReturn = 24,
        FieldAction = 25,
        UtilityAction = 26,
        // 3: 输出效果
        FxPoison = 27,
        FxBurn = 28,
        FxBlast = 29,
        FxMark = 30,
        FxBomb = 31,
        // 4: 控制效果
        FxSlow = 32,
        FxPull = 33,
        FxRoot = 34,
        FxCripple = 35,
        // 5: 位移效果
        FxSelfBlink = 36,
        FxTargetBlink = 37,
        FxSwap = 38,
        FxRecall = 39,
        // 6: 区域效果
        FxGround = 40,
        FxPulse = 41,
        FxMoving = 42,
        FxWave = 43,
        FxTrap = 44,
        // 7: 辅助效果
        FxSelfShield = 45,
        FxAllyShield = 46,
        FxCleanse = 47,
        FxHeal = 48,
        FxHaste = 49,
        FxPower = 50,
        FxQuick = 51,
        FxDrain = 52,
        // 8: 魔女契约单项
        PactBlood = 53,
        PactWhiff = 54,
        PactVulnerable = 55,
        PactFriendlyFire = 56,
        EntryCount = 57;

    internal static readonly Entry[] Entries =
    {
        new(BaseHealth, "base_health", "基础生命消耗", 1, "基础"),
        new(BaseMove, "base_move", "基础移速消耗", 1, "基础"),
        new(BaseDodge, "base_dodge", "基础闪避消耗", 1, "基础"),
        new(SlotTax, "slot_tax", "多技能槽税 (3-4槽)", 1, "基础"),
        new(PassiveTax, "passive_tax", "被动槽/闪避触发税", 1, "基础"),
        new(Synergy, "synergy", "增伤/攻速协同税", 1, "基础"),
        new(PactRefundTotal, "pact_refund", "契约总返点倍率", 1, "基础"),

        new(MeleeDamage, "melee_damage", "近战伤害消耗", 2, "行动"),
        new(MeleeReach, "melee_reach", "近战距离/范围消耗", 2, "行动"),
        new(MeleeCircle, "melee_circle", "近战·圆形判定", 2, "行动"),
        new(MeleeThrustDiscount, "melee_thrust_disc", "近战·直刺折扣力度", 2, "行动"),
        new(ActionDash, "act_dash", "近战·突进冲刺", 2, "行动"),
        new(ActionMulti, "act_multi", "近战·多段连击", 2, "行动"),
        new(ActionDelayed, "act_delayed", "近战·延时爆发", 2, "行动"),
        new(ActionParry, "act_parry", "近战·招架反击", 2, "行动"),
        new(ActionCharge, "act_charge", "近战·蓄力攻击", 2, "行动"),
        new(RangedDamage, "ranged_damage", "远程伤害消耗", 2, "行动"),
        new(ProjectileSpeed, "proj_speed", "远程·高速弹溢价", 2, "行动"),
        new(ProjectileRadius, "proj_radius", "远程·弹体半径", 2, "行动"),
        new(ProjectileBurst, "proj_burst", "远程·连射发数", 2, "行动"),
        new(ProjectileTracking, "proj_tracking", "远程·追踪与转向", 2, "行动"),
        new(FlightPierce, "flt_pierce", "远程·穿透弹道", 2, "行动"),
        new(FlightRicochet, "flt_ricochet", "远程·弹射弹道", 2, "行动"),
        new(FlightSplit, "flt_split", "远程·分裂弹道", 2, "行动"),
        new(FlightReturn, "flt_return", "远程·回旋弹道", 2, "行动"),
        new(FieldAction, "act_field", "区域施法·瞄准框架", 2, "行动"),
        new(UtilityAction, "act_utility", "辅助施法·框架", 2, "行动"),

        new(FxPoison, "fx_poison", "中毒", 3, "输出"),
        new(FxBurn, "fx_burn", "燃烧", 3, "输出"),
        new(FxBlast, "fx_blast", "爆炸", 3, "输出"),
        new(FxMark, "fx_mark", "破盾标记", 3, "输出"),
        new(FxBomb, "fx_bomb", "定时炸弹", 3, "输出"),

        new(FxSlow, "fx_slow", "减速", 4, "控制"),
        new(FxPull, "fx_pull", "牵引", 4, "控制"),
        new(FxRoot, "fx_root", "定身", 4, "控制"),
        new(FxCripple, "fx_cripple", "沉重(封闪避)", 4, "控制"),

        new(FxSelfBlink, "fx_self_blink", "自身瞬移", 5, "位移"),
        new(FxTargetBlink, "fx_target_blink", "命中者瞬移", 5, "位移"),
        new(FxSwap, "fx_swap", "换位", 5, "位移"),
        new(FxRecall, "fx_recall", "时空回溯", 5, "位移"),

        new(FxGround, "fx_ground", "减速地面", 6, "区域"),
        new(FxPulse, "fx_pulse", "脉冲伤害区", 6, "区域"),
        new(FxMoving, "fx_moving", "移动伤害区", 6, "区域"),
        new(FxWave, "fx_wave", "扩散冲击波", 6, "区域"),
        new(FxTrap, "fx_trap", "隐形陷阱", 6, "区域"),

        new(FxSelfShield, "fx_self_shield", "自身护盾", 7, "辅助"),
        new(FxAllyShield, "fx_ally_shield", "队友护盾", 7, "辅助"),
        new(FxCleanse, "fx_cleanse", "净化", 7, "辅助"),
        new(FxHeal, "fx_heal", "治疗", 7, "辅助"),
        new(FxHaste, "fx_haste", "移速增益", 7, "辅助"),
        new(FxPower, "fx_power", "伤害增益", 7, "辅助"),
        new(FxQuick, "fx_quick", "攻速增益", 7, "辅助"),
        new(FxDrain, "fx_drain", "吸血", 7, "辅助"),

        new(PactBlood, "pact_blood", "血祭返点", 8, "契约"),
        new(PactWhiff, "pact_whiff", "空招反噬返点", 8, "契约"),
        new(PactVulnerable, "pact_vuln", "破绽易伤返点", 8, "契约"),
        new(PactFriendlyFire, "pact_ff", "友军误伤返点", 8, "契约")
    };

    private static readonly float[] values = CreateDefaultArray();
    private static readonly Dictionary<string, int> keyToIndex = BuildKeyMap();
    private static string cachedWire = string.Empty;
    private static bool hostLoaded;

    internal static int Version { get; private set; } = 1;
    internal static event Action Changed;

    private static float[] CreateDefaultArray()
    {
        var arr = new float[EntryCount];
        for (int i = 0; i < arr.Length; i++) arr[i] = 1f;
        return arr;
    }

    private static Dictionary<string, int> BuildKeyMap()
    {
        var map = new Dictionary<string, int>(EntryCount, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < Entries.Length; i++)
            map[Entries[i].Key] = Entries[i].Index;
        return map;
    }

    internal static float Get(int index) => (uint)index < (uint)values.Length ? values[index] : 1f;

    internal static double Mult(int index) => (uint)index < (uint)values.Length ? values[index] : 1d;

    internal static double EffectMult(FormMechanic effect)
    {
        if (effect == null) return 1d;
        return effect.Visual switch
        {
            FormVisual.poison => Mult(FxPoison),
            FormVisual.burn => Mult(FxBurn),
            FormVisual.slow => Mult(FxSlow),
            FormVisual.blast => Mult(FxBlast),
            FormVisual.blink => effect.target == "self" ? Mult(FxSelfBlink) : Mult(FxTargetBlink),
            FormVisual.swap => Mult(FxSwap),
            FormVisual.shield => effect.IsAllyShield ? Mult(FxAllyShield) : Mult(FxSelfShield),
            FormVisual.cleanse => Mult(FxCleanse),
            FormVisual.ground => Mult(FxGround),
            FormVisual.pulse => Mult(FxPulse),
            FormVisual.moving => Mult(FxMoving),
            FormVisual.wave => Mult(FxWave),
            FormVisual.trap => Mult(FxTrap),
            FormVisual.pull => Mult(FxPull),
            FormVisual.heal => Mult(FxHeal),
            FormVisual.haste => Mult(FxHaste),
            FormVisual.power => Mult(FxPower),
            FormVisual.quick => Mult(FxQuick),
            FormVisual.root => Mult(FxRoot),
            FormVisual.mark => Mult(FxMark),
            FormVisual.cripple => Mult(FxCripple),
            FormVisual.bomb => Mult(FxBomb),
            FormVisual.drain => Mult(FxDrain),
            FormVisual.recall => Mult(FxRecall),
            _ => 1d
        };
    }

    internal static double PactMult(FormVisual visual) => visual switch
    {
        FormVisual.bloodpact => Mult(PactBlood),
        FormVisual.whiffbacklash => Mult(PactWhiff),
        FormVisual.vulnerable => Mult(PactVulnerable),
        FormVisual.friendlyfire => Mult(PactFriendlyFire),
        _ => 1d
    };

    internal static int ModifiedCount
    {
        get
        {
            int n = 0;
            for (int i = 0; i < values.Length; i++)
                if (Mathf.Abs(values[i] - 1f) > .004f) n++;
            return n;
        }
    }

    internal static bool IsModified(int index)
        => (uint)index < (uint)values.Length && Mathf.Abs(values[index] - 1f) > .004f;

    internal static float ClampValue(float raw)
        => Mathf.Round(Mathf.Clamp(float.IsFinite(raw) ? raw : 1f, MinMultiplier, MaxMultiplier) * 100f) / 100f;

    internal static bool Set(int index, float rawValue)
    {
        if ((uint)index >= (uint)values.Length) return false;
        float clamped = ClampValue(rawValue);
        if (Mathf.Abs(values[index] - clamped) < .001f) return false;
        values[index] = clamped;
        cachedWire = BuildWireString();
        BumpVersion();
        return true;
    }

    internal static bool ResetAll()
    {
        bool any = false;
        for (int i = 0; i < values.Length; i++)
        {
            if (Mathf.Abs(values[i] - 1f) > .001f)
            {
                values[i] = 1f;
                any = true;
            }
        }
        if (!any) return false;
        cachedWire = string.Empty;
        BumpVersion();
        return true;
    }

    internal static string WireString => cachedWire;

    private static string BuildWireString()
    {
        var sb = new StringBuilder(128);
        for (int i = 0; i < values.Length; i++)
        {
            if (Mathf.Abs(values[i] - 1f) <= .004f) continue;
            if (sb.Length > 0) sb.Append(';');
            sb.Append(i);
            sb.Append('=');
            sb.Append(values[i].ToString("0.##", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    internal static void ApplyWireString(string wire)
    {
        string normalized = wire ?? string.Empty;
        if (normalized == cachedWire) return;
        for (int i = 0; i < values.Length; i++) values[i] = 1f;
        if (!string.IsNullOrEmpty(normalized))
        {
            string[] parts = normalized.Split(';');
            for (int p = 0; p < parts.Length; p++)
            {
                string part = parts[p];
                int eq = part.IndexOf('=');
                if (eq <= 0 || eq >= part.Length - 1) continue;
                string k = part.Substring(0, eq).Trim();
                string v = part.Substring(eq + 1).Trim();
                if (!float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed)) continue;
                if (int.TryParse(k, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx)
                    && (uint)idx < (uint)values.Length)
                    values[idx] = ClampValue(parsed);
                else if (keyToIndex.TryGetValue(k, out int mapped))
                    values[mapped] = ClampValue(parsed);
            }
        }
        cachedWire = BuildWireString();
        BumpVersion();
    }

    internal static string ExportReadableJson()
    {
        var sb = new StringBuilder(256);
        sb.Append("{\n");
        bool first = true;
        for (int i = 0; i < Entries.Length; i++)
        {
            if (!IsModified(i)) continue;
            if (!first) sb.Append(",\n");
            first = false;
            sb.Append("  \"");
            sb.Append(Entries[i].Key);
            sb.Append("\": ");
            sb.Append(values[i].ToString("0.##", CultureInfo.InvariantCulture));
        }
        sb.Append(first ? "}\n" : "\n}\n");
        return sb.ToString();
    }

    private static string SavePath => Path.Combine(Application.persistentDataPath, "WorkshopBalanceTuning.json");

    internal static void EnsureHostSavedLoaded()
    {
        if (hostLoaded) return;
        hostLoaded = true;
        LoadFromDisk();
    }

    internal static void LoadFromDisk()
    {
        try
        {
            if (!File.Exists(SavePath)) return;
            string text = File.ReadAllText(SavePath, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(text)) return;
            for (int i = 0; i < values.Length; i++) values[i] = 1f;
            foreach (string rawLine in text.Split('\n'))
            {
                int colon = rawLine.IndexOf(':');
                if (colon <= 0) continue;
                string key = rawLine.Substring(0, colon).Trim().Trim('"');
                string val = rawLine.Substring(colon + 1).Trim().TrimEnd(',', '\r');
                if (keyToIndex.TryGetValue(key, out int idx)
                    && float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed))
                    values[idx] = ClampValue(parsed);
            }
            cachedWire = BuildWireString();
            BumpVersion();
        }
        catch (IOException) { }
    }

    internal static void SaveToDisk()
    {
        try
        {
            string dir = Path.GetDirectoryName(SavePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(SavePath, ExportReadableJson(), Encoding.UTF8);
        }
        catch (IOException) { }
    }

    private static void BumpVersion()
    {
        Version++;
        Changed?.Invoke();
    }
}
