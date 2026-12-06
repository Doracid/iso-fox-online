using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

internal sealed class TdDesignUi : IDisposable
{
    private readonly TdMatchManager match;
    private readonly Canvas canvas;
    private readonly Font font;
    private readonly RectTransform root, portal, header, sidebar;
    private readonly Text portalText, lobbyNotice, heading, timer, total, status, empty, waiting, readyWarning;
    private readonly ScrollRect shelf;
    private readonly Button team, ready;
    private const float DesignScale = 1.3f, PortalScale = 1.45f;
    private const int Slots = NetworkFox.TdDeckLimit;
    private readonly RectTransform[] cards = new RectTransform[Slots];
    private readonly Text[] titles = new Text[Slots], details = new Text[Slots], artBadges = new Text[Slots], costs = new Text[Slots];
    private readonly Image[] pictures = new Image[Slots];
    private readonly Button[] remove = new Button[Slots];
    private readonly Dictionary<string, FormAtlas> starterArt = new();
    private FormAtlas foxArt;
    private int pendingDeletion = -1;
    private bool deletionConfirmed;
    private double deleteDeadline;
    private uint shownMatch;
    private double nextPaint;
    private bool CanEdit => match.LocalPlayer.InTdDesign && !match.LocalPlayer.TdDesignReady &&
        !GameAudio.SettingsOpen && match.LocalPlayer.ArenaTime < match.Round.Until;

    internal TdDesignUi(Canvas canvas, TdMatchManager match)
    {
        this.match = match;
        this.canvas = canvas;
        font = canvas.GetComponent<HudLanguage>()?.ChineseFont ?? Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        root = FormBrowser.Rect("塔防", canvas.transform, Vector2.zero, Vector2.zero);
        Stretch(root);
        lobbyNotice = Label(root, "", 480, 42, 0, -72, 18, TextAnchor.MiddleCenter);
        lobbyNotice.rectTransform.anchorMin = lobbyNotice.rectTransform.anchorMax = new(.5f, 1);
        portal = FormBrowser.PanelBox("塔防入口", root, new(392, 70), Vector2.zero, FormBrowser.Sheet, FormBrowser.FrameEdge);
        portalText = Label(portal, "", 376, 52, 0, 0, 16, TextAnchor.MiddleCenter);
        team = FormBrowser.Button(portal, font, "", new(150, 28), new(0, -27), match.ToggleTdTeams, fontSize: 14);

        header = FormBrowser.Rect("设计期倒计时", root, new(370, 60), new(0, -9));
        header.anchorMin = header.anchorMax = header.pivot = new(.5f, 1);
        heading = Label(header, "", 208, 27, -44, 12, 18, TextAnchor.MiddleRight);
        timer = Label(header, "", 90, 30, 107, 12, 24, TextAnchor.MiddleCenter);
        timer.color = FormBrowser.Gold;
        var guide = Label(header, "按 Enter 输入提示词生成卡牌", 340, 23, 0, -15, 14, TextAnchor.MiddleCenter);
        timer.fontStyle = FontStyle.Bold;
        foreach (var label in new[] { heading, timer, guide }) MoonlightHudStyle.ShadowText(label);

        sidebar = FormBrowser.PanelBox("本局卡库", root, new(328, 486), new(-8, -16),
            new Color32(36, 44, 48, 226), FormBrowser.FrameEdge);
        sidebar.anchorMin = sidebar.anchorMax = sidebar.pivot = new(1, .5f);
        sidebar.GetComponent<Image>().raycastTarget = true;
        total = Label(sidebar, "", 300, 32, 0, 221, 20);
        total.fontStyle = FontStyle.Bold;
        status = Label(sidebar, "", 300, 46, 0, 183, 14);
        shelf = FormBrowser.Scroll(sidebar, "卡库列表", new(312, 284), new(0, 14), FormBrowser.Inset);
        empty = Label(shelf.content, "空卡组开战时使用四张标准基础卡", 280, 56, 0, -32, 14, TextAnchor.MiddleCenter);
        empty.rectTransform.anchorMin = empty.rectTransform.anchorMax = new(.5f, 1);
        for (int i = 0; i < Slots; i++)
        {
            cards[i] = Row(shelf, "本局卡牌", 292, 118);
            pictures[i] = FormBrowser.Rect("待机缩略图", cards[i], new(52, 52), new(-110, -37)).gameObject.AddComponent<Image>();
            pictures[i].preserveAspect = true;
            pictures[i].raycastTarget = false;
            var badge = FormBrowser.PanelBox("费用", cards[i], new(48, 22), new(-110, -76), FormBrowser.Gold, null);
            costs[i] = Label(badge, "", 48, 22, 0, 0, 14, TextAnchor.MiddleCenter);
            costs[i].color = FormBrowser.GoldInk;
            artBadges[i] = Label(cards[i], "补绘像素中", 76, 22, -105, -101, 12, TextAnchor.MiddleCenter);
            artBadges[i].color = FormBrowser.Gold;
            titles[i] = Label(cards[i], "", 178, 24, 17, -16, 15);
            titles[i].supportRichText = false;
            details[i] = Label(cards[i], "", 206, 85, 32, -73, 13, TextAnchor.UpperLeft);
            details[i].supportRichText = false;
            int index = i;
            remove[i] = FormBrowser.Button(cards[i], font, "×", new(27, 26), new(127, -16), () => Remove(index), fontSize: 18);
            remove[i].navigation = new Navigation { mode = Navigation.Mode.None };
            PositionRow(cards[i], i * 122 + 3, 118);
        }
        waiting = Label(sidebar, "", 304, 44, 0, -153, 13, TextAnchor.MiddleCenter);
        waiting.supportRichText = false;
        readyWarning = Label(sidebar, "", 304, 25, 0, -188, 13, TextAnchor.MiddleCenter);
        readyWarning.color = FormBrowser.Gold;
        ready = FormBrowser.PrimaryButton(sidebar, font, "准备开战", new(288, 36), new(0, -218), ToggleReady);
        ready.navigation = team.navigation = new Navigation { mode = Navigation.Mode.None };
        portal.gameObject.SetActive(false);
        header.gameObject.SetActive(false);
        sidebar.gameObject.SetActive(false);
        lobbyNotice.gameObject.SetActive(false);
    }

