using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

[Serializable]
internal sealed class WorkshopDesign
{
    internal const float Hold = .35f;
    internal const float CanvasLimit = 100000f;
    internal const int MaxNodes = 42;
    internal const int DefaultDodgeCount = 3, MaxDodgeCount = 6;
    internal const float DefaultDodgeCooldown = 3f;
    internal static readonly string[] Bindings = { "左键短按", "左键长按", "右键短按", "右键长按" };
    internal const int Hit = 0, Impact = 1, Release = 2, Ally = 3, Catch = 4,
        EveryN = 5, LowTargetHp = 6, OnKill = 7, OnDodge = 8, OnShieldBreak = 9, LowSelfHp = 10, OnHurtN = 11;
    public string name = "", appearance = "";
    public bool appearanceOnly;
    public float health = MatchArena.FullHealth, move = 1f;
    public int dodgeCount = DefaultDodgeCount;
    public float dodgeCooldown = DefaultDodgeCooldown;
    public bool dodgeConfigured;
    public List<WorkshopNode> nodes = new();
    public int nextNodeId;
    public float rootX = 300, rootY = 235;

    internal int DodgeCount => dodgeConfigured
        ? Mathf.Clamp(dodgeCount, 0, MaxDodgeCount)
        : dodgeCount > 0 ? Mathf.Clamp(dodgeCount, 0, MaxDodgeCount) : DefaultDodgeCount;
    internal float DodgeCooldown => dodgeCooldown > 0f ? dodgeCooldown : DefaultDodgeCooldown;

    internal WorkshopNode FindNode(int id) => nodes.Find(node => node.id == id);
    internal bool AppearanceOnly => nodes?.Count == 0;
    internal float HoldFor(int button) => nodes.Find(node => node.kind == 1 && node.parent == 0 && node.type == button)?.parameters.holdSeconds ?? Hold;

    internal string Connect(int source, WorkshopNode child)
    {
        string issue = ConnectionIssue(source, child);
        if (issue == null) child.parent = source;
        return issue;
    }

    internal string ConnectionIssue(int source, WorkshopNode child)
    {
        var parent = FindNode(source);
        int parentKind = source == 0 ? 0 : parent?.kind ?? -1;
        if (parentKind < 0)
            return "请依次连接角色、按键、按法、攻击、效果条件和效果。";
        bool validEdge = child.kind switch
        {
            1 => parentKind == 0,
            2 => parentKind == 1,
            3 => parentKind == 2,
            5 => parentKind is 0 or 3,
            4 => parentKind == 5,
            _ => false
        };
        if (!validEdge)
            return "请依次连接角色、按键、按法、攻击、效果条件和效果。";
        if (child.kind == 5)
        {
            if (!AllowsTrigger(parentKind, parent, child.type))
                return "该节点不能连接此效果条件。";
            WorkshopNode attack = parentKind == 3 ? parent : null;
            int previousParent = child.parent;
            child.parent = source;
            bool childrenOk = true;
            foreach (WorkshopNode effect in nodes)
                if (effect.kind == 4 && effect.parent == child.id && !AllowsEffect(child, attack, effect.type))
                { childrenOk = false; break; }
            child.parent = previousParent;
            if (!childrenOk)
                return "该效果条件已连接的效果与此节点不兼容。";
        }
        if (child.kind == 4)
        {
            WorkshopNode attack = parent.parent > 0 ? FindNode(parent.parent) : null;
            if (!AllowsEffect(parent, attack, child.type))
                return "这个效果条件不能连接该效果。";
        }
        if (nodes.Exists(node => node.id != child.id && node.parent == source
            && (child.kind == 3 || node.kind == child.kind && node.type == child.type)))
            return "这个分支已经有相同模块。";
        return null;
    }

    internal static bool AllowsTrigger(int parentKind, WorkshopNode parent, int triggerType)
    {
        if (parentKind == 0)
            return triggerType is OnKill or OnDodge or OnShieldBreak or LowSelfHp or OnHurtN;
        if (parentKind != 3 || parent == null) return false;
        if (parent.type is 4 or 5) return triggerType == Release;
        if (triggerType is Hit or Release or Ally or EveryN or LowTargetHp or OnKill) return true;
        if (parent.type == 3 && triggerType == Impact) return true;
        if (parent.type == 3 && triggerType == Catch && parent.parameters.tracking && parent.parameters.trackingTarget == 2) return true;
        return false;
    }

    internal static bool AllowsEffect(WorkshopNode triggerNode, WorkshopNode attackNode, int effect)
    {
        if (triggerNode == null || triggerNode.kind != 5) return false;
        int trigger = triggerNode.type;
        bool field = effect == 4 || effect is >= 11 and <= 16;
        bool selfUtility = effect is 5 or 8 or 10 or 24 or 26 or >= 17 and <= 20
            or 31 or 37 or 40 or 43 or 44 or 45 or 46;
        if (triggerNode.parent == 0)
        {
            // Character-level passives: allow self utilities & area counters, forbid shield-on-shield-break loop.
            if (trigger == OnShieldBreak && effect == 8) return false;
            return field || selfUtility;
        }
        int action = attackNode?.type ?? 1;
        if (trigger == Release)
        {
            if (action == 4) return field || effect is 27 or 29 or 30;
            if (action == 5) return selfUtility || effect is 27 or 29;
            return field || selfUtility || effect is 27 or 28 or 29 or 30;
        }
        return trigger switch
        {
            Hit or EveryN or LowTargetHp => field || effect is 1 or 2 or 3 or 5 or 6 or 7 or 21 or 22 or 23 or 24 or 25
                or 31 or 32 or 33 or 34 or 35 or 36 or 38 or 39 or 41 or 42 or 44 or 45 or 46 or 47,
            Impact => field || effect == 5,
            Ally => effect is 5 or 6 or 7 or 24 or 44 or 45 || action == 3 && effect == 9,
            Catch => effect is 5 or 8 or 10 or 24 or 26 or 37 or 40 or 43,
            OnKill => field || selfUtility,
            _ => false
        };
    }

