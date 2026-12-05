using UnityEngine;
using UnityEngine.UI;

public sealed partial class FormWorkshop
{
    // Retained only for compatibility with old local tutorial saves.
    internal const string CottageUnlockedPreference = "player.mage.cottage-unlocked";
    internal const string UtilitySpaceGuidePreference = "player.guide.utility-space-shown";
    private static bool? utilitySpaceGuideDoneCache;
    internal static bool UtilitySpaceGuideDone => utilitySpaceGuideDoneCache ??= PlayerPrefs.GetInt(UtilitySpaceGuidePreference,0)==1;
    internal static void CompleteUtilitySpaceGuide(){if(UtilitySpaceGuideDone)return;utilitySpaceGuideDoneCache=true;PlayerPrefs.SetInt(UtilitySpaceGuidePreference,1);PlayerPrefs.Save();}
    MageNoticeEffect utilitySpacePrompt;
    void InitializeUtilityNotice(){utilitySpacePrompt=CreateMageNotice("辅助施法指引","按<color=#F4CB78>SPACE</color>试试效果",268,out _,out Text label);label.supportRichText=true;}
    internal bool UtilitySpaceGuideActive => !UtilitySpaceGuideDone && !IsOpen && !player.ShopOpen && !player.ChatInputActive && !player.NicknameInputActive && !GameAudio.SettingsOpen && player.HasAnyAimPreview();
    void UpdateMageNotices()=>utilitySpacePrompt?.SetShown(UtilitySpaceGuideActive);
}
