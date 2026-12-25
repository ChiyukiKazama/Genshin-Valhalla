using Windows.UI;
using Windows.UI.ViewManagement;

namespace GenshinValhalla;

public sealed partial class MainWindow
{
    private readonly UISettings systemColors = new();
    private readonly SolidColorBrush accentPreview = new();
    internal Color AccentColor => accentPreview.Color;

    private void ConfigureAccent()
    {
        ApplyAccent();
        systemColors.ColorValuesChanged += SystemColorChanged;
    }

    private void SystemColorChanged(UISettings sender, object args) =>
        DispatcherQueue.TryEnqueue(() => { if (!IsExiting) ApplyAccent(); });

    private void ApplyAccent()
    {
        uint rgb=0;
        bool custom=profile.AccentColor is { Length:6 } hex &&
            uint.TryParse(hex,System.Globalization.NumberStyles.AllowHexSpecifier,null,out rgb);
        var accent=custom ? Color.FromArgb(255,(byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb)
            : systemColors.GetColorValue(UIColorType.Accent);
        accentPreview.Color=accent;
        LaunchButtonOverlayBorder.Background=new SolidColorBrush(Color.FromArgb(102,accent.R,accent.G,accent.B));

        Color Shade(UIColorType systemShade,float amount) =>
            custom ? AccentPalette.Shade(accent,amount) : systemColors.GetColorValue(systemShade);

        var resources=Application.Current.Resources;
        resources["SystemAccentColor"]=accent;
        resources["SystemAccentColorLight1"]=Shade(UIColorType.AccentLight1,.15f);
        resources["SystemAccentColorLight2"]=Shade(UIColorType.AccentLight2,.30f);
        resources["SystemAccentColorLight3"]=Shade(UIColorType.AccentLight3,.45f);
        resources["SystemAccentColorDark1"]=Shade(UIColorType.AccentDark1,-.15f);
        resources["SystemAccentColorDark2"]=Shade(UIColorType.AccentDark2,-.30f);
        resources["SystemAccentColorDark3"]=Shade(UIColorType.AccentDark3,-.45f);

        var graph=(LinearGradientBrush)resources["SpeedGraphBrush"];
        graph.GradientStops[0].Color=Color.FromArgb(0x10,accent.R,accent.G,accent.B);
        graph.GradientStops[1].Color=Color.FromArgb(0xE0,accent.R,accent.G,accent.B);
        ((SolidColorBrush)resources["SpeedGraphLineBrush"]).Color=Color.FromArgb(0xCC,accent.R,accent.G,accent.B);
        // WinUI aliases the same brush instances for navigation, switches and buttons.
        // Update them in place so already visible controls follow changes without a theme flip.
        foreach (var controls in resources.MergedDictionaries.OfType<XamlControlsResources>())
        foreach (var key in new[]{"Light","Default"})
        {
            if (!controls.ThemeDictionaries.TryGetValue(key,out var value) || value is not ResourceDictionary theme) continue;
            void Set(string name, Color color)
            {
                if (theme.TryGetValue(name,out var resource) && resource is SolidColorBrush brush)
                    brush.Color=color;
            }
            bool light=key=="Light";
            var fillShade=(Color)resources[light ? "SystemAccentColorDark1" : "SystemAccentColorLight2"];
            var fill=AccentPalette.ForSurface(fillShade,light,3);
            var foreground=AccentPalette.OnAccent(fill);
            foreach (var state in new[]{"Default","Secondary","Tertiary"})
                Set($"AccentFillColor{state}Brush",fill);
            var primary=(Color)resources[light ? "SystemAccentColorDark2" : "SystemAccentColorLight3"];
            var secondary=light ? (Color)resources["SystemAccentColorDark3"] : primary;
            Set("AccentTextFillColorPrimaryBrush",AccentPalette.ForSurface(primary,light,4.5));
            Set("AccentTextFillColorSecondaryBrush",AccentPalette.ForSurface(secondary,light,4.5));
            Set("AccentTextFillColorTertiaryBrush",AccentPalette.ForSurface(fillShade,light,4.5));
            Set("AccentFillColorSelectedTextBackgroundBrush",accent);
            Set("TextOnAccentFillColorSelectedTextBrush",AccentPalette.OnAccent(accent));
            Set("TextOnAccentFillColorPrimaryBrush",foreground);
            Set("TextOnAccentFillColorSecondaryBrush",Color.FromArgb(220,foreground.R,foreground.G,foreground.B));
        }
        screenQrWindow?.ApplyLauncherTheme();
    }

    private SplitButton AccentPicker()
    {
        string Caption() => string.IsNullOrEmpty(profile.AccentColor)
            ? LocalText.Label("跟随系统") : "#"+profile.AccentColor;
        var caption=Text(Caption());
        void Change(string hex)
        {
            profile.AccentColor=hex;
            ApplyAccent();
            caption.Text=Caption();
            Save();
        }
        var choice=SplitAction("主题强调色",async ()=>
        {
            var picker=new ColorPicker { Color=AccentColor, IsAlphaEnabled=false };
            if (await Dialog(LocalText.Label("主题强调色"),new ScrollViewer {Content=picker,MaxHeight=390},"保存"))
                Change($"{picker.Color.R:X2}{picker.Color.G:X2}{picker.Color.B:X2}");
        },("跟随系统",()=>Guard(()=>Change(""))));
        choice.Content=Line(8,new Border { Background=accentPreview, Width=18, Height=18, CornerRadius=new CornerRadius(9) },caption);
        return choice;
    }
}
