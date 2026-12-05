using System;
using UnityEngine;
using Object = UnityEngine.Object;

internal sealed class TransfigurationMage : IDisposable
{
    private const float FacingRadius = 4.5f;
    private const float FacingDeadZone = .12f;
    private const int IdleFrames = 2;
    private static readonly Vector3 Position = CapitalLayout.Witch;

    private readonly Camera camera;
    private readonly FoxChatBubbles speech;
    private readonly GameObject actor;
    private readonly SpriteRenderer renderer;
    private readonly GroundShadow shadow;
    private readonly Texture2D idleTexture;
    private readonly Sprite[] idle = new Sprite[IdleFrames * 2];
    private bool facingRight;

    public TransfigurationMage(Canvas canvas)
    {
        camera = Camera.main;
        speech = new FoxChatBubbles(canvas, false, null, null, mageSpeech: true);
        var texture = Resources.Load<Texture2D>("MageIdle");
        if (texture == null || camera == null)
            return;

        actor = new GameObject("变身魔法师");
        actor.transform.position = Position;
        renderer = new GameObject("女巫精灵", typeof(SpriteRenderer)).GetComponent<SpriteRenderer>();
        renderer.transform.SetParent(actor.transform, false);
        renderer.transform.rotation = camera.transform.rotation;
        renderer.sortingOrder = 3;
        renderer.spriteSortPoint = SpriteSortPoint.Pivot;
        if (SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null)
            shadow = new GroundShadow(actor.transform, renderer, 0.94f);
        int width = texture.width / IdleFrames;
        idleTexture = BuildDirectionalIdle(texture, width);
        for (int index = 0; index < idle.Length; index++)
            idle[index] = Sprite.Create(idleTexture, new Rect(index * width, 0, width, texture.height),
                new Vector2(0.5f, 0.11f), texture.height / 1.9f, 0, SpriteMeshType.FullRect);
    }

    private static Texture2D BuildDirectionalIdle(Texture2D source, int frameWidth)
    {
        int stride = source.width * 2;
        var original = source.GetPixels32();
        var pixels = new Color32[stride * source.height];
        for (int y = 0; y < source.height; y++)
        {
            Array.Copy(original, y * source.width, pixels, y * stride, source.width);
            int rowFromTop = source.height - 1 - y;
            for (int frame = 0; frame < IdleFrames; frame++)
            {
                int left = y * source.width + frame * frameWidth;
                int right = y * stride + source.width + frame * frameWidth;
                for (int x = 0; x < frameWidth; x++)
                {
                    Color32 color = original[left + x];
                    if (color.a == 0 || IsBroomPixel(color, x, rowFromTop)) continue;
                    pixels[right + frameWidth - 1 - x] = color;
                }
                for (int x = 0; x < frameWidth; x++)
                {
                    Color32 color = original[left + x];
                    if (color.a != 0 && IsBroomPixel(color, x, rowFromTop))
                        pixels[right + x] = color;
                }
            }
        }
        var sheet = new Texture2D(stride, source.height, TextureFormat.RGBA32, false)
        {
            name = "魔女双向待机", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp
        };
        sheet.SetPixels32(pixels);
        sheet.Apply(false, true);
        return sheet;
    }

    // The broom shaft uses its own two colors. Its bristles share some colors with the witch.
    private static bool IsBroomPixel(Color32 color, int x, int rowFromTop) => rowFromTop >= 22
        && ((rowFromTop >= 32 && x >= 29) || (color.r, color.g, color.b) is (143, 86, 59) or (217, 160, 102));

    public static bool CanInteract(Vector2 position)
    {
        return Mathf.Abs(position.x - Position.x) <= 1.5f && Mathf.Abs(position.y - Position.y) <= 1.5f;
    }

    internal bool CanEnterCottage(Vector2 position) =>
        Vector2.Distance(position, CapitalLayout.CottageDoor) <= 1.1f;

    internal static bool IsNearCottage(Vector2 position) =>
        (position - CapitalLayout.Cottage).sqrMagnitude <= 2.65f * 2.65f;

    internal bool WitchOnScreen()
    {
        if (camera == null) return false;
        Vector3 screen = camera.WorldToScreenPoint(Position);
        return screen.z > 0 && camera.pixelRect.Contains(screen);
    }

    public void Layout(string line, Vector2 playerPosition)
    {
        double now = Time.unscaledTimeAsDouble;
        if (renderer != null)
        {
            Vector3 offset = (Vector3)playerPosition - Position;
            if (camera != null && offset.sqrMagnitude <= FacingRadius * FacingRadius)
            {
                float screenSide = Vector3.Dot(offset, camera.transform.right);
                if (Mathf.Abs(screenSide) > FacingDeadZone)
                    facingRight = screenSide > 0f;
            }

            int frameIndex = (int)(now * 2.2d) % IdleFrames + (facingRight ? IdleFrames : 0);
            Sprite frame = idle[frameIndex];
            if (renderer.sprite != frame)
            {
                renderer.sprite = frame;
                shadow?.SetFrame(frame, false);
            }
        }
        if (camera != null)
            speech.ShowLine(Position + camera.transform.up * 1.84f, line);
    }

    public void Dispose()
    {
        speech.Dispose();
        shadow?.Dispose();
        if (actor != null)
            Object.Destroy(actor);
        foreach (Sprite frame in idle)
            if (frame != null)
                Object.Destroy(frame);
        if (idleTexture != null)
            Object.Destroy(idleTexture);
    }
}
