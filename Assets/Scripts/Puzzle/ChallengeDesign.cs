using System;
using UnityEngine;

internal enum ChallengeMechanism : byte
{
    None, Fireball, Fly, Glide, Jump, Dash, Bridge, IceBridge, VineBridge, Light, Shield, Shrink, Teleport, Float, Speed
}

[Serializable]
internal sealed class ChallengeDesign
{
    public string name = "小狐狸", appearance = "一只小狐狸";
    public int left, right;
    public float speed = 4.5f, range = 9f, duration = 3f;

    internal static readonly string[] Names =
    {
        "无", "火球", "飞行", "滑翔", "跳跃", "冲刺", "架桥", "冰桥", "藤桥", "发光", "护盾", "缩小", "传送", "漂浮", "疾跑"
    };

    internal ChallengeMechanism At(int binding) => binding switch
    {
        0 => (ChallengeMechanism)left,
        1 => (ChallengeMechanism)right,
        _ => ChallengeMechanism.None
    };
    internal static bool Continuous(ChallengeMechanism mechanism) => mechanism is ChallengeMechanism.Fly or ChallengeMechanism.Glide
        or ChallengeMechanism.Light or ChallengeMechanism.Shield or ChallengeMechanism.Shrink or ChallengeMechanism.Float or ChallengeMechanism.Speed;
    internal static bool Consumes(ChallengeMechanism mechanism) => mechanism is ChallengeMechanism.Fly or ChallengeMechanism.Float;

    [Serializable] private sealed class LegacyBindings { public int passive = 0; }

    internal static ChallengeDesign Read(string json)
    {
        ChallengeDesign value;
        int legacy;
        try
        {
            value = JsonUtility.FromJson<ChallengeDesign>(json);
            legacy = JsonUtility.FromJson<LegacyBindings>(json)?.passive ?? 0;
        }
        catch (ArgumentException) { return null; }
        if (value == null || string.IsNullOrWhiteSpace(value.name) || value.name.Length > 32
            || value.appearance == null || value.appearance.Length > 700
            || (uint)value.left >= Names.Length || (uint)value.right >= Names.Length
            || !Finite(value.speed) || !Finite(value.range) || !Finite(value.duration)) return null;
        if ((uint)legacy < Names.Length && Continuous((ChallengeMechanism)legacy)
            && value.left != legacy && value.right != legacy)
        {
            if (value.right == 0) value.right = legacy;
            else if (value.left == 0) value.left = legacy;
            else if (legacy == (int)ChallengeMechanism.Fly)
            {
                if (value.left == (int)ChallengeMechanism.Glide) value.left = value.right;
                value.right = legacy;
            }
        }
        value.speed = Mathf.Clamp(value.speed, 2f, 8f);
        value.range = Mathf.Clamp(value.range, 2f, 12f);
        value.duration = Mathf.Clamp(value.duration, 1f, 8f);
        return value;
    }

    private static bool Finite(float number) => !float.IsNaN(number) && !float.IsInfinity(number);
}

internal static class ChallengeLayout
{
    internal static readonly Vector2 Entrance = CapitalLayout.Entrances[CapitalLayout.ChallengeEntrance].Center;
    internal const float EntranceRadius = CapitalLayout.EntranceRadius, EntranceSeconds = CapitalLayout.EntranceSeconds;
    internal static readonly Vector2 Origin = new(-350f, -105f);
    internal static readonly Vector2 Start = new(-10f, 0f), BridgeCheckpoint = new(11f, 0f), Finish = new(29f, 0f);
    internal const float MaxFlyHeight = 3.2f, FenceX = 20.4f, FenceHeight = 4.4f, FenceBurnSeconds = 1.1f;
    internal static readonly Rect Bounds = new(-18f, -9f, 54f, 18f);
    internal static readonly Rect NearBank = new(-17f, -7f, 11f, 14f), FarBank = new(7f, -7f, 10f, 14f);
    internal static readonly Rect FenceRidge = new(FenceX - 1.3f, -9f, 2.6f, 18f), ExitBank = new(24f, -6f, 10f, 12f);
    internal static readonly Rect FencePath = new(16.5f, -1.7f, 7.8f, 3.4f);
    internal static readonly Rect NearBridge = new(-6f, -1.55f, 3f, 3.1f), FarBridge = new(4f, -1.55f, 3f, 3.1f);
    internal static readonly Rect GapBridge = new(-3f, -1.55f, 7f, 3.1f);

    internal static bool Ground(Vector2 point) => OnBank(NearBank, point) || OnBank(FarBank, point)
        || OnBank(FenceRidge, point) || OnBank(ExitBank, point) || FencePath.Contains(point)
        || NearBridge.Contains(point) || FarBridge.Contains(point);

    internal static Vector2 ClipFence(Vector2 from, Vector2 to)
    {
        const float clearance = .34f;
        to.x = from.x <= FenceX ? Mathf.Min(to.x, FenceX - clearance) : Mathf.Max(to.x, FenceX + clearance);
        return to;
    }

    private static bool OnBank(Rect bank, Vector2 point) => bank.Contains(point)
        && Mathf.Abs(point.x - bank.center.x) + Mathf.Abs(point.y - bank.center.y) <= (bank.width + bank.height) * .5f - 1.1f;
}
