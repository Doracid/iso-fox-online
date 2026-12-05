using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.UI;

public sealed partial class GameAudioSettings
{
    private GameObject balancePanel, balanceTabObject;
    private RectTransform balanceListContent;
    private InputField balanceSearchInput;
    private Text balanceSummaryText, balanceStatusText;
    private Button balanceCopyButton, balanceResetAllButton;
    private readonly Button[] balanceCatButtons = new Button[10];
    private readonly List<BalanceRowUi> balanceRows = new();
    private int balanceCategory;
    private string balanceQuery = "";
    private string balanceFeedback = "";
    private int balanceRenderedVersion = -1;

    private sealed class BalanceRowUi
    {
        internal int Index;
        internal GameObject Root;
        internal InputField ValueInput;
        internal Text ValueText;
        internal Button ResetButton;
    }

    private static readonly Color32[] BalanceCategoryColors =
    {
        new(238, 193, 121, 255), // 0 全部
        new(238, 193, 121, 255), // 1 基础
        new(242, 183, 124, 255), // 2 行动
        new(242, 140, 102, 255), // 3 输出
        new(122, 184, 245, 255), // 4 控制
        new(122, 242, 250, 255), // 5 位移
        new(124, 217, 166, 255), // 6 区域
        new(200, 162, 244, 255), // 7 辅助
        new(226, 98, 122, 255),  // 8 契约
        new(238, 193, 121, 255)  // 9 已调
    };

    private static readonly Color32 BuffCyan = new(122, 242, 250, 255);

    private bool IsHostBalanceConsoleAllowed()
    {
        if (rulesRoom == null) rulesRoom = FindAnyObjectByType<FoxRoom>();
        return rulesRoom != null && rulesRoom.State == FoxRoom.Stage.InRoom && rulesRoom.IsHost;
    }

