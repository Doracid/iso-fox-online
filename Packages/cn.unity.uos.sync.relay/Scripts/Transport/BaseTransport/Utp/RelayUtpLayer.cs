using System;
using System.Collections.Generic;
using Google.Protobuf;
using Unity.Collections;
using Unity.Networking.Transport;
using Unity.Networking.Transport.Error;
using Unity.Networking.Transport.Utilities;
using Unity.Sync.Relay.Message;
using UnityEngine;
using UnityEngine.UIElements;

#if UTP_TRANSPORT_2_0_ABOVE
using NetworkEndPoint = Unity.Networking.Transport.NetworkEndpoint;
#endif

namespace Unity.Sync.Relay.Transport
{
    public class RelayUtpLayer : RelayLayer
    {
        public const string Scheme = "utp";
        
        private RelayUtpIoBuffer _utpIoBuffer = new RelayUtpIoBuffer();
        
        private NetworkSettings m_networkSetting;
        private NetworkDriver m_Driver;
        private NetworkPipeline m_reliablePipeline;
        private NetworkPipeline m_unreliablePipeline;
        private NetworkPipeline m_fragmentPipeline;
        private NetworkEndPoint m_networkEndpoint;
        private NetworkConnection m_Connection;

        // 每次 Connect() 时固化的分片容量。NetworkDriver.Create 后不可变；若实时读 RelaySettings，
        // 运行期改配置会导致 GetMaxPacketSize 与实际管线容量不符（EndSend 返回 -4 静默丢包）。
        private int m_fragCapacity = RelaySettings.UtpFragmentationCapacity;

        // 同理固化免分片阈值，保证判定口径一致。
        private int m_noFragmentSize = RelaySettings.UtpUnreliableNoFragmentSize;

        // 服务端约定：pipelineId == 1 为可靠，其余走不可靠（2=小包，3=分片）。
        // id 由 CreatePipeline 调用顺序决定，必须严格对齐。
        private const byte ReliablePipelineId = 1;
        private const byte UnreliablePipelineId = 2;
        private const int FragmentPipelineId = 3;
        
        // private RelayConnectionStatus _status = RelayConnectionStatus.Init;
        
        private Queue<byte[]> m_Data = new Queue<byte[]>();

        public RelayUtpLayer(
            Action OnConnectedCallback,
            Action<RelayEvent, Channel> OnDispatchEvent,
            Action OnDisconnectedCallback,
            uint timeout
        ) : base(OnConnectedCallback, OnDispatchEvent, OnDisconnectedCallback, timeout)
        {
        }

