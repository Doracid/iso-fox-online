using System;
using Unity.Netcode;
using UnityEngine;

internal struct TrialFlight : INetworkSerializable, IEquatable<TrialFlight>
{
    internal double StartedAt;
    internal Vector2 Departure, Landing;

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref StartedAt);
        serializer.SerializeValue(ref Departure);
        serializer.SerializeValue(ref Landing);
    }

    public bool Equals(TrialFlight other) => StartedAt == other.StartedAt
        && Departure.Equals(other.Departure) && Landing.Equals(other.Landing);
}

[RequireComponent(typeof(Rigidbody2D), typeof(FoxAnimator))]
public sealed partial class NetworkFox : NetworkBehaviour
{
    private const byte Neutral = 4;
    private const byte DownRight = 2;
    private const byte Running = 16;
    private const double InputInterval = 1d / 20d;
    private const double InputTimeout = 0.5d;
    internal const float TrialAscentSeconds = 3.2f;

    [SerializeField, Min(0f)] private float speed = 4.5f;
    [SerializeField] private GameObject ownerMarker;

    private readonly NetworkVariable<byte> pose = new(DownRight);
    private readonly NetworkVariable<double> survivalEntranceAt = new(0d, NetworkVariableReadPermission.Owner);
    private readonly NetworkVariable<TrialFlight> trialFlight = new();
    private bool trialArtRaised;
    internal bool IsInSurvivalTrial => trialFlight.Value.StartedAt > 0d;
    internal TrialFlight CurrentTrialFlight => trialFlight.Value;
    internal float TrialFlightAge => Mathf.Max(0f, (float)(ArenaTime - trialFlight.Value.StartedAt));
    internal float TrialAscentProgress => Mathf.Clamp01(TrialFlightAge / TrialAscentSeconds);
    internal bool IsRisingToTrial => IsInSurvivalTrial && TrialAscentProgress < 1f;
    internal float TrialHoverHeight
    {
        get
        {
            if (!IsInSurvivalTrial) return 0f;
            float progress = TrialAscentProgress;
            return .33f * progress + 1.65f * Mathf.Sin(Mathf.PI * progress);
        }
    }
    internal double SurvivalEntranceAt => survivalEntranceAt.Value;

    private Rigidbody2D body;
    private FoxAnimator foxAnimator;
    private byte pendingInput = Neutral;
    private byte facing = DownRight;
    private byte sentInput = byte.MaxValue;
    private ushort sendSequence;
    private ushort receivedSequence;
    private bool receivedInput;
    private double inputReceivedAt;
    private double nextInputAt;

    internal bool IsInTrialZone => WhiteboxTrialZone.Contains(IsServer ? body.position : (Vector2)transform.position);

    private void Awake()
    {
        InitializeChat();
        arenaPickups = new NetworkList<ArenaPickup>();
        tdCardPreviews = new NetworkList<TdCardPreviewEntry>();
        tdMatchCards = new NetworkList<TdDeckCardEntry>();
        challengeRoles = new NetworkList<ChallengeRole>(readPerm: NetworkVariableReadPermission.Owner);
        body = GetComponent<Rigidbody2D>();
        foxAnimator = GetComponent<FoxAnimator>();
    }

    private MarketCounter market;
    internal bool ShopOpen => market?.Open == true;
    private int nearbyShop;

    public override void OnNetworkSpawn()
    {
        ownerMarker.SetActive(IsLocalHuman);
        ApplyPose();
        OpenChatView();
        OpenNickname();
        OpenFormView();
        OpenShareWorkshop();
        OpenTrialCombat();
        OpenMatchArena();
        OpenChallenge();
        tdSlot.OnValueChanged += TdSlotChanged;
        TdSlotChanged(-1, tdSlot.Value);
        TdMatchManager.Active?.Join(this, CarriesTrialState);
        if (IsLocalHuman && GameObject.Find("HUD")?.GetComponent<Canvas>() is Canvas hud)
        {
            market = new MarketCounter(hud);
            market.SetGuest(foxAnimator);
        }
    }

    public override void OnNetworkDespawn()
    {
        if (trialArtRaised) foxAnimator.SetElevationOffset(Vector3.zero);
        trialArtRaised = false;
        transformationSparks?.Dispose();
        transformationSparks = null;
        workshopTransforming = false;
        market?.Dispose();
        market = null;
        TdMatchManager.Active?.Leave(this);
        tdSlot.OnValueChanged -= TdSlotChanged;
        CloseChallenge();
        CloseMatchArena();
        CloseNickname();
        CloseChatView();
        CloseShareWorkshop();
        CloseFormView();
        CloseTrialCombat();
    }

