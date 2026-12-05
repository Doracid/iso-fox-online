# Sync Relay SDK
### 相关接口
------------------
    RelayRoom 是描述房间信息的类

    namespace Unity.Sync.Relay.Model
    {
        public class RelayRoom
        {
            public string Name;

            public string NameSpace;

            public string ID;

            public ulong MasterClientID;

            public Dictionary<uint, RelayPlayer> Players;

            public LobbyRoomStatus Status;

            public string IP;

            public ushort Port;

            public string JoinCode;

            public Dictionary<string, string> CustomProperties;

            public string RoomCode;

            public LobbyRoomVisibility Visibility;
        }
    }

------------------

    RelayPlayer 是描述玩家信息的类

    namespace Unity.Sync.Relay.Model
    {
        public class RelayPlayer
        {
            public string ID;

            public string Name;

            public uint TransportId;

            public Dictionary<string, string> Properties;
        }
    }

------------------

    Lobby 是 Sync Relay 为客户端提供的异步创建房间/异步查询房间列表/异步查询房间信息的类

    namespace Unity.Sync.Relay.Lobby
    {
        public class CreateRoomRequest;
        public class CreateRoomResponse;

        public class CreateOrJoinRoomRequest;
        public class CreateOrJoinRoomResponse;

        public class ListRoomRequest;
        public class ListRoomResponse;

        public class QueryRoomResponse;
        public class ChangeRoomStatusResponse;

        public class LobbyService
        {
            // 异步创建房间
            public static IEnumerator AsyncCreateRoom(CreateRoomRequest req, Action<CreateRoomResponse> callback);
            // 异步创建或加入房间（同一个 RoomUUID 幂等：房间不存在则创建，已存在则加入）
            public static IEnumerator AsyncCreateOrJoinRoom(CreateOrJoinRoomRequest req, Action<CreateOrJoinRoomResponse> callback);
            // 异步查询房间列表
            public static IEnumerator AsyncListRoom(ListRoomRequest request, Action<ListRoomResponse> callback);
            // 异步查询房间信息
            public static IEnumerator AsyncQueryRoom(String roomId, Action<QueryRoomResponse> callback);
            // 改变房间状态，仅支持在Ready和Running之间切换
            public static IEnumerator ChangeRoomStatus(String roomUuid, LobbyRoomStatus status, Action<ChangeRoomStatusResponse> callback);
            // 快速加入房间
            public static IEnumerator QuickJoinRoom(QuickJoinRequest request, Action<QuickJoinResponse> callback);
            // 异步查询房间信息，满足房间处于可加入状态时返回结果
            // 可加入状态是指，Host 获取到的房间状态为已分配，或者 Client 获取到的房间状态为已就绪
            // 回调函数里的 bool 参数表示当前客户端是否为 Host
            // 目前主要用于和 Matchmaking 服务对接，playerId 需要和 Matchmaking 服务里创建 ticket 所用的 playerId 一致， roomId 可以从匹配成功的 ticket 里获取
            // timeout 表示轮询过程的最长持续时间，默认20s
            public static IEnumerator AsyncQueryRoomUntilReady(String playerId, String roomId, Action<bool, QueryRoomResponse> callback, int timeout = 20);
            // 根据 RoomCode 异步查询房间信息
            public static IEnumerator AsyncQueryRoomByRoomCode(String roomCode, Action<QueryRoomResponse> callback)
        }
    }

