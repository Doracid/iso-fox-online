using System;
using System.Collections.Generic;
using UnityEngine;

internal sealed partial class TdMatchManager
{
    internal const int ResultSeconds = 12;
    internal TdBattleFrame Frame { get; private set; }
    private readonly SortedDictionary<double, TdBattleFrame> receiving = new();
    private readonly List<double> discard = new();
    private TdBattleFrame finalFrame;
    private TdBattleView battleView;
    private TdBattleHud battleHud;
    private double battleClock;
    private readonly FormCombat[] starters = TdCardData.CreateStarterDeck();
    private readonly FormCombat fallback = TdCardData.CreateFallbackFoxCard();

    internal string SeatName(int slot) => PlayerAt(slot)?.ArenaDisplayName ??
        (departedNames.TryGetValue(slot, out string name) ? name :
         HasActiveRound && slot >= Round.Total - Round.AiCount ? $"AI 对手 {slot + 1}" : $"玩家 {slot + 1}");

    internal TdDeckCardEntry? DeckEntry(int slot, int index)
    {
        if (Carrier != null)
            foreach (var entry in Carrier.TdMatchCards)
                if (entry.MatchId == Round.MatchId && entry.Slot == slot && entry.DeckIndex == index)
                    return entry;
        return null;
    }

    internal FormAtlas DeckAtlas(int slot, int index)
    {
        if (DeckEntry(slot, index) is not TdDeckCardEntry entry) return null;
        string id = entry.CardId.ToString();
        if (StarterForm(id) != null) return null;
        if (Atlas(id) is FormAtlas atlas)
        {
            displayedAtlases[(slot, index)] = atlas;
            return atlas;
        }
        displayedAtlases.TryGetValue((slot, index), out var previous);
        return previous;
    }

    internal FormCombat StarterAt(int slot, int index)
    {
        var entry = DeckEntry(slot, index);
        if (entry.HasValue) return StarterForm(entry.Value.CardId.ToString());
        return (uint)index < starters.Length && CountCards(slot) == 0 ? starters[index] : null;
    }

    internal TdCardData Card(int slot, int index) =>
        DeckAtlas(slot, index)?.Combat?.tdCard ?? StarterAt(slot, index)?.tdCard ?? fallback.tdCard;

    internal TdCardData StarterById(string id) => StarterForm(id)?.tdCard;

    internal FormCombat StarterForm(string id)
    {
        foreach (var form in starters)
            if (id == form.tdCard.BuiltInCardId) return form;
        return null;
    }

    private void BindSimulation()
    {
        battleClock = Carrier.ArenaTime;
        Simulation.Vfx += e => Carrier.TdVfxRpc(Round.MatchId, e.TdTeam, e.TdUltimate, e);
        Simulation.AttackStarted += (id, ult, _) => SendUnitEvent(id, TdEventKind.Attack, ult);
        Simulation.UltimateReleased += id => SendUnitEvent(id, TdEventKind.Ultimate, true);
        Simulation.UnitKilled += (id, _) => SendUnitEvent(id, TdEventKind.Death, false);
        Simulation.BaseDestroyed += (slot, _) => Carrier.TdBattleEventRpc(
            new TdBattleEvent { Kind = TdEventKind.BaseDestroyed, Slot = (byte)slot, MatchId = Round.MatchId,
                                Time = Simulation.Time, Point = Simulation.Map.BaseWorldPosition(slot) });
    }

    private void SendUnitEvent(uint id, TdEventKind kind, bool ultimate)
    {
        foreach (var u in Simulation.Units)
            if (u.Id == id)
            {
                Carrier.TdBattleEventRpc(new TdBattleEvent { MatchId = Round.MatchId, UnitId = id, Slot = (byte)u.Slot,
                                                             DeckIndex = (byte)u.DeckIndex, Kind = kind,
                                                             IsUltimate = ultimate, Time = Simulation.Time,
                                                             Facing = u.Facing, Point = u.Position });
                break;
            }
    }

    private void AdvanceBattle()
    {
        double now = Carrier.ArenaTime;
        // Keep the time debt after slow frames; bound work and publish the latest completed tick.
        int ticks = 0;
        while (now - battleClock >= .05 && ticks < 8 && Simulation.Phase == TdMatchPhase.Battle)
        {
            ticks++;
            battleClock += .05;
            Simulation.Step(TdSimulation.TickSeconds);
        }
        if (ticks == 0 && Simulation.Phase != TdMatchPhase.Results)
            return;
        bool final = Simulation.Phase == TdMatchPhase.Results;
        if (final) foreach (var player in humans) player.CancelTdJobs();
        PublishSnapshot(final);
        if (!final)
            return;
        PublishResults(now);
    }

