using System;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace Unity.Sync.Relay.Lobby
{
    /// <summary>
    /// UUID v7（RFC 9562）的生成与校验。
    ///
    /// 位布局（128 bit）：
    ///   bits 0..47    unix_ts_ms   48 bit 毫秒时间戳（大端）
    ///   bits 48..51   ver          固定 0b0111 (7)
    ///   bits 52..63   rand_a       12 bit 随机
    ///   bits 64..65   var          固定 0b10
    ///   bits 66..127  rand_b       62 bit 随机
    ///
    /// 与 v4 的差别：v4 全随机、无序；v7 高位带时间戳，同一毫秒内单调递增，
    /// 因此可以直接按字符串排序得到创建顺序。
    ///
    /// <b>可以选用自己指定的uuid v7生成工具</b>
    /// 
    /// <b>关于「官方实现优先」</b>
    /// .NET 9 起 BCL 提供了 <c>System.Guid.CreateVersion7()</c>，但它是随 .NET 运行时发布的：
    /// Unity 的 Mono / IL2CPP 运行时由引擎独立分发，截至 Unity 6 仍未提供该 API
    /// （在 Unity 2022.3 与 Unity 6 上编译 <c>Guid.CreateVersion7()</c> 均报 CS0117）。
    /// 而本 SDK 的 package.json 声明的最低版本是 Unity 2020.3，因此编译期不能直接调用它。
    ///
    /// 为此这里的策略是：<b>运行时若发现环境支持官方 API，则优先委托给它；否则使用下方自研实现兜底。</b>
    /// 这样在 Unity 将来的版本、或把该文件挪到非 Unity 的 .NET 9+ 环境里使用时，
    /// 会自动走官方实现，无需改动调用方代码。
    /// </summary>
    public static class RoomUuidV7
    {
        // 官方 Guid.CreateVersion7 的反射缓存。null 表示当前环境不支持；
        // s_probed 用来避免每次调用都反射查找。
        // .NET 9+ 有两个重载：CreateVersion7() 与 CreateVersion7(DateTimeOffset)，
        // 必须按参数签名精确匹配，否则 GetMethod 会抛 AmbiguousMatchException。
        private static bool s_probed;
        private static MethodInfo s_officialCreateVersion7;
        private static MethodInfo s_officialCreateVersion7At;
        private static readonly object s_probeLock = new object();

        /// <summary>
        /// 当前环境是否提供了官方的 <c>Guid.CreateVersion7()</c>。
        /// 为 true 时 <see cref="NewUuid()"/> 会直接使用它。
        /// </summary>
        public static bool IsOfficialApiAvailable
        {
            get
            {
                EnsureProbed();
                return s_officialCreateVersion7 != null;
            }
        }

        private static void EnsureProbed()
        {
            if (s_probed) return;
            lock (s_probeLock)
            {
                if (s_probed) return;
                try
                {
                    // 只在运行时探测：编译期不引用该 API，避免低版本 Unity 编译失败
                    s_officialCreateVersion7 = typeof(Guid).GetMethod(
                        "CreateVersion7",
                        BindingFlags.Public | BindingFlags.Static,
                        null,
                        Type.EmptyTypes,
                        null);

                    s_officialCreateVersion7At = typeof(Guid).GetMethod(
                        "CreateVersion7",
                        BindingFlags.Public | BindingFlags.Static,
                        null,
                        new[] { typeof(DateTimeOffset) },
                        null);
                }
                catch (Exception)
                {
                    s_officialCreateVersion7 = null;
                    s_officialCreateVersion7At = null;
                }
                s_probed = true;
            }
        }
        // 规范写法：8-4-4-4-12，共 36 字符，小写或大写十六进制均可
        private const int UUID_STRING_LENGTH = 36;

        /// <summary>
        /// 生成一个新的 UUID v7 字符串（小写，带连字符）。
        /// 同一毫秒内多次调用也保证严格递增。
        ///
        /// 环境支持官方 <c>Guid.CreateVersion7()</c> 时优先使用它，否则走本类的自研实现。
        /// 两者产出的都是符合 RFC 9562 的 v7，调用方无需区分。
        /// </summary>
        public static string NewUuid()
        {
            string official;
            if (TryCreateOfficial(out official))
            {
                return official;
            }

            return NewUuid(DateTimeOffset.UtcNow);
        }

        /// <summary>
        /// 尝试用官方 <c>Guid.CreateVersion7()</c> 生成；环境不支持或调用失败时返回 false。
        /// </summary>
        private static bool TryCreateOfficial(out string uuid)
        {
            uuid = null;
            EnsureProbed();
            if (s_officialCreateVersion7 == null) return false;

            try
            {
                object result = s_officialCreateVersion7.Invoke(null, null);
                if (result is Guid)
                {
                    uuid = ((Guid)result).ToString("D");
                    return !string.IsNullOrEmpty(uuid);
                }
            }
            catch (Exception)
            {
                // 例如 IL2CPP 下 AOT 裁剪掉了该方法，退化为自研实现
            }

            return false;
        }

        /// <summary>
        /// 以指定时间生成 UUID v7。
        /// 注意：为保证严格单调，若传入时间早于上一次生成所用的时间，会被抬到上一次的值，
        /// 因此该方法适合"当前时间或向前推进"，不适合回填任意历史时间。
        /// </summary>
        public static string NewUuid(DateTimeOffset timestamp)
        {
            long ms = timestamp.ToUnixTimeMilliseconds();
            if (ms < 0) ms = 0;
            return NewUuidInternal(ms, true);
        }

        /// <summary>
        /// 以指定时间生成 UUID v7，且不参与全局单调约束（严格使用传入时间）。
        /// 仅用于需要精确回填历史时间的场景（如导入历史数据、单元测试）。
        /// 环境支持官方 <c>Guid.CreateVersion7(DateTimeOffset)</c> 时优先使用它。
        /// </summary>
        public static string NewUuidAt(DateTimeOffset timestamp)
        {
            string official;
            if (TryCreateOfficialAt(timestamp, out official))
            {
                return official;
            }

            long ms = timestamp.ToUnixTimeMilliseconds();
            if (ms < 0) ms = 0;
            return NewUuidInternal(ms, false);
        }

        /// <summary>
        /// 尝试用官方带时间戳的重载生成；环境不支持或调用失败时返回 false。
        /// </summary>
        private static bool TryCreateOfficialAt(DateTimeOffset timestamp, out string uuid)
        {
            uuid = null;
            EnsureProbed();
            if (s_officialCreateVersion7At == null) return false;

            try
            {
                object result = s_officialCreateVersion7At.Invoke(null, new object[] { timestamp });
                if (result is Guid)
                {
                    uuid = ((Guid)result).ToString("D");
                    return !string.IsNullOrEmpty(uuid);
                }
            }
            catch (Exception)
            {
                // 例如 IL2CPP 下 AOT 裁剪掉了该方法，退化为自研实现
            }

            return false;
        }

        private static string NewUuidInternal(long ms, bool enforceMonotonic)
        {
            // 计数器可能把时间戳往前推（同毫秒内 12 bit 用尽时），
            // 因此实际写进 UUID 的时间戳以 effectiveMs 为准，否则会出现逆序。
            int randA;
            long effectiveMs = NextCounter(ms, enforceMonotonic, out randA);

            // 48 bit 时间戳，超出时截断（约公元 10889 年后才会发生）
            ulong ts = (ulong)effectiveMs & 0xFFFFFFFFFFFFUL;

            ulong randB = NextRandom62();

            ulong high = (ts << 16)              // 时间戳占高 48 bit
                         | (0x7UL << 12)         // version = 7
                         | ((ulong)randA & 0x0FFFUL); // 低 12 bit（先转无符号再掩码，避免符号扩展）

            ulong low = (0x2UL << 62)            // variant = 0b10
                        | randB;                 // 低 62 bit

            return Format(high, low);
        }

        /// <summary>
        /// 校验是否为合法的 UUID v7 字符串。
        /// 只校验「格式 + 版本号 + variant」，不校验时间戳是否合理（不做时钟范围判断）。
        /// </summary>
        public static bool IsValid(string uuid)
        {
            return IsValid(uuid, out _);
        }

        /// <summary>校验并返回失败原因，便于调用方打日志。</summary>
        public static bool IsValid(string uuid, out string reason)
        {
            reason = null;

            if (string.IsNullOrEmpty(uuid))
            {
                reason = "uuid is null or empty";
                return false;
            }

            if (uuid.Length != UUID_STRING_LENGTH)
            {
                reason = string.Format("uuid length must be {0}, but got {1}", UUID_STRING_LENGTH, uuid.Length);
                return false;
            }

            // 连字符必须落在 8-13-18-23
            if (uuid[8] != '-' || uuid[13] != '-' || uuid[18] != '-' || uuid[23] != '-')
            {
                reason = "uuid must be in 8-4-4-4-12 hyphenated form";
                return false;
            }

            // 其余位置必须都是十六进制字符
            for (int i = 0; i < UUID_STRING_LENGTH; i++)
            {
                if (i == 8 || i == 13 || i == 18 || i == 23) continue;
                if (!IsHex(uuid[i]))
                {
                    reason = string.Format("uuid contains non-hex character '{0}' at index {1}", uuid[i], i);
                    return false;
                }
            }

            // 版本号在第三段首位：必须是 '7'
            char ver = uuid[14];
            if (ver != '7')
            {
                reason = string.Format("uuid version must be 7 (v7), but got '{0}'", ver);
                return false;
            }

            // variant 在第四段首位：必须是 8 / 9 / a / b（二进制 10xx）
            char variant = char.ToLowerInvariant(uuid[19]);
            if (variant != '8' && variant != '9' && variant != 'a' && variant != 'b')
            {
                reason = string.Format("uuid variant must be RFC 9562 (8/9/a/b), but got '{0}'", uuid[19]);
                return false;
            }

            return true;
        }

        /// <summary>
        /// 从 UUID v7 里取出毫秒时间戳。非法或非 v7 时返回 false。
        /// </summary>
        public static bool TryGetTimestamp(string uuid, out DateTimeOffset timestamp)
        {
            timestamp = default(DateTimeOffset);
            if (!IsValid(uuid)) return false;

            // 前 12 个十六进制字符（去掉连字符后前 12 位）= 48 bit 时间戳
            ulong ts = 0;
            int consumed = 0;
            for (int i = 0; i < 13 && consumed < 12; i++)
            {
                if (uuid[i] == '-') continue;
                ts = (ts << 4) | (uint)HexValue(uuid[i]);
                consumed++;
            }

            timestamp = DateTimeOffset.FromUnixTimeMilliseconds((long)ts);
            return true;
        }

        // ---------------- 内部实现 ----------------

        // 同毫秒内的单调计数器，保证 NewUuid 严格递增
        private static readonly object s_lock = new object();
        private static long s_lastMs = -1;
        private static int s_counter;

        /// <summary>
        /// 取下一个 rand_a 计数，并把实际应使用的时间戳回传。
        /// enforceMonotonic 为 true 时保证返回值全局严格单调（时间戳只前进不回退）；
        /// 为 false 时严格使用传入的 ms，且<b>完全不读写全局单调状态</b>，
        /// 避免回填历史/未来时间时污染后续 <see cref="NewUuid()"/> 的时间戳。
        /// </summary>
        private static long NextCounter(long ms, bool enforceMonotonic, out int randA)
        {
            // 独立路径：不参与全局单调序列，也不修改 s_lastMs / s_counter。
            // 早期版本在这里无条件改写 s_lastMs，导致 NewUuidAt(未来时间) 之后
            // 所有 NewUuid() 都带上错误的未来时间戳。
            if (!enforceMonotonic)
            {
                randA = NextRandomInt() & 0x0FFF;
                return ms;
            }

            lock (s_lock)
            {
                // 时钟回拨、或上一轮已因计数用尽而把时间戳推进过，都按"不允许后退"处理
                long effective = Math.Max(ms, s_lastMs);

                if (effective == s_lastMs)
                {
                    // 12 bit 计数器用尽（4096 个/毫秒）时不回绕：
                    // 回绕会让同毫秒内的 UUID 出现逆序，破坏按时间排序的前提。
                    if (s_counter >= 0x0FFF)
                    {
                        s_lastMs = effective + 1;
                        s_counter = 0;
                    }
                    else
                    {
                        s_counter++;
                    }
                }
                else
                {
                    s_lastMs = effective;
                    // 新的一毫秒从随机值起步，避免可预测的固定序列。
                    // 只取低 11 bit，给同毫秒内的递增留出余量，减少用尽的概率。
                    s_counter = NextRandomInt() & 0x07FF;
                }

                randA = s_counter;
                return s_lastMs;
            }
        }

        private static ulong NextRandom62()
        {
            byte[] bytes = new byte[8];
            NextRandomBytes(bytes);
            return BitConverter.ToUInt64(bytes, 0) & 0x3FFFFFFFFFFFFFFFUL;
        }

        private static int NextRandomInt()
        {
            byte[] bytes = new byte[4];
            NextRandomBytes(bytes);
            return BitConverter.ToInt32(bytes, 0);
        }

        // 用 CSPRNG；拿不到时退化到 Guid，避免因平台限制直接抛异常
        private static void NextRandomBytes(byte[] buffer)
        {
            try
            {
                using (var rng = RandomNumberGenerator.Create())
                {
                    rng.GetBytes(buffer);
                }
            }
            catch (Exception)
            {
                Guid g = Guid.NewGuid();
                byte[] src = g.ToByteArray();
                Array.Copy(src, buffer, Math.Min(src.Length, buffer.Length));
            }
        }

        private static string Format(ulong high, ulong low)
        {
            // 按 UUID 的字段顺序重排：time_low(32) time_mid(16) time_hi(16) clock_seq(16) node(48)
            uint timeLow = (uint)(high >> 32);
            ushort timeMid = (ushort)(high >> 16);
            ushort timeHi = (ushort)(high & 0xFFFF);
            ushort clockSeq = (ushort)(low >> 48);
            ulong node = low & 0xFFFFFFFFFFFFUL;

            var sb = new StringBuilder(UUID_STRING_LENGTH);
            sb.Append(timeLow.ToString("x8"));
            sb.Append('-');
            sb.Append(timeMid.ToString("x4"));
            sb.Append('-');
            sb.Append(timeHi.ToString("x4"));
            sb.Append('-');
            sb.Append(clockSeq.ToString("x4"));
            sb.Append('-');
            sb.Append(node.ToString("x12"));
            return sb.ToString();
        }

        private static bool IsHex(char c)
        {
            return (c >= '0' && c <= '9')
                   || (c >= 'a' && c <= 'f')
                   || (c >= 'A' && c <= 'F');
        }

        private static uint HexValue(char c)
        {
            if (c >= '0' && c <= '9') return (uint)(c - '0');
            if (c >= 'a' && c <= 'f') return (uint)(c - 'a' + 10);
            if (c >= 'A' && c <= 'F') return (uint)(c - 'A' + 10);
            return 0;
        }
    }
}