    internal bool GraphValid()
    {
        if (nodes == null || nodes.Count > MaxNodes || nextNodeId < 0
            || !Number(rootX, -CanvasLimit, CanvasLimit) || !Number(rootY, -CanvasLimit, CanvasLimit)
            || !Number(health, .001f, float.MaxValue) || !Number(move, 0, float.MaxValue)
            || dodgeCount < 0 || dodgeCount > MaxDodgeCount
            || dodgeCooldown != 0f && !Number(dodgeCooldown, .4f, 20f))
            return false;
        var seen = new HashSet<int>();
        foreach (WorkshopNode node in nodes)
            if (node?.parameters == null || node.id <= 0 || node.id > nextNodeId || !seen.Add(node.id)
                || node.kind is < 1 or > 5 || node.parent < -1
                || !Number(node.x, -CanvasLimit, CanvasLimit) || !Number(node.y, -CanvasLimit, CanvasLimit)
                || node.kind == 1 && !Number(node.parameters.holdSeconds, .08f, 3)
                || node.parameters.extraPort is not (0 or Ally or Catch)
                || (node.kind <= 2 ? node.type is < 0 or > 1
                    : node.kind == 3 ? node.type is not (1 or 3 or 4 or 5)
                    : node.kind == 5 ? node.type < 0 || node.type >= WorkshopMove.Triggers.Length
                    : node.type <= 0 || node.type >= WorkshopMove.Effects.Length))
                return false;
        foreach (WorkshopNode node in nodes)
            if (node.parent >= 0 && ConnectionIssue(node.parent, node) != null)
                return false;
        return true;
    }

    internal FormAttack[] Resolve(out string issue) => Resolve(out issue, out _);

    internal FormAttack[] Resolve(out string issue, out FormMechanic[] passives)
    {
        var attacks = new FormAttack[4];
        passives = Array.Empty<FormMechanic>();
        issue = "请检查节点连接及数值。";
        if (!GraphValid()) return attacks;
        var used = new HashSet<int>();
        bool hasSelfShield = false;
        foreach (WorkshopNode attack in nodes)
        {
            if (attack.kind != 3) continue;
            WorkshopNode gesture = FindNode(attack.parent);
            WorkshopNode button = gesture == null ? null : FindNode(gesture.parent);
            if (button == null || button.parent != 0) continue;
            int slot = button.type * 2 + gesture.type;
            bool ranged = attack.type is 3 or 4;
            WorkshopMove p = attack.parameters;
            if (!Number(p.damage, 0, float.MaxValue) || !Number(p.cooldown, .001f, float.MaxValue)
                || !Number(p.range, .001f, float.MaxValue) || !Number(p.speed, .001f, float.MaxValue)
                || !Number(p.angle, 0, 360) || !Number(p.radius, .001f, float.MaxValue)
                || !Number(p.windup, 0, float.MaxValue) || !Number(p.recovery, 0, float.MaxValue)
                || !Number(p.knockback, 0, float.MaxValue) || p.skillName?.Length > 32
                || !Number(p.activeSeconds, 0, 1.2f) || p.meleeAction is < 0 or > 5 || p.shape is < 0 or > 2
                || p.flight is < 0 or > 4 || p.trackingTarget is < 0 or > 2 || p.rounds is < 0 or > 12
                || !Number(p.roundInterval, 0, 1f) || !Number(p.trackingTurnSpeed, 0, 1080f)
                || !Number(p.dashDistance, 0, 1.8f))
                return attacks;
            var effects = new List<FormMechanic>();
            foreach (WorkshopNode triggerNode in nodes)
            {
                if (triggerNode.kind != 5 || triggerNode.parent != attack.id) continue;
                int triggerEffects = 0;
                foreach (WorkshopNode effect in nodes)
                {
                    if (effect.kind != 4 || effect.parent != triggerNode.id) continue;
                    var mechanic = effect.parameters.Mechanic(effect.type, triggerNode);
                    mechanic.WorkshopNodeId = effect.id;
                    mechanic.WorkshopTriggerNodeId = triggerNode.id;
                    try { mechanic.Validate(ranged); }
                    catch (InvalidDataException) { issue = WorkshopMove.Effects[effect.type] + "的数值无效。"; return attacks; }
                    effects.Add(mechanic);
                    if (mechanic.Visual == FormVisual.shield && !mechanic.IsAllyShield) hasSelfShield = true;
                    used.Add(effect.id);
                    triggerEffects++;
                }
                if (triggerEffects > 0) used.Add(triggerNode.id);
            }
            bool projectile = attack.type == 3;
            bool tracking = projectile && p.tracking;
            if (tracking && p.trackingTarget == 1 && !effects.Exists(effect => effect.HitsAlly))
            {
                issue = "追踪队友需要连接「命中队友」效果条件及效果。";
                return attacks;
            }
            if (attack.type == 4 && !effects.Exists(effect => effect.IsField))
            {
                issue = "请为地面施法连接「释放时」及至少一个区域效果。";
                return attacks;
            }
            if (attack.type == 5 && !effects.Exists(effect => !effect.IsPact))
            {
                issue = "请为辅助施法连接「释放时」及至少一个效果。";
                return attacks;
            }
            if (effects.Exists(effect => effect.Visual == FormVisual.friendlyfire)
                && !((attack.type is 1 or 3 && p.damage > 0f) || effects.Exists(effect => effect.damage > 0f)))
            {
                issue = "友军误伤只能用于可造成伤害的技能。";
                return attacks;
            }
            string action = attack.type == 1 ? WorkshopMove.MeleeActions[p.meleeAction] : "normal";
            string flight = !ranged ? null : !projectile ? "straight" : tracking
                ? p.trackingTarget == 2 ? "return" : "homing" : WorkshopMove.Flights[p.flight];
            var skill = new FormAttack
            {
                enabled = true, name = string.IsNullOrWhiteSpace(p.skillName) ? Bindings[slot] : p.skillName.Trim(),
                action = action, flight = flight, shape = WorkshopMove.Shapes[p.shape],
                windup = p.windup, active = p.activeSeconds > 0 ? p.activeSeconds : action == "multi" ? .32f : .10f,
                recovery = p.recovery, cooldown = p.cooldown,
                damage = attack.type is 4 or 5 ? 0 : p.damage, distance = p.range, reach = p.range, speed = p.speed,
                radius = p.radius, angle = p.angle, knockback = p.knockback, limitedRange = projectile, effects = effects.ToArray(),
                tracking = tracking, trackingTarget = tracking ? WorkshopMove.TrackingTargets[p.trackingTarget] : null,
                trackingTurnSpeed = p.trackingTurnSpeed, pierce = flight == "pierce",
                aimedImpact = projectile && !tracking && p.aimedImpact && flight is "straight" or "pierce",
                fieldOnly = attack.type == 4, fieldAtAim = attack.type == 4 && p.fieldAtAim,
                WorkshopUtility = attack.type == 5, WorkshopNodeId = attack.id, strikes = Mathf.Clamp(p.rounds, 2, 12),
                dashDistance = action == "dash" ? p.dashDistance : 0f,
                burstCount = projectile && p.rounds >= 2 ? p.rounds : 0,
                burstInterval = p.roundInterval > 0 ? p.roundInterval : .12f
            };
            if (action == "charge" && gesture.type != 1)
            {
                issue = "蓄力攻击需要接在「长按」之后。";
                return attacks;
            }
            if (!Number(skill.Duration, .001f, float.MaxValue)) return attacks;
            skill.PrepareWorkshop();
            attacks[slot] = skill;
            used.Add(attack.id);
            used.Add(gesture.id);
            used.Add(button.id);
        }

        var passiveList = new List<FormMechanic>();
        bool needsShieldForPassive = false, needsDodgeForPassive = false;
        foreach (WorkshopNode triggerNode in nodes)
        {
            if (triggerNode.kind != 5 || triggerNode.parent != 0) continue;
            int triggerEffects = 0;
            foreach (WorkshopNode effect in nodes)
            {
                if (effect.kind != 4 || effect.parent != triggerNode.id) continue;
                var mechanic = effect.parameters.Mechanic(effect.type, triggerNode);
                mechanic.WorkshopNodeId = effect.id;
                mechanic.WorkshopTriggerNodeId = triggerNode.id;
                try { mechanic.Validate(false, passive: true); }
                catch (InvalidDataException) { issue = WorkshopMove.Effects[effect.type] + "的数值无效。"; return attacks; }
                passiveList.Add(mechanic);
                if (mechanic.Visual == FormVisual.shield && !mechanic.IsAllyShield) hasSelfShield = true;
                used.Add(effect.id);
                triggerEffects++;
            }
            if (triggerEffects > 0)
            {
                used.Add(triggerNode.id);
                if (triggerNode.type == OnShieldBreak) needsShieldForPassive = true;
                if (triggerNode.type == OnDodge) needsDodgeForPassive = true;
            }
        }
        if (needsShieldForPassive && !hasSelfShield)
        {
            issue = "「护盾破碎」被动需要角色拥有至少一个「自身护盾」效果。";
            return attacks;
        }
        if (needsDodgeForPassive && DodgeCount <= 0)
        {
            issue = "「闪避后」被动需要角色拥有至少 1 次闪避次数。";
            return attacks;
        }
        passives = passiveList.ToArray();
        issue = used.Count != nodes.Count ? "还有未接完的模块，可继续连接或删除。" : null;
        return attacks;
    }

