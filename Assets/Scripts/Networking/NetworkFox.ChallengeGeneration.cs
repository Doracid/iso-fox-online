using System;
using System.Collections;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Networking;

public sealed partial class NetworkFox
{
    private UnityWebRequest challengeHttp;
    private readonly NetworkVariable<bool> challengeBusy = new();
    private readonly NetworkVariable<bool> challengePreviewReady = new();
    private bool challengeGenerating { get => challengeBusy.Value; set => challengeBusy.Value = value; }
    internal bool ChallengeGenerating => challengeBusy.Value;
    internal bool ChallengeArtPending => challengeBusy.Value && challengePreviewReady.Value;
    private uint challengeGenerationEpoch;
    private FixedString128Bytes challengePreviewId;

    [Serializable] private sealed class ChallengeRequest { public string description; }
    [Serializable] private sealed class ChallengeReply
    {
        public string job_id, status, stage, error, png_base64, challenge_design, playable_png_base64;
        public bool playable_ready;
    }

    internal void SendChallengeWish(string description)
    {
        if (!IsInChallenge || !challengePhoneArmed || string.IsNullOrWhiteSpace(description)) return;
        challengePhoneArmed = false;
        SendChallengeWishRpc(new FixedString4096Bytes(CleanChatText(description, GenerationDescriptionLimit).Trim()));
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void SendChallengeWishRpc(FixedString4096Bytes wish)
    {
        if (!IsInChallenge || !challengePhoneReady || challengeGenerating || challengeImages.Count >= 31) return;
        string description = CleanChatText(wish.ToString(), GenerationDescriptionLimit).Trim();
        if (description.Length == 0) return;
        challengePhoneReady = false;
        challengeGenerating = true;
        challengePreviewReady.Value = false;
        challengePreviewId = default;
        uint epoch = ++challengeGenerationEpoch;
        AddChatMessage(description);
        ChallengeGenerationNoticeRpc("魔女正在想象你的新形态…", false);
        StartCoroutine(GenerateChallengeRole(epoch, description));
    }

    private void CancelChallengeGeneration()
    {
        ++challengeGenerationEpoch;
        challengeGenerating = false;
        challengePreviewReady.Value = false;
        challengePreviewId = default;
        challengeHttp?.Abort();
    }

    private IEnumerator GenerateChallengeRole(uint epoch, string description)
    {
        bool Current() => IsSpawned && IsInChallenge && epoch == challengeGenerationEpoch;
        double deadline = Time.unscaledTimeAsDouble + GenerationTimeout;
        try
        {
            string job = null;
            while (Current() && Time.unscaledTimeAsDouble < deadline && job == null)
            {
                using var submit = UnityWebRequest.Post(LocalGenerationService + "/v1/challenge/forms",
                    JsonUtility.ToJson(new ChallengeRequest { description = description }), "application/json");
                yield return SendChallengeRequest(submit);
                if (!Current()) yield break;
                if (submit.responseCode == 429)
                {
                    ChallengeGenerationNoticeRpc("魔女正在接听另一通电话，请稍等…", false);
                    yield return new WaitForSecondsRealtime(3f);
                    continue;
                }
                ChallengeReply reply = ReadChallengeReply(submit);
                if (reply == null || !Guid.TryParseExact(reply.job_id, "N", out _))
                {
                    ChallengeGenerationNoticeRpc(reply?.error ?? "魔女电话未接通，请启动支持闯关模式的本机 AI 服务。", true);
                    yield break;
                }
                job = reply.job_id;
            }
            while (Current() && job != null && Time.unscaledTimeAsDouble < deadline)
            {
                using var poll = UnityWebRequest.Get(LocalGenerationService + "/v1/jobs/" + job);
                yield return SendChallengeRequest(poll);
                if (!Current()) yield break;
                ChallengeReply reply = ReadChallengeReply(poll);
                if (reply?.playable_ready == true && reply.status != "ready" && !challengePreviewReady.Value)
                    TryAcceptChallengePreview(reply);
                if (reply == null || reply.status == "failed")
                {
                    ChallengeGenerationNoticeRpc(ChallengeArtPending
                        ? "机制可以继续使用，外观绘制未完成，请重新拨打电话重试。"
                        : reply?.error ?? "电话连接中断，请重新拨打。", true);
                    yield break;
                }
                if (reply.status != "ready")
                {
                    ChallengeGenerationNoticeRpc(ChallengeArtPending
                        ? "机制已就绪，可以先使用 · 外观绘制中…"
                        : reply.stage ?? "魔女正在准备你的新形态…", false);
                    yield return new WaitForSecondsRealtime(.5f);
                    continue;
                }
                if (!TryAcceptChallengeReply(reply))
                    ChallengeGenerationNoticeRpc("这次的外观或机制配置无效，请再拨一次电话。", true);
                else
                    ChallengeGenerationNoticeRpc("外观已完成，角色已收入本关角色库。", true);
                yield break;
            }
            if (Current()) ChallengeGenerationNoticeRpc(ChallengeArtPending
                ? "机制可以继续使用，外观等待超时，可重新拨打电话。" : "电话等待超时，请重试。", true);
        }
        finally
        {
            if (epoch == challengeGenerationEpoch)
            {
                challengeGenerating = false;
                challengePreviewReady.Value = false;
                challengePreviewId = default;
            }
        }
    }

    private IEnumerator SendChallengeRequest(UnityWebRequest request)
    {
        request.timeout = 25;
        request.redirectLimit = 0;
        string token = Environment.GetEnvironmentVariable("AI_SERVICE_TOKEN");
        if (!string.IsNullOrEmpty(token)) request.SetRequestHeader("Authorization", "Bearer " + token);
        challengeHttp = request;
        try { yield return request.SendWebRequest(); }
        finally { if (challengeHttp == request) challengeHttp = null; }
    }

    private static ChallengeReply ReadChallengeReply(UnityWebRequest request)
    {
        try
        {
            var reply = JsonUtility.FromJson<ChallengeReply>(request.downloadHandler.text);
            if (request.result == UnityWebRequest.Result.Success || !string.IsNullOrWhiteSpace(reply?.error)) return reply;
        }
        catch (ArgumentException) { }
        return null;
    }

    private bool TryAcceptChallengeReply(ChallengeReply reply)
    {
        if (!IsInChallenge || !TryReadChallengeRole(reply.challenge_design, reply.png_base64, out var design, out var png))
            return false;
        if (challengePreviewId.Length == 0)
        {
            if (!InstallForm(png, new FixedString128Bytes(FormAtlas.Hash(png)))) return false;
            RememberChallengeRole(png, design);
            return true;
        }
        var id = new FixedString128Bytes(FormAtlas.Hash(png));
        bool selected = formId.Value.Equals(challengePreviewId);
        if (selected && !InstallForm(png, id)) return false;
        var role = new ChallengeRole { Id = id, Design = new FixedString4096Bytes(JsonUtility.ToJson(design)) };
        int previewIndex = -1, existingIndex = -1;
        for (int i = 0; i < challengeRoles.Count; i++)
        {
            if (challengeRoles[i].Id.Equals(challengePreviewId)) previewIndex = i;
            if (challengeRoles[i].Id.Equals(id)) existingIndex = i;
        }
        if (existingIndex >= 0 && existingIndex != previewIndex)
        {
            challengeRoles[existingIndex] = role;
            if (previewIndex >= 0) challengeRoles.RemoveAt(previewIndex);
        }
        else if (previewIndex >= 0) challengeRoles[previewIndex] = role;
        else if (challengeRoles.Count < 32) challengeRoles.Add(role);
        challengeImages[id.ToString()] = png;
        if (!id.Equals(challengePreviewId)) challengeImages.Remove(challengePreviewId.ToString());
        // Painting must not interrupt a held flight or re-equip a role the player switched away from.
        if (selected) challengeBlueprint.Value = role.Design;
        challengePreviewId = default;
        return true;
    }

    private bool TryAcceptChallengePreview(ChallengeReply reply)
    {
        if (!IsInChallenge || challengePreviewId.Length > 0
            || !TryReadChallengeRole(reply.challenge_design, reply.playable_png_base64, out var design, out var png))
            return false;
        var id = new FixedString128Bytes(FormAtlas.Hash(png));
        if (!InstallForm(png, id)) return false;
        RememberChallengeRole(png, design);
        challengePreviewId = id;
        challengePreviewReady.Value = true;
        return true;
    }

    private static bool TryReadChallengeRole(string json, string encoded, out ChallengeDesign design, out byte[] png)
    {
        design = ChallengeDesign.Read(json);
        png = null;
        if (design == null || string.IsNullOrEmpty(encoded) || encoded.Length > (FormAtlas.MaxBytes + 2) / 3 * 4)
            return false;
        try
        {
            png = Convert.FromBase64String(encoded);
            return FormAtlas.ValidHeader(png);
        }
        catch (Exception error) when (error is FormatException || error is ArgumentException || error is System.IO.InvalidDataException)
        { return false; }
    }

    [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
    private void ChallengeGenerationNoticeRpc(string message, bool finished)
    {
        if (IsInChallenge) ShowChallengeNotice(message, finished ? 10f : 30f);
    }
}
