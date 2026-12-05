using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

internal sealed partial class FoxChatBubbles : IDisposable
{
    public const int Levels = 5;
    private const float MaxWidth = 288f;
    private const float Gap = 9f;
    private static readonly Color32 Ink = new(45, 59, 48, 255);
    private static readonly Color32 Paper = new(252, 252, 237, 255);
    private static readonly Color32 DraftPaper = new(255, 240, 203, 255);
    private static readonly float[] Opacity = { 1f, 0.84f, 0.63f, 0.41f, 0.2f };

    private readonly RectTransform root;
    private readonly Font font;
    private readonly Camera camera;
    private readonly ChatInputField input;
    private readonly Bubble draft;
    private string shownLine;
    private readonly Dictionary<uint, Bubble> sent = new();
    private readonly List<uint> removed = new();
    private readonly List<(Bubble Bubble, float Alpha)> stack = new(Levels);
    private bool stackBelow;

    public string EditedText => input.VisibleText;
    public bool HasLostFocus => input.LostFocus;

    public FoxChatBubbles(Canvas canvas, bool owner, Action<string> submit, Action cancel, bool mageSpeech = false)
    {
        root = Child("Overhead chat", canvas.transform);
        Stretch(root, Vector2.zero);
        font = canvas.GetComponent<HudLanguage>()?.ChineseFont ?? Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        camera = Camera.main;
        draft = new Bubble(root, font, DraftPaper, mageSpeech);
        if (owner)
        {
            input = draft.Rect.gameObject.AddComponent<ChatInputField>();
            input.targetGraphic = draft.HitArea;
            input.textComponent = draft.Label;
            input.lineType = InputField.LineType.MultiLineSubmit;
            input.characterLimit = ChatInputField.Limit;
            input.onValidateInput = (_, _, character) => char.IsControl(character) ? ' ' : character;
            input.onSubmit.AddListener(submit.Invoke);
            input.Cancel = cancel;
            draft.HitArea.raycastTarget = true;

            RectTransform cursor = Child("Blinking pixel caret", draft.Rect);
            cursor.anchorMin = cursor.anchorMax = new Vector2(0f, 0.5f);
            cursor.pivot = new Vector2(0f, 0.5f);
            cursor.anchoredPosition = new Vector2(10f, 0f);
            cursor.sizeDelta = new Vector2(2f, 16f);
            Image cursorImage = cursor.gameObject.AddComponent<Image>();
            cursorImage.color = Ink;
            cursorImage.raycastTarget = false;
            input.SetEmptyCaret(cursorImage, Ink);
        }
        draft.Rect.gameObject.SetActive(false);
    }

    public void BeginEdit(int limit)
    {
        // A spectator can be looking far away from their own death location.
        // Activate before selecting the field so keyboard/IME focus can be acquired.
        root.gameObject.SetActive(true);
        input.characterLimit = limit;
        draft.Rect.gameObject.SetActive(true);
        draft.Size(string.Empty, MaxWidth);
        input.Open();
    }

    public void EndEdit()
    {
        if (input != null && EventSystem.current != null && EventSystem.current.currentSelectedGameObject == input.gameObject)
            EventSystem.current.SetSelectedGameObject(null);
        if (draft.Rect != null)
            draft.Rect.gameObject.SetActive(false);
    }

    public void Dispose()
    {
        EndEdit();
        if (root != null)
            Object.Destroy(root.gameObject);
    }

    public void ShowLine(Vector3 head, string line)
    {
        if (camera == null || root == null)
            return;
        bool visible = !string.IsNullOrEmpty(line);
        draft.Rect.gameObject.SetActive(visible);
        if (!visible)
            return;
        if (shownLine != line)
        {
            shownLine = line;
            draft.Label.text = line;
        }
        draft.FitMessage(line, Mathf.Min(420f, Mathf.Max(44f, root.rect.width - 12f)));
        draft.Draw(Project(head), root.rect, 0f, 1f, true);
    }

    private Vector2 Project(Vector3 position)
    {
        Vector2 screen = camera.WorldToScreenPoint(position);
        RectTransformUtility.ScreenPointToLocalPointInRectangle(root, screen, null, out Vector2 origin);
        return origin - root.rect.center;
    }

