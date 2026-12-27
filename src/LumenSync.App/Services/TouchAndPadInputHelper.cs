using System.Numerics;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;

namespace LumenSync.App.Services;

/// <summary>
/// Precision Touchpad and Touchscreen ergonomics for WinUI 3 controls:
/// - Smooth sub-detent Precision Touchpad 2-finger scrolling on Sliders (brightness, etc.)
/// - Precision Touchpad horizontal swipe &amp; mouse XButton1 back navigation
/// - Touchscreen swipe-down to dismiss Quick Controls flyout with GPU live-drag feedback
/// </summary>
public static class TouchAndPadInputHelper
{
    /// <summary>
    /// Enables smooth 2-finger Precision Touchpad and mouse-wheel adjustment directly over a Slider,
    /// accumulating fine sub-detent touchpad deltas cleanly without scrolling parent containers.
    /// </summary>
    public static void AttachSmoothWheelSlider(Slider slider, double stepPerDetent = 5.0)
    {
        double wheelAccum = 0.0;

        slider.PointerWheelChanged += (sender, e) =>
        {
            if (sender is not Slider s || !s.IsEnabled) return;
            var pt = e.GetCurrentPoint(s);
            int delta = pt.Properties.MouseWheelDelta;
            if (delta == 0) return;

            // Invert horizontal wheel so swiping right increases slider value naturally
            if (pt.Properties.IsHorizontalMouseWheel)
            {
                delta = -delta;
            }

            wheelAccum += (delta / 120.0) * stepPerDetent;
            double unit = s.StepFrequency > 0 ? s.StepFrequency : 1.0;
            if (Math.Abs(wheelAccum) >= unit)
            {
                double steps = Math.Truncate(wheelAccum / unit);
                double change = steps * unit;
                wheelAccum -= change;
                double next = Math.Clamp(s.Value + change, s.Minimum, s.Maximum);
                if (Math.Abs(next - s.Value) > 1e-6)
                {
                    s.Value = next;
                }
            }
            e.Handled = true;
        };
    }

    /// <summary>
    /// Enables Precision Touchpad 2-finger swipe-left/right back navigation and mouse XButton1 back button
    /// on a window root container when a subpage is active.
    /// </summary>
    public static void AttachBackNavigationGestures(UIElement root, Func<bool> canGoBack, Action goBack)
    {
        double hWheelAccum = 0.0;
        long lastWheelMs = 0;

        root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (!canGoBack()) return;
            var pt = e.GetCurrentPoint(root);
            if (pt.Properties.IsXButton1Pressed)
            {
                goBack();
                e.Handled = true;
            }
        }), handledEventsToo: true);

        root.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, e) =>
        {
            if (!canGoBack()) return;
            var pt = e.GetCurrentPoint(root);
            if (!pt.Properties.IsHorizontalMouseWheel) return;

            long now = Environment.TickCount64;
            if (now - lastWheelMs > 320) hWheelAccum = 0.0;
            lastWheelMs = now;

            // Precision Touchpad 2-finger swipe right (navigate back) produces negative horizontal wheel delta on Windows
            hWheelAccum += pt.Properties.MouseWheelDelta;
            if (hWheelAccum <= -240.0)
            {
                hWheelAccum = 0.0;
                goBack();
                e.Handled = true;
            }
        }), handledEventsToo: false);
    }

    /// <summary>
    /// Attaches native touchscreen swipe-down dismissal to a flyout grab/header area with GPU-composited
    /// live translation tracking and spring-back when released short of the threshold.
    /// </summary>
    public static void AttachTouchSwipeDownDismiss(UIElement dragSurface, UIElement visualTarget, Action dismissAction)
    {
        dragSurface.ManipulationMode = ManipulationModes.TranslateY | ManipulationModes.TranslateInertia;
        float currentOffsetY = 0f;
        bool isTouchDrag = false;

        dragSurface.ManipulationStarted += (_, e) =>
        {
            isTouchDrag = e.PointerDeviceType == PointerDeviceType.Touch;
            currentOffsetY = 0f;
            if (isTouchDrag)
            {
                ElementCompositionPreview.SetIsTranslationEnabled(visualTarget, true);
            }
        };

        dragSurface.ManipulationDelta += (_, e) =>
        {
            if (!isTouchDrag) return;
            currentOffsetY = Math.Max(0f, currentOffsetY + (float)e.Delta.Translation.Y);
            if (currentOffsetY > 0f)
            {
                var visual = ElementCompositionPreview.GetElementVisual(visualTarget);
                visual.Properties.InsertVector3("Translation", new Vector3(0f, Math.Min(currentOffsetY, 96f), 0f));
                visual.Opacity = Math.Clamp(1f - (currentOffsetY / 180f), 0.45f, 1f);
            }
        };

        dragSurface.ManipulationCompleted += (_, e) =>
        {
            if (!isTouchDrag) return;
            isTouchDrag = false;
            bool fastFlickDown = e.Velocities.Linear.Y > 0.35;
            if (currentOffsetY >= 42f || (fastFlickDown && currentOffsetY >= 16f))
            {
                dismissAction();
            }
            else
            {
                // Snap/glide cleanly back to resting position
                if (PageTransitionHelper.AnimationsEnabled && currentOffsetY > 1f)
                {
                    PageTransitionHelper.AnimateSlideFadeIn(visualTarget, fromX: 0, fromY: currentOffsetY, durationMs: 140);
                }
                else
                {
                    PageTransitionHelper.ResetVisualState(visualTarget);
                }
            }
            currentOffsetY = 0f;
        };
    }
}
