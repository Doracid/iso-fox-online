using System;
using UnityEngine;

public sealed class GameAudioBank : ScriptableObject
{
    [Serializable] public struct Entry { public string id; public AudioClip clip; }
    public Entry[] entries;
}
