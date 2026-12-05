using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

internal sealed class ShareWorkshopUi : IDisposable
{
    private const int RowHeight = 58;
    private const int RowWidth = 362;
    private const int ListHeight = 446;

    private static readonly string[] FacingLabels = { "↓", "↘", "→", "↗", "↑", "↖", "←", "↙" };
    private static readonly Color32 Mint = new(127, 203, 194, 255);

    private sealed class ShelfRow
    {
        internal GameObject Root;
        internal Button Button;
        internal Image Background, AccentBar, Picture;
        internal Outline Border;
        internal Text Title, Subtitle, Tag;
        internal Sprite Thumbnail;
        internal string ThumbnailId;
        internal ulong OwnerId;
    }

    private readonly NetworkFox player;
    private readonly Font font;
    private readonly GameObject overlay;
    private readonly CanvasGroup mainControls;
    private readonly ScrollRect shelfScroll, skillScroll;
    private readonly GameObject emptyShelfObj;
    private readonly Text headerCount, stageTitle, pointsLabel, statHp, statMove, statDodge, skillText, facingLabel, statusToast;
    private readonly GameObject statStrip;
    private readonly Image previewImage, shadowImage;
    private readonly Button directionBtn;
    private readonly Button headerPublishBtn, headerReplaceBtn, headerClearBtn;
    private readonly Button ctaSaveBtn, ctaReplaceBtn, ctaClearBtn, ctaEmptyPublishBtn;
    private readonly Text ctaSaveLabel;

    private readonly GameObject pickerOverlay;
    private readonly FormBrowser pickerBrowser;
    private readonly Button pickerConfirmBtn;
    private readonly Text pickerStatus;

    private readonly List<ShelfRow> rows = new();
    private readonly List<NetworkFox> visiblePeers = new();
    private readonly List<UnityEngine.Object> ownedAssets = new();
    private readonly Sprite defaultThumbPlaceholder;

    private FormAtlas previewAtlas;
    private string previewAtlasId;
    private ulong selectedOwnerId = ulong.MaxValue;
    private int facing;
    private int renderedVersion = -1;
    private int renderedTuningVersion = -1;
    private string toastText = "";
    private double toastUntil;

    internal bool IsOpen => overlay != null && overlay.activeSelf;
    internal bool PickerOpen => pickerOverlay != null && pickerOverlay.activeSelf;

