using Serilog;
using SteamDatabase.ValvePak;
using System;
using System.Text;
using System.Text.RegularExpressions;
using ValveKeyValue;

namespace FireAxe;

internal static class VpkUtils
{
    public static VpkAddonInfo? GetAddonInfo(Package pak, string? vpkPath = null)
    {
        byte[]? data = null;
        try
        {
            var addonInfoEntry = pak.FindEntry("addoninfo.txt");
            if (addonInfoEntry == null)
            {
                return null;
            }
            // TotalLength is uint and can wrap when the entry also has preload data.
            if (addonInfoEntry.Length > 2L * 1024 * 1024 || addonInfoEntry.TotalLength > 2L * 1024 * 1024)
            {
                Log.Warning("Skipping oversized addoninfo.txt ({Bytes} bytes) in {VpkPath}", addonInfoEntry.TotalLength, vpkPath);
                return null;
            }
            pak.ReadEntry(addonInfoEntry, out data);
            var kv = KVSerializer.Create(KVSerializationFormat.KeyValues1Text);
            using var stream = new MemoryStream(data);
            var root = kv.Deserialize(stream).Root;

            return new VpkAddonInfo
            {
                Version = root.TryGetChildValueIgnoreCase("addonversion")?.ToString(),
                Title = root.TryGetChildValueIgnoreCase("addontitle")?.ToString(),
                Author = root.TryGetChildValueIgnoreCase("addonauthor")?.ToString(),
                Description = root.TryGetChildValueIgnoreCase("addondescription")?.ToString()
            };
        }
        catch (Exception ex)
        {
            // Some addons ship a truncated/malformed addoninfo.txt that the strict
            // KeyValues parser rejects outright. Recover whatever fields survive
            // instead of losing the whole metadata block; the VPK is not modified.
            var recovered = data is null ? null : ParseAddonInfoTolerant(data);
            if (recovered is not null)
            {
                Log.Warning(ex, "Strict addoninfo parse failed for {VpkPath}; recovered fields via tolerant parsing.", vpkPath);
            }
            else
            {
                Log.Warning(ex, "Exception occurred during VpkUtils.GetAddonInfo for {VpkPath}.", vpkPath);
            }
            return recovered;
        }
    }

    private static VpkAddonInfo? ParseAddonInfoTolerant(byte[] data)
    {
        string text = Encoding.UTF8.GetString(data);
        string? version = ExtractField(text, "addonversion");
        string? title = ExtractField(text, "addontitle");
        string? author = ExtractField(text, "addonauthor");
        string? description = ExtractField(text, "addondescription");
        if (version is null && title is null && author is null && description is null)
        {
            return null;
        }
        return new VpkAddonInfo
        {
            Version = version,
            Title = title,
            Author = author,
            Description = description
        };
    }

    private static string? ExtractField(string text, string key)
    {
        // Matches "key" "value", tolerating missing quotes around the key and a
        // value whose closing quote was truncated away (captures to end of line).
        var match = Regex.Match(
            text,
            $@"[""']?{key}[""']?\s+[""']([^""'\r\n]*)",
            RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value : null;
    }

    public static byte[]? GetAddonImage(Package pak)
    {
        byte[]? image = null;
        try
        {
            var imageEntry = pak.FindEntry("addonimage.jpg");
            if (imageEntry != null)
            {
                if (imageEntry.Length > 32L * 1024 * 1024 || imageEntry.TotalLength > 32L * 1024 * 1024)
                {
                    Log.Warning("Skipping oversized addonimage.jpg ({Bytes} bytes)", imageEntry.TotalLength);
                    return null;
                }
                pak.ReadEntry(imageEntry, out image);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Exception in VpkUtils.GetAddonImage.");
        }
        return image;
    }
}
