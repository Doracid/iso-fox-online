using System;
using Unity.Netcode;
using UnityEngine;

// Fixed-size unmanaged rows keep unreliable packets below the transport MTU.
internal struct TdPlayerNetState : INetworkSerializeByMemcpy
{
    internal byte Slot, Team, HandCount;
    internal float Elixir, BaseHealth;
    private byte a, b, c, d;
    private Vector4 cooldown;
    internal int Hand(int index) => index switch {
        0 => a,
        1 => b,
        2 => c,
        _ => d
    };
    internal float Cooldown(int index) => cooldown[index];

    internal TdPlayerNetState(TdSimulation.Player p)
    {
        this = default;
        Slot = (byte)p.Slot;
        Team = p.Team;
        BaseHealth = p.BaseHealth;
        Elixir = p.Elixir;
        HandCount = (byte)p.Hand.Count;
        a = (byte)p.Hand[0];
        if (HandCount > 1)
            b = (byte)p.Hand[1];
        if (HandCount > 2)
            c = (byte)p.Hand[2];
        if (HandCount > 3)
            d = (byte)p.Hand[3];
        for (int i = 0; i < HandCount; i++)
            cooldown[i] = p.HandCooldown[i];
    }
}

internal struct TdUnitNetState : INetworkSerializeByMemcpy
{
    internal uint Id;
    internal byte Slot, DeckIndex, Team;
    internal TdUltState UltState;
    internal Vector2 Position, Facing;
    internal float Health, MaxHealth, DeployRemaining, Sp, MaxSp, UltRemaining;
    internal bool Attacking;

    internal TdUnitNetState(TdSimulation.Unit u)
    {
        Id = u.Id;
        Slot = (byte)u.Slot;
        DeckIndex = (byte)u.DeckIndex;
        Team = u.Team;
        Position = u.Position;
        Facing = u.Facing;
        Health = u.Health;
        MaxHealth = u.Form.health;
        DeployRemaining = u.DeployRemaining;
        Sp = u.Sp;
        MaxSp = u.MaxSp;
        UltRemaining = u.UltRemaining;
        UltState = u.UltState;
        Attacking = u.Attacking;
    }
}

internal enum TdEventKind : byte
{
    Attack,
    Ultimate,
    Death,
    BaseDestroyed
}

internal struct TdBattleEvent : INetworkSerializeByMemcpy
{
    internal uint MatchId, UnitId;
    internal TdEventKind Kind;
    internal byte Slot, DeckIndex;
    internal bool IsUltimate;
    internal Vector2 Point, Facing;
    internal double Time;
}

internal sealed class TdBattleFrame
{
    internal const int UnitsPerPacket = 12;
    internal readonly double Time;
    internal readonly byte WinnerTeam;
    internal readonly float BaseMaxHealth;
    internal readonly TdPlayerNetState[] Players;
    internal readonly TdUnitNetState[] Units;
    private readonly bool[] received;
    private int parts;

    internal TdBattleFrame(double time, float hp, byte winner, TdPlayerNetState[] players, int count)
    {
        Time = time;
        BaseMaxHealth = hp;
        WinnerTeam = winner;
        Players = players;
        Units = new TdUnitNetState[count];
        received = new bool[Math.Max(1, (count + UnitsPerPacket - 1) / UnitsPerPacket)];
    }

    internal bool Append(int offset, TdUnitNetState[] rows)
    {
        if (offset < 0 || offset % UnitsPerPacket != 0 || offset / UnitsPerPacket >= received.Length ||
            rows.Length != Math.Min(UnitsPerPacket, Units.Length - offset))
            return false;
        int index = offset / UnitsPerPacket;
        if (!received[index])
        {
            Array.Copy(rows, 0, Units, offset, rows.Length);
            received[index] = true;
            parts++;
        }
        return parts == received.Length;
    }
}
