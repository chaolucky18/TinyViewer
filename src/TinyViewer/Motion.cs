using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace TinyViewer;

internal static class Motion
{
    internal const int Micro = 120, Standard = 170, Panel = 210;
    internal static readonly CubicEase EaseOutCubic = Freeze(new CubicEase());
    internal static readonly QuarticEase EaseOutQuart = Freeze(new QuarticEase());
    internal static bool IsEnabled => AppSettings.Current.EnableAnimations && SystemParameters.ClientAreaAnimation;

    // Templates bind a dedicated overlay to IsMouseOver or MenuItem.IsHighlighted.
    public static readonly DependencyProperty HighlightProperty = DependencyProperty.RegisterAttached(
        "Highlight", typeof(bool), typeof(Motion), new PropertyMetadata(false,
            (target, change) => FadeTo((UIElement)target, (bool)change.NewValue ? 1 : 0)));

    public static bool GetHighlight(DependencyObject target) => (bool)target.GetValue(HighlightProperty);
    public static void SetHighlight(DependencyObject target, bool value) => target.SetValue(HighlightProperty, value);

    // Evaluate the preference at each press, even for templates instantiated before a settings change.
    public static readonly DependencyProperty PressedProperty = DependencyProperty.RegisterAttached(
        "Pressed", typeof(bool), typeof(Motion), new PropertyMetadata(false, (target, change) =>
        {
            var face = (UIElement)target;
            if (face.RenderTransform is not ScaleTransform scale || scale.IsFrozen)
            {
                scale = new ScaleTransform();
                face.RenderTransform = scale;
            }
            double size = (bool)change.NewValue ? .96 : 1;
            AnimateDouble(scale, ScaleTransform.ScaleXProperty, size, Micro);
            AnimateDouble(scale, ScaleTransform.ScaleYProperty, size, Micro);
        }));

    public static bool GetPressed(DependencyObject target) => (bool)target.GetValue(PressedProperty);
    public static void SetPressed(DependencyObject target, bool value) => target.SetValue(PressedProperty, value);

    private static T Freeze<T>(T ease) where T : EasingFunctionBase
    {
        ease.EasingMode = EasingMode.EaseOut;
        ease.Freeze();
        return ease;
    }

    // Capture the displayed value before replacing the clock. Keep the final base
    // value so completed animations need no HoldEnd clock.
    internal static void AnimateDouble(DependencyObject target, DependencyProperty property,
        double to, int ms, Action done = null, bool linear = false)
    {
        double from = (double)target.GetValue(property);
        // SetCurrentValue is a temporary modifier and can be discarded when
        // BeginAnimation invalidates the property. These animation targets are unbound.
        target.SetValue(property, to);
        DoubleAnimation animation = null;
        if (IsEnabled && ms > 0 && from != to)
        {
            animation = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms))
            {
                FillBehavior = FillBehavior.Stop,
                EasingFunction = linear ? null : ms == Panel ? EaseOutQuart : EaseOutCubic
            };
            if (done != null) animation.Completed += (_, _) => done();
        }
        if (target is UIElement element) element.BeginAnimation(property, animation);
        else ((Animatable)target).BeginAnimation(property, animation);
        if (animation == null) done?.Invoke();
    }

    internal static void FadeTo(UIElement target, double opacity, int ms = Micro, Action done = null) =>
        AnimateDouble(target, UIElement.OpacityProperty, opacity, ms, done);

    internal static void AnimateTranslate(TranslateTransform transform, double y, int ms = Micro) =>
        AnimateDouble(transform, TranslateTransform.YProperty, y, ms);

    internal static void SlideFadeIn(UIElement target, double offset = 8, int ms = 150)
    {
        if (target.Visibility != Visibility.Visible)
        {
            FadeTo(target, 0, 0);
            target.RenderTransform = new TranslateTransform(0, offset);
            target.Visibility = Visibility.Visible;
        }
        AnimateTranslate((TranslateTransform)target.RenderTransform, 0, ms);
        FadeTo(target, 1, ms);
    }

    internal static void SlideFadeOut(UIElement target, Action done, double offset = 8, int ms = 180)
    {
        AnimateTranslate((TranslateTransform)target.RenderTransform, offset, ms);
        FadeTo(target, 0, ms, done);
    }

    internal static void AnimateScale(UIElement root, int ms = 150)
    {
        if (!IsEnabled) return;
        root.RenderTransformOrigin = new Point(.5, .5);
        var scale = new ScaleTransform(.96, .96);
        root.RenderTransform = scale;
        AnimateDouble(scale, ScaleTransform.ScaleXProperty, 1, ms);
        AnimateDouble(scale, ScaleTransform.ScaleYProperty, 1, ms);
        FadeTo(root, 0, 0);
        FadeTo(root, 1, ms);
    }

    internal static void StartPulse(UIElement target)
    {
        StopPulse(target);
        if (IsEnabled) target.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(1, .55, TimeSpan.FromMilliseconds(600))
            { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
    }

    internal static void StopPulse(UIElement target) => target.BeginAnimation(UIElement.OpacityProperty, null);
}
