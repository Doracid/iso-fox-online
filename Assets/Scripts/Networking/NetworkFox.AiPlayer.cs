using System.Collections.Generic;
using UnityEngine;

public sealed partial class NetworkFox
{
    // AI uses the registered player prefab, spawned as a server-owned non-player object.
    internal bool IsAiPlayer => NetworkObject != null && !NetworkObject.IsPlayerObject;
    internal bool IsLocalHuman => IsOwner && !IsAiPlayer;
    internal ulong CombatId => IsAiPlayer ? (1UL << 62) | NetworkObjectId : OwnerClientId;
    private double aiNextThink, aiNextAttack, aiNextDodge;
    private double aiNextMobilityDodge;
    [SerializeField] private AiBalance aiBalance = new();
    private readonly AiProjectilePerception aiPerception = new();
    private readonly List<AiProjectile> aiRawProjectiles = new();
    private readonly AiProjectilePerception aiShieldPerception = new();
    private readonly List<AiProjectile> aiRawShields = new(), aiShieldShots = new();
    private NetworkFox aiShieldAlly;
    private Vector2 aiShieldDestination;
    private uint aiReceivingShield;
    private double aiNextShieldSupport;
    private string aiShieldAction;
    private AiGoal aiGoal;
    private AiDecision aiDecision;
    private AiTaskStage aiTaskStage;
    private double aiGoalSince, aiSteerUntil, aiNextStrafe, aiProjectileResponseUntil, aiEnemySeenUntil;
    private Vector2 aiSteering, aiLastEnemyPosition;
    private bool aiProjectileResponse;
    private NetworkFox aiSupportTarget;
    private int aiDodgeCount, aiProjectileDodgeCount;
    private Vector2 aiMovement, aiAim;
    private NetworkFox aiTarget;
    private float aiStrafe = 1f;
    private readonly ArenaPaths aiPaths = new();
    private readonly List<AiThreat> aiThreats = new();
    private readonly List<AiProjectile> aiProjectiles = new();
    private bool aiRetreating;
    private float aiLastHealth;
    private double aiHurtUntil, aiDestinationUntil, aiAttackWindupUntil;
    private bool aiCounterSwing;
    private Vector2 aiDestination;
    private Vector2 aiHealDestination;
    private float aiPackTeamValue, aiPackDenialValue;
    private uint aiRecoveryMonsterId;
    private Vector2 aiSearchDestination;
    private int aiSearchStep;
    private double aiSearchUntil;
    private enum AiIntent { Fight, Retreat, Heal, Counter }
    private AiIntent aiIntent;

    internal bool EquipAiForm(byte[] png)
    {
        return png == null || InstallForm(png, new Unity.Collections.FixedString128Bytes(FormAtlas.Hash(png)), animate: false);
    }

