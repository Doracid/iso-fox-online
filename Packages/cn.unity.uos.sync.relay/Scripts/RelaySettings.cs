using Unity.Sync.Relay.Transport;
using Unity.UOS.Common;
using Unity.UOS.Networking;

namespace Unity.Sync.Relay
{
    public class RelaySettings
    {
        // 环境变量
        public static string WebsocketProxy = Endpoints.WebsocketSecureEndpoint.ToString().Remove(Endpoints.WebsocketSecureEndpoint.ToString().Length - 1);
        public static string UosAppId = Settings.AppID;
        public static string UosAppSecret = Settings.AppSecret;

        public static string RoomProfileUUID = "";
#if MIRROR
        public static RelayTransportType TransportType = RelayTransportType.KCP;
#else
        public static RelayTransportType TransportType = RelayTransportType.UTP;
#endif
        public static bool DebugMode = false;
        public static int UtpQueueCapacity = 64;

        /// <summary>
        /// UTP 分片管线的单条消息容量，同时决定可靠与不可靠通道的单包上限。
        /// 不可靠消息超过 <see cref="UtpUnreliableNoFragmentSize"/> 时走 FragmentationPipelineStage 自动分片；
        /// 可靠消息由 RelayBaseHeader 按 1024B 分段承载。
        ///
        /// 上限：UT 合法区间 (0, 1472*16383)，服务端重组上限约 988KB；实测 496KB 起 EndSend 返回 -4
        /// （静默丢包），推荐不超过 256KB（见 RelayUtpLayer.RecommendedMaxFragmentationCapacity）。
        /// 该值还决定每条连接的分片收发缓冲大小，过大会显著增加内存占用。
        ///
        /// <b>必须在 Connect() 之前赋值</b>：Connect() 中固化为管线容量并创建 driver。运行期修改不影响当前连接
        /// （GetMaxPacketSize 用固化值），待下次 Connect() 才生效。
        /// </summary>
        public static int UtpFragmentationCapacity = 128 * 1024;

        /// <summary>
        /// UTP 不可靠通道的免分片阈值。不超过该值的消息走 NullPipelineStage，与老版本服务端 Mtu=1024 的分片边界一致。
        /// </summary>
        public static int UtpUnreliableNoFragmentSize = 1024;
    }
}