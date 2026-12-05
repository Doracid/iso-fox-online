using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Networking;
using UnityEngine.UI;

internal sealed partial class CharacterWorkshop : MonoBehaviour
{
    private static readonly Color Ink = new Color32(238, 244, 255, 255), Muted = new Color32(171, 186, 214, 255);
    private static readonly Color Wood = new Color32(18, 26, 45, 255), Panel = new Color32(27, 37, 64, 255);
    internal static readonly Color Edge = new Color32(73, 93, 132, 255);
    private static readonly Color Moss = new Color32(38, 55, 85, 255);
    private static readonly Color FrameEdge = new Color32(99, 124, 168, 255);
    private static readonly Color Gold = new Color32(238, 193, 121, 255), GoldInk = new Color32(32, 25, 39, 255);
    private const float Width = 1440, Height = 810;
    private static string DraftPath => Path.Combine(Application.persistentDataPath, "CharacterWorkshop", "draft-3.4.json");
    private Canvas canvas;
    private Font font;
    private NetworkFox player;
    private RectTransform overlay, sheet, graphPanel, previewPanel, dragCard;
    private WorkshopDesign design;
    private WorkshopRange range;
    private FormAttack[] skills;
    private FormMechanic[] passives = Array.Empty<FormMechanic>();
    private Text note, readout, ghost, previewToggle;
    private WorkshopBudget.Result budget;
    private int? displayedSkillPointLimit;
    private int displayedTuningVersion;
    private static int? SkillPointLimit => MatchArena.Active is { FreeMode: true } ? null
        : MatchArena.Active?.SkillPointLimit ?? WorkshopBudget.DefaultLimit;
    private CanvasGroup overlayFade, previewFade, dragFade;
    private Button generate;
    private bool dragging, generating, visible, showPreview = true;
    private float saveWhen;
    private readonly Stack<string> personalUndo = new(), personalRedo = new();
    private readonly Stack<string> tutorialUndo = new(), tutorialRedo = new();
    private Stack<string> undo => personalDraft == null ? personalUndo : tutorialUndo;
    private Stack<string> redo => personalDraft == null ? personalRedo : tutorialRedo;
    private string recorded;
    private WorkshopDesign submittedRoomDesign;
    private uint roomGenerationSequence;
    private double roomGenerationDeadline;
    private byte[] pendingGeneratedEquip;
    private string generatedEquipId;
    private double equipAfter;
    private Camera UiCamera => canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
    internal bool IsOpen => visible;
    internal bool Generating => generating;

