using System;
using System.Collections;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

public sealed partial class NetworkFox
{
    private const int FormChunkBytes = 2048;
    private const double FormTransferTimeout = 45d;
    private readonly NetworkVariable<FixedString128Bytes> formId = new();
    private FormAtlas activeForm;
    private FormSwitchEffect formSwitch;
    private bool animateDownloadedForm;
    private byte[] selectedFormPng;
    private FormWorkshop workshop;
    private FormTransfer upload;
    private FormTransfer download;
    private byte[] serverForm;
    private double retryFormAt;
    private double nextUploadAt;
    private readonly HashSet<ulong> sendingForms = new();

    public bool FormPanelOpen => ShopOpen || workshop?.IsOpen == true || ChallengeStage.Active?.IsPanelOpen(this) == true;
    public string CurrentFormId => formId.Value.ToString();
    public bool FormUploading { get; private set; }
    public string FormNotice { get; private set; } = string.Empty;
    private string waitingForm;
    private double uploadDeadline;

    private sealed class FormTransfer
    {
        public readonly string Id;
        public readonly byte[] Bytes;
        public int Received;
        public readonly double Deadline;

        public FormTransfer(string id, int size, double now)
        {
            Id = id;
            Bytes = new byte[size];
            Deadline = now + FormTransferTimeout;
        }

        public bool Append(int offset, byte[] part)
        {
            if (part == null || part.Length == 0 || part.Length > FormChunkBytes
                || offset != Received || part.Length > Bytes.Length - Received)
                return false;
            Buffer.BlockCopy(part, 0, Bytes, Received, part.Length);
            Received += part.Length;
            return true;
        }

        public bool Complete => Received == Bytes.Length && FormAtlas.ValidHeader(Bytes) && FormAtlas.Hash(Bytes) == Id;
    }

    private void OpenFormView()
    {
        formId.OnValueChanged += OnFormChanged;
        if (IsClient && IsLocalHuman)
        {
            workshop = gameObject.AddComponent<FormWorkshop>();
            workshop.Initialize(this);
        }
        OnFormChanged(formId.Value, formId.Value);
    }

    private void CloseFormView()
    {
        formId.OnValueChanged -= OnFormChanged;
        CloseGeneration();
        StopAllCoroutines();
        if (workshop != null)
            Destroy(workshop);
        workshop = null;
        formSwitch?.Dispose();
        formSwitch = null;
        selectedFormPng = null;
        animateDownloadedForm = false;
        foxAnimator.SetForm(null);
        activeForm?.Dispose();
        activeForm = null;
        serverForm = raidEntryForm = null;
        hasRaidEntryForm = false;
        upload = download = null;
        FormUploading = false;
        sendingForms.Clear();
    }

    private void UpdateForms()
    {
        double now = Time.unscaledTimeAsDouble;
        if (upload != null && now > upload.Deadline)
            upload = null;
        if (download != null && now > download.Deadline)
            download = null;
        if (FormUploading && now > uploadDeadline)
        {
            FormUploading = false;
            selectedFormPng = null;
            FormNotice = "切换超时，请重试。";
        }
        if (IsClient && !IsServer && formId.Value.Length > 0 && activeForm?.Id != CurrentFormId
            && download == null && now > retryFormAt)
        {
            retryFormAt = now + 8d;
            RequestFormRpc(formId.Value);
        }
    }

    private void OnFormChanged(FixedString128Bytes previous, FixedString128Bytes next)
    {
        workshopHeld[0] = workshopHeld[1] = false;
        ClearWorkshopPress();
        download = null;
        string requestedForm = next.ToString();
        retryFormAt = 0;
        if (next.Length == 0)
            ReplaceForm(null, previous != next);
        else if (activeForm?.Id != requestedForm)
        {
            animateDownloadedForm = previous != next;
            if (IsLocalHuman && waitingForm == requestedForm && selectedFormPng != null)
                ApplyForm(selectedFormPng, animate: animateDownloadedForm);
        }
        if (IsLocalHuman && waitingForm == requestedForm)
        {
            FormUploading = false;
            selectedFormPng = null;
            FormNotice = next.Length == 0 ? "已恢复狐狸形态。" : string.Empty;
        }
    }

    private void CancelLockedFormUpload()
    {
        if (upload == null)
            return;
        upload = null;
        RejectFormRpc(new FixedString128Bytes(FormLockNotice));
    }

