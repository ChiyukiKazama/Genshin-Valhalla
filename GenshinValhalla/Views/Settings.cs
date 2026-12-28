using Microsoft.Win32;
using Microsoft.Web.WebView2.Core;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Media.Core;
using GenshinValhalla.Services.Mcp;

namespace GenshinValhalla;

public sealed partial class MainWindow
{
    private LocalMcp? mcp;
    private DispatcherTimer? slideshow;

    private void ApplyMcp()
    {
        mcp?.Dispose();
        mcp = null;
        if (!profile.LocalMcp) return;
        try { mcp = new(HandleLocalTool); mcp.Start(); }
        catch { mcp = null; profile.LocalMcp=false; throw; }
    }

    private void StopWallpaper()
    {
        slideshow?.Stop();
        slideshow = null;
        Movie.Visibility=Visibility.Collapsed;
        Movie.MediaPlayer?.Pause();
        Movie.Source = null;
        Wallpaper.Source = null;
    }

    private static IEnumerable<string> BackgroundImages(string folder) =>
        Directory.EnumerateFiles(folder).Where(p => Path.GetExtension(p).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".bmp");

    private void ApplyLook()
    {
        Root.RequestedTheme = (ElementTheme)profile.Theme;
        if (maintenanceWindow?.Content is FrameworkElement maintenancePage) maintenancePage.RequestedTheme=Root.RequestedTheme;
        if (noteWindow?.Content is FrameworkElement note) note.RequestedTheme=Root.RequestedTheme;
        if (signWindow?.Content is FrameworkElement sign) sign.RequestedTheme=Root.RequestedTheme;
        if (calendarWindow?.Content is FrameworkElement calendar) calendar.RequestedTheme=Root.RequestedTheme;
        SystemBackdrop = profile.Backdrop switch { 1 => new MicaBackdrop(), 2 => new DesktopAcrylicBackdrop(), _ => null };
        StopWallpaper();
        UpdateChrome();
        Movie.Opacity = Wallpaper.Opacity = profile.Opacity / 100d;
        if (!Directory.Exists(profile.Background) && !File.Exists(profile.Background))
        {
            if (!profile.PlainHome)
            {
                Wallpaper.Opacity=1;
                Wallpaper.Source=new BitmapImage(new Uri("ms-appx:///Assets/bg.png")) { DecodePixelWidth=2304 };
            }
            return;
        }
        if (Directory.Exists(profile.Background))
        {
            var images = BackgroundImages(profile.Background).ToArray();
            if (images.Length == 0) throw new InvalidOperationException("轮播文件夹中没有 JPG、PNG 或 BMP 图片。");
            int index = 0;
            void Next() => Wallpaper.Source = new BitmapImage(new Uri(images[index++ % images.Length]));
            Next();
            if (images.Length == 1) return;
            slideshow = new DispatcherTimer { Interval = TimeSpan.FromSeconds(45) };
            slideshow.Tick += (_,_) => Next();
            slideshow.Start();
        }
        else if (File.Exists(profile.Background))
        {
            var uri = new Uri(profile.Background);
            if (Path.GetExtension(profile.Background).ToLowerInvariant() is ".mp4" or ".webm")
            {
                Movie.Visibility=Visibility.Visible;
                Movie.Source = MediaSource.CreateFromUri(uri);
                Movie.MediaPlayer.IsMuted = Movie.MediaPlayer.IsLoopingEnabled = true;
                Movie.MediaPlayer.Play();
            }
            else Wallpaper.Source = new BitmapImage(uri);
        }
    }

    private readonly Dictionary<string,FrameworkElement> settingAnchors=[];
    private ComboBox? sidebarChoice;
    private bool movingToSection;
    private double? sectionOffset;
    private string? activeSection;
    private void FitSettingsPane()
    {
        if (page!=4) return;
        bool wide=Workspace.ActualWidth>=868;
        SettingsNavigationView.Width=wide ? 248 : 48;
        SettingsNavigationView.IsPaneOpen=wide;
        ContentHost.Margin=wide ? new Thickness(32,20,26,0) : new Thickness(16,16,10,0);
    }

