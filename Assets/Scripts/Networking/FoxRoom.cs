using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Unity.Collections;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;

[RequireComponent(typeof(NetworkManager), typeof(UnityTransport))]
public sealed partial class FoxRoom : MonoBehaviour
{
    public enum Mode { Relay, Direct }
    public enum Stage { Ready, Connecting, InRoom, Stopping }
    public enum Status { None, Connecting, LinkProject, InvalidCode, InvalidAddress, Full, RoomLookupFailed, CannotConnect, RelayError, Disconnected, Closed }

    public const int Capacity = 16;
    public const ushort DefaultPort = 7777;
    private const string RoomFullReason = "ROOM_FULL";

    [SerializeField] private NetworkTransport relayTransport;

    private readonly Dictionary<ulong, Vector2> pendingSpawns = new();
    private readonly List<NetworkFox> mageQueue = new(Capacity);
    private NetworkFox mageSpeaker;
    private uint mageTurn;
    private NetworkManager manager;
    private UnityTransport transport;
    private MatchArena arena;
    private int connectionAttempt;
    private double connectDeadline;

    public Stage State { get; private set; }
    public Status Message { get; private set; }
    public Mode ConnectionMode { get; private set; }
    public string ShareValue { get; private set; } = string.Empty;
    public bool IsHost { get; private set; }
    internal bool LocalPlayerInArena => LocalFox is { } fox && (fox.InMatchArena || fox.InTdMatch || fox.IsInSurvivalTrial);
    internal bool LocalPlayerInChallenge => LocalFox?.IsInChallenge == true;
    private NetworkFox LocalFox => manager.LocalClient?.PlayerObject?.GetComponent<NetworkFox>();
    internal int SkillPointLimit => arena.SkillPointLimit;
    internal bool ArenaFreeMode => arena.FreeMode;
    internal byte RaidMaxRounds => arena.RaidMaxRoundsConfig;
    internal ushort RaidBlessingMask => arena.RaidBlessingMaskConfig;
    internal ushort RaidPrepTimeout => arena.RaidPrepTimeoutConfig;
    internal bool RaidBossIncarnation => arena.RaidBossIncarnationConfig;
    internal byte RaidAiPersonality => arena.RaidAiPersonalityConfig;
    internal byte RaidAiHeroCount => arena.RaidAiHeroCountConfig;
    internal bool CanConfigureArenaRules => State == Stage.InRoom && IsHost && arena.CanSetRoomRules && TdMatchManager.Active?.HasActiveRound != true;
    internal bool SetArenaFreeMode(bool free) => CanConfigureArenaRules && arena.TrySetFreeMode(free);
    internal bool SetSkillPointLimit(int limit) => CanConfigureArenaRules && arena.TrySetSkillPointLimit(limit);
    internal bool SetBossClient(ulong clientId) => CanConfigureArenaRules && arena.TrySetBossClient(clientId);
    internal bool SetRaidMaxRounds(byte rounds) => CanConfigureArenaRules && arena.TrySetRaidMaxRounds(rounds);
    internal bool SetRaidBlessingMask(ushort mask) => CanConfigureArenaRules && arena.TrySetRaidBlessingMask(mask);
    internal bool SetRaidPrepTimeout(ushort seconds) => CanConfigureArenaRules && arena.TrySetRaidPrepTimeout(seconds);
    internal bool SetRaidBossIncarnation(bool enabled) => CanConfigureArenaRules && arena.TrySetRaidBossIncarnation(enabled);
    internal bool SetRaidAiPersonality(byte personality) => CanConfigureArenaRules && arena.TrySetRaidAiPersonality(personality);
    internal bool SetRaidAiHeroCount(byte count) => CanConfigureArenaRules && arena.TrySetRaidAiHeroCount(count);
    internal bool PublishBalanceTuning(string wire) => State == Stage.InRoom && IsHost && arena.TryPublishBalanceTuning(wire);

    public bool HasRelayProject
    {
        get
        {
#if ISO_FOX_UOS_RELAY
            return relayTransport is Unity.Sync.Relay.Transport.Netcode.RelayTransportNetcode;
#else
            return false;
#endif
        }
    }

    public int Players
    {
        get
        {
            if (State != Stage.InRoom || manager.SpawnManager == null)
                return 0;

            int count = 0;
            foreach (NetworkObject item in manager.SpawnManager.SpawnedObjectsList)
            {
                if (item.IsPlayerObject)
                    ++count;
            }
            return count;
        }
    }

