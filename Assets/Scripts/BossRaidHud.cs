using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Runtime HUD for 1vN Boss Raid mode (split across BossRaidHud.*.cs):
/// - Main lifecycle, shared IMGUI styles, Top Raid Banner, Hero Blessing Panel, Boss Grimoire, Battle Report
/// - BossRaidHud.Switch.cs: Raid entrance and host rule configuration
/// - BossRaidHud.GodView.cs: God's-Eye camera, reticle, tactical bar, telegraphs, downed rescues, Hero pings
/// - BossRaidHud.Requests.cs: Fast JSON HTTP calls to local AIService (/v1/raid/*)
/// </summary>
internal sealed partial class BossRaidHud : MonoBehaviour
{
    private static BossRaidHud activeInstance;
    internal static Vector2 BossCameraPan { get; private set; }
    internal static float BossCameraZoom { get; private set; } = 0.96f;

    private sealed class ActiveTelegraph
    {
        public Vector2 Position;
        public Vector2 Direction;
        public float Radius;
        public float ExpiresAt;
        public float Duration;
        public bool IsMoving;
        public string Label;
    }

    private sealed class ActiveHeroPing
    {
        public Vector2 Position;
        public string Sender;
        public float ExpiresAt;
    }

    private MatchArena arena;
    private FoxRoom room;
    private Font chineseFont;
    private GUIStyle boxStyle, titleStyle, labelStyle, smallLabelStyle, buttonStyle, activeButtonStyle, readyButtonStyle;
    private GUIStyle centerRoundStyle, centerSubStyle, presetBtnStyle;
    private GUIStyle alertStyle, okStyle, inputStyle, pillOnStyle, pillOffStyle, dangerButtonStyle;
    private GUIStyle switchCardStyle, switchTitleRaidStyle;
    private GUIStyle floatingTagStyle, floatingShadowStyle;
    private Texture2D darkPanelTex, darkBadgeTex, roundCrestTex, buttonNormalTex, buttonHoverTex, buttonGoldTex, buttonGreenTex, buttonRedTex, pillOffTex;
    private Texture2D manaCrystalFullTex, manaCrystalEmptyTex, battleCrystalFullTex;
    private bool stylesReady;

    // Local ready state synced per round/phase
    private ArenaPhase lastObservedPhase;
    private byte lastObservedRound;
    private bool localReady;

    // Hero Blessing state
    private string heroPrompt = "";
    private bool heroUnlockMode = true;
    private bool heroBusy;
    private string heroFeedback = "";
    private bool heroFeedbackError;

    // Boss Grimoire state (unified single AI prompt bar + Incarnation + Curse target selection + Cancelable queue)
    private string bossSpellPrompt = "";
    private string bossIncarnationPrompt = "";
    private bool bossBusy;
    private string bossFeedback = "";
    private bool bossFeedbackError;
    private readonly List<BossQueuedItem> bossQueuedItems = new();
    private readonly HashSet<ulong> selectedCurseTargets = new();

    // P1-2, P1-5, P2-2, P2-6 runtime overlay data
    private readonly List<ActiveTelegraph> activeTelegraphs = new();
    private readonly List<RaidDownedMarker> downedMarkers = new();
    private readonly List<ActiveHeroPing> activeHeroPings = new();
    private byte reportWinner;
    private string reportHeadline = "";
    private readonly List<RaidReportEntry> reportEntries = new();

    private void Awake()
    {
        activeInstance = this;
        arena = GetComponent<MatchArena>();
        room = GetComponent<FoxRoom>();
    }

    private void OnDestroy()
    {
        if (activeInstance == this) activeInstance = null;
        DestroyGodViewVisuals();
        if (darkPanelTex != null) Destroy(darkPanelTex);
        if (darkBadgeTex != null) Destroy(darkBadgeTex);
        if (roundCrestTex != null) Destroy(roundCrestTex);
        if (buttonNormalTex != null) Destroy(buttonNormalTex);
        if (buttonHoverTex != null) Destroy(buttonHoverTex);
        if (buttonGoldTex != null) Destroy(buttonGoldTex);
        if (buttonGreenTex != null) Destroy(buttonGreenTex);
        if (buttonRedTex != null) Destroy(buttonRedTex);
        if (pillOffTex != null) Destroy(pillOffTex);
        if (manaCrystalFullTex != null) Destroy(manaCrystalFullTex);
        if (manaCrystalEmptyTex != null) Destroy(manaCrystalEmptyTex);
        if (battleCrystalFullTex != null) Destroy(battleCrystalFullTex);
        BossCameraPan = Vector2.zero;
        BossCameraZoom = 0.96f;
    }

    internal static void ReceiveBossFeedback(bool ok, string message)
    {
        if (activeInstance == null) return;
        activeInstance.bossFeedback = message ?? "";
        activeInstance.bossFeedbackError = !ok;
    }

    internal static void ReceiveHeroFeedback(bool ok, string message)
    {
        if (activeInstance == null) return;
        activeInstance.heroFeedback = message ?? "";
        activeInstance.heroFeedbackError = !ok;
    }

    internal static void ReceiveBossQueuedItems(BossQueuedItem[] items)
    {
        if (activeInstance == null) return;
        activeInstance.bossQueuedItems.Clear();
        if (items != null) activeInstance.bossQueuedItems.AddRange(items);
    }

    internal static void ReceiveTelegraph(RaidTelegraphMarker marker)
    {
        if (activeInstance == null) return;
        float dur = Mathf.Max(0.2f, marker.Duration);
        activeInstance.activeTelegraphs.Add(new ActiveTelegraph
        {
            Position = marker.Position,
            Direction = marker.Direction,
            Radius = Mathf.Max(0.6f, marker.Radius),
            Duration = dur,
            ExpiresAt = Time.unscaledTime + dur,
            IsMoving = marker.IsMoving,
            Label = marker.Label.ToString()
        });
    }

