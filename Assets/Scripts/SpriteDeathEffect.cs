using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

public sealed class SpriteDeathEffect : MonoBehaviour
{
    private const int TilesAcross = 18;
    private static readonly int MainTexture = Shader.PropertyToID("_MainTex");
    private static readonly int AlphaTexture = Shader.PropertyToID("_AlphaTex");
    private static readonly int UseAlphaTexture = Shader.PropertyToID("_UseAlphaTex");
    private static readonly int Tint = Shader.PropertyToID("_Tint");
    private static readonly int Shape = Shader.PropertyToID("_Shape");
    private static readonly int Spread = Shader.PropertyToID("_Spread");
    private static readonly int ImpactOffset = Shader.PropertyToID("_ImpactOffset");
    private static readonly int Progress = Shader.PropertyToID("_Progress");

    private readonly struct Corner
    {
        public readonly Vector2 Position;
        public readonly Vector2 Uv;

        public Corner(Vector2 position, Vector2 uv) { Position = position; Uv = uv; }

        public static Corner Lerp(Corner a, Corner b, float t)
            => new Corner(Vector2.LerpUnclamped(a.Position, b.Position, t), Vector2.LerpUnclamped(a.Uv, b.Uv, t));
    }

    internal static int ActiveCount { get; private set; }

    private Mesh mesh;
    private Material material;
    private RenderTexture bodyTexture;
    private RenderTexture alphaTexture;
    private MeshRenderer particles;
    private MaterialPropertyBlock properties;
    private double started;
    private MatchArena arena;
    private double Now => arena != null ? arena.VisualClock : Time.unscaledTimeAsDouble;
    private float duration;
    private bool counted;

    /// <summary>Plays a detached copy of the current sprite frame. The caller controls the original renderer.</summary>
    public static SpriteDeathEffect Play(SpriteRenderer source, float duration = 0.55f, float spread = 0.95f,
        Transform parent = null, Vector3 worldKnockback = default)
    {
        if (source == null || source.sprite == null || duration <= 0f || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            return null;

        Shader shader = Resources.Load<Shader>("SpriteDeathFragments");
        if (shader == null || !shader.isSupported)
            return null;

        var instance = new GameObject("精灵消散粒子", typeof(MeshFilter), typeof(MeshRenderer), typeof(SpriteDeathEffect))
            .GetComponent<SpriteDeathEffect>();
        instance.transform.SetPositionAndRotation(source.transform.position, source.transform.rotation);
        instance.transform.localScale = source.transform.lossyScale;
        if (parent != null)
            instance.transform.SetParent(parent, true);
        instance.Initialize(source, shader, duration, Mathf.Max(0f, spread), instance.transform.InverseTransformVector(worldKnockback));
        return instance;
    }

    internal static void PlayQuads(Vector3 position, Vector3[] quads, Color[] colors, Transform parent, Vector3 knockback)
    {
        Shader shader = Resources.Load<Shader>("SpriteDeathFragments");
        if (shader == null || !shader.isSupported)
            return;
        var effect = new GameObject("模型消散粒子", typeof(MeshFilter), typeof(MeshRenderer), typeof(SpriteDeathEffect))
            .GetComponent<SpriteDeathEffect>();
        effect.transform.SetParent(parent, false);
        effect.transform.position = position;
        effect.mesh = BuildQuadFragments(quads, colors);
        effect.mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 5f);
        effect.properties = new MaterialPropertyBlock();
        effect.properties.SetColor(Tint, Color.white);
        effect.properties.SetVector(Shape, new Vector4(0, 0, .72f, 1f));
        effect.properties.SetFloat(Spread, .9f);
        effect.properties.SetVector(ImpactOffset, knockback);
        effect.Begin(shader, 0, 5, .55f);
    }

    private void Initialize(SpriteRenderer source, Shader shader, float seconds, float spread, Vector3 impactOffset)
    {
        Sprite sprite = source.sprite;
        Vector2 flip = new(source.flipX ? -1f : 1f, source.flipY ? -1f : 1f);
        Bounds bounds = sprite.bounds;
        float span = Mathf.Max(bounds.size.x, bounds.size.y, 0.0001f);
        Vector2 center = Vector2.Scale(bounds.center, flip);
        Vector2[] uv = sprite.uv;
        Rect region = TextureRegion(sprite.texture, uv);
        bodyTexture = CopyTextureRegion(sprite.texture, region, RenderTextureReadWrite.Default);
        if (sprite.associatedAlphaSplitTexture != null)
            alphaTexture = CopyTextureRegion(sprite.associatedAlphaSplitTexture, region, RenderTextureReadWrite.Linear);
        mesh = BuildFragments(sprite, uv, region, flip, span / TilesAcross);
        var cullBounds = new Bounds(center, bounds.size);
        cullBounds.Expand(span * (spread * 3f + 0.25f));
        Vector3 impactMin = cullBounds.min + impactOffset;
        Vector3 impactMax = cullBounds.max + impactOffset;
        cullBounds.Encapsulate(impactMin);
        cullBounds.Encapsulate(impactMax);
        mesh.bounds = cullBounds;
        properties = new MaterialPropertyBlock();
        properties.SetTexture(MainTexture, bodyTexture);
        if (alphaTexture != null)
            properties.SetTexture(AlphaTexture, alphaTexture);
        properties.SetFloat(UseAlphaTexture, alphaTexture != null ? 1f : 0f);
        properties.SetColor(Tint, source.color);
        properties.SetVector(Shape, new Vector4(center.x, center.y, span, 0f));
        properties.SetFloat(Spread, spread);
        properties.SetVector(ImpactOffset, impactOffset);
        Begin(shader, source.sortingLayerID, source.sortingOrder + 1, seconds);
    }

