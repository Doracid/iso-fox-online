using System.Collections.Generic;
using UnityEngine;
using RelayPlayer = Unity.Sync.Relay.Model.RelayPlayer;
using TransportRoom = Unity.Sync.Relay.Message.RelayRoom;
using TransportPlayer = Unity.Sync.Relay.Message.RelayPlayer;

namespace Unity.Sync.Relay
{
    public class RelayUtils
    {
        public static string FeatureRtt = "RttEnabled";
        public static string FeatureEnabled = "1";
        public static string FeatureDisabled = "0";
        
        public static RelayPlayer ConvertTransportPlayerToRelayPlayer(TransportPlayer player)
        {
            RelayPlayer p = new RelayPlayer();

            p.Name = player.Name;
            p.ID = player.UniqueId;
            p.TransportId = player.Id;
            
            p.Properties = new Dictionary<string, string>();
            foreach (var item in player.Properties)
            {
                p.Properties.Add(item.Key, item.Value);
            }

            return p;
        }

        public static void DebugModeLog(string msg)
        {
#if DEVELOPMENT_BUILD || UNITY_EDITOR
            if (RelaySettings.DebugMode)
            {
                Debug.Log(msg);
            }
#endif
        }
    }
}