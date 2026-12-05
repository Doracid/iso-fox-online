using System;

/// <summary>
/// Handcrafted Witch's Cottage (version 4) default characters built directly from
/// the playtested *001 workshop designs while keeping each character's full sprite art.
/// </summary>
internal static class DefaultWorkshopForms
{
    internal static WorkshopDesign Build(string asset) => asset switch
    {
        "Firefly" => BuildFirefly(),
        "RockDrum" => BuildRockDrum(),
        "WheelMouse" => BuildWheelMouse(),
        "Samurai" => BuildSamurai(),
        "BombCat" => BuildBombCat(),
        "Jellyfish" => BuildJellyfish(),
        _ => null
    };

    private sealed class Builder
    {
        internal readonly WorkshopDesign Design;

        internal Builder(string name, string appearance, float health, float move, int dodgeCount, float dodgeCooldown)
        {
            Design = new WorkshopDesign
            {
                name = name,
                appearance = appearance,
                health = health,
                move = move,
                dodgeCount = dodgeCount,
                dodgeCooldown = dodgeCooldown,
                dodgeConfigured = true,
                rootX = 36f,
                rootY = 180f
            };
        }

        private WorkshopNode Add(int kind, int type, int parent, float x, float y, WorkshopMove parameters = null)
        {
            var node = new WorkshopNode
            {
                id = ++Design.nextNodeId,
                kind = kind,
                type = type,
                parent = parent,
                x = x,
                y = y,
                parameters = parameters ?? WorkshopMove.Defaults(kind, type)
            };
            Design.nodes.Add(node);
            return node;
        }

        internal WorkshopNode Button(int buttonType, float y, float holdSeconds = WorkshopDesign.Hold)
        {
            var p = WorkshopMove.Defaults(1, buttonType);
            p.holdSeconds = holdSeconds;
            return Add(1, buttonType, 0, 240f, y, p);
        }

        internal WorkshopNode Gesture(int buttonId, int gestureType, float y)
            => Add(2, gestureType, buttonId, 430f, y);

        internal WorkshopNode Action(int gestureId, int actionType, float y, Action<WorkshopMove> configure)
        {
            var p = WorkshopMove.Defaults(3, actionType);
            configure?.Invoke(p);
            return Add(3, actionType, gestureId, 620f, y, p);
        }

        internal WorkshopNode Trigger(int attackId, int triggerType, float y, Action<WorkshopMove> configure = null)
        {
            var p = WorkshopMove.Defaults(5, triggerType);
            configure?.Invoke(p);
            return Add(5, triggerType, attackId, 830f, y, p);
        }

        internal WorkshopNode Effect(int triggerId, int effectType, float y, Action<WorkshopMove> configure = null)
        {
            var p = WorkshopMove.Defaults(4, effectType);
            configure?.Invoke(p);
            return Add(4, effectType, triggerId, 1040f, y, p);
        }

        internal WorkshopNode PassiveTrigger(int triggerType, float y, Action<WorkshopMove> configure = null)
        {
            var p = WorkshopMove.Defaults(5, triggerType);
            configure?.Invoke(p);
            return Add(5, triggerType, 0, 240f, y, p);
        }

        internal WorkshopNode PassiveEffect(int triggerId, int effectType, float y, Action<WorkshopMove> configure = null)
        {
            var p = WorkshopMove.Defaults(4, effectType);
            configure?.Invoke(p);
            return Add(4, effectType, triggerId, 450f, y, p);
        }
    }

