using FireAxe.ViewModels;
using System;
using System.ComponentModel;
using System.Threading.Tasks;

namespace FireAxe.Views;

public partial class MainWindow
{
    private AppUpdateViewModel? _activeAppUpdate;
    private AppUpdateWindow? _updateWindow;

    private void TrackUpdate(AppUpdateViewModel model)
    {
        _activeAppUpdate = model;
        model.PropertyChanged += UpdateChanged;
    }

    private bool ResumeUpdate()
    {
        if (_activeAppUpdate == null) return false;
        _ = ReopenAsync();
        return true;
    }

    private async Task ReopenAsync()
    {
        try
        {
            if (_activeAppUpdate is not { } model) return;
            if (await ShowActiveUpdateAsync() == UpdateRequestReply.Ignore && ViewModel is { } vm)
                vm.AppSettings.SuppressedUpdateRequestVersion = model.Tag;
        }
        catch (Exception ex) { await CommonMessageBoxes.ReportEventError(this, ex); }
    }

    private async Task<UpdateRequestReply> ShowActiveUpdateAsync()
    {
        if (_updateWindow != null)
        {
            _updateWindow.Activate();
            return UpdateRequestReply.None;
        }
        _notices.ClearOperation(NoticeOperation.Update);
        var model = _activeAppUpdate!;
        _updateWindow = new AppUpdateWindow { DataContext = model };
        try { return await _updateWindow.ShowDialog<UpdateRequestReply>(this); }
        finally
        {
            _updateWindow = null;
            if (model.CanIgnore) ReleaseUpdate();
            else UpdateChanged(model, new(null));
        }
    }

    private void UpdateChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_activeAppUpdate is not { } model || model != sender) return;
        if (model.Cancelling || model.CanIgnore) _notices.ClearDownload();
        if (model.Cancelling)
        {
            if (_updateWindow == null && !model.IsDownloading) ReleaseUpdate();
            return;
        }
        if (_updateWindow != null && !_notices.HasDownload) return;
        if (!model.CanIgnore)
        {
            _notices.ShowDownload(model, () => ResumeUpdate());
            if (_updateWindow == null && args.PropertyName == nameof(model.IsInstalling)
                && !model.IsInstalling && model.Error != null) ResumeUpdate();
        }
        else if (args.PropertyName == nameof(model.IsDownloading))
        {
            if (model.Error != null || model.RequiresConfirmation)
                _notices.ShowDownloadWarning(model.Error ?? model.MirrorWarning, () => ResumeUpdate());
            else ReleaseUpdate();
        }
    }

    private void ReleaseUpdate()
    {
        var model = _activeAppUpdate;
        if (model == null) return;
        _activeAppUpdate = null;
        model.PropertyChanged -= UpdateChanged;
        _notices.ClearDownload();
        model.Dispose();
    }

    internal Task StopUpdateAsync()
    {
        var finished = _activeAppUpdate?.Finished ?? Task.CompletedTask;
        ReleaseUpdate();
        return finished;
    }
}
