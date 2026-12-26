using Windows.UI;
using Xunit;

namespace GenshinValhalla.Tests;

public class AccentPaletteTests
{
    private static Color Rgb(int rgb) => Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    [Fact]
    public void AllSixteenPresetsRoundTripWithoutLosingTheirHue()
    {
        Assert.Equal(16, AccentPalette.Presets.Distinct().Count());
        Assert.Equal(16, AccentPalette.Presets.Length);
        foreach (var preset in AccentPalette.Presets)
        {
            Assert.True(AccentPalette.TryParse("#"+preset.ToLowerInvariant(), out var color));
            Assert.Equal(preset, AccentPalette.Hex(color));
            Assert.Equal(255, color.A);
            Assert.True(Contrast(color, AccentPalette.OnAccent(color)) >= 4.5);
        }
    }

    [Theory]
    [InlineData(" #Ab3 ", "AABB33")]
    [InlineData("0078d7", "0078D7")]
    [InlineData("000", "000000")]
    [InlineData("##abc", null)]
    [InlineData("#1234", null)]
    [InlineData("12345g", null)]
    [InlineData("FF0078D7", "0078D7")]
    [InlineData("#800078d7", "800078D7")]
    [InlineData("00000000", "00000000")]
    [InlineData("#012345678", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ParsesAndNormalizesPickerHexValues(string? input, string? expected)
    {
        Assert.Equal(expected != null, AccentPalette.TryParse(input, out var color));
        if (expected != null) Assert.Equal(expected, AccentPalette.Hex(color));
    }

    [Theory]
    [InlineData(false, 0x2D2D2D)]
    [InlineData(true, 0xE5E5E5)]
    public void TransparentAccentsKeepControlsLegible(bool light, int background)
    {
        foreach (byte alpha in new byte[] { 0, 1, 32, 128, 254 })
        {
            var color = Color.FromArgb(alpha, 0, 120, 215);
            var shade = AccentPalette.Shade(color, light ? -.15f : .3f);
            Assert.Equal(alpha, shade.A);
            var visible = AccentPalette.ForSurface(shade, light, 4.5);
            Assert.Equal(255, visible.A);
            Assert.True(Contrast(visible, Rgb(background)) >= 4.5);
        }
    }

    [Theory]
    [InlineData(0x0078D7, 0x268CDD, 0x4CA0E3, 0x72B4E9, 0x0066B6, 0x005496, 0x004276)]
    [InlineData(0xE81123, 0xEB3444, 0xEE5865, 0xF27C86, 0xC50E1D, 0xA20B18, 0x7F0913)]
    [InlineData(0x107C10, 0x338F33, 0x57A357, 0x7BB67B, 0x0D690D, 0x0B560B, 0x084408)]
    [InlineData(0x8764B8, 0x997BC2, 0xAB92CD, 0xBDA9D7, 0x72559C, 0x5E4680, 0x4A3765)]
    public void UsesTheSameSixShadesForEveryHue(int rgb, int l1, int l2, int l3, int d1, int d2, int d3)
    {
        var amounts = new[] { .15f, .30f, .45f, -.15f, -.30f, -.45f };
        Assert.Equal(new[] { l1, l2, l3, d1, d2, d3 }.Select(Rgb),
            amounts.Select(amount => AccentPalette.Shade(Rgb(rgb), amount)));
    }

    [Theory]
    [InlineData(false, 0x2D2D2D)]
    [InlineData(true, 0xE5E5E5)]
    public void KeepsReadableShadesAndCorrectsLowContrastColors(bool light, int background)
    {
        var surface = Rgb(background);
        foreach (int rgb in new[] { 0x000000, 0x1F1F1F, 0xFFFFFF, 0xFFB900, 0x00B7C3, 0x0078D7, 0x8764B8, 0xE81123 })
        {
            var fill = AccentPalette.Shade(Rgb(rgb), light ? -.15f : .30f);
            var text = AccentPalette.Shade(Rgb(rgb), light ? -.30f : .45f);
            var visibleFill = AccentPalette.ForSurface(fill, light, 3);
            var visibleText = AccentPalette.ForSurface(text, light, 4.5);
            Assert.True(Contrast(visibleFill, surface) >= 3);
            Assert.True(Contrast(visibleText, surface) >= 4.5);
            Assert.True(Contrast(visibleFill, AccentPalette.OnAccent(visibleFill)) >= 4.5);
            if (Contrast(fill, surface) >= 3) Assert.Equal(fill, visibleFill);
            if (Contrast(text, surface) >= 4.5) Assert.Equal(text, visibleText);
        }
    }

    private static double Contrast(Color a, Color b)
    {
        static double Linear(double v) => v <= .04045 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4);
        static double Value(Color c) => .05 + .2126 * Linear(c.R / 255d) + .7152 * Linear(c.G / 255d) + .0722 * Linear(c.B / 255d);
        return Math.Max(Value(a), Value(b)) / Math.Min(Value(a), Value(b));
    }
}