    public void Layout(Vector3 position, float headHeight, bool actorVisible, string nickname, bool canRename,
        bool editing, string text, int count, Func<int, (uint Id, string Text, float LifetimeOpacity)> read,
        bool aboveHealthBar, bool nicknameDraftVisible, bool showNickname = true, bool keepEditorOnScreen = false)
    {
        if (camera == null || root == null)
            return;

        Vector3 screen = camera.WorldToScreenPoint(position);
        bool onScreen = camera.pixelRect.Contains((Vector2)screen);
        bool offscreenEditor = keepEditorOnScreen && editing && input != null && (!onScreen || screen.z <= 0f);
        bool visible = actorVisible && ((screen.z > 0f && onScreen) || offscreenEditor);
        if (root.gameObject.activeSelf != visible)
            root.gameObject.SetActive(visible);
        if (!visible)
            return;

        Rect bounds = root.rect;
        float top = bounds.height * .5f - 6f;
        float bottom = -top;
        Vector2 head = Project(position + camera.transform.up * headHeight);
        float availableWidth = Mathf.Max(44f, bounds.width - 12f);
        showNickname |= nicknamePlate.Editing || nicknameDraftVisible;
        float nameWidth = showNickname ? nicknamePlate.Size(nickname, availableWidth) : 0f;
        float nameStackHeight = showNickname ? nicknamePlate.StackHeight : 0f;
        float width = nameWidth;
        float bubbleWidth = Mathf.Min(MaxWidth, availableWidth);

        draft.Rect.gameObject.SetActive(editing);
        if (editing)
        {
            if (input == null)
                draft.Label.text = text.Length == 0 ? "…" : text;
            draft.Size(text, bubbleWidth);
            width = Mathf.Max(width, draft.Width);
        }

        foreach (Bubble bubble in sent.Values)
            bubble.Present = false;

        stack.Clear();
        int level = editing ? 1 : 0;
        for (int index = count - 1; index >= 0; index--)
        {
            var message = read(index);
            if (!sent.TryGetValue(message.Id, out Bubble bubble))
            {
                if (level >= Levels || message.LifetimeOpacity == 0f)
                    continue;

                bubble = new Bubble(root, font, Paper);
                bubble.Label.text = message.Text;
                bubble.EnableDismissal();
                sent.Add(message.Id, bubble);
            }

            bubble.Present = bubble.Dismissed || message.LifetimeOpacity > 0f;
            if (bubble.Dismissed || message.LifetimeOpacity <= 0f)
                continue;

            bubble.FitMessage(message.Text, bubbleWidth);
            float alpha = level < Levels ? Opacity[level] * message.LifetimeOpacity : 0f;
            if (alpha > 0f)
                width = Mathf.Max(width, bubble.Width);
            stack.Add((bubble, alpha));
            ++level;
        }

        float nameX = ClampOverheadX(head.x, bounds.width, nameWidth);
        float x = ClampOverheadX(head.x, bounds.width, width);
        float nameY = Mathf.Clamp(head.y + (aboveHealthBar ? 4f : 6f), bottom, top - nameStackHeight);
        float halfWidth = bounds.width * .5f - 5f;
        if (showNickname)
            nicknamePlate.Draw(new Vector2(nameX, nameY), halfWidth, editing || stack.Count > 0, canRename, nicknameDraftVisible);
        else
            nicknamePlate.Hide();

        float initialY = nameY + nameStackHeight + 12f;
        float importantHeight = (editing ? draft.Height + Gap : 0f) + (stack.Count > 0 ? stack[0].Bubble.Height : 0f);
        bool below = importantHeight > top - initialY && nameY > 0f;
        bool changedSide = stackBelow != below;
        stackBelow = below;
        if (below)
            initialY = Project(position).y - 12f;
        if (offscreenEditor)
            initialY = Mathf.Clamp(initialY, below ? bottom + draft.Height : bottom, below ? top : top - draft.Height);
        Vector2 origin = new(x, initialY);
        float used = 0f;
        if (editing)
        {
            draft.Draw(origin, bounds, below ? -draft.Height : 0f, 1f, true, head.x, below);
            draft.QueueForOverlap(halfWidth, input != null ? 0 : 2);
            used = draft.Height + Gap;
        }
        int visibleLevel = 0;
        foreach (var entry in stack)
        {
            Bubble bubble = entry.Bubble;
            float offset = below ? -used - bubble.Height : used;
            bool fits = below ? initialY + offset >= bottom : initialY + offset + bubble.Height <= top;
            bubble.Draw(origin, bounds, offset, fits ? entry.Alpha : 0f, changedSide, head.x, below);
            bubble.QueueForOverlap(halfWidth, visibleLevel++ == 0 ? 2 : 4);
            used += bubble.Height + Gap;
        }

        removed.Clear();
        foreach (var entry in sent)
        {
            Bubble bubble = entry.Value;
            if (bubble.Dismissed)
            {
                if (!bubble.Present)
                {
                    Object.Destroy(bubble.Rect.gameObject);
                    removed.Add(entry.Key);
                }
                continue;
            }

            if (!bubble.Present)
                bubble.Draw(origin, bounds, bubble.Offset + (below ? -14f : 14f), 0f, changedSide, head.x, below);
            if (bubble.Alpha < 0.015f && !bubble.Visible)
            {
                Object.Destroy(bubble.Rect.gameObject);
                removed.Add(entry.Key);
            }
        }

        foreach (uint id in removed)
            sent.Remove(id);
        if (editing && draft.Rect.GetSiblingIndex() != root.childCount - 1)
            draft.Rect.SetAsLastSibling();
    }

