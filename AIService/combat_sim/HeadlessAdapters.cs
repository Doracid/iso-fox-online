using System;
using UnityEngine;

// Adapters for room state, serialization and artwork in the offline runner.
namespace Unity.Collections
{
    internal readonly struct FixedString128Bytes
    {
        internal FixedString128Bytes(string value) { }
    }
}

namespace Unity.Netcode
{
    internal interface IReaderWriter { }
    internal interface INetworkSerializable
    {
        void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter;
    }
    internal struct BufferSerializer<T> where T : IReaderWriter
    {
        internal void SerializeValue<TValue>(ref TValue value) => throw new NotSupportedException();
    }
}

internal sealed class SimulationCombat
{
    internal FormAttack[] WorkshopSkills { get; set; }
    internal FormMechanic[] WorkshopPassives => null;
}

internal static class WorkshopDesign
{
    internal const int DefaultDodgeCount = 3;
    internal const float DefaultDodgeCooldown = 3f;
}

internal static class WorkshopBudget
{
    internal const int DefaultLimit = 200;
    internal const float RootRecovery = .65f, CrippleRecovery = .8f, MovementRecovery = 1.2f;
    internal const float MaxDrainHealPerHit = 30f, MaxRecallHeal = 45f;
}

internal sealed class NetworkFox
{
    internal SimulationCombat EquippedCombat { get; set; }
    internal byte ArenaTeam { get; init; }
    internal float ArenaDamageMultiplier { get; init; } = 1f;
    internal ulong OwnerClientId { get; init; }
    internal ulong CombatId => OwnerClientId;
    internal bool IsSpawned => true;
    internal bool ArenaAlive => true;
    internal bool IsAiPlayer { get; init; }
    internal void InterruptWorkshopCast() { }
    internal Vector2 TrialPosition { get; set; }
    internal string CurrentFormId => "";
    internal byte CombatFacing(Vector2 direction) => 0;
    internal bool TryFormParry() => false;
}

internal static class MatchArena { internal const float FullHealth = 180f; }
internal static class FoxAnimator { internal enum Facing { Right = 2 } }

internal sealed class FormAtlas
{
    internal const int Cell = 52, FoxWidth = 312, FoxHeight = 260;
    internal const float FoxFootDepth = 0f;
    internal bool IsFoxSheet => throw new NotSupportedException();
    internal static int PngDimension(byte[] bytes, int offset) => throw new NotSupportedException();
    internal static bool ValidHeader(byte[] bytes) => throw new NotSupportedException();
    internal static bool HasPngHeader(byte[] bytes) => throw new NotSupportedException();
    internal static bool TryMeasureFrame(byte[] bytes, out RectInt bounds) => throw new NotSupportedException();
    internal Sprite Frame(int row, bool moving, double now) => throw new NotSupportedException();
    internal static void DestroyOwned(UnityEngine.Object value) => throw new NotSupportedException();
}
