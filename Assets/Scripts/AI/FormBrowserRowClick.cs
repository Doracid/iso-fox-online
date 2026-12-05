using System;
using UnityEngine;
using UnityEngine.EventSystems;

// Only handles clicks so dragging a row still reaches the parent ScrollRect.
public sealed class FormBrowserRowClick : MonoBehaviour, IPointerClickHandler
{
    internal Action<PointerEventData> Clicked;

    public void OnPointerClick(PointerEventData eventData)
    {
        if (eventData.button == PointerEventData.InputButton.Left)
            Clicked?.Invoke(eventData);
    }
}
