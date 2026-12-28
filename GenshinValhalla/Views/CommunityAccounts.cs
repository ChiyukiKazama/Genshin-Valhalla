namespace GenshinValhalla;

public sealed partial class MainWindow
{
    private readonly SemaphoreSlim renewal=new(1);
    private readonly List<Session> accounts=[];
    private Window? noteWindow;
    private Views.MiyousheQrWindow? screenQrWindow;
    internal bool IsExiting { get; private set; }

    internal bool IsActiveLogin(Session user) => session is { } current && current.DeviceId==user.DeviceId &&
        current.Identity==user.Identity && current.Passport==user.Passport;

    private void OpenScreenQr()
    {
        if (session==null) return;
        if (screenQrWindow==null)
        {
            screenQrWindow=new Views.MiyousheQrWindow(this,session);
            screenQrWindow.Closed+=(_,_)=>screenQrWindow=null;
        }
        screenQrWindow.Activate();
    }

    private void LoadAccounts()
    {
        var data=Storage.Read<Session[]>("community.dat",true);
        if (data==null) return;
        if (data.Any(s=>s?.Roles==null || s.Index<0 || s.Index>=Math.Max(1,s.Roles.Length)))
            throw new InvalidDataException("无法读取米游社角色");
        accounts.AddRange(data);
        session=accounts.FirstOrDefault();
        SelectPortrait(false);
    }

    // The selected session is first. All accounts remain protected by the current Windows user.
    private void SetSession(Session? next, bool signedIn=false)
    {
        calendarWindow?.Close();
        var previous=session;
        var updated=accounts.ToList();
        if (next!=null)
        {
            var prior=updated.Find(s=>s.Identity==next.Identity);
            if (prior!=null && prior.DeviceId!=next.DeviceId)
                next=next with { Games=prior.Games,SignCommunity=prior.SignCommunity,IncludeInBatch=prior.IncludeInBatch };
            updated.RemoveAll(s=>s.Identity==next.Identity);
            updated.Insert(0,next);
        }
        else if (session!=null) updated.Remove(session);
        if (updated.Count==0) File.Delete(Storage.PathFor("community.dat"));
        else Storage.Write("community.dat",updated,true);
        foreach (var removed in accounts.Where(a=>!updated.Any(s=>s.DeviceId==a.DeviceId)))
            foreach (var key in profile.Notes.Keys.Where(k=>k.StartsWith(removed.DeviceId+"/")).ToArray())
                profile.Notes.Remove(key);
        accounts.Clear();
        accounts.AddRange(updated);
        session=accounts.FirstOrDefault();
        if (previous==null || !IsActiveLogin(previous))
        {
            screenQrWindow?.Close();
            SelectPortrait(signedIn || page==6);
        }
        else if (session!=null) screenQrWindow?.UpdateAccountLabel(session);
        SetSignStatus("", "", "");
        RefreshSignDetails();
        LoadCachedNote();
        Save();
        UpdateAccountFooter();
        if (page is 0 or 6) Render();
        if (next==null && previous!=null) CommunityAvatar.Remove(previous);
    }

