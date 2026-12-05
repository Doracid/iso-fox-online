#if NETCODE_GAMEOBJECTS_1_3_1
using System;
using System.Collections;
using System.Collections.Generic;
using Google.Protobuf;
using UnityEngine;
using Unity.Sync.Relay.Lobby;
using Unity.Sync.Relay.Message;
using RaiseEventTarget = Unity.Sync.Relay.Message.RaiseEventTarget;
using RelayPlayer = Unity.Sync.Relay.Model.RelayPlayer;
using RelayRoom = Unity.Sync.Relay.Model.RelayRoom;
using Unity.Netcode;
using Unity.Sync.Relay.Model;
using Unity.UOS.Insight;
using NetworkTransport = Unity.Netcode.NetworkTransport;

namespace Unity.Sync.Relay.Transport.Netcode
{
    public enum SyncRelayTransportStatus
    {
        Init,
        Connecting,
        Connected,
        Reconnecting,
    }

    [AddComponentMenu("Netcode/Relay Transport (Netcode)")]
    public partial class RelayTransportNetcode : NetworkTransport
    {
        private ulong m_ServerTransportId;
        internal NetworkManager NetworkManager;
        private RelayLayer m_client;
        private RelayHeartbeatTimer m_relayHeartbeatTimer = new RelayHeartbeatTimer();
        private double m_timeout;
        private RelayRoom m_Room;
        private RelayPlayer m_Player;

        // private RttUpdater m_RttUpdater = new RttUpdater();
        private double m_RttUpdateInterval;
        private Dictionary<uint, ulong> m_playerRtts = new Dictionary<uint, ulong>();

        private RelayCallbacks m_callbacks;
        private Dictionary<string, object> m_internalCallbacks = new Dictionary<string, object>();

        public string RoomProfileUUID;
        public RelayTransportType m_transportType = RelayTransportType.UTP;

        [Tooltip("客户端到relay server的心跳超时值(秒)")]
        public float HeartbeatTimeout = 15;

        [Tooltip("勾选将会禁用掉Netcode里NetworkTransport的DisconnectRemoteClient()方法，有下述影响\n" +
                 "1.主机退出后不会踢掉其他玩家\n" +
                 "2.不能通过NetworkManager.DisconnectClient()踢掉其他玩家\n" +
                 "3.处理ConnectionApproval相关逻辑时，遇到ConnectionRequestMessage格式不合法/Approve没通过/Approve超时，不会踢掉发起的客户端")]
        public bool DisableDisconnectRemoteClient = false;

        [Tooltip("勾选后，会在 EDITOR 和 DEVELOPMENT_BUILD 模式下打印额外日志，用于判断客户端运行情况")]
        public bool DebugMode = false;

        [Tooltip("UTP协议的收发队列长度，默认为64，一般不建议更改")]
        public uint UtpQueueCapacity = 64;

        [Tooltip("（目前仅支持UTP和KCP协议）在由于网络波动导致连接断开时，是否主动尝试重新连接。（如果开启，会稍微延长服务端的超时检测）")]
        public bool AutoReconnect = false;

        [Tooltip("主动尝试重新连接的次数，尝试间隔为1s（仅对KCP生效，UTP协议默认为60s）")]
        public int MaxReconnectRetry = 10;

        private uint clientServerTimeoutDiff = 10;

        private int reconnectRetry = 0;

        public override ulong ServerClientId => m_ServerTransportId;

        private SyncRelayTransportStatus _status = SyncRelayTransportStatus.Init;

        // 记录由Netcode主动踢掉的玩家ID
        private Dictionary<ulong, bool> DisconnectedRemotePlayers = new Dictionary<ulong, bool>();

        private bool needReconnect = true;

        private Dictionary<uint, bool> _toBeReplacedPlayers = new Dictionary<uint, bool>();

        private void Awake()
        {
            RelaySettings.RoomProfileUUID = string.IsNullOrEmpty(RoomProfileUUID) ? "" : RoomProfileUUID;
            RelaySettings.TransportType = m_transportType;

            RelaySettings.DebugMode = DebugMode;
            RelaySettings.UtpQueueCapacity = (int)UtpQueueCapacity;

            if (m_transportType == RelayTransportType.UTP)
            {
                MaxReconnectRetry = 1;
            }

            if (m_transportType == RelayTransportType.Websocket ||
                m_transportType == RelayTransportType.WebSocketSecure)
            {
                AutoReconnect = false;
            }

            m_Room = new RelayRoom();
            m_Player = new RelayPlayer();
            m_callbacks = new RelayCallbacks();

            m_RttUpdateInterval = 2;
            m_timeout = HeartbeatTimeout;
            InsightSDK.Initialize();
            InsightSDK.OnApplicationQuitCallback += () =>
            {
                InsightSDK.SetAccount(m_Player?.ID);
                InsightHelper.LeaveRoom();
            };
        }

