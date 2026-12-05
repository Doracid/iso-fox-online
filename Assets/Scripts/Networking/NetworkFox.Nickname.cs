using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public sealed partial class NetworkFox
{
    private const string DefaultNickname = "点击这里修改昵称";
    private const string NicknamePreference = "player.nickname";
    private const string InvalidNickname = "请输入 1–12 个文字或数字，可以包含空格。";
    private const float NicknameDisplacementThresholdSquared = .000001f;
    private const double CottageDotInterval = .5d;
    private const int NicknamePreviewLimit = 36;
    private static readonly List<NetworkFox> nicknamePeers = new();

    private readonly NetworkVariable<FixedString64Bytes> nickname = new();
    private readonly NetworkVariable<FixedString128Bytes> nicknameDraft = new();
    private readonly NetworkVariable<double> cottageStartedAt = new(-1d);
    private double localCottageStartedAt = -1d;
    private string cottageLabelNickname;
    private readonly string[] cottageLabels = new string[3];
    private string rawNickname = string.Empty;
    private string displayedNickname = DefaultNickname;
    private bool nicknameEditing;
    private bool nicknameSaving;
    private int nicknameClosedFrame = -1;
    private Vector2 lastNicknamePosition;
    private int nicknameMovedFrame;
    private double nicknameSaveDeadline;
    private uint nicknameRequest;
    private string sentNicknameDraft;
    private string remoteNicknameDraft;
    private double nextNicknameDraftAt;

    internal bool NicknameInputActive => nicknameEditing || nicknameClosedFrame == Time.frameCount;
    internal string ArenaDisplayName => rawNickname.Length != 0 ? displayedNickname : $"玩家 #{OwnerClientId:00}";

    private void OpenNickname()
    {
        rawNickname = nickname.Value.ToString();
        lastNicknamePosition = transform.position;
        nicknameMovedFrame = Time.frameCount - 2;
        nickname.OnValueChanged += OnNicknameChanged;
        nicknameDraft.OnValueChanged += OnNicknameDraftChanged;
        OnNicknameDraftChanged(default, nicknameDraft.Value);
        nicknamePeers.Add(this);
        RefreshNicknameLabels();
    }

    protected override void OnNetworkPostSpawn()
    {
        base.OnNetworkPostSpawn();
        if (chat != null && IsLocalHuman &&
            TryNormalizeNickname(PlayerPrefs.GetString(NicknamePreference), out string saved))
            RequestNickname(saved);
    }

    private void CloseNickname()
    {
        nicknameEditing = nicknameSaving = false;
        localCottageStartedAt = -1d;
        nickname.OnValueChanged -= OnNicknameChanged;
        nicknameDraft.OnValueChanged -= OnNicknameDraftChanged;
        remoteNicknameDraft = null;
        if (nicknamePeers.Remove(this))
            RefreshNicknameLabels();
    }

    private void OnNicknameChanged(FixedString64Bytes previous, FixedString64Bytes value)
    {
        rawNickname = value.ToString();
        RefreshNicknameLabels();
    }

    private void OnNicknameDraftChanged(FixedString128Bytes previous, FixedString128Bytes value)
    {
        // The prefix distinguishes an open, empty field from a closed editor.
        remoteNicknameDraft = value.Length == 0 ? null : value.Length == 1 ? "…" : value.ToString().Substring(1);
    }

    private void UpdateCottagePresence()
    {
        bool creating = !FormsLocked && workshop != null && workshop.CottageOpen;
        if (creating == (localCottageStartedAt >= 0d)) return;
        localCottageStartedAt = creating ? Math.Max(0d, NetworkManager.ServerTime.Time) : -1d;
        SetCottagePresenceRpc(creating);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void SetCottagePresenceRpc(bool creating)
    {
        creating = creating && !FormsLocked && !IsAiPlayer;
        if (creating == (cottageStartedAt.Value >= 0d)) return;
        cottageStartedAt.Value = creating ? NetworkManager.ServerTime.Time : -1d;
    }

    private string OverheadNickname(double now)
    {
        if (!IsLocalHuman && remoteNicknameDraft != null) return remoteNicknameDraft;
        double started = IsLocalHuman ? localCottageStartedAt : cottageStartedAt.Value;
        if (started < 0d || FormsLocked) return displayedNickname;

        if (cottageLabelNickname != displayedNickname)
        {
            cottageLabelNickname = displayedNickname;
            for (int index = 0; index < cottageLabels.Length; index++)
                cottageLabels[index] = $"{displayedNickname}（魔女小屋创作中{new string('.', index + 1)}）";
        }

        int frame = (int)(Math.Max(0d, now - started) / CottageDotInterval % cottageLabels.Length);
        return cottageLabels[frame];
    }

    private static void RefreshNicknameLabels()
    {
        foreach (NetworkFox player in nicknamePeers)
        {
            if (player.IsAiPlayer)
            {
                player.displayedNickname = string.Empty;
                continue;
            }
            string name = player.rawNickname;
            bool duplicate = false;
            if (name.Length != 0)
                foreach (NetworkFox other in nicknamePeers)
                    if (other != player && !other.IsAiPlayer &&
                        string.Equals(name, other.rawNickname, StringComparison.OrdinalIgnoreCase))
                    {
                        duplicate = true;
                        break;
                    }

            player.displayedNickname = name.Length == 0 ? DefaultNickname
                : duplicate ? $"{name} #{player.OwnerClientId:00}" : name;
        }
    }

    private bool CanBeginNickname => IsLocalHuman && chat != null && !chatEditing && !nicknameSaving &&
        !FormPanelOpen && !GameAudio.SettingsOpen && IsStationaryForNickname;

    private bool IsStationaryForNickname =>
        (pose.Value & Running) == 0 &&
        (!IsServer || (motionDuration <= 0f && body.linearVelocity.sqrMagnitude <= .01f)) &&
        Time.frameCount - nicknameMovedFrame > 1 && !NicknamePositionChanged &&
        PlayerMovement.ReadScreenInput() == Vector2.zero;

    // The client's kinematic body can still be moving through NetworkTransform interpolation.
    private bool NicknamePositionChanged =>
        ((Vector2)transform.position - lastNicknamePosition).sqrMagnitude > NicknameDisplacementThresholdSquared;

    private void BeginNicknameEdit()
    {
        if (!CanBeginNickname || nicknameEditing)
            return;

        nicknameEditing = true;
        chat.BeginNicknameEdit(rawNickname);
        sentNicknameDraft = rawNickname;
        nextNicknameDraftAt = Time.unscaledTimeAsDouble + .08d;
        SetNicknameDraftRpc(true, new FixedString128Bytes(rawNickname));
    }

    private void UpdateNicknameInput()
    {
        if (NicknamePositionChanged)
            nicknameMovedFrame = Time.frameCount;
        lastNicknamePosition = transform.position;

        GameObject selected = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
        bool typing = selected != null && selected.GetComponentInParent<InputField>()?.isFocused == true;
        if (Application.isFocused && !typing && !nicknameEditing && !chatEditing
            && Input.compositionString.Length == 0 && Input.GetKeyDown(KeyCode.N))
            BeginNicknameEdit();

        if (nicknameSaving && Time.unscaledTimeAsDouble >= nicknameSaveDeadline)
            nicknameSaving = false;

        if (!nicknameEditing) return;
        if (FormPanelOpen || GameAudio.SettingsOpen || !Application.isFocused || chat.NicknameLostFocus)
        {
            SaveNicknameOnExit();
            return;
        }

        double now = Time.unscaledTimeAsDouble;
        if (now < nextNicknameDraftAt) return;
        nextNicknameDraftAt = now + .08d;
        string draft = CleanChatText(chat.NicknamePreviewText, NicknamePreviewLimit);
        if (draft == sentNicknameDraft) return;
        sentNicknameDraft = draft;
        SetNicknameDraftRpc(true, new FixedString128Bytes(draft));
    }

    private void ValidateNicknameDraft(string value)
    {
        if (nicknameEditing)
            chat.SetNicknameStatus(TryNormalizeNickname(value, out _) ? string.Empty : InvalidNickname);
    }

    private void SaveNicknameOnExit()
    {
        string edited = chat.NicknameComposing ? null : chat.NicknameText;
        EndNicknameEdit();
        if (edited != null && TryNormalizeNickname(edited, out string clean) && clean != rawNickname)
            RequestNickname(clean);
        else
            SetNicknameDraftRpc(false, default);
    }

    private void RequestNickname(string value)
    {
        nicknameSaving = true;
        nicknameSaveDeadline = Time.unscaledTimeAsDouble + 5d;
        ChangeNicknameRpc(new FixedString64Bytes(value), ++nicknameRequest);
    }

    private void CancelNicknameEdit()
    {
        EndNicknameEdit();
        SetNicknameDraftRpc(false, default);
    }

    private void EndNicknameEdit()
    {
        nicknameEditing = false;
        nicknameClosedFrame = Time.frameCount;
        chat.EndNicknameEdit();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void SetNicknameDraftRpc(bool editing, FixedString128Bytes value)
    {
        if (IsAiPlayer) return;
        nicknameDraft.Value = editing
            ? new FixedString128Bytes("|" + CleanChatText(value.ToString(), NicknamePreviewLimit))
            : default;
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void ChangeNicknameRpc(FixedString64Bytes requested, uint request)
    {
        if (IsAiPlayer)
            return;
        bool accepted = TryNormalizeNickname(requested.ToString(), out string clean);
        if (accepted)
            nickname.Value = new FixedString64Bytes(clean);
        nicknameDraft.Value = default;
        NicknameResultRpc(request, accepted, nickname.Value);
    }

    [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
    private void NicknameResultRpc(uint request, bool accepted, FixedString64Bytes confirmed)
    {
        if (request != nicknameRequest)
            return;

        nicknameSaving = false;
        if (!accepted)
            return;

        OnNicknameChanged(default, confirmed);
        if (PlayerPrefs.GetString(NicknamePreference) != rawNickname)
        {
            PlayerPrefs.SetString(NicknamePreference, rawNickname);
            PlayerPrefs.Save();
        }
    }

    private static bool TryNormalizeNickname(string value, out string clean)
    {
        clean = string.Empty;
        try
        {
            clean = value.Trim(' ').Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            return false;
        }

        int length = 0;
        for (int i = 0; i < clean.Length; i++)
        {
            if (++length > 12)
                return false;
            if (clean[i] == ' ')
                continue;

            UnicodeCategory kind = CharUnicodeInfo.GetUnicodeCategory(clean, i);
            if (kind is not (UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or
                UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter or
                UnicodeCategory.DecimalDigitNumber))
                return false;
            if (char.IsHighSurrogate(clean[i]))
                i++;
        }
        return length > 0;
    }
}
