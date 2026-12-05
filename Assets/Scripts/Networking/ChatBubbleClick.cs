using System;
using UnityEngine;
using UnityEngine.EventSystems;

public sealed class ChatBubbleClick : MonoBehaviour, IPointerClickHandler
{
    public Action Dismiss { private get; set; }

    public void OnPointerClick(PointerEventData eventData)
    {
        if (eventData.button == PointerEventData.InputButton.Left)
            Dismiss?.Invoke();
    }
}
