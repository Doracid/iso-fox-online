using UnityEngine;
using UnityEngine.UI;

internal sealed partial class CharacterWorkshop
{
    private enum Lesson
    {
        Name, Appearance, LeftButton, Pan, Zoom, LeftTap, Melee, Damage,
        RightButton, RightTap, Ranged, RangedTrigger, Poison, DeletePoison, Burn, Preview, Generate, Whitebox
    }

    private enum WitchExpression { Gentle, Praise, Playful }

    private const float GuideWidth = 430f, GuideMinHeight = 124f;
    private const float GuideTextTop = 42f, GuideTextBottom = 15f;
    private readonly Vector3[] guideCorners = new Vector3[4];
    private RawImage guideArrow;
    private Texture2D guideArrowAtlas;
    private RawImage tutorialPortrait;
    private Texture2D gentlePortrait, praisePortrait, playfulPortrait;
    private RectTransform tutorialCard, tutorialPointer, tutorialName, tutorialAppearance, tutorialFit, tutorialWhitebox;
    private Text tutorialTitle, tutorialHint;
    private WorkshopDesign personalDraft, tutorialDraft;
    private bool tutorialDoneThisRoom, tutorialAppearanceDone, tutorialZoomed, tutorialPoisonDeleted, tutorialGenerationStarted;
    private float tutorialPanDistance;
    private int tutorialPoisonTarget, tutorialAppearanceFirstFrame;
    private Lesson tutorialStep;

    private bool Teaching => tutorialCard != null && tutorialCard.gameObject.activeSelf;

    internal void StartCottageTutorial()
    {
        if (tutorialDoneThisRoom || Teaching || PlayerPrefs.GetInt(FormWorkshop.CottageUnlockedPreference, 0) == 1) return;
        if (saveWhen > 0) SaveDraft();
        personalDraft = design;
        tutorialDraft ??= new WorkshopDesign();
        LoadWorkshopDraft(tutorialDraft);

        if (tutorialCard == null)
        {
            tutorialPointer = Box("女巫指引箭头", sheet, 0, 0, 0, 0);
            RectTransform art = Box("像素指引", tutorialPointer, 0, 0, 32, 24);
            art.anchorMin = art.anchorMax = Vector2.zero;
            art.pivot = new Vector2(1f, .5f);
            art.anchoredPosition = Vector2.zero;
            guideArrow = art.gameObject.AddComponent<RawImage>();
            guideArrow.raycastTarget = false;
            guideArrowAtlas = CreateGuideArrow();
            guideArrow.texture = guideArrowAtlas;
            tutorialCard = Box("女巫教学", sheet, 0, 0, GuideWidth, GuideMinHeight, Panel);
            Frame(tutorialCard, FrameEdge);
            RectTransform marker = Box("教学标记", tutorialCard, 0, 0, 3, 0, Gold);
            marker.anchorMin = Vector2.zero;
            marker.offsetMin = Vector2.zero;
            marker.offsetMax = new Vector2(3f, 0f);
            tutorialPortrait = Box("女巫正脸", tutorialCard, 10, 15, 91, 91).gameObject.AddComponent<RawImage>();
            tutorialPortrait.raycastTarget = false;
            gentlePortrait = Resources.Load<Texture2D>("WorkshopWitchPortraitGentle");
            praisePortrait = Resources.Load<Texture2D>("WorkshopWitchPortraitJoy");
            playfulPortrait = Resources.Load<Texture2D>("WorkshopWitchPortraitWink");
            tutorialTitle = TextAt(tutorialCard, "", 112, 10, 218, 24, 17, Gold);
            tutorialTitle.fontStyle = FontStyle.Bold;
            tutorialHint = TextAt(tutorialCard, "", 112, GuideTextTop, 300, 0, 16, Ink);
            tutorialHint.rectTransform.anchorMin = Vector2.zero;
            tutorialHint.rectTransform.offsetMin = new Vector2(112f, GuideTextBottom);
            tutorialHint.rectTransform.offsetMax = new Vector2(412f, -GuideTextTop);
            tutorialHint.alignment = TextAnchor.UpperLeft;
            MakeButton(tutorialCard, "跳过教学", 333, 10, 83, 24, DismissCottageTutorial, out _);
        }
        tutorialPointer.SetAsLastSibling();
        tutorialCard.SetAsLastSibling();
        tutorialCard.gameObject.SetActive(true);
        tutorialAppearanceFirstFrame = Time.frameCount;
        UpdateCottageTutorial();
    }

