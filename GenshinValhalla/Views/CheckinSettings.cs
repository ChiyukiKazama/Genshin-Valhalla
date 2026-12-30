// Adapted from FufuLauncher SettingsPage and SettingsViewModel.Checkin (MIT).
using Microsoft.UI.Xaml.Automation;

namespace GenshinValhalla;

public sealed partial class MainWindow
{
    private string? checkinEditorId;

    // Keep the active login first in storage. Only the check-in order changes when moving a row.
    private void SaveCheckinAccounts(Func<Session,Session> change)
    {
        var updated=accounts.Select(change).ToArray();
        Storage.Write("community.dat",updated,true);
        accounts.Clear();
        accounts.AddRange(updated);
        session=accounts.FirstOrDefault();
        ResetCheckin();
    }

    private void CheckinSettings()
    {
        var caption=new TextBlock {Style=StyleFor("CheckinAccountCaptionStyle")};
        var community=new CheckBox {Content=LocalText.Label("社区签到"),MinWidth=0};
        ToolTipService.SetToolTip(community,LocalText.Label("在米游社原神板块打卡，获取米游币"));
        var choices=new ActionRows {ColumnGap=12,RowGap=2,Margin=new Thickness(36,0,0,10)};
        var list=new ListView {SelectionMode=ListViewSelectionMode.Single,Height=180,
            HorizontalContentAlignment=HorizontalAlignment.Stretch,Background=new SolidColorBrush(Microsoft.UI.Colors.Transparent)};
        ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(list,LocalText.Label("账号列表"));
        var rows=new List<(ListViewItem Row,CheckBox Include,Button Up,Button Down)>();
        bool syncing=false;
        Session? Selected() => accounts.Find(a=>a.Identity==checkinEditorId) ?? session;
        static string Name(Session account) => account.Current?.Nickname ?? LocalText.Label("米游社");
        static string Uid(Session account) => account.Identity.All(char.IsAsciiDigit)
            ? account.Identity : account.Current?.Uid ?? "";

        void Refresh()
        {
            syncing=true;
            try
            {
                var user=Selected();
                checkinEditorId=user?.Identity;
                caption.Visibility=Show(profile.BatchCheckin || user!=session);
                caption.Text=user==null ? LocalText.Label("请选择下方账号以配置签到选项")
                    : string.Format(LocalText.Label("正在配置：{0}（{1}）"),Name(user),Uid(user));
                foreach (CheckBox box in choices.Children)
                {
                    if (box==community)
                    {
                        box.IsEnabled=user!=null;
                        box.IsChecked=user?.SignCommunity ?? true;
                        continue;
                    }
                    var biz=(string)box.Tag;
                    box.IsEnabled=user!=null && (biz!="hk4e_cn" || user.Current!=null);
                    box.IsChecked=user==null ? biz=="hk4e_cn" : box.IsEnabled && user.SelectedGames.Contains(biz);
                }
                for (int i=0;i<rows.Count;i++)
                {
                    var (row,include,up,down)=rows[i];
                    var account=accounts.First(a=>a.Identity==(string)row.Tag);
                    include.IsEnabled=profile.BatchCheckin;
                    include.IsChecked=account.IncludeInBatch;
                    up.IsEnabled=i>0;
                    down.IsEnabled=i<rows.Count-1;
                    if (account.Identity==checkinEditorId) list.SelectedItem=row;
                }
            }
            finally { syncing=false; }
        }

        void Edit(string? id,Func<Session,Session> update)
        {
            if (syncing || id==null) return;
            try { SaveCheckinAccounts(s=>s.Identity==id ? update(s) : s); }
            catch (Exception ex) { ShowNotice(ex.Message,InfoBarSeverity.Error); }
            finally { Refresh(); }
        }
        foreach (var game in CommunityClient.Games)
        {
            var box=new CheckBox {Content=LocalText.Label(game.Name),Tag=game.Biz,MinWidth=0};
            box.Click+=(_,_)=>Edit(checkinEditorId,s=>s.WithCheckinGame(game.Biz,box.IsChecked==true));
            choices.Children.Add(box);
        }
        community.Click+=(_,_)=>Edit(checkinEditorId,s=>s with {SignCommunity=community.IsChecked==true});
        choices.Children.Add(community);

        void Move(ListViewItem row,int offset)
        {
            int from=list.Items.IndexOf(row),to=from+offset;
            if (from<0 || to<0 || to>=rows.Count) return;
            var first=(string)row.Tag;
            var second=(string)rows[to].Row.Tag;
            var a=accounts.First(s=>s.Identity==first);
            var b=accounts.First(s=>s.Identity==second);
            SaveCheckinAccounts(s=>s==a ? s with {CheckinOrder=b.CheckinOrder} :
                s==b ? s with {CheckinOrder=a.CheckinOrder} : s);
            syncing=true;
            try
            {
                (rows[from],rows[to])=(rows[to],rows[from]);
                list.Items.RemoveAt(from);
                list.Items.Insert(to,row);
            }
            finally { Refresh(); }
            list.ScrollIntoView(row);
        }
        foreach (var user in CheckinAccounts)
        {
            var id=user.Identity;
            var row=new ListViewItem {Tag=id,HorizontalContentAlignment=HorizontalAlignment.Stretch};
            var include=new CheckBox {MinWidth=0,VerticalAlignment=VerticalAlignment.Center};
            include.Click+=(_,_)=>Edit(id,s=>s with {IncludeInBatch=include.IsChecked==true});
            var label=Name(user)+" · "+Uid(user);
            AutomationProperties.SetName(row,label);
            AutomationProperties.SetName(include,LocalText.Label("批量签到")+" · "+label);
            var name=Text(Name(user));
            name.TextWrapping=TextWrapping.NoWrap;
            name.TextTrimming=TextTrimming.CharacterEllipsis;
            ToolTipService.SetToolTip(name,name.Text);
            var number=Muted(Uid(user));
            number.FontSize=12;
            Button Arrow(string title,string glyph,int offset)
            {
                var button=new Button {Width=32,Height=32,Padding=new Thickness(0),Content=Icon(glyph,14)};
                Describe(button,LocalText.Label(title)+" · "+label);
                button.Click+=async (_,_)=>await Guard(()=>Move(row,offset));
                return button;
            }
            var up=Arrow("上移","\uE70E",-1);
            var down=Arrow("下移","\uE70D",1);
            var content=Pair(Pair(include,Stack(0,name,number),true),Line(4,up,down));
            content.Padding=new Thickness(0,4,0,4);
            row.Content=content;
            rows.Add((row,include,up,down));
            list.Items.Add(row);
        }
        list.SelectionChanged+=(_,_)=>
        {
            if (syncing || list.SelectedItem is not ListViewItem row) return;
            checkinEditorId=(string)row.Tag;
            Refresh();
        };
        var panel=new Border {Style=StyleFor("CheckinAccountListStyle"),Child=accounts.Count==0 ? Muted(LocalText.Label("请先登录")) : list};
        var column=new Grid {ColumnDefinitions={new ColumnDefinition {MaxWidth=680}},Children={panel}};
        var batch=SwitchRow("批量签到","按列表顺序为勾选的账号执行各自的签到任务。点击账号可单独配置上方选项，关闭后仅为当前账号执行",
            profile.BatchCheckin,on=>
            {
                profile.BatchCheckin=on;
                if (!on) checkinEditorId=session?.Identity;
                ResetCheckin();
                Refresh();
            },"\uEC92");
        Refresh();
        Card("签到配置",
            Stack(0,caption,Setting("签到项目",new Grid(),glyph:"\uF21C"),choices),
            SwitchRow("启动时自动签到","开启后，将在应用启动时自动检测并在未签到时执行签到",profile.AutoCheckin,on=>profile.AutoCheckin=on,"\uF0A8"),
            batch,
            Stack(0,Setting("账号列表",ButtonFor("管理账号与角色",AccountMenu),"勾选参与批量签到的账号，点击账号编辑选项","\uE8FC"),
                new StackPanel {Style=StyleFor("RowSubPanelStyle"),Children={column}}));
    }
}