    internal ShareWorkshopUi(Transform parent, Font font, NetworkFox owner)
    {
        this.font = font;
        player = owner;

        // Scrim overlay
        RectTransform scrim = FormBrowser.Rect("分享工坊遮罩", parent, Vector2.zero, Vector2.zero);
        scrim.anchorMin = Vector2.zero;
        scrim.anchorMax = Vector2.one;
        scrim.offsetMin = scrim.offsetMax = Vector2.zero;
        scrim.gameObject.AddComponent<Image>().color = FormBrowser.OverlayScrim;
        overlay = scrim.gameObject;

        // Main 860x540 midnight-cottage window
        RectTransform window = FormBrowser.Rect("分享工坊窗口", scrim, FormBrowser.WindowSize, Vector2.zero);
        window.gameObject.AddComponent<Image>().color = FormBrowser.Sheet;
        FormBrowser.AddFrame(window, FormBrowser.FrameEdge);
        mainControls = window.gameObject.AddComponent<CanvasGroup>();

        // 2px top warm-gold hairline
        FormBrowser.BoxLine("顶部金线", window, new Vector2(FormBrowser.WindowSize.x, 2), new Vector2(0, 269), new Color32(238, 193, 121, 190));

        // Top Header Bar
        FormBrowser.PanelBox("标题栏", window, new Vector2(FormBrowser.WindowSize.x, 50), new Vector2(0, 245), FormBrowser.Surface, null);
        FormBrowser.BoxLine("标题分割线", window, new Vector2(FormBrowser.WindowSize.x, 1), new Vector2(0, 220), FormBrowser.FrameEdge);

        // Build picker first so we can reuse its pixel/floor/shadow sprite builders? Better: build picker cleanly on scrim.
        pickerOverlay = BuildPicker(scrim, out pickerBrowser, out pickerConfirmBtn, out pickerStatus);

        // Pixel crescent-moon & star emblem beside title
        var emblem = FormBrowser.Rect("星月徽记", window, new Vector2(22, 22), new Vector2(-406, 245)).gameObject.AddComponent<Image>();
        emblem.sprite = pickerBrowser.BuildPixelSprite("星月徽记图", 2, new[]
        {
            "....000....",
            "...0670....",
            "..0670..0..",
            ".0670..070.",
            ".0670.07770",
            ".0670..070.",
            ".06770..0..",
            "..067760...",
            "...00660...",
            ".....00...."
        });
        emblem.raycastTarget = false;

        Text headerTitle = FormBrowser.Label(window, font, "分享工坊", new Vector2(120, 36), new Vector2(-330, 245), 22);
        headerTitle.color = FormBrowser.Gold;
        headerTitle.fontStyle = FontStyle.Bold;

        headerCount = FormBrowser.Label(window, font, "", new Vector2(80, 26), new Vector2(-240, 244), 13);
        headerCount.color = FormBrowser.Muted;

        statusToast = FormBrowser.Label(window, font, "", new Vector2(210, 26), new Vector2(24, 245), 13, TextAnchor.MiddleRight);
        statusToast.color = Mint;

        headerPublishBtn = FormBrowser.PrimaryButton(window, font, "挂出角色", new Vector2(96, 32), new Vector2(292, 245), OpenPicker);
        headerReplaceBtn = FormBrowser.Button(window, font, "更换", new Vector2(64, 32), new Vector2(236, 245), OpenPicker, fontSize: 13);
        headerClearBtn = FormBrowser.DangerButton(window, font, "撤下", new Vector2(64, 32), new Vector2(308, 245), ClearOwnShare);
        headerClearBtn.GetComponentInChildren<Text>().fontSize = 13;
        FormBrowser.Button(window, font, "关闭", new Vector2(68, 32), new Vector2(382, 245), () => SetOpen(false));

        // Left Shelf Panel (x: -422 .. -26 -> center -224, size 396 x 474)
        RectTransform leftPanel = FormBrowser.PanelBox("展架列表面板", window, new Vector2(396, 474), new Vector2(-224, -25), FormBrowser.Surface, FormBrowser.Edge);
        shelfScroll = FormBrowser.Scroll(leftPanel, "展架列表", new Vector2(378, ListHeight), Vector2.zero, FormBrowser.Inset);

        // Empty-shelf pixel ornament (tiny sleeping witch cat)
        RectTransform emptyBox = FormBrowser.Rect("空展架", leftPanel, new Vector2(260, 110), new Vector2(0, 12));
        emptyShelfObj = emptyBox.gameObject;
        var catImg = FormBrowser.Rect("小黑猫", emptyBox, new Vector2(44, 34), new Vector2(0, 18)).gameObject.AddComponent<Image>();
        catImg.sprite = pickerBrowser.BuildPixelSprite("工坊小猫", 2, new[]
        {
            "......00000.......",
            ".....023320.......",
            "....0233320.......",
            "..00012221000.....",
            "...011111110..00..",
            "..01211111210010..",
            ".011711117110110..",
            ".01111111111010...",
            ".0111111111110....",
            "..01111111110.....",
            "...000000000......"
        });
        catImg.raycastTarget = false;
        Text emptyLbl = FormBrowser.Label(emptyBox, font, "暂无人挂出角色", new Vector2(220, 26), new Vector2(0, -24), 14, TextAnchor.MiddleCenter);
        emptyLbl.color = FormBrowser.Muted;

        // Right Showcase Panel (x: -16 .. +422 -> center +203, size 438 x 474)
        RectTransform rightPanel = FormBrowser.PanelBox("展台面板", window, new Vector2(438, 474), new Vector2(203, -25), FormBrowser.Surface, FormBrowser.Edge);

        // Isometric Pixel Stage
        RectTransform stage = FormBrowser.PanelBox("展台预览", rightPanel, new Vector2(414, 176), new Vector2(0, 137), new Color32(24, 35, 57, 255), FormBrowser.Edge);
        stage.gameObject.AddComponent<RectMask2D>();
        var floorImg = FormBrowser.Rect("等距网格地板", stage, new Vector2(414, 176), Vector2.zero).gameObject.AddComponent<Image>();
        floorImg.sprite = pickerBrowser.BuildIsoFloorSprite(207, 88);
        floorImg.raycastTarget = false;

        // Pixel witch candle & starlight charm ornaments on stage corners
        var candle = FormBrowser.Rect("魔女烛台", stage, new Vector2(24, 30), new Vector2(-180, -64)).gameObject.AddComponent<Image>();
        candle.sprite = pickerBrowser.BuildPixelSprite("魔女烛台图", 2, new[]
        {
            "....070....",
            "...07770...",
            "....060....",
            "...04440...",
            "...04340...",
            "...04340...",
            "...03330...",
            "..0067600..",
            ".066777660.",
            "..0000000.."
        });
        candle.color = new Color(1f, 1f, 1f, .90f);
        candle.raycastTarget = false;

        var charm = FormBrowser.Rect("星饰", stage, new Vector2(18, 26), new Vector2(-182, 62)).gameObject.AddComponent<Image>();
        charm.sprite = pickerBrowser.BuildPixelSprite("星饰图", 2, new[]
        {
            "....0....",
            "....6....",
            "....6....",
            "...070...",
            "..06760..",
            ".0677760.",
            "..06760..",
            "...070...",
            "....0...."
        });
        charm.color = new Color(1f, 1f, 1f, .82f);
        charm.raycastTarget = false;

        shadowImage = FormBrowser.Rect("角色投影", stage, new Vector2(80, 20), new Vector2(0, -48)).gameObject.AddComponent<Image>();
        shadowImage.sprite = pickerBrowser.BuildEllipseShadowSprite();
        shadowImage.color = new Color32(10, 16, 30, 136);
        shadowImage.raycastTarget = false;
        shadowImage.enabled = false;

        previewImage = FormBrowser.Rect("角色模型", stage, new Vector2(132, 132), new Vector2(0, 2)).gameObject.AddComponent<Image>();
        previewImage.preserveAspect = true;
        previewImage.raycastTarget = false;
        previewImage.enabled = false;

        directionBtn = FormBrowser.Button(stage, font, "朝向 ↓", new Vector2(76, 26), new Vector2(161, -67), () =>
        {
            facing = (facing + 1) % FormAtlas.Directions;
            facingLabel.text = "朝向 " + FacingLabels[facing];
            UpdateAnimation();
        }, color: FormBrowser.Surface, edge: FormBrowser.Edge, fontSize: 13);
        facingLabel = directionBtn.GetComponentInChildren<Text>();

        // Title & skill points
        stageTitle = FormBrowser.Label(rightPanel, font, "", new Vector2(266, 30), new Vector2(-74, 28), 20);
        stageTitle.fontStyle = FontStyle.Bold;
        pointsLabel = FormBrowser.Label(rightPanel, font, "", new Vector2(146, 26), new Vector2(134, 27), 13, TextAnchor.MiddleRight);
        pointsLabel.supportRichText = true;
        pointsLabel.color = FormBrowser.Muted;
        FormBrowser.BoxLine("名称分隔线", rightPanel, new Vector2(414, 1), new Vector2(0, 12), FormBrowser.Divider);

        // 3-cell stat strip
        RectTransform stats = FormBrowser.PanelBox("属性条", rightPanel, new Vector2(414, 32), new Vector2(0, -10), FormBrowser.Inset, new Color32(51, 69, 104, 255));
        statStrip = stats.gameObject;
        FormBrowser.BoxLine("分隔1", stats, new Vector2(1, 20), new Vector2(-69, 0), FormBrowser.RowEdge);
        FormBrowser.BoxLine("分隔2", stats, new Vector2(1, 20), new Vector2(69, 0), FormBrowser.RowEdge);
        statHp = CreateStatCell(stats, -138, 134);
        statMove = CreateStatCell(stats, 0, 134);
        statDodge = CreateStatCell(stats, 138, 134);

        // Compact skill scroll
        skillScroll = FormBrowser.Scroll(rightPanel, "技能列表", new Vector2(414, 146), new Vector2(0, -107), FormBrowser.Inset, new Color32(51, 69, 104, 255));
        skillText = FormBrowser.Label(skillScroll.content, font, "", new Vector2(382, 0), Vector2.zero, 14, TextAnchor.UpperLeft);
        skillText.supportRichText = true;
        skillText.lineSpacing = 1.24f;
        skillText.rectTransform.anchorMin = skillText.rectTransform.anchorMax = new Vector2(0, 1);
        skillText.rectTransform.pivot = new Vector2(0, 1);
        skillText.rectTransform.anchoredPosition = new Vector2(10, -8);
        skillText.verticalOverflow = VerticalWrapMode.Overflow;

        // Bottom CTA row (y = -207 in rightPanel)
        ctaSaveBtn = FormBrowser.PrimaryButton(rightPanel, font, "收入角色库", new Vector2(414, 36), new Vector2(0, -207), CopySelectedToLibrary);
        ctaSaveLabel = ctaSaveBtn.GetComponentInChildren<Text>();
        ctaReplaceBtn = FormBrowser.PrimaryButton(rightPanel, font, "更换角色", new Vector2(272, 36), new Vector2(-71, -207), OpenPicker);
        ctaClearBtn = FormBrowser.DangerButton(rightPanel, font, "撤下", new Vector2(132, 36), new Vector2(141, -207), ClearOwnShare);
        ctaEmptyPublishBtn = FormBrowser.PrimaryButton(rightPanel, font, "挂出我的角色", new Vector2(414, 36), new Vector2(0, -207), OpenPicker);

        defaultThumbPlaceholder = pickerBrowser.BuildPixelSprite("下载星尘", 2, new[]
        {
            "....7....",
            "...676...",
            "..67776..",
            "...676...",
            "....7...."
        });

        overlay.SetActive(false);
    }

