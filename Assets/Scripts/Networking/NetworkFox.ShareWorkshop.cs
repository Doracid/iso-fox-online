using System;
using System.Collections;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

public sealed partial class NetworkFox
{
    private static readonly List<NetworkFox> sharePeers = new();
    private static readonly Dictionary<string, byte[]> sharedFormCache = new(StringComparer.Ordinal);

    private readonly NetworkVariable<FixedString128Bytes> sharedFormId = new();
    private readonly NetworkVariable<FixedString64Bytes> sharedFormName = new();

    private byte[] serverSharedForm;
    private FormTransfer shareUpload;
    private string shareUploadName;
    private FormTransfer shareDownload;
    private double nextShareUploadAt;
    private double shareUploadDeadline;
    private double retrySharedDownloadAt;
    private readonly HashSet<ulong> sendingSharedForms = new();

    internal static int ShareGalleryVersion { get; private set; } = 1;
    internal static IReadOnlyList<NetworkFox> SharePeers => sharePeers;

    internal string SharedFormId => sharedFormId.Value.ToString();
    internal string SharedFormName => sharedFormName.Value.ToString();
    internal bool HasSharedForm => sharedFormId.Value.Length > 0;
    internal bool ShareUploading { get; private set; }
    internal string ShareStatusNotice { get; private set; } = string.Empty;

    internal static bool TryGetCachedSharedForm(string id, out byte[] png)
    {
        png = null;
        if (string.IsNullOrEmpty(id)) return false;
        if (sharedFormCache.TryGetValue(id, out png) && png != null) return true;
        for (int i = 0; i < sharePeers.Count; i++)
        {
            NetworkFox peer = sharePeers[i];
            if (peer != null && peer.serverSharedForm != null && peer.SharedFormId == id)
            {
                png = peer.serverSharedForm;
                sharedFormCache[id] = png;
                return true;
            }
        }
        return false;
    }

    private void OpenShareWorkshop()
    {
        sharedFormId.OnValueChanged += OnSharedFormChanged;
        sharedFormName.OnValueChanged += OnSharedFormNameChanged;
        if (!IsAiPlayer && !sharePeers.Contains(this))
            sharePeers.Add(this);
        BumpShareGalleryVersion();
    }

    private void CloseShareWorkshop()
    {
        sharedFormId.OnValueChanged -= OnSharedFormChanged;
        sharedFormName.OnValueChanged -= OnSharedFormNameChanged;
        sharePeers.Remove(this);
        serverSharedForm = null;
        shareUpload = shareDownload = null;
        shareUploadName = null;
        ShareUploading = false;
        sendingSharedForms.Clear();
        if (sharePeers.Count == 0)
            sharedFormCache.Clear();
        BumpShareGalleryVersion();
    }

    private void UpdateShareWorkshop()
    {
        double now = Time.unscaledTimeAsDouble;
        if (shareUpload != null && now > shareUpload.Deadline)
        {
            shareUpload = null;
            shareUploadName = null;
        }
        if (shareDownload != null && now > shareDownload.Deadline)
            shareDownload = null;
        if (ShareUploading && now > shareUploadDeadline)
        {
            ShareUploading = false;
            ShareStatusNotice = "挂出超时，请重试";
            BumpShareGalleryVersion();
        }
    }

    private void OnSharedFormChanged(FixedString128Bytes previous, FixedString128Bytes next)
    {
        shareDownload = null;
        retrySharedDownloadAt = 0d;
        if (IsLocalHuman && ShareUploading && next.Length > 0)
        {
            ShareUploading = false;
            ShareStatusNotice = string.Empty;
        }
        BumpShareGalleryVersion();
    }

    private void OnSharedFormNameChanged(FixedString64Bytes previous, FixedString64Bytes next)
    {
        BumpShareGalleryVersion();
    }

