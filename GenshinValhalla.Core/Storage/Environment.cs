using System.Diagnostics;
using System.Text.Json;

namespace GenshinValhalla.Helpers;

internal static class AppPaths
{
    private static readonly string DefaultRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"GenshinValhalla");
    private static string? root;
    private static string? serverCache;
    internal static string Root
    {
        get => root ??= ReadLocation("data.path",DefaultRoot);
        set { root=value; serverCache=null; }
    }
    internal static string ServerCacheDir => serverCache ??= ReadLocation("cache.path",Path.Combine(Root,"ServerCache"),Root);
    internal static string Plugins => Path.Combine(AppContext.BaseDirectory,"Plugins");

    private static string ReadLocation(string file,string fallback,string? owner=null)
    {
        var path=Path.Combine(owner ?? DefaultRoot,file);
        if (!File.Exists(path)) return fallback;
        var folder=File.ReadAllText(path).Trim();
        try { ValidateLocalFolder(folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new IOException($"请恢复 {path} 中记录的本机目录后重启启动器",ex);
        }
        return folder;
    }

    private static void ValidateLocalFolder(string folder)
    {
        if (!Path.IsPathFullyQualified(folder) || folder.StartsWith(@"\\") ||
            new DriveInfo(Path.GetPathRoot(folder)!).DriveType!=DriveType.Fixed)
            throw new IOException("请使用本机固定磁盘上的目录");
        for (var dir=new DirectoryInfo(folder);dir!=null;dir=dir.Parent)
            if (!dir.Exists || dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("目录不可用或包含链接，请检查存储位置");
    }

    internal static void CopyProfileFiles(string from,string to)
    {
        ValidateLocalFolder(to);
        if (Directory.EnumerateFileSystemEntries(to).Any()) throw new IOException("请为本机数据选择一个空目录");
        var files=Directory.EnumerateFiles(from).Where(p=>Path.GetFileName(p) is
            "settings.json" or "community.dat" or "accounts.dat" or "pending.json" or "preview.json" ||
            Path.GetFileName(p).StartsWith("avatar-") && Path.GetExtension(p)==".dat" ||
            Path.GetFileName(p).StartsWith("branches-") && Path.GetExtension(p)==".json" ||
            Path.GetFileName(p).StartsWith("uigf-") && Path.GetExtension(p)==".json");
        foreach (var path in files)
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("数据文件包含链接");
            File.Copy(path,Path.Combine(to,Path.GetFileName(path)),false);
        }
    }

    private static void SaveLocation(string owner,string key,string directory)
    {
        Directory.CreateDirectory(owner);
        string file=Path.Combine(owner,key);
        var temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try { File.WriteAllText(temp,directory); File.Move(temp,file,true); }
        finally { File.Delete(temp); }
    }

    internal static void ChangeLocation(string directory,bool cache)
    {
        ValidateLocalFolder(directory);
        if (cache)
        {
            if (Directory.EnumerateFileSystemEntries(directory).Any()) throw new IOException("请选择空缓存目录");
            SaveLocation(Root,"cache.path",directory);
            serverCache=directory;
            return;
        }
        var previousCache=ServerCacheDir;
        CopyProfileFiles(Root,directory);
        Directory.CreateDirectory(previousCache);
        SaveLocation(directory,"cache.path",previousCache);
        SaveLocation(DefaultRoot,"data.path",directory);
        root=directory;
    }
}

internal static class DebugLog
{
    internal static void Info(string component, string message) => Debug.WriteLine($"[{component}] {message}");
}

internal static class LocalText
{
    private static Dictionary<string,string> Load(string locale)
    {
        using var source = typeof(LocalText).Assembly.GetManifestResourceStream($"GenshinValhalla.Core.Strings.{locale}.json");
        return source == null ? [] : JsonSerializer.Deserialize<Dictionary<string,string>>(source)!;
    }

    private static readonly Dictionary<string,string> Fallback = Load("zh-cn");
    private static Dictionary<string,string> current = Fallback;
    public static void SetLanguage(string language) => current = Load(language);
    public static string Label(string text) => current.GetValueOrDefault("UI."+text,text);
    public static string GetLocalized(this string key) => current.GetValueOrDefault(key) ?? Fallback.GetValueOrDefault(key) ?? key;
}

internal static class GameExeManager
{
    public static string? CustomPath { get; set; }
    public static Task<string[]> GetExeNamesAsync() => Task.FromResult(new[]{GameConstants.CN_EXE, GameConstants.OS_EXE, Path.GetFileName(CustomPath)}
        .OfType<string>().Where(x => x.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
}

internal static class GameProcessHelper
{
    public static async Task<bool> IsGameRunningAsync()
    {
        foreach (var name in await GameExeManager.GetExeNamesAsync())
        {
            var found = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(name));
            foreach (var proc in found) proc.Dispose();
            if (found.Length > 0) return true;
        }
        return false;
    }
}

public sealed class SecurityViolationException(string message) : IOException(message);
