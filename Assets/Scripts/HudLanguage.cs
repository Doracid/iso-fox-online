using System;
using UnityEngine;
using UnityEngine.UI;

public sealed class HudLanguage : MonoBehaviour
{
    [Serializable]
    private struct Label
    {
        public Text text;
        public string chinese;
    }

    [SerializeField] private Label[] labels;

    private Font localizedFont;

    public Font ChineseFont { get; private set; }

    private void Awake()
    {
#if UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX
        string[] fontNames = { "PingFang SC", "Hiragino Sans GB", "Heiti SC", "Noto Sans CJK SC" };
#else
        string[] fontNames = { "Microsoft YaHei UI", "Microsoft YaHei", "PingFang SC", "Noto Sans CJK SC", "SimHei" };
#endif
        localizedFont = Font.CreateDynamicFontFromOSFont(fontNames, 32);

        if (localizedFont == null || !localizedFont.HasCharacter('等'))
            return;

        ChineseFont = localizedFont;

        foreach (Label label in labels)
        {
            if (label.text == null)
                continue;
            label.text.font = localizedFont;
            label.text.text = label.chinese;
        }
    }

    private void OnDestroy()
    {
        if (localizedFont != null)
            Destroy(localizedFont);
    }
}
