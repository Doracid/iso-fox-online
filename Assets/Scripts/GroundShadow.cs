using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

internal sealed class GroundShadow : IDisposable
{
    private static Sprite mask;
    private static int instances;
    private static Material silhouetteMaterial;
    private static readonly Dictionary<(Sprite sprite, bool flipX, bool flipY), CachedFrame> frames = new();
    // Both vectors lie on the XY ground plane. Mirroring a body never mirrors the light.
    private static readonly Vector3 GroundRight = new Vector3(1f, -1f, 0f).normalized * .92f;
    internal static readonly Vector3 CastDirection = new(-.14f, -.86f, 0f);
    private static readonly int MainTexture = Shader.PropertyToID("_MainTex");
    private static readonly int ShadowColor = Shader.PropertyToID("_ShadowColor");
    private readonly Dictionary<(Sprite sprite, bool flipX, bool flipY), CachedFrame> usedFrames = new();
    private readonly MaterialPropertyBlock properties = new();
    private SpriteRenderer renderer;
    private MeshRenderer silhouette;
    private MeshFilter silhouetteFilter;
    private Texture sourceTexture;
    private Sprite currentSprite;
    private Mesh prismMesh;
    private Rect prismFootprint;
    private float prismHeight;
    private bool currentFlipX, currentFlipY, visible = true, disposed;

    private sealed class CachedFrame
    {
        internal Mesh Mesh;
        internal int Users;
    }

    public GroundShadow(Transform groundAnchor, SpriteRenderer artwork, float diameter)
    {
        if (mask == null)
            mask = CreateMask();
        instances++;

        renderer = new GameObject("贴地阴影", typeof(SpriteRenderer)).GetComponent<SpriteRenderer>();
        renderer.transform.SetParent(groundAnchor, false);
        renderer.sortingLayerID = artwork.sortingLayerID;
        renderer.sortingOrder = artwork.sortingOrder - 1;
        renderer.sprite = mask;
        renderer.color = new Color32(12, 19, 29, 78);
        SetDiameter(diameter);

        if (silhouetteMaterial == null)
        {
            Shader shader = Resources.Load<Shader>("CharacterShadow");
            if (shader != null && shader.isSupported)
                silhouetteMaterial = new Material(shader) { name = "角色轮廓投影", hideFlags = HideFlags.DontSave };
        }
        if (silhouetteMaterial != null)
        {
            var projected = new GameObject("角色轮廓投影", typeof(MeshFilter), typeof(MeshRenderer));
            projected.layer = artwork.gameObject.layer;
            projected.transform.SetParent(groundAnchor, false);
            projected.transform.localPosition = Vector3.back * .015f;
            silhouetteFilter = projected.GetComponent<MeshFilter>();
            silhouette = projected.GetComponent<MeshRenderer>();
            silhouette.sharedMaterial = silhouetteMaterial;
            silhouette.sortingLayerID = artwork.sortingLayerID;
            silhouette.sortingOrder = artwork.sortingOrder - 1;
            silhouette.shadowCastingMode = ShadowCastingMode.Off;
            silhouette.receiveShadows = false;
            silhouette.lightProbeUsage = LightProbeUsage.Off;
            silhouette.reflectionProbeUsage = ReflectionProbeUsage.Off;
            silhouette.enabled = false;
        }
    }

    public void SetDiameter(float diameter)
    {
        renderer.transform.localScale = new Vector3(diameter * .62f, diameter * .43f, 1f);
    }

