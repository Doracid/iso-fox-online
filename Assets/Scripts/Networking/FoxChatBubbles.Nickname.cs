using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

internal sealed partial class FoxChatBubbles
{
    private static readonly List<OverheadEntry> overhead = new();
    private static readonly List<(Transform Parent, Rect Bounds)> placed = new();
    private static int overheadFrame = -1;
    private NicknamePlate nicknamePlate;

    private readonly struct OverheadEntry
    {
        public readonly RectTransform View;
        public readonly CanvasGroup Group;
        public readonly RectTransform Tail;
        public readonly Rect Bounds;
        public readonly float HalfWidth, TailX, Opacity;
        public readonly int Priority, Order;
        public readonly bool Raycasts;

        public OverheadEntry(RectTransform view, CanvasGroup group, RectTransform tail,
            float width, float height, float halfWidth, int priority, float opacity, bool raycasts)
        {
            View = view;
            Group = group;
            Tail = tail;
            Bounds = new Rect(view.anchoredPosition - new Vector2(width * .5f, 0f), new Vector2(width, height));
            HalfWidth = halfWidth;
            TailX = tail != null ? tail.anchoredPosition.x : 0f;
            Priority = priority;
            Order = overhead.Count;
            Opacity = opacity;
            Raycasts = raycasts;
        }

        public void Draw(float shift)
        {
            View.anchoredPosition = new Vector2(Bounds.center.x + shift, Bounds.yMin);
            if (Tail != null)
            {
                Vector2 point = Tail.anchoredPosition;
                float range = Mathf.Max(0f, Bounds.width * .5f - 8f);
                point.x = Mathf.Clamp(TailX - shift, -range, range);
                Tail.anchoredPosition = point;
            }
            Group.alpha = Opacity;
            Group.blocksRaycasts = Raycasts;
        }
    }

    private static void QueueOverhead(RectTransform view, CanvasGroup group, RectTransform tail,
        float width, float height, float halfWidth, int priority, float opacity, bool raycasts)
    {
        if (Time.frameCount != overheadFrame)
        {
            overheadFrame = Time.frameCount;
            overhead.Clear();
        }
        overhead.Add(new OverheadEntry(view, group, tail, width, height, halfWidth, priority, opacity, raycasts));
    }

    private static void ResolveOverheadOverlaps()
    {
        if (overheadFrame != Time.frameCount)
            return;

        placed.Clear();
        overhead.Sort(static (a, b) =>
        {
            int priority = a.Priority.CompareTo(b.Priority);
            if (priority != 0)
                return priority;
            int interaction = b.Raycasts.CompareTo(a.Raycasts);
            return interaction != 0 ? interaction : a.Order.CompareTo(b.Order);
        });

        foreach (OverheadEntry entry in overhead)
        {
            if (entry.View == null || !entry.View.gameObject.activeInHierarchy)
                continue;

            Rect bounds = entry.Bounds;
            Transform parent = entry.View.parent;
            bool fits = CanPlace(parent, bounds);
            if (!fits && entry.Tail != null && entry.Priority != 0)
            {
                bounds.x = entry.Bounds.x + 24f;
                fits = bounds.xMax <= entry.HalfWidth && CanPlace(parent, bounds);
                if (!fits)
                {
                    bounds.x = entry.Bounds.x - 24f;
                    fits = bounds.xMin >= -entry.HalfWidth && CanPlace(parent, bounds);
                }
            }
            // Avoid nearby overhead UI when possible. Crowding must never hide an
            // entire name or message: fall back to normal canvas overlap instead.
            if (!fits) bounds = entry.Bounds;
            entry.Draw(bounds.x - entry.Bounds.x);
            placed.Add((parent, bounds));
        }
    }

    private static bool CanPlace(Transform parent, Rect bounds)
    {
        foreach (var entry in placed)
            if (entry.Parent != parent && entry.Parent.parent == parent.parent && bounds.Overlaps(entry.Bounds))
                return false;
        return true;
    }

    public void AddNickname(bool owner, bool animateArrival, Action open, Action<string> validate, Action cancel)
    {
        nicknamePlate = new NicknamePlate(root, font, owner, animateArrival, open, validate, cancel);
        Canvas.willRenderCanvases -= ResolveOverheadOverlaps;
        Canvas.willRenderCanvases += ResolveOverheadOverlaps;
        if (input != null)
            input.KeepFocusOnClick = nicknamePlate.HitTarget;
    }

    public bool NicknameLostFocus => nicknamePlate.LostFocus;
    public bool NicknameComposing => nicknamePlate.IsComposing;
    public string NicknameText => nicknamePlate.EditedText;
    public string NicknamePreviewText => nicknamePlate.VisibleText;
    public void BeginNicknameEdit(string value) => nicknamePlate.BeginEdit(value);
    public void EndNicknameEdit() => nicknamePlate.EndEdit();
    public void SetNicknameStatus(string message) => nicknamePlate.SetStatus(message);