    private GameObject BuildPicker(Transform parent, out FormBrowser browser, out Button confirm, out Text status)
    {
        RectTransform scrim = FormBrowser.Rect("选择挂出遮罩", parent, Vector2.zero, Vector2.zero);
        scrim.anchorMin = Vector2.zero;
        scrim.anchorMax = Vector2.one;
        scrim.offsetMin = scrim.offsetMax = Vector2.zero;
        scrim.gameObject.AddComponent<Image>().color = FormBrowser.OverlayScrim;

        RectTransform window = FormBrowser.Rect("选择挂出窗口", scrim, FormBrowser.WindowSize, Vector2.zero);
        window.gameObject.AddComponent<Image>().color = FormBrowser.Sheet;
        FormBrowser.AddFrame(window, FormBrowser.FrameEdge);

        FormBrowser.BoxLine("选角顶金线", window, new Vector2(FormBrowser.WindowSize.x, 2), new Vector2(0, 269), new Color32(238, 193, 121, 195));
        FormBrowser.PanelBox("选角标题栏", window, new Vector2(FormBrowser.WindowSize.x, 50), new Vector2(0, 245), FormBrowser.Surface, null);
        FormBrowser.BoxLine("选角分割线", window, new Vector2(FormBrowser.WindowSize.x, 1), new Vector2(0, 220), FormBrowser.FrameEdge);

        Text title = FormBrowser.Label(window, font, "选择角色", new Vector2(220, 36), new Vector2(-310, 245), 22);
        title.color = FormBrowser.Gold;
        title.fontStyle = FontStyle.Bold;
        FormBrowser.Button(window, font, "返回", new Vector2(68, 32), new Vector2(382, 245), () => ClosePicker());

        browser = new FormBrowser(window, font);
        status = FormBrowser.Label(window, font, "", new Vector2(390, 34), new Vector2(-204, -234), 13);
        status.color = FormBrowser.Muted;
        confirm = FormBrowser.PrimaryButton(window, font, "挂出此角色", new Vector2(414, 36), new Vector2(203, -233), ConfirmPublish);
        browser.Changed += RefreshPicker;
        browser.Activated += () =>
        {
            RefreshPicker();
            if (pickerConfirmBtn.IsActive() && pickerConfirmBtn.IsInteractable())
                ConfirmPublish();
        };

        scrim.gameObject.SetActive(false);
        return scrim.gameObject;
    }