    // 1. 萤火灯笼（来自 萤火灯笼001）：追踪2连射炙毒射手 · 燃烧 / 累计命中中毒+减速 / 瞄准移动伤害区+易伤契约 / 击败移速增益
    private static WorkshopDesign BuildFirefly()
    {
        var b = new Builder("萤火灯笼", "提着暖黄萤光的纸灯笼精，周身飘散星火余烬", 205f, 1.05f, 3, 2.85f);

        var left = b.Button(0, 75f);
        var lTap = b.Gesture(left.id, 0, 75f);
        var spark = b.Action(lTap.id, 3, 75f, p =>
        {
            p.skillName = "炽焰连珠";
            p.flight = 3; // split
            p.tracking = true;
            p.trackingTarget = 0; // enemy
            p.trackingTurnSpeed = 120f;
            p.rounds = 2;
            p.roundInterval = .12f;
            p.damage = 11f;
            p.cooldown = 1.22f;
            p.range = 15f;
            p.speed = 22f;
            p.radius = .20f;
            p.windup = .12f;
            p.activeSeconds = .10f;
            p.recovery = .18f;
            p.knockback = .12f;
        });
        var sparkHit = b.Trigger(spark.id, WorkshopDesign.Hit, 30f);
        b.Effect(sparkHit.id, 2, 30f, p => { p.tickDamage = 3f; p.interval = .5f; p.effectSeconds = 1.5f; }); // 燃烧

        var sparkEvery = b.Trigger(spark.id, WorkshopDesign.EveryN, 150f, p => { p.triggerCount = 3; });
        b.Effect(sparkEvery.id, 1, 115f, p => { p.tickDamage = 4f; p.interval = .8f; p.effectSeconds = 3.2f; }); // 中毒
        b.Effect(sparkEvery.id, 3, 225f, p => { p.slow = 26f; p.effectSeconds = 1.5f; });                        // 减速

        var right = b.Button(1, 355f);
        var rTap = b.Gesture(right.id, 0, 355f);
        var drift = b.Action(rTap.id, 4, 355f, p =>
        {
            p.skillName = "萤火巡弋";
            p.fieldAtAim = true;
            p.range = 8.2f;
            p.cooldown = 3.9f;
            p.windup = .20f;
            p.activeSeconds = .10f;
            p.recovery = .22f;
        });
        var driftRel = b.Trigger(drift.id, WorkshopDesign.Release, 355f);
        b.Effect(driftRel.id, 13, 310f, p => { p.tickDamage = 5.5f; p.radius = 1.5f; p.interval = .5f; p.effectSeconds = 2.5f; }); // 移动伤害区
        b.Effect(driftRel.id, 29, 430f, p => { p.pactPercent = 32f; p.effectSeconds = 2.4f; });                                    // 易伤契约

        var pKill = b.PassiveTrigger(WorkshopDesign.OnKill, 525f);
        b.PassiveEffect(pKill.id, 18, 525f, p => { p.supportPercent = 30f; p.supportSeconds = 4.5f; p.buffRadius = 4f; }); // 移速增益

        return b.Design;
    }

    // 2. 岩鼓巨人（来自 岩鼓巨人001）：远距瞄准扩散冲击波炮台 · 高伤扩散波 + 易伤契约
    private static WorkshopDesign BuildRockDrum()
    {
        var b = new Builder("岩鼓巨人", "由古老石鼓与苔藓巨岩构成的石巨人，双臂握着重槌", 252f, .95f, 2, 3.3f);

        var left = b.Button(0, 180f);
        var lTap = b.Gesture(left.id, 0, 180f);
        var quake = b.Action(lTap.id, 4, 180f, p =>
        {
            p.skillName = "崩雷震波";
            p.fieldAtAim = true;
            p.range = 15f;
            p.cooldown = 1.7f;
            p.windup = .22f;
            p.activeSeconds = .10f;
            p.recovery = .24f;
        });
        var quakeRel = b.Trigger(quake.id, WorkshopDesign.Release, 180f);
        b.Effect(quakeRel.id, 14, 125f, p => { p.tickDamage = 50f; p.radius = 4.0f; p.effectSeconds = .60f; }); // 扩散冲击波
        b.Effect(quakeRel.id, 29, 250f, p => { p.pactPercent = 35f; p.effectSeconds = 3.0f; });                 // 易伤契约

        return b.Design;
    }

    // 3. 飞轮鼠（来自 飞轮鼠001）：极速巨型回旋飞轮游击手 · 40速大半径回旋轮 + 友军误伤契约
    private static WorkshopDesign BuildWheelMouse()
    {
        var b = new Builder("飞轮鼠", "背着发条齿轮与双翼飞轮的灵巧白鼠游击手", 190f, 1.15f, 3, 2.8f);

        var left = b.Button(0, 180f);
        var lTap = b.Gesture(left.id, 0, 180f);
        var wheel = b.Action(lTap.id, 3, 180f, p =>
        {
            p.skillName = "疾影回旋轮";
            p.flight = 4; // return 回旋
            p.tracking = false;
            p.trackingTarget = 2;
            p.damage = 21f;
            p.cooldown = 1.3f;
            p.range = 10f;
            p.speed = 40f;
            p.radius = .40f;
            p.windup = .12f;
            p.activeSeconds = .10f;
            p.recovery = .18f;
            p.knockback = .14f;
        });
        var wheelRel = b.Trigger(wheel.id, WorkshopDesign.Release, 180f);
        b.Effect(wheelRel.id, 30, 180f); // 友军误伤契约

        return b.Design;
    }

    // 4. 黑甲武士（来自 黑甲武士001）：6.6格瞬步蓄力一刀流居合 · 长按蓄力圆形斩 + 自身瞬移 + 空招反噬
    private static WorkshopDesign BuildSamurai()
    {
        var b = new Builder("黑甲武士", "身穿黑铁具足、头戴金色弯月兜、腰佩长太刀的暗夜武士", 198f, 1.03f, 3, 2.95f);

        var left = b.Button(0, 180f, .35f);
        var lHold = b.Gesture(left.id, 1, 180f);
        var iai = b.Action(lHold.id, 1, 180f, p =>
        {
            p.skillName = "影闪居合";
            p.meleeAction = 5; // charge 蓄力
            p.shape = 1;       // circle 圆形
            p.damage = 115f;
            p.cooldown = 2.0f;
            p.range = 1.85f;
            p.angle = 105f;
            p.radius = .20f;
            p.windup = .34f;
            p.activeSeconds = .14f;
            p.recovery = .24f;
            p.knockback = .36f;
        });
        var iaiRel = b.Trigger(iai.id, WorkshopDesign.Release, 180f);
        b.Effect(iaiRel.id, 5, 115f, p => { p.moveDistance = 6.6f; p.moveDirection = 0; }); // 自身瞬移（含落点预览）
        b.Effect(iaiRel.id, 28, 250f, p => { p.effectSeconds = 3.0f; });                    // 空招反噬契约

        return b.Design;
    }

