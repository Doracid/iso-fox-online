#if FISHNET
using System;
using System.Collections.Generic;
using System.ComponentModel.Design;
using System.Runtime.CompilerServices;
using FishNet.Managing;
using FishNet.Managing.Transporting;
using FishNet.Transporting;
using Google.Protobuf;
using Unity.Sync.Relay.Lobby;
using Unity.Sync.Relay.Message;
using Unity.Sync.Relay.Model;
using Unity.UOS.Insight;
using UnityEngine;
using FishNetTransport = FishNet.Transporting.Transport;
using RelayPlayer = Unity.Sync.Relay.Model.RelayPlayer;
using RelayRoom = Unity.Sync.Relay.Model.RelayRoom;
using FishNetChannel = FishNet.Transporting.Channel;

namespace Unity.Sync.Relay.Transport.FishNet
{
    [AddComponentMenu("FishNet/Transport/Sync Relay(FishNet)")]
    public partial class RelayTransportFishNet : FishNetTransport
    {
        ~RelayTransportFishNet()
        {
            Shutdown();
        }

        #region Serialized.

        public string RoomProfileUUID;
        public RelayTransportType m_transportType = RelayTransportType.UTP;

        [Tooltip("勾选后，会在 EDITOR 和 DEVELOPMENT_BUILD 模式下打印额外日志，用于判断客户端运行情况")]
        public bool DebugMode = false;

        private int m_unreliableMTU = 1023;
        private int m_maximumClients = 4095;
        private uint m_timeout = 15;
        private ushort m_port = 7770;
        private string m_clientAddress = "localhost";
        private string m_ipv4BindAddress;
        private string m_ipv6BindAddress;

        #endregion


        #region Private.

        private uint m_ServerTransportId;
        private RelayLayer m_relayLayer;

        private RelayRoom m_Room;
        private RelayPlayer m_Player;
        private RelayCallbacks m_callbacks;

        private RelayRole m_role = RelayRole.UNKNOWN_ROLE;
        private LocalConnectionState m_state = LocalConnectionState.Starting;

        private string m_scheme;

        private bool IsHost = false;

        private Dictionary<string, object> m_internalCallbacks = new Dictionary<string, object>();
        private Dictionary<uint, ulong> m_playerRtts = new Dictionary<uint, ulong>();

        #endregion


        #region Initialization and unity.

        private void Awake()
        {
            InsightSDK.Initialize();
            InsightSDK.OnApplicationQuitCallback += () =>
            {
                InsightSDK.SetAccount(m_Player?.ID);
                InsightHelper.LeaveRoom();
            };
        }

        private void Start()
        {
            // Debug.Log("Relay Transport FishNet Start");
        }

