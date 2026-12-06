using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.EventSystems;

public sealed partial class NetworkFox
{
    private readonly bool[] workshopHeld = new bool[2];
    private readonly double[] workshopClientPress = new double[2];
    private readonly double[] workshopPressed = { -1d, -1d };
    private readonly FixedString128Bytes[] workshopPressForm = new FixedString128Bytes[2];
    private readonly uint[] workshopChargeFx = new uint[2];
    private bool CanStartButtonCharge(int button)
    {
        if (!MayFight || IsInChallenge) return false;
        if (GetSkillCooldown(button == 1).Progress(ArenaTime) < 1f) return false;
        if (IsServer)
        {
            double now = Time.unscaledTimeAsDouble;
            if (now < nextAttackAt || now < (button == 1 ? nextRangedAt : nextMeleeAt) || now < trialHitStopUntil)
                return false;
        }
        return true;
    }

    internal bool TryGetChargeProgress(out float progress, out float minimum)
    {
        double now = Time.unscaledTimeAsDouble;
        var combat = EquippedCombat;
        if (combat?.WorkshopSkills is FormAttack[] skills)
        {
            for (int button = 0; button < 2; button++)
            {
                if (!workshopHeld[button] || skills[button * 2 + 1] is not FormAttack skill) continue;
                if (GetSkillCooldown(button == 1).Progress(ArenaTime) < 1f || (IsServer && workshopPressed[button] < 0d)) continue;
                float threshold = combat.workshop.HoldFor(button);
                float duration = skill.HoldDisplayDuration(threshold);
                progress = Mathf.Clamp01((float)(now - workshopClientPress[button]) / duration);
                minimum = threshold / duration;
                return true;
            }
        }
        if (holdingCharge && combat?.melee?.ActionVisual == FormVisual.charge
            && GetSkillCooldown(false).Progress(ArenaTime) >= 1f && (!IsServer || chargeStartedAt > 0d))
        {
            progress = Mathf.Clamp01((float)(now - legacyChargePressedAt) / FormAttack.FullChargeTime);
            minimum = 0f;
            return true;
        }
        progress = minimum = 0f;
        return false;
    }

    private void CancelWorkshopInput()
    {
        for (byte button = 0; button < 2; button++)
        {
            if (!workshopHeld[button]) continue;
            workshopHeld[button] = false;
            WorkshopInputRpc(button, 2, default, formId.Value);
        }
    }

    private void ClearWorkshopPress()
    {
        workshopPressed[0] = workshopPressed[1] = -1d;
        for (int button = 0; button < workshopChargeFx.Length; button++) StopWorkshopCharge(button);
    }

    internal void InterruptWorkshopCast()
    {
        ClearWorkshopPress();
        chargeStartedAt = 0d;
        parryUntil = 0d;
        if (IsAiPlayer) CancelAiWorkshopCast();
    }

    private void StopWorkshopCharge(int button)
    {
        if (workshopChargeFx[button] != 0) FormWorld?.CancelVisual(workshopChargeFx[button]);
        workshopChargeFx[button] = 0;
    }

