using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

internal sealed class TdBattleHud : IDisposable
{
    private readonly TdMatchManager match;
    private readonly TdBattleView view;
    private readonly Font font;
    private readonly RectTransform root, top, bottom, result, readyRow;
    private readonly RectTransform bonus, fleeRect;
    private const float PreferredScale = 1.4f;
    private readonly Text clock, elixir, spectator, hint, outcome, standing, countdown;
    private readonly Image[] drops = new Image[10], selectedMarks = new Image[4];
    private static readonly Color32 CardFace = new(32, 49, 64, 235), SelectedFace = new(75, 66, 46, 250);
    private readonly Button[] hand = new Button[4];
    private readonly Image[] art = new Image[4], cooldownBars = new Image[4];
    private readonly Text[] titles = new Text[4], costs = new Text[4], skills = new Text[4];
    private readonly Button back, prev, next, flee;
    private readonly Text fleeLabel;
    private float fleeConfirmUntil;
    private readonly Button[] capsules = new Button[3];
    private readonly List<TdUnitNetState> ready = new();
    private int selected = -1, selectedDeck = -1, page;
    private bool dragging;
    private float shownElixir, noticeUntil;
    private string notice;
    private TdBattleFrame last;
    private TdBattleFrame resultFrame;
    private byte resultWinner;
    private int remainingSeconds = -1;
    private bool awaitingFocusedTick = !Application.isFocused;
    private int firstFocusedFrame = -1;