    private void SyncSection()
    {
        if (page!=4 || movingToSection || Scroll.ViewportHeight<=0) return;
        if (sectionOffset is double offset && Math.Abs(offset-Scroll.VerticalOffset)<2) return;
        sectionOffset=null;
        NavigationViewItem? current=null;
        foreach (var item in SettingsNavigationView.MenuItems.OfType<NavigationViewItem>())
        {
            if (item.Tag is not string key || !settingAnchors.TryGetValue(key,out var block)) continue;
            if (block.TransformToVisual(Body).TransformPoint(default).Y>Scroll.VerticalOffset+42 && current!=null) break;
            current=item;
        }
        if (current!=null) activeSection=current.Tag as string;
        if (current!=null && !ReferenceEquals(current,SettingsNavigationView.SelectedItem))
            SettingsNavigationView.SelectedItem=current;
    }

    private void RevealSection(string title, FrameworkElement? row=null)
    {
        if (page!=4 || !settingAnchors.TryGetValue(title,out var block)) return;
        activeSection=title;
        movingToSection=true;
        try
        {
            Scroll.UpdateLayout();
            var y=(row ?? block).TransformToVisual(Body).TransformPoint(default).Y;
            double offset=row!=null ? y-Scroll.ViewportHeight*.2 : title=="外观与语言" ? 0 : y-6;
            sectionOffset=Math.Clamp(offset,0,Scroll.ScrollableHeight);
            Scroll.ChangeView(null,sectionOffset,null,true);
            SettingsNavigationView.SelectedItem=SettingsNavigationView.MenuItems.OfType<NavigationViewItem>()
                .FirstOrDefault(item=>item.Tag as string==title);
            if (SettingsNavigationView.SelectedItem is NavigationViewItem nav) nav.StartBringIntoView(new BringIntoViewOptions {VerticalAlignmentRatio=.5,AnimationDesired=false});
        }
        finally { movingToSection=false; }
    }

