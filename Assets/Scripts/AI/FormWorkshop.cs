using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;

[DefaultExecutionOrder(100)]
public sealed partial class FormWorkshop : MonoBehaviour
{
    private const int MaxRoleNameLength = 16;
    private const float MageNoticeHeight = 42f;
    private const float MageNoticeBottom = 112f;
    private const float LibraryShortcutWidth = 92f;
    private const float ShortcutRightInset = 42f;
    private const float ShortcutGap = 8f;
    private NetworkFox player;
    private RectTransform root, shortcuts;
    private GameObject panel;
    private TransfigurationMage mage;
    private Text message;
    private FormBrowser browser;
    private Button use;
    private Button open;
    private RectTransform trialMarker;
    private Camera trialCamera;
    private Button delete;
    private Button manage;
    private Button checkResults;
    private Button deleteChecked;
    private Text manageLabel;
    private Text deleteCheckedLabel;
    private GameObject deleteDialog;
    private Text deletePrompt;
    private Button confirmDelete;
    private List<FormLibrary.Entry> deleteTargets;
    private Button rename;
    private GameObject renameDialog;
    private InputField renameInput;
    private Text renameOriginal;
    private Text renameStatus;
    private Button renameSave;
    private Button renameReset;
    private FormLibrary.Entry renameTarget;
    private Font font;
    private string preferredFormId;
    private bool libraryReadable;
    private bool busy;
    private bool keepCurrentForm;
    private uint generationSequence;
    private double generationDeadline;
    private string generationPrompt;
    private string generationStage;
    private string awaitingGeneratedForm;
    private string notice;
    private string lastFormNotice;
    private Text generationStatusLabel;
    private double generationErrorUntil;

    private CharacterWorkshop designer;
    private ShareWorkshopUi shareWorkshop;
    private Button designerEntry, editDesign, shareEntry;
    private bool LibraryOpen => panel != null && panel.activeSelf;
    internal bool CottageOpen => designer != null && designer.isActiveAndEnabled && designer.IsOpen;
    internal bool ShareOpen => shareWorkshop != null && shareWorkshop.IsOpen;
    public bool IsOpen => LibraryOpen || CottageOpen || ShareOpen;

