using System;
using System.Globalization;
using UnityEngine;
using UnityEngine.UI;

public sealed partial class GameAudioSettings : MonoBehaviour
{
    private static readonly Color32 Sheet = FormBrowser.Sheet;
    private static readonly Color32 Surface = FormBrowser.Surface;
    private static readonly Color32 SubHeader = FormBrowser.SubHeader;
    private static readonly Color32 Inset = FormBrowser.Inset;
    private static readonly Color32 Moss = FormBrowser.Moss;
    private static readonly Color32 FrameEdge = FormBrowser.FrameEdge;
    private static readonly Color32 Edge = FormBrowser.Edge;
    private static readonly Color32 Divider = FormBrowser.Divider;
    private static readonly Color32 RowEdge = FormBrowser.RowEdge;
    private static readonly Color32 Ink = FormBrowser.Ink;
    private static readonly Color32 Muted = FormBrowser.Muted;
    private static readonly Color32 Gold = FormBrowser.Gold;
    private static readonly Color32 GoldInk = FormBrowser.GoldInk;
    private static readonly Color32 DangerBg = FormBrowser.DangerBg;
    private static readonly Color32 DangerEdge = FormBrowser.DangerEdge;
    private static readonly Color32 DangerInk = FormBrowser.DangerInk;
    private static readonly Color32 SliderTrack = new(13, 19, 34, 255);
    private static readonly Color32 KnobHighlight = new(252, 238, 198, 255);

    private static Sprite gearSprite;
    private GameAudio audio;
    private Font font;
    private GameObject shade;
    private GameObject roomRules;
    private GameObject competitiveRules, freeModeInfo;
    private InputField skillPointLimitInput;
    private Button applySkillPointLimit, competitiveModeButton, freeModeButton;
    private Text roomRulesStatus;
    private FoxRoom rulesRoom;
    private int renderedSkillPointLimit = -1;
    private bool renderedFreeMode;
    private string roomRulesFeedback = "";

    internal void Initialize(GameAudio owner)
    {
        audio = owner;
        font = FindAnyObjectByType<HudLanguage>()?.ChineseFont ?? Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        var canvas = gameObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 3000;
        var scaler = gameObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1280, 800);
        scaler.matchWidthOrHeight = .5f;
        gameObject.AddComponent<GraphicRaycaster>();

        shade = Rect("音量设置遮罩", transform, Vector2.zero, Vector2.zero).gameObject;
        var full = (RectTransform)shade.transform;
        full.anchorMin = Vector2.zero;
        full.anchorMax = Vector2.one;
        full.offsetMin = full.offsetMax = Vector2.zero;
        shade.AddComponent<Image>().color = FormBrowser.OverlayScrim;

        // Subtle dark outer drop shadow
        var shadow = Rect("设置阴影", shade.transform, new Vector2(746, 566), new Vector2(0, -4));
        shadow.gameObject.AddComponent<Image>().color = new Color32(4, 8, 18, 215);

        // Main flat 0px-radius pixel-cottage panel
        var panel = Rect("设置面板", shade.transform, new Vector2(740, 560), Vector2.zero);
        panel.gameObject.AddComponent<Image>().color = Sheet;
        AddFrame(panel.gameObject, FrameEdge);

        // Top gold hairline
        var topAccent = Rect("顶部金线", panel, new Vector2(740, 2), new Vector2(0, 279));
        topAccent.gameObject.AddComponent<Image>().color = new Color32(238, 193, 121, 185);

        // Header bar
        var header = Rect("标题栏", panel, new Vector2(738, 56), new Vector2(0, 250));
        header.gameObject.AddComponent<Image>().color = Surface;
        var headerLine = Rect("标题分割线", panel, new Vector2(738, 1), new Vector2(0, 222));
        headerLine.gameObject.AddComponent<Image>().color = Divider;

        // Pixel gear emblem
        var emblem = Rect("设置图标", header, new Vector2(22, 22), new Vector2(-338, 0));
        var emblemImg = emblem.gameObject.AddComponent<Image>();
        emblemImg.sprite = GetGearSprite();
        emblemImg.preserveAspect = true;
        emblemImg.raycastTarget = false;

        var title = Label(header, "设置", new Vector2(120, 36), new Vector2(-260, 0), 24, TextAnchor.MiddleLeft, Ink);
        title.fontStyle = FontStyle.Bold;

