using System.Text;
using GenshinValhalla.Models;
using GenshinValhalla.Services;
using GenshinValhalla.Services.Miyoushe;
using Xunit;

namespace GenshinValhalla.Tests;

public class MigrationTests
{
    [Fact]
    public void StorageChangeCopiesRecordsAndNeverOverwritesTargets()
    {
        var fixture=Directory.CreateTempSubdirectory();
        try
        {
            var from=fixture.CreateSubdirectory("from").FullName;
            var to=fixture.CreateSubdirectory("to").FullName;
            File.WriteAllText(Path.Combine(from,"settings.json"),"{}");
            File.WriteAllText(Path.Combine(from,"uigf-1.json"),"{}");
            File.WriteAllText(Path.Combine(from,"other.txt"),"ignore");
            GenshinValhalla.Helpers.AppPaths.CopyProfileFiles(from,to);
            Assert.Equal(2,Directory.GetFiles(to).Length);
            Assert.Throws<IOException>(()=>GenshinValhalla.Helpers.AppPaths.CopyProfileFiles(from,to));
        }
        finally { fixture.Delete(true); }
    }

    [Fact]
    public void ConflictScopeIsIndependentOfPluginTrust()
    {
        LocalPlugin[] plugins=[new("a","a","a.ini",true,["test.dll"],null),
            new("b","b","b.ini",true,["TEST.dll"],null),new("c","c","c.ini",false,["TEST.dll"],null)];
        Assert.Single(PluginCatalog.Conflicts(plugins,0));
        Assert.Empty(PluginCatalog.Conflicts(plugins,1));
        Assert.Empty(PluginCatalog.Conflicts(plugins,2));
    }

