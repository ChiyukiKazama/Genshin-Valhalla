using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.Web.WebView2.Core;
using Microsoft.UI.Xaml.Media.Imaging;
using QRCoder;

namespace GenshinValhalla;

public sealed partial class MainWindow
{
    private bool stopping;
    private long nextLaunchClick;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool MessageBeep(uint type);

    private void ConfigureHome()
    {
        ConfigureAccountCards();
        LaunchParametersButton.Content=LaunchParametersIcon(22);
        LaunchParametersButton.Click+=LaunchParametersClicked;
        GameJump.Click+=(_,_)=>Navigate(1,0);
        LayoutJump.Click+=(_,_)=>Navigate(4,1);
        WidgetWishes.Click+=(_,_)=>Navigate(3,1);
        WidgetDiagnostics.Click+=(_,_)=>Navigate(3,2);
        WidgetTools.Click+=(_,_)=>Navigate(3,0);
        EditPresets.Click+=async (_,_)=>await GuardAsync(ChooseHomePresets);
        var backgrounds=new MenuFlyout();
        foreach (var (title,path,plain) in new[]{("内置背景","",false),("纯色","",true),("图片、视频与轮播","settings",false)})
        {
            var entry=new MenuFlyoutItem {Text=title};
            entry.Click+=async (_,_)=>await Guard(()=> { if (path=="settings") Navigate(4,6); else SetBackground(path,plain); });
            backgrounds.Items.Add(entry);
        }
        BackgroundJump.Flyout=backgrounds;
        Wallpaper.ImageOpened+=(_,_)=>Motion.Play(Motion.Tween(Wallpaper,"Opacity",0,Wallpaper.Opacity,400,
            new CircleEase { EasingMode=EasingMode.EaseOut }));
        foreach (var (button,label) in new[] { (LaunchButton,LaunchLabel), (ConfigLaunchButton,ConfigLaunchLabel) })
        {
            button.Click+=LaunchClicked;
            button.RegisterPropertyChangedCallback(Button.IsPointerOverProperty,(_,_)=>
            {
                if (button==LaunchButton) Motion.Fade(LaunchButtonHoverLayer,button.IsPointerOver ? 1 : 0,200);
                if (home.IsGameRunning && button.IsEnabled) label.Text=RunningLabel(button);
            });
        }
        Activated+=(_,args)=>
        {
            if (args.WindowActivationState==WindowActivationState.Deactivated)
            {
                launchFlyout?.Hide();
                return;
            }
            // Games started outside the launcher have no tracked exit event.
            if (viewReady.Task.IsCompleted && page is 0 or 5)
                _=GuardAsync(()=>home.RefreshGameStatusAsync(profile));
        };
        home.PropertyChanged+=(_,args)=>
        {
            if (args.PropertyName==nameof(home.Offer)) UpdatePredownloadButton();
            if (args.PropertyName==nameof(home.IsGameRunning))
            {
                Motion.Fade(LaunchButtonOverlayBorder,home.IsGameRunning ? 0 : 1,1500);
                UpdateLaunchButtons();
            }
        };
        PredownloadButton.Click+=async (_,_)=>await GuardAsync(async ()=>
        {
            var clicked=home.Offer;
            if (clicked?.Action is not { } action || operation!=null) return;
            if (action==Operation.Merge)
            {
                Navigate(1,0,immediate:true);
                if (clicked.CrossRegion)
                {
                    OpenMaintenanceWindow(CrossRegionTarget);
                    return;
                }
            }
            await Maintain(action);
        });
        Scene.SizeChanged+=(_,_)=>FitHome();
        LaunchButton.SizeChanged+=(_,e)=>
        {
            if (e.NewSize.Height<=0) return;
            LaunchParametersButton.Width=LaunchParametersButton.Height=e.NewSize.Height;
            LaunchParametersButton.CornerRadius=new CornerRadius(e.NewSize.Height/2);
            FitHome();
        };
    }

    private GameServerScheme CrossRegionTarget => profile.PreviewServer==2
        ? GameServerScheme.OverseaOfficialDefault : GameServerScheme.ChineseOfficialOfficial;

