// Adapted from DailyNoteService, DailyNoteParser and GameRecordWarmUpService (MIT).
using System.Text;
using System.Text.Json;

namespace GenshinValhalla.Services.Miyoushe;

internal sealed record DailyNoteData(DateTimeOffset Updated, string? Resin, string? Tasks, string? HomeCoin,
    string? Expeditions, string? Transformer, string? Finished)
{
    public IEnumerable<(string Image,string Label,string Value)> Rows(IReadOnlyCollection<string> hidden)
    {
        if (Resin != null && !hidden.Contains("树脂")) yield return ("Resin","树脂",Resin);
        if (Tasks != null && !hidden.Contains("委托")) yield return ("DailyTasks","每日委托",Tasks);
        if (HomeCoin != null && !hidden.Contains("洞天宝钱")) yield return ("HomeCoin","洞天宝钱",HomeCoin);
        if (Expeditions != null && !hidden.Contains("派遣完成")) yield return ("Expeditions","探索派遣",Expeditions);
        if (Transformer != null && !hidden.Contains("参量质变仪")) yield return ("Transformer","参量质变仪",Transformer);
    }

    public string Describe(Role role,IReadOnlyCollection<string> hidden)
    {
        var fields = Rows(hidden).Select(row=>$"{row.Label} {row.Value}").ToList();
        if (Finished != null && !hidden.Contains("派遣完成")) fields.Add($"派遣完成 {Finished}");
        return $"{role}　{Updated.LocalDateTime:g}\n"+(fields.Count==0 ? "已隐藏所有项目" : string.Join("\n",fields));
    }

    internal static DailyNoteData Parse(JsonElement data)
    {
        int? Number(string key) => data.Get(key) is { ValueKind: JsonValueKind.Number } field &&
            field.TryGetInt32(out int n) && n>=0 ? n : null;
        string? Pair(string name,string maximum,int fallback) =>
            Number(name) is int n ? $"{n}/{Number(maximum) ?? fallback}" : null;
        var expeditions = data.Get("expeditions");
        string? finished = expeditions.ValueKind == JsonValueKind.Array && Number("current_expedition_num") is int count
            ? $"{expeditions.EnumerateArray().Count(x => x.Text("status") == "Finished")}/{count}" : null;
        string? time = null;
        var transformer = data.Get("transformer");
        var timer = transformer.Get("recovery_time");
        if (transformer.Get("obtained").ValueKind == JsonValueKind.True && timer.ValueKind == JsonValueKind.Object)
        {
            int Read(string part) => timer.Get(part) is { ValueKind: JsonValueKind.Number } val &&
                val.TryGetInt32(out int n) ? n : 0;
            time = timer.Get("reached").ValueKind == JsonValueKind.True
                ? "已就绪" : $"{Read("Day")}天{Read("Hour")}时{Read("Minute")}分";
        }
        var result = new DailyNoteData(DateTimeOffset.Now,Pair("current_resin","max_resin",200),
            Pair("finished_task_num","total_task_num",4),Pair("current_home_coin","max_home_coin",2400),
            Pair("current_expedition_num","max_expedition_num",5),time,finished);
        return result.Rows([]).Any() ? result : throw new InvalidDataException("米游社未返回便笺数据");
    }
}

internal sealed partial class CommunityClient
{
    private const string RecordBase = "https://api-takumi-record.mihoyo.com/game_record/app";
    private const string NotePath = "/genshin/api/dailyNote";
    private const string NoteVersion = "2.112.0";
    private const string NoteSalt = "xV8v4Qu54lUKrEYFZkJhB8cuOh9Asafs";
    private readonly Dictionary<(string Device, string Role, string Server),DateTimeOffset> warmed = [];

    private static string RecordCookie(Session user)
    {
        var cookies = Cookies(user);
        var parts = new List<string>();
        void AddPair(string name,string token,string mid)
        {
            foreach (var suffix in new[] { "", "_v2" })
            {
                if (!cookies.TryGetValue(name+suffix,out var account) || !cookies.TryGetValue(token+suffix,out var value))
                    continue;
                if (user.Identity != account) throw new InvalidOperationException("账号不一致，请重新登录");
                parts.Add($"{name}{suffix}={account}");
                parts.Add($"{token}{suffix}={value}");
                if (suffix.Length != 0 && (cookies.GetValueOrDefault(mid) ?? user.Passport?.Mid) is string id)
                    parts.Add($"{mid}={id}");
                break;
            }
        }
        AddPair("account_id","cookie_token","account_mid_v2");
        AddPair("ltuid","ltoken","ltmid_v2");
        if (parts.Count == 0) throw new SessionExpiredException();
        return string.Join("; ",parts);
    }

