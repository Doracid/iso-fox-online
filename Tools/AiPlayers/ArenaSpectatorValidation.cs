// Run in an isolated graphical Unity project: -executeMethod ArenaSpectatorValidation.Run
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;

[InitializeOnLoad]
public static class ArenaSpectatorValidation
{
    private static Vector2 Portal => (Vector2)typeof(NetworkFox).Assembly.GetType("ArenaMap")
        .GetField("Portal", Flags).GetValue(null);
    private const string Key = "IsoFox.ArenaSpectatorValidation";
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly List<string> checks = new();
    private static FoxRoom room;
    private static object arena, view;
    private static NetworkFox owner;
    private static int phase;
    private static double started;
    private static object Get(object obj, string name) => obj.GetType().GetProperty(name, Flags)?.GetValue(obj)
        ?? obj.GetType().GetField(name, Flags)?.GetValue(obj);
    private static T Get<T>(object obj, string name) => (T)Get(obj, name);
    private static object Call(object obj, string name, params object[] args) => obj.GetType().GetMethod(name, Flags).Invoke(obj, args);
    private static NetworkFox[] Players() => ((IEnumerable)Get(arena, "Players")).Cast<NetworkFox>().ToArray();
    private static void Assert(bool condition, string message)
    { if (!condition) throw new Exception(message); checks.Add("PASS: " + message); }
    private static void TickView() => Call(view, "Tick", arena);
    private static NetworkFox Target() => Get<NetworkFox>(view, "spectatedPlayer");
    private static void Kill(NetworkFox player)
    {
        Call(player, "ResetArenaActions");
        Call(player, "TakeArenaDamage", 10000f, Vector2.zero, 0f, true, false, 1f);
    }
    static ArenaSpectatorValidation()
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
            if (EditorApplication.timeSinceStartup - started > 70d) throw new Exception("Spectator validation timed out at phase " + phase);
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
                owner = Players()[0];
                for (int i = 0; i < 7; i++) Call(room, "AddAiPlayer");
                Call(owner, "Warp", Portal); phase = 2;
            }
            else if (phase == 2 && Get<bool>(arena, "Playing"))
            {
                foreach (NetworkFox player in Players()) player.enabled = false;
                arena.GetType().GetField("nextWave", Flags).SetValue(arena, Get<double>(owner, "ArenaTime") + 120d);
                view = Get(arena, "view"); TickView();
                var controls = Get<RectTransform>(view, "spectatorControls");
                Assert(controls != null && !controls.gameObject.activeSelf, "Spectator controls stay hidden while the local player is alive");
                Kill(owner); TickView();
                var candidates = ((IEnumerable)Get(view, "spectatorCandidates")).Cast<NetworkFox>().ToArray();
                Assert(candidates.Length == 3 && candidates.All(p => p != owner && Get<bool>(p, "ArenaAlive")
                    && Get<byte>(p, "ArenaTeam") == Get<byte>(owner, "ArenaTeam")), "Spectating includes only living teammates, including AI");
                Assert(controls.gameObject.activeSelf && Target() != null, "Death enables the teammate selector and selects a teammate");
                var camera = Camera.main.GetComponent<PlayfieldCamera>();
                Assert(Get<Transform>(camera, "playerTarget") == Target().transform, "The camera follows the selected living teammate");
                var first = Target();
                Get<Button>(view, "nextSpectator").onClick.Invoke(); TickView();
                Assert(Target() != first && Get<Transform>(camera, "playerTarget") == Target().transform, "The Next button switches the actual camera target");
                Get<Button>(view, "previousSpectator").onClick.Invoke(); TickView();
                Assert(Target() == first, "The Previous button restores the previous teammate");
                Get<Button>(view, "previousSpectator").onClick.Invoke(); TickView();
                Assert(Target() == candidates[candidates.Length - 1], "Teammate selection wraps around at the ends");
                Capture();
                NetworkFox killed = Target(); Kill(killed); TickView();
                Assert(Target() != null && Target() != killed && Get<bool>(Target(), "ArenaAlive"), "A dead observation target is replaced automatically");
                NetworkFox disconnected = Target(); disconnected.NetworkObject.Despawn(true); TickView();
                Assert(Target() != null && Target() != disconnected && Get<bool>(Target(), "ArenaAlive"), "A despawned observation target is replaced automatically");
                Assert(!Get<Button>(view, "nextSpectator").interactable && !Get<Button>(view, "previousSpectator").interactable,
                    "Switch buttons disable when only one living teammate remains");
                Kill(Target()); TickView();
                Assert(Target() == null && Get<Text>(view, "spectatorNotice").text.Contains("暂无存活队友"), "No surviving teammates produces a clear fallback instead of following an enemy");
                object results = Get(arena, "Round");
                FieldInfo phaseField = results.GetType().GetField("Phase", Flags);
                phaseField.SetValue(results, Enum.Parse(phaseField.FieldType, "Results"));
                Call(arena, "ReceiveRound", results); TickView();
                Assert(Target() == null && !controls.gameObject.activeSelf,
                    "The results screen exits spectating and hides teammate controls");
                Call(arena, "ReturnToLobby"); TickView();
                Assert(Target() == null && !controls.gameObject.activeSelf && Get<Transform>(camera, "playerTarget") == owner.transform,
                    "Returning to the lobby clears spectating and restores the local camera");
                foreach (NetworkFox player in Players()) player.enabled = true;
                room.Leave(); Finish(null);
            }
        }
        catch (Exception error) { Finish(error); }
    }
    private static void Capture()
    {
        Camera camera = Camera.main;
        Canvas canvas = GameObject.Find("HUD").GetComponent<Canvas>();
        var target = new RenderTexture(1280, 800, 24);
        var screenshot = new Texture2D(1280, 800, TextureFormat.RGB24, false);
        RenderTexture previous = RenderTexture.active;
        RenderMode mode = canvas.renderMode;
        Camera previousCamera = canvas.worldCamera;
        float distance = canvas.planeDistance;
        try
        {
            camera.targetTexture = target;
            canvas.renderMode = RenderMode.ScreenSpaceCamera; canvas.worldCamera = camera; canvas.planeDistance = 1f;
            Canvas.ForceUpdateCanvases(); camera.Render(); RenderTexture.active = target;
            screenshot.ReadPixels(new Rect(0, 0, 1280, 800), 0, 0); screenshot.Apply();
            Directory.CreateDirectory("Logs"); File.WriteAllBytes("Logs/arena-spectator.png", screenshot.EncodeToPNG());
        }
        finally
        {
            camera.targetTexture = null; RenderTexture.active = previous;
            canvas.renderMode = mode; canvas.worldCamera = previousCamera; canvas.planeDistance = distance;
            UnityEngine.Object.Destroy(target); UnityEngine.Object.Destroy(screenshot);
        }
    }
    private static void Finish(Exception error)
    {
        Directory.CreateDirectory("Logs");
        File.WriteAllText("Logs/arena-spectator-validation.txt", string.Join("\n", checks)
            + (error == null ? "\nALL PASSED\n" : "\nFAILED: " + error));
        SessionState.SetBool(Key, false); EditorApplication.update -= Tick;
        if (error != null) Debug.LogException(error);
        EditorApplication.Exit(error == null ? 0 : 1);
    }
}