    private Text CreateStatCell(Transform parent, float x, float w)
    {
        Text cell = FormBrowser.Label(parent, font, "", new Vector2(w, 28), new Vector2(x, 0), 13, TextAnchor.MiddleCenter);
        cell.supportRichText = true;
        return cell;
    }

    internal void SetOpen(bool open)
    {
        if (overlay == null) return;
        if (!open)
        {
            ClosePicker();
            overlay.SetActive(false);
            return;
        }
        FormBrowser.ClearFocus();
        overlay.SetActive(true);
        renderedVersion = -1;
        RefreshGallery();
    }

    internal bool ClosePicker()
    {
        if (pickerOverlay == null || !pickerOverlay.activeSelf) return false;
        FormBrowser.ClearFocus();
        pickerOverlay.SetActive(false);
        mainControls.interactable = true;
        pickerBrowser.Clear();
        return true;
    }

    private void OpenPicker()
    {
        if (player == null || !player.IsSpawned || player.ShareUploading) return;
        var catalog = FormLibrary.ListForBrowser(out string warning);
        FormBrowser.ClearFocus();
        mainControls.interactable = false;
        pickerOverlay.SetActive(true);
        pickerBrowser.ResetFilters();
        string preferred = player.HasSharedForm ? player.SharedFormId : player.CurrentFormId;
        pickerBrowser.SetEntries(catalog, false, string.IsNullOrEmpty(preferred) ? null : preferred);
        if (!string.IsNullOrEmpty(warning))
            pickerStatus.text = warning;
        RefreshPicker();
    }

