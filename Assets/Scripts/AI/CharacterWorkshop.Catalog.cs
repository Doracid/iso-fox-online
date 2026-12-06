using System;
using System.Globalization;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

internal sealed partial class CharacterWorkshop
{
    private const int EffectCategoryAll = 0;
    private static readonly string[] EffectCategoryNames = { "全部", "输出", "控制", "位移", "区域", "辅助", "契约" };
    private static readonly Color[] EffectCategoryColors =
    {
        new Color32(204, 166, 241, 255),
        new Color32(242, 166, 99, 255),
        new Color32(122, 184, 245, 255),
        new Color32(111, 220, 232, 255),
        new Color32(124, 217, 166, 255),
        new Color32(200, 162, 244, 255),
        new Color32(226, 98, 122, 255)
    };
    private static readonly Color BadgeRefundColor = new Color32(122, 232, 184, 255);
    private static readonly Color BadgeHighColor = new Color32(255, 162, 122, 255);
    private static readonly Color BadgeNormalColor = new Color32(244, 206, 134, 255);
    private static readonly Color BadgeBgColor = new Color32(18, 27, 48, 244);

    private RectTransform tooltipCard;
    private Image tooltipBar;
    private Text tooltipTitle, tooltipTag, tooltipBody, tooltipHint;
    private readonly Vector3[] tooltipCorners = new Vector3[4];

    private static int EffectCategory(int type) => type switch
    {
        1 or 2 or 4 or 22 or 24 or 41 or 42 or 47 => 1,
        3 or 16 or 21 or 23 or 31 or 32 or 33 or 34 or 35 or 38 or 39 => 2,
        5 or 6 or 7 or 26 => 3,
        11 or 12 or 13 or 14 or 15 or 46 => 4,
        8 or 9 or 10 or 17 or 18 or 19 or 20 or 25 or 36 or 37 or 40 or 43 or 44 or 45 => 5,
        27 or 28 or 29 or 30 => 6,
        _ => 1
    };

    private static Color EffectCategoryColor(int category)
        => (uint)category < (uint)EffectCategoryColors.Length ? EffectCategoryColors[category] : EffectColor;

    private static Color ModuleAccent(int kind, int type) => kind switch
    {
        0 => Gold,
        1 => InputColor,
        2 => GestureColor,
        3 => ActionColor,
        4 => EffectCategoryColor(EffectCategory(type)),
        5 => type >= WorkshopDesign.EveryN ? new Color32(138, 232, 214, 255) : TriggerColor,
        _ => Gold
    };