    private sealed class NicknamePlate
    {
        private const float Height = 24f;
        private const float StatusHeight = 20f;
        private const double ArrivalDelay = 2d;
        private const float GatherSeconds = .48f;
        private static readonly Color32 OwnName = new(243, 235, 216, 255);
        private static readonly Color32 HoverName = new(255, 248, 231, 255);
        private static readonly Color32 OtherName = new(243, 235, 216, 255);
        private static readonly Color32 TextOutline = new(37, 58, 61, 255);
        private static readonly Color32 ErrorText = new(255, 185, 164, 255);
        private readonly RectTransform rect;
        private readonly CanvasGroup group;
        private readonly Text label;
        private readonly Button button;
        private readonly ChatInputField editor;
        private readonly Text status;
        private readonly double revealAt;
        private NicknameGather gather;
        private float labelWidth;
        private float stackWidth;

        public bool Editing => editor != null && editor.gameObject.activeSelf;
        public bool IsOwner => button != null;
        public bool LostFocus => editor.LostFocus;
        public bool IsComposing => editor.IsComposing;
        public string EditedText => editor.text;
        public string VisibleText => editor.VisibleText;
        public GameObject HitTarget => label.gameObject;
        public float StackHeight => Height + (Editing && status.gameObject.activeSelf ? StatusHeight : 0f);

        public NicknamePlate(RectTransform parent, Font font, bool owner, bool animateArrival,
            Action open, Action<string> validate, Action cancel)
        {
            revealAt = animateArrival ? Time.unscaledTimeAsDouble + ArrivalDelay : double.NegativeInfinity;
            rect = Child("Nickname", parent);
            rect.pivot = new Vector2(.5f, 0f);
            group = rect.gameObject.AddComponent<CanvasGroup>();
            label = MakeLabel("Name", rect, font, 14);
            label.color = owner ? OwnName : OtherName;

            if (!owner)
                return;

            label.raycastTarget = true;
            button = label.gameObject.AddComponent<Button>();
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            button.transition = Selectable.Transition.None;
            button.targetGraphic = label;
            button.onClick.AddListener(open.Invoke);

            RectTransform field = Child("Edit nickname", rect);
            Stretch(field, new Vector2(8f, 2f));
            var fieldHit = field.gameObject.AddComponent<Image>();
            fieldHit.color = Color.clear;
            Text fieldText = MakeLabel("Entered nickname", field, font, 14);
            fieldText.color = OwnName;
            fieldText.horizontalOverflow = HorizontalWrapMode.Overflow;
            editor = field.gameObject.AddComponent<ChatInputField>();
            editor.targetGraphic = fieldHit;
            editor.textComponent = fieldText;
            editor.lineType = InputField.LineType.SingleLine;
            editor.characterLimit = 64;
            editor.customCaretColor = true;
            editor.caretColor = HoverName;
            editor.caretWidth = 2;
            editor.ReplaceSelectionDuringComposition = true;
            editor.Cancel = cancel;
            editor.onValueChanged.AddListener(validate.Invoke);
            field.gameObject.SetActive(false);

            status = MakeLabel("Nickname status", rect, font, 13);
            status.color = ErrorText;
            status.rectTransform.anchorMin = status.rectTransform.anchorMax = new Vector2(.5f, 1f);
            status.rectTransform.pivot = new Vector2(.5f, 0f);
            status.rectTransform.sizeDelta = new Vector2(260f, StatusHeight);
            status.gameObject.SetActive(false);
        }

        public void BeginEdit(string value)
        {
            editor.gameObject.SetActive(true);
            SetStatus(string.Empty);
            editor.Open(value, openedWithEnter: false);
        }

        public void EndEdit()
        {
            if (EventSystem.current != null && EventSystem.current.currentSelectedGameObject == editor.gameObject)
                EventSystem.current.SetSelectedGameObject(null);
            editor.gameObject.SetActive(false);
            SetStatus(string.Empty);
        }

        public void SetStatus(string message)
        {
            status.text = message;
            status.gameObject.SetActive(message.Length != 0);
        }

        public float Size(string value, float availableWidth)
        {
            if (label.text != value)
            {
                label.text = value;
                labelWidth = Mathf.Ceil(label.preferredWidth) + 12f;
            }

            float width = Mathf.Min(availableWidth, Editing ? Mathf.Max(176f, labelWidth) : labelWidth);
            rect.sizeDelta = new Vector2(width, Height);
            stackWidth = width;
            if (Editing && status.gameObject.activeSelf)
            {
                stackWidth = Mathf.Max(width, Mathf.Min(260f, availableWidth));
                status.rectTransform.sizeDelta = new Vector2(stackWidth, StatusHeight);
            }
            return stackWidth;
        }

