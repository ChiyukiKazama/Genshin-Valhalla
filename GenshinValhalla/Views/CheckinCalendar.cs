using Microsoft.UI.Xaml.Media.Imaging;

namespace GenshinValhalla;

public sealed partial class MainWindow
{
    private Window? calendarWindow;

    private async Task ShowRewardsAsync()
    {
        if (calendarWindow!=null) { calendarWindow.Activate(); return; }
        if (session is not { Current:not null } user) return;
        var title=Strong(LocalText.Label("奖励日历"));
        title.Margin=new Thickness(16,0,0,0);
        var role=ButtonFor(user.Display,AccountMenu);
        role.Margin=new Thickness(16,8,16,16);
        role.HorizontalAlignment=HorizontalAlignment.Stretch;
        var rewards=new GridView { Padding=new Thickness(16,0,16,16),SelectionMode=ListViewSelectionMode.None,
            HorizontalAlignment=HorizontalAlignment.Center,IsItemClickEnabled=false };
        var status=Text("正在读取奖励…");
        status.HorizontalAlignment=HorizontalAlignment.Center;
        var makeUp=new Button { Content=LocalText.Label("补签"),Padding=new Thickness(24,6,24,6),Margin=new Thickness(0,16,0,16),
            HorizontalAlignment=HorizontalAlignment.Center,IsEnabled=false };
        var panel=new Grid { RequestedTheme=Root.RequestedTheme };
        foreach (var height in new[] { new GridLength(40),GridLength.Auto,new GridLength(1,GridUnitType.Star),GridLength.Auto })
            panel.RowDefinitions.Add(new RowDefinition { Height=height });
        void Add(FrameworkElement item,int row) { Grid.SetRow(item,row); panel.Children.Add(item); }
        Add(title,0);
        Add(role,1);
        Add(rewards,2);
        Add(status,2);
        Add(makeUp,3);
        var window=calendarWindow=new Window { Title=LocalText.Label("奖励日历"),Content=panel,SystemBackdrop=new MicaBackdrop() };
        window.ExtendsContentIntoTitleBar=true;
        window.SetTitleBar(title);
        SetWindowIcon(window);
        window.AppWindow.Resize(new Windows.Graphics.SizeInt32(680,720));
        window.Closed+=(_,_)=>calendarWindow=null;
        bool Active()=>calendarWindow==window && StillCurrent(user);

        async Task Load()
        {
            try
            {
                var calendar=await WithRenewal(user,Community.RewardsAsync);
                if (!Active()) return;
                title.Text=$"{calendar.Month} 月签到奖励　·　已签到 {calendar.Days} 天　·　"+(calendar.Signed ? "今日已签到" : "今日未签到");
                rewards.Items.Clear();
                foreach (var reward in calendar.Rewards)
                {
                    var image=new Image { Width=56,Height=52,Stretch=Stretch.Uniform };
                    if (Uri.TryCreate(reward.Icon,UriKind.Absolute,out var url) && url.Scheme==Uri.UriSchemeHttps &&
                        (url.Host.EndsWith(".mihoyo.com",StringComparison.OrdinalIgnoreCase) ||
                         url.Host.EndsWith(".miyoushe.com",StringComparison.OrdinalIgnoreCase)))
                        image.Source=new BitmapImage(url);
                    var count=Strong("x"+reward.Count,12);
                    count.HorizontalAlignment=HorizontalAlignment.Center;
                    var tile=new Border {Width=72,Height=88,Margin=new Thickness(4),CornerRadius=new CornerRadius(8),
                        Background=new SolidColorBrush(Windows.UI.Color.FromArgb(26,136,136,136)),
                        Child=Stack(4,image,count),Padding=new Thickness(0,8,0,0)};
                    Describe(tile,reward.Name);
                    rewards.Items.Add(tile);
                }
                status.Visibility=Visibility.Collapsed;
                makeUp.IsEnabled=true;
            }
            catch (Exception ex) { if (Active()) { status.Text=ex.Message; status.Visibility=Visibility.Visible; } }
        }

        makeUp.Click+=async (_,_) =>
        {
            if (!Active()) return;
            makeUp.IsEnabled=false;
            async Task<bool> ConfirmCost(int remaining,int cost)
            {
                if (!Active()) return false;
                var confirmation=new ContentDialog { XamlRoot=panel.XamlRoot,Title=LocalText.Label("补签"),PrimaryButtonText="确认补签",CloseButtonText="取消",
                    Content=$"{user.Display}\n本月剩余可补签 {remaining} 次，本次消耗 {cost} 米游币。确定要补签吗？" };
                return await confirmation.ShowAsync()==ContentDialogResult.Primary && Active();
            }
            try
            {
                if (await WithRenewal(user,s=>Community.MakeUpAsync(s,ConfirmCost)) && Active())
                {
                    makeUp.Content="补签成功";
                    await Load();
                }
            }
            catch (Exception e)
            {
                if (Active()) await new ContentDialog { XamlRoot=panel.XamlRoot,Content=e.Message,CloseButtonText="关闭" }.ShowAsync();
            }
            finally { if (Active()) makeUp.IsEnabled=true; }
        };
        window.Activate();
        await Load();
    }
}
