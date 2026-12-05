using Unity.Sync.Relay.Model;

namespace Unity.Sync.Relay.Lobby
{
    public class LobbyBaseResponse
    {
        public uint Code = (uint)RelayCode.OK;
        
        public string ErrorMessage = "";

        // 服务端返回的原始错误码 / 错误类型（来自 LobbyErrorResponse）。
        // Code 是 SDK 归类的接口级错误码，同一个接口失败可能有多种服务端原因，
        // 服务端原始信息保存在这里，便于精确判断与排查。取不到时为 0 / 空。
        public int ServerErrorCode = 0;

        public string ServerErrorType = "";

        // 判断是否为失败响应
        public bool IsError()
        {
            return Code != (uint)RelayCode.OK;
        }

        // 转为 RelayError，同时带上服务端原始错误码与消息
        public RelayError ToError()
        {
            return RelayStatusCodeHelper.Convert(Code, ServerErrorCode, ErrorMessage, ServerErrorType);
        }
    }
}