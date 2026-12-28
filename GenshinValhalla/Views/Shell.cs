using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Windowing;
using Windows.Graphics;
using Windows.Foundation;

namespace GenshinValhalla;

public sealed partial class MainWindow
{
    private static readonly string[] Titles = ["首页","游戏","插件","工具","设置","注入设置","账户设置","其他功能","帮助文档"];
    private static readonly string[] PageTitles = ["主页","游戏设置","插件管理","工具箱","设置中心","注入设置","账户设置","其他功能","帮助文档"];
    private readonly int[] sections = new int[Titles.Length];
    private NavigationViewItem[] navigation=[];
    private int[] defaultNavigation=[];
    private bool sidebarReady;
    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private void ConfigureShell()
    {
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragSurface);
        VersionText.Text = $"v{typeof(App).Assembly.GetName().Version!.ToString(3)}";
        HideToTray.Click += (_,_) => AppWindow.Hide();
        AppWindow.Changed += (_,args) =>
        {
            if (!profile.TrimWhenHidden || !(args.DidVisibilityChange || args.DidPresenterChange)) return;
            if (AppWindow.IsVisible && AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized }) return;
            using var process=Process.GetCurrentProcess();
            EmptyWorkingSet(process.Handle);
        };
        Root.SizeChanged += (_,_) => UpdateChrome();
        HideToTray.SizeChanged += (_,_) => UpdateChrome();
        Root.ActualThemeChanged += (_,_) => UpdateChrome();
        Root.Loaded += (_,_) =>
        {
            Root.XamlRoot.Changed += (_,_) => UpdateChrome();
            UpdateChrome();
        };
        ConfigureFeedback();

        navigation=SidebarItems.OrderBy(item=>int.Parse((string)item.Tag)).ToArray();
        defaultNavigation=MainNav.MenuItems.OfType<NavigationViewItem>().Select(item=>Array.IndexOf(navigation,item)).ToArray();
        ApplyNavigationOrder();
        foreach (var item in navigation) Motion.Spring(item);
        MainNav.ItemInvoked+=(_,args)=>
        {
            if (args.InvokedItemContainer is not NavigationViewItem item) return;
            var target=Array.IndexOf(navigation,item);
            if (target<0) return;
            if (target==5) { configId="Main"; configFilter="全部"; }
            Navigate(target,0);
        };
        MainNav.RegisterPropertyChangedCallback(NavigationView.IsPaneOpenProperty,(_,_)=>PaneChanged());
        AccountNavButton.Click+=async (_,_)=>await GuardAsync(AccountMenu);
        SettingsNavigationView.ItemInvoked+=(_,e)=>
        {
            if (e.InvokedItemContainer?.Tag is string title) RevealSection(title);
        };
        Scroll.ViewChanged+=(_,_)=>SyncSection();
        Workspace.SizeChanged+=(_,e)=>
        {
            Workspace.Clip=new RectangleGeometry { Rect=new Rect(0,0,e.NewSize.Width,e.NewSize.Height) };
            FitSettingsPane();
        };
        BuildSidebar();
        Root.Loaded+=(_,_)=> { SetSidebar(profile.WideSidebar); sidebarReady=true; EnterPage(); };
    }

    private void PaneChanged()
    {
        if (sidebarReady && profile.WideSidebar!=MainNav.IsPaneOpen)
        {
            profile.WideSidebar=MainNav.IsPaneOpen;
            Save();
            if (sidebarChoice!=null) sidebarChoice.SelectedIndex=profile.WideSidebar ? 1 : 0;
        }
        UpdatePaneCaption();
    }

    private void SetSidebar(bool wide)
    {
        profile.WideSidebar=wide;
        MainNav.IsPaneOpen=wide;
        UpdatePaneCaption();
    }

    private void UpdatePaneCaption()
    {
        AccountNavText.Visibility=Show(MainNav.IsPaneOpen);
        TitleStrip.Margin=new Thickness((MainNav.IsPaneOpen ? MainNav.OpenPaneLength : MainNav.CompactPaneLength)+20,0,0,0);
        UpdateChrome();
    }

    private void UpdateAccountFooter()
    {
        var nickname=session?.Current?.Nickname ?? session?.Display ?? "未登录";
        AccountNavText.Text=nickname;
        AccountAvatar.DisplayName=session==null ? "" : nickname;
        Describe(AccountNavButton,session==null ? "登录米游社" : "管理账号与角色");
    }

    private IEnumerable<NavigationViewItem> SidebarItems =>
        MainNav.MenuItems.Concat(MainNav.FooterMenuItems).OfType<NavigationViewItem>();

    private void ApplyNavigationOrder()
    {
        // Tags identify destinations. The XAML order also supplies defaults for newly added pages.
        var order=profile.OrderNavigation(defaultNavigation.Select(i=>Titles[i]));
        for (int i=0;i<order.Length;i++)
        {
            var item=navigation[Array.IndexOf(Titles,order[i])];
            int index=MainNav.MenuItems.IndexOf(item);
            if (index==i) continue;
            MainNav.MenuItems.RemoveAt(index);
            MainNav.MenuItems.Insert(i,item);
        }
    }

    private void BuildSidebar()
    {
        var measure=Text("");
        measure.TextWrapping=TextWrapping.NoWrap;
        measure.FontFamily=(FontFamily)Application.Current.Resources["AppGlobalFont"];
        double paneWidth=150;
        for (int i=0;i<navigation.Length;i++)
        {
            var label=LocalText.Label(PageTitles[i]);
            measure.Text=label;
            measure.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
            paneWidth=Math.Max(paneWidth,Math.Ceiling(measure.DesiredSize.Width)+82);
            var item=navigation[i];
            item.Content=label;
            item.Visibility=Show(i is 0 or 4 || !profile.HiddenNavigation.Contains(Titles[i]));
            Describe(item,label);
        }
        MainNav.OpenPaneLength=Math.Min(paneWidth,272);
        WidgetsTitle.Text=LocalText.Label("小工具");
        Describe(WidgetWishes,"祈愿记录");
        Describe(WidgetDiagnostics,"系统诊断");
        Describe(WidgetTools,"工具箱");
        PresetsTitle.Text=LocalText.Label("快速预设");
        Describe(Dismiss,LocalText.Label("关闭提示"));
        Cancel.Content=LocalText.Label("取消任务");
        Describe(EditPresets,"管理预设");
        UpdatePredownloadButton();
        Describe(ListViewModeButton,"列表视图");
        Describe(GridViewModeButton,"网格视图");
        RefreshPlugins.Label=LocalText.Label("刷新");
        SortPlugins.Label=LocalText.Label("排序");
        AccountFooter.Visibility=Show(!profile.HiddenNavigation.Contains("账号"));
        UpdateAccountFooter();
        UpdatePaneCaption();
    }

    private void UpdateChrome()
    {
        if (Root.XamlRoot is null || Root.ActualWidth <= 0) return;
        var scale=Root.XamlRoot.RasterizationScale;
        var bar=AppWindow.TitleBar;
        var inset=Math.Max(138,bar.RightInset/scale);
        if (Math.Abs(CaptionSpace.Width-inset) > 0.1) CaptionSpace.Width=inset;
        bool dark = (page == 0 && !profile.PlainHome && profile.Background.Length == 0)
            || Root.ActualTheme == ElementTheme.Dark;
        HideToTray.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        var ink = dark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
        bar.ButtonForegroundColor=ink;
        bar.ButtonInactiveForegroundColor=ink;
        bar.ButtonBackgroundColor=Microsoft.UI.Colors.Transparent;
        bar.ButtonInactiveBackgroundColor=Microsoft.UI.Colors.Transparent;
        var origin=HideToTray.TransformToVisual(Root).TransformPoint(new Point(0,0));
        InputNonClientPointerSource.GetForWindowId(AppWindow.Id).SetRegionRects(NonClientRegionKind.Passthrough,
            [new RectInt32((int)(origin.X*scale),(int)(origin.Y*scale),
                (int)Math.Ceiling(HideToTray.ActualWidth*scale),(int)Math.Ceiling(HideToTray.ActualHeight*scale))]);
    }

    private void Navigate(int target,int? tab=null,bool immediate=false)
    {
        if (target==1 && tab==2) { target=6; tab=0; }
        if (target==1 && tab==1) { target=4; tab=4; }
        if (target==2 && tab==2) { target=4; tab=5; }
        ChangePage(target,immediate,() =>
        {
            activeSection=null;
            page=target;
            if (tab.HasValue) sections[target]=tab.Value;
            Render();
            if (target is 0 or 1) _ = GuardAsync(() => home.RefreshAsync(profile));
            if (target==5) _ = GuardAsync(() => home.RefreshGameStatusAsync(profile));
        });
    }

    private void BackTo(string title,int target,int tab)
    {
        var back=SymbolButton(title,"\uE72B",()=>Guard(()=>Navigate(target,tab)));
        back.Style=(Style)Application.Current.Resources["SubtleButtonStyle"];
        Tabs.Children.Add(back);
    }

    private Style StyleFor(string name) => (Style)Root.Resources[name];

    private static FontIcon Icon(string glyph,double size=16) => new() { Glyph=glyph,FontSize=size };

    private static void Describe(FrameworkElement element,string name)
    {
        ToolTipService.SetToolTip(element,LocalText.Label(name));
        AutomationProperties.SetName(element,name);
    }

    private static StackPanel Line(double spacing,params UIElement[] items)
    {
        var line=new StackPanel { Orientation=Orientation.Horizontal,Spacing=spacing,VerticalAlignment=VerticalAlignment.Center };
        foreach (var item in items) line.Children.Add(item);
        return line;
    }

    private static StackPanel Stack(double spacing,params UIElement[] items)
    {
        var stack=new StackPanel { Spacing=spacing };
        foreach (var item in items) stack.Children.Add(item);
        return stack;
    }

    private static Grid Pair(FrameworkElement left,FrameworkElement right,bool stretchRight=false)
    {
        var grid = new Grid { ColumnSpacing=12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width=stretchRight ? GridLength.Auto : new GridLength(1,GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width=stretchRight ? new GridLength(1,GridUnitType.Star) : GridLength.Auto });
        Grid.SetColumn(right,1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }

    private static TextBlock Muted(string text)
    {
        var label=Text(text,13);
        label.Opacity=.73;
        return label;
    }

    private Border Glass(UIElement child, double padding=16, double radius=14) => new()
    {
        Style=StyleFor("PanelStyle"), Padding=new Thickness(padding), CornerRadius=new CornerRadius(radius), Child=child,
        Shadow=new ThemeShadow(), Translation=new System.Numerics.Vector3(0,0,32)
    };

    private Button GlyphButton(string tip,string glyph,Func<Task> action,double size=34)
    {
        var button=ButtonFor(tip,action);
        button.Style=(Style)Application.Current.Resources["SubtleButtonStyle"];
        button.Content=Icon(glyph,17);
        button.Width=button.Height=size;
        button.CornerRadius=new CornerRadius(size/2);
        button.Padding=new Thickness(0);
        Describe(button,tip);
        return button;
    }

    private Button SymbolButton(string label,string glyph,Func<Task> action,bool accent=false)
    {
        var button=ButtonFor(label,action,accent);
        button.Content=Line(7,Icon(glyph,14),Text(LocalText.Label(label)));
        AutomationProperties.SetName(button,label);
        return button;
    }

    private MenuFlyout Menu(params (string Title, Func<Task> Run)[] entries)
    {
        var flyout = new MenuFlyout();
        foreach (var (title, run) in entries)
        {
            var item = new MenuFlyoutItem { Text=LocalText.Label(title) };
            item.Click += async (_,_) => await GuardAsync(run);
            flyout.Items.Add(item);
        }
        return flyout;
    }

    private DropDownButton Options(string title, params (string Title, Func<Task> Run)[] entries) =>
        new() { Content=LocalText.Label(title), Flyout=Menu(entries), VerticalAlignment=VerticalAlignment.Center };

    private SplitButton SplitAction(string title, Func<Task> run, params (string Title, Func<Task> Run)[] entries)
    {
        var control = new SplitButton { Content=LocalText.Label(title), Flyout=Menu(entries) };
        AutomationProperties.SetName(control,title);
        control.Click += async (_,_) => await GuardAsync(run);
        return control;
    }

    private Grid Setting(string title, FrameworkElement control, string detail="", string glyph="\uF386",TextBlock? status=null,
        FrameworkElement? icon=null)
    {
        var label=new TextBlock { Text=LocalText.Label(title),Style=StyleFor("RowTitleStyle") };
        var text=new StackPanel { Style=StyleFor("RowTextStyle") };
        text.Children.Add(label);
        if (detail.Length>0)
        {
            var caption=new TextBlock { Text=LocalText.Label(detail),Style=StyleFor("RowCaptionStyle") };
            text.Children.Add(caption);
        }
        if (status!=null)
        {
            status.FontSize=13;
            status.Opacity=.78;
            text.Children.Add(status);
        }
        icon ??= new FontIcon { Style=StyleFor("RowIconStyle"),Glyph=glyph };
        var lead=Pair(icon,text,true);
        lead.ColumnSpacing=0;
        var rowStyle=control switch
        {
            ToggleSwitch => "RowToggleStyle",
            ComboBox => "RowComboBoxStyle",
            TextBox => "RowTextBoxStyle",
            NumberBox => "RowNumberBoxStyle",
            Button { Style:null } => "RowButtonStyle",
            _ => null
        };
        if (rowStyle!=null) control.Style=StyleFor(rowStyle);
        control.VerticalAlignment=VerticalAlignment.Center;
        if (control is ComboBox or TextBox or Slider or ToggleSwitch)
            AutomationProperties.SetName(control,title);
        if (control is ComboBox box)
        {
            box.MaxWidth=240;
            box.MinWidth=200;
        }
        var row=Pair(lead,control);
        if (rowStyle!=null) row.ColumnSpacing=0;
        row.Style=StyleFor("SettingsRowStyle");
        if (page==4) row.Tag=title;
        return row;
    }

    private ToggleSwitch ToggleFor(bool enabled,Action<bool> changed)
    {
        var toggle=new ToggleSwitch { IsOn=enabled,OnContent="",OffContent="",MinWidth=0,Width=48 };
        toggle.Toggled += async (_,_) => await Guard(() =>
        {
            if (toggle.IsOn==enabled) return;
            try { changed(toggle.IsOn); }
            catch { toggle.IsOn=enabled; throw; }
            enabled=toggle.IsOn;
            Save();
        });
        return toggle;
    }

    private FrameworkElement SwitchRow(string title,string detail,bool enabled,Action<bool> changed,string glyph="\uF560") =>
        Setting(title,ToggleFor(enabled,changed),detail,glyph);

    private static string SectionIcon(string title) => title switch
    {
        "游戏目录" or "原神" => "\uE8B7",
        "启动参数" => "\uE9D9",
        "版本管理" or "安装与转换" => "\uE896",
        "本机游戏账号" or "米游社" => "\uE77B",
        "外观与语言" or "背景" => "\uE790",
        "导航侧栏" => "\uE700",
        "游戏维护" => "\uE90F",
        "首页布局" => "\uE8A9",
        "插件预设" => "\uE8F1",
        "本地插件库" => "\uEA86",
        "系统诊断" or "硬件信息" => "\uE9D9",
        "系统资源" => "\uE950",
        "本地祈愿记录" or "抽卡分析" => "\uE9D2",
        "启动与托盘" => "\uE768",
        _ => "\uE946"
    };
}

// Measure against the actual content width. Actions wrap as units, including on high-DPI displays.
public sealed class ActionRows : Panel
{
    public double ColumnGap { get; set; } = 9;
    public double RowGap { get; set; } = 9;
    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children) child.Measure(new Size(availableSize.Width,double.PositiveInfinity));
        return Place(availableSize.Width,false);
    }
    protected override Size ArrangeOverride(Size finalSize)
    {
        Place(finalSize.Width,true);
        return finalSize;
    }
    private Size Place(double width,bool arrange)
    {
        double x=0,y=0,height=0,widest=0;
        foreach (var child in Children.Where(c => c.Visibility==Visibility.Visible))
        {
            var size=child.DesiredSize;
            if (x>0 && x+size.Width>width+.5) { x=0; y+=height+RowGap; height=0; }
            if (arrange) child.Arrange(new Rect(x,y,size.Width,size.Height));
            widest=Math.Max(widest,x+size.Width);
            x+=size.Width+ColumnGap;
            height=Math.Max(height,size.Height);
        }
        return new Size(widest,y+height);
    }
}