    internal static void ReceiveDownedMarkers(RaidDownedMarker[] markers)
    {
        if (activeInstance == null) return;
        activeInstance.downedMarkers.Clear();
        if (markers != null) activeInstance.downedMarkers.AddRange(markers);
    }

    internal static void ReceiveHeroPing(Vector2 worldPos, string senderName)
    {
        if (activeInstance == null) return;
        activeInstance.activeHeroPings.Add(new ActiveHeroPing
        {
            Position = worldPos,
            Sender = string.IsNullOrWhiteSpace(senderName) ? "队友" : senderName,
            ExpiresAt = Time.unscaledTime + 2.0f
        });
    }

    internal static void ReceiveRaidReport(byte winner, string headline, RaidReportEntry[] entries)
    {
        if (activeInstance == null) return;
        activeInstance.reportWinner = winner;
        activeInstance.reportHeadline = headline ?? "";
        activeInstance.reportEntries.Clear();
        if (entries != null) activeInstance.reportEntries.AddRange(entries);
    }

    private void Update()
    {
        if (arena != null)
        {
            ArenaRound r = arena.Round;
            if (r.Phase != lastObservedPhase || r.RaidRound != lastObservedRound)
            {
                lastObservedPhase = r.Phase;
                lastObservedRound = r.RaidRound;
                localReady = false;
                if (r.Phase == ArenaPhase.RaidPrep)
                {
                    bossFeedback = "";
                    bossFeedbackError = false;
                    heroFeedback = "";
                    heroFeedbackError = false;
                    bossQueuedItems.Clear();
                    selectedCurseTargets.Clear();
                    activeTelegraphs.Clear();
                    downedMarkers.Clear();
                    activeHeroPings.Clear();
                    bossOrderMinionMode = false;
                    if (r.RaidRound <= 1) reportEntries.Clear();
                }
                else if (r.Phase == ArenaPhase.Lobby)
                {
                    activeTelegraphs.Clear();
                    downedMarkers.Clear();
                    activeHeroPings.Clear();
                    bossOrderMinionMode = false;
                }
            }
        }

        NetworkFox local = LocalPlayer();
        UpdateRaidEntrance(local);
        if (local != null && arena != null && arena.Round.Phase == ArenaPhase.RaidPrep)
            localReady = local.IsRaidReadySynced;

        bool typing = local != null && (local.ChatInputActive || local.NicknameInputActive || local.FormPanelOpen || GameAudio.SettingsOpen);
        UpdateBossGodViewAndReticle(local, typing);
        UpdateHeroPingInput(local, typing);
        UpdateWorldOverlayLines();
    }

