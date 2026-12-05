using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

// Cosmetic only: one reusable mesh/atlas, bounded particles, no physics or gameplay random state.
internal sealed class ArenaPoisonEffects : IDisposable
{
    private readonly GameObject root;
    private readonly Mesh mesh;
    private readonly Material material;
    private readonly Texture2D atlas;
    private readonly List<Vector3> vertices = new(2500);
    private readonly List<Vector2> uv = new(2500);
    private readonly List<Color> colors = new(2500);
    private readonly List<int> triangles = new(3800);
    internal int CloudCount { get; private set; }
    internal int SkullCount { get; private set; }
    internal static IReadOnlyList<string> SkullPixels => Skull;

    private static readonly string[] Skull =
    {
        ".....#######.....", "...###########...", "..#############..", ".###############.",
        ".###############.", "#################", "##...#######...##", "#.....#####.....#",
        "#.....#####.....#", "##...#######...##", ".######...######.", "..#####...#####..",
        "...###########...", "....#########....", "....##.#.#.##....", "....##.#.#.##....",
        ".....#######....."
    };

    internal ArenaPoisonEffects(Transform parent)
    {
        root = new GameObject("翻滚毒气与浮现骷髅", typeof(MeshFilter), typeof(MeshRenderer));
        root.transform.SetParent(parent, false);
        mesh = new Mesh { name = "复用毒气粒子网格" }; mesh.MarkDynamic();
        atlas = CreateAtlas();
        material = new Material(Shader.Find("Sprites/Default")) { mainTexture = atlas };
        root.GetComponent<MeshFilter>().sharedMesh = mesh;
        var renderer = root.GetComponent<MeshRenderer>();
        renderer.sharedMaterial = material; renderer.sortingOrder = 2;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
    }

    internal void Hide()
    {
        if (root != null) root.SetActive(false);
        CloudCount = SkullCount = 0;
    }

    internal void Tick(Rect safe, Camera camera, double clock)
    {
        root.SetActive(true);
        vertices.Clear(); uv.Clear(); colors.Clear(); triangles.Clear();
        CloudCount = SkullCount = 0;
        float age = (float)(clock % 1200d);
        Rect field = ArenaMap.Field;
        Quaternion billboard = camera.transform.rotation;
        for (int x = 0; x < 17; x++)
        for (int y = 0; y < 14; y++)
        {
            int index = x * 14 + y;
            float seed = Hash(index), phase = seed * Mathf.PI * 2f;
            Vector2 anchor = new(field.xMin + .4f + x * 2.9f, field.yMin + .4f + y * 2.8f);
            anchor += new Vector2(Mathf.Sin(age * .65f + phase), Mathf.Cos(age * .52f + phase)) * .38f;
            if (!field.Contains(anchor) || ArenaPoison.Contains(safe, anchor)) continue;
            Vector3 screen = camera.WorldToViewportPoint(anchor);
            if (screen.z < 0f || screen.x < -.18f || screen.x > 1.18f || screen.y < -.24f || screen.y > 1.15f) continue;
            float depth = ArenaPoison.Depth(safe, anchor);
            float width = Mathf.Min(2.7f + Mathf.Sin(age * 1.1f + phase) * .5f, depth * 2f + .3f);
            float opacity = Mathf.Clamp01(depth * 1.5f);
            // Two slowly rotating, breathing layers give the fog a rolling surface.
            Quad((Vector3)anchor + Vector3.back * .055f, Quaternion.Euler(0f, 0f, age * 11f + phase * 40f),
                new Vector2(width * 1.5f, width), new Color(.30f, .14f, .45f, .48f * opacity), false);
            Quad((Vector3)anchor + billboard * new Vector3(.18f * Mathf.Sin(age + phase), .3f, -.10f),
                billboard * Quaternion.Euler(0f, 0f, -age * 16f + phase * 35f), new Vector2(width, width * .68f),
                new Color(.67f, .76f, .38f, .30f * opacity), false);
            CloudCount += 2;
            if (index % 5 != 1 || depth < .7f) continue;
            float life = Mathf.Repeat(age * .24f + seed, 1f);
            float fade = Mathf.SmoothStep(0f, 1f, life / .22f) * (1f - Mathf.SmoothStep(.58f, 1f, life));
            float size = Mathf.Lerp(.62f, 1.02f, life);
            Vector3 point = (Vector3)anchor + billboard * new Vector3(Mathf.Sin(age * .9f + phase) * .16f, .2f + life * .95f, -.16f);
            Quad(point, billboard * Quaternion.Euler(0f, 0f, Mathf.Sin(age * .8f + phase) * 9f), Vector2.one * size,
                new Color(.80f, .94f, .53f, fade * .65f * opacity), true);
            SkullCount++;
        }
        mesh.Clear(); mesh.SetVertices(vertices); mesh.SetUVs(0, uv); mesh.SetColors(colors);
        mesh.SetTriangles(triangles, 0, false); mesh.RecalculateBounds();
    }

