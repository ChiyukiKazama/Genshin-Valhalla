/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;
using Windows.System;
using Windows.UI;

namespace GenshinValhalla.Controls;

public sealed partial class ColorPickerButton : UserControl
{
    private readonly SolidColorBrush _hueBrush = new();
    private readonly SolidColorBrush _previewBrush = new();
    private readonly SolidColorBrush _buttonSwatchBrush = new();
    private readonly List<Border> _swatches = [];
    private double _hue, _saturation, _value;
    private bool _isDraggingSpectrum, _isDraggingHue;
    private Color _color;

    // Keep both rows of eight accessible even when the flyout is closed.
    internal ActionRows Presets { get; } = new() { ColumnGap = 6, RowGap = 6, Margin = new Thickness(36, 0, 0, 8) };
    internal event Action<Color>? ColorPicked;

    public ColorPickerButton()
    {
        InitializeComponent();
        HueBaseRect.Fill = _hueBrush;
        PreviewSwatch.Background = _previewBrush;
        ButtonSwatch.Background = _buttonSwatchBrush;
        var title = LocalText.Label("主题强调色");
        AutomationProperties.SetName(PickerButton, title);
        AutomationProperties.SetName(SpectrumFocusTarget, title + " · 饱和度和亮度");
        AutomationProperties.SetName(HueFocusTarget, title + " · 色相");
        foreach (var group in AccentPalette.Presets.Chunk(8))
        {
            var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            Presets.Children.Add(strip);
            foreach (var hex in group)
            {
                if (!AccentPalette.TryParse(hex, out var color)) continue;
                var mark = new FontIcon
                {
                    Glyph = "\uE73E", FontSize = 12, Visibility = Visibility.Collapsed,
                    Foreground = new SolidColorBrush(AccentPalette.OnAccent(color))
                };
                var swatch = new Border
                {
                    Style = (Style)Resources["PaletteSwatchStyle"],
                    Background = new SolidColorBrush(color), Tag = color, Child = mark
                };
                var button = new Button { Style = (Style)Resources["PaletteButtonStyle"], Content = swatch };
                AutomationProperties.SetName(button, "#" + hex);
                ToolTipService.SetToolTip(button, "#" + hex);
                button.Click += (_, _) => ColorPicked?.Invoke(color);
                strip.Children.Add(button);
                _swatches.Add(swatch);
            }
        }
    }

    internal void SetColor(Color color, bool followSystem)
    {
        if (_color != color)
        {
            _color = color;
            RgbToHsv(color, out _hue, out _saturation, out _value);
        }
        var hex = "#" + AccentPalette.Hex(color);
        _buttonSwatchBrush.Color = color;
        ButtonHexText.Text = hex;
        if (HexBox.FocusState == FocusState.Unfocused) HexBox.Text = hex;
        foreach (var swatch in _swatches)
        {
            bool selected = !followSystem && color == (Color)swatch.Tag;
            swatch.Style = (Style)Resources[selected ? "PaletteSwatchSelectedStyle" : "PaletteSwatchStyle"];
            swatch.Child.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        }
        Preview(color);
    }

    private void Preview(Color color)
    {
        _hueBrush.Color = HsvToRgb(_hue, 1, 1);
        _previewBrush.Color = color;
        PreviewHexText.Text = "#" + AccentPalette.Hex(color);
        PreviewRgbText.Text = $"RGB({color.R}, {color.G}, {color.B})";
        UpdateThumbPositions();
    }

    private void CommitHsvColor()
    {
        // Keep hue when crossing black or grey. Recomputing from RGB would lose it.
        _color = HsvToRgb(_hue, _saturation, _value, _color.A);
        ColorPicked?.Invoke(_color);
        Preview(_color);
    }

    private void PreviewHsvColor() => Preview(HsvToRgb(_hue, _saturation, _value, _color.A));

    private void UpdateSpectrum(Point position)
    {
        var width = SpectrumCanvas.ActualWidth;
        var height = SpectrumCanvas.ActualHeight;
        if (width <= 0 || height <= 0)
            return;

        _saturation = Math.Clamp(position.X / width, 0, 1);
        _value = 1 - Math.Clamp(position.Y / height, 0, 1);
        PreviewHsvColor();
    }

    private void UpdateHue(Point position)
    {
        var width = HueCanvas.ActualWidth;
        if (width <= 0)
            return;

        _hue = Math.Clamp(position.X / width, 0, 1) * 360;
        PreviewHsvColor();
    }

    private void UpdateThumbPositions()
    {
        var spectrumWidth = SpectrumCanvas.ActualWidth;
        var spectrumHeight = SpectrumCanvas.ActualHeight;
        if (spectrumWidth > 0 && spectrumHeight > 0)
        {
            var x = Math.Clamp(_saturation, 0, 1) * spectrumWidth;
            var y = (1 - Math.Clamp(_value, 0, 1)) * spectrumHeight;
            Canvas.SetLeft(SpectrumThumb, x - SpectrumThumb.Width / 2);
            Canvas.SetTop(SpectrumThumb, y - SpectrumThumb.Height / 2);
        }

        var hueWidth = HueCanvas.ActualWidth;
        var hueHeight = HueCanvas.ActualHeight;
        if (hueWidth > 0 && hueHeight > 0)
        {
            var x = Math.Clamp(_hue / 360.0, 0, 1) * hueWidth;
            Canvas.SetLeft(HueThumb, x - HueThumb.Width / 2);
            Canvas.SetTop(HueThumb, (hueHeight - HueThumb.Height) / 2);
        }
    }

