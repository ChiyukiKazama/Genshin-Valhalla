using System.Drawing;
using System.Text.Json;
using GenshinValhalla.Services.Miyoushe;
using QRCoder;
using Xunit;

namespace GenshinValhalla.Tests;

public class MiyousheQrTests
{
    private const string Game="https://user.mihoyo.com/qr_code_in_game.html?ticket=SyntheticTicket&app_id=4&biz_key=hk4e_cn";
    private const string Passport="https://user.mihoyo.com/login-platform/mobile.html?tk=SyntheticPassport&token_types=3";
    private static readonly Session User=new("account_id_v2=42; cookie_token=web","device",[],0,new("42","testmid","testtoken"));

    private static MiyousheLoginQr Parse(string text)
    {
        Assert.True(MiyousheLoginQr.TryParse(text,out var result));
        Assert.DoesNotContain("Synthetic",result!.ToString());
        return result;
    }

    [Theory]
    [InlineData("bh3_cn",1,"Honkai3")]
    [InlineData("hk4e_cn",4,"Genshin")]
    [InlineData("hkrpg_cn",8,"StarRail")]
    [InlineData("nap_cn",12,"Zzz")]
    [InlineData("hyg_cn",13,"PetitPlanet")]
    public void GameAndAppMustMatch(string biz,int app,string target)
    {
        var input=Game.Replace("hk4e_cn",biz).Replace("app_id=4","app_id="+app);
        Assert.Equal("MiyousheQr_"+target,Parse(input).TargetKey);
        Assert.False(MiyousheLoginQr.TryParse(input.Replace("app_id="+app,"app_id=99"),out _));
    }

