using System.Text.Json;
using System.Text.Json.Serialization;
using AwAUI;
using AwAUI.Platform;
using AwAUI.UI;

namespace FireAxe.AwAUIApp.Platform;

internal sealed record SavedPlacement(float X, float Y, float Width, float Height, bool Maximized);

[JsonSerializable(typeof(SavedPlacement))]
internal sealed partial class PlacementJson : JsonSerializerContext;

internal sealed class WindowPlacementStore(IAppProfilePaths paths)
{
    private string FileFor(string key)
    {
        if (string.IsNullOrEmpty(key) || !key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            throw new ArgumentException("Invalid window key.", nameof(key));
        return Path.Combine(paths.WindowPlacementDirectory, key + ".json");
    }

    public WindowPlacement? Load(string key)
    {
        var path = FileFor(key);
        if (!File.Exists(path)) return null;
        try
        {
            if (paths.IsSandbox) SandboxProfilePaths.RejectLink(path);
            var p = JsonSerializer.Deserialize(File.ReadAllText(path), PlacementJson.Default.SavedPlacement);
            if (p is null || !float.IsFinite(p.X) || !float.IsFinite(p.Y)
                || p.Width is <= 0 or > 32768 || p.Height is <= 0 or > 32768) return null;
            return new WindowPlacement(new Point(p.X, p.Y), new Size(p.Width, p.Height),
                p.Maximized ? WindowState.Maximized : WindowState.Normal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null; // A damaged preference must not prevent opening a window.
        }
    }

    public void Save(string key, WindowPlacement placement)
    {
        var path = FileFor(key);
        var p = new SavedPlacement(placement.Position.X, placement.Position.Y, placement.Size.Width,
            placement.Size.Height, placement.State == WindowState.Maximized);
        try
        {
            Directory.CreateDirectory(paths.WindowPlacementDirectory);
            if (paths.IsSandbox && File.Exists(path)) SandboxProfilePaths.RejectLink(path);
            FileSystemUtils.AtomicWriteAllText(path, JsonSerializer.Serialize(p, PlacementJson.Default.SavedPlacement));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("Could not save window placement: {0}", ex.Message);
        }
    }
}