    private static float ClampOverheadX(float x, float screenWidth, float contentWidth)
    {
        float margin = Mathf.Max(0f, (screenWidth - contentWidth) * .5f - 6f);
        return Mathf.Clamp(x, -margin, margin);
    }

    private sealed class Bubble
    {
        public readonly RectTransform Rect;
        public readonly Text Label;
        public readonly Image HitArea;
        private readonly CanvasGroup group;
        private readonly Image horizontalEdge;
        private readonly Image verticalEdge;
        private readonly RectTransform tip;
        private readonly float textPadding, minimumWidth, minimumHeight;
        private string sizeText;
        private float sizeWidth;
        private float maxMessageWidth;
        private float opacity = 1f;
        private bool positioned;

        public bool Present;
        public bool Dismissed { get; private set; }
        public bool Visible { get; private set; }
        public float Offset { get; private set; }
        public float Height => Rect.sizeDelta.y;
        public float Width => Rect.sizeDelta.x;
        public float Alpha => opacity;

        public Bubble(RectTransform parent, Font font, Color color, bool mageSpeech = false)
        {
            Rect = Child("Speech bubble", parent);
            Rect.pivot = new Vector2(0.5f, 0);
            group = Rect.gameObject.AddComponent<CanvasGroup>();
            textPadding = mageSpeech ? 14f : 10f;
            minimumWidth = mageSpeech ? 64f : 44f;
            minimumHeight = mageSpeech ? 36f : 32f;
            Color edge = mageSpeech ? MageNoticeStyle.Edge : Ink;
            Color fill = mageSpeech ? MageNoticeStyle.Background : color;
            Block("Shadow", Rect, new Color32(36, 46, 37, 44), new Vector2(2, -3), new Vector2(-2, 3));
            horizontalEdge = Block("Horizontal edge", Rect, edge, new Vector2(2, 0), new Vector2(-2, 0));
            verticalEdge = Block("Vertical edge", Rect, edge, new Vector2(0, 2), new Vector2(0, -2));
            HitArea = Block("Paper", Rect, fill, new Vector2(2, 2), new Vector2(-2, -2));

            tip = Child("Tail", Rect);
            tip.anchorMin = tip.anchorMax = new Vector2(0.5f, 0);
            tip.sizeDelta = new Vector2(8, 6);
            tip.anchoredPosition = new Vector2(0, -2);
            Block("Edge", tip, edge, Vector2.zero, Vector2.zero);
            Block("Paper", tip, fill, new Vector2(2, 2), new Vector2(-2, 0));

            // InputField creates its caret as the first sibling of its Text. Keep both inside
            // a foreground layer so the native caret and selection aren't behind the paper.
            var textLayer = Child("Text and caret", Rect);
            Stretch(textLayer, new Vector2(textPadding, 5f));
            var labelRect = Child("Message", textLayer);
            Stretch(labelRect, Vector2.zero);
            Label = labelRect.gameObject.AddComponent<Text>();
            Label.font = font;
            Label.fontSize = 16;
            Label.color = Ink;
            Label.alignment = TextAnchor.MiddleLeft;
            Label.supportRichText = false;
            Label.horizontalOverflow = HorizontalWrapMode.Wrap;
            Label.verticalOverflow = VerticalWrapMode.Truncate;
            Label.raycastTarget = false;
            if (mageSpeech) MageNoticeStyle.ApplyText(Label);
        }