    private void UpdatePredownloadButton()
    {
        var offer=home.Offer;
        var visibility=Show(offer?.Action!=null);
        if (PredownloadButton.Visibility!=visibility)
        {
            PredownloadButton.Visibility=visibility;
            FitHome();
        }
        if (offer?.Action==null || offer.Target==null) return;
        bool complete=offer.Action==Operation.Merge;
        PredownloadIcon.Glyph=complete ? "\uE73E" : "\uE896";
        var label=complete && offer.CrossRegion ? $"预下载完成，前往转服 · {CrossRegionTarget.RegionName}"
            : LocalText.Label(complete ? "预下载完成，前往合并" : "预下载");
        Describe(PredownloadButton,label+" · "+offer.Target.ToString(3));
    }

    private void FitHome()
    {
        var w=Scene.ActualWidth;
        if (w<=0) return;
        // Leave 16 px between the cards and the buttons, including when predownload appears.
        double buttons=Math.Max(208,LaunchButton.ActualWidth)+LaunchParametersButton.Width+16
            +(PredownloadButton.Visibility==Visibility.Visible ? 48 : 0);
        bool compact=w<Math.Max(573,24+180+16+buttons+32);
        HomeLeft.Width=Math.Clamp(w-(compact ? 42 : 24+16+buttons+32),180,360);
        LayoutAccountCards();
        HomeLeft.Margin=new Thickness(24,0,0,compact ? 106 : 18);
        HomeWidgets.Visibility=Show(!compact);
        bool shortWindow=Scene.ActualHeight<500 || (PinnedPresets.Children.Count>0 && Scene.ActualHeight<575);
        QuickBar.VerticalAlignment=VerticalAlignment.Top;
        if (QuickBar.Child is StackPanel quick)
        {
            quick.Orientation=shortWindow ? Orientation.Horizontal : Orientation.Vertical;
            QuickBar.Width=shortWindow ? double.NaN : 48;
        }
        HomeLayout.MinHeight=Math.Max(Scene.ActualHeight-1,compact ? 430 : 382);
        if (shortWindow && !compact && PinnedPresets.Children.Count>0)
            HomeLayout.MinHeight=Math.Max(HomeLayout.MinHeight,420);
        Grid.SetColumn(StartGroup,compact ? 0 : 1);
        Grid.SetColumnSpan(StartGroup,compact ? 2 : 1);
        PositionFeedback();
    }

    private MenuFlyout LaunchOptionsMenu()
    {
        var menu=new MenuFlyout();
        var plugin=new MenuFlyoutItem {Text=LocalText.Label("插件管理")};
        plugin.Click+=(_,_)=>Navigate(2,0);
        menu.Items.Add(plugin);
        var channel=new MenuFlyoutItem {Text="SwitchServerTitle".GetLocalized()};
        channel.Click+=async (_,_)=>await GuardAsync(SwitchServer);
        menu.Items.Add(channel);
        return menu;
    }

