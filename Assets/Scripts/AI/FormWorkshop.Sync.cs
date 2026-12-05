using System;
using System.Collections;
using UnityEngine;
using UnityEngine.Networking;

public sealed partial class FormWorkshop
{
    [Serializable] private sealed class CompletedForms { public CompletedForm[] jobs; }
    [Serializable] private sealed class CompletedForm { public string job_id, name; }
    [Serializable] private sealed class CompletedResult { public string status, animation_mode, png_base64; }

    private static UnityWebRequestAsyncOperation SendLibraryRequest(UnityWebRequest request)
    {
        request.timeout = 20;
        request.redirectLimit = 0;
        string token = Environment.GetEnvironmentVariable("AI_SERVICE_TOKEN");
        if (!string.IsNullOrEmpty(token)) request.SetRequestHeader("Authorization", "Bearer " + token);
        return request.SendWebRequest();
    }

    private IEnumerator SyncCompletedForms()
    {
        // The local service is a personal archive. Never query another machine's archive.
        while (player != null)
        {
            if (!busy && !designer.Generating)
            {
                using var request = UnityWebRequest.Get(NetworkFox.LocalGenerationService + "/v1/forms/completed");
                yield return SendLibraryRequest(request);
                CompletedForms completed = null;
                if (request.result == UnityWebRequest.Result.Success)
                {
                    try { completed = JsonUtility.FromJson<CompletedForms>(request.downloadHandler.text); }
                    catch (ArgumentException) { }
                }
                int imported = 0;
                foreach (CompletedForm item in completed?.jobs ?? Array.Empty<CompletedForm>())
                {
                    if (busy || designer.Generating) break;
                    if (item == null || !Guid.TryParseExact(item.job_id, "N", out _)) continue;
                    string receipt = "forms.received-job." + item.job_id;
                    if (PlayerPrefs.HasKey(receipt)) continue;
                    using var download = UnityWebRequest.Get(NetworkFox.LocalGenerationService + "/v1/jobs/" + item.job_id);
                    yield return SendLibraryRequest(download);
                    if (download.result != UnityWebRequest.Result.Success) continue;
                    try
                    {
                        var result = JsonUtility.FromJson<CompletedResult>(download.downloadHandler.text);
                        if (result?.status != "ready" || result.animation_mode != FormAtlas.FoxSheetMode
                            || string.IsNullOrEmpty(result.png_base64)
                            || result.png_base64.Length > (FormAtlas.MaxBytes + 2) / 3 * 4) continue;
                        byte[] png = Convert.FromBase64String(result.png_base64);
                        png = CharacterWorkshop.RestorePendingDesign(item.job_id, png);
                        using var atlas = new FormAtlas(item.name, png);
                        if (!atlas.SupportsMode(FormAtlas.FoxSheetMode) || atlas.Combat == null) continue;
                        if (!FormLibrary.ContainsOrDeleted(atlas.Id))
                        {
                            FormLibrary.Save(item.name, png, FormAtlas.FoxSheetMode);
                            imported++;
                        }
                        // Acknowledge only after a successful durable save (or an existing/deleted entry).
                        PlayerPrefs.SetInt(receipt, 1);
                        PlayerPrefs.Save();
                        CharacterWorkshop.ForgetPendingDesign(item.job_id);
                    }
                    catch (Exception error) when (FormLibrary.IsReadFailure(error) || error is FormatException
                        || error is PlayerPrefsException)
                    { Debug.LogWarning("角色补同步暂未完成，将自动重试：" + error.GetType().Name); }
                }
                if (imported > 0)
                {
                    notice = $"已补同步 {imported} 个生成角色，可在角色库切换。";
                    if (LibraryOpen && !HasModal && !browser.Marking) ReloadLibrary(browser.Selected?.id);
                    Refresh();
                }
            }
            yield return new WaitForSecondsRealtime(15f);
        }
    }
}
