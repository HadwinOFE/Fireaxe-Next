using System.ComponentModel;
using AwAUI;
using AwAUI.UI;
using AwAUI.Platform;
using FireAxe.AwAUIApp.Platform;
using FireAxe.AwAUIApp.Services;
using FireAxe.Resources;
using C = AwAUI.Controls;
using Icons = FireAxe.AwAUIApp.Theme.FireAxeIcons;

namespace FireAxe.AwAUIApp.Views;

internal sealed partial class VpkConflictIgnoreManagerWindow(LibraryTools tools) : LibraryToolWindow(tools)
{
    private sealed record LegacyItem(VpkAddon Addon, string? File);
    private readonly HashSet<Guid> _selected = [], _expanded = [];
    private readonly HashSet<string> _selectedRules = new(StringComparer.OrdinalIgnoreCase);
    private ToolList<AddonNode>? _mods;
    private ToolList<string>? _rules;
    private ToolList<LegacyItem>? _legacy;
    private LegacyItem[] _legacyRows = [];
    private bool _showLegacy;
    private int _tab;
    private string _input = "", _search = "";
    internal AddonNode[] Rows { get; private set; } = [];
    internal string[] Rules { get; private set; } = [];
    internal VpkAddon[] Legacy { get; private set; } = [];

    internal static VpkAddon? Source(AddonNode node) =>
        node is RefAddonNode reference ? reference.ActualSourceAddon as VpkAddon : node as VpkAddon;

    protected override void OnMount()
    {
        base.OnMount();
        Settings.PropertyChanged += Changed;
        Library.PropertyChanged += Changed;
        if (HostWindow != null) HostWindow.Activated += Activated;
        Reload();
    }

    protected override void Cleanup()
    {
        Settings.PropertyChanged -= Changed;
        Library.PropertyChanged -= Changed;
        if (HostWindow != null) HostWindow.Activated -= Activated;
    }

