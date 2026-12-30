using System.IO.Compression;
using GenshinValhalla.Services;
using Xunit;

namespace GenshinValhalla.Tests;

public sealed class PluginImportTests : IDisposable
{
    private readonly DirectoryInfo root=Directory.CreateTempSubdirectory("GV-import-");
    private string Library => Path.Combine(root.FullName,"Plugins");
    private const string Config="[General]\nName = 示例\nFile = Demo.dll\n[Option]\nValue = 37\n";

    private string MakeSource(string name="示例 v1.2")
    {
        var folder=root.CreateSubdirectory(name);
        File.WriteAllText(Path.Combine(folder.FullName,"config.ini"),Config);
        File.WriteAllText(Path.Combine(folder.FullName,"Demo.dll"),"fixture");
        File.WriteAllText(Path.Combine(folder.CreateSubdirectory("Assets").FullName,"icon.txt"),"素材");
        return folder.FullName;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DirectFolderAndArchiveKeepConfigDllAndAssets(bool zip)
    {
        string source=MakeSource();
        if (zip) ZipFile.CreateFromDirectory(source,source+".zip");
        await PluginCatalog.ImportAsync(zip ? source+".zip" : source+Path.DirectorySeparatorChar,Library);
        string folder=Path.Combine(Library,Path.GetFileName(source));
        string installed=Path.Combine(folder,"config.ini.disabled");
        var item=PluginCatalog.Parse(installed,Library);
        Assert.False(item.Enabled);
        Assert.Equal("示例 v1.2",item.Id);
        Assert.Equal("示例",item.Name);
        Assert.Equal(Config,File.ReadAllText(installed));
        Assert.Equal("fixture",File.ReadAllText(Assert.Single(item.Files)));
        Assert.Equal("素材",File.ReadAllText(Path.Combine(folder,"Assets","icon.txt")));
        Assert.False(File.Exists(Path.Combine(folder,"config.ini")));
        Assert.Equal(Config,File.ReadAllText(Path.Combine(source,"config.ini")));
        Assert.False(File.Exists(Path.Combine(source,"config.ini.disabled")));
        Assert.Empty(root.EnumerateDirectories(".import-*"));
    }

    [Fact]
    public async Task PackageWithWrapperDirectoryStillImports()
    {
        var source=MakeSource("Demo");
        var package=Path.Combine(root.FullName,"Release.zip");
        ZipFile.CreateFromDirectory(source,package,CompressionLevel.Fastest,true);
        await PluginCatalog.ImportAsync(package,Library);
        Assert.Equal(Config,File.ReadAllText(Path.Combine(Library,"Release","Demo","config.ini.disabled")));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(null, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task IndependentPluginNeedsOnlyItsOwnFiles(bool? mainEnabled, bool nested)
    {
        var profile = new LocalProfile();
        string source = MakeSource("手柄 按键");
        File.WriteAllText(Path.Combine(source,"config.ini"),
            "[General]\nName=手柄\nFile=Demo.dll\nGameVersion=7.3\n[Binding]\nType=enum\nOptionsSource=gamepad\nValue=View\n");
        if (nested) ZipFile.CreateFromDirectory(source,source+".zip",CompressionLevel.Fastest,true);
        await PluginCatalog.ImportAsync(nested ? source+".zip" : source,Library);
        var plugin = Assert.Single(PluginCatalog.Read(profile,Library));
        profile.ApplyPluginChanges(plugin,new() { ["Binding"]="Touchpad" });
        plugin.SetEnabled(true);
        if (mainEnabled.HasValue)
        {
            string main = Directory.CreateDirectory(Path.Combine(Library,"Main")).FullName;
            File.WriteAllText(Path.Combine(main,mainEnabled.Value ? "config.ini" : "config.ini.disabled"),
                "[General]\nFile=MainPlugin.dll\n");
            File.WriteAllText(Path.Combine(main,"MainPlugin.dll"),"fixture");
        }

        string[] Entries() => Directory.GetFileSystemEntries(Library,"*",SearchOption.AllDirectories).Order().ToArray();
        var before = Entries();
        var config = File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(plugin.Config)!,"config.ini"));
        await PluginCatalog.PrepareForLaunchAsync(profile,Library,"7.3.0");
        Assert.Equal(before,Entries());
        var active = PluginCatalog.Read(profile,Library).Single(p=>p.Id==plugin.Id);
        Assert.True(active.Enabled);
        Assert.Equal(config,File.ReadAllBytes(active.Config));
        Assert.Equal("Touchpad",PluginOptions.Read(active)["Binding"]);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>PluginCatalog.PrepareForLaunchAsync(profile,Library,"7.2.0"));
    }

