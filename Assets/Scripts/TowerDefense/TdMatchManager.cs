using System;
using System.Collections.Generic;
using System.IO;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

// The host's player object carries the replicated round. Assets and simulation belong to this room instance.
internal sealed partial class TdMatchManager : MonoBehaviour
{
    internal const int RescueSeconds = 3;
    internal const int DesignSeconds = 360;
    internal static TdMatchManager Active { get; private set; }
    internal FoxRoom Room { get; private set; }
    internal NetworkFox Carrier { get; private set; }
    internal NetworkFox LocalPlayer { get; private set; }
    internal TdMatchRound Round => Carrier != null ? Carrier.TdRound : default;
    internal ITdBoardMap DesignMap { get; private set; }
    private static ITdBoardMap CreateBoard(TdMatchMode mode) =>
        mode == TdMatchMode.Triad3P ? new TriangleBoardMap() : new SquareBoardMap(mode);

    internal TdSimulation Simulation { get; private set; }
    internal bool HasActiveRound => Round.Phase is TdMatchPhase.CardDesign or TdMatchPhase.Battle or TdMatchPhase.Results;

    private readonly List<NetworkFox> humans = new();
    private readonly Dictionary<int, string> departedNames = new();
    private readonly Dictionary<string, byte[]> pngs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FormAtlas> tdMatchAtlases = new(StringComparer.Ordinal);
    private readonly Dictionary<(int Slot, int Index), FormAtlas> displayedAtlases = new();
    private readonly List<double> generationSeconds = new();
    internal double? MedianGenerationSeconds => generationSeconds.Count == 0 ? null :
        (generationSeconds[(generationSeconds.Count - 1) / 2] + generationSeconds[generationSeconds.Count / 2]) / 2;

    internal void RecordGenerationSeconds(double seconds)
    {
        generationSeconds.Add(seconds);
        generationSeconds.Sort();
    }

    private uint assetsMatch, nextMatch;
    private TdDesignUi ui;
    private float nextFetch;

    private void Awake()
    {
        Active = this;
        Room = GetComponent<FoxRoom>();
    }

    internal void Join(NetworkFox fox, bool carries)
    {
        if (fox.IsAiPlayer) return;
        humans.Add(fox);
        humans.Sort((a, b) => a.OwnerClientId.CompareTo(b.OwnerClientId));
        if (fox.IsLocalHuman) LocalPlayer = fox;
        if (!carries) return;
        Carrier = fox;
        Carrier.TdMatchCards.OnListChanged += CardsChanged;
        nextFetch = 0;
    }

    private void CardsChanged(NetworkListEvent<TdDeckCardEntry> change)
    {
        nextFetch = 0;
        if (change.Type == NetworkListEvent<TdDeckCardEntry>.EventType.Full)
        {
            displayedAtlases.Clear();
            ui?.ResetDeletion();
        }
        // Indices after a deletion now belong to different cards. Keep old art only across an in-place upgrade.
        if (change.Type == NetworkListEvent<TdDeckCardEntry>.EventType.RemoveAt)
        {
            ui?.CardRemoved(change.Value);
            for (int i = change.Value.DeckIndex; i < NetworkFox.TdDeckLimit; i++)
                displayedAtlases.Remove((change.Value.Slot, i));
        }
    }

    internal void Leave(NetworkFox fox)
    {
        bool participant = fox.TdSlot >= 0;
        if (participant) departedNames[fox.TdSlot] = fox.ArenaDisplayName;
        humans.Remove(fox);
        fox.CancelTdJobs();
        if (LocalPlayer == fox) { CloseBattleView(); LocalPlayer = null; }
        if (Carrier == fox)
        {
            Carrier.TdMatchCards.OnListChanged -= CardsChanged;
            Carrier.ClearTdDownload();
            Carrier = null;
            ReleaseMatch();
            ui?.Dispose();
            ui = null;
        }
        else if (participant && Carrier != null && Carrier.IsSpawned && Carrier.IsServer && HasActiveRound
            && !Carrier.NetworkManager.ShutdownInProgress)
        {
            if (Round.Phase == TdMatchPhase.Results && humans.Exists(p => p.IsSpawned && p.TdSlot >= 0)) return;
            if (Round.Phase == TdMatchPhase.Battle && Simulation != null && fox.TdSlot < Simulation.Players.Count
                && !Simulation.Players[fox.TdSlot].Alive) return;
            ReturnToLobby("有玩家离开，对局已结束");
        }
    }