    private void UpdateAiPlayer()
    {
        if (!IsAiPlayer) return;
        MatchArena arena = MatchArena.Active;
        if (!ArenaAlive || arena?.Playing != true)
        {
            CancelAiWorkshopCast();
            pendingInput = Neutral;
            aiRetreating = false;
            aiCounterSwing = false;
            aiRecoveryMonsterId = 0;
            aiPerception.Clear();
            aiShieldPerception.Clear(); aiReceivingShield = 0; aiShieldAlly = null; aiShieldAction = null;
            aiGoalSince = aiSteerUntil = aiEnemySeenUntil = 0d;
            aiSearchUntil = 0d;
            aiSearchStep = 0;
            aiLastHealth = ArenaHealth;
            return;
        }
        double now = Time.unscaledTimeAsDouble;
        AdvanceAiWorkshopCast(now);
        if (now < aiNextThink) return;
        aiNextThink = now + Random.Range(aiBalance.thinkMin, Mathf.Max(aiBalance.thinkMin, aiBalance.thinkMax));
        if (ArenaHealth < aiLastHealth - ArenaMaxHealth * .025f) aiHurtUntil = now + 1.5d;
        aiLastHealth = ArenaHealth;
        aiThreats.Clear();
        Vector2 position = TrialPosition;
        NetworkFox previous = aiTarget;
        aiTarget = null;
        float bestTarget = float.PositiveInfinity;
        if (arena.CombatWorld != null && arena.CombatWorld.TryGetTauntSource(CombatId, out NetworkFox taunter))
        {
            aiTarget = taunter;
        }
        else
        {
            foreach (NetworkFox player in arena.Players)
            {
                if (!player.ArenaAlive || player.ArenaTeam == ArenaTeam) continue;
                if (arena.CombatWorld != null && arena.CombatWorld.IsStealthed(player.CombatId)) continue;
                float distance = Vector2.Distance(player.TrialPosition, position);
                bool visible = ArenaMap.Clear(position, player.TrialPosition);
                if (!visible || distance > aiBalance.vision) continue;
                if (visible)
                    aiThreats.Add(new AiThreat(player.TrialPosition, player.body.linearVelocity,
                        Mathf.Clamp(AiRoleSkill(player.EquippedCombat, false)?.reach ?? 1.6f, 1.6f, 4f), false));
                float score = distance + (visible ? 0f : 3f) - (player == previous ? 1f : 0f);
                if (score < bestTarget) { bestTarget = score; aiTarget = player; }
            }
        }
        if (aiTarget != null)
        { aiLastEnemyPosition = aiTarget.TrialPosition; aiEnemySeenUntil = now + 1.5d; }
        arena.ObserveAiMonsters(position, aiThreats);
        arena.ObserveAiProjectiles(this, aiRawProjectiles);
        aiPerception.Observe(now, position, aiRawProjectiles, aiProjectiles, aiBalance);
        int nearbyMonsters = 0;
        AiThreat? monsterTarget = null;
        float monsterDistance = float.PositiveInfinity;
        foreach (AiThreat threat in aiThreats)
        {
            if (!threat.Monster) continue;
            float distance = Vector2.Distance(position, threat.Position);
            if (distance < 3.5f) nearbyMonsters++;
            if (distance < monsterDistance) { monsterTarget = threat; monsterDistance = distance; }
        }
        float danger = Mathf.Max(AiPlayerTactics.Danger(position, aiThreats), AiPlayerTactics.Danger(position, aiThreats, .3f));
        float healthFraction = ArenaHealth / ArenaMaxHealth;
        aiRetreating = AiPlayerTactics.Retreat(aiRetreating, healthFraction,
            nearbyMonsters >= 2 || danger > .4f || now < aiHurtUntil);
        bool crowded = nearbyMonsters >= 2;
        FormCombat combat = EquippedCombat;
        FormAttack rangedSkill = AiRoleSkill(combat, true);
        bool hasRanged = rangedSkill?.enabled == true;
        bool noticedShot = AiPlayerTactics.ProjectileDanger(position, aiProjectiles, aiBalance.projectilePrediction) > .45f;
        if (noticedShot && now >= aiProjectileResponseUntil)
        {
            aiProjectileResponse = Random.value < aiBalance.projectileDodgeChance;
            aiProjectileResponseUntil = now + 1.2d;
        }
        bool incomingShot = noticedShot && aiProjectileResponse;
        bool playerClose = aiTarget != null && Vector2.Distance(position, aiTarget.TrialPosition)
            < Mathf.Clamp(AiRoleSkill(aiTarget.EquippedCombat, false)?.reach ?? 1.6f, 1.6f, 4f) + 1.5f
            && ArenaMap.Clear(position, aiTarget.TrialPosition);
        FormAttack melee = AiRoleSkill(combat, false);
        bool shortMelee = melee?.enabled == true && melee.windup <= .30f
            && melee.ActionVisual is not (FormVisual.dash or FormVisual.charge);
        float nearestMonsterDistance = monsterDistance;
        if (healthFraction < .65f && !crowded && !playerClose && !incomingShot && (shortMelee || hasRanged)
            && TryAiRecoveryMonster(position, out AiThreat recoveryTarget))
        {
            monsterTarget = recoveryTarget;
            monsterDistance = Vector2.Distance(position, recoveryTarget.Position);
        }
        bool recoveryCounter = (shortMelee || hasRanged) && monsterTarget.HasValue && !crowded && !playerClose && !incomingShot
            && AiPlayerTactics.RecoveryCounter(healthFraction, monsterTarget.Value.Health,
                (hasRanged ? rangedSkill.damage : melee.damage) * ArenaDamageMultiplier,
                monsterDistance, melee?.reach ?? 0f, Mathf.Max(1, nearbyMonsters));
        bool counterWindow = shortMelee && monsterTarget.HasValue && !crowded && !playerClose && !incomingShot
            && AiPlayerTactics.CounterWindow(position, monsterTarget.Value, melee.reach,
                (melee.windup + (monsterTarget.Value.Health <= melee.damage * ArenaDamageMultiplier
                    ? 0f : Mathf.Min(.25f, melee.active + melee.recovery))) * ArenaAttackTimeScale,
                ArenaTime, aiThreats);
        // Recovery is a persistent monster objective, including at critical health.
        // Attack timing still requires a safe swing; healing packs take precedence below.
        bool counterMonster = recoveryCounter && aiRecoveryMonsterId == monsterTarget.Value.Id;
        bool attackMonster = counterMonster || monsterTarget.HasValue && monsterDistance < 4.5f
            && (aiTarget == null || monsterDistance < 2.3f || Vector2.Distance(position, aiTarget.TrialPosition) > 4f);
        Vector2? attackPoint = attackMonster ? monsterTarget.Value.Position : aiTarget != null ? aiTarget.TrialPosition
            : now < aiEnemySeenUntil ? aiLastEnemyPosition : (Vector2?)null;
        Vector2 targetVelocity = attackMonster ? monsterTarget.Value.Velocity : aiTarget != null ? aiTarget.body.linearVelocity : Vector2.zero;
        aiPaths.Refresh();
        Vector2 goal = position;
        float stopDistance = .8f;
        Vector2 pack = default;
        bool hasPack = TryAiHealthPack(arena, out pack);
        NetworkFox previousSupport = aiSupportTarget;
        aiSupportTarget = null;
        float supportScore = float.NegativeInfinity;
        bool allyPressured = false;
        foreach (NetworkFox teammate in arena.Players)
        {
            if (teammate == this || !teammate.ArenaAlive || teammate.ArenaTeam != ArenaTeam) continue;
            float distance = Vector2.Distance(position, teammate.TrialPosition);
            if (distance < 2.5f && teammate != previousSupport || distance > 10f) continue;
            if (!arena.PoisonAllowsObjective(teammate.TrialPosition)) continue;
            if (healthFraction < .4f && AiPlayerTactics.Danger(teammate.TrialPosition, aiThreats, .3f) > .25f) continue;
            bool pressuredAlly = false;
            foreach (AiThreat threat in aiThreats)
                if (Vector2.Distance(teammate.TrialPosition, threat.Position) < 5f) { pressuredAlly = true; break; }
            float score = (1f - teammate.ArenaHealth / teammate.ArenaMaxHealth) * 2f - distance * .08f + (pressuredAlly ? .5f : 0f);
            if (score <= supportScore) continue;
            supportScore = score; aiSupportTarget = teammate; allyPressured = pressuredAlly;
        }
        float shieldPressure = Mathf.Max(danger, noticedShot ? 1f : now < aiHurtUntil ? .75f
            : aiTarget != null ? .45f : 0f);
        float shieldSupportValue = FindAiShieldAlly(arena, combat, now, crowded || noticedShot);
        float receiveShieldValue = FindAiShieldPickup(arena, now, shieldPressure, crowded || noticedShot);
        Vector2 zoneExit = position;
        bool needsZone = arena.PoisonThreatens(position, 2f) && arena.TryPoisonSafePoint(position, out zoneExit);
        var situation = new AiSituation
        {
            Health = healthFraction, Danger = danger, HasEnemy = aiTarget != null || attackMonster,
            HasEnemyMemory = now < aiEnemySeenUntil,
            EnemyHealth = aiTarget != null ? aiTarget.ArenaHealth / aiTarget.ArenaMaxHealth : 1f,
            HasPack = hasPack && (healthFraction < .7f || aiPackTeamValue > 0f),
            HasContestPack = hasPack && aiPackDenialValue > 0f,
            TeamHealValue = aiPackTeamValue, ContestValue = aiPackDenialValue,
            NeedsZoneEscape = needsZone, ShieldSupportValue = shieldSupportValue, ReceiveShieldValue = receiveShieldValue,
            PackDistance = Vector2.Distance(position, pack), CanRecover = counterMonster,
            MonsterDistance = monsterTarget.HasValue ? monsterDistance : 0f,
            MonsterHealth = monsterTarget.HasValue ? monsterTarget.Value.Health : 0f,
            Damage = (hasRanged ? rangedSkill.damage : melee?.damage ?? 0f) * ArenaDamageMultiplier,
            HasAlly = aiSupportTarget != null, AllyDistance = aiSupportTarget != null ? Vector2.Distance(position, aiSupportTarget.TrialPosition) : 0f,
            AllyHealth = aiSupportTarget != null ? aiSupportTarget.ArenaHealth / aiSupportTarget.ArenaMaxHealth : 1f,
            AllyPressured = allyPressured, Crowded = crowded, UnderFire = noticedShot, Hurt = now < aiHurtUntil, Retreating = aiRetreating
        };
        AiGoal previousGoal = aiGoal;
        aiDecision = AiDecisionModel.Select(situation, aiGoal, now, aiGoalSince, aiBalance);
        aiGoal = aiDecision.Goal;
        bool goalChanged = aiGoal != previousGoal;
        if (goalChanged) aiGoalSince = now;
        aiTaskStage = AiTaskStage.Approach;
        if (aiGoal == AiGoal.Zone)
        {
            aiIntent = AiIntent.Retreat;
            goal = zoneExit;
            aiMovement = AiToward(goal);
        }
        else if (aiGoal == AiGoal.ReceiveShield)
        {
            aiIntent = AiIntent.Heal;
            goal = aiShieldDestination;
            stopDistance = .15f;
            aiMovement = Vector2.Distance(position, goal) > .12f ? (goal - position).normalized : Vector2.zero;
            if (aiMovement == Vector2.zero) aiTaskStage = AiTaskStage.Wait;
        }
        else if (aiGoal is AiGoal.Heal or AiGoal.Contest)
        {
            aiIntent = AiIntent.Heal;
            aiHealDestination = goal = pack;
            aiMovement = AiToward(pack);
            if (Vector2.Distance(position, pack) < .8f) aiTaskStage = AiTaskStage.Collect;
        }
        else if (aiGoal == AiGoal.Recover)
        {
            aiIntent = AiIntent.Counter;
            bool ready = now >= aiNextAttack && now >= nextAttackAt && now >= nextMeleeAt;
            if (!ready) aiTaskStage = AiTaskStage.Reposition;
            float preferred = hasRanged ? Mathf.Clamp(rangedSkill.distance * .55f, 3.5f, 6f)
                : ready ? melee.reach * .85f : melee.reach + 1.1f;
            Vector2 delta = monsterTarget.Value.Position - position;
            if (monsterDistance > preferred + .2f) aiMovement = AiToward(monsterTarget.Value.Position);
            else if (!ready && monsterDistance < preferred - .3f) aiMovement = -delta.normalized;
            else aiMovement = Vector2.zero;
        }
        else if (aiGoal == AiGoal.Retreat)
        {
            aiIntent = AiIntent.Retreat;
            if (now >= aiDestinationUntil || Vector2.Distance(position, aiDestination) < 1f
                || AiPlayerTactics.Danger(aiDestination, aiThreats) > .25f)
            {
                aiDestination = AiRetreatDestination(arena);
                aiDestinationUntil = now + 1.1d;
            }
            aiMovement = AiToward(aiDestination);
            goal = aiDestination;
        }
        else if (aiGoal == AiGoal.Support)
        {
            aiIntent = AiIntent.Retreat;
            NetworkFox support = shieldSupportValue > 0f ? aiShieldAlly : aiSupportTarget;
            goal = support.TrialPosition;
            stopDistance = shieldSupportValue > 0f ? Mathf.Clamp(rangedSkill.distance * .55f, 3f, 6f) : 2.2f;
            aiMovement = Vector2.Distance(position, goal) > stopDistance ? AiToward(goal) : Vector2.zero;
            if (aiMovement == Vector2.zero) aiTaskStage = AiTaskStage.Wait;
        }
        else if (aiGoal == AiGoal.Search)
        {
            aiIntent = AiIntent.Fight;
            if (aiSearchUntil <= 0d || now >= aiSearchUntil || Vector2.Distance(position, aiSearchDestination) < 1.1f)
            {
                if (aiSearchUntil > 0d) aiSearchStep = (aiSearchStep + 1) % 6;
                aiSearchDestination = AiPlayerTactics.SearchWaypoint(ArenaTeam, CombatId, aiSearchStep);
                aiSearchUntil = now + 12d;
            }
            goal = aiSearchDestination;
            aiMovement = AiToward(goal);
        }
        else
        {
            aiIntent = AiIntent.Fight;
            if (attackPoint.HasValue)
            {
                Vector2 delta = attackPoint.Value - position;
                float range = delta.magnitude;
                float preferred = hasRanged ? Mathf.Clamp(rangedSkill.distance * .55f, 3.5f, 6f)
                    : Mathf.Max(.8f, (melee?.reach ?? 1.6f) * .75f);
                goal = attackPoint.Value;
                stopDistance = preferred;
                // A melee bot backs off during recovery instead of standing in biting range.
                if (!hasRanged && now < nextAttackAt) preferred += 1.4f;
                if (now >= aiNextStrafe)
                {
                    if (Random.value < .45f) aiStrafe = -aiStrafe;
                    aiNextStrafe = now + Random.Range(1.1f, 1.8f);
                }
                if (!ArenaMap.Clear(position, attackPoint.Value, ArenaMap.PlayerRadius) || range > preferred + .4f)
                    aiMovement = AiToward(attackPoint.Value);
                else if (range < preferred - .35f)
                    aiMovement = -delta.normalized;
                else aiMovement = new Vector2(-delta.y, delta.x).normalized * aiStrafe;
            }
            else { aiMovement = Vector2.zero; aiTaskStage = AiTaskStage.Wait; }
        }
        if (arena.PoisonThreatens(goal, 2f) && arena.TryPoisonSafePoint(goal, out Vector2 safeGoal))
        {
            goal = safeGoal;
            aiMovement = AiToward(goal);
        }
        foreach (NetworkFox teammate in arena.Players)
        {
            if (teammate == this || !teammate.ArenaAlive || teammate.ArenaTeam != ArenaTeam) continue;
            Vector2 apart = position - teammate.TrialPosition;
            if (aiGoal != AiGoal.ReceiveShield && apart.sqrMagnitude > .01f && apart.sqrMagnitude < 1.4f)
                aiMovement += apart.normalized * .8f;
        }
        bool protecting = aiIntent != AiIntent.Fight;
        bool counterReady = (aiIntent == AiIntent.Counter || aiGoal == AiGoal.Retreat && !hasPack)
            && counterWindow && now >= aiNextAttack && now >= nextAttackAt && now >= nextMeleeAt
            && motionDuration <= 0f && now >= trialHitStopUntil;
        bool finishCounter = aiGoal is not (AiGoal.Zone or AiGoal.ReceiveShield) && aiCounterSwing && (recoveryCounter || aiGoal == AiGoal.Retreat) && now < aiAttackWindupUntil
            && monsterTarget.HasValue && AiPlayerTactics.CounterWindow(position, monsterTarget.Value,
                melee.reach, Mathf.Max(0f, (float)(aiAttackWindupUntil - now)), ArenaTime, aiThreats);
        float moveSpeed = speed * (combat?.MoveMultiplier ?? 1f) * FormMovement;
        Vector2 chosen = AiPlayerTactics.MoveBalanced(position, aiMovement, aiSteering,
            moveSpeed, protecting && aiIntent != AiIntent.Counter, aiThreats, aiProjectiles, aiBalance);
        if (aiGoal == AiGoal.ReceiveShield && AiPlayerTactics.Danger(goal, aiThreats, .3f) <= .1f) chosen = aiMovement;
        if (aiGoal != AiGoal.ReceiveShield && !goalChanged && now < aiSteerUntil && nearestMonsterDistance > 1.15f
            && !arena.PoisonThreatens(position + aiSteering * moveSpeed * .25f, .5f)
            && ArenaMap.Travel(position, aiSteering, moveSpeed * .25f, ArenaMap.PlayerRadius) >= moveSpeed * .23f)
            chosen = aiSteering;
        else
        {
            aiSteering = chosen;
            aiSteerUntil = now + aiBalance.movementHold;
        }
        if (counterReady || finishCounter) { chosen = Vector2.zero; aiTaskStage = AiTaskStage.Strike; }
        if (now < aiAttackWindupUntil) aiTaskStage = AiTaskStage.Strike;
        RecordAiDecision(now, healthFraction);
        AcceptInput(AiDirection(chosen), ++sendSequence);
        bool monsterEmergency = nearestMonsterDistance < 1.25f
            || nearestMonsterDistance < 1.85f && (protecting || now < nextAttackAt);
        bool emergency = monsterEmergency || danger > .65f || incomingShot;
        if (counterReady || finishCounter) emergency = false;
        // Let a safe, committed swing finish; otherwise every dodge cancels the bot's own attack.
        if (!protecting && now < aiAttackWindupUntil && monsterDistance > 1.05f && !incomingShot
            && (counterWindow || danger < .65f))
            emergency = false;
        int dodgeCharges = 0;
        int dodgeCap = DodgeCount;
        for (int slot = 0; slot < dodgeCap; slot++)
            if (DodgeStatus.Cooldown(slot).StartedAt + DodgeStatus.Cooldown(slot).Duration <= ArenaTime) dodgeCharges++;
        bool pursuing = aiIntent == AiIntent.Fight && !attackMonster && !hasRanged && healthFraction >= .65f
            && aiTarget != null && Vector2.Distance(position, goal) < 12f;
        bool escaping = aiIntent == AiIntent.Heal || aiIntent == AiIntent.Retreat
            && (needsZone || monsterDistance < 9f || aiTarget != null && Vector2.Distance(position, aiTarget.TrialPosition) < 10f || incomingShot);
        bool pressured = needsZone || danger > .05f || monsterDistance < 7f || playerClose || now < aiHurtUntil;
        bool mobilityDodge = aiGoal != AiGoal.ReceiveShield && AiPlayerTactics.MobilityDodge(escaping, pursuing, dodgeCharges,
            Vector2.Distance(position, goal), pressured) && now >= aiNextMobilityDodge;
        bool committed = counterReady || finishCounter || now < aiAttackWindupUntil;
        if ((emergency || mobilityDodge && !committed) && now >= aiNextDodge && motionDuration <= 0f
            && now >= trialHitStopUntil && dodgeCharges > 0 && !FormDodgeBlocked)
        {
            Vector2 escape = emergency ? AiPlayerTactics.Dodge(position, aiMovement, aiThreats, aiProjectiles) : Vector2.zero;
            if (escape.sqrMagnitude < .1f && mobilityDodge && !committed)
                escape = AiPlayerTactics.DashToward(position, goal, aiMovement, stopDistance, aiThreats, aiProjectiles);
            if (arena.PoisonActive && ArenaPoison.Depth(arena.PoisonSafeBounds, position + escape.normalized * DodgeDistance)
                > ArenaPoison.Depth(arena.PoisonSafeBounds, position) + .05f) escape = Vector2.zero;
            if (escape.sqrMagnitude > .1f)
            {
                StopFormCharge();
                CancelAiWorkshopCast();
                double before = invulnerableUntil;
                DodgeRpc(AiDirection(escape));
                if (invulnerableUntil != before)
                {
                    aiNextDodge = now + aiBalance.dodgeInterval;
                    aiNextMobilityDodge = now + aiBalance.mobilityInterval;
                    aiDodgeCount++;
                    if (incomingShot) aiProjectileDodgeCount++;
                    aiAttackWindupUntil = 0d;
                    aiCounterSwing = false;
                    return;
                }
            }
        }
        if (arena.CombatWorld != null && arena.CombatWorld.CastBlocked(CombatId))
        {
            StopFormCharge();
            CancelAiWorkshopCast();
            return;
        }
        if (TryAiWorkshopSupport(arena, combat, now, shieldPressure)) return;
        if (TryAiShieldAction(arena, combat, now, shieldPressure, needsZone, shieldSupportValue)) return;
        if (counterReady)
        {
            attackPoint = monsterTarget.Value.Position;
            targetVelocity = monsterTarget.Value.Velocity;
        }
        if (aiGoal == AiGoal.ReceiveShield) { StopFormCharge(); return; }
        if (!attackMonster && aiTarget == null) { StopFormCharge(); return; }
        if (!attackPoint.HasValue) { StopFormCharge(); return; }
        float attackRange = Vector2.Distance(position, attackPoint.Value);
        bool clear = ArenaMap.Clear(position, attackPoint.Value);
        if (chargeStartedAt > 0d && (!clear || protecting || now - chargeStartedAt > 2d)) StopFormCharge();
        if (now < aiNextAttack || !clear) return;
        bool ranged = !counterReady && hasRanged && (protecting || attackRange > (melee?.enabled == true ? melee.reach + .3f : 0f));
        if (chargeStartedAt > 0d) ranged = false;
        FormAttack skill = ranged ? rangedSkill : melee;
        if (combat?.WorkshopSkills != null)
        {
            skill = ChooseAiWorkshopAttack(ranged, attackRange, protecting, now);
            if (skill == null) return;
            ranged = AiUsesRange(skill);
        }
        if (skill?.enabled != true || (!ranged && attackRange > skill.reach + .25f)
            || (ranged && skill.limitedRange && attackRange > skill.distance)) return;
        // Retreating AI can return fire, but never charges or dashes back into a pursuer.
        if (protecting && !ranged && (skill.ActionVisual is FormVisual.dash or FormVisual.charge)) return;
        if (protecting && !ranged && !counterReady) return;
        if (now < nextAttackAt || (combat?.WorkshopSkills == null && now < (ranged ? nextRangedAt : nextMeleeAt))) return;
        aiAim = attackPoint.Value + targetVelocity * (ranged ? .12f : 0f) + Random.insideUnitCircle * (ranged ? .85f : .18f);
        if (skill.fieldAtAim && !ArenaMap.CanStand(aiAim, 0f)) aiAim = attackPoint.Value;
        if (combat?.WorkshopSkills == null && !ranged && skill.ActionVisual == FormVisual.charge)
        {
            if (chargeStartedAt <= 0d)
            {
                ChargeInputRpc(true, formId.Value);
                aiNextAttack = now + .65f;
                return;
            }
        }
        if (!CastAiSkill(skill, ranged, aiAim, now)) return;
        aiTaskStage = AiTaskStage.Strike;
        RecordAiDecision(now, healthFraction);
        aiCounterSwing = counterReady;
        float timing = ArenaAttackTimeScale;
        aiAttackWindupUntil = System.Math.Max(aiAttackWindupUntil, now + (skill.windup + Mathf.Min(skill.active, .1f)) * timing);
        aiNextAttack = now + Random.Range(.65f, 1.15f) * timing;
    }

