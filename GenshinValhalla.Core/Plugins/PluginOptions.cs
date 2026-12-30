using System.Globalization;

namespace GenshinValhalla.Services;

public sealed class FpsPreferences
{
    public bool Enabled { get; set; }
    public bool GameOnly { get; set; } = true;
    public int Step { get; set; } = 10;
    public int Increase { get; set; } = 107;
    public int Decrease { get; set; } = 109;
    public int[] Keys { get; set; } = [97,98,99,100,101];
    public int[] Targets { get; set; } = [60,90,120,144,240];

    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<int> Bindings => Keys.Concat([Increase,Decrease]).Where(x => x>0);

    public void Validate()
    {
        if (Keys.Length!=5 || Targets.Length!=5 || Step is <1 or >1000 ||
            Targets.Any(v => v is <1 or >100000) || Keys.Concat([Increase,Decrease]).Any(k => k is <0 or >254))
            throw new ArgumentException("请检查帧率、步长和快捷键");
        if (Bindings.Distinct().Count()!=Bindings.Count()) throw new ArgumentException("调帧快捷键不能重复");
    }

    public int Resolve(int key,int previous)
    {
        Validate();
        if (key <= 0) return previous;
        if (key == Increase || key == Decrease)
            return Math.Clamp(previous + (key==Increase ? Step : -Step),1,100000);
        int slot=Array.IndexOf(Keys,key);
        return slot<0 ? previous : Targets[slot];
    }
}

internal static class PluginOptions
{
    private static readonly (string Key,string Switch,string Label)[] Bindings =
    [
        ("ToggleKey","","配置重载"),("CraftKey","RedirectCraft","合成台"),
        ("CameraOffsetKey","EnableCameraOffset","镜头偏移"),("FreeCamKey","EnableFreeCam","自由视角"),
        ("FreeCamLockKey","EnableFreeCam","锁定视角"),("AutoCookKey","AutoCook","烹饪"),
        ("AutoExpeditionKey","AutoExpedition","派遣"),("ClaimAllKey","EnableQuickClaim","每日委托"),
        ("ForgeKey","EnableQuickForge","锻造")
    ];

    // A shortcut has the same parent in the editor as in hotkey conflict checks.
    internal static string? ParentSwitch(string key) => key switch
    {
        "TargetFps" => "FpsUnlock",
        "RenderScaleValue" => "LowRenderScale",
        "FovValue" or "FovLimitCheck" => "FovUnlock",
        "HideGrassIndiscriminate" => "HideGrass",
        "CustomTitleText" => "EnableCustomTitle",
        "CustomUIDText" => "EnableCustomUIDText",
        "CameraOffsetX" or "CameraOffsetY" or "CameraOffsetZ" => "EnableCameraOffset",
        "FreeCamMoveSpeed" or "FreeCamSprintMult" or "FreeCamMouseSensitivity" => "EnableFreeCam",
        "CameraMaxDistance" => "EnableCameraDistance",
        _ => Bindings.FirstOrDefault(b=>b.Key==key).Switch is { Length: >0 } gate ? gate : null
    };

    // The installed INI contains user edits. New preset keys must use the shipped defaults instead.
    private static readonly Lazy<IReadOnlyDictionary<string,string>> MainTemplate = new(() =>
    {
        using var stream=typeof(PluginOptions).Assembly.GetManifestResourceStream("MainPlugin.config.ini")
            ?? throw new InvalidDataException("缺少主插件配置模板");
        using var reader=new StreamReader(stream);
        return Values(IniFile.Parse(reader.ReadToEnd().Split('\n')));
    });

    internal static IReadOnlyDictionary<string,string> MainDefaults => MainTemplate.Value;

    public static Dictionary<string,string> Read(LocalPlugin plugin) => Values(new IniFile(plugin.Config).ReadAll());

    private static Dictionary<string,string> Values(Dictionary<string,Dictionary<string,string>> sections) => sections
        .Where(pair => !pair.Key.Equals("General",StringComparison.OrdinalIgnoreCase) && pair.Value.ContainsKey("Value"))
        .ToDictionary(pair=>pair.Key,pair=>pair.Value["Value"],StringComparer.OrdinalIgnoreCase);

    public static void ValidateMain(Dictionary<string,string> values)
    {
        var used = new Dictionary<int,string>();
        foreach (var (key,gate,label) in Bindings)
        {
            if (gate.Length>0 && values.GetValueOrDefault(gate)!="1") continue;
            if (!values.TryGetValue(key,out var binding)) continue;
            if (!int.TryParse(binding,out var code) || code is <0 or >254)
                throw new ArgumentException($"{label} 快捷键无效");
            if (code==0) continue;
            if (!used.TryAdd(code,label)) throw new ArgumentException($"{label} 与 {used[code]} 的快捷键重复，请重新选择");
        }
        if (values.TryGetValue("CustomUIDText",out var text) && text.Length>100)
            throw new ArgumentException("UID 显示文本最长 100 个字符");
        if (values.TryGetValue("TargetFps",out var fps) && (!int.TryParse(fps,out var target) || target is <1 or >100000))
            throw new ArgumentException("目标帧率应在 1 到 100000 之间");
    }

    // Presets can change existing values only. Never restore DLL references, paths or version metadata.
    public static void Apply(LocalPlugin plugin, IReadOnlyDictionary<string,string> values)
    {
        var ini = new IniFile(plugin.Config);
        var sections=ini.ReadAll();
        var changes=new Dictionary<string,Dictionary<string,string>>(StringComparer.OrdinalIgnoreCase);
        var result=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (section,fields) in sections)
        {
            if (section.Equals("General",StringComparison.OrdinalIgnoreCase) || !fields.TryGetValue("Value",out var current)) continue;
            result[section]=current;
            if (!values.TryGetValue(section,out var value) || value==current) continue;
            if (value.IndexOfAny(['\r','\n','\0'])>=0) throw new ArgumentException("设置值必须是单行");
            var name=fields.GetValueOrDefault("Name",section);
            switch (fields.GetValueOrDefault("Type","").ToLowerInvariant())
            {
                case "int" or "integer" when !int.TryParse(value,out _): throw new ArgumentException($"{name} 需要填写整数");
                case "float" or "double" or "number" or "decimal" when !double.TryParse(value,NumberStyles.Float,
                    CultureInfo.InvariantCulture,out var number) || !double.IsFinite(number):
                    throw new ArgumentException($"{name} 需要填写有效数值");
                case "key" when !int.TryParse(value,out int key) || key is <0 or >254:
                    throw new ArgumentException($"{name} 需要有效按键");
            }
            result[section]=value;
            changes[section]=new() { ["Value"]=value };
        }
        if (changes.Count==0) return;
        if (plugin.Id.Equals("Main",StringComparison.OrdinalIgnoreCase)) ValidateMain(result);
        ini.UpdateMultiple(changes);
    }
}