    private void OnDestroy()
    {
        if (Carrier != null) Carrier.TdMatchCards.OnListChanged -= CardsChanged;
        ReleaseMatch();
        foreach (var form in starters) form.Release();
        fallback.Release();
        ui?.Dispose();
        if (Active == this) Active = null;
    }


    internal NetworkFox PlayerAt(int slot) => humans.Find(p => p.TdSlot == slot);
    internal FormAtlas Atlas(string id) => tdMatchAtlases.TryGetValue(id, out var atlas) ? atlas : null;
    internal bool TryGetPng(string id, out byte[] bytes) => pngs.TryGetValue(id, out bytes);
    internal int CountCards(int slot)
    {
        int count = 0;
        if (Carrier != null)
            foreach (var card in Carrier.TdMatchCards)
                if (card.MatchId == Round.MatchId && card.Slot == slot) count++;
        return count;
    }

    internal static string ModeName(TdMatchMode mode) => mode switch
    {
        TdMatchMode.Triad3P => "3人等边三角形",
        TdMatchMode.Team2v2 => "4人正方形 · 2v2",
        TdMatchMode.Ffa4P => "4人正方形 · 混战",
        _ => "2人正方形"
    };

    private void LateUpdate()
    {
        if (Carrier == null || !Carrier.IsSpawned) return;
        if (Carrier.IsServer && Room.State == FoxRoom.Stage.InRoom)
        {
            if (!HasActiveRound) Gather();
            else if (Round.Phase == TdMatchPhase.CardDesign)
            {
                bool allReady = true;
                foreach (var p in humans)
                {
                    if (p.TdSlot < 0) continue;
                    p.ExpireTdError();
                    allReady &= p.TdDesignReady && p.TdPending == 0;
                }
                if (allReady) StartBattle();
                else if (Carrier.ArenaTime >= Round.Until)
                {
                    bool waiting = false;
                    if (Carrier.ArenaTime < Round.Until + RescueSeconds)
                    {
                        // The generation bridge runs on the host. Compare its checkpoint against the original cutoff.
                        long deadlineMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                            - (long)Math.Ceiling((Carrier.ArenaTime - Round.Until) * 1000);
                        foreach (var player in humans) waiting |= player.BeginDeadlineRescue(deadlineMs);
                    }
                    if (!waiting) StartBattle();
                }
            }
            else if (Round.Phase == TdMatchPhase.Battle) AdvanceBattle();
            else if (Round.Phase == TdMatchPhase.Results && Carrier.ArenaTime >= Round.Until) ReturnToLobby();
        }
        if (!Carrier.IsServer)
        {
            uint match = HasActiveRound ? Round.MatchId : 0;
            if (assetsMatch != match)
            {
                ReleaseMatch();
                assetsMatch = match;
                if (match != 0) DesignMap = CreateBoard(Round.Mode);
                nextFetch = 0;
            }
            if (match != 0 && Time.unscaledTime >= nextFetch)
            {
                nextFetch = Time.unscaledTime + .15f;
                Carrier.FetchTdCards();
            }
        }
        if (LocalPlayer == null || !LocalPlayer.IsClient || SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null) return;
        if (ui == null && GameObject.Find("HUD")?.GetComponent<Canvas>() is Canvas canvas)
            ui = new TdDesignUi(canvas, this);
        ui?.Tick();
        UpdateBattleView();
    }

