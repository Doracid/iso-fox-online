using System;
using System.Collections.Generic;
using System.Net;
using Google.Protobuf;
using kcp2k;
using Unity.Collections;
using Unity.Sync.Relay.Message;
using UnityEngine;
using UnityEngine.Serialization;

namespace Unity.Sync.Relay.Transport
{
    public class RelayKcpLayer : RelayLayer
    { 
        public const string Scheme = "kcp";
        
        KcpClient client;
        
        private IOBuffer _ioBuffer;
        
        public bool NoDelay = true;

        public uint Interval = 10;

        public int Timeout = 30000;

        public int FastResend = 2;

        public bool CongestionWindow = false; // KCP 'NoCongestionWindow' is false by default. here we negate it for ease of use.

        public uint SendWindowSize = 4096; //Kcp.WND_SND; 32 by default. Mirror sends a lot, so we need a lot more.

        public uint ReceiveWindowSize = 4096; //Kcp.WND_RCV; 128 by default. Mirror sends a lot, so we need a lot more.
        
        public RelayKcpLayer(
            Action OnConnectedCallback,
            Action<RelayEvent, Channel> OnDispatchEvent,
            Action OnDisconnectedCallback,
            uint timeout
        ) : base(OnConnectedCallback, OnDispatchEvent, OnDisconnectedCallback, timeout)
        {
        }
        
        public override bool Available()
        {
            // 平台和协议之间的支持程度, support
            // Debug.Log("call available");
#if (UOS_WEIXINMINIGAME || MINIGAME_SUBPLATFORM_WEIXIN) || (UOS_DOUYINMINIGAME || MINIGAME_SUBPLATFORM_DOUYIN) || UNITY_EDITOR
            return true;
#else
            return Application.platform != RuntimePlatform.WebGLPlayer;
#endif
        }

        public override void Connect(string ip, ushort port)
        {
            _ioBuffer = new IOBuffer();
            Timeout = RelayTimeout > Timeout ? (int)RelayTimeout : Timeout;

            var config = new KcpConfig(NoDelay: NoDelay, Interval: Interval, FastResend: FastResend,
                CongestionWindow: CongestionWindow, SendWindowSize: SendWindowSize,
                ReceiveWindowSize: ReceiveWindowSize, Timeout: Timeout);
            
            client = new KcpClient(
                () =>
                {
                    Debug.Log("connected to relay server");
                    OnConnectedCallback.Invoke();
                },
                (message, channel) =>
                {
                    byte[] bytes = message.ToArray();
                    List<RelayEvent> evts = _ioBuffer.read(bytes, bytes.Length);
                    foreach (RelayEvent e in evts)
                    {
                        OnDispatchEvent?.Invoke(e, Channel.Reliable);
                    }
                },
                () =>
                {
                    // TODO，需要再次确认逻辑
                    Debug.Log("connection layer, ack close!");
                    OnDisconnectedCallback?.Invoke();
                },
                (code, msg) =>
                {
                    Debug.Log($"Error {code} - {msg}");
                    // OnDisconnectedCallback?.Invoke();
                },
                config);
            
            client.Connect(ip, port);
            // role = RelayRole.CLIENT_ROLE;
        }
        
        public override void Disconnect()
        {
            client?.Disconnect();
            _ioBuffer?.Dispose();
        }

        public override void Send(byte[] data, Channel channel)
        {
            byte[] res = RelayBaseHeader.SendMessageWithoutLimit(data);
            var seg = new ArraySegment<byte>(res);
            client.Send(seg, KcpChannel.Reliable);
        }

        public override bool IsConnected()
        {
            return client != null;
        }
        
        public string ServerGetClientAddress(int connectionId)
        {
            Debug.Log("call ServerGetClientAddress");
            return "0.0.0.0:0000";
        }
        
        /// <summary>
        /// 单包上限。Mirror 在 NetworkConnection.ValidatePacketSize 中按消息声明的 channelId
        /// 调用本方法，校验发生在 SDK 分流之前，因此即使上层最终统一按可靠发送，
        /// 声明为 Unreliable 的消息也受不可靠上限约束。
        /// KCP 的不可靠通道不分片，上限受 MTU 限制：1200 - 1(CHANNEL_HEADER) = 1199 字节；
        /// 可靠通道走 KCP 的 FRG 分片，(1200-24-1)*(255-1)-1 ≈ 291KB。
        /// 需要更大或真正不重传的不可靠消息，请改用 UTP。
        /// </summary>
        public override int GetMaxPacketSize(Channel channel = Channel.Reliable)
        {
            switch (channel)
            {
                case Channel.Unreliable:
                    return KcpPeer.UnreliableMaxMessageSize(Kcp.MTU_DEF);
                default:
                    return KcpPeer.ReliableMaxMessageSize(Kcp.MTU_DEF, ReceiveWindowSize);
            }
        }
        public override void Update()
        {
            client?.Tick();
        }
        

        public override void IterateIncoming()
        {
            client?.TickIncoming();
        }

        public override void IterateOutgoing()
        {
            client?.TickOutgoing();
        }
        
        public override void Pause()
        {
            // client?.Pause();
        }

        public override void UnPause()
        {
            // client?.Unpause();
        }
        
        public override void Shutdown()
        {
            // throw new NotImplementedException();
            // Debug.Log("kcp transport shutdown");
            OnDisconnectedCallback = null;
            try
            {
                client?.Disconnect();
                _ioBuffer?.Dispose();
            } catch (Exception e)
            {
                Debug.LogError($"kcp transport shut down error: {e}");
            }
            
            client = null;
            _ioBuffer = null;
        }

        // public override void OnApplicationQuit()
        // {
        //     base.OnApplicationQuit();
        // }
    }
}