    private void SettingsPage()
    {
        FitSettingsPane();
        var search=SettingsSearch();
        var bar=new Border { Width=4,Height=24,CornerRadius=new CornerRadius(2),Style=StyleFor("AccentBarStyle") };
        var title=new TextBlock { Text=LocalText.Label("设置中心"),Style=(Style)Application.Current.Resources["TitleTextBlockStyle"] };
        var top=Pair(Line(12,bar,title),search);
        top.SizeChanged+=(_,e)=>search.Width=Math.Clamp(e.NewSize.Width-153,124,320);
        var head=Glass(top,0);
        head.Padding=new Thickness(24,14,24,14);
        head.Margin=new Thickness(0,0,6,20);
        Toolbar.Children.Add(head);
        AppearanceOptions();
        LayoutOptions();
        LaunchOptions();
        FpsPage();
        Card("米游社",
            Setting("米游社账号",ButtonFor("管理账号",AccountMenu),"登录、切换角色或退出账号。","\uE8FC"),
            SwitchRow("Account_SyncAvatarPendant".GetLocalized(),"",profile.ShowAvatarPendant,SetPendant,"\uE77B"),
            Setting("签到项目",ButtonFor("选择项目",CheckinOptions),"为当前账号选择游戏和社区。","\uF21C"),
            SwitchRow("批量签到","仅包括在账号设置中勾选的账号。",profile.BatchCheckin,v=> { profile.BatchCheckin=v; RefreshSignDetails(); },"\uEC92"),
            SwitchRow("启动时自动签到","已登录时按所选项目执行一次。",profile.AutoCheckin,v=>profile.AutoCheckin=v,"\uF0A8"),
            SwitchRow("启动时刷新实时便笺","进程启动时刷新一次，断网保留上次结果。",profile.AutoNote,v=>profile.AutoNote=v,"\uF56B"),
            Setting("实时便笺",Click("打开便笺窗口",OpenNote),"查看最近一次刷新结果。","\uF56B"));
        const string run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        using var key = Registry.CurrentUser.OpenSubKey(run);
        Card("启动与托盘",
            SwitchRow("登录 Windows 时启动","",key?.GetValue("GenshinValhalla") != null, enabled =>
            {
                using var writable = Registry.CurrentUser.CreateSubKey(run);
                if (enabled) writable.SetValue("GenshinValhalla","\"" + Environment.ProcessPath + "\"");
                else writable.DeleteValue("GenshinValhalla",false);
            },"\uF60E"),
            SwitchRow("关闭窗口时收进托盘","",profile.MinimizeToTray,v=>profile.MinimizeToTray=v,"\uF165"),
            SwitchRow("托盘通知","",profile.Notifications,v=>profile.Notifications=v,"\uF114"),
            SwitchRow("游戏启动提示音","",profile.Sound,v=>profile.Sound=v,"\uEB42"),
            Setting("提示音文件",SplitAction("选择文件",async ()=>
            {
                if (await Pick(".wav") is not string file) return;
                profile.SoundPath=file; profile.Sound=true; Save(); Render();
            },("恢复系统提示音",()=>Guard(()=>{ profile.SoundPath=""; Save(); Render(); }))),
                profile.SoundPath.Length==0 ? "系统提示音" : Path.GetFileName(profile.SoundPath),"\uEB42"),
            Setting("退出启动器",Click("退出",ExitLauncher),"关闭窗口并移除托盘图标。","\uF609"));
        Card("系统资源",
            Setting("启动器进程优先级",Choice("",["正常","低于正常","高于正常"],profile.Priority,i=> { profile.Priority=i; ApplyPriority(); }),glyph:"\uED9B"),
            SwitchRow("最小化时释放工作集","仅作用于启动器。",profile.TrimWhenHidden,v=>profile.TrimWhenHidden=v,"\uF0F0"));
        static string Location(Func<string> read)
        {
            try { return read(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return "目录不可用 · "+e.Message;
            }
        }
        Card("本地存储",
            Setting("本机数据",SplitAction("打开目录",()=>Guard(()=>OpenFolder(AppPaths.Root)),
                ("更改数据位置",()=>ChangeLocation(false))),Location(()=>AppPaths.Root),"\uE65A"),
            Setting("渠道缓存",SplitAction("打开目录",()=>Guard(()=>OpenFolder(AppPaths.ServerCacheDir)),
                ("更改缓存位置",()=>ChangeLocation(true))),Location(()=>AppPaths.ServerCacheDir),"\uF42E"),
            Setting("网页登录缓存",ButtonFor("清理缓存",ClearWebCache),"保留已登录的米游社账号。","\uF201"));
        Card("原神英灵殿",Setting("GenshinValhalla",Text("v"+typeof(App).Assembly.GetName().Version),
            "Windows x64",icon:new Image {
                Source=(SvgImageSource)Root.Resources["AppEmblem"],Width=32,Height=32,Margin=new Thickness(-3,0,7,0)
            }));
        Card("本机 MCP",SwitchRow("允许本机 MCP 访问","http://127.0.0.1:8790/mcp · 修改、控制和读取个人数据需逐次确认。",profile.LocalMcp,
            v => { profile.LocalMcp=v; ApplyMcp(); },"\uE999"));
        // Keep the scroll sections in the same order as their navigation entries.
        int index=0;
        foreach (var item in SettingsNavigationView.MenuItems.OfType<NavigationViewItem>())
        {
            string anchor=(string)item.Tag;
            item.Content=LocalText.Label(anchor.Split(" · ")[0]);
            if (!settingAnchors.TryGetValue(anchor,out var block)) continue;
            Body.Children.Remove(block);
            Body.Children.Insert(index++,block);
            if (anchor=="快捷调帧" && settingAnchors.TryGetValue("帧率档位",out var slots))
            {
                Body.Children.Remove(slots);
                Body.Children.Insert(index++,slots);
            }
        }
        var initial=activeSection ?? sections[4] switch {1=>"首页布局",2=>"米游社",4=>"启动参数",5=>"快捷调帧",
            6=>"背景",7=>"导航侧栏",8=>"启动与托盘",9=>"系统资源",10=>"本地存储",11=>"本机 MCP",_=>"外观与语言"};
        DispatcherQueue.TryEnqueue(()=> { if (head.IsLoaded) RevealSection(initial); });
    }

    private static readonly Dictionary<string,(int Page,int Tab)> SettingLinks=new()
    {
        ["云母 · 亚克力"]=(4,0),["视频 · 轮播"]=(4,6),["宽模式 · 窄模式"]=(4,7),
        ["开机自启动"]=(4,8),["多账号"]=(4,2),
        ["合并更新 · 提前合并 · 强制合并"]=(1,0),
        ["游戏路径 · 版本管理 · 预下载 · 修复 · 更新"]=(1,0),
        ["桌面快捷方式"]=(7,0),
        ["游戏账号 · 切换账号"]=(1,2),["识屏扫码 · 同步米游社头像"]=(6,0),
        ["切换服务器 · 转服 · 渠道"]=(1,0),["安装 · 清理分块缓存"]=(1,3),
        ["主插件 · 快捷键 · UID · 每日委托 · 锻造 · 树脂奖励"]=(5,0),
        ["插件管理 · 添加插件"]=(2,0),
        ["配置预设 · 游戏画质 · 快速预设"]=(5,0),["FPS · 热键"]=(4,5),
        ["祈愿记录 · UIGF · 抽卡"]=(3,1),
        ["系统诊断"]=(3,2),["每日游戏时长"]=(3,3)
    };

    private async Task ChangeLocation(bool cache)
    {
        if (await Folder() is not string folder) return;
        var description=cache ? "后续渠道缓存写入新目录。游戏预下载分块位置不变。"
            : "将设置、加密账号、祈愿存档及更新进度复制到新目录并切换。原有副本保留，网页缓存和插件留在原位置。";
        if (!await Confirm(description+"\n\n"+folder)) return;
        if (badSettings || operation!=null || signing || refreshing || starting)
            throw new InvalidOperationException("请等待当前任务结束并确认设置可用");
        if (!cache) { startupVersionCheck?.Cancel(); profile.Save(); }
        AppPaths.ChangeLocation(folder,cache);
        Render();
        ShowNotice("已切换存储位置",InfoBarSeverity.Success);
    }

    private async Task ClearWebCache()
    {
        if (!Directory.Exists(Storage.PathFor("WebView"))) { ShowNotice("暂无网页登录缓存"); return; }
        if (!await Confirm("清理 WebView2 磁盘缓存？已保存的米游社账号会保留。")) return;
        var browser=new WebView2();
        try
        {
            var environment=await LoginEnvironment();
            await browser.EnsureCoreWebView2Async(environment);
            await browser.CoreWebView2.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.DiskCache);
            ShowNotice("已清理网页登录缓存",InfoBarSeverity.Success);
        }
        finally { browser.Close(); }
    }