    internal TdBattleHud(TdMatchManager match, TdBattleView view, Canvas canvas)
    {
        this.match = match;
        this.view = view;
        font =
            canvas.GetComponent<HudLanguage>()?.ChineseFont ?? Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        root = FormBrowser.Rect("塔防战斗 HUD", canvas.transform, Vector2.zero, Vector2.zero);
        root.anchorMin = Vector2.zero;
        root.anchorMax = Vector2.one;
        root.offsetMin = root.offsetMax = Vector2.zero;
        top = FormBrowser.Rect("战斗时间", root, new(160, 74), new(0, -8));
        top.anchorMin = top.anchorMax = top.pivot = new Vector2(.5f, 1);
        clock = Label(top, $"{(int)TdSimulation.BattleDurationSeconds / 60}:00", 144, 45, 0, 14, 33);
        clock.fontStyle = FontStyle.Bold;
        MoonlightHudStyle.ShadowText(clock);
        bonus = Framed(top, "双倍圣水", 112, 23, 0, -19, new Color32(65, 44, 88, 220), 11);
        Label(bonus, "2× 双倍圣水", 108, 22, 0, 0, 13).color = new Color32(247, 218, 169, 255);
        bonus.gameObject.SetActive(false);
        bottom = Framed(root, "指挥台", 716, 100, 0, 5, new Color32(15, 25, 38, 214), 13);
        bottom.GetComponent<Image>().raycastTarget = true;
        bottom.anchorMin = bottom.anchorMax = bottom.pivot = new Vector2(.5f, 0);
        elixir = Label(bottom, "圣水", 100, 21, -298, 36, 14);
        for (int i = 0; i < 10; i++)
        {
            var part = FormBrowser.PanelBox("圣水刻度", bottom, new(53, 9), new(-211 + 57 * i, 36), MoonlightHudStyle.Key, null);
            drops[i] = Meter(part, new Color32(167, 142, 247, 255));
        }
        for (int i = 0; i < 4; i++)
        {
            int index = i;
            var btn = FormBrowser.Button(bottom, font, "手牌 " + (i + 1), new(168, 65), new((i - 1.5f) * 175, -9),
                                         () => SelectHand(index), label: false, color: CardFace);
            MoonlightHudStyle.Frame(btn.image, 7, CardFace, highlightTop: true);
            hand[i] = btn;
            BindDrag(btn, index);
            art[i] = FormBrowser.Rect("卡面", btn.transform, new(49, 49), new(-54, 2)).gameObject.AddComponent<Image>();
            art[i].preserveAspect = true;
            art[i].raycastTarget = false;
            titles[i] = Label(btn.transform, "", 109, 24, 25, 15, 15);
            skills[i] = Label(btn.transform, "", 108, 23, 25, -11, 12);
            var badge = Framed(btn.transform, "费用", 35, 20, -61, -20, MoonlightHudStyle.Gold, 6);
            costs[i] = Label(badge, "", 34, 21, 0, 0, 12);
            costs[i].color = FormBrowser.GoldInk;
            costs[i].fontStyle = FontStyle.Bold;
            selectedMarks[i] = FormBrowser.BoxLine("选择高亮", btn.transform, new(144, 2), new(0, 30), MoonlightHudStyle.Gold);
            selectedMarks[i].enabled = false;
            var cd = FormBrowser.PanelBox("重部署冷却", btn.transform, new(149, 3), new(0, -28), MoonlightHudStyle.Key, null);
            cooldownBars[i] = Meter(cd, FormBrowser.Gold);
        }
        readyRow = FormBrowser.Rect("就绪大招", bottom, new(716, 34), new(0, 74));
        prev = FormBrowser.Button(readyRow, font, "‹", new(28, 30), new(-341, 0), () => { if (InputAllowed) page = Math.Max(0, page - 1); });
        next = FormBrowser.Button(readyRow, font, "›", new(28, 30), new(341, 0), () => { if (InputAllowed) page++; });
        for (int i = 0; i < capsules.Length; i++)
        {
            int index = i;
            capsules[i] = FormBrowser.Button(readyRow, font, "就绪", new(207, 32), new((i - 1) * 215, 0),
                                             () => ReleaseAt(page * capsules.Length + index), color: FormBrowser.Gold,
                                             textColor: FormBrowser.GoldInk, fontSize: 13);
        }
        spectator = Label(root, "你已被淘汰 · 观战中", 340, 42, 0, 36, 20);
        spectator.rectTransform.anchorMin = spectator.rectTransform.anchorMax = new Vector2(.5f, 0);
        hint = Label(root, "", 700, 36, 0, 122, 16);
        hint.rectTransform.anchorMin = hint.rectTransform.anchorMax = new Vector2(.5f, 0);
        hint.color = TdBattleView.Gold;
        result = Panel(root, "战斗结算", 500, 364, 0, 0);
        result.GetComponent<Image>().raycastTarget = true;
        outcome = Label(result, "", 440, 50, 0, 146, 32);
        outcome.color = TdBattleView.Gold;
        standing = Label(result, "", 460, 204, 0, 15, 17);
        countdown = Label(result, "", 340, 26, 0, -109, 15);
        back = FormBrowser.PrimaryButton(result, font, "返回主城", new(180, 38), new(0, -150),
                                         () =>
                                         {
                                             if (InputAllowed)
                                                 match.Carrier.RequestTdReturnLobbyRpc();
                                         });
        flee = FormBrowser.Button(root, font, "逃跑", new(84, 30), new(-52, -24), OnFleeClick,
                                  color: new Color32(138, 52, 48, 235), fontSize: 14);
        fleeRect = (RectTransform)flee.transform;
        fleeRect.anchorMin = fleeRect.anchorMax = fleeRect.pivot = new Vector2(1, 1);
        fleeRect.anchoredPosition = new Vector2(-10, -9);
        fleeLabel = flee.GetComponentInChildren<Text>();
        result.gameObject.SetActive(false);
        Application.focusChanged += OnFocusChanged;
    }

    private static RectTransform Framed(Transform parent, string name, float w, float h, float x, float y, Color32 fill, float cut)
    {
        var rect = FormBrowser.PanelBox(name, parent, new(w, h), new(x, y), fill, null);
        MoonlightHudStyle.Frame(rect.GetComponent<Image>(), cut, fill, highlightTop: true);
        return rect;
    }

    private RectTransform Panel(Transform p, string name, float w, float h, float x,
                                float y) => FormBrowser.PanelBox(name, p, new(w, h), new(x, y), FormBrowser.Sheet,
                                                                 FormBrowser.Edge);

    private Text Label(Transform parent, string text, float w, float h, float x, float y,
                       int size) => FormBrowser.Label(parent, font, text, new(w, h), new(x, y), size,
                                                      TextAnchor.MiddleCenter);

