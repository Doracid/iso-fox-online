using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.EventSystems;

internal struct ChallengeRole : INetworkSerializable, IEquatable<ChallengeRole>
{
    internal FixedString128Bytes Id;
    internal FixedString4096Bytes Design;
    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref Id);
        serializer.SerializeValue(ref Design);
    }
    public bool Equals(ChallengeRole other) => Id.Equals(other.Id) && Design.Equals(other.Design);
}

internal struct ChallengePose : INetworkSerializable, IEquatable<ChallengePose>
{
    internal float Height, LeftEnergy, RightEnergy;
    internal ushort Mechanisms;
    internal byte Phase;
    internal byte Chapter;
    internal double Since, FenceBurnAt;
    internal bool Complete;
    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref Height);
        serializer.SerializeValue(ref LeftEnergy);
        serializer.SerializeValue(ref RightEnergy);
        serializer.SerializeValue(ref Mechanisms);
        serializer.SerializeValue(ref Phase);
        serializer.SerializeValue(ref Chapter);
        serializer.SerializeValue(ref Since);
        serializer.SerializeValue(ref FenceBurnAt);
        serializer.SerializeValue(ref Complete);
    }
    public bool Equals(ChallengePose other) => Height.Equals(other.Height) && LeftEnergy.Equals(other.LeftEnergy) && RightEnergy.Equals(other.RightEnergy)
        && Mechanisms == other.Mechanisms && Phase == other.Phase && Chapter == other.Chapter
        && Since.Equals(other.Since) && FenceBurnAt.Equals(other.FenceBurnAt) && Complete == other.Complete;
}

public sealed partial class NetworkFox
{
    internal const float ChallengeEnergyCapacity = 4f;
    private readonly NetworkVariable<bool> challengeVisit = new();
    private readonly NetworkVariable<ChallengePose> challengePose = new();
    private readonly NetworkVariable<FixedString4096Bytes> challengeBlueprint = new();
    private readonly NetworkVariable<double> challengeBridgeUntil = new();
    private readonly NetworkVariable<double> challengeEntranceAt = new(readPerm: NetworkVariableReadPermission.Owner);
    private bool challengeEntranceMustLeave;
    private NetworkList<ChallengeRole> challengeRoles;
    private readonly Dictionary<string, byte[]> challengeImages = new(StringComparer.Ordinal);
    private Vector2 challengeReturn, challengeVelocity;
    private byte[] challengePreviousForm;
    private bool challengeColliderEnabled, challengePhoneReady, challengePhoneArmed;
    private byte challengeHeld, sentChallengeHeld;
    private double nextChallengeInput, nextChallengeDash;
    private float challengeVerticalSpeed, challengeVisualHeight;
    private ChallengeDesign challengeDesign = new();
    private FixedString4096Bytes cachedChallengeBlueprint;
    private string challengeMessage;
    private double challengeMessageUntil;
    private uint challengeVisitEpoch;