    private void Activated(Window _) => Reload();

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppSettings.VpkAddonConflictCheckSettings)
            or nameof(AddonRoot.CheckVpkAddonConflictsTask)) Post(Reload);
    }

    internal void Reload()
    {
        if (!Live) return;
        var nodes = Library.GetDescendants().Where(n => n.IsValid && !n.IsPendingDeletion).ToArray();
        Rows = nodes.Where(n => Source(n) is { IsValid: true, IsConflictCheckIgnored: true }).ToArray();
        _selected.IntersectWith(Rows.Select(n => n.Id));
        Legacy = nodes.OfType<VpkAddon>().Where(n => n.ConflictIgnoringFiles.Count > 0).ToArray();
        var legacy = new List<LegacyItem>();
        foreach (var addon in Legacy)
        {
            legacy.Add(new(addon, null));
            if (_expanded.Contains(addon.Id))
                legacy.AddRange(addon.ConflictIgnoringFiles.Select(file => new LegacyItem(addon, file)));
        }
        _legacyRows = legacy.ToArray();
        Filter(_search);
    }

    private void Filter(string search)
    {
        _search = search;
        Rules = Settings.CustomVpkConflictIgnoreRules.Where(rule =>
            rule.Contains(search, StringComparison.OrdinalIgnoreCase)).ToArray();
        _selectedRules.IntersectWith(Rules);
        Refresh();
    }

    internal void SetIgnored(IEnumerable<AddonNode> nodes, bool ignored)
    {
        var sources = nodes.Where(n => n.IsValid && n.Root == Library && !n.IsPendingDeletion)
            .Select(Source).OfType<VpkAddon>().Where(n => n.IsValid && !n.IsPendingDeletion).Distinct().ToArray();
        ConflictEdit(() => { foreach (var source in sources) source.IsConflictCheckIgnored = ignored; });
        Reload();
    }

    internal void Convert(VpkAddon addon)
    {
        if (!addon.IsValid || addon.Root != Library) return;
        ConflictEdit(addon.ConvertFileIgnoresToAddonIgnore);
        Reload();
    }

    internal void AddRules(IEnumerable<string> lines)
    {
        SetRules(Settings.CustomVpkConflictIgnoreRules.Concat(lines));
        Filter(_search);
    }

    internal void RemoveRules(IEnumerable<string> rules)
    {
        SetRules(Settings.CustomVpkConflictIgnoreRules.Except(rules, StringComparer.OrdinalIgnoreCase));
        Filter(_search);
    }

    private string RulePath(string path, bool writing)
    {
        var full = Path.GetFullPath(path);
        var root = Tools.Session.Profile.RootDirectory;
        if (!Path.GetExtension(full).Equals(".txt", StringComparison.OrdinalIgnoreCase)
            || Tools.Session.IsSandbox && !full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || Path.GetFileName(full).Contains(':'))
            throw new IOException(Texts.InvalidFilePath);
        if (!Tools.Session.IsSandbox) return full;
        var parent = Path.GetDirectoryName(full)!;
        SandboxProfilePaths.RejectLink(root);
        if (!parent.Equals(root, StringComparison.OrdinalIgnoreCase))
            SandboxProfilePaths.CheckImportPath(root, parent);
        if (!writing || File.Exists(full)) SandboxProfilePaths.RejectLink(full);
        return full;
    }

    internal async Task ImportAsync(IEnumerable<string> paths)
    {
        var lines = new List<string>();
        var token = Lifetime;
        foreach (var path in paths)
            lines.AddRange(await File.ReadAllLinesAsync(RulePath(path, false), token));
        if (Live) AddRules(lines);
    }

    internal Task ExportAsync(string path)
    {
        string full = RulePath(path, true);
        var rules = Settings.CustomVpkConflictIgnoreRules;
        string data = rules.Count == 0 ? "" : string.Join(Environment.NewLine, rules) + Environment.NewLine;
        return Task.Run(() => FileSystemUtils.AtomicWriteAllText(full, data), Lifetime);
    }

    private async Task PickAsync(bool export)
    {
        if (!Platform.Files.IsSupported) throw new NotSupportedException(Texts.InvalidFilePath);
        var options = new FilePickerOptions
        {
            Title = export ? Texts.ConflictIgnoreExport : Texts.ConflictIgnoreImport,
            Owner = Platform.Owner, AllowMultiple = !export,
            FileTypes = { new FilePickerFileType("*.txt") { Patterns = { "*.txt" } } },
            DefaultExtension = "txt", SuggestedFileName = export ? "conflict-rules.txt" : null
        };
        if (export)
        {
            var picked = await Platform.Files.PickSaveFileAsync(options, Lifetime);
            if (Live && picked.IsOk && picked.Value != null) await ExportAsync(picked.Value.Path);
            else if (picked.Error != null) throw picked.Error;
        }
        else
        {
            var picked = await Platform.Files.PickFilesAsync(options, Lifetime);
            if (Live && picked.IsOk && picked.Value != null) await ImportAsync(picked.Value.Select(f => f.Path));
            else if (picked.Error != null) throw picked.Error;
        }
    }

    private async Task AddMods()
    {
        var selected = await Dialogs.ShowDialogAsync<AddonNode[]>(
            new("conflict-picker", Texts.ConflictIgnoreAddMods, 660, 610, 470, 380, Library, HostWindow),
            close => new IgnoredModPicker(Tools, close), Lifetime);
        if (Live && selected != null) SetIgnored(selected, true);
    }

    private Node ModRow(AddonNode node)
    {
        string metadata = string.Join(" · ", node.Group?.NodePath ?? Texts.RootGroup,
            Source(node) is WorkshopVpkAddon ? Texts.ConflictIgnoreWorkshop : Texts.ConflictIgnoreLocal);
        bool enabled = node.IsEnabledInHierarchy;
        return ActionRow(_selected.Contains(node.Id), () =>
        {
            if (!_selected.Add(node.Id)) _selected.Remove(node.Id);
            Rows = [.. Rows];
            Refresh();
        }, Thumbnail(node), Caption(node.Name, metadata), T(enabled ? Texts.ConflictIgnoreOn : Texts.ConflictIgnoreOff,
            enabled ? "fa-tool-ok" : "fa-tool-muted"));
    }

    private Node RuleRow(string rule) => ActionRow(_selectedRules.Contains(rule), () =>
    {
        if (!_selectedRules.Add(rule)) _selectedRules.Remove(rule);
        Rules = [.. Rules];
        Refresh();
    }, Tip(rule, Clip(rule)));

    private Node LegacyRow(LegacyItem row)
    {
        var addon = row.Addon;
        void Modify(Action change)
        {
            if (!addon.IsValid) return;
            ConflictEdit(change);
            Reload();
        }
        if (row.File is { } file)
            return Box("fa-tool-row", Box("fa-tree-space"), Box("fa-grow", Clip(file)),
                ActionButton(Texts.Remove, () => Modify(() => addon.RemoveConflictIgnoringFile(file))));
        return Box("fa-tool-row", Branch(addon.Name, _expanded.Contains(addon.Id), () =>
        {
            if (!_expanded.Add(addon.Id)) _expanded.Remove(addon.Id);
            Reload();
        }), Box("fa-grow", Clip(addon.Name)), T(addon.ConflictIgnoringFiles.Count.ToString()),
            ActionButton(Texts.RemoveAll, () => Modify(addon.ClearConflictIgnoringFiles)),
            ActionButton(Texts.ConflictIgnoreConvert, () => Convert(addon)));
    }

    private Node ModsPage() => Box("fa-tool-split",
        Rows.Length == 0 ? Empty(Icons.Conflict, Texts.ToolEmptyConflictIgnoreMods)
            : (_mods ??= new(n => n.Id, ModRow, 58)).View(Rows),
        Box("fa-tool-card fa-side-actions", ActionButton(Texts.ConflictIgnoreAddMods, () => Run(AddMods)),
            ActionButton(Texts.ConflictIgnoreRestore, () => SetIgnored(Rows.Where(n => _selected.Contains(n.Id)), false),
                _selected.Count != 0),
            ActionButton(Texts.ConflictIgnoreRestoreAll, () => Run(async () =>
            {
                if (await Dialogs.ConfirmAsync(Texts.Warning, Texts.ConflictIgnoreConfirm, ct: Lifetime) && Live)
                    SetIgnored(Rows, false);
            }), Rows.Length != 0),
            ActionButton(Texts.LocateAddon, () => Locate(Rows.FirstOrDefault(n => _selected.Contains(n.Id))),
                _selected.Count == 1)));

    private Node RulesPage()
    {
        var input = new TextArea { Class = "fa-tool-field fa-tool-scroll fa-rule-input", Value = _input,
            AriaLabel = Texts.ConflictIgnoreSyntax, OnInput = e => _input = e.Value,
            OnKeyDown = e => { if (e.Key == "Enter") e.StopPropagation(); } };
        var page = Box("fa-tool-page", Box("fa-tool-card", T(Texts.ConflictIgnoreSyntax, "fa-tool-muted"),
            Box("fa-inline", input, ActionButton(Texts.ConflictIgnoreAdd, () =>
            {
                AddRules(_input.Split(['\r', '\n']));
                _input = "";
                Refresh();
            })), Check(Texts.IgnoreHalfLife2FilesForVpkAddonConflicts, Settings.IgnoreHalfLife2FilesForVpkAddonConflicts, b =>
            {
                Settings.IgnoreHalfLife2FilesForVpkAddonConflicts = b;
                Run(() => { Settings.Save(); return Task.CompletedTask; });
            })),
            Box("fa-tool-split", Box("fa-tool-page",
                Box("fa-inline", SearchBox(Texts.ConflictIgnoreSearch, _search, Filter)),
                Rules.Length == 0 ? Empty(Icons.Sliders, Texts.ToolEmptyConflictIgnoreRules) :
                    (_rules ??= new(s => s, RuleRow, 36)).View(Rules)),
                Box("fa-tool-card fa-side-actions fa-tool-scroll",
                    ActionButton(Texts.Remove, () => RemoveRules(_selectedRules), _selectedRules.Count != 0),
                    ActionButton(Texts.ConflictIgnoreClear, () => Run(async () =>
                    {
                        if (await Dialogs.ConfirmAsync(Texts.Warning, Texts.ConflictIgnoreClearConfirm, ct: Lifetime) && Live)
                            RemoveRules(Settings.CustomVpkConflictIgnoreRules);
                    })),
                    ActionButton(Texts.ConflictIgnoreImport, () => Run(() => PickAsync(false))),
                    ActionButton(Texts.ConflictIgnoreExport, () => Run(() => PickAsync(true))))));
        if (Legacy.Length > 0)
        {
            void Expand() { _showLegacy = !_showLegacy; Refresh(); }
            page.Children.Add(ActionRow(false, Expand, Branch(Texts.ConflictIgnoreLegacy, _showLegacy, Expand),
                T(Texts.ConflictIgnoreLegacy)));
            if (_showLegacy) page.Children.Add((_legacy ??= new(i => (i.Addon.Id, i.File), LegacyRow, 46))
                .View(_legacyRows, "fa-legacy-list"));
        }
        return page;
    }

    protected override Node Build() => WindowBody(
        ToolWindowHeader(Icons.Sliders, Texts.ConflictIgnoreManager, Texts.ToolHelpVpkConflictIgnoreManager),
        Box("fa-tool-card", Tabs([Texts.ConflictIgnoreMods, Texts.ConflictIgnoreRules], _tab, i => { _tab = i; Reload(); })),
        _tab == 0 ? ModsPage() : RulesPage());
}