        public void CreateNetworkSettings()
        {
            // disconnectTimeoutMS
            m_networkSetting = new NetworkSettings();
            m_networkSetting.WithNetworkConfigParameters(
                maxConnectAttempts: NetworkParameterConstants.MaxConnectAttempts,
                connectTimeoutMS: NetworkParameterConstants.ConnectTimeoutMS,
                disconnectTimeoutMS: NetworkParameterConstants.DisconnectTimeoutMS,
                heartbeatTimeoutMS: NetworkParameterConstants.HeartbeatTimeoutMS,
#if UTP_TRANSPORT_2_0_ABOVE && !UNITY_WEBGL
                // Iso Fox Online: Unity Transport 2.x configures packet queues on NetworkConfigParameter.
                receiveQueueCapacity: RelaySettings.UtpQueueCapacity,
                sendQueueCapacity: RelaySettings.UtpQueueCapacity,
#endif
                maxFrameTimeMS: 100);

#if !UTP_TRANSPORT_2_0_ABOVE && !UNITY_WEBGL
            m_networkSetting.WithBaselibNetworkInterfaceParameters(
                receiveQueueCapacity: RelaySettings.UtpQueueCapacity,
                sendQueueCapacity: RelaySettings.UtpQueueCapacity);
#endif

            // 分片管线容量。UT 的合法区间为 (0, 1472*16383)，越界会让 NetworkDriver.Create 抛出
            // 无上下文的 ArgumentException，故先校验以便错误直接指向配置项。
            var fragCapacity = Mathf.Max(RelaySettings.UtpFragmentationCapacity,
                RelaySettings.UtpUnreliableNoFragmentSize);

            const int utMaxPayloadCapacity = 1472 * 16383;   // NetworkParameterConstants.AbsoluteMaxMessageSize * (0xFFFF >> 2)
            if (fragCapacity >= utMaxPayloadCapacity)
            {
                Debug.LogError($"[RelayUtpLayer] RelaySettings.UtpFragmentationCapacity={RelaySettings.UtpFragmentationCapacity} " +
                               $"超出 Unity Transport 允许的最大值 {utMaxPayloadCapacity}，已回退为该上限的一半。" +
                               $"请把分片容量控制在 {RecommendedMaxFragmentationCapacity} 以内。");
                fragCapacity = utMaxPayloadCapacity / 2;
            }
            else if (fragCapacity > RecommendedMaxFragmentationCapacity)
            {
                // 超过推荐值时 UT 可能在发送时返回 NetworkPacketOverflow 并静默丢包。
                Debug.LogWarning($"[RelayUtpLayer] RelaySettings.UtpFragmentationCapacity={RelaySettings.UtpFragmentationCapacity} " +
                                 $"超过推荐上限 {RecommendedMaxFragmentationCapacity}（256KB）。" +
                                 $"实测超过约 488KB 后大包会在 EndSend 返回 -4 并被丢弃，请谨慎使用。");
            }

            m_networkSetting.WithFragmentationStageParameters(payloadCapacity: fragCapacity);

            // 固化后再创建 driver，此后 GetMaxPacketSize 以固化值为准。
            m_fragCapacity = fragCapacity;
            m_noFragmentSize = RelaySettings.UtpUnreliableNoFragmentSize;

            m_Driver = NetworkDriver.Create(m_networkSetting);

            // 顺序不可调整：PipelineId 按 CreatePipeline 次序从 1 递增，服务端按
            // "1=可靠、2=小包不可靠、3=分片不可靠" 分发，错位会让可靠业务被当不可靠丢弃。
            m_reliablePipeline = m_Driver.CreatePipeline(typeof(ReliableSequencedPipelineStage));
            m_unreliablePipeline = m_Driver.CreatePipeline(typeof(NullPipelineStage));
            m_fragmentPipeline = m_Driver.CreatePipeline(typeof(FragmentationPipelineStage));

            VerifyPipelineIds();

            _utpIoBuffer = new RelayUtpIoBuffer();
        }

        // 服务端按固定约定解释 pipeline id，一旦有人重排管线会表现为"可靠消息静默丢失"，故启动时自检。
        // NetworkPipeline.Id 是 internal，公开途径中只有 GetHashCode() 返回该 id。
        private void VerifyPipelineIds()
        {
            var reliableId = m_reliablePipeline.GetHashCode();
            var unreliableId = m_unreliablePipeline.GetHashCode();
            var fragmentId = m_fragmentPipeline.GetHashCode();

            if (reliableId == ReliablePipelineId &&
                unreliableId == UnreliablePipelineId &&
                fragmentId == FragmentPipelineId)
            {
                return;
            }

            Debug.LogError(
                $"[RelayUtpLayer] pipeline id mismatch, server contract expects " +
                $"reliable={ReliablePipelineId}, unreliable={UnreliablePipelineId}, fragment={FragmentPipelineId}, " +
                $"actual reliable={reliableId}, unreliable={unreliableId}, fragment={fragmentId}. " +
                "Message routing will be wrong.");
        }

        public override bool Available()
        {
            // 平台和协议之间的支持程度, support
            // 如果这边支持kcp
            return Application.platform != RuntimePlatform.WebGLPlayer;
        }

        public override void Connect(string socketIP, ushort socketPort)
        {
            CreateNetworkSettings();
            m_Connection = default(NetworkConnection);
            m_networkEndpoint = ParseNetworkEndpoint(socketIP, socketPort);

            m_Connection = m_Driver.Connect(m_networkEndpoint);
        }

        public override void Disconnect()
        {
            if (m_Driver.IsCreated)
            {
                ProcessSend();
                m_Driver.ScheduleUpdate().Complete();
                m_Driver.Disconnect(m_Connection);
            }
            
            m_Connection = default(NetworkConnection);
            m_Driver.Dispose();
            _utpIoBuffer.Dispose();

            // this._status = RelayConnectionStatus.Closed;
            OnDisconnectedCallback?.Invoke();
        }
        