        var closeBtn = PanelButton(header, "关闭", new Vector2(76, 32), new Vector2(314, 0), GameAudio.ToggleSettings,
            Moss, Edge, Ink, 15);
        closeBtn.name = "关闭设置";

        // Subheader tab bar
        var tabBar = Rect("页签栏", panel, new Vector2(738, 42), new Vector2(0, 200));
        tabBar.gameObject.AddComponent<Image>().color = SubHeader;
        var tabLine = Rect("页签分割线", panel, new Vector2(738, 1), new Vector2(0, 179));
        tabLine.gameObject.AddComponent<Image>().color = Divider;

        // Sound tab content
        var sound = Rect("声音选项", panel, Vector2.zero, Vector2.zero);
        Row(sound, "总音量", 0, 114);
        Row(sound, "背景音乐", 1, 22);
        Row(sound, "战斗音效", 2, -70);
        Row(sound, "界面与提示", 3, -162);

        BuildAiSettings(panel, tabBar, sound.gameObject);
        SetVisible(false);
    }

    internal void SetVisible(bool visible)
    {
        if (!visible)
            CloseAiPicker();
        if (shade != null)
            shade.SetActive(visible);
        if (visible)
        {
            RefreshBalanceConsoleVisibility();
            if (roomRules != null && roomRules.activeInHierarchy)
                RefreshRoomRules(resetInput: true);
            if (balancePanel != null && balancePanel.activeInHierarchy)
                RefreshBalanceConsole();
        }
    }

    private void BuildRoomRules(Transform panel)
    {
        roomRules = Rect("房间规则设置", panel, Vector2.zero, Vector2.zero).gameObject;
        Transform rules = roomRules.transform;

        // Mode card
        var modeCard = Rect("模式卡片", rules, new Vector2(668, 84), new Vector2(0, 108));
        modeCard.gameObject.AddComponent<Image>().color = Inset;
        AddFrame(modeCard.gameObject, RowEdge);
        Label(modeCard, "竞技场模式", new Vector2(180, 32), new Vector2(-220, 0), 18, TextAnchor.MiddleLeft, Ink).fontStyle = FontStyle.Bold;
        competitiveModeButton = PanelButton(modeCard, "竞技模式", new Vector2(138, 38), new Vector2(96, 0), () => SetArenaMode(false), Moss, Edge, Ink, 16);
        freeModeButton = PanelButton(modeCard, "自由模式", new Vector2(138, 38), new Vector2(246, 0), () => SetArenaMode(true), Moss, Edge, Ink, 16);

        // Competitive skill-point limit card
        competitiveRules = Rect("竞技模式技能点", rules, new Vector2(668, 84), new Vector2(0, 8)).gameObject;
        competitiveRules.AddComponent<Image>().color = Inset;
        AddFrame(competitiveRules, RowEdge);
        Transform competitive = competitiveRules.transform;
        Label(competitive, "技能点上限", new Vector2(180, 32), new Vector2(-220, 0), 18, TextAnchor.MiddleLeft, Ink).fontStyle = FontStyle.Bold;
        skillPointLimitInput = FormBrowser.TextInput(competitive, font, "输入技能点上限", new Vector2(180, 38), new Vector2(114, 0));
        skillPointLimitInput.contentType = InputField.ContentType.IntegerNumber;
        skillPointLimitInput.characterLimit = 10;
        skillPointLimitInput.textComponent.fontSize = 18;
        skillPointLimitInput.onValueChanged.AddListener(_ => roomRulesFeedback = "");
        applySkillPointLimit = PanelButton(competitive, "应用", new Vector2(100, 38), new Vector2(265, 0), ApplySkillPointLimit,
            Gold, new Color32(168, 130, 70, 255), GoldInk, 16, bold: true);

        // Free mode info card
        var freeCard = Rect("自由模式说明", rules, new Vector2(668, 68), new Vector2(0, 16));
        freeCard.gameObject.AddComponent<Image>().color = Inset;
        AddFrame(freeCard.gameObject, RowEdge);
        var freeAccent = Rect("自由色条", freeCard, new Vector2(3, 68), new Vector2(-332.5f, 0));
        freeAccent.gameObject.AddComponent<Image>().color = Gold;
        Label(freeCard, "自由模式不限制技能点数与竞技上限，适合创意测试与娱乐对战。", new Vector2(620, 36), new Vector2(6, 0), 15, TextAnchor.MiddleLeft, Muted);
        freeModeInfo = freeCard.gameObject;

        roomRulesStatus = Label(rules, "", new Vector2(668, 36), new Vector2(0, -64), 14, TextAnchor.MiddleLeft, Gold);
        roomRules.SetActive(false);
    }

    private void RefreshRoomRules(bool resetInput = false)
    {
        if (rulesRoom == null) rulesRoom = FindAnyObjectByType<FoxRoom>();
        bool inRoom = rulesRoom != null && rulesRoom.State == FoxRoom.Stage.InRoom;
        int limit = inRoom ? rulesRoom.SkillPointLimit : WorkshopBudget.DefaultLimit;
        bool free = inRoom && rulesRoom.ArenaFreeMode;
        if (resetInput || limit != renderedSkillPointLimit || free != renderedFreeMode)
        {
            renderedSkillPointLimit = limit;
            renderedFreeMode = free;
            skillPointLimitInput.SetTextWithoutNotify(limit.ToString(CultureInfo.InvariantCulture));
            roomRulesFeedback = "";
        }
        bool canEdit = inRoom && rulesRoom.CanConfigureArenaRules;
        competitiveModeButton.interactable = free && canEdit;
        freeModeButton.interactable = !free && canEdit;
        TintMode(competitiveModeButton, !free);
        TintMode(freeModeButton, free);
        competitiveRules.SetActive(!free);
        freeModeInfo.SetActive(free);
        skillPointLimitInput.interactable = applySkillPointLimit.interactable = !free && canEdit;
        roomRulesStatus.text = !inRoom ? "进入房间后可查看与调整房间规则。"
            : !rulesRoom.IsHost ? "仅房主可修改房间规则。"
            : !canEdit ? "本局结束后可修改房间规则。" : roomRulesFeedback;
        roomRulesStatus.color = string.IsNullOrEmpty(roomRulesFeedback) ? Muted : Gold;
    }

    private static void TintMode(Button button, bool selected)
    {
        button.GetComponent<Image>().color = selected ? Gold : Moss;
        if (button.TryGetComponent(out Outline outline))
            outline.effectColor = selected ? new Color32(168, 130, 70, 255) : Edge;
        var text = button.GetComponentInChildren<Text>();
        text.color = selected ? GoldInk : Ink;
        text.fontStyle = selected ? FontStyle.Bold : FontStyle.Normal;
    }

    private void SetArenaMode(bool free)
    {
        if (rulesRoom == null || !rulesRoom.SetArenaFreeMode(free)) return;
        RefreshRoomRules(resetInput: true);
        roomRulesFeedback = free ? "已切换到自由模式。" : "已切换到竞技模式。";
    }

    private void ApplySkillPointLimit()
    {
        if (!int.TryParse(skillPointLimitInput.text, NumberStyles.None, CultureInfo.InvariantCulture, out int limit))
        {
            roomRulesFeedback = "请输入 0 或正整数。";
            return;
        }
        if (rulesRoom == null || !rulesRoom.SetSkillPointLimit(limit)) return;
        RefreshRoomRules();
        roomRulesFeedback = "已应用到本房间。";
    }

    private void Row(Transform parent, string label, int channel, float y)
    {
        var card = Rect(label + "卡片", parent, new Vector2(668, 76), new Vector2(0, y));
        card.gameObject.AddComponent<Image>().color = Inset;
        AddFrame(card.gameObject, RowEdge);

        var title = Label(card, label, new Vector2(320, 28), new Vector2(-150, 16), 18, TextAnchor.MiddleLeft, Ink);
        title.fontStyle = FontStyle.Bold;
        var value = Label(card, "", new Vector2(100, 28), new Vector2(260, 16), 18, TextAnchor.MiddleRight, Gold);
        value.fontStyle = FontStyle.Bold;

        var track = Rect(label + "滑条", card, new Vector2(620, 28), new Vector2(0, -15));
        var bg = Rect("轨道", track, new Vector2(620, 8), Vector2.zero);
        bg.gameObject.AddComponent<Image>().color = SliderTrack;
        AddFrame(bg.gameObject, Divider);

        var area = Rect("填充区域", track, Vector2.zero, Vector2.zero);
        Stretch(area, 0, 10, 0, -10);
        var fill = Rect("填充", area, Vector2.zero, Vector2.zero);
        Stretch(fill, 0, 0, 0, 0);
        fill.gameObject.AddComponent<Image>().color = Gold;

        var handles = Rect("滑块区域", track, Vector2.zero, Vector2.zero);
        Stretch(handles, 10, 0, -10, 0);
        var handle = Rect("滑块", handles, new Vector2(18, 22), Vector2.zero);
        var graphic = handle.gameObject.AddComponent<Image>();
        graphic.color = KnobHighlight;
        AddFrame(handle.gameObject, GoldInk);

        var slider = track.gameObject.AddComponent<Slider>();
        var hit = track.gameObject.AddComponent<Image>();
        hit.color = Color.clear;
        slider.targetGraphic = graphic;
        slider.fillRect = fill;
        slider.handleRect = handle;
        slider.minValue = 0;
        slider.maxValue = 1;
        slider.SetValueWithoutNotify(audio.Volume(channel));
        value.text = Mathf.RoundToInt(slider.value * 100) + "%";
        slider.onValueChanged.AddListener(v =>
        {
            value.text = Mathf.RoundToInt(v * 100) + "%";
            audio.SetVolume(channel, v);
        });
    }

    private Button PanelButton(Transform parent, string text, Vector2 size, Vector2 pos, UnityEngine.Events.UnityAction action,
        Color32 bg, Color32 border, Color32 ink, int fontSize = 16, bool bold = false, TextAnchor anchor = TextAnchor.MiddleCenter)
    {
        var rect = Rect(text, parent, size, pos);
        var img = rect.gameObject.AddComponent<Image>();
        img.color = bg;
        AddFrame(rect.gameObject, border);
        var button = rect.gameObject.AddComponent<Button>();
        button.targetGraphic = img;
        ColorBlock cb = button.colors;
        cb.normalColor = Color.white;
        cb.highlightedColor = new Color(1.12f, 1.12f, 1.12f, 1f);
        cb.pressedColor = new Color(.86f, .86f, .86f, 1f);
        cb.selectedColor = Color.white;
        cb.disabledColor = new Color(.62f, .62f, .68f, .55f);
        cb.fadeDuration = .06f;
        button.colors = cb;
        button.onClick.AddListener(action);
        var label = Label(rect, text, size - new Vector2(14, 0), Vector2.zero, fontSize, anchor, ink);
        if (bold) label.fontStyle = FontStyle.Bold;
        return button;
    }

    private static Outline AddFrame(GameObject go, Color32 color)
    {
        var o = go.AddComponent<Outline>();
        o.effectColor = color;
        o.effectDistance = new Vector2(1f, -1f);
        o.useGraphicAlpha = false;
        return o;
    }

    private Text Label(Transform parent, string text, Vector2 size, Vector2 pos, int pixels, TextAnchor anchor, Color32? color = null)
    {
        var label = Rect(text, parent, size, pos).gameObject.AddComponent<Text>();
        label.text = text;
        label.font = font;
        label.fontSize = pixels;
        label.alignment = anchor;
        label.color = color ?? Ink;
        label.raycastTarget = false;
        return label;
    }

    private static RectTransform Rect(string name, Transform parent, Vector2 size, Vector2 pos)
    {
        var rt = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
        rt.SetParent(parent, false);
        rt.anchorMin = rt.anchorMax = rt.pivot = Vector2.one * .5f;
        rt.sizeDelta = size;
        rt.anchoredPosition = pos;
        return rt;
    }

    private static void Stretch(RectTransform rect, float left, float bottom, float right, float top)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = new Vector2(left, bottom);
        rect.offsetMax = new Vector2(right, top);
    }

    private static Sprite GetGearSprite()
    {
        if (gearSprite != null) return gearSprite;
        string[] rows =
        {
            "......0000......",
            "......0770......",
            "..00..0660..00..",
            ".07600066000670.",
            ".06666677666660.",
            "..066000000660..",
            "000600....006000",
            "07660..00..06670",
            "07660..00..06670",
            "000600....006000",
            "..066000000660..",
            ".06666677666660.",
            ".07600066000670.",
            "..00..0660..00..",
            "......0770......",
            "......0000......"
        };
        const int size = 16;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp
        };
        var pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            pixels[(size - 1 - y) * size + x] = rows[y][x] switch
            {
                '0' => new Color32(18, 23, 42, 255),
                '6' => new Color32(204, 158, 96, 255),
                '7' => new Color32(250, 220, 159, 255),
                _ => default
            };
        }
        tex.SetPixels32(pixels);
        tex.Apply(false, true);
        return gearSprite = Sprite.Create(tex, new Rect(0, 0, size, size), Vector2.one * .5f, size);
    }
}