internal sealed partial class IgnoredModPicker(LibraryTools tools, Action<AddonNode[]> close) : LibraryToolWindow(tools)
{
    private readonly HashSet<AddonNode> _selected = [];
    private ToolList<AddonNode>? _list;
    private string _query = "";
    private Node Row(AddonNode node) => ActionRow(_selected.Contains(node), () =>
    {
        if (!_selected.Add(node)) _selected.Remove(node);
        Refresh();
    }, Thumbnail(node), Clip(node.NodePath));

    protected override Node Build()
    {
        var nodes = Library.GetDescendants().Where(n => n.IsValid && !n.IsPendingDeletion &&
            VpkConflictIgnoreManagerWindow.Source(n) is { IsConflictCheckIgnored: false }
            && n.NodePath.Contains(_query, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        return WindowBody(ToolWindowHeader(Icons.Conflict, Texts.ConflictIgnoreAddMods),
            Box("fa-inline", SearchBox(Texts.Search, _query, s => { _query = s; Refresh(); }, true)),
            (_list ??= new(n => n.Id, Row, 58)).View(nodes),
            Box("fa-tool-footer", ActionButton(Texts.Cancel, Escape),
                ActionButton(Texts.Confirm, () => close(_selected.ToArray()), _selected.Count > 0, true)));
    }
}
