#if MIRROR
using System;
using System.Collections.Generic;
using Google.Protobuf;
using kcp2k;
using Mirror;
using UnityEngine;
using Unity.Sync.Relay.Lobby;
using Unity.Sync.Relay.Message;
using Unity.Sync.Relay.Model;
using Unity.UOS.Insight;
using RelayPlayer = Unity.Sync.Relay.Model.RelayPlayer;
using RelayRoom = Unity.Sync.Relay.Model.RelayRoom;
using MirrorTransport = Mirror.Transport;

namespace Unity.Sync.Relay.Transport.Mirror
{
    public partial class RelayTransportMirror : MirrorTransport
    {
        public string RoomProfileUUID;

        public RelayTransportType m_transportType = RelayTransportType.KCP;

        [Tooltip("客户端到relay server的心跳超时值(秒)")]
        public uint HeartbeatTimeout = DefaultHeartbeat;

        [Tooltip("勾选后，会在 EDITOR 和 DEVELOPMENT_BUILD 模式下打印额外日志，用于判断客户端运行情况")]
        public bool DebugMode = false;

        // [Tooltip("Sync Transport")]
        // public SyncTransport SyncTransport = new SyncTransport();

        private const uint DefaultHeartbeat = 15;

        private RelayLayer _activeRelayLayer;

        private RelayRoom m_Room;
        private RelayPlayer m_Player;

        public RelayRoom Room => m_Room;
        public RelayPlayer Player => m_Player;

        private RelayRole m_role = RelayRole.UNKNOWN_ROLE;
        private RelayState m_state = RelayState.INIT;

        private uint MasterClientTransportId = 0;

        private uint m_transportId = 0;

        private string m_scheme;

        // private RttUpdater m_RttUpdater = new RttUpdater();
        private double m_RttUpdateInterval = 2;
        private Dictionary<uint, ulong> m_playerRtts = new Dictionary<uint, ulong>();

        private Dictionary<string, object> m_internalCallbacks = new Dictionary<string, object>();

        private RelayCallbacks m_callbacks;

        private uint m_timeout = DefaultHeartbeat;


