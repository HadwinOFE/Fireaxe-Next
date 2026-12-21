using FireAxe.Resources;
using ReactiveUI;
using System;
using System.Reactive;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace FireAxe.ViewModels;

public sealed class NewWorkshopAddonViewModel : ViewModelBase, IDisposable
{
    private readonly AddonNodeExplorerViewModel _explorer;
    private readonly CancellationTokenSource _closed = new();

    public NewWorkshopAddonViewModel(AddonNodeExplorerViewModel explorer)
    {
        _explorer = explorer;
        CreateCommand = ReactiveCommand.CreateFromTask(CreateAsync);
    }

    public string ItemId { get; set => this.RaiseAndSetIfChanged(ref field, value); } = "";
    public bool IsCreating { get; private set => this.RaiseAndSetIfChanged(ref field, value); }
    public ReactiveCommand<RxVoid, RxVoid> CreateCommand { get; }
    public Interaction<WorkshopReview, WorkshopChoice> ReviewInteraction { get; } = new();
    public Interaction<string, Unit> ShowMessageInteraction { get; } = new();
    public Interaction<Exception, Unit> ShowExceptionInteraction { get; } = new();
    public event Action? CloseRequested;

    public async Task CreateAsync()
    {
        if (IsCreating || _closed.IsCancellationRequested || !_explorer.IsValid) return;
        if (string.IsNullOrWhiteSpace(ItemId) || !PublishedFileUtils.TryParsePublishedFileId(ItemId, out var id))
        {
            await ShowMessageInteraction.Handle(Texts.InvalidPublishedFileIdMessage);
            return;
        }

        var root = _explorer.AddonRoot;
        var parent = _explorer.CurrentGroup;
        var token = _closed.Token;
        bool Current() => !token.IsCancellationRequested && _explorer.IsValid && root.IsValid
            && parent is not { IsValid: false } && _explorer.CurrentGroup == parent;

        IsCreating = true;
        try
        {
            var result = await WorkshopReview.RunAsync(root, parent, id, null, false, ReviewInteraction, Current, token);
            if (!Current()) return;
            if (result.Choice == WorkshopChoice.Collection)
            {
                CloseRequested?.Invoke();
                await _explorer.OpenNewWorkshopCollectionAsync(id.ToString());
                return;
            }
            if (result.Choice == WorkshopChoice.Single)
                _explorer.NewWorkshopAddon().PublishedFileId = id;
            else if (result.Main is { } main)
                _explorer.GotoNode(main);
            else return;
            CloseRequested?.Invoke();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (Current()) await ShowExceptionInteraction.Handle(ex);
        }
        finally { IsCreating = false; }
    }

    public void Dispose()
    {
        if (_closed.IsCancellationRequested) return;
        _closed.Cancel();
        _closed.Dispose();
    }
}
