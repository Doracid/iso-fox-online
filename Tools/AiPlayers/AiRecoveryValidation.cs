// Isolated Unity integration test: -executeMethod AiRecoveryValidation.Run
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
public static class AiRecoveryValidation
{
    private static Vector2 Portal => (Vector2)typeof(NetworkFox).Assembly.GetType("ArenaMap")
        .GetField("Portal", Flags).GetValue(null);
    private const string Key = "IsoFox.AiRecoveryValidation";
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static readonly List<string> checks = new();
    private static FoxRoom room;
    private static object arena, monster;
    private static NetworkFox human, bot;
    private static int phase;
    private static double started, since;
    private static float healthAtDeath;
    private static object Get(object obj, string name) => obj.GetType().GetProperty(name, Flags)?.GetValue(obj)
        ?? obj.GetType().GetField(name, Flags)?.GetValue(obj);
    private static T Get<T>(object obj, string name) => (T)Get(obj, name);
    private static void Set(object obj, string name, object value) => obj.GetType().GetField(name, Flags).SetValue(obj, value);
    private static object Call(object obj, string name, params object[] args) => obj.GetType().GetMethod(name, Flags).Invoke(obj, args);
    private static NetworkFox[] Players() => ((IEnumerable)Get(arena, "Players")).Cast<NetworkFox>().ToArray();
    private static void Assert(bool condition, string message)
    { if (!condition) throw new Exception(message); checks.Add("PASS: " + message); }
    static AiRecoveryValidation()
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
    private static void Tick()
    {
        try
        {
            double now = EditorApplication.timeSinceStartup;
            if (now - started > 60d) throw new Exception("Recovery validation timeout, phase " + phase);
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
                bot = Players().Single(p => Get<bool>(p, "IsAiPlayer"));
                human.enabled = false; bot.enabled = false;
                Call(human, "Warp", new Vector2(113.5f, 120));
                Call(bot, "Warp", new Vector2(108, 120));
                Set(arena, "nextWave", Get<double>(bot, "ArenaTime") + 120d);
                ((IList)Get(arena, "monsters")).Clear(); Call(Get(arena, "Pickups"), "Clear");
                Call(bot, "ResetArenaActions");
                Call(bot, "TakeArenaDamage", 85f, Vector2.zero, 0f, true, false, 1f);
                Set(bot, "trialHitStopUntil", 0d); Set(bot, "aiNextThink", 0d);
                Set(bot, "aiNextAttack", 0d); Set(bot, "aiAttackWindupUntil", 0d);
                Type type = arena.GetType().GetNestedType("Monster", Flags);
                monster = Activator.CreateInstance(type, true);
                Set(monster, "Reward", Enum.Parse(type.GetField("Reward", Flags).FieldType, "Health"));
                Set(monster, "Id", 2101u); Set(monster, "Position", new Vector2(103.5f, 120));
                Set(monster, "Destination", new Vector2(108, 120));
                ((IList)Get(arena, "monsters")).Add(monster);
                Call(bot, "UpdateAiPlayer");
                Assert(Get<float>(bot, "ArenaHealth") == 15f, "The scenario begins at 15% health with no existing health pack");
                Assert(Get(bot, "aiIntent").ToString() == "Counter" && Get<uint>(bot, "aiRecoveryMonsterId") == 2101u,
                    "Critical AI proactively selects a full-health monster 4.5 meters away despite an enemy player 5.5 meters away");
                byte input = Get<byte>(bot, "pendingInput");
                Vector2 movement = PlayerMovement.ToPlaneDirection(new Vector2(input % 3 - 1, input / 3 - 1));
                Assert(movement.x < -.5f, "Recovery movement approaches the chosen monster rather than escaping from it");
                bot.enabled = true; since = now; phase = 3;
            }
            else if (phase == 3)
            {
                float hp = Get<float>(monster, "Health");
                if (hp > 0f && now - since < 20d) return;
                Assert(hp <= 0f && Get<bool>(bot, "ArenaAlive"),
                    $"AI autonomously reaches and kills the monster while remaining alive (monster HP={hp}, bot HP={Get<float>(bot, "ArenaHealth")})");
                object packs = Get(arena, "Pickups");
                Assert(Get<int>(packs, "Count") == 1, "The actual killed monster creates a health pack through the normal drop code");
                healthAtDeath = Get<float>(bot, "ArenaHealth");
                Set(bot, "aiNextThink", 0d); Call(bot, "UpdateAiPlayer");
                Assert(Get(bot, "aiIntent").ToString() == "Heal", "AI immediately switches from its killed target to the newly dropped pack");
                bot.enabled = true; since = now; phase = 4;
            }
            else if (phase == 4)
            {
                if (Get<float>(bot, "ArenaHealth") < healthAtDeath + 19f && now - since < 6d) return;
                Assert(Get<float>(bot, "ArenaHealth") >= healthAtDeath + 19f,
                    $"Monster farming ends in actual health recovery (before pickup={healthAtDeath}, after={Get<float>(bot, "ArenaHealth")})");
                Assert(Get<int>(Get(arena, "Pickups"), "Count") == 0, "The dropped pack is consumed by the normal pickup system");
                Call(arena, "ReturnToLobby"); room.Leave(); Finish(null);
            }
        }
        catch (Exception error) { Finish(error); }
    }
    private static void Finish(Exception error)
    {
        Directory.CreateDirectory("Logs");
        File.WriteAllText("Logs/ai-recovery-validation.txt", string.Join("\n", checks)
            + (error == null ? "\nALL PASSED\n" : "\nFAILED: " + error));
        SessionState.SetBool(Key, false); EditorApplication.update -= Tick;
        if (error != null) Debug.LogException(error);
        EditorApplication.Exit(error == null ? 0 : 1);
    }
}
