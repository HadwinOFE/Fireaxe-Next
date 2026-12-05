using System;
using System.ComponentModel;

namespace FireAxe;

public class LocalVpkAddon : VpkAddon
{
    private ulong? _formerPublishedFileId = null;

    protected LocalVpkAddon()
    {
        PropertyChanged += OnPropertyChanged;
    }

    public override string? VpkFilePath => FullFilePath;

    public override string FileExtension => ".vpk";

    public override Type SaveType => typeof(LocalVpkAddonSave);

    // The workshop item this addon was converted from, if it was converted
    // from a workshop addon; null for addons that were always local.
    public ulong? FormerPublishedFileId
    {
        get => _formerPublishedFileId;
        set
        {
            this.ThrowIfInvalid();

            if (NotifyAndSetIfChanged(ref _formerPublishedFileId, value))
            {
                Root.RequestSave = true;
            }
        }
    }

    protected override void OnCreateSave(AddonNodeSave save)
    {
        base.OnCreateSave(save);

        var save1 = (LocalVpkAddonSave)save;
        save1.FormerPublishedFileId = FormerPublishedFileId;
    }

    protected override void OnLoadSave(AddonNodeSave save)
    {
        base.OnLoadSave(save);

        var save1 = (LocalVpkAddonSave)save;
        FormerPublishedFileId = save1.FormerPublishedFileId;
    }

    private void OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        var name = e.PropertyName;
        if (name == nameof(FullFilePath))
        {
            NotifyChanged(nameof(VpkFilePath));
        }
    }
}
