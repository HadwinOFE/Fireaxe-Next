using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Styling;

namespace FireAxe.Views;

/// <summary>
/// Runtime side of the interface-animation setting for animation batch 2
/// (busy indicator + fade-ins), complementing <see cref="DialogAnimation"/>
/// which swaps the shared color-transition resources. KeyFrame animations
/// and finite fade runs are not stopped by that resource swap, so they are
/// gated explicitly here:
///
/// - <see cref="BusyIndicator"/> registers itself and only carries its
///   "motion-on" class (which carries the infinite breathing animation)
///   while it is visible and the setting is on.
/// - FadeOnShow / FadeTrigger attached properties run a finite opacity
///   fade via <see cref="Animation.RunAsync"/>; with the setting off the
///   control is simply left at full opacity, and turning the setting off
///   mid-fade cancels the run and restores opacity.
/// </summary>
public static class Motion
{
    /// <summary>Implemented by controls with a continuous animation.</summary>
    public interface IMotionAware
    {
        void OnMotionSettingChanged(bool enabled);
    }

    private static Func<bool> _isEnabled = () => true;
    private static Func<bool> _isPropertyPanelEnabled = () => true;
    private static readonly List<WeakReference<IMotionAware>> MotionAwareControls = new();
    private static readonly Dictionary<Control, CancellationTokenSource> ActiveFades = new();

    public static bool IsEnabled => _isEnabled();

    /// <summary>Panel fade runs only when master and sub-toggle are on.</summary>
    public static bool IsPropertyPanelEnabled => IsEnabled && _isPropertyPanelEnabled();

    public static void Register(Func<bool> isEnabled, Func<bool> isPropertyPanelEnabled)
    {
        _isEnabled = isEnabled;
        _isPropertyPanelEnabled = isPropertyPanelEnabled;
    }

    /// <summary>
    /// Sub-toggle flipped off: cancel only property-panel fades (not the
    /// busy indicator or other fades) and restore full opacity.
    /// </summary>
    public static void NotifyPropertyPanelSettingChanged(bool effectiveEnabled)
    {
        if (effectiveEnabled)
        {
            return;
        }
        foreach (var (control, cts) in ActiveFades.ToArray())
        {
            if (GetIsPropertyPanelFade(control))
            {
                cts.Cancel();
                control.Opacity = 1;
                ActiveFades.Remove(control);
            }
        }
    }

    /// <summary>
    /// Called when the setting flips: continuous animations re-evaluate
    /// their gating class and any in-flight fade is cancelled back to
    /// full opacity.
    /// </summary>
    public static void NotifySettingChanged(bool enabled)
    {
        for (var i = MotionAwareControls.Count - 1; i >= 0; i--)
        {
            if (MotionAwareControls[i].TryGetTarget(out var control))
            {
                control.OnMotionSettingChanged(enabled);
            }
            else
            {
                MotionAwareControls.RemoveAt(i);
            }
        }

        if (!enabled)
        {
            foreach (var (control, cts) in ActiveFades)
            {
                cts.Cancel();
                control.Opacity = 1;
            }
            ActiveFades.Clear();
        }
    }

    public static void TrackMotionAware(IMotionAware control)
    {
        MotionAwareControls.Add(new WeakReference<IMotionAware>(control));
    }

    // ---- Fade attached properties ----

    /// <summary>Fade in (opacity 0 -&gt; 1) whenever IsVisible turns true.</summary>
    public static readonly AttachedProperty<bool> FadeOnShowProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("FadeOnShow", typeof(Motion));

    /// <summary>
    /// Fade in whenever the bound value changes while the control is
    /// visible (e.g. the property panel's selected node). The initial
    /// value does not fade.
    /// </summary>
    public static readonly AttachedProperty<object?> FadeTriggerProperty =
        AvaloniaProperty.RegisterAttached<Control, object?>("FadeTrigger", typeof(Motion));

    /// <summary>Fade duration in milliseconds (default 100).</summary>
    public static readonly AttachedProperty<double> FadeDurationProperty =
        AvaloniaProperty.RegisterAttached<Control, double>("FadeDuration", typeof(Motion), 100d);

    public static bool GetFadeOnShow(Control control) => control.GetValue(FadeOnShowProperty);
    public static void SetFadeOnShow(Control control, bool value) => control.SetValue(FadeOnShowProperty, value);