------------------

    RelayCallbacks 是 Sync Relay 提供的用户可自定义的回调类

    namespace Unity.Sync.Relay
    {
        // 目前支持的回调函数类型
        public enum RelayCallback
        {
            ConnectToRelayServer = 0,
            MasterClientMigrate,
            PlayerInfoUpdate,
            RoomInfoUpdate,
            PlayerKicked,
            PlayerEnterRoom,
            PlayerLeaveRoom,
            SetHeartbeat
        }

        public class RelayCallbacks
        {
            // 目前支持的回调函数接口定义

            // uint code, 表示连接的结果，可参考RelayCode
            // RelayRoom room, 连接成功返回当前房间信息，失败返回null
            public Action<uint, RelayRoom> OnConnectToRelayServerCallback;

            // uint newMasterClientID, 新的MasterClient的TransportId
            // 在MasterClient在退出房间或掉线时会触发，(对于Netcode，如果未勾选DisableDisconnectRemoteClient，则仅会在被动掉线时触发）
            // 注册该回调函数后，如果MasterClient离开，当前玩家不会断开连接，后续流程会由OnMasterClientMigrateCallback处理
            public Action<uint> OnMasterClientMigrateCallback;

            // RelayPlayer player, 表示更新的玩家信息
            public Action<RelayPlayer> OnPlayerInfoUpdateCallback;

            // RelayRoom room, 表示更新后的房间信息
            public Action<RelayRoom> OnRoomInfoUpdateCallback;

            // uint code, 表示玩家被踢掉的原因，可参考RelayCode
            // string reason, 表示玩家被踢掉的原因
            public Action<uint, string> OnPlayerKickedCallback;

            // RelayPlayer player, 表示加入房间的玩家信息
            public Action<RelayPlayer> OnPlayerEnterRoom;
        
            // RelayPlayer player, 表示离开房间的玩家信息
            public Action<RelayPlayer> OnPlayerLeaveRoom;
        
            // 当客户端到Relay Server的心跳超时时会触发
            public Action OnHeartbeatTimeout;

            // 调用SetHeartbeat完成后触发
            // uint code, 表示设置的结果，可参考RelayCode
            // uint timeout, 心跳超时时间，单位为s
            public Action<uint, uint> OnSetHeartbeat;

            // 注册回调函数，重复调用会覆盖之前的记录（确保回调函数的类型和定义保持一致）
            public void RegisterConnectToRelayServer(Action<uint, RelayRoom> callback);
            
            public void RegisterMasterClientMigrate(Action<uint> callback);

            public void RegisterPlayerInfoUpdate(Action<RelayPlayer> callback);

            public void RegisterRoomInfoUpdate(Action<RelayRoom> callback);

            public void RegisterPlayerKicked(Action<uint, string> callback);

            public void RegisterPlayerEnterRoom(Action<RelayPlayer> callback);

            public void RegisterPlayerLeaveRoom(Action<RelayPlayer> callback);

            public void RegisterHeartbeatTimout(Action callback);

            public void RegisterSetHeartbeat(Action<uint, uint> callback);

            // Host（Server 侧）与 Relay Server 的连接断开时触发。
            // 触发原因包括：房间空闲超时被关闭、Host 掉线后房间被关闭、
            // 被服务端踢出、心跳超时等 —— 这些都是服务端主动断开，游戏侧无感知。
            // 触发后 Relay Server 不再转发任何消息，Host 应据此停止联机，
            // 例如 Mirror 调用 NetworkManager.StopHost()/StopServer()、
            // NGO 调用 NetworkManager.Shutdown()。SDK 本身不会自动停止网络框架。
            public void RegisterHostDisconnected(Action<string> callback);

            // 删除回调函数
            public void Remove(RelayCallback code);
        }
    }

------------------
### Netcode 相关接口

    RelayTransportNetcode 是 Sync Relay 提供的实现Netcode Transport的类

    namespace Unity.Sync.Relay.Transport.Netcode
    {
        public class RelayTransportNetcode : NetworkTransport
        {
            // 默认为false
            // 设为true将会禁用掉Netcode里NetworkTransport的DisconnectRemoteClient()方法
            public bool DisableDisconnectRemoteClient = false;

            // 设置房间信息
            public void SetRoomData(CreateRoomResponse resp);
            public void SetRoomData(QueryRoomResponse resp);

            // 设置私有房间的Join Code
            public void SetJoinCode(string joinCode);

            // 设置玩家信息
            public void SetPlayerData(string Id, string Name);
            public void SetPlayerData(string Id, string Name, Dictionary<string, string> Properties);

            // 设置回调函数
            public void SetCallbacks(RelayCallbacks callbacks);

            // 获取房间/玩家的信息
            public RelayRoom GetRoomInfo();
            public RelayPlayer GetPlayerInfo(uint transportId);
            public RelayPlayer GetCurrentPlayer();

            // 更新玩家信息/房间属性
            // 玩家信息是根据 TransportId 更新 Name/Properties ( ID和TransportId不支持更新 )
            // 房间属性为【全量更新】：传入的 dictionary 会整体替换服务端现有的
            // CustomProperties，未包含的 key 会被移除。若只想改部分属性，请先取
            // 当前值（GetRoomInfo().Properties）合并后再传入。
            public void UpdatePlayerInfo(RelayPlayer player);
            public void UpdateRoomCustomProperties(Dictionary<string, string> properties);
            
            // 踢掉玩家
            // reason可不填，默认为空
            public void KickPlayer(uint transportId, string reason);

            // 获取客户端到Relay Server的往返时延
            public ulong GetRelayServerRtt();

            // 获取所有玩家到Relay Server的往返时延（在1.0.32版本新增）
            public Dictionary<uint, ulong> GetAllPlayerRtts();
        }
    }