    public void Initialize(NetworkFox owner)
    {
        player = owner;
        Canvas canvas = GameObject.Find("HUD")?.GetComponent<Canvas>();
        if (canvas == null)
            return;
        mage = new TransfigurationMage(canvas);
        font = canvas.GetComponent<HudLanguage>()?.ChineseFont ?? Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        root = Rect("AI Forms", canvas.transform, Vector2.zero, Vector2.zero);
        root.anchorMin = Vector2.zero;
        root.anchorMax = Vector2.one;
        root.offsetMin = root.offsetMax = Vector2.zero;
        shortcuts = Rect("形态快捷入口", root, Vector2.zero, Vector2.zero);
        shortcuts.anchorMin = Vector2.zero;
        shortcuts.anchorMax = Vector2.one;
        shortcuts.offsetMin = shortcuts.offsetMax = Vector2.zero;
        shortcuts.gameObject.SetActive(!owner.InMatchArena);
        open = EntryButton("角色库", "C", LibraryShortcutWidth, ShortcutRightInset, Toggle);
        designer = gameObject.AddComponent<CharacterWorkshop>();
        designer.Initialize(canvas, font, owner);
        designerEntry = EntryButton("魔女小屋", "H", 106f,
            ShortcutRightInset + LibraryShortcutWidth + ShortcutGap, ToggleDesigner);
        CreateSkillBars();
        trialCamera = Camera.main;
        if (trialCamera != null && WhiteboxTrialZone.Active != null)
        {
            const string name = "白模试验区";
            Text marker = Label(root, name, new Vector2(132, 30), Vector2.zero, 18);
            marker.alignment = TextAnchor.MiddleCenter;
            trialMarker = marker.rectTransform;
        }

        RectTransform scrim = Rect("Character library backdrop", root, Vector2.zero, Vector2.zero);
        scrim.anchorMin = Vector2.zero;
        scrim.anchorMax = Vector2.one;
        scrim.offsetMin = scrim.offsetMax = Vector2.zero;
        scrim.gameObject.AddComponent<Image>().color = FormBrowser.OverlayScrim;
        panel = scrim.gameObject;

        RectTransform window = Rect("Character library", scrim, FormBrowser.WindowSize, Vector2.zero);
        window.gameObject.AddComponent<Image>().color = FormBrowser.Sheet;
        FormBrowser.AddFrame(window, FormBrowser.FrameEdge);

        // Top Header Bar (matches CharacterWorkshop header)
        FormBrowser.PanelBox("标题栏", window, new Vector2(FormBrowser.WindowSize.x, 50), new Vector2(0, 245), FormBrowser.Surface, null);
        FormBrowser.BoxLine("标题分隔线", window, new Vector2(FormBrowser.WindowSize.x, 1), new Vector2(0, 220), FormBrowser.FrameEdge);
        Text headerTitle = FormBrowser.Label(window, font, "角色库", new Vector2(100, 36), new Vector2(-366, 245), 22);
        headerTitle.color = FormBrowser.Gold;
        headerTitle.fontStyle = FontStyle.Bold;

        shareEntry = FormBrowser.Button(window, font, "分享工坊", new Vector2(108, 32), new Vector2(171, 245), OpenShareWorkshop);
        editDesign = FormBrowser.Button(window, font, "复制到工坊", new Vector2(108, 32), new Vector2(288, 245), CopyToDesigner);
        FormBrowser.Button(window, font, "关闭", new Vector2(68, 32), new Vector2(382, 245), Toggle);

        browser = new FormBrowser(window, font);

        // Pixel book emblem right next to the "角色库" title
        var emblem = FormBrowser.Rect("典籍徽记", window, new Vector2(20, 18), new Vector2(-334, 245)).gameObject.AddComponent<Image>();
        emblem.sprite = browser.BuildPixelSprite("典籍徽记图", 2, new[]
        {
            ".00000000.",
            "0333244440",
            "0333247440",
            "0333244440",
            "0333246440",
            "0333244440",
            "0222133330",
            ".00000000."
        });
        emblem.raycastTarget = false;

        // Top-left inside right showcase stage (stage center is (+203, +112), size (414, 176))
        rename = FormBrowser.Button(window, font, "重命名", new Vector2(74, 26), new Vector2(41, 179), OpenRename,
            color: FormBrowser.Surface, edge: FormBrowser.Edge, fontSize: 13);

        // Left panel bottom batch management bar (y = -238)
        manage = FormBrowser.Button(window, font, "批量管理", new Vector2(94, 30), new Vector2(-364, -238),
            () => browser.SetMarking(!browser.Marking), fontSize: 13);
        manageLabel = manage.GetComponentInChildren<Text>();
        checkResults = FormBrowser.Button(window, font, "全选结果", new Vector2(88, 30), new Vector2(-267, -238),
            () => browser.CheckResults(), fontSize: 13);
        deleteChecked = FormBrowser.DangerButton(window, font, "删除已选", new Vector2(118, 30), new Vector2(-95, -238),
            () => PromptDelete(true));
        deleteCheckedLabel = deleteChecked.GetComponentInChildren<Text>();
        deleteCheckedLabel.fontSize = 13;

        message = FormBrowser.Label(window, font, "", new Vector2(274, 32), new Vector2(-170, -238), 12, TextAnchor.MiddleRight);
        message.color = FormBrowser.Muted;

        // Right panel bottom primary CTA + delete button (y = -233)
        use = FormBrowser.PrimaryButton(window, font, "切换到此形态", new Vector2(282, 36), new Vector2(137, -233), UseSelected);
        delete = FormBrowser.DangerButton(window, font, "删除此角色", new Vector2(124, 36), new Vector2(348, -233),
            () => PromptDelete(false));

        // Dark-cottage Delete confirmation modal
        RectTransform overlay = Rect("Delete confirmation", window, window.sizeDelta, Vector2.zero);
        deleteDialog = overlay.gameObject;
        overlay.gameObject.AddComponent<Image>().color = FormBrowser.OverlayScrim;
        RectTransform confirmation = FormBrowser.PanelBox("Delete dialog", overlay, new Vector2(380, 168), Vector2.zero, FormBrowser.Surface, FormBrowser.FrameEdge);
        deletePrompt = FormBrowser.Label(confirmation, font, "", new Vector2(332, 78), new Vector2(0, 22), 16, TextAnchor.MiddleCenter);
        FormBrowser.Button(confirmation, font, "取消", new Vector2(146, 34), new Vector2(-80, -48), CloseDelete);
        confirmDelete = FormBrowser.DangerButton(confirmation, font, "确认删除", new Vector2(146, 34), new Vector2(80, -48), DeleteSelected);
        deleteDialog.SetActive(false);
        BuildRenameDialog(window);
        browser.Changed += Refresh;
        browser.Activated += () =>
        {
            Refresh();
            if (use.IsActive() && use.IsInteractable()) use.onClick.Invoke();
        };
        panel.SetActive(false);
        shareWorkshop = new ShareWorkshopUi(root, font, player);
        InitializeCottage();
        StartCoroutine(SyncCompletedForms());
        lastFormNotice = player.FormNotice;
        Refresh();
    }