        public void EnableDismissal()
        {
            HitArea.raycastTarget = horizontalEdge.raycastTarget = verticalEdge.raycastTarget = true;
            var hit = Rect.gameObject.AddComponent<ChatBubbleClick>();
            hit.Dismiss = Dismiss;
        }

        private void Dismiss()
        {
            Dismissed = true;
            Rect.gameObject.SetActive(false);
        }

        public void Size(string text, float width)
        {
            if (sizeText == text && sizeWidth == width)
                return;

            sizeText = text;
            sizeWidth = width;
            float padding = Mathf.Min(textPadding, (width - 24f) * .5f);
            Stretch((RectTransform)Label.rectTransform.parent, new Vector2(padding, 5f));
            var settings = Label.GetGenerationSettings(new Vector2(width - 2f * padding, 0));
            float height = Label.cachedTextGeneratorForLayout.GetPreferredHeight(text, settings) / Label.pixelsPerUnit;
            Rect.sizeDelta = new Vector2(width, Mathf.Max(minimumHeight, Mathf.Ceil(height) + 14f));
        }

        public void FitMessage(string text, float maxWidth)
        {
            if (sizeText == text && maxMessageWidth == maxWidth)
                return;

            maxMessageWidth = maxWidth;
            Size(text, Mathf.Clamp(Label.preferredWidth + 2f * textPadding, Mathf.Min(minimumWidth, maxWidth), maxWidth));
        }

        public void Draw(Vector2 origin, UnityEngine.Rect bounds, float offset, float alpha, bool snap = false,
            float? speakerX = null, bool tailOnTop = false)
        {
            float ease = snap || !positioned ? 1f : 1f - Mathf.Exp(-14f * Time.unscaledDeltaTime);
            positioned = true;
            Visible = alpha > 0;
            Offset = Mathf.Lerp(Offset, offset, ease);
            if (Mathf.Abs(Offset - offset) < .01f) Offset = offset;
            opacity = Mathf.Lerp(opacity, alpha, ease);
            if (Mathf.Abs(opacity - alpha) < .001f) opacity = alpha;
            if (group.alpha != opacity) group.alpha = opacity;
            bool raycasts = Visible && opacity > .02f;
            if (group.blocksRaycasts != raycasts) group.blocksRaycasts = raycasts;
            float margin = Rect.sizeDelta.x * 0.5f + 5;
            origin.x = Mathf.Clamp(origin.x, -bounds.width / 2f + margin, bounds.width / 2f - margin);
            Vector2 position = new(Mathf.Round(origin.x), Mathf.Round(origin.y + Offset));
            if (Rect.anchoredPosition != position) Rect.anchoredPosition = position;
            float tailLimit = Mathf.Max(0f, Width * .5f - 8f);
            Vector2 tailAnchor = new(.5f, tailOnTop ? 1f : 0f);
            tip.anchorMin = tip.anchorMax = tailAnchor;
            tip.anchoredPosition = new Vector2(Mathf.Round(Mathf.Clamp((speakerX ?? position.x) - position.x, -tailLimit, tailLimit)),
                tailOnTop ? 2f : -2f);
            tip.localScale = new Vector3(1f, tailOnTop ? -1f : 1f, 1f);
        }

        public void QueueForOverlap(float halfWidth, int priority)
        {
            if (Visible || opacity > .02f)
                QueueOverhead(Rect, group, tip, Width, Height, halfWidth, priority, opacity, group.blocksRaycasts);
        }
    }

    private static Image Block(string name, RectTransform parent, Color color, Vector2 lower, Vector2 upper)
    {
        RectTransform rect = Child(name, parent);
        Stretch(rect, Vector2.zero);
        rect.offsetMin = lower;
        rect.offsetMax = upper;
        var image = rect.gameObject.AddComponent<Image>();
        image.color = color;
        image.raycastTarget = false;
        return image;
    }

    private static RectTransform Child(string name, Transform parent)
    {
        var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        return rect;
    }

    private static void Stretch(RectTransform rect, Vector2 padding)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = padding;
        rect.offsetMax = -padding;
    }
}
