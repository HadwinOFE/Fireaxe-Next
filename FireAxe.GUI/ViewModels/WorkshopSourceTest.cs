using FireAxe.Resources;
using ReactiveUI;
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;

namespace FireAxe.ViewModels;

// Each run owns its route provider. Its cancellation source also identifies the
// draft revision, including when a completed response is queued on the UI thread.
public sealed class WorkshopSourceTest : ViewModelBase
{
    private readonly ProxyDraft _proxy;
    private readonly Func<IProxyGenerationProvider, CancellationToken, Task<string>> _probe;
    private CancellationTokenSource? _current;
    public bool Running => _current != null;
    public string Result { get; private set => this.RaiseAndSetIfChanged(ref field, value); } = "";
    public ICommand Start { get; }
    public ICommand Cancel { get; }
    public bool Verified { get; private set; }

    public WorkshopSourceTest(ProxyDraft proxy, Func<IProxyGenerationProvider, CancellationToken, Task<string>> probe)
    {
        _proxy = proxy;
        _probe = probe;
        proxy.Edited += Invalidate;
        Start = ReactiveCommand.CreateFromTask(RunAsync);
        Cancel = ReactiveCommand.Create(() => { _current?.Cancel(); });
    }

    public void Invalidate()
    {
        var old = _current;
        _current = null;
        Verified = false;
        old?.Cancel();
        Result = "";
        this.RaisePropertyChanged(nameof(Running));
    }

    public async Task RunAsync()
    {
        Invalidate();
        using var run = _current = new CancellationTokenSource();
        this.RaisePropertyChanged(nameof(Running));
        Result = Texts.ProxyTesting;
        var timer = Stopwatch.StartNew();
        string message;
        try
        {
            var draft = _proxy.Snapshot() ?? throw new NetworkFailure(NetworkError.Configuration);
            using var isolated = draft.Open(AppSettingsExtensions.UserAgent);
            message = await _probe(isolated, run.Token);
        }
        catch (Exception ex)
        {
            message = ProxyDraft.Explain(NetworkFailure.Classify(ex).Reason);
        }
        if (_current != run) return;
        _current = null;
        if (run.IsCancellationRequested) message = Texts.ProxyCancelled;
        Verified = message == Texts.Success;
        Result = Texts.ProxyTestResult.FormatNoThrow(message, timer.ElapsedMilliseconds);
        this.RaisePropertyChanged(nameof(Running));
    }

    internal static async Task<string> KeyAsync(string key, IProxyGenerationProvider routes, CancellationToken token)
    {
        using var lease = routes.Acquire();
        return await PublishedFileUtils.TestSteamApiKeyAsync(key, lease.Http, token, diagnostic: true) switch
        {
            SteamApiKeyTestResult.Valid => Texts.Success,
            SteamApiKeyTestResult.InvalidFormat => Texts.SteamApiKeyStatusInvalidFormat,
            SteamApiKeyTestResult.Rejected => Texts.SteamApiKeyTestRejected,
            SteamApiKeyTestResult.NetworkError => Texts.SteamApiKeyTestNetworkError,
            _ => Texts.SteamApiKeyTestInconclusive
        };
    }

    internal static async Task<string> ThirdPartyAsync(IProxyGenerationProvider routes, CancellationToken token)
    {
        using var lease = routes.Acquire();
        return await PublishedFileUtils.TestThirdPartyAsync(lease.Http, token)
            ? Texts.Success : Texts.MetadataThirdFailed;
    }

    internal static async Task<string> AnonymousAsync(ISteamAnonymousWorkshopMetadataClient client,
        IProxyGenerationProvider routes, CancellationToken token)
    {
        var result = await client.TestConnectionAsync(routes, token);
        if (result.Cancelled) return Texts.ProxyCancelled;
        if (result.Succeeded) return Texts.Success;
        if (result.NetworkError is NetworkError.Configuration or NetworkError.ProxyConnection
            or NetworkError.ProxyAuthentication or NetworkError.Timeout or NetworkError.Tls)
            return ProxyDraft.Explain(result.NetworkError.Value);
        return Texts.MetadataAnonymousFailed;
    }
}
