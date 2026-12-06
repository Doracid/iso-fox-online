using UnityEngine;
using UnityEngine.UI;

public sealed class RoomMenu : MonoBehaviour
{
    private const float DirectHeaderWidth = 436f, RelayHeaderWidth = 396f, HeaderHeight = 38f;
    private const float StartPanelWidth = 490f, StartPanelHeight = 240f, StartPadding = 28f;
    private const float StartContentWidth = StartPanelWidth - 2f * StartPadding;
    [SerializeField] private FoxRoom room;
    [SerializeField] private HudLanguage language;
    [SerializeField] private GameObject form;
    [SerializeField] private GameObject badge;
    [SerializeField] private Text title;
    [SerializeField] private GameObject gameTitle;
    [SerializeField] private InputField joinField;
    [SerializeField] private Text notice;
    [SerializeField] private Text players;
    [SerializeField] private Text share;
    [SerializeField] private Button relayTab;
    [SerializeField] private Button directTab;
    [SerializeField] private Button create;
    [SerializeField] private Button join;
    [SerializeField] private Button copy;
    [SerializeField] private Button leave;

    private FoxRoom.Mode mode;
    private double copiedUntil;
    private bool rendered;
    private FoxRoom.Stage lastStage;
    private FoxRoom.Status lastStatus;
    private int lastPlayers;
    private bool lastCopied;
    private bool lastShowRoomHeader;
    private Text placeholder;
    private Image emptyCaret;
    private double emptyCaretStartedAt;
    private bool showingEmptyCaret;
    private Text copyLabel;
    private Text leaveLabel;
    private CityMinimap minimap;
    private RectTransform startPanel, startSurface, startShadow, startNoticeBand;

    private void Start()
    {
        if (language.ChineseFont != null)
        {
            foreach (Text text in GetComponentsInChildren<Text>(true))
                text.font = language.ChineseFont;
        }

        placeholder = (Text)joinField.placeholder;
        copyLabel = copy.GetComponentInChildren<Text>(true);
        leaveLabel = leave.GetComponentInChildren<Text>(true);
        gameTitle.SetActive(false);
        title.supportRichText = true;
        title.text = $"<color=#EEC179>{Application.version}</color> {T("林间的魔女小屋", "Witch's Cottage")}";
        create.GetComponentInChildren<Text>().text = T("创建房间", "Create room");
        join.GetComponentInChildren<Text>().text = T("加入房间", "Join room");

        if (relayTab != null) relayTab.gameObject.SetActive(false);
        if (directTab != null) directTab.gameObject.SetActive(false);
        create.onClick.AddListener(() => room.Create(mode));
        join.onClick.AddListener(() => room.Join(mode, joinField.text));
        copy.onClick.AddListener(CopyAddress);
        leave.onClick.AddListener(room.Leave);
        StyleStartForm();
        InitializeJoinCaret();
        StyleRoomHeader();
        minimap = CityMinimap.Create(transform, title.font, language.ChineseFont != null);
        SelectMode(FoxRoom.Mode.Relay);
    }