    private async Task AccountMenu()
    {
        if (session==null) { await AddAccount(); return; }
        var account=new ComboBox { Header="米游社账号",ItemsSource=accounts.Select(s=>s.Display).ToArray(),
            SelectedIndex=0, HorizontalAlignment=HorizontalAlignment.Stretch };
        var roles=new ComboBox { Header="原神角色", HorizontalAlignment=HorizontalAlignment.Stretch };
        void Refresh()
        {
            var selected=accounts[account.SelectedIndex];
            roles.IsEnabled=selected.Current!=null;
            roles.ItemsSource=roles.IsEnabled ? selected.Roles.Select(r=>r.ToString()).ToArray() : new[]{"未绑定国服原神角色"};
            roles.SelectedIndex=selected.Index;
        }
        Refresh();
        account.SelectionChanged+=(_,_)=>{if (account.SelectedIndex>=0) Refresh();};
        var action=new ComboBox { Header="操作",ItemsSource=new[]{"切换账号或角色","设置签到项目","添加或重新登录","退出所选账号"},
            SelectedIndex=0,HorizontalAlignment=HorizontalAlignment.Stretch };
        if (!await Dialog("米游社",Stack(10,account,roles,action),"继续")) return;
        if (action.SelectedIndex==2) { await AddAccount(); return; }
        var target=accounts[account.SelectedIndex];
        if (action.SelectedIndex==3)
        {
            if (!await Confirm($"退出 {target.Display} 并删除本机登录信息、头像和便笺缓存？")) return;
            if (target!=session)
            {
                var remaining=accounts.Where(s=>s!=target).ToList();
                Storage.Write("community.dat",remaining,true);
                accounts.Remove(target);
                foreach (var key in profile.Notes.Keys.Where(k=>k.StartsWith(target.DeviceId+"/")).ToArray())
                    profile.Notes.Remove(key);
                Save();
                CommunityAvatar.Remove(target);
            }
            else SetSession(null);
            return;
        }
        if (roles.SelectedIndex<0) return;
        SetSession(target with {Index=roles.SelectedIndex});
        if (action.SelectedIndex==1) await CheckinOptions();
    }

    private async Task AddAccount()
    {
        var method=Choice("登录方式",["米游社扫码登录","网页登录"],0,_=>{});
        if (!await Dialog("添加米游社账号",method,"继续")) return;
        if (method.SelectedIndex==0) await QrLoginAsync(); else await LoginAsync();
    }

    private async Task CheckinOptions()
    {
        if (session is not { } current) { await AddAccount(); return; }
        var batch=new CheckBox {Content="加入批量签到",IsChecked=current.IncludeInBatch};
        var bbs=new CheckBox {Content="米游社社区",IsChecked=current.SignCommunity};
        var list=Stack(4,Text(current.Display),batch,bbs);
        var choices=CommunityClient.Games.Select(game=>new CheckBox {Content=game.Name,Tag=game.Biz,
            IsEnabled=game.Biz!="hk4e_cn" || current.Current!=null,
            IsChecked=current.Games.Contains(game.Biz) && (game.Biz!="hk4e_cn" || current.Current!=null)}).ToList();
        foreach (var item in choices) list.Children.Add(item);
        if (await Dialog("签到项目",new ScrollViewer { Content=list,MaxHeight=370 },"保存") && StillCurrent(current))
            SetSession(session! with {IncludeInBatch=batch.IsChecked==true, SignCommunity=bbs.IsChecked==true,
                Games=choices.Where(c=>c.IsChecked==true).Select(c=>(string)c.Tag).ToArray()});
    }

    private async Task<T> WithRenewal<T>(Session current,Func<Session,Task<T>> action)
    {
        var saved=accounts.FirstOrDefault(a=>a.DeviceId==current.DeviceId && a.Current==current.Current)
            ?? throw new OperationCanceledException();
        try { return await action(saved); }
        catch (SessionExpiredException) when (saved.Passport!=null)
        {
            return await action(await RenewAsync(saved));
        }
    }

    private async Task<Session> RenewAsync(Session saved)
    {
        if (saved.Passport==null) throw new SessionExpiredException();
        await renewal.WaitAsync();
        try
        {
            // 同时刷新便笺和签到时，第二项沿用第一项更新后的同一账号。
            var prior=accounts.FirstOrDefault(s=>s.DeviceId==saved.DeviceId && s.Current==saved.Current && s.Passport==saved.Passport)
                ?? throw new OperationCanceledException();
            if (prior.Cookie!=saved.Cookie) return prior;
            var cookie=await Community.WebSessionAsync(saved.Passport,saved.DeviceId,default);
            int index=accounts.IndexOf(prior);
            if (index<0) throw new OperationCanceledException();
            var updated=prior with {Cookie=cookie};
            accounts[index]=updated;
            session=accounts[0];
            Storage.Write("community.dat",accounts,true);
            return updated;
        }
        finally { renewal.Release(); }
    }