    private void BuildBalanceConsole(Transform panel)
    {
        balancePanel = Rect("数值控制台", panel, Vector2.zero, Vector2.zero).gameObject;
        Transform root = balancePanel.transform;

        // Category filter bar (10 compact pills across 668px)
        const float pillW = 64f, pillGap = 3f;
        float startX = -334f + pillW * .5f;
        for (int i = 0; i < WorkshopBalanceTuning.CategoryNames.Length; i++)
        {
            int cat = i;
            float x = startX + i * (pillW + pillGap);
            balanceCatButtons[i] = PanelButton(root, WorkshopBalanceTuning.CategoryNames[i],
                new Vector2(pillW, 28), new Vector2(x, 148), () =>
                {
                    balanceCategory = cat;
                    RebuildBalanceRows();
                }, Inset, RowEdge, Muted, 13);
        }

        // Search + summary + Copy/Reset bar
        var tools = Rect("控制台工具栏", root, new Vector2(668, 40), new Vector2(0, 106));
        tools.gameObject.AddComponent<Image>().color = Inset;
        AddFrame(tools.gameObject, RowEdge);

        balanceSearchInput = FormBrowser.TextInput(tools, font, "搜索节点名…", new Vector2(210, 28), new Vector2(-218, 0));
        balanceSearchInput.textComponent.fontSize = 14;
        balanceSearchInput.onValueChanged.AddListener(value =>
        {
            balanceQuery = value ?? "";
            RebuildBalanceRows();
        });

        balanceSummaryText = Label(tools, "已调 0 项", new Vector2(140, 28), new Vector2(-24, 0), 14, TextAnchor.MiddleCenter, Muted);
        balanceCopyButton = PanelButton(tools, "复制参数", new Vector2(96, 28), new Vector2(168, 0), CopyBalanceJson,
            Moss, Edge, Ink, 13);
        balanceResetAllButton = PanelButton(tools, "全部重置", new Vector2(96, 28), new Vector2(272, 0), ResetAllBalance,
            DangerBg, DangerEdge, DangerInk, 13);

        // Scrollable module list viewport
        var listFrame = Rect("控制台列表框", root, new Vector2(668, 266), new Vector2(0, -54));
        listFrame.gameObject.AddComponent<Image>().color = new Color32(14, 20, 35, 255);
        AddFrame(listFrame.gameObject, RowEdge);

        var viewport = Rect("列表视口", listFrame, new Vector2(656, 258), new Vector2(-4, 0));
        viewport.gameObject.AddComponent<RectMask2D>();
        viewport.gameObject.AddComponent<Image>().color = Color.clear;

        balanceListContent = Rect("列表内容", viewport, new Vector2(650, 258), Vector2.zero);
        balanceListContent.anchorMin = new Vector2(0, 1);
        balanceListContent.anchorMax = new Vector2(1, 1);
        balanceListContent.pivot = new Vector2(.5f, 1);
        balanceListContent.anchoredPosition = Vector2.zero;

        var scroll = listFrame.gameObject.AddComponent<ScrollRect>();
        scroll.viewport = viewport;
        scroll.content = balanceListContent;
        scroll.horizontal = false;
        scroll.vertical = true;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 32f;

        // Subtle right-edge scrollbar
        var trackRt = Rect("滚动条轨道", listFrame, new Vector2(6, 254), new Vector2(328, 0));
        trackRt.gameObject.AddComponent<Image>().color = SliderTrack;
        var handleRt = Rect("滚动滑块", trackRt, Vector2.zero, Vector2.zero);
        handleRt.anchorMin = Vector2.zero;
        handleRt.anchorMax = Vector2.one;
        handleRt.offsetMin = handleRt.offsetMax = Vector2.zero;
        var handleImg = handleRt.gameObject.AddComponent<Image>();
        handleImg.color = Edge;
        var bar = trackRt.gameObject.AddComponent<Scrollbar>();
        bar.direction = Scrollbar.Direction.BottomToTop;
        bar.handleRect = handleRt;
        bar.targetGraphic = handleImg;
        scroll.verticalScrollbar = bar;
        scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;

        // Bottom live status / help line
        balanceStatusText = Label(root, "", new Vector2(668, 42), new Vector2(0, -214), 13, TextAnchor.MiddleLeft, Muted);
        balancePanel.SetActive(false);
    }

    private void RefreshBalanceConsoleVisibility()
    {
        bool allowed = IsHostBalanceConsoleAllowed();
        if (balanceTabObject != null && balanceTabObject.activeSelf != allowed)
            balanceTabObject.SetActive(allowed);
        if (!allowed && balancePanel != null && balancePanel.activeSelf)
            SelectSettingsTab(0);
    }

    private void RefreshBalanceConsole()
    {
        RefreshBalanceConsoleVisibility();
        if (balancePanel == null || !balancePanel.activeSelf) return;
        if (balanceRenderedVersion != WorkshopBalanceTuning.Version || balanceRows.Count == 0)
            RebuildBalanceRows();
        else
            RefreshBalanceHeader();
    }

    private void RefreshBalanceHeader()
    {
        for (int i = 0; i < balanceCatButtons.Length; i++)
        {
            if (balanceCatButtons[i] == null) continue;
            bool selected = i == balanceCategory;
            balanceCatButtons[i].GetComponent<Image>().color = selected ? Gold : Inset;
            if (balanceCatButtons[i].TryGetComponent(out Outline outline))
                outline.effectColor = selected ? new Color32(168, 130, 70, 255) : RowEdge;
            var txt = balanceCatButtons[i].GetComponentInChildren<Text>();
            txt.color = selected ? GoldInk : Muted;
            txt.fontStyle = selected ? FontStyle.Bold : FontStyle.Normal;
        }
        int mod = WorkshopBalanceTuning.ModifiedCount;
        balanceSummaryText.text = mod > 0 ? $"已调 {mod} 项" : "全部默认 (1.00×)";
        balanceSummaryText.color = mod > 0 ? Gold : Muted;
        balanceResetAllButton.interactable = mod > 0;
        balanceStatusText.text = !string.IsNullOrEmpty(balanceFeedback)
            ? balanceFeedback
            : "倍率 1.00 = 默认；>1 提高点数消耗（削弱超标），<1 降低消耗（加强冷门）。每次修改实时同步全房并自动保存。";
        balanceStatusText.color = !string.IsNullOrEmpty(balanceFeedback) ? Gold : Muted;
    }

