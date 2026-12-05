using System;

namespace FireAxe;

public class LocalVpkAddonSave : VpkAddonSave
{
    public override Type TargetType => typeof(LocalVpkAddon);

    // The workshop item this addon was converted from, if any. Kept so the
    // origin of a converted local addon stays traceable after its workshop
    // folder is gone.
    public ulong? FormerPublishedFileId { get; set; }
}
