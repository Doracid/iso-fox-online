using System;
using System.Text;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

public sealed partial class NetworkFox
{
    private const double Unfaded = -1d;
    private const double ChatFadeSeconds = 18d;

    private struct ChatMessage : INetworkSerializable, IEquatable<ChatMessage>
    {
        public uint Sequence;
        public FixedString4096Bytes Text;
        public double FadeStartedAt;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref Sequence);
            serializer.SerializeValue(ref Text);
            serializer.SerializeValue(ref FadeStartedAt);
        }

        public bool Equals(ChatMessage other) => Sequence == other.Sequence && Text.Equals(other.Text) && FadeStartedAt == other.FadeStartedAt;
    }

    private NetworkList<ChatMessage> history;
    private readonly NetworkVariable<FixedString4096Bytes> draft = new();
    private uint serverDraftMageTurn;
    private uint chatSequence;
    private bool chatEditing;
    internal bool ChatInputActive => chatEditing;
    private uint editingMageTurn, editingTdMatch;
    private bool editingChallengeMessage;
    private int chatClosedFrame = -1;
    private FoxChatBubbles chat;
    private PlayfieldCamera chatCamera;
    private string sentDraft;
    private double nextDraftAt;
    private readonly uint[] renderedChatSequences = new uint[FoxChatBubbles.Levels];
    private readonly string[] renderedChatTexts = new string[FoxChatBubbles.Levels];
    private Func<int, (uint Id, string Text, float LifetimeOpacity)> readChatMessage;
    private FixedString4096Bytes renderedRemoteDraft;
    private string renderedRemoteDraftText = string.Empty;

    private void InitializeChat() => history = new NetworkList<ChatMessage>();

    private void OpenChatView()
    {
        if (!IsClient || IsAiPlayer || SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
            return;

        Canvas canvas = GameObject.Find("HUD")?.GetComponent<Canvas>();
        if (canvas != null)
        {
            chat = new FoxChatBubbles(canvas, IsLocalHuman, SubmitChat, CancelChat);
            chat.AddNickname(IsLocalHuman, true, BeginNicknameEdit, ValidateNicknameDraft, CancelNicknameEdit);
            readChatMessage ??= ReadChatMessage;
            chatCamera = Camera.main?.GetComponent<PlayfieldCamera>();
            if (chatCamera != null)
                chatCamera.FramingUpdated += UpdateChatView;
        }
    }

    private void CloseChatView()
    {
        if (chatCamera != null)
            chatCamera.FramingUpdated -= UpdateChatView;
        chatCamera = null;
        chatEditing = false;
        editingMageTurn = editingTdMatch = 0;
        editingChallengeMessage = false;
        chat?.Dispose();
        chat = null;
        Array.Clear(renderedChatTexts, 0, renderedChatTexts.Length);
        renderedRemoteDraft = default;
        renderedRemoteDraftText = string.Empty;
    }

    private void UpdateChatInput()
    {
        if (InTdBattle || FormPanelOpen || GameAudio.SettingsOpen || NicknameInputActive)
        {
            CancelChat();
            return;
        }
        if (chat == null)
            return;

        if (!chatEditing)
        {
            if (Time.frameCount == chatClosedFrame || !Application.isFocused || !(Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)))
                return;
            if (!IsInChallenge && !InTdMatch && market != null && nearbyShop != 0)
            {
                market.Show(nearbyShop, NetworkManager.ServerTime.Time);
                return;
            }
            chatEditing = true;
            editingChallengeMessage = IsInChallenge && ChallengePhoneArmed;
            editingTdMatch = InTdDesign ? TdMatchManager.Active.Round.MatchId : 0;
            editingMageTurn = !IsInChallenge && editingTdMatch == 0 && workshop != null ? MageTurn : 0;
            chat.BeginEdit(editingMageTurn != 0 || editingTdMatch != 0 || editingChallengeMessage
                ? GenerationDescriptionLimit : ChatInputField.Limit);
            sentDraft = string.Empty;
            nextDraftAt = 0;
            if (editingChallengeMessage)
                ChangeChallengeDraftRpc(true, default);
            else if (editingMageTurn == 0)
                ChangeDraftRpc(true, editingTdMatch, default);
            else
                ChangeMageDraftRpc(true, editingMageTurn, default);
        }
        else if (!Application.isFocused || chat.HasLostFocus
            || (editingMageTurn != 0 && editingMageTurn != MageTurn)
            || editingTdMatch != (InTdDesign ? TdMatchManager.Active.Round.MatchId : 0))
        {
            CancelChat();
        }
        else
        {
            string value = CleanChatText(chat.EditedText, editingMageTurn != 0 || editingTdMatch != 0 || editingChallengeMessage
                ? GenerationDescriptionLimit : ChatInputField.Limit);
            if (value == sentDraft || Time.unscaledTimeAsDouble < nextDraftAt)
                return;

            sentDraft = value;
            nextDraftAt = Time.unscaledTimeAsDouble + 0.08;
            if (editingChallengeMessage)
                ChangeChallengeDraftRpc(true, new FixedString4096Bytes(value));
            else if (editingMageTurn == 0)
                ChangeDraftRpc(true, editingTdMatch, new FixedString4096Bytes(value));
            else
                ChangeMageDraftRpc(true, editingMageTurn, new FixedString4096Bytes(value));
        }
    }

    private void UpdateChatView()
    {
        if (chat == null)
            return;

        bool open = IsLocalHuman ? chatEditing : draft.Value.Length != 0;
        string text = string.Empty;
        if (open && IsLocalHuman)
            text = chat.EditedText;
        else if (open)
        {
            if (!renderedRemoteDraft.Equals(draft.Value))
            {
                renderedRemoteDraft = draft.Value;
                renderedRemoteDraftText = renderedRemoteDraft.ToString().Substring(1);
            }
            text = renderedRemoteDraftText;
        }
        bool deadInArena = InMatchArena && !ArenaAlive;
        bool aboveHealthBar = InMatchArena && !deadInArena;
        float nameHeight = aboveHealthBar ? OverheadHealthBarHeight + OverheadHealthBarThickness * .5f
            : activeForm?.OverheadHeight ?? 1.48f;
        float elevation = IsInChallenge ? ChallengeElevation : TrialHoverHeight;
        Vector3 chatOrigin = transform.position + Vector3.back * elevation;
        chat.Layout(chatOrigin, nameHeight,
            !InTdBattle && (deadInArena || foxAnimator.Artwork.enabled),
            OverheadNickname(NetworkManager.ServerTime.Time), CanBeginNickname, open, text, history.Count, readChatMessage,
            aboveHealthBar, !IsLocalHuman && remoteNicknameDraft != null,
            showNickname: !deadInArena, keepEditorOnScreen: deadInArena && IsLocalHuman);
    }

    internal const float OverheadHealthBarThickness = .14f;
    internal float OverheadHealthBarHeight => Mathf.Max(1.35f, (activeForm?.OverheadHeight ?? 1.25f) + .10f);

    private (uint Id, string Text, float LifetimeOpacity) ReadChatMessage(int index)
    {
        ChatMessage message = history[index];
        // Message text is immutable; fading still uses the current network clock every frame.
        if (renderedChatTexts[index] == null || renderedChatSequences[index] != message.Sequence)
        {
            renderedChatSequences[index] = message.Sequence;
            renderedChatTexts[index] = message.Text.ToString();
        }
        return (message.Sequence, renderedChatTexts[index], ChatOpacity(message.FadeStartedAt, NetworkManager.ServerTime.Time));
    }

    private static float ChatOpacity(double fadeStartedAt, double now)
    {
        return fadeStartedAt == Unfaded ? 1f : (float)Math.Clamp(1d - (now - fadeStartedAt) / ChatFadeSeconds, 0d, 1d);
    }

    private void UpdateChatLifetime(bool moving)
    {
        if (history.Count == 0)
            return;

        double now = NetworkManager.ServerTime.Time;
        while (history.Count > 0 && ChatOpacity(history[0].FadeStartedAt, now) == 0f)
            history.RemoveAt(0);

        if (!moving)
            return;

        for (int index = history.Count - 1; index >= 0; --index)
        {
            ChatMessage message = history[index];
            if (message.FadeStartedAt != Unfaded)
                break;

            message.FadeStartedAt = now;
            history[index] = message;
        }
    }

    private void SubmitChat(string text)
    {
        if (!chatEditing)
            return;

        uint turn = editingMageTurn, matchId = editingTdMatch;
        bool toPhone = editingChallengeMessage;
        EndChatEdit();
        if (toPhone)
            SendChallengeWish(text);
        else if (turn != 0)
            workshop?.GenerateAtMage(turn, CleanChatText(text, GenerationDescriptionLimit).Trim());
        else
            SendChatRpc(matchId, new FixedString4096Bytes(CleanChatText(text, matchId == 0 ? ChatInputField.Limit : GenerationDescriptionLimit).Trim()));
    }

    private void CancelChat()
    {
        if (!chatEditing)
            return;

        EndChatEdit();
    }

    private void EndChatEdit()
    {
        if (IsSpawned)
        {
            if (editingChallengeMessage)
                ChangeChallengeDraftRpc(false, default);
            else if (editingMageTurn == 0)
                ChangeDraftRpc(false, editingTdMatch, default);
            else
                ChangeMageDraftRpc(false, editingMageTurn, default);
        }
        chatEditing = false;
        editingMageTurn = editingTdMatch = 0;
        editingChallengeMessage = false;
        // EventSystem can submit before this component sees the same Enter key in Update.
        chatClosedFrame = Time.frameCount;
        chat.EndEdit();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void ChangeChallengeDraftRpc(bool open, FixedString4096Bytes value)
    {
        if (!IsInChallenge) return;
        draft.Value = open && challengePhoneReady
            ? new FixedString4096Bytes(" " + CleanChatText(value.ToString(), GenerationDescriptionLimit)) : default;
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void ChangeDraftRpc(bool open, uint matchId, FixedString4096Bytes value)
    {
        if (!ChatContextCurrent(matchId)) return;
        serverDraftMageTurn = 0;
        // A prefixed space distinguishes an empty open editor from a closed draft.
        draft.Value = open ? new FixedString4096Bytes(" " + CleanChatText(value.ToString(), matchId == 0 ? ChatInputField.Limit : GenerationDescriptionLimit)) : default;
        if (matchId != 0) RefreshTdStatus();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void ChangeMageDraftRpc(bool open, uint turn, FixedString4096Bytes value)
    {
        if (!open)
        {
            if (serverDraftMageTurn == turn)
            {
                draft.Value = default;
                serverDraftMageTurn = 0;
            }
            return;
        }
        if (!HasMageTurn(turn))
            return;
        serverDraftMageTurn = turn;
        draft.Value = new FixedString4096Bytes(" " + CleanChatText(value.ToString(), GenerationDescriptionLimit));
    }

    private bool ChatContextCurrent(uint matchId) =>
        matchId == 0 ? !InTdMatch : InTdDesign && TdMatchManager.Active.Round.MatchId == matchId;

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void SendChatRpc(uint matchId, FixedString4096Bytes value)
    {
        if (!ChatContextCurrent(matchId)) return;
        draft.Value = default;
        serverDraftMageTurn = 0;
        string text = CleanChatText(value.ToString(), matchId == 0 ? ChatInputField.Limit : GenerationDescriptionLimit).Trim();
        if (text.Length == 0)
        {
            if (matchId != 0) RefreshTdStatus();
            return;
        }
        AddChatMessage(text);
        if (matchId != 0) SubmitTdPromptFromChat(text);
    }

    private void AddChatMessage(string text)
    {
        if (history.Count == FoxChatBubbles.Levels)
            history.RemoveAt(0);
        history.Add(new ChatMessage { Sequence = ++chatSequence, Text = new FixedString4096Bytes(text), FadeStartedAt = Unfaded });
    }

    private static string CleanChatText(string value, int limit = ChatInputField.Limit)
    {
        var clean = new StringBuilder(Math.Min(value.Length, limit));
        for (int index = 0; index < value.Length && clean.Length < limit; index++)
        {
            char character = value[index];
            if (char.IsHighSurrogate(character))
            {
                if (clean.Length + 2 <= limit && index + 1 < value.Length && char.IsLowSurrogate(value[index + 1]))
                    clean.Append(character).Append(value[++index]);
            }
            else if (!char.IsLowSurrogate(character))
            {
                clean.Append(char.IsControl(character) || character == '\u2028' || character == '\u2029' ? ' ' : character);
            }
        }
        return clean.ToString();
    }
}