    private void RebuildBalanceRows()
    {
        balanceRenderedVersion = WorkshopBalanceTuning.Version;
        for (int i = 0; i < balanceRows.Count; i++)
            if (balanceRows[i].Root != null) Destroy(balanceRows[i].Root);
        balanceRows.Clear();

        string q = (balanceQuery ?? "").Trim();
        const float rowH = 36f, gap = 4f;
        int visibleIndex = 0;

        for (int i = 0; i < WorkshopBalanceTuning.Entries.Length; i++)
        {
            var entry = WorkshopBalanceTuning.Entries[i];
            if (balanceCategory == 9)
            {
                if (!WorkshopBalanceTuning.IsModified(entry.Index)) continue;
            }
            else if (balanceCategory != 0 && entry.Category != balanceCategory)
            {
                continue;
            }
            if (!string.IsNullOrEmpty(q)
                && entry.Label.IndexOf(q, System.StringComparison.OrdinalIgnoreCase) < 0
                && entry.Key.IndexOf(q, System.StringComparison.OrdinalIgnoreCase) < 0
                && entry.CategoryLabel.IndexOf(q, System.StringComparison.OrdinalIgnoreCase) < 0)
            {
                continue;
            }

            float y = -visibleIndex * (rowH + gap) - rowH * .5f - 4f;
            var rowRt = Rect("调参行_" + entry.Key, balanceListContent, new Vector2(644, rowH), new Vector2(0, y));
            rowRt.anchorMin = new Vector2(.5f, 1f);
            rowRt.anchorMax = new Vector2(.5f, 1f);
            rowRt.gameObject.AddComponent<Image>().color = Inset;
            AddFrame(rowRt.gameObject, RowEdge);

            // Category accent bar
            var accent = Rect("色条", rowRt, new Vector2(3, rowH), new Vector2(-320.5f, 0));
            accent.gameObject.AddComponent<Image>().color = BalanceCategoryColors[entry.Category];

            // Label & category chip
            var nameLbl = Label(rowRt, entry.Label, new Vector2(246, 28), new Vector2(-184, 0), 14, TextAnchor.MiddleLeft, Ink);
            nameLbl.fontStyle = FontStyle.Bold;
            Label(rowRt, entry.CategoryLabel, new Vector2(54, 24), new Vector2(-24, 0), 12, TextAnchor.MiddleCenter, BalanceCategoryColors[entry.Category]);

            int idx = entry.Index;
            PanelButton(rowRt, "−0.1", new Vector2(50, 26), new Vector2(54, 0), () => StepBalance(idx, -.10f),
                Moss, Edge, Ink, 13, bold: true);

            var input = FormBrowser.TextInput(rowRt, font, "1.00", new Vector2(78, 26), new Vector2(124, 0));
            input.contentType = InputField.ContentType.DecimalNumber;
            input.characterLimit = 5;
            input.textComponent.fontSize = 14;
            input.textComponent.alignment = TextAnchor.MiddleCenter;

            PanelButton(rowRt, "+0.1", new Vector2(50, 26), new Vector2(194, 0), () => StepBalance(idx, .10f),
                Moss, Edge, Ink, 13, bold: true);

            var resetBtn = PanelButton(rowRt, "重置", new Vector2(56, 26), new Vector2(262, 0), () => ApplyBalanceValue(idx, 1f),
                Surface, RowEdge, Muted, 12);

            var ui = new BalanceRowUi
            {
                Index = idx,
                Root = rowRt.gameObject,
                ValueInput = input,
                ValueText = input.textComponent,
                ResetButton = resetBtn
            };
            UpdateBalanceRowDisplay(ui);

            input.onEndEdit.AddListener(text =>
            {
                if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed))
                    ApplyBalanceValue(idx, parsed);
                else
                    UpdateBalanceRowDisplay(ui);
            });

