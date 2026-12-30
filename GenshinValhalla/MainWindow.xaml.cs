using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Windowing;
using Microsoft.Windows.Storage.Pickers;
using H.NotifyIcon.Core;
using Windows.Graphics;

namespace GenshinValhalla;

public sealed partial class MainWindow : Window
{
    private readonly LocalProfile profile;
    private readonly HomeViewModel home = new();
    private readonly Lazy<Maintenance> maintenance = new(() => new Maintenance());
    private readonly StartupTasks startup = new();
    private readonly Lazy<CommunityClient> accountClient = new(() => new CommunityClient { Verify = MiyousheVerificationWindow.ShowAsync });
    private CommunityClient Community => accountClient.Value;
    private readonly SemaphoreSlim dialogs = new(1);
    private Session? session;
    private bool signing, refreshing, starting, closing;
    private Task? initialization;
    private readonly TaskCompletionSource viewReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int page;
    private CancellationTokenSource? operation, startupVersionCheck;
    private readonly List<string> messages = [];
    private string installLanguage = "zh-cn";
    private GameServerScheme installScheme = GameServerScheme.ChineseOfficialOfficial;
    private Window? maintenanceWindow;
    private TrayMenu? trayMenu;
    private bool badSettings;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    private void RestoreWindow()
    {
        var scale=Math.Max(1,GetDpiForWindow(WindowNative.GetWindowHandle(this))/96d);
        var area=DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Primary).WorkArea;
        var bounds=LocalProfile.WindowSize(profile.Width,profile.Height,scale,area.Width,area.Height);
        AppWindow.MoveAndResize(new RectInt32(area.X+(area.Width-bounds.Width)/2,area.Y+(area.Height-bounds.Height)/2,
            bounds.Width,bounds.Height));
    }

    internal static void SetWindowIcon(Window window) =>
        window.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory,"Assets","AppIcon.ico"));

    public MainWindow()
    {
        InitializeComponent();
        SetWindowIcon(this);
        try { profile = LocalProfile.Load(); }
        catch (Exception ex) { profile = new(); badSettings = true; ShowNotice($"设置无法读取，已暂停保存 · {ex.Message}",InfoBarSeverity.Error); }
        GameLaunch.RefreshConvertedPath(profile);
        GameExeManager.CustomPath = profile.GamePath;
        LocalText.SetLanguage(profile.Language);
        ConfigureAccent();
        RestoreWindow();
        Tray.LeftClickCommand = new RelayCommand(ShowMain);
        Tray.RightClickCommand = new RelayCommand(ShowTrayMenu);
        Tray.TrayIcon.MessageWindow.KeyboardEventReceived += TrayKeyboard;
        ConfigureShell();
        ConfigureHome();
        ConfigurePluginCommands();
        AppWindow.Closing += (_, e) =>
        {
            if (closing) return;
            if (operation != null || profile.MinimizeToTray || starting)
            {
                e.Cancel = true;
                AppWindow.Hide();
            }
        };
        Closed += (_,_) =>
        {
            IsExiting = true;
            systemColors.ColorValuesChanged -= SystemColorChanged;
            screenQrWindow?.Close();
            avatarRequest?.Cancel();
            maintenanceWindow?.Close();
            startupVersionCheck?.Cancel();
            if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Restored })
            {
                profile.Width = AppWindow.Size.Width;
                profile.Height = AppWindow.Size.Height;
            }
            CheckpointGames();
            Save();
            noteWindow?.Close();
            signWindow?.Close();
            calendarWindow?.Close();
            launchFlyout?.Hide();
            configWatcher?.Dispose();
            fpsKeys?.Dispose();
            Tray.TrayIcon.MessageWindow.KeyboardEventReceived -= TrayKeyboard;
            trayMenu?.Close();
            Tray.Dispose();
            mcp?.Dispose();
            StopWallpaper();
        };
        try { LoadAccounts(); }
        catch { ShowNotice("无法读取本机米游社会话，请重新登录",InfoBarSeverity.Error); }
        LoadCachedNote();
        Root.Loaded += (_,_) => { if (AppWindow.IsVisible) InitializeView(); };
    }

    private void InitializeView()
    {
        if (viewReady.Task.IsCompleted) return;
        Render();
        _ = Guard(ApplyLook);
        viewReady.TrySetResult();
    }

    // A tray-only launch must not wait for the first visible XAML frame.
    private async Task InitializeServicesAsync()
    {
        await Guard(ApplyMcp);
        if (profile.GamePath.Length == 0)
        {
            await GuardAsync(async () =>
            {
                var found = await GamePathFinder.FindGamePathAsync();
                if (IsExiting || profile.GamePath.Length != 0 || string.IsNullOrEmpty(found)) return;
                profile.GamePath = found;
                GameExeManager.CustomPath = profile.GamePath;
                if (viewReady.Task.IsCompleted && page is 0 or 1) Render();
                else if (page == 5) UpdateLaunchButtons();
            });
        }
        if (IsExiting) return;
        await Guard(ResumeGames);
        _ = GuardAsync(() => home.RefreshAsync(profile));
        await Guard(ApplyPriority);
        await Guard(ConfigureFps);
        _ = startup.RunAsync(profile, session != null, SignAsync, RefreshNoteAsync);
    }

    private void ExitLauncher()
    {
        if (operation!=null || starting || stopping)
        {
            ShowMain();
            throw new InvalidOperationException("请先结束当前任务");
        }
        closing=true;
        Close();
    }

    private void TrayKeyboard(object? sender, MessageWindow.KeyboardEventReceivedEventArgs args)
    {
        if (args.KeyboardEvent==KeyboardEvent.ContextMenu) DispatcherQueue.TryEnqueue(ShowTrayMenu);
    }

    private void ShowTrayMenu()
    {
        if (IsExiting) return;
        _=GuardAsync(async ()=>
        {
            await home.RefreshGameStatusAsync(profile);
            if (IsExiting) return;
            if (trayMenu==null)
            {
                trayMenu=new TrayMenu(
                    ()=>stopping ? "正在结束…" : starting ? "启动中…" : home.IsGameRunning ? "游戏运行中" : LaunchBlock ?? "启动游戏",
                    ()=>_ = GuardAsync(LaunchFromTray),
                    ShowMain,
                    ()=>_ = Guard(()=> { ShowMain(); Navigate(4,11,true); }),
                    ()=>_ = Guard(ExitLauncher));
                trayMenu.Closed+=(_,_)=>trayMenu=null;
            }
            await trayMenu.ShowAtIconAsync(Tray.TrayIcon.Id,(ElementTheme)profile.Theme);
        });
    }

    private async Task LaunchFromTray()
    {
        ShowMain();
        await viewReady.Task;
        await home.RefreshGameStatusAsync(profile);
        if (LaunchBlock!=null && maintenanceWindow!=null) maintenanceWindow.Activate();
        else if (LaunchBlock!=null || home.IsGameRunning || starting || stopping) Navigate(0);
        else if (!Directory.Exists(profile.DirectoryPath)) Navigate(1,0);
        else await Launch(!profile.PlainLaunch);
    }

    public void ShowMain()
    {
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } p) p.Restore();
        Activate();
        // WinUI can raise Loaded before a tray-only window is ever shown.
        if (Root.IsLoaded) InitializeView();
    }

    internal async Task HandleCommandAsync(IEnumerable<string> arguments)
    {
        var command = arguments.Select(arg => arg.Trim('"')).FirstOrDefault(arg =>
            arg is "--launch" or "--plugins" or "--predownload" or "--game-update");
        try
        {
            if (command == "--plugins")
            {
                if (!Tray.IsCreated) Tray.ForceCreate(false);
            }
            else
            {
                ShowMain();
                await viewReady.Task;
            }
            bool first = initialization == null;
            await (initialization ??= InitializeServicesAsync());
            if (IsExiting) return;
            // Maintenance commands already query the same endpoint.
            if (first && command is not ("--predownload" or "--game-update")) _ = CheckGameVersionOnStartupAsync();
            switch (command)
            {
                case "--launch": await Launch(false); break;
                case "--plugins": await Launch(true); break;
                case "--predownload": await Maintain(Operation.Predownload); break;
                case "--game-update": await Maintain(Operation.Update); break;
            }
        }
        catch (Exception ex)
        {
            if (IsExiting) return;
            if (command == "--plugins") ShowMain();
            if (ex is OperationCanceledException) ShowNotice("已取消");
            else ShowNotice(ex.Message,InfoBarSeverity.Error);
        }
    }

    private void Save()
    {
        try { if (!badSettings) profile.Save(); }
        catch (Exception ex) { ShowNotice("设置保存失败 · " + ex.Message,InfoBarSeverity.Error); }
    }

    private void Render() => RenderPage(Remember(),false);

    private void RenderPage(ViewState state,bool jump)
    {
        pageSearch=state.Search;
        configFilter=state.Group;
        wishArchive=state.Archive;
        presetStrip=innerList=null;
        wishRows=null;
        sectionOffset=null;
        try
        {
            configWatcher?.Dispose();
            configWatcher=null;
            sidebarChoice=null;
            activeAccentPicker=null;
            accountStats=null;
            updateSignAction=null;
            settingAnchors.Clear();
            searchRows.Clear();
            ClearHighlight();
            PluginCommands.Visibility=Show(page==2);
            ConfigHeader.Visibility=Show(page==5);
            ConfigCommands.Content=null;
            PositionFeedback();
            Toolbar.Children.Clear();
            HomeInfo.Children.Clear();
            Body.Children.Clear();
            Tabs.Children.Clear();
            Scene.Visibility=page==0 ? Visibility.Visible : Visibility.Collapsed;
            Workspace.Visibility=page==0 ? Visibility.Collapsed : Visibility.Visible;
            MainNav.SelectedItem=navigation[page];
            UpdateAccountFooter();
            PageHead.Visibility=Show(page is not (0 or 4 or 5 or 6) && !(page==1 && sections[1]==0) && !(page==3 && sections[3]==0));
            SettingsNavigationView.Visibility=Show(page==4);
            ContentHost.Margin=page switch
            {
                4=>new Thickness(32,20,26,0), 2=>new Thickness(24,24,18,24), 1=>new Thickness(32,22,26,12), 3=>new Thickness(40,34,34,24),
                6=>new Thickness(24,12,18,24), 7=>new Thickness(36,24,30,0),
                _=>new Thickness(32,24,26,24)
            };
            // Keep the title and body in one centered column, including the scrollbar gutter.
            const double gutter=6;
            ContentHost.MaxWidth=page switch
            {
                3 when sections[3]==0 => 1120+gutter,
                4 => 980+gutter,
                7 or 8 => 1000+gutter,
                _ => double.PositiveInfinity
            };
            PageHead.Margin=new Thickness(0,0,gutter,page==7 ? 36 : 16);
            Body.Spacing=page switch { 4 or 6 or 7=>24, 1 or 3=>18, _=>16 };
            Body.Margin=new Thickness(0,0,gutter,page switch { 4=>40,7=>48,_=>8 });
            Scroll.IsTabStop=page==4;
            UpdateChrome();
            Heading.Text = LocalText.Label(PageTitles[page]);
            switch (page)
            {
                case 0: HomePage(); break;
                case 1: GamePage(); break;
                case 2: PluginsPage(); break;
                case 3: ToolsPage(); break;
                case 4: SettingsPage(); break;
                case 5: ConfigPage(); break;
                case 6: AccountsPage(); break;
                case 7: OtherPage(); break;
                case 8: HelpPage(); break;
            }
            RestorePosition(state,jump);
        }
        catch (Exception ex) { ShowNotice(ex.Message,InfoBarSeverity.Error); }
    }

    private Task Guard(Action callback) => GuardAsync(() => { callback(); return Task.CompletedTask; });
    private async Task GuardAsync(Func<Task> callback)
    {
        try { await callback(); }
        catch (OperationCanceledException) { ShowNotice("已取消"); }
        catch (Exception ex) { ShowNotice(ex.Message,InfoBarSeverity.Error); }
    }

    private static TextBlock Text(string text, int size = 14) =>
        new() { Text = text, FontFamily=(FontFamily)Application.Current.Resources["AppGlobalFont"], FontSize = size, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };

    private TextBlock Bound(string property)
    {
        var text = Text("");
        text.SetBinding(TextBlock.TextProperty, new Binding { Source = home, Path = new PropertyPath(property), Mode = BindingMode.OneWay });
        return text;
    }

    private void Card(string title, params UIElement[] items)
    {
        bool section = page is 4 or 7;
        var stack = Stack(section ? 0 : 16);
        var card=Glass(stack,24);
        if (section && title.Length>0)
        {
            var heading=new TextBlock { Text=LocalText.Label(title),Style=StyleFor("SectionHeaderStyle") };
            var block=Stack(0,heading,card);
            if (page==4)
            {
                settingAnchors[title]=block;
                foreach (var item in items) IndexSettings(title,item);
            }
            Body.Children.Add(block);
        }
        else
        {
            if (title.Length>0)
            {
                var heading=Text(LocalText.Label(title),16);
                heading.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
                stack.Children.Add(Line(10,Icon(SectionIcon(title),18),heading));
            }
            Body.Children.Add(card);
        }
        AppendRows(stack,items,section);
    }

    private void AppendRows(StackPanel stack,UIElement[] items,bool section)
    {
        foreach (var item in items)
        {
            if (section && stack.Children.Count>0)
                stack.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle { Style=StyleFor("RowDividerStyle") });
            stack.Children.Add(item);
        }
    }

    private Button ButtonFor(string label, Func<Task> action, bool accent = false)
    {
        var b = new Button { Content = LocalText.Label(label) };
        if (accent) b.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        b.Click += async (_,_) =>
        {
            b.IsEnabled = false;
            try { await GuardAsync(action); }
            finally { b.IsEnabled = true; }
        };
        return b;
    }

    private Button Click(string label, Action action) => ButtonFor(label, () => Guard(action));

    private ComboBox Choice(string title, string[] choices, int value, Action<int> changed)
    {
        var control = new ComboBox { Header = title.Length == 0 ? null : LocalText.Label(title), ItemsSource = choices.Select(LocalText.Label).ToArray(), SelectedIndex = Math.Clamp(value, 0, choices.Length - 1), MinWidth = 135 };
        control.SelectionChanged += async (_,_) =>
        {
            if (control.SelectedIndex >= 0) await Guard(() => { changed(control.SelectedIndex); Save(); });
        };
        return control;
    }

    private TextBox Field(string title, string text, Action<string>? update = null, double width = 0)
    {
        var box = new TextBox { Header = title.Length == 0 ? null : LocalText.Label(title), Text = text, MinWidth = 120 };
        if (width > 0) box.Width = width;
        if (update != null) box.LostFocus += async (_,_) => await Guard(() => { update(box.Text.Trim()); Save(); });
        return box;
    }

    private Task<bool> Dialog(string title,object content,string accept="确认") =>
        ShowDialog(new ContentDialog {Title=LocalText.Label(title),Content=content,
            PrimaryButtonText=LocalText.Label(accept),CloseButtonText=LocalText.Label("取消")});

    private async Task<bool> ShowDialog(ContentDialog dialog)
    {
        await dialogs.WaitAsync();
        try
        {
            ShowMain();
            dialog.XamlRoot=Root.XamlRoot;
            dialog.RequestedTheme=Root.RequestedTheme;
            try { return await dialog.ShowAsync() == ContentDialogResult.Primary; }
            finally { dialog.Content=null; }
        }
        finally { dialogs.Release(); }
    }

    private Task<bool> Confirm(string message) => Confirm(message,"请确认","确认");

    private Task<bool> Confirm(string message,string title,string accept)
    {
        var source = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!DispatcherQueue.TryEnqueue(async () =>
        {
            try { source.SetResult(await Dialog(title,Text(message),accept)); }
            catch (Exception e) { source.SetException(e); }
        })) source.SetCanceled();
        return source.Task;
    }

    private async Task<string?> Pick(params string[] extensions)
    {
        var picker = new FileOpenPicker(AppWindow.Id);
        foreach (var ext in extensions) picker.FileTypeFilter.Add(ext);
        return (await picker.PickSingleFileAsync())?.Path;
    }

    private async Task<string?> Folder() =>
        (await new FolderPicker(AppWindow.Id).PickSingleFolderAsync())?.Path;

    private async Task<string?> SaveFile(string name,string ext)
    {
        var picker = new FileSavePicker(AppWindow.Id) { SuggestedFileName=name, DefaultFileExtension=ext };
        picker.FileTypeChoices.Add(name,new List<string> { ext });
        return (await picker.PickSaveFileAsync())?.Path;
    }

    private static void OpenFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
    }

    private void Notify(string message)
    {
        ShowNotice(message,InfoBarSeverity.Success);
        if (profile.Notifications && !AppWindow.IsVisible)
            Tray.ShowNotification("原神英灵殿",message,NotificationIcon.Info);
    }
}
