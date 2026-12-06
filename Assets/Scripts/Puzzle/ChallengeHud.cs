using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

internal sealed class ChallengeHud : IDisposable
{
    private readonly RectTransform root, header, dock, mechanismDock, console, library, completed;
    private readonly GameObject consoleOverlay, libraryOverlay, completedOverlay;
    private readonly Text leftName, rightName, phoneLabel, status, consoleError, chapterLabel, stageLabel;
    private readonly Button phone, apply;
    private readonly InputField roleName, appearance;
    private readonly Text[] bindingNames = new Text[2];
    private readonly List<GameObject> roleRows = new();
    private readonly ScrollRect roles;
    private readonly Slider speed, range, duration;
    private readonly RectTransform[] buttonMeters = new RectTransform[2];
    private readonly Image[] buttonFills = new Image[2];
    private readonly Font font;
    private NetworkFox player;
    private ChallengeDesign draft = new();
    private bool wasComplete;
    private float nextLibraryRefresh;
    private int librarySignature;

    internal bool IsOpen => consoleOverlay.activeSelf || libraryOverlay.activeSelf || completedOverlay.activeSelf;
    internal bool ConsoleOpen => consoleOverlay.activeSelf;
    internal bool LibraryOpen => libraryOverlay.activeSelf;
    internal RectTransform Root => root;
    internal bool PointerInHud => root.gameObject.activeSelf && (IsOpen || Contains(dock) || Contains(header) || Contains(mechanismDock));

