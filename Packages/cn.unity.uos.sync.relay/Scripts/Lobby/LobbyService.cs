using System;
using System.Collections;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Unity.Sync.Relay.Model;
using Unity.UOS.Insight;
using Unity.UOS.Networking;
using UnityEngine;
using UnityEngine.Networking;
using Random = UnityEngine.Random;

namespace Unity.Sync.Relay.Lobby
{
    /// <summary>
    /// 
    /// </summary>
    public class LobbyService
    {
        // API调用默认超时30秒
        public static int DefaultApiTimeout = 30;

        public static string LobbyDomain =
            Endpoints.SyncEndpoint.ToString().Remove(Endpoints.SyncEndpoint.ToString().Length - 1);

        public static string PackageVersion = "1.2.9";

        /// <summary>
        /// 异步列出房间列表（根据条件）
        /// </summary>
        /// <param name="request"></param>
        /// <param name="callback"></param>
        /// <returns></returns>
        public static IEnumerator AsyncListRoom(ListRoomRequest request, Action<ListRoomResponse> callback)
        {
            var url = LobbyDomain + "/api/rooms";
            // Dictionary<string, string> dict = request.ToDictionay();
            // byte[] ps = UnityWebRequest.SerializeSimpleForm(dict);
            //var uri = url + "?" + Encoding.UTF8.GetString(ps);
            var queryString = request.ToQueryString();
            var uri = String.IsNullOrEmpty(queryString) ? url : url + "?" + queryString;

            using (UnityWebRequest webRequest = UnityWebRequest.Get(uri))
            {
                // webRequest.SetRequestHeader("x-Region", ((int)region).ToString());
                // Request and wait for the desired page.

                webRequest.timeout = 10; // 单位为秒

                // webRequest.SetRequestHeader(APPID_KEY, RelaySettings.UosAppId);
                ConfigAuthentication(webRequest);
                yield return webRequest.SendWebRequest();
                var result = webRequest.downloadHandler.text;
                LobbyErrorResponse lobbyErrorResponse;

                switch (webRequest.result)
                {
                    case UnityWebRequest.Result.ConnectionError:
                    case UnityWebRequest.Result.DataProcessingError:
                    case UnityWebRequest.Result.ProtocolError:
                        // 比如创建房间个数超过limit
                        Debug.LogErrorFormat("list room on lobby fail!, code: {0} err: {1}", webRequest.error, result);
                        lobbyErrorResponse = LobbyUtility.ParseLobbyErrorResponse(result);
                        callback?.Invoke(LobbyUtility.Fail<ListRoomResponse>(lobbyErrorResponse, RelayCode.LobbyQueryRoomFailed));
                        break;
                    case UnityWebRequest.Result.Success:
                        Debug.LogFormat("list room on lobby, response: {0}", result);
                        var resp = JsonConvert.DeserializeObject<ListRoomResponseDto>(result);
                        var resp2 = ListRoomResponseDto.Create(resp);
                        resp2.Code = (uint)RelayCode.OK;
                        // InsightSDK.ReportEvent("list_rooms",
                        //     ("room_namespace", request.Namespace),
                        //     ("owner_id", request.OwnerId));
                        callback.Invoke(resp2);
                        break;
                    default:
                        Debug.LogErrorFormat(
                            "list room fail for unknown reason. current result {0} - {1}. Error : {2} ",
                            webRequest.result, result, webRequest.error);
                        lobbyErrorResponse = LobbyUtility.ParseLobbyErrorResponse(result);
                        callback?.Invoke(LobbyUtility.Fail<ListRoomResponse>(lobbyErrorResponse, RelayCode.LobbyQueryRoomFailed));
                        break;
                }
            }
            // yield break;
        }

        /// <summary>
        /// 异步查询房间信息
        /// </summary>
        /// <param name="roomId"></param>
        /// <param name="callback"></param>
        /// <returns></returns>
        public static IEnumerator AsyncQueryRoom(String roomId, Action<QueryRoomResponse> callback)
        {
            string url = LobbyDomain + "/api/rooms/" + roomId;

            using (UnityWebRequest webRequest = UnityWebRequest.Get(url))
            {
                webRequest.timeout = 10; // 单位为秒
                // webRequest.SetRequestHeader(APPID_KEY, RelaySettings.UosAppId);
                // webRequest.SetRequestHeader(AUTH_KEY, basicAuth);
                ConfigAuthentication(webRequest);
                yield return webRequest.SendWebRequest();
                var result = webRequest.downloadHandler.text;
                LobbyErrorResponse lobbyErrorResponse;

                switch (webRequest.result)
                {
                    case UnityWebRequest.Result.ConnectionError:
                    case UnityWebRequest.Result.DataProcessingError:
                    case UnityWebRequest.Result.ProtocolError:
                        Debug.LogErrorFormat("query room on lobby fail!, code: {0}, err1: {1}, err2: {2}",
                            webRequest.error, webRequest.downloadHandler.error, webRequest.downloadHandler.text);
                        lobbyErrorResponse = LobbyUtility.ParseLobbyErrorResponse(result);
                        callback?.Invoke(LobbyUtility.Fail<QueryRoomResponse>(lobbyErrorResponse, RelayCode.LobbyQueryRoomFailed));
                        break;

                    case UnityWebRequest.Result.Success:
                        Debug.LogFormat("join room on lobby success!, content: {0}", result);
                        var dto = JsonConvert.DeserializeObject<QueryRoomResponseDto>(result);
                        if (dto != null)
                        {
                            var resp = QueryRoomResponseDto.Create(dto);
                            resp.Code = (uint)RelayCode.OK;
                            callback?.Invoke(resp);
                        }
                        else
                        {
                            Debug.Log("parse query room data fail");
                            callback?.Invoke(new QueryRoomResponse(RelayCode.LobbyQueryRoomFailed));
                        }

                        break;
                    default:
                        Debug.LogErrorFormat(
                            "query room fail for unknown reason. current result {0} - {1}. Error : {2} ",
                            webRequest.result, result, webRequest.error);
                        lobbyErrorResponse = LobbyUtility.ParseLobbyErrorResponse(result);
                        callback?.Invoke(LobbyUtility.Fail<QueryRoomResponse>(lobbyErrorResponse, RelayCode.LobbyQueryRoomFailed));
                        break;
                }
            }
            // yield break;
        }

