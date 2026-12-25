using System.Text;
using System.Text.Json;
using GenshinValhalla.Protobuf;
using GenshinValhalla.Services;
using Google.Protobuf;
using Xunit;
using ZstdSharp;

namespace GenshinValhalla.Tests;

[Collection("Sandbox")]
public sealed class ServerSwitchTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("GenshinValhalla-switch-");
    private readonly string previous = AppPaths.Root;
    private readonly Dictionary<string,byte[]> chunks = [];
    private readonly GameServerConfigurationService config = new();
    private readonly HttpClient http;
    private readonly Maintenance maintenance;
    private static GameServerScheme CN => GameServerScheme.ChineseOfficialOfficial;
    private static GameServerScheme OS => GameServerScheme.OverseaOfficialDefault;
    private string Game => Path.Combine(root.FullName, "game");
    private string PathInGame(string name) => Path.Combine(Game, name);
    private const string Ini = "[General]\ngame_version=7.3.0\nchannel=1\nsub_channel=1\nkeep=1\n";
    private int downloads, branches;
    private bool badHash, failSdk, missingExe;
    private string osVersion = "7.3.0";

    public ServerSwitchTests()
    {
        AppPaths.Root = Path.Combine(root.FullName,"data");
        Directory.CreateDirectory(PathInGame("YuanShen_Data"));
        File.WriteAllText(PathInGame("config.ini"), Ini);
        File.WriteAllText(PathInGame("YuanShen.exe"), "cn");
        File.WriteAllText(PathInGame("YuanShen_Data/data"), "common.cn");
        File.WriteAllText(PathInGame("YuanShen_Data/user"), "preserve");
        http = new HttpClient(new FakeHttp(Reply));
        maintenance = new Maintenance(new GameServerHttpClientProvider(http));
    }

    private AssetProperty Asset(string name, params string[] parts)
    {
        byte[] content = Encoding.UTF8.GetBytes(string.Concat(parts));
        var asset = new AssetProperty { AssetName = name, AssetSize = content.Length, AssetHashMd5 = HashUtility.Md5Bytes(content) };
        using var compressor = new Compressor();
        long offset = 0;
        foreach (var part in parts)
        {
            var raw = Encoding.UTF8.GetBytes(part);
            var block = compressor.Wrap(raw).ToArray();
            var hash = HashUtility.Md5Bytes(raw);
            string id = HashUtility.XxHash64Hex(new MemoryStream(block)) + "_" + hash;
            chunks[id] = block;
            asset.AssetChunks.Add(new AssetChunk { ChunkName = id, ChunkOnFileOffset = offset, ChunkSize = block.Length,
                ChunkSizeDecompressed = raw.Length, ChunkDecompressedHashMd5 = hash });
            offset += raw.Length;
        }
        return asset;
    }

    private HttpContent Reply(HttpRequestMessage request)
    {
        var url = request.RequestUri!;
        string path = url.AbsolutePath;
        const string host = "https://test.mihoyo.com";
        static StringContent Json(object data) => new(JsonSerializer.Serialize(data));
        if (path.EndsWith("/getGameBranches"))
        {
            Interlocked.Increment(ref branches);
            bool os = url.Host == new Uri(OS.HypApi).Host;
            var main = new { tag = os ? osVersion : "7.3.0", build_url = host + (os ? "/os" : "/cn") };
            return Json(new { retcode=0, data=new { game_branches=new[] { new { main } } } });
        }
        if (path is "/cn" or "/os")
            return Json(new { retcode=0, data=new { tag="7.3.0",manifests=new[] { new { matching_field="game",
                manifest=new { id=path[1..]+".bin" }, manifest_download=new { url_prefix=host },
                chunk_download=new { url_prefix=host } } } } });
        if (path.EndsWith(".bin"))
        {
            bool os = path == "/os.bin";
            var manifest = new SophonManifestProto();
            if (!os || !missingExe)
            {
                var exe = Asset(os ? "GenshinImpact.exe" : "YuanShen.exe", os ? "os" : "cn");
                if (os && badHash) exe.AssetHashMd5 = new string('0',32);
                manifest.Assets.Add(exe);
            }
            manifest.Assets.Add(Asset(os ? "GenshinImpact_Data/data" : "YuanShen_Data/data", "common.", os ? "os" : "cn"));
            using var compressor = new Compressor();
            return new ByteArrayContent(compressor.Wrap(manifest.ToByteArray()).ToArray());
        }
        if (path.EndsWith("/getGameChannelSDKs"))
            return Json(new { retcode=failSdk ? 1 : 0, data=new { game_channel_sdks=Array.Empty<object>() } });
        if (path.EndsWith("/getGameDeprecatedFileConfigs"))
            return Json(new { retcode=0, data=new { deprecated_file_configs=Array.Empty<object>() } });
        Interlocked.Increment(ref downloads);
        return new ByteArrayContent(chunks[path[1..]]);
    }

    private Task<string> Run(GameServerScheme target, CancellationToken token = default, Action<GameServerConversionProgress>? report = null,
        Operation op = Operation.Convert) => maintenance.RunAsync(op, Game, 0, target, "", _ => Task.FromResult(true),
            new Reporter(report), _ => { }, token);

    private sealed class Reporter(Action<GameServerConversionProgress>? callback) : IProgress<GameServerConversionProgress>
    {
        public void Report(GameServerConversionProgress value) => callback?.Invoke(value);
    }

    private void AssertClient(bool os)
    {
        Assert.Equal(os ? OS : CN, config.TryDetectCurrentScheme(Game));
        string name = os ? "GenshinImpact" : "YuanShen", other = os ? "YuanShen" : "GenshinImpact";
        Assert.Equal(os ? "os" : "cn", File.ReadAllText(PathInGame(name+".exe")));
        Assert.Equal(os ? "common.os" : "common.cn", File.ReadAllText(PathInGame(name+"_Data/data")));
        Assert.Equal("preserve", File.ReadAllText(PathInGame(name+"_Data/user")));
        Assert.False(File.Exists(PathInGame(other+".exe")));
        Assert.False(Directory.Exists(PathInGame(other+"_Data")));
        Assert.Equal("7.3.0", config.TryGetGameVersion(Game));
        Assert.Contains("keep=1", File.ReadAllText(PathInGame("config.ini")));
        Assert.Empty(Directory.EnumerateDirectories(Game, ".genshinvalhalla-server-switch-*"));
    }

    [Fact]
    public async Task RoundTripReusesCacheAndFollowsExplicitExecutable()
    {
        var profile = new LocalProfile { GamePath=PathInGame("YuanShen.exe") };
        await Run(OS);
        AssertClient(true);
        GameLaunch.RefreshConvertedPath(profile);
        profile.Save();
        Assert.Equal(PathInGame("GenshinImpact.exe"), GameLaunch.Resolve(LocalProfile.Load()));
        int first = downloads;
        Assert.True(first > 0);
        await Run(CN);
        AssertClient(false);
        Assert.Equal(first, downloads);
        GameLaunch.RefreshConvertedPath(profile);
        Assert.Equal(PathInGame("YuanShen.exe"), GameLaunch.Resolve(profile));
        foreach (var path in new[] { Game, PathInGame("custom.exe") })
        {
            profile.GamePath = path;
            GameLaunch.RefreshConvertedPath(profile);
            Assert.Equal(path, profile.GamePath);
        }
    }

    [Theory]
    [InlineData("hash")]
    [InlineData("no-exe")]
    [InlineData("sdk")]
    [InlineData("version")]
    [InlineData("cancel")]
    [InlineData("locked-config")]
    public async Task FailureLeavesOriginalPlayable(string reason)
    {
        badHash = reason == "hash";
        failSdk = reason == "sdk";
        missingExe = reason == "no-exe";
        if (reason == "version") osVersion = "7.4.0";
        using var stop = new CancellationTokenSource();
        using var held = reason == "locked-config" ? File.Open(PathInGame("config.ini"),FileMode.Open,FileAccess.Read,FileShare.Read) : null;
        var error = await Record.ExceptionAsync(() => Run(OS, stop.Token, p =>
        {
            if (reason == "cancel" && Directory.Exists(PathInGame("GenshinImpact_Data"))) stop.Cancel();
        }));
        Assert.NotNull(error);
        if (reason == "cancel") Assert.IsAssignableFrom<OperationCanceledException>(error);
        if (reason == "locked-config") Assert.True(downloads > 0);
        if (reason is "version" or "no-exe") Assert.Equal(0, downloads);
        Assert.Equal(Ini, File.ReadAllText(PathInGame("config.ini")));
        AssertClient(false);
    }

    [Fact]
    public async Task ExistingDestinationIsNeverOverwritten()
    {
        Directory.CreateDirectory(PathInGame("GenshinImpact_Data"));
        string other = PathInGame("GenshinImpact_Data/other");
        File.WriteAllText(other, "untouched");
        await Assert.ThrowsAsync<IOException>(() => Run(OS));
        Assert.Equal("untouched", File.ReadAllText(other));
        Assert.Equal(0, branches);
        Assert.Equal(Ini, File.ReadAllText(PathInGame("config.ini")));
        Assert.Equal("common.cn", File.ReadAllText(PathInGame("YuanShen_Data/data")));
    }

    [Fact]
    public async Task CachedClientIsCheckedAgainBeforeReusingIt()
    {
        await Run(OS);
        var cached = Path.Combine(AppPaths.ServerCacheDir, "Chinese", "YuanShen.exe");
        File.WriteAllText(cached, "xx");
        var before = downloads;
        await Run(CN);
        Assert.True(downloads > before);
        AssertClient(false);
    }

    [Fact]
    public async Task InvalidReusedBlocksAreDownloadedAgain()
    {
        File.WriteAllText(PathInGame("YuanShen_Data/data"), "broken.cn");
        await Run(OS);
        AssertClient(true);
    }

    [Fact]
    public async Task ChannelOnlyDoesNotRequireReleaseManifests()
    {
        await Run(GameServerScheme.ChineseOfficialDefault);
        Assert.Equal(GameServerScheme.ChineseOfficialDefault, config.TryDetectCurrentScheme(Game));
        Assert.Equal(0, branches);
        Assert.Equal(0, downloads);
    }

    [Fact]
    public async Task RepairCanRestoreDeletedAndCorruptFiles()
    {
        File.Delete(PathInGame("YuanShen_Data/data"));
        File.WriteAllText(PathInGame("YuanShen.exe"), "cn-extra");
        await Run(CN, op:Operation.Repair);
        AssertClient(false);
    }

    public void Dispose()
    {
        http.Dispose();
        AppPaths.Root = previous;
        root.Delete(true);
    }
}
