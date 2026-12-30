// Adapted from the upstream game sign-in client (MIT).
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GenshinValhalla.Services.Miyoushe;

internal sealed record Role(string Uid, string Region, string Nickname)
{
    public override string ToString() => $"{Nickname} · {Uid}";
}

internal sealed record Session(string Cookie, string DeviceId, Role[] Roles, int Index, PassportSession? Passport = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public Role? Current => Roles.Length == 0 ? null : Roles[Index];
    internal string Display => Current?.ToString() ?? (Identity.All(char.IsAsciiDigit) && Identity.Length != 0
        ? $"米游社 · {Identity}" : "米游社 · 未绑定原神角色");
    public bool IncludeInBatch { get; init; }
    public int CheckinOrder { get; init; } = -1;
    public bool SignGames { get; init; } = true;
    public bool SignCommunity { get; init; } = true;
    public string[] Games { get; init; } = ["hk4e_cn"];
    // The old master switch could leave several paused games in Games. Only opt back into
    // games explicitly checked in the combined list.
    internal string[] SelectedGames => SignGames ? Games : [];
    internal Session WithCheckinGame(string biz,bool enabled) => this with
    {
        SignGames=true,
        Games=enabled ? SelectedGames.Union([biz]).ToArray() : SelectedGames.Where(g=>g!=biz).ToArray()
    };
    internal string Identity => Passport?.Account ?? WebIdentity;
    internal string WebIdentity => Cookie.Split(';',StringSplitOptions.TrimEntries)
        .Select(x=>x.Split('=',2)).FirstOrDefault(x=>x.Length==2 && x[0] is "account_id_v2" or "account_id" or "ltuid_v2" or "ltuid")?[1] ?? DeviceId;
}

internal sealed class SessionExpiredException() : Exception("登录已失效，请重新登录米游社");

internal sealed partial class CommunityClient(HttpClient http)
{
    private const string Api = "https://api-takumi.mihoyo.com";
    private const string Luna = Api + "/event/luna";
    private const string BoundRolesUrl = Api + "/binding/api/getUserGameRolesByCookie";
    internal sealed record SignGame(string Biz,string Name,string Activity,string Endpoint=Luna,string? Header=null,string? Referer=null);
    internal static readonly SignGame[] Games=
    [
        new("hk4e_cn","原神","e202311201442471",Luna,"hk4e"),
        new("hkrpg_cn","崩坏：星穹铁道","e202304121516551"),
        new("nap_cn","绝区零","e202406242138391","https://act-nap-api.mihoyo.com/event/luna/zzz","zzz"),
        new("bh3_cn","崩坏3","e202306201626331",Luna,null,"bh3"),
        new("bh2_cn","崩坏学园2","e202203291431091",Luna,null,"bh2"),
        new("nxx_cn","未定事件簿","e202202251749321",Luna,null,"nxx"),
        new("hyg_cn","星布谷地","e202611241658231",Luna+"/hyg","hyg")
    ];
    public CommunityClient() : this(new HttpClient(new HttpClientHandler
    {
        UseCookies = false, AllowAutoRedirect = false,
        AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate
    }) { Timeout = TimeSpan.FromSeconds(18) }) { }

    private sealed record Reply(string Stage, int Code, JsonElement Data, string? Aigis = null)
    {
        internal JsonElement RequireData(bool renew = true)
        {
            if (renew && Code is -100 or 10001) throw new SessionExpiredException();
            if (Code is 1028 or 1034) throw new InvalidOperationException($"{Stage}需要验证（{Code}）");
            if (Code != 0) throw new InvalidOperationException($"{Stage}失败（{Code}）");
            if (Data.ValueKind != JsonValueKind.Object) throw new InvalidDataException($"{Stage}返回数据不完整");
            return Data;
        }
    }