    private static void Stretch(RectTransform r)
    {
        r.anchorMin = Vector2.zero;
        r.anchorMax = Vector2.one;
        r.offsetMin = r.offsetMax = Vector2.zero;
    }

    private Text Label(Transform parent, string value, int w, int h, int x, int y, int pixels,
        TextAnchor anchor = TextAnchor.MiddleLeft) => FormBrowser.Label(parent, font, value, new(w, h), new(x, y), pixels, anchor);

    private static RectTransform Row(ScrollRect scroll, string name, int width, int height)
    {
        var row = FormBrowser.PanelBox(name, scroll.content, new(width, height), Vector2.zero, FormBrowser.Surface, null);
        row.anchorMin = row.anchorMax = row.pivot = new Vector2(.5f, 1);
        return row;
    }

    // Children of rows are laid out in coordinates relative to the top edge.
    private static void PositionRow(RectTransform row, float top, float height)
    {
        row.sizeDelta = new Vector2(row.sizeDelta.x, height);
        row.anchoredPosition = new Vector2(0, -top);
        for (int i = 0; i < row.childCount; i++)
        {
            var child = (RectTransform)row.GetChild(i);
            child.anchorMin = child.anchorMax = new Vector2(.5f, 1);
        }
    }

    private FormAtlas StarterArt(FormCombat starter)
    {
        if (starterArt.TryGetValue(starter.role, out var atlas)) return atlas;
        foxArt ??= new FormAtlas("基础小狐狸", Resources.Load<TextAsset>("DefaultForms/Fox").bytes);
        return starterArt[starter.role] = TdBattleView.CreateStarterArt(starter, foxArt);
    }

    private void Remove(int index)
    {
        if (!CanEdit || pendingDeletion >= 0 || shownMatch != match.Round.MatchId ||
            !match.DeckEntry(match.LocalPlayer.TdSlot, index).HasValue) return;
        pendingDeletion = index;
        deleteDeadline = Time.unscaledTimeAsDouble + 2.5;
        match.LocalPlayer.TdRemoveCardRpc(shownMatch, (byte)index);
    }

    internal void CardRemoved(TdDeckCardEntry removed)
    {
        if (removed.MatchId != shownMatch || removed.Slot != match.LocalPlayer?.TdSlot || removed.DeckIndex != pendingDeletion) return;
        deletionConfirmed = true;
        nextPaint = 0;
    }

    internal void ResetDeletion()
    {
        pendingDeletion = -1;
        deletionConfirmed = false;
        nextPaint = 0;
    }

    private void ToggleReady()
    {
        var me = match.LocalPlayer;
        if (me.InTdDesign && !GameAudio.SettingsOpen && me.ArenaTime < match.Round.Until) me.SetTdDesignReadyRpc(!me.TdDesignReady);
    }

