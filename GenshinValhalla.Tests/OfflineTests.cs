using System.Net;
using System.Text.Json;
using GenshinValhalla.Services;
using GenshinValhalla.Services.Miyoushe;
using Xunit;

namespace GenshinValhalla.Tests;

internal sealed class FakeHttp(Func<HttpRequestMessage, HttpContent> reply) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = reply(request) });
    }
}

public class OfflineTests
{
    [Fact]
    public void SidebarDefaultsToNarrowAndPersistsExpansion()
    {
        var profile = JsonSerializer.Deserialize<LocalProfile>("""{"Theme":2,"AutoNote":true,"GamePath":"Game"}""")!;
        Assert.False(profile.WideSidebar);
        Assert.False(profile.HideGameCard);
        Assert.False(profile.HideAccountCard);
        Assert.False(profile.HidePresets);
        Assert.False(profile.HideQuickActions);
        profile.WideSidebar = true;
        var saved = JsonSerializer.Deserialize<LocalProfile>(JsonSerializer.Serialize(profile))!;
        Assert.True(saved.WideSidebar);
        Assert.True(saved.AutoNote);
        Assert.False(saved.AutoCheckin);
        Assert.Equal("Game",saved.GamePath);
        Assert.Equal(2,saved.Theme);
    }

    [Theory]
    [InlineData(1180,820,1.75,3840,2060,2380,1344)]
    [InlineData(1180,820,1.5,1920,1032,1920,1032)]
    [InlineData(1450,900,1.0,1920,1040,1450,900)]
    public void WindowUsesLogicalSizeAndRespectsWorkArea(int width,int height,double scale,int w,int h,int expectedW,int expectedH)
        =>Assert.Equal((expectedW,expectedH),LocalProfile.WindowSize(width,height,scale,w,h));

    [Fact]
    public void CommunityStartupAndMcpAreOffByDefault()
    {
        var profile = new LocalProfile();
        Assert.False(profile.AutoCheckin);
        Assert.False(profile.AutoNote);
        Assert.False(profile.LocalMcp);
        Assert.Empty(profile.Arguments());
        Assert.Equal("预下载完成，等待正式更新。","GameUpdate_PredownloadDone".GetLocalized());
    }

    [Theory]
    [InlineData(false,true,true,0,0)]
    [InlineData(true,false,false,0,0)]
    [InlineData(true,true,false,1,0)]
    [InlineData(true,false,true,0,1)]
    [InlineData(true,true,true,1,1)]
    public async Task CommunityStartupIsOptInAndOnce(bool signedIn,bool check,bool note,int signs,int notes)
    {
        var runner = new StartupTasks();
        var settings = new LocalProfile { AutoCheckin=check,AutoNote=note };
        int signCount=0,noteCount=0;
        await Task.WhenAll(Enumerable.Range(0,5).Select(_ => runner.RunAsync(settings,signedIn,
            () => Task.FromResult(Interlocked.Increment(ref signCount)),
            () => Task.FromResult(Interlocked.Increment(ref noteCount)))));
        Assert.Equal(signs,signCount);
        Assert.Equal(notes,noteCount);
    }

    [Theory]
    [InlineData("7.4.0","7.3.0",true)]
    [InlineData("7.4.0","7.4.0.0",false)]
    [InlineData("7.3.9","7.4",false)]
    public void RefuseDowngrade(string target,string current,bool expected) =>
        Assert.Equal(expected,GameUpdateService.IsUpgrade(target,current));

    [Theory]
    [InlineData("https://hyp-api.mihoyo.com/hyp",true)]
    [InlineData("https://sg-downloader-api.hoyoverse.com/api",true)]
    [InlineData("http://hyp-api.mihoyo.com/",false)]
    [InlineData("https://mh.mihoyo.com.invalid/",false)]
    [InlineData("https://notmihoyo.com/",false)]
    [InlineData("https://127.0.0.1/",false)]
    public void OfficialDestinationsOnly(string url,bool expected) =>
        Assert.Equal(expected,GameServerHttpClientProvider.IsOfficial(new Uri(url)));

    [Fact]
    public void PreviewKeepsBili()
    {
        var bili=GameServerScheme.BilibiliDefault;
        Assert.Same(bili,Maintenance.Preview(bili,0));
        Assert.Same(bili,Maintenance.Preview(bili,1));
        Assert.True(Maintenance.Preview(bili,2).IsOversea);
    }