    internal ChallengeHud(Canvas canvas, Font chinese)
    {
        font = chinese;
        root = FormBrowser.Rect("闯关界面", canvas.transform, Vector2.zero, Vector2.zero);
        Stretch(root);
        header = Panel("关卡铭牌", root, new Vector2(278, 72), Vector2.zero);
        Anchor(header, Vector2.up, Vector2.up, new Vector2(42, -32));
        chapterLabel = Label(header, "第一关", new Vector2(220, 18), new Vector2(0, 19), 11, MoonlightHudStyle.Muted);
        stageLabel = Label(header, "月雾断桥", new Vector2(220, 30), new Vector2(0, -3), 21, MoonlightHudStyle.Gold);
        Action(header, "F", new Vector2(29, 25), new Vector2(112, -15), () => player?.ChallengeLeaveRpc(), 11);

        dock = FormBrowser.Rect("闯关快捷入口", root, new Vector2(422, 42), Vector2.zero);
        Anchor(dock, Vector2.right, Vector2.right, new Vector2(-42, 23));
        phone = Action(dock, "拨打魔女电话", new Vector2(184, 38), new Vector2(-119, 0), () => player?.DialChallengePhone());
        phoneLabel = phone.GetComponentInChildren<Text>();
        Action(dock, "本关角色  C", new Vector2(112, 38), new Vector2(37, 0), ToggleLibrary);
        Action(dock, "调试台  Tab", new Vector2(112, 38), new Vector2(155, 0), ToggleConsole);

        mechanismDock = Panel("角色机制", root, new Vector2(352, 50), Vector2.zero);
        Anchor(mechanismDock, Vector2.zero, Vector2.zero, new Vector2(42, 20));
        Label(mechanismDock, "左键", new Vector2(38, 26), new Vector2(-137, 7), 11, MoonlightHudStyle.Muted);
        leftName = Label(mechanismDock, "", new Vector2(115, 26), new Vector2(-61, 7), 14, MoonlightHudStyle.Ink);
        Label(mechanismDock, "右键", new Vector2(38, 26), new Vector2(31, 7), 11, MoonlightHudStyle.Muted);
        rightName = Label(mechanismDock, "", new Vector2(112, 26), new Vector2(106, 7), 14, MoonlightHudStyle.Ink);
        for (int binding = 0; binding < buttonMeters.Length; binding++)
        {
            string name = binding == 0 ? "左键进度" : "右键进度";
            buttonMeters[binding] = FormBrowser.PanelBox(name, mechanismDock, new Vector2(148, 4),
                new Vector2(binding == 0 ? -88 : 88, -14), MoonlightHudStyle.Key, null);
            buttonFills[binding] = FormBrowser.PanelBox("填充", buttonMeters[binding], new Vector2(148, 4), Vector2.zero,
                binding == 0 ? MoonlightHudStyle.Gold : MoonlightHudStyle.Mint, null).GetComponent<Image>();
            buttonFills[binding].rectTransform.anchorMin = buttonFills[binding].rectTransform.anchorMax = new Vector2(0, .5f);
            buttonFills[binding].rectTransform.pivot = new Vector2(0, .5f);
            buttonMeters[binding].gameObject.SetActive(false);
        }
        var guide = Label(root, "Shift · 冲刺    Space · 切换射程提示", new Vector2(352, 24), Vector2.zero, 11, MoonlightHudStyle.Muted);
        Anchor(guide.rectTransform, Vector2.zero, Vector2.zero, new Vector2(48, 75));

        var notice = Panel("魔女电话状态", root, new Vector2(386, 54), Vector2.zero);
        Anchor(notice, Vector2.right, Vector2.right, new Vector2(-42, 77));
        status = Label(notice, "", new Vector2(354, 43), Vector2.zero, 13, MoonlightHudStyle.Gold);
        status.horizontalOverflow = HorizontalWrapMode.Wrap;
        status.verticalOverflow = VerticalWrapMode.Truncate;

        consoleOverlay = Overlay("机制调试台遮罩");
        console = Panel("角色机制调试台", consoleOverlay.transform, new Vector2(756, 492), Vector2.zero);
        Label(console, "角色机制调试台", new Vector2(620, 32), new Vector2(0, 204), 21, MoonlightHudStyle.Gold);
        Action(console, "关闭", new Vector2(64, 29), new Vector2(322, 205), ClosePanels, 12);
        Label(console, "角色名称", new Vector2(130, 24), new Vector2(-284, 154), 12, MoonlightHudStyle.Muted);
        roleName = FormBrowser.TextInput(console, font, "名称", new Vector2(520, 32), new Vector2(89, 154));
        roleName.characterLimit = 32;
        Label(console, "外观", new Vector2(130, 24), new Vector2(-284, 94), 12, MoonlightHudStyle.Muted);
        appearance = FormBrowser.TextInput(console, font, "角色外观", new Vector2(520, 64), new Vector2(89, 94));
        appearance.characterLimit = 700;
        appearance.lineType = InputField.LineType.MultiLineNewline;
        for (int i = 0; i < bindingNames.Length; i++)
        {
            int binding = i;
            float y = 27 - i * 43;
            Label(console, i == 0 ? "左键机制" : "右键机制", new Vector2(130, 24), new Vector2(-284, y), 13, MoonlightHudStyle.Muted);
            Action(console, "‹", new Vector2(32, 30), new Vector2(-155, y), () => ChangeBinding(binding, -1));
            bindingNames[i] = Label(console, "", new Vector2(365, 30), new Vector2(48, y), 14, MoonlightHudStyle.Ink);
            Action(console, "›", new Vector2(32, 30), new Vector2(333, y), () => ChangeBinding(binding, 1));
        }
        speed = NumberSlider(console, "移动速度", -68, 2, 8, value => draft.speed = value);
        range = NumberSlider(console, "机制射程", -108, 2, 12, value => draft.range = value);
        duration = NumberSlider(console, "持续时间", -148, 1, 8, value => draft.duration = value);
        consoleError = Label(console, "", new Vector2(382, 24), new Vector2(-159, -204), 12, MoonlightHudStyle.Muted);
        apply = Action(console, "应用白模机制", new Vector2(178, 36), new Vector2(260, -204), Apply);
        roleName.onValueChanged.AddListener(_ => ValidateDraft());
        appearance.onValueChanged.AddListener(_ => ValidateDraft());
        consoleOverlay.SetActive(false);

        libraryOverlay = Overlay("本关角色库遮罩");
        library = Panel("本关角色库", libraryOverlay.transform, new Vector2(620, 482), Vector2.zero);
        Label(library, "本关角色库", new Vector2(500, 32), new Vector2(0, 203), 21, MoonlightHudStyle.Gold);
        Action(library, "关闭", new Vector2(64, 29), new Vector2(254, 203), ClosePanels, 12);
        roles = FormBrowser.Scroll(library, "角色列表", new Vector2(562, 348), new Vector2(0, -6), new Color32(11, 21, 37, 170));
        Label(library, "本关使用过的角色", new Vector2(500, 24), new Vector2(0, -211), 12, MoonlightHudStyle.Muted);
        libraryOverlay.SetActive(false);

        completedOverlay = Overlay("通关遮罩");
        completed = Panel("通关", completedOverlay.transform, new Vector2(370, 206), Vector2.zero);
        Label(completed, "林间木栅", new Vector2(302, 34), new Vector2(0, 53), 23, MoonlightHudStyle.Gold, TextAnchor.MiddleCenter);
        Label(completed, "第二关 · 完成", new Vector2(302, 24), new Vector2(0, 12), 14, MoonlightHudStyle.Mint, TextAnchor.MiddleCenter);
        Action(completed, "返回森林  F", new Vector2(272, 38), new Vector2(0, -53), () => player?.ChallengeLeaveRpc());
        completedOverlay.SetActive(false);
        root.gameObject.SetActive(false);
    }

