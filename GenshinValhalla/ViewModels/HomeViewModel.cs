using CommunityToolkit.Mvvm.ComponentModel;

namespace GenshinValhalla.ViewModels;

internal partial class HomeViewModel : ObservableObject
{
    private string local = "";
    public string Local { get => local; set => SetProperty(ref local, value); }
    private string summary = "";
    public string Summary { get => summary; set => SetProperty(ref summary, value); }
    private int refreshId, lastRegion;
    private string? lastDirectory;
    private string latest = "";
    public string Latest { get => latest; private set => SetProperty(ref latest, value); }
    private HomePredownloadOffer? offer;
    public HomePredownloadOffer? Offer { get => offer; private set => SetProperty(ref offer, value); }
    private string preview = "";
    public string Preview { get => preview; set => SetProperty(ref preview, value); }
    private bool isGameRunning;
    public bool IsGameRunning { get => isGameRunning; private set => SetProperty(ref isGameRunning, value); }
    private string gameStatus = "";
    public string GameStatus { get => gameStatus; set => SetProperty(ref gameStatus, value); }
    private string note = "";
    public string Note { get => note; set => SetProperty(ref note, value); }
    private string checkin = "";
    public string Checkin { get => checkin; set => SetProperty(ref checkin, value); }

    public async Task RefreshGameStatusAsync(LocalProfile profile)
    {
        IsGameRunning = await GameProcessHelper.IsGameRunningAsync();
        GameStatus = $"{(IsGameRunning ? "正在运行" : "未运行")}   ·   累计 {TimeSpan.FromSeconds(profile.PlaySeconds).TotalHours:F1} 小时";
    }

    public async Task RefreshAsync(LocalProfile profile)
    {
        var id = ++refreshId;
        var dir = profile.DirectoryPath;
        var region = profile.PreviewServer;
        if (lastDirectory != dir || lastRegion != region)
        {
            Offer = null;
            lastDirectory = dir;
            lastRegion = region;
        }
        var config = new GameServerConfigurationService();
        var scheme=Directory.Exists(dir) ? config.TryDetectCurrentScheme(dir) : null;
        var channel=scheme?.RegionName ?? "自定义路径";
        Summary = Directory.Exists(dir) ? $"{channel}   ·   {config.TryGetGameVersion(dir) ?? "版本未知"}" : "尚未选择游戏目录";
        Local = Directory.Exists(dir) ? $"{Summary}\n{dir}" : "请先在游戏页设置路径";
        await RefreshGameStatusAsync(profile);
        if (id != refreshId) return;
        HomePredownloadOffer snapshot;
        try { snapshot = await Task.Run(() => HomePredownloadOffer.Read(dir, region)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
        {
            snapshot = new("尚未检查官方版本", "无法读取预下载缓存");
        }
        if (id != refreshId || profile.DirectoryPath != dir || profile.PreviewServer != region) return;
        Latest = snapshot.Latest;
        Preview = snapshot.Description;
        Offer = snapshot;
    }
}
