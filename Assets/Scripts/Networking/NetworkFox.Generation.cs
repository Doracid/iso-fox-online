using System;
using System.Collections;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Networking;

public sealed partial class NetworkFox
{
    internal const string LocalGenerationService = "http://127.0.0.1:8768";
    private const int RequiredGenerationPipeline = 25;
    // Fits FixedString4096Bytes even when every UTF-16 character uses three UTF-8 bytes.
    public const int GenerationDescriptionLimit = 1000;
    internal const int WorkshopPayloadByteLimit = 3600;
    public const double GenerationTimeout = 2500d;
    private bool generatingForOwner;
    private bool serverWorkshopGeneration;
    private uint nextGenerationSequence;
    private uint serverGenerationSequence;
    private FormTransfer generatedDownload;
    private byte[] offeredGeneratedPng, pendingGeneratedPng;
    private UnityWebRequest generationHttp;

    private bool GenerationActive => IsTransforming || serverWorkshopGeneration;
    private bool IsActiveGeneration(uint sequence) => GenerationActive && sequence == serverGenerationSequence;
    internal uint NextGenerationSequence() => ++nextGenerationSequence;

    [Serializable]
    private sealed class GenerationRequest
    {
        public string description;
        public bool room_workshop;
        public int skill_point_limit;
        public bool free_mode;
        public string balance_tuning;
    }
    [Serializable] private sealed class WorkshopGenerationRequest { public string description; public bool room_workshop; public CharacterWorkshop.WorkshopArtSpec workshop; }
    [Serializable] private sealed class GenerationReply
    {
        public string job_id;
        public string status;
        public string error;
        public string png_base64;
        public string animation_mode;
        public string stage;
        public string route_label;
        public int pipeline_version;
        public bool configured, td_pipeline, can_resume, playable_ready, base_ready;
        public TdBlueprintPreview blueprint_preview;
        public int queue_position;
        public bool room_workshop;
        public bool workshop_pipeline;
    }

    public bool RequestGeneration(uint turn, uint sequence, string description)
    {
        if (!IsSpawned || !IsLocalHuman || FormsLocked || IsInChallenge || string.IsNullOrWhiteSpace(description)
            || description.Length > GenerationDescriptionLimit)
            return false;
        generatedDownload = null;
        GenerateForOwnerRpc(turn, sequence, new FixedString4096Bytes(description), false);
        return true;
    }

