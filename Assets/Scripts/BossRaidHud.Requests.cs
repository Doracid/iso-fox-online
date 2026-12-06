using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Networking;

internal sealed partial class BossRaidHud
{
    [Serializable]
    private sealed class HeroEvolveResponse
    {
        public string status;
        public string ai_source;
        public string ai_warning;
        public string witch_reply;
        public float spent_points;
        public int limit;
        public WorkshopDesign workshop_design;
    }

    [Serializable]
    private sealed class BossSummonResponse
    {
        public string status;
        public string ai_source;
        public string ai_warning;
        public string monster_title;
        public string tint_hex;
        public float body_scale;
        public string spawn_bark;
        public float spent_points;
        public int limit;
        public WorkshopDesign workshop_design;
    }

    [Serializable]
    private sealed class BossSpellResponse
    {
        public string status;
        public string ai_source;
        public string ai_warning;
        public string spell_type; // summon | calamity | curse
        public string spell_name;
        public int mana_cost;
        public string summary;

        // Summon fields
        public bool whitebox_wave;
        public bool elite;
        public string monster_title;
        public string tint_hex;
        public float body_scale;
        public string spawn_bark;
        public float spent_points;
        public WorkshopDesign workshop_design;

        // Calamity / Curse payloads
        public MatchArena.CustomCalamitySpec calamity;
        public MatchArena.CustomCurseSpec curse;
    }

    private IEnumerator RequestHeroEvolve(NetworkFox local, string prompt, string mode, string[] bindings, bool allowPassive, int limit)
    {
        heroBusy = true;
        heroFeedbackError = false;
        heroFeedback = "正在向魔女请求技能蓝图……";
        string currentJson = local.EquippedCombat?.workshop != null ? JsonUtility.ToJson(local.EquippedCombat.workshop) : "null";
        var sb = new StringBuilder();
        sb.Append("{\"prompt\":").Append(EscapeJson(prompt))
          .Append(",\"mode\":").Append(EscapeJson(mode))
          .Append(",\"current_design\":").Append(currentJson)
          .Append(",\"allowed_bindings\":[");
        for (int i = 0; i < bindings.Length; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append(EscapeJson(bindings[i]));
        }
        sb.Append("],\"allow_passive\":").Append(allowPassive ? "true" : "false")
          .Append(",\"skill_point_limit\":").Append(limit)
          .Append(",\"balance_tuning\":").Append(EscapeJson(WorkshopBalanceTuning.WireString))
          .Append('}');

        using UnityWebRequest req = PostJson(NetworkFox.LocalGenerationService + "/v1/raid/hero-evolve", sb.ToString());
        yield return req.SendWebRequest();
        heroBusy = false;
        if (req.result != UnityWebRequest.Result.Success)
        {
            heroFeedbackError = true;
            heroFeedback = $"魔女连接失败：{req.error}";
            yield break;
        }
        try
        {
            HeroEvolveResponse res = JsonUtility.FromJson<HeroEvolveResponse>(req.downloadHandler.text);
            if (res?.workshop_design == null)
            {
                heroFeedbackError = true;
                heroFeedback = "魔女返回了无效蓝图，请重试。";
                yield break;
            }
            res.workshop_design.UpgradeDraft();
            byte[] existingArt = null;
            if (!string.IsNullOrEmpty(local.CurrentFormId))
            {
                FormLibrary.Entry currentEntry = FormLibrary.List().Find(e => e.id == local.CurrentFormId);
                if (currentEntry != null)
                {
                    try { existingArt = FormLibrary.Read(currentEntry); } catch { existingArt = null; }
                }
            }
            byte[] png = WorkshopAtlas.Make(res.workshop_design, art: existingArt);
            local.HeroSubmitEvolvedFormServerRpc(png);
            heroFeedbackError = false;
            string diag = res.ai_source == "fallback" && !string.IsNullOrEmpty(res.ai_warning)
                ? $" [离线规则回退：{res.ai_warning}]" : "";
            heroFeedback = $"{res.witch_reply} ({res.spent_points:0.0}/{res.limit}点){diag} —— 正在等待服务器校验生效……";
        }
        catch (Exception ex)
        {
            heroFeedbackError = true;
            heroFeedback = $"蓝图打包失败：{ex.Message}";
        }
    }

    [Serializable]
    private sealed class BossArtJobReply
    {
        public string job_id;
        public string status;
        public string error;
        public string stage;
        public string route_label;
        public string png_base64;
        public string animation_mode;
        public bool configured;
        public bool workshop_pipeline;
    }