    private void LayoutOptions()
    {
        var sidebar = sidebarChoice = Choice("",["窄模式 · 仅图标","宽模式 · 图标和文字"],profile.WideSidebar ? 1 : 0,i => SetSidebar(i==1));
        NavigationOptions(sidebar);
        Card("首页布局",
            SwitchRow("游戏信息","显示区服、版本、运行状态及时长。",!profile.HideGameCard,v=>profile.HideGameCard=!v,"\uF565"),
            SwitchRow("米游社卡片","隐藏后仍可从左下角的账号入口登录。",!profile.HideAccountCard,v=>profile.HideAccountCard=!v,"\uF21C"),
            SwitchRow("快捷操作","在首页右上角显示工具按钮。",!profile.HideQuickActions,v=>profile.HideQuickActions=!v,"\uE945"),
            SwitchRow("小工具","",!profile.HideWidgets,v=>profile.HideWidgets=!v,"\uE6C4"),
            SwitchRow("插件预设","勾选的预设会出现在启动按钮上方。",!profile.HidePresets,v=>profile.HidePresets=!v,"\uE618"));
        Card("签到和实时便笺",SwitchRow("显示签到","",!profile.HideSign,v=>profile.HideSign=!v,"\uF21C"),
            SwitchRow("显示实时便笺","",!profile.HideNote,v=>profile.HideNote=!v,"\uF56B"));
        var selected=HomeFields.Select(field=>field.Key).ToHashSet();
        var options=new List<ToggleSwitch>();
        void LimitSelection()
        {
            foreach (var option in options) option.IsEnabled=option.IsOn || selected.Count<MaxHomeFields;
        }
        Card("便笺项目",NoteFields.Select(field=>
        {
            var toggle=new ToggleSwitch { IsOn=selected.Contains(field.Key) };
            options.Add(toggle);
            toggle.Toggled+=(_,_)=>
            {
                if (toggle.IsOn) selected.Add(field.Key);
                else selected.Remove(field.Key);
                profile.HiddenNoteFields.Clear();
                profile.HiddenNoteFields.AddRange(NoteFields.Select(f=>f.Key).Except(selected));
                LimitSelection();
                UpdateNoteCard();
                Save();
            };
            return (UIElement)Setting(field.Label,toggle,field==NoteFields[0] ? "首页最多显示三项，便笺窗口显示全部。" : "");
        }).ToArray());
        LimitSelection();
        string[] shortcuts=["游戏设置","本地插件","更换背景","首页布局"];
        Card("首页快捷操作",shortcuts.Select(name=>(UIElement)SwitchRow(
            name=="本地插件" ? "选择启动方式" : name,"",!profile.HiddenShortcuts.Contains(name),on=>
            {
                profile.HiddenShortcuts.Remove(name);
                if (!on) profile.HiddenShortcuts.Add(name);
            })).ToArray());
    }

