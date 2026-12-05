using System;
using System.Collections.Generic;
using Unity.Sync.Relay.Model;

namespace Unity.Sync.Relay.Lobby
{
    [Serializable]
    public class QuickJoinResponse : LobbyBaseResponse
    {
        
        public string RoomUuid;

        public string OwnerId;

        public string Namespace;

        public string Name;

        public string JoinCode;
        
        public LobbyRoomStatus Status;
        
        // optional
        // 最大玩家数
        public uint MaxPlayers;

        // optional
        // 房间的可见性(公开，私人)
        public LobbyRoomVisibility Visibility;
        
        public uint PlayerCount;
        
        public ServerInfo ServerInfo;

        // optional
        // 房间的自定义属性
        public Dictionary<string, string> CustomProperties;
        
        public string RoomCode;

        public QuickJoinResponse()
        {
            this.Code = (uint)RelayCode.OK;
        }

        public QuickJoinResponse(RelayCode code)
        {
            this.Code = (uint)code;
        }
        
        public QuickJoinResponse(RelayCode code, string msg)
        {
            this.Code = (uint)code;
            this.ErrorMessage = msg;
        }
        
        public static QuickJoinResponse Parse(LobbyRoomDto dto)
        {
            QuickJoinResponse resp = new QuickJoinResponse();
            resp.RoomUuid = dto.RoomUuid;
            resp.Name = dto.Name;
            resp.Namespace = dto.Namespace;
            
            resp.CustomProperties = dto.CustomProperties;
            resp.OwnerId = dto.OwnerId;
            resp.JoinCode = dto.JoinCode;
            resp.ServerInfo = dto.ServerInfo;
            resp.Status = LobbyRoomStatusHelper.Resolve(dto.Status);
            resp.PlayerCount = dto.PlayerCount;
            
            resp.Visibility = LobbyRoomVisibilityHelper.Resolve(dto.Visibility);
            resp.MaxPlayers = dto.MaxPlayers;
            resp.RoomCode = dto.RoomCode;
            return resp;
        }

    }
}