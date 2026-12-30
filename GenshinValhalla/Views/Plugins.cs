using GenshinValhalla.Models;
using System.Text.Json;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace GenshinValhalla;

public sealed partial class MainWindow
{
    private void ConfigurePluginCommands()
    {
        ListViewModeButton.Click+=(_,_)=> { profile.PluginGrid=false; Save(); Render(); };
        GridViewModeButton.Click+=(_,_)=> { profile.PluginGrid=true; Save(); Render(); };
        RefreshPlugins.Click+=(_,_)=>Render();
        PluginLaunchParameters.Icon=LaunchParametersIcon(16);
        PluginLaunchParameters.Click+=LaunchParametersClicked;
        EnableAll.Click+=async (_,_)=>await Guard(()=>SetAll(true));
        DisableAll.Click+=async (_,_)=>await Guard(()=>SetAll(false));
        void Sort(Func<List<LocalPlugin>,IEnumerable<LocalPlugin>> sort)
        {
            profile.Order=sort(PluginCatalog.Read(profile)).Select(x=>x.Id).ToList();
            Save();
            Render();
        }
        SortNames.Click+=async (_,_)=>await Guard(()=>Sort(list=>list.OrderBy(x=>profile.Aliases.GetValueOrDefault(x.Id,x.Name))));
        SortStatus.Click+=async (_,_)=>await Guard(()=>Sort(list=>list.OrderByDescending(x=>x.Enabled)));
        SortDate.Click+=async (_,_)=>await Guard(()=>Sort(list=>list.OrderByDescending(x=>File.GetLastWriteTimeUtc(x.Config))));
        SortSize.Click+=async (_,_)=>await Guard(()=>Sort(list=>list.OrderByDescending(x=>x.Files.Where(File.Exists).Sum(f=>new FileInfo(f).Length))));
    }

    private Button AddPluginButton()
    {
        var button=new Button
        {
            Style=(Style)Application.Current.Resources["AccentButtonStyle"],
            Content=Line(7,Icon("\uE710",14),Text(LocalText.Label("添加插件")),Icon("\uE70D",10)),
            Flyout=Menu(("选择插件文件夹",()=>AddLocalPlugin(folder:true)),
                ("选择压缩包或 DLL",()=>AddLocalPlugin(folder:false)))
        };
        AutomationProperties.SetName(button,LocalText.Label("添加插件"));
        return button;
    }

    private async Task AddLocalPlugin(bool folder)
    {
        var path=folder ? await Folder() : await Pick(".zip",".7z",".rar",".dll");
        if (path==null) return;
        await PluginCatalog.ImportAsync(path);
        if (page==2) Render();
        ShowNotice("已导入，默认禁用",InfoBarSeverity.Success);
    }

    private void SetAll(bool enabled)
    {
        try { foreach (var plugin in PluginCatalog.Read(profile)) plugin.SetEnabled(enabled); }
        finally { Render(); }
    }

    private ToggleSwitch InjectionSwitch()
    {
        var toggle=LaunchToggle(()=>!profile.PlainLaunch,on=>SetPlainLaunch(!on));
        AutomationProperties.SetName(toggle,"启用注入");
        return toggle;
    }

    private string DisplayPlugin(LocalPlugin item) => profile.Aliases.GetValueOrDefault(item.Id,
        item.Id=="Main" ? LocalText.Label(item.Name) : item.Name);

