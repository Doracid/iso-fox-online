using System.IO;
using UnityEditor;
using UnityEngine;

public static class AIFormsValidation
{
    [MenuItem("等距联机/验证八方向动画")]
    public static void Validate()
    {
        ValidateSheet(false);
        ValidateSheet(true);
        Debug.Log("AI 形态验证通过：30 帧和旧版 64 帧图集的八向选帧、显示尺度与脚底锚点正确。");
    }

    private static void ValidateSheet(bool foxSheet)
    {
        int columns = foxSheet ? FormAtlas.FoxColumns : FormAtlas.Columns;
        int rows = foxSheet ? FormAtlas.FoxRows : FormAtlas.Rows;
        int width = columns * FormAtlas.Cell;
        int height = rows * FormAtlas.Cell;
        int figureWidth = foxSheet ? 16 : 22;
        int figureHeight = foxSheet ? 20 : 16;
        var texture = new Texture2D(width, height, TextureFormat.RGBA32, false);
        try
        {
            var pixels = new Color32[width * height];
            for (int direction = 0; direction < rows; direction++)
            for (int frame = 0; frame < columns; frame++)
            {
                int start = (rows - direction - 1) * FormAtlas.Cell;
                int bottom = 4 + direction + Mathf.Min(frame, 2);
                int frameWidth = figureWidth + (frame == columns - 1 ? 2 : 0);
                for (int y = bottom; y < bottom + figureHeight; y++)
                for (int x = 4; x < 4 + frameWidth; x++)
                    pixels[(start + y) * width + frame * FormAtlas.Cell + x] =
                        new Color32((byte)(20 + 20 * direction), (byte)(15 + 20 * frame), 100, 255);
            }
            texture.SetPixels32(pixels);
            texture.Apply();
            using var atlas = new FormAtlas("格式验证", texture.EncodeToPNG());
            if (!atlas.HasEightDirections || atlas.IsFoxSheet != foxSheet)
                throw new InvalidDataException("未读取到完整八方向图集。");
            for (int direction = 0; direction < FormAtlas.Directions; direction++)
            for (int frame = 0; frame < columns; frame++)
            {
                bool flip = foxSheet && direction >= FormAtlas.FoxRows;
                int row = flip ? FormAtlas.Directions - direction : direction;
                bool moving = frame >= 2;
                double fps = foxSheet ? (moving ? 11d : 2.5d) : (moving ? 9d : 3d);
                double time = ((moving ? frame - 2 : frame) + .01) / fps;
                Sprite sprite = atlas.Frame(direction, moving, time);
                var rect = sprite.rect;
                Color32 pixel = atlas.Texture.GetPixel((int)rect.x + 6, (int)rect.y + 6 + row);
                if (atlas.FlipForDirection(direction) != flip || rect.width != FormAtlas.Cell
                    || pixel.r != 20 + 20 * row || pixel.g != 15 + 20 * frame)
                    throw new InvalidDataException("八方向精灵的行号或动画帧不正确。");
                float visibleSpan = Mathf.Max(figureWidth, figureHeight) / sprite.pixelsPerUnit;
                float idleGround = (4.5f + row - sprite.pivot.y) / sprite.pixelsPerUnit;
                if (Mathf.Abs(visibleSpan - 38f / 27f) > 0.001f || Mathf.Abs(idleGround + 4f / 27f) > 0.001f)
                    throw new InvalidDataException("精灵没有按狐狸尺度统一缩放，或待机帧脚底位置不对。");
            }
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(texture);
        }
    }
}
