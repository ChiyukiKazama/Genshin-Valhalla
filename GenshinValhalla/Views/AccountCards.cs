using System.Text.Json;

namespace GenshinValhalla;

public sealed record NoteRow(string Image,string Label,string Value,double ValueSize);

public sealed partial class MainWindow
{
    private static readonly (string Key,string Label,string Icon)[] NoteFields =
    [
        ("树脂","树脂","Resin"), ("委托","每日委托","DailyTasks"), ("洞天宝钱","洞天宝钱","HomeCoin"),
        ("派遣完成","探索派遣","Expeditions"), ("参量质变仪","参量质变仪","Transformer")
    ];
    private const int MaxHomeFields=3;
    private IEnumerable<(string Key,string Label,string Icon)> HomeFields =>
        NoteFields.Where(field=>!profile.HiddenNoteFields.Contains(field.Key)).Take(MaxHomeFields);
    private DailyNoteData? lastNote;
    private string noteError="",previousSummary="";
    private bool renewing;
    private Action? updateSignAction;

    private void ConfigureAccountCards()
    {
        CalendarButton.Click+=async (_,_)=>await GuardAsync(ShowRewardsAsync);
        SignSettingsButton.Click+=async (_,_)=>await GuardAsync(CheckinOptions);
        OpenCheckinCard.Click+=async (_,_)=>await Guard(OpenSignDetails);
        SignStateButton.Click+=async (_,_)=>await Guard(OpenSignDetails);
        OpenDailyNoteCard.Click+=async (_,_)=>await Guard(OpenNote);
        var dayTimer=new DispatcherTimer { Interval=TimeSpan.FromMinutes(1) };
        dayTimer.Tick+=(_,_)=> { if (signDate!=SignDay) ResetCheckin(); };
        dayTimer.Start();
        Closed+=(_,_)=>dayTimer.Stop();
        SignQueryButton.Click+=async (_,_)=>await GuardAsync(QuerySignAsync);
        CheckinRefreshButton.Click+=async (_,_)=>await GuardAsync(RefreshLoginAsync);
        CheckinButton.Click+=async (_,_)=>await GuardAsync(session==null ? AddAccount : SignAsync);
        DailyNoteRefreshButton.Click+=async (_,_)=>await GuardAsync(RefreshNoteFromUiAsync);
        CheckinButton.SizeChanged+=(_,e)=>
        {
            var side=e.NewSize.Height;
            if (side<=0) return;
            CheckinButton.CornerRadius=new CornerRadius(Math.Min(side,e.NewSize.Width)/2);
            CheckinRefreshButton.Width=CheckinRefreshButton.Height=side;
            CheckinRefreshButton.CornerRadius=new CornerRadius(side/3);
        };
    }

    private void LayoutAccountCards()
    {
        bool paired=!profile.HideSign && !profile.HideNote;
        bool stack=paired && HomeLeft.Width<332;
        Grid.SetColumn(DailyNoteCard,paired && !stack ? 1 : 0);
        Grid.SetRow(DailyNoteCard,stack ? 1 : 0);
        DailyNoteCard.Width=paired && !stack ? 140 : double.NaN;
        DailyNoteCard.Margin=new Thickness(paired && !stack ? 12 : 0,stack ? 12 : 0,0,0);
    }

