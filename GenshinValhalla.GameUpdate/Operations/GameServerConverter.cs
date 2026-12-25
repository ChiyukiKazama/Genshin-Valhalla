/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Collections.Concurrent;
using Microsoft.Win32.SafeHandles;
using GenshinValhalla.Constants;
using GenshinValhalla.Helpers;
using GenshinValhalla.Models.GameServer;
using GenshinValhalla.Protobuf;
using ZstdSharp;

namespace GenshinValhalla.Services.GameServer;

public sealed class GameServerConverter
{
    private readonly SophonBuildClient _sophonBuildClient;
    private readonly ChunkDownloader _chunkDownloader;
    private readonly GameServerConfigurationService _configurationService;
    private readonly GameChannelSdkService _gameChannelSdkService;

    public GameServerConverter(SophonBuildClient sophonBuildClient, ChunkDownloader chunkDownloader,
        GameServerConfigurationService configurationService, GameChannelSdkService gameChannelSdkService)
    {
        _sophonBuildClient = sophonBuildClient;
        _chunkDownloader = chunkDownloader;
        _configurationService = configurationService;
        _gameChannelSdkService = gameChannelSdkService;
    }

    #region 公开入口

    public async Task ConvertAsync(string gameDir, GameServerScheme currentScheme, GameServerScheme targetScheme,
        IProgress<GameServerConversionProgress> progress, Action<string> log, CancellationToken token = default,
        GameServerDownloadMonitor? downloadMonitor = null)
    {
        ArgumentNullException.ThrowIfNull(currentScheme);
        ArgumentNullException.ThrowIfNull(targetScheme);

        if (currentScheme.IsOversea == targetScheme.IsOversea)
        {
            await _gameChannelSdkService.SwitchSchemeAsync(gameDir, targetScheme, log, token,
                downloadMonitor is null ? null : downloadMonitor.AddBytes).ConfigureAwait(false);
            return;
        }

        using var operation = await GameServerOperation.EnterAsync(gameDir, token).ConfigureAwait(false);
        EnsureDirectoryPermissions(gameDir);

        var context = new GameServerConversionContext(gameDir, currentScheme, targetScheme, AppPaths.ServerCacheDir,
            progress, log, token, downloadMonitor);

        string targetExe = targetScheme.IsOversea ? GameConstants.OS_EXE : GameConstants.CN_EXE;
        if (!Directory.Exists(context.GetGameFilePath(context.FromDataFolderName)))
            throw new DirectoryNotFoundException($"找不到当前客户端的 {context.FromDataFolderName}，请检查游戏目录。");
        if (Directory.Exists(context.GetGameFilePath(context.ToDataFolderName)) || File.Exists(context.GetGameFilePath(targetExe)))
            throw new IOException($"游戏目录已有 {targetExe} 或 {context.ToDataFolderName}，请先将另一服的文件移出此目录。");

        _configurationService.BackupConfig(gameDir, currentScheme.IsOversea);

        log("GameServer_StageFetchBranches".GetLocalized());
        Version installed = GetInstalledVersion(gameDir);
        var branches = await Task.WhenAll(
            _sophonBuildClient.GetReleaseInfoAsync(currentScheme, installed, token),
            _sophonBuildClient.GetReleaseInfoAsync(targetScheme, installed, token)).ConfigureAwait(false);
        var targetInfo = branches[1];

        log("GameServer_StageDecodeManifests".GetLocalized());
        var manifests = await Task.WhenAll(
            _sophonBuildClient.DownloadManifestAsync(branches[0], token),
            _sophonBuildClient.DownloadManifestAsync(targetInfo, token)).ConfigureAwait(false);
        var (currentManifest, targetManifest) = (manifests[0], manifests[1]);
        string currentExe = currentScheme.IsOversea ? GameConstants.OS_EXE : GameConstants.CN_EXE;
        if (!currentManifest.Assets.Any(a => a.AssetName.Equals(currentExe, StringComparison.OrdinalIgnoreCase)) ||
            !targetManifest.Assets.Any(a => a.AssetName.Equals(targetExe, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("官方清单缺少对应的游戏程序，已停止转换。");

        log("GameServer_StageDiff".GetLocalized());
        List<GameServerAssetOperation> operations = BuildDiffOperations(currentManifest, targetManifest,
            targetInfo.ChunkPrefix, targetInfo.ChunkSuffix, gameDir);

        log("GameServer_StageDownloadChunks".GetLocalized());
        await PrepareCacheFilesAsync(context, operations).ConfigureAwait(false);

        log("GameServer_StageReplace".GetLocalized());
        await ReplaceGameResourceAsync(context, operations, targetScheme).ConfigureAwait(false);

        log("GameServer_StageCleanup".GetLocalized());
        CleanupChunksFolder(context);
    }

    private Version GetInstalledVersion(string gameDir)
        => SophonBuildClient.ParseGameVersion(_configurationService.TryGetGameVersion(gameDir))
            ?? throw new InvalidDataException("无法识别本地版本，请检查游戏目录下 config.ini 中的 game_version。");

    public async Task VerifyAndRepairAsync(string gameDir, GameServerScheme currentScheme,
        IProgress<GameServerConversionProgress> progress, Action<string> log, CancellationToken token = default,
        GameServerDownloadMonitor? downloadMonitor = null)
    {
        ArgumentNullException.ThrowIfNull(currentScheme);

        using var operation = await GameServerOperation.EnterAsync(gameDir, token).ConfigureAwait(false);
        EnsureDirectoryPermissions(gameDir);

        var context = new GameServerConversionContext(gameDir, currentScheme, currentScheme, AppPaths.ServerCacheDir,
            progress, log, token, downloadMonitor);

        log("GameServer_StageFetchBranches".GetLocalized());
        SophonBranchInfo branchInfo =
            await _sophonBuildClient.GetReleaseInfoAsync(currentScheme, GetInstalledVersion(gameDir), token).ConfigureAwait(false);

        log("GameServer_StageDecodeManifests".GetLocalized());
        SophonManifestProto manifest =
            await _sophonBuildClient.DownloadManifestAsync(branchInfo, token).ConfigureAwait(false);

        await _gameChannelSdkService.VerifyAndRepairChannelSdkAsync(
            context.GameDir, currentScheme, context.Log, context.Token,
            context.DownloadMonitor is null ? null : context.DownloadMonitor.AddBytes).ConfigureAwait(false);

        log("GameServer_StageVerify".GetLocalized());
        List<AssetProperty> brokenAssets = await VerifyAssetsAsync(context, manifest).ConfigureAwait(false);

        if (brokenAssets.Count == 0)
        {
            log("GameServer_VerifyOk".GetLocalized());
            return;
        }

        log(string.Format("GameServer_RepairFound".GetLocalized(), brokenAssets.Count));

        var operations = brokenAssets
            .Select(asset => GameServerAssetOperation.Add(branchInfo.ChunkPrefix, branchInfo.ChunkSuffix, asset))
            .ToList();

        await PrepareCacheFilesAsync(context, operations).ConfigureAwait(false);

        log("GameServer_StageReplace".GetLocalized());
        await GameServerOperation.EnsureGameClosedAsync().ConfigureAwait(false);
        MovePreparedFilesToGame(context, operations);
        log("GameServer_RepairDone".GetLocalized());

        log("GameServer_StageCleanup".GetLocalized());
        CleanupChunksFolder(context);
    }

    #endregion

    #region 差异计算

    private static List<GameServerAssetOperation> BuildDiffOperations(SophonManifestProto currentManifest,
        SophonManifestProto targetManifest,
        string urlPrefix, string urlSuffix, string gameDir)
    {
        var operations = new List<GameServerAssetOperation>();
        var currentMap = currentManifest.Assets.ToDictionary(asset => NormalizeAssetName(asset.AssetName),
            StringComparer.OrdinalIgnoreCase);

        foreach (var targetAsset in targetManifest.Assets)
        {
            string normalized = NormalizeAssetName(targetAsset.AssetName);

            if (!currentMap.TryGetValue(normalized, out var currentAsset))
            {
                operations.Add(GameServerAssetOperation.Add(urlPrefix, urlSuffix, targetAsset));
                continue;
            }

            bool hasLocalFile = File.Exists(Path.Combine(gameDir, currentAsset.AssetName));

            if ((currentAsset.AssetHashMd5 ?? string.Empty).Equals(targetAsset.AssetHashMd5 ?? string.Empty,
                    StringComparison.OrdinalIgnoreCase)
                && hasLocalFile)
            {
                continue;
            }

            if (hasLocalFile)
            {
                List<SophonChunk> diffChunks = BuildDiffChunks(currentAsset, targetAsset, urlPrefix, urlSuffix);
                operations.Add(GameServerAssetOperation.ModifyOrReplace(urlPrefix, urlSuffix, currentAsset, targetAsset,
                    diffChunks));
            }
            else
            {
                operations.Add(GameServerAssetOperation.Add(urlPrefix, urlSuffix, targetAsset));
            }
        }

        var targetNames = targetManifest.Assets.Select(asset => NormalizeAssetName(asset.AssetName))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var currentAsset in currentManifest.Assets)
        {
            if (!targetNames.Contains(NormalizeAssetName(currentAsset.AssetName)))
            {
                operations.Add(GameServerAssetOperation.Backup(currentAsset));
            }
        }

        return operations;
    }

    private static List<SophonChunk> BuildDiffChunks(AssetProperty currentAsset, AssetProperty targetAsset,
        string urlPrefix, string urlSuffix)
    {
        return targetAsset.AssetChunks
            .Where(chunk => currentAsset.AssetChunks.FirstOrDefault(candidate =>
                (candidate.ChunkDecompressedHashMd5 ?? string.Empty).Equals(
                    chunk.ChunkDecompressedHashMd5 ?? string.Empty, StringComparison.OrdinalIgnoreCase)) is null)
            .Select(chunk => new SophonChunk(urlPrefix, urlSuffix, chunk))
            .ToList();
    }

    private static string NormalizeAssetName(string? assetName)
    {
        string name = (assetName ?? string.Empty).Replace('\\', '/');
        return name.StartsWith(GameConstants.CN_DATA_DIR + "/", StringComparison.OrdinalIgnoreCase)
            ? GameConstants.OS_DATA_DIR + name[GameConstants.CN_DATA_DIR.Length..] : name;
    }

    private static void InitializeDuplicatedChunkNames(GameServerConversionContext context,
        IEnumerable<GameServerAssetOperation> operations)
    {
        IEnumerable<string> names = operations
            .SelectMany(operation => operation.Chunks)
            .Select(chunk => chunk.AssetChunk.ChunkName)
            .GroupBy(name => name)
            .Where(group => group.Skip(1).Any())
            .Select(group => group.Key);

        foreach (string name in names)
        {
            context.DuplicatedChunkNames.TryAdd(name, 0);
        }
    }

    #endregion

    #region 下载组装

    private async Task PrepareCacheFilesAsync(GameServerConversionContext context,
        List<GameServerAssetOperation> operations)
    {
        var toProcess = operations
            .Where(operation =>
                operation.Kind is GameServerAssetOperationKind.Add or GameServerAssetOperationKind.ModifyOrReplace)
            .ToList();

        if (toProcess.Count == 0)
        {
            return;
        }

        InitializeDuplicatedChunkNames(context, toProcess);
        Directory.CreateDirectory(context.ChunksFolder);

        var pending = new List<(GameServerAssetOperation Operation, List<SophonChunk> Chunks)>();
        foreach (var operation in toProcess)
        {
            context.Token.ThrowIfCancellationRequested();

            AssetProperty newAsset = operation.NewAsset!;
            string cacheFile = context.GetTargetFilePath(newAsset.AssetName);

            if (File.Exists(cacheFile) && new FileInfo(cacheFile).Length == newAsset.AssetSize)
            {
                string cacheMd5 = await HashUtility.Md5FileAsync(cacheFile, context.Token).ConfigureAwait(false);
                if (cacheMd5.Equals(newAsset.AssetHashMd5 ?? string.Empty, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                File.Delete(cacheFile);
            }

            string? cacheDirectory = Path.GetDirectoryName(cacheFile);
            ArgumentNullException.ThrowIfNull(cacheDirectory);
            Directory.CreateDirectory(cacheDirectory);

            pending.Add((operation, operation.Chunks.ToList()));
        }

        if (pending.Count == 0)
        {
            return;
        }

        string stage = "GameServer_StageDownloadChunks".GetLocalized();
        int totalChunks = pending.Sum(item => item.Chunks.Count);
        long totalBytes = pending.Sum(item => item.Chunks.Sum(chunk => chunk.AssetChunk.ChunkSize));

        var pendingChunkNames = pending
            .SelectMany(item => item.Chunks)
            .Select(chunk => chunk.AssetChunk.ChunkName)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        context.Progress.Report(GameServerConversionProgress.Reset(stage, totalChunks, totalBytes, pendingChunkNames));

        var counters = new DownloadCounters();

        foreach (var (operation, chunks) in pending)
        {
            context.Token.ThrowIfCancellationRequested();

            await DownloadChunksAsync(context, chunks, counters, totalChunks, totalBytes, stage).ConfigureAwait(false);

            AssetProperty newAsset = operation.NewAsset!;
            string cacheFile = context.GetTargetFilePath(newAsset.AssetName);

            async Task<bool> ValidAsync()
            {
                if (!File.Exists(cacheFile) || new FileInfo(cacheFile).Length != newAsset.AssetSize) return false;
                var md5 = await HashUtility.Md5FileAsync(cacheFile, context.Token).ConfigureAwait(false);
                return md5.Equals(newAsset.AssetHashMd5, StringComparison.OrdinalIgnoreCase);
            }

            if (await MergeAssetAsync(context, operation).ConfigureAwait(false) && await ValidAsync().ConfigureAwait(false))
                continue;

            // Locally modified files may no longer contain the blocks advertised by the source manifest.
            if (operation.OldAsset is not null && operation.DiffChunks.Count < newAsset.AssetChunks.Count)
            {
                context.Log($"本地分块无法复用，重新下载 {newAsset.AssetName}");
                var retry = GameServerAssetOperation.Add(operation.UrlPrefix, operation.UrlSuffix, newAsset);
                InitializeDuplicatedChunkNames(context, [retry]);
                var full = retry.Chunks.ToList();
                totalChunks += full.Count;
                totalBytes += full.Sum(chunk => chunk.AssetChunk.ChunkSize);
                var remaining = full.Concat(pending.SkipWhile(item => item.Operation != operation)
                    .Skip(1).SelectMany(item => item.Chunks)).Select(chunk => chunk.AssetChunk.ChunkName).Distinct().ToList();
                context.Progress.Report(GameServerConversionProgress.Reset(stage, totalChunks, totalBytes, remaining));
                await DownloadChunksAsync(context, full, counters, totalChunks, totalBytes, stage).ConfigureAwait(false);
                if (await MergeNewAssetAsync(context, newAsset).ConfigureAwait(false) && await ValidAsync().ConfigureAwait(false))
                    continue;
            }

            File.Delete(cacheFile);
            throw new InvalidDataException($"资源校验失败，已停止替换文件。{newAsset.AssetName}");
        }
    }

    private sealed class DownloadCounters
    {
        public long DoneChunks;
        public long DoneBytes;
    }

    private async Task DownloadChunksAsync(GameServerConversionContext context, IReadOnlyList<SophonChunk> chunks,
        DownloadCounters counters, int totalChunks, long totalBytes, string stage)
    {
        if (chunks.Count == 0)
        {
            return;
        }

        Action<long>? onBytesTransferred = context.DownloadMonitor is null ? null : context.DownloadMonitor.AddBytes;

        await Parallel.ForEachAsync(chunks, context.ParallelOptions, async (chunk, token) =>
        {
            await _chunkDownloader
                .DownloadChunkAsync(chunk, context.ChunksFolder, context.ChunkLocks, token, onBytesTransferred)
                .ConfigureAwait(false);

            long current = Interlocked.Increment(ref counters.DoneChunks);
            long bytes = Interlocked.Add(ref counters.DoneBytes, chunk.AssetChunk.ChunkSize);
            context.Progress.Report(new GameServerConversionProgress(stage, totalChunks, (int)current, totalBytes,
                bytes, chunk.AssetChunk.ChunkName));
        }).ConfigureAwait(false);
    }

    private Task<bool> MergeAssetAsync(GameServerConversionContext context, GameServerAssetOperation operation)
    {
        return operation.Kind switch
        {
            GameServerAssetOperationKind.Add => MergeNewAssetAsync(context, operation.NewAsset!),
            GameServerAssetOperationKind.ModifyOrReplace => MergeDiffAssetAsync(context, operation),
            _ => Task.FromResult(true),
        };
    }

    private async Task<bool> MergeNewAssetAsync(GameServerConversionContext context, AssetProperty asset)
    {
        string targetPath = context.GetTargetFilePath(asset.AssetName);
        string? targetDirectory = Path.GetDirectoryName(targetPath);
        ArgumentNullException.ThrowIfNull(targetDirectory);
        Directory.CreateDirectory(targetDirectory);

        int missingChunks = 0;

        using (SafeFileHandle fileHandle = File.OpenHandle(targetPath, FileMode.Create, FileAccess.Write,
                   FileShare.None, preallocationSize: asset.AssetSize))
        {
            await Parallel.ForEachAsync(asset.AssetChunks, context.ParallelOptions, async (chunk, token) =>
            {
                string chunkPath = Path.Combine(context.ChunksFolder, chunk.ChunkName);
                if (!File.Exists(chunkPath))
                {
                    Interlocked.Increment(ref missingChunks);
                    return;
                }

                using (await context.ChunkLocks.LockAsync(chunk.ChunkName, token).ConfigureAwait(false))
                {
                    byte[] buffer = new byte[ChunkDownloader.BufferSize];
                    long offset = chunk.ChunkOnFileOffset;

                    using (FileStream chunkFile = new(chunkPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        using var decompressor = new DecompressionStream(chunkFile);
                        while (true)
                        {
                            int read = await decompressor.ReadAsync(buffer, token).ConfigureAwait(false);
                            if (read <= 0)
                            {
                                break;
                            }

                            await RandomAccess.WriteAsync(fileHandle, buffer.AsMemory(0, read), offset, token)
                                .ConfigureAwait(false);
                            offset += read;
                        }
                    }
                }

                if (!context.DuplicatedChunkNames.ContainsKey(chunk.ChunkName))
                {
                    try
                    {
                        File.Delete(chunkPath);
                    }
                    catch
                    {
                    }
                }
            }).ConfigureAwait(false);
        }

        if (missingChunks > 0)
        {
            try
            {
                File.Delete(targetPath);
            }
            catch
            {
            }

            return false;
        }

        return true;
    }

    private async Task<bool> MergeDiffAssetAsync(GameServerConversionContext context,
        GameServerAssetOperation operation)
    {
        AssetProperty oldAsset = operation.OldAsset!;
        AssetProperty newAsset = operation.NewAsset!;

        string oldAssetPath = context.GetGameFilePath(oldAsset.AssetName);
        if (!File.Exists(oldAssetPath))
        {
            return false;
        }

        string targetPath = context.GetTargetFilePath(newAsset.AssetName);
        string? targetDirectory = Path.GetDirectoryName(targetPath);
        ArgumentNullException.ThrowIfNull(targetDirectory);
        Directory.CreateDirectory(targetDirectory);

        byte[] buffer = new byte[ChunkDownloader.BufferSize];

        using (var targetFile = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            targetFile.SetLength(newAsset.AssetSize);

            foreach (var chunk in newAsset.AssetChunks)
            {
                context.Token.ThrowIfCancellationRequested();
                targetFile.Seek(chunk.ChunkOnFileOffset, SeekOrigin.Begin);
                long remaining = chunk.ChunkSizeDecompressed;

                var oldChunk = oldAsset.AssetChunks.FirstOrDefault(candidate =>
                    (candidate.ChunkDecompressedHashMd5 ?? string.Empty).Equals(
                        chunk.ChunkDecompressedHashMd5 ?? string.Empty, StringComparison.OrdinalIgnoreCase));

                if (oldChunk is not null)
                {
                    using (var localFile =
                           new FileStream(oldAssetPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        localFile.Seek(oldChunk.ChunkOnFileOffset, SeekOrigin.Begin);
                        while (remaining > 0)
                        {
                            int read = await localFile
                                .ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), context.Token)
                                .ConfigureAwait(false);
                            if (read <= 0)
                            {
                                break;
                            }

                            await targetFile.WriteAsync(buffer.AsMemory(0, read), context.Token).ConfigureAwait(false);
                            remaining -= read;
                        }
                    }
                }
                else
                {
                    string chunkPath = Path.Combine(context.ChunksFolder, chunk.ChunkName);
                    if (!File.Exists(chunkPath))
                    {
                        try
                        {
                            File.Delete(targetPath);
                        }
                        catch
                        {
                        }

                        return false;
                    }

                    using (await context.ChunkLocks.LockAsync(chunk.ChunkName, context.Token).ConfigureAwait(false))
                    {
                        using (FileStream chunkFile = new(chunkPath, FileMode.Open, FileAccess.Read,
                                   FileShare.ReadWrite))
                        {
                            using var decompressor = new DecompressionStream(chunkFile);
                            while (remaining > 0)
                            {
                                int read = await decompressor
                                    .ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)),
                                        context.Token).ConfigureAwait(false);
                                if (read <= 0)
                                {
                                    break;
                                }

                                await targetFile.WriteAsync(buffer.AsMemory(0, read), context.Token)
                                    .ConfigureAwait(false);
                                remaining -= read;
                            }
                        }
                    }

                    if (!context.DuplicatedChunkNames.ContainsKey(chunk.ChunkName))
                    {
                        try
                        {
                            File.Delete(chunkPath);
                        }
                        catch
                        {
                        }
                    }
                }
            }
        }

        return true;
    }

    #endregion

    #region 落盘替换

    private async Task ReplaceGameResourceAsync(GameServerConversionContext context,
        List<GameServerAssetOperation> operations, GameServerScheme targetScheme)
    {
        string from = context.GetGameFilePath(context.FromDataFolderName);
        string to = context.GetGameFilePath(context.ToDataFolderName);
        string oldExe = context.GetGameFilePath(context.CurrentScheme.IsOversea ? GameConstants.OS_EXE : GameConstants.CN_EXE);
        string newExe = context.GetGameFilePath(targetScheme.IsOversea ? GameConstants.OS_EXE : GameConstants.CN_EXE);
        using var transaction = new GameServerFileTransaction(context.GameDir);
        bool renamed = false;
        string OriginalPath(AssetProperty asset)
        {
            string name = asset.AssetName.Replace('\\', '/');
            string prefix = context.FromDataFolderName + "/";
            return context.GetGameFilePath(name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                ? context.ToDataFolderName + "/" + name[prefix.Length..] : name);
        }

        void ReplaceClient()
        {
            context.Token.ThrowIfCancellationRequested();
            if (!File.Exists(oldExe) || !Directory.Exists(from) || Directory.Exists(to) || File.Exists(newExe))
                throw new IOException("客户端目录已变化，请检查游戏路径后重试。");

            // A single rename preserves shared assets, voice packs and user files without copying the game.
            Directory.Move(from, to);
            renamed = true;
            int done = 0;
            foreach (var op in operations)
            {
                context.Token.ThrowIfCancellationRequested();
                if (op.NewAsset is { } asset)
                    transaction.Install(context.GetTargetFilePath(asset.AssetName), context.GetGameFilePath(asset.AssetName));
                else if (op.OldAsset is { } old)
                    transaction.Remove(OriginalPath(old));

                context.Progress.Report(new GameServerConversionProgress(
                    string.Format("GameServer_ReplacingFile".GetLocalized(), ++done, operations.Count,
                        op.NewAsset?.AssetName ?? op.OldAsset!.AssetName), operations.Count, done, 0, 0, null));
            }
            context.Token.ThrowIfCancellationRequested();
        }

        void Commit()
        {
            context.Token.ThrowIfCancellationRequested();
            if (File.Exists(oldExe) || !File.Exists(newExe) || !Directory.Exists(to))
                throw new InvalidDataException("转换后的客户端文件不完整。");
            _configurationService.ApplyScheme(context.GameDir, targetScheme);
        }

        try
        {
            await _gameChannelSdkService.ConvertClientAsync(context.GameDir, targetScheme, ReplaceClient,
                Commit, context.Log, context.Token,
                context.DownloadMonitor is null ? null : context.DownloadMonitor.AddBytes).ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            try
            {
                try { transaction.Rollback(); }
                finally { if (renamed) Directory.Move(to, from); }
            }
            catch (Exception rollbackFailure)
            {
                throw new AggregateException("转换失败，未能完整还原游戏文件。", failure, rollbackFailure);
            }
            throw;
        }

        foreach (var op in operations)
        {
            if (op.OldAsset is not { } old) continue;
            try { transaction.CacheOriginal(OriginalPath(old), context.GetBackupFilePath(old.AssetName)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                context.Log($"未能缓存原渠道文件 {old.AssetName}，切回时将重新下载。");
            }
        }
    }

    private static void MovePreparedFilesToGame(GameServerConversionContext context,
        IEnumerable<GameServerAssetOperation> operations)
    {
        foreach (var operation in operations)
        {
            context.Token.ThrowIfCancellationRequested();
            string name = operation.NewAsset!.AssetName;
            string destination = context.GetGameFilePath(name);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Move(context.GetTargetFilePath(name), destination, true);
        }
    }

    #endregion

    #region 校验

    private async Task<List<AssetProperty>> VerifyAssetsAsync(GameServerConversionContext context,
        SophonManifestProto manifest)
    {
        var brokenAssets = new ConcurrentBag<AssetProperty>();
        int totalAssets = manifest.Assets.Count;
        int doneAssets = 0;
        string stage = "GameServer_StageVerify".GetLocalized();

        await Parallel.ForEachAsync(manifest.Assets, context.ParallelOptions, async (asset, token) =>
        {
            token.ThrowIfCancellationRequested();

            string assetPath = context.GetGameFilePath(asset.AssetName);
            var file = new FileInfo(assetPath);
            bool isBroken = !file.Exists || file.Length != asset.AssetSize;

            if (!isBroken)
            {
                try
                {
                    using SafeFileHandle fileHandle = File.OpenHandle(assetPath, FileMode.Open, FileAccess.Read,
                        FileShare.ReadWrite, FileOptions.RandomAccess);

                    foreach (var chunk in asset.AssetChunks)
                    {
                        token.ThrowIfCancellationRequested();

                        byte[] buffer = new byte[checked((int)chunk.ChunkSizeDecompressed)];
                        await ReadExactlyAsync(fileHandle, buffer, chunk.ChunkOnFileOffset, token)
                            .ConfigureAwait(false);

                        string actualMd5 = HashUtility.Md5Bytes(buffer);
                        if (!actualMd5.Equals(chunk.ChunkDecompressedHashMd5 ?? string.Empty,
                                StringComparison.OrdinalIgnoreCase))
                        {
                            isBroken = true;
                            break;
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or EndOfStreamException or ArgumentException
                                               or OverflowException or UnauthorizedAccessException)
                {
                    isBroken = true;
                }
            }

            if (isBroken)
            {
                brokenAssets.Add(asset);
            }

            int current = Interlocked.Increment(ref doneAssets);
            if (current % 100 == 0 || current == totalAssets)
            {
                context.Progress.Report(new GameServerConversionProgress(
                    string.Format("GameServer_VerifyProgress".GetLocalized(), current, totalAssets),
                    totalAssets, current, 0, 0, null));
            }
        }).ConfigureAwait(false);

        return brokenAssets.ToList();
    }

    private static async Task ReadExactlyAsync(SafeFileHandle handle, Memory<byte> buffer, long offset,
        CancellationToken token)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int read = await RandomAccess.ReadAsync(handle, buffer[total..], offset + total, token)
                .ConfigureAwait(false);
            if (read <= 0)
            {
                throw new EndOfStreamException("GameServer_UnexpectedEof".GetLocalized());
            }

            total += read;
        }
    }

    #endregion

    #region 辅助

    private static void EnsureDirectoryPermissions(string gameDir)
    {
        try
        {
            Directory.CreateDirectory(gameDir);
            string tempFilePath = Path.Combine(gameDir, $"{Guid.NewGuid():N}.tmp");
            string movedFilePath = Path.Combine(gameDir, $"{Guid.NewGuid():N}.tmp");

            using (SafeFileHandle handle = File.OpenHandle(tempFilePath, FileMode.CreateNew, FileAccess.ReadWrite,
                       FileShare.None, preallocationSize: 32 * 1024))
            {
                RandomAccess.Write(handle, "GAME DIRECTORY PERMISSION CHECK"u8, 0);
                RandomAccess.FlushToDisk(handle);
            }

            File.Move(tempFilePath, movedFilePath);
            File.Delete(movedFilePath);
        }
        catch (Exception ex)
        {
            throw new UnauthorizedAccessException(
                string.Format("GameServer_InsufficientPermission".GetLocalized(), ex.Message), ex);
        }
    }

    private void CleanupChunksFolder(GameServerConversionContext context)
    {
        try
        {
            if (Directory.Exists(context.ChunksFolder))
            {
                Directory.Delete(context.ChunksFolder, true);
            }
        }
        catch (Exception ex)
        {
            context.Log(string.Format("GameServer_ChunkCleanupFailed".GetLocalized(), ex.Message));
        }
    }

    #endregion
}
