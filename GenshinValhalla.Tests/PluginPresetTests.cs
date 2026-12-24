using System.Text;
using System.Text.Json;
using GenshinValhalla.Services;
using Xunit;

namespace GenshinValhalla.Tests;

public sealed class PluginPresetTests : IDisposable
{
    private readonly DirectoryInfo root=Directory.CreateTempSubdirectory("GV-presets-");
    private readonly LocalPlugin main;
    private readonly LocalProfile profile=new();

    public PluginPresetTests()
    {
        var ini=Path.Combine(root.CreateSubdirectory("Main").FullName,"config.ini");
        File.WriteAllText(ini,"[General]\nName = 主插件\nFile = MainPlugin.dll\n[TargetFps]\nType = int\nValue = 60\n");
        main=PluginCatalog.Parse(ini,root.FullName);
    }

    private static byte[] Settings(int number)
    {
        string graphics=JsonSerializer.Serialize(new{customVolatileGrades=new[]{new{key=1,value=number}}});
        string performance=JsonSerializer.Serialize(new{saveItems=new[]{new{entryType=1,index=number}}});
        return Encoding.UTF8.GetBytes("{ \"other\" : [ \"格式保持不变\", 3.20 ], \"nested\":{\"graphicsData\":\"ignore\"},\n"+
            "\"globalPerfData\":"+JsonSerializer.Serialize(performance)+",\"graphicsData\":"+JsonSerializer.Serialize(graphics)+" }\0\0");
    }

    [Fact]
    public void EditsFollowCurrentPresetAndPinnedStateRoundTrips()
    {
        var presets=profile.PresetsFor(main);
        var first=Assert.Single(presets.Items);
        var another=presets.Create(main,"  拍照  ");
        Assert.Equal("拍照",another.Name);
        profile.ApplyPluginChanges(main,new() {["TargetFps"]="120"});
        Assert.Equal("60",first.Values["TargetFps"]);
        Assert.Equal("120",another.Values["TargetFps"]);
        presets.Switch(main,first);
        Assert.Equal("60",PluginOptions.Read(main)["TargetFps"]);
        Assert.Throws<ArgumentException>(()=>presets.Rename(first,"拍照"));
        presets.Rename(first,"游戏");
        first.Pinned=true;
        var loaded=JsonSerializer.Deserialize<LocalProfile>(JsonSerializer.Serialize(profile))!.PresetsFor(main);
        Assert.True(loaded.Current!.Pinned);
        Assert.Equal("游戏",loaded.Current.Name);
        loaded.Switch(main,loaded.Items[1]);
        Assert.Equal("120",PluginOptions.Read(main)["TargetFps"]);
        loaded.Remove(loaded.Items[0]);
        Assert.Equal("拍照",loaded.Current!.Name);
        loaded.Remove(loaded.Items[0]);
        Assert.Null(loaded.Current);
        loaded.EnsureCurrent(main);
        Assert.Equal("120",loaded.Current!.Values["TargetFps"]);
    }

    [Fact]
    public void ExternalEditDoesNotSilentlyReplaceNamedValues()
    {
        var presets=profile.PresetsFor(main);
        var first=presets.Current!;
        PluginOptions.Apply(main,new Dictionary<string,string> { ["TargetFps"]="90" });
        profile.ApplyPluginChanges(main,new() { ["TargetFps"]="144" });
        Assert.Null(presets.Current);
        Assert.Equal("60",first.Values["TargetFps"]);
        Assert.Equal("144",PluginOptions.Read(main)["TargetFps"]);
    }

