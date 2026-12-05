using UnityEngine;
using UnityEngine.UI;

public sealed partial class GameAudioSettings
{
    private GameObject aiPanel;
    private Text aiSummary, aiNotice;
    private Button aiAdd, aiLess, aiAutomatic, aiPrevious, aiNext;
    private readonly Button[] aiRoles = new Button[4], aiRemove = new Button[4];
    private readonly Text[] tabLabels = new Text[4];
    private readonly Image[] tabBars = new Image[4];
    private GameObject soundPanel;
    private int aiPage;
    private GameObject pickerOverlay;
    private CanvasGroup settingsControls;
    private FormBrowser aiBrowser;
    private Text pickerTitle, pickerStatus;
    private Button pickerConfirm;
    private FoxRoom pickerRoom;
    private FoxRoom.AiSlot pickerSlot;
    private int pickerIndex;
    private string pickerWarning;

    private void SelectSettingsTab(int index)
    {
        if (soundPanel != null) soundPanel.SetActive(index == 0);
        if (aiPanel != null) aiPanel.SetActive(index == 1);
        if (roomRules != null) roomRules.SetActive(index == 2);
        if (balancePanel != null) balancePanel.SetActive(index == 3);
        for (int i = 0; i < tabLabels.Length; i++)
        {
            if (tabLabels[i] == null) continue;
            bool active = i == index;
            tabLabels[i].color = active ? Gold : Muted;
            tabLabels[i].fontStyle = active ? FontStyle.Bold : FontStyle.Normal;
            tabBars[i].enabled = active;
        }
    }

    private void BuildAiSettings(Transform panel, Transform tabBar, GameObject sound)
    {
        soundPanel = sound;
        settingsControls = panel.gameObject.AddComponent<CanvasGroup>();
        aiPanel = Rect("AI 玩家设置", panel, Vector2.zero, Vector2.zero).gameObject;
        BuildRoomRules(panel);
        BuildBalanceConsole(panel);

        GameObject AddTab(int index, string text, float x, UnityEngine.Events.UnityAction onClick)
        {
            var rt = Rect("页签_" + text, tabBar, new Vector2(126, 42), new Vector2(x, 0));
            var hit = rt.gameObject.AddComponent<Image>();
            hit.color = Color.clear;
            var btn = rt.gameObject.AddComponent<Button>();
            btn.transition = Selectable.Transition.None;
            btn.onClick.AddListener(onClick);
            tabLabels[index] = Label(rt, text, new Vector2(120, 36), Vector2.zero, 16, TextAnchor.MiddleCenter, Muted);
            var bar = Rect("选中下划线", rt, new Vector2(80, 2), new Vector2(0, -19.5f)).gameObject.AddComponent<Image>();
            bar.color = Gold;
            bar.raycastTarget = false;
            bar.enabled = false;
            tabBars[index] = bar;
            return rt.gameObject;
        }

        AddTab(0, "声音", -292, () => SelectSettingsTab(0));
        AddTab(1, "AI 玩家", -168, () =>
        {
            aiPage = 0;
            SelectSettingsTab(1);
            RefreshAiSettings();
        });
        AddTab(2, "房间规则", -36, () =>
        {
            SelectSettingsTab(2);
            RefreshRoomRules(resetInput: true);
        });
        balanceTabObject = AddTab(3, "数值控制台", 104, () =>
        {
            SelectSettingsTab(3);
            RefreshBalanceConsole();
        });
        balanceTabObject.SetActive(false);
        SelectSettingsTab(0);

        // Top AI summary & +/- controls bar
        var summaryBar = Rect("AI 概览栏", aiPanel.transform, new Vector2(668, 52), new Vector2(0, 126));
        summaryBar.gameObject.AddComponent<Image>().color = Inset;
        AddFrame(summaryBar.gameObject, RowEdge);
        aiSummary = Label(summaryBar, "", new Vector2(460, 34), new Vector2(-84, 0), 17, TextAnchor.MiddleLeft, Ink);
        aiLess = PanelButton(summaryBar, "−", new Vector2(42, 32), new Vector2(246, 0), () =>
        {
            var room = FindAnyObjectByType<FoxRoom>();
            room?.RemoveAiPlayer(room.AiSlots.Count - 1);
            RefreshAiSettings();
        }, Moss, Edge, Ink, 20, bold: true);
        aiAdd = PanelButton(summaryBar, "+", new Vector2(42, 32), new Vector2(298, 0), () =>
        {
            FindAnyObjectByType<FoxRoom>()?.AddAiPlayer();
            RefreshAiSettings();
        }, Gold, new Color32(168, 130, 70, 255), GoldInk, 20, bold: true);

        // Auto-fill AI role bar
        aiAutomatic = PanelButton(aiPanel.transform, "自动补位：小狐狸", new Vector2(668, 42), new Vector2(0, 68),
            () => OpenAiPicker(-1), Surface, Edge, Ink, 16, anchor: TextAnchor.MiddleLeft);
        var autoAccent = Rect("自动补位金条", aiAutomatic.transform, new Vector2(3, 42), new Vector2(-332.5f, 0));
        autoAccent.gameObject.AddComponent<Image>().color = Gold;
        autoAccent.gameObject.GetComponent<Image>().raycastTarget = false;
        aiAutomatic.GetComponentInChildren<Text>().rectTransform.anchoredPosition = new Vector2(8, 0);

        // 4 AI slot rows
        for (int row = 0; row < aiRoles.Length; row++)
        {
            int offset = row;
            float y = 14 - row * 48;
            aiRoles[row] = PanelButton(aiPanel.transform, "", new Vector2(562, 40), new Vector2(-53, y),
                () => OpenAiPicker(aiPage * 4 + offset), Inset, RowEdge, Ink, 16, anchor: TextAnchor.MiddleLeft);
            aiRoles[row].GetComponentInChildren<Text>().rectTransform.anchoredPosition = new Vector2(8, 0);
            aiRemove[row] = PanelButton(aiPanel.transform, "移除", new Vector2(94, 40), new Vector2(287, y), () =>
            {
                FindAnyObjectByType<FoxRoom>()?.RemoveAiPlayer(aiPage * 4 + offset);
                RefreshAiSettings();
            }, DangerBg, DangerEdge, DangerInk, 15);
        }

        aiPrevious = PanelButton(aiPanel.transform, "上一页", new Vector2(116, 34), new Vector2(-150, -184),
            () => { aiPage--; RefreshAiSettings(); }, Moss, Edge, Ink, 15);
        aiNext = PanelButton(aiPanel.transform, "下一页", new Vector2(116, 34), new Vector2(150, -184),
            () => { aiPage++; RefreshAiSettings(); }, Moss, Edge, Ink, 15);
        aiNotice = Label(aiPanel.transform, "", new Vector2(668, 44), new Vector2(0, -234), 14, TextAnchor.MiddleCenter, Gold);
        aiPanel.SetActive(false);
        BuildAiPicker(panel.parent);
    }