    private void StyleStartForm()
    {
        if (form == null) return;
        // Replace bright milky wash with deep moonlit navy scrim so the lotus pond shines through.
        if (form.TryGetComponent(out Image scrim))
        {
            scrim.sprite = null;
            scrim.type = Image.Type.Simple;
            scrim.color = new Color32(8, 13, 25, 146);
        }

        Transform formTf = form.transform;
        if (formTf.Find("Panel shadow") is RectTransform shadowRt && shadowRt.TryGetComponent(out Image shadowImg))
        {
            shadowImg.sprite = null;
            shadowImg.type = Image.Type.Simple;
            shadowImg.color = new Color32(4, 8, 18, 220);
            startShadow = shadowRt;
            shadowRt.sizeDelta = new Vector2(StartPanelWidth + 6f, StartPanelHeight + 6f);
            shadowRt.anchoredPosition = new Vector2(0f, -5f);
        }

        Transform panel = formTf.Find("Room panel");
        if (panel == null) return;
        if (panel is RectTransform panelRt)
        {
            startPanel = panelRt;
            panelRt.sizeDelta = new Vector2(StartPanelWidth, StartPanelHeight);
        }
        if (panel.TryGetComponent(out Image panelBorder))
        {
            panelBorder.sprite = null;
            panelBorder.type = Image.Type.Simple;
            panelBorder.color = FormBrowser.FrameEdge;
        }

        if (panel.Find("Panel surface") is RectTransform surfaceRt && surfaceRt.TryGetComponent(out Image surfaceImg))
        {
            startSurface = surfaceRt;
            surfaceRt.sizeDelta = new Vector2(StartPanelWidth - 2f, StartPanelHeight - 2f);
            surfaceImg.sprite = null;
            surfaceImg.type = Image.Type.Simple;
            surfaceImg.color = new Color32(16, 22, 38, 248);

            // Compact header with aligned portrait and title.
            var headerBand = new GameObject("Header band", typeof(RectTransform), typeof(Image)).GetComponent<RectTransform>();
            headerBand.SetParent(surfaceRt, false);
            headerBand.anchorMin = new Vector2(0f, 1f);
            headerBand.anchorMax = new Vector2(1f, 1f);
            headerBand.pivot = new Vector2(.5f, 1f);
            headerBand.sizeDelta = new Vector2(0f, 82f);
            headerBand.anchoredPosition = Vector2.zero;
            var hbImg = headerBand.GetComponent<Image>();
            hbImg.color = FormBrowser.Surface;
            hbImg.raycastTarget = false;

            var goldRule = new GameObject("Top gold line", typeof(RectTransform), typeof(Image)).GetComponent<RectTransform>();
            goldRule.SetParent(headerBand, false);
            goldRule.anchorMin = new Vector2(0f, 1f);
            goldRule.anchorMax = new Vector2(1f, 1f);
            goldRule.pivot = new Vector2(.5f, 1f);
            goldRule.sizeDelta = new Vector2(0f, 2f);
            goldRule.anchoredPosition = Vector2.zero;
            var grImg = goldRule.GetComponent<Image>();
            grImg.color = new Color32(238, 193, 121, 200);
            grImg.raycastTarget = false;

            var divLine = new GameObject("Header divider", typeof(RectTransform), typeof(Image)).GetComponent<RectTransform>();
            divLine.SetParent(headerBand, false);
            divLine.anchorMin = new Vector2(0f, 0f);
            divLine.anchorMax = new Vector2(1f, 0f);
            divLine.pivot = new Vector2(.5f, 0f);
            divLine.sizeDelta = new Vector2(0f, 1f);
            divLine.anchoredPosition = Vector2.zero;
            var dlImg = divLine.GetComponent<Image>();
            dlImg.color = FormBrowser.Divider;
            dlImg.raycastTarget = false;

            // Connection feedback gets space only while it has a message.
            var footerBand = new GameObject("Footer band", typeof(RectTransform), typeof(Image)).GetComponent<RectTransform>();
            footerBand.SetParent(surfaceRt, false);
            footerBand.anchorMin = new Vector2(0f, 0f);
            footerBand.anchorMax = new Vector2(1f, 0f);
            footerBand.pivot = new Vector2(.5f, 0f);
            startNoticeBand = footerBand;
            footerBand.sizeDelta = new Vector2(0f, 60f);
            footerBand.gameObject.SetActive(false);
            footerBand.anchoredPosition = Vector2.zero;
            var fbImg = footerBand.GetComponent<Image>();
            fbImg.color = FormBrowser.SubHeader;
            fbImg.raycastTarget = false;

            var footerRule = new GameObject("Footer divider", typeof(RectTransform), typeof(Image)).GetComponent<RectTransform>();
            footerRule.SetParent(footerBand, false);
            footerRule.anchorMin = new Vector2(0f, 1f);
            footerRule.anchorMax = new Vector2(1f, 1f);
            footerRule.pivot = new Vector2(.5f, 1f);
            footerRule.sizeDelta = new Vector2(0f, 1f);
            footerRule.anchoredPosition = Vector2.zero;
            var frImg = footerRule.GetComponent<Image>();
            frImg.color = FormBrowser.RowEdge;
            frImg.raycastTarget = false;
        }

        // Frame witch portrait cleanly inside header, left-aligned with x=30 controls
        if (panel.Find("Witch portrait") is RectTransform portrait)
        {
            portrait.anchoredPosition = new Vector2(31f, -17f);
            portrait.sizeDelta = new Vector2(48f, 48f);
            var frameBg = new GameObject("Portrait frame", typeof(RectTransform), typeof(Image)).GetComponent<RectTransform>();
            frameBg.SetParent(panel, false);
            frameBg.SetSiblingIndex(portrait.GetSiblingIndex());
            frameBg.anchorMin = portrait.anchorMin;
            frameBg.anchorMax = portrait.anchorMax;
            frameBg.pivot = portrait.pivot;
            frameBg.anchoredPosition = new Vector2(StartPadding, -14f);
            frameBg.sizeDelta = new Vector2(54f, 54f);
            var fImg = frameBg.GetComponent<Image>();
            fImg.color = FormBrowser.Inset;
            fImg.raycastTarget = false;
            var fOut = frameBg.gameObject.AddComponent<Outline>();
            fOut.effectColor = FormBrowser.Edge;
            fOut.effectDistance = new Vector2(1f, -1f);
            fOut.useGraphicAlpha = false;
        }

        // Title styling (vertically centered with witch portrait)
        title.color = FormBrowser.Ink;
        title.fontStyle = FontStyle.Bold;
        title.fontSize = 25;
        title.alignment = TextAnchor.MiddleLeft;
        title.rectTransform.anchoredPosition = new Vector2(98f, -19f);
        title.rectTransform.sizeDelta = new Vector2(360f, 44f);

        // Join room code input (balanced body spacing)
        if (joinField != null)
        {
            var jrt = (RectTransform)joinField.transform;
            PlaceStartControl(jrt, StartPadding, 104f, 274f, 44f);
            if (joinField.TryGetComponent(out Image outerField))
            {
                outerField.sprite = null;
                outerField.type = Image.Type.Simple;
                outerField.color = FormBrowser.Edge;
            }
            if (joinField.transform.Find("Input background") is RectTransform bgRt && bgRt.TryGetComponent(out Image bgImg))
            {
                bgImg.sprite = null;
                bgImg.type = Image.Type.Simple;
                bgImg.color = FormBrowser.Inset;
                bgRt.anchorMin = Vector2.zero;
                bgRt.anchorMax = Vector2.one;
                bgRt.offsetMin = Vector2.one;
                bgRt.offsetMax = -Vector2.one;
            }
            joinField.textComponent.color = FormBrowser.Ink;
            joinField.textComponent.fontSize = 17;
            joinField.selectionColor = new Color32(73, 108, 168, 128);
            if (placeholder != null)
            {
                placeholder.color = FormBrowser.Muted;
                placeholder.fontSize = 16;
            }
        }

        // Join button (secondary Moss)
        if (join != null)
            PlaceStartControl((RectTransform)join.transform, 314f, 104f, 148f, 44f);
        StyleStartButton(join, FormBrowser.Moss, FormBrowser.Edge, FormBrowser.Ink, 16, bold: true);

        // Create room button (primary Gold CTA matching CharacterWorkshop & FormBrowser)
        if (create != null)
        {
            var crt = (RectTransform)create.transform;
            PlaceStartControl(crt, StartPadding, 164f, StartContentWidth, 48f);
        }
        StyleStartButton(create, FormBrowser.Gold, new Color32(168, 130, 70, 255), FormBrowser.GoldInk, 18, bold: true);

        if (notice != null)
        {
            PlaceStartControl(notice.rectTransform, StartPadding, StartPanelHeight + 12f, StartContentWidth, 36f);
            notice.alignment = TextAnchor.MiddleLeft;
            notice.color = FormBrowser.Muted;
            notice.fontSize = 13;
        }

        LayoutStartNotice();

        static void StyleStartButton(Button btn, Color32 bg, Color32 border, Color32 ink, int fontSize, bool bold)
        {
            if (btn == null) return;
            if (btn.TryGetComponent(out Image img))
            {
                img.sprite = null;
                img.type = Image.Type.Simple;
                img.color = bg;
            }
            Outline outline = btn.GetComponent<Outline>() ?? btn.gameObject.AddComponent<Outline>();
            outline.effectColor = border;
            outline.effectDistance = new Vector2(1f, -1f);
            outline.useGraphicAlpha = false;
            ColorBlock cb = btn.colors;
            cb.normalColor = Color.white;
            cb.highlightedColor = new Color(1.12f, 1.12f, 1.12f, 1f);
            cb.pressedColor = new Color(.86f, .86f, .86f, 1f);
            cb.selectedColor = Color.white;
            cb.disabledColor = new Color(.62f, .62f, .68f, .55f);
            cb.fadeDuration = .06f;
            btn.colors = cb;
            Text lbl = btn.GetComponentInChildren<Text>(true);
            if (lbl != null)
            {
                lbl.rectTransform.anchorMin = Vector2.zero;
                lbl.rectTransform.anchorMax = Vector2.one;
                lbl.rectTransform.offsetMin = Vector2.zero;
                lbl.rectTransform.offsetMax = Vector2.zero;
                lbl.color = ink;
                lbl.fontSize = fontSize;
                lbl.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
            }
        }
    }