    internal void Tick(NetworkFox local)
    {
        player = local;
        bool active = player != null && player.IsSpawned && player.IsInChallenge;
        root.gameObject.SetActive(active);
        if (!active) { ClosePanels(); wasComplete = false; return; }
        if (root.GetSiblingIndex() != root.parent.childCount - 1)
            root.SetAsLastSibling();
        var design = player.ChallengeForm;
        chapterLabel.text = player.ChallengeState.Chapter > 0 ? "第二关" : "第一关";
        stageLabel.text = player.ChallengeState.Chapter > 0 ? "林间木栅" : "月雾断桥";
        leftName.text = player.ChallengeFoxAttackAvailable ? "爪击" : BindingText(design.left);
        rightName.text = BindingText(design.right);
        phoneLabel.text = player.ChallengeArtPending ? "机制已就绪 · 绘制外观中…"
            : player.ChallengeGenerating ? "魔女正在准备变身…" : player.ChallengePhoneArmed ? "已接通 · Enter 发消息" : "拨打魔女电话";
        phone.interactable = !player.ChallengeGenerating && player.ChallengeState.Phase == 0;
        string message = player.ChallengeMessage;
        status.transform.parent.gameObject.SetActive(!string.IsNullOrEmpty(message));
        status.text = message ?? "";
        for (int binding = 0; binding < buttonMeters.Length; binding++)
        {
            float progress = player.ChallengeButtonProgress(binding);
            buttonMeters[binding].gameObject.SetActive(progress < .999f);
            buttonFills[binding].rectTransform.sizeDelta = new Vector2(148 * progress, 4);
        }
        if (player.ChallengeState.Complete && !wasComplete)
        {
            ClosePanels();
            completedOverlay.SetActive(true);
        }
        wasComplete = player.ChallengeState.Complete;
        if (LibraryOpen && Time.unscaledTime >= nextLibraryRefresh)
        {
            nextLibraryRefresh = Time.unscaledTime + .15f;
            RebuildLibrary();
        }
        Fit(console, 756, 492);
        Fit(library, 620, 482);
        Fit(completed, 370, 206);
    }

    internal void ToggleConsole()
    {
        bool show = !ConsoleOpen;
        ClosePanels();
        if (!show || player == null || player.ChallengeState.Phase != 0) return;
        draft = player.ChallengeForm.name == "小狐狸"
            ? new ChallengeDesign { name = "火龙", appearance = "长着双翼的火龙", left = 1, right = 2 }
            : JsonUtility.FromJson<ChallengeDesign>(JsonUtility.ToJson(player.ChallengeForm));
        roleName.SetTextWithoutNotify(draft.name);
        appearance.SetTextWithoutNotify(draft.appearance);
        speed.value = draft.speed;
        range.value = draft.range;
        duration.value = draft.duration;
        UpdateBindings();
        ValidateDraft();
        consoleOverlay.SetActive(true);
    }

    internal void ToggleLibrary()
    {
        bool show = !LibraryOpen;
        ClosePanels();
        if (!show || player == null || player.ChallengeState.Phase != 0) return;
        librarySignature = int.MinValue;
        libraryOverlay.SetActive(true);
        RebuildLibrary();
    }

    internal void ClosePanels()
    {
        bool open = IsOpen;
        consoleOverlay.SetActive(false);
        libraryOverlay.SetActive(false);
        completedOverlay.SetActive(false);
        if (open) FormBrowser.ClearFocus();
    }

    private void Apply()
    {
        ValidateDraft();
        if (!apply.interactable || player == null) return;
        player.ApplyChallengeDesignRpc(new FixedString4096Bytes(JsonUtility.ToJson(draft)));
        ClosePanels();
    }

    private void ValidateDraft()
    {
        draft.name = roleName.text.Trim();
        draft.appearance = appearance.text.Trim();
        bool valid = ChallengeDesign.Read(JsonUtility.ToJson(draft)) != null;
        if (apply != null) apply.interactable = valid;
        consoleError.text = valid ? "" : "请输入角色名称";
    }

    private void ChangeBinding(int binding, int step)
    {
        int value = ((int)draft.At(binding) + step + ChallengeDesign.Names.Length) % ChallengeDesign.Names.Length;
        if (binding == 0) draft.left = value;
        else if (binding == 1) draft.right = value;
        UpdateBindings();
    }

    private void UpdateBindings()
    {
        for (int i = 0; i < bindingNames.Length; i++)
            bindingNames[i].text = BindingText((int)draft.At(i));
    }

    private static string BindingText(int mechanism) => mechanism == 0 ? "未绑定"
        : ChallengeDesign.Names[mechanism] + (ChallengeDesign.Continuous((ChallengeMechanism)mechanism) ? " · 按住" : "");