    private Vector2 AiToward(Vector2 destination)
    {
        if (Vector2.Distance(TrialPosition, destination) < .35f) return Vector2.zero;
        return (aiPaths.NextStep(TrialPosition, destination) - TrialPosition).normalized;
    }

    private bool TryAiHealthPack(MatchArena arena, out Vector2 destination)
    {
        destination = default;
        aiPackTeamValue = aiPackDenialValue = 0f;
        if (arena.Pickups == null) return false;
        float best = float.PositiveInfinity;
        foreach (ArenaPickup pack in arena.Pickups)
        {
            if (pack.Kind != ArenaPickupKind.Health) continue;
            float distance = Vector2.Distance(TrialPosition, pack.Position);
            if (pack.ReadyAt > ArenaTime + MatchArena.PickupDropDelay || distance > 22f) continue;
            Vector2 approach = pack.Position;
            if (!ArenaMap.CanStand(approach, ArenaMap.PlayerRadius))
            {
                float nearest = float.PositiveInfinity;
                for (int side = 0; side < 8; side++)
                {
                    Vector2 candidate = pack.Position + AiPlayerTactics.Direction(side) * .5f;
                    float travel = Vector2.Distance(TrialPosition, candidate);
                    if (travel < nearest && ArenaMap.CanStand(candidate, ArenaMap.PlayerRadius)
                        && ArenaMap.Clear(candidate, pack.Position))
                    { nearest = travel; approach = candidate; }
                }
                if (float.IsPositiveInfinity(nearest)) continue;
            }
            float risk = AiPlayerTactics.Danger(pack.Position, aiThreats, .4f);
            if (risk > .25f) continue;
            if (!arena.PoisonAllowsObjective(approach)) continue;
            if (!AiHealthPackRouteSafe(approach)) continue;
            float teamValue = 0f, denial = 0f;
            foreach (NetworkFox player in arena.Players)
            {
                if (!player.ArenaAlive || player == this) continue;
                if (player.ArenaTeam == ArenaTeam)
                {
                    if (player.ArenaHealth < player.ArenaMaxHealth * .75f
                        && Vector2.Distance(pack.Position, player.TrialPosition) <= MatchArena.HealthPackTeamRadius
                        && ArenaMap.Clear(pack.Position, player.TrialPosition))
                        teamValue += Mathf.Min(ArenaSupportRules.HealthPackHealAmount, player.ArenaMaxHealth - player.ArenaHealth)
                            / player.ArenaMaxHealth * 2.5f;
                    continue;
                }
                // Infer intent only from a visible opponent's health and observed movement.
                if (distance > aiBalance.vision || !ArenaMap.Clear(TrialPosition, pack.Position)
                    || Vector2.Distance(TrialPosition, player.TrialPosition) > aiBalance.vision
                    || !ArenaMap.Clear(TrialPosition, player.TrialPosition)
                    || !ArenaMap.Clear(player.TrialPosition, pack.Position)) continue;
                Vector2 toPack = pack.Position - player.TrialPosition;
                bool approaching = Vector2.Dot(player.body.linearVelocity, toPack.normalized) > .35f;
                float ours = Vector2.Distance(TrialPosition, approach)
                    + (ArenaMap.Clear(TrialPosition, approach, ArenaMap.PlayerRadius) ? 0f : 3f);
                denial = Mathf.Max(denial, AiPlayerTactics.PackDenial(player.ArenaHealth / player.ArenaMaxHealth,
                    ours, toPack.magnitude, speed * (EquippedCombat?.MoveMultiplier ?? 1f) * FormMovement,
                    player.body.linearVelocity.magnitude, approaching));
            }
            teamValue = Mathf.Clamp01(teamValue);
            if (ArenaHealth >= ArenaMaxHealth * .7f && teamValue <= 0f && denial <= 0f) continue;
            float score = distance + risk * 18f + (ArenaMap.Clear(TrialPosition, pack.Position) ? 0f : 3f)
                - teamValue * 4f - denial * 7f;
            if (aiIntent == AiIntent.Heal && Vector2.Distance(aiHealDestination, pack.Position) < .2f) score -= 2f;
            if (score < best)
            { best = score; destination = approach; aiPackTeamValue = teamValue; aiPackDenialValue = denial; }
        }
        return !float.IsPositiveInfinity(best);
    }

