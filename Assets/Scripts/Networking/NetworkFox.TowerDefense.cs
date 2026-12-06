using System;
using System.Collections;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Networking;

internal struct TdMatchRound : INetworkSerializable, IEquatable<TdMatchRound>
{
    public TdMatchPhase Phase;
    public TdMatchMode Mode;
    public uint MatchId;
    public double Until, NoticeUntil;
    public byte Ready, Total, AiCount, WinnerTeam;
    public byte AiDifficulty;
    public bool FourPlayerTeamMode, DemoCardMode, FastSingleSheet;
    public FixedString128Bytes Notice;

    public void NetworkSerialize<T>(BufferSerializer<T> s) where T : IReaderWriter
    {
        s.SerializeValue(ref Phase);
        s.SerializeValue(ref Mode);
        s.SerializeValue(ref MatchId);
        s.SerializeValue(ref Until);
        s.SerializeValue(ref NoticeUntil);
        s.SerializeValue(ref Ready);
        s.SerializeValue(ref Total);
        s.SerializeValue(ref WinnerTeam);
        s.SerializeValue(ref FourPlayerTeamMode);
        s.SerializeValue(ref AiCount);
        s.SerializeValue(ref AiDifficulty);
        s.SerializeValue(ref DemoCardMode);
        s.SerializeValue(ref FastSingleSheet);
        s.SerializeValue(ref Notice);
    }

    public bool Equals(TdMatchRound other) => Phase == other.Phase && Mode == other.Mode && MatchId == other.MatchId
        && Until == other.Until && NoticeUntil == other.NoticeUntil && Ready == other.Ready && Total == other.Total && WinnerTeam == other.WinnerTeam
        && FourPlayerTeamMode == other.FourPlayerTeamMode && AiCount == other.AiCount && AiDifficulty == other.AiDifficulty
        && DemoCardMode == other.DemoCardMode && FastSingleSheet == other.FastSingleSheet && Notice.Equals(other.Notice);
}

internal struct TdDeckCardEntry : INetworkSerializable, IEquatable<TdDeckCardEntry>
{
    public uint MatchId;
    public byte Slot, DeckIndex, Cost;
    public bool Painting;
    public FixedString128Bytes CardId;
    public FixedString64Bytes Name;
    public FixedString32Bytes Role, SpRecovery, UltimateType;

    public void NetworkSerialize<T>(BufferSerializer<T> s) where T : IReaderWriter
    {
        s.SerializeValue(ref MatchId);
        s.SerializeValue(ref Slot);
        s.SerializeValue(ref DeckIndex);
        s.SerializeValue(ref Painting);
        s.SerializeValue(ref CardId);
        s.SerializeValue(ref Name);
        s.SerializeValue(ref Cost);
        s.SerializeValue(ref Role);
        s.SerializeValue(ref SpRecovery);
        s.SerializeValue(ref UltimateType);
    }

    public bool Equals(TdDeckCardEntry other) => MatchId == other.MatchId && Slot == other.Slot && DeckIndex == other.DeckIndex
        && Painting == other.Painting && CardId.Equals(other.CardId) && Name.Equals(other.Name) && Cost == other.Cost && Role.Equals(other.Role)
        && SpRecovery.Equals(other.SpRecovery) && UltimateType.Equals(other.UltimateType);
}

internal struct TdCardPreviewEntry : INetworkSerializable, IEquatable<TdCardPreviewEntry>
{
    public uint MatchId, JobSeq;
    public byte Slot, Cost;
    public FixedString64Bytes Name;
    public float Health, BasicDamage, SpCost;
    public FixedString32Bytes Role, BasicName, UltimateName, UltimateType, SpRecovery;
    public bool BasicRanged;
    public FixedString128Bytes Summary;

    public void NetworkSerialize<T>(BufferSerializer<T> s) where T : IReaderWriter
    {
        s.SerializeValue(ref MatchId);
        s.SerializeValue(ref Slot);
        s.SerializeValue(ref JobSeq);
        s.SerializeValue(ref Name);
        s.SerializeValue(ref Cost);
        s.SerializeValue(ref Health);
        s.SerializeValue(ref Role);
        s.SerializeValue(ref BasicName);
        s.SerializeValue(ref BasicRanged);
        s.SerializeValue(ref BasicDamage);
        s.SerializeValue(ref UltimateName);
        s.SerializeValue(ref UltimateType);
        s.SerializeValue(ref SpRecovery);
        s.SerializeValue(ref SpCost);
        s.SerializeValue(ref Summary);
    }