    [Fact]
    public void NavigationOrderFollowsMenuDefaultsAndKeepsNewPages()
    {
        var profile=new LocalProfile();
        string[] defaults=["首页","注入设置","工具","游戏"];
        Assert.Equal(defaults,profile.OrderNavigation(defaults));
        profile.NavigationOrder=["工具","过期入口","工具","首页"];
        profile.HiddenNavigation=["工具"];
        var saved=JsonSerializer.Deserialize<LocalProfile>(JsonSerializer.Serialize(profile))!;
        Assert.Equal(new[]{"工具","首页","注入设置","游戏"},saved.OrderNavigation(defaults));
        saved.NavigationOrder.Clear();
        Assert.Equal(defaults,saved.OrderNavigation(defaults));
        Assert.Equal("工具",Assert.Single(saved.HiddenNavigation));
    }

    [Theory]
    [InlineData("1920x1080",1920,1080)]
    [InlineData("2560 × 1440",2560,1440)]
    [InlineData("3840X2160",3840,2160)]
    public void ResolutionEditorMatchesLaunchArguments(string size,int width,int height)
    {
        Assert.Equal((width,height),LocalProfile.Resolution(size));
        Assert.Equal($"-screen-width {width} -screen-height {height}",new LocalProfile { Size=size }.Arguments());
    }

    [Theory]
    [InlineData("1920x")]
    [InlineData("0x1440")]
    [InlineData("3840x-1")]
    [InlineData("1x2x3")]
    public void InvalidDimensionsCannotReachGame(string size)
    {
        Assert.Null(LocalProfile.Resolution(size));
        Assert.Throws<FormatException>(()=>new LocalProfile {Size=size}.Arguments());
    }

    [Fact]
    public void LaunchParametersAreIndependentOfPlugins()
    {
        var profile = new LocalProfile { Monitor=2,WindowMode=3,Size="2560×1440",ExtraArguments="-logFile test.log" };
        Assert.Equal("-screen-fullscreen 0 -popupwindow -monitor 2 -screen-width 2560 -screen-height 1440 -logFile test.log",profile.Arguments());
        profile.Size="broken";
        Assert.Throws<FormatException>(() => profile.Arguments());
    }

    [Fact]
    public void RecordsAreLocalAndDeduplicated()
    {
        using var doc=JsonDocument.Parse("""{"hk4e":[{"uid":"1234","list":[{"id":"1","rank_type":"5","gacha_type":"301"},{"id":"1"}]}]}""");
        var data=WishHistory.Parse(doc.RootElement);
        Assert.Single(data);
        Assert.Contains("五星 1",WishHistory.Summary(data));
    }

    [Theory]
    [InlineData("true",0,1)]
    [InlineData("false",1,2)]
    [InlineData("null",0,1)]
    public async Task SignOnlyWhenExplicitlyUnsigned(string initial,int posts,int gets)
    {
        int postCount=0, getCount=0;
        var session=new Session("test=fixture","test",[new("123","cn_gf01","模拟角色")],0);
        using var http = new HttpClient(new FakeHttp(req =>
        {
            Assert.Equal("api-takumi.mihoyo.com",req.RequestUri!.Host);
            if (req.Method==HttpMethod.Post)
            {
                ++postCount;
                return new StringContent("""{"retcode":0,"data":{"risk_code":0}}""");
            }
            return new StringContent("{\"retcode\":0,\"data\":{\"is_sign\":"+(++getCount==1?initial:"true")+"}}");
        }));
        var client = new CommunityClient(http);
        if (initial=="null") await Assert.ThrowsAsync<InvalidDataException>(() => client.Checkin(session));
        else Assert.Contains("签到",await client.Checkin(session));
        Assert.Equal(posts,postCount);
        Assert.Equal(gets,getCount);
    }

    [Fact]
    public async Task FailedConfirmationIsNeverSuccess()
    {
        using var http = new HttpClient(new FakeHttp(_ => new StringContent("""{"retcode":0,"data":{"is_sign":false}}""")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new CommunityClient(http).Checkin(
            new Session("test=fixture","test",[new("123","cn_gf01","模拟角色")],0)));
    }
}
