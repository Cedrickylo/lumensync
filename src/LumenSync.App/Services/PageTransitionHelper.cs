using System.Numerics;
using LumenSync.Hardware.System;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI.ViewManagement;

namespace LumenSync.App.Services;

/// <summary>
/// App-wide Windows 11 Fluent transitions and GPU-composited native window open/close animations.
/// Uses Microsoft.UI.Composition (runs on the native Windows DWM compositor thread at near-zero CPU)
/// and automatically disables all motion when Windows' "Animation effects" setting is turned off
/// or when Windows Energy Saver is active.
/// </summary>
public static class PageTransitionHelper
{
    private static readonly UISettings _uiSettings = new();

    public static bool AnimationsEnabled => _uiSettings.AnimationsEnabled && !PowerEfficiencyManager.IsEnergySaverActive();

    public static bool TransparencyEnabled => _uiSettings.AdvancedEffectsEnabled && !PowerEfficiencyManager.IsEnergySaverActive();

    /// <summary>Standard Fluent top-level page entrance transition (vertical subtle rise + fade).</summary>
    public static NavigationTransitionInfo GetEntranceTransition()
        => AnimationsEnabled ? new EntranceNavigationTransitionInfo() : new SuppressNavigationTransitionInfo();

    /// <summary>Windows 11 Settings drill-in transition when navigating deeper into a subpage.</summary>
    public static NavigationTransitionInfo GetDrillInTransition()
        => AnimationsEnabled
            ? new SlideNavigationTransitionInfo { Effect = SlideNavigationTransitionEffect.FromRight }
            : new SuppressNavigationTransitionInfo();

    /// <summary>Windows 11 Settings reverse slide transition when navigating back from a subpage.</summary>
    public static NavigationTransitionInfo GetBackTransition()
        => AnimationsEnabled
            ? new SlideNavigationTransitionInfo { Effect = SlideNavigationTransitionEffect.FromLeft }
            : new SuppressNavigationTransitionInfo();

    public static void ResetVisualState(UIElement element)
    {
        try
        {
            ElementCompositionPreview.SetIsTranslationEnabled(element, true);
            var visual = ElementCompositionPreview.GetElementVisual(element);
            visual.StopAnimation("Opacity");
            visual.StopAnimation("Translation");
            visual.Opacity = 1f;
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
        }
        catch
        {
            element.Opacity = 1.0;
        }
    }

    /// <summary>Plays a GPU-composited Windows 11 Fluent deceleration slide + fade entrance animation.</summary>
    public static void AnimateSlideFadeIn(UIElement element, double fromX = 0, double fromY = 14, int durationMs = 180)
    {
        if (!AnimationsEnabled)
        {
            ResetVisualState(element);
            return;
        }

        try
        {
            ElementCompositionPreview.SetIsTranslationEnabled(element, true);
            var visual = ElementCompositionPreview.GetElementVisual(element);
            var compositor = visual.Compositor;

            var dur = TimeSpan.FromMilliseconds(Math.Clamp(durationMs, 60, 400));
            // Native Windows 11 Fluent decelerate-out cubic bezier (0.1, 0.9, 0.2, 1.0)
            var easeOut = compositor.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1.0f));

            var fade = compositor.CreateScalarKeyFrameAnimation();
            fade.Duration = dur;
            fade.InsertKeyFrame(0f, 0f);
            fade.InsertKeyFrame(1f, 1f, easeOut);
            visual.StartAnimation("Opacity", fade);

            if (Math.Abs(fromX) > 0.1 || Math.Abs(fromY) > 0.1)
            {
                var slide = compositor.CreateVector3KeyFrameAnimation();
                slide.Duration = dur;
                slide.InsertKeyFrame(0f, new Vector3((float)fromX, (float)fromY, 0f));
                slide.InsertKeyFrame(1f, Vector3.Zero, easeOut);
                visual.StartAnimation("Translation", slide);
            }
            else
            {
                visual.Properties.InsertVector3("Translation", Vector3.Zero);
            }
        }
        catch
        {
            ResetVisualState(element);
        }
    }

    /// <summary>
    /// Native Windows 11 GPU-composited window opening animation (synced with DWM window transitions).
    /// Instantly shows at full opacity with zero cost when Windows animations are disabled.
    /// </summary>
    public static void AnimateWindowOpen(UIElement root, bool isFlyout)
    {
        if (isFlyout)
        {
            AnimateSlideFadeIn(root, fromX: 0, fromY: 14, durationMs: 155);
        }
        else
        {
            AnimateSlideFadeIn(root, fromX: 0, fromY: 8, durationMs: 165);
        }
    }

    /// <summary>
    /// Native Windows 11 GPU-composited window closing animation using CompositionScopedBatch.
    /// Invokes <paramref name="onCompleted"/> immediately with 0ms delay when Windows animations are disabled.
    /// </summary>
    public static void AnimateWindowClose(UIElement root, bool isFlyout, Action onCompleted)
    {
        if (!AnimationsEnabled)
        {
            onCompleted();
            return;
        }

        try
        {
            ElementCompositionPreview.SetIsTranslationEnabled(root, true);
            var visual = ElementCompositionPreview.GetElementVisual(root);
            var compositor = visual.Compositor;

            var dur = TimeSpan.FromMilliseconds(isFlyout ? 105 : 110);
            // Native Windows 11 Fluent accelerate-out curve (0.7, 0.0, 1.0, 0.5)
            var easeIn = compositor.CreateCubicBezierEasingFunction(new Vector2(0.7f, 0.0f), new Vector2(1.0f, 0.5f));

            var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
            bool fired = false;
            batch.Completed += (_, _) =>
            {
                if (fired) return;
                fired = true;
                onCompleted();
            };

            var fade = compositor.CreateScalarKeyFrameAnimation();
            fade.Duration = dur;
            fade.InsertKeyFrame(1f, 0f, easeIn);
            visual.StartAnimation("Opacity", fade);

            var slide = compositor.CreateVector3KeyFrameAnimation();
            slide.Duration = dur;
            slide.InsertKeyFrame(1f, new Vector3(0f, isFlyout ? 12f : 8f, 0f), easeIn);
            visual.StartAnimation("Translation", slide);

            batch.End();
        }
        catch
        {
            onCompleted();
        }
    }
}
