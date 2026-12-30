using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace GenshinValhalla;

public sealed partial class MainWindow
{
    private static TextBlock Strong(string text,int size=14)
    {
        var block=Text(text,size);
        block.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
        return block;
    }

    private static Grid Columns(int count,params FrameworkElement[] children)
    {
        var grid=new Grid {ColumnSpacing=12,RowSpacing=12};
        for (int i=0;i<count;i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i=0;i<children.Length;i++)
        {
            if (i%count==0) grid.RowDefinitions.Add(new RowDefinition {Height=GridLength.Auto});
            Grid.SetRow(children[i],i/count);
            Grid.SetColumn(children[i],i%count);
            grid.Children.Add(children[i]);
        }
        return grid;
    }

    private Button Tool(string title,string detail,string glyph,Func<Task> action,bool game=false)
    {
        bool fluent=game && glyph is "\uF18D" or "\uEAC8";
        var icon=Icon(glyph,fluent ? 27.5 : game ? 22 : 24);
        if (fluent) icon.FontFamily=(FontFamily)Application.Current.Resources["FluentIconsFont"];
        return Tool(title,detail,icon,ButtonFor(title,action),game);
    }

    private Button Tool(string title,string detail,IconElement icon,Button button,bool game)
    {
        AutomationProperties.SetName(button,title);
        button.Style=StyleFor(game ? "SafeToolCardButtonStyle" : "ToolCardButtonStyle");
        var description=new TextBlock { Style=StyleFor("SecondaryLabel"), Text=LocalText.Label(detail),
            FontSize=game ? 11 : 13,TextWrapping=TextWrapping.Wrap,MaxLines=2,TextTrimming=TextTrimming.CharacterEllipsis };
        FrameworkElement symbol=icon;
        if (!game) symbol=new Border { Style=StyleFor("ToolIconBox"),Child=symbol };
        var label=Stack(4,Strong(LocalText.Label(title),game ? 14 : 17),description);
        label.VerticalAlignment=VerticalAlignment.Center;
        var row=Pair(symbol,label,true);
        row.ColumnSpacing=game ? 16 : 14;
        button.Content=row;
        return button;
    }

    private void ToolboxPage()
    {
        Body.Children.Add(Strong(LocalText.Label("工具箱"),32));
        Body.Children.Add(Glass(Stack(14,Strong("数据分析",16),
            Columns(2,Tool("祈愿记录","导入 UIGF 与抽卡分析","\uE9D2",()=>Guard(()=>Navigate(3,1))),
                Tool("游戏时长","按日查看游戏时间","\uE917",()=>Guard(()=>Navigate(3,3))))),18));
        Body.Children.Add(Glass(Stack(14,Strong("实用工具",16),
            Columns(2,Tool("实时便笺","查看最近一次刷新结果","\uE8A5",()=>Guard(OpenNote)),
                Tool("系统诊断","硬件信息与内存管理","\uE9D9",()=>Guard(()=>Navigate(3,2))))),18));
    }

    private StackPanel? accountStats;

    private void RefreshAccountStats()
    {
        if (accountStats==null) return;
        var host=accountStats.Children;
        host.Clear();
        var icon=Icon("\uE90A");
        icon.Style=StyleFor("AccentIconStyle");
        var heading=Line(8,icon,Strong(LocalText.Label("实时便笺")));
        host.Add(lastNote==null ? heading : Pair(heading,Muted(lastNote.Updated.LocalDateTime.ToString("g"))));
        if (lastNote==null)
        {
            host.Add(Text(home.Note));
            return;
        }
        if (noteError.Length>0) host.Add(Text("刷新失败 · "+noteError));
        var stats=lastNote.Rows([]).Select(row=>(row.Label,row.Value)).ToList();
        if (lastNote.Finished!=null) stats.Add(("派遣完成",lastNote.Finished));
        var items=stats.Select(stat=>
        {
            var tile=new StackPanel { Style=StyleFor("AccountStatistic") };
            tile.Children.Add(new TextBlock { Style=StyleFor("SecondaryLabel"),Text=LocalText.Label(stat.Label),FontSize=12 });
            var number=Strong(stat.Value,stat.Label=="参量质变仪" && stat.Value.Length>=8 ? 16 : 20);
            number.IsTextSelectionEnabled=true;
            number.TextWrapping=TextWrapping.NoWrap;
            tile.Children.Add(new Viewbox
            {
                Child=number,StretchDirection=StretchDirection.DownOnly,HorizontalAlignment=HorizontalAlignment.Left
            });
            return tile;
        }).ToArray();
        var grid=Columns(3,items);
        grid.ColumnSpacing=grid.RowSpacing=8;
        host.Add(grid);
    }