    private async Task<Reply> SendAsync(HttpRequestMessage request, string stage, CancellationToken token = default,
        bool checkin = false)
    {
        try
        {
            using var response = await http.SendAsync(request,token);
            // 米游社可能在非 2xx 响应头中要求用户验证，先交给验证窗口处理。
            if (response.Headers.TryGetValues("x-rpc-aigis",out var values))
                return new(stage,1034,default,values.FirstOrDefault());
            if (checkin && response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
                throw new RateLimitedException(stage,response.Headers.RetryAfter);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"{stage}失败（HTTP {(int)response.StatusCode}）");
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("retcode",out var rc) ||
                rc.ValueKind != JsonValueKind.Number || !rc.TryGetInt32(out var code))
                throw new InvalidDataException($"{stage}返回格式异常");
            if (checkin && code == -500004) throw new RateLimitedException(stage,response.Headers.RetryAfter);
            root.TryGetProperty("data",out var data);
            return new(stage,code,data.ValueKind == JsonValueKind.Object ? data.Clone() : default);
        }
        catch (JsonException) { throw new InvalidDataException($"{stage}返回格式异常"); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new InvalidOperationException($"{stage}超时，请稍后重试"); }
        catch (HttpRequestException) { throw new InvalidOperationException($"{stage}失败，请检查网络连接"); }
    }

    private const string Webstatic = "https://webstatic.mihoyo.com";
    private const string GameAgent = "Mozilla/5.0 (Linux; Android 12; Unspecified Device) AppleWebKit/537.36 (KHTML, like Gecko) Version/4.0 Chrome/103.0.5060.129 Mobile Safari/537.36 miHoYoBBS/";

    private static string GameDs(bool userInfo)
    {
        long t = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var r = userInfo ? RandomNumberGenerator.GetInt32(100000,200000).ToString(System.Globalization.CultureInfo.InvariantCulture)
            : RandomNumberGenerator.GetString("abcdefghijklmnopqrstuvwxyz0123456789",6);
        var salt = userInfo ? "xV8v4Qu54lUKrEYFZkJhB8cuoh9NXmz9" : "G1ktdwFL4IyGkHuuWSmz0wUe9Db9scyK";
        var input = $"salt={salt}&t={t}&r={r}";
        return $"{t},{r}," + Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(input))).ToLowerInvariant();
    }

    private static void ApplyWebHeaders(HttpRequestMessage request, Session session, SignGame? game = null, bool userInfo = false)
    {
        var headers = request.Headers;
        headers.Add("Cookie",session.Cookie);
        headers.Add("DS",GameDs(userInfo));
        headers.Add("x-rpc-device_id",session.DeviceId);
        headers.Add("x-rpc-client_type","5");
        headers.Add("x-rpc-app_version","2.93.1");
        headers.Add("x-rpc-channel","miyousheluodi");
        headers.Add("X-Requested-With","com.mihoyo.hyperion");
        headers.UserAgent.ParseAdd(GameAgent+"2.93.1");
        if (game?.Header is string scheme) headers.Add("x-rpc-signgame",scheme);
        string origin = game?.Referer == null ? "https://act.mihoyo.com" : Webstatic;
        headers.Add("Origin",origin);
        headers.Referrer = new Uri(game?.Referer==null ? origin + "/" : $"{origin}/bbs/event/signin/{game.Referer}/index.html?act_id={game.Activity}");
    }

    private async Task<JsonElement> Request(Session session, string url, string? body = null, SignGame? game=null,
        bool renew = true, bool checkin = false, CancellationToken token=default)
    {
        using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, url);
        ApplyWebHeaders(request,session,game);
        if (body != null) request.Content = new StringContent(body,Encoding.UTF8,"application/json");
        bool makeUp = url.EndsWith("/resign",StringComparison.Ordinal);
        var reply = await SendAsync(request,makeUp ? "补签" : url.Contains("/resign_info?") ? "查询补签次数" :
            game == null ? "查询绑定角色" : body != null ? "提交签到" :
            url.Contains("/home?") ? "获取奖励日历" : "查询签到状态",token,checkin:checkin);
        if (makeUp && reply.Code != 0) throw new InvalidOperationException(reply.Code switch
        {
            -5005 => "已达到补签次数上限",
            -5007 => "需先完成今日签到",
            -5008 => "没有可补签的日期",
            -5014 => "米游币不足",
            _ => $"补签失败（{reply.Code}）"
        });
        if (body != null && reply.Code == -5003) return default;
        if (body != null && reply.Code == 0) return reply.Data;
        return reply.RequireData(renew && body == null);
    }

    private async Task<Role[]> GenshinRolesAsync(Session session,CancellationToken token=default)
    {
        var data = await Request(session, BoundRolesUrl+"?game_biz=hk4e_cn",token:token);
        return data.GetProperty("list").EnumerateArray().Select(r => new Role(
            r.GetProperty("game_uid").ToString(),r.GetProperty("region").ToString(),r.GetProperty("nickname").ToString())).ToArray();
    }

    public async Task<Session> Login(string cookie,CancellationToken token=default)
    {
        if (string.IsNullOrWhiteSpace(cookie)) throw new InvalidOperationException("请先在米哈游页面完成登录");
        Session session = new(cookie, Guid.NewGuid().ToString("D"), [], 0);
        var roles = await GenshinRolesAsync(session,token);
        if (roles.Length == 0)
        {
            if (session.Identity==session.DeviceId || !session.Identity.All(char.IsAsciiDigit) || session.Identity.Length==0)
                throw new InvalidDataException("登录缺少账号信息，请重新登录");
            return session with { Games=[] };
        }
        return session with { Roles = roles };
    }

    public Task<string> Checkin(Session session) => CheckGame(session,"hk4e_cn");

    public async Task<string> CheckGame(Session session,string biz) =>
        (await ForGameRoles(session,Games.Single(g=>g.Biz==biz),true)).Message;

    internal async Task<string> GameSignStatusAsync(Session session,string biz) =>
        (await ForGameRoles(session,Games.Single(g=>g.Biz==biz),false)).Status;

    internal sealed record CheckinResult(string Message,string Status,bool MissingRole=false,bool Completed=false)
    {
        internal static CheckinResult Unbound(string message) => new(message,message,MissingRole:true);
        internal static CheckinResult Signed(string message) => new(message,LocalText.Label("今日已签到"),Completed:true);
        internal static CheckinResult Read(bool signed)
        {
            var status=LocalText.Label(signed ? "今日已签到" : "今日未签到");
            return new(status,status,Completed:signed);
        }
    }

    internal sealed record CheckinItem(SignGame? Game,Func<Session,Task<CheckinResult>> Run)
    {
        internal string Name => Game?.Name ?? "社区";
    }

    // 角色列表仅在同一账号、本轮勾选的多个游戏间复用。原神始终只处理选中的角色。
    internal IEnumerable<CheckinItem> CheckinItems(Session user,bool submit,Func<Session,bool> active)
    {
        var selected=Games.Where(g=>user.SelectedGames.Contains(g.Biz)).ToArray();
        bool combined=selected.Count(g=>g.Biz!="hk4e_cn")>1;
        Task<JsonElement>? roles=null;
        Session? source=null;
        Task<JsonElement> AllRoles(Session s)
        {
            // 同一轮的查询失败也只处理一次，登录刷新后可用新会话重新查询。
            if (roles==null || (roles.IsFaulted && source!=s))
            {
                source=s;
                roles=GameRequest(s,BoundRolesUrl,()=>active(s));
            }
            return roles;
        }

        foreach (var game in selected)
            yield return new(game,s=>ForGameRoles(s,game,submit,combined ? AllRoles : null,()=>active(s)));
        if (user.SignCommunity)
            yield return new(null,async s=>submit
                ? CheckinResult.Signed(await CommunitySign(s,()=>active(s)))
                : CheckinResult.Read(await CommunityStatusAsync(s,()=>active(s))));
    }

    private async Task<CheckinResult> ForGameRoles(Session session,SignGame game,bool submit,
        Func<Session,Task<JsonElement>>? allRoles=null,Func<bool>? active=null)
    {
        async Task<CheckinResult> Run(Role role) => submit
            ? CheckinResult.Signed(await CheckRole(session,role,game,active))
            : CheckinResult.Read(await IsSignedAsync(session,role,game,active));
        if (game.Biz=="hk4e_cn") return session.Current is { } selected
            ? await Run(selected) : CheckinResult.Unbound("未绑定国服原神角色");
        var data=allRoles!=null ? await allRoles(session)
            : await GameRequest(session,BoundRolesUrl+"?game_biz="+game.Biz,active);
        if (data.Get("list") is not {ValueKind:JsonValueKind.Array} list)
            throw new InvalidDataException("绑定角色数据不完整");
        var roles=list.EnumerateArray()
            .Where(r=>r.Text("game_biz")==game.Biz || (allRoles==null && r.Text("game_biz").Length==0))
            .Select(r=>new Role(r.Get("game_uid").ToString(),r.Text("region"),r.Text("nickname")))
            .Where(r=>!string.IsNullOrWhiteSpace(r.Uid) && !string.IsNullOrWhiteSpace(r.Region))
            .DistinctBy(r=>(r.Uid,r.Region));
        var messages=new List<string>();
        var statuses=new List<string>();
        bool completed=true;
        foreach (var role in roles)
        {
            var result=await Run(role);
            completed&=result.Completed;
            messages.Add($"{role.Nickname} · {result.Message}");
            statuses.Add($"{role.Nickname} · {result.Status}");
        }
        return messages.Count==0 ? CheckinResult.Unbound("未绑定角色")
            : new(string.Join("，",messages),string.Join("，",statuses),Completed:completed);
    }

    private async Task<bool> IsSignedAsync(Session session,Role role,SignGame game,Func<bool>? active,bool renew=true)
    {
        var status = await GameRequest(session,StatusUrl(game,role),active,game,renew:renew);
        if (status.TryGetProperty("first_bind",out var first) && first.ValueKind == JsonValueKind.True)
            throw new InvalidOperationException("请在米游社完成首次签到");
        if (!status.TryGetProperty("is_sign",out var state) || state.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new InvalidDataException(renew ? "签到状态未知，未提交" : "无法确认签到，请在米游社查看");
        return state.GetBoolean();
    }

    private async Task<string> CheckRole(Session session,Role role,SignGame game,Func<bool>? active)
    {
        if (await IsSignedAsync(session,role,game,active)) return "今日已签到";
        var body = JsonSerializer.Serialize(new { act_id = game.Activity, region = role.Region, uid = role.Uid });
        JsonElement result;
        try { result=await GameRequest(session,game.Endpoint+"/sign",active,game,body); }
        catch (RateLimitedException)
        {
            if (await IsSignedAsync(session,role,game,active,renew:false)) return "今日已签到";
            throw;
        }
        if (result.ValueKind == JsonValueKind.Object && ((result.TryGetProperty("risk_code",out var risk) && risk.ToString() != "0") ||
            (result.TryGetProperty("success",out var success) && success.ToString() != "0")))
            throw new InvalidOperationException("请在米游社完成验证");
        if (!await IsSignedAsync(session,role,game,active,renew:false))
            throw new InvalidOperationException("无法确认签到，请在米游社查看");
        return result.ValueKind == JsonValueKind.Undefined ? "今日已签到" : "签到成功";
    }

    private static string StatusUrl(SignGame game,Role role,string action="info") =>
        $"{game.Endpoint}/{action}?lang=zh-cn&act_id={game.Activity}&region={Uri.EscapeDataString(role.Region)}&uid={Uri.EscapeDataString(role.Uid)}";

    internal async Task<bool> MakeUpAsync(Session user,Func<int,int,Task<bool>> confirm)
    {
        var game=Games[0];
        var role=user.Current ?? throw new InvalidOperationException("未绑定国服原神角色");
        var info=await Request(user,StatusUrl(game,role,"resign_info"),game:game);
        int Number(string key) => info.Get(key) is { ValueKind:JsonValueKind.Number } field &&
            field.TryGetInt32(out var n) && n>=0 ? n : throw new InvalidDataException("补签次数或费用不明，未提交");
        int remaining=Number("resign_limit_monthly")-Number("resign_cnt_monthly");
        if (remaining<=0) throw new InvalidOperationException("本月补签次数已用完");
        if (!await confirm(remaining,Number("coin_cost"))) return false;
        var body=JsonSerializer.Serialize(new {act_id=game.Activity,region=role.Region,uid=role.Uid});
        await Request(user,game.Endpoint+"/resign",body,game);
        return true;
    }

    internal sealed record Calendar(int Month, int Days, bool Signed, Reward[] Rewards);
    internal sealed record Reward(string Name, int Count, string? Icon);

    internal async Task<Calendar> RewardsAsync(Session user)
    {
        var game = Games[0];
        var role = user.Current ?? throw new InvalidOperationException("未绑定国服原神角色");
        var status = await Request(user,StatusUrl(game,role),game:game);
        var rewards = await Request(user,$"{game.Endpoint}/home?lang=zh-cn&act_id={game.Activity}",game:game);
        if (!status.TryGetProperty("is_sign",out var signed) || signed.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            !status.TryGetProperty("total_sign_day",out var days) || !rewards.TryGetProperty("awards",out var awards) ||
            awards.ValueKind != JsonValueKind.Array || awards.GetArrayLength() is 0 or > 31)
            throw new InvalidDataException("签到日历数据不完整");
        return new(rewards.GetProperty("month").GetInt32(),days.GetInt32(),signed.GetBoolean(),
            awards.EnumerateArray().Select(x=>new Reward(x.GetProperty("name").GetString() ?? "",
                x.GetProperty("cnt").GetInt32(),x.TryGetProperty("icon",out var icon) ? icon.GetString() : null)).ToArray());
    }
}
