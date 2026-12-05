using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public class CompositionInputField : InputField
{
    private string displayedComposition = string.Empty;
    private (string Original, string Remainder, int Anchor, int Focus)? compositionSelection;
    private bool discardPreeditOnDeselect;

    public bool ReplaceSelectionDuringComposition { private get; set; }

    private static string Composition => EventSystem.current != null && EventSystem.current.currentInputModule != null
        ? EventSystem.current.currentInputModule.input.compositionString : Input.compositionString;

    public override void OnUpdateSelected(BaseEventData eventData)
    {
        if (!isFocused) return;
        RefreshComposition(Composition);
        base.OnUpdateSelected(eventData);
        if (isFocused) RefreshComposition(Composition);
    }

    protected override void LateUpdate()
    {
        base.LateUpdate();
        if (isFocused) RefreshComposition(Composition);
    }

    public override void OnDeselect(BaseEventData eventData)
    {
        // uGUI attempts to append the unfinished candidate on blur. Keep the previous value.
        discardPreeditOnDeselect = compositionSelection.HasValue;
        ResetComposition();
        try
        {
            base.OnDeselect(eventData);
        }
        finally
        {
            discardPreeditOnDeselect = false;
        }
    }

    protected override void Append(string input)
    {
        if (!discardPreeditOnDeselect) base.Append(input);
    }

    protected override void OnDisable()
    {
        ResetComposition();
        base.OnDisable();
    }

    protected void ResetComposition()
    {
        if (compositionSelection is { } previous && text == previous.Remainder)
        {
            SetTextWithoutNotify(previous.Original);
            m_CaretPosition = previous.Anchor;
            m_CaretSelectPosition = previous.Focus;
        }
        compositionSelection = null;
        displayedComposition = string.Empty;
    }

    protected void RefreshComposition(string composition, bool textChanged = false)
    {
        composition ??= string.Empty;
        if (composition.Length == 0)
        {
            textChanged |= displayedComposition.Length != 0;
            ResetComposition();
        }
        else if (ReplaceSelectionDuringComposition && !readOnly && !compositionSelection.HasValue
            && m_CaretPosition != m_CaretSelectPosition)
        {
            // Unity draws preedit at the caret and otherwise leaves the selected characters in place.
            int start = Mathf.Min(m_CaretPosition, m_CaretSelectPosition);
            int count = Mathf.Abs(m_CaretPosition - m_CaretSelectPosition);
            string remaining = text.Remove(start, count);
            compositionSelection = (text, remaining, m_CaretPosition, m_CaretSelectPosition);
            m_CaretPosition = m_CaretSelectPosition = start;
            SetTextWithoutNotify(remaining);
            textChanged = true;
        }

        if (textChanged || composition != displayedComposition)
        {
            displayedComposition = composition;
            UpdateLabel();
        }
    }
}
