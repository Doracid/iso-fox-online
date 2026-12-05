using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Authentication;
using NativeWebSocket;
using Unity.Sync.Relay.Message;
using Unity.Sync.Relay.Model;
using UnityEngine;

namespace Unity.Sync.Relay.Transport
{
    
    public class RelayWebsocketLayer : RelayLayer
    {
        public const string Scheme = "websocekt";
        
        private WebSocket client;
        
        private IOBuffer _ioBuffer;
        
        public RelayWebsocketLayer(
            Action OnConnectedCallback,
            Action<RelayEvent, Channel> OnDispatchEvent,
            Action OnDisconnectedCallback,
            uint timeout
        ) : base(OnConnectedCallback, OnDispatchEvent, OnDisconnectedCallback, timeout)
        {
        }
        
        public override bool Available()
        {
            return true;
        }

        public override async void Connect(string ip, ushort port)
        {
            Dictionary<string, string> headers = new Dictionary<string, string>();
            string uri = string.Format("ws://{0}:{1}/room/ws", ip, port);
            
            if (RelaySettings.TransportType == RelayTransportType.WebSocketSecure)
            {
                uri = $"{RelaySettings.WebsocketProxy}/room/ws?ip={ip}&port={port}" ;
            }
            
            Debug.Log("connect to uri: " + uri);

            client = new WebSocket(uri, headers);
            _ioBuffer = new IOBuffer();
            
            client.OnOpen += () =>
            {
                Debug.Log("Connection open!");
                OnConnectedCallback?.Invoke();
            };

            client.OnError += (e) =>
            {
                // 这边需要加相关的操作
                Debug.Log("Websocket Error! " + e);
                this.Disconnect();
                // OnDisconnectedCallback.Invoke();
            };

            client.OnClose += (e) =>
            {
                Debug.Log("Connection closed!");
                OnDisconnectedCallback?.Invoke();
                this.Shutdown();
            };

            client.OnMessage += (bytes) =>
            {
                if (client.State == WebSocketState.Open)
                {
                    List<RelayEvent> evts = _ioBuffer.read(bytes, bytes.Length);
                    foreach (RelayEvent e in evts)
                    {
                        OnDispatchEvent?.Invoke(e, Channel.Reliable);
                    }
                }
            };
            
            await client.Connect();
        }

        public override void Update()
        {
            IterateIncoming();
            IterateOutgoing();
        }

        public override void Disconnect()
        {
            client?.Close();
            _ioBuffer?.Dispose();
        }
        
        public override void Send(byte[] data, Channel channel)
        {
            if (client != null && client.State == WebSocketState.Open)
            {
                byte[] seg = RelayBaseHeader.SendMessageWithoutLimit(data);
                client.Send(seg);
            }
        }
        
        public override bool IsConnected()
        {
            return client != null && client.State == WebSocketState.Open;
        }
        
        public string ServerGetClientAddress(int connectionId)
        {
            Debug.Log("call ServerGetClientAddress");
            return "0.0.0.0:0000";
        }
        
        public override int GetMaxPacketSize(Channel channel = Channel.Reliable)
        {
            return 16 * 1024;
        }
        
        public override void IterateIncoming()
        {
#if !UNITY_WEBGL || UNITY_EDITOR
            client?.DispatchMessageQueue();
#endif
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
            Debug.Log("websocket transport shutdown");
            client?.Close();
            client = null;
            _ioBuffer?.Dispose();
            _ioBuffer = null;
        }

    }
}