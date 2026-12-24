using System.Net;
using GenshinValhalla.Services;
using GenshinValhalla.ViewModels;
using Xunit;

namespace GenshinValhalla.Tests;

[Collection("Sandbox")]
public sealed class StartupVersionTests : IDisposable
{
    private readonly string previous = AppPaths.Root;
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("GV-version-");
    private string Game => Path.Combine(root.FullName,"Game");
    private const string Open = """{"retcode":0,"data":{"game_branches":[{"main":{"tag":"7.3.0"},"pre_download":{"tag":"7.4.0"}}]}}""";
    private const string Closed = """{"retcode":0,"data":{"game_branches":[{"main":{"tag":"7.3.0"},"pre_download":null}]}}""";
    private static GameServerScheme Installed => GameServerScheme.ChineseOfficialOfficial;

    public StartupVersionTests()
    {
        AppPaths.Root=Path.Combine(root.FullName,"Data");
        Directory.CreateDirectory(Game);
        File.WriteAllText(Path.Combine(Game,"YuanShen.exe"),"fixture");
        File.WriteAllText(Path.Combine(Game,"config.ini"),"[General]\ngame_version=7.3.0\nchannel=1\nsub_channel=1\n");
    }

    [Theory]
    [InlineData(0,1)]
    [InlineData(1,1)]
    [InlineData(2,2)]
    public async Task OnlyQueriesVersionsOncePerRequiredRegion(int region,int expected)
    {
        var seen=new System.Collections.Concurrent.ConcurrentBag<Uri>();
        using var http=new HttpClient(new FakeHttp(request=>
        {
            Assert.Equal(HttpMethod.Get,request.Method);
            var uri=request.RequestUri!;
            Assert.True(GameServerHttpClientProvider.IsOfficial(uri));
            Assert.EndsWith("/getGameBranches",uri.AbsolutePath);
            seen.Add(uri);
            return new StringContent(region==2 && uri.Host=="hyp-api.mihoyo.com" ? Closed : Open);
        }));
        var service=new Maintenance(new GameServerHttpClientProvider(http));
        var original=File.ReadAllBytes(Path.Combine(Game,"config.ini"));
        Assert.True(await service.CheckOnStartupAsync(Game,region,default));
        Assert.Equal(Operation.Predownload,HomePredownloadOffer.Read(Game,region).Action);
        Assert.Equal(expected,seen.Count);
        Assert.Equal(expected,seen.Select(url=>url.Host).Distinct().Count());
        Assert.Equal(original,File.ReadAllBytes(Path.Combine(Game,"config.ini")));
        Assert.Empty(Directory.GetDirectories(Game));
        Assert.All(Directory.GetFiles(AppPaths.Root),file=>Assert.StartsWith("branches-",Path.GetFileName(file)));
    }

    [Fact]
    public async Task CrossRegionFailureKeepsLocalVersionAndRefreshesAvailablePreview()
    {
        var saved=new BranchVersions(new Version(7,3,0,0),null,DateTimeOffset.UtcNow.AddDays(-1));
        saved.Save(Installed);
        using var http=new HttpClient(new FakeHttp(request=>request.RequestUri!.Host=="hyp-api.mihoyo.com"
            ? throw new HttpRequestException() : new StringContent(Open)));
        var service=new Maintenance(new GameServerHttpClientProvider(http));
        Assert.True(await service.CheckOnStartupAsync(Game,2,default));
        Assert.Equal(saved,BranchVersions.Last(Installed));
        Assert.Equal(Operation.Predownload,HomePredownloadOffer.Read(Game,2).Action);
    }

    [Fact]
    public async Task NoRequestWithoutAnIdentifiedInstallation()
    {
        using var http=new HttpClient(new FakeHttp(_=>throw new Exception("Unexpected request")));
        var service=new Maintenance(new GameServerHttpClientProvider(http));
        Assert.False(await service.CheckOnStartupAsync("",0,default));
        Assert.False(await service.CheckOnStartupAsync(root.FullName,0,default));
        File.WriteAllText(Path.Combine(Game,"config.ini"),"[General]\ngame_version=invalid");
        Assert.False(await service.CheckOnStartupAsync(Game,0,default));
        Assert.False(Directory.Exists(AppPaths.Root));
    }

    [Theory]
    [InlineData("offline")]
    [InlineData("{")]
    [InlineData("""{"retcode":1,"data":null}""")]
    [InlineData("""{"retcode":0,"data":{"game_branches":[{"main":null}]}}""")]
    public async Task FailureDoesNotRetryOrReplaceCachedVersions(string reply)
    {
        int count=0;
        using var http=new HttpClient(new FakeHttp(_=>
        {
            count++;
            if(reply=="offline") throw new HttpRequestException();
            return new StringContent(reply);
        }));
        var service=new Maintenance(new GameServerHttpClientProvider(http));
        var saved=new BranchVersions(new Version(7,3,0,0),new Version(7,4,0,0),DateTimeOffset.UtcNow.AddDays(-1));
        saved.Save(Installed);
        Assert.False(await service.CheckOnStartupAsync(Game,0,default));
        Assert.Equal(1,count);
        Assert.Equal(saved,BranchVersions.Last(Installed));
        Assert.Equal(Operation.Predownload,HomePredownloadOffer.Read(Game,0).Action);
    }

    [Fact]
    public async Task PendingCheckDoesNotLockGameOrOverwriteNewerManualResultOnCancellation()
    {
        var delayed=new DelayedResponse();
        using var http=new HttpClient(delayed);
        using var cancel=new CancellationTokenSource();
        var service=new Maintenance(new GameServerHttpClientProvider(http));
        var pending=service.CheckOnStartupAsync(Game,0,cancel.Token);
        await delayed.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        using(var lease=await GameServerOperation.EnterAsync(Game,default,requireClosed:false))
            Assert.False(pending.IsCompleted);
        cancel.Cancel();
        var newer=new BranchVersions(new Version(7,4,0,0),null,DateTimeOffset.UtcNow);
        newer.Save(Installed);
        delayed.Response.SetResult(Open);
        Assert.False(await pending.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(newer,BranchVersions.Last(Installed));
    }

    private sealed class DelayedResponse : HttpMessageHandler
    {
        internal readonly TaskCompletionSource Started=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<string> Response=new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Started.SetResult();
            return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(await Response.Task)};
        }
    }

    public void Dispose()
    {
        AppPaths.Root=previous;
        root.Delete(true);
    }
}