    private static void PlaceStartControl(RectTransform rect, float x, float y, float width, float height)
    {
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
        rect.anchoredPosition = new Vector2(x, -y);
        rect.sizeDelta = new Vector2(width, height);
    }

    private void LayoutStartNotice()
    {
        if (startPanel == null) return;
        bool visible = notice != null && !string.IsNullOrWhiteSpace(notice.text);
        float textHeight = visible ? Mathf.Max(36f, Mathf.Ceil(notice.preferredHeight)) : 0f;
        float footerHeight = visible ? textHeight + 24f : 0f;
        float height = StartPanelHeight + footerHeight;
        startPanel.sizeDelta = new Vector2(StartPanelWidth, height);
        if (startSurface != null) startSurface.sizeDelta = new Vector2(StartPanelWidth - 2f, height - 2f);
        if (startShadow != null) startShadow.sizeDelta = new Vector2(StartPanelWidth + 6f, height + 6f);
        if (startNoticeBand != null)
        {
            startNoticeBand.gameObject.SetActive(visible);
            startNoticeBand.sizeDelta = new Vector2(0f, footerHeight);
        }
        if (notice != null)
        {
            notice.gameObject.SetActive(visible);
            notice.rectTransform.sizeDelta = new Vector2(StartContentWidth, textHeight);
        }
    }

