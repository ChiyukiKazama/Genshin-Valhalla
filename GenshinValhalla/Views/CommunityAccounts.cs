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

    private async Task SignAsync()
    {
        if (signing || renewing || session is not { } current) return;
        signing=true;
        try
        {
            var selected=profile.BatchCheckin ? accounts.Where(s=>s.IncludeInBatch).ToArray() : [current];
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
        finally { signing=false; UpdateAccountCards(); }
    }

    private void OpenNote()
    {
        if (noteWindow==null)
        {
            static Style StyleOf(string key) => (Style)Application.Current.Resources[key];
            var title=Line(12,new Image { Source=(ImageSource)Root.Resources["AppEmblem"],Width=16,Height=16 },
                new TextBlock {Text=LocalText.Label("实时便笺"),Style=StyleOf("NoteCaption"),VerticalAlignment=VerticalAlignment.Center});
            title.Margin=new Thickness(16,0,0,0);
            var drag=new Grid { Background=new SolidColorBrush(Microsoft.UI.Colors.Transparent),Children={title} };
            var manage=ButtonFor("管理账号与角色",AccountMenu);
            manage.Style=StyleOf("NoteToolbarButtonStyle");
            manage.Content=Line(8,Icon("\uE77B",14),Text(LocalText.Label("管理账号与角色"),12));
            manage.HorizontalAlignment=HorizontalAlignment.Left;
            var refresh=ButtonFor("刷新便笺",RefreshNoteFromUiAsync);
            refresh.Style=StyleOf("NoteToolbarButtonStyle");
            refresh.Content=Line(8,Icon("\uE72C",14),Text(LocalText.Label("刷新便笺"),12));
            var tools=Pair(manage,refresh);
            tools.Style=StyleOf("NoteToolbar");
            var note=Bound(nameof(home.Note));
            note.IsTextSelectionEnabled=true;
            note.LineHeight=24;
            var body=new ScrollViewer { Content=new Border {Style=StyleOf("NoteContent"),Child=note} };
            var content=new Grid { RequestedTheme=Root.RequestedTheme,Style=StyleOf("NoteSurface") };
            foreach (var height in new[] { new GridLength(48),new GridLength(60),new GridLength(1,GridUnitType.Star) })
                content.RowDefinitions.Add(new RowDefinition { Height=height });
            Grid.SetRow(tools,1);
            Grid.SetRow(body,2);
            content.Children.Add(drag);
            content.Children.Add(tools);
            content.Children.Add(body);
            noteWindow=new Window {Title=LocalText.Label("实时便笺"),Content=content,ExtendsContentIntoTitleBar=true};
            noteWindow.SetTitleBar(drag);
            SetWindowIcon(noteWindow);
            noteWindow.AppWindow.Resize(new Windows.Graphics.SizeInt32(570,410));
            noteWindow.Closed+=(_,_)=>noteWindow=null;
        }
        noteWindow.Activate();
    }
}
