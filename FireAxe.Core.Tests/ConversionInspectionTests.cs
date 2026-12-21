using Xunit;
using Status = FireAxe.WorkshopVpkAddon.ConvertToLocalStatus;

namespace FireAxe.Core.Tests;

public class ConversionInspectionTests
{
    [Fact]
    public async Task InspectionMatchesConversionAndDoesNotMoveFiles()
    {
        using var temp = new TempDirectory();
        await using var root = new AddonRoot { DirectoryPath = temp.Path, TaskScheduler = TaskScheduler.Default };
        using var hold = root.BlockAutoCheck();
        var addon = AddonNode.Create<WorkshopVpkAddon>(root);
        addon.Name = "Inspect";
        Directory.CreateDirectory(addon.FullFilePath);
        Assert.Equal(Status.VpkFileMissing, addon.InspectConvertToLocal());
        string source = Path.Join(addon.FullFilePath, "mod.vpk");
        File.WriteAllBytes(source, [1]);
        Assert.Equal(Status.Succeeded, addon.InspectConvertToLocal());
        Assert.True(File.Exists(source));
        File.WriteAllBytes(Path.Join(temp.Path, "Inspect.vpk"), [2]);
        Assert.Equal(Status.TargetFileExists, addon.InspectConvertToLocal());
        Assert.Equal(Status.TargetFileExists, (await addon.ConvertToLocalAsync()).Status);
        File.WriteAllBytes(Path.Join(addon.FullFilePath, "other.vpk"), [3]);
        Assert.Equal(Status.AmbiguousVpkFile, addon.InspectConvertToLocal());
        var pending = new TaskCompletionSource();
        typeof(WorkshopVpkAddon).GetProperty("DownloadCheckTask")!.SetValue(addon, pending.Task);
        Assert.Equal(Status.Busy, addon.InspectConvertToLocal());
        pending.SetResult();
        await addon.DestroyAsync();
        Assert.Equal(Status.Failed, addon.InspectConvertToLocal());
    }
}