    private Grid AccountDetails(Session user)
    {
        var details=Stack(6,Muted(user.Current==null ? "未绑定原神角色" : $"UID  {user.Current.Uid}"),
            Muted($"{accounts.Count} 个账号 · {user.Roles.Length} 个原神角色"));
        details.VerticalAlignment=VerticalAlignment.Center;
        var title="MiyousheQr_Title".GetLocalized();
        var scan=Click(title,OpenScreenQr);
        scan.ContentTemplate=(DataTemplate)Root.Resources["ScreenQrButtonContent"];
        scan.MinWidth=144;
        scan.MinHeight=40;
        scan.Padding=new Thickness(14,8,14,8);
        scan.HorizontalAlignment=HorizontalAlignment.Right;
        scan.HorizontalContentAlignment=HorizontalAlignment.Center;
        scan.VerticalAlignment=VerticalAlignment.Center;
        AutomationProperties.SetName(scan,title);

        var row=Pair(details,scan);
        row.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
        var available=new Windows.Foundation.Size(double.PositiveInfinity,double.PositiveInfinity);
        details.Measure(available);
        scan.Measure(available);
        double required=details.DesiredSize.Width+12+scan.DesiredSize.Width;
        row.SizeChanged+=(_,e)=>
        {
            bool stack=e.NewSize.Width<required;
            row.RowSpacing=stack ? 8 : 0;
            row.ColumnSpacing=stack ? 0 : 12;
            Grid.SetColumn(scan,stack ? 0 : 1);
            Grid.SetRow(scan,stack ? 1 : 0);
        };
        return row;
    }

    private void AccountsPage()
    {
        if (session==null)
        {
            var icon=Icon("\uE77B",64);
            icon.Opacity=.7;
            var caption=Strong("未登录米游社",20);
            caption.HorizontalAlignment=HorizontalAlignment.Center;
            var login=SymbolButton("登录米游社","\uE710",AddAccount);
            login.Padding=new Thickness(32,12,32,12);
            login.HorizontalAlignment=HorizontalAlignment.Center;
            var welcome=Stack(24,icon,caption,login);
            welcome.Margin=new Thickness(0,48,0,0);
            welcome.HorizontalAlignment=HorizontalAlignment.Center;
            Body.Children.Add(welcome);
            Body.Children.Add(GameAccounts());
            return;
        }

        Button AccountAction(string text,string glyph,Func<Task> run,bool fluent=false,bool checkin=false)
        {
            var button=ButtonFor(text,run);
            button.Style=StyleFor("ActionButtonStyle");
            var icon=Icon(glyph,fluent ? 20 : 16);
            if (fluent) icon.FontFamily=(FontFamily)Application.Current.Resources["FluentIconsFont"];
            var label=Text(LocalText.Label(text));
            var caption=Line(8,icon,label);
            caption.HorizontalAlignment=HorizontalAlignment.Center;
            button.Content=caption;
            button.Shadow=new ThemeShadow();
            button.Translation=new System.Numerics.Vector3(0,0,32);
            AutomationProperties.SetName(button,text);
            if (checkin)
            {
                updateSignAction=()=>
                {
                    label.Text=CheckinButtonText.Text;
                    button.IsEnabled=CheckinButton.IsEnabled;
                    AutomationProperties.SetName(button,label.Text);
                };
                updateSignAction();
            }
            return button;
        }

        if (!avatarChecked) _=RefreshPortraitAsync(true,loadCache:AccountAvatar.ProfilePicture==null);
        var avatar=AccountPortrait(session);
        var name=Strong(session.Current?.Nickname ?? session.Display,20);
        name.MaxLines=1;
        var refreshTitle="Avatar_Sync".GetLocalized();
        var refresh=ButtonFor(refreshTitle,()=>RefreshPortraitAsync(true,manual:true));
        refresh.Style=(Style)Application.Current.Resources["SubtleButtonStyle"];
        refresh.ContentTemplate=(DataTemplate)Root.Resources["AvatarRefreshContent"];
        refresh.Width=refresh.Height=30;
        refresh.Padding=new Thickness(0);
        refresh.CornerRadius=new CornerRadius(4);
        Describe(refresh,refreshTitle);
        var pendant=new ToggleButton
        {
            Template=(ControlTemplate)Root.Resources["AvatarPendantToggle"],
            Width=refresh.Width,Height=refresh.Height,CornerRadius=refresh.CornerRadius,
            IsChecked=profile.ShowAvatarPendant
        };
        Describe(pendant,"Account_SyncAvatarPendant".GetLocalized());
        pendant.Click+=(_,_)=> { SetPendant(pendant.IsChecked==true); Save(); };
        var identity=Stack(8,Pair(name,Line(6,refresh,pendant)),AccountDetails(session));
        identity.VerticalAlignment=VerticalAlignment.Center;
        var heading=Pair(avatar,identity,true);
        heading.ColumnSpacing=16;
        var actions=Stack(8,
            AccountAction("签到","\uF21C",SignAsync,true,checkin:true),
            AccountAction("刷新便笺","\uE72C",RefreshNoteFromUiAsync),
            AccountAction("管理账号与角色","\uE77B",AccountMenu),
            AccountAction("添加账号","\uE710",AddAccount),
            AccountAction("签到项目","\uE713",CheckinOptions),
            AccountAction("独立便笺窗口","\uF56B",()=>Guard(OpenNote),true));
        var left=Stack(24,Glass(heading,20),actions);
        var sign=Bound(nameof(home.Checkin));
        sign.IsTextSelectionEnabled=true;
        var pending=Muted("未查询");
        void DisplayStatus()
        {
            sign.Visibility=Show(sign.Text.Length>0);
            pending.Visibility=Show(sign.Text.Length==0);
        }
        sign.RegisterPropertyChangedCallback(TextBlock.TextProperty,(_,_)=>DisplayStatus());
        DisplayStatus();
        accountStats=Stack(16);
        RefreshAccountStats();
        var right=Stack(24,
            Glass(accountStats,20),
            Glass(Stack(12,Strong(LocalText.Label("签到"),14),sign,pending),20),
            GameAccounts());
        var columns=Columns(2,left,right);
        columns.ColumnSpacing=columns.RowSpacing=24;
        columns.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
        columns.SizeChanged+=(_,e)=>
        {
            bool narrow=e.NewSize.Width<700;
            columns.ColumnSpacing=narrow ? 0 : 24;
            columns.ColumnDefinitions[0].Width=new GridLength(4.5,GridUnitType.Star);
            columns.ColumnDefinitions[1].Width=narrow ? new GridLength(0) : new GridLength(5.5,GridUnitType.Star);
            Grid.SetColumn(right,narrow ? 0 : 1);
            Grid.SetRow(right,narrow ? 1 : 0);
        };
        Body.Children.Add(columns);
    }