    private void PluginsPage()
    {
        PluginActions.Content=Line(10,
            AddPluginButton(),
            SymbolButton("打开目录","\uE8B7",()=>Guard(()=>OpenFolder(AppPaths.Plugins))));
        ListViewModeButton.IsChecked=!profile.PluginGrid;
        GridViewModeButton.IsChecked=profile.PluginGrid;
        var injection=InjectionSwitch();
        var caption=Muted("");
        void UpdateCaption() => caption.Text=injection.IsOn ? "启动游戏时加载已启用的插件" : "当前为普通启动，不加载插件";
        UpdateCaption();
        injection.Toggled+=(_,_)=>UpdateCaption();
        caption.FontSize=11;
        var heading=Strong(LocalText.Label("启用注入"));
        heading.HorizontalAlignment=HorizontalAlignment.Right;
        Tabs.Children.Add(Line(12,Stack(1,heading,caption),injection));
        var plugins=PluginCatalog.Read(profile);
        if (plugins.Count==0) Body.Children.Add(Muted("暂无本地插件"));
        var cards=new ActionRows {ColumnGap=16,RowGap=16};
        if (profile.PluginGrid) Body.Children.Add(cards);
        foreach (var item in plugins)
        {
            var more=new MenuFlyout();
            void More(string text,Func<Task> handler)
            {
                var button=new MenuFlyoutItem {Text=text};
                button.Click+=async (_,_)=>await GuardAsync(handler);
                more.Items.Add(button);
            }
            More("重命名",async () =>
            {
                    var name = Field("显示名称",profile.Aliases.GetValueOrDefault(item.Id,item.Name));
                    if (!await Dialog("插件名称",name)) return;
                    profile.Aliases[item.Id] = name.Text.Trim();
                    Save();
                    Render();
            });
            if (plugins.Count>1)
            {
                More("上移",()=>Guard(()=>Move(-1)));
                More("下移",()=>Guard(()=>Move(1)));
            }
            void Move(int by)
            {
                int i = plugins.IndexOf(item);
                int j = Math.Clamp(i+by,0,plugins.Count-1);
                (plugins[i],plugins[j])=(plugins[j],plugins[i]);
                profile.Order = plugins.Select(p => p.Id).ToList();
                Save();
                Render();
            }
            if (item.Id!="Main" && item.Id != "." && !plugins.Any(p => p.Id.StartsWith(item.Id + "\\",StringComparison.OrdinalIgnoreCase)))
            {
                More("移出插件库",async () =>
                {
                    if (!await Confirm("将整个插件目录移到本机数据目录下的 RemovedPlugins？\n" + item.Id)) return;
                    var dest = Directory.CreateDirectory(Storage.PathFor("RemovedPlugins")).FullName;
                    Directory.Move(Path.GetDirectoryName(item.Config)!,Path.Combine(dest,Path.GetFileName(item.Id)+"-"+Guid.NewGuid().ToString("N")));
                    Render();
                });
            }
            var label=DisplayPlugin(item);
            var data=new IniFile(item.Config).ReadAll().GetValueOrDefault("General") ?? [];
            var desc=Muted(data.GetValueOrDefault("Description",item.Id));
            desc.Opacity=.65;
            desc.MaxLines=2;
            desc.FontSize=12;
            desc.TextTrimming=TextTrimming.CharacterEllipsis;
            var pluginIcon=Icon("\uE74C",24);
            pluginIcon.FontFamily=new FontFamily("Segoe MDL2 Assets");
            var details=Pair(pluginIcon,Stack(4,Strong(label),desc),true);
            details.ColumnSpacing=16;
            var toggle=new ToggleSwitch {IsOn=item.Enabled,OnContent="",OffContent="",MinWidth=0,Width=48};
            AutomationProperties.SetName(toggle,label);
            toggle.Toggled+=async (_,_)=>await Guard(()=>
            {
                if (toggle.IsOn==item.Enabled) return;
                try { item.SetEnabled(toggle.IsOn); }
                catch { toggle.IsOn=item.Enabled; throw; }
                Render();
            });
            var edit=ButtonFor("插件设置",()=>EditConfig(item));
            edit.Content=Line(6,Icon("\uE713"),Text(LocalText.Label("设置"),12));
            Describe(edit,"插件设置");
            var extra=new Button {Content=Icon("\uE712"),Flyout=more,Style=(Style)Application.Current.Resources["SubtleButtonStyle"]};
            Describe(extra,"更多操作");
            var actions=Line(8,toggle,edit,extra);
            if (profile.PluginGrid)
            {
                var card=Glass(Stack(18,details,actions),20);
                card.Width=284;
                cards.Children.Add(card);
            }
            else Body.Children.Add(Glass(Pair(details,actions),24));
        }
    }

