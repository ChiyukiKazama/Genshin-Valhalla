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
