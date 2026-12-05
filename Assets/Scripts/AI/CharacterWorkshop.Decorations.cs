using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;
using UnityEngine.UI;

internal sealed partial class CharacterWorkshop
{
    private static readonly Color32[] CottagePalette =
    {
        new(18, 23, 42, 255),
        new(44, 43, 70, 255),
        new(76, 70, 112, 255),
        new(126, 110, 171, 255),
        new(190, 167, 216, 255),
        new(144, 104, 84, 255),
        new(204, 158, 96, 255),
        new(250, 220, 159, 255),
        new(46, 103, 101, 255),
        new(112, 183, 168, 255),
        new(194, 234, 208, 255)
    };

    private readonly List<Texture2D> cottageDecorationTextures = new();
    private const int CauldronFrameCount = 16;
    private Sprite[] cauldronFrames;
    private Image cauldron;
    private Text cauldronPoints;
    private RectTransform cauldronBill;
    private Text cauldronBillSummary, cauldronBillBody;
    private bool showCauldronBill = true;

    private void BuildCottageDecorations()
    {
        AddCottageDecoration(sheet, "新月徽记", 116, 10, 2, new[]
        {
            "....667.......",
            "...677........",
            "..677......5..",
            ".677.......6..",
            ".677.....56765",
            "5677.......6..",
            "5677.......5..",
            "56776.........",
            ".67776........",
            ".567777667....",
            "..5677766.....",
            "...55665......"
        });
        AddCottageDecoration(previewPanel, "炼药桌", 30, 612, 4, new[]
        {
            ".....000000000000000000000000000000000000000000.....",
            "...0022222222222222222222222222222222222222222200...",
            "..002333333333333333333333333333333333333333333200..",
            "..001222222222222222222222222222222222222222222100..",
            "....00111111111111111111111111111111111111111100....",
            ".....0012..................................2100.....",
            "......002..................................200......"
        });
        AddCottageDecoration(previewPanel, "左侧魔药瓶", 36, 560, 4, new[]
        {
            "....00000....",
            "...0677650...",
            "...0555550...",
            "....02120....",
            "....02420....",
            "...0243320...",
            "..024333220..",
            ".02433332220.",
            ".02999229220.",
            ".029A9998880.",
            ".02999988880.",
            "..028888880..",
            "...0000000..."
        });
        BuildCauldron();
        BuildCauldronBill();
        AddCottageDecoration(previewPanel, "右侧魔药瓶", 182, 568, 4, new[]
        {
            "....00000....",
            "....06750....",
            "....05550....",
            "....02320....",
            "..002333200..",
            ".02433333220.",
            ".02444533220.",
            ".02443433320.",
            ".02443333320.",
            "..023333320..",
            "...0000000..."
        });
    }

