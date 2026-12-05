// Isolated Unity tests: -executeMethod AiOpeningValidation.Run (2v2), or .RunSolo (1v1).
// Keep actual spawn positions and initial full health; never warp enemies into the AI's vision.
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
public static class AiOpeningValidation
{
    private static Vector2 Portal => (Vector2)typeof(NetworkFox).Assembly.GetType("ArenaMap")
        .GetField("Portal", Flags).GetValue(null);
    private const string Key = "IsoFox.AiOpeningValidation";
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static readonly List<string> checks = new();
    private static readonly Dictionary<NetworkFox, Vector2> initial = new();
    private static FoxRoom room;
    private static object arena;
    private static NetworkFox human;
    private static NetworkFox[] bots;
    private static int phase;
    private static double started, since;
    private static object Get(object obj, string name) => obj.GetType().GetProperty(name, Flags)?.GetValue(obj)
        ?? obj.GetType().GetField(name, Flags)?.GetValue(obj);
    private static T Get<T>(object obj, string name) => (T)Get(obj, name);
    private static void Set(object obj, string name, object value) => obj.GetType().GetField(name, Flags).SetValue(obj, value);
    private static object Call(object obj, string name, params object[] args) => obj.GetType().GetMethod(name, Flags).Invoke(obj, args);
    private static NetworkFox[] Players() => ((IEnumerable)Get(arena, "Players")).Cast<NetworkFox>().ToArray();
    private static Vector2 Position(NetworkFox player) => Get<Vector2>(player, "TrialPosition");
    private static void Assert(bool condition, string message)
    { if (!condition) throw new Exception(message); checks.Add("PASS: " + message); }
    static AiOpeningValidation()
    {
        if (SessionState.GetBool(Key, false))
        { started = EditorApplication.timeSinceStartup; EditorApplication.update += Tick; }
    }
    public static void Run() => Begin(3);
    public static void RunSolo() => Begin(0);
    private static void Begin(int count)
    {
        SessionState.SetInt(Key + ".Count", count); SessionState.SetBool(Key, true);
        EditorSceneManager.OpenScene("Assets/Scenes/Online.unity"); EditorApplication.EnterPlaymode();
    }
    private static void Tick()
    {
        try
        {
            double now = EditorApplication.timeSinceStartup;
            if (now - started > 50d) throw new Exception("Opening validation timeout at phase " + phase);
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
                human = Players()[0];
                for (int i = 0; i < SessionState.GetInt(Key + ".Count", 3); i++) Call(room, "AddAiPlayer");
                Call(human, "Warp", Portal); phase = 2;
            }
            else if (phase == 2 && Get<bool>(arena, "Playing"))
            {
                human.enabled = false;
                bots = Players().Where(p => Get<bool>(p, "IsAiPlayer")).ToArray();
                Set(arena, "nextWave", Get<double>(human, "ArenaTime") + 120d);
                foreach (NetworkFox bot in bots)
                {
                    initial.Add(bot, Position(bot)); bot.enabled = false;
                    Set(bot, "aiNextThink", 0d); Call(bot, "UpdateAiPlayer");
                }
                Assert(bots.All(p => Get<NetworkFox>(p, "aiTarget") == null),
                    "At unmodified spawn positions every enemy is outside vision or behind cover");
                Assert(bots.All(p => Get(p, "aiGoal").ToString() == "Search"),
                    "All healthy opening AI select Search instead of standing idle");
                Assert(bots.All(p => Get<byte>(p, "pendingInput") != 4),
                    "Every opening AI submits real movement input without needing a player to approach");
                foreach (NetworkFox bot in bots) bot.enabled = true;
                since = now; phase = 3;
            }
            else if (phase == 3)
            {
                if (bots.Any(p => Vector2.Distance(initial[p], Position(p)) < 2f) && now - since < 4d) return;
                Assert(bots.All(p => Vector2.Distance(initial[p], Position(p)) >= 2f),
                    "All AI actually leave their spawn positions within four seconds");
                phase = 4;
            }
            else if (phase == 4)
            {
                NetworkFox found = bots.FirstOrDefault(p => Get<NetworkFox>(p, "aiTarget") != null);
                if (found == null && now - since < 14d) return;
                Assert(found != null, "Public-map search leads to finding a real enemy, even when the human remains stationary at spawn");
                NetworkFox target = Get<NetworkFox>(found, "aiTarget");
                float vision = Get<float>(Get(found, "aiBalance"), "vision");
                Assert(Vector2.Distance(Position(found), Position(target)) <= vision + .5f,
                    "Search transitions to combat through finite vision, without full-map enemy tracking");
                Assert(Get(found, "aiGoal").ToString() != "Search", "Discovering an enemy ends the search task");
                Call(arena, "ReturnToLobby"); room.Leave(); Finish(null);
            }
        }
        catch (Exception error) { Finish(error); }
    }
    private static void Finish(Exception error)
    {
        Directory.CreateDirectory("Logs");
        string mode = SessionState.GetInt(Key + ".Count", 3) == 0 ? "solo" : "2v2";
        File.WriteAllText("Logs/ai-opening-" + mode + "-validation.txt", string.Join("\n", checks)
            + (error == null ? "\nALL PASSED\n" : "\nFAILED: " + error));
        SessionState.SetBool(Key, false); EditorApplication.update -= Tick;
        if (error != null) Debug.LogException(error);
        EditorApplication.Exit(error == null ? 0 : 1);
    }
}