    // Supply idle/walk body artwork, never an attack atlas that also paints projectiles or sparks.
    public void SetFrame(Sprite body, bool flipX, bool flipY = false)
    {
        if (disposed || silhouette == null)
            return;
        if (body == null)
        {
            currentSprite = null;
            silhouetteFilter.sharedMesh = null;
            silhouette.enabled = false;
            return;
        }
        if (sourceTexture != body.texture)
        {
            ReleaseFrames();
            sourceTexture = body.texture;
            properties.SetTexture(MainTexture, sourceTexture);
            properties.SetColor(ShadowColor, new Color32(8, 12, 24, 112));
            silhouette.SetPropertyBlock(properties);
        }
        if (currentSprite != body || currentFlipX != flipX || currentFlipY != flipY)
        {
            var key = (body, flipX, flipY);
            if (!usedFrames.TryGetValue(key, out CachedFrame frame))
            {
                if (!frames.TryGetValue(key, out frame))
                {
                    frame = new CachedFrame { Mesh = ProjectBody(body, flipX, flipY) };
                    frames.Add(key, frame);
                }
                frame.Users++;
                usedFrames.Add(key, frame);
            }
            silhouetteFilter.sharedMesh = frame.Mesh;
            currentSprite = body;
            currentFlipX = flipX;
            currentFlipY = flipY;
        }
        silhouette.enabled = visible;
    }

    // An already-painted isometric box needs a volume projection, not a second flattening of its image.
    public void SetPrism(Rect footprint, float height)
    {
        if (disposed || silhouette == null)
            return;
        if (prismMesh == null || prismFootprint != footprint || !Mathf.Approximately(prismHeight, height))
        {
            ResetFrames();
            prismMesh = PixelPrism(footprint, height);
            prismFootprint = footprint;
            prismHeight = height;
        }
        properties.SetTexture(MainTexture, Texture2D.whiteTexture);
        properties.SetColor(ShadowColor, new Color32(8, 12, 24, 255));
        silhouette.SetPropertyBlock(properties);
        silhouetteFilter.sharedMesh = prismMesh;
        silhouette.transform.localPosition = Vector3.zero;
        silhouette.transform.localScale = Vector3.one;
        // The projected footprint already supplies contact shading; don't stack a circular patch over it.
        renderer.enabled = false;
        silhouette.enabled = visible;
    }

    private static Mesh PixelPrism(Rect footprint, float height)
    {
        var volume = new MapGeometry();
        volume.PrismShadow(footprint, height);
        Mesh outline = volume.Build("投影轮廓采样");
        Vector3[] vertices = outline.vertices;
        int[] triangles = outline.triangles;
        // Rasterize once at body-pixel density; merged horizontal runs retain stepped pixel edges.
        float pixel = Mathf.Max(.012f, footprint.width / 32f);
        int left = Mathf.FloorToInt(outline.bounds.min.x / pixel);
        int right = Mathf.CeilToInt(outline.bounds.max.x / pixel);
        int bottom = Mathf.FloorToInt(outline.bounds.min.y / pixel);
        int top = Mathf.CeilToInt(outline.bounds.max.y / pixel);
        var raster = new MapGeometry();
        for (int y = bottom; y < top; y++)
        {
            int run = right;
            for (int x = left; x <= right; x++)
            {
                bool inside = x < right && Contains(new Vector2((x + .5f) * pixel, (y + .5f) * pixel));
                if (inside && run == right) run = x;
                if (inside || run == right) continue;
                float fade = Mathf.InverseLerp(bottom, top, y);
                raster.Tile(new Rect(run * pixel, y * pixel, (x - run) * pixel, pixel), -.018f,
                    new Color(1f, 1f, 1f, Mathf.Lerp(.25f, .37f, fade)));
                run = right;
            }
        }
        Object.Destroy(outline);
        return raster.Build("方块体积投影");

        bool Contains(Vector2 point)
        {
            for (int i = 0; i < triangles.Length; i += 3)
            {
                Vector2 a = vertices[triangles[i]], b = vertices[triangles[i + 1]], c = vertices[triangles[i + 2]];
                float first = Cross(b - a, point - a), second = Cross(c - b, point - b), third = Cross(a - c, point - c);
                if (first >= 0f && second >= 0f && third >= 0f || first <= 0f && second <= 0f && third <= 0f)
                    return true;
            }
            return false;
        }
        static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;
    }

