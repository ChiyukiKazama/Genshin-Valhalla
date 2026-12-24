using System.Numerics;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI.ViewManagement;

namespace GenshinValhalla;

internal static class Motion
{
    private static readonly UISettings Settings = new();
    internal static bool Enabled => Settings.AnimationsEnabled;

    internal static DoubleAnimation Tween(DependencyObject target, string property, double from, double to,
        int milliseconds, EasingFunctionBase? easing = null)
    {
        var animation = new DoubleAnimation
        {
            From = from, To = to, Duration = TimeSpan.FromMilliseconds(milliseconds),
            EasingFunction = easing ?? new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        return animation;
    }

    // Set the final values on the elements so interruption and reduced motion leave a usable UI.
    internal static Storyboard? Play(params Timeline[] animations)
    {
        if (!Enabled) return null;
        var storyboard = new Storyboard();
        foreach (var animation in animations) storyboard.Children.Add(animation);
        storyboard.Begin();
        return storyboard;
    }

    internal static void Fade(UIElement element, double target, int milliseconds, EasingMode mode = EasingMode.EaseOut)
    {
        var from = element.Opacity;
        element.Opacity = target;
        if (from != target)
            Play(Tween(element, "Opacity", from, target, milliseconds, new CubicEase { EasingMode = mode }));
    }

    internal static void Spring(FrameworkElement element)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        element.SizeChanged += (_, e) => visual.CenterPoint = new Vector3((float)e.NewSize.Width / 2, (float)e.NewSize.Height / 2, 0);
        void Scale(float scale, int period, float damping)
        {
            if (!Enabled) { visual.Scale = Vector3.One; return; }
            var spring = visual.Compositor.CreateSpringVector3Animation();
            spring.FinalValue = new Vector3(scale, scale, 1);
            spring.Period = TimeSpan.FromMilliseconds(period);
            spring.DampingRatio = damping;
            visual.StartAnimation("Scale", spring);
        }
        void Reset(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs args) => Scale(1, 60, .5f);
        element.PointerPressed += (_, _) => Scale(.92f, 20, .6f);
        element.PointerReleased += Reset;
        element.PointerExited += Reset;
        element.PointerCanceled += Reset;
        element.PointerCaptureLost += Reset;
    }

    // Animate only the controls that moved in the viewport. Pinning can also reflow the next row.
    internal static void MovePinned(FrameworkElement changed, FrameworkElement viewport,
        IEnumerable<FrameworkElement> fields, Action arrange)
    {
        if (!Enabled || !changed.IsLoaded) { arrange(); return; }
        var visual = ElementCompositionPreview.GetElementVisual(changed);
        var compositor = visual.Compositor;
        var easing = compositor.CreateCubicBezierEasingFunction(new(.2f, 0), new(.2f, 1));
        void FadePin(bool show)
        {
            var fade = compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0, show ? 0 : 1);
            fade.InsertKeyFrame(1, show ? 1 : 0, easing);
            fade.Duration = TimeSpan.FromMilliseconds(show ? 220 : 120);
            visual.StartAnimation("Opacity", fade);
        }

        var batch = compositor.CreateScopedBatch(Microsoft.UI.Composition.CompositionBatchTypes.Animation);
        batch.Completed += (_, _) =>
        {
            visual.Opacity = 1;
            if (!changed.IsLoaded || !viewport.IsLoaded) return;
            var previous = fields.Where(item => item != changed && item.IsLoaded)
                .ToDictionary(item => item, item => item.TransformToVisual(viewport).TransformPoint(default));
            arrange();
            viewport.UpdateLayout();
            var moveEase = compositor.CreateCubicBezierEasingFunction(new(.16f, 1), new(.3f, 1));
            foreach (var (item, origin) in previous)
            {
                if (!item.IsLoaded) continue;
                var position = item.TransformToVisual(viewport).TransformPoint(default);
                if (position == origin || position.Y > viewport.ActualHeight || position.Y < -item.ActualHeight) continue;
                ElementCompositionPreview.SetIsTranslationEnabled(item, true);
                var offset = new Vector3((float)(origin.X - position.X), (float)(origin.Y - position.Y), 0);
                var move = compositor.CreateVector3KeyFrameAnimation();
                move.InsertKeyFrame(0, offset);
                move.InsertKeyFrame(1, Vector3.Zero, moveEase);
                move.Duration = TimeSpan.FromMilliseconds(280);
                ElementCompositionPreview.GetElementVisual(item).Properties.StartAnimation("Translation", move);
            }
            FadePin(true);
        };
        FadePin(false);
        batch.End();
    }

    internal static void RevealField(FrameworkElement field, int index)
    {
        if (!Enabled) return;
        ElementCompositionPreview.SetIsTranslationEnabled(field, true);
        var visual = ElementCompositionPreview.GetElementVisual(field);
        var compositor = visual.Compositor;
        var ease = compositor.CreateCubicBezierEasingFunction(new(.16f, 1), new(.3f, 1));
        var move = compositor.CreateVector3KeyFrameAnimation();
        move.InsertKeyFrame(0, new(0, 18, 0));
        move.InsertKeyFrame(1, Vector3.Zero, ease);
        move.Duration = TimeSpan.FromMilliseconds(360);
        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, 0);
        fade.InsertKeyFrame(1, 1, ease);
        fade.Duration = TimeSpan.FromMilliseconds(280);
        move.DelayTime = fade.DelayTime = TimeSpan.FromMilliseconds(Math.Min(index, 7) * 24);
        move.DelayBehavior = fade.DelayBehavior = Microsoft.UI.Composition.AnimationDelayBehavior.SetInitialValueBeforeDelay;
        move.StopBehavior = fade.StopBehavior = Microsoft.UI.Composition.AnimationStopBehavior.SetToFinalValue;
        visual.Properties.StartAnimation("Translation", move);
        visual.StartAnimation("Opacity", fade);
    }
}