    private void Update()
    {
        if (root == null || !player.IsSpawned)
            return;
        UpdateSkillBars();
        bool formsLocked = player.FormsLocked;
        shortcuts.gameObject.SetActive(!player.InMatchArena);
        if (generationErrorUntil != 0d && Time.unscaledTimeAsDouble >= generationErrorUntil)
            generationErrorUntil = 0d;
        UpdateGenerationStatusLabel();
        open.interactable = !formsLocked;
        designerEntry.interactable = !formsLocked;
        editDesign.interactable = browser.Selected != null && !formsLocked;
        shareEntry.interactable = CanOpenShareWorkshop;
        if (formsLocked && LibraryOpen)
            CloseLibrary();
        if (formsLocked && ShareOpen)
            shareWorkshop.SetOpen(false);
        if (!GameAudio.SettingsOpen && !player.NicknameInputActive)
        {
            GameObject selected = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
            bool typing = player.ChatInputActive || Input.compositionString.Length > 0 ||
                (selected != null && selected.GetComponentInParent<InputField>()?.isFocused == true);
            if (!typing && !ShareOpen && Input.GetKeyDown(KeyCode.C)) Toggle();
            else if (!typing && !ShareOpen && (Input.GetKeyDown(KeyCode.H) || Input.GetKeyDown(KeyCode.F3)))
            {
                if (shortcutUnlocked || designer.IsOpen) ToggleDesigner();
                else TryEnterCottage();
            }
            else if (Input.GetKeyDown(KeyCode.Escape))
            {
                if (ShareOpen)
                {
                    if (!shareWorkshop.ClosePicker()) shareWorkshop.SetOpen(false);
                }
                else if (designer.IsOpen)
                {
                    if (!designer.DismissWireMenu()) designer.SetOpen(false);
                }
                else if (LibraryOpen) Toggle();
            }
        }
        if (LibraryOpen)
            browser.UpdatePreview();
        if (ShareOpen)
            shareWorkshop.Tick();
        if (lastFormNotice != player.FormNotice)
        {
            lastFormNotice = player.FormNotice;
            notice = lastFormNotice;
        }
        if (awaitingGeneratedForm != null && player.CurrentFormId == awaitingGeneratedForm)
        {
            awaitingGeneratedForm = null;
            notice = null;
        }
        if (busy && Time.unscaledTimeAsDouble >= generationDeadline)
            FinishGeneration(generationSequence, null, "等待房间返回图集超时，请重试。");
        UpdateCottageStory();
        UpdateMageDialogue();
        Refresh();
    }