    internal bool ValidName => !string.IsNullOrWhiteSpace(name) && new StringInfo(name.Trim()).LengthInTextElements <= 16
        && name.IndexOfAny(new[] { '\r', '\n' }) < 0 && appearance != null && appearance.Length <= 200;

    internal WorkshopDesign Copy() => JsonUtility.FromJson<WorkshopDesign>(JsonUtility.ToJson(this));

    internal static WorkshopDesign ReadDraft(string json)
    {
        var draft = JsonUtility.FromJson<WorkshopDesign>(json);
        draft?.UpgradeDraft();
        return draft;
    }

    internal void UpgradeDraft()
    {
        if (!dodgeConfigured && dodgeCount == 0 && dodgeCooldown == 0f)
        {
            dodgeCount = DefaultDodgeCount;
            dodgeCooldown = DefaultDodgeCooldown;
            dodgeConfigured = true;
        }
        UpgradeTrapDefaults();
        UpgradeLegacyTriggers();
    }

    internal void UpgradeTrapDefaults()
    {
        if (nodes == null) return;
        foreach (WorkshopNode node in nodes)
        {
            if (node == null || node.kind != 4 || node.type != 15 ||
                node.parameters is not WorkshopMove trap || trap.trapDefaultsUpdated) continue;
            if (trap.effectSeconds == 5f && trap.radius == 1f && trap.tickDamage == 12f)
                trap.effectSeconds = WorkshopMove.TrapLifetime;
            trap.trapDefaultsUpdated = true;
        }
    }

    internal void UpgradeLegacyTriggers()
    {
        if (nodes == null || nodes.Count == 0) return;
        var created = new Dictionary<(int AttackId, int Port), WorkshopNode>();
        var toAdd = new List<WorkshopNode>();
        foreach (WorkshopNode node in nodes)
        {
            if (node == null || node.kind != 4 || node.parent <= 0) continue;
            WorkshopNode parent = FindNode(node.parent);
            if (parent == null || parent.kind != 3) continue;
            int port = node.parameters?.Port ?? Hit;
            if (!created.TryGetValue((parent.id, port), out WorkshopNode triggerNode))
            {
                triggerNode = new WorkshopNode
                {
                    id = ++nextNodeId,
                    kind = 5,
                    type = port,
                    parent = parent.id,
                    x = parent.x + 208f,
                    y = node.y,
                    parameters = WorkshopMove.Defaults(5, port)
                };
                created[(parent.id, port)] = triggerNode;
                toAdd.Add(triggerNode);
            }
            node.parent = triggerNode.id;
            if (node.x < triggerNode.x + 180f) node.x = triggerNode.x + 208f;
        }
        if (toAdd.Count > 0) nodes.AddRange(toAdd);
    }

