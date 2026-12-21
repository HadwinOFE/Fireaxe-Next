using Avalonia.Controls;
using Avalonia.Interactivity;
using FireAxe.Resources;
using FireAxe.ViewModels;
using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;

namespace FireAxe.Views;

public partial class NewWorkshopAddonWindow : Window
{
    public NewWorkshopAddonWindow()
    {
        InitializeComponent();
        var handlers = new CompositeDisposable();
        Opened += (_, _) =>
        {
            idInput.Focus();
            idInput.SelectAll();
            var model = (NewWorkshopAddonViewModel)DataContext!;
            model.CloseRequested += Close;
            Disposable.Create(() => model.CloseRequested -= Close).DisposeWith(handlers);
            model.ReviewInteraction.RegisterHandler(async context =>
            {
                context.SetOutput(await WorkshopDependencyWindow.ReviewAsync(this, context.Input));
            }).DisposeWith(handlers);
            model.ShowMessageInteraction.RegisterHandler(async context =>
            {
                await CommonMessageBoxes.ShowInfo(this, context.Input, Texts.Error);
                context.SetOutput(Unit.Default);
            }).DisposeWith(handlers);
            model.ShowExceptionInteraction.RegisterHandler(async context =>
            {
                await CommonMessageBoxes.ShowException(this, context.Input);
                context.SetOutput(Unit.Default);
            }).DisposeWith(handlers);
        };
        Closed += (_, _) =>
        {
            (DataContext as NewWorkshopAddonViewModel)?.Dispose();
            handlers.Dispose();
        };
    }

    private void Cancel(object? sender, RoutedEventArgs e) => Close();
}
