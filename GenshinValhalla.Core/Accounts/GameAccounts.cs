namespace GenshinValhalla.Services;

internal sealed record SavedGameAccount(string Server, string Name, string Data)
{
    private const string FileName = "accounts.dat";
    public static List<SavedGameAccount> Load() => Storage.Read<List<SavedGameAccount>>(FileName, true) ?? [];
    public static void Save(List<SavedGameAccount> rows) => Storage.Write(FileName, rows, true);
    public static void Capture(bool oversea, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException("请先填写账号备注");
        var (data, server) = GameAccountRegistry.Read(null, oversea);
        if (string.IsNullOrEmpty(data)) throw new InvalidOperationException("未找到当前区服的游戏登录记录");
        var rows = Load();
        rows.RemoveAll(r => r.Server == server && r.Data == data);
        rows.Add(new(server, name.Trim(), data));
        Save(rows);
    }
    public void Apply(bool oversea)
    {
        if (Server != (oversea ? "os" : "cn")) throw new InvalidOperationException("账号区服与客户端不一致");
        GameAccountRegistry.Write(Server, Data);
    }
}
