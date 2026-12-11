using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace FireAxe.Views;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        repoHyperlink.NavigateUri = new System.Uri(AppGlobal.GithubRepoLink);
        upstreamRepoHyperlink.NavigateUri = new System.Uri(AppGlobal.UpstreamGithubRepoLink);
        openLogDirectoryButton.Click += (_, _) => Utils.OpenLogDirectory();
    }
}