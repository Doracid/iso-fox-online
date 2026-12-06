using System;
using Unity.Netcode;
using Unity.Collections;
using System.Collections;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

internal struct SkillCooldown : INetworkSerializable, IEquatable<SkillCooldown>
{
    public double StartedAt;
    public float Duration;

    public float Progress(double now) => Duration <= 0f ? 1f : Mathf.Clamp01((float)((now - StartedAt) / Duration));

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref StartedAt);
        serializer.SerializeValue(ref Duration);
    }

    public bool Equals(SkillCooldown other) => StartedAt == other.StartedAt && Duration == other.Duration;
}

public sealed partial class NetworkFox
{
    private readonly NetworkVariable<TrialTargetState> trialTarget = new();
    private readonly NetworkVariable<TrialTargetState> formTarget = new();
    private readonly NetworkVariable<TrialTargetState> formMovingTarget = new();
    private readonly NetworkVariable<SkillCooldown> meleeCooldown = new(readPerm: NetworkVariableReadPermission.Owner);
    private readonly NetworkVariable<SkillCooldown> rangedCooldown = new(readPerm: NetworkVariableReadPermission.Owner);
    private double nextAttackAt, nextMeleeAt, nextRangedAt;
    private double nextHeldBurstRequest;
    private object activeRangedBurst;
    private double chargeStartedAt, parryUntil;
    private uint parryEpoch;
    private FixedString128Bytes chargeForm, parryForm;
    private bool holdingCharge, parried;
    private double legacyChargePressedAt;
    private uint chargeVisual;
    private double trialHitStopUntil;
    private DashAttackProtection dashAttackProtection;

    private sealed class DashAttackProtection
    {
        internal readonly FormCombatWorld World;
        internal readonly FormAtlas Form;
        internal readonly uint Epoch;
        internal double Until = double.PositiveInfinity;

        internal DashAttackProtection(FormCombatWorld world, FormAtlas form, uint epoch)
        {
            World = world;
            Form = form;
            Epoch = epoch;
        }
    }

    private bool DashAttackInvulnerable => dashAttackProtection is { } protection
        && Time.unscaledTimeAsDouble < protection.Until && isActiveAndEnabled && IsSpawned
        && protection.Epoch == combatEpoch && protection.Form == activeForm
        && MayFight && protection.World == FormWorld;
    private bool nextSlashIsRed;
    private Camera trialAimCamera;
    private RangeGuideRenderer.LocalAimPreview localAimPreview;
    private static RangeGuideRenderer.AimPreviewMode? localAimMode;
    private GameObject bombPassCanvas, bombPassCard;
    private Image bombPassBorder;
    private RectTransform bombPassRect;

    private bool CarriesTrialState => !IsAiPlayer && OwnerClientId == Unity.Netcode.NetworkManager.ServerClientId;
    internal Vector2 TrialPosition => IsServer ? body.position : (Vector2)transform.position;
    internal FormCombat EquippedCombat => formId.Value.Length == 0 ? FormCombat.OriginalFox
        : animateDownloadedForm ? null : activeForm?.Combat ?? (IsAiPlayer ? FormCombat.OriginalFox : null);
    internal SkillCooldown GetSkillCooldown(bool ranged) => (ranged ? rangedCooldown : meleeCooldown).Value;
    internal bool UsesLegacyTrialAttacks => IsInTrialZone && activeForm != null && activeForm.Combat == null;
    private TrialCombatArena CurrentCombatArena => IsInSurvivalTrial
        ? (IsRisingToTrial ? null : TrialCombatArena.FormArena)
        : IsInTrialZone ? TrialCombatArena.Active : null;
    internal TrialCombatArena CombatArena => CurrentCombatArena;
    internal FoxAnimator CombatAnimator => foxAnimator;
    internal byte CombatFacing(Vector2 direction) => (byte)foxAnimator.AttackFacing(direction);
    private FormCombatWorld FormWorld => InMatchArena ? MatchArena.Active?.CombatWorld : CurrentCombatArena?.CombatWorld;
    private float FormMovement =>
        (FormWorld?.Movement(CombatId, InMatchArena ? ArenaTeam : 1, TrialPosition, ArenaMap.PlayerRadius) ?? 1f) * ArenaMoveMultiplier;
    private bool FormDodgeBlocked => FormWorld?.DodgeBlocked(CombatId) == true;

    private void OpenTrialCombat()
    {
        ResetAttackCooldowns();
        dashAttackProtection = null;
        chargeStartedAt = parryUntil = 0d;
        holdingCharge = false;
        nextSlashIsRed = false;
        if (!CarriesTrialState)
            return;

        if (IsServer)
        {
            TrialCombatArena.Active?.AttachHost(this);
            TrialCombatArena.FormArena?.AttachHost(this);
        }
        if (IsClient)
        {
            trialTarget.OnValueChanged += OnTrialTargetChanged;
            TrialCombatArena.Active?.ShowTarget(trialTarget.Value, true);
            formTarget.OnValueChanged += OnFormTargetChanged;
            TrialCombatArena.FormArena?.ShowTarget(formTarget.Value, true);
            formMovingTarget.OnValueChanged += OnFormMovingTargetChanged;
            TrialCombatArena.FormArena?.ShowTarget(formMovingTarget.Value, true, moving: true);
        }
    }

    private void CloseTrialCombat()
    {
        dashAttackProtection = null;
        localAimPreview?.Dispose();
        localAimPreview = null;
        if (bombPassCanvas != null)
        {
            Destroy(bombPassCanvas);
            bombPassCanvas = null;
            bombPassCard = null;
            bombPassBorder = null;
            bombPassRect = null;
        }
        if (!CarriesTrialState)
            return;

        trialTarget.OnValueChanged -= OnTrialTargetChanged;
        formTarget.OnValueChanged -= OnFormTargetChanged;
        formMovingTarget.OnValueChanged -= OnFormMovingTargetChanged;
        TrialCombatArena.Active?.ClearRoom();
        TrialCombatArena.FormArena?.ClearRoom();
    }

    private void OnTrialTargetChanged(TrialTargetState previous, TrialTargetState next)
        => TrialCombatArena.Active?.ShowTarget(next, false);

    private void OnFormTargetChanged(TrialTargetState previous, TrialTargetState next)
        => TrialCombatArena.FormArena?.ShowTarget(next, false);

    private void OnFormMovingTargetChanged(TrialTargetState previous, TrialTargetState next)
        => TrialCombatArena.FormArena?.ShowTarget(next, false, moving: true);

