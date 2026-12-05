using UnityEngine;
using UnityEngine.UI;

internal static class MageNoticeStyle
{
    internal const float TextPadding = 55f;
    internal static readonly Color32 Background = new(14, 23, 44, 245);
    internal static readonly Color32 Edge = new(73, 111, 152, 255);
    private static Sprite frame;

    internal static void ApplyFrame(Image image)
    {
        if (frame == null)
        {
            Sprite[] frames = Resources.LoadAll<Sprite>("WitchNoticeMoonblue");
            if (frames.Length > 0) frame = frames[0];
        }
        if (frame == null)
            image.color = Background;
        else
        {
            image.color = Color.white;
            image.sprite = frame;
            image.type = Image.Type.Sliced;
        }
    }

    internal static void ApplyText(Text label)
    {
        label.color = new Color32(227, 244, 255, 255);
        label.fontStyle = FontStyle.Bold;
        label.alignment = TextAnchor.MiddleCenter;
        Shadow shadow = label.gameObject.AddComponent<Shadow>();
        shadow.effectColor = new Color32(5, 12, 28, 235);
        shadow.effectDistance = new Vector2(0f, -1f);
    }
}

[RequireComponent(typeof(CanvasRenderer))]
internal sealed class MageNoticeEffect : MaskableGraphic
{
    private const float GatherSeconds = .36f;
    private const float ScatterSeconds = .32f;
    private const float ShineSeconds = .62f;
    private const float SummonSeconds = .74f;
    private static readonly Color Ice = new Color32(164, 217, 250, 255);
    private static readonly Color Blue = new Color32(85, 139, 201, 255);
    private static readonly Color Gold = new Color32(249, 210, 134, 255);

    private struct Particle
    {
        internal Vector2 Edge, Drift, Size;
        internal float Delay, Arc;
        internal Color Color;
    }

    private RectTransform notice, panel;
    private Transform hudRoot;
    private CanvasGroup panelGroup;
    private Particle[] particles;
    private Vector2 restingPosition;
    private float presence, shineAge = ShineSeconds;
    private bool shown, summon;
    private float ShineDuration => summon ? SummonSeconds : ShineSeconds;

    internal bool IsActive => notice.gameObject.activeSelf;

    internal void Initialize(RectTransform holder, RectTransform content, bool summon = false)
    {
        notice = holder;
        panel = content;
        hudRoot = notice.parent;
        panelGroup = panel.gameObject.AddComponent<CanvasGroup>();
        restingPosition = notice.anchoredPosition;
        this.summon = summon;
        raycastTarget = false;
        particles = CreateParticles(panel.rect.size);
        LayoutPanel();
        notice.gameObject.SetActive(false);
    }

    internal void SetShown(bool value)
    {
        if (shown == value) return;
        shown = value;
        if (shown)
        {
            ReturnToHud();
            if (presence < .5f) shineAge = 0f;
            notice.gameObject.SetActive(true);
        }
        LayoutPanel();
    }

    internal void ScatterAboveWorkshop()
    {
        SetShown(false);
        if (!IsActive) return;
        notice.SetParent(hudRoot.parent, false);
        notice.SetAsLastSibling();
    }

    internal void ReturnToHud()
    {
        if (hudRoot != null && notice.parent != hudRoot) notice.SetParent(hudRoot, false);
    }

    internal void SetBottom(float value)
    {
        restingPosition.y = value;
        if (!IsActive) notice.anchoredPosition = restingPosition;
    }

    private void Update()
    {
        float dt = Time.unscaledDeltaTime;
        Vector2 position = notice.anchoredPosition;
        if (position != restingPosition)
            notice.anchoredPosition = (position - restingPosition).sqrMagnitude < .01f
                ? restingPosition : Vector2.Lerp(position, restingPosition, 1f - Mathf.Exp(-dt * 19f));

        float previous = presence;
        bool shining = shineAge < ShineDuration;
        shineAge = Mathf.Min(shineAge + dt, ShineDuration);
        presence = Mathf.MoveTowards(presence, shown ? 1f : 0f, dt / (shown ? GatherSeconds : ScatterSeconds));
        if (previous != presence) LayoutPanel();
        if (previous != presence || shining) SetVerticesDirty();
        if (summon && shown && presence == 1f && shineAge == ShineDuration)
            enabled = false;
        if (!shown && presence == 0f)
        {
            notice.gameObject.SetActive(false);
            ReturnToHud();
        }
    }

