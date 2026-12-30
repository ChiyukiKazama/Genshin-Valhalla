using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace GenshinValhalla;

public sealed partial class MainWindow
{
    [DllImport("psapi.dll")]
    private static extern bool EmptyWorkingSet(IntPtr process);

    [DllImport("kernel32.dll")]
    private static extern bool GetPhysicallyInstalledSystemMemory(out ulong kilobytes);

    private void ToolsPage()
    {
        if (sections[3]==0) { ToolboxPage(); return; }
        BackTo("返回工具箱",3,0);
        Heading.Text=LocalText.Label(sections[3] switch {1=>"祈愿记录",2=>"系统诊断",_=>"游戏时长"});
        if (sections[3]==3) { TimePage(); return; }
        if (sections[3]==1) { WishesPage(); return; }
        using var process = Process.GetCurrentProcess();
        var info = Text($"{RuntimeInformation.OSDescription} · {RuntimeInformation.OSArchitecture} · .NET {Environment.Version}");
        Card("硬件信息",Pair(info,GlyphButton("刷新","\uE72C",()=>Guard(Render))),
            HardwareRow("处理器",()=>
            {
                var cpu=Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0","ProcessorNameString",null) as string;
                return $"{cpu?.Trim() ?? RuntimeInformation.OSArchitecture.ToString()} · {Environment.ProcessorCount} 个逻辑处理器";
            }),
            HardwareRow("显示适配器",()=>string.Join("\n",MonitorHelper.DisplayAdapters())),
            HardwareRow("物理内存",()=>
            {
                var memory=new Microsoft.VisualBasic.Devices.ComputerInfo();
                var installed=GetPhysicallyInstalledSystemMemory(out var kb) ? $"已安装 {Maintenance.Size((long)kb*1024)} · " : "";
                return $"{installed}系统可用总量 {Maintenance.Size((long)memory.TotalPhysicalMemory)} · 当前可用 {Maintenance.Size((long)memory.AvailablePhysicalMemory)}";
            }),
            HardwareRow("显示器",()=>string.Join("\n",MonitorHelper.GetAll().Select(m=>
                $"{m.Index}  ·  {m.Width} × {m.Height}"+(m.IsPrimary ? "  ·  主显示器" : "")))));
        Card("系统资源",
            Setting("启动器工作集",Click("释放内存",()=>
            {
                using var current=Process.GetCurrentProcess();
                if (!EmptyWorkingSet(current.Handle)) throw new InvalidOperationException("无法收缩工作集");
                Render();
            }),$"{Maintenance.Size(process.WorkingSet64)} · 仅作用于启动器。","\uF0F0"));
    }

    private static Grid HardwareRow(string label,Func<string> read)
    {
        string value;
        try { value=read(); }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.ComponentModel.Win32Exception or System.Security.SecurityException)
        { value=""; }
        var title=Muted(LocalText.Label(label));
        title.Width=112;
        var detail=Text(string.IsNullOrWhiteSpace(value) ? "未检测到" : value);
        detail.IsTextSelectionEnabled=true;
        return Pair(title,detail,true);
    }

    private void WishesPage()
    {
        Card("本地祈愿记录",Setting("祈愿记录",ButtonFor("导入 UIGF",async () =>
        {
            if (await Pick(".json") is not string path) return;
            using var doc = JsonDocument.Parse(await File.ReadAllBytesAsync(path));
            var wishes = WishHistory.Parse(doc.RootElement);
            if (!await Confirm($"导入 {wishes.Count} 条记录为当前存档？原存档仍保留在本机。")) return;
            var name = $"uigf-{DateTime.Now:yyyyMMdd-HHmmss-fff}.json";
            Storage.Write(name,doc.RootElement);
            wishArchive=name;
            Render();
        },true),"导入本地 UIGF 文件以统计卡池、筛选祈愿记录和导出图表。","\uE457"),
            Setting("本地存档",Click("打开目录",()=>OpenFolder(AppPaths.Root)),AppPaths.Root,"\uF418"));
        if (Directory.Exists(AppPaths.Root))
        {
            var archives = Directory.GetFiles(AppPaths.Root,"uigf-*.json").OrderDescending().ToArray();
            if (archives.Length > 0)
            {
                var names=archives.Select(f=>Path.GetFileName(f)).Append("全部存档 · 合并去重").ToArray();
                var archive = Choice("存档",names,Math.Max(0,Array.IndexOf(names,wishArchive)),_=>{});
                var search = Field("按 UID、卡池、时间或名称筛选",pageSearch);
                var summary = Text("");
                var rows = wishRows = new ListView { MaxHeight=245 };
                List<Wish> data = [], filtered = [];
                void Update()
                {
                    pageSearch=search.Text;
                    filtered = data.Where(w => $"{w.Uid} {w.Pool} {w.Time} {w.Name}".Contains(search.Text,StringComparison.OrdinalIgnoreCase)).ToList();
                    summary.Text = WishHistory.Summary(filtered);
                    rows.ItemsSource = filtered.Select(x => $"{x.Time}   ·   {x.Name}   ·   {x.Rank}★   ·   {x.Pool}").ToList();
                }
                void Load()
                {
                    wishArchive=names[archive.SelectedIndex];
                    data=WishHistory.Load(archive.SelectedIndex==archives.Length ? archives : [archives[archive.SelectedIndex]]);
                    Update();
                }
                archive.SelectionChanged += async (_,_) => await Guard(Load);
                search.TextChanged += (_,_) => Update();
                Load();
                Card("抽卡分析",archive,search,summary,rows,Options("导出",("导出原始 UIGF",async () =>
                {
                    if (archive.SelectedIndex==archives.Length) throw new InvalidOperationException("导出原始文件请先选择单个存档");
                    if (await SaveFile("UIGF",".json") is string file) File.Copy(archives[archive.SelectedIndex],file,true);
                }),("导出筛选图表",async () =>
                {
                    if (filtered.Count == 0) throw new InvalidOperationException("没有可导出的祈愿记录，请调整筛选条件。");
                    if (await SaveFile("祈愿统计",".svg") is string file)
                        await File.WriteAllTextAsync(file,WishHistory.Chart(filtered));
                })));
            }
        }
    }
}
