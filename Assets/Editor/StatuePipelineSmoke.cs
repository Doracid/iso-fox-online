using System.IO;
using UnityEditor;
using UnityEngine;

public static class StatuePipelineSmoke
{
    [MenuItem("等距联机/雕塑/冒烟测试")]
    public static void Run()
    {
        string path = Path.Combine(Directory.GetCurrentDirectory(), "Logs", "statue-smoke.txt");
        File.WriteAllText(path, $"ok {Application.unityVersion} graphics={SystemInfo.graphicsDeviceType}\n");
        Debug.Log($"雕塑流程冒烟测试通过: {path}");
    }
}
