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

    private void ApplyLook()
    {
        Root.RequestedTheme = (ElementTheme)profile.Theme;
        if (noteWindow?.Content is FrameworkElement note) note.RequestedTheme=Root.RequestedTheme;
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
            var images = Directory.EnumerateFiles(profile.Background)
                .Where(p => Path.GetExtension(p).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".bmp").ToArray();
            if (images.Length == 0) return;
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

    private void RevealSection(string title)
    {
        if (page!=4 || !settingAnchors.TryGetValue(title,out var block)) return;
        activeSection=title;
        movingToSection=true;
        try
        {
            Scroll.UpdateLayout();
            var y=block.TransformToVisual(Body).TransformPoint(default).Y;
            sectionOffset=Math.Clamp(title=="外观与语言" ? 0 : y-6,0,Scroll.ScrollableHeight);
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
        var search=new AutoSuggestBox {PlaceholderText="搜索设置", QueryIcon=Icon("\uE721",14),
            Width=320,Height=36,CornerRadius=new CornerRadius(8),VerticalAlignment=VerticalAlignment.Center };
        search.TextChanged+=(_,e)=>
        {
            if (e.Reason!=AutoSuggestionBoxTextChangeReason.UserInput) return;
            search.ItemsSource=SettingLinks.Keys.Where(x=>x.Contains(search.Text.Trim(),StringComparison.OrdinalIgnoreCase)).ToArray();
        };
        search.QuerySubmitted+=(_,e)=>
        {
            if (string.IsNullOrWhiteSpace(e.QueryText)) return;
            var result=SettingLinks.FirstOrDefault(p=>p.Key==e.ChosenSuggestion as string ||
                e.ChosenSuggestion==null && p.Key.Contains(e.QueryText.Trim(),StringComparison.OrdinalIgnoreCase));
            if (result.Key==null) { Status.Text="没有找到匹配的设置"; return; }
            if (result.Value.Page!=4) { Navigate(result.Value.Page,result.Value.Tab); return; }
            RevealSection(result.Value.Tab switch
            {
                0=>"外观与语言",1=>"首页布局",2=>"米游社",6=>"背景",7=>"侧栏",
                8=>"启动与托盘",9=>"系统资源",10=>"本地存储",11=>"本机 MCP",12=>"签到和实时便笺",_=>"外观与语言"
            });
        };
        var bar=new Border { Width=4,Height=24,CornerRadius=new CornerRadius(2),
            Background=(Brush)Application.Current.Resources["AccentFillColorDefaultBrush"] };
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
            Setting("签到项目",ButtonFor("选择项目",CheckinOptions),"为当前账号选择游戏和社区。","\uF21C"),
            SwitchRow("批量签到","仅包括在账号设置中勾选的账号。",profile.BatchCheckin,v=>profile.BatchCheckin=v,"\uEC92"),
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
            Setting("退出启动器",Click("退出",()=>
            {
                if (operation != null || starting) throw new InvalidOperationException("请先结束当前任务");
                closing = true;
                Close();
            }),"关闭窗口并移除托盘图标。","\uF609"));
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
            "Windows x64 · 主插件随启动器发布。",icon:new Image {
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
            6=>"背景",7=>"侧栏",8=>"启动与托盘",9=>"系统资源",10=>"本地存储",11=>"本机 MCP",_=>"外观与语言"};
        DispatcherQueue.TryEnqueue(()=> { if (head.IsLoaded) RevealSection(initial); });
    }

    private static readonly Dictionary<string,(int Page,int Tab)> SettingLinks=new()
    {
        ["主题 · 语言 · 云母 · 亚克力 · 窗口材质"]=(4,0),
        ["背景图片 · 视频 · 轮播 · 透明度 · 启动按钮颜色"]=(4,6),
        ["侧栏 · 宽模式 · 窄模式 · 导航 · 图标"]=(4,7),
        ["首页布局 · 游戏信息 · 卡片 · 快捷操作 · 插件预设"]=(4,1),
        ["实时便笺 · 树脂 · 委托 · 派遣 · 洞天宝钱 · 参量质变仪"]=(4,12),
        ["米游社 · 多账号 · 批量签到 · 自动签到 · 启动时刷新"]=(4,2),
        ["开机自启动 · 关闭窗口 · 托盘 · 通知 · 声音 · 提示音"]=(4,8),
        ["进程优先级 · 内存 · 工作集"]=(4,9),["本地数据 · 缓存"]=(4,10),
        ["合并更新 · 提前合并 · 强制合并"]=(1,0),["本机 MCP"]=(4,11),
        ["游戏路径 · 版本管理 · 预下载 · 修复 · 更新"]=(1,0),
        ["启动参数 · 显示器 · 窗口模式 · 分辨率 · HDR"]=(1,1),["桌面快捷方式"]=(7,0),
        ["游戏账号 · 切换账号"]=(1,2),
        ["安装 · 转服 · 渠道"]=(1,3),
        ["主插件 · 快捷键 · UID · 每日委托 · 锻造 · 树脂奖励 · 手柄"]=(5,0),
        ["配置预设 · 游戏画质 · 快速预设"]=(5,0),["快捷调帧 · FPS · 热键"]=(2,2),
        ["祈愿记录 · UIGF · 抽卡"]=(3,1),
        ["系统诊断"]=(3,2),["每日游戏时长"]=(3,3)
    };

    private Windows.UI.Color LaunchColor => profile.LaunchColor.Length==6 &&
        uint.TryParse(profile.LaunchColor,System.Globalization.NumberStyles.HexNumber,null,out var rgb)
        ? Windows.UI.Color.FromArgb(255,(byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb)
        : Windows.UI.Color.FromArgb(255,0,120,215);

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
        Status.Text="已切换存储位置";
    }

    private async Task ClearWebCache()
    {
        if (!Directory.Exists(Storage.PathFor("WebView"))) { Status.Text="暂无网页登录缓存"; return; }
        if (!await Confirm("清理 WebView2 磁盘缓存？已保存的米游社账号会保留。")) return;
        var browser=new WebView2();
        try
        {
            var environment=await LoginEnvironment();
            await browser.EnsureCoreWebView2Async(environment);
            await browser.CoreWebView2.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.DiskCache);
            Status.Text="已清理网页登录缓存";
        }
        finally { browser.Close(); }
    }

    private void LayoutOptions()
    {
        var sidebar = sidebarChoice = Choice("",["窄模式 · 仅图标","宽模式 · 图标和文字"],profile.WideSidebar ? 1 : 0,i => SetSidebar(i==1));
        Card("侧栏",Setting("导航显示方式",sidebar,"也可以点击左上角菜单切换。","\uF4E1"));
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
        var entries=SidebarItems.Where(item=>item!=NavMain && item!=NavSettings)
            .Select(item=>Titles[Array.IndexOf(navigation,item)]).Append("账号");
        Card("侧栏入口",Toggles(profile.HiddenNavigation,entries,BuildSidebar));
        Card("首页快捷操作",Toggles(profile.HiddenShortcuts,["游戏设置","本地插件","更换背景","首页布局"],()=>{}));

        UIElement[] Toggles(List<string> hidden,IEnumerable<string> names,Action refresh) =>
            names.Select(name=>(UIElement)SwitchRow(name switch
            {
                "本地插件"=>"选择启动方式","账号"=>"米游社头像",
                _=>Array.IndexOf(Titles,name) is int i && i>=0 ? PageTitles[i] : name
            },"",!hidden.Contains(name),on=>
            {
                hidden.Remove(name);
                if (!on) hidden.Add(name);
                refresh();
            })).ToArray();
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
        Card("外观与语言",appearance,
            Setting("窗口材质",Choice("",["关闭","云母","亚克力"],profile.Backdrop,i=>{profile.Backdrop=i; ApplyLook();}),
                "控制窗口背景的透明效果。","\uEF26"),
            Setting("维护与界面语言",Choice("",names,Array.IndexOf(languages,profile.Language),i=>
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
        var color=SplitAction("选择颜色",async ()=>
        {
            var picker=new ColorPicker { Color=LaunchColor,IsAlphaEnabled=false };
            if (await Dialog("启动按钮颜色",new ScrollViewer {Content=picker,MaxHeight=390},"保存"))
            {
                profile.LaunchColor=$"{picker.Color.R:X2}{picker.Color.G:X2}{picker.Color.B:X2}";
                Save();
                Render();
            }
        },("恢复默认颜色",()=>Guard(()=>{ profile.LaunchColor=""; Save(); Render(); })));
        color.Content=Line(8,new Border {Background=new SolidColorBrush(LaunchColor), Width=18, Height=18, CornerRadius=new CornerRadius(9)},Text("选择颜色"));
        Card("启动按钮",Setting("启动按钮颜色",color,$"#{LaunchColor.R:X2}{LaunchColor.G:X2}{LaunchColor.B:X2}","\uF595"));
    }

    private void SetBackground(string path,bool plain=false)
    {
        profile.PlainHome=plain;
        profile.Background=path;
        Save();
        ApplyLook();
        Render();
    }
}
