using System.Text.Json.Serialization;

namespace GenshinValhalla.Services;

public sealed class PluginPreset
{
    public string Name { get; set; } = "";
    public Dictionary<string,string> Values { get; set; } = [];
    public bool Pinned { get; set; }
    public GameGraphics? Graphics { get; set; }
}

public sealed class PluginPresetSet
{
    public List<PluginPreset> Items { get; set; } = [];
    public int Selected { get; set; } = -1;
    [JsonIgnore] public PluginPreset? Current => Items.ElementAtOrDefault(Selected);

    internal void EnsureCurrent(LocalPlugin plugin)
    {
        if (Items.Count==0) Create(plugin,LocalText.Label("默认预设"));
        else CheckCurrent(plugin);
    }

    internal bool CheckCurrent(LocalPlugin plugin)
    {
        if (Items.Count==0) return false;
        var values=PluginOptions.Read(plugin);
        bool upgraded=plugin.Id=="Main" && MergeMainDefaults(values);
        bool Matches(PluginPreset preset) => preset.Values.Count==values.Count &&
            preset.Values.All(p=>values.TryGetValue(p.Key,out var value) && value==p.Value);

        // Keep the original selection even if removal of an option made two presets identical.
        if (Current is { } active)
        {
            if (Matches(active)) return upgraded;
            // A real external edit must not silently replace a named preset.
            Selected=-1;
            return true;
        }
        if (upgraded)
        {
            // Older launchers could clear the selection on a schema change.
            var matches=Items.Where(Matches).Take(2).ToArray();
            if (matches.Length==1) Selected=Items.IndexOf(matches[0]);
        }
        return upgraded;
    }

    private bool MergeMainDefaults(Dictionary<string,string> installed)
    {
        var defaults=PluginOptions.MainDefaults;
        // Never prune presets based on a partially written or mismatched installation.
        if (installed.Count!=defaults.Count || !defaults.Keys.All(installed.ContainsKey)) return false;

        bool changed=false;
        foreach (var preset in Items)
        {
            if (preset.Values.Count==defaults.Count && defaults.Keys.All(preset.Values.ContainsKey)) continue;
            var merged=new Dictionary<string,string>(defaults,StringComparer.OrdinalIgnoreCase);
            foreach (var (key,value) in preset.Values)
                if (merged.ContainsKey(key)) merged[key]=value;
            preset.Values=merged;
            changed=true;
        }
        return changed;
    }

    internal PluginPreset Create(LocalPlugin item,string name,GameGraphics? graphics=null)
    {
        var preset=new PluginPreset { Name=UniqueName(name),Values=PluginOptions.Read(item),Graphics=graphics };
        Items.Add(preset);
        Selected=Items.Count-1;
        return preset;
    }

    private string UniqueName(string name,PluginPreset? except=null)
    {
        name=name.Trim();
        if (name.Length==0) throw new ArgumentException("请填写预设名称");
        if (Items.Any(p=>p!=except && string.Equals(p.Name,name,StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("已有同名预设");
        return name;
    }

    internal void Rename(PluginPreset preset,string name) => preset.Name=UniqueName(name,preset);

    internal void Remove(PluginPreset preset)
    {
        var current=Current;
        Items.Remove(preset);
        Selected=current==null ? -1 : Items.IndexOf(current);
    }

    internal void Switch(LocalPlugin plugin,PluginPreset target,Action<GameGraphics>? restore=null)
    {
        int index=Items.IndexOf(target);
        if (index<0) throw new ArgumentException("找不到该预设");
        var graphics=target.Graphics;
        if (graphics!=null && (restore==null || plugin.Id!="Main"))
            throw new InvalidOperationException("游戏画质仅适用于主插件");
        var before=graphics==null ? null : File.ReadAllBytes(plugin.Config);
        PluginOptions.Apply(plugin,target.Values);
        if (graphics!=null)
        {
            try { restore!(graphics); }
            catch
            {
                File.WriteAllBytes(plugin.Config,before!);
                throw;
            }
        }
        Selected=index;
    }
}