    private void RefreshPicker()
    {
        if (!PickerOpen) return;
        FormLibrary.Entry entry = pickerBrowser.Selected;
        bool isFox = entry != null && string.IsNullOrEmpty(entry.id);
        bool ok = entry != null && !isFox && pickerBrowser.Atlas != null && !player.ShareUploading;
        pickerConfirmBtn.interactable = ok;
        pickerStatus.text = player.ShareUploading ? "上传中…"
            : isFox ? "原版小狐狸不可挂出"
            : entry != null && pickerBrowser.Atlas == null ? "无法读取此角色"
            : "";
    }

    private void ConfirmPublish()
    {
        if (!PickerOpen || player == null || !player.IsSpawned) return;
        FormLibrary.Entry entry = pickerBrowser.Selected;
        FormAtlas atlas = pickerBrowser.Atlas;
        if (entry == null || string.IsNullOrEmpty(entry.id) || atlas == null) return;
        string displayName = FormBrowser.DisplayName(entry);
        if (player.TryPublishSharedForm(displayName, atlas.Png))
        {
            selectedOwnerId = player.OwnerClientId;
            ClosePicker();
            ShowToast("已挂出「" + displayName + "」");
            renderedVersion = -1;
            RefreshGallery();
        }
        else
        {
            pickerStatus.text = player.ShareStatusNotice;
        }
    }

    private void ClearOwnShare()
    {
        if (player == null || !player.IsSpawned || !player.HasSharedForm) return;
        player.ClearSharedForm();
        ShowToast("已撤下");
        renderedVersion = -1;
        RefreshGallery();
    }

    private void CopySelectedToLibrary()
    {
        NetworkFox peer = FindSelectedPeer();
        if (peer == null || !peer.HasSharedForm) return;
        string id = peer.SharedFormId;
        if (FormLibrary.Owns(id))
        {
            RefreshSelectionPanel();
            return;
        }
        if (!NetworkFox.TryGetCachedSharedForm(id, out byte[] png))
        {
            peer.RequestSharedFormIfNeeded();
            return;
        }
        try
        {
            string name = string.IsNullOrWhiteSpace(peer.SharedFormName) ? "分享角色" : peer.SharedFormName;
            FormLibrary.Save(name, png, FormAtlas.FoxSheetMode);
            ShowToast("已收入「" + name + "」");
            renderedVersion = -1;
            RefreshGallery();
        }
        catch (Exception failure) when (FormLibrary.IsReadFailure(failure))
        {
            ShowToast("保存失败");
        }
    }

    internal void Tick()
    {
        if (!IsOpen) return;
        if (PickerOpen)
        {
            pickerBrowser.UpdatePreview();
            return;
        }
        if (toastUntil > 0d && Time.unscaledTimeAsDouble >= toastUntil)
        {
            toastUntil = 0d;
            toastText = "";
            statusToast.text = "";
        }
        if (renderedVersion != NetworkFox.ShareGalleryVersion
            || renderedTuningVersion != WorkshopBalanceTuning.Version)
        {
            RefreshGallery();
        }
        UpdateAnimation();
    }

    private void ShowToast(string text)
    {
        toastText = text;
        toastUntil = Time.unscaledTimeAsDouble + 2.6d;
        statusToast.text = text;
    }