    private Session[] SignAccounts(Session current) =>
        profile.BatchCheckin ? accounts.Where(s=>s.IncludeInBatch).ToArray() : [current];

    private async Task SignAsync()
    {
        if (signing || renewing || session is not { } current) return;
        signing=true;
        RefreshSignDetails();
        try
        {
            var selected=SignAccounts(current);
            if (selected.Length==0) { SetSignStatus("未选账号","请设置批量签到","请先为账号勾选加入批量签到"); return; }
            SetSignStatus("签到中","正在查询状态","正在检查今日签到状态…");
            int completed=0,failed=0;
            string failure="";
            var details=new List<string>();
            foreach (var user in selected)
            {
                var entries=new List<string>();
                async Task Run(string label,Func<Session,Task<string>> task)
                {
                    if (!accounts.Any(a=>a.DeviceId==user.DeviceId && a.Current==user.Current)) return;
                    try
                    {
                        var message=await WithRenewal(user,task);
                        if (message is "未绑定角色" or "未绑定国服原神角色") throw new InvalidOperationException(message);
                        entries.Add(label+" · "+message);
                        completed++;
                    }
                    catch (Exception e)
                    {
                        failure=label;
                        failed++;
                        entries.Add($"{label} · {e.Message}");
                    }
                }
                foreach (var game in CommunityClient.Games.Where(g=>user.Games.Contains(g.Biz)))
                {
                    if (!StillCurrent(current)) return;
                    await Run(game.Name,s=>Community.CheckGame(s,game.Biz));
                }
                if (!StillCurrent(current)) return;
                if (user.SignCommunity) await Run("社区",s=>Community.CommunitySign(s,()=>StillCurrent(current) && accounts.Contains(s)));
                if (!StillCurrent(current)) return;
                details.Add(user.Display+"\n"+(entries.Count==0 ? "未选择签到项目" : string.Join("\n",entries)));
            }
            var title=failed>0 ? (completed>0 ? "部分失败" : "签到失败") : completed>0 ? "签到完成" : "未选项目";
            var summary=failed switch
            {
                0 => completed>0 ? $"{completed} 项完成" : "请设置签到项目",
                1 => $"{failure}未完成",
                _ => $"{completed} 完成，{failed} 失败"
            };
            SetSignStatus(title,summary,string.Join("\n\n",details),completed>0 && failed==0,failed>0);
        }
        finally { signing=false; UpdateAccountCards(); RefreshSignDetails(); }
    }

