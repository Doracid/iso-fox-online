using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

internal sealed partial class MatchArena
{
    [Serializable]
    internal struct CustomCalamitySpec
    {
        public string calamity_name, field_kind, status_kind, announcement;
        public int duration_rounds, casts_per_round, mana_cost;
        public float interval, radius, damage;
    }

    [Serializable]
    internal struct CustomCurseSpec
    {
        public string curse_name, primary_status, secondary_status, announcement;
        public float duration, strength, damage, radius;
        public bool forbid_health_drops, blood_tax;
        public int mana_cost;
    }

    private sealed class ActiveBossCalamity
    {
        public int Id;
        public byte QueuedRound;
        public byte ManaCost;
        public int RemainingRounds;
        public int CastsPerRound;
        public int RemainingCastsThisRound;
        public float Interval;
        public double NextTick;
        public CustomCalamitySpec Custom;
    }

    private sealed class PendingBossCalamity
    {
        public double ImpactAt;
        public Vector2 Position;
        public Vector2 Direction;
        public float Radius;
        public float Damage;
        public string FieldKind;
        public string StatusKind;
    }

    private sealed class QueuedBossSummon
    {
        public int Id;
        public byte ManaCost;
        public bool WhiteboxWave;
        public bool Elite;
        public byte[] Png;
        public string Title, TintHex, Bark;
        public float Scale;
    }

    private sealed class QueuedPresetCurse
    {
        public int Id;
        public byte ManaCost;
        public BossCurseKind Kind;
        public ulong[] TargetClientIds;
    }

    private sealed class QueuedCustomCurse
    {
        public int Id;
        public byte ManaCost;
        public CustomCurseSpec Spec;
        public ulong[] TargetClientIds;
    }

    private readonly List<ActiveBossCalamity> activeCalamities = new();
    private readonly List<PendingBossCalamity> pendingCalamities = new();
    private readonly List<QueuedBossSummon> queuedSummons = new();
    private readonly List<QueuedPresetCurse> queuedCurses = new();
    private readonly List<QueuedCustomCurse> queuedCustomCurses = new();

    private byte[] bossIncarnationUploadBuf;
    private int bossIncarnationUploadReceived;
    private string bossIncarnationUploadTitle, bossIncarnationUploadTint, bossIncarnationUploadBark;

    private static readonly HashSet<string> CcStatusKinds = new(StringComparer.Ordinal)
    {
        "freeze", "silence", "fear", "tether", "stasis", "root", "cripple", "blind", "slow", "chill"
    };

    private int CountPendingCalamityCasts()
    {
        int total = 0;
        for (int i = 0; i < activeCalamities.Count; i++)
            total += Mathf.Max(0, activeCalamities[i].RemainingCastsThisRound);
        return total;
    }

    // --- Boss Prep Commands (Server-Authoritative, P0-2 / P1-1 / P1-4 / P2-1) ---

    private bool ValidateBossPrepCommand(NetworkFox sender, byte cost, string spellLabel)
    {
        if (Round.GameMode != ArenaGameMode.BossRaid || Round.Phase != ArenaPhase.RaidPrep) return false;
        if (sender != null && !IsBossPlayer(sender)) return false;
        if (raidBossMana < cost)
        {
            sender?.BossCommandFeedbackRpc(false,
                new FixedString128Bytes($"{spellLabel}需要 {cost} 点法力（当前 {raidBossMana} 点）—— 法力不足，请换一个法术！"));
            return false;
        }
        raidBossMana -= cost;
        raidBossSpentThisPrep += cost;
        var state = Round;
        state.BossMana = raidBossMana;
        Publish(state);
        return true;
    }

    internal bool TryBossMeditate(NetworkFox sender)
    {
        if (Round.GameMode != ArenaGameMode.BossRaid || Round.Phase != ArenaPhase.RaidPrep) return false;
        if (sender != null && !IsBossPlayer(sender)) return false;
        if (raidBossSpentThisPrep > 0)
        {
            sender?.BossCommandFeedbackRpc(false, new FixedString128Bytes("本轮已消耗过法力，无法冥想蓄魔。"));
            return false;
        }
        if (sender != null)
        {
            raidReadyClients.Add(sender.OwnerClientId);
            sender.SetRaidReadyFlag(true);
        }
        var state = Round;
        state.BossMeditating = true;
        state.RaidReadyCount = (byte)Mathf.Clamp(raidReadyClients.Count, 0, 255);
        state.RaidExpectedReadyCount = (byte)Mathf.Clamp(CountExpectedHumanReady(), 0, 255);
        state.RaidAnnouncement = new FixedString128Bytes("魔王正在积蓄深渊法力……");
        Publish(state);
        sender?.BossCommandFeedbackRpc(true, new FixedString128Bytes("已选择冥想蓄魔并就绪（下轮额外 +2 蓝）！"));
        return true;
    }

    internal bool TryBossQueueCalamity(NetworkFox sender, BossCalamityKind kind, string customJson)
    {
        CustomCalamitySpec spec = default;
        if (!string.IsNullOrWhiteSpace(customJson))
        {
            try { spec = JsonUtility.FromJson<CustomCalamitySpec>(customJson); } catch { }
        }

        // P0-2: Server-authoritative clamping & pricing
        RaidRules.ClampCalamityParameters(
            ref spec.field_kind, ref spec.status_kind,
            ref spec.duration_rounds, ref spec.casts_per_round,
            ref spec.interval, ref spec.radius, ref spec.damage);

        string title = !string.IsNullOrWhiteSpace(spec.calamity_name) ? spec.calamity_name : "AI定制天灾";
        int serverCost = RaidRules.PriceCalamity(spec.field_kind, spec.status_kind,
            spec.duration_rounds, spec.casts_per_round, spec.radius, spec.damage);
        int clientCost = spec.mana_cost > 0 ? Mathf.Clamp(spec.mana_cost, 2, 10) : serverCost;
        byte cost = (byte)Math.Clamp(Math.Max(clientCost, serverCost), 2, 10);
        spec.mana_cost = cost;

        if (!ValidateBossPrepCommand(sender, cost, $"「{title}」")) return false;

        var cal = new ActiveBossCalamity
        {
            Id = ++nextBossSlotId,
            QueuedRound = raidCurrentRound,
            ManaCost = cost,
            Custom = spec,
            RemainingRounds = spec.duration_rounds,
            CastsPerRound = spec.casts_per_round,
            RemainingCastsThisRound = spec.casts_per_round,
            Interval = spec.interval
        };
        activeCalamities.Add(cal);

        var state = Round;
        state.RaidAnnouncement = new FixedString128Bytes(!string.IsNullOrEmpty(cal.Custom.announcement)
            ? cal.Custom.announcement : $"魔王已排布定制天灾：{title}！");
        Publish(state);
        SyncBossTacticalSlots();
        SyncBossQueuedItems();
        string priceNote = cost > clientCost ? $"（服务器实算 {cost} 蓝）" : $"（消耗 {cost} 蓝）";
        sender?.BossCommandFeedbackRpc(true,
            new FixedString128Bytes($"已排布「{title}」{priceNote}· 持续 {cal.RemainingRounds} 轮 · 每轮 {cal.CastsPerRound} 次！"));
        return true;
    }

