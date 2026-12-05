using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

internal sealed class FormSwitchEffect : IDisposable
{
    private const float ScatterTime = .24f;
    private const float GatherTime = .38f;
    private const int ParticleCount = 180;
    private readonly SpriteRenderer artwork;
    private readonly bool previousRenderingOff;
    private readonly MeshRenderer renderer;
    private readonly Mesh mesh;
    private readonly Material material;
    private readonly Shape outgoing;
    private readonly double started = Time.unscaledTimeAsDouble;
    private Shape incoming;
    private readonly Vector3[] vertices = new Vector3[ParticleCount * 4];
    private readonly Color32[] colors = new Color32[ParticleCount * 4];

    private sealed class Shape
    {
        internal readonly List<Vector2> Pixels = new();
        internal float Size;
    }

    internal static FormSwitchEffect Start(SpriteRenderer artwork)
    {
        Shader shader = Shader.Find("Sprites/Default");
        if (artwork.sprite == null || shader == null) return null;
        Shape shape = Capture(artwork);
        return shape == null ? null : new FormSwitchEffect(artwork, shader, shape);
    }

    private FormSwitchEffect(SpriteRenderer artwork, Shader shader, Shape shape)
    {
        this.artwork = artwork;
        outgoing = shape;
        previousRenderingOff = artwork.forceRenderingOff;

        var root = new GameObject("形态切换 · 白色像素粒子", typeof(MeshFilter), typeof(MeshRenderer));
        root.layer = artwork.gameObject.layer;
        root.transform.SetParent(artwork.transform, false);
        renderer = root.GetComponent<MeshRenderer>();
        renderer.sortingLayerID = artwork.sortingLayerID;
        renderer.sortingOrder = artwork.sortingOrder + 1;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        material = new Material(shader) { mainTexture = Texture2D.whiteTexture };
        renderer.sharedMaterial = material;
        mesh = new Mesh { name = "变身像素粒子" };
        mesh.MarkDynamic();
        root.GetComponent<MeshFilter>().sharedMesh = mesh;
        Paint(0f);
        var indices = new int[ParticleCount * 6];
        for (int i = 0; i < ParticleCount; i++)
        {
            int index = i * 6, vertex = i * 4;
            indices[index] = indices[index + 3] = vertex;
            indices[index + 1] = vertex + 1;
            indices[index + 2] = indices[index + 4] = vertex + 2;
            indices[index + 5] = vertex + 3;
        }
        mesh.triangles = indices;
        artwork.forceRenderingOff = true;
    }

    internal bool Tick()
    {
        float age = (float)(Time.unscaledTimeAsDouble - started);
        if (artwork == null || !artwork.enabled || age >= ScatterTime + GatherTime) return false;
        if (age >= ScatterTime && incoming == null)
            incoming = Capture(artwork) ?? outgoing;
        Paint(age);
        return true;
    }

    private void Paint(float age)
    {
        bool gathering = incoming != null;
        float travel = gathering ? Mathf.SmoothStep(0f, 1f, (age - ScatterTime) / GatherTime)
            : 1f - Mathf.Pow(1f - Mathf.Clamp01(age / ScatterTime), 3f);
        Shape target = incoming ?? outgoing;
        for (int i = 0; i < ParticleCount; i++)
        {
            Vector2 from = outgoing.Pixels[i * outgoing.Pixels.Count / ParticleCount];
            Vector2 to = target.Pixels[i * target.Pixels.Count / ParticleCount];
            float angle = i * 2.39996f;
            float spread = .32f + .52f * Mathf.Repeat((i + 1) * .38197f, 1f);
            Vector2 scattered = from + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle) + .46f) * spread;
            Vector2 at = gathering ? Vector2.Lerp(scattered, to, travel) : Vector2.Lerp(from, scattered, travel);
            float compactness = gathering ? travel : 1f - travel;
            float half = Mathf.Lerp(.016f, target.Size * .52f, compactness);
            byte alpha = (byte)Mathf.Lerp(140f + (i % 5) * 13f, 255f, compactness);
            var color = new Color32(255, 255, 255, alpha);
            int vertex = i * 4;
            vertices[vertex] = new Vector3(at.x - half, at.y - half, 0);
            vertices[vertex + 1] = new Vector3(at.x - half, at.y + half, 0);
            vertices[vertex + 2] = new Vector3(at.x + half, at.y + half, 0);
            vertices[vertex + 3] = new Vector3(at.x + half, at.y - half, 0);
            colors[vertex] = colors[vertex + 1] = colors[vertex + 2] = colors[vertex + 3] = color;
        }
        mesh.vertices = vertices;
        mesh.colors32 = colors;
        mesh.RecalculateBounds();
    }

    private static Shape Capture(SpriteRenderer artwork)
    {
        Sprite sprite = artwork.sprite;
        if (sprite == null) return null;
        Rect rect = sprite.rect;
        int width = (int)rect.width, height = (int)rect.height;
        if (width == 0 || height == 0) return null;
        Color[] pixels;
        try { pixels = ReadPixels(sprite.texture, rect, width, height); }
        catch (UnityException) { return null; }
        int stride = Mathf.Max(1, Mathf.CeilToInt(Mathf.Sqrt(width * height / 330f)));
        var shape = new Shape { Size = stride / sprite.pixelsPerUnit };
        for (int y = 0; y < height; y += stride)
        for (int x = 0; x < width; x += stride)
        {
            int sampleX = Mathf.Min(x + stride / 2, width - 1);
            int sampleY = Mathf.Min(y + stride / 2, height - 1);
            if (pixels[sampleY * width + sampleX].a < .4f) continue;
            var position = new Vector2(sampleX + .5f - sprite.pivot.x, sampleY + .5f - sprite.pivot.y)
                / sprite.pixelsPerUnit;
            if (artwork.flipX) position.x = -position.x;
            if (artwork.flipY) position.y = -position.y;
            shape.Pixels.Add(position);
        }
        return shape.Pixels.Count > 0 ? shape : null;
    }

    private static Color[] ReadPixels(Texture2D texture, Rect rect, int width, int height)
    {
        if (texture.isReadable)
            return texture.GetPixels((int)rect.x, (int)rect.y, width, height);

        var temporary = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32);
        RenderTexture previous = RenderTexture.active;
        var readable = new Texture2D(width, height, TextureFormat.RGBA32, false);
        try
        {
            Graphics.Blit(texture, temporary, new Vector2(rect.width / texture.width, rect.height / texture.height),
                new Vector2(rect.x / texture.width, rect.y / texture.height));
            RenderTexture.active = temporary;
            readable.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
            return readable.GetPixels();
        }
        finally
        {
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(temporary);
            Object.Destroy(readable);
        }
    }

    public void Dispose()
    {
        if (artwork != null) artwork.forceRenderingOff = previousRenderingOff;
        if (renderer != null)
        {
            renderer.enabled = false;
            Object.Destroy(renderer.gameObject);
        }
        Object.Destroy(material);
        Object.Destroy(mesh);
    }
}
