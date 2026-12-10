using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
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

    private sealed class VisibilityStamp
    {
        public long LastHiddenTick;
        public long LastTriggerTick;
    }

    private const long RapidReShowThresholdMs = 80;
    private const long RapidTriggerThresholdMs = 90;
    private static readonly ConditionalWeakTable<Control, VisibilityStamp> VisibilityStamps = new();
    private static readonly Easing SmoothSettleEasing = new SplineEasing(0.16, 1, 0.3, 1);

    private static Func<bool> _isEnabled = () => true;
    private static Func<bool> _isPropertyPanelEnabled = () => true;
    private static readonly List<WeakReference<IMotionAware>> MotionAwareControls = new();
    /// <summary>One in-flight fade; Visual is set for composition fades.</summary>
    private sealed class ActiveFade
    {
        public required CancellationTokenSource Cts { get; init; }
        public CompositionVisual? Visual { get; init; }
        public bool HasOffsetAnimation { get; init; }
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

    /// <summary>
    /// Starting opacity when FadeTrigger re-triggers on an already visible
    /// control (default 0). Using e.g. 0.5 prevents blank flashing during rapid
    /// keyboard navigation while FadeOnShow still fades from 0 on first reveal.
    /// </summary>
    public static readonly AttachedProperty<double> RetriggerStartOpacityProperty =
        AvaloniaProperty.RegisterAttached<Control, double>("RetriggerStartOpacity", typeof(Motion), 0d);

    /// <summary>
    /// Optional Y-axis micro-slide distance in pixels for composition
    /// fades (default 0). Note: the host control itself should not carry a
    /// non-zero Margin so its composition Offset rests cleanly at (0, 0, 0).
    /// </summary>
    public static readonly AttachedProperty<double> SlideOffsetYProperty =
        AvaloniaProperty.RegisterAttached<Control, double>("SlideOffsetY", typeof(Motion), 0d);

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

    public static double GetRetriggerStartOpacity(Control control) => control.GetValue(RetriggerStartOpacityProperty);
    public static void SetRetriggerStartOpacity(Control control, double value) => control.SetValue(RetriggerStartOpacityProperty, value);

    public static double GetSlideOffsetY(Control control) => control.GetValue(SlideOffsetYProperty);
    public static void SetSlideOffsetY(Control control, double value) => control.SetValue(SlideOffsetYProperty, value);

    /// <summary>
    /// Runs a clean composition fade-in (0 -&gt; 1, no slide) for async
    /// property-panel sub-elements such as the preview image/icon once loaded.
    /// </summary>
    public static void RunPropertyPanelElementFade(Control control, double durationMs = 170d)
    {
        CancelFade(control);
        if (!IsPropertyPanelEnabled)
        {
            control.Opacity = 1;
            return;
        }
        if (TryStartCompositionFade(control, 0d, 0d, durationMs))
        {
            return;
        }
        control.Opacity = 1;
    }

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
            if (e.OldValue is null || e.NewValue is null || Equals(e.OldValue, e.NewValue))
            {
                return;
            }
            if (control.IsVisible)
            {
                FadeIn(control, GetRetriggerStartOpacity(control));
            }
        });
    }

    private static void OnFadeOnShowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (sender is not Control control || e.Property != Visual.IsVisibleProperty)
        {
            return;
        }
        if (e.NewValue is false)
        {
            VisibilityStamps.GetOrCreateValue(control).LastHiddenTick = Environment.TickCount64;
        }
        else if (e.NewValue is true)
        {
            var startOpacity = 0d;
            if (VisibilityStamps.TryGetValue(control, out var stamp) &&
                Environment.TickCount64 - stamp.LastHiddenTick <= RapidReShowThresholdMs)
            {
                // Selection replacement (Remove old + Add new) pulsed IsVisible
                // true -> false -> true within the same tick; use the retrigger
                // start opacity instead of flashing from 0.
                startOpacity = GetRetriggerStartOpacity(control);
            }
            FadeIn(control, startOpacity);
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
                if (fade.HasOffsetAnimation)
                {
                    visual.StopAnimation("Offset");
                    visual.Offset = default;
                }
            }
            catch (Exception)
            {
                // Visual already detached/disposed; nothing to restore.
            }
        }
        control.Opacity = 1;
    }

    private static void FadeIn(Control control, double startOpacity = 0d)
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

        startOpacity = Math.Clamp(startOpacity, 0d, 1d);
        var stamp = VisibilityStamps.GetOrCreateValue(control);
        var now = Environment.TickCount64;
        var isRapidBurst = now - stamp.LastTriggerTick < RapidTriggerThresholdMs;
        stamp.LastTriggerTick = now;

        var configuredDuration = Math.Max(1d, GetFadeDuration(control));
        var effectiveDurationMs = isRapidBurst ? Math.Min(configuredDuration, 110d) : configuredDuration;
        var effectiveStartOpacity = isRapidBurst ? Math.Max(startOpacity, 0.65d) : startOpacity;
        var effectiveSlideOffsetY = isRapidBurst ? 0d : Math.Max(0d, GetSlideOffsetY(control));

        // Property panel: render-thread composition fade + micro-slide (see class
        // remarks). Falls back to the UI-thread fade below when the
        // control has no composition visual yet (not attached).
        if (isPropertyPanelFade && TryStartCompositionFade(
                control, effectiveStartOpacity, effectiveSlideOffsetY, effectiveDurationMs))
        {
            return;
        }

        var cts = new CancellationTokenSource();
        ActiveFades[control] = new ActiveFade { Cts = cts };
        // Set synchronously so new content's first frame starts at startOpacity;
        // RunAsync only applies its first keyframe on the next clock tick.
        control.Opacity = effectiveStartOpacity;

        var animation = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(effectiveDurationMs),
            FillMode = FillMode.None,
            Easing = SmoothSettleEasing,
            Children =
            {
                new KeyFrame
                {
                    Cue = new Cue(0d),
                    Setters = { new Setter(Visual.OpacityProperty, effectiveStartOpacity) }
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
    /// Starts the fade as a composition (render-thread) opacity + optional
    /// Y-offset animation. The control's base opacity stays 1 and the animation
    /// overrides it from startOpacity, so the first rendered frame of the
    /// new content starts smoothly without a synchronous Opacity drop, and
    /// completion (or StopAnimation, via SetToFinalValue) lands back on
    /// full opacity. Returns false when no composition visual is available,
    /// leaving the caller to run the UI-thread fade instead.
    /// </summary>
    private static bool TryStartCompositionFade(
        Control control, double startOpacity, double slideOffsetY, double durationMs)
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
            var duration = TimeSpan.FromMilliseconds(durationMs);
            var opacityAnimation = visual.Compositor.CreateScalarKeyFrameAnimation();
            opacityAnimation.Duration = duration;
            opacityAnimation.StopBehavior = AnimationStopBehavior.SetToFinalValue;
            opacityAnimation.InsertKeyFrame(0f, (float)startOpacity);
            opacityAnimation.InsertKeyFrame(1f, 1f, SmoothSettleEasing);

            CompositionAnimation? offsetAnimation = null;
            if (slideOffsetY > 0d)
            {
                try
                {
                    var vector3D = visual.Compositor.CreateVector3DKeyFrameAnimation();
                    vector3D.Duration = duration;
                    vector3D.StopBehavior = AnimationStopBehavior.SetToFinalValue;
                    vector3D.InsertKeyFrame(0f, new Vector3D(0, slideOffsetY, 0));
                    vector3D.InsertKeyFrame(1f, default, SmoothSettleEasing);
                    offsetAnimation = vector3D;
                }
                catch (Exception)
                {
                    try
                    {
                        var vector3 = visual.Compositor.CreateVector3KeyFrameAnimation();
                        vector3.Duration = duration;
                        vector3.StopBehavior = AnimationStopBehavior.SetToFinalValue;
                        vector3.InsertKeyFrame(0f, new Vector3(0f, (float)slideOffsetY, 0f));
                        vector3.InsertKeyFrame(1f, Vector3.Zero, SmoothSettleEasing);
                        offsetAnimation = vector3;
                    }
                    catch (Exception)
                    {
                        offsetAnimation = null;
                    }
                }
            }

            // Register before starting so a failure mid-start cannot
            // leave a running composition animation that the UI-thread
            // fallback would then fight over the same opacity.
            var cts = new CancellationTokenSource();
            var activeFade = new ActiveFade
            {
                Cts = cts,
                Visual = visual,
                HasOffsetAnimation = offsetAnimation is not null,
            };
            ActiveFades[control] = activeFade;
            control.Opacity = 1;
            visual.StartAnimation("Opacity", opacityAnimation);
            if (offsetAnimation is not null)
            {
                try
                {
                    visual.StartAnimation("Offset", offsetAnimation);
                }
                catch (Exception)
                {
                    // Offset channel unavailable; Opacity animation keeps running.
                }
            }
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
                if (current.Visual is { } visual)
                {
                    try
                    {
                        visual.StopAnimation("Opacity");
                        visual.Opacity = 1f;
                        if (current.HasOffsetAnimation)
                        {
                            visual.StopAnimation("Offset");
                            visual.Offset = default;
                        }
                    }
                    catch (Exception)
                    {
                        // Visual already detached/disposed; nothing to restore.
                    }
                }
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