    internal bool TryBossQueueCurse(NetworkFox sender, BossCurseKind kind, ulong[] targetClientIds = null)
    {
        byte cost = RaidRules.CursePresetCost((byte)kind);
        if (cost >= 99) return false;
        if (!ValidateBossPrepCommand(sender, cost, $"诅咒「{kind}」")) return false;
        queuedCurses.Add(new QueuedPresetCurse
        {
            Id = ++nextBossSlotId,
            ManaCost = cost,
            Kind = kind,
            TargetClientIds = targetClientIds
        });
        SyncBossQueuedItems();
        sender?.BossCommandFeedbackRpc(true, new FixedString128Bytes($"已排布诅咒（消耗 {cost} 蓝），开战时生效！"));
        return true;
    }

    internal bool TryBossQueueCustomCurse(NetworkFox sender, string customJson, ulong[] targetClientIds = null)
    {
        CustomCurseSpec spec = default;
        if (!string.IsNullOrWhiteSpace(customJson))
        {
            try { spec = JsonUtility.FromJson<CustomCurseSpec>(customJson); } catch { }
        }
        spec.primary_status = RaidRules.NormalizeCurseStatus(spec.primary_status, allowNone: false);
        spec.secondary_status = RaidRules.NormalizeCurseStatus(spec.secondary_status, allowNone: true);
        if (spec.secondary_status == spec.primary_status) spec.secondary_status = "none";
        spec.duration = Mathf.Clamp(spec.duration > 0f ? spec.duration : 6f, 1.5f, 14f);
        spec.strength = Mathf.Clamp(spec.strength > 0f ? spec.strength : .30f, .15f, .60f);
        spec.damage = Mathf.Clamp(spec.damage, 0f, 40f);
        spec.radius = Mathf.Clamp(spec.radius > 0f ? spec.radius : 2.6f, 1.8f, 4.5f);

        string title = !string.IsNullOrWhiteSpace(spec.curse_name) ? spec.curse_name : "深渊诅咒";
        int serverCost = RaidRules.PriceCurse(spec.primary_status, spec.secondary_status,
            spec.duration, spec.forbid_health_drops, spec.blood_tax);
        int clientCost = spec.mana_cost > 0 ? Mathf.Clamp(spec.mana_cost, 2, 8) : serverCost;
        byte cost = (byte)Math.Clamp(Math.Max(clientCost, serverCost), 2, 8);
        spec.mana_cost = cost;

        if (!ValidateBossPrepCommand(sender, cost, $"「{title}」")) return false;

        queuedCustomCurses.Add(new QueuedCustomCurse
        {
            Id = ++nextBossSlotId,
            ManaCost = cost,
            Spec = spec,
            TargetClientIds = targetClientIds
        });
        var state = Round;
        state.RaidAnnouncement = new FixedString128Bytes(!string.IsNullOrEmpty(spec.announcement)
            ? spec.announcement : $"魔王已排布诅咒：{title}！");
        Publish(state);
        SyncBossQueuedItems();
        string priceNote = cost > clientCost ? $"（服务器实算 {cost} 蓝）" : $"（消耗 {cost} 蓝）";
        sender?.BossCommandFeedbackRpc(true, new FixedString128Bytes($"已排布诅咒「{title}」{priceNote}，开战时生效！"));
        return true;
    }

    internal bool TryBossQueueWhiteboxWave(NetworkFox sender)
    {
        const byte cost = 2;
        if (!ValidateBossPrepCommand(sender, cost, "深渊杂兵潮")) return false;
        queuedSummons.Add(new QueuedBossSummon
        {
            Id = ++nextBossSlotId,
            ManaCost = cost,
            WhiteboxWave = true,
            Title = "深渊杂兵潮"
        });
        SyncBossTacticalSlots();
        SyncBossQueuedItems();
        sender?.BossCommandFeedbackRpc(true, new FixedString128Bytes("已排布「深渊杂兵潮」（消耗 2 蓝）！开战后可点击地图指定刷怪位置。"));
        return true;
    }

    internal bool TryBossQueueAiSummon(NetworkFox sender, bool elite, byte[] png, string title, string tintHex,
        float scale, string bark, byte manaCostOverride = 0)
    {
        if (Round.GameMode != ArenaGameMode.BossRaid || Round.Phase != ArenaPhase.RaidPrep) return false;
        if (sender != null && !IsBossPlayer(sender)) return false;

        string label = string.IsNullOrWhiteSpace(title) ? (elite ? "AI灾厄精英" : "AI特化小怪") : $"「{title}」";
        int pointLimit = RaidRules.SummonPointLimit(elite, raidHeroCount);

        // P0-2: Server validates PNG, workshop budget, slot count, and calculates authoritative mana price
        if (!TryEvaluateWorkshopPng(png, pointLimit, out FormAttack[] skills, out _, out double spent, out string issue))
        {
            sender?.BossCommandFeedbackRpc(false, new FixedString128Bytes($"{label}构筑被服务器拒绝：{issue}"));
            return false;
        }
        if (!elite)
        {
            int activeSlots = 0;
            for (int i = 0; i < skills.Length; i++)
                if (skills[i]?.enabled == true) activeSlots++;
            if (activeSlots > 1)
            {
                sender?.BossCommandFeedbackRpc(false, new FixedString128Bytes($"{label}拒绝：普通小怪最多只能拥有 1 个技能槽！"));
                return false;
            }
        }

        int serverCost = RaidRules.PriceSummon(elite, (float)spent);
        int clientCost = manaCostOverride >= 2 && manaCostOverride <= 10 ? manaCostOverride : serverCost;
        byte cost = (byte)Math.Clamp(Math.Max(clientCost, serverCost), 2, 10);

        if (!ValidateBossPrepCommand(sender, cost, label)) return false;

        queuedSummons.Add(new QueuedBossSummon
        {
            Id = ++nextBossSlotId,
            ManaCost = cost,
            WhiteboxWave = false,
            Elite = elite,
            Png = png,
            Title = title,
            TintHex = tintHex,
            Scale = scale > .2f ? scale : (elite ? 1.45f : 1f),
            Bark = bark
        });
        SyncBossTacticalSlots();
        SyncBossQueuedItems();
        string priceNote = cost > clientCost ? $"（服务器实算 {cost} 蓝）" : $"（消耗 {cost} 蓝）";
        sender?.BossCommandFeedbackRpc(true, new FixedString128Bytes($"已排布召唤「{title}」{priceNote}！开战后可点击地图指定落点。"));
        return true;
    }

    // P1-1: Boss submits custom Incarnation form on final round prep (supports chunked upload for full drawn pixel-art PNGs)
    internal void TryBossBeginIncarnationUpload(NetworkFox sender, int totalBytes, string title, string tintHex, string bark)
    {
        if (Round.GameMode != ArenaGameMode.BossRaid || Round.Phase != ArenaPhase.RaidPrep) return;
        if (sender == null || !IsBossPlayer(sender)) return;
        if (!raidBossIncarnationEnabled || raidCurrentRound < raidMaxRounds)
        {
            sender.BossCommandFeedbackRpc(false, new FixedString128Bytes("仅在开启真身规则的最终轮战备期可铸造魔王真身。"));
            return;
        }
        if (totalBytes < 33 || totalBytes > FormAtlas.MaxBytes)
        {
            sender.BossCommandFeedbackRpc(false, new FixedString128Bytes("真身图集数据大小无效。"));
            return;
        }
        bossIncarnationUploadBuf = new byte[totalBytes];
        bossIncarnationUploadReceived = 0;
        bossIncarnationUploadTitle = title;
        bossIncarnationUploadTint = tintHex;
        bossIncarnationUploadBark = bark;
    }

