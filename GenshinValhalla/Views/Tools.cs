using System.Runtime.InteropServices;
using System.Text.Json;

namespace GenshinValhalla;

public sealed partial class MainWindow
{
    [DllImport("psapi.dll")]
    private static extern bool EmptyWorkingSet(IntPtr process);

    private void ToolsPage()
    {
        if (sections[3]==0) { ToolboxPage(); return; }
        BackTo("返回工具箱",3,0);
        Heading.Text=LocalText.Label(sections[3] switch {1=>"祈愿记录",2=>"系统诊断",_=>"游戏时长"});
        if (sections[3]==3) { TimePage(); return; }
        if (sections[3]==1) { WishesPage(); return; }
        using var process = Process.GetCurrentProcess();
        var info = Text($"{RuntimeInformation.OSDescription} · {RuntimeInformation.ProcessArchitecture} · .NET {Environment.Version}\n启动器内存 {Maintenance.Size(process.WorkingSet64)} · {Environment.ProcessorCount} 个逻辑处理器");
        Card("系统诊断",Pair(info,GlyphButton("刷新","\uE72C",()=>Guard(Render))),
            Setting("启动器工作集",Click("释放内存",()=>
            {
                using var current=Process.GetCurrentProcess();
                if (!EmptyWorkingSet(current.Handle)) throw new InvalidOperationException("无法收缩工作集");
                Render();
            }),"仅作用于启动器。","\uF0F0"));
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
            Render();
        },true),"导入本地 UIGF 文件以统计卡池、筛选祈愿记录和导出图表。","\uE457"),
            Setting("本地存档",Click("打开目录",()=>OpenFolder(AppPaths.Root)),AppPaths.Root,"\uF418"));
        if (Directory.Exists(AppPaths.Root))
        {
            var archives = Directory.GetFiles(AppPaths.Root,"uigf-*.json").OrderDescending().ToArray();
            if (archives.Length > 0)
            {
                var archive = Choice("存档",archives.Select(f => Path.GetFileName(f)).Append("全部存档 · 合并去重").ToArray(),0,_ => {});
                var search = Field("按 UID、卡池、时间或名称筛选","");
                var summary = Text("");
                var rows = new ListView { MaxHeight=245 };
                List<Wish> data = [], filtered = [];
                void Update()
                {
                    filtered = data.Where(w => $"{w.Uid} {w.Pool} {w.Time} {w.Name}".Contains(search.Text,StringComparison.OrdinalIgnoreCase)).ToList();
                    summary.Text = WishHistory.Summary(filtered);
                    rows.ItemsSource = filtered.Select(x => $"{x.Time}   ·   {x.Name}   ·   {x.Rank}★   ·   {x.Pool}").ToList();
                }
                void Load()
                {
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
