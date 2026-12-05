using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

internal sealed class FormBrowser : IDisposable
{
    internal static readonly Vector2 WindowSize = new(860, 540);
    internal static readonly Color32 Sheet = new(16, 22, 38, 255);
    internal static readonly Color32 Surface = new(27, 37, 64, 255);
    internal static readonly Color32 SubHeader = new(22, 31, 54, 255);
    internal static readonly Color32 Inset = new(21, 30, 52, 255);
    internal static readonly Color32 Moss = new(38, 55, 85, 255);
    internal static readonly Color32 SelectedColor = new(38, 56, 90, 255);
    internal static readonly Color32 FrameEdge = new(99, 124, 168, 255);
    internal static readonly Color32 Edge = new(73, 93, 132, 255);
    internal static readonly Color32 Divider = new(53, 71, 107, 255);
    internal static readonly Color32 RowEdge = new(43, 59, 90, 255);
    internal static readonly Color32 Ink = new(238, 244, 255, 255);
    internal static readonly Color32 Muted = new(140, 160, 196, 255);
    internal static readonly Color32 Gold = new(238, 193, 121, 255);
    internal static readonly Color32 GoldInk = new(32, 25, 39, 255);
    internal static readonly Color32 DangerBg = new(59, 34, 46, 255);
    internal static readonly Color32 DangerEdge = new(110, 60, 78, 255);
    internal static readonly Color32 DangerInk = new(240, 198, 208, 255);
    internal static readonly Color32 OverlayScrim = new(8, 13, 25, 200);
    private static readonly Color32 Track = new(20, 28, 48, 255);
    private static readonly Color32 Thumb = new(66, 88, 128, 255);
    private static readonly Color32[] PixelPalette =
    {
        new(18, 23, 42, 255),    // 0 dark outline
        new(44, 43, 70, 255),    // 1 deep plum
        new(76, 70, 112, 255),   // 2 slate violet
        new(126, 110, 171, 255), // 3 soft lavender
        new(190, 167, 216, 255), // 4 pale lilac
        new(144, 104, 84, 255),  // 5 warm wood
        new(204, 158, 96, 255),  // 6 antique gold
        new(250, 220, 159, 255), // 7 bright gold
        new(46, 103, 101, 255),  // 8 deep teal
        new(112, 183, 168, 255), // 9 seafoam
        new(194, 234, 208, 255), // A mint highlight
        new(58, 76, 112, 255),   // B muted star light
        new(40, 54, 82, 255)     // C muted star dark
    };

    private static readonly string[] FacingLabels = { "↓", "↘", "→", "↗", "↑", "↖", "←", "↙" };
    private static readonly char[] NameSeparators = { '，', ',', '。', '；', ';', '\r', '\n' };
    private static readonly string[] CategoryLabels = { "角色", "收藏", "白盒" };
    private const int RowHeight = 58;
    private const int ListHeight = 312;
    private const int RowWidth = 362;

    private sealed class Row
    {
        internal Button Button;
        internal Image Background, AccentBar, Picture, StarIcon, CheckBox;
        internal Outline Border;
        internal Sprite Thumbnail;
        internal Text Title, Subtitle, CheckText;
        internal FormLibrary.Entry Entry;
        internal string LastPointerId;
    }

    private readonly Font font;
    private readonly InputField search;
    private readonly Text count, favoriteLabel, title, pointsLabel, statHp, statMove, statDodge, description, facingLabel;
    private readonly Button favorite, direction;
    private readonly Image favoriteStar;
    private readonly Outline favoriteOutline;
    private readonly Button[] categoryButtons = new Button[3];
    private readonly Image[] categoryBgs = new Image[3];
    private readonly Image[] categoryUnderlines = new Image[3];
    private readonly Text[] categoryTexts = new Text[3];
    private readonly Image preview, shadowImage;
    private readonly GameObject statStrip;
    private readonly ScrollRect list, detail;
    private readonly CanvasGroup controls;
    private readonly Row[] rows = new Row[Mathf.CeilToInt((float)ListHeight / RowHeight) + 1];
    private readonly List<FormLibrary.Entry> results = new();
    private readonly HashSet<string> checkedIds = new(StringComparer.Ordinal);
    private readonly List<UnityEngine.Object> ownedAssets = new();
    private readonly Sprite starFilled, starEmpty;
    private IReadOnlyList<FormLibrary.Entry> entries = Array.Empty<FormLibrary.Entry>();
    private FormAtlas atlas;
    private string selectedId;
    private string previewError;
    private int categoryIndex;
    private bool marking, refreshingRows;
    private int facing;
    private int displayedTuningVersion = -1;

    internal event Action Changed;
    internal event Action Activated;
    internal FormLibrary.Entry Selected { get; private set; }
    internal FormAtlas Atlas => atlas;
    internal bool Marking => marking;
    internal int CheckedCount => checkedIds.Count;
    internal bool HasDeletableResults { get; private set; }