    internal void TryBossUploadIncarnationChunk(NetworkFox sender, int offset, byte[] part)
    {
        if (sender == null || !IsBossPlayer(sender) || bossIncarnationUploadBuf == null) return;
        if (part == null || part.Length == 0 || offset != bossIncarnationUploadReceived
            || offset + part.Length > bossIncarnationUploadBuf.Length)
        {
            bossIncarnationUploadBuf = null;
            bossIncarnationUploadReceived = 0;
            sender.BossCommandFeedbackRpc(false, new FixedString128Bytes("真身外观上传中断，请重试。"));
            return;
        }
        Buffer.BlockCopy(part, 0, bossIncarnationUploadBuf, offset, part.Length);
        bossIncarnationUploadReceived += part.Length;
        if (bossIncarnationUploadReceived == bossIncarnationUploadBuf.Length)
        {
            byte[] png = bossIncarnationUploadBuf;
            string title = bossIncarnationUploadTitle;
            string tint = bossIncarnationUploadTint;
            string bark = bossIncarnationUploadBark;
            bossIncarnationUploadBuf = null;
            bossIncarnationUploadReceived = 0;
            TryBossSetIncarnationForm(sender, png, title, tint, bark);
        }
    }

    internal bool TryBossSetIncarnationForm(NetworkFox sender, byte[] png, string title, string tintHex, string bark)
    {
        if (Round.GameMode != ArenaGameMode.BossRaid || Round.Phase != ArenaPhase.RaidPrep) return false;
        if (sender == null || !IsBossPlayer(sender)) return false;
        if (!raidBossIncarnationEnabled || raidCurrentRound < raidMaxRounds)
        {
            sender.BossCommandFeedbackRpc(false, new FixedString128Bytes("仅在开启真身规则的最终轮战备期可铸造魔王真身。"));
            return false;
        }
        int limit = RaidRules.SummonPointLimit(elite: true, raidHeroCount);
        if (!TryEvaluateWorkshopPng(png, limit, out _, out _, out double spent, out string issue))
        {
            sender.BossCommandFeedbackRpc(false, new FixedString128Bytes($"真身构筑未通过校验：{issue}"));
            return false;
        }
        bool hasCustomArt = false;
        try { hasCustomArt = FormCombat.Read(png)?.workshopWhitebox == false; } catch { }
        raidBossIncarnationPng = png;
        raidBossIncarnationTitle = string.IsNullOrWhiteSpace(title) ? "深渊魔王真身" : title;
        raidBossIncarnationTint = hasCustomArt ? "#FFFFFF" : (string.IsNullOrWhiteSpace(tintHex) ? "#A855F7" : tintHex);
        raidBossIncarnationBark = string.IsNullOrWhiteSpace(bark) ? "最终轮！直面深渊魔王真身吧！" : bark;
        string artTag = hasCustomArt ? "外观+技能均已就绪" : "技能已就绪";
        sender.BossCommandFeedbackRpc(true, new FixedString128Bytes($"魔王真身「{raidBossIncarnationTitle}」{artTag}（{spent:0.0}/{limit}点），开战即降临！"));
        return true;
    }

    // P2-1: Cancel queued spell during RaidPrep with full mana refund
    internal bool TryBossCancelQueued(NetworkFox sender, int slotId)
    {
        if (Round.GameMode != ArenaGameMode.BossRaid || Round.Phase != ArenaPhase.RaidPrep) return false;
        if (sender == null || !IsBossPlayer(sender)) return false;

        byte refund = 0;
        string removedName = null;

        for (int i = 0; i < queuedSummons.Count; i++)
        {
            if (queuedSummons[i].Id != slotId) continue;
            refund = queuedSummons[i].ManaCost;
            removedName = queuedSummons[i].Title ?? "召唤";
            queuedSummons.RemoveAt(i);
            break;
        }
        if (removedName == null)
        {
            for (int i = 0; i < activeCalamities.Count; i++)
            {
                if (activeCalamities[i].Id != slotId || activeCalamities[i].QueuedRound != raidCurrentRound) continue;
                refund = activeCalamities[i].ManaCost;
                removedName = activeCalamities[i].Custom.calamity_name ?? "天灾";
                activeCalamities.RemoveAt(i);
                break;
            }
        }
        if (removedName == null)
        {
            for (int i = 0; i < queuedCurses.Count; i++)
            {
                if (queuedCurses[i].Id != slotId) continue;
                refund = queuedCurses[i].ManaCost;
                removedName = $"诅咒({queuedCurses[i].Kind})";
                queuedCurses.RemoveAt(i);
                break;
            }
        }
        if (removedName == null)
        {
            for (int i = 0; i < queuedCustomCurses.Count; i++)
            {
                if (queuedCustomCurses[i].Id != slotId) continue;
                refund = queuedCustomCurses[i].ManaCost;
                removedName = queuedCustomCurses[i].Spec.curse_name ?? "诅咒";
                queuedCustomCurses.RemoveAt(i);
                break;
            }
        }
        if (removedName == null) return false;

        raidBossMana = (byte)Mathf.Min(CurrentBossManaCap, raidBossMana + refund);
        raidBossSpentThisPrep = (byte)Mathf.Max(0, raidBossSpentThisPrep - refund);
        var state = Round;
        state.BossMana = raidBossMana;
        Publish(state);
        SyncBossTacticalSlots();
        SyncBossQueuedItems();
        sender.BossCommandFeedbackRpc(true, new FixedString128Bytes($"已撤回「{removedName}」，全额退还 {refund} 点法力。"));
        return true;
    }

    // P2-1: Battlefield mana tactical commands during Playing (1 = order minion charge, 2 = +1 calamity charge)
    internal void TryBossBattleCommand(NetworkFox sender, byte command, int slotId, Vector2 worldPos)
    {
        if (sender == null || !IsBossPlayer(sender) || Round.GameMode != ArenaGameMode.BossRaid || Round.Phase != ArenaPhase.Playing)
            return;
        double now = carrier != null ? carrier.ArenaTime : 0d;

        if (command == 1)
        {
            if (raidBossBattleMana < 1 || monsters.Count == 0) return;
            Rect field = ArenaMap.Field;
            Vector2 target = new(
                Mathf.Clamp(worldPos.x, field.xMin + .75f, field.xMax - .75f),
                Mathf.Clamp(worldPos.y, field.yMin + .75f, field.yMax - .75f));

            Monster best = null;
            float bestDist = float.PositiveInfinity;
            for (int i = 0; i < monsters.Count; i++)
            {
                float d = (monsters[i].Position - target).sqrMagnitude;
                if (d < bestDist) { bestDist = d; best = monsters[i]; }
            }
            if (best == null) return;

            raidBossBattleMana -= 1;
            best.ForcedOrderTarget = target;
            best.ForcedOrderUntil = now + 4.0d;
            nextPath = 0d;
            CombatWorld.Flash(BossSource, null, true, FormVisual.pull, target, radius: 1.0f, duration: 0.45f);
            var st = Round;
            st.BossBattleMana = raidBossBattleMana;
            Publish(st);
            return;
        }

        if (command == 2)
        {
            if (raidBossBattleMana < 2) return;
            ActiveBossCalamity chosen = null;
            for (int i = 0; i < activeCalamities.Count; i++)
            {
                if (activeCalamities[i].Id == slotId && activeCalamities[i].RemainingCastsThisRound == 0)
                { chosen = activeCalamities[i]; break; }
            }
            if (chosen == null)
            {
                for (int i = 0; i < activeCalamities.Count; i++)
                    if (activeCalamities[i].RemainingCastsThisRound == 0) { chosen = activeCalamities[i]; break; }
            }
            if (chosen == null) return;

            raidBossBattleMana -= 2;
            chosen.RemainingCastsThisRound = 1;
            chosen.NextTick = now;
            raidBossLastActionAt = now;
            var st = Round;
            st.BossBattleMana = raidBossBattleMana;
            Publish(st);
            SyncBossTacticalSlots();
            sender.BossCommandFeedbackRpc(true, new FixedString128Bytes($"消耗 2 战场法力，为「{chosen.Custom.calamity_name}」补充 1 次释放！"));
        }
    }