    private static string Category(string key) => key switch
    {
        "FpsUnlock" or "TargetFps" or "PreventDetectionPopup" or "VSync" or "LowRenderScale" or "RenderScaleValue" or
        "DisableFog" or "EnableVolumetricCloud" or "EnableTransparentJitter" or "HideGrass" or "HideGrassIndiscriminate"
            => "帧率与画质",
        _ when key.Contains("Cam") || key.Contains("Fov") => "镜头与视角",
        "TouchScreen" or "UseSystemCursor" or "EnablePaimonFollow" or "EnableAntiCensor" or "DisableCharFade" or
        "HideQuestBanner" or "DisableUnderwaterMask" or "DisableDamageText" => "界面与显示",
        "RedirectCraft" or "CraftKey" or "AutoCook" or "AutoCookKey" or "AutoExpedition" or "AutoExpeditionKey" or
        "EnableQuickClaim" or "ClaimAllKey" or "EnableQuickForge" or "ForgeKey" or "RemoveTeamAnim" or
        "EnableDomainMap" or "ClockSpeedup" => "快捷操作",
        "HideUID" or "EnableCustomUIDText" or "CustomUIDText" or "HideProfileUID" or "HideProfileBirthday" => "隐私保护",
        _ when key.StartsWith("ResinItem",StringComparison.Ordinal) => "奖励领取",
        _ => "调试与其他"
    };

    private static Button KeyPicker(int key,Action<int> set,Func<int,bool>? validate=null)
    {
        var button=new Button { Width=124, Content=VirtualKeyLabel.FromCode(key) };
        var old=key;
        bool listening=false;
        void Finish(int code)
        {
            if (validate!=null && !validate(code)) code=old;
            old=code;
            listening=false;
            button.Content=VirtualKeyLabel.FromCode(code);
            set(code);
        }
        button.Click+=(_,_)=> { listening=true; button.Content=LocalText.Label("按下快捷键…"); button.Focus(FocusState.Programmatic); };
        button.LostFocus+=(_,_)=> { listening=false; button.Content=VirtualKeyLabel.FromCode(old); };
        button.PreviewKeyDown+=(_,e)=>
        {
            if (!listening) return;
            e.Handled=true;
            int code=(int)e.Key;
            if (code<=254) Finish(code==27 ? old : code==8 ? 0 : code);
        };
        ToolTipService.SetToolTip(button,LocalText.Label("点击后按键，Esc 取消，退格键清除"));
        return button;
    }

    private static List<PluginConfigChoice> Choices(string json)
    {
        try
        {
            var data=JsonSerializer.Deserialize<List<PluginConfigChoice>>(json,new JsonSerializerOptions {PropertyNameCaseInsensitive=true});
            return data?.Where(x=>x?.Value!=null).Select(x=>new PluginConfigChoice(x.Value,string.IsNullOrEmpty(x.Label)?x.Value:x.Label)).ToList() ?? [];
        }
        catch(JsonException) { return []; }
    }

    private string configId="Main";
    private string configFilter="全部";
    private GamepadConnectionWatcher? configWatcher;

    private Task EditConfig(LocalPlugin item)
    {
        Navigate(5,plugin:item.Id);
        return Task.CompletedTask;
    }

