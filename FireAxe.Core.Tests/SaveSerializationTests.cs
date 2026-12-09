using Newtonsoft.Json;
using Xunit;

namespace FireAxe.Core.Tests;

public class SaveSerializationTests
{
    [Fact]
    public void MetaInfo_Roundtrip()
    {
        var meta = new WorkshopVpkMetaInfo
        {
            PublishedFileId = 123456789,
            TimeUpdated = 1700000000,
            CurrentFile = "mod.vpk",
        };
        string json = JsonConvert.SerializeObject(meta, WorkshopVpkAddon.s_metaInfoJsonSettings);
        var back = JsonConvert.DeserializeObject<WorkshopVpkMetaInfo>(json, WorkshopVpkAddon.s_metaInfoJsonSettings);
        Assert.NotNull(back);
        Assert.Equal(meta.PublishedFileId, back.PublishedFileId);
        Assert.Equal(meta.TimeUpdated, back.TimeUpdated);
        Assert.Equal(meta.CurrentFile, back.CurrentFile);
    }

    [Fact]
    public void MetaInfo_EmptyCurrentFile_Throws()
    {
        Assert.Throws<ArgumentException>(() => new WorkshopVpkMetaInfo
        {
            PublishedFileId = 1,
            TimeUpdated = 2,
            CurrentFile = "",
        });
    }

    [Fact]
    public void MetaInfo_MissingFields_Default()
    {
        // Newtonsoft.Json does not enforce C# `required` members: missing
        // fields silently default (CurrentFile becomes null). Callers
        // null-check CurrentFile and treat it as "no current file", so this
        // is the documented current behavior for a truncated .workshop file.
        var back = JsonConvert.DeserializeObject<WorkshopVpkMetaInfo>(
            "{\"PublishedFileId\":1}", WorkshopVpkAddon.s_metaInfoJsonSettings);
        Assert.NotNull(back);
        Assert.Equal(1UL, back.PublishedFileId);
        Assert.Equal(0UL, back.TimeUpdated);
        Assert.Null(back.CurrentFile);
    }

    [Fact]
    public void Save_Roundtrip_AllNodeTypes()
    {
        var depId = Guid.NewGuid();
        var save = new AddonRootSave
        {
            CustomTags = ["custom1"],
            Nodes =
            [
                new AddonGroupSave
                {
                    Name = "Group",
                    Children =
                    [
                        new LocalVpkAddonSave
                        {
                            Name = "Local",
                            IsEnabled = true,
                            Priority = 3,
                            Tags = ["tag1"],
                            DependentAddonIds = [depId],
                            FormerPublishedFileId = 999,
                        },
                        new WorkshopVpkAddonSave
                        {
                            Name = "Workshop",
                            PublishedFileId = 424242,
                            IsAutoUpdate = true,
                            IgnoredUpdateTimeUpdated = 1700000000,
                        },
                        new RefAddonNodeSave
                        {
                            Name = "Ref",
                            SourceAddonId = depId,
                        },
                    ],
                },
            ],
        };

        string json = AddonRoot.Serialize(save);
        var back = AddonRoot.Deserialize(json);

        Assert.Equal(["custom1"], back.CustomTags);
        var group = Assert.IsType<AddonGroupSave>(Assert.Single(back.Nodes));
        Assert.Equal(3, group.Children.Length);

        var local = Assert.IsType<LocalVpkAddonSave>(group.Children[0]);
        Assert.True(local.IsEnabled);
        Assert.Equal(3, local.Priority);
        Assert.Equal(["tag1"], local.Tags);
        Assert.Equal([depId], local.DependentAddonIds);
        Assert.Equal(999UL, local.FormerPublishedFileId);

        var workshop = Assert.IsType<WorkshopVpkAddonSave>(group.Children[1]);
        Assert.Equal(424242UL, workshop.PublishedFileId);
        Assert.True(workshop.IsAutoUpdate);
        Assert.Equal(1700000000UL, workshop.IgnoredUpdateTimeUpdated);

        var reference = Assert.IsType<RefAddonNodeSave>(group.Children[2]);
        Assert.Equal(depId, reference.SourceAddonId);
    }

    [Fact]
    public void Deserialize_LegacyTypeNames_Migrated()
    {
        // Old saves carry the L4D2AddonAssistant namespace in $type.
        var save = new AddonRootSave
        {
            Nodes = [new LocalVpkAddonSave { Name = "Old" }],
        };
        string json = AddonRoot.Serialize(save).Replace("FireAxe", "L4D2AddonAssistant");
        var back = AddonRoot.Deserialize(json);
        var local = Assert.IsType<LocalVpkAddonSave>(Assert.Single(back.Nodes));
        Assert.Equal("Old", local.Name);
    }

    [Fact]
    public void Deserialize_Garbage_Throws()
    {
        Assert.Throws<AddonRootDeserializationException>(() => AddonRoot.Deserialize("not json {"));
    }

    [Fact]
    public void WorkshopSave_LegacyAutoUpdateStrategy()
    {
        var enabled = new WorkshopVpkAddonSave { AutoUpdateStrategy = "Enabled" };
        Assert.True(enabled.IsAutoUpdate);
        var disabled = new WorkshopVpkAddonSave { AutoUpdateStrategy = "Disabled" };
        Assert.False(disabled.IsAutoUpdate);
    }

    [Fact]
    public void WorkshopSave_IgnoredUpdate_DefaultsToNull()
    {
        // Saves written before #52 have no IgnoredUpdateTimeUpdated field.
        Assert.Null(new WorkshopVpkAddonSave().IgnoredUpdateTimeUpdated);
    }

    [Fact]
    public void BackupFileName_Roundtrip()
    {
        var time = new DateTime(2026, 12, 8, 14, 30, 0);
        string name = AddonRoot.BuildBackupFileName(time);
        Assert.True(AddonRoot.TryParseBackupFileName(name, out var back));
        Assert.Equal(time, back);
    }

    [Theory]
    [InlineData("backup_2026-13-08_14-30.addonroot")] // month 13
    [InlineData("backup_garbage.addonroot")]
    [InlineData(null)]
    public void TryParseBackupFileName_Invalid(string? input)
    {
        Assert.False(AddonRoot.TryParseBackupFileName(input, out _));
    }
}