    internal void SetRaidReady(NetworkFox sender, bool ready)
    {
        if (sender == null || Round.GameMode != ArenaGameMode.BossRaid || Round.Phase != ArenaPhase.RaidPrep) return;
        if (ready) raidReadyClients.Add(sender.OwnerClientId);
        else raidReadyClients.Remove(sender.OwnerClientId);
        sender.SetRaidReadyFlag(ready);
        var state = Round;
        state.RaidReadyCount = (byte)Mathf.Clamp(raidReadyClients.Count, 0, 255);
        state.RaidExpectedReadyCount = (byte)Mathf.Clamp(CountExpectedHumanReady(), 0, 255);
        Publish(state);
    }

    // P0-3: Full server-side tier, blessing-round, slot-mask, passive, and budget validation for Hero evolution
    internal bool TryHeroInstallEvolvedForm(NetworkFox hero, byte[] png)
    {
        if (hero == null || png == null || Round.GameMode != ArenaGameMode.BossRaid || Round.Phase != ArenaPhase.RaidPrep)
            return false;
        if (hero.ArenaTeam != 1 || !hero.ArenaAlive) return false;

        if (!RaidRules.IsBlessingRound(raidCurrentRound, raidBlessingMask))
        {
            if (!hero.IsAiPlayer)
                hero.HeroEvolveFeedbackRpc(false, new FixedString128Bytes("当前非魔女赐福轮，无法进化形态！"));
            return false;
        }

        var (limit, allowedBindings, allowPassive, tierIndex) = RaidRules.HeroTierForRound(raidCurrentRound, raidBlessingMask);
        if (!TryEvaluateWorkshopPng(png, limit, out FormAttack[] skills, out FormMechanic[] passives, out double spent, out string issue))
        {
            if (!hero.IsAiPlayer)
                hero.HeroEvolveFeedbackRpc(false, new FixedString128Bytes($"形态未通过校验：{issue}"));
            return false;
        }

        byte allowedMask = RaidRules.AllowedSlotMask(allowedBindings);
        for (int i = 0; i < skills.Length && i < 4; i++)
        {
            if (skills[i]?.enabled == true && ((allowedMask >> i) & 1) == 0)
            {
                if (!hero.IsAiPlayer)
                    hero.HeroEvolveFeedbackRpc(false, new FixedString128Bytes($"第 {tierIndex} 阶赐福尚未解锁该技能槽位！"));
                return false;
            }
        }
        if (!allowPassive && passives != null && passives.Length > 0)
        {
            if (!hero.IsAiPlayer)
                hero.HeroEvolveFeedbackRpc(false, new FixedString128Bytes($"第 {tierIndex} 阶赐福尚未解锁角色被动！"));
            return false;
        }

        bool installed = hero.InstallForm(png, new FixedString128Bytes(FormAtlas.Hash(png)), animate: true);
        if (installed && !hero.IsAiPlayer)
        {
            // P0-3: If hero was already Ready, unready them so they reconfirm the new build
            if (raidReadyClients.Remove(hero.OwnerClientId))
            {
                hero.SetRaidReadyFlag(false);
                var st = Round;
                st.RaidReadyCount = (byte)Mathf.Clamp(raidReadyClients.Count, 0, 255);
                st.RaidExpectedReadyCount = (byte)Mathf.Clamp(CountExpectedHumanReady(), 0, 255);
                Publish(st);
            }
            hero.HeroEvolveFeedbackRpc(true, new FixedString128Bytes($"进化已生效（{spent:0.0}/{limit}点），确认无误后请点击「准备就绪」！"));
        }
        return installed;
    }

    private static bool TryEvaluateWorkshopPng(byte[] png, int limit, out FormAttack[] skills,
        out FormMechanic[] passives, out double spent, out string issue)
    {
        skills = null;
        passives = Array.Empty<FormMechanic>();
        spent = 0d;
        issue = "形态数据无效。";
        if (png == null || png.Length == 0 || !FormAtlas.ValidHeader(png)) return false;
        FormCombat combat;
        try { combat = FormCombat.Read(png); }
        catch { issue = "形态 PNG 读取失败。"; return false; }
        if (combat?.workshop == null) { issue = "形态缺少魔女工坊配置。"; return false; }
        combat.workshop.UpgradeDraft();
        skills = combat.workshop.Resolve(out string resolveIssue, out passives);
        if (resolveIssue != null) { issue = resolveIssue; return false; }
        WorkshopBudget.Result budget = WorkshopBudget.Evaluate(combat.workshop, skills, passives).ForLimit(limit);
        spent = budget.Spent;
        issue = budget.Issue(limit);
        if (!double.IsFinite(spent)) { issue = "技能点无法评估。"; return false; }
        return issue == null;
    }

    // --- Execution of Boss Skills during Playing ---

    private float CurrentRaidMinionHpMultiplier()
        => RaidRules.MinionHealthMultiplier(raidHeroCount) * (1f + raidBossMinionHpBonus);

    private void SpawnRaidWhiteboxMinions(int count)
    {
        int toSpawn = Mathf.Min(count, RaidRules.RaidMonsterLimit - monsters.Count);
        float hp = MonsterHealth * CurrentRaidMinionHpMultiplier();
        for (int i = 0; i < toSpawn; i++)
        for (int attempt = 0; attempt < 48; attempt++)
        {
            Vector2 point = new(UnityEngine.Random.Range(ArenaMap.Field.xMin + 1f, ArenaMap.Field.xMax - 1f),
                UnityEngine.Random.Range(ArenaMap.Field.yMin + 1f, ArenaMap.Field.yMax - 1f));
            if (!ArenaMap.CanStand(point, ArenaMap.MonsterRadius) || !SpawnSeparated(point)) continue;
            ArenaPickupKind reward = (!raidForbidHealthDrops && i % 3 == 2) ? ArenaPickupKind.Health : ArenaPickupKind.None;
            monsters.Add(new Monster { Id = ++nextMonsterId, Position = point, Destination = point, Health = hp, MaxHealth = hp, Reward = reward });
            break;
        }
        nextPath = 0;
    }