    internal void PublishTrialTarget(TrialTargetState next, bool formArena, bool moving)
    {
        var target = moving ? formMovingTarget : formArena ? formTarget : trialTarget;
        if (!target.Value.Equals(next))
            target.Value = next;
    }

    private void UpdateTrialInput()
    {
        if (IsInChallenge)
        {
            UpdateBombPassPrompt(false);
            if (Application.isFocused && !chatEditing && !NicknameInputActive && !FormPanelOpen
                && !GameAudio.SettingsOpen && !IsTypingText() && ChallengeState.Phase == 0)
                UpdateLocalAimPreview();
            else localAimPreview?.Hide();
            return;
        }
        if (!Application.isFocused || chatEditing || NicknameInputActive || FormPanelOpen || GameAudio.SettingsOpen || !MayFight)
        {
            localAimPreview?.Hide();
            UpdateBombPassPrompt(false);
            CancelWorkshopInput();
            if (holdingCharge)
            {
                holdingCharge = false;
                ChargeInputRpc(false, formId.Value);
            }
            return;
        }

        bool hasBomb = HasLocalBomb();
        UpdateBombPassPrompt(hasBomb);
        bool spaceConsumedByBomb = false;
        if (hasBomb && Input.GetKeyDown(KeyCode.Space) && !IsTypingText())
        {
            spaceConsumedByBomb = true;
            PassBombRpc();
        }
        UpdateLocalAimPreview(allowSpaceToggle: !spaceConsumedByBomb);
        if (EquippedCombat?.WorkshopSkills is FormAttack[] skills)
        {
            UpdateWorkshopInput(skills);
            return;
        }
        bool slash = Input.GetMouseButtonDown(0);
        bool burst = EquippedCombat?.ranged.HasBurst == true;
        double now = Time.unscaledTimeAsDouble;
        bool shoot = Input.GetMouseButtonDown(1) || (burst && Input.GetMouseButton(1)
            && now >= nextHeldBurstRequest && GetSkillCooldown(true).Progress(ArenaTime) >= 1f);
        bool charged = EquippedCombat?.melee.ActionVisual == FormVisual.charge;
        if (holdingCharge && !charged)
        {
            holdingCharge = false;
            ChargeInputRpc(false, formId.Value);
        }
        bool blockedPointer = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
        if (charged && slash && CanStartButtonCharge(0) && !blockedPointer)
        {
            holdingCharge = true;
            legacyChargePressedAt = now;
            ChargeInputRpc(true, formId.Value);
        }
        bool released = holdingCharge && Input.GetMouseButtonUp(0);
        if (released)
            holdingCharge = false;
        if (charged)
            slash = released;
        shoot &= !holdingCharge && !released;
        bool legacy = UsesLegacyTrialAttacks;
        if (!legacy)
        {
            slash &= EquippedCombat?.melee.enabled == true;
            shoot &= EquippedCombat?.ranged.enabled == true;
        }
        if ((!slash && !shoot) || blockedPointer)
        {
            if (released)
                ChargeInputRpc(false, formId.Value);
            return;
        }

        if (trialAimCamera == null)
            trialAimCamera = Camera.main;
        if (trialAimCamera == null)
            return;

        Ray pointer = trialAimCamera.ScreenPointToRay(Input.mousePosition);
        bool groundAim = !slash && EquippedCombat?.ranged.fieldAtAim == true;
        Vector3 aimPlanePoint = groundAim ? Vector3.zero : new Vector3(0f, 0f, -.34f);
        if (!new Plane(Vector3.forward, aimPlanePoint).Raycast(pointer, out float distance))
            return;

        Vector2 aim = pointer.GetPoint(distance);
        if (!legacy)
        {
            if (!slash && burst)
                nextHeldBurstRequest = now + .06d;
            FormAttackRpc(!slash, aim, formId.Value);
            return;
        }
        Vector2 direction = aim - (Vector2)transform.position;
        if (direction.sqrMagnitude < 0.01f)
            direction = PlayerMovement.ToPlaneDirection(Decode((byte)(pose.Value & 15)));
        if (slash)
            TrialAttackRpc(false, direction.normalized);
        if (shoot)
            TrialAttackRpc(true, direction.normalized);
    }

    private bool HasLocalBomb()
        => InMatchArena ? MatchArena.Active?.HasLocalBomb(this) == true : CurrentCombatArena?.HasLocalBomb(this) == true;

    private bool CanLocalPassBomb()
        => InMatchArena ? MatchArena.Active?.CanLocalPassBomb(this) == true : CurrentCombatArena?.CanLocalPassBomb(this) == true;