        void Awake()
        {
            RelaySettings.RoomProfileUUID = string.IsNullOrEmpty(RoomProfileUUID) ? "" : RoomProfileUUID;
            RelaySettings.TransportType = m_transportType;
            RelaySettings.DebugMode = DebugMode;

            m_callbacks = new RelayCallbacks();

            m_Room = new RelayRoom();
            m_Player = new RelayPlayer();

            m_timeout = HeartbeatTimeout;

            if (m_transportType == RelayTransportType.KCP)
            {
                _activeRelayLayer = new RelayKcpLayer(
                    OnTransportConnected, OnDispatchEvent, OnTransportDisconnected, m_timeout + 5);
                m_scheme = "kcp";
            }
            else if (m_transportType == RelayTransportType.Websocket ||
                     m_transportType == RelayTransportType.WebSocketSecure)
            {
                _activeRelayLayer = new RelayWebsocketLayer(
                    OnTransportConnected, OnDispatchEvent, OnTransportDisconnected, m_timeout + 5);
                m_scheme = "websocket";
            }
            else if (m_transportType == RelayTransportType.UTP)
            {
                // Debug.LogError("Relay for Mirror does not support UTP currently");
                _activeRelayLayer = new RelayUtpLayer(
                    OnTransportConnected, OnDispatchEvent, OnTransportDisconnected, m_timeout + 5);
                m_scheme = "utp";
                return;
            }

            // RelayUtils.DebugModeLog("Relay Transport Initialized!");
            // Debug.Log("Relay Transport Initialized!");
            InsightSDK.Initialize();
            InsightSDK.OnApplicationQuitCallback += () =>
            {
                InsightSDK.SetAccount(m_Player?.ID);
                InsightHelper.LeaveRoom();
            };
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

        public void SetPlayerData(string id, string name)
        {
            m_Player.Set(id, name);
        }

        public void SetPlayerData(string id, string name, Dictionary<string, string> properties)
        {
            m_Player.Set(id, name, properties);
        }

        public void SetCallbacks(RelayCallbacks callbacks)
        {
            m_callbacks = callbacks;
        }

        public override bool Available()
        {
            return _activeRelayLayer.Available();
        }

        public override bool ClientConnected()
        {
            Debug.Log("call ClientConnected");
            return IsConnected();
        }

        public override void ClientConnect(string address)
        {
            if (!CheckRequirement())
            {
                return;
            }

            // throw new NotImplementedException();
            Debug.Log("client connect start to handle");
            m_role = RelayRole.CLIENT_ROLE;

            _activeRelayLayer.Connect(m_Room.IP, m_Room.Port);
        }

        public override void ClientConnect(Uri uri)
        {
            if (!CheckRequirement())
            {
                return;
            }

            Debug.Log("client connected(uri)");
            m_role = RelayRole.CLIENT_ROLE;

            _activeRelayLayer.Connect(m_Room.IP, m_Room.Port);
        }

        public override void ClientSend(ArraySegment<byte> segment, int channelId)
        {
            // Mirror 只区分可靠/不可靠两类通道，其余(Different, etc.)一律按不可靠处理，
            // 与 RelayTransportFishNet 的判定方式保持一致。
            Channel channel = channelId == Channels.Reliable ? Channel.Reliable : Channel.Unreliable;

            RelayEvent e;
            if (channel == Channel.Reliable)
            {
                e = new RelayEvent()
                {
                    SentMessage = new SentMessage()
                    {
                        RaiseEventTarget = RaiseEventTarget.ToPlayers,
                        ReceiverIds = { MasterClientTransportId },
                        Data = ByteString.CopyFrom(segment),
                    }
                };
            }
            else
            {
                e = new RelayEvent()
                {
                    UnreliableSentMessage = new UnreliableSentMessage()
                    {
                        ReceiverId = MasterClientTransportId,
                        Data = ByteString.CopyFrom(segment),
                    }
                };
            }

            _activeRelayLayer.Send(e.ToByteArray(), channel);
        }

        public override void ClientDisconnect()
        {
            if (m_state != RelayState.CLOSED)
            {
                // throw new NotImplementedException();
                Debug.Log("client disconnect");

                RelayEvent e = new RelayEvent()
                {
                    LeaveRoomRequest = new LeaveRoomRequest()
                };

                _activeRelayLayer?.Send(e.ToByteArray());

                _activeRelayLayer?.Disconnect();
                m_state = RelayState.CLOSED;
                m_role = RelayRole.UNKNOWN_ROLE;

                m_Room = new RelayRoom();
            }
        }

        // 完整清理 relay 会话：补发 LeaveRoomRequest（仅已入房时）并断开连接层。
        //
        // 背景：入房被拒 / 被踢 / 房主离开等分支此前只调用 OnClientDisconnected()
        // 通知 Mirror，既不发 leave 也不断开连接层。于是 relay 连接始终保持存活
        // （双向心跳：客户端回 pong、服务端发 ping），服务端 server 侧
        // GeneralMuninnServerClient.eventLoop 永不退出就不派发
        // MUNINN_EVENT_CLIENT_LEAVE，playerMap 条目长期残留 —— 房间不回收，
        // 该连接更会被服务端迁移为房主，引发后续进房者 NRE。
        //
        // 服务端两条清理路径：
        //   1) 收到本方法补发的 LeaveRoomRequest → 立即 leaveRoom（日志
        //      "receive a leave request"），playerMap 当场清理，并向其他玩家
        //      广播 PlayerLeftRoomEvent —— 最快；
        //   2) 连接断开 → doRead 读到 eof / 心跳超时 → errorChan 也走同一条
        //      leaveRoom 路径（日志 "relayclient read eof" 或
        //      "keepalive timeout: Ns"）—— 兜底，但要等心跳超时窗口。
        // 因此补发 leave 是为了让清理"立即"发生，Disconnect 才是保证会话
        // 一定被终结的那一步（两者都不做才是 bug）。
        //
        // notifyMirror = true：Mirror 的 OnClientDisconnected 经由连接层的
        //   OnTransportDisconnected 回调恰好触发一次（与 ClientDisconnect 相同
        //   的通知路径）；本方法不直接调用 OnClientDisconnected。
        // notifyMirror = false：不通知 Mirror，用于 ClientConnect/ServerStart
        //   前清理残留会话（换房间场景，对 Mirror 而言不是"断开"）。
        //
        // 注意：允许在 kcp2k OnData 分发链内调用 —— kcp2k 的 Disconnect() 幂等，
        // 且 RawReceive 对 socket == null 有守卫（详见 KcpPeer/KcpClient）。
        private void TeardownRelaySession(bool notifyMirror)
        {
            if (m_state == RelayState.CLOSED)
            {
                return;
            }

            // 已入房（CONNECTED）才需要补发退房请求；
            // INIT（连接中/入房被拒）只需断开连接层即可。
            if (m_state == RelayState.CONNECTED)
            {
                try
                {
                    RelayEvent e = new RelayEvent()
                    {
                        LeaveRoomRequest = new LeaveRoomRequest()
                    };
                    _activeRelayLayer?.Send(e.ToByteArray());
                }
                catch (Exception exception)
                {
                    // 连接层可能已不可用，退房尽力而为
                    Debug.LogWarning("[SyncRelay] send leave room request fail: " + exception.Message);
                }
            }

            // 先置 CLOSED：断开回调到达后，若游戏侧再调
            // ClientDisconnect()/ServerStop() 会直接命中各自的守卫而 no-op，
            // 避免重复断开 / 重复 leave。
            m_state = RelayState.CLOSED;

            // 压制 Mirror 通知时先置空角色（OnTransportDisconnected 按 role 分发）
            if (!notifyMirror)
            {
                m_role = RelayRole.UNKNOWN_ROLE;
            }

            // 注意：这里不能立即清空 m_role —— 连接层的 Disconnect() 只是
            // 发起断开，真正触发 OnTransportDisconnected 要等 kcp2k 下一个 Tick
            // （KcpClient 用 active 标志收尾）。若此处提前把 m_role 置为
            // UNKNOWN_ROLE，异步回调到达时两个分支都进不去，
            // OnClientDisconnected / OnHostDisconnected 就丢失了。
            // 角色的清理交给 OnTransportDisconnected 在通知完成后执行。
            _activeRelayLayer?.Disconnect();
        }

        public override Uri ServerUri()
        {
            UriBuilder builder = new UriBuilder();

            builder.Scheme = m_scheme;
            builder.Host = m_Room.IP;
            builder.Port = m_Room.Port;
            return builder.Uri;
        }

        public override bool ServerActive()
        {
            Debug.Log("serverActive");
            return IsConnected();
        }

        public override void ServerStart()
        {
            if (!CheckRequirement())
            {
                return;
            }

            // throw new NotImplementedException();
            Debug.Log("Server Start");
            m_role = RelayRole.SERVER_ROLE;
            _activeRelayLayer.Connect(m_Room.IP, m_Room.Port);
        }

        public override void ServerSend(int transportId, ArraySegment<byte> segment, int channelId)
        {
            // Debug.LogFormat("ServerSend2 connectionId: {0}, channelId:{1}", transportId, channelId);
            Channel channel = channelId == Channels.Reliable ? Channel.Reliable : Channel.Unreliable;

            RelayEvent e;
            if (channel == Channel.Reliable)
            {
                e = new RelayEvent()
                {
                    SentMessage = new SentMessage()
                    {
                        RaiseEventTarget = RaiseEventTarget.ToPlayers,
                        ReceiverIds = { (uint)transportId },
                        Data = ByteString.CopyFrom(segment),
                    }
                };
            }
            else
            {
                // Mirror 的 SendToAll / SendToReady 在上层逐个 transportId 调用本方法，
                // 因此这里按单个接收者发送即可，与服务端 UnreliableSentMessage 的单接收者语义一致。
                e = new RelayEvent()
                {
                    UnreliableSentMessage = new UnreliableSentMessage()
                    {
                        ReceiverId = (uint)transportId,
                        Data = ByteString.CopyFrom(segment),
                    }
                };
            }

            _activeRelayLayer.Send(e.ToByteArray(), channel);
        }

        public override void ServerDisconnect(int connectionId)
        {
            // 不知道什么时候被调用
            Debug.Log("call ServerDisconnect");
            RelayEvent e = new RelayEvent()
            {
                KickPlayerRequest = new KickPlayerRequest()
                {
                    TraceId = Guid.NewGuid().ToString(),
                    PlayerId = (uint)connectionId,
                    CustomMessage = "(Mirror) Server Disconnect"
                }
            };
            _activeRelayLayer.Send(e.ToByteArray());
        }

        public override string ServerGetClientAddress(int connectionId)
        {
            Debug.Log("server get client address");
            return "0.0.0.0:0000";
        }

        public override void ServerStop()
        {
            if (m_state != RelayState.CLOSED)
            {
                Debug.Log("server stop");

                RelayEvent e = new RelayEvent()
                {
                    LeaveRoomRequest = new LeaveRoomRequest()
                };

                _activeRelayLayer?.Send(e.ToByteArray());

                _activeRelayLayer?.Disconnect();

                m_state = RelayState.CLOSED;
                m_role = RelayRole.UNKNOWN_ROLE;
                m_Room = new RelayRoom();
            }
        }

        /// <summary>
        /// 单包载荷上限。Mirror 在 NetworkConnection.ValidatePacketSize 中调用，
        /// 传入的是消息声明的 channelId，校验发生在 ClientSend/ServerSend 之前 ——
        /// 因此超限的消息不会走到本类的分流逻辑，而是直接被 Mirror 丢弃并报错。
        /// 各传输上限：UTP 可靠/不可靠均 130816B；KCP 可靠约 291KB、不可靠仅 1199B。
        /// </summary>
        public override int GetMaxPacketSize(int channelId = Channels.Reliable)
        {
            Channel c = Channel.Reliable;
            if (channelId == Channels.Unreliable)
            {
                c = Channel.Unreliable;
            }

            return _activeRelayLayer.GetMaxPacketSize(c);
        }

        public override void ClientEarlyUpdate()
        {
            _activeRelayLayer?.IterateIncoming();
            if (m_role == RelayRole.CLIENT_ROLE)
            {
                // m_RttUpdater.Refresh();
            }
        }

        public override void ServerEarlyUpdate()
        {
            // Debug.Log("server early update");
            _activeRelayLayer?.IterateIncoming();
        }

        public override void ClientLateUpdate()
        {
            // Debug.Log("client late update");
            _activeRelayLayer?.IterateOutgoing();
        }

        public override void ServerLateUpdate()
        {
            // Debug.Log("server late update");
            _activeRelayLayer?.IterateOutgoing();
        }

        public void Pause()
        {
            Debug.Log("PAUSE");
            _activeRelayLayer?.Pause();
        }

        public void UnPause()
        {
            Debug.Log("UNPAUSE");
            _activeRelayLayer?.UnPause();
        }

        public override void Shutdown()
        {
            Debug.Log("called shutdown");
            if (_activeRelayLayer != null)
            {
                _activeRelayLayer.Shutdown();
                _activeRelayLayer = null;
            }

            m_state = RelayState.CLOSED;
            m_role = RelayRole.UNKNOWN_ROLE;
        }

        public void OnTransportConnected()
        {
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
                    GameType = GameType.Mirror,
                    HeartbeatTimeout = m_timeout
                }
            };

