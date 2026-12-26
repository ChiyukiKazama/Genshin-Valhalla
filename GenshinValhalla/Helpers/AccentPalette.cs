using Windows.UI;

namespace GenshinValhalla.Helpers;

internal static class AccentPalette
{
    internal static readonly string[] Presets =
    [
        "0078D7", "00B7C3", "00CC6A", "107C10",
        "FFB900", "FF8C00", "E81123", "E3008C",
        "8764B8", "5C2D91", "6B69D6", "8E8E93",
        "B4B4B4", "FFFFFF", "1F1F1F", "000000"
    ];

    internal static string Hex(Color color) => color.A == 255
        ? $"{color.R:X2}{color.G:X2}{color.B:X2}"
        : $"{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";

    internal static bool TryParse(string? text, out Color color)
    {
        color = default;
        var hex = text?.Trim() ?? "";
        if (hex.StartsWith('#')) hex = hex[1..];
        if (hex.Length == 3) hex = $"{hex[0]}{hex[0]}{hex[1]}{hex[1]}{hex[2]}{hex[2]}";
        if (hex.Length is not (6 or 8) || !uint.TryParse(hex, System.Globalization.NumberStyles.AllowHexSpecifier,
                System.Globalization.CultureInfo.InvariantCulture, out var rgb)) return false;
        var alpha = hex.Length == 8 ? (byte)(rgb >> 24) : (byte)255;
        color = Color.FromArgb(alpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        return true;
    }

    // The six accent shades interpolate sRGB channels towards white or black.
    // Keep the original float arithmetic and truncate only the final channel.
    internal static Color Shade(Color color, float amount)
    {
        byte Mix(byte value) => (byte)(amount < 0 ? value * (1 + amount) : value + (255 - value) * amount);
        return Color.FromArgb(color.A, Mix(color.R), Mix(color.G), Mix(color.B));
    }

    private static double Luminance(Color color)
    {
        static double Linear(byte value) => value <= 10 ? value / 3294.6 : Math.Pow((value / 255d + .055) / 1.055, 2.4);
        return .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
    }

    internal static Color OnAccent(Color background)
    {
        // Pick whichever of black and white has the higher contrast.
        double value = Luminance(background) + .05;
        byte gray = value / .05 >= 1.05 / value ? byte.MinValue : byte.MaxValue;
        return Color.FromArgb(255, gray, gray, gray);
    }

    // Use the standard selected-row surfaces as the reference for solid UI elements.
    // Only adjust a rendered brush, never the user's swatch or the source palette.
    internal static Color ForSurface(Color shade, bool light, double minimumRatio)
    {
        byte gray = light ? (byte)0xE5 : (byte)0x2D;
        // Measure the resulting color on the surface, including custom HEX opacity.
        if (shade.A != 255)
        {
            byte Composite(byte channel) => (byte)((channel * shade.A + gray * (255 - shade.A) + 127) / 255);
            shade = Color.FromArgb(255, Composite(shade.R), Composite(shade.G), Composite(shade.B));
        }
        double surface = Luminance(Color.FromArgb(255, gray, gray, gray)) + .05;
        double limit = light ? surface / minimumRatio : surface * minimumRatio;
        bool Readable(Color color) => light ? Luminance(color) + .05 <= limit : Luminance(color) + .05 >= limit;
        if (Readable(shade)) return shade;

        // Find the smallest adjustment in 8-bit steps, preserving the hue.
        Color Adjust(int step) => Shade(shade, (light ? -step : step) / 255f);
        int low = 0, high = 255;
        while (high - low > 1)
        {
            int mid = (low + high) / 2;
            if (Readable(Adjust(mid))) high = mid;
            else low = mid;
        }
        return Adjust(high);
    }
}