    private void Update()
    {
        if (!IsSpawned)
            return;

        if (IsLocalHuman)
        {
            UpdateNicknameInput();
            bool mayShop = !InMatchArena && !InTdMatch && !IsInChallenge && !IsInTrialZone && !IsInSurvivalTrial && !GameAudio.SettingsOpen && !IsTransforming && !NicknameInputActive && !chatEditing && workshop?.IsOpen != true;
            nearbyShop = mayShop ? CapitalScenery.NearShop(TrialPosition) : 0;
            bool wasShopping = ShopOpen;
            if (wasShopping)
            {
                if (nearbyShop == 0) market.Close();
                else if (Application.isFocused)
                {
                    market.Walk(PlayerMovement.ReadScreenInput(), Time.unscaledDeltaTime);
                    if (Input.GetKeyDown(KeyCode.Escape)) market.Back();
                    else if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) market.Interact();
                }
            }
            market?.Hint(nearbyShop);
            market?.Work(TrialPosition, mayShop && !wasShopping && !FormPanelOpen && Application.isFocused,
                Input.GetKeyDown(KeyCode.F), Time.unscaledTimeAsDouble);
            market?.Resize();
            if (!wasShopping) UpdateChatInput();
            bool canMove = Application.isFocused && !chatEditing && !NicknameInputActive && !FormPanelOpen && !GameAudio.SettingsOpen && (InTdDesign || MayFight);
            if (IsInSurvivalTrial && Application.isFocused && Input.GetKeyDown(KeyCode.Escape))
                ExitSurvivalTrialRpc();
            Vector2 movement = PlayerMovement.ReadScreenInput();
            SendInput(canMove ? movement : Vector2.zero);
            UpdateChallengeInputs(canMove);
            UpdateDodgeInput(movement, canMove && !InTdDesign && (!IsInChallenge || ChallengeState.Phase == 0 && !IsTypingText()));
            UpdateTrialInput();
        }

        if (IsServer)
        {
            UpdateAiPlayer();
            if (FormsLocked)
            {
                if (cottageStartedAt.Value >= 0d) cottageStartedAt.Value = -1d;
                CancelLockedFormUpload();
            }
            else
                TryEquipGeneratedForm();
            if (!dodging && pendingInput != Neutral)
                facing = pendingInput;
            bool moving = InTdDesign ? designWalking : motionDuration <= 0f
                && (IsInChallenge ? challengeVelocity : body.linearVelocity).sqrMagnitude > .01f;
            byte state = (byte)(facing | (moving ? Running : 0));
            if (pose.Value != state)
                pose.Value = state;
            UpdateChatLifetime(moving || isRaidBoss.Value);
            if (GenerationActive && Time.unscaledTimeAsDouble >= transformationDeadline)
                FailGeneration(serverGenerationSequence, "等待变身完成超时，请重试。");
        }