    private void UpdateBombPassPrompt(bool visible)
    {
        if (!IsLocalHuman) return;
        if (!visible)
        {
            if (bombPassCard != null && bombPassCard.activeSelf)
                bombPassCard.SetActive(false);
            return;
        }
        if (bombPassCanvas == null)
        {
            bombPassCanvas = new GameObject("炸弹传递提示层");
            var canvas = bombPassCanvas.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 160;
            var scaler = bombPassCanvas.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1280f, 720f);
            scaler.matchWidthOrHeight = .5f;

            bombPassCard = new GameObject("炸弹传递提示条");
            bombPassCard.transform.SetParent(bombPassCanvas.transform, false);
            bombPassRect = bombPassCard.AddComponent<RectTransform>();
            bombPassRect.anchorMin = bombPassRect.anchorMax = new Vector2(.5f, 0f);
            bombPassRect.pivot = new Vector2(.5f, 0f);
            bombPassRect.anchoredPosition = new Vector2(0f, 92f);
            bombPassRect.sizeDelta = new Vector2(238f, 38f);
            bombPassBorder = bombPassCard.AddComponent<Image>();
            bombPassBorder.color = new Color(.98f, .38f, .20f, .98f);
            bombPassBorder.raycastTarget = false;

            var inner = new GameObject("底板");
            inner.transform.SetParent(bombPassCard.transform, false);
            var innerRect = inner.AddComponent<RectTransform>();
            innerRect.anchorMin = Vector2.zero;
            innerRect.anchorMax = Vector2.one;
            innerRect.offsetMin = new Vector2(2f, 2f);
            innerRect.offsetMax = new Vector2(-2f, -2f);
            var bg = inner.AddComponent<Image>();
            bg.color = new Color(.07f, .10f, .17f, .94f);
            bg.raycastTarget = false;

            var labelObj = new GameObject("文案");
            labelObj.transform.SetParent(inner.transform, false);
            var labelRect = labelObj.AddComponent<RectTransform>();
            labelRect.anchorMin = Vector2.zero;
            labelRect.anchorMax = Vector2.one;
            labelRect.offsetMin = labelRect.offsetMax = Vector2.zero;
            var text = labelObj.AddComponent<Text>();
            text.font = FindAnyObjectByType<HudLanguage>()?.ChineseFont
                ?? Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.text = "按SPACE传递炸弹！";
            text.fontSize = 18;
            text.fontStyle = FontStyle.Bold;
            text.alignment = TextAnchor.MiddleCenter;
            text.color = new Color(1f, .91f, .64f, 1f);
            text.raycastTarget = false;
        }
        if (!bombPassCard.activeSelf) bombPassCard.SetActive(true);
        float pulse = (Mathf.Sin(Time.unscaledTime * 10f) + 1f) * .5f;
        bombPassBorder.color = Color.Lerp(new Color(.96f, .30f, .18f, .96f), new Color(1f, .82f, .36f, 1f), pulse);
        float s = Mathf.Lerp(1f, 1.045f, pulse);
        bombPassRect.localScale = new Vector3(s, s, 1f);
    }

    private void UpdateLocalAimPreview(bool allowSpaceToggle = true)
    {
        if (!IsLocalHuman)
            return;
        if (!FormWorkshop.UtilitySpaceGuideDone)
        {
            if (allowSpaceToggle && Input.GetKeyDown(KeyCode.Space) && !IsTypingText()
                && workshop?.UtilitySpaceGuideActive == true)
            {
                FormWorkshop.CompleteUtilitySpaceGuide();
                localAimMode = RangeGuideRenderer.AimPreviewMode.FullWithRange;
                PlayerPrefs.SetInt("LocalAimPreviewMode", (int)localAimMode.Value);
                PlayerPrefs.Save();
            }
            else
            {
                localAimMode = RangeGuideRenderer.AimPreviewMode.Off;
                localAimPreview?.Hide();
                return;
            }
        }
        else
        {
            localAimMode ??= LoadAimPreviewMode();
            if (allowSpaceToggle && Input.GetKeyDown(KeyCode.Space) && !IsTypingText())
            {
                bool rangeOnlyCharacter = SelectLocalAimSkill(out _) == null && TryFindCircleAoeSkill(out _, out _);
                if (rangeOnlyCharacter)
                    localAimMode = localAimMode.Value == RangeGuideRenderer.AimPreviewMode.FullWithRange
                        ? RangeGuideRenderer.AimPreviewMode.Off
                        : RangeGuideRenderer.AimPreviewMode.FullWithRange;
                else
                    localAimMode = (RangeGuideRenderer.AimPreviewMode)(((int)localAimMode.Value + 1) % 3);
                PlayerPrefs.SetInt("LocalAimPreviewMode", (int)localAimMode.Value);
            }
        }

        RangeGuideRenderer.AimPreviewMode mode = localAimMode.Value;
        if (mode == RangeGuideRenderer.AimPreviewMode.Off
            || (EventSystem.current != null && EventSystem.current.IsPointerOverGameObject()))
        {
            localAimPreview?.Hide();
            return;
        }
        bool showRangeRing = mode == RangeGuideRenderer.AimPreviewMode.FullWithRange;
        FormAttack previewSkill = SelectLocalAimSkill(out float readyProgress);
        if (previewSkill == null)
        {
            if (showRangeRing && TryFindCircleAoeSkill(out float circleReach, out float circleCd))
            {
                localAimPreview ??= new RangeGuideRenderer.LocalAimPreview();
                localAimPreview.ShowRangeOnly(TrialPosition, circleReach, circleCd);
                return;
            }
            localAimPreview?.Hide();
            return;
        }
        trialAimCamera ??= Camera.main;
        if (trialAimCamera == null)
        {
            localAimPreview?.Hide();
            return;
        }
        Ray pointer = trialAimCamera.ScreenPointToRay(Input.mousePosition);
        bool groundPlane = previewSkill.fieldAtAim && EquippedCombat?.WorkshopSkills == null;
        if (!new Plane(Vector3.forward, groundPlane ? Vector3.zero : new Vector3(0f, 0f, -.34f)).Raycast(pointer, out float hitDist))
        {
            localAimPreview?.Hide();
            return;
        }
        Vector2 aim = pointer.GetPoint(hitDist);
        Vector2 origin = TrialPosition;
        Vector2 offset = aim - origin;
        float aimDist = offset.magnitude;
        Vector2 dir = aimDist > .001f ? offset / aimDist : PlayerMovement.ToPlaneDirection(Decode((byte)(pose.Value & 15)));

        localAimPreview ??= new RangeGuideRenderer.LocalAimPreview();
        if (TryGetReleaseSelfBlink(previewSkill, out float blinkDist, out bool reverseBlink)
            && (previewSkill.flight == null || previewSkill.fieldOnly))
        {
            Vector2 blinkDir = reverseBlink ? -dir : dir;
            float actualDist = PredictSelfBlinkDistance(origin, blinkDir, blinkDist, out bool blocked);
            int postShape = -1;
            float postReach = 0f, postAngle = 90f, postHalfW = .2f;
            if (previewSkill.fieldOnly && !previewSkill.fieldAtAim)
            {
                postShape = 1;
                postReach = PreviewFieldRadius(previewSkill, "release");
            }
            else if (!previewSkill.fieldOnly && !previewSkill.WorkshopUtility && previewSkill.flight == null)
            {
                postShape = previewSkill.shape == "circle" ? 1 : previewSkill.shape == "thrust" ? 2 : 0;
                postReach = previewSkill.reach;
                postAngle = previewSkill.angle;
                postHalfW = previewSkill.radius;
            }
            bool secIsArea = false;
            float secondaryRange = showRangeRing
                ? FindSecondaryRange(previewSkill, blinkDist, primaryIsArea: false, out secIsArea)
                : 0f;
            localAimPreview.ShowSelfBlink(origin, blinkDir, dir, blinkDist, actualDist, blocked, readyProgress,
                showRangeRing, postShape, postReach, postAngle, postHalfW, secondaryRange, secIsArea);
            return;
        }
        if (previewSkill.fieldOnly)
        {
            float areaRadius = PreviewFieldRadius(previewSkill, "release");
            float primaryRange = previewSkill.fieldAtAim ? previewSkill.distance : areaRadius;
            bool secIsArea = false;
            float secondaryRange = showRangeRing
                ? FindSecondaryRange(previewSkill, primaryRange, primaryIsArea: true, out secIsArea)
                : 0f;

            if (previewSkill.fieldAtAim)
            {
                bool outOfRange = aimDist > previewSkill.distance + .05f;
                float clamped = Mathf.Min(previewSkill.distance, aimDist);
                Vector2 landing = ClampAimToPlayfield(origin, dir, clamped);
                localAimPreview.ShowGroundArea(origin, landing, previewSkill.distance, areaRadius, atAim: true,
                    cooldownProgress: readyProgress, outOfRange: outOfRange, showRangeRing: showRangeRing,
                    secondaryRange: secondaryRange, secondaryIsArea: secIsArea);
            }
            else
                localAimPreview.ShowGroundArea(origin, origin, 0f, areaRadius, atAim: false,
                    cooldownProgress: readyProgress, outOfRange: false, showRangeRing: showRangeRing,
                    secondaryRange: secondaryRange, secondaryIsArea: secIsArea);
            return;
        }

        float rawMaxRange = previewSkill.limitedRange ? previewSkill.distance : 14f;
        float maxRange = InMatchArena ? ArenaMap.Travel(origin, dir, rawMaxRange, previewSkill.radius) : rawMaxRange;
        bool secondaryArea = false;
        float secRange = showRangeRing
            ? FindSecondaryRange(previewSkill, rawMaxRange, primaryIsArea: false, out secondaryArea)
            : 0f;

        bool shotOutOfRange = aimDist > rawMaxRange + .05f;
        float shotDist = Mathf.Min(maxRange, aimDist);
        if (previewSkill.aimedImpact)
        {
            Vector2 spot = origin + dir * shotDist;
            float impactRadius = PreviewFieldRadius(previewSkill, "impact");
            localAimPreview.ShowProjectile(origin, dir, shotDist, previewSkill.radius,
                spot, impactRadius > 0f ? impactRadius : previewSkill.radius, readyProgress,
                showRangeRing: showRangeRing, attackRangeRadius: rawMaxRange, outOfRange: shotOutOfRange,
                secondaryRange: secRange, secondaryIsArea: secondaryArea);
        }
        else
            localAimPreview.ShowProjectile(origin, dir, shotDist, previewSkill.radius, null, 0f, readyProgress,
                showRangeRing: showRangeRing, attackRangeRadius: rawMaxRange, outOfRange: shotOutOfRange,
                secondaryRange: secRange, secondaryIsArea: secondaryArea, isEndpoint: aimDist >= maxRange - .05f);
    }

    private static RangeGuideRenderer.AimPreviewMode LoadAimPreviewMode()
    {
        if (!FormWorkshop.UtilitySpaceGuideDone)
            return RangeGuideRenderer.AimPreviewMode.Off;
        if (PlayerPrefs.HasKey("LocalAimPreviewMode"))
            return (RangeGuideRenderer.AimPreviewMode)Mathf.Clamp(PlayerPrefs.GetInt("LocalAimPreviewMode", 0), 0, 2);
        return RangeGuideRenderer.AimPreviewMode.Off;
    }

    private bool IsTypingText()
    {
        if (NicknameInputActive) return true;
        var selected = EventSystem.current?.currentSelectedGameObject;
        if (selected == null) return false;
        var input = selected.GetComponent<InputField>();
        return input != null && input.isFocused;
    }

    internal bool HasAnyAimPreview()
        => SelectLocalAimSkill(out _) != null || TryFindCircleAoeSkill(out _, out _);

    private static float UtilityAreaRadius(FormAttack skill)
    {
        if (skill?.effects == null) return 0f;
        float best = 0f;
        foreach (FormMechanic e in skill.effects)
        {
            if (e == null) continue;
            if (e.Visual is FormVisual.heal or FormVisual.haste or FormVisual.power or FormVisual.quick)
                if (e.radius > best) best = e.radius;
        }
        return best;
    }

    private bool TryFindCircleAoeSkill(out float reach, out float readyProgress)
    {
        reach = 0f;
        readyProgress = 1f;
        var combat = EquippedCombat;
        if (combat == null) return false;
        if (combat.WorkshopSkills is FormAttack[] skills)
        {
            for (int i = 0; i < skills.Length; i++)
            {
                FormAttack s = skills[i];
                if (s == null || !s.enabled) continue;
                if (s.WorkshopUtility)
                {
                    float r = UtilityAreaRadius(s);
                    if (r > .25f)
                    {
                        reach = r;
                        readyProgress = Mathf.Clamp01(GetSkillCooldown(i >= 2).Progress(ArenaTime));
                        return true;
                    }
                    continue;
                }
                if (s.fieldOnly || s.flight != null || s.shape != "circle") continue;
                reach = s.reach;
                readyProgress = Mathf.Clamp01(GetSkillCooldown(i >= 2).Progress(ArenaTime));
                return reach > .25f;
            }
            return false;
        }
        if (combat.melee is FormAttack m && m.enabled && m.shape == "circle")
        {
            reach = m.reach;
            readyProgress = Mathf.Clamp01(GetSkillCooldown(false).Progress(ArenaTime));
            return reach > .25f;
        }
        return false;
    }

    private float FindSecondaryRange(FormAttack primary, float primaryRange, bool primaryIsArea, out bool secondaryIsArea)
    {
        secondaryIsArea = false;
        var combat = EquippedCombat;
        if (combat == null) return 0f;

        float bestRange = 0f;
        bool bestIsArea = false;
        bool bestOpposite = false;

        void Consider(FormAttack s)
        {
            if (s == null || !s.enabled || ReferenceEquals(s, primary)) return;
            float r;
            bool isArea;
            if (s.WorkshopUtility)
            {
                r = UtilityAreaRadius(s);
                isArea = true;
            }
            else if (s.fieldOnly)
            {
                r = s.fieldAtAim ? s.distance : PreviewFieldRadius(s, "release");
                isArea = true;
            }
            else if (s.flight != null)
            {
                r = s.limitedRange ? s.distance : 14f;
                isArea = false;
            }
            else if (s.shape == "circle")
            {
                r = s.reach;
                isArea = true;
            }
            else
                return;

            if (r <= .25f || Mathf.Abs(r - primaryRange) < .60f) return;
            bool opposite = isArea != primaryIsArea;
            if (bestRange <= 0f || (opposite && !bestOpposite) || (opposite == bestOpposite && r > bestRange))
            {
                bestRange = r;
                bestIsArea = isArea;
                bestOpposite = opposite;
            }
        }

        if (combat.WorkshopSkills is FormAttack[] skills)
        {
            for (int i = 0; i < skills.Length; i++)
                Consider(skills[i]);
        }
        else
        {
            Consider(combat.melee);
            Consider(combat.ranged);
        }

        secondaryIsArea = bestIsArea;
        return bestRange;
    }

    private FormAttack SelectLocalAimSkill(out float readyProgress)
    {
        readyProgress = 1f;
        var combat = EquippedCombat;
        if (combat == null) return null;
        if (combat.WorkshopSkills is FormAttack[] skills)
        {
            // If currently holding a button with an aim-previewable long-press skill (ranged/ground/self-blink), prioritize it immediately.
            for (int button = 0; button < 2; button++)
            {
                if (!workshopHeld[button]) continue;
                FormAttack heldLong = skills[button * 2 + 1];
                if (IsAimPreviewable(heldLong))
                {
                    readyProgress = Mathf.Clamp01(GetSkillCooldown(button == 1).Progress(ArenaTime));
                    return heldLong;
                }
            }
            int[] order = { 2, 0, 3, 1 };
            foreach (int slot in order)
            {
                FormAttack candidate = skills[slot];
                if (!IsAimPreviewable(candidate)) continue;
                readyProgress = Mathf.Clamp01(GetSkillCooldown(slot >= 2).Progress(ArenaTime));
                return candidate;
            }
            return null;
        }
        if (combat.ranged is FormAttack ranged && ranged.enabled && (ranged.fieldOnly || ranged.flight != null || !UsesLegacyTrialAttacks))
        {
            readyProgress = Mathf.Clamp01(GetSkillCooldown(true).Progress(ArenaTime));
            return ranged;
        }
        return null;
    }

    private static bool IsAimPreviewable(FormAttack skill)
        => skill != null && skill.enabled && (skill.fieldOnly || skill.flight != null || TryGetReleaseSelfBlink(skill, out _, out _));

    private static bool TryGetReleaseSelfBlink(FormAttack skill, out float distance, out bool reverse)
    {
        distance = 0f;
        reverse = false;
        if (skill?.effects == null) return false;
        foreach (FormMechanic e in skill.effects)
        {
            if (e == null || e.Visual != FormVisual.blink || e.target != "self" || e.trigger != "release")
                continue;
            distance = e.strength;
            reverse = e.moveDirection == 1;
            return distance > .05f;
        }
        return false;
    }

    private float PredictSelfBlinkDistance(Vector2 origin, Vector2 heading, float rawDistance, out bool blocked)
    {
        float playerR = InMatchArena ? ArenaMap.PlayerRadius : .35f;
        float ledge = rawDistance;
        if (InMatchArena)
        {
            ledge = ArenaMap.Travel(origin, heading, rawDistance, playerR);
        }
        else if (playerCollider != null && playerCollider.enabled)
        {
            RaycastHit2D[] hits = Physics2D.CircleCastAll(origin, Mathf.Max(.05f, playerR - .02f), heading, rawDistance + .025f);
            for (int i = 0; i < hits.Length; i++)
            {
                RaycastHit2D hit = hits[i];
                if (hit.collider == null || hit.collider == playerCollider || hit.collider.isTrigger)
                    continue;
                if (hit.collider.GetComponentInParent<NetworkFox>() != null)
                    continue;
                if (Vector2.Dot(hit.normal, heading) < -.01f)
                    ledge = Mathf.Min(ledge, Mathf.Max(0f, hit.distance - .025f));
            }
        }
        if (ledge < rawDistance)
            ledge = Mathf.Max(0f, ledge - .001f);

        // Clip against live players, arena monsters, and trial dummies just like FormCombatWorld.Move().
        foreach (NetworkFox other in FindObjectsByType<NetworkFox>())
        {
            if (other == null || other == this || !other.IsSpawned) continue;
            if (InMatchArena ? (!other.InMatchArena || !other.ArenaAlive) : other.InMatchArena) continue;
            Vector2 offset = other.TrialPosition - origin;
            if (Vector2.Dot(offset, heading) <= 0f) continue;
            if (FormCombatGeometry.TryBulletContact(offset, heading, ledge, playerR + playerR, out float hitDist))
                ledge = Mathf.Min(ledge, Mathf.Max(0f, hitDist - .015f));
        }

        if (InMatchArena && MatchArena.Active != null)
            ledge = MatchArena.Active.ClipBlinkAgainstMonsters(origin, heading, ledge, playerR);
        else
        {
            if (TrialCombatArena.Active != null)
                ledge = TrialCombatArena.Active.ClipBlinkAgainstTargets(origin, heading, ledge, playerR);
            if (TrialCombatArena.FormArena != null && TrialCombatArena.FormArena != TrialCombatArena.Active)
                ledge = TrialCombatArena.FormArena.ClipBlinkAgainstTargets(origin, heading, ledge, playerR);
        }

        Vector2 destination = origin + heading * ledge;
        blocked = ledge <= .025f || (InMatchArena && !ArenaMap.CanStand(destination, playerR));
        return blocked ? 0f : ledge;
    }

    private static float PreviewFieldRadius(FormAttack skill, string trigger)
    {
        float best = 0f;
        if (skill?.effects == null) return 1.4f;
        foreach (FormMechanic e in skill.effects)
        {
            if (e == null || !e.IsField) continue;
            if (trigger != null && e.trigger != trigger) continue;
            float r = e.Visual == FormVisual.wave ? FormField.WaveOuterRadius(e.radius) : e.radius;
            if (r > best) best = r;
        }
        return best > 0f ? best : (trigger == "release" ? 1.4f : 0f);
    }

    private Vector2 ClampAimToPlayfield(Vector2 origin, Vector2 direction, float distance)
    {
        if (InMatchArena)
        {
            Rect field = ArenaMap.Field;
            if (Mathf.Abs(direction.x) > .00001f)
                distance = Mathf.Min(distance, ((direction.x > 0 ? field.xMax : field.xMin) - origin.x) / direction.x);
            if (Mathf.Abs(direction.y) > .00001f)
                distance = Mathf.Min(distance, ((direction.y > 0 ? field.yMax : field.yMin) - origin.y) / direction.y);
            distance = Mathf.Max(0f, distance);
        }
        return origin + direction * distance;
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void PassBombRpc()
    {
        if (!MayFight) return;
        FormWorld?.TryPassBomb(CombatId, out _);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void FormAttackRpc(bool ranged, Vector2 aim, FixedString128Bytes id)
    {
        var combat = EquippedCombat;
        if (combat?.WorkshopSkills != null) return;
        FormAttack skill = ranged ? combat?.ranged : combat?.melee;
        Vector2 delta = aim - TrialPosition;
        double now = Time.unscaledTimeAsDouble;
        if (!MayFight || id != formId.Value || skill?.enabled != true || (!InMatchArena && CurrentCombatArena == null)
            || !(delta.sqrMagnitude < 100000f))
            return;
        float charge = 1f;
        if (skill.ActionVisual == FormVisual.charge)
        {
            if (chargeStartedAt <= 0d || chargeForm != id)
                return;
            charge = skill.ChargePower((float)(now - chargeStartedAt));
            StopFormCharge();
        }
        float timing = ArenaAttackTimeScale;
        if (!ConsumeFormCycle(now, skill, ranged, timing))
            return;
        Vector2 direction = delta.sqrMagnitude > .0001f ? delta.normalized : PlayerMovement.ToPlaneDirection(Decode((byte)(pose.Value & 15)));
        byte facing = (byte)foxAnimator.AttackFacing(direction);
        FormMotionRpc(id, ranged, facing, direction, NetworkManager.ServerTime.Time, timing);
        if (skill.Modern)
        {
            if (skill.ActionVisual == FormVisual.parry)
            {
                parried = false;
                parryUntil = now + skill.windup * timing;
                parryEpoch = combatEpoch;
                parryForm = id;
                FormWorld?.Flash(this, skill, false, FormVisual.parry, TrialPosition,
                    duration: skill.windup * timing, target: CombatId);
            }
            if (skill.ActionVisual == FormVisual.delayed)
                FormWorld?.Flash(this, skill, false, FormVisual.delayed, DelayedPoint(skill, aim, direction),
                    skill.shape == "circle" ? skill.reach : .38f, skill.windup * timing);
            StartCoroutine(ReleaseModernAttack(skill, ranged, aim, direction, facing, now, charge, timing));
        }
        else
            StartCoroutine(ReleaseFormAttack(skill, ranged, aim, direction, facing, now, timing));
    }

    private IEnumerator ReleaseFormAttack(FormAttack skill, bool ranged, Vector2 aim,
        Vector2 direction, byte facing, double started, float timing)
    {
        FormAtlas source = activeForm;
        uint epoch = combatEpoch;
        bool inMatch = InMatchArena;
        float meleeReach = ranged ? 0f
            : skill.MeleePlacement(FoxAnimator.ProjectAttackDirection(direction, foxAnimator.ArtRotation)).HitReach;
        bool began = false;
        double release = started + skill.windup * timing;
        float active = skill.active * timing;
        TrialCombatArena arena = null;
        while (IsSpawned && activeForm == source && epoch == combatEpoch && MayFight)
        {
            double now = Time.unscaledTimeAsDouble;
            if (now >= release)
            {
                bool foxClaw = skill == FormCombat.OriginalFox.melee;
                Vector2 origin = foxClaw ? TrialPosition : foxAnimator.AttackOrigin(skill, facing);
                if (inMatch)
                {
                    var match = MatchArena.Active;
                    if (match == null)
                        yield break;
                    if (ranged)
                    {
                        Vector2 delta = aim - origin;
                        match.Fire(this, skill, facing, origin, delta.sqrMagnitude > .001f ? delta.normalized : direction);
                        yield break;
                    }
                    if (!began)
                        ArenaAttackEffectRpc(formId.Value, false, facing, 0, origin, direction, active);
                    if (match.Melee(this, skill, origin, direction, meleeReach) || now >= release + active)
                        yield break;
                    began = true;
                    yield return null;
                    continue;
                }
                if (!began)
                {
                    // Route damage and visuals to the arena where the attack actually releases.
                    arena = CurrentCombatArena;
                    if (arena == null)
                        yield break;
                    if (ranged)
                    {
                        Vector2 delta = aim - origin;
                        arena.FireFormShot(this, origin, delta.sqrMagnitude > .001f ? delta.normalized : direction, skill, facing);
                        yield break;
                    }
                    FormEffectRpc(formId.Value, false, facing, 0, origin, direction, active, arena.IsFormArena);
                    began = true;
                }
                if (arena.StrikeFormMelee(this, origin, direction, skill, meleeReach) || now >= release + active)
                    yield break;
            }
            yield return null;
        }
    }

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
    private void FormMotionRpc(FixedString128Bytes id, bool ranged, byte facing, Vector2 direction, double start, float timing)
    {
        if (id != formId.Value)
            return;
        var combat = EquippedCombat;
        var skill = ranged ? combat?.ranged : combat?.melee;
        if (skill?.enabled == true && (skill.damage > 0 || ranged)) GameAudio.Attack(ranged, skill.damage, transform.position, CombatId);
        if (skill?.enabled == true)
            foxAnimator.PlayAttack(skill, facing, direction, Mathf.Max(0f, (float)(NetworkManager.ServerTime.Time - start)), timing);
    }

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
    internal void FormEffectRpc(FixedString128Bytes id, bool ranged, byte facing, uint shotId, Vector2 origin,
        Vector2 direction, float duration, bool formArena)
    {
        if (id != formId.Value || facing >= FormAtlas.Directions)
            return;
        var combat = EquippedCombat;
        var skill = ranged ? combat?.ranged : combat?.melee;
        var arena = formArena ? TrialCombatArena.FormArena : TrialCombatArena.Active;
        if (skill == FormCombat.OriginalFox.melee)
        {
            float reach = skill.MeleePlacement(FoxAnimator.ProjectAttackDirection(direction, foxAnimator.ArtRotation)).EffectReach;
            arena?.ShowFoxClaw(foxAnimator, direction, reach, skill.angle);
        }
        else if (skill?.enabled == true)
            arena?.ShowFormEffect(skill, ranged, facing, shotId, origin, direction, duration, foxAnimator);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void TrialAttackRpc(bool ranged, Vector2 direction)
    {
        float magnitude = direction.sqrMagnitude;
        if (UsesLegacyTrialAttacks && magnitude > 0.8f && magnitude < 1.2f)
            TrialCombatArena.Active?.Attack(this, ranged, direction.normalized);
    }

    private bool ConsumeFormCycle(double now, FormAttack skill, bool ranged, float timing, bool workshop = false)
    {
        if (activeRangedBurst != null)
            return false;
        if (!skill.Modern)
            return ConsumeAttackCycle(now, skill.Cycle * timing, ranged);
        if (now < nextAttackAt || now < (ranged ? nextRangedAt : nextMeleeAt) || now < trialHitStopUntil)
            return false;
        nextAttackAt = now + skill.SharedLock * timing;
        if (ranged)
            nextRangedAt = now + skill.SlotLock(!workshop) * timing;
        else
            nextMeleeAt = now + skill.SlotLock(false) * timing;
        PublishSkillCooldown(ranged, now);
        return true;
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void ChargeInputRpc(bool start, FixedString128Bytes id)
    {
        StopFormCharge();
        var skill = EquippedCombat?.melee;
        double now = Time.unscaledTimeAsDouble;
        if (!start || !MayFight || id != formId.Value || skill?.ActionVisual != FormVisual.charge
            || now < nextAttackAt || now < nextMeleeAt)
            return;
        chargeStartedAt = now;
        chargeForm = id;
        chargeVisual = FormWorld?.Flash(this, skill, false, FormVisual.charge, TrialPosition,
            duration: FormAttack.FullChargeTime * 6f, target: CombatId) ?? 0;
    }

    private void StopFormCharge()
    {
        if (chargeVisual != 0)
            FormWorld?.CancelVisual(chargeVisual);
        chargeVisual = 0;
        chargeStartedAt = 0d;
    }

    internal bool TryFormParry()
    {
        if (Time.unscaledTimeAsDouble >= parryUntil || parryEpoch != combatEpoch || parryForm != formId.Value)
            return false;
        parryUntil = 0d;
        parried = true;
        FormWorld?.Flash(this, EquippedCombat?.melee, false, FormVisual.parry, TrialPosition,
            duration: .24f, target: CombatId);
        return true;
    }

    private Vector2 DelayedPoint(FormAttack skill, Vector2 aim, Vector2 direction)
    {
        float distance = Mathf.Min(Vector2.Distance(aim, TrialPosition), skill.reach);
        if (InMatchArena)
            distance = ArenaMap.Travel(TrialPosition, direction, distance, .02f);
        return TrialPosition + direction * distance;
    }

    private IEnumerator ReleaseModernAttack(FormAttack skill, bool ranged, Vector2 aim,
        Vector2 direction, byte facing, double started, float charge, float timing, int workshopSlot = -1)
    {
        FormAtlas source = activeForm;
        FormCombatWorld world = FormWorld;
        uint epoch = combatEpoch;
        if (world == null)
            yield break;
        bool workshop = workshopSlot >= 0;
        var cast = workshop ? new FormCombatWorld.Cast() : null;
        FormVisual action = skill.ActionVisual;
        Vector2 delayed = action == FormVisual.delayed ? DelayedPoint(skill, aim, direction) : default;
        bool Valid() => IsSpawned && activeForm == source && epoch == combatEpoch && MayFight && FormWorld == world;
        double fireAt = started + skill.windup * timing;
        float active = skill.active * timing;
        // Put a ground slam's travel inside its windup so the release pose plays at contact.
        double moveAt = skill.GroundedMelee && action == FormVisual.dash
            ? System.Math.Max(started, fireAt - FormAttack.DashLock * timing) : fireAt;
        while (Valid() && Time.unscaledTimeAsDouble < moveAt)
            yield return null;
        if (!Valid())
            yield break;

        bool dashAttack = !ranged && action == FormVisual.dash;
        DashAttackProtection protection = null;
        double activeAt;
        try
        {
            if (dashAttack && FormMovement > 0f)
            {
                Vector2 from = TrialPosition;
                float travel = MotionDistance(direction, skill.DashDistance);
                world.Flash(this, skill, false, action, from + direction * travel * .5f, duration: .18f * timing);
                if (travel > .025f)
                {
                    protection = dashAttackProtection = new DashAttackProtection(world, source, epoch);
                    BeginMotion(from, from + direction * travel, FormAttack.DashMovementTime * timing, false, immediate: true);
                    // Keep the protection through the physics step that resolves the final movement.
                    while (Valid() && motionDuration > 0f)
                        yield return null;
                }
            }
            while (Valid() && Time.unscaledTimeAsDouble < fireAt)
                yield return null;
            if (!Valid())
                yield break;

            activeAt = Time.unscaledTimeAsDouble;
            if (dashAttack)
            {
                protection ??= dashAttackProtection = new DashAttackProtection(world, source, epoch);
                protection.Until = activeAt + active;
            }
        }
        finally
        {
            if (protection != null && ReferenceEquals(dashAttackProtection, protection)
                && double.IsPositiveInfinity(protection.Until))
                dashAttackProtection = null;
        }

        if (ranged && world.TryReleaseField(this, skill, aim, direction, cast))
            yield break;

        Vector2 origin = action == FormVisual.delayed ? delayed
            : skill.GroundedMelee || workshop ? TrialPosition : foxAnimator.AttackOrigin(skill, facing);
        Vector2 before = TrialPosition;
        world.Trigger(this, skill, ranged, "release", origin, direction, cast: cast);
        if (skill.WorkshopUtility) yield break;
        if (workshop && action != FormVisual.delayed) origin += TrialPosition - before;
        if (ranged)
        {
            if (!skill.HasBurst)
            {
                FireRound(origin);
                if (cast != null) { cast.AllShotsFired = true; world.FinishCast(cast); }
                yield break;
            }

            // One attack consumes one cooldown. Its individual rounds have their own cadence.
            var burst = new object();
            activeRangedBurst = burst;
            try
            {
                double roundAt = fireAt;
                float interval = skill.burstInterval * timing;
                for (int index = 0; index < skill.burstCount; index++)
                {
                    while (Valid() && Time.unscaledTimeAsDouble < roundAt)
                        yield return null;
                    if (!Valid() || activeRangedBurst != burst)
                        yield break;

                    FireRound(workshop ? TrialPosition : foxAnimator.AttackOrigin(skill, facing));
                    // Catch up small frame delays without releasing several rounds in one frame.
                    roundAt = Math.Max(roundAt + interval, Time.unscaledTimeAsDouble + interval * .5f);
                }
                // If the last round was late, keep its recovery before starting another attack.
                double now = Time.unscaledTimeAsDouble;
                double recoveredAt = now + active + skill.recovery * timing;
                if (recoveredAt > nextAttackAt + .02d)
                {
                    nextAttackAt = recoveredAt;
                    nextRangedAt = Math.Max(nextRangedAt, recoveredAt);
                    PublishSkillCooldown(true, now);
                }
            }
            finally
            {
                if (activeRangedBurst == burst)
                    activeRangedBurst = null;
                if (cast != null) { cast.AllShotsFired = true; world.FinishCast(cast); }
            }
            yield break;
        }

        void FireRound(Vector2 releaseOrigin)
        {
            Vector2 delta = aim - releaseOrigin;
            Vector2 shotDir = delta.sqrMagnitude > .001f ? delta.normalized : direction;
            if (workshop)
            {
                float lead = skill.aimedImpact ? Mathf.Min(.42f, delta.magnitude * .5f) : .42f;
                releaseOrigin += shotDir * lead;
            }
            world.Fire(this, skill, releaseOrigin, aim, shotDir, cast);
        }
        int count = skill.MeleeStrikes;
        byte meleeShape = (byte)(skill.shape == "circle" ? 1 : skill.shape == "thrust" ? 2 : 0);
        float meleeShapeParam = meleeShape == 2 ? skill.radius : skill.angle;
        ulong slashFollow = action == FormVisual.delayed ? FormCombatWorld.NoActor : CombatId;
        if (workshop)
        {
            if (skill.HasArtwork)
                WorkshopVisualRpc(formId.Value, (byte)workshopSlot, true, facing, origin, direction, ArenaTime, timing);
            else if (count <= 1)
                world.Flash(this, skill, false, FormVisual.multi, origin, radius: skill.reach,
                    duration: Mathf.Clamp(active + .16f, .26f, .38f), target: slashFollow, direction: direction, facing: meleeShape, speed: meleeShapeParam);
        }
        else if (InMatchArena)
            ArenaAttackEffectRpc(formId.Value, false, facing, 0, origin, direction, active);
        else
            FormEffectRpc(formId.Value, false, facing, 0, origin, direction, active, CurrentCombatArena.IsFormArena);
        float counter = action == FormVisual.parry && parried ? FormAttack.ParryCounterMultiplier : 1f;
        float reach = workshop ? skill.reach :
            skill.MeleePlacement(FoxAnimator.ProjectAttackDirection(direction, foxAnimator.ArtRotation)).HitReach;
        for (int index = 0; index < count; index++)
        {
            // Spread very large multi-hit requests across frames without discarding strikes.
            if (index > 0 && index % 64 == 0)
                yield return null;
            if (!Valid())
                yield break;
            var strikeAt = activeAt + active * index / count;
            double expires = activeAt + active;
            while (Valid() && Time.unscaledTimeAsDouble < strikeAt)
                yield return null;
            while (Valid())
            {
                if (action != FormVisual.delayed && (workshop || !skill.FixedMeleeOrigin))
                    origin = workshop ? TrialPosition : foxAnimator.AttackOrigin(skill, facing);
                if (count > 1)
                    world.Flash(this, skill, false, FormVisual.multi, origin, radius: skill.reach,
                        duration: Mathf.Clamp(active / count + .14f, .22f, .32f), target: slashFollow, direction: direction,
                        facing: (byte)(meleeShape | ((index & 1) << 2)), speed: meleeShapeParam);
                if (world.Strike(this, skill, origin, direction, reach, charge * counter / count, cast) || count > 1
                    || Time.unscaledTimeAsDouble >= expires)
                    break;
                yield return null;
            }
        }
        world.FinishCast(cast);
    }

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
    internal void FormVisualRpc(FormVfxEvent evt)
    {
        if (evt.Scope == 2)
            MatchArena.Active?.ShowFormVisual(evt, ArenaTime);
        else
            (evt.Scope == 0 ? TrialCombatArena.FormArena : TrialCombatArena.Active)?.ShowFormVisual(evt, ArenaTime);
    }

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
    internal void ClearFormVisualsRpc(byte scope)
    {
        if (scope == 2)
            MatchArena.Active?.ClearFormVisuals();
    }

    internal bool ConsumeAttackCycle(double now, float cycle, bool ranged = false)
    {
        if (now < nextAttackAt || now < (ranged ? nextRangedAt : nextMeleeAt) || now < trialHitStopUntil)
            return false;

        // Alternating skill slots or changing forms cannot bypass the attack interval.
        nextAttackAt = now + cycle;
        PublishSkillCooldown(ranged, now);
        return true;
    }

    private void PublishSkillCooldown(bool ranged, double now)
    {
        // Display the same interval consumed by the accepted attack, including the dash lock.
        double readyAt = Math.Max(nextAttackAt, ranged ? nextRangedAt : nextMeleeAt);
        var cooldown = ranged ? rangedCooldown : meleeCooldown;
        cooldown.Value = new SkillCooldown { StartedAt = ArenaTime, Duration = (float)(readyAt - now) };
    }

    private void ResetAttackCooldowns()
    {
        nextAttackAt = trialHitStopUntil = nextMeleeAt = nextRangedAt = nextHeldBurstRequest = 0d;
        activeRangedBurst = null;
        if (!IsServer)
            return;
        meleeCooldown.Value = rangedCooldown.Value = default;
    }

    internal void StopForTrialHit(float seconds)
    {
        if (seconds <= 0f)
            return;
        trialHitStopUntil = System.Math.Max(trialHitStopUntil, Time.unscaledTimeAsDouble + seconds);
        body.linearVelocity = Vector2.zero;
    }

    internal TrialAttackStyle NextTrialSlash()
    {
        TrialAttackStyle style = nextSlashIsRed ? TrialAttackStyle.RedSlash : TrialAttackStyle.BlueSlash;
        nextSlashIsRed = !nextSlashIsRed;
        return style;
    }

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
    internal void TrialSlashRpc(Vector2 direction, float reach, float degrees, float duration, float pause, TrialAttackStyle style)
    { GameAudio.Attack(false, 10, transform.position, CombatId); TrialCombatArena.Active?.ShowSlash(foxAnimator, direction, reach, degrees, duration, pause, style); }

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
    internal void TrialShotRpc(uint id, Vector2 origin, Vector2 direction, float speed, float distance, float radius)
    { GameAudio.Attack(true, 10, origin, CombatId); TrialCombatArena.Active?.ShowShot(id, origin, direction, speed, distance, radius); }

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
    internal void TrialHitRpc(ulong shooter, Vector2 point, Vector2 direction, TrialAttackStyle style, uint shotId, bool stopShot,
        float damage, float pause, float flash, float shake, float shakeDuration, bool formArena, bool moving)
    {
        if (style != TrialAttackStyle.DamageTick) GameAudio.Hit(damage, style == TrialAttackStyle.Shot, point);
        else if (damage > 0) GameAudio.Play("Skills/DamageOverTime_Tick", point, false, 0, .35f);
        (formArena ? TrialCombatArena.FormArena : TrialCombatArena.Active)?.ShowHit(point, direction, style, shotId, stopShot,
            damage, flash, shooter, pause, moving);
        if (NetworkManager.LocalClientId == shooter && Camera.main != null
            && Camera.main.TryGetComponent(out PlayfieldCamera camera))
            camera.Shake(shake, shakeDuration);
    }
}
