using AwAUI;
using AwAUI.UI;
using AwAUI.Platform;
using FireAxe.AwAUIApp.Platform;
using FireAxe.AwAUIApp.Services;
using FireAxe.Resources;
using FireAxe.ViewModels;
using C = AwAUI.Controls;
using Icons = FireAxe.AwAUIApp.Theme.FireAxeIcons;

namespace FireAxe.AwAUIApp.Views;

internal sealed partial class AddonNodeCustomizeImageWindow(LibraryTools tools, AddonNode node)
    : LibraryToolWindow(tools)
{
    private string _draft = node.CustomImagePath ?? "";
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".webp", ".gif", ".bmp" };

    protected override void OnMount()
    {
        base.OnMount();
        node.PropertyChanged += Changed;
    }
    private void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (!node.IsValid || node.IsPendingDeletion) Post(Escape);
        else if (e.PropertyName == nameof(node.CustomImagePath)) Post(() => { _draft = node.CustomImagePath ?? ""; Refresh(); });
    }
    protected override void Cleanup() => node.PropertyChanged -= Changed;

    internal void SetImage(string? path)
    {
        if (!Live || !node.IsValid || node.IsPendingDeletion) return;
        if (!Tools.Session.IsSandbox)
        {
            // The production picker passes a library-relative path to Core, which rejects escapes.
            var value = string.IsNullOrEmpty(path) ? null : Path.IsPathRooted(path)
                ? FileSystemUtils.NormalizePath(Path.GetRelativePath(Library.DirectoryPath, path)) : path;
            Persist(() => { node.CustomImagePath = value; _draft = node.CustomImagePath ?? ""; });
            return;
        }
        string? relative = null;
        if (!string.IsNullOrEmpty(path))
        {
            var full = SandboxProfilePaths.CheckImportPath(Library.DirectoryPath, Path.GetFullPath(path, Library.DirectoryPath));
            if (!Extensions.Contains(Path.GetExtension(full))) throw new InvalidFilePathException(full);
            using var codec = SkiaSharp.SKCodec.Create(full);
            if (codec == null) throw new InvalidDataException(Texts.InvalidFilePath);
            relative = FileSystemUtils.NormalizePath(Path.GetRelativePath(Library.DirectoryPath, full));
        }
        Persist(() => { node.CustomImagePath = relative; _draft = relative ?? ""; });
    }

    private async Task PickAsync()
    {
        var pick = await new AwAuiFilePicker(Platform).PickFilesAsync(Texts.CustomizePreviewImage, false, Lifetime);
        if (pick.Error != null) throw pick.Error;
        if (pick.IsOk && pick.Value?.FirstOrDefault() is { } path) SetImage(path);
    }

    protected override void Accept() => Run(() => { SetImage(_draft); return Task.CompletedTask; });
    protected override Node Build()
    {
        return WindowBody(ToolWindowHeader(Icons.ImageEdit, Texts.CustomizePreviewImage),
            Box("fa-stack fa-tool-scroll", AddonCover.For(Tools.Thumbs, node, Tools.Session.IsSandbox, 144),
                Box("fa-inline", T(Texts.ImagePathColon), new Input { Class = "fa-tool-field", Value = _draft,
                    AriaLabel = Texts.ImagePathColon, OnInput = e => _draft = e.Value },
                    ActionButton(Texts.Select, () => Run(PickAsync))),
                T(Texts.AlternativeCustomizeAddonPreviewImageNote, "fa-tool-muted")),
            Box("fa-tool-footer", ActionButton(Texts.Remove, () => SetImage(null), node.CustomImagePath != null),
                ActionButton(Texts.Apply, Accept, primary: true)));
    }
}
