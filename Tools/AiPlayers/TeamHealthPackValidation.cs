// Isolated graphical Unity test: -executeMethod TeamHealthPackValidation.Run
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
public static class TeamHealthPackValidation
{
    private static Vector2 Portal => (Vector2)typeof(NetworkFox).Assembly.GetType("ArenaMap")
        .GetField("Portal", Flags).GetValue(null);
    private const string Key = "IsoFox.TeamHealthPackValidation";
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static readonly List<string> checks = new();
    private static FoxRoom room;
    private static object arena, view;
    private static NetworkFox owner, bot, opponent;
    private static NetworkFox[] friends, enemies;
    private static int phase;
    private static double started, since;
    private static object Get(object obj, string name) => obj.GetType().GetProperty(name, Flags)?.GetValue(obj)
        ?? obj.GetType().GetField(name, Flags)?.GetValue(obj);
    private static T Get<T>(object obj, string name) => (T)Get(obj, name);
    private static void Set(object obj, string name, object value) => obj.GetType().GetField(name, Flags).SetValue(obj, value);
    private static object Call(object obj, string name, params object[] args) => obj.GetType().GetMethod(name, Flags).Invoke(obj, args);
    private static NetworkFox[] Players() => ((IEnumerable)Get(arena, "Players")).Cast<NetworkFox>().ToArray();
    private static void Assert(bool condition, string message)
    { if (!condition) throw new Exception(message); checks.Add("PASS: " + message); }
    private static void Vitals(NetworkFox player, float hp, float max = 100f)
    {
        object variable = Get(player, "arenaVitals"); object value = Get(variable, "Value");
        Set(value, "Health", hp); Set(value, "Maximum", max);
        variable.GetType().GetProperty("Value", Flags).SetValue(variable, value);
    }
    private static void Warp(NetworkFox player, float x, float y) => Call(player, "Warp", new Vector2(x, y));
    private static float Hp(NetworkFox player) => Get<float>(player, "ArenaHealth");
    private static void Pack(Vector2 point, double readyAt = 0d)
    {
        object packs = Get(arena, "Pickups");
        object value = Activator.CreateInstance(typeof(NetworkFox).Assembly.GetType("ArenaPickup"));
        Set(value, "Position", point); Set(value, "ReadyAt", readyAt); Call(packs, "Add", value);
    }
    private static int PackCount() => Get<int>(Get(arena, "Pickups"), "Count");
    private static void Collect(double? time = null) => Call(arena, "CollectPickups", time ?? Get<double>(owner, "ArenaTime"));
    private static void TickView() => Call(view, "Tick", arena);
    private static Text[] Numbers() => ((IList)Get(view, "damageNumbers")).Cast<object>().Select(n => Get<Text>(n, "Text")).ToArray();
    private static void ResetScene()
    {
        int index = 0;
        foreach (NetworkFox player in Players())
        { player.enabled = false; Call(player, "ResetArenaActions"); Vitals(player, 100f); Warp(player, 132, 91 + index++ * 2); }
        Call(Get(arena, "Pickups"), "Clear");
    }
    private static void Think()
    {
        Set(bot, "aiGoal", Enum.Parse(Get(bot, "aiGoal").GetType(), "Fight"));
        Set(bot, "aiGoalSince", 0d); Set(bot, "aiSteerUntil", 0d); Set(bot, "aiNextThink", 0d);
        Set(bot, "aiHurtUntil", 0d); Set(bot, "aiLastHealth", Hp(bot));
        Set(bot, "aiNextAttack", Time.unscaledTimeAsDouble + 100d); Set(bot, "aiAttackWindupUntil", 0d);
        Set(bot, "aiEnemySeenUntil", 0d); Call(Get(bot, "aiPerception"), "Clear");
        Call(bot, "UpdateAiPlayer");
    }
    static TeamHealthPackValidation()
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
            if (now - started > 70d) throw new Exception("Team pack validation timeout, phase " + phase);
            if (!EditorApplication.isPlaying) return;
            if (phase == 0)
            {
                room = UnityEngine.Object.FindFirstObjectByType<FoxRoom>(); if (room == null) return;
                arena = room.GetComponent(typeof(NetworkFox).Assembly.GetType("MatchArena")); room.Create(FoxRoom.Mode.Direct); phase = 1;
            }
            else if (phase == 1 && room.State == FoxRoom.Stage.InRoom && Players().Length == 1)
            {
                owner = Players()[0]; for (int i = 0; i < 7; i++) Call(room, "AddAiPlayer");
                Warp(owner, Portal.x, Portal.y); phase = 2;
            }
            else if (phase == 2 && Get<bool>(arena, "Playing"))
            {
                friends = Players().Where(p => p != owner && Get<byte>(p, "ArenaTeam") == Get<byte>(owner, "ArenaTeam")).ToArray();
                enemies = Players().Where(p => Get<byte>(p, "ArenaTeam") != Get<byte>(owner, "ArenaTeam")).ToArray();
                bot = friends[0]; opponent = enemies[0]; view = Get(arena, "view");
                Set(arena, "nextWave", Get<double>(owner, "ArenaTime") + 120d); ResetScene();
                Warp(owner, 108, 120); Warp(friends[0], 108, 122); Warp(friends[1], 106, 120);
                Warp(friends[2], 108, 125); Warp(opponent, 110.5f, 121.5f);
                Vitals(owner, 50); Vitals(friends[0], 95); Vitals(friends[1], 60, 330); Vitals(friends[2], 40); Vitals(opponent, 20);
                since = now; phase = 20;
            }
            else if (phase == 20 && now - since > .25d)
            {
                // Let spawned renderers and teleported physics transforms settle before visual QA.
                TickView(); Pack(new Vector2(108, 120)); Collect(); TickView();
                Assert(Hp(owner) == 86 && Hp(friends[0]) == 100 && Hp(friends[1]) == 96,
                    "One pack heals picker and nearby allies by a flat 36 HP, clamped to missing health");
                Assert(Hp(friends[2]) == 40 && Hp(opponent) == 20 && PackCount() == 0,
                    "Out-of-range allies and nearby enemies are excluded, and the pack is consumed exactly once");
                Text[] healed = Numbers();
                Assert(healed.Length == 3 && healed.Count(n => n.text == "+36") == 2 && healed.Any(n => n.text == "+5"),
                    "Network healing events show +36 on both 100-HP and 330-HP recipients and +5 when capped by missing health");
                Assert(healed.All(n => n.gameObject.activeSelf && n.color.g > n.color.r && n.color.g > n.color.b),
                    "All healing numbers use visible green text");
                Capture();
                IList numbers = (IList)Get(view, "damageNumbers");
                for (int i = 0; i < numbers.Count; i++) { object n = numbers[i]; Set(n, "Start", Time.unscaledTimeAsDouble - .35d); numbers[i] = n; }
                Call(view, "UpdateDamageNumbers", Camera.main);
                Assert(Numbers().All(n => n.color.g > n.color.r), "Healing numbers remain green throughout their fade animation");
                for (int i = 0; i < numbers.Count; i++) { object n = numbers[i]; Set(n, "Start", Time.unscaledTimeAsDouble - 1d); numbers[i] = n; }
                Call(view, "UpdateDamageNumbers", Camera.main);
                object hit = Activator.CreateInstance(typeof(NetworkFox).Assembly.GetType("ArenaImpact"));
                Set(hit, "Damage", 7f); Set(hit, "Target", new Vector2(108, 120)); Set(hit, "Attacker", ulong.MaxValue);
                FieldInfo style = hit.GetType().GetField("Style", Flags); style.SetValue(hit, Enum.Parse(style.FieldType, "DamageTick"));
                Call(arena, "ShowImpact", hit, Get<ulong>(owner, "CombatId")); TickView();
                Assert(Numbers().Single().text == "-7" && Numbers().Single().color.r > Numbers().Single().color.g
                    && healed.Contains(Numbers().Single()), "The shared number pool correctly reuses a heal label as red damage text");
                ResetScene(); Warp(owner, 108, 120); TickView();
                int HealEffects(NetworkFox player) => ((IEnumerable)Get(Get(view, "effects"), "active")).Cast<object>()
                    .Count(effect => Get(effect, "Kind").ToString() == "Heal" && Get<Transform>(effect, "Attacker") == player.transform);
                int beforeFull = HealEffects(owner);
                int beforeNumbers = Numbers().Length;
                Pack(new Vector2(108, 120)); Collect();
                Assert(Hp(owner) == 100 && PackCount() == 0, "Full-health pickup consumes pack without exceeding maximum health");
                Assert(HealEffects(owner) == beforeFull + 1, "Full-health pickup still broadcasts and creates the real healing particle effect");
                Assert(Numbers().Length == beforeNumbers, "Full-health pickup does not invent a +0 or positive healing number");
                int beforeInvalid = HealEffects(owner);
                Assert(!(bool)Call(owner, "HealInArena", 0f) && !(bool)Call(owner, "HealInArena", -5f)
                    && HealEffects(owner) == beforeInvalid, "Zero and negative heals do not trigger particles");
                Vitals(owner, 0);
                Assert(!(bool)Call(owner, "HealInArena", 20f) && HealEffects(owner) == beforeInvalid && Hp(owner) == 0,
                    "Dead players cannot receive healing particles or be revived by a pack");
                ResetScene(); Warp(owner, 108, 120); Warp(friends[0], 108, 124); Vitals(friends[0], 40);
                Pack(new Vector2(108, 120)); Collect();
                Assert(Hp(owner) == 100 && Hp(friends[0]) == 76 && PackCount() == 0,
                    "A full-health picker can collect a pack to heal a teammate exactly four meters away");
                ResetScene(); Warp(owner, 101, 115); Warp(friends[0], 105, 115); Vitals(friends[0], 40);
                Warp(friends[1], 101, 117); Vitals(friends[1], 0);
                Pack(new Vector2(101, 115)); Collect();
                Assert(Hp(friends[0]) == 40 && Hp(friends[1]) == 0,
                    "Area healing does not pass through solid cover or revive dead teammates");
                ResetScene(); Warp(owner, 108, 120); Vitals(owner, 50);
                double ready = Get<double>(owner, "ArenaTime") + 1d;
                Pack(new Vector2(108, 120), ready); Collect();
                Assert(PackCount() == 1 && Hp(owner) == 50, "A pending drop cannot be consumed before its pickup delay ends");
                Collect(ready); Assert(PackCount() == 0 && Hp(owner) == 86, "The same drop becomes collectible when its delay expires");
                ResetScene(); Warp(bot, 108, 120); Warp(opponent, 114, 120); Vitals(opponent, 30);
                Pack(new Vector2(110, 120));
                Get<Rigidbody2D>(opponent, "body").linearVelocity = Vector2.right * 4.5f; Think();
                Assert(Get(bot, "aiGoal").ToString() != "Contest", "AI does not invent healing intent when the visible weak enemy moves away from the pack");
                Vitals(opponent, 90); Get<Rigidbody2D>(opponent, "body").linearVelocity = Vector2.left * 4.5f; Think();
                Assert(Get(bot, "aiGoal").ToString() != "Contest", "A healthy approaching enemy does not trigger pack denial");
                Vitals(opponent, 30); Warp(bot, 108, 108); Warp(opponent, 116, 108);
                Call(Get(arena, "Pickups"), "Clear"); Pack(new Vector2(108, 110)); Think();
                Assert(Get(bot, "aiGoal").ToString() != "Contest", "AI cannot infer pack intent from an enemy hidden behind solid cover");
                ResetScene(); Warp(bot, 108, 120); Warp(friends[1], 112, 120); Vitals(friends[1], 40);
                Pack(new Vector2(110, 120)); Think();
                Assert(Get(bot, "aiGoal").ToString() == "Heal", "Full-health AI deliberately selects a pack when a nearby teammate needs its area heal");
                ResetScene(); Warp(bot, 108, 120); Warp(opponent, 114, 120); Vitals(opponent, 30);
                Pack(new Vector2(110, 120)); Get<Rigidbody2D>(opponent, "body").linearVelocity = Vector2.left * 4.5f;
                Think();
                Assert(Get(bot, "aiGoal").ToString() == "Contest" && Hp(bot) == 100,
                    "Full-health AI recognizes and commits to a winnable pack race against a visible moving weak enemy");
                bot.enabled = true; since = now; phase = 3;
            }
            else if (phase == 3)
            {
                if (PackCount() > 0 && now - since < 3d) return;
                Assert(PackCount() == 0 && Hp(opponent) == 30 && Hp(bot) == 100,
                    "AI actually reaches and consumes the pack first, denying the enemy's heal while already at full health");
                Call(arena, "ReturnToLobby"); room.Leave(); Finish(null);
            }
        }
        catch (Exception error) { Finish(error); }
    }
    private static void Capture()
    {
        Camera camera = Camera.main; Canvas canvas = GameObject.Find("HUD").GetComponent<Canvas>();
        var target = new RenderTexture(1280, 800, 24); var picture = new Texture2D(1280, 800, TextureFormat.RGB24, false);
        RenderTexture previous = RenderTexture.active; RenderMode mode = canvas.renderMode; Camera uiCamera = canvas.worldCamera; float plane = canvas.planeDistance;
        try
        {
            camera.targetTexture = target; canvas.renderMode = RenderMode.ScreenSpaceCamera; canvas.worldCamera = camera; canvas.planeDistance = 1f;
            Canvas.ForceUpdateCanvases();
            Call(camera.GetComponent<PlayfieldCamera>(), "LateUpdate"); TickView();
            camera.Render(); RenderTexture.active = target;
            picture.ReadPixels(new Rect(0, 0, 1280, 800), 0, 0); picture.Apply();
            Directory.CreateDirectory("Logs"); File.WriteAllBytes("Logs/team-health-pack.png", picture.EncodeToPNG());
        }
        finally
        {
            camera.targetTexture = null; RenderTexture.active = previous;
            canvas.renderMode = mode; canvas.worldCamera = uiCamera; canvas.planeDistance = plane;
            UnityEngine.Object.Destroy(target); UnityEngine.Object.Destroy(picture);
        }
    }
    private static void Finish(Exception error)
    {
        Directory.CreateDirectory("Logs"); File.WriteAllText("Logs/team-health-pack-validation.txt", string.Join("\n", checks)
            + (error == null ? "\nALL PASSED\n" : "\nFAILED: " + error));
        SessionState.SetBool(Key, false); EditorApplication.update -= Tick;
        if (error != null) Debug.LogException(error); EditorApplication.Exit(error == null ? 0 : 1);
    }
}