public sealed partial class MainWindow
{
    private Storyboard? entrance, pageFade, overlay;
    private Action? pendingPage;

    private void ChangePage(int target, bool immediate, Action render)
    {
        var previous = page;
        FrameworkElement outgoing = previous == 0 ? Scene : Workspace;
        void Switch()
        {
            entrance?.Stop();
            render();
            if ((previous == 0) != (target == 0)) SlideOverlay(target == 0);
            EnterPage();
        }

        if (previous == target || immediate || !Root.IsLoaded || !Motion.Enabled)
        {
            if (pendingPage != null)
            {
                pendingPage = null;
                var current = outgoing.Opacity;
                pageFade?.Stop();
                outgoing.IsHitTestVisible = true;
                if (previous == target) FadeIn(outgoing, current, 180);
            }
            if (previous == target) render();
            else Switch();
            return;
        }

        // Further clicks during the exit only change the destination.
        bool leaving = pendingPage != null;
        pendingPage = Switch;
        if (leaving) return;

        var from = outgoing.Opacity;
        pageFade?.Stop();
        outgoing.IsHitTestVisible = false;
        // FillBehavior.Stop restores the base value one frame before Completed.
        // Keep the old page transparent until its replacement has been laid out.
        outgoing.Opacity = 0;
        var animation = pageFade = new Storyboard();
        var duration = (int)Math.Ceiling((previous == 3 ? 250 : 300) * from);
        animation.Children.Add(Motion.Tween(outgoing, "Opacity", from, 0, duration,
            new CubicEase { EasingMode = EasingMode.EaseIn }));
        animation.Completed += (_, _) =>
        {
            if (pageFade != animation || pendingPage == null) return;
            var next = pendingPage;
            pendingPage = null;
            outgoing.IsHitTestVisible = true;
            next();
        };
        animation.Begin();
    }

    private void FadeIn(FrameworkElement element, double from, int duration)
    {
        pageFade?.Stop();
        element.Opacity = 1;
        pageFade = Motion.Play(Motion.Tween(element, "Opacity", from, 1, duration));
    }

    private void EnterPage()
    {
        var duration = page switch { 3 => 450, 5 or 8 => 300, _ => 600 };
        FadeIn(page == 0 ? Scene : Workspace, 0, duration);
        var items = new List<Timeline>();
        if (page is not (5 or 8))
            items.Add(Motion.Tween(page == 0 ? HomeTranslation : PageTranslation, "Y", page == 3 ? 36 : 40, 0, duration));
        if (page == 0)
        {
            foreach (var property in new[] { "ScaleX", "ScaleY" })
                items.Add(Motion.Tween(RootLayoutScale, property, .9, 1, 600,
                    new BackEase { Amplitude = .3, EasingMode = EasingMode.EaseOut }));
        }
        if (page == 4)
            items.Add(Motion.Tween(SettingsIconRotation, "Angle", 0, 360, 700, new CircleEase { EasingMode = EasingMode.EaseOut }));
        entrance = items.Count == 0 ? null : Motion.Play(items.ToArray());
    }

    private void SlideOverlay(bool homePage)
    {
        var bottom = Root.ActualHeight + 100;
        var from = Math.Min(bottom, OverlayTranslate.Y);
        var opacity = Shade.Opacity;
        overlay?.Stop();
        Shade.Opacity = homePage ? 0 : 1;
        OverlayTranslate.Y = homePage ? bottom : 0;
        var ms = homePage ? 400 : 500;
        overlay = Motion.Play(
            Motion.Tween(OverlayTranslate, "Y", from, OverlayTranslate.Y, ms,
                new CubicEase { EasingMode = homePage ? EasingMode.EaseIn : EasingMode.EaseOut }),
            Motion.Tween(Shade, "Opacity", opacity, 1, ms));
    }
}
