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
            await PluginCatalog.PrepareForLaunchAsync(profile,AppPaths.Plugins,config.TryGetGameVersion(folder));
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

    internal static async Task StopTrackedAsync(LocalProfile profile, PlaySession session)
    {
        if (profile.ActiveGames is not [var current] || current != session) return;
        Process game;
        try { game = Process.GetProcessById(session.Pid); }
        catch (ArgumentException) { return; } // Exited while the confirmation was open.
        using (game)
        {
            if (game.HasExited) return;
            // Keep the same OS process handle through validation and termination.
            _ = game.SafeHandle;
            if ((DateTimeOffset)game.StartTime != session.Started ||
                !string.Equals(game.MainModule?.FileName, Resolve(profile), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(LocalText.Label("游戏进程与启动记录不符，已取消退出。"));
            game.Kill();
            await game.WaitForExitAsync();
        }
    }
}