        public void SetRoomData(CreateRoomResponse resp)
        {
            m_Room.Set(resp);
        }

        public void SetRoomData(QueryRoomResponse resp)
        {
            m_Room.Set(resp);
        }

        public void SetRoomData(QuickJoinResponse resp)
        {
            m_Room.Set(resp);
        }

        public void SetRoomData(CreateOrJoinRoomResponse resp)
        {
            m_Room.Set(resp);
        }

        public void SetJoinCode(string joinCode)
        {
            m_Room.UpdateJoinCode(joinCode);
        }

        public void SetPlayerData(string Id, string Name)
        {
            m_Player.Set(Id, Name);
        }

        public void SetPlayerData(string Id, string Name, Dictionary<string, string> Properties)
        {
            m_Player.Set(Id, Name, Properties);
        }

        public void SetCallbacks(RelayCallbacks callbacks)
        {
            m_callbacks = callbacks;
        }

        public override void Send(ulong clientId, ArraySegment<byte> payload, NetworkDelivery networkDelivery)
        {
            // NGO 的 NetworkDelivery 有多种取值，只有 Unreliable 走不可靠通道，其余一律按可靠处理
            Channel channel = networkDelivery == NetworkDelivery.Unreliable
                ? Channel.Unreliable
                : Channel.Reliable;

            RelayEvent e;
            if (channel == Channel.Reliable)
            {
                e = new RelayEvent()
                {
                    SentMessage = new SentMessage()
                    {
                        RaiseEventTarget = RaiseEventTarget.ToPlayers,
                        ReceiverIds = { (uint)clientId },
                        Data = ByteString.CopyFrom(payload),
                    }
                };
            }
            else
            {
                // 服务端转发时按单个 ReceiverId 投递，语义上等同单播
                e = new RelayEvent()
                {
                    UnreliableSentMessage = new UnreliableSentMessage()
                    {
                        ReceiverId = (uint)clientId,
                        Data = ByteString.CopyFrom(payload),
                    }
                };
            }

            m_client.Send(e.ToByteArray(), channel);
        }

        private void Update()
        {
            if (Time.frameCount % 60 == 0)
            {
                RelayUtils.DebugModeLog("TRANSPORT ALIVE");
            }

            if (m_client == null)
            {
                return;
            }

            if (m_client.IsConnected())
            {
                if (m_relayHeartbeatTimer.IsTimeout())
                {
                    if (AutoReconnect && needReconnect && reconnectRetry < MaxReconnectRetry)
                    {
                        Debug.Log("[heartbeat timeout] Reconnecting...");
                        // m_relayHeartbeatTimer.Refresh();
                        reconnectRetry++;
                        InitTransportClient();
                    }
                    else
                    {
                        Debug.Log("usync client heartbeat timeout");
                        TriggerEvent(NetworkEvent.TransportFailure, m_Player.TransportId);
                        m_callbacks.OnHeartbeatTimeout?.Invoke();
                    }

                    return;
                }
                // m_RttUpdater.Refresh(NetworkManager.IsServer);
            }

            m_client?.Update();
        }

        public override NetworkEvent PollEvent(out ulong clientId, out ArraySegment<byte> payload,
            out float receiveTime)
        {
            clientId = 0;
            payload = new ArraySegment<byte>(new byte[2], 0, 2);
            receiveTime = Time.realtimeSinceStartup;
            return NetworkEvent.Nothing;
        }

        public override bool StartClient()
        {
            if (!CheckRequirement())
            {
                return false;
            }

            Debug.Log("[RelayTransportNetcode] Start Client");

            needReconnect = true;
            reconnectRetry = 0;
            _status = SyncRelayTransportStatus.Init;

            InitTransportClient();

            return true;
        }

        public override bool StartServer()
        {
            if (!CheckRequirement())
            {
                return false;
            }

            Debug.Log("[RelayTransportNetcode] Start Server");

            needReconnect = true;
            reconnectRetry = 0;
            _status = SyncRelayTransportStatus.Init;

            InitTransportClient();

            return true;
        }

        /// <summary>
        /// Disconnects a remote client from the server
        /// </summary>
        /// <param name="transportId">The client to disconnect</param>
        public override void DisconnectRemoteClient(ulong transportId)
        {
            if (!DisableDisconnectRemoteClient)
            {
                // Debug.Log($"disconnect remote client {transportId}");
                DisconnectedRemotePlayers[transportId] = true;
                KickPlayer((uint)transportId);
            }
        }

        /// <summary>
        /// Disconnects the local client from the remote
        /// </summary>
        public override void DisconnectLocalClient()
        {
            // Debug.Log("On DisconnectLocalClient");
            needReconnect = false;
            if (m_client == null || !m_client.IsConnected())
            {
                return;
            }

            RelayEvent e = new RelayEvent()
            {
                LeaveRoomRequest = new LeaveRoomRequest()
            };

            m_client.Send(e.ToByteArray());
            m_client.Disconnect();
            m_Room = new RelayRoom();
            // TriggerEvent(NetworkEvent.Disconnect, m_Player.TransportId);
        }

