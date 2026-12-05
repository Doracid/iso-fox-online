using System;
using System.IO;
using System.Security.Cryptography;
using UnityEngine;

public sealed class FormAtlas : IDisposable
{
    public const int Columns = 8;
    public const int Rows = 8;
    public const int Cell = 52;
    public const int Size = Columns * Cell;
    public const int MaxBytes = 384 * 1024;
    public const int Directions = 8;
    public const string EightDirectionMode = "drawn-eight-directions";
    public const string FoxSheetMode = "drawn-fox-sheet";
    public const int FoxColumns = 6;
    public const int FoxRows = 5;
    public const int FoxWidth = FoxColumns * Cell;
    public const int FoxHeight = FoxRows * Cell;

    // Measured from the original FoxAtlas at 27 pixels per unit.
    private const float FoxVisibleSpan = 38f / 27f;
    private const float MaxVisibleSpan = 46f / 27f;
    internal const float FoxFootDepth = 4f / 27f;

    public string Id { get; }
    public string Name { get; }
    public byte[] Png { get; }
    public Texture2D Texture { get; }
    public int CellSize { get; }
    public int DirectionCount { get; }
    public float ShadowDiameter { get; }
    public bool IsFoxSheet { get; }
    internal FormCombat Combat { get; }
    public bool HasEightDirections => DirectionCount == Directions;
    private bool IsWhitebox { get; }
    private readonly Sprite[] sprites = new Sprite[Directions * Columns];
    internal float OverheadHeight { get; }
    private readonly int[] frameSoles = new int[Directions * Columns];
    private readonly int frameColumns;

    public FormAtlas(string name, byte[] png) : this(name, png, false) { }