    private void ExecuteQueuedBossSummons()
    {
        float hpMult = CurrentRaidMinionHpMultiplier();
        foreach (QueuedBossSummon s in queuedSummons)
        {
            if (s.WhiteboxWave)
            {
                SpawnRaidWhiteboxMinions(RaidRules.WhiteboxWaveCount(raidHeroCount, monsters.Count));
                continue;
            }
            int spawnCount = RaidRules.MinionSpawnCount(s.Elite, raidHeroCount);
            for (int i = 0; i < spawnCount; i++)
            {
                Vector2 pt = FindStandableNear(ArenaMap.Spawn(2, i + UnityEngine.Random.Range(0, 3)), ArenaMap.PlayerRadius);
                var instance = Instantiate(carrier.NetworkManager.NetworkConfig.PlayerPrefab, (Vector3)pt, Quaternion.identity);
                NetworkFox bot = instance.GetComponent<NetworkFox>();
                instance.GetComponent<NetworkObject>().Spawn();
                bot.EquipAiForm(s.Png);
                bot.EnterArena(2, pt, isRaidBoss: false, healthMultiplier: hpMult);
                bot.ApplyRaidSummonVisualsRpc(s.Title ?? "", s.TintHex ?? "#8B5CF6", s.Scale, s.Bark ?? "");
            }
            if (s.Elite && raidHeroCount >= 3)
                SpawnRaidWhiteboxMinions(2);
        }
        queuedSummons.Clear();
    }

    // --- P1-4: Targeted & Smart-Default Boss Curses ---

    private List<NetworkFox> ResolveCurseTargets(List<NetworkFox> aliveHeroes, ulong[] requestedIds)
    {
        var selected = new List<NetworkFox>();
        if (requestedIds != null && requestedIds.Length > 0)
        {
            for (int i = 0; i < requestedIds.Length; i++)
            {
                NetworkFox found = aliveHeroes.Find(h => h.CombatId == requestedIds[i]);
                if (found != null && !selected.Contains(found))
                    selected.Add(found);
            }
        }
        return selected;
    }

    private static NetworkFox PickHighestHpHero(List<NetworkFox> heroes)
    {
        NetworkFox best = heroes[0];
        for (int i = 1; i < heroes.Count; i++)
            if (heroes[i].ArenaHealth > best.ArenaHealth) best = heroes[i];
        return best;
    }

    private static (NetworkFox A, NetworkFox B) PickClosestHeroPair(List<NetworkFox> heroes)
    {
        NetworkFox bestA = heroes[0], bestB = heroes[1];
        float bestDist = float.PositiveInfinity;
        for (int i = 0; i < heroes.Count; i++)
        for (int j = i + 1; j < heroes.Count; j++)
        {
            float d = (heroes[i].TrialPosition - heroes[j].TrialPosition).sqrMagnitude;
            if (d < bestDist) { bestDist = d; bestA = heroes[i]; bestB = heroes[j]; }
        }
        return (bestA, bestB);
    }

    private static (NetworkFox Low, NetworkFox High) PickLowHighHpPair(List<NetworkFox> heroes)
    {
        NetworkFox low = heroes[0], high = heroes[0];
        for (int i = 1; i < heroes.Count; i++)
        {
            if (heroes[i].ArenaHealth < low.ArenaHealth) low = heroes[i];
            if (heroes[i].ArenaHealth > high.ArenaHealth) high = heroes[i];
        }
        if (low == high && heroes.Count >= 2)
            high = heroes[0] == low ? heroes[1] : heroes[0];
        return (low, high);
    }

    private bool TryApplyBossStatus(NetworkFox bossSource, NetworkFox hero, FormMechanic effect, ulong linkedId = FormCombatWorld.NoActor)
    {
        if (hero == null || !hero.ArenaAlive || effect == null) return false;
        // P2-3: Hero CC-Shield reward absorbs 1 CC status from Boss
        if (CcStatusKinds.Contains(effect.kind ?? "") && raidHeroCcShieldClients.Remove(hero.CombatId))
        {
            CombatWorld.Flash(hero, null, false, FormVisual.cleanse, hero.TrialPosition, radius: 1.2f, duration: 0.45f);
            return false;
        }
        CombatWorld.ApplyExternalStatus(bossSource, hero.CombatId, hero.TrialPosition, effect, linkedId);
        BossStatRecord().SpellHits++;
        return true;
    }

    private void ExecuteQueuedBossCurses(double now)
    {
        var aliveHeroes = new List<NetworkFox>();
        foreach (NetworkFox p in players)
            if (p != null && p.ArenaAlive && p.ArenaTeam == 1) aliveHeroes.Add(p);
        if (aliveHeroes.Count == 0)
        {
            queuedCurses.Clear();
            queuedCustomCurses.Clear();
            return;
        }

        NetworkFox bossSource = BossSource;
        foreach (QueuedPresetCurse item in queuedCurses)
        {
            List<NetworkFox> picked = ResolveCurseTargets(aliveHeroes, item.TargetClientIds);
            List<NetworkFox> multiTargets = picked.Count > 0 ? picked : aliveHeroes;

            switch (item.Kind)
            {
                case BossCurseKind.GravityMire:
                    foreach (NetworkFox h in multiTargets)
                    {
                        TryApplyBossStatus(bossSource, h, new FormMechanic { kind = "cripple", trigger = "hit", duration = 12f });
                        TryApplyBossStatus(bossSource, h, new FormMechanic { kind = "slow", trigger = "hit", duration = 12f, strength = .25f });
                    }
                    break;
                case BossCurseKind.CorruptAntiHeal:
                    raidForbidHealthDrops = true;
                    foreach (NetworkFox h in multiTargets)
                        TryApplyBossStatus(bossSource, h, new FormMechanic { kind = "poison", trigger = "hit", duration = 3600f, interval = 5f, damage = 0f });
                    break;
                case BossCurseKind.JealousBomb:
                    ApplyPairOrSingleBomb(bossSource, aliveHeroes, picked, 6f, 2.6f, 38f);
                    break;
                case BossCurseKind.WitchBloodTax:
                    raidBloodTaxActive = true;
                    foreach (NetworkFox h in multiTargets)
                        TryApplyBossStatus(bossSource, h, new FormMechanic { kind = "vulnerable", trigger = "release", target = "self", duration = 3600f, strength = .15f });
                    break;
                case BossCurseKind.StasisOrLink:
                    if (aliveHeroes.Count >= 2)
                        ApplySoulLink(bossSource, aliveHeroes, picked, 10f, .50f);
                    else
                        TryApplyBossStatus(bossSource, picked.Count > 0 ? picked[0] : PickHighestHpHero(aliveHeroes),
                            new FormMechanic { kind = "stasis", trigger = "hit", duration = 3f });
                    break;
            }
        }
        queuedCurses.Clear();

        foreach (QueuedCustomCurse item in queuedCustomCurses)
        {
            CustomCurseSpec curse = item.Spec;
            if (curse.forbid_health_drops)
                raidForbidHealthDrops = true;
            if (curse.blood_tax)
                raidBloodTaxActive = true;

            List<NetworkFox> picked = ResolveCurseTargets(aliveHeroes, item.TargetClientIds);
            ApplyCustomCurseStatus(bossSource, aliveHeroes, picked, curse.primary_status, curse);
            if (!string.IsNullOrEmpty(curse.secondary_status) && curse.secondary_status != "none")
                ApplyCustomCurseStatus(bossSource, aliveHeroes, picked, curse.secondary_status, curse);
        }
        queuedCustomCurses.Clear();
    }

