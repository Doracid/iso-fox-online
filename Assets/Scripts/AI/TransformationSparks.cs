using System;
using UnityEngine;
using Object = UnityEngine.Object;

internal sealed class TransformationSparks : IDisposable
{
    private const int ParticleCount = 12;
    private static readonly Color Gold = new(1f, 0.81f, 0.37f);
    private static readonly Color Mint = new(0.32f, 0.9f, 0.77f);
    private readonly Transform root;
    private readonly Transform camera;
    private readonly SpriteRenderer[] particles = new SpriteRenderer[ParticleCount];
    private readonly Texture2D texture;
    private readonly Sprite sprite;

    public TransformationSparks(Transform player, Transform camera)
    {
        this.camera = camera;
        root = new GameObject("变身粒子").transform;
        root.SetParent(player, false);

        const int size = 7;
        texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
        var pixels = new Color32[size * size];
        for (int i = 0; i < size; i++)
        {
            byte alpha = (byte)(i == 0 || i == size - 1 ? 150 : 255);
            pixels[3 * size + i] = pixels[i * size + 3] = new Color32(255, 255, 255, alpha);
        }
        texture.SetPixels32(pixels);
        texture.Apply(false, true);
        sprite = Sprite.Create(texture, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), size, 0, SpriteMeshType.FullRect);

        for (int i = 0; i < particles.Length; i++)
        {
            var particle = new GameObject("火花", typeof(SpriteRenderer)).GetComponent<SpriteRenderer>();
            particle.transform.SetParent(root, false);
            particle.sprite = sprite;
            particles[i] = particle;
        }
    }

    public void Show(double now, float elevation = 0f)
    {
        root.localPosition = root.parent.InverseTransformVector(Vector3.back * elevation);
        if (!root.gameObject.activeSelf)
            root.gameObject.SetActive(true);
        if (camera != null)
            root.rotation = camera.rotation;

        float time = (float)(now % 30d);
        for (int i = 0; i < particles.Length; i++)
        {
            SpriteRenderer particle = particles[i];
            float phase = i / (float)particles.Length;
            float height = Mathf.Repeat(time * 0.8f + phase, 1f);
            float angle = (time * 0.6f + phase * 2f) * 2f * Mathf.PI;
            float depth = Mathf.Sin(angle);
            var point = new Vector3(0.86f * Mathf.Cos(angle), 0.15f + 1.23f * height + 0.25f * depth, 0f);
            particle.transform.localPosition = point;
            float twinkle = 0.5f + 0.5f * Mathf.Sin(3f * angle + i);
            particle.transform.localScale = Vector3.one * Mathf.Lerp(0.10f, 0.20f, twinkle);
            Color tint = i % 3 == 0 ? Mint : Gold;
            tint.a = Mathf.Sin(height * Mathf.PI) * Mathf.Lerp(0.55f, 1f, twinkle);
            particle.color = tint;
            particle.sortingOrder = depth > 0f ? 4 : 2;
        }
    }

    public void Hide()
    {
        if (root.gameObject.activeSelf)
            root.gameObject.SetActive(false);
    }

    public void Dispose()
    {
        Object.Destroy(root.gameObject);
        Object.Destroy(sprite);
        Object.Destroy(texture);
    }
}
