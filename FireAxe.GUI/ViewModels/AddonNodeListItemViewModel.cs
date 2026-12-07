using Avalonia;
using Microsoft.Extensions.DependencyInjection;
using ReactiveUI;
using System;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;

namespace FireAxe.ViewModels;

public class AddonNodeListItemViewModel : AddonNodeSimpleViewModel
{
    private bool _showSourceBadge = false;

    public AddonNodeListItemViewModel(AddonNode addon) : base(addon)
    {
        this.WhenActivated((CompositeDisposable disposables) =>
        {
            var settings = (Application.Current as App)?.Services.GetService<AppSettings>();

            void Update()
            {
                var node = Addon;
                var target = node is RefAddonNode refNode ? refNode.ActualSourceAddon : node;
                ShowSourceBadge = (settings?.IsSourceBadgeVisible ?? true) && target is WorkshopVpkAddon;
            }

            this.WhenAnyValue(x => x.Addon).Subscribe(_ => Update()).DisposeWith(disposables);
            if (settings is not null)
            {
                settings.WhenAnyValue(x => x.IsSourceBadgeVisible).Subscribe(_ => Update()).DisposeWith(disposables);
            }
            Update();
        });
    }

    public bool ShowSourceBadge
    {
        get => _showSourceBadge;
        private set => this.RaiseAndSetIfChanged(ref _showSourceBadge, value);
    }
}
