// Isolated graphical Unity test: -executeMethod ArenaPoisonValidation.Run
// Advances the damage clock and shortens only test snapshots; production defaults remain 90s / 5% / 2s.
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
public static class ArenaPoisonValidation
{
    private static Vector2 Portal => (Vector2)typeof(NetworkFox).Assembly.GetType("ArenaMap")
        .GetField("Portal", Flags).GetValue(null);
    private const string Key = "IsoFox.ArenaPoisonValidation";
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static readonly List<string> checks = new();
    private static FoxRoom room;
    private static object arena, view;
    private static NetworkFox owner, ally, enemy, otherEnemy, bot;
    private static int phase;
    private static double started, since;
    private static object Get(object obj, string name) => obj.GetType().GetProperty(name, Flags)?.GetValue(obj)
        ?? obj.GetType().GetField(name, Flags)?.GetValue(obj);
    private static T Get<T>(object obj, string name) => (T)Get(obj, name);
    private static void Set(object obj, string name, object value) => obj.GetType().GetField(name, Flags).SetValue(obj, value);
    private static object Call(object obj, string name, params object[] args) => obj.GetType().GetMethod(name, Flags).Invoke(obj, args);
    private static NetworkFox[] Players() => ((IEnumerable)Get(arena, "Players")).Cast<NetworkFox>().ToArray();
    private static double Clock() => Get<double>(owner, "ArenaTime");
    private static float Hp(NetworkFox p) => Get<float>(p, "ArenaHealth");
    private static void Warp(NetworkFox p, float x, float y) => Call(p, "Warp", new Vector2(x, y));
    private static void Assert(bool ok, string message)
    { if (!ok) throw new Exception(message); checks.Add("PASS: " + message); }
    private static void Vitals(NetworkFox player, float hp, float max = 100f)
    {
        object variable = Get(player, "arenaVitals"), value = Get(variable, "Value");
        Set(value, "Health", hp); Set(value, "Maximum", max);
        variable.GetType().GetProperty("Value", Flags).SetValue(variable, value);
    }
    private static object Playing(ushort wave, double poison = 0d, float duration = 90f)
    {
        object state = Activator.CreateInstance(Get(arena, "Round").GetType());
        FieldInfo field = state.GetType().GetField("Phase", Flags); field.SetValue(state, Enum.Parse(field.FieldType, "Playing"));
        Set(state, "Wave", wave); Set(state, "PoisonStartedAt", poison); Set(state, "PoisonDuration", duration);
        Set(state, "PoisonDamageFraction", .05f); Set(state, "Blue", (byte)2); Set(state, "Orange", (byte)2);
        Call(arena, "Publish", state); return state;
    }
    private static void StopActors()
    {
        foreach (NetworkFox player in Players()) { player.enabled = false; Call(player, "ResetArenaActions"); }
    }
    private static void TickView() => Call(view, "Tick", arena);
    static ArenaPoisonValidation()
    {
        if (SessionState.GetBool(Key, false))
        { started = EditorApplication.timeSinceStartup; EditorApplication.update += Tick; }
    }
    public static void Run()
    {
        SessionState.SetBool(Key, true); EditorSceneManager.OpenScene("Assets/Scenes/Online.unity"); EditorApplication.EnterPlaymode();
    }
    private static void Tick()
    {
        try
        {
            double now = EditorApplication.timeSinceStartup;
            if (now - started > 70d) throw new Exception("Poison validation timeout, phase " + phase);
            if (!EditorApplication.isPlaying) return;
            if (phase == 0)
            {
                room = UnityEngine.Object.FindFirstObjectByType<FoxRoom>(); if (room == null) return;
                arena = room.GetComponent(typeof(NetworkFox).Assembly.GetType("MatchArena")); room.Create(FoxRoom.Mode.Direct); phase = 1;
            }
            else if (phase == 1 && room.State == FoxRoom.Stage.InRoom && Players().Length == 1)
            {
                owner = Players()[0]; for (int i = 0; i < 3; i++) Call(room, "AddAiPlayer");
                Warp(owner, Portal.x, Portal.y); phase = 2;
            }
            else if (phase == 2 && Get<bool>(arena, "Playing"))
            {
                StopActors(); view = Get(arena, "view");
                ally = Players().Single(p => p != owner && Get<byte>(p, "ArenaTeam") == Get<byte>(owner, "ArenaTeam"));
                var opposing = Players().Where(p => Get<byte>(p, "ArenaTeam") != Get<byte>(owner, "ArenaTeam")).ToArray();
                enemy = opposing[0]; otherEnemy = opposing[1]; bot = ally;
                Vitals(enemy, 0); Vitals(otherEnemy, 0); Playing(9); Set(arena, "nextWave", 0d); Call(arena, "FixedUpdate");
                Assert(Get(arena, "Round").GetType().GetField("Phase", Flags).GetValue(Get(arena, "Round")).ToString() == "Results"
                    && Get<ushort>(Get(arena, "Round"), "Wave") == 9 && Get<double>(Get(arena, "Round"), "PoisonStartedAt") == 0d,
                    "A battle ending before wave ten does not spawn another wave or start poison");
                foreach (NetworkFox player in Players()) Vitals(player, 100);
                Playing(9); Set(arena, "nextWave", 0d); Call(arena, "FixedUpdate");
                object state = Get(arena, "Round");
                Assert(Get<ushort>(state, "Wave") == 10 && Get<double>(state, "PoisonStartedAt") > 0d,
                    "The real tenth monster spawn starts poison while both teams are alive");
                Assert(Get<float>(state, "PoisonDuration") == 90f && Get<float>(state, "PoisonDamageFraction") == .05f,
                    "The selected production rules are 90-second coverage and 5% maximum health per tick");
                int monsters = ((IList)Get(arena, "monsters")).Count;
                Assert(monsters > 0 && double.IsPositiveInfinity(Get<double>(arena, "nextWave")),
                    "Wave ten monsters remain alive, and future monster generation is stopped");
                Set(arena, "nextWave", 0d); Call(arena, "FixedUpdate");
                Assert(Get<ushort>(Get(arena, "Round"), "Wave") == 10 && ((IList)Get(arena, "monsters")).Count == monsters,
                    "Even an expired spawn timer cannot generate wave eleven");
                object changed = Get(arena, "Round"); Set(changed, "PoisonDuration", 91f);
                Assert(!(bool)state.GetType().GetMethod("Equals", new[] { state.GetType() }).Invoke(state, new[] { changed }),
                    "Round synchronization equality includes poison parameters");
                ((IList)Get(arena, "monsters")).Clear(); Call(Get(arena, "Pickups"), "Clear");
                Warp(owner, 90, 110); Warp(ally, 92, 112); Warp(enemy, 112, 113); Warp(otherEnemy, 90, 114);
                Vitals(owner, 100); Vitals(ally, 200, 200); Vitals(enemy, 100); Vitals(otherEnemy, 0);
                Set(owner, "invulnerableUntil", Clock() + 100d); Set(ally, "invulnerableUntil", Clock() + 100d);
                double tick = Get<double>(state, "PoisonStartedAt") + 45d;
                Set(arena, "nextPoisonTick", tick);
                Call(arena, "AdvancePoison", tick - .01d, state);
                Assert(Hp(owner) == 100 && Hp(ally) == 200, "No damage is applied before the two-second tick becomes due");
                Call(arena, "AdvancePoison", tick, state);
                Assert(Hp(owner) == 95 && Hp(ally) == 190 && Hp(enemy) == 100 && Hp(otherEnemy) == 0,
                    "Outside players lose 5% of their own maximum, safe/dead players are excluded, and dodge protection cannot negate poison");
                Call(arena, "AdvancePoison", tick + 1.99d, state);
                Assert(Hp(owner) == 95 && Hp(ally) == 190, "Poison does not tick again within two seconds");
                Call(arena, "AdvancePoison", tick + 2d, state);
                Assert(Hp(owner) == 90 && Hp(ally) == 180 && Hp(enemy) == 100, "The next tick applies another fixed maximum-health percentage");
                foreach (NetworkFox player in Players()) { Call(player, "ResetArenaActions"); Vitals(player, 100); }
                Warp(owner, 108, 112.5f); Warp(ally, 112, 113.5f); Warp(enemy, 120, 112.5f); Warp(otherEnemy, 128, 114);
                Call(view, "ClearFight");
                Playing(10, 1d, Mathf.Max(2f, (float)(Clock() - 1d) * 2f));
                Set(arena, "nextWave", double.PositiveInfinity); Set(arena, "nextPoisonTick", Clock() + 100d);
                since = now; phase = 3;
            }
            else if (phase == 3 && now - since > .25d)
            {
                TickView();
                var renderer = Get<MeshRenderer>(view, "poisonRenderer");
                Assert(renderer != null && renderer.gameObject.activeSelf && Get<Mesh>(view, "poisonMesh").vertexCount > 0,
                    "Clients render the purple poison area and safe-area boundary from synchronized round state");
                var hud = Get<UnityEngine.UI.Text>(view, "stats");
                Assert(hud.text.Contains("刷怪已停止") && !hud.text.Contains("\n") && !hud.text.Contains("毒圈"),
                    "HUD keeps the team and stopped-wave status on one line without poison detail text");
                object fog = Get(view, "poisonEffects");
                Assert(Get<int>(fog, "CloudCount") > 0 && Get<int>(fog, "SkullCount") > 0,
                    "Poison renders rolling cloud layers and floating skulls inside the visible toxic area");
                Mesh particleMesh = Get<Mesh>(fog, "mesh"); Vector3 first = particleMesh.vertices[0];
                Call(fog, "Tick", Get(arena, "PoisonSafeBounds"), Camera.main, Time.unscaledTimeAsDouble + 1d);
                Assert(ReferenceEquals(particleMesh, Get<Mesh>(fog, "mesh")) && particleMesh.vertices[0] != first,
                    "Clouds animate with time while reusing one bounded mesh instead of spawning new objects");
                Capture();
                Playing(10, Clock() - .4d, 90f); Set(arena, "nextPoisonTick", Clock() + 100d);
                Warp(bot, 88.6f, 120); Warp(owner, 132, 92); Warp(enemy, 132, 96); Warp(otherEnemy, 132, 100);
                Set(bot, "aiNextThink", 0d); Set(bot, "aiSteerUntil", 0d); Set(bot, "aiEnemySeenUntil", 0d);
                Set(bot, "aiAttackWindupUntil", 0d); Set(bot, "aiNextAttack", Time.unscaledTimeAsDouble + 100d);
                Set(bot, "aiNextDodge", Time.unscaledTimeAsDouble + 100d);
                Call(bot, "UpdateAiPlayer");
                Assert(Get(bot, "aiGoal").ToString() == "Zone" && Get<byte>(bot, "pendingInput") != 4,
                    "AI anticipates the approaching edge and chooses a real escape movement");
                bot.enabled = true; since = now; phase = 4;
            }
            else if (phase == 4 && now - since > 1.2d)
            {
                bot.enabled = false;
                Assert(Get<Vector2>(bot, "TrialPosition").x > 90f && !(bool)Call(arena, "PoisonThreatens", Get<Vector2>(bot, "TrialPosition"), 0f),
                    "AI actually moves inward and reaches safety instead of chasing a stale objective");
                foreach (NetworkFox player in Players()) { Vitals(player, 1); Set(player, "invulnerableUntil", Clock() + 100d); }
                object state = Playing(10, Clock(), 90f); double full = Clock() + 90d;
                Set(arena, "nextPoisonTick", full); Call(arena, "AdvancePoison", full, state);
                Assert(Players().All(p => Hp(p) == 0f), "Full map coverage kills all remaining players and clamps overkill to zero health");
                Call(arena, "FixedUpdate");
                Assert(Get(Get(arena, "Round"), "Phase").ToString() == "Results" && Get<byte>(Get(arena, "Round"), "Winner") == 0,
                    "Simultaneous poison deaths resolve through normal draw/result rules");
                Call(arena, "ReturnToLobby"); TickView();
                Assert(Get<double>(Get(arena, "Round"), "PoisonStartedAt") == 0d && Get<double>(arena, "nextPoisonTick") == 0d
                    && !Get<MeshRenderer>(view, "poisonRenderer").gameObject.activeSelf,
                    "Lobby return clears poison timing and visuals");
                Assert(Get<int>(Get(view, "poisonEffects"), "CloudCount") == 0 && Get<int>(Get(view, "poisonEffects"), "SkullCount") == 0,
                    "Round cleanup hides all clouds and skulls");
                owner.enabled = true; Warp(owner, Portal.x, Portal.y); phase = 5;
            }
            else if (phase == 5 && Get<bool>(arena, "Playing"))
            {
                Assert(Get<ushort>(Get(arena, "Round"), "Wave") == 0 && !Get<bool>(arena, "PoisonActive"),
                    "The next round starts with no poison and a fresh wave count");
                Call(arena, "ReturnToLobby"); room.Leave(); Finish(null);
            }
        }
        catch (Exception error) { Finish(error); }
    }
    private static void Capture()
    {
        Camera camera = Camera.main; Canvas canvas = GameObject.Find("HUD").GetComponent<Canvas>();
        var target = new RenderTexture(1280, 800, 24); var picture = new Texture2D(1280, 800, TextureFormat.RGB24, false);
        RenderTexture previous = RenderTexture.active; RenderMode mode = canvas.renderMode; Camera ui = canvas.worldCamera; float plane = canvas.planeDistance;
        try
        {
            camera.targetTexture = target; canvas.renderMode = RenderMode.ScreenSpaceCamera; canvas.worldCamera = camera; canvas.planeDistance = 1f;
            Canvas.ForceUpdateCanvases(); Call(camera.GetComponent<PlayfieldCamera>(), "LateUpdate"); TickView(); camera.Render(); RenderTexture.active = target;
            picture.ReadPixels(new Rect(0, 0, 1280, 800), 0, 0); picture.Apply(); Directory.CreateDirectory("Logs");
            File.WriteAllBytes("Logs/arena-poison-test.png", picture.EncodeToPNG());
        }
        finally
        {
            camera.targetTexture = null; RenderTexture.active = previous; canvas.renderMode = mode; canvas.worldCamera = ui; canvas.planeDistance = plane;
            UnityEngine.Object.Destroy(target); UnityEngine.Object.Destroy(picture);
        }
    }
    private static void Finish(Exception error)
    {
        Directory.CreateDirectory("Logs"); File.WriteAllText("Logs/arena-poison-validation.txt", string.Join("\n", checks)
            + (error == null ? "\nALL PASSED\n" : "\nFAILED: " + error));
        SessionState.SetBool(Key, false); EditorApplication.update -= Tick;
        if (error != null) Debug.LogException(error); EditorApplication.Exit(error == null ? 0 : 1);
    }
}