    private void Awake()
    {
        manager = GetComponent<NetworkManager>();
        manager.NetworkConfig.ProtocolVersion = 62;
        arena = GetComponent<MatchArena>();
        if (arena == null)
            arena = gameObject.AddComponent<MatchArena>();
        gameObject.AddComponent<ChallengeStage>().Initialize();
        gameObject.AddComponent<TdMatchManager>();
        transport = GetComponent<UnityTransport>();
        manager.ConnectionApprovalCallback = Approve;
        manager.OnClientConnectedCallback += OnConnected;
        manager.OnClientDisconnectCallback += OnDisconnected;
        manager.OnTransportFailure += OnTransportFailure;
    }

    private void OnDestroy()
    {
        ++connectionAttempt;
        if (manager == null)
            return;

        manager.OnClientConnectedCallback -= OnConnected;
        manager.OnClientDisconnectCallback -= OnDisconnected;
        manager.OnTransportFailure -= OnTransportFailure;
    }

    private void Update()
    {
        if (State == Stage.Connecting)
        {
            if (ConnectionMode == Mode.Relay && manager.IsConnectedClient && !string.IsNullOrEmpty(ShareValue))
                EnterRoom();
            else if (Time.unscaledTimeAsDouble > connectDeadline)
                Stop(Status.CannotConnect);
        }
        if (State == Stage.Stopping && !manager.IsListening && !manager.ShutdownInProgress)
            ResetRoom();
    }

    private void LateUpdate()
    {
        if (State != Stage.InRoom || !manager.IsServer)
            return;

        var clients = manager.ConnectedClientsList;
        mageQueue.RemoveAll(static player => player == null || !player.CanQueueForMage);
        foreach (NetworkClient client in clients)
        {
            NetworkFox player = client.PlayerObject != null ? client.PlayerObject.GetComponent<NetworkFox>() : null;
            if (player != null && player.CanQueueForMage && !mageQueue.Contains(player))
                mageQueue.Add(player);
        }

        NetworkFox next = mageQueue.Count == 0 ? null : mageQueue[0];
        double now = Time.unscaledTimeAsDouble;
        if (next != mageSpeaker)
        {
            if (mageSpeaker != null)
                mageSpeaker.EndMageTurn();
            mageSpeaker = next;
            if (mageSpeaker != null)
            {
                if (++mageTurn == 0)
                    ++mageTurn;
                mageSpeaker.BeginMageTurn(mageTurn);
            }
        }

        FixedString128Bytes overhead = mageSpeaker != null && !mageSpeaker.HasMageShortcutDialogue
            ? mageSpeaker.GetMageLine(now, true) : default;
        foreach (NetworkClient client in clients)
        {
            if (client.PlayerObject != null && client.PlayerObject.IsSpawned
                && client.PlayerObject.TryGetComponent(out NetworkFox player))
            {
                bool speaking = player == mageSpeaker;
                if (!player.TryGetMageShortcutLine(now, out FixedString128Bytes continuation) && !speaking)
                    continuation = player.GetMageLine(now, false);
                player.SyncMageLine(speaking ? mageTurn : 0, overhead,
                    continuation);
            }
        }
    }

    public void Create(Mode mode) => Connect(mode, true, string.Empty);
    public void Join(Mode mode, string value) => Connect(mode, false, value);
    public void Leave() => Stop(Status.Closed);

    public void ClearNotice()
    {
        if (State == Stage.Ready)
            Message = Status.None;
    }

    private void Connect(Mode mode, bool hosting, string value)
    {
        if (State != Stage.Ready)
            return;

        string address = "127.0.0.1";
        ushort port = DefaultPort;
        string roomCode = value.Trim();
        if (mode == Mode.Relay && !HasRelayProject)
        {
            Message = Status.LinkProject;
            return;
        }
        if (!hosting && mode == Mode.Relay && !IsRoomCode(roomCode))
        {
            Message = Status.InvalidCode;
            return;
        }
        if (!hosting && mode == Mode.Direct && !TryEndpoint(value, out address, out port))
        {
            Message = Status.InvalidAddress;
            return;
        }

        int attempt = ++connectionAttempt;
        ConnectionMode = mode;
        IsHost = hosting;
        State = Stage.Connecting;
        Message = Status.Connecting;
        connectDeadline = Time.unscaledTimeAsDouble + 25d;

        try
        {
            if (mode == Mode.Relay)
            {
#if ISO_FOX_UOS_RELAY
                StartCoroutine(ConnectRelay(hosting, roomCode, attempt));
#endif
                return;
            }

            transport.UseWebSockets = false;
            transport.SetConnectionData(address, port, hosting ? "0.0.0.0" : null);
            ShareValue = hosting ? $"{LocalAddress()}:{port}" : $"{address}:{port}";
            StartNetwork(transport, hosting, attempt);
        }
        catch (Exception failure)
        {
            if (!IsCurrentAttempt(attempt))
                return;

            Debug.LogWarning($"Room connection failed ({failure.GetType().Name}).");
            Stop(mode == Mode.Relay ? Status.RelayError : Status.CannotConnect);
        }
    }