        // 清理 relay 会话：补发 LeaveRoomRequest 并断开连接层，用于已经用
        // TransportFailure 通知过 NGO 的失败分支（入房被拒 / host 被踢）。
        //
        // 为什么必须清理：只通知不清理时 relay 连接保持存活（双向心跳），
        // 服务端 GeneralMuninnServerClient.eventLoop 不退出就不会派发
        // MUNINN_EVENT_CLIENT_LEAVE，playerMap 条目残留。补发 leave 让服务端
        // 立即清理（日志 "receive a leave request"）；Disconnect 则保证即使
        // leave 丢失，服务端也能在读到 eof 或心跳超时后走同一条 leaveRoom 路径。
        //
        // 事件顺序：调用方先发 TransportFailure，随后连接层断开回调
        // OnDisconnectedTransport 会再发一个 Disconnect。两者语义都成立
        // （确实失败了、也确实断开了），NGO 能正常处理。
        //
        // 这里曾用一个标志位抑制后发的那次 Disconnect，但 kcp2k 的 Disconnect()
        // 是异步的（收尾在后续 Tick），标志在回调到达前就被复位，抑制从未生效；
        // 保留它反而会误导后人以为已经处理过重复通知，因此移除。
        private void TeardownRelaySessionAfterFailure()
        {
            if (m_client == null || !m_client.IsConnected())
            {
                return;
            }

            // DisconnectLocalClient 内部会置 needReconnect = false、
            // 补发 leave 并断开连接层，进而触发 OnDisconnectedTransport 回调
            DisconnectLocalClient();
        }

        public override ulong GetCurrentRtt(ulong clientId)
        {
            if (m_playerRtts.ContainsKey(m_Player.TransportId) && m_playerRtts.ContainsKey((uint)m_ServerTransportId))
            {
                return m_playerRtts[m_Player.TransportId] + m_playerRtts[(uint)m_ServerTransportId];
            }

            return 0;
        }

        public override void Shutdown()
        {
            Debug.Log("Shutdown Transport");
            DisconnectLocalClient();

            m_ServerTransportId = 0;
            m_Player.TransportId = 0;

            if (m_client != null)
            {
                m_client.Shutdown();
            }

            m_client = null;
        }

        public override void Initialize(NetworkManager networkManager = null)
        {
            NetworkManager = networkManager;
            m_ServerTransportId = 0;
            m_Player.TransportId = 0;
        }

        public bool CheckRequirement()
        {
            if (string.IsNullOrEmpty(RelaySettings.UosAppId))
            {
                Debug.LogError("uos app id can not be null. please set uos app id in Inspector of NetworkManager");
                return false;
            }

            if (string.IsNullOrEmpty(RelaySettings.UosAppSecret))
            {
                Debug.LogError(
                    "uos app secret can not be null. please set uos app secret in Inspector of NetworkManager");
                return false;
            }

            if (string.IsNullOrEmpty(m_Player.ID))
            {
                Debug.LogError("player id can not be null. please call RelayTransportNetcode.SetPlayerData() first");
                return false;
            }

            if (string.IsNullOrEmpty(m_Player.Name))
            {
                Debug.LogWarning("player name is null");
            }

            if (string.IsNullOrEmpty(m_Room.IP))
            {
                Debug.LogError("room ip can not be null. please call RelayTransportNetcode.SetRoomData() first");
                return false;
            }

            if (string.IsNullOrEmpty(m_Room.ID))
            {
                Debug.LogError("room id can not be null. please call RelayTransportNetcode.SetRoomData() first");
                return false;
            }

            return true;
        }

        public void OnConnectedTransport()
        {
            Debug.Log("On Connected Transport");
            try
            {
                m_relayHeartbeatTimer.Start(m_timeout);

                var timeout = m_timeout;
                if (AutoReconnect)
                {
                    timeout += clientServerTimeoutDiff;
                }

                RelayEvent e = new RelayEvent()
                {
                    JoinRoomRequest = new JoinRoomRequest()
                    {
                        RoomId = m_Room.ID,
                        UniqueId = m_Player.ID,
                        Name = m_Player.Name,
                        UosAppId = RelaySettings.UosAppId,
                        Properties = { m_Player.Properties },
                        JoinCode = String.IsNullOrEmpty(m_Room.JoinCode) ? "" : m_Room.JoinCode,
                        GameType = GameType.Netcode,
                        HeartbeatTimeout = Convert.ToUInt32(timeout)
                    }
                };

                m_client.Send(e.ToByteArray());

                InsightSDK.SetAccount(m_Player?.ID);
                InsightHelper.JoinRoom(m_Room?.ID,
                    ("room_name", m_Room?.Name),
                    ("room_namespace", m_Room?.NameSpace),
                    ("max_players", m_Room?.MaxPlayers),
                    ("room_visibility", m_Room?.Visibility.ToString()),
                    ("profile_id", RoomProfileUUID),
                    ("player_id", m_Player?.ID));
            }
            catch (Exception e)
            {
                Debug.LogError($"send join room request error {e.Message}");
            }
        }