    private void UpdateAccountCards()
    {
        HomeInfo.Visibility=Show(HomeInfo.Children.Count>0);
        AccountCards.Visibility=Show(!profile.HideAccountCard && (!profile.HideNote || !profile.HideSign));
        CheckinCard.Visibility=Show(!profile.HideSign);
        DailyNoteCard.Visibility=Show(!profile.HideNote);
        CheckinHeading.Text=LocalText.Label("签到");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(OpenDailyNoteCard,LocalText.Label("实时便笺"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(OpenCheckinCard,LocalText.Label("签到详情"));
        Describe(CalendarButton,"奖励日历");
        Describe(SignSettingsButton,"签到项目");
        Describe(CheckinRefreshButton,"刷新登录状态");
        bool loggedIn=session!=null;
        bool busy=signing || renewing || querying;
        SignQueryButton.IsEnabled=loggedIn && !busy;
        Describe(SignQueryButton,"刷新签到状态");
        CalendarButton.IsEnabled=session?.Current!=null && !busy;
        SignSettingsButton.IsEnabled=!busy;
        CheckinRefreshButton.IsEnabled=loggedIn && !busy;
        CheckinButton.IsEnabled=!busy;
        CheckinButtonText.Text=!loggedIn ? LocalText.Label("登录米游社") : signing ? "签到中…" :
            SignedToday ? LocalText.Label("今日已签到")+" ✓" : CanRetry ? "重试失败项" : LocalText.Label("立即签到");
        updateSignAction?.Invoke();
        if (home.Checkin.Length==0)
        {
            SignStatus.Text=loggedIn ? "未查询" : LocalText.Label("未登录");
            SignSummary.Text=!loggedIn ? LocalText.Label("请先登录") : profile.BatchCheckin ? LocalText.Label("批量签到") : session!.Current?.Nickname ?? "米游社";
            SignStateGlyph.Glyph="\uE946";
        }
        CheckinEmptyText.Text=renewing ? "正在刷新登录状态…" : signProgress;
        ShowCardData(CheckinDataPanel,CheckinEmptyText,!busy);
        var details=home.Checkin.Length>0 ? home.Checkin : session?.Display ?? "登录米游社";
        ToolTipService.SetToolTip(SignStateButton,details+"\n点击查看账号与签到详情");
        ToolTipService.SetToolTip(OpenCheckinCard,LocalText.Label("签到详情"));
        UpdateNoteCard();
    }

    private void SetSignStatus(string title,string summary,string detail,bool done=false,bool failed=false)
    {
        SignStatus.Text=LocalText.Label(title);
        SignSummary.Text=summary;
        SignStateGlyph.Glyph=done ? "\uE73E" : failed ? "\uE7BA" : "\uE946";
        home.Checkin=detail;
        UpdateAccountCards();
    }

    private async Task RefreshLoginAsync()
    {
        if (session is not { } user || signing || renewing) return;
        if (user.Passport==null) { await LoginAsync(user); return; }
        renewing=true;
        UpdateAccountCards();
        try
        {
            await RenewAsync(user);
            if (StillCurrent(user)) ShowNotice("登录状态已刷新",InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            if (StillCurrent(user)) ShowNotice("刷新登录状态失败 · "+ex.Message,InfoBarSeverity.Error);
        }
        finally { renewing=false; UpdateAccountCards(); }
    }

    private void LoadCachedNote()
    {
        lastNote=null;
        previousSummary=noteError="";
        if (session?.Current!=null && profile.Notes.TryGetValue(NoteKey,out var saved))
        {
            // 旧摘要只在详情中显示，刷新成功后用结构化数据替换。
            if (saved.ValueKind==JsonValueKind.String) previousSummary=saved.GetString() ?? "";
            else if (saved.ValueKind==JsonValueKind.Object)
            {
                try { lastNote=saved.Deserialize<DailyNoteData>(); }
                catch (JsonException) { noteError="便笺缓存无效，请刷新"; }
            }
        }
        UpdateNoteCard();
    }

    private static void ShowCardData(FrameworkElement panel,TextBlock hint,bool visible)
    {
        if (panel.IsHitTestVisible==visible) return;
        panel.IsHitTestVisible=visible;
        hint.IsHitTestVisible=!visible;
        const Microsoft.UI.Xaml.Media.Animation.EasingMode ease=Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseInOut;
        Motion.Fade(panel,visible ? 1 : 0,300,ease);
        Motion.Fade(hint,visible ? 0 : .8,300,ease);
    }

    private void UpdateNoteCard()
    {
        var role=session?.Current;
        var data=lastNote?.Rows([]).ToDictionary(row=>row.Image,row=>row.Value);
        // Keep the same row heights while the empty/loading layer is visible.
        var rows=HomeFields.Select(field=>
        {
            var value=data?.GetValueOrDefault(field.Icon) ?? "—";
            return new NoteRow($"ms-appx:///Assets/DailyNote/{field.Icon}.png",LocalText.Label(field.Label),value,
                field.Icon=="Transformer" && value.Length>=8 ? 12 : 13);
        }).ToArray();
        var empty=session==null ? LocalText.Label("请先登录") : role==null ? "未绑定国服原神角色" :
            lastNote!=null ? "已隐藏所有项目" : previousSummary.Length>0 ? "请刷新便笺" : LocalText.Label("暂无便笺数据");
        var summary=lastNote!=null && role!=null ? lastNote.Describe(role,[]) :
            previousSummary.Length>0 ? previousSummary : empty;
        home.Note=noteError.Length==0 ? summary : $"刷新失败 · {noteError}\n{summary}";
        RefreshAccountStats();
        if (DailyNoteDataPanel.ItemsSource is not NoteRow[] old || !old.SequenceEqual(rows))
            DailyNoteDataPanel.ItemsSource=rows;
        ShowCardData(DailyNoteDataPanel,DailyNoteEmptyText,!refreshing && lastNote!=null && rows.Length>0);
        DailyNoteEmptyText.Text=refreshing ? "正在刷新…" : noteError.Length>0 ? "刷新失败" : empty;
        NoteHeading.Text=noteError.Length>0 && lastNote!=null && rows.Length>0 ? "便笺 · 缓存" : LocalText.Label("便笺");
        NoteRefreshGlyph.Glyph=refreshing ? "\uE823" : "\uE72C";
        DailyNoteRefreshButton.IsEnabled=!refreshing;
        Describe(DailyNoteRefreshButton,session==null ? "登录米游社" : role==null ? "切换账号" : "刷新便笺");
        ToolTipService.SetToolTip(OpenDailyNoteCard,home.Note);
    }

    private Task RefreshNoteFromUiAsync() => session?.Current==null ? AccountMenu() : RefreshNoteAsync();

    private async Task RefreshNoteAsync()
    {
        if (refreshing || session is not { Current: not null } current) return;
        refreshing=true;
        UpdateNoteCard();
        try
        {
            var note=await WithRenewal(current,Community.DailyNote);
            if (!StillCurrent(current)) return;
            lastNote=note;
            previousSummary=noteError="";
            profile.Notes[NoteKey]=JsonSerializer.SerializeToElement(note);
            Save();
        }
        catch (Exception e) { if (StillCurrent(current)) noteError=e.Message; }
        finally { refreshing=false; UpdateNoteCard(); }
    }
}
