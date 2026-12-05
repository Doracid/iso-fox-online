using System;
using System.Collections.Generic;
using System.Linq;

namespace Unity.Sync.Relay.Lobby
{
    
    [Serializable]
    public class QuickJoinRequest
    {
        // 可选
        // 命名空间
        public string Namespace;
        
        // 可选
        // 自定义属性
        public Dictionary<string, string> CustomProperties = new Dictionary<string, string>();
        
        // 可选
        // 房间状态(默认Ready)
        public LobbyRoomStatus Status = LobbyRoomStatus.Ready;
    }
    
    [Serializable]
    public class QuickJoinRequestDto
    {
        // 可选
        // 命名空间
        public string Namespace;

        // 可选
        // 自定义属性
        public Dictionary<string, string> CustomProperties = new Dictionary<string, string>();
        
        // 可选
        // 房间状态
        public string Status;
        
        // 默认为空,不可更改
        // 房间名
        public string Name;

        // 默认为 Public,不可更改
        // 房间状态
        public string Visibility;
        
        // 默认为 1,不可更改
        // 返回房间数量
        public Int32 Count;

        // 默认为 True,不可更改
        // 返回房间的随机性
        public bool Random;

        public static QuickJoinRequestDto Create(QuickJoinRequest request)
        {
            QuickJoinRequestDto dto = new QuickJoinRequestDto();
            dto.Namespace = request.Namespace;
            dto.CustomProperties = request.CustomProperties;
            dto.Status = LobbyRoomStatusHelper.ValueOf(request.Status);
            
            dto.Name = "";
            dto.Visibility = LobbyRoomVisibilityHelper.ValueOf(LobbyRoomVisibility.Public);
            dto.Count = 1;
            dto.Random = true;

            return dto;
        }

    }
}