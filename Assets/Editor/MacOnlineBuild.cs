using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

public static class MacOnlineBuild
{
    private const string BundleName = "IsoWhiteboxOnline.app";

    [MenuItem("等距联机/打包 macOS 通用版")]
    private static void BuildFromMenu()
    {
        if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Standalone, BuildTarget.StandaloneOSX))
        {
            EditorUtility.DisplayDialog("缺少 macOS 构建模块", "请在 Unity Hub 为当前编辑器添加 macOS Build Support (Mono)。", "确定");
            return;
        }

        string folder = EditorUtility.SaveFolderPanel("导出 macOS 联机版", string.Empty, "IsoWhiteboxOnline-macOS");
        if (string.IsNullOrEmpty(folder))
            return;

        BuildReport report = Build(folder);
        if (report.summary.result == BuildResult.Succeeded)
        {
            string bundle = report.summary.outputPath;
            string archive = bundle + ".zip";
            EditorUtility.RevealInFinder(File.Exists(archive) ? archive : bundle);
        }
    }

    public static BuildReport Build(string folder)
    {
        // Resolve the optional module only when building, so a Windows-only editor can still open the project.
        Type settings = Type.GetType("UnityEditor.OSXStandalone.UserBuildSettings, UnityEditor.OSXStandalone.Extensions", true);
        var architecture = settings.GetProperty("architecture");
        var createXcodeProject = settings.GetProperty("createXcodeProject");
        object previousArchitecture = architecture.GetValue(null);
        object previousXcodeProject = createXcodeProject.GetValue(null);
        Directory.CreateDirectory(folder);
        try
        {
            architecture.SetValue(null, OSArchitecture.x64ARM64);
            createXcodeProject.SetValue(null, false);
            return BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { WindowsOnlineBuild.ScenePath },
                locationPathName = Path.Combine(folder, BundleName),
                target = BuildTarget.StandaloneOSX,
                targetGroup = BuildTargetGroup.Standalone,
                options = BuildOptions.CompressWithLz4HC
            });
        }
        finally
        {
            architecture.SetValue(null, previousArchitecture);
            createXcodeProject.SetValue(null, previousXcodeProject);
        }
    }
}

internal sealed class MacShareArchive : IPostprocessBuildWithReport
{
    public int callbackOrder => int.MaxValue;

    public void OnPostprocessBuild(BuildReport report)
    {
        string bundle = report.summary.outputPath;
        if (Application.platform != RuntimePlatform.WindowsEditor || report.summary.platform != BuildTarget.StandaloneOSX
            || !bundle.EndsWith(".app", StringComparison.OrdinalIgnoreCase) || !Directory.Exists(bundle))
            return;

        string archive = bundle + ".zip";
        try
        {
            MacAppArchive.Write(bundle, archive);
            Debug.Log($"macOS 分享包已创建：{archive}");
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
        {
            throw new BuildFailedException($"无法创建 macOS 分享包：{error.Message}");
        }
    }
}