    public void SelectForm(byte[] png) => TrySelectForm(png);

    internal bool TrySelectForm(byte[] png)
    {
        if (!IsSpawned || !IsLocalHuman || FormUploading || IsInChallenge)
            return false;
        if (FormsLocked)
        {
            FormNotice = FormLockNotice;
            return false;
        }
        if (png != null && !FormAtlas.ValidHeader(png))
        {
            FormNotice = "形态文件无效。";
            return false;
        }
        string id = png == null ? string.Empty : FormAtlas.Hash(png);
        if (id == CurrentFormId)
        {
            FormNotice = "正在使用这个形态。";
            return true;
        }
        FormUploading = true;
        waitingForm = id;
        selectedFormPng = png;
        uploadDeadline = Time.unscaledTimeAsDouble + FormTransferTimeout + 5d;
        FormNotice = "正在同步形态…";
        StartCoroutine(UploadForm(id, png));
        return FormUploading || CurrentFormId == id;
    }

    private IEnumerator UploadForm(string id, byte[] png)
    {
        var form = new FixedString128Bytes(id);
        BeginFormUploadRpc(form, png?.Length ?? 0);
        if (png == null)
            yield break;
        for (int offset = 0; offset < png.Length && IsSpawned && FormUploading; offset += FormChunkBytes)
        {
            int size = Math.Min(FormChunkBytes, png.Length - offset);
            var part = new byte[size];
            Buffer.BlockCopy(png, offset, part, 0, size);
            UploadFormChunkRpc(form, offset, part);
            yield return null;
        }
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void BeginFormUploadRpc(FixedString128Bytes id, int size)
    {
        if (IsInChallenge) { RejectFormRpc(new FixedString128Bytes("请使用本关角色库切换形态。")); return; }
        if (FormsLocked)
        {
            RejectFormRpc(new FixedString128Bytes(FormLockNotice));
            return;
        }
        double now = Time.unscaledTimeAsDouble;
        if (now < nextUploadAt)
        {
            RejectFormRpc(new FixedString128Bytes("切换太快，请稍等片刻再试。"));
            return;
        }
        nextUploadAt = now + 0.5d;
        upload = null;
        if (size == 0 && id.Length == 0)
        {
            pendingGeneratedPng = null;
            serverForm = null;
            formId.Value = default;
            return;
        }
        if (!FormLibrary.ValidId(id.ToString()) || size < 33 || size > FormAtlas.MaxBytes)
        {
            RejectFormRpc(new FixedString128Bytes("形态数据无效。"));
            return;
        }
        upload = new FormTransfer(id.ToString(), size, now);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void UploadFormChunkRpc(FixedString128Bytes id, int offset, byte[] part)
    {
        if (IsInChallenge) return;
        if (upload == null || upload.Id != id.ToString())
            return;
        if (FormsLocked)
        {
            CancelLockedFormUpload();
            return;
        }
        if (!upload.Append(offset, part) || Time.unscaledTimeAsDouble > upload.Deadline)
        {
            upload = null;
            RejectFormRpc(new FixedString128Bytes("形态传输失败，请重试。"));
            return;
        }
        if (upload.Received != upload.Bytes.Length)
            return;
        FormTransfer finished = upload;
        upload = null;
        if (!finished.Complete || !InstallForm(finished.Bytes, id))
        {
            RejectFormRpc(new FixedString128Bytes("形态图片无法读取，请重新生成。"));
            return;
        }
        pendingGeneratedPng = null;
    }

    private bool hasRaidEntryForm;
    private byte[] raidEntryForm;

    internal void SaveRaidEntryForm()
    {
        hasRaidEntryForm = true;
        raidEntryForm = serverForm;
    }

    private void RestoreRaidEntryForm()
    {
        if (!hasRaidEntryForm) return;
        hasRaidEntryForm = false;
        byte[] original = raidEntryForm;
        raidEntryForm = null;
        if (original == null)
        {
            serverForm = null;
            formId.Value = default;
        }
        else
            InstallForm(original, new FixedString128Bytes(FormAtlas.Hash(original)), animate: false);
    }

    internal bool InstallForm(byte[] png, FixedString128Bytes id, bool competitive = false, bool animate = true)
    {
        if (id == formId.Value)
            return true;
        if (!ApplyForm(png, competitive, animate: animate && !competitive))
            return false;
        serverForm = png;
        formId.Value = id;
        return true;
    }

    [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
    private void RejectFormRpc(Unity.Collections.FixedString128Bytes reason)
    {
        FormUploading = false;
        selectedFormPng = null;
        FormNotice = reason.ToString();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void RequestFormRpc(FixedString128Bytes id, RpcParams rpcParams = default)
    {
        ulong target = rpcParams.Receive.SenderClientId;
        if (id != formId.Value || serverForm == null || !sendingForms.Add(target))
            return;
        StartCoroutine(SendFormToClient(target, id, serverForm));
    }

    private IEnumerator SendFormToClient(ulong target, FixedString128Bytes id, byte[] bytes)
    {
        try
        {
            BeginFormDownloadRpc(id, bytes.Length, RpcTarget.Single(target, RpcTargetUse.Temp));
            for (int offset = 0; offset < bytes.Length && IsSpawned && id == formId.Value; offset += FormChunkBytes)
            {
                if (!NetworkManager.ConnectedClients.ContainsKey(target))
                    yield break;
                int size = Math.Min(FormChunkBytes, bytes.Length - offset);
                var part = new byte[size];
                Buffer.BlockCopy(bytes, offset, part, 0, size);
                DownloadFormChunkRpc(id, offset, part, RpcTarget.Single(target, RpcTargetUse.Temp));
                yield return null;
            }
        }
        finally
        {
            sendingForms.Remove(target);
        }
    }

    [Rpc(SendTo.SpecifiedInParams, InvokePermission = RpcInvokePermission.Server)]
    private void BeginFormDownloadRpc(FixedString128Bytes id, int size, RpcParams rpcParams = default)
    {
        if (id != formId.Value || size < 33 || size > FormAtlas.MaxBytes)
            return;
        download = new FormTransfer(id.ToString(), size, Time.unscaledTimeAsDouble);
    }

    [Rpc(SendTo.SpecifiedInParams, InvokePermission = RpcInvokePermission.Server)]
    private void DownloadFormChunkRpc(FixedString128Bytes id, int offset, byte[] part, RpcParams rpcParams = default)
    {
        if (download == null || id != formId.Value || download.Id != id.ToString())
            return;
        if (!download.Append(offset, part))
        {
            download = null;
            return;
        }
        if (download.Received != download.Bytes.Length)
            return;
        FormTransfer finished = download;
        download = null;
        if (finished.Complete)
            ApplyForm(finished.Bytes, animate: animateDownloadedForm);
    }

    private bool ApplyForm(byte[] png, bool competitive = false, bool animate = false)
    {
        try
        {
            var replacement = new FormAtlas("联机形态", png);
            MatchArena arena = MatchArena.Active;
            if (replacement.Combat?.IsTdCard == true || !replacement.HasEightDirections && !IsAiPlayer || competitive &&
                (arena != null ? arena.AdmissionIssue(replacement.Combat)
                    : replacement.Combat?.WorkshopCompetitiveIssue(WorkshopBudget.DefaultLimit)) != null)
            {
                replacement.Dispose();
                return false;
            }
            ReplaceForm(replacement, animate);
            if (formSwitch == null && replacement.Combat?.workshop != null && !replacement.Combat.workshopWhitebox)
                workshopSparkUntil = Time.unscaledTimeAsDouble + .85d;
            return true;
        }
        catch (Exception failure) when (failure is System.IO.InvalidDataException || failure is ArgumentException)
        {
            Debug.LogWarning("接收到的形态图片无法使用。");
            return false;
        }
    }

    private void ReplaceForm(FormAtlas replacement, bool animate)
    {
        formSwitch?.Dispose();
        formSwitch = null;
        if (animate && IsClient && foxAnimator.Artwork.enabled &&
            SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null)
        {
            formSwitch = FormSwitchEffect.Start(foxAnimator.Artwork);
            workshopSparkUntil = 0d;
        }
        foxAnimator.SetForm(replacement);
        activeForm?.Dispose();
        activeForm = replacement;
        animateDownloadedForm = false;
    }

    private void UpdateFormSwitch()
    {
        if (formSwitch == null || formSwitch.Tick()) return;
        formSwitch.Dispose();
        formSwitch = null;
    }
}
