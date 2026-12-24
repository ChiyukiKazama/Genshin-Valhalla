/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using GenshinValhalla.Services;

namespace GenshinValhalla.ViewModels;

// Read-only snapshot for the home shortcut and the two version labels in game settings.
internal sealed record HomePredownloadOffer(string Latest, string Description, Operation? Action = null,
    Version? Target = null, bool CrossRegion = false)
{
    private static string Unknown => LocalText.Label("尚未检查官方版本");

    public static HomePredownloadOffer Read(string dir, int region, CancellationToken token = default)
    {
        if (!Directory.Exists(dir)) return new(Unknown, "尚未选择游戏目录");
        dir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
        var config = new GameServerConfigurationService();
        var installed = config.TryDetectCurrentScheme(dir);
        var local = SophonBuildClient.ParseGameVersion(config.TryGetGameVersion(dir));
        if (installed == null || local == null) return new(Unknown, LocalText.Label("预下载未检查"));

        var scheme = Maintenance.Preview(installed, region);
        var main = BranchVersions.Last(installed);
        var versions = scheme == installed ? main : BranchVersions.Last(scheme);
        var latest = main == null ? Unknown : $"{main.Release.ToString(3)} · {main.CheckedAt.LocalDateTime:g}";
        var preview = versions?.Predownload;
        if (preview is not { Build: >= 0 } || preview <= local || preview <= versions?.Release) preview = null;

        // A downloaded package remains actionable when the same version becomes the official release.
        string Label(Version target, string state) =>
            $"{LocalText.Label("预下载")} {target.ToString(3)} · {LocalText.Label(state)}";
        if (versions != null && versions.Release <= local && preview == null)
            return new(latest, LocalText.Label("当前无可用预下载"));
        var cached = Storage.Read<GameUpdateService.ExpectedBlocks>("preview.json");
        if (cached is { Target.Build: >= 0 } && cached.Target > local && cached.Kind == scheme.Kind &&
            (versions == null || cached.Target == versions.Release || cached.Target == preview) &&
            GameUpdateService.HasCachedPreview(dir, scheme, cached, token))
        {
            return new(latest, Label(cached.Target,"缓存齐全"), Operation.Merge,
                cached.Target, installed.IsOversea != scheme.IsOversea);
        }
        if (preview != null)
            return new(latest, Label(preview,"可下载"), Operation.Predownload, preview);
        return new(latest, LocalText.Label(versions == null ? "预下载未检查" : "当前无可用预下载"));
    }
}