    private void Gather()
    {
        var state = Round;
        int count = Carrier.NetworkManager.ConnectedClientsList.Count;
        int ready = 0;
        bool arena = false;
        foreach (var p in humans)
        {
            bool elsewhere = p.InMatchArena || p.IsInChallenge || p.IsInSurvivalTrial;
            arena |= elsewhere;
            if (p.IsSpawned && !elsewhere && CapitalLayout.InsideEntrance(CapitalLayout.TdEntrance, p.TrialPosition)) ready++;
        }
        int ai = count > 4 ? 0 : Mathf.Clamp(Room.AiSlots.Count, count == 1 ? 1 : 0, Math.Max(0, 4 - count));
        int seats = count + ai;
        state.AiCount = (byte)ai;
        state.Mode = seats == 3 ? TdMatchMode.Triad3P : seats == 4
            ? state.FourPlayerTeamMode ? TdMatchMode.Team2v2 : TdMatchMode.Ffa4P : TdMatchMode.Duel2P;
        state.Ready = (byte)ready;
        state.Total = (byte)seats;
        if (Carrier.ArenaTime >= state.NoticeUntil)
        {
            state.NoticeUntil = 0;
            state.Notice = count > 4 ? new FixedString128Bytes("塔防模式最多支持 4 人")
                : arena ? new FixedString128Bytes("请等其他模式的玩家返回主城") : default;
        }
        if (seats < 2 || seats > 4 || arena || ready != count || humans.Count != count)
        {
            state.Phase = TdMatchPhase.Lobby;
            state.Until = 0;
        }
        else if (state.Phase != TdMatchPhase.Countdown || Round.Total != seats || Round.AiCount != ai)
        {
            state.Phase = TdMatchPhase.Countdown;
            state.Until = Carrier.ArenaTime + CapitalLayout.EntranceSeconds;
        }
        else if (Carrier.ArenaTime >= state.Until)
        {
            ReleaseMatch();
            Carrier.TdMatchCards.Clear();
            Carrier.TdCardPreviews.Clear();
            DesignMap = CreateBoard(state.Mode);
            assetsMatch = ++nextMatch;
            state.MatchId = assetsMatch;
            state.Phase = TdMatchPhase.CardDesign;
            state.Total = (byte)seats;
            state.Ready = 0;
            state.Until = Carrier.ArenaTime + DesignSeconds;
            for (int i = 0; i < humans.Count; i++)
            {
                humans[i].SetTdSlot(i);
                humans[i].MoveByWorkshop(TdBoardMap.DesignSpawn(DesignMap, i));
                for (int index = 0; index < starters.Length; index++)
                {
                    var form = starters[index];
                    AddDeckEntry(state.MatchId, i, index, form, form.tdCard.BuiltInCardId, false);
                }
            }
            Carrier.PublishTdRound(state);
            foreach (var player in humans) player.RefreshTdStatus();
            return;
        }
        Carrier.PublishTdRound(state);
    }

    internal void ToggleTdTeams()
    {
        if (Carrier == null || !Carrier.IsServer || HasActiveRound || Round.Total != 4
            || (Carrier.TrialPosition - CapitalLayout.TdPortal).sqrMagnitude > 25) return;
        var state = Round;
        state.FourPlayerTeamMode = !state.FourPlayerTeamMode;
        Carrier.PublishTdRound(state);
    }

    internal bool CanSetAiDifficulty => Carrier != null && Carrier.IsServer &&
        Round.Phase is not (TdMatchPhase.Battle or TdMatchPhase.Results);

    internal void SetAiDifficulty(TdAiDifficulty difficulty)
    {
        if (!CanSetAiDifficulty || difficulty > TdAiDifficulty.Hard) return;
        var state = Round;
        state.AiDifficulty = (byte)difficulty;
        Carrier.PublishTdRound(state);
    }

    internal void SetFastSingleSheet(bool value)
    {
        if (Carrier == null || !Carrier.IsServer) return;
        var state = Round;
        state.FastSingleSheet = value;
        Carrier.PublishTdRound(state);
    }

    private void ReleaseMatch()
    {
        generationSeconds.Clear();
        departedNames.Clear();
        CloseBattleView();
        Frame = finalFrame = null;
        receiving.Clear();
        foreach (var p in humans) p.CancelTdJobs();
        Carrier?.ClearTdDownload();
        Simulation?.Dispose();
        Simulation = null;
        foreach (var atlas in tdMatchAtlases.Values) atlas.Dispose();
        tdMatchAtlases.Clear();
        displayedAtlases.Clear();
        pngs.Clear();
        DesignMap = null;
        assetsMatch = 0;
    }

