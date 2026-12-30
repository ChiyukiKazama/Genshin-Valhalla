using System.Text.Json;
using GenshinValhalla.Services.Miyoushe;
using Xunit;

namespace GenshinValhalla.Tests;

public sealed class CommunityTests
{
    private readonly Session session = new("ltuid_v2=123; ltoken_v2=mock","device",[new("100","cn_gf01","测试")],0,new("123","mid","mock"));

    // Let focused response tests exercise the real preflight without counting it as the main API.
    private sealed class NoteHttp(Func<HttpRequestMessage,HttpContent> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage
            {
                Content = request.RequestUri!.AbsolutePath.EndsWith("/api/index")
                    ? new StringContent("""{"retcode":0,"data":{}}""") : reply(request)
            });
    }

    [Theory]
    [InlineData("false",1,1)]
    [InlineData("true",0,1)]
    [InlineData("null",0,1)]
    public async Task CheckCommunityStatusBeforePosting(string state,int posts,int queries)
    {
        int got=0,sent=0;
        using var http = new HttpClient(new FakeHttp(request =>
        {
            Assert.Equal("bbs-api.miyoushe.com",request.RequestUri!.Host);
            if (request.Method == HttpMethod.Post)
            {
                sent++;
                return new StringContent("""{"retcode":0,"data":{}}""");
            }
            return new StringContent("{\"retcode\":0,\"data\":{\"is_signed\":"+(++got==1 ? state : "true")+"}}");
        }));
        var client = new CommunityClient(http);
        if (state=="null") await Assert.ThrowsAsync<InvalidDataException>(() => client.CommunitySign(session));
        else Assert.Equal(state=="true" ? "今日已签到" : "签到成功",await client.CommunitySign(session));
        Assert.Equal(posts,sent);
        Assert.Equal(queries,got);
    }

    [Fact]
    public async Task ViewingSignDetailsNeverSubmitsEvenForUnsignedRoles()
    {
        using var http=new HttpClient(new FakeHttp(request=>
        {
            Assert.Equal(HttpMethod.Get,request.Method);
            var uri=request.RequestUri!;
            if (uri.Host=="bbs-api.miyoushe.com")
                return new StringContent("""{"retcode":0,"data":{"is_signed":false}}""");
            if (uri.Query.Contains("game_biz=nap_cn"))
                return new StringContent("""{"retcode":0,"data":{"list":[{"game_uid":"456","region":"prod_gf_cn","nickname":"甲"},{"game_uid":"789","region":"prod_gf_cn","nickname":"乙"}]}}""");
            Assert.EndsWith("/info",uri.AbsolutePath);
            return new StringContent(uri.Query.Contains("uid=456")
                ? """{"retcode":0,"data":{"is_sign":true}}"""
                : """{"retcode":0,"data":{"is_sign":false}}""");
        }));
        var client=new CommunityClient(http);
        Assert.Equal("今日未签到",await client.GameSignStatusAsync(session,"hk4e_cn"));
        Assert.Equal("甲 · 今日已签到，乙 · 今日未签到",await client.GameSignStatusAsync(session,"nap_cn"));
        Assert.False(await client.CommunityStatusAsync(session));
        Assert.Equal("未绑定国服原神角色",await client.GameSignStatusAsync(session with { Roles=[] },"hk4e_cn"));
    }

    [Fact]
    public async Task NoteIsBoundToSelectedRole()
    {
        using var http = new HttpClient(new FakeHttp(request =>
        {
            Assert.Equal("api-takumi-record.mihoyo.com",request.RequestUri!.Host);
            if (request.RequestUri.AbsolutePath.EndsWith("/api/index"))
                return new StringContent("""{"retcode":0,"data":{}}""");
            Assert.Equal("?role_id=100&server=cn_gf01",request.RequestUri.Query);
            return new StringContent("""{"retcode":0,"data":{"current_resin":126,"max_resin":200,"finished_task_num":1,"total_task_num":4,"current_home_coin":5,"max_home_coin":2400,"current_expedition_num":1,"expeditions":[{"status":"Finished"}]}}""");
        }));
        var note = (await new CommunityClient(http).DailyNote(session)).Describe(session.Current!,[]);
        Assert.Contains("126/200",note);
        Assert.Contains("派遣完成 1/1",note);
    }

    private const string Unavailable = """{"retcode":5003,"data":null,"message":""}""";
    private const string CurrentRole = """{"game_uid":"100","region":"cn_gf01","nickname":"测试"}""";
    private const string Bound = """{"retcode":0,"data":{"list":[""" + CurrentRole + "]}}";

    [Theory]
    [InlineData(5003)]
    [InlineData(1034)]
    public async Task FallbackChecksCurrentBindingAndUsesAppWidgetOnce(int code)
    {
        var calls = 0;
        using var http = new HttpClient(new NoteHttp(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            var uri = request.RequestUri!;
            var cookie = Assert.Single(request.Headers.GetValues("Cookie"));
            switch (++calls)
            {
                case 1:
                    Assert.Equal(session.Cookie+"; ltmid_v2=mid",cookie);
                    Assert.Equal("/game_record/app/genshin/api/dailyNote?role_id=100&server=cn_gf01",uri.PathAndQuery);
                    return new StringContent(Unavailable.Replace("5003",code.ToString()));
                case 2:
                    Assert.Equal(session.Cookie,cookie);
                    Assert.Equal("https://api-takumi.mihoyo.com/binding/api/getUserGameRolesByCookie?game_biz=hk4e_cn",uri.AbsoluteUri);
                    return new StringContent(Bound);
                default:
                    Assert.Equal(3,calls);
                    Assert.Equal("https://api-takumi-record.mihoyo.com/game_record/app/genshin/aapi/widget/v2?game_id=2",uri.AbsoluteUri);
                    Assert.Equal("stuid=123;stoken=mock;mid=mid",cookie);
                    Assert.Equal("2",Assert.Single(request.Headers.GetValues("x-rpc-client_type")));
                    Assert.Equal(session.DeviceId,Assert.Single(request.Headers.GetValues("x-rpc-device_id")));
                    Assert.False(request.Headers.Contains("x-rpc-tool_verison"));
                    return new StringContent("""
                        {"retcode":0,"data":{"current_resin":123,"max_resin":200,"finished_task_num":2,"total_task_num":4,
                        "current_home_coin":70,"max_home_coin":2400,"current_expedition_num":2,
                        "expeditions":[{"status":"Finished"},{"status":"Ongoing"}]}}
                        """);
            }
        }));
        var note = (await new CommunityClient(http).DailyNote(session)).Describe(session.Current!,["洞天宝钱"]);
        Assert.Equal(3,calls);
        Assert.Contains("树脂 123/200",note);
        Assert.Contains("委托 2/4",note);
        Assert.Contains("派遣完成 1/2",note);
        Assert.DoesNotContain("洞天宝钱",note);
        Assert.DoesNotContain("参量质变仪",note);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("456")]
    public async Task WebLoginAndMismatchedAppSessionNeverSendWidgetCredentials(string? account)
    {
        int calls=0;
        using var http = new HttpClient(new NoteHttp(_ => { calls++; return new StringContent(Unavailable); }));
        var user = session with { Passport=account==null ? null : new(account,"mid","mock") };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(()=>new CommunityClient(http).DailyNote(user));
        Assert.Contains(account==null ? "扫码登录" : "账号不一致",error.Message);
        Assert.Equal(account==null ? 1 : 0,calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData(CurrentRole+","+CurrentRole)]
    [InlineData("""{"game_uid":"101","region":"cn_gf01","nickname":"其他"}""")]
    [InlineData("""{"game_uid":"100","region":"cn_qd01","nickname":"其他"}""")]
    public async Task UnconfirmedRoleStopsBeforeAccountWidget(string roles)
    {
        int calls=0;
        using var http = new HttpClient(new NoteHttp(_ =>
            new StringContent(++calls==1 ? Unavailable : Bound.Replace(CurrentRole,roles))));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(()=>new CommunityClient(http).DailyNote(session));
        Assert.Contains("所属角色",error.Message);
        Assert.Equal(2,calls);
    }

    [Theory]
    [InlineData("""{"role":{"game_uid":"111","server":"cn_gf01"}}""")]
    [InlineData("""{"game_role":{"game_role_id":"100","region":"cn_qd01"}}""")]
    [InlineData("""{"uid":222}""")]
    public async Task WidgetCannotOverrideSelectedRole(string data)
    {
        int calls=0;
        using var http = new HttpClient(new NoteHttp(_ => new StringContent(++calls switch
        {
            1 => Unavailable, 2 => Bound, _ => """{"retcode":0,"data":""" + data + "}"
        })));
        var error = await Assert.ThrowsAsync<InvalidDataException>(()=>new CommunityClient(http).DailyNote(session));
        Assert.Contains("角色不符",error.Message);
        Assert.Equal(3,calls);
    }

    [Theory]
    [InlineData(-100)]
    [InlineData(10001)]
    [InlineData(-5003)]
    public async Task LoginExpiryAndNegative5003DoNotRequestWidget(int code)
    {
        int calls=0;
        using var http = new HttpClient(new NoteHttp(_ =>
        {
            calls++;
            return new StringContent(Unavailable.Replace("5003",code.ToString()));
        }));
        var client = new CommunityClient(http);
        if (code is -100 or 10001)
            await Assert.ThrowsAsync<SessionExpiredException>(()=>client.DailyNote(session));
        else
            await Assert.ThrowsAsync<InvalidOperationException>(()=>client.DailyNote(session));
        Assert.Equal(1,calls);
    }

    [Fact]
    public async Task FailedWidgetDoesNotLoopOrReturnAnEmptyNote()
    {
        int calls=0;
        using var http = new HttpClient(new NoteHttp(_ =>
            new StringContent(++calls==2 ? Bound : Unavailable)));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>new CommunityClient(http).DailyNote(session));
        Assert.Equal(3,calls);
    }

    private sealed class Responses(Func<HttpRequestMessage,HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token) =>
            Task.FromResult(respond(request));
    }

    private static HttpResponseMessage Json(string body) => new() { Content=new StringContent(body) };
    private const string Unsigned = """{"retcode":0,"data":{"is_signed":false}}""";
    private const string Signed = """{"retcode":0,"data":{"is_signed":true}}""";

    [Theory]
    [InlineData(1008,1)]
    [InlineData(-100,2)]
    [InlineData(10001,2)]
    public async Task CommunityUsesDifferentWebAndAppHeadersAndRecognizesDuplicates(int code,int expected)
    {
        int queries=0,posts=0;
        using var http=new HttpClient(new FakeHttp(r=>
        {
            var cookie=Assert.Single(r.Headers.GetValues("Cookie"));
            if (r.Method==HttpMethod.Get)
            {
                Assert.Equal("/apihub/api/querySignInStatus?gids=2",r.RequestUri!.PathAndQuery);
                Assert.Equal("ltuid=123; ltoken=mock",cookie);
                Assert.Equal("4",Assert.Single(r.Headers.GetValues("x-rpc-client_type")));
                return new StringContent(++queries==1 ? Unsigned : Signed);
            }
            Assert.Equal(1,++posts);
            Assert.Equal("/apihub/app/api/signIn",r.RequestUri!.AbsolutePath);
            Assert.Equal("app.mihoyo.com",r.Headers.Referrer?.Host);
            Assert.Equal("okhttp/4.9.3",r.Headers.UserAgent.ToString());
            Assert.Equal("stuid=123;stoken=mock;mid=mid",cookie);
            Assert.Equal("2",Assert.Single(r.Headers.GetValues("x-rpc-client_type")));
            Assert.Equal("discussion",Assert.Single(r.Headers.GetValues("x-rpc-csm_source")));
            Assert.Equal("1",Assert.Single(r.Headers.GetValues("x-rpc-h265_supported")));
            Assert.True(r.Headers.Contains("x-rpc-device_name"));
            return new StringContent("{\"retcode\":"+code+"}");
        }));
        Assert.Equal("今日已签到",await new CommunityClient(http).CommunitySign(session));
        Assert.Equal(expected,queries);
        Assert.Equal(1,posts);
    }

    [Theory]
    [InlineData(true,false,0)]
    [InlineData(false,false,1)]
    [InlineData(false,true,1)]
    public async Task HttpErrorsNeverReplayAPostOrPrintServerHtml(bool queryFails,bool confirmed,int postsExpected)
    {
        int posts=0,queries=0;
        using var http=new HttpClient(new Responses(r=>
        {
            if (r.Method==HttpMethod.Get)
            {
                queries++;
                if (!queryFails) return Json(queries>1 && confirmed ? Signed : Unsigned);
            }
            else posts++;
            return new(System.Net.HttpStatusCode.BadGateway) {Content=new StringContent("<html>proxy page</html>")};
        }));
        var client=new CommunityClient(http);
        if (confirmed) Assert.Equal("今日已签到",await client.CommunitySign(session));
        else
        {
            var e=await Assert.ThrowsAsync<InvalidOperationException>(()=>client.CommunitySign(session));
            Assert.Equal((queryFails ? "查询社区签到状态" : "提交社区签到")+"失败（HTTP 502）",e.Message);
        }
        Assert.Equal(postsExpected,posts);
        Assert.Equal(queryFails ? 1 : 2,queries);
    }

    [Fact]
    public async Task WebExpiryCanRenewBeforeAnySignSubmission()
    {
        using var http=new HttpClient(new FakeHttp(r=>
        {
            Assert.Equal(HttpMethod.Get,r.Method);
            return new StringContent("""{"retcode":-100}""");
        }));
        await Assert.ThrowsAsync<SessionExpiredException>(()=>new CommunityClient(http).CommunitySign(session));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyExplicitHumanVerificationCanResumeCommunitySign(bool cancelled)
    {
        int posts=0,prompts=0;
        using var http=new HttpClient(new Responses(r=>
        {
            if (r.Method==HttpMethod.Get) return Json(Unsigned);
            if (++posts==1)
            {
                var challenge=new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden);
                challenge.Headers.Add("x-rpc-aigis","""{"session_id":"fixture","data":{"gt":"test","use_v4":true}}""");
                return challenge;
            }
            Assert.True(r.Headers.Contains("x-rpc-aigis"));
            return Json("""{"retcode":0}""");
        }));
        var client=new CommunityClient(http) { Verify=(data,id)=>
        {
            Assert.Equal("fixture",id);
            Assert.Equal("test",data.GetProperty("gt").GetString());
            prompts++;
            return Task.FromResult<JsonElement?>(cancelled ? null : JsonSerializer.SerializeToElement(new { answer="fixture" }));
        }};
        if (cancelled) await Assert.ThrowsAsync<InvalidOperationException>(()=>client.CommunitySign(session));
        else Assert.Equal("签到成功",await client.CommunitySign(session));
        Assert.Equal(1,prompts);
        Assert.Equal(cancelled ? 1 : 2,posts);
    }

    [Fact]
    public async Task SwitchingAccountAfterStatusCheckCancelsSubmission()
    {
        using var http=new HttpClient(new FakeHttp(r=>
        {
            Assert.Equal(HttpMethod.Get,r.Method);
            return new StringContent(Unsigned);
        }));
        await Assert.ThrowsAsync<OperationCanceledException>(()=>new CommunityClient(http).CommunitySign(session,()=>false));
    }

    [Fact]
    public async Task DailyNotePreflightIsCachedPerRoleAndIncompleteResponsesDoNotInventNumbers()
    {
        int index=0,notes=0;
        using var http=new HttpClient(new FakeHttp(r=>
        {
            Assert.Equal("5",Assert.Single(r.Headers.GetValues("x-rpc-client_type")));
            Assert.Equal("ltuid_v2=123; ltoken_v2=mock; ltmid_v2=mid",Assert.Single(r.Headers.GetValues("Cookie")));
            if (r.RequestUri!.AbsolutePath.EndsWith("/index"))
            {
                index++;
                Assert.StartsWith("?avatar_list_type=1&role_id=",r.RequestUri.Query);
                return new StringContent("""{"retcode":0}""");
            }
            notes++;
            return new StringContent("""{"retcode":0,"data":{"current_resin":0,"max_resin":200,"current_expedition_num":4,"max_expedition_num":5}}""");
        }));
        var client=new CommunityClient(http);
        var saved=await client.DailyNote(session);
        var restored=JsonSerializer.SerializeToElement(saved).Deserialize<DailyNoteData>();
        Assert.Equal(saved,restored);
        Assert.Equal(new[]{"0/200","4/5"},saved.Rows([]).Select(r=>r.Value));
        Assert.Single(saved.Rows(["派遣完成"]));
        await client.DailyNote(session);
        await client.DailyNote(session with {Roles=[new("102","cn_gf01","另一个角色")]});
        Assert.Equal(2,index);
        Assert.Equal(3,notes);
        Assert.Throws<InvalidDataException>(()=>DailyNoteData.Parse(JsonSerializer.SerializeToElement(new {})));
    }

    [Fact]
    public async Task NoteVerificationUsesTheSelectedRoleAndNeverPostsASign()
    {
        int calls=0;
        using var http=new HttpClient(new NoteHttp(r=>
        {
            Assert.Equal("api-takumi-record.mihoyo.com",r.RequestUri!.Host);
            switch (++calls)
            {
                case 1: return new StringContent("""{"retcode":1034}""");
                case 2:
                    Assert.EndsWith("/createVerification",r.RequestUri.AbsolutePath);
                    return new StringContent("""{"retcode":0,"data":{"gt":"local","challenge":"test"}}""");
                case 3:
                    Assert.Equal(HttpMethod.Post,r.Method);
                    Assert.EndsWith("/verifyVerification",r.RequestUri.AbsolutePath);
                    return new StringContent("""{"retcode":0,"data":{"challenge":"fixture"}}""");
                default:
                    Assert.Equal("fixture",Assert.Single(r.Headers.GetValues("x-rpc-challenge")));
                    Assert.Equal("?role_id=100&server=cn_gf01",r.RequestUri.Query);
                    return new StringContent("""{"retcode":0,"data":{"current_resin":10}}""");
            }
        }));
        var client=new CommunityClient(http) { Verify=(_,_)=>Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new {answer="test"})) };
        Assert.Equal("10/200",(await client.DailyNote(session)).Resin);
        Assert.Equal(4,calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MakeUpRequiresCostConfirmationAndPostsOnce(bool agree)
    {
        int sent=0;
        using var http=new HttpClient(new FakeHttp(r=>
        {
            if (r.Method==HttpMethod.Get)
            {
                Assert.Equal("/event/luna/resign_info?lang=zh-cn&act_id=e202311201442471&region=cn_gf01&uid=100",r.RequestUri!.PathAndQuery);
                return new StringContent("""{"retcode":0,"data":{"resign_limit_monthly":3,"resign_cnt_monthly":1,"coin_cost":10}}""");
            }
            Assert.Equal("/event/luna/resign",r.RequestUri!.AbsolutePath);
            sent++;
            return new StringContent("""{"retcode":0}""");
        }));
        Assert.Equal(agree,await new CommunityClient(http).MakeUpAsync(session,(remaining,cost)=>
        {
            Assert.Equal(2,remaining);
            Assert.Equal(10,cost);
            return Task.FromResult(agree);
        }));
        Assert.Equal(agree ? 1 : 0,sent);
    }

    [Fact]
    public async Task NoAccountRequestBeforeQrConfirmation()
    {
        int count=0;
        using var http = new HttpClient(new FakeHttp(request =>
        {
            count++;
            Assert.Equal("passport-api.mihoyo.com",request.RequestUri!.Host);
            return new StringContent("""{"retcode":0,"data":{"status":"Scanned"}}""");
        }));
        Assert.Null(await new CommunityClient(http).FinishQrAsync(new("","mock","device"),default));
        Assert.Equal(1,count);
    }

    [Theory]
    [InlineData(-3501)]
    [InlineData(-106)]
    public async Task ExpiredQrRequestsRefreshWithoutExchanging(int retcode)
    {
        int requests=0;
        using var http=new HttpClient(new FakeHttp(_=>
        {
            requests++;
            return new StringContent($"{{\"retcode\":{retcode}}}");
        }));
        var failure=await Assert.ThrowsAsync<InvalidOperationException>(()=>
            new CommunityClient(http).FinishQrAsync(new("","mock","device"),default));
        Assert.Contains("刷新二维码",failure.Message);
        Assert.Equal(1,requests);
    }

    [Fact]
    public async Task QrProgressAndCancellationBeforeAccountLookup()
    {
        int requests=0;
        var stages=new List<QrLoginStage>();
        using var stop=new CancellationTokenSource();
        using var http=new HttpClient(new FakeHttp(_=>new StringContent(++requests switch
        {
            1=>"""{"retcode":0,"data":{"status":"Init"}}""",
            2=>"""{"retcode":0,"data":{"status":"Scanned"}}""",
            3=>"""{"retcode":0,"data":{"status":"Confirmed","user_info":{"aid":"12","mid":"m"},"tokens":[{"name":"stoken","token":"sample"}]}}""",
            _=>throw new Exception("Cancelled login still requested account information")
        })));
        var client=new CommunityClient(http);
        Task<Session?> Poll()=>client.FinishQrAsync(new("","mock","device"),stop.Token,stage=>
        {
            stages.Add(stage);
            if (stage==QrLoginStage.Confirmed) stop.Cancel();
        });
        Assert.Null(await Poll());
        Assert.Null(await Poll());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(Poll);
        Assert.Equal(new[]{QrLoginStage.Waiting,QrLoginStage.Scanned,QrLoginStage.Confirmed},stages);
        Assert.Equal(3,requests);
    }

    [Fact]
    public async Task DoNotAcceptSessionForAnotherAccount()
    {
        using var http = new HttpClient(new FakeHttp(_ => new StringContent("""{"retcode":0,"data":{"user_info":{"aid":"other","mid":"mid"},"token":{"token_type":4,"token":"v2_mock"}}}""")));
        await Assert.ThrowsAsync<InvalidDataException>(() => new CommunityClient(http).WebSessionAsync(session.Passport!,"device",default));
    }
}
