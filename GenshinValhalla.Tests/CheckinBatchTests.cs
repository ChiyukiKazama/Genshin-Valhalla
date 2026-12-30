using System.Net;
using System.Net.Http.Headers;
using GenshinValhalla.Services.Miyoushe;
using Xunit;

namespace GenshinValhalla.Tests;

public sealed class CheckinBatchTests
{
    private static readonly Session User = new("ltuid=123","device",
        [new("100","cn_gf01","甲"),new("200","cn_qd01","乙")],1,new("123","mid","token"))
    {
        Games = ["hk4e_cn","hkrpg_cn","nap_cn"]
    };
    private const string Roles = """
        {"retcode":0,"data":{"list":[
            {"game_biz":"hk4e_cn","game_uid":"100","region":"cn_gf01","nickname":"甲"},
            {"game_biz":"hkrpg_cn","game_uid":"301","region":"prod_gf_cn","nickname":"丙"},
            {"game_biz":"hkrpg_cn","game_uid":"301","region":"prod_gf_cn","nickname":"重复"},
            {"game_biz":"nap_cn","game_uid":"301","region":"prod_gf_cn","nickname":"丁"},
            {"game_biz":"bh3_cn","game_uid":"999","region":"android01","nickname":"未选"}
        ]}}
        """;
    private const string Signed = """{"retcode":0,"data":{"is_sign":true,"is_signed":true}}""";
    private const string Unsigned = """{"retcode":0,"data":{"is_sign":false,"is_signed":false}}""";
    private const string Success = """{"retcode":0,"data":{"success":0}}""";
    private const string Busy = """{"retcode":-500004}""";

    [Fact]
    public void NewAccountDefaultsToGenshinAndCommunityInDisplayOrder()
    {
        using var http=new HttpClient(new Responses(_=>throw new InvalidOperationException("No requests while configuring")));
        var client=new CommunityClient(http);
        var account=new Session("test","device",User.Roles,0);
        foreach (bool submit in new[]{false,true})
        {
            var items=client.CheckinItems(account,submit,_=>true);
            Assert.Collection(items,first=>Assert.Equal("hk4e_cn",first.Game!.Biz),last=>Assert.Null(last.Game));
            var onlyCommunity=account.WithCheckinGame("hk4e_cn",false);
            Assert.Null(Assert.Single(client.CheckinItems(onlyCommunity,submit,_=>true)).Game);
            Assert.Empty(client.CheckinItems(onlyCommunity with {SignCommunity=false},submit,_=>true));
        }
    }

    [Fact]
    public void ChoosingOneGameDoesNotReactivateOtherPreviouslyPausedGames()
    {
        var paused=User with {SignGames=false,SignCommunity=false};
        Assert.Empty(paused.SelectedGames);
        var resumed=paused.WithCheckinGame("hkrpg_cn",true);
        Assert.Equal("hkrpg_cn",Assert.Single(resumed.SelectedGames));
        Assert.False(resumed.SignCommunity);
    }

    [Fact]
    public void OlderAccountsRetainTheirGameSelectionsAndNewOptionsRoundTrip()
    {
        var previous=System.Text.Json.JsonSerializer.Deserialize<Session>(
            """{"Cookie":"test","DeviceId":"device","Roles":[],"Index":0,"Games":["nap_cn"],"IncludeInBatch":true}""")!;
        Assert.True(previous.SignGames);
        Assert.True(previous.IncludeInBatch);
        Assert.Equal(-1,previous.CheckinOrder);
        var json=System.Text.Json.JsonSerializer.Serialize(previous with {SignGames=false,CheckinOrder=2});
        var loaded=System.Text.Json.JsonSerializer.Deserialize<Session>(json)!;
        Assert.False(loaded.SignGames);
        Assert.Equal(2,loaded.CheckinOrder);
        Assert.Equal("nap_cn",Assert.Single(loaded.Games));
    }

