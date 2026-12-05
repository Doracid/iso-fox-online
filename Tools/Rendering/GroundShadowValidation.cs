// Run in an isolated Unity copy with graphics: -executeMethod GroundShadowValidation.Run.
// Copy a generated combat-form.png to Logs/shadow-fixture.png before running.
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
public static class GroundShadowValidation
{
    private const string Key = "IsoFox.GroundShadowValidation";
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly List<string> checks = new();
    private static double started;
    private static int phase;
    private static FoxAnimator fox;
    private static FormAtlas form;
    private static Camera camera;
    private static object shadow;
    private static Type ShadowType => typeof(FoxAnimator).Assembly.GetType("GroundShadow");
    private static object Get(object o, string field) => o.GetType().GetField(field, Flags)?.GetValue(o)
        ?? o.GetType().GetProperty(field, Flags)?.GetValue(o);
    private static object Call(object o, string method, params object[] args) => o.GetType().GetMethod(method, Flags).Invoke(o, args);
    private static void Check(bool pass, string name)
    { if (!pass) throw new Exception(name); checks.Add("PASS: " + name); Debug.Log("SHADOW PASS: " + name); }
    private static int Cached => ((IDictionary)ShadowType.GetField("frames", Flags).GetValue(null)).Count;
    static GroundShadowValidation()
    { if (SessionState.GetBool(Key, false)) { started = EditorApplication.timeSinceStartup; EditorApplication.update += Tick; } }
    public static void Run()
    {
        SessionState.SetBool(Key, true);
        started = EditorApplication.timeSinceStartup;
        EditorApplication.update -= Tick;
        EditorApplication.update += Tick;
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        EditorApplication.EnterPlaymode();
    }
    private static void Tick()
    {
        try
        {
            if (EditorApplication.timeSinceStartup - started > 100) throw new Exception("Shadow validation timed out: " + phase);
            if (!EditorApplication.isPlaying) return;
            if (phase == 0)
            {
                var shader = Resources.Load<Shader>("CharacterShadow");
                Check(shader != null && shader.isSupported && !ShaderUtil.ShaderHasError(shader), "Shadow shader imports and is supported");
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/NetworkFox.prefab");
                fox = Object.Instantiate(prefab).GetComponent<FoxAnimator>();
                // Keep the real animation and shadow components; no networking in this fixture.
                foreach (MonoBehaviour behaviour in fox.GetComponents<MonoBehaviour>()) if (behaviour != fox) behaviour.enabled = false;
                fox.GetComponent<Rigidbody2D>().bodyType = RigidbodyType2D.Kinematic;
                form = new FormAtlas("Shield creator", File.ReadAllBytes("Logs/shadow-fixture.png"));
                fox.SetForm(form);
                phase = 1; return;
            }
            if (phase == 1)
            {
                shadow = Get(fox, "shadow");
                Check(shadow != null, "Real FoxAnimator creates ground shadow");
                fox.SetMotion(new Vector2(1, 0), true);
                Call(fox, "LateUpdate");
                var filter = (MeshFilter)Get(shadow, "silhouetteFilter");
                Check(filter.sharedMesh != null && filter.sharedMesh.vertexCount > 0, "Generated body creates a projected mesh");
                Check(filter.sharedMesh.vertices.All(v => Math.Abs(v.z) < .00001f), "Every silhouette vertex stays on ground plane");
                Check(filter.sharedMesh.uv.SequenceEqual(((Sprite)Get(shadow, "currentSprite")).uv), "Projection preserves atlas UVs and transparent outline");
                var before = (Sprite)Get(shadow, "currentSprite");
                fox.SetMotion(new Vector2(-1, 0), false); Call(fox, "LateUpdate");
                Check((bool)Get(shadow, "currentFlipX"), "Left-facing body mirrors its silhouette");
                fox.SetMotion(new Vector2(0, 1), false); Call(fox, "LateUpdate");
                Check((Sprite)Get(shadow, "currentSprite") != before, "Turning selects matching body direction");
                object melee = Get(Get(form, "Combat"), "melee");
                Call(fox, "PlayAttack", melee, 6, Vector2.left, 0f, 1f); Call(fox, "LateUpdate");
                Sprite body = (Sprite)Get(shadow, "currentSprite");
                Check(body.texture == form.Texture, "Attack projects idle body atlas, never skill/VFX texture");
                Check(fox.ArtworkForTest() != body, "Attack renderer and shadow body are separate frames");
                Call(fox, "SetBodyVisible", false);
                Check(!((MeshRenderer)Get(shadow, "silhouette")).enabled && !((SpriteRenderer)Get(shadow, "renderer")).enabled,
                    "Death/hiding removes silhouette and contact shadow together");
                Call(fox, "LateUpdate");
                Check(!((MeshRenderer)Get(shadow, "silhouette")).enabled, "LateUpdate cannot reveal hidden player shadow");
                Call(fox, "SetBodyVisible", true); Call(fox, "CancelAttack");
                SharedCacheChecks(body);
                Capture();
                fox.SetForm(null); ((Animator)Get(fox, "animator")).Update(0f); Call(fox, "LateUpdate");
                Check(((Sprite)Get(shadow, "currentSprite")).texture != form.Texture, "Switching back to original fox releases generated body source");
                form.Dispose(); phase = 2; return;
            }
            if (phase == 2)
            {
                Object.Destroy(fox.gameObject); phase = 3; return;
            }
            if (phase == 3)
            {
                Check(Cached == 0, "Destroying all actors releases every cached silhouette mesh");
                File.WriteAllText("Logs/ground-shadow-validation.txt", string.Join("\n", checks));
                Finish(0);
            }
        }
        catch (Exception error)
        { File.WriteAllText("Logs/ground-shadow-validation.txt", string.Join("\n", checks) + "\nFAILED: " + error); Debug.LogException(error); Finish(1); }
    }
    private static Sprite ArtworkForTest(this FoxAnimator value) => ((SpriteRenderer)Get(value, "artwork")).sprite;
    private static void SharedCacheChecks(Sprite body)
    {
        int baseline = Cached;
        var actors = new List<GameObject>(); var shadows = new List<IDisposable>();
        for (int i = 0; i < 16; i++)
        {
            var actor = new GameObject("Cache fixture " + i);
            var art = actor.AddComponent<SpriteRenderer>(); art.sortingOrder = 3;
            object item = Activator.CreateInstance(ShadowType, Flags, null, new object[] { actor.transform, art, .9f }, null);
            Call(item, "SetFrame", body, false, false); actors.Add(actor); shadows.Add((IDisposable)item);
        }
        Mesh shared = ((MeshFilter)Get(shadows[0], "silhouetteFilter")).sharedMesh;
        Check(shadows.All(item => ((MeshFilter)Get(item, "silhouetteFilter")).sharedMesh == shared), "16 identical players share one cached mesh per frame");
        var normal = shared.vertices;
        Call(shadows[1], "SetFrame", body, true, false);
        var flipped = ((MeshFilter)Get(shadows[1], "silhouetteFilter")).sharedMesh.vertices;
        Vector2[] source = body.vertices;
        bool fixedLight = true;
        for (int i = 0; i < normal.Length; i++)
        {
            Vector3 height = new Vector3(-.14f, -.86f) * source[i].y;
            fixedLight &= Vector3.Distance((normal[i] + flipped[i]) * .5f, height) < .00001f;
        }
        Check(fixedLight, "Flipping mirrors body width but preserves world light direction");
        shadows[0].Dispose(); shadows[0].Dispose();
        Check(((MeshFilter)Get(shadows[2], "silhouetteFilter")).sharedMesh == shared, "Disposing one player twice leaves other players' shared mesh intact");
        foreach (IDisposable item in shadows) item.Dispose();
        foreach (GameObject actor in actors) { actor.SetActive(false); Object.Destroy(actor); }
        Check(Cached == baseline, "Temporary players release their cache references");
    }
    private static void Capture()
    {
        var cameraObject = new GameObject("Validation camera", typeof(Camera)); camera = cameraObject.GetComponent<Camera>();
        camera.orthographic = true; camera.orthographicSize = 1.9f;
        camera.transform.rotation = ((SpriteRenderer)Get(fox, "artwork")).transform.rotation;
        camera.transform.position = camera.transform.rotation * Vector3.back * 15f;
        camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.23f, .29f, .32f);
        var ground = new GameObject("Ground", typeof(SpriteRenderer)).GetComponent<SpriteRenderer>();
        ground.sprite = Sprite.Create(Texture2D.whiteTexture, new Rect(0, 0, 1, 1), Vector2.one * .5f, 1f);
        ground.transform.localScale = Vector3.one * 20; ground.transform.position = Vector3.forward * .1f;
        ground.color = new Color(.35f, .43f, .43f); ground.sortingOrder = -10;
        fox.transform.position = new Vector3(-1.1f, 1.1f);
        fox.SetMotion(new Vector2(1, 0), false); Call(fox, "LateUpdate");
        var original = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/NetworkFox.prefab")).GetComponent<FoxAnimator>();
        foreach (MonoBehaviour behaviour in original.GetComponents<MonoBehaviour>()) if (behaviour != original) behaviour.enabled = false;
        original.transform.position = new Vector3(1.1f, -1.1f);
        original.GetComponent<Rigidbody2D>().bodyType = RigidbodyType2D.Kinematic;
        Call(original, "Start"); original.SetMotion(new Vector2(1, 0), false);
        ((Animator)Get(original, "animator")).Update(0f); Call(original, "LateUpdate");
        var rt = new RenderTexture(1100, 650, 24); rt.Create(); camera.targetTexture = rt;
        camera.Render(); RenderTexture.active = rt;
        var image = new Texture2D(1100, 650, TextureFormat.RGB24, false);
        image.ReadPixels(new Rect(0, 0, 1100, 650), 0, 0); image.Apply();
        File.WriteAllBytes("Logs/ground-shadow-preview.png", image.EncodeToPNG());
        // Also capture the silhouette alone for a clear alpha/projection inspection.
        fox.SetMotion(new Vector2(1, 0), false); Call(fox, "LateUpdate");
        ((SpriteRenderer)Get(fox, "artwork")).enabled = false;
        ((SpriteRenderer)Get(original, "artwork")).enabled = false;
        camera.Render(); image.ReadPixels(new Rect(0, 0, 1100, 650), 0, 0); image.Apply();
        File.WriteAllBytes("Logs/ground-shadow-only.png", image.EncodeToPNG());
        ((SpriteRenderer)Get(fox, "artwork")).enabled = true;
        ((SpriteRenderer)Get(original, "artwork")).enabled = true;
        // Check the production moonlit ground shader and scenery, not just a flat test background.
        var mapRoot = new GameObject("Moonlit forest validation"); mapRoot.SetActive(false);
        ground.transform.SetParent(mapRoot.transform, true);
        var map = mapRoot.AddComponent<OverworldMap>();
        typeof(OverworldMap).GetField("ground", Flags).SetValue(map, ground);
        mapRoot.SetActive(true);
        camera.Render(); image.ReadPixels(new Rect(0, 0, 1100, 650), 0, 0); image.Apply();
        Color32[] withShadow = image.GetPixels32();
        File.WriteAllBytes("Logs/ground-shadow-forest.png", image.EncodeToPNG());
        var firstProjection = (MeshRenderer)Get(shadow, "silhouette");
        var secondProjection = (MeshRenderer)Get(Get(original, "shadow"), "silhouette");
        firstProjection.enabled = false; secondProjection.enabled = false;
        camera.Render(); image.ReadPixels(new Rect(0, 0, 1100, 650), 0, 0); image.Apply();
        Color32[] withoutShadow = image.GetPixels32();
        int changed = 0;
        for (int i = 0; i < withShadow.Length; i++)
            if (Math.Abs(withShadow[i].r - withoutShadow[i].r) + Math.Abs(withShadow[i].g - withoutShadow[i].g)
                + Math.Abs(withShadow[i].b - withoutShadow[i].b) > 3) changed++;
        Check(changed > 100, "Silhouettes render visibly over production moonlit forest ground (" + changed + " pixels)");
        firstProjection.enabled = true; secondProjection.enabled = true;
        RenderTexture.active = null; camera.targetTexture = null;
        rt.Release(); Object.Destroy(rt); Object.Destroy(image); Object.Destroy(original.gameObject);
    }
    private static void Finish(int code)
    { SessionState.SetBool(Key, false); EditorApplication.update -= Tick; EditorApplication.Exit(code); }
}