    private void CheckAppearanceClick(Vector2 screen)
    {
        if (!Teaching || tutorialStep != Lesson.Appearance || tutorialAppearanceFirstFrame == Time.frameCount ||
            !design.ValidName || GameAudio.SettingsOpen)
            return;

        GameObject hit = WorkshopHitAt(screen);
        if (hit == null || (hit.transform != tutorialAppearance && !hit.transform.IsChildOf(tutorialAppearance)))
            tutorialAppearanceDone = true;
    }

    private void UpdateCottageTutorial()
    {
        if (!Teaching) return;

        WorkshopNode left = TutorialChild(0, 1, 0);
        WorkshopNode leftTap = TutorialChild(left?.id, 2, 0);
        WorkshopNode melee = TutorialChild(leftTap?.id, 3, 1);
        WorkshopNode right = TutorialChild(0, 1, 1);
        WorkshopNode rightTap = TutorialChild(right?.id, 2, 0);
        WorkshopNode ranged = TutorialChild(rightTap?.id, 3, 3);
        WorkshopNode rangedHit = TutorialChild(ranged?.id, 5, WorkshopDesign.Hit);
        WorkshopNode poison = TutorialChild(rangedHit?.id, 4, 1);
        WorkshopNode burn = TutorialChild(rangedHit?.id, 4, 2);
        tutorialPoisonTarget = poison?.id ?? 0;

        if (!design.ValidName || tutorialName.GetComponent<InputField>().isFocused && !tutorialAppearanceDone)
            Guide(Lesson.Name, "给角色起个名字", "来，先给这个小家伙取个名字。填好后，点一下输入框外面让我看看。", tutorialName);
        else if (!tutorialAppearanceDone)
            Guide(Lesson.Appearance, "想象它的模样", "真棒，名字很好听。想写写它的外观吗？填好点一下输入框外面让我看看。", tutorialAppearance, WitchExpression.Praise);
        else if (left == null)
            GuideLink(Lesson.LeftButton, "接上左键", "试试从「角色」右侧「主动按键」端口按住左键，拖到空白处松开，再选「左键」。", 0, 0, "左键");
        else if (tutorialPanDistance < 45f)
            Guide(Lesson.Pan, "试着拖动画布", "不错！按住画布空白处拖一小段，面板就会移动哦。", viewport, WitchExpression.Praise);
        else if (!tutorialZoomed)
            Guide(Lesson.Zoom, "滚动鼠标滚轮", "把鼠标放在画布上滚一下，节点会变大变小。", null);
        else if (leftTap == null)
            GuideLink(Lesson.LeftTap, "加上短按", "给「左键」连上「短按」节点试试吧。", left.id, 0, "短按");
        else if (melee == null && TutorialChild(leftTap.id, 3, 3) is WorkshopNode wrongLeft)
            Guide(Lesson.Melee, "换成近战攻击", "这条线接到远程了。按鼠标右键删掉它，再从「短按」接上「近战攻击」。", nodeRects[wrongLeft.id]);
        else if (melee == null)
            GuideLink(Lesson.Melee, "接上近战攻击", "不错！再接上「近战攻击」。", leftTap.id, 0, "近战攻击", WitchExpression.Praise);
        else if (melee.parameters.damage <= WorkshopMove.BasicMeleeDamage)
            Guide(Lesson.Damage, "给挥击加一点力",
                $"把近战攻击的「伤害」调高一点，比如从 {WorkshopMove.BasicMeleeDamage:0} 改成 {WorkshopMove.BasicMeleeDamage + 3f:0}。打架可别客气。\n\n"
                + "但数值不能太高，要时刻注意右边炉子上的技能点哦。耗光的话，生成的角色就不能参与竞技模式的战斗了。自由模式没有技能点限制。",
                nodeRects[melee.id].Find("伤害输入") as RectTransform, WitchExpression.Playful);
        else if (right == null)
            GuideLink(Lesson.RightButton, "再接一条右键分支", "真棒！也把「右键」加上吧。", 0, 0, "右键", WitchExpression.Praise);
        else if (rightTap == null)
            GuideLink(Lesson.RightTap, "右键也用短按", "从「右键」拉线，选「短按」。", right.id, 0, "短按", WitchExpression.Praise);
        else if (ranged == null && TutorialChild(rightTap.id, 3, 1) is WorkshopNode wrongRight)
            Guide(Lesson.Ranged, "换成远程攻击", "这不行吧，右键删掉这个近战模块，再接「远程攻击」。", nodeRects[wrongRight.id]);
        else if (ranged == null)
            GuideLink(Lesson.Ranged, "接上远程攻击", "继续接「远程攻击」。", rightTap.id, 0, "远程攻击");
        else if (rangedHit == null)
            GuideLink(Lesson.RangedTrigger, "接上效果条件", "不错！从远程攻击的「效果条件」端口拉线，选「命中敌方」。", ranged.id, 0, "命中敌方", WitchExpression.Praise);
        else if (!tutorialPoisonDeleted && poison == null)
            GuideLink(Lesson.Poison, "给命中敌方加中毒", "很好！再从「命中敌方」的「效果」端口拉线，选「中毒」。", rangedHit.id, 0, "中毒", WitchExpression.Praise);
        else if (poison != null)
            Guide(Lesson.DeletePoison, "用右键删除中毒", "「中毒」是个可怕的效果呢。试试右键点一下把它删掉。", nodeRects[poison.id], WitchExpression.Playful);
        else if (burn == null)
            GuideLink(Lesson.Burn, "把效果换成燃烧", "真棒。再从「命中敌方」拉线，这次选「燃烧」。", rangedHit.id, 0, "燃烧", WitchExpression.Praise);
        else if (!tutorialGenerationStarted && range.UsedButtons != 3)
            Guide(Lesson.Preview, "试一试两个技能", "在「技能预览」，试一下角色技能吧。可以移动和攻击哦~",
                showPreview ? range.Area : previewToggle.transform.parent as RectTransform);
        else if (!tutorialGenerationStarted)
            Guide(Lesson.Generate, "让角色现出原形", "两招都放出来了，真棒！点右下角「角色生成」，接下来就交给我吧。", (RectTransform)generate.transform, WitchExpression.Praise);
        else
            Guide(Lesson.Whitebox, "保存白盒，出去试玩", "点「保存白盒」把设计放进角色库，之后可复制到工坊继续修改。想出去试试就点「试玩白盒」。形态做好后会直接加到你身上的。额，我尽快。", tutorialWhitebox, WitchExpression.Playful);
    }