    internal bool IsInChallenge => challengeVisit.Value;
    internal bool ChallengeFoxAttackAvailable => IsInChallenge && formId.Value.Length == 0 && ChallengeForm.left == 0;
    internal double ChallengeEntranceAt => challengeEntranceAt.Value;
    internal bool ChallengePhoneArmed => challengePhoneArmed;
    internal ChallengePose ChallengeState => challengePose.Value;
    internal float ChallengeElevation => challengeVisualHeight;
    internal bool ChallengeFenceOpen => IsInChallenge && ChallengeState.FenceBurnAt > 0d
        && ArenaTime >= ChallengeState.FenceBurnAt + ChallengeLayout.FenceBurnSeconds;
    internal Vector2 ChallengeCheckpoint => ChallengeLayout.Origin
        + (ChallengeState.Chapter > 0 ? ChallengeLayout.BridgeCheckpoint : ChallengeLayout.Start);
    internal bool ChallengeBridgeActive => IsInChallenge && NetworkManager.ServerTime.Time < challengeBridgeUntil.Value;
    internal bool ChallengeMechanismActive(ChallengeMechanism mechanism)
        => IsInChallenge && (challengePose.Value.Mechanisms & (1 << (int)mechanism)) != 0;
    internal float ChallengeButtonProgress(int binding)
    {
        if (binding is not (0 or 1)) return 1f;
        ChallengeMechanism mechanism = ChallengeForm.At(binding);
        if (ChallengeDesign.Consumes(mechanism))
            return Mathf.Clamp01((binding == 0 ? ChallengeState.LeftEnergy : ChallengeState.RightEnergy) / ChallengeEnergyCapacity);
        if (ChallengeDesign.Continuous(mechanism) || mechanism == ChallengeMechanism.None && !(binding == 0 && ChallengeFoxAttackAvailable))
            return 1f;
        return GetSkillCooldown(binding == 1).Progress(ArenaTime);
    }
    internal NetworkList<ChallengeRole> ChallengeRoles => challengeRoles;
    internal string ChallengeMessage => Time.unscaledTimeAsDouble < challengeMessageUntil ? challengeMessage : null;
    internal ChallengeDesign ChallengeForm
    {
        get
        {
            if (!cachedChallengeBlueprint.Equals(challengeBlueprint.Value))
            {
                cachedChallengeBlueprint = challengeBlueprint.Value;
                challengeDesign = ChallengeDesign.Read(cachedChallengeBlueprint.ToString()) ?? new ChallengeDesign();
            }
            return challengeDesign;
        }
    }

    private void OpenChallenge()
    {
        challengeVisit.OnValueChanged += ChallengeVisitChanged;
    }

    private void CloseChallenge()
    {
        challengeVisit.OnValueChanged -= ChallengeVisitChanged;
        challengeHttp?.Abort();
        ChallengeStage.Active?.ClosePanels(this);
    }

    private void ChallengeVisitChanged(bool previous, bool current)
    {
        challengePhoneArmed = false;
        sentChallengeHeld = byte.MaxValue;
        nextChallengeInput = 0;
        if (!current && foxAnimator?.Artwork != null)
        {
            foxAnimator.SetElevationOffset(Vector3.zero);
            foxAnimator.Artwork.enabled = true;
            challengeVisualHeight = 0;
        }
        if (!IsLocalHuman) return;
        CancelChat();
        ChallengeStage.Active?.ClosePanels(this);
    }

