using System.Collections.Generic;

namespace Unity.Sync.Relay.Model
{
    
    // 这边集中定义错误码
    public enum RelayCode
    {
	    OK                  = 0,
	    InvalidParam        = 10000,
	    InternalServerError = 10001,
	    OperationFailed     = 10002,
	    MaxPlayersExceeded  = 20001,
	    MismatchedAppId     = 20002,
	    InvalidJoinCode     = 20003, // JoinCode不合法
	    PlayerJoinedAnotherRoom    = 20004, // 该玩家已加入其他的活跃房间
	    RoomNotFound        = 20005, // 房间不存在
	    InvalidRoomStatus   = 20006, // 房间状态不合法
	    
	    ConnectionFailed    = 20099,
	    UserReLoggedIn      = 20101,
	    RoomClosed          = 20102,
	    UnexpectedRoomError = 20103,
	    ClientTimedOut      = 20104,
	    KickPlayerByMasterClient   = 20105,  // 被房主kick了, 这算原因，不算错误
	    KickPlayerFailForSelf  = 20106,  // 房主不能踢房主本人
	    KickPlayerFailForNotFound  = 20107, // 踢的用户不在房间内
	    KickPlayerFailForNonMasterClient = 20108, // 非房主不能踢人
	    UpdatePlayerFailForOffline		 = 20201, // 要更新的用户不在房间内
	    UpdatePlayerFailForPermissionDenied = 20202, // 更新用户属性的权限不够

	    // 超过限制
	    MaxStickyEventsExceeded  = 20300,
	    MismatchedStickyEventKey = 20301,
	    StickyEventKeyNotFound   = 20302,

	    // 客户端定义的错误码[1, 10000)
	    InvalidClientAppId     = 1000,
	    InvalidClientAppSecret = 1001,
	    InvalidClientPlayerId  = 1002,
	    MissingJoinCode        = 1003,
	    MissingRoomProfileUuid = 1004,
	    MissingOwnerId         = 1005,
	    RedundantJoinCode      = 1006,
	    MissingRoomUuid        = 1007,
	    // RoomUUID 格式不是 UUID v7
	    InvalidRoomUuidVersion = 1008,
	    
	    // 这部分是lobby相关的错误码
	    LobbyAccessDenied            = 9000,
	    LobbyAuthenticationFailed    = 9001,
	    LobbyRoomClosed              = 9002,
	    LobbyRoomUnknown             = 9003,
	    LobbyQueryRoomFailed         = 9004,
	    LobbyMissingAuthToken        = 9005,
	    LobbyCreateRoomFailed        = 9006,
	    LobbyCreateRoomLimitExceeded = 9007,
	    LobbyJoinRoomFailed          = 9008,
	    LobbyCloseRoomFailed         = 9009,
	    LobbyChangeRoomStatusFailed  = 9010,
	    LobbyQueryRoomUntilReadyFailed    = 9011,
	    LobbyUpdateRoomFailed        = 9012,
	    // 以下三个错误码曾经与上面的错误码重名（QuickJoin 与 ChangeRoomStatus 同为 9010，
	    // QueryRoomByRoomCode 与 UpdateRoom 同为 9012），导致回调方无法区分是哪个接口失败。
	    // 现分配唯一值；旧的错误码数值可通过 RelayError.ServerCode / ServerMessage 判断。
	    LobbyQuickJoinRoomFailed     = 9014,
	    LobbyQueryRoomByRoomCodeFailed        = 9015,
	    LobbyQueryRoomByRoomNameFailed        = 9016,
	    // 建房后轮询等待 SERVER_ALLOCATED 超时（房间已创建但未就绪），
	    // 与 LobbyCreateRoomFailed（建房请求本身失败）区分开
	    LobbyCreateRoomFailedForPollingExhausted = 9017,
	    // create-or-join 相关错误码
	    LobbyCreateOrJoinRoomFailed = 9018,
	    // create-or-join 后轮询等待房间可加入状态超时（房间已存在但未就绪）
	    LobbyCreateOrJoinRoomFailedForPollingExhausted = 9019
    }

