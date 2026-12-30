// Ported from LoginQrWindow.AppQrLogin, PassportTokenExchange and CommunityCheckinService (MIT).
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GenshinValhalla.Services.Miyoushe;

internal sealed record PassportSession(string Account, string Mid, string Token);
internal enum QrLoginStage { Waiting, Scanned, Confirmed }
internal sealed record LoginQr(string Url, string Ticket, string DeviceId);

internal sealed partial class CommunityClient
{
    private const string Passport = "https://passport-api.mihoyo.com/account/";
    private readonly string lifecycle = Convert.ToHexString(RandomNumberGenerator.GetBytes(5)).ToLowerInvariant();

    private const string MobileSalt = "t0qEgfub6cvueAPgR5m9aQWWVciEer7v";
    private static string PassportCookie(PassportSession passport) =>
        $"stuid={passport.Account};stoken={passport.Token};mid={passport.Mid}";

    internal static string AppDs(string salt, string body, bool numeric, string query = "")
    {
        long t = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var r = numeric ? Random.Shared.Next(100001,200000).ToString() : RandomNumberGenerator.GetString("abcdefghijklmnopqrstuvwxyz0123456789",6);
        var message = Encoding.UTF8.GetBytes($"salt={salt}&t={t}&r={r}&b={body}&q={query}");
        return $"{t},{r},"+Convert.ToHexString(MD5.HashData(message)).ToLowerInvariant();
    }

    private async Task<JsonElement> PassportAsync(string endpoint, string device, object payload, CancellationToken token)
    {
        bool exchange = endpoint == "ma-cn-session/app/exchange";
        string body = JsonSerializer.Serialize(payload);
        using var req = new HttpRequestMessage(HttpMethod.Post, Passport + endpoint);
        req.Content = new StringContent(body, Encoding.UTF8, "application/json");
        var headers = req.Headers;
        string version = exchange ? "2.106.2" : "2.90.1";
        string sdkVersion = exchange ? "2.44.0" : "2.90.1";
        headers.Add("User-Agent","Mozilla/5.0 miHoYoBBS/"+version);
        headers.Add("x-rpc-client_type",exchange ? "2" : "3");
        headers.Add("x-rpc-app_version",version);
        headers.Add("x-rpc-account_version",sdkVersion);
        headers.Add("x-rpc-sdk_version",sdkVersion);
        headers.Add("x-rpc-device_id",device);
        headers.Add("x-rpc-device_name","Windows");
        headers.Add("x-rpc-device_model","PC");
        headers.Add("x-rpc-sys_version",Environment.OSVersion.Version.ToString());
        headers.Add("x-rpc-game_biz","bbs_cn");
        headers.Add("x-rpc-app_id","bll8iq97cem8");
        if (exchange) headers.Add("x-rpc-lifecycle_id",lifecycle);
        headers.Add("DS",AppDs(exchange ? "JwYDpKvLj6MrMqqYU6jTKF17KNO2PXoS" : "dDIQHbKOdaPaLuvQKVzUzqdeCaxjtaPV",body,exchange));
        var reply=await SendAsync(req,"米游社登录",token);
        if (endpoint=="ma-cn-passport/app/queryQRLoginStatus" && reply.Code is -3501 or -106)
            throw new InvalidOperationException("二维码已失效，请刷新二维码。");
        return reply.RequireData();
    }

    public async Task<LoginQr> CreateQrAsync(CancellationToken token)
    {
        var device = Guid.NewGuid().ToString("D");
        var data = await PassportAsync("ma-cn-passport/app/createQRLogin",device,new {},token);
        var url = data.GetProperty("url").GetString();
        var ticket = data.GetProperty("ticket").GetString();
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(ticket)) throw new InvalidDataException("二维码无效");
        return new(url,ticket,device);
    }

    public async Task<Session?> FinishQrAsync(LoginQr qr, CancellationToken token, Action<QrLoginStage>? progress=null)
    {
        var data = await PassportAsync("ma-cn-passport/app/queryQRLoginStatus",qr.DeviceId,new { ticket=qr.Ticket },token);
        switch (data.Text("status").ToLowerInvariant())
        {
            case "expired": case "invalid": throw new InvalidOperationException("二维码已失效，请刷新二维码。");
            case "cancelled": case "canceled": throw new InvalidOperationException("已在手机上取消登录。");
            case "confirmed": progress?.Invoke(QrLoginStage.Confirmed); break;
            case "scanned": progress?.Invoke(QrLoginStage.Scanned); return null;
            default: progress?.Invoke(QrLoginStage.Waiting); return null;
        }
        var info = data.GetProperty("user_info");
        var item = data.GetProperty("tokens").EnumerateArray().FirstOrDefault(t =>
            (t.TryGetProperty("name",out var name) && name.GetString() is "stoken" or "stoken_v2") ||
            (t.TryGetProperty("token_type",out var type) && type.ToString()=="1"));
        if (item.ValueKind == JsonValueKind.Undefined) throw new InvalidDataException("需要重新扫码登录");
        var passport = new PassportSession(info.GetProperty("aid").ToString(),info.GetProperty("mid").ToString(),item.GetProperty("token").ToString());
        if (string.IsNullOrWhiteSpace(passport.Account) || string.IsNullOrWhiteSpace(passport.Mid) || string.IsNullOrWhiteSpace(passport.Token))
            throw new InvalidDataException("扫码未返回完整的账号信息");
        var cookie = await WebSessionAsync(passport,qr.DeviceId,token);
        var session = await Login(cookie,token);
        token.ThrowIfCancellationRequested();
        return session with { Passport=passport, DeviceId=qr.DeviceId };
    }

    public async Task<string> WebSessionAsync(PassportSession passport,string device,CancellationToken token)
    {
        async Task<string> Exchange(int type)
        {
            var data = await PassportAsync("ma-cn-session/app/exchange",device,new {
                dst_token_type=type,src_token=new { token=passport.Token,token_type=1 },mid=passport.Mid },token);
            if (data.TryGetProperty("user_info",out var account) && account.ValueKind==JsonValueKind.Object &&
                ((account.TryGetProperty("aid",out var aid) && aid.ToString()!=passport.Account) ||
                 (account.TryGetProperty("mid",out var mid) && mid.ToString()!=passport.Mid)))
                throw new InvalidDataException("账号不一致，请重新登录");
            var item=data.GetProperty("token");
            var value=item.GetProperty("token").ToString();
            if (item.GetProperty("token_type").GetInt32()!=type || !value.StartsWith("v2_",StringComparison.Ordinal))
                throw new InvalidDataException("登录状态无效，请重新扫码");
            return value;
        }
        var cookie=await Exchange(4);
        var ltoken=await Exchange(2);
        return $"cookie_token_v2={cookie}; account_id_v2={passport.Account}; account_mid_v2={passport.Mid}; ltoken_v2={ltoken}; ltuid_v2={passport.Account}; ltmid_v2={passport.Mid}";
    }
}