    private bool TryAiRecoveryMonster(Vector2 position, out AiThreat target)
    {
        target = default;
        float best = float.PositiveInfinity;
        foreach (AiThreat candidate in aiThreats)
        {
            if (!candidate.DropsHealthPack || candidate.Health <= 0f) continue;
            float distance = Vector2.Distance(position, candidate.Position);
            if (distance > 8f || !ArenaMap.Clear(position, candidate.Position, ArenaMap.PlayerRadius)) continue;
            if (!MatchArena.Active.PoisonAllowsObjective(candidate.Position)) continue;
            bool unsafeTarget = false;
            foreach (AiThreat other in aiThreats)
            {
                if (other.Monster && other.Id == candidate.Id) continue;
                float separation = Vector2.Distance(candidate.Position, other.Position);
                if (separation < (other.Monster ? 3f : other.Reach + 1.5f)
                    && ArenaMap.Clear(candidate.Position, other.Position))
                { unsafeTarget = true; break; }
            }
            if (unsafeTarget) continue;
            float damage = (AiRoleSkill(EquippedCombat, true)?.enabled == true ? AiRoleSkill(EquippedCombat, true).damage : AiRoleSkill(EquippedCombat, false)?.damage ?? 0f) * ArenaDamageMultiplier;
            float score = distance + Mathf.Ceil(candidate.Health / Mathf.Max(1f, damage)) * .8f
                - (candidate.Id == aiRecoveryMonsterId ? 2.5f : 0f);
            if (score < best) { best = score; target = candidate; }
        }
        aiRecoveryMonsterId = float.IsPositiveInfinity(best) ? 0 : target.Id;
        return !float.IsPositiveInfinity(best);
    }