    public bool Equals(TdCardPreviewEntry other) =>
        MatchId == other.MatchId && Slot == other.Slot && JobSeq == other.JobSeq && Name.Equals(other.Name)
        && Cost == other.Cost && Health == other.Health && Role.Equals(other.Role) && BasicName.Equals(other.BasicName)
        && BasicRanged == other.BasicRanged && BasicDamage == other.BasicDamage && UltimateName.Equals(other.UltimateName)
        && UltimateType.Equals(other.UltimateType) && SpRecovery.Equals(other.SpRecovery) && SpCost == other.SpCost
        && Summary.Equals(other.Summary);
}

public sealed partial class NetworkFox
{
    private readonly NetworkVariable<TdMatchRound> tdRound = new(new TdMatchRound { AiDifficulty = (byte)TdAiDifficulty.Normal });
    private NetworkList<TdDeckCardEntry> tdMatchCards;
    private NetworkList<TdCardPreviewEntry> tdCardPreviews;
    internal NetworkList<TdCardPreviewEntry> TdCardPreviews => tdCardPreviews;
    private readonly NetworkVariable<byte> tdPending = new();
    private uint tdJobSequence;

    [Serializable] private sealed class TdBlueprintPreview
    {
        public string name, role, basicName, ultimateName, ultimateType, spRecovery, summary;
        public int cost;
        public bool basicRanged;
        public float health, basicDamage, spCost;
    }
    private readonly NetworkVariable<FixedString128Bytes> tdGenStatus = new();
    private readonly NetworkVariable<bool> tdDesignReady = new();
    private readonly NetworkVariable<sbyte> tdSlot = new(-1);

    internal TdMatchRound TdRound => tdRound.Value;
    internal NetworkList<TdDeckCardEntry> TdMatchCards => tdMatchCards;
    internal string TdGenStatus => tdGenStatus.Value.ToString();
    internal bool TdDesignReady => tdDesignReady.Value;
    internal int TdSlot => tdSlot.Value;
    internal bool InTdMatch => TdSlot >= 0 && TdMatchManager.Active?.Round.Phase is
        TdMatchPhase.CardDesign or TdMatchPhase.Battle or TdMatchPhase.Results;

    internal bool InTdDesign => InTdMatch && TdMatchManager.Active.Round.Phase == TdMatchPhase.CardDesign;
    internal bool InTdBattle => InTdMatch && TdMatchManager.Active.Round.Phase is TdMatchPhase.Battle or TdMatchPhase.Results;

    internal void PublishTdRound(TdMatchRound state)
    {
        if (!tdRound.Value.Equals(state)) tdRound.Value = state;
    }

    private bool designWalking, tdBodyHidden;

    private void TdSlotChanged(sbyte previous, sbyte next)
    {
        if (playerCollider != null) playerCollider.isTrigger = next >= 0;
    }

    internal void SetTdSlot(int slot)
    {
        tdSlot.Value = (sbyte)slot;
        designWalking = false;
        tdDesignReady.Value = false;
        tdGenStatus.Value = default;
        tdRetryAt = 0;
        draft.Value = default;
        serverDraftMageTurn = 0;
        if (slot >= 0)
        {
            combatEpoch++;
            foxAnimator.CancelAttack();
            pendingInput = Neutral;
            motionDuration = 0;
            dodging = false;
            body.linearVelocity = Vector2.zero;
        }
    }

    internal void EndTdDesign()
    {
        draft.Value = default;
        serverDraftMageTurn = 0;
        tdGenStatus.Value = default;
    }

    internal void ReturnFromTd(Vector2 spawn)
    {
        SetTdSlot(-1);
        pendingInput = Neutral;
        Warp(spawn);
    }

