using Windows.UI;
using Windows.UI.ViewManagement;

namespace GenshinValhalla;

public sealed partial class MainWindow
{
    private readonly UISettings systemColors = new();
    private Controls.ColorPickerButton? activeAccentPicker;
    internal Color AccentColor { get; private set; }

    private void ConfigureAccent()
    {
        ApplyAccent();
        systemColors.ColorValuesChanged += SystemColorChanged;
    }

    private void SystemColorChanged(UISettings sender, object args) =>
        DispatcherQueue.TryEnqueue(() => { if (!IsExiting) ApplyAccent(); });

    private void ApplyAccent()
    {
        bool custom=AccentPalette.TryParse(profile.AccentColor,out var accent);
        if (!custom) accent=systemColors.GetColorValue(UIColorType.Accent);
        AccentColor=accent;
        activeAccentPicker?.SetColor(accent,!custom);
        LaunchButtonOverlayBorder.Background=new SolidColorBrush(Color.FromArgb((byte)(accent.A*.4),accent.R,accent.G,accent.B));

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
            var selection=accent.A==255 ? accent : AccentPalette.ForSurface(accent,light,3);
            Set("AccentFillColorSelectedTextBackgroundBrush",selection);
            Set("TextOnAccentFillColorSelectedTextBrush",AccentPalette.OnAccent(selection));
            Set("TextOnAccentFillColorPrimaryBrush",foreground);
            Set("TextOnAccentFillColorSecondaryBrush",Color.FromArgb(220,foreground.R,foreground.G,foreground.B));
        }
        screenQrWindow?.ApplyLauncherTheme();
    }

    private StackPanel AccentPicker()
    {
        var picker=activeAccentPicker=new Controls.ColorPickerButton();
        var reset=new Button { Content=LocalText.Label("跟随系统"), MinHeight=38 };
        reset.IsEnabled=AccentPalette.TryParse(profile.AccentColor,out _);
        picker.SetColor(AccentColor,!reset.IsEnabled);
        void Change(string hex)
        {
            if (hex==profile.AccentColor) return;
            profile.AccentColor=hex;
            reset.IsEnabled=hex.Length>0;
            ApplyAccent();
            Save();
        }
        picker.ColorPicked+=color=>Change(AccentPalette.Hex(color));
        reset.Click+=(_,_)=>Change("");
        var row=Setting("主题强调色",Line(8,picker,reset),"用于启动按钮、选中项和开关等控件。","\uF595");
        return Stack(0,row,picker.Presets);
    }
}