    internal static WorkshopDesign FromLegacy(string name, FormCombat combat)
    {
        var clean = new StringInfo(name ?? "角色");
        var draft = new WorkshopDesign
        {
            name = clean.LengthInTextElements > 16 ? clean.SubstringByTextElements(0, 16) : clean.String,
            health = combat.MaxHealth, move = combat.MoveMultiplier, rootX = 15, rootY = 80
        };
        for (int button = 0; button < 2; button++)
        {
            bool ranged = button == 1;
            FormAttack skill = ranged ? combat.ranged : combat.melee;
            if (skill?.enabled != true) continue;
            float y = 42f + 245f * button;
            WorkshopNode Add(int kind, int type, int parent, float offset = 0)
            {
                var node = new WorkshopNode
                    { id = ++draft.nextNodeId, kind = kind, type = type, parent = parent,
                        x = kind * 140 + 12, y = y + offset, parameters = new() };
                draft.nodes.Add(node);
                return node;
            }
            WorkshopNode key = Add(1, button, 0);
            WorkshopNode gesture = Add(2, skill.ActionVisual == FormVisual.charge ? 1 : 0, key.id);
            WorkshopNode attack = Add(3, ranged ? skill.fieldOnly ? 4 : 3 : 1, gesture.id);
            attack.parameters = new WorkshopMove
            {
                skillName = skill.name?.Length > 32 ? skill.name.Substring(0, 32) : skill.name,
                range = ranged ? skill.fieldOnly && skill.distance <= 0 ? 7f : Mathf.Max(.001f, skill.distance) : skill.reach,
                speed = ranged ? Mathf.Max(.001f, skill.speed) : 12f,
                radius = Mathf.Max(.001f, skill.radius), damage = skill.damage,
                angle = skill.angle, cooldown = skill.cooldown, windup = skill.windup,
                recovery = skill.recovery, knockback = skill.knockback,
                activeSeconds = Mathf.Clamp(skill.active, 0, 1.2f),
                meleeAction = Mathf.Max(0, Array.IndexOf(WorkshopMove.MeleeActions, skill.action)),
                shape = Mathf.Max(0, Array.IndexOf(WorkshopMove.Shapes, skill.shape)),
                flight = Mathf.Max(0, Array.IndexOf(WorkshopMove.Flights, skill.flight)),
                tracking = skill.TracksTargets || skill.TracksSelf,
                trackingTarget = skill.TracksSelf ? 2 : skill.TracksAllies ? 1 : 0,
                trackingTurnSpeed = Mathf.Clamp(skill.trackingTurnSpeed, 0, 1080f),
                aimedImpact = skill.aimedImpact, fieldAtAim = skill.fieldAtAim,
                rounds = Mathf.Clamp(ranged ? skill.burstCount : skill.strikes, 0, 12),
                roundInterval = Mathf.Clamp(skill.burstInterval, 0, 1f),
                dashDistance = Mathf.Clamp(skill.dashDistance, 0, 1.8f)
            };
            int count = 0;
            int nodeLimit = MaxNodes - (button == 0 && combat.ranged?.enabled == true ? 3 : 0);
            foreach (FormMechanic effect in skill.effects ?? Array.Empty<FormMechanic>())
            {
                int type = effect.Visual switch
                {
                    FormVisual.poison => 1, FormVisual.burn => 2, FormVisual.slow => 3, FormVisual.blast => 4,
                    FormVisual.blink => effect.target == "self" ? 5 : 6, FormVisual.swap => 7,
                    FormVisual.shield => effect.IsAllyShield ? 9 : 8, FormVisual.cleanse => 10,
                    FormVisual.ground => 11, FormVisual.pulse => 12, FormVisual.moving => 13, FormVisual.wave => 14,
                    FormVisual.trap => 15, FormVisual.pull => 16, FormVisual.heal => 17, FormVisual.haste => 18,
                    FormVisual.power => 19, FormVisual.quick => 20, FormVisual.root => 21, FormVisual.mark => 22,
                    FormVisual.cripple => 23, FormVisual.bomb => 24, FormVisual.drain => 25, FormVisual.recall => 26,
                    FormVisual.bloodpact => 27, FormVisual.whiffbacklash => 28, FormVisual.vulnerable => 29,
                    FormVisual.friendlyfire => 30, _ => 0
                };
                int port = effect.IsAllyShield ? Ally : effect.trigger switch
                {
                    "release" => Release, "impact" => Impact, "ally" => Ally, "catch" => Catch,
                    "everyN" => EveryN, "lowTargetHp" => LowTargetHp, "onKill" => OnKill, _ => Hit
                };
                if (type == 0 || !AllowsTrigger(3, attack, port) || draft.nodes.Count >= nodeLimit - 1)
                    continue;
                WorkshopNode triggerNode = draft.nodes.Find(n => n.kind == 5 && n.parent == attack.id && n.type == port);
                if (triggerNode == null)
                {
                    triggerNode = new WorkshopNode
                    {
                        id = ++draft.nextNodeId, kind = 5, type = port, parent = attack.id,
                        x = 4 * 140 + 12, y = y + 128f * count, parameters = WorkshopMove.Defaults(5, port)
                    };
                    if (port == EveryN && effect.triggerCount >= 2) triggerNode.parameters.triggerCount = effect.triggerCount;
                    if (port == LowTargetHp && effect.triggerParam > 0f) triggerNode.parameters.triggerParam = effect.triggerParam * 100f;
                    draft.nodes.Add(triggerNode);
                }
                if (!AllowsEffect(triggerNode, attack, type)
                    || draft.nodes.Exists(node => node.kind == 4 && node.parent == triggerNode.id && node.type == type))
                    continue;
                var node = new WorkshopNode
                {
                    id = ++draft.nextNodeId, kind = 4, type = type, parent = triggerNode.id,
                    x = 5 * 140 + 36, y = y + 128f * count++, parameters = new WorkshopMove
                    {
                        tickDamage = type is 8 or 9 ? effect.strength : effect.damage,
                        interval = effect.interval, radius = type == 14 ? effect.radius * 3f : effect.radius,
                        effectSeconds = effect.duration, slow = 100 * effect.strength,
                        moveDirection = effect.moveDirection, moveDistance = effect.strength,
                        trapDefaultsUpdated = type == 15,
                        supportPercent = type is >= 18 and <= 20
                            ? 100f * (type == 20 ? 1f - ArenaSupportRules.TimeScale(effect.strength) : effect.strength) : 0f,
                        supportSeconds = type is >= 18 and <= 20 ? effect.duration : 0f,
                        healAmount = type == 17 ? effect.HealAmount : 0f,
                        healRadius = type == 17 ? effect.radius : 0f,
                        buffRadius = type is >= 18 and <= 20 ? effect.radius : 0f,
                        drainPercent = type == 25 ? 100f * effect.strength : 0f,
                        markPercent = type == 22 ? 100f * effect.strength : 0f,
                        recallHealPercent = type == 26 ? 100f * effect.strength : 0f,
                        pactPercent = type is 27 or 29 ? 100f * effect.strength : 0f
                    }
                };
                draft.nodes.Add(node);
            }
        }
        return draft;
    }
    private static bool Number(float value, float min, float max) => FormMechanic.Within(value, min, max);
}