    internal void Tick()
    {
        var me = match.LocalPlayer;
        var round = match.Round;
        DrawPortal(me, round);
        bool showNotice = !me.InTdMatch && round.NoticeUntil > me.ArenaTime && round.Notice.Length > 0;
        lobbyNotice.gameObject.SetActive(showNotice);
        if (showNotice) lobbyNotice.text = round.Notice.ToString();
        bool visible = me.InTdDesign && !GameAudio.SettingsOpen;
        sidebar.gameObject.SetActive(visible);
        header.gameObject.SetActive(visible);
        if (!visible) return;
        if (shownMatch != round.MatchId)
        {
            shownMatch = round.MatchId;
            pendingDeletion = -1;
            nextPaint = 0;
            shelf.verticalNormalizedPosition = 1;
        }
        if (Time.unscaledTimeAsDouble < nextPaint) return;
        nextPaint = Time.unscaledTimeAsDouble + .08;
        float scale = Mathf.Min(DesignScale, root.rect.height / 620f, root.rect.width / 660f);
        sidebar.localScale = header.localScale = Vector3.one * scale;
        heading.text = TdMatchManager.ModeName(round.Mode);
        int seconds = Mathf.Clamp(Mathf.CeilToInt((float)(round.Until - me.ArenaTime)), 0, TdMatchManager.DesignSeconds);
        timer.text = $"{seconds / 60:00}:{seconds % 60:00}";
        status.text = me.TdGenStatus;
        if (deletionConfirmed || me.TdDesignReady || Time.unscaledTimeAsDouble >= deleteDeadline) pendingDeletion = -1;
        deletionConfirmed = false;
        DrawCards(me);
        DrawWaiting(round);
        readyWarning.text = !me.TdDesignReady && me.TdPending > 0 ? $"有 {me.TdPending} 张尚未入库，点准备将放弃这些卡"
            : string.Empty;
        ready.GetComponentInChildren<Text>().text = me.TdDesignReady ? "取消准备" : "准备开战";
        ready.interactable = me.ArenaTime < round.Until;
    }

    private void DrawPortal(NetworkFox me, TdMatchRound r)
    {
        bool near = !match.HasActiveRound && !me.InMatchArena && !me.IsInChallenge
            && !me.FormPanelOpen && !GameAudio.SettingsOpen &&
            ((Vector2)me.transform.position - CapitalLayout.TdPortal).sqrMagnitude <= 25 && Camera.main != null;
        portal.gameObject.SetActive(near);
        if (!near) return;
        var screen = Camera.main.WorldToScreenPoint(CapitalLayout.TdPortal);
        RectTransformUtility.ScreenPointToLocalPointInRectangle(root, screen,
            canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera, out var p);
        bool showTeam = me.IsHost && r.Total == 4;
        team.gameObject.SetActive(showTeam);
        portal.sizeDelta = new(392, showTeam ? 94 : 62);
        float scale = Mathf.Min(PortalScale, root.rect.width / 416f, root.rect.height / 160f);
        portal.localScale = Vector3.one * scale;
        Vector2 inset = portal.sizeDelta * (.5f * scale) + Vector2.one * 8f;
        portal.anchoredPosition = new Vector2(
            Mathf.Clamp(p.x, root.rect.xMin + inset.x, root.rect.xMax - inset.x),
            Mathf.Clamp(p.y + 102f * scale, root.rect.yMin + inset.y, root.rect.yMax - inset.y));
        portalText.rectTransform.anchoredPosition = new(0, showTeam ? 15 : 0);
        string note = r.Phase == TdMatchPhase.Countdown ? $"即将开始 · {Math.Max(0, Math.Ceiling(r.Until - me.ArenaTime))} 秒"
            : r.Notice.Length == 0 ? "集合进入设计室" : r.Notice.ToString();
        string ai = r.AiCount == 0 ? "" : $"（含 {r.AiCount} AI）";
        portalText.text = r.Total > 4 ? "塔防模式最多支持 4 人" :
            $"塔防 · {TdMatchManager.ModeName(r.Mode)}{ai}\n集合 {r.Ready}/{r.Total-r.AiCount}   {note}";
        if (showTeam) team.GetComponentInChildren<Text>().text = r.FourPlayerTeamMode ? "4人 · 2v2 组队" : "4人 · 混战";
    }