    private const int IncarnationChunkBytes = 2048;

    private IEnumerator UploadIncarnationPngChunked(NetworkFox local, byte[] png, string title, string tintHex, string bark)
    {
        if (local == null || !local.IsSpawned || png == null || png.Length == 0) yield break;
        local.BeginBossIncarnationUploadServerRpc(
            png.Length,
            new FixedString64Bytes(title ?? "深渊魔王真身"),
            new FixedString32Bytes(tintHex ?? "#A855F7"),
            new FixedString128Bytes(bark ?? "魔王真身降临！"));
        for (int offset = 0; offset < png.Length && local != null && local.IsSpawned; offset += IncarnationChunkBytes)
        {
            int size = Math.Min(IncarnationChunkBytes, png.Length - offset);
            var part = new byte[size];
            Buffer.BlockCopy(png, offset, part, 0, size);
            local.UploadBossIncarnationChunkServerRpc(offset, part);
            yield return null;
        }
    }

    // P1-1: Final-round Boss Incarnation builder — generates BOTH skills (/v1/raid/boss-summon) AND 30-frame pixel-art appearance (/v1/workshop/forms)
    private IEnumerator RequestBossIncarnation(NetworkFox local, ArenaRound round, string prompt)
    {
        bossBusy = true;
        bossFeedbackError = false;
        bossFeedback = "第 1/2 步：正在根据提示词生成魔王真身技能蓝图……";
        int limit = RaidRules.SummonPointLimit(elite: true, round.HeroCount);
        string body = "{\"prompt\":" + EscapeJson(prompt)
            + ",\"tier\":\"elite\",\"skill_point_limit\":" + limit
            + ",\"max_slots\":4,\"balance_tuning\":" + EscapeJson(WorkshopBalanceTuning.WireString) + "}";

        using UnityWebRequest req = PostJson(NetworkFox.LocalGenerationService + "/v1/raid/boss-summon", body);
        yield return req.SendWebRequest();
        if (req.result != UnityWebRequest.Result.Success)
        {
            bossBusy = false;
            SetBossError($"真身技能生成失败：{req.error}");
            yield break;
        }

        BossSummonResponse res = null;
        try { res = JsonUtility.FromJson<BossSummonResponse>(req.downloadHandler.text); } catch { }
        if (res?.workshop_design == null)
        {
            bossBusy = false;
            SetBossError("AI 返回的真身技能蓝图无效，请重试。");
            yield break;
        }

        string title = !string.IsNullOrWhiteSpace(res.monster_title) ? res.monster_title : "深渊魔王真身";
        string tint = !string.IsNullOrWhiteSpace(res.tint_hex) ? res.tint_hex : "#A855F7";
        string bark = !string.IsNullOrWhiteSpace(res.spawn_bark) ? res.spawn_bark : "最终轮！直面深渊魔王真身吧！";

        // Immediately lock in skills (whitebox fallback) so even if prep ends early, custom skills are already active
        byte[] skillOnlyPng = null;
        try
        {
            res.workshop_design.UpgradeDraft();
            skillOnlyPng = WorkshopAtlas.Make(res.workshop_design, art: null);
        }
        catch (Exception ex)
        {
            bossBusy = false;
            SetBossError($"真身技能打包失败：{ex.Message}");
            yield break;
        }
        yield return StartCoroutine(UploadIncarnationPngChunked(local, skillOnlyPng, title, tint, bark));
        bossIncarnationPrompt = "";

        // Step 2: Generate full 30-frame pixel-art appearance via /v1/workshop/forms if drawing model is configured
        bossFeedbackError = false;
        bossFeedback = $"技能已就绪（{res.spent_points:0.0}/{limit}点）！第 2/2 步：正在检查并绘制魔王真身外观……";

        bool drawingReady = false;
        using (var healthReq = UnityWebRequest.Get(NetworkFox.LocalGenerationService + "/health"))
        {
            healthReq.timeout = 8;
            yield return healthReq.SendWebRequest();
            if (healthReq.result == UnityWebRequest.Result.Success)
            {
                try
                {
                    var h = JsonUtility.FromJson<BossArtJobReply>(healthReq.downloadHandler.text);
                    drawingReady = h != null && h.configured;
                }
                catch { }
            }
        }

        if (!drawingReady)
        {
            bossBusy = false;
            bossFeedbackError = false;
            bossFeedback = $"魔王真身「{title}」技能已就绪（{res.spent_points:0.0}/{limit}点；本机未配置绘图模型，将使用默认外观降临）。";
            yield break;
        }

        string appearance = !string.IsNullOrWhiteSpace(res.workshop_design.appearance) ? res.workshop_design.appearance : prompt;
        string artJson = "{\"description\":" + EscapeJson(prompt)
            + ",\"room_workshop\":true,\"workshop\":{\"name\":" + EscapeJson(title)
            + ",\"appearance\":" + EscapeJson(appearance) + "}}";

        string jobId = null;
        using (UnityWebRequest artSubmit = PostJson(NetworkFox.LocalGenerationService + "/v1/workshop/forms", artJson))
        {
            artSubmit.timeout = 20;
            yield return artSubmit.SendWebRequest();
            if (artSubmit.result == UnityWebRequest.Result.Success)
            {
                try
                {
                    var ack = JsonUtility.FromJson<BossArtJobReply>(artSubmit.downloadHandler.text);
                    jobId = ack?.job_id;
                    if (!string.IsNullOrWhiteSpace(ack?.route_label))
                        bossFeedback = $"技能已就绪！正在绘制魔王真身外观（{ack.route_label}）……";
                }
                catch { }
            }
        }

        if (string.IsNullOrEmpty(jobId))
        {
            bossBusy = false;
            bossFeedbackError = false;
            bossFeedback = $"魔王真身「{title}」技能已就绪（外观绘制提交失败，将使用默认外观降临）。";
            yield break;
        }

        // Poll /v1/workshop/jobs/{jobId} while still in RaidPrep (up to 180s)
        float deadline = Time.unscaledTime + 180f;
        while (Time.unscaledTime < deadline && arena != null && arena.Round.Phase == ArenaPhase.RaidPrep)
        {
            yield return new WaitForSecondsRealtime(1.5f);
            if (arena == null || arena.Round.Phase != ArenaPhase.RaidPrep) break;

            using var poll = UnityWebRequest.Get(NetworkFox.LocalGenerationService + "/v1/workshop/jobs/" + jobId);
            poll.timeout = 12;
            yield return poll.SendWebRequest();
            if (poll.result != UnityWebRequest.Result.Success) continue;

            BossArtJobReply reply = null;
            try { reply = JsonUtility.FromJson<BossArtJobReply>(poll.downloadHandler.text); } catch { }
            if (reply == null) continue;

            if (reply.status == "failed")
            {
                bossBusy = false;
                bossFeedbackError = false;
                bossFeedback = $"魔王真身「{title}」技能已就绪（外观绘制失败：{reply.error}，将使用默认外观）。";
                yield break;
            }
            if (reply.status == "ready" && !string.IsNullOrEmpty(reply.png_base64))
            {
                byte[] fullPng = null;
                try
                {
                    byte[] artBytes = Convert.FromBase64String(reply.png_base64);
                    if (FormAtlas.ValidHeader(artBytes))
                        fullPng = WorkshopAtlas.Make(res.workshop_design, art: artBytes);
                }
                catch { fullPng = null; }

                if (fullPng != null)
                {
                    bossFeedback = $"魔王真身外观绘制完成！正在同步图集（{fullPng.Length / 1024}KB）……";
                    yield return StartCoroutine(UploadIncarnationPngChunked(local, fullPng, title, "#FFFFFF", bark));
                }
                bossBusy = false;
                yield break;
            }
            if (!string.IsNullOrWhiteSpace(reply.stage))
                bossFeedback = $"技能已就绪！绘制魔王真身外观中：{reply.stage}";
        }

        bossBusy = false;
    }