    internal void RequestSharedFormIfNeeded()
    {
        if (!IsSpawned || !IsClient || !HasSharedForm) return;
        string id = SharedFormId;
        if (TryGetCachedSharedForm(id, out _)) return;
        if (shareDownload != null) return;
        double now = Time.unscaledTimeAsDouble;
        if (now < retrySharedDownloadAt) return;
        retrySharedDownloadAt = now + 6d;
        RequestSharedFormRpc(sharedFormId.Value);
    }

    internal bool TryPublishSharedForm(string displayName, byte[] png)
    {
        if (!IsSpawned || !IsLocalHuman || ShareUploading) return false;
        if (png == null || !FormAtlas.ValidHeader(png) || png.Length > FormAtlas.MaxBytes)
        {
            ShareStatusNotice = "角色文件无效";
            return false;
        }
        string id = FormAtlas.Hash(png);
        if (!FormLibrary.ValidId(id))
        {
            ShareStatusNotice = "角色标识无效";
            return false;
        }
        string cleanName = NormalizeSharedName(displayName);
        sharedFormCache[id] = png;
        ShareUploading = true;
        shareUploadDeadline = Time.unscaledTimeAsDouble + FormTransferTimeout + 5d;
        ShareStatusNotice = "上传中…";
        BumpShareGalleryVersion();
        StartCoroutine(UploadSharedForm(id, cleanName, png));
        return true;
    }

    internal void ClearSharedForm()
    {
        if (!IsSpawned || !IsLocalHuman) return;
        ShareUploading = false;
        ShareStatusNotice = string.Empty;
        ClearSharedFormRpc();
    }

    private static string NormalizeSharedName(string raw)
    {
        string text = string.IsNullOrWhiteSpace(raw) ? "未命名角色" : raw.Trim();
        var info = new System.Globalization.StringInfo(text);
        return info.LengthInTextElements <= 16 ? text : info.SubstringByTextElements(0, 16);
    }