    internal void DialChallengePhone()
    {
        if (!IsInChallenge || challengeGenerating) return;
        challengePhoneArmed = true;
        ArmChallengePhoneRpc();
        ShowChallengeNotice("魔女已接听 · 按 Enter 告诉她想变成什么", 30f);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void ArmChallengePhoneRpc()
    {
        if (IsInChallenge && !challengeGenerating) challengePhoneReady = true;
    }

    internal void ShowChallengeNotice(string message, float seconds = 8f)
    {
        challengeMessage = message;
        challengeMessageUntil = Time.unscaledTimeAsDouble + seconds;
    }

    private void UpdateChallengeInputs(bool allowed)
    {
        if (!IsInChallenge)
        {
            return;
        }
        bool shortcuts = Application.isFocused && !chatEditing && !NicknameInputActive && !GameAudio.SettingsOpen
            && !IsTypingText() && challengePose.Value.Phase == 0;
        if (shortcuts && Input.GetKeyDown(KeyCode.F)) { ChallengeLeaveRpc(); return; }
        if (shortcuts && Input.GetKeyDown(KeyCode.Tab)) ChallengeStage.Active?.ToggleConsole(this);
        if (shortcuts && Input.GetKeyDown(KeyCode.C)) ChallengeStage.Active?.ToggleLibrary(this);
        bool active = allowed && !FormPanelOpen && !IsTypingText() && challengePose.Value.Phase == 0;
        bool overUi = ChallengeStage.Active?.PointerInHud == true
            || EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
        byte buttons = 0;
        if (active && !overUi)
        {
            if (Input.GetMouseButton(0)) buttons |= 1;
            if (Input.GetMouseButton(1)) buttons |= 2;
        }
        double now = Time.unscaledTimeAsDouble;
        if (buttons != sentChallengeHeld || now >= nextChallengeInput)
        {
            sentChallengeHeld = buttons;
            nextChallengeInput = now + .08d;
            Vector2 aim = TrialPosition + Vector2.right;
            if (Camera.main is Camera camera)
            {
                Ray ray = camera.ScreenPointToRay(Input.mousePosition);
                if (new Plane(Vector3.forward, Vector3.back * (ChallengeElevation + .4f)).Raycast(ray, out float distance))
                    aim = ray.GetPoint(distance);
            }
            ChallengeInputRpc(buttons, aim);
        }
    }

    private void UpdateChallengeEntrance()
    {
        if (Vector2.Distance(TrialPosition, ChallengeLayout.Entrance) > ChallengeLayout.EntranceRadius)
        {
            challengeEntranceAt.Value = 0d;
            challengeEntranceMustLeave = false;
            return;
        }
        if (challengeEntranceMustLeave || IsAiPlayer || IsInChallenge || InMatchArena || InTdMatch || IsInSurvivalTrial
            || FormsLocked || GenerationActive || FormUploading || upload != null)
        {
            challengeEntranceAt.Value = 0d;
            return;
        }
        double now = NetworkManager.ServerTime.Time;
        if (challengeEntranceAt.Value == 0d)
            challengeEntranceAt.Value = now + ChallengeLayout.EntranceSeconds;
        else if (now >= challengeEntranceAt.Value)
        {
            challengeEntranceAt.Value = 0d;
            EnterChallenge();
        }
    }

    private void EnterChallenge()
    {
        if (IsAiPlayer || IsInChallenge || InMatchArena || InTdMatch || IsInSurvivalTrial || FormsLocked || GenerationActive || FormUploading
            || Vector2.Distance(TrialPosition, ChallengeLayout.Entrance) > ChallengeLayout.EntranceRadius) return;
        challengeReturn = TrialPosition;
        challengePreviousForm = serverForm;
        upload = null;
        pendingGeneratedPng = null;
        ResetArenaActions();
        EndMageTurn();
        challengeImages.Clear();
        challengeRoles.Clear();
        challengeBlueprint.Value = new FixedString4096Bytes(JsonUtility.ToJson(new ChallengeDesign()));
        challengeRoles.Add(new ChallengeRole { Design = challengeBlueprint.Value });
        ++challengeVisitEpoch;
        challengePose.Value = new ChallengePose { LeftEnergy = ChallengeEnergyCapacity, RightEnergy = ChallengeEnergyCapacity,
            FenceBurnAt = ActiveChallengeFenceBurnAt() };
        challengeBridgeUntil.Value = 0;
        challengePhoneReady = false;
        challengeHeld = 0;
        challengeVelocity = Vector2.zero;
        challengeVerticalSpeed = 0;
        nextChallengeDash = 0;
        if (playerCollider != null)
        {
            challengeColliderEnabled = playerCollider.enabled;
            playerCollider.enabled = false;
        }
        serverForm = null;
        formId.Value = default;
        challengeVisit.Value = true;
        Warp(ChallengeLayout.Origin + ChallengeLayout.Start);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    internal void ChallengeLeaveRpc()
    {
        if (!IsInChallenge) return;
        ++challengeVisitEpoch;
        CancelChallengeGeneration();
        challengeHeld = 0;
        challengePhoneReady = false;
        challengeEntranceAt.Value = 0d;
        challengeEntranceMustLeave = true;
        challengeVisit.Value = false;
        challengePose.Value = default;
        challengeBridgeUntil.Value = 0;
        ResetArenaActions();
        if (playerCollider != null) playerCollider.enabled = challengeColliderEnabled;
        Warp(challengeReturn);
        byte[] restore = challengePreviousForm;
        challengePreviousForm = null;
        if (restore != null) InstallForm(restore, new FixedString128Bytes(FormAtlas.Hash(restore)));
        else { serverForm = null; formId.Value = default; }
        challengeImages.Clear();
        challengeRoles.Clear();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void ChallengeInputRpc(byte buttons, Vector2 aim)
    {
        if (!IsInChallenge || buttons > 3 || challengePose.Value.Phase != 0
            || !((aim - TrialPosition).sqrMagnitude < 10000f)) return;
        byte pressed = (byte)(buttons & ~challengeHeld);
        challengeHeld = buttons;
        nextChallengeInputServer = Time.unscaledTimeAsDouble + .3d;
        for (int binding = 0; binding < 2; binding++)
            if ((pressed & (1 << binding)) != 0)
            {
                if (binding == 0 && ChallengeFoxAttackAvailable) UseChallengeFoxAttack(aim);
                else
                {
                    var cooldown = binding == 0 ? meleeCooldown : rangedCooldown;
                    if (cooldown.Value.Progress(ArenaTime) >= 1f && UseChallengeMechanism(ChallengeForm.At(binding), aim))
                        cooldown.Value = new SkillCooldown { StartedAt = ArenaTime, Duration = .4f };
                }
            }
    }

    private double nextChallengeInputServer;

    private void UseChallengeFoxAttack(Vector2 aim)
    {
        FormAttack claw = FormCombat.OriginalFox.melee;
        if (!ConsumeFormCycle(Time.unscaledTimeAsDouble, claw, false, 1f)) return;
        Vector2 offset = aim - TrialPosition;
        Vector2 direction = offset.sqrMagnitude > .0001f ? offset.normalized
            : PlayerMovement.ToPlaneDirection(Decode(facing));
        FormMotionRpc(default, false, CombatFacing(direction), direction, NetworkManager.ServerTime.Time, 1f);
        StartCoroutine(ReleaseChallengeFoxClaw(direction, claw.windup));
    }

    private System.Collections.IEnumerator ReleaseChallengeFoxClaw(Vector2 direction, float windup)
    {
        yield return new WaitForSecondsRealtime(windup);
        if (IsSpawned && ChallengeFoxAttackAvailable && challengePose.Value.Phase == 0)
            ChallengeFoxClawRpc(direction);
    }

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
    private void ChallengeFoxClawRpc(Vector2 direction)
    {
        if (!ChallengeFoxAttackAvailable || challengePose.Value.Phase != 0) return;
        FormAttack claw = FormCombat.OriginalFox.melee;
        float reach = claw.MeleePlacement(FoxAnimator.ProjectAttackDirection(direction, foxAnimator.ArtRotation)).EffectReach;
        ChallengeStage.Active?.ShowFoxClaw(foxAnimator, direction, reach, claw.angle);
    }

    private bool UseChallengeMechanism(ChallengeMechanism mechanism, Vector2 aim)
    {
        if (ChallengeDesign.Continuous(mechanism) || mechanism == ChallengeMechanism.None) return false;
        double now = NetworkManager.ServerTime.Time;
        Vector2 direction = (aim - TrialPosition).normalized;
        if (direction.sqrMagnitude < .01f) direction = Vector2.right;
        var state = challengePose.Value;
        switch (mechanism)
        {
            case ChallengeMechanism.Fireball:
                float distance = ChallengeForm.range;
                float towardFence = Mathf.Abs(direction.x) > .0001f
                    ? (ChallengeLayout.FenceX - (TrialPosition.x - ChallengeLayout.Origin.x)) / direction.x : -1f;
                float hitY = TrialPosition.y - ChallengeLayout.Origin.y + direction.y * towardFence;
                bool hitsFence = !ChallengeFenceOpen && towardFence >= 0f && towardFence <= distance
                    && hitY >= ChallengeLayout.Bounds.yMin && hitY <= ChallengeLayout.Bounds.yMax
                    && state.Height + .7f < ChallengeLayout.FenceHeight;
                if (hitsFence) distance = towardFence;
                float flight = Mathf.Max(.04f, .65f * distance / ChallengeForm.range);
                ChallengeMechanismFxRpc((byte)mechanism, TrialPosition, TrialPosition + direction * distance, flight);
                if (hitsFence) StartCoroutine(IgniteChallengeFenceAfter(flight, challengeVisitEpoch));
                return true;
            case ChallengeMechanism.Jump:
                if (state.Height > .08f) return false;
                challengeVerticalSpeed = 6.4f;
                break;
            case ChallengeMechanism.Dash:
                direction = PlayerMovement.ToPlaneDirection(Decode(pendingInput != Neutral ? pendingInput : facing)).normalized;
                challengeVelocity = direction * 13f;
                nextChallengeDash = now + Mathf.Min(.85f, ChallengeForm.range / 13f);
                if (state.Height < .1f) { state.Height = .12f; challengeVerticalSpeed = 1.8f; }
                break;
            case ChallengeMechanism.Teleport:
                Vector2 end = TrialPosition + direction * ChallengeForm.range;
                Vector2 local = end - ChallengeLayout.Origin;
                if (!ChallengeLayout.Bounds.Contains(local)) return false;
                if (!ChallengeFenceOpen && (ChallengeLayout.ClipFence(TrialPosition - ChallengeLayout.Origin, local) - local).sqrMagnitude > .0001f)
                    return false;
                Warp(end);
                break;
            case ChallengeMechanism.Bridge:
            case ChallengeMechanism.IceBridge:
            case ChallengeMechanism.VineBridge:
                challengeBridgeUntil.Value = now + ChallengeForm.duration + 5f;
                break;
            default:
                return false;
        }
        challengePose.Value = state;
        return true;
    }

    private double ActiveChallengeFenceBurnAt()
    {
        double result = 0d;
        foreach (var client in NetworkManager.ConnectedClientsList)
            if (client.PlayerObject != null && client.PlayerObject.TryGetComponent(out NetworkFox player) && player.IsInChallenge)
                result = Math.Max(result, player.ChallengeState.FenceBurnAt);
        return result;
    }

    private System.Collections.IEnumerator IgniteChallengeFenceAfter(float flight, uint visit)
    {
        yield return new WaitForSecondsRealtime(flight);
        if (!IsSpawned || !IsInChallenge || visit != challengeVisitEpoch || ActiveChallengeFenceBurnAt() > 0d) yield break;
        double at = ArenaTime;
        foreach (var client in NetworkManager.ConnectedClientsList)
        {
            if (client.PlayerObject == null || !client.PlayerObject.TryGetComponent(out NetworkFox player) || !player.IsInChallenge) continue;
            var state = player.challengePose.Value;
            state.FenceBurnAt = at;
            player.challengePose.Value = state;
        }
    }

    private void AdvanceChallengeEnergy(ref ChallengePose state, float dt)
    {
        state.Mechanisms = 0;
        for (int binding = 0; binding < 2; binding++)
        {
            ChallengeMechanism mechanism = ChallengeForm.At(binding);
            bool held = (challengeHeld & (1 << binding)) != 0;
            bool consumes = ChallengeDesign.Consumes(mechanism);
            float energy = binding == 0 ? state.LeftEnergy : state.RightEnergy;
            if (held && mechanism != ChallengeMechanism.None && (!consumes || energy > 0f))
                state.Mechanisms |= (ushort)(1 << (int)mechanism);
            energy = consumes && held ? Mathf.Max(0f, energy - dt) : Mathf.Min(ChallengeEnergyCapacity, energy + dt * 2f);
            if (binding == 0) state.LeftEnergy = energy;
            else state.RightEnergy = energy;
        }
    }

    private void StartChallengeDodge(byte code)
    {
        double now = ArenaTime;
        if (code > 8 || code == Neutral || challengePose.Value.Phase != 0 || now < nextChallengeDash) return;
        DodgeAvailability availability = dodgeAvailability.Value;
        int slot = availability.FindReadySlot(now, DodgeCount);
        if (slot < 0) return;
        Vector2 direction = PlayerMovement.ToPlaneDirection(Decode(code));
        availability.Spend(slot, now, DodgeRecharge);
        dodgeAvailability.Value = availability;
        facing = code;
        dodging = true;
        challengeVelocity = direction * (DodgeDistance / DodgeDuration);
        nextChallengeDash = now + DodgeDuration;
        ShowDodgeAfterimagesRpc(TrialPosition, TrialPosition + direction * DodgeDistance);
    }

    private bool AdvanceChallengeMotion()
    {
        if (!IsInChallenge) return false;
        float dt = Time.fixedUnscaledDeltaTime;
        double now = NetworkManager.ServerTime.Time;
        var state = challengePose.Value;
        body.linearVelocity = Vector2.zero;
        if (Time.unscaledTimeAsDouble > nextChallengeInputServer) challengeHeld = 0;
        if (state.Phase != 0)
        {
            dodging = false;
            state.Mechanisms = 0;
            challengeVelocity = Vector2.zero;
            if (state.Phase == 1)
            {
                state.Height -= dt * 5f;
                if (now - state.Since >= 1.15d)
                {
                    state.Phase = 2;
                    state.Since = now;
                    state.Height = 0;
                    Warp(ChallengeCheckpoint);
                }
            }
            else if (now - state.Since >= .9d)
            {
                state.Phase = 0;
                state.LeftEnergy = state.RightEnergy = ChallengeEnergyCapacity;
                challengeVerticalSpeed = 0;
                dodgeAvailability.Value = default;
            }
            challengePose.Value = state;
            return true;
        }
        Vector2 heading = PlayerMovement.ToPlaneDirection(Decode(pendingInput));
        AdvanceChallengeEnergy(ref state, dt);
        bool fly = (state.Mechanisms & (1 << (int)ChallengeMechanism.Fly)) != 0;
        bool floating = (state.Mechanisms & (1 << (int)ChallengeMechanism.Float)) != 0;
        bool glide = (state.Mechanisms & (1 << (int)ChallengeMechanism.Glide)) != 0;
        bool fast = (state.Mechanisms & (1 << (int)ChallengeMechanism.Speed)) != 0;
        float move = ChallengeForm.speed * (fast ? 1.7f : glide ? 1.25f : 1f);
        if (now >= nextChallengeDash)
        {
            dodging = false;
            challengeVelocity = heading * move;
        }
        Vector2 point = body.position + challengeVelocity * dt;
        Vector2 p = point - ChallengeLayout.Origin;
        p.x = Mathf.Clamp(p.x, ChallengeLayout.Bounds.xMin, ChallengeLayout.Bounds.xMax);
        p.y = Mathf.Clamp(p.y, ChallengeLayout.Bounds.yMin, ChallengeLayout.Bounds.yMax);
        if (!ChallengeFenceOpen && state.Height < ChallengeLayout.FenceHeight)
            p = ChallengeLayout.ClipFence(body.position - ChallengeLayout.Origin, p);
        point = ChallengeLayout.Origin + p;
        bool ground = ChallengeLayout.Ground(p) || ChallengeBridgeActive && ChallengeLayout.GapBridge.Contains(p);
        if (fly)
        {
            challengeVerticalSpeed = 2.5f;
        }
        else if (floating)
        {
            challengeVerticalSpeed = state.Height < .45f ? 1.8f : 0f;
        }
        else challengeVerticalSpeed = Mathf.Max(glide ? -.6f : -6f, challengeVerticalSpeed - dt * 10f);
        state.Height = Mathf.Min(ChallengeLayout.MaxFlyHeight, state.Height + challengeVerticalSpeed * dt);
        if (ground && state.Height <= 0f)
        {
            state.Height = 0f;
            challengeVerticalSpeed = Mathf.Max(0f, challengeVerticalSpeed);
        }
        if (state.Height < -.35f)
        {
            state.Phase = 1;
            state.Since = now;
            challengeVelocity = Vector2.zero;
            challengeHeld = 0;
            dodging = false;
        }
        if (p.x >= ChallengeLayout.BridgeCheckpoint.x - 1f && ground && state.Height < .4f)
            state.Chapter = 1;
        if (state.Chapter > 0 && ChallengeFenceOpen && Vector2.Distance(p, ChallengeLayout.Finish) < 1.4f && ground && state.Height < .4f)
            state.Complete = true;
        body.MovePosition(point);
        challengePose.Value = state;
        return true;
    }

    private void StepChallengeArt()
    {
        if (foxAnimator?.Artwork == null || !IsInChallenge) return;
        var state = challengePose.Value;
        challengeVisualHeight = Mathf.MoveTowards(challengeVisualHeight, state.Height, Time.deltaTime * 10f);
        Vector3 worldOffset = Vector3.back * challengeVisualHeight;
        // Keep the painted foot depth in front of the floor without changing the sprite's screen position.
        if (Camera.main is Camera camera)
        {
            float footDepth = activeForm?.Combat?.workshopWhitebox == true ? WorkshopAtlas.WhiteboxFootDepth : FormAtlas.FoxFootDepth;
            float clearance = footDepth / Mathf.Max(.2f, Mathf.Abs(camera.transform.forward.z)) + .025f;
            worldOffset -= camera.transform.forward * clearance;
        }
        Vector3 offset = foxAnimator.Artwork.transform.parent.InverseTransformVector(worldOffset);
        foxAnimator.SetElevationOffset(offset);
        foxAnimator.Artwork.enabled = state.Phase == 0 || state.Phase == 1 && state.Height > -2.7f;
        bool small = ChallengeMechanismActive(ChallengeMechanism.Shrink);
        ChallengeStage.Active?.PresentPlayer(this, small);
    }

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
    private void ChallengeMechanismFxRpc(byte mechanism, Vector2 from, Vector2 to, float duration)
    {
        if (mechanism == (byte)ChallengeMechanism.Fireball)
            ChallengeStage.Active?.ShowFireball(from, to, ChallengeElevation + .7f, duration);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    internal void SelectChallengeRoleRpc(FixedString128Bytes id)
    {
        if (!IsInChallenge || challengeGenerating && !ChallengeArtPending || challengePose.Value.Phase != 0) return;
        for (int i = 0; i < challengeRoles.Count; i++)
        {
            ChallengeRole role = challengeRoles[i];
            if (!role.Id.Equals(id)) continue;
            if (id.Length == 0) { serverForm = null; formId.Value = default; }
            else if (!challengeImages.TryGetValue(id.ToString(), out byte[] png) || !InstallForm(png, id)) return;
            challengeBlueprint.Value = role.Design;
            challengeHeld = 0;
            return;
        }
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    internal void ApplyChallengeDesignRpc(FixedString4096Bytes json)
    {
        if (!IsInChallenge || challengeGenerating && !ChallengeArtPending || challengePose.Value.Phase != 0) return;
        ChallengeDesign design = ChallengeDesign.Read(json.ToString());
        if (design == null) return;
        byte[] png = WorkshopAtlas.Make(new WorkshopDesign { name = design.name, appearance = design.appearance,
            appearanceOnly = true, move = design.speed / 4.5f });
        var id = new FixedString128Bytes(FormAtlas.Hash(png));
        if (InstallForm(png, id)) RememberChallengeRole(png, design);
    }

    private void RememberChallengeRole(byte[] png, ChallengeDesign design)
    {
        var role = new ChallengeRole { Id = new FixedString128Bytes(FormAtlas.Hash(png)),
            Design = new FixedString4096Bytes(JsonUtility.ToJson(design)) };
        challengeImages[role.Id.ToString()] = png;
        bool found = false;
        for (int i = 0; i < challengeRoles.Count; i++)
            if (challengeRoles[i].Id.Equals(role.Id)) { challengeRoles[i] = role; found = true; break; }
        if (!found && challengeRoles.Count < 32) challengeRoles.Add(role);
        challengeBlueprint.Value = role.Design;
        challengeHeld = 0;
    }
}