    private static Image Meter(RectTransform parent, Color color)
    {
        var image = FormBrowser.BoxLine("填充", parent, parent.sizeDelta, Vector2.zero, color);
        image.rectTransform.anchorMin = image.rectTransform.anchorMax = image.rectTransform.pivot = new Vector2(0, .5f);
        return image;
    }

    private static void Amount(Image image,
                               float value) => image.rectTransform.localScale = new Vector3(Mathf.Clamp01(value), 1, 1);

    private void OnFleeClick()
    {
        if (!InputAllowed || match.LocalPlayer == null || match.Round.Phase != TdMatchPhase.Battle || last == null) return;
        int slot = match.LocalPlayer.TdSlot;
        if (slot < 0 || slot >= last.Players.Length) return;
        bool alive = last.Players[slot].BaseHealth > 0;
        if (alive && Time.unscaledTime >= fleeConfirmUntil)
        {
            fleeConfirmUntil = Time.unscaledTime + 3f;
            Notice("再次点击确认逃跑（基地将被摧毁）");
            return;
        }
        fleeConfirmUntil = 0;
        match.LocalPlayer.TdFleeRpc(match.Round.MatchId);
    }

    internal void Notice(string text)
    {
        notice = text;
        noticeUntil = Time.unscaledTime + 2;
    }

    // UGUI may submit the selected button in Update, before this HUD's LateUpdate tick.
    private void OnFocusChanged(bool focused) => awaitingFocusedTick = true;
    private bool InputAllowed => Application.isFocused && !awaitingFocusedTick &&
                                 Time.frameCount != firstFocusedFrame && !GameAudio.SettingsOpen;
    private bool CanAct => InputAllowed && match.Round.Phase == TdMatchPhase.Battle && last != null &&
                           match.LocalPlayer.TdSlot >= 0 && last.Players[match.LocalPlayer.TdSlot].BaseHealth > 0;

    private void SelectHand(int index)
    {
        if (!CanAct || !hand[index].interactable)
            return;
        if (selected == index)
        {
            selected = -1;
            return;
        }
        selected = index;
        selectedDeck = last.Players[match.LocalPlayer.TdSlot].Hand(index);
    }

    private void BindDrag(Button button, int index)
    {
        int pressedDeck = -1;
        var trigger = button.gameObject.AddComponent<EventTrigger>();
        void Listen(EventTriggerType type, UnityEngine.Events.UnityAction<BaseEventData> callback)
        {
            var entry = new EventTrigger.Entry { eventID = type };
            entry.callback.AddListener(callback);
            trigger.triggers.Add(entry);
        }
        Listen(EventTriggerType.PointerDown, data =>
        {
            pressedDeck = ((PointerEventData)data).button == PointerEventData.InputButton.Left && CanAct && button.interactable
                ? last.Players[match.LocalPlayer.TdSlot].Hand(index) : -1;
        });
        Listen(EventTriggerType.BeginDrag, data =>
        {
            var pointer = (PointerEventData)data;
            pointer.eligibleForClick = false;
            if (pressedDeck < 0 || !CanAct || !button.interactable ||
                last.Players[match.LocalPlayer.TdSlot].Hand(index) != pressedDeck) return;
            dragging = true;
            selected = index;
            selectedDeck = pressedDeck;
        });
        Listen(EventTriggerType.EndDrag, data =>
        {
            if (!dragging) return;
            dragging = false;
            var pointer = (PointerEventData)data;
            if (CanAct && selected == index && selectedDeck == pressedDeck && button.interactable &&
                pointer.pointerCurrentRaycast.gameObject == null && view.Ground(pointer.position, out var position) &&
                view.Preview(true, position, match.Card(match.LocalPlayer.TdSlot, pressedDeck).attackRange))
                match.LocalPlayer.TdDeployCardRpc(match.Round.MatchId, (byte)index, (byte)pressedDeck, position);
            selected = -1;
        });
    }

