using System;
using System.Collections.Generic;
using Unity.Sync.Relay.Model;
using UnityEngine;

namespace Unity.Sync.Relay.Lobby
{
    /// <summary>
    /// 创建或加入房间的请求。
    ///
    /// 与 <see cref="CreateRoomRequest"/> 的差别在于语义：调用方需要先准备一个
    /// <see cref="RoomUUID"/> 作为「房间的唯一标识」，然后用同一个 UUID 反复发请求。
    /// 服务端对同一个 UUID 的处理是幂等的：
    ///   1. 房间不存在 → 创建新房间（调用方成为 OwnerId）；
    ///   2. 房间已存在 → 直接返回该房间信息（调用方成为普通玩家）。
    ///
    /// RoomUUID 必须是 UUID v7（RFC 9562）：前 48 bit 是 Unix 毫秒时间戳，
    /// 因此天然按创建时间有序，便于服务端与运营侧按时间排序、定位房间。
    /// 注意 .NET / Unity 的 Guid.NewGuid() 生成的是 v4（随机），不能直接用，
    /// 需用 <see cref="RoomUuidV7.NewUuid"/> 或等价实现生成。
    /// </summary>
    [Serializable]
    public class CreateOrJoinRoomRequest
    {
        // required
        // 房间 UUID，创建或加入的唯一标识
        // 同一个 UUID 由调用方在所有客户端间保持一致
        public string RoomUUID;

        // optional
        // 命名空间
        public string Namespace;

        // optional
        // 房间名称
        // 注意：房间已存在时该字段不会覆盖已有房间名称
        public string Name;

        // optional
        // 最大玩家数
        // 默认值为0，表示不设上限
        public int MaxPlayers;

        // optional
        // 指定房间的地域
        // 默认值为Shanghai，目前仅支持Shanghai，建议不填
        public string Region;

        // optional
        // 房间的可见性(公开，私人)
        public LobbyRoomVisibility Visibility = LobbyRoomVisibility.Public;

        // optional
        // 当Visibility为Private时, 需要开发者填充
        public string JoinCode;

        // required
        // 玩家对应的用户id
        // 已废弃，请用OwnerId
        [Obsolete("PlayerId is obsolete. Use OwnerId instead")]
        public string PlayerId;

        // required
        // 房主对应的用户id
        // 房间由当前请求创建时，该值会作为房间的 OwnerId
        public string OwnerId;

        // optional
        // 房间的自定义属性
        public Dictionary<string, string> CustomProperties = new Dictionary<string, string>();

        // optional
        // 选用的房间Profile UUID
        // 不传会默认使用Inspector面板配置的 Room Profile UUID
        public string RoomProfileUUID;

        public RelayCode Check()
        {
            if (string.IsNullOrEmpty(this.RoomUUID))
            {
                Debug.LogError("room uuid cannot be null");
                return RelayCode.MissingRoomUuid;
            }

            // RoomUUID 必须是 UUID v7：服务端与运营侧依赖其中的时间戳做排序，
            // v4（如 Guid.NewGuid()）虽然格式合法但没有时间语义，因此一并拒绝。
            string uuidReason;
            if (!RoomUuidV7.IsValid(this.RoomUUID, out uuidReason))
            {
                Debug.LogErrorFormat("room uuid must be UUID v7: {0}. got: {1}", uuidReason, this.RoomUUID);
                return RelayCode.InvalidRoomUuidVersion;
            }

            if (this.Visibility == LobbyRoomVisibility.Private)
            {
                if (string.IsNullOrEmpty(this.JoinCode))
                {
                    Debug.LogError("private room must have join code");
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

            if (string.IsNullOrEmpty(this.RoomProfileUUID) && string.IsNullOrEmpty(RelaySettings.RoomProfileUUID))
            {
                Debug.LogError("Room Profile UUID cannot be null");
                return RelayCode.MissingRoomProfileUuid;
            }

            if (string.IsNullOrEmpty(this.OwnerId) && string.IsNullOrEmpty(this.PlayerId))
            {
                Debug.LogError("Owner Id cannot be null");
                return RelayCode.MissingOwnerId;
            }

            return RelayCode.OK;
        }
    }

    // 这个属于中间层(Dto, 代表数据传输对象)
    [Serializable]
    public class CreateOrJoinRoomRequestDto
    {
        // required
        public string UosAppId;

        // required
        public string RoomProfileUuid;

        // required
        public string RoomUuid;

        // optional
        // 命名空间
        public string Namespace;

        // optional
        // 房间名称
        public string Name;

        // optional
        // 最大玩家数
        // 默认值为0，表示不设上限
        public int MaxPlayers;

        // optional
        // 指定房间的地域
        // 默认值为Shanghai，目前仅支持Shanghai，建议不填
        public string Region;

        // optional
        // 房间的可见性(公开，私人)
        public string Visibility;

        // optional
        // 当Visibility为Private时, 需要开发者填充
        public string JoinCode;

        // required
        // 玩家对应的用户id
        public string PlayerId;

        // optional
        // 房间的自定义属性
        public Dictionary<string, string> CustomProperties;

        // 创建DTO对象，然后进行转换
        public static CreateOrJoinRoomRequestDto Create(CreateOrJoinRoomRequest request)
        {
            CreateOrJoinRoomRequestDto dto = new CreateOrJoinRoomRequestDto();
            dto.Name = request.Name;
            dto.Namespace = request.Namespace;
            if (request.Visibility != LobbyRoomVisibility.Unknown)
            {
                dto.Visibility = LobbyRoomVisibilityHelper.ValueOf(request.Visibility);
            }

            dto.JoinCode = request.JoinCode;
            if (request.Visibility == LobbyRoomVisibility.Public)
            {
                dto.JoinCode = "";
            }

            // 与 AsyncCreateRoom 保持一致：必须注入 RttEnabled，否则新建的房间不会采集 RTT
            dto.CustomProperties = request.CustomProperties ?? new Dictionary<string, string>();
            dto.CustomProperties[RelayUtils.FeatureRtt] = RelayUtils.FeatureEnabled;

            dto.MaxPlayers = request.MaxPlayers;
            dto.Region = request.Region;
            dto.RoomUuid = request.RoomUUID;
            dto.PlayerId = request.OwnerId;
            if (string.IsNullOrEmpty(dto.PlayerId))
            {
                dto.PlayerId = request.PlayerId;
            }

            if (string.IsNullOrEmpty(request.RoomProfileUUID))
            {
                dto.RoomProfileUuid = RelaySettings.RoomProfileUUID;
            }
            else
            {
                dto.RoomProfileUuid = request.RoomProfileUUID;
            }

            dto.UosAppId = RelaySettings.UosAppId;
            return dto;
        }
    }
}
