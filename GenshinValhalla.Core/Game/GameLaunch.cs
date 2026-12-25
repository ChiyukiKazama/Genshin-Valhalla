using Microsoft.Win32;
using System.Diagnostics;

namespace GenshinValhalla.Services;

public static class GameLaunch
{
    // Only a missing stock executable in the same installation can follow a client conversion.
    public static void RefreshConvertedPath(LocalProfile profile)
    {
        string path = profile.GamePath;
        if (!Path.IsPathFullyQualified(path) || File.Exists(path) || Directory.Exists(path)) return;
        string name = Path.GetFileName(path);
        string? other = name.Equals(GameConstants.CN_EXE, StringComparison.OrdinalIgnoreCase) ? GameConstants.OS_EXE
            : name.Equals(GameConstants.OS_EXE, StringComparison.OrdinalIgnoreCase) ? GameConstants.CN_EXE : null;
        if (other is null) return;
        string candidate = Path.Combine(profile.DirectoryPath, other);
        if (File.Exists(candidate)) profile.GamePath = candidate;
    }

    public static string Resolve(LocalProfile profile)
    {
        string path = profile.GamePath;
        if (Directory.Exists(path))
        {
            var matches = new[] { GameConstants.CN_EXE, GameConstants.OS_EXE }
                .Select(n => Path.Combine(path, n)).Where(File.Exists).ToArray();
            if (matches.Length != 1) throw new IOException("请在游戏页明确选择游戏 EXE");
            path = matches[0];
        }
        if (!Path.IsPathFullyQualified(path) || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            throw new FileNotFoundException("请在游戏页选择游戏 EXE 或安装目录");
        return Path.GetFullPath(path);
    }

    public static async Task<Process> StartAsync(LocalProfile profile, bool usePlugins)
    {
        var path = Resolve(profile);
        var folder = Path.GetDirectoryName(path)!;
        GameExeManager.CustomPath = path;
        using var lease = await GameServerOperation.EnterAsync(folder, default, access: GameDirectoryAccess.GameFiles);
        var config = new GameServerConfigurationService();
        var scheme = config.TryDetectCurrentScheme(folder);
        var args = profile.Arguments();
        if (usePlugins)
        {
            var plugins = PluginCatalog.Read(profile).Where(p => p.Enabled).ToList();
            if (plugins.Count == 0) throw new InvalidOperationException("请先启用插件，或使用普通启动");
            await PluginCatalog.VerifyAsync(plugins, config.TryGetGameVersion(folder), profile.ConflictScope);
        }
        if (profile.Hdr != 0 && scheme != null)
        {
            using var key = Registry.CurrentUser.CreateSubKey(scheme.IsOversea ? @"Software\miHoYo\Genshin Impact" : @"Software\miHoYo\原神");
            key.SetValue("WINDOWS_HDR_ON_h3132281285", profile.Hdr == 1 ? 1 : 0, RegistryValueKind.DWord);
        }
        if (!usePlugins)
            return Process.Start(new ProcessStartInfo(path, args) { WorkingDirectory = folder, UseShellExecute = true })
                ?? throw new InvalidOperationException("无法启动游戏");
        return await Task.Run(() =>
        {
            var result = new LauncherService().LaunchGameAndInject(path, "", $"\"{path}\" {args}", out var message, out var pid);
            if (result != 0 || pid <= 0) throw new InvalidOperationException($"启动失败 ({result}) {message}");
            return Process.GetProcessById(pid);
        });
    }
}