    private void ReleaseAt(int index)
    {
        if (CanAct && (uint)index < ready.Count)
            match.LocalPlayer.TdTriggerUltimateRpc(match.Round.MatchId, ready[index].Id);
    }

    internal void Tick(TdBattleFrame frame)
    {
        if (awaitingFocusedTick && Application.isFocused)
        {
            firstFocusedFrame = Time.frameCount;
            awaitingFocusedTick = false;
        }
        float scale = Mathf.Min(PreferredScale, root.rect.width / 746f, root.rect.height / 540f);
        top.localScale = bottom.localScale = result.localScale = Vector3.one * scale;
        fleeRect.localScale = hint.rectTransform.localScale = spectator.rectTransform.localScale = Vector3.one * scale;
        // The notice must sit above the scaled ultimate buttons.
        hint.rectTransform.anchoredPosition = new Vector2(0, 5f + 165f * scale);
        spectator.rectTransform.anchoredPosition = new Vector2(0, 36f * scale);
        bool over = match.Round.Phase == TdMatchPhase.Results;
        result.gameObject.SetActive(over && frame != null);
        if (frame == null)
        {
            bottom.gameObject.SetActive(false);
            spectator.gameObject.SetActive(false);
            flee.gameObject.SetActive(false);
            return;
        }
        int slot = match.LocalPlayer.TdSlot;
        var me = frame.Players[slot];
        bool changed = last != frame;
        if (last == null) shownElixir = me.Elixir;
        last = frame;
        bool alive = me.BaseHealth > 0;
        bottom.gameObject.SetActive(alive && !over);
        spectator.gameObject.SetActive(!alive && !over);
        flee.gameObject.SetActive(!over);
        if (!over)
        {
            if (fleeConfirmUntil > 0 && Time.unscaledTime >= fleeConfirmUntil) fleeConfirmUntil = 0;
            fleeLabel.text = !alive ? "回主城" : fleeConfirmUntil > 0 ? "确定逃跑?" : "逃跑";
        }
        if (changed)
        {
            int sec = (int)Math.Ceiling(Math.Max(0, TdSimulation.BattleDurationSeconds - frame.Time));
            clock.text = $"{sec/60}:{sec%60:00}";
            bonus.gameObject.SetActive(frame.Time >= TdSimulation.DoubleElixirAt);
            clock.color = sec <= 60 ? new Color32(255, 159, 101, 255) : MoonlightHudStyle.Ink;
            DrawHand(me);
            ready.Clear();
            foreach (var row in frame.Units)
                if (row.Slot == slot && row.UltState == TdUltState.Ready)
                    ready.Add(row);
        }
        DrawReady();
        shownElixir = Mathf.MoveTowards(shownElixir, me.Elixir, Time.unscaledDeltaTime * 18);
        elixir.text = $"圣水  {me.Elixir:0.0} / 10";
        for (int i = 0; i < 10; i++)
            Amount(drops[i], shownElixir - i);
        if (over)
        {
            var round = match.Round;
            if (resultFrame != frame || resultWinner != round.WinnerTeam)
            {
                resultFrame = frame;
                resultWinner = round.WinnerTeam;
                outcome.text = resultWinner == 0 ? "平局" : resultWinner == me.Team ? "胜利！" : "失败";
                var winners = new List<string>();
                var lines = new List<string>();
                foreach (var p in frame.Players)
                {
                    string name = match.SeatName(p.Slot);
                    if (p.Team == resultWinner) winners.Add(name);
                    lines.Add($"{name}  ·  {p.BaseHealth:0} / {frame.BaseMaxHealth:0}");
                }
                standing.text = (winners.Count == 0 ? "" : "胜方  " + string.Join("、", winners) + "\n\n") + string.Join("\n", lines);
            }
            int seconds = Mathf.Clamp((int)Math.Ceiling(round.Until - match.Carrier.ArenaTime), 0,
                                      TdMatchManager.ResultSeconds);
            if (remainingSeconds != seconds)
            {
                remainingSeconds = seconds;
                countdown.text = $"{seconds} 秒后自动返回主城";
            }
            back.gameObject.SetActive(match.LocalPlayer.IsHost);
        }
        HandleInput();
    }