    private void OnSpectrumPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _isDraggingSpectrum = true;
        SpectrumFocusTarget.Focus(FocusState.Pointer);
        SpectrumCanvas.CapturePointer(e.Pointer);
        UpdateSpectrum(e.GetCurrentPoint(SpectrumCanvas).Position);
        e.Handled = true;
    }

    private void OnSpectrumPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDraggingSpectrum)
            return;

        UpdateSpectrum(e.GetCurrentPoint(SpectrumCanvas).Position);
        e.Handled = true;
    }

    private void OnSpectrumPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDraggingSpectrum)
            return;

        _isDraggingSpectrum = false;
        SpectrumCanvas.ReleasePointerCapture(e.Pointer);
        CommitHsvColor();
        e.Handled = true;
    }

    private void OnSpectrumPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDraggingSpectrum)
            return;

        _isDraggingSpectrum = false;
        CommitHsvColor();
    }

    private void OnHuePointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _isDraggingHue = true;
        HueFocusTarget.Focus(FocusState.Pointer);
        HueCanvas.CapturePointer(e.Pointer);
        UpdateHue(e.GetCurrentPoint(HueCanvas).Position);
        e.Handled = true;
    }

    private void OnHuePointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDraggingHue)
            return;

        UpdateHue(e.GetCurrentPoint(HueCanvas).Position);
        e.Handled = true;
    }

    private void OnHuePointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDraggingHue)
            return;

        _isDraggingHue = false;
        HueCanvas.ReleasePointerCapture(e.Pointer);
        CommitHsvColor();
        e.Handled = true;
    }

    private void OnHuePointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDraggingHue)
            return;

        _isDraggingHue = false;
        CommitHsvColor();
    }

    private void OnSpectrumKeyDown(object sender, KeyRoutedEventArgs e)
    {
        const double step = 0.01;
        switch (e.Key)
        {
            case VirtualKey.Left:
                _saturation = Math.Clamp(_saturation - step, 0, 1);
                break;
            case VirtualKey.Right:
                _saturation = Math.Clamp(_saturation + step, 0, 1);
                break;
            case VirtualKey.Up:
                _value = Math.Clamp(_value + step, 0, 1);
                break;
            case VirtualKey.Down:
                _value = Math.Clamp(_value - step, 0, 1);
                break;
            default:
                return;
        }

        CommitHsvColor();
        e.Handled = true;
    }

    private void OnHueKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Left:
                _hue = (_hue - 1 + 360) % 360;
                break;
            case VirtualKey.Right:
                _hue = (_hue + 1) % 360;
                break;
            default:
                return;
        }

        CommitHsvColor();
        e.Handled = true;
    }

    private void OnSpectrumGotFocus(object sender, RoutedEventArgs e)
    {
        SpectrumFocusRing.Opacity = 1;
    }

    private void OnSpectrumLostFocus(object sender, RoutedEventArgs e)
    {
        SpectrumFocusRing.Opacity = 0;
    }

    private void OnHueGotFocus(object sender, RoutedEventArgs e)
    {
        HueFocusRing.Opacity = 1;
    }

    private void OnHueLostFocus(object sender, RoutedEventArgs e)
    {
        HueFocusRing.Opacity = 0;
    }

    private void OnPickerHostSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateThumbPositions();
    }


    private void OnHexTextChanged(object sender, TextChangedEventArgs e)
    {
        if (HexBox.FocusState != FocusState.Unfocused && AccentPalette.TryParse(HexBox.Text, out var color))
            Preview(color);
    }

    private void CommitHex()
    {
        if (AccentPalette.TryParse(HexBox.Text, out var color) && color != _color)
            ColorPicked?.Invoke(color);
        HexBox.Text = "#" + AccentPalette.Hex(_color);
        Preview(_color);
    }

    private void OnHexKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        CommitHex();
        e.Handled = true;
    }

    private void OnHexLostFocus(object sender, RoutedEventArgs e) => CommitHex();
    private void OnFlyoutOpened(object sender, object e) => UpdateThumbPositions();
    private void OnFlyoutClosed(object sender, object e) => CommitHex();

    private static void RgbToHsv(Color color, out double hue, out double saturation, out double value)
    {
        var r = color.R / 255.0;
        var g = color.G / 255.0;
        var b = color.B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var delta = max - min;

        hue = 0;
        if (delta > 0)
        {
            if (max == r)
                hue = 60 * (((g - b) / delta) % 6);
            else if (max == g)
                hue = 60 * (((b - r) / delta) + 2);
            else
                hue = 60 * (((r - g) / delta) + 4);
        }

        if (hue < 0)
            hue += 360;

        saturation = max <= 0 ? 0 : delta / max;
        value = max;
    }

    private static Color HsvToRgb(double hue, double saturation, double value, byte alpha = 255)
    {
        hue = ((hue % 360) + 360) % 360;
        saturation = Math.Clamp(saturation, 0, 1);
        value = Math.Clamp(value, 0, 1);

        var c = value * saturation;
        var x = c * (1 - Math.Abs((hue / 60) % 2 - 1));
        var m = value - c;

        double r;
        double g;
        double b;

        if (hue < 60)
        {
            r = c;
            g = x;
            b = 0;
        }
        else if (hue < 120)
        {
            r = x;
            g = c;
            b = 0;
        }
        else if (hue < 180)
        {
            r = 0;
            g = c;
            b = x;
        }
        else if (hue < 240)
        {
            r = 0;
            g = x;
            b = c;
        }
        else if (hue < 300)
        {
            r = x;
            g = 0;
            b = c;
        }
        else
        {
            r = c;
            g = 0;
            b = x;
        }

        return Color.FromArgb(
            alpha,
            (byte)Math.Round(Math.Clamp((r + m) * 255, 0, 255)),
            (byte)Math.Round(Math.Clamp((g + m) * 255, 0, 255)),
            (byte)Math.Round(Math.Clamp((b + m) * 255, 0, 255)));
    }
}
