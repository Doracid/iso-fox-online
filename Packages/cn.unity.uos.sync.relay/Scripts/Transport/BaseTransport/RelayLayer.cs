using System;
using Unity.Sync.Relay.Message;
using UnityEngine;

namespace Unity.Sync.Relay.Transport
{
    
    public enum Channel
    {
        Reliable,
        Unreliable
    }
    
    public abstract class RelayLayer
    {
        public uint RelayTimeout;
        
        public Action OnConnectedCallback;

        public Action<RelayEvent, Channel> OnDispatchEvent;

        public Action OnDisconnectedCallback;

        protected RelayLayer(Action onConnectedCallback,
            Action<RelayEvent, Channel> onDispatchEvent,
            Action onDisconnectedCallback,
            uint timeout)
        {
            OnConnectedCallback = onConnectedCallback;
            OnDispatchEvent = onDispatchEvent;
            OnDisconnectedCallback = onDisconnectedCallback;
            RelayTimeout = timeout * 1000;
        }

        public abstract bool Available();

        public abstract void Connect(string ip, ushort port);

        public abstract void Send(byte[] data, Channel channelId = Channel.Reliable);

        public abstract void Disconnect();
        
        public abstract bool IsConnected();

        public abstract void Update();

        public abstract void IterateIncoming();

        public abstract void IterateOutgoing();
        
        public abstract int GetMaxPacketSize(Channel channel = Channel.Reliable);
        
        public abstract void Pause();
        
        public abstract void UnPause();
        
        public abstract void Shutdown();

        // public override void OnApplicationQuit()
        // {
        //     base.OnApplicationQuit();
        // }
    }
}