    private void UpdateGenerationStatusLabel()
    {
        string status = busy || generationErrorUntil != 0d ? generationStage : string.Empty;
        if (generationStatusLabel == null)
        {
            if (string.IsNullOrEmpty(status))
                return;

            generationStatusLabel = Label(root, status, new Vector2(360, 46), new Vector2(-195, 151), 15);
            generationStatusLabel.gameObject.name = "Form generation status";
            generationStatusLabel.rectTransform.anchorMin = generationStatusLabel.rectTransform.anchorMax = new Vector2(1, 0);
            generationStatusLabel.alignment = TextAnchor.LowerRight;
            generationStatusLabel.verticalOverflow = VerticalWrapMode.Overflow;
            generationStatusLabel.supportRichText = false;
        }
        generationStatusLabel.text = status;
    }

    private void LateUpdate()
    {
        if (root == null || !player.IsSpawned)
            return;
        LayoutSkillBars();
        UpdateMageNotices();
        if (trialMarker == null || trialCamera == null)
            return;
        Vector3? worldMarker = WhiteboxTrialZone.Active?.MarkerPosition ?? TrialCombatArena.FormArena?.MarkerPosition;
        if (player.InMatchArena || !worldMarker.HasValue)
        {
            trialMarker.gameObject.SetActive(false);
            return;
        }

        Vector3 point = trialCamera.WorldToScreenPoint(worldMarker.Value);
        bool visible = point.z > 0f && trialCamera.pixelRect.Contains(point);
        trialMarker.gameObject.SetActive(visible);
        if (visible && RectTransformUtility.ScreenPointToLocalPointInRectangle(root, point, null, out Vector2 local))
            trialMarker.anchoredPosition = local;
    }

    private void Toggle()
    {
        if (panel == null || player.FormsLocked)
            return;
        if (deleteDialog.activeSelf)
        {
            CloseDelete();
            return;
        }
        if (renameDialog.activeSelf)
        {
            CloseRename();
            return;
        }
        designer.SetOpen(false);
        if (LibraryOpen)
            CloseLibrary();
        else
        {
            panel.SetActive(true);
            ReloadLibrary(preferredFormId);
            FormBrowser.ClearFocus();
        }
    }

    private void ToggleDesigner()
    {
        if (!shortcutUnlocked || player.FormsLocked || GameAudio.SettingsOpen || HasModal) return;
        if (LibraryOpen) CloseLibrary();
        designer.SetOpen(!designer.IsOpen);
    }

    private bool CanOpenShareWorkshop => !player.InMatchArena && !player.FormsLocked && !player.ChatInputActive
        && !player.NicknameInputActive && !GameAudio.SettingsOpen;

    private void OpenShareWorkshop()
    {
        if (!LibraryOpen || HasModal || !CanOpenShareWorkshop) return;
        CloseLibrary();
        shareWorkshop.SetOpen(true);
    }

    private void CopyToDesigner()
    {
        if (!shortcutUnlocked || browser.Selected == null || player.FormsLocked) return;
        try
        {
            var entry = browser.Selected;
            byte[] png = FormLibrary.Read(entry);
            using var atlas = png == null ? null : new FormAtlas(entry.id, png);
            WorkshopDesign draft = atlas?.Combat?.workshop
                ?? WorkshopDesign.FromLegacy(FormBrowser.DisplayName(entry), atlas?.Combat ?? FormCombat.OriginalFox);
            CloseLibrary();
            designer.Edit(draft);
        }
        catch (Exception error) when (FormLibrary.IsReadFailure(error))
        { notice = "无法复制角色设计。"; }
    }

    private void CloseLibrary()
    {
        CloseDelete();
        CloseRename();
        preferredFormId = browser.Selected?.id ?? preferredFormId;
        panel.SetActive(false);
        browser.Clear();
    }

    private void ReloadLibrary(string preferredId = null)
    {
        List<FormLibrary.Entry> entries = FormLibrary.ListForBrowser(out string warning);
        libraryReadable = warning == null;
        if (warning != null)
            notice = warning;
        browser.SetEntries(entries, libraryReadable, preferredId);
    }