[Serializable]
internal sealed class WorkshopMove
{
    internal const float BasicMeleeDamage = 16f;
    internal const float TrapLifetime = 18f;
    private const float ProjectileRange = 15f;
    internal static readonly string[] Triggers = { "命中敌方", "弹丸末端", "释放时", "命中队友", "回到自己",
        "累计命中", "目标低血", "击败敌人", "闪避后", "护盾破碎", "自身低血", "受击累计" };
    internal static readonly string[] TriggerKinds = { "hit", "impact", "release", "ally", "catch",
        "everyN", "lowTargetHp", "onKill", "onDodge", "onShieldBreak", "lowSelfHp", "onHurtN" };
    internal static readonly string[] Effects = { "", "中毒", "燃烧", "减速", "爆炸", "自身瞬移", "命中者瞬移",
        "换位", "自身护盾", "队友护盾", "净化", "减速地面", "脉冲伤害区", "移动伤害区", "扩散冲击波", "陷阱",
        "牵引", "治疗", "移速增益", "伤害增益", "攻速增益", "定身", "标记", "沉重", "定时炸弹", "吸血", "回溯",
        "血祭", "空招反噬", "破绽印记", "友军误伤",
        "嘲讽", "沉默", "霜寒", "冰封", "栓系锁链", "破魔驱散", "折光反弹",
        "致盲", "恐惧", "潜行", "潮湿导电", "浸油", "荆棘反伤", "灵魂链接", "凝滞金身", "磁化", "疫病传染" };
    internal static readonly string[] MeleeActions = { "normal", "dash", "multi", "delayed", "parry", "charge" };
    internal static readonly string[] Shapes = { "sector", "circle", "thrust" };
    internal static readonly string[] Flights = { "straight", "pierce", "ricochet", "split", "return" };
    internal static readonly string[] TrackingTargets = { "enemy", "ally", "self" };
    public string skillName;
    public float damage = 8, cooldown = .65f, range = 1.7f, speed = 12, radius = .2f, angle = 94;
    public float windup = .11f, recovery = .17f, knockback;
    public float tickDamage = 2, interval = 1, effectSeconds = 2, slow = 25;
    public float holdSeconds = WorkshopDesign.Hold;
    public bool terminal, onRelease, tracking, aimedImpact, fieldAtAim, trapDefaultsUpdated;
    public int extraPort, moveDirection, trackingTarget, meleeAction, shape, flight, rounds;
    public float trackingTurnSpeed, moveDistance, dashDistance, activeSeconds, roundInterval;
    public float supportPercent, supportSeconds, healAmount, healRadius, buffRadius;
    public float drainPercent, markPercent, recallHealPercent, pactPercent;
    public int triggerCount;
    public float triggerParam, triggerCooldown;
    internal int Port => extraPort != 0 ? extraPort : terminal ? WorkshopDesign.Impact : onRelease ? WorkshopDesign.Release : WorkshopDesign.Hit;
    internal float DrainPercent => drainPercent != 0f ? drainPercent : 30f;
    internal float PactPercent(int type) => pactPercent != 0f ? pactPercent : type == 27 ? 10f : 35f;
    internal int TriggerCount => triggerCount >= 2 ? triggerCount : 3;
    internal float TriggerHpPercent(int type) => triggerParam != 0f ? triggerParam : type == WorkshopDesign.LowTargetHp ? 35f : 40f;
    internal float TriggerCooldown => triggerCooldown != 0f ? triggerCooldown : 12f;
    internal float SupportPercent(int type) => supportPercent != 0f ? supportPercent : Mathf.Round(100f *
        ArenaSupportRules.DefaultFraction(type switch
        {
            18 => FormVisual.haste, 19 => FormVisual.power, _ => FormVisual.quick
        }));
    internal float SupportSeconds => supportSeconds != 0f ? supportSeconds : ArenaSupportRules.BuffSeconds;
    internal float HealAmount => healAmount != 0f ? healAmount : supportPercent != 0f
        ? supportPercent / 100f * ArenaSupportRules.LegacyHealReferenceHealth : ArenaSupportRules.DefaultHealAmount;
    internal float HealRadius => healRadius != 0f ? healRadius : ArenaSupportRules.HealRadius;
    internal float BuffRadius => buffRadius != 0f ? buffRadius : ArenaSupportRules.BuffRadius;

    internal void SetPort(int port)
    {
        terminal = port == WorkshopDesign.Impact;
        onRelease = port == WorkshopDesign.Release;
        extraPort = port is WorkshopDesign.Ally or WorkshopDesign.Catch ? port : 0;
    }

