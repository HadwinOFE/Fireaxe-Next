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

    // A collection has no VPK of its own: its file_url points at a
    // preview image, so it must never be downloaded as a mod file
    // (upstream issue #4). file_type is authoritative when present;
    // on the legacy endpoint (no file_type) a non-.vpk filename is
    // the secondary signal (collections report a *_preview_*.png).
    [JsonIgnore]
    public bool IsCollection => FileType == 2
        || (FileType is null
            && !string.IsNullOrEmpty(FileName)
            && !FileName.EndsWith(".vpk", StringComparison.OrdinalIgnoreCase));

    [JsonProperty("tags")]
    public IReadOnlyList<TagObject?>? Tags { get; init; } = null;
}