	// 对错误码进行映射工作
    public class RelayStatusCodeHelper
    {
	    // 
	    private static Dictionary<uint, string> gErrMap = new Dictionary<uint, string>();
	    static RelayStatusCodeHelper()
	    {
		    // 这是类的静态构造函数
		    // Ok = 0,
		    gErrMap[(uint)RelayCode.OK] = "OK";  
		    // InvalidParam = 10000,
		    gErrMap[(uint)RelayCode.InvalidParam] = "Invalid Param"; 
		    // InternalServerError = 10001,
		    gErrMap[(uint)RelayCode.InternalServerError] = "Internal Server Error";
		    // OperationFailed = 10002,
		    gErrMap[(uint)RelayCode.OperationFailed] = "Operation Failed";
		    // MaxPlayersExceeded = 20001,
		    gErrMap[(uint)RelayCode.MaxPlayersExceeded] = "Max Players Exceeded";
		    // MismatchedAppId = 20002,
		    gErrMap[(uint)RelayCode.MismatchedAppId] = "Mismatched AppId";
		    // InvalidJoinCode = 20003,
		    gErrMap[(uint)RelayCode.InvalidJoinCode] = "Invalid Join Code";
		    // PlayerJoinAnotherRoom = 20004,
		    gErrMap[(uint)RelayCode.PlayerJoinedAnotherRoom] = "Player Joined Another Room";
		    // RoomNotFound = 20005,
		    gErrMap[(uint)RelayCode.RoomNotFound] = "Room Not Found";
		    // InvalidRoomStatus = 20006,
		    gErrMap[(uint)RelayCode.InvalidRoomStatus] = "Invalid Room Status";

		    // ConnectionFailed = 20099,
		    gErrMap[(uint)RelayCode.ConnectionFailed] = "Connection Failed";
		    // UserReLoggedIn = 20101,
		    gErrMap[(uint)RelayCode.UserReLoggedIn] = "User ReLogged In";
		    // RoomClosed = 20102,
		    gErrMap[(uint)RelayCode.RoomClosed] = "Room Closed";
		    // UnexpectedRoomError = 20103,
		    gErrMap[(uint)RelayCode.UnexpectedRoomError] = "Unexpected Room Error";
		    // ClientTimedOut = 20104,
		    gErrMap[(uint)RelayCode.ClientTimedOut] = "Client TimedOut";
		    // KickPlayerByMasterClient = 20105
		    gErrMap[(uint)RelayCode.KickPlayerByMasterClient] = "Kick Player By Master Client";
		    // KickPlayerFailForSelf = 20106
		    gErrMap[(uint)RelayCode.KickPlayerFailForSelf] = "Kick Player Fail For Self";
		    // KickPlayerFailForNotFound = 20107
		    gErrMap[(uint)RelayCode.KickPlayerFailForNotFound] = "Kick Player Fail For Not Found";
		    // KickPlayerFailForNonMasterClient = 20108
		    gErrMap[(uint)RelayCode.KickPlayerFailForNonMasterClient] = "Kick Player Fail For Not Master Client";
		    
		    // UpdatePlayerFailForOffline = 20201
		    gErrMap[(uint)RelayCode.UpdatePlayerFailForOffline] = "Update Player Fail For Offline"; // 要更新的用户不在房间内
		    // UpdatePlayerFailForPermissionDenied = 20202
		    gErrMap[(uint)RelayCode.UpdatePlayerFailForPermissionDenied] = "Update Player Fail For Permission Denied"; // 预留, 权限不足
		    
			//
		    // // 超过限制
		    // MaxStickyEventsExceeded = 20300,
		    gErrMap[(uint)RelayCode.MaxStickyEventsExceeded] = "Max Sticky Events Exceeded";
		    // MismatchedStickyEventKey = 20301,
		    gErrMap[(uint)RelayCode.MismatchedStickyEventKey] = "Mismatched Sticky Event Key";
		    // StickyEventKeyNotFound   = 20302,
		    gErrMap[(uint)RelayCode.StickyEventKeyNotFound] = "Sticky Event Key Not Found";
		    
			//
		    // // 客户端定义的错误码[1, 10000)
		    // InvalidClientAppId = 1000,
		    gErrMap[(uint)RelayCode.InvalidClientAppId] = "Invalid Client AppId";
		    // InvalidClientAppSecret = 1001,
		    gErrMap[(uint)RelayCode.InvalidClientAppSecret] = "Invalid Client AppSecret";
		    // InvalidClientPlayerId = 1002,
		    gErrMap[(uint)RelayCode.InvalidClientPlayerId] = "Invalid Client PlayerId";
		    // MissingRoomUuid = 1007
		    gErrMap[(uint)RelayCode.MissingRoomUuid] = "Missing Room Uuid";
		    // InvalidRoomUuidVersion = 1008
		    gErrMap[(uint)RelayCode.InvalidRoomUuidVersion] = "Invalid Room Uuid Version, must be UUID v7";
		    //  
			   
		    // // 这部分是lobby相关的错误码
		    // LobbyAccessDenied = 9000,
		    gErrMap[(uint)RelayCode.LobbyAccessDenied] = "Lobby Access Denied";
		    // LobbyAuthenticationFailed = 9001,
		    gErrMap[(uint)RelayCode.LobbyAuthenticationFailed] = "Lobby Authentication Failed";
		    // LobbyRoomClosed= 9002,
		    gErrMap[(uint)RelayCode.LobbyRoomClosed] = "Lobby Room Closed";
		    // LobbyRoomUnknown	= 9003,
		    gErrMap[(uint)RelayCode.LobbyRoomUnknown] = "Lobby Room Unknown Error";
		    // LobbyQueryRoomFailed = 9004, 
		    gErrMap[(uint)RelayCode.LobbyQueryRoomFailed] = "Lobby Query Room Failed";
		    // LobbyMissingAuthToken = 9005
		    gErrMap[(uint)RelayCode.LobbyMissingAuthToken] = "Lobby Missing AuthToken";
			// LobbyCreateRoomFailed = 9006
		    gErrMap[(uint)RelayCode.LobbyCreateRoomFailed] = "Lobby Create Room Failed";
		    // LobbyCreateRoomLimitExceeded = 9007,
		    gErrMap[(uint)RelayCode.LobbyCreateRoomLimitExceeded] = "Lobby Create Room Limit Exceeded";
		    // LobbyJoinRoomFailed = 9008,
		    gErrMap[(uint)RelayCode.LobbyJoinRoomFailed] = "Lobby Join Room Failed";
		    // LobbyCloseRoomFailed = 9009
		    gErrMap[(uint)RelayCode.LobbyCloseRoomFailed] = "Lobby Close Room Failed";
	    // LobbyChangeRoomStatusFailed = 9010
	    gErrMap[(uint)RelayCode.LobbyChangeRoomStatusFailed] = "Lobby Change Room Status Failed";
	    // LobbyQueryRoomUntilReadyFailed = 9011
	    gErrMap[(uint)RelayCode.LobbyQueryRoomUntilReadyFailed] = "Lobby Query Room Until Ready Failed";
	    // LobbyUpdateRoomFailed = 9012
	    gErrMap[(uint)RelayCode.LobbyUpdateRoomFailed] = "Lobby Update Room Failed";
	    // LobbyQuickJoinRoomFailed = 9014
	    gErrMap[(uint)RelayCode.LobbyQuickJoinRoomFailed] = "Lobby Quick Join Room Failed";
	    // LobbyQueryRoomByRoomCodeFailed = 9015
	    gErrMap[(uint)RelayCode.LobbyQueryRoomByRoomCodeFailed] = "Lobby Query Room By RoomCode Failed";
	    // LobbyQueryRoomByRoomNameFailed = 9016
	    gErrMap[(uint)RelayCode.LobbyQueryRoomByRoomNameFailed] = "Lobby Query Room By RoomName Failed";
	    // LobbyCreateRoomFailedForPollingExhausted = 9017
	    gErrMap[(uint)RelayCode.LobbyCreateRoomFailedForPollingExhausted] = "Lobby Create Room Failed, room never became SERVER_ALLOCATED";
	    // LobbyCreateOrJoinRoomFailed = 9018
	    gErrMap[(uint)RelayCode.LobbyCreateOrJoinRoomFailed] = "Lobby Create Or Join Room Failed";
	    // LobbyCreateOrJoinRoomFailedForPollingExhausted = 9019
	    gErrMap[(uint)RelayCode.LobbyCreateOrJoinRoomFailedForPollingExhausted] = "Lobby Create Or Join Room Failed, room never became joinable";

	    // 兼容说明：早期版本里 LobbyQuickJoinRoomFailed 复用 9010、LobbyQueryRoomByRoomCodeFailed
	    // 复用 9012，与 ChangeRoomStatus/UpdateRoom 重名。现在已各自分配唯一值；
	    // 服务端返回的原始错误码请通过 RelayError.ServerCode 获取。

	    }

