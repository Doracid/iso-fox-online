#if ISO_FOX_UOS_RELAY
using System;
using System.Collections;
using Unity.Sync.Relay;
using Unity.Sync.Relay.Lobby;
using Unity.Sync.Relay.Model;
using Unity.Sync.Relay.Transport.Netcode;
using UnityEngine;

public sealed partial class FoxRoom
{
    private readonly string relayPlayerId = Guid.NewGuid().ToString("D");

    private IEnumerator ConnectRelay(bool hosting, string code, int attempt)
    {
        var relay = (RelayTransportNetcode)relayTransport;
        relay.SetPlayerData(relayPlayerId, "Fox-" + relayPlayerId.Substring(0, 8));
        var callbacks = new RelayCallbacks();
        callbacks.RegisterConnectToRelayServer((status, relayRoom) =>
        {
            if (!IsCurrentAttempt(attempt))
                return;
            if (status != (uint)RelayCode.OK || relayRoom == null)
            {
                FailRelay(attempt, "连接", status);
                return;
            }

            ShareValue = hosting ? relayRoom.RoomCode : code;
            if (!IsRoomCode(ShareValue ?? string.Empty))
                FailRelay(attempt, "读取房间码", status);
        });
        callbacks.RegisterHeartbeatTimout(() =>
        {
            if (attempt == connectionAttempt && State != Stage.Stopping)
                Stop(State == Stage.Connecting ? Status.RelayError : Status.Disconnected);
        });
        relay.SetCallbacks(callbacks);

        if (hosting)
        {
            return LobbyService.AsyncCreateRoom(new CreateRoomRequest
            {
                Name = "Iso Fox Online",
                Namespace = "IsoFoxOnline",
                MaxPlayers = Capacity,
                OwnerId = relayPlayerId,
                Visibility = LobbyRoomVisibility.Public
            }, response =>
            {
                if (!IsCurrentAttempt(attempt))
                    return;
                if (response == null || response.Code != (uint)RelayCode.OK || response.Status != LobbyRoomStatus.ServerAllocated)
                {
                    FailRelay(attempt, "创建房间", response?.Code);
                    return;
                }

                StartRelayNetwork(relay, true, attempt, () => relay.SetRoomData(response));
            });
        }

        return LobbyService.AsyncQueryRoomByRoomCode(code, response =>
        {
            if (!IsCurrentAttempt(attempt))
                return;
            if (response == null || response.Code != (uint)RelayCode.OK)
            {
                FailRelay(attempt, "查找房间", response?.Code, Status.RoomLookupFailed);
                return;
            }

            StartRelayNetwork(relay, false, attempt, () => relay.SetRoomData(response));
        });
    }

    private void StartRelayNetwork(RelayTransportNetcode relay, bool hosting, int attempt, Action setRoomData)
    {
        try
        {
            setRoomData();
            StartNetwork(relay, hosting, attempt);
        }
        catch (Exception failure)
        {
            Debug.LogWarning($"Sync Relay 传输启动失败 ({failure.GetType().Name})。");
            if (IsCurrentAttempt(attempt))
                Stop(Status.RelayError);
        }
    }

    private void FailRelay(int attempt, string action, uint? code, Status status = Status.RelayError)
    {
        if (!IsCurrentAttempt(attempt))
            return;
        Debug.LogWarning($"Sync Relay {action}失败，结果代码 {code?.ToString() ?? "无"}。");
        Stop(status);
    }
}
#endif
