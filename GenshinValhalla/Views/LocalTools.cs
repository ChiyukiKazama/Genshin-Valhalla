using System.Text.Json;
namespace GenshinValhalla;

public sealed partial class MainWindow
{
    private readonly SemaphoreSlim toolLock=new(1,1);
    private async Task<object> HandleLocalTool(string name,JsonElement args,CancellationToken token)
    {
        if (!await toolLock.WaitAsync(0,token)) throw new InvalidOperationException();
        try
        {
            var done=new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            var data=args.Clone();
            if (!DispatcherQueue.TryEnqueue(async ()=>
            {
                try { done.TrySetResult(await HandleConfirmedTool(name,data,token)); }
                catch (Exception ex) { done.TrySetException(ex); }
            })) throw new OperationCanceledException();
            return await done.Task.WaitAsync(token);
        }
        finally { toolLock.Release(); }
    }

    private async Task<object> HandleConfirmedTool(string name,JsonElement data,CancellationToken token)
    {
        string Read(string key)=>data.GetProperty(key).GetString() ?? throw new ArgumentException();
        var details=data.ToString();
        if (details.Length>320 || data.ValueKind!=JsonValueKind.Object) throw new ArgumentException();
        token.ThrowIfCancellationRequested();
        if (!await Confirm($"允许本机 MCP 客户端执行以下操作？\n\n{name}\n{details}")) throw new OperationCanceledException();
        token.ThrowIfCancellationRequested();
        if (!profile.LocalMcp) throw new OperationCanceledException();
        switch (name)
        {
            case "get_plugin_config":
            case "set_plugin_enabled":
            case "set_plugin_config":
                var plugin=PluginCatalog.Read(profile).Single(p=>p.Id==Read("plugin"));
                if (name=="get_plugin_config") return PluginOptions.Read(plugin);
                if (name=="set_plugin_enabled") plugin.SetEnabled(bool.Parse(Read("enabled")));
                else
                {
                    var key=Read("section");
                    if (!PluginOptions.Read(plugin).ContainsKey(key)) throw new ArgumentException();
                    profile.ApplyPluginChanges(plugin,new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase) { [key]=Read("value") });
                }
                Save();
                Render();
                return "插件设置已更新";
            case "switch_server":
                OpenMaintenanceWindow(GameServerScheme.Selectable.First(s=>s.DisplayName==Read("server")));
                return "已选择目标，等待用户在转换窗口确认";
            case "open_page":
                var pageIndex=Array.IndexOf(Titles,Read("page"));
                if (pageIndex<0) pageIndex=Array.IndexOf(PageTitles,Read("page"));
                if (pageIndex<0) throw new ArgumentException();
                Navigate(pageIndex,immediate:true);
                return "页面已打开";
            case "open_tool_window":
                var tool=Read("tool");
                if (tool=="实时便笺") OpenNote();
                else Navigate(3,tool switch {"祈愿记录"=>1,"游戏时长"=>3,"系统诊断"=>2,_=>throw new ArgumentException()},immediate:true);
                return "工具已打开";
            case "set_window_state":
                if (Read("state")=="hide") AppWindow.Hide();
                else if (Read("state")=="show") ShowMain();
                else throw new ArgumentException();
                return "已更新";
            case "start_game":
                await Launch(Read("mode") switch { "plain"=>false, "plugins"=>true, _=>throw new ArgumentException() });
                return "启动请求已处理";
            case "stop_game":
                var game=profile.ActiveGames.Single();
                using (var process=Process.GetProcessById(game.Pid))
                    return game.Started==(DateTimeOffset)process.StartTime && process.CloseMainWindow();
            case "read_crash_log":
                var log=Storage.PathFor("startup.log");
                return (File.Exists(log) ? File.ReadLines(log).FirstOrDefault() : null) ?? "暂无异常记录";
            case "get_gacha_records":
            case "get_gacha_overview":
            case "search_gacha_pools":
            case "get_gacha_pool_records":
                var wishes=await Task.Run(()=>WishHistory.Load(Directory.GetFiles(AppPaths.Root,"uigf-*.json").OrderDescending()),token);
                return name switch
                {
                    "get_gacha_overview"=>WishHistory.Summary(wishes),
                    "search_gacha_pools"=>wishes.Select(x=>x.Pool).Distinct().ToArray(),
                    "get_gacha_pool_records"=>wishes.Where(x=>x.Pool==Read("pool")).Take(100).ToArray(),
                    _=>wishes.Take(100).ToArray()
                };
            default: throw new ArgumentException();
        }
    }
}