        public override void Initialize(NetworkManager networkManager, int transportIndex)
        {
            Debug.Log("Relay Transport FishNet Initialize");
            base.Initialize(networkManager, transportIndex);
            RelaySettings.RoomProfileUUID = string.IsNullOrEmpty(RoomProfileUUID) ? "" : RoomProfileUUID;
            RelaySettings.TransportType = m_transportType;
            RelaySettings.DebugMode = DebugMode;

            IsHost = false;
            m_Room = new RelayRoom();
            m_Player = new RelayPlayer();
            m_callbacks = new RelayCallbacks();

            if (m_transportType == RelayTransportType.UTP)
            {
                m_relayLayer = new RelayUtpLayer(
                    OnTransportConnected, OnDispatchEvent, OnTransportDisconnected, m_timeout + 5);
                m_scheme = "utp";
            }
            else if (m_transportType == RelayTransportType.KCP)
            {
                m_relayLayer = new RelayKcpLayer(
                    OnTransportConnected, OnDispatchEvent, OnTransportDisconnected, m_timeout + 5);
                m_scheme = "kcp";
            }
            else if (m_transportType == RelayTransportType.Websocket ||
                     m_transportType == RelayTransportType.WebSocketSecure)
            {
                m_relayLayer = new RelayWebsocketLayer(
                    OnTransportConnected, OnDispatchEvent, OnTransportDisconnected, m_timeout + 5);
                m_scheme = "websocket";
            }
            else
            {
                Debug.LogError("Unknown Transport Type.");
            }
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

        protected void OnDestroy()
        {
            Shutdown();
        }

        #endregion


        #region ConnectionStates.

        /// <summary>
        /// Gets the address of a remote connection Id.
        /// </summary>
        /// <param name="connectionId"></param>
        /// <returns></returns>
        public override string GetConnectionAddress(int connectionId)
        {
            Debug.Log("server get client address");
            return "0.0.0.0:0000";
        }

        /// <summary>
        /// Called when a connection state changes for the local client.
        /// </summary>
        public override event Action<ClientConnectionStateArgs> OnClientConnectionState;

        /// <summary>
        /// Called when a connection state changes for the local server.
        /// </summary>
        public override event Action<ServerConnectionStateArgs> OnServerConnectionState;

        /// <summary>
        /// Called when a connection state changes for a remote client.
        /// </summary>
        public override event Action<RemoteConnectionStateArgs> OnRemoteConnectionState;

        /// <summary>
        /// Gets the current local ConnectionState.
        /// </summary>
        /// <param name="server">True if getting ConnectionState for the server.</param>
        public override LocalConnectionState GetConnectionState(bool server)
        {
            return m_state;
        }

        /// <summary>
        /// Gets the current ConnectionState of a remote client on the server.
        /// </summary>
        /// <param name="connectionId">ConnectionId to get ConnectionState for.</param>
        public override RemoteConnectionState GetConnectionState(int connectionId)
        {
            if (m_Room.Players.ContainsKey((uint)connectionId))
            {
                return RemoteConnectionState.Started;
            }
            else
            {
                return RemoteConnectionState.Stopped;
            }
        }

        /// <summary>
        /// Handles a ConnectionStateArgs for the local client.
        /// </summary>
        /// <param name="connectionStateArgs"></param>
        public override void HandleClientConnectionState(ClientConnectionStateArgs connectionStateArgs)
        {
            OnClientConnectionState?.Invoke(connectionStateArgs);
        }

        /// <summary>
        /// Handles a ConnectionStateArgs for the local server.
        /// </summary>
        /// <param name="connectionStateArgs"></param>
        public override void HandleServerConnectionState(ServerConnectionStateArgs connectionStateArgs)
        {
            OnServerConnectionState?.Invoke(connectionStateArgs);
            UpdateTimeout();
        }

        /// <summary>
        /// Handles a ConnectionStateArgs for a remote client.
        /// </summary>
        /// <param name="connectionStateArgs"></param>
        public override void HandleRemoteConnectionState(RemoteConnectionStateArgs connectionStateArgs)
        {
            OnRemoteConnectionState?.Invoke(connectionStateArgs);
        }

        #endregion

        #region Iterating.

        /// <summary>
        /// Processes data received by the socket.
        /// </summary>
        /// <param name="server">True to process data received on the server.</param>
        public override void IterateIncoming(bool server)
        {
            m_relayLayer?.IterateIncoming();
        }

        /// <summary>
        /// Processes data to be sent by the socket.
        /// </summary>
        /// <param name="server">True to process data received on the server.</param>
        public override void IterateOutgoing(bool server)
        {
            m_relayLayer?.IterateOutgoing();
        }

        #endregion

        #region ReceivedData.

        /// <summary>
        /// Called when client receives data.
        /// </summary>
        public override event Action<ClientReceivedDataArgs> OnClientReceivedData;

        /// <summary>
        /// Handles a ClientReceivedDataArgs.
        /// </summary>
        /// <param name="receivedDataArgs"></param>
        public override void HandleClientReceivedDataArgs(ClientReceivedDataArgs receivedDataArgs)
        {
            OnClientReceivedData?.Invoke(receivedDataArgs);
        }

        /// <summary>
        /// Called when server receives data.
        /// </summary>
        public override event Action<ServerReceivedDataArgs> OnServerReceivedData;

        /// <summary>
        /// Handles a ClientReceivedDataArgs.
        /// </summary>
        /// <param name="receivedDataArgs"></param>
        public override void HandleServerReceivedDataArgs(ServerReceivedDataArgs receivedDataArgs)
        {
            OnServerReceivedData?.Invoke(receivedDataArgs);
        }

        #endregion

        #region Sending.

        /// <summary>
        /// Sends to the server or all clients.
        /// </summary>
        /// <param name="channelId">Channel to use.</param>
        /// <param name="segment">Data to send.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public override void SendToServer(byte channelId, ArraySegment<byte> segment)
        {
            FishNetChannel fChannel = channelId == (byte)FishNetChannel.Reliable
                ? FishNetChannel.Reliable
                : FishNetChannel.Unreliable;
            Channel channel = fChannel == FishNetChannel.Reliable ? Channel.Reliable : Channel.Unreliable;

            RelayEvent e;
            if (channel == Channel.Reliable)
            {
                e = new RelayEvent()
                {
                    SentMessage = new SentMessage()
                    {
                        RaiseEventTarget = RaiseEventTarget.ToPlayers,
                        ReceiverIds = { m_ServerTransportId },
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
                        Data = ByteString.CopyFrom(segment),
                    }
                };
            }

            if (IsHost)
            {
                var args = new ServerReceivedDataArgs(segment, fChannel, (int)m_Player.TransportId, base.Index);
                this.HandleServerReceivedDataArgs(args);
            }
            else
            {
                m_relayLayer?.Send(e.ToByteArray(), channel);
            }
        }

        /// <summary>
        /// Sends data to a client.
        /// </summary>
        /// <param name="channelId"></param>
        /// <param name="segment"></param>
        /// <param name="connectionId"></param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public override void SendToClient(byte channelId, ArraySegment<byte> segment, int connectionId)
        {
            // Channel channel = channelId == (byte)Channel.Reliable ? Channel.Reliable : Channel.Unreliable;
            FishNetChannel fChannel = channelId == (byte)FishNetChannel.Reliable
                ? FishNetChannel.Reliable
                : FishNetChannel.Unreliable;
            Channel channel = fChannel == FishNetChannel.Reliable ? Channel.Reliable : Channel.Unreliable;

            RelayEvent e;

            if (channel == Channel.Reliable)
            {
                e = new RelayEvent()
                {
                    SentMessage = new SentMessage()
                    {
                        RaiseEventTarget = RaiseEventTarget.ToPlayers,
                        ReceiverIds = { (uint)connectionId },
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
                        ReceiverId = (uint)connectionId,
                        Data = ByteString.CopyFrom(segment),
                    }
                };
            }

            if (IsHost && connectionId == m_ServerTransportId)
            {
                var args = new ClientReceivedDataArgs(segment, fChannel, base.Index);
                this.HandleClientReceivedDataArgs(args);
            }
            else
            {
                m_relayLayer?.Send(e.ToByteArray(), channel);
            }
        }

        #endregion

        #region Configuration.

        /// <summary>
        /// Sets which PacketLayer to use with LiteNetLib.
        /// </summary>
        /// <param name="packetLayer"></param>
        public void SetPacketLayer()
        {
        }

        /// <summary>
        /// How long in seconds until either the server or client socket must go without data before being timed out.
        /// </summary>
        /// <param name="asServer">True to get the timeout for the server socket, false for the client socket.</param>
        /// <returns></returns>
        public override float GetTimeout(bool asServer)
        {
            //Server and client uses the same timeout.
            return (float)m_timeout;
        }

        /// <summary>
        /// Sets how long in seconds until either the server or client socket must go without data before being timed out.
        /// </summary>
        /// <param name="asServer">True to set the timeout for the server socket, false for the client socket.</param>
        public override void SetTimeout(float value, bool asServer)
        {
            m_timeout = (ushort)value;
        }

        /// <summary>
        /// Returns the maximum number of clients allowed to connect to the server. If the transport does not support this method the value -1 is returned.
        /// </summary>
        /// <returns></returns>
        public override int GetMaximumClients()
        {
            return m_maximumClients;
            // return _server.GetMaximumClients();
        }

        /// <summary>
        /// Sets maximum number of clients allowed to connect to the server. If applied at runtime and clients exceed this value existing clients will stay connected but new clients may not connect.
        /// </summary>
        /// <param name="value"></param>
        public override void SetMaximumClients(int value)
        {
            m_maximumClients = value;
            // _server.SetMaximumClients(value);
        }

        /// <summary>
        /// Sets which address the client will connect to.
        /// </summary>
        /// <param name="address"></param>
        public override void SetClientAddress(string address)
        {
            m_clientAddress = address;
        }

        /// <summary>
        /// Gets which address the client will connect to.
        /// </summary>
        public override string GetClientAddress()
        {
            return m_clientAddress;
        }

        /// <summary>
        /// Sets which address the server will bind to.
        /// </summary>
        /// <param name="address"></param>
        public override void SetServerBindAddress(string address, IPAddressType addressType)
        {
            if (addressType == IPAddressType.IPv4)
                m_ipv4BindAddress = address;
            else
                m_ipv6BindAddress = address;
        }

        /// <summary>
        /// Gets which address the server will bind to.
        /// </summary>
        /// <param name="address"></param>
        public override string GetServerBindAddress(IPAddressType addressType)
        {
            if (addressType == IPAddressType.IPv4)
                return m_ipv4BindAddress;
            else
                return m_ipv6BindAddress;
        }

        /// <summary>
        /// Sets which port to use.
        /// </summary>
        /// <param name="port"></param>
        public override void SetPort(ushort port)
        {
            m_port = port;
        }

        /// <summary>
        /// Gets which port to use.
        /// </summary>
        /// <param name="port"></param>
        public override ushort GetPort()
        {
            return m_port;
        }

        #endregion

        #region Start and stop.

        public void SetHost(bool host)
        {
            IsHost = host;
        }

        /// <summary>
        /// Starts the local server or client using configured settings.
        /// </summary>
        /// <param name="server">True to start server.</param>
        public override bool StartConnection(bool server)
        {
            if (!CheckRequirement())
            {
                return false;
            }

            if (server)
            {
                m_role = RelayRole.SERVER_ROLE;

                m_state = LocalConnectionState.Starting;
                var args = new ServerConnectionStateArgs(LocalConnectionState.Starting,
                    base.Index);
                this.HandleServerConnectionState(args);
            }
            else
            {
                m_role = RelayRole.CLIENT_ROLE;

                m_state = LocalConnectionState.Starting;
                var args = new ClientConnectionStateArgs(LocalConnectionState.Starting,
                    base.Index);
                this.HandleClientConnectionState(args);
            }

            m_relayLayer?.Connect(m_Room.IP, m_Room.Port);
            // UpdateTimeout(); ???????
            return true;
        }

        /// <summary>
        /// Stops the local server or client.
        /// </summary>
        /// <param name="server">True to stop server.</param>
        public override bool StopConnection(bool server)
        {
            if (m_relayLayer == null || !m_relayLayer.IsConnected())
            {
                return true;
            }

            m_state = LocalConnectionState.Stopping;
            IsHost = false;

            if (server)
            {
                var args = new ServerConnectionStateArgs(LocalConnectionState.Stopped,
                    base.Index);
                this.HandleServerConnectionState(args);
            }
            else
            {
                var args = new ClientConnectionStateArgs(LocalConnectionState.Stopped,
                    base.Index);
                this.HandleClientConnectionState(args);
            }

            RelayEvent e = new RelayEvent()
            {
                LeaveRoomRequest = new LeaveRoomRequest()
            };

            m_relayLayer?.Send(e.ToByteArray());

            m_relayLayer?.Disconnect();
            m_state = LocalConnectionState.Stopped;
            m_role = RelayRole.UNKNOWN_ROLE;
            m_Room = new RelayRoom();
            m_internalCallbacks = new Dictionary<string, object>();

            return true;
        }

        /// <summary>
        /// Stops a remote client from the server, disconnecting the client.
        /// </summary>
        /// <param name="connectionId">ConnectionId of the client to disconnect.</param>
        /// <param name="immediately">True to abrutly stop the client socket. The technique used to accomplish immediate disconnects may vary depending on the transport.
        /// When not using immediate disconnects it's recommended to perform disconnects using the ServerManager rather than accessing the transport directly.
        /// </param>
        public override bool StopConnection(int connectionId, bool immediately)
        {
            Debug.LogFormat("Disconnect Player {0}", connectionId);
            RelayEvent e = new RelayEvent()
            {
                KickPlayerRequest = new KickPlayerRequest()
                {
                    TraceId = Guid.NewGuid().ToString(),
                    PlayerId = (uint)connectionId,
                    CustomMessage = "(FishNet) Server Stop Connection"
                }
            };
            m_relayLayer?.Send(e.ToByteArray());
            return true;
        }

        /// <summary>
        /// Stops both client and server.
        /// </summary>
        public override void Shutdown()
        {
            // Debug.Log("Shutdown");
            //
            // 注意：这里不能调用 OnTransportDisconnected()。
            // Shutdown 的语义是"停止/销毁传输层"，由 OnDestroy()（对象销毁）触发，
            // 并不是"与 Relay Server 的连接意外断开"。若走 OnTransportDisconnected，
            // host 侧会误发 OnHostDisconnected，且在 OnDestroy 时重复触发一次
            // （此时 m_role 仍是 SERVER_ROLE，因为本方法末尾才清角色）。
            // 因此这里只做静默清理：关闭连接层、复位状态与角色。
            m_relayLayer?.Shutdown();
            m_relayLayer = null;

            m_state = LocalConnectionState.Stopped;
            m_role = RelayRole.UNKNOWN_ROLE;

            //Stops client then server connections.
            // StopConnection(false);
            // StopConnection(true);
        }

        public void Disconnect()
        {
            // xxxx
        }

        #region Privates.

        /// <summary>
        /// Updates clients timeout values.
        /// </summary>
        private void UpdateTimeout()
        {
            //If server is running set timeout to max. This is for host only.
            //int timeout = (GetConnectionState(true) != LocalConnectionState.Stopped) ? MAX_TIMEOUT_SECONDS : _timeout;
            // int timeout = (Application.isEditor) ? MAX_TIMEOUT_SECONDS : _timeout;
            // _client.UpdateTimeout(timeout);
            // _server.UpdateTimeout(timeout);
        }

        #endregion

        #endregion

        #region Channels.

        /// <summary>
        /// If channelId is invalid then channelId becomes forced to reliable.
        /// </summary>
        /// <param name="channelId"></param>
        private void SanitizeChannel(ref byte channelId)
        {
            if (channelId < 0 || channelId >= TransportManager.CHANNEL_COUNT)
            {
                NetworkManager.LogWarning(
                    $"Channel of {channelId} is out of range of supported channels. Channel will be defaulted to reliable.");
                channelId = 0;
            }
        }

        /// <summary>
        /// Gets the MTU for a channel. This should take header size into consideration.
        /// For example, if MTU is 1200 and a packet header for this channel is 10 in size, this method should return 1190.
        /// </summary>
        /// <param name="channel"></param>
        /// <returns></returns>
        /// <remarks>
        /// m_unreliableMTU 默认 1023 是照抄 FishNet 自带 Tugboat 的 MAXIMUM_UDP_MTU，
        /// 那只是 LiteNetLib 的缓冲上限，并非我们 UTP 链路的能力上限。
        /// 我们的不可靠通道超过阈值会走 FragmentationPipelineStage 自动分片，
        /// 真实上限由 RelaySettings.UtpFragmentationCapacity 决定，因此此处应以实际能力返回。
        ///
        /// 但只对不可靠通道放开：可靠消息本身走 ReliableSequencedPipelineStage + 分段，
        /// 不依赖 MTU 表达能力；而对可靠通道返回大值会让 FishNet 的 PacketBundle
        /// 按该值预分配缓冲（见 Buffer.cs 的 ByteBuffer(_maximumTransportUnit)），
        /// 每连接平白多占上百 KB，属于无收益的内存放大。
        /// </remarks>
        public override int GetMTU(byte channel)
        {
            // 可靠通道维持原值：不解锁能力，也避免 PacketBundle 无谓地按大 MTU 预分配
            if (channel != (byte)FishNetChannel.Unreliable)
                return m_unreliableMTU;

            // 不可靠通道返回底层实际能力（UTP 走分片；KCP 仍受其自身上限约束）
            return m_relayLayer != null
                ? m_relayLayer.GetMaxPacketSize(Channel.Unreliable)
                : m_unreliableMTU;
        }

        #endregion

        #region Editor.

#if UNITY_EDITOR
        private void OnValidate()
        {
            int MINIMUM_UDP_MTU = 576;
            var MAXIMUM_UDP_MTU = 1023;

            if (m_unreliableMTU < 0)
                m_unreliableMTU = MINIMUM_UDP_MTU;
            else if (m_unreliableMTU > MAXIMUM_UDP_MTU)
                m_unreliableMTU = MAXIMUM_UDP_MTU;
        }
#endif

        #endregion


        #region RelayProperties.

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

        public void OnTransportConnected()
        {
            Debug.Log("On Transport Connected");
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
                    GameType = GameType.Fishnet,
                    HeartbeatTimeout = m_timeout
                }
            };