    private void BuildCauldron()
    {
        string[] body =
        {
            ".......000000000000000.......",
            ".....0023333333333333200.....",
            "....023998999989999883320....",
            "...02399AA999AAA9999883320...",
            "...03333333333333333333330...",
            "..0444333344333333333333320..",
            "..0322222222222222222222220..",
            "...0023333333333333333200....",
            "..002333333333333322222200...",
            ".00233433333333332222222200..",
            ".02334743333333322222222120..",
            ".02346764333333222222221120..",
            ".02334743333332222222221120..",
            ".00233433333322222222211200..",
            "..002333333222222222211200...",
            "...0022222222222222111200....",
            "....00222222222111111200.....",
            "......0002222222222200.......",
            "........000000000000.........",
            ".......0020......0200........",
            ".......0000......0000........"
        };
        const int width = 29, height = 31, scale = 4, bodyTop = 10;
        const int atlasWidth = width * CauldronFrameCount;
        var pixels = new Color32[atlasWidth * height];
        for (int frame = 0; frame < CauldronFrameCount; frame++)
        {
            int left = frame * width;
            PaintDecoration(pixels, atlasWidth, height, left, bodyTop, body);
            int highlight = 7 + frame % 14;
            Pixel(highlight, 13, 10);
            Pixel(highlight + 1, 13, 10);
            Pixel(highlight + 1, 12, 9);
            Bubble(8, 1);
            Bubble(15, 6);
            Bubble(22, 11);

            void Bubble(int center, int phase)
            {
                int age = (frame + phase) % CauldronFrameCount;
                if (age > 9) return;
                int y = 9 - age;
                int x = center + (age >= 5 ? 1 : 0);
                if (age == 9)
                {
                    Pixel(x - 2, y + 1, 8);
                    Pixel(x + 2, y + 1, 9);
                    return;
                }
                Pixel(x, y, age < 2 ? 9 : 10);
                if (age < 2) return;
                Pixel(x - 1, y, 8);
                Pixel(x + 1, y, 9);
                Pixel(x, y - 1, 9);
                Pixel(x, y + 1, 8);
            }
            void Pixel(int x, int y, int color)
                => pixels[(height - 1 - y) * atlasWidth + left + x] = CottagePalette[color];
        }

        Texture2D texture = CreateCottageTexture("坩埚动画", atlasWidth, height, pixels);
        cauldronFrames = new Sprite[CauldronFrameCount];
        for (int frame = 0; frame < cauldronFrames.Length; frame++)
            cauldronFrames[frame] = Sprite.Create(texture, new Rect(frame * width, 0, width, height),
                Vector2.one * .5f, 1f, 0, SpriteMeshType.FullRect);

        var rect = Box("冒泡坩埚", previewPanel, 72, 488, width * scale, height * scale);
        cauldron = rect.gameObject.AddComponent<Image>();
        cauldron.sprite = cauldronFrames[0];
        cauldron.raycastTarget = true;
        var cauldronButton = rect.gameObject.AddComponent<Button>();
        cauldronButton.targetGraphic = cauldron;
        var cauldronColors = cauldronButton.colors;
        cauldronColors.highlightedColor = new Color32(255, 252, 240, 255);
        cauldronColors.pressedColor = new Color32(228, 220, 200, 255);
        cauldronButton.colors = cauldronColors;
        cauldronButton.onClick.AddListener(ToggleCauldronBill);
        const float bodyCenterX = 14f, pointsWidth = 66f;
        cauldronPoints = TextAt(rect, "", bodyCenterX * scale - pointsWidth * .5f, 70, pointsWidth, 28, 20, Gold);
        cauldronPoints.gameObject.name = "剩余技能点";
        cauldronPoints.alignment = TextAnchor.MiddleCenter;
        cauldronPoints.fontStyle = FontStyle.Bold;
        cauldronPoints.resizeTextForBestFit = true;
        cauldronPoints.resizeTextMinSize = 9;
        cauldronPoints.resizeTextMaxSize = 20;
        var outline = cauldronPoints.gameObject.AddComponent<Outline>();
        outline.effectColor = new Color32(20, 16, 34, 255);
        outline.effectDistance = new Vector2(1, -1);
    }

    private void BuildCauldronBill()
    {
        cauldronBill = Box("点数明细", previewPanel, 12, 338, 240, 144, new Color32(20, 29, 52, 236));
        Frame(cauldronBill, Edge);
        Box("明细色条", cauldronBill, 0, 0, 240, 2, Gold);
        var heading = TextAt(cauldronBill, "点数明细", 8, 5, 90, 18, 12, Gold);
        heading.fontStyle = FontStyle.Bold;
        cauldronBillSummary = TextAt(cauldronBill, "", 96, 5, 136, 18, 12, Ink);
        cauldronBillSummary.alignment = TextAnchor.MiddleRight;
        cauldronBillBody = TextAt(cauldronBill, "", 8, 25, 224, 114, 11, Ink);
        cauldronBillBody.alignment = TextAnchor.UpperLeft;
        cauldronBillBody.supportRichText = true;
        cauldronBillBody.lineSpacing = 1.18f;
        var hint = TextAt(previewPanel, "点击坩埚展开/收起点数明细", 12, 650, 240, 18, 11, Muted);
        hint.alignment = TextAnchor.MiddleCenter;
    }

    private void ToggleCauldronBill()
    {
        showCauldronBill = !showCauldronBill;
        if (cauldronBill != null) cauldronBill.gameObject.SetActive(showCauldronBill);
    }