    private void HomePage()
    {
        foreach (var (button,key) in new[]{(GameJump,"游戏设置"),(BackgroundJump,"更换背景"),(LayoutJump,"首页布局")})
            button.Visibility=Show(!profile.HiddenShortcuts.Contains(key));
        QuickBar.Visibility=Show(!profile.HideQuickActions && new[]{GameJump,BackgroundJump,LayoutJump}
            .Any(x=>x.Visibility==Visibility.Visible));
        WidgetCard.Visibility=Show(!profile.HideWidgets);
        PresetCard.Visibility=Show(!profile.HidePresets);
        PinnedPresets.Children.Clear();
        if (profile.PluginPresets.TryGetValue("Main",out var presets) && presets.Items.Count>0)
        {
            PluginPreset? current=null;
            try
            {
                if (presets.CheckCurrent(MainPlugin())) Save();
                current=presets.Current;
            }
            catch (Exception ex) { ShowNotice(ex.Message,InfoBarSeverity.Error); }
            foreach (var preset in presets.Items.Where(p=>p.Pinned))
            {
                var button=ButtonFor(preset.Name,()=>UsePluginPreset(MainPlugin(),preset));
                button.Style=StyleFor("QuickPresetStyle");
                button.IsEnabled=preset!=current;
                var title=Text(preset.Name);
                title.TextTrimming=TextTrimming.CharacterEllipsis;
                title.TextWrapping=TextWrapping.NoWrap;
                title.HorizontalAlignment=HorizontalAlignment.Center;
                var check=Icon("\uE73E",12);
                check.Visibility=Show(preset==current);
                button.Content=title;
                var content=Pair(button,check);
                content.ColumnDefinitions[1].Width=new GridLength(24);
                content.ColumnSpacing=0;
                Describe(button,preset.Name+(preset.Graphics==null ? "" : " · 含游戏画质"));
                PinnedPresets.Children.Add(content);
            }
        }
        PresetsScroll.Visibility=Show(PinnedPresets.Children.Count>0);
        EmptyPresets.Visibility=Show(PinnedPresets.Children.Count==0);
        LaunchButton.ContextFlyout=LaunchOptionsMenu();
        UpdateLaunchButtons();

        try
        {
            if (Storage.Read<Maintenance.Pending>("pending.json") is { } pending)
            {
                var retry=pending.MatchesDirectory(profile.DirectoryPath);
                var resume=ButtonFor(retry ? "继续处理" : "选择原目录",async ()=>
                {
                    if (!pending.MatchesDirectory(profile.DirectoryPath)) { Navigate(1,0); return; }
                    await Maintain(pending.Kind,pending);
                });
                HomeInfo.Children.Add(Glass(Stack(8,Strong($"上次合并未完成 · {pending.Target}"),
                    Muted(retry ? "继续时会重新核对版本和缓存，再由你确认合并。" : $"请先切换到原游戏目录 · {pending.Path}"),resume)));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
        {
            HomeInfo.Children.Add(Glass(Stack(5,Strong("无法读取本机更新记录"),Muted("请先检查数据目录和 pending.json。"))));
        }
        if (!profile.HideGameCard)
        {
            var heading=Pair(Line(8,Icon("\uE7FC",18),Strong(LocalText.Label("原神"),16)),
                GlyphButton("游戏设置","\uE713",()=>Guard(()=>Navigate(1,0)),28));
            var summary=Bound(nameof(home.Summary));
            var status=Bound(nameof(home.GameStatus));
            var preview=Bound(nameof(home.Preview));
            status.FontSize=preview.FontSize=13;
            status.Opacity=preview.Opacity=.8;
            var card=Stack(7,heading,summary,status);
            if (Directory.Exists(profile.DirectoryPath)) card.Children.Add(preview);
            HomeInfo.Children.Add(Glass(card,16,12));
        }
        UpdateAccountCards();
        FitHome();
    }

    private static string RunningLabel(Button button) => LocalText.Label(button.IsPointerOver ? "点击退出游戏" : "游戏运行中");

    private async void LaunchClicked(object sender,RoutedEventArgs args)
    {
        if (starting || stopping || Environment.TickCount64<nextLaunchClick) return;
        nextLaunchClick=Environment.TickCount64+1000;
        if (home.IsGameRunning)
        {
            if (profile.ActiveGames is [var game]) await GuardAsync(()=>ExitGame(game));
            return;
        }
        if (!Directory.Exists(profile.DirectoryPath)) { Navigate(1,0); return; }
        await GuardAsync(()=>Launch(!profile.PlainLaunch));
    }

    private async Task ExitGame(PlaySession game)
    {
        if (!await Dialog("退出游戏",Text(LocalText.Label("将强制结束当前游戏，未保存的进度可能会丢失。")),"强制结束") || IsExiting) return;
        stopping=true;
        try
        {
            UpdateLaunchButtons();
            await GameLaunch.StopTrackedAsync(profile,game);
        }
        finally
        {
            stopping=false;
            if (!IsExiting)
            {
                await home.RefreshGameStatusAsync(profile);
                UpdateLaunchButtons();
            }
        }
    }

    private void UpdateLaunchButtons()
    {
        trayMenu?.RefreshLaunch();
        bool running=home.IsGameRunning;
        bool busy=starting || stopping;
        var blocked=LaunchBlock;
        bool ready=!busy && !running && blocked==null;
        bool canExit=!busy && running && profile.ActiveGames.Count==1;
        bool choosePath=ready && !Directory.Exists(profile.DirectoryPath);
        var mode=LocalText.Label(profile.PlainLaunch ? "普通启动" : "注入启动");
        var state=stopping ? "正在结束…" : starting ? "启动中…" : running ? "游戏运行中" : choosePath ? "请选择游戏路径" : blocked;
        void Update(Button button,TextBlock label,string idle)
        {
            button.IsEnabled=ready || canExit;
            label.Text=canExit ? RunningLabel(button) : LocalText.Label(state ?? idle);
            if (canExit)
            {
                ToolTipService.SetToolTip(button,null);
                AutomationProperties.SetName(button,LocalText.Label("点击退出游戏"));
            }
            else Describe(button,label.Text+(state==null ? " · "+mode : !running && blocked!=null ? " · 完成后可启动" : ""));
        }
        Update(LaunchButton,LaunchLabel,"点击启动游戏");
        Update(ConfigLaunchButton,ConfigLaunchLabel,"启动游戏");
        Launching.IsActive=ConfigLaunching.IsActive=busy;
        Launching.Visibility=ConfigLaunching.Visibility=Show(busy);
        LaunchGlyph.Visibility=Show(!busy);
        ConfigLaunchGlyph.Visibility=Show(ready || canExit);
        ConfigRunning.Visibility=Show(!busy && running && !canExit);
        LaunchGlyph.Glyph=ConfigLaunchGlyph.Glyph=canExit ? "\uE711" : running ? "\uE73E" :
            blocked!=null ? "\uE823" : choosePath ? "\uE8B7" : "\uE768";
        ToolTipService.SetToolTip(LaunchParametersButton,LocalText.Label("启动参数")+" · "+mode);
    }

    private async Task Launch(bool plugins)
    {
        if (starting || stopping) return;
        if (LaunchBlock is { } reason) throw new InvalidOperationException(reason+"，请等待任务结束再启动游戏。");
        starting = true;
        try
        {
            UpdateLaunchButtons();
            var game = await GameLaunch.StartAsync(profile, plugins);
            Save();
            TrackGame(game);
            PlayLaunchSound();
            _ = GuardAsync(() => home.RefreshAsync(profile));
            if (profile.AfterLaunch == 1) AppWindow.Hide();
            else if (profile.AfterLaunch == 2 && operation == null) { closing = true; Close(); }
        }
        finally
        {
            starting = false;
            if (!IsExiting) UpdateLaunchButtons();
        }
    }

    private string NoteKey => session?.Current is { } role ? $"{session.DeviceId}/{role.Region}/{role.Uid}" : "";


    private bool StillCurrent(Session original) => session?.DeviceId == original.DeviceId && session.Current == original.Current;

    private async Task QrLoginAsync(Session? expected)
    {
        var image=new Image { Width=240,Height=240 };
        var status=Text("正在生成二维码…");
        var dialog=new ContentDialog { Title="米游社扫码登录",Content=Stack(12,image,status),
            PrimaryButtonText="刷新二维码",CloseButtonText="取消",IsPrimaryButtonEnabled=false };
        using var lifetime=new CancellationTokenSource();
        CancellationTokenSource? attempt=null;
        Session? result=null;
        async Task Refresh()
        {
            attempt?.Cancel();
            using var request=attempt=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            request.CancelAfter(TimeSpan.FromMinutes(3));
            var token=request.Token;
            try
            {
                dialog.IsPrimaryButtonEnabled=false;
                image.Source=null;
                status.Text="正在生成二维码…";
                var qr=await Community.CreateQrAsync(token);
                using var generator=new QRCodeGenerator();
                using var matrix=generator.CreateQrCode(qr.Url,QRCodeGenerator.ECCLevel.M);
                using var code=new PngByteQRCode(matrix);
                using var stream=new MemoryStream(code.GetGraphic(8));
                using var bytes=stream.AsRandomAccessStream();
                var source=new BitmapImage();
                await source.SetSourceAsync(bytes);
                token.ThrowIfCancellationRequested();
                image.Source=source;
                status.Text="等待扫码，请使用米游社 App 扫描二维码。";
                dialog.IsPrimaryButtonEnabled=true;
                while (true)
                {
                    await Task.Delay(2000,token);
                    var user=await Community.FinishQrAsync(qr,token,stage=>
                    {
                        token.ThrowIfCancellationRequested();
                        if (stage==QrLoginStage.Scanned) status.Text="已扫码，等待手机确认…";
                        if (stage==QrLoginStage.Confirmed)
                        {
                            dialog.IsPrimaryButtonEnabled=false;
                            status.Text="已确认，正在读取账号…";
                        }
                    });
                    token.ThrowIfCancellationRequested();
                    if (user==null) continue;
                    result=user;
                    dialog.Hide();
                    return;
                }
            }
            catch (Exception ex)
            {
                if (attempt!=request || lifetime.IsCancellationRequested) return;
                image.Source=null;
                status.Text=ex is OperationCanceledException ? "二维码已过期，请刷新二维码。" : ex.Message;
                dialog.IsPrimaryButtonEnabled=true;
            }
            finally { if (attempt==request) attempt=null; }
        }
        void Stop(object _,WindowEventArgs args)=>lifetime.Cancel();
        Closed+=Stop;
        dialog.Opened+=async (_,_)=>await Refresh();
        dialog.PrimaryButtonClick+=async (_,args)=> { args.Cancel=true; await Refresh(); };
        dialog.Closing+=(_,_)=>lifetime.Cancel();
        try { await ShowDialog(dialog); }
        finally { lifetime.Cancel(); Closed-=Stop; }
        if (result!=null) AcceptLogin(result,expected);
    }

    private static readonly SemaphoreSlim webEnvironmentGate=new(1,1);
    internal static async Task<CoreWebView2Environment> LoginEnvironment()
    {
        await webEnvironmentGate.WaitAsync();
        const string variable="WEBVIEW2_USER_DATA_FOLDER";
        var previous=Environment.GetEnvironmentVariable(variable);
        try
        {
            Environment.SetEnvironmentVariable(variable,Storage.PathFor("WebView"));
            return await CoreWebView2Environment.CreateAsync();
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable,previous);
            webEnvironmentGate.Release();
        }
    }

    private async Task LoginAsync(Session? expected)
    {
        var browser = new WebView2 { Width = Math.Min(460,Root.ActualWidth-90), Height = Math.Clamp(Root.ActualHeight-250,180,485) };
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(Text("请在米哈游官方页面登录。确认后会将当前会话加密保存至本机。"));
        panel.Children.Add(browser);
        try
        {
            var environment = await LoginEnvironment();
            await browser.EnsureCoreWebView2Async(environment);
            var web = browser.CoreWebView2;
            web.CookieManager.DeleteAllCookies();
            web.Settings.AreDevToolsEnabled = false;
            web.NewWindowRequested += (_,args) => args.Handled = true;
            web.Navigate("https://user.mihoyo.com/");
            if (!await Dialog("米游社登录", panel, "已登录，读取角色")) return;
            var own = await web.CookieManager.GetCookiesAsync("https://api-takumi.mihoyo.com/");
            var cookie = string.Join("; ",own.Where(c => c.Name is "cookie_token_v2" or "account_id_v2" or "account_mid_v2"
                or "cookie_token" or "account_id" or "ltoken_v2" or "ltuid_v2" or "ltmid_v2" or "ltoken" or "ltuid")
                .Select(c => c.Name + "=" + c.Value));
            AcceptLogin(await Community.Login(cookie),expected);
        }
        finally
        {
            browser.CoreWebView2?.CookieManager.DeleteAllCookies();
            browser.Close();
        }
    }
}