    private void RefreshGallery()
    {
        renderedVersion = NetworkFox.ShareGalleryVersion;
        renderedTuningVersion = WorkshopBalanceTuning.Version;

        visiblePeers.Clear();
        IReadOnlyList<NetworkFox> peers = NetworkFox.SharePeers;
        for (int i = 0; i < peers.Count; i++)
        {
            NetworkFox p = peers[i];
            if (p != null && p.IsSpawned && p.HasSharedForm)
            {
                visiblePeers.Add(p);
                p.RequestSharedFormIfNeeded();
            }
        }
        visiblePeers.Sort((a, b) =>
        {
            if (a == player) return -1;
            if (b == player) return 1;
            return a.OwnerClientId.CompareTo(b.OwnerClientId);
        });

        bool selfShared = player != null && player.HasSharedForm;
        headerCount.text = visiblePeers.Count > 0 ? $"{visiblePeers.Count} / {FoxRoom.Capacity}" : "";
        headerPublishBtn.gameObject.SetActive(!selfShared);
        headerPublishBtn.interactable = player != null && !player.ShareUploading;
        headerReplaceBtn.gameObject.SetActive(selfShared);
        headerReplaceBtn.interactable = player != null && !player.ShareUploading;
        headerClearBtn.gameObject.SetActive(selfShared);

        if (!string.IsNullOrEmpty(player?.ShareStatusNotice))
            statusToast.text = player.ShareStatusNotice;
        else if (toastUntil > Time.unscaledTimeAsDouble)
            statusToast.text = toastText;
        else
            statusToast.text = "";

        if (visiblePeers.Count == 0)
        {
            selectedOwnerId = ulong.MaxValue;
        }
        else if (FindSelectedPeer() == null)
        {
            selectedOwnerId = visiblePeers[0].OwnerClientId;
        }

        RebuildShelfRows();
        RefreshSelectionPanel();
    }

    private NetworkFox FindSelectedPeer()
    {
        for (int i = 0; i < visiblePeers.Count; i++)
            if (visiblePeers[i].OwnerClientId == selectedOwnerId)
                return visiblePeers[i];
        return null;
    }

    private void RebuildShelfRows()
    {
        emptyShelfObj.SetActive(visiblePeers.Count == 0);
        while (rows.Count < visiblePeers.Count)
            rows.Add(CreateShelfRow());

        for (int i = 0; i < rows.Count; i++)
        {
            ShelfRow row = rows[i];
            if (i >= visiblePeers.Count)
            {
                row.Root.SetActive(false);
                continue;
            }

            NetworkFox peer = visiblePeers[i];
            row.Root.SetActive(true);
            row.OwnerId = peer.OwnerClientId;
            ((RectTransform)row.Button.transform).anchoredPosition = new Vector2(0, -i * RowHeight - 2);

            bool selected = peer.OwnerClientId == selectedOwnerId;
            bool isSelf = peer == player;
            string formId = peer.SharedFormId;
            bool owned = !isSelf && FormLibrary.Owns(formId);

            row.Background.color = selected ? FormBrowser.SelectedColor : FormBrowser.Inset;
            row.Border.effectColor = selected ? FormBrowser.FrameEdge : FormBrowser.RowEdge;
            row.AccentBar.enabled = selected || isSelf;
            row.AccentBar.color = selected ? FormBrowser.Gold : Mint;

            row.Title.text = string.IsNullOrWhiteSpace(peer.SharedFormName) ? "未命名角色" : peer.SharedFormName;
            row.Title.color = selected ? Color.white : FormBrowser.Ink;
            row.Title.fontStyle = selected ? FontStyle.Bold : FontStyle.Normal;

            row.Subtitle.text = isSelf ? "我" : peer.ArenaDisplayName;
            row.Subtitle.color = isSelf ? FormBrowser.Gold : FormBrowser.Muted;

            row.Tag.text = isSelf ? "已挂出" : owned ? "已存" : "";
            row.Tag.color = isSelf ? FormBrowser.Gold : Mint;

            if (row.ThumbnailId != formId)
            {
                ReleaseRowThumb(row);
                if (NetworkFox.TryGetCachedSharedForm(formId, out byte[] png))
                {
                    row.Thumbnail = BuildThumbSprite(png);
                    row.ThumbnailId = formId;
                }
            }
            row.Picture.sprite = row.Thumbnail != null ? row.Thumbnail : defaultThumbPlaceholder;
            row.Picture.color = row.Thumbnail != null ? Color.white : new Color(1f, 1f, 1f, .55f);
            row.Picture.enabled = true;
        }

        shelfScroll.content.sizeDelta = new Vector2(RowWidth, Mathf.Max(ListHeight, visiblePeers.Count * RowHeight + 4));
    }

