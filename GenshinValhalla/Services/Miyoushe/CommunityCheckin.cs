// Adapted from CommunityCheckinService (MIT).
using System.Text;
using System.Text.Json;

namespace GenshinValhalla.Services.Miyoushe;

internal sealed partial class CommunityClient
{
    private const string Bbs = "https://bbs-api.miyoushe.com";
    internal Func<JsonElement,string?,Task<JsonElement?>>? Verify { get; init; }

    private static void SetDevice(HttpRequestMessage request, Session session)
    {
        request.Headers.Add("x-rpc-device_id",session.DeviceId);
        request.Headers.Add("x-rpc-device_name","Windows");
        request.Headers.Add("x-rpc-device_model","PC");
        request.Headers.Add("x-rpc-sys_version",Environment.OSVersion.Version.ToString());
    }

    private static Dictionary<string,string> Cookies(Session session)
    {
        var values = new Dictionary<string,string>(StringComparer.Ordinal);
        foreach (var pair in session.Cookie.Split(';',StringSplitOptions.TrimEntries))
        {
            int i = pair.IndexOf('=');
            if (i > 0 && i < pair.Length-1) values.TryAdd(pair[..i],pair[(i+1)..]);
        }
        return values;
    }

    internal static bool HasAppSession(Session session) =>
        session.Passport is { Account.Length: >0, Token.Length: >0, Mid.Length: >0 } p &&
        p.Account == session.WebIdentity;

    internal Task<bool> CommunityStatusAsync(Session session,Func<bool>? active=null) =>
        CheckinRequest(session,Bbs,()=>ReadCommunityStatusAsync(session),active);

    private async Task<bool> ReadCommunityStatusAsync(Session session)
    {
        // 讨论区网页接口使用短字段名，战绩页则保留完整的 v2 字段及其 MID。
        var cookies = Cookies(session);
        var pairs = new List<string>();
        foreach (var key in new[] { "ltuid","ltoken","account_id","cookie_token" })
        {
            var value = cookies.GetValueOrDefault(key+"_v2") ?? cookies.GetValueOrDefault(key);
            if (value != null) pairs.Add($"{key}={value}");
        }
        if (pairs.Count == 0) throw new SessionExpiredException();
        using var request = new HttpRequestMessage(HttpMethod.Get,Bbs+"/apihub/api/querySignInStatus?gids=2");
        request.Headers.Add("Cookie",string.Join("; ",pairs));
        request.Headers.Referrer = new Uri("https://www.miyoushe.com/ys/home/26");
        request.Headers.Add("Origin","https://www.miyoushe.com");
        request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) miHoYoBBS/2.95.1");
        request.Headers.Add("x-rpc-client_type","4");
        var result = (await SendAsync(request,"查询社区签到状态",checkin:true)).RequireData();
        if (!result.TryGetProperty("is_signed",out var signed) || signed.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new InvalidDataException("社区签到状态未知，未提交");
        return signed.GetBoolean();
    }

    private async Task<Reply> CommunityRequest(Session session, string path, string? body = null,
        string? header = null, string? answer = null)
    {
        using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post,Bbs+path);
        if (body != null) request.Content = new StringContent(body,Encoding.UTF8,"application/json");
        var headers = request.Headers;
        headers.Referrer = new Uri("https://app.mihoyo.com");
        headers.UserAgent.ParseAdd("okhttp/4.9.3");
        headers.Add("Cookie",PassportCookie(session.Passport!));
        headers.Add("DS",AppDs(MobileSalt,body ?? "",true,request.RequestUri!.Query.TrimStart('?')));
        headers.Add("x-rpc-client_type","2");
        headers.Add("x-rpc-app_version","2.99.1");
        headers.Add("x-rpc-channel","miyousheluodi");
        SetDevice(request,session);
        headers.Add("x-rpc-h265_supported","1");
        headers.Add("x-rpc-verify_key","bll8iq97cem8");
        bool sign = path == SignPath;
        if (sign) headers.Add("x-rpc-csm_source","discussion");
        if (header != null) headers.Add(header,answer);
        return await SendAsync(request,sign ? "提交社区签到" : "社区验证",checkin:sign);
    }

    private const string SignPath = "/apihub/app/api/signIn";
    private const string SignBody = """{"gids":2}""";

    public async Task<string> CommunitySign(Session session,Func<bool>? active=null)
    {
        const string done = "今日已签到";
        if (await CommunityStatusAsync(session,active)) return done;
        if (active?.Invoke()==false) throw new OperationCanceledException();
        if (!HasAppSession(session)) throw new InvalidOperationException("社区签到需要米游社 App 扫码登录");
        Task<Reply> Submit(string? header=null,string? answer=null) =>
            CheckinRequest(session,Bbs,()=>CommunityRequest(session,SignPath,SignBody,header,answer),active,submit:true);
        Reply response;
        try
        {
            response = await Submit();
            if (response.Code is 1028 or 1034)
            {
                var (header,answer) = await AskForVerification(response,
                    body => CommunityRequest(session,body == null ? "/misc/api/createVerification?is_high=true" :
                        "/misc/api/verifyVerification",body));
                response = await Submit(header,answer);
            }
        }
        catch (Exception e) when (e is InvalidOperationException or InvalidDataException)
        {
            // 提交的响应可能丢失，只回查，不能因刷新登录而重新提交。
            if (await ConfirmCommunityAsync(session,active)) return done;
            throw;
        }
        if (response.Code == 0) return "签到成功";
        if (response.Code == 1008) return done;
        if (response.Code is -100 or 10001)
        {
            if (await ConfirmCommunityAsync(session,active)) return done;
            throw new InvalidOperationException("社区登录已失效，请用米游社 App 重新扫码登录");
        }
        throw new InvalidOperationException(response.Code is 1028 or 1034
            ? "社区验证未通过，请在米游社 App 中完成签到" : $"提交社区签到失败（{response.Code}）");
    }

    private async Task<bool> ConfirmCommunityAsync(Session session,Func<bool>? active)
    {
        try { return await CommunityStatusAsync(session,active); }
        catch (Exception e) when (e is InvalidOperationException or InvalidDataException or SessionExpiredException)
        { return false; }
    }

    private async Task<(string Header,string Answer)> AskForVerification(Reply response,Func<string?,Task<Reply>> request)
    {
        if (Verify == null) throw new InvalidOperationException($"请在米游社 App 完成验证（{response.Code}）");
        string? id = null;
        JsonElement parameters;
        if (!string.IsNullOrWhiteSpace(response.Aigis))
        {
            var challenge = MiyousheAigisChallenge.Parse(response.Aigis)
                ?? throw new InvalidOperationException("未能获取米游社验证信息");
            (id,parameters) = challenge;
        }
        else parameters = (await request(null)).RequireData(false);
        if (parameters.Text("gt").Length == 0) throw new InvalidOperationException("未能获取米游社验证信息");
        var result = await Verify(parameters,id) ?? throw new InvalidOperationException("已取消米游社验证");
        if (id != null)
            return ("x-rpc-aigis",new MiyousheAigisChallenge(id,parameters).CreateProof(result));
        string proof = (await request(result.GetRawText())).RequireData(false).Text("challenge");
        if (proof.Length == 0) throw new InvalidOperationException("米游社验证未通过");
        return ("x-rpc-challenge",proof);
    }
}

internal static class VerificationFields
{
    internal static JsonElement Get(this JsonElement element,string key) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key,out var value) ? value : default;
    internal static string Text(this JsonElement element,string key) =>
        element.Get(key) is { ValueKind: JsonValueKind.String } value ? value.GetString()! : "";
}