### Netcode 集成示例
    using System;
    using System.Collections.Generic;
    using UnityEngine;
    using Unity.Netcode;
    using Unity.Netcode.Transports.UTP;
    using Unity.Sync.Relay;
    using Unity.Sync.Relay.Lobby;
    using Unity.Sync.Relay.Model;
    using Unity.Sync.Relay.Transport.Netcode;

    public class Demo : MonoBehaviour
    {

        private string playerName;
        private string playerUuid;

        // Start()会在第一帧Update()之前被调用
        private void Start()
        {
            // 需要在创建或加入房间之前，设置好玩家信息 
            // playerUuid是Unique ID，用于表明用户的身份
            // playerName是用户名
            playerUuid = Guid.NewGuid().ToString();
            playerName = "Player-" + playerUuid;
            NetworkManager.Singleton.GetComponent<RelayTransportNetcode>().SetPlayerData(playerUuid, playerName);

            // 需要在创建或加入房间之前，配置好回调函数
            var callbacks = new RelayCallbacks();
            callbacks.RegisterConnectToRelayServer(OnConnectToRelayServer);
            NetworkManager.Singleton.GetComponent<RelayTransportNetcode>().SetCallbacks(callbacks);
        }

        public void OnConnectToRelayServer(uint code, RelayRoom room)
        {
            Debug.Log("OnConnectToRelayServer Called");
            if (code == (uint)RelayCode.OK)
            {
                Debug.LogFormat("Connect To Relay Server Succeed. ( Room : {0} )", room.Name);
            }
            else
            {
                Debug.LogFormat("Connect To Relay Server Failed with Code {0}.", code);
            }
        }

        // 以Server身份加入游戏
        public void OnStartServerButton()
        {
            // 异步创建房间
            StartCoroutine(LobbyService.AsyncCreateRoom(new CreateRoomRequest()
            {
                Name = "Demo",
                MaxPlayers = 4, // 选填项，默认值为0，表示不设上限
                OwnerId = PlayerUuid
            },( resp) =>
            {
                if ( resp.Code == (uint)RelayCode.OK )
                {
                    Debug.Log("Create Room succeed.");
                    if (resp.Status == LobbyRoomStatus.ServerAllocated)
                    {
                        // 需要在连接到Relay服务器之前，设置好房间信息
                        NetworkManager.Singleton.GetComponent<RelayTransportNetcode>().SetRoomData(resp);
                        // 如果是Private类型的房间，需要开发者自行获取JoinCode，并调用以下方法设置好
                        // NetworkManager.Singleton.GetComponent<RelayTransportNetcode>().SetJoinCode(JoinCode);
                        StartServer();
                    }
                    else
                    {
                        Debug.Log("Room Status Exception : " + resp.Status.ToString());
                    }
                }
                else
                {
                    Debug.Log("Create Room Fail By Lobby Service");
                }
            }));
        }

        private void StartServer()
        {
            NetworkManager.Singleton.StartServer();
        }

        // 以Host身份加入游戏
        public void OnStartHostButton()
        {
            // 异步创建房间
            StartCoroutine(LobbyService.AsyncCreateRoom(new CreateRoomRequest()
            {
                Name = "Demo",
                MaxPlayers = 4, // 选填项，默认值为0，表示不设上限
                OwnerId = PlayerUuid, // 必填项
                Visibility = LobbyRoomVisibility.Public, // 选填项，默认值为Public，如果选择Private，则必须带上JoinCode
                // JoinCode = "U", // 选填项，仅在Visibility值为Private时带上
            }, ( resp) =>
            {
                if (resp.Code == (uint)RelayCode.OK)
                {
                    Debug.Log("Create Room succeed.");
                    if (resp.Status == LobbyRoomStatus.ServerAllocated)
                    {
                        // 需要在连接到Relay服务器之前，设置好房间信息
                        NetworkManager.Singleton.GetComponent<RelayTransportNetcode>().SetRoomData(resp);
                        // 如果是Private类型的房间，需要开发者自行获取JoinCode，并调用以下方法设置好
                        // NetworkManager.Singleton.GetComponent<RelayTransportNetcode>().SetJoinCode(JoinCode);
                        StartHost();
                    }
                    else
                    {
                        Debug.Log("Room Status Exception : " + resp.Status.ToString());
                    }
                }
                else
                {
                    Debug.Log("Create Room Fail By Lobby Service");
                }
            }));
        }

        private void StartHost()
        {
            NetworkManager.Singleton.StartHost();
        }

        // 以Client身份加入游戏
        public void OnStartClientButton()
        {
            // 异步查询房间列表
            StartCoroutine(LobbyService.AsyncListRoom(new ListRoomRequest()
            {
                // Namespace = "Unity", // 选填项，可用于列出指定Namespace的房间
                Start = 0,
                Count = 10,
                // Name = "U", // 选填项，可用于房间名的模糊搜索
                Statuses = new List<LobbyRoomStatus>() { LobbyRoomStatus.Ready, LobbyRoomStatus.Running } // 选填项，不填会默认返回Ready状态的房间
            }, ( resp) =>
            {
                if (resp.Code == (uint)RelayCode.OK)
                {
                    Debug.Log("List Room succeed.");
                    if (resp.Items.Count > 0)
                    {
                        foreach (var item in resp.Items)
                        {
                            if (item.Status == LobbyRoomStatus.Ready)
                            {
                                // 异步查询房间信息
                                StartCoroutine(LobbyService.AsyncQueryRoom(item.RoomUuid,
                                    ( _resp) =>
                                    {
                                        if (_resp.Code == (uint)RelayCode.OK)
                                        {
                                            // 需要在连接到Relay服务器之前，设置好房间信息
                                            NetworkManager.Singleton.GetComponent<RelayTransportNetcode>()
                                                .SetRoomData(_resp);
                                            // 如果是Private类型的房间，需要开发者自行获取JoinCode，并调用以下方法设置好
                                            // NetworkManager.Singleton.GetComponent<RelayTransportNetcode>().SetJoinCode(JoinCode);

                                            StartClient();
                                        }
                                        else
                                        {
                                            Debug.Log("Query Room Fail By Lobby Service");
                                        }
                                    }));
                                break;
                            }
                        }
                    }
                }
                else
                {
                    Debug.Log("List Room Fail By Lobby Service");
                }
            }));
        }

        private void StartClient()
        {
            NetworkManager.Singleton.StartClient();
        }

        public void QuickJoin()
        {
            StartCoroutine(LobbyService.QuickJoinRoom(new QuickJoinRequest()
            {
            },( resp) =>
            {
                if ( resp.Code == (uint)RelayCode.OK )
                {
                    if (resp.Status == LobbyRoomStatus.Ready)
                    {
                        NetworkManager.Singleton.GetComponent<RelayTransportNetcode>().SetRoomData(resp);
                        StartClient();
                    }
                    else
                    {
                        Debug.Log("Room Status Exception : " + resp.Status.ToString());
                    }
                }
                else
                {
                    Debug.LogFormat("Quick Join Fail For {0} - {1}\n", resp.Code, resp.ErrorMessage);
                }
            }));
        }

        // 创建或加入房间：房主与客户端调用同一份代码
        // 房间 UUID 由房主生成并作为房间码分发，各端保持一致
        public void CreateOrJoin(string roomUuid)
        {
            StartCoroutine(LobbyService.AsyncCreateOrJoinRoom(new CreateOrJoinRoomRequest()
            {
                // 必填项，所有客户端保持一致。
                // 必须是 UUID v7，否则 Check() 直接返回 InvalidRoomUuidVersion。
                // 注意 Guid.NewGuid() 生成的是 v4，会被拒绝；用 RoomUuidV7 生成。
                RoomUUID = roomUuid,
                OwnerId = PlayerUuid, // 必填项，房间由本次请求创建时成为房主
                Name = "Demo", // 选填项，房间已存在时不会覆盖已有名称
                MaxPlayers = 4, // 选填项，默认值为0，表示不设上限
                Visibility = LobbyRoomVisibility.Public, // 选填项，默认Public；Private 时必须带 JoinCode
                // JoinCode = "U",
            }, (resp) =>
            {
                if (resp.Code != (uint)RelayCode.OK)
                {
                    Debug.LogFormat("Create Or Join Room Fail For {0} - {1}", resp.Code, resp.ErrorMessage);
                    return;
                }

                // 回到可连接状态后，先设置房间信息再启动网络框架
                var transport = NetworkManager.Singleton.GetComponent<RelayTransportNetcode>();
                transport.SetRoomData(resp);

                // 通过 OwnerId 判断本次是「建房」还是「入房」
                if (resp.IsOwner(PlayerUuid))
                {
                    Debug.Log("Room created, start as Host.");
                    StartHost();
                }
                else
                {
                    Debug.Log("Room exists, start as Client.");
                    StartClient();
                }
            }));
        }

        // 房主侧：生成一个 UUID v7 作为房间码，分发给其他玩家
        // 同一局游戏必须复用同一个 UUID，否则每次调用都会建出新房间
        public string GenerateRoomUuid()
        {
            // 推荐：直接用 SDK 提供的生成器。
            // 它在运行时检测环境：支持官方的 Guid.CreateVersion7()（.NET 9+）就优先用官方的，
            // 否则用 SDK 内置实现兜底 —— 两者产出的都是符合 RFC 9562 的 v7，可放心混用。
            string uuid = RoomUuidV7.NewUuid();
            Debug.Log("Room UUID (v7): " + uuid);
            return uuid;
        }

        // 如果你的环境已确认支持官方的 Guid.CreateVersion7()（例如把该逻辑放到 .NET 9+
        // 的服务端处理，而不在 Unity 客户端里生成），也可以优先用官方 API，
        // 只需保证最终传给 RoomUUID 的字符串是合法的 v7：
        //
        //     string uuid = Guid.CreateVersion7().ToString();
        //
        // 注意：Unity 的 Mono / IL2CPP 运行时截至 Unity 6 仍未提供该 API，
        // 在 Unity 工程里直接写 Guid.CreateVersion7() 会编译报错 CS0117。
        // 可用 RoomUuidV7.IsOfficialApiAvailable 判断当前环境实际走的是哪条路径。

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.P))
            {
                Debug.Log("Update Player Info");
                var p = NetworkManager.Singleton.GetComponent<RelayTransportNetcode>().GetCurrentPlayer();
                p.Properties.Add("logo", "unity");
                // 更新玩家信息
                NetworkManager.Singleton.GetComponent<RelayTransportNetcode>().UpdatePlayerInfo(p);
            }

            if (Input.GetKeyDown(KeyCode.R))
            {
                Debug.Log("Update Room Custom Properties");
                var p = new Dictionary<string, string>();
                p.Add("logo", "unity");
                // 更新房间属性
                NetworkManager.Singleton.GetComponent<RelayTransportNetcode>().UpdateRoomCustomProperties(p);
            }
        }
    }