        /// <summary>
        /// 异步创建房间
        /// </summary>
        /// <param name="req"></param>
        /// <param name="callback"></param>
        /// <returns></returns>
        public static IEnumerator AsyncCreateRoom(CreateRoomRequest req, Action<CreateRoomResponse> callback)
        {
            var url = LobbyDomain + "/api/rooms";

            var checkCode = req.Check();
            if (checkCode != RelayCode.OK)
            {
                callback?.Invoke(new CreateRoomResponse(checkCode, "invalid request"));
                yield break;
            }

            // *) 发生了变化
            var reqDto = CreateLobbyRoomRequestDto.Create(req);
            var jsonData = JsonConvert.SerializeObject(reqDto);

            CreateRoomResponse resp = null;
            LobbyErrorResponse lobbyErrorResponse = new LobbyErrorResponse();

            using (UnityWebRequest webRequest = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPOST))
            {
                webRequest.timeout = DefaultApiTimeout; // 单位为秒
                DownloadHandler downloadHandler = new DownloadHandlerBuffer();
                webRequest.downloadHandler = downloadHandler;
                webRequest.SetRequestHeader("Content-Type", "application/json;charset=utf-8");
                // webRequest.SetRequestHeader(APPID_KEY, RelaySettings.UosAppId);
                // webRequest.SetRequestHeader(AUTH_KEY, basicAuth);
                ConfigAuthentication(webRequest);
                byte[] bodyRaw = Encoding.UTF8.GetBytes(jsonData);
                webRequest.uploadHandler = new UploadHandlerRaw(bodyRaw);
                yield return webRequest.SendWebRequest();
                var result = webRequest.downloadHandler.text;

                switch (webRequest.result)
                {
                    case UnityWebRequest.Result.ConnectionError:
                    case UnityWebRequest.Result.DataProcessingError:
                    case UnityWebRequest.Result.ProtocolError:
                        Debug.LogErrorFormat("create room on lobby fail!, code: {0}, err1: {1}, err2: {2}",
                            webRequest.error, webRequest.downloadHandler.error, webRequest.downloadHandler.text);
                        lobbyErrorResponse = LobbyUtility.ParseLobbyErrorResponse(result);
                        break;

                    case UnityWebRequest.Result.Success:
                        Debug.LogFormat("create room on lobby success!, content: {0}", result);
                        CreateRoomResponseDto dto = JsonConvert.DeserializeObject<CreateRoomResponseDto>(result);
                        if (dto != null)
                        {
                            resp = CreateRoomResponseDto.Create(dto);
                        }

                        break;
                }

                webRequest.uploadHandler.Dispose();
            }

            if (resp == null || string.IsNullOrEmpty(resp.RoomUuid))
            {
                callback?.Invoke(LobbyUtility.Fail<CreateRoomResponse>(lobbyErrorResponse, RelayCode.LobbyRoomUnknown));
                yield break;
            }

            LobbyRoomStatus curStatus = resp.Status;
            if (curStatus == LobbyRoomStatus.ServerAllocated)
            {
                Debug.Log("Create Room Successfully");
                resp.Code = (uint)RelayCode.OK;
                InsightSDK.SetAccount(resp.OwnerId);
                InsightHelper.ReportEvent("create_room",
                    ("room_id", resp.RoomUuid),
                    ("room_name", resp.Name),
                    ("room_namespace", resp.Namespace),
                    ("max_players", resp.MaxPlayers),
                    ("room_visibility", resp.Visibility.ToString()),
                    ("profile_id", reqDto.RoomProfileUuid),
                    ("owner_id", resp.OwnerId));
                callback?.Invoke(resp);
                yield break;
            }
            else if (curStatus == LobbyRoomStatus.Created)
            {
                QueryRoomResponse resp2 = null;
                string roomId = resp.RoomUuid;
                // 轮询期间一旦出现致命错误就直接返回，避免同一请求多次回调
                bool pollFailed = false;
                // 进行下一步的尝试
                for (int i = 0; i < 5; i++)
                {
                    string url2 = LobbyDomain + "/api/rooms/" + roomId;
                    // 进行几次查询调用
                    using (UnityWebRequest webRequest = UnityWebRequest.Get(url2))
                    {
                        webRequest.timeout = 2; // 单位为秒
                        // webRequest.SetRequestHeader(APPID_KEY, RelaySettings.UosAppId);
                        // webRequest.SetRequestHeader(AUTH_KEY, basicAuth);
                        ConfigAuthentication(webRequest);
                        yield return webRequest.SendWebRequest();
                        var result = webRequest.downloadHandler.text;

                        switch (webRequest.result)
                        {
                            case UnityWebRequest.Result.ConnectionError:
                            case UnityWebRequest.Result.DataProcessingError:
                            case UnityWebRequest.Result.ProtocolError:
                                Debug.LogErrorFormat("join room on lobby fail!, code: {0}, err1: {1}, err2: {2}",
                                    webRequest.error, webRequest.downloadHandler.error,
                                    webRequest.downloadHandler.text);
                                lobbyErrorResponse = LobbyUtility.ParseLobbyErrorResponse(result);
                                pollFailed = true;
                                callback?.Invoke(LobbyUtility.Fail<CreateRoomResponse>(lobbyErrorResponse, RelayCode.LobbyQueryRoomFailed));
                                break;

                            case UnityWebRequest.Result.Success:
                                Debug.LogFormat("join room on lobby success!, content: {0}", result);
                                QueryRoomResponseDto dto = JsonConvert.DeserializeObject<QueryRoomResponseDto>(result);
                                if (dto != null)
                                {
                                    resp2 = QueryRoomResponseDto.Create(dto);
                                }

                                break;
                        }
                    }

                    // 查询失败属于致命错误，不再继续轮询（否则会重复回调）
                    if (pollFailed)
                    {
                        yield break;
                    }

                    if (resp2 != null && resp2.Status == LobbyRoomStatus.ServerAllocated)
                    {
                        break;
                    }

                    yield return new WaitForSeconds(1);
                }

                if (resp2 == null)
                {
                    Debug.LogError("Create room fail, try to query room, still fail");
                    callback?.Invoke(new CreateRoomResponse(RelayCode.LobbyCreateRoomFailed));
                    yield break;
                }

                // 轮询次数耗尽但房间仍未进入 SERVER_ALLOCATED（仍停留在 CREATED，即分配未完成）。
                // 正常情况下建房接口直接返回 SERVER_ALLOCATED 并携带完整 ServerInfo，走不到这里；
                // 仅当服务端分配较慢时才会进入。此时若按原逻辑继续构造响应，会返回 Code=OK 但
                // ServerInfo 为空的"成功"，调用方要等到 StartHost/StartClient 时才失败且看不出原因。
                if (resp2.Status != LobbyRoomStatus.ServerAllocated)
                {
                    Debug.LogErrorFormat("Create room polling exhausted, room {0} status is {1}",
                        resp2.RoomUuid, LobbyRoomStatusHelper.ValueOf(resp2.Status));
                    callback?.Invoke(new CreateRoomResponse(RelayCode.LobbyCreateRoomFailedForPollingExhausted,
                        string.Format("room status is {0} after polling",
                            LobbyRoomStatusHelper.ValueOf(resp2.Status))));
                    yield break;
                }

                CreateRoomResponse createRoomResponse = new CreateRoomResponse()
                {
                    Name = resp2.Name,
                    RoomUuid = resp2.RoomUuid,
                    OwnerId = resp2.OwnerId,
                    Namespace = resp2.Namespace,
                    JoinCode = resp2.JoinCode,
                    ServerInfo = resp2.ServerInfo,
                    Status = resp2.Status,
                    MaxPlayers = resp2.MaxPlayers,
                    Visibility = resp2.Visibility,
                    CustomProperties = resp2.CustomProperties,
                };
                createRoomResponse.Code = (uint)RelayCode.OK;
                InsightSDK.SetAccount(resp.OwnerId);
                InsightHelper.ReportEvent("create_room",
                    ("room_id", resp.RoomUuid),
                    ("room_name", resp.Name),
                    ("room_namespace", resp.Namespace),
                    ("max_players", resp.MaxPlayers),
                    ("room_visibility", resp.Visibility.ToString()),
                    ("profile_id", reqDto.RoomProfileUuid),
                    ("owner_id", resp.OwnerId));
                callback?.Invoke(createRoomResponse);
            }
            else
            {
                Debug.LogErrorFormat("Create Room Fail, lobby allocate room status: {0}",
                    LobbyRoomStatusHelper.ValueOf(curStatus));
                callback?.Invoke(new CreateRoomResponse(RelayCode.LobbyCreateRoomFailed));
            }
            // yield break;
        }

