using Windows.UI;

namespace GenshinValhalla.Helpers;

internal static class AccentPalette
{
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