    private void NavigationOptions(ComboBox sidebar)
    {
        var list=Stack(0);
        var rows=new Dictionary<string,(Grid Row,Button Up,Button Down)>();
        void SetShown(string key,bool show)
        {
            profile.HiddenNavigation.Remove(key);
            if (!show) profile.HiddenNavigation.Add(key);
            BuildSidebar();
        }
        void Arrange()
        {
            ApplyNavigationOrder();
            list.Children.Clear();
            foreach (var item in MainNav.MenuItems.OfType<NavigationViewItem>())
            {
                var row=rows[Titles[Array.IndexOf(navigation,item)]];
                row.Up.IsEnabled=list.Children.Count>0;
                row.Down.IsEnabled=list.Children.Count<rows.Count-1;
                row.Up.Opacity=row.Up.IsEnabled ? 1 : .3;
                row.Down.Opacity=row.Down.IsEnabled ? 1 : .3;
                list.Children.Add(row.Row);
            }
        }
        void Move(string key,int step)
        {
            var order=profile.OrderNavigation(defaultNavigation.Select(i=>Titles[i]));
            int from=Array.IndexOf(order,key),to=from+step;
            if (to<0 || to>=order.Length) return;
            (order[from],order[to])=(order[to],order[from]);
            profile.NavigationOrder=[..order];
            Arrange();
            Save();
        }
        foreach (int i in defaultNavigation)
        {
            string key=Titles[i],title=PageTitles[i];
            Button Arrow(string name,string glyph,int step)
            {
                var button=new Button { Content=Icon(glyph,13),Width=32,Height=32,Padding=new Thickness(0),
                    Style=(Style)Application.Current.Resources["SubtleButtonStyle"] };
                Describe(button,LocalText.Label(name)+" · "+LocalText.Label(title));
                button.Click+=async (_,_)=>await Guard(()=>Move(key,step));
                return button;
            }
            var up=Arrow("上移","\uE70E",-1);
            var down=Arrow("下移","\uE70D",1);
            var toggle=ToggleFor(i==0 || !profile.HiddenNavigation.Contains(key),on=>SetShown(key,on));
            toggle.IsEnabled=i!=0;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle,LocalText.Label(title));
            var row=Setting(title,Line(8,up,down,toggle),glyph:(navigation[i].Icon as FontIcon)?.Glyph ?? "\uF386");
            row.Padding=new Thickness(10,2,10,2);
            rows.Add(key,(row,up,down));
        }
        Arrange();
        Card("导航侧栏",Setting("导航显示方式",sidebar,"也可以点击左上角菜单切换。","\uF4E1"),
            Setting("入口顺序",Click("恢复默认顺序",()=> { profile.NavigationOrder=[]; Arrange(); Save(); }),
                "主页始终显示，设置中心固定在底部。",icon:new SymbolIcon(Symbol.Sort) { Margin=new Thickness(2,0,14,0) }),
            list,SwitchRow("米游社头像","",!profile.HiddenNavigation.Contains("账号"),on=>SetShown("账号",on),"\uF5BD"));
    }

    private void AppearanceOptions()
    {
        string[] languages=["zh-cn","zh-tw","en-us","ja-jp","ko-kr","de-de","es-es","es-mx","fr-fr","hi-in","id-id","it-it","pt-br","ru-ru","vi-vn"];
        string[] names=["简体中文","繁體中文","English","日本語","한국어","Deutsch","Español","Español (México)","Français","हिन्दी","Indonesia","Italiano","Português","Русский","Tiếng Việt"];
        var themes=new StackPanel { Style=StyleFor("RowSubPanelStyle"), Orientation=Orientation.Horizontal,Spacing=20 };
        foreach (var (name,value) in new[]{("浅色",1),("深色",2),("跟随系统",0)})
        {
            var radio=new RadioButton { Content=LocalText.Label(name), GroupName="AppTheme", IsChecked=profile.Theme==value, MinWidth=0 };
            radio.Checked+=async (_,_)=>await Guard(()=>{ profile.Theme=value; ApplyLook(); Save(); });
            themes.Children.Add(radio);
        }
        var appearance=Stack(0,Setting("应用主题",new Grid(),"选择启动器的浅色或深色外观。","\uE452"),themes);
        Card("外观与语言",appearance,AccentPicker(),
            Setting("窗口材质",Choice("",["关闭","云母","亚克力"],profile.Backdrop,i=>{profile.Backdrop=i; ApplyLook();}),
                "控制窗口背景的透明效果。","\uEF26"),
            Setting("界面语言",Choice("",names,Array.IndexOf(languages,profile.Language),i=>
                { profile.Language=languages[i]; LocalText.SetLanguage(profile.Language); BuildSidebar(); Render(); }),
                "部分选项使用简体中文。","\uF4F3"));
        var alpha=new Slider { Minimum=0,Maximum=100,Value=profile.Opacity,Width=168,IsEnabled=profile.Background.Length>0 };
        alpha.ValueChanged += (_,e) => { profile.Opacity=(int)e.NewValue; Movie.Opacity=Wallpaper.Opacity=e.NewValue/100; };
        alpha.LostFocus += (_,_) => Save();
        var label=profile.Background.Length>0 ? profile.Background : profile.PlainHome ? "纯色背景" : "内置背景";
        var background=Options("更换背景",
            ("本地图片或视频",async ()=>
            {
                if (await Pick(".jpg",".jpeg",".png",".bmp",".mp4",".webm") is string p) SetBackground(p);
            }),
            ("轮播文件夹",async ()=>{ if (await Folder() is string p) SetBackground(p); }),
            ("内置背景",()=>Guard(()=>SetBackground(""))),
            ("纯色",()=>Guard(()=>SetBackground("",true))));
        Card("背景",Setting("背景来源",background,label,"\uF488"),
            Setting("自定义背景不透明度",alpha,"选择本地文件后可调整。","\uF2BD"));
    }

    private void SetBackground(string path,bool plain=false)
    {
        if (Directory.Exists(path) && !BackgroundImages(path).Any())
            throw new InvalidOperationException("轮播文件夹中没有 JPG、PNG 或 BMP 图片，已保留原背景。");
        profile.PlainHome=plain;
        profile.Background=path;
        Save();
        ApplyLook();
        Render();
    }
}
