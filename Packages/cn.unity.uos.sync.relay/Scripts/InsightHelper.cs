using System;
using System.Collections.Generic;
using Unity.UOS.Insight;

namespace Unity.Sync.Relay
{
    internal static class InsightHelper
    {
        public static void JoinRoom(string roomId, params (string key, object value)[] properties)
        {
            InsightSDK.SetSuperProperties(new Dictionary<string, object>()
            {
                ["room_id"] = roomId,
                ["room_session_id"] = Guid.NewGuid().ToString()
            });
            ReportEvent("join_room", properties);
            InsightSDK.IsInRoom = true;
        }

        public static void LeaveRoom()
        {
            if (!InsightSDK.IsInRoom)
            {
                return;
            }

            ReportEvent("leave_room");
            InsightSDK.UnsetSuperProperties("room_id", "room_session_id");
            InsightSDK.IsInRoom = false;
        }

        public static void ReportEvent(string eventName, params (string key, object value)[] properties)
        {
            InsightSDK.ReportEvent(eventName, properties);
        }
    }
}