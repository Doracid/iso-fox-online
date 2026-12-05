using UnityEngine;

internal sealed class MoonlitLakeLife : MonoBehaviour
{
    private const int Cell = 28;
    private const int FireflyFrameStart = 3;

    private static readonly Vector2[] FireflyHomes = { new(-7.4f, -7.2f), new(8.7f, 5.2f) };
    private static readonly string[] LilyPad =
    {
        ".........oooooooo.........",
        ".......oommmmmmhhoo.......",
        ".....oommmmmmmmmhhhoo.....",
        "....ommmmmmmvmmmmmggho....",
        "...ommgmmmmmvmgmmmmhhoo...",
        "..ommgmgmmmmvmmmggmmhho...",
        ".ommgmmmmmmvmmmmmgmmmhho..",
        ".ommgmmmmvvvmmmmmmmmmdo...",
        "ommmmmvvvvmvvmmmmmmdo.....",
        "ommmvvmmmmmmvvmmmdo.......",
        "ommmmmmmmmmmmmvvo.........",
        "odmmmmmmmmmmmmmvo.........",
        "odmmmmmmmmmmmmmmdwo.......",
        "odmmmmmmvvmmmmmmmdwwo.....",
        ".odmmmvvmmmmmmmmmmmdwwo...",
        ".odmmvmmmmmmmmmmmmmmddo...",
        "..odmmmmmmmdmmmmmmmmdo....",
        "...oddmmmmmmdddmmmddo.....",
        "....odddmmmmmmdddddo......",
        ".....ooodddddddddoo.......",
        "........ooooooooo........."
    };
    private static readonly string[] LilyBlossom =
    {
        ".........p.........",
        "........php........",
        ".....p.pwhp.p......",
        "..p..phwwhphhp..p..",
        "..ph.pwwhhpwhp.hh..",
        ".pwhphwwhhwhhphwp..",
        ".phwphhphpwhhwhhp..",
        "..pwhhpyyhphwhhp...",
        "pphwhhhyyphhwhhpp..",
        ".pphwhhyyhhhhhpp...",
        "..pphhwyywhhpp.....",
        "...pphhhhhppp......",
        ".....pppppp........"
    };
    private static readonly string[][] FireflyWings =
    {
        new[] { "...w....", "..w..w..", "..w.h...", "...bo...", "..gbw...", "..gg....", "........" },
        new[] { "........", "..w.....", ".ww.h...", "...boW..", "..gb..w.", "..gg....", "........" },
        new[] { "........", "........", "....h...", "..wbo...", "..gbww..", ".wgg....", "........" },
        new[] { "........", "...w....", "..w.h...", "...bo.w.", "..gb....", "..gg....", "........" }
    };

    private readonly Sprite[] frames = new Sprite[FireflyFrameStart + FireflyWings.Length];
    private SpriteRenderer[] pads, blossoms, fireflies;
    private Quaternion facingCamera;
    private Texture2D atlas;

    internal void Initialize(Camera view)
    {
        facingCamera = view.transform.rotation;
        atlas = CreateAtlas();
        frames[0] = MakeFrame(0, new Vector2(.5f, .5f), 16f);
        for (int i = 1; i < FireflyFrameStart; i++)
            frames[i] = MakeFrame(i, new Vector2(.5f, 2f / Cell), 20f);
        for (int i = FireflyFrameStart; i < frames.Length; i++)
            frames[i] = MakeFrame(i, new Vector2(.5f, .5f), 29f);

        int beds = MoonlitForestLayout.LilyBeds.Length;
        pads = new SpriteRenderer[beds];
        blossoms = new SpriteRenderer[beds];
        for (int i = 0; i < beds; i++)
        {
            float size = .86f + (i % 3) * .09f;
            pads[i] = CreateSprite("睡莲圆叶", Quaternion.identity, 1);
            pads[i].sprite = frames[0];
            pads[i].transform.localScale = Vector3.one * size;
            blossoms[i] = CreateSprite("睡莲花瓣", facingCamera, 2);
            blossoms[i].sprite = frames[1 + i % 2];
            blossoms[i].transform.localScale = Vector3.one * size;
        }
        fireflies = new SpriteRenderer[FireflyHomes.Length];
        for (int i = 0; i < fireflies.Length; i++)
            fireflies[i] = CreateSprite("湖畔萤火虫", facingCamera, 3);
        Animate(Time.time);
    }

    private Sprite MakeFrame(int frame, Vector2 pivot, float pixelsPerUnit) =>
        Sprite.Create(atlas, new Rect(frame * Cell, 0, Cell, Cell), pivot, pixelsPerUnit, 0, SpriteMeshType.FullRect);

