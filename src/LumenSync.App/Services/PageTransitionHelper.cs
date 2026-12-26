using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI.ViewManagement;

namespace LumenSync.App.Services;

/// <summary>
/// App-wide Windows 11 Fluent navigation transitions and subtle slide/fade animations.
/// Automatically respects Windows' system "Animation effects" accessibility setting.
/// </summary>
public static class PageTransitionHelper
{
    private static readonly UISettings _uiSettings = new();

    public static bool AnimationsEnabled => _uiSettings.AnimationsEnabled;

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

    /// <summary>Plays a smooth cubic ease-out slide + fade entrance animation on any UI element.</summary>
    public static void AnimateSlideFadeIn(UIElement element, double fromX = 0, double fromY = 14, int durationMs = 210)
    {
        if (!AnimationsEnabled)
        {
            element.Opacity = 1;
            if (element.RenderTransform is TranslateTransform existing)
            {
                existing.X = 0;
                existing.Y = 0;
            }
            return;
        }

        if (element.RenderTransform is not TranslateTransform translate)
        {
            translate = new TranslateTransform();
            element.RenderTransform = translate;
        }

        translate.X = fromX;
        translate.Y = fromY;
        element.Opacity = 0;

        var duration = new Duration(TimeSpan.FromMilliseconds(durationMs));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var sb = new Storyboard();

        var fade = new DoubleAnimation
        {
            From = 0,
            To = 1,
            Duration = duration,
            EasingFunction = ease
        };
        Storyboard.SetTarget(fade, element);
        Storyboard.SetTargetProperty(fade, "Opacity");
        sb.Children.Add(fade);

        if (Math.Abs(fromX) > 0.1)
        {
            var slideX = new DoubleAnimation
            {
                From = fromX,
                To = 0,
                Duration = duration,
                EasingFunction = ease
            };
            Storyboard.SetTarget(slideX, translate);
            Storyboard.SetTargetProperty(slideX, "X");
            sb.Children.Add(slideX);
        }

        if (Math.Abs(fromY) > 0.1)
        {
            var slideY = new DoubleAnimation
            {
                From = fromY,
                To = 0,
                Duration = duration,
                EasingFunction = ease
            };
            Storyboard.SetTarget(slideY, translate);
            Storyboard.SetTargetProperty(slideY, "Y");
            sb.Children.Add(slideY);
        }

        sb.Begin();
    }
}