        public void OnDisconnectedTransport()
        {
            InsightSDK.SetAccount(m_Player?.ID);
            InsightHelper.LeaveRoom();

            // Host（Server 侧）与 Relay Server 断开：额外通过 RelayCallbacks 通知游戏，
            // 便于游戏在 NGO 的 Disconnect 事件之外拿到明确语义（房间被关闭等）。
            // SDK 只通知，不自动 Shutdown NGO。
            if (NetworkManager != null && NetworkManager.IsServer)
            {
                // 措辞说明：本回调由连接层异步触发，到达时 m_Room 可能已被
                // Shutdown()/StopConnection 重置为空实例（ID 仍在，IP/Port 已是
                // 默认值）。此时若照常输出 "ip: , port: 0" 会误导排查方向，
                // 因此只在地址确实有效时才附带，否则只给房间号。
                string reason = string.IsNullOrEmpty(m_Room?.IP)
                    ? string.Format("relay server disconnected for host, room: {0}", m_Room?.ID)
                    : string.Format("relay server disconnected for host, room: {0}, ip: {1}, port: {2}",
                        m_Room.ID, m_Room.IP, m_Room.Port);
                Debug.LogWarning("[SyncRelay] " + reason);
                m_callbacks?.OnHostDisconnectedCallback?.Invoke(reason);
            }

            if (AutoReconnect && needReconnect && reconnectRetry < MaxReconnectRetry)
            {
                Debug.Log("[OnDisconnectedTransport] Reconnecting...");
                reconnectRetry++;
                StartCoroutine(DelayInitTransportClient());
            }
            else
            {
                Debug.Log("On Disconnected!");
                TriggerEvent(NetworkEvent.Disconnect, m_ServerTransportId);
            }
        }

        private IEnumerator DelayInitTransportClient()
        {
            yield return new WaitForSeconds(1);
            InitTransportClient();
        }

        private void InitTransportClient()
        {
            if (m_client != null)
            {
                m_client.Shutdown();
            }

            m_relayHeartbeatTimer.Reset();
            // _status = SyncRelayTransportStatus.Init;

            if (m_transportType == RelayTransportType.KCP)
            {
                m_client = new RelayKcpLayer(
                    OnConnectedTransport, OnDispatchEvent, OnDisconnectedTransport, (uint)m_timeout + 5);
                // m_scheme = "kcp";
            }
            else if (m_transportType == RelayTransportType.Websocket ||
                     m_transportType == RelayTransportType.WebSocketSecure)
            {
                m_client = new RelayWebsocketLayer(
                    OnConnectedTransport, OnDispatchEvent, OnDisconnectedTransport, (uint)m_timeout + 5);
                // m_scheme = "websocket";
            }
            else if (m_transportType == RelayTransportType.UTP)
            {
                m_client = new RelayUtpLayer(
                    OnConnectedTransport, OnDispatchEvent, OnDisconnectedTransport, (uint)m_timeout + 5);
                // m_scheme = "utp";
            }

            m_client.Connect(m_Room.IP, m_Room.Port);
        }