    internal FormBrowser(RectTransform parent, Font font)
    {
        this.font = font;
        starFilled = BuildPixelSprite("收藏实星", 2, new[]
        {
            "...7...",
            "...7...",
            "7777777",
            ".66766.",
            "..666..",
            ".66.66.",
            ".6...6."
        });
        starEmpty = BuildPixelSprite("收藏空星", 2, new[]
        {
            "...B...",
            "...B...",
            "BBBBBBB",
            ".CCBCC.",
            "..CCC..",
            ".CC.CC.",
            ".C...C."
        });

        RectTransform root = Rect("角色浏览", parent, Vector2.zero, Vector2.zero);
        controls = root.gameObject.AddComponent<CanvasGroup>();

        // Left Roster Panel (x: -422 .. -24, y: -262 .. +212 -> center (-223, -25), size (398, 474))
        RectTransform leftPanel = PanelBox("名录面板", root, new Vector2(398, 474), new Vector2(-223, -25), Surface, Edge);

        // Flat Category Tabs bar at top of Left Panel (y: +219 in leftPanel local, h=36)
        RectTransform tabBar = PanelBox("分类页签栏", leftPanel, new Vector2(396, 36), new Vector2(0, 218), SubHeader, null);
        BoxLine("分类底线", leftPanel, new Vector2(396, 1), new Vector2(0, 200), Divider);
        float tabW = 396f / 3f;
        for (int i = 0; i < 3; i++)
        {
            int idx = i;
            float tx = -tabW + i * tabW;
            RectTransform tabRect = Rect($"页签_{CategoryLabels[i]}", tabBar, new Vector2(tabW, 36), new Vector2(tx, 0));
            Image bg = tabRect.gameObject.AddComponent<Image>();
            bg.color = Color.clear;
            var btn = tabRect.gameObject.AddComponent<Button>();
            btn.targetGraphic = bg;
            btn.transition = Selectable.Transition.None;
            btn.onClick.AddListener(() => SelectCategory(idx));
            Text lbl = Label(tabRect, font, CategoryLabels[i], new Vector2(tabW - 8, 30), Vector2.zero, 14, TextAnchor.MiddleCenter);
            Image line = BoxLine("激活下划线", tabRect, new Vector2(tabW, 2), new Vector2(0, -17), Gold);
            if (i < 2)
                BoxLine("页签竖线", tabRect, new Vector2(1, 20), new Vector2(tabW * .5f, 0), new Color32(42, 57, 88, 255));
            categoryButtons[i] = btn;
            categoryBgs[i] = bg;
            categoryTexts[i] = lbl;
            categoryUnderlines[i] = line;
        }

        // Search input + count readout
        search = TextInput(leftPanel, font, "搜索角色名或描述", new Vector2(378, 32), new Vector2(0, 174));
        search.characterLimit = 120;
        search.onValueChanged.AddListener(_ => Rebuild());
        count = Label(leftPanel, font, "", new Vector2(378, 20), new Vector2(0, 147), 13);
        count.color = Muted;

        // Character Scroll List
        list = Scroll(leftPanel, "角色列表", new Vector2(378, ListHeight), new Vector2(0, -23), Inset);
        for (int i = 0; i < rows.Length; i++)
            rows[i] = CreateRow(list.content);
        list.onValueChanged.AddListener(_ => BindRows());

        // Left Footer bar background (buttons placed by FormWorkshop at y = -239 in window space)
        PanelBox("左底栏", leftPanel, new Vector2(396, 46), new Vector2(0, -213), SubHeader, null);
        BoxLine("左底栏线", leftPanel, new Vector2(396, 1), new Vector2(0, -190), Divider);

        // Right Dossier Panel (x: -16 .. +422, y: -262 .. +212 -> center (+203, -25), size (438, 474))
        RectTransform rightPanel = PanelBox("档案面板", root, new Vector2(438, 474), new Vector2(203, -25), Surface, Edge);

        // Isometric Floor Showcase Stage (top of right panel)
        RectTransform art = PanelBox("角色预览台", rightPanel, new Vector2(414, 176), new Vector2(0, 137), new Color32(24, 35, 57, 255), Edge);
        art.gameObject.AddComponent<RectMask2D>();
        var floorImg = Rect("等距网格地板", art, new Vector2(414, 176), Vector2.zero).gameObject.AddComponent<Image>();
        floorImg.sprite = BuildIsoFloorSprite(207, 88);
        floorImg.raycastTarget = false;

        shadowImage = Rect("角色投影", art, new Vector2(80, 20), new Vector2(0, -48)).gameObject.AddComponent<Image>();
        shadowImage.sprite = BuildEllipseShadowSprite();
        shadowImage.color = new Color32(10, 16, 30, 136);
        shadowImage.raycastTarget = false;
        shadowImage.enabled = false;

        preview = Rect("角色模型", art, new Vector2(132, 132), new Vector2(0, 2)).gameObject.AddComponent<Image>();
        preview.preserveAspect = true;
        preview.raycastTarget = false;
        preview.enabled = false;

        // Subtle pixel potion bottle ornament (bottom-left of stage, CottagePalette)
        var potion = Rect("魔药瓶装饰", art, new Vector2(26, 30), new Vector2(-180, -64)).gameObject.AddComponent<Image>();
        potion.sprite = BuildPixelSprite("魔药瓶小饰", 2, new[]
        {
            "....000....",
            "...06760...",
            "....020....",
            "....020....",
            "..0023200..",
            ".023333320.",
            ".088999880.",
            ".089A99880.",
            ".089999880.",
            ".088888880.",
            "..0000000.."
        });
        potion.color = new Color(1f, 1f, 1f, .88f);
        potion.raycastTarget = false;

        // Favorite button (top-right inside stage)
        favorite = Button(art, font, "", new Vector2(86, 26), new Vector2(156, 67), ToggleFavorite, label: false, color: Surface, edge: Edge);
        favoriteOutline = favorite.GetComponent<Outline>();
        favoriteStar = Rect("收藏星标", favorite.transform, new Vector2(14, 14), new Vector2(-24, 0)).gameObject.AddComponent<Image>();
        favoriteStar.sprite = starEmpty;
        favoriteStar.raycastTarget = false;
        favoriteLabel = Label(favorite.transform, font, "收藏", new Vector2(54, 24), new Vector2(11, 0), 13, TextAnchor.MiddleCenter);

        // Direction rotate button (bottom-right inside stage)
        direction = Button(art, font, "朝向 ↓", new Vector2(76, 26), new Vector2(161, -67), () =>
        {
            facing = (facing + 1) % FormAtlas.Directions;
            facingLabel.text = "朝向 " + FacingLabels[facing];
            UpdatePreview();
        }, color: Surface, edge: Edge, fontSize: 13);
        facingLabel = direction.GetComponentInChildren<Text>();

        // Name + Skill Points header line
        title = Label(rightPanel, font, "", new Vector2(266, 30), new Vector2(-74, 28), 20);
        title.fontStyle = FontStyle.Bold;
        pointsLabel = Label(rightPanel, font, "", new Vector2(146, 26), new Vector2(134, 27), 13, TextAnchor.MiddleRight);
        pointsLabel.supportRichText = true;
        pointsLabel.color = Muted;
        BoxLine("名称分隔线", rightPanel, new Vector2(414, 1), new Vector2(0, 12), Divider);

        // Clean 3-column stat strip (no rounded colored pills)
        RectTransform stats = PanelBox("基础属性条", rightPanel, new Vector2(414, 32), new Vector2(0, -10), Inset, new Color32(51, 69, 104, 255));
        statStrip = stats.gameObject;
        BoxLine("属性分隔1", stats, new Vector2(1, 20), new Vector2(-69, 0), RowEdge);
        BoxLine("属性分隔2", stats, new Vector2(1, 20), new Vector2(69, 0), RowEdge);
        statHp = CreateStatCell(stats, -138, 134);
        statMove = CreateStatCell(stats, 0, 134);
        statDodge = CreateStatCell(stats, 138, 134);

        // Description & Skills Scroll (flat typographic layout, no nested cards)
        detail = Scroll(rightPanel, "角色描述和技能", new Vector2(414, 146), new Vector2(0, -107), Inset, new Color32(51, 69, 104, 255));
        description = Label(detail.content, font, "", new Vector2(382, 0), Vector2.zero, 14, TextAnchor.UpperLeft);
        description.supportRichText = true;
        description.lineSpacing = 1.24f;
        description.rectTransform.anchorMin = description.rectTransform.anchorMax = new Vector2(0, 1);
        description.rectTransform.pivot = new Vector2(0, 1);
        description.rectTransform.anchoredPosition = new Vector2(10, -8);
        description.verticalOverflow = VerticalWrapMode.Overflow;

        RefreshCategoryTabs();
    }

