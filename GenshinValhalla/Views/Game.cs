using Microsoft.Win32;

namespace GenshinValhalla;

public sealed partial class MainWindow
{
    private void SetPath(string value)
    {
        value = value.Trim().Trim('"');
        if (profile.GamePath == value) return;
        if (operation != null) throw new InvalidOperationException("维护期间不能更换目录");
        startupVersionCheck?.Cancel();
        maintenanceWindow?.Close();
        GameExeManager.CustomPath = profile.GamePath = value;
        Save();
        _ = GuardAsync(() => home.RefreshAsync(profile));
        Render();
    }

    private void GamePage()
    {
        bool install=sections[1]==3;
        if (install)
        {
            Heading.Text=LocalText.Label("资源管理");
            BackTo("返回游戏设置",1,0);
        }
        else
        {
            var logo=new Image { Width=36,Height=36,Source=(ImageSource)Root.Resources["AppEmblem"] };
            var console=new TextBlock { Text="GenshinValhalla Console",FontSize=12,Style=StyleFor("SecondaryLabel") };
            var header=Line(16,logo,Stack(0,Strong(LocalText.Label("游戏设置"),32),console));
            header.Margin=new Thickness(0,0,0,6);
            Body.Children.Add(Pair(header,
                SymbolButton("查看任务日志","\uE8FD",async ()=>await Dialog("本次运行的维护记录",new ScrollViewer
                    {Content=Text(messages.Count==0 ? "暂无任务记录" : string.Join("\n",messages)),MaxHeight=370}))));
        }
        var path=Field("",profile.GamePath);
        path.PlaceholderText="请选择游戏目录或自定义 EXE";
        path.IsReadOnly=operation!=null;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(path,"游戏目录");
        var apply=Click("应用",()=>SetPath(path.Text));
        apply.Visibility=Visibility.Collapsed;
        path.TextChanged+=(_,_)=>apply.Visibility=Show(path.Text!=profile.GamePath);
        path.KeyDown+=async (_,e)=>
        {
            if (e.Key!=Windows.System.VirtualKey.Enter) return;
            e.Handled=true;
            await Guard(()=>SetPath(path.Text));
        };
        var browse=SplitAction("浏览",async ()=>{ if (await Folder() is string p) SetPath(p); },
            ("选择 EXE",async ()=>{ if (await Pick(".exe") is string p) SetPath(p); }),
            ("自动识别",async ()=>SetPath(await GamePathFinder.FindGamePathAsync() ?? throw new IOException("未找到游戏"))),
            ("清除路径",()=>Guard(()=>SetPath(""))));
        browse.IsEnabled=operation==null;
        var location=Pair(path,Line(8,apply,browse));
        var pathTitle=Line(10,Icon("\uE838",18),Strong(LocalText.Label("游戏目录"),16));
        var pathCard=Glass(Stack(16,pathTitle,location),24);
        if (install) { Body.Children.Add(pathCard); InstallOptions(); return; }

        var target=Choice("",["自动","国服","国际服"],profile.PreviewServer,i =>
        {
            startupVersionCheck?.Cancel();
            profile.PreviewServer=i;
            _ = GuardAsync(() => home.RefreshAsync(profile));
        });
        target.IsEnabled=operation==null;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(target,"预下载目标");
        var latest=Bound(nameof(home.Latest));
        Border Stat(string title,TextBlock value)
        {
            var label=new TextBlock { Style=StyleFor("SecondaryLabel"),Text=LocalText.Label(title),FontSize=11 };
            value.FontSize=13;
            value.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
            return new Border { Style=StyleFor("SafeStatCardStyle"), Child=Stack(3,label,value) };
        }
        var stats=Columns(3,Stat("当前版本",Bound(nameof(home.Summary))),
            Stat("最新版本",latest),Stat("预下载",Bound(nameof(home.Preview))));
        stats.ColumnSpacing=8;
        var running=Bound(nameof(home.GameStatus));
        running.FontSize=12;
        running.Opacity=.72;
        var client=Glass(Stack(16,
            Pair(Line(10,Icon("\uE946",18),Strong(LocalText.Label("客户端状态"),16)),
                SymbolButton("检查版本","\uE72C",()=>Maintain(Operation.Check))),
            stats,Pair(running,Line(10,Text(LocalText.Label("预下载目标"),13),target))),20);
        var left=Stack(18,pathCard,client);
        var right=GameAccounts();
        var content=Columns(2,left,right);
        content.ColumnSpacing=24;
        content.RowSpacing=16;
        content.RowDefinitions.Add(new RowDefinition {Height=GridLength.Auto});
        content.RowDefinitions.Add(new RowDefinition {Height=GridLength.Auto});
        content.SizeChanged+=(_,e)=>
        {
            bool narrow=e.NewSize.Width<760;
            content.ColumnSpacing=narrow ? 0 : 24;
            // The account column needs 300 effective pixels. Give the path and status the remaining space.
            content.ColumnDefinitions[1].Width=new GridLength(narrow ? 0 : Math.Max(300,(e.NewSize.Width-24)/2.8));
            Grid.SetColumn(right,narrow ? 0 : 1);
            Grid.SetRow(right,narrow ? 2 : 0);
        };
        Body.Children.Add(content);
        var parameters=Tool("启动参数","启动参数、显示器与分辨率",LaunchParametersIcon(22),new Button(),true);
        parameters.Click+=LaunchParametersClicked;
        var actions=Columns(3,
            Tool("预下载","提前下载下一版本的游戏资源","\uE896",()=>Maintain(Operation.Predownload),true),
            Tool("合并更新","安装正式更新或提前合并预下载","\uE72C",()=>Maintain(Operation.Merge),true),
            Tool("验证游戏","校验并修复本地文件","\uEAC8",()=>Guard(()=>OpenMaintenanceWindow(null)),true),
            Tool("资源管理","安装游戏与清理缓存","\uE8B7",()=>Guard(()=>Navigate(1,3)),true),
            Tool("SwitchServerTitle".GetLocalized(),"ServerSwitchCaption".GetLocalized(),"\uF18D",SwitchServer,true),
            parameters);
        actions.ColumnSpacing=actions.RowSpacing=16;
        Grid.SetColumnSpan(actions,2);
        Grid.SetRow(actions,1);
        content.Children.Add(actions);
        void FitGamePage()
        {
            bool compact=Scroll.ViewportHeight is >0 and <610;
            pathTitle.Visibility=Show(!compact);
            content.RowSpacing=actions.RowSpacing=compact ? 12 : 16;
            foreach (Button action in actions.Children)
            {
                if (compact) action.Padding=new Thickness(16,10,14,10);
                else action.ClearValue(Control.PaddingProperty);
            }
        }
        void Resize(object sender,SizeChangedEventArgs e) => FitGamePage();
        content.Loaded+=(_,_)=> { FitGamePage(); Scroll.SizeChanged+=Resize; };
        content.Unloaded+=(_,_)=>Scroll.SizeChanged-=Resize;
    }

