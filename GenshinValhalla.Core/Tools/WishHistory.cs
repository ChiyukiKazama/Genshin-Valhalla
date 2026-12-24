using System.Text.Json;
using System.Net;

namespace GenshinValhalla.Services;

internal record Wish(string Uid,string Pool,string Time,string Name,string Rank,string Id);

internal static class WishHistory
{
    public static List<Wish> Load(IEnumerable<string> files)
    {
        var rows=new List<Wish>();
        foreach (var file in files)
        {
            using var doc=JsonDocument.Parse(File.ReadAllBytes(file));
            rows.AddRange(Parse(doc.RootElement));
        }
        return rows.DistinctBy(x=>(x.Uid,x.Id)).OrderByDescending(x=>x.Time).ToList();
    }

    public static List<Wish> Parse(JsonElement root)
    {
        var list = new List<Wish>();
        if (root.TryGetProperty("hk4e",out var accounts))
            foreach (var account in accounts.EnumerateArray()) Add(account,account.GetProperty("uid").ToString());
        else Add(root,root.GetProperty("info").GetProperty("uid").ToString());
        if (list.Count == 0) throw new InvalidDataException("未找到原神抽卡记录");
        return list.DistinctBy(w => (w.Uid,w.Id)).OrderByDescending(w => w.Time).ToList();

        void Add(JsonElement data, string uid)
        {
            foreach (var record in data.GetProperty("list").EnumerateArray())
            {
                string Get(string field) => record.TryGetProperty(field,out var item) ? item.ToString() : "";
                var id = Get("id");
                if (id.Length == 0 || uid.Length == 0) throw new InvalidDataException("记录缺少 UID 或抽卡 ID");
                list.Add(new(uid,Get("gacha_type"),Get("time"),Get("name"),Get("rank_type"),id));
            }
        }
    }

    public static string Summary(IEnumerable<Wish> wishes) => string.Join("\n",wishes.GroupBy(w => (w.Uid,w.Pool)).Select(g =>
        $"{g.Key.Uid} · 卡池 {g.Key.Pool}　{g.Count()} 抽　五星 {g.Count(x => x.Rank=="5")}　四星 {g.Count(x => x.Rank=="4")}"));

    public static string Chart(List<Wish> wishes)
    {
        var groups = wishes.GroupBy(x => (x.Uid,x.Pool)).ToArray();
        int max = groups.Max(g => g.Count());
        var rows = groups.Select((g,i) =>
            $"""<g transform="translate(22 {i*54+64})"><text y="16">{WebUtility.HtmlEncode(g.Key.Uid+" · "+g.Key.Pool)}</text><rect x="220" width="{g.Count()*290d/max:0}" height="20" rx="5" fill="#588aca"/><text x="530" y="16">{g.Count()} 抽 · 五星 {g.Count(x => x.Rank=="5")}</text></g>""");
        int height = 78+groups.Length*54;
        return $"""<svg xmlns="http://www.w3.org/2000/svg" width="780" height="{height}" font-family="Microsoft YaHei" fill="#243449"><rect width="100%" height="100%" fill="#f3f6ff"/><text x="22" y="35" font-size="21">祈愿统计</text>{string.Concat(rows)}</svg>""";
    }
}
