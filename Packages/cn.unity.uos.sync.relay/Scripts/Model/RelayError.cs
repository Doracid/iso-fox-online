namespace Unity.Sync.Relay.Model
{
    public class RelayError
    {
        // 错误码
        public uint Code { get; set; }
        
        // 错误码字符串描述
        public string Description { get; set; }

        // 服务端返回的原始错误码（LobbyErrorResponse.errorCode）。
        // Code 是 SDK 归类的接口级错误码（如 9012 LobbyUpdateRoomFailed），
        // 而同一个接口失败可能对应多种服务端原因，原始错误码保存在这里。
        // 未从服务端拿到错误体时为 0。
        public int ServerCode { get; set; }

        // 服务端返回的原始错误消息（LobbyErrorResponse.errorMsg），便于日志与排查
        public string ServerMessage { get; set; }

        // 服务端返回的错误类型（LobbyErrorResponse.errorType）
        public string ServerErrorType { get; set; }

        public RelayError()
        {
            Code = 0;
            Description = "";
            ServerCode = 0;
            ServerMessage = "";
            ServerErrorType = "";
        }

        public override string ToString()
        {
            if (ServerCode != 0 || !string.IsNullOrEmpty(ServerMessage))
            {
                return string.Format("{0}({1}) [server: {2}/{3}/{4}]",
                    Description ?? "", Code, ServerCode, ServerErrorType ?? "", ServerMessage ?? "");
            }

            return string.Format("{0}({1})", Description ?? "", Code);
        }
    }
}