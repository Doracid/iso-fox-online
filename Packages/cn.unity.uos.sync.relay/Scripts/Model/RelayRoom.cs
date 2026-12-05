using System;
using System.Collections.Generic;
using Google.Protobuf.Collections;
using Newtonsoft.Json;
using Unity.Sync.Relay.Lobby;
using Unity.Sync.Relay.Message;
using UnityEngine;
using TransportPlayer = Unity.Sync.Relay.Message.RelayPlayer;


namespace Unity.Sync.Relay.Model
{
    [Serializable]
    public class RelayRoom
    {
        public string Name;

        public string NameSpace;

        public string ID;
        
        // Master Client 的 Transport ID
        public ulong MasterClientID;

        public Dictionary<uint, RelayPlayer> Players;

        public LobbyRoomStatus Status;

        public string IP;

        public ushort Port;
        
        public string JoinCode;

        public Dictionary<string, string> CustomProperties;
        
        public string RoomCode;
        
        public LobbyRoomVisibility Visibility;
        
        public int MaxPlayers;
        
        /// <summary>
        /// 使用 Matchmaking 创建房间时，该字段才会有值，代表匹配到该房间的所有玩家Id
        /// </summary>
        public List<string> MatchedPlayerIds {get; set;}

        public void Set(CreateRoomResponse resp)
        {
            Name = resp.Name;
            Status = resp.Status;
            ID = resp.RoomUuid;
            Port = LobbyUtility.ParsePort(resp.ServerInfo);
            IP = LobbyUtility.ParseIP(resp.ServerInfo);
            RoomCode = resp.RoomCode;
            Visibility = resp.Visibility;
            MaxPlayers = resp.MaxPlayers;
            MatchedPlayerIds = new List<string>();
            CustomProperties = new Dictionary<string, string>();
            
            ParseCustomProperties(resp.CustomProperties);
        }
        
        public void Set(QueryRoomResponse resp)
        {
            Name = resp.Name;
            Status = resp.Status;
            ID = resp.RoomUuid;
            Port = LobbyUtility.ParsePort(resp.ServerInfo);
            IP = LobbyUtility.ParseIP(resp.ServerInfo);
            RoomCode = resp.RoomCode;
            Visibility = resp.Visibility;
            MaxPlayers = resp.MaxPlayers;
            MatchedPlayerIds = new List<string>();
            CustomProperties = new Dictionary<string, string>();
            
            ParseCustomProperties(resp.CustomProperties);
        }

        public void Set(CreateOrJoinRoomResponse resp)
        {
            Name = resp.Name;
            Status = resp.Status;
            ID = resp.RoomUuid;
            Port = LobbyUtility.ParsePort(resp.ServerInfo);
            IP = LobbyUtility.ParseIP(resp.ServerInfo);
            JoinCode = resp.JoinCode;
            RoomCode = resp.RoomCode;
            Visibility = resp.Visibility;
            MaxPlayers = resp.MaxPlayers;
            MatchedPlayerIds = new List<string>();
            CustomProperties = new Dictionary<string, string>();

            ParseCustomProperties(resp.CustomProperties);
        }
        
        public void Set(QuickJoinResponse resp)
        {
            Name = resp.Name;
            Status = resp.Status;
            ID = resp.RoomUuid;
            Port = LobbyUtility.ParsePort(resp.ServerInfo);
            IP = LobbyUtility.ParseIP(resp.ServerInfo);
            RoomCode = resp.RoomCode;
            Visibility = resp.Visibility;
            MaxPlayers = (int)resp.MaxPlayers;
            MatchedPlayerIds = new List<string>();
            CustomProperties = new Dictionary<string, string>();
            
            ParseCustomProperties(resp.CustomProperties);
        }