            m_relayLayer?.Send(e.ToByteArray());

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

            // 先取角色快照再分发：本方法由连接层的异步回调触发
            // （kcp2k 在后续 Tick 收尾）。而 StopConnection(bool) 内部会先
            // 把 m_role 置为 UNKNOWN_ROLE，若回调恰好排在它之后，直接读 m_role
            // 会两个分支都进不去，导致 OnHostDisconnected 丢失、StopConnection
            // 参数判错。因此先取快照，后续统一使用 roleAtDisconnect。
            //
            // 注意：Shutdown() 不再调用本方法 —— 那是"停止/销毁传输层"而非
            // "与 Relay Server 断开"，走这里会让 host 在 OnDestroy 时误发通知。
            RelayRole roleAtDisconnect = m_role;

            // Host（Server 侧）与 Relay Server 断开时额外通知游戏。
            // FishNet 的 StopConnection 在本方法末尾执行，这里先给出语义明确的回调，
            // 便于游戏在 FishNet 的连接状态变化之外做自己的收尾。
            if (roleAtDisconnect == RelayRole.SERVER_ROLE)
            {
                // 措辞说明：本回调由连接层异步触发，到达时 m_Room 可能已被
                // StopConnection() 重置为空实例（ID 仍在，IP/Port 已是默认值）。
                // 此时若照常输出 "ip: , port: 0" 会误导排查方向，
                // 因此只在地址确实有效时才附带，否则只给房间号。
                string reason = string.IsNullOrEmpty(m_Room?.IP)
                    ? string.Format("relay server disconnected for host, room: {0}", m_Room?.ID)
                    : string.Format("relay server disconnected for host, room: {0}, ip: {1}, port: {2}",
                        m_Room.ID, m_Room.IP, m_Room.Port);
                Debug.LogWarning("[SyncRelay] " + reason);
                m_callbacks?.OnHostDisconnectedCallback?.Invoke(reason);
            }