    private void RefreshCauldronBill(int? limit)
    {
        if (cauldronBill == null || budget.Details == null) return;
        cauldronBill.gameObject.SetActive(showCauldronBill);
        var d = budget.Details;
        string spentText = budget.Spent > 100000d ? budget.Spent.ToString("0.#e+0", CultureInfo.InvariantCulture)
            : budget.Spent.ToString("0.0", CultureInfo.InvariantCulture);
        cauldronBillSummary.text = limit.HasValue ? $"已用 {spentText} / {limit.Value}" : $"已用 {spentText} · 自由";
        cauldronBillSummary.color = limit.HasValue && budget.Spent > limit.Value ? BadgeHighColor : Ink;

        var sb = new StringBuilder();
        void Line(string label, double value, string colorHex = null, bool signed = false)
        {
            if (sb.Length > 0) sb.Append('\n');
            string val = signed && value > 0 ? $"+{value:0.0}" : $"{value:0.0}";
            if (colorHex != null) sb.Append($"<color={colorHex}>{label}  {val}</color>");
            else sb.Append($"{label}  {val}");
        }

        Line("基础属性 (血/速/闪)", d.BaseStats);
        for (int slot = 0; slot < d.SkillTotals.Length; slot++)
        {
            if (d.SkillTotals[slot] <= 0.001) continue;
            string name = string.IsNullOrWhiteSpace(d.SkillNames[slot]) || d.SkillNames[slot] == WorkshopDesign.Bindings[slot]
                ? WorkshopDesign.Bindings[slot] : $"{WorkshopDesign.Bindings[slot]}·{d.SkillNames[slot]}";
            if (name.Length > 10) name = name.Substring(0, 10);
            Line(name, d.SkillTotals[slot], d.SkillTotals[slot] >= 75d ? "#FFA27A" : null);
        }
        if (d.SlotTax > 0.05) Line("多技能槽位税", d.SlotTax, "#FFA27A", signed: true);
        if (d.PassiveTotal > 0.05) Line("角色被动触发", d.PassiveTotal, "#72D6C6");
        if (d.SynergyBonus > 0.05) Line("增益联动加成", d.SynergyBonus, "#D9B8FF", signed: true);
        if (d.PactRefund > 0.05) Line("魔女契约返点", -d.PactRefund, "#7AE8B8");
        cauldronBillBody.text = sb.ToString();
    }

    private void AnimateCauldron()
    {
        if (!cauldron.isActiveAndEnabled) return;
        int frame = (int)(Time.unscaledTimeAsDouble * 9d) % CauldronFrameCount;
        Sprite sprite = cauldronFrames[frame];
        if (cauldron.sprite != sprite) cauldron.sprite = sprite;
    }

    private void ShowCauldronPoints(double? remaining)
    {
        string format = System.Math.Abs(remaining.GetValueOrDefault()) >= 10000d ? "0.#e+0" : "0.0";
        cauldronPoints.text = remaining?.ToString(format, CultureInfo.InvariantCulture) ?? "不限";
        cauldronPoints.color = remaining < 0 ? new Color32(255, 183, 167, 255) : new Color32(255, 237, 195, 255);
    }

    private void AddCottageDecoration(RectTransform parent, string name, float x, float y, int scale, string[] rows)
    {
        int width = 0, height = rows.Length;
        foreach (string row in rows) width = Mathf.Max(width, row.Length);
        var pixels = new Color32[width * height];
        PaintDecoration(pixels, width, height, 0, 0, rows);
        var art = Box(name, parent, x, y, width * scale, height * scale).gameObject.AddComponent<RawImage>();
        art.texture = CreateCottageTexture(name, width, height, pixels);
        art.raycastTarget = false;
    }

    private static void PaintDecoration(Color32[] pixels, int width, int height, int left, int top, string[] rows)
    {
        for (int row = 0; row < rows.Length; row++)
        for (int column = 0; column < rows[row].Length; column++)
        {
            char value = rows[row][column];
            if (value == '.') continue;
            int color = value == 'A' ? 10 : value - '0';
            pixels[(height - 1 - top - row) * width + left + column] = CottagePalette[color];
        }
    }

    private Texture2D CreateCottageTexture(string name, int width, int height, Color32[] pixels)
    {
        var texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
        {
            name = name,
            filterMode = FilterMode.Point,
            wrapMode = TextureWrapMode.Clamp
        };
        texture.SetPixels32(pixels);
        texture.Apply(false, true);
        cottageDecorationTextures.Add(texture);
        return texture;
    }
}