    private void UpdateWorkshopInput(FormAttack[] skills)
    {
        bool overUi = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
        trialAimCamera ??= Camera.main;
        Vector2 aim = default;
        bool aimed = false;
        if (!overUi && trialAimCamera != null)
        {
            Ray ray = trialAimCamera.ScreenPointToRay(Input.mousePosition);
            aimed = new Plane(Vector3.forward, new Vector3(0, 0, -.34f)).Raycast(ray, out float hit);
            if (aimed) aim = ray.GetPoint(hit);
        }
        for (byte button = 0; button < 2; button++)
        {
            if (Input.GetMouseButtonDown(button) && aimed && (skills[button * 2] != null || skills[button * 2 + 1] != null))
            {
                bool hasLong = skills[button * 2 + 1] != null;
                if (hasLong && !CanStartButtonCharge(button))
                    continue;
                workshopHeld[button] = hasLong;
                workshopClientPress[button] = Time.unscaledTimeAsDouble;
                WorkshopInputRpc(button, 0, aim, formId.Value);
            }
            if (!workshopHeld[button] || !Input.GetMouseButtonUp(button)) continue;
            workshopHeld[button] = false;
            WorkshopInputRpc(button, aimed ? (byte)1 : (byte)2, aim, formId.Value);
        }
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void WorkshopInputRpc(byte button, byte phase, Vector2 aim, FixedString128Bytes id)
    {
        if (button > 1 || phase > 2) return;
        double pressed = workshopPressed[button];
        if (phase != 0)
        {
            workshopPressed[button] = -1d;
            StopWorkshopCharge(button);
        }
        if (phase == 2 || EquippedCombat?.WorkshopSkills is not FormAttack[] skills
            || id != formId.Value || !MayFight || FormWorld == null
            || FormWorld.CastBlocked(CombatId)
            || !((aim - TrialPosition).sqrMagnitude < 100000f)) return;

        double now = Time.unscaledTimeAsDouble;
        byte slot = (byte)(button * 2);
        FormAttack longSkill = skills[slot + 1];
        if (phase == 0)
        {
            if (now < nextAttackAt || now < (button == 0 ? nextMeleeAt : nextRangedAt) || pressed >= 0d) return;
            if (longSkill != null)
            {
                workshopPressed[button] = now;
                workshopPressForm[button] = id;
                if (longSkill.ActionVisual == FormVisual.charge)
                    workshopChargeFx[button] = FormWorld.Flash(this, longSkill, false, FormVisual.charge,
                        TrialPosition, duration: FormAttack.FullChargeTime * 6f, target: CombatId);
                return;
            }
        }
        else
        {
            if (pressed < 0d || workshopPressForm[button] != id) return;
            if (now - pressed >= EquippedCombat.workshop.HoldFor(button)) slot++;
        }
        FormAttack selected = skills[slot];
        float timing = ArenaAttackTimeScale;
        if (selected == null || !ConsumeFormCycle(now, selected, button == 1, timing, workshop: true)) return;
        Vector2 offset = aim - TrialPosition;
        Vector2 direction = offset.sqrMagnitude > .0001f ? offset.normalized
            : PlayerMovement.ToPlaneDirection(Decode((byte)(pose.Value & 15)));
        byte facing = CombatFacing(direction);
        if ((!selected.WorkshopUtility && !selected.fieldOnly) || selected.HasArtwork)
            WorkshopVisualRpc(id, slot, false, facing, TrialPosition, direction, ArenaTime, timing);
        if (selected.ActionVisual == FormVisual.parry)
        {
            parried = false;
            parryUntil = now + selected.windup * timing;
            parryEpoch = combatEpoch;
            parryForm = id;
            FormWorld.Flash(this, selected, false, FormVisual.parry, TrialPosition,
                duration: selected.windup * timing, target: CombatId);
        }
        if (selected.ActionVisual == FormVisual.delayed)
            FormWorld.Flash(this, selected, false, FormVisual.delayed, DelayedPoint(selected, aim, direction),
                selected.shape == "circle" ? selected.reach : .38f, selected.windup * timing);
        float charge = selected.ActionVisual == FormVisual.charge ? selected.ChargePower((float)(now - pressed)) : 1f;
        MatchArena.Active?.NotifyHeroCastInRaid(this);
        StartCoroutine(ReleaseModernAttack(selected, selected.flight != null, aim, direction, facing, now, charge, timing, slot));
    }

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
    private void WorkshopVisualRpc(FixedString128Bytes id, byte slot, bool released, byte facing, Vector2 origin,
        Vector2 direction, double started, float timing)
    {
        if (id != formId.Value || facing >= FormAtlas.Directions || EquippedCombat?.WorkshopSkills is not FormAttack[] skills
            || slot >= skills.Length || skills[slot] is not FormAttack skill) return;
        if (!released)
        {
            if (!skill.WorkshopUtility && !skill.fieldOnly)
                GameAudio.Attack(skill.flight != null, skill.damage, transform.position, CombatId);
            if (skill.HasArtwork)
                foxAnimator.PlayAttack(skill, facing, direction, Mathf.Max(0f, (float)(ArenaTime - started)), timing);
        }
        else if (skill.HasArtwork && InMatchArena)
            MatchArena.Active?.ShowAttack(foxAnimator, skill, false, facing, 0, origin, direction, skill.active * timing);
        else if (skill.HasArtwork)
            CurrentCombatArena?.ShowFormEffect(skill, false, facing, 0, origin, direction, skill.active * timing, foxAnimator);
    }
}