        public void Hide()
        {
            group.alpha = 0f;
            group.blocksRaycasts = false;
            if (button != null) button.interactable = false;
        }

        public void Draw(Vector2 origin, float halfWidth, bool speaking, bool canRename, bool remoteEditing)
        {
            rect.anchoredPosition = origin;
            float progress = Mathf.Clamp01((float)(Time.unscaledTimeAsDouble - revealAt) / GatherSeconds);
            bool revealed = progress >= 1f;
            if (progress == 0f)
            {
                group.alpha = 0f;
                group.blocksRaycasts = false;
                return;
            }

            if (Editing)
                editor.PositionCompositionWindow();
            if (button != null)
                button.interactable = revealed && canRename && !Editing;

            bool hover = button != null && button.interactable &&
                RectTransformUtility.RectangleContainsScreenPoint(rect, Input.mousePosition);
            Color tint = hover ? HoverName : IsOwner ? OwnName : OtherName;
            UpdateGather(progress, tint);
            tint.a = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.42f, 1f, progress));
            label.color = tint;
            label.enabled = !Editing;
            QueueOverhead(rect, group, null, stackWidth, StackHeight, halfWidth,
                Editing ? 0 : IsOwner || speaking || remoteEditing ? 1 : 3, 1f, IsOwner && revealed);
        }

        private void UpdateGather(float progress, Color tint)
        {
            if (progress >= 1f)
            {
                if (gather != null)
                {
                    gather.gameObject.SetActive(false);
                    UnityEngine.Object.Destroy(gather.gameObject);
                    gather = null;
                }
                return;
            }

            if (gather == null)
            {
                RectTransform pixels = Child("Nickname arrival pixels", rect);
                Stretch(pixels, Vector2.zero);
                pixels.SetAsFirstSibling();
                gather = pixels.gameObject.AddComponent<NicknameGather>();
                gather.raycastTarget = false;
            }
            gather.SetProgress(progress, tint);
        }

        private static Text MakeLabel(string name, RectTransform parent, Font font, int pixels)
        {
            RectTransform rt = Child(name, parent);
            Stretch(rt, Vector2.zero);
            var text = rt.gameObject.AddComponent<Text>();
            text.font = font;
            text.fontSize = pixels;
            text.alignment = TextAnchor.MiddleCenter;
            text.supportRichText = false;
            text.raycastTarget = false;
            var outline = rt.gameObject.AddComponent<Outline>();
            outline.effectColor = TextOutline;
            outline.effectDistance = new Vector2(1f, -1f);
            return text;
        }
    }
}

[RequireComponent(typeof(CanvasRenderer))]
internal sealed class NicknameGather : MaskableGraphic
{
    private const int ParticleCount = 32;
    private const float GoldenAngle = 2.399963f;
    private float progress;

    internal void SetProgress(float value, Color tint)
    {
        progress = value;
        color = tint;
        SetVerticesDirty();
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        float halfWidth = Mathf.Max(0f, rectTransform.rect.width * .5f - 6f);
        for (int i = 0; i < ParticleCount; i++)
        {
            float age = Mathf.InverseLerp(i % 6 * .028f, 1f, progress);
            float alpha = Mathf.SmoothStep(0f, 1f, age / .20f)
                * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.64f, 1f, age)));
            if (alpha <= .01f) continue;

            float across = (i + .5f) / ParticleCount * 2f - 1f;
            float angle = i * GoldenAngle + (1f - age) * .65f;
            float radius = (1f - age) * (1f - age);
            var target = new Vector2(across * halfWidth, Mathf.Sin(i * GoldenAngle) * 4f);
            var drift = new Vector2(Mathf.Cos(angle) * 39f + across * 18f,
                Mathf.Sin(angle) * (25f + i % 5 * 3f));
            Vector2 point = target + drift * radius;
            float half = (i % 7 == 0 ? 1.75f : 1.15f) * Mathf.Lerp(.65f, 1f, age);
            Color tint = Color.Lerp(color, Color.white, i % 7 == 0 ? .8f : .25f);
            tint.a = alpha * .9f;

            int first = mesh.currentVertCount;
            mesh.AddVert(point + new Vector2(-half, -half), tint, Vector2.zero);
            mesh.AddVert(point + new Vector2(-half, half), tint, Vector2.zero);
            mesh.AddVert(point + new Vector2(half, half), tint, Vector2.zero);
            mesh.AddVert(point + new Vector2(half, -half), tint, Vector2.zero);
            mesh.AddTriangle(first, first + 1, first + 2);
            mesh.AddTriangle(first, first + 2, first + 3);
        }
    }
}
