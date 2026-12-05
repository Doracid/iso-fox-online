using System;
using UnityEngine;

internal sealed class BuffArrowView : IDisposable
{
    private const double Interval = .26d, Lifetime = .74d;
    private static readonly Vector2[] Origins =
    {
        new(-.71f, .21f), new(.64f, .37f), new(-.34f, .51f),
        new(.44f, .17f), new(-.62f, .40f), new(.34f, .56f)
    };
    private static readonly string[] Pixels =
    {
        ".....+.....", "....+#+....", "...+###+...", "..+#####+..", ".+#######+.", "+#########+",
        "+++#####+++", "...+###+...", "...+###+...", "...+###+...", "....+#+....", ".....+....."
    };
    private Sprite sprite;

    internal SpriteRenderer[] Create(Transform parent)
    {
        if (sprite == null) sprite = ArenaView.CreatePixelIcon("增益向上箭头", Pixels);
        var trail = new SpriteRenderer[3];
        for (int slot = 0; slot < trail.Length; slot++)
        {
            var arrow = new GameObject("增益向上箭头", typeof(SpriteRenderer)).GetComponent<SpriteRenderer>();
            arrow.transform.SetParent(parent, false);
            arrow.sprite = sprite;
            arrow.sortingOrder = 10;
            trail[slot] = arrow;
        }
        return trail;
    }

    internal static void Draw(SpriteRenderer[] trail, Vector3 position, Quaternion rotation, double now,
        ArenaPickupKind kind, ulong actor)
    {
        int index = (int)kind - (int)ArenaPickupKind.MoveSpeed;
        // A continuous cadence lets the arrows keep rising when a buff is renewed.
        double clock = now + .08d * index + .03d * (actor % 11);
        long latest = (long)(clock / Interval);
        Color tint = ArenaView.RewardColor(kind);
        for (int slot = 0; slot < trail.Length; slot++)
        {
            long emission = latest - slot;
            SpriteRenderer arrow = trail[slot];
            float progress = (float)((clock - emission * Interval) / Lifetime);
            arrow.enabled = emission >= 0 && progress < 1f;
            if (!arrow.enabled) continue;

            Vector2 origin = Origins[(int)((emission + index * 2) % Origins.Length)];
            Vector3 offset = rotation * new Vector3(origin.x * (1f + .24f * progress), origin.y + 1.42f * progress, 0f);
            arrow.transform.SetPositionAndRotation(position + offset, rotation);
            arrow.transform.localScale = Vector3.one * Mathf.Lerp(.24f, .37f, Mathf.SmoothStep(0f, 1f, progress * 4f));
            float appear = Mathf.SmoothStep(0f, 1f, progress / .14f);
            float fade = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.52f, 1f, progress));
            tint.a = appear * (1f - fade);
            arrow.color = tint;
        }
    }

    public void Dispose()
    {
        if (sprite == null) return;
        FormAtlas.DestroyOwned(sprite.texture);
        FormAtlas.DestroyOwned(sprite);
    }
}