    internal FormMechanic Mechanic(int type, WorkshopNode triggerNode = null)
    {
        string kind = type switch
        {
            1 => "poison", 2 => "burn", 3 => "slow", 4 => "blast", 5 or 6 => "blink", 7 => "swap",
            8 or 9 => "shield", 10 => "cleanse", 11 => "ground", 12 => "pulse", 13 => "moving",
            14 => "wave", 15 => "trap", 16 => "pull", 17 => "heal", 18 => "haste",
            19 => "power", 20 => "quick", 21 => "root", 22 => "mark", 23 => "cripple",
            24 => "bomb", 25 => "drain", 26 => "recall", 27 => "bloodpact",
            28 => "whiffbacklash", 29 => "vulnerable", 30 => "friendlyfire",
            31 => "taunt", 32 => "silence", 33 => "chill", 34 => "freeze", 35 => "tether",
            36 => "purge", 37 => "reflect", 38 => "blind", 39 => "fear", 40 => "stealth",
            41 => "conductive", 42 => "oiled", 43 => "thorns", 44 => "soul_link",
            45 => "stasis", 46 => "magnetize", 47 => "contagion", _ => "friendlyfire"
        };
        int triggerType = triggerNode != null ? triggerNode.type : Port;
        string triggerKind = type == 9 ? "hit"
            : triggerType >= 0 && triggerType < TriggerKinds.Length ? TriggerKinds[triggerType] : "hit";
        WorkshopMove tp = triggerNode?.parameters;
        bool isSelfCastTrigger = triggerKind is "release" or "catch" or "onKill" or "onDodge" or "onShieldBreak" or "lowSelfHp" or "onHurtN";
        return new FormMechanic
        {
            kind = kind, trigger = triggerKind,
            triggerCount = triggerType is WorkshopDesign.EveryN or WorkshopDesign.OnHurtN ? (tp?.TriggerCount ?? 3) : 0,
            triggerParam = triggerType is WorkshopDesign.LowTargetHp or WorkshopDesign.LowSelfHp
                ? (tp?.TriggerHpPercent(triggerType) ?? 35f) / 100f : 0f,
            triggerCooldown = triggerType == WorkshopDesign.LowSelfHp ? (tp?.TriggerCooldown ?? 12f) : 0f,
            target = type switch
            {
                5 or 8 or 26 or 27 or 28 or 29 or 30 or 37 or 40 or 43 => "self",
                6 or 7 => "hit",
                9 => "ally",
                24 or 44 or 45 => triggerKind == "ally" ? "ally" : isSelfCastTrigger ? "self" : null,
                46 => isSelfCastTrigger ? "self" : null,
                _ => null
            },
            moveDirection = moveDirection,
            duration = type is 4 or 5 or 6 or 7 or 10 or 17 or 25 or 27 or 30 or 36 ? 0 :
                type is >= 18 and <= 20 ? SupportSeconds : effectSeconds,
            interval = type is 1 or 2 or 12 or 13 or 16 ? interval : 0,
            radius = type == 17 ? HealRadius : type is >= 18 and <= 20 ? BuffRadius : type == 14 ? radius / 3f
                : type == 35 ? (radius > 0f ? radius : 3.2f)
                : type == 46 ? (radius > 0f ? radius : 3.5f)
                : type == 47 ? (radius > 0f ? radius : 2.5f)
                : radius,
            damage = type is 1 or 2 or 4 or 12 or 13 or 14 or 15 or 22 or 24 ? tickDamage : 0,
            healAmount = type == 17 ? HealAmount : 0f,
            strength = type switch
            {
                3 or 11 => slow / 100f,
                5 or 6 or 16 => moveDistance,
                8 or 9 => tickDamage,
                18 or 19 => SupportPercent(type) / 100f,
                20 => ArenaSupportRules.AttackRateBonus(SupportPercent(type) / 100f),
                22 => markPercent / 100f,
                25 => DrainPercent / 100f,
                26 => recallHealPercent / 100f,
                27 or 29 => PactPercent(type) / 100f,
                33 => (slow > 0f ? slow : 30f) / 100f,
                40 => Mathf.Clamp(supportPercent, 0f, 50f) / 100f,
                43 => (supportPercent > 0f ? supportPercent : 35f) / 100f,
                44 => (supportPercent > 0f ? supportPercent : 50f) / 100f,
                _ => 0
            }
        };
    }