    private bool CanDelete => libraryReadable && !busy && !player.IsTransforming && !player.FormUploading && !player.FormsLocked;

    private bool HasModal => deleteDialog.activeSelf || renameDialog.activeSelf;

    private bool SelectedApproved => browser.Selected != null
        && (browser.Selected.id.Length == 0 || browser.Atlas?.SupportsMode(browser.Selected.animation_mode) == true);

    private void Refresh()
    {
        if (!IsOpen)
            return;
        bool uploading = player.FormUploading;
        bool modal = HasModal;
        bool marking = browser.Marking;
        FormLibrary.Entry entry = browser.Selected;
        use.interactable = SelectedApproved && !uploading && !modal && !marking;
        delete.interactable = entry != null && !FormLibrary.IsDefault(entry) && CanDelete && !modal && !marking;
        rename.interactable = entry != null && !modal && !marking;
        manage.interactable = (marking || libraryReadable) && !modal;
        manageLabel.text = marking ? "完成管理" : "批量管理";
        checkResults.gameObject.SetActive(marking);
        checkResults.interactable = browser.HasDeletableResults && !modal;
        deleteChecked.gameObject.SetActive(marking);
        deleteChecked.interactable = browser.CheckedCount > 0 && CanDelete && !modal;
        deleteCheckedLabel.text = marking ? $"删除已选 ({browser.CheckedCount})" : "";
        confirmDelete.interactable = CanDelete;
        message.text = busy || generationErrorUntil != 0d ? generationStage : notice
            ?? (browser.Atlas != null && !SelectedApproved ? "此历史形态缺少八方向动画，可重新生成。" : "");
        message.gameObject.SetActive(!marking && !string.IsNullOrEmpty(message.text));
    }

    private void BuildRenameDialog(RectTransform window)
    {
        RectTransform overlay = Rect("Rename overlay", window, window.sizeDelta, Vector2.zero);
        renameDialog = overlay.gameObject;
        overlay.gameObject.AddComponent<Image>().color = FormBrowser.OverlayScrim;
        RectTransform dialog = FormBrowser.PanelBox("Rename role", overlay, new Vector2(474, 232), Vector2.zero, FormBrowser.Surface, FormBrowser.FrameEdge);
        Text renameTitle = FormBrowser.Label(dialog, font, "重命名角色", new Vector2(422, 34), new Vector2(0, 80), 20);
        renameTitle.color = FormBrowser.Gold;
        renameTitle.fontStyle = FontStyle.Bold;
        renameOriginal = FormBrowser.Label(dialog, font, "", new Vector2(422, 24), new Vector2(0, 48), 14);
        renameOriginal.color = FormBrowser.Muted;
        renameInput = FormBrowser.TextInput(dialog, font, "输入角色名字", new Vector2(422, 36), new Vector2(0, 10));
        renameStatus = FormBrowser.Label(dialog, font, "", new Vector2(422, 24), new Vector2(0, -26), 13);
        renameStatus.color = FormBrowser.Muted;
        FormBrowser.Button(dialog, font, "取消", new Vector2(128, 36), new Vector2(-147, -74), CloseRename);
        renameReset = FormBrowser.Button(dialog, font, "恢复默认名字", new Vector2(146, 36), new Vector2(0, -74),
            () => ApplyRoleName(null));
        renameSave = FormBrowser.PrimaryButton(dialog, font, "保存名字", new Vector2(128, 36), new Vector2(147, -74), SaveRoleName);
        renameInput.onValueChanged.AddListener(_ => RefreshRenameInput());
        renameDialog.SetActive(false);
    }