    private void DrawHand(TdPlayerNetState me)
    {
        for (int i = 0; i < 4; i++)
        {
            bool exists = i < me.HandCount;
            var btn = hand[i];
            btn.gameObject.SetActive(exists);
            if (!exists)
                continue;
            int deck = me.Hand(i);
            var entry = match.DeckEntry(me.Slot, deck);
            var c = match.Card(me.Slot, deck);
            string name = entry?.Name.ToString() ?? c.name;
            int cost = entry?.Cost ?? c.cost;
            string recovery = entry?.SpRecovery.ToString() ?? c.ultimate.spRecovery;
            string ultimateType = entry?.UltimateType.ToString() ?? c.ultimate.ultimateType;
            art[i].sprite = view.CardArt(me.Slot, deck).Frame(0, false, 0);
            btn.interactable = me.Elixir >= cost && me.Cooldown(i) <= .00001f;
            if (selected == i && (!btn.interactable || selectedDeck != deck))
                selected = -1;
            art[i].color = btn.interactable ? Color.white : Color.gray;
            costs[i].text = cost + " 费";
            titles[i].text = $"[{i+1}] {name}";
            string sp = recovery switch { "auto" => "自回", "offensive" => "攻回",
                                                       _ => "受击" };
            skills[i].text = me.Cooldown(i) > .00001f
                                 ? $"{me.Cooldown(i):0.0}s"
                                 : sp + " · " + (ultimateType == "instant" ? "瞬发" : "持续");
            Amount(cooldownBars[i], me.Cooldown(i) / 1.5f);
        }
    }

    private void DrawReady()
    {
        readyRow.gameObject.SetActive(false);
    }

    private void HandleInput()
    {
        if (!CanAct)
        {
            selected = -1;
            dragging = false;
            view.SetHoveredReady(0);
            view.Preview(false, default, 0);
            hint.text = "";
            return;
        }
        for (int i = 0; i < 4; i++)
            if (Input.GetKeyDown((KeyCode)((int)KeyCode.Alpha1 + i)) && hand[i].gameObject.activeSelf)
                SelectHand(i);
        if (Input.GetMouseButtonDown(1) || Input.GetKeyDown(KeyCode.Escape))
            selected = -1;
        for (int i = 0; i < 4; i++)
        {
            selectedMarks[i].enabled = selected == i;
            hand[i].image.color = selected == i ? SelectedFace : CardFace;
        }
        HandlePointer(Input.mousePosition, Input.GetMouseButtonDown(0));
    }

    private void HandlePointer(Vector2 mouse, bool pressed)
    {
        bool blocked = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
        uint id = 0;
        bool picked = !dragging && !blocked && view.TryPickOwnReadyUnit(mouse, out id);
        view.SetHoveredReady(picked ? id : 0);
        Vector2 point = default;
        bool targeting = selected >= 0 && !blocked && !picked && view.Ground(mouse, out point);
        bool valid = view.Preview(targeting, point,
                                  targeting ? match.Card(match.LocalPlayer.TdSlot, selectedDeck).attackRange : 0);
        string tip = "";
        if (picked)
        {
            foreach (var row in ready)
                if (row.Id == id)
                {
                    var u = match.Card(row.Slot, row.DeckIndex).ultimate;
                    tip = "点击人物释放大招：" + u.name + " · " + u.description;
                    break;
                }
        }
        else if (targeting)
            tip = valid ? "点击部署" : "无法在此部署";
        if (pressed && picked)
            match.LocalPlayer.TdTriggerUltimateRpc(match.Round.MatchId, id);
        else if (pressed && targeting)
        {
            if (valid)
            {
                match.LocalPlayer.TdDeployCardRpc(match.Round.MatchId, (byte)selected, (byte)selectedDeck, point);
                selected = -1;
            }
            else Notice("超出部署领地");
        }
        hint.text = picked || Time.unscaledTime >= noticeUntil ? tip : notice;
    }

    public void Dispose()
    {
        Application.focusChanged -= OnFocusChanged;
        if (root != null) Object.Destroy(root.gameObject);
    }
}