    internal static WorkshopMove Defaults(int kind, int type)
    {
        if (kind == 3)
        {
            return type switch
            {
                3 => ProjectilePreset(0, false, 0, false),
                4 => new WorkshopMove { skillName = "地面施法", damage = 0f, range = 6.5f, cooldown = 3.2f,
                    windup = .25f, activeSeconds = .10f, recovery = .27f },
                5 => new WorkshopMove { skillName = "辅助施法", damage = 0f, cooldown = 8f,
                    windup = .18f, activeSeconds = .10f, recovery = .22f },
                _ => MeleePreset(0)
            };
        }
        if (kind == 5)
        {
            return type switch
            {
                WorkshopDesign.EveryN or WorkshopDesign.OnHurtN => new WorkshopMove { triggerCount = 3 },
                WorkshopDesign.LowTargetHp => new WorkshopMove { triggerParam = 35f },
                WorkshopDesign.LowSelfHp => new WorkshopMove { triggerParam = 40f, triggerCooldown = 12f },
                _ => new WorkshopMove()
            };
        }
        if (kind != 4) return new WorkshopMove();
        return type switch
        {
            1 => new WorkshopMove { tickDamage = 2, interval = 1, effectSeconds = 4 },
            2 => new WorkshopMove { tickDamage = 3, interval = .5f, effectSeconds = 1.5f },
            3 => new WorkshopMove { slow = 20, effectSeconds = 1.25f },
            4 => new WorkshopMove { tickDamage = 8, radius = 1.4f },
            5 => new WorkshopMove { moveDistance = 2.5f },
            6 => new WorkshopMove { moveDistance = 1.75f },
            8 => new WorkshopMove { tickDamage = 18, effectSeconds = 2.5f },
            9 => new WorkshopMove { tickDamage = 20, effectSeconds = 3 },
            11 => new WorkshopMove { slow = 25, radius = 2f, effectSeconds = 3 },
            12 => new WorkshopMove { tickDamage = 4, radius = 1.7f, interval = .5f, effectSeconds = 2 },
            13 => new WorkshopMove { tickDamage = 3, radius = 1.45f, interval = .5f, effectSeconds = 2 },
            14 => new WorkshopMove { tickDamage = 12, radius = 3.6f, effectSeconds = .6f },
            15 => new WorkshopMove { tickDamage = 28, radius = 1.4f, effectSeconds = TrapLifetime, trapDefaultsUpdated = true },
            16 => new WorkshopMove { moveDistance = .5f, radius = 2.1f, interval = .4f, effectSeconds = 1.6f },
            21 => new WorkshopMove { effectSeconds = .55f },
            22 => new WorkshopMove { tickDamage = 6, markPercent = 20f, effectSeconds = 3.0f },
            23 => new WorkshopMove { effectSeconds = 1.4f },
            24 => new WorkshopMove { tickDamage = 24, radius = 1.9f, effectSeconds = 1.8f },
            25 => new WorkshopMove { drainPercent = 30f },
            26 => new WorkshopMove { effectSeconds = 2.2f, recallHealPercent = 20f },
            27 => new WorkshopMove { pactPercent = 10f },
            28 => new WorkshopMove { effectSeconds = 1.2f },
            29 => new WorkshopMove { pactPercent = 35f, effectSeconds = 2.4f },
            30 => new WorkshopMove(),
            31 => new WorkshopMove { effectSeconds = 2.2f, radius = 4.5f },
            32 => new WorkshopMove { effectSeconds = 1.4f },
            33 => new WorkshopMove { slow = 30f, effectSeconds = 2.4f },
            34 => new WorkshopMove { effectSeconds = 1.0f },
            35 => new WorkshopMove { effectSeconds = 3.0f, radius = 3.2f },
            36 => new WorkshopMove(),
            37 => new WorkshopMove { effectSeconds = 1.2f },
            38 => new WorkshopMove { effectSeconds = 2.0f },
            39 => new WorkshopMove { effectSeconds = 1.1f },
            40 => new WorkshopMove { effectSeconds = 2.5f, supportPercent = 20f },
            41 => new WorkshopMove { effectSeconds = 4.0f },
            42 => new WorkshopMove { effectSeconds = 4.0f },
            43 => new WorkshopMove { effectSeconds = 3.0f, supportPercent = 35f },
            44 => new WorkshopMove { effectSeconds = 4.0f, supportPercent = 50f },
            45 => new WorkshopMove { effectSeconds = 2.0f },
            46 => new WorkshopMove { effectSeconds = 3.0f, radius = 3.5f },
            47 => new WorkshopMove { effectSeconds = 4.5f, radius = 2.5f },
            _ => new WorkshopMove()
        };
    }

    private static WorkshopMove MeleePreset(int mode) => mode switch
    {
        1 => Melee(15f, .95f, 1.55f, .16f, .13f, .22f, .30f, 1.2f),
        2 => Melee(19f, 1.0f, 1.65f, .14f, .36f, .20f, .10f, strikes: 3),
        3 => Melee(20f, 1.15f, 2.1f, .40f, .12f, .25f, .22f),
        4 => Melee(14f, 1.4f, 1.55f, .26f, .10f, .26f, .25f),
        5 => Melee(28f, 1.3f, 1.85f, .16f, .14f, .29f, .42f),
        _ => Melee(BasicMeleeDamage, .72f, 1.7f, .12f, .10f, .18f, .28f)
    };

    private static WorkshopMove Melee(float damage, float cooldown, float range, float windup, float active,
        float recovery, float knockback, float dashDistance = 0f, int strikes = 0)
        => new()
        {
            skillName = "挥击", damage = damage, cooldown = cooldown, range = range, windup = windup,
            activeSeconds = active, recovery = recovery, knockback = knockback, dashDistance = dashDistance,
            rounds = strikes, angle = 90f, radius = .20f
        };

    private static WorkshopMove ProjectilePreset(int flight, bool tracking, int target, bool burst)
    {
        var (damage, cooldown, speed, turnSpeed) = (tracking, target, flight) switch
        {
            (true, 1, _) => (0f, 2.6f, 18f, 540f),
            (true, 2, _) => (8f, 1.2f, 20f, 0f),
            (true, _, _) => (9f, 1.05f, 20f, 120f),
            (false, _, 1) => (10f, .95f, 22f, 0f),
            (false, _, 2) => (9f, 1.1f, 22f, 0f),
            (false, _, 3) => (9f, 1.05f, 21f, 0f),
            (false, _, 4) => (9f, 1.1f, 20f, 0f),
            _ => (12f, .90f, 22f, 0f)
        };
        return new WorkshopMove
        {
            skillName = "投射", damage = burst ? Mathf.Round(damage * .55f) : damage,
            cooldown = burst ? cooldown + .45f : cooldown, range = ProjectileRange, speed = speed,
            trackingTurnSpeed = turnSpeed, windup = .15f, activeSeconds = .10f, recovery = .20f,
            knockback = tracking && target == 1 ? 0f : .16f, radius = .18f, roundInterval = .10f
        };
    }

    internal void ChangeMeleeAction(int nextAction)
    {
        WorkshopMove previous = MeleePreset(meleeAction), next = MeleePreset(nextAction);
        ApplyUneditedPreset(previous, next);
        if (rounds == previous.rounds) rounds = next.rounds;
        meleeAction = nextAction;
    }

    internal void ChangeProjectileMode(int nextFlight, bool nextTracking, int nextTarget, int nextRounds)
    {
        ApplyUneditedPreset(ProjectilePreset(flight, tracking, trackingTarget, rounds >= 2),
            ProjectilePreset(nextFlight, nextTracking, nextTarget, nextRounds >= 2));
        flight = nextFlight;
        tracking = nextTracking;
        trackingTarget = nextTarget;
        rounds = nextRounds;
    }

    private void ApplyUneditedPreset(WorkshopMove previous, WorkshopMove next)
    {
        ReplaceDefault(ref damage, previous.damage, next.damage);
        ReplaceDefault(ref cooldown, previous.cooldown, next.cooldown);
        ReplaceDefault(ref range, previous.range, next.range);
        ReplaceDefault(ref speed, previous.speed, next.speed);
        ReplaceDefault(ref windup, previous.windup, next.windup);
        ReplaceDefault(ref activeSeconds, previous.activeSeconds, next.activeSeconds);
        ReplaceDefault(ref recovery, previous.recovery, next.recovery);
        ReplaceDefault(ref knockback, previous.knockback, next.knockback);
        ReplaceDefault(ref dashDistance, previous.dashDistance, next.dashDistance);
        ReplaceDefault(ref trackingTurnSpeed, previous.trackingTurnSpeed, next.trackingTurnSpeed);
    }