    [Fact]
    public void BundledLanguagesHaveNoOldBrandInTranslations()
    {
        var asm=typeof(LocalProfile).Assembly;
        var languages=asm.GetManifestResourceNames().Where(x=>x.EndsWith(".json")).ToArray();
        Assert.Equal(15,languages.Length);
        foreach (var name in languages)
        {
            using var stream=asm.GetManifestResourceStream(name)!;
            var labels=System.Text.Json.JsonSerializer.Deserialize<Dictionary<string,string>>(stream)!;
            foreach (var key in new[] { "SwitchServerTitle", "Btn_ConvertBetweenGlobalAndCN", "AdvancedServerSwitch_Convert",
                         "AdvancedServerSwitch_CurrentServer", "AdvancedServerSwitch_DoneMsg", "VerifyGame_Start",
                         "VerifyGame_Description", "SettingsSearchPlaceholder", "Account_SyncAvatarPendant" })
                Assert.False(string.IsNullOrWhiteSpace(labels.GetValueOrDefault(key)), $"{name}: {key}");
            if (!name.EndsWith(".zh-cn.json"))
            {
                foreach (string page in new[]{"主页","游戏设置","注入设置","工具箱","账户设置","其他功能","插件管理","帮助文档","设置中心"})
                    Assert.Contains("UI."+page,labels.Keys);
                Assert.Contains("UI.快捷领取每日委托",labels.Keys);
                Assert.Contains("UI.快捷打开锻造页面",labels.Keys);
                foreach(var key in new[]{"预下载完成，前往合并","打开当前插件目录","合并更新","开始合并","提前合并可能导致暂时无法进入游戏。","同时保存当前游戏画质","新建预设","主插件",
                    "启动游戏","启动中…","游戏运行中","取消任务","关闭提示","点击退出游戏","正在结束…","退出游戏","强制结束",
                    "将强制结束当前游戏，未保存的进度可能会丢失。","游戏进程与启动记录不符，已取消退出。",
                    "界面语言","显示主界面","MCP管理","退出","签到详情","刷新状态","今日已签到","今日未签到","便笺","管理账号与角色","未绑定角色",
                    "导航侧栏","入口顺序","上移","下移","恢复默认顺序","宽度","高度","预设","跟随游戏",
                    "全部","帧率与画质","镜头与视角","界面与显示","快捷操作","隐私保护","奖励领取","调试与其他","自动折叠关联参数",
                    "启动参数","启动方式","注入启动","普通启动","注入启动会加载已启用的插件。","忽略插件版本限制","开启后，启动器将忽略插件声明的游戏版本要求。不兼容的插件可能导致游戏崩溃，请谨慎操作。",
                    "硬件信息","显示适配器","处理器","物理内存"})
                    Assert.False(string.IsNullOrWhiteSpace(labels.GetValueOrDefault("UI."+key)));
                Assert.DoesNotContain("UI.强制合并预下载",labels.Keys);
            }
            Assert.DoesNotContain(labels.Values,v=>System.Text.RegularExpressions.Regex.IsMatch(v,@"(?i)(fu|芙)\1"));
            foreach (var marker in new[]{"瓦沙嘉","Vassaga","(DEV)","（DEV）","开发者"})
                Assert.DoesNotContain(labels.Values,v=>v.Contains(marker,StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void LaunchArgsCanBeSuspended()
    {
        var p=new LocalProfile {DisableLaunchArguments=true,Size="1920x1080",Monitor=2,ExtraArguments="-test"};
        Assert.Empty(p.Arguments());
        p.DisableLaunchArguments=false;
        Assert.Equal("-monitor 2 -screen-width 1920 -screen-height 1080 -test",p.Arguments());
    }

    [Fact]
    public void ShiftAcrossMidnightDoesNotDoubleCount()
    {
        var p=new LocalProfile {PlaySeconds=400};
        var start=new DateTimeOffset(new DateTime(2026,12,20,23,59,30,DateTimeKind.Local));
        p.AddPlayTime(start,start.AddMinutes(3));
        Assert.Equal(30,p.DailySeconds["2026-12-20"]);
        Assert.Equal(150,p.DailySeconds["2026-12-21"]);
        Assert.Equal(580,p.PlaySeconds);
    }

    [Fact]
    public void FpsHotkeysClampAndRejectDuplicates()
    {
        var prefs=new FpsPreferences();
        Assert.False(prefs.Enabled);
        Assert.True(prefs.GameOnly);
        Assert.Equal(1,prefs.Resolve(prefs.Decrease,5));
        Assert.Equal(100000,prefs.Resolve(prefs.Increase,99999));
        Assert.Equal(144,prefs.Resolve(prefs.Keys[3],60));
        prefs.Keys[4]=prefs.Increase;
        Assert.Throws<ArgumentException>(prefs.Validate);
    }

    [Fact]
    public void PluginOptionsCollapseByDefaultAndRememberOptOut()
    {
        var profile=System.Text.Json.JsonSerializer.Deserialize<LocalProfile>("{}")!;
        Assert.True(profile.AutoCollapsePluginOptions);
        profile.AutoCollapsePluginOptions=false;
        var saved=System.Text.Json.JsonSerializer.Serialize(profile);
        Assert.False(System.Text.Json.JsonSerializer.Deserialize<LocalProfile>(saved)!.AutoCollapsePluginOptions);
    }

    [Fact]
    public void MainPluginChildrenHaveIndependentBooleanParents()
    {
        using var template=typeof(PluginOptions).Assembly.GetManifestResourceStream("MainPlugin.config.ini")!;
        using var reader=new StreamReader(template);
        var fields=Helpers.IniFile.Parse(reader.ReadToEnd().Split('\n'));
        foreach (var key in fields.Keys)
        {
            if (PluginOptions.ParentSwitch(key) is not { } parent) continue;
            Assert.Equal("bool",fields[parent]["Type"]);
            Assert.Null(PluginOptions.ParentSwitch(parent));
        }
        Assert.Equal("EnableFreeCam",PluginOptions.ParentSwitch("FreeCamLockKey"));
        Assert.Equal("EnableCameraOffset",PluginOptions.ParentSwitch("CameraOffsetY"));
        Assert.Equal("EnableCustomTitle",PluginOptions.ParentSwitch("CustomTitleText"));
        Assert.Equal("EnableCustomUIDText",PluginOptions.ParentSwitch("CustomUIDText"));
        Assert.Null(PluginOptions.ParentSwitch("ToggleKey"));
        Assert.Null(PluginOptions.ParentSwitch("PreventDetectionPopup"));
        Assert.Null(PluginOptions.ParentSwitch("DisableCameraCollision"));
    }

    [Fact]
    public void ShortcutBindingsAreCheckedOnlyWhenActive()
    {
        var p=new Dictionary<string,string> {["AutoCook"]="1",["AutoCookKey"]="121",["EnableQuickClaim"]="0",
            ["ClaimAllKey"]="121",["EnableQuickForge"]="1",["ForgeKey"]="119"};
        PluginOptions.ValidateMain(p);
        p["EnableQuickClaim"]="1";
        Assert.Throws<ArgumentException>(()=>PluginOptions.ValidateMain(p));
        p["ClaimAllKey"]="118";
        PluginOptions.ValidateMain(p);
    }

    [Fact]
    public void PresetsRestoreUnicodeButNotPluginMetadata()
    {
        var temp=Directory.CreateTempSubdirectory();
        try
        {
            string path=Path.Combine(temp.FullName,"config.ini");
            File.WriteAllText(path,"[General]\nFile = Local.dll\n[CustomUIDText]\nType = string\nValue = 一\n[TargetFps]\nType = int\nValue = 60\n",Encoding.UTF8);
            var item=PluginCatalog.Parse(path,Directory.GetParent(temp.FullName)!.FullName);
            var data=PluginOptions.Read(item);
            Assert.False(data.ContainsKey("General"));
            data["CustomUIDText"]="旅行者 你好 ☆";
            data["General"]="ignored";
            data["Removed"]="ignored";
            PluginOptions.Apply(item,data);
            Assert.Equal("旅行者 你好 ☆",PluginOptions.Read(item)["CustomUIDText"]);
            Assert.DoesNotContain("ignored",File.ReadAllText(path));
            Assert.Contains("Local.dll",File.ReadAllText(path));
            data["CustomUIDText"]="test\nFile = new.dll";
            Assert.Throws<ArgumentException>(()=>PluginOptions.Apply(item,data));
            Assert.Equal("旅行者 你好 ☆",PluginOptions.Read(item)["CustomUIDText"]);
        }
        finally {temp.Delete(true);}
    }

    [Fact]
    public void PresetsForDifferentPluginsHaveIndependentValuesAndSelection()
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            LocalPlugin Create(string name)
            {
                var path=Path.Combine(dir.CreateSubdirectory(name).FullName,"config.ini");
                File.WriteAllText(path,"[General]\nFile = Local.dll\n[Option]\nType = int\nValue = 1\n");
                return PluginCatalog.Parse(path,dir.FullName);
            }
            var first=Create("one"); var second=Create("two");
            var settings=new LocalProfile();
            var a=settings.PresetsFor(first);
            var b=settings.PresetsFor(second);
            var initial=a.Current!;
            var one=a.Create(first,"日常");
            var two=b.Create(second,"日常");
            settings.ApplyPluginChanges(first,new() {["Option"]="2"});
            settings.ApplyPluginChanges(second,new() {["Option"]="3"});
            a.Switch(first,initial);
            Assert.Equal("1",PluginOptions.Read(first)["Option"]);
            Assert.Equal("3",PluginOptions.Read(second)["Option"]);
            Assert.Equal("2",one.Values["Option"]);
            Assert.Same(two,b.Current);
        }
        finally {dir.Delete(true);}
    }

    [Theory]
    [InlineData(0x054C,0x0CE6,true)]
    [InlineData(0x054C,0x0DF2,true)]
    [InlineData(0x054C,0x0001,false)]
    [InlineData(0x045E,0x0DF2,false)]
    public void RecognizesBothDualSenseModels(int vendor,int product,bool expected)
    {
        Assert.Equal(expected,GamepadButtonCatalog.IsDualSense((ushort)vendor,(ushort)product));
    }

    [Theory]
    [InlineData("Create","View")]
    [InlineData("Cross","A")]
    [InlineData("R2","RT")]
    public void GamepadKeysRemainEquivalent(string sony,string xbox)
    {
        Assert.Equal(xbox,GamepadButtonCatalog.Role(sony));
        Assert.Contains(GamepadButtonCatalog.Create(GamepadFamilies.DualSense),k=>k.Value==sony);
    }

    [Fact]
    public async Task LoginDoesNotRequireAGenshinCharacter()
    {
        int calls=0;
        using var http=new HttpClient(new FakeHttp(req=>
        {
            Assert.Equal(HttpMethod.Get,req.Method);
            Assert.Contains(++calls==1 ? "game_biz=hk4e_cn" : "game_biz=nap_cn",req.RequestUri!.Query);
            return new StringContent("""{"retcode":0,"data":{"list":[]}}""");
        }));
        var client=new CommunityClient(http);
        var user=await client.Login("account_id_v2=1201; cookie_token_v2=test");
        Assert.Empty(user.Games);
        Assert.Null(user.Current);
        Assert.Equal("米游社 · 1201",user.Display);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>client.DailyNote(user));
        Assert.Contains("未绑定",await client.Checkin(user));
        Assert.Equal(1,calls);
        Assert.Equal("未绑定角色",await client.CheckGame(user,"nap_cn"));
        Assert.Equal(2,calls);
    }

    [Fact]
    public async Task NoRoleRequiresAValidAccount()
    {
        using var http=new HttpClient(new FakeHttp(_=>new StringContent("""{"retcode":0,"data":{"list":[]}}""")));
        await Assert.ThrowsAsync<InvalidDataException>(()=>new CommunityClient(http).Login("ltoken=invalid"));
    }

    [Fact]
    public async Task OtherGamesUseTheirOwnRoleAndEndpoint()
    {
        int n=0;
        var session=new Session("ltuid_v2=123","test",[new("111","cn_gf01","用户")],0);
        Assert.False(session.IncludeInBatch);
        Assert.Equal("hk4e_cn",session.Games.Single());
        using var http=new HttpClient(new FakeHttp(req=>
        {
            Assert.Equal(HttpMethod.Get,req.Method);
            if (++n==1)
            {
                Assert.Contains("game_biz=nap_cn",req.RequestUri!.Query);
                return new StringContent("""{"retcode":0,"data":{"list":[{"game_uid":"456","region":"prod_gf_cn","nickname":"星"}]}}""");
            }
            Assert.Equal("act-nap-api.mihoyo.com",req.RequestUri!.Host);
            Assert.Contains("uid=456",req.RequestUri.Query);
            Assert.Equal("zzz",req.Headers.GetValues("x-rpc-signgame").Single());
            return new StringContent("""{"retcode":0,"data":{"is_sign":true}}""");
        }));
        Assert.Contains("今日已签到",await new CommunityClient(http).CheckGame(session,"nap_cn"));
        Assert.Equal(2,n);
    }

    [Fact]
    public async Task NotesRespectItemsAndTransformer()
    {
        using var http=new HttpClient(new FakeHttp(req=>new StringContent("""
        {"retcode":0,"data":{"current_resin":10,"max_resin":200,"finished_task_num":1,"total_task_num":4,
        "current_home_coin":5,"max_home_coin":2400,"current_expedition_num":0,"expeditions":[],
        "transformer":{"obtained":true,"recovery_time":{"reached":true}}}}
        """)));
        var user = new Session("ltuid=1; ltoken=mock","test",[new("111","cn_gf01","用户")],0);
        var note=(await new CommunityClient(http).DailyNote(user)).Describe(user.Current!,["树脂"]);
        Assert.DoesNotContain("树脂",note);
        Assert.Contains("参量质变仪 已就绪",note);
    }
}