--------------
### Mirror 相关接口

    RelayTransportMirror 是 Sync Relay 提供的实现Mirror Transport的类

    namespace Unity.Sync.Relay.Transport.Mirror
    {
        public class RelayTransportMirror : Transport
        {
            // 设置房间信息
            public void SetRoomData(CreateRoomResponse resp);
            public void SetRoomData(QueryRoomResponse resp);

            // 设置私有房间的Join Code
            public void SetJoinCode(string joinCode);

            // 设置玩家信息
            public void SetPlayerData(string Id, string Name);
            public void SetPlayerData(string Id, string Name, Dictionary<string, string> Properties);

            // 设置回调函数
            public void SetCallbacks(RelayCallbacks callbacks);

            // 获取房间/玩家的信息
            public RelayRoom GetRoomInfo();
            public RelayPlayer GetPlayerInfo(uint transportId);
            public RelayPlayer GetCurrentPlayer();

            // 更新玩家信息/房间属性
            // 玩家信息是根据 TransportId 更新 Name/Properties ( ID和TransportId不支持更新 )
            // 房间属性为【全量更新】：传入的 dictionary 会整体替换服务端现有的
            // CustomProperties，未包含的 key 会被移除。若只想改部分属性，请先取
            // 当前值（GetRoomInfo().Properties）合并后再传入。
            public void UpdatePlayerInfo(RelayPlayer player);
            public void UpdateRoomCustomProperties(Dictionary<string, string> properties);
            
            // 踢掉玩家
            // reason可不填，默认为空
            public void KickPlayer(uint transportId， string reason);

            // 设置Relay Server的心跳超时时间，单位s，范围为5 - 600
            // 如果不传入callback，可以通过RegisterSetHeartbeat注册回调函数接收结果
            public void SetHeartbeat(uint seconds, Action<uint> callback);
            public void SetHeartbeat(uint seconds);

            // 暂停/重启传输层协议的心跳
            // 如果有需要临时延长心跳超时时间，先调用SetHeartbeat()，再调用Pause()
            public void Pause();
            public void UnPause();

            // 获取Relay Server的默认心跳超时时间，单位s
            public uint GetDefaultHeartbeat();

            // 获取所有玩家到Relay Server的往返时延（在1.0.32版本新增）
            public Dictionary<uint, ulong> GetAllPlayerRtts();
        }
    }