    private static (string Tag, string Desc, string Hint) ModuleDescription(int kind, int type, bool passive = false)
    {
        int points = SkillPointLimit ?? WorkshopBudget.DefaultLimit;
        var limits = new ArenaCompetitiveLimits(points);
        if (kind == 0)
            return ("角色基础", "设定角色名称、外观与基础生命、移速、闪避次数与闪避冷却；右侧可接「主动按键」和「被动触发」。", $"竞技上限 {points} 点 · 闪避 1–{limits.Dodges} 次 / {limits.MinDodgeCooldown:0.##}–{limits.MaxDodgeCooldown:0.##}s");
        if (kind == 1)
            return ("按键入口", type == 0 ? "鼠标左键技能分支，可再区分短按与长按。" : "鼠标右键技能分支，可再区分短按与长按。", "长按阈值可在节点内调整");
        if (kind == 2)
            return ("按键方式", type == 0 ? "轻点即放，适合高频主力招式。" : "按住超过阈值后释放，可接「蓄力攻击」或副技能。", "1–2 个主动技能不收多技能税");
        if (kind == 3)
        {
            return type switch
            {
                1 => ("近战行动", "近距离扇形、圆形或直刺挥击；展开「更多 +」可切冲刺、连击、招架或蓄力。", "伤害/冷却越高消耗越大"),
                3 => ("远程行动", "发射投射物；展开「更多 +」可切穿透、弹射、分裂、回旋、追踪或连射。", "高速弹加速涨价 · 回旋/弹射的多目标加价按四分之一计入，追踪组合另计"),
                4 => ("区域施法", "不发射弹丸，直接在脚下或瞄准处生成地面区域效果。", "需在「释放时」后连接区域效果"),
                _ => ("辅助施法", "自身或范围辅助招式，适合治疗、护盾、净化、回溯与团队增益。", "需在「释放时」后连接辅助效果")
            };
        }
        if (kind == 5)
        {
            return type switch
            {
                WorkshopDesign.Hit => ("基础触发", "每次直接命中敌方目标时触发后续效果。", "触发频率最高 · 适合常驻附魔"),
                WorkshopDesign.Impact => ("基础触发", "远程弹丸到达终点、撞墙或命中停下时在落点触发。", "适合落点爆炸、陷阱或地面区"),
                WorkshopDesign.Release => ("基础触发", "技能施放瞬间触发；自身增益、地面施法与魔女契约均接在此处。", "每次施放只触发 1 次"),
                WorkshopDesign.Ally => ("基础触发", "技能命中队友时触发，可给队友套盾、位移、换位或安装定时炸弹。", "搭配远程「追踪：队友」更易命中"),
                WorkshopDesign.Catch => ("基础触发", "自追踪回旋弹飞回自己手中时触发，适合回盾、净化、回溯或定时炸弹。", "仅「追踪：自己」远程可用"),
                WorkshopDesign.EveryN => ("条件触发", "命中同一目标累计 N 次时触发（各目标独立计数），N 可自由填写（2–8）。后续每个效果的费用乘以 1/N。", "2 次半价 · 4 次四分之一价 · 8 次八分之一价；基础攻击不打折"),
                WorkshopDesign.LowTargetHp => ("条件触发", "仅在命中血量低于设定比例的目标时触发（10–60%）。", "斩杀/收割专用 · 比常驻命中省点"),
                WorkshopDesign.OnKill => (passive ? "角色被动" : "条件触发",
                    passive ? "角色用任何方式击败敌人时自动触发（无需按键）。" : "该招式击败敌人时触发后续效果。",
                    passive ? "首个被动槽 +4 点 · 内置 0.5s 冷却" : "极省点 · 适合连环爆炸或追击"),
                WorkshopDesign.OnDodge => ("角色被动", "使用 Shift 闪避结束时在落点自动触发，可衔接瞬移、陷阱、定时炸弹或增益。", "按闪避次数与冷却收取主动触发附加费"),
                WorkshopDesign.OnShieldBreak => ("角色被动", "自身护盾被敌人打破时自动反击（需角色拥有「自身护盾」）。", "首个被动槽 +4 点 · 禁止破盾再套盾"),
                WorkshopDesign.LowSelfHp => ("角色被动", "自身血量跌破设定比例时自动保命，阈值与冷却均可自定义。", "首个被动槽 +4 点 · 冷却越长越省点"),
                WorkshopDesign.OnHurtN => ("角色被动", "累计受到敌方直接或范围命中 N 次时自动反击（持续毒伤不计入）。", "首个被动槽 +4 点 · N 越大越省点"),
                _ => ("效果条件", "满足该条件时触发后续效果。", "")
            };
        }
        if (kind == 4)
        {
            return type switch
            {
                1 => ("输出 · 持续", "令目标中毒，按间隔持续扣血，最多 3 层。中毒期间受到治疗降低 30%，减疗不随层数叠加；净化可解除。", "持续输出 · 压制血包、治疗与吸血"),
                2 => ("输出 · 灼烧", "短时间高频灼烧伤害，出伤比中毒更快。", "适合补足连击爆发"),
                3 => ("控制 · 减速", "短暂降低目标移动速度，方便拉扯或追击。", "点数较低 · 泛用软控"),
                4 => ("输出 · 范围", "瞬间引发圆形范围爆炸，伤害高但半径越大越耗点。", $"竞技上限 {limits.BlastDamage:0.#} 伤 / {limits.BlastRadius:0.##} 格半径"),
                5 => ("位移 · 自身", "施法者瞬间朝指定方向位移一段距离。", "机动核心 · 进退灵活"),
                6 => ("位移 · 敌方", "将命中目标强制瞬移一段距离，可拉近或推开。", "受竞技位移保护间隔限制"),
                7 => ("位移 · 互换", "与命中的目标瞬间交换位置，打乱站位极强。", "每次施法最多换位 1 次"),
                8 => ("辅助 · 防御", "给自己施加吸收伤害的护盾；可联动「护盾破碎」被动。", $"竞技护盾时长上限 {limits.ShieldSeconds:0.#} 秒 · 长时护盾温和加价"),
                9 => ("辅助 · 队友", "命中队友时为其施加吸收伤害的护盾。", "搭配「命中队友」使用"),
                10 => ("辅助 · 解控", "立刻清除自己身上的中毒、燃烧、减速、定身、沉重等负面效果。", "低耗神技 · 极克制控制流"),
                11 => ("区域 · 减速", "在地面留下一片减速场，敌方踩入后移速大幅下降。", "封路与风筝利器"),
                12 => ("区域 · 持续", "固定位置周期释放伤害脉冲，持续压制区域内敌人。", "适合配合定身或牵引"),
                13 => ("区域 · 推进", "沿方向缓慢移动的持续伤害区，逼迫对手走位。", "适合中远程压场"),
                14 => ("区域 · 爆发", "由内向外扩散的环形冲击波，离中心越近伤害越高。", "覆盖面积大 · 适合反打"),
                15 => ("区域 · 伏击", "布置地面陷阱，需 1 秒埋藏上膛；敌方可见 1.8 秒后隐形，踩中引爆。", $"全场最多 4 个 · 上限 {limits.TrapDamage:0.#} 伤 / {limits.TrapRadius:0.##} 格"),
                16 => ("控制 · 聚怪", "生成引力场，每隔一段时间把范围内敌人拉向中心。", "适合搭配范围伤害与爆炸"),
                17 => ("辅助 · 回复", "立刻回复范围内自身与队友的生命值。", $"竞技单次上限 {limits.Heal:0.#} HP / {limits.SupportRadius:0.##} 格"),
                18 => ("辅助 · 增益", "提高范围内自身与队友的移动速度。", $"竞技上限 +{limits.Haste * 100:0.#}% / {limits.SupportRadius:0.##} 格"),
                19 => ("辅助 · 增益", "提高范围内自身与队友造成的伤害。", $"竞技上限 +{limits.Power * 100:0.#}% / {limits.SupportRadius:0.##} 格"),
                20 => ("辅助 · 增益", "缩短范围内自身与队友的攻击前后摇与冷却。", $"竞技上限 -{limits.AttackTimeReduction * 100:0.#}% 用时 / {limits.SupportRadius:0.##} 格"),
                21 => ("控制 · 硬控", "将目标定在原地无法移动（但仍可攻击）。", $"竞技单次上限 {limits.RootSeconds:0.##} 秒 · 有保护间隔"),
                22 => ("输出 · 破盾印记", "给目标挂上破碎盾牌标记，自己或队友下次直接命中时引爆，造成「固定伤害 + 此次攻击百分比」额外伤害。", $"队友亦可引爆 · 竞技增伤上限 {limits.MarkRatio * 100:0.#}%"),
                23 => ("控制 · 封移", "施加沉重状态，封锁目标的 Shift 闪避能力。", $"竞技单次上限 {limits.CrippleSeconds:0.##} 秒 · 克制灵巧角色"),
                24 => ("输出 · 延迟", "在敌方、队友或自身安装定时炸弹，引爆造成范围伤害（波及己方造成 35% 伤害，带友军误伤则 100%）；携带者可按 Space 传给范围内最近的人。", $"按 Space 传递 · 上限 {limits.BlastDamage:0.#} 伤"),
                25 => ("辅助 · 续航", "按本次实际直接命中伤害（含引爆标记及伤害增益）回复生命；费用计入这些联动及房间回复上限。", $"竞技上限 {limits.DrainRatio * 100:0.#}% · 单次最多回 {limits.DrainHeal:0.#} HP"),
                26 => ("位移 · 时空", "记下当前位置与血量，数秒后自动传回并按比例返还损失生命。", $"竞技返血上限 {limits.RecallRatio * 100:0.#}% / 最多 {limits.RecallHeal:0.#} HP"),
                27 => ("魔女契约 · 返点", "释放时扣除自身一定比例生命，换取技能点返还；重复血祭会逐次扣血。", $"仅接在「释放时」· 每招最多 {limits.Pacts} 条契约"),
                28 => ("魔女契约 · 返点", "若招式全程未命中敌人，自身受减速并加长冷却；重复契约的反噬时长相加。", "命中即无惩罚 · 考验准度"),
                29 => ("魔女契约 · 返点", "释放后自身短时间进入易伤状态，换取点数返还；不同契约的易伤比例相加。", "时长与易伤越高返点越多"),
                30 => ("魔女契约 · 返点", "该招式会误伤队友与自己并返还点数；重复契约按条数放大误伤伤害。", "仅可用于有伤害的招式"),
                31 => ("控制 · 嘲讽", "强制 AI 转火施法者；真人玩家攻击非嘲讽目标时伤害降低 50%。", "搭配护盾、荆棘或招架极强"),
                32 => ("控制 · 沉默", "封锁主动技能释放并打断蓄力，但不封锁自动被动与闪避。", "克制蓄力大招与主动净化"),
                33 => ("控制 · 霜寒", "拉长目标攻击前后摇并减慢冷却；叠满 3 层或遇潮湿直接转为冰封。", "与迅捷对冲 · 冰系连携核心"),
                34 => ("控制 · 冰封", "短暂冻结无法移动和出招；首次受到重击或爆炸时提前破冰造成 1.5 倍伤害。", "遇灼烧提前融化"),
                35 => ("控制 · 栓系锁链", "将目标栓在地面锚点，越界或瞬移出圈时强行拽回并附加 1 秒定身。", "天克瞬移、换位与回溯"),
                36 => ("辅助 · 破魔驱散", "直接击碎目标护盾并剥离增益，且压制「护盾破碎」被动触发；每驱散 1 项附赠减速。", "护盾流与增益流天敌"),
                37 => ("辅助 · 折光反弹", "开启反射护膜，将命中的敌方远程投射物改写为己方并原路反弹。", "反制远程弹幕与追踪弹"),
                38 => ("控制 · 致盲", "切断追踪弹锁定并使目标远程弹道随机偏折 ±18°。", "克制远程射手与空招反噬"),
                39 => ("控制 · 恐惧", "短暂接管目标移动方向，迫使其背离恐惧源逃跑。", "可恐入陷阱、毒圈或锁链边界"),
                40 => ("辅助 · 潜行", "进入隐身使敌方 AI 与追踪弹脱锁；破隐首击附带额外增伤。", "受范围伤害或持续跳伤会显形"),
                41 => ("元素 · 潮湿导电", "扑灭灼烧并冲刷浸油；遇霜寒直接秒冻，遇脉冲伤害区触发周围导电链跳。", "水电冰催化媒介"),
                42 => ("元素 · 浸油", "令目标移动产生微弱打滑惯性；触碰灼烧或爆炸瞬间引爆油层生成火海。", "油火爆燃催化媒介"),
                43 => ("辅助 · 荆棘反伤", "将受到的直接命中伤害按比例反伤给攻击者（不可借此吸血）。", "专治高速连射与多段连斩"),
                44 => ("辅助 · 灵魂链接", "链接目标按比例平摊伤害，可用于保护队友或恶意连坐。", "双阵营战术路由"),
                45 => ("辅助 · 凝滞金身", "化作无敌雕像，免疫一切伤害、位移与负面状态，期间不可行动。", "硬抗炸弹爆发或分割战场"),
                46 => ("区域 · 磁化", "使目标成为弹道引力源，弯曲周围飞过的远程投射物。", "集火信标或搭配折光吸弹反弹"),
                47 => ("输出 · 疫病传染", "宿主阵亡或贴近同阵营单位时，复制扩散中毒、灼烧、减速、霜寒与易伤。", "反制抱团阵型"),
                _ => ("效果", "为技能附加特殊效果。", "")
            };
        }
        return ("模块", "", "");
    }