        /// <summary>
        /// 创建或加入房间（若房间已存在则直接加入）。
        ///
        /// 与 AsyncCreateRoom 的差别：本接口对同一个 RoomUUID 是幂等的。
        ///  - 房间不存在 → 创建新房间，请求里的 OwnerId 成为房间房主；
        ///  - 房间已存在 → 直接返回该房间信息，请求方作为普通玩家加入。
        ///
        /// Request里的房间UUID是必传的，且目前只支持uuid v7格式。
        /// 用户可传入自己实现的符合格式的uuid，或者用我们提供的方法 <see cref="RoomUuidV7.NewUuid"/> 。
        /// 
        /// 回调中可通过 <see cref="CreateOrJoinRoomResponse.IsOwner"/> 判断当前实例是房主还是普通玩家，
        /// 房主走 StartHost / StartServer，其他玩家走 StartClient。
        /// </summary>
        /// <param name="req"></param>
        /// <param name="callback"></param>
        /// <returns></returns>
        public static IEnumerator AsyncCreateOrJoinRoom(CreateOrJoinRoomRequest req,
            Action<CreateOrJoinRoomResponse> callback)
        {
            var checkCode = req.Check();
            if (checkCode != RelayCode.OK)
            {
                callback?.Invoke(new CreateOrJoinRoomResponse(checkCode, "invalid request"));
                yield break;
            }

            var url = LobbyDomain + "/api/rooms/" + req.RoomUUID + "/create-or-join";

            // *) 发生了变化
            var reqDto = CreateOrJoinRoomRequestDto.Create(req);
            var jsonData = JsonConvert.SerializeObject(reqDto);

            CreateOrJoinRoomResponse resp = null;
            LobbyErrorResponse lobbyErrorResponse = new LobbyErrorResponse();
            // 请求阶段是否出现致命错误；失败分支已回调过，避免末尾再回调一次
            bool requestFailed = false;

            using (UnityWebRequest webRequest = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPOST))
            {
                webRequest.timeout = DefaultApiTimeout; // 单位为秒
                DownloadHandler downloadHandler = new DownloadHandlerBuffer();
                webRequest.downloadHandler = downloadHandler;
                webRequest.SetRequestHeader("Content-Type", "application/json;charset=utf-8");
                ConfigAuthentication(webRequest);
                byte[] bodyRaw = Encoding.UTF8.GetBytes(jsonData);
                webRequest.uploadHandler = new UploadHandlerRaw(bodyRaw);
                yield return webRequest.SendWebRequest();
                var result = webRequest.downloadHandler.text;

                switch (webRequest.result)
                {
                    case UnityWebRequest.Result.ConnectionError:
                    case UnityWebRequest.Result.DataProcessingError:
                    case UnityWebRequest.Result.ProtocolError:
                        Debug.LogErrorFormat("create or join room on lobby fail!, code: {0}, err1: {1}, err2: {2}",
                            webRequest.error, webRequest.downloadHandler.error, webRequest.downloadHandler.text);
                        lobbyErrorResponse = LobbyUtility.ParseLobbyErrorResponse(result);
                        requestFailed = true;
                        break;

                    case UnityWebRequest.Result.Success:
                        Debug.LogFormat("create or join room on lobby success!, content: {0}", result);
                        CreateOrJoinRoomResponseDto dto = JsonConvert.DeserializeObject<CreateOrJoinRoomResponseDto>(result);
                        if (dto != null)
                        {
                            resp = CreateOrJoinRoomResponseDto.Create(dto);
                        }

                        break;
                    default:
                        Debug.LogErrorFormat(
                            "create or join room fail for unknown reason. current result {0} - {1}. Error : {2} ",
                            webRequest.result, result, webRequest.error);
                        lobbyErrorResponse = LobbyUtility.ParseLobbyErrorResponse(result);
                        requestFailed = true;
                        break;
                }

                webRequest.uploadHandler.Dispose();
            }