    private bool AiHealthPackRouteSafe(Vector2 destination)
    {
        Vector2 point = TrialPosition;
        float previousRisk = AiPlayerTactics.Danger(point, aiThreats, .3f);
        for (int sample = 0; sample < 24; sample++)
        {
            if (Vector2.Distance(point, destination) < .8f) return true;
            Vector2 next = Vector2.MoveTowards(point, aiPaths.NextStep(point, destination), 1.5f);
            if (Vector2.Distance(point, next) < .05f) return false;
            float risk = AiPlayerTactics.Danger(next, aiThreats, .3f);
            if (risk > Mathf.Max(.25f, previousRisk - .05f)
                || AiPlayerTactics.ProjectileDanger(next, aiProjectiles, .3f) > .2f) return false;
            point = next;
            previousRisk = risk;
        }
        return false;
    }

    private Vector2 AiRetreatDestination(MatchArena arena)
    {
        Vector2 position = TrialPosition;
        Vector2 escape = AiPlayerTactics.Escape(position, aiThreats);
        Vector2 best = position;
        float bestScore = float.NegativeInfinity;
        for (int index = 0; index < 16; index++)
        {
            float angle = index * Mathf.PI / 8f;
            Vector2 direction = new(Mathf.Cos(angle), Mathf.Sin(angle));
            Vector2 point = position + direction * 6.5f;
            if (!ArenaMap.CanStand(point, ArenaMap.PlayerRadius + .2f)) continue;
            Vector2 step = aiPaths.NextStep(position, point);
            Vector2 approach = Vector2.MoveTowards(position, step, 1.5f);
            float score = Vector2.Dot(direction, escape) * 3f + AiPlayerTactics.Openness(point) * 2f
                - AiPlayerTactics.Danger(point, aiThreats, .5f) * 15f
                - AiPlayerTactics.Danger(approach, aiThreats, .3f) * 8f;
            foreach (NetworkFox teammate in arena.Players)
                if (teammate != this && teammate.ArenaAlive && teammate.ArenaTeam == ArenaTeam)
                    score += Mathf.Clamp01(1f - Vector2.Distance(point, teammate.TrialPosition) / 8f) * .7f;
            if (score > bestScore) { bestScore = score; best = point; }
        }
        return best;
    }

