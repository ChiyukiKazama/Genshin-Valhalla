namespace GenshinValhalla.Services.GameServer;

public sealed partial class GameUpdateService
{
    internal static IReadOnlyList<(string Directory, string MatchingField)> VoiceLanguages { get; } =
    [
        ("Chinese", "zh-cn"),
        ("English(US)", "en-us"),
        ("Japanese", "ja-jp"),
        ("Korean", "ko-kr")
    ];

    private static Dictionary<string, string> GetInstalledVoiceFolders(string audioDir, string persistentAudioDir)
    {
        var folders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (folder, matchingField) in VoiceLanguages)
        {
            string streaming = Path.Combine(audioDir, folder);
            string persistent = Path.Combine(persistentAudioDir, folder);
            ValidateExistingDirectoryChain(streaming);
            ValidateExistingDirectoryChain(persistent);
            if (HasVoicePackages(streaming) || HasVoicePackages(persistent))
            {
                folders.Add(matchingField, folder);
            }
        }
        return folders;

        static bool HasVoicePackages(string path) =>
            Directory.Exists(path) && Directory.EnumerateFiles(path, "*.pck").Any();
    }

    private static void ValidateExistingDirectoryChain(string directory)
    {
        for (DirectoryInfo? current = new(directory); current is not null; current = current.Parent)
        {
            if (current.Exists && current.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("语音路径包含重解析点");
        }
    }
}