    private Text CreateStatCell(Transform parent, float x, float w)
    {
        Text cell = Label(parent, font, "", new Vector2(w, 28), new Vector2(x, 0), 13, TextAnchor.MiddleCenter);
        cell.supportRichText = true;
        return cell;
    }

    private void SelectCategory(int index)
    {
        if (categoryIndex == index) return;
        categoryIndex = index;
        checkedIds.Clear();
        RefreshCategoryTabs();
        Rebuild();
    }

    private void RefreshCategoryTabs()
    {
        for (int i = 0; i < 3; i++)
        {
            bool active = i == categoryIndex;
            categoryBgs[i].color = active ? Surface : Color.clear;
            categoryTexts[i].color = active ? Gold : Muted;
            categoryTexts[i].fontStyle = active ? FontStyle.Bold : FontStyle.Normal;
            categoryUnderlines[i].enabled = active;
        }
    }

    internal void SetEntries(IReadOnlyList<FormLibrary.Entry> catalog, bool canMark, string preferredId = null)
    {
        entries = catalog;
        if (!canMark)
        {
            marking = false;
            checkedIds.Clear();
        }
        checkedIds.RemoveWhere(id => !Contains(id));
        Rebuild(preferredId);
    }

    internal void ResetFilters()
    {
        search.SetTextWithoutNotify(string.Empty);
        categoryIndex = 0;
        RefreshCategoryTabs();
    }

    internal void RefreshName(FormLibrary.Entry entry)
    {
        if (!Matches(entry, SearchTerms()))
            search.SetTextWithoutNotify(string.Empty);
        Rebuild(entry.id);
    }

    internal void SetInteractive(bool interactive)
    {
        controls.interactable = interactive;
        if (!interactive) ResetRowClicks();
    }

    private void ResetRowClicks()
    {
        foreach (Row row in rows) row.LastPointerId = null;
    }

    internal void SetMarking(bool enabled)
    {
        ResetRowClicks();
        marking = enabled;
        if (!marking)
            checkedIds.Clear();
        BindRows();
        Changed?.Invoke();
    }

    internal void CheckResults()
    {
        foreach (var entry in results)
            if (!FormLibrary.IsDefault(entry))
                checkedIds.Add(entry.id);
        BindRows();
        Changed?.Invoke();
    }

    internal List<FormLibrary.Entry> CheckedEntries()
    {
        var targets = new List<FormLibrary.Entry>();
        foreach (var entry in entries)
            if (checkedIds.Contains(entry.id) && !FormLibrary.IsDefault(entry))
                targets.Add(entry);
        return targets;
    }

    internal void UpdatePreview()
    {
        if (Selected != null && displayedTuningVersion != WorkshopBalanceTuning.Version)
            Select(Selected);
        if (atlas == null)
            return;
        preview.sprite = atlas.Frame(facing, Time.unscaledTime % 6f >= 3f, Time.unscaledTimeAsDouble);
        preview.rectTransform.localScale = atlas.FlipForDirection(facing) ? new Vector3(-1f, 1f, 1f) : Vector3.one;
    }

    internal void Clear()
    {
        ResetRowClicks();
        marking = false;
        checkedIds.Clear();
        entries = Array.Empty<FormLibrary.Entry>();
        results.Clear();
        Selected = null;
        if (preview != null)
        {
            preview.sprite = null;
            preview.enabled = false;
            shadowImage.enabled = false;
            title.text = "";
            pointsLabel.text = "";
            description.text = "";
            statStrip.SetActive(false);
            direction.interactable = false;
        }
        atlas?.Dispose();
        atlas = null;
        foreach (Row row in rows)
            ReleaseThumbnail(row);
    }

