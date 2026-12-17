using System;
using System.Threading;
using System.Threading.Tasks;

namespace FireAxe.ViewModels;

internal static class PreviewPresentation
{
    // Decoding can finish after virtualization has recycled the view.
    internal static async Task PublishAsync<T>(Task<T?> pending, Func<bool> current,
        Action<T?> publish, CancellationToken token) where T : class, IDisposable
    {
        var image = await pending;
        if (!token.IsCancellationRequested && current()) publish(image);
        else image?.Dispose();
    }
}