    private bool CanDesignTd => IsSpawned && IsServer && TdSlot >= 0 && TdMatchManager.Active is { } match
        && match.Round.Phase == TdMatchPhase.CardDesign && ArenaTime < match.Round.Until;

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    internal void TdRemoveCardRpc(uint matchId, byte deckIndex)
    {
        if (!CanDesignTd || TdDesignReady || TdMatchManager.Active.Round.MatchId != matchId) return;
        TdMatchManager.Active.RemoveCard(this, matchId, deckIndex);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    internal void SetTdDesignReadyRpc(bool ready)
    {
        if (!CanDesignTd) return;
        tdDesignReady.Value = ready;
        if (ready) CancelTdJobs(keepPainting: true);
        RefreshTdStatus();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Server)]
    internal void RequestTdReturnLobbyRpc()
    {
        if (CarriesTrialState && TdRound.Phase is TdMatchPhase.Battle or TdMatchPhase.Results)
            TdMatchManager.Active?.ReturnToLobby();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    internal void TdDeployCardRpc(uint matchId, byte handIndex, byte deckIndex, Vector2 worldPos)
    {
        var match = TdMatchManager.Active;
        string reason = "当前无法部署";
        if (!InTdMatch || match.Round.MatchId != matchId || match.Round.Phase != TdMatchPhase.Battle || match.Simulation == null ||
            !match.Simulation.TryDeployCard(TdSlot, handIndex, deckIndex, worldPos, out reason))
            TdDeployRejectedRpc(new FixedString128Bytes(reason));
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    internal void TdTriggerUltimateRpc(uint matchId, uint unitId)
    {
        var match = TdMatchManager.Active;
        string reason = "当前无法释放大招";
        if (!InTdMatch || match.Round.MatchId != matchId || match.Round.Phase != TdMatchPhase.Battle || match.Simulation == null ||
            !match.Simulation.TryTriggerUltimate(TdSlot, unitId, out reason))
            TdDeployRejectedRpc(new FixedString128Bytes(reason));
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    internal void TdFleeRpc(uint matchId) => TdMatchManager.Active?.Flee(this, matchId);

    [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
    private void TdDeployRejectedRpc(FixedString128Bytes reason) => TdMatchManager.Active?.Rejected(reason.ToString());

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server, Delivery = RpcDelivery.Unreliable)]
    internal void TdBattleSnapshotRpc(uint matchId, double time, byte winner, float hp, TdPlayerNetState[] players,
        int count, int offset, TdUnitNetState[] rows)
        => TdMatchManager.Active?.ReceiveSnapshot(matchId, time, winner, hp, players, count, offset, rows);

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
    internal void TdFinalSnapshotRpc(uint matchId, double time, byte winner, float hp, TdPlayerNetState[] players,
        int count, int offset, TdUnitNetState[] rows)
        => TdMatchManager.Active?.ReceiveSnapshot(matchId, time, winner, hp, players, count, offset, rows, final: true);

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
    internal void TdVfxRpc(uint matchId, byte casterTeam, bool isUltimate, FormVfxEvent evt)
        => TdMatchManager.Active?.ReceiveVfx(matchId, casterTeam, isUltimate, evt);

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
    internal void TdBattleEventRpc(TdBattleEvent evt) => TdMatchManager.Active?.ReceiveEvent(evt);

    [Serializable] private sealed class TdRequest
    {
        public string description, balance_tuning, request_id;
        public int skill_point_limit, owner_slot;
        public uint room_match_id;
        public bool demo, free_mode, fast_single_sheet;
    }

    private sealed class TdJob
    {
        internal uint MatchId, Sequence;
        internal string Url;
        internal bool SupportsPlayable;
        internal int DeckIndex = -1;
        internal bool DeadlineArtRequested, BaseInstalled;
        internal bool SupportsRescue, Rescuing, HasPreview, TriedResume;
        internal double StartedAt;
        internal string Stage = "正在连接生成服务";
        internal UnityWebRequest Request;
        internal Coroutine Routine;
    }

    internal const int TdDeckLimit = 8;
    internal const int TdPendingLimit = 4;
    private readonly List<TdJob> tdJobs = new(TdPendingLimit);
    private double tdRetryAt, tdNextEstimateAt;
    internal int TdPending => tdPending.Value;

    private void SubmitTdPromptFromChat(string text)
    {
        if (TdDesignReady) { TdError("已准备，取消准备后可继续生成卡"); return; }
        if (!CanDesignTd) { TdError("本局设计已截止"); return; }
        var match = TdMatchManager.Active;
        if (tdJobs.Count >= TdPendingLimit || match.CountCards(TdSlot) + TdPending >= TdDeckLimit)
        {
            TdError(tdJobs.Count >= TdPendingLimit ? $"已有 {TdPendingLimit} 项生成任务，请稍候" : $"本局卡库上限 {TdDeckLimit} 张");
            return;
        }
        var round = match.Round;
        var job = new TdJob { MatchId = round.MatchId, StartedAt = ArenaTime, Sequence = ++tdJobSequence };
        tdJobs.Add(job);
        UpdateTdPending();
        RefreshTdStatus();
        job.Routine = StartCoroutine(GenerateTdCard(job, new TdRequest
        {
            description = text, owner_slot = TdSlot, room_match_id = round.MatchId, demo = round.DemoCardMode, fast_single_sheet = round.FastSingleSheet,
            request_id = Guid.NewGuid().ToString("N"),
            free_mode = match.Room.ArenaFreeMode, skill_point_limit = Math.Max(1, (int)match.Room.SkillPointLimit),
            balance_tuning = WorkshopBalanceTuning.WireString
        }));
    }

    private void TdError(string reason)
    {
        tdRetryAt = ArenaTime + 3;
        tdGenStatus.Value = new FixedString128Bytes(CleanChatText(reason ?? "生成失败，请重试", 40));
    }

    private void UpdateTdPending()
    {
        byte pending = 0;
        foreach (var job in tdJobs) if (job.DeckIndex < 0) pending++;
        tdPending.Value = pending;
    }

    internal void RefreshTdStatus()
    {
        if (!CanDesignTd || ArenaTime < tdRetryAt) return;
        tdRetryAt = 0;
        string status;
        if (TdPending > 0)
        {
            var first = tdJobs.Find(j => j.DeckIndex < 0);
            string count = TdPending > 1 ? $"{TdPending}项 · " : "";
            string estimate = "等待蓝图";
            if (TdMatchManager.Active.MedianGenerationSeconds is double median)
            {
                double remaining = median - (ArenaTime - first.StartedAt);
                estimate = remaining > 0 ? $"预计还需{Math.Ceiling(remaining)}秒" : "已超过本局中位耗时";
            }
            // Reserve room for the estimate in the existing 128-byte network string.
            status = count + CleanChatText(first.Stage, 40 - count.Length - estimate.Length - 3) + " · " + estimate;
            tdNextEstimateAt = ArenaTime + 1;
        }
        else if (draft.Value.Length != 0) status = "撰写中";
        else
        {
            int count = TdMatchManager.Active.CountCards(TdSlot);
            status = count == 0 ? "" : $"已入库 {count} 张";
        }
        tdGenStatus.Value = new FixedString128Bytes(CleanChatText(status, 40));
    }

    internal void ExpireTdError()
    {
        if ((tdRetryAt != 0 && ArenaTime >= tdRetryAt) || (TdPending > 0 && ArenaTime >= tdNextEstimateAt))
            RefreshTdStatus();
    }

    private bool TdJobCurrent(TdJob job) => IsSpawned && IsServer && TdSlot >= 0 && tdJobs.Contains(job)
        && TdMatchManager.Active is { } match && match.Round.MatchId == job.MatchId
        && (CanDesignTd || job.DeckIndex >= 0 && match.Round.Phase is (TdMatchPhase.CardDesign or TdMatchPhase.Battle));

    [Serializable] private sealed class TdServiceCapabilities { public bool td_idempotent_submit, td_degrade_and_resume, td_playable; }

    private static bool TemporaryTdFailure(UnityWebRequest request) =>
        request.result is UnityWebRequest.Result.ConnectionError or UnityWebRequest.Result.DataProcessingError
        || request.responseCode is 408 or 429 or 500 or 502 or 503 or 504 or >= 520 and <= 524;

    private IEnumerator TdRequestWithRetry(TdJob job, Func<UnityWebRequest> create, string action,
        bool submitting = false, bool replaySafe = true)
    {
        for (int retry = 0; TdJobCurrent(job); retry++)
        {
            job.Request?.Dispose();
            job.Request = create();
            ConfigureGenerationRequest(job.Request);
            yield return job.Request.SendWebRequest();
            if (!TdJobCurrent(job) || !TemporaryTdFailure(job.Request)) yield break;
            // A full queue explicitly declined admission, including on an older service.
            if (submitting && job.Request.responseCode != 429 && (!replaySafe || retry >= 4)) yield break;
            job.Stage = $"{action}暂不可用，重试 {retry + 1}…";
            RefreshTdStatus();
            yield return new WaitForSecondsRealtime(Mathf.Min(4f, .5f * (1 << Math.Min(retry, 3))));
        }
    }

    private IEnumerator GenerateTdCard(TdJob job, TdRequest body)
    {
        try
        {
            yield return TdRequestWithRetry(job, () => UnityWebRequest.Get(LocalGenerationService + "/health"), "连接");
            if (!TdJobCurrent(job)) yield break;
            if (!TryReadGenerationReply(job.Request, out var health, out string error)
                || !health.td_pipeline || !(health.configured || body.demo))
            {
                TdError(error ?? (!health.td_pipeline ? "请更新房主的塔防生成服务" : "请在房主的 AIService 中配置生成服务"));
                yield break;
            }

            var capabilities = JsonUtility.FromJson<TdServiceCapabilities>(job.Request.downloadHandler.text);
            job.SupportsRescue = capabilities.td_degrade_and_resume;
            job.SupportsPlayable = capabilities.td_playable;
            string json = JsonUtility.ToJson(body);
            yield return TdRequestWithRetry(job,
                () => UnityWebRequest.Post(LocalGenerationService + "/v1/td/cards", json, "application/json"),
                "提交", submitting: true, replaySafe: capabilities.td_idempotent_submit);
            if (!TdJobCurrent(job)) yield break;
            if (!TryReadGenerationReply(job.Request, out var accepted, out error)
                || !Guid.TryParseExact(accepted.job_id, "N", out _))
            {
                TdError(error ?? "生成服务返回了无效任务编号");
                yield break;
            }
            job.Url = LocalGenerationService + "/v1/td/jobs/" + accepted.job_id;
            job.Stage = !string.IsNullOrEmpty(accepted.stage) ? accepted.stage : accepted.queue_position > 0
                ? $"排队中（前方还有 {accepted.queue_position} 项）" : "正在排队";
            RefreshTdStatus();
            while (TdJobCurrent(job))
            {
                yield return new WaitForSecondsRealtime(1.5f);
                if (!TdJobCurrent(job)) yield break;
                yield return TdRequestWithRetry(job, () => UnityWebRequest.Get(job.Url), "查询");
                if (!TdJobCurrent(job)) yield break;
                if (!TryReadGenerationReply(job.Request, out var reply, out error))
                {
                    TdError(error ?? reply?.error);
                    yield break;
                }
                if (reply.job_id != accepted.job_id)
                {
                    TdError("生成服务返回了不匹配的任务编号");
                    yield break;
                }
                if (job.DeckIndex < 0 && reply.playable_ready && reply.status != "ready" && !TdDesignReady)
                {
                    yield return TdRequestWithRetry(job, () => UnityWebRequest.Get(job.Url + "/playable"), "获取即玩版");
                    if (!TdJobCurrent(job)) yield break;
                    if (!TryReadGenerationReply(job.Request, out var playable, out error) || playable.job_id != accepted.job_id
                        || playable.status != "playable")
                    {
                        TdError(error ?? "即玩版任务不匹配");
                        yield break;
                    }
                    var match = TdMatchManager.Active;
                    int index = match.CountCards(TdSlot);
                    if (!match.AcceptCard(this, job.MatchId, ReadGeneratedPng(playable), out error, painting: true))
                    {
                        TdError(error);
                        yield break;
                    }
                    job.DeckIndex = index;
                    RemoveTdPreview(job);
                    UpdateTdPending();
                    match.RecordGenerationSeconds(ArenaTime - job.StartedAt);
                    RefreshTdStatus();
                }
                if (job.DeckIndex >= 0 && reply.base_ready && !job.BaseInstalled && reply.status != "ready")
                {
                    // The next poll may already have the final art. Retry this optional download on that poll.
                    job.Request.Dispose();
                    job.Request = UnityWebRequest.Get(job.Url + "/base");
                    ConfigureGenerationRequest(job.Request);
                    yield return job.Request.SendWebRequest();
                    if (!TdJobCurrent(job)) yield break;
                    if (TryReadGenerationReply(job.Request, out var baseArt, out _) && baseArt.job_id == accepted.job_id
                        && baseArt.status == "base_ready")
                        job.BaseInstalled = TdMatchManager.Active.UpgradeCardArt(TdSlot, job.DeckIndex, job.MatchId,
                            ReadGeneratedPng(baseArt), keepPainting: true);
                }
                if (reply.status == "failed")
                {
                    RemoveTdPreview(job);
                    if (reply.can_resume && !job.TriedResume && (job.DeckIndex >= 0 || !TdDesignReady && TdMatchManager.Active.Round.Until - ArenaTime >= 25))
                    {
                        job.TriedResume = true;
                        job.Stage = "补绘缺失图集中…";
                        RefreshTdStatus();
                        job.Request.Dispose();
                        job.Request = UnityWebRequest.Post(job.Url + "/resume", "{}", "application/json");
                        ConfigureGenerationRequest(job.Request);
                        yield return job.Request.SendWebRequest();
                        if (!TdJobCurrent(job)) yield break;
                        // A lost acknowledgement can still mean the original job was requeued.
                        if (job.Request.responseCode == 202 || TemporaryTdFailure(job.Request)) continue;
                    }
                    if (job.DeckIndex < 0) TdError(reply.error);
                    yield break;
                }
                if (reply.status == "ready")
                {
                    byte[] png = ReadGeneratedPng(reply);
                    if (job.DeckIndex >= 0) TdMatchManager.Active.UpgradeCardArt(TdSlot, job.DeckIndex, job.MatchId, png);
                    else if (TdMatchManager.Active?.AcceptCard(this, job.MatchId, png, out error) != true) TdError(error);
                    else TdMatchManager.Active.RecordGenerationSeconds(ArenaTime - job.StartedAt);
                    yield break;
                }
                if (reply.status is not ("queued" or "running"))
                {
                    TdError("生成服务返回了未知状态");
                    yield break;
                }
                if (job.DeckIndex < 0 && !job.HasPreview && !string.IsNullOrEmpty(reply.blueprint_preview?.name))
                    AddTdPreview(job, reply.blueprint_preview);
                job.Stage = !string.IsNullOrEmpty(reply.stage) ? reply.stage : reply.status == "queued"
                    ? $"排队中（前方还有 {reply.queue_position} 项）" : "生成中";
                RefreshTdStatus();
            }
        }
        finally
        {
            job.Request?.Dispose();
            job.Request = null;
            if (!job.Rescuing && !CanRescue(job)) FinishTdJob(job);
        }
    }

    private void AddTdPreview(TdJob job, TdBlueprintPreview p)
    {
        var entry = new TdCardPreviewEntry { MatchId = job.MatchId, Slot = (byte)TdSlot, JobSeq = job.Sequence,
            Cost = (byte)Mathf.Clamp(p.cost, 2, 8), Health = p.health, BasicRanged = p.basicRanged,
            BasicDamage = p.basicDamage, SpCost = p.spCost };
        entry.Name.CopyFromTruncated(p.name ?? "");
        entry.Role.CopyFromTruncated(p.role ?? "");
        entry.BasicName.CopyFromTruncated(p.basicName ?? "");
        entry.UltimateName.CopyFromTruncated(p.ultimateName ?? "");
        entry.UltimateType.CopyFromTruncated(p.ultimateType ?? "");
        entry.SpRecovery.CopyFromTruncated(p.spRecovery ?? "");
        entry.Summary.CopyFromTruncated(p.summary ?? "");
        TdMatchManager.Active.Carrier.TdCardPreviews.Add(entry);
        job.HasPreview = true;
    }

    private void RemoveTdPreview(TdJob job)
    {
        if (!job.HasPreview) return;
        job.HasPreview = false;
        var previews = TdMatchManager.Active?.Carrier?.TdCardPreviews;
        if (previews == null) return;
        for (int i = previews.Count - 1; i >= 0; i--)
            if (previews[i].MatchId == job.MatchId && previews[i].Slot == TdSlot && previews[i].JobSeq == job.Sequence)
                previews.RemoveAt(i);
    }

    private void FinishTdJob(TdJob job)
    {
        RemoveTdPreview(job);
        if (!tdJobs.Remove(job) || !IsSpawned) return;
        if (job.DeckIndex >= 0) TdMatchManager.Active?.EndPainting(TdSlot, job.DeckIndex, job.MatchId);
        UpdateTdPending();
        RefreshTdStatus();
    }

    private bool CanRescue(TdJob job) => job.DeckIndex < 0 && job.Url != null && job.SupportsRescue && !TdDesignReady
        && TdMatchManager.Active is { } match && match.Round.MatchId == job.MatchId
        && match.Round.Phase == TdMatchPhase.CardDesign && ArenaTime >= match.Round.Until
        && ArenaTime < match.Round.Until + TdMatchManager.RescueSeconds;

    internal bool BeginDeadlineRescue(long deadlineMs)
    {
        bool waiting = false;
        foreach (var job in tdJobs.ToArray())
        {
            if (job.DeckIndex >= 0 && job.SupportsRescue && !job.DeadlineArtRequested)
            {
                job.DeadlineArtRequested = true;
                StartCoroutine(RequestDeadlineArt(job, deadlineMs));
            }
            if (!CanRescue(job)) continue;
            waiting = true;
            if (job.Rescuing) continue;
            job.Rescuing = true;
            StopTdRequest(job);
            job.Routine = StartCoroutine(RescueTdCard(job, deadlineMs));
        }
        return waiting;
    }

    private IEnumerator RequestDeadlineArt(TdJob job, long deadlineMs)
    {
        // Do not hold up battle. The ordinary job poll consumes any successfully published art.
        using var request = UnityWebRequest.Post(job.Url + "/degrade",
            "{\"keep_drawing\":true,\"deadline_ms\":" + deadlineMs + "}", "application/json");
        ConfigureGenerationRequest(request);
        request.timeout = TdMatchManager.RescueSeconds;
        yield return request.SendWebRequest();
    }

    private IEnumerator RescueTdCard(TdJob job, long deadlineMs)
    {
        try
        {
            job.Request = UnityWebRequest.Post(job.Url + "/degrade", "{\"deadline_ms\":" + deadlineMs + "}", "application/json");
            ConfigureGenerationRequest(job.Request);
            yield return job.Request.SendWebRequest();
            if (CanRescue(job) && TryReadGenerationReply(job.Request, out var reply, out _)
                && reply.status == "ready" && job.Url.EndsWith("/" + reply.job_id, StringComparison.Ordinal))
                TdMatchManager.Active.AcceptCard(this, job.MatchId, ReadGeneratedPng(reply), out _, allowDeadlineDegrade: true);
        }
        finally
        {
            job.Request?.Dispose();
            job.Request = null;
            FinishTdJob(job);
        }
    }

    private void StopTdRequest(TdJob job)
    {
        job.Request?.Abort();
        if (job.Routine != null) StopCoroutine(job.Routine);
        job.Request?.Dispose();
        job.Request = null;
    }

    internal void CancelTdJobs(bool keepPainting = false)
    {
        var jobs = tdJobs.ToArray();
        foreach (var job in jobs)
        {
            if (keepPainting && job.DeckIndex >= 0) continue;
            if (job.DeckIndex >= 0) TdMatchManager.Active?.EndPainting(TdSlot, job.DeckIndex, job.MatchId);
            CancelTdJob(job);
        }
        if (IsSpawned && IsServer) UpdateTdPending();
    }

    private void CancelTdJob(TdJob job)
    {
        tdJobs.Remove(job);
        RemoveTdPreview(job);
        StopTdRequest(job);
        if (job.SupportsPlayable && job.Url != null) CancelServiceJob(job.Url);
    }

    internal void RemapTdJobsAfterRemoval(uint matchId, int removed)
    {
        foreach (var job in tdJobs.ToArray())
        {
            if (job.MatchId != matchId) continue;
            if (job.DeckIndex == removed) CancelTdJob(job);
            else if (job.DeckIndex > removed) job.DeckIndex--;
        }
    }

    private static void CancelServiceJob(string url)
    {
        var request = UnityWebRequest.Post(url + "/cancel", "{}", "application/json");
        ConfigureGenerationRequest(request);
        request.timeout = 3;
        try { request.SendWebRequest().completed += _ => request.Dispose(); }
        catch (InvalidOperationException) { request.Dispose(); }
    }

    private FormTransfer tdDownload;
    private string tdRequested;
    private double tdRequestDeadline;
    private uint tdRequestedMatch;
    private readonly Dictionary<(uint Match, string Id), (int Count, double After)> tdFailures = new();
    private readonly HashSet<(uint, ulong)> tdSending = new();

    internal void ClearTdDownload()
    {
        tdFailures.Clear();
        ResetTdTransfer();
    }

    private void FailTdTransfer()
    {
        var key = (tdRequestedMatch, tdRequested);
        tdFailures.TryGetValue(key, out var previous);
        int count = previous.Count + 1;
        tdFailures[key] = (count, Time.unscaledTimeAsDouble + Math.Min(120, 4 * count));
        ResetTdTransfer();
    }

    private void ResetTdTransfer()
    {
        tdRequested = null;
        tdDownload = null;
        tdRequestDeadline = 0;
    }

    internal void FetchTdCards()
    {
        if (IsServer || !IsSpawned || !CarriesTrialState || !InTdAssetPhase) return;
        double now = Time.unscaledTimeAsDouble;
        var match = TdMatchManager.Active;
        if (match == null) return;
        if (tdRequested != null)
        {
            if (now < tdRequestDeadline) return;
            FailTdTransfer();
        }
        foreach (var entry in tdMatchCards)
        {
            if (entry.MatchId != TdRound.MatchId) continue;
            string id = entry.CardId.ToString();
            if (match.StarterById(id) != null || match.Atlas(id) != null || tdFailures.TryGetValue((entry.MatchId, id), out var failure) && now < failure.After) continue;
            tdRequestedMatch = entry.MatchId;
            tdRequested = id;
            tdRequestDeadline = now + 6;
            RequestTdCardPngRpc(entry.MatchId, entry.CardId);
            break;
        }
    }

    private bool InTdAssetPhase => TdRound.Phase is TdMatchPhase.CardDesign or TdMatchPhase.Battle or TdMatchPhase.Results;

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void RequestTdCardPngRpc(uint matchId, FixedString128Bytes cardId, RpcParams rpcParams = default)
    {
        ulong client = rpcParams.Receive.SenderClientId;
        if (!CarriesTrialState || !InTdAssetPhase || matchId != TdRound.MatchId
            || TdMatchManager.Active is not { } match || !match.TryGetPng(cardId.ToString(), out var bytes) || !tdSending.Add((matchId, client))) return;
        StartCoroutine(SendTdPng(matchId, client, cardId, bytes));
    }

    private IEnumerator SendTdPng(uint matchId, ulong client, FixedString128Bytes id, byte[] bytes)
    {
        try
        {
            BeginTdCardDownloadRpc(matchId, id, bytes.Length, RpcTarget.Single(client, RpcTargetUse.Temp));
            for (int offset = 0; offset < bytes.Length; offset += FormChunkBytes)
            {
                if (!IsSpawned || !InTdAssetPhase || TdRound.MatchId != matchId || !NetworkManager.ConnectedClients.ContainsKey(client)) yield break;
                var part = new byte[Math.Min(FormChunkBytes, bytes.Length - offset)];
                Buffer.BlockCopy(bytes, offset, part, 0, part.Length);
                TdCardDownloadChunkRpc(matchId, id, offset, part, RpcTarget.Single(client, RpcTargetUse.Temp));
                if (offset + part.Length < bytes.Length) yield return null;
            }
        }
        finally { tdSending.Remove((matchId, client)); }
    }

    [Rpc(SendTo.SpecifiedInParams, InvokePermission = RpcInvokePermission.Server)]
    private void BeginTdCardDownloadRpc(uint matchId, FixedString128Bytes cardId, int size, RpcParams rpcParams = default)
    {
        if (IsServer || !CarriesTrialState || !InTdAssetPhase || matchId != TdRound.MatchId
            || tdRequested != cardId.ToString() || size < 33 || size > FormAtlas.MaxBytes) return;
        tdDownload = new FormTransfer(tdRequested, size, Time.unscaledTimeAsDouble);
        tdRequestDeadline = tdDownload.Deadline;
    }

    [Rpc(SendTo.SpecifiedInParams, InvokePermission = RpcInvokePermission.Server)]
    private void TdCardDownloadChunkRpc(uint matchId, FixedString128Bytes cardId, int offset, byte[] part, RpcParams rpcParams = default)
    {
        if (IsServer || !InTdAssetPhase || matchId != TdRound.MatchId || tdDownload == null || tdRequested != cardId.ToString()) return;
        if (!tdDownload.Append(offset, part)) { FailTdTransfer(); return; }
        tdRequestDeadline = Time.unscaledTimeAsDouble + FormTransferTimeout;
        if (tdDownload.Received != tdDownload.Bytes.Length) return;
        if (!tdDownload.Complete || TdMatchManager.Active?.InstallDownloaded(matchId, tdRequested, tdDownload.Bytes) != true)
        {
            FailTdTransfer();
            return;
        }
        tdFailures.Remove((matchId, tdRequested));
        ResetTdTransfer();
    }
}