    private ShelfRow CreateShelfRow()
    {
        var row = new ShelfRow();
        row.Button = FormBrowser.Button(shelfScroll.content, font, "", new Vector2(RowWidth, RowHeight - 4), Vector2.zero,
            () =>
            {
                selectedOwnerId = row.OwnerId;
                facing = 0;
                facingLabel.text = "朝向 ↓";
                RebuildShelfRows();
                RefreshSelectionPanel();
            }, label: false, color: FormBrowser.Inset, edge: FormBrowser.RowEdge);
        row.Root = row.Button.gameObject;
        row.Background = (Image)row.Button.targetGraphic;
        row.Border = row.Button.GetComponent<Outline>();

        var rect = (RectTransform)row.Button.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, 1);

        row.AccentBar = FormBrowser.BoxLine("选中条", rect, new Vector2(3, RowHeight - 4), new Vector2(-RowWidth * .5f + 1.5f, 0), FormBrowser.Gold);
        row.AccentBar.enabled = false;

        RectTransform thumbFrame = FormBrowser.PanelBox("头像框", rect, new Vector2(42, 42), new Vector2(-148, 0), FormBrowser.Sheet, new Color32(51, 69, 104, 255));
        row.Picture = FormBrowser.Rect("角色缩略图", thumbFrame, new Vector2(38, 38), Vector2.zero).gameObject.AddComponent<Image>();
        row.Picture.raycastTarget = false;
        row.Picture.preserveAspect = true;

        row.Title = FormBrowser.Label(rect, font, "", new Vector2(214, 22), new Vector2(-10, 10), 15);
        row.Subtitle = FormBrowser.Label(rect, font, "", new Vector2(214, 18), new Vector2(-10, -10), 12);
        row.Tag = FormBrowser.Label(rect, font, "", new Vector2(56, 20), new Vector2(142, 0), 12, TextAnchor.MiddleRight);

