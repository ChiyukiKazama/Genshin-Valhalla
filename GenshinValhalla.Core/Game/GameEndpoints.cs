namespace GenshinValhalla.Constants;
internal static class ApiEndpoints
{
        public const string HypCnApi = "https://hyp-api.mihoyo.com/hyp/hyp-connect/api";
        public const string SophonCnApi = "https://downloader-api.mihoyo.com/downloader/sophon_chunk/api";
        public const string HypOsApi = "https://sg-hyp-api.hoyoverse.com/hyp/hyp-connect/api";
        public const string SophonOsApi = "https://sg-downloader-api.hoyoverse.com/downloader/sophon_chunk/api";

        public const string HypGetGameBranchesEndpoint = "getGameBranches";
        public const string HypGetGameChannelSdksEndpoint = "getGameChannelSDKs";
        public const string HypGetGameDeprecatedFileConfigsEndpoint = "getGameDeprecatedFileConfigs";
        public const string SophonGetBuildEndpoint = "getBuild";
        public const string SophonGetPatchBuildEndpoint = "getPatchBuild";

        public static string BuildHypChannelIndexUrl(string hypApi, string endpoint, int channel, string gameId,
            string launcherId, int subChannel) =>
            $"{hypApi}/{endpoint}?channel={channel}&game_ids[]={gameId}&launcher_id={launcherId}&sub_channel={subChannel}";

        public static string BuildHypGameBranchesUrl(string hypApi, string launcherId, string gameId) =>
            $"{hypApi}/{HypGetGameBranchesEndpoint}?launcher_id={launcherId}&game_ids[]={gameId}";

        public static string BuildSophonBuildUrl(string sophonApi, string branchName, string packageId,
            string password, string? tag = null) =>
            tag == null
                ? $"{sophonApi}/{SophonGetBuildEndpoint}?branch={Uri.EscapeDataString(branchName)}&package_id={Uri.EscapeDataString(packageId)}&password={Uri.EscapeDataString(password)}"
                : $"{sophonApi}/{SophonGetBuildEndpoint}?branch={Uri.EscapeDataString(branchName)}&package_id={Uri.EscapeDataString(packageId)}&password={Uri.EscapeDataString(password)}&tag={Uri.EscapeDataString(tag)}";

        public static string BuildSophonPatchBuildUrl(string sophonApi) =>
            $"{sophonApi}/{SophonGetPatchBuildEndpoint}";
}
