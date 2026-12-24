/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using GenshinValhalla.Constants;
using GenshinValhalla.Helpers;
using GenshinValhalla.Models.GameServer;
using GenshinValhalla.Protobuf;

namespace GenshinValhalla.Services.GameServer;

public sealed partial class GameUpdateService
{
    private sealed record TargetManifest(SophonBranchInfo Source, SophonManifestProto Data);

    private sealed record Downloads(SophonDecodedPatchBuild? PatchBuild, List<SophonPatchAsset> Patches,
        List<GameUpdateAssetOperation> Operations, List<TargetManifest> Targets)
    {
        public Dictionary<string, long> Blocks { get; } = GetDownloadBlocks(Patches, Operations);
    }

    internal static HashSet<string> InstalledFields(string gameDir, GameServerScheme scheme)
    {
        var installed = new GameServerConfigurationService().TryDetectCurrentScheme(gameDir) ?? scheme;
        string data = Path.Combine(gameDir, installed.IsOversea ? GameConstants.OS_DATA_DIR : GameConstants.CN_DATA_DIR);
        var voices = GetInstalledVoiceFolders(Path.Combine(data, "StreamingAssets", "AudioAssets"),
            Path.Combine(data, "Persistent", "AudioAssets"));
        var fields = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "game" };
        fields.UnionWith(voices.Keys);
        foreach (var (folder, field) in VoiceLanguages)
        {
            if (File.Exists(Path.Combine(gameDir, $"Audio_{folder}_pkg_version")))
                fields.Add(field);
        }

        return fields;
    }

    // All entry points must select the same depots, including when the patch API is unavailable.
    private async Task<Downloads> ResolveDownloadsAsync(GameUpdateContext context, string localVersion,
        SophonBranchPayload branch, HashSet<string> fields, bool predownload, bool install)
    {
        var token = context.Token;
        var patch = await TryDecodePatchBuildAsync(context.Scheme, branch, localVersion, fields, token)
            .ConfigureAwait(false);
        List<SophonPatchAsset> patches = patch is null ? [] : EnumeratePatchAssets(patch);
        if (patches.Count > 0 && !install)
            return new Downloads(patch, patches, [], []);

        string[] languages = fields.Where(field => field != "game").ToArray();
        var sources = await _sophonBuildClient
            .GetUpdateSourcesAsync(context.Scheme, predownload, branch, languages, token).ConfigureAwait(false);
        sources.Languages.Add("game", sources.Game);

        var targets = new List<TargetManifest>();
        var operations = new List<GameUpdateAssetOperation>();
        Dictionary<string, SophonBranchInfo>? previous = null;
        if (patches.Count == 0)
        {
            try
            {
                var old = await _sophonBuildClient
                    .GetBranchManifestSourcesByTagAsync(context.Scheme, localVersion, languages, token)
                    .ConfigureAwait(false);
                previous = old.Languages;
                previous.Add("game", old.Game);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                context.Log(string.Format("GameUpdate_LocalManifestUnavailable".GetLocalized(), ex.Message));
            }
        }

        foreach (var (field, source) in sources.Languages)
        {
            SophonManifestProto target = await _sophonBuildClient.DownloadManifestAsync(source, token)
                .ConfigureAwait(false);
            if (install) targets.Add(new TargetManifest(source, target));
            if (patches.Count > 0) continue;

            if (previous != null && previous.TryGetValue(field, out var oldSource))
            {
                try
                {
                    var local = await _sophonBuildClient.DownloadManifestAsync(oldSource, token).ConfigureAwait(false);
                    operations.AddRange(BuildDiffOperations(local, target, source.ChunkPrefix, source.ChunkSuffix));
                    continue;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    context.Log(string.Format("GameUpdate_LocalManifestUnavailable".GetLocalized(), ex.Message));
                }
            }

            var broken = await VerifyAssetsAsync(context, target).ConfigureAwait(false);
            operations.AddRange(broken.Select(asset =>
                GameUpdateAssetOperation.Add(source.ChunkPrefix, source.ChunkSuffix, asset)));
        }

        return new Downloads(patch, patches, operations, targets);
    }

    // Cache only expected block metadata. Completion always reflects the files currently on disk.
    internal sealed record ExpectedBlocks(string Directory, GameServerKind Kind, string Local, Version Target,
        HashSet<string> Fields, string CacheDirectory, Dictionary<string, long> Blocks, DateTimeOffset CheckedAt);

    internal static bool HasCachedPreview(string gameDir, GameServerScheme scheme, ExpectedBlocks expected, CancellationToken token)
    {
        if (!StringComparer.OrdinalIgnoreCase.Equals(gameDir, expected.Directory) || expected.Kind != scheme.Kind ||
            new GameServerConfigurationService().TryGetGameVersion(gameDir) != expected.Local ||
            expected.Fields == null || expected.Blocks == null ||
            !expected.Fields.SetEquals(InstalledFields(gameDir, scheme))) return false;
        if (!StringComparer.OrdinalIgnoreCase.Equals(expected.CacheDirectory, Path.Combine(gameDir, GameChunkCache.Chunks)) &&
            !StringComparer.OrdinalIgnoreCase.Equals(expected.CacheDirectory, Path.Combine(gameDir, GameChunkCache.Patches)))
            return false;
        return GameChunkCache.HasAllBlocks(expected.CacheDirectory, expected.Blocks, token);
    }
}