    private static HttpResponseMessage Json(string body) => new() { Content = new StringContent(body) };
    private sealed class Responses(Func<HttpRequestMessage,HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token) =>
            Task.FromResult(reply(request));
    }

    private sealed class Clock : TimeProvider
    {
        public int Milliseconds { get; private set; }
        public List<int> Waits { get; } = [];
        public Action? WhileWaiting { get; set; }
        public void Advance(int ms) => Milliseconds += ms;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Milliseconds;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddMilliseconds(Milliseconds);

        public override ITimer CreateTimer(TimerCallback callback,object? state,TimeSpan dueTime,TimeSpan period)
        {
            int ms=(int)dueTime.TotalMilliseconds;
            Waits.Add(ms);
            Advance(ms);
            WhileWaiting?.Invoke();
            callback(state);
            return new Timer(_=>{});
        }
    }

    [Theory]
    [InlineData(100,850,1600,2350)]
    [InlineData(300,1500,2400,3300)]
    public async Task SingleRoleQueryAndOnlyRemainingTimeBetweenSubmissions(int latency,int second,int third,int fourth)
    {
        var clock=new Clock();
        var posts=new List<int>();
        int bindings=0,queries=0;
        using var http=new HttpClient(new Responses(r=>
        {
            var uri=r.RequestUri!;
            int start=clock.Milliseconds;
            clock.Advance(latency);
            if (uri.AbsolutePath.EndsWith("/getUserGameRolesByCookie"))
            {
                Assert.Empty(uri.Query);
                bindings++;
                return Json(Roles);
            }
            if (r.Method==HttpMethod.Post)
            {
                posts.Add(start);
                return Json(Success);
            }
            if (uri.Host=="bbs-api.miyoushe.com") return Json(Unsigned);
            Assert.EndsWith("/info",uri.AbsolutePath);
            Assert.Contains(queries<2 ? "uid=200" : "uid=301",uri.Query);
            Assert.Equal(queries>=4 ? "act-nap-api.mihoyo.com" : "api-takumi.mihoyo.com",uri.Host);
            return Json(queries++%2==0 ? Unsigned : Signed);
        }));
        var client=new CommunityClient(http) { Clock=clock };
        var results=new List<string>();
        foreach (var item in client.CheckinItems(User,true,_=>true)) results.Add((await item.Run(User)).Status);
        Assert.Equal(1,bindings);
        Assert.Equal(6,queries);
        Assert.Equal(new[] {latency,second,third,fourth},posts);
        Assert.Equal(new[] {"今日已签到","丙 · 今日已签到","丁 · 今日已签到","今日已签到"},results);
        if (latency==300) Assert.Empty(clock.Waits);
    }

    [Fact]
    public async Task DetailsReadOnlyAndBindingsAreScopedToAccountAndRefresh()
    {
        var users=new[] {User,User with {DeviceId="second",Cookie="ltuid=456",Roles=[],Index=0},User};
        int bindings=0,queries=0;
        using var http=new HttpClient(new Responses(r=>
        {
            Assert.Equal(HttpMethod.Get,r.Method);
            if (r.RequestUri!.AbsolutePath.EndsWith("/getUserGameRolesByCookie"))
            {
                bool second=++bindings==2;
                Assert.Equal(second ? "ltuid=456" : "ltuid=123",Assert.Single(r.Headers.GetValues("Cookie")));
                return Json(second ? Roles.Replace("301","302") : Roles);
            }
            Assert.Contains(bindings==2 ? "uid=302" : "uid=301",r.RequestUri.Query);
            queries++;
            return Json(Unsigned);
        }));
        var client=new CommunityClient(http);
        foreach (var user in users)
        {
            var selected=user with {Games=["hkrpg_cn","nap_cn"],SignCommunity=false};
            foreach (var item in client.CheckinItems(selected,false,_=>true))
                Assert.Contains("今日未签到",(await item.Run(selected)).Status);
        }
        Assert.Equal(3,bindings);
        Assert.Equal(6,queries);
    }

    [Fact]
    public async Task ExpiredBindingQueryCanUseRefreshedSessionWithoutRepeatingOtherGames()
    {
        int bindings=0;
        using var http=new HttpClient(new Responses(r=>
        {
            if (r.RequestUri!.AbsolutePath.EndsWith("/getUserGameRolesByCookie"))
            {
                if (++bindings==1) return Json("""{"retcode":-100}""");
                Assert.Equal("ltuid=123; fresh=y",Assert.Single(r.Headers.GetValues("Cookie")));
                return Json(Roles);
            }
            return Json(Signed);
        }));
        var user=User with {Games=["hkrpg_cn","nap_cn"],SignCommunity=false};
        var items=new CommunityClient(http).CheckinItems(user,true,_=>true).ToArray();
        await Assert.ThrowsAsync<SessionExpiredException>(()=>items[0].Run(user));
        var renewed=user with {Cookie="ltuid=123; fresh=y"};
        foreach (var item in items) Assert.Contains("已签到",(await item.Run(renewed)).Message);
        Assert.Equal(2,bindings);
    }

    [Fact]
    public async Task FailedRoleListIsSharedOnlyForThisRunAndDoesNotBlockCommunity()
    {
        int bindings=0;
        using var http=new HttpClient(new Responses(r=>
        {
            Assert.Equal(HttpMethod.Get,r.Method);
            if (!r.RequestUri!.AbsolutePath.EndsWith("/getUserGameRolesByCookie")) return Json(Signed);
            return ++bindings==1 ? new HttpResponseMessage(HttpStatusCode.BadGateway) : Json(Roles);
        }));
        var client=new CommunityClient(http);
        var user=User with {Games=["hkrpg_cn","nap_cn"]};
        var items=client.CheckinItems(user,true,_=>true).ToArray();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>items[0].Run(user));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>items[1].Run(user));
        Assert.Equal("今日已签到",(await items[2].Run(user)).Message);
        Assert.Equal(1,bindings);
        foreach (var item in client.CheckinItems(user,true,_=>true))
            Assert.Contains("已签到",(await item.Run(user)).Message);
        Assert.Equal(2,bindings);
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public async Task ExplicitLimitsRespectRetryAfterOnRead(bool businessCode,bool absolute)
    {
        var clock=new Clock();
        int queries=0;
        using var http=new HttpClient(new Responses(r=>
        {
            Assert.Equal(HttpMethod.Get,r.Method);
            if (++queries==2) return Json(Signed);
            var limited=businessCode ? Json(Busy) : new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            limited.Headers.RetryAfter=absolute ? new(clock.GetUtcNow().AddSeconds(3)) : new(TimeSpan.FromSeconds(3));
            return limited;
        }));
        var client=new CommunityClient(http) {Clock=clock};
        Assert.Equal("今日已签到",await client.Checkin(User));
        Assert.Equal(2,queries);
        Assert.Equal(new[] {3000},clock.Waits);
    }

    [Fact]
    public async Task PersistentLimitStopsAfterTwoRetries()
    {
        int queries=0;
        var clock=new Clock();
        using var http=new HttpClient(new Responses(r=>
        {
            Assert.Equal(HttpMethod.Get,r.Method);
            queries++;
            return Json(Busy);
        }));
        var client=new CommunityClient(http) {Clock=clock};
        await Assert.ThrowsAnyAsync<InvalidOperationException>(()=>client.CommunityStatusAsync(User));
        Assert.Equal(3,queries);
        Assert.Equal(new[] {2000,4000},clock.Waits);
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public async Task ThrottledPostCanOnlyBeConfirmedByRead(bool community,bool confirmed)
    {
        var clock=new Clock();
        int posts=0,queries=0;
        using var http=new HttpClient(new Responses(r=>
        {
            if (r.Method==HttpMethod.Get) return Json(++queries==1 || !confirmed ? Unsigned : Signed);
            posts++;
            return community ? Json(Busy) : new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        }));
        var client=new CommunityClient(http) {Clock=clock};
        Task<string> Sign() => community ? client.CommunitySign(User) : client.Checkin(User);
        if (confirmed) Assert.Equal("今日已签到",await Sign());
        else await Assert.ThrowsAnyAsync<InvalidOperationException>(Sign);
        Assert.Equal(1,posts);
        Assert.Equal(2,queries);
        Assert.Equal(new[] {2000},clock.Waits);
    }

    [Theory]
    [InlineData("""{"retcode":-100}""")]
    [InlineData("""{"retcode":0,"data":{}}""")]
    public async Task UnknownConfirmationCannotTriggerLoginReplay(string response)
    {
        int posts=0;
        using var http=new HttpClient(new Responses(r=>
        {
            if (r.Method==HttpMethod.Get) return Json(posts==0 ? Unsigned : response);
            posts++;
            return Json(Busy);
        }));
        var client=new CommunityClient(http) {Clock=new Clock()};
        var error=await Record.ExceptionAsync(()=>client.Checkin(User));
        Assert.True(error is InvalidOperationException or InvalidDataException);
        Assert.DoesNotContain("未提交",error.Message);
        Assert.Equal(1,posts);
    }

    [Fact]
    public async Task PaidMakeupIsNotRetriedOrDelayedByDailyCheckinLimits()
    {
        int posts=0;
        var clock=new Clock();
        using var http=new HttpClient(new Responses(r=>
        {
            if (r.Method==HttpMethod.Get) return Json("""{"retcode":0,"data":{"resign_limit_monthly":1,"resign_cnt_monthly":0,"coin_cost":10}}""");
            posts++;
            return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        }));
        var client=new CommunityClient(http) {Clock=clock};
        var error=await Assert.ThrowsAsync<InvalidOperationException>(()=>client.MakeUpAsync(User,(_,_)=>Task.FromResult(true)));
        Assert.Contains("HTTP 429",error.Message);
        Assert.Equal(1,posts);
        Assert.Empty(clock.Waits);
    }

    [Fact]
    public async Task LongRetryAfterDoesNotBlockOtherAccountsOrCommunity()
    {
        var clock=new Clock();
        int calls=0;
        using var http=new HttpClient(new Responses(r=>
        {
            Assert.Equal(HttpMethod.Get,r.Method);
            if (++calls>1) return Json(Signed);
            var limited=new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            limited.Headers.RetryAfter=new RetryConditionHeaderValue(TimeSpan.FromMinutes(2));
            return limited;
        }));
        var client=new CommunityClient(http) {Clock=clock};
        await Assert.ThrowsAnyAsync<InvalidOperationException>(()=>client.Checkin(User));
        await Assert.ThrowsAnyAsync<InvalidOperationException>(()=>client.Checkin(User));
        Assert.Equal(1,calls);
        Assert.True(await client.CommunityStatusAsync(User));
        Assert.Equal("今日已签到",await client.Checkin(User with {DeviceId="other",Cookie="ltuid=456",Passport=null}));
        Assert.Empty(clock.Waits);
        clock.Advance(120000);
        Assert.Equal("今日已签到",await client.Checkin(User));
        Assert.Equal(4,calls);
    }

    [Fact]
    public async Task ChangedAccountDuringSubmitDelayPreventsStalePost()
    {
        bool active=true;
        var clock=new Clock {WhileWaiting=()=>active=false};
        int posts=0,queries=0;
        using var http=new HttpClient(new Responses(r=>
        {
            if (r.Method==HttpMethod.Get) return Json(++queries==2 ? Signed : Unsigned);
            posts++;
            return Json(Success);
        }));
        var client=new CommunityClient(http) {Clock=clock};
        await client.Checkin(User);
        await Assert.ThrowsAsync<OperationCanceledException>(()=>client.CommunitySign(User,()=>active));
        Assert.Equal(1,posts);
        Assert.Equal(new[] {750},clock.Waits);
    }
}