    internal FormAtlas(string name, byte[] png, bool staticWhitebox)
    {
        if (!ValidHeader(png))
            throw new InvalidDataException("形态图片需要是 312 × 260 的狐狸格式 PNG，或已支持的旧版图集。");
        Name = string.IsNullOrWhiteSpace(name) ? "新形态" : name;
        Png = png;
        Id = Hash(png);
        Texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        try
        {
            Combat = FormCombat.Read(png);
            FormLibrary.ApplyDefaultBalance(Id, Combat);
            IsWhitebox = staticWhitebox || Combat?.workshopWhitebox == true;
            if (!Texture.LoadImage(IsWhitebox ? WorkshopAtlas.Whitebox() : png, false) || !ValidSize(Texture.width, Texture.height))
                throw new InvalidDataException("形态图片无法读取。");
            IsFoxSheet = Texture.width == FoxWidth;
            frameColumns = IsFoxSheet ? FoxColumns : Columns;
            CellSize = Texture.width / frameColumns;
            int textureRows = Texture.height / CellSize;
            Texture.filterMode = FilterMode.Point;
            Texture.wrapMode = TextureWrapMode.Clamp;
            Color32[] pixels = Texture.GetPixels32();
            DirectionCount = IsFoxSheet ? Directions : FoxRows;
            int legacyPadding = (textureRows - FoxRows) * CellSize * Texture.width;
            if (!IsFoxSheet)
                for (int i = 0; i < legacyPadding; i++)
                    if (pixels[i].a >= 32)
                    {
                        DirectionCount = Directions;
                        break;
                    }
            if (DirectionCount == Directions && CellSize != Cell)
                throw new InvalidDataException("八方向形态需要 416 × 416 的 PNG。");
            int sourceRows = IsFoxSheet ? FoxRows : DirectionCount;
            var visibleSpans = new int[sourceRows * frameColumns];
            var idleWidths = new int[sourceRows * 2];
            var idleBottoms = new float[sourceRows];
            var idleTops = new int[sourceRows];
            var alpha = new byte[CellSize * CellSize];
            for (int direction = 0; direction < sourceRows; direction++)
            {
                int startY = (textureRows - direction - 1) * CellSize;
                for (int frame = 0; frame < frameColumns; frame++)
                {
                    for (int y = 0; y < CellSize; y++)
                        for (int x = 0; x < CellSize; x++)
                            alpha[y * CellSize + x] = pixels[(startY + y) * Texture.width + frame * CellSize + x].a;
                    if (!TryMeasureFrame(alpha, out RectInt bounds))
                        throw new InvalidDataException($"图集第 {direction + 1} 行第 {frame + 1} 格缺少完整角色或超出边界，请保留当前形态。");
                    frameSoles[direction * frameColumns + frame] = bounds.yMin;
                    visibleSpans[direction * frameColumns + frame] = Math.Max(bounds.width, bounds.height);
                    if (frame < 2)
                    {
                        idleBottoms[direction] += bounds.yMin * 0.5f;
                        idleTops[direction] = Mathf.Max(idleTops[direction], bounds.yMax);
                        idleWidths[direction * 2 + frame] = bounds.width;
                    }
                }
            }

            // A single scale preserves motion and proportions across every pose.
            Array.Sort(visibleSpans);
            int middle = visibleSpans.Length / 2;
            float medianSpan = (visibleSpans[(visibleSpans.Length - 1) / 2] + visibleSpans[middle]) * 0.5f;
            float pixelsPerUnit = Mathf.Max(medianSpan / FoxVisibleSpan, visibleSpans[visibleSpans.Length - 1] / MaxVisibleSpan);
            // Use the idle silhouette across all directions so the footprint stays steady when turning or walking.
            Array.Sort(idleWidths);
            int idleMiddle = idleWidths.Length / 2;
            float medianIdleWidth = (idleWidths[idleMiddle - 1] + idleWidths[idleMiddle]) * 0.5f;
            if (IsWhitebox)
                pixelsPerUnit = medianIdleWidth / WorkshopAtlas.WhiteboxWidth;
            float footDepth = IsWhitebox ? WorkshopAtlas.WhiteboxFootDepth : FoxFootDepth;
            ShadowDiameter = Mathf.Clamp(medianIdleWidth * 0.82f / pixelsPerUnit, 0.5f, 1.18f);
            for (int direction = 0; direction < sourceRows; direction++)
            {
                int startY = (textureRows - direction - 1) * CellSize;
                float ground = Mathf.Clamp01((idleBottoms[direction] + footDepth * pixelsPerUnit) / CellSize);
                OverheadHeight = Mathf.Max(OverheadHeight, (idleTops[direction] - ground * CellSize) / pixelsPerUnit);
                for (int frame = 0; frame < frameColumns; frame++)
                {
                    sprites[direction * frameColumns + frame] = Sprite.Create(Texture,
                        new Rect(frame * CellSize, startY, CellSize, CellSize),
                        new Vector2(0.5f, ground), pixelsPerUnit, 0, SpriteMeshType.FullRect);
                }
            }
            Combat?.Load(this);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public Sprite Frame(int direction, bool walking, double time) => sprites[FrameIndex(direction, walking, time)];
    internal float SoleFraction(int direction, bool walking, double time) => frameSoles[FrameIndex(direction, walking, time)] / (float)CellSize;

    private int FrameIndex(int direction, bool walking, double time)
    {
        if (IsWhitebox) return walking ? 2 + (int)(time * 8d) % 4 : 0;
        int facing = Mathf.Clamp(direction, 0, Directions - 1);
        int row = FlipForDirection(facing) ? Directions - facing : facing;
        int count = walking ? frameColumns - 2 : 2;
        int offset = walking ? 2 : 0;
        double framesPerSecond = IsFoxSheet ? (walking ? 11d : 2.5d) : (walking ? 9d : 3d);
        int index = (int)(time * framesPerSecond) % count;
        return row * frameColumns + offset + index;
    }

    public bool FlipForDirection(int direction) => !IsWhitebox && (IsFoxSheet || DirectionCount == FoxRows) && direction >= FoxRows && direction < Directions;

    public bool SupportsMode(string mode) => HasEightDirections
        && mode == (IsFoxSheet ? FoxSheetMode : EightDirectionMode);

    public static string Hash(byte[] bytes)
    {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
    }

    public static bool ValidFrameAlpha(byte[] alpha) => TryMeasureFrame(alpha, out _);

    internal static bool TryMeasureFrame(byte[] alpha, out RectInt bounds)
    {
        bounds = default;
        int cell = alpha?.Length == 32 * 32 ? 32 : Cell;
        if (alpha == null || alpha.Length != cell * cell)
            return false;
        int left = cell, bottom = cell, right = -1, top = -1, count = 0;
        for (int y = 0; y < cell; y++)
        {
            for (int x = 0; x < cell; x++)
            {
                if (alpha[y * cell + x] < 32)
                    continue;
                left = Math.Min(left, x);
                right = Math.Max(right, x);
                bottom = Math.Min(bottom, y);
                top = Math.Max(top, y);
                count++;
            }
        }
        if (count < 16 || left <= 0 || bottom <= 0 || right >= cell - 1 || top >= cell - 1
            || right - left < 3 || top - bottom < 3)
            return false;
        bounds = new RectInt(left, bottom, right - left + 1, top - bottom + 1);
        return true;
    }

    public static bool ValidHeader(byte[] png)
        => HasPngHeader(png) && ValidSize(PngDimension(png, 16), PngDimension(png, 20));

    internal static bool HasPngHeader(byte[] png)
    {
        return png != null && png.Length >= 33 && png.Length <= MaxBytes
            && png[0] == 137 && png[1] == 80 && png[2] == 78 && png[3] == 71
            && png[4] == 13 && png[5] == 10 && png[6] == 26 && png[7] == 10
            && png[12] == 73 && png[13] == 72 && png[14] == 68 && png[15] == 82;
    }

    internal static int PngDimension(byte[] png, int offset) =>
        (png[offset] << 24) | (png[offset + 1] << 16) | (png[offset + 2] << 8) | png[offset + 3];

    private static bool ValidSize(int width, int height) =>
        (width == FoxWidth && height == FoxHeight) || (width == height && (width == Size || width == 256));

    public void Dispose()
    {
        Combat?.Release();
        foreach (Sprite sprite in sprites)
            if (sprite != null)
                DestroyOwned(sprite);
        if (Texture != null)
            DestroyOwned(Texture);
    }

    internal static void DestroyOwned(UnityEngine.Object value)
    {
        if (Application.isPlaying)
            UnityEngine.Object.Destroy(value);
        else
            UnityEngine.Object.DestroyImmediate(value);
    }
}
