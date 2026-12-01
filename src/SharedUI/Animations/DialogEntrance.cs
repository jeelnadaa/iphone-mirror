using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using IPhoneMirror.UI.Controls;

namespace IPhoneMirror.UI.Animations;

/// <summary>
/// Subtle entrance for every rounded dialog: content fades in and rises 6 DIP
/// inside the already-visible frame. The frame and its shadow never move, no
/// layout changes and text is never scaled. Motion is skipped when Windows
/// "Animation effects" is off, or when IPHONE_MIRROR_REDUCED_MOTION=1
/// (used by screenshot and review harnesses).
/// </summary>
internal static class DialogEntrance
{
    private const double RiseDistance = 6;
    private static readonly TimeSpan FadeDuration = TimeSpan.FromMilliseconds(160);
    private static readonly TimeSpan RiseDuration = TimeSpan.FromMilliseconds(220);
    private static bool _registered;

    internal static void Register()
    {
        if (_registered) return;
        _registered = true;
        EventManager.RegisterClassHandler(typeof(RoundedWindow), FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnLoaded));
    }

    internal static bool MotionAllowed =>
        SystemParameters.ClientAreaAnimation &&
        Environment.GetEnvironmentVariable("IPHONE_MIRROR_REDUCED_MOTION") != "1";

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Window window || !MotionAllowed) return;
        if (window.Template?.FindName("RoundedWindowContentClip", window) is not UIElement content)
            return;
        // Leave content alone if something else already owns its transform.
        if (content.RenderTransform is not null && content.RenderTransform != Transform.Identity)
            return;

        var shift = new TranslateTransform(0, RiseDistance);
        content.RenderTransform = shift;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var fade = new DoubleAnimation(0, 1, FadeDuration) { EasingFunction = ease };
        var rise = new DoubleAnimation(RiseDistance, 0, RiseDuration) { EasingFunction = ease };
        rise.Completed += (_, _) =>
        {
            // Release the animated values so nothing stays held by a clock.
            content.BeginAnimation(UIElement.OpacityProperty, null);
            content.RenderTransform = Transform.Identity;
        };
        content.BeginAnimation(UIElement.OpacityProperty, fade);
        shift.BeginAnimation(TranslateTransform.YProperty, rise);
    }
}
