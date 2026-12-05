// Isolated Unity integration test: -executeMethod AiShieldValidation.Run (graphics required).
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
public static class AiShieldValidation
{
    private static Vector2 Portal => (Vector2)typeof(NetworkFox).Assembly.GetType("ArenaMap")
        .GetField("Portal", Flags).GetValue(null);
    private const string Key = "IsoFox.AiShieldValidation";
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static readonly List<string> checks = new();
    private static FoxRoom room;
    private static object arena, world, savedFox, fixture;
    private static NetworkFox owner, bot, enemy;
    private static int phase;
    private static double started, since;
    private static bool sawPickup;
    private static Vector2 pickupStart;
    private static Type CombatType => typeof(NetworkFox).Assembly.GetType("FormCombat");
    private static object Get(object o, string n) => o.GetType().GetProperty(n, Flags)?.GetValue(o) ?? o.GetType().GetField(n, Flags)?.GetValue(o);
    private static T Get<T>(object o, string n) => (T)Get(o, n);
    private static void Set(object o, string n, object v) => o.GetType().GetField(n, Flags).SetValue(o, v);
    private static object Call(object o, string n, params object[] args) => o.GetType().GetMethod(n, Flags).Invoke(o, args);
    private static NetworkFox[] Players() => ((IEnumerable)Get(arena, "Players")).Cast<NetworkFox>().ToArray();
    private static void Assert(bool ok, string message) { if (!ok) throw new Exception(message); checks.Add("PASS: " + message); }
    private static void Warp(NetworkFox p, float x, float y) => Call(p, "Warp", new Vector2(x, y));
    private static float Shield(NetworkFox p)
    {
        object[] args = { Get<ulong>(p, "CombatId"), 0f, 0f };
        return (float)world.GetType().GetMethod("ShieldState", Flags).Invoke(world, args);
    }
    private static void Hp(NetworkFox p, float hp)
    {
        object variable = Get(p, "arenaVitals"), value = Get(variable, "Value"); Set(value, "Health", hp);
        variable.GetType().GetProperty("Value", Flags).SetValue(variable, value);
    }
    private static void Reset()
    {
        foreach (NetworkFox p in Players())
        { p.enabled = false; p.StopAllCoroutines(); Call(p, "ResetArenaActions"); Hp(p, 100); Warp(p, 132, 92 + Array.IndexOf(Players(), p) * 2); }
        Call(world, "Reset");
        Set(bot, "aiNextThink", 0d); Set(bot, "aiNextAttack", 0d); Set(bot, "aiNextDodge", Time.unscaledTimeAsDouble + 100d);
        Set(bot, "aiNextShieldSupport", 0d); Set(bot, "aiSteerUntil", 0d); Set(bot, "aiGoalSince", 0d);
        Set(bot, "aiHurtUntil", 0d); Set(bot, "aiEnemySeenUntil", 0d); Set(bot, "aiAttackWindupUntil", 0d);
        Set(bot, "aiGoal", Enum.Parse(Get(bot, "aiGoal").GetType(), "Fight"));
        Set(bot, "aiLastHealth", 100f); Call(Get(bot, "aiPerception"), "Clear"); Call(Get(bot, "aiShieldPerception"), "Clear");
    }
    private static void Think() { Set(bot, "aiNextThink", 0d); Call(bot, "UpdateAiPlayer"); }
    private static object Skill(bool ranged) => Get(fixture, ranged ? "ranged" : "melee");
    private static void Fire(NetworkFox source, Vector2 at, Vector2 direction) => Call(world, "Fire", source, Skill(true), at, at + direction * 12, direction);
    private static void InstallFixture()
    {
        savedFox = CombatType.GetProperty("OriginalFox", Flags).GetValue(null);
        fixture = JsonUtility.FromJson(@"{""version"":3,""health"":100,""move"":1,
          ""melee"":{""enabled"":true,""name"":""shield self"",""shape"":""circle"",""placement"":""ground"",""windup"":0.08,""active"":0.06,""recovery"":0.1,""cooldown"":1.2,""reach"":1.6,""angle"":360,""radius"":0.2,""eventFrame"":1,""effects"":[{""kind"":""shield"",""trigger"":""release"",""target"":""self"",""strength"":30,""duration"":5}]},
          ""ranged"":{""enabled"":true,""name"":""shield ally"",""windup"":0.08,""active"":0.06,""recovery"":0.1,""cooldown"":1.2,""speed"":5,""distance"":14,""radius"":0.22,""damage"":8,""eventFrame"":1,""effects"":[{""kind"":""shield"",""trigger"":""hit"",""target"":""ally"",""strength"":30,""duration"":5}]}}", CombatType);
        Sprite frame = Get<SpriteRenderer>(Get(bot, "CombatAnimator"), "Artwork").sprite;
        foreach (bool ranged in new[] { false, true })
        {
            object skill = Skill(ranged);
            Set(skill, "<Modern>k__BackingField", true); Set(skill, "sprites", Enumerable.Repeat(frame, 30).ToArray());
            Set(skill, "anchors", Enumerable.Repeat(frame.pivot / 52f, 5).ToArray()); Set(skill, "references", 1);
        }
        CombatType.GetField("originalFox", Flags).SetValue(null, fixture);
    }
    static AiShieldValidation()
    { if (SessionState.GetBool(Key, false)) { started = EditorApplication.timeSinceStartup; EditorApplication.update += Tick; } }
    public static void Run()
    { SessionState.SetBool(Key, true); EditorSceneManager.OpenScene("Assets/Scenes/Online.unity"); EditorApplication.EnterPlaymode(); }
    private static void Tick()
    {
        try
        {
            double now = EditorApplication.timeSinceStartup;
            if (now - started > 65d) throw new Exception("Shield validation timeout at phase " + phase);
            if (!EditorApplication.isPlaying) return;
            if (phase == 0)
            {
                room = UnityEngine.Object.FindFirstObjectByType<FoxRoom>(); if (room == null) return;
                arena = room.GetComponent(typeof(NetworkFox).Assembly.GetType("MatchArena")); room.Create(FoxRoom.Mode.Direct); phase = 1;
            }
            else if (phase == 1 && room.State == FoxRoom.Stage.InRoom && Players().Length == 1)
            { owner = Players()[0]; for (int i = 0; i < 3; i++) Call(room, "AddAiPlayer"); Warp(owner, Portal.x, Portal.y); phase = 2; }
            else if (phase == 2 && Get<bool>(arena, "Playing"))
            {
                bot = Players().First(p => p != owner && Get<byte>(p, "ArenaTeam") == Get<byte>(owner, "ArenaTeam"));
                enemy = Players().First(p => Get<byte>(p, "ArenaTeam") != Get<byte>(owner, "ArenaTeam"));
                world = Get(arena, "CombatWorld"); Set(arena, "nextWave", Get<double>(owner, "ArenaTime") + 120d);
                InstallFixture(); Reset(); Warp(bot, 108, 120); Warp(enemy, 113, 120); Think();
                Assert(Get<double>(bot, "nextMeleeAt") > Time.unscaledTimeAsDouble && Get<string>(bot, "aiShieldAction").Contains("自保"),
                    "AI uses its left-button release shield without requiring a melee-range target");
                since = now; phase = 3;
            }
            else if (phase == 3 && now - since > .3d)
            {
                Assert(Shield(bot) == 30f, "The real skill coroutine applies a 30-point self shield");
                float damage = (float)Call(bot, "TakeArenaDamage", 12f, Vector2.zero, 0f, true, false, 1f);
                Assert(damage == 0f && Shield(bot) == 18f && Get<float>(bot, "ArenaHealth") == 100f,
                    "The shield absorbs real incoming combat damage instead of merely changing AI intent");
                Set(bot, "nextAttackAt", 0d); Set(bot, "nextMeleeAt", 0d); Set(bot, "aiNextAttack", 0d);
                Set(bot, "aiAttackWindupUntil", 0d);
                bool used = (bool)Call(bot, "TryAiShieldAction", arena, fixture, Time.unscaledTimeAsDouble, .8f, false, 0f);
                Assert(used, "AI replenishes a sufficiently depleted shield under pressure");
                since = now; phase = 4;
            }
            else if (phase == 4 && now - since > .3d)
            {
                Assert(Shield(bot) == 30f, "Replenishment goes through the actual release effect");
                Set(bot, "nextAttackAt", 0d); Set(bot, "nextMeleeAt", 0d); Set(bot, "aiNextAttack", 0d); Set(bot, "aiAttackWindupUntil", 0d);
                Assert(!(bool)Call(bot, "TryAiShieldAction", arena, fixture, Time.unscaledTimeAsDouble, .8f, false, 0f),
                    "AI does not repeatedly cast over its fresh shield");
                Reset(); Warp(bot, 108, 120); Warp(owner, 114, 120); Warp(enemy, 118, 120); Think();
                Assert(Get(bot, "aiGoal").ToString() == "Support" && Get<NetworkFox>(bot, "aiShieldAlly") == owner
                    && Get<string>(bot, "aiShieldAction").Contains("支援") && Get<Vector2>(bot, "aiAim").x > 113f,
                    "AI aims its right-button shield projectile at a pressured teammate instead of the visible enemy");
                since = now; phase = 5;
            }
            else if (phase == 5 && now - since > 1.9d)
            {
                Assert(Shield(owner) == 30f && Get<float>(owner, "ArenaHealth") == 100f,
                    "The real friendly projectile hits the teammate and grants shield without friendly damage");
                Reset(); Warp(bot, 108, 121.15f); Warp(owner, 104, 120); Warp(enemy, 116, 122); Hp(bot, 55);
                Fire(owner, new Vector2(103.5f, 120), Vector2.right);
                pickupStart = Get<Vector2>(bot, "TrialPosition");
                Set(bot, "aiNextAttack", Time.unscaledTimeAsDouble + 100d); bot.enabled = true;
                since = now; phase = 6;
            }
            else if (phase == 6)
            {
                if (Get(bot, "aiGoal").ToString() == "ReceiveShield") sawPickup = true;
                if (now - since < 1.9d) return;
                bot.enabled = false;
                Assert(sawPickup, "AI recognizes the friendly support shot after its normal reaction delay");
                Assert(Shield(bot) > 0f && Vector2.Distance(pickupStart, Get<Vector2>(bot, "TrialPosition")) > .3f,
                    "AI actually adjusts position and intercepts a teammate's shield projectile");
                Assert(Get<int>(Get(bot, "aiProjectiles"), "Count") == 0,
                    "Friendly support rounds are never classified as hostile bullets");
                Reset(); Warp(bot, 108, 120); Warp(owner, 104, 120); Warp(enemy, 116, 120);
                Fire(enemy, new Vector2(114, 120), Vector2.left); Call(arena, "ObserveAiProjectiles", bot, Get(bot, "aiRawProjectiles"));
                Assert(Get<int>(Get(bot, "aiRawProjectiles"), "Count") > 0,
                    "An enemy projectile with ally-shield capability remains a real offensive threat");
                Call(world, "Reset"); Warp(owner, 114, 120); Warp(enemy, 118, 120);
                object effect = ((Array)Get(Skill(true), "effects")).GetValue(0);
                Call(world, "Trigger", owner, Skill(false), false, "release", Get<Vector2>(owner, "TrialPosition"), Vector2.right, ulong.MaxValue);
                Think(); Assert(Get<NetworkFox>(bot, "aiShieldAlly") == null,
                    "AI does not waste support rounds on an already shielded teammate");
                CombatType.GetField("originalFox", Flags).SetValue(null, savedFox); savedFox = null;
                Call(arena, "ReturnToLobby"); room.Leave(); Finish(null);
            }
        }
        catch (Exception error) { Finish(error); }
    }
    private static void Finish(Exception error)
    {
        if (savedFox != null) CombatType.GetField("originalFox", Flags).SetValue(null, savedFox);
        Directory.CreateDirectory("Logs"); File.WriteAllText("Logs/ai-shield-validation.txt", string.Join("\n", checks)
            + (error == null ? "\nALL PASSED\n" : "\nFAILED: " + error));
        SessionState.SetBool(Key, false); EditorApplication.update -= Tick;
        if (error != null) Debug.LogException(error); EditorApplication.Exit(error == null ? 0 : 1);
    }
}