            StopConnection(roleAtDisconnect == RelayRole.SERVER_ROLE ? true : false);
        }

        public void OnDispatchEvent(RelayEvent e, Channel channel)
        {
            if (e != null)
            {
                if (m_role == RelayRole.SERVER_ROLE)
                {
                    OnServerEvent(e, channel);
                }
                else if (m_role == RelayRole.CLIENT_ROLE)
                {
                    OnClientEvent(e, channel);
                }
            }
        }

        public void OnServerEvent(RelayEvent e, Channel channel)
        {
            // 做dispatch处理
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
                        m_ServerTransportId = r.MasterClientId;
                        m_Player.TransportId = r.Id;

                        Debug.LogFormat("Server Transport ID {0}", m_ServerTransportId);

                        if (r.MasterClientId != r.Id)
                        {
                            Debug.LogWarning("Not Master ?");
                        }

                        m_state = LocalConnectionState.Started;
                        var args = new ServerConnectionStateArgs(LocalConnectionState.Started,
                            base.Index);

                        this.HandleServerConnectionState(args);

                        m_callbacks.OnConnectToRelayServerCallback?.Invoke(r.Code, m_Room);

                        if (IsHost)
                        {
                            // Debug.LogFormat("Host Client Transport ID {0}", m_ServerTransportId);
                            var args1 = new RemoteConnectionStateArgs(RemoteConnectionState.Started,
                                (int)m_ServerTransportId,
                                base.Index);
                            this.HandleRemoteConnectionState(args1);

                            var args2 = new ClientConnectionStateArgs(LocalConnectionState.Started,
                                base.Index);
                            this.HandleClientConnectionState(args2);
                        }
                    }
                    else
                    {
                        Debug.LogFormat("Connect Fail:{0} ", r.Code);
                        m_callbacks.OnConnectToRelayServerCallback?.Invoke(r.Code, null);
                        StopConnection(true);
                    }