    // Floating pickups keep their anchor on the floor; height only offsets the cast along the light.
    public void SetProjection(float scale, float elevation)
    {
        if (silhouette == null || disposed)
            return;
        silhouette.transform.localScale = new Vector3(scale, scale, 1f);
        silhouette.transform.localPosition = CastDirection * Mathf.Max(0f, elevation) + Vector3.back * .015f;
    }

    public void SetVisible(bool value)
    {
        visible = value;
        if (renderer != null)
            renderer.enabled = value && prismMesh == null;
        if (silhouette != null)
            silhouette.enabled = value && silhouetteFilter.sharedMesh != null;
    }

    public void ResetFrames()
    {
        if (disposed)
            return;
        ReleaseFrames();
        sourceTexture = null;
        currentSprite = null;
        if (silhouette != null)
        {
            silhouetteFilter.sharedMesh = null;
            silhouette.enabled = false;
        }
    }

    private void ReleaseFrames()
    {
        if (prismMesh != null)
            Object.Destroy(prismMesh);
        prismMesh = null;
        foreach (var entry in usedFrames)
            if (--entry.Value.Users == 0)
            {
                Object.Destroy(entry.Value.Mesh);
                frames.Remove(entry.Key);
            }
        usedFrames.Clear();
    }

    private static Mesh ProjectBody(Sprite body, bool flipX, bool flipY)
    {
        Vector2[] source = body.vertices;
        var positions = new Vector3[source.Length];
        var colors = new Color32[source.Length];
        float height = Mathf.Max(.01f, body.bounds.max.y);
        for (int i = 0; i < source.Length; i++)
        {
            Vector2 point = source[i];
            if (flipX) point.x = -point.x;
            if (flipY) point.y = -point.y;
            positions[i] = GroundRight * point.x + CastDirection * point.y;
            byte alpha = (byte)Mathf.RoundToInt(255f * Mathf.Lerp(1f, .52f, Mathf.Clamp01(point.y / height)));
            colors[i] = new Color32(255, 255, 255, alpha);
        }
        ushort[] sourceIndices = body.triangles;
        var triangles = new int[sourceIndices.Length];
        for (int i = 0; i < triangles.Length; i++)
            triangles[i] = sourceIndices[i];
        // Sprite UVs also handle atlas packing. No texture readback or generated texture per frame.
        var mesh = new Mesh { name = "贴地轮廓 " + body.name, vertices = positions,
            uv = body.uv, colors32 = colors, triangles = triangles };
        mesh.RecalculateBounds();
        return mesh;
    }

    public void Dispose()
    {
        if (disposed)
            return;
        SetVisible(false);
        disposed = true;
        ReleaseFrames();
        if (silhouette != null)
            Object.Destroy(silhouette.gameObject);
        if (renderer != null)
            Object.Destroy(renderer.gameObject);
        renderer = null;

        if (--instances == 0 && mask != null)
        {
            Object.Destroy(mask.texture);
            Object.Destroy(mask);
            mask = null;
            if (silhouetteMaterial != null)
                Object.Destroy(silhouetteMaterial);
            silhouetteMaterial = null;
        }
    }

    private static Sprite CreateMask()
    {
        const int size = 64;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp
        };
        var pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = (x + 0.5f) * 2f / size - 1f;
                float dy = (y + 0.5f) * 2f / size - 1f;
                float radius = Mathf.Sqrt(dx * dx + dy * dy);
                float edge = Mathf.InverseLerp(0.28f, 0.96f, radius);
                byte alpha = (byte)Mathf.RoundToInt(255f * (1f - Mathf.SmoothStep(0f, 1f, edge)));
                pixels[y * size + x] = new Color32(255, 255, 255, alpha);
            }
        }
        texture.SetPixels32(pixels);
        texture.Apply(false, true);
        return Sprite.Create(texture, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), size, 0, SpriteMeshType.FullRect);
    }
}