    private Window AccountWindow(string caption,UIElement view,string refreshLabel,Func<Task> refreshAction)
    {
        static Style StyleOf(string key) => (Style)Application.Current.Resources[key];
        var title=Line(12,new Image { Source=(ImageSource)Root.Resources["AppEmblem"],Width=16,Height=16 },
            new TextBlock {Text=LocalText.Label(caption),Style=StyleOf("NoteCaption"),VerticalAlignment=VerticalAlignment.Center});
        title.Margin=new Thickness(16,0,0,0);
        var drag=new Grid { Background=new SolidColorBrush(Microsoft.UI.Colors.Transparent),Children={title} };
        Button ActionButton(string label,string glyph,Func<Task> action)
        {
            var button=ButtonFor(label,action);
            button.Style=StyleOf("NoteToolbarButtonStyle");
            button.Content=Line(8,Icon(glyph,14),Text(LocalText.Label(label),12));
            button.HorizontalAlignment=HorizontalAlignment.Left;
            return button;
        }
        var tools=Pair(ActionButton("管理账号与角色","\uE77B",AccountMenu),ActionButton(refreshLabel,"\uE72C",refreshAction));
        tools.Style=StyleOf("NoteToolbar");
        var body=new ScrollViewer { Content=new Border {Style=StyleOf("NoteContent"),Child=view} };
        var content=new Grid { RequestedTheme=Root.RequestedTheme,Style=StyleOf("NoteSurface") };
        foreach (var height in new[] { new GridLength(48),new GridLength(60),new GridLength(1,GridUnitType.Star) })
            content.RowDefinitions.Add(new RowDefinition { Height=height });
        Grid.SetRow(tools,1);
        Grid.SetRow(body,2);
        content.Children.Add(drag);
        content.Children.Add(tools);
        content.Children.Add(body);
        var window=new Window {Title=LocalText.Label(caption),Content=content,ExtendsContentIntoTitleBar=true};
        window.SetTitleBar(drag);
        SetWindowIcon(window);
        double scale=GetDpiForWindow(WindowNative.GetWindowHandle(window))/96d;
        window.AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(570*scale),(int)(410*scale)));
        return window;
    }

    private void OpenNote()
    {
        if (noteWindow==null)
        {
            var note=Bound(nameof(home.Note));
            note.IsTextSelectionEnabled=true;
            note.LineHeight=24;
            noteWindow=AccountWindow("实时便笺",note,"刷新便笺",RefreshNoteFromUiAsync);
            noteWindow.Closed+=(_,_)=>noteWindow=null;
        }
        noteWindow.Activate();
    }

    private Window? signWindow;
    private StackPanel? signRows;
    private int signQuery;

    private void OpenSignDetails()
    {
        if (signWindow==null)
        {
            signRows=Stack(16);
            signWindow=AccountWindow("签到详情",signRows,"刷新状态",LoadSignDetailsAsync);
            signWindow.Closed+=(_,_)=> { signRows=null; signWindow=null; signQuery++; };
            RefreshSignDetails();
        }
        signWindow.Activate();
    }

    private void RefreshSignDetails()
    {
        if (signWindow!=null) _=GuardAsync(LoadSignDetailsAsync);
    }

    private async Task LoadSignDetailsAsync()
    {
        if (signRows is not { } rows) return;
        int query=++signQuery;
        rows.Children.Clear();
        if (session==null) { rows.Children.Add(Muted(LocalText.Label("请先登录"))); return; }
        if (signing) { rows.Children.Add(Muted(LocalText.Label("签到中…"))); return; }

        var pending=new List<(Session User,TextBlock Status,Func<Session,Task<string>> Read)>();
        foreach (var user in SignAccounts(session))
        {
            var group=Stack(12,Strong(user.Display,15));
            rows.Children.Add(group);
            void Add(string name,Func<Session,Task<string>> read)
            {
                var status=Text("…",13);
                status.IsTextSelectionEnabled=true;
                status.HorizontalAlignment=HorizontalAlignment.Right;
                group.Children.Add(Pair(Text(LocalText.Label(name)),status,true));
                pending.Add((user,status,read));
            }
            foreach (var game in CommunityClient.Games.Where(g=>user.Games.Contains(g.Biz)))
                Add(game.Name,s=>Community.GameSignStatusAsync(s,game.Biz));
            if (user.SignCommunity)
                Add("米游社社区",async s=>await Community.CommunityStatusAsync(s) ? "今日已签到" : "今日未签到");
            if (group.Children.Count==1) group.Children.Add(Muted("未选择签到项目"));
        }
        if (rows.Children.Count==0) rows.Children.Add(Muted("请先为账号勾选加入批量签到"));

        // A closed window, account change or newer refresh invalidates pending replies.
        foreach (var (user,status,read) in pending)
        {
            string message;
            try { message=await WithRenewal(user,read); }
            catch (Exception ex) { message=ex.Message; }
            if (query!=signQuery || IsExiting) return;
            status.Text=LocalText.Label(message);
        }
    }
}
