using System;
using System.Collections.Generic;
using Unity.Sync.Relay.Model;

namespace Unity.Sync.Relay.Lobby
{
    [Serializable]
    public class CreateRoomResponse : LobbyBaseResponse
    {
        // optional
        // 房间Uuid
        public string RoomUuid;

        public string OwnerId;

        // public string Status;

        public string Namespace;

        public string Name;

        public string JoinCode;

        public ServerInfo ServerInfo;

        // public Dictionary<string, string> Properties;
        
        // optional
        // 房间的自定义属性
        public Dictionary<string, string> CustomProperties;
        
        
        // public Dictionary<string, string> Properties;
        public LobbyRoomStatus Status;
        
        // optional
        // 最大玩家数
        public int MaxPlayers;

        // optional
        // 房间的可见性(公开，私人)
        public LobbyRoomVisibility Visibility;
        
        // 房间 Code，用于查找指定房间
        public string RoomCode;
        
        public CreateRoomResponse()
        {
            Code = (uint)RelayCode.OK;
        }

        public CreateRoomResponse(RelayCode code)
        {
            this.Code = (uint)code;
        }
        
        public CreateRoomResponse(RelayCode code, string msg)
        {
            this.Code = (uint)code;
            this.ErrorMessage = msg;
        }
    }
    
    [Serializable]
    public class CreateRoomResponseDto
    {
        // optional
        // 房间Uuid
        public string RoomUuid;

        public string OwnerId;

        public string Status;

        public string Namespace;

        public string Name;

        public string JoinCode;

        public ServerInfo ServerInfo;

        public RoomPropertiesDto Properties;
        
        public uint MaxPlayers;

        public string Visibility;
        
        // optional
        // 房间的自定义属性
        public Dictionary<string, string> CustomProperties;
        
        // 房间 Code，用于查找指定房间
        public string RoomCode;
        
        // 创建DTO对象，然后进行转换
        public static CreateRoomResponse Create(CreateRoomResponseDto dto)
        {
            CreateRoomResponse resp = new CreateRoomResponse();
            resp.Code = (uint)RelayCode.OK;
            resp.RoomUuid = dto.RoomUuid;
            resp.Name = dto.Name;
            resp.Namespace = dto.Namespace;
            
            resp.Visibility = LobbyRoomVisibilityHelper.Resolve(dto.Visibility);
            resp.MaxPlayers = (int)dto.MaxPlayers;
            resp.CustomProperties = dto.CustomProperties;
            resp.OwnerId = dto.OwnerId;
            resp.JoinCode = dto.JoinCode;
            resp.ServerInfo = dto.ServerInfo;
            resp.Status = LobbyRoomStatusHelper.Resolve(dto.Status);
            resp.RoomCode = dto.RoomCode;
            
            return resp;
        }
        
    }
    
}