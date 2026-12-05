using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

public sealed partial class FoxRoom
{
    internal sealed class AiSlot
    {
        internal string Id = "", Name = "小狐狸";
        internal byte[] Png;
    }

    private readonly List<AiSlot> aiSlots = new();
    internal IReadOnlyList<AiSlot> AiSlots => aiSlots;
    internal AiSlot AutomaticAi { get; } = new();
    internal bool CanConfigureAi => State == Stage.InRoom && IsHost && manager.IsServer;
    internal int AvailableAiSlots => Mathf.Max(0, Capacity - Players);
    internal string AiSettingsNotice { get; private set; } = "";

    internal void AddAiPlayer()
    {
        if (CanConfigureAi && aiSlots.Count < AvailableAiSlots)
            aiSlots.Add(new AiSlot { Id = AutomaticAi.Id, Name = AutomaticAi.Name, Png = AutomaticAi.Png });
    }

    internal void RemoveAiPlayer(int index)
    {
        if (CanConfigureAi && index >= 0 && index < aiSlots.Count) aiSlots.RemoveAt(index);
    }

    internal static bool CanUseAiRole(FormLibrary.Entry entry, FormAtlas atlas) => entry != null
        && (entry.id == string.Empty || atlas != null);

    internal bool SetAiRole(int index, FormLibrary.Entry entry)
    {
        if (!CanConfigureAi || entry == null || index < -1 || index >= aiSlots.Count) return false;
        try
        {
            byte[] png = entry.id.Length == 0 ? null : FormLibrary.Read(entry);
            using var atlas = png == null ? null : new FormAtlas(entry.name, png);
            if (!CanUseAiRole(entry, atlas))
                throw new InvalidDataException("角色图集无法读取，请重新保存该角色。");
            AiSlot slot = index == -1 ? AutomaticAi : aiSlots[index];
            slot.Id = entry.id; slot.Name = entry.name; slot.Png = png;
            AiSettingsNotice = "";
            return true;
        }
        catch (Exception error) when (FormLibrary.IsReadFailure(error))
        {
            AiSettingsNotice = error is InvalidDataException ? error.Message : "角色文件无法读取，请重新选择。";
            return false;
        }
    }

    // Leave one slot for automatic balancing when the requested total is odd.
    internal static int AiCountForRound(int humans, int requested)
    {
        if (humans < 1 || humans > Capacity) return 0;
        int count = Mathf.Clamp(requested, 0, Capacity - humans);
        return count + ((humans + count) % 2);
    }
}