    private LocalPlugin InstallMain(bool enabled=true)
    {
        using var template=typeof(PluginOptions).Assembly.GetManifestResourceStream("MainPlugin.config.ini")!;
        using (var output=File.Create(main.Config)) template.CopyTo(output);
        main.SetEnabled(enabled);
        return PluginCatalog.ReadMain(root.FullName);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UpgradeMergesEveryMainPresetBeforeCheckingSelection(bool enabled)
    {
        var plugin=InstallMain(enabled);
        var defaults=PluginOptions.Read(plugin);
        var graphics=GameGraphics.Capture(Settings(3),false);
        var photo=new PluginPreset { Name="拍照",Pinned=true,Graphics=graphics,
            Values=new() { ["targetfps"]="90",["CustomTitleText"]="",["CustomUIDText"]="星 🌍=你",["VSync"]="0",["Removed"]="1" } };
        var play=new PluginPreset { Name="日常",Values=new(defaults) };
        play.Values.Remove("CustomUIDText");
        play.Values["OldOption"]="123"; // The key count did not change.
        play.Values["TargetFps"]="144";
        PluginOptions.Apply(plugin,new Dictionary<string,string> { ["TargetFps"]="144" });
        var before=File.ReadAllBytes(plugin.Config);
        profile.PluginPresets["Main"]=new() { Items=[photo,play],Selected=1 };
        var saved=JsonSerializer.Deserialize<LocalProfile>(JsonSerializer.Serialize(profile))!;
        var presets=saved.PluginPresets["Main"];
        Assert.True(presets.CheckCurrent(plugin));
        Assert.Equal(1,presets.Selected);
        Assert.Equal("日常",presets.Current!.Name);
        Assert.All(presets.Items,p=>Assert.Equal(defaults.Keys,p.Values.Keys));
        var first=presets.Items[0];
        Assert.Equal("拍照",first.Name);
        Assert.True(first.Pinned);
        Assert.Equal(graphics,first.Graphics);
        Assert.Equal("90",first.Values["TargetFps"]);
        Assert.Equal("0",first.Values["VSync"]);
        Assert.Equal("",first.Values["CustomTitleText"]);
        Assert.Equal("星 🌍=你",first.Values["CustomUIDText"]);
        Assert.Equal(defaults["CustomUIDText"],presets.Current.Values["CustomUIDText"]);
        Assert.Equal(before,File.ReadAllBytes(plugin.Config));
        Assert.Equal(enabled,File.Exists(main.Config));
        Assert.Equal(!enabled,File.Exists(main.Config+".disabled"));
        var reloaded=JsonSerializer.Deserialize<LocalProfile>(JsonSerializer.Serialize(saved))!;
        var roundTrip=reloaded.PresetsFor(plugin);
        Assert.False(roundTrip.CheckCurrent(plugin));
        Assert.Equal(1,roundTrip.Selected);
        reloaded.ApplyPluginChanges(plugin,new() { ["CustomUIDText"]="修改后" });
        Assert.Equal("修改后",roundTrip.Current!.Values["CustomUIDText"]);
        roundTrip.Switch(plugin,roundTrip.Items[0],g=>Assert.Equal(graphics,g));
        Assert.Equal("星 🌍=你",PluginOptions.Read(plugin)["CustomUIDText"]);
        Assert.False(roundTrip.CheckCurrent(plugin));
    }

    [Fact]
    public void UpgradeDoesNotCopyLiveEditsToOtherPresetsOrOverrideExternalChanges()
    {
        var plugin=InstallMain();
        var before=PluginOptions.Read(plugin);
        var presets=profile.PresetsFor(plugin);
        var other=presets.Create(plugin,"备用");
        foreach (var p in presets.Items) p.Values.Remove("CustomTitleText");
        PluginOptions.Apply(plugin,new Dictionary<string,string> { ["CustomTitleText"]="外部修改" });
        Assert.True(presets.CheckCurrent(plugin));
        Assert.Null(presets.Current);
        Assert.All(presets.Items,p=>Assert.Equal(before["CustomTitleText"],p.Values["CustomTitleText"]));
        Assert.Equal("外部修改",PluginOptions.Read(plugin)["CustomTitleText"]);
        presets.Switch(plugin,other);
        Assert.Same(other,presets.Current);
        Assert.Equal(before["CustomTitleText"],PluginOptions.Read(plugin)["CustomTitleText"]);
    }

    [Theory]
    [InlineData(1,true,1)]
    [InlineData(-1,true,-1)]
    [InlineData(-1,false,1)]
    public void RemovedKeysKeepSelectionAndOnlyUniqueMatchesRecoverIt(int selected,bool same,int expected)
    {
        var plugin=InstallMain();
        var presets=profile.PresetsFor(plugin);
        var second=presets.Create(plugin,"第二份");
        presets.Items[0].Values["Removed"]="a";
        second.Values["Removed"]="b";
        if (!same) presets.Items[0].Values["CustomTitleText"]="不同";
        presets.Selected=selected;
        Assert.True(presets.CheckCurrent(plugin));
        Assert.Equal(expected,presets.Selected);
        Assert.False(presets.CheckCurrent(plugin));
    }

    [Fact]
    public void IncompleteMainIniAndOtherPluginsCannotPruneSavedPresets()
    {
        var plugin=InstallMain();
        var presets=profile.PresetsFor(plugin);
        presets.Current!.Values["Retired"]="keep";
        var other=plugin with { Id="Other" };
        profile.PresetsFor(other).Current!.Values["Retired"]="unrelated";
        Assert.Equal("unrelated",profile.PresetsFor(other).Items[0].Values["Retired"]);
        File.WriteAllText(plugin.Config,"[General]\nFile=MainPlugin.dll\n[TargetFps]\nValue=60\n");
        Assert.Equal("keep",profile.PresetsFor(plugin).Items[0].Values["Retired"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GraphicsPreserveAllUnrelatedBytesAndRefuseCrossRegion(bool overseas)
    {
        var snapshot=GameGraphics.Capture(Settings(2),overseas);
        var source=Settings(1);
        Assert.DoesNotContain("other",JsonSerializer.Serialize(snapshot));
        Assert.Equal(Settings(2),snapshot.Merge(source,overseas));
        Assert.Throws<InvalidOperationException>(()=>snapshot.Merge(source,!overseas));
        Assert.Throws<InvalidDataException>(()=>snapshot.Merge("{}"u8.ToArray(),overseas));
        var invalid=snapshot with { PerformanceData="{}" };
        Assert.Throws<InvalidDataException>(()=>invalid.Merge(source,overseas));
        Assert.Equal(Settings(1),source);
    }

    [Fact]
    public void FailedGraphicsRestoreRollsBackIniAndKeepsSelection()
    {
        var presets=profile.PresetsFor(main);
        var initial=presets.Current!;
        var photo=presets.Create(main,"拍照",GameGraphics.Capture(Settings(3),false));
        profile.ApplyPluginChanges(main,new() { ["TargetFps"]="144" });
        presets.Switch(main,initial,_=>throw new Exception("ordinary presets should not restore graphics"));
        var before=File.ReadAllBytes(main.Config);
        Assert.Throws<IOException>(()=>presets.Switch(main,photo,_=>throw new IOException()));
        Assert.Equal(before,File.ReadAllBytes(main.Config));
        Assert.Same(initial,presets.Current);
        byte[] captured=Settings(1);
        presets.Switch(main,photo,snapshot=>captured=snapshot.Merge(captured,false));
        Assert.Equal(Settings(3),captured);
        Assert.Equal("144",PluginOptions.Read(main)["TargetFps"]);
        Assert.Same(photo,presets.Current);
    }

    public void Dispose() => root.Delete(true);
}
