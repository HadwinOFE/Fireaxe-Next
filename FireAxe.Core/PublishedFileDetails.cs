using Newtonsoft.Json;
using System;
using System.Diagnostics.CodeAnalysis;

namespace FireAxe;

public class PublishedFileDetails
{
    public class TagObject
    {
        [JsonProperty("tag")]
        [AllowNull]
        public string Tag { get; init => field = value ?? ""; } = "";
    }

    [JsonProperty("file_url")]
    [AllowNull]
    public string FileUrl { get; init => field = value ?? ""; } = "";

    [JsonProperty("preview_url")]
    [AllowNull]
    public string PreviewUrl { get; init => field = value ?? ""; } = "";

    [JsonProperty("title")]
    [AllowNull]
    public string Title { get; init => field = value ?? ""; } = "";

    [JsonProperty("description")]
    [AllowNull]
    public string Description { get; init => field = value ?? ""; } = "";

    [JsonProperty("time_created")]
    public ulong TimeCreated { get; init; } = 0;

    [JsonProperty("time_updated")]
    public ulong TimeUpdated { get; init; } = 0;

    [JsonProperty("subscriptions")]
    public uint Subscriptions { get; init; } = 0;

    [JsonProperty("favorited")]
    public uint Favorited { get; init; } = 0;

    [JsonProperty("lifetime_subscriptions")]
    public uint LifetimeSubscriptions { get; init; } = 0;

    [JsonProperty("lifetime_favorited")]
    public uint LifetimeFavorited { get; init; } = 0;

    [JsonProperty("views")]
    public uint Views { get; init; } = 0;

    // Steam file_type: 0 = regular item, 2 = collection. Only the
    // key-based GetDetails endpoint returns it; the legacy endpoint
    // omits it, hence nullable.
    [JsonProperty("file_type")]
    public int? FileType { get; init; } = null;

    [JsonProperty("filename")]
    [AllowNull]
    public string FileName { get; init => field = value ?? ""; } = "";

    [JsonProperty("num_children")]
    public uint NumChildren { get; init; } = 0;

    // A collection has no VPK of its own: its file_url points at a
    // preview image, so it must never be downloaded as a mod file
    // (upstream issue #4). No single signal is reliable across both
    // endpoints (observed in the wild: a collection whose details
    // carried neither file_type==2 nor a preview filename, yet whose
    // file_url was the preview image on images.steamusercontent.com),
    // so accept any of them. A regular L4D2 item has num_children 0,
    // an empty or .vpk filename, and a file_url distinct from its
    // preview_url on the CDN host.
    [JsonIgnore]
    public bool IsCollection => FileType == 2
        || NumChildren > 0
        || (!string.IsNullOrEmpty(FileName)
            && !FileName.EndsWith(".vpk", StringComparison.OrdinalIgnoreCase))
        || (!string.IsNullOrEmpty(FileUrl)
            && string.Equals(FileUrl, PreviewUrl, StringComparison.OrdinalIgnoreCase))
        || FileUrl.Contains("images.steamusercontent.com", StringComparison.OrdinalIgnoreCase);

    [JsonProperty("tags")]
    public IReadOnlyList<TagObject?>? Tags { get; init; } = null;
}