        public void OnDispatchEvent(RelayEvent e, Channel channel)
        {
            if (e == null) return;
            m_relayHeartbeatTimer.Refresh();

            switch (e.ContentCase)
            {
                case RelayEvent.ContentOneofCase.JoinRoomResponse:
                {
                    JoinRoomResponse r = e.JoinRoomResponse;

                    if (r.Code == 0)
                    {
                        Debug.Log(String.Format("join room response, response id ( current user sender id ) : {0}",
                            r.Id));

                        m_Room.UpdateWithJoinRoomResponse(r);
                        m_ServerTransportId = r.MasterClientId;
                        m_Player.TransportId = r.Id;

                        if (_status == SyncRelayTransportStatus.Init)
                        {
                            m_callbacks.OnConnectToRelayServerCallback?.Invoke(r.Code, m_Room);
                            if (!NetworkManager.IsServer)
                            {
                                TriggerEvent(NetworkEvent.Connect, r.MasterClientId);
                            }
                        }

                        needReconnect = true;
                        reconnectRetry = 0;
                        _status = SyncRelayTransportStatus.Connected;
                        // m_RttUpdater.Start(m_client, m_RttUpdateInterval);
                    }
                    else
                    {
                        Debug.Log(String.Format("join room failed. error code : {0}, msg : {1}", r.Code,
                            RelayStatusCodeHelper.Convert(r.Code).Description));
                        m_callbacks.OnConnectToRelayServerCallback?.Invoke(r.Code, null);
                        TriggerEvent(NetworkEvent.TransportFailure, 0);
                        // 入房被拒也要完整清理连接会话（服务端在收到 leave/断连前
                        // 不会释放这条连接）；随后连接层回调会再发 Disconnect
                        TeardownRelaySessionAfterFailure();
                    }

                    break;
                }
                case RelayEvent.ContentOneofCase.LeaveRoomResponse:
                {
                    // Debug.Log("receive a leave room response ack");
                    break;
                }
                case RelayEvent.ContentOneofCase.PlayerKickedEvent:
                {
                    PlayerKickedEvent r = e.PlayerKickedEvent;
                    if (r.Code == (int)RelayCode.RoomClosed)
                    {
                        Debug.Log("Room Closed");
                    }
                    else if (r.Code == (int)RelayCode.UserReLoggedIn)
                    {
                        if (reconnectRetry > 0)
                        {
                            Debug.Log("replace old client");
                            break;
                        }

                        Debug.Log("Same Account Login In Another Place Or Device");
                    }
                    else if (r.Code == (int)RelayCode.KickPlayerByMasterClient)
                    {
                        Debug.LogFormat("Be Disconnected By MasterClient For {0}", r.CustomMessage);
                    }
                    else
                    {
                        Debug.Log("Receive Kicked Event for Unknown Reason");
                    }

                    needReconnect = false;
                    m_callbacks.OnPlayerKickedCallback?.Invoke(r.Code, r.CustomMessage);
                    if (!NetworkManager.IsServer)
                    {
                        OnDisconnectedTransport();
                    }
                    else
                    {
                        TriggerEvent(NetworkEvent.TransportFailure, 0);
                        // host 被踢同样需要清理 relay 会话；随后连接层回调会再发 Disconnect
                        TeardownRelaySessionAfterFailure();
                    }

                    break;
                }
                case RelayEvent.ContentOneofCase.Ping:
                {
                    RelayEvent ee = new RelayEvent()
                    {
                        Pong = new RelayPong()
                    };
                    m_client?.Send(ee.ToByteArray());
                    break;
                }
                case RelayEvent.ContentOneofCase.Pong:
                {
                    // 更新自身的状态信息
                    break;
                }
                case RelayEvent.ContentOneofCase.ReceivedMessage:
                {
                    ReceivedMessage r = e.ReceivedMessage;
                    var payload = new ArraySegment<byte>(r.Data.ToByteArray());
                    // Debug.LogFormat("Receive Message from {0} with Size {1}", r.SenderId, payload.Count);

                    InvokeOnTransportEvent(NetworkEvent.Data, r.SenderId, payload, Time.realtimeSinceStartup);
                    break;
                }
                case RelayEvent.ContentOneofCase.UnreliableReceivedMessage:
                {
                    UnreliableReceivedMessage r = e.UnreliableReceivedMessage;

                    ArraySegment<byte> payload = new ArraySegment<byte>(r.Data.ToByteArray());
                    // Debug.LogFormat("Receive Unreliable Message from {0} with Size {1}", r.SenderId, payload.Count);

                    InvokeOnTransportEvent(NetworkEvent.Data, r.SenderId, payload, Time.realtimeSinceStartup);
                    break;
                }
                case RelayEvent.ContentOneofCase.PlayerEnteredRoomEvent:
                {
                    PlayerEnteredRoomEvent r = e.PlayerEnteredRoomEvent;

                    if (_toBeReplacedPlayers.ContainsKey(r.Player.Id))
                    {
                        _toBeReplacedPlayers.Remove(r.Player.Id);
                        // Debug.Log($"replacing {r.Player.Id}");
                        break;
                    }

                    m_Room.AddPlayer(r.Player);

                    if (NetworkManager.IsServer)
                    {
                        TriggerEvent(NetworkEvent.Connect, r.Player.Id);
                    }

                    m_callbacks.OnPlayerEnterRoom?.Invoke(m_Room.GetPlayer(r.Player.Id));

                    break;
                }
                case RelayEvent.ContentOneofCase.PlayerLeftRoomEvent:
                {
                    PlayerLeftRoomEvent r = e.PlayerLeftRoomEvent;
                    if (r.Replaced)
                    {
                        _toBeReplacedPlayers.Add(r.Player.Id, true);
                        // Debug.Log($"to be replaced {r.Player.Id}");
                        break;
                    }

                    m_callbacks.OnPlayerLeaveRoom?.Invoke(m_Room.GetPlayer(r.Player.Id));
                    m_Room.RemovePlayer(r.Player);
                    if (NetworkManager.IsServer)
                    {
                        if (DisconnectedRemotePlayers.ContainsKey(r.Player.Id))
                        {
                            DisconnectedRemotePlayers.Remove(r.Player.Id);
                            Debug.Log($"[leave room event] player {r.Player.Id} was already disconnected");
                        }
                        else
                        {
                            Debug.Log($"player {r.Player.Id} leave room");
                            TriggerEvent(NetworkEvent.Disconnect, r.Player.Id);
                        }
                    }
                    else if (m_ServerTransportId == r.Player.Id)
                    {
                        if (m_callbacks.OnMasterClientMigrateCallback == null)
                        {
                            TriggerEvent(NetworkEvent.Disconnect, r.Player.Id);
                        }
                    }

                    break;
                }
                case RelayEvent.ContentOneofCase.MigrateMasterClientEvent:
                {
                    MigrateMasterClientEvent r = e.MigrateMasterClientEvent;
                    Debug.Log("Master Client Migrate To " + r.MasterClientId);
                    if (m_callbacks.OnMasterClientMigrateCallback != null)
                    {
                        m_ServerTransportId = r.MasterClientId;
                        m_Room.MasterClientID = r.MasterClientId;
                        m_callbacks.OnMasterClientMigrateCallback?.Invoke(r.MasterClientId);
                    }

                    break;
                }
                case RelayEvent.ContentOneofCase.TellRttRequest:
                {
                    TellRttRequest r = e.TellRttRequest;
                    var ee = new RelayEvent()
                    {
                        TellRttResponse = new TellRttResponse()
                        {
                            ReceiverId = r.SenderId,
                            Timestamp = r.Timestamp
                        }
                    };

                    m_client?.Send(ee.ToByteArray());
                    break;
                }
                case RelayEvent.ContentOneofCase.TellRttResponse:
                {
                    TellRttResponse r = e.TellRttResponse;
                    // m_RttUpdater.Update(r.Timestamp);
                    break;
                }
                case RelayEvent.ContentOneofCase.KickPlayerResponse:
                {
                    KickPlayerResponse r = e.KickPlayerResponse;
                    if (r.Code == (uint)RelayCode.OK)
                    {
                        Debug.Log("Disconnect Player " + r.PlayerId + " Succeed.");
                    }
                    else
                    {
                        Debug.Log("Disconnect Player " + r.PlayerId + " Fail. ( " + r.Code + " )");
                    }

                    break;
                }
                case RelayEvent.ContentOneofCase.PlayerUpdatedEvent:
                {
                    PlayerUpdatedEvent r = e.PlayerUpdatedEvent;
                    // Debug.LogFormat("Update Player {0} : {1}", r.Player.Id, r.Player);
                    m_Player.Update(r.Player);
                    m_Room.UpdatePlayer(r.Player);
                    m_callbacks.OnPlayerInfoUpdateCallback?.Invoke(m_Room.GetPlayer(r.Player.Id));
                    break;
                }
                case RelayEvent.ContentOneofCase.UpdatePlayerResponse:
                {
                    UpdatePlayerResponse r = e.UpdatePlayerResponse;
                    if (r.Code == (uint)RelayCode.OK)
                    {
                        m_Player.Update(r.Player);
                        m_Room.UpdatePlayer(r.Player);
                        // Debug.Log("Update Player Info " + r.Player.Id + " Succeed.");
                    }
                    else
                    {
                        Debug.Log("Update Player Info " + r.Player.Id + " Fail. ( " + r.Code + " )");
                    }

                    break;
                }
                case RelayEvent.ContentOneofCase.RoomCustomPropertiesUpdatedEvent:
                {
                    RoomCustomPropertiesUpdatedEvent r = e.RoomCustomPropertiesUpdatedEvent;
                    // Debug.LogFormat("Update Room Custom Properties Event from {0}", r.SenderId);
                    /*
                    foreach (var item in r.Properties)
                    {
                        Debug.LogFormat("{0} - {1}", item.Key, item.Value);
                    }
                    */
                    m_Room.UpdateCustomProperties(r.Properties);
                    m_callbacks.OnRoomInfoUpdateCallback?.Invoke(m_Room);
                    break;
                }
                case RelayEvent.ContentOneofCase.UpdateRoomCustomPropertiesResponse:
                {
                    UpdateRoomCustomPropertiesResponse r = e.UpdateRoomCustomPropertiesResponse;
                    if (r.Code == (uint)RelayCode.OK)
                    {
                        m_Room.UpdateCustomProperties(r.Properties);
                        // Debug.Log("Update Room Custom Properties Succeed.");
                    }
                    else
                    {
                        Debug.Log("Update Room Custom Properties Fail. ( " + r.Code + " )");
                    }

                    break;
                }
                case RelayEvent.ContentOneofCase.TellRttOnlyServerResponse:
                {
                    TellRttOnlyServerResponse r = e.TellRttOnlyServerResponse;
                    // m_RttUpdater.UpdateRelayRtt(r.Timestamp);
                    break;
                }
                case RelayEvent.ContentOneofCase.SetHeartbeatResponse:
                {
                    SetHeartbeatResponse r = e.SetHeartbeatResponse;
                    if (r.Code == (uint)RelayCode.OK)
                    {
                        Debug.LogFormat("Set Heartbeat Timeout to {0}s Succeed.", r.Timeout);
                    }
                    else
                    {
                        Debug.LogFormat("Set Heartbeat Timeout to {0}s Fail. ( {1} )", r.Timeout, r.Code);
                    }

                    if (m_internalCallbacks.ContainsKey(r.TraceId))
                    {
                        Action<uint> callback = (Action<uint>)m_internalCallbacks[r.TraceId];
                        callback?.Invoke(r.Code);
                        m_internalCallbacks.Remove(r.TraceId);
                    }

                    m_callbacks.OnSetHeartbeat?.Invoke(r.Code, r.Timeout);
                    break;
                }
                case RelayEvent.ContentOneofCase.FetchTimestampResponse:
                {
                    break;
                }
                case RelayEvent.ContentOneofCase.UpdateRoomEvent:
                {
                    UpdateRoomEvent r = e.UpdateRoomEvent;
                    // m_Room.Status = LobbyRoomStatusHelper.Resolve(r.Status);
                    // m_Room.Visibility = LobbyRoomVisibilityHelper.Resolve(r.Visibility);
                    // Debug.Log($"update room status to {m_Room.Status} and visibility to {m_Room.Visibility}");
                    m_Room.UpdateInfo(r);
                    m_callbacks.OnRoomInfoUpdateCallback?.Invoke(m_Room);

                    break;
                }
                case RelayEvent.ContentOneofCase.CollectRttRequest:
                {
                    CollectRttRequest r = e.CollectRttRequest;

                    var ee = new RelayEvent()
                    {
                        CollectRttResponse = new CollectRttResponse()
                        {
                            Timestamp = r.Timestamp
                        }
                    };

                    m_client?.Send(ee.ToByteArray());
                    break;
                }
                case RelayEvent.ContentOneofCase.SyncRttEvent:
                {
                    SyncRttEvent r = e.SyncRttEvent;

                    m_playerRtts.Clear();

                    // 两个数组理论上等长，但不依赖该前提（消息可能被截断/版本不同步）
                    int count = Math.Min(r.PlayerIds.Count, r.Rtts.Count);
                    for (int i = 0; i < count; i++)
                    {
                        // Debug.Log($"player {r.PlayerIds[i]} - rtt {r.Rtts[i]}");
                        m_playerRtts[r.PlayerIds[i]] = r.Rtts[i];
                    }

                    break;
                }
                default:
                {
                    // Debug.LogFormat("receive a unknonw msg: {0}", e.ContentCase);
                    break;
                }
            }
        }

