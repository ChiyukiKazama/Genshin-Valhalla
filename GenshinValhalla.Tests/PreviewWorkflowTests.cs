using Google.Protobuf;
using System.Text;
using System.Text.Json;
using GenshinValhalla.Protobuf;
using GenshinValhalla.Services;
using GenshinValhalla.ViewModels;
using Xunit;
using ZstdSharp;

namespace GenshinValhalla.Tests;

[CollectionDefinition("Sandbox", DisableParallelization = true)]
public class SandboxCollection { }

[Collection("Sandbox")]
public sealed class PreviewWorkflowTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("GenshinValhalla-tests-");
    private readonly string previous = AppPaths.Root;
    private readonly HttpClient http;
    private readonly Maintenance maintenance;
    private readonly byte[] contents = Encoding.UTF8.GetBytes("test update payload");
    private readonly byte[] block;
    private readonly string name;
    private int downloads,requests;
    private bool previewOpen = true, failSdk;
    private string release = "7.3.0", preview = "7.4.0";
    private string? manifestTag;
    private int branchCode, buildCode;
    private bool emptyBranches;
    private int previewBuilds, releaseBuilds;
    private const string EarlyWarning = "提前合并可能导致暂时无法进入游戏";
    private string Folder => Path.Combine(root.FullName,"Game");
    private string Config => Path.Combine(Folder,"config.ini");
    private string Asset => Path.Combine(Folder,"data.bin");
    private string Cache => Path.Combine(Folder,"chunk",name);
    private string? Version => new GameServerConfigurationService().TryGetGameVersion(Folder);
    private string? lastPrompt;

    public PreviewWorkflowTests()
    {
        AppPaths.Root=Path.Combine(root.FullName,"Data");
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder,"YuanShen.exe"),"fixture");
        File.WriteAllText(Config,"[General]\ngame_version=7.3.0\nchannel=1\nsub_channel=1\nkeep=1\n");
        using var compressor=new Compressor();
        block=compressor.Wrap(contents).ToArray();
        name=HashUtility.XxHash64Hex(new MemoryStream(block))+"_"+HashUtility.Md5Bytes(contents);
        http=new HttpClient(new FakeHttp(Reply));
        maintenance=new Maintenance(new GameServerHttpClientProvider(http));
    }

    private HttpContent Reply(HttpRequestMessage req)
    {
        requests++;
        var path=req.RequestUri!.AbsolutePath;
        if (path.EndsWith("/getGameBranches"))
        {
            var pre = previewOpen ? new { tag=preview,build_url="https://test.mihoyo.com/preview" } : null;
            var main = new { tag=release,build_url="https://test.mihoyo.com/release" };
            var branches = new[] { new { main, pre_download=pre } };
            return Json(new { retcode=branchCode, data=new { game_branches=emptyBranches ? [] : branches } });
        }
        if (path is "/preview" or "/release")
        {
            if (path=="/preview") previewBuilds++; else releaseBuilds++;
            var version = manifestTag ?? (path=="/preview" ? preview : release);
            return Json(new { retcode=buildCode, data=new { tag=version,manifests=new[] { new { matching_field="game",
                manifest=new { id="manifest" },manifest_download=new { url_prefix="https://test.mihoyo.com" },
                chunk_download=new { url_prefix="https://test.mihoyo.com" } } } } });
        }
        if (path=="/manifest")
        {
            var manifest=new SophonManifestProto();
            var asset=new AssetProperty { AssetName="data.bin",AssetSize=contents.Length,AssetHashMd5=HashUtility.Md5Bytes(contents) };
            asset.AssetChunks.Add(new AssetChunk { ChunkName=name,ChunkSize=block.Length,ChunkSizeDecompressed=contents.Length,
                ChunkDecompressedHashMd5=HashUtility.Md5Bytes(contents) });
            manifest.Assets.Add(asset);
            using var compressor=new Compressor();
            return new ByteArrayContent(compressor.Wrap(manifest.ToByteArray()).ToArray());
        }
        if (path.EndsWith(name)) { downloads++; return new ByteArrayContent(block); }
        if (path.EndsWith("/getGameChannelSDKs"))
            return Json(new { retcode=failSdk?1:0,data=new { game_channel_sdks=Array.Empty<object>() } });
        if (path.EndsWith("/getGameDeprecatedFileConfigs"))
            return Json(new { retcode=0,data=new { deprecated_file_configs=Array.Empty<object>() } });
        throw new InvalidOperationException("Unexpected request "+path);
        static HttpContent Json(object data) => new StringContent(JsonSerializer.Serialize(data));
    }

    private Task<string> Run(Operation op,bool accept=true,int region=0) =>
        maintenance.RunAsync(op,Folder,region,GameServerScheme.ChineseOfficialOfficial,"zh-cn",
            prompt => { lastPrompt=prompt; return Task.FromResult(accept); },new Progress<GameServerConversionProgress>(),_ => {},default);

    [Fact]
    public async Task HomeShortcutIsOfflineAndFollowsCheckPreloadAndMerge()
    {
        HomePredownloadOffer Home()=>HomePredownloadOffer.Read(Folder+Path.DirectorySeparatorChar,0);
        Assert.Null(Home().Action);
        Assert.Equal(0,requests);
        await Run(Operation.Check);
        int checkedRequests=requests;
        Assert.Equal(Operation.Predownload,Home().Action);
        Assert.Equal("7.4.0",Home().Target?.ToString(3));
        Assert.Equal(checkedRequests,requests);
        await Run(Operation.Predownload);
        int downloadedRequests=requests;
        Assert.Equal(Operation.Merge,Home().Action);
        Assert.Equal(downloadedRequests,requests);
        await Assert.ThrowsAsync<OperationCanceledException>(()=>Run(Operation.Merge,accept:false));
        Assert.Equal(Operation.Merge,Home().Action);
        await Run(Operation.Merge);
        Assert.Null(Home().Action);
        Assert.Equal(1,downloads);
    }

    [Theory]
    [InlineData(false,"7.4.0")]
    [InlineData(true,"7.3.0.0")]
    [InlineData(true,"7.2.0")]
    [InlineData(true,"invalid")]
    public async Task NoShortcutForClosedOrInvalidPreview(bool open,string tag)
    {
        previewOpen=open;
        preview=tag;
        await Run(Operation.Check);
        Assert.Null(HomePredownloadOffer.Read(Folder,0).Action);
        Assert.Equal(0,downloads);
    }

    [Fact]
    public async Task DeletingBlocksAndChangingVoicesRestoresDownloadAction()
    {
        await Run(Operation.Predownload);
        File.Delete(Cache);
        Assert.Equal(Operation.Predownload,HomePredownloadOffer.Read(Folder,0).Action);
        File.WriteAllBytes(Cache,block);
        Assert.Equal(Operation.Merge,HomePredownloadOffer.Read(Folder,0).Action);
        File.WriteAllText(Path.Combine(Folder,"Audio_Chinese_pkg_version"),"");
        Assert.Equal(Operation.Predownload,HomePredownloadOffer.Read(Folder,0).Action);
    }

    [Fact]
    public async Task ClosingPredownloadOrInstallingLatestRemovesShortcut()
    {
        await Run(Operation.Check);
        previewOpen=false;
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Run(Operation.Predownload));
        Assert.Null(HomePredownloadOffer.Read(Folder,0).Action);
        previewOpen=true;
        await Run(Operation.Check);
        File.WriteAllText(Config,File.ReadAllText(Config).Replace("7.3.0","7.4.0"));
        Assert.Null(HomePredownloadOffer.Read(Folder,0).Action);
    }

    [Fact]
    public async Task CacheOutsideSelectedGameIsNeverReportedAsComplete()
    {
        await Run(Operation.Predownload);
        var current=Storage.Read<GameUpdateService.ExpectedBlocks>("preview.json")!;
        var wrong=root.CreateSubdirectory("Unrelated").FullName;
        File.WriteAllBytes(Path.Combine(wrong,name),block);
        Storage.Write("preview.json",current with {CacheDirectory=wrong});
        Assert.Equal(Operation.Predownload,HomePredownloadOffer.Read(Folder,0).Action);
    }

    [Fact]
    public async Task PreloadCheckmarkCannotLeakToAnotherFolderOrRegion()
    {
        await Run(Operation.Predownload);
        var other=root.CreateSubdirectory("Other").FullName;
        Assert.Null(HomePredownloadOffer.Read(other,0).Action);
        File.Copy(Config,Path.Combine(other,"config.ini"));
        File.WriteAllText(Path.Combine(other,"YuanShen.exe"),"fixture");
        Assert.Equal(Operation.Predownload,HomePredownloadOffer.Read(other,0).Action);
        Assert.Null(HomePredownloadOffer.Read(Folder,2).Action);
        await Run(Operation.Predownload,region:2);
        var overseas=HomePredownloadOffer.Read(Folder,2);
        Assert.True(overseas.CrossRegion);
        Assert.Equal(Operation.Merge,overseas.Action);
        Assert.NotEqual(Operation.Merge,HomePredownloadOffer.Read(Folder,0).Action);
    }

    [Fact]
    public async Task NewerOfferAndWithdrawnOfferSupersedeExistingBlocks()
    {
        await Run(Operation.Predownload);
        preview="7.5.0";
        await Run(Operation.Check);
        var next=HomePredownloadOffer.Read(Folder,0);
        Assert.Equal(Operation.Predownload,next.Action);
        Assert.Equal(preview,next.Target?.ToString(3));
        previewOpen=false;
        await Run(Operation.Check);
        Assert.Null(HomePredownloadOffer.Read(Folder,0).Action);
        Assert.True(File.Exists(Cache));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Run(Operation.Predownload));
        Assert.Null(HomePredownloadOffer.Read(Folder,0).Action);
    }

    [Fact]
    public async Task CacheThenMergeAndNeverDowngrade()
    {
        var original = File.ReadAllBytes(Config);
        await Run(Operation.Predownload);
        Assert.Equal(original,File.ReadAllBytes(Config));
        Assert.False(File.Exists(Asset));
        Assert.Equal(block,File.ReadAllBytes(Cache));
        int before=requests;
        Assert.Contains("缓存齐全",HomePredownloadOffer.Read(Folder,0).Description);
        Assert.Equal(before,requests);
        await Run(Operation.Merge);
        Assert.Contains(EarlyWarning,lastPrompt);
        Assert.Contains("官方正式版为 7.3.0",lastPrompt);
        Assert.Contains("补下载 0 B",lastPrompt);
        Assert.Equal(1,downloads);
        Assert.Equal(contents,File.ReadAllBytes(Asset));
        Assert.Equal("7.4.0",Version);
        Assert.Contains("keep=1",File.ReadAllText(Config));
        Assert.False(File.Exists(Cache));
        await Run(Operation.Update);
        Assert.Equal("7.4.0",Version);
    }

    [Theory]
    [InlineData(false,"7.4.0")]
    [InlineData(true,"7.4.0")]
    [InlineData(true,"7.4.0.0")]
    [InlineData(true,"7.3.0")]
    public async Task ReleasePromotionReusesCacheWithoutAnEarlyWarning(bool open,string announced)
    {
        await Run(Operation.Predownload);
        Assert.Equal(1,downloads);
        release="7.4.0";
        previewOpen=open;
        preview=announced;
        await Run(Operation.Check);
        Assert.Equal(Operation.Merge,HomePredownloadOffer.Read(Folder,0).Action);
        await Run(Operation.Merge);
        Assert.Null(HomePredownloadOffer.Read(Folder,0).Action);
        Assert.Contains("合并正式更新",lastPrompt);
        Assert.DoesNotContain(EarlyWarning,lastPrompt);
        Assert.Contains("补下载 0 B",lastPrompt);
        Assert.Equal(1,releaseBuilds);
        Assert.Equal(1,previewBuilds);
        Assert.Equal(1,downloads);
        Assert.Equal("7.4.0",Version);
        Assert.Equal(contents,File.ReadAllBytes(Asset));
    }

    [Fact]
    public async Task ReleaseTakesPriorityWhenBothBranchesAreNewer()
    {
        release="7.4.0";
        preview="7.5.0";
        await Run(Operation.Merge);
        Assert.Equal(release,Version);
        Assert.Equal(1,releaseBuilds);
        Assert.Equal(0,previewBuilds);
        Assert.DoesNotContain(EarlyWarning,lastPrompt);
        await Assert.ThrowsAsync<OperationCanceledException>(()=>Run(Operation.Merge,accept:false));
        Assert.Contains(EarlyWarning,lastPrompt);
        Assert.Contains("7.4.0 → 7.5.0",lastPrompt);
        Assert.Equal(release,Version);
        Assert.False(File.Exists(Storage.PathFor("pending.json")));
    }

    [Theory]
    [InlineData("7.3.0","7.3.0.0")]
    [InlineData("7.2.0","7.2.1")]
    [InlineData("7.3.0","invalid")]
    public async Task NeverMergeEqualOlderOrInvalidPreview(string main,string pre)
    {
        release=main;
        preview=pre;
        Assert.Contains("无需更新",await Run(Operation.Merge));
        Assert.Null(lastPrompt);
        Assert.Equal(0,downloads+releaseBuilds+previewBuilds);
        Assert.Equal("7.3.0",Version);
    }

    [Fact]
    public async Task RejectInvalidOfficialReleaseAndMismatchedManifestWithoutWriting()
    {
        release="invalid";
        await Assert.ThrowsAsync<InvalidDataException>(()=>Run(Operation.Merge));
        release="7.3.0";
        manifestTag="7.5.0";
        await Assert.ThrowsAsync<InvalidDataException>(()=>Run(Operation.Merge));
        Assert.Equal(0,downloads);
        Assert.Null(lastPrompt);
        Assert.Equal("7.3.0",Version);
        Assert.False(File.Exists(Storage.PathFor("pending.json")));
    }

    [Theory]
    [InlineData(-1,0,false)]
    [InlineData(0,-1,false)]
    [InlineData(0,0,true)]
    public async Task FailedOfficialLookupLeavesCachedPreviewAndGameUntouched(int branchError,int buildError,bool empty)
    {
        await Run(Operation.Predownload);
        lastPrompt=null;
        branchCode=branchError;
        buildCode=buildError;
        emptyBranches=empty;

        await Assert.ThrowsAsync<InvalidDataException>(()=>Run(Operation.Merge));
        Assert.Null(lastPrompt);
        Assert.Equal("7.3.0",Version);
        Assert.Equal(block,File.ReadAllBytes(Cache));
        Assert.False(File.Exists(Asset));
        Assert.False(File.Exists(Storage.PathFor("pending.json")));
    }

    [Fact]
    public async Task EarlyMergeRejectsCrossRegionButReleaseUsesInstalledChannel()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Run(Operation.Merge,region:2));
        Assert.Equal(0,previewBuilds);
        release="7.4.0";
        await Run(Operation.Merge,region:2);
        Assert.Equal(release,Version);
        Assert.DoesNotContain(EarlyWarning,lastPrompt);
        Assert.Equal(0,previewBuilds);
    }

    [Fact]
    public async Task ReleaseOnlyCommandNeverOptsIntoEarlyMerge()
    {
        Assert.Contains("无需更新",await Run(Operation.Update));
        Assert.Null(lastPrompt);
        release="7.4.0";
        await Run(Operation.Update);
        Assert.Equal(1,releaseBuilds);
        Assert.Equal(0,previewBuilds);
        Assert.DoesNotContain(EarlyWarning,lastPrompt);
    }

    [Fact]
    public async Task SameLengthCorruptionIsReplaced()
    {
        await Run(Operation.Predownload);
        File.WriteAllBytes(Cache,new byte[block.Length]);
        await Run(Operation.Merge);
        Assert.Equal(2,downloads);
        Assert.Equal(contents,File.ReadAllBytes(Asset));
    }

    [Fact]
    public async Task PreloadOnlyDoesNotFallbackAndMergeSkipsWhenCurrent()
    {
        previewOpen=false;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(Operation.Predownload));
        Assert.Contains("无需更新",await Run(Operation.Merge));
        Assert.Null(lastPrompt);
        Assert.Equal("7.3.0",Version);
        Assert.Equal(0,downloads);
    }

    [Fact]
    public async Task NoMergeWithoutConsent()
    {
        await Assert.ThrowsAsync<OperationCanceledException>(() => Run(Operation.Merge,accept:false));
        Assert.Contains(EarlyWarning,lastPrompt);
        Assert.False(File.Exists(Storage.PathFor("pending.json")));
        Assert.Equal(0,downloads);
        Assert.False(File.Exists(Asset));
        Assert.Equal("7.3.0",Version);
    }

    [Fact]
    public async Task DownloadMonitorCountsNetworkBytesOnly()
    {
        var monitor=new GameServerDownloadMonitor();
        Task<string> Download()=>maintenance.RunAsync(Operation.Predownload,Folder,0,
            GameServerScheme.ChineseOfficialOfficial,"zh-cn",_=>Task.FromResult(true),
            new Progress<GameServerConversionProgress>(),_=>{},default,monitor);
        await Download();
        Assert.Equal(block.Length,monitor.TotalBytesTransferred);
        monitor.Reset();
        await Download();
        Assert.Equal(0,monitor.TotalBytesTransferred);
    }

    [Theory]
    [InlineData(0,0,"正在核对缓存")]
    [InlineData(100,0,"等待传输")]
    [InlineData(101,10,"约剩 00:11")]
    [InlineData(36000,10,"约剩 01:00:00")]
    [InlineData(86401,1,"约剩 25 小时")]
    public void RemainingTimeUsesMeasuredSpeed(long left,double speed,string expected) =>
        Assert.Equal(expected,DownloadEstimate.Remaining(left,speed));

    [Fact]
    public async Task ContinueRequiresMatchingRecordDirectoryAndVersion()
    {
        var resume=new Maintenance.Pending(Folder,"7.4.0",Operation.Merge);
        Task<string> Continue(Maintenance.Pending record)=>maintenance.RunAsync(Operation.Merge,Folder,0,
            GameServerScheme.ChineseOfficialOfficial,"zh-cn",prompt=> { lastPrompt=prompt; return Task.FromResult(true); },
            new Progress<GameServerConversionProgress>(),_=>{},default,resume:record);
        Assert.True(resume.MatchesDirectory(Folder+Path.DirectorySeparatorChar));
        Assert.False((resume with {Kind=Operation.ClearCache}).MatchesDirectory(Folder));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Continue(resume));
        Storage.Write("pending.json",resume with {Path=Folder+"2"});
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Continue(resume with {Path=Folder+"2"}));
        Assert.Equal(0,requests);
        Storage.Write("pending.json",resume);
        preview="7.5.0";
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Continue(resume));
        Assert.Null(lastPrompt);
        Assert.Equal("7.3.0",Version);
        Assert.Equal(resume,Storage.Read<Maintenance.Pending>("pending.json"));
        preview="7.4.0";
        await Continue(resume);
        Assert.Contains(EarlyWarning,lastPrompt);
        Assert.Equal(preview,Version);
        Assert.False(File.Exists(Storage.PathFor("pending.json")));
    }

    [Fact]
    public async Task InterruptedUpdateKeepsOldVersion()
    {
        failSdk=true;
        await Assert.ThrowsAsync<InvalidDataException>(() => Run(Operation.Merge));
        Assert.Equal("7.3.0",Version);
        Assert.True(File.Exists(Storage.PathFor("pending.json")));
        failSdk=false;
        await Run(Operation.Merge);
        Assert.Equal("7.4.0",Version);
        Assert.False(File.Exists(Storage.PathFor("pending.json")));
    }

    [Fact]
    public void RetainInstalledVoicesIncludingPersistentAssets()
    {
        File.WriteAllText(Path.Combine(Folder,"Audio_Chinese_pkg_version"),"");
        var persistent=Directory.CreateDirectory(Path.Combine(Folder,"YuanShen_Data","Persistent","AudioAssets","Japanese"));
        File.WriteAllText(Path.Combine(persistent.FullName,"voice.pck"),"fixture");
        var fields=GameUpdateService.InstalledFields(Folder,GameServerScheme.OverseaOfficialDefault);
        Assert.True(fields.SetEquals(["game","zh-cn","ja-jp"]));
    }

    [Fact]
    public async Task LocalPluginNeedsNoPromptAndStillChecksVersionAndFiles()
    {
        var dll=Path.Combine(Folder,"main.dll");
        File.WriteAllText(dll,"unsigned fixture");
        File.WriteAllText(Config,"[General]\nFile=main.dll\nGameVersion=7.3\n");
        var plugin=PluginCatalog.Parse(Config,Folder);
        await PluginCatalog.VerifyAsync([plugin],"7.3.0",0);
        File.WriteAllText(dll,"updated unsigned fixture");
        await PluginCatalog.VerifyAsync([plugin],"7.3.0",0);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>PluginCatalog.VerifyAsync([plugin],"7.4.0",0));
        File.Delete(dll);
        await Assert.ThrowsAsync<IOException>(()=>PluginCatalog.VerifyAsync([plugin],"7.3.0",0));
    }

    [Fact]
    public void RejectPluginTraversalAndPreserveConfig()
    {
        var path=Path.Combine(root.FullName,"config.ini");
        File.WriteAllText(path,"[General]\nFile=../x.dll\n");
        Assert.Throws<InvalidDataException>(() => PluginCatalog.Parse(path,root.FullName));
        File.WriteAllText(path,"[General]\nFile=main.dll\n; comment\n[Test]\nValue = 1\nunknown=42\n");
        var plugin=PluginCatalog.Parse(path,root.FullName);
        new IniFile(path).WriteValue("Test","Value","9");
        plugin.SetEnabled(false);
        var disabled=PluginCatalog.Parse(path+".disabled",root.FullName);
        Assert.False(disabled.Enabled);
        disabled.SetEnabled(true);
        Assert.Contains("unknown=42",File.ReadAllText(path));
        Assert.Contains("; comment",File.ReadAllText(path));
    }

    public void Dispose()
    {
        http.Dispose();
        AppPaths.Root=previous;
        root.Delete(true);
    }
}