    private void StyleRoomHeader()
    {
        var parent = (RectTransform)badge.transform;
        parent.sizeDelta = new Vector2(DirectHeaderWidth, HeaderHeight);
        if (badge.TryGetComponent(out Image outer)) outer.enabled = false;
        if (parent.Find("Badge surface") is RectTransform surface)
        {
            surface.anchorMin = Vector2.zero;
            surface.anchorMax = Vector2.one;
            surface.offsetMin = Vector2.one;
            surface.offsetMax = -Vector2.one;
            var background = surface.GetComponent<Image>();
            MoonlightHudStyle.Frame(background, 3f, MoonlightHudStyle.Surface, highlightTop: true);
            background.raycastTarget = false;
        }

        AddMark("Room status", 0f, 12f, 4f, 4f, MoonlightHudStyle.Mint);
        AddMark("Room actions divider", 1f, -132f, 1f, 18f, MoonlightHudStyle.Divider);
        Place(players.rectTransform, 25f, 0f, 51f, HeaderHeight);
        players.color = MoonlightHudStyle.Ink;
        players.fontSize = 14;
        RectTransform address = share.rectTransform;
        address.anchorMin = new Vector2(0f, .5f);
        address.anchorMax = new Vector2(1f, .5f);
        address.offsetMin = new Vector2(80f, -HeaderHeight * .5f);
        address.offsetMax = new Vector2(-187f, HeaderHeight * .5f);
        share.color = MoonlightHudStyle.Muted;
        share.fontSize = 12;
        share.supportRichText = true;

        Button settings = Instantiate(copy, parent);
        settings.name = "Audio settings";
        settings.onClick = new Button.ButtonClickedEvent();
        settings.onClick.AddListener(GameAudio.ToggleSettings);
        settings.GetComponentInChildren<Text>(true).text = T("设置", "Settings");
        StyleAction(copy, -185f, 47f, MoonlightHudStyle.Raised);
        StyleAction(settings, -126f, 50f);
        StyleAction(leave, -74f, 68f, ink: MoonlightHudStyle.Muted);

        void AddMark(string name, float anchor, float x, float width, float height, Color tint)
        {
            var mark = new GameObject(name, typeof(RectTransform)).AddComponent<Image>();
            mark.rectTransform.SetParent(parent, false);
            mark.rectTransform.anchorMin = mark.rectTransform.anchorMax = new Vector2(anchor, .5f);
            mark.rectTransform.pivot = new Vector2(0f, .5f);
            Place(mark.rectTransform, x, 0f, width, height);
            mark.color = tint;
            mark.raycastTarget = false;
        }

        static void StyleAction(Button button, float x, float width, Color32? fill = null, Color32? ink = null)
        {
            var rect = (RectTransform)button.transform;
            rect.anchorMin = rect.anchorMax = Vector2.one;
            rect.pivot = Vector2.up;
            Place(rect, x, -6f, width, 26f);
            MoonlightHudStyle.Action(button, fill, ink);
            Text label = button.GetComponentInChildren<Text>(true);
            label.fontSize = 12;
            label.rectTransform.anchorMin = Vector2.zero;
            label.rectTransform.anchorMax = Vector2.one;
            label.rectTransform.offsetMin = new Vector2(2f, 0f);
            label.rectTransform.offsetMax = new Vector2(-2f, 0f);
        }

        static void Place(RectTransform rect, float x, float y, float width, float height)
        {
            rect.anchoredPosition = new Vector2(x, y);
            rect.sizeDelta = new Vector2(width, height);
        }
    }