        public override void Update()
        {
            m_Driver.ScheduleUpdate().Complete();
            if (!IsConnected())
            {
                return;
            }

            NetworkPipeline pipeline;
            DataStreamReader stream;
            NetworkEvent.Type cmd;
            
            while ((cmd = m_Connection.PopEvent(m_Driver, out stream, out pipeline)) != NetworkEvent.Type.Empty)
            {
                if (cmd == NetworkEvent.Type.Connect)
                {
                    // Connect/Disconnect 事件不携带数据，pipeline 为 default(Null, id=0)，
                    // 因此不能在此处判定通道，否则会触发 "unexpected pipeline id 0" 告警。
                    Debug.Log("We are now connected to the server");
                    // _status = RelayConnectionStatus.Connected;
                    OnConnectedCallback?.Invoke();
                }
                else if (cmd == NetworkEvent.Type.Data)
                {
                    var channel = ResolveChannel(pipeline);

                    // *) 这边需要回调
                    List<RelayEvent> events = _utpIoBuffer.read(stream, channel);
                    for (int i = 0; i < events.Count; i++)
                    {
                        RelayEvent e = events[i];
                        OnDispatchEvent?.Invoke(e, channel);
                    }
                }
                else if (cmd == NetworkEvent.Type.Disconnect)
                {
                    Debug.Log("Client got disconnected from server");
                    // _status = RelayConnectionStatus.Closed;
                    m_Connection = default(NetworkConnection);
                    // 这边也需要回调下
                    OnDisconnectedCallback?.Invoke();
                }
                
                if (!IsConnected())
                {
                    break;
                }
            }
            
            ProcessSend();
        }

        /// <summary>
        /// 依据消息实际所在的 pipeline 判定通道。
        /// 分片管线（pipeline 3）同样属于不可靠语义，只是额外做了分片与重组。
        /// </summary>
        private Channel ResolveChannel(NetworkPipeline pipeline)
        {
            if (pipeline == m_reliablePipeline)
            {
                return Channel.Reliable;
            }

            if (pipeline == m_unreliablePipeline || pipeline == m_fragmentPipeline)
            {
                return Channel.Unreliable;
            }

            // 未知 pipeline：按不可靠处理，避免把非可靠数据误派发为可靠消息。
            Debug.LogWarning($"[RelayUtpLayer] unexpected pipeline id {pipeline.GetHashCode()}, treating as unreliable.");
            return Channel.Unreliable;
        }
        
        private void ProcessSend()
        {
            while (m_Data.Count > 0)
            {
                var result = m_Driver.BeginSend(m_reliablePipeline, m_Connection, out var writer);
                
                if (result != (int)StatusCode.Success)
                {
                    Debug.LogError($"Error begin sending message: {result}");
                    return;
                }

                var data = m_Data.Peek();
                NativeArray<byte> nativeArray = new NativeArray<byte>(data, Allocator.Temp);
                writer.WriteBytes(nativeArray);
                result = m_Driver.EndSend(writer);
                nativeArray.Dispose();
                
                if (result == data.Length)
                {
                    m_Data.Dequeue();
                }
                else
                {
                    if (result != (int)StatusCode.NetworkSendQueueFull)
                    {
                        m_Data.Dequeue();
                        Debug.LogError($"Error sending the message: {result}");
                    }
                    else
                    {
                        // Debug.LogError($"Network Send Queue Full");
                    }

                    return;
                }
            }
        }

        private static NetworkEndPoint ParseNetworkEndpoint(string ip, ushort port)
        {
            if (!NetworkEndPoint.TryParse(ip, port, out var endpoint))
            {
                Debug.LogError($"Invalid network endpoint: {ip}:{port}.");
                return default;
            }

            return endpoint;
        }

        public override void Send(byte[] bytes, Channel channel)
        {
            if (m_Connection == null)
            {
                Debug.Log("connection not create");
                return;
            }

            if (!m_Connection.IsCreated)
            {
                // Debug.Log("connection not create");
                return;
            }
            
            var pipeline = channel == Channel.Reliable ? m_reliablePipeline : m_unreliablePipeline;
            /*
            if (_status != RelayConnectionStatus.Connected)
            {
                return;
            }
            */

            // *) 主要调用这个, 不过这个要分段写, 
            RelayBaseHeader.SendMessage(bytes, (byte)channel, delegate(byte[] buf)
            {
                if (channel == Channel.Reliable)
                {
                    m_Data.Enqueue(buf);
                    return;
                }

                SendUnreliable(buf);
            });
        }