    // 5. 炸弹猫（来自 炸弹猫001）：高速弹射定时爆弹 + 追踪换位 + 闪避埋雷 · 易伤与友伤双契约
    private static WorkshopDesign BuildBombCat()
    {
        var b = new Builder("炸弹猫", "背着炽热黑球炸弹、尾巴冒着火星的灰斑狸花猫", 200f, 1.06f, 3, 3.05f);

        var left = b.Button(0, 95f);
        var lTap = b.Gesture(left.id, 0, 95f);
        var bounce = b.Action(lTap.id, 3, 95f, p =>
        {
            p.skillName = "惊雷弹跳球";
            p.flight = 2; // ricochet 弹射
            p.damage = 9f;
            p.cooldown = 1.0f;
            p.range = 15f;
            p.speed = 30f;
            p.radius = .30f;
            p.windup = .14f;
            p.activeSeconds = .10f;
            p.recovery = .20f;
            p.knockback = .16f;
        });
        var bounceRel = b.Trigger(bounce.id, WorkshopDesign.Release, 20f);
        b.Effect(bounceRel.id, 29, -35f, p => { p.pactPercent = 50f; p.effectSeconds = 3.0f; }); // 易伤契约
        b.Effect(bounceRel.id, 30, 55f);                                                          // 友军误伤契约

        var bounceHit = b.Trigger(bounce.id, WorkshopDesign.Hit, 155f);
        b.Effect(bounceHit.id, 24, 155f, p => { p.tickDamage = 28f; p.radius = 2.0f; p.effectSeconds = 2.0f; }); // 定时炸弹

        var right = b.Button(1, 315f);
        var rTap = b.Gesture(right.id, 0, 315f);
        var trick = b.Action(rTap.id, 3, 315f, p =>
        {
            p.skillName = "戏法移形弹";
            p.flight = 0;
            p.tracking = true;
            p.trackingTarget = 0; // enemy 追踪敌人
            p.trackingTurnSpeed = 150f;
            p.damage = 1f;
            p.cooldown = 10f;
            p.range = 10.5f;
            p.speed = 19f;
            p.radius = .20f;
            p.windup = .15f;
            p.activeSeconds = .10f;
            p.recovery = .20f;
            p.knockback = .10f;
        });
        var trickHit = b.Trigger(trick.id, WorkshopDesign.Hit, 315f);
        b.Effect(trickHit.id, 7, 315f); // 换位

        var pDodge = b.PassiveTrigger(WorkshopDesign.OnDodge, 465f);
        b.PassiveEffect(pDodge.id, 15, 465f, p => { p.tickDamage = 20f; p.radius = 1.35f; p.effectSeconds = WorkshopMove.TrapLifetime; p.trapDefaultsUpdated = true; }); // 隐形陷阱

        return b.Design;
    }

    // 6. 海月水母（来自 海月水母001）：5秒高频全团大奶双光环辅助 · 治疗50 + 移速30% + 伤害35% + 净化
    private static WorkshopDesign BuildJellyfish()
    {
        var b = new Builder("海月水母", "通体泛着微蓝荧光、触须轻盈飘舞的深海透明水母", 220f, 1.07f, 2, 3.1f);

        var left = b.Button(0, 180f);
        var lTap = b.Gesture(left.id, 0, 180f);
        var hymn = b.Action(lTap.id, 5, 180f, p =>
        {
            p.skillName = "潮汐愈歌";
            p.cooldown = 5.0f;
            p.windup = .16f;
            p.activeSeconds = .10f;
            p.recovery = .20f;
        });
        var hymnRel = b.Trigger(hymn.id, WorkshopDesign.Release, 180f);
        b.Effect(hymnRel.id, 17, 50f, p => { p.healAmount = 50f; p.healRadius = 4.4f; });                                   // 治疗
        b.Effect(hymnRel.id, 18, 145f, p => { p.supportPercent = 30f; p.supportSeconds = 4.5f; p.buffRadius = 4.4f; });     // 移速增益
        b.Effect(hymnRel.id, 19, 240f, p => { p.supportPercent = 35f; p.supportSeconds = 4.5f; p.buffRadius = 4.4f; });     // 伤害增益
        b.Effect(hymnRel.id, 10, 335f);                                                                                      // 净化

        return b.Design;
    }
}