    private SpriteRenderer CreateSprite(string label, Quaternion rotation, int order)
    {
        var renderer = new GameObject(label, typeof(SpriteRenderer)).GetComponent<SpriteRenderer>();
        renderer.transform.SetParent(transform, false);
        renderer.transform.rotation = rotation;
        renderer.sortingOrder = order;
        return renderer;
    }

    private void Update()
    {
        if (atlas != null)
            Animate(Time.time);
    }

    private void Animate(float time)
    {
        Vector2[] beds = MoonlitForestLayout.LilyBeds;
        for (int i = 0; i < pads.Length; i++)
        {
            float phase = time * .52f + i * 2.17f;
            float lean = Mathf.Sin(phase);
            Vector2 point = beds[i] + new Vector2(lean * .16f, Mathf.Cos(phase * .9f) * .13f);
            Transform pad = pads[i].transform;
            pad.SetPositionAndRotation(new Vector3(point.x, point.y, -.034f),
                Quaternion.Euler(0f, 0f, i * 67f + lean * 6f));
            Vector3 stem = pad.TransformPoint(new Vector3(-.16f, .04f, -.035f));
            blossoms[i].transform.SetPositionAndRotation(stem,
                facingCamera * Quaternion.Euler(0f, 0f, lean * 5f));
        }

        for (int i = 0; i < fireflies.Length; i++)
        {
            float turn = time * (.52f + i * .11f) + i * 2.8f;
            Vector2 point = FireflyHomes[i] + new Vector2(Mathf.Sin(turn) * 1.42f, Mathf.Sin(turn * .81f + .8f) * 1.25f);
            float height = .54f + .17f * Mathf.Sin(turn * 2.4f);
            SpriteRenderer firefly = fireflies[i];
            firefly.transform.position = new Vector3(point.x, point.y, -height);
            firefly.flipX = Mathf.Cos(turn) < 0f;
            firefly.sprite = frames[FireflyFrameStart + (int)(time * 11f + i * 1.7f) % FireflyWings.Length];

            float blink = Mathf.Repeat(time + i * 2.13f, 4.7f + i * .62f);
            float pulse = Mathf.Clamp01(1f - Mathf.Abs(blink - 1.08f) / .48f);
            float echo = Mathf.Clamp01(1f - Mathf.Abs(blink - 1.98f) / .31f);
            firefly.color = new Color(1f, 1f, 1f, .28f + Mathf.Max(pulse * pulse * .72f, echo * echo * .46f));
        }
    }

    private static Texture2D CreateAtlas()
    {
        int width = Cell * (FireflyFrameStart + FireflyWings.Length);
        var pixels = new Color32[width * Cell];
        Draw(0, LilyPad, "odmvghw", new Color32[]
        {
            new(29, 61, 69, 255), new(46, 100, 86, 255), new(69, 135, 105, 255),
            new(81, 150, 115, 255), new(104, 159, 115, 255), new(141, 179, 128, 255), new(63, 117, 104, 255)
        }, 3);
        Draw(1, LilyBlossom, "phwy", new Color32[]
        {
            new(151, 87, 135, 255), new(211, 135, 173, 255), new(250, 198, 214, 255), new(253, 213, 136, 255)
        }, 2);
        Draw(2, LilyBlossom, "phwy", new Color32[]
        {
            new(152, 113, 145, 255), new(216, 172, 181, 255), new(251, 225, 212, 255), new(251, 206, 120, 255)
        }, 2);
        Color32[] insectColors =
        {
            new(136, 153, 109, 105), new(187, 194, 134, 140), new(100, 86, 58, 238),
            new(64, 56, 47, 245), new(124, 100, 60, 255), new(250, 218, 119, 255)
        };
        for (int i = 0; i < FireflyWings.Length; i++)
            Draw(FireflyFrameStart + i, FireflyWings[i], "wWbhog", insectColors, 11);

        var texture = new Texture2D(width, Cell, TextureFormat.RGBA32, false)
        {
            name = "睡莲与萤火虫像素帧",
            filterMode = FilterMode.Point,
            wrapMode = TextureWrapMode.Clamp
        };
        texture.SetPixels32(pixels);
        texture.Apply(false, true);
        return texture;

        void Draw(int frame, string[] rows, string shades, Color32[] colors, int bottom)
        {
            int left = frame * Cell + (Cell - rows[0].Length) / 2;
            for (int row = 0; row < rows.Length; row++)
            for (int column = 0; column < rows[row].Length; column++)
            {
                int shade = shades.IndexOf(rows[row][column]);
                if (shade >= 0)
                    pixels[(bottom + rows.Length - 1 - row) * width + left + column] = colors[shade];
            }
        }
    }

    private void OnDestroy()
    {
        foreach (Sprite frame in frames)
            if (frame != null) Destroy(frame);
        if (atlas != null) Destroy(atlas);
    }
}
