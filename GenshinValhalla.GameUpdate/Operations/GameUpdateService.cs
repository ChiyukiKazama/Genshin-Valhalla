/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using GenshinValhalla.Helpers;
using GenshinValhalla.Models.GameServer;
using GenshinValhalla.Protobuf;

namespace GenshinValhalla.Services.GameServer;

public sealed partial class GameUpdateService
{
    private const long TempFileMarginBytes = 1024L * 1024L * 1024L;

    private readonly SophonBuildClient _sophonBuildClient;
    private readonly ChunkDownloader _chunkDownloader;
    private readonly GameServerConfigurationService _configurationService;
    private readonly GameChannelSdkService _gameChannelSdkService;

    internal static bool IsUpgrade(string tag, string? localVersion)
    {
        var target = SophonBuildClient.ParseGameVersion(tag) ?? throw new InvalidDataException("无效的官方目标版本");
        if (string.IsNullOrWhiteSpace(localVersion)) return true;
        var current = SophonBuildClient.ParseGameVersion(localVersion) ?? throw new InvalidDataException("无效的本地版本");
        return target > current;
    }

    public GameUpdateService(SophonBuildClient sophonBuildClient, ChunkDownloader chunkDownloader,
        GameServerConfigurationService configurationService, GameChannelSdkService gameChannelSdkService)
    {
        _sophonBuildClient = sophonBuildClient;
        _chunkDownloader = chunkDownloader;
        _configurationService = configurationService;
        _gameChannelSdkService = gameChannelSdkService;
    }

    #region 公开入口

    public async Task<GameUpdateResult> PredownloadAsync(string gameDir, GameServerScheme currentScheme,
        IProgress<GameServerConversionProgress> progress, Action<string> log, CancellationToken token = default,
        GameServerDownloadMonitor? downloadMonitor = null, Func<GameUpdatePlan, Task<bool>>? confirmAsync = null)
    {
        ArgumentNullException.ThrowIfNull(currentScheme);

        using var lease = await GameServerOperation.EnterAsync(gameDir, token, requireClosed: false,
                access: GameDirectoryAccess.ChunkCache)
            .ConfigureAwait(false);
        EnsureDirectoryPermissions(gameDir);

        var context = new GameUpdateContext(gameDir, currentScheme, progress, log, token, downloadMonitor);
        string? localVersion = _configurationService.TryGetGameVersion(gameDir);
        if (string.IsNullOrEmpty(localVersion))
        {
            log("GameUpdate_UnknownLocalVersion".GetLocalized());
            return GameUpdateResult.Failed;
        }

        log("GameServer_StageFetchBranches".GetLocalized());
        SophonBranchPayload preBranch = await _sophonBuildClient.GetPredownloadAsync(currentScheme, token)
            .ConfigureAwait(false);
        if (!IsUpgrade(preBranch.Tag, localVersion))
        {
            log("GameUpdate_NoPredownloadNeeded".GetLocalized());
            return GameUpdateResult.NothingToDo;
        }

        log("GameServer_StageDecodeManifests".GetLocalized());
        var fields = InstalledFields(gameDir, currentScheme);
        var downloads = await ResolveDownloadsAsync(context, localVersion, preBranch, fields,
            predownload: true, install: false).ConfigureAwait(false);
        if (downloads.Patches.Count > 0) context = context.ForPatches();
        var blocks = downloads.Blocks;
        if (blocks.Count == 0)
        {
            log("GameUpdate_NoPredownloadNeeded".GetLocalized());
            return GameUpdateResult.NothingToDo;
        }

        ChunkCacheScan scan = await ScanChunkCacheAsync(context, blocks).ConfigureAwait(false);
        bool needsDownload = scan.PendingBytes > 0;

        if (needsDownload)
        {
            EnsureFreeSpace(context, scan.PendingBytes);
        }

        var plan = new GameUpdatePlan(GameUpdateOperationKind.Predownload, preBranch.Tag, scan.PendingBytes,
            scan.TotalBytes, downloads.Patches.Count > 0);
        if (needsDownload && confirmAsync is not null && !await confirmAsync(plan).ConfigureAwait(false))
        {
            log("AdvancedServerSwitch_Cancelled".GetLocalized());
            return GameUpdateResult.Cancelled;
        }

        log(string.Format("GameUpdate_PlanSummary".GetLocalized(), ToSizeString(scan.PendingBytes), preBranch.Tag));

        if (needsDownload)
        {
            if (downloads.Patches.Count > 0)
            {
                await PredownloadPatchesAsync(context, downloads.Patches, scan).ConfigureAwait(false);
            }
            else
            {
                await DownloadOperationChunksAsync(context, downloads.Operations,
                    "GameServer_StageDownloadChunks".GetLocalized(), scan).ConfigureAwait(false);
            }
        }

        token.ThrowIfCancellationRequested();
        if (!GameChunkCache.HasAllBlocks(context.ChunksDir, blocks, token))
            throw new IOException("GameUpdate_IncompletePatchData".GetLocalized());
        if (SophonBuildClient.ParseGameVersion(preBranch.Tag) is { } target)
            Storage.Write("preview.json", new ExpectedBlocks(gameDir, currentScheme.Kind, localVersion, target, fields,
                context.ChunksDir, blocks, DateTimeOffset.UtcNow));
        log("GameUpdate_PredownloadDone".GetLocalized());

        return GameUpdateResult.Completed;
    }

