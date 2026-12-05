using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;

// The local AI bridge uses HTTP on loopback. FormWorkshop validates remote URLs as HTTPS.
[InitializeOnLoad]
public sealed class AIFormsEditorSettings : IPreprocessBuildWithReport
{
    static AIFormsEditorSettings() => EnableLocalService();

    public int callbackOrder => 0;

    public void OnPreprocessBuild(BuildReport report) => EnableLocalService();

    private static void EnableLocalService()
    {
        if (PlayerSettings.insecureHttpOption != InsecureHttpOption.AlwaysAllowed)
            PlayerSettings.insecureHttpOption = InsecureHttpOption.AlwaysAllowed;
    }
}
