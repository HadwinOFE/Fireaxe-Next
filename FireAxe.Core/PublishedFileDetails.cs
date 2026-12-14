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

    internal bool HasGameId { get; set; }
    internal int? ChildCount { get; set; }
    internal IReadOnlyList<ulong>? ChildIds { get; set; }

    [JsonProperty("filename")]
    [AllowNull]
    public string FileName { get; init => field = value ?? ""; } = "";

    // A collection has no VPK of its own: its file_url points at a
    // preview image, so it must never be downloaded as a mod file
    // (upstream issue #4). Only authoritative signals count:
    // file_type==2 (key-based GetDetails), or a file_url on the
    // preview-image host combined with a filename that does not end
    // in .vpk (legacy endpoint; a collection's filename is its
    // preview image or empty, never a .vpk). Weaker signals must
    // NOT be used alone: num_children also counts a regular item's
    // required-item dependencies, and GetDetails returns an empty
    // filename for regular items, so either one flags ordinary mods
    // that have dependencies as collections.
    // Set by the parser once a collection is detected: clearing the
    // preview-image file_url (so it is never downloaded) would
    // otherwise erase the very signal the legacy-endpoint detection
    // relied on, and IsCollection would flip back to false.
    private bool _isCollection;

    [JsonIgnore]
    public bool IsCollection
    {
        get => _isCollection
            || FileType == 2
            || (FileUrl.Contains("images.steamusercontent.com", StringComparison.OrdinalIgnoreCase)
                && !FileName.EndsWith(".vpk", StringComparison.OrdinalIgnoreCase));
        internal set => _isCollection = value;
    }

    [JsonProperty("file_size")]
    [JsonConverter(typeof(FlexibleNullableUInt64Converter))]
    public ulong? FileSize { get; init; } = null;

    [JsonProperty("tags")]
    public IReadOnlyList<TagObject?>? Tags { get; init; } = null;

    private sealed class FlexibleNullableUInt64Converter : JsonConverter<ulong?>
    {
        public override ulong? ReadJson(JsonReader reader, Type objectType, ulong? existingValue, bool hasExistingValue, JsonSerializer serializer)
        {
            if (reader.TokenType == JsonToken.Null)
            {
                return null;
            }
            if (reader.TokenType == JsonToken.Integer && reader.Value is not null)
            {
                try
                {
                    long v = Convert.ToInt64(reader.Value);
                    return v >= 0 ? (ulong)v : null;
                }
                catch
                {
                    return null;
                }
            }
            if (reader.TokenType == JsonToken.String && reader.Value is string s)
            {
                return ulong.TryParse(s.Trim(), out ulong parsed) ? parsed : null;
            }
            return null;
        }

        public override void WriteJson(JsonWriter writer, ulong? value, JsonSerializer serializer)
        {
            if (value.HasValue)
            {
                writer.WriteValue(value.Value);
            }
            else
            {
                writer.WriteNull();
            }
        }
    }
}
