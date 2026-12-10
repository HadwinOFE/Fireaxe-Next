using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Rendering.Composition;
using Avalonia.Rendering.Composition.Animations;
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
///   fade; with the setting off the control is simply left at full
///   opacity, and turning the setting off mid-fade cancels the run and
///   restores opacity. Small controls fade on the UI thread via
///   <see cref="Animation.RunAsync"/>, but property-panel fades run as
///   composition animations on the render thread: the panel is a tall,
///   text- and image-heavy subtree whose content is rebuilt on every
///   reselection, so a UI-thread opacity animation loses its first
///   frames to that rebuild/layout and repaints the subtree per tick,
///   which reads as stutter. A composition opacity animation only
///   blends the already-rendered layer and keeps its frame cadence
///   while the UI thread is busy.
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
    /// <summary>One in-flight fade; Visual is set for composition fades.</summary>
    private sealed class ActiveFade
    {
        public required CancellationTokenSource Cts { get; init; }
        public CompositionVisual? Visual { get; init; }
    }

    private static readonly Dictionary<Control, ActiveFade> ActiveFades = new();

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
        foreach (var control in ActiveFades.Keys.ToArray())
        {
            if (GetIsPropertyPanelFade(control))
            {
                CancelFade(control);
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
            foreach (var control in ActiveFades.Keys.ToArray())
            {
                CancelFade(control);
            }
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

    /// <summary>
    /// Stops the control's in-flight fade (if any) and restores full
    /// opacity. Composition fades also need StopAnimation: their
    /// animated value lives on the render thread, so resetting
    /// Control.Opacity alone would leave the layer at whatever opacity
    /// the animation had reached.
    /// </summary>
    private static void CancelFade(Control control)
    {
        if (!ActiveFades.TryGetValue(control, out var fade))
        {
            return;
        }
        ActiveFades.Remove(control);
        fade.Cts.Cancel();
        if (fade.Visual is { } visual)
        {
            try
            {
                visual.StopAnimation("Opacity");
                visual.Opacity = 1f;
            }
            catch (Exception)
            {
                // Visual already detached/disposed; nothing to restore.
            }
        }
        control.Opacity = 1;
    }

    private static void FadeIn(Control control)
    {
        // Cancel any fade already running on this control so rapid
        // re-triggers (e.g. keyboard reselection) restart cleanly.
        CancelFade(control);

        var isPropertyPanelFade = GetIsPropertyPanelFade(control);
        if (!(isPropertyPanelFade ? IsPropertyPanelEnabled : IsEnabled))
        {
            control.Opacity = 1;
            return;
        }

        // Property panel: render-thread composition fade (see class
        // remarks). Falls back to the UI-thread fade below when the
        // control has no composition visual yet (not attached).
        if (isPropertyPanelFade && TryStartCompositionFade(control))
        {
            return;
        }

        var cts = new CancellationTokenSource();
        ActiveFades[control] = new ActiveFade { Cts = cts };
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

    /// <summary>
    /// Starts the fade as a composition (render-thread) opacity
    /// animation. The control's base opacity stays 1 and the animation
    /// overrides it from 0, so the first rendered frame of the new
    /// content is already transparent without a synchronous
    /// Opacity = 0, and completion (or StopAnimation, via
    /// SetToFinalValue) lands back on full opacity. Returns false when
    /// no composition visual is available, leaving the caller to run
    /// the UI-thread fade instead.
    /// </summary>
    private static bool TryStartCompositionFade(Control control)
    {
        CompositionVisual? visual;
        try
        {
            visual = ElementComposition.GetElementVisual(control);
        }
        catch (Exception)
        {
            return false;
        }
        if (visual is null)
        {
            return false;
        }

        try
        {
            var duration = TimeSpan.FromMilliseconds(GetFadeDuration(control));
            var animation = visual.Compositor.CreateScalarKeyFrameAnimation();
            animation.Duration = duration;
            animation.StopBehavior = AnimationStopBehavior.SetToFinalValue;
            animation.InsertKeyFrame(0f, 0f);
            animation.InsertKeyFrame(1f, 1f, new SineEaseOut());

            // Register before starting so a failure mid-start cannot
            // leave a running composition animation that the UI-thread
            // fallback would then fight over the same opacity.
            var cts = new CancellationTokenSource();
            ActiveFades[control] = new ActiveFade { Cts = cts, Visual = visual };
            control.Opacity = 1;
            visual.StartAnimation("Opacity", animation);
            _ = CleanupCompositionFadeAsync(control, cts, duration);
            return true;
        }
        catch (Exception)
        {
            // A fade must never take the app down; UI-thread fallback.
            CancelFade(control);
            return false;
        }
    }

    /// <summary>
    /// Composition animations have no completion callback, so drop the
    /// bookkeeping entry once the duration has elapsed. Opacity needs
    /// no restore here: the base value stayed 1 and the animation's
    /// final keyframe is 1.
    /// </summary>
    private static async System.Threading.Tasks.Task CleanupCompositionFadeAsync(
        Control control, CancellationTokenSource cts, TimeSpan duration)
    {
        try
        {
            await System.Threading.Tasks.Task.Delay(duration, cts.Token);
        }
        catch (OperationCanceledException)
        {
            // Superseded or cancelled; CancelFade already cleaned up.
        }
        finally
        {
            if (ActiveFades.TryGetValue(control, out var current) && current.Cts == cts)
            {
                ActiveFades.Remove(control);
            }
            cts.Dispose();
        }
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
            if (ActiveFades.TryGetValue(control, out var current) && current.Cts == cts)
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