### Mirror 集成示例
    using System;
    using Mirror;
    using Unity.Sync.Relay;
    using Unity.Sync.Relay.Lobby;
    using Unity.Sync.Relay.Model;
    using UnityEngine;
    
    namespace Unity.Sync.Relay
    {
        public class RelayNetworkManagerHUD : MonoBehaviour
        {
            NetworkManager manager;
    
            private string playerName;
            private string playerUuid;
    
            void Awake()
            {
                manager = GetComponent<NetworkManager>();
            }
    
            private void Start()
            {
                // 需要在创建或加入房间之前，设置好玩家信息
                // playerUuid是Unique ID，用于表明用户的身份
                // playerName是用户名
                playerUuid = Guid.NewGuid().ToString();
                playerName = "Player-" + playerUuid;
                manager.GetComponent<RelayTransportMirror>().SetPlayerData(playerUuid, playerName);
            }
    
            // 以Server身份加入游戏
            private void StartServer()
            {
                // 异步创建房间
                StartCoroutine(LobbyService.AsyncCreateRoom(new CreateRoomRequest()
                {
                    Name = "Demo",
                    Namespace = "Unity",
                    MaxPlayers = 4, // 选填项，默认值为0，表示不设上限
                    OwnerId = playerUuid,
                },(resp) =>
                {
                    if ( resp.Code == (uint)RelayCode.OK )
                    {
                        Debug.Log("Create Room succeed.");
                        if (resp.Status == LobbyRoomStatus.ServerAllocated)
                        {
                            // 需要在连接到Relay服务器之前，设置好房间信息
                            manager.GetComponent<RelayTransportMirror>().SetRoomData(resp);
                            // 如果是Private类型的房间，需要开发者自行获取JoinCode，并调用以下方法设置好
                            // manager.GetComponent<RelayTransportMirror>().SetJoinCode(JoinCode);
                            manager.StartServer();
                        }
                        else
                        {
                            Debug.Log("Room Status Exception : " + resp.Status.ToString());
                        }
                    }
                    else
                    {
                        Debug.Log("Create Room Fail By Lobby Service");
                    }
                }));
            }
    
            // 以Host身份加入游戏
            private void StartHost()
            {
                // 异步创建房间
                StartCoroutine(LobbyService.AsyncCreateRoom(new CreateRoomRequest()
                {
                    Name = "Demo",
                    Namespace = "Unity",
                    MaxPlayers = 4, // 选填项，默认值为0，表示不设上限
                    OwnerId = playerUuid, // 必填项
                    Visibility = LobbyRoomVisibility.Public, // 选填项，默认值为Public，如果选择Private，则必须带上JoinCode
                    // JoinCode = "U", // 选填项，仅在Visibility值为Private时带上
                },(resp) =>
                {
                    if ( resp.Code == (uint)RelayCode.OK )
                    {
                        Debug.Log("Create Room succeed.");
                        if (resp.Status == LobbyRoomStatus.ServerAllocated)
                        {
                            // 需要在连接到Relay服务器之前，设置好房间信息
                            manager.GetComponent<RelayTransportMirror>().SetRoomData(resp);
                            // 如果是Private类型的房间，需要开发者自行获取JoinCode，并调用以下方法设置好
                            // manager.GetComponent<RelayTransportMirror>().SetJoinCode(JoinCode);
                            manager.StartHost();
                        }
                        else
                        {
                            Debug.Log("Room Status Exception : " + resp.Status.ToString());
                        }
                    }
                    else
                    {
                        Debug.Log("Create Room Fail By Lobby Service");
                    }
                }));
            }
    
            // 以Client身份加入游戏
            private void StartClient()
            {
                // 异步查询房间列表
                StartCoroutine(LobbyService.AsyncListRoom(new ListRoomRequest()
                {
                    Namespace = "Unity",
                    Start = 0,
                    Count = 10,
                    // Name = "U", // 选填项，可用于房间名的模糊搜索
                    Statuses = new List<LobbyRoomStatus>() { LobbyRoomStatus.Ready, LobbyRoomStatus.Running } // 选填项，不填会默认返回Ready状态的房间
                }, (resp) =>
                {
                    if (resp.Code == (uint)RelayCode.OK)
                    {
                        Debug.Log("List Room succeed.");
                        if (resp.Items.Count > 0)
                        {
                            foreach (var item in resp.Items)
                            {
                                if (item.Status == LobbyRoomStatus.Ready)
                                {
                                    // 异步查询房间信息
                                    StartCoroutine(LobbyService.AsyncQueryRoom(item.RoomUuid,
                                        ( _resp) =>
                                        {
                                            if (_resp.Code == (uint)RelayCode.OK)
                                            {
                                                // 需要在连接到Relay服务器之前，设置好房间信息
                                                manager.GetComponent<RelayTransportMirror>().SetRoomData(_resp);
                                                // 如果是Private类型的房间，需要开发者自行获取JoinCode，并调用以下方法设置好
                                                // manager.GetComponent<RelayTransportMirror>().SetJoinCode(JoinCode);
                                                manager.StartClient();
                                            }
                                            else
                                            {
                                                Debug.Log("Query Room Fail By Lobby Service");
                                            }
                                        }));
                                }
                            }
                        }
                    }
                    else
                    {
                        Debug.Log("List Room Fail By Lobby Service");
                    }
                }));
            }

            private void QuickJoin()
            {
                StartCoroutine(LobbyService.QuickJoinRoom(new QuickJoinRequest()
                {
                },( resp) =>
                {
                    if ( resp.Code == (uint)RelayCode.OK )
                    {
                        if (resp.Status == LobbyRoomStatus.Ready)
                        {
                            manager.GetComponent<RelayTransportMirror>().SetRoomData(_resp);
                            manager.StartClient();
                        }
                        else
                        {
                            Debug.Log("Room Status Exception : " + resp.Status.ToString());
                        }
                    }
                    else
                    {
                        Debug.LogFormat("Quick Join Fail For {0} - {1}\n", resp.Code, resp.ErrorMessage);
                    }
                }));
            }
        }
    }

