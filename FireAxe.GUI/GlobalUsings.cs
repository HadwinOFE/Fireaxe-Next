global using ReactiveUI.Binding;
global using ReactiveUI.Primitives.Disposables;
global using RxVoid = ReactiveUI.Primitives.RxVoid;

internal static class MultipleDisposableDisposeWithExtensions
{
    // ReactiveUI 28: WhenActivated hands out MultipleDisposable; the old
    // System.Reactive DisposeWith(CompositeDisposable) no longer applies.
    public static T DisposeWith<T>(this T disposable, MultipleDisposable disposables)
        where T : System.IDisposable
    {
        disposables.Add(disposable);
        return disposable;
    }
}