    private void OpenRename()
    {
        if (HasModal || browser.Marking || browser.Selected == null || player.FormsLocked)
            return;
        renameTarget = browser.Selected;
        renameOriginal.text = "默认名字  " + FormBrowser.DefaultName(renameTarget);
        renameInput.SetTextWithoutNotify(FormBrowser.DisplayName(renameTarget));
        renameReset.interactable = !string.IsNullOrEmpty(FormLibrary.CustomName(renameTarget.id));
        RefreshRenameInput();
        FormBrowser.ClearFocus();
        browser.SetInteractive(false);
        renameDialog.SetActive(true);
        renameInput.ActivateInputField();
        Refresh();
    }

    private static bool ValidRoleName(string name)
    {
        if (name.Length == 0 || new StringInfo(name).LengthInTextElements > MaxRoleNameLength)
            return false;
        foreach (char character in name)
            if (char.IsControl(character) || character == '\u2028' || character == '\u2029')
                return false;
        return true;
    }

    private void RefreshRenameInput()
    {
        renameSave.interactable = ValidRoleName(renameInput.text.Trim());
        renameStatus.text = renameSave.interactable ? $"最多 {MaxRoleNameLength} 个字符"
            : $"请输入 1–{MaxRoleNameLength} 个字符的单行名字。";
    }

    private void SaveRoleName()
    {
        string name = renameInput.text.Trim();
        if (ValidRoleName(name))
            ApplyRoleName(name);
    }

    private void ApplyRoleName(string name)
    {
        FormLibrary.Entry entry = renameTarget;
        if (entry == null || player.FormsLocked)
            return;
        if (name == FormBrowser.DefaultName(entry))
            name = null;
        try
        {
            FormLibrary.SetCustomName(entry, name);
        }
        catch (PlayerPrefsException)
        {
            renameStatus.text = "名字无法保存，请重试。";
            return;
        }
        CloseRename();
        notice = name == null ? "已恢复默认名字。" : "角色名字已保存。";
        browser.RefreshName(entry);
    }

    private void CloseRename()
    {
        if (!renameDialog.activeSelf)
            return;
        renameTarget = null;
        renameDialog.SetActive(false);
        browser.SetInteractive(true);
        FormBrowser.ClearFocus();
        Refresh();
    }

    internal void GenerateAtMage(uint turn, string prompt)
    {
        if (busy || designer.Generating || player.FormUploading || player.IsTransforming || player.FormsLocked)
            return;
        if (prompt.Length == 0 || player.MageTurn != turn)
            return;
        busy = true;
        keepCurrentForm = false;
        generationErrorUntil = 0d;
        generationPrompt = prompt;
        generationDeadline = Time.unscaledTimeAsDouble + NetworkFox.GenerationTimeout;
        generationStage = "正在提交角色描述…";
        uint sequence = generationSequence = player.NextGenerationSequence();
        if (!player.RequestGeneration(turn, sequence, prompt))
            FinishGeneration(sequence, null, "请加入房间后再生成形态。");
    }

    internal bool MageGenerating => busy;

    internal bool IsWaitingForGeneration(uint sequence) =>
        (busy && generationSequence == sequence) || designer?.IsWaitingForRoomGeneration(sequence) == true;

    internal void UpdateGeneration(uint sequence, string stage)
    {
        if (designer?.IsWaitingForRoomGeneration(sequence) == true)
            designer.UpdateRoomGeneration(stage);
        else if (busy && generationSequence == sequence)
            generationStage = stage;
    }

    private MageNoticeEffect CreateMageNotice(string name, string text, float width, out Image background, out Text label)
    {
        var size = new Vector2(width, MageNoticeHeight);
        RectTransform notice = Rect(name, root, size, new Vector2(0, MageNoticeBottom));
        notice.anchorMin = notice.anchorMax = new Vector2(.5f, 0f);
        RectTransform panel = Rect("提示内容", notice, size, Vector2.zero);
        background = panel.gameObject.AddComponent<Image>();
        MageNoticeStyle.ApplyFrame(background);
        background.raycastTarget = false;

        label = Label(panel, text, size - new Vector2(2f * MageNoticeStyle.TextPadding, 0), Vector2.zero, 18);
        MageNoticeStyle.ApplyText(label);
        label.supportRichText = false;
        MageNoticeEffect effect = Rect("像素粒子", notice, size + new Vector2(110, 90), Vector2.zero)
            .gameObject.AddComponent<MageNoticeEffect>();
        effect.Initialize(notice, panel);
        return effect;
    }