        ApplyPose();
        if (tdBodyHidden != InTdBattle)
        {
            tdBodyHidden = InTdBattle;
            SetArenaBodyVisible(!tdBodyHidden && (!InMatchArena || ArenaAlive));
        }
        StepTrialArt();
        StepChallengeArt();
        UpdateForms();
        UpdateShareWorkshop();
    }

    private void UpdateSurvivalEntrance()
    {
        if (!CanEnterSurvivalTrial())
        {
            if (survivalEntranceAt.Value != 0d) survivalEntranceAt.Value = 0d;
            return;
        }

        double now = ArenaTime;
        if (survivalEntranceAt.Value == 0d)
        {
            survivalEntranceAt.Value = now + CapitalLayout.EntranceSeconds;
            return;
        }
        if (now < survivalEntranceAt.Value) return;

        Vector2 start = CapitalLayout.SurvivalTrial.center + Vector2.down * 5f;
        if (!TryPracticeLanding(start, out Vector2 landing)) return;
        survivalEntranceAt.Value = 0d;
        trialFlight.Value = new TrialFlight { StartedAt = now, Departure = TrialPosition, Landing = landing };
        ResetArenaActions();
        Warp(landing);
    }

    private bool CanEnterSurvivalTrial() => !IsAiPlayer && !IsInSurvivalTrial && !InMatchArena
        && !InTdMatch && !IsInChallenge && !IsTransforming && !GenerationActive && upload == null
        && TrialCombatArena.FormArena != null && CapitalLayout.InsideEntrance(CapitalLayout.TrialEntrance, TrialPosition);

    private void StepTrialArt()
    {
        bool raised = IsInSurvivalTrial;
        if (!raised && !trialArtRaised) return;
        trialArtRaised = raised;
        if (foxAnimator.Artwork is SpriteRenderer art)
            foxAnimator.SetElevationOffset(art.transform.parent.InverseTransformVector(Vector3.back * TrialHoverHeight));
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void ExitSurvivalTrialRpc()
    {
        if (IsInSurvivalTrial) ExitSurvivalTrial();
    }

    private void ExitSurvivalTrial()
    {
        Vector2 entrance = CapitalLayout.Entrances[CapitalLayout.TrialEntrance].Center;
        Vector2 street = new(0f, entrance.y);
        trialFlight.Value = default;
        survivalEntranceAt.Value = 0d;
        ResetArenaActions();
        Warp(TryPracticeLanding(street, out Vector2 landing) ? landing : CapitalLayout.Spawn);
    }

    private static bool TryPracticeLanding(Vector2 center, out Vector2 landing)
    {
        Physics2D.SyncTransforms();
        for (int ring = 0; ring <= 2; ring++)
        for (int y = -ring; y <= ring; y++)
        for (int x = -ring; x <= ring; x++)
        {
            if (Mathf.Max(Mathf.Abs(x), Mathf.Abs(y)) != ring) continue;
            Vector2 point = center + new Vector2(x, y) * .89f;
            if (Physics2D.OverlapBox(point, Vector2.one * .86f, 0f) != null) continue;
            landing = point;
            return true;
        }

        landing = default;
        return false;
    }

    private void LateUpdate()
    {
        if (!IsSpawned || !IsClient)
            return;
        if (chatCamera == null || !chatCamera.isActiveAndEnabled)
            UpdateChatView();
        UpdateFormSwitch();
        UpdateTransformationView();
    }

    private void FixedUpdate()
    {
        if (!IsSpawned || !IsServer)
            return;

        UpdateArenaTimedBuffs();
        if (Time.unscaledTimeAsDouble - inputReceivedAt > InputTimeout)
            pendingInput = Neutral;
        if (InTdDesign)
        {
            var map = TdMatchManager.Active.DesignMap;
            var delta = PlayerMovement.ToPlaneDirection(Decode(pendingInput)) * (speed * Time.fixedDeltaTime);
            Vector2 from = body.position;
            Vector2 next = map.Slide(from, delta, TdBoardMap.DesignRadius);
            body.linearVelocity = Vector2.zero;
            body.position = next;
            designWalking = (next - from).sqrMagnitude > .000001f;
            return;
        }
        if (InTdBattle)
        {
            body.linearVelocity = Vector2.zero;
            return;
        }
        UpdateSurvivalEntrance();
        if (IsRisingToTrial)
        {
            body.linearVelocity = Vector2.zero;
            return;
        }
        UpdateChallengeEntrance();
        if (AdvanceChallengeMotion()) return;
        if (AdvanceArenaMotion())
            return;
        if (!MayFight || Time.unscaledTimeAsDouble < trialHitStopUntil)
        {
            body.linearVelocity = Vector2.zero;
            return;
        }
        float moveSpeed = speed * (EquippedCombat?.MoveMultiplier ?? 1f) * FormMovement;
        Vector2 desiredDir = FormWorld != null && FormWorld.TryGetFearDirection(CombatId, TrialPosition, out Vector2 fleeDir)
            ? fleeDir
            : PlayerMovement.ToPlaneDirection(Decode(pendingInput));
        Vector2 desiredVelocity = desiredDir * moveSpeed;
        if (IsInSurvivalTrial)
            body.linearVelocity = Vector2.MoveTowards(body.linearVelocity, desiredVelocity * .68f, 8f * Time.fixedDeltaTime);
        else if (FormWorld != null && FormWorld.IsOiled(CombatId))
            body.linearVelocity = Vector2.Lerp(body.linearVelocity, desiredVelocity, Mathf.Clamp01(Time.fixedDeltaTime * 3.8f));
        else
            body.linearVelocity = desiredVelocity;
    }

    private void SendInput(Vector2 input)
    {
        byte code = Encode(input);
        double now = Time.unscaledTimeAsDouble;
        if (code == sentInput && now < nextInputAt)
            return;

        sentInput = code;
        nextInputAt = now + InputInterval;
        ++sendSequence;
        if (IsServer)
            AcceptInput(code, sendSequence);
        else
            SendInputRpc(code, sendSequence);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner, Delivery = RpcDelivery.Unreliable)]
    private void SendInputRpc(byte code, ushort sequence)
    {
        AcceptInput(code, sequence);
    }

    private void AcceptInput(byte code, ushort sequence)
    {
        // Ignore reordering while allowing the 16-bit sample number to wrap.
        if (code > 8 || (receivedInput && unchecked((short)(sequence - receivedSequence)) <= 0))
            return;

        pendingInput = code;
        receivedSequence = sequence;
        receivedInput = true;
        inputReceivedAt = Time.unscaledTimeAsDouble;
    }

    private void ApplyPose()
    {
        byte state = pose.Value;
        foxAnimator.SetMotion(Decode((byte)(state & 15)), (state & Running) != 0);
    }

    private static byte Encode(Vector2 input) => (byte)((int)input.x + 1 + 3 * ((int)input.y + 1));

    private static Vector2 Decode(byte code) => new Vector2(code % 3 - 1, code / 3 - 1);
}