    private void Begin(Shader shader, int layer, int order, float seconds)
    {
        GetComponent<MeshFilter>().sharedMesh = mesh;
        material = new Material(shader);
        particles = GetComponent<MeshRenderer>();
        particles.sharedMaterial = material;
        particles.sortingLayerID = layer;
        particles.sortingOrder = order;
        particles.SetPropertyBlock(properties);
        arena = GetComponentInParent<MatchArena>();
        started = Now;
        duration = seconds;
        if (!counted)
        {
            counted = true;
            ActiveCount++;
        }
    }

    private static Mesh BuildQuadFragments(Vector3[] quads, Color[] tints)
    {
        const int cells = 8;
        var points = new List<Vector3>(quads.Length * cells * cells);
        var centers = new List<Vector3>(points.Capacity);
        var colors = new List<Color>(points.Capacity);
        var faces = new List<int>(points.Capacity * 3 / 2);
        for (int face = 0; face < quads.Length; face += 4)
        {
            Vector3 origin = quads[face];
            Vector3 across = (quads[face + 1] - origin) / cells;
            Vector3 down = (quads[face + 3] - origin) / cells;
            for (int x = 0; x < cells; x++)
            for (int y = 0; y < cells; y++)
            {
                Vector3 corner = origin + across * x + down * y;
                Vector3 center = corner + (across + down) * .5f;
                int start = points.Count;
                points.Add(corner);
                points.Add(corner + across);
                points.Add(corner + across + down);
                points.Add(corner + down);
                for (int vertex = 0; vertex < 4; vertex++)
                {
                    centers.Add(center);
                    colors.Add(tints[face]);
                }
                faces.Add(start); faces.Add(start + 1); faces.Add(start + 2);
                faces.Add(start); faces.Add(start + 2); faces.Add(start + 3);
            }
        }
        var fragments = new Mesh { name = "模型消散碎片" };
        fragments.SetVertices(points);
        fragments.SetUVs(1, centers);
        fragments.SetColors(colors);
        fragments.SetTriangles(faces, 0);
        return fragments;
    }

    private void LateUpdate()
    {
        float progress = (float)((Now - started) / duration);
        if (progress >= 1f)
        {
            particles.enabled = false;
            Destroy(gameObject);
            return;
        }
        properties.SetFloat(Progress, progress);
        particles.SetPropertyBlock(properties);
    }

    private void OnDestroy()
    {
        if (counted)
        {
            counted = false;
            ActiveCount = Mathf.Max(0, ActiveCount - 1);
        }
        if (mesh != null)
            Destroy(mesh);
        if (material != null)
            Destroy(material);
        if (bodyTexture != null)
            RenderTexture.ReleaseTemporary(bodyTexture);
        if (alphaTexture != null)
            RenderTexture.ReleaseTemporary(alphaTexture);
    }

    private static Rect TextureRegion(Texture2D texture, Vector2[] uv)
    {
        Vector2 low = Vector2.one;
        Vector2 high = Vector2.zero;
        foreach (Vector2 point in uv)
        {
            low = Vector2.Min(low, point);
            high = Vector2.Max(high, point);
        }
        return Rect.MinMaxRect(
            Mathf.Max(0f, (Mathf.Floor(low.x * texture.width) - 1f) / texture.width),
            Mathf.Max(0f, (Mathf.Floor(low.y * texture.height) - 1f) / texture.height),
            Mathf.Min(1f, (Mathf.Ceil(high.x * texture.width) + 1f) / texture.width),
            Mathf.Min(1f, (Mathf.Ceil(high.y * texture.height) + 1f) / texture.height));
    }