    private IEnumerator UploadSharedForm(string id, string displayName, byte[] png)
    {
        var form = new FixedString128Bytes(id);
        var name = new FixedString64Bytes(displayName);
        BeginShareUploadRpc(form, name, png.Length);
        for (int offset = 0; offset < png.Length && IsSpawned && ShareUploading; offset += FormChunkBytes)
        {
            int size = Math.Min(FormChunkBytes, png.Length - offset);
            var part = new byte[size];
            Buffer.BlockCopy(png, offset, part, 0, size);
            UploadShareChunkRpc(form, offset, part);
            yield return null;
        }
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void ClearSharedFormRpc()
    {
        shareUpload = null;
        shareUploadName = null;
        serverSharedForm = null;
        sharedFormName.Value = default;
        sharedFormId.Value = default;
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void BeginShareUploadRpc(FixedString128Bytes id, FixedString64Bytes displayName, int size)
    {
        if (IsAiPlayer) return;
        double now = Time.unscaledTimeAsDouble;
        if (now < nextShareUploadAt)
        {
            RejectShareUploadRpc(new FixedString128Bytes("操作太快，请稍后再试"));
            return;
        }
        nextShareUploadAt = now + 0.5d;
        shareUpload = null;
        shareUploadName = null;
        if (!FormLibrary.ValidId(id.ToString()) || size < 33 || size > FormAtlas.MaxBytes)
        {
            RejectShareUploadRpc(new FixedString128Bytes("角色数据无效"));
            return;
        }
        shareUpload = new FormTransfer(id.ToString(), size, now);
        shareUploadName = NormalizeSharedName(displayName.ToString());
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void UploadShareChunkRpc(FixedString128Bytes id, int offset, byte[] part)
    {
        if (shareUpload == null || shareUpload.Id != id.ToString()) return;
        if (!shareUpload.Append(offset, part) || Time.unscaledTimeAsDouble > shareUpload.Deadline)
        {
            shareUpload = null;
            shareUploadName = null;
            RejectShareUploadRpc(new FixedString128Bytes("上传中断，请重试"));
            return;
        }
        if (shareUpload.Received != shareUpload.Bytes.Length) return;

        FormTransfer finished = shareUpload;
        string name = shareUploadName;
        shareUpload = null;
        shareUploadName = null;

        if (!finished.Complete || !ValidateSharedAtlas(finished.Bytes))
        {
            RejectShareUploadRpc(new FixedString128Bytes("角色图集无法读取"));
            return;
        }
        serverSharedForm = finished.Bytes;
        sharedFormCache[finished.Id] = finished.Bytes;
        sharedFormName.Value = new FixedString64Bytes(NormalizeSharedName(name));
        if (sharedFormId.Value == id)
        {
            // Same form hash renamed/re-published: notify owner immediately.
            ConfirmShareUploadRpc();
            BumpShareGalleryVersion();
        }
        else
        {
            sharedFormId.Value = id;
        }
    }

    private static bool ValidateSharedAtlas(byte[] png)
    {
        try
        {
            using var atlas = new FormAtlas("分享角色", png);
            return atlas.HasEightDirections;
        }
        catch (Exception failure) when (failure is System.IO.InvalidDataException || failure is ArgumentException)
        {
            return false;
        }
    }

    [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
    private void RejectShareUploadRpc(FixedString128Bytes reason)
    {
        ShareUploading = false;
        ShareStatusNotice = reason.ToString();
        BumpShareGalleryVersion();
    }

    [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
    private void ConfirmShareUploadRpc()
    {
        ShareUploading = false;
        ShareStatusNotice = string.Empty;
        BumpShareGalleryVersion();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void RequestSharedFormRpc(FixedString128Bytes id, RpcParams rpcParams = default)
    {
        ulong target = rpcParams.Receive.SenderClientId;
        if (id != sharedFormId.Value || serverSharedForm == null || !sendingSharedForms.Add(target))
            return;
        StartCoroutine(SendSharedFormToClient(target, id, serverSharedForm));
    }

    private IEnumerator SendSharedFormToClient(ulong target, FixedString128Bytes id, byte[] bytes)
    {
        try
        {
            BeginSharedDownloadRpc(id, bytes.Length, RpcTarget.Single(target, RpcTargetUse.Temp));
            for (int offset = 0; offset < bytes.Length && IsSpawned && id == sharedFormId.Value; offset += FormChunkBytes)
            {
                if (!NetworkManager.ConnectedClients.ContainsKey(target))
                    yield break;
                int size = Math.Min(FormChunkBytes, bytes.Length - offset);
                var part = new byte[size];
                Buffer.BlockCopy(bytes, offset, part, 0, size);
                DownloadSharedChunkRpc(id, offset, part, RpcTarget.Single(target, RpcTargetUse.Temp));
                yield return null;
            }
        }
        finally
        {
            sendingSharedForms.Remove(target);
        }
    }

    [Rpc(SendTo.SpecifiedInParams, InvokePermission = RpcInvokePermission.Server)]
    private void BeginSharedDownloadRpc(FixedString128Bytes id, int size, RpcParams rpcParams = default)
    {
        if (id != sharedFormId.Value || size < 33 || size > FormAtlas.MaxBytes) return;
        shareDownload = new FormTransfer(id.ToString(), size, Time.unscaledTimeAsDouble);
    }

    [Rpc(SendTo.SpecifiedInParams, InvokePermission = RpcInvokePermission.Server)]
    private void DownloadSharedChunkRpc(FixedString128Bytes id, int offset, byte[] part, RpcParams rpcParams = default)
    {
        if (shareDownload == null || id != sharedFormId.Value || shareDownload.Id != id.ToString())
            return;
        if (!shareDownload.Append(offset, part))
        {
            shareDownload = null;
            return;
        }
        if (shareDownload.Received != shareDownload.Bytes.Length) return;
        FormTransfer finished = shareDownload;
        shareDownload = null;
        if (finished.Complete)
        {
            sharedFormCache[finished.Id] = finished.Bytes;
            BumpShareGalleryVersion();
        }
    }

    private static void BumpShareGalleryVersion()
    {
        ShareGalleryVersion++;
    }
}