    private WorkshopNode TutorialChild(int? parent, int kind, int type) =>
        parent.HasValue ? design.nodes.Find(node => node.parent == parent && node.kind == kind && node.type == type) : null;

    private void GuideLink(Lesson step, string title, string hint, int source, int trigger, string choice,
        WitchExpression expression = WitchExpression.Gentle)
    {
        RectTransform target = wireMenu != null && ArmedPort == source && wireEvent == trigger
            ? (wireMenuItems != null ? wireMenuItems.Find(choice) : wireMenu.Find(choice)) as RectTransform
            : nodeRects[source].Find("输出端口" + trigger) as RectTransform;
        Guide(step, title, hint, target, expression);
    }

    private void Guide(Lesson step, string title, string hint, RectTransform target,
        WitchExpression expression = WitchExpression.Gentle)
    {
        if (step == Lesson.Appearance && tutorialStep != step)
            tutorialAppearanceFirstFrame = Time.frameCount;
        tutorialStep = step;
        tutorialTitle.text = title;
        tutorialPortrait.texture = expression switch
        {
            WitchExpression.Praise => praisePortrait,
            WitchExpression.Playful => playfulPortrait,
            _ => gentlePortrait
        };
        bool offscreen = target != null && target.IsChildOf(viewport) && !BoundsInSheet(viewport).Contains(BoundsInSheet(target).center);
        if (offscreen)
        {
            hint = step == Lesson.RightButton
                ? "先点上方「适配画布」找到人物节点。"
                : "先点上方「适配画布」找回目标。\n" + hint;
            target = tutorialFit;
        }
        tutorialHint.text = hint;
        float guideHeight = Mathf.Max(GuideMinHeight, GuideTextTop + Mathf.Ceil(tutorialHint.preferredHeight) + GuideTextBottom);
        tutorialCard.sizeDelta = new Vector2(GuideWidth, guideHeight);

        Rect targetBounds = target == null ? default : target == viewport ? CanvasGuideSpot() : BoundsInSheet(target);
        Rect upper = new(CanvasX + 12, CanvasY + 12, GuideWidth, guideHeight);
        Rect lower = new(CanvasX + 12, CanvasY + CanvasHeight - guideHeight - 12, GuideWidth, guideHeight);
        int Score(Rect position)
        {
            int value = target != null && position.Overlaps(targetBounds) ? 100 : 0;
            if (wireMenu != null && position.Overlaps(BoundsInSheet(wireMenu))) value += 25;
            foreach (RectTransform card in nodeRects.Values)
                if (position.Overlaps(BoundsInSheet(card))) value++;
            return value;
        }
        Rect place = Score(upper) <= Score(lower) ? upper : lower;
        tutorialCard.anchoredPosition = new Vector2(place.x, -place.y);
        tutorialPointer.gameObject.SetActive(target != null);
        if (target == null)
            return;

        Vector2 center = targetBounds.center;
        bool fromAbove = center.y > 82 && (center.y >= place.center.y || center.y > Height - 95);
        Vector2 tip = new(center.x, fromAbove ? targetBounds.yMin - 5 : targetBounds.yMax + 5);
        tutorialPointer.anchoredPosition = new Vector2(tip.x, -tip.y);
        tutorialPointer.localRotation = Quaternion.Euler(0, 0, fromAbove ? -90 : 90);
        bool bright = (Time.unscaledTimeAsDouble * 3d % 2d) >= 1d;
        guideArrow.uvRect = new Rect(bright ? .5f : 0f, 0f, .5f, 1f);
        guideArrow.rectTransform.anchoredPosition = Vector2.left * (bright ? 0f : 4f);
    }