    public void Dispose()
    {
        Clear();
        foreach (UnityEngine.Object asset in ownedAssets)
            FormAtlas.DestroyOwned(asset);
        ownedAssets.Clear();
    }

    private bool Contains(string id)
    {
        foreach (var entry in entries)
            if (entry.id == id)
                return true;
        return false;
    }

    private void Rebuild(string preferredId = null)
    {
        ResetRowClicks();
        string[] terms = SearchTerms();
        bool favoritesOnly = categoryIndex == 1;
        bool whiteboxesOnly = categoryIndex == 2;
        int categoryCount = 0;
        results.Clear();
        HasDeletableResults = false;
        var other = new List<FormLibrary.Entry>();
        foreach (var entry in entries)
        {
            bool saved = FormLibrary.IsFavorite(entry);
            if (FormLibrary.IsWhitebox(entry) != whiteboxesOnly || favoritesOnly && !saved) continue;
            categoryCount++;
            if (Matches(entry, terms))
            {
                (saved ? results : other).Add(entry);
                HasDeletableResults |= !FormLibrary.IsDefault(entry);
            }
        }
        results.AddRange(other);
        count.text = results.Count == 0
            ? (whiteboxesOnly ? "没有符合条件的白盒" : favoritesOnly ? "没有符合条件的收藏" : "没有符合条件的角色")
            : $"显示 {results.Count} / {categoryCount} 个{(whiteboxesOnly ? "白盒" : "角色")}";
        list.StopMovement();
        list.content.sizeDelta = new Vector2(RowWidth, Mathf.Max(ListHeight, results.Count * RowHeight));
        list.content.anchoredPosition = Vector2.zero;
        int index = results.FindIndex(entry => entry.id == (preferredId ?? selectedId));
        if (index < 0 && results.Count > 0)
            index = 0;
        Select(index < 0 ? null : results[index]);
        if (index >= 0)
            list.content.anchoredPosition = new Vector2(0, Mathf.Clamp(
                (index + 1) * RowHeight - ListHeight, 0, list.content.sizeDelta.y - ListHeight));
        BindRows();
    }