        private void TriggerEvent(NetworkEvent e, ulong clientId)
        {
            InvokeOnTransportEvent(e,
                clientId,
                default,
                Time.realtimeSinceStartup);
        }

        public RelayRoom GetRoomInfo()
        {
            return m_Room;
        }

        public RelayPlayer GetPlayerInfo(uint transportId)
        {
            return m_Room.GetPlayer(transportId);
        }

        public RelayPlayer GetCurrentPlayer()
        {
            return m_Player;
            // return m_Room.GetPlayer(m_Player.TransportId);
        }

        // 更新玩家信息
        // 仅支持通过 TransportId 更新 Name/Properties ( ID和TransportId不支持更新 )
        // 传入的player要包含完整的玩家信息
        public void UpdatePlayerInfo(RelayPlayer player)
        {
            // Debug.LogFormat("Update Player {0}", player.TransportId);
            // m_Room.UpdatePlayer(player);
            var e = new RelayEvent()
            {
                UpdatePlayerRequest = new UpdatePlayerRequest()
                {
                    UniqueId = player.ID,
                    Name = player.Name,
                    PlayerId = player.TransportId,
                    TraceId = Guid.NewGuid().ToString(),
                    Properties = { player.Properties }
                }
            };
            m_client.Send(e.ToByteArray());
        }