    private static Texture2D CreateGuideArrow()
    {
        string[] rows =
        {
            "....s...........",
            "...s.....xx.....",
            "....s....xax....",
            ".........xhax...",
            "....xxxxxxhhax..",
            "..xahhhhhhhhax..",
            ".xahhhhhhhhhhhax",
            "..xaaaaaaahhax..",
            "....xxxxxxhax...",
            ".........xax....",
            "...s.....xx.....",
            "................"
        };
        const int width = 16, height = 12;
        var texture = new Texture2D(width * 2, height, TextureFormat.RGBA32, false)
        {
            name = "女巫指引两帧", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp
        };
        var pixels = new Color32[width * 2 * height];
        for (int frame = 0; frame < 2; frame++)
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            pixels[(height - y - 1) * width * 2 + frame * width + x] = rows[y][x] switch
            {
                'x' => new Color32(46, 33, 63, 255),
                'a' => new Color32(220, 147, 74, 255),
                'h' => frame == 0 ? new Color32(255, 212, 131, 255) : new Color32(255, 239, 180, 255),
                's' when frame == 1 => new Color32(232, 177, 255, 255),
                _ => default
            };
        }
        texture.SetPixels32(pixels);
        texture.Apply(false, true);
        return texture;
    }

    private Rect CanvasGuideSpot()
    {
        Rect canvasBounds = BoundsInSheet(viewport);
        for (int row = 1; row <= 3; row++)
        {
            Rect spot = new(canvasBounds.xMin + canvasBounds.width * .73f, canvasBounds.yMin + row * canvasBounds.height / 4f, 18, 18);
            bool occupied = false;
            foreach (RectTransform card in nodeRects.Values)
                if (BoundsInSheet(card).Overlaps(spot)) { occupied = true; break; }
            if (!occupied) return spot;
        }
        return new Rect(canvasBounds.xMax - 52, canvasBounds.yMax - 72, 18, 18);
    }

    private Rect BoundsInSheet(RectTransform rect)
    {
        rect.GetWorldCorners(guideCorners);
        Vector2 bottomLeft = sheet.InverseTransformPoint(guideCorners[0]);
        Vector2 topRight = sheet.InverseTransformPoint(guideCorners[2]);
        return new Rect(bottomLeft.x - sheet.rect.xMin, sheet.rect.yMax - topRight.y,
            topRight.x - bottomLeft.x, topRight.y - bottomLeft.y);
    }

    private void DismissCottageTutorial()
    {
        tutorialDoneThisRoom = true;
        HideCottageTutorial();
    }

    private void HideCottageTutorial()
    {
        if (tutorialCard == null) return;
        tutorialCard.gameObject.SetActive(false);
        tutorialPointer.gameObject.SetActive(false);
    }

    private void LeaveCottageTutorial()
    {
        HideCottageTutorial();
        if (personalDraft == null) return;
        tutorialDraft = design;
        WorkshopDesign previous = personalDraft;
        personalDraft = null;
        LoadWorkshopDraft(previous);
        if (player.IsSpawned) player.RequestMageShortcutRpc();
    }
}
