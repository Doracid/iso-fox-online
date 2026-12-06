using System;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

public sealed partial class NetworkFox
{
    private const string MageFailure = "这次没能变身，再试一次吧。";
    private const string MageSuccess = "好啦！";
    private static readonly FixedString128Bytes MageGreeting = new("这次想变成什么呢？");
    private static readonly FixedString128Bytes MageWaiting = new("好的，稍等一下。");
    private static readonly (FixedString128Bytes Text, double Seconds)[] MageIntroduction =
    {
        (new("你好！"), 2d),
        (new("我是黑米粥~"), 2.5d),
        (new("我的设定是帮你变身成其他东西..."), 4.5d),
        (new("嗯，只要是东西就可以。"), 3.5d),
        (new("技能也可以描述的哦~"), 3.5d),
    };
    private static readonly (FixedString128Bytes Text, double Seconds)[] CottageIntroduction =
    {
        (new("这是我的小屋。"), 3d),
        (new("想来了解一下我的日常工作吗？"), 4.5d),
        (new("进来看看吧"), 2.5d),
    };
    private static readonly (FixedString128Bytes Text, double Seconds)[] ShortcutIntroduction =
    {
        (new("想要随时随地使用我的屋子？"), 3.8d),
        (new("送你个快捷按钮~"), 5.2d),
    };