    private void InstallOptions()
    {
        var schemes = GameServerScheme.Selectable.ToList();
        string[] languages = ["zh-cn","en-us","ja-jp","ko-kr"];
        Card("安装游戏",
            Setting("目标渠道",Choice("",schemes.Select(s => s.DisplayName).ToArray(),schemes.IndexOf(installScheme),i => installScheme=schemes[i]),glyph:"\uE774"),
            Setting("首次安装语音",Choice("",["中文","英语","日语","韩语"],Array.IndexOf(languages,installLanguage),i => installLanguage=languages[i]),glyph:"\uEB42"),
            Setting("安装游戏",ButtonFor("开始安装",()=>Maintain(Operation.Install)),"下载到上方选择的空目录。","\uE896"));
        Card("清理分块缓存",
            Setting("清理分块缓存",ButtonFor("清理",()=>Maintain(Operation.ClearCache)),"检查并清理本地下载缓存","\uE74D"));
    }

    private PathIcon LaunchParametersIcon(double size)
    {
        // Each PathIcon needs its own geometry, including after changing the theme.
        var icon=(PathIcon)((DataTemplate)Root.Resources["LaunchParametersIconTemplate"]).LoadContent();
        // Shrinking the icon slot alone clips the 20-unit path on compact buttons.
        if (size<20)
        {
            double scale=(size-1)/20;
            icon.Data.Transform=new ScaleTransform { ScaleX=scale,ScaleY=scale };
        }
        icon.Width=icon.Height=size;
        return icon;
    }