    private IEnumerator RequestBossSpell(NetworkFox local, ArenaRound round, string prompt)
    {
        bossBusy = true;
        bossFeedbackError = false;
        bossFeedback = "AI 正在解析魔王指令、编译机制与评估耗蓝……";
        int heroCount = RaidRules.ClampHeroCount(round.HeroCount);
        string body = "{\"prompt\":" + EscapeJson(prompt)
            + ",\"hero_count\":" + heroCount
            + ",\"balance_tuning\":" + EscapeJson(WorkshopBalanceTuning.WireString) + "}";

        using UnityWebRequest req = PostJson(NetworkFox.LocalGenerationService + "/v1/raid/boss-spell", body);
        yield return req.SendWebRequest();
        bossBusy = false;
        if (req.result != UnityWebRequest.Result.Success)
        {
            SetBossError($"魔王法典服务连接失败：{req.error}");
            yield break;
        }

        BossSpellResponse res = null;
        try { res = JsonUtility.FromJson<BossSpellResponse>(req.downloadHandler.text); } catch { }
        if (res == null || string.IsNullOrEmpty(res.spell_type))
        {
            SetBossError("AI 返回的法术蓝图无效，请换一句描述重试。");
            yield break;
        }

        string spellName = !string.IsNullOrWhiteSpace(res.spell_name) ? res.spell_name : "深渊法术";
        string typeTag = res.spell_type switch { "summon" => "召唤", "curse" => "诅咒", _ => "天灾" };
        int needMana = Mathf.Clamp(res.mana_cost > 0 ? res.mana_cost : 4, 2, 10);
        byte liveMana = arena != null ? arena.Round.BossMana : round.BossMana;
        if (liveMana < needMana)
        {
            SetBossError($"[{typeTag}]「{spellName}」预计需要 {needMana} 点法力（当前仅 {liveMana} 点）—— 法力不足！");
            yield break;
        }

        try
        {
            if (res.spell_type == "summon")
            {
                if (res.whitebox_wave || res.workshop_design == null
                    || res.workshop_design.nodes == null || res.workshop_design.nodes.Count == 0)
                {
                    local.BossSummonWaveServerRpc();
                }
                else
                {
                    res.workshop_design.UpgradeDraft();
                    byte[] png = WorkshopAtlas.Make(res.workshop_design, art: null);
                    local.BossSummonAiServerRpc(res.elite, png,
                        new FixedString64Bytes(res.monster_title ?? spellName),
                        new FixedString32Bytes(res.tint_hex ?? (res.elite ? "#8B5CF6" : "#EF4444")),
                        res.body_scale > .2f ? res.body_scale : (res.elite ? 1.45f : 1f),
                        new FixedString128Bytes(res.spawn_bark ?? ""),
                        (byte)needMana);
                }
            }
            else if (res.spell_type == "curse")
            {
                MatchArena.CustomCurseSpec curseSpec = res.curse;
                curseSpec.curse_name = !string.IsNullOrWhiteSpace(curseSpec.curse_name) ? curseSpec.curse_name : spellName;
                curseSpec.mana_cost = needMana;
                string compactJson = JsonUtility.ToJson(curseSpec);
                ulong[] targets = selectedCurseTargets.Count > 0 ? new List<ulong>(selectedCurseTargets).ToArray() : null;
                local.BossCastCustomCurseServerRpc(
                    new FixedString512Bytes(compactJson.Length > 500 ? compactJson.Substring(0, 500) : compactJson),
                    targets);
            }
            else
            {
                MatchArena.CustomCalamitySpec calSpec = res.calamity;
                calSpec.calamity_name = !string.IsNullOrWhiteSpace(calSpec.calamity_name) ? calSpec.calamity_name : spellName;
                calSpec.mana_cost = needMana;
                string compactJson = JsonUtility.ToJson(calSpec);
                local.BossCastCalamityServerRpc((byte)BossCalamityKind.CustomAi,
                    new FixedString512Bytes(compactJson.Length > 500 ? compactJson.Substring(0, 500) : compactJson));
            }

            bossSpellPrompt = "";
            bossFeedbackError = false;
            string diag = res.ai_source == "fallback" && !string.IsNullOrEmpty(res.ai_warning)
                ? $" [离线规则回退：{res.ai_warning}]" : "";
            bossFeedback = $"已提交 [{typeTag}]「{spellName}」（{res.summary}）{diag}，等待服务器确认……";
        }
        catch (Exception ex)
        {
            SetBossError($"法术打包失败：{ex.Message}");
        }
    }

    private static UnityWebRequest PostJson(string url, string json)
    {
        var req = new UnityWebRequest(url, "POST");
        req.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(json));
        req.downloadHandler = new DownloadHandlerBuffer();
        req.SetRequestHeader("Content-Type", "application/json; charset=utf-8");
        string token = Environment.GetEnvironmentVariable("AI_SERVICE_TOKEN");
        if (!string.IsNullOrEmpty(token))
            req.SetRequestHeader("Authorization", "Bearer " + token);
        req.timeout = 32;
        return req;
    }

    private static string EscapeJson(string s)
    {
        if (s == null) return "\"\"";
        return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", " ").Replace("\r", " ") + "\"";
    }
}
