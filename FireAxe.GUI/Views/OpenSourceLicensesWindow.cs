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

internal sealed partial class OpenSourceLicensesWindow(AppState state) : ToolWindowContent(state)
{
    private int _index;
    private string? _status;
    private string _text = Read("Apache-2.0.txt");
    private string? _notice;
    internal static readonly string[] Files =
        ["Apache-2.0.txt", "LGPL-RELINKING.md", "LGPL-2.1.txt", "NOTICE.txt", "AwAUI-LICENSE.txt", "Lucide-LICENSE.txt"];

    internal static string Read(string name)
    {
        using var reader = new StreamReader(AppGlobal.OpenExportedAsset(name));
        return reader.ReadToEnd();
    }
    internal void Select(int index)
    {
        _index = index;
        _text = Read(Files[index]);
        _notice = index == 1 ? Read("NOTICE.txt") : null;
        _status = null;
        Refresh();
    }

    private async Task Copy()
    {
        try
        {
            _status = await new AwAuiClipboardService(Platform).SetTextAsync(_notice == null ? _text : _text + "\n\n" + _notice, Lifetime)
                ? Texts.LicenseCopied : Texts.LicenseCopyFailed;
        }
        catch (Exception) { _status = Texts.LicenseCopyFailed; }
        Refresh();
    }

    private Node Document()
    {
        var scroller = Box("fa-license-md fa-tool-scroll");
        scroller.Key = _index;
        int key = 0;
        void Add(Node block) { block.Key = key++; scroller.Children.Add(block); }
        void PlainText(string value)
        {
            foreach (var lines in value.Replace("\r", "").Split('\n').Chunk(24))
                Add(T(string.Join('\n', lines), "fa-license-code fa-selectable"));
        }
        if (_index != 1) PlainText(_text);
        else
        {
            bool code = false;
            foreach (var raw in _text.Replace("\r", "").Split('\n'))
            {
                var line = raw.Trim();
                if (line.StartsWith("```")) { code = !code; continue; }
                if (line.Length == 0) continue;
                if (code) { Add(T(raw, "fa-license-code fa-selectable")); continue; }
                if (line.StartsWith('#')) { Add(T(line.TrimStart('#', ' '), "fa-section-title fa-selectable")); continue; }
                Add(T(line.StartsWith("- ") || line.StartsWith("* ") ? "• " + line[2..] : line, "fa-selectable"));
                foreach (System.Text.RegularExpressions.Match link in System.Text.RegularExpressions.Regex.Matches(line,
                    @"\[([^\]]+)\]\(([^)]+)\)"))
                {
                    var target = link.Groups[2].Value;
                    var label = link.Groups[1].Value;
                    if (target.Contains("LGPL-2.1")) Add(ActionButton(label, () => Select(2)));
                    else if (target.Contains("NOTICE")) Add(ActionButton(label, () => Select(3)));
                    else if (Uri.TryCreate(target, UriKind.Absolute, out var url) && url.Scheme is "http" or "https")
                        Add(ActionButton(label, () => Run(() => new AwAuiLauncherService(Platform).LaunchUriAsync(url, Lifetime))));
                }
            }
            if (_notice != null) PlainText(_notice);
        }
        return scroller;
    }

    protected override Node Build()
    {
        var nav = Box("fa-stack fa-side-actions fa-tool-scroll");
        nav.AriaLabel = Texts.LicenseComponents;
        string[] names = ["FireAxe Next · Apache 2.0", "SteamKit2 3.5.0", "LGPL 2.1", Texts.LicenseNotices,
            "AwAUI · MIT", "Lucide · ISC / MIT"];
        for (int i = 0; i < names.Length; i++)
        {
            int index = i;
            var button = ActionButton(names[i], () => Select(index), primary: index == _index);
            button.Key = index;
            nav.Children.Add(button);
        }
        return WindowBody(ToolWindowHeader(Icons.Log, Texts.OpenSourceLicenses), Box("fa-tool-split", nav, Document()),
            Box("fa-tool-footer", T(_status, "fa-tool-muted"), ActionButton(Texts.LicenseCopy, () => Run(Copy), primary: true)));
    }
}