    internal bool AcceptCard(NetworkFox owner, uint match, byte[] png, out string error, bool allowDeadlineDegrade = false, bool painting = false)
    {
        error = "此卡牌已过期或数据无效";
        if (Carrier == null || !Carrier.IsServer || owner.TdSlot < 0 || Round.Phase != TdMatchPhase.CardDesign
            || Carrier.ArenaTime >= Round.Until + (allowDeadlineDegrade ? RescueSeconds : 0) || match != assetsMatch || CountCards(owner.TdSlot) >= NetworkFox.TdDeckLimit
            || !FormAtlas.ValidHeader(png)) return false;
        if (owner.TdDesignReady)
        {
            error = "已准备，本张卡未入库";
            return false;
        }
        var atlas = StoreCard(png);
        if (atlas == null) return false;
        AddDeckEntry(match, owner.TdSlot, CountCards(owner.TdSlot), atlas.Combat, atlas.Id, painting);
        error = null;
        return true;
    }

    private void AddDeckEntry(uint matchId, int slot, int index, FormCombat form, string id, bool painting)
    {
        var card = form.tdCard;
        Carrier.TdMatchCards.Add(new TdDeckCardEntry {
            MatchId = matchId, Slot = (byte)slot, DeckIndex = (byte)index, Painting = painting,
            CardId = new FixedString128Bytes(id), Name = new FixedString64Bytes(card.name),
            Cost = (byte)card.cost, Role = new FixedString32Bytes(form.role),
            SpRecovery = new FixedString32Bytes(card.ultimate.spRecovery), UltimateType = new FixedString32Bytes(card.ultimate.ultimateType)
        });
    }

    internal void RemoveCard(NetworkFox owner, uint matchId, int index)
    {
        var cards = Carrier.TdMatchCards;
        for (int i = 0; i < cards.Count; i++)
        {
            var entry = cards[i];
            if (entry.MatchId != matchId || entry.Slot != owner.TdSlot || entry.DeckIndex != index) continue;
            owner.RemapTdJobsAfterRemoval(matchId, index);
            cards.RemoveAt(i);
            for (int j = i; j < cards.Count; j++)
            {
                var later = cards[j];
                if (later.MatchId != matchId || later.Slot != owner.TdSlot || later.DeckIndex <= index) continue;
                later.DeckIndex--;
                cards[j] = later;
            }
            owner.RefreshTdStatus();
            return;
        }
    }

    // Compare fresh DTOs: loading an atlas consumes sheet data, and the simulation owns its live forms.
    private static string Design(byte[] png)
    {
        var form = FormCombat.Read(png);
        if (form?.IsTdCard != true) return null;
        foreach (var attack in new[] { form.tdCard.basicAttack, form.tdCard.ultimate.instantAttack })
        {
            if (attack == null) continue;
            attack.sheet = null;
            attack.anchors = null;
            attack.fallbackArt = false;
        }
        return JsonUtility.ToJson(form);
    }

    internal bool UpgradeCardArt(int slot, int deckIndex, uint matchId, byte[] fullPng, bool keepPainting = false)
    {
        if (Carrier == null || !Carrier.IsServer || matchId != assetsMatch || Round.MatchId != matchId
            || Round.Phase is not (TdMatchPhase.CardDesign or TdMatchPhase.Battle) || !FormAtlas.ValidHeader(fullPng)) return false;
        var cards = Carrier.TdMatchCards;
        for (int i = 0; i < cards.Count; i++)
        {
            var entry = cards[i];
            if (!entry.Painting || entry.MatchId != matchId || entry.Slot != slot || entry.DeckIndex != deckIndex) continue;
            try
            {
                if (!pngs.TryGetValue(entry.CardId.ToString(), out var previous) || Design(previous) != Design(fullPng)) return false;
                var atlas = StoreCard(fullPng);
                if (atlas == null) return false;
                entry.CardId = new FixedString128Bytes(atlas.Id);
                entry.Painting = keepPainting;
                cards[i] = entry;
                return true;
            }
            catch (Exception e) { Debug.LogWarning("塔防美术更新失败：" + e.Message); return false; }
        }
        return false;
    }