    private void Update()
    {
        if (shade != null && shade.activeSelf)
            RefreshBalanceConsoleVisibility();
        if (aiPanel != null && aiPanel.activeInHierarchy)
            RefreshAiSettings();
        if (roomRules != null && roomRules.activeInHierarchy)
            RefreshRoomRules();
        if (balancePanel != null && balancePanel.activeInHierarchy)
            RefreshBalanceConsole();
        if (pickerOverlay != null && pickerOverlay.activeSelf)
        {
            if (PickerSlotIsAvailable())
                aiBrowser.UpdatePreview();
            else
                CloseAiPicker();
        }
    }

    private void BuildAiPicker(Transform parent)
    {
        RectTransform overlay = Rect("AI 选角遮罩", parent, Vector2.zero, Vector2.zero);
        Stretch(overlay, 0, 0, 0, 0);
        overlay.gameObject.AddComponent<Image>().color = FormBrowser.OverlayScrim;
        pickerOverlay = overlay.gameObject;

        RectTransform window = Rect("AI 角色选择", overlay, FormBrowser.WindowSize, Vector2.zero);
        window.gameObject.AddComponent<Image>().color = FormBrowser.Sheet;
        AddFrame(window.gameObject, FormBrowser.FrameEdge);

        var header = Rect("选角标题栏", window, new Vector2(FormBrowser.WindowSize.x - 2, 54), new Vector2(0, 242));
        header.gameObject.AddComponent<Image>().color = FormBrowser.Surface;
        var goldTop = Rect("选角顶部金线", window, new Vector2(FormBrowser.WindowSize.x - 2, 2), new Vector2(0, 268));
        goldTop.gameObject.AddComponent<Image>().color = new Color32(238, 193, 121, 195);
        var divider = Rect("选角分割线", window, new Vector2(FormBrowser.WindowSize.x - 2, 1), new Vector2(0, 215));
        divider.gameObject.AddComponent<Image>().color = FormBrowser.Divider;

        pickerTitle = FormBrowser.Label(window, font, "", new Vector2(630, 38), new Vector2(-87, 242), 22);
        pickerTitle.fontStyle = FontStyle.Bold;
        FormBrowser.Button(window, font, "返回", new Vector2(74, 32), new Vector2(368, 242), () => CloseAiPicker());

        aiBrowser = new FormBrowser(window, font);
        pickerStatus = FormBrowser.Label(window, font, "", new Vector2(410, 50), new Vector2(-193, -222), 14);
        pickerStatus.color = FormBrowser.Muted;
        pickerConfirm = FormBrowser.PrimaryButton(window, font, "确认使用此角色", new Vector2(372, 40),
            new Vector2(207, -214), ConfirmAiRole);
        aiBrowser.Changed += RefreshAiPicker;
        pickerOverlay.SetActive(false);
    }