        public void ParseCustomProperties(Dictionary<string, string> props)
        {
            if (props == null)
            {
                return;
            }
            
            CustomProperties = props;

            if (props.TryGetValue("match_properties", out var matchProperties))
            {
                try
                {
                    Debug.Log(matchProperties);
                    var teams = JsonConvert.DeserializeObject<List<Team>>(matchProperties);
                    foreach (var team in teams)
                    {
                        MatchedPlayerIds.AddRange(team.playerIds);
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarningFormat("parse match properties fail. ex: {0}", e);
                }
            }
        }

        public void UpdateJoinCode(String joinCode)
        {
            JoinCode = joinCode;
        }
        
        public void UpdateWithJoinRoomResponse(JoinRoomResponse resp)
        {
            MasterClientID = resp.MasterClientId;
            Players = new Dictionary<uint, RelayPlayer>();
            foreach (TransportPlayer player in resp.Players)
            {
                Players.Add(player.Id, RelayUtils.ConvertTransportPlayerToRelayPlayer(player));
            }

            CustomProperties = new Dictionary<string, string>();
            foreach (var item in resp.Room.Properties)
            {
                CustomProperties.Add(item.Key, item.Value);
            }
        }
        
        public void UpdateInfo(UpdateRoomEvent e)
        {
            if (!string.IsNullOrEmpty(e.Name))
            {
                Name = e.Name;
            }

            if (!string.IsNullOrEmpty(e.Status))
            {
                Status = LobbyRoomStatusHelper.Resolve(e.Status);
            }

            if (!string.IsNullOrEmpty(e.Visibility))
            {
                Visibility = LobbyRoomVisibilityHelper.Resolve(e.Visibility);
            }
            
            if (e.MaxPlayers != 0)
            {
                MaxPlayers = (int)e.MaxPlayers;
            }
        }

        public RelayPlayer GetPlayer(uint transportId)
        {
            if (!Players.ContainsKey(transportId))
            {
                Debug.LogErrorFormat("Player {0} Not In Room But Getting", transportId);
                return null;
            }

            return Players[transportId];
        }
        
        public void AddPlayer(TransportPlayer player)
        {
            if (Players.ContainsKey(player.Id))
            {
                Debug.LogErrorFormat("Player {0} Already In Room But Adding", player.Id);
                return;
            }
            
            Players.Add(player.Id, RelayUtils.ConvertTransportPlayerToRelayPlayer(player));
        }
        
        public void RemovePlayer(TransportPlayer player)
        {
            if (!Players.ContainsKey(player.Id))
            {
                Debug.LogErrorFormat("Player {0} Not In Room But Removing", player.Id);
                return;
            }
            Players.Remove(player.Id);
        }
        
        public void UpdatePlayer(TransportPlayer player)
        {
            if (!Players.ContainsKey(player.Id))
            {
                Debug.LogErrorFormat("Player {0} Not In Room But Updating", player.Id);
                return;
            }

            Players[player.Id] = RelayUtils.ConvertTransportPlayerToRelayPlayer(player);
        }
        
        public void UpdatePlayer(RelayPlayer player)
        {
            if (!Players.ContainsKey(player.TransportId))
            {
                Debug.LogErrorFormat("Player {0} Not In Room But Updating", player.TransportId);
                return;
            }

            Players[player.TransportId] = player;
        }

        public void UpdateCustomProperties(Dictionary<string, string> properties)
        {
            CustomProperties = properties;
        }
        
        public void UpdateCustomProperties(MapField<string, string> properties)
        {
            CustomProperties = new Dictionary<string, string>();
            foreach (var item in properties)
            {
                CustomProperties.Add(item.Key, item.Value);
            }
        }
        
        
    }
    
    [Serializable]
    internal class Team
    {
        public string teamDefinitionName;
        public string teamName;
        public List<string> playerIds;
        public List<Ticket> tickets;
    }
    
    [Serializable]
    internal class Ticket
    {
        public string id;
        public List<Player> players;
        public long createdAt;
    }
    
    [Serializable]
    internal class Player
    {
        public string id;
        public Dictionary<string, string> attributes;
    }
}