    private async Task<Reply> RecordRequest(Session user,string path,string query,string stage,
        bool widget=false,string? body=null,string? header=null,string? answer=null,CancellationToken token=default)
    {
        using var request = new HttpRequestMessage(body==null ? HttpMethod.Get : HttpMethod.Post,
            RecordBase+path+(query.Length>0 ? "?"+query : ""));
        if (body != null) request.Content = new StringContent(body,Encoding.UTF8,"application/json");
        var headers = request.Headers;
        headers.Add("Cookie",widget ? PassportCookie(user.Passport!) : RecordCookie(user));
        headers.Add("x-rpc-app_version",NoteVersion);
        // 扫码会话的小组件需要 App 类型，网页类型会返回 -10001。
        headers.Add("x-rpc-client_type",widget ? "2" : "5");
        SetDevice(request,user);
        if (!widget) headers.Add("x-rpc-tool_verison","v6.6.1-gr-cn");
        headers.Add("x-rpc-page","v6.6.1-gr-cn_#/ys");
        headers.Add("X-Requested-With","com.mihoyo.hyperion");
        headers.Add("Origin",Webstatic);
        headers.Referrer = new Uri(Webstatic);
        headers.Add("Accept","application/json, text/plain, */*");
        headers.Add("Accept-Language","zh-CN,zh;q=0.9,en-US;q=0.8,en;q=0.7");
        headers.UserAgent.ParseAdd(GameAgent+NoteVersion);
        headers.Add("DS",AppDs(widget ? MobileSalt : NoteSalt,body ?? "",true,query));
        if (path.StartsWith("/card/",StringComparison.Ordinal))
        {
            headers.Add("x-rpc-challenge_game","2");
            headers.Add("x-rpc-challenge_path","/game_record/app"+NotePath);
        }
        if (header != null) headers.Add(header,answer);
        return await SendAsync(request,stage,token);
    }

    private async Task WarmUpAsync(Session user,Role role,string query)
    {
        var key = (user.DeviceId,role.Uid,role.Region);
        if (warmed.GetValueOrDefault(key)>DateTimeOffset.UtcNow) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            var index = await RecordRequest(user,"/genshin/api/index","avatar_list_type=1&"+query,"战绩预加载",token:timeout.Token);
            if (index.Code == 0) warmed[key] = DateTimeOffset.UtcNow.AddMinutes(5);
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or OperationCanceledException)
        { /* 预加载失败不影响正式查询。 */ }
    }

    public async Task<DailyNoteData> DailyNote(Session user)
    {
        var role = user.Current ?? throw new InvalidOperationException("未绑定国服原神角色");
        var query = $"role_id={Uri.EscapeDataString(role.Uid)}&server={Uri.EscapeDataString(role.Region)}";
        await WarmUpAsync(user,role,query);
        var reply = await RecordRequest(user,NotePath,query,"查询便笺");
        if (reply.Code == 1034 && Verify != null)
        {
            try
            {
                var (header,answer) = await AskForVerification(reply,body =>
                    RecordRequest(user,body==null ? "/card/wapi/createVerification" : "/card/wapi/verifyVerification",
                        body==null ? "is_high=true" : "","便笺验证",body:body));
                reply = await RecordRequest(user,NotePath,query,"查询便笺",header:header,answer:answer);
            }
            catch (Exception ex) when (HasAppSession(user) && ex is InvalidOperationException or InvalidDataException)
            { /* 仍可使用当前扫码账号的官方小组件。 */ }
        }
        var data = reply.Code is 5003 or 1034
            ? await NoteWidgetAsync(user,role,reply.Code) : reply.RequireData();
        return DailyNoteData.Parse(data);
    }

    private async Task<JsonElement> NoteWidgetAsync(Session user,Role selected,int code)
    {
        if (!HasAppSession(user))
            throw new InvalidOperationException($"便笺暂不可用（{code}），请用米游社 App 扫码登录后重试");

        // 小组件可能省略 UID，先核对当前账号唯一的绑定角色，再检查返回的角色和区服。
        var roles = await GenshinRolesAsync(user);
        if (roles.Length!=1 || roles[0].Uid!=selected.Uid || roles[0].Region!=selected.Region)
            throw new InvalidOperationException($"便笺暂不可用（{code}），无法确认小组件所属角色");

        var reply = await RecordRequest(user,"/genshin/aapi/widget/v2","game_id=2","查询便笺小组件",widget:true);
        var data = reply.RequireData(false);
        foreach (var identity in new[] { data,data.Get("role"),data.Get("game_role") })
        {
            if (identity.ValueKind==JsonValueKind.Undefined) continue;
            if (identity.ValueKind!=JsonValueKind.Object || identity.EnumerateObject().Any(field => field.Name switch
            {
                "game_uid" or "game_role_id" or "uid" or "role_id" => field.Value.ToString()!=selected.Uid,
                "region" or "server" => field.Value.ToString()!=selected.Region,
                _ => false
            }))
                throw new InvalidDataException("小组件与当前角色不符");
        }
        return data;
    }
}
