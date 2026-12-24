using Microsoft.UI.Xaml.Media.Animation;

namespace GenshinValhalla.Helpers;

public static class ImageFadeInHelper
{
    public static readonly DependencyProperty IsFadeInEnabledProperty = DependencyProperty.RegisterAttached(
        "IsFadeInEnabled", typeof(bool), typeof(ImageFadeInHelper), new PropertyMetadata(false, OnEnabledChanged));

    public static bool GetIsFadeInEnabled(DependencyObject obj) => (bool)obj.GetValue(IsFadeInEnabledProperty);
    public static void SetIsFadeInEnabled(DependencyObject obj, bool value) => obj.SetValue(IsFadeInEnabledProperty, value);

    private static void OnEnabledChanged(DependencyObject obj, DependencyPropertyChangedEventArgs args)
    {
        if (obj is not Image image) return;
        image.ImageOpened -= FadeImage;
        if ((bool)args.NewValue) image.ImageOpened += FadeImage;
    }

    private static void FadeImage(object sender, RoutedEventArgs args)
    {
        var image = (Image)sender;
        Motion.Play(Motion.Tween(image, "Opacity", 0, image.Opacity, 350));
    }
}
