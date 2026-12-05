using System;
using System.Linq;
using Unity.Netcode;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEditor.PackageManager.Requests;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public sealed class UosRoomSetup : EditorWindow
{
    private const string LauncherUrl = "https://cnb.cool/unity/uos/UOSLauncher.git";
    private const string RelayTypeName = "Unity.Sync.Relay.Transport.Netcode.RelayTransportNetcode";
    private const string RelayDefine = "ISO_FOX_UOS_RELAY";

    [SerializeField] private string profileId = string.Empty;
    private AddRequest launcherInstall;
    private string notice;
    private MessageType noticeType = MessageType.Info;

    [MenuItem("等距联机/配置 UOS 房间码")]
    private static void Open() => GetWindow<UosRoomSetup>(false, "配置 UOS 房间码");

    private void OnGUI()
    {
        EditorGUILayout.LabelField("UOS Sync Relay", EditorStyles.boldLabel);
        EditorGUILayout.HelpBox("在 UOS Launcher 中关联你的应用，开启 Sync Relay，再点击 Install SDK。", MessageType.Info);

        using (new EditorGUI.DisabledScope(launcherInstall != null))
        {
            if (GUILayout.Button("安装 UOS Launcher"))
                launcherInstall = Client.Add(LauncherUrl);
        }
        if (GUILayout.Button("打开 UOS Launcher") && !EditorApplication.ExecuteMenuItem("UOS/Open Launcher"))
            ShowNotice("请先安装 Launcher，然后使用 Unity 菜单 UOS → Open Launcher。", MessageType.Warning);
        if (GUILayout.Button("打开 UOS 控制台"))
            Application.OpenURL("https://uos.unity.cn/");

        EditorGUILayout.Space();
        Type relayType = TypeCache.GetTypesDerivedFrom<NetworkTransport>()
            .FirstOrDefault(type => type.FullName == RelayTypeName);
        if (relayType == null)
            EditorGUILayout.HelpBox("等待 Sync Relay SDK 安装。安装后，这里会自动识别 RelayTransportNetcode。", MessageType.Info);
        EditorGUILayout.LabelField("控制台 → Sync Relay → 配置 → 房间配置 ID");
        profileId = EditorGUILayout.TextField(profileId);
        bool validProfile = Guid.TryParse(profileId, out Guid id) && id != Guid.Empty;
        using (new EditorGUI.DisabledScope(relayType == null || !validProfile || EditorApplication.isPlayingOrWillChangePlaymode))
        {
            if (GUILayout.Button("保存并启用房间码"))
                Configure(relayType, id);
        }
        if (!string.IsNullOrEmpty(notice))
            EditorGUILayout.HelpBox(notice, noticeType);
    }

    private void OnInspectorUpdate()
    {
        if (launcherInstall != null && launcherInstall.IsCompleted)
        {
            if (launcherInstall.Status == StatusCode.Success)
                ShowNotice("Launcher 已安装。可以打开它来关联 UOS 应用。", MessageType.Info);
            else
                ShowNotice("安装失败。请检查 Git 和网络，或通过 Package Manager 添加 Launcher。\n"
                    + launcherInstall.Error?.message, MessageType.Error);
            launcherInstall = null;
        }
        Repaint();
    }

    private void Configure(Type relayType, Guid id)
    {
        Scene scene = SceneManager.GetSceneByPath(WindowsOnlineBuild.ScenePath);
        if (!scene.isLoaded)
            scene = EditorSceneManager.OpenScene(WindowsOnlineBuild.ScenePath, OpenSceneMode.Additive);

        FoxRoom room = scene.GetRootGameObjects()
            .Select(root => root.GetComponentInChildren<FoxRoom>(true))
            .FirstOrDefault(candidate => candidate != null);
        if (room == null)
        {
            ShowNotice("Online 场景中找不到 Fox Room。", MessageType.Error);
            return;
        }

        Undo.IncrementCurrentGroup();
        int undoGroup = Undo.GetCurrentGroup();
        Undo.SetCurrentGroupName("Configure UOS room codes");
        var relay = room.GetComponent(relayType) ?? Undo.AddComponent(room.gameObject, relayType);
        var relayProperties = new SerializedObject(relay);
        SerializedProperty roomProfile = FindRoomProfile(relayProperties);
        if (roomProfile == null)
        {
            Undo.RevertAllDownToGroup(undoGroup);
            ShowNotice("SDK 的传输组件缺少 Room Profile UUID 字段。请在 Launcher 中更新 Sync Relay SDK 后重试。", MessageType.Error);
            return;
        }

        roomProfile.stringValue = id.ToString("D");
        relayProperties.ApplyModifiedProperties();
        var roomProperties = new SerializedObject(room);
        roomProperties.FindProperty("relayTransport").objectReferenceValue = relay;
        roomProperties.ApplyModifiedProperties();
        EditorSceneManager.MarkSceneDirty(scene);
        if (!EditorSceneManager.SaveScene(scene))
        {
            ShowNotice("保存 Online 场景失败。请检查文件权限并再试一次。", MessageType.Error);
            return;
        }
        Undo.CollapseUndoOperations(undoGroup);

        var target = UnityEditor.Build.NamedBuildTarget.Standalone;
        PlayerSettings.GetScriptingDefineSymbols(target, out string[] defines);
        if (!defines.Contains(RelayDefine))
            PlayerSettings.SetScriptingDefineSymbols(target, defines.Append(RelayDefine).ToArray());
        AssetDatabase.SaveAssets();
        ShowNotice("房间配置已保存。等待 Unity 编译，然后打开 Online 场景运行，或打包 Windows / macOS 联机版。", MessageType.Info);
    }

    private static SerializedProperty FindRoomProfile(SerializedObject relay)
    {
        SerializedProperty property = relay.GetIterator();
        bool enterChildren = true;
        while (property.Next(enterChildren))
        {
            enterChildren = false;
            if (property.propertyType != SerializedPropertyType.String)
                continue;

            string name = property.name.Replace("_", string.Empty);
            string label = property.displayName.Replace(" ", string.Empty);
            if (name.EndsWith("roomprofileuuid", StringComparison.OrdinalIgnoreCase)
                || label.Equals("roomprofileuuid", StringComparison.OrdinalIgnoreCase))
                return property.Copy();
        }
        return null;
    }

    private void ShowNotice(string message, MessageType type)
    {
        notice = message;
        noticeType = type;
    }
}