	    // 进行快速的错误码映射
	    public static RelayError Convert(uint code)
	    {
		    RelayError error = new RelayError();
		    error.Code = code;
		    if (gErrMap.TryGetValue(code, out string description))
		    {
			    error.Description = description;
		    }
		    else
		    {
			    error.Description = "Unknown Error";
		    }
		    
		    return error;
	    }

	    // 把服务端错误体（LobbyErrorResponse）附加到归类错误码上，
	    // 这样调用方既能按接口判断（Code），也能拿到服务端真实原因（ServerCode/ServerMessage）
	    public static RelayError Convert(uint code, int serverCode, string serverMessage, string serverErrorType)
	    {
		    RelayError error = Convert(code);
		    error.ServerCode = serverCode;
		    error.ServerMessage = serverMessage ?? "";
		    error.ServerErrorType = serverErrorType ?? "";

		    // 归类错误码没有映射时，退化用服务端消息做描述，避免只显示 "Unknown Error"
		    if (error.Description == "Unknown Error" && !string.IsNullOrEmpty(error.ServerMessage))
		    {
			    error.Description = error.ServerMessage;
		    }

		    return error;
	    }
	    
	    public static RelayError Convert(RelayCode code)
	    {
		    return Convert((uint)code);
	    }
	    
    }
    
    
}
