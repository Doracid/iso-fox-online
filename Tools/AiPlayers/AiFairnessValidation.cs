// Isolated Unity test: -executeMethod AiFairnessValidation.Run
// Fires real arena projectiles at moving AI; never disables hitboxes or modifies received damage.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

[InitializeOnLoad]
public static class AiFairnessValidation
{
    private static Vector2 Portal => (Vector2)typeof(NetworkFox).Assembly.GetType("ArenaMap")
        .GetField("Portal", Flags).GetValue(null);
    private const string Key = "IsoFox.AiFairnessValidation";
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly List<string> checks = new();
    private static readonly List<string> trials = new();
    private static object arena;
    private static FoxRoom room;
    private static NetworkFox human, bot;
    private static int phase, trial, fastHits, slowHits, burstHits, baselineHits, earlyDodgeCount;
    private static float healthBefore;
    private static int dodgesBefore;
    private static double started, firedAt;
    private static object Get(object obj, string name) => obj.GetType().GetProperty(name, Flags)?.GetValue(obj)
        ?? obj.GetType().GetField(name, Flags)?.GetValue(obj);
    private static T Get<T>(object obj, string name) => (T)Get(obj, name);
    private static void Set(object obj, string name, object value) => obj.GetType().GetField(name, Flags).SetValue(obj, value);
    private static object Call(object obj, string name, params object[] values) => obj.GetType().GetMethod(name, Flags).Invoke(obj, values);
    private static NetworkFox[] Players() => ((IEnumerable)Get(arena, "Players")).Cast<NetworkFox>().ToArray();
    private static void Assert(bool condition, string message)
    { if (!condition) throw new Exception(message); checks.Add("PASS: " + message); }
    static AiFairnessValidation()
    {
        if (SessionState.GetBool(Key, false))
        { started = EditorApplication.timeSinceStartup; EditorApplication.update += Tick; }
    }
    public static void Run()
    {
        SessionState.SetBool(Key, true);
        EditorSceneManager.OpenScene("Assets/Scenes/Online.unity");
        EditorApplication.EnterPlaymode();
    }
    private static void BeginTrial()
    {
        int matchedTrial = trial >= 48 ? trial - 48 : trial;
        bool baseline = trial >= 48;
        bool fast = trial < 24 || baseline;
        UnityEngine.Random.InitState(7300 + matchedTrial);
        object balance = Get(bot, "aiBalance");
        Set(balance, "reactionDelay", baseline ? 0f : .32f);
        Set(balance, "thinkMin", baseline ? .10f : .18f); Set(balance, "thinkMax", baseline ? .10f : .26f);
        Set(balance, "projectileVision", baseline ? 12f : 8f);
        Set(balance, "projectilePrediction", baseline ? .45f : .22f);
        Set(balance, "movementHold", baseline ? 0f : .42f);
        Set(balance, "projectileDodgeChance", baseline ? 1f : .45f);
        Set(balance, "dodgeInterval", baseline ? 1.2f : 2.2f); Set(balance, "mobilityInterval", baseline ? 4.5f : 5.5f);
        ((IList)Get(arena, "shots")).Clear(); ((IList)Get(arena, "monsters")).Clear();
        Call(Get(arena, "Pickups"), "Clear");
        Call(bot, "ResetArenaActions"); Call(bot, "HealInArena", 1000f);
        Call(human, "ResetArenaActions"); Call(human, "HealInArena", 1000f);
        Call(bot, "Warp", new Vector2(108, 120));
        float distance = fast ? new[] { 5f, 7f, 9f }[matchedTrial % 3] : 8f;
        Call(human, "Warp", new Vector2(108 + distance, 120));
        Set(bot, "aiGoal", Enum.Parse(Get(bot, "aiGoal").GetType(), "Fight"));
        Set(bot, "aiGoalSince", 0d); Set(bot, "aiNextThink", 0d); Set(bot, "aiSteerUntil", 0d);
        Set(bot, "aiSteering", Vector2.zero); Set(bot, "aiLastHealth", Get<float>(bot, "ArenaHealth"));
        Set(bot, "aiProjectileResponseUntil", 0d); Set(bot, "aiAttackWindupUntil", 0d);
        Set(bot, "aiHurtUntil", 0d); Set(bot, "aiRetreating", false); Set(bot, "aiNextDodge", 0d);
        Set(bot, "aiNextAttack", Time.unscaledTimeAsDouble + 10d);
        Set(bot, "aiNextMobilityDodge", trial % 2 == 0 ? 0d : Time.unscaledTimeAsDouble + 10d);
        Call(Get(bot, "aiPerception"), "Clear");
        object availability = Get(bot, "dodgeAvailability");
        availability.GetType().GetProperty("Value", Flags).SetValue(availability, Activator.CreateInstance(Get(bot, "DodgeStatus").GetType()));
        healthBefore = Get<float>(bot, "ArenaHealth");
        dodgesBefore = Get<int>(bot, "aiProjectileDodgeCount");
        Type attackType = typeof(NetworkFox).Assembly.GetType("FormAttack");
        object skill = Activator.CreateInstance(attackType);
        Set(skill, "enabled", true); Set(skill, "speed", fast ? 40f : 10f);
        Set(skill, "damage", 8f); Set(skill, "radius", .12f); Set(skill, "limitedRange", true); Set(skill, "distance", 12f);
        Vector2 origin = Get<Vector2>(human, "TrialPosition");
        Call(arena, "Fire", human, skill, (byte)0, origin, Vector2.left);
        if (trial >= 36 && trial < 48)
        {
            Call(arena, "Fire", human, skill, (byte)0, origin + Vector2.up * .4f, Vector2.left);
            Call(arena, "Fire", human, skill, (byte)0, origin - Vector2.up * .4f, Vector2.left);
        }
        firedAt = Time.unscaledTimeAsDouble;
        bot.enabled = true;
    }
    private static void Tick()
    {
        try
        {
            if (EditorApplication.timeSinceStartup - started > 110d) throw new Exception("Fairness validation timeout at trial " + trial);
            if (!EditorApplication.isPlaying) return;
            if (phase == 0)
            {
                room = UnityEngine.Object.FindFirstObjectByType<FoxRoom>();
                if (room == null) return;
                arena = room.GetComponent(typeof(NetworkFox).Assembly.GetType("MatchArena"));
                room.Create(FoxRoom.Mode.Direct); phase = 1;
            }
            else if (phase == 1 && room.State == FoxRoom.Stage.InRoom && Players().Length == 1)
            {
                human = Players()[0]; Call(human, "Warp", Portal); phase = 2;
            }
            else if (phase == 2 && Get<bool>(arena, "Playing"))
            {
                bot = Players().Single(p => Get<bool>(p, "IsAiPlayer")); human.enabled = false;
                Set(arena, "nextWave", Get<double>(bot, "ArenaTime") + 150d);
                BeginTrial(); phase = 3;
            }
            else if (phase == 3)
            {
                float elapsed = (float)(Time.unscaledTimeAsDouble - firedAt);
                if (trial < 48 && elapsed < .32f && Get<int>(bot, "aiProjectileDodgeCount") > dodgesBefore) earlyDodgeCount++;
                if (elapsed < (trial < 24 || trial >= 48 ? .6f : 1.3f)) return;
                bot.enabled = false;
                bool hit = Get<float>(bot, "ArenaHealth") < healthBefore;
                if (hit) { if (trial < 24) fastHits++; else if (trial < 36) slowHits++; else if (trial < 48) burstHits++; else baselineHits++; }
                trials.Add($"trial={trial}, group={(trial < 24 ? "fast" : trial < 36 ? "slow" : trial < 48 ? "burst" : "baseline-fast")}, hit={hit}, HP={Get<float>(bot, "ArenaHealth")}, dodges={Get<int>(bot, "aiDodgeCount")}");
                trial++;
                if (trial < 72) { BeginTrial(); return; }
                Assert(earlyDodgeCount == 0, "Projectile dodges never occur inside the 0.32-second reaction window");
                Assert(fastHits >= 10, $"Normally aimed fast shots remain hittable: {fastHits}/24 real hits with proactive dodges enabled in half the trials");
                Assert(burstHits >= 3, $"A three-shot spread can still punish AI movement: {burstHits}/12 real hits");
                Assert(Get<int>(bot, "aiHistoryCount") > 0, "Utility choices and task stages are recorded for decision review");
                checks.Add($"MEASURED: normal fast={fastHits}/24, slow={slowHits}/12, burst={burstHits}/12; no-delay/always-dodge fast={baselineHits}/24 (matched seeds and real physics)");
                Call(arena, "ReturnToLobby"); room.Leave(); Finish(null);
            }
        }
        catch (Exception error) { Finish(error); }
    }
    private static void Finish(Exception error)
    {
        Directory.CreateDirectory("Logs");
        File.WriteAllText("Logs/ai-fairness-validation.txt", string.Join("\n", checks) + "\n" + string.Join("\n", trials)
            + (error == null ? "\nALL PASSED\n" : "\nFAILED: " + error));
        SessionState.SetBool(Key, false); EditorApplication.update -= Tick;
        if (error != null) Debug.LogException(error);
        EditorApplication.Exit(error == null ? 0 : 1);
    }
}
