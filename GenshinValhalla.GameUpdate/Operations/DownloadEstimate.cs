namespace GenshinValhalla.Services.GameServer;

internal static class DownloadEstimate
{
    internal static string Remaining(long bytes,double bytesPerSecond)
    {
        if (bytes<=0) return "正在核对缓存";
        if (bytesPerSecond<=0) return "等待传输";
        var seconds=Math.Ceiling(bytes/bytesPerSecond);
        if (seconds>=86400) return $"约剩 {Math.Ceiling(seconds/3600)} 小时";
        var time=TimeSpan.FromSeconds(seconds);
        return "约剩 "+time.ToString(seconds>=3600 ? @"hh\:mm\:ss" : @"mm\:ss");
    }
}