    private void SetPlainLaunch(bool plain)
    {
        profile.PlainLaunch=plain;
        UpdateLaunchButtons();
    }

    private UIElement[] LaunchOptionRows(Flyout? flyout=null)
    {
        var monitors=MonitorHelper.GetAll();
        var names=new List<string> { "自动选择" };
        names.AddRange(monitors.Select(m=>$"{m.Index} {(m.IsPrimary ? "主显示器" : "显示器")} · {m.Width} × {m.Height}"));
        var ids=monitors.Select(m=>m.Index).Prepend(0).ToList();
        if (!ids.Contains(profile.Monitor))
        {
            ids.Add(profile.Monitor);
            names.Add($"{profile.Monitor} · 未连接");
        }
        TextBox Dimension(string name)
        {
            var input=new TextBox { Width=92,MinWidth=0,PlaceholderText=LocalText.Label(name) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(input,LocalText.Label(name));
            input.BeforeTextChanging+=(_,e)=>e.Cancel=e.NewText.Any(c=>!char.IsAsciiDigit(c));
            return input;
        }
        var width=Dimension("宽度");
        var height=Dimension("高度");
        var hint=Muted("");
        hint.Visibility=Visibility.Collapsed;
        void Warn(string text)
        {
            hint.Text=text;
            hint.Visibility=Show(text.Length>0);
        }
        void Fill(int w,int h)
        {
            width.Text=w>0 ? w.ToString() : "";
            height.Text=h>0 ? h.ToString() : "";
        }
        void Commit()
        {
            var value=width.Text.Length==0 && height.Text.Length==0 ? "" : $"{width.Text}x{height.Text}";
            if (value.Length!=0 && LocalProfile.Resolution(value)==null)
            {
                Warn("请填写完整的宽度和高度，或同时留空。");
                return;
            }
            Warn("");
            if (profile.Size==value) return;
            profile.Size=value;
            SaveLaunchOptions();
        }
        (string Width,string Height) displayedSize=default;
        void LoadSize(string value)
        {
            var size=LocalProfile.Resolution(value);
            Fill(size?.Width ?? 0,size?.Height ?? 0);
            displayedSize=(width.Text,height.Text);
            Warn(!string.IsNullOrWhiteSpace(value) && size==null
                ? "原分辨率无效，请重新填写或选择预设。" : "");
        }
        LoadSize(profile.Size);
        WatchLaunchOption(width,()=>profile.Size,LoadSize);
        foreach (var input in new[]{width,height})
        {
            input.LosingFocus+=(_,e)=> { if (e.NewFocusedElement!=width && e.NewFocusedElement!=height) Commit(); };
            input.KeyDown+=(_,e)=> { if (e.Key==Windows.System.VirtualKey.Enter) { Commit(); e.Handled=true; } };
        }
        (string,Func<Task>) Preset(string label,int w,int h) => (label,()=>Guard(()=> { Fill(w,h); Commit(); }));
        var presets=Options("预设",Preset("跟随游戏",0,0),Preset("720p · 1280 × 720",1280,720),
            Preset("1K · 1920 × 1080",1920,1080),Preset("2K · 2560 × 1440",2560,1440),
            Preset("4K · 3840 × 2160",3840,2160),Preset("16:10 · 1920 × 1200",1920,1200),
            Preset("16:10 · 2560 × 1600",2560,1600),Preset("21:9 · 3440 × 1440",3440,1440));
        var resolution=Line(8,width,Text("×"),height,presets);
        var args=Field("",profile.ExtraArguments);
        WatchLaunchOption(args,()=>profile.ExtraArguments,value=>args.Text=value);
        void CommitArguments()
        {
            var value=args.Text.Trim();
            if (value==profile.ExtraArguments) return;
            profile.ExtraArguments=value;
            SaveLaunchOptions();
        }
        args.LostFocus+=(_,_)=>CommitArguments();
        void Flush()
        {
            if (args.Text!=profile.ExtraArguments) CommitArguments();
            if ((width.Text,height.Text)!=displayedSize) Commit();
        }
        void OnActivated(object sender,WindowActivatedEventArgs e)
        {
            if (e.WindowActivationState==WindowActivationState.Deactivated) Flush();
        }
        void OnClosed(object sender,WindowEventArgs e) => Flush();
        if (flyout!=null)
        {
            // Light dismissal can skip Closing and LostFocus. Flush is safe to repeat.
            flyout.Closing+=(_,_)=>Flush();
            flyout.Closed+=(_,_)=>
            {
                Flush();
                if ((width.Text,height.Text)!=displayedSize && hint.Visibility==Visibility.Visible)
                    ShowNotice("分辨率输入不完整或无效，已保留原设置。");
            };
        }
        else WhileLoaded(args,()=> { Activated+=OnActivated; Closed+=OnClosed; },
            ()=> { Activated-=OnActivated; Closed-=OnClosed; });
        args.PlaceholderText="输入附加启动参数";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(args,"附加启动参数");
        var advanced=Stack(0,Setting("附加启动参数",new Grid(),glyph:"\uF2EF"),
            new StackPanel { Style=StyleFor("RowSubPanelStyle"),Children={args} });
        return [
            Setting("启动方式",LaunchChoice(["注入启动","普通启动"],()=>profile.PlainLaunch ? 1 : 0,
                i=>SetPlainLaunch(i==1)),"注入启动会加载已启用的插件。","\uF606"),
            Setting("使用自定义启动参数",LaunchToggle(()=>!profile.DisableLaunchArguments,v=>profile.DisableLaunchArguments=!v),
                "关闭后保留现有参数。HDR 和启动后行为单独控制。","\uF2EF"),
            Setting("窗口模式",LaunchChoice(["跟随游戏","全屏","窗口","无边框窗口"],()=>profile.WindowMode,i=>profile.WindowMode=i),glyph:"\uE684"),
            Setting("显示器",LaunchChoice(names.ToArray(),()=>ids.IndexOf(profile.Monitor),i=>profile.Monitor=ids[i]),glyph:"\uF359"),
            Setting("识别显示器",Click("识别",MonitorHelper.IdentifyAll),"在各个屏幕上显示编号。","\uF359"),
            Setting("分辨率",resolution,flyout==null ? "留空时沿用游戏设置。" : "留空跟随游戏。","\uF689",hint),
            Setting("使用屏幕分辨率",Click("自动填入",()=>
            {
                var screen=monitors.FirstOrDefault(m=>profile.Monitor==0 ? m.IsPrimary : m.Index==profile.Monitor)
                    ?? throw new IOException("未找到所选显示器");
                Fill(screen.Width,screen.Height);
                Commit();
            }),"使用所选显示器的当前分辨率。","\uF689"),
            Setting("HDR",LaunchChoice(["跟随游戏","开启","关闭"],()=>profile.Hdr,i=>profile.Hdr=i),glyph:"\uE1F7"),
            advanced,
            Setting("插件重名检查",LaunchChoice(["全部启用的插件","仅主插件","关闭"],()=>profile.ConflictScope,i=>profile.ConflictScope=i),glyph:"\uE9EB"),
            Setting("忽略插件版本限制",LaunchToggle(()=>profile.IgnorePluginGameVersion,v=>profile.IgnorePluginGameVersion=v),
                "开启后，启动器将忽略插件声明的游戏版本要求。不兼容的插件可能导致游戏崩溃，请谨慎操作。","\uE795",critical:true),
            Setting("启动后",LaunchChoice(["保持窗口","收进托盘","退出启动器"],()=>profile.AfterLaunch,i=>profile.AfterLaunch=i),glyph:"\uE997")
        ];
    }

    private DropDownButton ShortcutMenu() => Options("创建快捷方式",
        ("普通启动",()=>Guard(()=>Shortcut(false))),("注入启动",()=>Guard(()=>Shortcut(true))));

    private Border GameAccounts()
    {
        var current=Directory.Exists(profile.DirectoryPath) ?
            new GameServerConfigurationService().TryDetectCurrentScheme(profile.DirectoryPath) : null;
        var rows=Stack(12);
        var header=Line(10,Icon("\uE77B",18),Strong(LocalText.Label("账号切换"),16));
        if (current==null)
        {
            var note=Muted("选择游戏目录后，可在这里保存和切换本机游戏账号。");
            note.TextAlignment=TextAlignment.Center;
            note.MaxWidth=240;
            var hint=Stack(12,Icon("\uE77B",36),note);
            hint.VerticalAlignment=VerticalAlignment.Center;
            if (page!=1)
            {
                var choose=Click("选择游戏目录",()=>Navigate(1,0));
                choose.HorizontalAlignment=HorizontalAlignment.Center;
                hint.Children.Add(choose);
            }
            header.VerticalAlignment=VerticalAlignment.Top;
            return Glass(new Grid { MinHeight=192,Children={header,hint} },20);
        }
        var capture=GlyphButton("保存当前账号","\uE710",async ()=>
        {
            var name=Field("当前账号备注","");
            if (!await Dialog("保存当前账号",name,"保存")) return;
            await GameServerOperation.EnsureGameClosedAsync();
            SavedGameAccount.Capture(current.IsOversea,name.Text);
            Render();
        });
        List<SavedGameAccount> list;
        try { list=SavedGameAccount.Load(); }
        catch (Exception ex) when (ex is IOException or System.Security.Cryptography.CryptographicException
            or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            return Glass(Stack(14,header,Muted("无法读取本机游戏账号，请检查数据目录和 Windows 用户。")),20);
        }
        foreach (var account in list.Where(a=>a.Server==(current.IsOversea ? "os" : "cn")))
        {
            var change=SplitAction("切换",async ()=>
            {
                if (!await Confirm($"切换到 {account.Name}？尚未保存的本机游戏登录状态将被替换。")) return;
                using var lease=await GameServerOperation.EnterAsync(profile.DirectoryPath,default);
                account.Apply(current.IsOversea);
                ShowNotice("已切换账号",InfoBarSeverity.Success);
            },
            ("修改备注",async ()=>
            {
                var alias=Field("备注",account.Name);
                if (!await Dialog("修改备注",alias,"保存")) return;
                if (string.IsNullOrWhiteSpace(alias.Text)) throw new ArgumentException("请填写账号备注");
                list[list.IndexOf(account)]=account with {Name=alias.Text.Trim()};
                SavedGameAccount.Save(list);
                Render();
            }),
            ("删除",async ()=>
            {
                if (!await Confirm("从本机存档移除 "+account.Name+"？")) return;
                list.Remove(account);
                SavedGameAccount.Save(list);
                Render();
            }));
            var label=Text(account.Name);
            label.MaxLines=2;
            Describe(label,account.Name);
            rows.Children.Add(Pair(label,change));
        }
        if (rows.Children.Count==0) rows.Children.Add(Muted("暂无本机账号。点击右上角的加号保存当前账号。"));
        return Glass(Stack(16,Pair(header,capture),innerList=new ScrollViewer { MaxHeight=260,Content=rows }),20);
    }

    private void Shortcut(bool plugins)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        string name = "原神 · "+LocalText.Label(plugins ? "注入启动" : "普通启动");
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),name+" · 原神英灵殿.lnk");
        dynamic shortcut = shell.CreateShortcut(path);
        shortcut.TargetPath = Environment.ProcessPath;
        shortcut.WorkingDirectory = AppContext.BaseDirectory;
        shortcut.IconLocation = Environment.ProcessPath + ",0";
        shortcut.Arguments = plugins ? "--plugins" : "--launch";
        shortcut.Save();
        ShowNotice("已创建 " + name,InfoBarSeverity.Success);
    }

    private async Task CheckGameVersionOnStartupAsync()
    {
        var dir=profile.DirectoryPath;
        if (string.IsNullOrEmpty(dir)) return;
        var region=profile.PreviewServer;
        using var stop=new CancellationTokenSource();
        startupVersionCheck=stop;
        try
        {
            bool updated=await Task.Run(()=>maintenance.Value.CheckOnStartupAsync(dir,region,stop.Token));
            if (updated && !stop.IsCancellationRequested && dir==profile.DirectoryPath && region==profile.PreviewServer)
                await home.RefreshAsync(profile);
        }
        catch (Exception ex)
        {
            // Startup is best-effort. Keep the cached status and any foreground task feedback.
            DebugLog.Info(nameof(MainWindow), $"Startup version check: {ex.GetType().Name}");
        }
        finally { startupVersionCheck=null; }
    }

    private Operation? operationKind;
    private string? LaunchBlock => operationKind switch
    {
        Operation.Install=>"正在安装",Operation.Update or Operation.Merge=>"正在更新",
        Operation.Repair=>"正在校验",Operation.Convert=>"正在转服",Operation.ClearCache=>"正在清理缓存",
        _=>null
    };

    private void SetOperation(CancellationTokenSource? stop,Operation? kind)
    {
        operation=stop;
        operationKind=kind;
        PredownloadButton.IsEnabled=stop==null;
        UpdateLaunchButtons();
    }

    private async Task Maintain(Operation kind,Maintenance.Pending? resume=null)
    {
        if (operation != null) throw new InvalidOperationException("已有维护任务正在运行");
        startupVersionCheck?.Cancel();
        using var stop = new CancellationTokenSource();
        if (starting && kind is not (Operation.Predownload or Operation.Check))
            throw new InvalidOperationException("请等待游戏启动完成");
        SetOperation(stop,kind);
        if (page==1) Render();
        TaskProgress.Visibility = Visibility.Visible;
        Cancel.IsEnabled = true;
        EnterFeedback(TaskProgress, ProgressOffset);
        Bar.IsIndeterminate = true;
        string dir = profile.DirectoryPath;
        int region = resume==null ? profile.PreviewServer : 0;
        var scheme = installScheme;
        var dispatcher = DispatcherQueue;
        var language = installLanguage;
        var clock = Stopwatch.StartNew();
        long tick = -200;
        var monitor=new GameServerDownloadMonitor();
        var sampler=new DispatcherTimer { Interval=TimeSpan.FromSeconds(1) };
        long previousBytes=0,previousMs=0;
        long? cached=null;
        GameServerConversionProgress latest=default;
        DownloadDetails.Visibility=Show(kind==Operation.Predownload);
        DownloadDetails.IsChecked=false;
        DetailArrow.Glyph="\uE70D";
        DownloadSpeed.Text="等待下载 · 查看详情";
        DownloadSummary.Visibility=Visibility.Collapsed;
        DownloadSummary.Text=$"{dir}\n正在检查资源和本地缓存…";
        sampler.Tick+=(_,_)=>
        {
            if (stop.IsCancellationRequested) return;
            long bytes=monitor.TotalBytesTransferred,now=clock.ElapsedMilliseconds;
            double speed=(bytes-previousBytes)*1000d/Math.Max(1,now-previousMs);
            previousBytes=bytes;
            previousMs=now;
            if (cached==null || latest.TotalBytes<=0) return;
            // Network traffic includes retries. Only verified chunks contribute to progress.
            var done=latest.DoneBytes;
            var eta=DownloadEstimate.Remaining(latest.TotalBytes-done,speed);
            DownloadSpeed.Text=$"{Maintenance.Size((long)speed)}/s · {eta}";
            DownloadSummary.Text=$"{dir}\n已完成 {Maintenance.Size(done)} / {Maintenance.Size(latest.TotalBytes)}\n"+
                $"复用缓存 {Maintenance.Size(cached.Value)} · 本次传输 {Maintenance.Size(bytes)}\n"+
                $"分块 {latest.DoneChunks:N0} / {latest.TotalChunks:N0}";
        };
        if (kind==Operation.Predownload) sampler.Start();
        void Log(string text) => dispatcher.TryEnqueue(() =>
        {
            RecordMaintenance(text);
            if (operation == stop && !stop.IsCancellationRequested) TaskStatus.Text = text;
        });
        void Report(GameServerConversionProgress p)
        {
            if (operation != stop || stop.IsCancellationRequested) return;
            if (kind==Operation.Predownload)
            {
                if (p.PendingChunks!=null) cached=p.DoneBytes;
                else if (p.DoneBytes<latest.DoneBytes) return;
                latest=p;
            }
            var done = p.TotalBytes > 0 ? p.DoneBytes : p.DoneChunks;
            var total = p.TotalBytes > 0 ? p.TotalBytes : p.TotalChunks;
            Bar.IsIndeterminate = total <= 0;
            if (total > 0) Bar.Value = Math.Clamp(done * 100d / total, 0, 100);
            TaskStatus.Text = kind==Operation.Predownload && total>0 ? $"{p.Stage} · {Bar.Value:F1}%"
                : p.Stage + (p.TotalBytes > 0 ? $" · {Maintenance.Size(done)} / {Maintenance.Size(total)}" : "");
        }
        var reporter = new CallbackProgress(p =>
        {
            var now = clock.ElapsedMilliseconds;
            if (p.PendingChunks==null && p.DoneChunks!=p.TotalChunks && now - Interlocked.Read(ref tick) < 150) return;
            Interlocked.Exchange(ref tick,now);
            dispatcher.TryEnqueue(() => Report(p));
        });
        TaskStatus.Text = "正在准备任务…";
        try
        {
            Task<bool> ConfirmTask(string message) => kind switch
            {
                Operation.Merge or Operation.Update => Confirm(message,"合并更新","开始合并"),
                Operation.Predownload => Confirm(message,"预下载","开始下载"),
                _ => Confirm(message)
            };
            var result = await Task.Run(() => maintenance.Value.RunAsync(kind,dir,region,scheme,language,ConfirmTask,reporter,Log,stop.Token,monitor,resume));
            Log(result);
            if (result==Maintenance.NothingToUpdate)
                ShowNotice(kind==Operation.Predownload ? "当前无需预下载" : "当前已是最新版本",InfoBarSeverity.Success);
            else Notify(result);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log(ex.Message);
            throw;
        }
        finally
        {
            sampler.Stop();
            SetOperation(null,null);
            TaskProgress.Visibility = Visibility.Collapsed;
            if (page is 0 or 1) Render();
            await home.RefreshAsync(profile);
        }
    }

    private sealed class CallbackProgress(Action<GameServerConversionProgress> callback) : IProgress<GameServerConversionProgress>
    {
        public void Report(GameServerConversionProgress value) => callback(value);
    }
}