        return row;
    }

    private void RefreshSelectionPanel()
    {
        NetworkFox peer = FindSelectedPeer();
        if (peer == null)
        {
            ReleasePreviewAtlas();
            previewImage.enabled = shadowImage.enabled = false;
            directionBtn.interactable = false;
            stageTitle.text = "";
            pointsLabel.text = "";
            statStrip.SetActive(false);
            skillText.text = "";
            ctaSaveBtn.gameObject.SetActive(false);
            ctaReplaceBtn.gameObject.SetActive(false);
            ctaClearBtn.gameObject.SetActive(false);
            ctaEmptyPublishBtn.gameObject.SetActive(true);
            ctaEmptyPublishBtn.interactable = player != null && !player.ShareUploading;
            return;
        }

        ctaEmptyPublishBtn.gameObject.SetActive(false);
        bool isSelf = peer == player;
        string id = peer.SharedFormId;
        stageTitle.text = string.IsNullOrWhiteSpace(peer.SharedFormName) ? "未命名角色" : peer.SharedFormName;

        bool hasBytes = NetworkFox.TryGetCachedSharedForm(id, out byte[] png);
        if (hasBytes && previewAtlasId != id)
        {
            ReleasePreviewAtlas();
            try
            {
                previewAtlas = new FormAtlas(stageTitle.text, png);
                previewAtlasId = id;
            }
            catch (Exception failure) when (FormLibrary.IsReadFailure(failure))
            {
                ReleasePreviewAtlas();
            }
        }
        else if (!hasBytes)
        {
            ReleasePreviewAtlas();
            peer.RequestSharedFormIfNeeded();
        }

        FormCombat combat = previewAtlas?.Combat;
        previewImage.enabled = shadowImage.enabled = previewAtlas != null;
        directionBtn.interactable = previewAtlas != null && previewAtlas.HasEightDirections;
        UpdateAnimation();

        if (combat != null)
        {
            statStrip.SetActive(true);
            statHp.text = $"<color=#8CA0C4>生命</color>  <b>{combat.MaxHealth:0.##}</b>";
            statMove.text = $"<color=#8CA0C4>移速</color>  <b>×{combat.MoveMultiplier:0.##}</b>";
            statDodge.text = $"<color=#8CA0C4>闪避</color>  <b>{combat.DodgeCount}次/{combat.DodgeCooldown:0.#}s</b>";

            int limit = MatchArena.Active?.SkillPointLimit ?? WorkshopBudget.DefaultLimit;
            double? pts = null;
            if (combat.version == 4 && combat.workshop != null && combat.WorkshopSkills != null)
                pts = WorkshopBudget.Evaluate(combat.workshop, combat.WorkshopSkills, combat.WorkshopPassives).ForLimit(limit).Spent;
            else if (combat.DefaultSkillPoints.HasValue)
                pts = combat.SkillPointsFor(limit);

            if (pts.HasValue && double.IsFinite(pts.Value))
            {
                bool free = MatchArena.Active is { FreeMode: true };
                string pStr = pts.Value <= 1000000d ? $"{pts.Value:0.0}" : $"{pts.Value:0.0e+0}";
                string col = free || pts.Value <= limit + .05d ? "#EEC179" : "#F0A0B0";
                pointsLabel.text = free
                    ? $"技能点 <color={col}><b>{pStr}</b></color>"
                    : $"技能点 <color={col}><b>{pStr}</b></color> / {limit}";
            }
            else
                pointsLabel.text = "";

            string skills = FormBrowser.SkillLines(combat);
            skillText.text = skills;
        }
        else
        {
            statStrip.SetActive(false);
            pointsLabel.text = "";
            skillText.text = hasBytes ? "" : "<color=#8CA0C4>正在同步角色…</color>";
        }

        float height = Mathf.Ceil(skillText.preferredHeight);
        skillText.rectTransform.sizeDelta = new Vector2(382, height);
        skillScroll.StopMovement();
        skillScroll.content.sizeDelta = new Vector2(394, Mathf.Max(146, height + 16));
        skillScroll.content.anchoredPosition = Vector2.zero;

        ctaReplaceBtn.gameObject.SetActive(isSelf);
        ctaReplaceBtn.interactable = !player.ShareUploading;
        ctaClearBtn.gameObject.SetActive(isSelf);
        ctaSaveBtn.gameObject.SetActive(!isSelf);
        if (!isSelf)
        {
            bool owned = FormLibrary.Owns(id);
            ctaSaveBtn.interactable = hasBytes && !owned;
            ctaSaveLabel.text = owned ? "已在角色库" : hasBytes ? "收入角色库" : "加载中…";
        }
    }

    private void UpdateAnimation()
    {
        if (previewAtlas == null || previewImage == null) return;
        previewImage.sprite = previewAtlas.Frame(facing, Time.unscaledTime % 6f >= 3f, Time.unscaledTimeAsDouble);
        previewImage.rectTransform.localScale = previewAtlas.FlipForDirection(facing) ? new Vector3(-1f, 1f, 1f) : Vector3.one;
    }

    private static Sprite BuildThumbSprite(byte[] png)
    {
        Texture2D tex = null;
        try
        {
            tex = new Texture2D(2, 2, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            if (!tex.LoadImage(png, true))
                throw new System.IO.InvalidDataException();
            int cell = tex.width == FormAtlas.FoxWidth ? FormAtlas.Cell : tex.width / FormAtlas.Columns;
            return Sprite.Create(tex, new Rect(0, tex.height - cell, cell, cell), Vector2.one * .5f, 100, 0, SpriteMeshType.FullRect);
        }
        catch
        {
            if (tex != null) FormAtlas.DestroyOwned(tex);
            return null;
        }
    }

    private static void ReleaseRowThumb(ShelfRow row)
    {
        row.ThumbnailId = null;
        if (row.Thumbnail != null)
        {
            FormAtlas.DestroyOwned(row.Thumbnail.texture);
            FormAtlas.DestroyOwned(row.Thumbnail);
            row.Thumbnail = null;
        }
    }

    private void ReleasePreviewAtlas()
    {
        if (previewImage != null) previewImage.sprite = null;
        previewAtlas?.Dispose();
        previewAtlas = null;
        previewAtlasId = null;
    }

    public void Dispose()
    {
        ReleasePreviewAtlas();
        for (int i = 0; i < rows.Count; i++)
            ReleaseRowThumb(rows[i]);
        rows.Clear();
        pickerBrowser?.Dispose();
        for (int i = 0; i < ownedAssets.Count; i++)
            FormAtlas.DestroyOwned(ownedAssets[i]);
        ownedAssets.Clear();
        if (overlay != null)
            UnityEngine.Object.Destroy(overlay);
    }
}
