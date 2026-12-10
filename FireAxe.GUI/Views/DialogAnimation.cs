using System;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using Ursa.Controls;

namespace FireAxe.Views;

/// <summary>
/// "Settle" popup animation for the Ursa dialog windows (MessageBox and
/// custom dialogs), which are separate windows with no built-in motion:
/// enter fades in while scaling 0.98 -&gt; 1.00 over 190ms, exit fades out
/// scaling to 0.99 over 130ms. Also owns the runtime side of the
/// interface-animation setting: when off, the shared motion Transitions
/// resources are swapped for empty ones and dialogs open/close instantly.
/// </summary>
public static class DialogAnimation
{
    private static readonly string[] MotionResourceKeys =
    {
        "motion_background_120",
        "motion_borderbrush_150",
        "motion_fill_120",
        "motion_button_100"
    };

    private static Func<bool> _isEnabled = () => true;
    private static bool _registered;

    public static void Register(Func<bool> isEnabled)
    {
        _isEnabled = isEnabled;
        if (_registered)
        {
            return;
        }
        _registered = true;
        Window.WindowOpenedEvent.AddClassHandler<Window>(OnWindowOpened);
    }

    /// <summary>
    /// Applies the setting to the shared color-transition resources.
    /// DynamicResource subscribers pick the swap up immediately; removing
    /// the override restores the merged-dictionary defaults.
    /// </summary>
    public static void ApplySetting(Application application, bool enabled)
    {
        foreach (var key in MotionResourceKeys)
        {
            if (enabled)
            {
                application.Resources.Remove(key);
            }
            else
            {
                application.Resources[key] = new Transitions();
            }
        }
    }

    private static void OnWindowOpened(Window window, RoutedEventArgs args)
    {
        if (!_isEnabled() || window is not (MessageBoxWindow or CustomDialogWindow))
        {
            return;
        }

        var closing = false;
        var allowClose = false;

        window.Opacity = 0;
        window.RenderTransform = TransformOperations.Parse("scale(0.98)");
        window.Transitions = CreateTransitions(
            TimeSpan.FromMilliseconds(190),
            new SplineEasing(0.215, 0.61, 0.355, 1));
        Dispatcher.UIThread.Post(() =>
        {
            if (!closing)
            {
                window.Opacity = 1;
                window.RenderTransform = TransformOperations.Parse("scale(1)");
            }
        }, DispatcherPriority.Render);

        window.Closing += (_, e) =>
        {
            if (allowClose || !_isEnabled() ||
                e.CloseReason != WindowCloseReason.WindowClosing)
            {
                return;
            }

            // First close request: play the exit, then really close.
            // Repeat requests during the exit are swallowed so they cannot
            // overwrite the dialog result.
            e.Cancel = true;
            if (closing)
            {
                return;
            }
            closing = true;
            window.IsHitTestVisible = false;
            window.AddHandler(
                InputElement.KeyDownEvent,
                (_, keyArgs) => keyArgs.Handled = true,
                RoutingStrategies.Tunnel);
            window.Transitions = CreateTransitions(
                TimeSpan.FromMilliseconds(130),
                new SplineEasing(0.3, 0, 0.8, 0.15));
            window.Opacity = 0;
            window.RenderTransform = TransformOperations.Parse("scale(0.99)");

            var timer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(130)
            };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                allowClose = true;
                window.Close();
            };
            timer.Start();
        };
    }

    private static Transitions CreateTransitions(TimeSpan duration, Easing easing)
    {
        return new Transitions
        {
            new DoubleTransition
            {
                Property = Visual.OpacityProperty,
                Duration = duration,
                Easing = easing
            },
            new TransformOperationsTransition
            {
                Property = Visual.RenderTransformProperty,
                Duration = duration,
                Easing = easing
            }
        };
    }
}