    private static RenderTexture CopyTextureRegion(Texture2D source, Rect region, RenderTextureReadWrite colorSpace)
    {
        Vector2 size = Vector2.Scale(region.size, new Vector2(source.width, source.height));
        float scale = Mathf.Min(1f, 256f / Mathf.Max(size.x, size.y));
        var copy = RenderTexture.GetTemporary(Mathf.Max(1, Mathf.RoundToInt(size.x * scale)),
            Mathf.Max(1, Mathf.RoundToInt(size.y * scale)), 0, RenderTextureFormat.ARGB32, colorSpace);
        copy.filterMode = source.filterMode == FilterMode.Point ? FilterMode.Point : FilterMode.Bilinear;
        copy.wrapMode = TextureWrapMode.Clamp;
        RenderTexture previousTarget = RenderTexture.active;
        bool previousSrgb = GL.sRGBWrite;
        GL.sRGBWrite = copy.sRGB;
        Graphics.Blit(source, copy, region.size, region.position);
        GL.sRGBWrite = previousSrgb;
        RenderTexture.active = previousTarget;
        return copy;
    }

    private static Mesh BuildFragments(Sprite sprite, Vector2[] uv, Rect region, Vector2 flip, float tileSize)
    {
        Vector2[] positions = sprite.vertices;
        ushort[] triangles = sprite.triangles;
        Vector2 inverseRegion = new(1f / region.width, 1f / region.height);
        Vector2 minimum = sprite.bounds.min;
        var points = new List<Vector3>(TilesAcross * TilesAcross * 4);
        var coordinates = new List<Vector2>(points.Capacity);
        var tileCenters = new List<Vector2>(points.Capacity);
        var faces = new List<int>(TilesAcross * TilesAcross * 6);
        var polygon = new Corner[8];
        var clipped = new Corner[8];

        // Clip the source triangles into tiles so tight-packed and rotated atlases keep their original silhouette and UVs.
        for (int tri = 0; tri < triangles.Length; tri += 3)
        {
            int i = triangles[tri], j = triangles[tri + 1], k = triangles[tri + 2];
            Vector2 a = positions[i], b = positions[j], c = positions[k];
            Vector2 low = Vector2.Min(a, Vector2.Min(b, c));
            Vector2 high = Vector2.Max(a, Vector2.Max(b, c));
            Vector2Int from = Vector2Int.FloorToInt((low - minimum) / tileSize);
            Vector2Int to = Vector2Int.FloorToInt((high - minimum) / tileSize);
            for (int y = from.y; y <= to.y; y++)
            for (int x = from.x; x <= to.x; x++)
            {
                float left = minimum.x + x * tileSize;
                float bottom = minimum.y + y * tileSize;
                polygon[0] = new Corner(a, uv[i]);
                polygon[1] = new Corner(b, uv[j]);
                polygon[2] = new Corner(c, uv[k]);
                int count = Clip(polygon, 3, clipped, 0, left, 1f);
                count = Clip(clipped, count, polygon, 0, left + tileSize, -1f);
                count = Clip(polygon, count, clipped, 1, bottom, 1f);
                count = Clip(clipped, count, polygon, 1, bottom + tileSize, -1f);
                if (count < 3)
                    continue;

                Vector2 center = Vector2.Scale(new Vector2(left + tileSize * 0.5f, bottom + tileSize * 0.5f), flip);
                int first = points.Count;
                for (int vertex = 0; vertex < count; vertex++)
                {
                    points.Add(Vector2.Scale(polygon[vertex].Position, flip));
                    coordinates.Add(Vector2.Scale(polygon[vertex].Uv - region.position, inverseRegion));
                    tileCenters.Add(center);
                }
                for (int vertex = 1; vertex < count - 1; vertex++)
                {
                    faces.Add(first);
                    faces.Add(first + vertex);
                    faces.Add(first + vertex + 1);
                }
            }
        }

        var result = new Mesh { name = "精灵消散碎片" };
        if (points.Count > ushort.MaxValue)
            result.indexFormat = IndexFormat.UInt32;
        result.SetVertices(points);
        result.SetUVs(0, coordinates);
        result.SetUVs(1, tileCenters);
        result.SetTriangles(faces, 0);
        return result;
    }

    private static int Clip(Corner[] input, int count, Corner[] output, int axis, float edge, float sign)
    {
        if (count == 0)
            return 0;

        int written = 0;
        Corner previous = input[count - 1];
        float previousDistance = (previous.Position[axis] - edge) * sign;
        for (int n = 0; n < count; n++)
        {
            Corner current = input[n];
            float distance = (current.Position[axis] - edge) * sign;
            if ((previousDistance < 0f && distance > 0f) || (previousDistance > 0f && distance < 0f))
                output[written++] = Corner.Lerp(previous, current, previousDistance / (previousDistance - distance));
            if (distance >= 0f)
                output[written++] = current;
            previous = current;
            previousDistance = distance;
        }
        return written;
    }
}
