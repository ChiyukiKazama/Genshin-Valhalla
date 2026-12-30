using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GenshinValhalla.Services;

public sealed record PlaySession(int Pid,DateTimeOffset Started,DateTimeOffset From);

public sealed class LocalProfile
{
    public string GamePath { get; set; } = "";
    public bool DisableLaunchArguments { get; set; }
    public string ExtraArguments { get; set; } = "";
    public int WindowMode { get; set; }
    public int Hdr { get; set; }
    public int Monitor { get; set; }
    public string Size { get; set; } = "";
    public int ConflictScope { get; set; }
    public bool IgnorePluginGameVersion { get; set; }
    public int AfterLaunch { get; set; }
    public int PreviewServer { get; set; }
    public bool AutoCheckin { get; set; }
    public bool BatchCheckin { get; set; }
    public bool HideNote { get; set; }
    public bool HideSign { get; set; }
    public List<string> HiddenNoteFields { get; set; } = [];
    public bool AutoNote { get; set; }
    public bool MinimizeToTray { get; set; }
    public bool Sound { get; set; }
    public bool Notifications { get; set; } = true;
    public bool LocalMcp { get; set; }
    public Dictionary<string,JsonElement> Notes { get; set; } = [];
    public string Language { get; set; } = "zh-cn";
    public int Theme { get; set; }
    public int Backdrop { get; set; } = 1;
    public string Background { get; set; } = "";
    [JsonPropertyName("LaunchColor")] // Reuse the existing color preference.
    public string AccentColor { get; set; } = "";
    public bool ShowAvatarPendant { get; set; }
    public int Opacity { get; set; } = 25;
    public bool WideSidebar { get; set; }
    public bool PlainHome { get; set; }
    public List<string> HiddenNavigation { get; set; } = [];
    public List<string> NavigationOrder { get; set; } = [];
    public List<string> HiddenShortcuts { get; set; } = [];
    public bool TrimWhenHidden { get; set; }
    public int Priority { get; set; }
    public string SoundPath { get; set; } = "";
    public bool HideGameCard { get; set; }
    public bool HideAccountCard { get; set; }
    public bool HideQuickActions { get; set; }
    public bool HidePresets { get; set; }
    public bool PlainLaunch { get; set; }
    public bool PluginGrid { get; set; }
    public bool HideWidgets { get; set; }
    public bool CompactPluginHeader { get; set; }
    public bool AutoCollapsePluginOptions { get; set; } = true;
    public int Width { get; set; } = 1360;
    public int Height { get; set; } = 768;
    // The saved window bounds are in physical pixels. The desktop layout uses logical units.
    internal static (int Width,int Height) WindowSize(int width,int height,double scale,int workWidth,int workHeight)
    {
        int w=(int)Math.Round(1360*scale), h=(int)Math.Round(768*scale);
        return (Math.Min(Math.Max(w,width),workWidth),Math.Min(Math.Max(h,height),workHeight));
    }

    public Dictionary<string,double> DailySeconds { get; set; } = [];
    public List<PlaySession> ActiveGames { get; set; } = [];
    public void AddPlayTime(DateTimeOffset from, DateTimeOffset to)
    {
        while (from<to)
        {
            var local=from.LocalDateTime;
            var next=new DateTimeOffset(local.Date.AddDays(1));
            var end=next<to ? next : to;
            if (end<=from) break;
            var key=local.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
            DailySeconds[key]=DailySeconds.GetValueOrDefault(key)+(end-from).TotalSeconds;
            PlaySeconds+=(end-from).TotalSeconds;
            from=end;
        }
    }
    public double PlaySeconds { get; set; }
    public Dictionary<string,PluginPresetSet> PluginPresets { get; set; } = [];

    internal PluginPresetSet PresetsFor(LocalPlugin item)
    {
        if (!PluginPresets.TryGetValue(item.Id,out var presets))
            PluginPresets[item.Id]=presets=new();
        presets.EnsureCurrent(item);
        return presets;
    }

    internal void ApplyPluginChanges(LocalPlugin item,Dictionary<string,string> changes)
    {
        PluginPresets.TryGetValue(item.Id,out var presets);
        presets?.CheckCurrent(item);
        PluginOptions.Apply(item,changes);
        if (presets?.Current is { } active) active.Values=PluginOptions.Read(item);
    }

    public FpsPreferences QuickFps { get; set; } = new();
    public List<string> Pinned { get; set; } = [];
    public Dictionary<string,string> Aliases { get; set; } = [];
    public List<string> Order { get; set; } = [];
    [JsonIgnore] public string DirectoryPath => GamePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
        ? Path.GetDirectoryName(GamePath) ?? "" : GamePath;

    internal string[] OrderNavigation(IEnumerable<string> defaults)
    {
        var keys=defaults.ToArray();
        return (NavigationOrder ?? []).Intersect(keys).Union(keys).ToArray();
    }

    internal static (int Width,int Height)? Resolution(string size)
    {
        var pair=size.Split('x','X','×');
        return pair.Length==2 && int.TryParse(pair[0],out int w) && int.TryParse(pair[1],out int h) && w>0 && h>0
            ? (w,h) : null;
    }

    public string Arguments()
    {
        if (DisableLaunchArguments) return "";
        List<string> parts = [];
        if (WindowMode != 0) parts.Add(WindowMode == 1 ? "-screen-fullscreen 1" : "-screen-fullscreen 0");
        if (WindowMode == 3) parts.Add("-popupwindow");
        if (Monitor > 0) parts.Add($"-monitor {Monitor}");
        if (!string.IsNullOrWhiteSpace(Size))
        {
            var (w,h)=Resolution(Size) ?? throw new FormatException("分辨率示例 1920x1080");
            parts.Add($"-screen-width {w} -screen-height {h}");
        }
        if (!string.IsNullOrWhiteSpace(ExtraArguments)) parts.Add(ExtraArguments.Trim());
        return string.Join(' ', parts);
    }

    public static LocalProfile Load() => Storage.Read<LocalProfile>("settings.json") ?? new();
    public void Save() => Storage.Write("settings.json", this);
}

internal static class Storage
{
    public static string PathFor(string filename) => Path.Combine(AppPaths.Root, filename);
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static T? Read<T>(string name, bool protect = false) where T : class
    {
        if (!File.Exists(PathFor(name))) return null;
        var bytes = File.ReadAllBytes(PathFor(name));
        if (protect) bytes = ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);
        return JsonSerializer.Deserialize<T>(bytes);
    }

    public static void Write<T>(string name, T value, bool protect = false)
    {
        Directory.CreateDirectory(AppPaths.Root);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, Options);
        if (protect) bytes = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
        string path = PathFor(name);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}

public sealed class StartupTasks
{
    private int started;
    public async Task RunAsync(LocalProfile settings, bool signedIn, Func<Task> checkin, Func<Task> note)
    {
        if (Interlocked.Exchange(ref started, 1) != 0 || !signedIn) return;
        await Task.WhenAll(settings.AutoCheckin ? checkin() : Task.CompletedTask,
                           settings.AutoNote ? note() : Task.CompletedTask);
    }
}