------------------
### FishNet 相关接口

    RelayTransportFishNet 是 Sync Relay 提供的实现FishNet Transport的类
    * 目前仅支持 UTP 和 KCP 作为传输协议

    using FishNetTransport = FishNet.Transporting.Transport;
    namespace Unity.Sync.Relay.Transport.FishNet
    {
        public class RelayTransportFishNet : FishNetTransport
        {
            // 设置是否以Host身份开启游戏，默认为False
            // 需要在调用FishNet的ServerManager.StartConnection()方法之前调用
            public void SetHost(bool host)

            // 设置房间信息
            public void SetRoomData(CreateRoomResponse resp);
            public void SetRoomData(QueryRoomResponse resp);

            // 设置私有房间的Join Code
            public void SetJoinCode(string joinCode);

            // 设置玩家信息
            public void SetPlayerData(string Id, string Name);
            public void SetPlayerData(string Id, string Name, Dictionary<string, string> Properties);

            // 设置回调函数
            public void SetCallbacks(RelayCallbacks callbacks);

            // 获取房间/玩家的信息
            public RelayRoom GetRoomInfo();
            public RelayPlayer GetPlayerInfo(uint transportId);
            public RelayPlayer GetCurrentPlayer();

            // 更新玩家信息/房间属性
            // 玩家信息是根据 TransportId 更新 Name/Properties ( ID和TransportId不支持更新 )
            // 房间属性为【全量更新】：传入的 dictionary 会整体替换服务端现有的
            // CustomProperties，未包含的 key 会被移除。若只想改部分属性，请先取
            // 当前值（GetRoomInfo().Properties）合并后再传入。
            public void UpdatePlayerInfo(RelayPlayer player);
            public void UpdateRoomCustomProperties(Dictionary<string, string> properties);
            
            // 踢掉玩家
            // reason可不填，默认为空
            public void KickPlayer(uint transportId, string reason);

            // 获取客户端到Relay Server的往返时延
            public ulong GetRelayServerRtt();

            // 获取所有玩家到Relay Server的往返时延（在1.0.32版本新增）
            public Dictionary<uint, ulong> GetAllPlayerRtts();
        }
    }