        /// <summary>
        /// 不可靠发送：小包走 NullPipelineStage，超过 m_noFragmentSize 的走 FragmentationPipelineStage 自动分片。
        /// 与服务端 UtpUnreliablePipelineManager.WriteMessage 的分流策略保持一致。
        /// </summary>
        private void SendUnreliable(byte[] buf)
        {
            var pipeline = buf.Length > m_noFragmentSize
                ? m_fragmentPipeline
                : m_unreliablePipeline;

            var beginResult = m_Driver.BeginSend(pipeline, m_Connection, out var writer);
            if (beginResult != (int)StatusCode.Success)
            {
                // 不可靠语义：发送失败直接丢弃，不重试。
                // NetworkPacketOverflow 表示超过分片容量，NetworkSendQueueFull 表示发送队列已满。
                if (beginResult == (int)StatusCode.NetworkSendQueueFull)
                {
                    if (RelaySettings.DebugMode)
                    {
                        Debug.LogWarning($"[RelayUtpLayer] unreliable send dropped, queue full, size={buf.Length}");
                    }
                }
                else
                {
                    Debug.LogWarning($"[RelayUtpLayer] unreliable send dropped, begin status={beginResult}, " +
                                     $"size={buf.Length}, capacity={m_fragCapacity}");
                }

                return;
            }

            using (var nativeArray = new NativeArray<byte>(buf, Allocator.Temp))
            {
                writer.WriteBytes(nativeArray);
            }

            var endResult = m_Driver.EndSend(writer);
            if (endResult < 0)
            {
                Debug.LogWarning($"[RelayUtpLayer] unreliable send failed, end status={endResult}, size={buf.Length}");
            }
        }

        public override bool IsConnected()
        {
            return m_Driver.IsCreated && m_Connection.IsCreated;
            // return _status == RelayConnectionStatus.Connected;
        }

        public override int GetMaxPacketSize(Channel channel = Channel.Reliable)
        {
            // 一律用固化的容量值：driver 创建后管线容量不可变，实时读配置会与实际不符。
            switch (channel)
            {
                // 可靠通道由 RelayBaseHeader.SendMessage 按 1024B 分段；不可靠通道超阈值走分片管线。
                // 两者都要扣掉协议开销：PayloadCapacity 约束的是序列化后的 RelayEvent 总字节数，
                // 直接当业务上限返回会让满额消息在 BeginSend 返回 -4 被丢弃。
                default:
                    return Mathf.Max(m_noFragmentSize, m_fragCapacity - RelayProtocolOverheadReserve);
            }
        }

        // GetMaxPacketSize 返回的是业务载荷上限，但实际进管线的是「Mirror 批次头 + 消息体 +
// protobuf 编码」，实测差值约 33B。留 256B 为长度前缀、压缩/加密留边界。
        private const int RelayProtocolOverheadReserve = 256;

        /// <summary>
        /// 分片容量的推荐上限（字节）。实测而非文档值：
        /// UT 在 Send 阶段需把整条消息拷进内部缓冲（SendCapacity = sizeof(FragContext) + PayloadCapacity），
        /// 实测 488KB~496KB 可用，512KB 时 EndSend 返回 -4 静默丢包；服务端重组上限约 988KB。
        /// 取 256KB：实测可用、约 2 倍余量、缓冲开销可控。
        /// </summary>
        public const int RecommendedMaxFragmentationCapacity = 256 * 1024;

        public override void IterateIncoming()
        {
            if (IsConnected())
            {
                this.Update();
            }
        }

        public override void IterateOutgoing()
        {
        }
        
        public override void Pause()
        {
            
        }

        public override void UnPause()
        {
            
        }

        public override void Shutdown()
        {
            // throw new NotImplementedException();
            Debug.Log("utp transport shutdown");
            if (m_Driver.IsCreated)
            {
                ProcessSend();
                m_Driver.ScheduleUpdate().Complete();
            }
            m_Driver.Dispose();
            _utpIoBuffer.Dispose();
        }
    }
}