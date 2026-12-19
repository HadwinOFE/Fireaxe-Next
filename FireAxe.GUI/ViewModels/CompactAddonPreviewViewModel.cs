namespace FireAxe.ViewModels;

public sealed class CompactAddonPreviewViewModel(AddonNode addon) : AddonNodeSimpleViewModel(addon)
{
    public override int ImageDecodingWidth => 80;
}