    internal void Initialize(Canvas hud, Font chinese, NetworkFox owner)
    {
        canvas = hud;
        player = owner;
        font = chinese ?? Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        design = new WorkshopDesign();
        try
        {
            if (File.Exists(DraftPath))
            {
                var draft = WorkshopDesign.ReadDraft(File.ReadAllText(DraftPath));
                if (draft?.GraphValid() == true && draft.name != null && draft.appearance != null) design = draft;
            }
        }
        catch (Exception error) when (FormLibrary.IsReadFailure(error) || error is ArgumentException)
        { Debug.LogWarning("角色工坊草稿无法读取。"); }
        overlay = Box("魔女小屋", canvas.transform, 0, 0, 0, 0, new Color32(8, 13, 25, 224));
        overlay.anchorMin = Vector2.zero;
        overlay.anchorMax = Vector2.one;
        overlay.offsetMin = overlay.offsetMax = Vector2.zero;
        overlay.GetComponent<Image>().raycastTarget = true;
        overlayFade = overlay.gameObject.AddComponent<CanvasGroup>();
        sheet = Box("工作台", overlay, 0, 0, Width, Height, new Color32(16, 22, 38, 255));
        sheet.anchorMin = sheet.anchorMax = sheet.pivot = new Vector2(.5f, .5f);
        sheet.anchoredPosition = Vector2.zero;
        Frame(sheet, FrameEdge);
        Box("标题栏", sheet, 0, 0, Width, 52, Panel);
        Box("标题线", sheet, 0, 51, Width, 1, FrameEdge);
        TextAt(sheet, "魔女小屋", 16, 6, 264, 39, 23, Gold).fontStyle = FontStyle.Bold;
        MakeButton(sheet, "断线", 860, 10, 66, 32, DisconnectNode, out _);
        MakeButton(sheet, "新建", 932, 10, 66, 32, () => ReplaceDesign(new WorkshopDesign()), out _);
        MakeButton(sheet, "撤销", 1004, 10, 66, 32, () => RestoreHistory(undo, redo), out _);
        MakeButton(sheet, "重做", 1076, 10, 66, 32, () => RestoreHistory(redo, undo), out _);
        tutorialFit = (RectTransform)MakeButton(sheet, "适配画布", 1148, 10, 88, 32, FitGraph, out _).transform.parent;
        previewToggle = MakeButton(sheet, "收起预览", 1242, 10, 88, 32, TogglePreview, out _);
        MakeButton(sheet, "关闭", 1336, 10, 88, 32, () => SetOpen(false), out _);
        var sidebar = Box("节点栏", sheet, 8, CanvasY, 130, 0, Panel);
        sidebar.anchorMin = Vector2.zero;
        sidebar.offsetMin = new Vector2(8, 0);
        sidebar.offsetMax = new Vector2(138, -CanvasY);
        Frame(sidebar, Edge);
        TextAt(sheet, "节点", 18, 72, 110, 27, 18, Ink).fontStyle = FontStyle.Bold;
        previewPanel = Box("技能预览面板", sheet, Width - 272, 60, 264, 696, Panel);
        Frame(previewPanel, Edge);
        previewFade = previewPanel.gameObject.AddComponent<CanvasGroup>();
        TextAt(previewPanel, "技能预览", 12, 12, 228, 32, 20, Ink).fontStyle = FontStyle.Bold;
        var practiceArea = Box("练习场", previewPanel, 12, 54, 240, 138);
        range = new WorkshopRange(practiceArea);
        Frame(practiceArea, Edge);
        readout = TextAt(previewPanel, "", 12, 201, 240, 80, 14, Ink);
        readout.alignment = TextAnchor.UpperLeft;
        Text scenarioLabel = null;
        scenarioLabel = MakeButton(previewPanel, "测试：双敌靶", 12, 302, 144, 28,
            () => scenarioLabel.text = range.NextScenario(), out _);
        BuildCottageDecorations();
        BuildTooltip();
        Box("底栏分隔", sheet, CanvasX, 758, Width - CanvasX - 8, 1, FrameEdge);
        note = TextAt(sheet, "", CanvasX, 766, 894 - CanvasX, 32, 15, Muted);
        MakeButton(sheet, "保存白盒", 954, 766, 128, 34, SaveWhitebox, out _);
        tutorialWhitebox = (RectTransform)MakeButton(sheet, "试玩白盒", 1090, 766, 138, 34, EquipWhitebox, out _).transform.parent;
        Text generateLabel = MakeButton(sheet, "角色生成", 1236, 766, 188, 34, BeginGeneration, out generate);
        generateLabel.color = GoldInk;
        generateLabel.fontStyle = FontStyle.Bold;
        generate.image.color = Gold;
        dragCard = Box("拖动预览", overlay, 0, 0, NodeWidth, Header, Gold);
        dragCard.anchorMin = dragCard.anchorMax = overlay.pivot;
        dragCard.pivot = new Vector2(.5f, .5f);
        dragFade = dragCard.gameObject.AddComponent<CanvasGroup>();
        dragFade.blocksRaycasts = false;
        ghost = TextAt(dragCard, "", 0, 0, NodeWidth, Header, 15, Wood);
        ghost.alignment = TextAnchor.MiddleCenter;
        dragCard.gameObject.SetActive(false);
        RebuildGraph();
        recorded = JsonUtility.ToJson(design);
        Refresh();
        overlayFade.alpha = 0;
        overlay.gameObject.SetActive(false);
    }

    internal void SetOpen(bool open)
    {
        if (overlay == null || open && player.FormsLocked) return;
        if (visible == open) return;
        visible = open;
        if (!open && saveWhen > 0) SaveDraft();
        if (!open)
        {
            LeaveCottageTutorial();
            ResetCanvasPan();
        }
        if (open) { overlay.SetAsLastSibling(); overlay.gameObject.SetActive(true); }
        overlayFade.interactable = overlayFade.blocksRaycasts = open;
        dragging = false;
        dragCard.gameObject.SetActive(false);
        CancelWire();
        HideTooltip();
        range.CancelPress();
        EventSystem.current?.SetSelectedGameObject(null);
    }