    internal void EndPainting(int slot, int index, uint matchId)
    {
        if (Carrier == null || !Carrier.IsServer || !Carrier.IsSpawned) return;
        var cards = Carrier.TdMatchCards;
        for (int i = 0; i < cards.Count; i++)
        {
            var entry = cards[i];
            if (entry.MatchId != matchId || entry.Slot != slot || entry.DeckIndex != index || !entry.Painting) continue;
            entry.Painting = false;
            cards[i] = entry;
            return;
        }
    }

    private FormAtlas StoreCard(byte[] png)
    {
        string id = FormAtlas.Hash(png);
        if (Atlas(id) is FormAtlas cached) return cached;
        FormAtlas created = null;
        try
        {
            created = new FormAtlas("塔防卡", png);
            if (created.Combat?.IsTdCard != true) return null;
            string folder = Path.Combine(Application.persistentDataPath, "TdCards");
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, id + ".png");
            if (!File.Exists(path))
            {
                string temp = path + ".tmp";
                File.WriteAllBytes(temp, png);
                File.Move(temp, path);
            }
            pngs.Add(id, png);
            tdMatchAtlases.Add(id, created);
            var result = created;
            created = null;
            return result;
        }
        catch (Exception e) { Debug.LogWarning("塔防卡牌入库失败：" + e.Message); return null; }
        finally { created?.Dispose(); }
    }

    internal bool InstallDownloaded(uint match, string id, byte[] png)
    {
        if (assetsMatch != match || !HasActiveRound) return false;
        if (Atlas(id) != null) return true;
        FormAtlas atlas = null;
        try
        {
            atlas = new FormAtlas("塔防卡", png);
            if (atlas.Id != id || atlas.Combat?.IsTdCard != true) return false;
            tdMatchAtlases.Add(id, atlas);
            atlas = null;
            return true;
        }
        catch (Exception e) { Debug.LogWarning("塔防卡牌同步失败：" + e.Message); return false; }
        finally { atlas?.Dispose(); }
    }

    private void StartBattle()
    {
        foreach (var player in humans) player.CancelTdJobs(keepPainting: true);
        var state = Round;
        ITdBoardMap map = DesignMap;
        var decks = new IReadOnlyList<FormCombat>[map.PlayerCount];
        var ids = new List<FixedString128Bytes>[map.PlayerCount];
        for (int slot = 0; slot < map.PlayerCount; slot++)
        {
            var cards = new List<FormCombat>();
            ids[slot] = new List<FixedString128Bytes>();
            foreach (var entry in Carrier.TdMatchCards)
                if (entry.MatchId == state.MatchId && entry.Slot == slot)
                {
                    string id = entry.CardId.ToString();
                    cards.Add(StarterForm(id) ?? tdMatchAtlases[id].Combat);
                    ids[slot].Add(entry.CardId);
                }
            decks[slot] = PlayerAt(slot) == null ? null : cards;
        }
        Simulation = new TdSimulation(map, decks, formId: (slot, index) => ids[slot].Count == 0 ? default : ids[slot][index],
            aiDifficulty: (TdAiDifficulty)state.AiDifficulty);
        foreach (var p in Simulation.Players)
            p.AutoTriggerUlt = PlayerAt(p.Slot) == null;
        foreach (var player in humans) player.EndTdDesign();
        BindSimulation();
        state.Phase = TdMatchPhase.Battle;
        state.Until = 0;
        Carrier.PublishTdRound(state);
    }

    internal void ReturnToLobby(string notice = "")
    {
        if (Carrier == null || !Carrier.IsServer) return;
        var state = Round;
        ReleaseMatch();
        Carrier.TdMatchCards.Clear();
        Carrier.TdCardPreviews.Clear();
        foreach (var player in humans)
        {
            if (player.TdSlot < 0) continue;
            Vector2 spawn = Room.TrySpawn(out var free) ? free : CapitalLayout.SpawnSlot(player.TdSlot);
            player.ReturnFromTd(spawn);
        }
        state.Phase = TdMatchPhase.Lobby;
        state.MatchId = 0;
        state.Ready = state.WinnerTeam = 0;
        state.Total = (byte)humans.Count;
        state.AiCount = 0;
        state.Until = 0;
        state.Notice = new FixedString128Bytes(notice);
        state.NoticeUntil = string.IsNullOrEmpty(notice) ? 0 : Carrier.ArenaTime + 6d;
        Carrier.PublishTdRound(state);
    }
}
