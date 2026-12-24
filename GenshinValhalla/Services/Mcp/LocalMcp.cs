using System.Text.Json;
using GenshinValhalla.Models.GameServer;
using GenshinValhalla.Helpers;

namespace GenshinValhalla.Services.Mcp;

internal sealed class LocalMcp(Func<string,JsonElement,CancellationToken,Task<object>> invoke) : IDisposable
{
    private readonly McpHttpServer server = new();

    public void Start() => server.StartAsync(8790, Handle).GetAwaiter().GetResult();
    public void Dispose() => server.StopAsync().GetAwaiter().GetResult();

    private static object Tool(string name,string description,params string[] fields) => new
    {
        name, description,
        inputSchema=new {type="object",properties=fields.ToDictionary(f=>f,f=>new {type="string"}),required=fields,additionalProperties=false}
    };
    private static readonly object[] Tools=[
        Tool("game_status","查看游戏运行状态"),Tool("get_game_status","查看游戏运行状态"),
        Tool("plugins_list","查看本地插件"),Tool("list_plugins","查看本地插件"),
        Tool("get_plugin_config","读取本地插件设置","plugin"),
        Tool("set_plugin_config","修改一个已有插件参数","plugin","section","value"),
        Tool("set_plugin_enabled","启用或停用插件，enabled 填 true 或 false","plugin","enabled"),
        Tool("list_servers","列出本机可用的游戏渠道"),Tool("switch_server","选择渠道并打开转换确认页","server"),
        Tool("open_page","打开首页、游戏、插件、工具或设置","page"),
        Tool("open_tool_window","打开实时便笺、祈愿记录、游戏时长或系统诊断","tool"),
        Tool("set_window_state","显示或隐藏主窗口，state 填 show 或 hide","state"),
        Tool("start_game","启动游戏，mode 填 plain 或 plugins","mode"),
        Tool("stop_game","请求关闭本启动器启动的游戏窗口"),
        Tool("get_gacha_overview","本机祈愿存档合并统计"),
        Tool("get_gacha_records","最近 100 条本地祈愿记录"),
        Tool("search_gacha_pools","本地存档的卡池列表"),
        Tool("get_gacha_pool_records","查询指定卡池的最近 100 条记录","pool"),
        Tool("read_crash_log","查看启动器最近的异常摘要")
    ];

    internal async Task<McpHttpResponse> Handle(McpHttpRequest request, CancellationToken token)
    {
        if (request.Header("Host") is not ("127.0.0.1:8790" or "localhost:8790") || request.Header("Origin") != null)
            return McpHttpResponse.Empty(403);
        if (request.Method != "POST" || request.Path != "/mcp") return McpHttpResponse.Empty(405);
        using var doc = JsonDocument.Parse(request.Body);
        var root = doc.RootElement;
        if (!root.TryGetProperty("id",out var id)) return McpHttpResponse.Empty(202);
        object? result = root.GetProperty("method").GetString() switch
        {
            "initialize" => new { protocolVersion="2025-03-26", capabilities=new { tools=new {} },
                serverInfo=new { name="GenshinValhalla",version=typeof(LocalMcp).Assembly.GetName().Version!.ToString() } },
            "ping" => new {},
            "tools/list" => new { tools=Tools },
            "tools/call" => await Call(root.GetProperty("params"),token),
            _ => null
        };
        return McpHttpResponse.Json(200,result == null
            ? McpJson.Serialize(new { jsonrpc="2.0",id,error=new { code=-32601,message="Unknown method or tool" } })
            : McpJson.Serialize(new { jsonrpc="2.0",id,result }));
    }

    private async Task<object?> Call(JsonElement call,CancellationToken token)
    {
        var name=call.GetProperty("name").GetString();
        if (!Tools.Any(t=>McpJson.ToElement(t).GetProperty("name").GetString()==name)) return null;
        var args=call.TryGetProperty("arguments",out var parameters) ? parameters : McpJson.ToElement(new {});
        try
        {
            return name switch
            {
                "game_status" or "get_game_status" => Content(new { running=await GameProcessHelper.IsGameRunningAsync() }),
                "plugins_list" or "list_plugins" => Content(PluginCatalog.Read(new()).Select(p=>new {p.Id,p.Name,p.Enabled})),
                "list_servers" => Content(GameServerScheme.Selectable.Select(s=>s.DisplayName)),
                _ => Content(await invoke(name!,args,token))
            };
        }
        catch(Exception)
        {
            return new { isError=true, content=new[] { new {type="text",text="操作已取消、参数无效或本机数据不可用"} } };
        }
        static object Content(object data) => new { content = new[] { new { type="text",text=McpJson.Serialize(data) } } };
    }
}