    private void EnsureStyles()
    {
        if (stylesReady) return;
        stylesReady = true;
        HudLanguage lang = FindAnyObjectByType<HudLanguage>();
        chineseFont = lang != null ? lang.ChineseFont : null;

        darkPanelTex = MakeSolidTex(new Color(0.08f, 0.09f, 0.14f, 0.93f));
        darkBadgeTex = MakeSolidTex(new Color(0.06f, 0.08f, 0.13f, 0.88f));
        roundCrestTex = MakeSolidTex(new Color(0.16f, 0.13f, 0.24f, 0.96f));
        buttonNormalTex = MakeSolidTex(new Color(0.18f, 0.22f, 0.32f, 0.96f));
        buttonHoverTex = MakeSolidTex(new Color(0.28f, 0.34f, 0.48f, 0.98f));
        buttonGoldTex = MakeSolidTex(new Color(0.72f, 0.52f, 0.16f, 0.98f));
        buttonGreenTex = MakeSolidTex(new Color(0.18f, 0.54f, 0.34f, 0.98f));
        buttonRedTex = MakeSolidTex(new Color(0.62f, 0.18f, 0.22f, 0.96f));
        pillOffTex = MakeSolidTex(new Color(0.16f, 0.18f, 0.24f, 0.92f));
        manaCrystalFullTex = BuildCrystalIconTexture(
            core: new Color32(148, 92, 255, 255),
            glow: new Color32(118, 226, 255, 255),
            shine: new Color32(246, 252, 255, 255),
            edge: new Color32(32, 22, 58, 255));
        manaCrystalEmptyTex = BuildCrystalIconTexture(
            core: new Color32(38, 42, 62, 185),
            glow: new Color32(58, 64, 92, 185),
            shine: new Color32(92, 100, 134, 185),
            edge: new Color32(18, 20, 32, 210));
        battleCrystalFullTex = BuildCrystalIconTexture(
            core: new Color32(238, 128, 34, 255),
            glow: new Color32(255, 214, 92, 255),
            shine: new Color32(255, 250, 224, 255),
            edge: new Color32(58, 28, 16, 255));

        boxStyle = new GUIStyle(GUI.skin.box) { font = chineseFont, fontSize = 14, padding = new RectOffset(12, 12, 10, 10) };
        boxStyle.normal.background = darkPanelTex;

        titleStyle = new GUIStyle(GUI.skin.label) { font = chineseFont, fontSize = 15, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft };
        titleStyle.normal.textColor = new Color(0.96f, 0.82f, 0.48f);

        labelStyle = new GUIStyle(GUI.skin.label) { font = chineseFont, fontSize = 13, wordWrap = true };
        labelStyle.normal.textColor = Color.white;

        smallLabelStyle = new GUIStyle(GUI.skin.label) { font = chineseFont, fontSize = 12, wordWrap = true };
        smallLabelStyle.normal.textColor = new Color(0.84f, 0.88f, 0.96f);

        buttonStyle = new GUIStyle(GUI.skin.button) { font = chineseFont, fontSize = 13, fontStyle = FontStyle.Bold };
        buttonStyle.normal.background = buttonNormalTex;
        buttonStyle.hover.background = buttonHoverTex;
        buttonStyle.active.background = buttonHoverTex;
        buttonStyle.normal.textColor = Color.white;
        buttonStyle.hover.textColor = new Color(1f, 0.94f, 0.72f);

        activeButtonStyle = new GUIStyle(buttonStyle);
        activeButtonStyle.normal.background = buttonGoldTex;
        activeButtonStyle.hover.background = buttonGoldTex;
        activeButtonStyle.normal.textColor = Color.white;

        readyButtonStyle = new GUIStyle(buttonStyle);
        readyButtonStyle.normal.background = buttonGreenTex;
        readyButtonStyle.hover.background = buttonGreenTex;
        readyButtonStyle.normal.textColor = Color.white;

        dangerButtonStyle = new GUIStyle(buttonStyle) { fontSize = 12, padding = new RectOffset(4, 4, 2, 2) };
        dangerButtonStyle.normal.background = buttonRedTex;
        dangerButtonStyle.hover.background = buttonRedTex;
        dangerButtonStyle.normal.textColor = Color.white;

        pillOnStyle = new GUIStyle(buttonStyle) { fontSize = 12, padding = new RectOffset(2, 2, 2, 2) };
        pillOnStyle.normal.background = buttonGoldTex;
        pillOnStyle.hover.background = buttonGoldTex;

        pillOffStyle = new GUIStyle(buttonStyle) { fontSize = 12, padding = new RectOffset(2, 2, 2, 2) };
        pillOffStyle.normal.background = pillOffTex;
        pillOffStyle.normal.textColor = new Color(0.68f, 0.72f, 0.80f);

        alertStyle = new GUIStyle(GUI.skin.label) { font = chineseFont, fontSize = 13, fontStyle = FontStyle.Bold, wordWrap = true };
        alertStyle.normal.textColor = new Color(1f, 0.36f, 0.34f);

        okStyle = new GUIStyle(GUI.skin.label) { font = chineseFont, fontSize = 13, fontStyle = FontStyle.Bold, wordWrap = true };
        okStyle.normal.textColor = new Color(0.54f, 0.96f, 0.68f);

        inputStyle = new GUIStyle(GUI.skin.textField) { font = chineseFont, fontSize = 13 };

        switchCardStyle = new GUIStyle(GUI.skin.box) { font = chineseFont, fontSize = 14, padding = new RectOffset(10, 10, 8, 8) };
        switchCardStyle.normal.background = darkPanelTex;



        switchTitleRaidStyle = new GUIStyle(GUI.skin.label) { font = chineseFont, fontSize = 14, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
        switchTitleRaidStyle.normal.textColor = new Color(1f, 0.48f, 0.44f);


        floatingTagStyle = new GUIStyle(GUI.skin.label) { font = chineseFont, fontSize = 14, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
        floatingShadowStyle = new GUIStyle(floatingTagStyle);
        floatingShadowStyle.normal.textColor = new Color(0f, 0f, 0f, 0.88f);

        centerRoundStyle = new GUIStyle(GUI.skin.label)
        {
            font = chineseFont,
            fontSize = 20,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleCenter
        };
        centerRoundStyle.normal.textColor = new Color(1f, 0.88f, 0.52f);

        centerSubStyle = new GUIStyle(GUI.skin.label)
        {
            font = chineseFont,
            fontSize = 13,
            alignment = TextAnchor.MiddleCenter
        };
        centerSubStyle.normal.textColor = new Color(0.90f, 0.93f, 0.99f);

        presetBtnStyle = new GUIStyle(buttonStyle)
        {
            fontSize = 12,
            padding = new RectOffset(6, 6, 3, 3)
        };
    }

    private static Texture2D BuildCrystalIconTexture(Color32 core, Color32 glow, Color32 shine, Color32 edge)
    {
        string[] mask =
        {
            "......00......",
            ".....0330.....",
            "....032230....",
            "...03221130...",
            "..0322111130..",
            ".032211111130.",
            ".032111111230.",
            "03221111112230",
            "03211111111230",
            ".031111111130.",
            ".031111111230.",
            "..0311111230..",
            "...03111230...",
            "....031230....",
            ".....0330.....",
            "......00......"
        };
        int h = mask.Length, w = mask[0].Length;
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
        {
            filterMode = FilterMode.Point,
            wrapMode = TextureWrapMode.Clamp
        };
        var px = new Color32[w * h];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            px[(h - 1 - y) * w + x] = mask[y][x] switch
            {
                '0' => edge,
                '1' => core,
                '2' => glow,
                '3' => shine,
                _ => default
            };
        }
        tex.SetPixels32(px);
        tex.Apply(false, true);
        return tex;
    }

    private void DrawManaCrystalStrip(Rect area, byte current, byte max, bool battleCrystals = false, bool rightAlign = false)
    {
        int cap = Mathf.Clamp((int)max, 1, 20);
        int cur = Mathf.Clamp((int)current, 0, cap);
        float iconW = cap > 14 ? 13f : 16f;
        float iconH = cap > 14 ? 15f : 18f;
        float gap = cap > 14 ? 2f : 3f;
        string numText = $"{cur}/{cap}";
        float labelW = 44f;
        float totalW = cap * (iconW + gap) + labelW;
        float startX = rightAlign ? Mathf.Max(area.x, area.xMax - totalW) : area.x;
        float centerY = area.y + (area.height - iconH) * 0.5f;

        Texture2D fullTex = battleCrystals ? battleCrystalFullTex : manaCrystalFullTex;
        float pulse = 0.88f + 0.12f * Mathf.Sin(Time.unscaledTime * 4.5f);
        Color prev = GUI.color;
        for (int i = 0; i < cap; i++)
        {
            bool filled = i < cur;
            GUI.color = filled ? new Color(1f, 1f, 1f, pulse) : new Color(1f, 1f, 1f, 0.85f);
            GUI.DrawTexture(new Rect(startX + i * (iconW + gap), centerY, iconW, iconH),
                filled ? fullTex : manaCrystalEmptyTex, ScaleMode.StretchToFill, true);
        }
        GUI.color = prev;
        GUI.Label(new Rect(startX + cap * (iconW + gap) + 4f, area.y, labelW, area.height), numText, titleStyle);
    }

    private static Texture2D MakeSolidTex(Color color)
    {
        var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        Color[] px = { color, color, color, color };
        tex.SetPixels(px);
        tex.Apply(false, true);
        return tex;
    }

    private NetworkFox LocalPlayer()
        => NetworkManager.Singleton?.LocalClient?.PlayerObject?.GetComponent<NetworkFox>();

    private void OnGUI()
    {
        if (arena == null) return;
        EnsureStyles();

        NetworkFox local = LocalPlayer();

        if (local == null) return;
        ArenaRound round = arena.Round;
        if (local.InMatchArena && (round.GameMode != ArenaGameMode.BossRaid || round.Phase is ArenaPhase.Lobby or ArenaPhase.Countdown))
            return;

        // Entrance, preparation controls and the top banner use the same design units in every phase.
        float scale = Mathf.Min(Mathf.Max(1, Screen.width) / 1280f, Mathf.Max(1, Screen.height) / 720f);
        Vector2 view = new(Screen.width / scale, Screen.height / scale);
        Matrix4x4 previous = GUI.matrix;
        try
        {
            GUI.matrix = previous * Matrix4x4.Scale(new Vector3(scale, scale, 1f));
            if (!local.InMatchArena) { DrawRaidEntrance(local, view, scale); return; }
            DrawRaidBanner(round, view.x);
            if (round.Phase == ArenaPhase.RaidPrep)
            {
                if (arena.IsBossPlayer(local)) DrawBossGrimoire(round, local, view);
                else if (local.ArenaTeam == 1 && local.ArenaAlive) DrawHeroBlessingPanel(round, local, view);
                return;
            }
        }
        finally { GUI.matrix = previous; }
        if (round.Phase == ArenaPhase.Playing)
        {
            DrawWorldOverlayLabels();
            if (arena.IsBossPlayer(local))
            {
                DrawBossTacticalBar(round, local);
                DrawBossCursorHint();
            }
        }
        else if (round.Phase == ArenaPhase.Results)
        {
            DrawRaidBattleReport();
        }
    }

    private void DrawRaidBanner(ArenaRound round, float viewWidth)
    {
        byte maxR = round.RaidMaxRounds > 0 ? round.RaidMaxRounds : MatchArena.DefaultRaidMaxRounds;
        double now = arena.ArenaClock;

        float bannerW = Mathf.Min(920f, viewWidth - 32f);
        Rect top = new(viewWidth * .5f - bannerW * .5f, 10f, bannerW, 70f);
        GUI.Box(top, GUIContent.none, boxStyle);

        // Exact horizontal screen-centered Round Crest ("1 / 6")
        const float crestW = 164f;
        Rect crest = new(top.center.x - crestW * .5f, top.y + 5f, crestW, 32f);
        GUI.DrawTexture(crest, roundCrestTex);
        GUI.Label(crest, $"第 {round.RaidRound} / {maxR} 轮", centerRoundStyle);

        // Left wing: Phase, Countdown & Ready / Combat counts
        Rect leftRect = new(top.x + 14f, top.y + 7f, crest.x - top.x - 22f, 28f);
        // Right wing: Visual Mana Crystal Strip
        Rect rightRect = new(crest.xMax + 10f, top.y + 7f, top.xMax - crest.xMax - 24f, 28f);

        if (round.Phase == ArenaPhase.RaidPrep)
        {
            string timerStr = round.Until > 0d
                ? $"剩余 {Mathf.CeilToInt((float)Math.Max(0d, round.Until - now))} 秒"
                : "不限时";
            string blessTag = round.BlessingRound ? " · 魔女赐福" : "";
            GUI.Label(leftRect, $"战备期{blessTag}（{timerStr} · 就绪 {round.RaidReadyCount}/{round.RaidExpectedReadyCount}）", titleStyle);
            DrawManaCrystalStrip(rightRect, round.BossMana, round.BossManaMax, battleCrystals: false, rightAlign: true);
        }
        else if (round.Phase == ArenaPhase.Playing)
        {
            string extra = round.BossIncarnated ? "【魔王真身】" : $"法术:{round.RaidPendingSpells}";
            GUI.Label(leftRect, $"交战期 · 勇者 {round.Blue}/{round.HeroCount} · 敌人 {round.Orange} · {extra}", titleStyle);
            DrawManaCrystalStrip(rightRect, round.BossBattleMana, round.BossBattleManaMax, battleCrystals: true, rightAlign: true);
        }
        else
        {
            GUI.Label(leftRect, "魔王讨伐 · 对局结算", titleStyle);
        }

        string ann = round.RaidAnnouncement.ToString();
        if (string.IsNullOrEmpty(ann) && round.Phase == ArenaPhase.Playing)
            ann = round.BossIncarnated ? "击杀魔王真身即可胜利！按 G 键可向队友打点标记。" : "全歼敌人并撑过法术即可进入下一轮（按 G 键向队友打点标记）。";
        if (!string.IsNullOrEmpty(ann))
        {
            GUIStyle annStyle = round.BossMeditating ? alertStyle : centerSubStyle;
            GUI.Label(new Rect(top.x + 16f, top.y + 41f, top.width - 32f, 24f), ann, annStyle);
        }
    }

    // --- Hero Blessing & Team Coordination Panel (P0-3 / P2-2 / P2-3) ---

    private void DrawHeroBlessingPanel(ArenaRound round, NetworkFox local, Vector2 view)
    {
        var (limit, bindings, allowPassive, tierIndex) = MatchArena.HeroTierForRound(round.RaidRound, round.RaidBlessingMask);
        bool showReward = round.RewardSelectionActive && !local.IsRaidRewardPickedSynced;

        var allies = new List<NetworkFox>();
        foreach (NetworkFox p in arena.Players)
            if (p != null && p.IsSpawned && p.InMatchArena && p.ArenaTeam == 1)
                allies.Add(p);

        float panelW = 580f;
        float rewardH = showReward ? 54f : 0f;
        float teamH = Math.Min(4, allies.Count) * 18f + 22f;
        float panelH = (round.BlessingRound ? 310f : 138f) + rewardH + teamH;
        Rect rect = new(view.x * .5f - panelW * .5f, view.y - panelH - 16f, panelW, panelH);
        GUI.Box(rect, GUIContent.none, boxStyle);
        GUILayout.BeginArea(new Rect(rect.x + 12f, rect.y + 10f, rect.width - 24f, rect.height - 20f));

        // P2-3: Between-round reward 3-pick
        if (showReward)
        {
            GUILayout.Label("战备补给（3 选 1，免费领取）：", titleStyle);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("回复 40% 血量", activeButtonStyle, GUILayout.Height(26f))) local.RaidPickRewardServerRpc(1);
            if (GUILayout.Button("本轮伤害 +10%", activeButtonStyle, GUILayout.Height(26f))) local.RaidPickRewardServerRpc(2);
            if (GUILayout.Button("60护盾+抵挡1次控制", activeButtonStyle, GUILayout.Height(26f))) local.RaidPickRewardServerRpc(3);
            GUILayout.EndHorizontal();
            GUILayout.Space(4f);
        }

        // P2-2: Teammate build summaries & ready badges
        GUILayout.Label("勇者小队构筑与就绪状态：", smallLabelStyle);
        int shownAllies = 0;
        int aiAllyIndex = 0;
        foreach (NetworkFox h in allies)
        {
            if (shownAllies++ >= 4) break;
            if (h.IsAiPlayer) aiAllyIndex++;
            string readyTag = h.IsAiPlayer ? "[AI]" : (h.IsRaidReadySynced ? "[已就绪]" : "[准备中]");
            string name = h.IsAiPlayer ? $"AI勇者#{aiAllyIndex}" : h.ArenaDisplayName;
            string sum = BuildCombatSummary(h.EquippedCombat);
            if (sum.Length > 52) sum = sum.Substring(0, 52) + "…";
            GUILayout.Label($"{readyTag} {name} (HP {h.ArenaHealth:0}/{h.ArenaMaxHealth:0}): {sum}", smallLabelStyle);
        }

        GUILayout.Space(4f);
        if (!round.BlessingRound)
        {
            GUILayout.Label($"第 {round.RaidRound} 轮常规战备 · 全员就绪或倒计时结束即开战", titleStyle);
            if (!string.IsNullOrEmpty(heroFeedback))
                GUILayout.Label(heroFeedback, heroFeedbackError ? alertStyle : okStyle);
            GUILayout.Space(4f);
            DrawReadyToggleButton(local, "准备就绪（等待魔王）");
            GUILayout.EndArea();
            return;
        }

        string slotDesc = $"{bindings.Length} 主动槽" + (allowPassive ? " + 被动槽" : "");
        GUILayout.Label($"魔女赐福（第 {tierIndex} 阶）· 预算上限 {limit} 点 ({slotDesc})", titleStyle);

        if (tierIndex > 1)
        {
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("解锁新技能槽", heroUnlockMode ? activeButtonStyle : buttonStyle, GUILayout.Height(24f))) heroUnlockMode = true;
            if (GUILayout.Button("强化已有技能", !heroUnlockMode ? activeButtonStyle : buttonStyle, GUILayout.Height(24f))) heroUnlockMode = false;
            GUILayout.EndHorizontal();
        }
        else heroUnlockMode = false;

