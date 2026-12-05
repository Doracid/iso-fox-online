using System;
using System.Collections.Generic;
using Unity.Sync.Relay.Model;
using UnityEngine;

namespace Unity.Sync.Relay.Lobby
{
    // 
    [Serializable]
    public class UpdateRoomRequest
    {
        // 房间的可见性(公开，私人)
        public LobbyRoomVisibility Visibility;

        // 当Visibility为Private时, 需要开发者填充
        public string JoinCode;
        
        // 房间的自定义属性
        // public Dictionary<string, string> CustomProperties;

        public int MaxPlayers;
        
        // 房间名称
        public string RoomName ;
        
        public RelayCode Check()
        {
            if (this.Visibility == LobbyRoomVisibility.Private)
            {
                if (string.IsNullOrEmpty(this.JoinCode))
                {
                    Debug.LogError("Private room must have join code");
                    return RelayCode.MissingJoinCode;
                }
            }
            
            if (this.Visibility == LobbyRoomVisibility.Public)
            {
                if (!string.IsNullOrEmpty(this.JoinCode))
                {
                    Debug.LogError("public room does not need join code");
                    return RelayCode.RedundantJoinCode;
                }
            }
            
            return RelayCode.OK;
        }
    }

    // 这个属于中间层(Dto, 代表数据传输对象)
    [Serializable]
    public class UpdateRoomRequestDto
    {
        // 房间的可见性(公开，私人)
        public string Visibility;

        // 当Visibility为Private时, 需要开发者填充
        public string JoinCode;
        
        // 房间最大人数
        public int MaxPlayers;
        
        // 房间的自定义属性
        // public Dictionary<string, string> CustomProperties;
        
        // 房间名称
        public string RoomName ;

        // 创建DTO对象，然后进行转换
        public static UpdateRoomRequestDto Create(UpdateRoomRequest request)
        {
            UpdateRoomRequestDto dto = new UpdateRoomRequestDto();
            if (request.Visibility != LobbyRoomVisibility.Unknown)
            {
                dto.Visibility = LobbyRoomVisibilityHelper.ValueOf(request.Visibility);
            }

            dto.JoinCode = request.JoinCode;
            if (request.Visibility == LobbyRoomVisibility.Public)
            {
                dto.JoinCode = "";
            }

            dto.MaxPlayers = request.MaxPlayers;
            dto.RoomName = request.RoomName;
            
            return dto;
        }
    }
    
}