    public static object? GetFadeTrigger(Control control) => control.GetValue(FadeTriggerProperty);
    public static void SetFadeTrigger(Control control, object? value) => control.SetValue(FadeTriggerProperty, value);

    /// <summary>Marks a fade as property-panel content (sub-toggle gated).</summary>
    public static readonly AttachedProperty<bool> IsPropertyPanelFadeProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("IsPropertyPanelFade", typeof(Motion));

    public static bool GetIsPropertyPanelFade(Control control) => control.GetValue(IsPropertyPanelFadeProperty);
    public static void SetIsPropertyPanelFade(Control control, bool value) => control.SetValue(IsPropertyPanelFadeProperty, value);

    public static double GetFadeDuration(Control control) => control.GetValue(FadeDurationProperty);
    public static void SetFadeDuration(Control control, double value) => control.SetValue(FadeDurationProperty, value);

    static Motion()
    {
        FadeOnShowProperty.Changed.AddClassHandler<Control>((control, e) =>
        {
            if (e.NewValue is true)
            {
                control.PropertyChanged += OnFadeOnShowPropertyChanged;
            }
            else
            {
                control.PropertyChanged -= OnFadeOnShowPropertyChanged;
            }
        });

        FadeTriggerProperty.Changed.AddClassHandler<Control>((control, e) =>
        {
            if (e.OldValue is null && e.NewValue is null)
            {
                return;
            }
            if (control.IsVisible)
            {
                FadeIn(control);
            }
        });
    }

    private static void OnFadeOnShowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (sender is Control control &&
            e.Property == Visual.IsVisibleProperty &&
            e.NewValue is true)
        {
            FadeIn(control);
        }
    }

    private static void FadeIn(Control control)
    {
        // Cancel any fade already running on this control so rapid
        // re-triggers (e.g. keyboard reselection) restart cleanly.
        if (ActiveFades.TryGetValue(control, out var previous))
        {
            previous.Cancel();
            ActiveFades.Remove(control);
        }

        if (!(GetIsPropertyPanelFade(control) ? IsPropertyPanelEnabled : IsEnabled))
        {
            control.Opacity = 1;
            return;
        }

        var cts = new CancellationTokenSource();
        ActiveFades[control] = cts;
        // Set synchronously so new content's first frame is invisible;
        // RunAsync only applies its first keyframe on the next clock tick.
        control.Opacity = 0;

        var animation = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(GetFadeDuration(control)),
            FillMode = FillMode.None,
            Easing = new SineEaseOut(),
            Children =
            {
                new KeyFrame
                {
                    Cue = new Cue(0d),
                    Setters = { new Setter(Visual.OpacityProperty, 0d) }
                },
                new KeyFrame
                {
                    Cue = new Cue(1d),
                    Setters = { new Setter(Visual.OpacityProperty, 1d) }
                }
            }
        };

        _ = RunFadeAsync(control, animation, cts);
    }

    private static async System.Threading.Tasks.Task RunFadeAsync(
        Control control, Animation animation, CancellationTokenSource cts)
    {
        try
        {
            await animation.RunAsync(control, cts.Token);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer fade or the setting was turned off;
            // FillMode.None leaves the base opacity in place.
        }
        catch (Exception)
        {
            // A fade must never take the app down (e.g. triggered before
            // the control is attached to the visual tree).
            control.Opacity = 1;
        }
        finally
        {
            if (ActiveFades.TryGetValue(control, out var current) && current == cts)
            {
                ActiveFades.Remove(control);
                // FillMode.None reverts to the base value (0, set above);
                // restore unless a newer fade has taken over.
                control.Opacity = 1;
            }
            cts.Dispose();
        }
    }
}

/// <summary>
/// Quantizes easing progress into discrete steps so a continuous
/// animation only invalidates rendering a few times per second instead
/// of every frame (old-machine friendly breathing dot: 12 steps over
/// 0.9s is roughly 13 redraws/s for an 8px ellipse).
/// </summary>
public sealed class SteppedEasing : Easing
{
    public int Steps { get; set; } = 12;

    public override double Ease(double progress)
    {
        if (progress >= 1d)
        {
            return 1d;
        }
        if (progress <= 0d)
        {
            return 0d;
        }
        var steps = Math.Max(1, Steps);
        return Math.Floor(progress * steps) / steps;
    }
}