        // P2-2: 3 quick archetype prompt buttons
        GUILayout.Space(4f);
        GUILayout.BeginHorizontal();
        GUILayout.Label("快捷定位：", smallLabelStyle, GUILayout.Width(64f));
        if (GUILayout.Button("坚盾守护", buttonStyle, GUILayout.Height(22f)))
            heroPrompt = "重装护盾嘲讽重击，附带荆棘反伤与定身";
        if (GUILayout.Button("治愈支援", buttonStyle, GUILayout.Height(22f)))
            heroPrompt = "圣光治愈脉冲，为队友恢复生命并附带净化与减速";
        if (GUILayout.Button("爆发输出", buttonStyle, GUILayout.Height(22f)))
            heroPrompt = "高速穿透烈焰飞弹，附带灼烧、标记与爆破";
        GUILayout.EndHorizontal();

        GUILayout.Space(4f);
        GUILayout.Label("输入一句话向魔女祈愿：", labelStyle);
        heroPrompt = GUILayout.TextField(heroPrompt, 120, inputStyle, GUILayout.Height(28f));

        GUILayout.Space(6f);
        GUILayout.BeginHorizontal();
        GUI.enabled = !heroBusy && !string.IsNullOrWhiteSpace(heroPrompt);
        if (GUILayout.Button(heroBusy ? "魔女编译中..." : "祈愿进化（可反复调整）", buttonStyle, GUILayout.Height(30f)))
        {
            string mode = tierIndex <= 1 ? "initial" : (heroUnlockMode ? "unlock_slot" : "upgrade_existing");
            StartCoroutine(RequestHeroEvolve(local, heroPrompt.Trim(), mode, bindings, allowPassive, limit));
        }
        GUI.enabled = !heroBusy;
        DrawReadyToggleButton(local, "写完配置 · 准备就绪", width: 190f);
        GUI.enabled = true;
        GUILayout.EndHorizontal();

