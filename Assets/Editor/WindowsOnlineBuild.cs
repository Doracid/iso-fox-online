using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

public static class WindowsOnlineBuild
{
    public const string ScenePath = "Assets/Scenes/Online.unity";
    public const string Executable = "IsoWhiteboxOnline.exe";

    [MenuItem("等距联机/打包 Windows 64 位")]
    private static void BuildFromMenu()
    {
        string destination = EditorUtility.SaveFolderPanel("导出 Windows 联机版", string.Empty, "IsoWhiteboxOnline-Windows");
        if (string.IsNullOrEmpty(destination))
            return;

        BuildReport report = Build(destination);
        if (report.summary.result == BuildResult.Succeeded)
            EditorUtility.RevealInFinder(Path.Combine(destination, Executable));
    }

    public static BuildReport Build(string folder, BuildOptions options = BuildOptions.None, string[] defines = null)
    {
        Directory.CreateDirectory(folder);
        return BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = new[] { ScenePath },
            locationPathName = Path.Combine(folder, Executable),
            target = BuildTarget.StandaloneWindows64,
            targetGroup = BuildTargetGroup.Standalone,
            options = options | BuildOptions.CompressWithLz4HC,
            extraScriptingDefines = defines
        });
    }
}