            balanceRows.Add(ui);
            visibleIndex++;
        }

        if (visibleIndex == 0)
        {
            var emptyRt = Rect("空提示", balanceListContent, new Vector2(620, 48), new Vector2(0, -34));
            emptyRt.anchorMin = new Vector2(.5f, 1f);
            emptyRt.anchorMax = new Vector2(.5f, 1f);
            Label(emptyRt, balanceCategory == 9 ? "当前还没有修改任何参数。" : "没有匹配的模块项。",
                new Vector2(600, 36), Vector2.zero, 15, TextAnchor.MiddleCenter, Muted);
            balanceRows.Add(new BalanceRowUi { Index = -1, Root = emptyRt.gameObject });
        }

        float totalHeight = Mathf.Max(258f, visibleIndex * (rowH + gap) + 12f);
        balanceListContent.sizeDelta = new Vector2(650, totalHeight);
        RefreshBalanceHeader();
    }

    private void UpdateBalanceRowDisplay(BalanceRowUi ui)
    {
        if (ui == null || ui.Index < 0 || ui.ValueInput == null) return;
        float val = WorkshopBalanceTuning.Get(ui.Index);
        ui.ValueInput.SetTextWithoutNotify(val.ToString("0.00", CultureInfo.InvariantCulture));
        bool modified = WorkshopBalanceTuning.IsModified(ui.Index);
        ui.ValueText.color = !modified ? Ink : val > 1f ? Gold : BuffCyan;
        ui.ValueText.fontStyle = modified ? FontStyle.Bold : FontStyle.Normal;
        if (ui.ResetButton != null) ui.ResetButton.gameObject.SetActive(modified);
    }

    private void StepBalance(int index, float delta)
    {
        ApplyBalanceValue(index, WorkshopBalanceTuning.Get(index) + delta);
    }

    private void ApplyBalanceValue(int index, float value)
    {
        if (!IsHostBalanceConsoleAllowed()) return;
        bool changed = WorkshopBalanceTuning.Set(index, value);
        if (changed)
        {
            WorkshopBalanceTuning.SaveToDisk();
            rulesRoom.PublishBalanceTuning(WorkshopBalanceTuning.WireString);
            balanceRenderedVersion = WorkshopBalanceTuning.Version;
            var entry = WorkshopBalanceTuning.Entries[index];
            balanceFeedback = $"已同步全房：{entry.Label} → {WorkshopBalanceTuning.Get(index):0.00}×";
        }
        if (balanceCategory == 9 && changed)
            RebuildBalanceRows();
        else
        {
            for (int i = 0; i < balanceRows.Count; i++)
                if (balanceRows[i].Index == index) UpdateBalanceRowDisplay(balanceRows[i]);
            RefreshBalanceHeader();
        }
    }

    private void ResetAllBalance()
    {
        if (!IsHostBalanceConsoleAllowed()) return;
        if (WorkshopBalanceTuning.ResetAll())
        {
            WorkshopBalanceTuning.SaveToDisk();
            rulesRoom.PublishBalanceTuning(WorkshopBalanceTuning.WireString);
            balanceFeedback = "已将全部模块消耗重置为 1.00× 并同步全房。";
            RebuildBalanceRows();
        }
    }

    private void CopyBalanceJson()
    {
        GUIUtility.systemCopyBuffer = WorkshopBalanceTuning.ExportReadableJson();
        balanceFeedback = WorkshopBalanceTuning.ModifiedCount > 0
            ? "已复制当前调参 JSON 到剪贴板，可直接发给开发者固化为正式数值。"
            : "当前全部为默认值（已复制空 JSON）。";
        RefreshBalanceHeader();
    }
}