    [Fact]
    public void OnlyOfficialLoginTargetsAreAccepted()
    {
        Assert.Equal("MiyousheQr_Passport",Parse(Passport).TargetKey);
        foreach (var invalid in new[]{Game.Replace("https:","http:"),Game.Replace(".com/",".com.evil/"),
            Game.Replace(".com/",".com:8443/"),Game.Replace("hk4e_cn","hk4e_global"),Game+"&ticket=duplicate",
            Game+"&%74icket=duplicate",Game.Replace("SyntheticTicket","tooShort%0A"),Game+"&expire=NaN",
            Passport.Replace("user.","x@user."),Passport.Replace("mobile.html","other.html"),
            Passport.Replace("token_types=3","token_types=3%2C0"),Passport+new string('x',4100)})
            Assert.False(MiyousheLoginQr.TryParse(invalid,out _));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DecodeSyntheticTwoCodeImageAndSelectByPosition(bool inverted)
    {
        using var generator=new QRCodeGenerator();
        using var a=generator.CreateQrCode(Game,QRCodeGenerator.ECCLevel.M);
        using var b=generator.CreateQrCode(Passport,QRCodeGenerator.ECCLevel.M);
        using var pngA=new PngByteQRCode(a);
        using var pngB=new PngByteQRCode(b);
        using var first=new MemoryStream(pngA.GetGraphic(6));
        using var second=new MemoryStream(inverted ? pngB.GetGraphic(6,[255,255,255],[0,0,0]) : pngB.GetGraphic(6));
        using var left=new Bitmap(first);
        using var right=new Bitmap(second);
        using var frame=new Bitmap(left.Width+right.Width+50,Math.Max(left.Height,right.Height));
        frame.SetResolution(168,168);
        using (var graphics=Graphics.FromImage(frame))
        {
            graphics.Clear(Color.White);
            graphics.DrawImage(left,0,0,left.Width,left.Height);
            graphics.DrawImage(right,left.Width+50,0,right.Width,right.Height);
        }
        var found=ScreenQrDecoder.DecodeRegions(frame);
        Assert.Equal(2,found.Length);
        var hit=Assert.Single(found,c=>c.Contains(new(left.Width/2,left.Height/2)));
        Assert.Equal(Game,hit.Text);
        Assert.DoesNotContain("Ticket",hit.ToString());
        Assert.Same(hit,ScreenQrChoiceService.HitTest(found,new PointF(left.Width/2,left.Height/2)));
        using var overlay=new Bitmap(frame.Width,frame.Height);
        overlay.SetResolution(96,96);
        using (var g=Graphics.FromImage(overlay))
            ScreenQrChoiceService.DrawChoices(g,frame,found,Color.Magenta,hit);
        var center=overlay.GetPixel(left.Width/2,left.Height/2);
        Assert.True(center.R>center.G && center.B>center.G);
        Assert.Equal(Color.White.ToArgb(),overlay.GetPixel(left.Width+20,left.Height/2).ToArgb());
        Assert.Equal(Passport,Assert.Single(found,c=>c.Contains(new(left.Width+50+right.Width/2,right.Height/2))).Text);
        Assert.Equal(new Rectangle(-100,0,140,150),
            ScreenRegionCaptureService.SelectionRectangle(new(40,150),new(-125,-10),new(-100,0,200,300)));
    }

    [Fact]
    public async Task ContinuousScanSkipsDuplicatesExpiredAndPausedFrames()
    {
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(3));
        int reads=0,paused=0;
        List<string> notices=[],seen=[];
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>ContinuousQrScanService.ScanAsync(
            _=>Task.FromResult<string[]>(++reads switch
            {
                1=>["other"],2=>[Game,Passport],3=>[Game+"&expire=1"],
                4 or 5=>[Passport],_=>[Game.Replace("Synthetic","Next")]
            }),
            (qr,_)=>{seen.Add(qr.TargetKey); if(seen.Count==2) stop.Cancel(); return Task.CompletedTask;},
            ()=>paused++==0,()=>true,notices.Add,stop.Token,TimeSpan.Zero));
        Assert.Equal(6,reads);
        Assert.Equal(["MiyousheQr_Passport","MiyousheQr_Genshin"],seen);
        Assert.Equal(["MiyousheQr_Unsupported","MiyousheQr_Multiple","MiyousheQr_Expired"],notices);
    }

    [Fact]
    public async Task GameExchangeDoesNotSendAccountAndOnlyExplicitConfirmationUsesIt()
    {
        var calls=new List<string>();
        using var service=new MiyousheQrLoginService(new FakeHttp(request=>
        {
            var uri=request.RequestUri!;
            calls.Add(uri.Host+uri.AbsolutePath);
            if (calls.Count==1)
            {
                Assert.False(request.Headers.Contains("Cookie"));
                return new StringContent(JsonSerializer.Serialize(new {retcode=0,data=new {passport_qr_url=Passport}}));
            }
            Assert.Equal("stoken=testtoken; mid=testmid",Assert.Single(request.Headers.GetValues("Cookie")));
            return new StringContent("""{"retcode":0}""");
        }));
        var prepared=await service.PrepareAsync(Parse(Game),default);
        Assert.Equal(Parse(Passport),prepared);
        Assert.Single(calls);
        await service.ConfirmAsync(prepared,User,()=>true,default);
        Assert.Equal(["api-sdk.mihoyo.com/hk4e_cn/combo/panda/qrcode/scan",
            "passport-api.mihoyo.com/account/ma-cn-passport/app/scanQRLogin",
            "passport-api.mihoyo.com/account/ma-cn-passport/app/confirmQRLogin"],calls);
    }

    [Theory]
    [InlineData(Passport+"&expire=1","MiyousheQr_Expired")]
    [InlineData(Game,"MiyousheQr_Unsupported")]
    [InlineData("https://unrelated.example/qr","MiyousheQr_Unsupported")]
    public async Task InvalidExchangedCodesNeverReachConfirmation(string url,string expected)
    {
        using var service=new MiyousheQrLoginService(new FakeHttp(req=>
        {
            Assert.False(req.Headers.Contains("Cookie"));
            return new StringContent(JsonSerializer.Serialize(new {retcode=0,data=new {passport_qr_url=url}}));
        }));
        var failure=await Assert.ThrowsAsync<MiyousheQrException>(()=>service.PrepareAsync(Parse(Game),default));
        Assert.Equal(expected,failure.ResourceKey);
    }

    [Fact]
    public async Task SwitchingAccountOrCancellingDuringScanPreventsConfirmation()
    {
        using var stop=new CancellationTokenSource();
        int sent=0;
        using var service=new MiyousheQrLoginService(new FakeHttp(_=>
        {
            if (++sent==2) stop.Cancel();
            return new StringContent("""{"retcode":0}""");
        }));
        var qr=Parse(Passport);
        var error=await Assert.ThrowsAsync<MiyousheQrException>(()=>service.ConfirmAsync(qr,User,()=>sent==0,default));
        Assert.Equal("MiyousheQr_AccountChanged",error.ResourceKey);
        Assert.Equal(1,sent);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>service.ConfirmAsync(qr,User,()=>true,stop.Token));
        Assert.Equal(2,sent);
    }

    [Fact]
    public async Task StaleOrIncompleteLoginsCannotAuthorize()
    {
        Assert.False(MiyousheQrLoginService.CanConfirm(User with { Cookie="account_id=24" }));
        Assert.False(MiyousheQrLoginService.CanConfirm(User with { Passport=User.Passport! with {Token="a;b"} }));
        using var service=new MiyousheQrLoginService(new FakeHttp(_=>throw new Exception("unexpected network request")));
        var missing=await Assert.ThrowsAsync<MiyousheQrException>(()=>
            service.ConfirmAsync(Parse(Passport),User with {Passport=null},()=>true,default));
        Assert.Equal("MiyousheQr_CredentialsMissing",missing.ResourceKey);
        var expired=await Assert.ThrowsAsync<MiyousheQrException>(()=>service.PrepareAsync(Parse(Game+"&expire=1"),default));
        Assert.Equal("MiyousheQr_Expired",expired.ResourceKey);
    }
}