    private void ApplyPairOrSingleBomb(NetworkFox bossSource, List<NetworkFox> aliveHeroes, List<NetworkFox> picked,
        float dur, float rad, float dmg)
    {
        var targets = new List<NetworkFox>(2);
        for (int i = 0; i < picked.Count && targets.Count < 2; i++)
            targets.Add(picked[i]);
        if (targets.Count == 0)
        {
            if (aliveHeroes.Count >= 2)
            {
                var (a, b) = PickClosestHeroPair(aliveHeroes);
                targets.Add(a);
                targets.Add(b);
            }
            else targets.Add(aliveHeroes[0]);
        }
        else if (targets.Count == 1 && aliveHeroes.Count >= 2)
        {
            NetworkFox first = targets[0];
            NetworkFox closest = null;
            float best = float.PositiveInfinity;
            foreach (NetworkFox h in aliveHeroes)
            {
                if (h == first) continue;
                float d = (h.TrialPosition - first.TrialPosition).sqrMagnitude;
                if (d < best) { best = d; closest = h; }
            }
            if (closest != null) targets.Add(closest);
        }
        foreach (NetworkFox h in targets)
            TryApplyBossStatus(bossSource, h, new FormMechanic { kind = "bomb", trigger = "hit", duration = dur, radius = rad, damage = dmg });
    }

    private void ApplySoulLink(NetworkFox bossSource, List<NetworkFox> aliveHeroes, List<NetworkFox> picked,
        float dur, float str)
    {
        NetworkFox a, b;
        if (picked.Count >= 2) { a = picked[0]; b = picked[1]; }
        else if (picked.Count == 1)
        {
            a = picked[0];
            b = aliveHeroes.Find(h => h != a);
        }
        else
        {
            (a, b) = PickLowHighHpPair(aliveHeroes);
        }
        if (a == null || b == null) return;
        TryApplyBossStatus(bossSource, a, new FormMechanic { kind = "soul_link", trigger = "hit", duration = dur, strength = str }, b.CombatId);
        TryApplyBossStatus(bossSource, b, new FormMechanic { kind = "soul_link", trigger = "hit", duration = dur, strength = str }, a.CombatId);
    }

    private void ApplyCustomCurseStatus(NetworkFox bossSource, List<NetworkFox> aliveHeroes, List<NetworkFox> picked,
        string statusKind, CustomCurseSpec spec)
    {
        if (string.IsNullOrEmpty(statusKind) || statusKind == "none" || aliveHeroes.Count == 0) return;
        float dur = Mathf.Clamp(spec.duration > 0f ? spec.duration : 5f, 1.5f, 14f);
        float str = Mathf.Clamp(spec.strength > 0f ? spec.strength : .30f, .15f, .60f);
        float dmg = Mathf.Clamp(spec.damage, 0f, 40f);
        float rad = Mathf.Clamp(spec.radius > 0f ? spec.radius : 2.6f, 1.8f, 4.5f);

        if (statusKind == "soul_link" && aliveHeroes.Count >= 2)
        {
            ApplySoulLink(bossSource, aliveHeroes, picked, dur, str);
            return;
        }
        if (statusKind == "bomb")
        {
            ApplyPairOrSingleBomb(bossSource, aliveHeroes, picked, Mathf.Clamp(dur, 3f, 8f), rad, dmg > 0f ? dmg : 32f);
            return;
        }
        if (statusKind == "stasis")
        {
            NetworkFox target = picked.Count > 0 ? picked[0] : PickHighestHpHero(aliveHeroes);
            TryApplyBossStatus(bossSource, target, new FormMechanic { kind = "stasis", trigger = "hit", duration = Mathf.Clamp(dur, 1.5f, 4f) });
            return;
        }

        List<NetworkFox> targets = picked.Count > 0 ? picked : aliveHeroes;
        foreach (NetworkFox h in targets)
        {
            FormMechanic eff = BuildStatusMechanic(statusKind);
            if (statusKind is "poison" or "burn")
            {
                eff.duration = dur;
                if (dmg > 0f) eff.damage = Mathf.Clamp(dmg, 1.5f, 8f);
            }
            else if (statusKind == "vulnerable")
            {
                eff.trigger = "release";
                eff.target = "self";
                eff.duration = spec.blood_tax ? 3600f : dur;
                eff.strength = Mathf.Clamp(str, .15f, .45f);
            }
            else
            {
                eff.duration = statusKind is "freeze" or "fear" or "silence" ? Mathf.Min(dur, 3.2f) : dur;
                if (eff.strength > 0f) eff.strength = str;
                if (eff.radius > 0f) eff.radius = rad;
            }
            TryApplyBossStatus(bossSource, h, eff);
        }
    }

    internal void NotifyHeroCastInRaid(NetworkFox hero)
    {
        if (raidBloodTaxActive && hero != null && hero.ArenaTeam == 1 && hero.ArenaAlive)
        {
            float lost = hero.TakeBloodPactDamage(.07f);
            if (lost > 0f)
                ReportHit(hero, hero, null, hero.TrialPosition, hero.TrialPosition, Vector2.zero, TrialAttackStyle.DamageTick, lost);
        }
    }

    // --- Tactical Slot & Queued Item Sync ---

    private void SyncBossTacticalSlots()
    {
        if (raidBossPlayer == null || !raidBossPlayer.IsSpawned) return;
        var list = new List<BossTacticalSlot>();
        for (int i = 0; i < queuedSummons.Count; i++)
        {
            QueuedBossSummon s = queuedSummons[i];
            list.Add(new BossTacticalSlot
            {
                Id = s.Id,
                Kind = 0,
                Name = new FixedString64Bytes(string.IsNullOrWhiteSpace(s.Title) ? (s.WhiteboxWave ? "深渊杂兵潮" : "魔物召唤") : s.Title),
                Remaining = 1,
                Radius = s.WhiteboxWave ? 2.2f : (s.Elite ? 1.5f : 1.7f),
                CooldownUntil = 0d,
                IsMoving = false
            });
        }
        for (int i = 0; i < activeCalamities.Count; i++)
        {
            ActiveBossCalamity c = activeCalamities[i];
            string fk = string.IsNullOrEmpty(c.Custom.field_kind) ? "pulse" : c.Custom.field_kind;
            float rad = Mathf.Clamp((c.Custom.radius > 0f ? c.Custom.radius : 2.6f) * (1f + raidBossCalamityRadiusBonus), 1.5f, 5.8f);
            list.Add(new BossTacticalSlot
            {
                Id = c.Id,
                Kind = 1,
                Name = new FixedString64Bytes(!string.IsNullOrWhiteSpace(c.Custom.calamity_name) ? c.Custom.calamity_name : "AI天灾"),
                Remaining = (byte)Mathf.Clamp(Round.Phase == ArenaPhase.Playing ? c.RemainingCastsThisRound : c.CastsPerRound, 0, 255),
                Radius = rad,
                CooldownUntil = Round.Phase == ArenaPhase.Playing ? c.NextTick : 0d,
                IsMoving = fk == "moving"
            });
        }
        raidBossPlayer.SyncBossTacticalSlotsRpc(list.ToArray(), raidBossAutoCast);
    }

