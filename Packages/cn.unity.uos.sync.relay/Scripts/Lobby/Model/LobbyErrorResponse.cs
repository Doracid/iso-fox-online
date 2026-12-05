using Unity.Sync.Relay.Model;
using Newtonsoft.Json;

namespace Unity.Sync.Relay.Lobby
{
    public class LobbyErrorResponse
    {
        [JsonProperty(PropertyName = "errorCode")]
        public int Code;

        [JsonProperty(PropertyName = "errorType")]
        public string Type;

        [JsonProperty(PropertyName = "errorMsg")]
        public string Message;
        
        public LobbyErrorResponse()
        {
            Code = 0;
            Type = "";
            Message = "";
        }
    }
}