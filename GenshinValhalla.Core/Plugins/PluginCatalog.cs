using System.Text;

namespace GenshinValhalla.Services;

internal sealed record LocalPlugin(string Id, string Name, string Config, bool Enabled, string[] Files, string? Rule)
{
    public void SetEnabled(bool enabled)
    {
        if (enabled == Enabled) return;
        File.Move(Config, enabled ? Config[..^9] : Config + ".disabled");
    }
}

internal static class PluginCatalog
{
    private static void CheckDirectory(string root)
    {
        if (File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("插件目录包含链接，请移除后重试");
    }

    private static IEnumerable<string> Scan(string root)
    {
        CheckDirectory(root);
        foreach (var file in Directory.EnumerateFiles(root))
        {
            var name = Path.GetFileName(file).ToLowerInvariant();
            if (name is "config.ini" or "config.ini.disabled") yield return file;
        }
        foreach (var folder in Directory.EnumerateDirectories(root))
            foreach (var path in Scan(folder)) yield return path;
    }

    internal static LocalPlugin Parse(string path, string root)
    {
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("配置文件不能是链接");
        var dir = Path.GetDirectoryName(path)!;
        var info = new IniFile(path).ReadAll().GetValueOrDefault("General") ?? [];
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in File.ReadLines(path, new UTF8Encoding(false, true)))
        {
            var parts = line.Split('=', 2);
            if (parts.Length != 2 || !parts[0].Trim(' ', '\t', '"', '\'').Equals("File", StringComparison.OrdinalIgnoreCase)) continue;
            string file = parts[1].Trim(' ', '\t', '"', '\'');
            if (file.Length == 0) continue;
            if (!file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || file != Path.GetFileName(file) || file.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new InvalidDataException($"插件文件必须是同目录 DLL · {file}");
            files.Add(Path.Combine(dir, file));
        }
        string? rule = new[] { "GameVersion", "SupportedGameVersions", "GameVersions", "游戏版本", "支持游戏版本" }
            .Select(k => info.GetValueOrDefault(k)).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
        return new(Path.GetRelativePath(root,dir), info.GetValueOrDefault("Name") ?? Path.GetFileName(dir), path,
            path.EndsWith(".ini", StringComparison.OrdinalIgnoreCase), files.ToArray(), rule);
    }

    // Home presets only need the bundled plugin, even if an unrelated plugin cannot be parsed.
    internal static LocalPlugin ReadMain(string root)
    {
        var dir=Path.Combine(root,"Main");
        if (!Directory.Exists(dir)) throw new IOException("请先安装主插件。");
        CheckDirectory(root);
        CheckDirectory(dir);
        var path=Path.Combine(dir,"config.ini");
        bool enabled=File.Exists(path), disabled=File.Exists(path+".disabled");
        if (enabled && disabled) throw new IOException("同一插件同时存在启用和禁用配置，请检查 Plugins");
        if (!enabled && !disabled) throw new IOException("请先安装主插件。");
        return Parse(enabled ? path : path+".disabled",root);
    }

    private static void CheckUniqueConfigs(IEnumerable<LocalPlugin> plugins)
    {
        if (plugins.GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
            throw new IOException("同一插件同时存在启用和禁用配置，请仅保留其中一份");
    }

    public static List<LocalPlugin> Read(LocalProfile profile) => Read(profile, AppPaths.Plugins);

    internal static List<LocalPlugin> Read(LocalProfile profile, string library)
    {
        var root = Directory.CreateDirectory(library).FullName;
        var list = Scan(root).Select(p => Parse(p, root)).ToList();
        CheckUniqueConfigs(list);
        return list.OrderBy(p => profile.Order.IndexOf(p.Id) is int i && i >= 0 ? i : int.MaxValue).ThenBy(p => p.Id).ToList();
    }

    internal static async Task PrepareForLaunchAsync(LocalProfile profile, string library, string? gameVersion)
    {
        var enabled = Read(profile,library).Where(p => p.Enabled).ToList();
        if (enabled.Count == 0) throw new InvalidOperationException("请先启用插件，或使用普通启动");
        await VerifyAsync(enabled,gameVersion,profile.ConflictScope,profile.IgnorePluginGameVersion);
    }

    public static string[] Conflicts(IEnumerable<LocalPlugin> plugins,int scope)
    {
        if (scope==2) return [];
        return plugins.Where(p=>p.Enabled).SelectMany(p=>p.Files.Select(file=>(p.Id,File:Path.GetFileName(file))))
            .Where(x=>scope!=1 || x.File.Equals("MainPlugin.dll",StringComparison.OrdinalIgnoreCase))
            .GroupBy(x=>x.File,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()>1)
            .Select(g=>g.Key+" · "+string.Join("、",g.Select(x=>x.Id))).ToArray();
    }

    public static async Task VerifyAsync(List<LocalPlugin> plugins, string? gameVersion, int conflictScope,
        bool ignorePluginGameVersion=false)
    {
        var conflicts=Conflicts(plugins,conflictScope);
        if (conflicts.Length>0)
            throw new IOException("存在同名插件，请先禁用其中一个版本。\n"+string.Join("\n",conflicts));
        foreach (var plugin in plugins)
        {
            if (!ignorePluginGameVersion && plugin.Rule is { } rule && (!PluginGameVersionRequirement.TryParse(rule, out var req, out _)
                || !req!.IsSatisfiedByGameVersion(gameVersion)))
                throw new InvalidOperationException($"{plugin.Name} 需要游戏版本 {rule}，当前 {gameVersion ?? "未知"}");
            if (plugin.Files.Length == 0) throw new InvalidDataException($"{plugin.Name} 没有指定 DLL");
            foreach (var path in plugin.Files)
            {
                if (!File.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("插件缺失或为链接 " + path);
                var status = await Task.Run(() => WinTrustInterop.VerifyFileIntegrity(path));
                if (status == WinTrustInterop.TRUST_E_BAD_DIGEST)
                    throw new InvalidDataException("文件与签名不一致，已阻止加载 " + path);
            }
        }
    }

    private static void CopyFolder(string source, string destination)
    {
        foreach (var item in new DirectoryInfo(source).EnumerateFileSystemInfos())
        {
            if (item.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException($"插件文件夹中不能包含链接 · {item.Name}");
            string path = Path.Combine(destination, item.Name);
            if (item is DirectoryInfo)
            {
                Directory.CreateDirectory(path);
                CopyFolder(item.FullName, path);
            }
            else CopyContents(item.FullName,path);
        }
    }

    // Do not copy the source's read-only flag. Installed settings must remain editable.
    private static void CopyContents(string source,string destination)
    {
        using var input = File.OpenRead(source);
        using var output = new FileStream(destination,FileMode.CreateNew,FileAccess.Write);
        input.CopyTo(output);
    }

    private static void StageDll(string source,string destination)
    {
        var file = Path.GetFileName(source);
        CopyContents(source,Path.Combine(destination,file));
        string config = Path.Combine(destination,"config.ini");
        var folder = Path.GetDirectoryName(source)!;
        var companion = Path.Combine(folder,"config.ini");
        if (!File.Exists(companion)) companion += ".disabled";
        if (File.Exists(companion) && !File.GetAttributes(companion).HasFlag(FileAttributes.ReparsePoint))
        {
            // A standalone DLL selection must never pull in another plugin.
            LocalPlugin? plugin = null;
            try { plugin = Parse(companion,folder); }
            catch (Exception ex) when (ex is InvalidDataException or DecoderFallbackException) { }
            if (plugin?.Files is [var dll] && dll.Equals(source,StringComparison.OrdinalIgnoreCase))
            {
                CopyContents(companion,config);
                return;
            }
        }
        File.WriteAllText(config,$"[General]\nName = {Path.GetFileNameWithoutExtension(file)}\nFile = {file}\n");
    }

    public static Task ImportAsync(string source) => ImportAsync(source, AppPaths.Plugins);

    internal static async Task ImportAsync(string source, string pluginsRoot)
    {
        source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        bool folder = Directory.Exists(source);
        string name = folder ? Path.GetFileName(source) : Path.GetFileNameWithoutExtension(source);
        if (string.IsNullOrWhiteSpace(name) || name is "." or "..") throw new InvalidDataException("无效的插件名称");
        if (folder)
        {
            CheckDirectory(source);
            if (!File.Exists(Path.Combine(source, "config.ini")) && !File.Exists(Path.Combine(source, "config.ini.disabled")))
                throw new InvalidDataException("请选择直接包含 config.ini 和对应 DLL 的插件文件夹");
        }

        var root = new DirectoryInfo(pluginsRoot);
        if (folder && (source.Equals(root.FullName, StringComparison.OrdinalIgnoreCase) ||
            root.FullName.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("不能将插件库或其上级目录作为插件导入");
        root.Create();
        CheckDirectory(root.FullName);
        string target = Path.Combine(root.FullName, name);
        if (Path.Exists(target)) throw new IOException("同名插件已存在");
        // Keep staging outside the scanned library and on the same volume for the final move.
        string staging = Path.Combine(root.Parent!.FullName, ".import-" + Guid.NewGuid().ToString("N"));
        var temp = Directory.CreateDirectory(staging);
        try
        {
            if (folder)
                await Task.Run(() => CopyFolder(source, temp.FullName)).ConfigureAwait(false);
            else if (source.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) StageDll(source,temp.FullName);
            else await new PluginArchiveExtractor().ExtractAsync(source, temp.FullName).ConfigureAwait(false);
            var files = Scan(temp.FullName).Select(path => Parse(path,temp.FullName)).ToList();
            if (files.Count == 0 || files.Any(f => f.Files.Length == 0 || f.Files.Any(x => !File.Exists(x))))
                throw new InvalidDataException("请检查 config.ini 中的 File 是否指向同目录下的插件 DLL");
            CheckUniqueConfigs(files);
            foreach (var plugin in files) plugin.SetEnabled(false);
            Directory.Move(temp.FullName, target);
        }
        finally { if (Directory.Exists(temp.FullName)) Directory.Delete(temp.FullName, true); }
    }
}
