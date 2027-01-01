using AwAUI;
using AwAUI.Desktop;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Themes.Fluent;
using AwAUI.UI;
using FireAxe.AwAUIApp.Theme;
using Xunit;

// The desktop lifetime and the default resource culture are process-wide.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace FireAxe.AwAUIApp.Tests;

internal sealed class HeadlessView : IDisposable
{
    private readonly HeadlessPlatform _platform = new();
    private readonly AwAppBuilder _builder;
    private readonly UIHost _host;
    private readonly List<Exception> _errors = [];

    public HeadlessView(Node content)
    {
        _builder = AwAppBuilder.Create()
            .UsePlatform(_platform)
            .UseSoftwareRenderer()
            .UseSynchronizationContext(false)
            .UseWindow(w => w.Size = new Size(1145, 700))
            .UseStyleSheet(FluentTheme.StyleSheet)
            .UseStyleSheet(FireAxeTheme.CreateStyleSheet())
            .ConfigureHost(h =>
            {
                h.Root.UnhandledError += error => _errors.Add(error.Exception);
                FireAxeTheme.ApplyVariant(h, dark: true);
            });
        _host = _builder.CreateHost(content);
        Window.Show();
        Frame();
    }

    internal void Reply(MessageBoxResult answer) => _platform.Dialogs.Enqueue(answer);

    public UIRoot Root => _host.Root;
    public HeadlessWindow Window => (HeadlessWindow)_host.Window;
    public IEnumerable<Element> Elements => Walk(Root.RootElement);

    private static IEnumerable<Element> Walk(Element element)
    {
        yield return element;
        foreach (var child in element.Children)
            foreach (var nested in Walk(child)) yield return nested;
    }

    public void Frame()
    {
        _platform.RunFrame();
        if (_errors.Count > 0) throw new AggregateException(_errors);
    }

    public void Advance(TimeSpan interval)
    {
        var previous = _platform.FrameInterval;
        _platform.FrameInterval = interval;
        try { Frame(); }
        finally { _platform.FrameInterval = previous; }
    }

    public void Until(Func<bool> ready)
    {
        var wait = System.Diagnostics.Stopwatch.StartNew();
        while (!ready() && wait.Elapsed < TimeSpan.FromSeconds(10))
        {
            Frame();
            Thread.Yield();
        }
        Assert.True(ready(), "Timed out waiting for UI work");
        Frame();
    }

    // These model operations finish without a dispatcher. Keep the host on its creating
    // thread and don't let a frame enumerate the tree during a background mutation.
    public void WaitForMutation(Task task)
    {
        Assert.True(SpinWait.SpinUntil(() => task.IsCompleted, TimeSpan.FromSeconds(10)),
            "Timed out waiting for model work");
        Assert.True(task.IsCompletedSuccessfully, task.Exception?.ToString());
        Frame();
    }

    public void Pointer(RawPointerEventType type, Point position, PointerButtons button, PointerButtons held,
        KeyModifiers modifiers = KeyModifiers.None)
    {
        Window.SendPointer(new(type, PointerType.Mouse, 1, position, button, held, modifiers, _platform.Clock.Now));
        Frame();
    }

    public void Click(Element target, KeyModifiers modifiers = KeyModifiers.None)
    {
        var bounds = target.GetBoundingClientRect();
        Assert.True(bounds.Width > 0 && bounds.Height > 0, target.ClassName);
        var point = new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
        Window.SendPointer(new(RawPointerEventType.Down, PointerType.Mouse, 1, point, PointerButtons.Left,
            PointerButtons.Left, modifiers, _platform.Clock.Now));
        Window.SendPointer(new(RawPointerEventType.Up, PointerType.Mouse, 1, point, PointerButtons.Left,
            PointerButtons.None, modifiers, _platform.Clock.Now));
        Frame();
    }

    public void Dispose()
    {
        _host.Dispose();
        _builder.Dispose();
    }
}
