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
        // Older profiles used login order. Keep that initial order independent of future switches.
        accounts.AddRange(data.Select((s,i)=>s.CheckinOrder<0 ? s with { CheckinOrder=i } : s));
        session=accounts.FirstOrDefault();
        SelectPortrait(false);
    }

    // The selected session is first. All accounts remain protected by the current Windows user.
    private void SetSession(Session? next, bool signedIn=false,bool activate=true)
    {
        if (activate) calendarWindow?.Close();
        var previous=session;
        var updated=accounts.ToList();
        if (next!=null)
        {
            var prior=updated.Find(s=>s.Identity==next.Identity);
            next=next with { CheckinOrder=prior?.CheckinOrder ?? (updated.Count==0 ? 0 : updated.Max(s=>s.CheckinOrder)+1) };
            if (prior!=null && prior.DeviceId!=next.DeviceId)
            {
                int index=Array.FindIndex(next.Roles,r=>r.Uid==prior.Current?.Uid && r.Region==prior.Current.Region);
                next=next with { Index=Math.Max(0,index),Games=prior.Games,SignGames=prior.SignGames,SignCommunity=prior.SignCommunity,
                    IncludeInBatch=prior.IncludeInBatch };
            }
            int position=activate || prior==null ? 0 : updated.IndexOf(prior);
            updated.RemoveAll(s=>s.Identity==next.Identity);
            updated.Insert(position,next);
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
        if (activate || next==session || profile.BatchCheckin) ResetCheckin();
        if (activate) LoadCachedNote();
        Save();
        UpdateAccountFooter();
        if (activate) checkinEditorId=null;
        if (page is 0 or 4 or 6) Render();
        if (next==null && previous!=null) CommunityAvatar.Remove(previous);
    }

    private async Task AccountMenu()
    {
        if (session==null) { await AddAccount(); return; }
        var list=Stack(8);
        var dialog=new ContentDialog { Title="米游社账号",CloseButtonText="关闭" };
        Func<Task>? next=null;
        void Choose(Func<Task> action)
        {
            next=action;
            dialog.Hide();
        }
        foreach (var user in accounts)
        {
            var current=user==session;
            var name=Text(user.Display);
            name.MaxLines=2;
            var select=new Button { HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Left,
                Content=Line(10,Icon(current ? "\uE73E" : "\uE77B"),name) };
            Describe(select,(current ? "当前账号 · " : "切换到 · ")+user.Display);
            void Switch(int index) => Choose(()=>Guard(()=>
            {
                if (accounts.FirstOrDefault(s=>s.DeviceId==user.DeviceId) is { } latest &&
                    (session!=latest || latest.Index!=index)) SetSession(latest with { Index=index });
            }));
            select.Click+=(_,_)=>Switch(user.Index);
            Task Command(Func<Task> action) { Choose(action); return Task.CompletedTask; }
            var more=new Button {Content=Icon("\uE712"),Style=(Style)Application.Current.Resources["SubtleButtonStyle"],
                Flyout=Menu(("签到项目",()=>Command(()=>EditCheckinOptions(user))),
                    ("重新登录",()=>Command(()=>LoginAccount(user))),
                    ("退出账号",()=>Command(()=>RemoveAccount(user))))};
            Describe(more,"更多操作 · "+user.Display);
            list.Children.Add(Pair(select,more));
            if (user.Roles.Length<=1) continue;
            var roles=new ComboBox { ItemsSource=user.Roles.Select(r=>r.ToString()).ToArray(),SelectedIndex=user.Index,
                HorizontalAlignment=HorizontalAlignment.Stretch,Margin=new Thickness(0,0,46,6) };
            Describe(roles,"切换原神角色 · "+user.Display);
            roles.SelectionChanged+=(_,_)=> { if (roles.SelectedIndex>=0 && roles.SelectedIndex!=user.Index) Switch(roles.SelectedIndex); };
            list.Children.Add(roles);
        }
        var add=new Button {Content="＋ 添加账号",HorizontalAlignment=HorizontalAlignment.Stretch};
        add.Click+=(_,_)=>Choose(AddAccount);
        dialog.Content=Stack(12,new ScrollViewer {MaxHeight=Math.Clamp(Root.ActualHeight-300,120,380),Content=list},add);
        await ShowDialog(dialog);
        if (next!=null && !IsExiting) await next();
    }

    private async Task RemoveAccount(Session user)
    {
        if (!await Confirm($"退出 {user.Display} 并删除本机登录信息、头像和便笺缓存？")) return;
        var target=accounts.Find(s=>s.DeviceId==user.DeviceId);
        if (target==null) return;
        if (target==session) { SetSession(null); return; }
        Storage.Write("community.dat",accounts.Where(s=>s!=target).ToList(),true);
        accounts.Remove(target);
        foreach (var key in profile.Notes.Keys.Where(k=>k.StartsWith(target.DeviceId+"/")).ToArray())
            profile.Notes.Remove(key);
        Save();
        CommunityAvatar.Remove(target);
        if (profile.BatchCheckin) ResetCheckin();
        if (page is 4 or 6) Render();
    }

    private Task AddAccount() => LoginAccount(null);

    private async Task LoginAccount(Session? expected)
    {
        var method=Choice("登录方式",["米游社扫码登录","网页登录"],0,_=>{});
        if (!await Dialog(expected==null ? "添加米游社账号" : $"重新登录 · {expected.Display}",method,"继续")) return;
        if (method.SelectedIndex==0) await QrLoginAsync(expected); else await LoginAsync(expected);
    }

    private void AcceptLogin(Session result,Session? expected)
    {
        if (IsExiting) return;
        if (expected!=null && (result.Identity!=expected.Identity || !accounts.Any(s=>s.DeviceId==expected.DeviceId)))
            throw new InvalidOperationException("登录账号与所选账号不一致，已保留原账号。");
        SetSession(result,signedIn:true,activate:expected==null || expected.DeviceId==session?.DeviceId);
        ShowNotice("登录成功 · "+result.Display,InfoBarSeverity.Success);
    }

    private Task CheckinOptions() => EditCheckinOptions(session);

    private Task EditCheckinOptions(Session? current)
    {
        checkinEditorId=current?.Identity;
        Navigate(4,12);
        return Task.CompletedTask;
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

    private IEnumerable<Session> CheckinAccounts => accounts.OrderBy(s=>s.CheckinOrder);
    private Session[] SignAccounts(Session current) =>
        profile.BatchCheckin ? CheckinAccounts.Where(s=>s.IncludeInBatch).ToArray() : [current];

    private readonly record struct SignRow(string Device,Role? Role,string? GameBiz);

    private sealed record SignState(string Status,string Detail,bool Done=false,bool Failed=false);
    private readonly Dictionary<SignRow,SignState> signResults=[];
    private readonly Dictionary<SignRow,TextBlock> signLabels=[];
    private int signQuery;
    private bool querying,signSubmitted;
    private string signProgress="";
    private static DateTime SignDay => DateTime.UtcNow.AddHours(8).Date;
    private DateTime signDate=SignDay;
    private bool SignedToday => signDate==SignDay && signResults.Count>0 && signResults.Values.All(v=>v.Done);
    private bool CanRetry => signSubmitted && signDate==SignDay && signResults.Values.Any(v=>v.Failed) &&
        signResults.Values.All(v=>v.Failed || v.Done);

    private void ResetCheckin()
    {
        signQuery++;
        signResults.Clear();
        signDate=SignDay;
        signProgress="";
        SetSignStatus("","","");
        RenderSignDetails();
    }

    private Task SignAsync() => RunCheckin(true);
    private Task QuerySignAsync() => RunCheckin(false);

    private async Task RunCheckin(bool submit)
    {
        if (signing || renewing || querying || session is not { } current || IsExiting) return;
        if (signDate!=SignDay) ResetCheckin();
        if (submit && SignedToday) { OpenSignDetails(); return; }
        bool retry=submit && CanRetry;
        signSubmitted=submit;
        var selected=SignAccounts(current);
        var query=++signQuery;
        bool Active() => !IsExiting && query==signQuery && signDate==SignDay && StillCurrent(current);
        bool Valid(Session s) => Active() && accounts.Contains(s);
        var work=selected.SelectMany(user=>Community.CheckinItems(user,submit,Valid)
            .Select(item=>(User:user,Item:item,Key:new SignRow(user.DeviceId,user.Current,item.Game?.Biz)))).ToArray();
        if (!retry) signResults.Clear();
        var pending=work.Where(w=>!retry || !signResults.TryGetValue(w.Key,out var prior) || !prior.Done).ToArray();
        foreach (var row in pending) signResults[row.Key]=new("等待中","等待中");
        signing=submit;
        querying=!submit;
        try
        {
            RenderSignDetails();
            if (work.Length==0)
            {
                if (selected.Length==0) SetSignStatus("未选账号","请设置批量签到","请先为账号勾选加入批量签到");
                else SetSignStatus("未选项目","请设置签到项目","未选择签到项目");
                return;
            }
            void Report(SignRow key,SignState state)
            {
                signResults[key]=state;
                if (signLabels.TryGetValue(key,out var label)) label.Text=state.Status;
            }
            for (int i=0;i<pending.Length && Active();i++)
            {
                var (user,item,key)=pending[i];
                signProgress=$"{(submit ? "正在签到" : "正在查询")} {i+1}/{pending.Length}";
                Report(key,new(submit ? "签到中…" : "查询中…",signProgress));
                SetSignStatus("处理中",signProgress,$"{signProgress} · {user.Display} · {item.Name}");
                SignState status;
                try
                {
                    // Each submit operation checks today's state before posting, including explicit retries.
                    var result=await WithRenewal(user,item.Run);
                    status=new(result.Status,result.Message,result.Completed,submit && result.MissingRole);
                }
                catch (Exception ex) { status=new(ex.Message,ex.Message,Failed:true); }
                if (!Active()) return;
                Report(key,status);
            }
            if (!Active()) return;
            int completed=signResults.Values.Count(v=>v.Done);
            int failed=signResults.Values.Count(v=>v.Failed);
            var details=selected.Select(user=>
            {
                var lines=work.Where(w=>w.User==user).Select(w=>w.Item.Name+" · "+signResults[w.Key].Detail);
                return user.Display+"\n"+string.Join("\n",lines.DefaultIfEmpty("未选择签到项目"));
            });
            var title=SignedToday ? "签到完成" : failed==0 ? "签到状态" : !submit ? "查询失败" :
                completed>0 ? "部分失败" : "签到失败";
            string summary=failed>0 ? $"{completed} 完成，{failed} 失败" : $"{completed}/{work.Length} 项完成";
            SetSignStatus(title,summary,string.Join("\n\n",details),SignedToday,failed>0);
        }
        finally
        {
            signing=querying=false;
            signProgress="";
            if (!IsExiting)
            {
                if (signDate!=SignDay) ResetCheckin();
                UpdateAccountCards();
            }
        }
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
    private void OpenSignDetails()
    {
        if (signWindow==null)
        {
            signRows=Stack(16);
            signWindow=AccountWindow("签到详情",signRows,"刷新签到状态",QuerySignAsync);
            signWindow.Closed+=(_,_)=> { signRows=null; signWindow=null; signLabels.Clear(); };
            RenderSignDetails();
            if (signResults.Count==0 || signDate!=SignDay) _=GuardAsync(QuerySignAsync);
        }
        signWindow.Activate();
    }

    private void RenderSignDetails()
    {
        if (signRows is not { } rows) return;
        signLabels.Clear();
        rows.Children.Clear();
        if (session==null) { rows.Children.Add(Muted(LocalText.Label("请先登录"))); return; }
        foreach (var user in SignAccounts(session))
        {
            var group=Stack(12,Strong(user.Display,15));
            rows.Children.Add(group);
            foreach (var item in Community.CheckinItems(user,false,_=>false))
            {
                var key=new SignRow(user.DeviceId,user.Current,item.Game?.Biz);
                var status=Text(signResults.GetValueOrDefault(key)?.Status ?? "未查询",13);
                status.IsTextSelectionEnabled=true;
                status.HorizontalAlignment=HorizontalAlignment.Right;
                signLabels[key]=status;
                group.Children.Add(Pair(Text(LocalText.Label(item.Game?.Name ?? "米游社社区")),status,true));
            }
            if (group.Children.Count==1) group.Children.Add(Muted("未选择签到项目"));
        }
        if (rows.Children.Count==0) rows.Children.Add(Muted("请先为账号勾选加入批量签到"));
    }

}