    private void SelectMode(FoxRoom.Mode selection)
    {
        if (room.State != FoxRoom.Stage.Ready)
            return;
        if (rendered && selection != mode)
            joinField.text = string.Empty;

        mode = FoxRoom.Mode.Relay;
        room.ClearNotice();
        if (relayTab != null) relayTab.gameObject.SetActive(false);
        if (directTab != null) directTab.gameObject.SetActive(false);
        placeholder.text = T("输入房间码", "Enter room code");
        rendered = false;
        Refresh();
    }

    private void Update()
    {
        Refresh();
    }

    private void InitializeJoinCaret()
    {
        Text label = joinField.textComponent;
        joinField.customCaretColor = true;
        joinField.caretColor = label.color;
        joinField.caretWidth = 2;
        joinField.caretBlinkRate = 1.4f;

        // The native caret has no text line to measure while the field is empty.
        emptyCaret = new GameObject("Empty join caret", typeof(Image)).GetComponent<Image>();
        RectTransform caret = emptyCaret.rectTransform;
        caret.SetParent(label.rectTransform, false);
        caret.anchorMin = caret.anchorMax = caret.pivot = new Vector2(0f, 0.5f);
        caret.anchoredPosition = Vector2.zero;
        caret.sizeDelta = new Vector2(joinField.caretWidth, label.fontSize + 2);
        emptyCaret.color = label.color;
        emptyCaret.raycastTarget = false;
        emptyCaret.enabled = false;
    }

    private void LateUpdate()
    {
        bool emptyAndFocused = joinField.isFocused && joinField.IsInteractable()
            && joinField.text.Length == 0 && string.IsNullOrEmpty(Input.compositionString);
        double now = Time.unscaledTimeAsDouble;
        if (emptyAndFocused != showingEmptyCaret)
        {
            showingEmptyCaret = emptyAndFocused;
            emptyCaretStartedAt = now;
            joinField.caretColor = emptyAndFocused ? Color.clear : emptyCaret.color;
            if (!emptyAndFocused)
                placeholder.enabled = joinField.textComponent.text.Length == 0;
        }
        if (emptyAndFocused)
            placeholder.enabled = false;

        emptyCaret.enabled = emptyAndFocused && ((now - emptyCaretStartedAt) * joinField.caretBlinkRate) % 1d < 0.5d;
    }

    private void CopyAddress()
    {
        GUIUtility.systemCopyBuffer = room.ShareValue;
        copiedUntil = Time.unscaledTimeAsDouble + 1.4d;
        Refresh();
    }