    private static bool MatchesSearch(int kind, int type, string query, bool passive = false)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        string trimmed = query.Trim();
        string name = NodeName(kind, type);
        if (name.IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) >= 0) return true;
        var (tag, desc, hint) = ModuleDescription(kind, type, passive);
        return tag.IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) >= 0
            || desc.IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) >= 0
            || hint.IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private void BuildTooltip()
    {
        tooltipCard = Box("模块说明浮窗", sheet, 0, 0, 238, 92, new Color32(17, 25, 45, 248));
        Frame(tooltipCard, FrameEdge);
        var group = tooltipCard.gameObject.AddComponent<CanvasGroup>();
        group.blocksRaycasts = false;
        group.interactable = false;
        tooltipBar = Box("说明色条", tooltipCard, 0, 0, 238, 2, Gold).GetComponent<Image>();
        tooltipTitle = TextAt(tooltipCard, "", 10, 7, 130, 20, 14, Ink);
        tooltipTitle.fontStyle = FontStyle.Bold;
        tooltipTag = TextAt(tooltipCard, "", 132, 7, 96, 20, 11, Gold);
        tooltipTag.alignment = TextAnchor.MiddleRight;
        tooltipBody = TextAt(tooltipCard, "", 10, 30, 218, 42, 12, Ink);
        tooltipBody.alignment = TextAnchor.UpperLeft;
        tooltipBody.lineSpacing = 1.15f;
        tooltipHint = TextAt(tooltipCard, "", 10, 72, 218, 18, 11, Muted);
        tooltipHint.alignment = TextAnchor.UpperLeft;
        tooltipCard.gameObject.SetActive(false);
    }

    private void AttachModuleTooltip(GameObject target, RectTransform anchor, int kind, int type, WorkshopNode placed = null)
    {
        if (!target.TryGetComponent(out EventTrigger events)) events = target.AddComponent<EventTrigger>();
        AddEvent(events, EventTriggerType.PointerEnter, _ => ShowModuleTooltip(anchor, kind, type, placed));
        AddEvent(events, EventTriggerType.PointerExit, _ => HideTooltip());
    }

    private void ShowModuleTooltip(RectTransform anchor, int kind, int type, WorkshopNode placed = null)
    {
        if (tooltipCard == null || anchor == null || dragging) return;
        bool passive = kind == 5 && (placed != null ? placed.parent == 0 : wireArmed ? wireSource == null && wireEvent == 1 : selectedNode == null);
        var (tag, desc, hint) = ModuleDescription(kind, type, passive);
        Color accent = ModuleAccent(kind, type);
        tooltipBar.color = accent;
        tooltipTitle.text = kind == 0 ? "角色" : NodeName(kind, type);
        tooltipTag.text = tag;
        tooltipTag.color = accent;
        tooltipBody.text = desc;

        string liveHint = hint;
        if (placed != null && budget.Details != null)
        {
            if (placed.kind == 3 && budget.Details.NodeCosts.TryGetValue(placed.id, out double selfCost))
            {
                double total = budget.Details.SkillBranchTotals.TryGetValue(placed.id, out double branch) ? branch : selfCost;
                liveHint = $"行动+伤害 {selfCost:0.0} 点 · 本招净计 {total:0.0} 点";
            }
            else if (budget.Details.NodeCosts.TryGetValue(placed.id, out double nodeCost))
            {
                liveHint = nodeCost < 0
                    ? $"当前返还 {(-nodeCost):0.0} 点 · 契约生效中"
                    : $"当前消耗 {nodeCost:0.0} 点 · {hint}";
            }
            else if (placed.parent < 0)
            {
                liveHint = "未连接到角色树 · 当前不计入点数";
            }
        }
        else if (kind == 0 && budget.Details != null)
        {
            liveHint = $"基础属性消耗 {budget.Details.BaseStats:0.0} 点 · {hint}";
        }
        tooltipHint.text = liveHint;
        tooltipHint.color = placed != null && budget.Details != null
            && budget.Details.NodeCosts.TryGetValue(placed.id, out double c) && c < 0
            ? BadgeRefundColor : Muted;

        float bodyHeight = Mathf.Max(22f, Mathf.Ceil(tooltipBody.preferredHeight) + 4f);
        tooltipBody.rectTransform.sizeDelta = new Vector2(218, bodyHeight);
        float hintY = 30f + bodyHeight + 4f;
        tooltipHint.rectTransform.anchoredPosition = new Vector2(10, -hintY);
        float hintHeight = string.IsNullOrEmpty(liveHint) ? 0f : Mathf.Max(16f, Mathf.Ceil(tooltipHint.preferredHeight) + 2f);
        tooltipHint.rectTransform.sizeDelta = new Vector2(218, hintHeight);
        float totalHeight = hintY + hintHeight + 8f;
        tooltipCard.sizeDelta = new Vector2(238, totalHeight);

        anchor.GetWorldCorners(tooltipCorners);
        Vector2 bottomLeft = sheet.InverseTransformPoint(tooltipCorners[0]);
        Vector2 topRight = sheet.InverseTransformPoint(tooltipCorners[2]);
        float left = bottomLeft.x - sheet.rect.xMin;
        float right = topRight.x - sheet.rect.xMin;
        float top = sheet.rect.yMax - topRight.y;
        float x = right + 10 + 238 <= Width - 8 ? right + 10 : left - 238 - 10;
        x = Mathf.Clamp(x, 8, Width - 246);
        float y = Mathf.Clamp(top, CanvasY + 4, Height - 52 - totalHeight);
        tooltipCard.anchoredPosition = new Vector2(x, -y);
        tooltipCard.SetAsLastSibling();
        if (tutorialCard != null && tutorialCard.gameObject.activeSelf) tutorialCard.SetAsLastSibling();
        tooltipCard.gameObject.SetActive(true);
    }

    private void HideTooltip()
    {
        if (tooltipCard != null) tooltipCard.gameObject.SetActive(false);
    }
}
