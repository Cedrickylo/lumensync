using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace LumenSync.App.Services;

/// <summary>
/// Manages per-window, flicker-free Mica/Acrylic &lt;-&gt; Solid backdrop transitions using an
/// opaque Z-index 0 <see cref="Border"/> fallback layer.
/// </summary>
public sealed class BackdropTransitionController
{
    private const int FadeToSolidMs = 180;
    private const int DwmComposeDelayMs = 32;
    private const int FadeToBackdropMs = 200;

    private sealed class WindowBackdropState
    {
        public bool Initialized;
        public bool TargetTransparency;
        public int Version;
        public Storyboard? ActiveStoryboard;
        public DispatcherQueueTimer? AttachDelayTimer;
    }

    private readonly Dictionary<Window, WindowBackdropState> _states = new();

    public void Detach(Window window)
    {
        if (_states.TryGetValue(window, out var state))
        {
            CancelPending(state);
            state.Version++;
            _states.Remove(window);
        }
        window.SystemBackdrop = null;
    }

    public void Apply(
        Window window,
        Border fallbackLayer,
        bool useTransparency,
        bool isHighContrast,
        bool snapImmediately,
        Action? onBackdropDetached = null)
    {
        if (!_states.TryGetValue(window, out var state))
        {
            state = new WindowBackdropState();
            _states[window] = state;
        }

        // High Contrast mode: always instant, no animations, no custom fallback brush
        if (isHighContrast)
        {
            CancelPending(state);
            state.Version++;
            state.Initialized = true;
            state.TargetTransparency = false;
            fallbackLayer.Opacity = 0.0;
            fallbackLayer.ClearValue(Border.BackgroundProperty);
            if (window.SystemBackdrop is not null)
            {
                window.SystemBackdrop = null;
                onBackdropDetached?.Invoke();
            }
            return;
        }

        EnsureSolidFallbackBrush(fallbackLayer);

        // Startup or hidden/minimized state: snap immediately without animating
        if (!state.Initialized || snapImmediately)
        {
            CancelPending(state);
            state.Version++;
            state.Initialized = true;
            state.TargetTransparency = useTransparency;

            if (useTransparency)
            {
                EnsureMicaAttached(window);
                fallbackLayer.Opacity = 0.0;
            }
            else
            {
                fallbackLayer.Opacity = 1.0;
                if (window.SystemBackdrop is not null)
                {
                    window.SystemBackdrop = null;
                    onBackdropDetached?.Invoke();
                }
            }
            return;
        }

        // Deduplicate repeated OS events when already targeting this state
        if (state.TargetTransparency == useTransparency)
        {
            return;
        }

        CancelPending(state);
        int version = ++state.Version;
        state.TargetTransparency = useTransparency;

        if (!useTransparency)
        {
            // Energy Saver ON (Mica -> Solid):
            // Keep SystemBackdrop attached while smoothly crossfading fallback layer to opaque,
            // then detach SystemBackdrop on completion so DWM stops composing blur with zero pop.
            double fromOpacity = Math.Clamp(fallbackLayer.Opacity, 0.0, 1.0);
            if (fromOpacity >= 0.999)
            {
                fallbackLayer.Opacity = 1.0;
                if (window.SystemBackdrop is not null)
                {
                    window.SystemBackdrop = null;
                    onBackdropDetached?.Invoke();
                }
                return;
            }

            StartOpacityAnimation(
                state,
                fallbackLayer,
                fromOpacity,
                toOpacity: 1.0,
                durationMs: FadeToSolidMs,
                version: version,
                onCompleted: () =>
                {
                    fallbackLayer.Opacity = 1.0;
                    if (window.SystemBackdrop is not null)
                    {
                        window.SystemBackdrop = null;
                        onBackdropDetached?.Invoke();
                    }
                });
        }
        else
        {
            // Energy Saver OFF (Solid -> Mica):
            // Re-attach SystemBackdrop while fallback layer is still opaque, wait ~32ms so DWM
            // composes the first frame, then smoothly fade fallback layer out.
            EnsureMicaAttached(window);

            double fromOpacity = Math.Clamp(fallbackLayer.Opacity, 0.0, 1.0);
            if (fromOpacity <= 0.001)
            {
                fallbackLayer.Opacity = 0.0;
                return;
            }

            var timer = window.DispatcherQueue.CreateTimer();
            timer.Interval = TimeSpan.FromMilliseconds(DwmComposeDelayMs);
            timer.IsRepeating = false;
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                if (state.AttachDelayTimer == timer)
                {
                    state.AttachDelayTimer = null;
                }
                if (state.Version != version) return;

                double currentOpacity = Math.Clamp(fallbackLayer.Opacity, 0.0, 1.0);
                StartOpacityAnimation(
                    state,
                    fallbackLayer,
                    currentOpacity,
                    toOpacity: 0.0,
                    durationMs: FadeToBackdropMs,
                    version: version,
                    onCompleted: () => fallbackLayer.Opacity = 0.0);
            };
            state.AttachDelayTimer = timer;
            timer.Start();
        }
    }

    private static void StartOpacityAnimation(
        WindowBackdropState state,
        Border fallbackLayer,
        double fromOpacity,
        double toOpacity,
        int durationMs,
        int version,
        Action onCompleted)
    {
        var anim = new DoubleAnimation
        {
            From = fromOpacity,
            To = toOpacity,
            Duration = new Duration(TimeSpan.FromMilliseconds(durationMs)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };

        Storyboard.SetTarget(anim, fallbackLayer);
        Storyboard.SetTargetProperty(anim, "Opacity");

        var sb = new Storyboard();
        sb.Children.Add(anim);
        sb.Completed += (_, _) =>
        {
            if (state.ActiveStoryboard == sb)
            {
                state.ActiveStoryboard = null;
            }
            if (state.Version != version) return;
            onCompleted();
        };

        state.ActiveStoryboard = sb;
        sb.Begin();
    }

    private static void CancelPending(WindowBackdropState state)
    {
        if (state.AttachDelayTimer is not null)
        {
            try { state.AttachDelayTimer.Stop(); } catch { }
            state.AttachDelayTimer = null;
        }
        if (state.ActiveStoryboard is not null)
        {
            try { state.ActiveStoryboard.Stop(); } catch { }
            state.ActiveStoryboard = null;
        }
    }

    private static void EnsureMicaAttached(Window window)
    {
        if (window.SystemBackdrop is not MicaBackdrop)
        {
            window.SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };
        }
    }

    private static void EnsureSolidFallbackBrush(Border fallbackLayer)
    {
        if (fallbackLayer.Background is null
            && Application.Current.Resources.TryGetValue("SolidBackgroundFillColorBaseBrush", out object brushObj)
            && brushObj is Brush solidBrush)
        {
            fallbackLayer.Background = solidBrush;
        }
    }
}