    private void DrawCards(NetworkFox me)
    {
        int count = 0;
        foreach (var e in match.Carrier.TdMatchCards)
        {
            if (e.MatchId != shownMatch || e.Slot != me.TdSlot || e.DeckIndex >= cards.Length) continue;
            int i = e.DeckIndex;
            count++;
            artBadges[i].gameObject.SetActive(e.Painting);
            var starter = match.StarterForm(e.CardId.ToString());
            var atlas = starter != null ? StarterArt(starter) : match.DeckAtlas(e.Slot, i);
            remove[i].gameObject.SetActive(true);
            remove[i].interactable = CanEdit && pendingDeletion < 0;
            var form = starter ?? atlas?.Combat;
            pictures[i].color = Color.white;
            pictures[i].sprite = atlas?.Frame(0, false, 0);
            pictures[i].enabled = atlas != null;
            costs[i].text = $"{e.Cost} 费";
            titles[i].text = e.Name.ToString() + " · " + Role(e.Role.ToString());
            if (form == null) details[i].text = "同步图集中…";
            else
            {
                var c = form.tdCard;
                var u = c.ultimate;
                details[i].text = $"生命 {form.health:0.#} · 移速 {form.move:0.##}\n普攻 {c.basicAttack.name} · 伤害 {c.basicAttack.damage:0.#} · 射程 {c.attackRange:0.#}\n大招 {u.name} · {Recovery(u.spRecovery)} · {(u.ultimateType == "instant" ? "瞬发" : $"持续 {u.duration:0.#} 秒")} · {u.spCost:0.##} SP";
            }
        }
        total.text = $"我的本局卡库 ({count}/{NetworkFox.TdDeckLimit})";
        foreach (var p in match.Carrier.TdCardPreviews)
        {
            if (p.MatchId != shownMatch || p.Slot != me.TdSlot || count >= cards.Length) continue;
            int i = count++;
            remove[i].gameObject.SetActive(false);
            artBadges[i].gameObject.SetActive(false);
            pictures[i].sprite = null;
            pictures[i].color = new Color32(151, 140, 111, 255);
            pictures[i].enabled = true;
            costs[i].text = $"{p.Cost} 费";
            titles[i].text = $"绘制中… {p.Name} · {Role(p.Role.ToString())}";
            details[i].text = $"生命 {p.Health:0.#} · 普攻 {p.BasicName}（{(p.BasicRanged ? "远程" : "近战")}）{p.BasicDamage:0.#}\n"
                + $"大招 {p.UltimateName} · {(p.UltimateType.ToString() == "instant" ? "瞬发" : "持续")} · {Recovery(p.SpRecovery.ToString())} {p.SpCost:0.#} SP\n{p.Summary}";
        }
        empty.gameObject.SetActive(count == 0);
        for (int i = 0; i < cards.Length; i++) cards[i].gameObject.SetActive(i < count);
        shelf.content.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, Mathf.Max(90, 122 * count + 3));
    }

    private void DrawWaiting(TdMatchRound round)
    {
        int jobs = 0, shown = 0;
        string drawing = "", unready = "";
        for (int slot = 0; slot < round.Total; slot++)
        {
            var player = match.PlayerAt(slot);
            if (player == null) continue;
            if (!player.TdDesignReady)
                unready += (unready.Length == 0 ? "" : "、") + player.ArenaDisplayName;
            jobs += player.TdPending;
            if (player.TdPending == 0 || shown == 2) continue;
            string card = "卡牌";
            foreach (var p in match.Carrier.TdCardPreviews)
                if (p.MatchId == round.MatchId && p.Slot == slot) { card = p.Name.ToString(); break; }
            string status = player.TdGenStatus;
            int ix = status.LastIndexOf(" · ", StringComparison.Ordinal);
            string eta = ix < 0 ? "等待蓝图" : status.Substring(ix + 3);
            drawing += (shown++ == 0 ? "" : "、") + $"{player.ArenaDisplayName} 绘制「{card}」（{eta}）";
        }
        waiting.text = jobs > 0 ? $"等待 {drawing}" + (jobs > shown ? $" 等 {jobs} 项" : "")
            : unready.Length > 0 ? $"等待 {unready} 点击准备开战" : "全员已准备，即将开战";
    }

    private static string Role(string role) => role switch { "vanguard" => "先锋", "guard" => "近卫", "sniper" => "狙击",
        "caster" => "术师", "defender" => "重装", "medic" => "医疗", "specialist" => "特种", _ => role };
    private static string Recovery(string mode) => mode switch { "offensive" => "攻回", "defensive" => "受击回", _ => "自动回复" };

    public void Dispose()
    {
        foreach (var atlas in starterArt.Values) atlas.Dispose();
        foxArt?.Dispose();
        UnityEngine.Object.Destroy(root.gameObject);
    }
}