    public async Task<GameUpdateResult> UpdateAsync(string gameDir, GameServerScheme currentScheme,
        GameServerScheme? previewScheme, IProgress<GameServerConversionProgress> progress, Action<string> log,
        Func<GameUpdatePlan, Task<bool>> confirmAsync, CancellationToken token = default,
        GameServerDownloadMonitor? downloadMonitor = null)
    {
        ArgumentNullException.ThrowIfNull(currentScheme);
        ArgumentNullException.ThrowIfNull(confirmAsync);

        using var lease = await GameServerOperation.EnterAsync(gameDir, token, requireClosed: true)
            .ConfigureAwait(false);
        EnsureDirectoryPermissions(gameDir);

        var context = new GameUpdateContext(gameDir, currentScheme, progress, log, token, downloadMonitor);
        string? localVersion = _configurationService.TryGetGameVersion(gameDir);
        if (string.IsNullOrEmpty(localVersion))
        {
            log("GameUpdate_UnknownLocalVersion".GetLocalized());
            return GameUpdateResult.Failed;
        }

        log("GameServer_StageFetchBranches".GetLocalized());
        var (targetBranch, release) = await _sophonBuildClient
            .GetUpdateTargetAsync(currentScheme, localVersion, previewScheme != null, token).ConfigureAwait(false);
        if (targetBranch == null)
        {
            log("GameUpdate_AlreadyLatest".GetLocalized());
            return GameUpdateResult.NothingToDo;
        }

        var target = SophonBuildClient.ParseGameVersion(targetBranch.Tag)
            ?? throw new InvalidDataException("无效的官方目标版本");
        bool early = target > release;
        if (early && previewScheme?.IsOversea != currentScheme.IsOversea)
            throw new InvalidOperationException("预下载目标与当前客户端区服不同，请先选回本服或转换客户端。");

        log("GameServer_StageDecodeManifests".GetLocalized());
        var downloads = await ResolveDownloadsAsync(context, localVersion, targetBranch,
            InstalledFields(gameDir, currentScheme), early, install: true).ConfigureAwait(false);
        var patchAssets = downloads.Patches;
        var operations = downloads.Operations;
        // Full-manifest repairs always use ordinary chunks, even after a differential update.
        var downloadContext = patchAssets.Count > 0 ? context.ForPatches() : context;
        var scan = await ScanChunkCacheAsync(downloadContext, downloads.Blocks).ConfigureAwait(false);
        long downloadTotalBytes = scan.PendingBytes;
        long installTotalBytes = patchAssets.Count > 0
            ? patchAssets.Sum(asset => asset.FileData.FileSize)
            : operations.Where(operation => operation.Kind != GameUpdateAssetOperationKind.Delete)
                .Sum(operation => operation.NewAsset!.AssetSize);
        EnsureFreeSpace(context, downloadTotalBytes, installTotalBytes);

        var plan = new GameUpdatePlan(
            early ? GameUpdateOperationKind.ApplyPredownload : GameUpdateOperationKind.Update,
            targetBranch.Tag, downloadTotalBytes, installTotalBytes, patchAssets.Count > 0, release);
        if (!await confirmAsync(plan).ConfigureAwait(false))
        {
            log("AdvancedServerSwitch_Cancelled".GetLocalized());
            return GameUpdateResult.Cancelled;
        }

        await GameServerOperation.EnsureGameClosedAsync().ConfigureAwait(false);
        log(string.Format("GameUpdate_PlanSummary".GetLocalized(), ToSizeString(downloadTotalBytes), targetBranch.Tag));

        if (patchAssets.Count > 0)
        {
            log("GameUpdate_StageApplyPatches".GetLocalized());
            await InstallOrPatchAssetsAsync(downloadContext, patchAssets).ConfigureAwait(false);
            DeletePatchDeprecatedFiles(context, downloads.PatchBuild!);
        }
        else
        {
            await UpdateDiffAssetsAsync(context, operations, scan).ConfigureAwait(false);
        }

        await _gameChannelSdkService.EnsureSdkAndDeprecatedFilesAsync(gameDir, currentScheme, log, token,
            downloadMonitor is null ? null : downloadMonitor.AddBytes).ConfigureAwait(false);

        log("GameServer_StageVerify".GetLocalized());
        foreach (var (source, manifest) in downloads.Targets)
        {
            List<AssetProperty> brokenAssets = await VerifyAssetsAsync(context, manifest).ConfigureAwait(false);
            if (brokenAssets.Count == 0) continue;

            log(string.Format("GameServer_RepairFound".GetLocalized(), brokenAssets.Count));
            var repairOperations = brokenAssets
                .Select(asset => GameUpdateAssetOperation.Add(source.ChunkPrefix, source.ChunkSuffix, asset))
                .ToList();
            await UpdateDiffAssetsAsync(context, repairOperations).ConfigureAwait(false);
            brokenAssets = await VerifyAssetsAsync(context, manifest).ConfigureAwait(false);
            if (brokenAssets.Count > 0)
            {
                log(string.Format("GameUpdate_RepairFailed".GetLocalized(), brokenAssets.Count));
                return GameUpdateResult.Failed;
            }
            log("GameServer_RepairDone".GetLocalized());
        }
        log("GameServer_VerifyOk".GetLocalized());

        token.ThrowIfCancellationRequested();
        WriteGameVersion(gameDir, targetBranch.Tag);

        log("GameServer_StageCleanup".GetLocalized());
        try
        {
            if (patchAssets.Count > 0)
                GameChunkCache.DeleteUsed(downloadContext.ChunksDir, downloadContext.ValidatedChunks.Keys);
            if (!context.ValidatedChunks.IsEmpty)
                GameChunkCache.DeleteUsed(context.ChunksDir, context.ValidatedChunks.Keys);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log(string.Format("GameServer_ChunkCleanupFailed".GetLocalized(), ex.Message));
        }

        return GameUpdateResult.Completed;
    }

    #endregion
}
