using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

internal sealed class WorkshopFeedback : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler,
    IPointerDownHandler, IPointerUpHandler, ISelectHandler, IDeselectHandler
{
    private RectTransform label;
    private Outline edge;
    private bool hovered, pressed, focused;
    private Selectable control;

    internal void Setup(RectTransform text)
    {
        label = text;
        control = GetComponent<Selectable>();
        edge = gameObject.AddComponent<Outline>();
        edge.effectDistance = new Vector2(1, -1);
        edge.effectColor = CharacterWorkshop.Edge;
    }

    public void OnPointerEnter(PointerEventData data) => hovered = true;
    public void OnPointerExit(PointerEventData data) { hovered = false; pressed = false; }
    public void OnPointerDown(PointerEventData data) => pressed = data.button == PointerEventData.InputButton.Left;
    public void OnPointerUp(PointerEventData data) => pressed = false;
    public void OnSelect(BaseEventData data) => focused = true;
    public void OnDeselect(BaseEventData data) => focused = false;
    private void OnDisable() { hovered = pressed = focused = false; }

    private void Update()
    {
        if (edge == null) return;
        float blend = 1 - Mathf.Exp(-Time.unscaledDeltaTime * 23);
        bool live = control != null && control.IsInteractable();
        Color target = live && (hovered || focused)
            ? Color.Lerp(CharacterWorkshop.Edge, new Color32(171, 199, 246, 255), focused ? .85f : .60f)
            : CharacterWorkshop.Edge;
        edge.effectColor = Color.Lerp(edge.effectColor, target, blend);
        if (label != null)
            label.localScale = Vector3.Lerp(label.localScale, Vector3.one * (pressed && live ? .96f : 1f), blend);
    }
}

[RequireComponent(typeof(CanvasRenderer))]
internal sealed class WorkshopNodeFragments : MaskableGraphic
{
    private const float Duration = .52f, Padding = 125f;

    private struct Fragment
    {
        internal Vector2 center, half, drift;
        internal float delay, spin;
        internal Color tint;
    }

    private Fragment[] fragments;
    private float started;

    internal void Play(Vector2 size, Color surface, Color accent, int seed)
    {
        raycastTarget = false;
        rectTransform.anchoredPosition += new Vector2(-Padding, Padding);
        rectTransform.sizeDelta = size + Vector2.one * (Padding * 2);
        const int columns = 16;
        const int sparks = 22;
        int rows = Mathf.Max(4, Mathf.CeilToInt(size.y / 10f));
        Vector2 cell = new(size.x / columns, size.y / rows);
        var random = new System.Random(seed);
        float Sample(float min, float max) => Mathf.Lerp(min, max, (float)random.NextDouble());
        fragments = new Fragment[columns * rows + sparks];
        for (int index = 0; index < fragments.Length; index++)
        {
            bool spark = index >= columns * rows;
            int row = index / columns, column = index % columns;
            Vector2 center = spark
                ? new Vector2(Sample(0, size.x), Sample(0, size.y))
                : new Vector2((column + .5f) * cell.x, (row + .5f) * cell.y);
            Vector2 radial = (center - size / 2) / Mathf.Max(size.x, size.y);
            Color tile = row == 0 ? accent : row < 3 ? Color.Lerp(surface, accent, .32f) : surface;
            fragments[index] = new Fragment
            {
                center = new Vector2(Padding + center.x, -Padding - center.y),
                half = spark ? Vector2.one * Sample(.85f, 2.2f) : cell * .48f,
                drift = new Vector2(radial.x, -radial.y) * Sample(70, 135)
                    + new Vector2(Sample(-28, 28), Sample(15, 43)) * (spark ? 1.45f : 1f),
                delay = Sample(0, spark ? .26f : .15f),
                spin = Sample(-1.45f, 1.45f),
                tint = Color.Lerp(tile, accent, spark ? .94f : Sample(.06f, .28f))
            };
        }
        started = Time.unscaledTime;
        SetVerticesDirty();
    }

    private void Update()
    {
        if (Time.unscaledTime - started >= Duration)
            Destroy(gameObject);
        else
            SetVerticesDirty();
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        if (fragments == null) return;
        float progress = Mathf.Clamp01((Time.unscaledTime - started) / Duration);
        foreach (Fragment piece in fragments)
        {
            float age = Mathf.Clamp01((progress - piece.delay) / (1 - piece.delay));
            float burst = 1 - (1 - age) * (1 - age);
            Vector2 center = piece.center + piece.drift * burst;
            float angle = piece.spin * age;
            Vector2 half = piece.half * Mathf.Lerp(1f, .14f, age);
            Vector2 right = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * half.x;
            Vector2 up = new Vector2(-Mathf.Sin(angle), Mathf.Cos(angle)) * half.y;
            float flash = 1 - Mathf.SmoothStep(0, 1, progress / .23f);
            Color tint = Color.Lerp(piece.tint, Color.white, .50f * flash);
            tint.a = 1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.10f, 1, age));
            int vertex = mesh.currentVertCount;
            mesh.AddVert(center - right - up, tint, Vector2.zero);
            mesh.AddVert(center - right + up, tint, Vector2.zero);
            mesh.AddVert(center + right + up, tint, Vector2.zero);
            mesh.AddVert(center + right - up, tint, Vector2.zero);
            mesh.AddTriangle(vertex, vertex + 1, vertex + 2);
            mesh.AddTriangle(vertex, vertex + 2, vertex + 3);
        }
    }
}

