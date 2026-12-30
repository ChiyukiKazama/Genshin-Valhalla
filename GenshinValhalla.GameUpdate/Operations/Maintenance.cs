using GenshinValhalla.Services;

namespace GenshinValhalla.Services.GameServer;

public enum Operation { Check, Install, Predownload, Merge, Update, Repair, Convert, ClearCache }

public sealed class Maintenance
{
    public const string NothingToUpdate = "目标版本没有新内容，无需更新";
    private readonly GameServerConfigurationService config = new();
    private readonly SophonBuildClient sophon;
    private readonly ChunkDownloader chunks;
    private readonly GameChannelSdkService sdk;
    private readonly GameUpdateService updates;
    private readonly GameServerConverter converter;

    public Maintenance(GameServerHttpClientProvider? provider = null)
    {
        provider ??= new();
        sophon = new(provider);
        chunks = new(provider);
        sdk = new(chunks, sophon);
        updates = new(sophon, chunks, config, sdk);
        converter = new(sophon, chunks, config, sdk);
    }

    internal static GameServerScheme Preview(GameServerScheme installed, int region) => region switch
    {
        1 when installed.IsOversea => GameServerScheme.ChineseOfficialOfficial,
        2 when !installed.IsOversea => GameServerScheme.OverseaOfficialDefault,
        _ => installed
    };

    // Only the version endpoint is needed. A slow network must not take the game or cache lock.
    internal async Task<bool> CheckOnStartupAsync(string dir, int region, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(dir) || !Directory.Exists(dir) ||
            config.TryDetectCurrentScheme(dir) is not { } installed ||
            SophonBuildClient.ParseGameVersion(config.TryGetGameVersion(dir)) == null) return false;

        // A timeout in one region need not discard a successful reply from the other.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        async Task<bool> Refresh(GameServerScheme scheme)
        {
            try
            {
                await sophon.GetBranchVersionsAsync(scheme, deadline.Token, retry: false).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException
                or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                DebugLog.Info(nameof(Maintenance), $"Startup version check: {ex.GetType().Name}");
                return false;
            }
        }