    private void StartNetwork(NetworkTransport selectedTransport, bool hosting, int attempt)
    {
        manager.NetworkConfig.NetworkTransport = selectedTransport;
        connectDeadline = Time.unscaledTimeAsDouble + 15d;
        bool started = hosting ? manager.StartHost() : manager.StartClient();
        if (!started && IsCurrentAttempt(attempt))
            Stop(Status.CannotConnect);
    }

    private bool IsCurrentAttempt(int attempt) => this != null && attempt == connectionAttempt && State == Stage.Connecting;

    private void Stop(Status reason)
    {
        if (State == Stage.Stopping)
            return;

        ++connectionAttempt;
        Message = reason;
        if (manager.IsListening || manager.ShutdownInProgress)
        {
            State = Stage.Stopping;
            if (!manager.ShutdownInProgress)
                manager.Shutdown();
        }
        else
        {
            ResetRoom();
        }
    }

    private void ResetRoom()
    {
        pendingSpawns.Clear();
        mageQueue.Clear();
        mageSpeaker = null;
        ShareValue = string.Empty;
        IsHost = false;
        State = Stage.Ready;
    }

    private void OnConnected(ulong clientId)
    {
        pendingSpawns.Remove(clientId);
        if (clientId == manager.LocalClientId && State == Stage.Connecting && ConnectionMode == Mode.Direct)
            EnterRoom();
    }

    private void EnterRoom()
    {
        State = Stage.InRoom;
        Message = Status.None;
    }

    private void OnDisconnected(ulong clientId)
    {
        pendingSpawns.Remove(clientId);
        mageQueue.RemoveAll(player => player == null || player.OwnerClientId == clientId);
        if (clientId != manager.LocalClientId || State == Stage.Stopping || State == Stage.Ready)
            return;

        Status reason = State == Stage.Connecting ? Status.CannotConnect : Status.Disconnected;
        if (manager.DisconnectReason == RoomFullReason)
            reason = Status.Full;
        Stop(reason);
    }

    private void OnTransportFailure()
    {
        if (State == Stage.Connecting || State == Stage.InRoom)
            Stop(State == Stage.Connecting ? Status.CannotConnect : Status.Disconnected);
    }

    private void Approve(NetworkManager.ConnectionApprovalRequest request, NetworkManager.ConnectionApprovalResponse response)
    {
        if (manager.ConnectedClientsIds.Count + pendingSpawns.Count < Capacity && TrySpawn(out Vector2 spawn))
        {
            pendingSpawns[request.ClientNetworkId] = spawn;
            response.Approved = true;
            response.CreatePlayerObject = true;
            response.Position = new Vector3(spawn.x, spawn.y, 0f);
            response.Rotation = Quaternion.identity;
        }
        else
        {
            response.Approved = false;
            response.Reason = RoomFullReason;
        }
    }

    internal bool TrySpawn(out Vector2 result)
    {
        Physics2D.SyncTransforms();
        for (int index = 0; index < Capacity; index++)
        {
            Vector2 point = CapitalLayout.SpawnSlot(index);
            if (pendingSpawns.ContainsValue(point) || Physics2D.OverlapBox(point, Vector2.one, 0f) != null)
                continue;

            result = point;
            return true;
        }
        result = default;
        return false;
    }

    private static bool IsRoomCode(string code)
    {
        if (code.Length == 0 || code.Length > 64)
            return false;
        foreach (char character in code)
        {
            if (!char.IsLetterOrDigit(character) && character != '-' && character != '_')
                return false;
        }
        return true;
    }

    private static bool TryEndpoint(string value, out string address, out ushort port)
    {
        address = string.Empty;
        port = DefaultPort;
        string[] fields = value.Trim().Split(':');
        if (fields.Length > 2 || !IPAddress.TryParse(fields[0], out IPAddress ip) || ip.AddressFamily != AddressFamily.InterNetwork)
            return false;
        if (fields.Length == 2 && (!ushort.TryParse(fields[1], out port) || port == 0))
            return false;
        address = ip.ToString();
        return true;
    }

    private static string LocalAddress()
    {
        string fallback = "127.0.0.1";
        try
        {
            foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up || adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;

                var properties = adapter.GetIPProperties();
                foreach (UnicastIPAddressInformation endpoint in properties.UnicastAddresses)
                {
                    if (endpoint.Address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(endpoint.Address))
                        continue;

                    fallback = endpoint.Address.ToString();
                    if (properties.GatewayAddresses.Count > 0)
                        return fallback;
                }
            }
        }
        catch (NetworkInformationException)
        {
            // Address discovery is optional. The listener still binds to all interfaces.
        }
        return fallback;
    }
}