        // 更新房间属性
        // 仅支持更新房间的自定义属性，可将需要修改的属性在 Custom Properties 里维护一份
        public void UpdateRoomCustomProperties(Dictionary<string, string> properties)
        {
            // Debug.LogFormat("Update Room Custom Properties");
            // m_Room.UpdateCustomProperties(properties);
            var e = new RelayEvent()
            {
                UpdateRoomCustomPropertiesRequest = new UpdateRoomCustomPropertiesRequest()
                {
                    TraceId = Guid.NewGuid().ToString(),
                    Properties = { properties }
                }
            };
            m_client.Send(e.ToByteArray());
        }

        public void KickPlayer(uint transportId, string reason = "")
        {
            RelayEvent e = new RelayEvent()
            {
                KickPlayerRequest = new Message.KickPlayerRequest()
                {
                    TraceId = Guid.NewGuid().ToString(),
                    PlayerId = transportId,
                    CustomMessage = reason
                }
            };
            m_client.Send(e.ToByteArray());
        }

        public ulong GetRelayServerRtt()
        {
            if (m_playerRtts.TryGetValue(m_Player.TransportId, out var rtt))
            {
                return rtt;
            }

            return 0;
        }

        public Dictionary<uint, ulong> GetAllPlayerRtts()
        {
            return m_playerRtts;
        }

