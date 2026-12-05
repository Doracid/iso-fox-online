using System;
using System.Collections.Generic;
using Unity.Sync.Relay.Model;

namespace Unity.Sync.Relay.Lobby
{
    /// <summary>
    /// 创建或加入房间的响应。
    /// 字段与 <see cref="CreateRoomResponse"/> 对齐，可直接用于
    /// RelayTransportNetcode / RelayTransportMirror / RelayTransportFishNet 的 SetRoomData()。
    /// </summary>
    [Serializable]
    public class CreateOrJoinRoomResponse : LobbyBaseResponse
    {
        // optional
        // 房间Uuid
        public string RoomUuid;

        public string OwnerId;

        public string Namespace;

        public string Name;

        public string JoinCode;

        public ServerInfo ServerInfo;

        // optional
        // 房间的自定义属性
        public Dictionary<string, string> CustomProperties;

        public LobbyRoomStatus Status;

        // optional
        // 最大玩家数
        public int MaxPlayers;

        // optional
        // 房间的可见性(公开，私人)
        public LobbyRoomVisibility Visibility;

        // 房间 Code，用于查找指定房间
        public string RoomCode;

        // 房间内的玩家数量
        public uint PlayerCount;

        public CreateOrJoinRoomResponse()
        {
            Code = (uint)RelayCode.OK;
        }

        public CreateOrJoinRoomResponse(RelayCode code)
        {
            this.Code = (uint)code;
        }

        public CreateOrJoinRoomResponse(RelayCode code, string msg)
        {
            this.Code = (uint)code;
            this.ErrorMessage = msg;
        }

        /// <summary>
        /// 当前调用方是否为房间的创建者（即 Host / Server 侧）。
        /// 判断口径与 LobbyService.AsyncQueryRoomUntilReady 保持一致：比较 OwnerId。
        /// </summary>
        public bool IsOwner(string playerId)
        {
            return !string.IsNullOrEmpty(playerId) && playerId == this.OwnerId;
        }

        /// <summary>
        /// 转为 CreateRoomResponse，便于复用已有的 SetRoomData(CreateRoomResponse) 调用链路
        /// </summary>
        public CreateRoomResponse ToCreateRoomResponse()
        {
            CreateRoomResponse resp = new CreateRoomResponse();
            resp.Code = this.Code;
            resp.ErrorMessage = this.ErrorMessage;
            resp.ServerErrorCode = this.ServerErrorCode;
            resp.ServerErrorType = this.ServerErrorType;
            resp.RoomUuid = this.RoomUuid;
            resp.OwnerId = this.OwnerId;
            resp.Namespace = this.Namespace;
            resp.Name = this.Name;
            resp.JoinCode = this.JoinCode;
            resp.ServerInfo = this.ServerInfo;
            resp.CustomProperties = this.CustomProperties;
            resp.Status = this.Status;
            resp.MaxPlayers = this.MaxPlayers;
            resp.Visibility = this.Visibility;
            resp.RoomCode = this.RoomCode;
            return resp;
        }
    }

    [Serializable]
    public class CreateOrJoinRoomResponseDto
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

        // 房间内的玩家数量
        public uint PlayerCount;

        // 创建DTO对象，然后进行转换
        public static CreateOrJoinRoomResponse Create(CreateOrJoinRoomResponseDto dto)
        {
            CreateOrJoinRoomResponse resp = new CreateOrJoinRoomResponse();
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
            resp.PlayerCount = dto.PlayerCount;

            return resp;
        }
    }
}