    private void RebuildLibrary()
    {
        if (player == null) return;
        int signature = player.CurrentFormId.GetHashCode();
        for (int i = 0; i < player.ChallengeRoles.Count; i++)
            signature = unchecked((signature * 31 + player.ChallengeRoles[i].Design.GetHashCode()) * 31
                + player.ChallengeRoles[i].Id.GetHashCode());
        if (signature == librarySignature) return;
        librarySignature = signature;
        foreach (GameObject row in roleRows) { row.SetActive(false); Object.Destroy(row); }
        roleRows.Clear();
        for (int i = 0; i < player.ChallengeRoles.Count; i++)
        {
            ChallengeRole role = player.ChallengeRoles[i];
            ChallengeDesign design = ChallengeDesign.Read(role.Design.ToString());
            if (design == null) continue;
            bool selected = role.Id.ToString() == player.CurrentFormId;
            Button row = Action(roles.content, design.name + (selected ? "  · 当前" : ""),
                new Vector2(524, 52), new Vector2(274, -34 - i * 62), () =>
                {
                    player.SelectChallengeRoleRpc(role.Id);
                    ClosePanels();
                });
            row.GetComponent<RectTransform>().anchorMin = row.GetComponent<RectTransform>().anchorMax = Vector2.up;
            roleRows.Add(row.gameObject);
        }
        roles.content.sizeDelta = new Vector2(548, Mathf.Max(348, player.ChallengeRoles.Count * 62 + 16));
    }

    private RectTransform Panel(string name, Transform parent, Vector2 size, Vector2 position)
    {
        RectTransform rect = FormBrowser.Rect(name, parent, size, position);
        var image = rect.gameObject.AddComponent<Image>();
        image.raycastTarget = false;
        MoonlightHudStyle.Frame(image, 5f, new Color32(18, 30, 50, 236), true);
        return rect;
    }

    private GameObject Overlay(string name)
    {
        RectTransform rect = FormBrowser.Rect(name, root, Vector2.zero, Vector2.zero);
        Stretch(rect);
        rect.gameObject.AddComponent<Image>().color = new Color32(5, 12, 23, 191);
        return rect.gameObject;
    }

    private Button Action(Transform parent, string text, Vector2 size, Vector2 position, UnityEngine.Events.UnityAction action, int fontSize = 13)
    {
        Button result = FormBrowser.Button(parent, font, text, size, position, action,
            color: MoonlightHudStyle.Surface, fontSize: fontSize);
        MoonlightHudStyle.Action(result, MoonlightHudStyle.Surface, highlightTop: true);
        return result;
    }

    private Text Label(Transform parent, string text, Vector2 size, Vector2 position, int pixels, Color32 color,
        TextAnchor alignment = TextAnchor.MiddleLeft)
    {
        Text result = FormBrowser.Label(parent, font, text, size, position, pixels, alignment);
        result.color = color;
        return result;
    }

    private Slider NumberSlider(Transform parent, string name, float y, float min, float max, System.Action<float> changed)
    {
        Text caption = Label(parent, name, new Vector2(170, 23), new Vector2(-264, y), 12, MoonlightHudStyle.Muted);
        var sliderRect = FormBrowser.Rect(name, parent, new Vector2(435, 24), new Vector2(129, y));
        sliderRect.gameObject.AddComponent<Image>().color = Color.clear;
        FormBrowser.PanelBox("轨道", sliderRect, new Vector2(435, 4), Vector2.zero, MoonlightHudStyle.Divider, null);
        var thumb = FormBrowser.PanelBox("滑块", sliderRect, new Vector2(10, 16), Vector2.zero, MoonlightHudStyle.Mint, null);
        var slider = sliderRect.gameObject.AddComponent<Slider>();
        slider.targetGraphic = thumb.GetComponent<Image>();
        slider.handleRect = thumb;
        slider.direction = Slider.Direction.LeftToRight;
        slider.minValue = min;
        slider.maxValue = max;
        slider.onValueChanged.AddListener(value => { changed(value); caption.text = name + "  " + value.ToString("0.0"); });
        return slider;
    }

    private void Fit(RectTransform panel, float width, float height)
    {
        float scale = Mathf.Min(1f, (root.rect.width - 56) / width, (root.rect.height - 64) / height);
        panel.localScale = Vector3.one * Mathf.Max(.5f, scale);
    }

    private static bool Contains(RectTransform rect) => RectTransformUtility.RectangleContainsScreenPoint(rect, Input.mousePosition);
    private static void Stretch(RectTransform rect)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
    }
    private static void Anchor(RectTransform rect, Vector2 anchor, Vector2 pivot, Vector2 position)
    {
        rect.anchorMin = rect.anchorMax = anchor;
        rect.pivot = pivot;
        rect.anchoredPosition = position;
    }

    public void Dispose() { if (root != null) Object.Destroy(root.gameObject); }
}
