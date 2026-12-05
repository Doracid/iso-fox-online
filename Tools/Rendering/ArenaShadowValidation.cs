// Isolated graphical Unity integration test: -executeMethod ArenaShadowValidation.Run.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

[InitializeOnLoad]
public static class ArenaShadowValidation
{
    private const string Key = "IsoFox.ArenaShadowValidation";
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static readonly List<string> checks = new();
    private static double started;
    private static int phase;
    private static FoxRoom room;
    private static object arena, view;
    private static Type Runtime(string name) => typeof(NetworkFox).Assembly.GetType(name);
    private static object Get(object o, string n) => o.GetType().GetField(n, Flags)?.GetValue(o) ?? o.GetType().GetProperty(n, Flags)?.GetValue(o);
    private static void Set(object o, string n, object value) => o.GetType().GetField(n, Flags).SetValue(o, value);
    private static object Call(object o, string n, params object[] args) => o.GetType().GetMethod(n, Flags).Invoke(o, args);
    private static void Check(bool pass, string message)
    { if (!pass) throw new Exception(message); checks.Add("PASS: " + message); Debug.Log("ARENA SHADOW PASS: " + message); }
    private static int Cached => ((IDictionary)Runtime("GroundShadow").GetField("frames", Flags).GetValue(null)).Count;
    static ArenaShadowValidation()
    { if (SessionState.GetBool(Key, false)) { started = EditorApplication.timeSinceStartup; EditorApplication.update += Tick; } }
    public static void Run()
    { started = EditorApplication.timeSinceStartup; SessionState.SetBool(Key, true); EditorSceneManager.OpenScene("Assets/Scenes/Online.unity"); EditorApplication.EnterPlaymode(); }
    private static void Tick()
    {
        try
        {
            if (EditorApplication.timeSinceStartup - started > 90) throw new Exception("Arena shadow timeout: " + phase);
            if (!EditorApplication.isPlaying) return;
            if (phase == 0)
            {
                room = Object.FindFirstObjectByType<FoxRoom>(); if (room == null) return;
                room.Create(FoxRoom.Mode.Direct); phase = 1; return;
            }
            if (phase == 1)
            {
                if (room.State != FoxRoom.Stage.InRoom) return;
                arena = room.GetComponent(Runtime("MatchArena"));
                var players = ((IEnumerable)Get(arena, "Players")).Cast<NetworkFox>().ToArray();
                if (players.Length != 1 || Get(arena, "Pickups") == null) return;
                ((MonoBehaviour)arena).enabled = false; players[0].enabled = false;
                view = Get(arena, "view");
                object round = Get(arena, "Round"); Set(round, "Phase", Enum.Parse(Runtime("ArenaPhase"), "Playing"));
                arena.GetType().GetProperty("Round", Flags).SetValue(arena, round);
                ValidateGeometry(); ValidateMonsters(); ValidatePickups(); ValidatePractice();
                Call(view, "Tick", arena);
                Capture();
                Call(view, "ClearFight");
                Check(((IList)Get(view, "pickupShadows")).Cast<object>().All(Hidden), "Round cleanup hides every pickup shadow");
                Check(((IDictionary)Get(view, "monsters")).Count == 0, "Round cleanup returns monsters and their shadows to pool");
                int baseline = Cached;
                Call(view, "Dispose"); Set(arena, "view", null);
                Check(Cached <= baseline, "Arena disposal releases pickup projection cache references");
                phase = 2; return;
            }
            if (phase == 2)
            {
                File.WriteAllText("Logs/arena-shadow-validation.txt", string.Join("\n", checks)); Finish(0);
            }
        }
        catch (Exception error)
        { File.WriteAllText("Logs/arena-shadow-validation.txt", string.Join("\n", checks) + "\nFAILED: " + error); Debug.LogException(error); Finish(1); }
    }
    private static bool Hidden(object shadow) => !((MeshRenderer)Get(shadow, "silhouette")).enabled && !((SpriteRenderer)Get(shadow, "renderer")).enabled;
    private static void ValidateGeometry()
    {
        var root = (Transform)Get(view, "root");
        var batch = root.Find("建筑与围墙投影");
        Mesh mesh = batch.GetComponent<MeshFilter>().sharedMesh;
        Check(mesh.vertexCount > 100 && mesh.vertices.All(v => Math.Abs(v.z + .018f) < .0001f), "Buildings, boundary walls and corner pillars have one batched ground-plane shadow mesh");
        Check(mesh.colors.All(c => c.a > 0 && c.a <= .31f), "Building shadow tint remains translucent");
        object geometry = Activator.CreateInstance(Runtime("MapGeometry"), true);
        Call(geometry, "PrismShadow", new Rect(0, 0, 2, 2), 2f, .3f);
        Mesh projected = (Mesh)Call(geometry, "Build", "Validation box");
        Check(projected.bounds.min.y < -1.7f && projected.bounds.max.y <= 2.001f,
            "3D box height projects away from light in the same direction as character shadows");
        float area = 0f; Vector3[] verts = projected.vertices; int[] tris = projected.triangles;
        for (int i = 0; i < tris.Length; i += 3)
            area += Vector3.Cross(verts[tris[i + 1]] - verts[tris[i]], verts[tris[i + 2]] - verts[tris[i]]).magnitude * .5f;
        Check(Math.Abs(area - 8f) < .01f, "Convex shadow hull covers box and extrusion once, without overlapping projected faces");
        Object.Destroy(projected);
    }
    private static Array MonsterStates(params Vector2[] positions)
    {
        Type type = Runtime("ArenaMonsterSnapshot"); Array result = Array.CreateInstance(type, positions.Length);
        for (int i = 0; i < positions.Length; i++)
        {
            object state = Activator.CreateInstance(type); Set(state, "Id", (uint)(400 + i)); Set(state, "Position", positions[i]);
            Set(state, "HealthPercent", (byte)100); Set(state, "Reward", Enum.Parse(Runtime("ArenaPickupKind"), i == 0 ? "None" : i == 1 ? "MoveSpeed" : "Damage")); result.SetValue(state, i);
        }
        return result;
    }
    private static void ValidateMonsters()
    {
        Call(view, "ReceiveMonsters", (object)MonsterStates(new(118, 106), new(122, 104), new(121, 110)));
        object[] displays = ((IDictionary)Get(view, "monsters")).Values.Cast<object>().ToArray();
        var shadows = displays.Select(d => ((GameObject)Get(d, "Object")).transform.Find("野怪贴地投影")).ToArray();
        Check(shadows.All(t => t != null && t.gameObject.activeInHierarchy), "Every reward variant creates a visible monster shadow");
        Check(shadows.Select(t => t.GetComponent<MeshFilter>().sharedMesh).Distinct().Count() == 1, "All monsters share one immutable projection mesh");
        var actor = (GameObject)Get(displays[0], "Object"); Vector3 old = shadows[0].position;
        actor.transform.position += new Vector3(.6f, -.4f);
        Check(Vector3.Distance(shadows[0].position - old, new Vector3(.6f, -.4f)) < .0001f, "Monster shadow follows rendered movement without lag");
        Call(view, "ReceiveMonsters", (object)MonsterStates());
        Check(shadows.All(t => !t.gameObject.activeInHierarchy), "Monster death/removal hides pooled shadow with body");
        Call(view, "ReceiveMonsters", (object)MonsterStates(new(118, 106), new(122, 104), new(121, 110)));
        Check(((IDictionary)Get(view, "monsters")).Values.Cast<object>().All(d =>
            ((GameObject)Get(d, "Object")).GetComponentsInChildren<MeshRenderer>().Count(r => r.name == "野怪贴地投影") == 1),
            "Monster pool reuse restores exactly one shadow per body");
    }
    private static void ValidatePickups()
    {
        object list = Get(arena, "Pickups"); Call(list, "Clear"); int index = 0;
        foreach (string kind in new[] { "Health", "MoveSpeed", "Damage", "AttackSpeed" })
        {
            object pack = Activator.CreateInstance(Runtime("ArenaPickup"));
            Set(pack, "Position", new Vector2(119 + index * 1.1f, 111));
            Set(pack, "Kind", Enum.Parse(Runtime("ArenaPickupKind"), kind)); Set(pack, "ReadyAt", 0d);
            Call(list, "Add", pack); index++;
        }
        Call(view, "UpdatePickups", arena, Camera.main);
        var shadows = (IList)Get(view, "pickupShadows"); var anchors = (IList)Get(view, "pickupAnchors"); var art = (IList)Get(view, "pickups");
        Check(shadows.Count == 4 && shadows.Cast<object>().All(s => !Hidden(s)), "Health and all three buff drops have contact plus silhouette shadows");
        for (int i = 0; i < shadows.Count; i++)
        {
            var anchor = (Transform)anchors[i]; var renderer = (SpriteRenderer)art[i];
            var projection = (MeshRenderer)Get(shadows[i], "silhouette");
            Check(Math.Abs(anchor.position.z) < .0001f && Math.Abs(projection.transform.position.z + .015f) < .0001f
                && Math.Abs(renderer.transform.position.z) > .1f, "Floating drop " + i + " casts onto floor, independent of icon lift");
            Vector3 expected = anchor.position + Camera.main.transform.up * Vector3.Dot(renderer.transform.position - anchor.position, Camera.main.transform.up);
            Check(Vector3.Distance(renderer.transform.position, expected) < .001f,
                "Drop " + i + " appears above its ground anchor on the very first update");
            var block = new MaterialPropertyBlock(); projection.GetPropertyBlock(block);
            Check(block.GetTexture(Shader.PropertyToID("_MainTex")) == renderer.sprite.texture, "Drop " + i + " projects correct transparent icon texture");
        }
        Call(list, "RemoveAt", 0); Call(view, "UpdatePickups", arena, Camera.main);
        Check(Hidden(shadows[3]), "Picking up a drop hides unused pooled shadow immediately");
        Call(list, "Clear"); Call(view, "UpdatePickups", arena, Camera.main);
        Check(shadows.Cast<object>().All(Hidden), "Removing all drops leaves no orphaned shadows");
        // Restore the real replicated pickup list for the visual capture.
        ValidateRestorePickups(list);
    }
    private static void ValidateRestorePickups(object list)
    {
        foreach (string kind in new[] { "Health", "MoveSpeed", "Damage", "AttackSpeed" })
        {
            int index = (int)Get(list, "Count"); object pack = Activator.CreateInstance(Runtime("ArenaPickup"));
            Set(pack, "Position", new Vector2(119 + index * 1.1f, 111)); Set(pack, "Kind", Enum.Parse(Runtime("ArenaPickupKind"), kind));
            Set(pack, "ReadyAt", 0d); Call(list, "Add", pack);
        }
        Call(view, "UpdatePickups", arena, Camera.main);
    }
    private static void ValidatePractice()
    {
        foreach (Component target in Object.FindObjectsByType(Runtime("TrialCombatArena"), FindObjectsSortMode.None))
        {
            foreach (object item in (IEnumerable)Get(target, "targets"))
            {
                bool moving = (bool)Get(item, "Moving");
                object shadow = Get(item, "Shadow");
                object state = Activator.CreateInstance(Runtime("TrialTargetState"));
                Set(state, "Position", (Vector2)Get(item, "Home")); Set(state, "Visible", true); Set(state, "Health", 100f); Set(state, "MaxHealth", 100f);
                Call(target, "ShowTarget", state, true, moving); Call(target, "LateUpdate");
                Check(!Hidden(shadow), "Practice target shows matching ground shadow");
                Set(state, "Visible", false); Call(target, "ShowTarget", state, true, moving);
                Check(Hidden(shadow), "Practice target death hides shadow immediately");
            }
        }
    }
    private static void Capture()
    {
        Camera camera = Camera.main; var framing = camera.GetComponent<PlayfieldCamera>(); if (framing != null) framing.enabled = false;
        camera.orthographicSize = 7.3f;
        camera.transform.position = new Vector3(120, 108, 0) + camera.transform.rotation * Vector3.back * 35;
        var rt = new RenderTexture(1400, 900, 24); rt.Create(); camera.targetTexture = rt;
        camera.Render(); RenderTexture.active = rt;
        var image = new Texture2D(1400, 900, TextureFormat.RGB24, false);
        image.ReadPixels(new Rect(0, 0, 1400, 900), 0, 0); image.Apply(); File.WriteAllBytes("Logs/arena-shadows-preview.png", image.EncodeToPNG());
        RenderTexture.active = null; camera.targetTexture = null; rt.Release(); Object.Destroy(rt); Object.Destroy(image);
    }
    private static void Finish(int code)
    { SessionState.SetBool(Key, false); EditorApplication.update -= Tick; EditorApplication.Exit(code); }
}