### FishNet 集成示例
    using System;
    using FishNet.Connection;
    using FishNet.Managing;
    using FishNet.Managing.Server;
    using FishNet.Transporting;
    using Unity.Sync.Relay;
    using Unity.Sync.Relay.Lobby;
    using Unity.Sync.Relay.Model;
    using Unity.Sync.Relay.Transport.FishNet;
    using UnityEngine;

    public class NetworkHudCanvases : MonoBehaviour
    {
        private NetworkManager _networkManager;

        private string playerName;
        private string playerUuid;
    
        private void Start()
        {
            _networkManager = FindObjectOfType<NetworkManager>();

            // playerUuid是Unique ID，用于表明用户的身份
            // playerName是用户名
            playerUuid = Guid.NewGuid().ToString();
            playerName = "Player-" + playerUuid;
            _networkManager.GetComponent<RelayTransportFishNet>().SetPlayerData(playerUuid, playerName);
        }
    
        public void StartHost()
        {
            if (_networkManager == null)
                return;
    
            StartCoroutine(LobbyService.AsyncCreateRoom(new CreateRoomRequest()
            {
                Name = "Demo",
                Namespace = "Unity",
                MaxPlayers = 20,
                OwnerId = playerUuid // 必填项
            }, (resp) =>
            {
                if (resp.Code == (uint)RelayCode.OK)
                {
                    Debug.Log("Create Room succeed.");
                    if (resp.Status == LobbyRoomStatus.ServerAllocated)
                    {
                        // 如果仅作为Server启动，不调用SetHost()
                        _networkManager.GetComponent<RelayTransportFishNet>().SetHost(true);
                        _networkManager.GetComponent<RelayTransportFishNet>().SetRoomData(resp);
                        // 如果是Private类型的房间，需要开发者自行获取JoinCode，并调用以下方法设置好
                        // _networkManager.GetComponent<RelayTransportFishNet>().SetJoinCode(JoinCode);
                        _networkManager.ServerManager.StartConnection();
                    }
                    else
                    {
                        Debug.Log("Room Status Exception : " + resp.Status.ToString());
                    }
                }
                else
                {
                    Debug.Log("Create Room Fail By Lobby Service");
                }
            }));
        }

        public void StartClient()
        {
            if (_networkManager == null)
                return;
    
            StartCoroutine(LobbyService.AsyncListRoom(new ListRoomRequest()
            {
                Namespace = "Unity",
                Start = 0,
                Count = 10,
                Statuses = new List<LobbyRoomStatus>() { LobbyRoomStatus.Ready, LobbyRoomStatus.Running } // 选填项，不填会默认返回Ready状态的房间
            }, ( resp) =>
            {
                if (resp.Code == (uint)RelayCode.OK)
                {
                    Debug.Log("List Room succeed.");
                    if (resp.Items.Count > 0)
                    {
                        foreach (var item in resp.Items)
                        {
                            if (item.Status == LobbyRoomStatus.Ready)
                            {
                                StartCoroutine(LobbyService.AsyncQueryRoom(item.RoomUuid,
                                    ( _resp) =>
                                    {
                                        if (_resp.Code == (uint)RelayCode.OK)
                                        {
                                            _networkManager.GetComponent<RelayTransportFishNet>()
                                                .SetRoomData(_resp);
                                            // 如果是Private类型的房间，需要开发者自行获取JoinCode，并调用以下方法设置好
                                            // _networkManager.GetComponent<RelayTransportFishNet>().SetJoinCode(JoinCode);
                                            _networkManager.ClientManager.StartConnection();
                                        }
                                        else
                                        {
                                            Debug.Log("Query Room Fail By Lobby Service");
                                        }
                                    }));
                            }
                        }
                    }
                }
                else
                {
                    Debug.Log("List Room Fail By Lobby Service");
                }
            }));
        }

        public void StartServer()
        {
            if (_networkManager == null)
                return;

            StartCoroutine(LobbyService.AsyncCreateRoom(new CreateRoomRequest()
            {
                Name = "Demo",
                Namespace = "Unity",
                MaxPlayers = 20,
                OwnerId = playerUuid // 必填项
            }, (resp) =>
            {
                if (resp.Code == (uint)RelayCode.OK)
                {
                    Debug.Log("Create Room succeed.");
                    if (resp.Status == LobbyRoomStatus.ServerAllocated)
                    {
                        _networkManager.GetComponent<RelayTransportFishNet>().SetRoomData(resp);
                        // 如果是Private类型的房间，需要开发者自行获取JoinCode，并调用以下方法设置好
                        // _networkManager.GetComponent<RelayTransportFishNet>().SetJoinCode(JoinCode);
                        _networkManager.ServerManager.StartConnection();
                    }
                    else
                    {
                        Debug.Log("Room Status Exception : " + resp.Status.ToString());
                    }
                }
                else
                {
                    Debug.Log("Create Room Fail By Lobby Service");
                }
            }));
        }

        public void QuickJoin()
        {
            StartCoroutine(LobbyService.QuickJoinRoom(new QuickJoinRequest()
            {
            },( resp) =>
            {
                if ( resp.Code == (uint)RelayCode.OK )
                {
                    if (resp.Status == LobbyRoomStatus.Ready)
                    {
                        _networkManager.GetComponent<RelayTransportFishNet>().SetRoomData(_resp);
                        _networkManager.ClientManager.StartConnection();
                    }
                    else
                    {
                        Debug.Log("Room Status Exception : " + resp.Status.ToString());
                    }
                }
                else
                {
                    Debug.LogFormat("Quick Join Fail For {0} - {1}\n", resp.Code, resp.ErrorMessage);
                }
            }));
        }
    }