    internal void FinishGeneration(uint sequence, byte[] bytes, string error)
    {
        if (designer?.IsWaitingForRoomGeneration(sequence) == true)
        {
            designer.FinishRoomGeneration(sequence, bytes, error);
            return;
        }
        if (!busy || generationSequence != sequence)
            return;
        busy = false;
        if (bytes == null)
        {
            generationStage = error;
            generationErrorUntil = Time.unscaledTimeAsDouble + 8d;
        }
        else
            AcceptGenerated(sequence, bytes, generationPrompt);
        generationPrompt = null;
    }

    private void AcceptGenerated(uint sequence, byte[] bytes, string prompt)
    {
        try
        {
            using var atlas = new FormAtlas(prompt, bytes);
            if (!atlas.SupportsMode(FormAtlas.FoxSheetMode) || atlas.Combat == null)
                throw new System.IO.InvalidDataException("这次生成的形态缺少战斗配置或角色图集。");
            FormLibrary.Entry entry = FormLibrary.Save(prompt, bytes, FormAtlas.FoxSheetMode);
            preferredFormId = entry.id;
            if (IsOpen)
                ReloadLibrary(entry.id);
            bool equip = !keepCurrentForm && !player.FormUploading && player.CurrentFormId != atlas.Id;
            awaitingGeneratedForm = equip ? atlas.Id : null;
            notice = !equip ? "新形态已保存，可在角色库切换。"
                : player.FormsLocked ? "新形态已保存，离开锁定区域后将自动切换。"
                : "形态已保存，正在切换…";
            player.ReportGeneratedFormResultRpc(sequence, true, equip);
        }
        catch (Exception failure) when (failure is ArgumentException
            || failure is System.IO.InvalidDataException || failure is System.IO.IOException
            || failure is UnauthorizedAccessException)
        {
            generationStage = failure is System.IO.InvalidDataException
                ? failure.Message : "生成图集无法保存或读取。";
            generationErrorUntil = Time.unscaledTimeAsDouble + 8d;
            player.ReportGeneratedFormResultRpc(sequence, false, false);
        }
    }

    private void PromptDelete(bool batch)
    {
        if (!CanDelete || HasModal)
            return;
        List<FormLibrary.Entry> targets;
        if (batch)
            targets = browser.CheckedEntries();
        else if (browser.Selected != null && !FormLibrary.IsDefault(browser.Selected))
            targets = new List<FormLibrary.Entry> { browser.Selected };
        else
            return;
        if (targets.Count == 0)
            return;

        deleteTargets = targets;
        deletePrompt.text = targets.Count == 1
            ? "从本机角色库删除「" + FormBrowser.DisplayName(targets[0]) + "」？"
            : $"从本机角色库删除选中的 {targets.Count} 个角色？";
        if (targets.Exists(entry => entry.id == player.CurrentFormId))
            deletePrompt.text += "\n已装备的外观会保留到下次切换。";
        FormBrowser.ClearFocus();
        browser.SetInteractive(false);
        deleteDialog.SetActive(true);
        Refresh();
    }

    private void CloseDelete()
    {
        deleteTargets = null;
        if (!deleteDialog.activeSelf)
            return;
        deleteDialog.SetActive(false);
        browser.SetInteractive(true);
        FormBrowser.ClearFocus();
        Refresh();
    }