    private void OpenAiPicker(int index)
    {
        FoxRoom room = FindAnyObjectByType<FoxRoom>();
        if (room == null || !room.CanConfigureAi)
            return;
        FoxRoom.AiSlot slot = SlotAt(room, index);
        if (slot == null)
            return;

        pickerRoom = room;
        pickerSlot = slot;
        pickerIndex = index;
        pickerTitle.text = index < 0 ? "选择自动补位角色" : $"为 AI {index + 1} 选择角色";
        var catalog = FormLibrary.ListForBrowser(out pickerWarning);
        if (pickerWarning == null && !catalog.Exists(entry => entry.id == slot.Id))
            pickerWarning = "当前角色已不在本机角色库，请选择新角色后确认。";
        FormBrowser.ClearFocus();
        settingsControls.interactable = false;
        pickerOverlay.SetActive(true);
        aiBrowser.ResetFilters();
        aiBrowser.SetEntries(catalog, false, slot.Id);
    }

    private static FoxRoom.AiSlot SlotAt(FoxRoom room, int index)
    {
        return index == -1 ? room.AutomaticAi : index >= 0 && index < room.AiSlots.Count ? room.AiSlots[index] : null;
    }

    private bool PickerSlotIsAvailable() => pickerRoom != null && pickerRoom.CanConfigureAi
        && SlotAt(pickerRoom, pickerIndex) == pickerSlot;

    private void RefreshAiPicker()
    {
        if (!pickerOverlay.activeSelf)
            return;
        bool eligible = FoxRoom.CanUseAiRole(aiBrowser.Selected, aiBrowser.Atlas);
        pickerConfirm.interactable = PickerSlotIsAvailable() && eligible;
        pickerStatus.text = aiBrowser.Selected != null && !eligible
            ? "角色图集无法读取，请重新保存该角色。"
            : pickerWarning ?? "选定角色将在下局生效。";
    }

    private void ConfirmAiRole()
    {
        if (!PickerSlotIsAvailable() || !FoxRoom.CanUseAiRole(aiBrowser.Selected, aiBrowser.Atlas))
            return;
        if (pickerRoom.SetAiRole(pickerIndex, aiBrowser.Selected))
            CloseAiPicker();
        else
            pickerStatus.text = pickerRoom.AiSettingsNotice;
        RefreshAiSettings();
    }

    internal bool CloseAiPicker()
    {
        if (pickerOverlay == null || !pickerOverlay.activeSelf)
            return false;
        FormBrowser.ClearFocus();
        pickerOverlay.SetActive(false);
        settingsControls.interactable = true;
        aiBrowser.Clear();
        pickerRoom = null;
        pickerSlot = null;
        return true;
    }

    private void OnDestroy() => aiBrowser?.Dispose();

    private void RefreshAiSettings()
    {
        var room = FindAnyObjectByType<FoxRoom>();
        bool host = room != null && room.CanConfigureAi;
        int count = room?.AiSlots.Count ?? 0;
        aiPage = Mathf.Clamp(aiPage, 0, Mathf.Max(0, (count - 1) / 4));
        int humans = room?.Players ?? 0;
        int actual = FoxRoom.AiCountForRound(humans, count);
        aiSummary.text = host ? $"真人 {humans} · 已添加 AI {count} · 开局 {actual} AI" : "仅房主可添加 AI 和选择角色";
        aiAdd.interactable = host && count < room.AvailableAiSlots;
        aiLess.interactable = host && count > 0;
        aiAutomatic.interactable = host;
        aiAutomatic.GetComponentInChildren<Text>().text = "自动补位角色：" + AiRoleName(room?.AutomaticAi) + "  ›";
        for (int row = 0; row < aiRoles.Length; row++)
        {
            int index = aiPage * 4 + row;
            bool exists = host && index < count;
            aiRoles[row].gameObject.SetActive(exists);
            aiRemove[row].gameObject.SetActive(exists);
            if (exists)
                aiRoles[row].GetComponentInChildren<Text>().text = $"AI {index + 1}：{AiRoleName(room.AiSlots[index])}  ›";
        }
        aiPrevious.interactable = host && aiPage > 0;
        aiNext.interactable = host && (aiPage + 1) * 4 < count;
        aiNotice.text = host ? room.AiSettingsNotice : string.Empty;
        aiNotice.gameObject.SetActive(aiNotice.text.Length > 0);
    }

    private static string AiRoleName(FoxRoom.AiSlot slot)
    {
        if (slot == null)
            return "小狐狸";
        string custom = FormLibrary.CustomName(slot.Id);
        return string.IsNullOrEmpty(custom) ? slot.Name : custom;
    }
}
