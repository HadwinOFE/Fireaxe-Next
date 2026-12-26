using ReactiveUI;
using System;
using System.Net.Http;
using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using FireAxe.Resources;
using System.Reactive.Disposables.Fluent;

namespace FireAxe.ViewModels;

public sealed class NewWorkshopCollectionViewModel : ViewModelBase, IActivatableViewModel, IValidity, IDisposable
{
    private readonly AddonRoot _addonRoot;
    private readonly ValidRef<AddonGroup>? _addonGroupRef = null;

    private string _collectionId = "";
    private bool _includeLinkedCollections = true;

    private CancellationTokenSource? _createCts = null;

    private bool _created = false;
    private bool _creating = false;
    private bool _valid = true;
    private bool _disposed = false;

    public NewWorkshopCollectionViewModel(AddonRoot addonRoot, AddonGroup? addonGroup, string? collectionId = null)
    {
        ArgumentNullException.ThrowIfNull(addonRoot);
        _addonRoot = addonRoot;
        _collectionId = collectionId ?? "";
        if (addonGroup is not null)
        {
            _addonGroupRef = new(addonGroup);
        }

        CreateCommand = ReactiveCommand.CreateFromTask(CreateAsync);

        this.WhenActivated((MultipleDisposable disposables) =>
        {
            _addonRoot.RegisterInvalidHandler(() => IsValid = false)
                .DisposeWith(disposables);
        });
    }

    public event Action? CloseRequested = null;

    public ViewModelActivator Activator { get; } = new();

    public bool IsValid
    {
        get => _valid;
        private set => this.RaiseAndSetIfChanged(ref _valid, value);
    }

    public bool IsCreating
    {
        get => _creating;
        private set => this.RaiseAndSetIfChanged(ref _creating, value);
    }

    public string CollectionId
    {
        get => _collectionId;
        set
        {
            this.RaiseAndSetIfChanged(ref _collectionId, value ?? "");
            Error = null;
        }
    }

    public bool IncludeLinkedCollections
    {
        get => _includeLinkedCollections;
        set => this.RaiseAndSetIfChanged(ref _includeLinkedCollections, value);
    }

    public ReactiveCommand<RxVoid, RxVoid> CreateCommand { get; }

    public string? Error { get; private set => this.RaiseAndSetIfChanged(ref field, value); }

    private static string NetworkMessage(NetworkError reason, System.Net.HttpStatusCode? status)
        => Texts.WorkshopNetworkHint.FormatNoThrow(ProxyDraft.Explain(reason, status));

    private static string? Explain(WorkshopCollectionFetchResult result, GetPublishedFileDetailsResult details)
    {
        if (details.IsSucceeded && !details.Content.IsCollection) return Texts.CollectionIsMod;
        if (result.Status == WorkshopCollectionFetchStatus.NetworkError)
            return NetworkMessage(result.FailureReason ?? NetworkError.Network, result.FailureStatus);
        if (result.Status == WorkshopCollectionFetchStatus.NotFoundOrPrivate ||
            details.Status == GetPublishedFileDetailsResultStatus.InvalidPublishedFileId) return Texts.CollectionPrivate;
        if (result.Status == WorkshopCollectionFetchStatus.InvalidResponse) return Texts.CollectionInvalidResponse;
        if (result.Status == WorkshopCollectionFetchStatus.Empty) return Texts.CollectionEmpty;
        if (details.FailureReason is { } reason) return NetworkMessage(reason, details.FailureStatus);
        return details.IsSucceeded ? null : Texts.CollectionNoDetails;
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            IsValid = false;

            CancelCreate();

            _disposed = true;
        }
    }
    
    private void CancelCreate()
    {
        if (_createCts is not null)
        {
            _createCts.Cancel();
            _createCts.Dispose();
            _createCts = null;
        }
    }

    public async Task CreateAsync()
    {
        this.ThrowIfInvalid();

        if (IsCreating)
        {
            return;
        }
        if (_created)
        {
            return;
        }

        Error = null;
        IsCreating = true;
        try
        {
            ulong collectionId;
            if (!PublishedFileUtils.TryParsePublishedFileId(CollectionId, out collectionId))
            {
                Error = Texts.InvalidCollectionIdMessage;
                return;
            }

            _createCts ??= new();

            var token = _createCts.Token;
            WorkshopCollectionFetchResult content;
            GetPublishedFileDetailsResult details;
            try
            {
                using var lease = _addonRoot.ProxyGenerations!.Acquire();
                var items = WorkshopCollectionUtils.GetWorkshopCollectionContentDetailedAsync(collectionId,
                    IncludeLinkedCollections, lease.Http, token);
                var metadata = PublishedFileUtils.GetPublishedFileDetailsAsync(collectionId, lease.Http,
                    _addonRoot.SteamApiKey, token, metadataOptions: _addonRoot.MetadataOptions(lease));
                await Task.WhenAll(items, metadata);
                content = await items;
                details = await metadata;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                var failure = NetworkFailure.Classify(ex);
                Error = NetworkMessage(failure.Reason, failure.Status);
                return;
            }

            if (token.IsCancellationRequested || !IsValid || !_addonRoot.IsValid) return;
            Error = Explain(content, details);
            if (Error != null) return;
            var itemIds = content.ItemIds;
            var collectionDetails = details.Content;
            var collectionGroup = AddonNode.Create<AddonGroup>(_addonRoot, _addonGroupRef?.TryGet());
            var title = PublishedFileUtils.PrepareTitleForLocalName(collectionDetails.Title);
            collectionGroup.Name = collectionGroup.Parent.GetUniqueChildName(title);
            foreach (var itemId in itemIds)
            {
                var addon = AddonNode.Create<WorkshopVpkAddon>(_addonRoot, collectionGroup);
                addon.Name = addon.Parent.GetUniqueChildName(Texts.UnnamedWorkshopAddon);
                addon.RequestAutoSetName = true;
                addon.PublishedFileId = itemId;
            }

            _created = true;
            CloseRequested?.Invoke();
        }
        finally
        {
            IsCreating = false;
        }
    }
}