        var preview = Preview(installed, region);
        if (preview == installed) return await Refresh(installed).ConfigureAwait(false);
        var results = await Task.WhenAll(Refresh(installed), Refresh(preview)).ConfigureAwait(false);
        return results.Any(success => success);
    }

    public static string Size(long bytes) => bytes switch
    {
        >= 1073741824 => $"{bytes / 1073741824d:F2} GiB",
        >= 1048576 => $"{bytes / 1048576d:F2} MiB",
        _ => $"{bytes:N0} B"
    };

    public async Task<string> RunAsync(Operation op, string dir, int region,
        GameServerScheme selected, string language, Func<string,Task<bool>> confirm,
        IProgress<GameServerConversionProgress> progress, Action<string> log, CancellationToken token,
        GameServerDownloadMonitor? monitor = null, Pending? resume = null)
    {
        if (!Path.IsPathFullyQualified(dir) || !Directory.Exists(dir)) throw new IOException("请先选择有效游戏目录");
        dir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
        if (dir.Equals(Path.GetPathRoot(dir), StringComparison.OrdinalIgnoreCase)) throw new IOException("请选择独立游戏目录");
        if (resume!=null && (!resume.MatchesDirectory(dir) || resume.Kind!=op ||
            Storage.Read<Pending>("pending.json")!=resume))
            throw new InvalidOperationException("上次合并记录或游戏目录已变化，请重新检查版本。");
        var local = config.TryGetGameVersion(dir);
        var scheme = config.TryDetectCurrentScheme(dir);
        if (op == Operation.Install)
        {
            if (scheme != null || Directory.EnumerateFileSystemEntries(dir).Any(x => Path.GetFileName(x) != "staging"))
                throw new IOException("安装请选择空目录或上次中断的安装目录");
            if (!await confirm($"安装 {selected.DisplayName} · {language}\n{dir}\n将从官方服务器下载完整客户端。"))
                throw new OperationCanceledException();
            var download = new GenshinDownloader(sophon, chunks, selected);
            download.ProgressChanged += (done,total,count,files) => progress.Report(new("安装",files,count,total,done,null));
            download.Log += log;
            await download.StartDownloadAsync(dir, language, true, 8, token);
            await sdk.SwitchSchemeAsync(dir, selected, log, token);
            return "安装完成";
        }
        if (scheme == null) throw new IOException("未识别到已安装游戏，请检查路径和游戏文件名");
        var preview = Preview(scheme, region);
        if (op == Operation.Check)
        {
            var (main,pre,_) = await sophon.GetBranchVersionsAsync(scheme, token);
            if (preview != scheme) pre = (await sophon.GetBranchVersionsAsync(preview, token)).Predownload;
            return $"正式 {main.ToString(3)} · 预下载 {pre?.ToString(3) ?? "未开放"} · {preview.RegionName} · {DateTime.Now:g}";
        }
        if (op == Operation.ClearCache)
        {
            using var locked = await GameServerOperation.EnterAsync(dir, token);
            var snapshot = GameChunkCache.InspectGame(dir);
            if (snapshot.Count == 0) return "没有游戏分块缓存";
            if (!await confirm("清理已识别的游戏缓存？\n" + string.Join("\n", snapshot.Select(x =>
                $"{x.Key}\n{x.Value.Count} 个文件 · {Size(x.Value.Sum(f => f.Size))}")))) throw new OperationCanceledException();
            token.ThrowIfCancellationRequested();
            var count = snapshot.Sum(x => GameChunkCache.Clear(x.Key, x.Value));
            return $"已清理 {count} 个缓存文件";
        }
        if (op is Operation.Repair or Operation.Convert)
        {
            if (op == Operation.Convert && scheme.Equals(selected)) return "已是目标渠道";
            var target = op == Operation.Repair ? scheme : selected;
            if (!await confirm($"{(op == Operation.Repair ? "按正式版本校验并修复" : "转换游戏渠道")}\n{dir}\n{scheme.DisplayName} → {target.DisplayName}\n将替换对应游戏文件。"))
                throw new OperationCanceledException();
            if (op == Operation.Repair) await converter.VerifyAndRepairAsync(dir, scheme, progress, log, token, monitor);
            else await converter.ConvertAsync(dir, scheme, target, progress, log, token, monitor);
            return op == Operation.Repair ? "校验修复完成" : $"转换完成 · {target.DisplayName}";
        }
        var source = op == Operation.Predownload ? preview : scheme;
        async Task<bool> Accept(GameUpdatePlan plan)
        {
            if (resume!=null && plan.TargetTag!=resume.Target)
                throw new InvalidOperationException("官方目标版本已变化，请在游戏设置中检查版本后重新选择更新或修复。");
            var required = plan.DownloadTotalBytes + (op == Operation.Predownload ? 0 : plan.InstallTotalBytes) + 1073741824L;
            string region = scheme.Equals(source) ? scheme.RegionName : $"{scheme.RegionName} → {source.RegionName}";
            var sizes=string.Format(LocalText.Label("补下载 {0} · 所需空间 {1}"), Size(plan.DownloadTotalBytes), Size(required));
            var details = $"{region}    {local} → {plan.TargetTag}\n{sizes}\n{dir}";
            var warning = plan.Kind switch
            {
                GameUpdateOperationKind.ApplyPredownload when plan.Release is { } official => string.Join("\n",
                    LocalText.Label("提前合并可能导致暂时无法进入游戏。"),
                    string.Format(LocalText.Label("官方正式版为 {0}，目标版本尚未正式发布。"), official.ToString(official.Revision == 0 ? 3 : 4)),
                    LocalText.Label("将替换游戏文件，中断后需重试，无法一键回滚。")),
                GameUpdateOperationKind.Predownload => "预下载仅写入缓存，可以继续游戏。",
                GameUpdateOperationKind.Update => LocalText.Label("合并正式更新将替换客户端文件。"),
                _ => throw new InvalidDataException("无法确认官方正式版本")
            };
            if (!await confirm(warning + "\n\n" + details)) return false;
            token.ThrowIfCancellationRequested();
            if (op != Operation.Predownload) Storage.Write("pending.json", new Pending(dir, plan.TargetTag, op));
            return true;
        }
        var result = op == Operation.Predownload
            ? await updates.PredownloadAsync(dir, source, progress, log, token, monitor, Accept)
            : await updates.UpdateAsync(dir, source, op == Operation.Merge ? preview : null, progress, log, Accept, token, monitor);
        if (resume!=null && result==GameUpdateResult.NothingToDo)
            throw new InvalidOperationException("上次目标版本已不可用或已安装，请检查版本并在正式发布后验证游戏。");
        if (result == GameUpdateResult.Completed && op != Operation.Predownload) File.Delete(Storage.PathFor("pending.json"));
        return result switch
        {
            GameUpdateResult.Completed => op == Operation.Predownload ? "预下载完成" : $"已更新到 {config.TryGetGameVersion(dir)}",
            GameUpdateResult.NothingToDo => NothingToUpdate,
            GameUpdateResult.Cancelled => throw new OperationCanceledException(),
            _ => throw new IOException("操作未完成，请查看进度信息并重试")
        };
    }

    public sealed record Pending(string Path, string Target, Operation Kind)
    {
        public bool MatchesDirectory(string directory) =>
            Kind is Operation.Merge or Operation.Update && !string.IsNullOrWhiteSpace(Target) &&
            System.IO.Path.IsPathFullyQualified(directory) && !string.IsNullOrWhiteSpace(Path) &&
            System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(directory))
                .Equals(Path,StringComparison.OrdinalIgnoreCase);
    }
}
