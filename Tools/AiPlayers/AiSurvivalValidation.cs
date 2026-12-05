// Run in an isolated Unity project: -executeMethod AiSurvivalValidation.Run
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
public static class AiSurvivalValidation
{
    private static Vector2 Portal => (Vector2)typeof(NetworkFox).Assembly.GetType("ArenaMap")
        .GetField("Portal", Flags).GetValue(null);
    private const string Key = "IsoFox.AiSurvivalValidation";
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static readonly List<string> checks = new();
    private static FoxRoom room;
    private static Component arena;
    private static NetworkFox human, bot;
    private static int phase;
    private static double started, since;
    private static float healthBefore;
    private static Vector2 initial;
    private static object monster;
    private static object Get(object obj, string name) => obj.GetType().GetProperty(name, Flags)?.GetValue(obj)
        ?? obj.GetType().GetField(name, Flags)?.GetValue(obj);
    private static T Get<T>(object obj, string name) => (T)Get(obj, name);
    private static void Set(object obj, string name, object value) => obj.GetType().GetField(name, Flags).SetValue(obj, value);
    private static object Call(object obj, string name, params object[] values) => obj.GetType().GetMethod(name, Flags).Invoke(obj, values);
    private static NetworkFox[] Players() => ((IEnumerable)Get(arena, "Players")).Cast<NetworkFox>().ToArray();
    private static Vector2 Position(NetworkFox player) => Get<Vector2>(player, "TrialPosition");
    private static void Assert(bool ok, string name)
    { if (!ok) throw new Exception(name); checks.Add("PASS: " + name); Debug.Log(checks[checks.Count - 1]); }
    private static void Think()
    { Set(bot, "aiNextThink", 0d); Call(bot, "UpdateAiPlayer"); }
    private static void ResetAi()
    {
        Call(bot, "ResetArenaActions");
        Set(bot, "aiNextDodge", 0d); Set(bot, "aiNextAttack", 0d);
        Set(bot, "aiNextMobilityDodge", 0d);
        Set(bot, "aiAttackWindupUntil", 0d); Set(bot, "aiHurtUntil", 0d);
        Set(bot, "aiCounterSwing", false); Set(bot, "aiRetreating", false);
        Set(bot, "aiLastHealth", Get<float>(bot, "ArenaHealth"));
        Set(bot, "aiGoal", Enum.Parse(Get(bot, "aiGoal").GetType(), "Fight"));
        Set(bot, "aiGoalSince", 0d); Set(bot, "aiSteerUntil", 0d);
        Set(bot, "aiProjectileResponseUntil", 0d); Set(bot, "aiEnemySeenUntil", 0d);
        Call(Get(bot, "aiPerception"), "Clear");
    }
    private static void SetDodgeCharges(int charges)
    {
        object status = Activator.CreateInstance(Get(bot, "DodgeStatus").GetType());
        for (int slot = 0; slot < 3 - charges; slot++) Call(status, "Spend", slot, Get<double>(bot, "ArenaTime"));
        object variable = Get(bot, "dodgeAvailability");
        variable.GetType().GetProperty("Value", Flags).SetValue(variable, status);
    }
    private static Vector2 Movement()
    {
        byte code = Get<byte>(bot, "pendingInput");
        return PlayerMovement.ToPlaneDirection(new Vector2(code % 3 - 1, code / 3 - 1));
    }
    private static void Warp(NetworkFox player, Vector2 point)
    { Call(player, "Warp", point); Set(player, "motionDuration", 0f); }
    private static void AddPack(Vector2 point)
    {
        object packs = Get(arena, "Pickups");
        Type type = typeof(NetworkFox).Assembly.GetType("ArenaPickup");
        object pack = Activator.CreateInstance(type);
        type.GetField("Position", Flags).SetValue(pack, point);
        Call(packs, "Add", pack);
    }
    private static object AddMonster(Vector2 point, uint id)
    {
        Type type = arena.GetType().GetNestedType("Monster", Flags);
        object result = Activator.CreateInstance(type, true);
        Set(result, "Id", id); Set(result, "Position", point); Set(result, "Destination", Position(bot));
        ((IList)Get(arena, "monsters")).Add(result);
        return result;
    }
    static AiSurvivalValidation()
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
            if (now - started > 70) throw new Exception("Survival validation timeout, phase " + phase);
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
                Warp(human, Portal); phase = 2;
            }
            else if (phase == 2 && Get<bool>(arena, "Playing"))
            {
                bot = Players().Single(p => Get<bool>(p, "IsAiPlayer"));
                human.enabled = false; bot.enabled = false;
                Set(arena, "nextWave", Get<double>(human, "ArenaTime") + 120d);
                Warp(bot, new Vector2(108, 120)); Warp(human, new Vector2(114, 120));
                ResetAi(); Think();
                Assert(Get<float>(bot, "motionDuration") > 0f
                    && Get<Vector2>(bot, "motionEnd").x > 110f,
                    "Healthy melee pursuit uses a real dodge to close the gap before contact");
                double mobilityReadyAt = Get<double>(bot, "aiNextMobilityDodge");
                Assert(mobilityReadyAt >= Time.unscaledTimeAsDouble + 4.4d,
                    "A pursuit dodge sets a separate 4.5-second mobility interval");
                ResetAi(); Warp(bot, new Vector2(108, 120)); SetDodgeCharges(3);
                Set(bot, "aiNextMobilityDodge", mobilityReadyAt); Think();
                Assert(Get<float>(bot, "motionDuration") <= 0f,
                    "Even full charges cannot bypass the mobility interval and cause pursuit dodge spam");
                ResetAi(); Warp(bot, new Vector2(108, 120)); SetDodgeCharges(1); Think();
                Assert(Get<float>(bot, "motionDuration") <= 0f, "Pursuit reserves the last real dodge charge");
                ResetAi(); Warp(bot, new Vector2(108, 120)); Warp(human, new Vector2(112.5f, 120));
                Call(bot, "TakeArenaDamage", 75f, Vector2.zero, 0f, true, false, 1f);
                Set(bot, "trialHitStopUntil", 0d); // Test the first decision after hit-stop finishes.
                SetDodgeCharges(1); Think();
                Assert(Get<float>(bot, "motionDuration") > 0f && Get<Vector2>(bot, "motionEnd").x < 106f,
                    "Wounded retreat proactively spends its last dodge to escape a player 4.5 meters away");
                ResetAi(); Warp(bot, new Vector2(108, 120)); Warp(human, new Vector2(114, 120));
                Set(bot, "aiNextDodge", Time.unscaledTimeAsDouble + 100d);
                Think();
                Assert(Get<bool>(bot, "aiRetreating") && Get(bot, "aiIntent").ToString() == "Retreat",
                    "25% health enters a persistent retreat state");
                Assert(Vector2.Dot(Movement(), Position(human) - Position(bot)) < -.1f,
                    "Wounded AI moves away from the enemy instead of chasing");
                Warp(bot, new Vector2(88.6f, 120)); Warp(human, new Vector2(91.5f, 120));
                Set(bot, "aiDestinationUntil", 0d); Think();
                Vector2 move = Movement();
                Type map = typeof(NetworkFox).Assembly.GetType("ArenaMap");
                Assert(move.sqrMagnitude > .5f && (bool)map.GetMethod("CanStand", Flags)
                    .Invoke(null, new object[] { Position(bot) + move * 1.5f, .42f }),
                    "Retreat at a boundary finds a walkable exit rather than walking into the wall");
                Warp(bot, new Vector2(108, 120)); Warp(human, new Vector2(111, 120));
                AddPack(new Vector2(110.5f, 120)); AddPack(new Vector2(108, 125));
                Think();
                object[] args = { arena, Vector2.zero };
                bool found = (bool)bot.GetType().GetMethod("TryAiHealthPack", Flags).Invoke(bot, args);
                Assert(found && (Vector2)args[1] == new Vector2(108, 125),
                    "AI rejects a nearby enemy-guarded pack and selects the safer pack");
                Warp(human, new Vector2(120, 120));
                Call(Get(arena, "Pickups"), "Clear"); AddPack(new Vector2(108, 125));
                Set(bot, "aiNextDodge", 0d); SetDodgeCharges(3);
                Set(bot, "aiNextMobilityDodge", 0d);
                Think();
                Assert(Get(bot, "aiIntent").ToString() == "Heal" && Movement().y > .4f,
                    "Wounded AI prioritizes a safe health pack");
                Assert(Get<float>(bot, "motionDuration") > 0f && Get<Vector2>(bot, "motionEnd").y > 122f,
                    "AI uses spare dodge charges to reach a safe health pack");
                healthBefore = Get<float>(bot, "ArenaHealth"); bot.enabled = true; since = now; phase = 3;
            }
            else if (phase == 3)
            {
                if (Get<float>(bot, "ArenaHealth") < healthBefore + 15f && now - since < 6d) return;
                Assert(Get<float>(bot, "ArenaHealth") >= healthBefore + 15f,
                    "AI actually reaches and collects the health pack through normal pickup rules");
                bot.enabled = false; Think();
                Assert(Get<bool>(bot, "aiRetreating"), "One small heal does not immediately restart suicidal pursuit");
                Call(bot, "HealInArena", 40f); Think();
                Assert(!Get<bool>(bot, "aiRetreating"), "Recovered AI returns to normal combat");
                Warp(bot, new Vector2(108, 120)); Warp(human, new Vector2(122, 124));
                monster = AddMonster(new Vector2(109.2f, 120), 1001);
                Set(bot, "aiNextDodge", 0d); Think();
                Assert(Get<double>(bot, "invulnerableUntil") > Get<double>(bot, "ArenaTime"),
                    "AI uses a real dodge charge against a close monster");
                Assert(Vector2.Distance(Get<Vector2>(bot, "motionEnd"), Get<Vector2>(monster, "Position")) > 2.2f,
                    "Emergency dodge lands away from the monster");
                ((IList)Get(arena, "monsters")).Clear();
                Warp(bot, new Vector2(108, 120));
                monster = AddMonster(new Vector2(109.5f, 120), 1002);
                Set(monster, "NextBite", Get<double>(bot, "ArenaTime") + 1d);
                Call(bot, "ResetAttackCooldowns"); Set(bot, "aiNextAttack", 0d);
                Set(bot, "aiNextDodge", Time.unscaledTimeAsDouble + 100d);
                Think();
                Assert(Vector2.Distance(Get<Vector2>(bot, "aiAim"), Get<Vector2>(monster, "Position")) < .4f,
                    "AI aims a defensive melee attack at the nearby monster, not the distant player");
                healthBefore = Get<float>(monster, "Health"); since = now; phase = 4;
            }
            else if (phase == 4 && now - since > 1d)
            {
                Assert(Get<float>(monster, "Health") < healthBefore,
                    "Self-defense attack damages the monster through the real server combat pipeline");
                ((IList)Get(arena, "monsters")).Clear(); Call(bot, "HealInArena", 100f);
                Warp(bot, new Vector2(108, 120));
                AddMonster(new Vector2(109.5f, 120), 1003);
                AddMonster(new Vector2(109.5f, 121.3f), 1004);
                AddMonster(new Vector2(108, 121.5f), 1005);
                Set(bot, "aiNextDodge", 0d); Set(bot, "aiDestinationUntil", 0d); Think();
                Assert(Get(bot, "aiIntent").ToString() == "Retreat", "Healthy AI avoids a three-monster encirclement");
                initial = Position(bot); healthBefore = Get<float>(bot, "ArenaHealth");
                bot.enabled = true; since = now; phase = 5;
            }
            else if (phase == 5 && now - since > 6d)
            {
                Assert(Get<bool>(bot, "ArenaAlive") && Get<float>(bot, "ArenaHealth") >= healthBefore * .65f,
                    "AI survives a six-second three-monster chase without being bitten down");
                Assert(Vector2.Distance(initial, Position(bot)) > 3f, "AI creates space instead of standing inside the pack");
                ((IList)Get(arena, "monsters")).Clear();
                Call(bot, "HealInArena", 100f); ResetAi();
                Call(bot, "TakeArenaDamage", 75f, Vector2.zero, 0f, true, false, 1f);
                Call(Get(arena, "Pickups"), "Clear");
                Warp(bot, new Vector2(108, 120));
                Warp(human, new Vector2(132, 92)); // Keep the isolated-monster scenario clear of enemy players.
                monster = AddMonster(new Vector2(110.1f, 120), 1006);
                Set(bot, "aiNextAttack", 0d); Set(bot, "aiNextDodge", 0d);
                healthBefore = Get<float>(monster, "Health"); since = now; phase = 6;
            }
            else if (phase == 6)
            {
                if (Get<float>(monster, "Health") > 0f && now - since < 15d) return;
                Assert(Get<float>(monster, "Health") <= 0f && Get<bool>(bot, "ArenaAlive"),
                    "At 25% health with no pack, autonomous melee AI finishes an isolated monster instead of fleeing after one hit"
                    + $" (bot HP={Get<float>(bot, "ArenaHealth")}, monster HP={Get<float>(monster, "Health")}, intent={Get(bot, "aiIntent")}, bot={Position(bot)})");
                bot.enabled = false; ((IList)Get(arena, "monsters")).Clear();
                Call(Get(arena, "Pickups"), "Clear"); Call(bot, "HealInArena", 100f);
                ResetAi(); Warp(bot, new Vector2(108, 120));
                Call(bot, "TakeArenaDamage", 95f, Vector2.zero, 0f, true, false, 1f);
                Set(bot, "trialHitStopUntil", 0d);
                monster = AddMonster(new Vector2(110.1f, 120), 1007); Think();
                Assert(Get(bot, "aiIntent").ToString() == "Counter",
                    "Critical health can select a safe isolated monster for recovery instead of fleeing indefinitely");
                ((IList)Get(arena, "monsters")).Clear(); ResetAi(); Warp(bot, new Vector2(108, 120));
                monster = AddMonster(new Vector2(109.5f, 120), 1008);
                Set(monster, "Health", 9f); Set(monster, "NextBite", Get<double>(bot, "ArenaTime") + 1d);
                Think();
                Assert(Get<float>(bot, "motionDuration") <= 0f
                    && Get<double>(bot, "aiAttackWindupUntil") > Time.unscaledTimeAsDouble
                    && Vector2.Distance(Get<Vector2>(bot, "aiAim"), Get<Vector2>(monster, "Position")) < .4f,
                    "Critical AI takes a safe one-hit finisher instead of cancelling it with a dodge");
                since = now; phase = 7;
            }
            else if (phase == 7 && now - since > 1d)
            {
                Assert(Get<float>(monster, "Health") <= 0f && Get<bool>(bot, "ArenaAlive"),
                    "The critical-health finisher kills the monster through real combat");
                bot.enabled = true; human.enabled = true;
                Call(arena, "ReturnToLobby"); room.Leave(); Finish(null);
            }
        }
        catch (Exception error) { Finish(error); }
    }
    private static void Finish(Exception error)
    {
        Directory.CreateDirectory("Logs");
        File.WriteAllText("Logs/ai-survival-validation.txt", string.Join("\n", checks)
            + (error == null ? "\nALL PASSED\n" : "\nFAILED: " + error));
        SessionState.SetBool(Key, false); EditorApplication.update -= Tick;
        if (error != null) Debug.LogException(error);
        EditorApplication.Exit(error == null ? 0 : 1);
    }
}