    private void SyncBossQueuedItems()
    {
        if (raidBossPlayer == null || !raidBossPlayer.IsSpawned) return;
        var items = new List<BossQueuedItem>();
        for (int i = 0; i < queuedSummons.Count; i++)
        {
            QueuedBossSummon s = queuedSummons[i];
            items.Add(new BossQueuedItem
            {
                Id = s.Id,
                Kind = 0,
                Name = new FixedString64Bytes(string.IsNullOrWhiteSpace(s.Title) ? "召唤" : s.Title),
                ManaCost = s.ManaCost,
                CanCancel = true
            });
        }
        for (int i = 0; i < activeCalamities.Count; i++)
        {
            ActiveBossCalamity c = activeCalamities[i];
            items.Add(new BossQueuedItem
            {
                Id = c.Id,
                Kind = 1,
                Name = new FixedString64Bytes(!string.IsNullOrWhiteSpace(c.Custom.calamity_name) ? c.Custom.calamity_name : "天灾"),
                ManaCost = c.ManaCost,
                CanCancel = c.QueuedRound == raidCurrentRound
            });
        }
        for (int i = 0; i < queuedCurses.Count; i++)
        {
            QueuedPresetCurse c = queuedCurses[i];
            items.Add(new BossQueuedItem
            {
                Id = c.Id,
                Kind = 2,
                Name = new FixedString64Bytes(c.Kind.ToString()),
                ManaCost = c.ManaCost,
                CanCancel = true
            });
        }
        for (int i = 0; i < queuedCustomCurses.Count; i++)
        {
            QueuedCustomCurse c = queuedCustomCurses[i];
            items.Add(new BossQueuedItem
            {
                Id = c.Id,
                Kind = 2,
                Name = new FixedString64Bytes(!string.IsNullOrWhiteSpace(c.Spec.curse_name) ? c.Spec.curse_name : "诅咒"),
                ManaCost = c.ManaCost,
                CanCancel = true
            });
        }
        raidBossPlayer.SyncBossQueuedItemsRpc(items.ToArray());
    }

    internal void SetBossAutoCast(NetworkFox sender, bool autoCast)
    {
        if (sender == null || !IsBossPlayer(sender) || Round.GameMode != ArenaGameMode.BossRaid) return;
        raidBossAutoCast = autoCast;
        if (!autoCast && carrier != null) raidBossLastActionAt = carrier.ArenaTime;
        SyncBossTacticalSlots();
    }

    internal void TryBossDeployAt(NetworkFox sender, int slotId, Vector2 worldPos, Vector2 direction)
    {
        if (sender == null || !IsBossPlayer(sender) || Round.GameMode != ArenaGameMode.BossRaid || Round.Phase != ArenaPhase.Playing)
            return;

        double now = carrier != null ? carrier.ArenaTime : 0d;
        Rect field = ArenaMap.Field;
        Vector2 clamped = new(
            Mathf.Clamp(worldPos.x, field.xMin + .75f, field.xMax - .75f),
            Mathf.Clamp(worldPos.y, field.yMin + .75f, field.yMax - .75f));

        for (int i = 0; i < queuedSummons.Count; i++)
        {
            if (queuedSummons[i].Id != slotId) continue;
            QueuedBossSummon s = queuedSummons[i];
            queuedSummons.RemoveAt(i);
            DeploySummonAt(s, clamped);
            raidLastSpellAt = now;
            raidBossLastActionAt = now;
            SyncBossTacticalSlots();
            return;
        }

        for (int i = 0; i < activeCalamities.Count; i++)
        {
            ActiveBossCalamity cal = activeCalamities[i];
            if (cal.Id != slotId) continue;
            if (cal.RemainingCastsThisRound <= 0 || now < cal.NextTick) return;
            cal.RemainingCastsThisRound--;
            cal.NextTick = now + cal.Interval;
            raidLastSpellAt = now;
            raidBossLastActionAt = now;
            FireCalamityAt(cal, clamped, direction, manual: true, now);
            SyncBossTacticalSlots();
            return;
        }
    }

    private static Vector2 FindStandableNear(Vector2 center, float radius)
    {
        if (ArenaMap.CanStand(center, radius)) return center;
        for (float ring = .55f; ring <= 6.0f; ring += .55f)
        {
            for (int step = 0; step < 12; step++)
            {
                float a = step * (Mathf.PI * 2f / 12f);
                Vector2 pt = center + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * ring;
                if (ArenaMap.CanStand(pt, radius)) return pt;
            }
        }
        return ArenaMap.Spawn(2, 0);
    }

    private void DeploySummonAt(QueuedBossSummon s, Vector2 targetCenter)
    {
        NetworkFox bossSource = BossSource;
        CombatWorld.Flash(bossSource, null, true, FormVisual.pull, targetCenter, radius: 1.8f, duration: .55f);
        float hpMult = CurrentRaidMinionHpMultiplier();

        if (s.WhiteboxWave)
        {
            int count = RaidRules.WhiteboxWaveCount(raidHeroCount, monsters.Count);
            float hp = MonsterHealth * hpMult;
            for (int i = 0; i < count; i++)
            {
                float angle = i * (Mathf.PI * 2f / Mathf.Max(1, count));
                Vector2 raw = targetCenter + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * (count > 1 ? 1.15f : 0f);
                Vector2 pt = FindStandableNear(raw, ArenaMap.MonsterRadius);
                ArenaPickupKind reward = (!raidForbidHealthDrops && i % 3 == 2) ? ArenaPickupKind.Health : ArenaPickupKind.None;
                monsters.Add(new Monster { Id = ++nextMonsterId, Position = pt, Destination = pt, Health = hp, MaxHealth = hp, Reward = reward });
            }
            nextPath = 0;
            return;
        }

        int spawnCount = RaidRules.MinionSpawnCount(s.Elite, raidHeroCount);
        for (int i = 0; i < spawnCount; i++)
        {
            float angle = i * (Mathf.PI * 2f / Mathf.Max(1, spawnCount));
            Vector2 raw = targetCenter + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * (spawnCount > 1 ? 1.25f : 0f);
            Vector2 pt = FindStandableNear(raw, ArenaMap.PlayerRadius);
            var instance = Instantiate(carrier.NetworkManager.NetworkConfig.PlayerPrefab, (Vector3)pt, Quaternion.identity);
            NetworkFox bot = instance.GetComponent<NetworkFox>();
            instance.GetComponent<NetworkObject>().Spawn();
            bot.EquipAiForm(s.Png);
            bot.EnterArena(2, pt, isRaidBoss: false, healthMultiplier: hpMult);
            bot.ApplyRaidSummonVisualsRpc(s.Title ?? "", s.TintHex ?? "#8B5CF6", s.Scale, s.Bark ?? "");
        }
        if (s.Elite && raidHeroCount >= 3)
        {
            float hp = MonsterHealth * hpMult;
            for (int i = 0; i < 2 && monsters.Count < RaidRules.RaidMonsterLimit; i++)
            {
                Vector2 pt = FindStandableNear(targetCenter + new Vector2(i == 0 ? -1.4f : 1.4f, 0f), ArenaMap.MonsterRadius);
                monsters.Add(new Monster { Id = ++nextMonsterId, Position = pt, Destination = pt, Health = hp, MaxHealth = hp, Reward = ArenaPickupKind.None });
            }
            nextPath = 0;
        }
    }

    // --- P1-5: Telegraphed Calamities (0.8s warning before impact) ---