    private struct MageDialogue : INetworkSerializable, IEquatable<MageDialogue>
    {
        public uint Turn;
        public FixedString128Bytes Overhead, Continuation;
        public bool CottageIntroduced, ShortcutUnlocked, ShortcutSpeaking;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref Turn);
            serializer.SerializeValue(ref Overhead);
            serializer.SerializeValue(ref Continuation);
            serializer.SerializeValue(ref CottageIntroduced);
            serializer.SerializeValue(ref ShortcutUnlocked);
            serializer.SerializeValue(ref ShortcutSpeaking);
        }

        public bool Equals(MageDialogue other) => Turn == other.Turn && Overhead.Equals(other.Overhead)
            && Continuation.Equals(other.Continuation) && CottageIntroduced == other.CottageIntroduced
            && ShortcutUnlocked == other.ShortcutUnlocked && ShortcutSpeaking == other.ShortcutSpeaking;
    }

    private readonly NetworkVariable<MageDialogue> mageDialogue = new(readPerm: NetworkVariableReadPermission.Owner);
    private readonly NetworkVariable<bool> transforming = new();
    private uint serverMageTurn;
    private bool mageProfileReady, mageIntroduced, cottageIntroduced, hasCustomForms, cottageVisited, mageShortcutUnlocked;
    private (FixedString128Bytes Text, double Seconds)[] mageIntro;
    private double mageIntroStartedAt = -1d;
    private double mageShortcutStartedAt = -1d;
    private FixedString128Bytes mageReply;
    private double mageReplyUntil;
    private double transformationDeadline;
    private TransformationSparks transformationSparks;

    internal uint MageTurn => FormsLocked ? 0 : mageDialogue.Value.Turn;
    internal string MageOverheadLine => mageDialogue.Value.Overhead.ToString();
    internal string MageContinuationLine => mageDialogue.Value.Continuation.ToString();
    internal bool MageCottageIntroduced => mageDialogue.Value.CottageIntroduced;
    internal bool MageShortcutUnlocked => mageDialogue.Value.ShortcutUnlocked;
    internal bool MageShortcutSpeaking => mageDialogue.Value.ShortcutSpeaking;
    internal bool IsNearMage => IsSpawned && !FormsLocked && TransfigurationMage.CanInteract(body.position);
    internal bool IsTransforming => transforming.Value;
    internal bool CanQueueForMage => false; // Replaced by private chapel visits.

    internal bool HasMageShortcutDialogue => mageShortcutStartedAt >= 0d;
    private bool HasOngoingMageDialogue => mageIntroStartedAt >= 0d || HasMageShortcutDialogue
        || IsTransforming || mageReply.Length != 0;

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    internal void SetMageProfileRpc(bool customForms, bool visited, bool shortcutCompleted)
    {
        mageProfileReady = true;
        if (HasMageTurn(serverMageTurn) && (hasCustomForms != customForms || cottageVisited != visited))
            mageIntroStartedAt = -1d;
        hasCustomForms = customForms;
        cottageVisited |= visited || shortcutCompleted;
        if (shortcutCompleted)
        {
            mageShortcutUnlocked = true;
            mageIntroduced = cottageIntroduced = true;
            mageIntroStartedAt = mageShortcutStartedAt = -1d;
        }
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    internal void RequestMageShortcutRpc()
    {
        if (cottageVisited && !mageShortcutUnlocked && !HasMageShortcutDialogue)
            mageShortcutStartedAt = Time.unscaledTimeAsDouble;
    }

    internal void BeginMageTurn(uint turn) => serverMageTurn = turn;

    internal void EndMageTurn()
    {
        if (serverDraftMageTurn != 0)
        {
            draft.Value = default;
            serverDraftMageTurn = 0;
        }
        serverMageTurn = 0;
    }

    private bool HasMageTurn(uint turn) => turn != 0 && turn == serverMageTurn && IsNearMage;

    internal bool TryGetMageShortcutLine(double now, out FixedString128Bytes line)
    {
        line = default;
        if (!HasMageShortcutDialogue) return false;
        double elapsed = now - mageShortcutStartedAt;
        line = TimedMageLine(ShortcutIntroduction, ref elapsed);
        if (line.Length != 0) return true;
        mageShortcutUnlocked = true;
        // Give the shortcut button time to finish its summon animation before the final line.
        if (elapsed < 4.5d)
        {
            if (elapsed >= 1d) line = new FixedString128Bytes("不用谢，哼哼~");
            return true;
        }
        mageShortcutStartedAt = -1d;
        return false;
    }

    internal FixedString128Bytes GetMageLine(double now, bool atWitch)
    {
        if (IsTransforming)
            return MageWaiting;
        if (mageReply.Length != 0)
        {
            if (mageReplyUntil == 0d) mageReplyUntil = now + 6d;
            if (now < mageReplyUntil) return mageReply;
            mageReply = default;
        }

        if (mageIntroStartedAt < 0d)
        {
            if (cottageVisited || cottageIntroduced || (!atWitch && !CanHearCottageIntroduction()))
                return atWitch && mageShortcutUnlocked ? MageGreeting : default;
            mageIntro = !hasCustomForms && !mageIntroduced ? MageIntroduction : CottageIntroduction;
            if (mageIntro == MageIntroduction) mageIntroduced = true;
            mageIntroStartedAt = now;
        }

        double introElapsed = now - mageIntroStartedAt;
        FixedString128Bytes introLine = TimedMageLine(mageIntro, ref introElapsed);
        if (introLine.Length != 0) return introLine;
        if (mageIntro == MageIntroduction)
        {
            mageIntro = CottageIntroduction;
            mageIntroStartedAt = now - introElapsed;
            introLine = TimedMageLine(mageIntro, ref introElapsed);
            if (introLine.Length != 0) return introLine;
        }
        cottageIntroduced = true;
        mageIntroStartedAt = -1d;
        return atWitch && mageShortcutUnlocked ? MageGreeting : default;
    }

    private bool CanHearCottageIntroduction() => mageProfileReady && IsSpawned && !FormsLocked
        && TransfigurationMage.IsNearCottage(body.position);

    private static FixedString128Bytes TimedMageLine(
        (FixedString128Bytes Text, double Seconds)[] lines, ref double elapsed)
    {
        foreach (var line in lines)
        {
            if (elapsed < line.Seconds) return line.Text;
            elapsed -= line.Seconds;
        }
        return default;
    }

    internal void SyncMageLine(uint turn, FixedString128Bytes overhead, FixedString128Bytes continuation)
    {
        var dialogue = new MageDialogue
        {
            Turn = turn, Overhead = overhead, Continuation = continuation,
            CottageIntroduced = cottageIntroduced, ShortcutUnlocked = mageShortcutUnlocked,
            ShortcutSpeaking = HasMageShortcutDialogue
        };
        if (!mageDialogue.Value.Equals(dialogue))
            mageDialogue.Value = dialogue;
    }

    private void StartTransformation()
    {
        mageIntroStartedAt = -1d;
        mageReply = default;
        offeredGeneratedPng = null;
        transformationDeadline = Time.unscaledTimeAsDouble + GenerationTimeout;
        transforming.Value = true;
    }

    private void FinishTransformation(bool succeeded)
    {
        if (!IsTransforming)
            return;
        transforming.Value = false;
        offeredGeneratedPng = null;
        mageReply = new FixedString128Bytes(succeeded ? MageSuccess : MageFailure);
        mageReplyUntil = 0d;
    }

    private bool workshopTransforming;
    private readonly NetworkVariable<double> workshopEffectUntil = new();
    private double workshopSparkUntil;

    internal void SetWorkshopTransformation(bool value)
    {
        if (workshopTransforming == value) return;
        workshopTransforming = value;
        if (IsSpawned && IsLocalHuman)
            SetWorkshopTransformationRpc(value);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void SetWorkshopTransformationRpc(bool active)
    {
        if (IsAiPlayer) return;
        workshopEffectUntil.Value = active ? NetworkManager.ServerTime.Time + GenerationTimeout + 30d : 0d;
    }

    private void UpdateTransformationView()
    {
        double now = Time.unscaledTimeAsDouble;
        bool workshopActive = workshopTransforming ||
            workshopEffectUntil.Value > 0d && NetworkManager.ServerTime.Time < workshopEffectUntil.Value;
        if (FormsLocked || formSwitch != null || !(IsTransforming || workshopActive || now < workshopSparkUntil
            || IsInChallenge && challengeGenerating && !ChallengeArtPending))
        {
            transformationSparks?.Hide();
            return;
        }
        if (transformationSparks == null)
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                return;
            Camera view = Camera.main;
            if (view == null)
                return;
            transformationSparks = new TransformationSparks(transform, view.transform);
        }
        transformationSparks.Show(now, IsInChallenge ? ChallengeElevation : 0f);
    }
}