    private static void ReplaceDefault(ref float value, float previous, float next)
    {
        if (Mathf.Approximately(value, previous)) value = next;
    }
}

[Serializable]
internal sealed class WorkshopNode
{
    public int id, kind, type, parent;
    public float x, y;
    public WorkshopMove parameters;
}

internal static class WorkshopAtlas
{
    // Project the monster's square footprint into the 45° yaw, 30° elevation playfield view.
    internal const float WhiteboxWidth = ArenaView.MonsterSide * 1.41421356f;
    internal const float WhiteboxFootDepth = ArenaView.MonsterSide * .35355339f;
    private static byte[] whiteboxArt;

    internal static byte[] Make(WorkshopDesign design, byte[] art = null)
    {
        design.Resolve(out string issue);
        if (!design.ValidName || issue != null)
            throw new InvalidDataException("角色草稿尚未完成。");
        bool whitebox = art == null;
        art ??= Whitebox();
        if (!FormAtlas.ValidHeader(art)) throw new InvalidDataException("外观图集无效。");
        FormCombat source = FormCombat.Read(art);
        var packedDesign = design.Copy();
        packedDesign.appearanceOnly = packedDesign.AppearanceOnly;
        var combat = new FormCombat
        {
            version = 4, workshop = packedDesign, workshopWhitebox = whitebox, melee = new(), ranged = new(),
            workshopMeleeArt = source?.version == 4 ? source.workshopMeleeArt : source?.melee,
            workshopRangedArt = source?.version == 4 ? source.workshopRangedArt : source?.ranged
        };
        byte[] data = Encoding.UTF8.GetBytes(JsonUtility.ToJson(combat));
        using var stream = new MemoryStream();
        stream.Write(art, 0, 8);
        for (int pos = 8; pos <= art.Length - 12;)
        {
            int size = FormAtlas.PngDimension(art, pos), tag = FormAtlas.PngDimension(art, pos + 4);
            if (size < 0 || size > art.Length - pos - 12) break;
            if (tag == 0x49454E44 && size == 0 && pos + 12 == art.Length)
            {
                WriteChunk(stream, data);
                stream.Write(art, pos, 12);
                return stream.ToArray();
            }
            if (tag != 0x66634D62) stream.Write(art, pos, size + 12);
            pos += size + 12;
        }
        throw new InvalidDataException("外观 PNG 不完整。");
    }

    private static void WriteChunk(Stream stream, byte[] data)
    {
        void UInt(uint value)
        {
            for (int shift = 24; shift >= 0; shift -= 8) stream.WriteByte((byte)(value >> shift));
        }
        uint crc = uint.MaxValue;
        void Byte(byte value)
        {
            stream.WriteByte(value);
            crc ^= value;
            for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 1 ? 0xEDB88320u : 0u);
        }
        UInt((uint)data.Length);
        foreach (byte value in Encoding.ASCII.GetBytes("fcMb")) Byte(value);
        foreach (byte value in data) Byte(value);
        UInt(~crc);
    }

    internal static byte[] Whitebox() => whiteboxArt ??= BuildWhitebox();

    private static byte[] BuildWhitebox()
    {
        var texture = new Texture2D(FormAtlas.FoxWidth, FormAtlas.FoxHeight, TextureFormat.RGBA32, false);
        try
        {
            var pixels = new Color32[texture.width * texture.height];
            const int cell = FormAtlas.Cell;
            const int left = 8, center = 26, right = 44, bottom = 7;
            float pixelsPerUnit = (right - left + 1) / WhiteboxWidth;
            int halfTop = Mathf.RoundToInt(WhiteboxFootDepth * pixelsPerUnit);
            float height = 2f * WhiteboxFootDepth + ArenaView.MonsterHeight * .8660254f;
            int top = bottom + Mathf.RoundToInt(height * pixelsPerUnit) - 1;
            for (int frame = 0; frame < FormAtlas.FoxColumns; frame++)
            {
                var body = new Color32[cell * cell];
                int lift = frame is 3 or 4 ? 2 : 0;
                int crown = Mathf.Min(cell - 2, top + lift - (frame is 2 or 5 ? 2 : 0));
                int floor = bottom + lift;
                int rim = crown - halfTop, front = rim - halfTop, baseSide = floor + halfTop;
                PaintFace(body, new Color32(162, 148, 183, 255),
                    new(left, rim), new(center, front), new(center, floor), new(left, baseSide));
                PaintFace(body, new Color32(211, 196, 219, 255),
                    new(center, front), new(right, rim), new(right, baseSide), new(center, floor));
                PaintFace(body, new Color32(255, 242, 218, 255),
                    new(center, crown), new(right, rim), new(center, front), new(left, rim));

                for (int row = 0; row < FormAtlas.FoxRows; row++)
                for (int y = 0; y < cell; y++)
                    Array.Copy(body, y * cell, pixels, (row * cell + y) * texture.width + frame * cell, cell);
            }
            texture.SetPixels32(pixels);
            texture.Apply();
            return texture.EncodeToPNG();

            void PaintFace(Color32[] body, Color32 color, params Vector2Int[] corners)
            {
                for (int y = 0; y < cell; y++)
                for (int x = 0; x < cell; x++)
                {
                    bool inside = true;
                    for (int edge = 0; edge < corners.Length; edge++)
                    {
                        Vector2Int from = corners[edge];
                        Vector2Int delta = corners[(edge + 1) % corners.Length] - from;
                        if (delta.x * (y - from.y) <= delta.y * (x - from.x)) continue;
                        inside = false;
                        break;
                    }
                    if (inside) body[y * cell + x] = color;
                }
            }
        }
        finally { FormAtlas.DestroyOwned(texture); }
    }
}