    private void Refresh()
    {
        FoxRoom.Stage stage = room.State;
        FoxRoom.Status status = room.Message;
        int count = room.Players;
        bool copied = Time.unscaledTimeAsDouble < copiedUntil;
        bool inRoom = stage == FoxRoom.Stage.InRoom;
        bool showRoomHeader = inRoom && !room.LocalPlayerInArena;
        minimap.gameObject.SetActive(showRoomHeader && !room.LocalPlayerInChallenge);
        if (rendered && stage == lastStage && status == lastStatus && count == lastPlayers && copied == lastCopied
            && showRoomHeader == lastShowRoomHeader)
            return;

        rendered = true;
        lastStage = stage;
        lastStatus = status;
        lastPlayers = count;
        lastCopied = copied;
        lastShowRoomHeader = showRoomHeader;

        bool ready = stage == FoxRoom.Stage.Ready;
        bool relayBlocked = mode == FoxRoom.Mode.Relay && !room.HasRelayProject;
        form.SetActive(!inRoom);
        badge.SetActive(showRoomHeader);
        relayTab.interactable = ready;
        directTab.interactable = ready;
        create.interactable = ready && !relayBlocked;
        join.interactable = ready && !relayBlocked;
        joinField.interactable = ready && !relayBlocked;

        if (inRoom)
        {
            players.text = T($"{count}/{FoxRoom.Capacity} 人", $"{count}/{FoxRoom.Capacity}");
            bool relay = room.ConnectionMode == FoxRoom.Mode.Relay;
            ((RectTransform)badge.transform).sizeDelta = new Vector2(relay ? RelayHeaderWidth : DirectHeaderWidth, HeaderHeight);
            string label = relay ? T("房间码", "Code") : T("地址", "IP");
            share.text = $"{label}  <color=#{ColorUtility.ToHtmlStringRGB(MoonlightHudStyle.Ink)}>{room.ShareValue}</color>";
            copyLabel.text = copied ? T("已复制", "Copied") : T("复制", "Copy");
            leaveLabel.text = room.IsHost ? T("关闭房间", "Close room") : T("离开房间", "Leave room");
        }
        else
        {
            notice.text = stage == FoxRoom.Stage.Stopping ? T("正在断开连接…", "Disconnecting…") : Notice(status, relayBlocked);
            LayoutStartNotice();
        }
    }

    private string Notice(FoxRoom.Status status, bool relayBlocked)
    {
        if (relayBlocked)
            status = FoxRoom.Status.LinkProject;

        return status switch
        {
            FoxRoom.Status.Connecting => T("正在连接，请稍候…", "Connecting…"),
            FoxRoom.Status.LinkProject => T("请在 Unity 的「等距联机 → 配置 UOS 房间码」完成配置。", "Set up UOS room codes from the Unity editor."),
            FoxRoom.Status.InvalidCode => T("请输入房主复制给你的完整房间码。", "Enter the full code copied by the host."),
            FoxRoom.Status.InvalidAddress => T("请输入 IPv4 地址，可附加端口，例如 192.168.1.8:7777。", "Enter an IPv4 address, optionally with a port, such as 192.168.1.8:7777."),
            FoxRoom.Status.Full => T("房间已满。", "The room is full."),
            FoxRoom.Status.RoomLookupFailed => T("找不到房间，请核对房间码，并确认房主在线及网络畅通。", "Room unavailable. Check the code, host and network."),
            FoxRoom.Status.CannotConnect => T("连接失败，请确认房间已开启并检查地址或网络。", "Could not connect. Check that the room is open and verify the address or network."),
            FoxRoom.Status.RelayError => T("UOS Relay 连接失败，请检查网络和房间配置。", "UOS Relay failed. Check the network and room profile."),
            FoxRoom.Status.Disconnected => T("连接已断开。可重新加入或创建房间。", "Connection lost. Join again or create another room."),
            FoxRoom.Status.Closed => T("已退出房间。", "You left the room."),
            _ => string.Empty,
        };
    }

    private string T(string chinese, string english) => language.ChineseFont != null ? chinese : english;
}