    private void LayoutPanel()
    {
        panelGroup.alpha = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.29f, .94f, presence));
        panelGroup.blocksRaycasts = panelGroup.interactable = shown && panelGroup.alpha >= .55f;
        float remaining = 1f - presence;
        float lift = 1f + remaining * remaining * (1.25f - 2.25f * remaining);
        panel.anchoredPosition = new Vector2(0, (lift - 1f) * 12f);
        panel.localScale = Vector3.one * Mathf.LerpUnclamped(.88f, 1f, lift);
    }

    private static Particle[] CreateParticles(Vector2 size)
    {
        int count = Mathf.Clamp(Mathf.RoundToInt(28 + size.x / 8f), 44, 76);
        var result = new Particle[count];
        var random = new System.Random(Mathf.RoundToInt(size.x));
        float Sample(float min, float max) => Mathf.Lerp(min, max, (float)random.NextDouble());
        for (int index = 0; index < result.Length; index++)
        {
            float across = (index + Sample(.1f, .9f)) / result.Length * 2f - 1f;
            float side = index % 2 == 0 ? 1f : -1f;
            float x = across * (size.x * .5f - 4f);
            float y = side * (size.y * .5f - Sample(2f, 7f));
            bool chip = index % 5 == 0;
            float pixel = Sample(2.4f, 4.8f);
            result[index] = new Particle
            {
                Edge = new Vector2(x, y),
                Drift = new Vector2(across * Sample(10f, 34f) + Sample(-13f, 13f), side * Sample(12f, 30f)),
                Size = new Vector2(chip ? pixel * 1.8f : pixel, pixel),
                Delay = Sample(0f, .22f),
                Arc = Sample(-6f, 8f),
                Color = index % 13 == 0 ? Gold : Color.Lerp(Blue, Ice, Sample(.05f, 1f))
            };
        }
        return result;
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        if (particles == null || presence == 0f) return;
        if (presence < 1f)
        {
            foreach (Particle particle in particles)
            {
                float p = Mathf.InverseLerp(particle.Delay, 1f, presence);
                float spread = (1f - p) * (1f - p);
                Vector2 point = particle.Edge + particle.Drift * spread;
                point.y += Mathf.Sin(spread * Mathf.PI) * particle.Arc;
                Color tint = particle.Color;
                tint.a = Mathf.SmoothStep(0f, 1f, p / .22f)
                    * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.70f, 1f, p)));
                AddPixel(mesh, point, particle.Size * Mathf.Lerp(.45f, 1f, p), tint);
            }
        }

        if (summon) DrawSummon(mesh);

        float shine = Mathf.InverseLerp(.15f, ShineDuration, shineAge);
        if (shine <= 0f || shine >= 1f) return;
        Vector2 half = panel.rect.size * .5f;
        float center = Mathf.Lerp(-half.x + 12f, half.x - 12f, Mathf.SmoothStep(0f, 1f, shine));
        float strength = Mathf.Sin(shine * Mathf.PI) * presence;
        for (int tail = 0; tail < 9; tail++)
        {
            Color tint = Ice;
            tint.a = (1f - tail / 9f) * strength * .72f;
            AddPixel(mesh, new Vector2(center - tail * 3.2f, half.y - 3.25f), new Vector2(3.2f, 1.4f), tint);
            tint.a *= .48f;
            AddPixel(mesh, new Vector2(-center + tail * 3.2f, -half.y + 3.25f), new Vector2(3.2f, 1.4f), tint);
        }
    }

    private void DrawSummon(VertexHelper mesh)
    {
        const float settle = .34f;
        for (int i = 0; i < 14; i++)
        {
            float time = shineAge - i * .011f;
            if (time < 0f || time >= settle) continue;
            float progress = time / settle;
            float angle = 2.35f - progress * 5.5f;
            float radius = 1f - progress;
            Vector2 point = new Vector2(Mathf.Cos(angle) * 73f, Mathf.Sin(angle) * 44f) * radius;
            float glow = (1f - i / 14f) * Mathf.SmoothStep(0f, 1f, time / .055f);
            Color tint = i == 0 ? Gold : Color.Lerp(Ice, Blue, i / 14f);
            tint.a = glow;
            AddPixel(mesh, point, Vector2.one * Mathf.Lerp(2.2f, 5.5f, glow), tint);
            if (i == 0)
            {
                AddPixel(mesh, point, new Vector2(3f, 14f) * glow, tint);
                AddPixel(mesh, point, new Vector2(12f, 3f) * glow, tint);
            }
        }

        float burst = Mathf.InverseLerp(.30f, SummonSeconds, shineAge);
        if (burst <= 0f || burst >= 1f) return;
        float travel = Mathf.Sqrt(burst);
        for (int i = 0; i < 12; i++)
        {
            float angle = Mathf.PI * 2f * (i + .3f) / 12f;
            Vector2 direction = new(Mathf.Cos(angle), Mathf.Sin(angle));
            Vector2 point = Vector2.Scale(direction, new Vector2(69f, 26f)) * travel;
            Color tint = i % 3 == 0 ? Gold : Ice;
            tint.a = (1f - burst) * (1f - burst);
            AddPixel(mesh, point, Vector2.one * Mathf.Lerp(4.6f, 1.5f, burst), tint);
        }
    }

    private static void AddPixel(VertexHelper mesh, Vector2 center, Vector2 size, Color tint)
    {
        if (tint.a <= .01f) return;
        Vector2 min = center - size * .5f, max = center + size * .5f;
        int start = mesh.currentVertCount;
        mesh.AddVert(min, tint, Vector2.zero);
        mesh.AddVert(new Vector2(min.x, max.y), tint, Vector2.zero);
        mesh.AddVert(max, tint, Vector2.zero);
        mesh.AddVert(new Vector2(max.x, min.y), tint, Vector2.zero);
        mesh.AddTriangle(start, start + 1, start + 2);
        mesh.AddTriangle(start, start + 2, start + 3);
    }
}
