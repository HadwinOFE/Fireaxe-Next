using AwAUI.Headless;
using AwAUI.UI;
using FireAxe.AwAUIApp.Services;
using FireAxe.AwAUIApp.Views;
using FireAxe.Resources;
using Newtonsoft.Json.Linq;
using Xunit;

namespace FireAxe.AwAUIApp.Tests;

public sealed class PhaseSevenCTests
{
    [Fact]
    public void FreshSettingsDefaultToSoftwareAndRoundTripBothNames()
    {
        using var profile = new TestProfile();
        using var settings = new AppSettings(profile.Paths);
        Assert.Equal(AppRendererMode.Software, settings.RendererMode);
        Assert.True(settings.TrySave());
        foreach (var mode in new[] { AppRendererMode.Hardware, AppRendererMode.Software })
        {
            settings.RendererMode = mode;
            Assert.True(settings.RequestSave);
            Assert.True(settings.TrySave());
            Assert.Equal(mode.ToString(), (string?)JObject.Parse(File.ReadAllText(settings.SettingsFilePath))["RendererMode"]);
            using var reload = new AppSettings(profile.Paths);
            Assert.Equal(mode, reload.RendererMode);
        }
        settings.RendererMode = AppRendererMode.Hardware;
        settings.RendererMode = (AppRendererMode)99;
        Assert.Equal(AppRendererMode.Software, settings.RendererMode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("99")]
    [InlineData("\"Unknown\"")]
    [InlineData("\"Software,Hardware\"")]
    [InlineData("null")]
    [InlineData("{}")]
    public void MissingOrInvalidModePreservesTheRestOfTheFile(string? value)
    {
        using var profile = new TestProfile();
        var path = Path.Join(profile.Paths.SettingsDirectory, AppSettings.SettingsFileName);
        var json = new JObject { ["Language"] = "en", ["IsAutoPushEnabled"] = true };
        if (value != null) json["RendererMode"] = JToken.Parse(value);
        File.WriteAllText(path, json.ToString());

        using var settings = new AppSettings(profile.Paths);
        Assert.Equal(AppRendererMode.Software, settings.RendererMode);
        Assert.Equal("en", settings.Language);
        Assert.True(settings.IsAutoPushEnabled);
        Assert.True(settings.TrySave());
        Assert.Empty(Directory.GetFiles(profile.Paths.SettingsDirectory, "Settings.json.broken-*"));
    }

    [Fact]
    public void RendererOverrideTakesPrecedenceWithoutChangingThePreference()
    {
        using var profile = new TestProfile();
        using var settings = new AppSettings(profile.Paths);
        Assert.Equal(AppRendererMode.Software, Program.ResolveRendererMode(null, settings));
        Assert.Equal(AppRendererMode.Hardware, Program.ResolveRendererMode(AppRendererMode.Hardware, settings));
        Assert.Equal(AppRendererMode.Software, settings.RendererMode);
        settings.RendererMode = AppRendererMode.Hardware;
        Assert.Equal(AppRendererMode.Hardware, Program.ResolveRendererMode(null, settings));
        Assert.Equal(AppRendererMode.Software, Program.ResolveRendererMode(AppRendererMode.Software, settings));
        Assert.Equal(AppRendererMode.Hardware, settings.RendererMode);
    }

    [Fact]
    public void StartupWithoutRendererUsesSoftware()
    {
        using var profile = new TestProfile();
        using var output = new StringWriter();
        bool english = AppLocalization.IsEnglish;
        try
        {
            var exit = Program.Run(["--data-dir", profile.Paths.RootDirectory, "--synthetic-count", "5",
                "--smoke-exit-ms", "300"], output, builder => builder.UsePlatform(new HeadlessPlatform()));
            Assert.Equal(0, exit);
            var events = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(JObject.Parse);
            Assert.Equal("Software", (string?)Assert.Single(events, e => e.ContainsKey("renderer"))["renderer"]);
        }
        finally { AppLocalization.SetEnglish(english); }
    }

    private static void ChooseRenderer(HeadlessView view, string option)
    {
        view.Click(Assert.Single(view.Elements, e => e.Role == Role.ComboBox && e.AriaLabel == Texts.RendererMode));
        view.Click(view.Elements.First(e => e.TextContent == option));
        view.Advance(TimeSpan.FromMilliseconds(300));
        view.Frame();
    }

    [Fact]
    public void RendererComboDoesNotReportAnUnsavedChoiceAsSaved()
    {
        using var profile = new TestProfile();
        Directory.CreateDirectory(Path.Join(profile.Paths.SettingsDirectory, AppSettings.SettingsFileName));
        using var session = LibrarySession.OpenSandbox(profile.Paths, 0);
        using var view = new HeadlessView(new SettingsWindowView(session, new AppState(), () => { }, () => false));
        ChooseRenderer(view, Texts.Enum_AppRendererMode_Hardware);
        Assert.Equal(AppRendererMode.Software, session.Settings.RendererMode);
        Assert.Contains(view.Elements, e => e.TextContent == Texts.ProxySaveFailed);
        Assert.DoesNotContain(view.Elements, e => e.TextContent == Texts.RendererRestartRequired);
    }

    [Fact]
    public void RendererComboPersistsChangesAndShowsNoticeOnlyWhenRestartIsNeeded()
    {
        using var profile = new TestProfile();
        using var session = LibrarySession.OpenSandbox(profile.Paths, 0);
        bool english = AppLocalization.IsEnglish;
        try
        {
            var state = new AppState();
            state.Load(session.Settings, true);
            using var view = new HeadlessView(new SettingsWindowView(session, state, () => { }, () => false));
            bool Notice() => view.Elements.Any(e => e.TextContent == Texts.RendererRestartRequired);

            Assert.Contains(view.Elements, e => e.TextContent == Texts.Enum_AppRendererMode_Software);
            Assert.False(Notice());
            ChooseRenderer(view, Texts.Enum_AppRendererMode_Hardware);
            Assert.Equal(AppRendererMode.Software, state.ActiveRenderer);
            Assert.Contains(view.Elements, e => e.TextContent == Texts.Enum_AppRendererMode_Hardware);
            Assert.Contains("\"RendererMode\": \"Hardware\"", File.ReadAllText(session.Settings.SettingsFilePath));
            Assert.True(Notice());
            ChooseRenderer(view, Texts.Enum_AppRendererMode_Software);
            Assert.Contains(view.Elements, e => e.TextContent == Texts.Enum_AppRendererMode_Software);
            Assert.Contains("\"RendererMode\": \"Software\"", File.ReadAllText(session.Settings.SettingsFilePath));
            Assert.False(Notice());
        }
        finally { AppLocalization.SetEnglish(english); }
    }
}
