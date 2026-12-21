using Newtonsoft.Json.Linq;
using Serilog;
using System.Net;

namespace FireAxe;

public enum WorkshopCollectionFetchStatus { Succeeded, InvalidResponse, NotFoundOrPrivate, Empty, NetworkError }

public sealed record WorkshopCollectionFetchResult(WorkshopCollectionFetchStatus Status, ulong[] ItemIds,
    int? SteamResult = null, NetworkError? FailureReason = null, HttpStatusCode? FailureStatus = null);

public static class WorkshopCollectionUtils
{
    public static async Task<ulong[]?> GetWorkshopCollectionContentAsync(ulong collectionId, bool includeLinkedCollections,
        HttpClient httpClient, CancellationToken cancellationToken)
    {
        var result = await GetWorkshopCollectionContentDetailedAsync(collectionId, includeLinkedCollections, httpClient,
            cancellationToken).ConfigureAwait(false);
        return result.Status is WorkshopCollectionFetchStatus.Succeeded or WorkshopCollectionFetchStatus.Empty
            ? result.ItemIds : null;
    }

    public static async Task<WorkshopCollectionFetchResult> GetWorkshopCollectionContentDetailedAsync(
        ulong collectionId, bool includeLinkedCollections, HttpClient httpClient, CancellationToken cancellationToken)
    {
        var ids = new List<ulong>();
        var visited = new HashSet<ulong>();
        var pending = new Queue<ulong>();
        pending.Enqueue(collectionId);
        while (pending.TryDequeue(out var id))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!visited.Add(id)) continue;
            string json;
            try
            {
                using var form = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["collectioncount"] = "1", ["publishedfileids[0]"] = id.ToString()
                });
                using var response = await httpClient.PostAsync(
                    "https://api.steampowered.com/ISteamRemoteStorage/GetCollectionDetails/v1/", form, cancellationToken)
                    .ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                var failure = NetworkFailure.Classify(ex);
                var status = failure.Status ?? (ex as HttpRequestException)?.StatusCode;
                Log.Warning("Workshop collection failed ({Error}, {Status})", failure.Reason, status);
                return new(WorkshopCollectionFetchStatus.NetworkError, [], null, failure.Reason, status);
            }

            JObject? body;
            try { body = JObject.Parse(json)["response"] as JObject; }
            catch (Newtonsoft.Json.JsonException) { return new(WorkshopCollectionFetchStatus.InvalidResponse, []); }
            if (!int.TryParse(body?["result"]?.ToString(), out int code))
                return new(WorkshopCollectionFetchStatus.InvalidResponse, []);
            if (code != 1) return new(WorkshopCollectionFetchStatus.NotFoundOrPrivate, [], code);
            if (body?["collectiondetails"] is not JArray { First: JObject detail }
                || !int.TryParse(detail["result"]?.ToString(), out code))
                return new(WorkshopCollectionFetchStatus.InvalidResponse, []);
            if (code != 1) return new(WorkshopCollectionFetchStatus.NotFoundOrPrivate, [], code);
            if (detail["children"] is null or { Type: JTokenType.Null }) continue;
            if (detail["children"] is not JArray children) return new(WorkshopCollectionFetchStatus.InvalidResponse, []);
            foreach (var child in children)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (child is not JObject item || !int.TryParse(item["filetype"]?.ToString(), out int type))
                    return new(WorkshopCollectionFetchStatus.InvalidResponse, []);
                if (type != 0 && (type != 2 || !includeLinkedCollections)) continue;
                if (!ulong.TryParse(item["publishedfileid"]?.ToString(), out var childId) || childId == 0)
                    return new(WorkshopCollectionFetchStatus.InvalidResponse, []);
                if (type == 2) pending.Enqueue(childId);
                else ids.Add(childId);
            }
        }
        return new(ids.Count > 0 ? WorkshopCollectionFetchStatus.Succeeded : WorkshopCollectionFetchStatus.Empty, [.. ids]);
    }
}