        if (!string.IsNullOrEmpty(heroFeedback))
            GUILayout.Label(heroFeedback, heroFeedbackError ? alertStyle : okStyle);

        GUILayout.EndArea();
    }

    // --- Boss Grimoire (P1-1 Incarnation / P1-4 Curse Targets / P2-1 Cancel / P2-3 Abyss Pact) ---

    private void DrawBossGrimoire(ArenaRound round, NetworkFox local, Vector2 view)
    {
        bool showReward = round.RewardSelectionActive && !local.IsRaidRewardPickedSynced;
        bool isFinalIncarnation = round.BossIncarnationEnabled && round.RaidRound >= round.RaidMaxRounds;

        var aliveHeroes = new List<NetworkFox>();
        foreach (NetworkFox p in arena.Players)
            if (p != null && p.IsSpawned && p.InMatchArena && p.ArenaTeam == 1 && p.ArenaAlive)
                aliveHeroes.Add(p);

        float rewardH = showReward ? 54f : 0f;
        float incH = isFinalIncarnation ? 58f : 0f;
        float targetH = aliveHeroes.Count > 0 ? 32f : 0f;
        float queueH = bossQueuedItems.Count > 0 ? Math.Min(4, bossQueuedItems.Count) * 24f + 20f : 0f;
        float panelW = 660f;
        float panelH = 304f + rewardH + incH + targetH + queueH;

        Rect rect = new(view.x * .5f - panelW * .5f, view.y - panelH - 12f, panelW, panelH);
        GUI.Box(rect, GUIContent.none, boxStyle);
        GUILayout.BeginArea(new Rect(rect.x + 12f, rect.y + 10f, rect.width - 24f, rect.height - 20f));

        // Header with inline Mana Crystal Icons
        GUILayout.BeginHorizontal(GUILayout.Height(28f));
        GUILayout.Label("魔王法典", titleStyle, GUILayout.Width(72f));
        Rect crystalRect = GUILayoutUtility.GetRect(300f, 26f, GUILayout.ExpandWidth(true));
        DrawManaCrystalStrip(crystalRect, round.BossMana, round.BossManaMax, battleCrystals: false, rightAlign: false);
        if (GUILayout.Button("冥想蓄魔(+2)", buttonStyle, GUILayout.Width(112f), GUILayout.Height(26f)))
        {
            localReady = true;
            local.BossMeditateServerRpc();
        }
        DrawReadyToggleButton(local, "准备就绪", width: 118f);
        GUILayout.EndHorizontal();

        // P2-3: Abyss Pact 3-pick
        if (showReward)
        {
            GUILayout.Space(4f);
            GUILayout.BeginHorizontal();
            GUILayout.Label("深渊契约：", smallLabelStyle, GUILayout.Width(68f));
            if (GUILayout.Button("小怪血量 +20%", activeButtonStyle, GUILayout.Height(24f))) local.RaidPickRewardServerRpc(1);
            if (GUILayout.Button("立即法力 +2", activeButtonStyle, GUILayout.Height(24f))) local.RaidPickRewardServerRpc(2);
            if (GUILayout.Button("天灾范围 +15%", activeButtonStyle, GUILayout.Height(24f))) local.RaidPickRewardServerRpc(3);
            GUILayout.EndHorizontal();
        }

        // P1-1: Final round Boss Incarnation forged form (appearance + skills from prompt)
        if (isFinalIncarnation)
        {
            int bossBudget = RaidRules.SummonPointLimit(elite: true, round.HeroCount);
            GUILayout.Space(4f);
            GUILayout.Label($"最终轮 · 铸造魔王真身（prompt生成外观+技能 · 上限 {bossBudget} 点 · 血量 {RaidRules.BossIncarnationHealth(round.HeroCount):0}）：", smallLabelStyle);
            GUILayout.BeginHorizontal();
            bossIncarnationPrompt = GUILayout.TextField(bossIncarnationPrompt, 120, inputStyle, GUILayout.Height(26f));
            GUI.enabled = !bossBusy && !string.IsNullOrWhiteSpace(bossIncarnationPrompt);
            if (GUILayout.Button("生成外观+技能", activeButtonStyle, GUILayout.Width(114f), GUILayout.Height(26f)))
                StartCoroutine(RequestBossIncarnation(local, round, bossIncarnationPrompt.Trim()));
            GUI.enabled = true;
            GUILayout.EndHorizontal();
        }

        // P1-4: Curse target multi-select (keyed by unique CombatId so AI bots don't collide on OwnerClientId == 0)
        ulong[] targetArray = selectedCurseTargets.Count > 0 ? new List<ulong>(selectedCurseTargets).ToArray() : null;
        if (aliveHeroes.Count > 0)
        {
            GUILayout.Space(4f);
            GUILayout.BeginHorizontal();
            GUILayout.Label("诅咒目标(不选=深渊挑选)：", smallLabelStyle, GUILayout.Width(156f));
            int aiTargetIndex = 0;
            foreach (NetworkFox h in aliveHeroes)
            {
                if (h.IsAiPlayer) aiTargetIndex++;
                ulong targetId = h.CombatId;
                bool on = selectedCurseTargets.Contains(targetId);
                string hName = h.IsAiPlayer ? $"AI勇者#{aiTargetIndex}" : h.ArenaDisplayName;
                if (GUILayout.Button($"{(on ? "✓" : "")}{hName}({h.ArenaHealth:0})", on ? pillOnStyle : pillOffStyle, GUILayout.Height(22f)))
                {
                    if (on) selectedCurseTargets.Remove(targetId);
                    else selectedCurseTargets.Add(targetId);
                }
            }
            GUILayout.EndHorizontal();
        }

        // Instant One-Click Boss Spell Presets (Summon / Calamity / Curse)
        GUILayout.Space(5f);
        GUILayout.BeginHorizontal();
        GUILayout.Label("快捷预设：", smallLabelStyle, GUILayout.Width(64f));

        GUI.enabled = !bossBusy && round.BossMana >= 2;
        if (GUILayout.Button("召唤·杂兵潮(2)", presetBtnStyle, GUILayout.Height(24f)))
            local.BossSummonWaveServerRpc();

        GUI.enabled = !bossBusy && round.BossMana >= 3;
        if (GUILayout.Button("天灾·寒霜脉冲(3)", presetBtnStyle, GUILayout.Height(24f)))
            QueuePresetCalamity(local, "寒霜脉冲", "pulse", "chill", dur: 1, casts: 3, interval: 2.5f, radius: 2.8f, dmg: 16f, cost: 3);

        GUI.enabled = !bossBusy && round.BossMana >= 4;
        if (GUILayout.Button("天灾·星陨焦土(4)", presetBtnStyle, GUILayout.Height(24f)))
            QueuePresetCalamity(local, "星陨焦土", "blast", "burn", dur: 1, casts: 3, interval: 2.6f, radius: 2.6f, dmg: 22f, cost: 4);

        GUI.enabled = !bossBusy && round.BossMana >= 2;
        if (GUILayout.Button("诅咒·重力封闪(2)", presetBtnStyle, GUILayout.Height(24f)))
            local.BossCastCurseServerRpc((byte)BossCurseKind.GravityMire, targetArray);

        GUI.enabled = !bossBusy && round.BossMana >= 3;
        if (GUILayout.Button("诅咒·腐败禁疗(3)", presetBtnStyle, GUILayout.Height(24f)))
            local.BossCastCurseServerRpc((byte)BossCurseKind.CorruptAntiHeal, targetArray);

        GUI.enabled = !bossBusy && round.BossMana >= 4;
        if (GUILayout.Button("诅咒·定时炸弹(4)", presetBtnStyle, GUILayout.Height(24f)))
            local.BossCastCurseServerRpc((byte)BossCurseKind.JealousBomb, targetArray);
        GUI.enabled = true;
        GUILayout.EndHorizontal();

        // AI Summon Prompt Quick-Fill Chips
        GUILayout.Space(3f);
        GUILayout.BeginHorizontal();
        GUILayout.Label("AI召唤灵感：", smallLabelStyle, GUILayout.Width(76f));
        if (GUILayout.Button("填入:暗影毒刃刺客", pillOffStyle, GUILayout.Height(21f)))
            bossSpellPrompt = "召唤会潜行偷袭挂中毒与减速的暗影刺客小怪";
        if (GUILayout.Button("填入:寒冰穿透魔弓手", pillOffStyle, GUILayout.Height(21f)))
            bossSpellPrompt = "召唤发射穿透寒冰箭附带霜寒的远程魔弓手小怪";
        if (GUILayout.Button("填入:荆棘石像鬼精英", pillOffStyle, GUILayout.Height(21f)))
            bossSpellPrompt = "召唤带荆棘反伤护甲、出场嘲讽并释放沉默震波的灾厄石像鬼精英";
        GUILayout.EndHorizontal();

        GUILayout.Space(5f);
        GUILayout.Label("输入一句话向深渊下令（召唤 / 天灾 / 诅咒由 AI 解析，服务器权威定价）：", labelStyle);
        bossSpellPrompt = GUILayout.TextField(bossSpellPrompt, 140, inputStyle, GUILayout.Height(28f));

        GUILayout.Space(5f);
        GUI.enabled = !bossBusy && !string.IsNullOrWhiteSpace(bossSpellPrompt);
        if (GUILayout.Button(bossBusy ? "深渊法典编译中..." : "咏唱魔王法术（AI 自动解析与定价）", activeButtonStyle, GUILayout.Height(30f)))
            StartCoroutine(RequestBossSpell(local, round, bossSpellPrompt.Trim()));
        GUI.enabled = true;

        // P2-1: Queued items with per-item Cancel & Refund buttons
        if (bossQueuedItems.Count > 0)
        {
            GUILayout.Space(4f);
            GUILayout.Label("本轮已排布法术（可撤回退蓝）：", smallLabelStyle);
            int shown = 0;
            for (int i = 0; i < bossQueuedItems.Count && shown < 4; i++)
            {
                BossQueuedItem item = bossQueuedItems[i];
                shown++;
                string tag = item.Kind == 0 ? "召唤" : item.Kind == 1 ? "天灾" : "诅咒";
                GUILayout.BeginHorizontal();
                GUILayout.Label($"· [{tag}] {item.Name} ({item.ManaCost}蓝)", smallLabelStyle);
                if (item.CanCancel && GUILayout.Button("撤回", dangerButtonStyle, GUILayout.Width(54f), GUILayout.Height(20f)))
                    local.BossCancelQueuedServerRpc(item.Id);
                GUILayout.EndHorizontal();
            }
        }

        if (!string.IsNullOrEmpty(bossFeedback))
        {
            GUILayout.Space(4f);
            GUILayout.Label(bossFeedback, bossFeedbackError ? alertStyle : okStyle);
        }

        GUILayout.EndArea();
    }

    // --- P2-6: Post-Match Battle Report ---

    private void DrawRaidBattleReport()
    {
        if (reportEntries.Count == 0) return;
        float w = 640f;
        float h = 110f + reportEntries.Count * 28f;
        Rect card = new(Screen.width * .5f - w * .5f, Screen.height * .5f - h * .5f + 20f, w, h);
        GUI.Box(card, GUIContent.none, boxStyle);
        GUILayout.BeginArea(new Rect(card.x + 14f, card.y + 12f, card.width - 28f, card.height - 24f));

        GUILayout.Label($"讨伐战报 · {(reportWinner == 1 ? "勇者胜利" : "魔王胜利")} — {reportHeadline}", titleStyle);
        GUILayout.Space(6f);

        GUILayout.BeginHorizontal();
        GUILayout.Label("成员", smallLabelStyle, GUILayout.Width(160f));
        GUILayout.Label("伤害", smallLabelStyle, GUILayout.Width(80f));
        GUILayout.Label("承伤", smallLabelStyle, GUILayout.Width(80f));
        GUILayout.Label("救援", smallLabelStyle, GUILayout.Width(60f));
        GUILayout.Label("阵亡", smallLabelStyle, GUILayout.Width(60f));
        GUILayout.Label("法术命中 / 召唤击杀", smallLabelStyle);
        GUILayout.EndHorizontal();

        for (int i = 0; i < reportEntries.Count; i++)
        {
            RaidReportEntry e = reportEntries[i];
            string mvp = e.IsMvp ? "★MVP " : "";
            string role = e.IsBoss ? "[魔王] " : "";
            GUILayout.BeginHorizontal();
            GUILayout.Label($"{mvp}{role}{e.Name}", e.IsMvp ? okStyle : labelStyle, GUILayout.Width(160f));
            GUILayout.Label($"{e.DamageDealt:0}", labelStyle, GUILayout.Width(80f));
            GUILayout.Label($"{e.DamageTaken:0}", labelStyle, GUILayout.Width(80f));
            GUILayout.Label(e.IsBoss ? "-" : e.Rescues.ToString(), labelStyle, GUILayout.Width(60f));
            GUILayout.Label(e.IsBoss ? "-" : e.Deaths.ToString(), labelStyle, GUILayout.Width(60f));
            GUILayout.Label(e.IsBoss ? $"{e.SpellHits} / {e.SummonKills}" : "-", labelStyle);
            GUILayout.EndHorizontal();
        }
        GUILayout.EndArea();
    }

    private void DrawReadyToggleButton(NetworkFox local, string readyLabel, float width = 0f)
    {
        string text = localReady ? "已就绪（点击取消）" : readyLabel;
        GUIStyle style = localReady ? readyButtonStyle : activeButtonStyle;
        bool clicked = width > 0f
            ? GUILayout.Button(text, style, GUILayout.Height(28f), GUILayout.Width(width))
            : GUILayout.Button(text, style, GUILayout.Height(28f));
        if (clicked)
        {
            localReady = !localReady;
            local.RaidSetReadyServerRpc(localReady);
        }
    }

    private static void QueuePresetCalamity(NetworkFox local, string name, string field, string status,
        int dur, int casts, float interval, float radius, float dmg, int cost)
    {
        if (local == null) return;
        var spec = new MatchArena.CustomCalamitySpec
        {
            calamity_name = name,
            field_kind = field,
            status_kind = status,
            duration_rounds = dur,
            casts_per_round = casts,
            interval = interval,
            radius = radius,
            damage = dmg,
            mana_cost = cost,
            announcement = $"魔王排布天灾：{name}！"
        };
        local.BossCastCalamityServerRpc((byte)BossCalamityKind.CustomAi, new FixedString512Bytes(JsonUtility.ToJson(spec)));
    }

    private void SetBossError(string msg)
    {
        bossFeedback = msg;
        bossFeedbackError = true;
    }

    internal static string BuildCombatSummary(FormCombat combat)
    {
        if (combat == null) return "默认白盒形态";
        var parts = new List<string>();
        string[] bindNames = { "左轻", "左长", "右轻", "右长" };
        if (combat.WorkshopSkills != null)
        {
            for (int i = 0; i < combat.WorkshopSkills.Length && i < bindNames.Length; i++)
            {
                FormAttack sk = combat.WorkshopSkills[i];
                if (sk == null || !sk.enabled) continue;
                var mechs = CollectEffectLabels(sk.effects);
                string mStr = mechs.Count > 0 ? $"[{string.Join("、", mechs)}]" : "[基础]";
                parts.Add($"{bindNames[i]}:{sk.name}{mStr}");
            }
        }
        if (combat.WorkshopPassives != null && combat.WorkshopPassives.Length > 0)
        {
            var pm = CollectEffectLabels(combat.WorkshopPassives);
            if (pm.Count > 0) parts.Add($"被动:[{string.Join("、", pm)}]");
        }
        return parts.Count > 0 ? string.Join(" | ", parts) : "无特殊机制";
    }

    private static List<string> CollectEffectLabels(FormMechanic[] effects)
    {
        var list = new List<string>();
        if (effects == null) return list;
        for (int i = 0; i < effects.Length; i++)
        {
            FormMechanic m = effects[i];
            if (m == null) continue;
            string name = MechanicChineseName(m.Visual);
            if (!string.IsNullOrEmpty(name) && !list.Contains(name))
                list.Add(name);
        }
        return list;
    }

    private static string MechanicChineseName(FormVisual kind) => kind switch
    {
        FormVisual.taunt => "嘲讽",
        FormVisual.silence => "沉默",
        FormVisual.chill => "霜寒",
        FormVisual.freeze => "冰封",
        FormVisual.tether => "栓系锁链",
        FormVisual.purge => "破魔驱散",
        FormVisual.reflect => "折光反弹",
        FormVisual.blind => "致盲",
        FormVisual.fear => "恐惧",
        FormVisual.stealth => "潜行",
        FormVisual.conductive => "潮湿导电",
        FormVisual.oiled => "浸油",
        FormVisual.thorns => "荆棘反伤",
        FormVisual.soul_link => "灵魂链接",
        FormVisual.stasis => "凝滞金身",
        FormVisual.magnetize => "磁化",
        FormVisual.contagion => "疫病传染",
        FormVisual.poison => "中毒",
        FormVisual.burn => "灼烧",
        FormVisual.slow => "减速",
        FormVisual.root => "定身",
        FormVisual.mark => "标记",
        FormVisual.shield => "护盾",
        FormVisual.cleanse => "净化",
        FormVisual.cripple => "封闪",
        FormVisual.bomb => "定时炸弹",
        FormVisual.drain => "吸血",
        FormVisual.recall => "回溯",
        FormVisual.vulnerable => "易伤",
        FormVisual.heal => "治疗",
        FormVisual.blast => "爆破",
        FormVisual.pull => "引力牵引",
        FormVisual.wave => "冲击波",
        FormVisual.pulse => "脉冲场",
        FormVisual.moving => "移动风场",
        FormVisual.ground => "焦土/减速地",
        FormVisual.trap => "陷阱",
        FormVisual.blink => "瞬移",
        FormVisual.swap => "换位",
        _ => ""
    };
}