            _activeRelayLayer.Send(e.ToByteArray());

            InsightSDK.SetAccount(m_Player?.ID);
            InsightHelper.JoinRoom(m_Room?.ID,
                ("room_name", m_Room?.Name),
                ("room_namespace", m_Room?.NameSpace),
                ("max_players", m_Room?.MaxPlayers),
                ("room_visibility", m_Room?.Visibility.ToString()),
                ("profile_id", RoomProfileUUID),
                ("player_id", m_Player?.ID));
        }

        public void OnTransportDisconnected()
        {
            InsightSDK.SetAccount(m_Player?.ID);
            InsightHelper.LeaveRoom();

            // 本回调由连接层异步触发（kcp2k 在下一个 Tick 收尾），
            // 因此不能依赖调用方在 Disconnect() 之后清理 m_role —— 见
            // TeardownRelaySession 的说明。这里按当前角色完成通知后统一清理。
            RelayRole roleAtDisconnect = m_role;
            m_role = RelayRole.UNKNOWN_ROLE;

            // Debug.Log("On Transport Disconnect");
            if (roleAtDisconnect == RelayRole.CLIENT_ROLE)
            {
                OnClientDisconnected();
            }
            else if (roleAtDisconnect == RelayRole.SERVER_ROLE)
            {
                // Host（Server 侧）与 Relay Server 的连接断开。此前这里是空分支，
                // Mirror 的 NetworkServer 完全不知道 relay 已经不可用，会继续
                // 以为自己在线（ServerActive 已为 false，但 Mirror 内部状态未变）。
                //
                // 常见触发：房间空闲超时被关闭、Host 掉线后房间被关闭、
                // 被服务端踢出、心跳超时 —— 都是服务端主动断开，游戏侧无感知。
                //
                // 注意：不能调用 Mirror 的 OnServerDisconnected（Action<int>），
                // 那个事件语义是"某个客户端断开"，会让 NetworkServer 走
                // OnTransportDisconnected(connectionId) 移除该玩家连接并销毁其对象，
                // 与"服务器自身断开"完全不是一回事。Mirror 也没有"服务器自身断开"的
                // Transport 事件，所以这里只做通知，由游戏自行决定如何收尾
                // （如 NetworkManager.StopHost / StopServer）。
                //
                // 措辞说明：本回调由连接层异步触发，到达时 m_Room 可能已被
                // ServerStop()/ClientDisconnect() 重置为空实例（ID 仍在，IP/Port
                // 已是默认值）。此时若照常输出 "ip: , port: 0" 会误导排查方向，
                // 因此只在地址确实有效时才附带，否则只给房间号。
                string reason = string.IsNullOrEmpty(m_Room?.IP)
                    ? string.Format("relay server disconnected for host, room: {0}", m_Room?.ID)
                    : string.Format("relay server disconnected for host, room: {0}, ip: {1}, port: {2}",
                        m_Room.ID, m_Room.IP, m_Room.Port);
                Debug.LogWarning("[SyncRelay] " + reason);
                m_callbacks?.OnHostDisconnectedCallback?.Invoke(reason);
            }
        }