        public void Pause()
        {
            m_client?.Pause();
        }

        public void UnPause()
        {
            m_client?.UnPause();
        }

        public void SetHeartbeat(uint seconds, Action<uint> callback = null)
        {
            var timeout = seconds;
            if (AutoReconnect)
            {
                timeout += clientServerTimeoutDiff;
            }

            var traceId = Guid.NewGuid().ToString();
            RelayEvent e = new RelayEvent()
            {
                SetHeartbeatRequest = new SetHeartbeatRequest()
                {
                    TraceId = traceId,
                    Timeout = timeout
                }
            };

            // 未连接时不要登记回调：Send 会被 ?. 静默跳过，
            // 而响应永远不会到来，m_internalCallbacks 会持续增长
            if (m_client == null || !m_client.IsConnected())
            {
                Debug.LogWarning("[SyncRelay] SetHeartbeat skipped: relay client not connected");
                callback?.Invoke((uint)RelayCode.ConnectionFailed);
                m_relayHeartbeatTimer.SetTimeout(seconds);
                SetInitHeartbeatTimeout(seconds);
                return;
            }

            // 先登记再发送：回调是同步派发的场景下避免响应先于登记
            if (callback != null)
            {
                m_internalCallbacks[traceId] = callback;
            }

            try
            {
                m_client.Send(e.ToByteArray());
            }
            catch (Exception exception)
            {
                // 发送失败不会有响应回来，及时撤销登记避免泄漏
                m_internalCallbacks.Remove(traceId);
                Debug.LogWarning("[SyncRelay] SetHeartbeat send fail: " + exception.Message);
                callback?.Invoke((uint)RelayCode.ConnectionFailed);
            }

            m_relayHeartbeatTimer.SetTimeout(seconds);
            SetInitHeartbeatTimeout(seconds);
        }

        public void SetInitHeartbeatTimeout(uint seconds)
        {
            if (seconds >= 1 && seconds <= 600)
            {
                HeartbeatTimeout = seconds;
                m_timeout = seconds;
            }
            else
            {
                Debug.LogError("timeout must be in range [1, 600]");
            }
        }
    }

    public class RttUpdater
    {
        private bool _active;

        private double _interval { get; set; }

        private DateTime _lastPing { get; set; }

        private RelayLayer _layer { get; set; }

        private ulong _rtt { get; set; }

        private ulong _relayRtt { get; set; }

        // Client到Host之间的Rtt
        public ulong Rtt => _active ? _rtt : 0;

        // Client到Relay Server之间的Rtt
        public ulong RelayRtt => _active ? _relayRtt : 0;

        private DateTime _centuryBegin = new DateTime(2001, 1, 1);

        public void Start(RelayLayer layer, double interval)
        {
            _active = true;
            _interval = interval;
            _layer = layer;
            _rtt = 0;
            _lastPing = DateTime.Now;
        }

        public void Refresh(bool isServer)
        {
            if (_active)
            {
                var pingInterval = DateTime.Now - _lastPing;
                if (pingInterval.TotalSeconds > _interval)
                {
                    _lastPing = DateTime.Now;
                    // Debug.Log("Refresh MS : " + GetCurrentMs());
                    if (!isServer)
                    {
                        var e = new RelayEvent()
                        {
                            TellRttRequest = new TellRttRequest()
                            {
                                Timestamp = GetCurrentMs()
                            }
                        };
                        _layer.Send(e.ToByteArray());
                    }

                    var ee = new RelayEvent()
                    {
                        TellRttOnlyServerRequest = new TellRttOnlyServerRequest()
                        {
                            Timestamp = GetCurrentMs()
                        }
                    };
                    _layer.Send(ee.ToByteArray());
                }
            }
        }

        public void Update(ulong timestamp)
        {
            _rtt = GetCurrentMs() - timestamp;
            // Debug.LogFormat("Current Rtt : {0}", _rtt);
        }

        public void UpdateRelayRtt(ulong timestamp)
        {
            _relayRtt = GetCurrentMs() - timestamp;
            // Debug.LogFormat("Current Relay Rtt : {0}", _relayRtt);
        }

        private ulong GetCurrentMs()
        {
            return (ulong)((DateTime.Now.Ticks - _centuryBegin.Ticks) / 10000);
        }
    }
}
#endif