    private void ConfigPage()
    {
        UpdateLaunchButtons();
        var plugins=PluginCatalog.Read(profile);
        var item=plugins.FirstOrDefault(x=>x.Id==configId) ?? plugins.FirstOrDefault();
        if (item==null)
        {
            Card("未找到本地插件",Click("打开插件管理",()=>Navigate(2,0)));
            return;
        }
        if (configId!=item.Id) { pageSearch=""; configFilter="全部"; }
        configId=item.Id;
        var main=item.Id.Equals("Main",StringComparison.OrdinalIgnoreCase);
        var ini=new IniFile(item.Config);
        var original=File.GetLastWriteTimeUtc(item.Config);
        var settings=ini.ReadAll();
        var info=settings.GetValueOrDefault("General") ?? [];
        var target=Choice("",plugins.Select(DisplayPlugin).ToArray(),
            plugins.IndexOf(item),i=>Navigate(5,plugin:plugins[i].Id));
        target.MinWidth=0;
        target.HorizontalAlignment=HorizontalAlignment.Stretch;
        AutomationProperties.SetName(target,LocalText.Label("配置目标"));
        var commandLabels=new List<TextBlock>();
        Button Command(string title,IconElement icon,Action? run=null)
        {
            var button=run==null ? new Button() : Click(title,run);
            button.MinHeight=32;
            var label=Text(LocalText.Label(title));
            commandLabels.Add(label);
            button.Content=Line(7,icon,label);
            Describe(button,label.Text);
            return button;
        }
        var compact=profile.CompactPluginHeader;
        var parameters=Command("启动参数",LaunchParametersIcon(14));
        parameters.Click+=LaunchParametersClicked;
        var actions=Line(8,
            Command(compact ? "展开顶部信息" : "折叠顶部信息",Icon(compact ? "\uE70D" : "\uE70E",14),()=>
                { profile.CompactPluginHeader=!compact; Save(); Render(); }),
            Command("插件管理",Icon("\uE74C",14),()=>Navigate(2,0)),
            Command("打开当前插件目录",Icon("\uE8B7",14),()=>OpenFolder(Path.GetDirectoryName(item.Config)!)),
            Command("重新读取配置",Icon("\uE72C",14),Render),
            parameters);
        var targetLabel=Text(LocalText.Label("配置目标"));
        var selector=Pair(targetLabel,target,true);
        selector.ColumnDefinitions[1].MaxWidth=200;
        var top=Pair(selector,actions);
        // Keep every command on the same row even with a narrow window or long translations.
        var unconstrained=new Windows.Foundation.Size(double.PositiveInfinity,double.PositiveInfinity);
        targetLabel.Measure(unconstrained);
        double labelWidth=targetLabel.DesiredSize.Width+selector.ColumnSpacing;
        selector.SizeChanged+=(_,e)=>targetLabel.Visibility=Show(e.NewSize.Width>=labelWidth+120);
        double fullWidth=0;
        top.SizeChanged+=(_,e)=>
        {
            if (fullWidth==0)
            {
                actions.Measure(unconstrained);
                fullWidth=labelWidth+selector.ColumnDefinitions[1].MaxWidth+top.ColumnSpacing+actions.DesiredSize.Width;
            }
            foreach (var label in commandLabels) label.Visibility=Show(e.NewSize.Width>=fullWidth);
        };
        ConfigCommands.Content=top;
        if (!profile.CompactPluginHeader)
        {
            var name=Text(DisplayPlugin(item),18);
            name.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
            var description=Muted(info.GetValueOrDefault("Description",item.Id));
            description.FontSize=12;
            description.TextTrimming=TextTrimming.CharacterEllipsis;
            description.MaxLines=2;
            description.Opacity=.6;
            var logo=new Image { Width=42,Height=42,Source=(ImageSource)Root.Resources["AppEmblem"] };
            var summary=Pair(logo,Stack(4,name,description),true);
            summary.ColumnSpacing=16;
            var modified=Stack(4,Text(LocalText.Label("修改时间"),12),Text(File.GetLastWriteTime(item.Config).ToString("g"),12));
            modified.Opacity=.6;
            modified.HorizontalAlignment=HorizontalAlignment.Right;
            var caption=Pair(summary,modified);
            caption.SizeChanged+=(_,e)=>modified.Visibility=Show(e.NewSize.Width>580);
            caption.Margin=new Thickness(0,0,24,24);
            Toolbar.Children.Add(caption);
        }
        var enabled=Line(8,InjectionSwitch(),Strong(LocalText.Label("启用注入")));
        if (!item.Enabled)
            enabled.Children.Add(Click("启用当前插件",()=>{ item.SetEnabled(true); Save(); Render(); }));
        var search=Field("",pageSearch);
        search.PlaceholderText="搜索设置名称或配置键";
        search.Width=254;
        search.MaxWidth=320;
        search.HorizontalAlignment=HorizontalAlignment.Right;
        AutomationProperties.SetName(search,"搜索设置");
        var groups=new[]{"全部","帧率与画质","镜头与视角","界面与显示","快捷操作","隐私保护","奖励领取","调试与其他"};
        var group=new ComboBox {ItemsSource=groups.Select(LocalText.Label).ToArray(),
            SelectedIndex=Math.Max(0,Array.IndexOf(groups,configFilter)),Width=136};
        AutomationProperties.SetName(group,"配置分组");
        var collapse=new CheckBox { Content=LocalText.Label("自动折叠关联参数"),IsChecked=profile.AutoCollapsePluginOptions };
        var options=Line(16,group,collapse);
        options.Visibility=Show(main);
        var filters=Pair(enabled,Pair(search,options),true);
        filters.SizeChanged+=(_,e)=>search.Width=Math.Clamp(e.NewSize.Width-enabled.ActualWidth-options.ActualWidth-32,120,320);
        filters.Margin=new Thickness(0,0,0,12);
        Toolbar.Children.Add(filters);

        var editable=settings.Where(p=>p.Value.ContainsKey("Value") && !p.Key.Equals("General",StringComparison.OrdinalIgnoreCase)).ToArray();
        if (editable.Length==0)
        {
            search.Visibility=options.Visibility=Visibility.Collapsed;
            Body.Children.Add(Muted("此插件没有可编辑的配置项。如插件附带 config.ini，请导入包含该文件和 DLL 的文件夹或压缩包。"));
            return;
        }
        Body.Children.Add(PresetStrip(item));
        var fields=new List<(string Key,string Id,string Label,string? Parent,FrameworkElement Row)>();
        var switches=new Dictionary<string,ToggleSwitch>();
        var gamepads=new List<Action<GamepadFamilies>>();
        var pinnedRows=new ActionRows { ColumnGap=24,RowGap=24 };
        var divider=new Microsoft.UI.Xaml.Shapes.Rectangle { Style=StyleFor("RowDividerStyle"),Margin=new Thickness(0,8,0,8) };
        var grid=new ActionRows { ColumnGap=24,RowGap=24 };
        Body.Children.Add(pinnedRows);
        Body.Children.Add(divider);
        Body.Children.Add(grid);
        var empty=Muted("找不到匹配的设置");
        Body.Children.Add(empty);
        void RefreshChildren()
        {
            // Keep the focused switch in place and leave the hidden editors' values untouched.
            bool fold=profile.AutoCollapsePluginOptions && string.IsNullOrWhiteSpace(search.Text);
            foreach (var f in fields)
                if (f.Parent!=null && switches.TryGetValue(f.Parent,out var parent))
                    f.Row.Visibility=Show(!fold || parent.IsOn);
            bool pinned=pinnedRows.Children.Any(c=>c.Visibility==Visibility.Visible);
            bool regular=grid.Children.Any(c=>c.Visibility==Visibility.Visible);
            pinnedRows.Visibility=Show(pinned);
            grid.Visibility=Show(regular);
            divider.Visibility=Show(pinned && regular);
            empty.Visibility=Show(!pinned && !regular);
        }
        void Filter(bool animate=false)
        {
            pinnedRows.Children.Clear();
            grid.Children.Clear();
            pageSearch=search.Text;
            var term=pageSearch.Trim();
            var matches=term.Length==0 ? null : fields.Where(f=>
                (f.Key+" "+f.Label+" "+LocalText.Label(f.Label)).Contains(term,StringComparison.OrdinalIgnoreCase))
                .Select(f=>f.Key).ToHashSet();
            var parents=matches==null ? null : fields.Where(f=>f.Parent!=null && matches.Contains(f.Key))
                .Select(f=>f.Parent!).ToHashSet();
            foreach (var f in fields.OrderByDescending(f=>main && configFilter=="快捷操作" &&
                             f.Key is "EnableQuickClaim" or "ClaimAllKey" or "EnableQuickForge" or "ForgeKey"))
            {
                bool match=matches!=null
                    ? matches.Contains(f.Key) || parents!.Contains(f.Key) || f.Parent!=null && matches.Contains(f.Parent)
                    : !main || group.SelectedIndex<=0 || Category(f.Key)==configFilter;
                if (match) (profile.Pinned.Contains(f.Id) ? pinnedRows : grid).Children.Add(f.Row);
            }
            RefreshChildren();
            if (animate)
            {
                int index=0;
                foreach (var field in pinnedRows.Children.Concat(grid.Children).OfType<FrameworkElement>()
                             .Where(c=>c.Visibility==Visibility.Visible).Take(16))
                    Motion.RevealField(field,index++);
            }
        }
        foreach (var (key,data) in editable)
        {
            var label=data.GetValueOrDefault("Name",key);
            var id=item.Id+"/"+key;
            var value=data["Value"];
            bool saving=false;
            bool Commit(string next)
            {
                if (saving || next==value) return true;
                saving=true;
                try
                {
                    if (File.GetLastWriteTimeUtc(item.Config)!=original)
                        throw new IOException(LocalText.Label("配置已在外部修改，请点击「重新读取配置」后再试。"));
                    profile.ApplyPluginChanges(item,new() { [key]=next });
                    value=next;
                    original=File.GetLastWriteTimeUtc(item.Config);
                    Save();
                    return true;
                }
                catch (Exception ex) { ShowNotice(ex.Message,InfoBarSeverity.Error); return false; }
                finally { saving=false; }
            }

            var pin=new Button { Style=(Style)Application.Current.Resources["PluginSettingActionButtonStyle"] };
            void MarkPin()
            {
                bool pinned=profile.Pinned.Contains(id);
                pin.Opacity=pinned ? 1 : .52;
                pin.Content=Icon(pinned ? "\uE77A" : "\uE718",12);
                Describe(pin,(pinned ? "取消置顶 · " : "置顶 · ")+label);
            }
            MarkPin();
            var caption=Text(main ? LocalText.Label(label) : label,12);
            caption.Style=(Style)Application.Current.Resources["PluginSettingLabelStyle"];
            caption.MaxWidth=190;
            caption.TextWrapping=TextWrapping.NoWrap;
            var detail=data.GetValueOrDefault("Description","");
            ToolTipService.SetToolTip(caption,detail.Length==0 ? label : label+"\n"+detail);
            var line=Line(4,caption);
            if (detail.Length>0)
            {
                var help=new Button { Style=(Style)Application.Current.Resources["PluginSettingActionButtonStyle"],
                    Content=Icon("\uE9CE",12),Flyout=new Flyout {Content=new TextBlock {Text=detail,MaxWidth=320,TextWrapping=TextWrapping.Wrap}} };
                Describe(help,detail);
                line.Children.Add(help);
            }
            line.Children.Add(pin);
            string type=data.GetValueOrDefault("Type","").ToLowerInvariant();
            FrameworkElement editor;
            if ((type is "bool" or "boolean") && (value is "0" or "1" || bool.TryParse(value,out _)))
            {
                bool numeric=value is "0" or "1";
                bool On()=>value=="1" || value.Equals("true",StringComparison.OrdinalIgnoreCase);
                var toggle=new ToggleSwitch { IsOn=On(),OnContent=LocalText.Label("开"),OffContent=LocalText.Label("关"),MinWidth=0 };
                if (main) switches[key]=toggle;
                toggle.Toggled+=(_,_)=>
                {
                    if (toggle.IsOn==On()) return;
                    if (!Commit(numeric ? toggle.IsOn ? "1" : "0" : toggle.IsOn ? "true" : "false")) toggle.IsOn=On();
                    else if (main) RefreshChildren();
                };
                editor=toggle;
            }
            else if (type=="key" && int.TryParse(value,out int keyCode))
            {
                var picker=KeyPicker(keyCode,_=>{},v=>Commit(v.ToString()));
                picker.Width=240;
                picker.HorizontalContentAlignment=HorizontalAlignment.Left;
                editor=picker;
            }
            else if (type=="enum" && (data.GetValueOrDefault("OptionsSource","").Equals("gamepad",StringComparison.OrdinalIgnoreCase)
                || Choices(data.GetValueOrDefault("Options","")).Count>0))
            {
                var combo=new ComboBox { Width=240, DisplayMemberPath="Label" };
                string chosen=value;
                bool pad=data.GetValueOrDefault("OptionsSource","").Equals("gamepad",StringComparison.OrdinalIgnoreCase);
                bool loading=false;
                void Reload(GamepadFamilies devices)
                {
                    loading=true;
                    var options=pad ? GamepadButtonCatalog.Create(devices).ToList() : Choices(data.GetValueOrDefault("Options",""));
                    int index=options.FindIndex(x=>pad ? GamepadButtonCatalog.Role(x.Value)==GamepadButtonCatalog.Role(chosen) : x.Value==chosen);
                    if (index<0) { index=options.Count; options.Add(new(chosen,chosen)); }
                    combo.ItemsSource=options;
                    combo.SelectedIndex=index;
                    loading=false;
                }
                Reload(GamepadFamilies.None);
                if (pad) gamepads.Add(Reload);
                combo.SelectionChanged+=(_,_)=> { if (!loading && combo.SelectedItem is PluginConfigChoice pick) { if (Commit(pick.Value)) chosen=pick.Value; else Reload(GamepadConnectionWatcher.ReadConnectedFamilies()); } };
                editor=combo;
            }
            else
            {
                var box=Field("",value,width:240);
                box.LostFocus+=(_,_)=> { if (!Commit(box.Text)) box.Text=value; };
                box.KeyDown+=(_,e)=>
                {
                    if (e.Key==Windows.System.VirtualKey.Enter)
                    {
                        if (!Commit(box.Text)) box.Text=value;
                        e.Handled=true;
                    }
                };
                editor=box;
            }
            AutomationProperties.SetName(editor,label);
            var row=Stack(8,line,editor);
            row.Style=(Style)Application.Current.Resources["PluginSettingContainerStyle"];
            fields.Add((key,id,label,main ? PluginOptions.ParentSwitch(key) : null,row));
            pin.Click+=(_,_)=>
            {
                if (!profile.Pinned.Remove(id)) profile.Pinned.Add(id);
                Save();
                MarkPin();
                Motion.MovePinned(row,Scroll,fields.Select(f=>f.Row),()=>
                {
                    var offset=Scroll.VerticalOffset;
                    Filter();
                    Scroll.UpdateLayout();
                    Scroll.ChangeView(null,offset,null,true);
                });
            };
        }
        if (main)
        {
            collapse.Click+=(_,_)=>
            {
                profile.AutoCollapsePluginOptions=collapse.IsChecked==true;
                RefreshChildren();
                Save();
            };
            // Some child settings were added much later than their switch in the INI.
            var order=fields.Select((f,i)=>(f.Key,i)).ToDictionary(p=>p.Key,p=>p.i);
            fields=fields.OrderBy(f=>order.GetValueOrDefault(f.Parent ?? f.Key,order[f.Key]))
                .ThenBy(f=>f.Parent!=null).ToList();
        }
        search.TextChanged+=(_,_)=> { Filter(); Scroll.ChangeView(null,0,null,true); };
        group.SelectionChanged+=(_,_)=>
        {
            if (group.SelectedIndex<0) return;
            configFilter=groups[group.SelectedIndex];
            if (search.Text.Length>0) search.Text="";
            else Filter();
            Scroll.ChangeView(null,0,null,true);
        };
        Filter(animate:true);
        if (gamepads.Count!=0)
        {
            void Refresh()
            {
                var devices=GamepadConnectionWatcher.ReadConnectedFamilies();
                foreach (var refresh in gamepads) refresh(devices);
            }
            configWatcher=new GamepadConnectionWatcher(()=>DispatcherQueue.TryEnqueue(Refresh));
        }
    }
}