            if (requestFailed)
            {
                callback?.Invoke(LobbyUtility.Fail<CreateOrJoinRoomResponse>(lobbyErrorResponse,
                    RelayCode.LobbyCreateOrJoinRoomFailed));
                yield break;
            }

            if (resp == null || string.IsNullOrEmpty(resp.RoomUuid))
            {
                callback?.Invoke(new CreateOrJoinRoomResponse(RelayCode.LobbyCreateOrJoinRoomFailed,
                    "parse create or join room response fail"));
                yield break;
            }

            // 服务端不会回填 JoinCode：private 房间的 joinCode 完全由调用方提供，
            // 这里用请求值补齐，保证后续 SetRoomData 时房间带着正确的 joinCode
            resp.JoinCode = req.JoinCode;

            LobbyRoomStatus curStatus = resp.Status;
            if (IsRoomJoinable(curStatus))
            {
                Debug.Log("CreateOrJoinRoom Successfully");
                resp.Code = (uint)RelayCode.OK;
                ReportCreateOrJoinResult(resp, reqDto.RoomProfileUuid, req.OwnerId);
                callback?.Invoke(resp);
                yield break;
            }
            else if (curStatus == LobbyRoomStatus.Created)
            {
                QueryRoomResponse resp2 = null;
                string roomId = resp.RoomUuid;
                // 轮询期间一旦出现致命错误就直接返回，避免同一请求多次回调
                bool pollFailed = false;
                // 进行下一步的尝试
                for (int i = 0; i < 5; i++)
                {
                    string url2 = LobbyDomain + "/api/rooms/" + roomId;
                    // 进行几次查询调用
                    using (UnityWebRequest webRequest = UnityWebRequest.Get(url2))
                    {
                        webRequest.timeout = 2; // 单位为秒
                        ConfigAuthentication(webRequest);
                        yield return webRequest.SendWebRequest();
                        var result = webRequest.downloadHandler.text;

                        switch (webRequest.result)
                        {
                            case UnityWebRequest.Result.ConnectionError:
                            case UnityWebRequest.Result.DataProcessingError:
                            case UnityWebRequest.Result.ProtocolError:
                                Debug.LogErrorFormat("query room on lobby fail!, code: {0}, err1: {1}, err2: {2}",
                                    webRequest.error, webRequest.downloadHandler.error,
                                    webRequest.downloadHandler.text);
                                lobbyErrorResponse = LobbyUtility.ParseLobbyErrorResponse(result);
                                pollFailed = true;
                                callback?.Invoke(LobbyUtility.Fail<CreateOrJoinRoomResponse>(lobbyErrorResponse,
                                    RelayCode.LobbyQueryRoomFailed));
                                break;

                            case UnityWebRequest.Result.Success:
                                Debug.LogFormat("query room on lobby success!, content: {0}", result);
                                QueryRoomResponseDto dto = JsonConvert.DeserializeObject<QueryRoomResponseDto>(result);
                                if (dto != null)
                                {
                                    resp2 = QueryRoomResponseDto.Create(dto);
                                }

                                break;
                        }
                    }

                    // 查询失败属于致命错误，不再继续轮询（否则会重复回调）
                    if (pollFailed)
                    {
                        yield break;
                    }

                    if (resp2 != null && IsRoomJoinable(resp2.Status))
                    {
                        break;
                    }

                    yield return new WaitForSeconds(1);
                }

                if (resp2 == null)
                {
                    Debug.LogError("Create or join room fail, try to query room, still fail");
                    callback?.Invoke(new CreateOrJoinRoomResponse(RelayCode.LobbyCreateOrJoinRoomFailed));
                    yield break;
                }

                // 轮询次数耗尽但房间仍未进入可加入状态（仍停留在 CREATED，即分配未完成）。
                // 此时若照常构造响应，会返回 Code=OK 但 ServerInfo 为空的"成功"，
                // 调用方要等到 StartHost/StartClient 时才失败且看不出原因。
                if (!IsRoomJoinable(resp2.Status))
                {
                    Debug.LogErrorFormat("Create or join room polling exhausted, room {0} status is {1}",
                        resp2.RoomUuid, LobbyRoomStatusHelper.ValueOf(resp2.Status));
                    callback?.Invoke(new CreateOrJoinRoomResponse(
                        RelayCode.LobbyCreateOrJoinRoomFailedForPollingExhausted,
                        string.Format("room status is {0} after polling",
                            LobbyRoomStatusHelper.ValueOf(resp2.Status))));
                    yield break;
                }

                CreateOrJoinRoomResponse createOrJoinRoomResponse = new CreateOrJoinRoomResponse()
                {
                    Name = resp2.Name,
                    RoomUuid = resp2.RoomUuid,
                    OwnerId = resp2.OwnerId,
                    Namespace = resp2.Namespace,
                    // QueryRoom 同样不会返回 joinCode，沿用请求里的值
                    JoinCode = req.JoinCode,
                    ServerInfo = resp2.ServerInfo,
                    Status = resp2.Status,
                    MaxPlayers = resp2.MaxPlayers,
                    Visibility = resp2.Visibility,
                    CustomProperties = resp2.CustomProperties,
                    RoomCode = resp2.RoomCode,
                    PlayerCount = resp2.PlayerCount,
                };
                createOrJoinRoomResponse.Code = (uint)RelayCode.OK;
                ReportCreateOrJoinResult(createOrJoinRoomResponse, reqDto.RoomProfileUuid, req.OwnerId);
                callback?.Invoke(createOrJoinRoomResponse);
            }
            else
            {
                Debug.LogErrorFormat("Create Or Join Room Fail, lobby allocate room status: {0}",
                    LobbyRoomStatusHelper.ValueOf(curStatus));
                callback?.Invoke(new CreateOrJoinRoomResponse(RelayCode.LobbyCreateOrJoinRoomFailed));
            }
            // yield break;
        }

        /// <summary>
        /// 房间是否已进入可连接状态（ServerInfo 已就绪）
        /// </summary>
        private static bool IsRoomJoinable(LobbyRoomStatus status)
        {
            return status == LobbyRoomStatus.ServerAllocated
                   || status == LobbyRoomStatus.Ready
                   || status == LobbyRoomStatus.Running;
        }

        /// <summary>
        /// create-or-join 的建房结果上报。
        ///
        /// 服务端不区分「本次是新建还是加入」，这里按 OwnerId 是否等于本次请求的玩家判断：
        ///   - 是房主 → 本次请求新建了房间，上报 create_room；
        ///   - 不是房主 → 本次是加入已有房间，<b>这里不上报</b>。
        /// </summary>
        private static void ReportCreateOrJoinResult(CreateOrJoinRoomResponse resp, string profileId,
            string playerId)
        {
            if (!resp.IsOwner(playerId))
            {
                return;
            }

            InsightSDK.SetAccount(resp.OwnerId);
            InsightHelper.ReportEvent("create_room",
                ("room_id", resp.RoomUuid),
                ("room_name", resp.Name),
                ("room_namespace", resp.Namespace),
                ("max_players", resp.MaxPlayers),
                ("room_visibility", resp.Visibility.ToString()),
                ("profile_id", profileId),
                ("owner_id", resp.OwnerId));
        }

        /// <summary>
        /// 异步关闭房间
        /// </summary>
        /// <param name="roomId"></param>
        /// <param name="callback"></param>
        /// <returns></returns>
        public static IEnumerator AsyncCloseRoom(string roomId, Action<CloseRoomResponse> callback)
        {
            // /api/rooms/:roomId/close
            var url = $"{LobbyDomain}/api/rooms/{roomId}/close";

            bool success = false;
            // 失败分支已经回调过，避免末尾的 success==false 再回调一次
            bool callbackInvoked = false;
            using (UnityWebRequest webRequest = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPOST))
            {
                webRequest.timeout = 10; // 单位为秒
                webRequest.SetRequestHeader("Content-Type", "application/json;charset=utf-8");
                // webRequest.SetRequestHeader(APPID_KEY, RelaySettings.UosAppId);
                // webRequest.SetRequestHeader(AUTH_KEY, basicAuth);
                ConfigAuthentication(webRequest);
                DownloadHandler downloadHandler = new DownloadHandlerBuffer();
                webRequest.downloadHandler = downloadHandler;
                // byte[] bodyRaw = Encoding.UTF8.GetBytes("");
                // webRequest.uploadHandler = new UploadHandlerRaw(bodyRaw);
                yield return webRequest.SendWebRequest();
                var result = webRequest.downloadHandler.text;
                LobbyErrorResponse lobbyErrorResponse;

                switch (webRequest.result)
                {
                    case UnityWebRequest.Result.ConnectionError:
                    case UnityWebRequest.Result.DataProcessingError:
                    case UnityWebRequest.Result.ProtocolError:
                        Debug.LogErrorFormat("close room on lobby fail!, code: {0}, err1: {1}, err2: {2}",
                            webRequest.error, webRequest.downloadHandler.error, webRequest.downloadHandler.text);
                        lobbyErrorResponse = LobbyUtility.ParseLobbyErrorResponse(result);
                        callbackInvoked = true;
                        callback?.Invoke(LobbyUtility.Fail<CloseRoomResponse>(lobbyErrorResponse, RelayCode.LobbyCloseRoomFailed));
                        break;

                    case UnityWebRequest.Result.Success:
                        Debug.LogFormat("close room on lobby success!, content: {0}", result);
                        success = true;
                        break;
                    default:
                        Debug.LogErrorFormat(
                            "close room fail for unknown reason. current result {0} - {1}. Error : {2} ",
                            webRequest.result, result, webRequest.error);
                        lobbyErrorResponse = LobbyUtility.ParseLobbyErrorResponse(result);
                        callbackInvoked = true;
                        callback?.Invoke(LobbyUtility.Fail<CloseRoomResponse>(lobbyErrorResponse, RelayCode.LobbyCloseRoomFailed));
                        break;
                }
            }

            if (success)
            {
                InsightHelper.ReportEvent("close_room",
                    ("room_id", roomId));
                callback?.Invoke(new CloseRoomResponse(RelayCode.OK));
            }
            else if (!callbackInvoked)
            {
                callback?.Invoke(new CloseRoomResponse(RelayCode.LobbyCloseRoomFailed));
            }
        }

        /// <summary>
        /// 更新房间状态，仅支持在 Ready 和 Running 之间切换
        /// </summary>
        /// <param name="roomId"></param>
        /// <param name="status"></param>
        /// <param name="callback"></param>
        /// <returns></returns>
        public static IEnumerator ChangeRoomStatus(String roomId, LobbyRoomStatus status,
            Action<ChangeRoomStatusResponse> callback)
        {
            var url = string.Format("{0}/api/rooms/{1}/status/{2}", LobbyDomain, roomId,
                LobbyRoomStatusHelper.ValueOf(status));

            if (status != LobbyRoomStatus.Ready && status != LobbyRoomStatus.Running)
            {
                Debug.Log("Only Support Ready and Running Status");
                // 必须回调，否则调用方永远等不到结果
                callback?.Invoke(new ChangeRoomStatusResponse(RelayCode.InvalidParam,
                    "only Ready and Running status are supported"));
                yield break;
            }

            using (UnityWebRequest webRequest = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPUT))
            {
                webRequest.timeout = DefaultApiTimeout; // 单位为秒
                DownloadHandler downloadHandler = new DownloadHandlerBuffer();
                webRequest.downloadHandler = downloadHandler;
                webRequest.SetRequestHeader("Content-Type", "application/json;charset=utf-8");
                ConfigAuthentication(webRequest);
                yield return webRequest.SendWebRequest();
                var result = webRequest.downloadHandler.text;
                LobbyErrorResponse lobbyErrorResponse;

                switch (webRequest.result)
                {
                    case UnityWebRequest.Result.ConnectionError:
                    case UnityWebRequest.Result.DataProcessingError:
                    case UnityWebRequest.Result.ProtocolError:
                        Debug.LogErrorFormat("change room status fail!, code: {0}, err1: {1}, err2: {2}",
                            webRequest.error, webRequest.downloadHandler.error, webRequest.downloadHandler.text);
                        lobbyErrorResponse = LobbyUtility.ParseLobbyErrorResponse(result);
                        callback?.Invoke(LobbyUtility.Fail<ChangeRoomStatusResponse>(lobbyErrorResponse, RelayCode.LobbyChangeRoomStatusFailed));
                        break;

                    case UnityWebRequest.Result.Success:
                        Debug.LogFormat("change room status success!, content: {0}", result);
                        callback?.Invoke(new ChangeRoomStatusResponse());
                        break;
                    default:
                        Debug.LogErrorFormat(
                            "change room status fail for unknown reason. current result {0} - {1}. Error : {2} ",
                            webRequest.result, result, webRequest.error);
                        lobbyErrorResponse = LobbyUtility.ParseLobbyErrorResponse(result);
                        callback?.Invoke(LobbyUtility.Fail<ChangeRoomStatusResponse>(lobbyErrorResponse, RelayCode.LobbyChangeRoomStatusFailed));
                        break;
                }

                webRequest.downloadHandler.Dispose();
            }
        }

        /// <summary>
        /// 快速加入房间，会返回随机可加入房间的信息
        /// </summary>
        /// <param name="request"></param>
        /// <param name="callback"></param>
        /// <returns></returns>
        public static IEnumerator QuickJoinRoom(QuickJoinRequest request, Action<QuickJoinResponse> callback)
        {
            var url = LobbyDomain + "/api/rooms/search";
            using (UnityWebRequest webRequest = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPOST))
            {
                webRequest.timeout = 10;

                var reqDto = QuickJoinRequestDto.Create(request);
                var jsonData = JsonConvert.SerializeObject(reqDto);

                webRequest.SetRequestHeader("Content-Type", "application/json;charset=utf-8");
                DownloadHandler downloadHandler = new DownloadHandlerBuffer();
                webRequest.downloadHandler = downloadHandler;
                ConfigAuthentication(webRequest);
                byte[] bodyRaw = Encoding.UTF8.GetBytes(jsonData);
                webRequest.uploadHandler = new UploadHandlerRaw(bodyRaw);

                yield return webRequest.SendWebRequest();
                var result = webRequest.downloadHandler.text;
                LobbyErrorResponse lobbyErrorResponse;

                switch (webRequest.result)
                {
                    case UnityWebRequest.Result.ConnectionError:
                    case UnityWebRequest.Result.DataProcessingError:
                    case UnityWebRequest.Result.ProtocolError:
                        Debug.LogErrorFormat("quick join room on lobby fail!, code: {0}; error : {1}", webRequest.error,
                            result);
                        lobbyErrorResponse = LobbyUtility.ParseLobbyErrorResponse(result);
                        callback?.Invoke(LobbyUtility.Fail<QuickJoinResponse>(lobbyErrorResponse, RelayCode.LobbyQuickJoinRoomFailed));
                        break;
                    case UnityWebRequest.Result.Success:
                        var dto = JsonConvert.DeserializeObject<ListRoomResponseDto>(result);
                        if (dto != null)
                        {
                            // InsightHelper.ReportEvent("get_quick_join_room",
                            //     ("room_namespace", request.Namespace));

                            if (dto.TotalCount == 0)
                            {
                                callback?.Invoke(new QuickJoinResponse(RelayCode.LobbyQuickJoinRoomFailed,
                                    "no matched room found"));
                            }
                            else
                            {
                                var resp = QuickJoinResponse.Parse(dto.Items[0]);
                                resp.Code = (uint)RelayCode.OK;
                                callback?.Invoke(resp);
                            }
                        }
                        else
                        {
                            Debug.LogFormat("parse quick join response data fail - {0}", result);
                            callback?.Invoke(new QuickJoinResponse(RelayCode.LobbyQuickJoinRoomFailed, "parse error"));
                        }

                        break;
                    default:
                        Debug.LogErrorFormat(
                            "quick join room fail for unknown reason. current result {0} - {1}. Error : {2} ",
                            webRequest.result, result, webRequest.error);
                        lobbyErrorResponse = LobbyUtility.ParseLobbyErrorResponse(result);
                        callback?.Invoke(LobbyUtility.Fail<QuickJoinResponse>(lobbyErrorResponse, RelayCode.LobbyQuickJoinRoomFailed));
                        break;
                }
            }
        }

        /// <summary>
        /// 异步查询房间信息, 直到房间满足可加入状态时返回结果
        /// 可加入状态是指，Host 获取到的房间状态为已分配，或者 Client 获取到的房间状态为已就绪
        /// 判断是否为 Host 的标准是，传入的 PlayerID 是否与房间的 OwnerID 一致
        /// 回调函数里的 bool 参数表示当前客户端是否为 Host
        /// 目前主要用于和 Matchmaking 服务对接, playerId 需要和 Matchmaking 服务里创建 ticket 所用的 playerId 一致, roomId 可以从匹配成功的 ticket 里获取
        /// timeout 表示轮询过程的最长持续时间, 默认为20s
        /// </summary>
        /// <param name="playerId"></param>
        /// <param name="roomId"></param>
        /// <param name="callback"></param>
        /// <param name="timeout"></param>
        /// <returns></returns>
        public static IEnumerator AsyncQueryRoomUntilReady(String playerId, String roomId,
            Action<bool, QueryRoomResponse> callback, int timeout = 20)
        {
            string url = LobbyDomain + "/api/rooms/" + roomId;
            var startTime = DateTime.Now;
            if (timeout <= 0)
            {
                timeout = DefaultApiTimeout;
            }

            while (true)
            {
                // 用 TotalSeconds：Seconds 只取秒分量，超过 60s 会绕回，导致超时判定失效
                var elapsed = DateTime.Now.Subtract(startTime).TotalSeconds;
                if (elapsed > timeout)
                {
                    callback?.Invoke(false,
                        new QueryRoomResponse(RelayCode.LobbyQueryRoomUntilReadyFailed,
                            "room status is still not ready after expiration time"));
                    yield break;
                }

                using (UnityWebRequest webRequest = UnityWebRequest.Get(url))
                {
                    webRequest.timeout = 10; // 单位为秒
                    ConfigAuthentication(webRequest);
                    yield return webRequest.SendWebRequest();
                    var result = webRequest.downloadHandler.text;
                    LobbyErrorResponse lobbyErrorResponse;

                    switch (webRequest.result)
                    {
                        case UnityWebRequest.Result.ConnectionError:
                        case UnityWebRequest.Result.DataProcessingError:
                        case UnityWebRequest.Result.ProtocolError:
                            Debug.LogErrorFormat("query room on lobby fail!, code: {0}, err1: {1}, err2: {2}",
                                webRequest.error, webRequest.downloadHandler.error, webRequest.downloadHandler.text);
                            lobbyErrorResponse = LobbyUtility.ParseLobbyErrorResponse(result);
                            callback?.Invoke(false,
                                new QueryRoomResponse(RelayCode.LobbyQueryRoomUntilReadyFailed,
                                    lobbyErrorResponse.Message));
                            yield break;

                        case UnityWebRequest.Result.Success:
                            // Debug.LogFormat("join room on lobby success!, content: {0}", result);
                            var dto = JsonConvert.DeserializeObject<QueryRoomResponseDto>(result);
                            if (dto != null)
                            {
                                var resp = QueryRoomResponseDto.Create(dto);
                                resp.Code = (uint)RelayCode.OK;

                                if (resp.OwnerId == playerId && resp.Status == LobbyRoomStatus.ServerAllocated)
                                {
                                    callback?.Invoke(true, resp);
                                    yield break;
                                }
                                else if (resp.OwnerId != playerId && resp.Status == LobbyRoomStatus.Ready)
                                {
                                    callback?.Invoke(false, resp);
                                    yield break;
                                }
                                else
                                {
                                    yield return new WaitForSeconds(2.0f);
                                }
                            }
                            else
                            {
                                Debug.Log("parse query room data fail");
                                callback?.Invoke(false,
                                    new QueryRoomResponse(RelayCode.LobbyQueryRoomUntilReadyFailed,
                                        "parse query room data fail"));
                                yield break;
                            }

                            break;
                        default:
                            Debug.LogErrorFormat(
                                "query room fail for unknown reason. current result {0} - {1}. Error : {2} ",
                                webRequest.result, result, webRequest.error);
                            lobbyErrorResponse = LobbyUtility.ParseLobbyErrorResponse(result);
                            callback?.Invoke(false,
                                new QueryRoomResponse(RelayCode.LobbyQueryRoomUntilReadyFailed,
                                    lobbyErrorResponse.Message));
                            yield break;
                    }
                }
            }
        }

        /// <summary>
        /// 更新房间属性，目前仅支持更新Visibility和JoinCode
        /// </summary>
        /// <param name="roomId"></param>
        /// <param name="request"></param>
        /// <param name="callback"></param>
        /// <returns></returns>
        public static IEnumerator AsyncUpdateRoom(string roomId, UpdateRoomRequest request,
            Action<UpdateRoomResponse> callback)
        {
            var url = LobbyDomain + "/api/rooms/" + roomId;
            using (UnityWebRequest webRequest = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPUT))
            {
                webRequest.timeout = 10;

                var checkCode = request.Check();
                if (checkCode != RelayCode.OK)
                {
                    callback?.Invoke(new UpdateRoomResponse(checkCode, "invalid request"));
                    yield break;
                }

                var reqDto = UpdateRoomRequestDto.Create(request);
                var jsonData = JsonConvert.SerializeObject(reqDto);

                // Debug.Log($"Update Room Request Body : {jsonData}");
                webRequest.SetRequestHeader("Content-Type", "application/json;charset=utf-8");
                DownloadHandler downloadHandler = new DownloadHandlerBuffer();
                webRequest.downloadHandler = downloadHandler;
                ConfigAuthentication(webRequest);
                byte[] bodyRaw = Encoding.UTF8.GetBytes(jsonData);
                webRequest.uploadHandler = new UploadHandlerRaw(bodyRaw);

                yield return webRequest.SendWebRequest();
                var result = webRequest.downloadHandler.text;
                LobbyErrorResponse lobbyErrorResponse;

                switch (webRequest.result)
                {
                    case UnityWebRequest.Result.ConnectionError:
                    case UnityWebRequest.Result.DataProcessingError:
                    case UnityWebRequest.Result.ProtocolError:
                        Debug.LogErrorFormat("update room fail!, response:{0}", result);
                        lobbyErrorResponse = LobbyUtility.ParseLobbyErrorResponse(result);
                        callback?.Invoke(LobbyUtility.Fail<UpdateRoomResponse>(lobbyErrorResponse, RelayCode.LobbyUpdateRoomFailed));
                        break;
                    case UnityWebRequest.Result.Success:
                        Debug.LogFormat("update room on lobby success!, content: {0}", result);
                        var dto = JsonConvert.DeserializeObject<UpdateRoomResponseDto>(result);
                        if (dto != null)
                        {
                            var resp = UpdateRoomResponseDto.Create(dto);
                            resp.Code = (uint)RelayCode.OK;
                            callback?.Invoke(resp);
                        }
                        else
                        {
                            Debug.LogFormat("parse update room response data fail - {0}", result);
                            callback?.Invoke(new UpdateRoomResponse(RelayCode.LobbyUpdateRoomFailed, "parse error"));
                        }

                        break;
                    default:
                        Debug.LogErrorFormat(
                            "update room fail for unknown reason. current result {0} - {1}. Error : {2} ",
                            webRequest.result, result, webRequest.error);
                        lobbyErrorResponse = LobbyUtility.ParseLobbyErrorResponse(result);
                        callback?.Invoke(LobbyUtility.Fail<UpdateRoomResponse>(lobbyErrorResponse, RelayCode.LobbyUpdateRoomFailed));
                        break;
                }
            }
        }

        /// <summary>
        /// 根据room code异步查询房间信息
        /// </summary>
        /// <param name="roomCode"></param>
        /// <param name="callback"></param>
        /// <returns></returns>
        public static IEnumerator AsyncQueryRoomByRoomCode(String roomCode, Action<QueryRoomResponse> callback)
        {
            string url = LobbyDomain + "/api/rooms/roomCode/" + roomCode;

            using (UnityWebRequest webRequest = UnityWebRequest.Get(url))
            {
                webRequest.timeout = 10; // 单位为秒
                ConfigAuthentication(webRequest);
                yield return webRequest.SendWebRequest();
                var result = webRequest.downloadHandler.text;
                LobbyErrorResponse lobbyErrorResponse;

                switch (webRequest.result)
                {
                    case UnityWebRequest.Result.ConnectionError:
                    case UnityWebRequest.Result.DataProcessingError:
                    case UnityWebRequest.Result.ProtocolError:
                        Debug.LogErrorFormat("query room by room code on lobby fail!, code: {0}, err1: {1}, err2: {2}",
                            webRequest.error, webRequest.downloadHandler.error, webRequest.downloadHandler.text);
                        lobbyErrorResponse = LobbyUtility.ParseLobbyErrorResponse(result);
                        callback?.Invoke(LobbyUtility.Fail<QueryRoomResponse>(lobbyErrorResponse, RelayCode.LobbyQueryRoomByRoomCodeFailed));
                        break;

                    case UnityWebRequest.Result.Success:
                        Debug.LogFormat("query room by room code on lobby success!, content: {0}", result);
                        var dto = JsonConvert.DeserializeObject<QueryRoomResponseDto>(result);
                        if (dto != null)
                        {
                            var resp = QueryRoomResponseDto.Create(dto);
                            resp.Code = (uint)RelayCode.OK;
                            callback?.Invoke(resp);
                        }
                        else
                        {
                            Debug.Log("parse query room by room code data fail");
                            callback?.Invoke(new QueryRoomResponse(RelayCode.LobbyQueryRoomByRoomCodeFailed));
                        }

                        break;
                    default:
                        Debug.LogErrorFormat(
                            "query room by room code fail for unknown reason. current result {0} - {1}. Error : {2} ",
                            webRequest.result, result, webRequest.error);
                        lobbyErrorResponse = LobbyUtility.ParseLobbyErrorResponse(result);
                        callback?.Invoke(LobbyUtility.Fail<QueryRoomResponse>(lobbyErrorResponse, RelayCode.LobbyQueryRoomByRoomCodeFailed));
                        break;
                }
            }
            // yield break;
        }

        /// <summary>
        /// 根据room name异步查询房间信息
        /// </summary>
        /// <param name="roomName"></param>
        /// <param name="callback"></param>
        /// <returns></returns>
        public static IEnumerator AsyncQueryRoomByRoomName(String roomName, Action<QueryRoomResponse> callback)
        {
            string url = LobbyDomain + "/api/rooms/name/" + roomName;

            using (UnityWebRequest webRequest = UnityWebRequest.Get(url))
            {
                webRequest.timeout = 10; // 单位为秒
                ConfigAuthentication(webRequest);
                yield return webRequest.SendWebRequest();
                var result = webRequest.downloadHandler.text;
                LobbyErrorResponse lobbyErrorResponse;

                switch (webRequest.result)
                {
                    case UnityWebRequest.Result.ConnectionError:
                    case UnityWebRequest.Result.DataProcessingError:
                    case UnityWebRequest.Result.ProtocolError:
                        Debug.LogErrorFormat("query room by room name on lobby fail!, code: {0}, err1: {1}, err2: {2}",
                            webRequest.error, webRequest.downloadHandler.error, webRequest.downloadHandler.text);
                        lobbyErrorResponse = LobbyUtility.ParseLobbyErrorResponse(result);
                        callback?.Invoke(LobbyUtility.Fail<QueryRoomResponse>(lobbyErrorResponse, RelayCode.LobbyQueryRoomByRoomNameFailed));
                        break;

                    case UnityWebRequest.Result.Success:
                        Debug.LogFormat("query room by room name on lobby success!, content: {0}", result);
                        var dto = JsonConvert.DeserializeObject<QueryRoomResponseDto>(result);
                        if (dto != null)
                        {
                            var resp = QueryRoomResponseDto.Create(dto);
                            resp.Code = (uint)RelayCode.OK;
                            callback?.Invoke(resp);
                        }
                        else
                        {
                            Debug.Log("parse query room by room name data fail");
                            callback?.Invoke(new QueryRoomResponse(RelayCode.LobbyQueryRoomByRoomNameFailed));
                        }

                        break;
                    default:
                        Debug.LogErrorFormat(
                            "query room by room name fail for unknown reason. current result {0} - {1}. Error : {2} ",
                            webRequest.result, result, webRequest.error);
                        lobbyErrorResponse = LobbyUtility.ParseLobbyErrorResponse(result);
                        callback?.Invoke(LobbyUtility.Fail<QueryRoomResponse>(lobbyErrorResponse, RelayCode.LobbyQueryRoomByRoomNameFailed));
                        break;
                }
            }
            // yield break;
        }

        private static void ConfigAuthentication(UnityWebRequest webRequest)
        {
            // 随机生成一个
            string nonce = Guid.NewGuid().ToString();
            // 切记一定要是UtcNow
            long timestamp = EncipherUtility.GetUnixTimeStampSeconds(DateTime.UtcNow);
            string data = $"{RelaySettings.UosAppId}:{RelaySettings.UosAppSecret}:{timestamp}:{nonce}";
            string authData = EncipherUtility.hexString(EncipherUtility.sha256(data));

            webRequest.SetRequestHeader("X-APPID", RelaySettings.UosAppId);
            webRequest.SetRequestHeader("X-TIMESTAMP", $"{timestamp}");
            webRequest.SetRequestHeader("X-NONCE", nonce);
            webRequest.SetRequestHeader("Authorization", "nonce " + authData);

            webRequest.SetRequestHeader("X-SDK-NAME", "SYNC_RELAY");
            webRequest.SetRequestHeader("X-SDK-VERSION", PackageVersion);
        }
    }

    public static class EncipherUtility
    {
        public static byte[] sha256(string data)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(data);
            using (SHA256 mySHA256 = SHA256.Create())
            {
                byte[] hash = mySHA256.ComputeHash(bytes);
                return hash;
            }
        }

        public static string hexString(byte[] data)
        {
            StringBuilder builder = new StringBuilder();
            for (int i = 0; i < data.Length; i++)
            {
                builder.Append(data[i].ToString("X2").ToLower());
            }

            return builder.ToString();
        }

        public static long GetUnixTimeStampSeconds(DateTime dt)
        {
            DateTime dateStart = new DateTime(1970, 1, 1, 0, 0, 0);
            return Convert.ToInt64((dt - dateStart).TotalSeconds);
        }
    }
}