    internal bool RequestWorkshopGeneration(uint sequence, string payload)
    {
        if (!IsSpawned || !IsLocalHuman || FormsLocked || IsInChallenge || IsTransforming || workshop?.MageGenerating == true
            || string.IsNullOrWhiteSpace(payload)
            || System.Text.Encoding.UTF8.GetByteCount(payload) > WorkshopPayloadByteLimit)
            return false;
        generatedDownload = null;
        GenerateForOwnerRpc(0, sequence, new FixedString4096Bytes(payload), true);
        return true;
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void GenerateForOwnerRpc(uint turn, uint sequence, FixedString4096Bytes description, bool fromWorkshop)
    {
        if (IsAiPlayer) return;
        if (FormsLocked)
        {
            GenerationErrorRpc(sequence, FormLockNotice);
            return;
        }
        if (fromWorkshop || InMatchArena || CapitalScenery.NearShop(body.position) != 5)
        {
            GenerationErrorRpc(sequence, "请到教堂找黑米粥委托变身；不再接受手动属性蓝图。");
            return;
        }
        string raw = description.ToString();
        string prompt;
        if (fromWorkshop)
        {
            prompt = raw.Trim();
            if (prompt.Length == 0 || System.Text.Encoding.UTF8.GetByteCount(prompt) > WorkshopPayloadByteLimit)
            {
                GenerationErrorRpc(sequence, "工坊角色蓝图内容为空或过长。");
                return;
            }
        }
        else
        {
            prompt = CleanChatText(raw, GenerationDescriptionLimit).Trim();
            if (prompt.Length == 0 || raw.Length > GenerationDescriptionLimit)
            {
                GenerationErrorRpc(sequence, "请输入 1 到 1000 字的角色描述。");
                return;
            }
        }
        if (generatingForOwner || GenerationActive)
        {
            GenerationErrorRpc(sequence, "你的形态正在生成，请稍候。");
            return;
        }
        generatingForOwner = true;
        serverGenerationSequence = sequence;
        if (fromWorkshop)
        {
            serverWorkshopGeneration = true;
            transformationDeadline = Time.unscaledTimeAsDouble + GenerationTimeout;
            workshopEffectUntil.Value = NetworkManager.ServerTime.Time + GenerationTimeout;
            GenerationProgressRpc(sequence, "正在连接房主的 AI 工坊服务…");
        }
        else
        {
            StartTransformation();
            GenerationProgressRpc(sequence, MageWaiting.ToString());
        }
        StartCoroutine(GenerateForOwner(sequence, prompt, fromWorkshop));
    }

    private IEnumerator GenerateForOwner(uint sequence, string prompt, bool fromWorkshop)
    {
        try
        {
            bool useWorkshopPipeline = false;
            using (var healthRequest = UnityWebRequest.Get(LocalGenerationService + "/health"))
            {
                yield return SendGenerationRequest(healthRequest);
                if (!IsActiveGeneration(sequence))
                    yield break;
                if (!TryReadGenerationReply(healthRequest, out var health, out string error))
                {
                    FailGeneration(sequence, error);
                    yield break;
                }
                if (health.pipeline_version < RequiredGenerationPipeline)
                {
                    FailGeneration(sequence, $"房主的 AI 服务是第 {health.pipeline_version} 版，请关闭旧服务并启动第 {RequiredGenerationPipeline} 版。");
                    yield break;
                }
                if (fromWorkshop && !health.room_workshop)
                {
                    FailGeneration(sequence, "请房主重启最新版 AI 服务，再为好友生成工坊外观。");
                    yield break;
                }
                if (!health.configured)
                {
                    FailGeneration(sequence, "房主的 AI 服务需要配置战斗设计和绘图模型。");
                    yield break;
                }
                useWorkshopPipeline = fromWorkshop && health.workshop_pipeline;
            }

            CharacterWorkshop.WorkshopArtSpec parsedSpec = null;
            if (fromWorkshop && prompt.StartsWith("{"))
            {
                try { parsedSpec = JsonUtility.FromJson<CharacterWorkshop.WorkshopArtSpec>(prompt); }
                catch (ArgumentException) { parsedSpec = null; }
            }
            string fallbackDesc = parsedSpec != null
                ? ((parsedSpec.name ?? "") + " " + (parsedSpec.appearance ?? "")).Trim()
                : prompt;
            if (fallbackDesc.Length > GenerationDescriptionLimit)
                fallbackDesc = fallbackDesc.Substring(0, GenerationDescriptionLimit);

            string submitUrl = useWorkshopPipeline
                ? LocalGenerationService + "/v1/workshop/forms"
                : LocalGenerationService + "/v1/forms";
            string pollPrefix = useWorkshopPipeline
                ? LocalGenerationService + "/v1/workshop/jobs/"
                : LocalGenerationService + "/v1/jobs/";
            MatchArena activeArena = MatchArena.Active;
            int roomLimit = activeArena != null ? activeArena.SkillPointLimit : WorkshopBudget.DefaultLimit;
            bool roomFreeMode = activeArena != null && activeArena.FreeMode;
            WorkshopBalanceTuning.EnsureHostSavedLoaded();
            string roomTuning = WorkshopBalanceTuning.WireString ?? string.Empty;
            string json = useWorkshopPipeline
                ? JsonUtility.ToJson(new WorkshopGenerationRequest
                {
                    description = fallbackDesc,
                    room_workshop = true,
                    workshop = parsedSpec
                })
                : JsonUtility.ToJson(new GenerationRequest
                {
                    description = fallbackDesc,
                    room_workshop = fromWorkshop,
                    skill_point_limit = roomLimit,
                    free_mode = roomFreeMode,
                    balance_tuning = roomTuning
                });
            double deadline = Time.unscaledTimeAsDouble + GenerationTimeout - 90d;
            string jobId = null;
            string stage = null;
            while (IsActiveGeneration(sequence) && Time.unscaledTimeAsDouble < deadline)
            {
                using var submit = UnityWebRequest.Post(submitUrl, json, "application/json");
                yield return SendGenerationRequest(submit);
                if (!IsActiveGeneration(sequence))
                    yield break;
                if (submit.responseCode == 429)
                {
                    if (stage == null)
                    {
                        stage = "正在排队，轮到你时会自动开始。";
                        GenerationProgressRpc(sequence, stage);
                    }
                    yield return new WaitForSecondsRealtime(4f);
                    continue;
                }
                if (!TryReadGenerationReply(submit, out var accepted, out string error)
                    || !Guid.TryParseExact(accepted.job_id, "N", out _))
                {
                    FailGeneration(sequence, error ?? "生成服务未返回任务编号。");
                    yield break;
                }
                jobId = accepted.job_id;
                stage = fromWorkshop
                    ? (!string.IsNullOrWhiteSpace(accepted.route_label)
                        ? $"房主的 AI 已启动{accepted.route_label}…"
                        : "房主的 AI 正在生成工坊外观…")
                    : "正在设计形态和技能…";
                GenerationProgressRpc(sequence, stage);
                break;
            }

            while (IsActiveGeneration(sequence) && jobId != null && Time.unscaledTimeAsDouble < deadline)
            {
                yield return new WaitForSecondsRealtime(1.5f);
                if (!IsActiveGeneration(sequence))
                    yield break;
                using var poll = UnityWebRequest.Get(pollPrefix + jobId);
                yield return SendGenerationRequest(poll);
                if (!IsActiveGeneration(sequence))
                    yield break;
                if (!TryReadGenerationReply(poll, out var reply, out string error) || reply.status == "failed")
                {
                    FailGeneration(sequence, error ?? reply?.error ?? "这次生成失败了。");
                    yield break;
                }
                if (reply.status == "ready")
                {
                    byte[] png = ReadGeneratedPng(reply);
                    if (png == null)
                        FailGeneration(sequence, "生成服务没有返回完整的战斗形态。");
                    else
                        yield return SendGeneratedImage(sequence, png);
                    yield break;
                }
                if (!string.IsNullOrWhiteSpace(reply.stage) && reply.stage != stage)
                {
                    stage = reply.stage;
                    GenerationProgressRpc(sequence, stage);
                }
            }
            FailGeneration(sequence, "等待生成超时，请重试。");
        }
        finally
        {
            generatingForOwner = false;
        }
    }

    private static void ConfigureGenerationRequest(UnityWebRequest request)
    {
        request.timeout = 20;
        request.redirectLimit = 0;
        string token = Environment.GetEnvironmentVariable("AI_SERVICE_TOKEN");
        if (!string.IsNullOrEmpty(token))
            request.SetRequestHeader("Authorization", "Bearer " + token);
    }

    private IEnumerator SendGenerationRequest(UnityWebRequest request)
    {
        ConfigureGenerationRequest(request);
        generationHttp = request;
        try
        {
            yield return request.SendWebRequest();
        }
        finally
        {
            generationHttp = null;
        }
    }

    private static bool TryReadGenerationReply(UnityWebRequest request, out GenerationReply reply, out string error)
    {
        reply = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(request.downloadHandler.text))
                reply = JsonUtility.FromJson<GenerationReply>(request.downloadHandler.text);
        }
        catch (ArgumentException)
        {
            // Some hosting errors return a plain-text or HTML body.
        }
        if (request.result != UnityWebRequest.Result.Success)
        {
            error = string.IsNullOrWhiteSpace(reply?.error) ? "房主的 AI 生成服务暂不可用。" : reply.error;
            return false;
        }
        error = reply == null ? "生成服务的响应无法读取。" : null;
        return reply != null;
    }

    private static byte[] ReadGeneratedPng(GenerationReply reply)
    {
        if (reply.animation_mode != FormAtlas.FoxSheetMode || string.IsNullOrEmpty(reply.png_base64)
            || reply.png_base64.Length > (FormAtlas.MaxBytes + 2) / 3 * 4)
            return null;
        try
        {
            byte[] png = Convert.FromBase64String(reply.png_base64);
            return FormAtlas.ValidHeader(png) ? png : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private IEnumerator SendGeneratedImage(uint sequence, byte[] png)
    {
        var id = new FixedString128Bytes(FormAtlas.Hash(png));
        offeredGeneratedPng = png;

        BeginGeneratedImageRpc(sequence, id, png.Length);
        for (int offset = 0; offset < png.Length && IsSpawned && IsActiveGeneration(sequence); offset += FormChunkBytes)
        {
            int size = Math.Min(FormChunkBytes, png.Length - offset);
            var chunk = new byte[size];
            Buffer.BlockCopy(png, offset, chunk, 0, size);
            GeneratedImageChunkRpc(sequence, offset, chunk);
            yield return null;
        }
        if (IsActiveGeneration(sequence))
            transformationDeadline = Time.unscaledTimeAsDouble + FormTransferTimeout + 5d;
    }

    private void FailGeneration(uint sequence, string error)
    {
        if (!IsActiveGeneration(sequence))
            return;
        FinishServerGeneration(false);
        GenerationErrorRpc(sequence, error);
    }

    private void FinishServerGeneration(bool saved)
    {
        if (!serverWorkshopGeneration)
        {
            FinishTransformation(saved);
            return;
        }
        serverWorkshopGeneration = false;
        workshopEffectUntil.Value = 0d;
        offeredGeneratedPng = null;
    }

    [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
    private void GenerationProgressRpc(uint sequence, string stage) => workshop?.UpdateGeneration(sequence, stage);

    [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
    private void GenerationErrorRpc(uint sequence, string error)
    {
        if (workshop == null || !workshop.IsWaitingForGeneration(sequence))
            return;
        generatedDownload = null;
        GameAudio.Play("UI/UI_Error", Vector2.zero, true);
        workshop.FinishGeneration(sequence, null, error);
    }

    [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
    private void BeginGeneratedImageRpc(uint sequence, FixedString128Bytes id, int length)
    {
        if (workshop == null || !workshop.IsWaitingForGeneration(sequence))
            return;
        if (!FormLibrary.ValidId(id.ToString()) || length < 33 || length > FormAtlas.MaxBytes)
        {
            RejectGeneratedImage(sequence, "收到的图集信息无效。");
            return;
        }
        generatedDownload = new FormTransfer(id.ToString(), length, Time.unscaledTimeAsDouble);
        workshop.UpdateGeneration(sequence, "正在接收精灵图集…");
    }

    [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
    private void GeneratedImageChunkRpc(uint sequence, int offset, byte[] chunk)
    {
        if (workshop == null || !workshop.IsWaitingForGeneration(sequence) || generatedDownload == null)
            return;
        if (Time.unscaledTimeAsDouble > generatedDownload.Deadline || !generatedDownload.Append(offset, chunk))
        {
            RejectGeneratedImage(sequence, "接收图集失败，请重试。");
            return;
        }
        if (generatedDownload.Received == generatedDownload.Bytes.Length)
        {
            FormTransfer finished = generatedDownload;
            generatedDownload = null;
            if (finished.Complete)
                workshop.FinishGeneration(sequence, finished.Bytes, null);
            else
                RejectGeneratedImage(sequence, "收到的图集文件不完整。");
        }
    }

    private void RejectGeneratedImage(uint sequence, string error)
    {
        generatedDownload = null;
        workshop.FinishGeneration(sequence, null, error);
        ReportGeneratedFormResultRpc(sequence, false, false);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    internal void ReportGeneratedFormResultRpc(uint sequence, bool saved, bool equip)
    {
        if (!IsActiveGeneration(sequence) || offeredGeneratedPng == null)
            return;

        if (saved && equip && !serverWorkshopGeneration)
            pendingGeneratedPng = offeredGeneratedPng;
        FinishServerGeneration(saved);
        TryEquipGeneratedForm();
    }

    private void TryEquipGeneratedForm()
    {
        if (pendingGeneratedPng == null || FormsLocked || upload != null)
            return;

        byte[] png = pendingGeneratedPng;
        pendingGeneratedPng = null;
        if (!InstallForm(png, new FixedString128Bytes(FormAtlas.Hash(png))))
            RejectFormRpc(new FixedString128Bytes("新形态已保存，可在角色库重试切换。"));
    }

    private void CloseGeneration()
    {
        generationHttp?.Abort();
        offeredGeneratedPng = pendingGeneratedPng = null;
        generatedDownload = null;
        generatingForOwner = false;
        serverWorkshopGeneration = false;
    }
}
