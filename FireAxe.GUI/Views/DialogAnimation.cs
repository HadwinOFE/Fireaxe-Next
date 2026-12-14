using System;
using System.Linq;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Transformation;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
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
        "motion_button_100",
        "motion_opacity_150"
    };

    private static Func<bool> _isEnabled = () => true;
    private static bool _registered;
    private static IStyle? _popupAnimationsStyle;
    private static int _popupAnimationsIndex = 1;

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
    /// Applies the setting to the shared color-transition resources and
    /// popup animations. DynamicResource subscribers pick the resource
    /// swap up immediately; removing the override restores the merged
    /// dictionary defaults.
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

        if (_popupAnimationsStyle is null)
        {
            for (var i = 0; i < application.Styles.Count; i++)
            {
                if (application.Styles[i].GetType().Name == "SemiPopupAnimations")
                {
                    _popupAnimationsStyle = application.Styles[i];
                    _popupAnimationsIndex = i;
                    break;
                }
            }
        }

        if (_popupAnimationsStyle is not null)
        {
            if (!enabled)
            {
                application.Styles.Remove(_popupAnimationsStyle);
            }
            else if (!application.Styles.Contains(_popupAnimationsStyle))
            {
                application.Styles.Insert(Math.Min(_popupAnimationsIndex, application.Styles.Count), _popupAnimationsStyle);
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
        var enterDuration = TimeSpan.FromMilliseconds(190);
        var enterEasing = new SplineEasing(0.215, 0.61, 0.355, 1);
        var scaleTarget = ResolveScaleTarget(window);

        window.Opacity = 0;
        scaleTarget.RenderTransform = TransformOperations.Parse("scale(0.98)");
        if (ReferenceEquals(scaleTarget, window))
        {
            window.Transitions = CreateTransitions(enterDuration, enterEasing);
        }
        else
        {
            window.Transitions = CreateOpacityTransitions(enterDuration, enterEasing);
            scaleTarget.Transitions = CreateScaleTransitions(enterDuration, enterEasing);
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (!closing)
            {
                window.Opacity = 1;
                scaleTarget.RenderTransform = TransformOperations.Parse("scale(1)");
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

            var exitDuration = TimeSpan.FromMilliseconds(130);
            var exitEasing = new SplineEasing(0.3, 0, 0.8, 0.15);
            if (ReferenceEquals(scaleTarget, window))
            {
                window.Transitions = CreateTransitions(exitDuration, exitEasing);
            }
            else
            {
                window.Transitions = CreateOpacityTransitions(exitDuration, exitEasing);
                scaleTarget.Transitions = CreateScaleTransitions(exitDuration, exitEasing);
            }
            window.Opacity = 0;
            scaleTarget.RenderTransform = TransformOperations.Parse("scale(0.99)");

            var timer = new DispatcherTimer
            {
                Interval = exitDuration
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

    private static Visual ResolveScaleTarget(Window window)
    {
        return (window.GetVisualDescendants().OfType<VisualLayerManager>().FirstOrDefault()?.Child as Visual)
            ?? window;
    }

    private static Transitions CreateOpacityTransitions(TimeSpan duration, Easing easing)
    {
        return new Transitions
        {
            new DoubleTransition
            {
                Property = Visual.OpacityProperty,
                Duration = duration,
                Easing = easing
            }
        };
    }

    private static Transitions CreateScaleTransitions(TimeSpan duration, Easing easing)
    {
        return new Transitions
        {
            new TransformOperationsTransition
            {
                Property = Visual.RenderTransformProperty,
                Duration = duration,
                Easing = easing
            }
        };
    }

    internal static Transitions CreateTransitions(TimeSpan duration, Easing easing)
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
