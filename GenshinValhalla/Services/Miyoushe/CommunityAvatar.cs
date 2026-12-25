using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GenshinValhalla.Services.Miyoushe;

internal sealed record CommunityAvatar(byte[] Photo, byte[]? Pendant)
{
    // One protected file per community account, independent of character and login device.
    private static string FileName(Session account) =>
        $"avatar-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(account.Identity)))}.dat";

    internal static CommunityAvatar? Load(Session account) => Storage.Read<CommunityAvatar>(FileName(account),true);
    internal void Save(Session account) => Storage.Write(FileName(account),this,true);
    internal static void Remove(Session account) => File.Delete(Storage.PathFor(FileName(account)));
}

internal sealed partial class CommunityClient
{
    internal async Task<CommunityAvatar> GetAvatarAsync(Session user, bool showPendant, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,Bbs+"/user/wapi/getUserFullInfo");
        ApplyWebHeaders(request,user,userInfo:true);
        var data = (await SendAsync(request,"同步米游社头像",token)).RequireData();
        if (!data.TryGetProperty("user_info",out var info) || info.ValueKind!=JsonValueKind.Object ||
            !info.TryGetProperty("uid",out var uid) || uid.ToString()!=user.Identity ||
            !info.TryGetProperty("avatar_url",out var url) || url.ValueKind!=JsonValueKind.String)
            throw new InvalidDataException("米游社账号信息不匹配或缺少头像");

        var photo = await FetchAvatarImage(url.GetString()!,token);
        byte[]? pendant = null;
        if (showPendant && info.TryGetProperty("pendant",out var frame) && frame.ValueKind==JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(frame.GetString()))
        {
            try { pendant = await FetchAvatarImage(frame.GetString()!,token); }
            // The optional frame must not prevent a valid profile picture from being updated.
            catch (Exception ex) when (ex is IOException or InvalidDataException or HttpRequestException or OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
            }
        }
        return new(photo,pendant);
    }

    private async Task<byte[]> FetchAvatarImage(string url, CancellationToken token)
    {
        url = url.Trim();
        if (url.StartsWith("//",StringComparison.Ordinal)) url = "https:"+url;
        if (!Uri.TryCreate(url,UriKind.Absolute,out var uri) || uri.Scheme!=Uri.UriSchemeHttps ||
            !uri.IsDefaultPort || uri.UserInfo.Length!=0 ||
            !new[]{"mihoyo.com","miyoushe.com","hoyoverse.com","hoyocdn.com","mihoyocdn.com"}
                .Any(domain=>uri.IdnHost==domain || uri.IdnHost.EndsWith("."+domain,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("无效的米游社头像地址");

        // Fresh request, no account headers or redirects. Limit even chunked/decompressed responses.
        const int limit = 4 * 1024 * 1024;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var response = await http.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength is 0 or > limit)
            throw new InvalidDataException("无法下载米游社头像");
        await using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var bytes = new MemoryStream();
        var buffer = new byte[16384];
        int count;
        while ((count = await input.ReadAsync(buffer,timeout.Token))>0)
        {
            if (bytes.Length+count>limit) throw new InvalidDataException("米游社头像过大");
            bytes.Write(buffer,0,count);
        }
        if (bytes.Length==0) throw new InvalidDataException("米游社头像为空");
        return bytes.ToArray();
    }
}
