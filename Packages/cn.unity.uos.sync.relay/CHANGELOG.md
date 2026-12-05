# Sync Relay SDK CHANGELOG

All notable changes to for Sync Relay SDK will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/[1.0.0/) and this project adheres to [Semantic Versioning](https://semver.org/spec/v-0.0.html).

## [1.2.9] - 2026-11-16
### Added
- 新增 `LobbyService.AsyncCreateOrJoinRoom`，对应 `POST /api/rooms/:roomUuid/create-or-join`。同一个 `RoomUUID` 幂等：房间不存在则创建（请求方成为 `OwnerId`），已存在则直接加入。调用方不再需要「先查房、查不到再建房」的两段式判断，并发下也不会重复建房
  - `CreateOrJoinRoomResponse.IsOwner(playerId)` 用于判断本次是建房还是入房，据此决定 `StartHost` / `StartServer` 还是 `StartClient`
  - **`RoomUUID` 强制校验为 UUID v7**（RFC 9562）。格式不合法、版本不是 7、variant 不是 `8/9/a/b` 时，`CreateOrJoinRoomRequest.Check()` 返回 `InvalidRoomUuidVersion`(1008)，请求不会打到服务端。原因：v7 前 48 bit 是毫秒时间戳，天然按创建时间有序，服务端与运营侧依赖该时间语义排序
  - 注意 `.NET` / Unity 的 `Guid.NewGuid()` 是 **v4**（随机、无序），会被该校验拒绝
- 新增 `RoomUuidV7` 工具类（`Unity.Sync.Relay.Lobby`）：
  - `NewUuid()`：按当前时间生成 v7，同毫秒内严格单调递增；时钟回拨不会导致逆序
  - `NewUuidAt(DateTimeOffset)`：精确按指定时间生成，不受全局单调约束（用于回填历史数据/测试）
  - `IsValid(string)` / `IsValid(string, out string reason)`：校验格式、版本、variant，失败时给出具体原因
  - `TryGetTimestamp(string, out DateTimeOffset)`：从 v7 中解析出创建时间
  - 同一毫秒内 12 bit 计数器用尽（4096 个/毫秒）时不回绕，而是把时间戳推进 1ms 继续递增，避免出现同毫秒逆序
  - **官方实现优先**：运行时若检测到环境提供 `System.Guid.CreateVersion7()`（.NET 9+ 才有），`NewUuid()` / `NewUuidAt()` 会直接委托给它；否则使用自研实现兜底。可通过 `RoomUuidV7.IsOfficialApiAvailable` 查询当前走的是哪条路径
- `RelayCode` 新增 `MissingRoomUuid`(1007)、`InvalidRoomUuidVersion`(1008)、`LobbyCreateOrJoinRoomFailed`(9018)、`LobbyCreateOrJoinRoomFailedForPollingExhausted`(9019)，并补全状态码映射

## [1.2.8] - 2026-11-12
### Changed
- **Netcode 不可靠消息此前不生效**。现已支持
- `RelayTransportFishNet.GetMTU` 改为返回底层实际能力：不可靠通道取 `GetMaxPacketSize(Channel.Unreliable)`（UTP 下约 `130816`），**可靠通道维持 `1023` 不变**
  - 而可靠消息本身走 `ReliableSequencedPipelineStage` + 分段，不依赖 MTU 表达能力
  - 该改动属于「解除原本错误的限制」，而非新增能力。FishNet 常规不可靠流量（`NetworkTransform` 位置同步约 50~80 字节）本就不受影响；只有需要单包超过 1023 字节的不可靠消息时才会体现出差异

## [1.2.7] - 2026-11-06
### Added
- **Mirror + UTP 支持不可靠通道**。此前 `RelayTransportMirror` 的 `ClientSend` / `ServerSend` 忽略 `channelId`，一律按可靠通道发送，导致 Mirror 中标记为 `Channels.Unreliable` 的消息（如 `NetworkTransform` 的位置同步）实际走的是可靠链路，享受不到低延迟、不重传的特性。现按 `channelId` 分流：`Channels.Reliable` 走 `SentMessage`，其余（`Unreliable` 等）走 `UnreliableSentMessage`，与 `RelayTransportFishNet` 的判定方式保持一致
  - 升级后行为与原生 Mirror 一致：标记不可靠的消息不再保证送达，丢包即丢帧，由后续帧追赶
- `RelaySettings` 新增两个可配置项：
  - `UtpFragmentationCapacity`（默认 `128 * 1024`）：UTP 分片管线的单条消息容量，对使用 UTP 的三个框架均生效。其中只有 Mirror 通过 `GetMaxPacketSize` 将其作为单包上限对外暴露；FishNet 的单包上限仍取自身的 `m_unreliableMTU`（固定 `1023`），Netcode 不向上层暴露包大小接口
  - `UtpUnreliableNoFragmentSize`（默认 `1024`）：免分片阈值，不超过该值的不可靠消息走 `NullPipelineStage`，开销最小
- UTP 新增分片管线（pipeline 3，`FragmentationPipelineStage`）：不可靠消息超过 `UtpUnreliableNoFragmentSize` 时自动分片，实测可承载 100KB 单包

### Changed
- **【升级注意】Mirror 的 UTP 可靠通道单包上限由 1023 字节提升至 128KB**（`GetMaxPacketSize` 返回值由 `131072 - 256 = 130816`）。
  - 该值受 `UtpFragmentationCapacity` 控制，**必须在连接前赋值**：容量在 `RelayUtpLayer.Connect()` 中固化为分片管线参数，`NetworkDriver.Create` 之后无法再改。建连后再赋值不会生效
  - 注意 `GetMaxPacketSize` 是**载荷上限**，Mirror 实际校验的是「载荷 + 批次头 + protobuf 开销」（实测约 33 字节），因此发「恰好等于上限」的消息仍会超出。可用单包约 `130783` 字节
- Mirror 的 UTP 不可靠通道单包上限由 `16320` 提升至 `130816`（随默认容量调整）
  - 以上两条仅影响 Mirror：`GetMaxPacketSize` 只被 `RelayTransportMirror` 调用。FishNet 的单包上限由自身的 `m_unreliableMTU`（固定 `1023`）控制，Netcode 不向上层暴露包大小接口，二者均不受影响
- 分片容量与免分片阈值改为**建连时固化**（`m_fragCapacity` / `m_noFragmentSize`），后续 `GetMaxPacketSize`、管线选择、失败日志均以固化值为准。此前运行期实时读 `RelaySettings`，若在连接后改配置会出现「Mirror 放行、底层 `EndSend` 返回 `-4(NetworkPacketOverflow)` 静默丢弃」的不一致
- 协议开销余量 `RelayProtocolOverheadReserve` 由 64 提升至 256，避免大包在边界上被误拦
- 补充单包上限相关注释（`RelayTransportMirror.GetMaxPacketSize`、`RelayKcpLayer.GetMaxPacketSize`），说明各传输的实际上限与校验时机，便于排查「消息被 Mirror 拦截」类问题
  - 各传输的 `GetMaxPacketSize` 返回值：

    | 传输 | 可靠通道 | 不可靠通道 |
    |---|---|---|
    | UTP | `130816` B（约 128KB，受 `UtpFragmentationCapacity` 控制） | `130816` B（同左） |
    | KCP | 约 `291KB`（KCP 的 FRG 分片） | **`1199` B**（不分片，受 MTU 限制） |

  - 该值为**载荷**上限。Mirror 校验的是「载荷 + 批次头 + protobuf 开销」（实测约 33 字节），实际可用值略小
  - 校验发生在 Mirror 的 `NetworkConnection.ValidatePacketSize`，早于传输层的 `ClientSend` / `ServerSend`，按消息**声明的 channel** 取上限。
  - KCP 无法提供真正的不可靠通道：`RelayKcpLayer.Send` 固定使用 `KcpChannel.Reliable`，服务端在无 UTP 不可靠管线时也会降级为可靠投递。若需要低延迟、不重传的不可靠消息，请使用 UTP

### Fixed
- 修复 UTP 不可靠大包被 Mirror 在框架层拦截的问题。此前 `GetMaxPacketSize` 对不可靠通道也返回 1023，超过该值的不可靠消息根本到不了 SDK，`FragmentationPipelineStage` 形同虚设

## [1.2.6] - 2026-10-26
### Added
- 新增 `RelayCallbacks.RegisterHostDisconnected`，Host（Server 侧）与 Relay Server 的连接断开时回调，参数为断开原因描述。常见触发：房间空闲超时被关闭、Host 掉线后房间被关闭、被服务端踢出、心跳超时。SDK 仅做通知，不会自动停止网络框架，由游戏决定如何处理（Mirror 的 `StopHost`/`StopServer`、NGO 的 `Shutdown`）
- `RelayError` 新增 `ServerCode` / `ServerMessage` / `ServerErrorType` 字段，Lobby 接口失败时携带服务端原始错误体，便于定位真实原因

### Changed
- **【升级注意】Lobby 错误码去重**：`LobbyQuickJoinRoomFailed`(9014)、`LobbyQueryRoomByRoomCodeFailed`(9015)、`LobbyQueryRoomByRoomNameFailed`(9016) 此前分别与 `LobbyChangeRoomStatusFailed` / `LobbyUpdateRoomFailed` 重名（同为 9010 / 9012），导致回调方无法区分是哪个接口失败，现各自分配唯一值。服务端原始错误码请通过 `RelayError.ServerCode` 获取。
  - 本次变更**仅新增公开成员、不删除也不改签名**，`LobbyService` 全部方法签名与三个 Transport 的公开成员、序列化字段均未变动，升级后无需改动代码即可编译运行。
  - 唯一需要留意的是：若游戏代码中**硬编码了错误码数值**（如 `resp.Code == 9010`），升级后该判断会失效，请改用 `RelayCode.LobbyQuickJoinRoomFailed` 等枚举成员。
- 新增 `LobbyCreateRoomFailedForPollingExhausted`(9017)，区分「建房请求本身失败」与「房间已创建但分配未完成」。**仅在服务端返回 `CREATED` 并轮询 5 次后仍未进入 `SERVER_ALLOCATED` 时触发**；正常情况下建房接口直接返回 `SERVER_ALLOCATED` 且已携带完整 `ServerInfo`，不会走到该分支，一般无需专门处理
  - 此前该场景会返回 `Code = OK` 但 `ServerInfo` 为空，调用方在后续连接时才会失败，且无法看出真实原因
- `UpdateRoomCustomProperties` 为全量覆盖语义（服务端整体替换 Properties），已在 README 中补充三处警告

### Fixed
- 修复入房被拒、被踢、房主离开等断连分支未清理 relay 会话的问题。此前这些分支只调用断开通知，既不发 `LeaveRoomRequest` 也不断开连接层，导致连接靠心跳长期存活：服务端 `eventLoop` 不退出、`MUNINN_EVENT_CLIENT_LEAVE` 不派发、`playerMap` 条目残留，房间无法回收，且该连接会被服务端迁移为房主，引发后续进房者的空引用错误（表现为“进房秒断”）。现在这些分支会补发退房请求并断开连接层
- 修复 Mirror 侧 `OnClientDisconnected` / `OnHostDisconnected` 异步回调丢失的问题。连接层的 `Disconnect()` 只是发起断开，真正触发 `OnTransportDisconnected` 需等 kcp2k 下一个 Tick；此前在 `Disconnect()` 前就把角色清空，导致回调到达时按角色分发的两个分支都进不去，通知丢失
- 修复 Mirror 侧 Host 与 Relay Server 断开时游戏无感知的问题。此前该分支为空，`NetworkServer` 仍认为自己在线
- 修复 Mirror 侧 `OnClientDataReceived` 未判空导致的空引用（`Transport.Shutdown` 反注册事件后触发）
- 修复 FishNet 侧 `OnHostDisconnected` 因角色被提前清空而丢失的问题。连接层回调是异步的（kcp2k 在后续 Tick 收尾），`StopConnection(bool)` 会抢先把角色置为 `UNKNOWN_ROLE`，若回调排在它之后，按角色分发的分支都进不去。现改为先取角色快照再分发
- 修复 FishNet 侧 `Shutdown()` 误发 `OnHostDisconnected` 的问题。`Shutdown()` 由 `OnDestroy()`（对象销毁）触发，属于"停止/销毁传输层"而非"与 Relay Server 断开"；此前它会调用 `OnTransportDisconnected()`，导致 Host 在编辑器停止或对象销毁时收到错误的断开通知，并与连接层回调叠加触发两次。现改为静默清理，不再通知
- 修复收到 `SyncRttEvent` 时按单一数组长度遍历可能越界的问题，改为取两者长度的最小值
- 修复 `SetHeartbeat` 在未连接时登记回调导致 `m_internalCallbacks` 持续增长的问题；同时改为先登记再发送，避免响应先于登记到达

## [1.2.5] - 2026-04-16
### Fixed
- `join_room`事件上报时添加`room_session_id`

## [1.2.4] - 2026-03-09
### Added
- 添加Insight模块

## [1.2.3] - 2025-09-28
### Fixed
- 修复心跳超时导致的断线重连问题

## [1.2.2] - 2025-09-11
### Fixed
- 修复部分命名空间引用 

## [1.2.1] - 2025-08-08
### Changed
- 重构 transport 层的代码
- Lobby 的 UpdateRoom 接口支持更新房间名称
- 通过 matchmaking 匹配加入的房间支持获取 MatchedPlayerIds 字段

## [1.2.0] - 2025-05-23
### Changed
- 添加fishnet对websocket的支持

## [1.1.9] - 2025-04-18
### Fixed
- 剥离kcp协议代码

## [1.1.8] - 2025-04-07
### Fixed
- 修复调用Lobby Api出错，返回值可能为空的问题

## [1.1.7] - 2025-03-31
### Changed
- 更新使用的KCP协议
- 支持同一回调注册多个函数，新增取消注册回调的接口

## [1.1.6] - 2025-02-20
### Changed
- 新增对微信小游戏UDP协议的支持

## [1.1.5] - 2024-10-31
### Fixed
- 修复 Mirror Transport 在调用 StopHost 时，可能重复关闭传输层的问题 

## [1.1.4] - 2024-10-29
### Fixed
- 修复示例项目导入问题

## [1.1.3] - 2024-10-12
### Changed
- 修改部分 Lobby API 相关的日志等级

## [1.1.2] - 2024-09-24
### Fixed
- 移除自带的Websocket package

## [1.1.1] - 2024-09-12
### Changed
- RelayTransportMirror，新增心跳超时配置项
- 修改部分与Lobby交互的字段

### Fixed
- 优化示例项目逻辑

## [1.1.0] - 2024-09-10
### Changed
- 增加 Sync Relay Netcode 示例项目
- 添加部分日志

## [1.0.38]
- 移除Inspector UI上可配置的Uos App相关信息
- 在Netcode框架下，保持UTP的断连超时时间和Relay的心跳超时时间一致

## [1.0.37]
- LobbyService新增AsyncQueryRoomByRoomName接口，支持根据房间名搜索房间信息（房间名若有重复，仅返回一个）

## [1.0.36]
- 统一 API Endpoints 地址

## [1.0.35]
- netcode transport断线重连功能支持KCP协议

## [1.0.34]
- netcode transport支持短期内的断线重连功能（UTP协议）Inspector页面上勾选Auto Reconnect）

## [1.0.33]
- 支持Unity Transport -0及以上版本
- LobbyService的UpdateRoom接口，支持更新MaxPlayers属性（新值不能低于当前在线玩家数）

## [1.0.32]
- 优化Rtt相关功能的实现
- 优化SDK对Unity Transport -0及以上版本Package的兼容性（暂不支持用-0或以上版本的UTP进行通信）

## [1.0.31]
- 优化Fishnet Transport在调用StopConnection时的状态重置逻辑
- 优化Netcode Transport在通过DisconnectRemoteClient方式断开玩家后的回调逻辑

## [1.0.30]
- RelayTransportNetcode新增配置DebugMode，用于决定是否显示调试相关信息
- RelayTransportNetcode新增配置UtpQueueCapacity，用于自定义UTP协议的收发队列长度

## [1.0.29]
- 添加一些Development模式的日志，会在Editor或Development Build下打印
- 更新Lobby域名

## [1.0.28]
- 新增通过RoomCode查询房间接口，LobbyService.AsyncQueryRoomByRoomCode
- 新增UpdateRoomEvent，用于维持本地房间的Status和Visibility属性和服务器一致

## [1.0.27]
- 新增更新房间属性接口 LobbyService.AsyncUpdateRoom，目前仅支持更新Visibility和JoinCode

## [1.0.26]
- 修复调用快速加入房间接口时，未屏蔽私人房间的问题

## [1.0.25]
- 查询房间接口的返回值 QueryRoomResponse，添加 PlayerCount 字段表示当前的房间人数

## [1.0.24]
- 新增查询房间（符合特定状态）接口，LobbyService.AsyncQueryRoomUntilReady，主要用于和Matchmaking对接，匹配成功后调用该接口加入房间

## [1.0.23]
- 删除 UNITY_UOS_COMMON 条件编译

## [1.0.22]
- 移除 Google.Protobuf.dll，使用 UOS Launcher 中的 Google.Protobuf.dll

## [1.0.21]
- LobbyService相关接口，返回值新增ErrorMessage字段，用于显示具体的报错信息
- 新增快速加入接口，LobbyService.QuickJoinRoom()

## [1.0.20]
- 新增 SetInitHeartbeatTimeout 接口，用于设置初次加入房间时的心跳超时阈值

## [1.0.19]
- 与 UOS Launcher 关联，UOS AppID 等信息一次填写，多处使用，简化 SDK 使用

## [1.0.18]
- 修复了Mirror Transport在WebGL下的兼容性

## [1.0.17]
- 更新API认证相关信息

## [1.0.16]
- 添加对 CreateRoomRequest 的 OwnerId 字段检测，此字段为必填项
- 完善SDK的版本标识
- Netcode Transport 在被动关闭时发出 LeaveRoomRequest