    private void FireCalamityAt(ActiveBossCalamity cal, Vector2 targetPt, Vector2 explicitDir, bool manual, double now)
    {
        Rect field = ArenaMap.Field;
        var aliveHeroes = new List<NetworkFox>();
        foreach (NetworkFox h in players)
            if (h != null && h.ArenaAlive && h.ArenaTeam == 1) aliveHeroes.Add(h);

        string fk = string.IsNullOrEmpty(cal.Custom.field_kind) ? "pulse" : cal.Custom.field_kind;
        float rad = Mathf.Clamp((cal.Custom.radius > 0f ? cal.Custom.radius : 2.6f) * (1f + raidBossCalamityRadiusBonus), 1.5f, 5.8f);
        float dmg = Mathf.Clamp(cal.Custom.damage > 0f ? cal.Custom.damage : 20f, 8f, 36f);
        Vector2 spawnPt = targetPt;
        Vector2 dir = explicitDir.sqrMagnitude > .01f ? explicitDir.normalized : Vector2.right;

        if (fk == "moving")
        {
            if (manual)
            {
                if (explicitDir.sqrMagnitude <= .01f && aliveHeroes.Count > 0)
                {
                    NetworkFox nearest = aliveHeroes[0];
                    float best = float.MaxValue;
                    foreach (NetworkFox h in aliveHeroes)
                    {
                        float d = (h.TrialPosition - targetPt).sqrMagnitude;
                        if (d < best) { best = d; nearest = h; }
                    }
                    Vector2 toHero = nearest.TrialPosition - targetPt;
                    dir = toHero.sqrMagnitude > .05f ? toHero.normalized : Vector2.right;
                }
            }
            else
            {
                bool horizontal = UnityEngine.Random.value < .5f;
                spawnPt = horizontal
                    ? new Vector2(field.xMin + .6f, Mathf.Clamp(targetPt.y, field.yMin + 1.5f, field.yMax - 1.5f))
                    : new Vector2(Mathf.Clamp(targetPt.x, field.xMin + 1.5f, field.xMax - 1.5f), field.yMin + .6f);
                dir = horizontal ? Vector2.right : Vector2.up;
            }
        }

        // Enqueue telegraph; actual field & statuses fire after RaidRules.CalamityTelegraphSeconds (0.8s)
        pendingCalamities.Add(new PendingBossCalamity
        {
            ImpactAt = now + RaidRules.CalamityTelegraphSeconds,
            Position = spawnPt,
            Direction = dir,
            Radius = rad,
            Damage = dmg,
            FieldKind = fk,
            StatusKind = cal.Custom.status_kind ?? "none"
        });

        CombatWorld.Flash(BossSource, null, true, FormVisual.blast, spawnPt, radius: rad, duration: RaidRules.CalamityTelegraphSeconds);
        if (carrier != null)
        {
            carrier.ShowRaidTelegraphRpc(new RaidTelegraphMarker
            {
                Position = spawnPt,
                Direction = dir,
                Radius = rad,
                Duration = RaidRules.CalamityTelegraphSeconds,
                IsMoving = fk == "moving",
                Label = new FixedString64Bytes(cal.Custom.calamity_name ?? "天灾预警")
            });
        }
    }

    private void AdvancePendingCalamities(double now)
    {
        if (pendingCalamities.Count == 0) return;
        NetworkFox bossSource = BossSource;

        for (int i = pendingCalamities.Count - 1; i >= 0; i--)
        {
            PendingBossCalamity p = pendingCalamities[i];
            if (now < p.ImpactAt) continue;
            pendingCalamities.RemoveAt(i);
            raidLastSpellAt = now;

            float dur = p.FieldKind == "wave" ? .85f : p.FieldKind == "moving" ? 3.8f : 2.4f;
            CombatWorld.SpawnExternalField(bossSource,
                new FormMechanic
                {
                    kind = p.FieldKind,
                    trigger = "release",
                    radius = p.Radius,
                    damage = p.Damage,
                    interval = .55f,
                    duration = dur,
                    strength = p.FieldKind == "pull" ? .70f : .35f
                },
                p.Position, p.Direction, forcedTeam: 2);

            if (!string.IsNullOrEmpty(p.StatusKind) && p.StatusKind != "none")
            {
                float hitRadSq = (p.Radius + 0.6f) * (p.Radius + 0.6f);
                foreach (NetworkFox h in players)
                {
                    if (h == null || !h.ArenaAlive || h.ArenaTeam != 1) continue;
                    if ((h.TrialPosition - p.Position).sqrMagnitude <= hitRadSq)
                        TryApplyBossStatus(bossSource, h, BuildStatusMechanic(p.StatusKind));
                }
            }
        }
    }

    private void AdvanceBossCalamities(double now)
    {
        if (activeCalamities.Count == 0) return;
        Rect field = ArenaMap.Field;
        bool anyFired = false;

        foreach (ActiveBossCalamity cal in activeCalamities)
        {
            if (cal.RemainingCastsThisRound <= 0 || now < cal.NextTick) continue;
            cal.RemainingCastsThisRound--;
            cal.NextTick = now + cal.Interval;
            raidLastSpellAt = now;
            anyFired = true;

            Vector2 targetPt = field.center;
            var aliveHeroes = new List<NetworkFox>();
            foreach (NetworkFox h in players)
                if (h != null && h.ArenaAlive && h.ArenaTeam == 1) aliveHeroes.Add(h);
            if (aliveHeroes.Count > 0)
                targetPt = aliveHeroes[UnityEngine.Random.Range(0, aliveHeroes.Count)].TrialPosition;

            FireCalamityAt(cal, targetPt, Vector2.zero, manual: false, now);
        }
        if (anyFired) SyncBossTacticalSlots();
    }

    private static FormMechanic BuildStatusMechanic(string kind) => kind switch
    {
        "freeze" => new FormMechanic { kind = "freeze", trigger = "hit", duration = 1.4f },
        "chill" => new FormMechanic { kind = "chill", trigger = "hit", duration = 3.0f, strength = .30f },
        "tether" => new FormMechanic { kind = "tether", trigger = "hit", duration = 3.5f, radius = 3.2f },
        "silence" => new FormMechanic { kind = "silence", trigger = "hit", duration = 2.0f },
        "fear" => new FormMechanic { kind = "fear", trigger = "hit", duration = 1.6f },
        "blind" => new FormMechanic { kind = "blind", trigger = "hit", duration = 2.6f },
        "taunt" => new FormMechanic { kind = "taunt", trigger = "release", duration = 2.8f, radius = 5.0f },
        "purge" => new FormMechanic { kind = "purge", trigger = "hit" },
        "reflect" => new FormMechanic { kind = "reflect", trigger = "release", target = "self", duration = 3.0f },
        "stealth" => new FormMechanic { kind = "stealth", trigger = "release", target = "self", duration = 3.2f, strength = .25f },
        "conductive" => new FormMechanic { kind = "conductive", trigger = "hit", duration = 4.5f },
        "oiled" => new FormMechanic { kind = "oiled", trigger = "hit", duration = 4.5f },
        "thorns" => new FormMechanic { kind = "thorns", trigger = "release", target = "self", duration = 4.0f, strength = .40f },
        "soul_link" => new FormMechanic { kind = "soul_link", trigger = "hit", duration = 5.0f, strength = .50f },
        "stasis" => new FormMechanic { kind = "stasis", trigger = "release", target = "self", duration = 2.4f },
        "magnetize" => new FormMechanic { kind = "magnetize", trigger = "release", target = "self", duration = 3.5f, radius = 4.0f },
        "contagion" => new FormMechanic { kind = "contagion", trigger = "hit", duration = 5.0f, radius = 3.2f },
        "burn" => new FormMechanic { kind = "burn", trigger = "hit", duration = 2.4f, interval = .5f, damage = 4f },
        "poison" => new FormMechanic { kind = "poison", trigger = "hit", duration = 3.2f, interval = .7f, damage = 3.5f },
        "cripple" => new FormMechanic { kind = "cripple", trigger = "hit", duration = 6.0f },
        "vulnerable" => new FormMechanic { kind = "vulnerable", trigger = "release", target = "self", duration = 6.0f, strength = .25f },
        _ => new FormMechanic { kind = "slow", trigger = "hit", duration = 2.8f, strength = .30f }
    };
}
