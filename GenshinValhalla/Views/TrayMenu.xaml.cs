using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls.Primitives;
using System.Runtime.InteropServices;
using Windows.Graphics;

namespace GenshinValhalla;

public sealed partial class TrayMenu : Window
{
    private readonly TaskCompletionSource loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private Action? updateLaunch;
    internal void RefreshLaunch() => updateLaunch?.Invoke();

    internal TrayMenu(Func<string> launchLabel,Action launch,Action showMain,Action manageMcp,Action exit)
    {
        InitializeComponent();
        // A tray-only launch has no visible XAML root. Give the flyout its own invisible anchor.
        AppWindow.IsShownInSwitchers=false;
        var presenter=(OverlappedPresenter)AppWindow.Presenter;
        presenter.IsResizable=presenter.IsMaximizable=presenter.IsMinimizable=false;
        presenter.SetBorderAndTitleBar(false,false);
        presenter.IsAlwaysOnTop=true;
        var hwnd=WindowNative.GetWindowHandle(this);
        const int exStyle=-20, layered=0x80000, toolWindow=0x80;
        SetWindowLongPtrW(hwnd,exStyle,GetWindowLongPtrW(hwnd,exStyle)|layered|toolWindow);
        SetLayeredWindowAttributes(hwnd,0,0,2);

        Add("启动游戏","\uE768",launch,launchLabel);
        Add("显示主界面","\uE80F",showMain);
        Add("MCP管理","\uE713",manageMcp);
        Add("退出","\uE7E8",exit);
        Anchor.Loaded+=(_,_)=>loaded.TrySetResult();
        Closed+=(_,_)=>loaded.TrySetCanceled();
        // Exit can destroy the host before the flyout's closing animation finishes.
        Menu.Closed+=(_,_)=> { if (!Menu.IsOpen) AppWindow?.Hide(); };
    }

    private void Add(string label,string glyph,Action action,Func<string>? dynamicLabel=null)
    {
        var content=new StackPanel { Spacing=3 };
        var icon=new FontIcon { Glyph=glyph,FontSize=20,HorizontalAlignment=HorizontalAlignment.Center };
        content.Children.Add(icon);
        var caption=new TextBlock { Style=(Style)Application.Current.Resources["CaptionTextBlockStyle"],
            TextAlignment=TextAlignment.Center,TextWrapping=TextWrapping.Wrap };
        content.Children.Add(caption);
        var button=new Button { Content=content };
        Grid.SetRow(button,Actions.Children.Count/2);
        Grid.SetColumn(button,Actions.Children.Count%2);
        void Update()
        {
            var text=dynamicLabel?.Invoke() ?? label;
            caption.Text=LocalText.Label(text);
            icon.Glyph=text==label ? glyph : text=="游戏运行中" ? "\uE73E" : "\uE823";
            AutomationProperties.SetName(button,caption.Text);
        }
        if (dynamicLabel!=null) updateLaunch=Update;
        Menu.Opening+=(_,_)=>Update();
        button.Click+=(_,_)=> { Menu.Hide(); action(); };
        Actions.Children.Add(button);
    }

    internal async Task ShowAtIconAsync(Guid icon,ElementTheme theme)
    {
        if (Menu.IsOpen) return;
        Anchor.RequestedTheme=Panel.RequestedTheme=theme;
        AppWindow.MoveAndResize(IconBounds(icon));
        Activate();
        SetForegroundWindow(WindowNative.GetWindowHandle(this));
        // The first layout must finish before XAML can position an out-of-window flyout.
        await loaded.Task;
        if (Menu.IsOpen || !AppWindow.IsVisible) return;
        try { Menu.ShowAt(Anchor,new FlyoutShowOptions { Placement=FlyoutPlacementMode.Auto }); }
        catch { AppWindow.Hide(); throw; }
    }

    private static RectInt32 IconBounds(Guid icon)
    {
        var id=new NotifyIconIdentifier { Size=Marshal.SizeOf<NotifyIconIdentifier>(),Guid=icon };
        if (Shell_NotifyIconGetRect(ref id,out var rect)==0 && rect.Right>rect.Left && rect.Bottom>rect.Top)
            return new(rect.Left,rect.Top,rect.Right-rect.Left,rect.Bottom-rect.Top);
        var cursor=System.Windows.Forms.Cursor.Position;
        return new(cursor.X-12,cursor.Y-12,24,24);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NotifyIconIdentifier { public int Size; public nint Window; public uint Id; public Guid Guid; }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconRect { public int Left,Top,Right,Bottom; }

    [DllImport("shell32.dll")]
    private static extern int Shell_NotifyIconGetRect(ref NotifyIconIdentifier id,out IconRect rect);
    [DllImport("user32.dll")] private static extern nint GetWindowLongPtrW(nint hwnd,int index);
    [DllImport("user32.dll")] private static extern nint SetWindowLongPtrW(nint hwnd,int index,nint value);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(nint hwnd,uint key,byte alpha,uint flags);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
}
