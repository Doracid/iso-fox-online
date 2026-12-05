# 等距联机 · UOS 房间码 0.6.0

## 首次配置房间码

1. 完整解压工程。在 Unity Hub 添加包含 `Assets`、`Packages`、`ProjectSettings` 的 `IsoWhiteboxOnline` 目录，用 **Unity 6000.6.5f1** 打开。
2. 打开菜单 **等距联机 → 配置 UOS 房间码**，点击 **安装 UOS Launcher**。安装完成后点 **打开 UOS Launcher**。安装需要 Git。[UOS Launcher 官方教程](https://uos.unity.cn/docs/others/launcher.html)
3. 在 Launcher 里点 **Link App → By Unity project**，登录后选择组织及 **Iso Fox Online**，完成关联。若列表无法关联，在 [UOS 控制台](https://uos.unity.cn/) 查看对应应用，用 Launcher 的 **By App ID/Secret** 方式在本地完成绑定。
4. 在 Launcher 的 **Sync Relay** 一行点 **Enable**，再点 **Install SDK**。在 UOS 控制台的 **Sync Relay → 配置** 里选用或创建一项容纳 16 人的房间配置，复制 **房间配置 ID**。[UOS Sync Relay 官方教程](https://uos.unity.cn/docs/sync/relay-netcode.html)
5. 回到 **等距联机 → 配置 UOS 房间码**，粘贴房间配置 ID，点 **保存并启用房间码**。等 Unity 编译，然后打开 `Assets/Scenes/Online.unity` 运行。

## 创建和分享房间

1. 选择 **房间码 → 创建房间**。进入房间后在右上角点击 **复制**，把房间码发给好友。
2. 好友在同一版游戏里选择 **房间码**，粘贴房间码，点击 **加入房间**。房主需要保持游戏运行。游戏通过 UOS 房间码查找房间，使用 UOS 公共房间类型。
3. 在同一局域网也可选择 **IP 直连**。房主创建房间并分享地址，好友输入地址加入。

## 在房间里聊天

1. 进入房间后按一次 **Enter**。狐狸头顶的浅黄色像素输入框会立即出现闪动的竖光标，可以直接打字。
2. 同房玩家可看到你正在输入的文字，包括输入法显示的拼音预编辑串。再按 **Enter** 发送并关闭输入框。中文输入法正在选词时，先确认候选，再按 **Enter** 发送。按 **Esc** 可以取消本次输入。
3. 发送后消息留在头顶。再打开输入框时，旧消息会向上让位。越往上的气泡越透明，离开第五层时淡出。取消输入会让已有消息回到原来的层位。
4. 左键点击一个已发送的气泡，它会在你的画面上消失，上方的气泡平滑下移补位。气泡所属的狐狸开始移动后，已有气泡会在 18 秒内逐渐淡出，停下后仍会继续淡出。

聊天只跟随当前房间和角色。单条最多 96 个 UTF-16 代码单元，一般汉字和英文字母各占一个。

## 构建 Windows 版

配置完成后，在 Unity 菜单中选择 **等距联机 → 打包 Windows 64 位**，选一个空目录。将整个打包目录压缩发给好友。双方用同一版本，完整解压后运行 `IsoWhiteboxOnline.exe`。

## 构建并分享 macOS 版

在 Unity Hub 为当前编辑器安装 **macOS Build Support (Mono)**，然后选择 **等距联机 → 打包 macOS 通用版**。应用支持 Intel 和 Apple Silicon，最低系统版本为 macOS 12。

Windows 上构建后，将自动生成的 `IsoWhiteboxOnline.app.zip` 发给好友。这个 ZIP 会保留 macOS 启动所需的执行权限。好友在 Mac 上用 Finder 双击解压，再打开 `IsoWhiteboxOnline.app`。