    private static byte AiDirection(Vector2 plane)
    {
        if (plane.sqrMagnitude < .01f) return Neutral;
        Vector2 screen = new(plane.x - plane.y, plane.x + plane.y);
        float threshold = Mathf.Max(Mathf.Abs(screen.x), Mathf.Abs(screen.y)) * .45f;
        return Encode(new Vector2(Mathf.Abs(screen.x) >= threshold ? Mathf.Sign(screen.x) : 0f,
            Mathf.Abs(screen.y) >= threshold ? Mathf.Sign(screen.y) : 0f));
    }

    private struct AiDecisionRecord
    {
        internal double At;
        internal AiDecision Decision;
        internal AiTaskStage Stage;
        internal float Health;
        internal int Shots;
    }
    private readonly AiDecisionRecord[] aiHistory = new AiDecisionRecord[48];
    private int aiHistoryCursor, aiHistoryCount;
    private void RecordAiDecision(double now, float health)
    {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        if (aiReviewPaused) return;
#endif
        aiHistory[aiHistoryCursor] = new AiDecisionRecord
            { At = now, Decision = aiDecision, Stage = aiTaskStage, Health = health, Shots = aiProjectiles.Count };
        aiHistoryCursor = (aiHistoryCursor + 1) % aiHistory.Length;
        aiHistoryCount = Mathf.Min(aiHistoryCount + 1, aiHistory.Length);
    }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
    private static bool showAiDecisions;
    private static int shownAiIndex;
    private bool aiReviewPaused;
    private int aiReviewOffset;
    private Font aiDebugFont;
    private void OnGUI()
    {
        if (!IsServer || !IsAiPlayer || MatchArena.Active == null) return;
        Event evt = Event.current;
        if (evt.type == EventType.KeyDown && evt.keyCode == KeyCode.F8)
        { showAiDecisions = !showAiDecisions; evt.Use(); }
        if (!showAiDecisions) return;
        if (evt.type == EventType.KeyDown && evt.keyCode == KeyCode.F9)
        { shownAiIndex++; evt.Use(); }
        int index = 0, count = 0;
        foreach (NetworkFox player in MatchArena.Active.Players)
            if (player.IsAiPlayer) { if (player == this) index = count; count++; }
        if (count == 0 || index != shownAiIndex % count) return;
        if (aiDebugFont == null) aiDebugFont = GameObject.Find("HUD")?.GetComponent<HudLanguage>()?.ChineseFont;
        Font originalFont = GUI.skin.font;
        if (aiDebugFont != null) GUI.skin.font = aiDebugFont;
        GUILayout.BeginArea(new Rect(12, 130, 420, 440), GUI.skin.box);
        GUILayout.Label($"AI {index + 1}/{count}  F8 显示/隐藏  F9 切换");
        if (GUILayout.Button(aiReviewPaused ? "恢复实时记录" : "暂停记录，查看历史决策"))
        { aiReviewPaused = !aiReviewPaused; aiReviewOffset = 0; }
        if (aiReviewPaused && aiHistoryCount > 0)
            aiReviewOffset = Mathf.RoundToInt(GUILayout.HorizontalSlider(aiReviewOffset, 0, aiHistoryCount - 1));
        AiDecisionRecord reviewed = aiHistoryCount > 0
            ? aiHistory[(aiHistoryCursor - 1 - aiReviewOffset + aiHistory.Length) % aiHistory.Length]
            : new AiDecisionRecord { Decision = aiDecision, Stage = aiTaskStage, Health = ArenaHealth / Mathf.Max(1f, ArenaMaxHealth) };
        AiDecision shown = reviewed.Decision;
        GUILayout.Label($"{(aiReviewPaused ? "历史" : "实时")} {reviewed.At:F1}s  {shown.Goal}/{reviewed.Stage}  HP {reviewed.Health:P0}");
        GUILayout.Label(shown.Reason);
        GUILayout.Label($"进攻 {shown.Fight:F2}  撤离 {shown.Retreat:F2}  血包 {shown.Heal:F2}");
        GUILayout.Label($"打怪回血 {shown.Recover:F2}  支援 {shown.Support:F2}");
        GUILayout.Label($"推进搜索 {shown.Search:F2}");
        GUILayout.Label($"争夺血包 {shown.Contest:F2}");
        GUILayout.Label($"离开毒区 {shown.Zone:F2}   接护盾 {shown.ReceiveShield:F2}");
        if (!string.IsNullOrEmpty(aiShieldAction)) GUILayout.Label(aiShieldAction);
        GUILayout.Label($"当时感知弹丸 {reviewed.Shots}/2  当前累计闪避 {aiDodgeCount}（弹丸 {aiProjectileDodgeCount}）");
        GUILayout.Label($"反应 {aiBalance.reactionDelay:F2}s  走位保持 {aiBalance.movementHold:F2}s");
        GUILayout.Label("最近决策：");
        for (int offset = aiReviewOffset; offset < Mathf.Min(aiReviewOffset + 6, aiHistoryCount); offset++)
        {
            var record = aiHistory[(aiHistoryCursor - 1 - offset + aiHistory.Length) % aiHistory.Length];
            GUILayout.Label($"{record.At:F1}  {record.Decision.Goal}/{record.Stage}  HP {record.Health:P0}  弹丸 {record.Shots}");
        }
        GUILayout.EndArea();
        GUI.skin.font = originalFont;
    }
#endif
}
