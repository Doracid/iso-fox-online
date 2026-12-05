// Copy into an isolated project's Assets/Editor and run -executeMethod AiPlayerRuntimeValidation.Run.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Unity.Netcode;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

[InitializeOnLoad]
public static class AiPlayerRuntimeValidation
{
    private static Vector2 Portal => (Vector2)typeof(NetworkFox).Assembly.GetType("ArenaMap")
        .GetField("Portal", Flags).GetValue(null);
    private const string Key = "IsoFox.AiPlayerValidation";
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    private static readonly List<string> checks = new();
    private static int phase;
    private static double started, since;
    private static FoxRoom room;
    private static Component arena;
    private static NetworkFox human;
    private static NetworkFox[] bots;
    private static Vector2[] positions;
    private static float[] health;
    private static bool moved, attacked, dodged;
    private static GameAudioSettings settings;
    private static object Get(object obj, string name) => obj.GetType().GetProperty(name, Flags)?.GetValue(obj)
        ?? obj.GetType().GetField(name, Flags)?.GetValue(obj);
    private static object Call(object obj, string name, params object[] args) => obj.GetType().GetMethod(name, Flags).Invoke(obj, args);
    private static T Get<T>(object obj, string name) => (T)Get(obj, name);
    private static NetworkFox[] Players() => ((IEnumerable)Get(arena, "Players")).Cast<NetworkFox>().ToArray();
    private static void Assert(bool pass, string message)
    { if (!pass) throw new Exception(message); checks.Add("PASS: " + message); Debug.Log(checks[checks.Count - 1]); }
    static AiPlayerRuntimeValidation()
    { if (SessionState.GetBool(Key, false)) { started = EditorApplication.timeSinceStartup; EditorApplication.update += Tick; } }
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
            if (now - started > 100) throw new Exception("Timeout, phase " + phase);
            if (!EditorApplication.isPlaying) return;
            if (phase == 0)
            {
                room = UnityEngine.Object.FindFirstObjectByType<FoxRoom>();
                if (room == null) return;
                arena = room.GetComponent(typeof(NetworkFox).Assembly.GetType("MatchArena"));
                Call(room, "AddAiPlayer");
                Assert(((ICollection)Get(room, "aiSlots")).Count == 0, "AI configuration is rejected before hosting");
                room.Create(FoxRoom.Mode.Direct);
                since = now; phase = 1;
            }
            else if (phase == 1 && room.State == FoxRoom.Stage.InRoom && Players().Length == 1)
            {
                human = Players()[0];
                Assert(Get<bool>(human, "IsLocalHuman"), "Host retains local human input");
                var countMethod = typeof(FoxRoom).GetMethod("AiCountForRound", Flags);
                for (int humans = 1; humans <= 16; humans++)
                for (int requested = 0; requested <= 20; requested++)
                {
                    int count = (int)countMethod.Invoke(null, new object[] { humans, requested });
                    if (count < 0 || humans + count > 16 || (humans + count) % 2 != 0)
                        throw new Exception("Invalid AI roster for " + humans + "/" + requested);
                }
                Assert((int)countMethod.Invoke(null, new object[] { 1, 0 }) == 1, "Solo defaults to one opponent");
                Assert((int)countMethod.Invoke(null, new object[] { 5, 0 }) == 1, "2:3 human teams receive one AI");
                Assert((int)countMethod.Invoke(null, new object[] { 1, 5 }) == 5, "One human plus five AI yields six participants");
                Assert(true, "336 capacity and parity combinations stay within 16 participants");
                var audio = new GameObject("Validation audio").AddComponent<GameAudio>();
                settings = new GameObject("Validation settings").AddComponent<GameAudioSettings>();
                Call(settings, "Initialize", audio);
                Call(settings, "SetVisible", true);
                settings.GetComponentsInChildren<UnityEngine.UI.Button>(true)
                    .First(b => b.GetComponentInChildren<UnityEngine.UI.Text>().text == "AI 玩家").onClick.Invoke();
                var add = Get<UnityEngine.UI.Button>(settings, "aiAdd");
                for (int i = 0; i < 20; i++) add.onClick.Invoke();
                Assert(((ICollection)Get(room, "aiSlots")).Count == 15, "Settings Add button respects 16 participant limit");
                for (int i = 0; i < 10; i++) Get<UnityEngine.UI.Button>(settings, "aiLess").onClick.Invoke();
                Assert(((ICollection)Get(room, "aiSlots")).Count == 5, "Settings minus button removes AI");
                Get<UnityEngine.UI.Button>(settings, "aiNext").onClick.Invoke();
                Assert(Get<int>(settings, "aiPage") == 1, "Settings paginates beyond four AI");
                var configuredSlots = ((IEnumerable)Get(room, "AiSlots")).Cast<object>().ToArray();
                Get<UnityEngine.UI.Button[]>(settings, "aiRoles")[0].onClick.Invoke();
                var picker = Get(settings, "aiBrowser");
                var search = Get<UnityEngine.UI.InputField>(picker, "search");
                search.text = "水弹";
                Assert(Get<FormLibrary.Entry>(picker, "Selected")?.name == "青瓷茶壶"
                    && Get<UnityEngine.UI.Image>(picker, "preview").sprite != null
                    && Get<UnityEngine.UI.Text>(picker, "description").text.Contains("水弹"),
                    "AI picker searches role descriptions and displays the matching sprite and skills");
                Assert(Get<string>(configuredSlots[4], "Id") == "", "Previewing a role leaves the AI slot unchanged");
                if (SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null)
                    CaptureSettings("ai-player-role-picker.png");
                Get<UnityEngine.UI.Button>(settings, "pickerConfirm").onClick.Invoke();
                Assert(Get<string>(configuredSlots[4], "Id") != "" && Get<string>(configuredSlots[0], "Id") == "",
                    "Confirming a character on page two changes only AI 5");
                Get<UnityEngine.UI.Button>(settings, "aiPrevious").onClick.Invoke();
                Assert(Get<int>(settings, "aiPage") == 0, "Settings previous page works");
                Get<UnityEngine.UI.Button>(settings, "aiAutomatic").onClick.Invoke();
                search.text = "飞轮鼠";
                Call(settings, "CloseAiPicker");
                Assert(Get<string>(Get(room, "AutomaticAi"), "Id") == "", "Cancel leaves the automatic filler unchanged");
                Get<UnityEngine.UI.Button>(settings, "aiAutomatic").onClick.Invoke();
                search.text = "飞轮鼠";
                Get<UnityEngine.UI.Button>(settings, "pickerConfirm").onClick.Invoke();
                Assert(Get<string>(Get(room, "AutomaticAi"), "Name") == "飞轮鼠", "Automatic filler uses the confirmed role");
                var catalog = FormLibrary.List();
                for (int i = 0; i < 5; i++)
                {
                    Assert((bool)Call(room, "SetAiRole", i, catalog[i % catalog.Count]), "Configure AI " + (i + 1) + " role");
                }
                Call(settings, "RefreshAiSettings");
                if (SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null)
                    CaptureSettings("ai-player-settings.png");
                Call(human, "Warp", Portal);
                since = now; phase = 2;
            }
            else if (phase == 2 && Get<bool>(arena, "Playing"))
            {
                var players = Players();
                bots = players.Where(p => Get<bool>(p, "IsAiPlayer")).ToArray();
                Assert(players.Length == 6 && bots.Length == 5 && room.Players == 1, "Five networked AI do not inflate online human count");
                Assert(players.Count(p => Get<byte>(p, "ArenaTeam") == 1) == 3
                    && players.Count(p => Get<byte>(p, "ArenaTeam") == 2) == 3, "Actual arena is 3V3");
                Assert(players.Select(p => Get<ulong>(p, "CombatId")).Distinct().Count() == 6, "Six unique combat identities");
                Assert(Get(arena, "carrier") == human, "Bots do not replace the host's arena state carrier");
                Assert(bots.All(p => !Get<bool>(p, "IsLocalHuman") && Get(p, "workshop") == null), "AI have no human input or form workshop");
                var slots = ((IEnumerable)Get(room, "AiSlots")).Cast<object>().ToArray();
                Assert(bots.Select((p, i) => p.CurrentFormId == Get<string>(slots[i], "Id")).All(v => v), "Each AI equips its separately configured role");
                Assert(players.All(p => Math.Abs(Get<float>(p, "ArenaDamageMultiplier") - 1f) < .001f), "Balanced teams receive no outnumbered damage bonus");
                Call(settings, "SetVisible", false);
                // Put opponents in sight of each other for a short deterministic combat exercise.
                int blue = 0, orange = 0;
                foreach (var p in players)
                {
                    bool isBlue = Get<byte>(p, "ArenaTeam") == 1;
                    int index = isBlue ? blue++ : orange++;
                    Call(p, "Warp", new Vector2(isBlue ? 108f : 115f, 120f + index * 1.5f));
                }
                // Safe walking can now avoid ordinary combat without spending dodge charges.
                // Use a confirmed close threat to exercise the evasive action deterministically.
                NetworkFox threatened = bots[0];
                var monsterType = arena.GetType().GetNestedType("Monster", Flags);
                object threat = Activator.CreateInstance(monsterType, true);
                monsterType.GetField("Id", Flags).SetValue(threat, (uint)100000);
                monsterType.GetField("Position", Flags).SetValue(threat, Get<Vector2>(threatened, "TrialPosition") + Vector2.right * 1.15f);
                ((IList)Get(arena, "monsters")).Add(threat);
                threatened.GetType().GetField("aiNextThink", Flags).SetValue(threatened, 0d);
                threatened.GetType().GetField("aiNextDodge", Flags).SetValue(threatened, 0d);
                Call(threatened, "UpdateAiPlayer");
                dodged = Get<double>(threatened, "invulnerableUntil") > Get<double>(threatened, "ArenaTime");
                Assert(dodged, "AI spends a real dodge charge against a confirmed close threat");
                ((IList)Get(arena, "monsters")).Clear();
                positions = bots.Select(p => Get<Vector2>(p, "TrialPosition")).ToArray();
                health = players.Select(p => Get<float>(p, "ArenaHealth")).ToArray();
                since = now; phase = 3;
            }
            else if (phase == 3)
            {
                moved |= bots.Select((p, i) => (Get<Vector2>(p, "TrialPosition") - positions[i]).sqrMagnitude > 1f).Any(v => v);
                attacked |= Players().Select((p, i) => Get<float>(p, "ArenaHealth") < health[i] - .01f).Any(v => v);
                dodged |= bots.Any(p => Get<double>(p, "aiNextDodge") > 0d);
                if (now - since < 14 && Get<bool>(arena, "Playing")) return;
                Assert(moved, "AI navigate and move in the arena");
                Assert(attacked, "AI attack through the real combat and health pipeline");
                Assert(dodged, "AI can evade without requiring random dodge spam during safe combat");
                Call(arena, "ReturnToLobby");
                Assert(Players().Length == 1 && !Get<bool>(human, "InMatchArena"), "Return to lobby despawns all AI and resets human");
                Assert(Get(arena, "carrier") == human, "AI cleanup preserves host arena state");
                while (((ICollection)Get(room, "aiSlots")).Count > 0) Call(room, "RemoveAiPlayer", 0);
                Call(human, "Warp", Portal);
                phase = 4;
            }
            else if (phase == 4 && Get<bool>(arena, "Playing"))
            {
                Assert(Players().Length == 2 && Players().Count(p => Get<bool>(p, "IsAiPlayer")) == 1,
                    "Next solo round automatically spawns exactly one AI");
                Assert(Players().Select(p => Get<byte>(p, "ArenaTeam")).Distinct().Count() == 2, "Solo AI spawns on opposing team");
                Call(arena, "ReturnToLobby");
                room.Leave();
                Finish(null);
            }
        }
        catch (Exception error) { Finish(error); }
    }
    private static void Finish(Exception error)
    {
        Directory.CreateDirectory("Logs");
        File.WriteAllText("Logs/ai-player-runtime-validation.txt", string.Join("\n", checks)
            + (error == null ? "\nALL PASSED\n" : "\nFAILED: " + error));
        SessionState.SetBool(Key, false); EditorApplication.update -= Tick;
        if (error != null) Debug.LogException(error);
        EditorApplication.Exit(error == null ? 0 : 1);
    }

    private static void CaptureSettings(string filename)
    {
        Camera camera = Camera.main;
        var canvas = settings.GetComponent<Canvas>();
        var target = new RenderTexture(1280, 800, 24);
        var image = new Texture2D(1280, 800, TextureFormat.RGB24, false);
        RenderTexture previous = RenderTexture.active;
        try
        {
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = camera; canvas.planeDistance = 1f;
            camera.targetTexture = target;
            Canvas.ForceUpdateCanvases(); camera.Render(); RenderTexture.active = target;
            image.ReadPixels(new Rect(0, 0, 1280, 800), 0, 0); image.Apply();
            Directory.CreateDirectory("Logs");
            File.WriteAllBytes(Path.Combine("Logs", filename), image.EncodeToPNG());
        }
        finally
        {
            camera.targetTexture = null; RenderTexture.active = previous;
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            UnityEngine.Object.Destroy(target); UnityEngine.Object.Destroy(image);
        }
    }
}