                    break;
                }
                case RelayEvent.ContentOneofCase.PlayerEnteredRoomEvent:
                {
                    PlayerEnteredRoomEvent r = e.PlayerEnteredRoomEvent;
                    if (r.Player != null)
                    {
                        m_Room.AddPlayer(r.Player);

                        Debug.LogFormat("Player Entered Room - Transport ID {0}", r.Player.Id);
                        var args = new RemoteConnectionStateArgs(RemoteConnectionState.Started, (int)r.Player.Id,
                            base.Index);
                        this.HandleRemoteConnectionState(args);
                        m_callbacks.OnPlayerEnterRoom?.Invoke(m_Room.GetPlayer(r.Player.Id));
                    }
                    break;
                }
                case RelayEvent.ContentOneofCase.PlayerLeftRoomEvent:
                {
                    PlayerLeftRoomEvent r = e.PlayerLeftRoomEvent;
                    if (r.Player != null)
                    {
                        m_callbacks.OnPlayerLeaveRoom?.Invoke(m_Room.GetPlayer(r.Player.Id));
                        m_Room.RemovePlayer(r.Player);

                        var args = new RemoteConnectionStateArgs(RemoteConnectionState.Stopped, (int)r.Player.Id,
                            base.Index);
                        this.HandleRemoteConnectionState(args);
                    }
                    // Debug.LogFormat("senderId: {0}, disconnected", r.Player.Id);
                    break;
                }
                case RelayEvent.ContentOneofCase.ReceivedMessage:
                {
                    ReceivedMessage r = e.ReceivedMessage;

                    ArraySegment<byte> seg = new ArraySegment<byte>(r.Data.ToByteArray());
                    uint senderId = r.SenderId;

                    // Debug.LogFormat("Server Receive Message from {0} with Offset {1} and Length {2} with Channel {3}", senderId, seg.Offset, seg.Count, channel);
                    var args = new ServerReceivedDataArgs(seg, FishNetChannel.Reliable, (int)senderId, base.Index);
                    this.HandleServerReceivedDataArgs(args);
                    break;
                }
                case RelayEvent.ContentOneofCase.UnreliableReceivedMessage:
                {
                    UnreliableReceivedMessage r = e.UnreliableReceivedMessage;

                    ArraySegment<byte> seg = new ArraySegment<byte>(r.Data.ToByteArray());
                    uint senderId = r.SenderId;

                    // Debug.LogFormat("Server Receive Unreliable Message from {0} with Channel {1}", senderId, channel);
                    var args = new ServerReceivedDataArgs(seg, FishNetChannel.Unreliable, (int)senderId, base.Index);
                    this.HandleServerReceivedDataArgs(args);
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
                    StopConnection(true);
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

                    m_relayLayer?.Send(ee.ToByteArray());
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
                    if (r.Player != null)
                    {
                        Debug.LogFormat("Update Player {0} : {1}", r.Player.Id, r.Player);
                        m_Player.Update(r.Player);
                        m_Room.UpdatePlayer(r.Player);
                        m_callbacks.OnPlayerInfoUpdateCallback?.Invoke(m_Room.GetPlayer(r.Player.Id));
                    }
                    break;
                }
                case RelayEvent.ContentOneofCase.UpdatePlayerResponse:
                {
                    UpdatePlayerResponse r = e.UpdatePlayerResponse;
                    if (r.Player != null)
                    {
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
                case RelayEvent.ContentOneofCase.LeaveRoomResponse:
                {
                    Debug.Log("receive a leave room response ack");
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

                    m_relayLayer?.Send(ee.ToByteArray());
                    break;
                }
                case RelayEvent.ContentOneofCase.SyncRttEvent:
                {
                    SyncRttEvent r = e.SyncRttEvent;

                    m_playerRtts.Clear();

                    for (int i = 0; i < r.PlayerIds.Count; i++)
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

        public void OnClientEvent(RelayEvent e, Channel channel)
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
                        m_ServerTransportId = r.MasterClientId;
                        m_Player.TransportId = r.Id;
                        // m_transportId = r.Id;
                        m_state = LocalConnectionState.Started;
                        // Debug.LogFormat("Connect Successfully As Client");
                        Debug.LogFormat("Client Transport ID - {0}", r.Id);

                        m_callbacks.OnConnectToRelayServerCallback?.Invoke(r.Code, m_Room);
                        var args = new ClientConnectionStateArgs(LocalConnectionState.Started,
                            base.Index);
                        this.HandleClientConnectionState(args);
                    }
                    else
                    {
                        Debug.LogFormat("Connect Fail:{0} As Client", r.Code);
                        m_callbacks.OnConnectToRelayServerCallback?.Invoke(r.Code, m_Room);
                        StopConnection(false);

                        // this.OnClientDisconnected();
                    }

                    break;
                }
                case RelayEvent.ContentOneofCase.ReceivedMessage:
                {
                    ReceivedMessage r = e.ReceivedMessage;
                    ArraySegment<byte> seg = new ArraySegment<byte>(r.Data.ToByteArray());

                    var args = new ClientReceivedDataArgs(seg, FishNetChannel.Reliable, base.Index);
                    this.HandleClientReceivedDataArgs(args);

                    // Debug.LogFormat("Client Receive Reliable Message from {0} with Channel {1}", r.SenderId, channel);
                    // Debug.LogFormat("client receive a message, data-size: {0}", r.Data.Length);
                    break;
                }
                case RelayEvent.ContentOneofCase.UnreliableReceivedMessage:
                {
                    UnreliableReceivedMessage r = e.UnreliableReceivedMessage;

                    ArraySegment<byte> seg = new ArraySegment<byte>(r.Data.ToByteArray());
                    uint senderId = r.SenderId;

                    // Debug.LogFormat("Client Receive Unreliable Message from {0} with Channel {1}", senderId, channel);
                    var args = new ClientReceivedDataArgs(seg, FishNetChannel.Unreliable, base.Index);
                    this.HandleClientReceivedDataArgs(args);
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
                    StopConnection(false);
                    break;
                }
                case RelayEvent.ContentOneofCase.PlayerEnteredRoomEvent:
                {
                    PlayerEnteredRoomEvent r = e.PlayerEnteredRoomEvent;
                    if (r.Player != null)
                    {
                        m_Room.AddPlayer(r.Player);
                        m_callbacks.OnPlayerEnterRoom?.Invoke(m_Room.GetPlayer(r.Player.Id));
                    }
                    break;
                }
                case RelayEvent.ContentOneofCase.PlayerLeftRoomEvent:
                {
                    PlayerLeftRoomEvent r = e.PlayerLeftRoomEvent;
                    if (r.Player == null)
                    {
                        break;
                    }

                    m_callbacks.OnPlayerLeaveRoom?.Invoke(m_Room.GetPlayer(r.Player.Id));
                    m_Room.RemovePlayer(r.Player);

                    if (r.Player.Id == m_ServerTransportId)
                    {
                        // 房主离开。注册了 OnMasterClientMigrateCallback 时交由游戏
                        // 接管（不清理）；否则视为房间解散：走 StopConnection(false)
                        // 完整清理会话（补 leave + 断层）。FishNet 客户端断开通知
                        // 仍恰好一次 —— StopConnection 内部会发
                        // ClientConnectionState.Stopped，与原先行为一致
                        if (m_callbacks.OnMasterClientMigrateCallback == null)
                        {
                            StopConnection(false);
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
                case RelayEvent.ContentOneofCase.TellRttResponse:
                {
                    TellRttResponse r = e.TellRttResponse;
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
                    if (r.Player != null)
                    {
                        Debug.LogFormat("Update Player {0} : {1}", r.Player.Id, r.Player);
                        m_Player.Update(r.Player);
                        m_Room.UpdatePlayer(r.Player);
                        m_callbacks.OnPlayerInfoUpdateCallback?.Invoke(m_Room.GetPlayer(r.Player.Id));
                    }
                    break;
                }
                case RelayEvent.ContentOneofCase.UpdatePlayerResponse:
                {
                    UpdatePlayerResponse r = e.UpdatePlayerResponse;
                    if (r.Player != null)
                    {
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
                case RelayEvent.ContentOneofCase.LeaveRoomResponse:
                {
                    Debug.Log("receive a leave room response ack");
                    break;
                }
                case RelayEvent.ContentOneofCase.FetchTimestampResponse:
                {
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

                    m_relayLayer?.Send(ee.ToByteArray());
                    break;
                }
                case RelayEvent.ContentOneofCase.SyncRttEvent:
                {
                    SyncRttEvent r = e.SyncRttEvent;

                    m_playerRtts.Clear();

                    for (int i = 0; i < r.PlayerIds.Count; i++)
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
            m_relayLayer?.Send(e.ToByteArray());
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
            m_relayLayer?.Send(e.ToByteArray());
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

        public Dictionary<uint, ulong> GetAllPlayerRtts()
        {
            return m_playerRtts;
        }

        // 更新玩家信息
        // 仅支持通过 TransportId 更新 Name/Properties ( ID和TransportId不支持更新 )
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
            m_relayLayer?.Send(e.ToByteArray());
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
            m_relayLayer?.Send(e.ToByteArray());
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
            m_relayLayer?.Send(e.ToByteArray());
        }

        public void SetHeartbeat(uint seconds, Action<uint> callback = null)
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
            m_relayLayer?.Send(e.ToByteArray());
            SetInitHeartbeatTimeout(seconds);

            if (callback != null)
            {
                m_internalCallbacks.Add(traceId, callback);
            }
        }

        public void SetInitHeartbeatTimeout(uint seconds)
        {
            if (seconds >= 1 && seconds <= 600)
            {
                m_timeout = (ushort)seconds;
            }
            else
            {
                Debug.LogError("timeout must be in range [1, 600]");
            }
        }

        public void Pause()
        {
            m_relayLayer?.Pause();
        }

        public void UnPause()
        {
            m_relayLayer?.UnPause();
        }

        #endregion
    }
}
#endif