    private string[] SearchTerms() => search.text.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);

    private static bool Matches(FormLibrary.Entry entry, string[] terms)
    {
        if (terms.Length == 0)
            return true;
        string corpus = FormLibrary.CustomName(entry.id) + "\n" + DefaultName(entry) + "\n" + entry.name
            + "\n" + FormLibrary.DefaultHelp(entry);
        foreach (string term in terms)
            if (corpus.IndexOf(term, StringComparison.OrdinalIgnoreCase) < 0)
                return false;
        return true;
    }

    private void Select(FormLibrary.Entry entry)
    {
        bool changed = Selected != entry;
        if (changed)
        {
            preview.sprite = null;
            preview.enabled = false;
            shadowImage.enabled = false;
            atlas?.Dispose();
            atlas = null;
            Selected = entry;
            if (entry != null)
                selectedId = entry.id;
            previewError = null;
            try
            {
                if (entry != null)
                    atlas = new FormAtlas(entry.name, FormLibrary.Read(entry));
            }
            catch (Exception failure) when (FormLibrary.IsReadFailure(failure))
            {
                previewError = failure is System.IO.InvalidDataException ? failure.Message : "角色图集无法读取。";
            }
            facing = 0;
            facingLabel.text = "朝向 ↓";
            direction.interactable = atlas != null && atlas.HasEightDirections;
            preview.enabled = shadowImage.enabled = atlas != null;
            UpdatePreview();
        }
        string customName = entry == null ? "" : FormLibrary.CustomName(entry.id);
        title.text = entry == null ? "" : !string.IsNullOrEmpty(customName) ? customName
            : DefaultName(entry) + (FormLibrary.IsDefault(entry) ? " · 默认" : "");

        displayedTuningVersion = WorkshopBalanceTuning.Version;
        FormCombat combat = entry == null ? null : (entry.id == string.Empty ? FormCombat.OriginalFox : atlas?.Combat);
        UpdateStatsAndPoints(combat);

        string details = Describe(entry, atlas, combat, previewError);
        if (changed || description.text != details)
        {
            description.text = details;
            float height = Mathf.Ceil(description.preferredHeight);
            description.rectTransform.sizeDelta = new Vector2(382, height);
            detail.StopMovement();
            detail.content.sizeDelta = new Vector2(394, Mathf.Max(146, height + 16));
            detail.content.anchoredPosition = Vector2.zero;
        }
        bool isFav = entry != null && FormLibrary.IsFavorite(entry);
        favorite.interactable = entry != null;
        favoriteStar.sprite = isFav ? starFilled : starEmpty;
        favoriteLabel.text = isFav ? "已收藏" : "收藏";
        favoriteLabel.color = isFav ? Gold : Ink;
        favoriteOutline.effectColor = isFav ? Gold : Edge;
        Changed?.Invoke();
    }

    private void UpdateStatsAndPoints(FormCombat combat)
    {
        if (combat == null)
        {
            statStrip.SetActive(false);
            pointsLabel.text = "";
            return;
        }
        statStrip.SetActive(true);
        statHp.text = $"<color=#8CA0C4>生命</color>  <b>{combat.MaxHealth:0.##}</b>";
        statMove.text = $"<color=#8CA0C4>移速</color>  <b>×{combat.MoveMultiplier:0.##}</b>";
        statDodge.text = $"<color=#8CA0C4>闪避</color>  <b>{combat.DodgeCount}次/{combat.DodgeCooldown:0.#}s</b>";

        int roomLimit = MatchArena.Active?.SkillPointLimit ?? WorkshopBudget.DefaultLimit;
        double? pts = null;
        if (combat.version == 4 && combat.workshop != null && combat.WorkshopSkills != null)
            pts = WorkshopBudget.Evaluate(combat.workshop, combat.WorkshopSkills, combat.WorkshopPassives).ForLimit(roomLimit).Spent;
        else if (combat.DefaultSkillPoints.HasValue)
            pts = combat.SkillPointsFor(roomLimit);

        if (pts.HasValue && double.IsFinite(pts.Value))
        {
            MatchArena arena = MatchArena.Active;
            int limit = arena?.SkillPointLimit ?? WorkshopBudget.DefaultLimit;
            string pStr = pts.Value <= 1000000d ? $"{pts.Value:0.0}" : $"{pts.Value:0.0e+0}";
            string col = arena is { FreeMode: true } || pts.Value <= limit + .05d ? "#EEC179" : "#F0A0B0";
            pointsLabel.text = arena is { FreeMode: true }
                ? $"技能点 <color={col}><b>{pStr}</b></color>"
                : $"技能点 <color={col}><b>{pStr}</b></color> / {limit}";
        }
        else
            pointsLabel.text = "";
    }

    private void ToggleFavorite()
    {
        if (Selected == null)
            return;
        FormLibrary.SetFavorite(Selected, !FormLibrary.IsFavorite(Selected));
        Rebuild();
    }

    private Row CreateRow(RectTransform content)
    {
        var row = new Row();
        row.Button = Button(content, font, "", new Vector2(RowWidth, RowHeight - 4), Vector2.zero,
            () =>
            {
                if (row.Entry == null)
                    return;
                if (marking && !FormLibrary.IsDefault(row.Entry) && !checkedIds.Add(row.Entry.id))
                    checkedIds.Remove(row.Entry.id);
                Select(row.Entry);
                BindRows();
            }, label: false, color: Inset, edge: RowEdge);
        row.Button.gameObject.AddComponent<FormBrowserRowClick>().Clicked = pointer =>
        {
            if (marking || row.Entry == null || !row.Button.IsActive() || !row.Button.IsInteractable())
            {
                row.LastPointerId = null;
                return;
            }
            string previousId = row.LastPointerId;
            row.LastPointerId = row.Entry.id;
            if (pointer.clickCount != 2 || previousId != row.Entry.id) return;
            row.LastPointerId = null;
            Select(row.Entry);
            BindRows();
            Activated?.Invoke();
        };
        row.Background = (Image)row.Button.targetGraphic;
        row.Border = row.Button.GetComponent<Outline>();

        var rect = (RectTransform)row.Button.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, 1);

        // 3px Gold left selection indicator
        row.AccentBar = BoxLine("选中金条", rect, new Vector2(3, RowHeight - 4), new Vector2(-RowWidth * .5f + 1.5f, 0), Gold);
        row.AccentBar.enabled = false;

        // Crisp dark thumbnail frame
        RectTransform thumbFrame = PanelBox("缩略图框", rect, new Vector2(42, 42), new Vector2(-148, 0), Sheet, new Color32(51, 69, 104, 255));
        row.Picture = Rect("角色缩略图", thumbFrame, new Vector2(38, 38), Vector2.zero).gameObject.AddComponent<Image>();
        row.Picture.raycastTarget = false;
        row.Picture.preserveAspect = true;
        row.Picture.enabled = false;

        row.Title = Label(rect, font, "", new Vector2(256, 22), new Vector2(10, 10), 15);
        row.Subtitle = Label(rect, font, "", new Vector2(256, 18), new Vector2(10, -10), 12);
        row.Subtitle.color = Muted;

        // Right-side pixel star (normal mode)
        row.StarIcon = Rect("行收藏星", rect, new Vector2(14, 14), new Vector2(160, 0)).gameObject.AddComponent<Image>();
        row.StarIcon.sprite = starEmpty;
        row.StarIcon.raycastTarget = false;

        // Right-side checkbox (batch marking mode)
        RectTransform checkRect = PanelBox("多选框", rect, new Vector2(16, 16), new Vector2(160, 0), Sheet, Edge);
        row.CheckBox = checkRect.GetComponent<Image>();
        row.CheckText = Label(checkRect, font, "", new Vector2(16, 16), Vector2.zero, 12, TextAnchor.MiddleCenter);
        row.CheckText.color = GoldInk;
        row.CheckText.fontStyle = FontStyle.Bold;
        checkRect.gameObject.SetActive(false);

        row.Button.gameObject.SetActive(false);
        return row;
    }

    private void BindRows()
    {
        if (refreshingRows)
            return;
        refreshingRows = true;
        int first = Mathf.Clamp(Mathf.FloorToInt(list.content.anchoredPosition.y / RowHeight),
            0, Mathf.Max(0, results.Count - 1));
        for (int offset = 0; offset < rows.Length; offset++)
        {
            int index = first + offset;
            Row row = rows[index % rows.Length];
            FormLibrary.Entry entry = index < results.Count ? results[index] : null;
            if (row.Entry != entry)
            {
                row.LastPointerId = null;
                ReleaseThumbnail(row);
                row.Entry = entry;
                if (entry != null)
                {
                    row.Thumbnail = FormLibrary.LoadThumbnail(entry);
                    row.Picture.sprite = row.Thumbnail;
                    row.Picture.enabled = row.Thumbnail != null;
                }
            }
            row.Button.gameObject.SetActive(entry != null);
            if (entry == null)
                continue;
            ((RectTransform)row.Button.transform).anchoredPosition = new Vector2(0, -index * RowHeight - 2);
            bool selected = entry == Selected;
            row.Background.color = selected ? SelectedColor : Inset;
            row.Border.effectColor = selected ? FrameEdge : RowEdge;
            row.AccentBar.enabled = selected;
            string name = DisplayName(entry);
            row.Title.text = name;
            row.Title.color = selected ? Color.white : Ink;
            row.Title.fontStyle = selected ? FontStyle.Bold : FontStyle.Normal;
            string help = FormLibrary.DefaultHelp(entry);
            row.Subtitle.text = FormLibrary.IsWhitebox(entry) ? "工坊白盒 · 可继续编辑"
                : help != null ? help.Split('\n')[0] : entry.name != name ? entry.name : "个人角色";

            bool isDefault = FormLibrary.IsDefault(entry);
            row.StarIcon.gameObject.SetActive(!marking);
            row.CheckBox.gameObject.SetActive(marking && !isDefault);
            if (!marking)
            {
                bool fav = FormLibrary.IsFavorite(entry);
                row.StarIcon.sprite = fav ? starFilled : starEmpty;
                row.StarIcon.color = new Color(1f, 1f, 1f, fav ? 1f : .30f);
            }
            else if (!isDefault)
            {
                bool isChecked = checkedIds.Contains(entry.id);
                row.CheckBox.color = isChecked ? Gold : Sheet;
                row.CheckText.text = isChecked ? "✓" : "";
            }
        }
        refreshingRows = false;
    }

    private static void ReleaseThumbnail(Row row)
    {
        if (row.Picture != null)
        {
            row.Picture.sprite = null;
            row.Picture.enabled = false;
        }
        row.Entry = null;
        if (row.Thumbnail != null)
        {
            FormAtlas.DestroyOwned(row.Thumbnail.texture);
            FormAtlas.DestroyOwned(row.Thumbnail);
            row.Thumbnail = null;
        }
    }

    internal static string DisplayName(FormLibrary.Entry entry)
    {
        string custom = FormLibrary.CustomName(entry.id);
        return string.IsNullOrEmpty(custom) ? DefaultName(entry) : custom;
    }

    internal static string DefaultName(FormLibrary.Entry entry)
    {
        string name = string.IsNullOrWhiteSpace(entry.name) ? "未命名形态" : entry.name.Trim();
        int end = name.IndexOfAny(NameSeparators);
        if (end > 0)
            name = name.Substring(0, end);
        var characters = new System.Globalization.StringInfo(name);
        return characters.LengthInTextElements <= 16 ? name : characters.SubstringByTextElements(0, 15) + "…";
    }

    private static string EscapeRichText(string text)
        => string.IsNullOrEmpty(text) ? "" : text.Replace("<", "＜").Replace(">", "＞");

    private static string Describe(FormLibrary.Entry entry, FormAtlas atlas, FormCombat combat, string error)
    {
        if (entry == null)
            return "";
        var lines = new List<string>();
        string prompt = entry.name?.Trim();
        string help = FormLibrary.DefaultHelp(entry);

        if (!string.IsNullOrEmpty(help))
            lines.Add($"<color=#ABBAD6>{EscapeRichText(help)}</color>");
        else
        {
            if (!string.IsNullOrEmpty(prompt) && prompt != DisplayName(entry))
                lines.Add($"<color=#ABBAD6>{EscapeRichText(prompt)}</color>");
            if (combat != null)
            {
                if (combat.workshopWhitebox)
                    lines.Add("<color=#ABBAD6>工坊白盒，可复制到工坊继续修改。</color>");
                if (combat.DefaultSkillPoints is double legacyPoints)
                {
                    MatchArena arena = MatchArena.Active;
                    if (arena != null && arena.FreeMode)
                        lines.Add($"<color=#8CA0C4>旧版角色 · 自由模式不限技能点（{legacyPoints:0.0}）</color>");
                    else
                    {
                        int limit = arena?.SkillPointLimit ?? WorkshopBudget.DefaultLimit;
                        string issue = combat.WorkshopCompetitiveIssue(limit);
                        lines.Add(issue == null
                            ? $"<color=#7FCBC2>竞技场可用</color>"
                            : $"<color=#F0A0B0>竞技场禁赛：{EscapeRichText(issue)}</color>");
                    }
                }
            }
        }

        if (combat != null)
        {
            string skills = SkillLines(combat);
            if (!string.IsNullOrEmpty(skills))
                lines.Add(skills);
        }

        if (!string.IsNullOrEmpty(error))
            lines.Add($"<color=#F0A0B0>{EscapeRichText(error)}</color>");

        return string.Join("\n\n", lines);
    }

    internal static string SkillLines(FormCombat combat)
    {
        var list = new List<string>();
        if (combat.WorkshopSkills is FormAttack[] skills)
        {
            for (int i = 0; i < skills.Length; i++)
                if (skills[i] is FormAttack skill)
                    list.Add($"<color=#EEC179><b>{WorkshopDesign.Bindings[i]}</b></color>  {EscapeRichText(skill.name)} · 伤害 {skill.damage:0.##} · 间隔 {skill.Cycle:0.##}s");
            if (combat.WorkshopPassives is { Length: > 0 } passives)
            {
                var names = new List<string>();
                foreach (FormMechanic passive in passives)
                {
                    if (passive == null) continue;
                    string label = passive.trigger switch
                    {
                        "onDodge" => "闪避后",
                        "onShieldBreak" => "护盾破碎",
                        "lowSelfHp" => $"自身低血(≤{Mathf.RoundToInt(passive.triggerParam * 100f)}%)",
                        "onHurtN" => $"受击{passive.triggerCount}次",
                        "onKill" => "击败敌人",
                        _ => passive.trigger
                    };
                    if (!names.Contains(label)) names.Add(label);
                }
                if (names.Count > 0)
                    list.Add($"<color=#7FCBC2><b>被动</b></color>  {string.Join(" · ", names)}");
            }
            if (combat.workshop != null && combat.workshop.AppearanceOnly)
                list.Add("<color=#8CA0C4>仅外观</color>");
            return string.Join("\n", list);
        }

        var melee = combat.melee;
        var ranged = combat.ranged;
        if (!string.IsNullOrEmpty(combat.Tags))
            list.Add($"<color=#8CA0C4>{EscapeRichText(combat.Tags)}</color>");
        string damage = melee.ActionVisual == FormVisual.charge ? "满蓄伤害" : "伤害";
        list.Add(melee.enabled
            ? $"<color=#EEC179><b>左键</b></color>  {EscapeRichText(melee.name)} · {damage} {Math.Round((double)melee.damage, MidpointRounding.AwayFromZero):0} · 间隔 {melee.Cycle:0.00}s · 范围 {melee.reach:0.##} 格"
            : "<color=#8CA0C4>左键  无近战</color>");

        if (ranged.enabled && ranged.fieldOnly && ranged.effects is { } effects
            && Array.Find(effects, effect => effect.Visual == FormVisual.wave) is FormMechanic wave)
            list.Add($"<color=#EEC179><b>右键</b></color>  {EscapeRichText(ranged.name)} · 中心伤害 {wave.damage:0.##} · 间隔 {ranged.Cycle:0.00}s · 半径 {FormField.WaveOuterRadius(wave.radius):0.##} 格");
        else if (ranged.enabled)
            list.Add(ranged.HasBurst
                ? $"<color=#EEC179><b>右键</b></color>  {EscapeRichText(ranged.name)} · 单发 {Math.Round((double)ranged.damage, MidpointRounding.AwayFromZero):0} · 每轮 {ranged.burstCount} 发 · 每发 {ranged.burstInterval:0.00}s"
                : $"<color=#EEC179><b>右键</b></color>  {EscapeRichText(ranged.name)} · 伤害 {Math.Round((double)ranged.damage, MidpointRounding.AwayFromZero):0} · 间隔 {ranged.Cycle:0.00}s · 弹速 {ranged.speed:0.#} 格/秒");
        else
            list.Add("<color=#8CA0C4>右键  无远程</color>");

        return string.Join("\n", list);
    }

    internal Sprite BuildPixelSprite(string name, int pixelScale, string[] rowsData)
    {
        int h = rowsData.Length, w = rowsData[0].Length;
        int tw = w * pixelScale, th = h * pixelScale;
        var tex = new Texture2D(tw, th, TextureFormat.RGBA32, false)
        {
            name = name,
            filterMode = FilterMode.Point,
            wrapMode = TextureWrapMode.Clamp
        };
        var pixels = new Color32[tw * th];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            char ch = rowsData[y][x];
            int idx = ch >= '0' && ch <= '9' ? ch - '0' : ch >= 'A' && ch <= 'C' ? 10 + (ch - 'A') : -1;
            if (idx < 0 || idx >= PixelPalette.Length) continue;
            Color32 col = PixelPalette[idx];
            int pyBase = (h - 1 - y) * pixelScale;
            int pxBase = x * pixelScale;
            for (int sy = 0; sy < pixelScale; sy++)
            for (int sx = 0; sx < pixelScale; sx++)
                pixels[(pyBase + sy) * tw + (pxBase + sx)] = col;
        }
        tex.SetPixels32(pixels);
        tex.Apply(false, true);
        var sprite = Sprite.Create(tex, new Rect(0, 0, tw, th), Vector2.one * .5f, 100f, 0, SpriteMeshType.FullRect);
        ownedAssets.Add(tex);
        ownedAssets.Add(sprite);
        return sprite;
    }

    internal Sprite BuildIsoFloorSprite(int w, int h)
    {
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
        {
            name = "角色库等距地板",
            filterMode = FilterMode.Point,
            wrapMode = TextureWrapMode.Clamp
        };
        Color32 bg = new(24, 35, 57, 255);
        Color32 line = new(41, 56, 86, 255);
        var pixels = new Color32[w * h];
        const int cell = 24;
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int u = x + y * 2;
            int v = x - y * 2 + h * 4;
            bool grid = (u % cell == 0) || (v % cell == 0);
            pixels[y * w + x] = grid ? line : bg;
        }
        tex.SetPixels32(pixels);
        tex.Apply(false, true);
        var sprite = Sprite.Create(tex, new Rect(0, 0, w, h), Vector2.one * .5f, 100f, 0, SpriteMeshType.FullRect);
        ownedAssets.Add(tex);
        ownedAssets.Add(sprite);
        return sprite;
    }

    internal Sprite BuildEllipseShadowSprite()
    {
        const int w = 48, h = 16;
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
        {
            name = "角色库投影椭圆",
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp
        };
        var pixels = new Color32[w * h];
        float rx = w * .48f, ry = h * .46f;
        float cx = (w - 1) * .5f, cy = (h - 1) * .5f;
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            float dx = (x - cx) / rx, dy = (y - cy) / ry;
            float d = Mathf.Sqrt(dx * dx + dy * dy);
            byte a = (byte)Mathf.RoundToInt(Mathf.Clamp01(1f - Mathf.InverseLerp(.45f, 1f, d)) * 255f);
            pixels[y * w + x] = new Color32(255, 255, 255, a);
        }
        tex.SetPixels32(pixels);
        tex.Apply(false, true);
        var sprite = Sprite.Create(tex, new Rect(0, 0, w, h), Vector2.one * .5f, 100f, 0, SpriteMeshType.FullRect);
        ownedAssets.Add(tex);
        ownedAssets.Add(sprite);
        return sprite;
    }

    internal static RectTransform PanelBox(string name, Transform parent, Vector2 size, Vector2 position, Color32 fill, Color32? outline)
    {
        RectTransform rect = Rect(name, parent, size, position);
        Image img = rect.gameObject.AddComponent<Image>();
        img.color = fill;
        img.raycastTarget = false;
        if (outline.HasValue)
            AddFrame(rect, outline.Value);
        return rect;
    }

    internal static Image BoxLine(string name, Transform parent, Vector2 size, Vector2 position, Color32 color)
    {
        RectTransform rect = Rect(name, parent, size, position);
        Image img = rect.gameObject.AddComponent<Image>();
        img.color = color;
        img.raycastTarget = false;
        return img;
    }

    internal static void AddFrame(RectTransform rect, Color32 color)
    {
        var outline = rect.gameObject.AddComponent<Outline>();
        outline.effectDistance = new Vector2(1, -1);
        outline.effectColor = color;
    }

    internal static InputField TextInput(Transform parent, Font font, string hint, Vector2 size, Vector2 position)
    {
        var rect = Rect(hint, parent, size, position);
        var image = rect.gameObject.AddComponent<Image>();
        image.color = Inset;
        AddFrame(rect, new Color32(65, 85, 123, 255));
        Vector2 textSize = size - new Vector2(18, 4);
        Text glyphs = Label(rect, font, "", textSize, Vector2.zero, 14);
        Text placeholder = Label(rect, font, hint, textSize, Vector2.zero, 14);
        placeholder.color = Muted;
        var input = rect.gameObject.AddComponent<InputField>();
        input.targetGraphic = image;
        input.textComponent = glyphs;
        input.placeholder = placeholder;
        input.caretColor = Gold;
        input.selectionColor = new Color32(99, 124, 168, 120);
        return input;
    }

    internal static ScrollRect Scroll(Transform parent, string name, Vector2 size, Vector2 position, Color32 bg, Color32? border = null)
    {
        RectTransform outer = Rect(name, parent, size, position);
        outer.gameObject.AddComponent<Image>().color = bg;
        if (border.HasValue)
            AddFrame(outer, border.Value);
        var scroll = outer.gameObject.AddComponent<ScrollRect>();
        scroll.horizontal = false;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.inertia = false;
        scroll.scrollSensitivity = 32;
        RectTransform viewport = Rect("Viewport", outer, new Vector2(size.x - 14, size.y), new Vector2(-7, 0));
        viewport.gameObject.AddComponent<RectMask2D>();
        RectTransform content = Rect("Content", viewport, new Vector2(size.x - 14, size.y), Vector2.zero);
        content.anchorMin = content.anchorMax = content.pivot = new Vector2(0, 1);
        content.anchoredPosition = Vector2.zero;
        scroll.viewport = viewport;
        scroll.content = content;
        var bar = Rect("Scrollbar", outer, new Vector2(8, size.y - 6), new Vector2(size.x * .5f - 6, 0));
        bar.gameObject.AddComponent<Image>().color = Track;
        var handle = Rect("Handle", bar, Vector2.zero, Vector2.zero);
        Image thumb = handle.gameObject.AddComponent<Image>();
        thumb.color = Thumb;
        var scrollbar = bar.gameObject.AddComponent<Scrollbar>();
        scrollbar.handleRect = handle;
        scrollbar.targetGraphic = thumb;
        scrollbar.direction = Scrollbar.Direction.BottomToTop;
        scroll.verticalScrollbar = scrollbar;
        scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
        return scroll;
    }

    internal static void ClearFocus()
    {
        if (EventSystem.current != null)
            EventSystem.current.SetSelectedGameObject(null);
    }

    internal static RectTransform Rect(string name, Transform parent, Vector2 size, Vector2 position)
    {
        var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.one * .5f;
        rect.sizeDelta = size;
        rect.anchoredPosition = position;
        return rect;
    }

    internal static Text Label(Transform parent, Font font, string value, Vector2 size, Vector2 position, int pixels,
        TextAnchor alignment = TextAnchor.MiddleLeft)
    {
        var text = Rect(value, parent, size, position).gameObject.AddComponent<Text>();
        text.font = font;
        text.fontSize = pixels;
        text.color = Ink;
        text.text = value;
        text.alignment = alignment;
        text.supportRichText = false;
        text.raycastTarget = false;
        return text;
    }

    internal static Button Button(Transform parent, Font font, string value, Vector2 size, Vector2 position,
        UnityEngine.Events.UnityAction action, bool label = true, Color32? color = null, Color32? edge = null,
        Color32? textColor = null, int fontSize = 14, bool bold = false)
    {
        RectTransform rect = Rect(value, parent, size, position);
        Image image = rect.gameObject.AddComponent<Image>();
        image.color = color ?? Moss;
        if (edge.HasValue)
            AddFrame(rect, edge.Value);
        else if (!color.HasValue)
            AddFrame(rect, Edge);
        var button = rect.gameObject.AddComponent<Button>();
        button.targetGraphic = image;
        var colors = button.colors;
        colors.fadeDuration = .10f;
        colors.highlightedColor = new Color(1.12f, 1.12f, 1.12f, 1f);
        colors.pressedColor = new Color(.86f, .86f, .86f, 1f);
        colors.disabledColor = new Color(.55f, .55f, .60f, .55f);
        button.colors = colors;
        button.onClick.AddListener(action);
        if (label)
        {
            Text lbl = Label(rect, font, value, size - new Vector2(8, 0), Vector2.zero, fontSize, TextAnchor.MiddleCenter);
            lbl.color = textColor ?? Ink;
            if (bold) lbl.fontStyle = FontStyle.Bold;
        }
        return button;
    }

    internal static Button PrimaryButton(Transform parent, Font font, string value, Vector2 size, Vector2 position,
        UnityEngine.Events.UnityAction action)
        => Button(parent, font, value, size, position, action, color: Gold, edge: null, textColor: GoldInk, fontSize: 15, bold: true);

    internal static Button DangerButton(Transform parent, Font font, string value, Vector2 size, Vector2 position,
        UnityEngine.Events.UnityAction action)
        => Button(parent, font, value, size, position, action, color: DangerBg, edge: DangerEdge, textColor: DangerInk, fontSize: 14);
}
