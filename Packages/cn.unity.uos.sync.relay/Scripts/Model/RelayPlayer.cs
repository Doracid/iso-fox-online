using System;
using System.Collections.Generic;
using TransportPlayer = Unity.Sync.Relay.Message.RelayPlayer;

namespace Unity.Sync.Relay.Model
{    
    [Serializable]
    public class RelayPlayer
    {
        public string ID;

        public string Name;

        public uint TransportId;

        public Dictionary<string, string> Properties;
        
        public void Set(string id, string name)
        {
            ID = id;
            Name = name;
            Properties = new Dictionary<string, string>();
        }
        
        public void Set(string id, string name, Dictionary<string, string> properties)
        {
            ID = id;
            Name = name;
            Properties = properties;
        }
        
        public void Update(RelayPlayer newPlayer)
        {
            if (ID != newPlayer.ID)
            {
                return;
            }
            
            Name = newPlayer.Name;
            Properties = newPlayer.Properties;
        }
        
        public void Update(TransportPlayer transportPlayer)
        {
            var newPlayer = RelayUtils.ConvertTransportPlayerToRelayPlayer(transportPlayer);
            Update(newPlayer);
        }
    }
}