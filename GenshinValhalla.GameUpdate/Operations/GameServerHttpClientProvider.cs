/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Net;

namespace GenshinValhalla.Services.GameServer;

public sealed class GameServerHttpClientProvider
{
    private const string BrowserUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/151.0.0.0 Safari/537.36";

    public GameServerHttpClientProvider() { }

    internal GameServerHttpClientProvider(HttpClient client) => _apiClient = _chunkClient = client;

    internal static bool IsOfficial(Uri address) =>
        address.IsAbsoluteUri && address.Scheme == Uri.UriSchemeHttps && address.IsDefaultPort &&
        string.IsNullOrEmpty(address.UserInfo) && new[] { ".mihoyo.com", ".hoyoverse.com", ".yuanshen.com",
            ".hoyocdn.com", ".mihoyocdn.com", ".genshinimpact.com" }
            .Any(suffix => address.IdnHost.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));

    private sealed class OfficialOnly(HttpMessageHandler handler) : DelegatingHandler(handler)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri is not { } uri || !IsOfficial(uri))
                throw new HttpRequestException("游戏资源地址不在官方域名范围内");
            return base.SendAsync(request, token);
        }
    }

    private HttpClient? _apiClient;
    private HttpClient? _chunkClient;

    public HttpClient ApiClient => _apiClient ??= CreateApiClientCore();

    public HttpClient ChunkClient => _chunkClient ??= CreateChunkClientCore();

    private static HttpClient CreateApiClientCore()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(30),
        };

        var client = new HttpClient(new OfficialOnly(handler))
        {
            Timeout = TimeSpan.FromMinutes(2),
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(BrowserUserAgent);
        return client;
    }

    private static HttpClient CreateChunkClientCore()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(30),
            MaxConnectionsPerServer = 8,
        };

        var client = new HttpClient(new OfficialOnly(handler))
        {
            DefaultRequestVersion = HttpVersion.Version20,
            Timeout = Timeout.InfiniteTimeSpan,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(BrowserUserAgent);
        return client;
    }
}