    private void DeleteSelected()
    {
        if (!CanDelete || deleteTargets == null)
            return;
        List<FormLibrary.Entry> targets = deleteTargets;
        CloseDelete();
        int deleted = 0;
        foreach (FormLibrary.Entry entry in targets)
        {
            try
            {
                FormLibrary.Delete(entry);
                deleted++;
            }
            catch (Exception failure) when (FormLibrary.IsReadFailure(failure))
            {
                Debug.LogWarning("无法删除角色「" + FormBrowser.DisplayName(entry) + "」：" + failure.Message);
            }
        }
        if (deleted > 0)
            PlayerPrefs.Save();
        ReloadLibrary();
        int failed = targets.Count - deleted;
        if (failed == 0)
        {
            browser.SetMarking(false);
            notice = $"已删除 {deleted} 个角色。";
        }
        else
            notice = $"已删除 {deleted} 个角色，{failed} 个删除失败。";
        Refresh();
    }

    private void UseSelected()
    {
        if (!SelectedApproved || browser.Marking || HasModal ||
            !player.TrySelectForm(browser.Selected.id.Length == 0 ? null : browser.Atlas.Png))
            return;
        if (busy)
            keepCurrentForm = true;
        awaitingGeneratedForm = null;
        FormBrowser.ClearFocus();
        CloseLibrary();
    }

    private void OnDestroy()
    {
        FormLibrary.ContentsChanged -= RefreshMageProfile;
        if (cottagePrompt != null) cottagePrompt.ReturnToHud();
        StopAllCoroutines();
        shareWorkshop?.Dispose();
        browser?.Dispose();
        mage?.Dispose();
        if (designer != null) Destroy(designer);
        if (root != null)
            Destroy(root.gameObject);
    }

    private Button EntryButton(string title, string shortcut, float width,
        float right, UnityEngine.Events.UnityAction action)
    {
        Button button = Button(shortcuts, $"{title} {shortcut}", new Vector2(width, 34f),
            new Vector2(-right - width * .5f, 34f), action);
        var rect = (RectTransform)button.transform;
        rect.anchorMin = rect.anchorMax = new Vector2(1, 0);
        MoonlightHudStyle.Action(button, MoonlightHudStyle.Surface, highlightTop: true);

        Text label = button.GetComponentInChildren<Text>();
        label.text = title;
        label.fontSize = 13;
        label.alignment = TextAnchor.MiddleLeft;
        label.rectTransform.pivot = new Vector2(0f, .5f);
        label.rectTransform.sizeDelta = new Vector2(width - 39f, 28f);
        label.rectTransform.anchoredPosition = new Vector2(13f - width * .5f, 1.5f);

        Image keycap = Rect(shortcut + " 键", rect, new Vector2(17f, 19f), new Vector2(width * .5f - 14f, 0f))
            .gameObject.AddComponent<Image>();
        keycap.raycastTarget = false;
        MoonlightHudStyle.Frame(keycap, 2f, MoonlightHudStyle.Key);
        Text key = Label(keycap.transform, shortcut, keycap.rectTransform.sizeDelta, Vector2.up, 11);
        key.alignment = TextAnchor.MiddleCenter;
        key.color = MoonlightHudStyle.Accent;
        return button;
    }

    private static RectTransform Rect(string name, Transform parent, Vector2 size, Vector2 point)
    {
        var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
        rect.sizeDelta = size;
        rect.anchoredPosition = point;
        return rect;
    }

    private Text Label(Transform parent, string value, Vector2 size, Vector2 point, int fontSize)
    {
        Text label = Rect(value, parent, size, point).gameObject.AddComponent<Text>();
        label.font = font;
        label.fontSize = fontSize;
        label.color = new Color32(38, 60, 49, 255);
        label.text = value;
        label.alignment = TextAnchor.MiddleLeft;
        label.raycastTarget = false;
        return label;
    }

    private Button Button(Transform parent, string value, Vector2 size, Vector2 point, UnityEngine.Events.UnityAction action)
    {
        RectTransform rect = Rect(value, parent, size, point);
        Image image = rect.gameObject.AddComponent<Image>();
        image.color = new Color32(213, 234, 220, 255);
        Button button = rect.gameObject.AddComponent<Button>();
        button.targetGraphic = image;
        button.onClick.AddListener(action);
        Text label = Label(rect, value, size, Vector2.zero, 16);
        label.alignment = TextAnchor.MiddleCenter;
        return button;
    }
}
