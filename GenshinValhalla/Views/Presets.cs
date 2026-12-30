namespace GenshinValhalla;

public sealed partial class MainWindow
{
    private static LocalPlugin MainPlugin() => PluginCatalog.ReadMain(AppPaths.Plugins);

    private bool GraphicsRegion()
    {
        if (!Directory.Exists(profile.DirectoryPath)) throw new IOException("请先选择已安装的游戏目录。");
        return new GameServerConfigurationService().TryDetectCurrentScheme(profile.DirectoryPath)?.IsOversea
            ?? throw new IOException("无法识别游戏区服，请检查游戏目录。");
    }

    private async Task<GameGraphics> CaptureGraphics()
    {
        await GameServerOperation.EnsureGameClosedAsync();
        return GameGraphics.Capture(GraphicsRegion());
    }

    private async Task UsePluginPreset(LocalPlugin plugin,PluginPreset preset)
    {
        var presets=profile.PresetsFor(plugin);
        if (preset.Graphics==null) presets.Switch(plugin,preset);
        else
        {
            bool overseas=GraphicsRegion();
            using var lease=await GameServerOperation.EnterAsync(profile.DirectoryPath,default);
            presets.Switch(plugin,preset,graphics=>graphics.Restore(overseas));
        }
        Save();
        Render();
        ShowNotice($"已切换到「{preset.Name}」"+(preset.Graphics==null ? "" : "，已恢复游戏画质"),InfoBarSeverity.Success);
    }

    private async Task ChooseHomePresets()
    {
        var main=MainPlugin();
        var presets=profile.PresetsFor(main);
        var pins=presets.Items.Select(p=>new CheckBox
        {
            Content=p.Name+(p.Graphics==null ? "" : " · 含游戏画质"),IsChecked=p.Pinned
        }).ToArray();
        var body=Stack(12,Muted("勾选要在首页显示的主插件预设。可在注入设置中新建和编辑。"),
            new ScrollViewer { MaxHeight=270,Content=Stack(4,pins) });
        if (!await Dialog("管理快速预设",body,"保存")) return;
        for (int i=0;i<pins.Length;i++) presets.Items[i].Pinned=pins[i].IsChecked==true;
        Save();
        Render();
    }

    private FrameworkElement PresetStrip(LocalPlugin item)
    {
        var presets=profile.PresetsFor(item);
        bool main=item.Id=="Main";
        var switches=Line(8);
        foreach (var preset in presets.Items)
        {
            var pick=ButtonFor(preset.Name,()=>UsePluginPreset(item,preset),preset==presets.Current);
            pick.MaxWidth=168;
            pick.Padding=new Thickness(11,5,11,6);
            var title=Text(preset.Name,13);
            title.MaxLines=1;
            pick.Content=title;
            Describe(pick,preset.Name+(preset.Graphics==null ? "" : " · 含游戏画质"));
            var menu=Menu(("重命名",async ()=>
            {
                var name=Field("预设名称",preset.Name);
                if (!await Dialog("重命名预设",name,"保存")) return;
                presets.Rename(preset,name.Text);
                Refresh();
            }));
            void Option(string label,Func<Task> run)
            {
                var command=new MenuFlyoutItem { Text=LocalText.Label(label) };
                command.Click+=async (_,_)=>await GuardAsync(run);
                menu.Items.Add(command);
            }
            if (main)
            {
                Option(preset.Pinned ? "从首页隐藏" : "显示在首页",()=>Guard(()=>
                {
                    preset.Pinned=!preset.Pinned;
                    Refresh();
                }));
                Option(preset.Graphics==null ? "保存当前游戏画质" : "更新游戏画质",async ()=>
                {
                    if (!await Confirm($"将当前客户端的画质保存到「{preset.Name}」？切换到此预设时将恢复保存的画质。请先退出游戏。")) return;
                    preset.Graphics=await CaptureGraphics();
                    Refresh();
                });
                if (preset.Graphics!=null) Option("移除游戏画质",()=>Guard(()=>{ preset.Graphics=null; Refresh(); }));
            }
            Option("删除预设",async ()=>
            {
                if (!await Confirm($"删除预设「{preset.Name}」？保留当前插件参数。")) return;
                presets.Remove(preset);
                Refresh();
            });
            pick.ContextFlyout=menu;
            var more=new Button {Content=Icon("\uE712",14),Flyout=menu,Padding=new Thickness(5,4,5,4),MinWidth=0,
                Style=(Style)Application.Current.Resources["SubtleButtonStyle"]};
            Describe(more,preset.Name+" · 预设选项");
            switches.Children.Add(Line(1,pick,more));
        }
        var create=SplitAction("新建预设",async ()=>
        {
            var name=Field("预设名称","");
            name.PlaceholderText=LocalText.Label("请输入新预设名称");
            var include=new CheckBox { Content=LocalText.Label("同时保存当前游戏画质"),Visibility=Show(main) };
            var hint=Muted("勾选后，请先退出游戏。切换到此预设会恢复该区服的画质设置。");
            hint.Visibility=Visibility.Collapsed;
            include.Checked+=(_,_)=>hint.Visibility=Visibility.Visible;
            include.Unchecked+=(_,_)=>hint.Visibility=Visibility.Collapsed;
            var body=Stack(10,name,Muted("从当前插件参数创建，后续修改会自动保存到新预设。"),include,hint);
            if (!await Dialog("创建新预设",body,"创建")) return;
            var graphics=include.IsChecked==true ? await CaptureGraphics() : null;
            presets.Create(item,name.Text,graphics);
            Refresh();
        },("重置全部",async ()=>
        {
            if (!await Confirm("清除此插件的全部预设？当前插件参数会保留为默认预设。")) return;
            presets.Items.Clear();
            presets.EnsureCurrent(item);
            Refresh();
        }));
        var strip=presetStrip=new ScrollViewer { Content=switches,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollMode=ScrollMode.Enabled,VerticalScrollMode=ScrollMode.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Disabled };
        var header=Strong(LocalText.Label("配置预设"));
        if (presets.Current==null) header.Text+=" · 未选择";
        var layout=Pair(Pair(header,strip,true),create);
        layout.ColumnSpacing=16;
        layout.Margin=new Thickness(0,4,0,12);
        return layout;

        void Refresh()
        {
            Save();
            Render();
        }
    }
}