    private static float Hash(int value) => Mathf.Repeat(Mathf.Sin(value * 127.1f + 31.7f) * 43758.5453f, 1f);

    private void Quad(Vector3 at, Quaternion rotation, Vector2 size, Color tint, bool skull)
    {
        int start = vertices.Count;
        Vector3 right = rotation * Vector3.right * (size.x * .5f), up = rotation * Vector3.up * (size.y * .5f);
        vertices.Add(at - right - up); vertices.Add(at - right + up); vertices.Add(at + right + up); vertices.Add(at + right - up);
        float left = skull ? .504f : .004f, rightUv = skull ? .996f : .496f;
        uv.Add(new Vector2(left, .008f)); uv.Add(new Vector2(left, .992f));
        uv.Add(new Vector2(rightUv, .992f)); uv.Add(new Vector2(rightUv, .008f));
        for (int i = 0; i < 4; i++) colors.Add(tint);
        triangles.Add(start); triangles.Add(start + 1); triangles.Add(start + 2);
        triangles.Add(start); triangles.Add(start + 2); triangles.Add(start + 3);
    }

    private static Texture2D CreateAtlas()
    {
        const int side = 128;
        var texture = new Texture2D(side * 2, side, TextureFormat.RGBA32, false)
            { name = "毒气软云与像素骷髅", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
        var pixels = new Color[side * side * 2];
        for (int y = 0; y < side; y++)
        for (int x = 0; x < side; x++)
        {
            Vector2 p = new((x + .5f) / side * 2f - 1f, (y + .5f) / side * 2f - 1f);
            float cloud = 0f;
            for (int lobe = 0; lobe < 6; lobe++)
            {
                float angle = lobe * Mathf.PI / 3f;
                Vector2 center = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * .30f;
                cloud = Mathf.Max(cloud, Mathf.Pow(Mathf.Clamp01(1f - (p - center).magnitude / .64f), 1.5f));
            }
            cloud = Mathf.Max(cloud, Mathf.Clamp01(1f - p.magnitude / .90f) * .8f);
            cloud *= Mathf.SmoothStep(0f, .15f, 1f - Mathf.Max(Mathf.Abs(p.x), Mathf.Abs(p.y)));
            pixels[y * side * 2 + x] = new Color(1f, 1f, 1f, cloud);
            int sx = Mathf.FloorToInt((p.x + 1f) * .5f * 21f) - 2;
            int sy = Mathf.FloorToInt((1f - p.y) * .5f * 21f) - 2;
            if (sx >= 0 && sx < 17 && sy >= 0 && sy < Skull.Length && Skull[sy][sx] == '#')
                pixels[y * side * 2 + x + side] = Color.white;
        }
        texture.SetPixels(pixels); texture.Apply(false, true); return texture;
    }

    public void Dispose()
    {
        Object.Destroy(root); Object.Destroy(mesh); Object.Destroy(material); Object.Destroy(atlas);
    }
}
