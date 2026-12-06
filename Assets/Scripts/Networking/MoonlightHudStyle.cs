using UnityEngine;
using UnityEngine.UI;

internal static class MoonlightHudStyle
{
    internal static readonly Color32 Surface = new(18, 30, 50, 192);
    internal static readonly Color32 Edge = new(82, 110, 150, 255);
    internal static readonly Color32 Ink = new(231, 242, 252, 255);
    internal static readonly Color32 Muted = new(175, 189, 211, 255);
    internal static readonly Color32 Accent = new(169, 201, 230, 255);
    internal static readonly Color32 Raised = new(35, 52, 78, 170);
    internal static readonly Color32 Key = new(11, 20, 38, 170);
    internal static readonly Color32 Shadow = new(7, 16, 30, 255);
    internal static readonly Color32 Divider = new(62, 87, 121, 255);
    internal static readonly Color32 Mint = new(165, 217, 222, 255);
    internal static readonly Color32 Gold = new(234, 198, 138, 255);

    internal static void ShadowText(Text label)
    {
        var shadow = label.gameObject.AddComponent<Shadow>();
        shadow.effectColor = new Color32(9, 18, 24, 220);
        shadow.effectDistance = new Vector2(1f, -1.5f);
    }

    internal static void Frame(Image image, float cornerCut, Color32 fill, bool highlightTop = false)
    {
        image.sprite = null;
        image.type = Image.Type.Simple;
        image.color = fill;
        image.gameObject.AddComponent<MoonlightHudFrame>().Initialize(cornerCut, highlightTop);
    }

    internal static void Action(Button button, Color32? fill = null, Color32? ink = null, bool highlightTop = false)
    {
        var image = (Image)button.targetGraphic;
        if (fill.HasValue) Frame(image, 3f, fill.Value, highlightTop);
        else image.color = Color.clear;
        Text label = button.GetComponentInChildren<Text>(true);
        label.color = Color.white;
        button.targetGraphic = label;
        button.transition = Selectable.Transition.ColorTint;
        ColorBlock colors = button.colors;
        colors.normalColor = ink ?? Ink;
        colors.highlightedColor = Accent;
        colors.selectedColor = Accent;
        colors.pressedColor = Muted;
        colors.disabledColor = new Color32(111, 129, 155, 255);
        colors.colorMultiplier = 1f;
        button.colors = colors;
    }
}
