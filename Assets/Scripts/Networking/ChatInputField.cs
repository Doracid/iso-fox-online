using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public sealed class ChatInputField : CompositionInputField
{
    public const int Limit = 96;

    private readonly Event keyEvent = new();
    private Image emptyCaret;
    private Color caretInk;
    private double blinkStart;
    private bool showingEmptyCaret;
    private bool openingEnterHeld;
    private bool restoreSelection;
    private int opened;
    private bool composingLastFrame;
    public Action Cancel { private get; set; }
    public GameObject KeepFocusOnClick { private get; set; }
    public bool LostFocus => Time.frameCount > opened + 1 && !isFocused;
    public bool IsComposing => composingLastFrame || !string.IsNullOrEmpty(Input.compositionString);

    public string VisibleText
    {
        get
        {
            string composition = Input.compositionString ?? string.Empty;
            int point = Mathf.Clamp(selectionAnchorPosition - composition.Length, 0, text.Length);
            return composition.Length == 0 ? text : text.Insert(point, composition);
        }
    }

    public void Open(string initialText = "", bool openedWithEnter = true)
    {
        opened = Time.frameCount;
        openingEnterHeld = openedWithEnter;
        restoreSelection = false;
        composingLastFrame = false;
        ResetComposition();
        SetTextWithoutNotify(initialText);
        blinkStart = Time.unscaledTimeAsDouble;
        UpdateCaret(true);
        EventSystem.current.SetSelectedGameObject(gameObject);
        ActivateInputField();
    }

    public void SetEmptyCaret(Image image, Color ink)
    {
        emptyCaret = image;
        caretInk = ink;
        customCaretColor = true;
        caretWidth = 2;
        caretBlinkRate = 1.5f;
    }

    protected override void LateUpdate()
    {
        if (restoreSelection)
        {
            restoreSelection = false;
            EventSystem events = EventSystem.current;
            if (events != null && events.currentSelectedGameObject == null)
                events.SetSelectedGameObject(gameObject);
        }

        base.LateUpdate();
        string composition = isFocused ? Input.compositionString ?? string.Empty : string.Empty;
        if (isFocused)
            RefreshComposition(composition);
        composingLastFrame = composition.Length != 0;
        if (!Input.GetKey(KeyCode.Return) && !Input.GetKey(KeyCode.KeypadEnter))
            openingEnterHeld = false;
        UpdateCaret(text.Length == 0 && !composingLastFrame);
    }

    public override void OnDeselect(BaseEventData eventData)
    {
        if (isFocused && eventData is PointerEventData pointer && pointer.button == PointerEventData.InputButton.Left &&
            pointer.pointerCurrentRaycast.gameObject is GameObject target &&
            (target == KeepFocusOnClick || (multiLine && target.GetComponentInParent<ChatBubbleClick>() != null)))
        {
            // Keep keyboard and IME focus when clicking a related control.
            restoreSelection = true;
            return;
        }

        base.OnDeselect(eventData);
    }

    private void UpdateCaret(bool empty)
    {
        if (emptyCaret == null)
            return;

        if (empty && !showingEmptyCaret)
            blinkStart = Time.unscaledTimeAsDouble;
        showingEmptyCaret = empty;
        caretColor = empty ? Color.clear : caretInk;
        double phase = (Time.unscaledTimeAsDouble - blinkStart) % 0.72d;
        emptyCaret.enabled = empty && phase < 0.46d;
    }

    public override void OnUpdateSelected(BaseEventData eventData)
    {
        if (!isFocused)
            return;

        RefreshComposition(Input.compositionString ?? string.Empty);
        bool changed = false;
        while (Event.PopEvent(keyEvent))
        {
            bool enter = keyEvent.keyCode == KeyCode.Return || keyEvent.keyCode == KeyCode.KeypadEnter;
            if (keyEvent.rawType == EventType.KeyUp && enter)
                openingEnterHeld = false;
            if (keyEvent.rawType == EventType.KeyDown)
            {
                if (enter || keyEvent.keyCode == KeyCode.Escape)
                {
                    // The IME can clear its composition on the same frame as the confirming key.
                    if (Time.frameCount == opened || (enter && openingEnterHeld) || IsComposing)
                        continue;

                    eventData.Use();
                    if (keyEvent.keyCode == KeyCode.Escape)
                        Cancel?.Invoke();
                    else
                        SendOnSubmit();
                    return;
                }
                KeyPressed(keyEvent);
                changed = true;
            }
            else if ((keyEvent.type == EventType.ValidateCommand || keyEvent.type == EventType.ExecuteCommand) && keyEvent.commandName == "SelectAll")
            {
                SelectAll();
                changed = true;
            }
        }
        RefreshComposition(Input.compositionString ?? string.Empty, changed);
        eventData.Use();
    }

    public void PositionCompositionWindow()
    {
        if (EventSystem.current == null || EventSystem.current.currentSelectedGameObject != gameObject ||
            textComponent == null || textComponent.canvas == null)
            return;

        var rect = textComponent.rectTransform;
        var canvas = textComponent.canvas;
        Vector3 anchor = rect.TransformPoint(new Vector3(rect.rect.center.x, rect.rect.yMin));
        Camera camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
        Vector2 screen = RectTransformUtility.WorldToScreenPoint(camera, anchor);
        Input.compositionCursorPos = new Vector2(screen.x, Screen.height - screen.y);
    }
}