    internal void Edit(WorkshopDesign source)
    {
        if (source != null) ReplaceDesign(source.Copy());
        SetOpen(true);
    }

    private void Update()
    {
        if (saveWhen > 0 && Time.unscaledTime >= saveWhen) SaveDraft();
        if (submittedRoomDesign != null && Time.unscaledTimeAsDouble >= roomGenerationDeadline)
            FinishRoomGeneration(roomGenerationSequence, null, "等待房主返回外观超时，请重试。");
        TryEquipGenerated();
        if (overlay == null || !overlay.gameObject.activeSelf) return;
        if (player.FormsLocked) SetOpen(false);
        float blend = Ease(24);
        overlayFade.alpha = Mathf.Lerp(overlayFade.alpha, visible ? 1f : 0f, blend);
        float scale = Mathf.Min(overlay.rect.width / (Width + 4), overlay.rect.height / (Height + 4));
        sheet.localScale = Vector3.one * (scale * Mathf.Lerp(.985f, 1f, overlayFade.alpha));
        if (!visible)
        {
            if (overlayFade.alpha < .015f) overlay.gameObject.SetActive(false);
            return;
        }
        AnimateGraph();
        AnimateCauldron();
        int? limit = SkillPointLimit;
        if (limit != displayedSkillPointLimit || WorkshopBalanceTuning.Version != displayedTuningVersion)
        {
            budget = WorkshopBudget.Evaluate(design, skills, passives);
            RefreshBudget(limit);
        }
        if (dragCard.gameObject.activeSelf)
        {
            dragFade.alpha = Mathf.Lerp(dragFade.alpha, dragging ? .92f : 0f, blend);
            if (dragging) PositionDragCard(Input.mousePosition);
            else if (dragFade.alpha < .015f) dragCard.gameObject.SetActive(false);
        }
        UpdateWirePreview();
        UpdateCanvasCursor();
        GameObject focused = EventSystem.current?.currentSelectedGameObject;
        bool editing = focused != null && focused.TryGetComponent(out InputField input) && input.isFocused;
        if (!editing && Input.GetKey(KeyCode.LeftControl) && Input.GetKeyDown(KeyCode.Z)) RestoreHistory(undo, redo);
        if (!editing && Input.GetKey(KeyCode.LeftControl) && Input.GetKeyDown(KeyCode.Y)) RestoreHistory(redo, undo);
        if (showPreview)
        {
            range.Update(skills, passives, design, UiCamera, Application.isFocused && !editing && !dragging && !wireArmed);
            if (readout.text != range.Readout) readout.text = range.Readout;
        }
        if (Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1) || Input.GetMouseButtonDown(2))
            CheckAppearanceClick(Input.mousePosition);
        UpdateCottageTutorial();
    }

    private static float Ease(float speed) => 1f - Mathf.Exp(-Time.unscaledDeltaTime * speed);

    private void PositionDragCard(Vector2 screen)
    {
        if (RectTransformUtility.ScreenPointToLocalPointInRectangle(overlay, screen, UiCamera, out Vector2 point))
            dragCard.anchoredPosition = point;
        dragCard.localScale = Vector3.one * (sheet.localScale.x * graph.localScale.x);
    }

    private void TogglePreview()
    {
        showPreview = !showPreview;
        previewToggle.text = showPreview ? "收起预览" : "打开预览";
        previewPanel.gameObject.SetActive(true);
        previewFade.interactable = previewFade.blocksRaycasts = showPreview;
        range.CancelPress();
    }

    private void Changed(bool reset = true)
    {
        string current = JsonUtility.ToJson(design);
        if (current != recorded)
        {
            if (recorded != null) undo.Push(recorded);
            redo.Clear();
            recorded = current;
            saveWhen = personalDraft == null ? Time.unscaledTime + .6f : 0;
            if (reset) range.Reset(withTeleport: showPreview);
        }
        Refresh();
    }

    private void Refresh()
    {
        skills = design.Resolve(out _, out passives);
        budget = WorkshopBudget.Evaluate(design, skills, passives);
        generate.interactable = !generating;
        RefreshBudget(SkillPointLimit);
    }

    private void RefreshBudget(int? limit)
    {
        displayedSkillPointLimit = limit;
        displayedTuningVersion = WorkshopBalanceTuning.Version;
        budget = budget.ForLimit(limit ?? WorkshopBudget.DefaultLimit);
        ShowCauldronPoints(limit.HasValue ? budget.Remaining(limit.Value) : null);
        RefreshCauldronBill(limit);
        RefreshNodeBadges();
        if (!generating) SetMessage(limit.HasValue && budget.Issue(limit.Value) is string issue ? $"竞技限制 · {issue}" : "");
    }

    private void LoadWorkshopDraft(WorkshopDesign next)
    {
        next?.UpgradeDraft();
        design = next;
        recorded = JsonUtility.ToJson(next);
        saveWhen = 0;
        RebuildGraph();
        Refresh();
        range.Reset();
    }

    private void ReplaceDesign(WorkshopDesign next)
    {
        next?.UpgradeDraft();
        design = next;
        RebuildGraph();
        Changed();
    }

    private void RestoreHistory(Stack<string> from, Stack<string> to)
    {
        if (from.Count == 0) return;
        to.Push(recorded);
        recorded = from.Pop();
        design = WorkshopDesign.ReadDraft(recorded);
        RebuildGraph();
        Refresh();
        range.Reset(withTeleport: showPreview);
        saveWhen = personalDraft == null ? Time.unscaledTime + .6f : 0;
    }

    private void RebuildGraph()
    {
        ResetCanvasPan();
        CancelWire();
        if (graphPanel != null) RemoveGraphElement(graphPanel);
        if (grid != null) FormAtlas.DestroyOwned(grid);
        nodeRects.Clear();
        nodeBadges.Clear();
        paletteItems.Clear();
        links.Clear();
        nodeArrival.Clear();
        expanded.Clear();
        HideTooltip();
        graphPanel = Box("节点编辑", sheet, 0, 0, Width, Height);
        BuildGraph();
        previewPanel.SetAsLastSibling();
        if (tooltipCard != null) tooltipCard.SetAsLastSibling();
        if (tutorialPointer != null) tutorialPointer.SetAsLastSibling();
        if (tutorialCard != null) tutorialCard.SetAsLastSibling();
    }

    private bool Ready(WorkshopDesign draft)
    {
        draft.Resolve(out string issue);
        if (issue == null && draft.ValidName) return true;
        SetMessage(!draft.ValidName ? "请在角色节点输入 1–16 字的单行名字。" : issue);
        return false;
    }

    private void SaveWhitebox()
    {
        if (!Ready(design)) return;
        try
        {
            byte[] png = WorkshopAtlas.Make(design);
            FormLibrary.Save(design.name.Trim(), png, FormAtlas.FoxSheetMode);
            SaveDraft();
            SetMessage("白盒已保存到角色库，可继续修改。");
        }
        catch (Exception error) when (FormLibrary.IsReadFailure(error) || error is ArgumentException)
        { SetMessage("白盒保存失败 · " + error.Message); }
    }

    private void EquipWhitebox()
    {
        if (!Ready(design) || player.FormsLocked || player.FormUploading) return;
        try
        {
            byte[] png = WorkshopAtlas.Make(design);
            SaveDraft();
            if (Teaching && tutorialStep == Lesson.Whitebox) tutorialDoneThisRoom = true;
            SetOpen(false);
            player.SelectForm(png);
        }
        catch (Exception error) when (FormLibrary.IsReadFailure(error) || error is ArgumentException)
        { SetMessage("白盒试玩失败 · " + error.Message); }
    }

    private bool CompleteGeneratedForm(WorkshopDesign draft, byte[] art)
    {
        if (!Ready(draft)) return false;
        FormAtlas atlas = null;
        try
        {
            byte[] png = WorkshopAtlas.Make(draft, art);
            atlas = new FormAtlas(draft.name, png);
            FormLibrary.Save(draft.name.Trim(), png, FormAtlas.FoxSheetMode);
            range.TransformTo(atlas);
            atlas = null;
            if (IsOpen && !showPreview) TogglePreview();
            pendingGeneratedEquip = png;
            equipAfter = Time.unscaledTimeAsDouble + .58d;
            SetMessage(player.FormsLocked ? "成品已保存 · 对局结束后自动装备" : "成品已保存 · 正在变身");
            return true;
        }
        catch (Exception error) when (FormLibrary.IsReadFailure(error) || error is ArgumentException)
        {
            SetMessage("角色保存失败 · " + error.Message);
            return false;
        }
        finally { atlas?.Dispose(); }
    }

    private void TryEquipGenerated()
    {
        if (generatedEquipId != null && !player.FormUploading)
        {
            bool equipped = player.CurrentFormId == generatedEquipId;
            generatedEquipId = null;
            SetMessage(equipped ? "已变身 · 成品已保存" : "成品已保存 · " + player.FormNotice);
        }
        if (pendingGeneratedEquip == null || player.FormsLocked || player.FormUploading || Time.unscaledTimeAsDouble < equipAfter) return;
        byte[] png = pendingGeneratedEquip;
        pendingGeneratedEquip = null;
        generatedEquipId = FormAtlas.Hash(png);
        player.SelectForm(png);
        SetMessage("已生成 · " + player.FormNotice);
    }

    [Serializable] private sealed class ArtRequest { public string description; }
    [Serializable] private sealed class WorkshopArtRequest { public string description; public bool room_workshop; public WorkshopArtSpec workshop; }
    [Serializable] internal sealed class WorkshopArtSpec
    {
        public string name, appearance;
        public float health, move, dodgeCooldown;
        public int dodgeCount;
        public bool appearanceOnly;
        public WorkshopSlotSpec[] slots;
        public WorkshopPassiveSpec[] passives;
    }
    [Serializable] internal sealed class WorkshopSlotSpec
    {
        public string binding, kind, action, shape, flight, trackingTarget;
        public float reach, angle, radius, damage, speed, distance;
        public int burstCount;
        public bool tracking, aimedImpact, fieldOnly;
        public string[] effects, pacts, triggers;
    }
    [Serializable] internal sealed class WorkshopPassiveSpec
    {
        public string trigger;
        public string[] effects;
    }
    [Serializable] private sealed class ArtReply { public string job_id, status, stage, png_base64, error, route_label; public bool workshop_pipeline; }

    private static readonly string[] BindingKeys = { "left_tap", "left_hold", "right_tap", "right_hold" };

    internal static WorkshopArtSpec BuildWorkshopArtSpec(WorkshopDesign draft)
    {
        FormAttack[] resolved = draft.Resolve(out _, out FormMechanic[] passives);
        var slotList = new List<WorkshopSlotSpec>();
        for (int i = 0; i < resolved.Length; i++)
        {
            FormAttack skill = resolved[i];
            if (skill == null || !skill.enabled || skill.WorkshopUtility) continue;
            bool isRanged = !string.IsNullOrEmpty(skill.flight);
            var effects = new List<string>();
            var pacts = new List<string>();
            var triggers = new List<string>();
            foreach (FormMechanic m in skill.effects ?? Array.Empty<FormMechanic>())
            {
                if (m == null) continue;
                if (!string.IsNullOrEmpty(m.trigger) && !triggers.Contains(m.trigger)) triggers.Add(m.trigger);
                if (m.IsPact)
                {
                    if (!string.IsNullOrEmpty(m.kind) && !pacts.Contains(m.kind)) pacts.Add(m.kind);
                    continue;
                }
                if (m.IsField && !effects.Contains("field")) effects.Add("field");
                if (!string.IsNullOrEmpty(m.kind) && !effects.Contains(m.kind)) effects.Add(m.kind);
            }
            slotList.Add(new WorkshopSlotSpec
            {
                binding = i < BindingKeys.Length ? BindingKeys[i] : "left_tap",
                kind = isRanged ? "ranged" : "melee",
                action = isRanged ? "" : (skill.action ?? "normal"),
                shape = isRanged ? "" : (skill.shape ?? "sector"),
                flight = isRanged ? (skill.flight ?? "straight") : "",
                tracking = isRanged && skill.tracking,
                trackingTarget = isRanged ? (skill.trackingTarget ?? "") : "",
                burstCount = isRanged ? Mathf.Max(1, skill.burstCount) : 1,
                aimedImpact = isRanged && skill.aimedImpact,
                fieldOnly = isRanged && skill.fieldOnly,
                reach = skill.reach,
                angle = skill.angle,
                radius = skill.radius,
                damage = skill.damage,
                speed = skill.speed,
                distance = skill.distance,
                effects = effects.ToArray(),
                pacts = pacts.ToArray(),
                triggers = triggers.ToArray()
            });
        }

        var passiveMap = new Dictionary<string, List<string>>();
        foreach (FormMechanic p in passives ?? Array.Empty<FormMechanic>())
        {
            if (p == null || string.IsNullOrEmpty(p.trigger)) continue;
            string trig = p.trigger switch
            {
                "onKill" => "on_kill",
                "onDodge" => "after_dodge",
                "onShieldBreak" => "shield_break",
                "lowSelfHp" => "low_health",
                "onHurtN" => "damage_taken",
                _ => p.trigger
            };
            if (!passiveMap.TryGetValue(trig, out var list)) passiveMap[trig] = list = new List<string>();
            if (!string.IsNullOrEmpty(p.kind) && !list.Contains(p.kind)) list.Add(p.kind);
        }
        var passiveSpecs = new List<WorkshopPassiveSpec>();
        foreach (var pair in passiveMap)
            passiveSpecs.Add(new WorkshopPassiveSpec { trigger = pair.Key, effects = pair.Value.ToArray() });

        return new WorkshopArtSpec
        {
            name = (draft.name ?? "").Trim(),
            appearance = string.IsNullOrWhiteSpace(draft.appearance) ? (draft.name ?? "").Trim() : draft.appearance.Trim(),
            health = draft.health,
            move = draft.move,
            dodgeCount = draft.DodgeCount,
            dodgeCooldown = draft.DodgeCooldown,
            appearanceOnly = draft.AppearanceOnly || slotList.Count == 0,
            slots = slotList.ToArray(),
            passives = passiveSpecs.ToArray()
        };
    }

    private static string BuildRoomWorkshopPayload(WorkshopDesign draft)
    {
        string json = JsonUtility.ToJson(BuildWorkshopArtSpec(draft));
        if (System.Text.Encoding.UTF8.GetByteCount(json) <= NetworkFox.WorkshopPayloadByteLimit)
            return json;
        return ArtDescription(draft);
    }

    private void BeginGeneration()
    {
        if (generating || player.FormsLocked || !Ready(design)) return;
        if (Teaching && tutorialStep == Lesson.Generate) tutorialGenerationStarted = true;
        SaveDraft();
        WorkshopDesign draft = design.Copy();
        if (player.IsServer)
            StartCoroutine(GenerateArt(draft));
        else
        {
            submittedRoomDesign = draft;
            roomGenerationSequence = player.NextGenerationSequence();
            roomGenerationDeadline = Time.unscaledTimeAsDouble + NetworkFox.GenerationTimeout + 20d;
            SetGenerating(true);
            SetMessage("正在向房主提交工坊蓝图任务…");
            if (!player.RequestWorkshopGeneration(roomGenerationSequence, BuildRoomWorkshopPayload(draft)))
                FinishRoomGeneration(roomGenerationSequence, null, "现在无法提交外观。请确认已加入房间，且没有其他生成任务。");
        }
    }

    internal bool IsWaitingForRoomGeneration(uint sequence) =>
        submittedRoomDesign != null && roomGenerationSequence == sequence;

    internal void UpdateRoomGeneration(string stage) => SetMessage(stage);

    internal void FinishRoomGeneration(uint sequence, byte[] art, string error)
    {
        if (!IsWaitingForRoomGeneration(sequence)) return;
        WorkshopDesign draft = submittedRoomDesign;
        submittedRoomDesign = null;
        SetGenerating(false);
        if (art == null)
            SetMessage((error ?? "外观生成失败。") + " 草稿已保存。");
        else
            player.ReportGeneratedFormResultRpc(sequence, CompleteGeneratedForm(draft, art), false);
    }

    private void SetGenerating(bool active)
    {
        generating = active;
        range.SetTransforming(active);
        generate.interactable = !active;
    }

    private static string ArtDescription(WorkshopDesign draft) => (draft.name + " " + draft.appearance).Trim();

    private static string PendingDesignPath(string jobId) => Path.Combine(
        Application.persistentDataPath, "CharacterWorkshop", "pending-" + jobId + ".json");

    internal static byte[] RestorePendingDesign(string jobId, byte[] png)
    {
        if (!Guid.TryParseExact(jobId, "N", out _)) throw new ArgumentException("任务编号无效。");
        string path = PendingDesignPath(jobId);
        if (!File.Exists(path)) return png;
        var draft = WorkshopDesign.ReadDraft(File.ReadAllText(path));
        if (draft == null) throw new ArgumentException("待同步角色草稿无效。");
        draft.Resolve(out string issue);
        if (issue != null || !draft.ValidName) throw new ArgumentException("待同步角色草稿无效。");
        return WorkshopAtlas.Make(draft, png);
    }

    internal static void ForgetPendingDesign(string jobId)
    {
        if (Guid.TryParseExact(jobId, "N", out _)) File.Delete(PendingDesignPath(jobId));
    }

    private IEnumerator GenerateArt(WorkshopDesign draft)
    {
        SetGenerating(true);
        player.SetWorkshopTransformation(true);
        const string service = NetworkFox.LocalGenerationService;
        SetMessage("正在连接本机 AI 工坊服务…");
        try
        {
            bool useWorkshopPipeline = false;
            using (var healthReq = UnityWebRequest.Get(service + "/health"))
            {
                yield return Send(healthReq);
                ArtReply health = Read(healthReq);
                if (healthReq.result == UnityWebRequest.Result.Success && health != null)
                    useWorkshopPipeline = health.workshop_pipeline;
            }

            string submitUrl = useWorkshopPipeline ? service + "/v1/workshop/forms" : service + "/v1/forms";
            string pollPrefix = useWorkshopPipeline ? service + "/v1/workshop/jobs/" : service + "/v1/jobs/";
            string body = useWorkshopPipeline
                ? JsonUtility.ToJson(new WorkshopArtRequest
                {
                    description = ArtDescription(draft),
                    room_workshop = false,
                    workshop = BuildWorkshopArtSpec(draft)
                })
                : JsonUtility.ToJson(new ArtRequest { description = ArtDescription(draft) });

            SetMessage(useWorkshopPipeline ? "正在提交工坊专属生成蓝图…" : "正在提交外观任务…");
            using var submit = UnityWebRequest.Post(submitUrl, body, "application/json");
            yield return Send(submit);
            ArtReply job = Read(submit);
            if (!Guid.TryParseExact(job?.job_id, "N", out _)) { SetMessage(job?.error ?? "本机 AI 服务暂不可用，草稿已保存。"); yield break; }
            if (!string.IsNullOrWhiteSpace(job.route_label))
                SetMessage($"已启动{job.route_label}…");
            // Freeze the submitted design, so later edits cannot change the recovered character.
            File.WriteAllText(PendingDesignPath(job.job_id), JsonUtility.ToJson(draft));
            double until = Time.unscaledTimeAsDouble + NetworkFox.GenerationTimeout;
            while (Time.unscaledTimeAsDouble < until)
            {
                yield return new WaitForSecondsRealtime(1.5f);
                using var poll = UnityWebRequest.Get(pollPrefix + job.job_id);
                yield return Send(poll);
                ArtReply reply = Read(poll);
                if (reply == null || reply.status == "failed") { SetMessage(reply?.error ?? "外观生成中断，可重试。"); yield break; }
                if (reply.status == "ready")
                {
                    byte[] art;
                    try { art = Convert.FromBase64String(reply.png_base64 ?? ""); }
                    catch (FormatException) { SetMessage("服务器返回的外观格式无效，可重试。"); yield break; }
                    CompleteGeneratedForm(draft, art);
                    yield break;
                }
                SetMessage(reply.stage ?? "外观处理中，可继续预览技能。");
            }
            SetMessage("外观生成超时，草稿已保存。");
        }
        finally
        {
            if (player != null) player.SetWorkshopTransformation(false);
            if (generate != null) SetGenerating(false);
        }
    }

    private static UnityWebRequestAsyncOperation Send(UnityWebRequest request)
    {
        request.timeout = 20;
        request.redirectLimit = 0;
        string token = Environment.GetEnvironmentVariable("AI_SERVICE_TOKEN");
        if (!string.IsNullOrEmpty(token)) request.SetRequestHeader("Authorization", "Bearer " + token);
        return request.SendWebRequest();
    }

    private static ArtReply Read(UnityWebRequest request)
    {
        try { return JsonUtility.FromJson<ArtReply>(request.downloadHandler.text); }
        catch (ArgumentException) { return null; }
    }

    private void SetMessage(string value) => note.text = value;

    private void SaveDraft()
    {
        saveWhen = 0;
        if (personalDraft != null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(DraftPath));
            File.WriteAllText(DraftPath + ".tmp", JsonUtility.ToJson(design));
            if (File.Exists(DraftPath)) File.Replace(DraftPath + ".tmp", DraftPath, null);
            else File.Move(DraftPath + ".tmp", DraftPath);
        }
        catch (Exception error) when (FormLibrary.IsReadFailure(error)) { SetMessage("草稿无法写入本机。"); }
    }

    private void OnDisable() => ResetCanvasPan();

    private void OnDestroy()
    {
        FormAtlas.DestroyOwned(guideArrowAtlas);
        if (player != null) player.SetWorkshopTransformation(false);
        if (saveWhen > 0) SaveDraft();
        range?.Dispose();
        FormAtlas.DestroyOwned(grid);
        FormAtlas.DestroyOwned(palmCursor);
        FormAtlas.DestroyOwned(grabCursor);
        FormAtlas.DestroyOwned(pinchCursor);
        if (cauldronFrames != null)
            foreach (Sprite frame in cauldronFrames) FormAtlas.DestroyOwned(frame);
        foreach (Texture2D art in cottageDecorationTextures) FormAtlas.DestroyOwned(art);
        if (overlay != null) Destroy(overlay.gameObject);
    }

    private static RectTransform Box(string label, Transform parent, float x, float y, float width, float height, Color? color = null)
    {
        var rect = new GameObject(label, typeof(RectTransform)).GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, 1);
        rect.anchoredPosition = new Vector2(x, -y);
        rect.sizeDelta = new Vector2(width, height);
        if (color.HasValue)
        {
            var image = rect.gameObject.AddComponent<Image>();
            image.color = color.Value;
            image.raycastTarget = false;
        }
        return rect;
    }

    private static void Frame(RectTransform rect, Color color)
    {
        var outline = rect.gameObject.AddComponent<Outline>();
        outline.effectDistance = new Vector2(1, -1);
        outline.effectColor = color;
    }

    private Text TextAt(Transform parent, string value, float x, float y, float w, float h, int size, Color color)
    {
        var label = Box("文字", parent, x, y, w, h).gameObject.AddComponent<Text>();
        label.font = font; label.text = value; label.fontSize = size; label.color = color;
        label.alignment = TextAnchor.MiddleLeft; label.supportRichText = false; label.raycastTarget = false;
        return label;
    }

    private Text MakeButton(Transform parent, string value, float x, float y, float w, float h,
        UnityEngine.Events.UnityAction click, out Button button)
    {
        var rect = Box(value, parent, x, y, w, h, Moss);
        var image = rect.GetComponent<Image>();
        image.raycastTarget = true;
        button = rect.gameObject.AddComponent<Button>();
        button.targetGraphic = image;
        var colors = button.colors;
        colors.fadeDuration = .15f;
        colors.pressedColor = new Color32(188, 207, 242, 255);
        button.colors = colors;
        button.onClick.AddListener(click);
        var label = TextAt(rect, value, 1, 0, w - 2, h, 15, Ink);
        label.alignment = TextAnchor.MiddleCenter;
        rect.gameObject.AddComponent<WorkshopFeedback>().Setup(label.rectTransform);
        return label;
    }

    private InputField Field(Transform parent, float x, float y, float w, float h, int limit,
        string value, string hint, bool multiline = false)
    {
        var box = Box("输入", parent, x, y, w, h, new Color32(21, 30, 52, 255));
        var image = box.GetComponent<Image>();
        image.raycastTarget = true;
        var text = TextAt(box, "", 5, 0, w - 10, h, 14, Ink);
        var placeholder = TextAt(box, hint, 5, 0, w - 10, h, 14, Muted);
        if (multiline) text.alignment = placeholder.alignment = TextAnchor.UpperLeft;
        var field = box.gameObject.AddComponent<CompositionInputField>();
        field.ReplaceSelectionDuringComposition = true;
        field.textComponent = text; field.placeholder = placeholder; field.targetGraphic = image;
        var colors = field.colors;
        colors.fadeDuration = .15f;
        field.colors = colors;
        box.gameObject.AddComponent<WorkshopFeedback>().Setup(null);
        field.lineType = multiline ? InputField.LineType.MultiLineNewline : InputField.LineType.SingleLine;
        field.characterLimit = limit;
        field.text = value;
        return field;
    }
}