        public void OnDispatchEvent(RelayEvent e, Channel channel)
        {
            if (e != null)
            {
                if (m_role == RelayRole.SERVER_ROLE)
                {
                    OnServerEvent(e);
                }
                else if (m_role == RelayRole.CLIENT_ROLE)
                {
                    OnClientEvent(e);
                }
            }
        }

        public void OnServerEvent(RelayEvent e)
        {
            // OnDispatchEvent?.Invoke(eEvent);
            // 做dispatch处理
            // eEvent.ContentCase
            switch (e.ContentCase)
            {
                case RelayEvent.ContentOneofCase.Ping:
                {
                    // 对端发送ping包
                    // Debug.Log("receive a ping");
                    PongRelay();
                    break;
                }
                case RelayEvent.ContentOneofCase.Pong:
                {
                    // 理论上不会收到
                    Debug.Log("receive a pong");
                    break;
                }
                case RelayEvent.ContentOneofCase.JoinRoomResponse:
                {
                    JoinRoomResponse r = e.JoinRoomResponse;

                    if (r.Code == 0)
                    {
                        // TODO
                        // 表示连接成功
                        Debug.LogFormat("Connect Successfully As Server");
                        m_Room.UpdateWithJoinRoomResponse(r);

                        //  m_transportId = r.Id;
                        MasterClientTransportId = r.MasterClientId;
                        m_Player.TransportId = r.Id;

                        if (r.MasterClientId != r.Id)
                        {
                            Debug.LogWarning("Not Master ?");
                        }

                        m_state = RelayState.CONNECTED;

                        m_callbacks.OnConnectToRelayServerCallback?.Invoke(r.Code, m_Room);

                        // m_RttUpdater.Start(_activeRelayLayer, m_RttUpdateInterval);
                    }
                    else
                    {
                        Debug.LogFormat("Connect Fail:{0} ", r.Code);
                        m_callbacks.OnConnectToRelayServerCallback?.Invoke(r.Code, null);
                        ServerStop();
                    }

                    break;
                }
                case RelayEvent.ContentOneofCase.LeaveRoomResponse:
                {
                    LeaveRoomResponse r = e.LeaveRoomResponse;
                    Debug.Log("Server Leave Room Response");
                    break;
                }
                case RelayEvent.ContentOneofCase.PlayerEnteredRoomEvent:
                {
                    PlayerEnteredRoomEvent r = e.PlayerEnteredRoomEvent;
                    m_Room.AddPlayer(r.Player);
                    this.OnServerConnected((int)r.Player.Id);
                    m_callbacks.OnPlayerEnterRoom?.Invoke(m_Room.GetPlayer(r.Player.Id));
                    // Debug.LogFormat("senderId: {0}, connect", r.Player.Id);
                    break;
                }
                case RelayEvent.ContentOneofCase.PlayerLeftRoomEvent:
                {
                    PlayerLeftRoomEvent r = e.PlayerLeftRoomEvent;
                    m_callbacks.OnPlayerLeaveRoom?.Invoke(m_Room.GetPlayer(r.Player.Id));
                    m_Room.RemovePlayer(r.Player);
                    this.OnServerDisconnected((int)r.Player.Id);
                    // Debug.LogFormat("senderId: {0}, disconnected", r.Player.Id);
                    break;
                }
                case RelayEvent.ContentOneofCase.ReceivedMessage:
                {
                    ReceivedMessage r = e.ReceivedMessage;

                    ArraySegment<byte> seg = new ArraySegment<byte>(r.Data.ToByteArray());
                    uint senderId = r.SenderId;

                    this.OnServerDataReceived((int)senderId, seg, Channels.Reliable);
                    break;
                }
                case RelayEvent.ContentOneofCase.UnreliableReceivedMessage:
                {
                    UnreliableReceivedMessage r = e.UnreliableReceivedMessage;

                    ArraySegment<byte> seg = new ArraySegment<byte>(r.Data.ToByteArray());
                    uint senderId = r.SenderId;

                    this.OnServerDataReceived((int)senderId, seg, Channels.Unreliable);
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
                        Debug.Log("Same Account Login In Another Place Or Device");
                    }
                    else if (r.Code == (int)RelayCode.KickPlayerByMasterClient)
                    {
                        Debug.LogFormat("Be Disconnected By Self(??) For {0}", r.CustomMessage);
                    }
                    else
                    {
                        Debug.Log("Receive Kicked Event for Unknown Reason");
                    }

                    m_callbacks.OnPlayerKickedCallback?.Invoke(r.Code, r.CustomMessage);
                    ServerStop();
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

                    _activeRelayLayer?.Send(ee.ToByteArray());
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
                    Debug.LogFormat("Update Player {0} : {1}", r.Player.Id, r.Player);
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
                    Debug.LogFormat("Update Room Custom Properties Event from {0}", r.SenderId);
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
                        Debug.Log("Update Room Custom Properties Succeed.");
                    }
                    else
                    {
                        Debug.Log("Update Room Custom Properties Fail. ( " + r.Code + " )");
                    }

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

                    _activeRelayLayer?.Send(ee.ToByteArray());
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


        public void OnClientEvent(RelayEvent e)
        {
            // OnDispatchEvent?.Invoke(eEvent);
            switch (e.ContentCase)
            {
                case RelayEvent.ContentOneofCase.Ping:
                {
                    // 对端发送ping包
                    PongRelay();
                    break;
                }
                case RelayEvent.ContentOneofCase.Pong:
                {
                    // 理论上不会收到
                    Debug.Log("receive a pong");
                    break;
                }
                case RelayEvent.ContentOneofCase.JoinRoomResponse:
                {
                    JoinRoomResponse r = e.JoinRoomResponse;

                    if (r.Code == 0)
                    {
                        // 表示连接成功
                        m_Room.UpdateWithJoinRoomResponse(r);
                        MasterClientTransportId = r.MasterClientId;
                        m_Player.TransportId = r.Id;
                        // m_transportId = r.Id;
                        m_state = RelayState.CONNECTED;
                        Debug.LogFormat("Connect Successfully As Client");
                        // m_RttUpdater.Start(_activeRelayLayer, m_RttUpdateInterval);

                        m_callbacks.OnConnectToRelayServerCallback?.Invoke(r.Code, m_Room);
                        this.OnClientConnected();
                    }
                    else
                    {
                        Debug.LogFormat("Connect Fail:{0} As Client", r.Code);
                        m_callbacks.OnConnectToRelayServerCallback?.Invoke(r.Code, m_Room);
                        // 入房被拒时 m_state 仍为 INIT，TeardownRelaySession 只断开连接层
                        // （不发 LeaveRoomRequest，因为尚未真正入房）。此前的实现只通知
                        // Mirror，连接层不会被断开，等于把一条僵尸连接留在服务端。
                        TeardownRelaySession(true);
                    }

                    break;
                }
                case RelayEvent.ContentOneofCase.LeaveRoomResponse:
                {
                    LeaveRoomResponse r = e.LeaveRoomResponse;
                    Debug.Log("Client Leave Room Response");
                    break;
                }
                case RelayEvent.ContentOneofCase.ReceivedMessage:
                {
                    ReceivedMessage r = e.ReceivedMessage;
                    ArraySegment<byte> seg = new ArraySegment<byte>(r.Data.ToByteArray());
                    this.OnClientDataReceived(seg, Channels.Reliable);
                    // Debug.LogFormat("client receive a message, data-size: {0}", r.Data.Length);
                    break;
                }
                case RelayEvent.ContentOneofCase.UnreliableReceivedMessage:
                {
                    UnreliableReceivedMessage r = e.UnreliableReceivedMessage;
                    ArraySegment<byte> seg = new ArraySegment<byte>(r.Data.ToByteArray());
                    this.OnClientDataReceived(seg, Channels.Unreliable);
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

                    m_callbacks.OnPlayerKickedCallback?.Invoke(r.Code, r.CustomMessage);
                    // 被踢后必须终结 relay 会话：此前只调用 OnClientDisconnected() 通知 Mirror，
                    // 既不补发 LeaveRoomRequest 也不断开连接层，连接会靠心跳长期存活，
                    // 服务端 playerMap 残留、房间无法回收。
                    // notifyMirror = true：Mirror 的通知由连接层异步回调统一触发一次。
                    TeardownRelaySession(true);
                    break;
                }
                case RelayEvent.ContentOneofCase.PlayerEnteredRoomEvent:
                {
                    PlayerEnteredRoomEvent r = e.PlayerEnteredRoomEvent;
                    m_Room.AddPlayer(r.Player);
                    m_callbacks.OnPlayerEnterRoom?.Invoke(m_Room.GetPlayer(r.Player.Id));
                    break;
                }
                case RelayEvent.ContentOneofCase.PlayerLeftRoomEvent:
                {
                    PlayerLeftRoomEvent r = e.PlayerLeftRoomEvent;
                    m_callbacks.OnPlayerLeaveRoom?.Invoke(m_Room.GetPlayer(r.Player.Id));
                    m_Room.RemovePlayer(r.Player);

                    if (r.Player.Id == MasterClientTransportId)
                    {
                        // Debug.LogFormat("server closed");
                        if (m_callbacks.OnMasterClientMigrateCallback == null)
                        {
                            // 房主离开且游戏未注册迁移回调 -> 视为会话结束，同样需要终结
                            // relay 会话（理由同 PlayerKickedEvent 分支）。
                            TeardownRelaySession(true);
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
                        MasterClientTransportId = r.MasterClientId;
                        m_Room.MasterClientID = r.MasterClientId;
                        m_callbacks.OnMasterClientMigrateCallback?.Invoke(r.MasterClientId);
                    }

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
                    Debug.LogFormat("Update Player {0} : {1}", r.Player.Id, r.Player);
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
                        Debug.Log("Update Player Info " + r.Player.Id + " Succeed.");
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
                    Debug.LogFormat("Update Room Custom Properties Event from {0}", r.SenderId);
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
                        Debug.Log("Update Room Custom Properties Succeed.");
                    }
                    else
                    {
                        Debug.Log("Update Room Custom Properties Fail. ( " + r.Code + " )");
                    }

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

                    _activeRelayLayer?.Send(ee.ToByteArray());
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

        public void PongRelay()
        {
            // relay层面的心跳维护
            RelayEvent e = new RelayEvent()
            {
                Pong = new RelayPong()
                {
                }
            };
            _activeRelayLayer.Send(e.ToByteArray());
        }

        public void PingRelay()
        {
            // relay层面的心跳维护
            RelayEvent e = new RelayEvent()
            {
                Ping = new RelayPing()
                {
                }
            };
            _activeRelayLayer.Send(e.ToByteArray());
        }

        public bool IsConnected()
        {
            return _activeRelayLayer.IsConnected() && m_state == RelayState.CONNECTED;
        }

        // timeout范围为 5s - 600s
        public void SetHeartbeat(uint seconds, Action<uint> callback)
        {
            // 未连接时不要登记回调：Send 会被 ?. 静默跳过，
            // 而响应永远不会到来，m_internalCallbacks 会持续增长
            if (_activeRelayLayer == null || !_activeRelayLayer.IsConnected())
            {
                Debug.LogWarning("[SyncRelay] SetHeartbeat skipped: relay layer not connected");
                callback?.Invoke((uint)RelayCode.ConnectionFailed);
                return;
            }

            var traceId = Guid.NewGuid().ToString();
            RelayEvent e = new RelayEvent()
            {
                SetHeartbeatRequest = new SetHeartbeatRequest()
                {
                    TraceId = traceId,
                    Timeout = seconds
                }
            };

            // 先登记再发送：回调是同步派发的场景下避免响应先于登记
            m_internalCallbacks[traceId] = callback;
            try
            {
                _activeRelayLayer.Send(e.ToByteArray());
            }
            catch (Exception exception)
            {
                // 发送失败不会有响应回来，及时撤销登记避免泄漏
                m_internalCallbacks.Remove(traceId);
                Debug.LogWarning("[SyncRelay] SetHeartbeat send fail: " + exception.Message);
                callback?.Invoke((uint)RelayCode.ConnectionFailed);
            }
        }

        public void SetHeartbeat(uint seconds)
        {
            var traceId = Guid.NewGuid().ToString();
            RelayEvent e = new RelayEvent()
            {
                SetHeartbeatRequest = new SetHeartbeatRequest()
                {
                    TraceId = traceId,
                    Timeout = seconds
                }
            };

            _activeRelayLayer.Send(e.ToByteArray());
            SetInitHeartbeatTimeout(seconds);
        }

        public void SetInitHeartbeatTimeout(uint seconds)
        {
            if (seconds >= 1 && seconds <= 600)
            {
                m_timeout = seconds;
            }
            else
            {
                Debug.LogError("timeout must be in range [1, 600]");
            }
        }

        public uint GetDefaultHeartbeat()
        {
            return DefaultHeartbeat;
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
            // return Room.GetPlayer(Player.TransportId);
        }

        public Dictionary<uint, ulong> GetAllPlayerRtts()
        {
            return m_playerRtts;
        }

        // 更新玩家信息
        // 仅支持通过 TransportId 更新 Name/Properties ( ID和TransportId不支持更新 )
        public void UpdatePlayerInfo(RelayPlayer player)
        {
            Debug.LogFormat("Update Player {0}", player.TransportId);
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
            _activeRelayLayer.Send(e.ToByteArray());
        }

        // 更新房间属性
        // 仅支持更新房间的自定义属性，可将需要修改的属性在 Custom Properties 里维护一份
        public void UpdateRoomCustomProperties(Dictionary<string, string> properties)
        {
            Debug.LogFormat("Update Room Custom Properties");
            // 放在response里更新
            // m_Room.UpdateCustomProperties(properties);
            var e = new RelayEvent()
            {
                UpdateRoomCustomPropertiesRequest = new UpdateRoomCustomPropertiesRequest()
                {
                    TraceId = Guid.NewGuid().ToString(),
                    Properties = { properties }
                }
            };
            _activeRelayLayer.Send(e.ToByteArray());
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
            _activeRelayLayer.Send(e.ToByteArray());
        }
    }

    public class RttUpdater
    {
        private bool _active;

        private double _interval { get; set; }

        private DateTime _lastPing { get; set; }

        private RelayLayer _client { get; set; }

        private ulong _rtt { get; set; }

        public ulong Rtt => _active ? _rtt : 0;

        private DateTime _centuryBegin = new DateTime(2001, 1, 1);

        public void Start(RelayLayer client, double interval)
        {
            _active = true;
            _interval = interval;
            _client = client;
            _rtt = 0;
            _lastPing = DateTime.Now;
        }

        public void Refresh()
        {
            if (_active)
            {
                var pingInterval = DateTime.Now - _lastPing;
                if (pingInterval.TotalSeconds > _interval)
                {
                    _lastPing = DateTime.Now;
                    // Debug.Log("Refresh MS : " + GetCurrentMs());
                    var e = new RelayEvent()
                    {
                        TellRttRequest = new TellRttRequest()
                        {
                            Timestamp = GetCurrentMs()
                        }
                    };

                    _client.Send(e.ToByteArray());
                }
            }
        }

        public void Update(ulong timestamp)
        {
            _rtt = GetCurrentMs() - timestamp;
            // Debug.Log("Update Rtt : " + _rtt);
        }

        private ulong GetCurrentMs()
        {
            return (ulong)((DateTime.Now.Ticks - _centuryBegin.Ticks) / 10000);
        }
    }
}
#endif
