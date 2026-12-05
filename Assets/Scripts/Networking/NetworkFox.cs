using Unity.Netcode;
using UnityEngine;

[RequireComponent(typeof(Rigidbody2D), typeof(FoxAnimator))]
public sealed partial class NetworkFox : NetworkBehaviour
{
    private const byte Neutral = 4;
    private const byte DownRight = 2;
    private const byte Running = 16;
    private const double InputInterval = 1d / 20d;
    private const double InputTimeout = 0.5d;

    [SerializeField, Min(0f)] private float speed = 4.5f;
    [SerializeField] private GameObject ownerMarker;

    private readonly NetworkVariable<byte> pose = new(DownRight);
    private readonly NetworkVariable<int> practiceOrigin = new(-1, NetworkVariableReadPermission.Owner);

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
        if (IsLocalHuman && GameObject.Find("HUD")?.GetComponent<Canvas>() is Canvas hud)
        {
            market = new MarketCounter(hud);
            market.SetGuest(foxAnimator);
            market.Commission = text => workshop != null && workshop.GenerateAtMage(0, text);
        }
    }

    public override void OnNetworkDespawn()
    {
        transformationSparks?.Dispose();
        transformationSparks = null;
        workshopTransforming = false;
        market?.Dispose();
        market = null;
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
            bool mayShop = !InMatchArena && !IsInTrialZone && !GameAudio.SettingsOpen && !IsTransforming && !NicknameInputActive && !chatEditing && workshop?.IsOpen != true;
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
            market?.Resize();
            if (!wasShopping) UpdateChatInput();
            bool canMove = Application.isFocused && !chatEditing && !NicknameInputActive && !FormPanelOpen && !GameAudio.SettingsOpen && MayFight;
            if (canMove && Input.GetKeyDown(KeyCode.F) && TryGetPracticeLink(out _, out bool returning))
                UsePracticeLinkRpc(returning);
            Vector2 movement = PlayerMovement.ReadScreenInput();
            SendInput(canMove ? movement : Vector2.zero);
            UpdateDodgeInput(movement, canMove);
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
            bool moving = motionDuration <= 0f && body.linearVelocity.sqrMagnitude > 0.01f;
            byte state = (byte)(facing | (moving ? Running : 0));
            if (pose.Value != state)
                pose.Value = state;
            UpdateChatLifetime(moving);
            if (GenerationActive && Time.unscaledTimeAsDouble >= transformationDeadline)
                FailGeneration(serverGenerationSequence, "等待变身完成超时，请重试。");
        }

        ApplyPose();
        UpdateForms();
        UpdateShareWorkshop();
    }

    internal bool TryGetPracticeLink(out Vector2 marker, out bool returning)
    {
        marker = default;
        returning = false;
        if (!IsSpawned || IsAiPlayer || InMatchArena || TrialCombatArena.FormArena == null)
            return false;

        Vector2 position = TrialPosition;
        if (practiceOrigin.Value >= 0 && CapitalLayout.PracticeReturn.Contains(position))
        {
            marker = CapitalLayout.PracticeReturn.center;
            returning = true;
            return true;
        }

        if (!CapitalLayout.InsideEntrance(CapitalLayout.TrialEntrance, position)) return false;
        marker = CapitalLayout.Entrances[CapitalLayout.TrialEntrance].Center;
        return true;
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void UsePracticeLinkRpc(bool returning)
    {
        if (dodging || motionDuration > 0f || IsTransforming || !TryGetPracticeLink(out _, out bool canReturn)
            || returning != canReturn)
            return;

        int slot = returning ? practiceOrigin.Value : CapitalLayout.TrialEntrance;
        Vector2 destination = returning ? CapitalLayout.Entrances[slot].Center : CapitalLayout.PracticeReturn.center;
        if (!TryPracticeLanding(destination, out Vector2 landing)) return;

        practiceOrigin.Value = returning ? -1 : slot;
        pendingInput = Neutral;
        ClearWorkshopPress();
        combatEpoch++;
        foxAnimator.CancelAttack();
        Warp(landing);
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
        if (AdvanceArenaMotion())
            return;
        body.linearVelocity = !MayFight || Time.unscaledTimeAsDouble < trialHitStopUntil
            ? Vector2.zero
            : PlayerMovement.ToPlaneDirection(Decode(pendingInput)) * (speed * (EquippedCombat?.MoveMultiplier ?? 1f) * FormMovement);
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