    private void PublishResults(double now)
    {
        var state = Round;
        state.Phase = TdMatchPhase.Results;
        state.WinnerTeam = Simulation.WinnerTeam;
        state.Until = now + ResultSeconds;
        Carrier.PublishTdRound(state);
    }

    internal void Flee(NetworkFox player, uint matchId)
    {
        if (Carrier == null || !Carrier.IsServer || player == null || player.TdSlot < 0
            || Round.MatchId != matchId || Round.Phase != TdMatchPhase.Battle || Simulation == null)
            return;
        int slot = player.TdSlot;
        player.CancelTdJobs();
        if (Simulation.Players[slot].Alive)
        {
            if (!Simulation.Surrender(slot)) return;
            bool final = Simulation.Phase == TdMatchPhase.Results;
            if (final) foreach (var p in humans) p.CancelTdJobs();
            PublishSnapshot(final);
            if (final) PublishResults(Carrier.ArenaTime);
            return;
        }
        // Already eliminated (spectating in 3P/4P): return only this player to overworld hub.
        departedNames[slot] = player.ArenaDisplayName;
        Vector2 spawn = Room.TrySpawn(out var free) ? free : CapitalLayout.SpawnSlot(slot);
        player.ReturnFromTd(spawn);
    }

    private void PublishSnapshot(bool final)
    {
        var sim = Simulation;
        var players = new TdPlayerNetState[sim.Players.Count];
        foreach (var p in sim.Players)
            players[p.Slot] = new TdPlayerNetState(p);
        int count = sim.Units.Count;
        for (int offset = 0; offset < Math.Max(1, count); offset += TdBattleFrame.UnitsPerPacket)
        {
            var rows = new TdUnitNetState[Math.Min(TdBattleFrame.UnitsPerPacket, count - offset)];
            for (int i = 0; i < rows.Length; i++)
                rows[i] = new TdUnitNetState(sim.Units[offset + i]);
            if (final)
                Carrier.TdFinalSnapshotRpc(Round.MatchId, sim.Time, sim.WinnerTeam, sim.BaseMaxHealth, players, count,
                                           offset, rows);
            else
                Carrier.TdBattleSnapshotRpc(Round.MatchId, sim.Time, sim.WinnerTeam, sim.BaseMaxHealth, players, count,
                                            offset, rows);
        }
    }

    internal void ReceiveSnapshot(uint match, double time, byte winner, float hp, TdPlayerNetState[] players, int count,
                                  int offset, TdUnitNetState[] rows, bool final = false)
    {
        if (match == 0 || match != Round.MatchId) return;
        // A surrender can finish the match between ticks. Its reliable roster supersedes the
        // ordinary snapshot at the same simulation time, including when both have multiple parts.
        if (final)
        {
            finalFrame ??= new TdBattleFrame(time, hp, winner, players, count);
            if (finalFrame.Append(offset, rows)) Frame = finalFrame;
            return;
        }
        if (finalFrame != null || Frame != null && time <= Frame.Time)
            return;
        if (!receiving.TryGetValue(time, out var partial))
        {
            partial = new TdBattleFrame(time, hp, winner, players, count);
            receiving.Add(time, partial);
        }
        if (partial.Append(offset, rows))
            Frame = partial;
        // Allow interleaved parts of nearby frames. Never render a partial roster as deaths.
        discard.Clear();
        int excess = receiving.Count - 4;
        foreach (double stamp in receiving.Keys)
        {
            if (discard.Count >= excess && (Frame == null || stamp > Frame.Time)) break;
            discard.Add(stamp);
        }
        foreach (double stamp in discard)
            receiving.Remove(stamp);
    }

    internal void ReceiveVfx(uint match, byte team, bool ultimate, FormVfxEvent evt)
    {
        if (match == Round.MatchId)
            battleView?.ShowVfx(team, ultimate, evt);
    }

    internal void ReceiveEvent(TdBattleEvent evt)
    {
        if (evt.MatchId == Round.MatchId)
            battleView?.ShowEvent(evt);
    }

    internal void Rejected(string reason) => battleHud?.Notice(reason);

    private void UpdateBattleView()
    {
        if (!LocalPlayer.InTdMatch || DesignMap == null)
        {
            CloseBattleView();
            return;
        }
        if (battleView == null || LocalPlayer.InTdBattle && battleHud == null)
        {
            var camera = Camera.main;
            if (camera == null || GameObject.Find("HUD")?.GetComponent<Canvas>() is not Canvas canvas) return;
            battleView ??= new TdBattleView(this, DesignMap, camera, canvas);
            if (LocalPlayer.InTdBattle) battleHud ??= new TdBattleHud(this, battleView, canvas);
        }
        battleView.Tick(Frame);
        battleHud?.Tick(Frame);
    }

    private void CloseBattleView()
    {
        battleHud?.Dispose();
        battleView?.Dispose();
        battleHud = null;
        battleView = null;
    }
}
