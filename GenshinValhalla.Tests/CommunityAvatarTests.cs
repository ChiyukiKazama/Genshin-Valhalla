using System.Text.Json;
using GenshinValhalla.Helpers;
using GenshinValhalla.Services;
using GenshinValhalla.Services.Miyoushe;
using Xunit;

namespace GenshinValhalla.Tests;

[Collection("Sandbox")]
public class CommunityAvatarTests
{
    private static readonly Session User=new("account_id=42; cookie_token=test","device",[],0);
    private static HttpContent Info(string photo, string frame="", int uid=42) => new StringContent(
        JsonSerializer.Serialize(new {retcode=0,data=new {user_info=new {uid,avatar_url=photo,pendant=frame}}}));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProfileUsesWebSessionButImagesAreAnonymous(bool withFrame)
    {
        int count=0;
        using var http=new HttpClient(new FakeHttp(req=>
        {
            Assert.Equal(HttpMethod.Get,req.Method);
            Assert.Equal("https",req.RequestUri!.Scheme);
            if (++count==1)
            {
                Assert.Equal("https://bbs-api.miyoushe.com/user/wapi/getUserFullInfo",req.RequestUri.AbsoluteUri);
                Assert.Equal(User.Cookie,Assert.Single(req.Headers.GetValues("Cookie")));
                Assert.Matches(@"^\d+,1\d{5},[a-f0-9]{32}$",Assert.Single(req.Headers.GetValues("DS")));
                Assert.Equal("5",Assert.Single(req.Headers.GetValues("x-rpc-client_type")));
                return Info("//upload-bbs.miyoushe.com/image.png","https://bbs-static.mihoyo.com/frame.png");
            }
            Assert.False(req.Headers.Contains("Cookie"));
            Assert.False(req.Headers.Contains("DS"));
            Assert.False(req.Headers.Contains("x-rpc-device_id"));
            Assert.Equal(count==2 ? "/image.png" : "/frame.png",req.RequestUri.AbsolutePath);
            return new ByteArrayContent([(byte)count]);
        }));
        var image=await new CommunityClient(http).GetAvatarAsync(User,withFrame,default);
        Assert.Equal(2,Assert.Single(image.Photo));
        if (withFrame) Assert.Equal(3,Assert.Single(image.Pendant!));
        else Assert.Null(image.Pendant);
        Assert.Equal(withFrame ? 3 : 2,count);
    }

    [Theory]
    [InlineData("https://upload-bbs.miyoushe.com/avatar.png",99)]
    [InlineData("http://upload-bbs.miyoushe.com/a",42)]
    [InlineData("https://evil.example.miyoushe.com.invalid/a",42)]
    [InlineData("https://x@miyoushe.com/a",42)]
    [InlineData("https://notmihoyo.com/a",42)]
    [InlineData("file:///a",42)]
    public async Task InvalidImagesRejectedBeforeDownload(string url,int account)
    {
        int count=0;
        using var http=new HttpClient(new FakeHttp(_=>{count++; return Info(url,uid:account);}));
        await Assert.ThrowsAsync<InvalidDataException>(()=>new CommunityClient(http).GetAvatarAsync(User,true,default));
        Assert.Equal(1,count);
    }

    [Fact]
    public async Task FrameFailureDoesNotLoseTheAvatarAndOversizePhotoIsRejected()
    {
        bool oversize=false;
        using var http=new HttpClient(new FakeHttp(req=>req.RequestUri!.AbsolutePath switch
        {
            "/a" => new ByteArrayContent(oversize ? new byte[4*1024*1024+1] : [1,2]),
            "/b" => throw new HttpRequestException(),
            _ => Info("https://upload-bbs.miyoushe.com/a","https://bbs-static.miyoushe.com/b")
        }));
        var client=new CommunityClient(http);
        var result=await client.GetAvatarAsync(User,true,default);
        Assert.Equal(new byte[]{1,2},result.Photo);
        Assert.Null(result.Pendant);
        oversize=true;
        await Assert.ThrowsAsync<InvalidDataException>(()=>client.GetAvatarAsync(User,false,default));
    }

    [Fact]
    public async Task ExpiredCredentialsUseExistingRenewalSignal()
    {
        using var http=new HttpClient(new FakeHttp(_=>new StringContent("""{"retcode":-100}""")));
        await Assert.ThrowsAsync<SessionExpiredException>(()=>new CommunityClient(http).GetAvatarAsync(User,true,default));
    }

    [Fact]
    public void ProtectedCacheFollowsAccountAndLocalDataLocation()
    {
        string previous=AppPaths.Root;
        var root=Directory.CreateTempSubdirectory("GV-portrait-");
        try
        {
            AppPaths.Root=root.CreateSubdirectory("source").FullName;
            var destination=root.CreateSubdirectory("target");
            var other=User with {Cookie="account_id_v2=43"};
            new CommunityAvatar([11,22,33],[44]).Save(User);
            Assert.Null(CommunityAvatar.Load(other));
            new CommunityAvatar([55],null).Save(other);
            var again=User with {DeviceId="other-device",Cookie="account_id_v2=42"};
            Assert.Equal(44,Assert.Single(CommunityAvatar.Load(again)!.Pendant!));
            Assert.All(Directory.GetFiles(AppPaths.Root),path=>Assert.Throws<JsonException>(
                ()=>JsonSerializer.Deserialize<CommunityAvatar>(File.ReadAllBytes(path))));
            AppPaths.CopyProfileFiles(AppPaths.Root,destination.FullName);
            AppPaths.Root=destination.FullName;
            Assert.Equal(new byte[]{11,22,33},CommunityAvatar.Load(again)!.Photo);
            CommunityAvatar.Remove(again);
            Assert.Null(CommunityAvatar.Load(User));
            Assert.Equal(55,Assert.Single(CommunityAvatar.Load(other)!.Photo));
        }
        finally { AppPaths.Root=previous; root.Delete(true); }
    }

    [Fact]
    public void AccentAndFrameSettingsPreserveThePreviousColorWithoutAnotherPreference()
    {
        var profile=JsonSerializer.Deserialize<LocalProfile>("""{"LaunchColor":"12EF5C"}""")!;
        Assert.Equal("12EF5C",profile.AccentColor);
        Assert.False(profile.ShowAvatarPendant);
        profile.ShowAvatarPendant=true;
        profile.AccentColor="EECCA0";
        var saved=JsonSerializer.Deserialize<LocalProfile>(JsonSerializer.Serialize(profile))!;
        Assert.Equal("EECCA0",saved.AccentColor);
        Assert.True(saved.ShowAvatarPendant);
        Assert.Empty(new LocalProfile().AccentColor);
    }
}
