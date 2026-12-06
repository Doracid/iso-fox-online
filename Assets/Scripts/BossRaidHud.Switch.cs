using UnityEngine;

internal sealed partial class BossRaidHud
{
    private const float RaidSettingsRadius = 8f;
    private bool raidSettingsOpen;

    private bool CanShowRaidSettings(NetworkFox local)
        => local != null && !local.InMatchArena && !local.ChatInputActive && !local.NicknameInputActive
            && !local.FormPanelOpen && !GameAudio.SettingsOpen && room != null && room.CanConfigureArenaRules
            && Vector2.Distance(local.TrialPosition, ArenaMap.RaidPortal) <= RaidSettingsRadius;

    private void UpdateRaidEntrance(NetworkFox local)
    {
        if (!CanShowRaidSettings(local))
            raidSettingsOpen = false;
        else if (Input.GetKeyDown(KeyCode.E))
            raidSettingsOpen = !raidSettingsOpen;
        else if (Input.GetKeyDown(KeyCode.Escape))
            raidSettingsOpen = false;
    }

    private void DrawRaidEntrance(NetworkFox local, Vector2 view, float scale)
    {
        if (!CanShowRaidSettings(local) || Camera.main == null) return;
        Vector3 screen = Camera.main.WorldToScreenPoint(new Vector3(ArenaMap.RaidPortal.x, ArenaMap.RaidPortal.y, 0f));
        if (screen.z <= 0f) return;

        Vector2 anchor = new(screen.x / scale, view.y - screen.y / scale + 15f);
        Rect AtPortal(float width, float height) => new(
            Mathf.Clamp(anchor.x - width * .5f, 8f, view.x - width - 8f),
            Mathf.Clamp(anchor.y, 8f, view.y - height - 8f), width, height);

        if (!raidSettingsOpen)
        {
            var badge = AtPortal(200f, 27f);
            if (GUI.Button(badge, "E  讨伐规则", buttonStyle)) raidSettingsOpen = true;
            return;
        }

        byte maxRounds = arena.RaidMaxRoundsConfig;
        ushort blessMask = arena.RaidBlessingMaskConfig;
        bool hostIsBoss = local.RoomBossClientId == local.OwnerClientId;
        ulong localId = local.OwnerClientId;
        int pillRows = Mathf.CeilToInt(maxRounds / 6f);
        float width = 340f, height = 224f + pillRows * 28f;
        var card = AtPortal(width, height);
        GUI.Box(card, GUIContent.none, switchCardStyle);
        GUILayout.BeginArea(new Rect(card.x + 10f, card.y + 8f, card.width - 20f, card.height - 16f));
        GUILayout.Label("魔王讨伐规则", switchTitleRaidStyle);
        string bossLabel = hostIsBoss ? "魔王：房主（单人带AI勇者）" : "魔王：随机/AI（房主当勇者）";
        if (GUILayout.Button(bossLabel, buttonStyle, GUILayout.Height(24f)))
            room.SetBossClient(hostIsBoss ? ulong.MaxValue : localId);

        // P0-1 Prep Timeout & P1-1 Final Round Boss Incarnation
        GUILayout.Space(4f);
        GUILayout.BeginHorizontal();
        ushort prepSec = arena.RaidPrepTimeoutConfig;
        string prepTxt = prepSec > 0 ? $"战备时限: {prepSec}秒" : "战备时限: 不限";
        if (GUILayout.Button(prepTxt, buttonStyle, GUILayout.Height(24f)))
            room.SetRaidPrepTimeout(RaidRules.NextPrepTimeoutPreset(prepSec));

        bool inc = arena.RaidBossIncarnationConfig;
        if (GUILayout.Button(inc ? "最终轮魔王真身: 开" : "最终轮魔王真身: 关", inc ? activeButtonStyle : buttonStyle, GUILayout.Height(24f)))
            room.SetRaidBossIncarnation(!inc);
        GUILayout.EndHorizontal();

        // P2-4 AI Boss Personality & P2-5 AI Hero Auto-Fill
        GUILayout.Space(4f);
        GUILayout.BeginHorizontal();
        byte personality = arena.RaidAiPersonalityConfig;
        string pName = personality switch { 1 => "控制", 2 => "消耗", _ => "狂暴" };
        if (GUILayout.Button($"AI魔王性格: {pName}", buttonStyle, GUILayout.Height(24f)))
            room.SetRaidAiPersonality((byte)((personality + 1) % 3));

        byte aiHeroes = arena.RaidAiHeroCountConfig;
        string ahLabel = aiHeroes == 0 ? "AI勇者: 自动" : $"AI勇者: 补至{aiHeroes}人";
        if (GUILayout.Button(ahLabel, buttonStyle, GUILayout.Height(24f)))
            room.SetRaidAiHeroCount((byte)((aiHeroes + 1) % 4));
        GUILayout.EndHorizontal();

        // Total rounds stepper (1..12)
        GUILayout.Space(4f);
        GUILayout.BeginHorizontal();
        GUILayout.Label($"魔王讨伐总轮数：{maxRounds} 轮", labelStyle, GUILayout.Width(160f));
        if (GUILayout.Button("-", buttonStyle, GUILayout.Width(34f), GUILayout.Height(22f)) && maxRounds > MatchArena.MinRaidRounds)
            room.SetRaidMaxRounds((byte)(maxRounds - 1));
        GUILayout.Space(4f);
        if (GUILayout.Button("+", buttonStyle, GUILayout.Width(34f), GUILayout.Height(22f)) && maxRounds < MatchArena.MaxRaidRoundsLimit)
            room.SetRaidMaxRounds((byte)(maxRounds + 1));
        GUILayout.EndHorizontal();

        // Hero blessing round toggles (1..maxRounds)
        GUILayout.Space(4f);
        GUILayout.Label("勇者获得魔女赐福的轮次（点击切换）：", smallLabelStyle);
        for (int row = 0; row < pillRows; row++)
        {
            GUILayout.BeginHorizontal();
            int start = row * 6 + 1;
            int end = Mathf.Min(maxRounds, start + 5);
            for (int r = start; r <= end; r++)
            {
                ushort bit = (ushort)(1 << (r - 1));
                bool on = (blessMask & bit) != 0;
                if (GUILayout.Button(on ? $"第{r}轮✓" : $"第{r}轮", on ? pillOnStyle : pillOffStyle, GUILayout.Height(24f)))
                    room.SetRaidBlessingMask((ushort)(blessMask ^ bit));
            }
            GUILayout.EndHorizontal();
        }
        if (GUILayout.Button("关闭", buttonStyle)) raidSettingsOpen = false;
        GUILayout.EndArea();
    }
}