[RequireComponent(typeof(CanvasRenderer))]
internal sealed class WorkshopWire : MaskableGraphic
{
    private const int Segments = 24;
    private const float FlowSpeed = 78f, FrameInterval = 1f / 30f;
    private readonly Vector2[] path = new Vector2[Segments + 1];
    private readonly float[] distances = new float[Segments + 1];
    private Vector2 start, end, offset;
    private float pulseTill, nextFrame;
    private bool highlighted;

    internal void Set(Vector2 from, Vector2 to, Color tint, bool selected = false)
    {
        if (highlighted != selected)
        {
            highlighted = selected;
            SetVerticesDirty();
        }
        Color blend = Color.Lerp(color, tint, 1 - Mathf.Exp(-Time.unscaledDeltaTime * 20));
        if (blend != color) color = blend;
        if ((from - start).sqrMagnitude + (to - end).sqrMagnitude < .0001f) return;
        start = from;
        end = to;
        float bend = Mathf.Clamp(Mathf.Abs(end.x - start.x) * .48f, 24, 190);
        offset = new Vector2(Mathf.Min(from.x, to.x - bend) - 8, Mathf.Min(from.y, to.y) - 8);
        Vector2 last = new(Mathf.Max(to.x, from.x + bend) + 8, Mathf.Max(from.y, to.y) + 8);
        rectTransform.anchoredPosition = new Vector2(offset.x, -offset.y);
        rectTransform.sizeDelta = last - offset;
        Vector2 a = start - offset, d = end - offset;
        Vector2 b = a + Vector2.right * bend, c = d - Vector2.right * bend;
        path[0] = a;
        for (int i = 1; i <= Segments; i++)
        {
            float t = (float)i / Segments, u = 1 - t;
            path[i] = u * u * u * a + 3 * u * u * t * b + 3 * u * t * t * c + t * t * t * d;
            distances[i] = distances[i - 1] + Vector2.Distance(path[i - 1], path[i]);
        }
        SetVerticesDirty();
    }

    internal void Pulse()
    {
        pulseTill = Time.unscaledTime + .40f;
        SetVerticesDirty();
    }

    private void Update()
    {
        float now = Time.unscaledTime;
        if (canvasRenderer.cull || now < nextFrame) return;
        nextFrame = now + FrameInterval;
        SetVerticesDirty();
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        if ((start - end).sqrMagnitude < .001f) return;
        float now = Time.unscaledTime;
        float flash = Mathf.Clamp01((pulseTill - now) / .40f);
        Stroke(mesh, 2.4f, new Color(color.r, color.g, color.b, .14f + flash * .18f));
        Stroke(mesh, .85f, Color.Lerp(color, new Color(1f, .88f, .58f), flash));
        DrawFlow(mesh, now);
    }

    private void Stroke(VertexHelper mesh, float width, Color color)
    {
        int first = mesh.currentVertCount;
        for (int i = 0; i <= Segments; i++)
        {
            Vector2 point = path[i];
            Vector2 tangent = path[Mathf.Min(i + 1, Segments)] - path[Mathf.Max(i - 1, 0)];
            Vector2 side = new Vector2(-tangent.y, tangent.x).normalized * width;
            mesh.AddVert(new Vector3(point.x + side.x, -point.y - side.y), color, Vector2.zero);
            mesh.AddVert(new Vector3(point.x - side.x, -point.y + side.y), color, Vector2.zero);
            if (i == 0) continue;
            int index = first + i * 2;
            mesh.AddTriangle(index - 2, index, index - 1);
            mesh.AddTriangle(index, index + 1, index - 1);
        }
    }

    private void DrawFlow(VertexHelper mesh, float now)
    {
        float length = distances[Segments];
        if (length < 12f) return;
        int count = Mathf.Clamp(Mathf.RoundToInt(length / 82f), 1, 8);
        float spacing = length / count;
        float phase = Mathf.Repeat(now * FlowSpeed, spacing);
        Color tint = Color.Lerp(color, Color.white, highlighted ? .64f : .46f);
        float edge = Mathf.Min(12f, length * .18f);
        for (int i = 0; i < count; i++)
        {
            float distance = phase + i * spacing;
            float fade = Mathf.Clamp01(Mathf.Min(distance, length - distance) / edge);
            tint.a = fade * (highlighted ? .94f : .70f);
            Square(mesh, AtDistance(distance), highlighted ? 2.0f : 1.55f, tint);
            if (distance < 6f) continue;
            tint.a *= .39f;
            Square(mesh, AtDistance(distance - 6f), .85f, tint);
        }
    }

    private Vector2 AtDistance(float distance)
    {
        int endIndex = System.Array.BinarySearch(distances, distance);
        if (endIndex >= 0) return path[endIndex];
        endIndex = Mathf.Clamp(~endIndex, 1, Segments);
        int startIndex = endIndex - 1;
        return Vector2.Lerp(path[startIndex], path[endIndex],
            Mathf.InverseLerp(distances[startIndex], distances[endIndex], distance));
    }

    private static void Square(VertexHelper mesh, Vector2 point, float half, Color tint)
    {
        int first = mesh.currentVertCount;
        mesh.AddVert(new Vector3(point.x - half, -point.y - half), tint, Vector2.zero);
        mesh.AddVert(new Vector3(point.x - half, -point.y + half), tint, Vector2.zero);
        mesh.AddVert(new Vector3(point.x + half, -point.y + half), tint, Vector2.zero);
        mesh.AddVert(new Vector3(point.x + half, -point.y - half), tint, Vector2.zero);
        mesh.AddTriangle(first, first + 1, first + 2);
        mesh.AddTriangle(first, first + 2, first + 3);
    }
}