    [Theory]
    [InlineData("7.3", "7.4.0")]
    [InlineData("7.3", null)]
    [InlineData("invalid", "7.3.0")]
    public async Task OnlyGameVersionRestrictionsCanBeIgnored(string rule,string? gameVersion)
    {
        var profile=System.Text.Json.JsonSerializer.Deserialize<LocalProfile>("{}")!;
        Assert.False(profile.IgnorePluginGameVersion);
        var folder=Directory.CreateDirectory(Path.Combine(Library,"Main")).FullName;
        var path=Path.Combine(folder,"config.ini");
        File.WriteAllText(path,$"[General]\nName=Example\nFile=Demo.dll\nGameVersion={rule}\n");
        var before=File.ReadAllBytes(path);
        var dll=Path.Combine(folder,"Demo.dll");
        File.WriteAllText(dll,"fixture");
        Task Prepare()=>PluginCatalog.PrepareForLaunchAsync(profile,Library,gameVersion);
        await Assert.ThrowsAsync<InvalidOperationException>(Prepare);
        profile.IgnorePluginGameVersion=true;
        await Prepare();
        Assert.Equal(before,File.ReadAllBytes(path));
        profile.IgnorePluginGameVersion=false;
        await Assert.ThrowsAsync<InvalidOperationException>(Prepare);
        profile.IgnorePluginGameVersion=true;
        var other=Directory.CreateDirectory(Path.Combine(Library,"Other")).FullName;
        File.WriteAllText(Path.Combine(other,"config.ini"),Config);
        Assert.Contains("同名插件",(await Assert.ThrowsAsync<IOException>(Prepare)).Message);
        File.Move(Path.Combine(other,"config.ini"),Path.Combine(other,"config.ini.disabled"));
        File.Delete(dll);
        Assert.Contains("插件缺失",(await Assert.ThrowsAsync<IOException>(Prepare)).Message);
    }

    [Fact]
    public async Task StandaloneDllKeepsGeneratedConfig()
    {
        var dll=Path.Combine(root.FullName,"Demo.dll");
        File.WriteAllText(dll,"fixture");
        await PluginCatalog.ImportAsync(dll,Library);
        var plugin=PluginCatalog.Parse(Path.Combine(Library,"Demo","config.ini.disabled"),Library);
        Assert.False(plugin.Enabled);
        Assert.Equal("fixture",File.ReadAllText(Assert.Single(plugin.Files)));
    }

    [Fact]
    public async Task SelectingDllPreservesItsMatchingSettingsButNotOtherFiles()
    {
        string folder=MakeSource("Package");
        await PluginCatalog.ImportAsync(Path.Combine(folder,"Demo.dll"),Library);
        var installed=Assert.Single(PluginCatalog.Read(new(),Library));
        Assert.False(installed.Enabled);
        Assert.Equal("37",PluginOptions.Read(installed)["Option"]);
        Assert.Equal(Config,File.ReadAllText(installed.Config));
        Assert.False(Directory.Exists(Path.Combine(Library,"Demo","Assets")));
    }

    [Theory]
    [InlineData("Other.dll")]
    [InlineData("Demo.dll\nFile = Other.dll")]
    [InlineData(@"..\Other.dll")]
    public async Task SelectingDllIgnoresUnrelatedOrMultiPluginIni(string file)
    {
        string folder=MakeSource("Package");
        File.WriteAllText(Path.Combine(folder,"config.ini"),Config.Replace("Demo.dll",file));
        await PluginCatalog.ImportAsync(Path.Combine(folder,"Demo.dll"),Library);
        var installed=Assert.Single(PluginCatalog.Read(new(),Library));
        Assert.Empty(PluginOptions.Read(installed));
        Assert.Equal("Demo.dll",Path.GetFileName(Assert.Single(installed.Files)));
    }

    [Fact]
    public async Task ParentWithoutItsOwnConfigIsNotCopied()
    {
        var source=MakeSource(Path.Combine("Parent","Demo"));
        await Assert.ThrowsAsync<InvalidDataException>(()=>PluginCatalog.ImportAsync(Path.GetDirectoryName(source)!,Library));
        Assert.False(Directory.Exists(Path.Combine(Library,"Parent")));
    }

    [Fact]
    public async Task MissingReferencedFileLeavesNoPartialImport()
    {
        var source=MakeSource();
        File.WriteAllText(Path.Combine(source,"config.ini"),"[General]\nFile = Absent.dll\n");
        await Assert.ThrowsAsync<InvalidDataException>(()=>PluginCatalog.ImportAsync(source,Library));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Library));
        Assert.Empty(root.EnumerateDirectories(".import-*"));
    }

    [Fact]
    public async Task SameNameCannotReplaceAnInstalledPlugin()
    {
        var source=MakeSource("Demo");
        await PluginCatalog.ImportAsync(source,Library);
        File.WriteAllText(Path.Combine(source,"Demo.dll"),"changed");
        await Assert.ThrowsAsync<IOException>(()=>PluginCatalog.ImportAsync(source,Library));
        Assert.Equal("fixture",File.ReadAllText(Path.Combine(Library,"Demo","Demo.dll")));
        Assert.Empty(root.EnumerateDirectories(".import-*"));
    }

    [Fact]
    public async Task SourceContainingLibraryCannotCopyItself()
    {
        var source=MakeSource();
        var nested=Path.Combine(source,"Plugins");
        await Assert.ThrowsAsync<InvalidDataException>(()=>PluginCatalog.ImportAsync(source,nested));
        Assert.False(Directory.Exists(nested));
    }

    public void Dispose() => root.Delete(true);
}
