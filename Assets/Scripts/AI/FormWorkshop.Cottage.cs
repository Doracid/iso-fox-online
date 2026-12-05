using UnityEngine;
using UnityEngine.UI;

public sealed partial class FormWorkshop
{
    internal const string CottageUnlockedPreference = "player.mage.cottage-unlocked";
    private const string CottageVisitedPreference = "player.mage.cottage-visited";
    internal const string UtilitySpaceGuidePreference = "player.guide.utility-space-shown";
    private static bool? utilitySpaceGuideDoneCache;
    internal static bool UtilitySpaceGuideDone
        => utilitySpaceGuideDoneCache ??= PlayerPrefs.GetInt(UtilitySpaceGuidePreference, 0) == 1;
    internal static void CompleteUtilitySpaceGuide()
    {
        if (UtilitySpaceGuideDone) return;
        utilitySpaceGuideDoneCache = true;
        PlayerPrefs.SetInt(UtilitySpaceGuidePreference, 1);
        PlayerPrefs.Save();
    }

    private MageNoticeEffect cottagePrompt, mageDialogueNotice, utilitySpacePrompt;
    private Text mageDialogueText;
    private bool cottageVisited, shortcutUnlocked;
    private bool? hasCustomForms;

    private void InitializeCottage()
    {
        shortcutUnlocked = PlayerPrefs.GetInt(CottageUnlockedPreference, 0) == 1;
        cottageVisited = shortcutUnlocked || PlayerPrefs.GetInt(CottageVisitedPreference, 0) == 1;
        _ = UtilitySpaceGuideDone;
        cottagePrompt = CreateMageNotice("小屋入口提示", "点击<color=#F4CB78>Enter</color>进入",
            246, out Image entranceNotice, out Text entranceLabel);
        entranceLabel.supportRichText = true;
        entranceNotice.raycastTarget = true;
        Button button = entranceNotice.gameObject.AddComponent<Button>();
        button.targetGraphic = entranceNotice;
        button.onClick.AddListener(() => TryEnterCottage());

        utilitySpacePrompt = CreateMageNotice("辅助施法指引", "按<color=#F4CB78>SPACE</color>试试效果",
            268, out _, out Text utilityLabel);
        utilityLabel.supportRichText = true;
        LayoutShortcut();

        FormLibrary.ContentsChanged += RefreshMageProfile;
        RefreshMageProfile();
    }

    private void RefreshMageProfile()
    {
        if (player == null || !player.IsSpawned) return;
        bool custom = FormLibrary.ListForBrowser(out _).Exists(entry => !FormLibrary.IsDefault(entry));
        if (hasCustomForms == custom) return;
        hasCustomForms = custom;
        player.SetMageProfileRpc(custom, cottageVisited, shortcutUnlocked);
    }

    private bool CottageDialogueFinished => player.MageCottageIntroduced
        && !player.MageShortcutSpeaking && mageDialogueNotice?.IsActive != true;

    private bool CottageEntranceAvailable => mage != null && CottageDialogueFinished && !IsOpen && !player.FormsLocked
        && !player.ChatInputActive && !player.NicknameInputActive && !GameAudio.SettingsOpen
        && mage.CanEnterCottage(player.TrialPosition);

    internal bool WaitingAtCottageDoor => mage != null && !player.FormsLocked && !CottageDialogueFinished
        && mage.CanEnterCottage(player.TrialPosition);

    internal bool TryEnterCottage()
    {
        if (!CottageEntranceAvailable) return false;
        designer.SetOpen(true);
        if (!designer.IsOpen) return false;
        cottagePrompt.ScatterAboveWorkshop();
        if (!cottageVisited)
        {
            cottageVisited = true;
            PlayerPrefs.SetInt(CottageVisitedPreference, 1);
            PlayerPrefs.Save();
            player.SetMageProfileRpc(hasCustomForms == true, true, shortcutUnlocked);
        }
        designer.StartCottageTutorial();
        return true;
    }

    internal bool UtilitySpaceGuideActive => !UtilitySpaceGuideDone
        && !CottageEntranceAvailable && mageDialogueNotice?.IsActive != true
        && !IsOpen && !player.ChatInputActive && !player.NicknameInputActive && !GameAudio.SettingsOpen
        && player != null && player.HasAnyAimPreview();

    private void UpdateMageNotices()
    {
        bool showEntrance = CottageEntranceAvailable;
        cottagePrompt.SetShown(showEntrance);

        if (utilitySpacePrompt == null) return;
        utilitySpacePrompt.SetShown(UtilitySpaceGuideActive);
    }

    private void UpdateCottageStory()
    {
        if (shortcutUnlocked || !player.MageShortcutUnlocked) return;
        shortcutUnlocked = true;
        PlayerPrefs.SetInt(CottageUnlockedPreference, 1);
        PlayerPrefs.Save();
        LayoutShortcut();
        SummonShortcut();
    }

    private void UpdateMageDialogue()
    {
        bool witchVisible = mage.WitchOnScreen();
        string overhead = player.MageOverheadLine;
        string continuation = player.MageContinuationLine;
        if (!witchVisible && player.MageTurn != 0 && string.IsNullOrEmpty(continuation)) continuation = overhead;
        mage.Layout(witchVisible ? overhead : string.Empty, player.TrialPosition);
        ShowMageDialogue(continuation);
    }

    private void ShowMageDialogue(string line)
    {
        if (string.IsNullOrEmpty(line))
        {
            mageDialogueNotice?.SetShown(false);
            return;
        }

        if (mageDialogueNotice == null)
            mageDialogueNotice = CreateMageNotice("女巫对白", "", 504, out _, out mageDialogueText);

        if (mageDialogueText.text != line) mageDialogueText.text = line;
        mageDialogueNotice.SetShown(true);
    }

    private void LayoutShortcut()
    {
        designerEntry.gameObject.SetActive(shortcutUnlocked);
        editDesign.gameObject.SetActive(shortcutUnlocked);
    }

    private void SummonShortcut()
    {
        var button = (RectTransform)designerEntry.transform;
        Vector2 size = button.rect.size;
        RectTransform holder = Rect("魔女小屋召唤", shortcuts, size, button.anchoredPosition);
        holder.anchorMin = holder.anchorMax = button.anchorMin;
        button.SetParent(holder, false);
        button.anchorMin = button.anchorMax = new Vector2(.5f, .5f);
        button.anchoredPosition = Vector2.zero;

        MageNoticeEffect spell = Rect("召唤星光", holder, size + new Vector2(160f, 130f), Vector2.zero)
            .gameObject.AddComponent<MageNoticeEffect>();
        spell.Initialize(holder, button, summon: true);
        spell.SetShown(true);
    }
}