    private void OtherPage()
    {
        Card("快捷方式",Setting("桌面快捷方式",ShortcutMenu(),"选择普通启动或注入启动。","\uF669"));
        Card("本地数据",
            Setting("存储位置",Click("管理存储",()=>Navigate(4,10)),"更改数据或缓存位置。","\uF418"));
        Card("系统诊断",
            Setting("系统信息",Click("查看",()=>Navigate(3,2)),"查看系统版本、硬件信息与内存占用。","\uF5E0"),
            Setting("本机 MCP",Click("设置",()=>Navigate(4,11)),"管理本地工具访问。","\uE999"));
    }

    private void HelpPage()
    {
        Card("启动游戏",Text("在游戏设置中选择游戏目录或 EXE。点击首页启动按钮左侧的圆形按钮，在「启动参数」中选择注入启动或普通启动。首页和注入设置共用启动方式，与「启用注入」开关联动。"),
            Click("游戏设置",()=>Navigate(1,0)));
        Card("注入设置",Text("先选配置目标，按名称或配置键搜索。开关即时保存，文本按回车或移开焦点保存。点击快捷键后按新键，退格清除，Esc 取消。"),
            SplitAction("主插件",()=>EditConfig(MainPlugin()),("插件管理",()=>Guard(()=>Navigate(2,0)))));
        Card("预下载与提前合并",Text("启动时会在后台检查一次游戏版本，断网时沿用上次结果。首页有下载箭头时可预下载。下载完成后，关闭游戏并点击勾号进入合并确认。也可以在「游戏设置」手动检查和合并。"),
            Click("游戏设置",()=>Navigate(1,0)));
        Card("米游社",Text("默认不执行启动签到与刷新便笺。登录后，可在米游社设置中分别开启。断网时显示上次的便笺数据。"),
            Click("账户设置",()=>Navigate(6)));
    }
}
